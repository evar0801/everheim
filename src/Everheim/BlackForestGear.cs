using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 黒い森の防具の素材の筋（124_BlackForestGear・docs/帯/02_黒い森/決裁.md・[V-174] §2①・2026-11-19 作者「一旦、前段を食わせる推奨案で作って。」）。
    ///
    /// 黒い森の防具を作るとき、同じ部位の前段の防具を1つ素材にする（ほかの素材の量は今のまま）:
    ///   重い鎧（重い青銅・古代・トロル狩り・蛮族・戦士・荘厳な兜）← 青銅の同じ部位
    ///   軽い鎧（猟師・牙猪）← トロル革の同じ部位
    ///   族長・里織り・族長の頭飾り ← 草原の革の同じ部位
    /// 盗賊（トロル革）・略奪者（青銅）・サークレットの派生は、元の mod が既に前段を食うので触らない。
    /// 前段は最大まで強化したものしか使えない（71_MaxQualityLock が持つ）。
    /// 🔴 Therzie はサーバーの設定が届いたときなどにレシピを作り直すので、5秒おきに見回って、前段が抜けていれば当て直す。
    /// </summary>
    internal static class BlackForestGearConfig
    {
        public const string Section = "124_BlackForestGear";

        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "黒い森の防具を作るとき、同じ部位の前段の防具（青銅・トロル革・草原の革）を1つ素材にする。false なら mod の素材のまま。");
            ServerConfig.Register("bfgOn", () => Enabled.Value ? "1" : "0");
        }

        public static bool IsOn() => Enabled != null && ServerConfig.GetString("bfgOn", Enabled.Value ? "1" : "0") == "1";
    }

    internal static class BlackForestGear
    {
        internal const string Tag = "[Everheim/黒い森の素材] ";

        private const string BronzeHelm = "HelmetBronze", BronzeChest = "ArmorBronzeChest", BronzeLegs = "ArmorBronzeLegs";
        private const string TrollHelm = "HelmetTrollLeather", TrollChest = "ArmorTrollLeatherChest", TrollLegs = "ArmorTrollLeatherLegs";
        private const string LeatherHelm = "HelmetLeather", LeatherChest = "ArmorLeatherChest", LeatherLegs = "ArmorLeatherLegs";

        /// <summary>作る物 → 素材にする前段（1つ）。</summary>
        internal static readonly Dictionary<string, string> Prev = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // 重い鎧 ← 青銅
            { "heavybronzehelm", BronzeHelm }, { "heavybronzechest", BronzeChest }, { "heavybronzelegs", BronzeLegs },
            { "ancienthelm", BronzeHelm }, { "ancientchest", BronzeChest }, { "ancientlegs", BronzeLegs },
            { "bronzetrollhelm", BronzeHelm }, { "trollchest", BronzeChest }, { "trolllegs", BronzeLegs },
            { "ArmorWarriorHelmet", BronzeHelm }, { "ArmorWarriorChest", BronzeChest }, { "ArmorWarriorLegs", BronzeLegs },
            { "trollhelm", BronzeHelm },
            // 軽い鎧 ← トロル革
            { "HelmetHunter_TW", TrollHelm }, { "ArmorHunterChest_TW", TrollChest }, { "ArmorHunterLegs_TW", TrollLegs },
            { "HelmetRazorback_TW", TrollHelm }, { "ArmorRazorbackChest_TW", TrollChest }, { "ArmorRazorbackLegs_TW", TrollLegs },
            // 2026-11-22 蛮族は剣の軽い鎧にしたので、トロル革の側へ移した（125_BlackForestLines）
            { "ArmorBarbarianBronzeHelmetJD", TrollHelm }, { "ArmorBarbarianBronzeChestJD", TrollChest }, { "ArmorBarbarianBronzeLegsJD", TrollLegs },
            // 族長・里織り・頭飾り ← 草原の革
            { "chiefchest", LeatherChest }, { "chieflegs", LeatherLegs },
            { "chiefhelmdeer", LeatherHelm }, { "chiefhelmboar", LeatherHelm },
            { "9bchest", LeatherChest }, { "9bGreaves", LeatherLegs },
        };

        /// <summary>
        /// 2つ目の前段と、品質を問わない品（2026-11-22 作者「次に青銅装備(Q1でもいい)とトロル装備(Q1でもいい)を融合して、トロル狩りの鎧を作れるようにする。」）。
        /// トロル狩りの鎧は 青銅＋トロル革 の同じ部位を1つずつ食う。どちらも品質1でよい（71_MaxQualityLock.AnyQuality）。
        /// </summary>
        internal static readonly Dictionary<string, string> Prev2 = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "bronzetrollhelm", TrollHelm }, { "trollchest", TrollChest }, { "trolllegs", TrollLegs },
        };
        internal static readonly HashSet<string> AnyQualityProducts = new HashSet<string>(StringComparer.Ordinal) { "bronzetrollhelm", "trollchest", "trolllegs" };

        [NoCarry] private static readonly Dictionary<Recipe, Piece.Requirement[]> _orig = global::Everheim.Orig.Shared("BlackForestGear._orig", () => new Dictionary<Recipe, Piece.Requirement[]>());
        private static string _appliedSig;
        private static float _nextCheck, _nextScan;

        private static string Signature() => BlackForestGearConfig.IsOn() ? "1" : "0";

        private static bool HasPrev(Recipe r, string prev)
        {
            if (r.m_resources == null) return false;
            foreach (Piece.Requirement q in r.m_resources)
                if (q != null && q.m_resItem != null && q.m_resItem.gameObject.name == prev) return true;
            return false;
        }

        internal static void Apply(ObjectDB db, string origin, bool quietIfNone = false)
        {
            if (db == null || db.m_recipes == null || db.m_items == null || db.m_items.Count == 0 || BlackForestGearConfig.Enabled == null) return;
            bool on = BlackForestGearConfig.IsOn();
            int n = 0, restored = 0;
            var found = new HashSet<string>(StringComparer.Ordinal);
            var missing = new List<string>();

            foreach (Recipe r in db.m_recipes)
            {
                if (r == null || r.m_item == null) continue;
                string name = r.m_item.gameObject.name;
                if (!Prev.TryGetValue(name, out string prev)) continue;
                found.Add(name);
                if (!_orig.ContainsKey(r)) _orig[r] = r.m_resources != null ? (Piece.Requirement[])r.m_resources.Clone() : new Piece.Requirement[0];
                if (!on)
                {
                    if (!ReferenceEquals(r.m_resources, _orig[r])) { r.m_resources = _orig[r]; restored++; }
                    continue;
                }
                Prev2.TryGetValue(name, out string prev2);
                foreach (string pv in prev2 != null ? new[] { prev, prev2 } : new[] { prev })
                {
                    if (HasPrev(r, pv)) continue;
                    GameObject ig = db.GetItemPrefab(pv);
                    ItemDrop res = ig != null ? ig.GetComponent<ItemDrop>() : null;
                    if (res == null) { missing.Add(pv); continue; }
                    var list = new List<Piece.Requirement>();
                    list.Add(new Piece.Requirement { m_resItem = res, m_amount = 1, m_amountPerLevel = 0, m_recover = true });
                    if (r.m_resources != null) list.AddRange(r.m_resources);
                    r.m_resources = list.ToArray();
                    n++;
                }
                if (AnyQualityProducts.Contains(name) && r.m_resources != null)
                    foreach (Piece.Requirement q in r.m_resources)
                        if (q != null && q.m_resItem != null && (q.m_resItem.gameObject.name == prev || q.m_resItem.gameObject.name == prev2))
                            MaxQualityLock.AnyQuality.Add(q);
            }

            _appliedSig = Signature();
            if (quietIfNone && n == 0 && restored == 0 && missing.Count == 0) return;
            foreach (string k in Prev.Keys) if (!found.Contains(k)) missing.Add(k);
            Plugin.Log.LogInfo(Tag + $"{origin}: on={(on ? 1 : 0)} 前段を足した {n}件・戻した {restored}件（表 {Prev.Count}件）"
                               + (missing.Count > 0 ? "（見つからない: " + string.Join(",", missing.ToArray()) + "）" : ""));
        }

        /// <summary>1秒おきにサーバーの値の変化を、5秒おきにレシピの作り直しを見て当て直す。</summary>
        internal static void OnUpdate()
        {
            if (_appliedSig == null || Time.time < _nextCheck) return;
            _nextCheck = Time.time + 1f;
            if (Signature() != _appliedSig) { Apply(ObjectDB.instance, "設定の受信"); return; }
            if (Time.time < _nextScan) return;
            _nextScan = Time.time + 5f;
            Apply(ObjectDB.instance, "見回り", quietIfNone: true);
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_BlackForestGear
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { BlackForestGear.Apply(__instance, "ObjectDB の準備"); }
            catch (Exception e) { Plugin.Log.LogWarning(BlackForestGear.Tag + "124_BlackForestGear の適用に失敗した: " + e); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ObjectDB_CopyOtherDB_BlackForestGear
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { BlackForestGear.Apply(__instance, "ObjectDB の写し"); }
            catch (Exception e) { Plugin.Log.LogWarning(BlackForestGear.Tag + "124_BlackForestGear の適用に失敗した: " + e); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_BlackForestGear
    {
        private static void Postfix()
        {
            try { BlackForestGear.OnUpdate(); }
            catch (Exception e) { FirstN.Log("bfg_upd", 3, BlackForestGear.Tag + "当て直しで失敗: " + e.Message); }
        }
    }
}
