// 値の試験 DungeonMarkerCameraCheck（2026-11-28。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// ダンジョンの目印は素材を落とさない（DungeonMarkerNoDrop.Is・2026-11-28 「ウィスプのたいまつ…ユグドラシルの枝とウィスプのスキップ」）と、
  /// 肩の点を壁の手前へ引き戻す長さ（CameraShoulderWall.Pull・同日「ダンジョンの外が見える」）。
  static void DungeonMarkerCameraCheck(Assembly everheim){
    var tm = everheim.GetType("Everheim.DungeonMarkerNoDrop");
    var mIs = tm == null ? null : AccessTools.Method(tm, "Is", new[]{ typeof(string), typeof(long), typeof(float), typeof(System.Collections.Generic.HashSet<string>) });
    var tc = everheim.GetType("Everheim.CameraShoulderWall");
    var mPull = tc == null ? null : AccessTools.Method(tc, "Pull");
    if (mIs == null || mPull == null){ fail++; System.Console.WriteLine("FAIL DungeonMarkerCamera: Is か Pull が見つからない"); return; }
    var names = new System.Collections.Generic.HashSet<string>{ "piece_groundtorch_mist", "piece_groundtorch", "iron_grate" };
    int cases = 0, bad = 0;
    void Is(string what, string pf, long cr, float y, bool want){ cases++; bool g = (bool)mIs.Invoke(null, new object[]{ pf, cr, y, names }); if (g != want){ bad++; System.Console.WriteLine($"  DungeonMarker {what}: got {g} want {want}"); } }
    void Pull(string what, float len, float hit, float w, float want){ cases++; float g = (float)mPull.Invoke(null, new object[]{ len, hit, w }); if (System.Math.Abs(g - want) > 1e-4f){ bad++; System.Console.WriteLine($"  CameraPull {what}: got {g} want {want}"); } }
    Is("墓の中のウィスプの松明（持ち主なし）", "piece_groundtorch_mist", 0L, 5020f, true);
    Is("墓の中の鉄格子", "iron_grate", 0L, 5020f, true);
    Is("負の対照 人が墓の中に建てた松明", "piece_groundtorch_mist", 12345L, 5020f, false);
    Is("負の対照 地上の持ち主なしの松明", "piece_groundtorch", 0L, 40f, false);
    Is("負の対照 坑道のドヴェルグの木材", "dvergrprops_wood_beam", 0L, 5020f, false);
    Pull("肩の点が壁の向こう", 0.6f, 0.3f, 0.35f, 0f);
    Pull("肩の点の先 0.2m に壁", 0.6f, 0.8f, 0.35f, 0.4f);
    Pull("負の対照 壁が無い", 0.6f, -1f, 0.35f, 0.6f);
    Pull("負の対照 壁が遠い", 0.6f, 2f, 0.35f, 0.6f);
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"DungeonMarkerCamera 目印は素材を落とさない・肩の点の引き戻し: {cases} 通り・食い違い {bad}");
  }
}
