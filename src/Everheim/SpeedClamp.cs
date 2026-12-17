using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 101_SpeedClamp — ラベル C1（独自の速さ）への働きかけ（[V-313追記2]・docs/design/mod_coverage_requirements.md §3-2）。
    /// 作者の決裁（2026-10-29）: 「出口で消す」・残す例外は「なし」。
    ///   走り・歩きの速さ（Player.GetRunSpeedFactor / GetJogSpeedFactor）を、ゲーム本体の計算だけで出した値（逆パッチ）と比べ、
    ///   それより速ければ本体の値まで戻す。遅くする分（ZenCombat の弓を引く間 ×0.5 など）はそのまま通す。
    ///   今これで消えるもの: Exploration（探検100で +15%）・Lumberjacking（森の中 ×1.1）・SecondaryAttacks（しゃがみ ×2）。
    /// 🔴 本体の値には装備の移動補正（Player.GetEquipmentMovementModifier）が入る。装備の速さは上限と EpicLoot のパッチで別に縛っている。
    /// 🔴 Everheim が決めた速さ（影の一式の走り +40%・[V-225]）は本体の値に足してから比べる＝消さない。
    /// 🔴 後置きは、全 mod の Awake が済んだ後（FejdStartup.Awake）に一番低い優先度で当てる（他の mod の後置きより後に走らせるため）。
    /// </summary>
    internal static class SpeedClampConfig
    {
        public const string Section = "101_SpeedClamp";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> SelfTest;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、mod が上げた走り・歩きの速さを消す（ゲーム本体の計算の値まで戻す。遅くする分は残す）。ラベル C1 への働きかけ（[V-313追記2]）。");
            // 🔴 名前を SelfTest にしない: verify_boot.ps1 が `SelfTest = ` の行を全部 false に書き換える
            SelfTest = config.Bind(Section, "SpeedSelfTest", false,
                "検証専用。専用サーバー（複製）でだけ走る。身代わりのプレイヤーの探検スキルを 100 にして、縛る前・ゲーム本体・縛った後の速さを比べ、" +
                "`[SpeedClampCheck] PASS|FAIL|SKIP …` をログに出す。実運用では false のまま。");
            ServerConfig.Register("sclOn", () => Enabled.Value ? "1" : "0");
        }

        public static bool IsOn() => Enabled != null && ServerConfig.GetInt("sclOn", Enabled.Value ? 1 : 0) == 1;
    }

    /// <summary>ゲーム本体の計算だけの写し（他の mod のパッチが当たっていない元の中身）。</summary>
    [HarmonyPatch]
    internal static class SpeedClampVanilla
    {
        [HarmonyReversePatch]
        [HarmonyPatch(typeof(Player), "GetRunSpeedFactor")]
        public static float Run(Player instance) => throw new NotImplementedException("逆パッチが当たっていない");

        [HarmonyReversePatch]
        [HarmonyPatch(typeof(Player), "GetJogSpeedFactor")]
        public static float Jog(Player instance) => throw new NotImplementedException("逆パッチが当たっていない");
    }

    internal static class SpeedClamp
    {
        private const string Log = "[SpeedClamp]";
        internal const int Priority = -1000;   // HarmonyLib.Priority.Last（0）より後
        private static bool _patched;
        /// <summary>自己検査が「縛る前」の値を取る間だけ true。</summary>
        internal static bool Bypass;

        internal static void PatchLate(Harmony harmony)
        {
            if (_patched) return;
            _patched = true;
            foreach (string name in new[] { "GetRunSpeedFactor", "GetJogSpeedFactor" })
            {
                MethodInfo target = AccessTools.Method(typeof(Player), name);
                MethodInfo post = AccessTools.Method(typeof(SpeedClamp), name == "GetRunSpeedFactor" ? nameof(PostRun) : nameof(PostJog));
                if (target == null || post == null)
                {
                    Plugin.Log.LogWarning($"{Log} {name} が見つからない。縛らない");
                    continue;
                }
                harmony.Patch(target, postfix: new HarmonyMethod(post) { priority = Priority });
                Patches info = Harmony.GetPatchInfo(target);
                var others = new List<string>();
                bool last = true;
                foreach (Patch p in info.Postfixes)
                {
                    if (p.owner == harmony.Id && p.PatchMethod == post) continue;
                    others.Add(p.owner + "(" + p.priority + ")");
                    if (p.priority <= Priority) last = false;
                }
                foreach (Patch p in info.Prefixes) others.Add("前置き:" + p.owner);
                Plugin.Log.LogInfo($"{Log} Player.{name} の出口に当てた（優先度 {Priority}・{(last ? "最後に走る" : "🔴 同じか低い優先度の後置きがある")}）" +
                                   $" 同じメソッドの他の当て: {(others.Count == 0 ? "なし" : string.Join(", ", others.ToArray()))}");
            }

            // [V-313追記3] 状態異常の速さの出口（ラベル C3 への働きかけ）。入口の値は一番先の前置きで控え、出口は一番後の後置きで縛る。
            MethodInfo seTarget = AccessTools.Method(typeof(SEMan), nameof(SEMan.ApplyStatusEffectSpeedMods));
            if (seTarget == null) { Plugin.Log.LogWarning($"{Log} SEMan.ApplyStatusEffectSpeedMods が見つからない。状態異常の速さは縛らない"); return; }
            harmony.Patch(seTarget, prefix: new HarmonyMethod(AccessTools.Method(typeof(SpeedClamp), nameof(SePre))) { priority = 100000 });
            harmony.Patch(seTarget, postfix: new HarmonyMethod(AccessTools.Method(typeof(SpeedClamp), nameof(SePost))) { priority = Priority });
            Patches seInfo = Harmony.GetPatchInfo(seTarget);
            bool seLast = true, seFirst = true;
            var seOthers = new List<string>();
            foreach (Patch p in seInfo.Postfixes)
            {
                if (p.owner == harmony.Id && p.PatchMethod.Name == nameof(SePost)) continue;
                seOthers.Add("後置き:" + p.owner + "(" + p.priority + ")");
                if (p.priority <= Priority) seLast = false;
            }
            foreach (Patch p in seInfo.Prefixes)
            {
                if (p.owner == harmony.Id && p.PatchMethod.Name == nameof(SePre)) continue;
                seOthers.Add("前置き:" + p.owner + "(" + p.priority + ")");
                if (p.priority >= 100000) seFirst = false;
            }
            Plugin.Log.LogInfo($"{Log} SEMan.ApplyStatusEffectSpeedMods の入口と出口に当てた（{(seFirst && seLast ? "最初に控え・最後に縛る" : "🔴 順番が守れていない")}）" +
                               $" 同じメソッドの他の当て: {(seOthers.Count == 0 ? "なし" : string.Join(", ", seOthers.ToArray()))}");
        }

        // ---- 状態異常の速さ（ラベル C3） ----------------------------------------------------
        private static readonly AccessTools.FieldRef<SEMan, List<StatusEffect>> SeList =
            AccessTools.FieldRefAccess<SEMan, List<StatusEffect>>("m_statusEffects");
        private static readonly AccessTools.FieldRef<SEMan, Character> SeChar =
            AccessTools.FieldRefAccess<SEMan, Character>("m_character");
        private static HashSet<string> _decided;

        /// <summary>速さを許す状態異常: バニラの状態異常と、Everheim が値を決めた状態異常（戦乙女の羽衣の +12% など・GearTweaks）。</summary>
        internal static bool AllowedSe(StatusEffect se)
        {
            string n = se.name ?? "";
            if (n.EndsWith("(Clone)", StringComparison.Ordinal)) n = n.Substring(0, n.Length - 7);
            if (AutoCaps.VanillaStatusEffects.Contains(n)) return true;
            if (BlackForest.AllowsSpeed(n)) return true;   // 黒い森の発明「鹿の軸」の移動 +5%（[V-174] §3・120_BlackForest）
            if (MeadowsGear.AllowsSpeed(n)) return true;   // 鹿人の装束 +3%・狂猪の一式 +3%（111_MeadowsGear・2026-10-30 作者決裁）
            if (BlackForestLines.AllowsSpeed(n)) return true;   // 牙猪の「駆け抜け」+5%（125_BlackForestLines・2026-11-22 作者）
            if (Shukuchi.AllowsSpeed(n)) return true;      // 縮地 0.5秒 +20〜100%（108_SkillRanks・2026-11-19 作者）
            if (_decided == null || _decided.Count == 0) _decided = GearTweaks.DecidedStatusEffectNames();
            return _decided.Contains(n);
        }

        private static void SePre(float speed, out float __state) => __state = speed;

        private static void SePost(SEMan __instance, ref float speed, Vector3 dir, float __state)
        {
            if (Bypass || __instance == null || !SpeedClampConfig.IsOn() || AutoCaps.VanillaStatusEffects.Count == 0) return;
            float allowed = __state;
            List<StatusEffect> list = SeList(__instance);
            Character c = SeChar(__instance);
            var cut = new List<string>();
            try
            {
                foreach (StatusEffect se in list)
                {
                    if (se == null) continue;
                    if (AllowedSe(se)) se.ModifySpeed(__state, ref allowed, c, dir);
                    else cut.Add(se.name);
                }
            }
            catch (Exception e) { FirstN.Log("speedclamp_se_err", 3, $"{Log} 状態異常の速さを計算し直せなかった（縛らない）: {e.Message}"); return; }
            // 🔴 mod の状態異常が速くする分と遅くする分を両方持つときは、差し引きで速くなった分だけ消す（遅くする分は残る）。
            if (speed > allowed + 1e-4f)
            {
                FirstN.Log("speedclamp_se", 3,
                    $"{Log} 状態異常の速さを戻した: mod 込み {speed:0.###} → 許す分だけ {allowed:0.###}（外した状態異常: {string.Join(", ", cut.ToArray())}）");
                speed = allowed;
            }
        }

        private static void PostRun(Player __instance, ref float __result) => Clamp(__instance, ref __result, true);
        private static void PostJog(Player __instance, ref float __result) => Clamp(__instance, ref __result, false);

        private static void Clamp(Player p, ref float result, bool run)
        {
            if (Bypass || p == null) return;
            // 105_SkillSystem の敏捷（1点 +0.15%・2026-11-14 作者）は Everheim が決めた速さ。mod 込みの値と許す値の両方に掛ける。
            float agi = 1f;
            try { agi = SkillSystem.SpeedMultiplier(p); } catch { agi = 1f; }
            result *= agi;
            if (!SpeedClampConfig.IsOn()) return;
            float v;
            try
            {
                v = run ? SpeedClampVanilla.Run(p) : SpeedClampVanilla.Jog(p);
                // Everheim が決めた速さは許す側に入れる。影の一式の「素手か納刀で走ると +40%」（[V-225]・76_ShadowSet）。
                // 🔴 Everheim に速さを変える後置きを足したら、ここにも足す（labels.tsv の C5 に Player.Get*SpeedFactor が出る）。
                if (run) ShadowSet.ModifyRunSpeedFactor(p, ref v);
                v *= agi;
            }
            catch (Exception e) { FirstN.Log("speedclamp_err", 3, $"{Log} 本体の値を取れなかった（縛らない）: {e.Message}"); return; }
            if (result > v + 1e-4f)
            {
                FirstN.Log(run ? "speedclamp_run" : "speedclamp_jog", 1,
                    $"{Log} {(run ? "走り" : "歩き")}の速さを本体の値へ戻した: mod 込み {result:0.###} → 本体 {v:0.###}");
                result = v;
            }
        }
    }

    /// <summary>全 mod の Awake が済んだ後に、出口の後置きを当てる。</summary>
    [HarmonyPatch(typeof(FejdStartup), "Awake")]
    public static class FejdStartup_Awake_SpeedClamp
    {
        private static void Postfix()
        {
            try { SpeedClamp.PatchLate(Plugin.HarmonyInstance); }
            catch (Exception e) { Plugin.Log.LogWarning($"[SpeedClamp] 当てられなかった: {e}"); }
        }
    }

    /// <summary>専用サーバーには FejdStartup が無いので、ワールドの準備で当てる。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_SpeedClamp
    {
        private static void Postfix()
        {
            try { SpeedClamp.PatchLate(Plugin.HarmonyInstance); }
            catch (Exception e) { Plugin.Log.LogWarning($"[SpeedClamp] 当てられなかった: {e}"); }
        }
    }

    /// <summary>
    /// 自己検査（検証専用・専用サーバーだけ・1回の起動で1回）。ログの形: `[SpeedClampCheck] PASS|FAIL|SKIP <条件>: …` と最後に `done pass=<n> fail=<m>`。
    /// 身代わりのプレイヤーは TickProbe と同じ道（ZNetView.m_initZDO を渡す＝持ち主でない Awake）で作り、終わったら消す。
    /// </summary>
    internal static class SpeedClampSelfTest
    {
        private const string Tag = "[SpeedClampCheck] ";
        private static bool _done;
        private static float _readyAt = -1f;
        private static int _pass, _fail;

        private static void Out(string kind, string what, string detail)
        {
            if (kind == "PASS") _pass++;
            if (kind == "FAIL") _fail++;
            Plugin.Log.LogInfo($"{Tag}{kind} {what}: {detail}");
        }

        internal static void OnSceneUpdate()
        {
            if (_done) return;
            if (SpeedClampConfig.SelfTest == null || !SpeedClampConfig.SelfTest.Value) { _done = true; return; }
            if (ZNet.instance == null || ZNetScene.instance == null || ObjectDB.instance == null || ObjectDB.instance.m_items.Count == 0) return;
            if (!ZNet.instance.IsDedicated()) { _done = true; return; }
            if (_readyAt < 0f) { _readyAt = Time.realtimeSinceStartup; return; }
            if (Time.realtimeSinceStartup - _readyAt < 5f) return;
            _done = true;
            GameObject go = null;
            try
            {
                GameObject prefab = Game.instance != null && Game.instance.m_playerPrefab != null ? Game.instance.m_playerPrefab : ZNetScene.instance.GetPrefab("Player");
                go = MakePlayer(prefab, new Vector3(0f, 520f, 0f));
                Player p = go.GetComponent<Player>();
                MethodInfo run = AccessTools.Method(typeof(Player), "GetRunSpeedFactor");
                MethodInfo jog = AccessTools.Method(typeof(Player), "GetJogSpeedFactor");
                float Call(MethodInfo m) => (float)m.Invoke(p, null);

                float r0 = Call(run), j0 = Call(jog);
                p.GetSkills().CheatRaiseSkill("Exploration", 100f, false);
                SpeedClamp.Bypass = true;
                float rm, jm;
                try { rm = Call(run); jm = Call(jog); } finally { SpeedClamp.Bypass = false; }
                float rv = SpeedClampVanilla.Run(p), jv = SpeedClampVanilla.Jog(p);
                float rc = Call(run), jc = Call(jog);
                Plugin.Log.LogInfo($"{Tag}値 走り: 探検0 {r0:0.###}／探検100 mod 込み {rm:0.###}／本体 {rv:0.###}／縛った後 {rc:0.###}" +
                                   $"  歩き: 探検0 {j0:0.###}／mod 込み {jm:0.###}／本体 {jv:0.###}／縛った後 {jc:0.###}");
                if (rm > rv + 1e-4f || jm > jv + 1e-4f) Out("PASS", "mod が速さを上げている（縛る相手がいる）", $"走り {rm:0.###}>{rv:0.###} または 歩き {jm:0.###}>{jv:0.###}");
                else Out("SKIP", "mod が速さを上げている", "探検100でも本体の値と同じ（Exploration が無い・式が違う）");
                bool okR = Mathf.Abs(rc - Mathf.Min(rm, rv)) < 1e-4f, okJ = Mathf.Abs(jc - Mathf.Min(jm, jv)) < 1e-4f;
                Out(okR ? "PASS" : "FAIL", "走り＝min(mod 込み, 本体)", $"{rc:0.###}（期待 {Mathf.Min(rm, rv):0.###}）");
                Out(okJ ? "PASS" : "FAIL", "歩き＝min(mod 込み, 本体)", $"{jc:0.###}（期待 {Mathf.Min(jm, jv):0.###}）");

                // [V-313追記3] 状態異常の速さ（C3）。1つずつ付けて ApplyStatusEffectSpeedMods(1) を比べ、外してから次へ。
                SEMan seman = p.GetSEMan();
                var cases = new List<KeyValuePair<StatusEffect, bool>>   // 状態異常, 許すか
                {
                    new KeyValuePair<StatusEffect, bool>(ObjectDB.instance.GetStatusEffect("Happy".GetStableHashCode()), false),
                    new KeyValuePair<StatusEffect, bool>(ObjectDB.instance.GetStatusEffect("SEBoarBerserkerSetHTD".GetStableHashCode()), MeadowsGear.AllowsSpeed("SEBoarBerserkerSetHTD")),   // 111_MeadowsGear が +3% に下げて残す
                    new KeyValuePair<StatusEffect, bool>(ObjectDB.instance.GetStatusEffect("GP_Moder".GetStableHashCode()), true),   // バニラ（モデルの力・+10%）
                };
                foreach (KeyValuePair<StatusEffect, bool> c in cases)
                {
                    if (c.Key == null) { Out("SKIP", "状態異常の速さ", "状態異常が見つからない（mod が無い）"); continue; }
                    string nm = c.Key.name;
                    StatusEffect added = seman.AddStatusEffect(c.Key, true);
                    float m = 1f, cl = 1f;
                    SpeedClamp.Bypass = true;
                    try { seman.ApplyStatusEffectSpeedMods(ref m, Vector3.forward); } finally { SpeedClamp.Bypass = false; }
                    seman.ApplyStatusEffectSpeedMods(ref cl, Vector3.forward);
                    seman.RemoveStatusEffect(c.Key.NameHash(), true);
                    bool allowed = SpeedClamp.AllowedSe(c.Key);
                    float expect = c.Value ? m : Mathf.Min(m, 1f);
                    string detail = $"{nm}: mod 込み {m:0.###} → 縛った後 {cl:0.###}（期待 {expect:0.###}・許す={(allowed ? "はい" : "いいえ")}・付いた={(added != null ? "はい" : "いいえ")}）";
                    if (added == null || m <= 1f + 1e-4f) Out("SKIP", "状態異常の速さ", detail + " ＝速さを上げていない");
                    else Out(allowed == c.Value && Mathf.Abs(cl - expect) < 1e-4f ? "PASS" : "FAIL", c.Value ? "状態異常の速さ（許す）" : "状態異常の速さ（消す）", detail);
                }
            }
            catch (Exception e) { Out("FAIL", "例外", e.ToString()); }
            finally
            {
                try { if (go != null) ZNetScene.instance.Destroy(go); } catch { }
                Plugin.Log.LogInfo($"{Tag}done pass={_pass} fail={_fail}");
            }
        }

        internal static GameObject MakePlayer(GameObject prefab, Vector3 pos, long id = 222L, string name = "EvSpeedProbe")
        {
            int hash = prefab.name.GetStableHashCode();
            ZDO zdo = ZDOMan.instance.CreateNewZDO(pos, hash);
            bool prevUse = ZNetView.m_useInitZDO;
            ZDO prevInit = ZNetView.m_initZDO;
            GameObject go;
            try
            {
                zdo.Persistent = false;
                zdo.SetPrefab(hash);
                zdo.SetOwner(0L);
                ZNetView.m_useInitZDO = true;
                ZNetView.m_initZDO = zdo;
                go = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.identity);
            }
            finally
            {
                ZNetView.m_initZDO = prevInit;
                ZNetView.m_useInitZDO = prevUse;
                zdo.SetOwner(ZDOMan.GetSessionID());
            }
            go.GetComponent<Player>().SetPlayerID(id, name);
            return go;
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_SpeedClampSelfTest
    {
        private static void Postfix()
        {
            try { SpeedClampSelfTest.OnSceneUpdate(); }
            catch (Exception e) { FirstN.Log("speedclamp_test", 1, $"[SpeedClampCheck] FAIL 例外: {e}"); }
        }
    }
}
