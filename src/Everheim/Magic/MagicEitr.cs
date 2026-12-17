using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 巻物を込めて撃つときのエイトルを、巻物の値にする（2026-11-30 作者「消費エイトルが少なすぎてマジで無法。」）。
    ///
    /// 原因（段B・assembly_valheim 1.0 と MagicRevamp 1.5.1 を ilspycmd で読んだ）:
    ///   ゲーム本体の Attack.GetAttackEitr(Character, ItemData) は、撃っている攻撃（写し）ではなく weapon.m_shared.m_attack（写しの元）の m_attackEitr を読む。
    ///   MagicRevamp はその読みを自分の関数に替えるが、その関数は「渡された Attack の m_character」を見る。写しの元の m_character はいつも空なので、
    ///   巻物の値に替わらず、手の杖の値（素手・木の杖は 8）がそのまま返っていた。
    /// 直し:
    ///   ①攻撃の始まり（Attack.Start の前）で、その攻撃が使う巻物を1つに決めて覚える（Pin）。途中で選び直しても、判定・支払い・撃つ弾が同じ巻物になる。
    ///   ②Attack.GetAttackEitr の後置き（最初）で、巻物の値×スキルの式に置き換える。足りるかの判定（Attack.Start の TryUseEitr）・支払い（Attack.Update と
    ///     FireProjectileBurst の UseEitr）は全部この関数を通る。EpicLoot と魔術・万能の割引は後から掛かる（今までどおり）。
    ///   ③杖の説明の「エイトル使用」も、込めている巻物の値を出す（説明を作る間だけ、写しの元の値を差し替える）。
    /// </summary>
    internal static class MagicEitr
    {
        internal sealed class PinInfo { public ItemDrop.ItemData Scroll; public bool Virtual; }
        private static readonly ConditionalWeakTable<Attack, PinInfo> Pins = new ConditionalWeakTable<Attack, PinInfo>();

        internal static bool IsCarrier(ItemDrop.ItemData weapon)
        {
            ItemDrop.ItemData.SharedData s = weapon?.m_shared;
            return s != null && s.m_ammoType == MagicSpells.SpellAmmo && s.m_itemType != ItemDrop.ItemData.ItemType.Ammo && s.m_attack != null;
        }

        /// <summary>この人がいま撃つと使う巻物（習得済みを枠から撃つなら仮の巻物。無ければ null）。本物の探し方はゲーム本体の Attack.UseAmmo と同じ。</summary>
        internal static ItemDrop.ItemData ScrollFor(Player p, out bool virt)
        {
            virt = false;
            if (p == null) return null;
            MagicSpell sc = MagicConfig.On ? MagicCast.ActiveScroll(p) : null;
            if (sc != null) { virt = true; return MagicCast.VirtualScroll(sc); }
            Inventory inv = p.GetInventory();
            if (inv == null) return null;
            ItemDrop.ItemData ammo = p.GetAmmoItem();
            if (ammo != null && (!inv.ContainsItem(ammo) || ammo.m_shared.m_ammoType != MagicSpells.SpellAmmo)) ammo = null;
            return ammo ?? inv.GetAmmoItem(MagicSpells.SpellAmmo);
        }

        internal static void PinAttack(Attack a, Player p, ItemDrop.ItemData weapon)
        {
            if (a == null || !IsCarrier(weapon)) return;
            ItemDrop.ItemData sc = ScrollFor(p, out bool virt);
            Pins.Remove(a);
            if (sc != null) Pins.Add(a, new PinInfo { Scroll = sc, Virtual = virt });
        }

        internal static PinInfo PinOf(Attack a) => a != null && Pins.TryGetValue(a, out PinInfo p) ? p : null;

        /// <summary>この攻撃のエイトルの素の値を決める巻物（攻撃の始まりに決めた物。まだなら今の物）。</summary>
        internal static ItemDrop.ItemData ScrollOf(Attack a, Player p)
        {
            PinInfo pin = PinOf(a);
            return pin != null ? pin.Scroll : ScrollFor(p, out _);
        }
    }

    [HarmonyPatch(typeof(Attack), nameof(Attack.GetAttackEitr), new[] { typeof(Character), typeof(ItemDrop.ItemData) })]
    public static class MagicEitr_GetAttackEitr
    {
        [HarmonyPriority(Priority.First)]
        private static void Postfix(Attack __instance, Character character, ItemDrop.ItemData weapon, ref float __result)
        {
            try
            {
                if (!(character is Player p) || p != Player.m_localPlayer || !MagicEitr.IsCarrier(weapon)) return;
                ItemDrop.ItemData sc = MagicEitr.ScrollOf(__instance, p);
                if (sc?.m_shared?.m_attack == null) return;
                float basis = MagicCastRule.EitrBase(true, true, MagicConfig.ScrollEitrBase(sc), weapon.m_shared.m_attack.m_attackEitr);
                __result = MagicCastRule.Eitr(basis, character.GetSkillFactor(weapon.m_shared.m_skillType));
                FirstN.Log("magic_eitr", 5, $"{MagicConfig.Tag} MAGICEITR 巻物のエイトル {MagicConfig.N(basis)}（{(sc.m_dropPrefab != null ? sc.m_dropPrefab.name : sc.m_shared.m_name)}・杖の値 {MagicConfig.N(weapon.m_shared.m_attack.m_attackEitr)}）→ {MagicConfig.N(__result)}");
            }
            catch (Exception e) { FirstN.Log("magic_eitr_err", 3, $"{MagicConfig.Tag} 巻物のエイトルの所で落ちた（元の値のまま）: {e.Message}"); }
        }
    }

    /// <summary>巻物を込める杖の説明の「エイトル使用」に、込めている巻物の値を出す（説明を作る間だけ差し替えて戻す）。</summary>
    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetTooltip),
        new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool) })]
    public static class MagicEitr_GetTooltip
    {
        internal struct State { public Attack A; public float Was; }

        [HarmonyPriority(Priority.First)]
        private static void Prefix(ItemDrop.ItemData item, out State __state)
        {
            __state = default;
            try
            {
                Player p = Player.m_localPlayer;
                if (p == null || !MagicEitr.IsCarrier(item)) return;
                ItemDrop.ItemData sc = MagicEitr.ScrollFor(p, out _);
                if (sc?.m_shared?.m_attack == null) return;
                Attack a = item.m_shared.m_attack;
                __state = new State { A = a, Was = a.m_attackEitr };
                a.m_attackEitr = MagicCastRule.EitrBase(true, true, MagicConfig.ScrollEitrBase(sc), a.m_attackEitr);
            }
            catch (Exception e) { FirstN.Log("magic_eitr_tip", 3, $"{MagicConfig.Tag} 杖の説明のエイトルで落ちた: {e.Message}"); }
        }

        private static void Finalizer(State __state) { if (__state.A != null) __state.A.m_attackEitr = __state.Was; }
    }

    /// <summary>
    /// 装備・Wisdom・EpicLoot が足すエイトルの回復の補正の合計に上限を掛ける（2026-12-06・cfg 296_Magic EitrBonusCap）。
    /// Wisdom（blacks7ar.Wisdom）は同じ関数の後置きでスキル100なら +5 × Eitr Regen Factor を足すので、いちばん最後に切る。
    /// ステータスの窓の「エイトルの再生」も同じ関数を読むので、表示も上限の後の値になる。
    /// </summary>
    [HarmonyPatch(typeof(Player), nameof(Player.GetEquipmentEitrRegenModifier))]
    public static class MagicEitr_RegenCap
    {
        [HarmonyPriority(Priority.Last - 100)]
        private static void Postfix(ref float __result)
        {
            try
            {
                if (!MagicConfig.On) return;
                __result = MagicCastRule.CapBonus(__result, MagicConfig.EitrBonusCapNow);
            }
            catch (Exception e) { FirstN.Log("magic_eitr_cap", 3, $"{MagicConfig.Tag} エイトルの回復の上限で落ちた（元の値のまま）: {e.Message}"); }
        }
    }
}
