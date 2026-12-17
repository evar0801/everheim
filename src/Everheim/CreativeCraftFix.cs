using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// クリエイティブで製作の画面が重い件の直し（2026-11-14）。
    ///
    /// 作者の言葉:「クリエイティブで一つ修理するだけでめっちゃラグくなった。ていうかめっちゃラグい。原因の特定の修正だね。」
    ///
    /// 真因（バニラのコードで確かめた）: 素材なし（m_noPlacementCost＝クリエイティブ）のとき、Player.GetAvailableRecipes は
    ///   覚えていない物も作業台が違う物も含めて、全部のレシピ（mod 込みで千件を超える）を返す。InventoryGui.UpdateCraftingPanel は
    ///   修理・製作・持ち物を動かすたびに呼ばれ、そのたびに一覧の行を全部壊して作り直し、1件ずつ HaveRequirements を呼ぶ
    ///   （箱から作る mod などがその中で周りの箱を見る）。千件ぶんの作り直しが、修理1回ごとの大きな引っかかりになる。
    /// 直し:
    ///   ① クリエイティブでは、今いる作業台で作れるレシピだけを並べる（覚えていなくても並ぶ・素材は要らない。作業台が無いときは作業台の要らない物だけ）。
    ///   ② クリエイティブの間の HaveRequirements は、作業台の判定だけで答える（素材を数える処理と、他の mod の上乗せを飛ばす）。
    /// </summary>
    internal static class CreativeCraftFixConfig
    {
        public const string Section = "116_GameModes";
        public static ConfigEntry<bool> RecipesByStation;

        public static void Bind(ConfigFile config)
        {
            RecipesByStation = config.Bind(Section, "CreativeRecipesByStation", true,
                "クリエイティブの製作の一覧を、今いる作業台で作れる物だけにする（覚えていなくても並び、素材は要らない）。切ると全部のレシピが並び、一覧の作り直しが重くなる。各自の端末の設定。");
        }

        internal static bool On(Player p) =>
            p != null && p == Player.m_localPlayer && GameModes.Mode == GameMode.Creative
            && RecipesByStation != null && RecipesByStation.Value;
    }

    [HarmonyPatch(typeof(Player), nameof(Player.GetAvailableRecipes))]
    public static class CreativeCraftFix_GetAvailableRecipes
    {
        private static int _logged;

        private static void Postfix(Player __instance, ref List<Recipe> available)
        {
            try
            {
                if (!CreativeCraftFixConfig.On(__instance) || available == null) return;
                int before = available.Count;
                Player p = __instance;
                available.RemoveAll(r => r == null || !p.RequiredCraftingStation(r, 1, false));
                if (_logged < 3)
                {
                    _logged++;
                    Plugin.Log.LogInfo($"[CreativeCraftFix] クリエイティブの製作の一覧 {before} → {available.Count} 件（今の作業台で作れる物だけ）");
                }
            }
            catch (Exception e) { FirstN.Log("ccf_list", 3, $"[CreativeCraftFix] 一覧で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.HaveRequirements), new[] { typeof(Recipe), typeof(bool), typeof(int), typeof(int) })]
    public static class CreativeCraftFix_HaveRequirements
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Player __instance, Recipe recipe, bool discover, int qualityLevel, ref bool __result)
        {
            try
            {
                if (discover || recipe == null || recipe.m_item == null || !CreativeCraftFixConfig.On(__instance)) return true;
                string dlc = recipe.m_item.m_itemData.m_shared.m_dlc;
                __result = __instance.RequiredCraftingStation(recipe, qualityLevel, true)
                           && (string.IsNullOrEmpty(dlc) || (DLCMan.instance != null && DLCMan.instance.IsDLCInstalled(dlc)));
                return false;
            }
            catch (Exception e)
            {
                FirstN.Log("ccf_req", 3, $"[CreativeCraftFix] 判定で落ちた（元の判定に任せる）: {e.Message}");
                return true;
            }
        }
    }
}
