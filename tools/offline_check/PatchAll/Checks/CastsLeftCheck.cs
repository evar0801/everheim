// 値の試験 CastsLeftCheck（魔法をあと何回で習得か・2026-12-05。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.Linq; using System.Reflection; using HarmonyLib;
static partial class ValueCheck {
  /// 作者「task1.魔法をあと何回で習得できるか見れるようにしたい。」
  /// ロジック（期待は手で書いた）: SpellBookWindow.CastsLeft(要る点, 今の点, 1発の点)＝(要る−今)÷1発 の切り上げ・習得済み 0・1発が 0 以下は -1。
  ///   習得の線は MagicBook.IsLearned と同じ（今＋0.001 ≥ 要る）。LeftLabel は「あと N 回」／「N left」、0 以下は札なし。
  /// 負の対照の見本: 直す前の導線の頁は 1発の点を 2 と決め打ちで割っていた。サーバーの値が 3 だと要る回数を 100 と出す（本当は 67）。
  /// API: 1発の点を読む先 Everheim.MagicConfig.PointsPerCastNow（静的な属性）が名前で引けるか。
  static void CastsLeftCheck(Assembly everheim){
    var w = everheim.GetType("Everheim.MagicUI.SpellBookWindow");
    const BindingFlags S = BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    var cl = w?.GetMethods(S).FirstOrDefault(m => m.Name == "CastsLeft" && m.GetParameters().Length == 3 && m.GetParameters()[0].ParameterType == typeof(float));
    var lb = w?.GetMethod("LeftLabel", S);
    if (cl == null || lb == null){ fail++; System.Console.WriteLine("FAIL CastsLeft: SpellBookWindow.CastsLeft / LeftLabel が見つからない"); return; }
    int cases = 0, bad = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  CastsLeft {what}: got {got} want {want}"); } }
    int N(float need, float pts, float per) => (int)cl.Invoke(null, new object[]{ need, pts, per });
    string L(int n, bool ja) => (string)lb.Invoke(null, new object[]{ n, ja });

    Eq("0 点・1発 2", N(200f, 0f, 2f), 100);
    Eq("72 点・1発 2", N(200f, 72f, 2f), 64);
    Eq("端数 1.5 点 → 切り上げ", N(200f, 1.5f, 2f), 100);
    Eq("197 点（あと3点）→ 2 回", N(200f, 197f, 2f), 2);
    Eq("198 点（ちょうど1回）", N(200f, 198f, 2f), 1);
    Eq("199 点（あと1点）→ 1 回", N(200f, 199f, 2f), 1);
    Eq("200 点＝習得済み", N(200f, 200f, 2f), 0);
    Eq("199.9995 点は習得の線の内（IsLearned と同じ）", N(200f, 199.9995f, 2f), 0);
    Eq("要る点より多い", N(200f, 250f, 2f), 0);
    Eq("1発 3（サーバーの値）・0 点 → 67 回", N(200f, 0f, 3f), 67);
    Eq("1発 0 → 分からない", N(200f, 0f, 0f), -1);
    Eq("1発が負 → 分からない", N(200f, 10f, -1f), -1);
    Eq("要る点 100（サーバーの値）・30 点・1発 2", N(100f, 30f, 2f), 35);
    Eq("札 あと 37 回", L(37, true), "あと 37 回");
    Eq("札 英語", L(5, false), "5 left");
    Eq("札 習得済みは出さない", L(0, true), null);
    Eq("札 分からないは出さない", L(-1, true), null);

    // 負の対照: 直す前の「1発 2 の決め打ち」
    Func<float, float, int> oldNeedCasts = (need, per) => (int)Math.Ceiling(need / 2f);
    int oldWrong = oldNeedCasts(200f, 3f) != N(200f, 0f, 3f) ? 1 : 0;

    // API: 反射で読む先
    var cfg = everheim.GetType("Everheim.MagicConfig");
    var prop = cfg?.GetProperty("PointsPerCastNow", S);
    Eq("API Everheim.MagicConfig.PointsPerCastNow が引ける（float）", prop != null && prop.PropertyType == typeof(float), true);
    var pn = w.GetMethod("PerCastNow", S);
    float got = pn != null ? (float)pn.Invoke(null, null) : -1f;
    Eq("API PerCastNow が 0 より大きい値を返す", got > 0f, true);

    bool ok = bad == 0 && oldWrong == 1;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"CastsLeft 魔法をあと何回で習得か: {cases} 通り・食い違い {bad}（直す前の決め打ちで回数を誤る組 {oldWrong}/1・PerCastNow={got}）");
  }
}
