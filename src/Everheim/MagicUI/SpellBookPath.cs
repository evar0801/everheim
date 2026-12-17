using System;
using System.Reflection;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim.MagicUI
{
    /// <summary>
    /// 呪文帳の「導線」の頁（2026-11-23）。
    ///
    /// 作者の言葉:「魔法をどうやって進めていくかわからない問題にぶつかった。特に、別系統の魔法が重なっているから、」
    ///  （何が重なって困ったかを聞いた答え）「作業台がmodごとに分かれていてわかりにくい。1本の太い導線を作成したい。」
    ///
    /// 作り: 属性を1つ選ぶ（既定は属性スキルがいちばん高い属性）と、草原〜極北の8段を左から右へ1本の太い線でつなぎ、
    ///   段ごとに「その属性の攻撃の杖を1本」だけ置く（杖が無い段は同じ属性の巻物）。どの mod の品でも同じ線に乗る。
    ///   マスの下に、作る台（台の名前と段）・素材（アイコンと数）・習得点（棒）を並べる。
    ///   線は、習得し終えた段までが金、その先が暗い色。次に進む段のマスが光る。
    /// 1段に候補が複数あるとき: 習得点の多い物 → 作る台の段が低い物 → 素材の数が少ない物 → 名前の順（推奨で決めた・作者未決裁）。
    /// </summary>
    public static partial class SpellBookWindow
    {
        public const string PagePath = "path";
        private static string _pathElement;

        private static readonly string[] PathElements = { ElementLook.Fire, ElementLook.Frost, ElementLook.Lightning, ElementLook.Poison, ElementLook.Spirit, ElementLook.Heal };

        /// <summary>導線の1段（試験とログが読む）。</summary>
        internal sealed class PathStep
        {
            public int Tier;
            public MagicEntry Spell;
            public float Points;
            public bool Learned;
        }

        /// <summary>選んだ属性の導線（8段）。Spell が null の段は、その属性の魔法が無い。</summary>
        internal static List<PathStep> PathFor(Player p, string element)
        {
            float need = MagicLink.PointsToLearn();
            var all = MagicLink.All().Where(e => e.Tier >= 1 && e.Tier <= 8 && HasElement(e, element)
                                                 && (e.IsAttack || element == ElementLook.Heal)).ToList();
            var steps = new List<PathStep>();
            for (int tier = 1; tier <= 8; tier++)
            {
                var cands = all.Where(e => e.Tier == tier).ToList();
                var staffs = cands.Where(e => e.Kind != "Scroll").ToList();
                if (staffs.Count > 0) cands = staffs;
                MagicEntry pick = cands
                    .OrderByDescending(e => MagicLink.Points(p, e.Id))
                    .ThenBy(e => RecipeOf(e)?.m_minStationLevel ?? 99)
                    .ThenBy(e => RecipeOf(e)?.m_resources?.Sum(r => r.m_amount) ?? 999)
                    .ThenBy(e => e.Id, StringComparer.Ordinal)
                    .FirstOrDefault();
                float pts = pick != null ? MagicLink.Points(p, pick.Id) : 0f;
                steps.Add(new PathStep { Tier = tier, Spell = pick, Points = pts, Learned = pick != null && pts >= need - 0.01f });
            }
            return steps;
        }

        // ------------------------------------------------ あと何回で習得か（2026-12-05 作者「task1.魔法をあと何回で習得できるか見れるようにしたい。」）

        /// <summary>あと何回撃てば習得か。習得済みは 0。1発の点が分からない（0 以下）なら -1。端数は切り上げ（1点でも足りなければもう1回）。</summary>
        internal static int CastsLeft(float need, float points, float perCast)
        {
            if (points + 1e-3f >= need) return 0;   // MagicBook.IsLearned と同じ線
            if (perCast <= 0f) return -1;
            return Mathf.CeilToInt((need - points) / perCast - 1e-4f);
        }

        private static PropertyInfo _perCast;
        private static bool _perCastProbed;

        /// <summary>1発で入る習得点（サーバーから届いた値＝MagicConfig.PointsPerCastNow）。見本で動くときは 2。</summary>
        internal static float PerCastNow()
        {
            if (!MagicLink.Real) return 2f;
            if (!_perCastProbed)
            {
                _perCastProbed = true;
                Type t = typeof(MagicLink).Assembly.GetType("Everheim.MagicConfig");
                _perCast = t?.GetProperty("PointsPerCastNow", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            }
            try { object r = _perCast?.GetValue(null, null); return r is float f ? f : 2f; }
            catch (Exception) { return 2f; }
        }

        internal static int CastsLeft(Player p, string id) => CastsLeft(MagicLink.PointsToLearn(), MagicLink.Points(p, id), PerCastNow());

        /// <summary>札の字（「あと 37 回」）。習得済み・分からないときは null（札を出さない）。</summary>
        internal static string LeftLabel(int n, bool ja) => n <= 0 ? null : (ja ? $"あと {n} 回" : $"{n} left");

        private static bool HasElement(MagicEntry e, string element) =>
            e.Element == element || (e.Elements != null && e.Elements.Contains(element));

        /// <summary>属性スキルがいちばん高い属性（どれも 0 なら炎）。</summary>
        private static string TopElement(Player p)
        {
            if (!MagicLink.Real || p == null) return ElementLook.Fire;
            string best = ElementLook.Fire;
            float bestLv = 0f;
            foreach (MagicElement el in new[] { MagicElement.Fire, MagicElement.Frost, MagicElement.Lightning, MagicElement.Poison, MagicElement.Spirit, MagicElement.Heal })
            {
                float lv = 0f;
                try { lv = MagicApi.ElementLevel(p, el); } catch (Exception) { }
                if (lv > bestLv + 0.001f) { bestLv = lv; best = Key(el); }
            }
            return PathElements.Contains(best) ? best : ElementLook.Fire;
        }

        private static string Key(MagicElement el)
        {
            switch (el)
            {
                case MagicElement.Frost: return ElementLook.Frost;
                case MagicElement.Lightning: return ElementLook.Lightning;
                case MagicElement.Poison: return ElementLook.Poison;
                case MagicElement.Spirit: return ElementLook.Spirit;
                case MagicElement.Heal: return ElementLook.Heal;
                default: return ElementLook.Fire;
            }
        }

        private static Recipe RecipeOf(MagicEntry e)
        {
            if (e == null || ObjectDB.instance == null) return null;
            try
            {
                GameObject go = ObjectDB.instance.GetItemPrefab(e.SourcePrefab ?? e.Id);
                ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                return d != null ? ScrollRecipes.OneOf(go.name) ?? ObjectDB.instance.GetRecipe(d.m_itemData) : null;   // 巻物は1枚のレシピを出す
            }
            catch (Exception) { return null; }
        }

        private static void BuildPath(Player p)
        {
            bool ja = MagicUiKit.Ja();
            if (string.IsNullOrEmpty(_pathElement) || !PathElements.Contains(_pathElement)) _pathElement = TopElement(p);
            string el = _pathElement;
            Color ec = ElementLook.ColorOf(el);

            // 属性の選び（上の段）
            float bx = W / 2f - PathElements.Length * 120f / 2f;
            for (int i = 0; i < PathElements.Length; i++)
            {
                string k = PathElements[i];
                bool on = k == el;
                Button b = TextButton("path_el_" + k, _body, ElementLook.NameOf(k, ja), 22f, on ? ElementLook.ColorOf(k) : MagicUiKit.TextDim, () => { _pathElement = k; Refresh(); });
                MagicUiKit.Place(b.gameObject, _body, bx + i * 120f, 6f, 110f, 36f);
                if (on) MagicUiKit.Line("path_el_mark_" + k, _body, bx + i * 120f + 20f, 42f, 70f, ElementLook.ColorOf(k));
            }

            List<PathStep> steps = PathFor(p, el);
            int next = steps.FindIndex(s => s.Spell != null && !s.Learned);
            const float left = 40f, lineY = 170f, tile = 76f;
            float colW = (W - left * 2f) / 8f;
            // 太い線: 段の中心どうしをつなぐ。習得し終えた段までは金、その先は暗い色
            for (int i = 0; i < 7; i++)
            {
                float x0 = left + colW * (i + 0.5f), x1 = left + colW * (i + 1.5f);
                bool done = next < 0 ? steps.Any(x => x.Learned) : i + 1 <= next;   // 次に進む段の手前までは金（その属性の魔法が無い段も通り抜ける）
                Image seg = MagicUiKit.Img("path_line_" + (i + 1), _body, null, done ? MagicUiKit.Gold : new Color(0.24f, 0.21f, 0.17f, 1f));
                MagicUiKit.Place(seg.gameObject, _body, x0, lineY - 7f, x1 - x0, 14f);
            }

            float need = MagicLink.PointsToLearn();
            for (int i = 0; i < 8; i++)
            {
                PathStep st = steps[i];
                float cx = left + colW * (i + 0.5f);
                bool isNext = i == next;
                Color head = st.Learned ? MagicUiKit.Gold : isNext ? MagicUiKit.TextMain : MagicUiKit.TextDim;
                TextMeshProUGUI stage = MagicUiKit.Text("path_stage_" + st.Tier, _body, MagicLink.TierLabel(st.Tier, null, ja), 19f, head, TextAlignmentOptions.Center);
                MagicUiKit.Place(stage.gameObject, _body, cx - colW / 2f, 84f, colW, 28f);

                GameObject node = MagicUiKit.SpellTile("path_node_" + st.Tier, _body, st.Spell, tile, true, isNext);
                MagicUiKit.Place(node, _body, cx, lineY, 0f, 0f);
                if (st.Spell == null) continue;
                if (st.Learned)
                {
                    Image mark = MagicUiKit.Img("done", node.transform, MagicUiKit.Pentagram(), MagicUiKit.Gold);
                    MagicUiKit.PlaceC(mark.gameObject, node.transform, tile * 0.38f, -tile * 0.38f, 24f, 24f);
                }

                float y = lineY + tile / 2f + 26f;
                // 魔法の名前の下に、それが付いている杖の名前を小さく（2026-11-25・MagicNames.cs）
                string label = st.Spell.Name(ja);
                if (!string.IsNullOrEmpty(st.Spell.StaffName) && st.Spell.StaffName != label)
                    label += "\n<size=75%><color=#9a8f7e>" + st.Spell.StaffName + "</color></size>";
                TextMeshProUGUI name = MagicUiKit.Text("path_name_" + st.Tier, _body, label, 17f, isNext ? MagicUiKit.TextMain : MagicUiKit.TextDim, TextAlignmentOptions.Center);
                name.enableWordWrapping = true;
                name.enableAutoSizing = true; name.fontSizeMin = 12f; name.fontSizeMax = 17f;
                MagicUiKit.Place(name.gameObject, _body, cx - colW / 2f + 4f, y, colW - 8f, 46f);
                y += 52f;

                // 習得点の棒
                float bw = colW - 30f;
                Image bar = MagicUiKit.Img("path_bar_bg_" + st.Tier, _body, null, new Color(0.16f, 0.14f, 0.12f, 1f));
                MagicUiKit.Place(bar.gameObject, _body, cx - bw / 2f, y, bw, 8f);
                float f = Mathf.Clamp01(st.Points / Mathf.Max(1f, need));
                if (f > 0f)
                {
                    Image fill = MagicUiKit.Img("path_bar_" + st.Tier, _body, null, st.Learned ? MagicUiKit.Gold : ec);
                    MagicUiKit.Place(fill.gameObject, _body, cx - bw / 2f, y, bw * f, 8f);
                }
                float per = PerCastNow();
                string leftTag = st.Learned ? null : LeftLabel(CastsLeft(need, st.Points, per), ja);
                string ptsText = leftTag ?? (per > 0f ? $"{Mathf.FloorToInt(st.Points / per)}/{Mathf.CeilToInt(need / per)}" : "");
                TextMeshProUGUI pts = MagicUiKit.Text("path_pts_" + st.Tier, _body, ptsText, 15f, leftTag != null ? MagicUiKit.TextMain : MagicUiKit.TextDim, TextAlignmentOptions.Center);
                MagicUiKit.Place(pts.gameObject, _body, cx - colW / 2f, y + 10f, colW, 22f);
                y += 44f;

                // 作る台と素材（レシピが無い品は出さない＝商人・ガチャ）
                Recipe r = RecipeOf(st.Spell);
                if (r == null) continue;
                MagicUiKit.Line("path_rule_" + st.Tier, _body, cx - bw / 2f, y, bw, MagicUiKit.GoldDim * 0.8f);
                y += 8f;
                if (r.m_craftingStation != null)
                {
                    string stName = Localization.instance != null ? Localization.instance.Localize(r.m_craftingStation.m_name) : r.m_craftingStation.m_name;
                    if (r.m_craftingStation.m_icon != null)
                    {
                        Image si = MagicUiKit.Img("path_station_icon_" + st.Tier, _body, r.m_craftingStation.m_icon, Color.white);
                        si.preserveAspect = true;
                        MagicUiKit.Place(si.gameObject, _body, cx - colW / 2f + 6f, y, 28f, 28f);
                    }
                    // 台のアイコンの横は段の数だけ、名前はその下に欄の幅いっぱいで置く。
                    // 2026-11-24 まとめての E2E: アイコンの横に名前を置くと、空白の無い日本語の名前（ガルドルのテーブル 2）は折り返せず欄からはみ出した
                    if (r.m_minStationLevel > 1)
                    {
                        TextMeshProUGUI lv = MagicUiKit.Text("path_station_lv_" + st.Tier, _body, r.m_minStationLevel.ToString(), 15f, MagicUiKit.TextMain, TextAlignmentOptions.Left);
                        MagicUiKit.Place(lv.gameObject, _body, cx - colW / 2f + 38f, y, 30f, 28f);
                    }
                    TextMeshProUGUI sn = MagicUiKit.Text("path_station_" + st.Tier, _body, stName, 12f, MagicUiKit.TextMain, TextAlignmentOptions.Left);
                    sn.enableAutoSizing = true; sn.fontSizeMin = 8f; sn.fontSizeMax = 12f;
                    MagicUiKit.Place(sn.gameObject, _body, cx - colW / 2f + 6f, y + 30f, colW - 12f, 20f);
                    y += 54f;
                }
                int n = 0;
                foreach (Piece.Requirement req in r.m_resources ?? new Piece.Requirement[0])
                {
                    if (req?.m_resItem == null || req.m_amount <= 0 || n >= 6) continue;
                    ItemDrop.ItemData.SharedData sh = req.m_resItem.m_itemData?.m_shared;
                    Sprite ic = sh?.m_icons != null && sh.m_icons.Length > 0 ? sh.m_icons[0] : null;
                    // 素材はアイコンと数だけを2列に（名前を並べると長い名前が欄からはみ出した・2026-11-24。名前は呪文帳の外の作業台で見られる）
                    float cellW = (colW - 12f) / 2f;
                    float rx = cx - colW / 2f + 6f + (n % 2) * cellW, ry = y + (n / 2) * 32f;
                    if (ic != null)
                    {
                        Image im = MagicUiKit.Img("path_res_icon_" + st.Tier + "_" + n, _body, ic, Color.white, true);
                        im.preserveAspect = true;
                        MagicUiKit.Place(im.gameObject, _body, rx, ry, 28f, 28f);
                        GuideClick(im.gameObject, req.m_resItem.gameObject, false);   // 押すと入手先（SpellBookGuide.cs）
                    }
                    TextMeshProUGUI rt = MagicUiKit.Text("path_res_" + st.Tier + "_" + n, _body, "×" + req.m_amount, 14f, MagicUiKit.TextMain, TextAlignmentOptions.Left);
                    MagicUiKit.Place(rt.gameObject, _body, rx + 30f, ry, cellW - 32f, 28f);
                    n++;
                }
            }

            Plugin.Log.LogInfo($"{MagicLink.Tag} 導線（{el}）: " + string.Join(" → ", steps.Select(s =>
                s.Spell == null ? "—" : $"{s.Spell.SourcePrefab ?? s.Spell.Id}({(s.Learned ? "済" : Mathf.FloorToInt(s.Points).ToString())})")));
            BuildUnusual();
            BuildGuide();   // 素材を押していれば、入手先の枠を一番上に
        }
    }
}
