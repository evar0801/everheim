using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 友人の端末で出た例外を、出どころつきで専用サーバーのログへ送る（2026-11-19）。
    ///
    /// 作者の言葉:「またバグっているらしいよ。反映できていないかも。」「何方にせよ、原因を絞れるでしょ？」
    /// 友人の画面で作成の一覧が空・箱の中身が出ない・ボタンが無い、が同時に起きたが、友人の LogOutput.log は手元に無い。
    /// → 各クライアントは、Unity の例外・エラーと、Everheim が飲み込んだ例外（箱の画面・作成の一覧の守り）を、
    ///   同じものは1回だけ・1回の接続で最大 20 件まで、サーバーへ送る。サーバーは `[Everheim/端末の例外] <名前>: …` の行でログへ書く。
    /// 送るのは例外の文と、呼び出しの頭の数行だけ（パスや個人の情報は入れない。Unity の stack はクラス名とメソッド名）。
    /// </summary>
    internal static class ClientErrors
    {
        private const string Rpc = "Everheim_ClientError";
        private const int MaxPerConnection = 20;
        private const int MaxChars = 1800;

        private static readonly Queue<string> _queue = new Queue<string>();
        private static readonly HashSet<string> _seen = new HashSet<string>();
        private static int _sent;
        // 重さの知らせは別の枠（2026-11-29）。例外と様子の知らせが20件を使い切り、友人が「重い」と言った時間の重さの記録が1件も届かなかった
        private const int MaxPerf = 16;
        private static readonly Queue<string> _perf = new Queue<string>();
        private static int _sentPerf;
        private static ZNet _for;
        private static bool _hooked;

        internal static void Register()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.Register(Rpc, new Action<long, string>(RPC_Error));
            // 2026-11-21: 友人の知らせが1件も届かなかったので、受け口を開いたかをログで見られるようにした
            if (ZNet.instance != null && ZNet.instance.IsServer())
                Plugin.Log.LogInfo("[Everheim/端末の例外] 受け口を開いた（友人の端末の例外・重さ・箱の様子を受け取る）");
            if (!_hooked)
            {
                Application.logMessageReceived += OnUnityLog;
                _hooked = true;
                LoadCarry();
            }
        }

        private static void OnUnityLog(string condition, string stack, LogType type)
        {
            if (type != LogType.Exception && type != LogType.Error) return;
            try
            {
                ZNet z = ZNet.instance;
                if (z != null && z.IsServer()) return;   // サーバー自身のものは自分のログにある
                // ローダーや他の mod の「Error」の文だけの行（stack が空）は数が多いので、例外と、stack の付いたエラーだけ送る
                if (type == LogType.Error && string.IsNullOrEmpty(stack)) return;
                Enqueue(condition, stack);
            }
            catch (Exception) { }
        }

        /// <summary>例外ではない1行を送る（友人の端末の様子を知るため）。</summary>
        internal static void Note(string line)
        {
            try { Enqueue(line, ""); } catch (Exception) { }
        }

        /// <summary>重さの1行を、例外とは別の枠で送る。</summary>
        internal static void NotePerf(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            if (line.Length > MaxChars) line = line.Substring(0, MaxChars);
            lock (_queue) { if (_perf.Count < MaxPerf) _perf.Enqueue(line); }
        }

        /// <summary>Everheim が飲み込んだ例外を送る（where＝どこで飲み込んだか）。</summary>
        internal static void Report(string where, Exception e)
        {
            if (e == null) return;
            try { Enqueue(where + ": " + e.GetType().Name + ": " + e.Message, e.StackTrace ?? ""); }
            catch (Exception) { }
        }

        private static void Enqueue(string head, string stack)
        {
            string[] lines = (stack ?? "").Replace("\r", "").Split('\n');
            var top = new List<string>();
            foreach (string l in lines)
            {
                string t = l.Trim();
                if (t.Length == 0) continue;
                top.Add(t);
                if (top.Count >= 8) break;
            }
            string key = (head ?? "") + "|" + (top.Count > 0 ? top[0] : "");
            lock (_queue)
            {
                if (_seen.Contains(key) || _seen.Count > 200) return;
                _seen.Add(key);
                string msg = head + (top.Count > 0 ? " ‖ " + string.Join(" | ", top) : "");
                if (msg.Length > MaxChars) msg = msg.Substring(0, MaxChars);
                // 古い方を残す（2026-11-21）。最初に出た例外が原因で、後の例外はその巻き添えのことが多い。
                // 以前は新しい方を残していたので、友人の作成の一覧が空になったとき、巻き添えの20件だけが届いて最初の例外が消えた。
                if (_queue.Count >= MaxPerConnection) return;
                _queue.Enqueue(msg);
                SaveCarry();
            }
        }

        // ---- 次の起動へ持ち越す（2026-11-26）
        // 友人の画面が固まって再起動したとき、送る前の例外がメモリと一緒に消えていた（「ワールドはいるときこうなって再起動必須になる」の原因の行が
        // サーバーに1件も届かなかった）。送り待ちを BepInEx/cache/Everheim/client_errors_carry.txt にも書き、次の起動で「前回の起動:」を付けて送る。
        private const string CarryPrefix = "前回の起動: ";
        private static string CarryPath => Path.Combine(BepInEx.Paths.CachePath, "Everheim", "client_errors_carry.txt");
        private static bool IsDedicatedProcess => BepInEx.Paths.ProcessName.IndexOf("server", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>送り待ちをファイルへ写す（空なら消す）。_queue の lock の中で呼ぶ。</summary>
        private static void SaveCarry()
        {
            if (IsDedicatedProcess) return;
            try
            {
                string path = CarryPath;
                if (_queue.Count == 0) { if (File.Exists(path)) File.Delete(path); return; }
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllLines(path, _queue.ToArray());
            }
            catch (Exception) { }
        }

        /// <summary>前の起動で送れなかった分を、送り待ちの先頭に戻す。</summary>
        private static void LoadCarry()
        {
            if (IsDedicatedProcess) return;
            try
            {
                string path = CarryPath;
                if (!File.Exists(path)) return;
                string[] lines = File.ReadAllLines(path);
                lock (_queue)
                {
                    foreach (string raw in lines)
                    {
                        string line = (raw ?? "").Trim();
                        if (line.Length == 0 || _queue.Count >= MaxPerConnection) continue;
                        if (!line.StartsWith(CarryPrefix, StringComparison.Ordinal)) line = CarryPrefix + line;
                        if (!_seen.Add(line)) continue;
                        _queue.Enqueue(line);
                    }
                    SaveCarry();
                }
                Plugin.Log.LogInfo($"[Everheim/端末の例外] 前回の起動で送れなかった {lines.Length} 件を、つながったら送る");
            }
            catch (Exception) { }
        }

        internal static void Tick()
        {
            ZNet z = ZNet.instance;
            if (z == null || z.IsServer() || ZRoutedRpc.instance == null) return;
            if (_for != z) { _for = z; _sent = 0; _sentPerf = 0; }
            ZNetPeer server = z.GetServerPeer();
            if (server == null) return;
            lock (_queue)
            {
                if (_perf.Count > 0 && _sentPerf < MaxPerf)
                {
                    _sentPerf++;
                    ZRoutedRpc.instance.InvokeRoutedRPC(server.m_uid, Rpc, _perf.Dequeue());
                    return;
                }
                // 1フレームに1件まで（大量に出ても通信を詰まらせない）
                if (_queue.Count == 0 || _sent >= MaxPerConnection) return;
                string msg = _queue.Dequeue();
                _sent++;
                ZRoutedRpc.instance.InvokeRoutedRPC(server.m_uid, Rpc, msg);
                SaveCarry();
            }
        }

        // サーバーで走る
        private static void RPC_Error(long sender, string msg)
        {
            try
            {
                ZNet z = ZNet.instance;
                if (z == null || !z.IsServer()) return;
                ZNetPeer peer = z.GetPeer(sender);
                string who = peer != null && !string.IsNullOrEmpty(peer.m_playerName) ? peer.m_playerName : sender.ToString();
                if (msg != null && msg.Length > MaxChars) msg = msg.Substring(0, MaxChars);
                Plugin.Log.LogWarning($"[Everheim/端末の例外] {who}: {msg}");
            }
            catch (Exception) { }
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    public static class ClientErrors_Game_Start
    {
        private static void Postfix()
        {
            try { ClientErrors.Register(); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/端末の例外] RPC の登録で落ちた: {e.Message}"); }
            try { if (ZNet.instance != null && !ZNet.instance.IsServer()) ClientErrors.Note(Boxes.Status()); }
            catch (Exception e) { ClientErrors.Report("[Everheim/箱] 様子を作れなかった", e); }
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class ClientErrors_Player_Update
    {
        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            try { ClientErrors.Tick(); }
            catch (Exception e) { FirstN.Log("client_errors_tick", 3, $"[Everheim/端末の例外] 送る途中で落ちた: {e.Message}"); }
        }
    }
}
