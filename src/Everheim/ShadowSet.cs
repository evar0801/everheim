using System;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 影の一式（Southsil Armor・極北）のセット効果 `SetEffect_lightwraith` の作り替え（節 `76_ShadowSet`）。
    ///
    /// 元: `m_speedModifier = 0.4`（歩きにも走りにも +40%）・回避のスタミナ −30%。
    /// 作り替えた形:
    ///   ・走っているときだけ 速さ +40%。歩きは変わらない。
    ///   ・武器を手に持った瞬間に切れる（右手か左手に何かを持っていれば「持っている」。納刀は持っていない扱い）。
    ///   ・しまってから10秒たつまで戻らない。
    ///   ・回避のスタミナ −30% は元の効果のまま残す（触らない）。
    ///
    /// 仕組み:
    ///   ・`SetEffect_lightwraith` の `m_speedModifier` を 0 にする（ObjectDB の一覧のものと、4つの品が持っているもの）。
    ///     GearTweaks.cs はこの効果に値を当てていない（Grep で確認）ので、ここで書く。
    ///   ・速さは `Player.GetRunSpeedFactor` の結果に掛ける。この関数は `Character.UpdateWalking` の「走っている」枝でしか
    ///     呼ばれない（refs/post1.0_build25185596 を逆コンパイルして確認）＝歩き・泳ぎ・向きを変える速さには掛からない。
    ///   ・速さの計算は本人の端末で走るので、見るのは `Player.m_localPlayer` だけ。
    ///   ・「セットがそろっている」は、本人に `SetEffect_lightwraith` が付いているかで見る（バニラがそろったときに付ける）。
    /// </summary>
    internal static class ShadowSetConfig
    {
        public const string Section = "76_ShadowSet";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> RunSpeedBonus;
        public static ConfigEntry<float> ResheathDelay;
        public static ConfigEntry<bool> SelfCheck;
        public static ConfigEntry<bool> SelfCheckSabotage;

        internal static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "影の一式のセット効果を「素手か納刀で走っているときだけ速い」に作り替える。\n" +
                "false にすると、次の起動から何も書き換えない（起動中に切り替えても元の +40% へは戻らない）。");
            RunSpeedBonus = config.Bind(Section, "RunSpeedBonus", 0.4f,
                "走っているときの速さの上乗せ（0.4 ＝ +40%）。元のセット効果は歩きにも走りにも +40% だった。");
            ResheathDelay = config.Bind(Section, "ResheathDelay", 10f,
                "武器をしまってから、速さが戻るまでの秒数。");
            SelfCheck = config.Bind(Section, "SelfCheck", false,
                "検証専用。専用サーバー（複製）でだけ走る。速さの計算と実データを確かめて `[ShadowSetCheck] PASS …` の形でログに出す。\n" +
                "🔴 実運用では false のままにする（クライアントでは true でも走らない）。");
            SelfCheckSabotage = config.Bind(Section, "SelfCheckSabotage", false,
                "検証専用。true のとき、「しまってから待つ秒数」をわざと見ない。自己検査が FAIL を出すことを確かめるためのもの。\n" +
                "🔴 実運用では false のままにする。");
        }
    }

    internal static class ShadowSet
    {
        public const string Tag = "[Everheim/影の一式] ";
        public const string CheckTag = "[ShadowSetCheck] ";
        public const string SeName = "SetEffect_lightwraith";
        public static readonly string[] SetPrefabs = { "ss_lightwraithhelm", "ss_lightwraith", "ss_lightwraith_legs", "ss_cape_lightwraith" };

        private static readonly int SeHash = SeName.GetStableHashCode();

        /// <summary>最後に「手に何かを持っていた」時刻（Time.time）。持ったことが無ければ −∞。</summary>
        private static float _lastArmedAt = float.NegativeInfinity;
        private static bool _logged;

        internal static bool On
        {
            get { return ShadowSetConfig.Enabled != null && ShadowSetConfig.Enabled.Value; }
        }

        private static bool Sabotage
        {
            get { return ShadowSetConfig.SelfCheckSabotage != null && ShadowSetConfig.SelfCheckSabotage.Value; }
        }

        // ------------------------------------------------------------------
        // 核（純粋な関数）
        // ------------------------------------------------------------------

        /// <summary>
        /// 走りの速さに掛ける倍率。
        ///   setComplete: セットがそろっている／running: 走っている／armed: 右手か左手に何かを持っている／
        ///   sinceArmed: 最後に持っていたときからの秒数／bonus: 上乗せ（0.4）／delay: しまってから待つ秒数（10）。
        /// </summary>
        internal static float RunMultiplier(bool setComplete, bool running, bool armed, float sinceArmed, float bonus, float delay, bool sabotage)
        {
            if (!setComplete || !running) return 1f;
            if (armed) return 1f;
            if (!sabotage && sinceArmed < delay) return 1f;
            return 1f + bonus;
        }

        // ------------------------------------------------------------------
        // 実データの書き換え（m_speedModifier を 0 に）
        // ------------------------------------------------------------------

        /// <summary>何度当てても同じ。まだ無いものは次の機会に拾う。</summary>
        internal static void Apply(string origin)
        {
            if (!On || ObjectDB.instance == null) return;
            int n = 0;
            float was = 0f;
            foreach (SE_Stats s in Effects())
            {
                if (s.m_speedModifier == 0f) continue;
                was = s.m_speedModifier;
                s.m_speedModifier = 0f;
                n++;
            }
            if (n > 0 && !_logged)
            {
                _logged = true;
                Plugin.Log.LogInfo(Tag + "当てた（" + origin + "）: " + SeName + " の m_speedModifier " + Num(was) + " → 0（" + n +
                                   "か所）。速さは「素手か納刀で走っているとき」だけ +" + Num(ShadowSetConfig.RunSpeedBonus.Value * 100f) + "%。");
            }
        }

        /// <summary>ObjectDB の一覧のものと、4つの品が持っているもの（同じ実体のことも別の実体のこともある）。</summary>
        private static System.Collections.Generic.List<SE_Stats> Effects()
        {
            var list = new System.Collections.Generic.List<SE_Stats>();
            if (ObjectDB.instance == null) return list;
            if (ObjectDB.instance.GetStatusEffect(SeHash) is SE_Stats listed) list.Add(listed);
            foreach (string prefab in SetPrefabs)
            {
                GameObject go = ObjectDB.instance.GetItemPrefab(prefab);
                ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
                if (drop == null || drop.m_itemData == null || drop.m_itemData.m_shared == null) continue;
                SE_Stats s = drop.m_itemData.m_shared.m_setStatusEffect as SE_Stats;
                if (s == null || s.name != SeName || list.Contains(s)) continue;
                list.Add(s);
            }
            // 本人にもう付いている写し（LoadPlayerData が OnSpawned より前に装備を戻すので、写しが元の 0.4 のまま残ることがある）
            Player me = Player.m_localPlayer;
            if (me != null && me.GetSEMan() != null && me.GetSEMan().GetStatusEffect(SeHash) is SE_Stats active && !list.Contains(active)) list.Add(active);
            return list;
        }

        // ------------------------------------------------------------------
        // 実行時（本人の端末）
        // ------------------------------------------------------------------

        private static bool IsArmed(Player p)
        {
            return p.RightItem != null || p.LeftItem != null;
        }

        internal static void OnPlayerUpdate(Player p)
        {
            if (!On || p == null || p != Player.m_localPlayer) return;
            if (IsArmed(p)) _lastArmedAt = Time.time;
        }

        internal static void OnSpawned()
        {
            _lastArmedAt = float.NegativeInfinity;
        }

        internal static void ModifyRunSpeedFactor(Player p, ref float factor)
        {
            if (!On || p == null || p != Player.m_localPlayer) return;
            SEMan seman = p.GetSEMan();
            bool setComplete = seman != null && seman.HaveStatusEffect(SeHash);
            if (!setComplete) return;
            bool armed = IsArmed(p);
            if (armed) _lastArmedAt = Time.time;
            factor *= RunMultiplier(true, p.IsRunning(), armed, Time.time - _lastArmedAt,
                ShadowSetConfig.RunSpeedBonus.Value, ShadowSetConfig.ResheathDelay.Value, Sabotage);
        }

        internal static string Num(float v)
        {
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------------
        // 自己検査（専用サーバーの中で1回だけ）
        // ------------------------------------------------------------------

        private enum Phase { Idle, Waiting, Done }
        private static Phase _phase = Phase.Idle;
        private static float _readyAt;
        private const float StartDelay = 2f;
        private static int _pass, _fail;

        internal static void OnSceneUpdate()
        {
            if (_phase == Phase.Done) return;
            try
            {
                if (ShadowSetConfig.SelfCheck == null || !ShadowSetConfig.SelfCheck.Value) { _phase = Phase.Done; return; }
                if (ZNet.instance == null) return;
                if (!ZNet.instance.IsDedicated()) { _phase = Phase.Done; return; }
                if (ObjectDB.instance == null || ZNetScene.instance == null) return;
                float real = Time.realtimeSinceStartup;
                if (_phase == Phase.Idle) { _readyAt = real; _phase = Phase.Waiting; return; }
                if (real - _readyAt < StartDelay) return;
                _phase = Phase.Done;                 // 走らせる前に進める（途中で落ちても2回目は走らない）
                RunCheck();
            }
            catch (Exception e)
            {
                _phase = Phase.Done;
                _fail++;
                Plugin.Log.LogWarning(CheckTag + "FAIL 検査の枠組み: 期待=最後まで走る 実測=" + e.GetType().Name + ": " + e.Message);
                Plugin.Log.LogWarning(CheckTag + "done pass=" + _pass + " fail=" + _fail);
            }
        }

        private static void RunCheck()
        {
            float bonus = ShadowSetConfig.RunSpeedBonus.Value;
            float delay = ShadowSetConfig.ResheathDelay.Value;
            bool sab = Sabotage;
            float never = float.PositiveInfinity;   // 一度も持っていない

            // 期待値は契約の数字（+40%・10秒）。実測は cfg の値で計算したもの。
            Mult("素手で走っている", RunMultiplier(true, true, false, never, bonus, delay, sab), 1.4f);
            Mult("素手で歩いている", RunMultiplier(true, false, false, never, bonus, delay, sab), 1.0f);
            Mult("武器を持って走っている", RunMultiplier(true, true, true, 0f, bonus, delay, sab), 1.0f);
            Mult("しまって9秒", RunMultiplier(true, true, false, 9f, bonus, delay, sab), 1.0f);
            Mult("しまって10秒", RunMultiplier(true, true, false, 10f, bonus, delay, sab), 1.4f);
            Mult("セットがそろっていない", RunMultiplier(false, true, false, never, bonus, delay, sab), 1.0f);

            const string seCond = "SetEffect_lightwraith の m_speedModifier";
            var effects = Effects();
            if (effects.Count == 0)
            {
                Plugin.Log.LogWarning(CheckTag + "SKIP " + seCond + ": " + SeName + " が ObjectDB の一覧にも、影の一式の品にも無い");
            }
            else
            {
                float worst = 0f;
                foreach (SE_Stats s in effects)
                    if (Mathf.Abs(s.m_speedModifier) > Mathf.Abs(worst)) worst = s.m_speedModifier;
                Check(seCond, worst == 0f, "0", Num(worst) + "（" + effects.Count + "か所を読み戻した）");

                // 残すと決めた 回避のスタミナ −30% が消えていないこと。
                float dodge = effects[0].m_dodgeStaminaUseModifier;
                Check("回避のスタミナ-30%が残っている", Mathf.Abs(dodge - (-0.3f)) < 0.0005f, "-0.3", Num(dodge));
            }

            string done = CheckTag + "done pass=" + _pass + " fail=" + _fail;
            if (_fail == 0) Plugin.Log.LogInfo(done);
            else Plugin.Log.LogWarning(done);
        }

        private static void Mult(string name, float actual, float expected)
        {
            Check(name, Mathf.Abs(actual - expected) < 0.0005f, "x" + Num(expected), "x" + Num(actual));
        }

        private static void Check(string name, bool ok, string expected, string actual)
        {
            if (ok)
            {
                _pass++;
                Plugin.Log.LogInfo(CheckTag + "PASS " + name + ": " + actual);
            }
            else
            {
                _fail++;
                Plugin.Log.LogWarning(CheckTag + "FAIL " + name + ": 期待=" + expected + " 実測=" + actual);
            }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ShadowSet_ObjectDB_Awake
    {
        [HarmonyPriority(Priority.Low)]
        private static void Postfix()
        {
            try { ShadowSet.Apply("ObjectDB.Awake"); }
            catch (Exception e) { Plugin.Log.LogWarning(ShadowSet.Tag + "ObjectDB.Awake で落ちた: " + e); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ShadowSet_ObjectDB_CopyOtherDB
    {
        [HarmonyPriority(Priority.Low)]
        private static void Postfix()
        {
            try { ShadowSet.Apply("ObjectDB.CopyOtherDB"); }
            catch (Exception e) { Plugin.Log.LogWarning(ShadowSet.Tag + "ObjectDB.CopyOtherDB で落ちた: " + e); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class ShadowSet_Player_OnSpawned
    {
        private static void Prefix()
        {
            try
            {
                ShadowSet.OnSpawned();
                ShadowSet.Apply("スポーン");
            }
            catch (Exception e) { Plugin.Log.LogWarning(ShadowSet.Tag + "Player.OnSpawned で落ちた: " + e); }
        }
    }

    /// <summary>手に何かを持っている間、「最後に持っていた時刻」を進める（走っていない間も数える）。</summary>
    [HarmonyPatch(typeof(Player), "Update")]
    public static class ShadowSet_Player_Update
    {
        private static void Postfix(Player __instance)
        {
            ShadowSet.OnPlayerUpdate(__instance);
        }
    }

    /// <summary>走りの速さの係数（Character.UpdateWalking の「走っている」枝だけが読む）。</summary>
    [HarmonyPatch(typeof(Player), "GetRunSpeedFactor")]
    public static class ShadowSet_Player_GetRunSpeedFactor
    {
        private static void Postfix(Player __instance, ref float __result)
        {
            ShadowSet.ModifyRunSpeedFactor(__instance, ref __result);
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ShadowSet_ZNetScene_Update
    {
        private static void Postfix()
        {
            ShadowSet.OnSceneUpdate();
        }
    }
}
