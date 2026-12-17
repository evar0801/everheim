using System;
using System.Collections.Generic;
using System.Text;
using Everheim.MagicUI;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>Esc のメニューの「パッチノート」のボタンとページ（中身は PatchNotes.cs）。</summary>
    internal static class PatchNotesPage
    {
        public static readonly string UiLabTitle = "パッチノート（Esc のメニューから開く）";
        public static readonly string UiLabHost = "menu";

        private const string ButtonName = "everheim_patchnotes_button";
        private const string WindowName = "everheim_patchnotes";
        private const float W = 1040f, H = 780f, Pad = 28f, Top = 84f;
        private const string Mark = "#FFA31A";

        private static GameObject _button, _win;
        private static RectTransform _content;
        private static bool Ja() => MagicUiKit.Ja();

        internal static bool IsOpen => _win != null && _win.activeInHierarchy;

        internal static string Title(bool ja) => ja ? "パッチノート" : "Patch Notes";
        internal static string Label(int unread) => Title(Ja()) + (unread > 0 ? $" <color={Mark}>({unread})</color>" : "");

        /// <summary>「2026-11-30 07:19」→ 日本語は「2026年11月30日 07:19」。形が違えばそのまま。</summary>
        internal static string When(string s, bool ja)
        {
            if (!ja || s == null || s.Length != 16 || s[4] != '-' || s[7] != '-') return s ?? "";
            return $"{s.Substring(0, 4)}年{s.Substring(5, 2).TrimStart('0')}月{s.Substring(8, 2).TrimStart('0')}日 {s.Substring(11)}";
        }

        internal static string Body(PatchSection s)
        {
            var sb = new StringBuilder();
            foreach (string l in s.Lines)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("・<indent=1.1em>").Append(l.Replace("<", "<​")).Append("</indent>");   // 箇条の中の < を飾りの印にしない
            }
            return sb.ToString();
        }

        // ── ボタン ──

        internal static void OnMenuShow(Menu m)
        {
            Close();
            if (!PatchNotesConfig.On) { if (_button != null) _button.SetActive(false); return; }
            EnsureButton(m);
            UpdateButton();
            PatchNotes.Ask();
        }

        private static void EnsureButton(Menu m)
        {
            if (_button != null || m == null || m.m_settingsButton == null) return;
            Button src = m.m_settingsButton;
            GameObject go = UnityEngine.Object.Instantiate(src.gameObject, src.transform.parent);
            go.name = ButtonName;
            go.transform.SetSiblingIndex(src.transform.GetSiblingIndex() + 1);
            Button b = go.GetComponent<Button>();
            b.onClick = new Button.ButtonClickedEvent();   // 写した「設定を開く」を外す
            b.onClick.AddListener(Open);
            foreach (TMP_Text t in go.GetComponentsInChildren<TMP_Text>(true)) t.richText = true;
            _button = go;
        }

        private static void UpdateButton()
        {
            if (_button == null) return;
            bool show = PatchNotesConfig.On && PatchNotes.Sections.Count > 0;
            foreach (TMP_Text t in _button.GetComponentsInChildren<TMP_Text>(true)) t.text = Label(PatchNotes.UnreadMarks.Count);
            if (_button.activeSelf == show) return;
            _button.SetActive(show);
            if (Menu.instance != null && Menu.instance.menuEntriesParent != null) LayoutRebuilder.ForceRebuildLayoutImmediate(Menu.instance.menuEntriesParent);
            if (Menu.instance != null) Link(Menu.instance);
        }

        /// <summary>パッドの上下を、設定 → パッチノート → ログアウト につなぐ（本体の UpdateNavigation の後）。</summary>
        internal static void Link(Menu m)
        {
            if (_button == null || !_button.activeSelf || m.m_settingsButton == null || m.m_logoutButton == null) return;
            Button b = _button.GetComponent<Button>();
            Navigation up = m.m_settingsButton.navigation, dn = m.m_logoutButton.navigation;
            up.selectOnDown = b;
            dn.selectOnUp = b;
            m.m_settingsButton.navigation = up;
            m.m_logoutButton.navigation = dn;
            b.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnUp = m.m_settingsButton, selectOnDown = m.m_logoutButton };
        }

        internal static void OnData()
        {
            UpdateButton();
            if (IsOpen) Fill();
        }

        // ── ページ ──

        internal static void Open()
        {
            try
            {
                Build(Menu.instance);
                _win.SetActive(true);
                _win.transform.SetAsLastSibling();
                Fill();
            }
            catch (Exception e) { Plugin.Log.LogWarning(PatchNotes.Tag + "open: " + e); Close(); }
        }

        internal static void Close() { if (_win != null) _win.SetActive(false); }

        private static void Build(Menu m)
        {
            if (_win != null) return;
            Image bg = MagicUiKit.Img(WindowName, m.m_root, null, new Color(0f, 0f, 0f, 0.6f), true);   // 後ろのメニューを押させない
            _win = bg.gameObject;
            MagicUiKit.Fill(bg.rectTransform);
            Image frame = MagicUiKit.Img("frame", _win.transform, null, MagicUiKit.GoldDim, true);
            RectTransform f = MagicUiKit.PlaceC(frame.gameObject, _win.transform, 0f, 0f, W + 4f, H + 4f);
            Image ink = MagicUiKit.Img("ink", f, null, MagicUiKit.Ink, true);
            RectTransform i = MagicUiKit.PlaceC(ink.gameObject, f, 0f, 0f, W, H);

            TMP_Text title = MagicUiKit.Text("title", i, Title(Ja()), 34f, MagicUiKit.Gold, TextAlignmentOptions.Center);
            MagicUiKit.Place(title.gameObject, i, Pad, 16f, W - Pad * 2f, 52f);
            MagicUiKit.Line("line", i, Pad, Top - 8f, W - Pad * 2f, MagicUiKit.GoldDim);

            Image x = MagicUiKit.Img("close", i, null, new Color(0.14f, 0.12f, 0.1f), true);
            MagicUiKit.Place(x.gameObject, i, W - Pad - 40f, 20f, 40f, 40f);
            Button xb = x.gameObject.AddComponent<Button>();
            xb.targetGraphic = x;
            xb.onClick.AddListener(Close);
            TMP_Text xt = MagicUiKit.Text("x", x.transform, "X", 24f, MagicUiKit.TextMain, TextAlignmentOptions.Center);
            MagicUiKit.Fill(xt.rectTransform);

            _content = null;
            _win.SetActive(false);
        }

        private static void Fill()
        {
            Transform ink = _win.transform.Find("frame/ink");
            Transform old = ink.Find("view");
            if (old != null) { old.name = "view_old"; old.gameObject.SetActive(false); UnityEngine.Object.Destroy(old.gameObject); }
            _content = null;
            float w = W - Pad * 2f - 24f, y = 0f;
            HashSet<string> unread = PatchNotes.UnreadMarks;
            var made = new List<KeyValuePair<TMP_Text, float[]>>();
            foreach (PatchSection s in PatchNotes.Sections)
            {
                if (y > 0f) y += 22f;
                string head = When(s.When, Ja()) + (unread.Contains(s.Mark) ? $"  <color={Mark}>NEW</color>" : "");
                TMP_Text ht = MagicUiKit.Text("h_" + s.Version, ink, head, 26f, MagicUiKit.Gold, TextAlignmentOptions.TopLeft);
                made.Add(new KeyValuePair<TMP_Text, float[]>(ht, new[] { y, 40f }));
                y += 42f;
                TMP_Text bt = MagicUiKit.Text("b_" + s.Version, ink, Body(s), 22f, MagicUiKit.TextMain, TextAlignmentOptions.TopLeft);
                bt.enableWordWrapping = true;
                bt.lineSpacing = 12f;
                float h = Mathf.Ceil(bt.GetPreferredValues(bt.text, w, 0f).y) + 8f;
                made.Add(new KeyValuePair<TMP_Text, float[]>(bt, new[] { y, h }));
                y += h;
            }
            _content = SkillUiKit.Scroll(ink, "view", Pad, -Top, W - Pad * 2f, H - Top - Pad, y + 12f, 0f, null);
            if (_content == null) throw new Exception("scroll");
            ScrollRect sr = _content.GetComponentInParent<ScrollRect>();
            if (sr != null) sr.scrollSensitivity = 60f;
            foreach (KeyValuePair<TMP_Text, float[]> k in made)
                MagicUiKit.Place(k.Key.gameObject, _content, 4f, k.Value[0], w, k.Value[1]);
            if (PatchNotes.Sections.Count > 0 && !_preview)
            {
                PatchNotes.MarkSeen();
                UpdateButton();
            }
            FirstN.Log("pn_page", 10, $"{PatchNotes.Tag}PATCHNOTES_PAGE sections={PatchNotes.Sections.Count} height={y:0}");
        }

        /// <summary>メニューの Update の前。開いている間は Esc と B をページが受ける。返り値 false で本体を飛ばす。</summary>
        internal static bool MenuUpdate()
        {
            if (!IsOpen) return true;
            if (Game.instance != null && Game.instance.IsShuttingDown()) { Close(); return true; }
            if (ZInput.GetKeyDown(KeyCode.Escape) || ZInput.GetButtonDown("JoyButtonB")) { Close(); return false; }
            float stick = ZInput.GetJoyRightStickY();
            if (_content != null && Mathf.Abs(stick) > 0.2f)
            {
                RectTransform view = (RectTransform)_content.parent;
                Vector2 p = _content.anchoredPosition;
                p.y = Mathf.Clamp(p.y + stick * 900f * Time.unscaledDeltaTime, 0f, Mathf.Max(0f, _content.rect.height - view.rect.height));
                _content.anchoredPosition = p;
            }
            return false;
        }

        /// <summary>ui_lab の入口。file＝patch_notes.txt の写し、page=0 でメニューだけ。</summary>
        public static GameObject UiLabPreview(Menu m, string file = "", bool page = true)
        {
            string text = file != "" ? System.IO.File.ReadAllText(file)
                : "# 20261130-071910-d654c5e2\t2026-11-30 07:19\n- 巻物は1発1枚\n- 魔法は100回撃つと覚える\n# 20261129-190518-cfe23db0\t2026-11-29 19:05\n- 平地の砦の近くのゴミを消した\n";
            PatchNotes.Sections = PatchNotesCore.Parse(text);
            PatchNotes.UnreadMarks = PatchNotesCore.Unread(PatchNotes.Sections, null);
            m.m_root.gameObject.SetActive(true);
            m.m_menuDialog.gameObject.SetActive(true);
            EnsureButton(m);
            UpdateButton();
            if (page) { Build(m); _win.SetActive(true); FillPreview(); return _win; }
            return m.m_root.gameObject;
        }

        private static void FillPreview()
        {
            _preview = true;   // 試しの描画では、見た印のファイルを書かない
            try { Fill(); } finally { _preview = false; }
        }

        private static bool _preview;
    }

    // 通し試験（tools/e2e/patch_notes.txt）の命令: menu＝見本のパッチノートを受け取ってメニューを開く・open・close・hide＝メニューを閉じる
    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    internal static class PatchNotes_Terminal
    {
        private static void Postfix()
        {
            new Terminal.ConsoleCommand("everheim_patchnotes_test", "", a =>
            {
                try
                {
                    string sub = a.Length > 1 ? a[1] : "menu";
                    if (Menu.instance == null) return;
                    if (sub == "menu")
                    {
                        PatchNotes.Take("# 20261130-071910-d654c5e2\t2026-11-30 07:19\n- 巻物は1発1枚\n- 魔法は100回撃つと覚える\n# 20261129-190518-cfe23db0\t2026-11-29 19:05\n- 平地の砦の近くのゴミを消した\n");
                        Menu.instance.Show();
                    }
                    else if (sub == "open") PatchNotesPage.Open();
                    else if (sub == "close") PatchNotesPage.Close();
                    else Menu.instance.Hide();
                }
                catch (Exception e) { Plugin.Log.LogWarning(PatchNotes.Tag + "PATCHNOTES_TEST_NG " + e); }
            }, isCheat: true);
        }
    }

    [HarmonyPatch(typeof(Menu), "Show")]
    internal static class PatchNotes_Menu_Show
    {
        private static void Postfix(Menu __instance)
        {
            try { PatchNotesPage.OnMenuShow(__instance); }
            catch (Exception e) { FirstN.Log("pn_menu", 3, PatchNotes.Tag + "menu: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Menu), "UpdateNavigation")]
    internal static class PatchNotes_Menu_UpdateNavigation
    {
        private static void Postfix(Menu __instance)
        {
            try { PatchNotesPage.Link(__instance); }
            catch (Exception e) { FirstN.Log("pn_nav", 3, PatchNotes.Tag + "nav: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Menu), "Update")]
    internal static class PatchNotes_Menu_Update
    {
        private static bool Prefix()
        {
            try { return PatchNotesPage.MenuUpdate(); }
            catch (Exception e) { FirstN.Log("pn_esc", 3, PatchNotes.Tag + "esc: " + e.Message); PatchNotesPage.Close(); return true; }
        }
    }
}
