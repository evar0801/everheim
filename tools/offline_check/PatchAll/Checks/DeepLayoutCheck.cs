// 値の試験 DeepLayoutCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  // 深層の層の大きさと並び（DeepLayout.cs・要件 R1・R2・2026-11-26）: 層の狙いの部屋の数・箱の倍率・レアの確率・入口の部屋の目印の置き場所。
  static void DeepLayoutCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.DeepLayout");
    var tr = t == null ? null : AccessTools.Method(t, "TargetRooms");
    var zm = t == null ? null : AccessTools.Method(t, "ZoneMult");
    var rp = t == null ? null : AccessTools.Method(t, "RarePct");
    var ps = t == null ? null : AccessTools.Method(t, "PickSpots");
    var ints = t == null ? null : AccessTools.Method(t, "Ints");
    var fls = t == null ? null : AccessTools.Method(t, "Floats");
    if (tr == null || zm == null || rp == null || ps == null || ints == null || fls == null){ fail++; System.Console.WriteLine("FAIL DeepLayout: TargetRooms / ZoneMult / RarePct / PickSpots / Ints / Floats が見つからない"); return; }
    int bad = 0, cases = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  DeepLayout {what}: got {got} want {want}"); } }
    void Near(string what, float got, float want){ cases++; if (Math.Abs(got - want) > 0.01f){ bad++; System.Console.WriteLine($"  DeepLayout {what}: got {got:0.###} want {want:0.###}"); } }
    int T(int layer, int cap) => (int)tr.Invoke(null, new object[]{ layer, 85, 10, cap });
    // R1: 1層目 85・深いほど +10・上限150（8層目で届く）
    Eq("1層", T(1, 150), 85); Eq("2層", T(2, 150), 95); Eq("7層", T(7, 150), 145); Eq("8層", T(8, 150), 150); Eq("20層", T(20, 150), 150); Eq("0層は1層と同じ", T(0, 150), 85);
    Eq("負の対照: 上限なしなら8層で155", T(8, 0), 155);
    float Z(int target) => (float)zm.Invoke(null, new object[]{ target, 85, 3.5f });
    Near("箱 85部屋", Z(85), 3.5f); Near("箱 150部屋（√(150/85) 倍）", Z(150), 3.5f * (float)Math.Sqrt(150.0 / 85.0)); Near("箱 340部屋", Z(340), 7f); Near("箱の上限", Z(100000), 8f);
    cases++; if (!(Z(40) < 3.5f)){ bad++; System.Console.WriteLine($"  DeepLayout 負の対照: 狙いが少なければ箱は小さい（{Z(40)}）"); }
    float R(int layer) => (float)rp.Invoke(null, new object[]{ layer, 3f, 6f, 10 });
    Near("レア 1層", R(1), 3f); Near("レア 10層", R(10), 6f); Near("レア 5層", R(5), 3f + 3f * 4f / 9f); Near("レア 20層", R(20), 6f); Near("レア 0層", R(0), 3f);
    // 入口の部屋の目印: 12m 四方の部屋（5×5 の格子・端 0.8）・着く所は真ん中・出口は2か所
    var cand = new List<UnityEngine.Vector2>();
    for (int ix = -2; ix <= 2; ix++) for (int iz = -2; iz <= 2; iz++) cand.Add(new UnityEngine.Vector2(ix * 0.5f * 0.8f * 6f, iz * 0.5f * 0.8f * 6f));
    var conns = new List<UnityEngine.Vector2>{ new UnityEngine.Vector2(6f, 0f), new UnityEngine.Vector2(0f, -6f) };
    var got = (List<int>)ps.Invoke(null, new object[]{ cand, UnityEngine.Vector2.zero, conns, 5f, 3f, 2 });
    cases++;
    bool spotsOk = got.Count == 2 && got.All(i => cand[i].magnitude >= 5f && conns.All(c => (c - cand[i]).magnitude >= 3f)) && (cand[got[0]] - cand[got[1]]).magnitude >= 5f;
    if (!spotsOk){ bad++; System.Console.WriteLine($"  DeepLayout 目印の置き場所（12m の部屋）: {string.Join(" ", got.Select(i => cand[i].ToString()))}"); }
    var small = cand.Select(v => v * (4f / 12f)).ToList();   // 4m 四方の部屋: どこも着く所から 5m に届かない
    var none = (List<int>)ps.Invoke(null, new object[]{ small, UnityEngine.Vector2.zero, conns, 5f, 3f, 2 });
    Eq("負の対照: 4m の部屋には置けない", none.Count, 0);
    Eq("文字の読み取り（整数）", string.Join(",", (int[])ints.Invoke(null, new object[]{ " 85, 10 ,150", new[]{ 1 } })), "85,10,150");
    Eq("負の対照: 読めない文字は既定", string.Join(",", (int[])ints.Invoke(null, new object[]{ "x,y", new[]{ 1, 2 } })), "1,2");
    Eq("文字の読み取り（小数）", string.Join(",", ((float[])fls.Invoke(null, new object[]{ "3, 6.5,10", new[]{ 0f } })).Select(f => f.ToString(System.Globalization.CultureInfo.InvariantCulture))), "3,6.5,10");
    // 出す前の反証の直し（2026-11-26）: 黒い森の墓所の止める数・上りの着く距離・入口の目印の間・近くの別のダンジョンの部屋
    var oc = AccessTools.Method(t, "OvershootCap"); var ul = AccessTools.Method(t, "UpLanding"); var eg = AccessTools.Method(t, "EntranceGap"); var ao = AccessTools.Method(t, "AnyOverlap");
    var boxT = everheim.GetType("Everheim.DungeonGrow+Box");
    if (oc == null || ul == null || eg == null || ao == null || boxT == null){ cases++; bad++; System.Console.WriteLine("  DeepLayout OvershootCap / UpLanding / EntranceGap / AnyOverlap / DungeonGrow.Box が見つからない"); }
    else {
      Eq("止める数 85部屋の墓所", (int)oc.Invoke(null, new object[]{ 85 }), 107); Eq("止める数 150部屋", (int)oc.Invoke(null, new object[]{ 150 }), 188);
      cases++; if (!((int)oc.Invoke(null, new object[]{ 85 }) > 85)){ bad++; System.Console.WriteLine("  DeepLayout 負の対照: 止める数は狙いより大きい（必須の部屋の置ける余地を残す）"); }
      Near("上りの着く距離（移る距離 2.5m）", (float)ul.Invoke(null, new object[]{ 2.5f }), 4.5f); Near("上りの着く距離（移る距離 4.5m）", (float)ul.Invoke(null, new object[]{ 4.5f }), 6.5f);
      cases++; if (!((float)ul.Invoke(null, new object[]{ 4.5f }) > 4.5f + 0.01f)){ bad++; System.Console.WriteLine("  DeepLayout 負の対照: 移る距離が 4.5m なら、4.5m に降ろすと往復する"); }
      Near("入口の目印の間（既定）", (float)eg.Invoke(null, new object[]{ 5f, 2.5f }), 5f); Near("入口の目印の間（移る距離 4m）", (float)eg.Invoke(null, new object[]{ 5f, 4f }), 6.5f);
      var listT = typeof(List<>).MakeGenericType(boxT);
      object OneBox(UnityEngine.Vector3 c, UnityEngine.Vector3 h){ var l = (System.Collections.IList)Activator.CreateInstance(listT); object o = Activator.CreateInstance(boxT); boxT.GetField("Center").SetValue(o, c); boxT.GetField("Half").SetValue(o, h); l.Add(o); return l; }
      bool Hit(object l) => (bool)ao.Invoke(null, new object[]{ l, UnityEngine.Vector3.zero, new UnityEngine.Vector3(5f, 3f, 5f) });
      var h4 = new UnityEngine.Vector3(4f, 3f, 4f);
      Eq("近くの別のダンジョンの部屋と重なる（同じ高さ・8m 隣）", Hit(OneBox(new UnityEngine.Vector3(8f, 0f, 0f), h4)), true);
      Eq("負の対照: 別の深さ（300m 上）の部屋とは重ならない", Hit(OneBox(new UnityEngine.Vector3(8f, 300f, 0f), h4)), false);
      Eq("負の対照: 離れた部屋（20m 隣）とは重ならない", Hit(OneBox(new UnityEngine.Vector3(20f, 0f, 0f), h4)), false);
    }
    if (bad > 0) fail++; else pass++;
    System.Console.WriteLine($"{(bad == 0 ? "PASS" : "FAIL")} DeepLayout 層の部屋の数・箱・レアの確率・目印の置き場所・止める数・上りの着く距離・近くの部屋: {cases} 通り・食い違い {bad}");
  }
}
