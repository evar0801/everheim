using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 火力特化の服（装備の道すじの図・群「魔法」の「火力特化」）のセット効果（2026-11-25）。
    ///   作者「火力特化は止まっている間だけエイトル消費を下げ、火力をあげてほしい。属性攻撃に対する耐性も高い。
    ///   つまり、物理攻撃以外の耐性の耐性をこの系統に付与しよう。」
    /// 対象: 魔導士の一式（Spellslinger 黒い森〜霧の地・セット名「魔術」）・霜巨人のローブ・レイスの胸当て。
    ///   ① 止まっている間（地面の上で横の速さ StillSpeed 未満）だけ、魔法のスキル +StillSkill・詠唱の速さ +StillCast（足し方は MagicTuning）。
    ///      作者「止まっている間は魔術の扱いやすさがよくなるみたいな感じ…止まっている間は属性魔法と詠唱速度が大幅に上がる」（同じ日に「エイトル −30%・ダメージ +20%」から改めた）。
    ///      それまで BlackForestLines が常に当てていた「エイトルの消費 −20%」はやめた（BlackForestLines_Eitr）。
    ///   ② （2026-12-06 にやめた）炎・氷・雷・毒・霊のダメージに耐性。今はセット効果の属性の耐性を外す（作者「M3 耐性を全部外す＋×0.6」）。
    /// </summary>
    internal static class FirepowerSet
    {
        internal const float StillSkill = 30f;      // 止まっている間の魔法のスキル（属性魔法・血の魔法。MagicTuning の実効スキルへ足す）
        internal static float StillCast => CastSpeed.Frac("@still");   // 止まっている間の詠唱速度（tools/cast_speed.tsv）
        internal const float StillSpeed = 0.5f;     // これより遅ければ止まっている（m/秒・横だけ）

        /// <summary>魔導士の一式のほかに火力特化に置いた服のセット効果。魔導士の一式は BlackForestLines.HasMageSet が見る。</summary>
        internal static readonly string[] OtherSe = { "SetEffect_Frostmage", "SetEffect_Wraith" };
        internal static readonly string[] MageSe =
        {
            "SetEffect_Spellslinger_BF", "SetEffect_Spellslinger_Swamp", "SetEffect_Spellslinger_Mountain",
            "SetEffect_Spellslinger_Plains", "SetEffect_Spellslinger_Mistlands",
        };
        private static readonly int[] OtherHashes = Array.ConvertAll(OtherSe, s => s.GetStableHashCode());

        internal static string Tooltip =>
            $"止まっている間、魔法のスキル +{StillSkill:0}・詠唱速度 +{Mathf.RoundToInt(StillCast * 100f)}%。";

        internal static readonly HitData.DamageType[] Elements =
        {
            HitData.DamageType.Fire, HitData.DamageType.Frost, HitData.DamageType.Lightning, HitData.DamageType.Poison, HitData.DamageType.Spirit,
        };

        internal static bool Wearing(Character c)
        {
            if (c == null) return false;
            if (BlackForestLines.HasMageSet(c)) return true;
            SEMan m = c.GetSEMan();
            if (m == null) return false;
            foreach (int h in OtherHashes) if (m.HaveStatusEffect(h)) return true;
            return false;
        }

        internal static bool Still(Character c)
        {
            if (c == null || !c.IsOnGround()) return false;
            Vector3 v = c.GetVelocity();
            v.y = 0f;
            return v.magnitude < StillSpeed;
        }

        internal static bool Active(Character c) => c is Player && Wearing(c) && Still(c);

        internal static bool IsMagic(Skills.SkillType s) => s == Skills.SkillType.ElementalMagic || s == Skills.SkillType.BloodMagic;

        /// <summary>② 耐性とセット効果の説明（GearRoutes.ApplyItems から呼ぶ）。戻り値は当てたセット効果の数。</summary>
        internal static int ApplyStats(List<string> missing)
        {
            int n = 0;
            var names = new List<string>(MageSe);
            names.AddRange(OtherSe);
            // 霜巨人・レイスは、品が持つセット効果が ObjectDB の一覧のものと別の複製（GearDump の attachedTo で確かめた）。両方に当てる
            var targets = new List<SE_Stats>();
            var found = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in names)
                if (GearTweaks.FindStatusEffect(name) is SE_Stats a) { targets.Add(a); found.Add(name); }
            if (ObjectDB.instance != null)
                foreach (GameObject go in ObjectDB.instance.m_items)
                {
                    ItemDrop idp = go != null ? go.GetComponent<ItemDrop>() : null;
                    if (idp?.m_itemData?.m_shared?.m_setStatusEffect is SE_Stats b && names.Contains(b.name) && !targets.Contains(b)) { targets.Add(b); found.Add(b.name); }
                }
            foreach (string name in names) if (!found.Contains(name)) missing.Add(name);
            foreach (SE_Stats se in targets)
            {
                string name = se.name;
                // 2026-12-06 作者「M3 耐性を全部外す＋×0.6」: ② の属性の耐性はやめ、元の mod が付けていた属性の耐性も外す
                MagicAxes.StripResists(se, false);
                if (Array.IndexOf(OtherSe, name) >= 0)   // 魔導士の一式の説明と名前は BlackForestLines が書く
                {
                    // 2026-11-27 魔法の4軸: 霜巨人（霧の地の分かれ道）とレイス（灰の地）も「魔術・火力」で、+N は段の値（35・40）
                    float lv = name == "SetEffect_Wraith" ? MagicAxes.Skill(5) : MagicAxes.Skill(4);
                    se.m_name = MagicAxes.NameFire;
                    se.m_skillLevel = Skills.SkillType.ElementalMagic; se.m_skillLevelModifier = lv;
                    se.m_skillLevel2 = Skills.SkillType.BloodMagic; se.m_skillLevelModifier2 = lv;
                    se.m_tooltip = Tooltip;
                }
                n++;
            }
            return n;
        }
    }
}
