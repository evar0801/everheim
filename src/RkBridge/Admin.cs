// RkBridge の管理者用の命令（2026-11-18）。
//
// 作者の言葉:「task3.サーバー一覧映ったり、オンラインの人を取得したり、元のリポジトリのEverheimに
//               作成したコマンドや管理者用のあれこれと連結してほしい。」
//
// respawnkeeper のパネルのコンソールから打った1行が console-in\*.txt になり、ここで動く。
// どの命令も結果を必ず1行（cmd-ok / cmd-fail）で吐く。黙って何も起きない、を作らない。
//
// ---------------------------------------------------------------------------
// なぜバニラのコンソール命令をそのまま呼ばないのか
// ---------------------------------------------------------------------------
// Terminal.TryRunCommand はインスタンスのメソッドで、結果を Terminal の画面（UI）へ書く。
// 専用サーバーには画面が無く、Everheim の命令もほとんどが Player.m_localPlayer
// （= 打った人の足もと）を前提にしている。サーバーにはその「自分」がいない。
// なので、バニラの命令が中で呼んでいる API（逆コンパイルで確かめた）を直接呼び、
// 場所が要る命令は「どのプレイヤーの足もとか」を引数で受ける。
//
// ---------------------------------------------------------------------------
// Everheim とのつなぎ方
// ---------------------------------------------------------------------------
// RkBridge は Everheim.dll を参照しない（別 dll にした理由は RkBridge.csproj の冒頭）。
// つなぐのは2通りで、どちらも Everheim が無ければ cmd-fail why=everheim-missing を吐く。
//   1. Everheim が登録したルーテッド RPC を、サーバー自身へ投げる（setskill・吹雪を止める・襲撃を止める）。
//      サーバー自身からの RPC は Everheim 側の「管理者か」の確かめを通る（送り手 = サーバーの UID）。
//   2. 送り手の UID が「誰に出すか」を兼ねる処理だけは、Everheim の静的メソッドを名前で呼ぶ
//      （ModerRaid.StartRaid はモデルを出す人を引数で取る。RPC で投げると出す人がサーバーになり、
//       サーバーにはプレイヤーがいないので何も出ない）。

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace RkBridge
{
    internal static class Admin
    {
        // help の1行と、respawnkeeper の例の表（commands.examples）を揃えるための一覧。
        internal static readonly string[] Verbs =
        {
            "say", "players", "help", "status", "ids", "save", "kick", "ban", "unban", "banned", "admins",
            "time", "sleep", "event", "stopevent", "raid", "raidend", "whiteout", "whiteoutend", "setskill",
        };

        private static void Ok(string kind, string body) => RkBridgePlugin.Emit("cmd-ok kind=" + kind + (string.IsNullOrEmpty(body) ? "" : " " + body));
        private static void Fail(string kind, string why) => RkBridgePlugin.Emit("cmd-fail kind=" + kind + " why=" + why);
        private static string C(string s, int max = 40) => RkBridgePlugin.Clean(s, max).Replace(' ', '_');

        /// <summary>知っている動詞なら実行して true。知らなければ false（呼び手が unknown-verb を吐く）。</summary>
        internal static bool Run(ZNet net, string verb, string rest)
        {
            switch (verb)
            {
                case "help": Ok("help", "verbs=" + string.Join("|", Verbs)); return true;
                case "status": Status(net); return true;
                case "ids": Ids(net); return true;
                case "save": Save(net); return true;
                case "kick": Kick(net, rest); return true;
                case "ban": Ban(net, rest); return true;
                case "unban": Unban(net, rest); return true;
                case "banned": ListOut("banned", net.Banned); return true;
                case "admins": ListOut("admins", AdminList(net)); return true;
                case "time": Time(); return true;
                case "sleep": Sleep(); return true;
                case "event": Event(net, rest); return true;
                case "stopevent": StopEvent(); return true;
                case "raid": Raid(net, rest); return true;
                case "raidend": SelfRpc("raidend", "Everheim_ModerRaidEnd"); return true;
                case "whiteout": Whiteout(net, rest); return true;
                case "whiteoutend": SelfRpc("whiteoutend", "Everheim_WhiteoutEnd"); return true;
                case "setskill": SetSkill(net, rest); return true;
                default: return false;
            }
        }

        // ------------------------------------------------------------- 見る
        // パネルの「サーバー一覧」に1行で載せられる今の様子。
        private static void Status(ZNet net)
        {
            var peers = net.GetConnectedPeers();
            var env = EnvMan.instance;
            var ev = RandEventSystem.instance != null ? RandEventSystem.instance.GetCurrentRandomEvent() : null;
            Ok("status", "world=" + C(net.GetWorldName())
                         + " n=" + peers.Count
                         + " day=" + (env != null ? env.GetDay().ToString(CultureInfo.InvariantCulture) : "-")
                         + " frac=" + (env != null ? env.GetDayFraction().ToString("0.00", CultureInfo.InvariantCulture) : "-")
                         + " event=" + (ev != null ? C(ev.m_name) : "-")
                         + " names=" + (peers.Count == 0 ? "-" : string.Join("|", peers.Select(p => C(p.m_playerName, 24)).OrderBy(x => x).ToArray())));
        }

        // kick / ban に渡せる ID（Steam ID 等）を名前と並べる。名前で ban できるのは相手が今いるときだけなので、
        // いない人を ban するにはこの ID が要る。
        private static void Ids(ZNet net)
        {
            var rows = net.GetConnectedPeers().Select(p => C(p.m_playerName, 24) + ":" + C(Host(p))).OrderBy(x => x).ToArray();
            Ok("ids", "n=" + rows.Length + " list=" + (rows.Length == 0 ? "-" : string.Join("|", rows)));
        }

        private static string Host(ZNetPeer p)
        {
            try { return p.m_socket != null ? p.m_socket.GetHostName() : "-"; } catch { return "-"; }
        }

        private static void ListOut(string kind, List<string> list)
        {
            if (list == null) { Fail(kind, "unreadable"); return; }
            var a = list.Where(s => !string.IsNullOrEmpty(s)).Select(s => C(s)).ToArray();
            Ok(kind, "n=" + a.Length + " list=" + (a.Length == 0 ? "-" : string.Join("|", a)));
        }

        private static List<string> AdminList(ZNet net)
        {
            var f = AccessTools.Field(typeof(ZNet), "m_adminList");
            var sl = f != null ? f.GetValue(net) as SyncedList : null;
            return sl != null ? sl.GetList() : null;
        }

        // ------------------------------------------------------------- 管理
        // 30分ごとの自動保存と同じ呼び方（ワールドと、つないでいる全員のキャラを保存し、保存の時計を戻す）。
        // 🔴 バニラの save 命令（SaveWorldAndPlayerProfiles → RPC_Save(null)）は専用サーバーから呼ぶと
        //    NullReference で落ちた（2026-11-19 複製で実測）。サーバーに無い自分のキャラ・画面へ触るため。
        //    保存そのものは別スレッドで走り、終わるとバニラの 'World save ... done' 行が出る。
        private static void Save(ZNet net)
        {
            net.Save(false, true, true);
            Ok("save", "world=" + C(net.GetWorldName()));
        }

        private static ZNetPeer FindPeer(ZNet net, string who)
        {
            if (string.IsNullOrEmpty(who)) return null;
            return net.GetConnectedPeers().FirstOrDefault(p => string.Equals(p.m_playerName, who, StringComparison.OrdinalIgnoreCase))
                   ?? net.GetConnectedPeers().FirstOrDefault(p => string.Equals(Host(p), who, StringComparison.OrdinalIgnoreCase));
        }

        private static void Kick(ZNet net, string who)
        {
            if (who.Length == 0) { Fail("kick", "need-name"); return; }
            var p = FindPeer(net, who);
            if (p == null) { Fail("kick", "not-online:" + C(who)); return; }
            net.Kick(Host(p));
            Ok("kick", "name=" + C(p.m_playerName, 24) + " id=" + C(Host(p)));
        }

        // 🔴 バニラの ban は名前を ID に直すのが「今いる人」のときだけ。いない人の名前で ban すると、
        //    名前がそのまま禁止の一覧に入り、ID では弾けない（接続時は名前でも照合するので無意味ではない）。
        //    どちらになったかを by= で言う。禁止の一覧に載った人は、バニラが5秒ごとに追い出す。
        private static void Ban(ZNet net, string who)
        {
            if (who.Length == 0) { Fail("ban", "need-name"); return; }
            var p = FindPeer(net, who);
            var key = p != null ? Host(p) : who;
            net.Ban(key);
            Ok("ban", "target=" + C(key) + " by=" + (p != null ? "id name=" + C(p.m_playerName, 24) : "as-given"));
        }

        private static void Unban(ZNet net, string who)
        {
            if (who.Length == 0) { Fail("unban", "need-id"); return; }
            bool was = net.Banned.Contains(who);
            net.Unban(who);
            if (!was) { Fail("unban", "not-in-list:" + C(who)); return; }
            Ok("unban", "target=" + C(who));
        }

        private static void Time()
        {
            var env = EnvMan.instance;
            if (env == null || ZNet.instance == null) { Fail("time", "no-envman"); return; }
            double t = ZNet.instance.GetTimeSeconds();
            Ok("time", "day=" + env.GetDay(t) + " frac=" + env.GetDayFraction().ToString("0.00", CultureInfo.InvariantCulture)
                       + " night=" + (EnvMan.IsNight() ? 1 : 0) + " sec=" + t.ToString("0", CultureInfo.InvariantCulture));
        }

        // バニラの sleep 命令と同じ（全員が寝たときに走る処理）。夜でなくても次の朝へ飛ぶ。
        private static void Sleep()
        {
            var env = EnvMan.instance;
            if (env == null) { Fail("sleep", "no-envman"); return; }
            if (env.IsTimeSkipping()) { Fail("sleep", "already-skipping"); return; }
            int day = env.GetDay();
            env.SkipToMorning();
            Ok("sleep", "from-day=" + day);
        }

        // ------------------------------------------------------------- 襲撃（バニラ）
        // event <名前> [プレイヤー名]。名前を省いた場所は「最初にいる人の足もと」。
        private static void Event(ZNet net, string rest)
        {
            var res = RandEventSystem.instance;
            if (res == null) { Fail("event", "no-randevent"); return; }
            var parts = rest.Split(new[] { ' ' }, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) { Fail("event", "need-name"); return; }
            string name = parts[0];
            if (!res.HaveEvent(name)) { Fail("event", "no-such-event:" + C(name)); return; }
            if (!At(net, parts.Length > 1 ? parts[1] : null, "event", out var p, out var pos)) return;
            res.SetRandomEventByName(name, pos);
            var cur = res.GetCurrentRandomEvent();
            Ok("event", "name=" + C(name) + " at=" + C(p.m_playerName, 24) + " started=" + (cur != null && cur.m_name == name ? 1 : 0));
        }

        private static void StopEvent()
        {
            var res = RandEventSystem.instance;
            if (res == null) { Fail("stopevent", "no-randevent"); return; }
            var cur = res.GetCurrentRandomEvent();
            res.ResetRandomEvent();
            Ok("stopevent", "was=" + (cur != null ? C(cur.m_name) : "-"));
        }

        // 誰の足もとか。名前が無ければ、いる人のうち名前順で最初の人。
        private static bool At(ZNet net, string who, string kind, out ZNetPeer peer, out Vector3 pos)
        {
            pos = Vector3.zero;
            peer = string.IsNullOrEmpty(who)
                ? net.GetConnectedPeers().OrderBy(x => x.m_playerName, StringComparer.OrdinalIgnoreCase).FirstOrDefault()
                : FindPeer(net, who.Trim());
            if (peer == null) { Fail(kind, string.IsNullOrEmpty(who) ? "nobody-online" : "not-online:" + C(who)); return false; }
            pos = peer.m_refPos;
            try
            {
                var zdo = ZDOMan.instance != null && !peer.m_characterID.IsNone() ? ZDOMan.instance.GetZDO(peer.m_characterID) : null;
                if (zdo != null) pos = zdo.GetPosition();
            }
            catch { }
            return true;
        }

        // ------------------------------------------------------------- Everheim
        private static bool HasRpc(string name)
        {
            var z = ZRoutedRpc.instance;
            if (z == null) return false;
            var f = AccessTools.Field(typeof(ZRoutedRpc), "m_functions");
            var d = f != null ? f.GetValue(z) as System.Collections.IDictionary : null;
            return d != null && d.Contains(name.GetStableHashCode());
        }

        private static void SelfRpc(string kind, string rpc, params object[] args)
        {
            if (!HasRpc(rpc)) { Fail(kind, "everheim-missing"); return; }
            ZRoutedRpc.instance.InvokeRoutedRPC(ZNet.GetUID(), rpc, args);
            Ok(kind, "rpc=" + rpc);
        }

        private static MethodInfo EverheimMethod(string type, string method)
        {
            var t = AccessTools.TypeByName("Everheim." + type);
            return t != null ? AccessTools.Method(t, method) : null;
        }

        // モデルの襲撃（everheim_moder_raid start と同じ処理）を、指名した人の足もとで。
        private static void Raid(ZNet net, string who)
        {
            var m = EverheimMethod("ModerRaid", "StartRaid");
            if (m == null) { Fail("raid", "everheim-missing"); return; }
            if (!At(net, who, "raid", out var p, out var pos)) return;
            m.Invoke(null, new object[] { pos, p.m_uid, "RkBridge" });
            Ok("raid", "at=" + C(p.m_playerName, 24));
        }

        // 山の吹雪（everheim_whiteout start と同じ処理）。別のイベントの最中なら始めない（Everheim の判断）。
        private static void Whiteout(ZNet net, string who)
        {
            var m = EverheimMethod("MountainWhiteout", "StartStorm");
            if (m == null) { Fail("whiteout", "everheim-missing"); return; }
            if (!At(net, who, "whiteout", out var p, out var pos)) return;
            var started = m.Invoke(null, new object[] { pos, "RkBridge" });
            if (started is bool b && !b) { Fail("whiteout", "refused-other-event-or-running"); return; }
            Ok("whiteout", "at=" + C(p.m_playerName, 24));
        }

        // setskill <スキル> <レベル> <プレイヤー名>。Everheim の everheim_setskill のサーバー側の受け口へ投げる。
        // 結果（相手の端末で書き換えた1行）は Everheim の [SetSkill] 行としてログに出る。
        private static void SetSkill(ZNet net, string rest)
        {
            var parts = rest.Split(new[] { ' ' }, 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) { Fail("setskill", "usage:skill_level_player"); return; }
            if (!float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float lv)) { Fail("setskill", "level-not-number"); return; }
            lv = Mathf.Clamp(lv, 0f, 100f);
            var p = FindPeer(net, parts[2].Trim());
            if (p == null) { Fail("setskill", "not-online:" + C(parts[2])); return; }
            const string rpc = "Everheim_SetSkillReq";
            if (!HasRpc(rpc)) { Fail("setskill", "everheim-missing"); return; }
            ZRoutedRpc.instance.InvokeRoutedRPC(ZNet.GetUID(), rpc, p.m_playerName, parts[0], lv);
            Ok("setskill", "name=" + C(p.m_playerName, 24) + " skill=" + C(parts[0]) + " level=" + lv.ToString("0.##", CultureInfo.InvariantCulture));
        }
    }
}
