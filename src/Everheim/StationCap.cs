using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 最大まで強化するのに、次の段の素材で台を上げなくてよいようにする（節 `289_StationCap`・2026-11-21）。
    ///
    /// 作者の言葉:「バニラ青銅装備の最大強化するのに鉄のアップグレード建築が必要なので、バニラ装備より先に進めません。至急対策したい。」
    ///   → 調べると全段で同じ形（147件）→ 選択式で「全段で下げる (推奨)」。
    ///
    /// ── バニラ（assembly_valheim 1.0 を ilspycmd で読んだ）──
    ///   Recipe.GetRequiredStationLevel(quality) = max(1, m_minStationLevel) + (quality − 1)。台の段は 1＋近くの拡張の種類の数。
    ///   鍛冶場で鉄を使わない拡張は 鉄床（青銅）と冷却場（細い木材・銅）だけなので、黒い森の段では3段目止まり。青銅の品質4は4段目が要る。
    /// ── ここでやること ──
    ///   品ごとに「その品の段の素材で建てられる拡張だけで届く段」（StationCapTable・tools/station_gap.py で作る）を、強化に要る段の上限にする。
    ///   作るとき（品質1）に要る段より下げない。表に無い品はバニラのまま。
    ///   mod の構成や拡張を変えたら、GearDump で書き出し直して tools/station_gap.py を回し、表を作り直す。
    /// </summary>
    internal static class StationCapConfig
    {
        public const string Section = "289_StationCap";
        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、最大まで強化するのに要る作業台の段を、その品の段の素材で建てられる段までに抑える（次の段の素材で台を上げなくてよい）。サーバーの値が全員に配られる。");
            ServerConfig.Register("stCap", () => Enabled.Value ? "1" : "0");
        }

        public static bool IsOn() => ServerConfig.GetString("stCap", Enabled != null && Enabled.Value ? "1" : "0") == "1";
    }

    [HarmonyPatch(typeof(Recipe), nameof(Recipe.GetRequiredStationLevel))]
    internal static class StationCap_GetRequiredStationLevel
    {
        /// 🔴 最後に回す（2026-11-22 総点検で分かった）。mod に同梱された ItemManager（org.bepinex.helpers.ItemManager）も同じ関数へ
        ///    優先度 400 の Postfix を当てていて、Everheim は先に読まれるので、mod の品（常緑の杖など 144 品のうち 63 品）では
        ///    後から走る ItemManager が上限を上書きしていた。バニラのレシピ（青銅の兜）だけ効いていた。
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Recipe __instance, ref int __result)
        {
            try
            {
                if (__instance == null || __instance.m_item == null || !StationCapConfig.IsOn()) return;
                if (!StationCapTable.Reach.TryGetValue(__instance.m_item.name, out int reach))
                {
                    reach = MeadowsGear.StationReach(__instance.m_item.name);   // 表（自動生成）に無い草原の品（狂猪の一式・2026-11-26）
                    if (reach <= 0) return;
                }
                int cap = Mathf.Max(reach, Mathf.Max(1, __instance.m_minStationLevel));
                if (__result > cap) __result = cap;
            }
            catch (Exception e) { FirstN.Log("station_cap", 3, "[Everheim/強化の段] 上限をかける途中で落ちた（バニラのまま）: " + e.Message); }
        }
    }
}
