using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 106_Replace の寝る投票 — Azumatt-SleepSkip 1.3.0（Thunderstore で非推奨）の作り直し（2026-11-18）。
    ///
    /// 元の働き（逆コンパイルで確認）: サーバーの Game.EverybodyIsTryingToSleep を差し替える。
    ///   ・全員がベッドなら寝る。誰もいなければ寝ない。2人以上いるのにベッドが「必要な人数」（本番 2）未満なら寝ない。
    ///   ・揃ったら「待ち時間」（本番 15 秒）の残りを全員に出し、0 になったらベッドにいない人に「夜を飛ばすか」の窓を出す。
    ///     敵に気づかれている（30 m 以内）人は自動で「いいえ」。窓の自動の答え（各自・本番は聞く）。
    ///   ・（ベッド＋はい）÷（全員−棄権）が「割合」（本番 50%）以上で寝る。答えない人は「締め切り」（本番 45 秒）で棄権。
    ///     全員が「はい」でも届かないと分かったら打ち切る。「休み」（本番 0 秒）の間は次の投票をしない。
    ///   ・副作用: すべての確認窓（UnifiedPopup）の左右のボタンの位置を入れ替えていた。今の並びを変えないよう、同じことをする（切り替えあり）。
    /// こちら: 同じ数え方。通信の名前だけ Everheim_ を頭に付けた（元の mod と混ざらない）。
    /// 🔴 BedRules（TastyChickenLegs-BedRules・残す）は Game.UpdateSleeping を差し替え、その中で EverybodyIsTryingToSleep を呼ぶ。
    ///   こちらが触るのは EverybodyIsTryingToSleep だけなので、元の SleepSkip と同じ重なり方（重ならない）。
    /// 文言: 元の日本語訳は古い版のまま一部が英語に落ちていたので、短い日本語に書き直した。
    /// </summary>
    internal static class ReplaceSleepVoteConfig
    {
        private const string Section = "106_Replace.SleepVote";

        public enum AutoChoice { Ask, AlwaysAccept, AlwaysDecline }

        public static ConfigEntry<int> Ratio, PlayersNeeded, WarningTime, VoteTimeout, Cooldown;
        public static ConfigEntry<AutoChoice> Auto;
        public static ConfigEntry<bool> SwapButtons;
        public static ConfigEntry<bool> ChatVote;
        public static ConfigEntry<int> ChatSeconds;

        // 2026-11-21: ローダーの差し替え（Carry）で古い版の「済み」が引き継がれ、設定の値（引き継がない）が空のまま動いた。印は引き継がない。
        [NoCarry] private static bool _bound;
        [NoCarry] private static int _tries;

        // 2026-11-21: 箱の設定と同じく、途中で落ちても残りを空のままにしない（印は結び終えてから立てる・落ちたら書かずに結び直す）。
        internal static void Ensure()
        {
            if (_bound && Ratio == null) { _bound = false; _tries = 0; }
            if (_bound || Plugin.Cfg == null || _tries >= 3) return;
            _tries++;
            ConfigFile c = Plugin.Cfg;
            try { BindAll(c); _bound = true; return; }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Everheim/寝る投票] 設定を結ぶところで落ちた（ファイルに書かずに結び直す）: " + e);
                ClientErrors.Report("[Everheim/寝る投票] 設定を結ぶところで落ちた", e);
            }
            bool save = c.SaveOnConfigSet;
            try { c.SaveOnConfigSet = false; BindAll(c); _bound = true; }
            catch (Exception e2) { ClientErrors.Report("[Everheim/寝る投票] 書かずに結び直しても落ちた", e2); }
            finally { c.SaveOnConfigSet = save; }
        }

        private static void BindAll(ConfigFile c)
        {
            Ratio = c.Bind(Section, "PercentOfPlayers", 50, new ConfigDescription("寝るのに要る賛成の割合（%・SleepSkip の本番の値 50）。サーバーの値が効く。", new AcceptableValueRange<int>(1, 100)));
            PlayersNeeded = c.Bind(Section, "PlayersNeeded", 2, new ConfigDescription("投票を始めるのに要るベッドの人数（本番の値 2）。", new AcceptableValueRange<int>(1, 100)));
            WarningTime = c.Bind(Section, "WarningTime", 15, new ConfigDescription("窓を出すまでの秒（本番の値 15）。", new AcceptableValueRange<int>(1, 60)));
            VoteTimeout = c.Bind(Section, "VoteTimeout", 45, new ConfigDescription("答えない人を棄権にするまでの秒。0 で待ち続ける（本番の値 45）。", new AcceptableValueRange<int>(0, 120)));
            Cooldown = c.Bind(Section, "SleepCooldown", 0, new ConfigDescription("投票の後、次の投票までの秒。0 で無し（本番の値 0）。", new AcceptableValueRange<int>(0, 600)));
            Auto = c.Bind(Section, "PopupAutoChoice", AutoChoice.Ask, "窓の答え。Ask＝聞く／AlwaysAccept＝いつも、はい／AlwaysDecline＝いつも、いいえ（各自・本番の値 Ask）。");
            ChatVote = c.Bind(Section, "ChatVote", true, "1人がベッドに入ったらチャットで「寝る」「寝ない」の投票（2026-11-18 作者）。寝ない 0 票で、ベッド＋寝る が過半数なら寝る。false で上の窓の投票（SleepSkip の作り直し）。サーバーの値が効く。");
            ChatSeconds = c.Bind(Section, "ChatVoteSeconds", 10, new ConfigDescription("チャットの投票の受付の秒。", new AcceptableValueRange<int>(3, 60)));
            SwapButtons = c.Bind(Section, "SwapPopupButtons", true, "確認窓の左右のボタンの位置を入れ替える（SleepSkip が入っていた間の並び）。false でバニラの並び。");
        }
    }

    internal static class ReplaceSleepVote
    {
        internal const string OriginalGuid = "Azumatt.SleepSkip";
        internal static bool Active => Replace.On(Replace.SleepVote, OriginalGuid);

        // ---- サーバーの状態 ----
        private static readonly HashSet<long> Yes = new HashSet<long>(), No = new HashSet<long>(), PopupSent = new HashSet<long>();
        private static readonly HashSet<long> InBed = new HashSet<long>(), Current = new HashSet<long>();
        private static DateTime _voteStart = DateTime.MinValue, _lastDone = DateTime.MinValue, _lastCheck = DateTime.MinValue;
        private static bool _menusOpened;
        private static int _warnCounter;
        private static int[] _lastShown = new int[5];

        // ---- 各自の表示 ----
        private static int _dInBed, _dYes, _dNo, _dWaiting, _dTotal;
        private static bool _popupOpen;

        private static bool Ja => Localization.instance != null && Localization.instance.GetSelectedLanguage() == "Japanese";
        private static string Header => Ja ? "夜を飛ばす" : "Sleep Skip";

        private static void ResetState()
        {
            Yes.Clear(); No.Clear(); PopupSent.Clear();
            _voteStart = DateTime.MinValue; _lastCheck = DateTime.MinValue;
            _menusOpened = false; _warnCounter = 0;
            _dInBed = _dYes = _dNo = _dWaiting = _dTotal = 0;
        }

        private static void ResetIfActive()
        {
            if (_lastCheck == DateTime.MinValue && !_menusOpened) return;
            _lastShown = new int[5];
            ResetState();
            ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, "Everheim_SleepReset");
        }

        /// <summary>元の SleepSkip と同じ判定（サーバーで毎回呼ばれる）。</summary>
        internal static bool Decide()
        {
            if (ReplaceSleepVoteConfig.ChatVote.Value) return ChatDecide();
            List<ZDO> chars = ZNet.instance.GetAllCharacterZDOS();
            int total = chars.Count;
            if (total == 0) return false;
            DateTime now = DateTime.Now;
            InBed.Clear();
            foreach (ZDO z in chars)
                if (z.GetBool(ZDOVars.s_inBed)) InBed.Add(z.m_uid.UserID);
            int inBed = InBed.Count;
            if (inBed <= 0) { ResetIfActive(); return false; }
            if (inBed >= total) { ResetIfActive(); return true; }
            if (total > 1 && inBed < ReplaceSleepVoteConfig.PlayersNeeded.Value) { ResetIfActive(); return false; }
            int cd = ReplaceSleepVoteConfig.Cooldown.Value;
            if (cd > 0 && _lastDone != DateTime.MinValue && now < _lastDone.AddSeconds(cd)) return false;

            int warn = ReplaceSleepVoteConfig.WarningTime.Value;
            if (_lastCheck == DateTime.MinValue)
            {
                _lastCheck = now;
                _warnCounter = warn;
                SendToAll("Everheim_SleepWarn", _warnCounter);
                return false;
            }
            DateTime popupAt = _lastCheck.AddSeconds(warn);
            if (popupAt > now)
            {
                int left = (int)(popupAt - now).TotalSeconds;
                if (left != _warnCounter) { _warnCounter = left; SendToAll("Everheim_SleepWarn", _warnCounter); }
                return false;
            }

            Current.Clear();
            foreach (ZNetPeer p in ZNet.instance.GetPeers()) Current.Add(p.m_characterID.UserID);
            if (!ZNet.instance.IsDedicated()) Current.Add(ZNet.GetUID());
            Yes.IntersectWith(Current); No.IntersectWith(Current);
            Yes.ExceptWith(InBed); No.ExceptWith(InBed);
            int yes = Yes.Count, no = No.Count;
            int waiting = Math.Max(0, total - inBed - yes - no);
            int timeout = ReplaceSleepVoteConfig.VoteTimeout.Value;
            bool timedOut = timeout > 0 && _voteStart != DateTime.MinValue && now > _voteStart.AddSeconds(timeout);
            int abstain = timedOut ? waiting : 0;
            int voters = total - abstain;
            int agree = inBed + yes;
            int shownWaiting = timedOut ? 0 : waiting;
            int[] show = { inBed, yes, no, shownWaiting, total };
            bool differ = false;
            for (int i = 0; i < 5; i++) if (show[i] != _lastShown[i]) differ = true;
            if (differ)
            {
                _lastShown = show;
                SendToAll("Everheim_SleepDisplay", string.Join(",", Array.ConvertAll(show, x => x.ToString())));
            }
            if (!_menusOpened) { _voteStart = now; SendPopups(false); _menusOpened = true; }
            else SendPopups(true);

            int ratio = ReplaceSleepVoteConfig.Ratio.Value;
            float pct = voters > 0 ? agree * 100f / voters : 0f;
            if (pct >= ratio)
            {
                _lastDone = now;
                ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, "Everheim_SleepResult", true);
                ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, "Everheim_SleepReset");
                Plugin.Log.LogInfo("[Everheim/置き換え] 寝る投票: " + pct.ToString("0") + "% で成立（ベッド " + inBed + "・はい " + yes + "・いいえ " + no + "・全員 " + total + "）");
                return true;
            }
            int best = agree + (timedOut ? 0 : waiting);
            float bestPct = voters > 0 ? best * 100f / voters : 0f;
            if (bestPct < ratio)
            {
                _lastDone = now;
                ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, "SleepStop");
                ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, "Everheim_SleepResult", false);
                ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, "Everheim_SleepReset");
                Plugin.Log.LogInfo("[Everheim/置き換え] 寝る投票: 不成立（最大でも " + bestPct.ToString("0") + "%）");
            }
            return false;
        }

        private static void SendToAll(string rpc, object arg)
        {
            foreach (ZNetPeer p in ZNet.instance.GetPeers())
                ZRoutedRpc.instance.InvokeRoutedRPC(p.m_characterID.UserID, rpc, arg);
            if (!ZNet.instance.IsDedicated())
            {
                if (rpc == "Everheim_SleepWarn") OnWarn(0L, (int)arg);
                else OnDisplay(0L, (string)arg);
            }
        }

        private static void SendPopups(bool onlyNew)
        {
            foreach (ZNetPeer p in ZNet.instance.GetPeers())
            {
                long id = p.m_characterID.UserID;
                if (InBed.Contains(id)) continue;
                if (onlyNew && (PopupSent.Contains(id) || Yes.Contains(id) || No.Contains(id))) continue;
                ZRoutedRpc.instance.InvokeRoutedRPC(id, "Everheim_SleepAsk");
                PopupSent.Add(id);
            }
            if (!ZNet.instance.IsDedicated())
            {
                long me = ZNet.GetUID();
                if (InBed.Contains(me)) return;
                if (onlyNew && (PopupSent.Contains(me) || Yes.Contains(me) || No.Contains(me))) return;
                OnAsk(0L);
                PopupSent.Add(me);
            }
        }

        // ---- 通信の受け口 ----
        private static void OnVote(long sender, long voter, bool yes)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer()) return;
            if (yes) { Yes.Add(voter); No.Remove(voter); }
            else { No.Add(voter); Yes.Remove(voter); }
        }

        private static void OnWarn(long sender, int seconds)
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            MessageHud.MessageType where = seconds != ReplaceSleepVoteConfig.WarningTime.Value ? MessageHud.MessageType.TopLeft : MessageHud.MessageType.Center;
            p.Message(where, Ja ? seconds + " 秒後に投票" : "Sleep vote in " + seconds + "s");
        }

        private static void OnDisplay(long sender, string data)
        {
            string[] a = (data ?? "").Split(',');
            if (a.Length != 5) return;
            int.TryParse(a[0], out _dInBed); int.TryParse(a[1], out _dYes); int.TryParse(a[2], out _dNo);
            int.TryParse(a[3], out _dWaiting); int.TryParse(a[4], out _dTotal);
        }

        private static void OnResult(long sender, bool passed)
        {
            if (_popupOpen && UnifiedPopup.IsVisible()) UnifiedPopup.Pop();
            _popupOpen = false;
            Player p = Player.m_localPlayer;
            if (p != null) p.Message(MessageHud.MessageType.Center, passed ? (Ja ? "朝まで飛ばす" : "Skipping to morning.") : (Ja ? "賛成が足りない" : "Not enough players agreed."));
        }

        private static void OnReset(long sender)
        {
            ResetState();
        }

        private static void Vote(bool yes)
        {
            ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, "Everheim_SleepVote", ZNet.GetUID(), yes);
        }

        private static void OnAsk(long sender)
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            List<Character> near = new List<Character>();
            Character.GetCharactersInRange(p.transform.position, 30f, near);
            foreach (Character c in near)
            {
                MonsterAI ai = c != null ? c.GetComponent<MonsterAI>() : null;
                if (ai != null && ai.IsAlerted())
                {
                    p.Message(MessageHud.MessageType.Center, Ja ? "戦闘中なので、いいえ" : "In combat: declined");
                    Vote(false);
                    return;
                }
            }
            switch (ReplaceSleepVoteConfig.Auto.Value)
            {
                case ReplaceSleepVoteConfig.AutoChoice.AlwaysAccept: Vote(true); return;
                case ReplaceSleepVoteConfig.AutoChoice.AlwaysDecline: Vote(false); return;
            }
            _popupOpen = true;
            UnifiedPopup.Push(new YesNoPopup(Header, Body(),
                () => { _popupOpen = false; Vote(true); UnifiedPopup.Pop(); },
                () => { _popupOpen = false; Vote(false); UnifiedPopup.Pop(); }, false));
        }

        internal static string Body()
        {
            int agree = _dInBed + _dYes;
            int ratio = ReplaceSleepVoteConfig.Ratio.Value;
            return Ja
                ? agree + "/" + _dTotal + " 人（" + ratio + "% で成立）\n\nベッド " + _dInBed + "　はい " + _dYes + "　いいえ " + _dNo + "　待ち " + _dWaiting + "\n\n夜を飛ばしますか？"
                : agree + "/" + _dTotal + " want to sleep (" + ratio + "% needed)\n\nIn bed: " + _dInBed + "  |  Yes: " + _dYes + "  |  No: " + _dNo + "  |  Waiting: " + _dWaiting + "\n\nSkip the night?";
        }

        // ---- チャットの投票（2026-11-18 作者「一人が寝たら、チャットで寝る寝ない投票するようにしたい。
        //      寝ない0票かつ寝るの方が過半数を占めていたら睡眠を行えるようにしたい。投票受付時間は10秒で」） ----
        // サーバー: ベッドに1人入ったら始める。ベッドの人は「寝る」に数える。締め切りか全員が答えたら決める。「寝ない」が出たらすぐ打ち切る。
        //   同じ顔ぶれのベッドで不成立になったら、ベッドの顔ぶれが変わる（誰かが新しく入る）か全員が起きるまで次の投票をしない。
        private static DateTime _chatStart = DateTime.MinValue;
        private static string _chatFailedBeds;
        private static bool _chatPassed;
        private static readonly List<long> _bedSorted = new List<long>();

        private static bool ChatDecide()
        {
            List<ZDO> chars = ZNet.instance.GetAllCharacterZDOS();
            int total = chars.Count;
            if (total == 0) return false;
            InBed.Clear();
            foreach (ZDO z in chars)
                if (z.GetBool(ZDOVars.s_inBed)) InBed.Add(z.m_uid.UserID);
            int inBed = InBed.Count;
            if (inBed <= 0) { _chatPassed = false; _chatFailedBeds = null; ChatClose(); return false; }
            if (inBed >= total) { ChatClose(); return true; }
            if (_chatPassed) return true;
            _bedSorted.Clear(); _bedSorted.AddRange(InBed); _bedSorted.Sort();
            string beds = string.Join(",", _bedSorted);
            if (beds == _chatFailedBeds) return false;
            DateTime now = DateTime.Now;
            int secs = ReplaceSleepVoteConfig.ChatSeconds.Value;
            if (_chatStart == DateTime.MinValue)
            {
                _chatStart = now;
                Yes.Clear(); No.Clear();
                string who = string.Join("、", _bedSorted.ConvertAll(NameOf));
                Announce(who + (Ja ? " が寝ました。寝る / 寝ない（" + secs + "秒）" : " went to bed. Type 寝る (sleep) / 寝ない (stay) — " + secs + "s"), secs);
                Plugin.Log.LogInfo("[Everheim/置き換え] 寝る投票（チャット）を始めた: ベッド " + inBed + "・全員 " + total);
                return false;
            }
            Current.Clear();
            foreach (ZNetPeer p in ZNet.instance.GetPeers()) Current.Add(p.m_characterID.UserID);
            if (!ZNet.instance.IsDedicated()) Current.Add(ZNet.GetUID());
            Yes.IntersectWith(Current); No.IntersectWith(Current);
            Yes.ExceptWith(InBed); No.ExceptWith(InBed);
            int agree = inBed + Yes.Count, no = No.Count;
            bool done = no > 0 || agree + no >= total || now >= _chatStart.AddSeconds(secs);
            if (!done) return false;
            if (no == 0 && agree * 2 > total)
            {
                _chatPassed = true;
                Announce(Ja ? "朝まで飛ばす（寝る " + agree + "/" + total + "）" : "Skipping to morning (" + agree + "/" + total + ")", 0);
                Plugin.Log.LogInfo("[Everheim/置き換え] 寝る投票（チャット）: 成立 寝る " + agree + "/" + total);
                ChatClose();
                return true;
            }
            _chatFailedBeds = beds;
            string why = no > 0
                ? (Ja ? "寝ない " + string.Join("、", new List<long>(No).ConvertAll(NameOf)) : "Declined by " + string.Join(", ", new List<long>(No).ConvertAll(NameOf)))
                : (Ja ? "寝る " + agree + "/" + total + "（過半数に届かない）" : "Only " + agree + "/" + total);
            Announce(why, 0);
            Plugin.Log.LogInfo("[Everheim/置き換え] 寝る投票（チャット）: 不成立 寝る " + agree + "・寝ない " + no + "・全員 " + total);
            ChatClose();
            return false;
        }

        private static void ChatClose()
        {
            _chatStart = DateTime.MinValue;
            Yes.Clear(); No.Clear();
        }

        private static string NameOf(long uid)
        {
            foreach (ZNetPeer p in ZNet.instance.GetPeers())
                if (p.m_characterID.UserID == uid) return p.m_playerName;
            if (!ZNet.instance.IsDedicated() && uid == ZNet.GetUID() && Game.instance != null) return Game.instance.GetPlayerProfile().GetName();
            return "?";
        }

        /// <summary>全員のチャットに1行と、画面の真ん中に出す。open&gt;0 なら、その秒数の間チャットの「寝る」「寝ない」を拾う。</summary>
        private static void Announce(string text, int open)
        {
            ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, "Everheim_SleepChat", text, open);
        }

        private static float _chatOpenUntil = -1f;

        private static void OnChatAnnounce(long sender, string text, int open)
        {
            if (Chat.instance != null) Chat.instance.AddString("<color=yellow>" + text + "</color>");
            Player p = Player.m_localPlayer;
            if (p != null) p.Message(MessageHud.MessageType.Center, text);
            _chatOpenUntil = open > 0 ? Time.realtimeSinceStartup + open + 1f : -1f;
        }

        private static readonly FieldInfo FInput = AccessTools.Field(typeof(Terminal), "m_input");

        /// <summary>チャットに「寝る」「寝ない」と打ったら票にする（文はそのままチャットに流す）。</summary>
        [HarmonyPatch(typeof(Chat), "InputText")]
        public static class ReplaceSleepVote_Chat_InputText
        {
            private static void Prefix(Chat __instance)
            {
                try
                {
                    if (_chatOpenUntil < 0f || Time.realtimeSinceStartup > _chatOpenUntil) return;
                    object input = FInput?.GetValue(__instance);
                    string s = (input?.GetType().GetProperty("text")?.GetValue(input) as string ?? "").Trim().ToLowerInvariant();
                    bool? yes = null;
                    if (s == "寝る" || s == "ねる" || s == "y" || s == "yes") yes = true;
                    else if (s == "寝ない" || s == "ねない" || s == "n" || s == "no") yes = false;
                    if (yes == null) return;
                    Vote(yes.Value);
                }
                catch (Exception e) { FirstN.Log("replace.sleep.chat", 3, "[Everheim/置き換え] チャットの票で落ちた: " + e.Message); }
            }
        }

        // ---- 差し替え ----

        [HarmonyPatch(typeof(Game), "EverybodyIsTryingToSleep")]
        public static class ReplaceSleepVote_Game_EverybodyIsTryingToSleep
        {
            private static bool Prefix(ref bool __result)
            {
                if (!Active) return true;
                try
                {
                    ReplaceSleepVoteConfig.Ensure();
                    __result = Decide();
                    return false;
                }
                catch (Exception e)
                {
                    FirstN.Log("replace.sleep", 3, "[Everheim/置き換え] 寝る投票で落ちた（バニラに任せる）: " + e.Message);
                    return true;
                }
            }
        }

        [HarmonyPatch(typeof(Game), "Start")]
        public static class ReplaceSleepVote_Game_Start
        {
            private static void Postfix()
            {
                try
                {
                    if (!Active || ZRoutedRpc.instance == null) return;
                    ReplaceSleepVoteConfig.Ensure();
                    ResetState();
                    ZRoutedRpc.instance.Register<long, bool>("Everheim_SleepVote", OnVote);
                    ZRoutedRpc.instance.Register<int>("Everheim_SleepWarn", OnWarn);
                    ZRoutedRpc.instance.Register<string>("Everheim_SleepDisplay", OnDisplay);
                    ZRoutedRpc.instance.Register<bool>("Everheim_SleepResult", OnResult);
                    ZRoutedRpc.instance.Register("Everheim_SleepReset", OnReset);
                    ZRoutedRpc.instance.Register("Everheim_SleepAsk", OnAsk);
                    ZRoutedRpc.instance.Register<string, int>("Everheim_SleepChat", OnChatAnnounce);
                    _chatStart = DateTime.MinValue; _chatFailedBeds = null; _chatPassed = false; _chatOpenUntil = -1f;
                }
                catch (Exception e) { FirstN.Log("replace.sleep.rpc", 3, "[Everheim/置き換え] 寝る投票の通信の登録で落ちた: " + e.Message); }
            }
        }

        private static readonly FieldInfo FHeader = AccessTools.Field(typeof(UnifiedPopup), "headerText");
        private static readonly FieldInfo FBody = AccessTools.Field(typeof(UnifiedPopup), "bodyText");
        private static readonly FieldInfo FInstance = AccessTools.Field(typeof(UnifiedPopup), "instance");
        private static readonly FieldInfo FLeft = AccessTools.Field(typeof(UnifiedPopup), "buttonLeft");
        private static readonly FieldInfo FRight = AccessTools.Field(typeof(UnifiedPopup), "buttonRight");

        /// <summary>窓が出ている間、数を書き直し、カーソルを出す（元と同じ）。</summary>
        [HarmonyPatch(typeof(UnifiedPopup), nameof(UnifiedPopup.IsVisible))]
        public static class ReplaceSleepVote_UnifiedPopup_IsVisible
        {
            private static void Postfix(bool __result)
            {
                if (!__result || !_popupOpen) return;
                try
                {
                    UnifiedPopup inst = FInstance?.GetValue(null) as UnifiedPopup;
                    TMP_Text head = inst != null ? FHeader?.GetValue(inst) as TMP_Text : null;
                    if (head == null || head.text != Header) return;
                    if (FBody?.GetValue(inst) is TMP_Text body) body.text = Body();
                    Cursor.lockState = CursorLockMode.None;
                    Cursor.visible = true;
                }
                catch { }
            }
        }

        /// <summary>確認窓の左右のボタンの位置を入れ替える（SleepSkip が入っていた間の並びを保つ）。</summary>
        [HarmonyPatch(typeof(UnifiedPopup), "Awake")]
        public static class ReplaceSleepVote_UnifiedPopup_Awake
        {
            private static void Postfix(UnifiedPopup __instance)
            {
                try
                {
                    if (!Active) return;
                    ReplaceSleepVoteConfig.Ensure();
                    if (!ReplaceSleepVoteConfig.SwapButtons.Value) return;
                    RectTransform r = (FRight?.GetValue(__instance) as Component)?.GetComponent<RectTransform>();
                    RectTransform l = (FLeft?.GetValue(__instance) as Component)?.GetComponent<RectTransform>();
                    if (r == null || l == null) return;
                    Vector2 lp = l.anchoredPosition, rp = r.anchoredPosition;
                    r.anchoredPosition = lp;
                    l.anchoredPosition = rp;
                }
                catch (Exception e) { FirstN.Log("replace.sleep.swap", 2, "[Everheim/置き換え] 確認窓のボタンの入れ替えで落ちた: " + e.Message); }
            }
        }
    }
}
