using System;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 修練士の装束（Vikings Magic の RDM_bforest_healer_*・4部位で SetEffect_healer_bforest）を、魔法を覚えるための服にする（2026-11-25）。
    /// 作者「修練士の装束を魔法系の全部の軸の黒い森において。セット効果は4つ集めたら発動で、効果は与えるダメージ-90%の代わりに学習効率が2倍になる。
    ///       敵に魔法をヒットさせたら追加で3回分の学習を加算する」
    ///   ・与えるダメージ −90% を外す（GearRoutes の ④。体力・スタミナ・エイトルの再生 ×1.3 は残す）
    ///   ・セット効果が付いている間、習得点（MagicBook.AddPoints）の入りを ×2
    ///   ・自分の魔法が敵に当たったら（元素魔法・血の魔法のスキルが上がる瞬間＝Player.RaiseSkill）、直前に撃った魔法へ3回分の習得点を足す。1発につき1回まで。足す分は ×2 しない
    /// </summary>
    internal static class InitiateSet
    {
        internal const string SeName = "SetEffect_healer_bforest";
        internal const string Tooltip = "習得点の入り ×2。魔法を敵に当てると、さらに3回分の習得点。";
        internal static readonly int SeHash = SeName.GetStableHashCode();
        internal const float LearnMul = 2f;
        internal const int HitCasts = 3;

        [ThreadStatic] internal static bool Bonus;   // 当てた分を足している最中は ×2 しない
        private static int _lastBonusCast = -1;

        internal static bool Wearing(Player p)
        {
            if (p == null || !GearTweaksConfig.On) return false;
            SEMan m = p.GetSEMan();
            return m != null && m.HaveStatusEffect(SeHash);
        }

        /// <summary>魔法が当たったとき: 直前に撃った魔法へ3回分の習得点。</summary>
        internal static void OnHit(Player p)
        {
            if (!MagicCast.LastCast(out MagicSpellInfo spell, out _)) return;
            if (spell == null || string.IsNullOrEmpty(spell.Id)) return;
            if ((spell.Elements & MagicElement.Heal) != 0) return;   // 回復は「敵に当てたら」に入れない（出す前の検証役の指摘・2026-11-25）
            if (MagicCast.CastCount == _lastBonusCast) return;   // 1発（複数の弾・範囲）で何度も足さない
            _lastBonusCast = MagicCast.CastCount;
            bool learned;
            Bonus = true;
            try { learned = MagicBook.AddPoints(p, spell.Id, HitCasts * MagicConfig.PointsPerCastNow); }
            finally { Bonus = false; }
            if (learned)
            {
                p.Message(MessageHud.MessageType.Center, "魔法を習得した: " + spell.Name);
                Plugin.Log.LogInfo($"[Initiate] 当てて習得: {spell.Id}");
                MagicApi.RaiseChanged();
            }
        }
    }

    [HarmonyPatch(typeof(MagicBook), nameof(MagicBook.AddPoints))]
    public static class InitiateSet_AddPoints
    {
        private static void Prefix(Player p, ref float amount)
        {
            try
            {
                if (!InitiateSet.Bonus && amount > 0f && InitiateSet.Wearing(p)) amount *= InitiateSet.LearnMul;
            }
            catch (Exception e) { FirstN.Log("initiate_learn", 3, "[Initiate] 習得点の倍で失敗: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.RaiseSkill))]
    public static class InitiateSet_Hit
    {
        // 魔法のスキル上げは MagicElements の前置きが本体を飛ばすが、後置きは走る
        private static void Postfix(Player __instance, Skills.SkillType skill)
        {
            try
            {
                if (skill != Skills.SkillType.ElementalMagic && skill != Skills.SkillType.BloodMagic) return;
                if (__instance == null || __instance != Player.m_localPlayer || !MagicConfig.On) return;
                if (!InitiateSet.Wearing(__instance)) return;
                InitiateSet.OnHit(__instance);
            }
            catch (Exception e) { FirstN.Log("initiate_hit", 3, "[Initiate] 当てた分の習得点で失敗: " + e.Message); }
        }
    }
}
