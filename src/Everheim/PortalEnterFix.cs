using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// XPortal の設定の窓で、名前を入力して Enter を押すと反映されずに閉じる件（節 `275_PortalList` の続き・2026-11-21）。
    ///
    /// 作者の言葉:「xportalmodで、入力してenterキーを押すとその内容が反映されずに閉じてしまうので、反映されるようにしてほしい。」
    ///
    /// ── XPortal 1.x（逆コンパイルで読んだ）──
    ///   窓（PortalConfigurationPanel）を閉じるのは OK・キャンセル・地図の3つのボタンだけ。Enter を扱う処理は無い。
    ///   なので Enter が UI の「決定」としてボタンに届いて閉じていると読む。日本語の入力では、変換を確定する Enter がボタンに届き、
    ///   確定前の文字（入力欄にまだ入っていない）で OK が走るか、キャンセルが走って、名前が変わらない。
    /// ── ここでやること ──
    ///   ① 毎コマ、変換中（Input.compositionString が空でない）かを控える。
    ///   ② Enter と同じコマに OK・キャンセルが押されたとき: 変換中（今か直前のコマ）なら押さなかったことにする（窓は開いたまま・確定だけ）。
    ///      変換中でなければ、キャンセルでも OK として扱う（入力欄の名前を反映して閉じる）。
    ///   ③ 窓が開いていて入力欄で Enter を押し、どのボタンにも届かなかったときも OK を押す。
    /// </summary>
    internal static class PortalEnterFix
    {
        internal const string Tag = "[Everheim/ポータルの名前]";
        internal static Type PanelType;
        private static PropertyInfo _instance;
        private static MethodInfo _ok, _isActive;
        private static int _composingFrame = -10;
        private static int _handledFrame = -10;
        private static bool _self;   // 自分で OK を呼んでいる間（前置きを素通りさせる）

        private static void PressOk(object panel)
        {
            _self = true;
            try { _ok.Invoke(panel, null); }
            finally { _self = false; }
        }

        internal static bool Look()
        {
            if (PanelType != null) return _ok != null;
            PanelType = AccessTools.TypeByName("XPortal.UI.PortalConfigurationPanel");
            if (PanelType == null) return false;
            _instance = AccessTools.Property(PanelType, "Instance");
            _ok = AccessTools.Method(PanelType, "OnOkayButtonClicked");
            _isActive = AccessTools.Method(PanelType, "IsActive");
            return _ok != null;
        }

        private static object Panel() { try { return _instance?.GetValue(null); } catch { return null; } }

        internal static bool EnterDown() => Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter);

        internal static bool Composing()
        {
            try { return !string.IsNullOrEmpty(Input.compositionString) || Time.frameCount - _composingFrame <= 1; }
            catch { return false; }
        }

        /// <summary>XPortal の Update の前に毎コマ呼ぶ。</summary>
        internal static void Tick()
        {
            try
            {
                if (!string.IsNullOrEmpty(Input.compositionString)) _composingFrame = Time.frameCount;
                if (!EnterDown() || _handledFrame == Time.frameCount || !Look()) return;
                object panel = Panel();
                if (panel == null || !(_isActive?.Invoke(panel, null) is bool on) || !on) return;
                if (Composing()) return;
                _handledFrame = Time.frameCount;
                PressOk(panel);
                Plugin.Log.LogInfo($"{Tag} Enter で OK を押した（入力欄の名前を反映）");
            }
            catch (Exception e) { FirstN.Log("portal_enter", 3, $"{Tag} Enter の処理で落ちた: {e.Message}"); }
        }

        /// <summary>OK・キャンセルの前置きから。false なら押さなかったことにする。</summary>
        internal static bool AllowButton(object panel, bool cancel)
        {
            if (_self || !EnterDown()) return true;   // 自分で呼んだ・ふつうにボタンを押した
            if (Composing())
            {
                FirstN.Log("portal_enter_ime", 5, $"{Tag} 変換を確定する Enter が{(cancel ? "キャンセル" : "OK")}に届いたので止めた（窓は開いたまま）");
                return false;
            }
            if (_handledFrame == Time.frameCount) return false;   // このコマはもう OK を押した
            if (!cancel) { _handledFrame = Time.frameCount; return true; }
            _handledFrame = Time.frameCount;
            try { PressOk(panel); } catch (Exception e) { FirstN.Log("portal_enter_ok", 3, $"{Tag} OK を押せなかった: {e.Message}"); return true; }
            Plugin.Log.LogInfo($"{Tag} Enter がキャンセルに届いたので OK にした（入力欄の名前を反映）");
            return false;
        }
    }

    [HarmonyPatch]
    internal static class PortalEnterFix_Update
    {
        private static bool Prepare() => AccessTools.TypeByName("XPortal.XPortal") != null;
        private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("XPortal.XPortal"), "Update");
        private static void Prefix() => PortalEnterFix.Tick();
    }

    [HarmonyPatch]
    internal static class PortalEnterFix_Ok
    {
        private static bool Prepare() => PortalEnterFix.Look();
        private static MethodBase TargetMethod() => AccessTools.Method(PortalEnterFix.PanelType, "OnOkayButtonClicked");
        private static bool Prefix(object __instance) => PortalEnterFix.AllowButton(__instance, false);
    }

    [HarmonyPatch]
    internal static class PortalEnterFix_Cancel
    {
        private static bool Prepare() => PortalEnterFix.Look();
        private static MethodBase TargetMethod() => AccessTools.Method(PortalEnterFix.PanelType, "OnCancelButtonClicked");
        private static bool Prefix(object __instance) => PortalEnterFix.AllowButton(__instance, true);
    }
}
