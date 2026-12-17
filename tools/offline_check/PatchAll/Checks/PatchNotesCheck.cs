// 値の試験 PatchNotesCheck（足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
static partial class ValueCheck {
  // ゲーム内のパッチノート（2026-11-30）: 読む・並べる・送る・未読と、ローダーの窓が行を黙って落とさないこと。
  static void PatchNotesCheck(Assembly everheim){
    const BindingFlags S = BindingFlags.Static|BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    var core = everheim.GetType("Everheim.PatchNotesCore");
    var page = everheim.GetType("Everheim.PatchNotesPage");
    var tj = core?.GetNestedType("Joiner", S);
    if (core == null || page == null || tj == null){ fail++; System.Console.WriteLine("FAIL PatchNotes: 型が見つからない"); return; }
    int cases = 0, bad = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  PatchNotes {what}: got {got} want {want}"); } }
    object Call(string n, params object[] a) => core.GetMethod(n, S).Invoke(null, a);
    System.Collections.IList Parse(string s) => (System.Collections.IList)Call("Parse", s);
    string F(object sec, string n) => (string)(sec.GetType().GetField(n, S)?.GetValue(sec) ?? sec.GetType().GetProperty(n, S).GetValue(sec));
    List<string> L(object sec) => (List<string>)sec.GetType().GetField("Lines", S).GetValue(sec);
    int Hash(string s) => (int)Call("Hash", s);

    // 読む: 9行以上の版で1行も落ちない・新しい順・CRLF と BOM・箇条の無い節は出さない
    string many = "﻿# 20261130-071910-d654c5e2\t2026-11-30 07:19\r\n" + string.Concat(Enumerable.Range(1, 40).Select(i => $"- 行{i}\r\n"))
      + "# 20261201-000000-aaaaaaaa\t2026-12-01 00:00\r\n- 新しい\r\n# 20261202-000000-bbbbbbbb\t2026-12-02 00:00\r\n\r\n# 20261128-010410-57b0447c\t2026-11-28 03:24\r\n- 古い # と - と\tを含む\r\n";
    var p = Parse(many);
    Eq("節の数（箇条の無い節は捨てる）", p.Count, 3);
    Eq("新しい順", string.Join(",", p.Cast<object>().Select(x => F(x, "When"))), "2026-12-01 00:00,2026-11-30 07:19,2026-11-28 03:24");
    Eq("40行が1行も落ちない", string.Join(",", L(p[1])), string.Join(",", Enumerable.Range(1, 40).Select(i => "行" + i)));
    Eq("行の中の記号", L(p[2])[0], "古い # と - と\tを含む");
    Eq("空の文", Parse("").Count, 0); Eq("null", Parse(null).Count, 0); Eq("見出しの無い行だけ", Parse("- a\n- b").Count, 0);

    // 送る: 長文が切れ端に分かれ、順が逆でも同じ文に戻る。壊れた物・足りない物は返さない
    var rnd = new Random(7); var sb = new System.Text.StringBuilder("# 1\t2\n");
    for (int i = 0; i < 60000; i++) sb.Append((char)(0x4E00 + rnd.Next(0x5000)));
    foreach (string text in new[]{ "a", many, sb.ToString() }){
      var parts = (List<byte[]>)Call("Split", text); int h = Hash(text);
      object Add(object j, int hash, int total, int idx, byte[] b) => tj.GetMethod("Add", S).Invoke(j, new object[]{ hash, total, idx, b });
      if (text.Length > 50000) Eq("長文は2つ以上の切れ端", parts.Count >= 2, true);
      Eq("切れ端の大きさ", parts.All(b => b.Length <= 16000), true);
      var j1 = Activator.CreateInstance(tj, true); object got = null;
      for (int i = parts.Count - 1; i >= 0; i--){ if (i != parts.Count - 1) Eq("揃う前は null", got, null); got = Add(j1, h, parts.Count, i, parts[i]); }
      Eq("逆の順でも元の文 " + text.Length, got, text);
      var j2 = Activator.CreateInstance(tj, true); object bad1 = null;
      for (int i = 0; i < parts.Count; i++) bad1 = Add(j2, h ^ 1, parts.Count, i, parts[i]);
      Eq("負の対照 印が違えば返さない", bad1, null);
      var j3 = Activator.CreateInstance(tj, true); object bad2 = null;
      for (int i = 0; i < parts.Count; i++){ var b = (byte[])parts[i].Clone(); b[b.Length / 2] ^= 0x40; bad2 = Add(j3, h, parts.Count, i, b); }
      Eq("負の対照 化けた中身は返さない", bad2, null);
      object again = null; for (int i = 0; i < parts.Count; i++) again = Add(j3, h, parts.Count, i, parts[i]);
      Eq("化けた後に送り直せば読める", again, text);
      foreach (var (t, x) in new[]{ (0, 0), (-1, 0), (257, 0), (2, 2), (2, -1) }) Eq($"負の対照 total={t} index={x}", Add(j1, h, t, x, new byte[1]), null);
      Eq("負の対照 大きすぎる切れ端", Add(j1, Hash(new string('a', 16001)), 1, 0, System.Text.Encoding.UTF8.GetBytes(new string('a', 16001))), null);
    }

    // 本物の ZPackage に載せて読む（送る側 RPC_Ask と受ける側 RPC_Part の並び: 印・数・番号・中身）
    var tz = typeof(Player).Assembly.GetType("ZPackage"); object z = Activator.CreateInstance(tz);
    foreach (object v in new object[]{ 77, 3, 2, new byte[]{ 9, 8 } }) tz.GetMethod("Write", new[]{ v.GetType() }).Invoke(z, new[]{ v });
    z = Activator.CreateInstance(tz, new object[]{ tz.GetMethod("GetArray", Type.EmptyTypes).Invoke(z, null) });
    object Rd(string n) => tz.GetMethod(n, Type.EmptyTypes).Invoke(z, null);
    Eq("ZPackage の並び", $"{Rd("ReadInt")},{Rd("ReadInt")},{Rd("ReadInt")},{string.Join("-", (byte[])Rd("ReadByteArray"))}", "77,3,2,9-8");

    // 未読: 初めては一番新しい節だけ・見た後は0・後から行が足された節は未読に戻る
    string two = "# b\t2026-11-30 07:19\n- x\n# a\t2026-11-29 07:19\n- y\n";
    HashSet<string> Un(System.Collections.IList s, HashSet<string> seen) => (HashSet<string>)Call("Unread", s, seen);
    var s1 = Parse(two); var all = new HashSet<string>(s1.Cast<object>().Select(x => F(x, "Mark")));
    Eq("初めて", string.Join(",", Un(s1, null)), F(s1[0], "Mark"));
    Eq("全部見た", Un(s1, all).Count, 0);
    var s2 = Parse(two + "- 後から足した行\n");
    Eq("後から足された古い節だけが未読", string.Join(",", Un(s2, all)), F(s2[1], "Mark"));

    // 見出しと箇条
    object W(string s, bool ja) => page.GetMethod("When", S).Invoke(null, new object[]{ s, ja });
    Eq("日本語の日時", W("2026-11-03 07:09", true), "2026年11月3日 07:09"); Eq("英語の日時", W("2026-11-03 07:09", false), "2026-11-03 07:09"); Eq("形の違う日時", W("x", true), "x");
    string body = (string)page.GetMethod("Body", S).Invoke(null, new object[]{ Parse("# v\tw\n- <b>a\n- c\n")[0] });
    Eq("箇条2行", body.Split('\n').Length, 2); Eq("飾りの印にならない", body.Contains("<b>"), false);

    // ローダーの窓: 12行を超えた分と「ほか N 件」を足して残りを出す（直す前は13行目から黙って消えた）
    string dir = Path.GetDirectoryName(everheim.Location);
    string lp = new[]{ Path.Combine(dir, "..", "..", "..", "Everheim.Loader", "bin", "Release", "Everheim.Loader.dll"), Path.Combine(dir, "Everheim.Loader.dll") }.Select(Path.GetFullPath).FirstOrDefault(File.Exists);
    var nt = lp == null ? null : Assembly.LoadFrom(lp).GetType("Everheim.Loader.LoaderPlugin")?.GetMethod("NotesText", S);
    if (nt == null){ fail++; System.Console.WriteLine("FAIL PatchNotes: LoaderPlugin.NotesText が見つからない"); return; }
    string Win(string raw, string seen) => (string)nt.Invoke(null, new object[]{ raw, seen, null });
    string Sec(string st, int n, int more) => $"# {st}\n" + string.Concat(Enumerable.Range(1, n).Select(i => $"- r{i}\n")) + (more > 0 ? $"- ほか {more} 件\n" : "");
    int Dots(string s) => s.Count(c => c == '・');
    string w1 = Win(Sec("20261130-071910", 8, 5), "20261129-000000");
    Eq("窓 8行", Dots(w1), 8); Eq("窓 残り5件", w1.EndsWith("\nほか 5 件"), true);
    string w2 = Win(Sec("20261130-071910", 8, 5) + Sec("20261130-060527", 8, 1), "20261129-000000");
    Eq("窓 2つの版で12行", Dots(w2), 12); Eq("窓 残り 5+4+1=10件", w2.EndsWith("\nほか 10 件"), true);
    string w3 = Win(Sec("20261130-071910", 3, 0), "20261129-000000");
    Eq("負の対照 収まれば残りを出さない", w3.Contains("ほか"), false);

    if (bad > 0){ fail++; System.Console.WriteLine($"FAIL PatchNotes: {cases} 通りのうち食い違い {bad}"); }
    else { pass++; System.Console.WriteLine($"PASS PatchNotes: {cases} 通り"); }
  }
}
