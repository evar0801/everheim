// 値の試験 DungeonObbRule（2026-12-05）: 隣のダンジョンの部屋と重なるかを、回した箱どうしで判定する（DungeonGrow.ObbOverlap・MakeBox・AabbHalf・HalfExtents）
// 期待値は図形から手で書いた（10m 四方を 45° 回すと角が中心から 7.07m・Unity の Y 回り）。old は 12/05 までの式（|rot*size|/2 の軸に沿った箱）の答えを手で書いた。
using System; using System.Collections.Generic; using System.Reflection; using HarmonyLib;
static partial class ValueCheck {
  static void DungeonObbRule(Assembly everheim){
    var g = everheim.GetType("Everheim.DungeonGrow");
    var ob = g == null ? null : AccessTools.Method(g, "ObbOverlap");
    var mk = g == null ? null : AccessTools.Method(g, "MakeBox");
    var ah = g == null ? null : AccessTools.Method(g, "AabbHalf");
    var he = g == null ? null : AccessTools.Method(g, "HalfExtents");
    if (ob == null || mk == null || ah == null || he == null){ fail++; System.Console.WriteLine("FAIL DungeonObbRule: ObbOverlap / MakeBox / AabbHalf / HalfExtents が見つからない"); return; }
    var V = (Func<float,float,float,UnityEngine.Vector3>)((x,y,z) => new UnityEngine.Vector3(x,y,z));
    var h5 = V(5,5,5);
    var cases = new (UnityEngine.Vector3 c1, UnityEngine.Vector3 h1, float y1, UnityEngine.Vector3 c2, UnityEngine.Vector3 h2, float y2, bool want, bool old, string what)[]{
      (V(0,0,0), h5, 0f,  V(9,0,0),       h5, 0f,  true,  true,  "向き 0・x で 1m 重なる"),
      (V(0,0,0), h5, 0f,  V(10,0,0),      h5, 0f,  false, false, "向き 0・接するだけ"),
      (V(0,0,0), h5, 45f, V(0,0,11),      h5, 0f,  true,  false, "45° の四角の角（7.07m）が z の 6m の辺に食い込む"),
      (V(0,0,0), h5, 45f, V(0,0,12.5f),   h5, 0f,  false, false, "45° の角 7.07m・相手の辺 7.5m＝離れている"),
      (V(0,0,0), h5, 45f, V(6.9f,0,6.9f), h5, 45f, true,  false, "両方 45°・斜めに 9.76m（辺どうし 10m）＝重なる"),
      (V(0,0,0), h5, 45f, V(7.2f,0,7.2f), h5, 45f, false, false, "両方 45°・斜めに 10.18m＝離れている"),
      (V(0,0,0), V(6,5,4), 90f, V(9.5f,0,0), h5, 0f, false, false, "90° の通路（x の半分 4m）・9.5m 隣は離れている"),
      (V(0,0,0), V(6,5,4), 90f, V(0,0,10.5f), h5, 0f, true, true,  "90° の通路（z の半分 6m）・10.5m 隣は重なる"),
      (V(0,0,0), h5, 45f, V(0,11,0),      h5, 45f, false, false, "高さで離れている（上下 11m）"),
      (V(0,0,0), V(6,5,4), 22.5f, V(0,0,9.5f), V(6,5,6), 67.5f, true, false, "22.5° の通路と 67.5° の部屋が 9.5m で食い込む"),
    };
    int n = 0, bad = 0, oldDiff = 0;
    foreach (var c in cases){
      n++;
      bool got = (bool)ob.Invoke(null, new object[]{ c.c1, c.h1, c.y1, c.c2, c.h2, c.y2 });
      if (got != c.want){ bad++; System.Console.WriteLine($"FAIL DungeonObbRule {c.what}: got {got} want {c.want}"); }
      bool rev = (bool)ob.Invoke(null, new object[]{ c.c2, c.h2, c.y2, c.c1, c.h1, c.y1 });   // 入れ替えても同じ答え
      if (rev != c.want){ bad++; System.Console.WriteLine($"FAIL DungeonObbRule 入れ替え {c.what}: got {rev} want {c.want}"); }
      if (c.want != c.old) oldDiff++;   // 負の対照: 前の式では見逃していた組
    }
    bool Near3(UnityEngine.Vector3 a, UnityEngine.Vector3 b) => Math.Abs(a.x-b.x) < 0.02f && Math.Abs(a.y-b.y) < 0.02f && Math.Abs(a.z-b.z) < 0.02f;
    void Chk(string what, UnityEngine.Vector3 got, UnityEngine.Vector3 want){ n++; if (!Near3(got, want)){ bad++; System.Console.WriteLine($"FAIL DungeonObbRule {what}: got {got} want {want}"); } }
    // Quaternion.Euler は Unity 本体の中の関数で、この土台では単位の回転を返す。Y 回りの回転は手で組む（q = (0, sin(a/2), 0, cos(a/2))）
    UnityEngine.Quaternion Yq(float deg){ double h = deg * Math.PI / 360.0; return new UnityEngine.Quaternion(0f, (float)Math.Sin(h), 0f, (float)Math.Cos(h)); }
    Chk("囲む箱 10m 四方 45°", (UnityEngine.Vector3)he.Invoke(null, new object[]{ V(10,10,10), Yq(45f) }), V(7.071f,5,7.071f));
    Chk("囲む箱 12×8 の 90°", (UnityEngine.Vector3)he.Invoke(null, new object[]{ V(12,10,8), Yq(90f) }), V(4,5,6));
    Chk("囲む箱 向き 0", (UnityEngine.Vector3)he.Invoke(null, new object[]{ V(12,10,8), UnityEngine.Quaternion.identity }), V(6,5,4));
    var boxT = everheim.GetType("Everheim.DungeonGrow+Box");
    object b45 = mk.Invoke(null, new object[]{ V(1,2,3), V(12,10,8), V(0,45,0) });
    Chk("箱の半分はその部屋の向きのまま", (UnityEngine.Vector3)boxT.GetField("Half").GetValue(b45), V(6,5,4));
    n++; if (Math.Abs((float)boxT.GetField("Yaw").GetValue(b45) - 45f) > 0.01f){ bad++; System.Console.WriteLine("FAIL DungeonObbRule 箱の向き 45°"); }
    Chk("箱を囲む箱 12×8 の 45°", (UnityEngine.Vector3)ah.Invoke(null, new object[]{ b45 }), V(7.071f,5,7.071f));
    object tilt = mk.Invoke(null, new object[]{ V(0,0,0), V(12,10,8), V(90,0,0) });
    // 傾いた部屋の箱の大きさは Quaternion.Euler を通るので、この土台では試せない（向きが 0 になることだけ見る）
    n++; if (Math.Abs((float)boxT.GetField("Yaw").GetValue(tilt)) > 0.01f){ bad++; System.Console.WriteLine("FAIL DungeonObbRule 傾いた部屋の向きは 0"); }
    // 蓋のすき間（DeepLayout.HitsNeighborBox・4m）: 出口から 4m 出る蓋が隣の部屋に届く位置には、普通の部屋を置かない
    var dl = everheim.GetType("Everheim.DeepLayout");
    var hn = dl == null ? null : AccessTools.Method(dl, "HitsNeighborBox");
    if (hn == null){ n++; bad++; System.Console.WriteLine("FAIL DungeonObbRule: DeepLayout.HitsNeighborBox が見つからない"); }
    else {
      var listT = typeof(List<>).MakeGenericType(boxT);
      object Nb(float x, float yaw){ var l = (System.Collections.IList)Activator.CreateInstance(listT); l.Add(mk.Invoke(null, new object[]{ V(x,0,0), V(10,10,10), V(0,yaw,0) })); return l; }
      object me = mk.Invoke(null, new object[]{ V(0,0,0), V(12,10,8), V(0,0,0) });   // x の半分 6m の通路
      foreach (var (x, yaw, want, oldW, what) in new[]{
        (14f, 0f, true,  false, "隣の部屋まで 3m（蓋 4m が届く）"),
        (15.5f, 0f, false, false, "隣の部屋まで 4.5m（蓋が届かない）"),
        (14.5f, 45f, true, false, "45° の隣の角まで 1.43m"),
        (18f, 45f, false, false, "45° の隣の角まで 4.93m") }){
        n++;
        bool got = (bool)hn.Invoke(null, new object[]{ Nb(x, yaw), me });
        if (got != want){ bad++; System.Console.WriteLine($"FAIL DungeonObbRule 蓋のすき間 {what}: got {got} want {want}"); }
        if (want != oldW) oldDiff++;
      }
    }
    bool ok = bad == 0 && oldDiff >= 3;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"DungeonObbRule 隣の部屋の重なりは回した箱どうしで: {n} 通り・食い違い {bad}（前の式が見逃した組 {oldDiff}＝負の対照）");
  }
}
