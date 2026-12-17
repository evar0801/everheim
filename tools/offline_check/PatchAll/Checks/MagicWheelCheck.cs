// 値の試験 MagicWheelCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// Q のホイールの左右と真ん中の解除（MagicWheelHud.Release／SideAfter／ArmAfter）と、呪文帳の左右の枠への置き方（MagicWheelStore.PutPure）・2026-11-27。
  /// ①表: 半径1の中の格子の点 × 輪へ出たか × 枠の数 × 埋まり方を、見本（いちばん近い枠の中心の向き・真ん中は輪へ出た後だけ外す・空の枠は何もしない）と突き合わせる。
  /// ②流れ: 開く → 押す・動かす → 離す を、ゲームの毎こまと同じ順（押したボタンで側を決め、移ったら真ん中に戻す → 動かす → 輪へ出たかを覚える）で回す。
  ///   負の対照: 開いてすぐ離す・右が無いときの右クリック・空の枠・移っただけで離す・左で輪へ出た後に右へ移って真ん中で離す は、どれも何もしない。
  /// ③置き方: 3枠×左右の全部の並び × 置き方（一覧から・同じ側の枠から・反対側の枠から・外す）で決まりを見る。
  static int WheelModelSlot(float x, float y, int n, float cr){
    double r = Math.Sqrt(x * x + y * y); if (r < cr) return -1;
    double ang = Math.Atan2(x, y) * 180.0 / Math.PI; if (ang < 0) ang += 360.0;   // 真上が 0・時計回り
    int best = 0; double bd = 999;
    for (int i = 0; i < n; i++){ double d = Math.Abs(ang - i * 360.0 / n); d = Math.Min(d, 360.0 - d); if (d < bd){ bd = d; best = i; } }
    return best;
  }
  static bool WheelNearEdge(float x, float y, int n, float cr){
    double r = Math.Sqrt(x * x + y * y); if (Math.Abs(r - cr) < 1e-3) return true;
    double ang = Math.Atan2(x, y) * 180.0 / Math.PI; if (ang < 0) ang += 360.0;
    double seg = 360.0 / n, m = (ang + seg / 2) % seg; return m < 0.05 || seg - m < 0.05;
  }
  static void MagicWheelCheck(Assembly everheim){
    var hud = everheim.GetType("Everheim.MagicUI.MagicWheelHud");
    var store = everheim.GetType("Everheim.MagicUI.MagicWheelStore");
    var rel = hud == null ? null : AccessTools.Method(hud, "Release");
    var sideAfter = hud == null ? null : AccessTools.Method(hud, "SideAfter");
    var arm = hud == null ? null : AccessTools.Method(hud, "ArmAfter");
    var put = store == null ? null : AccessTools.Method(store, "PutPure");
    var crf = hud?.GetField("CenterR", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
    if (rel == null || sideAfter == null || arm == null || put == null || crf == null){ fail++; System.Console.WriteLine($"FAIL MagicWheel: 判断の関数が見つからない Release={rel != null} SideAfter={sideAfter != null} ArmAfter={arm != null} PutPure={put != null} CenterR={crf != null}"); return; }
    float cr = Convert.ToSingle(crf.GetRawConstantValue());

    // ① 表
    int cases = 0, bad = 0, sets = 0, clears = 0;
    foreach (int n in new[]{ 4, 8, 12 })
    foreach (int fillKind in new[]{ 0, 1, 2 })   // 0＝全部埋まる・1＝1つおきに空・2＝全部空
    foreach (bool armed in new[]{ false, true })
    for (int ix = -20; ix <= 20; ix++) for (int iy = -20; iy <= 20; iy++){
      float x = ix * 0.05f, y = iy * 0.05f;
      if (x * x + y * y > 1f || WheelNearEdge(x, y, n, cr)) continue;
      var slots = new string[n];
      for (int i = 0; i < n; i++) slots[i] = fillKind == 2 || (fillKind == 1 && i % 2 == 1) ? null : "s" + i;
      int ms = WheelModelSlot(x, y, n, cr);
      int want = ms < 0 ? (armed ? 2 : 0) : (slots[ms] == null ? 0 : 1);
      string wantId = want == 1 ? slots[ms] : null;
      var args = new object[]{ x, y, armed, slots, null };
      int got = Convert.ToInt32(rel.Invoke(null, args)); string gotId = (string)args[4];
      cases++;
      if (got == 1) sets++; if (got == 2) clears++;
      if (got != want || gotId != wantId){ bad++; if (bad <= 10) System.Console.WriteLine($"FAIL MagicWheel 表 n={n} 埋まり={fillKind} 輪へ出た={armed} ({x},{y}) → {got} {gotId}（見本 {want} {wantId}）"); }
    }

    // ② 流れ
    var L = new[]{ "a", "b", "c", null, "e", null, "g", null };
    var R = new[]{ "r0", null, "r2", "r3", null, "r5", null, "r7" };
    int simBad = 0, flows = 0;
    int Flow(bool pair, string[] evs, out int side, out string id){
      side = 0; var armedS = new bool[2]; float cx = 0f, cy = 0f;
      foreach (var ev in evs){
        var a = ev.Split(' ');
        if (a[0] == "L" || a[0] == "R" || a[0] == "LR"){
          int ns = Convert.ToInt32(sideAfter.Invoke(null, new object[]{ side, pair, a[0].Contains("L"), a[0].Contains("R") }));
          if (ns != side){ side = ns; cx = cy = 0f; armedS[side] = false; }
        } else {
          cx += float.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture); cy += float.Parse(a[2], System.Globalization.CultureInfo.InvariantCulture);
          float m = (float)Math.Sqrt(cx * cx + cy * cy); if (m > 1f){ cx /= m; cy /= m; }
          armedS[side] = (bool)arm.Invoke(null, new object[]{ armedS[side], new UnityEngine.Vector2(cx, cy) });
        }
      }
      var args = new object[]{ cx, cy, armedS[side], side == 0 ? L : R, null };
      int code = Convert.ToInt32(rel.Invoke(null, args));
      id = (string)args[4];
      return code;
    }
    void F(string what, bool pair, string[] evs, int side, int code, string id){
      flows++;
      int gc = Flow(pair, evs, out int gs, out string gi);
      if (gs != side || gc != code || gi != id){ simBad++; System.Console.WriteLine($"FAIL MagicWheel 流れ「{what}」: 側={gs} 動き={gc} id={gi}（見本 側={side} 動き={code} id={id}）"); }
    }
    F("負の対照 開いてすぐ離す", true, new string[0], 0, 0, null);
    F("上へ動かす＝左の枠0", true, new[]{ "m 0 5" }, 0, 1, "a");
    F("右へ動かす＝左の枠2", true, new[]{ "m 5 0" }, 0, 1, "c");
    F("右クリックしてから上＝右の枠0", true, new[]{ "R", "m 0 5" }, 1, 1, "r0");
    F("右クリック・右へ・真ん中へ戻す＝右を外す", true, new[]{ "R", "m 5 0", "m -1 0" }, 1, 2, null);
    F("上へ・真ん中へ戻す＝左を外す", true, new[]{ "m 0 5", "m 0 -1" }, 0, 2, null);
    F("右クリックの後に左クリック＝左に戻る", true, new[]{ "R", "L", "m 0 5" }, 0, 1, "a");
    F("負の対照 右が無いときの右クリック＝左のまま", false, new[]{ "R", "m 0 5" }, 0, 1, "a");
    F("負の対照 空の枠で離す", true, new[]{ "m 5 -5" }, 0, 0, null);
    F("負の対照 右へ移っただけで離す", true, new[]{ "R" }, 1, 0, null);
    F("負の対照 左で輪へ出た後に右へ移り真ん中で離す", true, new[]{ "m 0 5", "R" }, 1, 0, null);
    F("両方のボタン＝側は変えない", true, new[]{ "R", "LR", "m 0 5" }, 1, 1, "r0");

    // ③ 置き方
    var ids = new string[]{ null, "a", "b", "c" };
    var arrs = new List<string[]>();
    foreach (var s0 in ids) foreach (var s1 in ids) foreach (var s2 in ids){
      var w = new[]{ s0, s1, s2 };
      if (w.Where(v => v != null).Distinct().Count() != w.Count(v => v != null)) continue;
      arrs.Add(w);
    }
    int puts = 0, putBad = 0;
    void PutCase(string[] l0, string[] r0, int side, int slot, string id, int fromSide, int from){
      var before = new[]{ (string[])l0.Clone(), (string[])r0.Clone() };
      var w = new[]{ (string[])l0.Clone(), (string[])r0.Clone() };
      bool ok = (bool)put.Invoke(null, new object[]{ w, side, slot, id, fromSide, from });
      puts++;
      bool fromSlot = from >= 0 && !(fromSide == side && from == slot);
      string why = null;
      if (!ok) why = "置けなかった";
      else if (w[side][slot] != id) why = "置き先に入っていない";
      else if (w.Any(a => a.Where(v => v != null).Distinct().Count() != a.Count(v => v != null))) why = "同じホイールに同じ魔法が2つ";
      else if (fromSlot && w[fromSide][from] != before[side][slot]) why = "入れ替えの元に、置き先の前の物が入っていない";
      else if (!fromSlot && !w[1 - side].SequenceEqual(before[1 - side])) why = "一覧から置いたのに反対側のホイールが変わった";
      else if (fromSlot && fromSide == side && !w[side].Where(v => v != null).OrderBy(v => v).SequenceEqual(before[side].Where(v => v != null).OrderBy(v => v))) why = "同じホイールの中の入れ替えで魔法が増えた・消えた";
      else {
        for (int s = 0; s < 2 && why == null; s++) for (int i = 0; i < 3 && why == null; i++){
          if ((s == side && i == slot) || (fromSlot && s == fromSide && i == from)) continue;
          if (w[s][i] == before[s][i]) continue;
          bool allowed = w[s][i] == null && ((s == side && before[s][i] == id) || (fromSlot && s == fromSide && before[s][i] == before[side][slot]));
          if (!allowed) why = $"関係ない枠 {s}:{i} が変わった（{before[s][i]}→{w[s][i]}）";
        }
      }
      if (why != null){ putBad++; if (putBad <= 10) System.Console.WriteLine($"FAIL MagicWheel 置き方 左[{string.Join(",", l0.Select(v => v ?? "-"))}] 右[{string.Join(",", r0.Select(v => v ?? "-"))}] 側={side} 枠={slot} id={id ?? "-"} 元={fromSide}:{from} → 左[{string.Join(",", w[0].Select(v => v ?? "-"))}] 右[{string.Join(",", w[1].Select(v => v ?? "-"))}]: {why}"); }
    }
    foreach (var l0 in arrs) foreach (var r0 in arrs) for (int side = 0; side < 2; side++) for (int slot = 0; slot < 3; slot++){
      foreach (var id in ids) PutCase(l0, r0, side, slot, id, -1, -1);
      for (int fs = 0; fs < 2; fs++) for (int f = 0; f < 3; f++){
        string id = (fs == 0 ? l0 : r0)[f];
        if (id != null) PutCase(l0, r0, side, slot, id, fs, f);
      }
    }
    // 負の対照: 枠の外・側の外は置かず、何も変えない
    {
      var w = new[]{ new[]{ "a", null, null }, new[]{ null, "b", null } };
      bool o1 = (bool)put.Invoke(null, new object[]{ w, 0, 3, "c", -1, -1 });
      bool o2 = (bool)put.Invoke(null, new object[]{ w, 2, 0, "c", -1, -1 });
      puts += 2;
      if (o1 || o2 || w[0][0] != "a" || w[1][1] != "b" || w[0].Contains("c") || w[1].Contains("c")){ putBad++; System.Console.WriteLine($"FAIL MagicWheel 置き方 負の対照: 枠の外={o1} 側の外={o2}"); }
    }
    // ④ カーソルの速さ: 手のマウスを px 動かすと、縮んだ値（×0.05）から px に戻る（感度1・1080 で 1対1。感度に比例・高い画面は高さの比だけ）
    var cpx = AccessTools.Method(hud, "CursorPx");
    int spBad = 0, sp = 0;
    if (cpx == null) spBad++;
    else foreach (float px in new[]{ 1f, 40f, 233f }) foreach (float sens in new[]{ 0.5f, 1f, 2f }) foreach (int sh in new[]{ 720, 1080, 1846, 2160 }){
      var got = (UnityEngine.Vector2)cpx.Invoke(null, new object[]{ new UnityEngine.Vector2(px * 0.05f, -px * 0.05f), sens, sh });
      double w = px * sens * (sh <= 1080 ? 1.0 : sh / 1080.0); sp++;
      if (Math.Abs(got.x - w) > 0.01 * w || Math.Abs(got.y + w) > 0.01 * w){ spBad++; System.Console.WriteLine($"FAIL MagicWheel 速さ {px}px 感度{sens} 高さ{sh} → {got.x},{got.y}（見本 {w}）"); }
    }
    // 見本の 0.05 がゲーム本体の値か（ZInput の命令列に同じ字があるか）
    bool scaleSame = false;
    foreach (var m in AccessTools.GetDeclaredMethods(AccessTools.TypeByName("ZInput"))) { if (m.IsAbstract || m.GetMethodBody() == null) continue;
      try { foreach (var ci in PatchProcessor.GetOriginalInstructions(m)) if (ci.operand is string str && str == "scaleVector2(x=0.05,y=0.05)") scaleSame = true; } catch (Exception) { } if (scaleSame) break; }
    if (!scaleSame){ spBad++; System.Console.WriteLine("FAIL MagicWheel 速さ: ゲーム本体のマウスの縮み 0.05 が見つからない（GameMouseScale を見直す）"); }
    if (spBad > 0) putBad += spBad;
    System.Console.WriteLine($"MagicWheel カーソルの速さ {sp} 通り・食い違い {spBad}・本体の縮み={scaleSame}");
    bool okAll = bad == 0 && simBad == 0 && putBad == 0 && sets > 0 && clears > 0;
    if (okAll) pass++; else fail++;
    System.Console.WriteLine((okAll ? "PASS " : "FAIL ") + $"MagicWheel 左右のホイールと真ん中の解除: 表 {cases} 点・食い違い {bad}（はめる {sets}・外す {clears}）／流れ {flows} 本・食い違い {simBad}／置き方 {puts} 通り・食い違い {putBad}");
  }
}
