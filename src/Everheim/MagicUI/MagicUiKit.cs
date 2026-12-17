using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim.MagicUI
{
    /// <summary>
    /// 魔法の画面の部品（2026-11-23）。見た目は Dark and Darker の魔術の画面に寄せる:
    /// 黒い地・細い金の線・羊皮紙色の四角いマスに銀の二重の縁・中央に光る五芒星。
    /// 画像は同梱せず、テクスチャを手続きで描く（ゲームを起動しない試しの描画でも同じ絵が出る）。
    /// </summary>
    internal static class MagicUiKit
    {
        internal static readonly Color Gold = new Color(0.86f, 0.70f, 0.38f);
        internal static readonly Color GoldDim = new Color(0.52f, 0.42f, 0.24f);
        internal static readonly Color Ink = new Color(0.03f, 0.03f, 0.03f, 1f);   // 0.97 でもゲームの中では後ろの景色が半分ほど透けた（2026-11-23 通し試験の写真で比べた）
        internal static readonly Color Parchment = new Color(0.83f, 0.74f, 0.58f);
        internal static readonly Color Silver = new Color(0.62f, 0.62f, 0.62f);
        internal static readonly Color TextMain = new Color(0.92f, 0.88f, 0.80f);
        internal static readonly Color TextDim = new Color(0.60f, 0.56f, 0.50f);

        /// <summary>試しの描画では Localization が無いので、日本語に固定する。</summary>
        internal static bool ForceJa;
        internal static bool Ja() => ForceJa || SkillSystemUi.Ja();

        // ------------------------------------------------ 置き方

        /// <summary>親の左上から (x, y) 下へ、幅 w 高さ h に置く。</summary>
        internal static RectTransform Place(GameObject go, Transform parent, float x, float y, float w, float h)
        {
            if (go.transform.parent != parent) go.transform.SetParent(parent, false);
            var rt = go.GetComponent<RectTransform>() ?? go.AddComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(w, h);
            return rt;
        }

        /// <summary>親の中心から (x, y)（上が +）に、中心を合わせて置く。</summary>
        internal static RectTransform PlaceC(GameObject go, Transform parent, float x, float y, float w, float h)
        {
            if (go.transform.parent != parent) go.transform.SetParent(parent, false);
            var rt = go.GetComponent<RectTransform>() ?? go.AddComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(x, y);
            rt.sizeDelta = new Vector2(w, h);
            return rt;
        }

        internal static void Fill(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
        }

        internal static GameObject Node(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            return go;
        }

        internal static Image Img(string name, Transform parent, Sprite s, Color c, bool hit = false)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            Image im = go.GetComponent<Image>();
            im.sprite = s;
            im.color = c;
            im.raycastTarget = hit;
            if (s != null && s.border != Vector4.zero) im.type = Image.Type.Sliced;
            return im;
        }

        // ------------------------------------------------ 字

        private static TMP_FontAsset _font;

        /// <summary>ゲームの字体（バニラのスキル画面の字）。無ければ TextMeshPro の既定。</summary>
        internal static TMP_FontAsset Font()
        {
            if (_font != null) return _font;
            _font = Everheim.UiFont.Body();   // Everheim の窓は呪文帳の AveriaSerif に揃える（2026-11-23 作者「フォントが嫌すぎる」・UiFont.cs）
            if (_font != null) return _font;
            // HUD の AveriaSerifLibre（日本語の字の控えを持つ）。スキル画面の字は他の mod で Valheim-Prstartk（日本語の字が無い）に替わっていて、段の名前などが空白になった（2026-11-23 通し試験の写真とログ）
            try
            {
                if (Hud.instance != null)
                    foreach (TMP_Text t in Hud.instance.GetComponentsInChildren<TMP_Text>(true))
                        if (t != null && t.font != null && t.font.name.IndexOf("AveriaSerifLibre", StringComparison.OrdinalIgnoreCase) >= 0
                            && t.font.name.IndexOf("Outline", StringComparison.OrdinalIgnoreCase) < 0) { _font = t.font; break; }
            }
            catch { }
            if (_font == null) try { _font = InventoryGui.instance?.m_skillsDialog?.m_totalSkillText?.font; } catch { }
            if (_font == null) _font = TMP_Settings.defaultFontAsset;
            return _font;
        }

        internal static TextMeshProUGUI Text(string name, Transform parent, string s, float size, Color c, TextAlignmentOptions align)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var t = go.AddComponent<TextMeshProUGUI>();
            TMP_FontAsset f = Font();
            if (f != null) t.font = f;
            t.text = s ?? "";
            t.fontSize = size;
            t.color = c;
            t.alignment = align;
            t.enableWordWrapping = false;
            t.overflowMode = TextOverflowModes.Overflow;   // Ellipsis だと字の高さが枠を超えたとき行ごと消える（試しの描画で名前が消えた）
            t.raycastTarget = false;
            return t;
        }

        // ------------------------------------------------ 手続きで描く絵

        private static readonly Dictionary<string, Sprite> _cache = new Dictionary<string, Sprite>();

        /// <summary>size×size のテクスチャを、画素ごとの色の関数で描く（u, v は -1〜1・上が +）。</summary>
        private static Sprite Make(string key, int size, Func<float, float, Color> f, Vector4 border = default)
        {
            if (_cache.TryGetValue(key, out Sprite s) && s != null) return s;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, name = "everheim_" + key };
            var px = new Color[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size * 2f - 1f, v = (y + 0.5f) / size * 2f - 1f;
                    px[y * size + x] = f(u, v);
                }
            tex.SetPixels(px);
            tex.Apply(false, false);
            s = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, border);
            s.name = tex.name;
            _cache[key] = s;
            return s;
        }

        /// <summary>境目をなめらかにする（d は境界からの距離・内側が負・aa は1画素ぶん）。</summary>
        private static float Cov(float d, float aa) => Mathf.Clamp01(0.5f - d / aa);

        private static Color Over(Color under, Color top, float a)
        {
            a *= top.a;
            float oa = a + under.a * (1f - a);
            if (oa <= 0f) return new Color(0, 0, 0, 0);
            Color c = (top * a + under * under.a * (1f - a)) / oa;
            c.a = oa;
            return c;
        }

        private static float BoxD(float u, float v, float half) => Mathf.Max(Mathf.Abs(u), Mathf.Abs(v)) - half;

        private static float SegD(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
            return (p - (a + ab * t)).magnitude;
        }

        /// <summary>魔法のマス: 羊皮紙の地に、暗い内縁と銀の外縁（九分割で伸ばせる）。</summary>
        internal static Sprite Tile() => Make("tile", 64, (u, v) =>
        {
            const float aa = 2f / 64f;
            Color c = new Color(0, 0, 0, 0);
            c = Over(c, Silver, Cov(BoxD(u, v, 1f - aa), aa));
            c = Over(c, new Color(0.10f, 0.10f, 0.10f), Cov(BoxD(u, v, 0.90f), aa));
            c = Over(c, Silver * 0.85f, Cov(BoxD(u, v, 0.84f), aa));
            float n = Mathf.PerlinNoise(u * 3.1f + 7f, v * 3.1f + 3f) * 0.18f + Mathf.PerlinNoise(u * 11f, v * 11f) * 0.08f;
            Color paper = Parchment * (0.86f + n);
            float edge = Mathf.Clamp01((Mathf.Max(Mathf.Abs(u), Mathf.Abs(v)) - 0.55f) / 0.25f);
            paper = Color.Lerp(paper, paper * 0.72f, edge);
            paper.a = 1f;
            c = Over(c, paper, Cov(BoxD(u, v, 0.78f), aa));
            return c;
        }, new Vector4(22, 22, 22, 22));

        /// <summary>空のマス（暗い地に銀の縁だけ）。</summary>
        internal static Sprite EmptyTile() => Make("tile_empty", 64, (u, v) =>
        {
            const float aa = 2f / 64f;
            Color c = new Color(0, 0, 0, 0);
            c = Over(c, Silver * 0.7f, Cov(BoxD(u, v, 1f - aa), aa));
            c = Over(c, new Color(0.06f, 0.06f, 0.06f, 0.95f), Cov(BoxD(u, v, 0.90f), aa));
            return c;
        }, new Vector4(10, 10, 10, 10));

        /// <summary>マスの後ろの丸い台（銀の輪）。</summary>
        internal static Sprite Socket() => Make("socket", 128, (u, v) =>
        {
            const float aa = 2f / 128f;
            float r = Mathf.Sqrt(u * u + v * v);
            Color c = new Color(0, 0, 0, 0);
            c = Over(c, new Color(0.05f, 0.05f, 0.05f, 0.9f), Cov(r - 0.98f, aa));
            c = Over(c, Silver * 0.55f, Cov(Mathf.Abs(r - 0.94f) - 0.025f, aa));
            c = Over(c, Silver * 0.35f, Cov(Mathf.Abs(r - 0.84f) - 0.012f, aa));
            return c;
        });

        /// <summary>丸い光（中心が明るい）。</summary>
        internal static Sprite Glow() => Make("glow", 128, (u, v) =>
        {
            float a = Mathf.Clamp01(1f - Mathf.Sqrt(u * u + v * v));
            return new Color(1f, 1f, 1f, a * a);
        });

        /// <summary>窓の縁を煙のように暗くする（九分割）。</summary>
        internal static Sprite Vignette() => Make("vignette", 128, (u, v) =>
        {
            float d = Mathf.Max(Mathf.Abs(u), Mathf.Abs(v));
            float n = Mathf.PerlinNoise(u * 4f + 1.3f, v * 4f + 5.1f) * 0.25f;
            float a = Mathf.Clamp01((d - 0.62f + n * 0.4f) / 0.38f);
            return new Color(0.16f, 0.15f, 0.13f, a * 0.85f);
        }, new Vector4(40, 40, 40, 40));

        /// <summary>中央の五芒星（二重の円に内接・光る金）。</summary>
        internal static Sprite Pentagram() => Make("pentagram", 256, (u, v) =>
        {
            const float aa = 2.5f / 256f;
            float r = Mathf.Sqrt(u * u + v * v);
            var pts = new Vector2[5];
            for (int i = 0; i < 5; i++)
            {
                float a = Mathf.PI / 2f + i * Mathf.PI * 2f / 5f;
                pts[i] = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * 0.78f;
            }
            float dl = 9f;
            for (int i = 0; i < 5; i++) dl = Mathf.Min(dl, SegD(new Vector2(u, v), pts[i], pts[(i + 2) % 5]));
            float ring = Mathf.Min(Mathf.Abs(r - 0.86f), Mathf.Abs(r - 0.78f));
            float dd = Mathf.Min(dl, ring);
            Color gold = new Color(1f, 0.90f, 0.62f);
            float a0 = Cov(dd - 0.022f, aa);
            float glow = Mathf.Clamp01(1f - dd / 0.16f) * 0.5f;
            return new Color(gold.r, gold.g, gold.b, Mathf.Max(a0, glow * glow));
        });

        /// <summary>五角の台（中央の五芒星の下・暗い板に灰の縁）。</summary>
        internal static Sprite Pentagon() => Make("pentagon", 256, (u, v) =>
        {
            const float aa = 2.5f / 256f;
            float ang = Mathf.Atan2(u, v);
            float seg = Mathf.PI * 2f / 5f;
            float a = Mathf.Repeat(ang + seg / 2f, seg) - seg / 2f;
            float r = Mathf.Sqrt(u * u + v * v);
            float d = r * Mathf.Cos(a) - 0.80f;
            Color c = new Color(0, 0, 0, 0);
            c = Over(c, new Color(0.30f, 0.30f, 0.30f), Cov(d, aa));
            c = Over(c, new Color(0.04f, 0.04f, 0.04f), Cov(d + 0.06f, aa));
            c = Over(c, new Color(0.16f, 0.16f, 0.16f), Cov(Mathf.Abs(d + 0.14f) - 0.01f, aa));
            return c;
        });

        /// <summary>ホイールの1区画（上向きの扇形・n 等分）。回転させて使う。</summary>
        internal static Sprite Sector(int n) => Make("sector" + n, 256, (u, v) =>
        {
            const float aa = 2.5f / 256f;
            float r = Mathf.Sqrt(u * u + v * v);
            float ang = Mathf.Abs(Mathf.Atan2(u, v));   // 上が 0
            float half = Mathf.PI / n;
            float da = (ang - half + 0.015f) * r;
            float dr = Mathf.Max(r - 0.98f, 0.40f - r);
            return new Color(1f, 1f, 1f, Cov(Mathf.Max(da, dr), aa));
        });

        /// <summary>細い二重の輪（ホイールの外周と内周）。</summary>
        internal static Sprite Ring(float inner) => Make("ring" + inner.ToString("0.00"), 256, (u, v) =>
        {
            const float aa = 2.5f / 256f;
            float r = Mathf.Sqrt(u * u + v * v);
            float d = Mathf.Min(Mathf.Abs(r - 0.97f), Mathf.Abs(r - inner)) - 0.010f;
            return new Color(1f, 1f, 1f, Cov(d, aa));
        });

        /// <summary>円の板。</summary>
        internal static Sprite Disc() => Make("disc", 128, (u, v) =>
            new Color(1f, 1f, 1f, Cov(Mathf.Sqrt(u * u + v * v) - 0.97f, 2f / 128f)));

        /// <summary>見本の魔法のアイコン（属性ごとの印）。本物はアイコンを品から引く。</summary>
        internal static Sprite Glyph(string el, int tier) => Make("glyph_" + el, 96, (u, v) =>
        {
            const float aa = 2.5f / 96f;
            Color col = ElementLook.ColorOf(el) * 0.8f;
            var p = new Vector2(u, v);
            float r = p.magnitude;
            float d;
            switch (el)
            {
                case ElementLook.Fire:   // 炎: 下が丸く上が尖る
                    d = Mathf.Min(new Vector2(u, v + 0.25f).magnitude - 0.42f,
                                  Mathf.Max(Mathf.Abs(u) - 0.42f * Mathf.Clamp01((0.80f - v) / 1.05f), Mathf.Max(-(v + 0.25f), v - 0.80f)));
                    break;
                case ElementLook.Frost:   // 氷: 六本の棘
                    {
                        float dl = 9f;
                        for (int i = 0; i < 3; i++)
                        {
                            float a = i * Mathf.PI / 3f + Mathf.PI / 2f;
                            Vector2 dir = new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * 0.75f;
                            dl = Mathf.Min(dl, SegD(p, -dir, dir));
                        }
                        d = dl - 0.09f;
                        break;
                    }
                case ElementLook.Lightning:   // 雷: 稲妻
                    d = Mathf.Min(SegD(p, new Vector2(0.30f, 0.80f), new Vector2(-0.20f, 0.05f)),
                        Mathf.Min(SegD(p, new Vector2(-0.20f, 0.05f), new Vector2(0.20f, 0.05f)),
                                  SegD(p, new Vector2(0.20f, 0.05f), new Vector2(-0.30f, -0.80f)))) - 0.11f;
                    break;
                case ElementLook.Poison:   // 毒: 三つの泡
                    d = Mathf.Min(Mathf.Min(new Vector2(u + 0.25f, v + 0.20f).magnitude - 0.32f, new Vector2(u - 0.30f, v + 0.05f).magnitude - 0.25f),
                                  new Vector2(u + 0.05f, v - 0.42f).magnitude - 0.20f);
                    break;
                case ElementLook.Spirit:   // 霊: 輪と核
                    d = Mathf.Min(Mathf.Abs(r - 0.62f) - 0.08f, r - 0.22f);
                    break;
                case ElementLook.Heal:   // 回復: 十字
                    d = Mathf.Min(Mathf.Max(Mathf.Abs(u) - 0.18f, Mathf.Abs(v) - 0.70f), Mathf.Max(Mathf.Abs(u) - 0.70f, Mathf.Abs(v) - 0.18f));
                    break;
                case ElementLook.Summon:   // 召喚: 角のある頭
                    d = Mathf.Min(new Vector2(u, v + 0.10f).magnitude - 0.48f,
                                  Mathf.Min(SegD(p, new Vector2(-0.35f, 0.25f), new Vector2(-0.62f, 0.80f)),
                                            SegD(p, new Vector2(0.35f, 0.25f), new Vector2(0.62f, 0.80f))) - 0.08f);
                    d = Mathf.Max(d, -(Mathf.Min(new Vector2(u + 0.18f, v + 0.02f).magnitude, new Vector2(u - 0.18f, v + 0.02f).magnitude) - 0.10f));
                    break;
                case ElementLook.Utility:   // 暮らし: 菱形
                    d = Mathf.Abs(u) + Mathf.Abs(v) - 0.72f;
                    break;
                default:
                    d = r - 0.5f;
                    break;
            }
            return new Color(col.r, col.g, col.b, Cov(d, aa));
        });

        /// <summary>魔法のマス1つ（銀の丸い台・羊皮紙のマス・アイコン）。空なら暗いマス。返すのはマスの根。</summary>
        internal static GameObject SpellTile(string name, Transform parent, MagicEntry e, float size, bool socket, bool lit)
        {
            GameObject root = Node(name, parent);
            if (socket)
            {
                Image s = Img("socket", root.transform, Socket(), Color.white);
                PlaceC(s.gameObject, root.transform, 0, 0, size * 1.34f, size * 1.34f);
            }
            if (lit)
            {
                Image g = Img("lit", root.transform, Glow(), new Color(1f, 0.82f, 0.45f, 0.55f));
                PlaceC(g.gameObject, root.transform, 0, 0, size * 1.9f, size * 1.9f);
            }
            Image t = Img("tile", root.transform, e != null ? Tile() : EmptyTile(), Color.white);
            PlaceC(t.gameObject, root.transform, 0, 0, size, size);
            if (e != null)
            {
                Image ic = Img("icon", root.transform, e.Icon != null ? e.Icon : Glyph(e.Element, e.Tier), Color.white);
                ic.preserveAspect = true;
                PlaceC(ic.gameObject, root.transform, 0, 0, size * 0.72f, size * 0.72f);
                int cost = MagicLink.SummonCostMax(e);
                if (cost > 0)   // 召喚の必要コスト（右下の数字・2026-11-30）
                {
                    float s = Mathf.Max(14f, size * 0.34f);
                    Image back = Img("cost_back", root.transform, Disc(), new Color(0.03f, 0.03f, 0.03f, 0.88f));
                    PlaceC(back.gameObject, root.transform, size * 0.36f, -size * 0.36f, s, s);
                    TextMeshProUGUI ct = Text("cost", root.transform, cost.ToString(), s * 0.68f, Gold, TextAlignmentOptions.Center);
                    PlaceC(ct.gameObject, root.transform, size * 0.36f, -size * 0.36f, s * 1.3f, s);
                }
            }
            if (lit)
            {
                Image f = Img("lit_frame", root.transform, EmptyFrame(), Gold);
                PlaceC(f.gameObject, root.transform, 0, 0, size + 6f, size + 6f);
            }
            return root;
        }

        /// <summary>金の縁だけ（いま撃つ魔法の印）。</summary>
        internal static Sprite EmptyFrame() => Make("frame", 64, (u, v) =>
        {
            const float aa = 2f / 64f;
            float d = Mathf.Abs(BoxD(u, v, 0.93f)) - 0.04f;
            return new Color(1f, 1f, 1f, Cov(d, aa));
        }, new Vector4(8, 8, 8, 8));

        /// <summary>
        /// マウスの印（2026-11-27）。side 0＝左ボタンが光る・1＝右ボタンが光る。左右どちらのクリックの魔法のホイールかを字を使わずに示す。
        /// </summary>
        internal static Sprite Mouse(int side) => Make("mouse" + side, 96, (u, v) =>
        {
            const float aa = 2.5f / 96f;
            // 縦長の丸い体（半分の幅 0.50・高さ 0.84・角の丸み 0.46）
            float qx = Mathf.Abs(u) - 0.50f + 0.46f, qy = Mathf.Abs(v) - 0.84f + 0.46f;
            float body = new Vector2(Mathf.Max(qx, 0f), Mathf.Max(qy, 0f)).magnitude + Mathf.Min(Mathf.Max(qx, qy), 0f) - 0.46f;
            const float split = 0.12f;
            Color c = new Color(0, 0, 0, 0);
            c = Over(c, new Color(0.05f, 0.05f, 0.05f, 0.92f), Cov(body, aa));
            // 光るボタン（上の半分の、左か右）
            float bx = side == 1 ? -u : u;   // 光る側を左（u<0）に揃えて測る
            float btn = Mathf.Max(body + 0.07f, Mathf.Max(bx + 0.05f, split + 0.05f - v));
            c = Over(c, Gold, Cov(btn, aa));
            // 縁と、上の半分を左右に分ける線・上下を分ける線
            c = Over(c, Silver, Cov(Mathf.Abs(body) - 0.035f, aa));
            float lines = Mathf.Min(Mathf.Max(Mathf.Abs(v - split) - 0.025f, body), Mathf.Max(Mathf.Max(Mathf.Abs(u) - 0.025f, split - v), body));
            c = Over(c, Silver * 0.9f, Cov(lines, aa));
            return c;
        });

        /// <summary>解除の印（丸に斜めの線・2026-11-27）。白で描くので、Image の色で塗る。</summary>
        internal static Sprite ClearMark() => Make("clear", 128, (u, v) =>
        {
            const float aa = 2.5f / 128f;
            float r = Mathf.Sqrt(u * u + v * v);
            float ring = Mathf.Abs(r - 0.78f) - 0.075f;
            float slash = Mathf.Max(SegD(new Vector2(u, v), new Vector2(-0.55f, 0.55f), new Vector2(0.55f, -0.55f)) - 0.075f, r - 0.78f);
            return new Color(1f, 1f, 1f, Cov(Mathf.Min(ring, slash), aa));
        });

        /// <summary>金の細い横線（見出しの下・窓の上下）。</summary>
        internal static Image Line(string name, Transform parent, float x, float y, float w, Color c)
        {
            Image im = Img(name, parent, null, c);
            Place(im.gameObject, parent, x, y, w, 1.5f);
            return im;
        }
    }
}
