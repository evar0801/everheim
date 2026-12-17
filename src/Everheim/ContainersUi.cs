using System;
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// 箱まわりの画面（2026-11-18）。説明の文は入れない（2026-11-14 作者「説明チックなやつは余計だからUIの中に入れない」）。
    ///   ・箱の画面の右に縦一列のボタン: 送る・全部入れる・並べる・補充・仕分け・補給（補給は入なら明るい字、切なら暗い字）。
    ///   ・持ち物の画面のマーク5つ（2列×3段・上2段は作者の絵の並び）: 左上 星（品のお気に入り）・右上 送る（収納）・左下 並べる・右下 錠（マスのロック）・3段目の真ん中 ゴミ箱。字は出さず、絵だけ。
    ///     2026-11-19 作者「ボタンの場所防御数値と耐荷重の間に収まるぐらいのサイズであの4つを収めよう。」
    ///     「これ小さくするんじゃなくて、マークにしたらどう？お気に入り登録は星でってか機能としてあるよね。なくなってるけど。ソート・収納・ロックなどをマークでいいんじゃない？ちょうどこの隙間に収まるぐらいで。2×2の増すみたいな感じで」
    ///     → 防具の板（m_player の子 "Armor"）と、その下の一番近い横の板（Weight・Trash・Jewelcrafting Synergy）の四隅をゲームの中で読み、
    ///     その間の隙間に正方形のマスを 2×2 で収める。横は持ち物の板の右端から、ExtraSlots の装備の板の左端の手前まで（最大 110）。位置は毎回読み直す。
    ///     星を押すと（マークが黄色）、その間は品をクリックで品のお気に入りが付く／外れる（FavoriteKey＝Alt を押しながらクリックと同じ）。
    ///     錠を押すと（マークが青）、その間はマスをクリックでマスのロックが付く／外れる（品が入っていてもマスに付く）。
    ///     同じマークをもう一度押すか、持ち物の画面を閉じると戻る。星と錠は片方だけ。
    ///     3段目の真ん中にゴミ箱（捨てる）。品を持ったまま押すとその品を捨て、何も持たずに押すと捨てる印の品をまとめて捨てる（Delete キーと同じ・確かめの窓が出る）。
    ///     補充（L）・仕分け（Shift+O）はマークを出さない（キーはそのまま効く。キーは設定の画面に並ぶ）。
    ///   ・作成の一覧づくり（InventoryGui.Show の SetupCrafting・Update の UpdateRecipe）でどこかの mod が例外を出すと、
    ///     バニラは箱を m_currentContainer に入れる前に止まり（箱の中身が出ない）、Update の後置き（このボタン）も走らない。
    ///     Finalizer で、Show は残りの手順を済ませて箱を開き、Update はボタンだけ更新する。例外は最初の数回、出どころつきでログに残す。
    ///   ・箱の側のボタンの名前の後ろに、同じことをするキーを薄い色で添える（各自の設定のキー・2026-11-18 作者「インベントリ回りに表示させておかないとみんな知らないか忘れる」）。
    ///   ・お気に入りの枠: 品のお気に入り＝黄、マスのお気に入り＝青、両方＝緑がかった灰、捨てる印＝暗い赤（元の Quick Stack の本番の色）。
    /// ボタンはバニラの「全部取る」を写して作る（見た目をバニラに合わせる）。
    /// </summary>
    internal static class BoxUi
    {
        private sealed class Entry
        {
            public Button Button;
            public TMP_Text Text;
            public Func<bool> Show;
            public Func<string> Label;
            public string Shown;
            public bool PlayerSide;
            public float H;
            public int Slot;   // 持ち物の側の置き場の番号（0〜3）
            public Image Icon; // 持ち物の側のマーク
        }

        private static readonly List<Entry> _entries = new List<Entry>();
        private static InventoryGui _builtFor;
        private static int _playerFrom = int.MaxValue;
        private static Entry _feed;
        private static Entry _star, _lock;

        /// <summary>
        /// 持ち物のクリックの切り替え（BoxStack_OnSelectedItem が読む）。持ち物の画面を閉じると None に戻る。
        /// Star＝品をクリックで品のお気に入り（黄の枠）、Lock＝マスをクリックでマスのロック（青の枠・品があってもマスに付く）。
        /// </summary>
        internal enum ClickMode { None, Star, Lock }
        internal static ClickMode Mode;

        private static void Toggle(ClickMode m) => Mode = Mode == m ? ClickMode.None : m;

        private static readonly Color On = Color.white;
        private static readonly Color Off = new Color(0.45f, 0.45f, 0.45f, 1f);

        private static Player P => Player.m_localPlayer;

        internal static void Ensure(InventoryGui g)
        {
            if (_builtFor == g || g == null || g.m_takeAllButton == null || g.m_container == null || g.m_player == null) return;
            _builtFor = g;
            _entries.Clear();
            bool ja = BoxStack.Ja;
            int i = 0;
            // 2026-11-18 作者「キー以外にもボタンでそのキーが存在することとボタンを押すことで使用できるのを用意したい」→ ボタンの名前にキーを添える（各自の設定のキーをそのまま出す）
            Func<string> stack = () => L(ja ? "送る" : "Stack", Boxes.QuickStackKey.Value);
            Func<string> sort = () => L(ja ? "並べる" : "Sort", Boxes.SortKey.Value);
            Func<string> restock = () => L(ja ? "補充" : "Restock", Boxes.RestockKey.Value);
            Func<string> bulk = () => L(ja ? "仕分け" : "Sort nearby", Boxes.BulkSortKey.Value);
            Make(g.m_container, g.m_takeAllButton, i++, stack, () => BoxStack.QuickStack(P), () => Boxes.StackOn);
            Make(g.m_container, g.m_takeAllButton, i++, () => ja ? "全部入れる" : "Store all", () => BoxStack.StoreAll(P), () => Boxes.StackOn);
            Make(g.m_container, g.m_takeAllButton, i++, sort, () => BoxStack.Sort(P), () => Boxes.StackOn);
            Make(g.m_container, g.m_takeAllButton, i++, restock, () => BoxStack.Restock(P), () => Boxes.StackOn);
            Make(g.m_container, g.m_takeAllButton, i++, bulk, () => BoxStack.BulkSort(P), () => true);
            _feed = Make(g.m_container, g.m_takeAllButton, i++, FeedLabel(ja), BoxStack.ToggleFeed, () => Boxes.FeedOn);
            int j = 0;
            _playerFrom = _entries.Count;
            // 2026-11-19 作者の絵（左上 星・右上 箱へ入る矢・左下 回る矢・右下 錠）のとおりに並べる
            _star = MakeMark(g, j++, "star", () => Toggle(ClickMode.Star));
            MakeMark(g, j++, "store", () => BoxStack.QuickStack(P));
            MakeMark(g, j++, "sort", () => { if (P != null) BoxStack.SortInventory(P.GetInventory(), player: true); });
            _lock = MakeMark(g, j++, "lock", () => Toggle(ClickMode.Lock));
            // 2026-11-19 作者「ゴミ箱どこ行った？そういえば私たちが置こうとした場所にあったよね。…配置帰るか。」→ 捨てるを3段目の真ん中に戻す
            // 品を持ったまま押す＝その品を捨てる（確かめの窓。捨てる印の品は窓なし）、何も持たずに押す＝捨てる印の品をまとめて捨てる（Delete キーと同じ）
            MakeMark(g, j++, "trash", () => BoxStack.Trash(P, fromKey: false));
        }

        /// <summary>
        /// 開いている箱の補給の入切を名前で出す（2026-11-21 作者「補給という表記、onoffわかりにくいから"補給オン"と"補給オフ"にして。」）。
        /// </summary>
        private static Func<string> FeedLabel(bool ja) => () =>
        {
            Container open = Boxes.OpenBox;
            bool on = open != null && Boxes.FeedEnabled(open);
            return ja ? (on ? "補給オン" : "補給オフ") : (on ? "Feed on" : "Feed off");
        };

        /// <summary>持ち物の側のマーク。バニラの「全部取る」を写し、字を隠して絵（Mark）を真ん中に置く。</summary>
        private static Entry MakeMark(InventoryGui g, int slot, string kind, Action onClick)
        {
            Entry e = Make(g.m_player, g.m_takeAllButton, slot, () => "", onClick, () => Boxes.StackOn);
            e.Slot = slot;
            e.Label = null;
            if (e.Text != null) e.Text.gameObject.SetActive(false);
            var go = new GameObject("ev_mark", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(e.Button.transform, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = new Vector2(0.16f, 0.16f);
            rt.anchorMax = new Vector2(0.84f, 0.84f);
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            Image img = go.GetComponent<Image>();
            img.sprite = Mark(kind);
            img.preserveAspect = true;
            img.raycastTarget = false;
            img.color = MarkColor;
            e.Icon = img;
            return e;
        }

        private static string KeyName(KeyCode k)
        {
            switch (k)
            {
                case KeyCode.LeftShift: case KeyCode.RightShift: return "Shift";
                case KeyCode.LeftControl: case KeyCode.RightControl: return "Ctrl";
                case KeyCode.LeftAlt: case KeyCode.RightAlt: return "Alt";
                case KeyCode.Delete: return "Del";
                default: return k.ToString();
            }
        }

        /// <summary>「送る  P」のように、名前の後ろにキーを薄い色で添える。キーが無ければ名前だけ。</summary>
        private static string L(string name, BepInEx.Configuration.KeyboardShortcut k)
        {
            if (k.MainKey == KeyCode.None) return name;
            string s = "";
            foreach (KeyCode m in k.Modifiers) s += KeyName(m) + "+";
            return name + "  <color=#B0B0B0>" + s + KeyName(k.MainKey) + "</color>";
        }

        private static Entry Make(RectTransform parent, Button tpl, int index, Func<string> label, Action onClick, Func<bool> show)
        {
            GameObject go = UnityEngine.Object.Instantiate(tpl.gameObject, parent, false);
            go.name = "ev_box_" + index;
            foreach (UIGamePad gp in go.GetComponentsInChildren<UIGamePad>(true))
            {
                if (gp.m_hint != null) UnityEngine.Object.DestroyImmediate(gp.m_hint);
                UnityEngine.Object.DestroyImmediate(gp);
            }
            foreach (Localize l in go.GetComponentsInChildren<Localize>(true)) UnityEngine.Object.DestroyImmediate(l);
            Button b = go.GetComponent<Button>();
            b.onClick = new Button.ButtonClickedEvent();
            b.onClick.AddListener(() =>
            {
                try { onClick(); }
                catch (Exception e) { FirstN.Log("box.button", 5, "[Everheim/箱] ボタンで落ちた: " + e.Message); }
            });
            TMP_Text t = go.GetComponentInChildren<TMP_Text>(true);
            string first = label();
            if (t != null) t.text = first;
            var rt = (RectTransform)go.transform;
            Vector2 size = ((RectTransform)tpl.transform).rect.size;
            float h = size.y > 1f ? size.y : 30f;
            rt.anchorMin = rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.sizeDelta = new Vector2(Mathf.Max(150f, size.x * 0.75f), h);   // キーを添えた分だけ広げる（110 → 150）
            rt.anchoredPosition = new Vector2(8f, -4f - index * (h + 4f));
            var e2 = new Entry { Button = b, Text = t, Show = show, Label = label, Shown = first, H = h, PlayerSide = _entries.Count >= _playerFrom };
            _entries.Add(e2);
            return e2;
        }

        internal static void Refresh(InventoryGui g)
        {
            Ensure(g);
            bool all = Boxes.ShowButtons.Value;
            bool gap = Gap(g.m_player);
            int boxN = 0, playerN = 0;
            foreach (Entry e in _entries)
            {
                if (e.Button == null) continue;
                bool show = all && e.Show();
                if (e.Button.gameObject.activeSelf != show) e.Button.gameObject.SetActive(show);
                if (show)
                {
                    if (!e.PlayerSide) PlaceRight(e, g.m_container, boxN++);
                    else if (gap) PlaceCell(e, g.m_player, _cells[e.Slot]);
                    else PlaceRight(e, g.m_player, playerN++);
                }
                if (show && e.Text != null && e.Label != null)
                {
                    string s = e.Label();   // キーを設定で変えたら次に開いたとき直る
                    if (s != e.Shown) { e.Shown = s; e.Text.text = s; }
                }
            }
            Tint(_star, Mode == ClickMode.Star ? ItemFav : MarkColor);   // 押している間は、付く枠と同じ色
            Tint(_lock, Mode == ClickMode.Lock ? SlotFav : MarkColor);
            if (_feed?.Text != null && _feed.Button.gameObject.activeSelf)
            {
                Container open = Boxes.OpenBox;
                _feed.Text.color = open != null && Boxes.FeedEnabled(open) ? On : Off;
            }
        }

        /// <summary>親の右上の外に、見えるボタンだけ上から詰めて縦一列に置く（箱の側・持ち物の側で隙間が取れないときの置き場）。</summary>
        private static void PlaceRight(Entry e, RectTransform parent, int n)
        {
            var rt = (RectTransform)e.Button.transform;
            if (rt.parent != parent) rt.SetParent(parent, false);
            Vector2 a = new Vector2(1f, 1f);
            Vector2 pos = new Vector2(8f, -4f - n * (e.H + 4f));
            Vector2 size = e.Icon != null ? new Vector2(e.H, e.H) : new Vector2(Mathf.Max(150f, rt.sizeDelta.x), e.H);
            if (rt.anchorMin != a || rt.anchorMax != a) { rt.anchorMin = rt.anchorMax = a; }
            if (rt.pivot != new Vector2(0f, 1f)) rt.pivot = new Vector2(0f, 1f);
            if (rt.anchoredPosition != pos) rt.anchoredPosition = pos;
            if (rt.sizeDelta != size) rt.sizeDelta = size;
        }

        // ---- 防具と重量の間の隙間 ----

        /// <summary>防具の板の下にあり得る横の板（ExtraSlots の「Side panels group 2/3」の既定の名前）。</summary>
        private static readonly string[] Below = { "Weight", "Trash", "Jewelcrafting Synergy" };
        private const float Sp = 3f;          // ボタンの間と、板からの間合い
        private const float MaxW = 110f;      // 横の上限（ExtraSlots の装備の板までの隙間は 100）
        private const float MaxCell = 44f;    // マスの一辺の上限（持ち物のマスは 64 前後）
        private const float MinCell = 16f;    // これより小さくしか取れなければ右上の縦一列
        private static readonly Rect[] _cells = new Rect[5];   // m_player の中の座標（左下が原点の Rect）
        private static readonly Vector3[] _corners = new Vector3[4];
        private static string _lastLayout;

        /// <summary>t の四隅を space の中の座標に直した Rect（anchor・pivot・親の違いに依らない）。</summary>
        private static Rect LocalRect(RectTransform t, RectTransform space)
        {
            t.GetWorldCorners(_corners);
            Vector3 a = space.InverseTransformPoint(_corners[0]);
            Vector3 b = space.InverseTransformPoint(_corners[2]);
            return Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
        }

        private static RectTransform Active(RectTransform parent, string name)
        {
            var t = parent.Find(name) as RectTransform;
            return t != null && t.gameObject.activeInHierarchy ? t : null;
        }

        /// <summary>
        /// 防具の板の下端と、その下で一番近い横の板の上端の間に、5つの置き場（_cells）を決める。取れなければ false。
        ///   横: 左端＝持ち物の板（Bkg）の右端＋間合い（防具の板の左端がそれより右ならそちら）、右端＝防具と下の板の右端の大きい方。
        ///       ExtraSlots の装備の板があれば、その左端の手前まで広げる（幅は最大 110）。
        ///   2×2 の正方形のマス。一辺＝幅と高さの半分の小さい方（最大 44）。隙間の中で上下左右の真ん中にそろえる。
        /// </summary>
        private static bool Gap(RectTransform pl)
        {
            if (pl == null) return false;
            RectTransform armor = Active(pl, "Armor");
            if (armor == null) { _haveKey = false; return Note("防具の板が無い"); }
            Rect a = LocalRect(armor, pl);
            bool found = false;
            Rect low = default;
            foreach (string n in Below)
            {
                RectTransform t = Active(pl, n);
                if (t == null) continue;
                Rect r = LocalRect(t, pl);
                if (r.yMax <= a.yMin + 1f && (!found || r.yMax > low.yMax)) { low = r; found = true; }
            }
            if (!found) { _haveKey = false; return Note("防具の下に横の板が無い"); }
            RectTransform bkg = pl.Find("Bkg") as RectTransform;
            Rect inv = bkg != null ? LocalRect(bkg, pl) : pl.rect;
            RectTransform eq = Active(pl, "ExtraSlotsEquipmentPanel");
            Rect er = eq != null ? LocalRect(eq, pl) : default;
            // 板が前のフレームと同じ所にあれば、前の結果をそのまま使う（毎フレームの計算と文字列を作らない）
            if (_haveKey && a == _kA && low == _kLow && inv == _kInv && er == _kEq) return _kOk;
            _haveKey = true; _kA = a; _kLow = low; _kInv = inv; _kEq = er;
            _kOk = Layout(a, low, inv, eq != null, er);
            return _kOk;
        }

        private static bool _haveKey, _kOk;
        private static Rect _kA, _kLow, _kInv, _kEq;

        private static bool Layout(Rect a, Rect low, Rect inv, bool haveEq, Rect er)
        {
            float left = Mathf.Max(inv.xMax + Sp, Mathf.Min(a.xMin, low.xMin));
            float right = Mathf.Max(a.xMax, low.xMax);
            if (haveEq && er.xMin - Sp > right) right = er.xMin - Sp;
            right = Mathf.Min(right, left + MaxW);
            float top = a.yMin - Sp, bottom = low.yMax + Sp;
            float w = right - left, h = top - bottom;
            // 2列×3段（3段目は真ん中にゴミ箱1つ）
            float c = Mathf.Min(MaxCell, Mathf.Floor(Mathf.Min((w - Sp) / 2f, (h - 2f * Sp) / 3f)));
            if (c < MinCell) return Note($"隙間が狭い（幅 {w:0}・高さ {h:0}）");
            float used = 2f * c + Sp, usedH = 3f * c + 2f * Sp;
            float x0 = left + (w - used) / 2f;   // 左右の真ん中
            float y0 = top - (h - usedH) / 2f;   // 上下の真ん中
            for (int i = 0; i < 4; i++)
            {
                int row = i / 2, col = i % 2;
                _cells[i] = new Rect(x0 + col * (c + Sp), y0 - row * (c + Sp) - c, c, c);
            }
            _cells[4] = new Rect(x0 + (c + Sp) / 2f, y0 - 2f * (c + Sp) - c, c, c);
            string layout = $"防具 y{a.yMin:0}〜{a.yMax:0}・下の板 y{low.yMin:0}〜{low.yMax:0}・持ち物の右端 x{inv.xMax:0} → 隙間 x{left:0}〜{right:0}（幅 {w:0}）y{bottom:0}〜{top:0}（高さ {h:0}）・2列×3段・1マス {c:0}";
            if (layout != _lastLayout)
            {
                _lastLayout = layout;
                FirstN.Log("box.gap", 6, "[Everheim/箱] 持ち物のボタン: " + layout);
            }
            return true;
        }

        private static bool Note(string why)
        {
            if (why != _lastLayout)
            {
                _lastLayout = why;
                FirstN.Log("box.gap", 6, "[Everheim/箱] 持ち物のボタン: " + why + " → 持ち物の右上に縦一列で置く");
            }
            return false;
        }

        /// <summary>m_player の中の座標の Rect に、マスをぴったり置く。</summary>
        private static void PlaceCell(Entry e, RectTransform pl, Rect cell)
        {
            var rt = (RectTransform)e.Button.transform;
            if (rt.parent != pl) rt.SetParent(pl, false);
            Vector2 a = new Vector2(0.5f, 0.5f);
            Vector2 pos = new Vector2(cell.xMin, cell.yMax) - pl.rect.center;   // 左上を合わせる（pivot は (0,1)）
            Vector2 size = cell.size;
            if (rt.anchorMin != a || rt.anchorMax != a) { rt.anchorMin = rt.anchorMax = a; }
            if (rt.pivot != new Vector2(0f, 1f)) rt.pivot = new Vector2(0f, 1f);
            if (rt.anchoredPosition != pos) rt.anchoredPosition = pos;
            if (rt.sizeDelta != size) rt.sizeDelta = size;
        }

        // ---- マークの絵（字を使わない・コードで描く。64×64 の白、色は Image の色で付ける） ----

        private static readonly Color MarkColor = new Color32(0xF2, 0xD7, 0xA0, 0xFF);   // バニラのボタンの字に近い明るい木の色
        private static readonly Dictionary<string, Sprite> _marks = new Dictionary<string, Sprite>();
        private const int N = 64;

        private static float Seg(float px, float py, float ax, float ay, float bx, float by, float r)
        {
            float vx = bx - ax, vy = by - ay, wx = px - ax, wy = py - ay;
            float len2 = vx * vx + vy * vy;
            float t = len2 > 0f ? Mathf.Clamp01((wx * vx + wy * vy) / len2) : 0f;
            float dx = wx - vx * t, dy = wy - vy * t;
            return Mathf.Sqrt(dx * dx + dy * dy) - r;
        }

        private static float Box(float px, float py, float x0, float y0, float x1, float y1)
        {
            float cx = (x0 + x1) / 2f, cy = (y0 + y1) / 2f, hx = (x1 - x0) / 2f, hy = (y1 - y0) / 2f;
            float qx = Mathf.Abs(px - cx) - hx, qy = Mathf.Abs(py - cy) - hy;
            float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f);
            return Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0f);
        }

        private const float RingR = 17f, RingW = 3.5f;

        /// <summary>中心 (32,32)・半径 RingR の円の、角度 a0〜a1（度・反時計回り）の弧。</summary>
        private static float Arc(float px, float py, float a0, float a1)
        {
            float dx = px - 32f, dy = py - 32f;
            float a = Mathf.Atan2(dy, dx) * Mathf.Rad2Deg;
            if (a < 0f) a += 360f;
            if (a >= a0 && a <= a1) return Mathf.Abs(Mathf.Sqrt(dx * dx + dy * dy) - RingR) - RingW;
            float e0 = Seg(px, py, 32f + RingR * Mathf.Cos(a0 * Mathf.Deg2Rad), 32f + RingR * Mathf.Sin(a0 * Mathf.Deg2Rad), 32f + RingR * Mathf.Cos(a0 * Mathf.Deg2Rad), 32f + RingR * Mathf.Sin(a0 * Mathf.Deg2Rad), RingW);
            float e1 = Seg(px, py, 32f + RingR * Mathf.Cos(a1 * Mathf.Deg2Rad), 32f + RingR * Mathf.Sin(a1 * Mathf.Deg2Rad), 32f + RingR * Mathf.Cos(a1 * Mathf.Deg2Rad), 32f + RingR * Mathf.Sin(a1 * Mathf.Deg2Rad), RingW);
            return Mathf.Min(e0, e1);
        }

        /// <summary>弧の端（角度 a）に付ける、時計回りを向いた矢じり。</summary>
        private static float Head(float px, float py, float a)
        {
            float r = a * Mathf.Deg2Rad;
            float nx = Mathf.Cos(r), ny = Mathf.Sin(r);          // 外向き
            float tx = ny, ty = -nx;                             // 時計回りの向き
            float bx = 32f + RingR * nx, by = 32f + RingR * ny;  // 弧の端
            float ox = bx + tx * 4f, oy = by + ty * 4f;          // 矢じりの先
            float d = Seg(px, py, ox, oy, ox - tx * 10f + nx * 8f, oy - ty * 10f + ny * 8f, RingW);
            return Mathf.Min(d, Seg(px, py, ox, oy, ox - tx * 10f - nx * 8f, oy - ty * 10f - ny * 8f, RingW));
        }

        private static readonly Vector2[] _starPts = MakeStar();

        private static Vector2[] MakeStar()
        {
            var v = new Vector2[10];
            for (int i = 0; i < 10; i++)
            {
                float r = i % 2 == 0 ? 27f : 11.5f;
                float a = (90f + i * 36f) * Mathf.Deg2Rad;
                v[i] = new Vector2(32f + r * Mathf.Cos(a), 30f + r * Mathf.Sin(a));
            }
            return v;
        }

        /// <summary>五つの角の星の、符号つき距離（内側が負）。</summary>
        private static float Star(float px, float py)
        {
            float d = float.MaxValue;
            bool inside = false;
            for (int i = 0, j = _starPts.Length - 1; i < _starPts.Length; j = i++)
            {
                Vector2 a = _starPts[i], b = _starPts[j];
                d = Mathf.Min(d, Seg(px, py, a.x, a.y, b.x, b.y, 0f));
                if ((a.y > py) != (b.y > py) && px < (b.x - a.x) * (py - a.y) / (b.y - a.y) + a.x) inside = !inside;
            }
            return inside ? -d : d;
        }

        private static void Tint(Entry e, Color c)
        {
            if (e?.Icon != null && e.Icon.color != c) e.Icon.color = c;
        }

        /// <summary>符号つき距離（内側が負）。y は上向き（テクスチャの下が 0）。</summary>
        private static float Shape(string kind, float x, float y)
        {
            float d;
            switch (kind)
            {
                case "trash":    // 捨てる: ゴミ箱（蓋・取っ手・縦の筋の入った胴）
                {
                    d = Seg(x, y, 12, 49, 52, 49, 3f);                          // 蓋
                    d = Mathf.Min(d, Mathf.Abs(Box(x, y, 26, 51, 38, 57)) - 2f); // 取っ手
                    float w2 = 15f - (42f - y) * 0.12f;                         // 下ほど細い胴
                    float body = Mathf.Max(Mathf.Abs(x - 32f) - w2, Mathf.Max(y - 42f, 8f - y));
                    d = Mathf.Min(d, Mathf.Abs(body) - 2.5f);
                    d = Mathf.Min(d, Seg(x, y, 26, 36, 26, 15, 2f));
                    d = Mathf.Min(d, Seg(x, y, 32, 36, 32, 15, 2f));
                    return Mathf.Min(d, Seg(x, y, 38, 36, 38, 15, 2f));
                }
                case "star":     // お気に入り: 星の縁
                    return Mathf.Abs(Star(x, y)) - 2.5f;
                case "sort":     // 並べる: 輪になって回る2本の矢（時計回り）
                    d = Mathf.Min(Arc(x, y, 30f, 160f), Arc(x, y, 210f, 340f));
                    d = Mathf.Min(d, Head(x, y, 30f));
                    return Mathf.Min(d, Head(x, y, 210f));
                case "store":    // 送る（収納）: 箱へ入る下向きの矢
                {
                    d = Mathf.Abs(Box(x, y, 10, 6, 54, 28)) - 2.5f;            // 箱の縁
                    d = Mathf.Min(d, Seg(x, y, 10, 20, 54, 20, 2f));           // 蓋の線
                    float arrow = Seg(x, y, 32, 60, 32, 24, 3.5f);
                    arrow = Mathf.Min(arrow, Seg(x, y, 32, 24, 21, 36, 3.5f));
                    arrow = Mathf.Min(arrow, Seg(x, y, 32, 24, 43, 36, 3.5f));
                    d = Mathf.Max(d, -(arrow - 2.5f));                          // 矢のまわりの縁を抜いて、矢が箱の縁に埋もれないようにする
                    return Mathf.Min(d, arrow);
                }
                default:         // ロック（マスを固定）: 南京錠
                {
                    d = Box(x, y, 14, 6, 50, 34);                              // 胴
                    float ring = Mathf.Abs(Mathf.Sqrt((x - 32) * (x - 32) + (y - 40) * (y - 40)) - 11f) - 3.5f;
                    if (y < 40f) ring = Mathf.Min(Seg(x, y, 21, 40, 21, 32, 3.5f), Seg(x, y, 43, 40, 43, 32, 3.5f));
                    d = Mathf.Min(d, ring);                                     // つる
                    float hole = Mathf.Min(Mathf.Sqrt((x - 32) * (x - 32) + (y - 24) * (y - 24)) - 4.5f, Seg(x, y, 32, 22, 32, 12, 2f));
                    return Mathf.Max(d, -hole);                                 // 鍵穴を抜く
                }
            }
        }

        private static Sprite Mark(string kind)
        {
            if (_marks.TryGetValue(kind, out Sprite sp) && sp != null) return sp;
            var tex = new Texture2D(N, N, TextureFormat.RGBA32, false) { name = "everheim_mark_" + kind, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            var px = new Color32[N * N];
            for (int yy = 0; yy < N; yy++)
                for (int xx = 0; xx < N; xx++)
                {
                    float d = Shape(kind, xx + 0.5f, yy + 0.5f);
                    byte al = (byte)(Mathf.Clamp01(0.5f - d) * 255f);   // 縁を1ピクセルぼかす
                    px[yy * N + xx] = new Color32(255, 255, 255, al);
                }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            sp = Sprite.Create(tex, new Rect(0, 0, N, N), new Vector2(0.5f, 0.5f), 100f);
            sp.name = tex.name;
            _marks[kind] = sp;
            return sp;
        }

        // ---- 作成の一覧づくりで他の mod が落ちたとき ----

        private static readonly AccessTools.FieldRef<InventoryGui, Container> CurBox =
            AccessTools.FieldRefAccess<InventoryGui, Container>("m_currentContainer");
        private static readonly AccessTools.FieldRef<InventoryGui, int> HiddenFrames =
            AccessTools.FieldRefAccess<InventoryGui, int>("m_hiddenFrames");
        private static readonly AccessTools.FieldRef<InventoryGui, bool> WaitStack =
            AccessTools.FieldRefAccess<InventoryGui, bool>("m_waitForContainerStack");
        private static readonly AccessTools.FieldRef<InventoryGui, Animator> Anim =
            AccessTools.FieldRefAccess<InventoryGui, Animator>("m_animator");

        private static string Where(Exception e)
        {
            string s = e.ToString();
            string[] lines = s.Split('\n');
            int n = Math.Min(lines.Length, 8);
            return string.Join(" | ", lines, 0, n).Replace("\r", "");
        }

        /// <summary>
        /// InventoryGui.Show の途中で例外が出たとき、バニラの残りの手順（箱を入れる・隠れていた数を戻す・長押しの時間・長押しで入れる待ち）を済ませる。
        /// 画面が開いていないとき（visible が false）は何もしない。済ませたら true（例外は飲み込む）。
        /// </summary>
        internal static bool FinishShow(InventoryGui g, Container container, Exception ex)
        {
            FirstN.Log("box.show", 5, "[Everheim/箱] 持ち物の画面を開く途中で他の処理が落ちた（箱は開けておく）: " + Where(ex));
            ClientErrors.Report("[Everheim/箱] 持ち物の画面を開く途中", ex);
            if (g == null || Anim(g) == null || !Anim(g).GetBool("visible")) return false;
            CurBox(g) = container;
            HiddenFrames(g) = 0;
            ZInput.SetLongPressTime(g.m_longPressTimeToShowSplit);
            WaitStack(g) = container != null && (ZInput.GetButton("Use") || ZInput.GetButton("JoyUse"));
            return true;
        }

        internal static void UpdateFailed(InventoryGui g, Exception ex)
        {
            FirstN.Log("box.update", 5, "[Everheim/箱] 持ち物の画面の更新の途中で他の処理が落ちた（ボタンだけは更新する）: " + Where(ex));
            ClientErrors.Report("[Everheim/箱] 持ち物の画面の更新の途中", ex);
            if (InventoryGui.IsVisible()) Refresh(g);
        }

        // ---- お気に入りの枠 ----

        private static readonly Color ItemFav = new Color32(0xFF, 0xD8, 0x00, 0xFF);
        private static readonly Color SlotFav = new Color32(0x00, 0x80, 0xFF, 0xFF);
        private static readonly Color BothFav = new Color32(0x80, 0xAC, 0x80, 0xFF);
        private static readonly Color TrashMark = new Color32(0x80, 0x00, 0x00, 0xFF);
        private static readonly Color TrashOnSlot = new Color32(0x00, 0x00, 0x00, 0xFF);

        private static readonly AccessTools.FieldRef<InventoryGrid, List<InventoryElement>> Elements =
            AccessTools.FieldRefAccess<InventoryGrid, List<InventoryElement>>("m_elements");

        internal static void Marks(InventoryGrid grid)
        {
            if (InventoryGui.instance == null) return;
            if (grid == BoxStack_OnSelectedItem.ContainerGrid(InventoryGui.instance)) { BoxMarks(grid); return; }
            if (grid != InventoryGui.instance.m_playerGrid) return;
            List<InventoryElement> list = Elements(grid);
            Inventory inv = grid.GetInventory();
            if (list == null || inv == null) return;
            bool on = Boxes.StackOn;
            int w = inv.GetWidth();
            for (int k = 0; k < list.Count; k++)
            {
                InventoryElement e = list[k];
                if (e == null) continue;
                var pos = new Vector2i(k % w, k / w);
                Color? c = null;
                if (on)
                {
                    ItemDrop.ItemData it = inv.GetItemAt(pos.x, pos.y);
                    bool slot = FavStore.SlotFav(pos), item = it != null && FavStore.ItemFav(it), trash = it != null && FavStore.Trash(it);
                    if (item && slot) c = BothFav;
                    else if (item) c = ItemFav;
                    else if (trash) c = slot ? TrashOnSlot : TrashMark;
                    else if (slot) c = SlotFav;
                }
                Frame(e, c);
            }
        }

        /// <summary>箱の側: 錠の付いた品のマスを青の枠に（BoxLock）。</summary>
        private static void BoxMarks(InventoryGrid grid)
        {
            List<InventoryElement> list = Elements(grid);
            Inventory inv = grid.GetInventory();
            Container box = Boxes.OpenBox;
            if (list == null || inv == null) return;
            bool on = Boxes.StackOn && box != null;
            int w = inv.GetWidth();
            for (int k = 0; k < list.Count; k++)
            {
                InventoryElement e = list[k];
                if (e == null) continue;
                ItemDrop.ItemData it = on ? inv.GetItemAt(k % w, k / w) : null;
                Frame(e, it != null && BoxLock.Locked(box, it.m_shared.m_name) ? SlotFav : (Color?)null);
            }
        }

        private static void Frame(InventoryElement e, Color? c)
        {
            Transform f = e.transform.Find("ev_fav");
            if (c == null)
            {
                if (f != null && f.gameObject.activeSelf) f.gameObject.SetActive(false);
                return;
            }
            if (f == null)
            {
                var go = new GameObject("ev_fav", typeof(RectTransform));
                go.transform.SetParent(e.transform, false);
                var rt = (RectTransform)go.transform;
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = rt.offsetMax = Vector2.zero;
                Bar(go.transform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -2), Vector2.zero);
                Bar(go.transform, new Vector2(0, 0), new Vector2(1, 0), Vector2.zero, new Vector2(0, 2));
                Bar(go.transform, new Vector2(0, 0), new Vector2(0, 1), Vector2.zero, new Vector2(2, 0));
                Bar(go.transform, new Vector2(1, 0), new Vector2(1, 1), new Vector2(-2, 0), Vector2.zero);
                f = go.transform;
            }
            if (!f.gameObject.activeSelf) f.gameObject.SetActive(true);
            foreach (Image img in f.GetComponentsInChildren<Image>(true))
                if (img.color != c.Value) img.color = c.Value;
        }

        private static void Bar(Transform parent, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax)
        {
            var go = new GameObject("bar", typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = aMin;
            rt.anchorMax = aMax;
            rt.offsetMin = oMin;
            rt.offsetMax = oMax;
            Image img = go.GetComponent<Image>();
            img.raycastTarget = false;
        }
    }

    [HarmonyPatch(typeof(InventoryGui), "Update")]
    public static class BoxUi_InventoryGui_Update
    {
        private static void Postfix(InventoryGui __instance)
        {
            try
            {
                if (!InventoryGui.IsVisible()) { BoxUi.Mode = BoxUi.ClickMode.None; return; }
                BoxUi.Refresh(__instance);
            }
            catch (Exception e) { FirstN.Log("box.ui", 3, "[Everheim/箱] ボタンで落ちた: " + e.Message); }
        }

        /// <summary>Update の途中で例外が出ると後置きが走らずボタンが出ない。ボタンだけ更新し、例外はそのまま返す（バニラと同じくログに出る）。</summary>
        private static Exception Finalizer(InventoryGui __instance, Exception __exception)
        {
            if (__exception == null) return null;
            try { BoxUi.UpdateFailed(__instance, __exception); } catch { }
            return __exception;
        }
    }

    [HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.Show))]
    public static class BoxUi_InventoryGui_Show
    {
        /// <summary>
        /// バニラの Show は SetupCrafting（作成の一覧づくり）の後で箱を m_currentContainer に入れる。一覧づくりでどこかの mod が落ちると
        /// 箱が入らず、箱を開けても中身の板が出ない。残りの手順を済ませて例外を飲み込む（画面が開いていないときは返す）。
        /// </summary>
        private static Exception Finalizer(InventoryGui __instance, Container container, Exception __exception)
        {
            if (__exception == null) return null;
            try { return BoxUi.FinishShow(__instance, container, __exception) ? null : __exception; }
            catch { return __exception; }
        }
    }

    [HarmonyPatch(typeof(InventoryGrid), "UpdateGui")]
    public static class BoxUi_InventoryGrid_UpdateGui
    {
        private static void Postfix(InventoryGrid __instance)
        {
            try { BoxUi.Marks(__instance); }
            catch (Exception e) { FirstN.Log("box.marks", 3, "[Everheim/箱] お気に入りの枠で落ちた: " + e.Message); }
        }
    }
}
