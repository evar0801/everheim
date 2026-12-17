// 値の試験 MappingTrail（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// マッピングの通った道（DungeonMapping.Walk・2026-11-25）: 半径 2.5m・1m のマス目。手で数えた期待値と比べる。
  static void MappingTrail(Assembly everheim){
    var dm = everheim.GetType("Everheim.DungeonMapping");
    var mapT = everheim.GetType("Everheim.DungeonMapping+Map");
    var walk = dm.GetMethod("Walk", BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public);
    var m = Activator.CreateInstance(mapT, true);
    mapT.GetField("Key").SetValue(m, "offline_check_trail");
    int W(float x, float z) => (int)walk.Invoke(null, new object[]{ m, new UnityEngine.Vector3(x, 0f, z), 2.5f });
    Expect("Mapping 通った道 最初のマス", W(0.5f, 0.5f), 21);
    Expect("Mapping 通った道 同じ所は増えない", W(0.5f, 0.5f), 0);
    Expect("Mapping 通った道 1m 横で増えるマス", W(1.5f, 0.5f), 5);
    Expect("Mapping 通った道 負の座標も数える", W(-40.5f, -70.5f), 21);
    // マスの鍵 ↔ 座標の往復（絵を塗る PaintCell が使う）。負の座標・大きい座標で取り違えないか
    var cell = dm.GetMethod("Cell", BindingFlags.Static|BindingFlags.NonPublic);
    var cx = dm.GetMethod("CellX", BindingFlags.Static|BindingFlags.NonPublic);
    var cz = dm.GetMethod("CellZ", BindingFlags.Static|BindingFlags.NonPublic);
    int bad = 0, n = 0;
    foreach (int x in new[]{ 0, 1, -1, -41, 9000, -9000, int.MaxValue, int.MinValue })
      foreach (int z in new[]{ 0, 1, -1, -71, 9000, -9000, int.MaxValue, int.MinValue }){
        long c = (long)cell.Invoke(null, new object[]{ x, z }); n++;
        if ((int)cx.Invoke(null, new object[]{ c }) != x || (int)cz.Invoke(null, new object[]{ c }) != z) bad++;
      }
    Expect($"Mapping マスの鍵の往復 {n} 通りの食い違い", bad, 0);
  }
}
