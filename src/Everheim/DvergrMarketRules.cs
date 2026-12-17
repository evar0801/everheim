using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Everheim
{
    /// <summary>
    /// 🔴 ドヴェルグの拠点ごとの特産と相場（2026-12-05・作者「もっと経済させたい」→ 選んだ案「拠点ごとの特産と相場」）。
    /// 判断だけを切り出した関数（Unity に触らない・offline_check の DvergrMarketCheck で表と突き合わせる）。
    ///
    /// | 仕組み | 中身 |
    /// |---|---|
    /// | 欲しがる素材 | 今までどおり拠点の鍵で5種（BuyPrices を鍵の乱数で並べた先頭）。値打ちの基準も今までどおり 0.6〜1.6 倍 |
    /// | 相場 | その基準に、ゲーム内の日ごとの倍率（DailySwing・既定 0.75〜1.35）を掛ける。日と拠点と素材で決まるので全員同じ |
    /// | 特産 | 並べた次の <c>SpecialtyCount</c> 種（＝その拠点は欲しがらない素材）。<c>SpecialtyBundle</c> 個の束を、元の値打ちの <c>SpecialtyDiscount</c> 倍で出す |
    /// | 在庫 | 1人1日（ゲーム内）に、特産の束は <c>SpecialtyDailyStock</c> 回・品は1行 <c>GoodsDailyStock</c> 回まで。日が変わると入荷 |
    ///
    /// ⇒ 交易: 拠点Aで安い特産を受け取り、それを欲しがる拠点Bへ運ぶと、Bでは高い値打ちで品と交換できる。
    /// </summary>
    internal static class DvergrMarketRules
    {
        public struct Mat
        {
            public string Prefab;
            public int Value;   // 1個の値打ち（コイン換算）
            public Mat(string p, int v) { Prefab = p; Value = v; }
        }

        public sealed class Market
        {
            public readonly List<Mat> Wants = new List<Mat>();        // 今日の相場つき
            public readonly List<Mat> BaseWants = new List<Mat>();    // 日の倍率を掛ける前
            public readonly List<Mat> Specialties = new List<Mat>();  // 元の値打ち（BuyPrices のまま）
        }

        public static List<Mat> ParsePrices(string raw)
        {
            var all = new List<Mat>();
            if (string.IsNullOrEmpty(raw)) return all;
            foreach (string e in raw.Split(','))
            {
                string[] a = e.Split(':');
                int v;
                if (a.Length == 2 && int.TryParse(a[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v > 0)
                    all.Add(new Mat(a[0].Trim(), v));
            }
            return all;
        }

        /// <summary>鍵ごとに決まる 32bit の値（FNV-1a）。日の倍率の元。</summary>
        public static uint Fnv(string s)
        {
            uint h = 2166136261u;
            foreach (char c in s ?? "") { h ^= c; h *= 16777619u; }
            return h;
        }

        /// <summary>その日・その拠点・その素材の相場の倍率（min〜max）。</summary>
        public static float DailyFactor(string key, string prefab, int day, float min, float max)
        {
            if (max < min) { float t = min; min = max; max = t; }
            uint h = Fnv((key ?? "") + "|" + prefab + "|" + day.ToString(CultureInfo.InvariantCulture));
            float u = (h % 10007u) / 10006f;
            return min + (max - min) * u;
        }

        public static int Priced(int baseValue, float factor) => Math.Max(1, (int)Math.Round(baseValue * factor, MidpointRounding.AwayFromZero));

        /// <summary>
        /// 拠点の市場。seed は今までの Wants と同じ（鍵の GetStableHashCode）で、欲しがる素材と基準の値打ちは直す前と同じになる。
        /// </summary>
        public static Market Build(string key, int seed, List<Mat> all, int wantsN, int specialtyN, int day, float swingMin, float swingMax)
        {
            var m = new Market();
            var order = new List<Mat>(all);
            var rng = new Random(seed);
            for (int i = order.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                Mat t = order[i]; order[i] = order[j]; order[j] = t;
            }
            int n = Math.Max(1, Math.Min(wantsN, order.Count));
            for (int i = 0; i < n && i < order.Count; i++)
            {
                float mult = 0.6f + (float)rng.NextDouble();   // 0.6〜1.6（直す前と同じ順に引く）
                int baseV = Math.Max(1, (int)Math.Round(order[i].Value * mult));   // Mathf.RoundToInt と同じ（偶数への丸め）
                m.BaseWants.Add(new Mat(order[i].Prefab, baseV));
                m.Wants.Add(new Mat(order[i].Prefab, Priced(baseV, DailyFactor(key, order[i].Prefab, day, swingMin, swingMax))));
            }
            for (int i = n; i < n + Math.Max(0, specialtyN) && i < order.Count; i++)
                m.Specialties.Add(order[i]);
            return m;
        }

        /// <summary>値打ち value の物を、1個 unit の素材で払うときの個数。</summary>
        public static int Amount(int value, int unit) => Math.Max(1, (int)Math.Ceiling(value / (double)Math.Max(1, unit)));

        /// <summary>特産の束の値打ち。</summary>
        public static int SpecialtyValue(int bundle, int unitValue, float discount) =>
            Math.Max(1, (int)Math.Round(Math.Max(1, bundle) * unitValue * discount, MidpointRounding.AwayFromZero));

        /// <summary>今日の残り。limit が 0 以下なら無制限（int.MaxValue）。</summary>
        public static int Remaining(int limit, int bought) => limit <= 0 ? int.MaxValue : Math.Max(0, limit - Math.Max(0, bought));

        /// <summary>昨日より上がったか下がったか（↑・↓・空）。</summary>
        public static string Trend(int today, int yesterday) => today > yesterday ? "↑" : today < yesterday ? "↓" : "";

        // ── 在庫の記録（本人のキャラの m_customData に "日|鍵=回数;…"）──

        public static Dictionary<string, int> ParseStock(string raw, int day)
        {
            var d = new Dictionary<string, int>();
            if (string.IsNullOrEmpty(raw)) return d;
            int bar = raw.IndexOf('|');
            if (bar <= 0) return d;
            int saved;
            if (!int.TryParse(raw.Substring(0, bar), NumberStyles.Integer, CultureInfo.InvariantCulture, out saved) || saved != day) return d;   // 日が変われば入荷
            foreach (string kv in raw.Substring(bar + 1).Split(';'))
            {
                int eq = kv.LastIndexOf('=');
                int n;
                if (eq > 0 && int.TryParse(kv.Substring(eq + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n > 0)
                    d[kv.Substring(0, eq)] = n;
            }
            return d;
        }

        public static string FormatStock(int day, Dictionary<string, int> d)
        {
            var sb = new StringBuilder();
            sb.Append(day.ToString(CultureInfo.InvariantCulture)).Append('|');
            bool first = true;
            foreach (var kv in d)
            {
                if (kv.Value <= 0) continue;
                if (!first) sb.Append(';');
                first = false;
                sb.Append(kv.Key).Append('=').Append(kv.Value.ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        public static string StockKey(string settlement, string prefab) => (settlement ?? "") + "/" + prefab;
    }
}
