using System;
using System.Collections.Generic;

namespace Everheim
{
    /// <summary>
    /// EpicLoot の設定画面のツールチップの本文（英語 → 日本語）（2026-11-14）。
    /// 作者の言葉:「ツールチップの説明文も日本語にして」
    /// 英語は EpicLoot 0.12 の実物から引いた: 設定の説明は randyknapp.mods.epicloot.cfg の ## の行（末尾の [Synced with Server] は外す）、
    /// それ以外は逆コンパイルした EpicLoot.QuickConfig の文字列。変数の入る説明は EpicLootJa.cs の TipPatterns が持つ。
    /// 言葉は jp-EpicLoot_Japanese のアイテムの訳（付呪・破片石・ルーン石・付呪机・精錬・討伐・伝説級…）に揃えた。
    /// </summary>
    internal static class EpicLootJaTips
    {
        internal static readonly Dictionary<string, string> Dict = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // 公開版では空（他の mod の英文を鍵に持つ訳の表のため外した。README の「公開版で外したもの」）
        };
    }
}
