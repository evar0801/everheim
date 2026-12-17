using System;
using System.Collections.Generic;

namespace Everheim
{
    // 351_ShaderFix の判断だけ（Unity に触らない。tools/offline_check と tools/mac_shader の表が同じ物を呼ぶ・2026-11-30）
    //
    // 2026-11-30 作者「改善版のついでにMacだと反映されないテクスチャがたくさんあるから」
    // 原因（段A・Unity 6000.0.75f1 を GL で動かし、D3D11 だけの mod の束を読ませて測った）: 描けないシェーダーでも isSupported が
    // true になる。束のシェーダーの Fallback（予備）がゲームの同梱の物を指すため。落ち先は3通りで、動いているパスの並びで見分ける。
    //   Vertex  = Standard など。VertexLit の3パスになり、法線・光り・透け・切り抜きが全部落ちる（透ける粒子は四角い板になる）
    //   Error   = Legacy の透け・切り抜き、SpeedTree など。予備も描けず、エラー用の塗り（ピンク）のまま true になる
    //   Diffuse = ASE・溶岩など。_MainTex しか見ない塗りになり、絵を別の欄に持つ材質は真っ白になる
    public static class ShaderFixRules
    {
        public enum Health { Ok, Dead, Vertex, Error, Diffuse }

        public enum Kind { Same, Std, Cutout, Opaque, Transparent, Particle, Alpha, Additive, Invisible, Ui, UnlitColor, Keep }

        public sealed class Plan
        {
            public Kind Kind;
            public string[] Chain;        // 差し替え先の候補（先頭から、動く物を使う）
            public bool ToAlphaBlend;     // 混ぜ方（乗算済みアルファ）の変種が差し替え先に無い → ふつうのアルファへ寄せる
            public bool ForceEmission;    // 切り抜きの変種が _EMISSION とセットでしか無い
            public bool FromNames;        // 欄の名前が違う物から来る（絵・法線・光りを名前で拾い、キーワードを絵に合わせて入れる）
        }

        /// <summary>塗り直しの対象にしない（画面の後処理・地形の内部用・鎧の絵の入れ物）。</summary>
        public static bool Skip(string name) =>
            string.IsNullOrEmpty(name) || name.StartsWith("Hidden/", StringComparison.Ordinal) || name == "MinimapCompose" ||
            name.StartsWith("JVLmock_", StringComparison.Ordinal);

        private const string BumpedDiffuse = "Legacy Shaders/Bumped Diffuse";   // 本来のパスも Diffuse と同じ並び。Metal では必ず落ちている（Metal の分を持つ mod が無い）

        // 予備が Diffuse で、ゲームに無い名前（2026-11-30 に束の全シェーダーを読んで選んだ）。
        // Custom/Player・Vegetation などゲームに同じ名前のある物は入れない: 束の中の物は _MainTex しか読まない写し（AssetRipper の仮の物）で、
        // Windows でも Diffuse とほぼ同じ見た目。本物へ替えると Windows と違う見た目になる。
        private static readonly HashSet<string> DiffuseFallback = new HashSet<string>(StringComparer.Ordinal)
        {
            "ASE/ASE_Standart", "ASE/ASE_StandartVertexCDetails", "ASE/ASE_StandartInnerGlow",
            BumpedDiffuse, "Nature/Terrain/Standard", "ForestVision/FV_TrunkShader", "Custom/GroundCover",
            "Hovl/Particles/Ice", "Ultimate 10+ Shaders/Grass Sway", "Ultimate 10+ Shaders/Force Field",
        };

        private static readonly string[] DiffuseFallbackPrefix = { "NatureManufacture Shaders/", "Ciconia Studio/" };

        private static bool Eq(string a, string b) => string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);

        private static int IndexOf(string[] modes, string mode)
        {
            for (int i = 0; i < modes.Length; i++) if (Eq(modes[i], mode)) return i;
            return -1;
        }

        /// <summary>シェーダーの今の状態。modes は、いま動いているサブシェーダーのパスの LightMode の並び。</summary>
        public static Health Judge(string name, bool supported, string[] modes, bool metal)
        {
            if (Skip(name)) return Health.Ok;
            if (!supported) return Health.Dead;
            if (modes == null || modes.Length == 0) return Health.Ok;
            if (IndexOf(modes, "DepthNormalsOnly") > 0 && IndexOf(modes, "DepthOnly") > 0 && IndexOf(modes, "ForwardBase") < 0) return Health.Error;
            if (name.IndexOf("VertexLit", StringComparison.Ordinal) < 0 && Eq(modes[0], "Vertex") && IndexOf(modes, "VertexLM") > 0) return Health.Vertex;
            if (IsDiffusePasses(modes) && InDiffuseFallback(name) && (metal || name != BumpedDiffuse)) return Health.Diffuse;
            return Health.Ok;
        }

        /// <summary>Legacy Shaders/Diffuse のパスの並び（前面・追加の光・遅延。焼き込み用の META は版によって付く）。</summary>
        private static bool IsDiffusePasses(string[] m) =>
            (m.Length == 3 || (m.Length == 4 && Eq(m[3], "Meta"))) && Eq(m[0], "ForwardBase") && Eq(m[1], "ForwardAdd") && Eq(m[2], "Deferred");

        private static bool InDiffuseFallback(string name)
        {
            if (DiffuseFallback.Contains(name)) return true;
            foreach (string p in DiffuseFallbackPrefix) if (name.StartsWith(p, StringComparison.Ordinal)) return true;
            return false;
        }

        private static bool Has(ICollection<string> kw, string k) => kw != null && kw.Contains(k);

        private static Plan P(Kind kind, params string[] chain) => new Plan { Kind = kind, Chain = chain };
        private static Plan Named(Kind kind, params string[] chain) => new Plan { Kind = kind, Chain = chain, FromNames = true };

        /// <summary>
        /// 差し替え先。ゲームが持つ変種（キーワードの組）に合わせて選ぶ（2026-11-30 に本体の束の変種を読んだ: Standard は32組・
        /// Standard TwoSided は10組で透け無し・Specular は5組で透けも切り抜きも無し・粒子の Unlit は2組で光り無し・Unlit2 は16組）。
        /// </summary>
        public static Plan PlanFor(string name, ICollection<string> kw)
        {
            string n = name.ToLowerInvariant();
            bool blend = Has(kw, "_ALPHABLEND_ON"), premul = Has(kw, "_ALPHAPREMULTIPLY_ON"), mod = Has(kw, "_ALPHAMODULATE_ON");
            bool clip = Has(kw, "_ALPHATEST_ON"), glow = Has(kw, "_EMISSION");
            bool alpha = blend || premul || mod;

            switch (name)
            {
                case "Standard":
                    return P(Kind.Same, "Standard");
                case "Autodesk Interactive":
                    return P(Kind.Std, "Standard");
                case "Standard (Specular setup)":
                    return alpha || clip ? P(Kind.Std, "Standard") : P(Kind.Same, "Standard (Specular setup)", "Standard");
                case "Standard TwoSided":
                case "Standard Double Sided":
                case "Custom/Standard Two Sided":
                case "Custom/DoubleSided":
                case "Balrond-Standard-DoubleSided":
                case "Custom/Autodesk Interactive Two Sided":
                case "Standard (Specular setup) 2-sided":
                    return alpha ? P(Kind.Std, "Standard") : P(Kind.Std, "Standard TwoSided", "Standard");
                case "Particles/Standard Unlit":
                case "Particles/Standard Unlit2":
                {
                    Plan p = P(Kind.Particle, glow || clip ? "Particles/Standard Unlit2" : "Particles/Standard Unlit", "Particles/Standard Unlit", "Legacy Shaders/Particles/Alpha Blended");
                    p.ToAlphaBlend = premul || mod;
                    p.ForceEmission = clip;
                    return p;
                }
                case "Particles/Standard Surface":
                case "Particles/Standard Surface2":
                {
                    Plan p = P(Kind.Particle, "Particles/Standard Surface2", "Particles/Standard Unlit", "Legacy Shaders/Particles/Alpha Blended");
                    p.ToAlphaBlend = premul || mod;
                    return p;
                }
                case "Custom/BODYMAT":          // 鎧の絵の入れ物（VisEquipment が _ChestTex などを読む）。同じ欄を持つ本物へ。落とした品に1つだけ描かれる物がある（LogRazorbackLegs）
                    return P(Kind.Same, "Custom/Player");
                case "Custom/ArmorMatShader":   // HTD の鎧の絵の入れ物。女性用の欄（_ChestTexFemale など）を持つ本物が無い
                case "Nature/Terrain/Standard":
                    return P(Kind.Keep);
            }

            if (name.StartsWith("TextMeshPro/", StringComparison.Ordinal)) return P(Kind.Same, name, "TextMeshPro/Mobile/Distance Field");
            if (name.StartsWith("Custom/Outline", StringComparison.Ordinal)) return P(Kind.Invisible, name, "Unlit/Invis");

            if (name.StartsWith("Legacy Shaders/", StringComparison.Ordinal) || name.StartsWith("Mobile/", StringComparison.Ordinal))
            {
                if (n.Contains("particles/"))
                {
                    if (n.Contains("additive")) return P(Kind.Additive, name, "Legacy Shaders/Particles/Additive", "Particles/Standard Unlit");
                    return P(Kind.Alpha, name, "Legacy Shaders/Particles/Alpha Blended", "Particles/Standard Unlit");
                }
                if (n.Contains("/cutout/")) return Named(Kind.Cutout, "Standard TwoSided", "Standard");
                if (n.Contains("transparent/")) return Named(Kind.Transparent, name, "Legacy Shaders/Transparent/Diffuse", "Standard");
                return Named(Kind.Opaque, name, "Standard", "Legacy Shaders/Diffuse");
            }

            if (n.StartsWith("ciconia")) return Named(n.Contains("cutout") ? Kind.Cutout : Kind.Opaque, "Standard");
            if (n.StartsWith("ase/")) return Named(n.Contains("cutout") ? Kind.Cutout : Kind.Opaque, name, "Standard");   // ASE_StandartInnerGlow は鎧の体（粒子ではない）
            if (n.StartsWith("ui/")) return P(Kind.Ui, name, "UI/Default", "Sprites/Default");
            if (n.Contains("distort") || n.Contains("outline") || n.Contains("depthoffield"))
                return P(Kind.Invisible, name, "Unlit/Invis");                                              // 絵が浮き出るより消す
            if (n.Contains("multiply")) return Named(Kind.Alpha, name, "Legacy Shaders/Particles/Alpha Blended", "Particles/Standard Unlit");
            if (n.Contains("particle") || n.Contains("hovl") || n.Contains("beam") || n.Contains("smoke") || n.Contains("glow") ||
                n.Contains("additive") || n.Contains("fire") || n.Contains("lightning") || n.Contains("force field") || n.Contains("effect"))
            {
                bool add = n.Contains("add") || n.Contains("glow") || n.Contains("light") || n.Contains("fire") || n.Contains("force field");
                if (n.Contains("alpha blended")) add = false;   // Particles/Alpha Blended Intensify は重ねる方
                return add ? Named(Kind.Additive, name, "Legacy Shaders/Particles/Additive", "Particles/Standard Unlit", "Legacy Shaders/Particles/Alpha Blended")
                           : Named(Kind.Alpha, name, "Legacy Shaders/Particles/Alpha Blended", "Particles/Standard Unlit", "Sprites/Default");
            }
            if (n.Contains("cutout") || n.Contains("groundcover") || n.Contains("leaves") || n.Contains("foliage") || n.Contains("grass") ||
                n.Contains("tree"))
                return Named(Kind.Cutout, name, "Standard TwoSided", "Standard");
            if (n.Contains("transparent") || n.Contains("aquas")) return Named(Kind.Transparent, name, "Legacy Shaders/Transparent/Diffuse", "Standard");
            if (n.Contains("simplecolor") || n == "unlit/color") return P(Kind.UnlitColor, name, "Unlit/Color", "Standard");
            if (n.Contains("unlit")) return Named(Kind.Alpha, name, "Legacy Shaders/Particles/Alpha Blended", "Sprites/Default");
            if (n.Contains("two sided") || n.Contains("2-sided") || n.Contains("doublesided") || n.Contains("double sided") || n.Contains("twosided"))
                return Named(Kind.Opaque, name, alpha ? "Standard" : "Standard TwoSided", "Standard");
            return Named(Kind.Opaque, name, "Standard", "Legacy Shaders/Diffuse");
        }

        /// <summary>
        /// 光りの強さ（0 なら光らせない）。元のシェーダーに光りの切り替え（ASE の _EmissionSwitch）があって切なら 0、強さの欄（_EmissionMultiplayer）があれば掛ける。
        /// 値が -1 = その欄が無い。hasColor = 元に _EmissionColor がある。
        /// </summary>
        public static float Glow(bool hasColor, float maxColor, float sw, float multiplier)
        {
            if (sw >= 0f && sw < 0.5f) return 0f;
            if (hasColor && maxColor <= 0f) return 0f;
            return multiplier >= 0f ? multiplier : 1f;
        }

        /// <summary>VisEquipment が鎧の材質から読む欄。持っている材質は、同じ欄の無い先へ移さない（鎧が見えなくなる）。</summary>
        public static readonly string[] ArmorProps = { "_ChestTex", "_ChestBumpMap", "_ChestMetal", "_LegsTex", "_LegsBumpMap", "_LegsMetal" };

        /// <summary>色の欄の名前（先頭から、持っている物を使う）。</summary>
        public static readonly string[] ColorProps = { "_Color", "_TintColor", "_BaseColor", "_AlbedoColor", "_MainColor" };

        /// <summary>欄の名前から、絵の役を当てる（"main" 色・"bump" 法線・"emis" 光り・"" どれでもない）。</summary>
        public static string Role(string prop)
        {
            string n = prop.ToLowerInvariant();
            if (n == "_maintex") return "main";
            if (n.Contains("normal") || n.Contains("bump")) return n.Contains("detail") ? "" : "bump";
            if (n.Contains("emis") || n.Contains("glow")) return n.Contains("mask") || n.Contains("metal") ? "" : "emis";
            if (n.Contains("metal") || n.Contains("smooth") || n.Contains("gloss") || n.Contains("occlusion") || n.Contains("mask") || n.Contains("noise") ||
                n.Contains("flow") || n.Contains("_mt_") || n.Contains("disp") || n.Contains("detail") || n.Contains("shape") || n.Contains("ripple") || n.Contains("dissolve"))
                return n.Contains("albedo") && !n.Contains("detail") ? "main" : "";
            if (n.Contains("albedo") || n.Contains("diffuse") || n.Contains("base") || n.Contains("main") || n.Contains("color") || n.Contains("tex")) return "main";
            return "";
        }
    }
}
