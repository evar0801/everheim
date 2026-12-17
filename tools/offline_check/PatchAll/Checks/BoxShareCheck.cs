// 値の試験 BoxShareCheck（ロジックテスト・2026-12-05）
// 友人「他の人がインベントリ,チェスト,クラフト,建築画面を開いているともう一人の人が何も出来なくなる(チェストとの同期が1人にしかかかってない状態)」
// 友人「インベントリからチェストへの一括収納で、チェストに入ってないものは対象外にしてほしい」
// 呼ぶのは Everheim.BoxRules（Counts・Grant・ShouldAsk・StackInto）だけ。本物の Container・RPC は呼ばない（受け渡しの往復は下の模型で回す）。
// 期待値はバニラの定義（Container.RPC_RequestOpen: 開いている人がいれば断る・鍵が合わなければ断る）と友人の言葉から手で書いた。
using System; using System.Collections.Generic; using System.Linq; using System.Reflection; using HarmonyLib;
static partial class ValueCheck {
  sealed class BsBox { public int Owner; public int OpenBy; public int Wood; public bool Held; }   // 0=だれでもない 1=A 2=B

  static void BoxShareCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.BoxRules");
    var counts = t == null ? null : AccessTools.Method(t, "Counts");
    var grant = t == null ? null : AccessTools.Method(t, "Grant");
    var ask = t == null ? null : AccessTools.Method(t, "ShouldAsk");
    var into = t == null ? null : AccessTools.Method(t, "StackInto");
    if (counts == null || grant == null || ask == null || into == null){ fail++; System.Console.WriteLine("FAIL BoxShare: BoxRules の関数が見つからない"); return; }
    Func<bool,bool,bool,bool,bool> Counts = (e,o,own,c) => (bool)counts.Invoke(null, new object[]{ e, o, own, c });
    Func<bool,bool,bool,bool,bool,bool> Grant = (oh,iu,w,h,a) => (bool)grant.Invoke(null, new object[]{ oh, iu, w, h, a });
    Func<bool,bool,bool,bool,bool> Ask = (i,own,o,has) => (bool)ask.Invoke(null, new object[]{ i, own, o, has });
    Func<bool,bool,bool,bool,bool> Into = (same,grp,gOn,only) => (bool)into.Invoke(null, new object[]{ same, grp, gOn, only });

    // ① 1つずつの表（全部の組み合わせ・期待は手で書いた式）
    int cases = 0, bad = 0;
    foreach (bool a in new[]{false,true}) foreach (bool b in new[]{false,true}) foreach (bool c in new[]{false,true}) foreach (bool d in new[]{false,true}){
      cases++;
      if (Counts(a,b,c,d) != (a && !b && (!d || c))) bad++;                 // 表示は持ち主を問わない・作る置くの直前は自分の箱だけ
      if (Ask(a,b,c,d) != (a && !b && !c && d)) bad++;                     // 頼むのは使うときだけ
      if (Into(a,b,c,d) != (a || (!d && c && b))) bad++;                   // 開いた箱へは同じ品だけ
      foreach (bool e in new[]{false,true}) if (Grant(a,b,c,d,e) != (e && !a && !b && !c && !d)) bad++;
    }
    bool ok1 = bad == 0; if (ok1) pass++; else fail++;
    System.Console.WriteLine((ok1 ? "PASS " : "FAIL ") + $"BoxShare 判断の表: {cases} 組・食い違い {bad}");

    // ② 2人の場面を回す（A が画面を開いている間に、B が作る・建てる）
    //   箱4つ（木 10 ずつ・計 40）。A の画面 × A が作るを押した直後か × 初めの持ち主 × B のすること。
    //   期待: B の表示の数＝A が開いている箱を除いた木の数／B が作るを押した後に使える数＝それから「A が作るを押して押さえている箱」を除いた数／
    //         どの場面でも、自分が持ち主でない箱は「作る直前の数」に入らない（ただで作れない）・開いている箱は渡らない。
    string[] screens = { "none", "inventory", "chest", "craft", "build" };
    int[][] owners = { new[]{1,1,1,1}, new[]{0,0,0,0}, new[]{1,0,2,1} };
    int scen = 0, sbad = 0, oldStuck = 0;
    foreach (var scr in screens) foreach (bool aActing in new[]{false,true}) foreach (var own in owners) foreach (var bAct in new[]{"craft","build"}){
      scen++;
      for (int model = 0; model < 2; model++){          // 0=今の判断 1=直す前の形（画面を開いている間ずっと押さえ、表示のために頼む）
        var boxes = Enumerable.Range(0, 4).Select(i => new BsBox{ Owner = own[i], Wood = 10 }).ToList();
        bool aGui = scr != "none" && scr != "build";
        if (scr == "chest"){ boxes[0].OpenBy = 1; boxes[0].Owner = 1; }    // バニラ: 開いた人が持ち主
        // A の端末: 表示のために頼むか（直す前は画面を開くと全部頼み、受け取る）・押さえるか
        foreach (var x in boxes){
          bool openedByOther = x.OpenBy != 0 && x.OpenBy != 1;
          bool aAsks = model == 1 ? (aGui || scr == "build") && x.Owner != 1 && !openedByOther : Ask(aActing, x.Owner == 1, openedByOther, x.Wood > 0);
          if (aAsks && x.Owner != 1){
            bool g = x.Owner == 0 || Grant(x.OpenBy == x.Owner && x.OpenBy != 0, false, false, false, true);
            if (g) x.Owner = 1;
          }
          if (x.Owner == 1) x.Held = model == 1 ? aGui : aActing;
        }
        // B の表示の数
        int shown = 0;
        foreach (var x in boxes){
          bool openedByOther = x.OpenBy != 0 && x.OpenBy != 2;
          bool c = model == 1 ? (x.Owner == 2 && !openedByOther) : Counts(true, openedByOther, x.Owner == 2, false);
          if (c) shown += x.Wood;
        }
        // B が作る・置くを押す: 頼む → 持ち主（A）が応じるか → 受け取った箱だけ作る直前の数に入る
        foreach (var x in boxes){
          bool openedByOther = x.OpenBy != 0 && x.OpenBy != 2;
          if (!Ask(true, x.Owner == 2, openedByOther, x.Wood > 0)) continue;
          if (x.Owner == 0){ x.Owner = 2; continue; }
          bool openedHere = x.OpenBy == x.Owner;
          bool held = x.Held;
          bool g = model == 1 ? (!openedHere && !held) : Grant(openedHere, false, false, held, true);
          if (g) x.Owner = 2;
        }
        int commit = 0, freeCount = 0;
        foreach (var x in boxes){
          bool openedByOther = x.OpenBy != 0 && x.OpenBy != 2;
          if (Counts(true, openedByOther, x.Owner == 2, true)) commit += x.Wood;
          if (x.Owner != 2 && Counts(true, openedByOther, false, true)) freeCount++;
        }
        int wantShown = scr == "chest" ? 30 : 40;
        int wantCommit = aActing ? boxes.Count(x => x.Owner == 2) * 10 : wantShown;
        if (model == 0){
          bool bad2 = shown != wantShown || commit != wantCommit || freeCount != 0;
          if (!aActing && commit != wantShown) bad2 = true;
          if (boxes.Any(x => x.OpenBy == 1 && x.Owner == 2)) bad2 = true;   // 開いている箱が渡った
          if (bad2){ sbad++; if (sbad <= 5) System.Console.WriteLine($"  NG BoxShare 場面 {scr} 作る直後={aActing} 持ち主={string.Join("",own)} B={bAct}: 表示 {shown}/{wantShown} 作る直前 {commit}/{wantCommit} ただ {freeCount}"); }
        } else if (aGui && !aActing && (shown == 0 || commit == 0)) oldStuck++;     // 直す前は B が何もできない
      }
    }
    bool ok2 = sbad == 0 && oldStuck > 0; if (ok2) pass++; else fail++;
    System.Console.WriteLine((ok2 ? "PASS " : "FAIL ") + $"BoxShare 2人の場面: {scen} 場面・食い違い {sbad}（直す前の形なら B が何もできない {oldStuck} 場面）");

    // ③ 一括収納: 開いている箱へは、箱に無い品を入れない（負の対照: 近くの箱へ送るときは仲間の箱へ回す）
    int sb = 0, neg = 0, sc = 0;
    foreach (bool same in new[]{false,true}) foreach (bool grp in new[]{false,true}) foreach (bool gOn in new[]{false,true}){
      sc++;
      if (Into(same, grp, gOn, true) != same) sb++;
      if (!same && Into(same, grp, gOn, false)) neg++;
    }
    bool ok3 = sb == 0 && neg > 0; if (ok3) pass++; else fail++;
    System.Console.WriteLine((ok3 ? "PASS " : "FAIL ") + $"BoxShare 開いた箱へ送るのは箱にある品だけ: {sc} 組・食い違い {sb}（近くの箱へ送るなら仲間の箱へ回す {neg} 組）");
  }
}
