using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 102_DamageNet — ラベル C2（独自のダメージ）の安全網（[V-313追記4]・docs/design/mod_coverage_requirements.md §4）。
    /// 作者の決裁（2026-10-29）: C2 は「蛇口を Everheim が持つ」（mod ごとの cfg・yml・JSON の数字を Everheim が決める）、
    /// あわせて「極端な1撃だけ切る」安全網を入れる。
    ///   プレイヤーの攻撃が相手に届いた入口（Character.RPC_Damage の前置き・一番最後）で、1撃の合計（伐採・採掘を除く）が
    ///   「持っている武器の段階の上限（AutoCaps の武器の上限）× Factor（既定 12 ＝ナイフの不意打ち ×6 × よろめき ×2）」を超えていたら、
    ///   全種類を同じ割合で上限まで縮め、ログと `auto/damage_net.tsv` に残す。
    /// 🔴 バニラの不意打ち・よろめきの倍率は RPC_Damage の本体の中で掛かる＝この入口より後。だから普段の戦闘には触れない。
    /// 🔴 武器は攻撃者の ZDO の右手・左手の品（VisEquipment が書く）から引く。段階が分からない・素手のときは一番上（極北）の上限を使う。
    /// 🔴 届かないもの: RPC_Damage より後（ApplyDamage）で上げる mod。生き物（召喚を含む）の攻撃。
    /// </summary>
    internal static class DamageNetConfig
    {
        public const string Section = "102_DamageNet";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> Factor;
        public static ConfigEntry<bool> SelfTest;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、プレイヤーの1撃が「武器の段階の上限 × Factor」を超えたら上限まで縮める（極端な1撃だけ切る安全網）。ラベル C2 への働きかけ（[V-313追記4]）。");
            Factor = config.Bind(Section, "Factor", 12f,
                "武器の段階の上限に掛ける倍率。既定 12 ＝ナイフの不意打ち ×6 × よろめき中 ×2（どちらもこの判定より後で掛かるので、さらに余裕がある）。");
            // 🔴 名前を SelfTest にしない: verify_boot.ps1 が `SelfTest = ` の行を全部 false に書き換える
            SelfTest = config.Bind(Section, "DamageNetSelfTest", false,
                "検証専用。専用サーバー（複製）でだけ走る。身代わりのプレイヤーに武器を持たせて極端な1撃・ふつうの1撃を判定し、" +
                "`[DamageNetCheck] PASS|FAIL|SKIP …` をログに出す。実運用では false のまま。");
            ServerConfig.Register("dnOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("dnF", () => Factor.Value.ToString(CultureInfo.InvariantCulture));
        }

        public static bool IsOn() => Enabled != null && ServerConfig.GetInt("dnOn", Enabled.Value ? 1 : 0) == 1;

        public static float GetFactor()
        {
            string s = Factor == null ? "12" : ServerConfig.GetString("dnF", Factor.Value.ToString(CultureInfo.InvariantCulture));
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) && f > 0f ? f : 12f;
        }
    }

    internal static class DamageNet
    {
        internal const string Log = "[DamageNet]";
        private static bool _patched;
        private static int _count;

        internal static void PatchLate(Harmony harmony)
        {
            if (_patched) return;
            _patched = true;
            MethodInfo target = AccessTools.Method(typeof(Character), "RPC_Damage");
            MethodInfo pre = AccessTools.Method(typeof(DamageNet), nameof(Pre));
            if (target == null || pre == null) { Plugin.Log.LogWarning($"{Log} Character.RPC_Damage が見つからない。切らない"); return; }
            harmony.Patch(target, prefix: new HarmonyMethod(pre) { priority = SpeedClamp.Priority });
            Patches info = Harmony.GetPatchInfo(target);
            var others = new List<string>();
            bool last = true;
            foreach (Patch p in info.Prefixes)
            {
                if (p.owner == Plugin.PluginGuid) continue;
                others.Add($"{p.owner}({p.priority})");
                if (p.priority <= SpeedClamp.Priority) last = false;
            }
            Plugin.Log.LogInfo($"{Log} Character.RPC_Damage の入口に当てた（{(last ? "最後に走る" : "同じか低い優先度の前置きがある")}）" +
                               $" 同じメソッドの他の前置き: {(others.Count == 0 ? "-" : string.Join(" ", others.ToArray()))}");
        }

        private static void Pre(Character __instance, HitData hit)
        {
            try { Clamp(__instance, hit, out _, out _, out _); }
            catch (Exception e) { FirstN.Log("damagenet", 3, $"{Log} 判定で落ちた: {e}"); }
        }

        /// <summary>切ったら true。before・limit は1撃の合計と許す上限、weapon は上限を引いた武器（素手・不明は "-"）。</summary>
        internal static bool Clamp(Character target, HitData hit, out float before, out float limit, out string weapon)
        {
            before = 0f; limit = 0f; weapon = "-";
            if (!DamageNetConfig.IsOn() || hit == null || target == null) return false;
            Character attacker = hit.GetAttacker();
            if (!(attacker is Player)) return false;
            before = Sum(hit.m_damage);
            if (before <= 0f) return false;
            ZNetView nv = attacker.GetComponent<ZNetView>();
            ZDO zdo = nv != null ? nv.GetZDO() : null;
            float cap = -1f;
            string tier = "-";
            if (zdo != null)
                foreach (int h in new[] { zdo.GetInt(ZDOVars.s_rightItem), zdo.GetInt(ZDOVars.s_leftItem) })
                {
                    if (h == 0 || !AutoCaps.WeaponCapOfHash(h, out float c, out string t, out string name)) continue;
                    if (c > cap) { cap = c; tier = t; weapon = name; }
                }
            if (cap <= 0f) { cap = AutoCaps.TopWeaponCap(out tier); }
            limit = cap * DamageNetConfig.GetFactor();
            if (before <= limit) return false;
            float f = limit / before;
            HitData.DamageTypes d = hit.m_damage;
            d.m_damage *= f; d.m_blunt *= f; d.m_slash *= f; d.m_pierce *= f; d.m_fire *= f;
            d.m_frost *= f; d.m_lightning *= f; d.m_poison *= f; d.m_spirit *= f;   // 伐採・採掘は触らない
            hit.m_damage = d;
            _count++;
            string who = attacker is Player pl ? pl.GetPlayerName() : attacker.name;
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\t{who}\t{weapon}\t{tier}\t{Utils.GetPrefabName(target.gameObject)}\t{before:0.#}\t{limit:0.#}";
            FirstN.Log("damagenet_cut", 20, $"{Log} 極端な1撃を切った: {who}（{weapon}・{tier}）→ {Utils.GetPrefabName(target.gameObject)}  {before:0.#} → {limit:0.#}（{_count} 件目）");
            try
            {
                string path = Path.Combine(AutoCaps.Dir, "damage_net.tsv");
                Directory.CreateDirectory(AutoCaps.Dir);
                if (!File.Exists(path)) File.WriteAllText(path, "time\tattacker\tweapon\ttier\ttarget\tbefore\tlimit\n");
                File.AppendAllText(path, line + "\n");
            }
            catch (Exception e) { FirstN.Log("damagenet_tsv", 1, $"{Log} damage_net.tsv に書けなかった: {e.Message}"); }
            return true;
        }

        internal static float Sum(HitData.DamageTypes d) =>
            d.m_damage + d.m_blunt + d.m_slash + d.m_pierce + d.m_fire + d.m_frost + d.m_lightning + d.m_poison + d.m_spirit;
    }

    [HarmonyPatch(typeof(FejdStartup), "Awake")]
    public static class FejdStartup_Awake_DamageNet
    {
        private static void Postfix()
        {
            try { DamageNet.PatchLate(Plugin.HarmonyInstance); }
            catch (Exception e) { Plugin.Log.LogWarning($"[DamageNet] 当てられなかった: {e}"); }
        }
    }

    /// <summary>専用サーバーには FejdStartup が無いので、ワールドの準備で当てる。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_DamageNet
    {
        private static void Postfix()
        {
            try { DamageNet.PatchLate(Plugin.HarmonyInstance); }
            catch (Exception e) { Plugin.Log.LogWarning($"[DamageNet] 当てられなかった: {e}"); }
        }
    }

    /// <summary>
    /// 自己検査（検証専用・専用サーバーだけ・1回の起動で1回）。ログの形: `[DamageNetCheck] PASS|FAIL|SKIP <条件>: …` と最後に `done pass=<n> fail=<m>`。
    /// 身代わりのプレイヤー（攻撃者）は SpeedClamp の自己検査と同じ道で作り、ZDO の右手に武器を書いて判定する。相手は同じ身代わり（Clamp は相手の中身を見ない）。
    /// </summary>
    internal static class DamageNetSelfTest
    {
        private const string Tag = "[DamageNetCheck] ";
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
            if (DamageNetConfig.SelfTest == null || !DamageNetConfig.SelfTest.Value) { _done = true; return; }
            if (ZNet.instance == null || ZNetScene.instance == null || ObjectDB.instance == null || ObjectDB.instance.m_items.Count == 0) return;
            if (!ZNet.instance.IsDedicated()) { _done = true; return; }
            if (_readyAt < 0f) { _readyAt = Time.realtimeSinceStartup; return; }
            if (Time.realtimeSinceStartup - _readyAt < 6f) return;   // AutoCaps の1回目（1秒おき）が済んでから
            _done = true;
            GameObject go = null;
            try
            {
                GameObject prefab = Game.instance != null && Game.instance.m_playerPrefab != null ? Game.instance.m_playerPrefab : ZNetScene.instance.GetPrefab("Player");
                go = SpeedClampSelfTest.MakePlayer(prefab, new Vector3(0f, 540f, 0f), 223L, "EvDamageProbe");
                Player p = go.GetComponent<Player>();
                ZDO zdo = p.GetComponent<ZNetView>().GetZDO();
                float factor = DamageNetConfig.GetFactor();

                HitData Hit(float slash) { var h = new HitData { m_attacker = zdo.m_uid }; h.m_damage.m_slash = slash; h.m_damage.m_chop = 50f; return h; }
                void Case(string what, string weaponPrefab, float slash, bool expectCut, float expectLimit)
                {
                    zdo.Set(ZDOVars.s_rightItem, string.IsNullOrEmpty(weaponPrefab) ? 0 : weaponPrefab.GetStableHashCode());
                    zdo.Set(ZDOVars.s_leftItem, 0);
                    HitData h = Hit(slash);
                    bool cut = DamageNet.Clamp(p, h, out float before, out float limit, out string weapon);
                    float after = DamageNet.Sum(h.m_damage);
                    bool ok = cut == expectCut && (expectCut ? Mathf.Abs(after - expectLimit) < 0.5f && Mathf.Abs(limit - expectLimit) < 0.5f : Mathf.Abs(after - slash) < 1e-3f)
                              && Mathf.Abs(h.m_damage.m_chop - 50f) < 1e-3f;
                    Out(ok ? "PASS" : "FAIL", what,
                        $"武器 {weapon}・1撃 {before:0.#} → {after:0.#}（許す上限 {limit:0.#}・期待 {(expectCut ? expectLimit.ToString("0.#") : "そのまま")}・伐採 {h.m_damage.m_chop:0.#}）");
                }

                if (!AutoCaps.WeaponCapOfHash("SwordIron".GetStableHashCode(), out float ironCap, out string ironTier, out _))
                    Out("FAIL", "鉄の剣の段階", "AutoCaps の武器の表に無い（AutoCaps がまだ走っていない）");
                else
                {
                    Case($"極端な1撃は切る（鉄の剣・{ironTier}）", "SwordIron", 1e6f, true, ironCap * factor);
                    Case("ふつうの1撃は触らない（鉄の剣）", "SwordIron", 100f, false, 0f);
                }
                float top = AutoCaps.TopWeaponCap(out string topTier);
                Case($"素手は一番上の段階（{topTier}）の上限で切る", null, 1e6f, true, top * factor);

                HitData nobody = new HitData();
                nobody.m_damage.m_slash = 1e6f;
                bool cutNobody = DamageNet.Clamp(p, nobody, out _, out _, out _);
                Out(!cutNobody ? "PASS" : "FAIL", "攻撃者がプレイヤーでない1撃は触らない", $"1撃 {DamageNet.Sum(nobody.m_damage):0.#}");

                MethodInfo target = AccessTools.Method(typeof(Character), "RPC_Damage");
                Patches info = Harmony.GetPatchInfo(target);
                bool hooked = false;
                if (info != null) foreach (Patch x in info.Prefixes) if (x.owner == Plugin.PluginGuid && x.PatchMethod.Name == "Pre") hooked = true;
                Out(hooked ? "PASS" : "FAIL", "Character.RPC_Damage の入口に当たっている", hooked ? "当たっている" : "当たっていない");
            }
            catch (Exception e) { Out("FAIL", "例外", e.ToString()); }
            finally
            {
                try { if (go != null) ZNetScene.instance.Destroy(go); } catch { }
                Plugin.Log.LogInfo($"{Tag}done pass={_pass} fail={_fail}");
            }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_DamageNetSelfTest
    {
        private static void Postfix()
        {
            try { DamageNetSelfTest.OnSceneUpdate(); }
            catch (Exception e) { FirstN.Log("damagenet_test", 1, $"[DamageNetCheck] FAIL 例外: {e}"); }
        }
    }
}
