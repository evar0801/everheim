using System;

namespace Everheim.MagicUI
{
    /// <summary>
    /// 左クリックの魔法と右クリックの魔法（2026-11-27・DaD 式 V-733 の画面）。
    /// 作者の言葉:「魔法UIのところをホイール二個分置くのが理想ですね。」
    ///   「Qキー押すとホイール出てくるじゃん？真ん中がいま空いていると思うのだけど、そこに魔法セットの解除キーを置いておくのはどう？」
    /// 左＝今までの「いま撃つ魔法」（MagicApi の SetActive／GetActive）。右＝DualSpell の右の枠（キャラクターに1つ・杖を持ち替えても同じ）。
    /// 画面（呪文帳のホイールの頁・Q のホイール）はここを通して左右を読み書きする。DualSpell を直に触るのはこのファイルだけ。
    /// </summary>
    public static class MagicSides
    {
        public const int Left = 0, Right = 1;

        /// <summary>試しの描画で右のホイールを出すか（ui_lab の1画面だけ false にする）。</summary>
        internal static bool SampleRightOn = true;

        /// <summary>右のホイールを出すか。DaD 式の設定（[306_DualSpell] Enabled）が on のときだけ。off なら右クリックはいつもガードなので出さない。</summary>
        public static bool RightOn
        {
            get
            {
                if (MagicLink.UseSample) return SampleRightOn;
                try { return DualSpellConfig.Enabled != null && DualSpellConfig.Enabled.Value; }
                catch (Exception) { return false; }
            }
        }

        public static string SideTag(int side) => side == Right ? "R" : "L";

        /// <summary>その側にいまはめている魔法（無ければ null）。</summary>
        public static string GetActive(Player p, int side)
        {
            if (side != Right) return MagicLink.GetActive(p);
            if (!MagicLink.Real) return string.IsNullOrEmpty(MagicSample.Active2) ? null : MagicSample.Active2;
            if (p == null) return null;
            try { string id = DualSpell.Get2(p); return string.IsNullOrEmpty(id) ? null : id; }
            catch (Exception e) { FirstN.Log("mui_side_get", 3, $"{MagicLink.Tag} 右の枠を読めなかった: {e.Message}"); return null; }
        }

        /// <summary>
        /// その側にはめる。null か "" は外す（左は杖に元から付いている魔法に戻る・右は右クリックがガードに戻る）。
        /// 習得していない魔法は、左は窓口が断り、右はここで断る。通ったら true。
        /// </summary>
        public static bool SetActive(Player p, int side, string id)
        {
            bool clear = string.IsNullOrEmpty(id);
            bool ok;
            if (side != Right) ok = MagicLink.SetActive(p, clear ? null : id);
            else if (!MagicLink.Real) { MagicSample.Active2 = clear ? null : id; ok = true; MagicLink.RaiseChanged(); }
            else if (p == null) ok = false;
            else
            {
                try
                {
                    if (!clear && !MagicApi.IsLearned(p, id)) ok = false;
                    else
                    {
                        DualSpell.Set2(p, clear ? "" : id);
                        MagicApi.RaiseChanged();   // HUD の「いま出る魔法」などに知らせる（左を選び直したときと同じ）
                        ok = true;
                    }
                }
                catch (Exception e) { FirstN.Log("mui_side_set", 3, $"{MagicLink.Tag} 右の枠に書けなかった: {e.Message}"); ok = false; }
            }
            string mark = clear ? $"MAGICWHEEL_CLEAR_{SideTag(side)}" : $"MAGICWHEEL_SET_{SideTag(side)}:{id}";
            Plugin.Log?.LogInfo($"{MagicLink.Tag} {mark} {(ok ? "OK" : "REFUSED")}");
            return ok;
        }
    }
}
