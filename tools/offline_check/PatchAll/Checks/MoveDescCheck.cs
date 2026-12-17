// 値の試験 MoveDescCheck（2026-12-05・キュー fb1205 J-8。友人「武器等のスキル画面で、『このスキルはこーゆー攻撃をします』的なことを書いて欲しい」）
// ロジックテスト: 技の一覧の効果の1行（MoveDesc）が、出る技の全部にあるか。
//   ① config/Everheim/techniques.tsv の全行（"tech:" + スキル + ":" + id）に日本語・英語の1行がある
//   ② 自前の技（TechniquePage.cs の Builtins）の id に1行がある。id は本物の定数（KabutoWari.Id など）を反射で引く＝名前が変わったら落ちる
//   ③ 長さ（MaxLen 以下）・重複なし・読み方の説明の印（＝・※・○＝）を含まない
//   ④ Fill: 空なら埋める／自分で書いた説明は残す／表に無い id は空のまま
//   ⑤ 表に、もう無い技の行が残っていない（techniques.tsv にも自前の技にも無い鍵）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
static partial class ValueCheck {
  static void MoveDescCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.MoveDesc"); var tInfo = everheim.GetType("Everheim.MoveInfo");
    if (t == null || tInfo == null){ fail++; System.Console.WriteLine("FAIL MoveDesc: MoveDesc か MoveInfo が見つからない"); return; }
    var mOf = t.GetMethod("Of", BindingFlags.Public|BindingFlags.Static); var mFill = t.GetMethod("Fill", BindingFlags.Public|BindingFlags.Static);
    var pIds = t.GetProperty("Ids", BindingFlags.Public|BindingFlags.Static); var fMax = t.GetField("MaxLen");
    if (mOf == null || mFill == null || pIds == null || fMax == null){ fail++; System.Console.WriteLine("FAIL MoveDesc: Of・Fill・Ids・MaxLen のどれかが無い"); return; }
    int max = (int)fMax.GetValue(null);
    string[] Of(string id) => (string[])mOf.Invoke(null, new object[]{ id });
    string Const(string type, string field){
      var tt = everheim.GetType("Everheim." + type); var f = tt?.GetField(field, BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static);
      return f == null ? null : (string)f.GetValue(null);
    }
    int cases = 0, bad = 0;
    void Ok(string what, bool cond){ cases++; if (!cond){ bad++; if (bad <= 10) System.Console.WriteLine("  MoveDesc " + what); } }

    // ① techniques.tsv
    string tsv = FindUp(Path.Combine("config", "Everheim", "techniques.tsv"));
    var want = new List<string>();
    if (tsv == null){ fail++; System.Console.WriteLine("FAIL MoveDesc: config/Everheim/techniques.tsv が見つからない"); return; }
    foreach (string line in File.ReadAllLines(tsv)){
      if (line.Length == 0 || line.StartsWith("#")) continue;
      string[] a = line.Split('\t'); if (a.Length < 3) continue;
      want.Add("tech:" + a[0].Trim() + ":" + a[2].Trim());
    }
    Ok($"techniques.tsv の行が 20 件以上（{want.Count} 件）", want.Count >= 20);
    // ② 自前の技（本物の定数）
    var builtins = new List<string>{ "shieldbash", Const("KabutoWari", "Id"), "dual_original", Const("DodgeChoice", "Roll"), Const("PassiveIds", "Step"),
      "stepcancel", Const("SkillCatalog", "Shukuchi"), Const("SkillCatalog", "Backstep"), Const("SkillCatalog", "Taunt") };
    Ok("自前の技の定数が全部引ける", builtins.All(b => !string.IsNullOrEmpty(b)));
    want.AddRange(builtins.Where(b => b != null));

    var seen = new Dictionary<string, string>();
    foreach (string id in want){
      string[] d = Of(id);
      Ok($"{id}: 説明が無い", d != null && d.Length == 2 && !string.IsNullOrWhiteSpace(d[0]) && !string.IsNullOrWhiteSpace(d[1]));
      if (d == null || d.Length != 2 || d[0] == null) continue;
      Ok($"{id}: 日本語が {d[0].Length} 字（{max} 字まで）", d[0].Length <= max);
      Ok($"{id}: 英語が {d[1]?.Length} 字（{max * 2} 字まで）", d[1] != null && d[1].Length <= max * 2);
      Ok($"{id}: 読み方の説明の印を含む", !(d[0].Contains("＝") || d[0].Contains("※") || d[0].Contains("○")));
      Ok($"{id}: 日本語の説明が {(seen.TryGetValue(d[0], out var o) ? o : "")} と同じ", !seen.ContainsKey(d[0]));
      seen[d[0]] = id;
    }
    // ⑤ 残骸
    foreach (string id in ((IEnumerable<string>)pIds.GetValue(null)).ToList())
      Ok($"表の {id} は今の技に無い（残骸）", want.Contains(id));

    // ④ Fill
    object NewInfo(string id, string ja = null){ var m = Activator.CreateInstance(tInfo); tInfo.GetField("Id").SetValue(m, id); tInfo.GetField("DescJa").SetValue(m, ja); return m; }
    string Of0(string id, int i){ var d = Of(id); return d == null || d.Length <= i ? "(無し)" : d[i]; }
    string Ja(object m) => (string)tInfo.GetField("DescJa").GetValue(m);
    string En(object m) => (string)tInfo.GetField("DescEn").GetValue(m);
    { var m = NewInfo("tech:Swords:mm94"); mFill.Invoke(null, new[]{ m }); Ok("Fill 空なら埋める", Ja(m) == Of0("tech:Swords:mm94", 0) && En(m) == Of0("tech:Swords:mm94", 1)); }
    { var m = NewInfo("tech:Swords:mm94", "自分で書いた"); mFill.Invoke(null, new[]{ m }); Ok("Fill 自分で書いた説明は残す", Ja(m) == "自分で書いた"); }
    { var m = NewInfo("sb:unknown"); mFill.Invoke(null, new[]{ m }); Ok("Fill 表に無い id は空のまま", Ja(m) == null); }
    { var m = NewInfo("tech:Swords:mm94"); mFill.Invoke(null, new[]{ m }); mFill.Invoke(null, new[]{ m }); Ok("Fill 2回呼んでも同じ", Ja(m) == Of0("tech:Swords:mm94", 0)); }
    Ok("Of(null) は null", Of(null) == null);

    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"MoveDesc 技の一覧の効果の1行: {cases} 通り・食い違い {bad}（技 {want.Count} 件）");
  }
}
