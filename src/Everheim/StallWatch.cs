using System;
using System.Diagnostics;
using System.Threading;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Everheim
{
    /// <summary>
    /// 友人の端末で本線（ゲームの毎コマの処理）が止まったら、どこで止まったかを次の起動でサーバーへ届ける（2026-11-27）。
    ///
    /// 作者の言葉:「今ワールドに入った瞬間ホーム画面に戻されてはいろうとしたらこの画面になる」（友人B・HUD が雛形の文字のまま・空だけが映る）。
    /// 分かっていること（段A・専用サーバーの BepInEx/LogOutput.log）: 友人Bは 17:42:36 にメニューへ戻され、17:47:14 まで1度もサーバーへつながっていない。
    ///   次の起動で届いた「前回の起動:」の行が0件＝止まった回は例外を1件も出していない。毎コマ落ちる形ではなく、本線が止まった形に近い（段C）。
    ///   ただ、どこで止まったかを示す材料が端末に残らないので、根は言えなかった。
    /// やること: 本線の毎コマで時刻を刻み、別のスレッドが StallSeconds 秒刻まれないのを見たら、最後に通った印（入室・ZNet・Game・キャラ）と
    ///   場面の名前を ClientErrors.Note へ渡す（client_errors_carry.txt に書かれ、ゲームを閉じても次の起動で「前回の起動:」として届く）。
    ///   本線が戻ったら、止まっていた秒も1行送る（読み込みで長く待っただけの回と見分ける）。
    /// </summary>
    internal static class StallWatch
    {
        internal const float StallSeconds = 20f;

        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static long _tickMs;
        private static volatile string _crumb = "起動";
        private static long _crumbMs;
        private static volatile string _scene = "";
        private static Thread _thread;
        private static long _stallFromMs = -1;

        internal static long NowMs => Clock.ElapsedMilliseconds;

        /// <summary>止まったと見なすか（ゲームの外で試験できる）。</summary>
        internal static bool IsStalled(long nowMs, long lastTickMs, float stallSeconds) => nowMs - lastTickMs >= (long)(stallSeconds * 1000f);

        internal static void Crumb(string what)
        {
            _crumb = what;
            Interlocked.Exchange(ref _crumbMs, NowMs);
        }

        internal static void Start()
        {
            if (_thread != null) return;
            if (BepInEx.Paths.ProcessName.IndexOf("server", StringComparison.OrdinalIgnoreCase) >= 0) return;   // 専用サーバーでは見ない
            Interlocked.Exchange(ref _tickMs, NowMs);
            var host = new GameObject("Everheim_StallWatch");
            UnityEngine.Object.DontDestroyOnLoad(host);
            host.hideFlags = HideFlags.HideAndDontSave;
            host.AddComponent<StallWatchTicker>();
            SceneManager.sceneLoaded += (s, m) => { _scene = s.name; Crumb("場面を読んだ " + s.name); };
            _thread = new Thread(Loop) { IsBackground = true, Name = "Everheim.StallWatch" };
            _thread.Start();
        }

        internal static void Tick() => Interlocked.Exchange(ref _tickMs, NowMs);

        private static void Loop()
        {
            while (true)
            {
                try
                {
                    Thread.Sleep(2000);
                    long now = NowMs, tick = Interlocked.Read(ref _tickMs);
                    if (IsStalled(now, tick, StallSeconds))
                    {
                        if (_stallFromMs < 0)
                        {
                            _stallFromMs = tick;
                            ClientErrors.Note($"[Everheim/固まり] 本線が {(now - tick) / 1000} 秒止まっている・最後の印「{_crumb}」（{(now - Interlocked.Read(ref _crumbMs)) / 1000} 秒前）・場面 {_scene}");
                        }
                    }
                    else if (_stallFromMs >= 0)
                    {
                        ClientErrors.Note($"[Everheim/固まり] 本線が戻った（{(tick - _stallFromMs) / 1000} 秒止まっていた・最後の印「{_crumb}」・場面 {_scene}）");
                        _stallFromMs = -1;
                    }
                }
                catch (Exception) { }
            }
        }
    }

    internal sealed class StallWatchTicker : MonoBehaviour
    {
        private void Update() => StallWatch.Tick();
    }

    [HarmonyPatch(typeof(FejdStartup), "Awake")]
    internal static class StallWatch_Menu
    {
        private static void Postfix()
        {
            try { StallWatch.Start(); StallWatch.Crumb("メニュー"); }
            catch (Exception e) { FirstN.Log("stallwatch", 3, "[Everheim/固まり] 見張りを始められなかった: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(FejdStartup), nameof(FejdStartup.JoinServer))]
    internal static class StallWatch_Join { private static void Prefix() => StallWatch.Crumb("入室を押した"); }

    [HarmonyPatch(typeof(ZNet), "Awake")]
    internal static class StallWatch_ZNet
    {
        [HarmonyPriority(Priority.First)] private static void Prefix() => StallWatch.Crumb("ZNet.Awake の始め");
        [HarmonyPriority(Priority.Last)] private static void Postfix() => StallWatch.Crumb("ZNet.Awake の終わり");
    }

    [HarmonyPatch(typeof(Game), "Awake")]
    internal static class StallWatch_GameAwake { [HarmonyPriority(Priority.Last)] private static void Postfix() => StallWatch.Crumb("Game.Awake の終わり"); }

    [HarmonyPatch(typeof(Game), "Start")]
    internal static class StallWatch_GameStart { [HarmonyPriority(Priority.Last)] private static void Postfix() => StallWatch.Crumb("Game.Start の終わり"); }

    [HarmonyPatch(typeof(Player), "OnSpawned")]
    internal static class StallWatch_Spawned
    {
        private static void Postfix(Player __instance) { if (__instance == Player.m_localPlayer) StallWatch.Crumb("キャラが出た"); }
    }

    [HarmonyPatch(typeof(Game), nameof(Game.Logout))]
    internal static class StallWatch_Logout { private static void Prefix() => StallWatch.Crumb("ログアウト"); }
}
