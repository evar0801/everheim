// 値の試験 PoseFightCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// 構えの取り合いの判定（PlayerMotion.Fight・2026-11-27 友人Bの「体がずっとぴくぴく」）。負の対照: 5秒で5回（武器の持ち替え）・6回でも10秒に散らばったもの。
  static void PoseFightCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.PlayerMotion");
    var m = t == null ? null : AccessTools.Method(t, "Fight");
    if (m == null){ fail++; System.Console.WriteLine("FAIL PoseFight: Fight が見つからない"); return; }
    bool F(float[] ts, float now) => (bool)m.Invoke(null, new object[]{ new System.Collections.Generic.List<float>(ts), now, 6, 5f });
    int cases = 0, bad = 0;
    void Eq(string what, bool got, bool want){ cases++; if (got != want){ bad++; System.Console.WriteLine($"  PoseFight {what}: got {got} want {want}"); } }
    Eq("0.3秒ごとの取り合い（2秒で7回）", F(new[]{ 10f, 10.3f, 10.6f, 10.9f, 11.2f, 11.5f, 11.8f }, 11.8f), true);
    Eq("負の対照 5秒で5回（武器の持ち替え）", F(new[]{ 10f, 11f, 12f, 13f, 14f }, 14f), false);
    Eq("負の対照 6回でも10秒に散らばった", F(new[]{ 10f, 12f, 14f, 16f, 18f, 20f }, 20f), false);
    Eq("ちょうど5秒の内に6回", F(new[]{ 10f, 11f, 12f, 13f, 14f, 15f }, 15f), true);
    // 譲る（PlayerMotion.Yield・2026-11-28 友人B「俺の体ぴくぴく治ってない」: 60秒止めても明けるとまた取り合った）
    var y = AccessTools.Method(t, "Yield");
    if (y == null){ cases++; bad++; System.Console.WriteLine("  PoseFight Yield が見つからない"); }
    else {
      bool Y(string cur, string yielded) => (bool)y.Invoke(null, new object[]{ cur, yielded });
      Eq("取り合った相手の Controller が付いている間は譲る", Y("BalrondDualMastery_SharedController", "BalrondDualMastery_SharedController"), true);
      Eq("負の対照 相手が外れて別の Controller", Y("Player_animator", "BalrondDualMastery_SharedController"), false);
      Eq("負の対照 まだ取り合っていない", Y("BalrondDualMastery_SharedController", null), false);
    }
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"PoseFight 構えの取り合いの判定: {cases} 通り・食い違い {bad}");
  }
}
