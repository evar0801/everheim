// 値の試験 UnstuckBackRule（2026-12-05）: 壁の中・経路網の外から戻す点の選び方（DungeonUnstuck.BackPick）
// 期待値は仕様（距離 max・高さ 3m の内で、相手まで道が通る点のいちばん近い物 → 無ければいちばん近い物 → 無ければ -1）から手で書いた。
using System; using System.Collections.Generic; using System.Reflection; using HarmonyLib;
static partial class ValueCheck {
  static void UnstuckBackRule(Assembly everheim){
    var t = everheim.GetType("Everheim.DungeonUnstuck");
    var m = t == null ? null : AccessTools.Method(t, "BackPick");
    if (m == null){ fail++; System.Console.WriteLine("FAIL UnstuckBackRule: DungeonUnstuck.BackPick が見つからない"); return; }
    var cases = new ((float, float, bool)[] c, int want, int oldPick, string what)[]{
      (new[]{ (0.8f, 0f, false), (2.1f, 0f, true) },               1, 0, "壁の向こう（0.8m・道なし）より、相手の側（2.1m・道あり）"),
      (new[]{ (0.8f, 0f, true),  (2.1f, 0f, true) },               0, 0, "どちらも道あり → 近い方"),
      (new[]{ (0.8f, 0f, false), (2.1f, 0f, false) },              0, 0, "どちらも道なし → 近い方（前と同じ）"),
      (new[]{ (0.8f, 0f, false), (3.5f, 0f, true) },               0, 0, "道ありが 3m より遠い → 使わない"),
      (new[]{ (0.8f, 0f, false), (1.5f, 4f, true) },               0, 0, "道ありが別の階（高さ 4m） → 使わない"),
      (new[]{ (3.2f, 0f, false), (4.0f, 0f, true) },              -1, -1, "どれも 3m より遠い → 戻さない"),
      (new (float, float, bool)[0],                                -1, -1, "候補なし"),
      (new[]{ (1.0f, 0f, false), (2.9f, 1f, true), (2.0f, 2f, true) }, 2, 0, "道ありの中で近い方（2.0m）"),
    };
    int n = 0, bad = 0, oldDiff = 0;
    foreach (var c in cases){
      n++;
      int got = (int)m.Invoke(null, new object[]{ new List<(float, float, bool)>(c.c), 3f, 3f });
      if (got != c.want){ bad++; System.Console.WriteLine($"FAIL UnstuckBackRule {c.what}: got {got} want {c.want}"); }
      if (c.want != c.oldPick) oldDiff++;   // 負の対照: 前の作り（いちばん近い点だけ）と食い違う組
    }
    bool ok = bad == 0 && oldDiff >= 2;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"UnstuckBackRule 壁の中から戻す点は相手まで道が通る側を先に: {n} 通り・食い違い {bad}（前の作りと違う組 {oldDiff}＝負の対照）");
  }
}
