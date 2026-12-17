// 値の試験 DungeonEndCapCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// 蓋の部屋が合わない出口でダンジョンの生成が落ちる件（DungeonEndCapGuard・2026-11-27・砦を 279 回作り直してサーバーがラグった）。
  /// ①見本: バニラの PlaceEndCaps の蓋の1件（m_alternativeFunctionality の5回引き → 並べ直した候補を順に試す）を写す。
  ///   GetWeightedRoom は空の一覧だと m_tempRooms[0]＝例外。直した後は、どの組でも例外にならず、置けるのは「候補あり・合う」ときだけ。
  ///   負の対照: Enabled=false（直す前）では、alt かつ候補0 の組で例外になる。
  /// ②本物: 当てた差し込みを通して、空の一覧の GetWeightedRoom が null、部屋 null の PlaceRoom が false。Enabled=false にすると例外。
  static void DungeonEndCapCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.DungeonEndCapGuard");
    var pick = t == null ? null : AccessTools.Method(t, "SkipPick");
    var place = t == null ? null : AccessTools.Method(t, "SkipPlace");
    var en = t == null ? null : AccessTools.Field(t, "Enabled");
    if (pick == null || place == null || en == null){ fail++; System.Console.WriteLine("FAIL DungeonEndCap: DungeonEndCapGuard が見つからない"); return; }
    bool SkipPick(int n) => (bool)pick.Invoke(null, new object[]{ n });
    bool SkipPlace(bool isNull) => (bool)place.Invoke(null, new object[]{ isNull });
    // 見本の1件。threw＝例外で生成が止まる
    bool Sim(bool alt, int caps, bool fits, out bool threwOut){
      bool threw = false, placed = false;
      bool Place(bool roomNull){ if (roomNull){ if (SkipPlace(true)) return false; threw = true; return false; } return fits; }
      if (alt) for (int k = 0; k < 5 && !threw && !placed; k++){
        bool roomNull;
        if (SkipPick(caps)) roomNull = true; else if (caps == 0){ threw = true; break; } else roomNull = false;
        placed = Place(roomNull);
      }
      if (!threw && !placed) for (int i = 0; i < caps && !placed; i++) placed = Place(false);
      threwOut = threw;
      return !threw && placed;
    }
    int cases = 0, bad = 0, before = 0;
    var tf = new[]{ false, true };
    try {
      en.SetValue(null, false);
      foreach (var alt in tf) foreach (var caps in new[]{ 0, 1, 3 }) foreach (var fits in tf){ Sim(alt, caps, fits, out bool th); if (th) before++; }
      en.SetValue(null, true);
      foreach (var alt in tf) foreach (var caps in new[]{ 0, 1, 3 }) foreach (var fits in tf){
        cases++;
        bool placed = Sim(alt, caps, fits, out bool th);
        bool want = caps > 0 && fits;
        if (th || placed != want){ bad++; System.Console.WriteLine($"  DungeonEndCap alt={alt} 候補={caps} 合う={fits}: 例外={th} 置けた={placed}（見本 {want}）"); }
      }
      // ②本物の差し込みを通す
      var gen = (DungeonGenerator)FormatterServices.GetUninitializedObject(typeof(DungeonGenerator));
      var gw = AccessTools.Method(typeof(DungeonGenerator), "GetWeightedRoom");
      var pr = AccessTools.Method(typeof(DungeonGenerator), "PlaceRoom", new[]{ typeof(RoomConnection), typeof(DungeonDB.RoomData), typeof(ZoneSystem.SpawnMode) });
      bool Throws(Func<object> f, out object r){ r = null; try { r = f(); return false; } catch (Exception){ return true; } }
      cases++;
      if (Throws(() => gw.Invoke(gen, new object[]{ new List<DungeonDB.RoomData>() }), out object got) || got != null){ bad++; System.Console.WriteLine($"  DungeonEndCap 本物 GetWeightedRoom(空): null で返らない（{got}）"); }
      cases++;
      if (Throws(() => pr.Invoke(gen, new object[]{ null, null, ZoneSystem.SpawnMode.Full }), out object got2) || !(got2 is bool b2) || b2){ bad++; System.Console.WriteLine($"  DungeonEndCap 本物 PlaceRoom(部屋 null): false で返らない（{got2}）"); }
      en.SetValue(null, false);
      cases++;
      if (!Throws(() => gw.Invoke(gen, new object[]{ new List<DungeonDB.RoomData>() }), out _)){ bad++; System.Console.WriteLine("  DungeonEndCap 負の対照 直す前の GetWeightedRoom(空) が例外にならない（差し込みが本物を測っていない）"); }
      cases++;
      if (!Throws(() => pr.Invoke(gen, new object[]{ null, null, ZoneSystem.SpawnMode.Full }), out _)){ bad++; System.Console.WriteLine("  DungeonEndCap 負の対照 直す前の PlaceRoom(部屋 null) が例外にならない"); }
    } finally { en.SetValue(null, true); }
    if (bad == 0 && before > 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 && before > 0 ? "PASS " : "FAIL ") + $"DungeonEndCap 蓋の部屋が合わない出口で生成を落とさない: {cases} 通り・食い違い {bad}（直す前の作りで例外になる組 {before}）");
  }
}
