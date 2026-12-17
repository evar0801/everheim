// 値の試験 DungeonNeighbor（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  static void DungeonNeighbor(Assembly everheim){
    var g = everheim.GetType("Everheim.DungeonGrow");
    var nb = g == null ? null : AccessTools.Method(g, "NeighborBlocks");
    var ov = g == null ? null : AccessTools.Method(g, "BoxesOverlap");
    if (nb == null || ov == null){ fail++; System.Console.WriteLine("FAIL DungeonNeighbor: NeighborBlocks / BoxesOverlap が見つからない"); return; }
    int cases = 0, bad = 0;
    foreach (float dy in new[]{ -300f, -60f, -59.9f, -10f, 0f, 10f, 59.9f, 60f, 300f })
    foreach (bool known in new[]{ false, true }) foreach (bool overlap in new[]{ false, true }){
      if (!known && overlap) continue;
      cases++;
      bool want = Math.Abs(dy) >= 60f ? false : (!known ? true : overlap);
      bool got = (bool)nb.Invoke(null, new object[]{ dy, 60f, known, overlap });
      if (got != want){ bad++; if (bad <= 6) System.Console.WriteLine($"FAIL DungeonNeighbor dy={dy} known={known} overlap={overlap}: got {got} want {want}"); }
    }
    var V = (Func<float,float,float,UnityEngine.Vector3>)((x,y,z) => new UnityEngine.Vector3(x,y,z));
    var boxes = new (UnityEngine.Vector3 c1, UnityEngine.Vector3 h1, UnityEngine.Vector3 c2, UnityEngine.Vector3 h2, bool want, string what)[]{
      (V(0,5000,0), V(10,5,10), V(20,5000,0), V(10,5,10), false, "x で接するだけ"),
      (V(0,5000,0), V(10,5,10), V(19,5000,0), V(10,5,10), true,  "x で 1m 重なる"),
      (V(0,5000,0), V(10,5,10), V(0,5011,0),  V(10,5,10), false, "上下に離れている"),
      (V(0,5000,0), V(10,5,10), V(0,5009,0),  V(10,5,10), true,  "上下に 1m 重なる"),
      (V(0,5000,0), V(10,5,10), V(5,5000,25), V(10,5,10), false, "z で離れている"),
      (V(0,5300,0), V(10,5,10), V(0,5000,0),  V(10,5,10), false, "深い層（300m 上）"),
    };
    foreach (var b in boxes){
      cases++;
      bool got = (bool)ov.Invoke(null, new object[]{ b.c1, b.h1, b.c2, b.h2 });
      if (got != b.want){ bad++; System.Console.WriteLine($"FAIL DungeonNeighbor 箱 {b.what}: got {got} want {b.want}"); }
    }
    var cm = everheim.GetType("Everheim.ChestModel");
    var rr = cm == null ? null : AccessTools.Method(cm, "ResRelative");
    char sep = System.IO.Path.DirectorySeparatorChar;
    foreach (var (tail, want) in new[]{ (@"A\textures\treasure_chest_diff_2k.jpg", "A" + sep + "textures" + sep + "treasure_chest_diff_2k.jpg"), (@"G\scene.gltf", "G" + sep + "scene.gltf") }){
      cases++;
      string got = rr == null ? null : (string)rr.Invoke(null, new object[]{ tail });
      if (got != want){ bad++; System.Console.WriteLine($"FAIL DungeonNeighbor 素材のパス {tail}: got {got} want {want}"); }
    }
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"DungeonNeighbor 隣へ伸ばす判断・箱の重なり・素材のパス: {cases} 通り・食い違い {bad}");
  }
}
