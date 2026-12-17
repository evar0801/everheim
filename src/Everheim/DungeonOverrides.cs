using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **ダンジョンごとの設定**（[V-063] の土台）。
    ///
    /// なぜ要るか:
    ///   作者の要望は**全部「このダンジョンではこうしたい」**という形をしている。
    ///   「山の洞窟だけ規模3倍」「灰の地の城砦だけ2星以上」「沈んだ墓は部屋を膨大に」。
    ///   ところが今までの Everheim は `MaxRoomsMultiplier` も `MinStars` も**全ダンジョン共通**だった。
    ///   ⇒ 個別対応を config に足し続けると場当たりで膨らむので、
    ///      **`prefab 名 → 設定の束` を1つの表で持つ**形にした。
    ///
    /// 書式（1行でも複数行でもよい。`|` で区切る）:
    /// <code>
    ///   DG_SunkenCrypt: rooms=3.0 zone=1.5 | DG_Cave: rooms=3.0 | CharredFortress: minStars=2
    /// </code>
    ///
    /// | キー | 意味 | 既定の出どころ |
    /// |---|---|---|
    /// | `rooms` | 部屋数の上限の倍率 | `43_DungeonScale.MaxRoomsMultiplier` |
    /// | `minRatio` | 部屋数の下限を上限の何割にするか | `43_DungeonScale.MinRoomsRatio` |
    /// | `zone` | 部屋を置ける箱の倍率 | `43_DungeonScale.ZoneSizeMultiplier` |
    /// | `oreWeight` | 資源が濃い部屋の抽選重み倍率 | `43_DungeonScale.ResourceRoomWeightMultiplier` |
    /// | `minStars` | 中の敵の最低の星数 | `44_DungeonEnemies.MinStars` |
    ///
    /// 🔴 **名前の照合は「`(Clone)` を落として、大文字小文字を無視した部分一致」**。
    ///   `DG_SunkenCrypt(Clone)` は `SunkenCrypt` でも拾える。
    ///   ロケーション側（`Location`）は prefab 名が違うので、**ダンジョン生成器の名前で書く**。
    ///
    /// 🔴 **書いていないダンジョンは既定値のまま**（表は「上書きしたいものだけ」書く）。
    /// </summary>
    internal static class DungeonOverridesConfig
    {
        public const string Section = "45_PerDungeon";

        public static ConfigEntry<string> Overrides;

        /// <summary>
        /// 既定は空（＝全部が一律の設定で動く）。
        /// 実際の値は実測して決める（[V-063] の宿題）。ここに例だけ書いておく。
        /// </summary>
        public const string DefaultOverrides = "";

        public static void Bind(ConfigFile config)
        {
            Overrides = config.Bind(
                Section, "Overrides", DefaultOverrides,
                "ダンジョンごとの上書き。`prefab名: key=value key=value` を `|` で区切って並べる。\n" +
                "空なら全部が一律の設定（43_DungeonScale / 44_DungeonEnemies）で動く。\n" +
                "\n" +
                "使えるキー: rooms（部屋数上限の倍率）/ minRatio（下限を上限の何割に）/ " +
                "zone（部屋を置ける箱の倍率）/ oreWeight（資源が濃い部屋の重み）/ minStars（敵の最低星数）\n" +
                "\n" +
                "例: `DG_SunkenCrypt: rooms=3 zone=1.5 | DG_Cave: rooms=3 | Fortress: minStars=2`\n" +
                "🔴 名前は `(Clone)` を除いた部分一致（大文字小文字は無視）。");

            ServerConfig.Register("dgOverrides", () => Overrides.Value);
        }
    }

    internal static class DungeonOverrides
    {
        internal class Entry
        {
            public string Match;
            public float? Rooms;
            public float? MinRatio;
            public float? Zone;
            public float? OreWeight;
            public int? MinStars;

            public override string ToString()
            {
                var parts = new List<string>();
                if (Rooms.HasValue) parts.Add("rooms=" + ServerConfig.Num(Rooms.Value));
                if (MinRatio.HasValue) parts.Add("minRatio=" + ServerConfig.Num(MinRatio.Value));
                if (Zone.HasValue) parts.Add("zone=" + ServerConfig.Num(Zone.Value));
                if (OreWeight.HasValue) parts.Add("oreWeight=" + ServerConfig.Num(OreWeight.Value));
                if (MinStars.HasValue) parts.Add("minStars=" + MinStars.Value);
                return Match + ": " + string.Join(" ", parts.ToArray());
            }
        }

        private static string _raw;
        private static List<Entry> _entries = new List<Entry>();

        /// <summary>設定文字列を表に直す。文字列が変わったときだけ作り直す。</summary>
        private static List<Entry> Entries()
        {
            string raw = ServerConfig.GetString("dgOverrides",
                DungeonOverridesConfig.Overrides != null ? DungeonOverridesConfig.Overrides.Value : "");

            if (raw == _raw)
                return _entries;

            var list = new List<Entry>();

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
                        Plugin.Log.LogWarning($"[Everheim] 45_PerDungeon: '{block}' に ':' が無いので飛ばす。");
                        continue;
                    }

                    var entry = new Entry { Match = block.Substring(0, colon).Trim() };
                    string[] pairs = block.Substring(colon + 1).Split(new[] { ' ', '\t' },
                        StringSplitOptions.RemoveEmptyEntries);

                    for (int p = 0; p < pairs.Length; p++)
                    {
                        int eq = pairs[p].IndexOf('=');
                        if (eq <= 0)
                            continue;

                        string key = pairs[p].Substring(0, eq).Trim().ToLowerInvariant();
                        string val = pairs[p].Substring(eq + 1).Trim();

                        float f;
                        bool okF = float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out f);
                        int i;
                        bool okI = int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out i);

                        switch (key)
                        {
                            case "rooms": if (okF) entry.Rooms = f; break;
                            case "minratio": if (okF) entry.MinRatio = f; break;
                            case "zone": if (okF) entry.Zone = f; break;
                            case "oreweight": if (okF) entry.OreWeight = f; break;
                            case "minstars": if (okI) entry.MinStars = i; break;
                            default:
                                Plugin.Log.LogWarning($"[Everheim] 45_PerDungeon: 知らないキー '{key}' を飛ばす。");
                                break;
                        }
                    }

                    if (entry.Match.Length > 0)
                        list.Add(entry);
                }

                Plugin.Log.LogInfo($"[Everheim] ダンジョン別の上書きを {list.Count} 件読んだ。");
                for (int i = 0; i < list.Count; i++)
                    Plugin.Log.LogInfo($"[Everheim]   {list[i]}");
            }

            _raw = raw;
            _entries = list;
            return _entries;
        }

        /// <summary>その名前に当たる上書きを返す。無ければ null（＝既定値を使う）。</summary>
        public static Entry For(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;

            string clean = Clean(name);
            List<Entry> list = Entries();

            // 長い一致を優先する（`DG_Hildir_Cave` を `DG_Cave` より先に当てたい場合に効く）。
            Entry best = null;
            int bestLen = -1;
            for (int i = 0; i < list.Count; i++)
            {
                if (clean.IndexOf(list[i].Match, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (list[i].Match.Length > bestLen)
                {
                    best = list[i];
                    bestLen = list[i].Match.Length;
                }
            }
            return best;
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
