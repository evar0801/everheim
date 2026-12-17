using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 素手で巻物の魔法を撃つ（ScrollCast の BareHand）ときの、溜めの構えと撃つ瞬間に手を突き出す動き。
    ///
    /// 作者の言葉（2026-11-27）:「8.モーションは作ろう。これも別セッションか。構えるモーションと発動する際の手を突き出すモーションかな？」
    ///
    /// 読んで分かったこと（段B・ゲーム本体 assembly_valheim 1.0 を ilspycmd で読んだ）:
    ///   ・Player.PlayerAttackInput は「今の武器が m_bowDraw なら溜め（UpdateAttackBowDraw）、でなければ押した瞬間に StartAttack」。
    ///     素手のときの今の武器は素手なので溜めの道を通らず、押した瞬間に「素手の杖」（木の杖の写し）で撃っていた。
    ///   ・素手の杖は木の杖の攻撃の写しなので m_bowDraw（MagicCharge が付けた）を持つ。Attack.ProjectileAttackTriggered は
    ///     m_bowDraw なら「技の倍率 × 溜めの割合」でダメージを掛ける。溜めていないので割合は 0（Humanoid.GetAttackDrawPercentage は
    ///     m_attackDrawTime が 0 なら 0）＝素手で撃つとダメージが 0 になる見込み（V-728 はゲームで撃っていない）。
    ///   ・動きは木の杖の主攻撃のもの（杖を振る動きを素手でしていた）。溜めの構えは出ていなかった。
    ///
    /// 作り:
    ///   ①素手の溜め（BareCharge）: 素手で撃てる状態（ScrollCast.CanBare）の間、PlayerAttackInput の間だけ今の武器を素手の杖に見せる。
    ///     ゲーム本体の溜め（押して溜め・離して撃つ・溜めの合図 staff_charging）がそのまま動き、ダメージも溜めの割合で出る。
    ///     離したときの StartAttack の中では見せるのをやめ、V-728 の道（Magic と ScrollCast の差し込み）で撃つ。
    ///     溜めの構えの見張り（MagicChargePose.Tick）は「手の杖が溜めの杖でなければ合図を下ろす」ので、素手で溜めている間だけ木の杖に見せる。
    ///   ②構え（bcpose）: 手に武器が無い体は、上半身の溜めのクリップを素手の構えに差し替える（PlayerMotion.GuardOf の後置き）。
    ///     そのクリップは溜めの合図が立つ間しか鳴らないので、素手で殴る・歩くは変わらない。友人の画面でも、手に何も見えない体なら同じ。
    ///   ④枠の魔法（2026-11-30 作者「杖の魔法巻物の魔法どちらも素手で打てる左右両方ね」）: 左右の枠に習得済みの魔法があれば、素手でも杖でも、
    ///     入力のこまだけ今の武器を「撃つ魔法の仮の品」か「その溜めの写し」に見せる（MagicCastRule.SlotShow）。どの魔法も押して溜め・離して撃つ。
    ///   ③突き出し（bcthrust）: 素手の杖の主攻撃の動きを `evpm:bcthrust|<木の杖の動き>` にする（ScrollCast.Bare）。弾は動きの 0.22秒で出る。
    /// </summary>
    internal static class BareCastConfig
    {
        public static ConfigEntry<bool> Charge;
        public static ConfigEntry<bool> Motion;

        public static void Bind(ConfigFile config)
        {
            Charge = config.Bind(ScrollCastConfig.Section, "BareCharge", true,
                "素手で巻物の魔法を撃つとき、杖と同じく押し続けて溜め、離して撃つ（溜めの割合がダメージ・弾の速さ・ぶれに効く）。false で押した瞬間に撃つ（溜めの割合 0）。");
            Motion = config.Bind(ScrollCastConfig.Section, "BareMotion", true,
                "素手で巻物の魔法を撃つときの動き: 溜めている間は両手を胸の前で構え、撃つ瞬間に右手を前へ突き出す。false で木の杖の動き。");
            ServerConfig.Register("scBc", () => Charge.Value ? "1" : "0");
        }

        public static bool ChargeNow => Charge != null && ServerConfig.GetInt("scBc", Charge.Value ? 1 : 0) == 1;
        public static bool MotionNow => Motion != null && Motion.Value;
    }

    /// <summary>判断だけ（ゲームの物を触らない。tools/offline_check の値の試験から呼ぶ）。</summary>
    internal static class BareCastRule
    {
        public const string PoseMotion = "bcpose";
        public const string ThrustMotion = "bcthrust";
        public const string TriggerPrefix = "evpm:";

        /// <summary>この入力のこまで、今の武器を素手の杖に見せるか（ゲーム本体の溜めの道を通す）。</summary>
        public static bool ScopeInput(bool chargeOn, bool canBare, bool bareHasDraw, bool alreadyScoped)
        {
            return chargeOn && canBare && bareHasDraw && !alreadyScoped;
        }

        /// <summary>素手の溜めが途切れた（巻物を外した等）とき、溜めの時間を 0 に戻すか。</summary>
        public static bool ResetDraw(bool wasBare, bool nowBare, float drawTime)
        {
            return wasBare && !nowBare && drawTime > 0f;
        }

        /// <summary>溜めの構えの見張りの間、手の杖を溜めの杖（木の杖）に見せるか。</summary>
        public static bool TickProxy(bool local, bool bareDrawing, bool alreadyScoped)
        {
            return local && bareDrawing && !alreadyScoped;
        }

        /// <summary>構えの差し替えの名前。もう決まっている（杖・剣の構え）ならそれ、手が空なら素手の構え、それ以外は無し。</summary>
        public static string Pose(string current, bool motionOn, bool handsEmpty, bool haveDef)
        {
            if (current != null) return current;
            return motionOn && handsEmpty && haveDef ? PoseMotion : null;
        }

        /// <summary>素手の杖の主攻撃の動き。元が空・もう自作の動き・切ってある、のときは元のまま。</summary>
        public static string ThrustAnim(string original, bool motionOn)
        {
            if (!motionOn || string.IsNullOrEmpty(original) || original.StartsWith(TriggerPrefix, StringComparison.Ordinal)) return original;
            return TriggerPrefix + ThrustMotion + "|" + original;
        }
    }

    internal static class BareCastMotion
    {
        /// <summary>PlayerAttackInput の間、素手の杖に見せている（その中の StartAttack で見せるのをやめる）。</summary>
        internal static bool InputScoped;
        /// <summary>前のこまで素手の溜めの道を通した（持ち主の画面だけ）。</summary>
        internal static bool WasBare;
        /// <summary>前のこまで、枠の魔法か素手の巻物の溜めの道を通した（手の杖が溜めの杖でないときの見張りの代わりに使う）。</summary>
        internal static bool WasDraw;
        /// <summary>素手で溜め始めた回数（確かめる用）。</summary>
        internal static int Draws;

        internal static readonly AccessTools.FieldRef<Character, bool> AttackHold =
            AccessTools.FieldRefAccess<Character, bool>("m_attackHold");

        private static readonly System.Reflection.FieldInfo DefsField = AccessTools.Field(typeof(PlayerMotion), "_defs");
        internal static Dictionary<string, PlayerMotionDef> Defs() => DefsField?.GetValue(null) as Dictionary<string, PlayerMotionDef>;

        /// <summary>溜めの杖の代わり（木の杖の本物の品の値。MagicCharge の溜めの一覧に入っている）。</summary>
        internal static ItemDrop.ItemData ChargeProxy()
        {
            GameObject go = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(ScrollCast.BasePrefab) : null;
            return go != null ? go.GetComponent<ItemDrop>()?.m_itemData : null;
        }

        private static readonly Dictionary<ItemDrop.ItemData.SharedData, ItemDrop.ItemData> DrawProxies = new Dictionary<ItemDrop.ItemData.SharedData, ItemDrop.ItemData>();

        /// <summary>
        /// 枠の魔法を、溜めの攻撃にした写し（入力のこまだけ見せる。撃つ品ではない）。弾の種類は空（巻物があるかは撃つときに見る）。
        /// 溜めの仕組みが切ってある・魔法の武器でないときは null。
        /// </summary>
        internal static ItemDrop.ItemData DrawProxy(ItemDrop.ItemData spell)
        {
            if (spell?.m_shared?.m_attack == null) return null;
            if (!DrawProxies.TryGetValue(spell.m_shared, out ItemDrop.ItemData v))
            {
                var sh = (ItemDrop.ItemData.SharedData)MagicCast.CloneShared.Invoke(spell.m_shared, null);
                MagicCharge.MakeCharged(sh, spell.m_shared.m_attack);
                if (sh.m_attack == spell.m_shared.m_attack) return null;
                sh.m_attack.m_loopingAttack = false;
                sh.m_attack.m_requiresReload = false;
                sh.m_ammoType = "";
                v = spell.Clone();
                v.m_shared = sh;
                DrawProxies[spell.m_shared] = v;
            }
            return v;
        }

        /// <summary>この体の手に武器が見えないか。持ち主は持ち物で、ほかの人は見た目（右手の品）で見る。</summary>
        internal static bool HandsEmpty(Humanoid h)
        {
            if (h is Player p && p == Player.m_localPlayer) return ScrollCast.HandsEmpty(p);
            VisEquipment vis = MagicCharge.Vis(h);
            return vis != null && MagicCharge.RightItem(vis) == null;
        }
    }

    /// <summary>素手の溜め: 入力のこまの間だけ素手の杖に見せる。MagicCharge の副次攻撃の後置き（既定の優先度）より先に戻す。</summary>
    [HarmonyPatch(typeof(Player), "PlayerAttackInput")]
    public static class BareCast_PlayerAttackInput
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Player __instance, out ItemDrop.ItemData __state)
        {
            __state = MagicCast.ScopeWeapon;
            BareCastMotion.InputScoped = false;
            if (__instance != Player.m_localPlayer) return;
            try
            {
                ItemDrop.ItemData show = MagicConfig.On && MagicCast.ScopeWeapon == null ? MagicCast.SwapOf(__instance) : null;
                bool bareHands, scope;
                if (show != null)
                {
                    // 枠の魔法（左右どちらも。右を押している間は DualSpell が「選んでいる魔法」を右の枠にする）
                    ItemDrop.ItemData held = MagicCast.HeldStaff(__instance);
                    bareHands = ScrollCast.IsBare(held);
                    ItemDrop.ItemData proxy = BareCastMotion.DrawProxy(show);
                    int how = MagicCastRule.SlotShow(bareHands, BareCastConfig.ChargeNow, MagicCast.KindOf(held), MagicCast.KindOf(show), proxy != null,
                        held.m_shared.m_ammoType == MagicSpells.SpellAmmo && show.m_shared.m_ammoType != MagicSpells.SpellAmmo);
                    scope = how != MagicCastRule.ShowHeld;
                    if (how == MagicCastRule.ShowDraw) show = proxy;
                }
                else
                {
                    bool can = ScrollCast.CanBare(__instance, false, out _);
                    show = can ? ScrollCast.Bare() : null;
                    bareHands = show != null;
                    scope = BareCastRule.ScopeInput(BareCastConfig.ChargeNow, show != null, show != null && show.m_shared.m_attack.m_bowDraw, MagicCast.ScopeWeapon != null);
                }
                bool draw = scope && MagicCast.KindOf(show) == MagicCastRule.KindDraw;
                if (BareCastRule.ResetDraw(BareCastMotion.WasDraw, draw, MagicCharge.DrawTime(__instance)))
                {
                    MagicCharge.DrawTime(__instance) = 0f;
                    MagicCharge.ZAnim(__instance)?.SetBool(MagicChargePose.BoolName, false);
                }
                BareCastMotion.WasDraw = draw;
                BareCastMotion.WasBare = draw && bareHands;
                if (!scope) return;
                if (draw && bareHands && MagicCharge.DrawTime(__instance) == 0f && BareCastMotion.AttackHold(__instance))
                {
                    BareCastMotion.Draws++;
                    FirstN.Log("barecast_draw", 5, $"{ScrollCastConfig.Tag} 素手で溜め始めた（BARECAST_DRAW）");
                }
                MagicCast.ScopeWeapon = show;
                BareCastMotion.InputScoped = true;
            }
            catch (Exception e) { FirstN.Log("barecast_input_err", 3, $"{ScrollCastConfig.Tag} 素手の溜めの所で落ちた（押した瞬間に撃つ）: {e}"); }
        }

        [HarmonyPriority(Priority.First)]
        private static void Postfix(Player __instance, ItemDrop.ItemData __state)
        {
            if (!BareCastMotion.InputScoped) return;
            MagicCast.ScopeWeapon = __state;
            BareCastMotion.InputScoped = false;
            try
            {
                // 溜めの道はゲーム本体が副次攻撃の入力を読まないので、溜めていない間はここで読む（素手の副次攻撃）。
                // 手の杖が溜めの杖なら、MagicCharge の後置きが読む（二重に始めない）
                if (BareCastMotion.WasDraw && !MagicCharge.IsCharged(__instance.GetCurrentWeapon()) && MagicCharge.DrawTime(__instance) <= 0f && (MagicCharge.SecondaryPressed(__instance) || MagicCharge.SecondaryHold(__instance)))
                    __instance.StartAttack(null, true);
            }
            catch (Exception e) { FirstN.Log("barecast_sec_err", 3, $"{ScrollCastConfig.Tag} 素手の副次攻撃で落ちた: {e.Message}"); }
        }

        private static void Finalizer(ItemDrop.ItemData __state)
        {
            if (!BareCastMotion.InputScoped) return;
            MagicCast.ScopeWeapon = __state;
            BareCastMotion.InputScoped = false;
        }
    }

    /// <summary>離して撃つ StartAttack の中では、仮の品に見せるのをやめる（Magic と ScrollCast の差し込みが、撃つ品を決め直して立てる）。</summary>
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.StartAttack))]
    public static class BareCast_StartAttack
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Humanoid __instance)
        {
            if (BareCastMotion.InputScoped && __instance == Player.m_localPlayer)
                MagicCast.ScopeWeapon = null;
        }
    }

    /// <summary>溜めの構えの見張り: 素手で溜めている持ち主の間だけ、手の杖を木の杖に見せる（でないと「溜めていない」と見て合図を下ろす）。</summary>
    [HarmonyPatch(typeof(MagicChargePose), nameof(MagicChargePose.Tick))]
    public static class BareCast_PoseTick
    {
        private static void Prefix(Player p, out MagicCast.Scope __state)
        {
            __state = default;
            try
            {
                bool local = p != null && p == Player.m_localPlayer;
                bool drawing = local && BareCastMotion.WasDraw && MagicCharge.DrawTime(p) > 0f;
                if (drawing && !BareCastMotion.WasBare && MagicCharge.IsCharged(p.GetCurrentWeapon())) return;   // 溜めの杖を持っている: そのままで見張れる
                if (!BareCastRule.TickProxy(local, drawing, MagicCast.ScopeWeapon != null)) return;
                ItemDrop.ItemData proxy = BareCastMotion.ChargeProxy();
                if (proxy != null) __state = MagicCast.Push(proxy);
            }
            catch (Exception e) { FirstN.Log("barecast_tick_err", 3, $"{ScrollCastConfig.Tag} 素手の構えの見張りで落ちた: {e.Message}"); }
        }

        private static void Finalizer(MagicCast.Scope __state) { MagicCast.Pop(__state); }
    }

    /// <summary>素手で溜めている間、照準の円にも溜めの割合を出す（杖で溜めるときと同じ。割合は今の武器で計るので、その間だけ見せる）。</summary>
    [HarmonyPatch(typeof(Hud), "UpdateCrosshair")]
    public static class BareCast_Hud_UpdateCrosshair
    {
        private static void Prefix(Player player, ref float bowDrawPercentage)
        {
            if (bowDrawPercentage > 0f || player == null || player != Player.m_localPlayer || !BareCastMotion.WasDraw || MagicCast.ScopeWeapon != null) return;
            try
            {
                if (MagicCharge.DrawTime(player) <= 0f) return;
                ItemDrop.ItemData show = MagicCast.SwapOf(player);
                if (show == null) show = BareCastMotion.WasBare ? ScrollCast.Bare() : null;
                else if (MagicCast.KindOf(show) != MagicCastRule.KindDraw) show = BareCastMotion.DrawProxy(show);
                if (show == null) return;
                MagicCast.Scope s = MagicCast.Push(show);
                try { bowDrawPercentage = player.GetAttackDrawPercentage(); }
                finally { MagicCast.Pop(s); }
            }
            catch (Exception e) { FirstN.Log("barecast_hud_err", 3, $"{ScrollCastConfig.Tag} 素手の照準の円で落ちた: {e.Message}"); }
        }
    }

    /// <summary>仮の品（素手の杖・巻物を込めた写し）も、元の品が溜めの品なら溜めの品として扱う（詠唱の長さを撃つ魔法で決める道を通す）。</summary>
    [HarmonyPatch(typeof(MagicCharge), nameof(MagicCharge.IsCharged))]
    public static class BareCast_IsCharged
    {
        private static void Postfix(ItemDrop.ItemData item, ref bool __result)
        {
            if (__result || item?.m_shared?.m_attack == null || !item.m_shared.m_attack.m_bowDraw) return;
            if (ScrollCast.IsBare(item)) __result = true;
            else if (MagicCast.IsCarrier(item)) __result = MagicCharge.IsCharged(MagicCast.HeldOf(item));
        }
    }

    /// <summary>構え: 手に武器が無い体は、上半身の溜めのクリップを素手の構え（bcpose）に差し替える。</summary>
    [HarmonyPatch(typeof(PlayerMotion), nameof(PlayerMotion.GuardOf))]
    public static class BareCast_GuardOf
    {
        private static void Postfix(Humanoid h, ref PlayerMotionDef __result)
        {
            try
            {
                if (__result != null || h == null || !PlayerMotionConfig.Enabled.Value) return;
                Dictionary<string, PlayerMotionDef> defs = BareCastMotion.Defs();
                PlayerMotionDef d = null;
                bool have = defs != null && defs.TryGetValue(BareCastRule.PoseMotion, out d) && d != null && d.Clip != null;
                string name = BareCastRule.Pose(null, BareCastConfig.MotionNow, BareCastMotion.HandsEmpty(h), have);
                if (name != null) __result = d;
            }
            catch (Exception e) { FirstN.Log("barecast_guard_err", 3, $"{ScrollCastConfig.Tag} 素手の構えの差し替えで落ちた: {e.Message}"); }
        }
    }
}
