using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ゲーム内のパッチノート（2026-11-30）。
    ///
    /// 作者の言葉:「今回みたいに、修正した内容が届いていないという事態が起こらないように対策できる？
    /// 個人的にはゲーム内でサーバーに入っていたらいつでも確認できる日付と時刻のパッチノートページが良いと思う。」
    ///
    /// 正本は専用サーバーの BepInEx/EverheimRelease/patch_notes.txt（tools/release.py が、版を出したときだけ足す。形は tools/patch_notes.py）。
    /// クライアントは入ったときとメニューを開いたときにサーバーへ聞き、サーバーは聞かれるたびにファイルを読む。
    /// だから後から足した行も、版を出し直さずに届く。画面は PatchNotesPage.cs。
    /// この機能の無いサーバーは知らない RPC を黙って捨てる（ZRoutedRpc.HandleRoutedRPC）ので、ボタンが出ないだけ。
    /// </summary>
    public static class PatchNotesConfig
    {
        public const string Section = "368_PatchNotes";
        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true, "Esc のメニューに「パッチノート」を出す。サーバーでは、聞かれたらパッチノートを送る。");
        }

        internal static bool On => Enabled == null || Enabled.Value;
    }

    /// <summary>1つの版の節。</summary>
    internal sealed class PatchSection
    {
        public string Version = "";
        public string When = "";
        public readonly List<string> Lines = new List<string>();
        public string Mark => PatchNotesCore.Hash(Version + "\n" + string.Join("\n", Lines.ToArray())).ToString("x8");
    }

    /// <summary>ゲームに触らない判断（値の試験から呼ぶ）。</summary>
    internal static class PatchNotesCore
    {
        internal const int ChunkBytes = 16000;
        internal const int MaxParts = 256;

        internal static int Hash(string s)
        {
            unchecked
            {
                uint h = 2166136261;
                foreach (byte b in Encoding.UTF8.GetBytes(s ?? "")) { h ^= b; h *= 16777619; }
                return h == 0 ? 1 : (int)h;   // 0 は「持っていない」
            }
        }

        /// <summary>「# 版 TAB 日時」と「- 箇条」を読む。新しい順に並べ、箇条の無い節は捨てる。</summary>
        internal static List<PatchSection> Parse(string text)
        {
            var r = new List<PatchSection>();
            PatchSection cur = null;
            foreach (string raw in (text ?? "").TrimStart('﻿').Replace("\r", "").Split('\n'))
            {
                if (raw.StartsWith("# ", StringComparison.Ordinal))
                {
                    string[] f = raw.Substring(2).Split('\t');
                    cur = new PatchSection { Version = f[0].Trim(), When = f.Length > 1 ? f[1].Trim() : "" };
                    r.Add(cur);
                }
                else if (cur != null && raw.StartsWith("- ", StringComparison.Ordinal))
                {
                    string l = raw.Substring(2).Trim();
                    if (l.Length > 0) cur.Lines.Add(l);
                }
            }
            r.RemoveAll(x => x.Lines.Count == 0);
            r.Sort((a, b) =>
            {
                int c = string.CompareOrdinal(b.When, a.When);
                return c != 0 ? c : string.CompareOrdinal(b.Version, a.Version);
            });
            return r;
        }

        /// <summary>まだ見ていない節。後から行が足された節も未読に戻る。初めて（seen が null）なら一番新しい節だけ。</summary>
        internal static HashSet<string> Unread(List<PatchSection> secs, HashSet<string> seen)
        {
            var r = new HashSet<string>();
            for (int i = 0; i < secs.Count; i++)
                if (seen == null ? i == 0 : !seen.Contains(secs[i].Mark)) r.Add(secs[i].Mark);
            return r;
        }

        internal static List<byte[]> Split(string text)
        {
            byte[] z = Encoding.UTF8.GetBytes(text);
            var r = new List<byte[]>();
            for (int i = 0; i < z.Length; i += ChunkBytes)
            {
                var p = new byte[Math.Min(ChunkBytes, z.Length - i)];
                Buffer.BlockCopy(z, i, p, 0, p.Length);
                r.Add(p);
            }
            return r;
        }

        /// <summary>届いた切れ端を集める。揃って中身が合ったら文を返す。まだ・壊れているなら null。</summary>
        internal sealed class Joiner
        {
            private int _hash;
            private byte[][] _parts;

            internal string Add(int hash, int total, int index, byte[] part)
            {
                if (total <= 0 || total > MaxParts || index < 0 || index >= total || part == null || part.Length > ChunkBytes) return null;
                if (_parts == null || _hash != hash || _parts.Length != total) { _hash = hash; _parts = new byte[total][]; }
                _parts[index] = part;
                foreach (byte[] p in _parts) if (p == null) return null;
                byte[][] all = _parts;
                _parts = null;
                using (var ms = new MemoryStream())
                {
                    foreach (byte[] p in all) ms.Write(p, 0, p.Length);
                    string text = Encoding.UTF8.GetString(ms.ToArray());   // 切れ端は字の途中で分かれるので、つないでから読む
                    return Hash(text) == hash ? text : null;
                }
            }
        }
    }

    internal static class PatchNotes
    {
        internal const string Tag = "[PatchNotes] ";
        private const string RpcAsk = "Everheim_PatchNotesAsk";
        private const string RpcPart = "Everheim_PatchNotesPart";

        internal static List<PatchSection> Sections = new List<PatchSection>();
        internal static HashSet<string> UnreadMarks = new HashSet<string>();
        private static int _have;
        private static PatchNotesCore.Joiner _join = new PatchNotesCore.Joiner();
        private static bool _registered, _joinAsked, _notified;
        private static float _askedAt = -999f, _spawnedAt = -1f;

        private static string ServerFile => Path.Combine(Paths.BepInExRootPath, "EverheimRelease", "patch_notes.txt");
        private static string SeenFile => Path.Combine(Paths.CachePath, "Everheim", "patch_notes_seen.txt");

        internal static void Register()
        {
            if (ZRoutedRpc.instance == null || !PatchNotesConfig.On) return;
            ZRoutedRpc.instance.Register<int>(RpcAsk, RPC_Ask);
            ZRoutedRpc.instance.Register<ZPackage>(RpcPart, RPC_Part);
            _registered = true;
            Sections = new List<PatchSection>();
            UnreadMarks = new HashSet<string>();
            _have = 0;
            _join = new PatchNotesCore.Joiner();
            _joinAsked = _notified = false;
            _askedAt = -999f;
            _spawnedAt = -1f;
        }

        /// <summary>サーバーの置き場の正本。無ければ null。書き手（release.py）の置き換えを邪魔しない開き方で読む。</summary>
        private static string ReadServerFile()
        {
            string p = ServerFile;
            if (!File.Exists(p)) return null;
            using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, Encoding.UTF8)) return sr.ReadToEnd();
        }

        internal static void Ask()
        {
            ZNet z = ZNet.instance;
            if (!_registered || !PatchNotesConfig.On || z == null || ZRoutedRpc.instance == null) return;
            if (Time.realtimeSinceStartup - _askedAt < 2f) return;
            _askedAt = Time.realtimeSinceStartup;
            if (z.IsServer())
            {
                string t = ReadServerFile();   // 自分がホスト
                if (t != null) Take(t);
                return;
            }
            ZNetPeer server = z.GetServerPeer();
            if (server != null) ZRoutedRpc.instance.InvokeRoutedRPC(server.m_uid, RpcAsk, _have);
        }

        // サーバーで走る。持っている物と同じなら何も送らない
        private static void RPC_Ask(long sender, int have)
        {
            try
            {
                ZNet z = ZNet.instance;
                if (z == null || !z.IsServer()) return;
                string text = ReadServerFile();
                if (string.IsNullOrEmpty(text)) return;
                int hash = PatchNotesCore.Hash(text);
                if (hash == have) return;
                List<byte[]> parts = PatchNotesCore.Split(text);
                if (parts.Count > PatchNotesCore.MaxParts) { FirstN.Log("pn_big", 3, Tag + "too many parts " + parts.Count); return; }
                for (int i = 0; i < parts.Count; i++)
                {
                    var pkg = new ZPackage();
                    pkg.Write(hash);
                    pkg.Write(parts.Count);
                    pkg.Write(i);
                    pkg.Write(parts[i]);
                    ZRoutedRpc.instance.InvokeRoutedRPC(sender, RpcPart, pkg);
                }
                FirstN.Log("pn_sent", 5, $"{Tag}PATCHNOTES_SENT parts={parts.Count} chars={text.Length}");
            }
            catch (Exception e) { FirstN.Log("pn_ask", 3, Tag + "ask: " + e.Message); }
        }

        // 自分の端末で走る。サーバー以外から来た物は捨てる
        private static void RPC_Part(long sender, ZPackage pkg)
        {
            try
            {
                ZNetPeer server = ZNet.instance != null && !ZNet.instance.IsServer() ? ZNet.instance.GetServerPeer() : null;
                if (server == null || server.m_uid != sender) return;
                string text = _join.Add(pkg.ReadInt(), pkg.ReadInt(), pkg.ReadInt(), pkg.ReadByteArray());
                if (text != null) Take(text);
            }
            catch (Exception e) { FirstN.Log("pn_part", 3, Tag + "part: " + e.Message); }
        }

        internal static void Take(string text)
        {
            _have = PatchNotesCore.Hash(text);
            Sections = PatchNotesCore.Parse(text);
            UnreadMarks = PatchNotesCore.Unread(Sections, LoadSeen());
            FirstN.Log("pn_got", 5, $"{Tag}PATCHNOTES_GOT sections={Sections.Count} unread={UnreadMarks.Count}");
            PatchNotesPage.OnData();
        }

        private static HashSet<string> LoadSeen()
        {
            try { return File.Exists(SeenFile) ? new HashSet<string>(File.ReadAllLines(SeenFile)) : null; }
            catch (Exception) { return null; }
        }

        internal static void MarkSeen()
        {
            if (UnreadMarks.Count == 0) return;
            UnreadMarks = new HashSet<string>();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SeenFile));
                File.WriteAllLines(SeenFile, Sections.ConvertAll(x => x.Mark).ToArray());
            }
            catch (Exception e) { FirstN.Log("pn_seen", 3, Tag + "seen: " + e.Message); }
        }

        /// <summary>キャラが出て5秒で1回聞き、未読があれば1回だけ短く知らせる。</summary>
        internal static void Tick(Player p)
        {
            if (!_registered || !PatchNotesConfig.On) return;
            if (_spawnedAt < 0f) _spawnedAt = Time.realtimeSinceStartup;
            if (Time.realtimeSinceStartup - _spawnedAt < 5f) return;
            if (!_joinAsked) { _joinAsked = true; Ask(); }
            if (_notified || UnreadMarks.Count == 0 || MessageHud.instance == null || p.InIntro() || p.IsTeleporting()) return;
            _notified = true;
            MessageHud.instance.ShowMessage(MessageHud.MessageType.TopLeft, PatchNotesPage.Label(UnreadMarks.Count));
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    internal static class PatchNotes_Game_Start
    {
        private static void Postfix()
        {
            try { PatchNotes.Register(); }
            catch (Exception e) { Plugin.Log.LogWarning(PatchNotes.Tag + "register: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    internal static class PatchNotes_Player_Update
    {
        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            try { PatchNotes.Tick(__instance); }
            catch (Exception e) { FirstN.Log("pn_tick", 3, PatchNotes.Tag + "tick: " + e.Message); }
        }
    }
}
