// 値の試験 ExtraSlotsDrag（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  // ExtraSlotsDrag.Decide（267_ExtraSlotsDrag・2026-11-25）を、ExtraSlots 1.2.24 の InventoryInteraction.PassDropItem と
  // バニラ 1.0 の InventoryGui.OnSelectedItem（動かす前に装備していた品を動かした後に装備し直す）を写した見本と、全部の組み合わせで突き合わせる。
  // マスの種類 0＝普通・1＝装備の枠・2＝装備でない枠。見本は持ち物の中の動き（品の場所と置く先が違う）だけを写す。
  static bool ExslPass(int from, int to, bool dEq, bool hasT, bool tEq, bool toFits, bool fromFitsT){
    if (from == 1 && dEq){ if (to == 0) return false; if (to != 1) return false; }   // 装備中の品は同じ種類の枠へしか動かせない
    if (to != 0){ if (!toFits) return false; if (to == 1 && hasT && tEq && from != 1) return false; }
    if (hasT && from != 0 && !fromFitsT) return false;
    return true;
  }
  static void ExtraSlotsDrag(Assembly everheim){
    var t = everheim.GetType("Everheim.ExtraSlotsDragPatch");
    var m = t == null ? null : AccessTools.Method(t, "Decide");
    if (m == null){ fail++; System.Console.WriteLine("FAIL ExtraSlotsDrag: Decide が見つからない"); return; }
    int cases = 0, bad = 0;
    foreach (int from in new[]{0,1,2}) foreach (int to in new[]{0,1,2})
    foreach (bool dEq in new[]{false,true}) foreach (bool hasT in new[]{false,true}) foreach (bool tEq in new[]{false,true})
    foreach (bool toFits in new[]{false,true}) foreach (bool fromFitsT in new[]{false,true}){
      if (!hasT && tEq) continue;                         // 品が無いのに装備中はありえない
      if (dEq && from != 1) continue;                     // ExtraSlots の下で装備中の品は装備の枠にある
      if (tEq && to != 1) continue;
      cases++;
      int act = Convert.ToInt32(m.Invoke(null, new object[]{ from, to, dEq, hasT, tEq, toFits, fromFitsT }));
      bool dEq2 = dEq && act != 2, tEq2 = tEq && act != 3;   // 前処理で外した後の状態
      bool moved = ExslPass(from, to, dEq2, hasT, tEq2, toFits, fromFitsT);
      bool draggedEnds = moved ? dEq2 : dEq;                 // バニラは装備していた品を装備し直す
      string why = null;
      // 1. 外したのに置けない（後処理が装備を戻すので壊れはしないが、外す判断が間違っている）
      if ((act == 2 || act == 3) && !moved) why = "外したのに ExtraSlots が止める";
      // 2. 装備の枠から普通のマスへ持ち出して、置けるなら外れている
      else if (from == 1 && to == 0 && dEq && (!hasT || fromFitsT) && !(moved && !draggedEnds)) why = "持ち出しても外れない";
      // 3. 装備中の品がある装備の枠へ、入る品を置くと入れ替わる
      else if (to == 1 && from != 1 && hasT && tEq && toFits && (from == 0 || fromFitsT) && !(moved && act == 3)) why = "入れ替えにならない";
      // 4. 装備の枠に関わらない動きは触らない
      else if (from != 1 && to != 1 && act != 0) why = "関係ない動きに手を出した";
      // 5. 装備の枠へ置ける動きは後処理で見る（Watch 以上）
      else if (moved && (from == 1 || to == 1) && act == 0 && !(from == 1 && dEq && to != 1)) why = "装備の枠へ置いたのに後処理が見ない";
      if (why != null){ bad++; if (bad <= 10) System.Console.WriteLine($"FAIL ExtraSlotsDrag from={from} to={to} 装備={dEq} 先={hasT}/{tEq} 入る={toFits}/{fromFitsT} → act={act}: {why}"); }
    }
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"ExtraSlotsDrag 判断と ExtraSlots の止めの見本: {cases} 通り・食い違い {bad}");
    // 試験の命令が文字で引く名前（AccessTools は見つからないと黙って null を返す）
    var test = everheim.GetType("Everheim.ExtraSlotsDragTest");
    var names = new List<string>();
    foreach (var f in new[]{ "SetupDrag", "Select" })
      if (test == null || AccessTools.Field(test, f)?.GetValue(null) == null) names.Add("ExtraSlotsDragTest." + f);
    var api = AccessTools.TypeByName("ExtraSlots.API"); var slot = AccessTools.TypeByName("ExtraSlots.Slots+Slot");
    if (api == null) System.Console.WriteLine("SKIP ExtraSlotsDrag の ExtraSlots の名前（--others で ExtraSlots を読んだときだけ見る）");
    else {
      if (AccessTools.Method(api, "FindSlot") == null) names.Add("ExtraSlots.API.FindSlot");
      if (slot == null || AccessTools.PropertyGetter(slot, "GridPosition") == null) names.Add("Slots.Slot.GridPosition");
    }
    if (names.Count == 0) pass++; else fail++;
    System.Console.WriteLine((names.Count == 0 ? "PASS " : "FAIL ") + "ExtraSlotsDrag の文字で引く名前" + (names.Count == 0 ? (api == null ? "（バニラの分）" : "（バニラと ExtraSlots）") : ": 見つからない " + string.Join(", ", names)));
  }
}
