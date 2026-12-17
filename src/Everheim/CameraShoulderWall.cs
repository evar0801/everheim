using System;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ダンジョンの中で、カメラが壁を抜けて外が見えるのを止める（2026-11-28）。
    ///
    /// 作者:「後ダンジョンの外が見える。厚みを増やすべき？」（画面: 沼の墓の通路。右の壁の模様が粗く大写しになり、その右に外の明るさ）
    /// 根（段B: assembly_valheim の GameCamera を ilspycmd で読んだ）:
    ///   GameCamera.GetCameraPosition は、目の位置を肩の右へずらした点（GetOffsetedEyePos）から後ろへカメラを引き、
    ///   CollideRay2 → RayTestPoint が「ずらした点」と「目」から SphereCast（半径 m_raycastWidth 0.35）して壁で止める。
    ///   ずらした点そのものが壁の向こう（または壁から 0.35m 以内）にあると、Unity の SphereCast は始めから重なった当たりを返さないので壁が見つからない。
    ///   目からの SphereCast で壁が見つかっても、壁まで 2m 以上あると Lerp で「ずらした点の側」の位置が使われ、カメラは壁の外に出る。
    ///   狭い通路で右の壁に寄ると起きる（壁の模様が大写しで粗いのは、カメラが壁の面にほぼ触れているため）。
    ///   壁を厚くしても、カメラが入った先の面は裏向きで描かれないので透ける（直しにならない）。
    /// 直し: CollideRay2 の前に、目→ずらした点の間に壁があれば、ずらした点を壁の手前（半径＋5cm）まで引き戻す。ダンジョンの高さ（DungeonY より上）だけ。
    /// </summary>
    internal static class CameraShoulderWall
    {
        internal const float DungeonY = 1000f;
        internal const float Margin = 0.05f;

        /// <summary>目からずらした点までの長さ len・壁までの距離 hit・半径 width から、引き戻した後の長さ。壁が無い（hit &lt; 0）なら len のまま。</summary>
        internal static float Pull(float len, float hit, float width)
        {
            if (hit < 0f) return len;
            return Mathf.Min(len, Mathf.Max(0f, hit - width - Margin));
        }
    }

    [HarmonyPatch(typeof(GameCamera), "CollideRay2")]
    public static class GameCamera_CollideRay2_ShoulderWall
    {
        private static void Prefix(GameCamera __instance, Vector3 eyePos, ref Vector3 offsetedEyePos)
        {
            try
            {
                if (eyePos.y < CameraShoulderWall.DungeonY) return;
                Vector3 d = offsetedEyePos - eyePos;
                float len = d.magnitude;
                if (len < 0.01f) return;
                Vector3 dir = d / len;
                float w = __instance.m_raycastWidth;
                float hit = Physics.Raycast(eyePos, dir, out RaycastHit h, len + w + CameraShoulderWall.Margin, __instance.m_blockCameraMask, QueryTriggerInteraction.Ignore) ? h.distance : -1f;
                float to = CameraShoulderWall.Pull(len, hit, w);
                if (to < len) offsetedEyePos = eyePos + dir * to;
            }
            catch (Exception e) { FirstN.Log("cam_shoulder_wall", 3, $"[Everheim/カメラ] 肩の点を引き戻す途中で落ちた: {e.Message}"); }
        }
    }
}
