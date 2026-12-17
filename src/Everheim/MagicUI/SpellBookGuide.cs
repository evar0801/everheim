using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim.MagicUI
{
    /// <summary>
    /// 呪文帳の「導線」の頁で素材を押すと開く、入手先の枠（2026-11-25・索引は Everheim.MagicGuide）。
    ///
    /// 作者の言葉:「魔法modの導線がカス過ぎる。水入り瓶の作成方法とか知らないとわからないでしょ。」
    ///
    /// 行の形: [作る・汲む・落とす…] [台や魔物のアイコン] [名前] [段・確率・値段・場所] [材料のアイコン×数]。
    /// 材料のアイコンも押せて、その材料の入手先へ進む（← で戻る）。説明の文は置かない（動詞1語と名前と数だけ）。
    /// </summary>
    public static partial class SpellBookWindow
    {
        private static string _guideItem;
        private static readonly List<string> _guideBack = new List<string>();

        internal static void OpenGuide(string prefab, bool push)
        {
            if (string.IsNullOrEmpty(prefab) || !MagicGuideConfig.On) return;
            if (push && !string.IsNullOrEmpty(_guideItem)) _guideBack.Add(_guideItem);
            else if (!push) _guideBack.Clear();
            _guideItem = prefab;
            Plugin.Log.LogInfo($"{MagicGuide.Tag} GUIDE_OPEN {prefab} 行 {MagicGuide.SourcesOf(prefab).Count}");
            Refresh();
        }

        private static void CloseGuide()
        {
            _guideItem = null;
            _guideBack.Clear();
            Refresh();
        }

        private static void GuideBack()
        {
            if (_guideBack.Count == 0) { CloseGuide(); return; }
            _guideItem = _guideBack[_guideBack.Count - 1];
            _guideBack.RemoveAt(_guideBack.Count - 1);
            Refresh();
        }

        /// <summary>素材のアイコンを押せるようにする（導線の頁と、この枠の材料）。</summary>
        internal static void GuideClick(GameObject icon, GameObject item, bool push)
        {
            if (icon == null || item == null || !MagicGuideConfig.On) return;
            string name = item.name;
            Button b = icon.GetComponent<Button>();   // Unity の物は ?? で比べない（見かけの null がすり抜ける）
            if (b == null) b = icon.AddComponent<Button>();
            b.transition = Selectable.Transition.None;
            b.onClick.AddListener(() => OpenGuide(name, push));
            Image im = icon.GetComponent<Image>();
            if (im != null) im.raycastTarget = true;
        }

        // ui_lab（起動しない絵）の見本: ObjectDB が無いので、名前と行を直に渡す
        internal static string PreviewTitle;
        internal static List<GuideSource> PreviewSources;
        internal static List<GameObject> PreviewUnusual;

        /// <summary>導線の頁の下: 魔法 mod の、レシピの無い素材（エッセンス・水入りの小瓶…）をアイコンで並べる。押すと入手先。</summary>
        private static void BuildUnusual()
        {
            if (!MagicGuideConfig.On) return;
            List<GameObject> list = PreviewUnusual ?? MagicGuide.Unusual();
            if (list == null || list.Count == 0) return;
            const float size = 38f, gap = 8f;
            int n = Mathf.Min(list.Count, 24);
            float y = H - 90f - size - 14f;
            float x0 = W / 2f - (n * (size + gap) - gap) / 2f;
            MagicUiKit.Line("path_unusual_rule", _body, 60f, y - 10f, W - 120f, MagicUiKit.GoldDim * 0.8f);
            for (int i = 0; i < n; i++)
            {
                GameObject g = list[i];
                Sprite ic = MagicGuide.ItemIcon(g);
                Image im = MagicUiKit.Img("path_unusual_" + i, _body, ic ?? MagicUiKit.EmptyFrame(), Color.white, true);
                im.preserveAspect = true;
                MagicUiKit.Place(im.gameObject, _body, x0 + i * (size + gap), y, size, size);
                GuideClick(im.gameObject, g, false);
            }
        }

        private static void BuildGuide()
        {
            bool pv = PreviewSources != null;
            GameObject item = null;
            if (!pv)
            {
                if (string.IsNullOrEmpty(_guideItem) || ObjectDB.instance == null) return;
                item = ObjectDB.instance.GetItemPrefab(_guideItem);
                if (item == null) { _guideItem = null; return; }
            }
            bool ja = MagicUiKit.Ja();
            float bodyH = H - 90f;

            // 後ろを暗くし、外を押すと閉じる
            Image shade = MagicUiKit.Img("guide_shade", _body, null, new Color(0f, 0f, 0f, 0.72f), true);
            MagicUiKit.Place(shade.gameObject, _body, 0f, 0f, W, bodyH);
            // AddClick は Image を足すので使わない（暗幕は Image を持っていて AddComponent が null を返し、落ちた・ui_lab で見つけた）
            Button sb = shade.gameObject.AddComponent<Button>();
            sb.transition = Selectable.Transition.None;
            sb.onClick.AddListener(CloseGuide);

            const float pw = 720f, ph = 470f;
            float px = (W - pw) / 2f, py = (bodyH - ph) / 2f;
            Image panel = MagicUiKit.Img("guide_panel", _body, null, MagicUiKit.Ink, true);
            MagicUiKit.Place(panel.gameObject, _body, px, py, pw, ph);
            Transform pt = panel.transform;
            MagicUiKit.Line("guide_top", pt, 20f, 74f, pw - 40f, MagicUiKit.GoldDim);

            Sprite ic = MagicGuide.ItemIcon(item);
            if (ic != null)
            {
                Image hi = MagicUiKit.Img("guide_icon", pt, ic, Color.white);
                hi.preserveAspect = true;
                MagicUiKit.Place(hi.gameObject, pt, 24f, 12f, 52f, 52f);
            }
            TextMeshProUGUI title = MagicUiKit.Text("guide_title", pt, pv ? PreviewTitle : MagicGuide.ItemName(item), 26f, MagicUiKit.TextMain, TextAlignmentOptions.Left);
            title.enableAutoSizing = true; title.fontSizeMin = 14f; title.fontSizeMax = 26f;
            MagicUiKit.Place(title.gameObject, pt, 88f, 16f, pw - 200f, 44f);
            if (_guideBack.Count > 0)
            {
                Button back = TextButton("guide_back", pt, "←", 30f, MagicUiKit.TextDim, GuideBack);
                MagicUiKit.Place(back.gameObject, pt, pw - 110f, 14f, 44f, 44f);
            }
            Button close = TextButton("guide_close", pt, "×", 30f, MagicUiKit.TextDim, CloseGuide);
            MagicUiKit.Place(close.gameObject, pt, pw - 60f, 14f, 44f, 44f);

            List<GuideSource> src = pv ? PreviewSources : MagicGuide.SourcesOf(_guideItem);
            float y = 86f;
            const float rowH = 46f;
            int shown = 0, max = (int)((ph - y - 10f) / rowH);
            foreach (GuideSource s in src)
            {
                if (shown >= max) break;
                Row(pt, s, y, pw, ja, shown);
                y += rowH;
                shown++;
            }
            if (src.Count == 0)
            {
                TextMeshProUGUI none = MagicUiKit.Text("guide_none", pt, "—", 26f, MagicUiKit.TextDim, TextAlignmentOptions.Center);
                MagicUiKit.Place(none.gameObject, pt, 0f, y, pw, 40f);
            }
            else if (src.Count > shown)
            {
                TextMeshProUGUI more = MagicUiKit.Text("guide_more", pt, "+" + (src.Count - shown), 16f, MagicUiKit.TextDim, TextAlignmentOptions.Right);
                MagicUiKit.Place(more.gameObject, pt, pw - 120f, ph - 28f, 100f, 24f);
            }
        }

        private static void Row(Transform pt, GuideSource s, float y, float pw, bool ja, int i)
        {
            string id = "guide_row_" + i;
            TextMeshProUGUI verb = MagicUiKit.Text(id + "_verb", pt, MagicGuide.Verb(s.Kind, ja), 18f, MagicUiKit.Gold, TextAlignmentOptions.Left);
            MagicUiKit.Place(verb.gameObject, pt, 24f, y + 6f, 70f, 32f);
            float x = 98f;
            if (s.Icon != null)
            {
                Image si = MagicUiKit.Img(id + "_icon", pt, s.Icon, Color.white);
                si.preserveAspect = true;
                MagicUiKit.Place(si.gameObject, pt, x, y + 4f, 36f, 36f);
            }
            x += 42f;
            string extra = "";
            if (s.Level > 1) extra = " " + s.Level;
            if (s.Chance >= 0f && s.Chance < 0.999f) extra = " " + (s.Chance * 100f).ToString("0.#", CultureInfo.InvariantCulture) + "%";
            if (s.Price >= 0) extra = " " + s.Price;
            TextMeshProUGUI where = MagicUiKit.Text(id + "_where", pt, (s.Where ?? "") + "<color=#9a8f7e>" + extra + "</color>", 17f, MagicUiKit.TextMain, TextAlignmentOptions.Left);
            where.enableAutoSizing = true; where.fontSizeMin = 10f; where.fontSizeMax = 17f;
            float whereW = s.Inputs.Count > 0 || !string.IsNullOrEmpty(s.Biomes) ? 250f : pw - x - 24f;
            MagicUiKit.Place(where.gameObject, pt, x, y + 6f, whereW, 32f);
            x += whereW + 8f;
            if (!string.IsNullOrEmpty(s.Biomes))
            {
                TextMeshProUGUI bm = MagicUiKit.Text(id + "_biomes", pt, s.Biomes, 15f, MagicUiKit.TextMain, TextAlignmentOptions.Left);
                bm.enableAutoSizing = true; bm.fontSizeMin = 10f; bm.fontSizeMax = 15f;
                MagicUiKit.Place(bm.gameObject, pt, x, y + 6f, pw - x - 24f, 32f);
                return;
            }
            int n = 0;
            foreach (KeyValuePair<GameObject, int> inp in s.Inputs)
            {
                if (n >= 5) break;
                Sprite ic = MagicGuide.ItemIcon(inp.Key);
                float cx = x + n * 64f;
                if (ic != null)
                {
                    Image im = MagicUiKit.Img(id + "_in_" + n, pt, ic, Color.white, true);
                    im.preserveAspect = true;
                    MagicUiKit.Place(im.gameObject, pt, cx, y + 6f, 32f, 32f);
                    GuideClick(im.gameObject, inp.Key, true);
                }
                if (inp.Value > 1)
                {
                    TextMeshProUGUI amt = MagicUiKit.Text(id + "_amt_" + n, pt, "×" + inp.Value, 13f, MagicUiKit.TextMain, TextAlignmentOptions.Left);
                    MagicUiKit.Place(amt.gameObject, pt, cx + 33f, y + 12f, 30f, 22f);
                }
                n++;
            }
        }
    }

    /// <summary>tools/ui_lab の画面: 呪文帳の導線の頁で、水入りの小瓶の入手先を開いたところ（見本の行）。</summary>
    public static class MagicGuidePage
    {
        public static readonly string UiLabTitle = "呪文帳（素材の入手先）";
        public static readonly string UiLabHost = MagicUiPreview.Host;

        public static GameObject UiLabPreview(RectTransform host)
        {
            var flask = new GameObject("RDM_water_bootle_empty");
            var fill = new GuideSource { Kind = GuideKind.Fill, Where = "空の小瓶", Biomes = "草原・黒い森・平地" };
            fill.Inputs.Add(new KeyValuePair<GameObject, int>(flask, 1));
            var craft = new GuideSource { Kind = GuideKind.Craft, Where = "大鍋", Level = 2 };
            craft.Inputs.Add(new KeyValuePair<GameObject, int>(new GameObject("Wood"), 10));
            craft.Inputs.Add(new KeyValuePair<GameObject, int>(new GameObject("Resin"), 2));
            SpellBookWindow.PreviewTitle = "水入りの小瓶";
            SpellBookWindow.PreviewSources = new List<GuideSource>
            {
                fill, craft,
                new GuideSource { Kind = GuideKind.Buy, Where = "ハルドール", Price = 120 },
                new GuideSource { Kind = GuideKind.Drop, Where = "エイクスュル", Chance = 0.5f },
                new GuideSource { Kind = GuideKind.Drop, Where = "灰色ドワーフのシャーマン", Chance = 0.35f },
            };
            SpellBookWindow.PreviewUnusual = new List<GameObject>
            {
                new GameObject("BMR_FireEssence"), new GameObject("BMR_IceEssence"), new GameObject("BMR_LightningEssence"),
                new GameObject("BMR_PoisonEssence"), flask, new GameObject("RDM_water_bootle_full"),
            };
            try { return MagicUiPreview.Draw(host, "path"); }
            finally { SpellBookWindow.PreviewSources = null; SpellBookWindow.PreviewTitle = null; SpellBookWindow.PreviewUnusual = null; }
        }
    }
}
