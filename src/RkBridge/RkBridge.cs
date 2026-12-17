// RkBridge - respawnkeeper が読みたい行だけを、我々が決めた形で吐くサーバー mod。
//
// 作者 2026-09-15:「欲しい要素だけ出力するようにサーバーmodを組むことはできないの？」
// できる。そしてこれは respawnkeeper 側の3つの空白のうち2つを埋める唯一の手段。
//
// ---------------------------------------------------------------------------
// なぜ要るのか（実測 2026-09-15）
// ---------------------------------------------------------------------------
// バニラ Valheim 専用サーバーのログから respawnkeeper が取れるのは「人数」だけ。
// 名前・死亡・発言は出ない。さらに致命的なのは **放送する手段が無い**こと:
// コンソールコマンドも管理ソケットも無いので、定時メンテは「予告なしで落とす」
// しかできず、だから機能ごと切ってある。
//
// もう一つ、バニラの文言に頼ることの構造的な弱さ:
//   2026-09-12 に実測した保存メッセージが、翌日の Steam 更新（buildid 25253791）で
//   真逆になった。'World saved' が消え 'World save (5/5) done' が出るようになった。
// 🔴 **ゲームの文言に依存する限り、実測には賞味期限がある。**
//   自分で吐けば契約はこちらの持ち物になり、ゲームの更新で黙って壊れない。
//
// ---------------------------------------------------------------------------
// 吐く行（契約 v1。接頭辞 RKB1 を変えるときは必ず番号を上げる）
// ---------------------------------------------------------------------------
//   MM/dd/yyyy HH:mm:ss: [RKB1] up ver=<v> dedicated=<bool> patches=<n>/<n>
//   ...                  [RKB1] join name=<名前> uid=<peer id>
//   ...                  [RKB1] leave name=<名前> uid=<peer id>
//   ...                  [RKB1] spawn name=<名前>
//   ...                  [RKB1] death name=<名前>
//   ...                  [RKB1] pop n=<人数> names=<a|b|c>
//   ...                  [RKB1] chat name=<名前> kind=<say|shout|whisper|ping|global> text=<...>
//   ...                  [RKB1] cmd-ok kind=<動詞> ...   （動詞の一覧は Admin.Verbs・help で吐ける）
//   ...                  [RKB1] cmd-fail kind=<...> why=<...>
//
// 日時を自分で書いているのは、BepInEx のロガーは時刻を付けないから。
// respawnkeeper の読み手は行頭の時計で出来事を並べるので、時計が無い行は置けない。
// 形はバニラの ZLog と同じにしてある（events-valheim.psd1 の preamble が
// '[Info   :  RkBridge] ' も日付も両方剥がせる）。
//
// text= を必ず最後に置いているのは、発言に = や空白が入るため。
// 読む側は '^\[RKB1\] chat name=(\S+) kind=(\S+) text=(.*)$' で取れる。
//
// ---------------------------------------------------------------------------
// 受け口（放送）
// ---------------------------------------------------------------------------
// respawnkeeper は stdin にしか書けないが、Valheim は stdin を読まない。
// なので **ファイルを受け口にする**。<savedir>\..\respawnkeeper\console-in\ に
// 1コマンド1ファイルで置かれたものを拾う（respawnkeeper が既に持っている
// console-in の仕組みと同じ場所・同じ作法）。
//   say <本文>   … 全員へ放送する（= 定時メンテの予告ができるようになる）
//   players      … 今いる人を吐く
//   それ以外の管理者用の命令（save・kick・ban・sleep・event・Everheim の襲撃/吹雪/setskill …）は Admin.cs
// 処理したファイルは消さずに done\ へ移す（何が実行されたか後から追えるように）。
//
// ---------------------------------------------------------------------------
// 🔴 まだ観測していないこと
// ---------------------------------------------------------------------------
// このファイルの API は全部、**サーバーが実際に動かしているアセンブリ**
// (buildid 25253791 の valheim_server_Data\Managed) から読み出した実物。
// 推測で書いた署名は1つも無い。
// ただし **実際に人が接続した状態では一度も動かしていない**。
// 「コンパイルが通った」と「動いた」は別物なので、判定は起動ログの
// [RKB1] 行が出るかどうかで取ること。パッチが当たらなければ up 行の
// patches=<n>/<n> がそれを言う（黙って何も起きない、を避けるため）。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace RkBridge
{
    [BepInPlugin(Guid, Name, Version)]
    public class RkBridgePlugin : BaseUnityPlugin
    {
        public const string Guid = "evar.rkbridge";
        public const string Name = "RkBridge";
        public const string Version = "1.1.0";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> CfgEnabled;
        internal static ConfigEntry<string> CfgInbox;
        internal static ConfigEntry<float> CfgPoll;
        internal static ConfigEntry<bool> CfgChat;

        private static string _inbox;
        private static string _done;
        private float _next;
        private HashSet<string> _lastNames = new HashSet<string>();

        // ---- the one place a line is written -------------------------------
        // Everything goes through here so the timestamp and the prefix cannot
        // drift between call sites.
        internal static void Emit(string body)
        {
            var line = DateTime.Now.ToString("MM/dd/yyyy HH:mm:ss", CultureInfo.InvariantCulture)
                       + ": [RKB1] " + body;
            // 🔴 UnityEngine.Debug.Log であって BepInEx のロガーではない。実測 2026-09-15:
            //    Chainloader が Unity へ引き継いだ後、BepInEx の Console シンクは
            //    ランチャがリダイレクトしているプロセスの stdout に届かなくなる。
            //    stdout 側の '[Info   :' は preloader 段階の15行だけで、'Loading [' は0件。
            //    プラグインの行は BepInEx\LogOutput.log（Disk シンク）にしか残らない。
            //
            //    respawnkeeper が読むのは logs\everheim_*.log（ランチャの stdout）なので、
            //    LogOutput.log にしか無い行は **この mod が作られた理由そのものから見えない**。
            //    Unity のロガーなら両方に出る（BepInEx が Unity Log を拾い直すため）。
            //
            //    初版は Log.LogInfo で書いていて、実機1回目で patches=4/4 も
            //    cmd-ok も出たのに respawnkeeper 側は 0 件だった。
            //    「動いた」と「届いた」は別。
            Debug.Log(line);
        }

        // A value that goes into a key=value field must not carry a newline or
        // the reader would see two events, nor be unbounded.
        internal static string Clean(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "-";
            s = s.Replace("\r", " ").Replace("\n", " ").Trim();
            if (s.Length == 0) return "-";
            if (s.Length > max) s = s.Substring(0, max) + "...";
            return s;
        }

        private void Awake()
        {
            Log = Logger;
            CfgEnabled = Config.Bind("general", "enabled", true,
                "false にすると何も吐かず、受け口も見ない。");
            CfgChat = Config.Bind("general", "logChat", true,
                "発言を吐くか。名前と種別だけでよければ false（本文は出なくなる）。");
            CfgPoll = Config.Bind("general", "pollSeconds", 2.0f,
                "受け口を見る間隔と、人数の変化を見る間隔（秒）。");
            CfgInbox = Config.Bind("general", "inboxDir", "",
                "命令の受け口。空なら -savedir から自動で決める（<savedir>\\..\\respawnkeeper\\console-in）。");

            if (!CfgEnabled.Value) { Logger.LogInfo("RkBridge: disabled by config."); return; }

            _inbox = ResolveInbox();
            if (!string.IsNullOrEmpty(_inbox))
            {
                _done = Path.Combine(_inbox, "done");
                try { Directory.CreateDirectory(_done); }
                catch (Exception e) { Logger.LogWarning("RkBridge: inbox not usable: " + e.Message); _inbox = null; }
            }

            // 🔴 パッチは1本ずつ当てて数える。PatchAll で一括にすると、1本失敗した
            //    ときに「全部落ちる」か「黙って1本欠ける」のどちらかになり、
            //    後者だと「そのイベントが起きていない」と見分けがつかない。
            var h = new Harmony(Guid);
            int want = 0, got = 0;
            got += Patch(h, typeof(ZNet), "RPC_PeerInfo", nameof(Hooks.AfterPeerInfo), false, ref want);
            got += Patch(h, typeof(ZNet), "Disconnect", nameof(Hooks.BeforeDisconnect), true, ref want);
            got += Patch(h, typeof(ZNet), "RPC_CharacterID", nameof(Hooks.AfterCharacterID), false, ref want);
            if (CfgChat.Value)
                got += Patch(h, typeof(ZRoutedRpc), "HandleRoutedRPC", nameof(Hooks.BeforeRoutedRpc), true, ref want);

            Emit("up ver=" + Version
                 + " patches=" + got + "/" + want
                 + " inbox=" + (string.IsNullOrEmpty(_inbox) ? "-" : _inbox));
            if (got < want) Logger.LogError("RkBridge: " + (want - got) + " patch(es) did NOT apply. Those events will never be reported.");
        }

        private int Patch(Harmony h, Type target, string method, string hook, bool prefix, ref int want)
        {
            want++;
            try
            {
                var orig = AccessTools.Method(target, method);
                if (orig == null) { Logger.LogError("RkBridge: no such method " + target.Name + "." + method); return 0; }
                var hm = new HarmonyMethod(typeof(Hooks).GetMethod(hook, BindingFlags.Static | BindingFlags.Public));
                if (prefix) h.Patch(orig, prefix: hm); else h.Patch(orig, postfix: hm);
                return 1;
            }
            catch (Exception e)
            {
                Logger.LogError("RkBridge: could not patch " + target.Name + "." + method + ": " + e.Message);
                return 0;
            }
        }

        // The save directory is on the command line, and the state folder
        // respawnkeeper owns sits next to it. Deriving it means the two never
        // disagree; a hardcoded path would rot the first time the server moves.
        private string ResolveInbox()
        {
            if (!string.IsNullOrEmpty(CfgInbox.Value)) return CfgInbox.Value;
            try
            {
                var args = Environment.GetCommandLineArgs();
                for (int i = 0; i < args.Length - 1; i++)
                {
                    if (string.Equals(args[i], "-savedir", StringComparison.OrdinalIgnoreCase))
                    {
                        var save = args[i + 1];
                        var parent = Directory.GetParent(Path.GetFullPath(save));
                        if (parent == null) return null;
                        return Path.Combine(parent.FullName, "respawnkeeper", "console-in");
                    }
                }
            }
            catch (Exception e) { Logger.LogWarning("RkBridge: could not derive the inbox: " + e.Message); }
            return null;
        }

        private void Update()
        {
            if (!CfgEnabled.Value) return;
            if (Time.time < _next) return;
            _next = Time.time + Mathf.Max(0.5f, CfgPoll.Value);

            var net = ZNet.instance;
            if (net == null || !net.IsServer()) return;

            if (!_summarised) { _summarised = true; SummariseChainloader(); }
            ReportPopulationIfChanged(net);
            DrainInbox(net);
        }

        private bool _summarised;

        // "...[Name 1.2.3] because..." -> "Name 1.2.3"
        private static string Bracketed(string line, int from)
        {
            var rest = line.Substring(from);
            int close = rest.IndexOf(']');
            return close > 0 ? rest.Substring(0, close) : rest;
        }

        // 🔴 WHY THIS EXISTS. Measured 2026-09-15 on the first real modded boot:
        // BepInEx's OWN messages never reach the process stdout that the launcher
        // redirects. Only Unity's log does. So lines like
        //     [Error  :   BepInEx] Could not load [Jewelcrafting 2.0.1] because
        //                          it is incompatible with: randyknapp.mods.epicloot
        // exist ONLY in BepInEx\LogOutput.log, and respawnkeeper - which reads the
        // launcher's log - can never see them. Two crash rules written against
        // that exact wording would have sat there scoring zero forever.
        //
        // A live ILogListener would miss them anyway: they are printed while the
        // chainloader is still loading plugins, i.e. possibly before this plugin's
        // Awake has run. So instead: once, after the server is actually up (by
        // which point the chainloader has finished), read the file and say what
        // happened - in OUR format, on the stream respawnkeeper reads.
        private void SummariseChainloader()
        {
            try
            {
                var log = Path.Combine(Paths.BepInExRootPath, "LogOutput.log");
                if (!File.Exists(log)) { Emit("mods note=no-logoutput"); return; }

                // FileShare.ReadWrite: BepInEx still holds this open for writing.
                // Opening it any other way throws, and a swallowed throw here would
                // read as "nothing went wrong" - the same trap this whole plugin
                // was written to get out of.
                string text;
                using (var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs))
                    text = sr.ReadToEnd();

                // 🔴 ANNOUNCED, LOADED, SKIPPED AND REFUSED - all four.
                // The first version printed only loaded=68 while BepInEx had said
                // "72 plugins to load", and four plugins went missing with nothing
                // in the line to show it. A count that does not add up is worse
                // than no count, because it looks complete.
                // Measured 2026-09-15: 72 = 68 loaded + 2 skipped + 2 refused.
                //   skipped  = BepInEx's own process filter, i.e. the mod declares
                //              [BepInProcess("valheim.exe")] and is CLIENT ONLY.
                //              That is the real client/server split for this game,
                //              and the server makes it for us.
                //   refused  = a dependency is missing, or two mods refuse to
                //              coexist. The server still starts; those features
                //              simply are not there.
                int announced = -1, loaded = 0;
                var refused = new List<string>();
                var skipped = new List<string>();
                foreach (var raw in text.Split('\n'))
                {
                    var l = raw.Trim();
                    if (l.Length == 0) continue;

                    if (announced < 0)
                    {
                        int a = l.IndexOf(" plugins to load", StringComparison.Ordinal);
                        if (a > 0)
                        {
                            var head = l.Substring(0, a);
                            int sp = head.LastIndexOf(' ');
                            int n;
                            if (sp >= 0 && int.TryParse(head.Substring(sp + 1), out n)) announced = n;
                        }
                    }

                    if (l.Contains("] Loading [")) loaded++;

                    int i = l.IndexOf("Could not load [", StringComparison.Ordinal);
                    if (i >= 0)
                    {
                        var who = Bracketed(l, i + "Could not load [".Length);
                        var why = "unknown";
                        if (l.Contains("missing dependencies")) why = "missing-dependency";
                        else if (l.Contains("incompatible with")) why = "incompatible";
                        refused.Add(Clean(who, 40) + "(" + why + ")");
                    }

                    int s = l.IndexOf("Skipping [", StringComparison.Ordinal);
                    if (s >= 0) skipped.Add(Clean(Bracketed(l, s + "Skipping [".Length), 40));
                }

                var unexplained = (announced < 0) ? 0 : announced - loaded - skipped.Count - refused.Count;
                Emit("mods announced=" + (announced < 0 ? "?" : announced.ToString())
                     + " loaded=" + loaded
                     + " skipped=" + skipped.Count
                     + " refused=" + refused.Count
                     + " unexplained=" + unexplained
                     + " skippedNames=" + (skipped.Count == 0 ? "-" : string.Join("|", skipped.ToArray()))
                     + " refusedNames=" + (refused.Count == 0 ? "-" : string.Join("|", refused.ToArray())));
            }
            catch (Exception e)
            {
                // Say that the summary failed. Silence here would be reported as
                // "no mods were refused", which is a different and much worse claim.
                Emit("mods error=" + Clean(e.Message, 120));
            }
        }

        // Vanilla already prints 'Connections N ZDOS:...', so the count alone
        // would add nothing. The names are the part it never says.
        private void ReportPopulationIfChanged(ZNet net)
        {
            HashSet<string> now;
            try { now = new HashSet<string>(net.GetConnectedPeers().Select(p => Clean(p.m_playerName, 24))); }
            catch { return; }
            if (now.SetEquals(_lastNames)) return;
            _lastNames = now;
            Emit("pop n=" + now.Count + " names=" + (now.Count == 0 ? "-" : string.Join("|", now.OrderBy(x => x).ToArray())));
        }

        private void DrainInbox(ZNet net)
        {
            if (string.IsNullOrEmpty(_inbox) || !Directory.Exists(_inbox)) return;
            string[] files;
            try { files = Directory.GetFiles(_inbox, "*.txt"); }
            catch { return; }
            Array.Sort(files);
            foreach (var f in files)
            {
                string line = null;
                // 🔴 BOM を落としてから読む。PowerShell の Out-File / Set-Content は
                //    既定で UTF-8 BOM を付けるので、素直に書くと先頭が "﻿say" になり
                //    動詞が一致せず unknown-verb になる。原因が見えない形で外れるので、
                //    人に「BOM 無しで保存して」と頼むのではなく、こちらで吸収する。
                try { line = File.ReadAllText(f).Trim().TrimStart('﻿').Trim(); }
                catch (Exception e) { Emit("cmd-fail kind=- why=unreadable:" + Clean(e.Message, 60)); continue; }
                try { Run(net, line); }
                catch (Exception e) { Emit("cmd-fail kind=- why=" + Clean(e.Message, 120)); }
                // 消さずに done\ へ動かす。何が実行されたかを後から追えるように。
                try { File.Move(f, Path.Combine(_done, Path.GetFileName(f))); }
                catch { try { File.Delete(f); } catch { } }
            }
        }

        private void Run(ZNet net, string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            var sp = line.IndexOf(' ');
            var verb = (sp < 0 ? line : line.Substring(0, sp)).Trim().ToLowerInvariant();
            var rest = sp < 0 ? "" : line.Substring(sp + 1).Trim();

            switch (verb)
            {
                case "say":
                    if (rest.Length == 0) { Emit("cmd-fail kind=say why=empty"); return; }
                    Broadcast(rest);
                    Emit("cmd-ok kind=say text=" + Clean(rest, 200));
                    return;

                case "players":
                    var names = net.GetConnectedPeers().Select(p => Clean(p.m_playerName, 24)).OrderBy(x => x).ToArray();
                    Emit("cmd-ok kind=players n=" + names.Length + " names=" + (names.Length == 0 ? "-" : string.Join("|", names)));
                    return;

                default:
                    if (Admin.Run(net, verb, rest)) return;
                    Emit("cmd-fail kind=" + Clean(verb, 20) + " why=unknown-verb");
                    return;
            }
        }

        // THE POINT OF THE WHOLE PLUGIN. This is the channel a scheduled stop
        // needs in order to warn the people who are online, and vanilla has
        // nothing equivalent.
        //
        // Chat.RPC_ChatMessage(long sender, Vector3 position, int type,
        //                      UserInfo userInfo, string text)
        // -- 'sender' is supplied by the routing layer, so it is not passed here.
        // Signature read out of the server's own assembly, 2026-09-15.
        internal static void Broadcast(string text)
        {
            var ui = new UserInfo();
            ui.Name = "SERVER";
            ZRoutedRpc.instance.InvokeRoutedRPC(
                ZRoutedRpc.Everybody,
                "ChatMessage",
                new object[] { Vector3.zero, (int)Talker.Type.Shout, ui, text });
        }
    }

    public static class Hooks
    {
        // Every hook is guarded by IsServer(): these same methods run on a
        // client, and a client logging server events would be nonsense.
        private static bool NotServer()
        {
            var n = ZNet.instance;
            return n == null || !n.IsServer();
        }

        // ZNet.GetPeer(ZRpc) exists but is NOT public, so the compiler binds
        // GetPeer(long) instead and refuses the argument (CS1503, hit 2026-09-15).
        // Fetch the right overload once and keep it.
        private static MethodInfo _getPeerByRpc;
        private static ZNetPeer PeerOf(ZNet net, ZRpc rpc)
        {
            if (net == null || rpc == null) return null;
            if (_getPeerByRpc == null)
                _getPeerByRpc = AccessTools.Method(typeof(ZNet), "GetPeer", new[] { typeof(ZRpc) });
            if (_getPeerByRpc == null) return null;
            return _getPeerByRpc.Invoke(net, new object[] { rpc }) as ZNetPeer;
        }

        public static void AfterPeerInfo(ZNet __instance, ZRpc rpc)
        {
            try
            {
                if (NotServer()) return;
                var peer = PeerOf(__instance, rpc);
                if (peer == null) return;
                RkBridgePlugin.Emit("join name=" + RkBridgePlugin.Clean(peer.m_playerName, 24)
                                    + " uid=" + peer.m_uid);
            }
            catch (Exception e) { RkBridgePlugin.Log.LogWarning("RkBridge join hook: " + e.Message); }
        }

        public static void BeforeDisconnect(ZNetPeer peer)
        {
            try
            {
                if (NotServer() || peer == null) return;
                RkBridgePlugin.Emit("leave name=" + RkBridgePlugin.Clean(peer.m_playerName, 24)
                                    + " uid=" + peer.m_uid);
            }
            catch (Exception e) { RkBridgePlugin.Log.LogWarning("RkBridge leave hook: " + e.Message); }
        }

        // ZNet.RPC_CharacterID(ZRpc rpc, ZDOID characterID)
        // A real character id means the player has a body in the world; ZDOID.None
        // means they no longer do, which on a live server means they died.
        // 🔴 This is INFERRED, not observed - it is the reading behind vanilla's
        //    own 'Got character ZDOID from <name> : 0:0' line. Nobody has died on
        //    this server yet. If it turns out to also fire on logout, the leave
        //    line lands at the same moment and the pair can be told apart then.
        public static void AfterCharacterID(ZNet __instance, ZRpc rpc, ZDOID characterID)
        {
            try
            {
                if (NotServer()) return;
                var peer = PeerOf(__instance, rpc);
                if (peer == null) return;
                var name = RkBridgePlugin.Clean(peer.m_playerName, 24);
                RkBridgePlugin.Emit(characterID.IsNone() ? ("death name=" + name) : ("spawn name=" + name));
            }
            catch (Exception e) { RkBridgePlugin.Log.LogWarning("RkBridge character hook: " + e.Message); }
        }

        // Chat on a dedicated server is not a Chat object - it is a routed RPC
        // passing through. 'Say' is proximity chat (Talker.RPC_Say), 'ChatMessage'
        // is the global one (Chat.RPC_ChatMessage).
        //
        // 🔴 The parameter package MUST NOT be consumed: the real handler reads it
        //    after us. Read a COPY built from GetArray().
        private static int _hashSay = 0, _hashChat = 0;

        public static void BeforeRoutedRpc(ZRoutedRpc.RoutedRPCData data)
        {
            try
            {
                if (NotServer() || data == null || data.m_parameters == null) return;
                if (_hashSay == 0) { _hashSay = "Say".GetStableHashCode(); _hashChat = "ChatMessage".GetStableHashCode(); }
                bool isSay = data.m_methodHash == _hashSay;
                bool isChat = data.m_methodHash == _hashChat;
                if (!isSay && !isChat) return;

                var name = "-";
                var net = ZNet.instance;
                if (net != null)
                {
                    var p = net.GetPeer(data.m_senderPeerID);
                    if (p != null) name = RkBridgePlugin.Clean(p.m_playerName, 24);
                }

                var pkg = new ZPackage(data.m_parameters.GetArray());
                string kind = isSay ? "say" : "global";
                string text;
                if (isSay)
                {
                    // Talker.RPC_Say(long sender, int ctype, UserInfo user, string text)
                    int ctype = pkg.ReadInt();
                    var ui = new UserInfo(); ui.Deserialize(ref pkg);
                    text = pkg.ReadString();
                    kind = TalkerKind(ctype);
                    if (name == "-") name = RkBridgePlugin.Clean(ui.Name, 24);
                }
                else
                {
                    // Chat.RPC_ChatMessage(long sender, Vector3 position, int type,
                    //                      UserInfo userInfo, string text)
                    pkg.ReadVector3();
                    int ctype = pkg.ReadInt();
                    var ui = new UserInfo(); ui.Deserialize(ref pkg);
                    text = pkg.ReadString();
                    kind = TalkerKind(ctype);
                    if (name == "-") name = RkBridgePlugin.Clean(ui.Name, 24);
                    // Our own broadcast comes back through here. Do not report it
                    // as somebody talking.
                    if (ui.Name == "SERVER") return;
                }
                // text= LAST, on purpose: a message can contain spaces and '='.
                RkBridgePlugin.Emit("chat name=" + name + " kind=" + kind
                                    + " text=" + RkBridgePlugin.Clean(text, 300));
            }
            catch (Exception e)
            {
                // Say it once rather than every message: a parse that is wrong is
                // wrong for every line, and a flood would bury the rest.
                if (!_warned) { _warned = true; RkBridgePlugin.Log.LogWarning("RkBridge chat hook (reported once): " + e.Message); }
            }
        }
        private static bool _warned;

        private static string TalkerKind(int t)
        {
            switch (t)
            {
                case (int)Talker.Type.Whisper: return "whisper";
                case (int)Talker.Type.Normal: return "say";
                case (int)Talker.Type.Shout: return "shout";
                case (int)Talker.Type.Ping: return "ping";
                default: return "t" + t;
            }
        }
    }
}
