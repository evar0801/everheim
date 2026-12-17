using System;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 魔法 mod の処理が Everheim の値を上書き・二重掛けする所を止める（2026-11-27 作者
    /// 「魔法modはシステムの統合をEverheim側がすべての処理を担えるようにmod固有の設定が上書きしていることがないように調べてEverheimが上位になるように設定しておいてね。」）。
    /// 統合の表は docs/knowledge/仕組み/ の「魔法 mod の統合」。相手の型が無ければ当てない（Prepare）。
    ///
    /// ① MagicPlugin の Skills.GetSkillLevel の後置き（SkillsPatch.GetSkillLevel_Postfix）:
    ///    元素魔法・血の魔法の読みを「素のレベル＋ベルト＋状態の効果」で**置き換える**（__result = …）。
    ///    同じ優先度の後置き（Everheim の属性スキルの読み替え MagicElements・買ったレベル SkillSystem）より後に走ると、それを消す（当てる順で変わる）。
    ///    → 元の後置きを止め、ベルトの分（エレメンタリストの帯 +30・ネクロマンサーの帯 +30。MagicPlugin の cfg の値）だけを**足す**。順番に関わらず同じ結果になる。
    /// ② MagicPlugin の ItemData.GetDamage の後置き（ItemDataPatch.GetDamage_Postfix）:
    ///    ホグワーツの帯を着けていると、持ち物の全部の品の属性ダメージを ×(1＋元素魔法のスキル×3)（最大 ×4）。段の天井と帯（MagicPower）を素通りする。
    ///    → 止める。装備による火力の上乗せは Everheim の実効スキル（MagicTuning）の道で入れる（gear-axes の担当）。
    /// </summary>
    internal static class MagicModGuard
    {
        // 🔴 MagicPlugin は Everheim より後に読まれる。PatchAll の時点では型が無いので、見つかるまで毎回探す（null を覚えない）。
        //    当てるのは LatePatchAll（メニュー画面で Prepare を持つ差し込みを見直す）。
        private static Type _skills, _itemData, _config;
        internal static Type SkillsPatchType => _skills ?? (_skills = AccessTools.TypeByName("MagicPlugin.Patches.SkillsPatch"));
        internal static Type ItemDataPatchType => _itemData ?? (_itemData = AccessTools.TypeByName("MagicPlugin.Patches.ItemDataPatch"));
        private static Type ConfigSetupType => _config ?? (_config = AccessTools.TypeByName("MagicPlugin.Functions.ConfigSetup"));

        private static float Bonus(string field)
        {
            try
            {
                FieldInfo f = ConfigSetupType != null ? AccessTools.Field(ConfigSetupType, field) : null;
                return f?.GetValue(null) is ConfigEntry<float> e ? e.Value : 0f;
            }
            catch { return 0f; }
        }

        /// <summary>ベルトの分（判断。ゲームの外で試験する）: 置き換えではなく、今の値に足す。</summary>
        internal static float AddBelt(float current, bool hasBelt, float bonus) => hasBelt ? current + Math.Max(0f, bonus) : current;

        private static readonly int Elementalist = "bmp_elementalist".GetStableHashCode();
        private static readonly int Necromancer = "bmp_necromancer".GetStableHashCode();
        private static readonly AccessTools.FieldRef<Skills, Player> SkillsOwner = AccessTools.FieldRefAccess<Skills, Player>("m_player");

        internal static float SkillLevelGuarded(Skills skills, Skills.SkillType type, float current)
        {
            Player p = skills != null ? SkillsOwner(skills) : null;
            SEMan se = p != null ? p.GetSEMan() : null;
            if (se == null) return current;
            if (type == Skills.SkillType.ElementalMagic) return AddBelt(current, se.HaveStatusEffect(Elementalist), Bonus("_elementalistBeltBonus"));
            if (type == Skills.SkillType.BloodMagic) return AddBelt(current, se.HaveStatusEffect(Necromancer), Bonus("_necromancerBeltBonus"));
            return current;
        }
    }

    [HarmonyPatch]
    public static class MagicModGuard_MagicPlugin_SkillLevel
    {
        private static bool Prepare() => MagicModGuard.SkillsPatchType != null && AccessTools.Method(MagicModGuard.SkillsPatchType, "GetSkillLevel_Postfix") != null;
        private static MethodBase TargetMethod() => AccessTools.Method(MagicModGuard.SkillsPatchType, "GetSkillLevel_Postfix");

        // 相手の引数（Skills __instance, SkillType skillType, ref float __result）は位置で受ける（名前の __instance は Harmony の特別な名前と重なる）
        private static bool Prefix(object __0, Skills.SkillType __1, ref float __2)
        {
            if (MagicPowerConfig.GuardMods == null || !MagicPowerConfig.GuardOn) return true;
            try
            {
                if (__1 != Skills.SkillType.ElementalMagic && __1 != Skills.SkillType.BloodMagic) return false;
                __2 = MagicModGuard.SkillLevelGuarded(__0 as Skills, __1, __2);
                FirstN.Log("mguard_skill", 2, "[Everheim/魔法 mod の統合] MAGICGUARD_SKILL MagicPlugin のスキルの読みの置き換えを止め、帯の分だけ足した");
                return false;
            }
            catch (Exception e)
            {
                FirstN.Log("mguard_skill_err", 3, $"[Everheim/魔法 mod の統合] スキルの読みの見張りで落ちた（MagicPlugin のまま）: {e.Message}");
                return true;
            }
        }
    }

    [HarmonyPatch]
    public static class MagicModGuard_MagicPlugin_GetDamage
    {
        private static bool Prepare() => MagicModGuard.ItemDataPatchType != null && AccessTools.Method(MagicModGuard.ItemDataPatchType, "GetDamage_Postfix") != null;
        private static MethodBase TargetMethod() => AccessTools.Method(MagicModGuard.ItemDataPatchType, "GetDamage_Postfix");

        private static bool Prefix()
        {
            if (MagicPowerConfig.GuardMods == null || !MagicPowerConfig.GuardOn) return true;
            FirstN.Log("mguard_dmg", 1, "[Everheim/魔法 mod の統合] MAGICGUARD_BELT MagicPlugin のホグワーツの帯の属性ダメージの倍率を止めた");
            return false;
        }
    }
}
