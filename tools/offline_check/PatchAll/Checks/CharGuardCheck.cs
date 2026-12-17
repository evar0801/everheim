// 値の試験 CharGuardCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// キャラの控え（CharGuard・2026-11-26）: 圧縮→分割→つなぐ→戻すで中身が変わらない／置き場の控えを番号の大きい順に並べる（一番新しい控えを選ぶ所）。
  static void CharGuardCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.CharGuard");
    var gz = t == null ? null : AccessTools.Method(t, "Gzip");
    var gu = t == null ? null : AccessTools.Method(t, "Gunzip");
    var join = t == null ? null : AccessTools.Method(t, "Join");
    var files = t == null ? null : AccessTools.Method(t, "Files");
    if (gz == null || gu == null || join == null || files == null){ fail++; System.Console.WriteLine("FAIL CharGuard: Gzip / Gunzip / Join / Files が見つからない"); return; }
    var rnd = new Random(7);
    int bad = 0, cases = 0;
    foreach (int size in new[]{ 20, 59999, 60000, 60001, 150000, 700000 }){
      cases++;
      var raw = new byte[size];
      for (int i = 0; i < size; i++) raw[i] = (byte)(i % 3 == 0 ? rnd.Next(256) : i % 7);
      byte[] packed; bool zipped = true;
      try { packed = (byte[])gz.Invoke(null, new object[]{ raw }); }
      catch (TargetInvocationException e) when (e.InnerException is DllNotFoundException || e.InnerException?.InnerException is DllNotFoundException || e.ToString().Contains("MonoPosixHelper")) { packed = raw; zipped = false; }
      int n = (packed.Length + 60000 - 1) / 60000;
      var parts = new Dictionary<int, byte[]>();
      for (int i = n - 1; i >= 0; i--){ int len = Math.Min(60000, packed.Length - i * 60000); var b = new byte[len]; Buffer.BlockCopy(packed, i * 60000, b, 0, len); parts[i] = b; }
      var joined = (byte[])join.Invoke(null, new object[]{ parts, n });
      var back = zipped ? (byte[])gu.Invoke(null, new object[]{ joined }) : joined;
      if (!zipped && size == 20) System.Console.WriteLine("SKIP CharGuard 圧縮（試験の Mono に MonoPosixHelper が無い。ゲームと専用サーバーには EmbedRuntime にある）・分割の往復だけ見る");
      if (back.Length != raw.Length || !back.SequenceEqual(raw)){ bad++; System.Console.WriteLine($"FAIL CharGuard 大きさ {size}: 戻した中身が違う（{back.Length}）"); }
    }
    string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "evh_charguard_check");
    if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true);
    System.IO.Directory.CreateDirectory(dir);
    foreach (string f in new[]{ "0000000009_100.gz", "0000000012_300.gz", "0000000010_200.gz", "name.txt", "x_y_z.gz" }) System.IO.File.WriteAllText(System.IO.Path.Combine(dir, f), "a");
    var list = (System.Collections.IList)files.Invoke(null, new object[]{ dir });
    cases++;
    string got = string.Join(",", list.Cast<object>().Select(o => o.GetType().GetField("Item1").GetValue(o).ToString()));
    if (got != "12,10,9"){ bad++; System.Console.WriteLine($"FAIL CharGuard 並び: got {got} want 12,10,9"); }
    System.IO.Directory.Delete(dir, true);
    if (bad > 0) fail++; else pass++;
    System.Console.WriteLine($"{(bad == 0 ? "PASS" : "FAIL")} CharGuard 圧縮と分割の往復・控えの並び: {cases} 通り・食い違い {bad}");
  }
}
