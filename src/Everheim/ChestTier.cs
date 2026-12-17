using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 300_ChestTier — ダンジョンの箱の5段階（見た目・蓋の動き・中身）（要件 D-19〜D-21・2026-11-23 に PoC として作り、2026-11-24 から本番で稼働中（V-633・V-712・V-724））。
    ///
    /// 作者の言葉:「チェストのプレハブ？テクスチャをネットから拾ってくるかした方が健全だね。まあ都合よく空くときの動きもあったら最高だけど。
    ///   もしそうなる場合はチェストのグレードを5段階用意したいな。そして、チェストの中身を豪華にしよう。」
    ///   「大体にコインと宝石系だけが50%、そのバイオームのガチャ石かまれに今の到達点バイオームのガチャ石が50%ぐらいの間隔で入っている。
    ///   レアな部屋はより多くのお金と宝石にくわえ、ガチャ石が50%とエンチャント済みのアクセサリーが50%の可能性、つまりどちらかとコインになる系が含まれている。」
    ///   「だから言ったじゃん。半分ずつの確率で。」
    ///
    /// 作り:
    ///   ・見た目: バニラの箱の prefab を段ごとに選ぶ（Visuals）。友人の PC にもう入っている物だけを使う（他人の mod の資産は取り出さない）。
    ///     段の差を足すため、段 3 以上の箱に色つきの明かりを1つ付ける（LightColors）。
    ///   ・蓋: バニラは開くと「閉じた形」と「開いた形」が一瞬で入れ替わる（Container.UpdateUseVisual）。
    ///     段つきの箱では、閉じた形の中の一番上の部品（蓋）を奥の縁を軸に LidSeconds かけて回してから入れ替える。蓋の部品が見つからない箱は入れ替えだけ。
    ///   ・段と部屋の種類は ZDO の everheim_chest_grade（1〜5・298_ChestTrap と同じ）と everheim_chest_rare（レアな部屋）。
    ///     段つきの箱が初めて中身を入れるとき（AddDefaultItems の後）に、中身をここの抽選で置き換える。
    ///   ・中身:
    ///     普通の部屋 … コインと宝石。もう1枠は ExtraChance（50%）でその地域のガチャ石（そのうち ReachedChance でワールドの到達点の地域のもの）、残りはなし。
    ///     レアな部屋 … コインと宝石を RareMult 倍。もう1枠は必ず入り、半々でガチャ石（Rare）かエンチャント済みのアクセサリー（地域の魔法の指輪・Magic）。
    ///   ・量（推奨・作者未決裁）: 設計の文書の目安「5層まで潜って戻る1回で数千」「10層で1万以上」に合わせた（コインの幅は Coins）。
    /// </summary>
    internal static class ChestTierConfig
    {
        public const string Section = "300_ChestTier";
        public static ConfigEntry<bool> Enabled, KeepDefault;
        public static ConfigEntry<string> Visuals, LightColors, Coins, Gems, Rings, Models, ModelRoot, Slots, LidSplit;
        public static ConfigEntry<float> ExtraChance, ReachedChance, RareMult, RareGachaChance, LidSeconds, LidAngle;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled2", true, "ダンジョンの箱の段（見た目・蓋の動き・中身）。2026-11-23 に既定を有効にした（古い鍵 Enabled は友人の cfg に false で書かれているので使わない）。素材（ModelRoot）が無い端末ではバニラの箱の見た目のまま。");
            Visuals = c.Bind(Section, "Visuals", "1:TreasureChest_dvergrtower,2:TreasureChest_morkhalla,3:TreasureChest_meadows,4:TreasureChest_meadows,5:TreasureChest_meadows,6:TreasureChest_meadows",
                "段ごとの箱の prefab（バニラ）。Models で差し替える段は、中身の枠・開け閉めの部品だけを借りる。2026-11-23 作者「鉄フレームが一番下」。焦げた骨の籠（TreasureChest_charredfortress）は灰の地の層だけに置く特別な箱。");
            LightColors = c.Bind(Section, "LightColors", "5:FFB24D,6:FFB24D", "段ごとの明かりの色（16進）。書かない段は明かり無し。");
            Models = c.Bind(Section, "Models", "3:G_iron@1.15,4:A_iron@1.3,5:A_gold@1.45,6:A_red@1.45",
                "段ごとに見た目を CC0 の素材へ差し替える（素材_塗り方@大きさ。塗り方は iron・gold・red）。書かない段は Visuals のバニラの箱。段6 は見比べ用（中身は段5と同じ）。2026-11-23 作者「ほぼ全部金でいいよ」「赤も捨てがたいので、どちらも作る」。素材は幅 1m にそろえてから倍率を掛ける。");
            LidSplit = c.Bind(Section, "LidSplit", "G:0.6", "蓋が別の部品になっていない素材を、高さのこの割合で切って蓋にする（素材:割合）。");
            ModelRoot = c.Bind(Section, "ModelRoot", "", "素材の置き場（この下に 素材の名前/xxx.gltf）。空なら差し替えない。");
            Slots = c.Bind(Section, "Slots", "1:4x2,2:5x2,3:5x3,4:6x3,5:8x3,6:8x3", "段ごとの箱の中の枠（幅x高さ）。大きい箱ほど多く（作者「大きいほどおいしくて中の枠が多い」）。");
            Coins = c.Bind(Section, "Coins", "1:15-30,2:30-60,3:60-120,4:150-300,5:300-600", "段ごとのコインの幅。");
            Gems = c.Bind(Section, "Gems", "Amber:1,AmberPearl:2,Ruby:3,SilverNecklace:4", "宝石の prefab と、出始める段。段の数だけ引く（レアは RareMult 倍）。");
            Rings = c.Bind(Section, "Rings", "Meadows:RingBlackForest_TW,BlackForest:RingBlackForest_TW,Swamp:RingSwamp_TW,Mountain:RingMountain_TW,Plains:RingPlains_TW,Mistlands:RingMistlands_TW,AshLands:RingMistlands_TW,DeepNorth:RingMistlands_TW",
                "地域ごとの、レアな部屋のエンチャント済みのアクセサリー（Therzie の魔法の指輪・どの時期でも作れる物）。");
            ExtraChance = c.Bind(Section, "ExtraChance", 0.5f, new ConfigDescription("普通の部屋の箱にガチャ石が入る確率。", new AcceptableValueRange<float>(0f, 1f)));
            ReachedChance = c.Bind(Section, "ReachedChance", 0.1f, new ConfigDescription("ガチャ石が、箱の地域ではなくワールドの到達点の地域の物になる確率（作者「まれに」）。", new AcceptableValueRange<float>(0f, 1f)));
            RareMult = c.Bind(Section, "RareMult", 1.5f, new ConfigDescription("レアな部屋のコインと宝石の倍率。", new AcceptableValueRange<float>(1f, 10f)));
            RareGachaChance = c.Bind(Section, "RareGachaChance", 0.5f, new ConfigDescription("レアな部屋のもう1枠がガチャ石になる確率（残りはエンチャント済みのアクセサリー）。", new AcceptableValueRange<float>(0f, 1f)));
            LidSeconds = c.Bind(Section, "LidSeconds", 0.45f, new ConfigDescription("蓋が開ききるまでの秒。0 で入れ替えだけ。", new AcceptableValueRange<float>(0f, 3f)));
            LidAngle = c.Bind(Section, "LidAngle", 105f, new ConfigDescription("蓋を回す角度。", new AcceptableValueRange<float>(30f, 170f)));
            KeepDefault = c.Bind(Section, "KeepDefault", true, "true で、段つきの箱にバニラ（＋宝の床）の中身を残し、段の品（コイン・宝石・ガチャ石）を上乗せする。false で前のとおり段の品だけ（2026-11-27 友人「霊廟のチェストが娑婆すぎる」）。");
            DeepChestGrades.Bind(c);   // 深層の層ごとの段（DeepChestGrades.cs）
        }
    }

    internal enum ChestExtra { None, Gacha, Ring }

    internal sealed class ChestRoll
    {
        public int Coins;
        public readonly List<KeyValuePair<string, int>> Gems = new List<KeyValuePair<string, int>>();
        public ChestExtra Extra;
        public string ExtraPrefab = "";
        public bool UsedReached;
        public int GemValue;
    }

    internal static class ChestTier
    {
        private const string Tag = "[Everheim/箱の段]";
        public const string GradeKey = "everheim_chest_grade";
        public const string RareKey = "everheim_chest_rare";
        private static readonly int ElPendingKey = "EpicLoot.ChestLootPending".GetStableHashCode();

        // バニラの売値（商人に売ったときのコイン）
        private static readonly Dictionary<string, int> GemValue = new Dictionary<string, int>
        {
            { "Amber", 5 }, { "AmberPearl", 10 }, { "Ruby", 20 }, { "SilverNecklace", 30 },
        };

        private static Dictionary<int, string> Map(string s)
        {
            var d = new Dictionary<int, string>();
            foreach (string kv in (s ?? "").Split(','))
            {
                int i = kv.IndexOf(':');
                if (i > 0 && int.TryParse(kv.Substring(0, i).Trim(), out int k)) d[k] = kv.Substring(i + 1).Trim();
            }
            return d;
        }

        private static Dictionary<string, string> MapS(string s)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string kv in (s ?? "").Split(','))
            {
                int i = kv.IndexOf(':');
                if (i > 0) d[kv.Substring(0, i).Trim()] = kv.Substring(i + 1).Trim();
            }
            return d;
        }

        public static string PrefabFor(int grade)
        {
            var m = Map(ChestTierConfig.Visuals.Value);
            if (m.TryGetValue(Mathf.Clamp(grade, 1, 6), out string p) && ZNetScene.instance != null && ZNetScene.instance.GetPrefab(p) != null) return p;
            return m.TryGetValue(1, out string p1) ? p1 : "TreasureChest_meadows";
        }

        /// <summary>EpicLoot の地域名（ガチャ石の prefab の頭）。</summary>
        public static string BiomeName(Heightmap.Biome b)
        {
            switch (b)
            {
                case Heightmap.Biome.BlackForest: return "BlackForest";
                case Heightmap.Biome.Swamp: return "Swamp";
                case Heightmap.Biome.Mountain: return "Mountain";
                case Heightmap.Biome.Plains: return "Plains";
                case Heightmap.Biome.Mistlands: return "Mistlands";
                case Heightmap.Biome.AshLands: return "AshLands";
                case Heightmap.Biome.DeepNorth: return "DeepNorth";
                case Heightmap.Biome.Ocean: return "Ocean";
                default: return "Meadows";
            }
        }

        private static readonly string[] Order = { "Meadows", "BlackForest", "Swamp", "Mountain", "Plains", "Mistlands", "AshLands", "DeepNorth" };
        private static readonly string[] BossKeys = { "defeated_eikthyr", "defeated_gdking", "defeated_bonemass", "defeated_dragon", "defeated_goblinking", "defeated_queen", "defeated_fader" };

        /// <summary>ワールドの到達点の地域（倒したボスの印から。転移の扉と同じ印）。</summary>
        public static string ReachedBiome()
        {
            int n = 0;
            if (ZoneSystem.instance != null)
                for (int i = 0; i < BossKeys.Length; i++)
                    if (ZoneSystem.instance.GetGlobalKey(BossKeys[i])) n = i + 1;
            return Order[Mathf.Clamp(n, 0, Order.Length - 1)];
        }

        /// <summary>中身の抽選（物は作らない・数えるのにも使う）。</summary>
        public static ChestRoll Roll(int grade, bool rare, string biome, string reached, System.Random rng)
        {
            grade = Mathf.Clamp(grade, 1, 5);
            var r = new ChestRoll();
            float mult = rare ? ChestTierConfig.RareMult.Value : 1f;
            string[] mm = (Map(ChestTierConfig.Coins.Value).TryGetValue(grade, out string cs) ? cs : "10-20").Split('-');
            int lo = int.Parse(mm[0], CultureInfo.InvariantCulture), hi = int.Parse(mm[mm.Length - 1], CultureInfo.InvariantCulture);
            r.Coins = Mathf.RoundToInt(rng.Next(lo, hi + 1) * mult);

            var pool = new List<string>();
            foreach (var kv in MapS(ChestTierConfig.Gems.Value))
                if (int.TryParse(kv.Value, out int from) && grade >= from) pool.Add(kv.Key);
            var counts = new Dictionary<string, int>();
            int picks = Mathf.RoundToInt(grade * mult);
            for (int i = 0; i < picks && pool.Count > 0; i++)
            {
                string g = pool[rng.Next(pool.Count)];
                counts[g] = counts.TryGetValue(g, out int v) ? v + 1 : 1;
            }
            foreach (var kv in counts)
            {
                r.Gems.Add(kv);
                r.GemValue += (GemValue.TryGetValue(kv.Key, out int pv) ? pv : 0) * kv.Value;
            }

            if (!rare)
            {
                if (rng.NextDouble() < ChestTierConfig.ExtraChance.Value) r.Extra = ChestExtra.Gacha;
            }
            else r.Extra = rng.NextDouble() < ChestTierConfig.RareGachaChance.Value ? ChestExtra.Gacha : ChestExtra.Ring;

            if (r.Extra == ChestExtra.Gacha)
            {
                string b = biome;
                if (rng.NextDouble() < ChestTierConfig.ReachedChance.Value) { b = reached; r.UsedReached = true; }
                r.ExtraPrefab = b + (rare ? "_Rare_Unidentified" : "_Magic_Unidentified");
            }
            else if (r.Extra == ChestExtra.Ring)
                r.ExtraPrefab = MapS(ChestTierConfig.Rings.Value).TryGetValue(biome, out string ring) ? ring : "RingBlackForest_TW";
            return r;
        }

        // ---------------- 箱へ入れる ----------------

        public static void Fill(Container c, int grade, bool rare, System.Random rng = null)
        {
            Inventory inv = c.GetInventory();
            if (inv == null) return;
            // 2026-11-27 友人の声「霊廟のチェストが娑婆すぎる（琥珀3個＆コイン３０枚とか）」: 前は中身を全部消して段の品だけにしていたので、
            // 沈んだ墓のバニラの中身（鉄くず10〜20・古木の樹皮20〜30・矢・宝石・強化の巻物・宝の床の下限）が丸ごと消え、段1ではコイン15〜30と琥珀1つ（50%でガチャ石）だけだった。
            // KeepDefault が true なら、バニラ（＋宝の床）の中身を残し、段の品を上乗せする。
            var keep = new List<ItemDrop.ItemData>();
            if (ChestTierConfig.KeepDefault == null || ChestTierConfig.KeepDefault.Value)
                foreach (ItemDrop.ItemData it in inv.GetAllItems()) if (it != null && it.m_shared.m_name != "$item_coins") keep.Add(it.Clone());
            int keepCoins = 0;
            if (ChestTierConfig.KeepDefault == null || ChestTierConfig.KeepDefault.Value)
                foreach (ItemDrop.ItemData it in inv.GetAllItems()) if (it != null && it.m_shared.m_name == "$item_coins") keepCoins += it.m_stack;
            inv.RemoveAll();
            string biome = WorldGenerator.instance != null ? BiomeName(WorldGenerator.instance.GetBiome(c.transform.position)) : "Meadows";
            ChestRoll r = Roll(Mathf.Min(grade, 5), rare, biome, ReachedBiome(), rng ?? new System.Random());
            if (Map(ChestTierConfig.Slots.Value).TryGetValue(grade, out string wh))
            {
                string[] sp = wh.Split('x');
                if (sp.Length == 2 && int.TryParse(sp[0], out int w) && int.TryParse(sp[1], out int h))
                {
                    h = RowsFor(w, h, StacksNeeded(keep.Count, r));
                    Traverse.Create(inv).Field("m_width").SetValue(w);
                    Traverse.Create(inv).Field("m_height").SetValue(h);
                    c.m_width = w; c.m_height = h;
                }
            }
            // EpicLoot は箱の表を開いたときに引く（ZDO に EpicLoot.ChestLootPending を立て、Container.Interact の前で引く・0.14 を逆コンパイルして確かめた）。
            // 段つきの箱はここの中身だけにするので、その印を下ろす（下ろすと TryRoll は引かずに抜ける）。
            ZNetView nv = c.GetComponent<ZNetView>();
            if (nv != null && nv.IsValid()) nv.GetZDO().Set(ElPendingKey, false);
            int kept = 0;
            foreach (ItemDrop.ItemData it in keep) if (inv.AddItem(it)) kept++;
            Add(inv, "Coins", r.Coins + keepCoins);
            foreach (var kv in r.Gems) Add(inv, kv.Key, kv.Value);
            string extra = "なし";
            if (r.Extra == ChestExtra.Gacha) extra = Add(inv, r.ExtraPrefab, 1) ? r.ExtraPrefab : r.ExtraPrefab + "（品が無い）";
            else if (r.Extra == ChestExtra.Ring) extra = AddEnchanted(inv, r.ExtraPrefab);
            var gems = new List<string>();
            foreach (var kv in r.Gems) gems.Add(kv.Key + "×" + kv.Value);
            var keptNames = new List<string>();
            foreach (ItemDrop.ItemData it in keep) keptNames.Add(it.m_dropPrefab != null ? it.m_dropPrefab.name + "×" + it.m_stack : it.m_shared.m_name);
            Plugin.Log.LogInfo(Tag + $" 中身 段={grade} レア={rare} 地域={biome} コイン={r.Coins}(+元の{keepCoins}) 宝石={string.Join(",", gems.ToArray())} もう1枠={extra}{(r.UsedReached ? "（到達点）" : "")}" +
                               $" 元の中身 {kept}/{keep.Count}={(keptNames.Count == 0 ? "-" : string.Join(",", keptNames.ToArray()))}" + (kept < keep.Count ? " CHEST_KEEP_LOST" : ""));
        }

        /// <summary>段の箱の枠（Slots の幅x高さ）。無ければ false。</summary>
        internal static bool SlotSize(int grade, out int w, out int h)
        {
            w = h = 0;
            if (ChestTierConfig.Slots == null || !Map(ChestTierConfig.Slots.Value).TryGetValue(grade, out string wh)) return false;
            string[] sp = wh.Split('x');
            return sp.Length == 2 && int.TryParse(sp[0], out w) && int.TryParse(sp[1], out h);
        }

        /// <summary>読み込む端末の箱の広さ: prefab の広さと段の広さの大きい方（高さは読み込みの後にバニラの UpdateRows が中身に合わせて伸ばす）。</summary>
        internal static int ClientSide(int prefab, int slot) => Math.Max(prefab, slot);

        /// <summary>
        /// 2026-11-27（出す前の反証役の指摘 4-a）: 段の広さを入れるのは Fill（箱を作った端末＝専用サーバー）だけだったので、
        /// 友人の端末では prefab の幅のまま、右の列の品が画面に出なかった。バニラの Inventory.Load は位置を確かめずに品を戻し（skipValidPositionCheck）、
        /// 広さは保存されない。高さは Container.Load の最後の UpdateRows が中身に合わせるが、幅は誰も直さない（どちらも逆コンパイルで読んだ）。
        /// そこで、どの端末でも Container.Awake の後（読み込みの前）に段の広さ以上にする。
        /// </summary>
        internal static void WidenForGrade(Container c, int grade)
        {
            Inventory inv = c != null ? c.GetInventory() : null;
            if (inv == null || !SlotSize(grade, out int w, out int h)) return;
            int nw = ClientSide(inv.GetWidth(), w), nh = ClientSide(inv.GetHeight(), h);
            if (nw == inv.GetWidth() && nh == inv.GetHeight()) return;
            Traverse.Create(inv).Field("m_width").SetValue(nw);
            Traverse.Create(inv).Field("m_height").SetValue(nh);
            c.m_width = nw; c.m_height = nh;
        }

        /// <summary>入れる山の数: 元の中身＋コイン1＋宝石の種類＋もう1枠。</summary>
        internal static int StacksNeeded(int keepCount, ChestRoll r) => keepCount + 1 + r.Gems.Count + (r.Extra != ChestExtra.None ? 1 : 0);

        /// <summary>幅 w の箱に need 山が入る高さ（段の決めた高さより低くはしない）。</summary>
        internal static int RowsFor(int w, int h, int need) => w <= 0 ? h : Mathf.Max(h, (need + w - 1) / w);

        private static bool Add(Inventory inv, string prefab, int n)
        {
            if (n <= 0) return true;
            GameObject pf = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(prefab) : null;
            if (pf == null) { Plugin.Log.LogWarning(Tag + " 品が無い " + prefab); return false; }
            return inv.AddItem(pf, n);
        }

        private static MethodInfo _roll, _save;
        private static Type _rarity;

        /// <summary>地域の魔法の指輪に EpicLoot のエンチャント（Magic）を付けて入れる。付いた効果の数を返す文字列にする。</summary>
        private static string AddEnchanted(Inventory inv, string prefab)
        {
            GameObject pf = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(prefab) : null;
            ItemDrop drop = pf != null ? pf.GetComponent<ItemDrop>() : null;
            if (drop == null) { Plugin.Log.LogWarning(Tag + " 指輪が無い " + prefab); return prefab + "（品が無い）"; }
            ItemDrop.ItemData item = drop.m_itemData.Clone();
            item.m_dropPrefab = pf;
            item.m_stack = 1;
            item.m_quality = 1;
            item.m_durability = item.GetMaxDurability();
            string note = "エンチャント無し";
            try
            {
                if (_roll == null)
                {
                    Type lr = AccessTools.TypeByName("EpicLoot.LootRoller");
                    _rarity = AccessTools.TypeByName("EpicLoot.ItemRarity");
                    Type ext = AccessTools.TypeByName("EpicLoot.ItemDataExtensions");
                    if (lr != null && _rarity != null)
                        _roll = lr.GetMethod("RollMagicItem", new[] { _rarity, typeof(ItemDrop.ItemData), typeof(float), typeof(float) });
                    if (ext != null)
                        foreach (MethodInfo m in ext.GetMethods(BindingFlags.Public | BindingFlags.Static))
                            if (m.Name == "SaveMagicItem" && m.GetParameters().Length == 2) _save = m;
                }
                if (_roll != null && _save != null)
                {
                    object magic = _roll.Invoke(null, new object[] { Enum.Parse(_rarity, "Magic"), item, 0f, 1f });
                    _save.Invoke(null, new object[] { item, magic });
                    var eff = magic != null ? AccessTools.Field(magic.GetType(), "Effects")?.GetValue(magic) as IList : null;
                    note = "Magic・効果 " + (eff != null ? eff.Count : -1);
                }
                else note = "EpicLoot の入口が無い";
            }
            catch (Exception e) { note = "付けるのに失敗 " + (e.InnerException ?? e).Message; }
            bool ok = inv.AddItem(item);
            return prefab + "（" + note + (ok ? "" : "・入らない") + "）";
        }

        // ---------------- 見た目 ----------------

        internal static void Decorate(Container c, int grade)
        {
            ChestModel.Apply(c, grade);
            if (c.transform.Find("everheim_tier_light") != null) return;
            if (!Map(ChestTierConfig.LightColors.Value).TryGetValue(grade, out string hex)) return;
            if (!ColorUtility.TryParseHtmlString("#" + hex, out Color col)) return;
            var go = new GameObject("everheim_tier_light");
            go.transform.SetParent(c.transform, false);
            go.transform.localPosition = new Vector3(0f, 1.4f, 0.9f);
            Light l = go.AddComponent<Light>();
            l.type = LightType.Point;
            l.color = col;
            l.range = 2.5f + grade * 0.5f;
            l.intensity = 0.8f + 0.3f * (grade - 3);
            l.shadows = LightShadows.None;
        }

        internal static int GradeOf(Container c, out bool rare)
        {
            rare = false;
            ZNetView nv = c.GetComponent<ZNetView>();
            ZDO zdo = nv != null && nv.IsValid() ? nv.GetZDO() : null;
            if (zdo == null) return 0;
            rare = zdo.GetBool(RareKey);
            return zdo.GetInt(GradeKey);
        }

        /// <summary>試験・ダンジョン用: 段の箱を置く。</summary>
        public static Container Place(int grade, bool rare, Vector3 pos, Quaternion rot)
        {
            GameObject pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(PrefabFor(grade)) : null;
            if (pf == null) return null;
            GameObject go = UnityEngine.Object.Instantiate(pf, pos, rot);
            Container c = go.GetComponent<Container>();
            ZNetView nv = go.GetComponent<ZNetView>();
            if (nv != null && nv.IsValid())
            {
                nv.GetZDO().Set(GradeKey, grade);
                nv.GetZDO().Set(RareKey, rare);
            }
            if (c != null)
            {
                Decorate(c, grade);
                Fill(c, grade, rare);
            }
            return c;
        }

        /// <summary>試験用: 蓋を開け閉めする（SetInUse と同じ道を通す）。</summary>
        public static void SetOpen(Container c, bool open)
        {
            if (c == null) return;
            ZNetView nv = c.GetComponent<ZNetView>();
            if (nv != null && nv.IsValid() && !nv.IsOwner()) nv.ClaimOwnership();
            c.SetInUse(open);
        }

        /// <summary>prefab の作りをログに出す（蓋の部品が見つかるか）。</summary>
        public static void LogInfo()
        {
            if (ZNetScene.instance == null) return;
            var names = new List<string>();
            foreach (GameObject pf in ZNetScene.instance.m_prefabs)
                if (pf != null && pf.name.StartsWith("TreasureChest", StringComparison.Ordinal)) names.Add(pf.name);
            names.Sort(StringComparer.Ordinal);
            Plugin.Log.LogInfo(Tag + " TreasureChest の prefab " + names.Count + " 種: " + string.Join(",", names.ToArray()));
            for (int g = 1; g <= 5; g++)
            {
                string p = PrefabFor(g);
                Container c = ZNetScene.instance.GetPrefab(p)?.GetComponent<Container>();
                Transform lid = c != null ? ChestLid.FindLid(c, out string why) : null;
                Plugin.Log.LogInfo(Tag + $" 段{g} {p}: 開いた形={(c != null && c.m_open != null ? c.m_open.name : "なし")} 閉じた形={(c != null && c.m_closed != null ? c.m_closed.name : "なし")} 蓋={(lid != null ? lid.name : "なし")} 広さ={(c != null ? c.m_width + "x" + c.m_height : "?")}");
            }
        }
    }

    /// <summary>蓋の動き。閉じた形の中の一番上の部品を、奥の縁を軸に回してから開いた形へ入れ替える。</summary>
    internal sealed class ChestLid : MonoBehaviour
    {
        private Container _c;
        private bool _shown;   // 今、開いた形を見せているか
        private Coroutine _co;

        internal static Transform FindLid(Container c, out string why)
        {
            why = "";
            if (c.m_closed == null) { why = "閉じた形が無い"; return null; }
            Renderer[] rs = c.m_closed.GetComponentsInChildren<Renderer>(true);
            if (rs.Length == 0) { why = "閉じた形に部品が無い"; return null; }
            if (rs.Length == 1) return rs[0].transform;   // バニラの宝箱は閉じた形＝蓋そのもの（woodchesttop_closed など・prefab_read.py で確かめた）
            Bounds all = rs[0].bounds;
            foreach (Renderer r in rs) all.Encapsulate(r.bounds);
            Renderer best = null;
            foreach (Renderer r in rs)
            {
                if (r.bounds.size.y > all.size.y * 0.6f) continue;   // 箱全体の部品は蓋ではない
                if (best == null || r.bounds.center.y > best.bounds.center.y) best = r;
            }
            if (best == null) { why = "蓋らしい部品が無い"; return null; }
            return best.transform;
        }

        internal static void OnVisual(Container c, bool inUse)
        {
            if (!ChestTierConfig.Enabled.Value || c.m_open == null || c.m_closed == null) return;
            if (ChestTier.GradeOf(c, out _) <= 0) return;
            ChestLid lid = c.GetComponent<ChestLid>() ?? c.gameObject.AddComponent<ChestLid>();
            lid._c = c;
            lid.Set(inUse);
        }

        private void Set(bool open)
        {
            if (open == _shown) { Apply(open); return; }
            _shown = open;
            if (_co != null) { StopCoroutine(_co); _co = null; }
            if (open && ChestTierConfig.LidSeconds.Value > 0f) _co = StartCoroutine(Open());
            else Apply(open);
        }

        private void Apply(bool open)
        {
            if (_co != null) return;   // 動いている間は見た目を動きに任せる
            _c.m_open.SetActive(open);
            _c.m_closed.SetActive(!open);
        }

        private IEnumerator Open()
        {
            Transform lid = FindLid(_c, out string why);
            _c.m_open.SetActive(false);
            _c.m_closed.SetActive(true);
            if (lid == null)
            {
                Plugin.Log.LogInfo("[Everheim/箱の段] 蓋の部品が無いので入れ替えだけ（" + why + "）");
                _co = null; Apply(true); yield break;
            }
            Vector3 lp = lid.localPosition; Quaternion lr = lid.localRotation;
            Renderer rend = lid.GetComponent<Renderer>();
            Bounds b = rend != null ? rend.bounds : new Bounds(lid.position, Vector3.one * 0.5f);
            Vector3 back = -_c.transform.forward;
            Vector3 pivot = b.center + back * Vector3.Scale(b.extents, new Vector3(Mathf.Abs(back.x), 0f, Mathf.Abs(back.z))).magnitude - Vector3.up * b.extents.y;   // 蓋の奥の下の縁
            Vector3 axis = _c.transform.right;
            float dur = ChestTierConfig.LidSeconds.Value, ang = ChestTierConfig.LidAngle.Value, done = 0f, t = 0f;
            while (t < dur)
            {
                t += Time.deltaTime;
                float e = 1f - Mathf.Pow(1f - Mathf.Clamp01(t / dur), 3f);   // 速く開き始めて、ゆっくり止まる
                float target = -ang * e;
                lid.RotateAround(pivot, axis, target - done);
                done = target;
                yield return null;
            }
            yield return new WaitForSeconds(0.08f);
            lid.localPosition = lp; lid.localRotation = lr;
            _co = null;
            Apply(_shown);
        }
    }

    [HarmonyPatch(typeof(Container), "UpdateUseVisual")]
    internal static class ChestTier_UseVisual_Patch
    {
        private static void Postfix(Container __instance, bool ___m_inUse, ZNetView ___m_nview)
        {
            try
            {
                bool flag = ___m_nview != null && ___m_nview.IsValid() && (___m_nview.IsOwner() ? ___m_inUse : ___m_nview.GetZDO().GetInt(ZDOVars.s_inUse) == 1);
                ChestLid.OnVisual(__instance, flag);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim/箱の段] 蓋で落ちた " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Container), "AddDefaultItems")]
    internal static class ChestTier_Fill_Patch
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Container __instance)
        {
            if (!ChestTierConfig.Enabled.Value) return;
            int g = ChestTier.GradeOf(__instance, out bool rare);
            if (g > 0) ChestTier.Fill(__instance, g, rare);
        }
    }

    [HarmonyPatch(typeof(Container), "Awake")]
    internal static class ChestTier_Awake_Patch
    {
        private static void Postfix(Container __instance)
        {
            if (!ChestTierConfig.Enabled.Value) return;
            int g = ChestTier.GradeOf(__instance, out _);
            if (g > 0) ChestTier.Decorate(__instance, g);
            if (g > 0) ChestTier.WidenForGrade(__instance, g);
        }
    }
}
