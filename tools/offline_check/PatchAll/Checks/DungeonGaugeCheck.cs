// 値の試験 DungeonGaugeCheck（2026-12-06）: 深層ダンジョンの計器と反映（要件 D-39〜D-41・DungeonGauge.cs）。
//   ロジック: DungeonGaugeCore.CleanVersion / Judge / Decide / WaitReason / Line / StateWord / VerdictWord を表と突き合わせる。
//   API: 「必ずこの関数を通る」を IL で見る（生成の後置きは版を刻む・1日ごとの作り直しと命令は同じ Rebuild を通る・命令は Decide を通る）。
//
// 🔴 期待値の出どころは仕様の1枚 docs/design/dungeon_spec.md の D-39〜D-41（実装より先に書いた行）だけ:
//   D-39 版は released.txt の1行目・読めなければ「?」
//   D-40 最新か・古いか・印より前か。古ければまだ作り直されない理由（中に何人いるか）
//   D-41 管理者だけ・頼んだ人のほかに中に人がいれば断る（D-04b を管理者でも破らない）
//   作り直しの時は DeepDungeon.Tick の「作った日 < 今日 かつ 中に誰もいない」。
using System; using System.Collections.Generic; using System.Linq; using System.Reflection; using System.Reflection.Emit;
using HarmonyLib;
static partial class ValueCheck {
  static void DungeonGaugeCheck(Assembly everheim){
    int cases = 0, bad = 0, negatives = 0;
    void Bad(string what){ bad++; System.Console.WriteLine("  DungeonGauge " + what); }
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)) Bad($"{what}: got {got ?? "null"} want {want ?? "null"}"); }

    var core = everheim.GetType("Everheim.DungeonGaugeCore");
    var stT = everheim.GetType("Everheim.DungeonGaugeCore+BuildState");
    var vdT = everheim.GetType("Everheim.DungeonGaugeCore+RebuildVerdict");
    var clean = core == null ? null : AccessTools.Method(core, "CleanVersion");
    var judge = core == null ? null : AccessTools.Method(core, "Judge");
    var decide = core == null ? null : AccessTools.Method(core, "Decide");
    var wait = core == null ? null : AccessTools.Method(core, "WaitReason");
    var line = core == null ? null : AccessTools.Method(core, "Line");
    var sw = core == null ? null : AccessTools.Method(core, "StateWord");
    var vw = core == null ? null : AccessTools.Method(core, "VerdictWord");
    if (new object[]{ clean, judge, decide, wait, line, sw, vw, stT, vdT }.Any(x => x == null)){
      fail++; System.Console.WriteLine("FAIL DungeonGauge: DungeonGaugeCore の関数か列挙が見つからない"); return;
    }
    object St(string n) => Enum.Parse(stT, n);
    object Vd(string n) => Enum.Parse(vdT, n);

    // ───────── D-39 版の名前の取り出し（released.txt の1行目・前後の空白を落とす）
    string C(string raw) => (string)clean.Invoke(null, new object[]{ raw });
    Eq("CleanVersion 改行つき", C("20261206-010114\r\n"), "20261206-010114");
    Eq("CleanVersion 前後の空白と2行目", C("  v1  \nv2"), "v1");
    Eq("CleanVersion そのまま", C("v1"), "v1");
    Eq("CleanVersion null", C(null), null);
    Eq("CleanVersion 空", C(""), null);
    Eq("CleanVersion 空白だけ", C("   "), null);
    Eq("CleanVersion 改行だけ", C("\n"), null);
    Eq("CleanVersion 1行目が空", C("\r\nv2"), null);

    // ───────── D-40 最新か・古いか・印より前か・分からないか
    object J(string s, string c) => judge.Invoke(null, new object[]{ s, c });
    Eq("Judge 刻んでいない", J(null, "v1"), St("Unstamped"));
    Eq("Judge 刻んだ版が空", J("", "v1"), St("Unstamped"));
    Eq("Judge 刻んだ版が空白", J("  ", "v1"), St("Unstamped"));
    Eq("Judge 同じ版", J("v1", "v1"), St("Current"));
    Eq("Judge 改行と空白は落として比べる", J("v1\n", "  v1 "), St("Current"));
    Eq("Judge 違う版", J("v0", "v1"), St("Old"));
    Eq("Judge 大文字小文字は別の版", J("V1", "v1"), St("Old"));
    Eq("Judge サーバーの版が無い", J("v1", null), St("Unknown"));
    Eq("Judge サーバーの版が ?", J("v1", "?"), St("Unknown"));
    Eq("Judge 作ったとき版が ?", J("?", "v1"), St("Unknown"));
    Eq("Judge 両方 ?", J("?", "?"), St("Unknown"));
    // 印が無いことは、サーバーの版が分からなくても言える（印より前に作った層だと分かっている）
    Eq("Judge 刻んでいない・サーバーも ?", J(null, "?"), St("Unstamped"));
    // 🔴 負の対照: 違う版が「今の版」と出たら、反映されていないのに確認できたことになる
    cases++; negatives++;
    if (Equals(J("20261205-120000", "20261206-010114"), St("Current"))) Bad("違う版が今の版と出た");

    // ───────── D-41 作り直しを通すか（全通り・見る順は 管理者 → 層の中 → 作り直し中 → ほかの人）
    object D(bool admin, bool inLayer, bool busy, int others) => decide.Invoke(null, new object[]{ admin, inLayer, busy, others });
    foreach (bool admin in new[]{ false, true }) foreach (bool inLayer in new[]{ false, true })
    foreach (bool busy in new[]{ false, true }) foreach (int others in new[]{ 0, 1, 3 }){
      object want = !admin ? Vd("NotAdmin") : !inLayer ? Vd("NotInLayer") : busy ? Vd("Busy") : others > 0 ? Vd("OthersInside") : Vd("Ok");
      Eq($"Decide 管理者={admin} 層の中={inLayer} 作り直し中={busy} ほか={others}", D(admin, inLayer, busy, others), want);
    }
    // 🔴 名指しの負の対照: 管理者でも、ほかの人がいれば断る（勝手なワープを起こさない＝D-04b）
    cases++; negatives++;
    if (!Equals(D(true, true, false, 1), Vd("OthersInside"))) Bad("管理者の頼みで、ほかの人がいる層を作り直そうとした");
    cases++; negatives++;
    if (!Equals(D(false, true, false, 0), Vd("NotAdmin"))) Bad("管理者でない人の頼みが通った");

    // ───────── 古い層がまだ作り直されない理由（作り直しは「作った日 < 今日」かつ中に誰もいないとき）
    string W(int others, int today, int day) => (string)wait.Invoke(null, new object[]{ others, today, day });
    void Has(string what, string got, string part){ cases++; if (got == null || !got.Contains(part)) Bad($"{what}: 「{part}」が無い（got {got}）"); }
    void Lacks(string what, string got, string part){ cases++; if (got != null && got.Contains(part)) Bad($"{what}: 「{part}」が出た（got {got}）"); }
    Has("WaitReason 中に2人", W(2, 10, 9), "2 人");
    Has("WaitReason 中に2人", W(2, 10, 9), "全員が出たら");
    Has("WaitReason 今日作った", W(0, 10, 10), "日が変わったら");
    Has("WaitReason 今日作った（今の日を出す）", W(0, 10, 10), "日10");
    Has("WaitReason 昨日作った・誰もいない", W(0, 10, 9), "次の見回り");
    Has("WaitReason 作った日なし", W(0, 10, -1), "次の見回り");
    // 中に人がいることが先（日が変わっていても、人がいれば待つ）
    Has("WaitReason 人がいるのが先", W(1, 10, 10), "全員が出たら");
    Lacks("WaitReason 人がいるのが先", W(1, 10, 10), "日が変わったら");

    // ───────── 1行目の書き方
    string L(string name, int layer, int day, int rooms, string s, string c, string st) =>
      (string)line.Invoke(null, new object[]{ name, layer, day, rooms, s, c, St(st) });
    string old = L("DG_SunkenCrypt", 2, 41, 93, "v0", "v1", "Old");
    Has("Line 古い版", old, "層2"); Has("Line 古い版", old, "日41に作った"); Has("Line 古い版", old, "部屋93");
    Has("Line 古い版", old, "版 v0"); Has("Line 古い版", old, "古い版"); Has("Line 古い版", old, "今は v1");
    string un = L("DG_ForestCrypt", 0, -1, 10, "", "v1", "Unstamped");
    Has("Line 印より前", un, "層の印なし"); Has("Line 印より前", un, "作った日なし");
    Has("Line 印より前", un, "版 なし"); Has("Line 印より前", un, "印より前に作った層");
    Lacks("Line 印より前（今の版を並べない）", un, "今は");
    string cur = L("DG_SunkenCrypt", 1, 41, 85, "v1", "v1", "Current");
    Has("Line 今の版", cur, "今の版"); Lacks("Line 今の版（今の版を並べない）", cur, "今は");

    // 言葉は値ごとに別（取り違えると「古い」を「今」と読む）
    var states = Enum.GetValues(stT).Cast<object>().Select(v => (string)sw.Invoke(null, new[]{ v })).ToList();
    cases++; if (states.Any(string.IsNullOrEmpty) || states.Distinct().Count() != states.Count) Bad($"StateWord が空か重なる: {string.Join("/", states)}");
    var verdicts = Enum.GetValues(vdT).Cast<object>().Select(v => (string)vw.Invoke(null, new[]{ v, (object)3 })).ToList();
    cases++; if (verdicts.Any(string.IsNullOrEmpty) || verdicts.Distinct().Count() != verdicts.Count) Bad($"VerdictWord が空か重なる: {string.Join("/", verdicts)}");
    Has("VerdictWord ほかの人の数を出す", (string)vw.Invoke(null, new object[]{ Vd("OthersInside"), 3 }), "3 人");

    // ───────── 中にいるほかの人の数（D-41・D-04b。期待値は「頼んだ人のほかに中に人がいれば断る」「人形も人として数える＝Refresh と同じ」から）
    //   箱は真ん中 (0,0,0)・大きさ 10（x・y・z とも -5〜+5）。境目に立つ人は中（作り直さない側に倒す）。
    var visT = everheim.GetType("Everheim.DeepDungeon+Visitor");
    var oth = core == null ? null : AccessTools.Method(core, "OthersInside");
    if (visT == null || oth == null) Bad("DeepDungeon.Visitor / DungeonGaugeCore.OthersInside が見つからない");
    else {
      var box = new UnityEngine.Bounds(UnityEngine.Vector3.zero, new UnityEngine.Vector3(10f, 10f, 10f));
      const long ME = 1001, A = 2002, B = 3003, Cx = 4004;
      object V(long uid, float x, float y, float z){
        object v = Activator.CreateInstance(visT, true);
        visT.GetField("m_uid").SetValue(v, uid);
        visT.GetField("m_refPos").SetValue(v, new UnityEngine.Vector3(x, y, z));
        return v;
      }
      int O(long req, object[] vs, UnityEngine.Vector3[] dummies = null){
        var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(visT));
        foreach (object v in vs) list.Add(v);
        return (int)oth.Invoke(null, new object[]{ req, list, dummies ?? new UnityEngine.Vector3[0], box });
      }
      // 🔴 名指しの負の対照①: 頼んだ人だけが中にいる → 0（自分を数えると、管理者が一人でも断られる）
      cases++; negatives++;
      int solo = O(ME, new[]{ V(ME, 0, 0, 0) });
      if (solo != 0) Bad($"OthersInside 頼んだ人だけ: got {solo} want 0（頼んだ人を自分で数えた）");
      // 🔴 名指しの負の対照②: ほかの人が1人中にいる → 1（数え落とすと、人のいる層を作り直してワープを起こす）
      cases++; negatives++;
      int one = O(ME, new[]{ V(ME, 0, 0, 0), V(A, 3, -2, 1) });
      if (one != 1) Bad($"OthersInside ほかの人が1人中: got {one} want 1（中の人を数え落とした）");
      Eq("OthersInside ほかの人は箱の外（横）", O(ME, new[]{ V(ME, 0, 0, 0), V(A, 30, 0, 0) }), 0);
      Eq("OthersInside ほかの人は箱の外（真上の地上）", O(ME, new[]{ V(ME, 0, 0, 0), V(A, 0, 40, 0) }), 0);
      Eq("OthersInside ほかの人は箱の外（境目のすぐ外）", O(ME, new[]{ V(ME, 0, 0, 0), V(A, 5.01f, 0, 0) }), 0);
      Eq("OthersInside ほかの人が境目ちょうど（中として数える）", O(ME, new[]{ V(ME, 0, 0, 0), V(A, 5f, 0, -5f) }), 1);
      Eq("OthersInside 中3人・外1人", O(ME, new[]{ V(ME, 0, 0, 0), V(A, 1, 1, 1), V(B, -4, 4, -4), V(Cx, 99, 0, 0), V(5005, 0, -1, 2) }), 3);
      Eq("OthersInside 頼んだ人が一覧に無い（ほかの人は全部数える）", O(ME, new[]{ V(A, 1, 1, 1), V(B, 2, 2, 2) }), 2);
      Eq("OthersInside 頼んだ人が箱の外にいても、中のほかの人は数える", O(ME, new[]{ V(ME, 50, 0, 0), V(A, 0, 0, 0) }), 1);
      Eq("OthersInside 一覧に空きがある（null は飛ばす）", O(ME, new object[]{ null, V(ME, 0, 0, 0), null, V(A, 0, 0, 0) }), 1);
      Eq("OthersInside 誰もいない", O(ME, new object[0]), 0);
      Eq("OthersInside 人形が中に1体（人として数える）", O(ME, new[]{ V(ME, 0, 0, 0) }, new[]{ new UnityEngine.Vector3(2, 0, 2) }), 1);
      Eq("OthersInside 人形は外", O(ME, new[]{ V(ME, 0, 0, 0) }, new[]{ new UnityEngine.Vector3(80, 0, 0) }), 0);
      Eq("OthersInside 人と人形", O(ME, new[]{ V(ME, 0, 0, 0), V(A, 1, 0, 0) }, new[]{ new UnityEngine.Vector3(-1, 0, 0), new UnityEngine.Vector3(70, 0, 0) }), 2);
      // 判断までつなぐ: 数えた人数をそのまま Decide に渡したとき、管理者でも人がいれば断る
      Eq("OthersInside→Decide 一人なら作り直す", D(true, true, false, O(ME, new[]{ V(ME, 0, 0, 0) })), Vd("Ok"));
      Eq("OthersInside→Decide ほかの人がいれば断る", D(true, true, false, O(ME, new[]{ V(ME, 0, 0, 0), V(A, -3, 3, 0) })), Vd("OthersInside"));
    }

    // ───────── API: 必ずこの関数を通る（IL を読む）
    var ddT = everheim.GetType("Everheim.DeepDungeon");
    var gT = everheim.GetType("Everheim.DungeonGauge");
    bool Calls(Type t, string method, Type calleeType, string callee){
      var m = AccessTools.Method(t, method);
      if (m == null){ Bad($"{t?.Name}.{method} が見つからない"); return false; }
      return PatchProcessor.GetOriginalInstructions(m).Any(c =>
        (c.opcode == OpCodes.Call || c.opcode == OpCodes.Callvirt) && c.operand is MethodInfo mi && mi.Name == callee && mi.DeclaringType == calleeType);
    }
    if (ddT == null || gT == null) Bad("DeepDungeon / DungeonGauge が見つからない");
    else {
      cases++; negatives++;
      if (!Calls(ddT, "AfterGenerate", gT, "Stamp")) Bad("DeepDungeon.AfterGenerate が DungeonGauge.Stamp を呼んでいない（作った層に版が刻まれない）");
      cases++;
      if (!Calls(ddT, "Refresh", ddT, "Rebuild")) Bad("DeepDungeon.Refresh が Rebuild を通っていない（1日ごとの作り直しと命令の道が分かれた）");
      cases++;
      if (!Calls(gT, "Rebuild", ddT, "Rebuild")) Bad("命令の作り直しが DeepDungeon.Rebuild を通っていない");
      cases++;
      if (!Calls(gT, "Rebuild", core, "Decide")) Bad("命令の作り直しが DungeonGaugeCore.Decide を通っていない（管理者とほかの人の確かめを飛ばす）");
      cases++; negatives++;
      if (!Calls(gT, "Rebuild", core, "OthersInside")) Bad("命令の作り直しが DungeonGaugeCore.OthersInside で人を数えていない（試した数え方と別の数え方が本番で走る）");
      cases++;
      if (!Calls(gT, "Info", core, "Judge")) Bad("命令の表示が DungeonGaugeCore.Judge を通っていない");
    }

    if (bad == 0 && negatives >= 4) pass++; else fail++;
    System.Console.WriteLine((bad == 0 && negatives >= 4 ? "PASS " : "FAIL ")
      + $"DungeonGauge 層の版の印・最新か・作り直しを通すか・まだ作り直されない理由・必ず通る関数: {cases} 通り・食い違い {bad}（負の対照 {negatives} 件）");
  }
}
