using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 魔法の「実効スキル」と「詠唱の速さ」を1か所にまとめる（2026-11-25）。
    ///   作者「止まっている間は属性魔法と詠唱速度が大幅に上がる」「属性魔法スキルの1あたりの数値の変動でかかわるステータスを明確化し、
    ///   意志と装備の魔法ダメージを属性魔法スキルの上下を通して影響させればいい」「装備の詠唱速度と知識ステータスが上げる詠唱速度も
    ///   どちらもおなじ値にかかわらせたい。乗算じゃなくて加算させたいのです。」
    ///
    /// ① 実効スキル（元素魔法・血の魔法。属性のある魔法では属性スキル）＝ 素のスキル ＋ 足し算の上乗せ:
    ///     装備の「属性魔法 +N」（SEMan.ModifySkillLevel）＋ 装備の「魔法のダメージ +x%」を x レベルに換えた分（DamageLevels）
    ///     ＋ 意志（能力値の曲線の値をそのままレベルに）＋ 止まっている間（火力特化の服 FirepowerSet.StillSkill）。
    ///   スキル1あたりの効き（ゲーム本体）: 火力の中心 +0.6%点（0 で 0.4倍・100 で 1.0倍・±0.15 のぶれ）・エイトルの消費 −0.33%（100 で −33%）・狙いの正確さ。
    ///   100 を超えた分は火力だけ同じ割合で伸びる（本体は 100 で頭打ちなので GetRandomSkillFactor の後置きで足す）。エイトルは −33% で止まる。
    /// ② 詠唱速度（1つの合計・足し算）＝ 1 ＋ 知恵のスキル ＋ 属性スキル ＋ 知識（Dark and Darker の曲線）＋ 装備 ＋ エンチャント ＋ 軽装・止まっている間・回復の服。
    ///     値の正本は tools/cast_speed.tsv（CastSpeed.cs）。溜めの魔法は秒数だけ、溜めの無い魔法の武器は動きの速さだけに効く（二重にしない）。
    ///   魔法以外の武器は今までどおり（武器ごとの係数 × 軽装の +20%）。
    /// </summary>
    internal static class MagicTuning
    {
        internal const float OverPerLevel = 0.006f;   // 100 を超えた1レベルぶんの火力（本体の 0.4→1.0 と同じ割合）

        /// <summary>装備の「魔法のダメージ +x%」をスキルのレベルに換えた表（セット効果の名前 → レベル）。ApplyDamageToSkill が作る。</summary>
        internal static readonly Dictionary<string, float> DamageLevels = new Dictionary<string, float>(StringComparer.Ordinal);

        internal static bool IsMagic(Skills.SkillType s) => s == Skills.SkillType.ElementalMagic || s == Skills.SkillType.BloodMagic;
        internal static bool IsMagic(ItemDrop.ItemData w) => w?.m_shared != null && IsMagic(w.m_shared.m_skillType);

        /// <summary>意志の分（レベル）。</summary>
        internal static float WillLevels(Player p) => SkillSystem.AttrFactor(p, Attr.Will, "WilM", SkillSystemConfig.WillMagicPct, 1f);

        /// <summary>装備の「魔法のダメージ +x%」を換えた分（レベル）。</summary>
        internal static float GearDamageLevels(Player p)
        {
            SEMan m = p?.GetSEMan();
            if (m == null || DamageLevels.Count == 0) return 0f;
            float sum = 0f;
            foreach (StatusEffect se in m.GetStatusEffects())
                if (se != null && DamageLevels.TryGetValue(se.name.Replace("(Clone)", ""), out float lv)) sum += lv;
            return sum;
        }

        /// <summary>装備の「属性魔法 +N」（元素魔法に掛かる分）。</summary>
        internal static float GearSkillLevels(Player p)
        {
            SEMan m = p?.GetSEMan();
            if (m == null) return 0f;
            float x = 0f;
            m.ModifySkillLevel(Skills.SkillType.ElementalMagic, ref x);
            return x;
        }

        internal static float StillLevels(Player p) => FirepowerSet.Active(p) ? FirepowerSet.StillSkill : 0f;

        /// <summary>素のスキルに足す分（属性スキルに読み替えるとき）。</summary>
        internal static float ElementBonus(Player p) => GearSkillLevels(p) + GearDamageLevels(p) + WillLevels(p) + StillLevels(p) + MagicAxes.ElementLevels(p);   // 回復・血の軸の +N（2026-11-27）

        /// <summary>ゲーム本体の読み（装備の +N は本体が足している）に足す分（属性の無い魔法）。</summary>
        internal static float VanillaBonus(Player p) => GearDamageLevels(p) + WillLevels(p) + StillLevels(p);

        /// <summary>② 詠唱の速さ（1 ＋ 上乗せ）。</summary>
        internal static float CastSpeed(Character c) => CastSpeed(c, MagicSkillOf(c));

        private static Skills.SkillType MagicSkillOf(Character c)
        {
            ItemDrop.ItemData w = c is Humanoid h ? h.GetCurrentWeapon() : null;
            return IsMagic(w) ? w.m_shared.m_skillType : Skills.SkillType.ElementalMagic;
        }

        internal static float CastSpeed(Character c, Skills.SkillType skill)
        {
            if (!(c is Player p)) return 1f;
            float other = 0f;
            if (WeaponArts.AttackSpeed(c) > 1f) other += Everheim.CastSpeed.Of("@light");
            if (FirepowerSet.Active(c)) other += Everheim.CastSpeed.Of("@still");
            other += MagicAxes.CastAdd(p) * 100f;   // 魔術・回復: 回復の魔法の詠唱（動いていても・2026-11-27）
            return Everheim.CastSpeed.Total(Everheim.CastSpeed.WisdomLevel(p), Everheim.CastSpeed.Of("@wisdom_per_level"),
                p.GetSkillFactor(skill) * 100f, Everheim.CastSpeed.Of("@element_per_level"),
                SkillSystem.AttrFactor(p, Attr.Knowledge, "KnoE", SkillSystemConfig.KnoEitrPct) * 100f,
                Everheim.CastSpeed.GearPct(p), Everheim.CastSpeed.EnchantPct(p), other);
        }

        /// <summary>溜めの無い魔法の武器（連射・装填）の動きの速さ。溜めの魔法は秒数に効くので 1。</summary>
        internal static float RapidSpeed(Character c, ItemDrop.ItemData w)
            => MagicCharge.IsCharged(w) || (w?.m_shared?.m_attack != null && w.m_shared.m_attack.m_bowDraw) ? 1f
               : Mathf.Min(CastSpeed(c, w.m_shared.m_skillType), 1f + Everheim.CastSpeed.Frac("@rapid_cap"));

        /// <summary>属性のある魔法を撃とうとしているか（MagicElements が読みを属性スキルに置き換える場合）。</summary>
        internal static bool Replaced(Player p)
        {
            if (!MagicConfig.On) return false;
            MagicSpellInfo s = MagicCast.Current(p);
            return s != null && s.Elements != MagicElement.None;
        }

        /// <summary>装備の「魔法のダメージ +x%」を「スキル +x」に換える（GearRoutes.ApplyItems から呼ぶ）。戻り値は換えたセット効果の数。</summary>
        internal static int ApplyDamageToSkill()
        {
            var seen = new HashSet<SE_Stats>();
            var list = new List<SE_Stats>();
            if (ObjectDB.instance == null) return 0;
            foreach (StatusEffect s in ObjectDB.instance.m_StatusEffects) if (s is SE_Stats st && seen.Add(st)) list.Add(st);
            foreach (GameObject go in ObjectDB.instance.m_items)
            {
                ItemDrop.ItemData.SharedData sh = go != null ? go.GetComponent<ItemDrop>()?.m_itemData?.m_shared : null;
                if (sh == null) continue;
                if (sh.m_setStatusEffect is SE_Stats a && seen.Add(a)) list.Add(a);
                if (sh.m_equipStatusEffect is SE_Stats b && seen.Add(b)) list.Add(b);
                if (sh.m_consumeStatusEffect is SE_Stats c && seen.Add(c)) list.Add(c);
            }
            int n = 0;
            foreach (SE_Stats se in list)
            {
                if (!IsMagic(se.m_modifyAttackSkill)) continue;
                float lv;
                if (Mathf.Abs(se.m_damageModifier - 1f) > 0.0001f)
                {
                    lv = Mathf.Round((se.m_damageModifier - 1f) * 100f);
                    DamageLevels[se.name] = lv;
                    se.m_damageModifier = 1f;
                    se.m_modifyAttackSkill = Skills.SkillType.None;
                }
                else if (!DamageLevels.TryGetValue(se.name, out lv)) continue;
                string tag = $"魔法のスキル +{lv:0}。";
                if (se.m_tooltip == null || !se.m_tooltip.Contains(tag)) se.m_tooltip = (string.IsNullOrEmpty(se.m_tooltip) ? "" : se.m_tooltip + "\n") + tag;
                n++;
            }
            return n;
        }
    }

    /// <summary>① 属性スキルの読み（火力・溜め・エイトル）と反動の判定に上乗せを足す。</summary>
    [HarmonyPatch(typeof(MagicElements), nameof(MagicElements.MeanLevel))]
    public static class MagicTuning_Mean
    {
        private static void Postfix(Player p, ref float __result)
        {
            try { if (__result >= 0f && p != null && p == Player.m_localPlayer) __result += MagicTuning.ElementBonus(p); }
            catch (Exception e) { FirstN.Log("mt_mean", 3, "[Everheim/魔法の実効スキル] " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(MagicElements), nameof(MagicElements.MinLevel))]
    public static class MagicTuning_Min
    {
        private static void Postfix(Player p, ref float __result)
        {
            try { if (__result >= 0f && p != null && p == Player.m_localPlayer) __result += MagicTuning.ElementBonus(p); }
            catch (Exception e) { FirstN.Log("mt_min", 3, "[Everheim/魔法の実効スキル] " + e.Message); }
        }
    }

    /// <summary>① 属性の無い魔法（召喚・守り・属性の無い杖）は、本体の読みに 意志・装備の換算・止まっている間 を足す。</summary>
    [HarmonyPatch(typeof(Skills), nameof(Skills.GetSkillLevel))]
    public static class MagicTuning_SkillLevel
    {
        private static readonly AccessTools.FieldRef<Skills, Player> Owner = AccessTools.FieldRefAccess<Skills, Player>("m_player");

        [HarmonyPriority(Priority.Low)]   // MagicElements の読み替え（Normal）の後
        private static void Postfix(Skills __instance, Skills.SkillType skillType, ref float __result)
        {
            if (!MagicTuning.IsMagic(skillType)) return;
            try
            {
                Player p = Owner(__instance);
                if (p == null || p != Player.m_localPlayer || MagicTuning.Replaced(p)) return;
                __result += MagicTuning.VanillaBonus(p);
            }
            catch (Exception e) { FirstN.Log("mt_level", 3, "[Everheim/魔法の実効スキル] " + e.Message); }
        }
    }

    /// <summary>① 100 を超えた分の火力（本体は 100 で頭打ち）。</summary>
    [HarmonyPatch(typeof(Skills), nameof(Skills.GetRandomSkillFactor))]
    public static class MagicTuning_Over
    {
        private static readonly AccessTools.FieldRef<Skills, Player> Owner = AccessTools.FieldRefAccess<Skills, Player>("m_player");

        private static void Postfix(Skills __instance, Skills.SkillType skillType, ref float __result)
        {
            if (!MagicTuning.IsMagic(skillType)) return;
            try
            {
                Player p = Owner(__instance);
                if (p == null || p != Player.m_localPlayer) return;
                float lv = __instance.GetSkillLevel(skillType);
                if (lv > 100f) __result += (lv - 100f) * MagicTuning.OverPerLevel;
            }
            catch (Exception e) { FirstN.Log("mt_over", 3, "[Everheim/魔法の実効スキル] " + e.Message); }
        }
    }
}
