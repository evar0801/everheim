using System;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 手持ちの武器の攻撃ではない技（シールドバッシュ・兜割など）を、バニラの `Humanoid.StartAttack` と同じ手順で始める部品。
    /// 逆コンパイル（1.0・2026-11-14）で見た StartAttack の後半:
    ///   今の技があれば Stop して m_previousAttack へ → attack.Start(this, m_body, m_zanim, m_animEvent, m_visEquipment, item, m_previousAttack, m_timeSinceLastAttack, GetAttackDrawPercentage())
    ///   → 始まったら ClearActionQueue・StartAttackGroundCheck・m_currentAttack = attack・m_currentAttackIsSecondary・m_lastCombatTimer = 0。
    /// 前半の門（攻撃中・回避中・動けない・よろめき中など）は呼ぶ側で見る。
    /// 🔴 後で武器の技の道筋（docs/design/skill_system_requirements.md §8「技を1つ出す入口」）を作るときも、この部品を入口にする。
    /// </summary>
    internal static class CustomAttack
    {
        private static readonly AccessTools.FieldRef<Character, Rigidbody> Body = AccessTools.FieldRefAccess<Character, Rigidbody>("m_body");
        private static readonly AccessTools.FieldRef<Character, ZSyncAnimation> Zanim = AccessTools.FieldRefAccess<Character, ZSyncAnimation>("m_zanim");
        private static readonly AccessTools.FieldRef<Character, CharacterAnimEvent> AnimEvent = AccessTools.FieldRefAccess<Character, CharacterAnimEvent>("m_animEvent");
        private static readonly AccessTools.FieldRef<Humanoid, VisEquipment> Vis = AccessTools.FieldRefAccess<Humanoid, VisEquipment>("m_visEquipment");
        private static readonly AccessTools.FieldRef<Humanoid, Attack> CurrentRef = AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");
        private static readonly AccessTools.FieldRef<Humanoid, Attack> Previous = AccessTools.FieldRefAccess<Humanoid, Attack>("m_previousAttack");
        private static readonly AccessTools.FieldRef<Humanoid, bool> CurrentIsSecondary = AccessTools.FieldRefAccess<Humanoid, bool>("m_currentAttackIsSecondary");
        private static readonly AccessTools.FieldRef<Humanoid, float> SinceLast = AccessTools.FieldRefAccess<Humanoid, float>("m_timeSinceLastAttack");
        private static readonly AccessTools.FieldRef<Humanoid, float> LastCombat = AccessTools.FieldRefAccess<Humanoid, float>("m_lastCombatTimer");
        private static readonly Action<Humanoid> ClearActionQueue =
            AccessTools.MethodDelegate<Action<Humanoid>>(AccessTools.Method(typeof(Humanoid), "ClearActionQueue"));
        private static readonly Action<Humanoid> StartAttackGroundCheck =
            AccessTools.MethodDelegate<Action<Humanoid>>(AccessTools.Method(typeof(Humanoid), "StartAttackGroundCheck"));

        public static Attack Current(Humanoid h) => h == null ? null : CurrentRef(h);

        /// <summary>StartAttack の前半の門と同じ（技を始めてよい状態か）。</summary>
        public static bool CanStart(Humanoid h) =>
            h != null && !h.InAttack() && !h.InDodge() && h.CanMove() && !h.IsKnockedBack() && !h.IsStaggering() && !h.InMinorAction();

        /// <summary>`item` を持ち物として技 `a` を始める。始まったら true。</summary>
        public static bool Start(Humanoid h, Attack a, ItemDrop.ItemData item)
        {
            Attack cur = CurrentRef(h);
            if (cur != null)
            {
                cur.Stop();
                Previous(h) = cur;
                CurrentRef(h) = null;
            }
            if (!a.Start(h, Body(h), Zanim(h), AnimEvent(h), Vis(h), item, Previous(h), SinceLast(h), h.GetAttackDrawPercentage()))
                return false;
            ClearActionQueue(h);
            StartAttackGroundCheck(h);
            CurrentRef(h) = a;
            CurrentIsSecondary(h) = false;
            LastCombat(h) = 0f;
            return true;
        }
    }
}
