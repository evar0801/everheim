// 値の試験 TombReachCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// 墓石へ届くか（TombRecall.Reach・2026-11-27 友人C「霊廟のカギがないから霊廟は入れん」）。負の対照: 地上の遠い墓石・ダンジョンの中どうしの遠い墓石・水平 80m の外。
  static void TombReachCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.TombRecall");
    var m = t == null ? null : AccessTools.Method(t, "Reach");
    if (m == null){ fail++; System.Console.WriteLine("FAIL TombReach: Reach が見つからない"); return; }
    bool R(float tx, float ty, float tz, float fx, float fy, float fz) => (bool)m.Invoke(null, new object[]{ new UnityEngine.Vector3(tx, ty, tz), new UnityEngine.Vector3(fx, fy, fz) });
    int cases = 0, bad = 0;
    void Eq(string what, bool got, bool want){ cases++; if (got != want){ bad++; System.Console.WriteLine($"  TombReach {what}: got {got} want {want}"); } }
    Eq("地上で 20m", R(100, 40, 120, 100, 40, 100), true);
    Eq("負の対照 地上で 31m", R(131, 40, 100, 100, 40, 100), false);
    Eq("入口の前から真上の墓の中（水平 10m・高さ 5000m）", R(110, 5040, 100, 100, 40, 100), true);
    Eq("入口の前から墓の中の奥（水平 79m）", R(179, 5040, 100, 100, 40, 100), true);
    Eq("負の対照 墓の中でも水平 81m", R(181, 5040, 100, 100, 40, 100), false);
    Eq("墓の中どうしで 20m", R(120, 5040, 100, 100, 5040, 100), true);
    Eq("負の対照 墓の中どうしで水平 50m（中では 30m まで）", R(150, 5040, 100, 100, 5040, 100), false);
    Eq("負の対照 墓の中から地上の墓石（真下）", R(100, 40, 100, 100, 5040, 100), false);
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"TombReach 墓石へ届くか: {cases} 通り・食い違い {bad}");
  }
}
