using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// 技の窓（SkillLoadout.cs）とスキル開放の窓（SkillUnlock.cs）が使う部品（2026-11-19）。
    /// 木の板・文字はバニラのスキル画面から実行中に写す。区画の暗い下地と検索の入力欄は Unity の部品から組む（画像の同梱なし）。
    /// </summary>
    internal static class SkillUiKit
    {
        internal static readonly Color Orange = new Color(1f, 0.64f, 0.1f);
        internal static readonly Color Dim = new Color(0.62f, 0.58f, 0.52f);
        internal static readonly Color Cell = new Color(0f, 0f, 0f, 0.28f);
        internal static readonly Color CellOn = new Color(0.55f, 0.32f, 0.05f, 0.45f);

        /// <summary>スキル画面の隣に、木の板を敷いた窓を作る（閉じた状態で返す）。</summary>
        internal static GameObject Window(SkillsDialog dlg, string root, float w, float h)
        {
            Image bg = SkillSystemUi.FindBackground(dlg);
            Transform parent = dlg.transform.parent != null ? dlg.transform.parent : dlg.transform;
            var win = new GameObject(root, typeof(RectTransform));
            win.transform.SetParent(parent, false);
            var wrt = (RectTransform)win.transform;
            wrt.anchorMin = wrt.anchorMax = new Vector2(0.5f, 0.5f);
            wrt.pivot = new Vector2(0.5f, 0.5f);
            wrt.anchoredPosition = Vector2.zero;
            wrt.sizeDelta = new Vector2(w, h);
            if (bg != null)
            {
                GameObject b = Object.Instantiate(bg.gameObject, win.transform);
                foreach (Transform ch in b.transform.Cast<Transform>().ToList()) Object.Destroy(ch.gameObject);
                var brt = (RectTransform)b.transform;
                brt.anchorMin = Vector2.zero; brt.anchorMax = Vector2.one; brt.offsetMin = Vector2.zero; brt.offsetMax = Vector2.zero;
                b.name = "bg";
            }
            win.SetActive(false);
            return win;
        }

        internal static RectTransform Area(Transform parent, string name, float x, float y, float w, float h)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            SkillSystemUi.SetRect(go, x, y, w, h);
            return (RectTransform)go.transform;
        }

        /// <summary>暗い下地の四角（区画・行・マス）。</summary>
        internal static Image Block(Transform parent, string name, float x, float y, float w, float h, Color c)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            SkillSystemUi.SetRect(go, x, y, w, h);
            Image img = go.GetComponent<Image>();
            img.color = c;
            img.raycastTarget = false;
            return img;
        }

        internal static TMP_Text Text(Transform parent, string name, string s, float x, float y, float w, float h, float size, TextAlignmentOptions align)
        {
            TMP_Text src = InventoryGui.instance?.m_skillsDialog?.m_totalSkillText;
            if (src == null) return null;
            GameObject go = Object.Instantiate(src.gameObject, parent);
            go.name = name;
            go.SetActive(true);   // 写し元（バニラの合計の文字）は 1.0 で隠されている
            SkillSystemUi.SetRect(go, x, y, w, h);
            TMP_Text t = go.GetComponent<TMP_Text>();
            t.text = s;
            t.enableAutoSizing = false;
            t.fontSize = size;
            t.enableWordWrapping = false;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.alignment = align;
            t.raycastTarget = false;
            UiFont.Apply(t, name == "title");
            // 日本語は予備の字体（NotoSans）で描かれ、行が英語より高い。枠が字の大きさの1.5倍より低いと、TextMeshPro が行ごと切り捨てて
            // 見出しが空になった（2026-11-23 日本語の通し試験: 「技」「パッシブ」「キー」「アクティブ」が消えていた）。枠を下へ伸ばす
            if (h > 0f && h < size * 1.5f) SkillSystemUi.SetRect(go, x, y, w, size * 1.5f);   // 写し元は他の mod がドット絵の Prstartk に替えている。本文は呪文帳と同じ AveriaSerif・題は Norsebold（UiFont.cs）
            return t;
        }

        internal static Image Icon(Transform parent, string name, Sprite s, float x, float y, float size)
        {
            if (s == null) return null;
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            SkillSystemUi.SetRect(go, x, y, size, size);
            Image img = go.GetComponent<Image>();
            img.sprite = s;
            img.preserveAspect = true;
            img.raycastTarget = false;
            return img;
        }

        /// <summary>ボタンの字を変える（色つき可）。</summary>
        internal static void Label(Button b, string s, float size = 0f)
        {
            if (b == null) return;
            TMP_Text t = b.GetComponentInChildren<TMP_Text>(true);
            if (t == null) return;
            t.text = s;
            if (size > 0f) t.fontSize = size;
        }

        internal static Button Btn(Transform parent, string name, string label, float x, float y, float w, float h, System.Action onClick, bool interactable = true)
        {
            Button b = SkillSystemUi.CloneButton(parent, name, label, w, h);
            if (b == null) return null;
            SkillSystemUi.SetRect(b.gameObject, x, y, 0, 0);
            b.interactable = interactable;
            UiFont.Apply(b.GetComponentInChildren<TMP_Text>(true));
            if (onClick != null) b.onClick.AddListener(() => onClick());
            return b;
        }

        /// <summary>
        /// 縦に送れる区画（ホイール・引っぱり・右端の細い棒）。返すのは中身を置く板で、x・y は板の左上から置く。
        /// 作り直しても位置を保てるよう、送った量（上からの px）を keep で受け取り onMove で返す。作れなければ null。
        /// </summary>
        internal static RectTransform Scroll(Transform parent, string name, float x, float y, float w, float h, float contentH, float keep, System.Action<float> onMove)
        {
            try
            {
                var view = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(RectMask2D));
                view.transform.SetParent(parent, false);
                SkillSystemUi.SetRect(view, x, y, w, h);
                Image hit = view.GetComponent<Image>();
                hit.color = new Color(0f, 0f, 0f, 0f);   // ホイールと引っぱりを受けるだけ
                hit.raycastTarget = true;

                var content = new GameObject("content", typeof(RectTransform));
                content.transform.SetParent(view.transform, false);
                var crt = (RectTransform)content.transform;
                crt.anchorMin = new Vector2(0f, 1f);
                crt.anchorMax = new Vector2(1f, 1f);
                crt.pivot = new Vector2(0f, 1f);
                crt.sizeDelta = new Vector2(0f, Mathf.Max(contentH, h));
                float max = Mathf.Max(0f, contentH - h);
                crt.anchoredPosition = new Vector2(0f, Mathf.Clamp(keep, 0f, max));

                ScrollRect sr = view.AddComponent<ScrollRect>();
                sr.viewport = (RectTransform)view.transform;
                sr.content = crt;
                sr.horizontal = false;
                sr.vertical = true;
                sr.movementType = ScrollRect.MovementType.Clamped;
                sr.inertia = false;
                sr.scrollSensitivity = 30f;

                if (max > 0f)
                {
                    var bar = new GameObject("bar", typeof(RectTransform), typeof(Image));
                    bar.transform.SetParent(view.transform, false);
                    SkillSystemUi.SetRect(bar, w - 8f, 0f, 6f, h);
                    bar.GetComponent<Image>().color = Cell;
                    var handle = new GameObject("handle", typeof(RectTransform), typeof(Image));
                    handle.transform.SetParent(bar.transform, false);
                    var hrt = (RectTransform)handle.transform;
                    hrt.offsetMin = Vector2.zero;
                    hrt.offsetMax = Vector2.zero;
                    Image himg = handle.GetComponent<Image>();
                    himg.color = Dim;
                    Scrollbar sb = bar.AddComponent<Scrollbar>();
                    sb.handleRect = hrt;
                    sb.targetGraphic = himg;
                    sb.direction = Scrollbar.Direction.BottomToTop;
                    sr.verticalScrollbar = sb;
                    sr.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
                }
                sr.onValueChanged.AddListener(_ => onMove?.Invoke(crt.anchoredPosition.y));
                return crt;
            }
            catch (System.Exception e)
            {
                FirstN.Log("ui_scroll", 3, $"{SkillSystem.Tag} 縦に送る区画を作れなかった: {e.Message}");
                return null;
            }
        }

        internal static void Clear(Transform area)
        {
            foreach (Transform ch in area.Cast<Transform>().ToList())
            {
                ch.gameObject.SetActive(false);
                Object.Destroy(ch.gameObject);
            }
        }

        /// <summary>
        /// バニラのスキルの行（m_elementPrefab）の写しから、ゲージを外した行を作る（2026-11-19 作者「わざわざ達成までをゲージ表記にしなくていい」）。
        /// 左にアイコンと名前、右の小さい字（leveltext の場所）に right。tip があれば説明の窓（持ち物の品と同じ暗い型・窓の右上の外）。
        /// </summary>
        internal static GameObject Row(SkillsDialog dlg, Transform parent, string name, float x, float y, float w, float h,
            Sprite icon, string title, string right, string tipTitle, string tip, Transform win)
        {
            GameObject row = Object.Instantiate(dlg.m_elementPrefab, parent);
            row.name = name;
            row.SetActive(true);
            foreach (UIGamePad gp in row.GetComponentsInChildren<UIGamePad>(true)) Object.Destroy(gp);
            foreach (Button b in row.GetComponentsInChildren<Button>(true)) b.onClick = new Button.ButtonClickedEvent();
            SkillSystemUi.SetRect(row, x, y, w, h);
            Transform nameT = Utils.FindChild(row.transform, "name"), lvT = Utils.FindChild(row.transform, "leveltext"), icT = Utils.FindChild(row.transform, "icon");
            // ゲージ（GuiBar）と、名前・数字・アイコンを含まない「bar」の付く飾りを隠す
            foreach (GuiBar gb in row.GetComponentsInChildren<GuiBar>(true)) gb.gameObject.SetActive(false);
            foreach (Transform t in row.GetComponentsInChildren<Transform>(true))
            {
                if (t == row.transform) continue;
                string n = t.name.ToLowerInvariant();
                bool holdsText = (nameT != null && nameT.IsChildOf(t)) || (lvT != null && lvT.IsChildOf(t)) || (icT != null && icT.IsChildOf(t));
                if (!holdsText && (n.Contains("bar") || n == "currentlevel" || n == "bonustext")) t.gameObject.SetActive(false);
            }
            Image ic = icT?.GetComponent<Image>();
            if (ic != null) { ic.sprite = icon; ic.enabled = icon != null; }
            TMP_Text nm = nameT?.GetComponent<TMP_Text>();
            if (nm != null)
            {
                nm.text = title; nm.enableWordWrapping = false; nm.overflowMode = TextOverflowModes.Ellipsis; UiFont.Apply(nm);
                // 名前の枠をバニラの行の狭いままにすると、長い名前（Lightweight: Materials & Ore）が読めないほど縮んだ（2026-11-23 通し試験の写真）。
                // 枠の右端を行の右端（右の小さい字の手前）まで広げる
                try
                {
                    RectTransform nrt = nm.rectTransform, rrt = (RectTransform)row.transform;
                    Vector3[] c = new Vector3[4];
                    nrt.GetWorldCorners(c);
                    float left = rrt.InverseTransformPoint(c[0]).x - rrt.rect.xMin;
                    float want = rrt.rect.width - left - 96f;
                    // 右の端だけを動かす（SetSizeWithCurrentAnchors は真ん中を基準に左右へ広げ、名前が左の外へずれて見えなくなった）
                    if (want > nrt.rect.width) nrt.offsetMax = new Vector2(nrt.offsetMax.x + (want - nrt.rect.width), nrt.offsetMax.y);
                }
                catch (System.Exception) { }
            }
            TMP_Text lv = lvT?.GetComponent<TMP_Text>();
            if (lv != null)
            {
                lv.text = right ?? "";
                lv.enableWordWrapping = false;
                lv.overflowMode = TextOverflowModes.Overflow;
                lv.alignment = TextAlignmentOptions.Right;
                lv.color = Dim;
                UiFont.Apply(lv);
            }
            UITooltip tt = row.GetComponentInChildren<UITooltip>(true);
            if (tt != null)
            {
                if (string.IsNullOrEmpty(tip)) Object.Destroy(tt);
                else
                {
                    GameObject prefab = SkillSystemUi.ItemTooltipPrefab();
                    if (prefab != null) tt.m_tooltipPrefab = prefab;
                    Vector2 at = Vector2.zero;
                    if (win != null)
                    {
                        var corners = new Vector3[4];
                        ((RectTransform)win).GetWorldCorners(corners);
                        at = new Vector2(corners[2].x + 16f, corners[2].y);
                    }
                    tt.Set(tipTitle, tip, null, at);
                }
            }
            return row;
        }

        /// <summary>1行の文字の入力欄（検索）。バニラの書体の写しを中に入れる。</summary>
        internal static TMP_InputField Input(Transform parent, string name, float x, float y, float w, float h, string placeholder, float size)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.SetActive(false);   // 入力欄の OnEnable を部品が揃ってから走らせる
            go.transform.SetParent(parent, false);
            SkillSystemUi.SetRect(go, x, y, w, h);
            Image img = go.GetComponent<Image>();
            img.color = new Color(0f, 0f, 0f, 0.55f);

            var area = new GameObject("area", typeof(RectTransform), typeof(RectMask2D));
            area.transform.SetParent(go.transform, false);
            var art = (RectTransform)area.transform;
            art.anchorMin = Vector2.zero; art.anchorMax = Vector2.one;
            art.offsetMin = new Vector2(10f, 2f); art.offsetMax = new Vector2(-10f, -2f);

            TMP_Text ph = Text(area.transform, "placeholder", placeholder, 0f, 0f, 0f, 0f, size, TextAlignmentOptions.Left);
            TMP_Text tx = Text(area.transform, "text", "", 0f, 0f, 0f, 0f, size, TextAlignmentOptions.Left);
            foreach (TMP_Text t in new[] { ph, tx })
            {
                if (t == null) continue;
                var rt = t.rectTransform;
                rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
                t.overflowMode = TextOverflowModes.Overflow;
            }
            if (ph != null) { ph.color = new Color(0.7f, 0.66f, 0.6f, 0.6f); ph.fontStyle = FontStyles.Normal; }

            TMP_InputField f = go.AddComponent<TMP_InputField>();
            f.textViewport = art;
            f.textComponent = tx;
            f.placeholder = ph;
            f.targetGraphic = img;
            if (tx != null) { f.fontAsset = tx.font; f.pointSize = size; }
            f.lineType = TMP_InputField.LineType.SingleLine;
            f.characterLimit = 24;
            f.customCaretColor = true;
            f.caretColor = Color.white;
            f.caretWidth = 2;
            f.selectionColor = new Color(1f, 0.64f, 0.1f, 0.35f);
            go.SetActive(true);
            return f;
        }
    }
}
