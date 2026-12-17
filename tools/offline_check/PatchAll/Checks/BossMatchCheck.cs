// 値の試験 BossMatchCheck（ロジックテスト・2026-12-05）
// 友人「ヴリコラカスのHP量多い可能性大」→ 作者（選択式の答え）「沼のバニラボスおおこつにあわせよう」
// 呼ぶのは Everheim.BossHealthConfig（Parse・ParseMatch・Plan・Factor・Matches・DefaultTable・DefaultMatch）と、cfg の写しで Bind された MatchTo。
// 期待は手で書いた: 骨の塊のバニラ 5,000（[V-315追記2] の複製のログ「Bonemass 5000→…」）× 表の 6 ＝ 30,000（1人）。ヴリコラカスもそれと同じになり、人数の上乗せも骨の塊と同じ。
using System; using System.Collections.Generic; using System.Reflection; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  static void BossMatchCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.BossHealthConfig");
    var parse = t == null ? null : AccessTools.Method(t, "Parse");
    var parseM = t == null ? null : AccessTools.Method(t, "ParseMatch");
    var plan = t == null ? null : AccessTools.Method(t, "Plan");
    var factor = t == null ? null : AccessTools.Method(t, "Factor");
    var matches = t == null ? null : AccessTools.Method(t, "Matches");
    if (parse == null || parseM == null || plan == null || factor == null || matches == null){ fail++; System.Console.WriteLine("FAIL BossMatch: BossHealthConfig の関数が見つからない"); return; }
    string table = (string)AccessTools.Field(t, "DefaultTable").GetValue(null);
    string match = (string)AccessTools.Field(t, "DefaultMatch").GetValue(null);
    var tbl = (Dictionary<string, float>)parse.Invoke(null, new object[]{ table, new List<string>() });
    Func<string, Dictionary<string,string>> PM = s => (Dictionary<string,string>)parseM.Invoke(null, new object[]{ s, new List<string>() });
    Func<Dictionary<string,float>, Dictionary<string,float>, Dictionary<string,string>, HashSet<string>, Dictionary<string,float>> Plan =
      (v, tb, m, sc) => (Dictionary<string,float>)plan.Invoke(null, new object[]{ v, tb, m, sc });
    Func<int, float> F = n => (float)factor.Invoke(null, new object[]{ n, 0.7f });
    const string V = "BossVrykolathas_TW", B = "Bonemass";

    int bad = 0, cases = 0;
    // ① 既定の組: ヴリコラカスのバニラが 5,000 でも 7,500 でも 2,000 でも、骨の塊（5,000×6）と同じ 30,000・人数の上乗せも同じ
    foreach (float vv in new[]{ 5000f, 7500f, 2000f }){
      cases++;
      var sc = new HashSet<string>();
      var hp = Plan(new Dictionary<string,float>{ { V, vv }, { B, 5000f } }, tbl, PM(match), sc);
      if (Math.Abs(hp[B] - 30000f) > 0.5f || Math.Abs(hp[V] - hp[B]) > 0.5f || !sc.Contains(V) || !sc.Contains(B)) bad++;
    }
    // ② 相手が表に無い: 相手のバニラ値・人数の上乗せは表と同じに扱わない
    cases++;
    { var sc = new HashSet<string>(); var hp = Plan(new Dictionary<string,float>{ { V, 5000f }, { "Troll", 800f } }, tbl, PM(V + "=Troll"), sc);
      if (Math.Abs(hp[V] - 800f) > 0.5f || sc.Contains(V)) bad++; }
    // ③ 相手が分からない（prefab が無い）: 自分のバニラ値のまま
    cases++;
    { var sc = new HashSet<string>(); var hp = Plan(new Dictionary<string,float>{ { V, 5000f } }, tbl, PM(match), sc);
      if (Math.Abs(hp[V] - 5000f) > 0.5f || sc.Contains(V)) bad++; }
    // ④ 読めない組は飛ばす（自分自身・空・= が無い）
    cases++;
    { var badList = new List<string>(); var m = (Dictionary<string,string>)parseM.Invoke(null, new object[]{ "A=A, =B, C=, D, " + match, badList });
      if (m.Count != 1 || !m.ContainsKey(V) || m[V] != B || badList.Count != 4) bad++; }
    // ⑤ 組が無ければ（負の対照の見本）ヴリコラカスはバニラのまま・表のボスではない
    cases++;
    int negDiff = 0;
    { var sc = new HashSet<string>(); var hp = Plan(new Dictionary<string,float>{ { V, 5000f }, { B, 5000f } }, tbl, new Dictionary<string,string>(), sc);
      if (Math.Abs(hp[V] - hp[B]) > 0.5f) negDiff++; if (sc.Contains(V)) bad++; }
    // ⑥ GearTweaks が体力の倍率を止める判定と、cfg の写しの値
    cases++;
    bool mV = (bool)matches.Invoke(null, new object[]{ V }), mB = (bool)matches.Invoke(null, new object[]{ B });
    var entry = AccessTools.Field(t, "MatchTo")?.GetValue(null) as ConfigEntry<string>;
    if (!mV || mB || entry == null || (string)entry.DefaultValue != match) bad++;
    bool ok = bad == 0 && negDiff > 0; if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"BossMatch ヴリコラカスを骨の塊にそろえる: {cases} 組・食い違い {bad}（組が無い見本ならそろわない {negDiff}）・cfg の写しの値 '{entry?.Value}'");

    // 前→後（1人・3人）。前＝70_GearTweaks の ×100 と、バニラの人数の上乗せ（1 + 0.3×(人数−1)）
    float before1 = 5000f * 100f, before3 = before1 * (1f + 0.3f * 2f);
    float after1 = 5000f * tbl[B], after3 = after1 * F(3);
    System.Console.WriteLine($"INFO BossMatch ヴリコラカスの体力（バニラ 5,000 と見て）: 1人 {before1:N0} → {after1:N0}・3人 {before3:N0} → {after3:N0}（骨の塊 1人 {after1:N0}・3人 {after3:N0}）");
  }
}
