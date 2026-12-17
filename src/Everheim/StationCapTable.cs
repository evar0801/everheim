// 自動生成（tools/station_gap.py の結果 docs/research/station_gap_20261121.tsv から）。手で直さない。
// 品ごとに「その品の段の素材で建てられる拡張だけで届く台の段」。強化に要る段の上限にする（StationCap.cs）。
using System.Collections.Generic;

namespace Everheim
{
    internal static class StationCapTable
    {
        internal static readonly Dictionary<string, int> Reach = new Dictionary<string, int>
        {
            { "CrossbowEikthyr_TW", 1 },   // 草原・鹿神のクロスボウ（FletcherTable_TW・最大に要る段 4）
            { "ArmorLeatherChest", 3 },   // 草原・革のチュニック（piece_workbench・最大に要る段 5）
            { "ArmorLeatherChest_TW", 3 },   // 草原・鹿人の皮のチュニック（piece_workbench・最大に要る段 5）
            { "ArmorLeatherLegs", 3 },   // 草原・革のズボン（piece_workbench・最大に要る段 5）
            { "ArmorLeatherLegs_TW", 3 },   // 草原・鹿人の皮のズボン（piece_workbench・最大に要る段 5）
            { "ArmorNobleCape", 3 },   // 草原・貴人のケープ（piece_workbench・最大に要る段 4）
            { "ArmorNobleChest", 3 },   // 草原・貴人の上衣（piece_workbench・最大に要る段 4）
            { "ArmorNobleHelmet", 3 },   // 草原・貴人の帽子（piece_workbench・最大に要る段 4）
            { "ArmorNobleLegs", 3 },   // 草原・貴人のズボン（piece_workbench・最大に要る段 4）
            { "AtgeirFlint_TW", 3 },   // 草原・火打石のアトゲイル（piece_workbench・最大に要る段 5）
            { "AxeEarly", 3 },   // 草原・アーリーアックス（piece_workbench・最大に要る段 4）
            { "AxeFlint", 3 },   // 草原・火打石の斧（piece_workbench・最大に要る段 4）
            { "BackpackSimple", 3 },   // 草原・簡易バックパック（piece_workbench・最大に要る段 4）
            { "BattleaxeFlint_TW", 3 },   // 草原・火打石の双刃斧（piece_workbench・最大に要る段 5）
            { "Bow", 3 },   // 草原・粗雑な弓（piece_workbench・最大に要る段 4）
            { "BowFineWood", 3 },   // 草原・上質な木の弓（piece_workbench・最大に要る段 4）
            { "CapeDeerHide", 3 },   // 草原・鹿皮のケープ（piece_workbench・最大に要る段 5）
            { "CrossbowWood_TW", 3 },   // 草原・粗末なクロスボウ（piece_workbench・最大に要る段 4）
            { "FistFlint_TW", 3 },   // 草原・火打石の鉤爪（piece_workbench・最大に要る段 5）
            { "GreatClub_TW", 3 },   // 草原・大棍棒（piece_workbench・最大に要る段 5）
            { "HelmetLeather", 3 },   // 草原・革の兜（piece_workbench・最大に要る段 5）
            { "HelmetLeather_TW", 3 },   // 草原・鹿人のフード（piece_workbench・最大に要る段 5）
            { "KnifeFlint", 3 },   // 草原・火打石のナイフ（piece_workbench・最大に要る段 4）
            { "MaceFlint_TW", 3 },   // 草原・火打石のメイス（piece_workbench・最大に要る段 4）
            { "ShieldRoots", 3 },   // 草原・根の盾（piece_workbench・最大に要る段 4）
            { "SledgeStagbreaker_TW", 3 },   // 草原・[everheim_item_stagbreaker_tw]（piece_workbench・最大に要る段 5）
            { "SpearFlint", 3 },   // 草原・火打石の槍（piece_workbench・最大に要る段 4）
            { "SwordWood", 3 },   // 草原・木の剣（piece_workbench・最大に要る段 4）
            { "neckchest", 3 },   // 草原・ネック王の鎧（piece_workbench・最大に要る段 5）
            { "necklegs", 3 },   // 草原・ネックの尾の腰巻き（piece_workbench・最大に要る段 5）
            { "BowTrollBone_TW", 3 },   // 黒い森・トロルの骨弓（FletcherTable_TW・最大に要る段 4）
            { "CrossbowBronze_TW", 3 },   // 黒い森・青銅のクロスボウ（FletcherTable_TW・最大に要る段 4）
            { "ArmorSpellSlingerChest_BlackForest_TW", 3 },   // 黒い森・見習い魔道士のローブ（WizardTable_TW・最大に要る段 4）
            { "ArmorSpellslingerLegs_BlackForest_TW", 3 },   // 黒い森・見習い魔道士のズボン（WizardTable_TW・最大に要る段 4）
            { "CapeSpellslinger_Blackforest_TW", 3 },   // 黒い森・見習い魔道士のマント（WizardTable_TW・最大に要る段 4）
            { "HelmetSpellslinger_BlackForest_TW", 3 },   // 黒い森・見習い魔道士のフード（WizardTable_TW・最大に要る段 4）
            { "StaffBlackforest_TW", 3 },   // 黒い森・常緑の杖（WizardTable_TW・最大に要る段 4）
            { "ArmorBarbarianBronzeChestJD", 3 },   // 黒い森・蛮族の胴当て（forge・最大に要る段 4）
            { "ArmorBarbarianBronzeHelmetJD", 3 },   // 黒い森・蛮族の兜（forge・最大に要る段 4）
            { "ArmorBarbarianBronzeLegsJD", 3 },   // 黒い森・蛮族の脚当て（forge・最大に要る段 4）
            { "ArmorBronzeChest", 3 },   // 黒い森・青銅板のキュイラス（forge・最大に要る段 4）
            { "ArmorBronzeLegs", 3 },   // 黒い森・青銅板のレギンス（forge・最大に要る段 4）
            { "ArmorWarriorChest", 3 },   // 黒い森・戦士の胴当て（forge・最大に要る段 4）
            { "ArmorWarriorHelmet", 3 },   // 黒い森・戦士の兜（forge・最大に要る段 4）
            { "ArmorWarriorLegs", 3 },   // 黒い森・戦士の脚当て（forge・最大に要る段 4）
            { "AtgeirBronze", 3 },   // 黒い森・青銅のアトゲイル（forge・最大に要る段 4）
            { "AxeBronze", 3 },   // 黒い森・青銅の斧（forge・最大に要る段 4）
            { "BWA_BronzeBattleAxe", 3 },   // 黒い森・青銅のバトルアックス（forge・最大に要る段 4）
            { "BWA_BronzeHammer", 3 },   // 黒い森・青銅の戦槌（forge・最大に要る段 4）
            { "BWA_BronzeMace", 3 },   // 黒い森・青銅のメイス（forge・最大に要る段 4）
            { "BWA_GiantMace", 3 },   // 黒い森・巨人のメイス（forge・最大に要る段 4）
            { "BastardBone_TW", 3 },   // 黒い森・骨のバスタードソード（forge・最大に要る段 4）
            { "BattleaxeBronze_TW", 3 },   // 黒い森・青銅の双刃斧（forge・最大に要る段 4）
            { "BattlehammerTrollbone_TW", 3 },   // 黒い森・トロルの骨槌（forge・最大に要る段 4）
            { "BronzeBattleaxeHTD", 3 },   // 黒い森・青銅の重斧（forge・最大に要る段 4）
            { "ClaymoreBone_TW", 3 },   // 黒い森・骨のクレイモア（forge・最大に要る段 4）
            { "ClaymoreBronze_TW", 3 },   // 黒い森・青銅のクレイモア（forge・最大に要る段 4）
            { "CudgelBronze_TW", 3 },   // 黒い森・青銅のトゲ棍棒（forge・最大に要る段 5）
            { "DualKnifeBone_TW", 3 },   // 黒い森・骨の双牙（forge・最大に要る段 4）
            { "FistBronze_TW", 3 },   // 黒い森・青銅のナックル（forge・最大に要る段 4）
            { "HelmetBronze", 3 },   // 黒い森・青銅の兜（forge・最大に要る段 4）
            { "KnifeBronze_TW", 3 },   // 黒い森・青銅のナイフ（forge・最大に要る段 5）
            { "KnifeCopper", 3 },   // 黒い森・銅のナイフ（forge・最大に要る段 4）
            { "KnifeViper_TW", 3 },   // 黒い森・ヴァイパー（forge・最大に要る段 5）
            { "MaceBronze", 3 },   // 黒い森・青銅のメイス（forge・最大に要る段 4）
            { "PickaxeBronze", 3 },   // 黒い森・青銅のつるはし（forge・最大に要る段 4）
            { "SledgeBronze_TW", 3 },   // 黒い森・青銅の大槌（forge・最大に要る段 4）
            { "SpearBronze", 3 },   // 黒い森・青銅の槍（forge・最大に要る段 4）
            { "SwordBone_TW", 3 },   // 黒い森・骨の剣（forge・最大に要る段 4）
            { "SwordBronze", 3 },   // 黒い森・青銅の剣（forge・最大に要る段 4）
            { "WarpikeBone_TW", 3 },   // 黒い森・骨の戦槍（forge・最大に要る段 4）
            { "ancientchest", 3 },   // 黒い森・古代の胸当て（forge・最大に要る段 5）
            { "ancienthelm", 3 },   // 黒い森・古代の兜（forge・最大に要る段 5）
            { "ancientlegs", 3 },   // 黒い森・古代の脚当て（forge・最大に要る段 5）
            { "bronzetrollhelm", 3 },   // 黒い森・トロル狩りの兜（forge・最大に要る段 5）
            { "heavybronzechest", 3 },   // 黒い森・戦猪の肩当て（forge・最大に要る段 5）
            { "heavybronzehelm", 3 },   // 黒い森・戦猪の兜（forge・最大に要る段 5）
            { "heavybronzelegs", 3 },   // 黒い森・戦猪の腰当て（forge・最大に要る段 5）
            { "ss_cape_boar", 3 },   // 黒い森・猪皮のケープ（forge・最大に要る段 4）
            { "trollchest", 3 },   // 黒い森・トロル狩りの鎧（forge・最大に要る段 5）
            { "trollhelm", 3 },   // 黒い森・荘厳な兜（forge・最大に要る段 5）
            { "trolllegs", 3 },   // 黒い森・トロル狩りの脚当て（forge・最大に要る段 5）
            { "9bGreaves", 4 },   // 黒い森・Shire Weaved Trousers（piece_workbench・最大に要る段 5）
            { "9bchest", 4 },   // 黒い森・Shire Weaved Garbs（piece_workbench・最大に要る段 5）
            { "ArmorTrollLeatherChest", 4 },   // 黒い森・トロル革のチュニック（piece_workbench・最大に要る段 5）
            { "ArmorTrollLeatherLegs", 4 },   // 黒い森・トロル革のズボン（piece_workbench・最大に要る段 5）
            { "BastardFlint_TW", 4 },   // 黒い森・火打石のバスタードソード（piece_workbench・最大に要る段 5）
            { "CapeTrollBlack_TW", 4 },   // 黒い森・黒のケープ（piece_workbench・最大に要る段 5）
            { "CapeTrollHide", 4 },   // 黒い森・トロル皮のケープ（piece_workbench・最大に要る段 5）
            { "HelmetTrollLeather", 4 },   // 黒い森・トロル革の兜（piece_workbench・最大に要る段 5）
            { "ShieldBoneTower", 4 },   // 黒い森・骨のタワーシールド（piece_workbench・最大に要る段 5）
            { "SwordFlint_TW", 4 },   // 黒い森・火打石の剣（piece_workbench・最大に要る段 5）
            { "chiefchest", 4 },   // 黒い森・族長の胸当て（piece_workbench・最大に要る段 5）
            { "chiefhelmboar", 4 },   // 黒い森・族長の猪頭飾り（piece_workbench・最大に要る段 5）
            { "chiefhelmdeer", 4 },   // 黒い森・族長の鹿頭飾り（piece_workbench・最大に要る段 5）
            { "chieflegs", 4 },   // 黒い森・族長の帯（piece_workbench・最大に要る段 5）
            { "neckhelm", 4 },   // 黒い森・ネック王の冠（piece_workbench・最大に要る段 5）
            { "ninebytePack", 4 },   // 黒い森・Shire Weaved Pack（piece_workbench・最大に要る段 5）
            { "StaffSurtling_TW", 5 },   // 沼・火焔（WizardTable_TW・最大に要る段 6）
            { "ArmorRootChest", 4 },   // 沼・木の根のハルネスク（piece_workbench・最大に要る段 5）
            { "ArmorRootLegs", 4 },   // 沼・木の根のレギンス（piece_workbench・最大に要る段 5）
            { "CapeRotten_TW", 4 },   // 沼・腐った革のケープ（piece_workbench・最大に要る段 5）
            { "HelmetRoot", 4 },   // 沼・木の根の仮面（piece_workbench・最大に要る段 5）
            { "KnifeChitin", 4 },   // 沼・奈落のカミソリ（piece_workbench・最大に要る段 5）
            { "DhakharCape", 4 },   // ミストランズ・アークマゴスの法衣（blackforge・最大に要る段 8）
            { "FrostGodJotnarCape", 4 },   // ミストランズ・ヴァフスルーズニルの礼装（blackforge・最大に要る段 8）
            { "MeldursonCape", 4 },   // ミストランズ・獣王のマント（blackforge・最大に要る段 8）
            { "SunBlock4000", 4 },   // ミストランズ・スヴァリン（blackforge・最大に要る段 5）
            { "ninebytecloak", 4 },   // ミストランズ・エルフのマント（blackforge・最大に要る段 5）
            { "samuraichest", 4 },   // ミストランズ・シーカー武者の翅鎧（blackforge・最大に要る段 5）
            { "samuraihelm", 4 },   // ミストランズ・シーカー武者の面頬（blackforge・最大に要る段 5）
            { "samurailegs", 4 },   // ミストランズ・シーカー武者の脚爪（blackforge・最大に要る段 5）
            { "ArmorMageChest", 3 },   // ミストランズ・エイトル織りのローブ（piece_magetable・最大に要る段 4）
            { "ArmorMageLegs", 3 },   // ミストランズ・エイトル織りのズボン（piece_magetable・最大に要る段 4）
            { "CapeFeather", 3 },   // ミストランズ・羽のケープ（piece_magetable・最大に要る段 4）
            { "HelmetMage", 3 },   // ミストランズ・エイトル織りのフード（piece_magetable・最大に要る段 4）
            { "StaffFireball", 3 },   // ミストランズ・残り火の杖（piece_magetable・最大に要る段 4）
            { "StaffIceShards", 3 },   // ミストランズ・霜の杖（piece_magetable・最大に要る段 4）
            { "StaffShield", 3 },   // ミストランズ・守護の杖（piece_magetable・最大に要る段 4）
            { "StaffSkeleton", 3 },   // ミストランズ・死体起こしの杖（piece_magetable・最大に要る段 4）
            { "druidchest", 3 },   // ミストランズ・ドルイドの毛皮（piece_magetable・最大に要る段 4）
            { "druidhelm", 3 },   // ミストランズ・ドルイドの冠（piece_magetable・最大に要る段 4）
            { "druidlegs", 3 },   // ミストランズ・ドルイドの脚衣（piece_magetable・最大に要る段 4）
            { "frostmagechest", 3 },   // ミストランズ・霜巨人のローブ（piece_magetable・最大に要る段 4）
            { "frostmagehelm", 3 },   // ミストランズ・霜巨人の水晶仮面（piece_magetable・最大に要る段 4）
            { "frostmagelegs", 3 },   // ミストランズ・霜巨人のズボン（piece_magetable・最大に要る段 4）
            { "FireGodSurturCape", 7 },   // 灰の地・不死鳥の炎羽（blackforge・最大に要る段 8）
            { "jmcgoddess", 7 },   // 灰の地・戦乙女の羽衣（blackforge・最大に要る段 8）
            { "ArmorMageChest_Ashlands", 4 },   // 灰の地・エンブラのローブ（piece_magetable・最大に要る段 5）
            { "ArmorMageLegs_Ashlands", 4 },   // 灰の地・エンブラのズボン（piece_magetable・最大に要る段 5）
            { "CapeAsksvin", 4 },   // 灰の地・アスクスヴィンのマント（piece_magetable・最大に要る段 5）
            { "HelmetMage_Ashlands", 4 },   // 灰の地・エンブラの頭巾（piece_magetable・最大に要る段 5）
            { "StaffClusterbomb", 4 },   // 灰の地・破砕の杖（piece_magetable・最大に要る段 5）
            { "StaffGreenRoots", 4 },   // 灰の地・風の杖（piece_magetable・最大に要る段 5）
            { "StaffLightning", 4 },   // 灰の地・赤雷の杖（piece_magetable・最大に要る段 5）
            { "StaffRedTroll", 4 },   // 灰の地・トロルの杖（piece_magetable・最大に要る段 5）
            { "ArmorDeepNorthMageChest", 5 },   // 極北・召喚者のローブ（piece_magetable・最大に要る段 6）
            { "ArmorDeepNorthMagelegs", 5 },   // 極北・召喚者のズボン（piece_magetable・最大に要る段 6）
            { "CapeDeepNorthMage", 5 },   // 極北・召喚者のマント（piece_magetable・最大に要る段 7）
            { "HelmetDNMage", 5 },   // 極北・召喚者の頭飾り（piece_magetable・最大に要る段 6）
            { "StaffFrostOrbs", 5 },   // 極北・北方の復讐（piece_magetable・最大に要る段 6）
            { "StaffOrbofAhri", 5 },   // 極北・残響の棘（piece_magetable・最大に要る段 6）
            { "StaffSpiritCaller", 5 },   // 極北・精霊呼びの杖（piece_magetable・最大に要る段 6）
            { "StaffThunderBlood", 5 },   // 極北・雷撃の杖（piece_magetable・最大に要る段 6）
        };
    }
}
