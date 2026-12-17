using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 作り直したスキル（ReplacedSkill）の専用アイコン（2026-11-18）。
    ///
    /// 作者の言葉（逐語）:「task1.作り直したスキルのアイコンイラストをバニラを意識しつつchatGPTに作らせる」
    ///
    /// PNG は dev/Everheim/Resources/skill_icons/&lt;スキルの Name&gt;.png に置き、dll に
    /// `Everheim.skillicon.&lt;Name&gt;.png` の名前で埋め込む（Everheim.csproj）。
    /// 読めないとき（PNG が無い・壊れている）は null を返し、呼び出し側が今までのアイテムのアイコンへ戻す。
    /// </summary>
    internal static class ReplaceSkillIcons
    {
        private const string Prefix = "Everheim.skillicon.";
        private static readonly Dictionary<string, Sprite> _cache = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);
        private static MethodInfo _loadImage;

        internal static Sprite Get(string skillName)
        {
            if (string.IsNullOrEmpty(skillName)) return null;
            if (_cache.TryGetValue(skillName, out Sprite cached)) return cached;
            Sprite s = null;
            try { s = Load(skillName); }
            catch (Exception e) { FirstN.Log("replace.icon", 3, "[Everheim/置き換え] スキルのアイコンを読めない: " + skillName + " " + e.Message); }
            _cache[skillName] = s;
            return s;
        }

        private static Sprite Load(string skillName)
        {
            Assembly asm = typeof(ReplaceSkillIcons).Assembly;
            using (Stream st = asm.GetManifestResourceStream(Prefix + skillName + ".png"))
            {
                if (st == null) return null;
                byte[] data;
                using (MemoryStream ms = new MemoryStream()) { st.CopyTo(ms); data = ms.ToArray(); }
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!LoadImage(tex, data)) return null;
                tex.name = "everheim_skill_" + skillName;
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.filterMode = FilterMode.Bilinear;
                Sprite sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
                sp.name = tex.name;
                return sp;
            }
        }

        /// <summary>`ImageConversion.LoadImage` を実行時に探す（csproj に ImageConversionModule の参照が無いため。ModerBreath.cs と同じ）。</summary>
        private static bool LoadImage(Texture2D tex, byte[] data)
        {
            if (_loadImage == null)
            {
                Type t = Type.GetType("UnityEngine.ImageConversion, UnityEngine.ImageConversionModule");
                if (t != null) _loadImage = t.GetMethod("LoadImage", new[] { typeof(Texture2D), typeof(byte[]) });
                if (_loadImage == null) throw new MissingMethodException("UnityEngine.ImageConversion.LoadImage が見つからない");
            }
            return (bool)_loadImage.Invoke(null, new object[] { tex, data });
        }
    }
}
