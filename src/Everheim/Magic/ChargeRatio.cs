using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 溜めの割合を、魔法の威力の全部（主の弾・爆発・子の弾・副次の呪文）に1回だけ掛ける。溜め切るまで弓と同じに散らす。
    ///
    /// 作者の言葉（2026-11-30）:「それと、最大まで貯めないと、狙ったところに飛ばないようにしよう。弓と同じ仕組みを採用しよう。」
    ///   「最大貯めまでしないと威力が弱くなるのが反映されていない魔法がある。全件洗い出して。」
    /// 漏れの全件表と決まったこと: docs/design/magic_rework_20261130.md（8・9）。
    ///
    /// 相手の定義（段B・ゲーム本体 1.0・MagicPlugin 2.2.2・SecondaryAttacks 1.2.23 を逆コンパイルして読んだ）:
    ///   ・Attack.FireProjectileBurst と SecondaryAttacks の CreateLaunchData は、どちらも m_bowDraw のときだけ
    ///     散り＝Lerp(Min, 元, √割合)・ダメージ ×割合・速さ＝Lerp(Min, 元, カーブ(割合))。m_bowDraw でない写し（副次の仮の杖・連射・装填）は満額。
    ///   ・割合は StartAttack の中の GetAttackDrawPercentage。仮の品に差し替わっている間は「仮の品が m_bowDraw か」を見るので、0 か素の2秒の式になる。
    ///   ・攻撃のダメージを受け継がない子（Setup の hitData が null・Aoe.m_useAttackSettings が偽）は prefab の値のまま当たる。
    ///     SpawnAbility が出す Aoe は Setup も呼ばれない（Instantiate だけ）。
    ///   ・MagicPlugin の FireProjectileBurst の前置きは、散りの値（Min も）に cfg の Accuracy Multiplier（既定 0）を掛ける＝溜めなくても散らない。
    ///
    /// 作り:
    ///   ①Attack.Start の前置き: 溜めて始まった自分の魔法の攻撃の写しに m_bowDraw と割合を入れ、割合を攻撃に控える（Rec）。
    ///   ②Attack.ModifyDamage の後置き: HitData に割合の印を付ける。弾でない攻撃（範囲・振り）はここで割合を掛ける（弾は①で本体が掛ける）。
    ///   ③弾・範囲が生まれる間（FireProjectileBurst・SpawnOnHit・SpawnAbility.Spawn・連鎖）だけ Ctx に割合を立て、
    ///     受け継がない子の自前のダメージに1回だけ掛ける（Own）。子の子へは印で渡る。
    ///   ④FireProjectileBurst の前置き（MagicPlugin の後・SecondaryAttacks の前）で、Min を弓の値（速さ 2・散り 20度）に合わせる。
    ///   ⑤中ボタンの副次の呪文も、押して溜め・離して撃つ（MidCharge）。
    /// </summary>
    internal static class ChargeRatioRule
    {
        /// <summary>弓の Min の速さ（溜めの 0 のとき）。弾の元の速さが遅い魔法は元の速さまで。戻り値は杖の側に入れる値（本体が込めた弾の Min を足す）。</summary>
        internal static float VelMin(float totalVel, float ammoVelMin, float bowMin) => Mathf.Min(Mathf.Max(0f, bowMin), Mathf.Max(0f, totalVel)) - ammoVelMin;

        /// <summary>弓の Min の散り（度）。元の散りの方が広ければ元のまま。戻り値は杖の側に入れる値。</summary>
        internal static float AccMin(float totalAcc, float ammoAccMin, float bowMin) => Mathf.Max(bowMin, totalAcc) - ammoAccMin;

        /// <summary>弾が落ちる分を見込んでよいか。溜めの無い撃ち方（charged=false）は今までどおり見込む。</summary>
        internal static bool Ballistic(bool charged, float ratio) => !charged || ratio >= 1f;

        /// <summary>ModifyDamage の後で掛ける割合。弾の攻撃は本体が（m_bowDraw で）掛けているので 1。</summary>
        internal static float DirectFactor(bool projectileAttack, float ratio) => projectileAttack ? 1f : Mathf.Clamp01(ratio);

        /// <summary>弾・範囲の自前のダメージに掛ける割合。攻撃のダメージを受け継いだ物はもう掛かっているので 1。</summary>
        internal static float OwnFactor(bool inherits, float ratio) => inherits ? 1f : Mathf.Clamp01(ratio);

        /// <summary>Projectile.Setup / Aoe.Setup が攻撃のダメージを受け継ぐか。</summary>
        internal static bool Inherits(bool isAoe, bool hasHitData, bool useAttackSettings) => hasHitData && (!isAoe || useAttackSettings);

        /// <summary>溜めて始まった攻撃か。drawTime は m_attackDrawTime（-1・0 は溜めていない）。</summary>
        internal static bool IsChargedStart(bool on, bool local, bool magic, float drawTime) => on && local && magic && drawTime > 0f;

        /// <summary>溜めの割合（0〜1）。</summary>
        internal static float Ratio(float drawTime, float seconds) => seconds > 0f ? Mathf.Clamp01(drawTime / seconds) : 1f;

        /// <summary>押しっぱなしの攻撃を枠から1回撃つときの弾の回数＝1秒ぶん（MagicPower の見積もりと同じ数え方）。</summary>
        internal static int LoopBursts(float burstInterval) => Mathf.Max(1, Mathf.RoundToInt(burstInterval > 0.01f ? 1f / burstInterval : 1f));

        /// <summary>詠唱の速さで割る前の秒数（MagicCharge.CastSeconds の頭と同じ式。中ボタンの秒数の比に使う）。</summary>
        internal static float BaseSeconds(float secs, float mult, float spread) =>
            Mathf.Max(0.05f, secs) * Mathf.Max(0.1f, 1f + (Mathf.Max(0f, mult) - 1f) * Mathf.Clamp01(spread));

        // 中ボタンの溜め（MidCharge）の次の状態
        internal const int MidOff = 0, MidHold = 1, MidRelease = 2;

        /// <summary>
        /// on: 設定と魔法。can: 溜めの杖で、副次が溜めて撃てる攻撃の呪文。sec/prim: 中・左のボタンを押している。
        /// was: 前のこまの状態。drawTime: m_attackDrawTime（-1＝離すまで溜めない）。inAttack: 攻撃の最中（始めるときだけ見る）。
        /// </summary>
        internal static int Mid(bool on, bool can, bool sec, bool prim, int was, float drawTime, bool inAttack)
        {
            if (!on || !can) return MidOff;
            if (was != MidOff)
            {
                if (was == MidHold && sec && drawTime >= 0f) return MidHold;   // ガードなどで切られた（-1）ら終わり
                return drawTime > 0f ? MidRelease : MidOff;                     // 離した: 撃つ（m_attackDrawTime が 0 に戻る）まで
            }
            return sec && !prim && drawTime == 0f && !inAttack ? MidHold : MidOff;
        }
    }

    internal static class ChargeRatio
    {
        internal sealed class Rec { public float Ratio; public int Loop, Fired; public float Trigger = -1f; public bool Ended; }
        private sealed class Box { public float V; }
        private sealed class Own { public float R = -1f; public bool HaveOwn, Applied; public HitData.DamageTypes Dmg, Per; }

        private static readonly ConditionalWeakTable<Attack, Rec> Attacks = new ConditionalWeakTable<Attack, Rec>();
        private static readonly ConditionalWeakTable<HitData, Box> Hits = new ConditionalWeakTable<HitData, Box>();
        private static readonly ConditionalWeakTable<Component, Own> Objs = new ConditionalWeakTable<Component, Own>();

        /// <summary>いま生まれている弾・範囲の溜めの割合（立っていなければ -1）。</summary>
        internal static float Ctx = -1f;
        /// <summary>StartAttack が副次か（その呼び出しの間だけ）。</summary>
        internal static bool StartingSecondary;

        /// <summary>試験の控え。</summary>
        internal static float LastRatio = -1f;
        internal static int OwnScaled;

        internal static bool On => MagicChargeConfig.Enabled != null && MagicChargeConfig.Enabled.Value;

        internal static Rec Of(Attack a) => a != null && Attacks.TryGetValue(a, out Rec r) ? r : null;
        internal static Rec Mark(Attack a, float ratio)
        {
            Attacks.Remove(a);
            var r = new Rec { Ratio = ratio };
            Attacks.Add(a, r);
            return r;
        }

        internal static void Err(string where, Exception e) =>
            FirstN.Log("mcr_" + where, 3, $"[Everheim/溜めの割合] {where} で落ちた（そのまま撃つ）: {e.Message}");

        // ---- 攻撃 ----------------------------------------------------------------------

        /// <summary>差し替えを外した手の品（溜めの杖ならそれで数える＝照準の円と同じ割合になる）。</summary>
        private static ItemDrop.ItemData Unscoped(Humanoid h)
        {
            ItemDrop.ItemData save = MagicCast.ScopeWeapon;
            MagicCast.ScopeWeapon = null;
            try { return h.GetCurrentWeapon(); }
            finally { MagicCast.ScopeWeapon = save; }
        }

        /// <summary>この人がいま溜めている魔法の詠唱の秒数（中ボタンの溜めなら副次の呪文の秒数）。</summary>
        internal static float Seconds(Humanoid h, ItemDrop.ItemData w)
        {
            float s = MagicCharge.CastSecondsOf(h, w);
            return MidCharge.Scoped(h) ? s * MidCharge.SecondsFactor(h as Player) : s;
        }

        internal static void OnStart(Attack a, Humanoid h, ItemDrop.ItemData weapon, ref float pct)
        {
            if (!On || a == null || weapon?.m_shared == null || h != Player.m_localPlayer) return;
            float draw = MagicCharge.DrawTime(h);
            bool magic = MagicCharge.IsMagic(weapon.m_shared.m_skillType);
            if (!ChargeRatioRule.IsChargedStart(true, true, magic, draw))
            {
                // 溜めの杖の中ボタンをその場で撃つ副次（連射など）: 写しが m_bowDraw でも、溜めが無いので満額のまま（割合 0 にしない）
                if (magic && StartingSecondary && a.m_bowDraw && MagicCharge.IsCharged(weapon)) a.m_bowDraw = false;
                return;
            }
            ItemDrop.ItemData held = Unscoped(h);
            ItemDrop.ItemData by = MagicCharge.IsCharged(held) ? held : weapon;
            if (MagicChargeConfig.SpellCast != null && MagicChargeConfig.SpellCast.Value)
                pct = ChargeRatioRule.Ratio(draw, Seconds(h, by));
            else if (by == held)
            {
                ItemDrop.ItemData save = MagicCast.ScopeWeapon;
                MagicCast.ScopeWeapon = null;
                try { pct = h.GetAttackDrawPercentage(); }
                finally { MagicCast.ScopeWeapon = save; }
            }
            Engage(a, pct, MagicCast.IsVirtual(weapon));
            LastRatio = pct;
            FirstN.Log("mcr_start", 8, $"[Everheim/溜めの割合] MCRATIO_START {(weapon.m_dropPrefab != null ? weapon.m_dropPrefab.name : weapon.m_shared.m_name)}{(StartingSecondary ? "#2" : "")} ratio={MagicConfig.N(pct)} draw={MagicConfig.N(draw)}");
        }

        /// <summary>溜めて始まった攻撃の写しを、溜めの攻撃にする（ゲームの外で試験する）。</summary>
        internal static Rec Engage(Attack a, float pct, bool fromSlot)
        {
            a.m_bowDraw = true;
            Rec r = Mark(a, pct);
            if (!fromSlot) return r;
            a.m_requiresReload = false;   // 枠から溜めて撃つ装填式: 溜めが装填の代わり（手の杖は装填されていない）
            if (a.m_loopingAttack)
            {
                // 枠から溜めて撃つ連射: 離した後も1秒ぶん撃って止まる（押しっぱなしの攻撃のままだと、離した瞬間に打ち切られて1発も出ない）
                r.Loop = ChargeRatioRule.LoopBursts(a.m_burstInterval);
                a.m_loopingAttack = false;
                if (a.m_projectileBursts > 1) a.m_projectileBursts = r.Loop;
            }
            return r;
        }

        /// <summary>弓の Min に合わせる（1発ごと。MagicPlugin が散りを 0 にした後）。</summary>
        internal static void OnBurst(Attack a)
        {
            if (Of(a) == null) return;
            ItemDrop.ItemData ammo = MagicCast.AttackAmmo.GetValue(a) as ItemDrop.ItemData;
            Attack aa = ammo?.m_shared?.m_attack;
            if (aa != null && aa.m_attackProjectile == null) aa = null;
            float av = 0f, avMin = 0f, ac = 0f, acMin = 0f;
            if (aa != null) { av = aa.m_projectileVel; avMin = aa.m_projectileVelMin; ac = aa.m_projectileAccuracy; acMin = aa.m_projectileAccuracyMin; }
            a.m_projectileVelMin = ChargeRatioRule.VelMin(a.m_projectileVel + av, avMin, MagicChargeConfig.BowMinVelocity.Value);
            a.m_projectileAccuracyMin = ChargeRatioRule.AccMin(a.m_projectileAccuracy + ac, acMin, MagicChargeConfig.BowMinAccuracy.Value);
            if (aa != null && (aa.m_drawVelocityCurve == null || aa.m_drawVelocityCurve.length < 2)) aa.m_drawVelocityCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f);
        }

        internal static void OnModifyDamage(Attack a, HitData hit)
        {
            Rec r = Of(a);
            if (r == null || hit == null) return;
            float f = ChargeRatioRule.DirectFactor(a.m_attackType == Attack.AttackType.Projectile, r.Ratio);
            if (f != 1f) hit.m_damage.Modify(f);
            SetHit(hit, r.Ratio);
        }

        internal static void SetHit(HitData h, float ratio) { Hits.Remove(h); Hits.Add(h, new Box { V = ratio }); }
        internal static float HitRatio(HitData h) => h != null && Hits.TryGetValue(h, out Box b) ? b.V : -1f;

        // ---- 弾・範囲 --------------------------------------------------------------------

        internal static float TagOf(Component c) => (object)c != null && Objs.TryGetValue(c, out Own o) ? o.R : -1f;

        private static Own Tag(Component c, float ratio)
        {
            Own o = Objs.GetOrCreateValue(c);
            o.R = ratio;
            return o;
        }

        /// <summary>生まれた瞬間（Awake）: 自前のダメージに掛けておく。元の値は控える（Setup が来たら戻してから決め直す）。</summary>
        internal static void Born(Component c)
        {
            if (Ctx < 0f || Ctx >= 1f) return;
            Own o = Tag(c, Ctx);
            if (o.HaveOwn) return;
            if (c is Aoe a) { o.Dmg = a.m_damage; o.Per = a.m_damagePerLevel; }
            else if (c is Projectile p) o.Dmg = p.m_damage;
            else return;
            o.HaveOwn = true;
            Scale(c, o.R);
            o.Applied = true;
        }

        /// <summary>Setup の前: 割合の印を決め、生まれた瞬間に掛けた分を戻す。</summary>
        internal static void BeforeSetup(Component c, HitData hit)
        {
            float r = HitRatio(hit);
            if (r < 0f) r = Ctx;
            Own o = null;
            if (r >= 0f && r < 1f) o = Tag(c, r);
            else if (!Objs.TryGetValue(c, out o)) return;
            if (!o.HaveOwn)
            {
                // 掛ける前の自前の値（2回目の Setup で戻せるように）
                if (c is Aoe a0) { o.Dmg = a0.m_damage; o.Per = a0.m_damagePerLevel; o.HaveOwn = true; }
                else if (c is Projectile p0) { o.Dmg = p0.m_damage; o.HaveOwn = true; }
            }
            if (!o.Applied) return;
            if (c is Aoe a) { a.m_damage = o.Dmg; a.m_damagePerLevel = o.Per; }
            else if (c is Projectile p) p.m_damage = o.Dmg;
            o.Applied = false;
        }

        /// <summary>Setup の後（MagicPower が元の値 × 帯の割合を入れ直した後）: 受け継いでいなければ1回だけ掛ける。</summary>
        internal static void AfterSetup(Component c, bool inherits)
        {
            if (!Objs.TryGetValue(c, out Own o) || o.R < 0f || o.Applied) return;
            o.Applied = true;
            float f = ChargeRatioRule.OwnFactor(inherits, o.R);
            if (f == 1f) return;
            Scale(c, f);
        }

        /// <summary>印: 自前のダメージに割合を掛けた弾・範囲（最初の数回だけログ）。</summary>
        internal static void LogChild(Component c)
        {
            float r = TagOf(c);
            if (r >= 0f) FirstN.Log("mcr_child", 8, $"[Everheim/溜めの割合] MCRATIO_CHILD {Utils.GetPrefabName(c.gameObject)} ratio={MagicConfig.N(r)}");
        }

        private static void Scale(Component c, float f)
        {
            if (c is Aoe a)
            {
                a.m_damage = Times(a.m_damage, f);
                a.m_damagePerLevel = Times(a.m_damagePerLevel, f);
            }
            else if (c is Projectile p) p.m_damage = Times(p.m_damage, f);
            OwnScaled++;
        }

        internal static HitData.DamageTypes Times(HitData.DamageTypes d, float f) { d.Modify(f); return d; }

        /// <summary>子を出す間、親の印の割合を立てる（印が無ければ、外から来た割合を消す＝別の魔法の分を継がない）。</summary>
        internal static float Push(float ratio) { float save = Ctx; Ctx = ratio; return save; }
    }

    // ======================= 攻撃の差し込み =======================

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.StartAttack))]
    public static class ChargeRatio_StartAttack
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Humanoid __instance, ref bool secondaryAttack)
        {
            if (__instance != Player.m_localPlayer) return;
            if (!secondaryAttack && MidCharge.Scoped(__instance) && MagicCharge.DrawTime(__instance) > 0f) secondaryAttack = true;
            ChargeRatio.StartingSecondary = secondaryAttack;
        }

        private static void Finalizer(Humanoid __instance)
        {
            if (__instance == Player.m_localPlayer) ChargeRatio.StartingSecondary = false;
        }
    }

    [HarmonyPatch(typeof(Attack), nameof(Attack.Start))]
    public static class ChargeRatio_Attack_Start
    {
        private static void Prefix(Attack __instance, Humanoid character, ItemDrop.ItemData weapon, ref float attackDrawPercentage)
        {
            try { ChargeRatio.OnStart(__instance, character, weapon, ref attackDrawPercentage); }
            catch (Exception e) { ChargeRatio.Err("Attack.Start", e); }
        }
    }

    [HarmonyPatch(typeof(Attack), "ModifyDamage")]
    public static class ChargeRatio_Attack_ModifyDamage
    {
        private static void Postfix(Attack __instance, HitData hitData)
        {
            try { ChargeRatio.OnModifyDamage(__instance, hitData); }
            catch (Exception e) { ChargeRatio.Err("Attack.ModifyDamage", e); }
        }
    }

    [HarmonyPatch(typeof(HitData), nameof(HitData.Clone))]
    public static class ChargeRatio_HitData_Clone
    {
        private static void Postfix(HitData __instance, HitData __result)
        {
            float r = ChargeRatio.HitRatio(__instance);
            if (r >= 0f && __result != null) ChargeRatio.SetHit(__result, r);
        }
    }

    [HarmonyPatch(typeof(Attack), "FireProjectileBurst")]
    public static class ChargeRatio_Attack_FireProjectileBurst
    {
        [HarmonyAfter("blacks7ar.MagicPlugin")]
        [HarmonyBefore("sighsorry.SecondaryAttacks")]
        private static void Prefix(Attack __instance, out float __state)
        {
            ChargeRatio.Rec r = ChargeRatio.Of(__instance);
            __state = ChargeRatio.Push(r != null ? r.Ratio : -1f);
            if (r == null) return;
            r.Fired++;
            try { ChargeRatio.OnBurst(__instance); }
            catch (Exception e) { ChargeRatio.Err("FireProjectileBurst", e); }
        }

        private static void Finalizer(float __state) { ChargeRatio.Ctx = __state; }
    }

    /// <summary>撃つ瞬間に出す物（m_spawnOnTrigger・SecondaryAttacks の独自の撃ち方）にも割合を立てる。</summary>
    [HarmonyPatch(typeof(Attack), nameof(Attack.OnAttackTrigger))]
    public static class ChargeRatio_Attack_OnAttackTrigger
    {
        [HarmonyPriority(Priority.First)]
        [HarmonyBefore("sighsorry.SecondaryAttacks")]
        private static void Prefix(Attack __instance, out float __state)
        {
            ChargeRatio.Rec r = ChargeRatio.Of(__instance);
            __state = ChargeRatio.Push(r != null ? r.Ratio : -1f);
            if (r == null) return;
            if (r.Trigger < 0f) r.Trigger = Time.time;
            try { ChargeRatio.OnBurst(__instance); }
            catch (Exception e) { ChargeRatio.Err("OnAttackTrigger", e); }
        }

        private static void Finalizer(float __state) { ChargeRatio.Ctx = __state; }
    }

    /// <summary>枠から溜めて撃った連射を、1秒ぶん撃ったら止める（繰り返しの動きを attack_abort で抜ける）。</summary>
    [HarmonyPatch(typeof(Attack), nameof(Attack.Update))]
    public static class ChargeRatio_Attack_Update
    {
        private static void Postfix(Attack __instance)
        {
            ChargeRatio.Rec r = ChargeRatio.Of(__instance);
            if (r == null || r.Loop <= 0 || r.Ended || r.Trigger < 0f) return;
            if (r.Fired < r.Loop && Time.time - r.Trigger < 1.5f) return;
            r.Ended = true;
            __instance.m_loopingAttack = true;   // Stop が「attack_abort」を出すのは押しっぱなしの攻撃だけ
            __instance.Abort();
        }
    }

    // ======================= 弾・範囲の差し込み =======================

    [HarmonyPatch(typeof(Projectile), "Awake")]
    public static class ChargeRatio_Projectile_Awake
    {
        private static void Postfix(Projectile __instance) { ChargeRatio.Born(__instance); }
    }

    [HarmonyPatch(typeof(Aoe), "Awake")]
    public static class ChargeRatio_Aoe_Awake
    {
        private static void Postfix(Aoe __instance) { ChargeRatio.Born(__instance); }
    }

    /// <summary>Awake の中で Spawn が始まる（m_spawnOnAwake）ので、前に印を付ける。</summary>
    [HarmonyPatch(typeof(SpawnAbility), nameof(SpawnAbility.Awake))]
    public static class ChargeRatio_SpawnAbility_Awake
    {
        private static void Prefix(SpawnAbility __instance) { ChargeRatio.Born(__instance); }
    }

    /// <summary>Setup の中で Spawn の最初の1回りが走るので、前に印を付ける。</summary>
    [HarmonyPatch(typeof(SpawnAbility), nameof(SpawnAbility.Setup))]
    public static class ChargeRatio_SpawnAbility_Setup
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(SpawnAbility __instance, HitData hitData) { ChargeRatio.BeforeSetup(__instance, hitData); }
    }

    [HarmonyPatch(typeof(Projectile), nameof(Projectile.Setup))]
    public static class ChargeRatio_Projectile_Setup
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Projectile __instance, HitData hitData) { ChargeRatio.BeforeSetup(__instance, hitData); }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Projectile __instance, HitData hitData)
        {
            try { ChargeRatio.AfterSetup(__instance, ChargeRatioRule.Inherits(false, hitData != null, true)); if (hitData == null) ChargeRatio.LogChild(__instance); }
            catch (Exception e) { ChargeRatio.Err("Projectile.Setup", e); }
        }
    }

    [HarmonyPatch(typeof(Aoe), nameof(Aoe.Setup))]
    public static class ChargeRatio_Aoe_Setup
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Aoe __instance, HitData hitData) { ChargeRatio.BeforeSetup(__instance, hitData); }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Aoe __instance, HitData hitData)
        {
            try { ChargeRatio.AfterSetup(__instance, ChargeRatioRule.Inherits(true, hitData != null, __instance.m_useAttackSettings)); if (hitData == null || !__instance.m_useAttackSettings) ChargeRatio.LogChild(__instance); }
            catch (Exception e) { ChargeRatio.Err("Aoe.Setup", e); }
        }
    }

    /// <summary>当たって子を出す間（時間切れで出すときも同じ関数）。</summary>
    [HarmonyPatch(typeof(Projectile), "SpawnOnHit")]
    public static class ChargeRatio_Projectile_SpawnOnHit
    {
        private static void Prefix(Projectile __instance, out float __state) { __state = ChargeRatio.Push(ChargeRatio.TagOf(__instance)); }
        private static void Finalizer(float __state) { ChargeRatio.Ctx = __state; }
    }

    /// <summary>連鎖（Aoe.m_chainObj）を出す間。</summary>
    [HarmonyPatch(typeof(Aoe), "OnHit")]
    public static class ChargeRatio_Aoe_OnHit
    {
        private static void Prefix(Aoe __instance, out float __state) { __state = ChargeRatio.Push(ChargeRatio.TagOf(__instance)); }
        private static void Finalizer(float __state) { ChargeRatio.Ctx = __state; }
    }

    /// <summary>呼び出す弾（メテオ・雨・雷など）。コルーチンの1回りごとに立てる。</summary>
    [HarmonyPatch]
    public static class ChargeRatio_SpawnAbility_Spawn
    {
        private static FieldInfo _this;

        private static MethodBase TargetMethod()
        {
            MethodBase m = AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(SpawnAbility), "Spawn"));
            if (m != null) _this = AccessTools.Field(m.DeclaringType, "<>4__this");
            return m;
        }

        private static void Prefix(object __instance, out float __state)
        {
            SpawnAbility sa = _this != null ? _this.GetValue(__instance) as SpawnAbility : null;
            __state = ChargeRatio.Push(ChargeRatio.TagOf(sa));
        }

        private static void Finalizer(float __state) { ChargeRatio.Ctx = __state; }
    }

    // ======================= 割合の数え方 =======================

    /// <summary>素手の杖・仮の品が今の武器に見えている間（素手の溜め）と、中ボタンの溜めの間の割合。溜めの杖そのものは MagicCharge の後置きが数える。</summary>
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.GetAttackDrawPercentage))]
    public static class ChargeRatio_GetAttackDrawPercentage
    {
        [HarmonyPriority(Priority.Low)]
        private static void Postfix(Humanoid __instance, ref float __result)
        {
            try
            {
                if (__result <= 0f || __instance != Player.m_localPlayer || !ChargeRatio.On) return;
                if (MagicChargeConfig.SpellCast == null || !MagicChargeConfig.SpellCast.Value) return;
                ItemDrop.ItemData w = __instance.GetCurrentWeapon();
                if (w == null) return;
                bool mid = MidCharge.Scoped(__instance);
                if (!mid && (MagicCharge.IsCharged(w) || !(ScrollCast.IsBare(w) || MagicCast.IsVirtual(w)))) return;
                __result = ChargeRatioRule.Ratio(MagicCharge.DrawTime(__instance), ChargeRatio.Seconds(__instance, w));
            }
            catch (Exception e) { ChargeRatio.Err("GetAttackDrawPercentage", e); }
        }
    }

    // ======================= 中ボタンの副次の呪文 =======================

    /// <summary>
    /// 溜めの杖の中ボタン（副次の呪文）も、押して溜め・離して撃つ。
    /// Player.SetControls で中ボタンを攻撃の押し続けへ付け替え、離したときの StartAttack(副次でない) を副次に替える（ゲーム本体と SecondaryAttacks の溜めの道をそのまま使う）。
    /// 溜めない副次（押しっぱなしの連射・装填・ダメージの無い呪文）は今までどおり押した瞬間。
    /// 左を押しながら中を押す SecondaryAttacks の撃ち方（離すと副次）はそのまま。
    /// </summary>
    internal static class MidCharge
    {
        private static int _mode;

        internal static bool Scoped(Humanoid h) => _mode != ChargeRatioRule.MidOff && h != null && h == Player.m_localPlayer;

        /// <summary>この杖の副次は溜めて撃つか。</summary>
        internal static bool Can(ItemDrop.ItemData w)
        {
            if (!ChargeRatio.On || MagicChargeConfig.MidCharge == null || !MagicChargeConfig.MidCharge.Value) return false;
            if (!MagicCharge.IsCharged(w) || MagicCast.IsVirtual(w) || !w.HaveSecondaryAttack()) return false;
            Attack s = w.m_shared.m_secondaryAttack;
            if (s.m_loopingAttack || s.m_requiresReload) return false;
            string id = IdOf(w);
            return id != null && MagicPower.HasDamage(id);
        }

        private static string IdOf(ItemDrop.ItemData w)
        {
            MagicSpell own = MagicSpells.OfItem(w);
            return own != null ? own.Info.Id + MagicNames.SecSuffix : null;
        }

        /// <summary>副次の呪文の秒数 ÷ CastSecondsOf が数えた魔法の秒数（どちらも同じ人の詠唱の速さで割るので、基本の秒数の比でよい）。</summary>
        internal static float SecondsFactor(Player p)
        {
            if (p == null) return 1f;
            ItemDrop.ItemData w = p.GetCurrentWeapon();
            MagicSpell sec = MagicSpells.Find(IdOf(w) ?? "");
            MagicSpell cur = MagicConfig.On ? MagicCast.CurrentSpell(p) : MagicSpells.OfItem(w);
            if (sec == null || cur == null) return 1f;
            float a = Base(sec), b = Base(cur);
            return a > 0f && b > 0f ? a / b : 1f;
        }

        private static float Base(MagicSpell s)
        {
            MagicCharge.SpellBase(s.Info.Id, s.Shared, s.Info.Kind == MagicSpellKind.Scroll, out float secs, out float mult);
            return ChargeRatioRule.BaseSeconds(secs, mult, MagicChargeConfig.SpellSpread.Value);
        }

        internal static void Apply(Player p, ref bool attack, ref bool attackHold, ref bool secondary, ref bool secondaryHold)
        {
            bool sec = secondary || secondaryHold;
            if (_mode == ChargeRatioRule.MidOff && !sec) return;
            int was = _mode;
            _mode = ChargeRatioRule.Mid(MagicConfig.On && !DualSpell.Scope, Can(p.GetCurrentWeapon()), sec, attackHold, was, MagicCharge.DrawTime(p), p.InAttack());
            if (_mode == ChargeRatioRule.MidOff) return;
            attack = false;
            attackHold = _mode == ChargeRatioRule.MidHold;
            secondary = false;
            secondaryHold = false;
            if (was == ChargeRatioRule.MidOff) FirstN.Log("mcr_mid", 3, "[Everheim/溜めの割合] MCRATIO_MID 中ボタンの副次の呪文を溜め始めた");
        }
    }

    /// <summary>右の枠（DualSpell・Low）の後に読む。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.SetControls))]
    public static class MidCharge_Player_SetControls
    {
        [HarmonyPriority(Priority.VeryLow)]
        private static void Prefix(Player __instance, ref bool attack, ref bool attackHold, ref bool secondaryAttack, ref bool secondaryAttackHold)
        {
            try
            {
                if (__instance != Player.m_localPlayer) return;
                MidCharge.Apply(__instance, ref attack, ref attackHold, ref secondaryAttack, ref secondaryAttackHold);
            }
            catch (Exception e) { ChargeRatio.Err("SetControls", e); }
        }
    }
}
