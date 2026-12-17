using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 草原の施策2「斧の木こり性能を一段ずつ引き上げる」（112_MeadowsAxe・meadows_design.md §1・[V-027]・[V-172]）。
    /// 「一段」＝1つ上の段階のバニラの斧の値（2026-10-30 作者決裁）。
    ///   はしご＝バニラの片手斧の伐採値: 石20・火打石30・青銅40・鉄50・黒金属60・ヨトゥン殺し70・ノルド90（GearDump の items.tsv で確認）。
    ///   各斧の伐採値を「今の値より大きい最初の段」にする（火打石30→40、mod の 47→50 など）。90 以上は上が無いのでそのまま。
    /// 🔴 除外: 両手持ちかつ伐採値 80 以上（ベルセルクルアクス80・mod の類似 84〜100。[V-172] 作者）。
    ///    伐採値 10 未満（木の斧・木のバトルアックス＝稽古用の1）も除く（石の斧が只で手に入るのを防ぐ・推奨で決めた）。
    /// 🔴 強化1段ごとの伸び（m_damagesPerLevel）は触らない。100_AutoCaps は伐採値を数えも縮めもしない（DmgSum・Scale）。
    /// </summary>
    internal static class MeadowsAxeConfig
    {
        public const string Section = "112_MeadowsAxe";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Ladder;
        public static ConfigEntry<float> ExcludeTwoHandedFrom;
        public static ConfigEntry<float> MinChop;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true, "全部の斧の伐採値を、1つ上の段階のバニラの斧の値に上げる。false なら mod の値のまま。");
            Ladder = config.Bind(Section, "Ladder", "20,30,40,50,60,70,90",
                "段のはしご（バニラの片手斧の伐採値: 石・火打石・青銅・鉄・黒金属・ヨトゥン殺し・ノルド）。今の値より大きい最初の段に上げる。");
            ExcludeTwoHandedFrom = config.Bind(Section, "ExcludeTwoHandedFrom", 80f, "両手持ちでこの伐採値以上の斧（双斧）は上げない（[V-172]）。");
            MinChop = config.Bind(Section, "MinChop", 10f, "この伐採値未満の斧（稽古用の木の斧など）は上げない。");

            ServerConfig.Register("maOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("maLad", () => Ladder.Value.Replace(";", ",").Replace(":", ","));
            ServerConfig.Register("maEx", () => ServerConfig.Num(ExcludeTwoHandedFrom.Value));
            ServerConfig.Register("maMin", () => ServerConfig.Num(MinChop.Value));
        }

        public static bool IsOn() => Enabled != null && ServerConfig.GetString("maOn", Enabled.Value ? "1" : "0") == "1";
        public static string Lad => ServerConfig.GetString("maLad", Ladder.Value);
        public static float Ex => ServerConfig.GetFloat("maEx", ExcludeTwoHandedFrom.Value);
        public static float Min => ServerConfig.GetFloat("maMin", MinChop.Value);
    }

    internal static class MeadowsAxe
    {
        internal const string Tag = "[MeadowsAxe] ";
        [NoCarry] private static readonly Dictionary<ItemDrop.ItemData.SharedData, float> _orig = global::Everheim.Orig.Shared("MeadowsAxe._orig", () => new Dictionary<ItemDrop.ItemData.SharedData, float>());
        private static string _appliedSig;
        private static float _nextCheck;

        private static List<float> ParseLadder(string s)
        {
            var l = new List<float>();
            foreach (string p in (s ?? "").Split(','))
                if (float.TryParse(p.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && v > 0f) l.Add(v);
            l.Sort();
            return l;
        }

        /// <summary>今の値より大きい最初の段。無ければ今の値のまま。</summary>
        internal static float NextStep(float chop, List<float> ladder)
        {
            foreach (float v in ladder) if (v > chop + 0.001f) return v;
            return chop;
        }

        private static bool IsWeapon(ItemDrop.ItemData.ItemType t) =>
            t == ItemDrop.ItemData.ItemType.OneHandedWeapon || t == ItemDrop.ItemData.ItemType.TwoHandedWeapon
            || t == ItemDrop.ItemData.ItemType.TwoHandedWeaponLeft;

        private static string Signature() =>
            MeadowsAxeConfig.IsOn() ? "1|" + MeadowsAxeConfig.Lad + "|" + ServerConfig.Num(MeadowsAxeConfig.Ex) + "|" + ServerConfig.Num(MeadowsAxeConfig.Min) : "0";

        internal static void Apply(ObjectDB db, string origin)
        {
            if (db == null || db.m_items == null || db.m_items.Count == 0 || MeadowsAxeConfig.Enabled == null) return;
            bool on = MeadowsAxeConfig.IsOn();
            List<float> ladder = ParseLadder(MeadowsAxeConfig.Lad);
            float ex = MeadowsAxeConfig.Ex, min = MeadowsAxeConfig.Min;
            int raised = 0, excluded = 0, top = 0;
            var sample = new List<string>();
            foreach (GameObject go in db.m_items)
            {
                ItemDrop idp = go != null ? go.GetComponent<ItemDrop>() : null;
                if (idp == null || idp.m_itemData == null) continue;
                ItemDrop.ItemData.SharedData s = idp.m_itemData.m_shared;
                if (s == null || s.m_skillType != Skills.SkillType.Axes || !IsWeapon(s.m_itemType)) continue;
                if (!_orig.TryGetValue(s, out float c0)) { c0 = s.m_damages.m_chop; _orig[s] = c0; }
                float c1 = c0;
                if (on && c0 >= min)
                {
                    bool twoHanded = s.m_itemType != ItemDrop.ItemData.ItemType.OneHandedWeapon;
                    if (twoHanded && c0 >= ex) excluded++;
                    else
                    {
                        c1 = NextStep(c0, ladder);
                        if (c1 > c0) { raised++; if (sample.Count < 6) sample.Add($"{go.name} {ServerConfig.Num(c0)}→{ServerConfig.Num(c1)}"); }
                        else top++;
                    }
                }
                s.m_damages.m_chop = c1;
            }
            _appliedSig = Signature();
            Plugin.Log.LogInfo(Tag + $"{origin}: on={(on ? 1 : 0)} 上げた={raised} 双斧で除外={excluded} 上が無い={top} 例: {string.Join("／", sample.ToArray())}");
        }

        internal static void OnUpdate()
        {
            if (Time.time < _nextCheck || _appliedSig == null) return;
            _nextCheck = Time.time + 1f;
            if (Signature() != _appliedSig) Apply(ObjectDB.instance, "設定の受信");
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_MeadowsAxe
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { MeadowsAxe.Apply(__instance, "ObjectDB の準備"); }
            catch (Exception e) { Plugin.Log.LogWarning(MeadowsAxe.Tag + "112_MeadowsAxe の適用に失敗した: " + e); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ObjectDB_CopyOtherDB_MeadowsAxe
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { MeadowsAxe.Apply(__instance, "ObjectDB の写し"); }
            catch (Exception e) { Plugin.Log.LogWarning(MeadowsAxe.Tag + "112_MeadowsAxe の適用に失敗した: " + e); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_MeadowsAxe
    {
        private static void Postfix()
        {
            try { MeadowsAxe.OnUpdate(); }
            catch (Exception e) { FirstN.Log("ma_upd", 3, MeadowsAxe.Tag + "当て直しで失敗: " + e.Message); }
        }
    }
}
