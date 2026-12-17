using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 261_BackpackUtility — Jude's Equipment のバックパック（簡易・大型）を、肩（マントの枠）から便利枠の種類へ移す。
    /// ExtraSlots の追加の便利枠（常時枠）が装備効果とセット効果（積載 +100／+200）を付けるので、マントと同時に着けられる
    /// （2026-11-14 作者「常時枠に入れる」・自由枠は常時5＝バニラの便利枠1＋ExtraSlots の追加4）。
    ///   ExtraSlots が無いときは何もしない（便利枠が1つだけだとメギンギョルズと取り合いになるため）。
    ///   🔴 EpicLoot のエンチャントの候補は肩の27種から便利枠の24種に変わる。背中の見た目が出るかは未確認。
    /// </summary>
    internal static class BackpackUtilityConfig
    {
        public const string Section = "261_BackpackUtility";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Items;

        internal static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "true で、下の品を便利枠の種類にする（ExtraSlots が入っているときだけ）。");
            Items = c.Bind(Section, "Items", "BackpackSimple,BackpackHeavy", "便利枠へ移す品（ゲーム内部の名前・カンマ区切り）。");
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    internal static class BackpackUtility
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try
            {
                if (BackpackUtilityConfig.Enabled == null || !BackpackUtilityConfig.Enabled.Value || !SkillMule.Available()) return;
                int n = 0;
                foreach (string raw in BackpackUtilityConfig.Items.Value.Split(','))
                {
                    string name = raw.Trim();
                    if (name.Length == 0) continue;
                    GameObject go = __instance.GetItemPrefab(name);
                    ItemDrop d = go == null ? null : go.GetComponent<ItemDrop>();
                    if (d == null) continue;
                    if (d.m_itemData.m_shared.m_itemType != ItemDrop.ItemData.ItemType.Utility)
                    {
                        d.m_itemData.m_shared.m_itemType = ItemDrop.ItemData.ItemType.Utility;
                        n++;
                    }
                }
                if (n > 0) Plugin.Log.LogInfo($"[Everheim/バックパック] {n} 品を便利枠の種類にした");
            }
            catch (Exception e) { FirstN.Log("bp_util", 3, $"[Everheim/バックパック] 落ちた: {e.Message}"); }
        }
    }
}
