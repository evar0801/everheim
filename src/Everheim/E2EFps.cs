using System;
using System.Collections;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 録画用のゲーム（E2E）の重さを、関数に時計を差し込まずに数える（LagWatch の代わり・2026-11-27）。
    /// 台本が動いている間だけ、30秒ごとと台本の終わりに1行（SKILLREC_FPS）。tools/ui_shot.py が report.md の「時間」の節にまとめる。
    /// LagWatch は E2E では外した（関数 1648 個に時計が付き、それ自体が重かった）。FpsReport は一人用のゲーム（サーバー役を兼ねる）では動かない。
    /// </summary>
    internal static class E2EFps
    {
        private static bool _on;
        private static float _t0 = -1f, _worst;
        private static int _frames, _gc0;

        internal static bool On => _on;

        /// <summary>台本の `fps <秒> <名前>`（2026-11-29）。ここから数え直し、その秒数の1行をすぐ出す（30秒の区切りに合わせて 65 秒待たなくてよい）。</summary>
        internal static IEnumerator Measure(string arg)
        {
            string[] a = (arg ?? "").Split(new[] { ' ' }, 2, StringSplitOptions.RemoveEmptyEntries);
            float sec = a.Length > 0 && float.TryParse(a[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) ? Mathf.Clamp(v, 3f, 29f) : 20f;
            string name = a.Length > 1 ? a[1].Replace(' ', '_') : "測定";
            _t0 = -1f;
            yield return SkillRecorderHost.WaitAbortable(sec);
            if (_on && _t0 >= 0f) Flush(name);
        }

        /// <summary>この起動で台本を1度でも回したか（台本と台本の間に願望の画面が出て、次の台本の Q のホイールを止めていた・2026-11-30）。</summary>
        internal static bool Ever { get; private set; }

        internal static void Begin()
        {
            _on = true; Ever = true; _t0 = -1f;
            // 台本より前に出ていた窓（願望・更新）は閉じてから始める
            try { for (int i = 0; i < 5 && UnifiedPopup.IsAvailable() && UnifiedPopup.IsVisible(); i++) { UnifiedPopup.Pop(); Plugin.Log.LogInfo(SkillRecorder.Tag + "uiscript: 台本の頭で、出ていた窓を閉じた"); } }
            catch (Exception e) { Plugin.Log.LogInfo(SkillRecorder.Tag + "uiscript: 出ていた窓を閉じられない: " + e.Message); }
        }

        internal static void End()
        {
            if (_on && _t0 >= 0f && Time.realtimeSinceStartup - _t0 >= 3f) Flush("台本の終わり");
            _on = false;
            _t0 = -1f;
        }

        /// <summary>毎フレーム1回（SkillRecorderHost.Update の頭）。</summary>
        internal static void Tick()
        {
            if (!_on) return;
            float now = Time.realtimeSinceStartup;
            if (_t0 < 0f) { _t0 = now; _frames = 0; _worst = 0f; _gc0 = GC.CollectionCount(0); return; }
            _frames++;
            float dt = Time.unscaledDeltaTime;
            if (dt > _worst) _worst = dt;
            if (now - _t0 >= 30f) Flush("30秒");
        }

        private static void Flush(string what)
        {
            float now = Time.realtimeSinceStartup;
            float span = Mathf.Max(0.001f, now - _t0);
            int chars = 0;
            try { chars = Character.GetAllCharacters().Count; } catch (Exception) { }
            Plugin.Log.LogInfo($"{SkillRecorder.Tag}SKILLREC_FPS {what} 平均 {_frames / span:0.#} fps・最悪 {_worst * 1000f:0}ms・生き物 {chars} 体（上下に離れて止めている {DeepFreeze.FrozenCount}）・GC {GC.CollectionCount(0) - _gc0} 回");
            _t0 = now; _frames = 0; _worst = 0f; _gc0 = GC.CollectionCount(0);
        }
    }

    /// <summary>
    /// 台本の間だけ、遠くへの転移の決まった待ち（8秒）を切り上げる（2026-11-29 作者「時短できそうなところはあなたが要チェックして改善し続けてね」）。
    /// 着いたかの判定（IsAreaReady と床）はバニラのまま見る。縮めるのは、そろっていても待つ分だけ。
    /// </summary>
    [HarmonyPatch(typeof(Player), "UpdateTeleport")]
    internal static class E2EQuickTravel
    {
        private static void Prefix(Player __instance, ref float ___m_teleportTimer, bool ___m_teleporting, bool ___m_distantTeleport, Vector3 ___m_teleportTargetPos)
        {
            if (!E2EFps.On || !___m_teleporting || !___m_distantTeleport || __instance != Player.m_localPlayer) return;
            if (___m_teleportTimer < 3f || ___m_teleportTimer >= 8f) return;
            if (ZNetScene.instance != null && ZNetScene.instance.IsAreaReady(___m_teleportTargetPos)) ___m_teleportTimer = 8f;
        }
    }
}
