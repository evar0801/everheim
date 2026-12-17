using System;
using System.Collections.Generic;
using System.Linq;

namespace VNEI.Logic.Compatibility {
    /// <summary>
    ///     Everheim フォーク: 品の地域（草原〜極北）を決める計算と、ボスの討伐の進みで見せるかを決める決まり。
    ///     ゲームの型を使わない（起動せずに試せるように）。ゲームとのつなぎは ProgressGate.cs。
    ///     設計は docs/design/vnei_progress_gate.md。
    /// </summary>
    public static class ProgressRegions {
        public const int Unknown = -1;
        public const int Count = 8;

        /// <summary>地域の順（0=草原 … 7=極北）。</summary>
        public static readonly string[] Names = { "草原", "黒い森", "沼", "山", "平地", "霧の地", "灰の地", "極北" };

        /// <summary>その地域のボスを倒すと立つワールドの鍵（地域の順）。</summary>
        public static readonly string[] BossKeys = {
            "defeated_eikthyr", "defeated_gdking", "defeated_bonemass", "defeated_dragon",
            "defeated_goblinking", "defeated_queen", "defeated_fader", "defeated_frozenking",
        };

        /// <summary>
        ///     種。tools/gen_gear_table.py の TIERS のバニラ8地域ぶんを写し（独自系統・行商人は写さない）、
        ///     バニラの作物・ボスの品を少し足した。TIERS を直したら、ここも合わせる。
        /// </summary>
        public static readonly string[][] Seeds = {
            /* 草原 */ new[] {
                "Wood", "RoundLog", "FineWood", "Flint", "Stone", "LeatherScraps",
                "DeerHide", "HardAntler", "Feathers", "Resin", "Dandelion", "BoneFragments",
                "TrophyEikthyr", "TrophyBoar", "TrophyDeer", "TrophyNeck",
                "BoarJerky", "Mushroom",
                "Raspberry", "Honey", "QueenBee",
            },
            /* 黒い森 */ new[] {
                "TrophyGreydwarf", "TrophyGreydwarfBrute", "TrophyGreydwarfShaman", "TrophySkeleton",
                "TrophySkeletonPoison", "TrophyFrostTroll", "TrophyTheElder", "TrophyGhost",
                "Blueberries",
                "Bronze", "BronzeNails", "Copper", "Tin", "TrollHide", "TrollBone_TW",
                "GreydwarfEye", "SurtlingCore", "AncientSeed",
                "RazorbackTusk_TW", "RazorbackLeather_TW", "BlackBearPelt_TW",
                "ShardElder_TW", "FabricBundle_Blackforest_TW", "CapeTrollHide",
                "Coal", "Ruby", "Amber", "AmberPearl", "Thistle",
                "CarrotSeeds", "Carrot", "MushroomYellow", "CryptKey",
            },
            /* 沼 */ new[] {
                "TrophyDraugr", "TrophyDraugrElite", "TrophyDraugrFem", "TrophyBlob", "TrophyLeech",
                "TrophySurtling", "TrophyWraith", "TrophyBonemass", "TrophyAbomination",
                "Chain", "Ectoplasm",
                "Iron", "IronScrap", "WitheredBone", "Ooze", "Guck", "Root",
                "Bloodbag", "Entrails", "ElderBark", "ShardBonemass_TW",
                "RottenPelt_TW", "FabricBundle_Swamp_TW", "Chitin",
                "TurnipSeeds", "Turnip", "Wishbone",
            },
            /* 山 */ new[] {
                "TrophyWolf", "TrophyFenring", "TrophyHatchling", "TrophySGolem", "TrophyUlv",
                "TrophyCultist", "TrophyDragonQueen", "DragonEgg",
                "Silver", "WolfPelt", "WolfFang", "WolfClaw", "WolfHairBundle",
                "Obsidian", "Crystal", "FreezeGland", "ShardModer_TW", "JuteRed",
                "FabricBundle_Mountain_TW", "DragonTear", "GrizzlyBearPelt_TW",
                "ProwlerFang_TW", "VenomousFang_TW",
                "OnionSeeds", "Onion",
                // 鋼の鍛冶場（OdinsSteelworks）は山に置いた（[V-278]）。TIERS では「独自系統」で隔離しているが、
                // そのままだと丸太だけを見て草原に流れる（2026-09-14 に踏んだ罠）ので、鋼を山の種にする
                "CWS_Hot_Steel", "CWS_Hot_Steel_Finished", "CWS_Material_Placeholder",
            },
            /* 平地 */ new[] {
                "TrophyBjornUndead", "UndeadBjornRibcage",
                "BlackMetal", "LoxPelt", "LoxBone_TW", "Needle", "GoblinTotem",
                "ShardYagluth_TW", "LinenThread", "Linen", "Tar",
                "FabricBundle_Plains_TW", "Flax", "Cloudberry",
                "TrophyLox", "TrophyGoblin", "TrophyGoblinBrute",
                "TrophyGoblinBruteBrosBrute", "TrophyGoblinShaman",
                "TrophyGoblinKing", "YagluthDrop", "TrophyDeathsquito",
                "TrophyGrowth",
                "Barley", "BarleyFlour",
            },
            /* 霧の地 */ new[] {
                "Carapace", "Softtissue", "Eitr", "ScaleHide", "ShardQueen_TW",
                "DarkCrystal_TW", "YggdrasilWood", "Mandible", "Bilebag",
                "FabricBundle_Mistlands_TW", "JuteBlack_TW",
                "BlackCore", "BlackMarble", "JuteBlue", "Sap", "Wisp",
                "MechanicalSpring", "DvergrNeedle", "DvergrKeyFragment",
                "TrophySeeker", "TrophySeekerBrute", "TrophySeekerQueen",
                "TrophyGjall", "TrophyTick", "TrophyDvergr",
                "MushroomJotunPuffs", "MushroomMagecap", "RoyalJelly", "QueenDrop",
            },
            /* 灰の地 */ new[] {
                "Blackwood", "GemstoneGreen", "GemstoneRed", "GemstoneBlue", "TrophyMorgen",
                "TrophyBonemawSerpent", "TrophyFader", "TrophyAsksvin", "TrophyCharredMelee",
                "TrophyCharredArcher", "TrophyCharredMage", "TrophyFallenValkyrie", "TrophyVolture",
                "FlametalNew", "Flametal", "CharredBone", "AskHide", "MorgenSinew",
                "MorgenHeart", "BonemawSerpentTooth", "CelestialFeather",
                "ProustitePowder", "SulfurStone", "AskBladder", "BlobVial",
                "Vineberry", "Fiddleheadfern", "CharcoalResin", "MoltenCore",
            },
            /* 極北 */ new[] {
                "TrophyMoose", "MooseSinew",
                "Gold", "MooseHide", "Frostwood", "NornThread", "SealHide",
                "ElakingHairBundle", "BjornHide", "BjornPaw", "Leatherstraps",
                "OrbThunderBlood", "OrbFrostFire", "IceCrystal", "Fenrirhide",
                "OozeMork", "TrophyBlob_Morkhalla",
            },
        };

        /// <summary>gen_gear_table.py の NAME_HINTS と同じ（先の地域から当てる）。</summary>
        private static readonly KeyValuePair<int, string>[] NameHints = {
            new KeyValuePair<int, string>(7, "DeepNorth"), new KeyValuePair<int, string>(6, "Ashlands"),
            new KeyValuePair<int, string>(5, "Mistlands"), new KeyValuePair<int, string>(4, "Plains"),
            new KeyValuePair<int, string>(3, "Mountain"), new KeyValuePair<int, string>(2, "Swamp"),
            new KeyValuePair<int, string>(1, "BlackForest"), new KeyValuePair<int, string>(0, "Meadows"),
        };

        /// <summary>
        ///     計算に渡すレシピ1件（名前は prefab 名）。作業台は、地域が分かれば材料と同じに下限として効き、
        ///     分からなければ無視する（mod の作業台の地域が決まらないだけで、そこで作る品が全部「不明」に落ちないように）。
        /// </summary>
        public sealed class Recipe {
            public readonly List<string> Inputs = new List<string>();
            public readonly List<string> Stations = new List<string>();
            public readonly List<string> Outputs = new List<string>();
        }

        public static Dictionary<string, int> SeedTable() {
            Dictionary<string, int> table = new Dictionary<string, int>(StringComparer.Ordinal);

            for (int region = 0; region < Seeds.Length; region++) {
                foreach (string name in Seeds[region]) {
                    // 同じ名前が2つの地域にあれば、手前を採る
                    if (!table.TryGetValue(name, out int had) || region < had) {
                        table[name] = region;
                    }
                }
            }

            return table;
        }

        public static int NameHint(string name) {
            if (string.IsNullOrEmpty(name)) {
                return Unknown;
            }

            foreach (KeyValuePair<int, string> hint in NameHints) {
                if (name.IndexOf(hint.Value, StringComparison.OrdinalIgnoreCase) >= 0) {
                    return hint.Key;
                }
            }

            return Unknown;
        }

        /// <summary>
        ///     地域を決める。種は動かさない。それ以外は「その品を作れるレシピのうち、いちばん手前の地域」。
        ///     レシピの地域は「材料と作業台のうち、いちばん先の地域」。地域の分からない材料が1つでもあるレシピは使わない。
        ///     ignoreInputs に入った名前（VNEI の仮の品「どれでも」など）は入力として数えない。
        ///     creatureTrophies は「敵 → 落とすトロフィー」。トロフィーの地域を敵の地域にする（種と同じく動かさない）。
        /// </summary>
        public static Dictionary<string, int> Compute(IList<Recipe> recipes, ICollection<string> allNames,
                                                      Func<string, bool> ignoreInputs,
                                                      IDictionary<string, string> creatureTrophies) {
            Dictionary<string, int> region = SeedTable();
            HashSet<string> fixedNames = new HashSet<string>(region.Keys, StringComparer.Ordinal);

            if (creatureTrophies != null) {
                foreach (KeyValuePair<string, string> pair in creatureTrophies) {
                    if (!fixedNames.Contains(pair.Key) && region.TryGetValue(pair.Value, out int r)) {
                        region[pair.Key] = r;
                        fixedNames.Add(pair.Key);
                    }
                }
            }

            // 3段で決める。後の段は、前の段で決まらなかった品だけを埋める（前の段の値を動かさない）。
            //   ① 材料も作業台も全部地域が分かるレシピだけ（作業台が後から分かって値が上がれない、を避ける）
            //   ② 作業台の地域が分からなければ作業台を無視
            //   ③ 地域の分からない材料があっても、分かる材料のうちいちばん先の地域（tools/gen_gear_table.py の tier_of と同じ考え方）
            // 名前の手がかりは ② と ③ の間に入れる（Wizardry の杖の土台のように、名前に地域が書いてある材料から広げるため）
            Pass(recipes, region, fixedNames, ignoreInputs, true, false, null);
            Pass(recipes, region, fixedNames, ignoreInputs, false, false, OpenNames(region, recipes, allNames));

            if (allNames != null) {
                foreach (string name in allNames) {
                    if (!region.ContainsKey(name)) {
                        int hint = NameHint(name);

                        if (hint != Unknown) {
                            region[name] = hint;
                            fixedNames.Add(name);
                        }
                    }
                }
            }

            Pass(recipes, region, fixedNames, ignoreInputs, false, true, OpenNames(region, recipes, allNames));
            return region;
        }

        /// <summary>まだ地域の決まっていない名前（この段で埋めてよい名前）。</summary>
        private static HashSet<string> OpenNames(Dictionary<string, int> region, IList<Recipe> recipes, ICollection<string> allNames) {
            HashSet<string> open = new HashSet<string>(StringComparer.Ordinal);

            foreach (Recipe recipe in recipes) {
                foreach (string output in recipe.Outputs) {
                    if (!region.ContainsKey(output)) {
                        open.Add(output);
                    }
                }
            }

            return open;
        }

        /// <summary>
        ///     1段ぶん、変わらなくなるまで回す。品の地域＝使えるレシピのうちいちばん手前。値は下がる一方なので必ず止まる（念のため回数に上限）。
        ///     open が null でなければ、その名前だけを書き換える。
        /// </summary>
        private static void Pass(IList<Recipe> recipes, Dictionary<string, int> region, HashSet<string> fixedNames,
                                 Func<string, bool> ignoreInputs, bool stationsRequired, bool lenientInputs, HashSet<string> open) {
            for (int pass = 0; pass < 64; pass++) {
                bool changed = false;

                foreach (Recipe recipe in recipes) {
                    int recipeRegion = Unknown;
                    bool usable = true;

                    foreach (string input in recipe.Inputs) {
                        if (ignoreInputs != null && ignoreInputs(input)) {
                            continue;
                        }

                        if (!region.TryGetValue(input, out int r)) {
                            if (lenientInputs) {
                                continue;
                            }

                            usable = false;
                            break;
                        }

                        if (r > recipeRegion) {
                            recipeRegion = r;
                        }
                    }

                    if (!usable || recipeRegion == Unknown) {
                        continue;
                    }

                    foreach (string station in recipe.Stations) {
                        if (ignoreInputs != null && ignoreInputs(station)) {
                            continue;
                        }

                        if (region.TryGetValue(station, out int r)) {
                            if (r > recipeRegion) {
                                recipeRegion = r;
                            }
                        } else if (stationsRequired) {
                            usable = false;
                            break;
                        }
                    }

                    if (!usable) {
                        continue;
                    }

                    foreach (string output in recipe.Outputs) {
                        if (fixedNames.Contains(output) || (open != null && !open.Contains(output))) {
                            continue;
                        }

                        if (!region.TryGetValue(output, out int had) || recipeRegion < had) {
                            region[output] = recipeRegion;
                            changed = true;
                        }
                    }
                }

                if (!changed) {
                    break;
                }
            }
        }

        /// <summary>
        ///     進み＝倒したボスのうち、いちばん先の地域の次（何も倒していなければ 0＝草原・全部倒せば 8）。
        ///     defeated(i) は地域 i のボスを倒したか。
        /// </summary>
        public static int Reach(Func<int, bool> defeated) {
            int reach = 0;

            for (int i = 0; i < BossKeys.Length; i++) {
                if (defeated(i)) {
                    reach = i + 1;
                }
            }

            return reach;
        }

        /// <summary>品の種類（見せる決まりが種類で違う）。</summary>
        public enum Kind {
            /// <summary>素材・装備・食べ物・建築物など、ふつうの品。</summary>
            Thing,
            /// <summary>生き物（VNEI の ItemType.Creature。湧き場所も含む）。</summary>
            Creature,
            /// <summary>岩・採集物・木・壊せる物・商人・VNEI の仮の品・アイコンの無い物。一覧に出さない。</summary>
            Internal,
        }

        /// <summary>
        ///     レシピを「知っている」か。作業台を全部手に持っていて、材料が1つ以上あって全部手に持っている、
        ///     または出来上がりが1つ以上あって全部手に持っている。
        ///     🔴 VNEI の RecipeInfo.CalcSelfKnown は All() なので、出来上がりが空のレシピ（ドロップの無い生き物・何も落とさない壊せる物）を
        ///     「全部知っている」と判定する。それで不明の生き物や内部用の物が一覧を埋めた（2026-11-14 本番で起動1回）。ここでは空を数えない。
        /// </summary>
        public static bool RecipeKnown(Recipe recipe, ICollection<string> selfKnown, Func<string, bool> ignore) {
            foreach (string station in recipe.Stations) {
                if ((ignore == null || !ignore(station)) && !selfKnown.Contains(station)) {
                    return false;
                }
            }

            return AllKnownNonEmpty(recipe.Inputs, selfKnown, ignore) || AllKnownNonEmpty(recipe.Outputs, selfKnown, ignore);
        }

        private static bool AllKnownNonEmpty(List<string> names, ICollection<string> selfKnown, Func<string, bool> ignore) {
            int counted = 0;

            foreach (string name in names) {
                if (ignore != null && ignore(name)) {
                    continue;
                }

                if (!selfKnown.Contains(name)) {
                    return false;
                }

                counted++;
            }

            return counted > 0;
        }

        /// <summary>
        ///     見せるか。selfKnown＝自分で手に持った、relatedKnown＝関連する品を握った（RecipeKnown のどれか）、trophyHeld＝生き物のトロフィーを手に持った。
        ///     決まりの表は docs/design/vnei_progress_gate.md「見せる品の決まり」。
        /// </summary>
        public static bool Visible(Kind kind, int itemRegion, int reach, bool selfKnown, bool relatedKnown, bool trophyHeld) {
            if (kind == Kind.Internal) {
                return false;
            }

            if (selfKnown) {
                return true;
            }

            if (kind == Kind.Creature) {
                // 生き物は手に持てない。倒し終えた地域の生き物と、トロフィーを拾った（＝倒した）生き物だけ
                return (itemRegion != Unknown && itemRegion < reach) || trophyHeld;
            }

            if (itemRegion == Unknown) {
                return relatedKnown;
            }

            if (itemRegion < reach) {
                return true;
            }

            if (itemRegion == reach) {
                return relatedKnown;
            }

            return false;
        }

        /// <summary>
        ///     全部の品について見せるかを決める（ゲームとのつなぎ ProgressGate と、起動しない試験が同じ道を通る）。
        ///     selfKnown は手に持った品の名前、trophies は「生き物 → トロフィー」。
        /// </summary>
        public static HashSet<string> VisibleSet(IList<Recipe> recipes, IEnumerable<string> names, Func<string, Kind> kindOf,
                                                 IDictionary<string, int> regions, int reach, ICollection<string> selfKnown,
                                                 IDictionary<string, string> trophies, Func<string, bool> ignore) {
            HashSet<string> related = new HashSet<string>(StringComparer.Ordinal);

            foreach (Recipe recipe in recipes) {
                if (!RecipeKnown(recipe, selfKnown, ignore)) {
                    continue;
                }

                foreach (string name in recipe.Inputs) {
                    related.Add(name);
                }

                foreach (string name in recipe.Outputs) {
                    related.Add(name);
                }
            }

            HashSet<string> visible = new HashSet<string>(StringComparer.Ordinal);

            foreach (string name in names) {
                int region = regions != null && regions.TryGetValue(name, out int r) ? r : Unknown;
                bool trophyHeld = trophies != null && trophies.TryGetValue(name, out string trophy) && selfKnown.Contains(trophy);

                if (Visible(kindOf(name), region, reach, selfKnown.Contains(name), related.Contains(name), trophyHeld)) {
                    visible.Add(name);
                }
            }

            return visible;
        }

        /// <summary>
        ///     薄く見せる品（2026-11-18・作者「一部アイテムを拾うだけで、その地域の関連アイテムが薄く見える用にはできないの？」）。
        ///     手に持った品を1つでも含むレシピ（材料・作業台・出来上がりのどれか）に載っていて、まだ見せていない品のうち、
        ///     地域が分かり、その地域が「そのレシピで手に持った品のいちばん先の地域」以下のもの。
        ///     草原の木を拾っただけで灰の地の品が薄く出ないように、拾った品の地域で頭を押さえる。内部用の物は出さない。
        /// </summary>
        public static HashSet<string> HintSet(IList<Recipe> recipes, Func<string, Kind> kindOf, IDictionary<string, int> regions,
                                              ICollection<string> visible, ICollection<string> selfKnown, Func<string, bool> ignore) {
            HashSet<string> hinted = new HashSet<string>(StringComparer.Ordinal);

            int RegionOf(string name) => regions != null && regions.TryGetValue(name, out int r) ? r : Unknown;

            foreach (Recipe recipe in recipes) {
                int heldTop = -1;

                foreach (string name in recipe.Inputs.Concat(recipe.Stations).Concat(recipe.Outputs)) {
                    if ((ignore == null || !ignore(name)) && selfKnown.Contains(name)) {
                        int region = RegionOf(name);

                        if (region != Unknown && region > heldTop) {
                            heldTop = region;
                        }
                    }
                }

                if (heldTop < 0) {
                    continue;
                }

                foreach (string name in recipe.Inputs.Concat(recipe.Stations).Concat(recipe.Outputs)) {
                    if ((ignore != null && ignore(name)) || visible.Contains(name) || hinted.Contains(name)) {
                        continue;
                    }

                    int region = RegionOf(name);

                    if (region != Unknown && region <= heldTop && kindOf(name) != Kind.Internal) {
                        hinted.Add(name);
                    }
                }
            }

            return hinted;
        }

        /// <summary>一覧の並びに使う鍵（地域の分からない品は最後）。</summary>
        public static int SortKey(int itemRegion) {
            return itemRegion == Unknown ? Count : itemRegion;
        }
    }
}
