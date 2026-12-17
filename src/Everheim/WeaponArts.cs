using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 武器術のセット効果の共通の決まり（2026-11-22 作者）。
    ///
    /// 作者の言葉（逐語）:
    ///   「セット効果名を変えよう。できる限り、分かりやすい感じ"〇術"みたいな感じが良い。そしてそれをその後の同じ系統の装備でずっと使い続ける」
    ///   「全武器術セット効果、スキルレベル上昇と対象武器ダメージ%以外は軽装系は消費スタミナ-20%と攻撃速度を固定で+20%ずつ上昇、それ以外は両手武器のブロック力*1.2倍とよろけ-25%を固定でいこう。」
    ///   「素手のセット効果を攻撃速度+20%と、パリィ判定が0.06秒になって、めっちゃ小さくなるけど、防御値が30ふえるとかどう？こんな感じの推奨値が聞きたい。」
    ///
    /// 軽装（短剣術・剣術・軽装・棍棒術・軽装・槍術・軽装・拳術・弓術）: 攻撃のスタミナ −20%・攻撃の速さ +20%。
    /// 重装（斧術・剣術・重装・棍棒術・重装・槍術・重装）: 受けるよろけ −25%・両手武器で防ぐ力 ×1.2。名前の重装・軽装と効果を揃えた（2026-11-25 作者「全セット効果の重装と書かれた方は、攻撃スタミナ減少と攻撃速度をなくし、受けるよろけ −25%・両手武器で防ぐ力 ×1.2に変えておいて。逆に、軽装と書かれた方は攻撃スタミナ減少と攻撃速度で統一してほしい。」）。
    /// 拳術は軽装に加えて、パリィの受付 0.25 → 0.06 秒（Shields.ParryWindow）・素手で防ぐ力 +30。
    ///   2026-11-23 作者「狼王の鎧のパリィ受付は0.06秒が良い。この数値は、双剣のパリィより0.03秒短い値です。だから、素手のブロック力を30増やすという破格の効果をいれているのです。」（前は推奨の 0.10 秒）
    /// 盾術（受け止め）は盾の系統なので、この決まりの外（板金と同じ中身のまま）。
    /// 値は SE_Stats に入れられるもの（スタミナ・よろけ）はセット効果に書き、入れられないもの（攻撃の速さ・防ぐ力・パリィ）はここで当てる。
    /// どのセット効果がどの種類かは、書き換える側（GearTweaks・125_BlackForestLines）が Register で名前を登録する。
    /// </summary>
    internal static class WeaponArts
    {
        internal enum Kind { None, Light, Heavy, Fist }

        public const float LightAttackStamina = -0.20f, LightAttackSpeed = 1.20f;
        public const float HeavyStagger = -0.25f, HeavyTwoHandBlock = 1.20f;
        public const float FistParryWindow = 0.06f, FistBlockAdd = 30f;
        private const float VanillaParryWindow = 0.25f;

        private static readonly Dictionary<string, Kind> _arts = new Dictionary<string, Kind>(StringComparer.Ordinal);
        private static readonly AccessTools.FieldRef<SEMan, List<StatusEffect>> _list = AccessTools.FieldRefAccess<SEMan, List<StatusEffect>>("m_statusEffects");

        internal static void Register(string seName, Kind kind)
        {
            if (!string.IsNullOrEmpty(seName)) _arts[seName] = kind;
        }

        /// <summary>セット効果に書く値（軽装・重装・拳）。他の値は呼ぶ側が書く。</summary>
        internal static void WriteStats(SE_Stats s, Kind k)
        {
            if (s == null) return;
            if (k == Kind.Light || k == Kind.Fist) s.m_attackStaminaUseModifier = LightAttackStamina;
            if (k == Kind.Heavy) s.m_staggerModifier = HeavyStagger;
        }

        /// <summary>説明文の決まった後半（軽装・重装・拳）。</summary>
        internal static string Tail(Kind k)
        {
            switch (k)
            {
                case Kind.Light: return "攻撃のスタミナ −20%。攻撃の速さ +20%。";
                case Kind.Heavy: return "受けるよろけ −25%。両手武器で防ぐ力 ×1.2。";
                case Kind.Fist: return "攻撃のスタミナ −20%。攻撃の速さ +20%。素手で防ぐ力 +30。パリィの受付 0.06秒。";
                default: return "";
            }
        }

        /// <summary>この人が着ている武器術の種類（無ければ None）。</summary>
        internal static Kind Active(Character c)
        {
            if (c == null || _arts.Count == 0) return Kind.None;
            SEMan m = c.GetSEMan();
            List<StatusEffect> l = m != null ? _list(m) : null;
            if (l == null) return Kind.None;
            foreach (StatusEffect se in l)
            {
                if (se == null) continue;
                string n = se.name ?? "";
                if (n.EndsWith("(Clone)", StringComparison.Ordinal)) n = n.Substring(0, n.Length - 7);
                if (_arts.TryGetValue(n, out Kind k) && k != Kind.None) return k;
            }
            return Kind.None;
        }

        /// <summary>攻撃の速さの倍率（GearTweaks の攻撃速度の当て方に掛け足す）。</summary>
        internal static float AttackSpeed(Character c)
        {
            if (!BlackForestLinesConfig.IsOn()) return 1f;
            Kind k = Active(c);
            return k == Kind.Light || k == Kind.Fist ? LightAttackSpeed : 1f;
        }

        internal static bool IsTwoHanded(ItemDrop.ItemData w)
        {
            if (w == null || w.m_shared == null) return false;
            ItemDrop.ItemData.ItemType t = w.m_shared.m_itemType;
            return t == ItemDrop.ItemData.ItemType.TwoHandedWeapon || t == ItemDrop.ItemData.ItemType.TwoHandedWeaponLeft;
        }
    }

    /// <summary>防ぐとき: 重装は両手武器の防ぐ力 ×1.2、拳術は素手の防ぐ力 +30 とパリィの受付を短くする。どれもこの呼び出しの間だけ書き換えて戻す。</summary>
    [HarmonyPatch(typeof(Humanoid), "BlockAttack")]
    public static class WeaponArts_BlockAttack
    {
        private static readonly AccessTools.FieldRef<Humanoid, float> _timer = AccessTools.FieldRefAccess<Humanoid, float>("m_blockTimer");
        private static readonly Func<Humanoid, ItemDrop.ItemData> _blocker = AccessTools.MethodDelegate<Func<Humanoid, ItemDrop.ItemData>>(AccessTools.Method(typeof(Humanoid), "GetCurrentBlocker"));

        public struct State
        {
            public ItemDrop.ItemData.SharedData Shared;
            public float Power, PerLevel, Timer;
            public bool Touched, TimerTouched;
        }

        private static void Prefix(Humanoid __instance, out State __state)
        {
            __state = default(State);
            try
            {
                if (__instance == null || !BlackForestLinesConfig.IsOn()) return;
                WeaponArts.Kind k = WeaponArts.Active(__instance);
                if (k != WeaponArts.Kind.Heavy && k != WeaponArts.Kind.Fist) return;
                ItemDrop.ItemData b = _blocker(__instance);
                if (b == null || b.m_shared == null) return;
                if (k == WeaponArts.Kind.Heavy && WeaponArts.IsTwoHanded(b))
                {
                    __state = new State { Shared = b.m_shared, Power = b.m_shared.m_blockPower, PerLevel = b.m_shared.m_blockPowerPerLevel, Touched = true };
                    b.m_shared.m_blockPower *= WeaponArts.HeavyTwoHandBlock;
                    b.m_shared.m_blockPowerPerLevel *= WeaponArts.HeavyTwoHandBlock;
                }
                else if (k == WeaponArts.Kind.Fist && b.m_shared.m_skillType == Skills.SkillType.Unarmed)
                {
                    __state = new State { Shared = b.m_shared, Power = b.m_shared.m_blockPower, PerLevel = b.m_shared.m_blockPowerPerLevel, Touched = true };
                    b.m_shared.m_blockPower += WeaponArts.FistBlockAdd;   // 受付 0.06 秒は Shields.ParryWindow が決める（BlockAttack の 0.25 を置き換えている所）
                }
            }
            catch (Exception e) { FirstN.Log("arts_block", 3, "[WeaponArts] 防ぐ前の書き換えで失敗: " + e.Message); }
        }

        private static void Finalizer(Humanoid __instance, State __state)
        {
            try
            {
                if (__state.Touched && __state.Shared != null)
                {
                    __state.Shared.m_blockPower = __state.Power;
                    __state.Shared.m_blockPowerPerLevel = __state.PerLevel;
                }
            }
            catch (Exception e) { FirstN.Log("arts_block2", 3, "[WeaponArts] 防いだ後の戻しで失敗: " + e.Message); }
        }
    }
}
