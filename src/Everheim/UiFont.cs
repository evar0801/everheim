using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// Everheim が作る窓（呪文帳・能力値の追加分・技の窓・スキル開放）の字体を1つに揃える。
    /// 本文＝Valheim-AveriaSerifLibre（呪文帳と同じ。2026-11-23 作者「文字フォントは呪文の方に合わせられた？…あのドット文字みたいなのが嫌いだった」）、窓の題＝Valheim-Norsebold（バニラの「SKILLS」「CRAFTING」と同じ）。
    /// 2026-11-23 作者「あくてぃぶスキルページの文字フォントが嫌すぎる」: 技の窓はドット絵の Prstartk、呪文帳は AveriaSerif で、
    /// 窓ごとに字体が違い、Prstartk は幅を食って「Techni…」「Availa…」と切れていた。5つの字体をゲームの中で撮り比べた（DECISIONS を `字体を揃えた` で Grep）。
    /// 元の字が縁取りの素材（名前に Outline）なら、縁取りを残した素材を作って使う。
    /// </summary>
    internal static class UiFont
    {
        internal const string BodyName = "Valheim-AveriaSerifLibre";
        internal const string TitleName = "Valheim-Norsebold";
        private static readonly Dictionary<string, TMP_FontAsset> Fonts = new Dictionary<string, TMP_FontAsset>();
        private static readonly Dictionary<string, Material> Outlined = new Dictionary<string, Material>();

        internal static TMP_FontAsset Find(string name)
        {
            if (Fonts.TryGetValue(name, out TMP_FontAsset f) && f != null) return f;
            f = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().FirstOrDefault(x => x != null && x.name == name);
            if (f != null) Fonts[name] = f;
            return f;
        }

        internal static TMP_FontAsset Body() => Find(BodyName);
        internal static TMP_FontAsset Title() => Find(TitleName);

        /// <summary>字を本文（title=true なら題）の字体にする。見つからなければ何もしない。</summary>
        internal static TMP_Text Apply(TMP_Text t, bool title = false)
        {
            if (t == null) return null;
            TMP_FontAsset f = title ? Title() : Body();
            if (f == null || t.font == f) return t;
            Material old = t.fontSharedMaterial;
            bool outline = old != null && old.name.IndexOf("Outline", StringComparison.OrdinalIgnoreCase) >= 0;
            t.font = f;
            t.fontSharedMaterial = outline ? OutlineOf(f, old) : f.material;
            return t;
        }

        /// <summary>この下の字を全部揃える（題の名前の字だけ題の字体）。</summary>
        internal static void ApplyAll(GameObject root, params string[] titleNames)
        {
            if (root == null) return;
            foreach (TMP_Text t in root.GetComponentsInChildren<TMP_Text>(true))
                Apply(t, titleNames != null && titleNames.Contains(t.gameObject.name));
        }

        /// <summary>
        /// その字体の絵（アトラス）を使う縁取りの素材。ゲームの中に無ければ縁取りなしの素材。
        /// 🔴 別の字体の縁取りの素材を写して絵だけ差し替える形は、字が崩れた模様になった（2026-11-23 通し試験の写真）ので作らない。
        /// </summary>
        private static Material OutlineOf(TMP_FontAsset f, Material like)
        {
            string key = f.name;
            if (Outlined.TryGetValue(key, out Material m) && m != null) return m;
            Texture atlas = f.atlasTexture;
            m = Resources.FindObjectsOfTypeAll<Material>().FirstOrDefault(x => x != null && x.name.IndexOf("Outline", StringComparison.OrdinalIgnoreCase) >= 0
                    && x.HasProperty(ShaderUtilities.ID_MainTex) && atlas != null && x.GetTexture(ShaderUtilities.ID_MainTex) == atlas)
                ?? f.material;
            Outlined[key] = m;
            return m;
        }
    }
}
