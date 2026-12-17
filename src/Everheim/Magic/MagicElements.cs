using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 属性スキル6つ（炎・氷・雷・毒・霊・回復。設計の 6・15・18）。
    ///
    /// ・元素魔法（と血の魔法）のスキルを読む所は、いま撃つ魔法に属性があれば、その属性スキルのレベルに読み替える
    ///   （Skills.GetSkillLevel の後置き）。ゲーム本体はこの値で 火力（0.4〜1.0倍）・エイトルの消費（最大33%減）・溜めの速さ を決めているので、
    ///   属性スキルが上がるほど、その属性の火力と詠唱の速さが上がる。近接武器のスキルと同じ曲線。
    /// ・自分の魔法が当たって元素魔法スキルが上がる所（Player.RaiseSkill）は、その魔法の属性スキルへ回す（2属性は両方）。
    ///   倍率は MagicCast が撃ったときに決める（元の杖×2・同じ属性の杖×1・別の杖×0.5）。
    /// ・回復の魔法は、撃つたびに回復スキルが伸びる（当たりが無いので）。回復スキルの効き目は エイトルの消費と溜めの速さ。
    /// ・召喚した生き物の当たりで血の魔法が上がる所（Character の中から Skills.RaiseSkill を直に呼ぶ）は触らない。
    /// </summary>
    internal static class MagicElements
    {
        internal static readonly MagicElement[] Order =
            { MagicElement.Fire, MagicElement.Frost, MagicElement.Lightning, MagicElement.Poison, MagicElement.Spirit, MagicElement.Heal };

        private static readonly string[] Names = { "MagicFire", "MagicFrost", "MagicLightning", "MagicPoison", "MagicSpirit", "MagicHeal" };
        private static readonly string[] Ja = { "炎の魔法", "氷の魔法", "雷の魔法", "毒の魔法", "霊の魔法", "回復の魔法" };
        private static readonly string[] En = { "Fire Magic", "Frost Magic", "Lightning Magic", "Poison Magic", "Spirit Magic", "Healing Magic" };
        private static readonly string[] Short = { "炎", "氷", "雷", "毒", "霊", "回復" };

        /// <summary>セーブに残る ID の元は Names。変えない。</summary>
        internal static readonly ResistSkill[] Skills6 = MakeSkills();

        private static ResistSkill[] MakeSkills()
        {
            var a = new ResistSkill[Names.Length];
            for (int i = 0; i < a.Length; i++) a[i] = new ResistSkill(Names[i]);
            return a;
        }

        internal static int IndexOf(MagicElement one)
        {
            for (int i = 0; i < Order.Length; i++) if (Order[i] == one) return i;
            return -1;
        }

        internal static ResistSkill SkillOf(MagicElement one)
        {
            int i = IndexOf(one);
            return i < 0 ? null : Skills6[i];
        }

        internal static int IndexOfSkill(Skills.SkillType id)
        {
            for (int i = 0; i < Skills6.Length; i++) if (Skills6[i].Id == id) return i;
            return -1;
        }

        internal static int IndexOfName(string name)
        {
            for (int i = 0; i < Names.Length; i++)
                if (string.Equals(Names[i], name, StringComparison.OrdinalIgnoreCase) || Short[i] == name || Ja[i] == name) return i;
            return -1;
        }

        public static float Level(Player p, MagicElement one)
        {
            ResistSkill s = SkillOf(one);
            return s == null || p == null ? 0f : s.Level(p);
        }

        /// <summary>魔法の属性（1つか2つ）の平均のレベル。火力・溜めの読み替えに使う。属性が無ければ -1。</summary>
        public static float MeanLevel(Player p, MagicElement elements)
        {
            float sum = 0f; int n = 0;
            foreach (MagicElement e in Order)
                if ((elements & e) != 0) { sum += Level(p, e); n++; }
            return n == 0 ? -1f : sum / n;
        }

        /// <summary>魔法の属性のうち一番低いレベル。反動の判定に使う。属性が無ければ -1。</summary>
        public static float MinLevel(Player p, MagicElement elements)
        {
            float min = float.MaxValue; int n = 0;
            foreach (MagicElement e in Order)
                if ((elements & e) != 0) { min = Mathf.Min(min, Level(p, e)); n++; }
            return n == 0 ? -1f : min;
        }

        public static string Label(MagicElement elements)
        {
            string s = "";
            for (int i = 0; i < Order.Length; i++)
                if ((elements & Order[i]) != 0) s += (s.Length > 0 ? "・" : "") + Short[i];
            return s;
        }

        /// <summary>属性スキルを上げる（factor は Skills.RaiseSkill と同じ単位）。上がったら知らせる。</summary>
        public static void Raise(Player p, MagicElement elements, float factor)
        {
            if (p == null || factor <= 0f) return;
            Skills skills = p.GetSkills();
            if (skills == null) return;
            foreach (MagicElement e in Order)
            {
                if ((elements & e) == 0) continue;
                ResistSkill rs = SkillOf(e);
                Skills.Skill skill = ResistSkill.Get(skills, rs.Id);
                if (skill == null) continue;
                float before = skill.m_level;
                if (skill.Raise(factor)) p.OnSkillLevelup(rs.Id, skill.m_level);
                if (MagicConfig.Verbose)
                    Plugin.Log.LogInfo($"{MagicConfig.Tag} 属性スキル {Short[IndexOf(e)]}: +{MagicConfig.N(factor)}（Lv {MagicConfig.N(before)} → {MagicConfig.N(skill.m_level)}・溜まり {MagicConfig.N(skill.m_accumulator)}）");
            }
        }

        public static void SetLevel(Player p, MagicElement one, float level)
        {
            ResistSkill rs = SkillOf(one);
            Skills skills = p != null ? p.GetSkills() : null;
            Skills.Skill skill = rs != null && skills != null ? ResistSkill.Get(skills, rs.Id) : null;
            if (skill == null) return;
            skill.m_level = Mathf.Clamp(level, 0f, 100f);
            skill.m_accumulator = 0f;
        }

        private static readonly MethodInfo AddWordMethod = AccessTools.Method(typeof(Localization), "AddWord");

        internal static void AddWords(Localization loc, string language)
        {
            if (loc == null || AddWordMethod == null) return;
            bool ja = language == "Japanese";
            for (int i = 0; i < Skills6.Length; i++)
            {
                string id = ((int)Skills6[i].Id).ToString(System.Globalization.CultureInfo.InvariantCulture);
                AddWordMethod.Invoke(loc, new object[] { "skill_" + id, ja ? Ja[i] : En[i] });
                string desc = i == 5
                    ? (ja ? "回復の魔法の腕前。上がるほど、回復の魔法のエイトルの消費が減り、詠唱が速くなる。20 で反動が消える。"
                          : "Skill with healing magic. Lowers Eitr cost and speeds up casting. Recoil disappears at 20.")
                    : (ja ? Short[i] + "の魔法の腕前。上がるほど、" + Short[i] + "の魔法の火力が上がり、詠唱が速くなる。20 で反動が消える。"
                          : "Skill with " + En[i].ToLowerInvariant() + ". Raises damage and casting speed. Recoil disappears at 20.");
                AddWordMethod.Invoke(loc, new object[] { "skill_" + id + "_description", desc });
            }
        }

        internal static void AddDefs(Skills skills)
        {
            if (skills == null || skills.m_skills == null) return;
            ObjectDB db = ObjectDB.instance;
            int[] se = { SEMan.s_statusEffectBurning, SEMan.s_statusEffectFrost, SEMan.s_statusEffectLightning, SEMan.s_statusEffectPoison, SEMan.s_statusEffectSpirit };
            Sprite fallbackE = null, fallbackB = null;
            foreach (Skills.SkillDef d in skills.m_skills)
            {
                if (d == null) continue;
                if (d.m_skill == Skills.SkillType.ElementalMagic) fallbackE = d.m_icon;
                if (d.m_skill == Skills.SkillType.BloodMagic) fallbackB = d.m_icon;
            }
            for (int i = 0; i < Skills6.Length; i++)
            {
                Skills.SkillDef def = Skills6[i].Def;
                if (def.m_icon == null)
                {
                    StatusEffect s = i < se.Length && db != null ? db.GetStatusEffect(se[i]) : null;
                    def.m_icon = s != null && s.m_icon != null ? s.m_icon : (i == 5 ? (fallbackB ?? fallbackE) : fallbackE);
                }
                if (!skills.m_skills.Contains(def)) skills.m_skills.Add(def);
            }
        }
    }

    [HarmonyPatch(typeof(Skills), nameof(Skills.Awake))]
    public static class Magic_Skills_Awake
    {
        private static void Postfix(Skills __instance)
        {
            try { MagicElements.AddDefs(__instance); }
            catch (Exception e) { FirstN.Log("magic_skill_awake", 3, $"{MagicConfig.Tag} 属性スキルの登録で落ちた: {e.Message}"); }
        }
    }

    /// <summary>Skills.Load は IsSkillValid が false の ID を読み飛ばす（＝消える）。自分の ID は true。</summary>
    [HarmonyPatch(typeof(Skills), "IsSkillValid")]
    public static class Magic_Skills_IsSkillValid
    {
        private static void Postfix(Skills.SkillType type, ref bool __result)
        {
            if (!__result && MagicElements.IndexOfSkill(type) >= 0) __result = true;
        }
    }

    /// <summary>`raiseskill MagicFire 10` を通す（バニラは名前を enum で探す）。</summary>
    [HarmonyPatch(typeof(Skills), nameof(Skills.CheatRaiseSkill))]
    public static class Magic_Skills_CheatRaiseSkill
    {
        private static bool Prefix(Skills __instance, string name, float value)
        {
            int i = MagicElements.IndexOfName(name);
            if (i < 0) return true;
            Skills.Skill skill = ResistSkill.Get(__instance, MagicElements.Skills6[i].Id);
            if (skill == null) return true;
            skill.m_level = Mathf.Clamp(skill.m_level + value, 0f, 100f);
            skill.m_accumulator = 0f;
            Plugin.Log.LogInfo($"{MagicConfig.Tag} raiseskill: {name} Lv {MagicConfig.N(skill.m_level)}");
            return false;
        }
    }

    [HarmonyPatch(typeof(Skills), nameof(Skills.CheatResetSkill))]
    public static class Magic_Skills_CheatResetSkill
    {
        private static bool Prefix(Skills __instance, string name)
        {
            int i = MagicElements.IndexOfName(name);
            if (i < 0) return true;
            Skills.Skill skill = ResistSkill.Get(__instance, MagicElements.Skills6[i].Id);
            if (skill == null) return true;
            skill.m_level = 0f;
            skill.m_accumulator = 0f;
            return false;
        }
    }

    [HarmonyPatch(typeof(Localization), nameof(Localization.SetupLanguage))]
    public static class Magic_Localization_SetupLanguage
    {
        private static void Postfix(Localization __instance, string language)
        {
            try { MagicElements.AddWords(__instance, language); }
            catch (Exception e) { FirstN.Log("magic_words", 3, $"{MagicConfig.Tag} 文言の差し込みで落ちた: {e.Message}"); }
        }
    }

    /// <summary>
    /// 元素魔法・血の魔法のレベルを読む所を、いま撃つ魔法の属性スキルに読み替える（本人だけ）。
    /// 属性の無い魔法（召喚・守り・打撃だけの杖）は読み替えない（バニラのスキルのまま）。
    /// </summary>
    [HarmonyPatch(typeof(Skills), nameof(Skills.GetSkillLevel))]
    public static class Magic_Skills_GetSkillLevel
    {
        private static readonly FieldInfo PlayerField = AccessTools.Field(typeof(Skills), "m_player");

        private static void Postfix(Skills __instance, Skills.SkillType skillType, ref float __result)
        {
            if (skillType != Skills.SkillType.ElementalMagic && skillType != Skills.SkillType.BloodMagic) return;
            Player me = Player.m_localPlayer;
            if (me == null || !MagicConfig.On) return;
            try
            {
                if (!ReferenceEquals(PlayerField?.GetValue(__instance), me)) return;
                MagicSpellInfo spell = MagicCast.Current(me);
                if (spell == null || spell.Elements == MagicElement.None) return;
                float lv = MagicElements.MeanLevel(me, spell.Elements);
                if (lv >= 0f) __result = Mathf.Floor(lv);
            }
            catch (Exception e) { FirstN.Log("magic_skill_level", 3, $"{MagicConfig.Tag} スキルの読み替えで落ちた（バニラの値を返す）: {e.Message}"); }
        }
    }

    /// <summary>自分の魔法が当たって上がる元素魔法・血の魔法を、その魔法の属性スキルへ回す。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.RaiseSkill))]
    public static class Magic_Player_RaiseSkill
    {
        private static bool Prefix(Player __instance, Skills.SkillType skill, float value)
        {
            if (skill != Skills.SkillType.ElementalMagic && skill != Skills.SkillType.BloodMagic) return true;
            if (__instance != Player.m_localPlayer || !MagicConfig.On) return true;
            try
            {
                if (!MagicCast.LastCast(out MagicSpellInfo spell, out float mult)) return true;
                if (spell.Elements == MagicElement.None) return true;
                if ((spell.Elements & MagicElement.Heal) != 0) return false;   // 回復は撃ったときに数えてある
                float m = 1f;
                __instance.GetSEMan().ModifyRaiseSkill(skill, ref m);
                MagicElements.Raise(__instance, spell.Elements, value * m * mult);
                return false;
            }
            catch (Exception e)
            {
                FirstN.Log("magic_raise", 3, $"{MagicConfig.Tag} 属性スキルへ回す所で落ちた（バニラのスキルを上げる）: {e.Message}");
                return true;
            }
        }
    }
}
