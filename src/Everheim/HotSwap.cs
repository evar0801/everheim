using System;

namespace Everheim
{
    /// <summary>
    /// ローダー（dev/Everheim.Loader）が入り直しで Everheim を差し替えるときの約束（2026-11-14・docs/design/auto_update_requirements.md）。
    ///
    /// 差し替えでは、古い中身の Harmony のパッチと部品を全部外してから新しい中身を起こし、
    /// 古い中身の静的な値（元の数値の控え・「済み」の印）を新しい方へ引き継ぐ（Everheim.Loader の Carry.cs）。
    /// 引き継ぎは、新しい方が Awake の後も既定のまま（null・0・false・空）のフィールドにだけ入る。
    ///
    /// 🔴 新しく静的な印を足すときの決まり:
    ///   ・バニラのプレハブ・アイテム・レシピ（メニューへ戻っても元に戻らない物）を書き換えた「済み」の印・元の値の控え
    ///       → 何も付けない（引き継がれる。付け忘れると同じ倍率が二重に掛かる）
    ///   ・Harmony のパッチを当てた・コマンドを足した・部品を付けた「済み」の印、リフレクションで引いた手がかりを作った印
    ///       → [NoCarry] を付ける（付けないと、外れたパッチが当たり直らない）。名前が …Patched・…Resolved・Tried・Found・init なら付けなくても見送る
    ///   ・見送られる型（デリゲート・MethodInfo 等）と組で使う印 → [NoCarry]
    /// 漏れは試験で見つける: ローダーの設定 [Test] SwapCycles = 1 で、同じ中身の差し替えの前後の状態を比べる（SwapTest.cs）。
    /// </summary>
    public static class HotSwap
    {
        /// <summary>
        /// 差し替えで外さない Harmony の持ち主。他人の mod の後置きを外して写しに差し替えたもの
        /// （外すと、元の mod の後置きはもう無いので機能ごと消える。古い写しはそのまま働き続ける）。
        /// </summary>
        public static readonly string[] KeepPatchOwners = { "evar.everheim.setcreatorfix" };

        /// <summary>差し替えの直前にローダーが呼ぶ。</summary>
        public static event Action Unloading;

        public static void BeforeUnload()
        {
            try { Unloading?.Invoke(); }
            catch (Exception e) { Plugin.Log?.LogWarning("[Everheim] 差し替えの後始末で例外: " + e.Message); }
        }
    }

    /// <summary>差し替えで、古い中身の値を引き継がない静的フィールドに付ける（HotSwap の注記）。</summary>
    [AttributeUsage(AttributeTargets.Field)]
    internal sealed class NoCarryAttribute : Attribute { }

    /// <summary>差し替えで、新しい方が既定でなくても古い中身の値で上書きする静的フィールドに付ける。</summary>
    [AttributeUsage(AttributeTargets.Field)]
    internal sealed class CarryAttribute : Attribute { }
}
