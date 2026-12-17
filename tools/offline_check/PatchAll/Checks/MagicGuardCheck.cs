// 値の試験 MagicGuardCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// 溜めの杖でガードより魔法を先にする判断（MagicGuardPriority.Decide・2026-11-26）。
  /// 見本は「ゲーム本体の UpdateAttackBowDraw は m_blocking のこまで溜めを切る」（逆コンパイルで読んだ）を写し、
  /// 直した後は「攻撃を押している間・溜めている間はガードが立たない」「ガード中に攻撃を押したら離さずに溜めへ移る」「魔法を使っていなければガードは触らない」を見る。
  static void MagicGuardCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.MagicGuardPriority");
    var m = t == null ? null : AccessTools.Method(t, "Decide");
    if (m == null){ fail++; System.Console.WriteLine("FAIL MagicGuard: Decide が見つからない"); return; }
    int cases = 0, bad = 0, before = 0;
    foreach (bool on in new[]{false,true}) foreach (bool charged in new[]{false,true}) foreach (bool hold in new[]{false,true})
    foreach (float dt in new[]{-1f, 0f, 0.5f}) foreach (bool wasB in new[]{false,true}) foreach (bool blockHold in new[]{false,true}){
      if (dt > 0f && wasB) continue;          // 溜めている間にガードしていた、は（直した後は）起きない
      cases++;
      int act = Convert.ToInt32(m.Invoke(null, new object[]{ on, charged, hold, dt, wasB }));
      bool blocking = blockHold && act == 0;   // 入力の後の m_blocking
      float dt2 = act == 2 ? 0f : dt;
      // ゲーム本体の UpdateAttackBowDraw を写した見本: ガードなら -1、-1 は離すまで溜めない、それ以外で押していれば溜める
      bool draws = !blocking && hold && dt2 >= 0f;
      // 直す前の作り（act を常に 0）で、溜めの杖でガードと攻撃を同時に押すと溜めが切られる＝負の対照
      if (charged && hold && blockHold && dt >= 0f) before++;
      string why = null;
      bool magic = on && charged && (hold || dt > 0f);
      if (magic && blocking) why = "魔法の最中にガードが立った";
      else if (on && charged && hold && wasB && dt < 0f && !draws) why = "ガードから溜めへ移らない";
      else if (!magic && act != 0) why = "魔法を使っていないのにガードに手を出した";
      else if (magic && hold && dt >= 0f && !draws) why = "溜めが切られる";
      if (why != null){ bad++; if (bad <= 10) System.Console.WriteLine($"FAIL MagicGuard on={on} 杖={charged} 押す={hold} 溜め={dt} 前ガード={wasB} ガード押す={blockHold} → act={act}: {why}"); }
    }
    if (bad == 0 && before > 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 && before > 0 ? "PASS " : "FAIL ") + $"MagicGuard ガードより魔法を先にする判断: {cases} 通り・食い違い {bad}（直す前の作りで溜めが切られる組 {before}）");
  }
}
