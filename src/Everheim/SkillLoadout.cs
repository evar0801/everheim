using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// 106_SkillLoadout — 技の画面（2026-11-14 起こし・2026-11-19 作り直し）。設計は docs/design/skill_loadout.md。
    ///
    /// 作者の言葉（2026-11-19）:「スキル設定のUIが使いにくすぎる。わざわざ達成までをゲージ表記にしなくていい。
    ///   まだモーション・パッシブ・アクティブスキルなどの技がないやつは"---"こうやって表記して。あるやつには絶対に名前を付けよう。
    ///   消費SPは全武器モーション一律で5。武器モーションを開放したら、外すではなくて、何キーで発動に変えるべき。…
    ///   パッシブなら、別でオンオフする設定する領域を設けよう。画面中央下半分を取ろう。両サイドを侵害しない形でね。画面を真ん中で半分に割り六分割したらわかりやすいかも。
    ///   アクティブスキルならzxcのどれかを取るから"使用可能"と書くか"設定済み"とかくかの二択。」
    ///
    ///   並び（窓を上下に半分・左右に3列＝6つの区画）:
    ///     左（上下とも）: 武器（技の表に行がある武器）。押すと中が切り替わる。
    ///     中・上: 選んだ武器の技。Lv20・40・60・80・100 の段に、技があれば名前、無ければ「---」。右は 覚える前＝「SP 5」／覚えた後＝発動のキー（Z・X・C）。ゲージは出さない。
    ///     中・下: パッシブのオン・オフ（3×2 のマス）。覚えたパッシブを並べ、空きは「---」。
    ///     右・上: キー（Z・X・C＝選んだ武器の技かアクティブ・4つ目＝回避のキーの枠。既定はローリング＝ActiveBar.cs）。
    ///     右・下: 持っているアクティブの一覧（設定済み／使用可能）と SP。一覧の行をドラッグして右上の枠へはめる（2026-11-21・SkillBar.cs）。
    ///   ・技を覚える SP は一律 TechCost（既定 5）。覚えた技はいつも使える（付け外しはやめた。古い持ち物の「外した」は読み捨てる＝SkillSystem.cs）。
    ///   ・MM94・SecondaryAttacks・KeenCombat の技の門（114_TechniqueGates の Open）の後ろで、覚えているかを見る（TechniqueGates.cs は触らない）。
    ///   部品はバニラのスキル画面の物を実行中に複製する（Jotunn なし・画像の同梱なし）。画面に読み方の説明文は置かない。
    /// </summary>
    internal static class SkillLoadoutConfig
    {
        public const string Section = "106_SkillLoadout";
        public static ConfigEntry<bool> RequireLearn;
        public static ConfigEntry<int> TechCost;
        public static ConfigEntry<string> OpenKey;
        public static ConfigEntry<bool> RequireRested;

        public static void Bind(ConfigFile c)
        {
            RequireLearn = c.Bind(Section, "RequireLearn", true,
                "true で、技は武器レベルで「覚えられる」になり、SP を払って覚えたときだけ使える。false なら前どおりレベルが届けば使える。");
            TechCost = c.Bind(Section, "TechCost", 5, "武器の技を1つ覚える SP（全部の武器・全部の段で一律・2026-11-19 作者「消費SPは全武器モーション一律で5」）。");
            OpenKey = c.Bind(Section, "OpenKey", "K", "技の画面を開くキー（Unity の KeyCode の名前）。各自の端末の設定。");
            RequireRested = c.Bind(Section, "RequireRested", true,
                "true で、パッシブのオン・オフと回避 ⇄ ステップの入れ替えは休息中（休息のバフが付いている間）だけできる（2026-11-18 作者「休息中のバフがついてないと変更できないようにしよう。そうじゃないとポンポン変えられてだるい。」）。覚えるのは休息中でなくてもよい。");
            ServerConfig.Register("slRest", () => RequireRested.Value ? "1" : "0");
            ServerConfig.Register("slReq", () => RequireLearn.Value ? "1" : "0");
            ServerConfig.Register("slCost", () => TechCost.Value.ToString(CultureInfo.InvariantCulture));
        }

        public static bool Require() => RequireLearn != null && ServerConfig.GetInt("slReq", RequireLearn.Value ? 1 : 0) == 1;
        public static int Cost() => Math.Max(0, TechCost == null ? 5 : ServerConfig.GetInt("slCost", TechCost.Value));
        public static bool Rested() => RequireRested == null || ServerConfig.GetInt("slRest", RequireRested.Value ? 1 : 0) == 1;
    }

    internal static class SkillLoadout
    {
        // ---------------- 決まり ----------------

        internal static int Cost(Technique t) => SkillLoadoutConfig.Cost();

        internal static bool LevelOk(Player p, Technique t) => p != null && p.GetSkills().GetSkillLevel(t.Skill) >= t.Level;

        /// <summary>その技を今使えるか（レベル・覚えた）。仕組みが切ってあれば、レベルだけで見る（前どおり）。</summary>
        internal static bool Usable(Player p, Technique t)
        {
            if (!LevelOk(p, t)) return false;
            SkillState st = SkillSystem.Of(p);
            if (st == null || !SkillLoadoutConfig.Require()) return true;
            return st.Learned.Contains(t.Key);
        }

        internal static bool Learn(Player p, Technique t, out string why)
        {
            why = "";
            SkillState st = SkillSystem.Of(p);
            if (st == null) { why = "off"; return false; }
            if (st.Learned.Contains(t.Key)) { why = "learned"; return false; }
            if (!LevelOk(p, t)) { why = "level"; return false; }
            int cost = Cost(t);
            if (cost > st.Available) { why = "SP"; return false; }
            st.Learned.Add(t.Key);
            st.SpentOnTech += cost;
            SkillSystem.Save(p, st);
            Plugin.Log.LogInfo($"{SkillSystem.Tag} 技を覚えた: {t.Key}（SP {cost}・残り {st.Available}）");
            return true;
        }

        /// <summary>入れ替えてよいか（休息中か）。だめなら画面の真ん中に知らせる。パッシブのオン・オフと回避の枠（DodgeChoice）が使う。</summary>
        internal static bool RestOk(Player p)
        {
            if (!SkillLoadoutConfig.Rested() || p.GetSEMan().HaveStatusEffect(SEMan.s_statusEffectRested)) return true;
            p.Message(MessageHud.MessageType.Center, Ja() ? "休息中のみ" : "Only while rested");
            return false;
        }

        // ---------------- 画面 ----------------

        private const string Root = "everheim_loadout";
        /// <summary>中・上に並べる段（技が無い段は「---」）。80・100 は作者が作るモーションの予約（techniques.tsv の頭書き）。</summary>
        private static readonly int[] Tiers = { 20, 40, 60, 80, 100 };
        private static GameObject _win;
        private static RectTransform _left, _mid, _right;
        private static Skills.SkillType _sel = Skills.SkillType.None;
        /// <summary>剣のうち両手剣を選んでいるか（2026-11-19 作者「両手剣と片手剣は分けましょう」。両手剣の段は今は全部「---」＝表の Swords の行は片手剣）。
        /// 両手剣を持ったときに出る mod の技（4連斬りなど）は、剣の技を覚えていれば今までどおり出す（同じ日の選択式「今までどおり出す」）。</summary>
        private static bool _sel2H;
        /// <summary>パッシブの区画をどこまで送ったか（作り直しても位置を保つ）。</summary>
        private static float _passiveScroll;
        internal static string LastBuild = "";

        private static bool Ja() => SkillSystemUi.Ja();

        internal static bool IsOpen() => _win != null && _win.activeSelf;

        internal static void Open()
        {
            Player p = Player.m_localPlayer;
            InventoryGui g = InventoryGui.instance;
            if (p == null || g == null || g.m_skillsDialog == null || SkillSystem.Of(p) == null) return;
            if (!InventoryGui.IsVisible()) g.Show(null);
            if (g.IsSkillsPanelOpen) g.m_skillsDialog.OnClose();
            SkillUnlock.Close();
            MagicUI.SpellBookWindow.Close();
            try { Build(g.m_skillsDialog); }
            catch (Exception e) { Plugin.Log.LogWarning($"{SkillSystem.Tag} 技の画面を組めなかった: {e}"); return; }
            _win.SetActive(true);
            _win.transform.SetAsLastSibling();
            if (_sel == Skills.SkillType.None || Techniques.Of(_sel).Count == 0)
            {
                ItemDrop.ItemData cur = p.GetCurrentWeapon();
                Skills.SkillType? w = cur?.m_shared.m_skillType;
                _sel = w.HasValue && Techniques.Of(w.Value).Count > 0 ? w.Value : WeaponSkills().FirstOrDefault();
                _sel2H = _sel == Skills.SkillType.Swords && w == Skills.SkillType.Swords && IsTwoHanded(cur);
            }
            try { Refresh(); }
            catch (Exception e) { Plugin.Log.LogWarning($"{SkillSystem.Tag} 技の画面を埋められなかった: {e}"); Close(); }
        }

        internal static void Close() { if (_win != null) _win.SetActive(false); }

        private static List<Skills.SkillType> WeaponSkills() => Techniques.All().Select(t => t.Skill).Distinct().ToList();

        internal static bool IsTwoHanded(ItemDrop.ItemData it) =>
            it?.m_shared != null && (it.m_shared.m_itemType == ItemDrop.ItemData.ItemType.TwoHandedWeapon || it.m_shared.m_itemType == ItemDrop.ItemData.ItemType.TwoHandedWeaponLeft);

        /// <summary>左の一覧（武器の種類）。剣は片手剣と両手剣の2行。</summary>
        private static List<KeyValuePair<Skills.SkillType, bool>> WeaponRows()
        {
            var r = new List<KeyValuePair<Skills.SkillType, bool>>();
            foreach (Skills.SkillType s in WeaponSkills())
            {
                r.Add(new KeyValuePair<Skills.SkillType, bool>(s, false));
                if (s == Skills.SkillType.Swords) r.Add(new KeyValuePair<Skills.SkillType, bool>(s, true));
            }
            return r;
        }

        private static float W => SsLayout.Get("loW", 980f);
        private static float H => SsLayout.Get("loH", 620f);
        private const float Pad = 18f;

        private static void Build(SkillsDialog dlg)
        {
            if (_win != null) return;
            _win = SkillUiKit.Window(dlg, Root, W, H);
            float top = Pad + 46f, bodyH = H - top - Pad;
            float leftW = SsLayout.Get("loLeftW", 220f), rightW = SsLayout.Get("loRightW", 280f), gap = 12f;
            _left = SkillUiKit.Area(_win.transform, "left", Pad, -top, leftW, bodyH);
            _mid = SkillUiKit.Area(_win.transform, "mid", Pad + leftW + gap, -top, W - leftW - rightW - Pad * 2f - gap * 2f, bodyH);
            _right = SkillUiKit.Area(_win.transform, "right", W - Pad - rightW, -top, rightW, bodyH);
            SkillUiKit.Text(_win.transform, "title", Ja() ? "技" : "Techniques", W / 2f - 200f, -Pad, 400f, 34f, 26f, TextAlignmentOptions.Center);
            SkillUiKit.Btn(_win.transform, "to_unlock", Ja() ? "スキル開放" : "Skills", Pad, -Pad, 140f, 34f, SkillUnlock.Open);
            SkillUiKit.Btn(_win.transform, "close", "X", W - Pad - 36f, -Pad, 36f, 36f, Close);
            LastBuild = "window ok";
            Plugin.Log.LogInfo($"{SkillSystem.Tag} 技の画面を組んだ: {LastBuild}");
        }

        internal static void Refresh()
        {
            if (!IsOpen()) return;
            Player p = Player.m_localPlayer;
            SkillState st = SkillSystem.Of(p);
            SkillsDialog dlg = InventoryGui.instance?.m_skillsDialog;
            if (p == null || st == null || dlg == null) { Close(); return; }
            SkillUiKit.Clear(_left); SkillUiKit.Clear(_mid); SkillUiKit.Clear(_right);
            bool ja = Ja();
            float gap = 8f;
            float half = (_mid.rect.height - gap) / 2f;   // 上下に半分（左右の列も同じ線で割る＝6つの区画）

            // ---- 左: 武器（上下の2区画を通して1列）
            float lw = _left.rect.width;
            SkillUiKit.Block(_left, "bg_top", 0f, 0f, lw, half, SkillUiKit.Cell);
            SkillUiKit.Block(_left, "bg_bottom", 0f, -half - gap, lw, half, SkillUiKit.Cell);
            List<KeyValuePair<Skills.SkillType, bool>> weapons = WeaponRows();
            float wRow = Mathf.Min(36f, (_left.rect.height - 12f) / Math.Max(1, weapons.Count));
            float y = -6f;
            foreach (var kv in weapons)
            {
                Skills.SkillType ss = kv.Key;
                bool two = kv.Value;
                int lv = Mathf.FloorToInt(p.GetSkills().GetSkillLevel(ss));
                string label = SkillCatalog.WeaponName(ss, two) + "  " + lv;
                bool on = ss == _sel && two == _sel2H;
                SkillUiKit.Btn(_left, "w_" + ss + (two ? "2h" : ""), on ? "<color=#FFA31A>" + label + "</color>" : label, 6f, y, lw - 12f, wRow - 3f,
                    () => { _sel = ss; _sel2H = two; Refresh(); });
                y -= wRow;
            }

            // ---- 中・上: 選んだ武器の技
            float mw = _mid.rect.width;
            SkillUiKit.Block(_mid, "bg_top", 0f, 0f, mw, half, SkillUiKit.Cell);
            SkillUiKit.Text(_mid, "h_motion", SkillCatalog.WeaponName(_sel, _sel2H), 12f, -4f, mw - 24f, 30f, 22f, TextAlignmentOptions.Left);
            List<Technique> techs = _sel2H ? new List<Technique>() : Techniques.Of(_sel);   // 両手剣の段は今は全部「---」
            List<int> levels = Tiers.Concat(techs.Select(t => t.Level)).Distinct().OrderBy(l => l).ToList();
            float btnW = 110f, rowH = Mathf.Min(46f, (half - 40f) / Math.Max(1, levels.Count));
            y = -38f;
            foreach (int lvl in levels)
            {
                foreach (Technique t in techs.Where(x => x.Level == lvl).DefaultIfEmpty(null))
                {
                    MotionRow(dlg, p, st, t, lvl, 8f, y, mw - 16f, rowH - 4f, btnW);
                    y -= rowH;
                }
            }

            // ---- 中・下: パッシブのオン・オフ（3×2）
            float by = -half - gap;
            SkillUiKit.Block(_mid, "bg_bottom", 0f, by, mw, half, SkillUiKit.Cell);
            SkillUiKit.Text(_mid, "h_passive", ja ? "パッシブ" : "Passive", 12f, by - 4f, mw - 24f, 30f, 22f, TextAlignmentOptions.Left);
            List<SkillEntry> passives = SkillCatalog.All().Where(e => e.Kind == SkillKind.Passive && SkillCatalog.Have(st, e)).ToList();
            // 見える高さは2段（3×2）。覚えたパッシブが6つを超えたら段が増え、縦に送る（2026-11-19 作者「skillの数が増えたとき用に縦にスクロールできるように」）
            float cg = 8f, cw = (mw - 16f - 12f - cg * 2f) / 3f, ch = (half - 40f - 8f - cg) / 2f;
            int rows = Math.Max(2, (passives.Count + 2) / 3);
            float viewH = half - 40f - 4f, contentH = rows * ch + (rows - 1) * cg + 6f;
            RectTransform pc = SkillUiKit.Scroll(_mid, "p_scroll", 0f, by - 36f, mw - 4f, viewH, contentH, _passiveScroll, v => _passiveScroll = v);
            Transform ph = pc != null ? (Transform)pc : _mid;
            float oy = pc != null ? -4f : by - 38f;
            for (int i = 0; i < rows * 3; i++)
            {
                float cx = 8f + (i % 3) * (cw + cg), cy = oy - (i / 3) * (ch + cg);
                if (i < passives.Count)
                {
                    SkillEntry e = passives[i];
                    bool on = SkillCatalog.On(p, st, e);
                    if (on) SkillUiKit.Block(ph, "on_" + e.Id, cx - 3f, cy + 3f, cw + 6f, ch + 6f, SkillUiKit.CellOn);
                    string state = on ? "<color=#FFA31A>" + (ja ? "オン" : "On") + "</color>" : "<color=#9E9485>" + (ja ? "オフ" : "Off") + "</color>";
                    Button pb = SkillUiKit.Btn(ph, "p_" + e.Id, SkillCatalog.Name(e) + "\n" + state, cx, cy, cw, ch, () => { SkillCatalog.Toggle(p, e); Refresh(); });
                    TMP_Text pt = pb != null ? pb.GetComponentInChildren<TMP_Text>(true) : null;
                    if (pt != null) Fit(pt, 12f);   // 長い名前（死中に活を得る）は札の幅に合わせて縮める（日本語の通し試験ではみ出していた）
                    SkillUiKit.Icon(ph, "pi_" + e.Id, SkillCatalog.Icon(p, e), cx + 6f, cy - 6f, 26f);
                }
                else
                {
                    SkillUiKit.Block(ph, "empty" + i, cx, cy, cw, ch, SkillUiKit.Cell);
                    SkillUiKit.Text(ph, "empty_t" + i, "---", cx, cy, cw, ch, 22f, TextAlignmentOptions.Center)?.SetColor(SkillUiKit.Dim);
                }
            }

            // ---- 右・上: キー（4つの枠）。下の一覧からドラッグしてはめる・枠どうしで入れ替え・外へ落とすか右クリックで外す（SkillBar.cs・2026-11-21）
            // 前は押すたびに 武器の技 → アクティブ… と回っていた（ActiveBar.Cycle）。技が増えると何度も押すので、ドラッグ＆ドロップに替えた。
            float rw = _right.rect.width;
            SkillUiKit.Block(_right, "bg_top", 0f, 0f, rw, half, SkillUiKit.Cell);
            SkillUiKit.Text(_right, "h_keys", ja ? "キー" : "Keys", 12f, -4f, rw - 24f, 30f, 22f, TextAlignmentOptions.Left);
            float kr = Mathf.Min(48f, (half - 40f) / 4f);
            y = -40f;
            for (int i = 0; i < ActiveBar.Count; i++)
            {
                Technique t = techs.FirstOrDefault(x => ActiveBar.IndexOf(x.Id) == i);
                bool learned = t != null && st.Learned.Contains(t.Key);
                SkillEntry act = ActiveBar.ActiveOn(st, i);
                string key = ActiveBarConfig.On() ? ActiveBar.KeyLabel(i) : "-";
                string what = act != null ? "<color=#FFA31A>" + SkillCatalog.Name(act) + "</color>"
                    : t == null ? "<color=#808080>---</color>" : learned ? t.Name : "<color=#808080>" + t.Name + "</color>";
                Sprite icon = act != null ? SkillCatalog.Icon(p, act) : t != null ? SkillCatalog.Icon(p, new SkillEntry { Id = t.Key, Kind = SkillKind.Motion, Tech = t }) : null;
                SkillEntry tipE = act ?? (t != null ? new SkillEntry { Id = t.Key, Kind = SkillKind.Motion, Tech = t } : null);
                SlotBox(_right, i, act, key, what, icon, 12f, y, rw - 24f, kr - 6f, tipE);
                y -= kr;
            }

            // ---- 右・下: 持っているアクティブの一覧（つかんで上の枠へ）と SP
            by = -half - gap;
            SkillUiKit.Block(_right, "bg_bottom", 0f, by, rw, half, SkillUiKit.Cell);
            SkillUiKit.Text(_right, "h_active", ja ? "アクティブ" : "Active", 12f, by - 4f, rw - 24f, 30f, 22f, TextAlignmentOptions.Left);
            List<SkillEntry> actives = SkillCatalog.All().Where(e => e.Kind == SkillKind.Active && SkillCatalog.Have(st, e)).ToList();
            float spH = 36f, listTop = by - 36f, rowA = 48f;
            float viewA = half - 36f - spH - 6f, contentA = Math.Max(1, actives.Count) * rowA + 4f;
            RectTransform ac = SkillUiKit.Scroll(_right, "a_scroll", 0f, listTop, rw - 4f, viewA, contentA, _activeScroll, v => _activeScroll = v);
            Transform ah = ac != null ? (Transform)ac : _right;
            float ay = ac != null ? -2f : listTop - 2f;
            if (actives.Count == 0)
                SkillUiKit.Text(ah, "a_none", "---", 12f, ay, rw - 24f, 32f, 20f, TextAlignmentOptions.Left)?.SetColor(SkillUiKit.Dim);
            foreach (SkillEntry e in actives)
            {
                ListRow(ah, p, st, e, 8f, ay, rw - 24f, rowA - 4f);
                ay -= rowA;
            }
            SkillUiKit.Text(_right, "sp", "SP " + st.Available, 12f, by - half + spH + 4f, rw - 24f, spH, 26f, TextAlignmentOptions.Right);
        }

        private static float _activeScroll;
        private static bool _refreshLater;

        /// <summary>次の枠で作り直す（ドラッグの最中に作り直すと、つかんだ元が消えて離したときの処理が来ないため）。</summary>
        internal static void RefreshLater() => _refreshLater = true;

        private static readonly Color SlotNormal = new Color(0f, 0f, 0f, 0.45f);
        private static readonly Color SlotHover = new Color(0.55f, 0.32f, 0.05f, 0.6f);

        /// <summary>右上の枠1つ: 落とす先（SkillDropSlot）。アクティブが載っていれば、そこからもつかめる（SkillDragItem）。</summary>
        private static void SlotBox(Transform parent, int i, SkillEntry act, string key, string what, Sprite icon, float x, float y, float w, float h, SkillEntry tipEntry = null)
        {
            var go = new GameObject("kb" + i, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            SkillSystemUi.SetRect(go, x, y, w, h);
            Image back = go.GetComponent<Image>();
            back.color = SlotNormal;
            back.raycastTarget = true;
            SkillDropSlot drop = go.AddComponent<SkillDropSlot>();
            drop.Slot = i;
            drop.Back = back;
            drop.Normal = SlotNormal;
            drop.Hover = SlotHover;
            if (act != null)
            {
                SkillDragItem d = go.AddComponent<SkillDragItem>();
                d.Id = act.Id;
                d.FromSlot = i;
                d.Icon = icon;
            }
            // 🔴 2026-11-21: 区画が細い画面では、キー52・アイコン40を引いた残りが無くなり名前が消えていた（作者「右側名前を消してほしいわけではない」）。
            //    幅に合わせてキーとアイコンを詰め、名前は入りきらなければ字を小さくする。
            float keyW = Mathf.Clamp(w * 0.16f, 28f, 52f);
            float isz = Mathf.Min(h - 4f, Mathf.Clamp(w * 0.16f, 22f, 40f));
            float nx = 4f + keyW + 4f + isz + 6f;
            Fit(SkillUiKit.Text(go.transform, "key", key, 4f, 0f, keyW, h, 20f, TextAlignmentOptions.Center), 11f);
            SkillUiKit.Icon(go.transform, "icon", icon, 4f + keyW + 4f, -(h - isz) / 2f, isz);
            Fit(SkillUiKit.Text(go.transform, "name", what, nx, 0f, Mathf.Max(24f, w - nx - 4f), h, 20f, TextAlignmentOptions.Left), 11f);
            if (tipEntry != null) Tip(go, SkillCatalog.Name(tipEntry), SkillCatalog.DetailTip(Player.m_localPlayer, SkillSystem.Of(Player.m_localPlayer), tipEntry));
        }

        /// <summary>入りきらないときだけ字を小さくする（下限 min）。</summary>
        private static TMP_Text Fit(TMP_Text t, float min)
        {
            if (t == null) return null;
            t.fontSizeMax = t.fontSize;
            t.fontSizeMin = Mathf.Min(min, t.fontSize);
            t.enableAutoSizing = true;
            return t;
        }

        /// <summary>持ち物の品と同じ説明の窓を付ける（カーソルを合わせると出る・窓の右上の外）。2026-11-21 作者「アイテムのツールチップみたいに」。</summary>
        private static void Tip(GameObject go, string title, string text)
        {
            if (go == null || string.IsNullOrEmpty(text)) return;
            try
            {
                UITooltip tt = go.AddComponent<UITooltip>();
                GameObject prefab = SkillSystemUi.ItemTooltipPrefab();
                if (prefab != null) tt.m_tooltipPrefab = prefab;
                // 🔴 2026-11-21: 前は区画の右外の位置へ固定していた。位置を固定すると UITooltip は画面の内へ収める処理（Utils.ClampUIToScreen）を通らないので、
                //    技の画面が右寄りだと窓が画面の外に出て見えなかった。位置はバニラ（要素の上の真ん中・画面の内へ収める）に任せる。
                tt.Set(title, text, null, Vector2.zero);
            }
            catch (Exception ex) { FirstN.Log("sl_tip", 3, $"{SkillSystem.Tag} 説明の窓を付けられなかった: {ex.Message}"); }
        }

        /// <summary>右下の一覧の1行: アイコン・名前・設定済み／使用可能。つかんで枠へ落とす。</summary>
        private static void ListRow(Transform parent, Player p, SkillState st, SkillEntry e, float x, float y, float w, float h)
        {
            var go = new GameObject("a_" + e.Id, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            SkillSystemUi.SetRect(go, x, y, w, h);
            Image back = go.GetComponent<Image>();
            back.color = SkillCatalog.Bound(e) ? SkillUiKit.CellOn : SkillUiKit.Cell;
            back.raycastTarget = true;
            Sprite icon = SkillCatalog.Icon(p, e);
            SkillDragItem d = go.AddComponent<SkillDragItem>();
            d.Id = e.Id;
            d.FromSlot = -1;
            d.Icon = icon;
            float isz = Mathf.Min(h - 4f, Mathf.Clamp(w * 0.16f, 22f, 40f));
            float stateW = Mathf.Clamp(w * 0.3f, 48f, 106f);
            SkillUiKit.Icon(go.transform, "icon", icon, 4f, -(h - isz) / 2f, isz);
            Fit(SkillUiKit.Text(go.transform, "name", SkillCatalog.Name(e), 10f + isz, 0f, Mathf.Max(24f, w - 16f - isz - stateW), h, 21f, TextAlignmentOptions.Left), 11f);
            Tip(go, SkillCatalog.Name(e), SkillCatalog.DetailTip(p, st, e));
            Fit(SkillUiKit.Text(go.transform, "state", SkillCatalog.StateText(p, st, e), w - stateW - 4f, 0f, stateW, h, 18f, TextAlignmentOptions.Right), 10f)
                ?.SetColor(SkillCatalog.Bound(e) ? SkillUiKit.Orange : Color.white);
        }

        /// <summary>中・上の1段: 「Lv20」・名前（無ければ ---）・右は 覚える前＝SP／覚えた後＝発動のキー。</summary>
        private static void MotionRow(SkillsDialog dlg, Player p, SkillState st, Technique t, int lvl, float x, float y, float w, float h, float btnW)
        {
            bool ja = Ja();
            if (t == null)
            {
                SkillUiKit.Block(_mid, "t_none" + lvl, x, y, w, h, SkillUiKit.Cell);
                SkillUiKit.Text(_mid, "t_lv" + lvl, "Lv" + lvl, x + 10f, y, 70f, h, 18f, TextAlignmentOptions.Left)?.SetColor(SkillUiKit.Dim);
                SkillUiKit.Text(_mid, "t_nm" + lvl, "---", x + 84f, y, w - 84f - btnW - 10f, h, 20f, TextAlignmentOptions.Left)?.SetColor(SkillUiKit.Dim);
                return;
            }
            bool learned = st.Learned.Contains(t.Key);
            SkillEntry e = new SkillEntry { Id = t.Key, Kind = SkillKind.Motion, Tech = t };
            SkillUiKit.Row(dlg, _mid, "t_" + t.Id, x, y, w - btnW - 10f, h, SkillCatalog.Icon(p, e),
                learned ? "<color=#FFA31A>" + t.Name + "</color>" : t.Name, "Lv" + t.Level, t.Name, SkillCatalog.Tip(p, st, e), _win.transform);
            if (learned)
            {
                string key = SkillCatalog.StateText(p, st, e);
                SkillUiKit.Text(_mid, "k_" + t.Id, key, x + w - btnW, y, btnW, h, 26f, TextAlignmentOptions.Center)
                    ?.SetColor(key == "---" ? SkillUiKit.Dim : SkillUiKit.Orange);
            }
            else
            {
                int cost = Cost(t);
                SkillUiKit.Btn(_mid, "b_" + t.Id, "SP " + cost, x + w - btnW, y, btnW, h,
                    () => SkillCatalog.ConfirmLearn(p, e, Refresh), LevelOk(p, t) && cost <= st.Available);
            }
        }

        // ---------------- キー ----------------

        private static string _keySrc;
        private static KeyCode _key = KeyCode.None;

        private static KeyCode Key()
        {
            string s = SkillLoadoutConfig.OpenKey?.Value ?? "";
            if (s == _keySrc) return _key;
            _keySrc = s;
            _key = Enum.TryParse(s.Trim(), true, out KeyCode k) ? k : KeyCode.None;
            if (_key == KeyCode.None && s.Trim().Length > 0) Plugin.Log.LogWarning($"{SkillSystem.Tag} OpenKey「{s}」は KeyCode の名前ではない");
            return _key;
        }

        internal static void Tick()
        {
            if (IsOpen() && !InventoryGui.IsVisible()) Close();
            if (IsOpen() && InventoryGui.instance != null && InventoryGui.instance.IsSkillsPanelOpen) Close();
            SkillBar.Tick();
            if (_refreshLater && SkillBar.Dragging == null)
            {
                _refreshLater = false;
                try { Refresh(); } catch (Exception e) { FirstN.Log("sl_refresh_later", 3, $"{SkillSystem.Tag} 技の画面を作り直せなかった: {e.Message}"); }
            }
            KeyCode k = Key();
            if (k == KeyCode.None || !Input.GetKeyDown(k) || Player.m_localPlayer == null || SkillUnlock.Typing()) return;
            if ((Chat.instance != null && Chat.instance.HasFocus()) || Console.IsVisible() || TextInput.IsVisible() || Menu.IsVisible()
                || Minimap.IsOpen() || UnifiedPopup.IsVisible() || StoreGui.IsVisible()) return;
            if (IsOpen()) { Close(); InventoryGui.instance?.Hide(); }
            else Open();
        }
    }

    [HarmonyPatch(typeof(Hud), "Update")]
    internal static class SkillLoadout_Tick
    {
        private static void Postfix() { try { SkillLoadout.Tick(); } catch (Exception e) { FirstN.Log("sl_tick", 3, $"{SkillSystem.Tag} 技の画面のキーで落ちた: {e.Message}"); } }
    }

    /// <summary>MM94・SecondaryAttacks・KeenCombat の門（114_TechniqueGates）の後ろで、覚えているかを見る。表に行が無い技は前どおりレベルだけ。</summary>
    [HarmonyPatch(typeof(TechniqueGates), "Open")]
    internal static class SkillLoadout_Gate
    {
        private static void Postfix(Player p, string id, ref bool __result)
        {
            try
            {
                if (!__result || p == null || p != Player.m_localPlayer) return;
                if (ActiveBar.TierTaken(p, id)) { __result = false; return; }   // その段の枠（Z・X・C）にアクティブを載せている＝武器の技は出さない
                ItemDrop.ItemData w = p.GetCurrentWeapon();
                if (w == null) return;
                Technique t = Techniques.Of(w.m_shared.m_skillType).FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
                if (t != null && !SkillLoadout.Usable(p, t)) __result = false;
            }
            catch (Exception e) { FirstN.Log("sl_gate", 3, $"{SkillSystem.Tag} 技の門で落ちた: {e.Message}"); }
        }
    }
}
