using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim.Loader
{
    /// <summary>
    /// Everheim が変わった版で入ろうとしたとき、ゲームを自分で起動し直して、同じサーバーへ同じキャラで入り直す（2026-11-26）。
    ///
    /// 作者の言葉:「task1.自動で再起動して入り直す仕組みを作って欲しい」
    ///   （前の問い「Valheimの土台をdllを再起動するよう土台から変更するようにはできるの？」→ できない（Mono は読んだ dll を下ろせない）ので、再起動を自動にする）。
    ///
    /// 流れ:
    ///   ①入るとき（FejdStartup.JoinServer）に行き先（専用サーバーの host:port）を、パスワードを打ったとき（ZNet.OnPasswordEntered）にそれを覚える。
    ///   ②KickForRestart でメニューへ戻ったら、更新内容つきの窓を出し、押すか WaitSeconds 秒たったら
    ///     cache/Everheim/rejoin.txt（行き先・キャラのファイル名と置き場・パスワード・期限）を書き、
    ///     「このゲームが閉じるのを待って、同じ exe を同じ引数で起動する」.cmd を走らせてから Application.Quit。
    ///   ③起動し直したらメニューで rejoin.txt を読んで消し、Valheim 自身の「起動の引数で入る」処理（FejdStartup.ParseArguments の
    ///     -joinserverwithcharacter と -password）と同じ手順で、SelectCharacter → ServerPassword → CliAutoJoinServer を呼ぶ（段B・ilspycmd で読んだ）。
    ///   パスワードはコマンドラインに出さない（自分の PC の cache の中のファイルだけ・使ったらすぐ消す・10分で無効）。
    ///   行き先が専用サーバーでない（Steam の友達・PlayFab の参加）ときは、今までどおり「再起動してください」の窓だけ。
    /// </summary>
    internal static class AutoRejoin
    {
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<int> WaitSeconds;
        private static string _host;
        private static string _pwd;
        private static float _quitAt = -1f;
        private static bool _going;
        private static bool _checked;

        internal static void Bind(ConfigFile c)
        {
            Enabled = c.Bind("AutoRejoin", "Enabled", true, "true: Everheim が変わった版でメニューへ戻されたら、ゲームを起動し直して同じサーバーへ入り直す");
            WaitSeconds = c.Bind("AutoRejoin", "WaitSeconds", 15, "更新内容の窓を出してから、自動で起動し直すまでの秒（窓を閉じればすぐ）");
        }

        private static string FilePath => Path.Combine(LoaderPlugin.Instance.CacheRoot, "rejoin.txt");

        internal static void NoteJoin(object joinData)
        {
            try
            {
                var dedicated = Traverse.Create(joinData).Property("Dedicated").GetValue();
                string type = Traverse.Create(joinData).Property("m_type").GetValue()?.ToString()
                              ?? Traverse.Create(joinData).Field("m_type").GetValue()?.ToString() ?? "";
                if (dedicated == null || type.IndexOf("Dedicated", StringComparison.OrdinalIgnoreCase) < 0) { _host = null; return; }
                string h = Traverse.Create(dedicated).Property("m_host").GetValue() as string;
                object p = Traverse.Create(dedicated).Field("m_port").GetValue();
                _host = string.IsNullOrEmpty(h) ? null : h + ":" + p;
            }
            catch (Exception e) { _host = null; LoaderPlugin.Log.LogWarning("[EverheimLoader/入り直し] 行き先を覚えられなかった: " + e.Message); }
        }

        internal static void NotePassword(string pwd) { if (!string.IsNullOrEmpty(pwd)) _pwd = pwd; }

        /// <summary>KickForRestart の後、メニューで呼ぶ。自動で入り直せるなら窓を出して true。</summary>
        internal static bool Offer(string notes)
        {
            if (Enabled == null || !Enabled.Value || string.IsNullOrEmpty(_host) || Game.instance == null) return false;
            string text = "新しい版を受け取りました。再起動して入り直します。" + (notes != null ? "\n\n" + notes : "");
            try
            {
                UnifiedPopup.Push(new WarningPopup("Everheim", text, () => { BigPopup.Close(); Go(); }, false));
                BigPopup.Apply();   // 更新内容つきなので画面の8割（BigPopup.cs）
                _quitAt = Time.realtimeSinceStartup + Mathf.Max(3, WaitSeconds.Value);
                LoaderPlugin.Log.LogInfo($"[EverheimLoader/入り直し] {Mathf.Max(3, WaitSeconds.Value)} 秒後に起動し直して {_host} へ入り直す");
                return true;
            }
            catch (Exception e) { LoaderPlugin.Log.LogWarning("[EverheimLoader/入り直し] 窓を出せなかった: " + e.Message); return false; }
        }

        /// <summary>メニューに居る間、毎コマ呼ぶ。</summary>
        internal static void TickMenu(float menuSeconds)
        {
            if (_quitAt > 0f && Time.realtimeSinceStartup >= _quitAt) Go();
            if (!_checked && menuSeconds > 2f) { _checked = true; Resume(); }
        }

        private static void Go()
        {
            if (_going) return;
            _going = true;
            _quitAt = -1f;
            try
            {
                PlayerProfile prof = Game.instance != null ? Game.instance.GetPlayerProfile() : null;
                if (prof == null) throw new Exception("キャラが分からない");
                long until = DateTime.UtcNow.AddMinutes(10).Ticks;
                string pwd = Convert.ToBase64String(Encoding.UTF8.GetBytes(_pwd ?? ""));
                Store.WriteText(FilePath, string.Join("\n", new[] { until.ToString(), _host, prof.GetFilename(), ((int)prof.m_fileSource).ToString(), pwd }));

                string exe = Process.GetCurrentProcess().MainModule.FileName;
                string args = string.Join(" ", Environment.GetCommandLineArgs().Skip(1).Select(Quote).ToArray());
                int pid = Process.GetCurrentProcess().Id;
                string cmd = Path.Combine(LoaderPlugin.Instance.CacheRoot, "rejoin.cmd");
                var sb = new StringBuilder();
                sb.Append("@echo off\r\nchcp 65001 >nul\r\n");
                sb.Append(":wait\r\n");
                sb.Append($"tasklist /FI \"PID eq {pid}\" 2>nul | find \"{pid}\" >nul && (ping -n 2 127.0.0.1 >nul & goto wait)\r\n");
                sb.Append($"cd /d \"{Path.GetDirectoryName(exe)}\"\r\n");
                sb.Append($"start \"\" \"{exe}\" {args}\r\n");
                File.WriteAllText(cmd, sb.ToString(), new UTF8Encoding(false));
                var psi = new ProcessStartInfo("cmd.exe", "/c \"" + cmd + "\"") { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden };
                Process.Start(psi);
                LoaderPlugin.Log.LogInfo($"[EverheimLoader/入り直し] 起動し直す（{_host}・{prof.GetFilename()}）");
                Application.Quit();
            }
            catch (Exception e)
            {
                _going = false;
                LoaderPlugin.Log.LogWarning("[EverheimLoader/入り直し] 起動し直せなかった: " + e.Message);
                try { UnifiedPopup.Push(new WarningPopup("Everheim", "新しい版を受け取りました。ゲームを再起動してから入ってください。", UnifiedPopup.Pop, false)); } catch { }
            }
        }

        private static string Quote(string a)
        {
            if (string.IsNullOrEmpty(a)) return "\"\"";
            return a.IndexOfAny(new[] { ' ', '\t', '"', '&', '^', '|', '<', '>' }) >= 0 ? "\"" + a.Replace("\"", "\\\"") + "\"" : a;
        }

        /// <summary>起動し直した後のメニューで、rejoin.txt があれば同じサーバーへ入り直す。</summary>
        private static void Resume()
        {
            string path = FilePath;
            if (!File.Exists(path)) return;
            string[] l;
            try { l = File.ReadAllText(path).Replace("\r", "").Split('\n'); File.Delete(path); }
            catch (Exception e) { LoaderPlugin.Log.LogWarning("[EverheimLoader/入り直し] 控えを読めなかった: " + e.Message); return; }
            try
            {
                if (l.Length < 5 || !long.TryParse(l[0], out long until) || DateTime.UtcNow.Ticks > until) { LoaderPlugin.Log.LogInfo("[EverheimLoader/入り直し] 控えが古いので入り直さない"); return; }
                FejdStartup fs = FejdStartup.instance;
                if (fs == null) return;
                string host = l[1], file = l[2];
                var src = (FileHelpers.FileSource)int.Parse(l[3]);
                string pwd = Encoding.UTF8.GetString(Convert.FromBase64String(l[4]));
                if (!string.IsNullOrEmpty(pwd)) AccessTools.Property(typeof(FejdStartup), "ServerPassword").SetValue(null, pwd, null);
                AccessTools.Method(typeof(FejdStartup), "SelectCharacter").Invoke(fs, new object[] { file, src });
                AccessTools.Field(typeof(FejdStartup), "m_instantStart").SetValue(fs, true);
                AccessTools.Method(typeof(FejdStartup), "CliAutoJoinServer").Invoke(fs, new object[] { host });
                LoaderPlugin.Log.LogInfo($"[EverheimLoader/入り直し] {file} で {host} へ入り直す");
            }
            catch (Exception e) { LoaderPlugin.Log.LogWarning("[EverheimLoader/入り直し] 入り直せなかった: " + e.Message); }
        }

        [HarmonyPatch(typeof(FejdStartup), nameof(FejdStartup.JoinServer))]
        private static class Capture
        {
            private static void Prefix(FejdStartup __instance)
            {
                try { NoteJoin(AccessTools.Field(typeof(FejdStartup), "m_joinServer").GetValue(__instance)); } catch { }
            }
        }

        [HarmonyPatch(typeof(ZNet), "OnPasswordEntered")]
        private static class CapturePassword
        {
            private static void Prefix(string pwd) { NotePassword(pwd); }
        }
    }
}
