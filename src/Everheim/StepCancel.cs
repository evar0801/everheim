using System;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ステップを「位置取りの歩法」にする（2026-11-18）。
    ///
    /// 作者の言葉:「位置取りの歩法にしたい。具体的には、攻撃モーションをキャンセルして後ろに引いたり、ステップからキャンセルなどが出来たらあつい。」
    ///
    /// ステップを覚えた人（105_SkillSystem・QuickstepGate.cs）だけに効く。
    ///   ① 攻撃中に回避を押すと、攻撃を止めてステップする（前転＝2回押しは攻撃中からは出ない。無敵のある前転で後隙を消せないように）
    ///   ② ステップの途中で攻撃を押すと、ステップの残りを捨てて攻撃に入る（勢いは残る）
    ///   ③ ステップの無敵は InvincibleTime 秒（既定 0＝無し）。無敵が要るときは2回押しの前転
    ///
    /// ① の止め方: 攻撃（Attack.Stop）を止め、Animator を「攻撃していない間に最後にいたステート」へ戻す（ステート名を決め打ちしない）。
    ///    Quickstep の「攻撃中か」の判定は、その1回だけ DualWield.Bypass で false と答える（DualWield の後隙の取り消しと同じ道）。
    ///    🔴 Animator の戻しは自分の画面だけ。他の人の画面では攻撃の動きが最後まで流れる（ステートは同期されない・当たりは出ない）。
    /// ② は Quickstep が立てる回避中の旗（Player.m_inDodge）を、攻撃が始まる間だけ下ろす。Quickstep のダッシュの残り（押す力）はそのまま流れる。
    /// </summary>
    internal static class StepCancelConfig
    {
        public const string Section = "121_StepCancel";
        public static ConfigEntry<bool> AttackToStep;
        public static ConfigEntry<bool> StepToAttack;
        public static ConfigEntry<float> InvincibleTime;
        public static ConfigEntry<float> CrossFade;

        public static void Bind(ConfigFile c)
        {
            AttackToStep = c.Bind(Section, "AttackToStep", true, "ステップを覚えた人は、攻撃中に回避を押すと攻撃を止めてステップする（2回押しの前転は攻撃中からは出ない）。");
            StepToAttack = c.Bind(Section, "StepToAttack", true, "ステップを覚えた人は、ステップの途中で攻撃を押すとステップの残りを捨てて攻撃に入る。");
            InvincibleTime = c.Bind(Section, "InvincibleTime", 0f,
                "ステップを覚えた人のステップの無敵（秒）。0＝無し。負の数＝Quickstep の設定のまま（盾なしは全部・盾ありは Invincibility time with shield）。");
            CrossFade = c.Bind(Section, "CrossFade", 0.08f, "攻撃を止めて戻すときの、動きのつなぎの秒数（自分の画面だけ）。");
            ServerConfig.Register("scA2S", () => AttackToStep.Value ? "1" : "0");
            ServerConfig.Register("scS2A", () => StepToAttack.Value ? "1" : "0");
            ServerConfig.Register("scInv", () => ServerConfig.Num(InvincibleTime.Value));
        }

        public static bool A2S() => AttackToStep != null && ServerConfig.GetInt("scA2S", AttackToStep.Value ? 1 : 0) == 1;
        public static bool S2A() => StepToAttack != null && ServerConfig.GetInt("scS2A", StepToAttack.Value ? 1 : 0) == 1;
        public static float Inv() => InvincibleTime == null ? -1f : ServerConfig.GetFloat("scInv", InvincibleTime.Value);
    }

    internal static class StepCancel
    {
        internal const string Tag = "[StepCancel]";

        internal static readonly AccessTools.FieldRef<Humanoid, Attack> FCurAttack = AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");
        internal static readonly AccessTools.FieldRef<Character, Animator> FAnimator = AccessTools.FieldRefAccess<Character, Animator>("m_animator");
        internal static readonly AccessTools.FieldRef<Player, bool> FInDodge = AccessTools.FieldRefAccess<Player, bool>("m_inDodge");
        internal static readonly AccessTools.FieldRef<Player, bool> FInv = AccessTools.FieldRefAccess<Player, bool>("m_dodgeInvincible");
        internal static readonly AccessTools.FieldRef<Player, bool> FInvCached = AccessTools.FieldRefAccess<Player, bool>("m_dodgeInvincibleCached");
        private static readonly MethodInfo MDodgeStamina = AccessTools.Method(typeof(Player), "GetDodgeStaminaUse");

        private static Type _qs;
        private static MethodInfo _allow;
        private static FieldInfo _isDashed, _skipToDodge, _stamMult;

        internal static int IdleHash;          // 攻撃していない間に最後にいた Base Layer のステート
        internal static float InvUntil = -1f;  // ③ この時刻で無敵を切る（-1＝何もしない）

        internal static bool Ready()
        {
            if (_qs != null) return _allow != null;
            _qs = AccessTools.TypeByName("Quickstep.Quickstep");
            if (_qs == null) return false;
            _allow = AccessTools.Method(_qs, "AllowQuickstep");
            _isDashed = AccessTools.Field(_qs, "isDashed");
            _skipToDodge = AccessTools.Field(_qs, "skipToDodge");
            _stamMult = AccessTools.Field(_qs, "dashStaminaMultiplier");
            return _allow != null;
        }

        /// <summary>ステップを覚えて、回避の枠でステップを選んでいる自分のプレイヤーか（DodgeChoice.cs・2026-11-18）。</summary>
        internal static bool Learned(Player p)
        {
            if (p == null || p != Player.m_localPlayer) return false;
            return DodgeChoice.UseStep(p, SkillSystem.Of(p));
        }

        internal static bool Dashing() => StaticBool(_isDashed);
        internal static bool SkipToDodge() => StaticBool(_skipToDodge);

        private static bool StaticBool(FieldInfo f)
        {
            try { return f != null && f.GetValue(null) is bool b && b; }
            catch { return false; }
        }

        internal static bool AllowStep(Player p)
        {
            try { return _allow != null && _allow.Invoke(null, new object[] { p, 0f, 0f }) is bool b && b; }
            catch { return false; }
        }

        internal static float StepStamina(Player p)
        {
            if (StepChain.Active(p)) return StepChain.NextCost();   // 続けた回数でスタミナを変える（StepChain.cs・2026-11-21）
            float use = 10f;
            try { if (MDodgeStamina != null) use = (float)MDodgeStamina.Invoke(p, null); } catch { }
            float mult = 0.6f;
            try
            {
                object entry = _stamMult?.GetValue(null);
                if (entry?.GetType().GetProperty("Value")?.GetValue(entry) is float m) mult = m;
            }
            catch { }
            return use * mult;
        }

        internal static void SetInvincible(Player p, bool on)
        {
            FInv(p) = on;
            FInvCached(p) = on;
            ZNetView nv = p.GetComponent<ZNetView>();
            if (nv != null && nv.IsValid() && nv.GetZDO() != null) nv.GetZDO().Set(ZDOVars.s_dodgeinv, on);
        }

        /// <summary>① 今の攻撃を止めて、攻撃していない間のステートへ戻す。</summary>
        internal static void CancelAttack(Player p)
        {
            Attack cur = FCurAttack(p);
            if (cur != null && !cur.IsDone()) cur.Stop();
            Animator an = FAnimator(p);
            if (an != null && IdleHash != 0)
            {
                try { an.CrossFadeInFixedTime(IdleHash, Mathf.Max(0f, StepCancelConfig.CrossFade.Value), 0); }
                catch (Exception e) { FirstN.Log("sc_fade", 3, $"{Tag} 動きを戻せなかった: {e.Message}"); }
            }
        }

        /// <summary>毎フレーム: 攻撃していない間のステートを控える・③ の無敵を切る。</summary>
        internal static void Tick(Player p)
        {
            if (InvUntil > 0f && Time.time >= InvUntil)
            {
                InvUntil = -1f;
                if (FInv(p) || FInvCached(p)) SetInvincible(p, false);
            }
            Animator an = FAnimator(p);
            if (an == null || an.IsInTransition(0) || !p.IsOnGround() || p.InDodge() || p.InAttack()) return;
            IdleHash = an.GetCurrentAnimatorStateInfo(0).fullPathHash;
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    internal static class StepCancel_PlayerUpdate
    {
        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            try { StepCancel.Tick(__instance); }
            catch (Exception e) { FirstN.Log("sc_tick", 3, $"{StepCancel.Tag} 落ちた: {e.Message}"); }
        }
    }

    /// <summary>① 攻撃中の回避の押しを、攻撃を止めてのステップにする。</summary>
    [HarmonyPatch(typeof(Player), "UpdateDodge")]
    internal static class StepCancel_UpdateDodge
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Player __instance, out bool __state)
        {
            __state = false;
            try
            {
                if (!StepCancelConfig.A2S() || !StepCancel.Learned(__instance) || !StepCancel.Ready()) return;
                Player p = __instance;
                if (DualWield.FQueuedDodge(p) <= 0f || DualWield.Bypass || !p.InAttack()) return;
                if (StepCancel.Dashing() || StepCancel.SkipToDodge()) return;
                if (!p.IsOnGround() || p.IsDead() || p.IsEncumbered() || p.InDodge() || p.IsStaggering() || p.InEmote() || p.IsAttached()) return;
                if (!StepCancel.AllowStep(p) || !p.HaveStamina(StepCancel.StepStamina(p))) return;
                StepCancel.CancelAttack(p);
                DualWield.Bypass = true;
                __state = true;
            }
            catch (Exception e) { FirstN.Log("sc_a2s", 3, $"{StepCancel.Tag} 攻撃の取り消しで落ちた: {e.Message}"); }
        }

        private static void Postfix(Player __instance, bool __state)
        {
            if (!__state) return;
            DualWield.Bypass = false;
            FirstN.Log("sc_a2s_ok", 3, $"{StepCancel.Tag} 攻撃を止めてステップした（{(StepCancel.Dashing() ? "出た" : "出なかった")}）");
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) DualWield.Bypass = false;
            return __exception;
        }
    }

    /// <summary>② ステップの途中の攻撃を通す。</summary>
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.StartAttack))]
    internal static class StepCancel_StartAttack
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Humanoid __instance, out bool __state)
        {
            __state = false;
            try
            {
                if (!(__instance is Player p) || !StepCancelConfig.S2A() || !StepCancel.Learned(p) || !StepCancel.Ready()) return;
                if (!StepCancel.Dashing() || StepCancel.SkipToDodge() || !StepCancel.FInDodge(p)) return;
                StepCancel.FInDodge(p) = false;
                __state = true;
            }
            catch (Exception e) { FirstN.Log("sc_s2a", 3, $"{StepCancel.Tag} ステップの取り消しで落ちた: {e.Message}"); }
        }

        private static void Postfix(Humanoid __instance, bool __result, bool __state)
        {
            if (!__state || !(__instance is Player p)) return;
            if (!__result)
            {
                StepCancel.FInDodge(p) = true;   // 攻撃が始まらなかったら、ステップのまま
                return;
            }
            if (StepCancel.FInv(p) || StepCancel.FInvCached(p)) StepCancel.SetInvincible(p, false);
            FirstN.Log("sc_s2a_ok", 3, $"{StepCancel.Tag} ステップの途中から攻撃した");
        }
    }

    /// <summary>③ ステップの無敵の長さ。Quickstep は始めに無敵を立て、盾なしなら最後まで下ろさない。</summary>
    [HarmonyPatch]
    internal static class StepCancel_PerformQuickstep
    {
        private static bool Prepare() => AccessTools.TypeByName("Quickstep.Quickstep") != null;

        private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("Quickstep.Quickstep"), "PerformQuickstep");

        private static void Postfix(Player player)
        {
            try
            {
                if (!StepCancel.Learned(player)) return;
                float inv = StepCancelConfig.Inv();
                if (inv < 0f) return;
                if (inv == 0f) StepCancel.SetInvincible(player, false);
                else StepCancel.InvUntil = Time.time + inv;
            }
            catch (Exception e) { FirstN.Log("sc_inv", 3, $"{StepCancel.Tag} 無敵の調整で落ちた: {e.Message}"); }
        }
    }
}
