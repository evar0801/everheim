// 値の試験 MotionTraceCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// 友人の体の動きの様子を送るか（MotionTrace.TagOf／Over・2026-11-27）。負の対照: 3つとも線の1つ手前なら送らない・線を0にした物は数えない。
  static void MotionTraceCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.MotionTrace");
    var tag = t == null ? null : AccessTools.Method(t, "TagOf");
    var over = t == null ? null : AccessTools.Method(t, "Over");
    if (tag == null || over == null){ fail++; System.Console.WriteLine("FAIL MotionTrace: TagOf / Over が見つからない"); return; }
    string Tg(string l, string src) => (string)tag.Invoke(null, new object[]{ l, src });
    string Ov(int a, int b, int c) => (string)over.Invoke(null, new object[]{ a, b, c, 60, 20, 3 });
    int cases = 0, bad = 0;
    void Eq(string what, string got, string want){ cases++; if (got != want){ bad++; System.Console.WriteLine($"  MotionTrace {what}: got 「{got}」 want 「{want}」"); } }
    Eq("行頭の札", Tg("[PlayerMotion] 構えに入った", "Everheim"), "[PlayerMotion]");
    Eq("札の無い行は出どころの名前", Tg("Loading zone 3", "Unity Log"), "Unity Log");
    Eq("長すぎる [ は札にしない", Tg("[" + new string('a', 60) + "] x", "Everheim"), "Everheim");
    Eq("空の行・出どころ無し", Tg("", null), "?");
    Eq("負の対照 3つとも線の1つ手前", Ov(59, 19, 2), "");
    Eq("多いログだけ", Ov(60, 0, 0), "多いログ");
    Eq("立ち止まり中の切り替わりだけ", Ov(0, 20, 0), "立ち止まり中の切り替わり");
    Eq("3つとも", Ov(500, 300, 9), "多いログ、立ち止まり中の切り替わり、構えの差し替え");
    Eq("線を0にした物は数えない", (string)over.Invoke(null, new object[]{ 999, 999, 999, 0, 0, 0 }), "");
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"MotionTrace 体の動きの様子を送るか: {cases} 通り・食い違い {bad}");
  }
}
