using System;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// 装備セットを持ち物の画面のボタンで切り替える（2026-11-18）。
    ///
    /// 作者の言葉:「装備セットはUI内のボタンで変えられるようにしたい。」→ 見積もりの2案から「ボタンだけ足す」（ExtraSlots は取り込まない）。
    ///   ・ExtraSlots の装備欄（ExtraSlotsEquipmentPanel）の下に「1」「2」「3」（SetCount の数）。装備欄の子なので、装備欄をドラッグすると一緒に動く。
    ///     装備欄が無いとき（ExtraSlots を外したとき）は、持ち物の枠（InventoryGui.m_player）の下に置く。
    ///   ・押すとそのセットへ切り替える（セットごとに防具を持つ・EquipmentSets.cs）。最後に使ったセットはオレンジの文字、空のセットは薄い文字。
    ///   ・画面に読み方の説明文は置かない（数字だけ）。
    /// </summary>
    internal static class EquipmentSetButtons
    {
        private const string Root = "everheim_equipsets";
        private static GameObject _root;
        private static Transform _parent;
        private static Button[] _buttons = new Button[0];
        private static TMP_Text[] _texts = new TMP_Text[0];
        private static Outline[] _glows = new Outline[0];
        private static float _nextLook;
        private static bool? _hasExtraSlots;

        private static readonly Color Orange = new Color(1f, 0.6f, 0.05f, 1f);
        private static readonly Color Empty = new Color(0.53f, 0.53f, 0.53f, 1f);

        // 2026-11-19 作者「インベントリの下にある時と装備枠の下のある時の差は何？統一して。理想は装備枠の下だね。」
        // → 開いた最初の1回は ExtraSlots が装備欄をまだ作っておらず、持ち物の枠の下へ逃げていた。
        //   ExtraSlots が入っているときは装備欄ができるまで出さず、いつも装備欄の下に置く（持ち物の枠の下は ExtraSlots が無いときだけ）。
        private static Transform FindParent(InventoryGui g)
        {
            Transform p = Utils.FindChild(g.transform, "ExtraSlotsEquipmentPanel");
            if (p != null) return p;
            if (_hasExtraSlots == null) _hasExtraSlots = AccessTools.TypeByName("ExtraSlots.Slots") != null;
            return _hasExtraSlots.Value ? null : (g.m_player != null ? g.m_player.transform : null);
        }

        internal static void Ensure()
        {
            InventoryGui g = InventoryGui.instance;
            if (g == null || EquipmentSetsConfig.Enabled == null || !EquipmentSetsConfig.Enabled.Value) { if (_root != null) _root.SetActive(false); return; }
            int count = Mathf.Clamp(EquipmentSetsConfig.SetCount.Value, 1, EquipmentSetsConfig.MaxSets);
            bool settled = _root != null && _parent != null && _parent.name == "ExtraSlotsEquipmentPanel" && _buttons.Length == count;
            if (!settled)
            {
                // 装備欄を探すのは 0.25 秒に1回まで（持ち物の画面の子を全部たどるので）
                if (Time.unscaledTime < _nextLook && _root != null) { Refresh(); return; }
                _nextLook = Time.unscaledTime + 0.25f;
                Transform parent = FindParent(g);
                if (parent == null) { if (_root != null) _root.SetActive(false); return; }
                if (_root == null || _parent != parent || _buttons.Length != count) Build(parent, count);
            }
            if (!_root.activeSelf) _root.SetActive(true);
            Refresh();
        }

        private static void Build(Transform parent, int count)
        {
            if (_root != null) UnityEngine.Object.Destroy(_root);
            _parent = parent;
            _root = new GameObject(Root, typeof(RectTransform));
            _root.transform.SetParent(parent, false);
            var rt = (RectTransform)_root.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 0f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(0f, -6f);
            const float w = 44f, h = 32f, gap = 6f;
            rt.sizeDelta = new Vector2(count * (w + gap), h);
            _buttons = new Button[count];
            _texts = new TMP_Text[count];
            _glows = new Outline[count];
            for (int i = 0; i < count; i++)
            {
                int slot = i;
                Button b = SkillSystemUi.CloneButton(_root.transform, "set" + (i + 1), (i + 1).ToString(), w, h);
                if (b == null) break;
                SkillSystemUi.SetRect(b.gameObject, i * (w + gap), 0f, 0, 0);
                b.onClick.RemoveAllListeners();
                b.onClick.AddListener(() => Click(slot));
                _buttons[i] = b;
                _texts[i] = b.GetComponentInChildren<TMP_Text>(true);
                if (_texts[i] != null) _texts[i].richText = false;
                // 今の組のボタンは縁を橙に光らせる（2026-11-19 作者「今選んでいる装備セットの数字を光るようにしてほしい。」）
                Graphic g = b.targetGraphic != null ? b.targetGraphic : b.GetComponent<Image>();
                if (g != null)
                {
                    Outline o = g.gameObject.AddComponent<Outline>();
                    o.effectColor = new Color(1f, 0.62f, 0.1f, 0.95f);
                    o.effectDistance = new Vector2(2.5f, -2.5f);
                    o.useGraphicAlpha = false;
                    o.enabled = false;
                    _glows[i] = o;
                }
            }
        }

        private static void Click(int slot)
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            try
            {
                EquipmentSets.Switch(p, slot);
            }
            catch (Exception e) { FirstN.Log("equipset_btn", 3, "[Everheim/装備セット] ボタンで落ちた: " + e.Message); }
            // 押したボタンが「選ばれた」まま残ると、ボタンの色の切り替えで字の色が上書きされて見えるので外す
            try { UnityEngine.EventSystems.EventSystem.current?.SetSelectedGameObject(null); } catch (Exception) { }
            Refresh();
        }

        /// <summary>
        /// 字の色を毎フレーム塗る（2026-11-19 作者「装備スロットボタンを押したら数字から色の変化が消える」）。
        /// 前は開いたときと押したときにだけ、文字の中の色の指定で塗っていた。最後に使った組＝橙の字と橙に光る縁・空の組＝灰・ほか＝白。
        /// </summary>
        internal static void Refresh()
        {
            if (_root == null || !_root.activeInHierarchy) return;
            Player p = Player.m_localPlayer;
            int cur = EquipmentSets.Current(p);
            for (int i = 0; i < _texts.Length; i++)
            {
                TMP_Text t = _texts[i];
                if (t == null) continue;
                string n = (i + 1).ToString();
                if (t.text != n) t.text = n;
                Color c = i == cur ? Orange : EquipmentSets.Has(p, i) ? Color.white : Empty;
                if (t.color != c) t.color = c;
                if (i < _glows.Length && _glows[i] != null && _glows[i].enabled != (i == cur)) _glows[i].enabled = i == cur;
            }
        }
    }

    [HarmonyPatch(typeof(InventoryGui), "Show")]
    internal static class EquipmentSetButtonsShowPatch
    {
        [HarmonyPriority(Priority.Last)]   // ExtraSlots が装備欄を作った後に
        private static void Postfix()
        {
            try { EquipmentSetButtons.Ensure(); }
            catch (Exception e) { FirstN.Log("equipset_btn_show", 3, "[Everheim/装備セット] ボタンを置けなかった: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(InventoryGui), "Update")]
    internal static class EquipmentSetButtonsUpdatePatch
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            if (!InventoryGui.IsVisible()) return;
            try { EquipmentSetButtons.Ensure(); }
            catch (Exception e) { FirstN.Log("equipset_btn_update", 3, "[Everheim/装備セット] ボタンを更新できなかった: " + e.Message); }
        }
    }
}
