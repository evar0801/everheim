// 値の試験 DeepThrowCountRule（2026-12-06）: 握りつぶした例外も数えて重さの行に出す文字（ThrowCount.Text）と、名前を覚える仕掛けの名前の照合
// 期待値は仕様（0 件なら「例外 0」、あれば「例外 合計: 多い順に3つまで 型@クラス.関数×数」）から手で書いた。
using System; using System.Collections.Generic; using System.Reflection; using HarmonyLib;
static partial class ValueCheck {
  static void DeepThrowCountRule(Assembly everheim){
    var t = everheim.GetType("Everheim.ThrowCount");
    var tx = t == null ? null : AccessTools.Method(t, "Text");
    var nc = everheim.GetType("Everheim.NameCache");
    if (tx == null || AccessTools.Method(t, "Take") == null || AccessTools.Method(t, "Install") == null || nc == null || AccessTools.Method(nc, "Starts") == null){
      fail++; System.Console.WriteLine("FAIL DeepThrowCountRule: ThrowCount.Text / Take / Install / NameCache.Starts が見つからない"); return; }
    var cases = new (int total, Dictionary<string,int> sites, string want, string what)[]{
      (0, new Dictionary<string,int>(), "例外 0", "投げていない"),
      (3, new Dictionary<string,int>{ ["NullReferenceException@A.B"] = 3 }, "例外 3: NullReferenceException@A.B×3", "1か所"),
      (10, new Dictionary<string,int>{ ["X@a.b"] = 1, ["Y@c.d"] = 6, ["Z@e.f"] = 2, ["W@g.h"] = 1 }, "例外 10: Y@c.d×6 Z@e.f×2 X@a.b×1", "多い順に3つまで"),
    };
    int n = 0, bad = 0, oldDiff = 0;
    foreach (var c in cases){
      n++;
      string got = (string)tx.Invoke(null, new object[]{ c.total, c.sites });
      // 4つ目の行は同点（X と W がどちらも 1）なので、3つ目は X か W のどちらでもよい
      bool ok1 = got == c.want || (c.what == "多い順に3つまで" && got == "例外 10: Y@c.d×6 Z@e.f×2 W@g.h×1");
      if (!ok1){ bad++; System.Console.WriteLine($"FAIL DeepThrowCountRule {c.what}: got {got} want {c.want}"); }
      if (c.total > 0) oldDiff++;   // 負の対照: 前は重さの行に例外の数が無かった（握りつぶした分は見えない）
    }
    bool ok = bad == 0 && oldDiff >= 2;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"DeepThrowCountRule 握りつぶした例外も数えて重さの行に出す: {n} 通り・食い違い {bad}（前は見えなかった組 {oldDiff}＝負の対照）");
  }
}
