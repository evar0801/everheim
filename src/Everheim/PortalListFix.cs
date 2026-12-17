using System;
using System.Collections;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 275_PortalList — 壊したポータルが XPortal の接続先に残るのを、すぐ消す（2026-11-19）。
    ///
    /// 作者の言葉:「さっき立てたポータルが壊したのに接続先として出てしまう。選んで通っても何もならない。時間経過で治るけど、紛らわしいので、すぐ消えるようにしたい。」
    ///
    /// 原因（XPortal 1.x を逆コンパイルして確認）:
    ///   XPortal は WearNTear.Destroy の前置きで「手元の一覧にあるポータルなら」サーバーへ外す依頼を送る。手元の一覧に無いと
    ///   「XPortal does not know it」で何もしない。Everheim が島へ飛ぶ前に自動で建てるポータル（BlackForestScatter.PlaceHomePortal）は
    ///   Player.PlacePiece を通らないので XPortal に知らされず、壊しても外す依頼が飛ばない。サーバーの一覧は、誰かが入る・
    ///   接続先の無いポータルに触れる、などで ZDO から作り直すまで残っていた（「時間経過で治る」）。
    /// 直し:
    ///   ポータル（TeleportWorld を持つ物）が壊れたら、壊れた ZDO がサーバーへ届くのを待ってから（DelaySeconds）、XPortal の
    ///   「一覧を作り直して」（XPortal_SyncRequest）をサーバーへ送る。サーバーは ZDO の一覧から作り直し、全員へ配る。
    ///   ポータルを自動で建てたときも同じく送る（建てた直後から接続先に出る）。XPortal が入っていなければ何もしない。
    /// </summary>
    internal static class PortalListConfig
    {
        public const string Section = "275_PortalList";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> DelaySeconds;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "ポータルを壊した・自動で建てたら、XPortal の接続先の一覧をすぐ作り直させる。各自の端末の設定。");
            DelaySeconds = c.Bind(Section, "DelaySeconds", 2.5f, "壊れたことがサーバーへ届くのを待つ秒数。");
        }
    }

    internal static class PortalListFix
    {
        private const string Tag = "[Everheim/ポータルの一覧]";
        private const string Rpc = "XPortal_SyncRequest";
        private static bool? _have;
        private static readonly System.Reflection.MethodInfo ServerPeer = AccessTools.Method(typeof(ZRoutedRpc), "GetServerPeerID");

        private static bool HaveXPortal()
        {
            if (_have == null)
            {
                _have = false;
                foreach (var kv in BepInEx.Bootstrap.Chainloader.PluginInfos)
                    if (kv.Key.IndexOf("XPortal", StringComparison.OrdinalIgnoreCase) >= 0) { _have = true; break; }
            }
            return _have.Value;
        }

        /// <summary>少し待ってから、サーバーへ一覧の作り直しを頼む。</summary>
        internal static void RequestLater(string why)
        {
            if (PortalListConfig.Enabled == null || !PortalListConfig.Enabled.Value || !HaveXPortal()) return;
            if (Game.instance == null || ZRoutedRpc.instance == null || ZNet.instance == null) return;
            Game.instance.StartCoroutine(Send(why));
        }

        private static IEnumerator Send(string why)
        {
            yield return new WaitForSeconds(Mathf.Max(0.5f, PortalListConfig.DelaySeconds.Value));
            if (ZRoutedRpc.instance == null || ZNet.instance == null) yield break;
            try
            {
                long server = ZNet.instance.IsServer() ? ZNet.GetUID() : (long)ServerPeer.Invoke(ZRoutedRpc.instance, null);
                ZRoutedRpc.instance.InvokeRoutedRPC(server, Rpc, "Everheim: " + why);
                Plugin.Log.LogInfo($"{Tag} 一覧の作り直しを頼んだ（{why}）");
            }
            catch (Exception e) { FirstN.Log("portal_list", 3, $"{Tag} 頼めなかった: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(WearNTear), "Destroy")]
    internal static class PortalListFix_Destroy
    {
        private static void Postfix(WearNTear __instance)
        {
            try
            {
                if (__instance == null || __instance.GetComponent<TeleportWorld>() == null) return;
                PortalListFix.RequestLater("ポータルが壊れた");
            }
            catch (Exception e) { FirstN.Log("portal_list_d", 3, $"[Everheim/ポータルの一覧] {e.Message}"); }
        }
    }
}
