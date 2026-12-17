using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace Everheim
{
    // 351_ShaderFix の手を動かす側（材質を見て、描けないシェーダーを差し替える・2026-11-30 に ShaderFix.cs から分けた）。
    // ゲームの型に触らないので、ゲームを起動せずに Unity だけで回せる（tools/mac_shader/probe。Windows の Unity を Vulkan で動かすと
    // D3D11 だけの mod の束が Mac と同じ「描けない」状態になる）。
    public static class ShaderFixApply
    {
        public const string Tag = "[Everheim/塗り直し]";
        public static Action<string> Info = _ => { };
        public static Action<string> Warn = _ => { };
        public static bool Force, Metal;   // 試験用: Direct3D でも見る・Metal のつもりで見る
        public static bool Active;   // 描けないシェーダーを見つけた PC（見直しを回す）
        public static int Total;     // 差し替えた材質の延べ数

        private static readonly Dictionary<Shader, ShaderFixRules.Health> _health = new Dictionary<Shader, ShaderFixRules.Health>();
        private static readonly Dictionary<Shader, int> _users = new Dictionary<Shader, int>();                        // 差し替えた物を除く、使っている材質の数
        private static readonly Dictionary<string, int> _left = new Dictionary<string, int>(StringComparer.Ordinal);   // 差し替えられずに残った物（毎回数え直す）
        private static readonly List<(Material m, string want)> _fixed = new List<(Material, string)>();              // 差し替えた材質（want = 近い物で代えたときの、元の名前）
        private static Dictionary<string, Shader> _good = new Dictionary<string, Shader>(StringComparer.Ordinal);
        private static int _shaderCount = -1;
        private static string _lastBad = "", _lastLeft = "";
        private static readonly ShaderTagId LightMode = new ShaderTagId("LightMode");

        /// <summary>mod の束は全部 D3D11 の分を持つので、Direct3D の PC（Windows の既定）とサーバー（Null）では何も見ない。</summary>
        public static bool SkipDevice(GraphicsDeviceType d) =>
            d == GraphicsDeviceType.Direct3D11 || d == GraphicsDeviceType.Direct3D12 || d == GraphicsDeviceType.Null;

        /// <summary>シェーダーの状態。予備（Fallback）に落ちていると isSupported は true のままなので、いま動くパスの並びで見分ける。</summary>
        public static ShaderFixRules.Health Check(Shader s)
        {
            if (_health.TryGetValue(s, out var h)) return h;
            string[] modes = null;
            try
            {
                modes = new string[s.passCount];
                for (int i = 0; i < modes.Length; i++) modes[i] = s.FindPassTagValue(i, LightMode).name;
            }
            catch (Exception) { modes = null; }
            h = ShaderFixRules.Judge(s.name, s.isSupported, modes, Metal || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Metal);
            _health[s] = h;
            return h;
        }

        /// <summary>読み込まれている全部の材質を見て、描けないシェーダーを差し替える。</summary>
        public static void Sweep(string where, bool full = true)
        {
            if (!Force && SkipDevice(SystemInfo.graphicsDeviceType)) return;
            Shader[] shaders = Resources.FindObjectsOfTypeAll<Shader>();
            bool fresh = full || shaders.Length != _shaderCount;
            if (fresh) Rebuild(shaders);
            if (!Active) return;
            int before = Total;
            _left.Clear();
            var t = System.Diagnostics.Stopwatch.StartNew();
            var done = new Dictionary<string, int>(StringComparer.Ordinal);
            if (fresh) Upgrade(done);
            foreach (Material m in Resources.FindObjectsOfTypeAll<Material>())
            {
                try { Add(done, Fix(m)); }
                catch (Exception e) { Warn($"{Tag} 材質「{(m != null ? m.name : "?")}」を直せなかった: {e.Message}"); }
            }
            int n = Total - before;
            if (n > 0)
            {
                Info($"{Tag} {where}: 材質 {n} 件を差し替えた（{t.ElapsedMilliseconds}ms・ここまでの合計 {Total} 件）");
                Lines("FIXED", done, 8);
            }
            string left = string.Join("/", _left.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key + x.Value));
            if (left != _lastLeft)
            {
                _lastLeft = left;
                Info($"{Tag} {where}: 差し替えられずに残った材質 {_left.Values.Sum()} 件");
                Lines("LEFT", _left, 3);
            }
        }

        private static void Add(Dictionary<string, int> d, string key)
        {
            if (key != null) d[key] = d.TryGetValue(key, out int c) ? c + 1 : 1;
        }

        private static string Top(Dictionary<string, int> d, int max) =>
            string.Join(" / ", d.OrderByDescending(x => x.Value).Take(max).Select(x => x.Key + " x" + x.Value));

        /// <summary>一覧は1行6件に分けて出す（日本語の長い1行で BepInEx のコンソールが壊れる。2026-11-27 に実測）。</summary>
        private static void Lines(string mark, Dictionary<string, int> d, int maxLines)
        {
            var all = d.OrderByDescending(x => x.Value).Select(x => x.Key + " x" + x.Value).ToList();
            for (int i = 0; i < maxLines && i * 6 < all.Count; i++)
                Info($"{Tag} {mark} {string.Join(" / ", all.Skip(i * 6).Take(6))}" + (i == maxLines - 1 && all.Count > maxLines * 6 ? $" / ほか {all.Count - maxLines * 6} 種" : ""));
        }

        /// <summary>
        /// 動くシェーダーの一覧を作り直す。同じ名前が幾つもあるときは、パスの多い物、同じなら使っている材質の多い物（ゲーム本体の物）。
        /// EpicLoot が持つ Metal の Standard はキーワードの数が本体と同じ37で、変種は自分の分だけ。キーワードの数では選び分けられない。
        /// </summary>
        private static void Rebuild(Shader[] shaders)
        {
            _shaderCount = shaders.Length;
            foreach (Shader gone in _health.Keys.Where(k => k == null).ToList()) _health.Remove(gone);
            _good = new Dictionary<string, Shader>(StringComparer.Ordinal);
            _users.Clear();
            var ours = new HashSet<Material>(_fixed.Where(x => x.m != null).Select(x => x.m));
            foreach (Material m in Resources.FindObjectsOfTypeAll<Material>())
                if (m != null && m.shader != null && !ours.Contains(m))
                    _users[m.shader] = _users.TryGetValue(m.shader, out int u) ? u + 1 : 1;
            var bad = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (Shader s in shaders)
            {
                if (s == null || ShaderFixRules.Skip(s.name)) continue;
                var h = Check(s);
                if (h != ShaderFixRules.Health.Ok) { Add(bad, h.ToString()); continue; }
                if (!_good.TryGetValue(s.name, out Shader cur) || Better(s, cur)) _good[s.name] = s;
            }
            if (bad.Count == 0) return;
            Active = true;
            string text = Top(bad, 9);
            if (text == _lastBad) return;
            _lastBad = text;
            Info($"{Tag} {SystemInfo.graphicsDeviceType}: シェーダー {shaders.Length} 個のうち描けない物 {bad.Values.Sum()} 個 {text}");
        }

        private static bool Better(Shader a, Shader b) =>
            a.passCount != b.passCount ? a.passCount > b.passCount : Users(a) > Users(b);

        private static int Users(Shader s) => _users.TryGetValue(s, out int n) ? n : 0;

        private static Shader Find(string name)
        {
            if (_good.TryGetValue(name, out Shader s) && s != null) return s;
            Shader f = Shader.Find(name);
            if (f == null || Check(f) != ShaderFixRules.Health.Ok) return null;
            _good[name] = f;
            return f;
        }

        private static Shader Choose(string[] chain, out int index)
        {
            for (index = 0; index < chain.Length; index++)
            {
                Shader s = Find(chain[index]);
                if (s != null) return s;
            }
            return null;
        }

        /// <summary>
        /// 差し替えた材質の、もっと良い物が後から読み込まれたら付け替える。①元と同じ名前の物が来た（Custom/InteriorSide はタイトル画面ではまだ無い）
        /// ②同じ名前で、もっと使われている物（本体の物）が来た（ゲーム本体の Standard より先に EpicLoot の Metal の Standard が来ている、など）。
        /// </summary>
        private static void Upgrade(Dictionary<string, int> done)
        {
            for (int i = _fixed.Count - 1; i >= 0; i--)
            {
                var (m, want) = _fixed[i];
                if (m == null) { _fixed.RemoveAt(i); continue; }
                Shader cur = m.shader;
                if (cur == null || Check(cur) != ShaderFixRules.Health.Ok) continue;   // ほかの mod が戻した物は Fix が見る
                Shader s = Find(want ?? cur.name);
                if (s == null || s == cur || (want == null && !Better(s, cur))) continue;
                int raw = m.rawRenderQueue;
                string[] kw = m.shaderKeywords ?? new string[0];
                m.shader = s;
                foreach (string k in kw) m.EnableKeyword(k);
                if (raw >= 0) m.renderQueue = raw;
                _fixed[i] = (m, null);
                Total++;
                Add(done, s.name + " = (late)");
            }
        }

        private static float Float(Material m, string prop) => m.HasProperty(prop) ? m.GetFloat(prop) : -1f;

        private static bool HasTex(Material m, string prop) => m.HasProperty(prop) && m.GetTexture(prop) != null;

        private static Color Double(Color c) => new Color(Math.Min(1f, c.r * 2f), Math.Min(1f, c.g * 2f), Math.Min(1f, c.b * 2f), Math.Min(1f, c.a * 2f));

        /// <summary>材質1つ。差し替えたら「元→先」を返す。</summary>
        public static string Fix(Material m)
        {
            if (m == null) return null;
            Shader s = m.shader;
            if (s == null || ShaderFixRules.Skip(s.name)) return null;
            var health = Check(s);
            if (health == ShaderFixRules.Health.Ok) return null;
            string from = s.name;
            string[] kw = m.shaderKeywords ?? new string[0];
            var plan = ShaderFixRules.PlanFor(from, kw);
            if (plan.Kind == ShaderFixRules.Kind.Keep) return null;
            Shader to = Choose(plan.Chain, out int at);
            // 鎧の絵の入れ物（VisEquipment が _ChestTex・_LegsTex を読む）は、欄の無いシェーダーへ移すと鎧が見えなくなる
            if (to == null || ShaderFixRules.ArmorProps.Any(p => m.HasProperty(p) && to.FindPropertyIndex(p) < 0))
            {
                Add(_left, from + " [" + health + "]");
                return null;
            }
            bool same = to.name == from;

            // 移す前に、元の欄の値を控える（差し替えると、元のシェーダーにしか無い欄は引けなくなる）
            Texture main = null, bump = null, emis = null;
            string mainProp = null;
            if (!same)
                foreach (string prop in m.GetTexturePropertyNames())
                {
                    Texture tx = m.GetTexture(prop);
                    if (tx == null) continue;
                    switch (ShaderFixRules.Role(prop))
                    {
                        case "main": if (main == null || prop == "_MainTex") { main = tx; mainProp = prop; } break;
                        case "bump": if (bump == null || prop == "_BumpMap") bump = tx; break;
                        case "emis": if (emis == null || prop == "_EmissionMap") emis = tx; break;
                    }
                }
            Vector2 scale = mainProp != null ? m.GetTextureScale(mainProp) : Vector2.one;
            Vector2 offset = mainProp != null ? m.GetTextureOffset(mainProp) : Vector2.zero;
            string colorProp = same ? null : ShaderFixRules.ColorProps.FirstOrDefault(m.HasProperty);
            Color color = colorProp != null ? m.GetColor(colorProp) : Color.white;
            float cutoff = same ? -1f : m.HasProperty("_Cutoff") ? m.GetFloat("_Cutoff") : -1f;
            string glowName = m.HasProperty("_EmissionColor") ? "_EmissionColor" : "_StructureColor";   // _StructureColor = ASE の内側の光り
            bool hasGlow = m.HasProperty(glowName);
            Color glowColor = hasGlow ? m.GetColor(glowName) : Color.white;
            float glow = ShaderFixRules.Glow(hasGlow, glowColor.maxColorComponent, Float(m, "_EmissionSwitch"), Float(m, "_EmissionMultiplayer"));
            bool metalMap = HasTex(m, "_MetallicMap"), smoothMap = HasTex(m, "_SmoothnessMap");
            int raw = m.rawRenderQueue;   // renderQueue は描けないシェーダーの既定を返すので、材質に書かれた値だけを見る

            m.shader = to;
            foreach (string k in kw) m.EnableKeyword(k);
            if (raw >= 0) m.renderQueue = raw;

            if (!same)
            {
                if (main != null && m.HasProperty("_MainTex") && m.GetTexture("_MainTex") == null)
                {
                    m.SetTexture("_MainTex", main);
                    m.SetTextureScale("_MainTex", scale);
                    m.SetTextureOffset("_MainTex", offset);
                }
                if (colorProp != null && m.HasProperty("_TintColor"))
                    m.SetColor("_TintColor", colorProp == "_TintColor" ? color : color * 0.5f);   // Legacy の粒子は _TintColor を2倍して使う
                else if (colorProp != null && colorProp != "_Color" && m.HasProperty("_Color"))
                    m.SetColor("_Color", colorProp == "_TintColor" ? Double(color) : color);
            }
            bool std = to.name.StartsWith("Standard", StringComparison.Ordinal);
            if (plan.FromNames && !same && std)
            {
                if (bump != null) { m.SetTexture("_BumpMap", bump); m.EnableKeyword("_NORMALMAP"); }
                if (emis != null && glow > 0f)
                {
                    m.SetTexture("_EmissionMap", emis);
                    m.SetColor("_EmissionColor", glowColor * glow);
                    m.EnableKeyword("_EMISSION");
                }
                else m.DisableKeyword("_EMISSION");
                if (metalMap) m.SetFloat("_Metallic", 0f);        // 金属の絵は移せない。値だけだと全体が金属になる
                if (smoothMap) m.SetFloat("_Glossiness", 0.3f);   // 滑らかさの絵も同じ
                if (from.StartsWith("Legacy Shaders/", StringComparison.Ordinal))
                {
                    m.SetFloat("_Glossiness", from.Contains("Specular") ? 0.3f : 0f);
                    m.SetFloat("_Metallic", 0f);
                    m.DisableKeyword("_METALLICGLOSSMAP");
                }
                m.DisableKeyword("_ALPHABLEND_ON");
                m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                m.SetFloat("_SrcBlend", 1f);
                m.SetFloat("_DstBlend", 0f);
                m.SetFloat("_ZWrite", 1f);
                if (plan.Kind == ShaderFixRules.Kind.Cutout)
                {
                    m.SetFloat("_Mode", 1f);
                    m.SetOverrideTag("RenderType", "TransparentCutout");
                    m.EnableKeyword("_ALPHATEST_ON");
                    if (raw < 0) m.renderQueue = 2450;
                    m.SetFloat("_Cutoff", cutoff > 0f ? cutoff : 0.5f);
                }
                else m.DisableKeyword("_ALPHATEST_ON");
            }
            if (plan.ToAlphaBlend)
            {
                m.DisableKeyword("_ALPHAPREMULTIPLY_ON");
                m.DisableKeyword("_ALPHAMODULATE_ON");
                m.EnableKeyword("_ALPHABLEND_ON");
                m.SetFloat("_SrcBlend", 5f);   // SrcAlpha
            }
            if (plan.ForceEmission) m.EnableKeyword("_EMISSION");

            _fixed.Add((m, at > 0 && plan.Chain[0] == from ? from : null));
            Total++;
            return same ? from + " =" : from + " -> " + to.name;
        }
    }
}
