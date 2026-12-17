using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 100_AutoCaps — 全 mod に適応（[V-313]・docs/design/mod_coverage_requirements.md 層A・層B）。
    ///   ①どの mod の防具・盾・武器も、最大まで強化したときの値を段階の上限で頭打ちにする（名前の表に無い品も式で）。
    ///   ②段階が判定できない品（知らない素材が混じる）は丸めずに一覧へ（決裁②）。
    ///   ③新しく入った品・日本語名が無い品を一覧に出す（`BepInEx/config/Everheim/auto/auto_caps.tsv`）。
    /// 式の正本は `tools/auto_caps.py`（同じ式。素材の段階表はそこから `--emit-cs` で書き写す）。
    /// 🔴 バニラの品・Everheim が名前で値を決めた品（GearTweaks.ArmorCaps のセット・ShieldCaps の表・WeaponLines・
    ///   GearTweaks が自分で変えた欄）は触らない。決めた値が勝つ。
    /// </summary>
    internal static class AutoCapsConfig
    {
        public const string Section = "100_AutoCaps";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> ExtraMaterials;
        public static ConfigEntry<string> Exempt;
        public static ConfigEntry<string> Overrides;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、名前の表に無い防具・盾・武器も段階の上限で頭打ちにする（[V-313] 全 mod に適応）。false で元の値に戻す。一覧はどちらでも書く。");
            ExtraMaterials = config.Bind(Section, "ExtraMaterials", "",
                "素材の段階を足す。`素材の内部名=段階` をカンマ区切りで（段階は 草原/黒い森/沼/山/平地/ミストランズ/灰の地/極北/独自系統/行商人）。" +
                "一覧の「知らない素材」に出たものをここへ足すと、次の当て直しから丸まる。");
            Exempt = config.Bind(Section, "Exempt", "",
                "自動の上限から外すもの。セット名（防具）か prefab 名をカンマ区切りで。");
            Overrides = config.Bind(Section, "Overrides", "Sven's Aim=26",
                "式の上限の代わりに使う値。`セット名か prefab 名=上限` をカンマ区切りで。" +
                "既定の Sven's Aim=26 は [V-181] ②（スヴェンを山の基準 26 へ）。式だと軽い鎧の 24 になる。");

            ServerConfig.Register("acOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("acX", () => ExtraMaterials.Value);
            ServerConfig.Register("acEx", () => Exempt.Value);
            ServerConfig.Register("acOv", () => Overrides.Value);
        }

        public static bool IsOn() => Enabled != null && ServerConfig.GetInt("acOn", Enabled.Value ? 1 : 0) == 1;
        public static string Extra() => ExtraMaterials == null ? "" : ServerConfig.GetString("acX", ExtraMaterials.Value);
        public static string ExemptList() => Exempt == null ? "" : ServerConfig.GetString("acEx", Exempt.Value);
        public static string OverrideList() => Overrides == null ? "" : ServerConfig.GetString("acOv", Overrides.Value);
    }

    internal static class AutoCaps
    {
        private const string Log = "[AutoCaps]";

        // ---- 式（tools/auto_caps.py・gear_classify.py・gen_gear_table.py と同じ） ----------------
        private static readonly string[] Tier8 = { "草原", "黒い森", "沼", "山", "平地", "ミストランズ", "灰の地", "極北" };
        private static readonly Dictionary<string, int> Std = new Dictionary<string, int>
        { { "草原", 8 }, { "黒い森", 14 }, { "沼", 20 }, { "山", 26 }, { "平地", 32 }, { "ミストランズ", 38 }, { "灰の地", 44 }, { "極北", 50 } };
        private static readonly Dictionary<string, int> Delta = new Dictionary<string, int>
        { { "重装", 6 }, { "中装", 2 }, { "軽装", -2 }, { "走行", -10 }, { "魔法", -10 } };
        private const int Floor = 8;
        private static readonly Dictionary<string, string> ClassOverride = new Dictionary<string, string>
        { { "Runic", "重装" }, { "Druidic", "重装" } };
        private static readonly Dictionary<string, float> DmgCap = new Dictionary<string, float>
        { { "草原", 60 }, { "黒い森", 100 }, { "沼", 160 }, { "山", 240 }, { "平地", 240 }, { "ミストランズ", 320 }, { "灰の地", 400 }, { "極北", 740 } };
        /// <summary>段階 → 大盾・ふつうの盾・小盾の上限（docs/帯/0*/装備一覧.md §2-2）。</summary>
        private static readonly Dictionary<string, float[]> ShieldCap = new Dictionary<string, float[]>
        {
            { "草原", new float[] { 44, 18, 14 } }, { "黒い森", new float[] { 44, 37, 28 } }, { "沼", new float[] { 72, 60, 40 } },
            { "山", new float[] { 86, 72, 54 } }, { "平地", new float[] { 116, 90, 68 } }, { "ミストランズ", new float[] { 130, 108, 90 } },
            { "灰の地", new float[] { 152, 126, 94 } }, { "極北", new float[] { 170, 144, 100 } },
        };
        private static readonly string[] ShieldKindJa = { "大盾", "ふつうの盾", "小盾" };
        private static readonly string[][] NameHints =
        {
            new[] { "極北", "DeepNorth" }, new[] { "灰の地", "Ashlands" }, new[] { "ミストランズ", "Mistlands" },
            new[] { "平地", "Plains" }, new[] { "山", "Mountain" }, new[] { "沼", "Swamp" }, new[] { "黒い森", "BlackForest" },
            new[] { "草原", "Meadows" },
        };
        private static readonly Dictionary<string, string> StationFloor = new Dictionary<string, string>
        { { "blackforge", "ミストランズ" }, { "piece_magetable", "ミストランズ" } };
        private static readonly HashSet<string> WeaponTypes = new HashSet<string>
        { "OneHandedWeapon", "TwoHandedWeapon", "TwoHandedWeaponLeft", "Bow", "Attach_Atgeir" };
        private static readonly HashSet<string> CoreSlots = new HashSet<string> { "Helmet", "Chest", "Legs" };
        private static readonly Regex FamilyStrip = new Regex(
            "(?i)(armor|helmet|helm|chest|legs|greaves|cape|hood|tunic|vest|pants|trousers|striders|legguards|scalemail|cuirass|skullcage|leather|_TW|JD)");
        private static readonly Regex FamilyTail = new Regex("[_\\d]+$");

        // 素材 → 段階。🔴 手で書かない: `python tools/auto_caps.py --emit-cs` が gen_gear_table.TIERS から書き写す（順番＝強い段階が先）。
        // <tiers>
        private const string TierTable =
            "独自系統\tCWS_Hot_Steel_Finished CWS_Material_Placeholder Arcanium Thunderstorm_Item\n" +
            "行商人\tCoins\n" +
            "極北\tTrophyMoose MooseSinew Gold MooseHide Frostwood NornThread SealHide ElakingHairBundle BjornHide BjornPaw Leatherstraps OrbThunderBlood OrbFrostFire IceCrystal Fenrirhide OozeMork TrophyBlob_Morkhalla\n" +
            "灰の地\tBlackwood GemstoneGreen GemstoneRed GemstoneBlue TrophyMorgen TrophyBonemawSerpent TrophyFader TrophyAsksvin TrophyCharredMelee TrophyCharredArcher TrophyCharredMage TrophyFallenValkyrie TrophyVolture FlametalNew Flametal CharredBone AskHide MorgenSinew MorgenHeart BonemawSerpentTooth CelestialFeather ProustitePowder SulfurStone AskBladder BlobVial\n" +
            "ミストランズ\tCarapace Softtissue Eitr ScaleHide ShardQueen_TW DarkCrystal_TW YggdrasilWood Mandible Bilebag FabricBundle_Mistlands_TW JuteBlack_TW BlackCore BlackMarble JuteBlue Sap Wisp MechanicalSpring DvergrNeedle DvergrKeyFragment TrophySeeker TrophySeekerBrute TrophySeekerQueen TrophyGjall TrophyTick TrophyDvergr\n" +
            "平地\tTrophyBjornUndead UndeadBjornRibcage BlackMetal LoxPelt LoxBone_TW Needle GoblinTotem ShardYagluth_TW LinenThread Linen Tar FabricBundle_Plains_TW Flax Cloudberry TrophyLox TrophyGoblin TrophyGoblinBrute TrophyGoblinBruteBrosBrute TrophyGoblinShaman TrophyGoblinKing YagluthDrop TrophyDeathsquito TrophyGrowth\n" +
            "山\tTrophyWolf TrophyFenring TrophyHatchling TrophySGolem TrophyUlv TrophyCultist TrophyDragonQueen DragonEgg Silver WolfPelt WolfFang WolfClaw WolfHairBundle Obsidian Crystal FreezeGland ShardModer_TW JuteRed FabricBundle_Mountain_TW DragonTear GrizzlyBearPelt_TW ProwlerFang_TW VenomousFang_TW\n" +
            "沼\tTrophyDraugr TrophyDraugrElite TrophyDraugrFem TrophyBlob TrophyLeech TrophySurtling TrophyWraith TrophyBonemass TrophyAbomination Chain Ectoplasm Iron IronScrap WitheredBone Ooze Guck Root Bloodbag Entrails ElderBark ShardBonemass_TW RottenPelt_TW FabricBundle_Swamp_TW Chitin\n" +
            "黒い森\tTrophyGreydwarf TrophyGreydwarfBrute TrophyGreydwarfShaman TrophySkeleton TrophySkeletonPoison TrophyFrostTroll TrophyTheElder TrophyGhost Blueberries Bronze BronzeNails Copper Tin TrollHide TrollBone_TW GreydwarfEye SurtlingCore AncientSeed RazorbackTusk_TW RazorbackLeather_TW BlackBearPelt_TW ShardElder_TW FabricBundle_Blackforest_TW CapeTrollHide Coal Ruby Amber AmberPearl Thistle\n" +
            "草原\tWood RoundLog FineWood Flint Stone LeatherScraps DeerHide HardAntler Feathers Resin Dandelion BoneFragments TrophyEikthyr TrophyBoar TrophyDeer TrophyNeck BoarJerky Mushroom\n";
        // </tiers>

        // ---- 状態 --------------------------------------------------------------------------
        private static readonly HashSet<string> Vanilla = new HashSet<string>(StringComparer.Ordinal);
        private sealed class Rec
        {
            public float A0, P0, A1, P1;                          // 防具・盾: 元の値と当てた後の値
            public HitData.DamageTypes D0, DP0, D1, DP1;          // 武器
        }
        private static readonly Dictionary<ItemDrop.ItemData.SharedData, Rec> Recs = new Dictionary<ItemDrop.ItemData.SharedData, Rec>();
        /// <summary>prefab → 当てた値が後から作り直された回数（ラベル C4）。</summary>
        internal static readonly Dictionary<string, int> Rewrites = new Dictionary<string, int>(StringComparer.Ordinal);
        private static ObjectDB _db;
        private static int _itemCount = -1, _recipeCount = -1;
        private static string _sig;
        private static float _next;
        private static HashSet<string> _newThisSession;

        /// <summary>武器の prefab 名のハッシュ → (段階, 名前)。Apply のたびに作り直す。DamageNet（ラベル C2 の安全網）が使う。</summary>
        private static readonly Dictionary<int, KeyValuePair<string, string>> WeaponTier = new Dictionary<int, KeyValuePair<string, string>>();

        /// <summary>武器の段階の上限（DmgCap）を、prefab 名のハッシュから引く。段階が分からない・武器でなければ false。</summary>
        internal static bool WeaponCapOfHash(int hash, out float cap, out string tier, out string name)
        {
            cap = 0f; tier = "-"; name = "-";
            if (!WeaponTier.TryGetValue(hash, out KeyValuePair<string, string> v)) return false;
            tier = v.Key; name = v.Value;
            return DmgCap.TryGetValue(tier, out cap);
        }

        /// <summary>一番上の段階（極北）の武器の上限。</summary>
        internal static float TopWeaponCap(out string tier)
        {
            tier = Tier8[Tier8.Length - 1];
            return DmgCap[tier];
        }

        /// <summary>バニラの状態異常の名前（ObjectDB の一覧とバニラの品が持つ装備中・セットの効果）。SpeedClamp の状態異常の出口が使う。</summary>
        internal static readonly HashSet<string> VanillaStatusEffects = new HashSet<string>(StringComparer.Ordinal);

        internal static void RememberVanilla(ObjectDB db)
        {
            if (VanillaStatusEffects.Count == 0 && db != null && db.m_StatusEffects != null && db.m_items != null && db.m_items.Count > 0)
            {
                foreach (StatusEffect se in db.m_StatusEffects) if (se != null) VanillaStatusEffects.Add(se.name);
                foreach (GameObject go in db.m_items)
                {
                    ItemDrop.ItemData.SharedData s = go != null ? go.GetComponent<ItemDrop>()?.m_itemData?.m_shared : null;
                    if (s?.m_equipStatusEffect != null) VanillaStatusEffects.Add(s.m_equipStatusEffect.name);
                    if (s?.m_setStatusEffect != null) VanillaStatusEffects.Add(s.m_setStatusEffect.name);
                }
                Plugin.Log.LogInfo($"{Log} バニラの状態異常 {VanillaStatusEffects.Count} 件を覚えた");
            }
            if (Vanilla.Count > 0 || db == null || db.m_items == null) return;
            foreach (GameObject go in db.m_items)
                if (go != null) Vanilla.Add(go.name);
            Plugin.Log.LogInfo($"{Log} バニラの品 {Vanilla.Count} 件を覚えた（ObjectDB.Awake の最初・mod が足す前）");
        }

        private static List<KeyValuePair<string, string>> Pairs(string s)
        {
            var list = new List<KeyValuePair<string, string>>();
            foreach (string raw in (s ?? "").Split(','))
            {
                int eq = raw.IndexOf('=');
                if (eq <= 0) continue;
                list.Add(new KeyValuePair<string, string>(raw.Substring(0, eq).Trim(), raw.Substring(eq + 1).Trim()));
            }
            return list;
        }

        private static Dictionary<string, string> Materials()
        {
            var m = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string line in TierTable.Split('\n'))
            {
                int tab = line.IndexOf('\t');
                if (tab <= 0) continue;
                string tier = line.Substring(0, tab);
                foreach (string mat in line.Substring(tab + 1).Split(' '))
                    if (mat.Length > 0 && !m.ContainsKey(mat)) m[mat] = tier;   // 強い段階が先に来るので、先勝ち
            }
            foreach (KeyValuePair<string, string> kv in Pairs(AutoCapsConfig.Extra())) m[kv.Key] = kv.Value;
            return m;
        }

        /// <summary>段階表の順（強い段階が先）。gen_gear_table._tier_by_materials と同じく、表の上から見て最初に当たった段階。</summary>
        private static List<string> TierOrder()
        {
            var order = new List<string>();
            foreach (string line in TierTable.Split('\n'))
            {
                int tab = line.IndexOf('\t');
                if (tab > 0) order.Add(line.Substring(0, tab));
            }
            return order;
        }

        private static string TierOf(Recipe r, Dictionary<string, string> mats, List<string> order, HashSet<string> craftable, List<string> unknown)
        {
            var names = new List<string>();
            if (r.m_resources != null)
                foreach (Piece.Requirement req in r.m_resources)
                    if (req != null && req.m_resItem != null && !req.m_resItem.name.StartsWith("Upgrader", StringComparison.Ordinal))
                        names.Add(req.m_resItem.name);
            foreach (string n in names)
            {
                if (mats.ContainsKey(n) || craftable.Contains(n)) continue;
                bool hint = false;
                foreach (string[] h in NameHints)
                    if (n.IndexOf(h[1], StringComparison.OrdinalIgnoreCase) >= 0) { hint = true; break; }
                if (!hint) unknown.Add(n);
            }
            if (unknown.Count > 0) return "不明";

            string tier = "不明";
            foreach (string t in order)
            {
                foreach (string n in names)
                    if (mats.TryGetValue(n, out string mt) && mt == t) { tier = t; break; }
                if (tier != "不明") break;
            }
            // 設定で足した段階が表の順に無いとき（ExtraMaterials だけにある段階）も拾う
            if (tier == "不明")
                foreach (string n in names)
                    if (mats.TryGetValue(n, out string mt)) { tier = mt; break; }
            if (tier == "不明")
            {
                string joined = string.Join(" ", names.ToArray());
                foreach (string[] h in NameHints)
                    if (joined.IndexOf(h[1], StringComparison.OrdinalIgnoreCase) >= 0) { tier = h[0]; break; }
            }
            string station = r.m_craftingStation != null ? r.m_craftingStation.name : "";
            if (StationFloor.TryGetValue(station, out string floor)
                && (tier == "不明" || (Array.IndexOf(Tier8, tier) >= 0 && Array.IndexOf(Tier8, tier) < Array.IndexOf(Tier8, floor))))
                tier = floor;
            return tier;
        }

        private static string FamilyOf(GameObject go, ItemDrop.ItemData.SharedData s)
        {
            if (!string.IsNullOrEmpty(s.m_setName)) return s.m_setName.TrimStart('$');
            string key = FamilyStrip.Replace(go.name, "");
            key = FamilyTail.Replace(key, "").Trim('_');
            return (key.Length == 0 ? go.name : key) + "系";
        }

        private static int CapOf(string tier, string klass)
        {
            int d = (tier == "草原" && klass == "軽装") ? 0 : Delta[klass];
            return Math.Max(Floor, Std[tier] + d);
        }

        private static float DmgSum(HitData.DamageTypes d) =>
            d.m_damage + d.m_blunt + d.m_slash + d.m_pierce + d.m_fire + d.m_frost + d.m_lightning + d.m_poison + d.m_spirit;

        private static HitData.DamageTypes Scale(HitData.DamageTypes d, float f)
        {
            d.m_damage *= f; d.m_blunt *= f; d.m_slash *= f; d.m_pierce *= f; d.m_fire *= f;
            d.m_frost *= f; d.m_lightning *= f; d.m_poison *= f; d.m_spirit *= f;   // 伐採・採掘（m_chop・m_pickaxe）は触らない
            return d;
        }

        private static string N(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        // ---- 当てる ------------------------------------------------------------------------

        private sealed class Row
        {
            public GameObject Go; public ItemDrop.ItemData.SharedData S; public string Kind, Tier = "", Klass = "", Family = "", Status = "", Unknown = "";
            public float Before, Cap = -1, After;
        }

        internal static void OnUpdate()
        {
            if (Time.time < _next) return;
            _next = Time.time + 1f;
            ObjectDB db = ObjectDB.instance;
            if (db == null || db.m_items == null || db.m_items.Count == 0 || AutoCapsConfig.Enabled == null) return;
            string sig = Sig();
            bool full = db != _db || db.m_items.Count != _itemCount || (db.m_recipes?.Count ?? 0) != _recipeCount || sig != _sig;
            string why = db != _db ? "ObjectDB の準備" : sig != _sig ? "設定か名前の表が変わった" : "品かレシピの数が変わった";
            if (!full)
            {
                // C4: 当てた値を他の mod（やサーバーの設定の受信）が作り直していないか。作り直されていたら全部当て直す。
                foreach (KeyValuePair<ItemDrop.ItemData.SharedData, Rec> kv in Recs)
                    if (!StillOurs(kv.Key, kv.Value)) { full = true; why = "当てた値が作り直された"; break; }
            }
            if (full) Apply(db, why, sig);
        }

        private static string Sig() =>
            (AutoCapsConfig.IsOn() ? "1|" : "0|") + AutoCapsConfig.Extra() + "|" + AutoCapsConfig.ExemptList() + "|" + AutoCapsConfig.OverrideList()
            + "|" + ShieldCapsConfig.Table() + "|" + ShieldCapsConfig.SetTable() + "|" + (ShieldCapsConfig.IsOn() ? 1 : 0) + "|" + (WeaponLinesConfig.On ? 1 : 0)
            + "|" + (ServerConfig.HasServerValues ? 1 : 0);

        private static bool StillOurs(ItemDrop.ItemData.SharedData s, Rec r)
        {
            if (s.m_itemType == ItemDrop.ItemData.ItemType.Shield) return s.m_blockPower == r.A1 && s.m_blockPowerPerLevel == r.P1;
            if (WeaponTypes.Contains(s.m_itemType.ToString())) return s.m_damages.Equals(r.D1) && s.m_damagesPerLevel.Equals(r.DP1);
            return s.m_armor == r.A1 && s.m_armorPerLevel == r.P1;
        }

        private static void Apply(ObjectDB db, string why, string sig)
        {
            bool on = AutoCapsConfig.IsOn();
            WeaponTier.Clear();
            var mats = Materials();
            var order = TierOrder();
            var exempt = new HashSet<string>(StringComparer.Ordinal);
            foreach (string e in AutoCapsConfig.ExemptList().Split(',')) if (e.Trim().Length > 0) exempt.Add(e.Trim());
            var overrides = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> kv in Pairs(AutoCapsConfig.OverrideList()))
                if (float.TryParse(kv.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float ov)) overrides[kv.Key] = ov;
            var shieldNamed = new HashSet<string>(StringComparer.Ordinal);
            if (ShieldCapsConfig.IsOn())
            {
                foreach (KeyValuePair<string, string> kv in Pairs(ShieldCapsConfig.Table())) shieldNamed.Add(kv.Key);
                // 「この値にする」表（Sets）の盾も名前で決めた品。2026-11-22 まで見ていなかったので、V-487 で Caps から Sets へ移した青銅のタワーシールドが
                // ここで黒い森の上限 44 へ丸め直され、決裁の 50 にならなかった（skill_rec の meas_misc で品質3=44）
                foreach (KeyValuePair<string, string> kv in Pairs(ShieldCapsConfig.SetTable())) shieldNamed.Add(kv.Key);
            }
            var lines = new HashSet<string>(StringComparer.Ordinal);
            if (WeaponLinesConfig.On) foreach (WeaponLines.Row r in WeaponLines.Rows) lines.Add(r.Prefab);

            // 品 → 最初のレシピ（GearDump の recipes.tsv と同じ順）・レシピを持つ品の名前
            var recipeOf = new Dictionary<string, Recipe>(StringComparer.Ordinal);
            var craftable = new HashSet<string>(StringComparer.Ordinal);
            if (db.m_recipes != null)
                foreach (Recipe r in db.m_recipes)
                    if (r != null && r.m_item != null)
                    {
                        craftable.Add(r.m_item.name);
                        if (!recipeOf.ContainsKey(r.m_item.name)) recipeOf[r.m_item.name] = r;
                    }

            // ---- 防具はセット（無ければ見た目の系統）ごとに種類を決める ----
            var rows = new List<Row>();
            var families = new Dictionary<string, List<Row>>(StringComparer.Ordinal);
            var familyOrder = new List<string>();
            foreach (GameObject go in db.m_items)
            {
                ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
                if (drop == null || drop.m_itemData?.m_shared == null) continue;
                ItemDrop.ItemData.SharedData s = drop.m_itemData.m_shared;
                string t = s.m_itemType.ToString();
                bool armor = CoreSlots.Contains(t) || t == "Shoulder";
                if (!armor && t != "Shield" && !WeaponTypes.Contains(t)) continue;
                var row = new Row { Go = go, S = s, Kind = armor ? "防具" : t == "Shield" ? "盾" : "武器" };
                if (!recipeOf.ContainsKey(go.name)) { row.Status = "作れない"; if (t != "Shoulder") rows.Add(row); continue; }
                if (armor)
                {
                    row.Family = FamilyOf(go, s);
                    if (!families.TryGetValue(row.Family, out List<Row> f)) { families[row.Family] = f = new List<Row>(); familyOrder.Add(row.Family); }
                    f.Add(row);
                    if (t != "Shoulder") rows.Add(row);   // マントは防御の上限の対象外（[V-176追記5]）
                }
                else rows.Add(row);
            }

            foreach (string fam in familyOrder)
            {
                List<Row> parts = families[fam];
                List<Row> core = parts.FindAll(p => CoreSlots.Contains(p.S.m_itemType.ToString()));
                if (core.Count == 0) continue;
                var unk = new List<string>();
                string tier = TierOf(recipeOf[core[0].Go.name], mats, order, craftable, unk);
                float mv = 0f;
                foreach (Row p in core) mv += p.S.m_movementModifier;
                mv *= 100f;
                ItemDrop.ItemData.SharedData withSe = parts.Find(p => p.S.m_setStatusEffect != null)?.S;
                int setSize = 0;
                foreach (Row p in parts) setSize = Math.Max(setSize, p.S.m_setSize);
                SE_Stats se = withSe != null ? withSe.m_setStatusEffect as SE_Stats : null;
                bool seActive = withSe != null && setSize > 0 && parts.Count >= setSize;
                if (seActive && se != null) mv += se.m_speedModifier * 100f;
                bool eitr = parts.Exists(p => p.S.m_eitrRegenModifier != 0f) || (seActive && se != null && se.m_eitrRegenMultiplier > 1f);
                string klass = eitr ? "魔法" : mv <= -10f ? "重装" : mv <= -2f ? "中装" : mv < 5f ? "軽装" : "走行";
                if (ClassOverride.TryGetValue(fam, out string ko)) klass = ko;
                foreach (Row p in core)
                {
                    p.Tier = tier; p.Klass = klass; p.Unknown = string.Join(" ", unk.ToArray());
                    if (Std.ContainsKey(tier)) p.Cap = CapOf(tier, klass);
                }
            }

            int capped = 0, restored = 0, unknownN = 0, exemptN = 0, rewrites = 0;
            foreach (Row row in rows)
            {
                ItemDrop.ItemData.SharedData s = row.S;
                string name = row.Go.name;
                int steps = Math.Max(0, s.m_maxQuality - 1);

                // 前回の当ての跡: 当てた値のままなら元の値から計算し直す。作り直されていたら今の値を元とする（C4）。
                Recs.TryGetValue(s, out Rec rec);
                if (rec != null && !StillOurs(s, rec))
                {
                    Rewrites.TryGetValue(name, out int n); Rewrites[name] = n + 1; rewrites++;
                    Recs.Remove(s); rec = null;
                }

                if (row.Kind == "武器")
                {
                    HitData.DamageTypes d0 = rec != null ? rec.D0 : s.m_damages, dp0 = rec != null ? rec.DP0 : s.m_damagesPerLevel;
                    row.Before = DmgSum(d0) + DmgSum(dp0) * steps;
                    if (row.Status == "")
                    {
                        var unk = new List<string>();
                        row.Tier = TierOf(recipeOf[name], mats, order, craftable, unk);
                        row.Unknown = string.Join(" ", unk.ToArray());
                        if (DmgCap.TryGetValue(row.Tier, out float c)) row.Cap = c;
                        WeaponTier[name.GetStableHashCode()] = new KeyValuePair<string, string>(row.Tier, name);
                    }
                    GearTweaks.TweakedFields(s, out _, out bool tweaked, out _);
                    float f = 1f;
                    string st = Decide(row, name, row.Before <= 0f, lines.Contains(name) || tweaked, exempt, overrides, on);
                    if (st == "丸めた") f = row.Cap / row.Before;
                    HitData.DamageTypes d1 = f < 1f ? Scale(d0, f) : d0, dp1 = f < 1f ? Scale(dp0, f) : dp0;
                    row.After = DmgSum(d1) + DmgSum(dp1) * steps;
                    Count(Put(s, rec, f < 1f, () => { s.m_damages = d1; s.m_damagesPerLevel = dp1; },
                                         () => { s.m_damages = d0; s.m_damagesPerLevel = dp0; },
                                         new Rec { D0 = d0, DP0 = dp0, D1 = d1, DP1 = dp1 }), ref capped, ref restored);
                }
                else if (row.Kind == "盾")
                {
                    float b0 = rec != null ? rec.A0 : s.m_blockPower, bp0 = rec != null ? rec.P0 : s.m_blockPowerPerLevel;
                    row.Before = b0 + bp0 * steps;
                    if (row.Status == "")
                    {
                        var unk = new List<string>();
                        row.Tier = TierOf(recipeOf[name], mats, order, craftable, unk);
                        row.Unknown = string.Join(" ", unk.ToArray());
                        int k = s.m_timedBlockBonus <= 1f ? 0 : s.m_timedBlockBonus >= 2f ? 2 : 1;
                        row.Klass = ShieldKindJa[k];
                        if (ShieldCap.TryGetValue(row.Tier, out float[] caps)) row.Cap = caps[k];
                    }
                    GearTweaks.TweakedFields(s, out _, out _, out bool tweaked);
                    string st = Decide(row, name, false, shieldNamed.Contains(name) || tweaked, exempt, overrides, on);
                    float b1 = b0, bp1 = bp0;
                    if (st == "丸めた")
                    {
                        float perTotal = bp0 * steps;   // ShieldCaps と同じ: 素の受け値だけ下げる。伸びだけで超えるなら比で縮める
                        if (row.Cap >= perTotal) b1 = row.Cap - perTotal;
                        else { float r = row.Cap / row.Before; b1 = b0 * r; bp1 = bp0 * r; }
                    }
                    row.After = b1 + bp1 * steps;
                    Count(Put(s, rec, b1 != b0 || bp1 != bp0, () => { s.m_blockPower = b1; s.m_blockPowerPerLevel = bp1; },
                                         () => { s.m_blockPower = b0; s.m_blockPowerPerLevel = bp0; },
                                         new Rec { A0 = b0, P0 = bp0, A1 = b1, P1 = bp1 }), ref capped, ref restored);
                }
                else
                {
                    float a0 = rec != null ? rec.A0 : s.m_armor, ap0 = rec != null ? rec.P0 : s.m_armorPerLevel;
                    row.Before = a0 + ap0 * steps;
                    GearTweaks.TweakedFields(s, out bool tweaked, out _, out _);
                    bool named = !string.IsNullOrEmpty(s.m_setName) && GearTweaks.ArmorCaps.ContainsKey(s.m_setName.TrimStart('$'))
                                 || MeadowsGear.DecidesArmor(name)   // 鹿人の装束 5/7/9/11（111_MeadowsGear・2026-10-30 作者決裁）
                                 || BlackForestLines.DecidesArmor(name)   // 黒い森の6系統と荘厳な兜（125_BlackForestLines・2026-11-22 作者）
                                 || GearRoutes.DecidesArmor(name);   // 装備の道すじの防御（図の版19・2026-11-25 作者「一旦近接の修正した内容を反映させて。」）
                    string st = row.Status == "" ? Decide(row, name, false, named || tweaked, exempt, overrides, on) : row.Status;
                    float a1 = a0, ap1 = ap0;
                    if (st == "丸めた")
                    {
                        // GearTweaks の丸めと同じ: 伸びはバニラの 2/段まで残し、最大まで強化したときを上限ちょうどに
                        ap1 = Math.Min(ap0, GearTweaks.ArmorCapMaxPerLevel);
                        a1 = row.Cap - ap1 * steps;
                        if (a1 < 0f) { a1 = 0f; ap1 = steps > 0 ? row.Cap / steps : 0f; }
                    }
                    row.After = a1 + ap1 * steps;
                    Count(Put(s, rec, a1 != a0 || ap1 != ap0, () => { s.m_armor = a1; s.m_armorPerLevel = ap1; },
                                         () => { s.m_armor = a0; s.m_armorPerLevel = ap0; },
                                         new Rec { A0 = a0, P0 = ap0, A1 = a1, P1 = ap1 }), ref capped, ref restored);
                }
                if (row.Status == "段階が分からない") unknownN++;
                if (row.Status == "バニラ" || row.Status == "名前の表" || row.Status == "外す指定") exemptN++;
            }

            _db = db; _itemCount = db.m_items.Count; _recipeCount = db.m_recipes?.Count ?? 0; _sig = sig;
            int newN = 0, noJa = 0;
            try { Report(rows, out newN, out noJa); }
            catch (Exception e) { Plugin.Log.LogWarning($"{Log} 一覧を書けなかった: {e.Message}"); }
            try { AutoLabels.Run(db); }
            catch (Exception e) { Plugin.Log.LogWarning($"[AutoLabels] 失敗: {e}"); }

            int over = rows.FindAll(r => r.Status == "丸めた").Count;
            Plugin.Log.LogInfo($"{Log} on={(on ? 1 : 0)} items={rows.Count} capped={over}（今回書き換え {capped}・戻した {restored}） unknown={unknownN} exempt={exemptN}" +
                               $" new={newN} noJa={noJa} rewrites={rewrites} vanilla={Vanilla.Count}（{why}）");
        }

        /// <summary>この品をどう扱うかを決めて row.Status に入れる（"丸めた" のときだけ値を変える）。</summary>
        private static string Decide(Row row, string name, bool nothing, bool named, HashSet<string> exempt,
                                     Dictionary<string, float> overrides, bool on)
        {
            if (row.Status != "") return row.Status;
            if (overrides.TryGetValue(name, out float o) || (row.Family != "" && overrides.TryGetValue(row.Family, out o))) row.Cap = o;
            if (Vanilla.Contains(name)) row.Status = "バニラ";
            else if (named) row.Status = "名前の表";
            else if (exempt.Contains(name) || (row.Family != "" && exempt.Contains(row.Family))) row.Status = "外す指定";
            else if (nothing) row.Status = "上限以下";
            else if (row.Cap < 0f) row.Status = (row.Tier == "独自系統" || row.Tier == "行商人") ? "独自の系統" : "段階が分からない";
            else if (row.Before <= row.Cap + 0.01f) row.Status = "上限以下";
            else row.Status = on ? "丸めた" : "上限超え（無効中）";
            return row.Status;
        }

        /// <summary>値を書く／元へ戻す。戻り値: 1=書き換えた・-1=戻した・0=そのまま。</summary>
        private static int Put(ItemDrop.ItemData.SharedData s, Rec rec, bool change, Action write, Action restore, Rec next)
        {
            if (change)
            {
                bool same = rec != null && rec.A1 == next.A1 && rec.P1 == next.P1 && rec.D1.Equals(next.D1) && rec.DP1.Equals(next.DP1);
                write();
                Recs[s] = next;
                return same ? 0 : 1;
            }
            if (rec != null) { restore(); Recs.Remove(s); return -1; }
            return 0;
        }

        private static void Count(int r, ref int capped, ref int restored)
        {
            if (r > 0) capped++;
            else if (r < 0) restored++;
        }

        // ---- 一覧（層B） --------------------------------------------------------------------

        internal static string Dir => Path.Combine(BepInEx.Paths.ConfigPath, Path.Combine("Everheim", "auto"));

        private static void Report(List<Row> rows, out int newN, out int noJa)
        {
            newN = noJa = 0;
            Directory.CreateDirectory(Dir);
            string seenPath = Path.Combine(Dir, "seen.txt");
            if (_newThisSession == null)
            {
                // 前回までに見た品。初回（ファイルが無い）は全部を「見た」にして、新しい品は 0 件から始める。
                var seen = new HashSet<string>(StringComparer.Ordinal);
                bool first = !File.Exists(seenPath);
                if (!first) foreach (string l in File.ReadAllLines(seenPath, Encoding.UTF8)) if (l.Length > 0) seen.Add(l.Trim());
                _newThisSession = new HashSet<string>(StringComparer.Ordinal);
                if (!first) foreach (Row r in rows) if (!seen.Contains(r.Go.name)) _newThisSession.Add(r.Go.name);
                foreach (Row r in rows) seen.Add(r.Go.name);
                var all = new List<string>(seen);
                all.Sort(StringComparer.Ordinal);
                File.WriteAllLines(seenPath, all.ToArray(), new UTF8Encoding(false));
            }

            bool ja = false;
            try { ja = Localization.instance != null && Localization.instance.GetSelectedLanguage() == "Japanese"; } catch { }
            var sb = new StringBuilder("prefab\tkind\ttier\tclass\tfamily\tbefore\tcap\tafter\tstatus\tunknownMaterials\tnew\tnoJa\tname\n");
            foreach (Row r in rows)
            {
                string nm = r.S.m_name ?? "";
                try { if (Localization.instance != null) nm = Localization.instance.Localize(nm); } catch { }
                nm = nm.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
                bool isNew = _newThisSession.Contains(r.Go.name);
                bool noJaName = ja && !HasJapanese(nm);
                if (isNew) newN++;
                if (noJaName) noJa++;
                sb.Append(r.Go.name).Append('\t').Append(r.Kind).Append('\t').Append(r.Tier).Append('\t').Append(r.Klass).Append('\t')
                  .Append(r.Family).Append('\t').Append(N(r.Before)).Append('\t').Append(r.Cap < 0 ? "" : N(r.Cap)).Append('\t')
                  .Append(N(r.After)).Append('\t').Append(r.Status).Append('\t').Append(r.Unknown).Append('\t')
                  .Append(isNew ? "1" : "").Append('\t').Append(ja ? (noJaName ? "1" : "") : "?").Append('\t').Append(nm).Append('\n');
            }
            File.WriteAllText(Path.Combine(Dir, "auto_caps.tsv"), sb.ToString(), new UTF8Encoding(false));
        }

        private static bool HasJapanese(string s)
        {
            foreach (char c in s)
                if ((c >= '぀' && c <= 'ヿ') || (c >= '一' && c <= '鿿')) return true;
            return false;
        }
    }

    /// <summary>バニラの品を、mod が足す前に覚える（ObjectDB.Awake の一番最初）。</summary>
    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_AutoCapsVanilla
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(ObjectDB __instance)
        {
            try { AutoCaps.RememberVanilla(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"[AutoCaps] バニラの品を覚えられなかった: {e.Message}"); }
        }
    }

    /// <summary>1秒おきに「当て直しが要るか」だけ見る（ObjectDB の作り直し・設定の受信・他の mod の作り直し）。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_AutoCaps
    {
        private static void Postfix()
        {
            try { AutoCaps.OnUpdate(); }
            catch (Exception e) { FirstN.Log("autocaps_upd", 3, $"[AutoCaps] 当て直しに失敗した: {e}"); }
        }
    }
}
