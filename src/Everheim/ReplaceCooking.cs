using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 106_Replace の料理 — Smoothbrain-Cooking 1.2.2 の作り直し（2026-11-14）。スキルはバニラの料理（105）のまま。
    ///   元の挙動（逆コンパイルを読んで書き直した）:
    ///   ・調理台から料理を取り出した人／大鍋で作った人の料理スキルを、5 刻みに丸めて品に記録する。
    ///     その品を食べると、体力・スタミナ・回復・エイトルが「1 ＋ 記録/100 × (倍率−1)」倍（本番の倍率は全部 1.3）。
    ///   ・調理台から取り出すと料理 +5（バニラの「置いたとき +1」は止める）。大鍋で作ると伸びが 5 倍。
    ///   ・大鍋の製作の時短は料理100で 30%（バニラは 60%）。追加でもう1つできる確率は 0%（バニラは 25%）。
    ///   ・食べている料理の記録は、セーブに `m_knownStations["Cooking Skill <名前>"]` で残す（上流と同じ鍵）。
    ///   ・説明欄: 作る前の画面で「(+N)」を足す。
    ///   🔴 品の記録は上流と同じ customData の鍵と値（"org.bepinex.plugins.cooking#Cooking.Cooking+CookingSkill" ＝ "0" か "1" ＋ レベル）。
    ///     上流が作った料理の上乗せは、外した後もそのまま効く。
    ///   🔴 上流の ItemDataManager（1.0 で型の初期化に失敗し、保存が壊れた部品）は使わない。customData の文字列を直接読む。
    /// 入れなかったもの（元にはあった）:
    ///   ・「完璧な料理」（料理50以上で確率で付く・食べると3分間 移動速度 +10%）。作者のバランス観「移動速度を上げるものは消す」のため。
    ///     上流が付けた印（値の先頭の "1"）は読み飛ばすだけ。
    ///   ・違う腕前の料理を別の束に分ける仕組み。バニラは束ねるときに customData を見ないので、束の側の記録になる。
    /// </summary>
    internal static class ReplaceCookingConfig
    {
        private const string Section = "106_Replace.Cooking";

        public static ConfigEntry<float> Health, Stamina, Regen, Eitr;
        public static ConfigEntry<int> CraftTimeReduction, BonusChance, BonusAmount, Interval;

        public static void Bind(ConfigFile c)
        {
            Health = c.Bind(Section, "HealthFactor", 1.3f, "料理100で作った料理の体力の倍率（本番の値 1.3）。");
            Stamina = c.Bind(Section, "StaminaFactor", 1.3f, "同じくスタミナの倍率（1.3）。");
            Regen = c.Bind(Section, "RegenFactor", 1.3f, "同じく回復の倍率（1.3）。");
            Eitr = c.Bind(Section, "EitrFactor", 1.3f, "同じくエイトルの倍率（1.3）。");
            CraftTimeReduction = c.Bind(Section, "CraftTimeReduction", 30, "料理100で大鍋の製作時間を何%縮めるか（本番の値 30・バニラは 60）。");
            BonusChance = c.Bind(Section, "BonusCraftChance", 0, "料理100で、作るともう1つできる確率（%・本番の値 0・バニラは 25）。");
            BonusAmount = c.Bind(Section, "BonusCraftAmount", 1, "そのとき増える数（1）。");
            Interval = c.Bind(Section, "SkillInterval", 5, "品に記録する料理のレベルの刻み（5）。");
        }
    }

    internal static class ReplaceCooking
    {
        internal const string Guid = "org.bepinex.plugins.cooking";
        internal const string DataKey = "org.bepinex.plugins.cooking#Cooking.Cooking+CookingSkill";   // 上流の ItemDataManager の鍵
        internal const string ZdoFactor = "Cooking Skill Factor";       // 上流と同じ（遠くの人の腕前を ZDO で見る）
        internal const string Rpc = "Cooking IncreaseSkill";            // 上流と同じ
        internal const string KnownPrefix = "Cooking Skill ";           // 上流と同じ（食べている料理の記録）

        internal static bool Active => Replace.On(Replace.Cooking, Guid);

        internal static bool IsFood(ItemDrop.ItemData it)
        {
            return it != null && it.m_shared != null && it.m_shared.m_food > 0f && it.m_shared.m_foodStamina > 0f;
        }

        /// <summary>品の記録（料理のレベル）。無ければ 0。</summary>
        internal static int Recorded(ItemDrop.ItemData it)
        {
            if (it == null || it.m_customData == null || !it.m_customData.TryGetValue(DataKey, out string v) || string.IsNullOrEmpty(v)) return 0;
            int.TryParse(v.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int s);
            return Mathf.Clamp(s, 0, 100);
        }

        /// <summary>腕前を刻みに丸めた値（上流と同じ式）。</summary>
        internal static int Rounded(float factor)
        {
            int step = Mathf.Max(1, ReplaceCookingConfig.Interval.Value);
            return Mathf.Clamp(Mathf.RoundToInt(factor * 100f / step) * step, 0, 100);
        }

        internal static void Attach(ItemDrop.ItemData it, float factor)
        {
            if (!IsFood(it)) return;
            int s = Rounded(factor);
            if (s <= 0) return;
            if (it.m_customData == null) it.m_customData = new Dictionary<string, string>();
            it.m_customData[DataKey] = "0" + s.ToString(CultureInfo.InvariantCulture);
        }

        private static readonly ConditionalWeakTable<ItemDrop.ItemData.SharedData, object> Boosted = new ConditionalWeakTable<ItemDrop.ItemData.SharedData, object>();

        /// <summary>品の記録に合わせて、その品だけの SharedData を作って上乗せする（1回だけ）。上流の CookingSkill.Load と同じ式。</summary>
        internal static void Boost(ItemDrop.ItemData it, int skillOverride = -1)
        {
            if (!IsFood(it)) return;
            int s = skillOverride >= 0 ? skillOverride : Recorded(it);
            if (s <= 0 || Boosted.TryGetValue(it.m_shared, out _)) return;
            ItemDrop.ItemData.SharedData sd = Replace.Clone(it.m_shared);
            sd.m_food *= 1f + s * (ReplaceCookingConfig.Health.Value - 1f) / 100f;
            sd.m_foodStamina *= 1f + s * (ReplaceCookingConfig.Stamina.Value - 1f) / 100f;
            sd.m_foodRegen *= 1f + s * (ReplaceCookingConfig.Regen.Value - 1f) / 100f;
            if (sd.m_foodEitr > 0f) sd.m_foodEitr *= 1f + s * (ReplaceCookingConfig.Eitr.Value - 1f) / 100f;
            Boosted.Add(sd, null);
            it.m_shared = sd;
        }

        // 調理台・大鍋の最中の印
        internal static Player Cook;          // RPC_RemoveDoneItem の送り主
        internal static bool Spawning;        // CookingStation.SpawnItem の中
        internal static bool CraftingFood;    // 大鍋で料理を作っている DoCrafting の中
        internal static string CraftingName;
        internal static bool InStationInteract;

        internal static readonly AccessTools.FieldRef<InventoryGui, Recipe> FCraftRecipe = AccessTools.FieldRefAccess<InventoryGui, Recipe>("m_craftRecipe");
        internal static readonly AccessTools.FieldRef<Player, Dictionary<string, int>> FKnown = AccessTools.FieldRefAccess<Player, Dictionary<string, int>>("m_knownStations");
        internal static readonly AccessTools.FieldRef<Player, List<Player.Food>> FFoods = AccessTools.FieldRefAccess<Player, List<Player.Food>>("m_foods");
        internal static readonly AccessTools.FieldRef<Character, ZNetView> FNview = AccessTools.FieldRefAccess<Character, ZNetView>("m_nview");
        internal static readonly System.Reflection.MethodInfo ItemDropSave = AccessTools.Method(typeof(ItemDrop), "Save");
    }

    // ------------------------------------------------------------------
    // 腕前を ZDO に出す（調理台の持ち主が、取り出した人の腕前を読むため）・RPC
    // ------------------------------------------------------------------

    [HarmonyPatch(typeof(Player), "Awake")]
    public static class ReplaceCooking_Player_Awake
    {
        private static void Postfix(Player __instance)
        {
            try
            {
                if (!ReplaceCooking.Active) return;
                ZNetView nv = ReplaceCooking.FNview(__instance);
                if (nv == null) return;
                Player p = __instance;
                nv.Register<int>(ReplaceCooking.Rpc, (long _, int factor) => p.RaiseSkill(Skills.SkillType.Cooking, factor));
            }
            catch (Exception e) { FirstN.Log("replace.cook.rpc", 3, "[Everheim/置き換え] 料理: RPC の登録で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class ReplaceCooking_Player_Update
    {
        private static float _next;

        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer || Time.time < _next || !ReplaceCooking.Active) return;
            _next = Time.time + 1f;
            ZNetView nv = ReplaceCooking.FNview(__instance);
            ZDO zdo = nv != null && nv.IsValid() ? nv.GetZDO() : null;
            if (zdo != null) zdo.Set(ReplaceCooking.ZdoFactor, __instance.GetSkillFactor(Skills.SkillType.Cooking));
        }
    }

    // ------------------------------------------------------------------
    // 調理台
    // ------------------------------------------------------------------

    [HarmonyPatch(typeof(CookingStation), "RPC_RemoveDoneItem")]
    public static class ReplaceCooking_CookingStation_RemoveDoneItem
    {
        private static void Prefix(long sender)
        {
            if (!ReplaceCooking.Active) return;
            foreach (Player p in Player.GetAllPlayers())
            {
                ZNetView nv = ReplaceCooking.FNview(p);
                if (nv != null && nv.IsValid() && nv.GetZDO().m_uid.UserID == sender) { ReplaceCooking.Cook = p; break; }
            }
        }

        private static void Finalizer() { ReplaceCooking.Cook = null; }
    }

    [HarmonyPatch(typeof(CookingStation), "SpawnItem")]
    public static class ReplaceCooking_CookingStation_SpawnItem
    {
        private static void Prefix()
        {
            if (!ReplaceCooking.Active) return;
            ReplaceCooking.Spawning = true;
            try
            {
                Player cook = ReplaceCooking.Cook;
                ZNetView nv = cook != null ? ReplaceCooking.FNview(cook) : null;
                if (nv != null && nv.IsValid()) nv.InvokeRPC(ReplaceCooking.Rpc, 5);
            }
            catch (Exception e) { FirstN.Log("replace.cook.xp", 3, "[Everheim/置き換え] 料理: 伸びの RPC で落ちた: " + e.Message); }
        }

        private static void Finalizer() { ReplaceCooking.Spawning = false; }
    }

    /// <summary>調理台が出した品に、取り出した人の腕前を記録して ZDO に書く。</summary>
    [HarmonyPatch(typeof(ItemDrop), nameof(ItemDrop.OnCreateNew), new[] { typeof(ItemDrop), typeof(bool) })]
    public static class ReplaceCooking_ItemDrop_OnCreateNew
    {
        private static void Postfix(ItemDrop item)
        {
            try
            {
                if (!ReplaceCooking.Spawning || item == null || !ReplaceCooking.IsFood(item.m_itemData)) return;
                Player cook = ReplaceCooking.Cook ?? Player.m_localPlayer;
                ZNetView nv = cook != null ? ReplaceCooking.FNview(cook) : null;
                float f = nv != null && nv.IsValid() ? nv.GetZDO().GetFloat(ReplaceCooking.ZdoFactor, 0f) : 0f;
                if (cook == Player.m_localPlayer && cook != null) f = cook.GetSkillFactor(Skills.SkillType.Cooking);
                ReplaceCooking.Attach(item.m_itemData, f);
                ReplaceCooking.ItemDropSave?.Invoke(item, null);
            }
            catch (Exception e) { FirstN.Log("replace.cook.spawn", 3, "[Everheim/置き換え] 料理: 調理台の品で落ちた: " + e.Message); }
        }
    }

    /// <summary>調理台に置いたときのバニラの伸び（+1）を止める（取り出したときの +5 に置き換えた）。</summary>
    [HarmonyPatch(typeof(CookingStation), "OnInteract")]
    public static class ReplaceCooking_CookingStation_OnInteract
    {
        private static void Prefix() { ReplaceCooking.InStationInteract = ReplaceCooking.Active; }
        private static void Finalizer() { ReplaceCooking.InStationInteract = false; }
    }

    /// <summary>伸びの調整（調理台に置く＝0・大鍋で作る＝5倍）。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.RaiseSkill))]
    public static class ReplaceCooking_Player_RaiseSkill
    {
        private static bool Prefix(Skills.SkillType skill, ref float value)
        {
            if (skill != Skills.SkillType.Cooking) return true;
            if (ReplaceCooking.InStationInteract) return false;
            if (ReplaceCooking.CraftingFood) value *= 5f;
            return true;
        }
    }

    // ------------------------------------------------------------------
    // 大鍋（作業台の製作）
    // ------------------------------------------------------------------

    [HarmonyPatch(typeof(InventoryGui), "DoCrafting")]
    public static class ReplaceCooking_InventoryGui_DoCrafting
    {
        private static void Prefix(InventoryGui __instance)
        {
            if (!ReplaceCooking.Active) return;
            Recipe r = ReplaceCooking.FCraftRecipe(__instance);
            if (r == null || r.m_item == null || r.m_craftingStation == null || r.m_craftingStation.m_craftingSkill != Skills.SkillType.Cooking) return;
            if (!ReplaceCooking.IsFood(r.m_item.m_itemData)) return;
            ReplaceCooking.CraftingFood = true;
            ReplaceCooking.CraftingName = r.m_item.m_itemData.m_shared.m_name;
        }

        private static void Finalizer()
        {
            ReplaceCooking.CraftingFood = false;
            ReplaceCooking.CraftingName = null;
        }
    }

    /// <summary>大鍋で作った料理が持ち物へ入る直前に、腕前を記録する（束に入る前の品に付ける）。</summary>
    [HarmonyPatch(typeof(Inventory), nameof(Inventory.AddItem), new[] { typeof(ItemDrop.ItemData) })]
    public static class ReplaceCooking_Inventory_AddItem
    {
        private static void Prefix(ItemDrop.ItemData item) { ReplaceCookingAddItem.Mark(item); }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.AddItem), new[] { typeof(ItemDrop.ItemData), typeof(Vector2i) })]
    public static class ReplaceCooking_Inventory_AddItemAt
    {
        private static void Prefix(ItemDrop.ItemData item) { ReplaceCookingAddItem.Mark(item); }
    }

    internal static class ReplaceCookingAddItem
    {
        internal static void Mark(ItemDrop.ItemData item)
        {
            try
            {
                if (!ReplaceCooking.CraftingFood || item == null || Player.m_localPlayer == null) return;
                if (item.m_shared == null || item.m_shared.m_name != ReplaceCooking.CraftingName) return;
                ReplaceCooking.Attach(item, Player.m_localPlayer.GetSkillFactor(Skills.SkillType.Cooking));
            }
            catch (Exception e) { FirstN.Log("replace.cook.craft", 3, "[Everheim/置き換え] 料理: 大鍋の品で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(InventoryGui), "Awake")]
    public static class ReplaceCooking_InventoryGui_Awake
    {
        private static void Prefix(InventoryGui __instance)
        {
            if (!ReplaceCooking.Active) return;
            __instance.m_craftBonusAmount = ReplaceCookingConfig.BonusAmount.Value;
            __instance.m_craftBonusChance = ReplaceCookingConfig.BonusChance.Value / 100f;
        }
    }

    [HarmonyPatch(typeof(InventoryGui), "UpdateRecipe")]
    public static class ReplaceCooking_InventoryGui_UpdateRecipe
    {
        private static void Prefix(InventoryGui __instance, Player player, out float __state)
        {
            __state = __instance.m_craftDurationSkillMaxDecrease;
            if (!ReplaceCooking.Active || player == null) return;
            CraftingStation st = player.GetCurrentCraftingStation();
            if (st != null && st.m_craftingSkill == Skills.SkillType.Cooking)
                __instance.m_craftDurationSkillMaxDecrease = ReplaceCookingConfig.CraftTimeReduction.Value / 100f;
        }

        private static void Finalizer(InventoryGui __instance, float __state)
        {
            __instance.m_craftDurationSkillMaxDecrease = __state;
        }
    }

    // ------------------------------------------------------------------
    // 食べる・説明欄・セーブ
    // ------------------------------------------------------------------

    [HarmonyPatch(typeof(Player), nameof(Player.EatFood))]
    public static class ReplaceCooking_Player_EatFood
    {
        private static void Prefix(ItemDrop.ItemData item)
        {
            try { if (ReplaceCooking.Active) ReplaceCooking.Boost(item); }
            catch (Exception e) { FirstN.Log("replace.cook.eat", 3, "[Everheim/置き換え] 料理: 食べるときに落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetTooltip),
        new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool) })]
    public static class ReplaceCooking_ItemData_GetTooltip
    {
        private static void Prefix(ItemDrop.ItemData item, bool crafting)
        {
            try { if (!crafting && ReplaceCooking.Active) ReplaceCooking.Boost(item); }
            catch { }
        }

        private static void Postfix(ItemDrop.ItemData item, bool crafting, ref string __result)
        {
            try
            {
                if (!crafting || !ReplaceCooking.Active || Player.m_localPlayer == null || !ReplaceCooking.IsFood(item)) return;
                float n = ReplaceCooking.Rounded(Player.m_localPlayer.GetSkillFactor(Skills.SkillType.Cooking)) / 100f;
                if (n <= 0f) return;
                ItemDrop.ItemData.SharedData s = item.m_shared;
                __result = Add(__result, "item_food_health", n * s.m_food * (ReplaceCookingConfig.Health.Value - 1f));
                __result = Add(__result, "item_food_stamina", n * s.m_foodStamina * (ReplaceCookingConfig.Stamina.Value - 1f));
                __result = Add(__result, "item_food_regen", n * s.m_foodRegen * (ReplaceCookingConfig.Regen.Value - 1f));
                if (s.m_foodEitr > 0f) __result = Add(__result, "item_food_eitr", n * s.m_foodEitr * (ReplaceCookingConfig.Eitr.Value - 1f));
            }
            catch (Exception e) { FirstN.Log("replace.cook.tip", 3, "[Everheim/置き換え] 料理: 説明欄で落ちた: " + e.Message); }
        }

        private static string Add(string text, string key, float plus)
        {
            int v = Mathf.RoundToInt(plus);
            if (v <= 0) return text;
            return new Regex("(\\$" + key + ".*?</color>)").Replace(text, "$1 (<color=orange>+" + v.ToString(CultureInfo.InvariantCulture) + "</color>)", 1);
        }
    }

    /// <summary>食べている料理の記録をセーブに残す（上流と同じ鍵）。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.Save))]
    public static class ReplaceCooking_Player_Save
    {
        private static void Prefix(Player __instance)
        {
            try
            {
                if (!ReplaceCooking.Active) return;
                Dictionary<string, int> known = ReplaceCooking.FKnown(__instance);
                foreach (Player.Food food in ReplaceCooking.FFoods(__instance))
                    known[ReplaceCooking.KnownPrefix + food.m_name] = ReplaceCooking.Recorded(food.m_item);
            }
            catch (Exception e) { FirstN.Log("replace.cook.save", 3, "[Everheim/置き換え] 料理: セーブで落ちた: " + e.Message); }
        }
    }

    /// <summary>読み込んだ食べ物は品の雛形（ObjectDB の品）を指しているので、写しを作ってから上乗せする（雛形は書き換えない）。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.Load))]
    public static class ReplaceCooking_Player_Load
    {
        private static void Postfix(Player __instance)
        {
            try
            {
                if (!ReplaceCooking.Active) return;
                Dictionary<string, int> known = ReplaceCooking.FKnown(__instance);
                foreach (Player.Food food in ReplaceCooking.FFoods(__instance))
                {
                    if (food.m_item == null || !known.TryGetValue(ReplaceCooking.KnownPrefix + food.m_name, out int s) || s <= 0) continue;
                    food.m_item = food.m_item.Clone();
                    if (food.m_item.m_customData == null) food.m_item.m_customData = new Dictionary<string, string>();
                    food.m_item.m_customData[ReplaceCooking.DataKey] = "0" + s.ToString(CultureInfo.InvariantCulture);
                    ReplaceCooking.Boost(food.m_item, s);
                }
            }
            catch (Exception e) { FirstN.Log("replace.cook.load", 3, "[Everheim/置き換え] 料理: 読み込みで落ちた: " + e.Message); }
        }
    }
}
