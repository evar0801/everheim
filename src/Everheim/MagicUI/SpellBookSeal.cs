using System.Collections.Generic;

namespace Everheim.MagicUI
{
    /// <summary>
    /// 呪文帳で封印の量を決める区画は、2026-11-30 にやめた（封印は召喚の詠唱で決まる・Magic/SummonCast.cs。作者「わざわざ設定する手間が省ける」）。
    /// SpellBookWindow が呼ぶ口だけ残す（いつも空）。
    /// </summary>
    public static partial class SpellBookWindow
    {
        private static List<MagicEntry> SealTargets(Player p, string[] slots, List<MagicEntry> learned) => new List<MagicEntry>();
        internal static float SealBlockHeight(int rows) => 0f;
        private static void BuildSealBlock(Player p, List<MagicEntry> rows, float x, float y, float w) { }
    }
}
