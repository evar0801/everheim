// 値の試験 SpellCastCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// 詠唱の長さを魔法で決める（MagicCharge.CastSeconds・2026-11-27 作者「詠唱速度は魔法によって変えて、固定で4秒とかにして、そこから…詠唱速度%などが関与して速くなっていく」）。
  /// 見本: 基本の秒数 ×（1＋(倍率−1)×効かせ方）÷（1＋詠唱速度の合計）。合計はスキル・知識・装備・エンチャントの足し算（CastSpeed.Total・2026-11-30）。杖の種類は式に入らない。
  /// 負の対照は、式の行を壊して落ちるのを見る（試験の外で行う）。
  static void SpellCastCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.MagicCharge");
    var m = t == null ? null : AccessTools.Method(t, "CastSeconds");
    if (m == null){ fail++; System.Console.WriteLine("FAIL SpellCast: CastSeconds が見つからない"); return; }
    Func<float,float,float,float,float> f = (b, mu, sp, cs) => Convert.ToSingle(m.Invoke(null, new object[]{ b, mu, sp, cs }));
    var ct = everheim.GetType("Everheim.CastSpeed");
    var tm = ct == null ? null : AccessTools.Method(ct, "Total");
    var pm = ct == null ? null : AccessTools.Method(ct, "Parse");
    if (tm == null || pm == null){ fail++; System.Console.WriteLine("FAIL SpellCast: CastSpeed.Total / Parse が見つからない"); return; }
    Func<float,float,float,float,float,float,float> tot = (sk, el, kn, ge, en, ot) => Convert.ToSingle(tm.Invoke(null, new object[]{ sk, 1f, el, 0.5f, kn, ge, en, ot }));
    int cases = 0, bad = 0;
    foreach (float b in new[]{4f,5f}) foreach (float mu in new[]{1f,1.5f,2f,5f}) foreach (float sp in new[]{0f,0.5f,1f}) foreach (float cs in new[]{1f,1.5f,2f,3f}){
      cases++;
      double want = b * (1 + (mu - 1) * sp) / cs, got = f(b, mu, sp, cs);
      if (Math.Abs(got - want) > 1e-3){ bad++; if (bad <= 10) System.Console.WriteLine($"FAIL SpellCast 基本={b} 倍率={mu} 効かせ方={sp} 詠唱速度={cs} → {got:0.000}（見本 {want:0.000}）"); }
    }
    // 合計: 足し算・順番で変わらない・上限なし・下限 −50%・スキルは 100 で頭打ち
    foreach (float sk in new[]{0f,20f,100f,130f}) foreach (float el in new[]{0f,40f,130f}) foreach (float kn in new[]{0f,32f,150f}) foreach (float ge in new[]{0f,30f}) foreach (float en in new[]{0f,12f}) foreach (float ot in new[]{-200f,0f,50f}){
      cases++;
      double want = 1 + Math.Max(-50, Math.Min(100, sk) + Math.Min(100, el) * 0.5 + kn + ge + en + ot) / 100.0, got = tot(sk, el, kn, ge, en, ot);
      if (Math.Abs(got - want) > 1e-4){ bad++; if (bad <= 10) System.Console.WriteLine($"FAIL SpellCast 合計 {sk}/{kn}/{ge}/{en}/{ot} → {got:0.000}（見本 {want:0.000}）"); }
    }
    // 目印: 作者の例（スキル20＋知識32＋装備30＋エンチャント12＝+94%）で 30秒 → 15.46秒
    double ex = f(30, 1, 0, tot(20, 0, 32, 30, 12, 0));
    if (Math.Abs(ex - 30 / 1.94) > 1e-2){ bad++; System.Console.WriteLine($"FAIL SpellCast 例: {ex:0.00}秒"); }
    var marks = new (string, double, double)[]{ ("攻撃", f(4,1,0.5f,1), 4), ("便利", f(4,2,0.5f,1), 6), ("リコール", f(4,5,0.5f,1), 12), ("詠唱+100%", f(4,1,0.5f,2), 2) };
    foreach (var mk in marks) if (Math.Abs(mk.Item2 - mk.Item3) > 1e-3){ bad++; System.Console.WriteLine($"FAIL SpellCast 目印 {mk.Item1}: {mk.Item2:0.000} 秒（見本 {mk.Item3}）"); }
    // 埋め込んだ表: 品の行が読め、@ の行がそろっている
    using (var rs = everheim.GetManifestResourceStream("Everheim.data.cast_speed.tsv")){
      var d = rs == null ? null : (Dictionary<string,float>)pm.Invoke(null, new object[]{ new StreamReader(rs).ReadToEnd() });
      if (d == null || d.Count < 100){ bad++; System.Console.WriteLine($"FAIL SpellCast 表: {(d == null ? -1 : d.Count)} 行"); }
      else foreach (var k in new[]{"@wisdom_per_level","@element_per_level","@rapid_cap","@light","@still","@heal"}) if (!d.ContainsKey(k)){ bad++; System.Console.WriteLine("FAIL SpellCast 表に無い: " + k); }
    }
    bool ok = bad == 0;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"SpellCast 詠唱の長さを魔法で決める: {cases} 通り＋目印 {marks.Length}・食い違い {bad}");
  }
}
