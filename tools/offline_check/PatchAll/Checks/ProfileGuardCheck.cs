// 値の試験 ProfileGuardCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  // ProfileGuard（2026-11-26）: キャラの読み込みに失敗したときに読み直すかの判断と、どのキャラが読めなかったかの覚え方。
  // 見本: 読み直すのは「ゲームのキャラが読めていない」かつ「ファイルがある」ときだけ（ファイルが無ければ新品が正しい）。
  //       覚えるのは最後に読めなかったキャラ。同じキャラが読めたら外す。別のキャラ（メニューの一覧の分）が読めても外さない。
  static void ProfileGuardCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.ProfileGuard");
    const BindingFlags S = BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    var mRetry = t?.GetMethod("ShouldRetry", S);
    var mNote = t?.GetMethod("Note", S);
    var fFailed = t?.GetField("_failed", S);
    if (mRetry == null || mNote == null || fFailed == null){ fail++; System.Console.WriteLine("FAIL ProfileGuard: ShouldRetry / Note / _failed が見つからない"); return; }
    int cases = 0, bad = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  ProfileGuard {what}: got {got} want {want}"); } }
    var tf = new[]{ false, true };
    foreach (var failed in tf) foreach (var exists in tf)
      Eq($"読み直す failed={failed} exists={exists}", mRetry.Invoke(null, new object[]{ failed, exists }), failed && exists);
    Eq("負の対照 ファイルが無い（新しいキャラ・開発用のキャラ）は読み直さない", mRetry.Invoke(null, new object[]{ true, false }), false);
    Eq("負の対照 読めたキャラは読み直さない", mRetry.Invoke(null, new object[]{ false, true }), false);
    var a = (PlayerProfile)FormatterServices.GetUninitializedObject(typeof(PlayerProfile));
    var b = (PlayerProfile)FormatterServices.GetUninitializedObject(typeof(PlayerProfile));
    object Failed() => fFailed.GetValue(null);
    fFailed.SetValue(null, null);
    mNote.Invoke(null, new object[]{ a, false }); Eq("a が読めない → a を覚える", ReferenceEquals(Failed(), a), true);
    mNote.Invoke(null, new object[]{ b, true });  Eq("負の対照 別の b が読めても a を覚えたまま", ReferenceEquals(Failed(), a), true);
    mNote.Invoke(null, new object[]{ a, true });  Eq("a が読めたら外す", Failed() == null, true);
    mNote.Invoke(null, new object[]{ a, false }); mNote.Invoke(null, new object[]{ b, false }); Eq("最後に読めなかった b を覚える", ReferenceEquals(Failed(), b), true);
    mNote.Invoke(null, new object[]{ null, false }); Eq("null は覚えない", ReferenceEquals(Failed(), b), true);
    fFailed.SetValue(null, null);
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"ProfileGuard 読み直すかの判断・読めなかったキャラの覚え方（負の対照つき）: {cases} 通り・食い違い {bad}");
  }
}
