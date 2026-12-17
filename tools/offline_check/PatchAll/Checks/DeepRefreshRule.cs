// 値の試験 DeepRefreshRule（2026-12-05）: 1日ごとの作り直しで、層をどうするか（DeepDungeon.Decide）
// 期待値は仕様（中に人がいる層は待つ・初めて深層にするのも誰もいないときだけ・誰もいない深い層は消す・前の動きは設定で戻せる）から手で書いた。
using System; using System.Reflection; using HarmonyLib;
static partial class ValueCheck {
  static void DeepRefreshRule(Assembly everheim){
    var t = everheim.GetType("Everheim.DeepDungeon");
    var m = t == null ? null : AccessTools.Method(t, "Decide");
    if (m == null){ fail++; System.Console.WriteLine("FAIL DeepRefreshRule: DeepDungeon.Decide が見つからない"); return; }
    // want / old: 0=Wait 1=Delete 2=Rebuild（old は前の作り＝人がいても作り直す）
    var cases = new (int layer, int inside, bool conv, bool whileInside, int want, int old, string what)[]{
      (1, 1, false, false, 0, 2, "層1 に1人 → 待つ（前は作り直して移した）"),
      (3, 2, false, false, 0, 2, "層3 に2人 → 待つ"),
      (1, 0, false, false, 2, 2, "層1 に誰もいない → 作り直す"),
      (2, 0, false, false, 1, 1, "層2 に誰もいない → 消す"),
      (1, 1, true,  false, 0, 0, "初めて深層にする墓に人 → 待つ（前から）"),
      (1, 0, true,  false, 2, 2, "初めて深層にする墓に誰もいない → 作り直す"),
      (1, 1, false, true,  2, 2, "設定で前の動き → 人がいても作り直す"),
      (4, 1, false, true,  2, 2, "設定で前の動き・層4 → 作り直す"),
      (1, 1, true,  true,  0, 0, "設定で前の動きでも、初めて深層にするのは待つ"),
    };
    int n = 0, bad = 0, oldDiff = 0;
    foreach (var c in cases){
      n++;
      int got = (int)m.Invoke(null, new object[]{ c.layer, c.inside, c.conv, c.whileInside });
      if (got != c.want){ bad++; System.Console.WriteLine($"FAIL DeepRefreshRule {c.what}: got {got} want {c.want}"); }
      if (c.want != c.old) oldDiff++;
    }
    bool ok = bad == 0 && oldDiff >= 2;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"DeepRefreshRule 中に人がいる層は作り直しを待つ: {n} 通り・食い違い {bad}（前の作りと違う組 {oldDiff}＝負の対照）");
  }
}
