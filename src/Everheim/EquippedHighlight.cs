using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// 持ち物の中で、装備している品のマスを目立たせる（2026-11-18）。
    ///
    /// 友人（友人C）の言葉（作者が Discord から貼った）:「剣や盾を装備しているときのインベントリの枠？がわかりづらい」
    /// 作者の言葉:「盾の装備枠はいらないかも」（装備専用の欄は作らない）
    ///
    /// バニラは装備中のマスで InventoryElement.m_equiped（画像）を出すだけで、色が淡くて見分けにくい。
    /// その画像の色を設定の色に塗り替える。画面に文字は足さない（色だけで分かる形）。
    /// </summary>
    internal static class EquippedHighlightConfig
    {
        public const string Section = "120_EquippedHighlight";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Color;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true, "持ち物の中で装備している品のマスを、下の色で目立たせる。各自の端末で効く。");
            Color = config.Bind(Section, "Color", "FFA21FE6",
                "装備中のマスの印の色（RRGGBBAA の16進）。既定は Valheim の画面に合わせた濃い橙。");
        }

        private static string _parsedFrom;
        private static UnityEngine.Color _color = new UnityEngine.Color(1f, 0.635f, 0.12f, 0.9f);

        public static UnityEngine.Color Get()
        {
            string s = Color?.Value ?? "";
            if (s == _parsedFrom) return _color;
            _parsedFrom = s;
            if (ColorUtility.TryParseHtmlString("#" + s.Trim().TrimStart('#'), out UnityEngine.Color c)) _color = c;
            return _color;
        }
    }

    [HarmonyPatch(typeof(InventoryGrid), "UpdateGui")]
    internal static class EquippedHighlight_UpdateGui
    {
        private static readonly AccessTools.FieldRef<InventoryGrid, List<InventoryElement>> Elements =
            AccessTools.FieldRefAccess<InventoryGrid, List<InventoryElement>>("m_elements");

        private static void Postfix(InventoryGrid __instance)
        {
            try
            {
                if (EquippedHighlightConfig.Enabled == null || !EquippedHighlightConfig.Enabled.Value) return;
                List<InventoryElement> list = Elements(__instance);
                if (list == null) return;
                UnityEngine.Color c = EquippedHighlightConfig.Get();
                foreach (InventoryElement e in list)
                {
                    Image img = e != null ? e.m_equiped : null;
                    if (img != null && img.enabled && img.color != c) img.color = c;
                }
            }
            catch (Exception ex) { FirstN.Log("equippedhighlight", 3, $"[EquippedHighlight] 落ちた: {ex.Message}"); }
        }
    }
}
