using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Everheim
{
    /// <summary>
    /// 作業台の段の床（2026-12-06）。mod の武器・防具・盾が、同じ段のバニラより低い作業台の段で作れるのを、バニラの段まで引き上げる（下げない）。
    ///   作者（2026-12-06）「私たちが作ったDBを上手く活用してほしい。穴もそれを使用してつぶしていって。」
    ///   装備DB の漏れ F05「作業台の段が低い」と F06「強いのに安い」の作業台の分（灰の地の mod の鎧が黒の炉 Lv1、バニラの炎金は Lv3 など）。
    ///   強さ（防御・ダメージ）は触らない。作るのに要る段だけ。
    /// 値の正本は tools/station_floor.tsv（dll に埋め込み）。表は tools/station_floor.py が装備DB から作る（手で直さない）。
    ///   武器の導線の表（WeaponLines）で段を決めた品は表に載らない＝表の決裁が勝つ。作業台が表と違うレシピ（別の mod が作業台を替えた）は触らない。
    /// GearTweaks.ApplyRecipes の中で WeaponLines の後に当てる（GearTweaks を切れば当たらない）。
    /// </summary>
    internal static class StationFloor
    {
        private const string Log = "[Everheim/作業台の段の床]";
        private const string ResourceName = "Everheim.data.station_floor.tsv";

        internal struct Row
        {
            public string Prefab, Name, Station;
            public int Level;
        }

        private static Dictionary<string, Row> _rows;

        internal static Dictionary<string, Row> Rows => _rows ?? (_rows = Load());

        /// <summary>レシピを触る品（GearTweaks.WatchedRecipes に足す）。</summary>
        internal static IEnumerable<string> RecipePrefabs => Rows.Keys;

        private static Dictionary<string, Row> Load()
        {
            var d = new Dictionary<string, Row>(StringComparer.Ordinal);
            try
            {
                using (Stream s = typeof(StationFloor).Assembly.GetManifestResourceStream(ResourceName))
                {
                    if (s == null)
                    {
                        Plugin.Log.LogWarning($"{Log} 表が dll に無い（{ResourceName}）");
                        return d;
                    }
                    using (var r = new StreamReader(s, Encoding.UTF8))
                        Parse(r.ReadToEnd(), d);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{Log} 表を読めなかった: {e.Message}");
            }
            return d;
        }

        /// <summary>表の文字列を読む（offline_check からも呼ぶ）。見出しの列名で引く・# の行は飛ばす・段が1未満の行は捨てる。</summary>
        internal static void Parse(string text, Dictionary<string, Row> d)
        {
            string[] head = null;
            foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
            {
                if (raw.Trim() == "" || raw.StartsWith("#")) continue;
                string[] c = raw.Split('\t');
                if (head == null) { head = c; continue; }
                string Get(string k)
                {
                    int i = Array.IndexOf(head, k);
                    return i >= 0 && i < c.Length ? c[i].Trim() : "";
                }
                if (!int.TryParse(Get("minStationLevel"), out int lv) || lv < 1) continue;
                string p = Get("prefab");
                if (p == "") continue;
                d[p] = new Row { Prefab = p, Name = Get("name"), Station = Get("station"), Level = lv };
            }
        }

        /// <summary>段を決める判断（offline_check のロジックテストが呼ぶ）。引き上げるなら新しい段、触らないなら -1。</summary>
        internal static int Decide(Row row, string station, int level)
        {
            if (!string.Equals(row.Station, station, StringComparison.Ordinal)) return -1;
            return level < row.Level ? row.Level : -1;
        }

        public static List<Recipe> ApplyRecipes(List<Recipe> recipes, List<string> done, List<string> missing)
        {
            var touched = new List<Recipe>();
            if (recipes == null || Rows.Count == 0) return touched;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int raised = 0, other = 0;
            foreach (Recipe r in recipes)
            {
                if (r?.m_item == null) continue;
                string item = r.m_item.gameObject.name;
                if (!Rows.TryGetValue(item, out Row row)) continue;
                seen.Add(item);
                string st = r.m_craftingStation != null ? r.m_craftingStation.name : "";
                int to = Decide(row, st, r.m_minStationLevel);
                if (to < 0)
                {
                    if (!string.Equals(row.Station, st, StringComparison.Ordinal)) other++;
                    continue;
                }
                r.m_minStationLevel = to;
                touched.Add(r);
                raised++;
            }
            foreach (string p in Rows.Keys)
                if (!seen.Contains(p)) missing.Add("recipe:" + p);
            if (raised > 0 || other > 0)
                done.Add($"作業台の段の床 {raised}品を引き上げた" + (other > 0 ? $"（作業台が表と違うので触らない {other}）" : ""));
            return touched;
        }
    }
}
