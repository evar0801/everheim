using System;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 訳の鍵（$...）の終わりを、`$` と日本語などの非 ASCII の文字でも区切る（2026-11-27）。
    ///
    /// 友人の画面: 魔法の品の名前が「[mod_epicloot_me_addfrostresistance_prefix1$mod_epicloot_me_modifyarmor_suffix1のルーンのマント]」と出た。
    /// 作者:「英語になってる。修正して。」
    ///
    /// 原因（段B: assembly_guiutils.dll の Localization を ilspycmd で読んだ）:
    ///   Localization.FindNextWord は、鍵を「$ の次から、m_endChars（半角の空白と記号 " (){}[]+-!?/\\&%,.:-=<>\n"）のどれかが来るまで」と読む。
    ///   `$` も日本語も区切りに入っていない。EpicLoot の日本語の名前の書式（Japanese.json の mod_epicloot_fullnameformat "{0}{2}{1}"・
    ///   suffixformat "{0}の"）では、前の語の鍵・後ろの語の鍵・「のルーンのマント」がすき間なく続くので、全部で1つの鍵として読まれ、
    ///   訳が見つからずに "[...]" のまま出た（Japanese.json の訳した人のメモにも「直後はスペース必要?」とある）。
    /// 直し: 今までの区切りに加えて、`$` と 0x7F より上の文字でも鍵を終える。訳の鍵は英数字と _ でできているので、ほかの読み方は変わらない。
    /// </summary>
    internal static class LocKeyEnd
    {
        private static readonly char[] EndChars = " (){}[]+-!?/\\\\&%,.:-=<>\n".ToCharArray();

        internal static bool IsEnd(char c) => c == '$' || c > '\u007f' || Array.IndexOf(EndChars, c) >= 0;

        /// <summary>FindNextWord と同じ約束で次の鍵を探す（区切りだけを足した）。</summary>
        internal static bool NextWord(string text, int startIndex, out string word, out int wordStart, out int wordEnd)
        {
            word = null; wordStart = -1; wordEnd = -1;
            if (text == null || startIndex >= text.Length - 1) return false;
            wordStart = text.IndexOf('$', startIndex);
            if (wordStart == -1) { wordEnd = -1; return false; }
            int i = wordStart + 1;
            while (i < text.Length && !IsEnd(text[i])) i++;
            word = text.Substring(wordStart + 1, i - wordStart - 1);
            wordEnd = i;
            return true;
        }
    }

    [HarmonyPatch(typeof(Localization), "FindNextWord")]
    public static class Localization_FindNextWord_LocKeyEnd
    {
        private static bool Prefix(string text, int startIndex, ref string word, ref int wordStart, ref int wordEnd, ref bool __result)
        {
            try
            {
                __result = LocKeyEnd.NextWord(text, startIndex, out word, out wordStart, out wordEnd);
                return false;
            }
            catch (Exception) { return true; }   // 何かあればゲーム本体の読み方に任せる
        }
    }
}
