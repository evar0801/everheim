using System;
using BepInEx.Configuration;
using UnityEngine;

namespace Everheim.MagicUI
{
    /// <summary>
    /// 魔法の画面（2026-11-23・docs/design/magic_system.md の 9・10・11・23・24）。
    ///
    /// 作者の言葉:「ここで必要になるのが、習得した魔法を一覧で見れるUIとマウスホイール型のスロットでドラッグアンドドロップでセット出来る仕組み。
    ///   …UIの見た目はDADの魔法ページが多分僕のスクリーンショットフォルダにあるだろうから参考にして。そして、バニラの色んな入力が出来るホイールを出すやつあったよね？あれを流用しよう。
    ///   …サイズがデカいので画面を3×3にして中央のマスに収まるぐらい。初期キーはQキーで、もともとeverheimとバニラで入ってあるキーをどかしてほしい。
    ///   Qキーを押している間は展開され続け、話したときに置いてあるカーソルの位置の魔法をセットするという形ですね。」
    ///  「習得した魔法をドラッグアンドドロップでセットするページは作らないといけないね。バニラのエモートを使えたりするホイールを画面の9分の一のサイズに収めてセットすることまで可能にしなければいけないけど、パーツはある。」
    ///
    /// ① 呪文帳（SpellBookWindow.cs）: MagicRevamp の呪文帳を使うと開く。「習得」のページ＝習得した魔法の一覧、「ホイール」のページ＝一覧からホイールの枠へドラッグ＆ドロップ。
    /// ② ホイール（MagicWheelHud.cs）: Q を押している間、画面の中央の 1/9 にホイールが開き、離したときにカーソルが乗っている魔法を「いま撃つ魔法」にする。
    /// 中身（習得・いま撃つ魔法）は Everheim.Magic.MagicApi が持ち、ここは MagicLink 越しに読むだけ。
    /// </summary>
    public static class MagicUiConfig
    {
        public const string Section = "297_MagicUI";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<KeyCode> WheelKey;
        public static ConfigEntry<KeyCode> BookKey;
        public static ConfigEntry<int> Slots;
        public static ConfigEntry<string> SpellBookItems;
        public static ConfigEntry<float> WheelFraction;
        public static ConfigEntry<float> WheelSensitivity;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "魔法の画面（呪文帳で開く一覧とセットのページ・Q のホイール）。各自の端末で動く。");
            WheelKey = config.Bind(Section, "WheelKey", KeyCode.Q,
                "押している間ホイールを開き、離したときにカーソルが乗っている魔法をいま撃つ魔法にするキー（設定 → キーボードとマウス でも変えられる）。");
            // 2026-11-23 作者「それと、キー1つで開くようにもしておいて。」英字は他の mod と Everheim で全部埋まっていた（G H J＝EpicLoot・K＝技の画面・N＝挑発・B＝モード…）ので、
            // バニラも導入している mod も使っていない F7 にした（推奨で進めた・作者未決裁）。
            BookKey = config.Bind(Section, "BookKey", KeyCode.F7,
                "押すと呪文帳（習得した魔法の一覧とホイールのページ）を開くキー。もう一度押すと閉じる。呪文帳を持っていなくても開く。None で使わない。");
            Slots = config.Bind(Section, "Slots", 8,
                "ホイールの枠の数（4〜12）。");
            SpellBookItems = config.Bind(Section, "SpellBookItems", "BMR_SpellBook",
                "使うと魔法の一覧を開く品の prefab 名（カンマ区切り）。袋としては開かない（設計 23）。");
            WheelFraction = config.Bind(Section, "WheelFraction", 1f / 3f,
                "ホイールの大きさ（画面の縦と横の短い方に対する割合）。1/3 で画面を3×3に割った中央のマスに収まる。");
            WheelSensitivity = config.Bind(Section, "WheelSensitivity", 1f,
                "ホイールを開いている間のマウスの動きに掛ける倍率（カーソルが動く速さ）。");
        }

        internal static bool On => Enabled == null || Enabled.Value;
    }
}
