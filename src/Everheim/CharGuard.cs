using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// キャラの中身（持ち物・装備・スキル・装備セット＝PlayerProfile の m_playerData）を、専用サーバーに控える（2026-11-26）。
    ///
    /// 作者の言葉:「出す前に友人Aさんのプレイヤーインベントリがリセットされた問題を解決してほしい。どうやら、装備系だけじゃなくて、
    ///   手持ちの装備も前に戻って板っぽいから、Everheimの方で正しいデータを持っておくのもありかもね。DB作って機械的に保存するのはどう？
    ///   もっといい方法あるならそれを取ろう。」
    ///
    /// 背景（段B・ゲーム本体を ilspycmd で読んだ）: キャラのファイル（.fch）は各自の PC にだけあり、書くのはログアウトと30分ごと
    ///   （Game.m_saveInterval 1800）。PC が落ちる・Steam クラウドへの保存が失敗する（_backup_cloud- に逃がして元は古いまま）・
    ///   別の PC の古いファイルで入る、のどれでも「前に戻る」。サーバーには何も残らないので、戻ったことにも気づけなかった。
    ///
    /// 作り:
    ///   ①5分ごとに、キャラの中身（Player.Save の塊）を圧縮して分割でサーバーへ送る（ディスクには書かない＝カクつかない）。
    ///     送るたびにキャラの customData の番号（evh_char_seq）を1つ進める。この番号は次のふつうの保存でファイルにも入る。
    ///   ②サーバーは BepInEx/EverheimChars/<SteamID>/<キャラID>/ に番号つきで置く（キャラごとに新しい 48 個＝4時間ぶん）。
    ///   ③入ったとき、手元の番号をサーバーへ言う。サーバーの控えの方が新しければ「サーバーの控え（日時）に戻す」の窓を出す。
    ///     はい → 控えを受け取り、ゲームが保存する直前（PlayerProfile.SavePlayerData）に中身を差し替えてログアウトする
    ///     （書くのはゲーム自身の保存なので、ローカルでも Steam クラウドでも同じに動く）。いいえ → 手元を正として番号を進める。
    ///   サーバーと番号のやりとりが済むまでは控えを送らない（戻ったキャラの古い中身で、新しい控えを上書きしないため）。
    /// </summary>
    internal static class CharGuard
    {
        private const string RpcPut = "Everheim_CharPut";
        private const string RpcHello = "Everheim_CharHello";
        private const string RpcNewer = "Everheim_CharNewer";
        private const string RpcGet = "Everheim_CharGet";
        private const string RpcData = "Everheim_CharData";
        internal const string SeqKey = "evh_char_seq";
        private const float Every = 300f;
        private const float HelloAfter = 8f;
        private const int Chunk = 60000;
        private const int Keep = 48;
        private const string Tag = "[Everheim/キャラの控え]";

        // クライアント
        private static ZNet _for;
        private static float _since = -1f;
        private static bool _helloSent, _ready;
        private static float _next;
        private static byte[] _restore;
        private static readonly Dictionary<int, byte[]> _inParts = new Dictionary<int, byte[]>();
        private static long _inSeq = -1;

        // サーバー
        private static readonly Dictionary<string, Dictionary<int, byte[]>> _srvParts = new Dictionary<string, Dictionary<int, byte[]>>();

        internal static void Register()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.Register<ZPackage>(RpcPut, RPC_Put);
            ZRoutedRpc.instance.Register<ZPackage>(RpcHello, RPC_Hello);
            ZRoutedRpc.instance.Register<ZPackage>(RpcNewer, RPC_Newer);
            ZRoutedRpc.instance.Register<ZPackage>(RpcGet, RPC_Get);
            ZRoutedRpc.instance.Register<ZPackage>(RpcData, RPC_Data);
            if (ZNet.instance != null && ZNet.instance.IsServer())
                Plugin.Log.LogInfo($"{Tag} 受け口を開いた（置き場 {Root}）");
        }

        private static string Root => Path.Combine(BepInEx.Paths.BepInExRootPath, "EverheimChars");

        // ───────── 番号 ─────────

        internal static long Seq(Player p)
        {
            if (p == null || p.m_customData == null) return 0;
            return p.m_customData.TryGetValue(SeqKey, out string s) && long.TryParse(s, out long v) ? v : 0;
        }

        private static void SetSeq(Player p, long v) { if (p != null && p.m_customData != null) p.m_customData[SeqKey] = v.ToString(); }

        private static long Server() { ZNetPeer sp = ZNet.instance != null ? ZNet.instance.GetServerPeer() : null; return sp != null ? sp.m_uid : 0L; }

        private static bool IsRemoteClient => ZNet.instance != null && !ZNet.instance.IsServer() && ZRoutedRpc.instance != null && Server() != 0L;   // 0 は「全員へ」になるので送らない

        // ───────── クライアント: 毎コマ ─────────

        internal static void Tick(Player p)
        {
            if (p == null || p != Player.m_localPlayer || !IsRemoteClient || Game.instance == null) return;
            if (_for != ZNet.instance) { _for = ZNet.instance; _since = Time.unscaledTime; _helloSent = false; _ready = false; _next = 0f; _inParts.Clear(); _inSeq = -1; }
            if (!_helloSent && Time.unscaledTime - _since > HelloAfter) { _helloSent = true; Hello(p); }
            if (!_ready || Time.unscaledTime < _next || p.IsDead()) return;
            _next = Time.unscaledTime + Every;
            Snapshot(p);
        }

        private static void Hello(Player p)
        {
            PlayerProfile prof = Game.instance.GetPlayerProfile();
            if (prof == null) return;
            var z = new ZPackage();
            z.Write(prof.GetPlayerID());
            z.Write(prof.GetName() ?? "");
            z.Write(Seq(p));
            ZRoutedRpc.instance.InvokeRoutedRPC(Server(), RpcHello, z);
            Plugin.Log.LogInfo($"{Tag} 手元の番号 {Seq(p)} をサーバーへ言った");
        }

        private static void Snapshot(Player p)
        {
            PlayerProfile prof = Game.instance.GetPlayerProfile();
            if (prof == null) return;
            long seq = Seq(p) + 1;
            SetSeq(p, seq);
            var pkg = new ZPackage();
            p.Save(pkg);
            byte[] gz = Gzip(pkg.GetArray());
            int n = (gz.Length + Chunk - 1) / Chunk;
            long ticks = DateTime.Now.Ticks;
            for (int i = 0; i < n; i++)
            {
                int len = Math.Min(Chunk, gz.Length - i * Chunk);
                byte[] part = new byte[len];
                Buffer.BlockCopy(gz, i * Chunk, part, 0, len);
                var z = new ZPackage();
                z.Write(prof.GetPlayerID());
                z.Write(prof.GetName() ?? "");
                z.Write(seq);
                z.Write(ticks);
                z.Write(i);
                z.Write(n);
                z.Write(part);
                ZRoutedRpc.instance.InvokeRoutedRPC(Server(), RpcPut, z);
            }
            FirstN.Log("char_guard_put", 3, $"{Tag} 番号 {seq} をサーバーへ送った（{gz.Length / 1024} KB・{n} 分け）");
        }

        // ───────── クライアント: サーバーからの返事 ─────────

        private static void RPC_Newer(long sender, ZPackage z)
        {
            if (ZNet.instance == null || ZNet.instance.IsServer()) return;
            try
            {
                long srvSeq = z.ReadLong();
                long ticks = z.ReadLong();
                Player p = Player.m_localPlayer;
                long mine = Seq(p);
                if (srvSeq <= mine) { _ready = true; Plugin.Log.LogInfo($"{Tag} サーバーの控え {srvSeq}・手元 {mine}。手元が新しいので控えを送り始める"); return; }
                Plugin.Log.LogWarning($"{Tag} サーバーの控え {srvSeq} が手元 {mine} より新しい（キャラが前の状態に戻っている）");
                ClientErrors.Note($"{Tag} 戻りを見つけた: サーバー {srvSeq}・手元 {mine}");
                string when = new DateTime(ticks).ToString("MM/dd HH:mm");
                UnifiedPopup.Push(new YesNoPopup("Everheim", $"サーバーの控え（{when}）に戻す",
                    () => { UnifiedPopup.Pop(); Ask(srvSeq); },
                    () => { UnifiedPopup.Pop(); SetSeq(Player.m_localPlayer, srvSeq); _ready = true; Plugin.Log.LogInfo($"{Tag} 戻さなかった。手元を正として番号を {srvSeq} にした"); }));
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag} 返事を読めなかった: {e.Message}"); }
        }

        private static void Ask(long seq)
        {
            PlayerProfile prof = Game.instance != null ? Game.instance.GetPlayerProfile() : null;
            if (prof == null || !IsRemoteClient) return;
            _inParts.Clear();
            _inSeq = seq;
            var z = new ZPackage();
            z.Write(prof.GetPlayerID());
            z.Write(seq);
            ZRoutedRpc.instance.InvokeRoutedRPC(Server(), RpcGet, z);
        }

        private static void RPC_Data(long sender, ZPackage z)
        {
            if (ZNet.instance == null || ZNet.instance.IsServer()) return;
            try
            {
                long seq = z.ReadLong();
                int i = z.ReadInt(), n = z.ReadInt();
                byte[] part = z.ReadByteArray();
                if (seq != _inSeq) return;
                _inParts[i] = part;
                if (_inParts.Count < n) return;
                byte[] gz = Join(_inParts, n);
                _inParts.Clear();
                _inSeq = -1;
                byte[] raw = Gunzip(gz);
                if (raw == null || raw.Length < 16) throw new Exception("中身が空");
                _restore = raw;
                Plugin.Log.LogWarning($"{Tag} 控え {seq} を受け取った（{raw.Length / 1024} KB）。保存の直前に差し替えてログアウトする");
                ClientErrors.Note($"{Tag} 控え {seq} に戻した");
                Game.instance.Logout();
            }
            catch (Exception e) { _restore = null; Plugin.Log.LogWarning($"{Tag} 控えを受け取れなかった: {e.Message}"); }
        }

        /// <summary>PlayerProfile.SavePlayerData の前置き: 戻す中身があれば、それを書いて元の処理を飛ばす。</summary>
        internal static bool BeforeSavePlayerData(PlayerProfile prof)
        {
            if (_restore == null) return true;
            byte[] data = _restore;
            _restore = null;
            AccessTools.Field(typeof(PlayerProfile), "m_playerData").SetValue(prof, data);
            Plugin.Log.LogWarning($"{Tag} キャラの中身を控えに差し替えて保存した");
            return false;
        }

        // ───────── サーバー ─────────

        private static string Dir(long sender, long pid)
        {
            ZNetPeer peer = ZNet.instance != null ? ZNet.instance.GetPeer(sender) : null;
            string host = peer?.m_socket?.GetHostName() ?? sender.ToString();
            host = new string(host.Where(char.IsLetterOrDigit).ToArray());
            return Path.Combine(Root, host, pid.ToString());
        }

        private static string Who(long sender)
        {
            ZNetPeer peer = ZNet.instance != null ? ZNet.instance.GetPeer(sender) : null;
            return peer != null && !string.IsNullOrEmpty(peer.m_playerName) ? peer.m_playerName : sender.ToString();
        }

        private static void RPC_Put(long sender, ZPackage z)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer()) return;
            try
            {
                long pid = z.ReadLong();
                string name = z.ReadString();
                long seq = z.ReadLong();
                long ticks = z.ReadLong();
                int i = z.ReadInt(), n = z.ReadInt();
                byte[] part = z.ReadByteArray();
                if (n <= 0 || n > 200 || i < 0 || i >= n) return;
                string dir = Dir(sender, pid);
                string key = dir + "|" + seq;
                if (!_srvParts.TryGetValue(key, out var parts)) _srvParts[key] = parts = new Dictionary<int, byte[]>();
                parts[i] = part;
                if (parts.Count < n) return;
                _srvParts.Remove(key);
                byte[] gz = Join(parts, n);
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, $"{seq:D10}_{ticks}.gz"), gz);
                File.WriteAllText(Path.Combine(dir, "name.txt"), name ?? "");
                var all = Files(dir);
                foreach (var old in all.Skip(Keep)) { try { File.Delete(old.path); } catch (Exception) { } }
                Plugin.Log.LogInfo($"{Tag} {Who(sender)}（{name}）番号 {seq} を置いた（{gz.Length / 1024} KB・{Math.Min(all.Count, Keep)} 個）");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag} 控えを置けなかった: {e.Message}"); }
        }

        /// <summary>番号の大きい順。</summary>
        private static List<(long seq, long ticks, string path)> Files(string dir)
        {
            var list = new List<(long, long, string)>();
            if (!Directory.Exists(dir)) return list;
            foreach (string f in Directory.GetFiles(dir, "*.gz"))
            {
                string[] a = Path.GetFileNameWithoutExtension(f).Split('_');
                if (a.Length == 2 && long.TryParse(a[0], out long s) && long.TryParse(a[1], out long t)) list.Add((s, t, f));
            }
            return list.OrderByDescending(x => x.Item1).ToList();
        }

        private static void RPC_Hello(long sender, ZPackage z)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer()) return;
            try
            {
                long pid = z.ReadLong();
                string name = z.ReadString();
                long seq = z.ReadLong();
                var top = Files(Dir(sender, pid)).FirstOrDefault();
                long srvSeq = top.path != null ? top.seq : -1;
                var r = new ZPackage();
                r.Write(srvSeq);
                r.Write(top.path != null ? top.ticks : 0L);
                ZRoutedRpc.instance.InvokeRoutedRPC(sender, RpcNewer, r);
                string mark = srvSeq > seq ? "🔴 サーバーの方が新しい（戻りの疑い）" : "ふつう";
                Plugin.Log.LogInfo($"{Tag} {Who(sender)}（{name}）手元 {seq}・サーバー {srvSeq}: {mark}");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag} 番号を比べられなかった: {e.Message}"); }
        }

        private static void RPC_Get(long sender, ZPackage z)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer()) return;
            try
            {
                long pid = z.ReadLong();
                long seq = z.ReadLong();
                var f = Files(Dir(sender, pid)).FirstOrDefault(x => x.seq == seq);
                if (f.path == null) { Plugin.Log.LogWarning($"{Tag} {Who(sender)} の控え {seq} が無い"); return; }
                byte[] gz = File.ReadAllBytes(f.path);
                int n = (gz.Length + Chunk - 1) / Chunk;
                for (int i = 0; i < n; i++)
                {
                    int len = Math.Min(Chunk, gz.Length - i * Chunk);
                    byte[] part = new byte[len];
                    Buffer.BlockCopy(gz, i * Chunk, part, 0, len);
                    var r = new ZPackage();
                    r.Write(seq);
                    r.Write(i);
                    r.Write(n);
                    r.Write(part);
                    ZRoutedRpc.instance.InvokeRoutedRPC(sender, RpcData, r);
                }
                Plugin.Log.LogWarning($"{Tag} {Who(sender)} へ控え {seq} を返した（{gz.Length / 1024} KB）");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag} 控えを返せなかった: {e.Message}"); }
        }

        // ───────── 道具 ─────────

        private static byte[] Join(Dictionary<int, byte[]> parts, int n)
        {
            using (var ms = new MemoryStream())
            {
                for (int i = 0; i < n; i++) { byte[] b = parts[i]; ms.Write(b, 0, b.Length); }
                return ms.ToArray();
            }
        }

        internal static byte[] Gzip(byte[] raw)
        {
            using (var ms = new MemoryStream())
            {
                using (var gz = new GZipStream(ms, System.IO.Compression.CompressionLevel.Optimal)) gz.Write(raw, 0, raw.Length);
                return ms.ToArray();
            }
        }

        internal static byte[] Gunzip(byte[] gz)
        {
            using (var src = new MemoryStream(gz))
            using (var g = new GZipStream(src, CompressionMode.Decompress))
            using (var dst = new MemoryStream())
            {
                g.CopyTo(dst);
                return dst.ToArray();
            }
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    public static class CharGuard_Game_Start
    {
        private static void Postfix()
        {
            try { CharGuard.Register(); }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim/キャラの控え] RPC の登録で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class CharGuard_Player_Update
    {
        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            try { CharGuard.Tick(__instance); }
            catch (Exception e) { FirstN.Log("char_guard_tick", 3, "[Everheim/キャラの控え] 送る途中で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(PlayerProfile), nameof(PlayerProfile.SavePlayerData))]
    public static class CharGuard_SavePlayerData
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(PlayerProfile __instance)
        {
            try { return CharGuard.BeforeSavePlayerData(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim/キャラの控え] 差し替えで落ちた: " + e.Message); return true; }
        }
    }
}
