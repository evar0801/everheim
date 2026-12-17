// 値の試験 DeepRestRule（2026-12-05）: ダンジョンの中で、どのプレイヤーからも Near m より離れ・誰も追っていない生き物を止める決まり（DeepFreeze.ShouldRest）
// 期待値は仕様（上下も含む距離・ちょうど Near は止めない・追っている／仲間は止めない・MinY より下と Near 0 とプレイヤー不明は止めない）から手で書いた。
using System; using System.Collections.Generic; using System.Reflection; using HarmonyLib;
static partial class ValueCheck {
  static void DeepRestRule(Assembly everheim){
    var t = everheim.GetType("Everheim.DeepFreeze");
    var m = t == null ? null : AccessTools.Method(t, "ShouldRest");
    var old = t == null ? null : AccessTools.Method(t, "ShouldFreeze");
    if (m == null || old == null){ fail++; System.Console.WriteLine("FAIL DeepRestRule: DeepFreeze.ShouldRest か ShouldFreeze が見つからない"); return; }
    float[] one = { 0f, 5000f, 0f };
    var cases = new (float x, float y, float z, float[] ps, float near, bool alerted, bool want, string what)[]{
      (10f, 5000f, 10f,  one, 40f, false, false, "14m 先（近い）"),
      (30f, 5000f, 30f,  one, 40f, false, true,  "42m 先（遠い）"),
      (40f, 5000f, 0f,   one, 40f, false, false, "ちょうど 40m は止めない"),
      (0f,  5039f, 0f,   one, 40f, false, false, "真上 39m"),
      (0f,  5041f, 0f,   one, 40f, false, true,  "真上 41m（上下も距離に入る）"),
      (25f, 5030f, 25f,  one, 40f, false, true,  "斜め 47m（横 35m・上 30m）"),
      (100f,5000f, 0f,   one, 40f, true,  false, "100m 先でも追っている／仲間"),
      (100f,5000f, 0f,   one, 0f,  false, false, "Near 0 は止めない"),
      (100f, 300f, 0f,   new[]{ 0f, 300f, 0f }, 40f, false, false, "地上（MinY より下）"),
      (100f,5000f, 0f,   new float[0], 40f, false, false, "プレイヤーが分からない"),
      (100f,5000f, 0f,   new[]{ 0f, 5000f, 0f, 90f, 5000f, 0f }, 40f, false, false, "2人のうち1人が 10m"),
      (100f,5000f, 0f,   new[]{ 0f, 5000f, 0f, 0f, 32f, 0f }, 40f, false, true, "2人とも遠い（1人は地上）"),
      (0f,  5300f, 0f,   one, 40f, false, true,  "1つ上の層（300m・前の決まりでも止まる）"),
    };
    int n = 0, bad = 0, oldDiff = 0;
    foreach (var c in cases){
      n++;
      bool got = (bool)m.Invoke(null, new object[]{ c.x, c.y, c.z, new List<float>(c.ps), c.near, 4000f, c.alerted });
      if (got != c.want){ bad++; System.Console.WriteLine($"FAIL DeepRestRule {c.what}: got {got} want {c.want}"); }
      // 負の対照: 前の作り（上下 150m の ShouldFreeze だけ）では止まらないのに、今は止める組
      var ys = new List<float>(); for (int i = 1; i < c.ps.Length; i += 3) ys.Add(c.ps[i]);
      bool before = (bool)old.Invoke(null, new object[]{ c.y, ys, 150f, 4000f });
      if (c.want && !before) oldDiff++;
    }
    bool ok = bad == 0 && oldDiff >= 3;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"DeepRestRule 離れて誰も追っていない生き物を止める: {n} 通り・食い違い {bad}（前の作りでは動いていた組 {oldDiff}＝負の対照）");
  }
}
