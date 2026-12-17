using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 破片石（EpicLoot のソケットの効果）を、敵になっていないドヴェルグなどの中立に当てない（2026-12-05）。
    ///
    /// 友人「ドヴェルグなどの中立MOB に対して、破片石「火渡り」、破片石「長老」、破片石「ムーデル」などが発動しないようにしてほしい」
    ///
    /// EpicLoot 0.12 の破片石は、的を「プレイヤーでない・飼いならしていない」だけで選び、敵かどうかを見ていない（逆コンパイルで確認）:
    ///   火渡り Trailblazer   … TrailblazerFire.cs:79  GetCharactersInRange → HitSource.DealBonusDamage
    ///   モーデル IcyRetribution・ボーンマス CorpseRot・嵐呼び StrikeCausesLightning
    ///                        … DamageInRadius.DamageEnemiesInRadius（名前と違い敵を選ばない）→ HitSource.DealBonusDamage
    ///   ヤグルス MeteorSummoner … 弾に HitSource.MarkBonusSource（当たる間 IsBonusHit が真）
    ///   長老 ForestsAid      … ElderForestsAid.Immobilize が周りの全員に「動けない」状態を付ける（ダメージなし）
    ///   霜の波 AdrenalineFrostWave … 周りの全員へ RPC "EL_FrostWave"（鈍足）
    ///
    /// ⇒ 口は3つ: ①Character.Damage（破片石の追加ダメージの最中＝HitSource.IsBonusHit）②長老の状態の付与 ③霜の波の RPC。
    /// 中立か＝ BaseAI.IsEnemy が両向きとも偽（霧の地のドヴェルグは手配度で決め直した後の値＝DvergrWanted の IsEnemy の後置き）。
    /// 手配されて襲ってくるドヴェルグには、今までどおり当たる。
    /// </summary>
    internal static class DvergrShardGuard
    {
        private static Func<bool> _isBonusHit;
        private static bool _looked;

        /// <summary>EpicLoot の HitSource.IsBonusHit（無ければ常に偽）。</summary>
        public static bool IsBonusHit()
        {
            if (!_looked)
            {
                _looked = true;
                Type t = AccessTools.TypeByName("EpicLoot.src.Magic.MagicItemEffects.Helpers.HitSource");
                MethodInfo g = t != null ? AccessTools.PropertyGetter(t, "IsBonusHit") : null;
                if (g != null)
                {
                    try { _isBonusHit = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), g); }
                    catch (Exception e) { Plugin.Log.LogWarning($"[Everheim][Dvergr] 破片石の印が読めない: {e.Message}"); }
                }
            }
            return _isBonusHit != null && _isBonusHit();
        }

        public static bool On => DvergrConfig.ShardSparesNeutral != null
                                 && ServerConfig.GetString("dvShardN", DvergrConfig.ShardSparesNeutral.Value ? "1" : "0") == "1";

        /// <summary>この的は中立（破片石を当てない）か。</summary>
        public static bool Spare(Character target, Player by)
        {
            if (target == null || by == null) return false;
            bool may = DvergrWantedRules.BonusMayHit(target.IsPlayer(), target.IsTamed(),
                BaseAI.IsEnemy(target, by), BaseAI.IsEnemy(by, target));
            if (!may) FirstN.Log("Dvergr.shardspare", 3, $"[Everheim][Dvergr] DVSHARDSPARE {Utils.GetPrefabName(target.gameObject)} に破片石の効果を当てなかった（中立）");
            return !may;
        }

        /// <summary>長老・霜の波の最中だけ、効果を出したプレイヤー。</summary>
        [ThreadStatic] public static Player AreaCaster;
    }

    /// <summary>①破片石の追加ダメージ（HitSource.IsBonusHit の最中）を中立に入れない。</summary>
    [HarmonyPatch(typeof(Character), nameof(Character.Damage), new[] { typeof(HitData) })]
    public static class Character_Damage_DvergrShardGuard
    {
        private static bool Prefix(Character __instance, HitData hit)
        {
            if (hit == null || !DvergrShardGuard.IsBonusHit() || !DvergrShardGuard.On) return true;
            Player p = hit.GetAttacker() as Player;
            return !DvergrShardGuard.Spare(__instance, p);
        }
    }

    /// <summary>②長老の「動けない」を中立に付けない。EpicLoot が無ければ当てない。</summary>
    [HarmonyPatch]
    public static class ElderForestsAid_Immobilize_DvergrShardGuard
    {
        private static MethodBase Target() =>
            AccessTools.Method("EpicLoot.MagicItemEffects.Shards.ElderForestsAid:Immobilize", new[] { typeof(Player), typeof(float) });

        private static bool Prepare() => Target() != null;
        private static MethodBase TargetMethod() => Target();
        private static void Prefix(Player player) { DvergrShardGuard.AreaCaster = player; }
        private static void Finalizer() { DvergrShardGuard.AreaCaster = null; }
    }

    /// <summary>③霜の波（アドレナリン）の鈍足を中立へ送らない。</summary>
    [HarmonyPatch]
    public static class AdrenalineFrostWave_DvergrShardGuard
    {
        private static MethodBase Target() =>
            AccessTools.Method("EpicLoot.MagicItemEffects.Shards.AdrenalineFrostWave:OnAdrenalineActivated", new[] { typeof(Player) });

        private static bool Prepare() => Target() != null;
        private static MethodBase TargetMethod() => Target();
        private static void Prefix(Player player) { DvergrShardGuard.AreaCaster = player; }
        private static void Finalizer() { DvergrShardGuard.AreaCaster = null; }
    }

    [HarmonyPatch(typeof(SEMan), nameof(SEMan.AddStatusEffect), new[] { typeof(int), typeof(bool), typeof(int), typeof(float), typeof(short) })]
    public static class SEMan_AddStatusEffect_DvergrShardGuard
    {
        private static readonly AccessTools.FieldRef<SEMan, Character> Owner =
            AccessTools.FieldRefAccess<SEMan, Character>("m_character");

        private static bool Prefix(SEMan __instance, ref StatusEffect __result)
        {
            Player by = DvergrShardGuard.AreaCaster;
            if (by == null || !DvergrShardGuard.On) return true;
            if (!DvergrShardGuard.Spare(Owner(__instance), by)) return true;
            __result = null;
            return false;
        }
    }

    [HarmonyPatch(typeof(ZNetView), nameof(ZNetView.InvokeRPC), new[] { typeof(long), typeof(string), typeof(object[]) })]
    public static class ZNetView_InvokeRPC_DvergrShardGuard
    {
        private static bool Prefix(ZNetView __instance, string method)
        {
            Player by = DvergrShardGuard.AreaCaster;
            if (by == null || method != "EL_FrostWave" || !DvergrShardGuard.On) return true;
            Character c = __instance != null ? __instance.GetComponent<Character>() : null;
            return !DvergrShardGuard.Spare(c, by);
        }
    }
}
