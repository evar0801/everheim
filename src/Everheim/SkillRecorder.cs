using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **ボスの技を1つずつ出させて、技ごとの動画（mp4）にする**（検証専用・既定は無効・節 `94_SkillRecorder`）。
    ///
    /// なぜ要るか（2026-11-10・作者「見るのアホ面倒じゃない？わざわざゲームを起動して、そこまで進めないといけないの？」）:
    ///   当たり方は `94_CombatProbe`、骨の数値は `tools/motion.py judge` が機械で見ている。残っているのは**見た目**だけで、
    ///   それはゲームを起動してボスを出して技を待たないと見られなかった。ここはそれを機械にやらせる。
    ///
    /// 何をするか（クライアントでだけ。依頼ファイルが来たら1回ずつ）:
    ///   1. `tools/skill_rec.py` が `config/Everheim/skill_rec/request.txt` に依頼（どのボスのどの技か・出力先・ffmpeg）を書く。
    ///   2. プレイヤーの真上 200m に床を置き、時刻を昼・天気を晴れに固定し、プレイヤーを幽霊（敵に見えない）＋不死にする。
    ///   3. 的（飼いならした骸骨・AI を止める。`94_CombatProbe` と同じ作り）とボスを出し、ボスの AI に的を狙わせる。
    ///   4. 技ごとに: ボスの `SelectBestAttack` の答えをその技に差し替える → ボスが歩いて寄って撃つ →
    ///      技が始まった印（その技の札 `m_shared.m_name` を持って `InAttack()`）の 0.6 秒前から、終わった印（`InAttack()` が 0.5 秒続けて false）の
    ///      0.8 秒後までを mp4 にする。ボスの体力は 25% に保つ（体力の条件つきの技・大骨の第2段階の技が出るように）。
    ///      連携はセットの手を同じ差し替えで1つずつ順に出させる（本体の連携の間合いとは違う。下の Take の注記）。
    ///   5. 画面はカメラの描き先を専用の RenderTexture に替えて1コマずつ読み、ffmpeg の標準入力へ流す（窓が隠れていても撮れる）。
    ///
    /// 🔴 **時刻は録画に合わせて進める**（`Time.captureFramerate`）。描くのが遅くても動画は滑らかで、
    ///    待ちは全部「ゲームの時刻で何秒」「印が出たら」なので、実時間の当て推量（sleep・大きなタイムアウト）が要らない。
    /// 🔴 印の行（`SKILLREC_…`）は英字だけ。日本語の目印は PowerShell へ渡る途中で化けた（`combat_probe.py` の注記）。
    /// </summary>
    internal static class SkillRecorderConfig
    {
        public const string Section = "94_SkillRecorder";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> HeadFov;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", false,
                "🔴 検証専用（クライアントでだけ走る）。tools/skill_rec.py が書く依頼ファイル（config/Everheim/skill_rec/request.txt）を見て、" +
                "ボスの技を1つずつ出させて動画にする。実運用では false のままにする。\n" +
                "🔴 true のとき、保存先（キャラとワールド）をこのプロファイルの skill_rec_save へ差し替え、メニューから使い捨てのワールドへ自動で入る。");
            HeadFov = config.Bind(Section, "HeadFov", 70f,
                "一人称の録画（wpnh_<prefab>）の縦の画角（度）。見本の一人称の映像（DaD など）と刃の線を重ねて比べるとき、見本に合わせる。");
            LowPriority = config.Bind(Section, "LowPriority", true,
                "録画・試験のゲームの CPU の優先度を「通常以下」にする（同じ PC の専用サーバーに譲る）。Enabled が true のときだけ効く。");
            if (!Enabled.Value) return;
            // 🔴 クライアントは -savedir を読まない（読むのは FejdStartup.ParseServerArguments＝専用サーバーだけ）。
            //    同じ中身（Utils.SetSaveDataPath）をここで呼ぶ。本物の worlds_local・characters_local には触らない。
            SaveDir = Path.GetFullPath(Path.Combine(BepInEx.Paths.BepInExRootPath, "..", "skill_rec_save"));
            Directory.CreateDirectory(SaveDir);
            Utils.SetSaveDataPath(SaveDir);
            Plugin.Log.LogInfo(SkillRecorder.Tag + "保存先を差し替えた: " + SaveDir);
            // 同じ PC で友人の専用サーバーが動いている間も回せるよう、録画・試験のゲームは CPU の取り合いで譲る
            // （2026-11-23 作者「下げて」。Steam 経由の起動で道具の子プロセスにならないので、ゲーム自身が下げる）
            if (LowPriority.Value)
            {
                try
                {
                    var me = System.Diagnostics.Process.GetCurrentProcess();
                    me.PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal;
                    Plugin.Log.LogInfo(SkillRecorder.Tag + "優先度を下げた: " + me.PriorityClass);
                }
                catch (System.Exception e) { Plugin.Log.LogWarning(SkillRecorder.Tag + "優先度を下げられなかった: " + e.Message); }
            }
        }

        public static ConfigEntry<bool> LowPriority;

        internal static string SaveDir;
        public const string WorldName = "EverheimRec";
        public const string CharName = "everheim_test";
    }

    /// <summary>
    /// メニューが出たら、使い捨てのワールド（保存先は差し替え済み）へテスト用キャラで入る。
    /// 中身は FejdStartup.OnWorldStart の最後（ZNet.SetServer → ResetServerHost → TransitionToMainScene）と同じ。
    /// 専用サーバーへつながないので、サーバーの版や mod の食い違いで弾かれない（2026-11-10: 複製のサーバーは 1.0.15、ゲームは 1.0.21 で ErrorVersion）。
    /// </summary>
    [HarmonyPatch(typeof(FejdStartup), "Start")]
    public static class FejdStartup_Start_SkillRecorder
    {
        private static bool _done;

        private static void Postfix(FejdStartup __instance)
        {
            if (_done || SkillRecorderConfig.Enabled == null || !SkillRecorderConfig.Enabled.Value) return;
            _done = true;
            __instance.StartCoroutine(Go(__instance));
        }

        private static IEnumerator Go(FejdStartup fs)
        {
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 2f) yield return null;
            try
            {
                World w = World.GetCreateWorld(SkillRecorderConfig.WorldName, FileHelpers.FileSource.Local);
                AccessTools.Field(typeof(FejdStartup), "m_world").SetValue(fs, w);
                Game.SetProfile(SkillRecorderConfig.CharName, FileHelpers.FileSource.Local);
                ZNet.m_onlineBackend = OnlineBackendType.Steamworks;
                ZNet.SetServer(true, false, false, w.m_name, "", w);
                ZNet.ResetServerHost();
                // 🔴 これを立てないと LoadMainSceneIfBackendSelected が「Backend not retreived」を50回くり返して
                //    メニューへ戻る（2026-11-10 実測。OnWorldStart の中で立っている印）
                AccessTools.Field(typeof(FejdStartup), "m_startingWorld").SetValue(fs, true);
                Plugin.Log.LogInfo(SkillRecorder.Tag + $"SKILLREC_WORLD 使い捨てのワールド「{w.m_name}」へ入る（キャラ {SkillRecorderConfig.CharName}・保存先 {SkillRecorderConfig.SaveDir}）");
                AccessTools.Method(typeof(FejdStartup), "TransitionToMainScene").Invoke(fs, null);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError(SkillRecorder.Tag + "SKILLREC_FAIL ワールドへ入れない: " + e);
            }
        }
    }

    internal static class SkillRecorder
    {
        public const string Tag = "[Everheim/録画] ";
        internal static string Dir => Path.Combine(BepInEx.Paths.ConfigPath, "Everheim", "skill_rec");
        internal static string RequestPath => Path.Combine(Dir, "request.txt");

        private static GameObject _hostGo;

        /// <summary>ボスの攻撃の差し替え。Block は「攻撃しない」、Pass は「本体と連携に任せる」。</summary>
        internal enum Mode { Pass, Block, Force }
        internal static Humanoid Boss;
        internal static Mode BossMode = Mode.Pass;
        internal static string ForcedItem;
        internal static int PickCalls;   // SelectBestAttack が呼ばれた回数（診断用）

        internal static Rec Current;    // 録っている間だけ非 null
        internal static CamPlan Cam;    // 録っている間のカメラ

        internal sealed class CamPlan
        {
            public Vector3 Side;        // カメラを置く向き（ボスと的を結ぶ線に直交）
            public float Dist;          // 焦点からの距離
            public float Up;            // 見る点からの高さ
            public float LookUp;        // 焦点（ボスと的の真ん中）から見る点を上げる量（大きいボスの頭が切れないように）
            public Vector3 Focus;       // なめらかにした焦点
            public bool HasFocus;
            public Character A, B;
            public Character HeadOf;    // 入っていれば一人称: この体の頭の位置に、体の向きで置く（DaD の一人称の映像と比べる用）
            public float Fov = 50f;     // 縦の画角（度）
        }

        public static void OnSceneUpdate()
        {
            if (_hostGo != null) return;
            if (SkillRecorderConfig.Enabled == null || !SkillRecorderConfig.Enabled.Value) return;
            if (ZNet.instance == null || ZNet.instance.IsDedicated()) return;
            _hostGo = new GameObject("EverheimSkillRecorder");
            UnityEngine.Object.DontDestroyOnLoad(_hostGo);
            _hostGo.AddComponent<SkillRecorderHost>();
            Plugin.Log.LogInfo(Tag + "有効。依頼ファイルを待つ: " + RequestPath);
        }

        /// <summary>`MonsterAI.SelectBestAttack` の後（連携の差し替えより後）に呼ぶ。</summary>
        public static ItemDrop.ItemData Pick(Humanoid hum, ItemDrop.ItemData chosen)
        {
            if (Boss == null || hum != Boss) return chosen;
            PickCalls++;
            switch (BossMode)
            {
                case Mode.Block: return null;
                case Mode.Force:
                    if (string.IsNullOrEmpty(ForcedItem)) return null;
                    ItemDrop.ItemData d = Combo.Equip(hum, ForcedItem);
                    return d;
                default: return chosen;
            }
        }

        private static readonly AccessTools.FieldRef<GameCamera, Camera> _gcCam =
            AccessTools.FieldRefAccess<GameCamera, Camera>("m_camera");

        /// <summary>`GameCamera.LateUpdate` の後に呼ぶ。録っている間だけ、カメラを横からの絵に置き直して描き先を替える。</summary>
        public static void ApplyCamera(GameCamera gc)
        {
            Rec r = Current;
            CamPlan p = Cam;
            if (r == null || p == null || gc == null) return;
            Camera cam = _gcCam(gc);
            if (cam == null) return;
            if (p.HeadOf != null)
            {
                Animator an = p.HeadOf.GetComponentInChildren<Animator>();
                Transform hd = an != null && an.isHuman ? an.GetBoneTransform(HumanBodyBones.Head) : null;
                Vector3 fwd = p.HeadOf.transform.forward;
                Vector3 eye = hd != null ? hd.position + Vector3.up * 0.08f + fwd * 0.14f : p.HeadOf.GetHeadPoint();
                cam.transform.position = eye;
                cam.transform.rotation = Quaternion.LookRotation(fwd, Vector3.up);
                cam.fieldOfView = p.Fov;
                cam.nearClipPlane = 0.05f;
                if (cam.targetTexture != r.Rt) cam.targetTexture = r.Rt;
                r.Cam = cam;
                return;
            }
            Vector3 f = Vector3.zero; int n = 0;
            if (p.A != null) { f += p.A.GetCenterPoint(); n++; }
            if (p.B != null) { f += p.B.GetCenterPoint(); n++; }
            if (n > 0)
            {
                f /= n;
                p.Focus = p.HasFocus ? Vector3.Lerp(p.Focus, f, 0.12f) : f;
                p.HasFocus = true;
            }
            Vector3 look = p.Focus + Vector3.up * p.LookUp;
            cam.transform.position = look + p.Side * p.Dist + Vector3.up * p.Up;
            cam.transform.LookAt(look);
            cam.fieldOfView = 50f;
            if (cam.targetTexture != r.Rt) cam.targetTexture = r.Rt;
            r.Cam = cam;
        }

        internal static string N(float v) => v.ToString("0.00", CultureInfo.InvariantCulture);
    }

    /// <summary>1本の技の録画。ffmpeg の標準入力へ生のコマ（RGB24）を流す。</summary>
    internal sealed class Rec
    {
        public RenderTexture Rt;
        public Camera Cam;
        public Texture2D Tex;
        public Process Ff;
        public Stream In;
        public string OutPath;
        public bool Streaming;      // false の間はリングに貯めるだけ（技が始まる前）
        public byte[][] Ring;
        public int RingNext, RingCount;
        public byte[] Scratch;
        public int Written;
        public string Error;

        public Rec(int w, int h, int fps, int preFrames, string ffmpeg, int crf, string outPath)
        {
            OutPath = outPath;
            Rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            Rt.Create();
            Tex = new Texture2D(w, h, TextureFormat.RGB24, false);
            int size = w * h * 3;
            Scratch = new byte[size];
            Ring = new byte[Math.Max(1, preFrames)][];
            for (int i = 0; i < Ring.Length; i++) Ring[i] = new byte[size];
            var psi = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = $"-y -loglevel error -nostats -f rawvideo -pix_fmt rgb24 -s {w}x{h} -framerate {fps} -i - " +
                            $"-vf vflip -c:v libx264 -preset veryfast -crf {crf} -pix_fmt yuv420p -movflags +faststart \"{outPath}\"",
                UseShellExecute = false,
                RedirectStandardInput = true,
                CreateNoWindow = true,
            };
            Ff = Process.Start(psi);
            In = Ff.StandardInput.BaseStream;
        }

        /// <summary>WaitForEndOfFrame の後に呼ぶ。描き終わった RenderTexture を1コマ読む。</summary>
        public void Grab()
        {
            if (Error != null) return;
            try
            {
                RenderTexture prev = RenderTexture.active;
                RenderTexture.active = Rt;
                Tex.ReadPixels(new Rect(0, 0, Rt.width, Rt.height), 0, 0, false);
                RenderTexture.active = prev;
                var raw = Tex.GetRawTextureData<byte>();
                if (Streaming)
                {
                    raw.CopyTo(Scratch);
                    In.Write(Scratch, 0, Scratch.Length);
                    Written++;
                }
                else
                {
                    raw.CopyTo(Ring[RingNext]);
                    RingNext = (RingNext + 1) % Ring.Length;
                    if (RingCount < Ring.Length) RingCount++;
                }
            }
            catch (Exception e) { Error = e.GetType().Name + ": " + e.Message; }
        }

        /// <summary>技が始まった。貯めておいた直前のコマを書き出し、以後はそのまま流す。</summary>
        public void StartStreaming()
        {
            if (Streaming) return;
            Streaming = true;
            try
            {
                int start = (RingNext - RingCount + Ring.Length) % Ring.Length;
                for (int i = 0; i < RingCount; i++)
                {
                    In.Write(Ring[(start + i) % Ring.Length], 0, Scratch.Length);
                    Written++;
                }
            }
            catch (Exception e) { Error = e.GetType().Name + ": " + e.Message; }
        }

        /// <summary>閉じる。keep=false なら出力を消す（技が始まらなかったとき）。</summary>
        public void Close(bool keep)
        {
            try { In?.Flush(); In?.Close(); } catch (Exception) { }
            try
            {
                if (Ff != null && !Ff.WaitForExit(30000)) { Ff.Kill(); Error = Error ?? "ffmpeg が 30秒で終わらなかった"; }
                if (Ff != null && Ff.HasExited && Ff.ExitCode != 0 && keep) Error = Error ?? ("ffmpeg の終了コード " + Ff.ExitCode);
            }
            catch (Exception e) { Error = Error ?? e.Message; }
            if (Cam != null && Cam.targetTexture == Rt) Cam.targetTexture = null;
            if (Rt != null) { Rt.Release(); UnityEngine.Object.Destroy(Rt); }
            if (Tex != null) UnityEngine.Object.Destroy(Tex);
            if (!keep || Written == 0) { try { if (File.Exists(OutPath)) File.Delete(OutPath); } catch (Exception) { } }
        }
    }

    internal sealed partial class SkillRecorderHost : MonoBehaviour
    {
        private sealed class TakeSpec { public string Boss, Kind, Arg; }
        private sealed class Plan
        {
            public string Id = "", Out = "", Ffmpeg = "ffmpeg";
            public int Fps = 30, W = 960, H = 540, Crf = 23;
            public float Pre = 0.6f, Tail = 0.8f, ApproachCap = 15f, AttackCap = 25f, ComboCap = 70f;
            public readonly List<TakeSpec> Takes = new List<TakeSpec>();
            public readonly HashSet<string> Skip = new HashSet<string>();
            public readonly HashSet<string> High = new HashSet<string>();   // 的を高い台に乗せて撮る技（高所への回答など）
        }

        private const string T = SkillRecorder.Tag;
        private float _nextPoll;
        private bool _busy, _announced;
        private GameObject _floor, _floorVis, _dummyGo, _bossGo;
        private Character _dummy;
        private Vector3 _origin, _bossStart;
        private float _prevVolume = 1f;
        private bool _prevFog;
        private int _okCount, _failCount;

        private void Start() { StartCoroutine(CaptureLoop()); }

        private IEnumerator CaptureLoop()
        {
            var eof = new WaitForEndOfFrame();
            while (true)
            {
                yield return eof;
                Rec r = SkillRecorder.Current;
                if (r != null && r.Cam != null && r.Cam.targetTexture == r.Rt) r.Grab();
            }
        }

        private void Update()
        {
            E2EFps.Tick();   // 台本の間だけ fps を数える（時計を差し込まない・E2EFps.cs・2026-11-27）
            if (_busy || Time.realtimeSinceStartup < _nextPoll) return;
            _nextPoll = Time.realtimeSinceStartup + 1f;
            if (Player.m_localPlayer == null || ZNetScene.instance == null || ObjectDB.instance == null)
            {
                _announced = false;
                return;
            }
            if (!_announced)
            {
                _announced = true;
                Plugin.Log.LogInfo(T + "SKILLREC_READY 依頼を待っている（" + SkillRecorder.RequestPath + "）");
            }
            string uiReq = Path.Combine(SkillRecorder.Dir, "uishot.txt");
            if (File.Exists(uiReq))
            {
                string outDir;
                try { outDir = File.ReadAllText(uiReq, Encoding.UTF8).Trim(); File.Delete(uiReq); }
                catch (Exception e) { Plugin.Log.LogError(T + "SKILLREC_FAIL uishot の依頼が読めない: " + e.Message); return; }
                _busy = true;
                if (outDir.StartsWith("script|", StringComparison.Ordinal))   // 台本で撮る（SkillRecorderUiScript.cs・tools/ui_shot.py --scene）
                {
                    string[] all = outDir.Replace("\r", "").Split('\n');
                    var rest = new string[all.Length - 1];
                    Array.Copy(all, 1, rest, 0, rest.Length);
                    StartCoroutine(UiScript(all[0].Substring("script|".Length).Trim(), rest));
                    return;
                }
                if (outDir.StartsWith("pickupfeed|", StringComparison.Ordinal)) { StartCoroutine(PickupFeedShot(outDir.Substring("pickupfeed|".Length))); return; }   // 296_PickupFeed の PoC（tools/pickup_feed_shot.py）
                StartCoroutine(UiShot(outDir));
                return;
            }
            if (!File.Exists(SkillRecorder.RequestPath)) return;
            Plan plan;
            string running = SkillRecorder.RequestPath + ".running";
            try
            {
                plan = Parse(File.ReadAllLines(SkillRecorder.RequestPath, Encoding.UTF8));
                if (File.Exists(running)) File.Delete(running);
                File.Move(SkillRecorder.RequestPath, running);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError(T + "SKILLREC_FAIL 依頼が読めない: " + e.Message);
                try { File.Delete(SkillRecorder.RequestPath); } catch (Exception) { }
                return;
            }
            _busy = true;
            StartCoroutine(Drive(Run(plan), "依頼 " + plan.Id, () => Finish(plan, running)));
        }

        /// <summary>
        /// 願望の画面を出し、何も選んでいない状態と、3つのボタンを1つずつ選んだ状態を画面ごと撮る（`tools/ui_shot.py`・2026-11-10 作者「UIの画像もらっていい？」）。
        /// 技の録画はカメラの描き先しか読まないので、上に重なる UI は写らない。ここは描き終わった画面（バックバッファ）を ReadPixels で読む。
        /// 生の RGB を書き、png への変換は ui_shot.py が ffmpeg でやる（ScreenCapture・ImageConversion は参照に無い）。
        /// </summary>
        private IEnumerator UiShot(string outDir)
        {
            Directory.CreateDirectory(outDir);
            Plugin.Log.LogInfo(T + "SKILLREC_UISHOT_BEGIN " + outDir);
            MeadowsWish.ShowChoice(1);
            yield return new WaitForSecondsRealtime(2f);
            yield return GrabScreen(Path.Combine(outDir, "wish_0.rgb"));
            for (int i = 0; i < 3; i++)
            {
                GameObject b = MeadowsWish.ShotButton(i);
                if (b != null && UnityEngine.EventSystems.EventSystem.current != null)
                    UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(b);   // パッドで選んだのと同じ道（Select の EventTrigger）
                else
                    MeadowsWish.OnHover(i);
                yield return new WaitForSecondsRealtime(1f);
                yield return GrabScreen(Path.Combine(outDir, "wish_" + (i + 1) + ".rgb"));
            }
            try { UnifiedPopup.Pop(); } catch (Exception) { }
            Plugin.Log.LogInfo(T + "SKILLREC_UISHOT_DONE w=" + Screen.width + " h=" + Screen.height);
            _busy = false;
        }

        private static IEnumerator GrabScreen(string path)
        {
            yield return new WaitForEndOfFrame();
            try
            {
                RenderTexture prev = RenderTexture.active;
                RenderTexture.active = null;
                var tex = new Texture2D(Screen.width, Screen.height, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, Screen.width, Screen.height), 0, 0, false);
                tex.Apply(false);
                File.WriteAllBytes(path, tex.GetRawTextureData());
                UnityEngine.Object.Destroy(tex);
                RenderTexture.active = prev;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError(T + "SKILLREC_FAIL 画面を読めなかった: " + e.Message);
            }
        }

        private static Plan Parse(string[] lines)
        {
            var p = new Plan();
            foreach (string raw in lines)
            {
                string ln = raw.Trim();
                if (ln.Length == 0 || ln.StartsWith("#")) continue;
                int eq = ln.IndexOf('=');
                if (eq <= 0) continue;
                string k = ln.Substring(0, eq).Trim(), v = ln.Substring(eq + 1).Trim();
                switch (k)
                {
                    case "id": p.Id = v; break;
                    case "out": p.Out = v; break;
                    case "ffmpeg": p.Ffmpeg = v; break;
                    case "fps": p.Fps = int.Parse(v, CultureInfo.InvariantCulture); break;
                    case "crf": p.Crf = int.Parse(v, CultureInfo.InvariantCulture); break;
                    case "size":
                        string[] wh = v.Split('x');
                        p.W = int.Parse(wh[0], CultureInfo.InvariantCulture);
                        p.H = int.Parse(wh[1], CultureInfo.InvariantCulture);
                        break;
                    case "pre": p.Pre = float.Parse(v, CultureInfo.InvariantCulture); break;
                    case "tail": p.Tail = float.Parse(v, CultureInfo.InvariantCulture); break;
                    case "approach_cap": p.ApproachCap = float.Parse(v, CultureInfo.InvariantCulture); break;
                    case "attack_cap": p.AttackCap = float.Parse(v, CultureInfo.InvariantCulture); break;
                    case "combo_cap": p.ComboCap = float.Parse(v, CultureInfo.InvariantCulture); break;
                    case "high":
                        foreach (string x in v.Split(',')) if (x.Trim().Length > 0) p.High.Add(x.Trim());
                        break;
                    case "skip":
                        foreach (string x in v.Split(',')) if (x.Trim().Length > 0) p.Skip.Add(x.Trim());
                        break;
                    case "take":
                        string[] a = v.Split('|');
                        if (a.Length >= 3) p.Takes.Add(new TakeSpec { Boss = a[0].Trim(), Kind = a[1].Trim(), Arg = a[2].Trim() });
                        break;
                }
            }
            if (p.Out.Length == 0) throw new InvalidOperationException("out が無い");
            return p;
        }

        /// <summary>入れ子のコルーチンの例外を拾う（Unity は入れ子の例外を親へ伝えない）。</summary>
        private IEnumerator Drive(IEnumerator inner, string what, Action after)
        {
            while (true)
            {
                object cur;
                try
                {
                    if (!inner.MoveNext()) break;
                    cur = inner.Current;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError(T + "SKILLREC_FAIL " + what + " で例外: " + e);
                    break;
                }
                yield return cur;
            }
            after?.Invoke();
        }

        private void Finish(Plan plan, string running)
        {
            try { SkillRecorder.Current?.Close(false); } catch (Exception) { }
            SkillRecorder.Current = null;
            SkillRecorder.Cam = null;
            SkillRecorder.Boss = null;
            Teardown();
            Time.captureFramerate = 0;
            try { File.WriteAllText(Path.Combine(SkillRecorder.Dir, "done.txt"), plan.Id + "\n", Encoding.UTF8); } catch (Exception) { }
            try { if (File.Exists(running)) File.Delete(running); } catch (Exception) { }
            Plugin.Log.LogInfo(T + $"SKILLREC_DONE id={plan.Id} ok={_okCount} fail={_failCount}");
            _busy = false;
            _announced = false;
        }

        // ------------------------------------------------------------------ 本体

        private IEnumerator Run(Plan plan)
        {
            _okCount = 0; _failCount = 0;
            Directory.CreateDirectory(plan.Out);
            Plugin.Log.LogInfo(T + $"SKILLREC_BEGIN id={plan.Id} takes={plan.Takes.Count} size={plan.W}x{plan.H} fps={plan.Fps}");
            Time.captureFramerate = plan.Fps;
            SetupStage();
            // 床の上に落ち着くまで（ゲームの時刻で）
            yield return new WaitForSeconds(1f);

            int idx = 0;
            int i = 0;
            while (i < plan.Takes.Count)
            {
                string boss = plan.Takes[i].Boss;
                var group = new List<TakeSpec>();
                while (i < plan.Takes.Count && plan.Takes[i].Boss == boss) group.Add(plan.Takes[i++]);

                // プレイヤーの技（兜割・シールドバッシュ・受け）は、ボスを出さずに手元のプレイヤーに出させる（SkillRecorderPlayer.cs）
                if (boss == PlayerBoss)
                {
                    yield return Drive(PlayerGroup(plan, group, idx), "プレイヤーの技", null);
                    idx += group.Count;
                    continue;
                }

                if (!SpawnBoss(boss)) { _failCount += group.Count; continue; }
                // 起き上がり（大骨は眠った姿勢で始まる）を済ませる
                float t0 = Time.time;
                MonsterAI ai = _bossGo.GetComponent<MonsterAI>();
                while (ai != null && ai.IsSleeping() && Time.time - t0 < 15f) { WakeAndAim(); yield return null; }
                yield return new WaitForSeconds(3f);

                foreach (var take in Expand(group))
                {
                    if (take.Kind == "attack" && plan.Skip.Contains(take.Arg)) { Plugin.Log.LogInfo(T + "外す（依頼の skip）: " + take.Arg); continue; }
                    idx++;
                    yield return Drive(Take(plan, take, idx), "技 " + take.Arg, null);
                    if (SkillRecorder.Current != null)
                    {
                        // 例外で抜けた: 出力を閉じて次へ
                        SkillRecorder.Current.Close(false);
                        SkillRecorder.Current = null;
                        _failCount++;
                        Plugin.Log.LogInfo(T + $"SKILLREC_TAKE_END idx={idx} status=error name={take.Arg}");
                    }
                    SkillRecorder.Cam = null;
                }
                DespawnBoss();
                yield return new WaitForSeconds(0.5f);
            }
        }

        private IEnumerable<TakeSpec> Expand(List<TakeSpec> group)
        {
            Humanoid h = SkillRecorder.Boss;
            foreach (TakeSpec s in group)
            {
                if (s.Kind == "attack" && s.Arg == "*")
                {
                    var seen = new HashSet<string>();
                    foreach (GameObject item in EachItem(h))
                    {
                        if (!item.name.StartsWith("Everheim_", StringComparison.Ordinal)) continue;
                        if (BossFights.AttackOf(item) == null || !seen.Add(item.name)) continue;
                        yield return new TakeSpec { Boss = s.Boss, Kind = "attack", Arg = item.name };
                    }
                }
                else if (s.Kind == "combo" && s.Arg == "*")
                {
                    ComboProfile prof = Combo.ProfileFor(h);
                    if (prof == null || prof.Sets == null) continue;
                    for (int k = 0; k < prof.Sets.Length; k++)
                    {
                        string steps = prof.Sets[k]();
                        if (!string.IsNullOrWhiteSpace(steps))
                            yield return new TakeSpec { Boss = s.Boss, Kind = "combo", Arg = (k + 1).ToString(CultureInfo.InvariantCulture) };
                    }
                }
                else yield return s;
            }
        }

        /// <summary>飛べるボス（モデル）を飛ばせて、飛んでいる状態になるまで待つ（最長 6 秒）。</summary>
        private IEnumerator TakeOffFirst(Humanoid boss)
        {
            if (boss == null || boss.IsFlying()) yield break;
            boss.TakeOff();
            float t0 = Time.time;
            while (Time.time - t0 < 6f && boss != null && !boss.IsFlying()) yield return null;
            yield return new WaitForSeconds(1.5f);   // 飛び立ちの動きが終わって高さが付くまで
            Plugin.Log.LogInfo(T + $"飛ばせた: 飛んでいる={(boss != null && boss.IsFlying() ? 1 : 0)}・{SkillRecorder.N(Time.time - t0)} 秒");
        }

        private IEnumerator Take(Plan plan, TakeSpec s, int idx)
        {
            Humanoid boss = SkillRecorder.Boss;
            bool frenzy = s.Kind == "frenzy";   // 全ボス共通の連携（Frenzy.cs）を本物の間合いのまま撮る
            bool combo = s.Kind == "combo" || frenzy;
            string label = frenzy ? "連携（咆哮→技" + FrenzyConfig.N() + "回）" : combo ? "連携_第" + s.Arg + "セット" : LabelOf(boss, s.Arg);
            string safe = (frenzy ? "frenzy" + s.Arg : combo ? "combo" + s.Arg : s.Arg).Replace('|', '_');
            string file = Path.Combine(plan.Out, $"{idx:00}_{s.Boss}_{safe}.mp4");

            // ---- 位置を戻す ----
            SkillRecorder.BossMode = SkillRecorder.Mode.Block;
            ResetActors(combo);
            GameObject pillar = null;
            if (!combo && plan.High.Contains(s.Arg) && _dummy != null)
            {
                // 的を高さ 6m の台に乗せる（長老の「追い上げの根」は相手が自分より上にいるときだけ出る・HighGround.cs）
                pillar = GameObject.CreatePrimitive(PrimitiveType.Cube);
                pillar.name = "EverheimSkillRecPillar";
                int layer = LayerMask.NameToLayer("static_solid");
                if (layer >= 0) pillar.layer = layer;
                pillar.transform.position = _origin + Vector3.up * 3f;
                pillar.transform.localScale = new Vector3(3f, 6f, 3f);
                if (_floorVis != null) pillar.GetComponent<Renderer>().sharedMaterial = _floorVis.GetComponent<Renderer>().sharedMaterial;
                PutAt(_dummy, _origin + Vector3.up * 6.1f);
            }
            yield return new WaitForSeconds(0.8f);
            WakeAndAim();

            SkillRecorder.Cam = MakeCam(boss);
            var rec = new Rec(plan.W, plan.H, plan.Fps, Mathf.Max(1, Mathf.RoundToInt(plan.Pre * plan.Fps)), plan.Ffmpeg, plan.Crf, file);
            SkillRecorder.Current = rec;
            Plugin.Log.LogInfo(T + $"SKILLREC_TAKE_BEGIN idx={idx} boss={s.Boss} kind={s.Kind} name={s.Arg} label={label}");

            string status;
            float startT = Time.time, attackAt = -1f, endAt = -1f;
            string extra = "";
            if (!combo)
            {
                ItemDrop.ItemData.SharedData wantSh = BossFights.SharedOf(BossFights.FindItem(boss, s.Arg));
                // 空中だけの技（モデルの散弾・氷の雨・急降下）は、先に飛ばせてから撃たせる（地上では本体が選ばない技）
                if (wantSh != null && wantSh.m_aiWhenFlying && !wantSh.m_aiWhenWalking)
                    yield return TakeOffFirst(boss);
                SkillRecorder.ForcedItem = s.Arg;
                SkillRecorder.BossMode = SkillRecorder.Mode.Force;
                // ① 始まるまで（寄って撃つ）。上限を過ぎたら「始まらなかった」で次へ
                float nextDiag = startT + 1f;
                string want = wantSh != null ? wantSh.m_name : "";
                while (Time.time - startT < plan.ApproachCap)
                {
                    WakeAndAim();
                    ItemDrop.ItemData w = boss != null ? boss.GetCurrentWeapon() : null;
                    if (Time.time >= nextDiag && boss != null)
                    {
                        nextDiag = Time.time + 3f;
                        Plugin.Log.LogInfo(T + "寄りの様子 " + Diag(boss) + $" 持っている={(w != null && w.m_dropPrefab != null ? w.m_dropPrefab.name : (w != null ? w.m_shared.m_name : "なし"))}");
                    }
                    // 🔴 ボスの持ち物の ItemData は m_dropPrefab が空（2026-11-10 実測）。技の札（m_shared.m_name）で照らす
                    if (boss != null && boss.InAttack() && w != null && w.m_shared != null && w.m_shared.m_name == want)
                    { attackAt = Time.time; break; }
                    yield return null;
                }
                SkillRecorder.BossMode = SkillRecorder.Mode.Block;
                if (attackAt < 0f) status = "nostart";
                else
                {
                    rec.StartStreaming();
                    // ② 終わるまで（攻撃中でない状態が 0.5 秒続いたら）
                    float quiet = -1f;
                    status = "timeout";
                    while (Time.time - attackAt < plan.AttackCap)
                    {
                        if (boss == null || boss.IsDead()) { status = "bossgone"; break; }
                        if (boss.InAttack()) quiet = -1f;
                        else if (quiet < 0f) quiet = Time.time;
                        else if (Time.time - quiet >= 0.5f) { status = "ok"; break; }
                        yield return null;
                    }
                    endAt = Time.time;
                    yield return new WaitForSeconds(plan.Tail);
                }
            }
            else if (frenzy)
            {
                // 🔴 全ボス共通の連携は、本体の Combo に任せる（技の選び方・間0・後隙が見たいもの）。録画は技選びに手を出さない（Pass）
                if (s.Arg == "air") yield return TakeOffFirst(boss);   // 空中の連携（モデル）
                SkillRecorder.BossMode = SkillRecorder.Mode.Pass;
                string why = Combo.ForceStart(boss, 0);
                extra = " frenzy=" + (why ?? "").Replace(' ', '_');
                rec.StartStreaming();
                attackAt = Time.time;
                status = "ok";
                float quiet = -1f;
                float nextFd = attackAt + 3f;
                while (Time.time - attackAt < plan.ComboCap)
                {
                    WakeAndAim();
                    if (boss == null || boss.IsDead()) break;
                    if (Time.time >= nextFd)
                    {
                        nextFd = Time.time + 3f;
                        ComboState cs = Combo.StateOf(boss);
                        Animator ban = boss.GetComponentInChildren<Animator>();
                        ItemDrop.ItemData cw = boss.GetCurrentWeapon();
                        Plugin.Log.LogInfo(T + "連携の様子 " + Diag(boss) +
                            $" 手={(cs != null && cs.Steps != null ? cs.Index + "/" + cs.Steps.Length : "-")} 振った={(cs != null && cs.Swung ? 1 : 0)} 後隙の手={(cs != null ? cs.RecoverStep : -9)}" +
                            $" 速さ={(ban != null ? SkillRecorder.N(ban.speed) : "-")} 持っている={(cw != null ? cw.m_shared.m_name : "なし")}");
                    }
                    if (Combo.IsRunning(boss) || boss.InAttack()) quiet = -1f;
                    else if (quiet < 0f) quiet = Time.time;
                    else if (Time.time - quiet >= 0.5f) break;
                    yield return null;
                }
                if (Time.time - attackAt >= plan.ComboCap) status = "timeout";
                SkillRecorder.BossMode = SkillRecorder.Mode.Block;
                endAt = Time.time;
                yield return new WaitForSeconds(plan.Tail);
            }
            else
            {
                // 🔴 連携は、セットの手を録画の側で1つずつ順に出させる。
                //    本体の連携（Combo.ForceStart）に任せると、この舞台では「3s で技に入らなかったので飛ばす」が続いて手がほとんど出ず、
                //    上限の 70 秒まで終わらない回もあった（2026-11-10）。見た目を確かめる目的なので、手の並びを確実に出す方を取る。
                //    手と手の間合い（当たったら次へ進む等）は本物の連携と違う。
                int set = int.Parse(s.Arg, CultureInfo.InvariantCulture);
                ComboProfile prof = Combo.ProfileFor(boss);
                string raw = prof != null && prof.Sets != null && set >= 1 && set <= prof.Sets.Length ? prof.Sets[set - 1]() : "";
                var steps = new List<string>();
                foreach (string x in (raw ?? "").Split(',')) if (x.Trim().Length > 0) steps.Add(x.Trim());
                extra = " steps=" + string.Join(">", steps.ToArray());
                rec.StartStreaming();
                attackAt = Time.time;
                status = "ok";
                var done = new List<string>();
                foreach (string step in steps)
                {
                    if (Time.time - attackAt >= plan.ComboCap) { status = "timeout"; break; }
                    ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(BossFights.FindItem(boss, step));
                    string stepName = sh != null ? sh.m_name : "";
                    SkillRecorder.ForcedItem = step;
                    SkillRecorder.BossMode = SkillRecorder.Mode.Force;
                    float t1 = Time.time;
                    bool started = false;
                    while (Time.time - t1 < 8f)
                    {
                        WakeAndAim();
                        if (boss == null || boss.IsDead()) break;
                        ItemDrop.ItemData w = boss.GetCurrentWeapon();
                        if (boss.InAttack() && w != null && w.m_shared != null && w.m_shared.m_name == stepName) { started = true; break; }
                        yield return null;
                    }
                    SkillRecorder.BossMode = SkillRecorder.Mode.Block;
                    if (!started) { done.Add(step + "(出ず)"); continue; }
                    float quiet = -1f;
                    while (Time.time - t1 < 30f)
                    {
                        if (boss == null || boss.IsDead()) break;
                        if (boss.InAttack()) quiet = -1f;
                        else if (quiet < 0f) quiet = Time.time;
                        else if (Time.time - quiet >= 0.2f) break;
                        yield return null;
                    }
                    done.Add(step);
                }
                extra += " done=" + string.Join(">", done.ToArray());
                SkillRecorder.BossMode = SkillRecorder.Mode.Block;
                endAt = Time.time;
                yield return new WaitForSeconds(plan.Tail);
            }

            if (pillar != null) UnityEngine.Object.Destroy(pillar);
            bool keep = attackAt >= 0f;
            SkillRecorder.Current = null;
            rec.Close(keep);
            bool fileOk = keep && rec.Error == null && File.Exists(file) && new FileInfo(file).Length > 0;
            if (status == "ok" && !fileOk) status = "encodefail";
            if (status == "ok" || status == "timeout") _okCount++; else _failCount++;
            float len = attackAt >= 0f ? (endAt - attackAt) : 0f;
            Plugin.Log.LogInfo(T + $"SKILLREC_TAKE_END idx={idx} status={status} name={s.Arg} frames={rec.Written} " +
                               $"approach={SkillRecorder.N(attackAt >= 0f ? attackAt - startT : Time.time - startT)} attack={SkillRecorder.N(len)} " +
                               $"file={(fileOk ? file : "-")}{(rec.Error != null ? " error=" + rec.Error.Replace(' ', '_') : "")}{extra} label={label}");
        }

        // ------------------------------------------------------------------ 舞台

        private void SetupStage()
        {
            Player p = Player.m_localPlayer;
            _origin = p.transform.position + Vector3.up * 200f;
            _origin.y = Mathf.Min(_origin.y, 2500f);   // 3000 を超えると屋内扱い（94_CombatProbe の注記）

            _floor = new GameObject("EverheimSkillRecFloor");
            int layer = LayerMask.NameToLayer("static_solid");
            if (layer >= 0) _floor.layer = layer;
            _floor.transform.position = _origin + new Vector3(0f, -0.5f, 0f);
            _floor.AddComponent<BoxCollider>().size = new Vector3(160f, 1f, 160f);

            _floorVis = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _floorVis.name = "EverheimSkillRecFloorVis";
            UnityEngine.Object.Destroy(_floorVis.GetComponent<Collider>());
            _floorVis.transform.position = _origin + new Vector3(0f, -0.5f, 0f);
            _floorVis.transform.localScale = new Vector3(160f, 1f, 160f);
            Material m = FloorMaterial();
            if (m != null) _floorVis.GetComponent<Renderer>().material = m;

            if (EnvMan.instance != null)
            {
                EnvMan.instance.m_debugTimeOfDay = true;
                EnvMan.instance.m_debugTime = 0.30f;   // 0.45（昼）は雪で白飛びした（2026-11-15 作者「試験場の明るさ落とさない?」）
                EnvMan.instance.SetForceEnvironment("Clear");
            }
            _prevVolume = AudioListener.volume;
            AudioListener.volume = 0f;
            _prevFog = RenderSettings.fog;
            RenderSettings.fog = false;   // 上空はもやで白く飛んだ（2026-11-10 の1回目）

            p.SetGodMode(true);
            p.SetGhostMode(true);
            // カメラの後ろ（画面の外）に置く。カメラは +z 側から -z を向いて撮る
            PutAt(p, _origin + new Vector3(4f, 0.2f, 60f));

            GameObject tp = ZNetScene.instance.GetPrefab("Skeleton");
            if (tp == null) throw new InvalidOperationException("的（Skeleton）が無い");
            _dummyGo = UnityEngine.Object.Instantiate(tp, _origin + Vector3.up * 0.1f, Quaternion.identity);
            _dummy = _dummyGo.GetComponent<Character>();
            _dummy.SetTamed(true);
            _dummy.SetMaxHealth(100000f);
            _dummy.SetHealth(100000f);
            BaseAI dai = _dummyGo.GetComponent<BaseAI>();
            if (dai != null) dai.enabled = false;
            Rigidbody tb = _dummyGo.GetComponent<Rigidbody>();
            Rigidbody pb = ZNetScene.instance.GetPrefab("Player")?.GetComponent<Rigidbody>();
            if (tb != null && pb != null) { tb.mass = pb.mass; tb.drag = pb.drag; }
            CombatProbe.Target = _dummy;   // 大骨の咆哮などが「的」として数える（Bonemass.cs）
            Plugin.Log.LogInfo(T + $"舞台を作った 位置=({SkillRecorder.N(_origin.x)},{SkillRecorder.N(_origin.y)},{SkillRecorder.N(_origin.z)}) 床の見た目={(m != null ? m.name : "既定")}");
        }

        private static Material FloorMaterial()
        {
            // 🔴 石の床の prefab の最初の MeshRenderer は雪の上掛け（snow_flat）で、画面が白く飛んだ（2026-11-10）。
            //    雪でない材質を選ぶ
            foreach (string n in new[] { "stone_floor_2x2", "stone_floor", "wood_floor", "wood_floor_1x1" })
            {
                GameObject pf = ZNetScene.instance.GetPrefab(n);
                if (pf == null) continue;
                foreach (MeshRenderer mr in pf.GetComponentsInChildren<MeshRenderer>(true))
                {
                    Material sm = mr.sharedMaterial;
                    if (sm == null || sm.name.IndexOf("snow", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    var m = new Material(sm);
                    m.mainTextureScale = new Vector2(40f, 40f);
                    // 昼の光で石が白く飛ぶので暗くする（色の欄がある材質だけ）
                    if (m.HasProperty("_Color")) m.SetColor("_Color", new Color(0.22f, 0.21f, 0.20f));
                    // 建材のシェーダーは山などで自動で雪を乗せ、録画が白く飛んだ（2026-11-15 作者「試験場の明るさ落とさない?」）
                    if (m.HasProperty("_AddSnow")) m.SetFloat("_AddSnow", 0f);
                    if (m.HasProperty("_AddRain")) m.SetFloat("_AddRain", 0f);
                    return m;
                }
            }
            return null;
        }

        private void Teardown()
        {
            DespawnBoss();
            if (_dummyGo != null) DestroyNet(_dummyGo);
            _dummyGo = null; _dummy = null;
            if (CombatProbe.Target != null && CombatProbe.Target.gameObject == null) CombatProbe.Target = null;
            CombatProbe.Target = null;
            if (_floor != null) UnityEngine.Object.Destroy(_floor);
            if (_floorVis != null) UnityEngine.Object.Destroy(_floorVis);
            if (EnvMan.instance != null)
            {
                EnvMan.instance.m_debugTimeOfDay = false;
                EnvMan.instance.SetForceEnvironment("");
            }
            AudioListener.volume = _prevVolume;
            RenderSettings.fog = _prevFog;
        }

        private bool SpawnBoss(string prefab)
        {
            GameObject pf = ZNetScene.instance.GetPrefab(prefab);
            if (pf == null) { Plugin.Log.LogError(T + "SKILLREC_FAIL ボスが無い: " + prefab); return false; }
            _bossStart = _origin + new Vector3(-10f, 0.1f, 0f);
            _bossGo = UnityEngine.Object.Instantiate(pf, _bossStart, Quaternion.LookRotation(_origin - _bossStart));
            SkillRecorder.Boss = _bossGo.GetComponent<Humanoid>();
            if (SkillRecorder.Boss == null) { Plugin.Log.LogError(T + "SKILLREC_FAIL ボスに Humanoid が無い: " + prefab); DespawnBoss(); return false; }
            SkillRecorder.BossMode = SkillRecorder.Mode.Block;
            Plugin.Log.LogInfo(T + $"ボスを出した {prefab} 高さ={SkillRecorder.N(SkillRecorder.Boss.GetHeight())}");
            return true;
        }

        private void DespawnBoss()
        {
            if (_bossGo != null) DestroyNet(_bossGo);
            _bossGo = null;
            SkillRecorder.Boss = null;
            SkillRecorder.BossMode = SkillRecorder.Mode.Pass;
        }

        private static void DestroyNet(GameObject go)
        {
            ZNetView nv = go.GetComponent<ZNetView>();
            if (nv != null && nv.IsValid() && ZNetScene.instance != null) { nv.ClaimOwnership(); ZNetScene.instance.Destroy(go); }
            else UnityEngine.Object.Destroy(go);
        }

        private void ResetActors(bool combo)
        {
            // 前の技が残した手下・根などを片づける（ボス・的・プレイヤー以外の生き物）
            int cleared = 0;
            foreach (Character c in new List<Character>(Character.GetAllCharacters()))
            {
                if (c == null || c == SkillRecorder.Boss || c == _dummy || c is Player) continue;
                if (Vector3.Distance(c.transform.position, _origin) > 120f) continue;
                DestroyNet(c.gameObject);
                cleared++;
            }
            if (cleared > 0) Plugin.Log.LogInfo(T + $"前の技の残りを片づけた {cleared} 体");
            Humanoid b = SkillRecorder.Boss;
            if (b != null)
            {
                PutAt(b, _bossStart);
                b.transform.rotation = Quaternion.LookRotation(_origin - _bossStart);
                // 🔴 単発も体力 25% で撮る。満タンだと体力の条件つきの技（長老の怒り・高い根・叩き潰し）が出ず、
                //    大骨の第2段階の技（吐き・咆哮）は持ち物に入らなかった（2026-11-10）
                float want = b.GetMaxHealth() * 0.25f;
                b.SetHealth(want);
                // 大骨の「段階の合図（咆哮）」が連携の前に割り込まないよう、吐いた印を立てておく（咆哮は単独の技として撮る）
                ComboProfile prof = Combo.ProfileFor(b);
                ZNetView nv = b.GetComponent<ZNetView>();
                if (prof != null && !string.IsNullOrEmpty(prof.OpenedZdo) && nv != null && nv.IsValid())
                    nv.GetZDO().Set(prof.OpenedZdo, true);
            }
            if (_dummy != null)
            {
                PutAt(_dummy, _origin + Vector3.up * 0.1f);
                _dummy.SetHealth(_dummy.GetMaxHealth());
            }
        }

        private static void PutAt(Character c, Vector3 pos)
        {
            c.transform.position = pos;
            Rigidbody rb = c.GetComponent<Rigidbody>();
            if (rb != null) { rb.position = pos; rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero; }
        }

        private static readonly System.Reflection.MethodInfo _setTarget = AccessTools.Method(typeof(MonsterAI), "SetTarget", new[] { typeof(Character) });
        private static readonly System.Reflection.MethodInfo _setAlerted = AccessTools.Method(typeof(BaseAI), "SetAlerted", new[] { typeof(bool) });
        private static readonly System.Reflection.MethodInfo _wakeup = AccessTools.Method(typeof(MonsterAI), "Wakeup");

        private void WakeAndAim()
        {
            if (_bossGo == null || _dummy == null) return;
            MonsterAI ai = _bossGo.GetComponent<MonsterAI>();
            if (ai == null) return;
            if (ai.IsSleeping() && _wakeup != null) _wakeup.Invoke(ai, null);
            _setAlerted?.Invoke(ai, new object[] { true });
            _setTarget?.Invoke(ai, new object[] { _dummy });
            if (_dummy != null && _dummy.GetHealth() < _dummy.GetMaxHealth()) _dummy.SetHealth(_dummy.GetMaxHealth());
        }

        private SkillRecorder.CamPlan MakeCam(Humanoid boss)
        {
            float h = boss != null ? Mathf.Max(2f, boss.GetHeight()) : 4f;
            return new SkillRecorder.CamPlan
            {
                Side = Vector3.forward,
                Dist = 6f + h * 1.4f,
                Up = 0.5f + h * 0.1f,
                LookUp = h * 0.15f,
                A = boss,
                B = _dummy,
            };
        }

        private static readonly AccessTools.FieldRef<MonsterAI, Character> _aiTarget = AccessTools.FieldRefAccess<MonsterAI, Character>("m_targetCreature");

        private string Diag(Humanoid boss)
        {
            MonsterAI ai = boss.GetComponent<MonsterAI>();
            ZNetView nv = boss.GetComponent<ZNetView>();
            Character tg = ai != null ? _aiTarget(ai) : null;
            float d = _dummy != null ? Vector3.Distance(boss.transform.position, _dummy.transform.position) : -1f;
            return $"AI={(ai != null ? (ai.enabled ? "有効" : "無効") : "無し")} 眠り={(ai != null && ai.IsSleeping() ? 1 : 0)} 警戒={(ai != null && ai.IsAlerted() ? 1 : 0)} " +
                   $"狙い={(tg != null ? tg.name : "なし")} 距離={SkillRecorder.N(d)} 攻撃中={(boss.InAttack() ? 1 : 0)} 持ち主={(nv != null && nv.IsOwner() ? 1 : 0)} " +
                   $"差し替え={SkillRecorder.BossMode}/{SkillRecorder.ForcedItem} 選ばれた回数={SkillRecorder.PickCalls} 的の高さ={SkillRecorder.N(_dummy != null ? _dummy.transform.position.y - _origin.y : 0f)} ボスの高さ={SkillRecorder.N(boss.transform.position.y - _origin.y)}";
        }

        private static string LabelOf(Humanoid h, string item)
        {
            GameObject go = BossFights.FindItem(h, item);
            ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
            string token = d != null && d.m_itemData != null ? d.m_itemData.m_shared.m_name : "";
            string loc = (!string.IsNullOrEmpty(token) && Localization.instance != null) ? Localization.instance.Localize(token) : "";
            if (string.IsNullOrEmpty(loc) || loc.StartsWith("[") || loc.StartsWith("$")) loc = item;
            Attack a = BossFights.AttackOf(go);
            return (loc + (a != null ? "(" + a.m_attackAnimation + ")" : "")).Replace(' ', '_');
        }

        private static IEnumerable<GameObject> EachItem(Humanoid h)
        {
            if (h == null) yield break;
            if (h.m_defaultItems != null)
                foreach (GameObject g in h.m_defaultItems) if (g != null) yield return g;
            if (h.m_randomWeapon != null)
                foreach (GameObject g in h.m_randomWeapon) if (g != null) yield return g;
            if (h.m_randomSets != null)
                foreach (Humanoid.ItemSet s in h.m_randomSets)
                    if (s != null && s.m_items != null)
                        foreach (GameObject g in s.m_items) if (g != null) yield return g;
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_SkillRecorder
    {
        private static void Postfix() => SkillRecorder.OnSceneUpdate();
    }

    [HarmonyPatch(typeof(MonsterAI), "SelectBestAttack")]
    public static class MonsterAI_SelectBestAttack_SkillRecorder
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Humanoid humanoid, ref ItemDrop.ItemData __result)
        {
            if (SkillRecorder.Boss == null) return;
            __result = SkillRecorder.Pick(humanoid, __result);
        }
    }

    [HarmonyPatch(typeof(GameCamera), "LateUpdate")]
    public static class GameCamera_LateUpdate_SkillRecorder
    {
        private static void Postfix(GameCamera __instance)
        {
            if (SkillRecorder.Current == null) return;
            try { SkillRecorder.ApplyCamera(__instance); }
            catch (Exception e) { Plugin.Log.LogError(SkillRecorder.Tag + "SKILLREC_FAIL カメラで例外: " + e.Message); }
        }
    }
}
