using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// 296_PickupFeed — 拾った品を画面の右側に「名前 ×数」の行で並べる（2026-11-23・PoC）。
    ///
    /// 作者の言葉:「画面右側に取得したアイテムとその数を"○○×数字"みたいな感じで表記するAPIを作成してほしい。」
    ///
    /// 振る舞いの手本は Minecraft の Pick Up Notifier（Fuzs・MPL-2.0）。コードは見ず、設定の既定値
    /// （同じ種類はまとめる・80tick＝4秒で消える・最後の20tick＝1秒で画面の外へ滑る・薄れる・上限 9999・
    ///  絵を出す・画面の高さの半分まで）だけを手本にした。
    ///
    /// ・入口（API）は <see cref="PickupFeed.Show(string,int,Sprite)"/>。ほかのモジュールからも呼べる。
    ///   名前は "$item_wood" のようなトークンでもよい（出すときに訳す）。同じ名前が表示中なら、その行の数を足して時間を戻す。
    /// ・バニラの拾った知らせは `Character.ShowPickupMessage`（1.0・ilspycmd で確認。中身は
    ///   Message(TopLeft, "$msg_added " + 名前, 数, 絵) の1行）。自分のプレイヤーのときだけ横取りしてここへ回す。
    ///   HideVanilla=true（既定）なら左上には出さない（同じ知らせが2か所に出るのを避ける）。
    /// </summary>
    internal static class PickupFeedConfig
    {
        public const string Section = "296_PickupFeed";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> HideVanilla;
        public static ConfigEntry<float> DisplaySeconds;
        public static ConfigEntry<float> MoveSeconds;
        public static ConfigEntry<int> MaxRows;
        public static ConfigEntry<int> MaxAmount;
        public static ConfigEntry<float> FontSize;
        public static ConfigEntry<float> RightPixels;
        public static ConfigEntry<float> BottomPercent;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "拾った品を画面の右側に「名前 ×数」で並べる。各自の端末の設定。");
            HideVanilla = c.Bind(Section, "HideVanilla", true, "true なら、バニラの左上の「拾った」知らせを出さない（右側にだけ出す）。");
            DisplaySeconds = c.Bind(Section, "DisplaySeconds", 4f, "1行を出しておく秒数（同じ品を拾い直すと戻る）。");
            MoveSeconds = c.Bind(Section, "MoveSeconds", 1f, "消える前に右へ滑って薄れる秒数（DisplaySeconds の中に含む）。");
            MaxRows = c.Bind(Section, "MaxRows", 8, "同時に出す行の上限。超えたら古い行から消す。");
            MaxAmount = c.Bind(Section, "MaxAmount", 9999, "数の表示の上限（超えたら 9999+）。");
            FontSize = c.Bind(Section, "FontSize", 20f, "文字の大きさ。");
            RightPixels = c.Bind(Section, "RightPixels", 24f, "画面の右端からの距離（画素）。");
            BottomPercent = c.Bind(Section, "BottomPercent", 28f, "一番下の行の、画面の下端からの高さ（画面の高さに対する %）。");
        }

        public static bool On() => Enabled == null || Enabled.Value;
    }

    /// <summary>ほかのモジュールから呼ぶ入口。</summary>
    public static class PickupFeed
    {
        internal static PickupFeedHud Hud;
        /// <summary>HUD がまだ無いときに来た分（読み込み中の拾いなど）。HUD ができたら流す。</summary>
        private static readonly List<KeyValuePair<string, KeyValuePair<int, Sprite>>> _pending = new List<KeyValuePair<string, KeyValuePair<int, Sprite>>>();

        /// <summary>右側に「名前 ×数」を1行出す（同じ名前が出ていれば数を足す）。名前は $トークンでもよい。</summary>
        public static void Show(string itemName, int count, Sprite icon = null)
        {
            if (!PickupFeedConfig.On() || string.IsNullOrEmpty(itemName) || count == 0) return;
            if (Hud == null)
            {
                if (_pending.Count < 32) _pending.Add(new KeyValuePair<string, KeyValuePair<int, Sprite>>(itemName, new KeyValuePair<int, Sprite>(count, icon)));
                return;
            }
            Hud.Add(itemName, count, icon);
        }

        /// <summary>品のデータから出す（名前と絵を品から取る）。</summary>
        public static void Show(ItemDrop.ItemData item, int count)
        {
            if (item == null || item.m_shared == null) return;
            Sprite icon = null;
            try { icon = item.GetIcon(); } catch { }
            Show(item.m_shared.m_name, count, icon);
        }

        internal static void Flush()
        {
            if (Hud == null || _pending.Count == 0) return;
            foreach (var p in _pending) Hud.Add(p.Key, p.Value.Key, p.Value.Value);
            _pending.Clear();
        }
    }

    [HarmonyPatch(typeof(MessageHud), "Awake")]
    public static class PickupFeed_MessageHud_Awake
    {
        private static void Postfix(MessageHud __instance)
        {
            try
            {
                if (__instance.GetComponent<PickupFeedHud>() == null) __instance.gameObject.AddComponent<PickupFeedHud>();
            }
            catch (Exception e) { FirstN.Log("pickupfeed.awake", 3, "[Everheim] 296_PickupFeed: 作れなかった: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.ShowPickupMessage))]
    public static class PickupFeed_ShowPickupMessage
    {
        private static bool Prefix(Character __instance, ItemDrop.ItemData item, int amount)
        {
            try
            {
                if (!PickupFeedConfig.On() || item == null || __instance == null || __instance != Player.m_localPlayer) return true;
                PickupFeed.Show(item, amount);
                return !(PickupFeedConfig.HideVanilla != null && PickupFeedConfig.HideVanilla.Value);
            }
            catch (Exception e)
            {
                FirstN.Log("pickupfeed.pick", 3, "[Everheim] 296_PickupFeed: 拾いの横取りで例外。バニラのまま出す: " + e.Message);
                return true;
            }
        }
    }

    /// <summary>MessageHud に付いて、右側の行を作って動かす。</summary>
    internal sealed class PickupFeedHud : MonoBehaviour
    {
        private const float RowGap = 4f;
        private const float IconGap = 6f;

        private sealed class Row
        {
            public string Key;
            public string Label;
            public int Count;
            public float Born;     // 出した時刻（数を足すと戻す）
            public float Y;        // いまの縦位置（滑らかに寄せる）
            public GameObject Go;
            public RectTransform Rt;
            public TextMeshProUGUI Text;
            public Image Icon;
            public CanvasGroup Group;
        }

        private readonly List<Row> _rows = new List<Row>();   // 0 が一番下（新しい）
        private RectTransform _root;
        private TMP_FontAsset _font;
        private Material _fontMat;
        private Canvas _canvas;

        private void Start()
        {
            try { Build(); }
            catch (Exception e) { FirstN.Log("pickupfeed.build", 3, "[Everheim] 296_PickupFeed: 作れなかった: " + e.Message); }
        }

        private void Build()
        {
            MessageHud mh = GetComponent<MessageHud>();
            Transform parent = transform;
            if (mh != null && mh.m_messageText != null)
            {
                _font = mh.m_messageText.font;
                _fontMat = mh.m_messageText.fontSharedMaterial;
                // バニラの左上の文字と同じ Canvas の下へ置く
                Canvas cv = mh.m_messageText.GetComponentInParent<Canvas>();
                if (cv != null) parent = cv.transform;
            }
            var go = new GameObject("EverheimPickupFeed", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            _root = (RectTransform)go.transform;
            _root.anchorMin = Vector2.zero;
            _root.anchorMax = Vector2.one;
            _root.offsetMin = Vector2.zero;
            _root.offsetMax = Vector2.zero;
            _root.SetAsLastSibling();
            _canvas = _root.GetComponentInParent<Canvas>();
            PickupFeed.Hud = this;
            PickupFeed.Flush();
            Plugin.Log.LogInfo("[Everheim] 296_PickupFeed: 右側の拾いの行を用意した（字体 " + (_font != null ? _font.name : "既定") + "）");
        }

        private void OnDestroy()
        {
            if (PickupFeed.Hud == this) PickupFeed.Hud = null;
        }

        private static string Localize(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            try { return Localization.instance != null ? Localization.instance.Localize(s) : s; } catch { return s; }
        }

        internal void Add(string name, int count, Sprite icon)
        {
            if (_root == null) return;
            Row r = _rows.Find(x => x.Key == name);
            float now = Time.unscaledTime;
            if (r != null)
            {
                r.Count += count;
                r.Born = now;
                if (icon != null && r.Icon.sprite == null) { r.Icon.sprite = icon; r.Icon.enabled = true; }
                // 行はその場に残す（一番下へ移すと、移る行と寄る行がすれ違って一瞬重なった・2026-11-23 の連写）
            }
            else
            {
                r = Make(name, icon);
                r.Count = count;
                r.Born = now;
                r.Y = -1f;   // 初回は今の場所へ置く印
                _rows.Insert(0, r);
                int max = Mathf.Max(1, PickupFeedConfig.MaxRows.Value);
                while (_rows.Count > max)
                {
                    Row old = _rows[_rows.Count - 1];
                    _rows.RemoveAt(_rows.Count - 1);
                    if (old.Go != null) Destroy(old.Go);
                }
            }
            Refresh(r);
        }

        private Row Make(string key, Sprite icon)
        {
            float fs = Mathf.Max(8f, PickupFeedConfig.FontSize.Value);
            var row = new Row { Key = key, Label = Localize(key) };
            row.Go = new GameObject("row", typeof(RectTransform));
            row.Go.transform.SetParent(_root, false);
            row.Rt = (RectTransform)row.Go.transform;
            row.Rt.anchorMin = row.Rt.anchorMax = new Vector2(1f, 0f);
            row.Rt.pivot = new Vector2(1f, 0f);
            row.Group = row.Go.AddComponent<CanvasGroup>();
            row.Group.blocksRaycasts = false;
            row.Group.interactable = false;

            // 絵（右端）
            var ig = new GameObject("icon", typeof(RectTransform));
            ig.transform.SetParent(row.Rt, false);
            var irt = (RectTransform)ig.transform;
            irt.anchorMin = irt.anchorMax = new Vector2(1f, 0.5f);
            irt.pivot = new Vector2(1f, 0.5f);
            float isz = fs * 1.5f;
            irt.sizeDelta = new Vector2(isz, isz);
            irt.anchoredPosition = Vector2.zero;
            row.Icon = ig.AddComponent<Image>();
            row.Icon.raycastTarget = false;
            row.Icon.preserveAspect = true;
            row.Icon.sprite = icon;
            row.Icon.enabled = icon != null;

            // 文字（絵の左）
            var tg = new GameObject("text", typeof(RectTransform));
            tg.transform.SetParent(row.Rt, false);
            var trt = (RectTransform)tg.transform;
            trt.anchorMin = trt.anchorMax = new Vector2(1f, 0.5f);
            trt.pivot = new Vector2(1f, 0.5f);
            trt.anchoredPosition = new Vector2(-(isz + IconGap), 0f);
            row.Text = tg.AddComponent<TextMeshProUGUI>();
            if (_font != null) row.Text.font = _font;
            if (_fontMat != null) row.Text.fontSharedMaterial = _fontMat;
            row.Text.fontSize = fs;
            row.Text.enableWordWrapping = false;
            row.Text.richText = false;
            row.Text.alignment = TextAlignmentOptions.Right;
            row.Text.color = Color.white;
            row.Text.raycastTarget = false;
            return row;
        }

        private void Refresh(Row r)
        {
            int cap = Mathf.Max(1, PickupFeedConfig.MaxAmount.Value);
            string n = r.Count > cap ? cap + "+" : r.Count.ToString();
            string s = r.Label + " ×" + n;
            r.Text.text = s;
            Vector2 pref = r.Text.GetPreferredValues(s);
            var trt = (RectTransform)r.Text.transform;
            trt.sizeDelta = new Vector2(pref.x + 2f, pref.y);
            float isz = ((RectTransform)r.Icon.transform).sizeDelta.x;
            r.Rt.sizeDelta = new Vector2(pref.x + isz + IconGap, Mathf.Max(isz, pref.y));
        }

        private float Scale => _canvas != null && _canvas.scaleFactor > 0f ? _canvas.scaleFactor : 1f;

        private void Update()
        {
            try
            {
                if (_root == null) return;
                bool show = PickupFeedConfig.On() && global::Hud.instance != null && global::Hud.instance.IsVisible() && Player.m_localPlayer != null;
                if (_root.gameObject.activeSelf != show) _root.gameObject.SetActive(show);
                if (!show || _rows.Count == 0) return;

                float now = Time.unscaledTime;
                float life = Mathf.Max(0.5f, PickupFeedConfig.DisplaySeconds.Value);
                float move = Mathf.Clamp(PickupFeedConfig.MoveSeconds.Value, 0.05f, life);
                float right = PickupFeedConfig.RightPixels.Value / Scale;
                float baseY = Screen.height * PickupFeedConfig.BottomPercent.Value / 100f / Scale;
                float maxH = Screen.height * 0.5f / Scale;

                // 時間切れを消す
                for (int i = _rows.Count - 1; i >= 0; i--)
                {
                    if (now - _rows[i].Born >= life)
                    {
                        if (_rows[i].Go != null) Destroy(_rows[i].Go);
                        _rows.RemoveAt(i);
                    }
                }

                float y = baseY;
                float k = 1f - Mathf.Exp(-Time.unscaledDeltaTime * 14f);
                for (int i = 0; i < _rows.Count; i++)
                {
                    Row r = _rows[i];
                    float h = r.Rt.sizeDelta.y;
                    if (y + h - baseY > maxH)
                    {
                        // 画面の高さの半分を超えた行は消す
                        if (r.Go != null) Destroy(r.Go);
                        _rows.RemoveAt(i);
                        i--;
                        continue;
                    }
                    r.Y = r.Y < 0f ? y : Mathf.Lerp(r.Y, y, k);
                    float left = life - (now - r.Born);
                    float t = left < move ? 1f - left / move : 0f;   // 0→1（滑り出し）
                    float slide = t * t * (r.Rt.sizeDelta.x + right + 8f);
                    r.Rt.anchoredPosition = new Vector2(-right + slide, r.Y);
                    r.Group.alpha = 1f - t;
                    y += h + RowGap;
                }
            }
            catch (Exception e) { FirstN.Log("pickupfeed.update", 3, "[Everheim] 296_PickupFeed: 更新で落ちた: " + e.Message); }
        }
    }
}
