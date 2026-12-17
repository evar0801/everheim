using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    // 351_ShaderFix — その PC で動かない塗り方（シェーダー）を、動く同じ名前の物か近い物に差し替える（2026-11-27）
    //
    // 2026-11-27 作者「modのキツネと魔法modの羊のテクスチャがおかしい。改善して。」（Mac の友人の画面。ピンク一色の体）
    //            作者「まだまだいろんなmodで発生しているから」
    // 原因（段B・UnityPy で mod の束を全部読んだ）: 25 本の mod の束のシェーダーは D3D11・GLES・OpenGLCore・Vulkan の分しか無く、
    // Metal（Mac）の分が無い。Mac では塗れずにピンクになる。そのうち 38 種はゲーム本体に同じ名前がある（Custom/Creature・Standard・
    // Legacy の粒子など）ので、ゲームが持っている Metal の物へ付け替えれば元の見た目に戻る。無い名前は、名前から近い物を選ぶ（Pick）。
    // 見る範囲: 読み込まれている全部の材質（Resources.FindObjectsOfTypeAll<Material>）。起動の時と、その後10秒ごと
    // （場所の束・効果など後から読み込まれる物を拾う）。Direct3D の PC（Windows の既定）とサーバーでは何もしない。
    // 2026-11-30 作者「Macだと反映されないテクスチャがたくさんある」→ 描けないのに isSupported が true になる物（予備に落ちた物）も直す。
    // 判断は ShaderFixRules.cs、材質を触るのは ShaderFixApply.cs、数えた表は docs/research/mac_shader_table.md
    internal static class ShaderFixConfig
    {
        internal const string Section = "351_ShaderFix";
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> SweepSec;

        internal static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true,
                "true にすると、その PC の描画（Mac の Metal など）で動かないシェーダーを使う mod の見た目（ピンク一色になる物）を、" +
                "ゲームが持っている同じ名前のシェーダーか、近い標準のシェーダーに差し替える。動くシェーダーには触らない。");
            SweepSec = c.Bind(Section, "SweepSec", 10f,
                "後から読み込まれた物を見直す間隔（秒）。動かないシェーダーがある PC だけで見直す。0 で見直さない（起動の時だけ）。");
        }
    }

    internal static class ShaderFix
    {
        internal const string Tag = ShaderFixApply.Tag;
        internal static bool Active => ShaderFixApply.Active;

        internal static void Sweep(string where, bool full = true)
        {
            if (ShaderFixConfig.Enabled == null || !ShaderFixConfig.Enabled.Value) return;
            ShaderFixApply.Info = x => Plugin.Log.LogInfo(x);
            ShaderFixApply.Warn = x => Plugin.Log.LogWarning(x);
            ShaderFixApply.Sweep(where, full);
        }
    }

    /// <summary>後から読み込まれた物の見直し（動かないシェーダーを見つけた PC だけ）。Plugin の GameObject に付ける。</summary>
    internal class ShaderFixRunner : MonoBehaviour
    {
        private float _next;

        private void Update()
        {
            if (!ShaderFix.Active || ShaderFixConfig.SweepSec == null) return;
            float sec = ShaderFixConfig.SweepSec.Value;
            if (sec <= 0f || Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + Mathf.Max(2f, sec);
            try { ShaderFix.Sweep("見直し", false); }
            catch (Exception e) { Plugin.Log.LogWarning($"{ShaderFix.Tag} 見直しで落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ShaderFix_ZNetScene_Awake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try { ShaderFix.Sweep("ZNetScene"); }
            catch (Exception e) { Plugin.Log.LogWarning($"{ShaderFix.Tag} ZNetScene で落ちた: {e}"); }
        }
    }

    [HarmonyPatch(typeof(FejdStartup), "Start")]
    public static class ShaderFix_FejdStartup_Start
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try { ShaderFix.Sweep("タイトル画面"); }
            catch (Exception e) { Plugin.Log.LogWarning($"{ShaderFix.Tag} タイトル画面で落ちた: {e}"); }
        }
    }

    // ほかの mod の塗り替え（PieceManager の MaterialReplacer）は ZoneSystem.Start の後置きで、読み込まれた束から名前で最初に見つけた物
    // （Mac では描けない写しのことがある）へ替える。その後にもう一度見る。
    [HarmonyPatch(typeof(ZoneSystem), "Start")]
    public static class ShaderFix_ZoneSystem_Start
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try { ShaderFix.Sweep("ZoneSystem"); }
            catch (Exception e) { Plugin.Log.LogWarning($"{ShaderFix.Tag} ZoneSystem で落ちた: {e}"); }
        }
    }
}
