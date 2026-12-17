using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **「どこで何がいくつ出るか」をピンポイントで書き換える**（[V-063] の仕組み2）。
    ///
    /// 作者の要望はどれも「**この場所の、このアイテムだけ**」という形をしている。
    ///
    /// | 要望 | 書き方 |
    /// |---|---|
    /// | 沈んだ墓の鉄の塊は**今の2倍**落とすべき | `mudpile: IronScrap x2` |
    /// | 灰の地の宝石は**最低を今の上限に、幅は今の幅のまま**（`x5-8` → `x8-11`） | `AshlandChest: AmberPearl 8-11` |
    /// | 霧の地の頭蓋骨の軟組織を**4倍**（約60 → 240） | `Mistlands_Giant: Softtissue x4` |
    ///
    /// 🔴 **場所を絞れることが肝心。**
    ///   「鉄を2倍」を無条件でやると、**宝箱の `IronScrap x10-20` まで2倍**になって出過ぎる。
    ///   作者が言ったのは「**塊**は2倍」なので、塊の prefab に限定する。
    ///
    /// 書式:
    /// <code>
    ///   対象prefab: アイテム 指定, アイテム 指定 | 対象prefab: ...
    ///
    ///   指定は3通り:
    ///     x2      … 今の min-max を2倍する（倍率）
    ///     6-11    … min と max を絶対値で置く
    ///     8       … min も max も 8 にする
    ///
    ///   対象prefab を空（`*`）にすると、どこでも効く。
    /// </code>
    ///
    /// 例:
    /// <code>
    ///   mudpile: IronScrap x2 | AshlandChest: Ruby 6-7, AmberPearl 8-11 | Mistlands_Giant: Softtissue x4
    /// </code>
    ///
    /// 🔴 **名前は `(Clone)` を落とした部分一致（大文字小文字は無視）。**
    ///   `mudpile_frac(Clone)` は `mudpile` で拾える。
    /// </summary>
    internal static class ItemAmountsConfig
    {
        public const string Section = "47_ItemAmounts";

        public static ConfigEntry<string> Rules;

        public static void Bind(ConfigFile config)
        {
            Rules = config.Bind(
                Section, "Rules", "",
                "「どこで何がいくつ出るか」の上書き。空なら何もしない。\n" +
                "\n" +
                "書式: `対象prefab: アイテム 指定, アイテム 指定 | 対象prefab: ...`\n" +
                "指定は `x2`（倍率）／`6-11`（min-max を絶対値で）／`8`（min も max も 8）の3通り。\n" +
                "対象prefab に `*` を書くとどこでも効く。\n" +
                "\n" +
                "例: `mudpile: IronScrap x2 | AshlandChest: AmberPearl 8-11 | Mistlands_Giant: Softtissue x4`\n" +
                "🔴 名前は `(Clone)` を除いた部分一致。**場所を絞らないと、宝箱の鉄まで倍になって出過ぎる。**");

            ServerConfig.Register("itemAmounts", () => Rules.Value);
        }
    }

    internal static class ItemAmounts
    {
        internal class Rule
        {
            public string Scope;       // 対象 prefab（"*" ならどこでも）
            public string Item;        // アイテム prefab 名
            public float Multiplier;   // 0 なら倍率指定ではない
            public int Min;            // -1 なら絶対値指定ではない
            public int Max;

            public override string ToString()
            {
                string spec = Multiplier > 0f
                    ? "x" + ServerConfig.Num(Multiplier)
                    : Min + "-" + Max;
                return Scope + ": " + Item + " " + spec;
            }
        }

        private static string _raw;
        private static List<Rule> _rules = new List<Rule>();

        private static List<Rule> Rules()
        {
            string raw = ServerConfig.GetString("itemAmounts",
                ItemAmountsConfig.Rules != null ? ItemAmountsConfig.Rules.Value : "");

            if (raw == _raw)
                return _rules;

            var list = new List<Rule>();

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
                        Plugin.Log.LogWarning($"[Everheim] 47_ItemAmounts: '{block}' に ':' が無いので飛ばす。");
                        continue;
                    }

                    string scope = block.Substring(0, colon).Trim();
                    string[] items = block.Substring(colon + 1).Split(',');

                    for (int i = 0; i < items.Length; i++)
                    {
                        string entry = items[i].Trim();
                        if (entry.Length == 0)
                            continue;

                        // "IronScrap x2" / "AmberPearl 8-11" / "Softtissue 8"
                        int sp = entry.LastIndexOf(' ');
                        if (sp <= 0)
                        {
                            Plugin.Log.LogWarning($"[Everheim] 47_ItemAmounts: '{entry}' の書式が読めない。");
                            continue;
                        }

                        string item = entry.Substring(0, sp).Trim();
                        string spec = entry.Substring(sp + 1).Trim();

                        var rule = new Rule { Scope = scope, Item = item, Multiplier = 0f, Min = -1, Max = -1 };

                        if (spec.StartsWith("x", StringComparison.OrdinalIgnoreCase))
                        {
                            float m;
                            if (float.TryParse(spec.Substring(1), NumberStyles.Float,
                                    CultureInfo.InvariantCulture, out m) && m > 0f)
                                rule.Multiplier = m;
                        }
                        else if (spec.Contains("-"))
                        {
                            string[] mm = spec.Split('-');
                            int lo, hi;
                            if (mm.Length == 2 &&
                                int.TryParse(mm[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out lo) &&
                                int.TryParse(mm[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out hi))
                            {
                                rule.Min = lo;
                                rule.Max = hi;
                            }
                        }
                        else
                        {
                            int one;
                            if (int.TryParse(spec, NumberStyles.Integer, CultureInfo.InvariantCulture, out one))
                            {
                                rule.Min = one;
                                rule.Max = one;
                            }
                        }

                        if (rule.Multiplier <= 0f && rule.Min < 0)
                        {
                            Plugin.Log.LogWarning($"[Everheim] 47_ItemAmounts: '{entry}' の数値が読めない。");
                            continue;
                        }

                        list.Add(rule);
                    }
                }

                Plugin.Log.LogInfo($"[Everheim] アイテム量の上書きを {list.Count} 件読んだ。");
                for (int i = 0; i < list.Count; i++)
                    Plugin.Log.LogInfo($"[Everheim]   {list[i]}");
            }

            _raw = raw;
            _rules = list;
            return _rules;
        }

        /// <summary>
        /// その場所（`scopeName`）のそのアイテムに当たる規則を返す。無ければ null。
        /// 🔴 一致が複数あれば**後に書いたものが勝つ**（config の下ほど優先）。
        /// </summary>
        public static Rule Find(string scopeName, string itemName)
        {
            if (string.IsNullOrEmpty(itemName))
                return null;

            List<Rule> rules = Rules();
            if (rules.Count == 0)
                return null;

            string scope = Clean(scopeName);
            string item = Clean(itemName);

            Rule best = null;
            for (int i = 0; i < rules.Count; i++)
            {
                Rule r = rules[i];

                if (!string.Equals(r.Item, item, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (r.Scope != "*" && r.Scope.Length > 0)
                {
                    if (string.IsNullOrEmpty(scope))
                        continue;
                    if (scope.IndexOf(r.Scope, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                }

                best = r;   // 後勝ち
            }
            return best;
        }

        /// <summary>規則を当てた後の min/max を返す。規則が無ければ元の値のまま。</summary>
        public static void Apply(Rule rule, ref int min, ref int max)
        {
            if (rule == null)
                return;

            if (rule.Multiplier > 0f)
            {
                min = Mathf.Max(1, Mathf.RoundToInt(min * rule.Multiplier));
                max = Mathf.Max(min, Mathf.RoundToInt(max * rule.Multiplier));
            }
            else
            {
                min = Mathf.Max(0, rule.Min);
                max = Mathf.Max(min, rule.Max);
            }
        }

        public static string Clean(string n)
        {
            if (string.IsNullOrEmpty(n))
                return string.Empty;
            int idx = n.IndexOf("(Clone)", StringComparison.Ordinal);
            return idx >= 0 ? n.Substring(0, idx) : n;
        }
    }
}
