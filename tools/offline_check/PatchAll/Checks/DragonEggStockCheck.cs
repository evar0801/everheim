// 値の試験 DragonEggStockCheck（ロジックテスト＋APIテスト・2026-12-05）
// 友人「ドラゴンの卵がストックできない」
// ① ロジック: Everheim.DragonEggStock.WantOf を、名前 × 今の重ねる数 × 上げる値 × 入切 の表と突き合わせる（期待は手で書いた）
// ② API: 本物の Inventory（1マスだけの箱）に、卵を2つ AddItem する。Everheim の差し込み（AddItem の前置き）が当たった状態で2つとも1マスに入り、
//    重さ 200 と「転送できない」（m_teleportable）が残るか。負の対照: 重ねる数 1 の別の品（$item_test_one）は2つ目が入らない。
using System; using System.Collections.Generic; using System.Reflection; using System.Runtime.Serialization; using HarmonyLib;
static partial class ValueCheck {
  static void DragonEggStockCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.DragonEggStock");
    var want = t == null ? null : AccessTools.Method(t, "WantOf");
    var target = t == null ? null : AccessTools.PropertyGetter(t, "Target");
    if (want == null || target == null){ fail++; System.Console.WriteLine("FAIL DragonEggStock: WantOf / Target が見つからない"); return; }
    Func<string,int,int,bool,int> W = (n,c,m,on) => (int)want.Invoke(null, new object[]{ n, c, m, on });

    int cases = 0, bad = 0;
    foreach (var name in new[]{ "$item_dragonegg", "$item_stone", "$item_wood", null })
    foreach (int cur in new[]{ 1, 2, 20, 9999, 10000 })
    foreach (int max in new[]{ 1, 20, 9999 })
    foreach (bool on in new[]{ false, true }){
      cases++;
      int exp = (on && name == "$item_dragonegg" && max > 1 && cur < max) ? max : 0;
      if (W(name, cur, max, on) != exp) bad++;
    }
    bool ok1 = bad == 0; if (ok1) pass++; else fail++;
    System.Console.WriteLine((ok1 ? "PASS " : "FAIL ") + $"DragonEggStock 判断の表: {cases} 通り・食い違い {bad}");

    // ② 本物の Inventory.AddItem（Everheim の差し込みが当たった状態）
    int tgt = (int)target.Invoke(null, null);
    Func<string, ItemDrop.ItemData> Egg = nm => {
      var s = new ItemDrop.ItemData.SharedData{ m_name = nm, m_maxStackSize = 1, m_weight = 200f, m_teleportable = false, m_itemType = ItemDrop.ItemData.ItemType.Misc };
      return new ItemDrop.ItemData{ m_shared = s, m_stack = 1, m_quality = 1 };
    };
    string r2 = "";
    bool ok2 = false;
    string stage = "準備";
    // --others では、Backpacks・ExtraSlots などが同梱する ItemDataManager の差し込みも AddItem に重なる。
    // その ItemInfo.modGuid は Chainloader.ManagerObject.GetComponent(自分の mod の型) で GUID を引くが、試験場では Unity の代役が null を返して空の参照で落ちる
    // （ゲームの中では BepInEx の管理の物に mod の部品が付いているので引ける・Backpacks.dll を ilspycmd で読んだ・2026-12-06）。
    // 本物と同じく「引けた」状態にするため、読み込まれている ItemDataManager の控え _modGuid に、その dll の名前を先に入れておく。
    int idmSeeded = 0;
    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies()){
      Type idm; try { idm = asm.GetType("ItemDataManager.ItemInfo", false); } catch { idm = null; }
      var fg = idm == null ? null : AccessTools.Field(idm, "_modGuid");
      if (fg == null) continue;
      // 試験場で初期化に失敗する写し（coemt-Belts の ItemInfo..cctor・--others の「静的コンストラクタ NG」）は、触ると落ちるので飛ばす
      try { if (fg.GetValue(null) != null) continue; fg.SetValue(null, "offline." + asm.GetName().Name); idmSeeded++; }
      catch (TypeInitializationException) { }
    }
    // 本物の品は ObjectDB の prefab から作られ、m_dropPrefab を必ず持つ（ほかの mod の差し込みがそれを読む）。試験の品にも持たせる
    Func<ItemDrop.ItemData.SharedData, string, ItemDrop.ItemData> Mk = (sh, pf) => new ItemDrop.ItemData{ m_shared = sh, m_stack = 1, m_quality = 1, m_dropPrefab = Fake<UnityEngine.GameObject>(pf) };
    try {
      var inv = new Inventory("egg_test", null, 1, 1);
      var shared = Egg("$item_dragonegg").m_shared;
      var a = Mk(shared, "DragonEgg");
      var b = Mk(shared, "DragonEgg");
      stage = "1つ目の AddItem"; bool addA = inv.AddItem(a);
      stage = "2つ目の AddItem"; bool addB = inv.AddItem(b);
      int cnt = inv.CountItems("$item_dragonegg");
      bool tele = shared.m_teleportable;   // Inventory.IsTeleportable は ZoneSystem の鍵も読むので、試験場では品の欄を直に見る
      var neg = new Inventory("one_test", null, 1, 1);
      var ns = Egg("$item_test_one").m_shared;
      stage = "負の対照の AddItem"; bool negA = neg.AddItem(Mk(ns, "TestOne"));
      bool negB = neg.AddItem(Mk(ns, "TestOne"));
      ok2 = addA && addB && cnt == 2 && shared.m_maxStackSize == tgt && tgt > 1 && Math.Abs(shared.m_weight - 200f) < 1e-3 && !shared.m_teleportable && !tele && negA && !negB;
      r2 = $"（ItemDataManager の控えを入れた dll {idmSeeded} 本）1マスに卵 2 つ: 入った {addA}/{addB}・数 {cnt}・重ねる数 {shared.m_maxStackSize}（狙い {tgt}）・重さ {shared.m_weight}・転送できる {tele}（負の対照: 重ねる数 1 の品の2つ目は入る {negB}）";
    } catch (Exception e) { r2 = "落ちた（" + stage + "）: " + e.ToString().Replace(((char)13).ToString(), "").Replace(((char)10).ToString(), " | "); }
    if (ok2) pass++; else fail++;
    System.Console.WriteLine((ok2 ? "PASS " : "FAIL ") + "DragonEggStock 本物の Inventory.AddItem: " + r2);
  }
}
