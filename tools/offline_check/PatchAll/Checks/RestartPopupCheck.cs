// 値の試験 RestartPopupCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// 再起動の窓が見えないまま終わる件（LoaderPlugin.RestartPopupStep・2026-11-27 友人「俺これ出てこない」）。
  /// こまの流れを回す: 窓は場面の入れ替わりの間（メニューに来て SettleUntil 秒まで）に出すと消える、という見本で、
  ///   ①今の作りは、どの消え方でも最後に窓が見える ②直す前の作り（最初のこまで1回だけ出して印を下ろす）では見えない組がある＝負の対照。
  static void RestartPopupCheck(Assembly everheim){
    string dir = Path.GetDirectoryName(everheim.Location);
    string path = new[]{
      Path.Combine(dir, "..", "..", "..", "Everheim.Loader", "bin", "Release", "Everheim.Loader.dll"),
      Path.Combine(dir, "..", "Everheim.Loader", "Everheim.Loader.dll"),
      Path.Combine(dir, "Everheim.Loader.dll") }.Select(Path.GetFullPath).FirstOrDefault(File.Exists);
    var t = path == null ? null : Assembly.LoadFrom(path).GetType("Everheim.Loader.LoaderPlugin");
    const BindingFlags S = BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    var m = t?.GetMethod("RestartPopupStep", S);
    if (m == null){ fail++; System.Console.WriteLine("FAIL RestartPopup: LoaderPlugin.RestartPopupStep が見つからない"); return; }
    int Step(float at, int pushes, float since, bool vis) => (int)m.Invoke(null, new object[]{ at, pushes, since, vis });
    // 見本のこまの流れ。killUntil 秒より前に出した窓は場面の入れ替わりで消える。otherUntil 秒まではほかの窓が出ている
    bool Run(bool current, float killUntil, float otherUntil, out int pushes){
      pushes = 0; bool ours = false; float pushedAt = 0f; bool want = true;
      for (float at = 0f; at < 30f; at += 0.05f){
        bool other = at < otherUntil;
        bool vis = ours || other;
        if (current){
          if (!want) break;
          int s = Step(at, pushes, pushes > 0 ? at - pushedAt : 0f, vis);
          if (s == 2 || s == 3) { want = false; continue; }
          if (s != 1) continue;
        } else {
          if (!want || vis) continue;   // 直す前: ほかの窓が無い最初のこまで1回出して印を下ろす
          want = false;
        }
        pushes++; pushedAt = at;
        ours = at >= killUntil;   // 入れ替わりの間に出した窓は消える
      }
      return ours;
    }
    int cases = 0, bad = 0, before = 0;
    foreach (var kill in new[]{ 0f, 0.3f, 1.2f, 2.0f, 3.5f }) foreach (var other in new[]{ 0f, 4f }){
      cases++;
      if (!Run(false, kill, other, out _)) before++;
      bool shown = Run(true, kill, other, out int n);
      if (!shown && kill < 1.5f + 1f * 3){ bad++; System.Console.WriteLine($"  RestartPopup 消える間={kill} ほかの窓={other}: 見えないまま（出した {n} 回）"); }
      if (n > 3){ bad++; System.Console.WriteLine($"  RestartPopup 消える間={kill}: 出し直しが上限を超えた（{n} 回）"); }
    }
    cases++; if (Step(0f, 0, 0f, false) != 0){ bad++; System.Console.WriteLine("  RestartPopup メニューに来た最初のこまで出した（落ち着く前）"); }
    cases++; if (Step(5f, 1, 0.1f, true) != 2){ bad++; System.Console.WriteLine("  RestartPopup 見えているのに終わらない"); }
    cases++; if (Step(5f, 3, 2f, false) != 3){ bad++; System.Console.WriteLine("  RestartPopup 3回で諦めない"); }
    if (bad == 0 && before > 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 && before > 0 ? "PASS " : "FAIL ") + $"RestartPopup 再起動の窓を落ち着いてから出し、見えなければ出し直す: {cases} 通り・食い違い {bad}（直す前の作りで見えない組 {before}）");
  }
}
