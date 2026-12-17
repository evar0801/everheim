using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 逃げる手段（節 `361_StealthEscape`・2026-11-26）。
    ///
    /// 作者の言葉:「task2.今のmobの認識システムどうなってる？プレイヤーが逃げたいとなった際、忍び歩きや隠密度が高いプレイヤーが逃げやすくかつ、
    ///   煙幕ボムみたいなあいてむを使用したらヘイトがしばらくしたら切れるようにしたい。」
    ///
    /// ── バニラ（assembly_valheim 1.0 を ilspycmd で読んだ・段B）──
    ///   MonsterAI.UpdateTarget: 2秒おきに FindEnemy（見える・聞こえる一番近い相手）。一度狙うと、見えも聞こえもしない時間
    ///   （m_timeSinceSensedTargetCreature）が 30 秒を超えるまで追い続ける。気づいた（alerted）敵は視野の角度を見ない。
    ///   隠密（Player.GetStealthFactor・ZDO で全員に配られる）は、しゃがむと 1 → 0.2〜0.6（忍び歩きのスキルと明るさ）になり、見える距離をその倍に縮めるだけ。
    ///   バニラの煙幕弾（BombSmoke → smokebomb_explosion）は煙を出すだけで、敵の狙いには何もしない。
    /// ── ここでやること ──
    ///   ①しゃがんで見えも聞こえもしない間、見失うまでの 30 秒を隠密の値で縮める（隠密 1＝しゃがんでいない→30秒のまま、0.2→LostMinSeconds）。
    ///   ②煙幕弾の煙が出たら、その SmokeRadius 内にいる敵（または狙っている相手がその内にいる敵）は、SmokeDelay 秒後に狙いを外し、
    ///     SmokeIgnore 秒はその相手を狙わない。その相手に殴られたら、すぐ狙い直す。ボスには効かない。
    ///   どちらも敵の持ち主の端末で動く（AI はそこで動く）。
    /// </summary>
    internal static class StealthEscapeConfig
    {
        public const string Section = "361_StealthEscape";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> LostMinSeconds;
        public static ConfigEntry<bool> SmokeEnabled;
        public static ConfigEntry<float> SmokeRadius, SmokeDelay, SmokeIgnore;
        public static ConfigEntry<string> SmokePrefabs;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "しゃがんで隠れている間、敵が見失うまでの時間（バニラ30秒）を隠密の値で縮める。");
            LostMinSeconds = c.Bind(Section, "LostMinSeconds", 4f, new ConfigDescription("隠密がいちばん高い（0.2）ときの見失うまでの秒。しゃがんでいなければバニラの30秒。", new AcceptableValueRange<float>(1f, 30f)));
            SmokeEnabled = c.Bind(Section, "SmokeEnabled", true, "煙幕弾の煙の近くの敵が、しばらくすると狙いを外す。");
            SmokeRadius = c.Bind(Section, "SmokeRadius", 12f, new ConfigDescription("煙からこの距離（m）の中の敵・狙われている人に効く。", new AcceptableValueRange<float>(1f, 50f)));
            SmokeDelay = c.Bind(Section, "SmokeDelay", 2f, new ConfigDescription("煙が出てから狙いを外すまでの秒。", new AcceptableValueRange<float>(0f, 30f)));
            SmokeIgnore = c.Bind(Section, "SmokeIgnore", 10f, new ConfigDescription("狙いを外したあと、その相手を狙わない秒（殴られたらすぐ狙い直す）。", new AcceptableValueRange<float>(0f, 120f)));
            SmokePrefabs = c.Bind(Section, "SmokePrefabs", "smokebomb_explosion", "狙いを外させる煙の prefab（カンマ区切り）。バニラの煙幕弾の煙。");
            ServerConfig.Register("seOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("seMin", () => ServerConfig.Num(LostMinSeconds.Value));
            ServerConfig.Register("seSmk", () => SmokeEnabled.Value ? "1" : "0");
            ServerConfig.Register("seSmkR", () => ServerConfig.Num(SmokeRadius.Value));
            ServerConfig.Register("seSmkD", () => ServerConfig.Num(SmokeDelay.Value));
            ServerConfig.Register("seSmkI", () => ServerConfig.Num(SmokeIgnore.Value));
            ServerConfig.Register("seSmkP", () => SmokePrefabs.Value);
        }

        internal static bool On() => ServerConfig.GetString("seOn", Enabled != null && Enabled.Value ? "1" : "0") == "1";
        internal static bool SmokeOn() => ServerConfig.GetString("seSmk", SmokeEnabled != null && SmokeEnabled.Value ? "1" : "0") == "1";
        internal static float F(string key, ConfigEntry<float> e) => ServerConfig.GetFloat(key, e != null ? e.Value : 0f);
    }

    internal static class StealthEscape
    {
        internal const string Tag = "[Everheim/逃げる]";
        internal static readonly AccessTools.FieldRef<MonsterAI, Character> Target = AccessTools.FieldRefAccess<MonsterAI, Character>("m_targetCreature");
        internal static readonly AccessTools.FieldRef<MonsterAI, float> SinceSensed = AccessTools.FieldRefAccess<MonsterAI, float>("m_timeSinceSensedTargetCreature");
        private static readonly System.Reflection.MethodInfo SetAlertedM = AccessTools.Method(typeof(BaseAI), "SetAlerted");

        /// <summary>敵ごとの「狙わない相手 → いつまで」。</summary>
        private static readonly Dictionary<MonsterAI, Dictionary<Character, float>> Ignore = new Dictionary<MonsterAI, Dictionary<Character, float>>();

        private struct Puff { public Vector3 Pos; public float At; }
        private static readonly List<Puff> Puffs = new List<Puff>();

        /// <summary>しゃがんでいる相手の見失うまでの秒（隠密 1→30・0.2→min）。</summary>
        internal static float LostSeconds(float stealth, float min)
        {
            float hidden = Mathf.Clamp01((1f - stealth) / 0.8f);
            return Mathf.Lerp(30f, Mathf.Clamp(min, 1f, 30f), hidden);
        }

        internal static void OnSmoke(Vector3 pos)
        {
            if (!StealthEscapeConfig.SmokeOn()) return;
            float delay = StealthEscapeConfig.F("seSmkD", StealthEscapeConfig.SmokeDelay);
            Puffs.Add(new Puff { Pos = pos, At = Time.time + delay });
            if (Puffs.Count > 64) Puffs.RemoveAt(0);
            FirstN.Log("se_smoke", 10, Tag + $"煙幕の煙が出た {pos}。{delay:0.#}秒後にまわりの敵の狙いを外す");
        }

        /// <summary>敵の UpdateTarget の後に呼ぶ（コマごとに1回だけ働く）: 時が来た煙を処理する。</summary>
        private static int _frame = -1;
        internal static void TickPuffs()
        {
            if (Puffs.Count == 0 || Time.frameCount == _frame) return;
            _frame = Time.frameCount;
            float r = StealthEscapeConfig.F("seSmkR", StealthEscapeConfig.SmokeRadius), ign = StealthEscapeConfig.F("seSmkI", StealthEscapeConfig.SmokeIgnore);
            for (int i = Puffs.Count - 1; i >= 0; i--)
            {
                Puff p = Puffs[i];
                if (Time.time < p.At) continue;
                Puffs.RemoveAt(i);
                int n = 0;
                foreach (BaseAI b in BaseAI.BaseAIInstances)
                {
                    MonsterAI ai = b as MonsterAI;
                    if (ai == null) continue;
                    Character me = ai.GetComponent<Character>();
                    if (me == null || me.IsBoss() || me.IsTamed() || me.IsDead()) continue;
                    ZNetView nv = ai.GetComponent<ZNetView>();
                    if (nv == null || !nv.IsValid() || !nv.IsOwner()) continue;
                    Character t = Target(ai);
                    if (t == null || !t.IsPlayer()) continue;
                    bool near = (me.transform.position - p.Pos).sqrMagnitude <= r * r || (t.transform.position - p.Pos).sqrMagnitude <= r * r;
                    if (!near) continue;
                    Drop(ai, t, ign);
                    n++;
                }
                Plugin.Log.LogInfo(Tag + $"煙幕で {n} 体の狙いを外した（半径 {r:0.#}m・{ign:0.#}秒は狙わない）");
            }
        }

        private static void Drop(MonsterAI ai, Character t, float sec)
        {
            Target(ai) = null;
            SinceSensed(ai) = 0f;
            try { SetAlertedM?.Invoke(ai, new object[] { false }); } catch { }
            if (sec <= 0f) return;
            if (!Ignore.TryGetValue(ai, out var d)) Ignore[ai] = d = new Dictionary<Character, float>();
            d[t] = Time.time + sec;
        }

        internal static bool Ignored(MonsterAI ai, Character t)
        {
            if (t == null || !Ignore.TryGetValue(ai, out var d) || !d.TryGetValue(t, out float until)) return false;
            if (Time.time < until) return true;
            d.Remove(t);
            if (d.Count == 0) Ignore.Remove(ai);
            return false;
        }

        internal static void Forgive(MonsterAI ai, Character attacker)
        {
            if (attacker != null && Ignore.TryGetValue(ai, out var d) && d.Remove(attacker) && d.Count == 0) Ignore.Remove(ai);
            if (Ignore.Count > 512) Ignore.Clear();
        }
    }

    [HarmonyPatch(typeof(MonsterAI), "UpdateTarget")]
    public static class StealthEscape_UpdateTarget
    {
        private static void Postfix(MonsterAI __instance, float dt, bool canHearTarget, bool canSeeTarget)
        {
            try
            {
                StealthEscape.TickPuffs();
                Character t = StealthEscape.Target(__instance);
                if (t == null || !t.IsPlayer()) return;
                if (StealthEscape.Ignored(__instance, t))
                {
                    StealthEscape.Target(__instance) = null;
                    return;
                }
                if (canHearTarget || canSeeTarget || !StealthEscapeConfig.On()) return;
                float stealth = t.GetStealthFactor();
                if (stealth >= 0.999f) return;   // しゃがんでいない＝バニラの 30 秒
                float lost = StealthEscape.LostSeconds(stealth, StealthEscapeConfig.F("seMin", StealthEscapeConfig.LostMinSeconds));
                // 30 秒で見失うバニラの数え方に、足りない分を足す（lost 秒で 30 に届く）
                StealthEscape.SinceSensed(__instance) += dt * (30f / lost - 1f);
            }
            catch (Exception e) { FirstN.Log("se_upd", 3, StealthEscape.Tag + "狙いの更新で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(MonsterAI), "OnDamaged")]
    public static class StealthEscape_OnDamaged
    {
        private static void Prefix(MonsterAI __instance, Character attacker)
        {
            try { StealthEscape.Forgive(__instance, attacker); }
            catch (Exception e) { FirstN.Log("se_dmg", 3, StealthEscape.Tag + "殴られたときに落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(SmokeSpawner), "Awake")]
    public static class StealthEscape_SmokeSpawner
    {
        private static void Postfix(SmokeSpawner __instance)
        {
            try
            {
                if (__instance == null || !__instance.enabled) return;
                string name = Utils.GetPrefabName(__instance.gameObject);
                foreach (string w in (ServerConfig.GetString("seSmkP", StealthEscapeConfig.SmokePrefabs?.Value ?? "") ?? "").Split(','))
                    if (w.Trim().Length > 0 && string.Equals(name, w.Trim(), StringComparison.OrdinalIgnoreCase)) { StealthEscape.OnSmoke(__instance.transform.position); return; }
            }
            catch (Exception e) { FirstN.Log("se_smk", 3, StealthEscape.Tag + "煙を見るところで落ちた: " + e.Message); }
        }
    }
}
