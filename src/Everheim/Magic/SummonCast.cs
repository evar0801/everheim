using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 召喚の長い詠唱（2026-11-30）: 押している間、1秒ごとに最大体力の 3% ×（1＋詠唱速度の合計）を封印に回し（上限 99%）、離して召喚する。
    /// 作者「詠唱時間によって1体あたりに賭ける封印するHPの割合を決められるようにしたら、わざわざ設定する手間が省ける」「不発は無し。」「歩きのみ・よろけで中断」
    ///
    /// 相手（段B・assembly_valheim 1.0 を ilspycmd で読んだ）:
    ///   ・溜めは Player.UpdateAttackBowDraw（FixedUpdate）。押している間 m_attackDrawTime を足し、離したこまに StartAttack(null,false)。
    ///     その中で GetAttackDrawPercentage を Attack.Start に渡す（弾の速さ・ぶれ・ダメージ）。溜めのエイトルは ItemData.GetDrawEitrDrain。
    ///   ・呼ぶ弾は SpawnAbility そのもの。Setup（撃った瞬間）→ Spawn（コルーチン）→ SetupAoe（呼んだ生き物ごと）。
    ///   ・歩きは Character.UpdateWalking が m_walk を見る（走り・小走りより先）。跳ぶ・回避は ZenCombat が溜めを切る（IsNotAllowed）ので、入口で断る。
    /// 溜めの本体（MagicCharge）は触らない。ここで差し替えるのは「撃つ魔法が、封印の召喚」のときだけ。
    /// </summary>
    internal static class SummonCast
    {
        /// <summary>いま溜まっている封印の割合（食事の最大体力に対して 0〜0.99）。</summary>
        internal static float Share;
        internal static MagicSpell Spell;
        /// <summary>最後に撃った召喚の割合（撃った瞬間の SpawnAbility へ渡す）。負＝詠唱なしで撃った。</summary>
        internal static float Fired = -1f;
        /// <summary>召喚の詠唱として Player.UpdateAttackBowDraw を回している間だけ true。</summary>
        internal static bool InUpdate;
        /// <summary>離して撃つ StartAttack の中だけ true。</summary>
        internal static bool Releasing;
        private static float _last = -1f;

        internal sealed class Box { public float Share; }
        internal static readonly ConditionalWeakTable<SpawnAbility, Box> Shares = new ConditionalWeakTable<SpawnAbility, Box>();

        /// <summary>自分が召喚の詠唱をしている最中か。</summary>
        internal static bool Casting(Character c)
        {
            return Spell != null && c != null && c == Player.m_localPlayer && Time.time - _last < 0.25f;
        }

        internal static void End() { Share = 0f; Spell = null; _last = -1f; }

        /// <summary>この武器で主攻撃すると撃つ魔法が、封印の召喚ならそれ。</summary>
        internal static MagicSpell Current(Player p, ItemDrop.ItemData weapon)
        {
            if (!MagicConfig.SealOn) return null;
            MagicSpell s = MagicCast.CurrentSpell(p);
            if (s == null && ScrollCast.IsBare(weapon)) s = MagicSpells.OfItem(p.GetAmmoItem());   // 素手の巻物
            return s != null && MagicSummon.Sealable(s) ? s : null;
        }

        /// <summary>1こま進める。</summary>
        internal static void Advance(Player p, MagicSpell spell)
        {
            if (Spell != spell) { Share = 0f; Spell = spell; }
            float max = SummonRule.MaxShare(MagicSummon.RawMaxHealth(p), MagicSummon.Sealed(p), SummonConfig.Cap);
            Share = SummonRule.Step(Share, Time.fixedDeltaTime, MagicTuning.CastSpeed(p), SummonConfig.PerSecond, max);
            _last = Time.time;
        }

        internal static void Cancel(Player p, ItemDrop.ItemData weapon, string why)
        {
            MagicCharge.DrawTime(p) = -1f;   // 離すまで溜め直さない（ゲーム本体の印）
            string state = weapon?.m_shared?.m_attack?.m_drawAnimationState;
            if (!string.IsNullOrEmpty(state)) MagicCharge.ZAnim(p)?.SetBool(state, false);
            FirstN.Log("summon_cancel", 10, $"{MagicConfig.Tag} SUMMON_CANCEL 召喚の詠唱を切った（{why}・封印 {MagicConfig.N(Share * 100f)}%）");
            End();
        }
    }

    [HarmonyPatch(typeof(Player), "UpdateAttackBowDraw")]
    public static class SummonCast_UpdateAttackBowDraw
    {
        private static MagicSpell _spell;

        private static bool Prefix(Player __instance, ItemDrop.ItemData weapon, out float __state)
        {
            __state = 0f;
            SummonCast.InUpdate = false;
            if (__instance != Player.m_localPlayer) return true;
            try
            {
                __state = MagicCharge.DrawTime(__instance);
                _spell = SummonCast.Current(__instance, weapon);
                if (_spell == null) { SummonCast.End(); return true; }
                SummonCast.InUpdate = true;
                if (SummonRule.Interrupts(__state > 0f, __instance.IsStaggering())) { SummonCast.Cancel(__instance, weapon, "よろけた"); return false; }
                // 溜め始める前に、出せるか（コスト・体力）を見る。出せないなら溜めない
                if (__state == 0f && BareCastMotion.AttackHold(__instance) && !MagicSummon.CanCast(__instance, _spell)) { SummonCast.Cancel(__instance, weapon, "出せない"); return false; }
            }
            catch (Exception e) { SummonCast.InUpdate = false; FirstN.Log("summon_draw", 3, $"{MagicConfig.Tag} 召喚の詠唱の所で落ちた: {e}"); }
            return true;
        }

        private static void Postfix(Player __instance, float __state)
        {
            if (!SummonCast.InUpdate) return;
            try
            {
                float now = MagicCharge.DrawTime(__instance);
                if (now > 0f && now > __state) SummonCast.Advance(__instance, _spell);
                else if (now <= 0f) SummonCast.End();
            }
            catch (Exception e) { FirstN.Log("summon_draw_post", 3, $"{MagicConfig.Tag} 召喚の詠唱を進める所で落ちた: {e}"); }
        }

        private static void Finalizer() { SummonCast.InUpdate = false; }
    }

    /// <summary>召喚の詠唱では毎秒のエイトルを払わない（離したときに巻物・杖の値を払う）。</summary>
    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetDrawEitrDrain))]
    public static class SummonCast_GetDrawEitrDrain
    {
        private static void Postfix(ref float __result) { if (SummonCast.InUpdate) __result = 0f; }
    }

    /// <summary>溜めの割合: 照準の円は封印の割合（99% で満ちる）。離して撃つ所では満額（不発なし・狙いも散らさない）。</summary>
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.GetAttackDrawPercentage))]
    public static class SummonCast_GetAttackDrawPercentage
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Humanoid __instance, ref float __result)
        {
            if (__instance != Player.m_localPlayer) return;
            if (SummonCast.Releasing) { __result = 1f; return; }
            if (SummonCast.Casting(__instance)) __result = Mathf.Clamp01(SummonCast.Share / Mathf.Max(0.01f, SummonConfig.Cap));
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.StartAttack))]
    public static class SummonCast_StartAttack
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Humanoid __instance, bool secondaryAttack, out bool __state)
        {
            __state = !secondaryAttack && SummonCast.InUpdate && SummonCast.Casting(__instance);
            if (__state) SummonCast.Releasing = true;
        }

        private static void Postfix(Humanoid __instance, bool __result, bool __state)
        {
            if (!__result || __instance != Player.m_localPlayer) return;
            SummonCast.Fired = __state ? SummonCast.Share : -1f;
            if (__state) FirstN.Log("summon_release", 10, $"{MagicConfig.Tag} SUMMON_RELEASE 離した: {SummonCast.Spell?.Info.Id}・封印 {MagicConfig.N(SummonCast.Share * 100f)}%（詠唱の速さ ×{MagicConfig.N(MagicTuning.CastSpeed(__instance))}）");
        }

        private static void Finalizer(bool __state) { if (__state) SummonCast.Releasing = false; }
    }

    /// <summary>撃った瞬間: この詠唱の割合を、呼ぶ物に覚えさせる（呼ぶのが遅れても、次の詠唱の割合と混ざらない）。</summary>
    [HarmonyPatch(typeof(SpawnAbility), nameof(SpawnAbility.Setup))]
    public static class SummonCast_SpawnAbility_Setup
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(SpawnAbility __instance, Character owner)
        {
            if (owner == null || owner != Player.m_localPlayer || SummonCast.Fired < 0f) return;
            SummonCast.Shares.Remove(__instance);
            SummonCast.Shares.Add(__instance, new SummonCast.Box { Share = SummonCast.Fired });
        }
    }

    // ---- 歩きのみ ------------------------------------------------------------------

    [HarmonyPatch(typeof(Player), nameof(Player.SetControls))]
    public static class SummonCast_SetControls
    {
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(Player __instance, ref bool run) { if (SummonCast.Casting(__instance)) run = false; }
    }

    [HarmonyPatch(typeof(Character), "UpdateWalking")]
    public static class SummonCast_UpdateWalking
    {
        private static readonly AccessTools.FieldRef<Character, bool> Walk = AccessTools.FieldRefAccess<Character, bool>("m_walk");

        private static void Prefix(Character __instance, out bool __state)
        {
            __state = false;
            if (!SummonCast.Casting(__instance) || Walk(__instance)) return;
            __state = true;
            Walk(__instance) = true;
        }

        private static void Finalizer(Character __instance, bool __state) { if (__state) Walk(__instance) = false; }
    }

    [HarmonyPatch(typeof(Player), "Dodge")]
    public static class SummonCast_Dodge
    {
        private static bool Prefix(Player __instance) => !SummonCast.Casting(__instance);
    }

    [HarmonyPatch(typeof(Character), nameof(Character.Jump))]
    public static class SummonCast_Jump
    {
        private static bool Prefix(Character __instance) => !SummonCast.Casting(__instance);
    }

    // ---- 画面（数値だけ） --------------------------------------------------------------

    [HarmonyPatch(typeof(Hud), "UpdateCrosshair")]
    public static class SummonCast_Hud
    {
        private static TextMeshProUGUI _text;

        private static void Postfix(Hud __instance, Player player)
        {
            try
            {
                bool on = SummonCast.Casting(player);
                if (_text == null)
                {
                    if (!on || __instance.m_crosshair == null) return;
                    RectTransform cross = __instance.m_crosshair.rectTransform;
                    _text = MagicUI.MagicUiKit.Text("everheim_summon_cast", cross.parent, "", 20f, MagicUI.MagicUiKit.TextMain, TextAlignmentOptions.Center);
                    RectTransform rt = _text.rectTransform;
                    rt.anchorMin = rt.anchorMax = cross.anchorMin;
                    rt.pivot = new Vector2(0.5f, 1f);
                    rt.sizeDelta = new Vector2(200f, 60f);
                    rt.anchoredPosition = cross.anchoredPosition + new Vector2(0f, -40f);
                }
                if (_text.gameObject.activeSelf != on) _text.gameObject.SetActive(on);
                if (on) _text.text = Label(MagicUI.MagicUiKit.Ja(), SummonCast.Share, MagicSummon.CostUsed(player) + MagicSummon.CostOf(SummonCast.Spell), MagicSummon.Capacity(player));
            }
            catch (Exception e) { FirstN.Log("summon_hud", 3, $"{MagicConfig.Tag} 召喚の数値を描く所で落ちた: {e.Message}"); }
        }

        internal static string Label(bool ja, float share, int cost, int capacity)
        {
            return Mathf.FloorToInt(share * 100f + 0.01f) + "%\n" + (ja ? "コスト " : "Cost ") + cost + "/" + capacity;
        }
    }
}
