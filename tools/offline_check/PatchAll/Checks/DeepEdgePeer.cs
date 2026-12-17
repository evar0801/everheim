// 値の試験 DeepEdgePeer（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// ダンジョンを隣のゾーンへ伸ばすか（DungeonGrow.NeighborBlocks・2026-11-26 task5）と、箱の素材のパス（ChestModel.ResRelative・task4）。
  /// 見本: 高さが clearY 以上離れていれば止めない／隣の部屋が分からなければ止める／分かれば重なるときだけ止める。
  // 端の口の相手の墓の選び方（DeepEdge.PickPeer）。自分の墓（層は真上に積む）を外し、相手の場所にいちばん近い 100m 以内の1層目。
  // 2026-11-27 の E2E 2回目: 相手の墓が 81m 先で読み込まれておらず、前の作り（100m 以内の最初の1層目）が自分を選び、自分の層5の入口へ戻した。
  static void DeepEdgePeer(Assembly everheim){
    var t = everheim.GetType("Everheim.DeepEdge");
    var m = t == null ? null : AccessTools.Method(t, "PickPeer");
    if (m == null){ fail++; System.Console.WriteLine("FAIL DeepEdgePeer: DeepEdge.PickPeer が見つからない"); return; }
    var V = (Func<float,float,float,UnityEngine.Vector3>)((x,y,z) => new UnityEngine.Vector3(x,y,z));
    var me = V(-506,5030,-4608); var meL5 = V(-506,6230,-4608); var peer = V(-502,5030,-4689); var tgt = V(-502,32,-4689);
    var cases = new (UnityEngine.Vector3[] roots, UnityEngine.Vector3 from, bool hasFrom, int want, string what)[]{
      (new[]{ me },                 meL5, true,  -1, "相手が読み込まれていない・自分の墓だけ 81m（E2E 2回目の形）"),
      (new[]{ me },                 me,   true,  -1, "1層目から・自分だけ"),
      (new[]{ me, peer },           meL5, true,   1, "相手が読み込まれている"),
      (new[]{ peer, me },           meL5, true,   0, "並びが逆でも相手"),
      (new[]{ V(-502,5030,-4900) }, meL5, true,  -1, "相手が 100m より遠い"),
      (new[]{ V(-502,5030,-4640), peer }, meL5, true, 1, "100m 以内に2つ: 相手の場所に近い方"),
      (new[]{ V(-505.5f,5030,-4608.5f), peer }, meL5, true, 1, "自分の墓（XZ 0.7m＝1m 未満）は外す"),
      (new[]{ me },                 V(0,0,0), false, 0, "from が無いと自分を外せない（100m 以内なら選ぶ）"),
    };
    int n = 0, bad = 0, oldSelf = 0;
    foreach (var c in cases){
      n++;
      int got = (int)m.Invoke(null, new object[]{ new System.Collections.Generic.List<UnityEngine.Vector3>(c.roots), c.from, c.hasFrom, tgt });
      if (got != c.want){ bad++; System.Console.WriteLine($"FAIL DeepEdgePeer {c.what}: got {got} want {c.want}"); }
      // 負の対照: 前の作り（100m 以内の最初の1層目・自分を外さない）
      int old = System.Array.FindIndex(c.roots, r => new UnityEngine.Vector2(r.x - tgt.x, r.z - tgt.z).magnitude < 100f);
      if (c.hasFrom && old >= 0 && new UnityEngine.Vector2(c.roots[old].x - c.from.x, c.roots[old].z - c.from.z).magnitude < 1f) oldSelf++;
    }
    bool ok = bad == 0 && oldSelf >= 2;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"DeepEdgePeer 端の口の相手の墓（自分を外す・近い方）: {n} 通り・食い違い {bad}（前の作りで自分を選ぶ組 {oldSelf}＝負の対照）");
  }
}
