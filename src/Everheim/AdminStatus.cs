using System;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 自分が管理者かを、サーバーに直接聞く（2026-11-14）。
    ///
    /// 作者の言葉:「重要task.F10押しても権限がないといわれる。」
    ///
    /// 真因: バニラの ZNet.LocalPlayerIsAdminOrHost は、サーバーから届く名簿（RPC "AdminList"）を見る。
    ///   ところがサーバーがその名簿を送るのは接続の最初の1回だけで、その時点ではまだ相手が「準備できた」になっていないので、名簿は届かない（空のまま）。
    ///   サーバー側の判定（ZNet.IsAdmin(相手の名前)）は正しく「管理者」を返している（Jotunn のログ「Received admin status from server: Admin」）。
    /// 直し: 入ったとき（と60秒ごと）にサーバーへ「自分は管理者か」を聞き、サーバーが adminlist.txt と照らした答えを返す。
    ///   ゲームモード（116_GameModes）と DevInbox はこの答えを使う。
    /// </summary>
    internal static class AdminStatus
    {
        private const string RpcAsk = "Everheim_AdminAsk";
        private const string RpcIs = "Everheim_AdminIs";

        private static bool _registered;
        private static bool _admin;
        private static ZNet _for;        // 答えをもらった接続（別のサーバーへ入り直したら捨てる）
        private static float _askedAt = -999f;

        /// <summary>ホスト・サーバー自身・サーバーが管理者と答えた人。</summary>
        internal static bool LocalIsAdmin()
        {
            ZNet z = ZNet.instance;
            if (z == null) return false;
            if (z.IsServer()) return true;
            if (_for == z && _admin) return true;
            try { return z.LocalPlayerIsAdminOrHost(); }   // バニラの名簿が届いている場合
            catch { return false; }
        }

        internal static void Register()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.Register(RpcAsk, new Action<long>(RPC_Ask));
            ZRoutedRpc.instance.Register(RpcIs, new Action<long, bool>(RPC_Is));
            _registered = true;
            _for = null;
            _admin = false;
            _askedAt = -999f;
        }

        /// <summary>入ったあと・60秒ごとにサーバーへ聞く。</summary>
        internal static void Tick()
        {
            ZNet z = ZNet.instance;
            if (!_registered || z == null || z.IsServer() || ZRoutedRpc.instance == null) return;
            if (Time.time - _askedAt < 60f) return;
            _askedAt = Time.time;
            ZNetPeer server = z.GetServerPeer();
            if (server == null) return;
            ZRoutedRpc.instance.InvokeRoutedRPC(server.m_uid, RpcAsk);
        }

        // サーバーで走る
        private static void RPC_Ask(long sender)
        {
            try
            {
                ZNet z = ZNet.instance;
                if (z == null || !z.IsServer()) return;
                ZNetPeer peer = z.GetPeer(sender);
                bool admin = peer != null && peer.m_socket != null && z.IsAdmin(peer.m_socket.GetHostName());
                ZRoutedRpc.instance.InvokeRoutedRPC(sender, RpcIs, admin);
            }
            catch (Exception e) { FirstN.Log("admin_ask", 3, $"[AdminStatus] 管理者の問い合わせで落ちた: {e.Message}"); }
        }

        // 自分の端末で走る
        private static void RPC_Is(long sender, bool admin)
        {
            bool changed = _for != ZNet.instance || _admin != admin;
            _admin = admin;
            _for = ZNet.instance;
            if (changed) Plugin.Log.LogInfo($"[AdminStatus] サーバーの答え: {(admin ? "管理者" : "管理者ではない")}");
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    public static class AdminStatus_Game_Start
    {
        private static void Postfix()
        {
            try { AdminStatus.Register(); }
            catch (Exception e) { Plugin.Log.LogWarning($"[AdminStatus] RPC の登録で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class AdminStatus_Player_Update
    {
        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            try { AdminStatus.Tick(); }
            catch (Exception e) { FirstN.Log("admin_tick", 3, $"[AdminStatus] 問い合わせで落ちた: {e.Message}"); }
        }
    }
}
