using System;
using System.Collections.Generic;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 灰の地の品の見分け（`171_AshlandsForge` と `170_AshlandsHeat` が共有する・設計 docs/design/ashlands_heat.md §3）。
    ///
    ///   ・灰の地の品＝レシピに炎金（cfg `171_AshlandsForge.HeatMaterials`）を使い、極北の素材（`ExcludeMaterials`）を使わない品（[V-193] の「炎金を使うもの」）。
    ///   ・熱を持つ武器・盾＝灰の地の品のうち、種類（`KindOf`）が None でないもの＋ cfg `170_AshlandsHeat.ExtraWeapons` − `ExcludeWeapons`。
    ///
    /// 見分けは SharedData の参照で持つ（インベントリの品も、製作画面のレシピの品も、同じ prefab の SharedData を指す）。
    /// ObjectDB のレシピの数か cfg の値が変わったら数え直す（mod が後からレシピを足すため）。
    /// </summary>
    internal static class AshlandsItems
    {
        internal enum Kind { None, Sword, Greatsword, Axe, Battleaxe, Club, Sledge, Spear, Polearm, Knife, Fist, Bow, Crossbow, FireStaff, BloodStaff, Shield }

        private static int _recipeCount = -1;
        private static int _frame = -1;
        private static string _sig = "";
        private static ObjectDB _db;
        private static readonly HashSet<Recipe> _ashRecipes = new HashSet<Recipe>();
        private static readonly HashSet<ItemDrop.ItemData.SharedData> _ashShared = new HashSet<ItemDrop.ItemData.SharedData>();
        private static readonly HashSet<ItemDrop.ItemData.SharedData> _heatShared = new HashSet<ItemDrop.ItemData.SharedData>();
        private static readonly HashSet<string> _ashNames = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> _heatNames = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<Kind, int> _kindCount = new Dictionary<Kind, int>();
        private static string _lastReady;

        public static int AshRecipeCount { get { Refresh(); return _ashRecipes.Count; } }
        public static int HeatItemCount { get { Refresh(); return _heatShared.Count; } }
        public static IEnumerable<string> HeatNames { get { Refresh(); return _heatNames; } }

        internal static HashSet<string> Csv(string csv)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(csv)) return set;
            foreach (string raw in csv.Split(','))
            {
                string s = raw.Trim();
                if (s.Length > 0) set.Add(s);
            }
            return set;
        }

        /// <summary>武器の種類。技能と片手・両手で分ける（[V-192] の表の行）。盾は熱を持たない（受けると右手の武器に溜まる）。</summary>
        public static Kind KindOf(ItemDrop.ItemData.SharedData s)
        {
            if (s == null) return Kind.None;
            if (s.m_itemType == ItemDrop.ItemData.ItemType.Shield) return Kind.Shield;
            // 🔴 SharedData の m_skillType の既定は Swords。防具・矢・装身具も Swords を持つので、先に武器の型で絞る。
            bool two = s.m_itemType == ItemDrop.ItemData.ItemType.TwoHandedWeapon ||
                       s.m_itemType == ItemDrop.ItemData.ItemType.TwoHandedWeaponLeft;
            if (!two && s.m_itemType != ItemDrop.ItemData.ItemType.OneHandedWeapon && s.m_itemType != ItemDrop.ItemData.ItemType.Bow)
                return Kind.None;
            switch (s.m_skillType)
            {
                case Skills.SkillType.Swords: return two ? Kind.Greatsword : Kind.Sword;
                case Skills.SkillType.Axes: return two ? Kind.Battleaxe : Kind.Axe;
                case Skills.SkillType.Clubs: return two ? Kind.Sledge : Kind.Club;
                case Skills.SkillType.Spears: return Kind.Spear;
                case Skills.SkillType.Polearms: return Kind.Polearm;
                case Skills.SkillType.Knives: return Kind.Knife;
                case Skills.SkillType.Unarmed: return Kind.Fist;
                case Skills.SkillType.Bows: return Kind.Bow;
                case Skills.SkillType.Crossbows: return Kind.Crossbow;
                case Skills.SkillType.ElementalMagic: return Kind.FireStaff;
                case Skills.SkillType.BloodMagic: return Kind.BloodStaff;
                default: return Kind.None;   // つるはし・木こりの道具・爆弾などは熱を持たない
            }
        }

        public static Kind KindOf(ItemDrop.ItemData item) { return item == null ? Kind.None : KindOf(item.m_shared); }

        /// <summary>レシピが灰の地の品か（炎金を使い、極北の素材を使わない）。数量 0 の欄は数えない。</summary>
        public static bool UsesHeatMaterial(Recipe r, HashSet<string> heat, HashSet<string> exclude)
        {
            if (r == null || r.m_resources == null) return false;
            bool ash = false;
            foreach (Piece.Requirement req in r.m_resources)
            {
                if (req == null || req.m_resItem == null) continue;
                if (req.m_amount <= 0 && req.m_amountPerLevel <= 0) continue;
                string n = req.m_resItem.name;
                if (exclude.Contains(n)) return false;
                if (heat.Contains(n)) ash = true;
            }
            return ash;
        }

        public static void Refresh()
        {
            ObjectDB db = ObjectDB.instance;
            if (db == null || db.m_recipes == null) return;
            if (db == _db && Time.frameCount == _frame) return;   // 製作画面は1フレームに何度も呼ぶ
            _frame = Time.frameCount;
            string sig = AshlandsForgeConfig.MaterialsNow + "|" + AshlandsForgeConfig.ExcludeNow + "|" +
                         AshlandsHeatConfig.ExtraNow + "|" + AshlandsHeatConfig.ExcludeWeaponsNow;
            if (db == _db && db.m_recipes.Count == _recipeCount && sig == _sig) return;
            _db = db;
            _recipeCount = db.m_recipes.Count;
            _sig = sig;

            _ashRecipes.Clear(); _ashShared.Clear(); _heatShared.Clear(); _ashNames.Clear(); _heatNames.Clear(); _kindCount.Clear();
            HashSet<string> heat = Csv(AshlandsForgeConfig.MaterialsNow);
            HashSet<string> exclude = Csv(AshlandsForgeConfig.ExcludeNow);
            foreach (Recipe r in db.m_recipes)
            {
                if (r == null || r.m_item == null || !UsesHeatMaterial(r, heat, exclude)) continue;
                _ashRecipes.Add(r);
                _ashShared.Add(r.m_item.m_itemData.m_shared);
                _ashNames.Add(r.m_item.name);
            }

            HashSet<string> extra = Csv(AshlandsHeatConfig.ExtraNow);
            HashSet<string> noHeat = Csv(AshlandsHeatConfig.ExcludeWeaponsNow);
            var candidates = new HashSet<string>(_ashNames, StringComparer.Ordinal);
            candidates.UnionWith(extra);
            foreach (string name in candidates)
            {
                if (noHeat.Contains(name)) continue;
                GameObject prefab = db.GetItemPrefab(name);
                ItemDrop drop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
                if (drop == null) continue;
                Kind k = KindOf(drop.m_itemData.m_shared);
                if (k == Kind.None) continue;
                _heatShared.Add(drop.m_itemData.m_shared);
                _heatNames.Add(name);
                _kindCount.TryGetValue(k, out int c);
                _kindCount[k] = c + 1;
            }

            var parts = new List<string>();
            foreach (KeyValuePair<Kind, int> kv in _kindCount) parts.Add(kv.Key + ":" + kv.Value);
            parts.Sort(StringComparer.Ordinal);
            int shields = _kindCount.TryGetValue(Kind.Shield, out int sh) ? sh : 0;
            string line = $"[AshlandsHeat] ready weapons={_heatShared.Count - shields} shields={shields} kinds={string.Join(",", parts.ToArray())} locked={_ashRecipes.Count}";
            if (line != _lastReady)
            {
                _lastReady = line;
                Plugin.Log.LogInfo(line + "（locked＝灰の地の中でだけ作れるレシピの数）");
            }
        }

        /// <summary>灰の地の中でだけ作れるレシピか。</summary>
        public static bool IsAshRecipe(Recipe r)
        {
            if (r == null) return false;
            Refresh();
            return _ashRecipes.Contains(r);
        }

        /// <summary>灰の地の品か（製作画面の説明欄に使う。レシピの品は m_dropPrefab が空のことがあるので SharedData で引く）。</summary>
        public static bool IsAshItem(ItemDrop.ItemData item)
        {
            if (item == null) return false;
            Refresh();
            if (_ashShared.Contains(item.m_shared)) return true;
            return item.m_dropPrefab != null && _ashNames.Contains(item.m_dropPrefab.name);
        }

        /// <summary>熱を持つ武器・盾か。</summary>
        public static bool IsHeatItem(ItemDrop.ItemData item)
        {
            if (item == null) return false;
            Refresh();
            if (_heatShared.Contains(item.m_shared)) return true;
            return item.m_dropPrefab != null && _heatNames.Contains(item.m_dropPrefab.name);
        }

        public static bool InAshlands(Vector3 pos)
        {
            WorldGenerator wg = WorldGenerator.instance;
            return wg != null && wg.GetBiome(pos) == Heightmap.Biome.AshLands;
        }
    }
}
