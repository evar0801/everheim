using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 置いた版がたまっている知らせ（2026-12-05 作者「版がたまっていることが連絡する機構が欲しい。メールボックス的な？もしくはチャットに出すとか。
    /// とにかく、たまっていることが知れればいいのと、たまっていないのにたまっている表記を出さないようにしたい。」）。
    ///
    /// 「たまっている」＝ tools/release.py が、本番に人がいるので出さずに置いた版（BepInEx/EverheimRelease/staged.txt）が、
    /// 出ている版（released.txt）と違い、その版のフォルダ（releases/&lt;版&gt;）がある状態。見張り（wait-empty）が全員抜けたら出す。
    /// 専用サーバーが5秒ごとにファイルの実物を読んで決める（覚えた値では出さない）。読めない・無い・フォルダが無いは黙る。
    /// たまっている間だけ、①人が入って10秒 ②たまり始め ③間隔（既定10分）ごと に、全員（①はその人だけ）のチャットへ1行。
    /// 出た（released＝知らせていた版）ら1回だけ「入りました」を出して黙る。
    /// クライアントは Everheim_StagedChat を受けてチャットに出すだけ（判断はサーバー）。この機能の無いクライアントは知らない RPC を黙って捨てる。
    /// </summary>
    public static class StagedNoticeConfig
    {
        public const string Section = "377_StagedNotice";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<int> IntervalMinutes;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "専用サーバーで、出さずに置いた版（staged.txt）がたまっている間、入った人・全員のチャットに1行で知らせる。");
            IntervalMinutes = config.Bind(Section, "IntervalMinutes", 10,
                new ConfigDescription("たまっている間、全員へ知らせ直す間隔（分）。", new AcceptableValueRange<int>(1, 240)));
        }

        internal static bool On => Enabled == null || Enabled.Value;
        internal static double IntervalSec => 60.0 * Math.Max(1, IntervalMinutes == null ? 10 : IntervalMinutes.Value);
    }

    internal enum StagedKind { None, Pending, Orphan }

    internal sealed class StagedInfo
    {
        public StagedKind Kind;
        public string Staged;
        public string Released;
        public int Count;
    }

    /// <summary>判断（Unity に触らない）。</summary>
    internal static class StagedNoticeCore
    {
        /// <summary>release.py の版の名前（20261205-232430-98969a68）。フォルダ名に使うので、これ以外は通さない。</summary>
        private static readonly Regex VerRx = new Regex(@"^\d{8}-\d{6}-[0-9a-f]{4,64}$");
        private static readonly Regex ItemRx = new Regex(@"P-\d+");

        internal static string Clean(string s)
        {
            if (s == null) return null;
            s = s.Trim().TrimStart('﻿').Trim();
            return s.Length == 0 ? null : s;
        }

        /// <summary>staged.txt・released.txt の中身（読めなければ null）と、版のフォルダの有無・items.txt の読み方から決める。</summary>
        internal static StagedInfo Judge(string stagedText, string releasedText, Func<string, bool> folderExists, Func<string, string> readItems)
        {
            var info = new StagedInfo { Kind = StagedKind.None, Staged = Clean(stagedText), Released = Clean(releasedText) };
            if (info.Staged == null || info.Released == null) return info;          // 無い・読めない → たまっていない側
            if (info.Staged == info.Released) return info;                           // 出ている
            if (!VerRx.IsMatch(info.Staged)) { info.Kind = StagedKind.Orphan; return info; }
            bool has;
            try { has = folderExists != null && folderExists(info.Staged); } catch { has = false; }
            if (!has) { info.Kind = StagedKind.Orphan; return info; }               // staged.txt だけ残っている
            info.Kind = StagedKind.Pending;
            string items = null;
            try { items = readItems?.Invoke(info.Staged); } catch { items = null; }
            info.Count = CountItems(items);
            return info;
        }

        internal static int CountItems(string items)
        {
            if (string.IsNullOrEmpty(items)) return 0;
            var seen = new HashSet<string>();
            foreach (Match m in ItemRx.Matches(items)) seen.Add(m.Value);
            return seen.Count;
        }

        /// <summary>20261205-232430-… → 1205-2324。</summary>
        internal static string Short(string ver)
        {
            if (ver == null || ver.Length < 13 || !VerRx.IsMatch(ver)) return ver ?? "";
            return ver.Substring(4, 4) + "-" + ver.Substring(9, 4);
        }

        internal static string PendingText(StagedInfo info)
        {
            string n = info.Count > 0 ? "（" + info.Count + "件）" : "";
            return "更新が待っています: 版 " + Short(info.Staged) + n + "。全員が抜けると入ります";
        }

        internal static string AppliedText(string ver) => "更新が入りました: 版 " + Short(ver) + "。入り直すと効きます";
    }

    /// <summary>いつ知らせるか（時刻と顔ぶれを外から渡す。Unity に触らない）。To が 0 なら全員。</summary>
    internal sealed class StagedNotifier
    {
        internal struct Say { public long To; public string Text; }

        internal const double JoinDelaySec = 10.0;

        private string _pending;          // 知らせている版
        private double _nextAt;
        private readonly HashSet<long> _greeted = new HashSet<long>();
        private readonly Dictionary<long, double> _seenAt = new Dictionary<long, double>();

        internal string Pending => _pending;

        internal List<Say> Step(StagedInfo info, double now, ICollection<long> peers, double intervalSec)
        {
            var says = new List<Say>();
            // 顔ぶれ: 抜けた人は忘れる（入り直したらまた知らせる）
            var gone = new List<long>();
            foreach (long id in _seenAt.Keys) if (!peers.Contains(id)) gone.Add(id);
            foreach (long id in gone) { _seenAt.Remove(id); _greeted.Remove(id); }
            foreach (long id in peers) if (!_seenAt.ContainsKey(id)) _seenAt[id] = now;

            if (info == null || info.Kind != StagedKind.Pending)
            {
                // 出た＝知らせていた版が released になった、だけを「入りました」と言う。読めない・フォルダが無いは黙って待つ。
                if (_pending != null && info != null && info.Kind == StagedKind.None && info.Released == _pending)
                {
                    says.Add(new Say { To = 0, Text = StagedNoticeCore.AppliedText(_pending) });
                    _pending = null;
                    _greeted.Clear();
                }
                return says;
            }

            if (_pending != info.Staged)
            {
                _pending = info.Staged;
                _nextAt = now + intervalSec;
                _greeted.Clear();
                foreach (long id in peers) _greeted.Add(id);
                says.Add(new Say { To = 0, Text = StagedNoticeCore.PendingText(info) });
                return says;
            }

            if (now >= _nextAt)
            {
                _nextAt = now + intervalSec;
                foreach (long id in peers) _greeted.Add(id);
                says.Add(new Say { To = 0, Text = StagedNoticeCore.PendingText(info) });
                return says;
            }

            foreach (long id in peers)
            {
                if (_greeted.Contains(id) || now - _seenAt[id] < JoinDelaySec) continue;
                _greeted.Add(id);
                says.Add(new Say { To = id, Text = StagedNoticeCore.PendingText(info) });
            }
            return says;
        }
    }

    internal static class StagedNotice
    {
        internal const string Tag = "[StagedNotice] ";
        internal const string Rpc = "Everheim_StagedChat";
        private const float TickSec = 5f;

        private static StagedNotifier _notifier = new StagedNotifier();
        private static float _lastTick = -999f;
        private static string _orphanLogged;
        private static bool _registered;

        internal static string Root => Path.Combine(Paths.BepInExRootPath, "EverheimRelease");   // 計器（DungeonGauge）も出ている版を読む

        private static readonly AccessTools.FieldRef<Chat, float> HideTimer = AccessTools.FieldRefAccess<Chat, float>("m_hideTimer");

        internal static void Register()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.Register<string>(Rpc, OnChat);
            _registered = true;
            _notifier = new StagedNotifier();
            _lastTick = -999f;
            _orphanLogged = null;
        }

        /// <summary>書き手（release.py の os.replace）を邪魔しない開き方で読む。無い・読めないは null。</summary>
        internal static string ReadText(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                    return sr.ReadToEnd();
            }
            catch { return null; }
        }

        internal static StagedInfo ReadNow()
        {
            string root = Root;
            return StagedNoticeCore.Judge(
                ReadText(Path.Combine(root, "staged.txt")),
                ReadText(Path.Combine(root, "released.txt")),
                v => Directory.Exists(Path.Combine(root, "releases", v)),
                v => ReadText(Path.Combine(root, "releases", v, "items.txt")));
        }

        internal static void ServerTick()
        {
            ZNet z = ZNet.instance;
            if (!_registered || z == null || !z.IsServer() || !z.IsDedicated() || !StagedNoticeConfig.On) return;
            float t = UnityEngine.Time.realtimeSinceStartup;
            if (t - _lastTick < TickSec) return;
            _lastTick = t;

            StagedInfo info = ReadNow();
            if (info.Kind == StagedKind.Orphan && _orphanLogged != info.Staged)
            {
                _orphanLogged = info.Staged;
                Plugin.Log.LogWarning(Tag + "STAGED_ORPHAN staged=" + info.Staged + " released=" + info.Released + "（版のフォルダが無い・名前が違うので黙る）");
            }
            var peers = new List<long>();
            foreach (ZNetPeer p in z.GetPeers())
                if (p != null && p.IsReady() && !p.m_characterID.IsNone()) peers.Add(p.m_uid);

            foreach (StagedNotifier.Say s in _notifier.Step(info, t, peers, StagedNoticeConfig.IntervalSec))
            {
                ZRoutedRpc.instance.InvokeRoutedRPC(s.To == 0 ? ZRoutedRpc.Everybody : s.To, Rpc, s.Text);
                Plugin.Log.LogInfo(Tag + "STAGED_SAY to=" + (s.To == 0 ? "all" : s.To.ToString()) + " " + s.Text);
            }
        }

        private static void OnChat(long sender, string text)
        {
            ZNet z = ZNet.instance;
            if (z == null || z.IsDedicated() || string.IsNullOrEmpty(text)) return;
            if (!z.IsServer() && z.GetServerPeer() != null && sender != z.GetServerPeer().m_uid) return;   // サーバーからの分だけ
            Chat c = Chat.instance;
            if (c == null) return;
            c.AddString("<color=yellow>" + text.Replace('<', ' ').Replace('>', ' ') + "</color>");
            HideTimer(c) = 0f;   // 窓を開く（AddString だけでは開かない）
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    internal static class StagedNotice_Game_Start
    {
        private static void Postfix()
        {
            try { StagedNotice.Register(); }
            catch (Exception e) { Plugin.Log.LogWarning(StagedNotice.Tag + "register: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(ZNet), "Update")]
    internal static class StagedNotice_ZNet_Update
    {
        private static void Postfix()
        {
            try { StagedNotice.ServerTick(); }
            catch (Exception e) { FirstN.Log("staged_tick", 3, StagedNotice.Tag + "tick: " + e.Message); }
        }
    }
}
