using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 264_PieceHealthSync — 建物の耐久の割合を、人によって違って見えないようにする（2026-11-18）。
    ///
    /// 作者の言葉:「人によって壁の耐久値表記が違うので同期バグです。」
    ///
    /// 原因（バニラの WearNTear を逆コンパイルして確認）:
    ///   照準を当てたときの耐久の棒は GetHealthPercentage() で、これは各自の端末が覚えている m_healthPercentage を返すだけ。
    ///   覚えた値が変わるのは ①その壁を読み込んだとき（Awake）②持ち主が RPC_HealthChanged を全員へ送ったとき の2回だけ。
    ///   ・RPC は、その時点で壁を読み込んでいない人・ZDO（本当の耐久）の同期が遅れて届いた人には効かず、古い値のまま残る（重いときほど起きる）。
    ///   ・最大値 m_health は各自の Awake で「その時点の Game.m_worldLevel」で上乗せされるので、読み込んだ時期によって人ごとに違いうる。
    /// 直し方（各自の端末で効く・表示と見た目の傷みだけ。耐久そのもの・壊れる判定は変えない）:
    ///   割合を毎回「ZDO の耐久 ÷ その壁の元の耐久×（1＋今の世界の段階×倍率）」で出し直す。元の耐久は prefab から取るので全員同じ。
    /// </summary>
    internal static class PieceHealthSyncConfig
    {
        public const string Section = "264_PieceHealthSync";
        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true,
                "建物の耐久の割合を、毎回 ZDO の本当の耐久から出し直す（人によって耐久の棒が違って見えるのを直す・2026-11-18）。");
        }
    }

    internal static class PieceHealthSync
    {
        private static readonly AccessTools.FieldRef<WearNTear, ZNetView> NView =
            AccessTools.FieldRefAccess<WearNTear, ZNetView>("m_nview");

        private static readonly Dictionary<int, float> _baseByPrefab = new Dictionary<int, float>();

        /// <summary>prefab の元の耐久（Awake を通っていないので世界の段階の上乗せが無い）。分からなければ -1。</summary>
        private static float BaseOf(int prefabHash)
        {
            if (_baseByPrefab.TryGetValue(prefabHash, out float b)) return b;
            b = -1f;
            GameObject go = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(prefabHash) : null;
            WearNTear w = go != null ? go.GetComponent<WearNTear>() : null;
            if (w != null && w.m_health > 0f) b = w.m_health;
            _baseByPrefab[prefabHash] = b;
            return b;
        }

        internal static float MaxOf(WearNTear w, ZDO zdo)
        {
            float b = BaseOf(zdo.GetPrefab());
            if (b <= 0f) return w.m_health;
            if (Game.m_worldLevel > 0 && Game.instance != null)
                b += Game.m_worldLevel * Game.instance.m_worldLevelPieceHPMultiplier * b;
            return b;
        }

        internal static bool TryPercent(WearNTear w, out float pct)
        {
            pct = 0f;
            if (PieceHealthSyncConfig.Enabled == null || !PieceHealthSyncConfig.Enabled.Value) return false;
            ZNetView nv = NView(w);
            if (nv == null || !nv.IsValid()) return false;
            ZDO zdo = nv.GetZDO();
            float max = MaxOf(w, zdo);
            if (max <= 0f) return false;
            // 一度も傷ついていない壁は ZDO に耐久が無い。その時は満タン
            pct = Mathf.Clamp01(zdo.GetFloat(ZDOVars.s_health, max) / max);
            return true;
        }
    }

    [HarmonyPatch(typeof(WearNTear), nameof(WearNTear.GetHealthPercentage))]
    internal static class PieceHealthSyncPercentPatch
    {
        private static void Postfix(WearNTear __instance, ref float __result)
        {
            try { if (PieceHealthSync.TryPercent(__instance, out float p)) __result = p; }
            catch (Exception e) { FirstN.Log("piece_hp", 3, "[Everheim/建物の耐久] 割合の出し直しで落ちた: " + e.Message); }
        }
    }
}
