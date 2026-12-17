// 値の試験 LoaderKickCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  // ローダーの追い出し（2026-11-26）: 新しい版を受け取った後にメニューへ戻すのは、キャラが出て3秒・着地の演出の外・移動の途中でないときだけ。
  // 出ないまま120秒たったら戻す（読み込みで止まったまま遊べない人を残さない）。Everheim.Loader.dll は Everheim.dll の近くの置き場から読む。
  static void LoaderKickCheck(Assembly everheim){
    string dir = Path.GetDirectoryName(everheim.Location);
    string path = new[]{
      Path.Combine(dir, "..", "..", "..", "Everheim.Loader", "bin", "Release", "Everheim.Loader.dll"),   // dev\Everheim\bin\Release
      Path.Combine(dir, "..", "Everheim.Loader", "Everheim.Loader.dll"),                                  // BepInEx\plugins\Everheim
      Path.Combine(dir, "Everheim.Loader.dll") }.Select(Path.GetFullPath).FirstOrDefault(File.Exists);
    if (path == null){ fail++; System.Console.WriteLine("FAIL LoaderKick: Everheim.Loader.dll が見つからない（" + dir + " の近く）"); return; }
    var t = Assembly.LoadFrom(path).GetType("Everheim.Loader.LoaderPlugin");
    const BindingFlags S = BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    var m = t?.GetMethod("SafeToKick", S);
    if (m == null){ fail++; System.Console.WriteLine("FAIL LoaderKick: LoaderPlugin.SafeToKick が見つからない"); return; }
    int cases = 0, bad = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  LoaderKick {what}: got {got} want {want}"); } }
    bool K(bool has, float since, bool intro, bool tele, float waited) => (bool)m.Invoke(null, new object[]{ has, since, intro, tele, waited });
    Eq("出てから待つ秒", t.GetField("KickAfterSpawn", S)?.GetRawConstantValue(), 3f);
    Eq("諦める秒", t.GetField("KickGiveUp", S)?.GetRawConstantValue(), 120f);
    var tf = new[]{ false, true };
    foreach (var has in tf) foreach (var since in new[]{ 0f, 2.9f, 3f, 10f }) foreach (var intro in tf) foreach (var tele in tf) foreach (var waited in new[]{ 0f, 119f, 120f, 500f })
      Eq($"has={has} since={since} intro={intro} tele={tele} waited={waited}", K(has, since, intro, tele, waited), (has && since >= 3f && !intro && !tele) || waited >= 120f);
    Eq("負の対照 読み込みの途中（キャラがまだ出ていない）は戻さない", K(false, 0f, false, false, 5f), false);
    Eq("負の対照 出た直後（1秒）は戻さない", K(true, 1f, false, false, 1f), false);
    Eq("負の対照 着地の演出の間は戻さない", K(true, 10f, true, false, 10f), false);
    Eq("負の対照 移動の途中は戻さない", K(true, 10f, false, true, 10f), false);
    Eq("正 出て3秒・演出の外", K(true, 3f, false, false, 3f), true);
    Eq("正 出ないまま120秒で戻す", K(false, 0f, false, false, 120f), true);
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"LoaderKick 新しい版の後にメニューへ戻してよいか（負の対照つき）: {cases} 通り・食い違い {bad}");
  }
}
