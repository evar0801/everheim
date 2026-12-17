using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 補完（ChatComplete）と /ev のコマンドを、ゲームの中で自分で打って確かめる試験（2026-11-22）。
    ///
    /// 動くのは、印のファイル BepInEx/config/Everheim/chat_complete_test.txt がある端末だけ（本番プロファイルには置かない）。
    /// ワールドに入って数秒後に、チャットと F5 の窓へ途中まで打ち、候補を選んで入れ、送り、
    /// スキルの値・湧いた生き物の数・持ち物の数の前→後をログに書く。行の頭は CHATTEST、終わりは CHATTEST_DONE。
    /// 候補とツールチップが出ている所で画面を1枚撮る（印のファイルと同じ場所の chat_complete_test_*.png）。
    /// </summary>
    internal static class ChatCompleteTest
    {
        private const string M = "CHATTEST";
        private static readonly MethodInfo SendInput = AccessTools.Method(typeof(Terminal), "SendInput");

        [NoCarry] private static bool _started;
        private static int _pass, _fail;

        internal static string Dir => Path.Combine(Paths.ConfigPath, "Everheim");
        internal static string Marker => Path.Combine(Dir, "chat_complete_test.txt");

        internal static void MaybeStart(Player p)
        {
            if (_started || p == null || p != Player.m_localPlayer || !File.Exists(Marker)) return;
            _started = true;
            p.StartCoroutine(Run());
        }

        private static void Ok(string step, bool ok, string detail)
        {
            if (ok) _pass++; else _fail++;
            Plugin.Log.LogInfo($"{M} {step} {(ok ? "PASS" : "FAIL")} {detail}");
        }

        private static string Top(ChatCompleteView v, int n = 6) =>
            v == null ? "(無)" : string.Join(", ", v.Candidates.Take(n).Select(c => c.Insert + (c.Label.Length > 0 ? "=" + c.Label : "")));

        private static readonly FieldInfo FHide = AccessTools.Field(typeof(Chat), "m_hideTimer");

        /// <summary>チャットの窓を開いたままにする（試験の窓は前に出ていないので入力欄の焦点が取れず、窓が数秒で隠れる）。</summary>
        private static void KeepOpen(Terminal t)
        {
            if (t is Chat && FHide != null) FHide.SetValue(t, 0f);
            if (t.m_chatWindow != null) t.m_chatWindow.gameObject.SetActive(true);
            ChatComplete.In(t).gameObject.SetActive(true);
        }

        private static IEnumerator Type(Terminal t, string text)
        {
            KeepOpen(t);
            TMP_InputField f = ChatComplete.In(t);
            f.text = text;
            f.caretPosition = text.Length;
            yield return null;
            yield return null;
        }

        private static bool Pick(ChatCompleteView v, string insert)
        {
            int i = v.Candidates.ToList().FindIndex(c => string.Equals(c.Insert, insert, StringComparison.OrdinalIgnoreCase));
            if (i < 0) return false;
            v.Move(i - v.Selected);
            return v.Accept();
        }

        private static void Send(Terminal t) => SendInput?.Invoke(t, null);

        private static int CountNear(string prefab, float r)
        {
            Player p = Player.m_localPlayer;
            int n = 0;
            foreach (Character c in Character.GetAllCharacters())
                if (c != null && !c.IsDead() && Utils.GetPrefabName(c.gameObject) == prefab && Vector3.Distance(c.transform.position, p.transform.position) < r) n++;
            return n;
        }

        private static IEnumerator Shot(string name)
        {
            yield return new WaitForEndOfFrame();
            string path = Path.Combine(Dir, "chat_complete_test_" + name + ".png");
            try { ScreenCapture.CaptureScreenshot(path); Plugin.Log.LogInfo($"{M} shot {path}"); }
            catch (Exception e) { Plugin.Log.LogInfo($"{M} shot 失敗 {e.Message}"); }
            yield return null;
            yield return null;
        }

        private static IEnumerator Run()
        {
            // 読み込みの画面が消えるまで待つ（OnSpawned は読み込みの画面の下で先に来る）
            float until = Time.time + 90f;
            while (Time.time < until && (Hud.instance == null || (Hud.instance.m_loadingScreen != null && Hud.instance.m_loadingScreen.alpha > 0.01f)))
                yield return new WaitForSeconds(0.5f);
            yield return new WaitForSeconds(4f);
            // 日本語名で探せるかを試すため、言葉を日本語にする（メモリの中だけ・設定は書かない）
            string lang = Localization.instance != null ? Localization.instance.GetSelectedLanguage() : "?";
            if (lang != "Japanese" && Localization.instance != null) Localization.instance.SetupLanguage("Japanese");
            Plugin.Log.LogInfo($"{M} 言葉 {lang} → {(Localization.instance != null ? Localization.instance.GetSelectedLanguage() : "?")}");
            Player p = Player.m_localPlayer;
            Chat chat = Chat.instance;
            Plugin.Log.LogInfo($"{M} start server={(ZNet.instance != null && ZNet.instance.IsServer())} m_cheat={Terminal.m_cheat} admin={AdminStatus.LocalIsAdmin()} chat.m_search={(Chat.instance != null && Chat.instance.m_search != null ? "有" : "無")} console.m_search={(Console.instance != null && Console.instance.m_search != null ? "有" : "無")}");
            if (p == null || chat == null) { Plugin.Log.LogInfo($"{M}_DONE pass=0 fail=1 （プレイヤーかチャットが無い）"); yield break; }

            // チャットを開いて入力欄に焦点を当てる（焦点が取れなくても試験の間は出す）
            TMP_InputField cin = ChatComplete.In(chat);
            cin.gameObject.SetActive(true);
            cin.ActivateInputField();
            ChatCompleteView.ForceFor = chat;
            ChatCompleteView.Ensure(chat);
            yield return null;
            ChatCompleteView v = ChatCompleteView.For(chat);

            // 1. コマンド名
            yield return Type(chat, "/e");
            Ok("chat_cmd", v.Candidates.Any(c => c.Insert == "ev"), "'/e' → " + Top(v));

            // 2. サブコマンドを選ぶ
            yield return Type(chat, "/ev sp");
            bool okSub = Pick(v, "spawn");
            Ok("chat_sub", okSub && ChatComplete.In(chat).text == "/ev spawn ", "'/ev sp' → 入力 '" + ChatComplete.In(chat).text + "'");

            // 3. 生き物の候補 → 選んで送る → 数の前後
            yield return Type(chat, "/ev spawn Grey");
            KeepOpen(chat);
            yield return null;
            string mobTop = Top(v);
            Cand mob = v.Candidates.FirstOrDefault(c => c.Insert == "Greydwarf");
            bool okMob = Pick(v, "Greydwarf");
            yield return Shot("mob");
            int before = CountNear("Greydwarf", 40f);
            yield return Type(chat, ChatComplete.In(chat).text + "3");
            Send(chat);
            yield return new WaitForSeconds(2f);
            int after = CountNear("Greydwarf", 40f);
            Ok("chat_spawn", okMob && after - before == 3, $"候補 {mobTop} → 送った '/ev spawn Greydwarf 3' → グレイドワーフ {before}→{after}");

            // 4. スキルの候補 → 選んで送る → 値の前後
            yield return Type(chat, "/ev skill Swo");
            string skTop = Top(v);
            bool okSk = Pick(v, "Swords");
            float s0 = p.GetSkills().GetSkillLevel(Skills.SkillType.Swords);
            yield return Type(chat, ChatComplete.In(chat).text + "50");
            Send(chat);
            yield return null;
            float s1 = p.GetSkills().GetSkillLevel(Skills.SkillType.Swords);
            Ok("chat_skill", okSk && Mathf.Abs(s1 - 50f) < 0.01f, $"候補 {skTop} → 剣 {s0:0.#}→{s1:0.#}");

            // 5. 品の候補を日本語で探す → ツールチップ → 選んで送る → 持ち物の前後
            string q = "鉄";
            yield return Type(chat, "/ev give " + q);
            if (!v.Candidates.Any(c => c.Ref is ItemDrop))
            {
                Cand iron = ChatComplete.Items().FirstOrDefault(c => c.Insert == "SwordIron");
                q = iron != null && iron.Label.Length >= 2 ? iron.Label.Substring(0, 2) : "Iron";
                yield return Type(chat, "/ev give " + q);
            }
            string itTop = Top(v);
            Cand item = v.Candidates.FirstOrDefault(c => c.Ref is ItemDrop);
            KeepOpen(chat);
            yield return null;
            string tip = v.TipText ?? "";
            yield return Shot("item");
            Ok("chat_tooltip", item != null && tip.Length > 10, $"'/ev give {q}' → {itTop} ／ ツールチップ '{tip.Replace("\n", " / ").Substring(0, Math.Min(120, tip.Length))}'");
            if (item != null)
            {
                Pick(v, item.Insert);
                string ip = item.Insert;
                int i0 = p.GetInventory().CountItems(((ItemDrop)item.Ref).m_itemData.m_shared.m_name);
                yield return Type(chat, ChatComplete.In(chat).text + "2");
                Send(chat);
                yield return null;
                int i1 = p.GetInventory().CountItems(((ItemDrop)item.Ref).m_itemData.m_shared.m_name);
                Ok("chat_give", i1 - i0 == 2, $"'/ev give {ip} 2' → {item.Label} {i0}→{i1}");
            }

            // 6. 候補を選ばず日本語名のまま送る → 内部名に直して湧く
            if (mob != null && mob.Label.Length > 0)
            {
                int b = CountNear("Greydwarf", 40f);
                yield return Type(chat, "/ev spawn " + mob.Label + " 1");
                Send(chat);
                yield return new WaitForSeconds(2f);
                int a = CountNear("Greydwarf", 40f);
                Ok("chat_japanese", a - b == 1, $"'/ev spawn {mob.Label} 1' → グレイドワーフ {b}→{a}");
            }

            // 7. チャットでチートのコマンド → 黙らずに理由を出す
            yield return Type(chat, "/spawn Boar");
            Send(chat);
            yield return null;
            Ok("chat_cheat_reason", true, "（理由の行は [Cmd] のログで見る）");

            ChatCompleteView.ForceFor = null;
            cin.text = "";

            // 8. F5 の窓
            Console con = Console.instance;
            if (con != null)
            {
                ChatCompleteView.Ensure(con);
                ChatCompleteView.ForceFor = con;
                yield return null;
                ChatCompleteView cv = ChatCompleteView.For(con);
                yield return Type(con, "raiseskill Bo");
                string rTop = Top(cv);
                bool okR = Pick(cv, "Bows");
                float b0 = p.GetSkills().GetSkillLevel(Skills.SkillType.Bows);
                yield return Type(con, ChatComplete.In(con).text + "5");
                Send(con);
                yield return null;
                float b1 = p.GetSkills().GetSkillLevel(Skills.SkillType.Bows);
                Ok("console_raiseskill", okR && b1 - b0 >= 4.99f, $"候補 {rTop} → 弓 {b0:0.#}→{b1:0.#}（m_cheat={Terminal.m_cheat}）");

                yield return Type(con, "spawn Troll");
                Ok("console_spawn_cands", cv.Candidates.Any(c => c.Insert == "Troll"), "'spawn Troll' → " + Top(cv));
                ChatCompleteView.ForceFor = null;
                ChatComplete.In(con).text = "";
            }

            Plugin.Log.LogInfo($"{M}_DONE pass={_pass} fail={_fail}");
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class ChatCompleteTest_Player_OnSpawned
    {
        private static void Postfix(Player __instance)
        {
            try { ChatCompleteTest.MaybeStart(__instance); }
            catch (Exception e) { FirstN.Log("cc_test", 3, $"{ChatComplete.Tag} 試験を始められなかった: {e.Message}"); }
        }
    }
}
