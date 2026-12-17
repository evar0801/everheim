using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Threading;

namespace Everheim.Loader
{
    /// <summary>
    /// 起動直後、ゲームに入る前に、前に入ったサーバーから最新の版を取る（2026-11-18）。
    ///
    /// 作者の言葉:「結局なんで私は古い版だったの？」→「じゃあローダーを完璧にするか。」（選択式で「起動直後に最新を取る」）
    ///   それまでは、新しい版を受け取るのはサーバーに入った後だけだったので、版を出した後の最初の1回は必ず前の版で遊んでいた。
    ///
    /// 流れ（クライアントのローダーの Awake・Everheim を読む前）:
    ///   ・前に入ったサーバーが目録と一緒に渡した HTTP の道と合言葉を cache/Everheim/boot.txt に覚えておく（Net.ReadHttpRoute → Remember）。
    ///   ・起動時にそこへ GET /everheim/v1/manifest/&lt;合言葉&gt; と sig/&lt;合言葉&gt;。署名が合う目録だけを使う（今までと同じ確かめ）。
    ///   ・手元の版と違えば、同じ中身は手元から使い回し、足りない分だけ HTTP で取り、全部の sha256 と署名を確かめてから置く。
    ///   ・全体で TimeoutMs を超えたら、その回は手元の版で起動する（サーバーが落ちている・家の外など）。遊べないことを作らない。
    /// 合言葉: サーバーが EverheimRelease/http_token.txt に1つ持つ。一度ゲームでつながった人にだけ渡るので、知らない人は目録を取れない。
    /// </summary>
    internal static class Boot
    {
        private const string FileName = "boot.txt";
        internal const int TimeoutMs = 12000;

        internal static void Remember(string cacheRoot, string host, int port, string token)
        {
            try
            {
                string line = host + "\t" + port + "\t" + token;
                string path = Path.Combine(cacheRoot, FileName);
                if (Store.ReadText(path) == line) return;
                Store.WriteText(path, line);
                LoaderPlugin.Log.LogInfo($"[EverheimLoader] 次の起動で最新を取る先を覚えた（{host}:{port}）");
            }
            catch (Exception e) { LoaderPlugin.Log.LogWarning("[EverheimLoader] 起動直後に取る先を覚えられない: " + e.Message); }
        }

        /// <summary>取れたら新しい版の目録と置き場を返す。取らなかった・取れなかったら null（手元の版で起動する）。</summary>
        internal static Manifest TryFetch(string cacheRoot, string curVer, Manifest cur, string curDir, Manifest baseM, string baseDir, out string dir)
        {
            dir = null;
            string[] c = (Store.ReadText(Path.Combine(cacheRoot, FileName)) ?? "").Split('\t');
            if (c.Length < 3 || !int.TryParse(c[1], out int port) || string.IsNullOrEmpty(c[2])) return null;
            string host = c[0], token = c[2];

            Manifest got = null;
            string gotDir = null, why = null;
            var abandoned = new ManualResetEvent(false);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var th = new Thread(() =>
            {
                try { got = Run(cacheRoot, host, port, token, curVer, cur, curDir, baseM, baseDir, abandoned, out gotDir, out why); }
                catch (Exception e) { why = "例外: " + e.Message; }
            }) { IsBackground = true, Name = "EverheimLoader.Boot" };
            th.Start();
            if (!th.Join(TimeoutMs))
            {
                abandoned.Set();
                LoaderPlugin.Log.LogWarning($"[EverheimLoader] 起動直後の取得が {TimeoutMs / 1000} 秒で終わらない。手元の版 {curVer ?? "base"} で起動する（ゲームに入ったら今までどおり取る）");
                return null;
            }
            if (got == null)
            {
                LoaderPlugin.Log.LogInfo($"[EverheimLoader] 起動直後の取得: {why ?? "手元が最新"}（{host}:{port}・{sw.ElapsedMilliseconds}ms）");
                return null;
            }
            dir = gotDir;
            LoaderPlugin.Log.LogInfo($"[EverheimLoader] 起動直後に最新を取った: {curVer ?? "base"} → {got.Version}（{host}:{port}・{sw.ElapsedMilliseconds}ms）");
            return got;
        }

        private static byte[] GetSmall(string host, int port, string path)
        {
            TcpClient t = HttpFetch.Open(host, port);
            if (t == null) return null;
            try { return HttpFetch.Get(t, path, -1); }
            finally { HttpFetch.Close(ref t); }
        }

        private static Manifest Run(string cacheRoot, string host, int port, string token, string curVer, Manifest cur, string curDir,
                                    Manifest baseM, string baseDir, ManualResetEvent abandoned, out string dir, out string why)
        {
            dir = null;
            why = null;
            byte[] raw = GetSmall(host, port, HttpServe.Prefix + "manifest/" + token);
            if (raw == null) { why = "サーバーにつながらない・目録をくれない"; return null; }
            byte[] sig = GetSmall(host, port, HttpServe.Prefix + "sig/" + token);
            if (sig == null) { why = "署名をくれない"; return null; }
            Manifest m = Manifest.Parse(raw, sig, out string pwhy);
            if (m == null) { why = "🔴 目録を捨てた（" + pwhy + "）"; return null; }
            if (m.Version == curVer) { why = "手元が最新（" + m.Version + "）"; return null; }

            string releases = Path.Combine(cacheRoot, "releases");
            string final = Path.Combine(releases, m.Version);
            if (Directory.Exists(final))
            {
                Manifest have = Store.Open(final, out _);
                if (have != null) { dir = final; return have; }
            }
            string tmp = final + ".boot";
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            Directory.CreateDirectory(Path.Combine(tmp, "files"));
            var local = Net.LocalIndex(curDir, cur, baseDir, baseM);
            var items = new List<HttpFetch.Item>();
            foreach (ReleaseFile f in m.Files)
            {
                string dst = Store.FilePath(tmp, f);
                if (File.Exists(dst)) continue;
                if (local.TryGetValue(f.Sha256, out string src)) Net.LinkOrCopy(src, dst);
                else if (!items.Exists(x => x.Sha256 == f.Sha256)) items.Add(new HttpFetch.Item { Sha256 = f.Sha256, Size = f.Size, Dst = dst });
            }
            if (items.Count > 0)
            {
                HttpFetch.Result res = HttpFetch.Run(host, port, items);
                if (res.Why != null || res.Failed.Count > 0) { why = "取りきれない（" + (res.Why ?? res.Failed.Count + " ファイル") + "）"; TryDelete(tmp); return null; }
                // 同じ中身が2つの名前で載っている物は、取った方から写す
                foreach (ReleaseFile f in m.Files)
                {
                    string dst = Store.FilePath(tmp, f);
                    if (File.Exists(dst)) continue;
                    HttpFetch.Item it = items.Find(x => x.Sha256 == f.Sha256);
                    if (it != null && File.Exists(it.Dst)) Net.LinkOrCopy(it.Dst, dst);
                }
            }
            File.WriteAllBytes(Path.Combine(tmp, "manifest.txt"), m.Raw);
            File.WriteAllBytes(Path.Combine(tmp, "manifest.sig"), m.Sig);
            Manifest ok = Store.Open(tmp, out string vwhy);   // 全ファイルの署名と sha256
            if (ok == null) { why = "🔴 置いた後の確かめで合わない（" + vwhy + "）"; TryDelete(tmp); return null; }
            if (abandoned.WaitOne(0)) { TryDelete(tmp); return null; }   // 時間切れで手元の版の起動へ進んだ後は置かない
            if (Directory.Exists(final)) Directory.Delete(final, true);
            Directory.Move(tmp, final);
            Store.WriteText(Path.Combine(cacheRoot, "current.txt"), ok.Version);
            dir = final;
            return Store.Open(final, out _) ?? ok;
        }

        private static void TryDelete(string d)
        {
            try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch { }
        }
    }
}
