using HarmonyLib;
using TMPro;

namespace Everheim
{
    /// <summary>
    /// 持ち物の重さの数字（例「309/1460」）が枠からはみ出して見切れるのを直す（2026-12-05）。
    ///
    /// 作者の言葉:「task1.見切れていて見にくい。修正」（画像: ゴミ箱の下の「309/1460」が枠からはみ出している）
    ///
    /// 原因: バニラの重さの文字（InventoryGui.m_weight）は「300」前後の3桁を前提にした幅で、文字の大きさが固定。
    ///   背負い袋などで最大の重さが4桁になると「309/1460」が枠に収まらない。
    /// 直し: 文字の大きさを枠に合わせて自動で縮める（TextMeshPro の自動サイズ）。最大は元の大きさ、最小は 10。
    ///   改行はさせない（「309/」と「1460」に割れると読めない）。表示の中身は変えない。
    /// </summary>
    [HarmonyPatch(typeof(InventoryGui), "UpdateInventoryWeight")]
    internal static class WeightLabelFit
    {
        internal const float MinSize = 10f;

        [HarmonyPostfix]
        private static void Postfix(InventoryGui __instance)
        {
            TMP_Text t = __instance != null ? __instance.m_weight : null;
            if (t == null || t.enableAutoSizing) return;
            Fit(t);
        }

        /// <summary>一度だけ当てる（元の大きさを最大にして、枠に収まるまで縮める）。</summary>
        internal static void Fit(TMP_Text t)
        {
            float max = t.fontSize > MinSize ? t.fontSize : MinSize;
            t.enableWordWrapping = false;
            t.fontSizeMin = MinSize;
            t.fontSizeMax = max;
            t.enableAutoSizing = true;
        }
    }
}
