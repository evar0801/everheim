using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// MagicRevamp の杖とワンドの説明文に、スクロールを込めて撃つ杖だと書く（2026-11-30 作者
    /// 「これらの選択が出来る杖Revampの全部の杖にスクロールを使用することがわかる説明か名前にしよう。」）。
    /// 対象は名前で決め打ちせず、MagicRevamp の杖の判定（ScrollCastRule.IsRevampStaff: 名前が $bmr_・弾の種類が $ammo_spells の武器）で拾う。
    /// 品の説明の語（$bmr_…_description）の後ろに語を1つ足す。言葉は日本語と英語（ほかの言語は英語）。
    /// </summary>
    internal static class ScrollStaffNote
    {
        internal const string Token = "$everheim_scrollstaff_note";
        internal const string Ja = "スクロールを込め、その魔法を放つ。";
        internal const string En = "It is loaded with scrolls and casts the spells written on them.";
        private static readonly MethodInfo AddWordMethod = AccessTools.Method(typeof(Localization), "AddWord");
        private static int _last = -1;

        /// <summary>説明文に語を足した形（もう入っていればそのまま）。</summary>
        internal static string Append(string description)
        {
            if (description != null && description.IndexOf(Token, StringComparison.Ordinal) >= 0) return description;
            return string.IsNullOrEmpty(description) ? Token : description + "\n" + Token;
        }

        /// <summary>対象の杖なら説明に足す（ゲームの外で試験する）。足す対象だったら true。</summary>
        internal static bool Mark(ItemDrop.ItemData item)
        {
            if (!ScrollCast.IsRevampStaff(item)) return false;
            item.m_shared.m_description = Append(item.m_shared.m_description);
            return true;
        }

        internal static void AddWords(Localization loc, string language)
        {
            if (loc == null || AddWordMethod == null) return;
            AddWordMethod.Invoke(loc, new object[] { Token.Substring(1), language == "Japanese" ? Ja : En });
        }

        internal static void Apply(ObjectDB db)
        {
            if (db == null || db.m_items == null || db.m_items.Count == 0) return;
            var names = new List<string>();
            foreach (GameObject go in db.m_items)
            {
                ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                if (d != null && Mark(d.m_itemData)) names.Add(go.name);
            }
            if (names.Count == _last) return;
            _last = names.Count;
            Plugin.Log.LogInfo($"{MagicConfig.Tag} SCROLLSTAFFNOTE 説明に足した杖 {names.Count} 本: {string.Join(",", names.ToArray())}");
        }
    }

    [HarmonyPatch(typeof(Localization), nameof(Localization.SetupLanguage))]
    public static class ScrollStaffNote_SetupLanguage
    {
        private static void Postfix(Localization __instance, string language)
        {
            try { ScrollStaffNote.AddWords(__instance, language); }
            catch (Exception e) { FirstN.Log("scrollstaff_words", 3, $"{MagicConfig.Tag} 杖の説明の語を足す所で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ScrollStaffNote_ObjectDBAwake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { ScrollStaffNote.Apply(__instance); }
            catch (Exception e) { FirstN.Log("scrollstaff_db", 3, $"{MagicConfig.Tag} 杖の説明で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ScrollStaffNote_ObjectDBCopy
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { ScrollStaffNote.Apply(__instance); }
            catch (Exception e) { FirstN.Log("scrollstaff_db", 3, $"{MagicConfig.Tag} 杖の説明で落ちた: {e.Message}"); }
        }
    }
}
