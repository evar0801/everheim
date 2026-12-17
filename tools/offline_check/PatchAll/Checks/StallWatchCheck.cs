// 値の試験 StallWatchCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// 本線が止まったと見なす線（StallWatch.IsStalled・2026-11-27）。負の対照: 線の1ミリ秒手前は止まっていない。
  static void StallWatchCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.StallWatch");
    var m = t == null ? null : AccessTools.Method(t, "IsStalled");
    var c = t?.GetField("StallSeconds", BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public);
    if (m == null || c == null){ fail++; System.Console.WriteLine("FAIL StallWatch: IsStalled / StallSeconds が見つからない"); return; }
    float sec = (float)c.GetRawConstantValue();
    bool St(long now, long last) => (bool)m.Invoke(null, new object[]{ now, last, sec });
    int cases = 0, bad = 0;
    void Eq(string what, bool got, bool want){ cases++; if (got != want){ bad++; System.Console.WriteLine($"  StallWatch {what}: got {got} want {want}"); } }
    long line = (long)(sec * 1000f);
    Eq("刻んだ直後", St(1000, 1000), false);
    Eq("負の対照 線の1ミリ秒手前", St(5000 + line - 1, 5000), false);
    Eq("線ちょうど", St(5000 + line, 5000), true);
    Eq("5分止まった", St(5000 + 300000, 5000), true);
    Eq("線は 10〜60 秒の間（読み込みの数秒で鳴らない）", sec >= 10f && sec <= 60f, true);
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"StallWatch 本線が止まったと見なす線 {sec} 秒: {cases} 通り・食い違い {bad}");
  }
}
