using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **敵のドロップに「バニラの表に無いもの」を足す**（[V-063] の仕組み6）。
    ///
    /// きっかけ（作者・2026-09-12）:
    ///   「**シャーマンには50%の確率でトーテムを落とすようにしてほしい。
    ///     たしか前回の mod valheim はそんな感じだった**」
    ///
    /// 書式:
    /// <code>
    ///   敵prefab: アイテムprefab 個数 確率% , アイテムprefab 個数 確率% | 敵prefab: ...
    ///
    ///   例: GoblinShaman: goblin_totem 1 50
    ///       個数は `1` でも `1-3` でもよい。確率は 0〜100。
    /// </code>
    ///
    /// 🔴 **バニラの `m_drops` を書き換えずに、生成された結果へ足す。**
    ///   `CharacterDrop::GenerateDropList` の Postfix で、確率を引いてからリストに加える。
    ///   prefab の実体は `ZNetScene::GetPrefab(String)`（Public）で引く。
    ///   ⇒ **バニラのドロップ表を汚さない**ので、外せば元に戻る。
    ///
    /// 🔴 **`41_Loot` の倍率が先に掛かっている点に注意。**
    ///   この Postfix は倍率の後に走るので、ここで足したものは**星やボス倍率の影響を受けない**。
    ///   「50%で1個」がそのまま「50%で1個」になる。作者の指定はその意味だと解釈した。
    /// </summary>
    internal static class CreatureDropsConfig
    {
        public const string Section = "46_CreatureDrops";

        public static ConfigEntry<string> Additions;

        public static void Bind(ConfigFile config)
        {
            Additions = config.Bind(
                Section, "Additions", "GoblinShaman: GoblinTotem 1 50 | Greydwarf_Elite: GreydwarfEye 1-2 100 | GreydwarfMage_TW: GreydwarfEye 1 100",   // 2026-11-19 作者「ドワーフプルートとmodの火のドワーフシャーマンのドロップアイテムを調整したい。どちらも灰色ドワーフの目を追加したい。」
                "敵のドロップに足すもの。空なら何もしない。\n" +
                "\n" +
                "書式: `敵prefab: アイテムprefab 個数 確率%, ... | 敵prefab: ...`\n" +
                "個数は `1` でも `1-3` でもよい。確率は 0〜100。\n" +
                "\n" +
                "例: `GoblinShaman: goblin_totem 1 50`\n" +
                "🔴 バニラのドロップ表は書き換えない（生成結果に足すだけ）。名前は部分一致ではなく**完全一致**。");

            ServerConfig.Register("creatureDrops", () => Additions.Value);

            Guaranteed = config.Bind(
                Section, "Guaranteed", "Greydwarf_Shaman: AncientSeed 1 | GreydwarfMage_TW: AncientSeed 1",   // 2026-12-05 作者「古代の種子は毒のシャーマンと火のドワーフシャーマンは確定で1つドロップさせたい。星付き倍率も適用で。」
                "必ず落とすもの。元の落とし物にある同じ品は抜いて、この個数に置き換える（二重にしない）。\n" +
                "個数には 41_Loot の星の倍率を掛ける（星0で1・星1で2・星2で3 ＝ 星1つごと +100% のとき）。\n" +
                "書式: `敵prefab: アイテムprefab 個数, ... | 敵prefab: ...`。空なら何もしない。");
            ServerConfig.Register("creatureGuaranteed", () => Guaranteed.Value);
        }

        public static ConfigEntry<string> Guaranteed;
    }

    /// <summary>
    /// 必ず落とす品（2026-12-05 作者「古代の種子は毒のシャーマンと火のドワーフシャーマンは確定で1つドロップさせたい。星付き倍率も適用で。」）。
    /// 判断は Unity に触らない関数（Parse・Amount・Replace）にして、ゲームの外で試す。
    /// </summary>
    internal static class GuaranteedDrops
    {
        internal struct Entry { public string Item; public int Amount; }

        private static string _raw;
        private static Dictionary<string, List<Entry>> _map = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);

        internal static Dictionary<string, List<Entry>> Parse(string raw)
        {
            var map = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(raw)) return map;
            foreach (string blockRaw in raw.Split('|'))
            {
                string block = blockRaw.Trim();
                int colon = block.IndexOf(':');
                if (colon <= 0) continue;
                string creature = block.Substring(0, colon).Trim();
                foreach (string itemRaw in block.Substring(colon + 1).Split(','))
                {
                    string[] p = itemRaw.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length < 2) continue;
                    int n;
                    if (!int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out n) || n <= 0) continue;
                    List<Entry> list;
                    if (!map.TryGetValue(creature, out list)) map[creature] = list = new List<Entry>();
                    list.Add(new Entry { Item = p[0], Amount = n });
                }
            }
            return map;
        }

        internal static List<Entry> For(string creatureName)
        {
            string raw = ServerConfig.GetString("creatureGuaranteed",
                CreatureDropsConfig.Guaranteed != null ? CreatureDropsConfig.Guaranteed.Value : "");
            if (raw != _raw) { _map = Parse(raw); _raw = raw; }
            List<Entry> list;
            return _map.TryGetValue(CreatureDrops.Clean(creatureName), out list) ? list : null;
        }

        /// <summary>星の倍率を掛けた個数。factor は LootControl.Factor（星0で1）。roll は 0 以上 1 未満（端数を確率で切り上げる）。</summary>
        internal static int Amount(int baseAmount, float factor, float roll)
        {
            if (baseAmount <= 0) return 0;
            if (factor <= 0f) factor = 1f;
            roll = Mathf.Clamp(roll, 0f, 0.9999f);
            return Mathf.Max(1, (int)(baseAmount * factor + roll));
        }

        /// <summary>一覧から同じ名前の品を全部抜き、amount 個を1つ足す。抜いた数を返す。</summary>
        internal static int Replace<T>(List<KeyValuePair<T, int>> list, Func<T, string> nameOf, string item, T prefab, int amount)
        {
            int removed = list.RemoveAll(kv => kv.Key != null && string.Equals(CreatureDrops.Clean(nameOf(kv.Key)), item, StringComparison.OrdinalIgnoreCase));
            if (amount > 0) list.Add(new KeyValuePair<T, int>(prefab, amount));
            return removed;
        }
    }

    /// <summary>
    /// 必ず落とす品を一覧へ入れる。
    /// 星の数は、LootControl の前置き（星を1に見せる・優先度 400）より先に控える（Priority.First）。
    /// 足すのは LootControl の後置き（線形の倍率）より後（Priority.Last）なので、倍率はここで1回だけ掛かる。
    /// </summary>
    [HarmonyPatch(typeof(CharacterDrop), nameof(CharacterDrop.GenerateDropList))]
    public static class CharacterDrop_GenerateDropList_Guaranteed
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Character ___m_character, out int __state)
        {
            __state = ___m_character != null ? ___m_character.GetLevel() : 0;
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Character ___m_character, ref List<KeyValuePair<GameObject, int>> __result, int __state)
        {
            if (___m_character == null || __result == null || __state <= 0 || CreatureDrops.IsKeenSummon(___m_character)) return;
            try
            {
                List<GuaranteedDrops.Entry> list = GuaranteedDrops.For(___m_character.gameObject.name);
                if (list == null || list.Count == 0 || ZNetScene.instance == null) return;
                float factor = LootControl.Enabled ? LootControl.Factor(___m_character.IsBoss(), __state) : 1f;
                foreach (GuaranteedDrops.Entry e in list)
                {
                    GameObject prefab = ZNetScene.instance.GetPrefab(e.Item);
                    if (prefab == null) { FirstN.Log("gd_miss_" + e.Item, 1, $"[Everheim] 46_CreatureDrops Guaranteed: prefab '{e.Item}' が見つからない"); continue; }
                    int amount = GuaranteedDrops.Amount(e.Amount, factor, UnityEngine.Random.value * 0.9999f);
                    int removed = GuaranteedDrops.Replace(__result, g => g.name, e.Item, prefab, amount);
                    FirstN.Log("gd_" + e.Item, 5, $"[Everheim] GUARANTEED_DROP {CreatureDrops.Clean(___m_character.name)} 星{__state - 1} {e.Item} x{amount}（元の {removed} 件を置き換え）");
                }
            }
            catch (Exception ex) { FirstN.Log("gd_err", 3, "[Everheim] 46_CreatureDrops Guaranteed の適用に失敗した: " + ex.Message); }
        }
    }

    internal static class CreatureDrops
    {
        internal class Addition
        {
            public string Creature;
            public string Item;
            public int Min;
            public int Max;
            public float Percent;

            public override string ToString()
            {
                string amount = Min == Max ? Min.ToString() : Min + "-" + Max;
                return $"{Creature}: {Item} {amount} {ServerConfig.Num(Percent)}%";
            }
        }

        private static string _raw;
        private static Dictionary<string, List<Addition>> _byCreature = new Dictionary<string, List<Addition>>();

        private static Dictionary<string, List<Addition>> Table()
        {
            string raw = ServerConfig.GetString("creatureDrops",
                CreatureDropsConfig.Additions != null ? CreatureDropsConfig.Additions.Value : "");

            if (raw == _raw)
                return _byCreature;

            var map = new Dictionary<string, List<Addition>>(StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrEmpty(raw))
            {
                string[] blocks = raw.Split('|');
                for (int b = 0; b < blocks.Length; b++)
                {
                    string block = blocks[b].Trim();
                    if (block.Length == 0)
                        continue;

                    int colon = block.IndexOf(':');
                    if (colon <= 0)
                    {
                        Plugin.Log.LogWarning($"[Everheim] 46_CreatureDrops: '{block}' に ':' が無いので飛ばす。");
                        continue;
                    }

                    string creature = block.Substring(0, colon).Trim();
                    string[] items = block.Substring(colon + 1).Split(',');

                    for (int i = 0; i < items.Length; i++)
                    {
                        string[] parts = items[i].Trim().Split(new[] { ' ', '\t' },
                            StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length < 3)
                        {
                            if (items[i].Trim().Length > 0)
                                Plugin.Log.LogWarning(
                                    $"[Everheim] 46_CreatureDrops: '{items[i].Trim()}' は「アイテム 個数 確率」の3つが要る。");
                            continue;
                        }

                        var add = new Addition { Creature = creature, Item = parts[0], Min = 1, Max = 1 };

                        // 個数: "1" か "1-3"
                        if (parts[1].Contains("-"))
                        {
                            string[] mm = parts[1].Split('-');
                            int lo, hi;
                            if (mm.Length == 2 &&
                                int.TryParse(mm[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out lo) &&
                                int.TryParse(mm[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out hi))
                            {
                                add.Min = lo;
                                add.Max = Mathf.Max(lo, hi);
                            }
                        }
                        else
                        {
                            int one;
                            if (int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out one))
                            {
                                add.Min = one;
                                add.Max = one;
                            }
                        }

                        float pct;
                        if (!float.TryParse(parts[2].TrimEnd('%'), NumberStyles.Float,
                                CultureInfo.InvariantCulture, out pct))
                        {
                            Plugin.Log.LogWarning($"[Everheim] 46_CreatureDrops: '{parts[2]}' が確率として読めない。");
                            continue;
                        }
                        add.Percent = Mathf.Clamp(pct, 0f, 100f);

                        List<Addition> list;
                        if (!map.TryGetValue(creature, out list))
                        {
                            list = new List<Addition>();
                            map[creature] = list;
                        }
                        list.Add(add);
                    }
                }

                int total = 0;
                foreach (var kv in map)
                    total += kv.Value.Count;
                Plugin.Log.LogInfo($"[Everheim] 敵のドロップ追加を {total} 件読んだ。");
                foreach (var kv in map)
                    for (int i = 0; i < kv.Value.Count; i++)
                        Plugin.Log.LogInfo($"[Everheim]   {kv.Value[i]}");
            }

            _raw = raw;
            _byCreature = map;
            return _byCreature;
        }

        public static List<Addition> For(string creatureName)
        {
            if (string.IsNullOrEmpty(creatureName))
                return null;

            Dictionary<string, List<Addition>> map = Table();
            if (map.Count == 0)
                return null;

            List<Addition> list;
            return map.TryGetValue(Clean(creatureName), out list) ? list : null;
        }

        public static string Clean(string n)
        {
            if (string.IsNullOrEmpty(n))
                return string.Empty;
            int idx = n.IndexOf("(Clone)", StringComparison.Ordinal);
            return idx >= 0 ? n.Substring(0, idx) : n;
        }

        /// <summary>
        /// KeenCombat の弓の Primal Rally で呼んだ生き物か（ZDO の "KeenCombat_PrimalRally"）。
        /// KeenCombat は呼んだ生き物のドロップを空にする（CharacterDrop_PrimalRally_NoDrop・同じ優先度 400 の後置き）。
        /// KeenCombat は Everheim より先に読まれるので先に走り、Everheim の「足す」後置きが後から足し戻してしまう
        /// （呼んだドレイクから竜の涙が 10% で出ていた・2026-11-23 ぶつかり地図で見つけた）。足す側はこれで外す。
        /// </summary>
        /// <summary>🔴 検証専用（起動の台本 keen_summon_tear が直す前の状態を作るときだけ true にする）。既定は false。</summary>
        internal static bool ProbeIgnoreKeen;

        public static bool IsKeenSummon(Component c)
        {
            if (c == null || ProbeIgnoreKeen) return false;
            ZNetView nv = c.GetComponent<ZNetView>();
            ZDO zdo = nv != null ? nv.GetZDO() : null;
            return zdo != null && zdo.GetBool("KeenCombat_PrimalRally");
        }
    }

    /// <summary>
    /// バニラが作ったドロップ一覧に、設定した分を足す。
    /// 🔴 `41_Loot` の倍率の**後**に走るので、ここで足したものは星やボス倍率の影響を受けない。
    /// </summary>
    [HarmonyPatch(typeof(CharacterDrop), nameof(CharacterDrop.GenerateDropList))]
    public static class CharacterDrop_GenerateDropList_Additions
    {
        private static void Postfix(Character ___m_character, ref List<KeyValuePair<GameObject, int>> __result)
        {
            if (___m_character == null || __result == null || CreatureDrops.IsKeenSummon(___m_character))
                return;

            try
            {
                List<CreatureDrops.Addition> adds = CreatureDrops.For(___m_character.gameObject.name);
                if (adds == null || adds.Count == 0)
                    return;

                ZNetScene scene = ZNetScene.instance;
                if (scene == null)
                    return;

                for (int i = 0; i < adds.Count; i++)
                {
                    CreatureDrops.Addition a = adds[i];

                    if (UnityEngine.Random.Range(0f, 100f) > a.Percent)
                        continue;

                    GameObject prefab = scene.GetPrefab(a.Item);
                    if (prefab == null)
                    {
                        Plugin.Log.LogWarning(
                            $"[Everheim] 46_CreatureDrops: prefab '{a.Item}' が見つからない（名前を確認する）。");
                        continue;
                    }

                    int amount = a.Min == a.Max ? a.Min : UnityEngine.Random.Range(a.Min, a.Max + 1);
                    if (amount <= 0)
                        continue;

                    __result.Add(new KeyValuePair<GameObject, int>(prefab, amount));
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim] 46_CreatureDrops の適用に失敗した: {e.Message}");
            }
        }
    }
}
