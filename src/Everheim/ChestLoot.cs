using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 265_ChestLoot — バニラの宝箱の中身を「だいたい EpicLoot の品とお金」にする（2026-11-18）。
    ///
    /// 作者の言葉:「バニラのチェストの中を変えよう。具体的にハルドールとヒルディルのクエストチェスト以外は重要な中身に設定しているチェストはある？
    ///   無いならそのチェストの中身を大体epiclootの品とお金でいっぱいになる様にしよう。一つのチェストに当たるお金は今の3倍の量を入れよう。
    ///   あとは、エンチャント付きの指輪やエンチャント素材だね。地域によってバランスを調整してほしい。
    ///   草原はアーリーアックスの素材があったから気を付けてね。ていうか、アーリーアックスの素材の出る確率を上げよう。」
    ///
    /// 分け方:
    ///   ・EpicLoot の品（魔法の装備・指輪・エンチャント素材）＝ patches/Everheim/Everheim_LootTables_Chests.json（段ごとの表）。
    ///   ・ここ＝バニラの表（Container.m_defaultItems）。対象は TreasureChest_* のうち Skip に当たらないもの。
    ///     ①残す: 大事な品（Keep）と、売れる宝（Valuables）。それ以外（矢・羽・松明・火打石・木の武器・皮・食べ物…）は表から外す。
    ///     ②お金（Coins）は表から外し、箱が初めて中身を入れたとき（AddDefaultItems の後）に必ず入れる。量は元の幅の CoinMult 倍。
    ///       元の表にお金が無い箱（草原の combat）は、同じ段の箱の幅を使う。
    ///     ③アーリーアックスの斧頭（AxeHead*）は、出る割合をバニラと同じにする（2026-11-19 作者「アーリーアックスが強すぎるので、チェストから出る確率をバニラに戻していいよ」）。
    ///       表を絞ると斧頭の割合が上がるので、斧頭は表から外し、元のバニラの表で抽選を回して数えた割合で、箱を満たした後に入れる。
    ///       AxeHeadVanilla = false なら前の形（表に残して重みを AxeHeadWeightMult 倍）。
    ///     ④出る種類の数（m_dropMin/Max）は、残った種類の数を超えないように詰める。
    ///   ・中身が決まるのは箱を最初に読み込んだとき（バニラ）。もう読み込まれた箱は前の中身のまま。
    /// </summary>
    internal static class ChestLootConfig
    {
        public const string Section = "265_ChestLoot";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> CoinMult, AxeHeadWeightMult;
        public static ConfigEntry<bool> AxeHeadVanilla;
        public static ConfigEntry<string> Skip, Keep, Valuables;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "バニラの宝箱の中身を、大事な品・宝・お金だけに絞る（EpicLoot の品はパッチ側で足す）。");
            CoinMult = c.Bind(Section, "CoinMult", 3f, new ConfigDescription("宝箱のお金の量の倍率（元の幅に掛ける・必ず入る）。2026-11-18 作者「今の3倍」。", new AcceptableValueRange<float>(0f, 20f)));
            AxeHeadVanilla = c.Bind(Section, "AxeHeadVanilla", true,
                "true で、アーリーアックスの斧頭（AxeHead*）が宝箱から出る割合をバニラと同じにする（元の表で抽選を回して数えた割合）。2026-11-19 作者「チェストから出る確率をバニラに戻していいよ」。false なら表に残して重みを AxeHeadWeightMult 倍。");
            AxeHeadWeightMult = c.Bind(Section, "AxeHeadWeightMult", 1f, new ConfigDescription("AxeHeadVanilla = false のときの、斧頭の重みの倍率。", new AcceptableValueRange<float>(1f, 20f)));
            Skip = c.Bind(Section, "Skip", "hildir,TreasureMap",
                "名前にこれを含む箱は触らない（カンマ区切り）。ヒルディルの墓所の箱とハルドールの宝の地図の箱（2026-11-18 作者「クエストチェスト以外」）。");
            Keep = c.Bind(Section, "Keep",
                "AxeHead*,Upgrader*,Mold*,*Seeds,WitheredBone,MoltenCore,CelestialFeather,Hook,Tankard_dvergr,IronScrap,BlackMetalScrap,FlametalOreNew",
                "表に残す大事な品（prefab 名・* は前後の一致）。斧頭・1.0 の強化の品・型・種（玉ねぎの種は山の宝箱だけ）・ボーンマスを呼ぶ骨・段の金属。");
            Valuables = c.Bind(Section, "Valuables", "Amber,AmberPearl,Ruby,SilverNecklace,GemstoneBlue,GemstoneGreen,GemstoneRed",
                "表に残す売れる宝（prefab 名）。");
        }
    }

    internal static class ChestLoot
    {
        private const string Tag = "[Everheim/宝箱]";
        private const string Coins = "Coins";

        // 段ごとの、お金が無かった箱のための幅（元のバニラの同じ段の箱から）
        private static readonly Dictionary<string, Vector2Int> FallbackCoins = new Dictionary<string, Vector2Int>
        {
            { "TreasureChest_meadows_combat", new Vector2Int(5, 15) },
        };

        private static readonly Dictionary<string, Vector2Int> _coins = new Dictionary<string, Vector2Int>();
        /// <summary>斧頭を表から外した箱の、元のバニラの表と外した斧頭。</summary>
        private static readonly Dictionary<string, DropTable> _orig = new Dictionary<string, DropTable>();
        private static readonly Dictionary<string, List<DropTable.DropData>> _axes = new Dictionary<string, List<DropTable.DropData>>();
        /// <summary>バニラの表で斧頭が1つ以上入る割合（箱の名前と資源の倍率ごと）。</summary>
        private static readonly Dictionary<string, float> _axeChance = new Dictionary<string, float>();
        private const int Trials = 4000;
        private static bool _done;

        private static bool Match(string name, string list)
        {
            foreach (string raw in (list ?? "").Split(','))
            {
                string p = raw.Trim();
                if (p.Length == 0) continue;
                bool head = p.StartsWith("*"), tail = p.EndsWith("*");
                string core = p.Trim('*');
                if (head && tail ? name.IndexOf(core, StringComparison.OrdinalIgnoreCase) >= 0
                    : tail ? name.StartsWith(core, StringComparison.OrdinalIgnoreCase)
                    : head ? name.EndsWith(core, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(name, core, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static bool Skipped(string chest)
        {
            foreach (string raw in (ChestLootConfig.Skip.Value ?? "").Split(','))
            {
                string s = raw.Trim();
                if (s.Length > 0 && chest.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        internal static bool Target(string chest) =>
            chest.StartsWith("TreasureChest_", StringComparison.Ordinal) && !Skipped(chest);

        internal static void Rewrite(ZNetScene scene)
        {
            if (_done || scene == null || !ChestLootConfig.Enabled.Value) return;
            _done = true;
            int n = 0;
            foreach (GameObject go in scene.m_prefabs)
            {
                if (go == null || !Target(go.name)) continue;
                Container c = go.GetComponent<Container>();
                if (c == null || c.m_defaultItems == null || c.m_defaultItems.m_drops == null) continue;
                DropTable t = c.m_defaultItems;
                var kept = new List<DropTable.DropData>();
                var cut = new List<string>();
                var axes = new List<DropTable.DropData>();
                bool axeVanilla = ChestLootConfig.AxeHeadVanilla.Value;
                Vector2Int coin = Vector2Int.zero;
                foreach (DropTable.DropData d in t.m_drops)
                {
                    string item = d.m_item != null ? d.m_item.name : "";
                    if (item == Coins)
                    {
                        coin = new Vector2Int(Math.Max(coin.x, d.m_stackMin), Math.Max(coin.y, d.m_stackMax));
                        continue;
                    }
                    if (Match(item, ChestLootConfig.Keep.Value) || Match(item, ChestLootConfig.Valuables.Value))
                    {
                        DropTable.DropData k = d;
                        bool axe = item.StartsWith("AxeHead", StringComparison.OrdinalIgnoreCase);
                        if (axe && axeVanilla) { axes.Add(d); continue; }
                        if (axe) k.m_weight *= ChestLootConfig.AxeHeadWeightMult.Value;
                        kept.Add(k);
                    }
                    else cut.Add(item);
                }
                if (coin == Vector2Int.zero) FallbackCoins.TryGetValue(go.name, out coin);
                _coins[go.name] = coin;
                if (axes.Count > 0) { _orig[go.name] = t.Clone(); _axes[go.name] = axes; }
                t.m_drops = kept;
                t.m_dropMin = Mathf.Min(t.m_dropMin, kept.Count);
                t.m_dropMax = Mathf.Min(t.m_dropMax, kept.Count);
                if (kept.Count == 0) t.m_dropChance = 0f;
                n++;
                Plugin.Log.LogInfo($"{Tag} {go.name}: 残す {kept.Count} 種・外す [{string.Join(",", cut)}]・お金 {coin.x}-{coin.y} × {ChestLootConfig.CoinMult.Value}" +
                    (axes.Count > 0 ? $"・斧頭はバニラの割合で別に入れる [{string.Join(",", axes.Select(a => a.m_item.name))}]" : ""));
            }
            Plugin.Log.LogInfo($"{Tag} 宝箱 {n} 種の中身を絞った");
        }

        /// <summary>元のバニラの表で抽選を回し、斧頭が1つ以上入った割合を数える（資源の倍率で変わるので倍率ごとに覚える）。</summary>
        internal static float AxeChance(string chest)
        {
            if (!_orig.TryGetValue(chest, out DropTable orig)) return 0f;
            string key = chest + "@" + Game.m_resourceRate.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            if (_axeChance.TryGetValue(key, out float p)) return p;
            int hit = 0;
            for (int i = 0; i < Trials; i++)
                foreach (GameObject g in orig.GetDropList())
                    if (g != null && g.name.StartsWith("AxeHead", StringComparison.OrdinalIgnoreCase)) { hit++; break; }
            p = (float)hit / Trials;
            _axeChance[key] = p;
            Plugin.Log.LogInfo($"{Tag} {chest}: バニラで斧頭が入る割合 {p * 100f:0.#}%（{Trials} 回の抽選・資源 ×{Game.m_resourceRate:0.##}）");
            return p;
        }

        /// <summary>斧頭をバニラの割合で入れる（表から外した箱だけ）。</summary>
        private static void AddAxe(Container c, string name)
        {
            if (!_axes.TryGetValue(name, out List<DropTable.DropData> axes) || axes.Count == 0) return;
            if (UnityEngine.Random.value >= AxeChance(name)) return;
            float sum = axes.Sum(a => Math.Max(0f, a.m_weight)), r = UnityEngine.Random.Range(0f, sum);
            DropTable.DropData pick = axes[axes.Count - 1];
            foreach (DropTable.DropData a in axes) { r -= Math.Max(0f, a.m_weight); if (r <= 0f) { pick = a; break; } }
            int n = Math.Max(1, UnityEngine.Random.Range(pick.m_stackMin, pick.m_stackMax + 1));
            if (!c.GetInventory().AddItem(pick.m_item, n)) FirstN.Log("chest_axe_full", 5, $"{Tag} {name} が一杯で斧頭を入れられなかった");
        }

        internal static void AddCoins(Container c)
        {
            if (!ChestLootConfig.Enabled.Value || c == null) return;
            string name = Utils.GetPrefabName(c.gameObject);
            AddAxe(c, name);
            if (!_coins.TryGetValue(name, out Vector2Int r) || r.y <= 0) return;
            float mult = ServerConfig.GetFloat("clCoin", ChestLootConfig.CoinMult.Value);
            int amount = Mathf.RoundToInt(UnityEngine.Random.Range(r.x, r.y + 1) * mult);
            if (amount <= 0) return;
            GameObject coin = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(Coins) : null;
            ItemDrop drop = coin != null ? coin.GetComponent<ItemDrop>() : null;
            if (drop == null) return;
            Inventory inv = c.GetInventory();
            int max = drop.m_itemData.m_shared.m_maxStackSize > 0 ? drop.m_itemData.m_shared.m_maxStackSize : amount;
            while (amount > 0)
            {
                int stack = Math.Min(amount, max);
                if (!inv.AddItem(coin, stack)) { FirstN.Log("chest_full", 5, $"{Tag} {name} が一杯でお金を入れきれなかった（残り {amount}）"); break; }
                amount -= stack;
            }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    internal static class ChestLootScenePatch
    {
        private static void Postfix(ZNetScene __instance)
        {
            try { ChestLoot.Rewrite(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim/宝箱] 中身を絞れなかった: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Container), "AddDefaultItems")]
    internal static class ChestLootCoinsPatch
    {
        [HarmonyPriority(Priority.First)]   // お金を先に入れる（EpicLoot の品が後から入る）
        private static void Postfix(Container __instance)
        {
            try { ChestLoot.AddCoins(__instance); }
            catch (Exception e) { FirstN.Log("chest_coins", 3, "[Everheim/宝箱] お金を入れられなかった: " + e.Message); }
        }
    }
}
