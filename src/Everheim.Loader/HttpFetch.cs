using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Everheim.Loader
{
    /// <summary>
    /// サーバーの HTTP の配り口（HttpServe）から、足りないファイルをまとめて取る（2026-11-18）。
    /// 呼ぶのは別のスレッドから（ゲームの本線では呼ばない）。Unity にも Valheim にも依存しない。
    ///
    /// 🔴 取れなかったファイルは返り値で返す。呼び手はそれを今までのゲームの通信（RPC）の道へ回す。
    ///    最初に ping で道が通るかを短い時間で確かめ、通らなければ1つも取らずに全部を返す（友人がゲームに入れなくなるのが一番悪い）。
    /// 中身は目録の sha256 と合ったものだけを置く（合わなければ置かずに返す）。
    /// </summary>
    internal static class HttpFetch
    {
        internal sealed class Item
        {
            public string Sha256;
            public long Size;
            public string Dst;
        }

        internal sealed class Result
        {
            public readonly List<Item> Failed = new List<Item>();
            public int Fetched;
            public long Bytes;
            public string Why;      // 道そのものが使えなかったときの理由
            public long Ms;
        }

        internal const int ConnectTimeoutMs = 3000;
        internal const int ReadTimeoutMs = 20000;

        internal static Result Run(string host, int port, List<Item> items, int parallel = 4)
        {
            var res = new Result();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using (var probe = Open(host, port))
                {
                    if (probe == null) { res.Why = $"{host}:{port} へつながらない"; res.Failed.AddRange(items); return res; }
                    byte[] pong = Get(probe, HttpServe.Prefix + "ping", -1);
                    if (pong == null || !Encoding.UTF8.GetString(pong).StartsWith("everheim")) { res.Why = $"{host}:{port} は Everheim の配り口ではない"; res.Failed.AddRange(items); return res; }
                }

                var queue = new Queue<Item>(items);
                var failed = new List<Item>();
                int fetched = 0;
                long bytes = 0;
                int workers = Math.Max(1, Math.Min(parallel, items.Count));
                var threads = new Thread[workers];
                for (int w = 0; w < workers; w++)
                {
                    threads[w] = new Thread(() =>
                    {
                        TcpClient c = null;
                        try
                        {
                            while (true)
                            {
                                Item it;
                                lock (queue) { if (queue.Count == 0) return; it = queue.Dequeue(); }
                                bool ok = false;
                                for (int attempt = 0; attempt < 2 && !ok; attempt++)
                                {
                                    try
                                    {
                                        if (c == null) c = Open(host, port);
                                        if (c == null) break;
                                        byte[] data = Get(c, HttpServe.Prefix + it.Sha256, it.Size);
                                        if (data == null) { Close(ref c); continue; }
                                        if (data.LongLength != it.Size || Sha256Hex(data) != it.Sha256) break;   // 中身が違う＝取り直しても同じ
                                        Directory.CreateDirectory(Path.GetDirectoryName(it.Dst));
                                        File.WriteAllBytes(it.Dst, data);
                                        Interlocked.Increment(ref fetched);
                                        Interlocked.Add(ref bytes, data.LongLength);
                                        ok = true;
                                    }
                                    catch { Close(ref c); }
                                }
                                if (!ok) lock (failed) failed.Add(it);
                            }
                        }
                        finally { Close(ref c); }
                    }) { IsBackground = true, Name = "EverheimHttpGet" };
                    threads[w].Start();
                }
                foreach (Thread t in threads) t.Join();
                res.Failed.AddRange(failed);
                res.Fetched = fetched;
                res.Bytes = bytes;
                return res;
            }
            catch (Exception e)
            {
                res.Why = "例外: " + e.Message;
                res.Failed.Clear();
                res.Failed.AddRange(items);
                return res;
            }
            finally { res.Ms = sw.ElapsedMilliseconds; }
        }

        internal static void Close(ref TcpClient c)
        {
            try { c?.Close(); } catch { }
            c = null;
        }

        internal static TcpClient Open(string host, int port)
        {
            var c = new TcpClient();
            try
            {
                IAsyncResult ar = c.BeginConnect(host, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(ConnectTimeoutMs) || !c.Connected) { c.Close(); return null; }
                c.EndConnect(ar);
                c.NoDelay = true;
                c.ReceiveTimeout = ReadTimeoutMs;
                c.SendTimeout = ReadTimeoutMs;
                c.ReceiveBufferSize = 1 << 20;
                return c;
            }
            catch { try { c.Close(); } catch { } return null; }
        }

        /// <summary>1つ取る（つながりは使い回す）。200 以外・形が違う・大きさが expect と違う（expect &gt;= 0 のとき）は null。</summary>
        internal static byte[] Get(TcpClient c, string path, long expect)
        {
            NetworkStream ns = c.GetStream();
            byte[] req = Encoding.ASCII.GetBytes($"GET {path} HTTP/1.1\r\nHost: everheim\r\nConnection: keep-alive\r\n\r\n");
            ns.Write(req, 0, req.Length);
            string head = ReadHead(ns);
            if (head == null) return null;
            string[] lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] st = lines[0].Split(' ');
            long len = -1;
            for (int i = 1; i < lines.Length; i++)
                if (lines[i].StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    long.TryParse(lines[i].Substring(15).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out len);
            if (len < 0 || len > 512L * 1024 * 1024) return null;
            byte[] data = new byte[len];
            int off = 0;
            while (off < len)
            {
                int n = ns.Read(data, off, (int)Math.Min(len - off, 1 << 20));
                if (n <= 0) return null;
                off += n;
            }
            if (st.Length < 2 || st[1] != "200") return null;
            if (expect >= 0 && len != expect) return null;
            return data;
        }

        private static string ReadHead(NetworkStream ns)
        {
            var sb = new StringBuilder();
            int b, state = 0;
            while ((b = ns.ReadByte()) >= 0)
            {
                sb.Append((char)b);
                if (sb.Length > 8192) return null;
                state = (b == '\r' && (state == 0 || state == 2)) ? state + 1 : (b == '\n' && (state == 1 || state == 3)) ? state + 1 : 0;
                if (state == 4) return sb.ToString(0, sb.Length - 4);
            }
            return null;
        }

        internal static string Sha256Hex(byte[] data)
        {
            using (var sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(data);
                var sb = new StringBuilder(h.Length * 2);
                foreach (byte x in h) sb.Append(x.ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
