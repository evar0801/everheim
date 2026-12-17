using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Everheim.Loader
{
    /// <summary>
    /// 専用サーバーの中で、出した版のファイルを HTTP で渡す受け口（2026-11-18・Minecraft の AutoModpack と同じ形）。
    ///
    /// それまではゲームの通信（ZRoutedRpc）に 64KB ずつ載せて、1つ返ってくるたびに次を頼んでいた。
    /// 実測で毎秒 130〜180KB（作者の端末の Player.log・6.35MB に約45〜50秒）。ゲームの通信の外の道で、まとめて流す。
    ///
    /// 🔴 渡すのは、いま出している版の目録に載っているファイルだけ（GET /everheim/v1/&lt;sha256&gt;）。任意のパスは読ませない。
    ///    sha256 は目録（つながった人にだけ RPC で渡る）を見ないと分からないので、知らない人が取ることはできない。
    ///    中身の正しさは受け手が目録の sha256 と署名で確かめるので、この道で中身が化けても置かれない。
    /// 🔴 ゲームの本線には触らない（受け付け・読み・送りは全部別のスレッド）。Unity にも Valheim にも依存しない（手元の試験で同じ物を動かす）。
    /// 管理者の操作は要らない（http.sys ではなく素の TcpListener なので URL の予約が要らない）。
    /// </summary>
    internal static class HttpServe
    {
        internal const string Prefix = "/everheim/v1/";
        private const int MaxConnections = 16;
        private const int IdleTimeoutMs = 15000;
        private const int MaxHeaderBytes = 8192;
        private static readonly Regex FileRe = new Regex("^/everheim/v1/([0-9a-f]{64})$", RegexOptions.CultureInvariant);

        internal static Action<string> Log = _ => { };
        internal static Action<string> Warn = _ => { };

        private static TcpListener _listener;
        private static Thread _accept;
        private static volatile bool _stop;
        private static int _active;

        private sealed class Snapshot
        {
            public string Version = "";
            public byte[] Raw, Sig;   // 目録と署名（合言葉を知る人だけに渡す・起動直後の取得＝Boot.cs）
            public Dictionary<string, string> Paths = new Dictionary<string, string>(StringComparer.Ordinal);   // sha256 → ファイル
        }
        private static volatile Snapshot _snap = new Snapshot();

        // 数え（ログ用）
        private static long _servedFiles, _servedBytes;

        internal static int Port { get; private set; }
        internal static bool Running => _listener != null;

        /// <summary>渡すファイルを差し替える（新しい版を出したとき）。古い版のファイルは、この時点から渡さない。</summary>
        /// <summary>合言葉（サーバーごとに1つ・一度つながった人にだけゲームの通信で渡す）。空なら目録を HTTP で渡さない。</summary>
        internal static string Token = "";

        internal static void SetFiles(string version, IEnumerable<KeyValuePair<string, string>> shaToPath, byte[] raw = null, byte[] sig = null)
        {
            var s = new Snapshot { Version = version ?? "", Raw = raw, Sig = sig };
            foreach (var kv in shaToPath) s.Paths[kv.Key] = kv.Value;
            _snap = s;
        }

        internal static bool Start(int port)
        {
            if (_listener != null) return true;
            try
            {
                var l = new TcpListener(IPAddress.Any, port);
                l.Start(32);
                _listener = l;
                Port = ((IPEndPoint)l.LocalEndpoint).Port;
                _stop = false;
                _accept = new Thread(AcceptLoop) { IsBackground = true, Name = "EverheimHttp" };
                _accept.Start();
                Log($"[EverheimLoader] HTTP の配り口を開いた（TCP {Port}）");
                return true;
            }
            catch (Exception e)
            {
                Warn($"[EverheimLoader] HTTP の配り口を開けなかった（TCP {port}・{e.Message}）。ゲームの通信だけで配る");
                _listener = null;
                return false;
            }
        }

        internal static void Stop()
        {
            _stop = true;
            try { _listener?.Stop(); } catch { }
            _listener = null;
        }

        internal static string Stats() => $"{Interlocked.Read(ref _servedFiles)} ファイル・{Interlocked.Read(ref _servedBytes):N0} バイト";

        private static void AcceptLoop()
        {
            while (!_stop)
            {
                TcpClient c;
                try { c = _listener.AcceptTcpClient(); }
                catch { if (_stop) return; Thread.Sleep(200); continue; }
                if (Interlocked.Increment(ref _active) > MaxConnections)
                {
                    Interlocked.Decrement(ref _active);
                    try { c.Close(); } catch { }
                    continue;
                }
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { Serve(c); }
                    catch { }
                    finally { try { c.Close(); } catch { } Interlocked.Decrement(ref _active); }
                });
            }
        }

        private static void Serve(TcpClient c)
        {
            c.NoDelay = true;
            c.ReceiveTimeout = IdleTimeoutMs;
            c.SendTimeout = 60000;
            NetworkStream ns = c.GetStream();
            var buf = new byte[256 * 1024];
            // 2026-11-20: 1回の接続で何を渡したかを、終わりに1行だけ残す（友人が HTTP の道を使えたかをサーバーだけで分かるように。IP は残さない）
            int nFiles = 0, nMeta = 0; long nBytes = 0;
            string where = Where(c);
            try
            {
            while (!_stop)
            {
                string head = ReadHead(ns);
                if (head == null) return;
                string[] lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
                string[] req = lines[0].Split(' ');
                bool close = lines[0].EndsWith("HTTP/1.0");
                for (int i = 1; i < lines.Length; i++)
                    if (lines[i].StartsWith("Connection:", StringComparison.OrdinalIgnoreCase))
                        close = lines[i].IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0;
                if (req.Length < 3 || (req[0] != "GET" && req[0] != "HEAD")) { Reply(ns, 405, "text/plain", Encoding.ASCII.GetBytes("method"), true); return; }
                bool body = req[0] == "GET";
                string path = req[1];
                Snapshot s = _snap;
                if (path == Prefix + "ping")
                {
                    Reply(ns, 200, "text/plain", Encoding.UTF8.GetBytes("everheim " + s.Version), close, body);
                }
                else if (TokenPath(path, "manifest/") && s.Raw != null)
                {
                    nMeta++;
                    Reply(ns, 200, "application/octet-stream", s.Raw, close, body);
                }
                else if (TokenPath(path, "sig/") && s.Sig != null)
                {
                    Reply(ns, 200, "application/octet-stream", s.Sig, close, body);
                }
                else
                {
                    Match m = FileRe.Match(path);
                    if (!m.Success || !s.Paths.TryGetValue(m.Groups[1].Value, out string file) || !File.Exists(file))
                    {
                        Reply(ns, 404, "text/plain", Encoding.ASCII.GetBytes("not found"), close, body);
                    }
                    else
                    {
                        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
                        {
                            long len = fs.Length;
                            WriteHead(ns, 200, "application/octet-stream", len, close);
                            if (body)
                            {
                                int n;
                                while ((n = fs.Read(buf, 0, buf.Length)) > 0) ns.Write(buf, 0, n);
                                Interlocked.Increment(ref _servedFiles);
                                Interlocked.Add(ref _servedBytes, len);
                                nFiles++; nBytes += len;
                            }
                        }
                    }
                }
                if (close) return;
            }
            }
            finally
            {
                if (nFiles > 0 || nMeta > 0)
                    try { Log?.Invoke($"[EverheimLoader] HTTP で渡した（{where}・目録 {nMeta}・{nFiles} ファイル・{nBytes:N0} バイト・合計 {Stats()}）"); } catch { }
            }
        }

        /// <summary>つないできた先が家の中か外か（IP そのものは記録に残さない）。</summary>
        private static string Where(TcpClient c)
        {
            try
            {
                var ep = c.Client.RemoteEndPoint as System.Net.IPEndPoint;
                if (ep == null) return "不明";
                System.Net.IPAddress a = ep.Address;
                if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
                if (System.Net.IPAddress.IsLoopback(a)) return "この PC";
                byte[] b = a.GetAddressBytes();
                if (b.Length == 4 && (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168))) return "家の中";
                return "家の外";
            }
            catch { return "不明"; }
        }

        /// <summary>/everheim/v1/&lt;kind&gt;&lt;合言葉&gt; か（合言葉は長さを揃えて比べる）。</summary>
        private static bool TokenPath(string path, string kind)
        {
            string t = Token;
            string head = Prefix + kind;
            if (string.IsNullOrEmpty(t) || path == null || !path.StartsWith(head, StringComparison.Ordinal)) return false;
            string got = path.Substring(head.Length);
            if (got.Length != t.Length) return false;
            int diff = 0;
            for (int i = 0; i < t.Length; i++) diff |= got[i] ^ t[i];
            return diff == 0;
        }

        /// <summary>空行までの見出しを読む（上限つき）。つながりが閉じた・時間切れなら null。</summary>
        private static string ReadHead(NetworkStream ns)
        {
            var sb = new StringBuilder();
            int b, state = 0;   // \r\n\r\n を数える
            try
            {
                while ((b = ns.ReadByte()) >= 0)
                {
                    sb.Append((char)b);
                    if (sb.Length > MaxHeaderBytes) return null;
                    state = (b == '\r' && (state == 0 || state == 2)) ? state + 1 : (b == '\n' && (state == 1 || state == 3)) ? state + 1 : 0;
                    if (state == 4) return sb.ToString(0, sb.Length - 4);
                }
            }
            catch { }
            return null;
        }

        private static void WriteHead(Stream ns, int code, string type, long len, bool close)
        {
            string reason = code == 200 ? "OK" : code == 404 ? "Not Found" : "Method Not Allowed";
            string h = $"HTTP/1.1 {code} {reason}\r\nContent-Type: {type}\r\nContent-Length: {len}\r\nConnection: {(close ? "close" : "keep-alive")}\r\n\r\n";
            byte[] hb = Encoding.ASCII.GetBytes(h);
            ns.Write(hb, 0, hb.Length);
        }

        private static void Reply(Stream ns, int code, string type, byte[] data, bool close, bool body = true)
        {
            WriteHead(ns, code, type, data.Length, close);
            if (body) ns.Write(data, 0, data.Length);
        }
    }
}
