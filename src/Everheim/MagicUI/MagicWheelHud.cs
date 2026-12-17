using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim.MagicUI
{
    /// <summary>
    /// Q のホイール（2026-11-23・設計 11）。
    ///   ・Q を押している間、画面の中央（3×3に割った中央のマス＝画面の 1/9）にホイールを開く。
    ///   ・開いている間はマウスで視点を回さず、マウスの動きでホイールの中のカーソルを動かす。
    ///   ・離したとき、カーソルが乗っている枠の魔法をその側の魔法にする。
    /// 2026-11-27（DaD 式・MagicSides）: 左クリックの魔法のホイールと右クリックの魔法のホイールを横に並べる（右は DaD 式の設定が on のときだけ）。
    ///   ・開いたときは左のホイールを操作する。Q を押したまま右クリック（ガードのボタン）で右へ、左クリック（攻撃のボタン）で左へ移る。
    ///     操作していない方は暗くする。移るとカーソルはそのホイールの真ん中に戻る。
    ///   ・真ん中は「解除」。一度枠の輪へ出てから真ん中へ戻して離すと、その側の魔法を外す（左は杖に元から付いている魔法・右は右クリックがガードに戻る）。
    ///     開いてすぐ（輪へ出ないまま）離したときは何もしない（押し間違いで外さない）。
    /// バニラのホイール（Valheim.UI.RadialBase）から流用したもの: 開いている間の入力の止め方。
    ///   Hud.InRadial() が true を返すと、PlayerController が視点・攻撃・ガード・跳ぶ・回避・しゃがむを止める（歩くのは止めない）。
    ///   開いている間だけ InRadial を true にする（MagicWheel_InRadial）。止まった攻撃とガードのボタンを、左右の切り替えに使う。
    /// 絵は呪文帳と同じ DaD 風の部品（五芒星・羊皮紙のマス）で描く。
    /// </summary>
    public static class MagicWheelHud
    {
        /// <summary>真ん中（解除）の半径（ホイールの半径を 1 とする）。</summary>
        internal const float CenterR = 0.28f;
        /// <summary>2つのホイールの間（ホイールの直径に対する割合）。</summary>
        internal const float GapFrac = 0.10f;
        /// <summary>操作していない方のホイールの明るさ。</summary>
        internal const float DimAlpha = 0.42f;

        private static GameObject _root;
        private static RectTransform _area, _cursor;
        private static readonly RectTransform[] _wheel = new RectTransform[2];
        private static readonly RectTransform[] _sel = new RectTransform[2];
        private static readonly CanvasGroup[] _group = new CanvasGroup[2];
        private static readonly Image[] _clear = new Image[2];
        private static readonly Image[] _clearGlow = new Image[2];
        private static readonly TextMeshProUGUI[] _name = new TextMeshProUGUI[2];
        private static readonly List<Image>[] _tiles = { new List<Image>(), new List<Image>() };
        private static readonly string[][] _slots = { new string[0], new string[0] };
        private static readonly bool[] _armed = new bool[2];
        private static Vector2 _cur;   // 操作しているホイールの中心からのカーソル（ホイールの半径を 1 とする）
        private static int _side;      // 操作しているホイール（0＝左・1＝右）
        private static int _hover = -2; // 乗っている枠（-1＝真ん中・-2＝まだ決めていない）
        private static List<MagicEntry> _learned;
        private static bool _open, _pair;
        private static float _R = 180f;

        public static bool IsOpen => _open;

        // ------------------------------------------------ 判断（ゲームの外で試験する）

        /// <summary>カーソルの位置から枠を選ぶ（真ん中の近くは -1）。0 番が真上で時計回り。</summary>
        public static int SlotAt(Vector2 cur, int n)
        {
            if (cur.magnitude < CenterR || n <= 0) return -1;
            float ang = Mathf.Atan2(cur.x, cur.y) * Mathf.Rad2Deg;   // 上が 0・右が 90
            if (ang < 0f) ang += 360f;
            float seg = 360f / n;
            return Mathf.FloorToInt(Mathf.Repeat(ang + seg / 2f, 360f) / seg) % n;
        }

        /// <summary>
        /// 離したときに何をするか。x, y＝操作しているホイールの中心からのカーソル（半径 1）。armed＝開いてから一度でも枠の輪へ出たか。
        /// 戻り値: 0＝何もしない・1＝その側に id をはめる・2＝その側を外す（解除）。
        /// </summary>
        internal static int Release(float x, float y, bool armed, string[] slots, out string id)
        {
            id = null;
            if (slots == null) return 0;
            int i = SlotAt(new Vector2(x, y), slots.Length);
            if (i < 0) return armed ? 2 : 0;
            if (slots[i] == null) return 0;
            id = slots[i];
            return 1;
        }

        /// <summary>
        /// 開いている間に押されたボタンで、操作するホイールを決める。pair＝右のホイールがあるか。
        /// 右（ガード）だけ押した → 右・左（攻撃）だけ押した → 左・両方か、どちらも押していない → そのまま。右が無ければいつも左。
        /// </summary>
        internal static int SideAfter(int side, bool pair, bool leftDown, bool rightDown)
        {
            if (!pair) return MagicSides.Left;
            if (rightDown && !leftDown) return MagicSides.Right;
            if (leftDown && !rightDown) return MagicSides.Left;
            return side == MagicSides.Right ? MagicSides.Right : MagicSides.Left;
        }

        /// <summary>ゲーム本体の ZInput が &lt;Mouse&gt;/delta に掛ける縮み（scaleVector2(x=0.05,y=0.05)・段B）。視点の角度にするための値で、px ではない。</summary>
        internal const float GameMouseScale = 0.05f;

        /// <summary>
        /// ゲームのマウスの動きから、ホイールのカーソルの動き（px）。2026-11-30 作者「詠唱中のカーソル動かす速度を普段の速さと変化ないようにして」。
        /// 前は縮んだ値をそのまま px として使い、20分の1の速さだった。縮みを戻し、視点と同じマウス感度を掛け、画面の高さ（1080 が基準）で手の動きの幅を揃える。
        /// </summary>
        internal static Vector2 CursorPx(Vector2 gameDelta, float mouseSens, int screenHeight)
        {
            return gameDelta * (Mathf.Max(0.05f, mouseSens) / GameMouseScale * Mathf.Max(1f, screenHeight / 1080f));
        }

        /// <summary>カーソルを動かした後に「輪へ出た」を覚えるか。</summary>
        internal static bool ArmAfter(bool armed, Vector2 cur) => armed || cur.magnitude >= CenterR;

        // ------------------------------------------------ 大きさ

        /// <summary>画面の大きさからホイールの辺（px）。1/3 で中央のマスに収まる。</summary>
        public static float SizeFor(float w, float h) => Mathf.Min(w, h) * Fraction();

        /// <summary>2つ並べるときの1つの辺（px）。2つと間が、画面を3×3に割った中央のマスの幅に収まる。</summary>
        public static float PairSizeFor(float w, float h) => Mathf.Min(SizeFor(w, h), w * Fraction() / (2f + GapFrac));

        private static float Fraction() => Mathf.Clamp(MagicUiConfig.WheelFraction?.Value ?? (1f / 3f), 0.15f, 0.9f);

        /// <summary>ホイールの中心の x（板の中心から・px）。</summary>
        private static float CenterXPx(int side) => !_pair ? 0f : (side == MagicSides.Left ? -1f : 1f) * _R * (1f + GapFrac);

        // ------------------------------------------------ 毎こま

        private static bool Blocked()
        {
            Player p = Player.m_localPlayer;
            if (p == null || p.IsDead() || p.InCutscene() || p.IsTeleporting()) return true;
            if ((Chat.instance != null && Chat.instance.HasFocus()) || Console.IsVisible() || TextInput.IsVisible() || Menu.IsVisible()
                || Minimap.IsOpen() || InventoryGui.IsVisible() || StoreGui.IsVisible() || UnifiedPopup.IsVisible() || Hud.IsPieceSelectionVisible()) return true;
            if (Hud.instance != null && Hud.instance.m_radialMenu != null && Hud.instance.m_radialMenu.gameObject.activeSelf) return true;   // バニラのホイールが開いている
            if (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) return true;   // ExtraSlots の Alt+Q（便利枠5・食べ物1）
            return false;
        }

        private static bool ButtonDown(KeyCode mouse, string zbutton)
        {
            if (Everheim.TestInput.GetKeyDown(mouse)) return true;
            try { return ZInput.GetButtonDown(zbutton); } catch (Exception) { return false; }
        }

        internal static void Tick()
        {
            if (!MagicUiConfig.On) { if (_open) Close(false); return; }
            KeyCode k = MagicUiConfig.WheelKey?.Value ?? KeyCode.Q;
            if (!_open)
            {
                if (k != KeyCode.None && Everheim.TestInput.GetKeyDown(k) && !Blocked()) Open();
                return;
            }
            if (Blocked()) { Close(false); return; }
            int side = SideAfter(_side, _pair, ButtonDown(KeyCode.Mouse0, "Attack"), ButtonDown(KeyCode.Mouse1, "Block"));
            if (side != _side) SwitchTo(side);
            Vector2 d = CursorPx(ZInput.GetMouseDelta(), PlayerController.m_mouseSens, Screen.height) + Everheim.TestInput.TakeMouseDelta();
            Move(d * (MagicUiConfig.WheelSensitivity?.Value ?? 1f) / Mathf.Max(1f, _R));
            if (!Everheim.TestInput.GetKey(k)) Close(true);
        }

        private static void Open()
        {
            Player p = Player.m_localPlayer;
            _pair = MagicSides.RightOn;
            _slots[0] = MagicWheelStore.Get(p, MagicSides.Left);
            _slots[1] = _pair ? MagicWheelStore.Get(p, MagicSides.Right) : new string[0];
            _learned = MagicLink.Learned(p);
            if (_root == null) Build(null);
            Fill(p);
            _armed[0] = _armed[1] = false;
            _side = MagicSides.Left;
            _cur = Vector2.zero;
            _hover = -2;
            ShowSide();
            Move(Vector2.zero);
            _root.SetActive(true);
            _open = true;
        }

        private static void SwitchTo(int side)
        {
            _side = side;
            _cur = Vector2.zero;
            _armed[side] = false;
            _hover = -2;
            ShowSide();
            Move(Vector2.zero);
            Plugin.Log?.LogInfo($"{MagicLink.Tag} MAGICWHEEL_SIDE_{MagicSides.SideTag(side)} ホイールの操作を{(side == MagicSides.Right ? "右" : "左")}へ移した");
        }

        private static void Close(bool pick)
        {
            _open = false;
            if (_root != null) _root.SetActive(false);
            if (!pick) return;
            int act = Release(_cur.x, _cur.y, _armed[_side], _slots[_side], out string id);
            if (act == 1) MagicSides.SetActive(Player.m_localPlayer, _side, id);
            else if (act == 2) MagicSides.SetActive(Player.m_localPlayer, _side, null);
        }

        /// <summary>試験用: 左のホイールのカーソルを cur（半径1）に置いて離したのと同じ（ホイールを開かずに・輪へ出た後として）。</summary>
        public static string ReleaseAt(Player p, Vector2 cur) => ReleaseAt(p, MagicSides.Left, cur, true);

        /// <summary>試験用: side のホイールで cur に置いて離したのと同じ。外したときは ""、何もしなかったときは null を返す。</summary>
        public static string ReleaseAt(Player p, int side, Vector2 cur, bool armed)
        {
            int act = Release(cur.x, cur.y, armed, MagicWheelStore.Get(p, side), out string id);
            if (act == 1) { MagicSides.SetActive(p, side, id); return id; }
            if (act == 2) { MagicSides.SetActive(p, side, null); return ""; }
            return null;
        }

        private static void Move(Vector2 delta)
        {
            _cur += delta;
            if (_cur.magnitude > 1f) _cur = _cur.normalized;
            _armed[_side] = ArmAfter(_armed[_side], _cur);
            int h = SlotAt(_cur, _slots[_side].Length);
            if (h != _hover) { _hover = h; Highlight(); }
            if (_cursor != null) _cursor.anchoredPosition = new Vector2(CenterXPx(_side), 0f) + _cur * (_R * 0.92f);
        }

        // ------------------------------------------------ 描く

        /// <summary>ホイールを組む。parent が null ならゲームの画面に自分の Canvas を作る（試しの描画では渡された親）。</summary>
        internal static GameObject Build(Transform parent)
        {
            GameObject root;
            if (parent == null)
            {
                root = new GameObject("everheim_magicwheel", typeof(RectTransform), typeof(Canvas), typeof(CanvasGroup));
                UnityEngine.Object.DontDestroyOnLoad(root);
                Canvas cv = root.GetComponent<Canvas>();
                cv.renderMode = RenderMode.ScreenSpaceOverlay;
                cv.sortingOrder = 30;
                root.GetComponent<CanvasGroup>().blocksRaycasts = false;
            }
            else
            {
                root = MagicUiKit.Node("everheim_magicwheel", parent);
                MagicUiKit.Fill((RectTransform)root.transform);
            }
            GameObject area = MagicUiKit.Node("wheels", root.transform);
            _area = MagicUiKit.PlaceC(area, root.transform, 0, 0, 10f, 10f);
            _root = root;
            return root;
        }

        /// <summary>ホイールの中身を描き直す（開くたび）。</summary>
        private static void Fill(Player p)
        {
            foreach (Transform t in _area.Cast<Transform>().ToList()) UnityEngine.Object.Destroy(t.gameObject);
            for (int s = 0; s < 2; s++) { _tiles[s].Clear(); _wheel[s] = null; _sel[s] = null; _group[s] = null; _clear[s] = null; _clearGlow[s] = null; _name[s] = null; }
            float w, h;
            if (_root.GetComponent<Canvas>() != null) { w = Screen.width; h = Screen.height; }
            else { Rect r = ((RectTransform)_root.transform).rect; w = r.width > 0 ? r.width : 1920f; h = r.height > 0 ? r.height : 1080f; }
            float size = _pair ? PairSizeFor(w, h) : SizeFor(w, h);
            _R = size * 0.5f;
            _area.sizeDelta = new Vector2(_pair ? size * (2f + GapFrac) : size, size);
            for (int s = 0; s < (_pair ? 2 : 1); s++) DrawWheel(p, s, size);
            Image cur = MagicUiKit.Img("cursor", _area, MagicUiKit.Disc(), new Color(1f, 0.92f, 0.70f, 0.95f));
            _cursor = MagicUiKit.PlaceC(cur.gameObject, _area, 0, 0, Mathf.Max(8f, size * 0.03f), Mathf.Max(8f, size * 0.03f));
        }

        private static void DrawWheel(Player p, int side, float size)
        {
            float R = size * 0.5f;
            string[] slots = _slots[side];
            int n = slots.Length;
            string active = MagicSides.GetActive(p, side);
            GameObject go = MagicUiKit.Node(side == MagicSides.Right ? "wheel_r" : "wheel", _area);
            RectTransform wheel = MagicUiKit.PlaceC(go, _area, CenterXPx(side), 0, size, size);
            _wheel[side] = wheel;
            _group[side] = go.AddComponent<CanvasGroup>();

            Image disc = MagicUiKit.Img("disc", wheel, MagicUiKit.Disc(), new Color(0.02f, 0.02f, 0.02f, 0.78f));
            MagicUiKit.PlaceC(disc.gameObject, wheel, 0, 0, size, size);
            Image sel = MagicUiKit.Img("sel", wheel, MagicUiKit.Sector(Mathf.Max(1, n)), new Color(1f, 0.80f, 0.45f, 0.22f));
            _sel[side] = MagicUiKit.PlaceC(sel.gameObject, wheel, 0, 0, size * 0.98f, size * 0.98f);
            Image ring = MagicUiKit.Img("ring", wheel, MagicUiKit.Ring(0.40f), new Color(0.75f, 0.62f, 0.38f, 0.70f));
            MagicUiKit.PlaceC(ring.gameObject, wheel, 0, 0, size, size);
            for (int i = 0; i < n; i++)   // 区切りの細い線
            {
                float a = (i + 0.5f) * 360f / n;
                Image ln = MagicUiKit.Img("div_" + i, wheel, null, new Color(0.75f, 0.62f, 0.38f, 0.35f));
                RectTransform lr = MagicUiKit.PlaceC(ln.gameObject, wheel, 0, 0, 1.5f, R * 0.58f);
                lr.pivot = new Vector2(0.5f, 0f);
                lr.localRotation = Quaternion.Euler(0, 0, -a);
                lr.anchoredPosition = (Vector2)(lr.localRotation * new Vector3(0, R * 0.40f, 0));
            }
            Image glow = MagicUiKit.Img("center_glow", wheel, MagicUiKit.Glow(), new Color(1f, 0.80f, 0.45f, 0.35f));
            MagicUiKit.PlaceC(glow.gameObject, wheel, 0, 0, R * 0.9f, R * 0.9f);
            Image star = MagicUiKit.Img("pentagram", wheel, MagicUiKit.Pentagram(), new Color(1f, 1f, 1f, 0.30f));
            MagicUiKit.PlaceC(star.gameObject, wheel, 0, 0, R * 0.62f, R * 0.62f);
            Image under = MagicUiKit.Img("name_back", wheel, MagicUiKit.Glow(), new Color(0f, 0f, 0f, 0.85f));   // 名前の下を暗くして五芒星の線と分ける
            MagicUiKit.PlaceC(under.gameObject, wheel, 0, 0, R * 0.84f, R * 0.60f);

            // 真ん中の解除（丸に斜めの線）。乗ると赤く光る
            Image cg = MagicUiKit.Img("clear_glow", wheel, MagicUiKit.Glow(), new Color(0.95f, 0.30f, 0.20f, 0.55f));
            MagicUiKit.PlaceC(cg.gameObject, wheel, 0, R * 0.12f, R * 0.62f, R * 0.62f);
            _clearGlow[side] = cg;
            Image cm = MagicUiKit.Img("clear", wheel, MagicUiKit.ClearMark(), MagicUiKit.TextDim);
            MagicUiKit.PlaceC(cm.gameObject, wheel, 0, R * 0.12f, R * 0.28f, R * 0.28f);
            _clear[side] = cm;

            float tile = Mathf.Clamp(size * 0.17f, 28f, 72f);
            float tr = R * 0.70f;
            for (int i = 0; i < n; i++)
            {
                float a = Mathf.PI / 2f - i * Mathf.PI * 2f / n;
                Vector2 pos = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * tr;
                MagicEntry e = slots[i] != null ? (_learned.FirstOrDefault(x => x.Id == slots[i]) ?? MagicLink.Find(p, slots[i])) : null;
                GameObject t = MagicUiKit.SpellTile("slot_" + i, wheel, e, tile, false, e != null && e.Id == active);
                MagicUiKit.PlaceC(t, wheel, pos.x, pos.y, tile, tile);
                _tiles[side].Add(t.transform.Find("tile")?.GetComponent<Image>());
            }
            float fs = Mathf.Clamp(size * 0.055f, 14f, 24f);
            TextMeshProUGUI name = MagicUiKit.Text("name", wheel, "", fs, MagicUiKit.TextMain, TextAlignmentOptions.Center);
            MagicUiKit.PlaceC(name.gameObject, wheel, 0, -R * 0.12f, R * 0.80f, R * 0.26f);
            name.enableAutoSizing = true;
            name.fontSizeMin = 10f;
            name.fontSizeMax = fs;
            _name[side] = name;

            if (_pair)   // どちらのクリックのホイールか（外側の下の隅にマウスの印）
            {
                Image m = MagicUiKit.Img("mouse", wheel, MagicUiKit.Mouse(side), Color.white);
                float ms = Mathf.Max(22f, size * 0.20f);
                MagicUiKit.PlaceC(m.gameObject, wheel, (side == MagicSides.Left ? -1f : 1f) * R * 0.84f, -R * 0.78f, ms, ms);
            }
        }

        /// <summary>操作している方を明るく、もう片方を暗く。</summary>
        private static void ShowSide()
        {
            for (int s = 0; s < 2; s++)
                if (_group[s] != null) _group[s].alpha = !_pair || s == _side ? 1f : DimAlpha;
        }

        private static void Highlight()
        {
            for (int s = 0; s < 2; s++)
            {
                if (_wheel[s] == null) continue;
                bool on = s == _side;
                int hov = on ? _hover : -2;
                int n = _slots[s].Length;
                if (_sel[s] != null)
                {
                    _sel[s].gameObject.SetActive(hov >= 0);
                    if (hov >= 0 && n > 0) _sel[s].localRotation = Quaternion.Euler(0, 0, -hov * 360f / n);
                }
                for (int i = 0; i < _tiles[s].Count; i++)
                    if (_tiles[s][i] != null) _tiles[s][i].transform.localScale = Vector3.one * (i == hov ? 1.18f : 1f);
                bool clearHot = on && hov == -1 && _armed[s];
                if (_clear[s] != null)
                {
                    _clear[s].gameObject.SetActive(hov < 0);
                    _clear[s].color = clearHot ? new Color(1f, 0.55f, 0.42f, 1f) : new Color(MagicUiKit.TextDim.r, MagicUiKit.TextDim.g, MagicUiKit.TextDim.b, 0.55f);
                    _clear[s].transform.localScale = Vector3.one * (clearHot ? 1.15f : 1f);
                }
                if (_clearGlow[s] != null) _clearGlow[s].gameObject.SetActive(clearHot);
                if (_name[s] != null)
                {
                    bool ja = MagicUiKit.Ja();
                    string id = hov >= 0 && hov < n ? _slots[s][hov] : null;
                    MagicEntry e = id != null ? (_learned?.FirstOrDefault(x => x.Id == id) ?? MagicLink.Find(Player.m_localPlayer, id)) : null;
                    string cost = clearHot ? null : MagicLink.SummonCost(e, Player.m_localPlayer, ja);
                    string left = clearHot || e == null ? null : SpellBookWindow.LeftLabel(SpellBookWindow.CastsLeft(Player.m_localPlayer, e.Id), ja);   // 習得していない魔法だけ「あと N 回」
                    _name[s].text = clearHot ? (ja ? "解除" : "Clear") : (e?.Name(ja) ?? "") + (cost != null ? "\n" + cost : "") + (left != null ? "\n" + left : "");
                    _name[s].color = clearHot ? new Color(1f, 0.70f, 0.60f) : MagicUiKit.TextMain;
                }
            }
        }

        // ------------------------------------------------ 起動せずに描く（tools/ui_lab）

        public static readonly string UiLabTitle = "Q のホイール";
        public static readonly string UiLabHost = MagicUiPreview.Host;
        /// <summary>tools/ui_lab の画面: Q のホイール（左右の2つ・左の右上の枠にカーソル）。</summary>
        public static GameObject UiLabPreview(RectTransform host) => MagicUiPreview.Draw(host, "wheel");

        /// <summary>起動せずに描くとき: side のホイールのカーソルを cur に置いた形（armed＝輪へ出た後か）。</summary>
        internal static GameObject BuildPreview(Transform parent, int side, Vector2 cur, bool armed)
        {
            _root = null;
            Build(parent);
            _pair = MagicSides.RightOn;
            _slots[0] = MagicWheelStore.Get(null, MagicSides.Left);
            _slots[1] = _pair ? MagicWheelStore.Get(null, MagicSides.Right) : new string[0];
            _learned = MagicLink.Learned(null);
            Fill(null);
            _side = _pair ? side : MagicSides.Left;
            _armed[0] = _armed[1] = armed;
            _cur = Vector2.zero;
            _hover = -2;
            ShowSide();
            Move(cur);
            _root.SetActive(true);
            return _root;
        }
    }

    /// <summary>開いている間は、バニラのホイールが開いているときと同じく視点・攻撃などを止める。</summary>
    [HarmonyPatch(typeof(Hud), nameof(Hud.InRadial))]
    internal static class MagicWheel_InRadial
    {
        private static void Postfix(ref bool __result) { if (MagicWheelHud.IsOpen) __result = true; }
    }

    /// <summary>毎こま: 呪文帳の後始末と Q のホイール。</summary>
    [HarmonyPatch(typeof(Hud), "Update")]
    internal static class MagicUi_Tick
    {
        private static void Postfix()
        {
            try { SpellBookWindow.Tick(); } catch (Exception e) { FirstN.Log("mui_book_tick", 3, $"{MagicLink.Tag} 呪文帳の毎こまで落ちた: {e.Message}"); }
            try { MagicWheelHud.Tick(); } catch (Exception e) { FirstN.Log("mui_wheel_tick", 3, $"{MagicLink.Tag} ホイールの毎こまで落ちた: {e.Message}"); }
        }
    }
}
