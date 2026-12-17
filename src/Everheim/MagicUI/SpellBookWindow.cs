using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Everheim.MagicUI
{
    /// <summary>
    /// 呪文帳の窓（2026-11-23・設計 9・10・23・24）。上に2つの頁:
    ///   習得   … 習得した魔法を属性ごとに羊皮紙のマスで並べる。押すと右に大きく出る。いま撃つ魔法は金の縁。
    ///   ホイール … 左にホイールの枠（中央の五芒星の周り）、右に習得した魔法。右から枠へドラッグ＆ドロップではめる。
    ///             枠から別の枠へ落とすと入れ替え、枠から外へ落とす・枠を右クリックで外す。
    ///             2026-11-27: DaD 式（[306_DualSpell] Enabled）なら、左クリックの魔法と右クリックの魔法のホイールを横に並べる（MagicSides）。
    ///             左右をまたいで落とすと入れ替え。一覧からは左右どちらにも置ける（同じ魔法を両方に置ける）。
    /// 見た目は Dark and Darker の魔術の画面（左に五角の台と周りの5マス・右に段ごとの縦の並び・黒い地と金の線）に寄せた。
    /// </summary>
    public static partial class SpellBookWindow
    {
        public const string PageList = "book", PageSet = "set";
        internal const float W = 1180f, H = 700f;

        private static GameObject _win;
        private static RectTransform _body;
        private static string _page = PageList;
        private static string _sel;
        private static TextMeshProUGUI _hover;
        private static bool _rebuildLater;

        public static bool IsOpen() => _win != null && _win.activeSelf;

        /// <summary>呪文帳を使ったとき。持ち物の画面の上に開く。</summary>
        public static void Open(string page = null)
        {
            InventoryGui g = InventoryGui.instance;
            if (g == null || Player.m_localPlayer == null) return;
            if (!InventoryGui.IsVisible()) g.Show(null);
            if (page != null) _page = page;
            // スキルの窓（能力値・技・スキル開放）は閉じる。前は呪文帳がそれらの上に残り、下の窓が押せなかった（2026-11-23 通し試験で見つけた）
            try { if (g.IsSkillsPanelOpen) g.m_skillsDialog.OnClose(); Everheim.SkillLoadout.Close(); Everheim.SkillUnlock.Close(); } catch (Exception) { }
            try
            {
                if (_win == null) _win = Build(g.transform, false);
                _win.SetActive(true);
                _win.transform.SetAsLastSibling();
                Refresh();
                Plugin.Log.LogInfo($"{MagicLink.Tag} 呪文帳を開いた（{_page}・習得 {MagicLink.Learned(Player.m_localPlayer).Count}）");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{MagicLink.Tag} 呪文帳を開けなかった: {e}"); Close(); }
        }

        public static void Close()
        {
            if (_win != null) _win.SetActive(false);
            MagicDrag.Cancel();
        }

        /// <summary>窓を組む（preview は起動せずに描くとき＝閉じるボタンの動作だけ違う）。</summary>
        internal static GameObject Build(Transform parent, bool preview)
        {
            GameObject win = MagicUiKit.Node("everheim_magicbook", parent);
            MagicUiKit.PlaceC(win, parent, 0, 0, W, H);
            if (!preview)
            {
                // 他の mod の画面（VNEI・持ち物の頁の札など）は描く順番を上げていて、持ち物の画面の子に置くだけだと窓の上に重なり、押しもそちらへ抜けた（2026-11-23 の通し試験の画面写真で見つけた）
                Canvas cv = win.AddComponent<Canvas>();
                cv.overrideSorting = true;
                cv.sortingOrder = 30000;
                win.AddComponent<GraphicRaycaster>();
            }
            Image ink = MagicUiKit.Img("ink", win.transform, null, MagicUiKit.Ink, true);   // 後ろの持ち物の画面へ押しが抜けない
            MagicUiKit.Fill(ink.rectTransform);
            Image vig = MagicUiKit.Img("smoke", win.transform, MagicUiKit.Vignette(), Color.white);
            MagicUiKit.Fill(vig.rectTransform);
            MagicUiKit.Line("line_top", win.transform, 60f, 64f, W - 120f, MagicUiKit.GoldDim);
            MagicUiKit.Line("line_bottom", win.transform, 60f, H - 18f, W - 120f, MagicUiKit.GoldDim);
            var body = MagicUiKit.Node("body", win.transform);
            MagicUiKit.Place(body, win.transform, 0, 70f, W, H - 90f);
            _body = (RectTransform)body.transform;
            _win = win;
            return win;
        }

        internal static void Refresh()
        {
            if (_win == null) return;
            foreach (Transform t in _win.transform.Cast<Transform>().ToList())
                if (t.name.StartsWith("tab_") || t.name == "close") UnityEngine.Object.Destroy(t.gameObject);
            foreach (Transform t in _body.Cast<Transform>().ToList()) UnityEngine.Object.Destroy(t.gameObject);
            bool ja = MagicUiKit.Ja();
            Tab("tab_list", ja ? "習得" : "Learned", PageList, W / 2f - 220f);
            Tab("tab_set", ja ? "ホイール" : "Wheel", PageSet, W / 2f);
            Tab("tab_path", ja ? "導線" : "Path", PagePath, W / 2f + 220f);
            Button close = TextButton("close", _win.transform, "×", 34f, MagicUiKit.TextDim, Close);
            MagicUiKit.Place(close.gameObject, _win.transform, W - 70f, 14f, 44f, 44f);
            Player p = Player.m_localPlayer;
            List<MagicEntry> learned = MagicLink.Learned(p);
            if (_page == PageSet) BuildSet(p, learned);
            else if (_page == PagePath) BuildPath(p);
            else BuildList(p, learned);
        }

        internal static void RefreshLater() => _rebuildLater = true;

        private static void Tab(string name, string label, string page, float cx)
        {
            bool on = _page == page;
            Button b = TextButton(name, _win.transform, label, 26f, on ? MagicUiKit.Gold : MagicUiKit.TextDim, () => { _page = page; _guideItem = null; Refresh(); });
            MagicUiKit.PlaceC(b.gameObject, _win.transform, cx - W / 2f, H / 2f - 36f, 200f, 44f);
            if (on)
            {
                Image star = MagicUiKit.Img("mark", b.transform, MagicUiKit.Pentagram(), MagicUiKit.Gold);
                MagicUiKit.PlaceC(star.gameObject, b.transform, -label.Length * 13f - 22f, 0, 26f, 26f);
            }
        }

        internal static Button TextButton(string name, Transform parent, string label, float size, Color c, Action onClick)
        {
            GameObject go = MagicUiKit.Node(name, parent);
            Image hit = go.AddComponent<Image>();
            hit.color = new Color(0, 0, 0, 0);
            Button b = go.AddComponent<Button>();
            b.transition = Selectable.Transition.None;
            b.onClick.AddListener(() => onClick?.Invoke());
            TextMeshProUGUI t = MagicUiKit.Text("label", go.transform, label, size, c, TextAlignmentOptions.Center);
            MagicUiKit.Fill(t.rectTransform);
            return b;
        }

        // ------------------------------------------------ 習得の頁

        private static void BuildList(Player p, List<MagicEntry> learned)
        {
            bool ja = MagicUiKit.Ja();
            string active = MagicLink.GetActive(p);
            string active2 = MagicSides.RightOn ? MagicSides.GetActive(p, MagicSides.Right) : null;   // 右クリックの魔法も金の縁（2026-11-27）
            const float leftW = 760f, tile = 64f, step = 84f;
            int perRow = (int)((leftW - 60f) / step);
            // 左: 属性ごとの段（多ければ縦に送る）
            float contentH = 0f;
            var groups = learned.GroupBy(e => e.Element).OrderBy(gr => Array.IndexOf(ElementLook.Order, gr.Key)).ToList();
            foreach (var gr in groups) contentH += 44f + Mathf.Ceil(gr.Count() / (float)perRow) * step + 12f;
            RectTransform content = ScrollArea(_body, "list", 40f, 10f, leftW, _body.rect.height > 0 ? _body.rect.height - 20f : H - 110f, contentH);
            float y = 0f;
            foreach (var gr in groups)
            {
                Color ec = ElementLook.ColorOf(gr.Key);
                TextMeshProUGUI head = MagicUiKit.Text("head_" + gr.Key, content, ElementLook.NameOf(gr.Key, ja), 22f, ec, TextAlignmentOptions.Left);
                MagicUiKit.Place(head.gameObject, content, 20f, y, 200f, 32f);
                MagicUiKit.Line("rule_" + gr.Key, content, 20f, y + 34f, leftW - 60f, MagicUiKit.GoldDim * 0.8f);
                y += 44f;
                int i = 0;
                foreach (MagicEntry e in gr)
                {
                    float x = 20f + (i % perRow) * step + (step - tile) / 2f;
                    float yy = y + (i / perRow) * step + (step - tile) / 2f;
                    bool lit = e.Id == active || (active2 != null && e.Id == active2);
                    GameObject t = MagicUiKit.SpellTile("spell_" + e.Id, content, e, tile, false, lit);
                    MagicUiKit.Place(t, content, x, yy, tile, tile);
                    string id = e.Id;
                    AddClick(t, tile, () => { _sel = id; Refresh(); });
                    if (_sel == e.Id && !lit)
                    {
                        Image f = MagicUiKit.Img("sel", t.transform, MagicUiKit.EmptyFrame(), MagicUiKit.TextMain);
                        MagicUiKit.PlaceC(f.gameObject, t.transform, 0f, 0f, tile + 6f, tile + 6f);
                    }
                    i++;
                }
                y += Mathf.Ceil(gr.Count() / (float)perRow) * step + 12f;
            }
            if (learned.Count == 0)
            {
                Image g = MagicUiKit.Img("empty", _body, MagicUiKit.Pentagram(), new Color(1, 1, 1, 0.12f));
                MagicUiKit.Place(g.gameObject, _body, 40f + leftW / 2f - 120f, 120f, 240f, 240f);
            }

            // 右: 選んだ魔法（無ければいま撃つ魔法・それも無ければ最初の1つ）
            MagicEntry sel = learned.FirstOrDefault(e => e.Id == _sel) ?? learned.FirstOrDefault(e => e.Id == active) ?? learned.FirstOrDefault();
            float rx = 40f + leftW + 30f, rw = W - rx - 40f;
            Image panel = MagicUiKit.Img("detail_bg", _body, null, new Color(0.065f, 0.062f, 0.058f, 1f));   // 白の 3% はゲームの中で明るい灰色の板に見えた。透けを使わない暗い色に
            MagicUiKit.Place(panel.gameObject, _body, rx, 10f, rw, 560f);
            if (sel == null) return;
            Image glow = MagicUiKit.Img("detail_glow", _body, MagicUiKit.Glow(), new Color(1f, 0.80f, 0.45f, 0.22f));
            MagicUiKit.Place(glow.gameObject, _body, rx + rw / 2f - 170f, 10f, 340f, 340f);
            GameObject big = MagicUiKit.SpellTile("detail_tile", _body, sel, 128f, true, sel.Id == active);
            MagicUiKit.Place(big, _body, rx + rw / 2f, 180f, 0f, 0f);
            TextMeshProUGUI name = MagicUiKit.Text("detail_name", _body, sel.Name(ja), 30f, MagicUiKit.TextMain, TextAlignmentOptions.Center);
            name.enableAutoSizing = true; name.fontSizeMin = 16f; name.fontSizeMax = 30f;   // 長い名前が窓の外へはみ出した（Staff of Embers）
            MagicUiKit.Place(name.gameObject, _body, rx, 296f, rw, 48f);
            MagicUiKit.Line("detail_rule", _body, rx + 40f, 348f, rw - 80f, MagicUiKit.GoldDim);
            string els = sel.Elements != null ? string.Join(ja ? "・" : " / ", sel.Elements.Select(x => ElementLook.NameOf(x, ja))) : ElementLook.NameOf(sel.Element, ja);
            Row("detail_el", rx, 366f, rw, ja ? "属性" : "Element", els, ElementLook.ColorOf(sel.Element));
            string tier = MagicLink.TierLabel(sel.Tier, sel.TierName, ja);
            if (tier != null) Row("detail_tier", rx, 404f, rw, ja ? "段" : "Tier", tier, MagicUiKit.TextMain);
            Row("detail_slot", rx, 442f, rw, ja ? "ホイール" : "Wheel", WheelSlotText(p, sel.Id, ja), MagicUiKit.TextMain);
            // どの杖（巻物）の魔法か（2026-11-25 作者「どの杖がどの魔法を使えるのかをはっきりさせるべき」・MagicNames.cs）
            if (!string.IsNullOrEmpty(sel.StaffName) && sel.StaffName != sel.Name(ja))
                Row("detail_staff", rx, 480f, rw, sel.Kind == "Scroll" ? (ja ? "巻物" : "Scroll") : (ja ? "杖" : "Staff"), sel.StaffName, MagicUiKit.TextMain);
            // 召喚の必要コストと、出している合計／持てるコスト（2026-11-30 作者「全てのmobに対しての必要コストの明記が必要だね」）
            string cost = MagicLink.SummonCostRow(sel, ja);
            if (cost != null)
            {
                Row("detail_cost", rx, 510f, rw, ja ? "必要コスト" : "Cost", cost, MagicUiKit.Gold);
                string use = MagicLink.SummonUse(p);
                if (use != null) Row("detail_use", rx, 538f, rw, ja ? "召喚コスト" : "In use", use, MagicUiKit.TextMain);
            }
        }

        /// <summary>習得の頁の「ホイール」の値: 1つだけなら枠の番号、左右2つなら「左 2・右 5」。どこにも無ければ「—」。</summary>
        private static string WheelSlotText(Player p, string id, bool ja)
        {
            int l = Array.IndexOf(MagicWheelStore.Get(p, MagicSides.Left), id);
            if (!MagicSides.RightOn) return l >= 0 ? (l + 1).ToString() : "—";
            int r = Array.IndexOf(MagicWheelStore.Get(p, MagicSides.Right), id);
            var parts = new List<string>();
            if (l >= 0) parts.Add((ja ? "左 " : "L ") + (l + 1));
            if (r >= 0) parts.Add((ja ? "右 " : "R ") + (r + 1));
            return parts.Count == 0 ? "—" : string.Join(ja ? "・" : " / ", parts.ToArray());
        }

        private static void Row(string name, float x, float y, float w, string label, string value, Color vc)
        {
            TextMeshProUGUI l = MagicUiKit.Text(name + "_l", _body, label, 20f, MagicUiKit.TextDim, TextAlignmentOptions.Left);
            MagicUiKit.Place(l.gameObject, _body, x + 40f, y, w / 2f - 40f, 30f);
            TextMeshProUGUI v = MagicUiKit.Text(name + "_v", _body, value, 20f, vc, TextAlignmentOptions.Right);
            v.enableAutoSizing = true; v.fontSizeMin = 11f; v.fontSizeMax = 20f;   // 杖の名前（堕ちたヴァルキリーのトーテム）が欄からはみ出さない
            MagicUiKit.Place(v.gameObject, _body, x + w / 2f, y, w / 2f - 40f, 30f);
        }

        private static void AddClick(GameObject t, float size, Action onClick)
        {
            Image hit = t.AddComponent<Image>();
            hit.color = new Color(0, 0, 0, 0);
            Button b = t.AddComponent<Button>();
            b.transition = Selectable.Transition.None;
            b.onClick.AddListener(() => onClick());
        }

        /// <summary>縦に送れる区画（ホイールで送る）。返すのは中身の板（左上から置く）。</summary>
        private static RectTransform ScrollArea(Transform parent, string name, float x, float y, float w, float h, float contentH)
        {
            GameObject view = MagicUiKit.Node(name, parent);
            MagicUiKit.Place(view, parent, x, y, w, h);
            Image hit = view.AddComponent<Image>();
            hit.color = new Color(0, 0, 0, 0);
            view.AddComponent<RectMask2D>();
            GameObject content = MagicUiKit.Node("content", view.transform);
            RectTransform crt = MagicUiKit.Place(content, view.transform, 0, 0, w, Mathf.Max(h, contentH));
            ScrollRect sr = view.AddComponent<ScrollRect>();
            sr.content = crt;
            sr.horizontal = false;
            sr.vertical = true;
            sr.movementType = ScrollRect.MovementType.Clamped;
            sr.scrollSensitivity = 40f;
            sr.viewport = (RectTransform)view.transform;
            return crt;
        }

        // ------------------------------------------------ ホイールの頁

        private static void BuildSet(Player p, List<MagicEntry> learned)
        {
            bool ja = MagicUiKit.Ja();
            bool pair = MagicSides.RightOn;
            string[] slots = MagicWheelStore.Get(p, MagicSides.Left);
            string[] slotsR = pair ? MagicWheelStore.Get(p, MagicSides.Right) : new string[0];
            float bodyH = H - 90f;

            // 左: ホイールの枠（五角の台と五芒星の周りに枠）。DaD 式なら左クリックと右クリックの2つを横に並べる（2026-11-27）
            float cy = bodyH / 2f - 6f;
            if (!pair)
            {
                BuildSetWheel(p, learned, MagicSides.Left, slots, 330f, cy, 215f, 74f, 1f, ja);
                _hover = MagicUiKit.Text("hover_name", _body, "", 22f, MagicUiKit.TextMain, TextAlignmentOptions.Center);
                MagicUiKit.Place(_hover.gameObject, _body, 330f - 180f, cy + 215f + 56f, 360f, 32f);
            }
            else
            {
                const float radius = 122f, tile = 54f;
                BuildSetWheel(p, learned, MagicSides.Left, slots, 180f, cy + 10f, radius, tile, 0.56f, ja);
                BuildSetWheel(p, learned, MagicSides.Right, slotsR, 525f, cy + 10f, radius, tile, 0.56f, ja);
                _hover = MagicUiKit.Text("hover_name", _body, "", 22f, MagicUiKit.TextMain, TextAlignmentOptions.Center);
                MagicUiKit.Place(_hover.gameObject, _body, 20f, cy + 10f + radius + 54f, 660f, 32f);
            }

            // 右: 習得した魔法（属性ごとに縦に並べる・DaD の段ごとの列に倣う）
            float rx = 700f, rw = W - rx - 40f, small = 56f, step = 72f;
            int perRow = Mathf.Max(1, (int)((rw - 70f) / step));
            var groups = learned.GroupBy(e => e.Element).OrderBy(gr => Array.IndexOf(ElementLook.Order, gr.Key)).ToList();
            float contentH = groups.Sum(gr => 36f + Mathf.Ceil(gr.Count() / (float)perRow) * step + 6f);
            // 下: はめた召喚ごとの封印の量（2026-11-24）。その分だけ一覧を縮める（左右どちらにはめた召喚も）
            List<MagicEntry> sealRows = SealTargets(p, slots.Concat(slotsR).ToArray(), learned);
            float sealH = SealBlockHeight(sealRows.Count);
            RectTransform content = ScrollArea(_body, "spells", rx, 10f, rw, bodyH - 30f - sealH, contentH);
            BuildSealBlock(p, sealRows, rx, bodyH - 20f - sealH, rw);
            float y = 0f;
            foreach (var gr in groups)
            {
                TextMeshProUGUI head = MagicUiKit.Text("head_" + gr.Key, content, ElementLook.NameOf(gr.Key, ja), 19f, ElementLook.ColorOf(gr.Key), TextAlignmentOptions.Left);
                MagicUiKit.Place(head.gameObject, content, 8f, y, 160f, 28f);
                MagicUiKit.Line("rule_" + gr.Key, content, 8f, y + 29f, rw - 30f, MagicUiKit.GoldDim * 0.7f);
                y += 36f;
                int i = 0;
                foreach (MagicEntry e in gr)
                {
                    float x = 8f + (i % perRow) * step + step / 2f;
                    float yy = y + (i / perRow) * step + step / 2f;
                    bool inWheel = slots.Contains(e.Id) || slotsR.Contains(e.Id);
                    GameObject t = MagicUiKit.SpellTile("spell_" + e.Id, content, e, small, true, false);
                    MagicUiKit.Place(t, content, x - small / 2f, yy - small / 2f, small, small);
                    if (inWheel)
                    {
                        CanvasGroup cg = t.AddComponent<CanvasGroup>();
                        cg.alpha = 0.45f;
                    }
                    Image hit = t.AddComponent<Image>();
                    hit.color = new Color(0, 0, 0, 0);
                    MagicDrag d = t.AddComponent<MagicDrag>();
                    d.Id = e.Id; d.FromSlot = -1; d.Icon = e.Icon != null ? e.Icon : MagicUiKit.Glyph(e.Element, e.Tier); d.Name = e.Name(ja);
                    i++;
                }
                y += Mathf.Ceil(gr.Count() / (float)perRow) * step + 6f;
            }
        }

        /// <summary>
        /// ホイールの頁の1つのホイール（side 0＝左クリック・1＝右クリック）。(cx, cy) は本体の左上から。scale は中央の台と五芒星の大きさ（1＝1つだけのとき）。
        /// 左のホイールの名前は前からの "wheel"（通し試験の台本が wheel/slot_0 で引く）、右は "wheel_r"。
        /// </summary>
        private static void BuildSetWheel(Player p, List<MagicEntry> learned, int side, string[] slots, float cx, float cy, float radius, float tile, float scale, bool ja)
        {
            int n = slots.Length;
            string active = MagicSides.GetActive(p, side);
            GameObject wheel = MagicUiKit.Node(side == MagicSides.Right ? "wheel_r" : "wheel", _body);
            MagicUiKit.Place(wheel, _body, cx, cy, 0f, 0f);
            Image rays = MagicUiKit.Img("rays", wheel.transform, MagicUiKit.Glow(), new Color(1f, 0.78f, 0.40f, 0.16f));
            MagicUiKit.PlaceC(rays.gameObject, wheel.transform, 0, 0, radius * 2.6f, radius * 2.6f);
            Image ring = MagicUiKit.Img("ring", wheel.transform, MagicUiKit.Ring(0.80f), new Color(0.55f, 0.55f, 0.55f, 0.35f));
            MagicUiKit.PlaceC(ring.gameObject, wheel.transform, 0, 0, radius * 2.2f, radius * 2.2f);
            Image pent = MagicUiKit.Img("pentagon", wheel.transform, MagicUiKit.Pentagon(), Color.white);
            MagicUiKit.PlaceC(pent.gameObject, wheel.transform, 0, 0, 230f * scale, 230f * scale);
            Image glow = MagicUiKit.Img("center_glow", wheel.transform, MagicUiKit.Glow(), new Color(1f, 0.80f, 0.45f, 0.45f));
            MagicUiKit.PlaceC(glow.gameObject, wheel.transform, 0, 0, 170f * scale, 170f * scale);
            Image star = MagicUiKit.Img("pentagram", wheel.transform, MagicUiKit.Pentagram(), Color.white);
            MagicUiKit.PlaceC(star.gameObject, wheel.transform, 0, 0, 104f * scale, 104f * scale);
            if (MagicSides.RightOn)   // どちらのクリックのホイールか（上にマウスの印）
            {
                Image m = MagicUiKit.Img("mouse", wheel.transform, MagicUiKit.Mouse(side), Color.white);
                MagicUiKit.PlaceC(m.gameObject, wheel.transform, 0, radius + tile * 0.67f + 36f, 56f, 56f);
            }
            for (int i = 0; i < n; i++)
            {
                float a = Mathf.PI / 2f - i * Mathf.PI * 2f / n;
                Vector2 pos = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius;
                MagicEntry e = slots[i] != null ? (learned.FirstOrDefault(x => x.Id == slots[i]) ?? MagicLink.Find(p, slots[i])) : null;
                GameObject t = MagicUiKit.SpellTile("slot_" + i, wheel.transform, e, tile, true, e != null && e.Id == active);
                MagicUiKit.PlaceC(t, wheel.transform, pos.x, pos.y, tile, tile);
                Image back = t.AddComponent<Image>();
                back.color = new Color(0, 0, 0, 0);
                MagicDrop drop = t.AddComponent<MagicDrop>();
                drop.Side = side;
                drop.Slot = i;
                drop.Back = back;
                drop.Hover = new Color(1f, 0.85f, 0.5f, 0.18f);
                drop.Name = e?.Name(ja);
                if (e != null)
                {
                    MagicDrag d = t.AddComponent<MagicDrag>();
                    d.Id = e.Id; d.FromSide = side; d.FromSlot = i; d.Icon = e.Icon != null ? e.Icon : MagicUiKit.Glyph(e.Element, e.Tier);
                }
            }
        }

        internal static void ShowHover(string name)
        {
            if (_hover != null) _hover.text = name ?? "";
        }

        internal static Transform Root => _win != null ? _win.transform : null;

        internal static void Tick()
        {
            KeyTick();
            if (IsOpen() && !InventoryGui.IsVisible()) Close();
            MagicDrag.Tick();
            if (_rebuildLater && MagicDrag.Current == null)
            {
                _rebuildLater = false;
                if (IsOpen()) { try { Refresh(); } catch (Exception e) { FirstN.Log("mui_refresh", 3, $"{MagicLink.Tag} 呪文帳を作り直せなかった: {e.Message}"); } }
            }
        }

        /// <summary>BookKey（既定 F7）で開く・閉じる。呪文帳を持っていなくても開く（2026-11-23 作者「キー1つで開くようにもしておいて。」）。</summary>
        private static void KeyTick()
        {
            if (!MagicUiConfig.On) return;
            KeyCode k = MagicUiConfig.BookKey?.Value ?? KeyCode.None;
            if (k == KeyCode.None || !Everheim.TestInput.GetKeyDown(k)) return;
            if (IsOpen())
            {
                Close();
                if (InventoryGui.IsVisible()) InventoryGui.instance.Hide();
                Plugin.Log.LogInfo($"{MagicLink.Tag} 呪文帳をキーで閉じた（{k}）");
                return;
            }
            Player p = Player.m_localPlayer;
            if (p == null || p.IsDead() || p.InCutscene() || p.IsTeleporting()) return;
            if ((Chat.instance != null && Chat.instance.HasFocus()) || Console.IsVisible() || TextInput.IsVisible() || Menu.IsVisible()
                || Minimap.IsOpen() || StoreGui.IsVisible() || UnifiedPopup.IsVisible() || Hud.IsPieceSelectionVisible() || MagicWheelHud.IsOpen) return;
            Plugin.Log.LogInfo($"{MagicLink.Tag} 呪文帳をキーで開く（{k}）");
            Open(PageList);
        }

        public static readonly string UiLabTitle = "呪文帳（習得の頁）";
        public static readonly string UiLabHost = MagicUiPreview.Host;
        /// <summary>tools/ui_lab の画面: 呪文帳の習得の頁。</summary>
        public static GameObject UiLabPreview(RectTransform host) => MagicUiPreview.Draw(host, "book");

        /// <summary>起動せずに描くとき（MagicUiPreview）。</summary>
        internal static GameObject BuildPreview(Transform parent, string page, string selected)
        {
            _win = null;
            _page = page;
            _sel = selected;
            GameObject w = Build(parent, true);
            Refresh();
            return w;
        }
    }

    /// <summary>つかめる魔法（右の一覧のマス・ホイールの枠）。</summary>
    internal sealed class MagicDrag : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler, IPointerEnterHandler, IPointerExitHandler
    {
        public string Id;
        public int FromSide = -1;   // 0＝左のホイール・1＝右のホイール・-1＝一覧
        public int FromSlot = -1;
        public Sprite Icon;
        public string Name;
        internal bool Dropped;

        internal static MagicDrag Current;
        private static GameObject _ghost;

        public void OnBeginDrag(PointerEventData ev)
        {
            if (ev.button != PointerEventData.InputButton.Left || string.IsNullOrEmpty(Id)) return;
            Dropped = false;
            Current = this;
            Transform root = SpellBookWindow.Root;
            if (root == null) return;
            _ghost = MagicUiKit.SpellTile("drag", root, new MagicEntry { Id = Id, Icon = Icon }, 64f, false, false);
            foreach (Graphic g in _ghost.GetComponentsInChildren<Graphic>(true)) g.raycastTarget = false;
            CanvasGroup cg = _ghost.AddComponent<CanvasGroup>();
            cg.blocksRaycasts = false;
            cg.alpha = 0.9f;
            _ghost.transform.SetAsLastSibling();
            OnDrag(ev);
        }

        public void OnDrag(PointerEventData ev)
        {
            if (Current == this && _ghost != null) _ghost.transform.position = new Vector3(ev.position.x, ev.position.y, _ghost.transform.position.z);
        }

        public void OnEndDrag(PointerEventData ev)
        {
            if (Current != this) return;
            Current = null;
            Kill();
            if (!Dropped && FromSlot >= 0) MagicWheelStore.Put(Player.m_localPlayer, FromSide, FromSlot, null, -1, -1);   // 枠から外へ＝外す
            SpellBookWindow.RefreshLater();
        }

        public void OnPointerEnter(PointerEventData ev) { if (Current == null) SpellBookWindow.ShowHover(Name); }
        public void OnPointerExit(PointerEventData ev) { if (Current == null) SpellBookWindow.ShowHover(""); }

        private static void Kill()
        {
            if (_ghost != null) Destroy(_ghost);
            _ghost = null;
        }

        internal static void Cancel() { Current = null; Kill(); }

        internal static void Tick()
        {
            if (_ghost != null && (!SpellBookWindow.IsOpen() || !Input.GetMouseButton(0))) Cancel();
        }
    }

    /// <summary>落とせる枠。右クリックで外す。</summary>
    internal sealed class MagicDrop : MonoBehaviour, IDropHandler, IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler
    {
        public int Side;   // 0＝左のホイール・1＝右のホイール
        public int Slot;
        public Image Back;
        public Color Hover;
        public string Name;

        public void OnDrop(PointerEventData ev)
        {
            MagicDrag d = MagicDrag.Current;
            if (d == null) return;
            d.Dropped = true;
            if (Back != null) Back.color = new Color(0, 0, 0, 0);
            if (d.FromSlot == Slot && d.FromSide == Side) return;
            MagicWheelStore.Put(Player.m_localPlayer, Side, Slot, d.Id, d.FromSlot >= 0 ? d.FromSide : -1, d.FromSlot);
            SpellBookWindow.RefreshLater();
        }

        public void OnPointerEnter(PointerEventData ev)
        {
            if (MagicDrag.Current != null && Back != null) Back.color = Hover;
            if (MagicDrag.Current == null) SpellBookWindow.ShowHover(Name);
        }

        public void OnPointerExit(PointerEventData ev)
        {
            if (Back != null) Back.color = new Color(0, 0, 0, 0);
            if (MagicDrag.Current == null) SpellBookWindow.ShowHover("");
        }

        public void OnPointerClick(PointerEventData ev)
        {
            if (ev.button != PointerEventData.InputButton.Right || MagicDrag.Current != null) return;
            MagicWheelStore.Put(Player.m_localPlayer, Side, Slot, null, -1, -1);
            SpellBookWindow.RefreshLater();
        }
    }

    /// <summary>呪文帳を使うと一覧を開く（袋としては開かない・設計 23）。</summary>
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.UseItem))]
    [HarmonyPriority(Priority.First)]
    internal static class MagicBook_UseItem
    {
        private static bool Prefix(Humanoid __instance, ItemDrop.ItemData item)
        {
            try
            {
                if (!MagicUiConfig.On || item?.m_dropPrefab == null || __instance != Player.m_localPlayer) return true;
                string n = item.m_dropPrefab.name;
                if (!(MagicUiConfig.SpellBookItems?.Value ?? "").Split(',').Any(s => s.Trim().Equals(n, StringComparison.OrdinalIgnoreCase))) return true;
                SpellBookWindow.Open(SpellBookWindow.PageList);
                return false;
            }
            catch (Exception e) { FirstN.Log("mui_use", 3, $"{MagicLink.Tag} 呪文帳を使ったときに落ちた: {e.Message}"); return true; }
        }
    }
}
