// 値の試験 SecondarySpellCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// 杖の副次攻撃を1つの呪文にする（2026-11-27 作者「福次攻撃も一つの呪文として命名し、学習余地を持たせるのはどう？」）。
  /// ①名前: 表に副次の名前がある杖はその名前／無い杖は SecondaryAttacks の型（docs/design/magic_names.md の表を写した見本）で「型：主の魔法」。
  /// ②習得点の行き先（MagicCast.PointsTarget）: 見本「巻物は本物だけ・杖は元の杖だけ・副次攻撃は副次の呪文へ（登録が無ければ付けない）」と全部の組み合わせで突き合わせる。
  ///   比べる相手（前の作り）: 元の杖の副次攻撃は主攻撃の呪文に習得点を付けていた。
  static void SecondarySpellCheck(Assembly everheim){
    var tn = everheim.GetType("Everheim.MagicNames");
    var tc = everheim.GetType("Everheim.MagicCast");
    var kind = tn == null ? null : AccessTools.Method(tn, "SecondaryKind");
    var get = tn == null ? null : AccessTools.Method(tn, "Get");
    var pts = tc == null ? null : AccessTools.Method(tc, "PointsTarget");
    var gen = tn == null ? null : AccessTools.Field(tn, "Generic");
    var nameOf = tn == null ? null : AccessTools.Method(tn, "SecondaryNameOf");
    if (kind == null || get == null || pts == null || gen == null || nameOf == null){ fail++; System.Console.WriteLine("FAIL SecondarySpell: 関数が見つからない"); return; }
    int bad = 0, cases = 0;
    // ① 型（両手・主の動き・血・召喚・ダメージ → 期待）
    var kinds = new (bool, string, bool, bool, bool, string)[]{
      (true, "staff_fireball", false, false, true, "センチネル"), (true, "staff_rapidfire", false, false, true, "スパイラル"),
      (true, "staff_lightningshot", false, false, true, "バースト"), (false, "staff_lightningshot", false, false, true, "バースト"),
      (false, "staff_fireball", false, false, true, "バラージ"), (true, "staff_summon", true, true, false, "サモンエンパワー"),
      (true, "staff_shield", true, false, false, "シールドコンバート"), (true, "staff_greenroots", false, false, true, null) };
    foreach (var k in kinds){
      cases++;
      string got = kind.Invoke(null, new object[]{ k.Item1, k.Item2, k.Item3, k.Item4, k.Item5 }) as string;
      string ja = got == null ? null : got.Split('|')[0];
      if (ja != k.Item6){ bad++; System.Console.WriteLine($"FAIL SecondarySpell 型 両手={k.Item1} 動き={k.Item2} 血={k.Item3} 召喚={k.Item4} → {got}（見本 {k.Item6}）"); }
    }
    // ② 名前: 表の副次の名前・型の名前
    cases++;
    object n1 = get.Invoke(null, new object[]{ "RDM_staff_meadows#2" });
    string j1 = n1 == null ? null : AccessTools.Field(n1.GetType(), "Ja").GetValue(n1) as string;
    if (j1 != "サンダーノヴァ"){ bad++; System.Console.WriteLine($"FAIL SecondarySpell 表の名前: RDM_staff_meadows#2 → {j1}（見本 サンダーノヴァ）"); }
    cases++;
    object main = get.Invoke(null, new object[]{ "StaffFireball" });
    object n2 = nameOf.Invoke(null, new object[]{ main, "センチネル|Sentinel" });
    string j2 = AccessTools.Field(n2.GetType(), "Ja").GetValue(n2) as string;
    if (j2 != "センチネル：ファイアボール"){ bad++; System.Console.WriteLine($"FAIL SecondarySpell 型の名前: {j2}（見本 センチネル：ファイアボール）"); }
    cases++;
    var dict = gen.GetValue(null) as System.Collections.IDictionary;
    dict["StaffFireball#2"] = n2;
    object n3 = get.Invoke(null, new object[]{ "StaffFireball#2" });
    if (n3 == null || AccessTools.Field(n3.GetType(), "Ja").GetValue(n3) as string != "センチネル：ファイアボール"){ bad++; System.Console.WriteLine("FAIL SecondarySpell 型の名前を ID（#2）で引けない"); }
    dict.Remove("StaffFireball#2");
    // ③ 習得点の行き先
    int before = 0;
    foreach (bool scroll in new[]{false,true}) foreach (bool home in new[]{false,true}) foreach (bool real in new[]{false,true})
    foreach (bool sec in new[]{false,true}) foreach (bool known in new[]{false,true}){
      if (scroll && sec) continue;   // 巻物に副次攻撃は無い
      cases++;
      string got = pts.Invoke(null, new object[]{ scroll, "X", home, real, sec, known }) as string;
      string want = scroll ? (real ? "X" : null) : (!home ? null : (!sec ? "X" : (known ? "X#2" : null)));
      string old = scroll ? (real ? "X" : null) : (home ? "X" : null);   // 前の作り
      if (old != want) before++;
      if (got != want){ bad++; if (bad <= 12) System.Console.WriteLine($"FAIL SecondarySpell 習得点 巻物={scroll} 元の杖={home} 本物={real} 副次={sec} 登録={known} → {got ?? "なし"}（見本 {want ?? "なし"}）"); }
    }
    bool ok = bad == 0 && before > 0;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"SecondarySpell 副次攻撃を1つの呪文に（名前・習得点の行き先）: {cases} 通り・食い違い {bad}（前の作りで行き先が違う組 {before}）");
  }
}
