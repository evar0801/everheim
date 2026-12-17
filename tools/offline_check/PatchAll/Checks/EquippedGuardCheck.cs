// 値の試験 EquippedGuardCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  // EquippedGuard.Hide（2026-11-27・友人「装備欄にある装備解体できないようにして」）を、EpicLoot 0.12 の
  // EnchantingUIController.GetSacrificeItems の条件「!m_equipped && !boundItems.Contains(item)」（逆コンパイルで読んだ）に当てて、
  // 「装備中・ExtraSlots の枠・ホットバーの品は一覧に出ない、それ以外は出る」になるかを全部の組み合わせで見る。
  static void EquippedGuardCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.EquippedGuard");
    var m = t == null ? null : AccessTools.Method(t, "Hide");
    if (m == null){ fail++; System.Console.WriteLine("FAIL EquippedGuard: Hide が見つからない"); return; }
    int cases = 0, bad = 0;
    // 2026-12-05 友人「お気に入りマークをつけている物も供物にできないようにして欲しい」: お気に入り（FavStore の品かマスの印）も外す
    foreach (bool eq in new[]{false,true}) foreach (bool inSlot in new[]{false,true}) foreach (bool fav in new[]{false,true}) foreach (bool hotbar in new[]{false,true}){
      cases++;
      bool hidden = (bool)m.Invoke(null, new object[]{ eq, inSlot, fav });
      bool bound = hotbar || hidden;                 // 後置きが GetBoundItems の結果に足す
      bool shown = !eq && !bound;                    // EpicLoot の一覧の条件
      bool want = !eq && !inSlot && !fav && !hotbar;  // 着ている物・枠の物・お気に入り・ホットバーの物は壊せない
      if (shown != want){ bad++; System.Console.WriteLine($"FAIL EquippedGuard 装備={eq} 枠={inSlot} お気に入り={fav} ホットバー={hotbar} → 一覧に{(shown ? "出る" : "出ない")}"); }
    }
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"EquippedGuard 付呪台の壊す一覧の見本: {cases} 通り・食い違い {bad}");
    var bt = AccessTools.TypeByName("EpicLoot_UnityLib.InventoryManagement");
    if (bt == null) System.Console.WriteLine("SKIP EquippedGuard の EpicLoot の名前（--others で EpicLoot を読んだときだけ見る）");
    else {
      // 2026-11-27 反証役 3-a: 後置きは List<ItemDrop.ItemData> __result 前提なので、戻り値の型と引数なしまで見る
      var gm = AccessTools.Method(bt, "GetBoundItems");
      var post = AccessTools.Method(everheim.GetType("Everheim.EquippedGuard_GetBoundItems_Patch"), "Postfix");
      bool typeOk = gm != null && gm.GetParameters().Length == 0 && post != null && post.GetParameters().Length == 1 && post.GetParameters()[0].ParameterType == gm.ReturnType;
      bool ok = typeOk && (string)AccessTools.Field(t, "BoundType").GetValue(null) == bt.FullName;
      if (ok) pass++; else fail++;
      System.Console.WriteLine((ok ? "PASS " : "FAIL ") + "EquippedGuard の文字で引く名前と戻り値の型（EpicLoot_UnityLib.InventoryManagement.GetBoundItems → " + (gm == null ? "無い" : gm.ReturnType.ToString()) + "・後置きの __result " + (post == null ? "無い" : post.GetParameters()[0].ParameterType.ToString()) + "）");
    }
  }
}
