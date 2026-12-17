// 値の試験 DeepCullRule（2026-12-05）: ダンジョンの中で遠い光と粒子を止める・戻す決まり（DeepCull.Decide）
// 期待値は仕様（radius＋幅より遠いと止める・止めた物は radius より近づくまで止めたまま・radius 0 は止めない）から手で書いた。
using System; using System.Reflection; using HarmonyLib;
static partial class ValueCheck {
  static void DeepCullRule(Assembly everheim){
    var t = everheim.GetType("Everheim.DeepCull");
    var m = t == null ? null : AccessTools.Method(t, "Decide");
    if (m == null){ fail++; System.Console.WriteLine("FAIL DeepCullRule: DeepCull.Decide が見つからない"); return; }
    var cases = new (bool culled, float dist, float r, bool want, string what)[]{
      (false, 10f, 35f, false, "近い物は動いたまま"),
      (false, 37f, 35f, false, "35〜38m の幅の中は動いたまま"),
      (false, 38f, 35f, false, "ちょうど 38m は止めない"),
      (false, 39f, 35f, true,  "38m より遠いと止める"),
      (false, 300f,35f, true,  "別の層（300m）"),
      (true,  36f, 35f, true,  "止めた物は幅の中では止めたまま（ちらつかない）"),
      (true,  35f, 35f, true,  "ちょうど 35m は止めたまま"),
      (true,  34f, 35f, false, "35m より近づいたら戻す"),
      (false, 300f, 0f, false, "radius 0 は止めない"),
      (true,  300f, 0f, false, "radius 0 にしたら止めた物も戻す"),
    };
    int n = 0, bad = 0, oldDiff = 0;
    foreach (var c in cases){
      n++;
      bool got = (bool)m.Invoke(null, new object[]{ c.culled, c.dist, c.r, 3f });
      if (got != c.want){ bad++; System.Console.WriteLine($"FAIL DeepCullRule {c.what}: got {got} want {c.want}"); }
      if (c.want) oldDiff++;   // 負の対照: 前の作り（何も止めない）と食い違う組
    }
    bool ok = bad == 0 && oldDiff >= 3;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"DeepCullRule 遠い光と粒子を止める・戻す: {n} 通り・食い違い {bad}（前の作りと違う組 {oldDiff}＝負の対照）");
  }
}
