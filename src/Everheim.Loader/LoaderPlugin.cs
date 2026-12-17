using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Everheim.Loader
{
    /// <summary>
    /// Everheim のローダー（2026-11-14・docs/design/auto_update_requirements.md）。
    ///
    /// サーバー（専用サーバー）:
    ///   BepInEx/EverheimRelease/released.txt が指す版を読み込み、接続してきた友人へ目録を渡し、頼まれたファイルを分けて送る。
    ///   released.txt が書き換わったら（tools/release.py publish）、つながっている全員へ新しい目録を送る。
    /// クライアント:
    ///   起動時に BepInEx/cache/Everheim/current.txt の版（無ければ一式に入っていた base）を読み込む。
    ///   サーバーの目録が違えば足りないファイルを取ってきて、署名と sha256 を確かめてから置き、知らせを出す。
    ///   入り直し（メインメニューへ戻ったとき）に Everheim を差し替える。VNEI は次の起動で効く。
    ///   他人の mod の構成が違えば、メニューへ戻ったときに導入の道具を起動してゲームを閉じる（道具が入れ直してゲームを起動する）。
    /// 🔴 どこかで失敗しても、今の版のまま遊べることを最優先にする（受け入れ条件6）。
    /// </summary>
    [BepInPlugin(Guid, "Bifrost", Version)]   // 2026-11-18 作者決裁で名前を Bifrost に（GUID とフォルダは前のまま＝配った物と設定を壊さない）
    [BepInDependency("com.jotunn.jotunn", BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class LoaderPlugin : BaseUnityPlugin
    {
        public const string Guid = "evar.everheim.loader";
        public const string Version = "1.1.0";

        internal static ManualLogSource Log;
        internal static LoaderPlugin Instance;

        internal readonly ContentHost Content = new ContentHost();
        internal bool IsDedicated;

        // 起動時に読んだ版と、いま差し替えに使う版
        internal Manifest Running;
        internal string RunningDir;

        // クライアント
        internal string CacheRoot;      // BepInEx/cache/Everheim
        internal Manifest Latest;       // 取ってきて確かめ終えた版
        internal string LatestDir;
        private bool _pendingSwap, _pendingUpdater, _swapping;
        private readonly Queue<string> _notices = new Queue<string>();
        private float _menuSince = -1f;
        private bool _notesChecked;     // このメニュー滞在で更新内容の窓を見たか

        // サーバー
        internal string ReleaseRoot;    // BepInEx/EverheimRelease
        internal Manifest Released;
        internal string ReleasedDir;
        private DateTime _releasedStamp;
        private float _nextReleaseCheck;

        private Harmony _harmony;
        internal SwapTest Test;
        internal bool ForceSwapRequested;   // 試験: 同じ中身で差し替える
        // 2026-11-14 1段目: 差し替えでプレハブの調整が二重に掛かったので既定で切った。
        // 2段目: 元の値の控えを AppDomain（Originals.cs）へ移し、Everheim の当て方を「控えから計算して代入／あれば足さない」に直したので、既定を true に戻した。
        // おかしければ false にすると、受け取った版は current.txt に書くだけで、次のゲームの起動で最初から読む（元のリポジトリ の DECISIONS を `二重に掛からない` で Grep）。
        internal ConfigEntry<bool> InGameSwap;

        // HTTP の道（2026-11-18・AutoModpack の形。HttpServe.cs / HttpFetch.cs）
        internal ConfigEntry<bool> HttpServeOn, HttpUse;
        internal ConfigEntry<int> HttpPort;
        internal ConfigEntry<string> HttpPublicHost;

        /// <summary>専用サーバーのゲームのポート（コマンドラインの -port。無ければ 2456）。</summary>
        private static int GamePort()
        {
            string[] a = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < a.Length; i++)
                if (a[i] == "-port" && int.TryParse(a[i + 1], out int p) && p > 0) return p;
            return 2456;
        }

        /// <summary>HTTP の配り口が渡すファイルを、いま出している版に合わせる。</summary>
        private void ServeReleasedOverHttp()
        {
            if (!HttpServe.Running || Released == null) return;
            var map = new List<KeyValuePair<string, string>>();
            foreach (ReleaseFile f in Released.Files) map.Add(new KeyValuePair<string, string>(f.Sha256, Store.FilePath(ReleasedDir, f)));
            HttpServe.SetFiles(Released.Version, map, Released.Raw, Released.Sig);
        }

        /// <summary>サーバーの合言葉（EverheimRelease/http_token.txt・無ければ作る）。起動直後の取得で目録を渡す相手を絞る。</summary>
        private void LoadToken()
        {
            string path = Path.Combine(ReleaseRoot, "http_token.txt");
            string t = Store.ReadText(path);
            if (string.IsNullOrEmpty(t) || t.Length < 32)
            {
                var b = new byte[24];
                using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create()) rng.GetBytes(b);
                t = BitConverter.ToString(b).Replace("-", "").ToLowerInvariant();
                try { Directory.CreateDirectory(ReleaseRoot); Store.WriteText(path, t); }
                catch (Exception e) { Log.LogWarning("[EverheimLoader] 合言葉を書けない（起動直後の取得は使えない）: " + e.Message); t = ""; }
            }
            HttpServe.Token = t;
        }

        private void Awake()
        {
            Log = Logger;
            Instance = this;
            Originals.Ensure();   // 元の値の控え（Everheim より先に作る）
            IsDedicated = Paths.ProcessName.IndexOf("server", StringComparison.OrdinalIgnoreCase) >= 0;
            CacheRoot = Path.Combine(Paths.CachePath, "Everheim");
            ReleaseRoot = Path.Combine(Paths.BepInExRootPath, "EverheimRelease");
            try { Directory.CreateDirectory(Path.Combine(CacheRoot, "releases")); } catch (Exception e) { Log.LogWarning("[EverheimLoader] キャッシュの置き場を作れない: " + e.Message); }
            string baseDir = Path.Combine(Path.GetDirectoryName(Info.Location) ?? Paths.PluginPath, "base");

            // 読む版を選ぶ（サーバー: 出した版 → base ／ クライアント: キャッシュの今の版 → base）
            string dir = null;
            Manifest m = null;
            string why;
            if (IsDedicated)
            {
                string ver = Store.ReadText(Path.Combine(ReleaseRoot, "released.txt"));
                if (!string.IsNullOrEmpty(ver) && Manifest.SafeName(ver))
                {
                    dir = Path.Combine(Path.Combine(ReleaseRoot, "releases"), ver);
                    m = Store.Open(dir, out why);
                    if (m == null) Log.LogError($"[EverheimLoader] 出した版 {ver} を読めない（{why}）。base で動く");
                }
            }
            else
            {
                string ver = Store.ReadText(Path.Combine(CacheRoot, "current.txt"));
                if (!string.IsNullOrEmpty(ver) && Manifest.SafeName(ver))
                {
                    dir = Path.Combine(Path.Combine(CacheRoot, "releases"), ver);
                    m = Store.Open(dir, out why);
                    if (m == null) Log.LogWarning($"[EverheimLoader] キャッシュの版 {ver} を読めない（{why}）。base で動く");
                }
            }
            Manifest bootGot = null;
            if (!IsDedicated)
            {
                SelfUpdate.Cleanup();
                // 2026-11-18: ゲームに入る前に、前に入ったサーバーから最新を取る（Boot.cs）。取れなければ手元の版で起動する
                var bootOn = Config.Bind("Update", "FetchAtStartup", true, "true: 起動直後（ゲームに入る前）に、前に入ったサーバーから最新の版を取ってから Everheim を読む。取れなければ手元の版で起動する");
                if (bootOn.Value)
                {
                    try
                    {
                        Manifest baseM = Store.Open(baseDir, out _);
                        string curVer = m?.Version;
                        bootGot = Boot.TryFetch(CacheRoot, curVer, m, m != null ? dir : null, baseM, baseDir, out string bootDir);
                        if (bootGot != null) { m = bootGot; dir = bootDir; }
                    }
                    catch (Exception e) { Log.LogWarning("[EverheimLoader] 起動直後の取得で例外（手元の版で起動する）: " + e.Message); bootGot = null; }
                }
            }
            if (m == null)
            {
                dir = baseDir;
                m = Store.Open(dir, out why);
                if (m == null) Log.LogError($"[EverheimLoader] 🔴 一式の base も読めない（{why}）。Everheim を読まずに起動する");
            }
            if (m != null)
            {
                Running = m;
                RunningDir = dir;
                Content.LoadAtStartup(dir, m);
                if (IsDedicated) { Released = m; ReleasedDir = dir; _releasedStamp = Stamp(); }
                if (bootGot != null)
                {
                    Latest = m; LatestDir = dir;
                    int cfg = ApplyConfigs(m, dir);
                    _cfgRestart = false;   // 起動の途中（他の mod が設定を読む前）に当てたので、この起動で効く
                    List<string> diff = ModDiff(m);
                    _pendingUpdater = diff.Count > 0;
                    Log.LogInfo($"[EverheimLoader] 起動直後に取った版 {m.Version} で起動した（設定 {cfg} 件・mod の違い {diff.Count} 件）");
                    if (diff.Count > 0) Notice(UpdaterAvailable() ? "mod の更新あり ― メニューに戻ると入れ直して再起動" : "mod の更新あり ― 導入の道具で入れ直す");
                }
                SelfUpdate.Check(m, dir);
            }

            // 2026-11-14: 古い Loader（1件ずつ作り直す・ワールドを抜けると数十秒固まる）が読む InGameSwap は配布で false にした。
            // まとめて作り直す新しい Loader だけが、別の名前の FastSwap を読んでプレイ中に差し替える。
            InGameSwap = Config.Bind("Update", "FastSwap", true, "true: 受け取った Everheim をメニューへ戻ったときに差し替える。false: 次のゲームの起動で読む");
            HttpServeOn = Config.Bind("Http", "Serve", true, "専用サーバー: 出した版のファイルを HTTP（TCP）でも渡す。速い道。だめなら友人はゲームの通信で取る");
            HttpPort = Config.Bind("Http", "Port", 0, "専用サーバー: HTTP で渡す TCP のポート。0 はゲームのポート（-port）と同じ番号");
            HttpPublicHost = Config.Bind("Http", "PublicHost", "", "専用サーバー: 友人が HTTP でつなぐ先の名前か IP。空なら友人がゲームでつないだ先と同じ");
            HttpUse = Config.Bind("Http", "Use", true, "クライアント: サーバーが HTTP の道を知らせてきたら、そちらで取る（だめならゲームの通信へ戻る）");
            HttpServe.Log = s => Log.LogInfo(s);
            HttpServe.Warn = s => Log.LogWarning(s);
            if (IsDedicated && HttpServeOn.Value)
            {
                LoadToken();
                if (HttpServe.Start(HttpPort.Value > 0 ? HttpPort.Value : GamePort())) ServeReleasedOverHttp();
            }
            Test = new SwapTest(this, Config);
            AutoRejoin.Bind(Config);
            _harmony = new Harmony(Guid);
            _harmony.PatchAll(typeof(LoaderPlugin).Assembly);
            SceneManager.sceneUnloaded += OnSceneUnloaded;
            Log.LogInfo($"[EverheimLoader] 起動（{(IsDedicated ? "サーバー" : "クライアント")}・版 {Running?.Version ?? "なし"}）");
        }

        private static DateTime Stamp(string path)
        {
            try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; } catch { return DateTime.MinValue; }
        }
        private DateTime Stamp() => Stamp(Path.Combine(ReleaseRoot, "released.txt"));

        private void Update()
        {
            try
            {
                if (IsDedicated) ServerTick();
                else ClientTick();
            }
            catch (Exception e)
            {
                Log.LogWarning("[EverheimLoader] 更新の処理で例外（遊びは続く）: " + e.Message);
            }
        }

        // ------------------------------------------------------------------ サーバー

        private void ServerTick()
        {
            if (Time.realtimeSinceStartup < _nextReleaseCheck) return;
            _nextReleaseCheck = Time.realtimeSinceStartup + 3f;
            DateTime st = Stamp();
            if (st == _releasedStamp) return;
            _releasedStamp = st;
            string ver = Store.ReadText(Path.Combine(ReleaseRoot, "released.txt"));
            if (string.IsNullOrEmpty(ver) || !Manifest.SafeName(ver) || ver == Released?.Version) return;
            string dir = Path.Combine(Path.Combine(ReleaseRoot, "releases"), ver);
            Manifest m = Store.Open(dir, out string why);
            if (m == null) { Log.LogError($"[EverheimLoader] 出した版 {ver} を読めない（{why}）。前の版 {Released?.Version} を配り続ける"); return; }
            Released = m;
            ReleasedDir = dir;
            SelfUpdate.Check(m, dir);   // サーバー自身のローダーも、次の再起動から新しい物
            Net.ClearServerCache();
            ServeReleasedOverHttp();
            bool code = Running?.Find("everheim")?.Sha256 != m.Find("everheim")?.Sha256;
            Log.LogInfo($"[EverheimLoader] 新しい版を出した: {ver}（ファイル {m.Files.Count}・mod {m.Mods.Count}）。つながっている全員へ知らせる" +
                        (code ? "。🔵 Everheim の dll が変わった版＝サーバー自身は再起動するまで前の Everheim で動く" : ""));
            Net.BroadcastManifest();
        }

        // ------------------------------------------------------------------ クライアント

        private void ClientTick()
        {
            Net.ClientTick();
            Test.Tick(_pendingSwap);
            TrackSpawn();
            if (_kickWanted) TryKick();

            if (_notices.Count > 0 && Player.m_localPlayer != null && MessageHud.instance != null)
            {
                string msg = _notices.Dequeue();
                MessageHud.instance.ShowMessage(MessageHud.MessageType.Center, msg);
            }

            // 予備: メインメニューに居て、差し替えがまだなら（場面の捨てる合図を取り逃した時）
            bool atMenu = FejdStartup.instance != null && ZNet.instance == null;
            if (!atMenu) { _menuSince = -1f; _notesChecked = false; return; }
            MenuVersion();
            RestartPopup();
            NotesPopup();
            if (_menuSince < 0f) _menuSince = Time.realtimeSinceStartup;
            AutoRejoin.TickMenu(Time.realtimeSinceStartup - _menuSince);
            if ((_pendingSwap || _pendingUpdater || ForceSwapRequested) && Time.realtimeSinceStartup - _menuSince > 1f) ApplyPending("メニュー");
        }

        private TMPro.TMP_Text _menuLabel;
        private string _menuShown;

        /// <summary>タイトル画面の版の表示（バニラの m_versionLabel）の下に、今動いている Everheim の版を足す（2026-11-18 作者選択）。</summary>
        private void MenuVersion()
        {
            try
            {
                TMPro.TMP_Text t = FejdStartup.instance.m_versionLabel;
                if (t == null) return;
                string v = Content.EverheimVersion ?? Running?.Version;
                if (string.IsNullOrEmpty(v)) return;
                string line = "Everheim " + (v.Length > 15 ? v.Substring(0, 15) : v);   // 20261118-224307
                if (ReferenceEquals(t, _menuLabel) && t.text.EndsWith(line)) return;
                string baseText = t.text;
                if (_menuShown != null && baseText.EndsWith("\n" + _menuShown)) baseText = baseText.Substring(0, baseText.Length - _menuShown.Length - 1);
                t.text = baseText + "\n" + line;
                _menuLabel = t;
                _menuShown = line;
            }
            catch { }
        }

        private void OnSceneUnloaded(Scene scene)
        {
            if (IsDedicated || scene.name != "main") return;
            if (_pendingSwap || _pendingUpdater || ForceSwapRequested) ApplyPending("ゲームの場面を捨てた");
        }

        internal void Notice(string msg)
        {
            Log.LogInfo("[EverheimLoader] 知らせ: " + msg);
            if (_notices.Count < 4) _notices.Enqueue(msg);
        }

        /// <summary>取ってきて確かめ終えた版を受け取る（Net から呼ばれる）。</summary>
        internal void OnDownloaded(Manifest m, string dir)
        {
            Latest = m;
            LatestDir = dir;
            Store.WriteText(Path.Combine(CacheRoot, "current.txt"), m.Version);
            int cfg = ApplyConfigs(m, dir);
            bool code = m.Find("everheim")?.Sha256 != Content.EverheimSha;
            bool vnei = m.Find("vnei") != null && m.Find("vnei").Sha256 != Content.VneiSha;
            if (vnei && ContentHost.PlaceVnei(dir, m.Find("vnei"))) Content.VneiSha = m.Find("vnei").Sha256;   // 素の dll として置く。次の起動で効く
            if (vnei) _vneiRestart = true;
            List<string> diff = ModDiff(m);
            SelfUpdate.Check(m, dir);
            // 2026-11-21: 差し替え（メニューへ戻ったときに新しい Everheim を読む）はやめ、ゲームの再起動で効かせる。
            //   差し替えで古い版の「済み」の印だけが引き継がれ、友人の端末で箱・置き換えの設定が空のまま動いた（元のリポジトリ の DECISIONS を `差し替えの引き継ぎ` で Grep）。
            _pendingSwap = false;
            if (!code) { Content.EverheimVersion = m.Version; Running = m; RunningDir = dir; }   // 中身が同じ版（設定だけ）は、もう今の版
            _pendingUpdater = diff.Count > 0;
            Log.LogInfo($"[EverheimLoader] 版 {m.Version} を置いた（Everheim {(code ? "変わった" : "同じ")}・VNEI {(vnei ? "変わった" : "同じ")}・設定 {cfg} 件・mod の違い {diff.Count} 件）");
            if (diff.Count > 0)
            {
                Log.LogInfo("[EverheimLoader] mod の違い: " + string.Join(", ", diff.ToArray()));
                Notice(UpdaterAvailable() ? "mod の更新あり ― メニューに戻ると入れ直して再起動" : "mod の更新あり ― 導入の道具で入れ直す");
            }
            // 2026-11-18: VNEI も変わった版は、Everheim をログアウトで差し替えても VNEI が古いまま残るので、再起動を案内する
            //   （作者「ローダーの"入りなおすと反映"が機能していません」。「入り直す」をゲームの終了と取られていたので、ログアウトと書く）
            // 2026-11-21 作者「参加したとき、入りなおしたら反映されるよっていう文字が流れてくる。適切なタイミングに出るように直して。」
            //   入室のときに古い版で入ると、受け取り終えたここで「再起動で反映」を溜め、ワールドに入った直後に流れてからメニューへ戻され、
            //   再起動の窓が出ていた（同じことを2回言う）。入室のときに取った版は、Everheim が違えば窓（KickForRestart）が言うので流さず、
            //   設定だけの更新は入る前に効いているので流さない。遊んでいる最中にサーバーが新しい版を出したときだけ流す。
            bool joinDl = JoinDownload;
            JoinDownload = false;
            if (diff.Count > 0) { }
            else if (code) { if (!joinDl) Notice("Everheim 更新 ― ゲームの再起動で反映"); }
            else if (vnei) Notice("Everheim 更新 ― VNEI はゲームの再起動で反映");
            else if (cfg > 0) { if (!joinDl) Notice("Everheim の設定を更新"); }
            Prune();
            if (KickAfterDownload)
            {
                KickAfterDownload = false;
                if (code) KickForRestart();
            }
        }

        internal bool KickAfterDownload;   // 入室のときに Everheim が違った。受け取り終えたらメニューへ戻す
        internal bool JoinDownload;        // 今取っている版は入室のときの目録のもの（知らせを絞る）
        private bool _restartPopup;

        /// <summary>入室をやめてメニューへ戻し、メニューで再起動を知らせる。</summary>
        /// <remarks>
        /// 2026-11-26 作者「妙なバグがはっせいしている。原因の特定と改善をして」（友人「ワールドはいるときこうなって再起動必須になる」）:
        ///   ここでは印を立てるだけにし、ログアウトは毎コマの処理（TryKick）から、キャラが出て落ち着いてから行う。
        ///   以前はその場で Game.Logout を呼んでいた。同じ版をこの起動でもう受け取っていると、入室の目録が届いた瞬間＝キャラが出る前の
        ///   読み込みの途中、しかも通信の受け取りの処理の中からログアウトしていた。友人の画面が「HUD が初期の文字のまま・カメラが初期の位置」で
        ///   止まったのは、キャラが一度も出ないまま場面が固まった形と一致する（元のリポジトリ の DECISIONS を `読み込みの途中でログアウト` で Grep）。
        /// </remarks>
        internal void KickForRestart()
        {
            Log.LogInfo("[EverheimLoader] Everheim がサーバーの版と違うので、入室をやめてメニューへ戻す（ゲームの再起動で新しい版が効く）。キャラが出て落ち着いてから戻す");
            _restartPopup = true;
            _restartPushes = 0;
            _restartNotesTaken = false;
            _notices.Clear();   // 窓が理由を言うので、溜めていた知らせは流さない
            _kickWanted = true;
            _kickSince = Time.realtimeSinceStartup;
        }

        private bool _kickWanted;
        private float _kickSince = -1f, _spawnedAt = -1f;
        internal const float KickAfterSpawn = 3f;    // 出てからこの秒たってから戻す
        internal const float KickGiveUp = 120f;      // 出ないまま、この秒たったら戻す

        /// <summary>メニューへ戻してよいか（キャラが出て KickAfterSpawn 秒・着地の演出の外・移動の途中でない。出ないまま KickGiveUp 秒たったら戻す）。</summary>
        internal static bool SafeToKick(bool hasPlayer, float sinceSpawn, bool inIntro, bool teleporting, float waited)
        {
            if (hasPlayer && sinceSpawn >= KickAfterSpawn && !inIntro && !teleporting) return true;
            return waited >= KickGiveUp;
        }

        private void TrackSpawn()
        {
            if (Player.m_localPlayer == null) _spawnedAt = -1f;
            else if (_spawnedAt < 0f) _spawnedAt = Time.realtimeSinceStartup;
        }

        private void TryKick()
        {
            Game g = Game.instance;
            if (g == null || ZNet.instance == null || g.IsShuttingDown()) { _kickWanted = false; return; }   // もうメニュー・抜けている途中
            float now = Time.realtimeSinceStartup;
            Player p = Player.m_localPlayer;
            bool has = p != null && _spawnedAt > 0f;
            if (!SafeToKick(has, has ? now - _spawnedAt : 0f, has && p.InIntro(), has && p.IsTeleporting(), now - _kickSince)) return;
            _kickWanted = false;
            Log.LogInfo($"[EverheimLoader] メニューへ戻す（{(has ? "キャラが出てから" : "キャラが出ないまま")}・{now - _kickSince:0.0} 秒待った）");
            try { g.Logout(true, true); }
            catch (Exception e) { Log.LogWarning("[EverheimLoader] メニューへ戻せなかった: " + e.Message); }
        }

        private int _restartPushes;
        private float _restartPushedAt = -1f;
        private bool _restartNotesTaken;
        private string _restartNotes;

        internal const float PopupSettle = 1.5f;   // メニューへ戻ってから窓を出すまで（NotesPopup と同じ）
        internal const float PopupCheck = 1f;      // 出してから、見えているかを確かめるまで
        internal const int PopupTries = 3;         // 見えなければ出し直す回数の上限

        /// <summary>
        /// 再起動の窓をこのこまでどうするか。0＝待つ・1＝出す・2＝出せた（終わり）・3＝諦める。
        /// 2026-11-27 作者「俺これ出てこない」（友人B。同じ版の入れ替えで、友人Fには窓が出た）:
        ///   前はメニューへ戻った最初のこまで1回だけ出し、見えたかを確かめずに印を下ろしていた。場面の入れ替わりの途中で出すと、
        ///   消える側の窓へ積まれて見えないまま終わる筋がある（BigPopup.cs の 2026-11-27 の直しと同じ形・段B）。
        ///   NotesPopup と同じく落ち着いてから出し、見えなければ出し直す。
        /// </summary>
        internal static int RestartPopupStep(float atMenuFor, int pushes, float sincePush, bool visible)
        {
            if (atMenuFor < PopupSettle) return 0;
            if (pushes == 0) return visible ? 0 : 1;   // ほかの窓が出ていれば閉じるのを待つ
            if (visible) return 2;
            if (sincePush < PopupCheck) return 0;
            return pushes >= PopupTries ? 3 : 1;
        }

        private void RestartPopup()
        {
            if (!_restartPopup) return;
            float now = Time.realtimeSinceStartup;
            int step = RestartPopupStep(_menuSince < 0f ? 0f : now - _menuSince, _restartPushes,
                                        _restartPushes > 0 ? now - _restartPushedAt : 0f, UnifiedPopup.IsVisible());
            if (step == 0) return;
            if (step == 2 || step == 3)
            {
                _restartPopup = false;
                if (step == 2) Log.LogInfo($"[EverheimLoader] 再起動の窓が見えた（{_restartPushes} 回目で）");
                else Log.LogWarning($"[EverheimLoader] 再起動の窓を {_restartPushes} 回出したが見えなかった（UnifiedPopup が使えない）");
                return;
            }
            if (!_restartNotesTaken) { _restartNotes = TakeNotes(); _restartNotesTaken = true; }
            _restartPushes++;
            _restartPushedAt = now;
            if (_restartPushes == 1 && AutoRejoin.Offer(_restartNotes)) return;   // 自動で起動し直して同じサーバーへ入り直す（AutoRejoin.cs）
            string text = "新しい版を受け取りました。ゲームを再起動してから入ってください。" + (_restartNotes != null ? "\n\n" + _restartNotes : "");
            try { UnifiedPopup.Push(new WarningPopup("Everheim", text, BigPopup.Close, false)); BigPopup.Apply(); }   // 更新内容つきなので画面の8割（BigPopup.cs）
            catch (Exception e) { Log.LogWarning("[EverheimLoader] 再起動の知らせを出せなかった: " + e.Message); }
        }

        /// <summary>
        /// 2026-11-26 作者「版の更新通知を受け取ったプレイヤーが抜けた後、何が更新されたのかを箇条書きで端的でわかりやすく知れるようにしてあげたい。」
        /// メニューに居るとき、まだ見ていない版の更新内容（版の notes/notes.txt。release.py が P 番号の「友人へ」から作る）を窓で1回見せる。
        /// </summary>
        private void NotesPopup()
        {
            if (_notesChecked || _restartPopup || UnifiedPopup.IsVisible()) return;
            if (_menuSince < 0f || Time.realtimeSinceStartup - _menuSince < 1.5f) return;   // メニューが落ち着いてから
            _notesChecked = true;
            string notes = TakeNotes();
            if (notes == null) return;
            // 2026-11-26 作者「プレイヤーに抜けてもらった後、ゲーム自体を再起動しなければいけないのか、サーバーに再参加するだけでいいのかをパッチノートみたいな感じでお知らせしたい。」
            string how = NeedRestart() ? "【ゲームの再起動が必要】" : "【サーバーに入り直すだけで反映】";
            Log.LogInfo("[EverheimLoader] 更新の窓: " + how);
            try { UnifiedPopup.Push(new WarningPopup("Everheim の更新", how + "\n\n" + notes, BigPopup.Close, false)); BigPopup.Apply(); }   // 画面の8割（BigPopup.cs）
            catch (Exception e) { Log.LogWarning("[EverheimLoader] 更新内容を出せなかった: " + e.Message); }
        }

        /// <summary>まだ見ていない節を「月日＋・箇条」の文にして返し、見た印を進める。無ければ null。</summary>
        internal string TakeNotes()
        {
            try
            {
                Manifest m = Latest ?? Running;
                string dir = Latest != null ? LatestDir : RunningDir;
                ReleaseFile f = m?.Find("notes");
                if (f == null || dir == null) return null;
                string path = Store.FilePath(dir, f);
                if (!File.Exists(path)) return null;
                string seenPath = Path.Combine(CacheRoot, "notes_seen.txt");
                string seen = Store.ReadText(seenPath);
                string text = NotesText(File.ReadAllText(path), seen, out string newest);
                if (newest != null) Store.WriteText(seenPath, newest);
                if (text != null) Log.LogInfo("[EverheimLoader] 更新内容を見せた（" + newest + " まで）");
                return text;
            }
            catch (Exception e) { Log.LogWarning("[EverheimLoader] 更新内容を読めなかった: " + e.Message); return null; }
        }

        /// <summary>
        /// notes.txt（「# 20261126-190000」の見出しと「- 箇条」の行。新しい節が先頭）から、seen より新しい節を文にする。
        /// seen が無い（初めて）ときは一番新しい節だけ。newest は一番新しい見出し。
        /// </summary>
        internal static string NotesText(string raw, string seen, out string newest)
        {
            newest = null;
            var sb = new System.Text.StringBuilder();
            string cur = null;
            bool take = false;
            int sections = 0, lines = 0, more = 0;
            foreach (string l0 in raw.Replace("\r", "").Split('\n'))
            {
                string l = l0.Trim();
                if (l.StartsWith("# "))
                {
                    cur = l.Substring(2).Trim();
                    if (newest == null) newest = cur;
                    // 初めて（seen が無い）なら、一番新しい節と同じ日の節を全部（遊んでいる間に重ねて出した版は、最後の1つしか届かないため）
                    take = seen == null ? (sections == 0 || (newest.Length >= 8 && cur.Length >= 8 && string.CompareOrdinal(cur, 0, newest, 0, 8) == 0))
                                        : string.CompareOrdinal(cur, seen) > 0;
                    if (take)
                    {
                        sections++;
                        if (sb.Length > 0) sb.Append("\n");
                        sb.Append(Day(cur)).Append("\n");
                    }
                    continue;
                }
                if (!take || !l.StartsWith("- ")) continue;
                string b = l.Substring(2).Trim();
                var rest = System.Text.RegularExpressions.Regex.Match(b, "^ほか ([0-9]{1,4}) 件$");   // release.py が窓から外した行の数
                if (rest.Success) { more += int.Parse(rest.Groups[1].Value); continue; }
                if (lines < 12) { sb.Append("・").Append(b).Append("\n"); lines++; }
                else more++;   // 黙って落とさない（2026-11-30・全部はゲーム内のパッチノートに載る）
            }
            if (more > 0) sb.Append("\nほか ").Append(more).Append(" 件");
            return sections > 0 && lines > 0 ? sb.ToString().TrimEnd() : null;
        }

        private static string Day(string stamp)   // 20261126-190000 → 11月26日
        {
            if (stamp != null && stamp.Length >= 8 && int.TryParse(stamp.Substring(4, 2), out int mo) && int.TryParse(stamp.Substring(6, 2), out int d))
                return mo + "月" + d + "日";
            return stamp ?? "";
        }

        private void ApplyPending(string when)
        {
            if (_swapping) return;
            _swapping = true;
            try
            {
                if (_pendingUpdater)
                {
                    _pendingUpdater = false;
                    if (RunUpdater()) return;
                }
                if (ForceSwapRequested && !_pendingSwap)
                {
                    ForceSwapRequested = false;
                    Log.LogInfo($"[EverheimLoader/test] 同じ中身で差し替える（{when}）");
                    Content.SwapEverheim(RunningDir, Running, CacheRoot, force: true);
                    return;
                }
                ForceSwapRequested = false;
                if (_pendingSwap && Latest != null)
                {
                    _pendingSwap = false;
                    Log.LogInfo($"[EverheimLoader] 差し替える（{when}）");
                    if (Content.SwapEverheim(LatestDir, Latest, CacheRoot)) { Running = Latest; RunningDir = LatestDir; }
                }
            }
            catch (Exception e)
            {
                Log.LogError("[EverheimLoader] 🔴 差し替えで例外: " + e);
            }
            finally { _swapping = false; }
        }

        // ---- 設定ファイル（他人の mod の cfg / yml・Everheim の表）

        /// <summary>前に置いた版から変わったファイルだけ BepInEx/config へ書く（友人が手で変えた物を、こちらが変えていない限り潰さない）。</summary>
        private bool _cfgRestart, _vneiRestart;   // この起動の間に、起動し直さないと効かない物を受け取った

        internal static bool IsEverheimConfig(string path)
        {
            string p = (path ?? "").Replace('\\', '/');
            if (p.StartsWith("config/")) p = p.Substring("config/".Length);
            // サーバーから値が配られる（ServerConfig）のは evar.everheim.cfg だけ。Everheim/ の下（動きの bundle・技の表など）・ローダーと VNEI の cfg は起動で読む
            return string.Equals(p, "evar.everheim.cfg", StringComparison.OrdinalIgnoreCase);
        }

        private Dictionary<string, string> _effect;
        private string _effectSha;

        /// <summary>
        /// 書き換えた設定ファイルが、ゲームの再起動を要るか。版の中の表（種類 effect）の効き目が live / server / rejoin なら要らない、restart か表に無ければ要る。
        /// 表の無い古い版では、evar.everheim.cfg だけを要らないとする。
        /// </summary>
        internal bool ConfigNeedsRestart(Manifest m, string dir, string path)
        {
            ReleaseFile ef = m?.Find("effect");
            if (ef == null) return !IsEverheimConfig(path);
            if (_effect == null || _effectSha != ef.Sha256)
            {
                _effect = ParseEffect(File.ReadAllText(Store.FilePath(dir, ef)));
                _effectSha = ef.Sha256;
            }
            return !_effect.TryGetValue(path, out string e) || e == "restart";
        }

        internal static Dictionary<string, string> ParseEffect(string raw)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string l in raw.Replace("\r", "").Split('\n'))
            {
                if (l.Length == 0 || l[0] == '#') continue;
                string[] c = l.Split('\t');
                if (c.Length >= 2) d[c[0]] = c[1].Trim();
            }
            return d;
        }

        /// <summary>今メニューから入るのに、ゲームの再起動が要るか（Everheim の dll・VNEI・他人の mod の設定・mod の構成のどれかが、起動の後に届いた）。</summary>
        internal bool NeedRestart()
        {
            ReleaseFile ev = Latest?.Find("everheim");
            return (ev != null && Content.EverheimSha != null && ev.Sha256 != Content.EverheimSha) || _vneiRestart || _cfgRestart || _pendingUpdater;
        }

        private int ApplyConfigs(Manifest m, string dir)
        {
            string record = Path.Combine(CacheRoot, "config_applied.txt");
            var applied = new Dictionary<string, string>(StringComparer.Ordinal);
            if (File.Exists(record))
                foreach (string line in File.ReadAllLines(record))
                {
                    int tab = line.IndexOf('\t');
                    if (tab > 0) applied[line.Substring(tab + 1)] = line.Substring(0, tab);
                }
            else if (Running != null)
                foreach (ReleaseFile f in Running.Files) if (f.Kind == "config") applied[f.Path] = f.Sha256;   // 一式の base ＝導入の道具が置いた物

            int n = 0;
            var restartFiles = new List<string>();
            string backup = Path.Combine(Path.Combine(CacheRoot, "config_backup"), m.Version);
            foreach (ReleaseFile f in m.Files)
            {
                if (f.Kind != "config" || !f.Path.StartsWith("config/")) continue;
                if (applied.TryGetValue(f.Path, out string was) && was == f.Sha256) continue;
                string dst = Path.Combine(Paths.ConfigPath, f.Path.Substring("config/".Length).Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    if (File.Exists(dst))
                    {
                        string b = Path.Combine(backup, f.Path.Replace('/', Path.DirectorySeparatorChar));
                        Directory.CreateDirectory(Path.GetDirectoryName(b));
                        File.Copy(dst, b, true);
                    }
                    File.Copy(Store.FilePath(dir, f), dst, true);
                    applied[f.Path] = f.Sha256;
                    n++;
                    // 版の中の表（notes/config_effect.tsv・tools/gen_config_effect.py が作る）で、書き換えた設定が再起動を要るかを決める。表に無ければ再起動（重い方）
                    if (ConfigNeedsRestart(m, dir, f.Path)) { _cfgRestart = true; restartFiles.Add(f.Path); }
                }
                catch (Exception e) { Log.LogWarning($"[EverheimLoader] 設定を書けなかった: {f.Path}（{e.Message}）"); }
            }
            try { File.WriteAllLines(record, applied.Select(kv => kv.Value + "\t" + kv.Key).ToArray()); } catch { }
            if (restartFiles.Count > 0) Log.LogInfo("[EverheimLoader] 再起動で効く設定が変わった: " + string.Join(", ", restartFiles.Take(8).ToArray()) + (restartFiles.Count > 8 ? $" ほか {restartFiles.Count - 8} 件" : ""));
            return n;
        }

        // ---- 他人の mod の構成

        private string ProfileDir => Path.GetDirectoryName(Paths.BepInExRootPath);
        private string SetupDir => Path.Combine(Path.GetDirectoryName(ProfileDir) ?? ProfileDir, "setup");

        /// <summary>導入の道具が記録した構成（setup/installed.json）と、目録の mod を比べる。記録が無ければ（r2modman 等）比べない。</summary>
        internal List<string> ModDiff(Manifest m)
        {
            var diff = new List<string>();
            string path = Path.Combine(SetupDir, "installed.json");
            if (!File.Exists(path) || m.Mods.Count == 0) return diff;
            var have = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match x in Regex.Matches(File.ReadAllText(path), "\"name\"\\s*:\\s*\"([^\"]+)\"\\s*,\\s*\"version\"\\s*:\\s*\"([^\"]+)\""))
                have[x.Groups[1].Value] = x.Groups[2].Value;
            var want = new HashSet<string>(StringComparer.Ordinal);
            foreach (var kv in m.Mods)
            {
                want.Add(kv.Key);
                if (!have.TryGetValue(kv.Key, out string v)) diff.Add("足りない " + kv.Key + " " + kv.Value);
                else if (v != kv.Value) diff.Add("版が違う " + kv.Key + " " + v + "→" + kv.Value);
            }
            foreach (string k in have.Keys) if (!want.Contains(k)) diff.Add("余分 " + k);
            return diff;
        }

        private bool UpdaterAvailable() => File.Exists(Path.Combine(SetupDir, "install.ps1"));

        /// <summary>導入の道具を、mod だけ入れ直してゲームを起動する形で起動し、ゲームを閉じる。同じ版では1回だけ。</summary>
        private bool RunUpdater()
        {
            if (Latest == null || !UpdaterAvailable()) { Notice("mod の更新あり ― 導入の道具で入れ直す"); return false; }
            ReleaseFile inst = Latest.Find("install");
            if (inst == null) { Log.LogWarning("[EverheimLoader] 目録に導入の目録が無い。mod は入れ直さない"); return false; }
            // 2026-11-23: 版に導入の道具（kind=updater）があれば、それで setup\install.ps1 を新しくしてから走らせる
            //   （古い install.ps1 は Thunderstore に無い mod＝extmod を落とせない）。
            //   「一度試した」の印は 版＋道具の sha256。古いローダーが古い道具で試して落ちた版も、新しい道具でもう1回だけ試す。
            ReleaseFile upd = Latest.Find("updater");
            string key = upd == null ? Latest.Version : Latest.Version + " " + upd.Sha256;
            string tried = Path.Combine(CacheRoot, "updater_tried.txt");
            if (Store.ReadText(tried) == key)
            {
                Log.LogWarning($"[EverheimLoader] 版 {Latest.Version} の mod の入れ直しは一度試した。2回目は自動で走らせない（setup_log.txt を見る）");
                return false;
            }
            string ps1 = Path.Combine(SetupDir, "install.ps1");
            if (upd != null)
            {
                try
                {
                    string src = Store.FilePath(LatestDir, upd);
                    if (Signature.Sha256Hex(File.ReadAllBytes(src)) != upd.Sha256) throw new IOException("受け取った導入の道具の sha256 が目録と違う");
                    if (!File.Exists(ps1) || Signature.Sha256Hex(File.ReadAllBytes(ps1)) != upd.Sha256)
                    {
                        File.Copy(src, ps1, true);
                        Log.LogInfo($"[EverheimLoader] 導入の道具を版 {Latest.Version} の物にした（sha256 {ContentHost.Short(upd.Sha256)}）");
                    }
                }
                catch (Exception e) { Log.LogWarning("[EverheimLoader] 導入の道具を新しくできなかった（今ある道具で走らせる）: " + e.Message); }
            }
            Store.WriteText(tried, key);
            string args = $"-NoProfile -ExecutionPolicy Bypass -File \"{ps1}\" -ModsOnly -ManifestFile \"{Store.FilePath(LatestDir, inst)}\" " +
                          $"-Target \"{ProfileDir}\" -GameDir \"{Paths.GameRootPath}\" -WaitPid {Process.GetCurrentProcess().Id} -Launch";
            try
            {
                Process.Start(new ProcessStartInfo("powershell.exe", args) { UseShellExecute = true });
                Log.LogInfo("[EverheimLoader] mod の入れ直しの道具を起動した。ゲームを閉じる（道具が入れ直してから起動する）");
                Application.Quit();
                return true;
            }
            catch (Exception e)
            {
                Log.LogError("[EverheimLoader] 導入の道具を起動できなかった: " + e.Message);
                return false;
            }
        }

        /// <summary>キャッシュの版は、今の版・取ってきた版を含めて新しい3つだけ残す。</summary>
        private void Prune()
        {
            string root = Path.Combine(CacheRoot, "releases");
            var keep = new HashSet<string> { Running?.Version, Latest?.Version };
            // フォルダを消すのは別のスレッドで（ゲームの本線を止めない・2026-11-18）
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    foreach (DirectoryInfo d in new DirectoryInfo(root).GetDirectories().OrderByDescending(x => x.Name).Skip(3))
                        if (!keep.Contains(d.Name) && !d.Name.EndsWith(".tmp")) { try { d.Delete(true); } catch { } }
                }
                catch { }
            });
        }
    }
}
