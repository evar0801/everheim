using System;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 276_StagbreakerName — エイクシュルが落とす鹿砕き（Therzie Warfare の SledgeStagbreaker_TW）に別の名前を付ける（2026-11-19）。
    ///
    /// 作者の言葉:「鹿砕きをふるえない。エイクシュルから落ちる特注品のやつ。通常モーションが変えられているし雷属性がついている奴。
    ///   ていうかあれ、ボスから落ちる鹿砕きだけモーション違うなら、名前を変えるべきじゃない？」
    ///
    /// SledgeStagbreaker_TW はバニラの鹿砕きと同じ名前の札（$item_stagbreaker）を使っているので、Therzie の訳の表では分けられない。
    /// ここで品の札を Everheim の札へ替え、言葉を足す（ObjectDB.Awake の後・Localization.SetupLanguage の後）。
    /// 振れない件の直しは ReplaceAttackAnimations.cs（連携の無い大槌に両手斧の動きを入れたとき、1撃目の名前にする）。
    /// </summary>
    internal static class StagbreakerNameConfig
    {
        public const string Section = "276_StagbreakerName";
        public static ConfigEntry<string> Prefab, NameJa, NameEn;

        public static void Bind(ConfigFile c)
        {
            Prefab = c.Bind(Section, "Prefab", "SledgeStagbreaker_TW", "名前を付け替える品（prefab 名）。空なら何もしない。");
            NameJa = c.Bind(Section, "NameJa", "雷鹿砕き", "日本語の名前（推奨で決めた＝作者未決裁）。");
            NameEn = c.Bind(Section, "NameEn", "Thunder Stagbreaker", "英語の名前。");
        }
    }

    internal static class StagbreakerName
    {
        internal const string Token = "$everheim_item_stagbreaker_tw";
        private static readonly MethodInfo AddWordMethod = AccessTools.Method(typeof(Localization), "AddWord");

        internal static void Apply(ObjectDB db)
        {
            string prefab = StagbreakerNameConfig.Prefab?.Value?.Trim();
            if (db == null || string.IsNullOrEmpty(prefab)) return;
            GameObject go = db.GetItemPrefab(prefab);
            ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
            if (d?.m_itemData?.m_shared == null || d.m_itemData.m_shared.m_name == Token) return;
            string before = d.m_itemData.m_shared.m_name;
            d.m_itemData.m_shared.m_name = Token;
            Plugin.Log.LogInfo($"[Everheim/名前] {prefab}: {before} → {Token}");
        }

        internal static void AddWords(Localization loc, string language)
        {
            if (loc == null || AddWordMethod == null) return;
            bool ja = string.Equals(language, "Japanese", StringComparison.OrdinalIgnoreCase);
            AddWordMethod.Invoke(loc, new object[] { Token.Substring(1), ja ? StagbreakerNameConfig.NameJa.Value : StagbreakerNameConfig.NameEn.Value });
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    internal static class StagbreakerName_ObjectDB
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { StagbreakerName.Apply(__instance); }
            catch (Exception e) { FirstN.Log("stag_name", 2, "[Everheim/名前] 付け替えられなかった: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Localization), nameof(Localization.SetupLanguage))]
    internal static class StagbreakerName_Words
    {
        private static void Postfix(Localization __instance, string language)
        {
            try { StagbreakerName.AddWords(__instance, language); }
            catch (Exception e) { FirstN.Log("stag_words", 2, "[Everheim/名前] 言葉を足せなかった: " + e.Message); }
        }
    }
}
