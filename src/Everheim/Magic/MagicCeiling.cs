using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 火力の天井（設計の 1・2）: 攻撃魔法の1発は、同じ段階の近接武器（最大まで強化）と同じまで。
    ///
    /// ・段階ごとの天井は cfg の Caps（出どころ docs/research/gear_stats_1.0.md のバニラの近接武器・表は docs/design/magic_system.md）。
    /// ・杖・巻物の品のダメージ（ItemData.GetDamage の後置き）: 「最大まで強化したときの合計」が段階の天井を超える品は、
    ///   全部の品質を同じ割合で縮める（最大まで強化するとちょうど天井）。説明文の数字も同じ値になる。伐採・採掘は縮めない。
    /// ・杖＋巻物の足し算（MagicRevamp。Attack.ModifyDamage の前置き）: 合計が、巻物の段（7割）と杖の段（3割）から決めた天井を超えたら縮める。
    /// ・スキルによる倍率（0.4〜1.0倍）は、この後にゲーム本体が掛ける（近接武器と同じ）。
    /// 🔵 2026-11-27: 弾の側がダメージを持つ魔法（当たって出る子の弾・爆発・呼び出す弾）と、弱すぎる魔法の引き上げは MagicPower.cs（307_MagicPower）が持つ。
    ///   魔法の表で割合が決まる品は、ここでも MagicPower の割合を使う（帯が切れているとき・表に無い品は、今までどおり天井だけ）。
    /// </summary>
    internal static class MagicCeiling
    {
        private static string _capsRaw;
        private static readonly Dictionary<string, float> CapTable = new Dictionary<string, float>(StringComparer.Ordinal);
        private static readonly Dictionary<ItemDrop.ItemData.SharedData, float> Factor = new Dictionary<ItemDrop.ItemData.SharedData, float>();
        private static string _factorSig;

        internal static float CapOf(string tier)
        {
            string raw = MagicConfig.CapsNow;
            if (raw != _capsRaw)
            {
                _capsRaw = raw;
                CapTable.Clear();
                foreach (KeyValuePair<string, string> kv in MagicConfig.Pairs(raw))
                    if (float.TryParse(kv.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && v > 0f) CapTable[kv.Key] = v;
            }
            return tier != null && CapTable.TryGetValue(tier, out float c) ? c : 0f;
        }

        internal static float MaxTotal(ItemDrop.ItemData.SharedData s)
        {
            int steps = Math.Max(0, s.m_maxQuality - 1);
            return MagicSpells.DmgSum(s.m_damages) + MagicSpells.DmgSum(s.m_damagesPerLevel) * steps;
        }

        /// <summary>魔法の品（杖・巻物・巻物を込める杖）の段階。分からなければ null。</summary>
        internal static string TierOfItem(ItemDrop.ItemData item)
        {
            string tier = MagicSpells.TierOfItem(item);
            return MagicSpells.TierIndex(tier) >= 0 ? tier : null;
        }

        internal static string TierOfShared(ItemDrop.ItemData.SharedData s)
        {
            string tier = MagicSpells.TierOfShared(s);
            return MagicSpells.TierIndex(tier) >= 0 ? tier : null;
        }

        /// <summary>品のダメージに掛ける割合（1 なら縮めない）。</summary>
        internal static float FactorOf(ItemDrop.ItemData item)
        {
            ItemDrop.ItemData.SharedData s = item.m_shared;
            string sig = MagicConfig.CapsNow + "|" + MagicConfig.TiersNow + "|" + (MagicConfig.CeilingOn ? 1 : 0) + "|" + MagicSpells.All().Count;
            if (sig != _factorSig) { _factorSig = sig; Factor.Clear(); }
            // 火力の帯（MagicPower・307_MagicPower）が分かる魔法は、その割合（上げる・縮める）。帯の割合は魔法の表が変わると変わるので控えない
            if (MagicPower.TryItemFactor(item, out float pf)) return pf;
            if (Factor.TryGetValue(s, out float f)) return f;
            f = 1f;
            if (MagicConfig.CeilingOn)
            {
                string tier = TierOfItem(item);
                float cap = CapOf(tier);
                float max = MaxTotal(s);
                if (cap > 0f && max > cap) f = cap / max;
            }
            Factor[s] = f;
            return f;
        }

        internal static void Invalidate() { _factorSig = null; }

        internal static HitData.DamageTypes Scale(HitData.DamageTypes d, float f)
        {
            d.m_damage *= f; d.m_blunt *= f; d.m_slash *= f; d.m_pierce *= f; d.m_fire *= f;
            d.m_frost *= f; d.m_lightning *= f; d.m_poison *= f; d.m_spirit *= f;   // 伐採・採掘（m_chop・m_pickaxe）は触らない
            return d;
        }

        internal static bool IsMagicItem(ItemDrop.ItemData.SharedData s) => MagicSpells.IsStaffShared(s) || MagicSpells.IsScrollShared(s);

        /// <summary>杖＋巻物の合計の天井（巻物の段が主・杖の段が従＝MagicPowerMath.PairCap）。分からなければ 0。tier は巻物の段（分からなければ杖の段）。</summary>
        internal static float PairCap(ItemDrop.ItemData weapon, ItemDrop.ItemData ammo, out string tier)
        {
            tier = null;
            ItemDrop.ItemData real = MagicCast.HeldOf(weapon) ?? weapon;
            string wt = TierOfItem(real);
            string at = TierOfItem(ammo);
            int wi = MagicSpells.TierIndex(wt), ai = MagicSpells.TierIndex(at);
            if (wi < 0 && ai < 0) return 0f;
            tier = ai >= 0 ? at : wt;
            return MagicPowerMath.PairCap(ai >= 0 ? CapOf(at) : 0f, wi >= 0 ? CapOf(wt) : 0f, MagicSpells.DmgSum(ammo.GetDamage()), MagicPowerConfig.ScrollShareNow);
        }
    }

    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetDamage), new[] { typeof(int), typeof(float) })]
    public static class Magic_ItemData_GetDamage
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ItemDrop.ItemData __instance, ref HitData.DamageTypes __result)
        {
            try
            {
                if (__instance == null || __instance.m_shared == null || !MagicConfig.CeilingOn) return;
                if (!MagicCeiling.IsMagicItem(__instance.m_shared)) return;
                float f = MagicCeiling.FactorOf(__instance);
                if (Mathf.Abs(f - 1f) > 1e-4f) __result = MagicCeiling.Scale(__result, f);
            }
            catch (Exception e) { FirstN.Log("magic_cap_item", 3, $"{MagicConfig.Tag} 品の天井で落ちた（元の値を返す）: {e.Message}"); }
        }
    }

    /// <summary>杖＋巻物の合計を、段階の天井で頭打ちにする（スキルの倍率が掛かる前）。</summary>
    [HarmonyPatch(typeof(Attack), "ModifyDamage")]
    public static class Magic_Attack_ModifyDamage
    {
        private static void Prefix(Attack __instance, HitData hitData)
        {
            try
            {
                if (hitData == null || !MagicConfig.CeilingOn) return;
                if (!(MagicCast.AttackCharacter.GetValue(__instance) is Player p)) return;
                ItemDrop.ItemData weapon = MagicCast.AttackWeapon.GetValue(__instance) as ItemDrop.ItemData;
                if (weapon == null || !MagicSpells.IsStaffShared(weapon.m_shared)) return;
                ItemDrop.ItemData ammo = MagicCast.AttackAmmo.GetValue(__instance) as ItemDrop.ItemData;
                float total = MagicSpells.DmgSum(hitData.m_damage);
                string tier; float cap; float f = 1f;
                if (ammo != null && MagicSpells.IsScrollShared(ammo.m_shared))
                {
                    cap = MagicCeiling.PairCap(weapon, ammo, out tier);
                    if (cap > 0f && total > cap) { f = cap / total; hitData.m_damage = MagicCeiling.Scale(hitData.m_damage, f); }
                }
                else
                {
                    tier = MagicCeiling.TierOfItem(weapon);
                    cap = MagicCeiling.CapOf(tier);
                }
                if (p == Player.m_localPlayer && total > 0f)
                {
                    float raw = MagicSpells.DmgSum(weapon.m_shared.m_damages) + MagicSpells.DmgSum(weapon.m_shared.m_damagesPerLevel) * Math.Max(0, weapon.m_quality - 1)
                                + (ammo != null ? MagicSpells.DmgSum(ammo.m_shared.m_damages) : 0f);
                    string line = $"{MagicConfig.Tag} 天井: {(weapon.m_dropPrefab != null ? weapon.m_dropPrefab.name : "?")}{(ammo != null && ammo.m_dropPrefab != null ? "＋" + ammo.m_dropPrefab.name : "")}・段階 {tier ?? "不明"}・天井 {MagicConfig.N(cap)}・" +
                                  $"品の元の合計 {MagicConfig.N(raw)} → 撃つ値 {MagicConfig.N(MagicSpells.DmgSum(hitData.m_damage))}（スキルの倍率の前・品質 {weapon.m_quality}）";
                    if (MagicConfig.Verbose) Plugin.Log.LogInfo(line); else FirstN.Log("magic_cap_hit", 5, line);
                }
            }
            catch (Exception e) { FirstN.Log("magic_cap_hit_err", 3, $"{MagicConfig.Tag} 杖＋巻物の天井で落ちた（元の値で撃つ）: {e.Message}"); }
        }
    }
}
