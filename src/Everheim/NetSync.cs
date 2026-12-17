using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 人が増えると重い・同期がおかしい、の手当て（2026-11-18）。
    ///
    /// 作者の言葉:「他のプレイヤーが参加しているとき、何かおかしいぐらいに重い。描画もおかしいらしく、同期が変になっていると思われる。」
    ///
    /// バニラ 1.0 を逆コンパイルして分かったこと（ZSteamSocket.RegisterGlobalCallbacks・ZDOMan.SendZDOs）:
    ///   - 専用サーバーは Steam の送る速さの下限と上限を、どちらも 153600（毎秒150KB）に固定している。
    ///   - 1人に送る物（ZDO）は、送り待ちが 10240 バイトを超えるとその回は送らず、1回に詰めるのも 10240 バイトまで。
    ///   mod で生き物・品・建物の持つデータが増えると、この2つの上限に当たり、位置の更新が遅れて相手や生き物が跳んで見える。
    /// ここでは、Steam の送る速さの上限と、送り待ちの線を設定で引き上げる。
    /// 60秒ごとに、上限に当たった回数と送り待ちの最大をログに出す（効いたかの前→後を見るため）。
    /// サーバーの設定（サーバーの cfg が効く。クライアントからサーバーへ送る側には効かない）。
    /// </summary>
    internal static class NetSyncConfig
    {
        public const string Section = "262_NetSync";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<int> SendRateMinKB;
        public static ConfigEntry<int> SendRateMaxKB;
        public static ConfigEntry<int> QueueKB;
        public static ConfigEntry<bool> Log;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true, "送る速さと送り待ちの線を引き上げる（専用サーバーで効く）。");
            SendRateMinKB = config.Bind(Section, "SendRateMinKB", 150, "Steam の送る速さの下限（KB/秒）。バニラは 150。");
            SendRateMaxKB = config.Bind(Section, "SendRateMaxKB", 1024, "Steam の送る速さの上限（KB/秒）。バニラは 150。回線の上りより大きくしても、Steam が詰まりを見て下げる。");
            QueueKB = config.Bind(Section, "QueueKB", 32, "1人あたりの送り待ちの線と、1回に詰める量（KB）。バニラは 10。");
            Log = config.Bind(Section, "Log", true, "人がいる間、60秒ごとに送りの詰まりをログへ出す。");
        }
    }

    internal static class NetSync
    {
        private const string Tag = "[NetSync]";
        internal static int Limit()
        {
            return NetSyncConfig.Enabled != null && NetSyncConfig.Enabled.Value
                ? Math.Max(10240, NetSyncConfig.QueueKB.Value * 1024) : 10240;
        }

        /// <summary>Steamworks を参照に持たないので、反射で SteamGameServerNetworkingUtils.SetConfigValue を呼ぶ。</summary>
        internal static void ApplySendRate()
        {
            if (NetSyncConfig.Enabled == null || !NetSyncConfig.Enabled.Value) return;
            try
            {
                var utils = AccessTools.TypeByName("Steamworks.SteamGameServerNetworkingUtils");
                var eValue = AccessTools.TypeByName("Steamworks.ESteamNetworkingConfigValue");
                var eScope = AccessTools.TypeByName("Steamworks.ESteamNetworkingConfigScope");
                var eType = AccessTools.TypeByName("Steamworks.ESteamNetworkingConfigDataType");
                if (utils == null || eValue == null || eScope == null || eType == null)
                {
                    Plugin.Log.LogWarning($"{Tag} Steamworks の型が見つからない。送る速さは変えていない");
                    return;
                }
                var set = utils.GetMethod("SetConfigValue", new[] { eValue, eScope, typeof(IntPtr), eType, typeof(IntPtr) });
                object global = Enum.Parse(eScope, "k_ESteamNetworkingConfig_Global");
                object int32 = Enum.Parse(eType, "k_ESteamNetworkingConfig_Int32");
                int min = Math.Max(16, NetSyncConfig.SendRateMinKB.Value) * 1024;
                int max = Math.Max(min, NetSyncConfig.SendRateMaxKB.Value * 1024);
                Set(set, Enum.Parse(eValue, "k_ESteamNetworkingConfig_SendRateMin"), global, int32, min);
                Set(set, Enum.Parse(eValue, "k_ESteamNetworkingConfig_SendRateMax"), global, int32, max);
                Plugin.Log.LogInfo($"{Tag} Steam の送る速さ {min / 1024}〜{max / 1024}KB/秒（バニラは 150 固定）・送り待ちの線 {Limit() / 1024}KB（バニラは 10）");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{Tag} 送る速さを変えられなかった: {e.Message}");
            }
        }

        private static void Set(MethodInfo set, object key, object scope, object type, int value)
        {
            var h = GCHandle.Alloc(value, GCHandleType.Pinned);
            try { set.Invoke(null, new object[] { key, scope, IntPtr.Zero, type, h.AddrOfPinnedObject() }); }
            finally { h.Free(); }
        }

        // ---- 60秒ごとの記録 ----
        private static float _nextSample, _nextLog;
        private static int _samples, _overLine, _maxQueue, _maxRate;

        internal static void Tick()
        {
            if (NetSyncConfig.Log == null || !NetSyncConfig.Log.Value || ZNet.instance == null || !ZNet.instance.IsServer()) return;
            var peers = ZNet.instance.GetPeers();
            if (peers == null || peers.Count == 0) { _nextLog = Time.unscaledTime + 60f; return; }
            float now = Time.unscaledTime;
            if (now >= _nextSample)
            {
                _nextSample = now + 0.5f;
                int line = Limit();
                foreach (var p in peers)
                {
                    if (p?.m_socket == null) continue;
                    int q = p.m_socket.GetSendQueueSize();
                    _samples++;
                    if (q > line) _overLine++;
                    if (q > _maxQueue) _maxQueue = q;
                    int r = p.m_socket.GetCurrentSendRate();
                    if (r > _maxRate) _maxRate = r;
                }
            }
            if (now >= _nextLog)
            {
                if (_samples > 0)
                    Plugin.Log.LogInfo($"{Tag} {DateTime.Now:HH:mm:ss} 60秒: {peers.Count}人・送り待ちが線を超えた {_overLine}/{_samples} 回・送り待ちの最大 {_maxQueue / 1024}KB（線 {Limit() / 1024}KB）・送る速さの最大 {_maxRate / 1024}KB/秒");
                _nextLog = now + 60f;
                _samples = _overLine = _maxQueue = _maxRate = 0;
            }
        }
    }

    [HarmonyPatch(typeof(ZSteamSocket), "RegisterGlobalCallbacks")]
    internal static class NetSyncSendRatePatch
    {
        private static void Postfix() => NetSync.ApplySendRate();
    }

    [HarmonyPatch(typeof(ZDOMan), "SendZDOs")]
    internal static class NetSyncQueuePatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            var limit = AccessTools.Method(typeof(NetSync), nameof(NetSync.Limit));
            int n = 0;
            foreach (var ci in code)
            {
                if ((ci.opcode == OpCodes.Ldc_I4 || ci.opcode == OpCodes.Ldc_I4_S) && ci.operand is int v && v == 10240)
                {
                    n++;
                    ci.opcode = OpCodes.Call;   // ラベルを残すため、命令をそのまま書き換える
                    ci.operand = limit;
                }
                yield return ci;
            }
            if (n != 2) Plugin.Log.LogWarning($"[NetSync] SendZDOs の 10240 が {n} 箇所（想定は2）。ゲームの更新で形が変わった");
        }
    }

    [HarmonyPatch(typeof(ZNet), "Update")]
    internal static class NetSyncTickPatch
    {
        private static void Postfix() => NetSync.Tick();
    }
}
