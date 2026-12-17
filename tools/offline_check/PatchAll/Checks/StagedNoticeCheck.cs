// 値の試験 StagedNoticeCheck（置いた版がたまっている知らせ・2026-12-05。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.Linq; using System.Reflection;
static partial class ValueCheck {
  // 仕様（作者「たまっていないのにたまっている表記を出さないようにしたい」）:
  //  たまっている＝ staged と released が読めて、違い、staged が版の名前の形で、そのフォルダがある。それ以外は黙る。
  //  知らせる時＝ たまり始め（全員）・間隔ごと（全員）・入って10秒（その人だけ）・知らせていた版が released になった直後に1回「入りました」。
  static void StagedNoticeCheck(Assembly everheim){
    const BindingFlags S = BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    const BindingFlags I = BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    var tCore = everheim.GetType("Everheim.StagedNoticeCore");
    var tN = everheim.GetType("Everheim.StagedNotifier");
    var tInfo = everheim.GetType("Everheim.StagedInfo");
    var mJudge = tCore?.GetMethod("Judge", S);
    var mStep = tN?.GetMethod("Step", I);
    var tSay = tN?.GetNestedType("Say", S);
    if (mJudge == null || mStep == null || tSay == null || tInfo == null){ fail++; System.Console.WriteLine("FAIL StagedNotice: Judge / Step / Say / StagedInfo が見つからない"); return; }
    int cases = 0, bad = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  StagedNotice {what}: got {got} want {want}"); } }
    string Kind(object info) => tInfo.GetField("Kind").GetValue(info).ToString();
    int Count(object info) => (int)tInfo.GetField("Count").GetValue(info);

    const string A = "20261205-232430-98969a68", B = "20261130-213448-9d794e69", C2 = "20261206-010203-abcdef01";
    // ── 判定: staged × released × フォルダ × items の全通り（期待は仕様から手で書いた）
    var stagedVals = new string[]{ null, "", "  \n", A, A + "\n", "﻿" + A, "../../evil", "garbage" };
    var releasedVals = new string[]{ null, "", B, A, A + "\r\n" };
    int pendingSeen = 0;
    foreach (var st in stagedVals) foreach (var rl in releasedVals) foreach (bool folder in new[]{ false, true }) foreach (var items in new string[]{ null, "", "P-348,P-349,P-350,P-351,P-352,P-353,P-354", "P-1,P-1,x" }){
      object info = mJudge.Invoke(null, new object[]{ st, rl, (Func<string,bool>)(v => folder), (Func<string,string>)(v => items) });
      string s = st?.Trim().TrimStart('﻿').Trim(); if (s == "") s = null;
      string r = rl?.Trim(); if (r == "") r = null;
      string want;
      if (s == null || r == null || s == r) want = "None";
      else if (s != A) want = "Orphan";           // 版の名前の形でない
      else if (!folder) want = "Orphan";
      else want = "Pending";
      Eq($"判定 staged={st?.Replace("\n","\\n")} released={rl?.Replace("\r\n","\\r\\n")} folder={folder}", Kind(info), want);
      if (want == "Pending"){
        pendingSeen++;
        int wc = items == null || items == "" ? 0 : items.StartsWith("P-348") ? 7 : 1;
        Eq($"件数 items={items}", Count(info), wc);
      }
    }
    Eq("判定 たまっている組が表に含まれる（飾りでない）", pendingSeen > 0, true);
    // 名指しの負の対照
    object J(string st, string rl, bool folder) => mJudge.Invoke(null, new object[]{ st, rl, (Func<string,bool>)(v => folder), (Func<string,string>)(v => null) });
    Eq("負の対照 released.txt が無い（初回）は黙る", Kind(J(A, null, true)), "None");
    Eq("負の対照 staged.txt が無いは黙る", Kind(J(null, B, true)), "None");
    Eq("負の対照 出た（同じ版）は黙る", Kind(J(A, A, true)), "None");
    Eq("負の対照 フォルダが無いのに staged.txt だけ残っている", Kind(J(A, B, false)), "Orphan");
    Eq("たまっている（今の本番の形）", Kind(J(A, B, true)), "Pending");
    object JT(Func<string,bool> f) => mJudge.Invoke(null, new object[]{ A, B, f, (Func<string,string>)(v => throw new System.IO.IOException("x")) });
    Eq("負の対照 フォルダを見る所が例外なら黙る", Kind(JT(v => throw new System.IO.IOException("x"))), "Orphan");
    Eq("items が例外でも、たまってはいる（件数 0）", Count(JT(v => true)), 0);
    string vAsked = null;
    mJudge.Invoke(null, new object[]{ A + " \n", B, (Func<string,bool>)(v => { vAsked = v; return true; }), (Func<string,string>)(v => null) });
    Eq("フォルダは空白を落とした版の名前で見る", vAsked, A);
    var mShort = tCore.GetMethod("Short", S);
    Eq("版の短い名前", mShort.Invoke(null, new object[]{ A }), "1205-2324");
    var mPT = tCore.GetMethod("PendingText", S);
    Eq("知らせの文", mPT.Invoke(null, new object[]{ J2(A, B) }), "更新が待っています: 版 1205-2324（7件）。全員が抜けると入ります");
    object J2(string st, string rl) => mJudge.Invoke(null, new object[]{ st, rl, (Func<string,bool>)(v => true), (Func<string,string>)(v => "P-348,P-349,P-350,P-351,P-352,P-353,P-354") });

    // ── いつ知らせるか（時刻を外から進める）
    object n = Activator.CreateInstance(tN, true);
    const double IV = 600;
    var log = new List<string>();
    List<string> Step(object info, double now, params long[] peers){
      var says = (System.Collections.IList)mStep.Invoke(n, new object[]{ info, now, new List<long>(peers), IV });
      var o = new List<string>();
      foreach (var s in says){ long to = (long)tSay.GetField("To").GetValue(s); string t = (string)tSay.GetField("Text").GetValue(s);
        o.Add((to == 0 ? "all" : "p" + to) + ":" + (t.StartsWith("更新が待って") ? "wait" : t.StartsWith("更新が入り") ? "done" : "?") + (t.Contains("1205-2324") ? "A" : t.Contains("1206-0102") ? "C" : "")); }
      return o;
    }
    string L(List<string> x) => string.Join(",", x);
    object none = J(B, B, true), pend = J2(A, B), orphan = J(A, B, false), pendC = J2(C2, B);
    object appliedA = J2(A, A), unread = J(null, null, true);
    Eq("たまっていない間は何も出さない", L(Step(none, 0, 1)) + L(Step(none, 700, 1, 2)), "");
    Eq("負の対照 フォルダが無い間は何も出さない（時間がたっても）", L(Step(orphan, 800, 1)) + L(Step(orphan, 2000, 1)), "");
    Eq("たまり始め → 全員へ1回", L(Step(pend, 1000, 1)), "all:waitA");
    Eq("たまり始めの直後は繰り返さない", L(Step(pend, 1005, 1)), "");
    Eq("入った人は10秒たつまで待つ", L(Step(pend, 1010, 1, 2)), "");
    Eq("入った人へ10秒で1回だけ", L(Step(pend, 1020, 1, 2)), "p2:waitA");
    Eq("同じ人へ2回目は出さない", L(Step(pend, 1030, 1, 2)), "");
    Eq("負の対照 一時的に読めない間は黙る（入りましたも言わない）", L(Step(unread, 1100, 1, 2)), "");
    Eq("読めるようになっても同じ版なら『始め』を言い直さない", L(Step(pend, 1105, 1, 2)), "");
    Eq("負の対照 間隔の手前では出さない", L(Step(pend, 1599, 1, 2)), "");
    Eq("間隔ごとに全員へ", L(Step(pend, 1600, 1, 2)), "all:waitA");
    Eq("抜けて入り直した人にはまた出す", L(Step(pend, 1610, 1)) + "|" + L(Step(pend, 1611, 1, 2)) + "|" + L(Step(pend, 1625, 1, 2)), "|" + "|p2:waitA");
    Eq("別の版がたまったら、その版で『始め』", L(Step(pendC, 1700, 1, 2)), "all:waitC");
    Eq("負の対照 古い版 A が released になっても C を知らせていたら『入りました』は言わない", L(Step(appliedA, 1710, 1, 2)), "");
    object appliedC = J2(C2, C2);
    Eq("知らせていた版が出たら1回だけ『入りました』", L(Step(appliedC, 1720, 1, 2)), "all:doneC");
    Eq("『入りました』の後は黙る", L(Step(appliedC, 1730, 1, 2)) + L(Step(appliedC, 3000, 1, 2)), "");
    Eq("その後に入った人にも何も出さない", L(Step(appliedC, 3020, 1, 2, 3)), "");
    // 起動したての状態でたまっていた（サーバーの再起動の後）: 始めを1回・その後は間隔で
    n = Activator.CreateInstance(tN, true);
    Eq("起動したてで既にたまっている → 1回", L(Step(pend, 5, 7)), "all:waitA");
    // 起動したてで既に出ていた → 何も言わない（『入りました』の誤報を出さない）
    n = Activator.CreateInstance(tN, true);
    Eq("負の対照 起動したてで出ている版には『入りました』を言わない", L(Step(appliedA, 5, 7)), "");

    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"StagedNotice たまっている版の判定と知らせる時（負の対照つき）: {cases} 通り・食い違い {bad}");
  }
}
