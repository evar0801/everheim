using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using HarmonyLib;
using UnityEngine;

namespace Everheim.Loader
{
    /// <summary>
    /// サーバーとクライアントの間の受け渡し（ZRoutedRpc＋ZPackage）。
    ///   C→S Hello(今の版)              接続して準備ができたら1回
    ///   S→C Manifest(版, 目録, 署名)    Hello の返事と、新しい版を出したとき
    ///   C→S Get(版, パス, 位置)          足りないファイルを、1度に1つの塊ずつ頼む
    ///   S→C Chunk(版, パス, 位置, 全体, 中身)
    /// 塊は 64KB（Steam と PlayFab のどちらでも1通に収まる大きさ）。取りこぼしは 20 秒で頼み直し、3回だめなら諦めて今の版のまま。
    ///
    /// 🔴 ディスクの読み書き（手元の同じ中身を新しい版へ置く・sha256 の確かめ・書き込み・版のフォルダの移動）は、
    ///    ゲームの本線ではなく別のスレッドでする。終わったら本線へ戻して次へ進む（2026-11-18）。
    ///    それまでは本線で約300ファイルを写し、全ファイルの sha256 を2回読み直していたので、版を出すたびに遊んでいる全員が止まった
    ///    （実測 850ms・作者「今のラグだけ生む構造を何とかしたい」）。手元の同じ中身は写さずハードリンクを張る（同じドライブなら一瞬・容量も食わない）。
    /// </summary>
    internal static class Net
    {
        private const string RpcHello = "EverheimLoader_Hello";
        private const string RpcManifest = "EverheimLoader_Manifest";
        private const string RpcGet = "EverheimLoader_Get";
        private const string RpcChunk = "EverheimLoader_Chunk";
        private const int ChunkSize = 64 * 1024;

        private static LoaderPlugin P => LoaderPlugin.Instance;

        // ---- 別のスレッドで重い処理をして、終わりを本線へ戻す

        private static readonly Queue<Action> _main = new Queue<Action>();

        private static void RunBg(Action work, Action<Exception> done)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Exception err = null;
                try { work(); } catch (Exception e) { err = e; }
                lock (_main) _main.Enqueue(() => done(err));
            });
        }

        private static void DrainMain()
        {
            while (true)
            {
                Action a;
                lock (_main)
                {
                    if (_main.Count == 0) return;
                    a = _main.Dequeue();
                }
                try { a(); } catch (Exception e) { LoaderPlugin.Log.LogWarning("[EverheimLoader] 後処理で例外: " + e.Message); }
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

        /// <summary>同じ中身をハードリンクで置く（だめなら写す）。返り値は張れたか。</summary>
        internal static bool LinkOrCopy(string src, string dst)
        {
            if (File.Exists(dst)) File.Delete(dst);
            try { if (CreateHardLink(dst, src, IntPtr.Zero)) return true; } catch { }
            File.Copy(src, dst, true);
            return false;
        }

        [HarmonyPatch(typeof(ZNet), "Awake")]
        private static class ZNet_Awake_Register
        {
            private static void Postfix()
            {
                try
                {
                    if (ZRoutedRpc.instance == null) return;
                    ZRoutedRpc.instance.Register<ZPackage>(RpcHello, OnHello);
                    ZRoutedRpc.instance.Register<ZPackage>(RpcManifest, OnManifest);
                    ZRoutedRpc.instance.Register<ZPackage>(RpcGet, OnGet);
                    ZRoutedRpc.instance.Register<ZPackage>(RpcChunk, OnChunk);
                    _helloFor = null;
                    _job = null;
                }
                catch (Exception e) { LoaderPlugin.Log.LogWarning("[EverheimLoader] RPC を登録できなかった: " + e.Message); }
            }
        }

        // ------------------------------------------------------------------ サーバー

        private static readonly Dictionary<string, byte[]> _bytes = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        internal static void ClearServerCache() => _bytes.Clear();

        private static ZPackage ManifestPackage()
        {
            var pkg = new ZPackage();
            pkg.Write(P.Released.Version);
            pkg.Write(P.Released.Raw);
            pkg.Write(P.Released.Sig);
            // 2026-11-18: 末尾に HTTP の道（ポート・つなぐ先）を足す。古いローダーは版・目録・署名の3つだけ読んで、残りは読まない（今までどおり RPC で取る）
            pkg.Write(HttpServe.Running ? HttpServe.Port : 0);
            pkg.Write(P.HttpPublicHost?.Value ?? "");
            // 2026-11-18: さらに末尾に合言葉。受け取った人は次の起動の直後に、ゲームに入る前に HTTP で最新の目録を取れる（Boot.cs）
            pkg.Write(HttpServe.Running ? (HttpServe.Token ?? "") : "");
            return pkg;
        }

        private static void OnHello(long sender, ZPackage pkg)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer() || P.Released == null) return;
            string theirs = pkg.ReadString();
            LoaderPlugin.Log.LogInfo($"[EverheimLoader] {sender} の版 {theirs}・こちら {P.Released.Version}");
            ZRoutedRpc.instance.InvokeRoutedRPC(sender, RpcManifest, ManifestPackage());
        }

        internal static void BroadcastManifest()
        {
            if (ZNet.instance == null || ZRoutedRpc.instance == null || P.Released == null) return;
            int n = 0;
            foreach (ZNetPeer peer in ZNet.instance.GetConnectedPeers())
            {
                if (peer == null || !peer.IsReady()) continue;
                ZRoutedRpc.instance.InvokeRoutedRPC(peer.m_uid, RpcManifest, ManifestPackage());
                n++;
            }
            LoaderPlugin.Log.LogInfo($"[EverheimLoader] 新しい目録を {n} 人へ送った（版 {P.Released.Version}）");
        }

        private static void OnGet(long sender, ZPackage pkg)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer()) return;
            string ver = pkg.ReadString(), path = pkg.ReadString();
            int offset = pkg.ReadInt();
            // 🔴 出した版の目録に載っているファイルだけを渡す（任意のファイルを読ませない）
            if (P.Released == null || ver != P.Released.Version) { LoaderPlugin.Log.LogWarning($"[EverheimLoader] {sender} が出していない版 {ver} を頼んだ"); return; }
            ReleaseFile f = P.Released.Files.Find(x => x.Path == path);
            if (f == null) { LoaderPlugin.Log.LogWarning($"[EverheimLoader] {sender} が目録に無いファイルを頼んだ: {path}"); return; }
            if (!_bytes.TryGetValue(path, out byte[] all))
            {
                all = File.ReadAllBytes(Store.FilePath(P.ReleasedDir, f));
                _bytes[path] = all;
            }
            if (offset < 0 || offset > all.Length) return;
            // 2026-11-20: ゲームの通信で渡し始めたファイルを1行残す（HTTP の道が使えず、遊びの通信を食っているかがサーバーだけで分かるように）
            if (offset == 0) LoaderPlugin.Log.LogInfo($"[EverheimLoader] ゲームの通信で渡す: {sender} {path}（{all.Length:N0} バイト）");
            int len = Math.Min(ChunkSize, all.Length - offset);
            byte[] part = new byte[len];
            Buffer.BlockCopy(all, offset, part, 0, len);
            var o = new ZPackage();
            o.Write(ver); o.Write(path); o.Write(offset); o.Write(all.Length); o.Write(part);
            ZRoutedRpc.instance.InvokeRoutedRPC(sender, RpcChunk, o);
        }

        // ------------------------------------------------------------------ クライアント

        private static object _helloFor;   // Hello を送った ZNet（入り直すたびに作り直される）
        private static object _manifestFor;   // 目録を受け取った ZNet（入室のときの最初の目録を見分ける）

        private sealed class Job
        {
            public Manifest M;
            public string Tmp;
            public readonly Queue<ReleaseFile> Todo = new Queue<ReleaseFile>();
            public ReleaseFile Cur;
            public MemoryStream Buf;
            public float LastAt;
            public int Retries;
            public int Fetched, Reused, Linked;
            public volatile bool Busy;   // 別スレッドで用意・確かめ・書き込みをしている間（頼み直しの時計を止める）
            public long FetchedBytes;
            public int HttpFiles;
            public long HttpMs;
            public float StartedAt;
        }
        private static Job _job;

        internal static void ClientTick()
        {
            DrainMain();
            ZNet z = ZNet.instance;
            if (z == null || z.IsServer() || ZRoutedRpc.instance == null) return;
            if (!ReferenceEquals(_helloFor, z))
            {
                ZNetPeer sp = z.GetServerPeer();
                if (sp == null || !sp.IsReady()) return;
                _helloFor = z;
                var pkg = new ZPackage();
                pkg.Write(P.Content.EverheimVersion ?? P.Running?.Version ?? "");
                ZRoutedRpc.instance.InvokeRoutedRPC(RpcHello, pkg);   // 宛先なし＝サーバー
            }
            if (_job != null && _job.Cur != null && !_job.Busy && Time.realtimeSinceStartup - _job.LastAt > 20f)
            {
                if (++_job.Retries > 3) Fail("サーバーから返事が来ない（" + _job.Cur.Path + "）");
                else { LoaderPlugin.Log.LogWarning($"[EverheimLoader] 返事が来ないので頼み直す（{_job.Retries} 回目・{_job.Cur.Path}）"); Request(); }
            }
        }

        private static void OnManifest(long sender, ZPackage pkg)
        {
            if (ZNet.instance == null || ZNet.instance.IsServer()) return;
            try
            {
                string ver = pkg.ReadString();
                byte[] raw = pkg.ReadByteArray(), sig = pkg.ReadByteArray();
                ReadHttpRoute(pkg);
                Manifest m = Manifest.Parse(raw, sig, out string why);
                if (m == null || m.Version != ver)
                {
                    LoaderPlugin.Log.LogError($"[EverheimLoader] 🔴 サーバーの目録を捨てた（{why ?? "版の名前が合わない"}）。今の版のまま");
                    P.Notice("Everheim 更新を捨てた ― 署名が合わない");
                    return;
                }
                // 2026-11-21: 入室のときの最初の目録か（後の目録は、サーバーが新しい版を出したときに配るもの）
                bool join = !ReferenceEquals(_manifestFor, ZNet.instance);
                _manifestFor = ZNet.instance;
                bool code = m.Find("everheim")?.Sha256 != P.Content.EverheimSha;
                string running = P.Content.EverheimVersion ?? P.Running?.Version;
                if (m.Version == running)   // 差し替えた後の入り直しもここ（Latest は残ったまま）
                {
                    LoaderPlugin.Log.LogInfo($"[EverheimLoader] サーバーの版と一致（{m.Version}・Everheim sha256 {ContentHost.Short(m.Find("everheim")?.Sha256)}）");
                    var diff = P.ModDiff(m);
                    if (diff.Count > 0) { P.JoinDownload = join; P.OnDownloaded(m, P.RunningDir); }
                    return;
                }
                // 2026-11-21 作者「一度ゲームを落とす必要がある場合は、サーバーに参加する前に理由と共に突き返す」:
                //   Everheim の dll が違うまま入ろうとしたら、新しい版を受け取り終えてからメニューへ戻し、再起動を知らせる。
                if (P.Latest != null && P.Latest.Version == m.Version)
                {
                    LoaderPlugin.Log.LogInfo($"[EverheimLoader] 版 {m.Version} は取ってある（ゲームの再起動待ち）");
                    if (join && code) P.KickForRestart();
                    return;
                }
                if (join && code) P.KickAfterDownload = true;
                P.JoinDownload = join;   // 2026-11-21: 入室のときに取った版は「再起動で反映」を流さない（LoaderPlugin.OnDownloaded）
                if (_job != null && _job.M.Version == m.Version) return;
                Start(m);
            }
            catch (Exception e) { Fail("目録を読めなかった: " + e.Message); }
        }

        private static string Releases => Path.Combine(P.CacheRoot, "releases");

        // ---- HTTP の道（2026-11-18・AutoModpack の形）

        private static string _httpHost;
        private static int _httpPort;

        /// <summary>目録の末尾の HTTP の道を読む。古いサーバー（末尾が無い）なら道なし＝RPC だけ。</summary>
        private static void ReadHttpRoute(ZPackage pkg)
        {
            _httpHost = null;
            _httpPort = 0;
            try
            {
                if (pkg.GetPos() >= pkg.Size()) return;
                int port = pkg.ReadInt();
                string pub = pkg.GetPos() < pkg.Size() ? pkg.ReadString() : "";
                string token = pkg.GetPos() < pkg.Size() ? pkg.ReadString() : "";
                if (port <= 0 || port > 65535) return;
                string host = !string.IsNullOrEmpty(pub) ? pub : Traverse.Create(typeof(ZNet)).Field("m_serverHost").GetValue<string>();
                if (string.IsNullOrEmpty(host)) { LoaderPlugin.Log.LogInfo("[EverheimLoader] サーバーは HTTP の道を持つが、つないだ先の住所が分からない（Steam の友達経由など）。ゲームの通信で取る"); return; }
                _httpHost = host;
                _httpPort = port;
                if (!string.IsNullOrEmpty(token)) Boot.Remember(P.CacheRoot, host, port, token);
            }
            catch (Exception e) { LoaderPlugin.Log.LogWarning("[EverheimLoader] HTTP の道を読めなかった（ゲームの通信で取る）: " + e.Message); }
        }

        /// <summary>足りないファイルを HTTP でまとめて取る（別スレッド）。取れなかった分は Todo に戻して RPC の道へ。</summary>
        private static void FetchHttpThenRpc(Job job)
        {
            string host = _httpHost;
            int port = _httpPort;
            if (job.Todo.Count == 0 || host == null || P.HttpUse == null || !P.HttpUse.Value) { Next(); return; }
            var items = new List<HttpFetch.Item>();
            var byItem = new Dictionary<HttpFetch.Item, ReleaseFile>();
            foreach (ReleaseFile f in job.Todo)
            {
                var it = new HttpFetch.Item { Sha256 = f.Sha256, Size = f.Size, Dst = Store.FilePath(job.Tmp, f) };
                items.Add(it);
                byItem[it] = f;
            }
            HttpFetch.Result res = null;
            job.Busy = true;
            RunBg(() => { res = HttpFetch.Run(host, port, items); }, err =>
            {
                if (_job != job) return;
                job.Busy = false;
                job.Todo.Clear();
                if (err != null || res == null) { foreach (var it in items) job.Todo.Enqueue(byItem[it]); }
                else
                {
                    foreach (var it in res.Failed) job.Todo.Enqueue(byItem[it]);
                    job.Fetched += res.Fetched;
                    job.FetchedBytes += res.Bytes;
                    job.HttpFiles = res.Fetched;
                    job.HttpMs = res.Ms;
                }
                if (res != null && res.Why != null)
                    LoaderPlugin.Log.LogWarning($"[EverheimLoader] HTTP の道が使えない（{res.Why}・{res.Ms}ms）。全部ゲームの通信で取る");
                else if (res != null)
                    LoaderPlugin.Log.LogInfo($"[EverheimLoader] HTTP で取った（{host}:{port}・{res.Fetched} ファイル・{res.Bytes:N0} バイト・{res.Ms}ms・取れなかった {res.Failed.Count} はゲームの通信で取る）");
                Next();
            });
        }

        private static void Start(Manifest m)
        {
            string final = Path.Combine(Releases, m.Version);
            var job = new Job { M = m, Tmp = final + ".tmp", Busy = true };
            _job = job;
            string runDir = P.RunningDir, latDir = P.LatestDir;
            Manifest run = P.Running, lat = P.Latest;
            Manifest done = null;
            float t0 = Time.realtimeSinceStartup;
            RunBg(() =>
            {
                if (Directory.Exists(final)) { done = Store.Open(final, out _); if (done != null) return; }
                if (Directory.Exists(job.Tmp)) Directory.Delete(job.Tmp, true);
                Directory.CreateDirectory(Path.Combine(job.Tmp, "files"));
                // 手元にある同じ中身（今の版・前に取った版・base）はハードリンク（だめなら写す）
                var local = LocalIndex(runDir, run, latDir, lat);
                foreach (ReleaseFile f in m.Files)
                {
                    if (local.TryGetValue(f.Sha256, out string src))
                    {
                        string dst = Store.FilePath(job.Tmp, f);
                        if (File.Exists(dst)) continue;   // 同じ中身が2つの名前で載っている
                        if (LinkOrCopy(src, dst)) job.Linked++;
                        job.Reused++;
                    }
                    else job.Todo.Enqueue(f);
                }
            }, err =>
            {
                if (_job != job) return;
                job.Busy = false;
                if (err != null) { Fail("用意で例外: " + err.Message); return; }
                if (done != null) { _job = null; LoaderPlugin.Log.LogInfo($"[EverheimLoader] 版 {m.Version} はキャッシュにある"); P.OnDownloaded(done, final); return; }
                LoaderPlugin.Log.LogInfo($"[EverheimLoader] 新しい版 {m.Version} を取ってくる（全部 {m.Files.Count}・手元から {job.Reused}（うちリンク {job.Linked}）・取る {job.Todo.Count}・用意 {(Time.realtimeSinceStartup - t0) * 1000f:0}ms 別スレッド・道 {(_httpHost != null ? "HTTP " + _httpHost + ":" + _httpPort : "ゲームの通信")}）");
                job.StartedAt = Time.realtimeSinceStartup;
                FetchHttpThenRpc(job);
            });
        }

        /// <summary>手元の確かめ済みの版の、sha256 → ファイルの場所。</summary>
        internal static Dictionary<string, string> LocalIndex(string runDir, Manifest run, string latDir, Manifest lat)
        {
            var idx = new Dictionary<string, string>(StringComparer.Ordinal);
            void Add(string dir, Manifest mm)
            {
                if (mm == null) return;
                foreach (ReleaseFile f in mm.Files)
                {
                    string p = Store.FilePath(dir, f);
                    if (!idx.ContainsKey(f.Sha256) && File.Exists(p) && new FileInfo(p).Length == f.Size) idx[f.Sha256] = p;
                }
            }
            Add(runDir, run);
            Add(latDir, lat);
            return idx;
        }

        private static void Next()
        {
            Job j = _job;
            if (j == null) return;
            if (j.Todo.Count == 0) { Finish(); return; }
            j.Cur = j.Todo.Dequeue();
            j.Buf = new MemoryStream();
            j.Retries = 0;
            Request();
        }

        private static void Request()
        {
            Job j = _job;
            var pkg = new ZPackage();
            pkg.Write(j.M.Version); pkg.Write(j.Cur.Path); pkg.Write((int)j.Buf.Length);
            j.LastAt = Time.realtimeSinceStartup;
            ZRoutedRpc.instance.InvokeRoutedRPC(RpcGet, pkg);
        }

        private static void OnChunk(long sender, ZPackage pkg)
        {
            Job j = _job;
            if (j == null || j.Cur == null || ZNet.instance == null || ZNet.instance.IsServer()) return;
            try
            {
                string ver = pkg.ReadString(), path = pkg.ReadString();
                int offset = pkg.ReadInt(), total = pkg.ReadInt();
                byte[] data = pkg.ReadByteArray();
                if (ver != j.M.Version || path != j.Cur.Path || offset != j.Buf.Length) return;   // 古い返事
                if (total != j.Cur.Size) { Fail("大きさが目録と違う: " + path); return; }
                j.Buf.Write(data, 0, data.Length);
                j.FetchedBytes += data.Length;
                if (j.Buf.Length < total && data.Length > 0) { j.Retries = 0; Request(); return; }
                byte[] all = j.Buf.ToArray();
                ReleaseFile cur = j.Cur;
                string dst = Store.FilePath(j.Tmp, cur);
                bool ok = false;
                j.Busy = true;
                RunBg(() =>
                {
                    if (Signature.Sha256Hex(all) != cur.Sha256) return;
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.WriteAllBytes(dst, all);
                    ok = true;
                }, err =>
                {
                    if (_job != j) return;
                    j.Busy = false;
                    if (err != null) { Fail("書けなかった: " + cur.Path + "（" + err.Message + "）"); return; }
                    if (!ok) { Fail("中身が目録と違う: " + cur.Path); return; }
                    j.Fetched++;
                    Next();
                });
            }
            catch (Exception e) { Fail("受け取りで例外: " + e.Message); }
        }

        private static void Finish()
        {
            Job j = _job;
            j.Busy = true;
            string final = Path.Combine(Releases, j.M.Version);
            Manifest m = null;
            string why = null;
            float t0 = Time.realtimeSinceStartup;
            RunBg(() =>
            {
                File.WriteAllBytes(Path.Combine(j.Tmp, "manifest.txt"), j.M.Raw);
                File.WriteAllBytes(Path.Combine(j.Tmp, "manifest.sig"), j.M.Sig);
                m = Store.Open(j.Tmp, out why);   // 全ファイルの署名と sha256 を1回だけ確かめる
                if (m == null) return;
                if (Directory.Exists(final)) Directory.Delete(final, true);
                Directory.Move(j.Tmp, final);
            }, err =>
            {
                if (_job != j) return;
                _job = null;
                if (err != null) { Fail("置けなかった: " + err.Message); return; }
                if (m == null) { Fail("置いた後の確かめで合わない: " + why); return; }
                LoaderPlugin.Log.LogInfo($"[EverheimLoader] 版 {m.Version} を受け取った（取った {j.Fetched} ファイル（うち HTTP {j.HttpFiles}）・{j.FetchedBytes:N0} バイト・手元から {j.Reused}・取るのに {(t0 - j.StartedAt):0.0} 秒・確かめ {(Time.realtimeSinceStartup - t0) * 1000f:0}ms 別スレッド）");
                P.OnDownloaded(m, final);
            });
        }

        private static void Fail(string why)
        {
            LoaderPlugin.Log.LogError("[EverheimLoader] 🔴 新しい版を取れなかった（" + why + "）。今の版のまま遊べる");
            P.Notice("Everheim 更新の取得に失敗 ― 今の版のまま");
            try { if (_job != null && Directory.Exists(_job.Tmp)) Directory.Delete(_job.Tmp, true); } catch { }
            _job = null;
        }
    }
}
