// 生成物（手で直さない）。tools/gear_routes_data.py の群「魔法」に載る札の icons を書き出した（2026-11-27）。
// 作り直し: cd tools; python -c "import runpy;d=runpy.run_path('gear_routes_data.py')…"（DECISIONS を MagicDefenseNames で Grep）
namespace Everheim
{
    internal static class MagicDefenseNames
    {
        /// <summary>図の「魔法」の群（万能・火力特化・回復）に載る防具の prefab 名（90 件）。</summary>
        public static readonly string[] FromRoutes =
        {
            "ArmorDeepNorthMageChest", "ArmorDeepNorthMagelegs", "ArmorMageChest", "ArmorMageChest_Ashlands",
            "ArmorMageLegs", "ArmorMageLegs_Ashlands", "ArmorSpellSlingerChest_BlackForest_TW", "ArmorSpellSlingerChest_Mistlands_TW",
            "ArmorSpellSlingerChest_Mountain_TW", "ArmorSpellSlingerChest_Plains_TW", "ArmorSpellSlingerChest_Swamp_TW", "ArmorSpellslingerLegs_BlackForest_TW",
            "ArmorSpellslingerLegs_Mistlands_TW", "ArmorSpellslingerLegs_Mountain_TW", "ArmorSpellslingerLegs_Plains_TW", "ArmorSpellslingerLegs_Swamp_TW",
            "BMR_CrimsonCape", "BMR_CrimsonChest", "BMR_CrimsonHood", "BMR_CrimsonLegs",
            "BMR_PolarWolfCape", "BMR_PolarWolfChest", "BMR_PolarWolfHood", "BMR_PolarWolfLegs",
            "BMR_SeekerCape", "BMR_SeekerChest", "BMR_SeekerHat", "BMR_SeekerLegs",
            "BMR_SorcerersCape", "BMR_SorcerersHat", "BMR_SorcerersTrousers", "BMR_SorcerersTunic",
            "BMR_TatteredCape", "BMR_TatteredChest", "BMR_TatteredHelm", "BMR_TatteredLegs",
            "BMR_WarlocksCape", "BMR_WarlocksHood", "BMR_WarlocksPants", "BMR_WarlocksVest",
            "frostmagechest", "frostmagehelm", "frostmagelegs", "HelmetDNMage",
            "HelmetMage", "HelmetMage_Ashlands", "HelmetSpellslinger_BlackForest_TW", "HelmetSpellslinger_Mistlands_TW",
            "HelmetSpellslinger_Mountain_TW", "HelmetSpellslinger_Plains_TW", "HelmetSpellslinger_Swamp_TW", "RDM_ashlands_cape",
            "RDM_ashlands_chest", "RDM_ashlands_hat", "RDM_ashlands_legs", "RDM_bforest_cape",
            "RDM_bforest_chest", "RDM_bforest_hat", "RDM_bforest_healer_cape", "RDM_bforest_healer_chest",
            "RDM_bforest_healer_helmet", "RDM_bforest_healer_legs", "RDM_bforest_legs", "RDM_mistlands_cape",
            "RDM_mistlands_chest", "RDM_mistlands_hat", "RDM_mistlands_healer_cape", "RDM_mistlands_healer_chest",
            "RDM_mistlands_healer_helmet", "RDM_mistlands_healer_legs", "RDM_mistlands_legs", "RDM_mountain_cape",
            "RDM_mountain_chest", "RDM_mountain_hat", "RDM_mountain_healer_cape", "RDM_mountain_healer_chest",
            "RDM_mountain_healer_helmet", "RDM_mountain_healer_legs", "RDM_mountain_legs", "RDM_plains_cape",
            "RDM_plains_chest", "RDM_plains_hat", "RDM_plains_legs", "RDM_swamp_cape",
            "RDM_swamp_chest", "RDM_swamp_hat", "RDM_swamp_legs", "ss_wraithchest",
            "ss_wraithhelm", "ss_wraithlegs",
        };
    }
}
