// 値の試験 DungeonRoomDataCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// 生成器の部屋の並び（s_roomData）の読み方（DungeonGrow.ParseRoomData・2026-11-27 ダンジョンの黒い壁）。
  /// 見本＝バニラの DungeonGenerator.Save（Write(int 数)・部屋ごとに Write(int hash)・Write(Vector3 位置)＝float 3・Write(Quaternion)＝eulerAngles の float 3）。
  /// 部屋 0〜40 個で、数・hash・位置・向きが全部戻るか。負の対照: 直す前の読み方（向きを float 4）は、部屋が1つでもあれば末尾を越えて例外になる。
  static void DungeonRoomDataCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.DungeonGrow");
    var m = t == null ? null : AccessTools.Method(t, "ParseRoomData");
    var rt = everheim.GetType("Everheim.DungeonGrow+RoomRec");
    if (m == null || rt == null){ fail++; System.Console.WriteLine("FAIL DungeonRoomData: DungeonGrow.ParseRoomData / RoomRec が見つからない"); return; }
    var fH = rt.GetField("Hash"); var fP = rt.GetField("Pos"); var fE = rt.GetField("Euler");
    var rnd = new Random(7);
    int cases = 0, bad = 0, before = 0;
    foreach (int n in new[]{ 0, 1, 2, 5, 17, 40 }){
      var hs = new int[n]; var ps = new UnityEngine.Vector3[n]; var es = new UnityEngine.Vector3[n];
      var ms = new MemoryStream(); var w = new BinaryWriter(ms);
      w.Write(n);
      for (int i = 0; i < n; i++){
        hs[i] = rnd.Next(); ps[i] = new UnityEngine.Vector3(rnd.Next(-9000, 9000) + 0.5f, 5000f + rnd.Next(0, 1600), rnd.Next(-9000, 9000) - 0.25f);
        es[i] = new UnityEngine.Vector3(0f, 90f * rnd.Next(0, 4), 0f);
        w.Write(hs[i]); w.Write(ps[i].x); w.Write(ps[i].y); w.Write(ps[i].z); w.Write(es[i].x); w.Write(es[i].y); w.Write(es[i].z);
      }
      w.Flush(); byte[] data = ms.ToArray();
      cases++;
      try {
        var list = (System.Collections.IList)m.Invoke(null, new object[]{ data });
        bool ok = list.Count == n;
        for (int i = 0; ok && i < n; i++){
          object r = list[i];
          ok = (int)fH.GetValue(r) == hs[i] && ((UnityEngine.Vector3)fP.GetValue(r)).Equals(ps[i]) && ((UnityEngine.Vector3)fE.GetValue(r)).Equals(es[i]);
        }
        if (!ok){ bad++; System.Console.WriteLine($"  DungeonRoomData 部屋 {n}: 読み戻した値が違う（数 {list.Count}）"); }
      } catch (Exception e){ bad++; System.Console.WriteLine($"  DungeonRoomData 部屋 {n}: 例外 {e.InnerException?.GetType().Name ?? e.GetType().Name}"); }
      // 直す前の読み方の見本
      try { using (var r = new BinaryReader(new MemoryStream(data))){ int k = r.ReadInt32(); for (int i = 0; i < k; i++){ r.ReadInt32(); for (int j = 0; j < 7; j++) r.ReadSingle(); } } }
      catch (EndOfStreamException){ before++; }
    }
    // 隣を部屋の箱で避けるか、ゾーンごと避けるか（NeighborFallback・出す前の反証 5-a）。見本: 部屋を持たないか、大きさの分からない部屋が1つでもあればゾーンごと
    var fb = AccessTools.Method(t, "NeighborFallback");
    var ts = AccessTools.Method(t, "TrySize");
    if (fb == null || ts == null){ bad++; System.Console.WriteLine("  DungeonRoomData NeighborFallback / TrySize が見つからない"); }
    else {
      int fbBefore = 0;
      foreach (bool has in new[]{ false, true }) foreach (int unk in new[]{ 0, 1, 5 }){
        cases++;
        bool got = (bool)fb.Invoke(null, new object[]{ has, unk }), want = !has || unk > 0;
        if (got != want){ bad++; System.Console.WriteLine($"  DungeonRoomData 部屋あり={has} 分からない={unk}: got {got} want {want}"); }
        if (has && unk > 0) fbBefore++;   // 直す前（読めれば常に部屋の箱で避ける）では、見積もりの箱で食い込ませていた組
      }
      if (fbBefore == 0){ bad++; System.Console.WriteLine("  DungeonRoomData 負の対照の組が無い"); }
      // DungeonDB が無い所（起動していない）では、例外にせず「分からない」で返る
      cases++;
      var args = new object[]{ 12345, null };
      try { if ((bool)ts.Invoke(null, args)){ bad++; System.Console.WriteLine("  DungeonRoomData TrySize が DungeonDB 無しで true"); } }
      catch (Exception e){ bad++; System.Console.WriteLine("  DungeonRoomData TrySize が例外: " + (e.InnerException?.Message ?? e.Message)); }
    }
    if (bad == 0 && before > 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 && before > 0 ? "PASS " : "FAIL ") + $"DungeonRoomData 隣のダンジョンの部屋の並びを読む・大きさの分からない隣はゾーンごと避ける: {cases} 通り・食い違い {bad}（直す前の読み方で末尾を越える組 {before}）");
  }
}
