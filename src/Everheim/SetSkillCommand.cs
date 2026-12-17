using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 指定のスキルを指定のレベルにする管理者コマンド（2026-11-18）。
    ///
    /// 作者の言葉:「指定スキルを指定したレベルにするコマンドを用意してほしい」
    /// （同じ日に「死んだら短剣がゼロになったらしい」。下がったスキルを戻すのに使う）
    ///
    ///   everheim_setskill &lt;スキル&gt; &lt;レベル&gt;              … 自分
    ///   everheim_setskill &lt;スキル&gt; &lt;レベル&gt; &lt;プレイヤー名&gt; … 他の人（サーバーが管理者かを確かめてから届ける）
    ///
    /// スキルは英語名（Knives）・番号・画面の名前（短剣）のどれでもよい。
    /// devcommands は要らない。管理者（サーバーの adminlist に載った人・ホスト）だけが使える。
    /// </summary>
    internal static class SetSkillCommand
    {
        private const string Tag = "[SetSkill]";
        private const string RpcReq = "Everheim_SetSkillReq";
        private const string RpcDo = "Everheim_SetSkillDo";
        private const string RpcMsg = "Everheim_SetSkillMsg";

        private static readonly MethodInfo GetSkillM = AccessTools.Method(typeof(Skills), "GetSkill");

        internal static void Register()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.Register(RpcReq, new Action<long, string, string, float>(RPC_Req));
            ZRoutedRpc.instance.Register(RpcDo, new Action<long, string, float, string>(RPC_Do));
            ZRoutedRpc.instance.Register(RpcMsg, new Action<long, string>(RPC_Msg));
        }

        internal static void InstallCommand()
        {
            new Terminal.ConsoleCommand("everheim_setskill",
                "<スキル> <レベル> [プレイヤー名] 指定のスキルを指定のレベルにする（管理者だけ）。スキルは Knives・番号・短剣 のどれでもよい",
                Command, isCheat: false);
        }

        private static void Command(Terminal.ConsoleEventArgs args)
        {
            if (args.Length < 3)
            {
                args.Context.AddString("everheim_setskill <スキル> <レベル> [プレイヤー名]");
                return;
            }
            string skill = args[1];
            if (!float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float level))
            {
                args.Context.AddString($"レベルが数ではない: {args[2]}");
                return;
            }
            level = Mathf.Clamp(level, 0f, 100f);
            if (!AdminStatus.LocalIsAdmin())
            {
                args.Context.AddString("管理者だけが使える");
                return;
            }
            string target = args.Length > 3 ? string.Join(" ", args.Args.Skip(3)) : null;
            Player me = Player.m_localPlayer;
            if (string.IsNullOrEmpty(target) || (me != null && string.Equals(me.GetPlayerName(), target, StringComparison.OrdinalIgnoreCase)))
            {
                args.Context.AddString(Apply(skill, level, null));
                return;
            }
            ZNet z = ZNet.instance;
            ZNetPeer server = z != null ? z.GetServerPeer() : null;
            if (z == null || ZRoutedRpc.instance == null || (!z.IsServer() && server == null))
            {
                args.Context.AddString("サーバーにつながっていない");
                return;
            }
            long to = z.IsServer() ? ZDOMan.GetSessionID() : server.m_uid;
            ZRoutedRpc.instance.InvokeRoutedRPC(to, RpcReq, target, skill, level);
            args.Context.AddString($"{target} の {skill} を {Num(level)} にするよう頼んだ");
        }

        // サーバーで走る: 頼んだ人が管理者かを確かめ、相手へ届ける
        private static void RPC_Req(long sender, string target, string skill, float level)
        {
            try
            {
                ZNet z = ZNet.instance;
                if (z == null || !z.IsServer()) return;
                ZNetPeer from = z.GetPeer(sender);
                bool admin = sender == ZDOMan.GetSessionID()
                             || (from != null && from.m_socket != null && z.IsAdmin(from.m_socket.GetHostName()));
                if (!admin)
                {
                    Plugin.Log.LogWarning($"{Tag} 管理者ではない人から頼まれたので断った（{from?.m_playerName}）");
                    ZRoutedRpc.instance.InvokeRoutedRPC(sender, RpcMsg, "管理者ではないので断られた");
                    return;
                }
                ZNetPeer peer = z.GetPeerByPlayerName(target)
                                ?? z.GetPeers().FirstOrDefault(p => string.Equals(p.m_playerName, target, StringComparison.OrdinalIgnoreCase));
                if (peer == null)
                {
                    ZRoutedRpc.instance.InvokeRoutedRPC(sender, RpcMsg, $"{target} がサーバーにいない");
                    return;
                }
                string by = from?.m_playerName ?? "サーバー";
                Plugin.Log.LogInfo($"{Tag} {by} → {peer.m_playerName}: {skill} を {Num(level)} に");
                ZRoutedRpc.instance.InvokeRoutedRPC(peer.m_uid, RpcDo, skill, level, by);
            }
            catch (Exception e) { FirstN.Log("setskill_req", 3, $"{Tag} サーバー側で落ちた: {e.Message}"); }
        }

        // 相手の端末で走る
        private static void RPC_Do(long sender, string skill, float level, string by)
        {
            try
            {
                ZNet z = ZNet.instance;
                // サーバーから来たものだけを受ける
                if (z == null || (!z.IsServer() && (z.GetServerPeer() == null || z.GetServerPeer().m_uid != sender))) return;
                string msg = Apply(skill, level, by);
                if (ZRoutedRpc.instance != null) ZRoutedRpc.instance.InvokeRoutedRPC(sender, RpcMsg, msg);
            }
            catch (Exception e) { FirstN.Log("setskill_do", 3, $"{Tag} 受け取りで落ちた: {e.Message}"); }
        }

        private static void RPC_Msg(long sender, string msg)
        {
            Plugin.Log.LogInfo($"{Tag} {msg}");
            if (Console.instance != null) Console.instance.Print(msg);
            if (MessageHud.instance != null) MessageHud.instance.ShowMessage(MessageHud.MessageType.TopLeft, msg);
        }

        /// <summary>自分のスキルを書き換える。返り値は結果の1行。</summary>
        private static string Apply(string name, float level, string by)
        {
            Player p = Player.m_localPlayer;
            if (p == null) return "プレイヤーがいない";
            Skills skills = p.GetSkills();
            if (!Resolve(skills, name, out Skills.SkillType type)) return $"スキルが見つからない: {name}";
            if (!(GetSkillM?.Invoke(skills, new object[] { type }) is Skills.Skill s)) return $"スキルを作れなかった: {name}";
            float before = s.m_level;
            s.m_level = Mathf.Clamp(level, 0f, 100f);
            s.m_accumulator = 0f;
            string label = Label(type);
            string msg = $"{p.GetPlayerName()} の {label} {Num(before)} → {Num(s.m_level)}";
            Plugin.Log.LogInfo($"{Tag} {msg}{(by != null ? $"（{by} から）" : "")}");
            if (by != null && MessageHud.instance != null) MessageHud.instance.ShowMessage(MessageHud.MessageType.TopLeft, $"{label} {Num(s.m_level)}");
            return msg;
        }

        private static bool Resolve(Skills skills, string name, out Skills.SkillType type)
        {
            type = Skills.SkillType.None;
            string n = (name ?? "").Trim();
            if (n.Length == 0) return false;
            if (int.TryParse(n, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num))
            {
                type = (Skills.SkillType)num;
                return type != Skills.SkillType.None && type != Skills.SkillType.All;
            }
            if (Enum.TryParse(n, true, out Skills.SkillType e) && e != Skills.SkillType.None && e != Skills.SkillType.All)
            {
                type = e;
                return true;
            }
            // 画面の名前（短剣・mod のスキルの名前）で探す。持っているスキルと、定義のあるスキルの両方から
            foreach (Skills.SkillType t in Candidates(skills))
            {
                if (string.Equals(Label(t), n, StringComparison.OrdinalIgnoreCase) || string.Equals(t.ToString(), n, StringComparison.OrdinalIgnoreCase))
                {
                    type = t;
                    return true;
                }
            }
            return false;
        }

        private static System.Collections.Generic.IEnumerable<Skills.SkillType> Candidates(Skills skills)
        {
            var seen = new System.Collections.Generic.HashSet<Skills.SkillType>();
            foreach (Skills.Skill s in skills.GetSkillList())
                if (s?.m_info != null && seen.Add(s.m_info.m_skill)) yield return s.m_info.m_skill;
            if (skills.m_skills != null)
                foreach (Skills.SkillDef d in skills.m_skills)
                    if (d != null && seen.Add(d.m_skill)) yield return d.m_skill;
        }

        private static string Label(Skills.SkillType t)
        {
            string key = "$skill_" + t.ToString().ToLowerInvariant();
            string s = Localization.instance != null ? Localization.instance.Localize(key) : key;
            return string.IsNullOrEmpty(s) || s.StartsWith("[", StringComparison.Ordinal) ? t.ToString() : s;
        }

        private static string Num(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    }

    [HarmonyPatch(typeof(Game), "Start")]
    public static class SetSkillCommand_Game_Start
    {
        private static void Postfix()
        {
            try { SetSkillCommand.Register(); }
            catch (Exception e) { Plugin.Log.LogWarning($"[SetSkill] RPC の登録で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    public static class SetSkillCommand_InitTerminal
    {
        private static void Postfix()
        {
            try { SetSkillCommand.InstallCommand(); }
            catch (Exception e) { Plugin.Log.LogWarning($"[SetSkill] コマンドの登録で落ちた: {e.Message}"); }
        }
    }
}
