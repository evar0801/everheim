// 値の試験 DungeonLogicCheck（2026-12-06）: ダンジョンの判断の関数のうち、どの試験にも入っていなかった物をまとめて覆う。
// 覆う物: DeepChestGrades.Pick（箱の段の表）・DeepCircle.Sector（扇の向きの番号）・DeepDungeon.Row / RollStars（階層ごとの星）
//         ・DeepLayout.OvershootCap / UpLanding / EntranceGap（層の並びの数）・DeepEdge.TierOf / Spec / Unlocked（端の口の段と鍵）。
// 🔴 期待値は実装の出力を写していない。出どころは次の3つだけ:
//   ①cfg の説明文（「層:段。その層から上はその段」「`|` で 1層,2層,…・行が足りない層は最後の行」ほか）
//   ②要件 docs/design/dungeon_design.md §V の星の表（1層 70/25/5・2〜3層 50/35/13/2・4〜6層 49/20/20/10/1・10層〜 0/30/35/25/10・星0 は 0%）
//   ③図形の定義（Unity の +Y 回りの符号つき角。+Z を +90° 回すと +X）
// 負の対照: 表の並びを入れ替えると答えが変わる組を、Pick と TierOf に1件ずつ名指しで置く（並び順が効いている証拠）。
using System; using System.Collections.Generic; using System.Linq; using System.Reflection;
using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  static void DungeonLogicCheck(Assembly everheim){
    int cases = 0, bad = 0, negatives = 0;
    void Bad(string what){ bad++; System.Console.WriteLine("  DungeonLogic " + what); }
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)) Bad($"{what}: got {got} want {want}"); }
    void EqF(string what, float got, float want){ cases++; if (Math.Abs(got - want) > 0.001f) Bad($"{what}: got {got} want {want}"); }

    // ───────── ① DeepChestGrades.Pick（箱の段の表。cfg「層:段。その層から上はその段」・段は 1〜5 に収める）
    var gradesT = everheim.GetType("Everheim.DeepChestGrades");
    var pick = gradesT == null ? null : AccessTools.Method(gradesT, "Pick");
    if (pick == null) Bad("DeepChestGrades.Pick が見つからない");
    else {
      int P(string table, int layer) => (int)pick.Invoke(null, new object[]{ table, layer });
      // 既定の普通の部屋 "1:1,2:2,4:3"（P-214 の状態のメモ: 層1=段1・層2〜3=段2・層4〜=段3）
      Eq("Pick 普通 層1", P("1:1,2:2,4:3", 1), 1);
      Eq("Pick 普通 層2", P("1:1,2:2,4:3", 2), 2);
      Eq("Pick 普通 層3", P("1:1,2:2,4:3", 3), 2);
      Eq("Pick 普通 層4", P("1:1,2:2,4:3", 4), 3);
      Eq("Pick 普通 層9", P("1:1,2:2,4:3", 9), 3);
      // 既定のレアな部屋 "1:4,5:5"（層1〜4=段4・層5〜=段5）
      Eq("Pick レア 層1", P("1:4,5:5", 1), 4);
      Eq("Pick レア 層4", P("1:4,5:5", 4), 4);
      Eq("Pick レア 層5", P("1:4,5:5", 5), 5);
      Eq("Pick レア 層12", P("1:4,5:5", 12), 5);
      // 表に当たる行が無いとき（層0・空・null・壊れた行だけ）は、段の下限 1
      Eq("Pick 層0", P("1:1,2:2,4:3", 0), 1);
      Eq("Pick 空の表", P("", 3), 1);
      Eq("Pick null の表", P(null, 3), 1);
      Eq("Pick 壊れた行だけ", P("xx,1,:,=3", 3), 1);
      // 壊れた行は飛ばし、読める行だけ使う
      Eq("Pick 壊れた行を飛ばす 層2", P("1:1,2:yy,3:3", 2), 1);
      Eq("Pick 壊れた行を飛ばす 層3", P("1:1,2:yy,3:3", 3), 3);
      // 段が範囲の外なら 1〜5 に収める
      Eq("Pick 段9 は 5 に収まる", P("1:9", 2), 5);
      Eq("Pick 段-3 は 1 に収まる", P("1:-3", 2), 1);
      // 表の並びに依らない（同じ中身を並べ替えても同じ）
      Eq("Pick 並べ替えても同じ 層3", P("4:3,1:1,2:2", 3), 2);
      Eq("Pick 並べ替えても同じ 層4", P("4:3,1:1,2:2", 4), 3);
      // 空白が入っていても読める
      Eq("Pick 空白つき", P(" 1 : 1 , 2 : 2 ", 2), 2);
      // 🔴 負の対照: 同じ層が2行あるときは、先に書いた方が勝つ（後から上書きできない＝書き方の約束）
      cases++; negatives++;
      if (P("2:2,2:9", 5) != 2) Bad("Pick 同じ層が2行: 先の行が勝つはず（got " + P("2:2,2:9", 5) + "）");
      if (P("2:9,2:2", 5) != 5) { bad++; System.Console.WriteLine("  DungeonLogic Pick 負の対照が空振り: 並びを入れ替えても答えが変わらない"); }
    }

    // ───────── ② DeepCircle.Sector（入口の向きを 0 として時計回りに n 等分した番号）
    var circleT = everheim.GetType("Everheim.DeepCircle_GetOpenConnection");
    var sector = circleT == null ? null : AccessTools.Method(circleT, "Sector");
    if (sector == null) Bad("DeepCircle.Sector が見つからない");
    else {
      var fwd = new UnityEngine.Vector3(0, 0, 1);
      int S(UnityEngine.Vector3 d, int n) => (int)sector.Invoke(null, new object[]{ d, fwd, n });
      // 向きを角度から作る（+Z から +Y 回りに a 度。+Z を +90° 回すと +X）
      UnityEngine.Vector3 At(float a){ double r = a * Math.PI / 180.0; return new UnityEngine.Vector3((float)Math.Sin(r), 0f, (float)Math.Cos(r)); }
      Eq("Sector 入口の向き", S(new UnityEngine.Vector3(0,0,1), 4), 0);
      Eq("Sector 右（+X・90°）", S(new UnityEngine.Vector3(1,0,0), 4), 1);
      Eq("Sector 後ろ（-Z・180°）", S(new UnityEngine.Vector3(0,0,-1), 4), 2);
      Eq("Sector 左（-X・270°）", S(new UnityEngine.Vector3(-1,0,0), 4), 3);
      Eq("Sector 向きが無い", S(UnityEngine.Vector3.zero, 4), 0);
      Eq("Sector 真上だけ（水平成分が無い）", S(new UnityEngine.Vector3(0,5,0), 4), 0);
      Eq("Sector 高さは無視する", S(new UnityEngine.Vector3(1,99,0), 4), 1);
      Eq("Sector 45°（境目の手前）", S(At(45), 4), 0);
      Eq("Sector 89.9°", S(At(89.9f), 4), 0);
      Eq("Sector 90.1°", S(At(90.1f), 4), 1);
      Eq("Sector 135°", S(At(135), 4), 1);
      Eq("Sector 359.9°", S(At(359.9f), 4), 3);
      // 3等分（120°ずつ）
      Eq("Sector 3等分 0°", S(At(0), 3), 0);
      Eq("Sector 3等分 119°", S(At(119), 3), 0);
      Eq("Sector 3等分 121°", S(At(121), 3), 1);
      Eq("Sector 3等分 180°", S(At(180), 3), 1);
      Eq("Sector 3等分 241°", S(At(241), 3), 2);
      // 1等分なら必ず 0（n-1 に収まる）
      Eq("Sector 1等分", S(At(200), 1), 0);
      // 入口の向きが別でも、入口を 0 として数える
      cases++;
      int got = (int)sector.Invoke(null, new object[]{ new UnityEngine.Vector3(0,0,-1), new UnityEngine.Vector3(1,0,0), 4 });
      if (got != 1) Bad($"Sector 入口が +X・向きが -Z: got {got} want 1");
    }

    // ───────── ③ DeepDungeon.Row / RollStars（階層ごとの星。要件 §V の表）
    var ddT = everheim.GetType("Everheim.DeepDungeon");
    var cfgT = everheim.GetType("Everheim.DeepDungeonConfig");
    var row = ddT == null ? null : AccessTools.Method(ddT, "Row");
    var roll = ddT == null ? null : AccessTools.Method(ddT, "RollStars");
    var starE = cfgT?.GetField("StarTable")?.GetValue(null) as ConfigEntry<string>;
    if (row == null || roll == null || starE == null) Bad("DeepDungeon.Row / RollStars / StarTable が見つからない");
    else {
      string keep = starE.Value;
      try {
        starE.Value = (string)cfgT.GetField("DefaultTable").GetValue(null);
        float[] R(int layer) => (float[])row.Invoke(null, new object[]{ layer });
        void EqRow(int layer, float[] want){
          cases++;
          float[] g = R(layer);
          if (g.Length != want.Length || g.Where((v,i) => Math.Abs(v - want[i]) > 0.001f).Any())
            Bad($"Row 層{layer}: got [{string.Join(",", g)}] want [{string.Join(",", want)}]");
        }
        // 要件 §V の表（作者の案: 4〜6層が 49/20/20/10/1）
        EqRow(1,  new[]{ 70f, 25f, 5f, 0f, 0f });
        EqRow(2,  new[]{ 50f, 35f, 13f, 2f, 0f });
        EqRow(3,  new[]{ 50f, 35f, 13f, 2f, 0f });
        EqRow(4,  new[]{ 49f, 20f, 20f, 10f, 1f });
        EqRow(6,  new[]{ 49f, 20f, 20f, 10f, 1f });
        EqRow(7,  new[]{ 20f, 30f, 30f, 15f, 5f });
        EqRow(10, new[]{ 0f, 30f, 35f, 25f, 10f });
        // 行が足りない層は最後の行（cfg の説明）
        EqRow(11, new[]{ 0f, 30f, 35f, 25f, 10f });
        EqRow(99, new[]{ 0f, 30f, 35f, 25f, 10f });
        // 層0（仕様に無い入力）は1行目へ落ちる
        EqRow(0,  new[]{ 70f, 25f, 5f, 0f, 0f });
        // 要件「中の敵は星付きが基本・星0 は 0%」→ どの層でも合計が 100
        for (int layer = 1; layer <= 12; layer++){
          cases++;
          float sum = R(layer).Sum();
          if (Math.Abs(sum - 100f) > 0.001f) Bad($"Row 層{layer} の合計が {sum}（星0 が {100f - sum}% 出る。要件は 0%）");
        }
        // 壊れた行の数は 0 として読む（cfg を手で書き換えても落ちない）
        starE.Value = "70,xx,5|,|10";
        cases++;
        float[] broken = R(1);
        if (broken.Length != 3 || Math.Abs(broken[0] - 70f) > 0.001f || Math.Abs(broken[1]) > 0.001f || Math.Abs(broken[2] - 5f) > 0.001f)
          Bad($"Row 壊れた行: got [{string.Join(",", broken)}] want [70,0,5]");
        // RollStars: 代役の UnityEngine.Random は 0 を返すので、確率が 0 でない最初の星になる
        starE.Value = "70,25,5,0,0|0,30,35,25,10|0,0,0,0,0";
        Eq("RollStars 層1（70% が星1）", (int)roll.Invoke(null, new object[]{ 1 }), 1);
        Eq("RollStars 層2（星1 が 0%）", (int)roll.Invoke(null, new object[]{ 2 }), 2);
        cases++; negatives++;
        int z = (int)roll.Invoke(null, new object[]{ 3 });
        if (z != 0) Bad($"RollStars 行が全部 0 のとき: got {z} want 0（星0）");
      } finally { starE.Value = keep; }
    }

    // ───────── ④ DeepLayout の層の並びの数（図形と「近づくと移る距離」の定義から）
    var dlT = everheim.GetType("Everheim.DeepLayout");
    var over = dlT == null ? null : AccessTools.Method(dlT, "OvershootCap");
    var upl = dlT == null ? null : AccessTools.Method(dlT, "UpLanding");
    var egap = dlT == null ? null : AccessTools.Method(dlT, "EntranceGap");
    if (over == null || upl == null || egap == null) Bad("DeepLayout.OvershootCap / UpLanding / EntranceGap が見つからない");
    else {
      // 狙いの 1.25 倍・切り上げ・下限は狙い 1 ぶん
      Eq("OvershootCap 狙い0", (int)over.Invoke(null, new object[]{ 0 }), 2);
      Eq("OvershootCap 狙い-7", (int)over.Invoke(null, new object[]{ -7 }), 2);
      Eq("OvershootCap 狙い1", (int)over.Invoke(null, new object[]{ 1 }), 2);
      Eq("OvershootCap 狙い4", (int)over.Invoke(null, new object[]{ 4 }), 5);
      Eq("OvershootCap 狙い8", (int)over.Invoke(null, new object[]{ 8 }), 10);
      Eq("OvershootCap 狙い85（要件 R1 の1層目）", (int)over.Invoke(null, new object[]{ 85 }), 107);
      Eq("OvershootCap 狙い150（要件 R1 の上限）", (int)over.Invoke(null, new object[]{ 150 }), 188);
      // 普通の部屋を止める数＝止める数 − 特別な部屋（止めた後に足すので、足しても止める数を超えない）
      var stopAt = AccessTools.Method(dlT, "StopAt");
      if (stopAt == null) Bad("DeepLayout.StopAt が見つからない");
      else {
        int SA(int t, int sp) => (int)stopAt.Invoke(null, new object[]{ t, sp });
        Eq("StopAt 狙い85・特別0", SA(85, 0), 107);
        Eq("StopAt 狙い85・特別1", SA(85, 1), 106);
        Eq("StopAt 狙い85・特別3", SA(85, 3), 104);
        Eq("StopAt 狙い95・特別2", SA(95, 2), 117);
        Eq("StopAt 狙い1・特別3（下限1）", SA(1, 3), 1);
        Eq("StopAt 特別が負", SA(85, -2), 107);
        // 🔴 名指しの負の対照: 止めた数＋特別な部屋が止める数を超える（直す前の形＝OvershootCap だけで止めた・108/109/121 部屋）
        foreach (int t in new[]{ 85, 95, 105, 125, 150 }) for (int sp = 0; sp <= 3; sp++) {
          cases++;
          if (SA(t, sp) + sp > (int)over.Invoke(null, new object[]{ t })) Bad($"StopAt 狙い{t}・特別{sp}: 止めて足すと {SA(t, sp) + sp} 部屋で止める数を超える");
        }
        negatives++;
        // 特別な部屋の数＝層の主・休憩・水のうち置くと決めた物（PlaceSpecials が足す3種と同じ）
        var planT = dlT.GetNestedType("Plan", BindingFlags.NonPublic | BindingFlags.Public);
        if (planT == null) Bad("DeepLayout.Plan が見つからない");
        else foreach (bool wb in new[]{ false, true }) foreach (bool wr in new[]{ false, true }) foreach (bool ww in new[]{ false, true }) {
          object pl = Activator.CreateInstance(planT, true);
          planT.GetField("WantBoss").SetValue(pl, wb); planT.GetField("WantRest").SetValue(pl, wr); planT.GetField("WantWater").SetValue(pl, ww);
          Eq($"Plan.Specials 主{wb}・休{wr}・水{ww}", (int)planT.GetProperty("Specials").GetValue(pl), (wb ? 1 : 0) + (wr ? 1 : 0) + (ww ? 1 : 0));
        }
        // 差し込みが試した関数で止めているか（OvershootCap だけで止めると、試した数え方と別の数え方が本番で走る）
        var crT = everheim.GetType("Everheim.DeepLayout_CheckRequiredRooms");
        var post = crT == null ? null : AccessTools.Method(crT, "Postfix");
        cases++;
        if (post == null) Bad("DeepLayout_CheckRequiredRooms.Postfix が見つからない");
        else if (!PatchProcessor.GetOriginalInstructions(post).Any(c =>
                   (c.opcode == System.Reflection.Emit.OpCodes.Call) && c.operand is MethodInfo mi && mi.Name == "StopAt" && mi.DeclaringType == dlT))
          Bad("必須の部屋の打ち切りが DeepLayout.StopAt で止めていない（特別な部屋の分だけ止める数を超える）");
      }
      // 上り階段の着く所は、近づくと移る距離の外へ 2m（下限 4.5m）
      EqF("UpLanding 距離0", (float)upl.Invoke(null, new object[]{ 0f }), 4.5f);
      EqF("UpLanding 距離2.5（既定）", (float)upl.Invoke(null, new object[]{ 2.5f }), 4.5f);
      EqF("UpLanding 距離3", (float)upl.Invoke(null, new object[]{ 3f }), 5f);
      EqF("UpLanding 距離10", (float)upl.Invoke(null, new object[]{ 10f }), 12f);
      // 入口の目印の間は、近づくと移る距離＋2.5m 以上（作り直しで移す先のずれ 1.2m を越える）
      EqF("EntranceGap 目印3・距離2.5", (float)egap.Invoke(null, new object[]{ 3f, 2.5f }), 5f);
      EqF("EntranceGap 目印8・距離2.5", (float)egap.Invoke(null, new object[]{ 8f, 2.5f }), 8f);
      EqF("EntranceGap 両方0", (float)egap.Invoke(null, new object[]{ 0f, 0f }), 2.5f);
      // 🔴 2つは基準が別（UpLanding は下り口から・EntranceGap は入口の部屋の真ん中から）なので、大小は比べない。
      //    どちらも「近づくと移る距離の外」であることだけが共通の約束なので、そこを見る。
      foreach (float t in new[]{ 0f, 2.5f, 6f, 10f }){
        cases++;
        float u = (float)upl.Invoke(null, new object[]{ t }), e = (float)egap.Invoke(null, new object[]{ 0f, t });
        if (u <= t) Bad($"UpLanding 距離{t}: 着く所 {u} が移る距離の中（着いた瞬間にまた移る）");
        if (e <= t) Bad($"EntranceGap 距離{t}: 間 {e} が移る距離の中（作り直しで移した人がまた移る）");
      }
    }

    // ───────── ⑤ DeepEdge.TierOf / Spec / Unlocked（端の口の段と鍵）
    var edgeT = everheim.GetType("Everheim.DeepEdge");
    var tierOf = edgeT == null ? null : AccessTools.Method(edgeT, "TierOf");
    var spec = edgeT == null ? null : AccessTools.Method(edgeT, "Spec");
    var unlocked = edgeT == null ? null : AccessTools.Method(edgeT, "Unlocked");
    var tiersE = cfgT?.GetField("DungeonTiers")?.GetValue(null) as ConfigEntry<string>;
    var exclE = cfgT?.GetField("EdgeExclude")?.GetValue(null) as ConfigEntry<string>;
    var keysE = cfgT?.GetField("TierKeys")?.GetValue(null) as ConfigEntry<string>;
    if (tierOf == null || spec == null || unlocked == null || tiersE == null || exclE == null || keysE == null)
      Bad("DeepEdge.TierOf / Spec / Unlocked / DungeonTiers / EdgeExclude / TierKeys が見つからない");
    else {
      string kT = tiersE.Value, kX = exclE.Value, kK = keysE.Value;
      try {
        tiersE.Value = "SunkenCrypt=3,Crypt=2,MountainCave=4,DvergrTown=6,CharredFortress=7";
        exclE.Value = "Hildir";
        int T(string n) => (int)tierOf.Invoke(null, new object[]{ n });
        Eq("TierOf 沈んだ墓", T("SunkenCrypt4"), 3);
        Eq("TierOf 黒い森の墓所", T("Crypt2"), 2);
        Eq("TierOf 山の洞窟", T("MountainCave"), 4);
        Eq("TierOf ドヴェルグの町", T("DvergrTown"), 6);
        Eq("TierOf 灰の地の城砦", T("CharredFortress"), 7);
        Eq("TierOf 名前が違う墓所", T("ForestCrypt"), 2);
        Eq("TierOf 大文字小文字を無視", T("sunkencrypt"), 3);
        Eq("TierOf 表に無い場所", T("GoblinCamp"), 0);
        Eq("TierOf 空", T(""), 0);
        Eq("TierOf null", T(null), 0);
        // 除外は段より先に効く（ヒルディルの墓は相手にしない）
        Eq("TierOf ヒルディル", T("Hildir_crypt"), 0);
        Eq("TierOf 名前に両方入る", T("SunkenCryptHildir"), 0);
        // 🔴 負の対照: 表は上から順に部分一致なので、Crypt を先に書くと SunkenCrypt が 2 に落ちる（並びが効いている証拠）
        cases++; negatives++;
        tiersE.Value = "Crypt=2,SunkenCrypt=3";
        if (T("SunkenCrypt4") != 2) Bad("TierOf 負の対照が空振り: 表の並びを入れ替えても段が変わらない");
        tiersE.Value = "SunkenCrypt=3,Crypt=2";
        // 段が数でない行は飛ばす
        tiersE.Value = "SunkenCrypt=xx,Crypt=2";
        Eq("TierOf 段が数でない行は飛ばす", T("SunkenCrypt4"), 2);
        tiersE.Value = "SunkenCrypt=3,Crypt=2,MountainCave=4,DvergrTown=6,CharredFortress=7";

        // Spec: 段ごとの鍵（無ければ条件なし＝開いている）
        keysE.Value = "3=item:CryptKey,4=key:defeated_bonemass,5=key:defeated_dragon,6=key:defeated_goblinking,7=key:defeated_queen";
        void EqSpec(int tier, bool want, string wantKind, string wantName){
          cases++;
          object[] a = { tier, null, null };
          bool got = (bool)spec.Invoke(null, a);
          if (got != want || (string)a[1] != wantKind || (string)a[2] != wantName)
            Bad($"Spec 段{tier}: got {got}/{a[1]}/{a[2]} want {want}/{wantKind}/{wantName}");
        }
        EqSpec(3, true, "item", "CryptKey");
        EqSpec(4, true, "key", "defeated_bonemass");
        EqSpec(7, true, "key", "defeated_queen");
        EqSpec(2, false, null, null);   // 表に無い段は条件なし
        EqSpec(0, false, null, null);
        EqSpec(8, false, null, null);
        // Unlocked: 条件の無い口は開いている
        Eq("Unlocked 段0", (bool)unlocked.Invoke(null, new object[]{ 0, null }), true);
        Eq("Unlocked 段-1", (bool)unlocked.Invoke(null, new object[]{ -1, null }), true);
        Eq("Unlocked 表に無い段2", (bool)unlocked.Invoke(null, new object[]{ 2, null }), true);
        // 条件のある口は、持ち物も ZoneSystem も無い所（起動していない＝この試験の代役）では閉じている
        cases++; negatives++;
        if ((bool)unlocked.Invoke(null, new object[]{ 3, null })) Bad("Unlocked 段3（品が要る）が、持ち物 null で開いている");
        cases++;
        if ((bool)unlocked.Invoke(null, new object[]{ 4, null })) Bad("Unlocked 段4（鍵が要る）が、ZoneSystem 無しで開いている");
      } finally { tiersE.Value = kT; exclE.Value = kX; keysE.Value = kK; }
    }

    // ───────── ⑥ DungeonPaths.Matches（道の直しの対象。2026-12-06 生成の通しテスト: 黒い森の墓所に当てると層が狙いの 1/4〜2/3 で止まる → 沈んだ墓だけ）
    var dpT = everheim.GetType("Everheim.DungeonPaths");
    var match = dpT == null ? null : AccessTools.Method(dpT, "Matches");
    var pwE = cfgT?.GetField("PathsWords")?.GetValue(null) as ConfigEntry<string>;
    if (match == null || pwE == null) Bad("DungeonPaths.Matches / DeepDungeonConfig.PathsWords が見つからない");
    else {
      bool M(string name, string words) => (bool)match.Invoke(null, new object[]{ name, words });
      string def = (string)pwE.DefaultValue;
      Eq("PathsWords の鍵（古い鍵 PathsWords は本番の cfg に Crypt で残っている）", pwE.Definition.Key, "PathsWords2");
      Eq("Matches 既定・沈んだ墓", M("DG_SunkenCrypt", def), true);
      // 🔴 名指しの負の対照: 既定で黒い森の墓所に当たると、深層の層が狭くなる（直す前の形＝既定 Crypt）
      cases++; negatives++;
      if (M("DG_ForestCrypt", def)) Bad($"Matches 既定 '{def}' が黒い森の墓所（DG_ForestCrypt）に当たる（層が狙いに届かなくなる）");
      Eq("Matches 既定・ヒルディルの墓所", M("DG_Hildir_ForestCrypt", def), false);
      Eq("Matches 既定・洞窟", M("DG_Cave", def), false);
      Eq("Matches 前の語 Crypt は両方に当たる（直す前の形）", M("DG_ForestCrypt", "Crypt"), true);
      Eq("Matches 大文字小文字を見ない", M("DG_SunkenCrypt", "sunkencrypt"), true);
      Eq("Matches 語の前後の空白", M("DG_ForestCrypt", " Cave , ForestCrypt "), true);
      Eq("Matches 空の語", M("DG_SunkenCrypt", ""), false);
      Eq("Matches null の語", M("DG_SunkenCrypt", null), false);
      Eq("Matches 空の名前", M("", def), false);
      Eq("Matches カンマだけ", M("DG_SunkenCrypt", ",,"), false);
    }

    // ───────── ⑦ DungeonPaths.ModeFor / Want（道の直しの型。黒い森の墓所は枝分かれ型＝2026-12-06 実験 E3: 空の上の層 4/4 が狙いに届いた）
    var modeFor = dpT == null ? null : AccessTools.Method(dpT, "ModeFor");
    var want = dpT == null ? null : AccessTools.Method(dpT, "Want");
    var modeT = dpT?.GetNestedType("Mode", BindingFlags.NonPublic | BindingFlags.Public);
    var pbE = cfgT?.GetField("PathsBranchWords")?.GetValue(null) as ConfigEntry<string>;
    var pbmE = cfgT?.GetField("PathsBranchMinOpen")?.GetValue(null) as ConfigEntry<int>;
    if (modeFor == null || want == null || modeT == null || pbE == null || pbmE == null || pwE == null)
      Bad("DungeonPaths.ModeFor / Want / Mode / PathsBranchWords / PathsBranchMinOpen が見つからない");
    else {
      string sw = (string)pwE.DefaultValue, bw = (string)pbE.DefaultValue;
      string MF(string name, string s1, string b1) => modeFor.Invoke(null, new object[]{ name, s1, b1 }).ToString();
      Eq("ModeFor 既定・黒い森の墓所", MF("DG_ForestCrypt", sw, bw), "Branch");
      Eq("ModeFor 既定・沈んだ墓", MF("DG_SunkenCrypt", sw, bw), "Straight");
      Eq("ModeFor 既定・ヒルディルの墓所（クエストの固定のダンジョンは触らない）", MF("DG_Hildir_ForestCrypt", sw, bw), "Off");
      Eq("ModeFor 既定・洞窟", MF("DG_Cave", sw, bw), "Off");
      Eq("ModeFor 両方に当たれば枝分かれが先", MF("DG_ForestCrypt", "Crypt", "ForestCrypt"), "Branch");
      Eq("ModeFor 枝分かれの語が空", MF("DG_ForestCrypt", "Crypt", ""), "Straight");
      Eq("PathsBranchMinOpen 既定", pbmE.DefaultValue, 6);
      // 🔴 名指しの負の対照: 既定で黒い森の墓所が「道を伸ばす」型だと、出口2つ（曲がり角・階段）へ寄せて自分にぶつかる
      cases++; negatives++;
      if (MF("DG_ForestCrypt", sw, bw) == "Straight") Bad("ModeFor 既定で黒い森の墓所が道を伸ばす型（曲がり角へ寄せて層が狭くなる・直す前の形）");

      object Md(string n) => Enum.Parse(modeT, n);
      // 引数: mode, nOpen, doors, rand, maxOpen 4, minOpen 2, continue 0.5, oneDoorKeep 0.25, branchMinOpen 6
      string W(string mode, int nOpen, int doors, float r) {
        Func<float> rf = () => r;
        var a = new object[]{ Md(mode), nOpen, doors, rf, 4, 2, 0.5f, 0.25f, 6, 0, 0 };
        bool ok = (bool)want.Invoke(null, a);
        return ok ? $"{a[9]}..{a[10]}" : "そのまま";
      }
      // 枝分かれ型（期待は仕様から手で書いた）: 出口 ≤6 → 3つ以上へ（3つ以上はそのまま）／>6 → 1つだけ選び直す（2つ以上へ）・2つ以上はそのまま。乱数を見ない
      foreach (float r in new[]{ 0f, 0.99f }) {
        Eq($"Branch 出口0・部屋1 r{r}", W("Branch", 0, 1, r), "3..99");
        Eq($"Branch 出口6・部屋2 r{r}", W("Branch", 6, 2, r), "3..99");
        Eq($"Branch 出口6・部屋3 r{r}", W("Branch", 6, 3, r), "そのまま");
        Eq($"Branch 出口6・部屋4 r{r}", W("Branch", 6, 4, r), "そのまま");
        Eq($"Branch 出口7・部屋1 r{r}", W("Branch", 7, 1, r), "2..99");
        Eq($"Branch 出口7・部屋2 r{r}", W("Branch", 7, 2, r), "そのまま");
        Eq($"Branch 出口20・部屋1 r{r}", W("Branch", 20, 1, r), "2..99");
        Eq($"Branch 出口20・部屋3 r{r}", W("Branch", 20, 3, r), "そのまま");
      }
      // 🔴 名指しの負の対照: 枝分かれ型で出口2つの部屋へ寄せる（2..2）と、道を伸ばす型と同じになる
      cases++; negatives++;
      if (W("Branch", 10, 3, 0f) == "2..2" || W("Branch", 10, 1, 0f) == "2..2") Bad("Branch が出口2つの部屋だけへ寄せた");
      // 道を伸ばす型（前と同じ）: 出口 ≥4 → 部屋が2つでなく r<0.5 なら 2..2／≤2 → 3つ以上へ／間 → 1つだけ r≥0.25 で 2..99
      Eq("Straight 出口4・部屋3 r0.1", W("Straight", 4, 3, 0.1f), "2..2");
      Eq("Straight 出口4・部屋3 r0.6", W("Straight", 4, 3, 0.6f), "そのまま");
      Eq("Straight 出口4・部屋2 r0.1", W("Straight", 4, 2, 0.1f), "そのまま");
      Eq("Straight 出口4・部屋1 r0.1", W("Straight", 4, 1, 0.1f), "2..2");
      Eq("Straight 出口2・部屋2", W("Straight", 2, 2, 0.9f), "3..99");
      Eq("Straight 出口2・部屋3", W("Straight", 2, 3, 0.9f), "そのまま");
      Eq("Straight 出口3・部屋1 r0.1（残す）", W("Straight", 3, 1, 0.1f), "そのまま");
      Eq("Straight 出口3・部屋1 r0.5", W("Straight", 3, 1, 0.5f), "2..99");
      Eq("Straight 出口3・部屋2", W("Straight", 3, 2, 0.5f), "そのまま");
      Eq("Off は選び直さない", W("Off", 0, 1, 0f), "そのまま");
      // 乱数を引く回数（同じ種なら同じ形＝前と同じ所でだけ引く）: Branch は 0 回、Straight の出口2以下も 0 回
      int calls = 0; Func<float> cnt = () => { calls++; return 0.9f; };
      foreach (var (m, n, d) in new[]{ ("Branch", 3, 1), ("Branch", 10, 1), ("Straight", 2, 1) }) {
        calls = 0; want.Invoke(null, new object[]{ Md(m), n, d, cnt, 4, 2, 0.5f, 0.25f, 6, 0, 0 });
        Eq($"乱数を引く回数 {m} 出口{n}・部屋{d}", calls, 0);
      }
      calls = 0; want.Invoke(null, new object[]{ Md("Straight"), 3, 1, cnt, 4, 2, 0.5f, 0.25f, 6, 0, 0 });
      Eq("乱数を引く回数 Straight 出口3・部屋1", calls, 1);
    }

    if (bad == 0 && negatives >= 7) pass++; else fail++;
    System.Console.WriteLine((bad == 0 && negatives >= 7 ? "PASS " : "FAIL ")
      + $"DungeonLogic 箱の段・扇の向き・階層の星・層の並びの数・端の口の段と鍵・道の直しの対象と型: {cases} 通り・食い違い {bad}（負の対照 {negatives} 件）");
  }
}
