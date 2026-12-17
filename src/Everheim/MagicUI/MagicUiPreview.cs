using System;
using UnityEngine;

namespace Everheim.MagicUI
{
    /// <summary>
    /// 魔法の画面を、ゲームを起動せずに描くための入口（2026-11-23・tools/ui_lab から呼ぶ）。
    /// 見本のデータ（MagicSample）で描くので、Player・Hud・InventoryGui・Localization が無くても落ちない。日本語に固定する。
    /// </summary>
    public static class MagicUiPreview
    {
        /// <summary>
        /// parent（1920×1080 の ScreenSpace の Canvas の下を想定）に画面を1つ作る。
        /// screen: "book"（呪文帳の習得の頁）・"set"（ホイールにセットする頁）・"wheel"（Q のホイール・左の右上の枠にカーソル）・
        ///   "wheel_clear"（Q のホイール・右のホイールを操作して真ん中の解除に乗せた形）・"wheel_single"（DaD 式が off のときの1つだけのホイール・真ん中の解除）。
        /// </summary>
        public static GameObject Draw(RectTransform parent, string screen)
        {
            MagicLink.UseSample = true;
            MagicUiKit.ForceJa = true;
            string s = (screen ?? "").ToLowerInvariant();
            MagicSides.SampleRightOn = s != "wheel_single";
            SampleWheel();
            switch (s)
            {
                case "set": return SpellBookWindow.BuildPreview(parent, SpellBookWindow.PageSet, null);
                case "wheel": return MagicWheelHud.BuildPreview(parent, MagicSides.Left, new Vector2(0f, -0.7f), false);
                case "wheel_clear": return MagicWheelHud.BuildPreview(parent, MagicSides.Right, Vector2.zero, true);
                case "wheel_single": return MagicWheelHud.BuildPreview(parent, MagicSides.Left, Vector2.zero, true);
                case "path": return SpellBookWindow.BuildPreview(parent, SpellBookWindow.PagePath, null);
                default: return SpellBookWindow.BuildPreview(parent, SpellBookWindow.PageList, "s_sum_troll");
            }
        }

        // tools/ui_lab（画面を起動せずに見る道具）は Everheim.MagicUI の型の静的な UiLabPreview を1画面として拾う。
        internal const string Host = "canvas";

        /// <summary>見本の枠（左右とも8つのうちいくつかは空）。</summary>
        private static void SampleWheel()
        {
            string[] pickL = { "s_fire_bolt", "s_frost_lance", "s_light_chain", "s_sum_skel", "s_sum_troll", null, "s_heal", null };   // 召喚を2つはめて封印の区画も描く（2026-11-24）
            string[] pickR = { "s_heal_ring", "s_frost_shard", null, "s_poison_cloud", "s_spirit_bolt", null, "s_fire_ball", null };   // 右クリック（2026-11-27）
            MagicSample.Active = "s_fire_bolt";
            MagicSample.Active2 = "s_heal_ring";
            foreach (int side in new[] { MagicSides.Left, MagicSides.Right })
            {
                string[] pick = side == MagicSides.Left ? pickL : pickR;
                var s = new string[MagicWheelStore.Count];
                Array.Copy(pick, s, Math.Min(s.Length, pick.Length));
                MagicWheelStore.Set(null, side, s);
                if (Player.m_localPlayer != null) MagicWheelStore.Set(Player.m_localPlayer, side, s);   // ui_lab は見本のプレイヤーを置くので、そちらにも（枠が空で描かれていた・2026-11-24）
            }
        }

        /// <summary>試験: 見本の枠で「右上で離す」と SetActive に渡る id を返す（ログにも出る）。</summary>
        public static string ReleaseTest(Vector2 cur)
        {
            MagicLink.UseSample = true;
            SampleWheel();
            return MagicWheelHud.ReleaseAt(null, cur);
        }
    }

    /// <summary>tools/ui_lab の画面: 呪文帳のホイールの頁。</summary>
    public static class MagicSetPage
    {
        public static readonly string UiLabTitle = "呪文帳（ホイールの頁）";
        public static readonly string UiLabHost = MagicUiPreview.Host;
        public static GameObject UiLabPreview(RectTransform host) => MagicUiPreview.Draw(host, "set");
    }

    /// <summary>tools/ui_lab の画面: Q のホイール（右のホイールを操作し、真ん中の解除に乗せた形）。</summary>
    public static class MagicWheelClear
    {
        public static readonly string UiLabTitle = "Q のホイール（右・解除）";
        public static readonly string UiLabHost = MagicUiPreview.Host;
        public static GameObject UiLabPreview(RectTransform host) => MagicUiPreview.Draw(host, "wheel_clear");
    }

    /// <summary>tools/ui_lab の画面: Q のホイール（DaD 式が off＝1つだけ・真ん中の解除に乗せた形）。</summary>
    public static class MagicWheelSingle
    {
        public static readonly string UiLabTitle = "Q のホイール（1つ・解除）";
        public static readonly string UiLabHost = MagicUiPreview.Host;
        public static GameObject UiLabPreview(RectTransform host) => MagicUiPreview.Draw(host, "wheel_single");
    }

    /// <summary>tools/ui_lab の画面: 呪文帳の導線の頁。</summary>
    public static class MagicPathPage
    {
        public static readonly string UiLabTitle = "呪文帳（導線の頁）";
        public static readonly string UiLabHost = MagicUiPreview.Host;
        public static GameObject UiLabPreview(RectTransform host) => MagicUiPreview.Draw(host, "path");
    }
}
