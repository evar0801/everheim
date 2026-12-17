using System;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Everheim
{
    /// <summary>
    /// 106_Replace の時計 — Azumatt-AzuClock 1.1.0（Thunderstore で非推奨）の作り直し（2026-11-18）。
    ///
    /// 本番の AzuClock.cfg で使っていたのは「ゲーム内の時刻だけ（hh:mm tt・金色・26 の太字）」で、
    ///   天気・風・日の出までの時間などの差し込み（{forecast} 等）は使っていなかった。だから時刻だけを作り直す。
    /// 元と同じにしたもの: Home で出し入れ（状態は残る）・ドラッグで動かす（位置は残る・画面の外へは出さない）・
    ///   持ち物・店・メニューを開いている間は隠す・地図では隠さない・HUD を隠したら隠す・0.25 秒ごとに書き直す・
    ///   字体は AveriaSerifLibre（ゲームの TextMeshPro の字体から名前で探す）。
    /// 違うところ: 元は IMGUI（OnGUI）で描いていた。Everheim は IMGUI を参照していない（csproj を変えない）ので、
    ///   HUD の根に TextMeshPro の文字を1つ足して描く。
    /// 位置: 本番は 917.6,0（画素）。人によって画面の幅が違うので、既定は同じ所の割合（1920 幅で 47.8%）にした。
    /// 🔴 画面に出すのは時刻だけ（説明の文を入れない＝2026-11-14 の決まり）。
    /// </summary>
    internal static class ReplaceClockConfig
    {
        private const string Section = "106_Replace.Clock";

        public static ConfigEntry<bool> Show, HideInMenus, HideWhenMapOpen;
        public static ConfigEntry<KeyboardShortcut> Key;
        public static ConfigEntry<string> Position, TimeFormat, Text, FontName;
        public static ConfigEntry<int> FontSize;

        // 2026-11-21: ローダーの差し替え（Carry）で古い版の「済み」が引き継がれ、設定の値（引き継がない）が空のまま動いた。印は引き継がない。
        [NoCarry] private static bool _bound;
        [NoCarry] private static int _tries;

        // 2026-11-21: 箱の設定と同じく、途中で落ちても残りを空のままにしない（印は結び終えてから立てる・落ちたら書かずに結び直す）。
        internal static void Ensure()
        {
            if (_bound && Show == null) { _bound = false; _tries = 0; }
            if (_bound || Plugin.Cfg == null || _tries >= 3) return;
            _tries++;
            ConfigFile c = Plugin.Cfg;
            try { BindAll(c); _bound = true; return; }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Everheim/時計] 設定を結ぶところで落ちた（ファイルに書かずに結び直す）: " + e);
                ClientErrors.Report("[Everheim/時計] 設定を結ぶところで落ちた", e);
            }
            bool save = c.SaveOnConfigSet;
            try { c.SaveOnConfigSet = false; BindAll(c); _bound = true; }
            catch (Exception e2) { ClientErrors.Report("[Everheim/時計] 書かずに結び直しても落ちた", e2); }
            finally { c.SaveOnConfigSet = save; }
        }

        private static void BindAll(ConfigFile c)
        {
            Show = c.Bind(Section, "Show", true, "時計を出すか（ClockKey で切り替わり、その状態が残る）。");
            Key = c.Bind(Section, "ClockKey", new KeyboardShortcut(KeyCode.Home), "時計を出し入れするキー（AzuClock の本番の値 Home）。");
            Position = c.Bind(Section, "Position", "47.8%,0%", "時計の位置（x,y）。画素か割合（%）。ドラッグで動かすとここに残る。");
            TimeFormat = c.Bind(Section, "TimeFormat", "hh:mm tt", "時刻の書式（.NET の日時の書式・AzuClock の本番の値）。");
            Text = c.Bind(Section, "Text", "<b><size=26><color=#FFD700>{0}</color></size></b>", "表示の形。{0} が時刻（AzuClock の本番の値）。");
            FontName = c.Bind(Section, "FontName", "AveriaSerifLibre-Bold", "ゲームの中の字体の名前（近い名前の TextMeshPro の字体を使う）。");
            FontSize = c.Bind(Section, "FontSize", 24, "字の大きさ（Text に size があればそちらが勝つ）。");
            HideInMenus = c.Bind(Section, "HideInMenus", true, "持ち物・店・メニューを開いている間は隠す。");
            HideWhenMapOpen = c.Bind(Section, "HideWhenMapOpen", false, "大きな地図を開いている間は隠す。");
        }
    }

    internal static class ReplaceClock
    {
        internal const string OriginalGuid = "Azumatt.AzuClock";

        internal static bool Active => Replace.On(Replace.Clock, OriginalGuid);

        internal static readonly AccessTools.FieldRef<EnvMan, float> FSmoothDay = AccessTools.FieldRefAccess<EnvMan, float>("m_smoothDayFraction");

        [HarmonyPatch(typeof(Hud), "Awake")]
        public static class ReplaceClock_Hud_Awake
        {
            private static void Postfix(Hud __instance)
            {
                try
                {
                    if (!Active || __instance == null) return;
                    ReplaceClockConfig.Ensure();
                    if (__instance.GetComponent<EverheimClock>() == null) __instance.gameObject.AddComponent<EverheimClock>();
                }
                catch (Exception e) { FirstN.Log("replace.clock", 3, "[Everheim/置き換え] 時計で落ちた: " + e.Message); }
            }
        }
    }

    /// <summary>HUD の根（m_rootObject）に TextMeshPro の文字を1つ足して時刻を出す。</summary>
    internal sealed class EverheimClock : MonoBehaviour
    {
        private TextMeshProUGUI _label;
        private RectTransform _rt, _parent;
        private Canvas _canvas;
        private float _timer;
        private string _text = "";
        private Vector2 _lastParentSize;

        private void Start()
        {
            try { Build(); }
            catch (Exception e) { FirstN.Log("replace.clock.b", 3, "[Everheim/置き換え] 時計を作れなかった: " + e.Message); }
        }

        private void Build()
        {
            Hud hud = GetComponent<Hud>();
            if (hud == null || hud.m_rootObject == null) return;
            _parent = hud.m_rootObject.GetComponent<RectTransform>();
            if (_parent == null) return;
            GameObject go = new GameObject("EverheimClock", typeof(RectTransform));
            go.transform.SetParent(_parent, false);
            _rt = go.GetComponent<RectTransform>();
            _rt.anchorMin = _rt.anchorMax = new Vector2(0f, 1f);
            _rt.pivot = new Vector2(0f, 1f);
            _label = go.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset font = FindFont(hud);
            if (font != null) _label.font = font;
            _label.richText = true;
            _label.enableWordWrapping = false;
            _label.alignment = TextAlignmentOptions.Center;
            _label.fontSize = ReplaceClockConfig.FontSize.Value;
            _label.color = Color.white;
            _label.raycastTarget = true;
            go.AddComponent<EverheimClockDrag>().Owner = this;
            _canvas = _parent.GetComponentInParent<Canvas>();
            Place();
            Plugin.Log.LogInfo("[Everheim/置き換え] 時計を出した（字体 " + (font != null ? font.name : "既定") + "・位置 " + ReplaceClockConfig.Position.Value + "）");
        }

        /// <summary>HUD の文字の中から名前の近い字体を探す。無ければ HUD の最初の文字の字体。</summary>
        private static TMP_FontAsset FindFont(Hud hud)
        {
            string want = Norm(ReplaceClockConfig.FontName.Value).Replace("bold", "");
            TMP_FontAsset first = null;
            foreach (TMP_Text t in hud.GetComponentsInChildren<TMP_Text>(true))
            {
                if (t == null || t.font == null) continue;
                if (first == null) first = t.font;
                if (want.Length > 0 && Norm(t.font.name).Contains(want)) return t.font;
            }
            return first;
        }

        private static string Norm(string s)
        {
            return (s ?? "").Replace("-", "").Replace("_", "").Replace(" ", "").ToLowerInvariant();
        }

        private static float Axis(string s, float size)
        {
            s = (s ?? "").Trim();
            if (s.EndsWith("%", StringComparison.Ordinal)
                && float.TryParse(s.Substring(0, s.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out float pct))
                return size * pct / 100f;
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float px) ? px : 0f;
        }

        private float Scale => _canvas != null && _canvas.scaleFactor > 0f ? _canvas.scaleFactor : 1f;

        /// <summary>設定の位置（画面の画素か割合・左上から）を HUD の座標へ。</summary>
        private void Place()
        {
            if (_rt == null) return;
            string[] p = (ReplaceClockConfig.Position.Value ?? "").Split(',');
            float x = p.Length >= 2 ? Axis(p[0], Screen.width) : 0f;
            float y = p.Length >= 2 ? Axis(p[1], Screen.height) : 0f;
            _rt.anchoredPosition = new Vector2(x, -y) / Scale;
            _lastParentSize = _parent.rect.size;
        }

        internal void Dragged(Vector2 deltaScreen)
        {
            if (_rt == null) return;
            _rt.anchoredPosition += deltaScreen / Scale;
            Clamp();
        }

        internal void DragEnded()
        {
            if (_rt == null) return;
            Vector2 a = _rt.anchoredPosition * Scale;
            ReplaceClockConfig.Position.Value = string.Format(CultureInfo.InvariantCulture, "{0:0.##}%,{1:0.##}%",
                a.x * 100f / Mathf.Max(1, Screen.width), -a.y * 100f / Mathf.Max(1, Screen.height));
        }

        private void Clamp()
        {
            Vector2 size = _rt.sizeDelta;
            Vector2 area = _parent.rect.size;
            Vector2 a = _rt.anchoredPosition;
            a.x = Mathf.Clamp(a.x, 0f, Mathf.Max(0f, area.x - size.x));
            a.y = Mathf.Clamp(a.y, -Mathf.Max(0f, area.y - size.y), 0f);
            _rt.anchoredPosition = a;
        }

        private void Update()
        {
            try
            {
                if (_label == null) return;
                if (!IgnoreKeys() && ReplaceClockConfig.Key.Value.IsDown())
                    ReplaceClockConfig.Show.Value = !ReplaceClockConfig.Show.Value;
                bool show = ReplaceClockConfig.Show.Value && Player.m_localPlayer != null && EnvMan.instance != null && ShouldDraw();
                if (_label.gameObject.activeSelf != show) _label.gameObject.SetActive(show);
                if (!show) return;
                if (_parent.rect.size != _lastParentSize) Place();
                _timer -= Time.unscaledDeltaTime;
                if (_timer > 0f) return;
                _timer = 0.25f;
                double minutes = ReplaceClock.FSmoothDay(EnvMan.instance) * 1440.0;
                DateTime t = DateTime.Today.AddHours((int)(minutes / 60.0) % 24).AddMinutes((int)(minutes % 60.0)).AddSeconds((int)(minutes * 60.0 % 60.0));
                string text = string.Format(CultureInfo.InvariantCulture, ReplaceClockConfig.Text.Value,
                    t.ToString(ReplaceClockConfig.TimeFormat.Value, CultureInfo.CurrentCulture));
                if (text == _text) return;
                _text = text;
                _label.text = text;
                _rt.sizeDelta = _label.GetPreferredValues(text) + new Vector2(4f, 2f);
                Clamp();
            }
            catch (Exception e) { FirstN.Log("replace.clock.u", 3, "[Everheim/置き換え] 時計の更新で落ちた: " + e.Message); }
        }

        private static bool IgnoreKeys()
        {
            if (ZNetScene.instance == null || Player.m_localPlayer == null || ZNet.instance == null) return true;
            return Minimap.IsOpen() || Console.IsVisible() || TextInput.IsVisible() || ZNet.instance.InPasswordDialog()
                || (Chat.instance != null && Chat.instance.HasFocus());
        }

        private static bool ShouldDraw()
        {
            if (Hud.instance == null || !Hud.instance.IsVisible()) return false;
            if (ReplaceClockConfig.HideWhenMapOpen.Value && Minimap.IsOpen()) return false;
            if (ReplaceClockConfig.HideInMenus.Value && (InventoryGui.IsVisible() || StoreGui.IsVisible() || Menu.IsVisible())) return false;
            return true;
        }
    }

    /// <summary>時計の文字に付いて、ドラッグを受ける（カーソルが出ているときだけ届く）。</summary>
    internal sealed class EverheimClockDrag : MonoBehaviour, IDragHandler, IEndDragHandler
    {
        internal EverheimClock Owner;

        public void OnDrag(PointerEventData e)
        {
            if (Owner != null) Owner.Dragged(e.delta);
        }

        public void OnEndDrag(PointerEventData e)
        {
            if (Owner != null) Owner.DragEnded();
        }
    }
}
