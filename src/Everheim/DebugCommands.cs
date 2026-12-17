using System;
using System.Collections.Generic;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 打ったコマンドを、通ったか・なぜ通らなかったかと一緒にログへ残し、通らないときは窓に短く知らせる（2026-11-22）。
    ///
    /// 作者の言葉:「プレイヤーにレベルを渡すデバッグコマンドや指定のモブを出すといったコマンド系が一切使えていなかった」
    ///
    /// 突き止めたこと（バニラ 1.0.21 を逆コンパイル・docs/runbook/デバッグコマンド.md §なぜ使えなかったか）:
    ///   ① Terminal.IsCheatsEnabled() は「m_cheat かつ ZNet.IsServer()」。専用サーバーにつないだ端末では、devcommands を打っても偽のまま。
    ///      spawn・raiseskill・god・fly などチートの印のコマンドは全部「'spawn' is not valid in the current context.」で止まる。
    ///      （raiseskill は onlyServer、spawn は onlyAdmin＝OnlyServer も付いている）
    ///   ② チャット（Chat.isAllowedCommand）はチートの印のコマンドを全部断る。しかもチャットは TryRunCommand を silentFail で呼ぶので、
    ///      知らないコマンドは何も出ず、チートのコマンドは「confirmcheats を打て」という筋違いの一行だけが出る。
    ///   ③ Server_devcommands（両側に入っている）は ①を外すが、それは「サーバーが管理者と認めて m_cheat を入れた」後だけ。
    ///      入ったときに自動で入れる設定（Automatic devcommands = true）なので、手引きどおり devcommands を打つと逆に切れる。
    ///      その知らせは F5 の窓に出るだけで、ログに残らない（どれが起きたかを後から確かめられなかった）。
    /// ここで足すこと:
    ///   ・打ったコマンドを全部ログへ（[Cmd] 窓|チャット・本文・結果）。話す（say・s・w）と emote は中身を残さない。
    ///   ・通らないとき、窓に日本語で1行（devcommands が切れている／チャットでは使えない／知らないコマンド）。
    ///   ・日本語名で打った品・生き物・スキルを内部名に直してから送る（/ev give 鉄の剣 → /ev give SwordIron）。
    /// </summary>
    internal static class DebugCommands
    {
        internal const string Tag = "[Cmd]";

        private static readonly HashSet<string> Talk = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "say", "s", "w", "shout", "whisper" };

        /// <summary>null なら通る。通らないなら、その理由（日本語・短く）。</summary>
        internal static string WhyNot(Terminal t, Terminal.ConsoleCommand c)
        {
            if (c.IsValid(t)) return null;
            ZNet z = ZNet.instance;
            if (c.RemoteCommand && z != null && !z.IsServer()) return null;   // サーバーへ送られる
            bool chat = t is Chat;
            if (chat && c.IsCheat) return "チャットでは使えない（F5 の窓か /ev）";
            if (c.IsCheat && !t.IsCheatsEnabled()) return "devcommands が切れている（/ev なら使える）";
            if (c.OnlyServer && (z == null || !z.IsServer())) return "サーバーの上でしか動かない（/ev なら使える）";
            if (c.IsNetwork && z == null) return "ワールドの中でだけ使える";
            return "この場では使えない";
        }

        internal static void Before(Terminal t, ref string text)
        {
            if (t == null || string.IsNullOrEmpty(text)) return;
            string where = t is Chat ? "チャット" : t is Console ? "窓" : t.GetType().Name;
            string[] w = text.Split(' ');
            string name = w[0].ToLowerInvariant();
            if (Talk.Contains(name)) return;
            Dictionary<string, Terminal.ConsoleCommand> all = ChatComplete.Commands();
            if (all == null) return;
            if (!all.TryGetValue(name, out Terminal.ConsoleCommand c) || c == null)
            {
                Plugin.Log.LogInfo($"{Tag} {where}: {text} → 知らないコマンド");
                if (t is Chat) t.AddString("知らないコマンド: " + w[0]);   // チャットはバニラが何も出さない
                return;
            }
            string fixedText = ChatComplete.ResolveJapanese(t, text);
            if (fixedText != null)
            {
                Plugin.Log.LogInfo($"{Tag} {where}: 日本語名を内部名へ: {text} → {fixedText}");
                t.AddString("→ " + fixedText);
                text = fixedText;
            }
            string why = WhyNot(t, c);
            if (why == null)
            {
                Plugin.Log.LogInfo($"{Tag} {where}: {text} → 実行（m_cheat={Terminal.m_cheat}）");
                return;
            }
            Plugin.Log.LogInfo($"{Tag} {where}: {text} → 通らない: {why}（m_cheat={Terminal.m_cheat}・IsCheat={c.IsCheat}・OnlyServer={c.OnlyServer}・server={(ZNet.instance != null && ZNet.instance.IsServer())}）");
            t.AddString(why);
        }
    }

    [HarmonyPatch(typeof(Terminal), nameof(Terminal.TryRunCommand))]
    public static class DebugCommands_Terminal_TryRunCommand
    {
        private static void Prefix(Terminal __instance, ref string text, bool silentFail, bool skipAllowedCheck)
        {
            if (skipAllowedCheck) return;   // キーの割り当て（bind）から呼ばれたもの
            try { DebugCommands.Before(__instance, ref text); }
            catch (Exception e) { FirstN.Log("cmd_before", 3, $"{DebugCommands.Tag} 記録で落ちた: {e.Message}"); }
        }
    }

    /// <summary>devcommands を打った後の状態を残す（Server_devcommands は自動で入れるので、打つと切れることがある）。</summary>
    [HarmonyPatch(typeof(Terminal), nameof(Terminal.TryRunCommand))]
    public static class DebugCommands_Terminal_TryRunCommand_After
    {
        private static void Postfix(Terminal __instance, string text)
        {
            try
            {
                if (string.IsNullOrEmpty(text)) return;
                string name = text.Split(' ')[0].ToLowerInvariant();
                if (name != "devcommands") return;
                Plugin.Log.LogInfo($"{DebugCommands.Tag} devcommands の後: m_cheat={Terminal.m_cheat}・チート有効={__instance.IsCheatsEnabled()}");
            }
            catch (Exception e) { FirstN.Log("cmd_after", 3, $"{DebugCommands.Tag} 後の記録で落ちた: {e.Message}"); }
        }
    }
}
