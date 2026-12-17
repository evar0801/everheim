using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 装備の道すじ（スキル valheim-gear-routes の図・版7〜11）で決まった分を、品の値へ入れる（2026-11-23）。
    /// セット効果の中身は GearTweaks（LineEffects・SetEffects）と 125_BlackForestLines が持ち、ここは次の3つだけを持つ。
    ///   ① 歩く速さ（1部位ごとの m_movementModifier）
    ///   ② セットの付け替え（軍団兵に剣術・重装、ボーンタイタン・ドラゴンスレイヤーに槍術・重装、シールドメイデンに槍術・軽装）
    ///   ③ スヴェンの鎧: 兜1つで効果が出ていた装備効果を外す・弓とクロスボウを引いている間は装備の遅さを無効
    ///
    /// 作者の言葉（逐語・2026-11-23）:
    ///   「重装は1部位-7%で総合で移動速度が-21%武器なしでこれがいい。軽装は1部位-3%で総合-9%がいい。セット効果は決まっているのを入れて。」
    ///   「剣術みたいに棍棒術の軽装枠にして、シールドメイデンとドヴェルグ鋼は一旦外して保留枠か特別枠に行ってもらおう。あとで考える。」
    ///   「ほかの剣術や棍棒術や斧術みたいにセット効果を合わせつつ、槍術は槍と長柄武器がどちらも盛りつつ、槍術の重装と軽装を保留枠や特別枠からとってきてほしい。」
    ///   「盾術は最も遅くしたいので、1部位-8%で総合-24%にしたい。」
    ///   「スヴェンの鎧は、…合計移動速度低下-10%にし、セット効果を天空:弓レベル+30。ダメージ+10%。攻撃のスタミナ −20%。弓とクロスボウを引いている最中、装備の移動速度低下を一時的に無効にする。」
    /// 防御はどれも今の値のまま（「騎士四着、防御力を下げる必要なくなったね」2026-11-22）。
    /// 切ったとき（GearTweaks の Enabled=false）は GearTweaks の品の控え（ItemState）が元へ戻す。
    /// </summary>
    internal static class GearRoutes
    {
        internal const string Tag = "[GearRoutes] ";
        internal const string SvenSe = "SetEffect_RootArmor 1";
        internal static readonly int SvenSeHash = SvenSe.GetStableHashCode();

        public const float HeavyMove = -0.07f, LightMove = -0.03f, ShieldMove = -0.08f;

        private static string[] P(params string[] a) => a;

        /// <summary>系統の名前・1部位の歩く速さ・品（兜・胴・脚）。</summary>
        private static readonly (string Line, float Move, string[] Pieces)[] Moves =
        {
            ("剣術・重装", HeavyMove, P("heavybronzehelm", "heavybronzechest", "heavybronzelegs",          // 戦猪（黒い森）
                                        "knighthelm", "knightchest", "knightlegs",                          // 騎士（沼）
                                        "ancientironhelm", "ancientironchest", "ancientironlegs",           // 軍団兵（山）
                                        "bphelm", "bpchest", "bplegs",                                      // 黒金属の重装騎士（平地）
                                        "runeknighthelm", "runeknightchest", "runeknightlegs",              // ルーン騎士（霧の地）
                                        "stjudehelm", "stjudechest", "stjudelegs")),                       // 聖ユダ（灰の地）
            ("剣術・軽装", LightMove, P("ArmorBarbarianBronzeHelmetJD", "ArmorBarbarianBronzeChestJD", "ArmorBarbarianBronzeLegsJD",   // 蛮族
                                        "heavywolfhelm", "heavywolfchest", "heavywolflegs",                // ヴァルドル（山）
                                        "ss_lightwraithhelm", "ss_lightwraith", "ss_lightwraith_legs",      // 影の外衣（沼）2026-11-27 装備DB の F19・作者「図どおり入れる」
                                        "ArmorWandererHelmet", "ArmorWandererChest", "ArmorWandererLegs")), // 放浪者の服（平地）同上
            ("棍棒術・重装", HeavyMove, P("ArmorWarriorHelmet", "ArmorWarriorChest", "ArmorWarriorLegs",
                                        "HelmetWarrior_TW", "ArmorWarriorChest_TW", "ArmorWarriorLegs_TW",
                                        "HelmetWarriorSilver_TW", "ArmorWarriorSilverChest_TW", "ArmorWarriorSilverLegs_TW",
                                        "HelmetWarriorBM_TW", "ArmorWarriorBMChest_TW", "ArmorWarriorBMLegs_TW",
                                        "HelmetWarriorCarapace_TW", "ArmorWarriorCarapaceChest_TW", "ArmorWarriorCarapaceLegs_TW",
                                        "HelmetWarriorFlametal_TW", "ArmorWarriorFlametalChest_TW", "ArmorWarriorFlametalLegs_TW")),
            ("棍棒術・軽装", LightMove, P("HelmetVidar_TW", "ArmorVidarChest_TW", "ArmorVidarLegs_TW",
                                        "HelmetVidarBM_TW", "ArmorVidarBMChest_TW", "ArmorVidarBMLegs_TW",
                                        "HelmetVidarCarapace_TW", "ArmorVidarCarapaceChest_TW", "ArmorVidarCarapaceLegs_TW",
                                        "HelmetVidarFlametal_TW", "ArmorVidarFlametalChest_TW", "ArmorVidarFlametalLegs_TW")),
            ("槍術・重装", HeavyMove, P("bronzetrollhelm", "trollchest", "trolllegs",                       // トロル狩り（黒い森）
                                        "bonetitanhelm", "bonetitanchest", "bonetitanlegs",                 // ボーンタイタン（沼）
                                        "ArmorDragonslayerHelmet", "ArmorDragonslayerChest", "ArmorDragonslayerLegs",   // ドラゴンスレイヤー（山）
                                        "HelmetBold_TW", "ArmorBoldChest_TW", "ArmorBoldLegs_TW",
                                        "HelmetBoldCarapace_TW", "ArmorBoldCarapaceChest_TW", "ArmorBoldCarapaceLegs_TW",
                                        "HelmetBoldFlametal_TW", "ArmorBoldFlametalChest_TW", "ArmorBoldFlametalLegs_TW")),
            ("槍術・軽装", LightMove, P("norahhelm", "norahhelmalt", "norahchest", "norahlegs",           // シールドメイデン（平地・保留枠から）
                                        "HelmetLegion_TW", "ArmorLegionChest_TW", "ArmorLegionLegs_TW",
                                        "HelmetLegionFlametal_TW", "ArmorLegionFlametalChest_TW", "ArmorLegionFlametalLegs_TW")),
            ("盾術", ShieldMove, P("ancienthelm", "ancientchest", "ancientlegs",                          // 古代（黒い森）
                                   "ArmorPlateIronHelmetJD", "ArmorPlateIronChestJD", "ArmorPlateIronLegsJD",     // 板金（沼）
                                   "skoghelm", "skogchest", "skoglegs",                                            // ストーンゴーレム（山）2026-11-27 装備DB の F19
                                   "ArmorSerpentHelmet", "ArmorSerpentChest", "ArmorSerpentLegs")),               // 蛇の鱗（平地）同上
        };

        /// <summary>スヴェンの鎧: 胴と脚で合計 −10%（兜は 0）。</summary>
        private static readonly (string Prefab, float Move)[] SvenMoves =
            { ("sven", 0f), ("svenchest", -0.05f), ("svenlegs", -0.05f) };

        /// <summary>セットの付け替え: 品 → (セット名・セットの数・向ける実体)。セット名が null なら元の名前のまま。</summary>
        // ⑤ 防御（図の版19・2026-11-25）。作者「一旦近接の修正した内容を反映させて。」
        //   図の近接の4群（守る・剣で斬る・振り回す・軽く動く）の値: 前の札の最大を次の札の作った時にする（「戦猪のQ1を14にしてほしい…連続させたいの」）・
        //   軽装は重装 −6（「貴方の推奨でいい」）・ナイフ／弓／素手は「防御力と機動力は等価交換」（歩く速さ 2% で防御 1）。
        //   値は作った時の1部位（伸びは今のまま）。黒い森の6系統は BlackForestLines の Armor が持つのでここに無い。
        //   表は gen_routes.py の ROUTES_DUMP から機械で作った（_verify8 の items.tsv の armorApplied ＋ 図との差）。
        // ⑥ 火力特化の服は前の段の同じ部位を素材に食う（2026-11-25 作者「毎回作り直すのではなく、従来の必要素材に前の段の服を要求するようにしよう。」）
        //   作るときに1つ（強化には要らない）。分かれ道の霜巨人は平地の大魔導士から、灰の地のレイスは霧の地の雷術師から。
        private static readonly string[] MageBands = { "BlackForest", "Swamp", "Mountain", "Plains", "Mistlands" };
        private static IEnumerable<(string Item, string Prev)> FirepowerChain()
        {
            for (int i = 1; i < MageBands.Length; i++)
            {
                string b = MageBands[i], a = MageBands[i - 1];
                yield return ($"HelmetSpellslinger_{b}_TW", $"HelmetSpellslinger_{a}_TW");
                yield return ($"ArmorSpellSlingerChest_{b}_TW", $"ArmorSpellSlingerChest_{a}_TW");
                yield return ($"ArmorSpellslingerLegs_{b}_TW", $"ArmorSpellslingerLegs_{a}_TW");
                yield return ($"CapeSpellslinger_{Cape(b)}_TW", $"CapeSpellslinger_{Cape(a)}_TW");
            }
            yield return ("frostmagehelm", "HelmetSpellslinger_Plains_TW");
            yield return ("frostmagechest", "ArmorSpellSlingerChest_Plains_TW");
            yield return ("frostmagelegs", "ArmorSpellslingerLegs_Plains_TW");
            yield return ("ss_wraithhelm", "HelmetSpellslinger_Mistlands_TW");
            yield return ("ss_wraithchest", "ArmorSpellSlingerChest_Mistlands_TW");
            yield return ("ss_wraithlegs", "ArmorSpellslingerLegs_Mistlands_TW");
        }
        private static string Cape(string band) => band == "BlackForest" ? "Blackforest" : band;

        private static readonly (string Prefab, float Armor)[] Armors =
        {
            ("ArmorPlateIronHelmetJD", 20f),   // sw_shield 18→20（+2/段・最大 26）
            ("ArmorPlateIronChestJD", 20f),   // sw_shield 18→20（+2/段・最大 26）
            ("ArmorPlateIronLegsJD", 20f),   // sw_shield 18→20（+2/段・最大 26）
            ("skoghelm", 26f),   // mt_golem 24→26（+2/段・最大 32）
            ("skogchest", 26f),   // mt_golem 24→26（+2/段・最大 32）
            ("skoglegs", 26f),   // mt_golem 24→26（+2/段・最大 32）
            ("ArmorSerpentHelmet", 32f),   // pl_shield 30→32（+2/段・最大 38）
            ("ArmorSerpentChest", 32f),   // pl_shield 30→32（+2/段・最大 38）
            ("ArmorSerpentLegs", 32f),   // pl_shield 30→32（+2/段・最大 38）
            ("bearhelm2", 38f),   // ml_twohand 36→38（+2/段・最大 44）
            ("bearchest2", 38f),   // ml_twohand 36→38（+2/段・最大 44）
            ("bearlegs2", 38f),   // ml_twohand 36→38（+2/段・最大 44）
            ("ss_frodehelm", 44f),   // al_thetis 40→44（+2/段・最大 50）
            ("ss_frodechest", 44f),   // al_thetis 40→44（+2/段・最大 50）
            ("ss_frodelegs", 44f),   // al_thetis 40→44（+2/段・最大 50）
            ("trueskoghelm", 44f),   // al_deepnorth 42→44（+2/段・最大 50）
            ("trueskogchest", 44f),   // al_deepnorth 42→44（+2/段・最大 50）
            ("trueskoglegs", 44f),   // al_deepnorth 42→44（+2/段・最大 50）
            ("ss_korokhelm", 44f),   // al_onslaught 40→44（+2/段・最大 50）
            ("ss_korokchest", 44f),   // al_onslaught 40→44（+2/段・最大 50）
            ("ss_koroklegs", 44f),   // al_onslaught 40→44（+2/段・最大 50）
            ("knighthelm", 20f),   // sw_knight 16→20（+2/段・最大 26）
            ("knightchest", 20f),   // sw_knight 16→20（+2/段・最大 26）
            ("knightlegs", 20f),   // sw_knight 16→20（+2/段・最大 26）
            ("ss_lightwraithhelm", 14f),   // sw_wraith 2→14（+2/段・最大 20）
            ("ss_lightwraith", 14f),   // sw_wraith 2→14（+2/段・最大 20）
            ("ss_lightwraith_legs", 14f),   // sw_wraith 2→14（+2/段・最大 20）
            ("ancientironhelm", 26f),   // mt_shield 22→26（+2/段・最大 32）
            ("ancientironchest", 26f),   // mt_shield 22→26（+2/段・最大 32）
            ("ancientironlegs", 26f),   // mt_shield 22→26（+2/段・最大 32）
            ("heavywolfhelm", 20f),   // mt_twohand 22→20（+2/段・最大 26）
            ("heavywolfchest", 20f),   // mt_twohand 22→20（+2/段・最大 26）
            ("heavywolflegs", 20f),   // mt_twohand 22→20（+2/段・最大 26）
            ("ArmorWandererHelmet", 26f),   // pl_wanderer 22→26（+2/段・最大 32）
            ("ArmorWandererChest", 26f),   // pl_wanderer 22→26（+2/段・最大 32）
            ("ArmorWandererLegs", 26f),   // pl_wanderer 22→26（+2/段・最大 32）
            ("runeknighthelm", 38f),   // ml_shield 34→38（+2/段・最大 44）
            ("runeknightchest", 38f),   // ml_shield 34→38（+2/段・最大 44）
            ("runeknightlegs", 38f),   // ml_shield 34→38（+2/段・最大 44）
            ("samuraihelm", 32f),   // ml_samurai 22→32（+2/段・最大 38）
            ("samuraichest", 32f),   // ml_samurai 22→32（+2/段・最大 38）
            ("samurailegs", 32f),   // ml_samurai 22→32（+2/段・最大 38）
            ("stjudehelm", 44f),   // al_stjude 40→44（+2/段・最大 50）
            ("stjudechest", 44f),   // al_stjude 40→44（+2/段・最大 50）
            ("stjudelegs", 44f),   // al_stjude 40→44（+2/段・最大 50）
            ("warlordhelm", 44f),   // al_warlord 40→44（+2/段・最大 50）
            ("warlordchest", 44f),   // al_warlord 40→44（+2/段・最大 50）
            ("warlordlegs", 44f),   // al_warlord 40→44（+2/段・最大 50）
            ("HelmetVigorous_TW", 14f),   // vig 8→14（+2/段・最大 20）
            ("ArmorVigorousChest_TW", 14f),   // vig 8→14（+2/段・最大 20）
            ("ArmorVigorousLegs_TW", 14f),   // vig 8→14（+2/段・最大 20）
            ("HelmetVigorousIron_TW", 20f),   // sw_axe 14→20（+2/段・最大 26）
            ("ArmorVigorousIronChest_TW", 20f),   // sw_axe 14→20（+2/段・最大 26）
            ("ArmorVigorousIronLegs_TW", 20f),   // sw_axe 14→20（+2/段・最大 26）
            ("HelmetVigorousSilver_TW", 26f),   // mt_axe 20→26（+2/段・最大 32）
            ("ArmorVigorousSilverChest_TW", 26f),   // mt_axe 20→26（+2/段・最大 32）
            ("ArmorVigorousSilverLegs_TW", 26f),   // mt_axe 20→26（+2/段・最大 32）
            ("HelmetVigorousBM_TW", 32f),   // pl_axe 26→32（+2/段・最大 38）
            ("ArmorVigorousBMChest_TW", 32f),   // pl_axe 26→32（+2/段・最大 38）
            ("ArmorVigorousBMLegs_TW", 32f),   // pl_axe 26→32（+2/段・最大 38）
            ("HelmetVigorousCarapace_TW", 38f),   // ml_axe 32→38（+2/段・最大 44）
            ("ArmorVigorousCarapaceChest_TW", 38f),   // ml_axe 32→38（+2/段・最大 44）
            ("ArmorVigorousCarapaceLegs_TW", 38f),   // ml_axe 32→38（+2/段・最大 44）
            ("heavybearhelm", 44f),   // al_axe 40→44（+2/段・最大 50）
            ("heavybearchest", 44f),   // al_axe 40→44（+2/段・最大 50）
            ("heavybearlegs", 44f),   // al_axe 40→44（+2/段・最大 50）
            ("HelmetWarrior_TW", 20f),   // sw_club 14→20（+2/段・最大 26）
            ("ArmorWarriorChest_TW", 20f),   // sw_club 14→20（+2/段・最大 26）
            ("ArmorWarriorLegs_TW", 20f),   // sw_club 14→20（+2/段・最大 26）
            ("HelmetWarriorSilver_TW", 26f),   // mt_club 20→26（+2/段・最大 32）
            ("ArmorWarriorSilverChest_TW", 26f),   // mt_club 20→26（+2/段・最大 32）
            ("ArmorWarriorSilverLegs_TW", 26f),   // mt_club 20→26（+2/段・最大 32）
            ("HelmetWarriorBM_TW", 32f),   // pl_club 26→32（+2/段・最大 38）
            ("ArmorWarriorBMChest_TW", 32f),   // pl_club 26→32（+2/段・最大 38）
            ("ArmorWarriorBMLegs_TW", 32f),   // pl_club 26→32（+2/段・最大 38）
            ("HelmetWarriorCarapace_TW", 38f),   // ml_club 32→38（+2/段・最大 44）
            ("ArmorWarriorCarapaceChest_TW", 38f),   // ml_club 32→38（+2/段・最大 44）
            ("ArmorWarriorCarapaceLegs_TW", 38f),   // ml_club 32→38（+2/段・最大 44）
            ("HelmetWarriorFlametal_TW", 44f),   // al_club 38→44（+2/段・最大 50）
            ("ArmorWarriorFlametalChest_TW", 44f),   // al_club 38→44（+2/段・最大 50）
            ("ArmorWarriorFlametalLegs_TW", 44f),   // al_club 38→44（+2/段・最大 50）
            ("bonetitanhelm", 20f),   // sw_twohand 18→20（+2/段・最大 26）
            ("bonetitanchest", 20f),   // sw_twohand 18→20（+2/段・最大 26）
            ("bonetitanlegs", 20f),   // sw_twohand 18→20（+2/段・最大 26）
            ("ArmorDragonslayerHelmet", 26f),   // mt_spear 24→26（+2/段・最大 32）
            ("ArmorDragonslayerChest", 26f),   // mt_spear 24→26（+2/段・最大 32）
            ("ArmorDragonslayerLegs", 26f),   // mt_spear 24→26（+2/段・最大 32）
            ("HelmetBold_TW", 32f),   // pl_polearm 26→32（+2/段・最大 38）
            ("ArmorBoldChest_TW", 32f),   // pl_polearm 26→32（+2/段・最大 38）
            ("ArmorBoldLegs_TW", 32f),   // pl_polearm 26→32（+2/段・最大 38）
            ("norahhelmalt", 26f),   // pl_maiden 24→26（+2/段・最大 32）
            ("norahchest", 26f),   // pl_maiden 24→26（+2/段・最大 32）
            ("norahlegs", 26f),   // pl_maiden 24→26（+2/段・最大 32）
            ("HelmetBoldCarapace_TW", 38f),   // ml_polearm 32→38（+2/段・最大 44）
            ("ArmorBoldCarapaceChest_TW", 38f),   // ml_polearm 32→38（+2/段・最大 44）
            ("ArmorBoldCarapaceLegs_TW", 38f),   // ml_polearm 32→38（+2/段・最大 44）
            ("HelmetBoldFlametal_TW", 44f),   // al_polearm 38→44（+2/段・最大 50）
            ("ArmorBoldFlametalChest_TW", 44f),   // al_polearm 38→44（+2/段・最大 50）
            ("ArmorBoldFlametalLegs_TW", 44f),   // al_polearm 38→44（+2/段・最大 50）
            ("HelmetTrollLeather", 3f),   // trollL 6→3（+2/段・最大 9）
            ("ArmorTrollLeatherChest", 3f),   // trollL 6→3（+2/段・最大 9）
            ("ArmorTrollLeatherLegs", 3f),   // trollL 6→3（+2/段・最大 9）
            ("HelmetRogue_TW", 2f),   // rogue 6→2（+2/段・最大 8）
            ("ArmorRogueChest_TW", 2f),   // rogue 6→2（+2/段・最大 8）
            ("ArmorRogueLegs_TW", 2f),   // rogue 6→2（+2/段・最大 8）
            ("HelmetRogueIron_TW", 8f),   // sw_knife 10→8（+2/段・最大 14）
            ("ArmorRogueIronChest_TW", 8f),   // sw_knife 10→8（+2/段・最大 14）
            ("ArmorRogueIronLegs_TW", 8f),   // sw_knife 10→8（+2/段・最大 14）
            ("HelmetRogueSilver_TW", 14f),   // mt_knife 16→14（+2/段・最大 20）
            ("ArmorRogueSilverChest_TW", 14f),   // mt_knife 16→14（+2/段・最大 20）
            ("ArmorRogueSilverLegs_TW", 14f),   // mt_knife 16→14（+2/段・最大 20）
            ("HelmetRogueBM_TW", 20f),   // pl_knife 22→20（+2/段・最大 26）
            ("ArmorRogueBMChest_TW", 20f),   // pl_knife 22→20（+2/段・最大 26）
            ("ArmorRogueBMLegs_TW", 20f),   // pl_knife 22→20（+2/段・最大 26）
            ("HelmetRogueCarapace_TW", 26f),   // ml_knife 28→26（+2/段・最大 32）
            ("ArmorRogueCarapaceChest_TW", 26f),   // ml_knife 28→26（+2/段・最大 32）
            ("ArmorRogueCarapaceLegs_TW", 26f),   // ml_knife 28→26（+2/段・最大 32）
            ("ArmorMistlandsHelmet", 33f),   // al_knife 34→33（+2/段・最大 39）
            ("ArmorMistlandsChest", 33f),   // al_knife 34→33（+2/段・最大 39）
            ("ArmorMistlandsLegs", 33f),   // al_knife 34→33（+2/段・最大 39）
            ("HelmetHunter_TW", 2f),   // hunter 5→2（+2/段・最大 8）
            ("ArmorHunterChest_TW", 2f),   // hunter 5→2（+2/段・最大 8）
            ("ArmorHunterLegs_TW", 2f),   // hunter 5→2（+2/段・最大 8）
            ("HelmetHunterIron_TW", 8f),   // sw_bow 10→8（+2/段・最大 14）
            ("ArmorHunterChestIron_TW", 8f),   // sw_bow 10→8（+2/段・最大 14）
            ("ArmorHunterLegsIron_TW", 8f),   // sw_bow 10→8（+2/段・最大 14）
            ("HelmetRoot", 11f),   // sw_root 8→11（+2/段・最大 17）
            ("ArmorRootChest", 11f),   // sw_root 8→11（+2/段・最大 17）
            ("ArmorRootLegs", 11f),   // sw_root 8→11（+2/段・最大 17）
            ("HelmetHunterSilver_TW", 14f),   // mt_bow 15→14（+2/段・最大 20）
            ("ArmorHunterChestSilver_TW", 14f),   // mt_bow 15→14（+2/段・最大 20）
            ("ArmorHunterLegsSilver_TW", 14f),   // mt_bow 15→14（+2/段・最大 20）
            ("HelmetLox", 21f),   // pl_lox 16→21（+2/段・最大 27）
            ("ArmorLoxChest", 21f),   // pl_lox 16→21（+2/段・最大 27）
            ("ArmorLoxLegs", 21f),   // pl_lox 16→21（+2/段・最大 27）
            ("HelmetHunterCarapace_TW", 26f),   // ml_bow 25→26（+2/段・最大 32）
            ("ArmorHunterChestCarapace_TW", 26f),   // ml_bow 25→26（+2/段・最大 32）
            ("ArmorHunterLegsCarapace_TW", 26f),   // ml_bow 25→26（+2/段・最大 32）
            ("heavycarhelm", 29f),   // ml_gjall 28→29（+2/段・最大 35）
            ("heavycarchest", 29f),   // ml_gjall 28→29（+2/段・最大 35）
            ("heavycarlegs", 29f),   // ml_gjall 28→29（+2/段・最大 35）
            ("sven3", 33f),   // al_bow 36→33（+2/段・最大 39）
            ("sven2chest", 33f),   // al_bow 36→33（+2/段・最大 39）
            ("sven2legs", 33f),   // al_bow 36→33（+2/段・最大 39）
            ("HelmetBerserkerHood", 9f),   // sw_bear 7→9（+2/段・最大 15）
            ("ArmorBerserkerChest", 9f),   // sw_bear 7→9（+2/段・最大 15）
            ("ArmorBerserkerLegs", 9f),   // sw_bear 7→9（+2/段・最大 15）
            ("HelmetFenrir_TW", 13f),   // mt_fist 10→13（+2/段・最大 19）
            ("ArmorFenrirChest_TW", 13f),   // mt_fist 10→13（+2/段・最大 19）
            ("ArmorFenrirLegs_TW", 13f),   // mt_fist 10→13（+2/段・最大 19）
            ("HelmetFenrirBM_TW", 18f),   // pl_fist 16→18（+2/段・最大 24）
            ("ArmorFenrirBMChest_TW", 18f),   // pl_fist 16→18（+2/段・最大 24）
            ("ArmorFenrirBMLegs_TW", 18f),   // pl_fist 16→18（+2/段・最大 24）
            ("HelmetBerserkerUndead", 15f),   // pl_vile 12→15（+2/段・最大 21）
            ("ArmorBerserkerUndeadChest", 21f),   // pl_vile 18→21（+2/段・最大 27）
            ("ArmorBerserkerUndeadLegs", 21f),   // pl_vile 18→21（+2/段・最大 27）
            ("HelmetFenrirCarapace_TW", 24f),   // ml_fist 22→24（+2/段・最大 30）
            ("ArmorFenrirCarapaceChest_TW", 24f),   // ml_fist 22→24（+2/段・最大 30）
            ("ArmorFenrirCarapaceLegs_TW", 24f),   // ml_fist 22→24（+2/段・最大 30）
            ("obswolfhelm", 27f),   // ml_heavyfenrir 22→27（+2/段・最大 33）
            ("obswolfchest", 27f),   // ml_heavyfenrir 22→27（+2/段・最大 33）
            ("obswolflegs", 27f),   // ml_heavyfenrir 22→27（+2/段・最大 33）
            ("ss_dragonlordhelm", 28f),   // al_fist 26→28（+2/段・最大 34）
            ("ss_dragonlordchest", 30f),   // al_fist 28→30（+2/段・最大 36）
            ("ss_dragonlordlegs", 30f),   // al_fist 28→30（+2/段・最大 36）
        };

        private static HashSet<string> _armorSet;
        /// <summary>100_AutoCaps: この防具の防御は装備の道すじが決めた（丸めない）。</summary>
        internal static bool DecidesArmor(string prefab)
        {
            if (_armorSet == null) { var h = new HashSet<string>(StringComparer.Ordinal); foreach (var a in Armors) h.Add(a.Prefab); _armorSet = h; }
            return _armorSet.Contains(prefab) || MagicAxes.DecidesArmor(prefab);   // 魔法の服の4軸（2026-11-27）
        }

        private static readonly (string[] Pieces, string SetName, int SetSize, string Se)[] Repoints =
        {
            (P("ancientironhelm", "ancientironchest", "ancientironlegs"), "Everheim_Legionnaire", 3, "SetEffect_Knight"),   // 軍団兵（元はセット無し）→ 剣術・重装
            (P("bonetitanhelm", "bonetitanchest", "bonetitanlegs"), null, 3, "SE_BMBold_TW"),                                // ボーンタイタン（元は Pestilent）→ 槍術・重装
            (P("ArmorDragonslayerHelmet", "ArmorDragonslayerChest", "ArmorDragonslayerLegs"), null, 3, "SE_BMBold_TW"),        // ドラゴンスレイヤー（元はジャンプ）→ 槍術・重装
            (P("norahhelm", "norahhelmalt", "norahchest", "norahlegs"), null, 3, "SE_LegionCarapace_TW"),                     // シールドメイデン（元は棍棒 +15）→ 槍術・軽装
        };

        internal static void ApplyItems(List<string> done, List<string> missing)
        {
            // ① 歩く速さ
            var counts = new List<string>();
            foreach (var m in Moves)
            {
                int n = 0;
                foreach (string p in m.Pieces)
                {
                    if (GearTweaks.Shared(p, missing) is ItemDrop.ItemData.SharedData s) { s.m_movementModifier = m.Move; n++; }
                }
                counts.Add($"{m.Line} {m.Move * 100f:0}%×{n}");
            }
            int sv = 0;
            foreach (var m in SvenMoves)
                if (GearTweaks.Shared(m.Prefab, missing) is ItemDrop.ItemData.SharedData s) { s.m_movementModifier = m.Move; sv++; }
            counts.Add($"スヴェン ×{sv}");
            done.Add("装備の道すじの歩く速さ（" + string.Join("・", counts.ToArray()) + "）");

            // ② セットの付け替え
            int rp = 0;
            foreach (var r in Repoints)
            {
                StatusEffect se = GearTweaks.FindStatusEffect(r.Se);
                if (se == null) { missing.Add(r.Se); continue; }
                foreach (string p in r.Pieces)
                {
                    if (!(GearTweaks.Shared(p, missing) is ItemDrop.ItemData.SharedData s)) continue;
                    if (r.SetName != null) s.m_setName = r.SetName;
                    if (string.IsNullOrEmpty(s.m_setName)) s.m_setName = "Everheim_" + p;
                    s.m_setSize = r.SetSize;
                    s.m_setStatusEffect = se;
                    rp++;
                }
            }
            done.Add($"装備の道すじのセットの付け替え {rp}部位");

            // ③ スヴェンの兜: 装備効果にセット効果と同じ物が入っていて、兜1つで効果が出ていた
            if (GearTweaks.Shared("sven", missing) is ItemDrop.ItemData.SharedData helm
                && helm.m_equipStatusEffect != null && helm.m_equipStatusEffect.name == SvenSe)
            {
                helm.m_equipStatusEffect = null;
                done.Add("スヴェンの兜の装備効果を外した（3部位そろえたときだけ天空）");
            }

            // ④ 修練士の装束（Vikings Magic の癒し手・黒い森）: 与えるダメージ −90% をやめ、習得点の入りを2倍にする（中身は InitiateSet）
            //   2026-11-25 作者「修練士の装束を魔法系の全部の軸の黒い森において。セット効果は4つ集めたら発動で、効果は与えるダメージ-90%の代わりに学習効率が2倍になる。敵に魔法をヒットさせたら追加で3回分の学習を加算する」
            if (GearTweaks.FindStatusEffect(InitiateSet.SeName) is SE_Stats ini)
            {
                ini.m_damageModifier = 1f;
                ini.m_modifyAttackSkill = Skills.SkillType.None;
                ini.m_tooltip = InitiateSet.Tooltip;
                done.Add("修練士の装束: 与えるダメージ −90% をやめ、習得点 ×2・当てたら3回分");
            }
            else missing.Add(InitiateSet.SeName);

            // ⑤ 防御（図の版19）
            int an = 0;
            foreach (var a in Armors)
                if (GearTweaks.Shared(a.Prefab, missing) is ItemDrop.ItemData.SharedData s) { s.m_armor = a.Armor; an++; }
            done.Add($"装備の道すじの防御 {an}部位（前の最大＝次の作った時・軽装は重装 −6・ナイフ／弓／素手は等価交換）");

            // ⑥ 火力特化: 止まっている間のエイトルと火力（FirepowerSet のパッチ）・セット効果の属性耐性を外す（2026-12-06）・前の段の服を素材に
            int fs = FirepowerSet.ApplyStats(missing);
            int fr = 0;
            var recipes = ObjectDB.instance != null ? ObjectDB.instance.m_recipes : null;
            if (recipes != null)
            {
                var byItem = new Dictionary<string, Recipe>(StringComparer.Ordinal);
                foreach (Recipe r in recipes)
                    if (r != null && r.m_item != null && !byItem.ContainsKey(r.m_item.gameObject.name)) byItem[r.m_item.gameObject.name] = r;
                foreach (var (item, prev) in FirepowerChain())
                {
                    if (!byItem.TryGetValue(item, out Recipe r)) { missing.Add("recipe:" + item); continue; }
                    if (GearTweaks.EnsureRequirement(r, prev, 1, 0, missing)) fr++;
                }
            }
            done.Add($"火力特化: 耐性と説明 {fs}組・前の段の服を素材に {fr}品");

            // ⑧ 魔法の服の4軸（万能・火力・回復・血）: 防御の並び・セット効果・前の段の服を素材に（MagicAxes・2026-11-27）
            //   ⑦ より前に当てる（回復の「与えるダメージ −50%」は全部の攻撃に掛かるので、⑦ の換算に入らない）
            MagicAxes.Apply(done, missing);

            // ⑦ 装備の「魔法のダメージ +x%」を「魔法のスキル +x」に換える（MagicTuning・2026-11-25 作者「意志と装備の魔法ダメージを属性魔法スキルの上下を通して影響させればいい」）
            done.Add($"魔法のダメージ%をスキルに換えた {MagicTuning.ApplyDamageToSkill()}件");
        }

        private static readonly Func<Player, bool> _reloadQueued = MakeReloadQueued();

        private static Func<Player, bool> MakeReloadQueued()
        {
            try
            {
                var mi = AccessTools.Method(typeof(Player), "IsReloadActionQueued");
                return mi != null ? AccessTools.MethodDelegate<Func<Player, bool>>(mi) : null;
            }
            catch { return null; }
        }

        /// <summary>弓・クロスボウを引いている（クロスボウは装填している）最中か。</summary>
        internal static bool Drawing(Player p)
        {
            ItemDrop.ItemData w = p.GetCurrentWeapon();
            if (w?.m_shared == null) return false;
            Skills.SkillType t = w.m_shared.m_skillType;
            if (t != Skills.SkillType.Bows && t != Skills.SkillType.Crossbows) return false;
            if (p.IsDrawingBow()) return true;
            return t == Skills.SkillType.Crossbows && _reloadQueued != null && _reloadQueued(p);
        }
    }

    /// <summary>天空（スヴェンの鎧）: 弓とクロスボウを引いている間、装備の移動の補正のうち遅くなる分を 0 にする（速くなる分は残す）。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.GetEquipmentMovementModifier))]
    public static class GearRoutes_SvenDraw
    {
        private static void Postfix(Player __instance, ref float __result)
        {
            try
            {
                if (__result >= 0f || __instance == null || !GearTweaksConfig.On) return;
                SEMan m = __instance.GetSEMan();
                if (m == null || !m.HaveStatusEffect(GearRoutes.SvenSeHash)) return;
                if (GearRoutes.Drawing(__instance)) __result = 0f;
            }
            catch (Exception e) { FirstN.Log("routes_sven", 3, GearRoutes.Tag + "スヴェンの引き中の速さで失敗: " + e.Message); }
        }
    }
}
