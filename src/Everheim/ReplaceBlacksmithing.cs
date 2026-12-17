using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 106_Replace の鍛冶 — Smoothbrain-Blacksmithing 1.3.3 の作り直し（2026-11-14）。スキルの名前は上流と同じ "Blacksmithing"。
    ///   元の挙動（逆コンパイルを読んで書き直した）:
    ///   ・鍛冶の対象＝弓・盾・兜・胴・脚・手・両手武器・肩・左手の両手武器・（投げない）片手武器。
    ///   ・作った・強化した装備に、作った人の鍛冶のレベルを記録する（強化では前の記録と高い方）。
    ///     最大耐久 ×基本倍率×(1 ＋ 記録/100 × (倍率−1))（本番は 基本 1・倍率 2＝鍛冶100で耐久2倍）。
    ///   ・鍛冶のレベルで作業台の段階を底上げ（作業台 10/20・炉 30/40・黒い炉 50/60・ガルドルの台 50/60 で +1 ずつ）。
    ///   ・鍛冶70で、作業台が無くても持ち物の修理ができる。
    ///   ・鍛冶80で、鍛冶の対象の強化の上限 +1（その段の素材は 3 倍）。
    ///   ・鍛冶の対象を作るたびに 15 伸びる。同じ品を作るほど減る（5回で半分・10回で 0）。初めて作る品は +75。
    ///   ・説明欄: 作る前の画面で耐久に「(+N)」、初めて作る品に「Bonus for crafting this for the first time」。
    ///   🔴 品の記録は上流と同じ customData の鍵（"org.bepinex.plugins.blacksmithing#ItemDataManager.StringItemData#Blacksmithing" ＝ レベルの数字）。
    ///     上流が作った装備の耐久の上乗せは、外した後もそのまま効く。
    ///   🔴 上流が 1.0 で壊れていた所（製作が素材の尽きるまで続く・保存の失敗・説明欄）は、作りが違うので起きない:
    ///     製作の回数は 1.0 の `m_playerStats[0].m_itemCraftStats` を製作の前に読む。ItemDataManager は使わない。
    /// 入れなかったもの（元にはあった）:
    ///   ・製作の回数を Player.m_customData に写す仕組み（1.0 は回数をプロファイル自身が持つので要らない）。
    /// </summary>
    internal static class ReplaceBlacksmithingConfig
    {
        private const string Section = "106_Replace.Blacksmithing";

        public static ConfigEntry<string> StationLevels;
        public static ConfigEntry<int> RepairLevel, UpgradeLevel, FirstCraftBonus, ReductionThreshold;
        public static ConfigEntry<float> DurabilityFactor, BaseDurabilityFactor, ReductionFactor, PriceFactor, GainFactor;

        public static void Bind(ConfigFile c)
        {
            StationLevels = c.Bind(Section, "StationLevels", "$piece_workbench:10,20;$piece_forge:30,40;$piece_blackforge:50,60;$piece_magetable:50,60",
                "作業台の段階を +1 する鍛冶のレベル（台の名前:1段目,2段目;…）。本番の値のまま。");
            RepairLevel = c.Bind(Section, "RepairLevel", 70, "作業台が無くても持ち物を修理できる鍛冶のレベル。0 で無効（本番の値 70）。");
            UpgradeLevel = c.Bind(Section, "UpgradeLevel", 80, "強化の上限が +1 になる鍛冶のレベル。0 で無効（本番の値 80）。");
            FirstCraftBonus = c.Bind(Section, "FirstCraftBonus", 75, "初めて作る品の伸びの上乗せ（本番の値 75）。");
            ReductionThreshold = c.Bind(Section, "ReductionThreshold", 5, "同じ品を何回作ると伸びが減り始めるかの刻み（本番の値 5）。");
            ReductionFactor = c.Bind(Section, "ReductionFactor", 0.5f, "刻みごとに減る割合（本番の値 0.5＝5回で半分・10回で 0）。");
            DurabilityFactor = c.Bind(Section, "DurabilityFactor", 2f, "鍛冶100で作った装備の最大耐久の倍率（本番の値 2）。");
            BaseDurabilityFactor = c.Bind(Section, "BaseDurabilityFactor", 1f, "記録のある装備にいつも掛ける倍率（本番の値 1）。");
            PriceFactor = c.Bind(Section, "PriceFactor", 3f, "上限を超えた段の強化の素材の倍率（本番の値 3）。");
            GainFactor = c.Bind(Section, "GainFactor", 1f, "鍛冶の伸びの倍率（本番の値 1）。");
        }
    }

    internal static class ReplaceBlacksmithing
    {
        internal const string Guid = "org.bepinex.plugins.blacksmithing";
        internal const string DataKey = "org.bepinex.plugins.blacksmithing#ItemDataManager.StringItemData#Blacksmithing";   // 上流の ItemDataManager の鍵

        internal static readonly ReplacedSkill Skill = new ReplacedSkill("Blacksmithing",
            "鍛冶", "Blacksmithing",
            "武器と防具を作るほど伸び、作った装備の耐久が増える。高くなると作業台の段階が上がり、持ち物を修理でき、強化の上限が1段増える。",
            "Grows as you craft weapons and armor and increases the durability of what you make. Higher levels raise workbench levels, allow repairing from the inventory and add one upgrade level.",
            "Hammer", () => Active);

        internal static bool Active => Replace.On(Replace.Blacksmithing, Guid);

        internal static float LocalLevel => Player.m_localPlayer == null ? 0f : Replace.Level(Player.m_localPlayer, Skill.Id);

        /// <summary>上流の CheckBlacksmithingItem と同じ判定。</summary>
        internal static bool IsSmithItem(ItemDrop.ItemData.SharedData s)
        {
            if (s == null) return false;
            switch (s.m_itemType)
            {
                case ItemDrop.ItemData.ItemType.Bow:
                case ItemDrop.ItemData.ItemType.Shield:
                case ItemDrop.ItemData.ItemType.Helmet:
                case ItemDrop.ItemData.ItemType.Chest:
                case ItemDrop.ItemData.ItemType.Legs:
                case ItemDrop.ItemData.ItemType.Hands:
                case ItemDrop.ItemData.ItemType.TwoHandedWeapon:
                case ItemDrop.ItemData.ItemType.Shoulder:
                case ItemDrop.ItemData.ItemType.TwoHandedWeaponLeft:
                    return true;
                case ItemDrop.ItemData.ItemType.OneHandedWeapon:
                    return s.m_attack == null || !s.m_attack.m_consumeItem;
                default:
                    return false;
            }
        }

        internal static int Recorded(ItemDrop.ItemData it)
        {
            if (it == null || it.m_customData == null || !it.m_customData.TryGetValue(DataKey, out string v)) return -1;
            return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : -1;
        }

        /// <summary>この品を何回作ったか（1.0 は PlayerProfile.m_playerStats[0].m_itemCraftStats）。</summary>
        internal static float CraftCount(string name)
        {
            PlayerProfile prof = Game.instance != null ? Game.instance.GetPlayerProfile() : null;
            float v = 0f;
            if (prof != null && prof.m_playerStats != null && prof.m_playerStats.Length > 0 && prof.m_playerStats[0] != null && name != null)
                prof.m_playerStats[0].m_itemCraftStats.TryGetValue(name, out v);
            return v;
        }

        internal static bool CanRepairAnywhere()
        {
            if (!Active) return false;
            int lv = ReplaceBlacksmithingConfig.RepairLevel.Value;
            return lv > 0 && LocalLevel >= lv;
        }

        // 製作の最中の印
        internal static bool Crafting;
        internal static string CraftingName;
        internal static int CraftingValue = -1;
        internal static bool Added;
        internal static float CountBefore;
        internal static ItemDrop.ItemData PriceItem;     // 素材の数を数えている品（上限を超えた段の値段に使う）

        internal static readonly AccessTools.FieldRef<InventoryGui, Recipe> FCraftRecipe = AccessTools.FieldRefAccess<InventoryGui, Recipe>("m_craftRecipe");
        internal static readonly AccessTools.FieldRef<InventoryGui, ItemDrop.ItemData> FCraftUpgrade = AccessTools.FieldRefAccess<InventoryGui, ItemDrop.ItemData>("m_craftUpgradeItem");
        internal static readonly FieldInfo FSelectedRecipe = AccessTools.Field(typeof(InventoryGui), "m_selectedRecipe");
        internal static readonly FieldInfo FRecipeDesc = AccessTools.Field(typeof(InventoryGui), "m_recipeDecription");

        private static Dictionary<string, int[]> _stations;
        private static string _stationsSrc;

        internal static int[] StationThresholds(string name)
        {
            string src = ReplaceBlacksmithingConfig.StationLevels.Value ?? "";
            if (_stations == null || _stationsSrc != src)
            {
                _stationsSrc = src;
                _stations = new Dictionary<string, int[]>();
                foreach (string part in src.Split(';'))
                {
                    int colon = part.LastIndexOf(':');
                    if (colon <= 0) continue;
                    var lv = new List<int>();
                    foreach (string n in part.Substring(colon + 1).Split(','))
                        if (int.TryParse(n.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v > 0) lv.Add(v);
                    _stations[part.Substring(0, colon).Trim()] = lv.ToArray();
                }
            }
            return name != null && _stations.TryGetValue(name, out int[] r) ? r : null;
        }
    }

    // ------------------------------------------------------------------
    // 耐久
    // ------------------------------------------------------------------

    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetMaxDurability), new[] { typeof(int) })]
    public static class ReplaceBlacksmithing_ItemData_GetMaxDurability
    {
        internal static bool SkipDisplay;

        private static void Postfix(ItemDrop.ItemData __instance, ref float __result)
        {
            if (SkipDisplay || !ReplaceBlacksmithing.Active) return;
            int rec = ReplaceBlacksmithing.Recorded(__instance);
            if (rec < 0) return;
            __result *= ReplaceBlacksmithingConfig.BaseDurabilityFactor.Value
                * (1f + rec / 100f * (ReplaceBlacksmithingConfig.DurabilityFactor.Value - 1f));
        }
    }

    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetTooltip),
        new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool) })]
    public static class ReplaceBlacksmithing_ItemData_GetTooltip
    {
        private static void Prefix(bool crafting)
        {
            ReplaceBlacksmithing_ItemData_GetMaxDurability.SkipDisplay = crafting && ReplaceBlacksmithing.Active;
        }

        private static void Postfix(ItemDrop.ItemData item, bool crafting, int qualityLevel, ref string __result)
        {
            try
            {
                if (!crafting || !ReplaceBlacksmithing.Active || item == null || !item.m_shared.m_useDurability) return;
                float f = ReplaceBlacksmithing.LocalLevel / 100f;
                if (f <= 0f) return;
                float plus = Mathf.Round(f * item.GetMaxDurability(qualityLevel) * ReplaceBlacksmithingConfig.BaseDurabilityFactor.Value
                    * (ReplaceBlacksmithingConfig.DurabilityFactor.Value - 1f));
                if (plus <= 0f) return;
                __result = new Regex("(\\$item_durability[^\\n]*)").Replace(__result,
                    "$1 (<color=orange>+" + plus.ToString("0", CultureInfo.InvariantCulture) + "</color>)", 1);
            }
            catch (Exception e) { FirstN.Log("replace.smith.tip", 3, "[Everheim/置き換え] 鍛冶: 説明欄で落ちた: " + e.Message); }
        }

        private static void Finalizer()
        {
            ReplaceBlacksmithing_ItemData_GetMaxDurability.SkipDisplay = false;
        }
    }

    // ------------------------------------------------------------------
    // 製作: 記録・伸び
    // ------------------------------------------------------------------

    [HarmonyPatch(typeof(InventoryGui), "DoCrafting")]
    public static class ReplaceBlacksmithing_InventoryGui_DoCrafting
    {
        private static void Prefix(InventoryGui __instance)
        {
            ReplaceBlacksmithing.Crafting = false;
            ReplaceBlacksmithing.Added = false;
            if (!ReplaceBlacksmithing.Active || Player.m_localPlayer == null) return;
            Recipe r = ReplaceBlacksmithing.FCraftRecipe(__instance);
            if (r == null || r.m_item == null || !ReplaceBlacksmithing.IsSmithItem(r.m_item.m_itemData.m_shared)) return;
            int lv = Mathf.RoundToInt(ReplaceBlacksmithing.LocalLevel);
            ItemDrop.ItemData up = ReplaceBlacksmithing.FCraftUpgrade(__instance);
            ReplaceBlacksmithing.CraftingValue = Math.Max(lv, ReplaceBlacksmithing.Recorded(up));
            ReplaceBlacksmithing.CraftingName = r.m_item.m_itemData.m_shared.m_name;
            ReplaceBlacksmithing.CountBefore = ReplaceBlacksmithing.CraftCount(ReplaceBlacksmithing.CraftingName);
            ReplaceBlacksmithing.PriceItem = r.m_item.m_itemData;
            ReplaceBlacksmithing.Crafting = true;
        }

        private static void Postfix()
        {
            try
            {
                if (!ReplaceBlacksmithing.Crafting || !ReplaceBlacksmithing.Added || Player.m_localPlayer == null) return;
                float count = ReplaceBlacksmithing.CountBefore;
                int thr = ReplaceBlacksmithingConfig.ReductionThreshold.Value;
                float xp = 15f * (thr > 0 ? Mathf.Max(1f - count / thr * ReplaceBlacksmithingConfig.ReductionFactor.Value, 0f) : 1f);
                if (count <= 0f) xp += ReplaceBlacksmithingConfig.FirstCraftBonus.Value;
                xp *= ReplaceBlacksmithingConfig.GainFactor.Value;
                if (xp > 0f) Player.m_localPlayer.RaiseSkill(ReplaceBlacksmithing.Skill.Id, xp);
            }
            catch (Exception e) { FirstN.Log("replace.smith.xp", 3, "[Everheim/置き換え] 鍛冶: 伸びで落ちた（製作は済んでいる）: " + e.Message); }
        }

        private static void Finalizer()
        {
            ReplaceBlacksmithing.Crafting = false;
            ReplaceBlacksmithing.Added = false;
            ReplaceBlacksmithing.CraftingName = null;
            ReplaceBlacksmithing.CraftingValue = -1;
            ReplaceBlacksmithing.PriceItem = null;
        }
    }

    /// <summary>作った装備が持ち物へ入る直前に、鍛冶のレベルを記録する。</summary>
    [HarmonyPatch(typeof(Inventory), nameof(Inventory.AddItem), new[] { typeof(ItemDrop.ItemData) })]
    public static class ReplaceBlacksmithing_Inventory_AddItem
    {
        private static void Prefix(ItemDrop.ItemData item) { ReplaceBlacksmithingAddItem.Mark(item); }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.AddItem), new[] { typeof(ItemDrop.ItemData), typeof(Vector2i) })]
    public static class ReplaceBlacksmithing_Inventory_AddItemAt
    {
        private static void Prefix(ItemDrop.ItemData item) { ReplaceBlacksmithingAddItem.Mark(item); }
    }

    internal static class ReplaceBlacksmithingAddItem
    {
        internal static void Mark(ItemDrop.ItemData item)
        {
            if (!ReplaceBlacksmithing.Crafting || item == null || item.m_shared == null || item.m_shared.m_name != ReplaceBlacksmithing.CraftingName) return;
            ReplaceBlacksmithing.Added = true;
            if (ReplaceBlacksmithing.CraftingValue < 0) return;
            if (item.m_customData == null) item.m_customData = new Dictionary<string, string>();
            item.m_customData[ReplaceBlacksmithing.DataKey] = ReplaceBlacksmithing.CraftingValue.ToString(CultureInfo.InvariantCulture);
            // 記録で最大耐久が上がるので、作りたては満タンにそろえる（バニラは記録の前に満タンを入れている）
            item.m_durability = item.GetMaxDurability();
        }
    }

    [HarmonyPatch(typeof(InventoryGui), "UpdateRecipe")]
    public static class ReplaceBlacksmithing_InventoryGui_UpdateRecipe
    {
        private static void Postfix(InventoryGui __instance)
        {
            try
            {
                if (!ReplaceBlacksmithing.Active || !__instance.InCraftTab() || ReplaceBlacksmithing.FSelectedRecipe == null) return;
                object pair = ReplaceBlacksmithing.FSelectedRecipe.GetValue(__instance);
                Recipe r = pair == null ? null : Traverse.Create(pair).Property("Recipe").GetValue<Recipe>();
                if (r == null || r.m_item == null || !ReplaceBlacksmithing.IsSmithItem(r.m_item.m_itemData.m_shared)) return;
                if (ReplaceBlacksmithing.CraftCount(r.m_item.m_itemData.m_shared.m_name) > 0f) return;
                if (ReplaceBlacksmithing.FRecipeDesc?.GetValue(__instance) is TMP_Text desc && desc != null && !desc.text.Contains("crafting this for the first time"))
                    desc.text += "\n\n<color=orange>Bonus for crafting this for the first time</color>";
            }
            catch (Exception e) { FirstN.Log("replace.smith.desc", 3, "[Everheim/置き換え] 鍛冶: 説明で落ちた: " + e.Message); }
        }
    }

    // ------------------------------------------------------------------
    // 作業台の段階
    // ------------------------------------------------------------------

    [HarmonyPatch(typeof(CraftingStation), nameof(CraftingStation.GetLevel))]
    public static class ReplaceBlacksmithing_CraftingStation_GetLevel
    {
        private static void Postfix(CraftingStation __instance, ref int __result)
        {
            if (!ReplaceBlacksmithing.Active || __instance == null || Player.m_localPlayer == null) return;
            int[] th = ReplaceBlacksmithing.StationThresholds(__instance.m_name);
            if (th == null) return;
            float lv = ReplaceBlacksmithing.LocalLevel;
            foreach (int t in th) if (lv >= t) __result++;
        }
    }

    // ------------------------------------------------------------------
    // 持ち物での修理（NoCostCheat を見ている所に「鍛冶70以上」を OR で足す＝上流と同じ書き換え）
    // ------------------------------------------------------------------

    [HarmonyPatch]
    public static class ReplaceBlacksmithing_RepairAnywhere
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            return new[] { "UpdateRepair", "CanRepair", "HaveRepairableItems", "RepairOneItem" }
                .Select(n => (MethodBase)AccessTools.DeclaredMethod(typeof(InventoryGui), n)).Where(m => m != null);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo cheat = AccessTools.DeclaredMethod(typeof(Player), nameof(Player.NoCostCheat));
            MethodInfo mine = AccessTools.Method(typeof(ReplaceBlacksmithing), nameof(ReplaceBlacksmithing.CanRepairAnywhere));
            foreach (CodeInstruction ci in instructions)
            {
                yield return ci;
                if (ci.Calls(cheat))
                {
                    yield return new CodeInstruction(OpCodes.Call, mine);
                    yield return new CodeInstruction(OpCodes.Or);
                }
            }
        }
    }

    // ------------------------------------------------------------------
    // 強化の上限 +1（m_maxQuality を読んだ直後に足す＝上流と同じ書き換え）と、その段の素材の値段
    // ------------------------------------------------------------------

    [HarmonyPatch]
    public static class ReplaceBlacksmithing_MaxQuality
    {
        private static readonly FieldInfo MaxQuality = AccessTools.DeclaredField(typeof(ItemDrop.ItemData.SharedData), "m_maxQuality");

        private static IEnumerable<MethodBase> TargetMethods()
        {
            return new[] { "UpdateRecipeList", "AddRecipeToList", "UpdateRecipe", "DoCrafting", "SetupUpgradeItem" }
                .Select(n => (MethodBase)AccessTools.DeclaredMethod(typeof(InventoryGui), n)).Where(m => m != null);
        }

        internal static int Increase(ItemDrop.ItemData.SharedData shared, int current)
        {
            if (!ReplaceBlacksmithing.Active) return current;
            int lv = ReplaceBlacksmithingConfig.UpgradeLevel.Value;
            return current + (lv > 0 && ReplaceBlacksmithing.LocalLevel >= lv && ReplaceBlacksmithing.IsSmithItem(shared) ? 1 : 0);
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo inc = AccessTools.Method(typeof(ReplaceBlacksmithing_MaxQuality), nameof(Increase));
            foreach (CodeInstruction ci in instructions)
            {
                if (MaxQuality != null && ci.opcode == OpCodes.Ldfld && ci.OperandIs(MaxQuality))
                {
                    // 前: shared → 後: shared, shared.m_maxQuality → Increase(shared, m_maxQuality)
                    yield return new CodeInstruction(OpCodes.Dup).MoveLabelsFrom(ci);
                    yield return ci;
                    yield return new CodeInstruction(OpCodes.Call, inc);
                }
                else yield return ci;
            }
        }
    }

    /// <summary>製作タブ（強化でない）に、強化用の行を足さない（上流と同じ）。</summary>
    [HarmonyPatch(typeof(InventoryGui), "AddRecipeToList")]
    public static class ReplaceBlacksmithing_InventoryGui_AddRecipeToList
    {
        private static bool Prefix(InventoryGui __instance, ItemDrop.ItemData item)
        {
            if (!ReplaceBlacksmithing.Active) return true;
            return item == null || !__instance.InCraftTab();
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.HaveRequirements), new[] { typeof(Recipe), typeof(bool), typeof(int), typeof(int) })]
    public static class ReplaceBlacksmithing_Player_HaveRequirements
    {
        private static void Prefix(Recipe recipe, out ItemDrop.ItemData __state)
        {
            __state = ReplaceBlacksmithing.PriceItem;
            if (ReplaceBlacksmithing.Active && recipe != null && recipe.m_item != null) ReplaceBlacksmithing.PriceItem = recipe.m_item.m_itemData;
        }

        private static void Finalizer(ItemDrop.ItemData __state) { ReplaceBlacksmithing.PriceItem = __state; }
    }

    [HarmonyPatch(typeof(InventoryGui), "SetupRequirementList")]
    public static class ReplaceBlacksmithing_InventoryGui_SetupRequirementList
    {
        private static void Prefix(InventoryGui __instance, out ItemDrop.ItemData __state)
        {
            __state = ReplaceBlacksmithing.PriceItem;
            if (!ReplaceBlacksmithing.Active || ReplaceBlacksmithing.FSelectedRecipe == null) return;
            object pair = ReplaceBlacksmithing.FSelectedRecipe.GetValue(__instance);
            Recipe r = pair == null ? null : Traverse.Create(pair).Property("Recipe").GetValue<Recipe>();
            if (r != null && r.m_item != null) ReplaceBlacksmithing.PriceItem = r.m_item.m_itemData;
        }

        private static void Finalizer(ItemDrop.ItemData __state) { ReplaceBlacksmithing.PriceItem = __state; }
    }

    [HarmonyPatch(typeof(Piece.Requirement), nameof(Piece.Requirement.GetAmount), new[] { typeof(int) })]
    public static class ReplaceBlacksmithing_Requirement_GetAmount
    {
        private static void Postfix(ref int __result, int qualityLevel)
        {
            ItemDrop.ItemData it = ReplaceBlacksmithing.PriceItem;
            if (it == null || !ReplaceBlacksmithing.Active || qualityLevel <= it.m_shared.m_maxQuality) return;
            __result = Mathf.FloorToInt(__result * ReplaceBlacksmithingConfig.PriceFactor.Value);
        }
    }
}
