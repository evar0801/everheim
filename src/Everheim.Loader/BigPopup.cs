using HarmonyLib;
using TMPro;
using UnityEngine;

namespace Everheim.Loader
{
    /// <summary>
    /// 更新の窓を大きくする（2026-11-27 作者「Everheimの更新情報UIが小さすぎる！めっちゃ大きくしておいて。具体的には画面の8割埋めるくらい。UIはサイズ大きくしすぎないようにね。」）。
    /// バニラの UnifiedPopup（Popup 400×300・本文は高さ 140 の枠に自動で縮めて収める）を、Everheim の更新を見せている間だけ
    /// 画面の縦横 8 割に広げ、本文を窓いっぱい（左上から）に置く。文字は最大 26（バニラの本文は 22）に抑える。
    /// 窓はほかの知らせと共有なので、閉じたら元の大きさへ戻す。
    /// </summary>
    internal static class BigPopup
    {
        private static bool _on;
        private static RectTransform _panel, _body;
        private static TextMeshProUGUI _text;
        private static Vector2 _pMin, _pMax, _pOffMin, _pOffMax, _bMin, _bMax, _bOffMin, _bOffMax;
        private static float _fMin, _fMax;
        private static bool _auto;
        private static TextAlignmentOptions _align;

        /// <summary>UnifiedPopup.Push の直後に呼ぶ。</summary>
        internal static void Apply()
        {
            var inst = Traverse.Create(typeof(UnifiedPopup)).Field("instance").GetValue<UnifiedPopup>();
            TextMeshProUGUI text = inst != null ? Traverse.Create(inst).Field("bodyText").GetValue<TextMeshProUGUI>() : null;
            if (text == null) return;
            if (_on)
            {
                if (_text == text) return;   // 同じ窓をもう広げてある
                // 前に広げた窓が、OK を押されないまま場面の切り替えで消えた（メニューで出た更新の窓を閉じずにワールドへ入った等）。
                // 印だけが残ると、この起動のあいだ窓が広がらない（2026-11-27 の E2E 2回目の bear_popup_fix で 0.21×0.28 のまま）。
                // 残っていれば元へ戻し（消えた物は Unity の null で飛ばす）、いまの窓でやり直す
                Restore();
            }
            _text = text;
            _body = _text.rectTransform;
            _panel = _body.parent as RectTransform;
            if (_panel == null) return;
            _pMin = _panel.anchorMin; _pMax = _panel.anchorMax; _pOffMin = _panel.offsetMin; _pOffMax = _panel.offsetMax;
            _bMin = _body.anchorMin; _bMax = _body.anchorMax; _bOffMin = _body.offsetMin; _bOffMax = _body.offsetMax;
            _fMin = _text.fontSizeMin; _fMax = _text.fontSizeMax; _auto = _text.enableAutoSizing; _align = _text.alignment;

            _panel.anchorMin = new Vector2(0.1f, 0.1f);
            _panel.anchorMax = new Vector2(0.9f, 0.9f);
            _panel.offsetMin = Vector2.zero;
            _panel.offsetMax = Vector2.zero;
            _body.anchorMin = Vector2.zero;
            _body.anchorMax = Vector2.one;
            _body.offsetMin = new Vector2(40f, 80f);    // 下はボタンの上まで
            _body.offsetMax = new Vector2(-40f, -90f);  // 上は見出しの下まで
            _text.enableAutoSizing = true;
            _text.fontSizeMin = 14f;
            _text.fontSizeMax = 26f;
            _text.alignment = TextAlignmentOptions.TopLeft;
            _on = true;
        }

        internal static void Restore()
        {
            if (!_on) return;
            _on = false;
            if (_panel != null) { _panel.anchorMin = _pMin; _panel.anchorMax = _pMax; _panel.offsetMin = _pOffMin; _panel.offsetMax = _pOffMax; }
            if (_body != null) { _body.anchorMin = _bMin; _body.anchorMax = _bMax; _body.offsetMin = _bOffMin; _body.offsetMax = _bOffMax; }
            if (_text != null) { _text.fontSizeMin = _fMin; _text.fontSizeMax = _fMax; _text.enableAutoSizing = _auto; _text.alignment = _align; }
        }

        /// <summary>「OK」で呼ぶ: 元へ戻してから閉じる。</summary>
        internal static void Close()
        {
            try { Restore(); } catch (System.Exception) { }
            UnifiedPopup.Pop();
        }
    }
}
