using System;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 設定の「OK」でキーの割り当てが保存されない不具合の手当て（2026-11-18 作者「プレイヤー設定をキー設定を変更できないバグが見つかった」）。
    ///
    /// 起きていたこと: Settings.ApplyAndClose の途中で KeyHints.ApplySettings が呼ばれ、その後置きの
    /// Zen.FixVanilla.FixShowDodgeKeyHint（ZenDragon の mod）が KeyHints の子を番号で取りに行って
    /// UnityException「Transform child out of bounds」を投げる。例外が ApplyAndClose を突き抜けるので、
    /// その後ろの保存と画面を閉じる処理まで届かず、変えたキーが残らなかった（OK を押すたびに同じ例外がログに出ていた）。
    ///
    /// 手当て: KeyHints.ApplySettings に Finalizer を付け、例外をここで止める。
    /// Harmony の Finalizer は前置き・本体・後置きの全体を包むので、他人の後置きが投げた例外も受け止められる。
    /// バニラの本体は後置きより先に済んでいるので、失うのは Zen の「回避のキーの案内」の表示の直しだけ。
    /// </summary>
    [HarmonyPatch(typeof(KeyHints), nameof(KeyHints.ApplySettings))]
    internal static class KeyHintsApplyGuard
    {
        private static bool _logged;

        private static Exception Finalizer(Exception __exception)
        {
            if (__exception == null) return null;
            if (!_logged)
            {
                _logged = true;
                Plugin.Log.LogWarning("[Everheim] KeyHints.ApplySettings で他の mod の例外を止めた（設定の保存を最後まで通すため・同じものは2回目から出さない）: "
                    + __exception.GetType().Name + ": " + __exception.Message);
            }
            return null;
        }
    }
}
