// 値の試験 DeepFreezeRule（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  // 2026-11-27 E2E のラグ: ダンジョンの高さで上下に離れた生き物を止める決まり（DeepFreeze.ShouldFreeze）と、診断の印の古さ（DevMarker.IsFresh）
  static void DeepFreezeRule(Assembly everheim){
    var t = everheim.GetType("Everheim.DeepFreeze");
    var m = t == null ? null : AccessTools.Method(t, "ShouldFreeze");
    var dm = everheim.GetType("Everheim.DevMarker");
    var fr = dm == null ? null : AccessTools.Method(dm, "IsFresh");
    if (m == null || fr == null){ fail++; System.Console.WriteLine("FAIL DeepFreezeRule: DeepFreeze.ShouldFreeze か DevMarker.IsFresh が見つからない"); return; }
    var cases = new (float y, float[] ys, bool want, string what)[]{
      (5031f, new[]{ 32f },          true,  "地上にいる間の墓の中の敵（上下 約5000m）"),
      (5031f, new[]{ 5040f },        false, "同じ層にプレイヤー"),
      (5331f, new[]{ 5031f },        true,  "1つ上の層（300m）"),
      (5160f, new[]{ 5031f },        false, "上下 129m（150m 以内）"),
      (5182f, new[]{ 5031f },        true,  "上下 151m"),
      (300f,  new[]{ 32f },          false, "地上の山の上（MinY より下は触らない）"),
      (5031f, new float[0],          false, "プレイヤーが分からない（専用サーバーで誰もいない）"),
      (5031f, new[]{ 32f, 5100f },   false, "誰か1人が同じ層"),
      (6231f, new[]{ 5031f, 5331f }, true,  "5層目の敵・1層目と2層目にプレイヤー"),
    };
    int n = 0, bad = 0, oldDiff = 0;
    foreach (var c in cases){
      n++;
      bool got = (bool)m.Invoke(null, new object[]{ c.y, new System.Collections.Generic.List<float>(c.ys), 150f, 4000f });
      if (got != c.want){ bad++; System.Console.WriteLine($"FAIL DeepFreezeRule {c.what}: got {got} want {c.want}"); }
      if (c.want) oldDiff++;   // 負の対照: 前の作り（何も止めない＝いつも false）と食い違う組
    }
    var ages = new (double h, bool want)[]{ (0, true), (47.9, true), (48.1, false), (24 * 8, false), (-0.5, true), (-5, false) };
    foreach (var a in ages){
      n++;
      bool got = (bool)fr.Invoke(null, new object[]{ a.h });
      if (got != a.want){ bad++; System.Console.WriteLine($"FAIL DevMarker.IsFresh {a.h}h: got {got} want {a.want}"); }
    }
    bool ok = bad == 0 && oldDiff >= 3;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"DeepFreezeRule 上下に離れた生き物を止める・診断の印は48時間: {n} 通り・食い違い {bad}（前の作りと違う組 {oldDiff}＝負の対照）");
  }
}
