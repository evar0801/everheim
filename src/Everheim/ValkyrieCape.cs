using System;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 戦乙女の羽衣（prefab `jmcgoddess`）の装備中の効果 `InfinityEffect` の入れ替え（節 `77_ValkyrieCape`・設計 docs/design/cape_effects.md 3-4）。
    ///
    /// ここが書く欄（GearTweaks.cs が値を当てていない欄だけ）:
    ///   ・足す: 風走り（`m_windMovementModifier`・`m_windRunStaminaModifier`。バニラの WindRun と同じ 0.25・−1）
    ///   ・外す: 全スキル +25（`m_skillLevel`＝None・`m_skillLevelModifier`＝0）
    ///
    /// 🔴 ここが書かない欄（GearTweaks.cs が同じ品・同じ欄に値を当てている。2か所から書くと後勝ちで消える）:
    ///   ・`InfinityEffect` の 体力回復・スタミナ回復・走りのスタミナ消費
    ///   ・品の 歩く速さ（`m_movementModifier`）・エイトル回復（`m_eitrRegenModifier`）・防御
    ///   自己検査はこれらも読み戻すので、GearTweaks.cs の側が直るまでは FAIL が出る（それが正しい）。
    ///
    /// 🔴 効果は ObjectDB の効果の一覧には無く、品が直接持っている（`m_equipStatusEffect`）。
    ///
    /// 🔴 当てる順番: GearTweaks.cs は「当てる前」を覚えてから当てる（サーバーが調整を切ったら元へ戻すため）。
    ///   ここが後から同じ効果を書き換えると、GearTweaks.cs が「誰かに変えられた」と見て覚え直す。
    ///   だから GearTweaks.cs（Priority.Last の Postfix）より先に当てる（Priority.Low の Postfix と、スポーンの Prefix）。
    ///
    /// 盾・飛行・復活は別のファイル（CapeShield.cs・CapeFlight.cs・CapeRevive.cs）が持つ。ここでは作らない。
    /// </summary>
    internal static class ValkyrieCapeConfig
    {
        public const string Section = "77_ValkyrieCape";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> WindMovementModifier;
        public static ConfigEntry<float> WindRunStaminaModifier;
        public static ConfigEntry<bool> SelfCheck;
        public static ConfigEntry<bool> SelfCheckSabotage;

        internal static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "戦乙女の羽衣の装備中の効果（InfinityEffect）に風走りを足し、全スキル +25 を外す。\n" +
                "false にすると、次の起動から何も書き換えない（起動中に切り替えても元の値へは戻らない）。");
            WindMovementModifier = config.Bind(Section, "WindMovementModifier", 0.25f,
                "風走りの速さ。追い風のときの速さの上乗せ（0.25 ＝ 風が最大の追い風で +25%）。バニラの風走り（WindRun）と同じ値。");
            WindRunStaminaModifier = config.Bind(Section, "WindRunStaminaModifier", -1f,
                "風走りのスタミナ。追い風のときの走りのスタミナ消費の増減（−1 ＝ 風が最大の追い風で消費ゼロ）。バニラの風走り（WindRun）と同じ値。");
            SelfCheck = config.Bind(Section, "SelfCheck", false,
                "検証専用。専用サーバー（複製）でだけ走る。羽衣の実データを読み戻して `[ValkyrieCapeCheck] PASS …` の形でログに出す。\n" +
                "🔴 実運用では false のままにする（クライアントでは true でも走らない）。");
            SelfCheckSabotage = config.Bind(Section, "SelfCheckSabotage", false,
                "検証専用。true のとき、風走りの速さをわざと書かない（スタミナだけ書く）。自己検査が FAIL を出すことを確かめるためのもの。\n" +
                "🔴 実運用では false のままにする。");
        }
    }

    internal static class ValkyrieCape
    {
        public const string Tag = "[Everheim/戦乙女の羽衣] ";
        public const string CheckTag = "[ValkyrieCapeCheck] ";
        public const string CapePrefab = "jmcgoddess";

        // 自己検査の期待値（契約で決まっている値。cfg の既定と同じ）。
        private const float ExpectWindMove = 0.25f;
        private const float ExpectWindStamina = -1f;
        private const float ExpectFallDamage = -1f;
        private const float ExpectMaxArmor = 18f;

        private static string _lastLogged = "";

        internal static ItemDrop.ItemData.SharedData CapeShared()
        {
            GameObject go = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(CapePrefab) : null;
            ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
            return drop != null && drop.m_itemData != null ? drop.m_itemData.m_shared : null;
        }

        /// <summary>何度当てても同じ。品がまだ無いときは何もしない（次の機会にもう一度来る）。</summary>
        internal static void Apply(string origin)
        {
            if (ValkyrieCapeConfig.Enabled == null || !ValkyrieCapeConfig.Enabled.Value) return;
            ItemDrop.ItemData.SharedData sd = CapeShared();
            if (sd == null) return;
            SE_Stats inf = sd.m_equipStatusEffect as SE_Stats;
            if (inf == null)
            {
                LogOnce("missing", Tag + CapePrefab + " の装備中の効果が SE_Stats ではない（" + origin + "）。何も書き換えていない。", true);
                return;
            }

            bool sabotage = ValkyrieCapeConfig.SelfCheckSabotage != null && ValkyrieCapeConfig.SelfCheckSabotage.Value;
            float windMove = sabotage ? 0f : ValkyrieCapeConfig.WindMovementModifier.Value;
            float windStamina = ValkyrieCapeConfig.WindRunStaminaModifier.Value;

            string before = "風走り " + Num(inf.m_windMovementModifier) + "/" + Num(inf.m_windRunStaminaModifier) +
                            "・スキル " + inf.m_skillLevel + " " + Num(inf.m_skillLevelModifier);

            inf.m_windMovementModifier = windMove;
            inf.m_windRunStaminaModifier = windStamina;
            // 全スキル +25 を外す（2つ目の枠が「全スキル」なら、そこも外す）。
            inf.m_skillLevel = Skills.SkillType.None;
            inf.m_skillLevelModifier = 0f;
            if (inf.m_skillLevel2 == Skills.SkillType.All)
            {
                inf.m_skillLevel2 = Skills.SkillType.None;
                inf.m_skillLevelModifier2 = 0f;
            }

            string after = "風走り " + Num(inf.m_windMovementModifier) + "/" + Num(inf.m_windRunStaminaModifier) +
                           "・スキル " + inf.m_skillLevel + " " + Num(inf.m_skillLevelModifier);
            if (before != after)
                LogOnce(before + "→" + after, Tag + "当てた（" + origin + "）: " + before + " → " + after +
                                               (sabotage ? "（🔴 SelfCheckSabotage = true）" : ""), false);
        }

        private static void LogOnce(string key, string line, bool warn)
        {
            if (_lastLogged == key) return;
            _lastLogged = key;
            if (warn) Plugin.Log.LogWarning(line);
            else Plugin.Log.LogInfo(line);
        }

        internal static string Num(float v)
        {
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------------
        // 自己検査（専用サーバーの中で1回だけ。実データを読み戻す）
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
                if (ValkyrieCapeConfig.SelfCheck == null || !ValkyrieCapeConfig.SelfCheck.Value) { _phase = Phase.Done; return; }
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

        private static readonly string[] Conditions =
        {
            "風走りの速さ", "風走りのスタミナ", "全スキル+25が外れている", "体力回復x2が外れている", "スタミナ回復x2が外れている",
            "走りのスタミナ-44%が外れている", "落下ダメージ無効が残っている", "落下がゆっくりが残っている",
            "羽衣の歩く速さ", "羽衣のエイトル回復", "羽衣の防御の最大",
        };

        private static void RunCheck()
        {
            ItemDrop.ItemData.SharedData sd = CapeShared();
            SE_Stats inf = sd != null ? sd.m_equipStatusEffect as SE_Stats : null;
            if (sd == null || inf == null)
            {
                string why = sd == null ? CapePrefab + " が ObjectDB に無い" : CapePrefab + " の装備中の効果が SE_Stats ではない";
                foreach (string c in Conditions) Plugin.Log.LogWarning(CheckTag + "SKIP " + c + ": " + why);
                Plugin.Log.LogInfo(CheckTag + "done pass=" + _pass + " fail=" + _fail);
                return;
            }

            Check("風走りの速さ", Near(inf.m_windMovementModifier, ExpectWindMove), Num(ExpectWindMove), Num(inf.m_windMovementModifier));
            Check("風走りのスタミナ", Near(inf.m_windRunStaminaModifier, ExpectWindStamina), Num(ExpectWindStamina), Num(inf.m_windRunStaminaModifier));

            bool skill1 = inf.m_skillLevel != Skills.SkillType.None && inf.m_skillLevelModifier != 0f;
            bool skill2 = inf.m_skillLevel2 != Skills.SkillType.None && inf.m_skillLevelModifier2 != 0f;
            Check("全スキル+25が外れている", !skill1 && !skill2, "スキルの上乗せなし",
                inf.m_skillLevel + " " + Num(inf.m_skillLevelModifier) + " / " + inf.m_skillLevel2 + " " + Num(inf.m_skillLevelModifier2));
            Check("体力回復x2が外れている", Near(inf.m_healthRegenMultiplier, 1f), "1", Num(inf.m_healthRegenMultiplier));
            Check("スタミナ回復x2が外れている", Near(inf.m_staminaRegenMultiplier, 1f), "1", Num(inf.m_staminaRegenMultiplier));
            Check("走りのスタミナ-44%が外れている", Near(inf.m_runStaminaDrainModifier, 0f), "0", Num(inf.m_runStaminaDrainModifier));
            Check("落下ダメージ無効が残っている", Near(inf.m_fallDamageModifier, ExpectFallDamage), Num(ExpectFallDamage), Num(inf.m_fallDamageModifier));
            Check("落下がゆっくりが残っている", inf.m_maxMaxFallSpeed > 0f, "0 より大きい", Num(inf.m_maxMaxFallSpeed));
            Check("羽衣の歩く速さ", Near(sd.m_movementModifier, 0f), "0", Num(sd.m_movementModifier));
            Check("羽衣のエイトル回復", Near(sd.m_eitrRegenModifier, 0f), "0", Num(sd.m_eitrRegenModifier));
            float maxArmor = sd.m_armor + sd.m_armorPerLevel * Math.Max(0, sd.m_maxQuality - 1);
            Check("羽衣の防御の最大", Near(maxArmor, ExpectMaxArmor), Num(ExpectMaxArmor),
                Num(maxArmor) + "（" + Num(sd.m_armor) + "+" + Num(sd.m_armorPerLevel) + "/段・最大品質" + sd.m_maxQuality + "）");

            string done = CheckTag + "done pass=" + _pass + " fail=" + _fail;
            if (_fail == 0) Plugin.Log.LogInfo(done);
            else Plugin.Log.LogWarning(done);
        }

        private static bool Near(float a, float b)
        {
            return Mathf.Abs(a - b) < 0.0005f;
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
    public static class ValkyrieCape_ObjectDB_Awake
    {
        [HarmonyPriority(Priority.Low)]
        private static void Postfix()
        {
            try { ValkyrieCape.Apply("ObjectDB.Awake"); }
            catch (Exception e) { Plugin.Log.LogWarning(ValkyrieCape.Tag + "ObjectDB.Awake で落ちた: " + e); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ValkyrieCape_ObjectDB_CopyOtherDB
    {
        [HarmonyPriority(Priority.Low)]
        private static void Postfix()
        {
            try { ValkyrieCape.Apply("ObjectDB.CopyOtherDB"); }
            catch (Exception e) { Plugin.Log.LogWarning(ValkyrieCape.Tag + "ObjectDB.CopyOtherDB で落ちた: " + e); }
        }
    }

    /// <summary>品が ObjectDB.Awake より後に足される場合の拾い直し。GearTweaks.cs（Postfix）より先に当てるため Prefix。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class ValkyrieCape_Player_OnSpawned
    {
        private static void Prefix()
        {
            try { ValkyrieCape.Apply("スポーン"); }
            catch (Exception e) { Plugin.Log.LogWarning(ValkyrieCape.Tag + "Player.OnSpawned で落ちた: " + e); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ValkyrieCape_ZNetScene_Update
    {
        private static void Postfix()
        {
            ValkyrieCape.OnSceneUpdate();
        }
    }
}
