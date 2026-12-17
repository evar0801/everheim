using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ダンジョンの中に Everheim が置いた目印（下り口・上り口・転移の口の松明と鉄格子・部屋の灯り）は、壊しても取り壊しても素材を落とさない（2026-11-28）。
    ///
    /// 作者:「ウィスプのたいまつの設置をやめて。ユグドラシルの枝とウィスプのスキップになってるよ。」
    /// 友人C（2026-11-27 17:09）:「鉄とウィスプとユグドラシルゲット！！！落ちてた！ラッキー」
    ///   目印は作れる品（piece_groundtorch_* と iron_grate）をそのまま置いていて、壊すと Piece.DropResources が作る素材を落とした。
    ///   黒い森のダンジョンで、鉄（沼）とユグドラシル・ウィスプ（霧の地）が先に手に入っていた。
    /// 見分け方: 持ち主が無い（GetCreator()==0）・ダンジョンの高さ（DungeonY より上）・目印に使う名前のどれか。
    ///   人が建てた物には持ち主が付くので外れる。霧の地の坑道のドヴェルグの木材（壊して木を取るバニラの戦利品）は名前で外れる。
    /// 目印は見た目だけで、口の働きは生成器の ZDO の座標（evh_dd_m*）で持つ。壊されても口は効く。
    /// </summary>
    internal static class DungeonMarkerNoDrop
    {
        internal const string Tag = "[Everheim/ダンジョンの目印]";
        internal const float DungeonY = 1000f;

        /// <summary>目印に使う名前（設定の候補と、前に置いていたもの）。</summary>
        internal static HashSet<string> Names()
        {
            var set = new HashSet<string>(StringComparer.Ordinal)
            {
                "piece_groundtorch", "piece_groundtorch_mist", "piece_groundtorch_wood", "piece_groundtorch_blue", "piece_groundtorch_green",
                "iron_grate", "CastleKit_groundtorch",
            };
            foreach (string v in new[]
            {
                DeepDungeonConfig.DownPrefab?.Value, DeepDungeonConfig.UpPrefab?.Value, DeepLayoutConfig.UpOnePrefab?.Value,
                DeepDungeonConfig.EdgeOpenPrefab?.Value, DeepDungeonConfig.EdgeLockedPrefab?.Value,
            })
                foreach (string n in (v ?? "").Split(','))
                    if (n.Trim().Length > 0) set.Add(n.Trim());
            return set;
        }

        private static HashSet<string> _names;

        internal static bool Is(string prefab, long creator, float y, HashSet<string> names)
            => creator == 0L && y > DungeonY && prefab != null && names.Contains(prefab);

        internal static bool Is(Piece p)
        {
            if (p == null) return false;
            if (_names == null) _names = Names();
            return Is(Utils.GetPrefabName(p.gameObject), p.GetCreator(), p.transform.position.y, _names);
        }
    }

    [HarmonyPatch(typeof(Piece), nameof(Piece.DropResources))]
    public static class Piece_DropResources_DungeonMarker
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Piece __instance)
        {
            try
            {
                if (!DungeonMarkerNoDrop.Is(__instance)) return true;
                FirstN.Log("dd_marker_nodrop", 3, $"{DungeonMarkerNoDrop.Tag} {Utils.GetPrefabName(__instance.gameObject)} の素材を落とさなかった");
                return false;
            }
            catch (Exception e) { FirstN.Log("dd_marker_nodrop_err", 3, $"{DungeonMarkerNoDrop.Tag} 判定で落ちた: {e.Message}"); return true; }
        }
    }
}
