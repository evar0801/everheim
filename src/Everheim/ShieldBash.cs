using System;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// シールドバッシュ（2026-11-14 作者「ガード中に攻撃キーを押したらシールドバッシュみたいなモーションを出すようにしたい！
    /// …盾を強く前に押し出すだけだから、何かしら無料モーションあるんじゃないかな？そして、子のモーションに吹っ飛びのステータスを反映させようぜ！」）。
    ///
    /// 逆コンパイルで確かめた土台（1.0 実機 assembly_valheim.dll・tools\dumpil.ps1・2026-11-14）:
    ///   ・Player.PlayerAttackInput は攻撃キーで `StartAttack(null, false)` を呼ぶだけで、ガード中かどうかを見ない。
    ///     Humanoid.StartAttack もガードを見ず、`GetCurrentWeapon()` の攻撃を Clone して Attack.Start する。
    ///     IsBlocking は攻撃中なら false を返すので、バニラでは「ガード中に攻撃＝ガードを解いてふつうの攻撃」。
    ///     → StartAttack の前置きで、ガード中で左手が盾なら、盾を持ち物にした技を同じ手順で始めて、バニラの攻撃を飛ばす。
    ///   ・Attack.DoMeleeAttack の押す力は `m_weapon.m_shared.m_attackForce × 腕前の乱数 × m_forceMultiplier`。
    ///     → 盾の技の当たりの間だけ、盾の m_attackForce を「はじく力」（盾の元の値・品質込み。ZenCombat を通さない＝RawDeflection）に差し替える。
    ///   ・当たる時刻は、鳴らした動きの当たりの合図（OnAttackTrigger）で決まる。合図を持たない動き（emote_*）では当たらない。
    ///   ・ダメージは盾の m_damages（ふつうは 0）。当たると「ブロック」の腕前が上がる（m_skillType が Blocking のため）。
    /// 動きは、プレイヤーの Animator にもとからある攻撃の動きを借りる（Unity は使わない）。既定は素手の1発目 `unarmed_attack0`。
    /// </summary>
    internal static class ShieldBash
    {
        public const string Tag = "[Everheim/盾の押し出し]";

        public static bool On => Shields.On && ServerConfig.GetString("shBash", ShieldsConfig.Bash.Value ? "1" : "0") == "1";
        public static string Anim => ServerConfig.GetString("shBAnim", ShieldsConfig.BashAnimation.Value);
        private static float Stamina => ServerConfig.GetFloat("shBSta", ShieldsConfig.BashStamina.Value);
        public static float Force => ServerConfig.GetFloat("shBFor", ShieldsConfig.BashForce.Value);

        /// <summary>
        /// 盾の「はじく力」の元の値（品質込み）。🔴 `GetDeflectionForce()` は使わない: ZenCombat の [Knockback] Block Deflection（既定 0）が
        /// この関数の結果に掛かり、バッシュの押す力が 0 になった（2026-11-14 の録画の試験で「押す力 0」）。式はバニラの GetDeflectionForce(int) と同じ。
        /// </summary>
        public static float RawDeflection(ItemDrop.ItemData shield) =>
            shield?.m_shared == null ? 0f
            : shield.m_shared.m_deflectionForce + Mathf.Max(0, shield.m_quality - 1) * shield.m_shared.m_deflectionForcePerLevel;
        private static float Cooldown => ServerConfig.GetFloat("shBCd", ShieldsConfig.BashCooldown.Value);
        private static float Range => ServerConfig.GetFloat("shBRng", ShieldsConfig.BashRange.Value);
        private static float Angle => ServerConfig.GetFloat("shBAng", ShieldsConfig.BashAngle.Value);
        public static float DamageRatio => ServerConfig.GetFloat("shBDmg", ShieldsConfig.BashDamage.Value);
        private static bool ParryOn => ServerConfig.GetString("shBPar", ShieldsConfig.BashParry.Value ? "1" : "0") == "1";

        private static float _lastBash = -999f;
        private static ItemDrop.ItemData _bashShield;

        /// <summary>
        /// 今がバッシュのかみ合いの受付中か。出してから、その盾のパリィの受付時間（Shields.WindowFor）の間で、まだ押し出しの技の最中。
        /// 🔴 大盾はパリィできない盾なので、受付はバニラの 0.25 秒（WindowFor の既定）になる。
        /// </summary>
        public static bool InParryWindow(Player p, out ItemDrop.ItemData shield)
        {
            shield = _bashShield;
            if (!On || !ParryOn || p == null || shield == null) return false;
            if (ShieldOf(CustomAttack.Current(p)) == null) return false;
            return Time.time - _lastBash <= Shields.WindowFor(shield);
        }


        /// <summary>
        /// 盾でガード中の攻撃キーなら、シールドバッシュを始めて true（バニラの攻撃は飛ばす）。当たらない条件なら false（バニラに任せる）。
        /// </summary>
        public static bool TryStart(Humanoid h, bool secondary, out bool started)
        {
            started = false;
            if (secondary || !On) return false;
            Player p = h as Player;
            if (p == null || p != Player.m_localPlayer) return false;
            if (!p.IsBlocking()) return false;   // ガードを押していて、攻撃中・回避中・よろめき中でない
            if (p.InDodge() || !p.CanMove() || p.IsKnockedBack() || p.IsStaggering() || p.InMinorAction()) return false;
            // 騎乗中・椅子や船に付いている間は出さない（Monstrum の「騎乗中は攻撃を止める」前置きがあっても、HarmonyX は前置きを全部呼ぶので、こちらでも弾く）
            if (p.IsRiding() || p.IsAttached()) return false;

            ItemDrop.ItemData shield = Shields.BlockerOf(p);
            if (shield?.m_shared == null || shield.m_shared.m_itemType != ItemDrop.ItemData.ItemType.Shield) return false;   // 両手武器のガードはバニラどおり

            if (Time.time - _lastBash < Cooldown)
            {
                started = false;
                return true;   // 待ち時間の間は、ガードを解いて殴る動きにもしない（押し続けてもガードのまま）
            }

            Attack a = Build(shield);
            if (!CustomAttack.Start(p, a, shield))
            {
                FirstN.Log("bash_nostart", 3, $"{Tag} 始められなかった（スタミナ不足など）");
                return true;
            }
            _lastBash = Time.time;
            _bashShield = shield;
            started = true;
            FirstN.Log("bash_go", 6, $"{Tag} 出した: 盾 {shield.m_shared.m_name}・動き {a.m_attackAnimation}・押す力 {RawDeflection(shield) * Force:0.#}・スタミナ {a.m_attackStamina:0.#}");
            return true;
        }

        /// <summary>盾を前へ押し出す1回ぶんの技を組み立てる（毎回新しく作る。盾の SharedData は書き換えない）。</summary>
        private static Attack Build(ItemDrop.ItemData shield)
        {
            Attack a = shield.m_shared.m_attack != null ? shield.m_shared.m_attack.Clone() : new Attack();
            a.m_attackType = Attack.AttackType.Horizontal;
            a.m_attackAnimation = Anim;
            a.m_attackRandomAnimations = 0;
            a.m_attackChainLevels = 0;
            a.m_loopingAttack = false;
            a.m_hitTerrain = false;
            a.m_multiHit = true;
            a.m_attackStamina = Stamina;
            a.m_attackAdrenaline = 0f;
            a.m_speedFactor = 0.2f;
            a.m_speedFactorRotation = 0.5f;
            a.m_damageMultiplier = 1f;
            a.m_forceMultiplier = 1f;
            a.m_staggerMultiplier = 1f;
            a.m_attackRange = Range;
            a.m_attackHeight = 1f;
            a.m_attackOffset = 0f;
            a.m_attackAngle = Angle;
            a.m_attackRayWidth = 0.3f;
            a.m_maxYAngle = 45f;
            a.m_lowerDamagePerHit = false;
            a.m_cantUseInDungeon = false;
            if (shield.m_shared.m_blockEffect != null) a.m_hitEffect = shield.m_shared.m_blockEffect;   // 当たった音と火花は、盾で受けたときのもの
            return a;
        }

        private static readonly AccessTools.FieldRef<Attack, ItemDrop.ItemData> AttackWeapon = AccessTools.FieldRefAccess<Attack, ItemDrop.ItemData>("m_weapon");

        /// <summary>この技が盾の押し出しか（盾はバニラでは攻撃しないので、持ち物が盾なら押し出し）。</summary>
        public static ItemDrop.ItemData ShieldOf(Attack a)
        {
            ItemDrop.ItemData w = a == null ? null : AttackWeapon(a);
            return w?.m_shared != null && w.m_shared.m_itemType == ItemDrop.ItemData.ItemType.Shield ? w : null;
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.StartAttack))]
    public static class ShieldBash_Humanoid_StartAttack
    {
        private static bool Prefix(Humanoid __instance, bool secondaryAttack, ref bool __result)
        {
            try
            {
                bool started;
                if (!ShieldBash.TryStart(__instance, secondaryAttack, out started)) return true;
                __result = started;
                return false;
            }
            catch (Exception e)
            {
                FirstN.Log("bash_err", 3, $"{ShieldBash.Tag} 始める所で失敗（バニラの攻撃へ）: {e.Message}");
                return true;
            }
        }
    }

    /// <summary>
    /// 押し出しの当たりの間だけ、盾の m_attackForce を「はじく力」× BashForce に、m_damages を「受け値 × BashDamage の打撃」に差し替える（終わったら戻す）。
    /// DoMeleeAttack のダメージは `m_weapon.GetDamage()`（m_damages ＋ m_damagesPerLevel × (品質 − 1)）なので、品質ぶんの上乗せは 0 にして、受け値（品質込み）で決める。
    /// </summary>
    [HarmonyPatch(typeof(Attack), "DoMeleeAttack")]
    public static class ShieldBash_Attack_DoMeleeAttack
    {
        private struct Saved
        {
            public ItemDrop.ItemData.SharedData Shared;
            public float Force;
            public HitData.DamageTypes Damages, PerLevel;
        }

        private static void Prefix(Attack __instance, out Saved __state)
        {
            __state = default(Saved);
            try
            {
                ItemDrop.ItemData shield = ShieldBash.ShieldOf(__instance);
                if (shield == null) return;
                ItemDrop.ItemData.SharedData sh = shield.m_shared;
                __state.Shared = sh;
                __state.Force = sh.m_attackForce;
                __state.Damages = sh.m_damages;
                __state.PerLevel = sh.m_damagesPerLevel;

                sh.m_attackForce = ShieldBash.RawDeflection(shield) * ShieldBash.Force;
                float blunt = shield.GetBaseBlockPower(shield.m_quality) * ShieldBash.DamageRatio;
                sh.m_damages = new HitData.DamageTypes { m_blunt = blunt };
                sh.m_damagesPerLevel = new HitData.DamageTypes();
                FirstN.Log("bash_hit", 6, $"{ShieldBash.Tag} 当たりの判定: 押す力 {sh.m_attackForce:0.#}・打撃 {blunt:0.#}");
            }
            catch (Exception e) { FirstN.Log("bash_force_err", 3, $"{ShieldBash.Tag} 押す力とダメージの差し替えで失敗: {e.Message}"); }
        }

        // 🔴 Finalizer の __state は使えるか確かめていない（使えないと PatchAll ごと落ちる）ので、確かな Postfix で戻す。
        private static void Postfix(Saved __state)
        {
            if (__state.Shared == null) return;
            __state.Shared.m_attackForce = __state.Force;
            __state.Shared.m_damages = __state.Damages;
            __state.Shared.m_damagesPerLevel = __state.PerLevel;
        }
    }

    /// <summary>
    /// バッシュのかみ合い: 出してから盾のパリィの受付時間の間に、前から近接の攻撃を受けたら、パリィのようにダメージを受けず、相手をよろめかせる。
    /// 受けた本人の端末（Character.RPC_Damage・持ち主）で判定する。バッシュの最中は攻撃中なので IsBlocking が false になり、
    /// BlockAttack は呼ばれない（＝バニラのままだと素通しで当たる）。だから RPC_Damage の前で受け止める。
    /// よろめかせるのは、バニラのパリィと同じく相手の m_staggerWhenBlocked が true のときだけ（ボスは false）。
    /// </summary>
    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    public static class ShieldBash_Character_RPC_Damage
    {
        private static bool Prefix(Character __instance, HitData hit)
        {
            try
            {
                Player p = __instance as Player;
                if (p == null || p != Player.m_localPlayer || hit == null || hit.m_ranged) return true;
                ItemDrop.ItemData shield;
                if (!ShieldBash.InParryWindow(p, out shield)) return true;
                if (Vector3.Dot(hit.m_dir, p.transform.forward) > 0f) return true;   // 後ろから（BlockAttack と同じ向きの判定）
                Character attacker = hit.GetAttacker();
                if (attacker == null) return true;

                bool staggered = false;
                if (attacker.m_staggerWhenBlocked)
                {
                    attacker.Stagger(-hit.m_dir);
                    staggered = true;
                }
                p.m_perfectBlockEffect.Create(hit.m_point, Quaternion.identity);
                p.RaiseSkill(Skills.SkillType.Blocking, 2f);
                FirstN.Log("bash_parry", 10, $"{ShieldBash.Tag} かみ合った: {attacker.m_name} の攻撃を受けずに{(staggered ? "よろめかせた" : "止めた（よろめかない相手）")}");
                return false;   // ダメージも押しも受けない
            }
            catch (Exception e)
            {
                FirstN.Log("bash_parry_err", 3, $"{ShieldBash.Tag} かみ合いの判定で失敗（ふつうに受ける）: {e.Message}");
                return true;
            }
        }
    }
}
