using System;
using BepInEx.Configuration;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// ドラゴンブレイド（BWA_DragonBlade）を手に持っている間だけ、ブロックのスキルを +N する。
    ///
    /// 逆コンパイルで確かめた土台（1.0 実機 dll・ilspycmd）:
    ///   ・`Skills.GetSkillLevel(SkillType)` が `GetSkill(t).m_level` を読み、
    ///     `m_player.GetSEMan().ModifySkillLevel(t, ref level)` を通してから `Mathf.Floor` する。
    ///     `Skills.GetSkillFactor` も `Character.GetSkillLevel` もこれを経由する。
    ///   ・`SEMan.ModifySkillLevel` は `m_statusEffects` を回して各 `StatusEffect.ModifySkillLevel` を呼ぶだけ。
    ///   ・スキル画面 `SkillsDialog` は `GetSkillLevel` と `skill.m_level` の差を `bonustext`（"+0" 書式）に出す。
    ///
    /// 作り: `SEMan.ModifySkillLevel` の Postfix で、その SEMan の持ち主の右手・左手を見て足す。
    ///   SharedData（m_equipStatusEffect を含む）を一切書き換えないので、既存の装備時状態異常と衝突しない。
    ///   毎回その時点の装備を読むので、外した瞬間に足されなくなる（状態を持たない）。
    /// </summary>
    internal static class DragonBladeSkillConfig
    {
        private const string Section = "87_DragonBladeSkill";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<int> BlockingBonus;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "ドラゴンブレイドを装備している間だけブロックのスキルを足す。false ならバニラどおり。");
            BlockingBonus = config.Bind(Section, "BlockingBonus", 10,
                "装備中に足すブロックのスキルの値（既定 10）。");
        }
    }

    internal static class DragonBladeSkill
    {
        public const string ItemName = "BWA_DragonBlade";

        private static readonly AccessTools.FieldRef<SEMan, Character> CharacterRef =
            AccessTools.FieldRefAccess<SEMan, Character>("m_character");

        internal static bool IsBlade(ItemDrop.ItemData item)
        {
            return item != null && item.m_dropPrefab != null && item.m_dropPrefab.name == ItemName;
        }

        internal static void Report(string when)
        {
            var db = ObjectDB.instance;
            if (db == null) return;
            var prefab = db.GetItemPrefab(ItemName);
            var drop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
            if (drop == null)
            {
                Plugin.Log.LogWarning($"[Everheim/ドラゴンブレイドのブロック] {ItemName} が ObjectDB に見つからない（{when}）。何もしない");
                return;
            }
            var se = drop.m_itemData.m_shared.m_equipStatusEffect;
            string seName = se != null ? se.name : "なし";
            Plugin.Log.LogInfo($"[Everheim/ドラゴンブレイドのブロック] 当てた（{when}）: {ItemName} を見つけた"
                + $"（装備時の状態異常: {seName}）。装備中はブロックのスキル +{DragonBladeSkillConfig.BlockingBonus.Value}");
        }

        internal static void Apply(SEMan seman, Skills.SkillType skill, ref float level)
        {
            if (skill != Skills.SkillType.Blocking) return;
            if (DragonBladeSkillConfig.Enabled == null || !DragonBladeSkillConfig.Enabled.Value) return;
            var h = CharacterRef(seman) as Humanoid;
            if (h == null) return;
            if (IsBlade(h.RightItem) || IsBlade(h.LeftItem))
                level += DragonBladeSkillConfig.BlockingBonus.Value;
        }
    }

    [HarmonyPatch(typeof(SEMan), nameof(SEMan.ModifySkillLevel))]
    public static class DragonBladeSkill_SEMan_ModifySkillLevel
    {
        private static void Postfix(SEMan __instance, Skills.SkillType skill, ref float level)
        {
            try { DragonBladeSkill.Apply(__instance, skill, ref level); }
            catch (Exception e) { Plugin.Log.LogError($"[Everheim/ドラゴンブレイドのブロック] SEMan.ModifySkillLevel で失敗: {e}"); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class DragonBladeSkill_ObjectDB_Awake
    {
        private static void Postfix()
        {
            try { DragonBladeSkill.Report("ObjectDB.Awake"); }
            catch (Exception e) { Plugin.Log.LogError($"[Everheim/ドラゴンブレイドのブロック] ObjectDB.Awake で失敗: {e}"); }
        }
    }
}
