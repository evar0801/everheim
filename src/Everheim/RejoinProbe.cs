using System;
using System.Collections;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 試験の命令 `everheim_rejoin`（tools/e2e/rejoin_hud.txt・2026-11-27）。
    /// 同じ起動のまま「ログアウト → メニュー → 同じワールドへ入り直す」を行い、入り直した後の HUD が雛形の文字のままでないかを見る。
    /// 友人Bの「今ワールドに入った瞬間ホーム画面に戻されてはいろうとしたらこの画面になる」の流れを、録画用のゲームの中で再現する。
    /// 台本の命令はワールドの中で動くので、ログアウトで消える。この命令は場面をまたいで残る物の上で最後まで走り、結果を印の行で出す:
    ///   REJOIN_MENU_OK（メニューへ戻れた）／REJOIN_SPAWN_OK（入り直してキャラが出た）／REJOIN_HUD_OK・REJOIN_HUD_NG …（HUD が動いているか）／REJOIN_FAIL …（途中で止まった）
    /// </summary>
    internal sealed class RejoinProbe : MonoBehaviour
    {
        internal const string Tag = "[Everheim/入り直し試験] ";
        private static RejoinProbe _running;

        internal static void Begin()
        {
            if (_running != null) { Plugin.Log.LogWarning(Tag + "もう走っている"); return; }
            var host = new GameObject("Everheim_RejoinProbe");
            DontDestroyOnLoad(host);
            _running = host.AddComponent<RejoinProbe>();
        }

        private void Start() => StartCoroutine(Run());

        private IEnumerator Run()
        {
            Plugin.Log.LogInfo(Tag + "ログアウトする");
            Game.instance.Logout(true, true);
            float t0 = Time.realtimeSinceStartup;
            while (!(FejdStartup.instance != null && ZNet.instance == null))
            {
                if (Time.realtimeSinceStartup - t0 > 120f) { Finish("REJOIN_FAIL メニューへ戻れない（120 秒）"); yield break; }
                yield return null;
            }
            Plugin.Log.LogInfo("REJOIN_MENU_OK");
            yield return new WaitForSecondsRealtime(4f);   // ローダーの窓（落ち着いて 1.5 秒）を待ってから入る
            if (UnifiedPopup.IsVisible()) { try { UnifiedPopup.Pop(); } catch (Exception) { } }
            Plugin.Log.LogInfo(Tag + "同じワールドへ入り直す");
            try { FejdStartup.instance.OnWorldStart(); }
            catch (Exception e) { Finish("REJOIN_FAIL 入り直せない: " + e.Message); yield break; }
            t0 = Time.realtimeSinceStartup;
            while (Player.m_localPlayer == null || Hud.instance == null)
            {
                if (Time.realtimeSinceStartup - t0 > 240f) { Finish("REJOIN_FAIL キャラが出ない（240 秒）"); yield break; }
                yield return null;
            }
            Plugin.Log.LogInfo("REJOIN_SPAWN_OK");
            yield return new WaitForSecondsRealtime(5f);
            Finish(Check());
        }

        /// <summary>雛形の文字（"Something"・"Equipping Sword" の帯・"Horse" の体力）が残っていないか。Hud.Update が回ると消える。</summary>
        private static string Check()
        {
            Hud h = Hud.instance;
            if (h == null) return "REJOIN_HUD_NG Hud が無い";
            string hover = h.m_hoverName != null ? h.m_hoverName.text : "(null)";
            bool action = h.m_actionBarRoot != null && h.m_actionBarRoot.activeSelf;
            bool mount = h.m_mountPanel != null && h.m_mountPanel.activeSelf && Player.m_localPlayer != null && !Player.m_localPlayer.IsRiding();
            bool loading = h.m_loadingScreen != null && h.m_loadingScreen.gameObject.activeSelf && h.m_loadingScreen.alpha > 0.5f;
            if (hover == "Something" || action || mount || loading)
                return $"REJOIN_HUD_NG 雛形のまま hover={hover} 行動の帯={action} 乗り物={mount} 読み込みの幕={loading}";
            return "REJOIN_HUD_OK";
        }

        private void Finish(string line)
        {
            if (line.StartsWith("REJOIN_HUD_OK", StringComparison.Ordinal)) Plugin.Log.LogInfo(line);
            else Plugin.Log.LogWarning(line);
            _running = null;
            Destroy(gameObject);
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    internal static class RejoinProbe_InitTerminal
    {
        private static void Postfix()
        {
            try
            {
                new Terminal.ConsoleCommand("everheim_rejoin", "試験: ログアウトして同じワールドへ入り直し、HUD が雛形のままでないかを見る（REJOIN_HUD_OK）",
                    a =>
                    {
                        if (Game.instance == null || ZNet.instance == null || !ZNet.instance.IsServer()) { a.Context?.AddString("ワールドを自分で立てているときだけ使える"); return; }
                        RejoinProbe.Begin();
                    });
            }
            catch (Exception e) { FirstN.Log("rejoin_cmd", 3, RejoinProbe.Tag + "命令を足せなかった: " + e.Message); }
        }
    }
}
