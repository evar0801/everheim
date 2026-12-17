using System;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// 魔法防御の表示（2026-11-27）。
    ///
    /// 作者の言葉:「もはや防御力は絶対の数値じゃないので、インベントリのUIを防御力は従来通り黄色の数字/魔法防御力はエイトルと同じ色の数字で表記するようにしたい。」
    ///
    /// ── バニラ（ilspycmd で読んだ）── InventoryGui.UpdateCharacterStats(Player) が毎回 `m_armor.text = GetBodyArmor().ToString()`（字の色は部品の黄色）。
    ///   説明の窓は ItemDrop.ItemData.GetTooltip(…) の兜・胴・脚・肩の節が `\n$item_armor: &lt;color=orange&gt;N&lt;/color&gt;` を書く。
    /// ── ここでやること ──
    ///   防御の字を「防御/魔法防御」にし、魔法防御の数だけエイトルのゲージの色にする（色はゲームの Hud のエイトルのバーの実物から読む）。
    ///   魔法の服の説明の窓に、防御の行のすぐ下へ「魔法防御: N」を足す。
    /// </summary>
    internal static class MagicDefenseUi
    {
        private static readonly Color EitrFallback = new Color(0.72f, 0.56f, 1f);
        private static Color? _eitr;

        internal static bool Ja()
        {
            try { return Localization.instance != null && Localization.instance.GetSelectedLanguage() == "Japanese"; } catch { return true; }
        }

        internal static string Label() => Ja() ? "魔法防御" : "Magic armor";

        /// <summary>エイトルのゲージの色（Hud.m_eitrBarFast の m_bar の Image）。Hud が無ければ薄い紫で、そのときは覚えない。</summary>
        internal static Color EitrColor()
        {
            if (_eitr.HasValue) return _eitr.Value;
            try
            {
                Hud hud = Hud.instance;
                if (hud == null || hud.m_eitrBarFast == null) return EitrFallback;
                RectTransform bar = Traverse.Create(hud.m_eitrBarFast).Field("m_bar").GetValue<RectTransform>();
                Image img = bar != null ? bar.GetComponent<Image>() : hud.m_eitrBarFast.GetComponentInChildren<Image>(true);
                if (img == null) return EitrFallback;
                Color c = img.color; c.a = 1f;
                _eitr = c;
                Plugin.Log.LogInfo($"{MagicDefense.Tag} EITR_COLOR #{ColorUtility.ToHtmlStringRGB(c)}");
                return c;
            }
            catch (Exception e) { FirstN.Log("mdf.eitr", 3, MagicDefense.Tag + " エイトルの色を読めなかった: " + e.Message); return EitrFallback; }
        }

        internal static string EitrHex() => ColorUtility.ToHtmlStringRGB(EitrColor());

        internal static string Num(float v) => v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

        private const string Mark = "/<color=#";

        /// <summary>防御の字に魔法防御を足す（前に足した分は外してから。何度呼んでも1つ）。</summary>
        public static string ArmorText(string current, float mdef, string hex)
        {
            string s = current ?? "";
            int i = s.IndexOf(Mark, StringComparison.Ordinal);
            if (i >= 0) s = s.Substring(0, i);
            return s + Mark + hex + ">" + Num(mdef) + "</color>";
        }

        /// <summary>説明の窓の防御の行のすぐ下に、魔法防御の行を入れる（防御の行が無ければ末尾）。</summary>
        public static string InsertTooltipLine(string tip, float mdef, string hex)
        {
            string line = "\n" + Label() + ": <color=#" + hex + ">" + Num(mdef) + "</color>";
            if (tip.Contains(line)) return tip;
            int a = tip.IndexOf("$item_armor", StringComparison.Ordinal);
            if (a < 0) return tip + line;
            int nl = tip.IndexOf('\n', a);
            return nl < 0 ? tip + line : tip.Insert(nl, line);
        }

        /// <summary>持ち物の画面の防御の字（UpdateCharacterStats の後）。ui_lab からも呼ぶ。</summary>
        internal static void ApplyArmorText(InventoryGui gui, Player player)
        {
            if (gui == null || gui.m_armor == null || player == null || !MagicDefenseConfig.On()) return;
            TMP_Text t = gui.m_armor;
            t.richText = true;
            t.enableWordWrapping = false;
            t.overflowMode = TextOverflowModes.Overflow;
            t.text = ArmorText(t.text, MagicDefense.Of(player), EitrHex());
        }

        /// <summary>ui_lab: 持ち物の画面に、防御 26・魔法防御 12 の見本を入れて撮る。</summary>
        public static readonly string UiLabTitle = "防御と魔法防御（持ち物）";
        public static readonly string UiLabHost = "inventory";
        public static Component UiLabPreview(InventoryGui gui, Player player, float armor = 26f, float mdef = 12f)
        {
            if (gui == null || gui.m_armor == null) return gui;
            gui.m_armor.text = armor.ToString();
            gui.m_armor.richText = true;
            gui.m_armor.enableWordWrapping = false;
            gui.m_armor.overflowMode = TextOverflowModes.Overflow;
            gui.m_armor.text = ArmorText(gui.m_armor.text, mdef, EitrHex());
            return gui;
        }
    }

    [HarmonyPatch(typeof(InventoryGui), "UpdateCharacterStats")]
    internal static class MagicDefenseUi_InventoryStats
    {
        [HarmonyPriority(Priority.Low)]
        private static void Postfix(InventoryGui __instance, Player player)
        {
            try { MagicDefenseUi.ApplyArmorText(__instance, player); }
            catch (Exception e) { FirstN.Log("mdf.inv", 3, MagicDefense.Tag + " 持ち物の防御の字で落ちた: " + e.Message); }
        }
    }
}
