using System;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 長老の大量召喚（Everheim_gd_king_rage_proj）の数を、召喚が始まる瞬間にサーバーの値で入れ直す（2026-11-25）。
    /// BossFights.BuildRage は ZNetScene.Awake で1回だけ組むので、友人の端末でサーバーの値が届く前に組まれると、
    /// 手元の cfg の古い値（8〜14体・最大24体）のまま召喚していた（出す前の検証役の指摘・V-695）。
    /// </summary>
    [HarmonyPatch(typeof(SpawnAbility), nameof(SpawnAbility.Setup))]
    internal static class ElderRageLive
    {
        private const string Proj = "Everheim_gd_king_rage_proj";

        private static void Prefix(SpawnAbility __instance)
        {
            try
            {
                if (__instance == null || !__instance.gameObject.name.StartsWith(Proj, StringComparison.Ordinal)) return;
                int min = Mathf.Max(1, ServerConfig.GetInt("elderRageMin", BossFightsConfig.ElderRageMin.Value));
                int max = Mathf.Max(min, ServerConfig.GetInt("elderRageMax", BossFightsConfig.ElderRageMax.Value));
                int cap = Mathf.Max(max, ServerConfig.GetInt("elderRageCap", BossFightsConfig.ElderRageCap.Value));
                __instance.m_minToSpawn = min;
                __instance.m_maxToSpawn = max;   // Random.Range(int, int) は上が入らない
                __instance.m_maxSpawned = cap;
                FirstN.Log("elder_rage_live", 2, $"[Everheim/長老] 大量召喚の数をサーバーの値で入れ直した: 1回 {min}〜{max - 1} 体・同時 {cap} 体まで（種類ごと）");
            }
            catch (Exception e) { FirstN.Log("elder_rage_live_err", 2, "[Everheim/長老] 召喚の数の入れ直しで落ちた: " + e.Message); }
        }
    }
}
