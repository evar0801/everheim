// 値の試験 StationFloorCheck（作業台の段の床・2026-12-06。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using HarmonyLib;
static partial class ValueCheck {
  /// 作業台の段を引き上げるか（StationFloor.Decide／Parse）。負の対照: 段が床と同じ・高い・作業台が違う物は触らない（下げない）。
  /// 本物の表（tools/station_floor.tsv）も読み、行の数が tsv と同じ・どの行も段が 1 以上であることを見る。
  static void StationFloorCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.StationFloor");
    var rowT = t?.GetNestedType("Row", BindingFlags.Public | BindingFlags.NonPublic);
    var decide = t == null ? null : AccessTools.Method(t, "Decide");
    var parse = t == null ? null : AccessTools.Method(t, "Parse");
    if (rowT == null || decide == null || parse == null){ fail++; System.Console.WriteLine("FAIL StationFloor: Row / Decide / Parse が見つからない"); return; }
    object Row(string st, int lv){ object r = Activator.CreateInstance(rowT); rowT.GetField("Station").SetValue(r, st); rowT.GetField("Level").SetValue(r, lv); rowT.GetField("Prefab").SetValue(r, "x"); return r; }
    int D(string rst, int rlv, string st, int lv) => (int)decide.Invoke(null, new object[]{ Row(rst, rlv), st, lv });
    IDictionary P(string text){ var d = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(typeof(string), rowT)); parse.Invoke(null, new object[]{ text, d }); return d; }
    int cases = 0, bad = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  StationFloor {what}: got {got} want {want}"); } }
    Eq("低ければ床まで上げる", D("blackforge", 3, "blackforge", 1), 3);
    Eq("負の対照 床と同じなら触らない", D("blackforge", 3, "blackforge", 3), -1);
    Eq("負の対照 床より高ければ下げない", D("blackforge", 3, "blackforge", 4), -1);
    Eq("負の対照 作業台が違えば触らない", D("blackforge", 3, "forge", 1), -1);
    var d = P("# 説明\nprefab\tname\ttier\tstation\tminStationLevel\tbefore\twhy\nA\tあ\t灰の地\tblackforge\t3\t1\tF05\nB\tい\t山\tforge\t0\t1\t段0は捨てる\n\tう\t山\tforge\t2\t1\tprefab 空は捨てる\n");
    Eq("見出しの列名で読む・# 行・段0・prefab 空を捨てる", d.Count, 1);
    Eq("読んだ段", d.Contains("A") ? (int)rowT.GetField("Level").GetValue(d["A"]) : -9, 3);
    string tsv = FindUp(Path.Combine("tools", "station_floor.tsv"));
    if (tsv == null){ cases++; bad++; System.Console.WriteLine("  StationFloor 本物の表 tools/station_floor.tsv が見つからない"); }
    else {
      string text = File.ReadAllText(tsv);
      int rows = text.Replace("\r\n", "\n").Split('\n').Count(l => l.Trim() != "" && !l.StartsWith("#")) - 1;
      var real = P(text);
      Eq("本物の表の行の数", real.Count, rows);
      int low = 0; foreach (DictionaryEntry e in real) if ((int)rowT.GetField("Level").GetValue(e.Value) < 1) low++;
      Eq("本物の表に段1未満の行が無い", low, 0);
    }
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"StationFloor 作業台の段の床: {cases} 通り・食い違い {bad}");
  }
}
