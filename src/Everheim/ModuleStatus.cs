using System.Collections.Generic;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// **ログを出していなかったモジュールに、起動時の1行と「最初の数回」の1行を足す**
    /// （敵対レビュー [V-080追記] 指摘1: `TreasureFloor` 3パッチ0ログ / `LootControl` 2/0 / `DungeonEnemies` 2/0）。
    ///
    /// なぜ要るか: `tools/everheim_check.py` は**ログに出ている項目しか検査できない**。
    /// 出していないモジュールは「全部緑なのに壊れている」を作る。
    /// </summary>
    internal static class FirstN
    {
        private static readonly Dictionary<string, int> _count = new Dictionary<string, int>();

        /// <summary>同じキーで最初の n 回だけログに出す（起動ログを埋めないため）。</summary>
        public static void Log(string key, int n, string message)
        {
            int c;
            _count.TryGetValue(key, out c);
            if (c >= n) return;
            _count[key] = c + 1;
            Plugin.Log.LogInfo($"{message}（{c + 1}/{n}）");
        }

        /// <summary>数え直す（通し試験の台本の頭だけ。1回の起動で場面を続けて回すと、前の場面が回数を使い切って印が出なかった・2026-11-27）。</summary>
        public static int ResetAll()
        {
            int n = _count.Count;
            _count.Clear();
            return n;
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_ModuleStatus
    {
        private static void Postfix()
        {
            // 41_Loot
            if (LootControlConfig.Enabled != null)
                Plugin.Log.LogInfo(
                    $"[Everheim] 41_Loot 有効={LootControlConfig.Enabled.Value && !Plugin.CllcPresent} " +
                    $"星ごと+{LootControlConfig.AdditionalLootPerStarCreature.Value:0.##}（ボス+{LootControlConfig.AdditionalLootPerStarBoss.Value:0.##}） " +
                    $"倍率 通常x{LootControlConfig.CreatureLootMultiplier.Value:0.##} ボスx{LootControlConfig.BossLootMultiplier.Value:0.##} " +
                    $"受動x{LootControlConfig.PassiveCreatureLootMultiplier.Value:0.##}" +
                    (Plugin.CllcPresent ? "（🔴 CLLC 同居のため黙っている）" : ""));

            // 42_TreasureFloor
            if (TreasureFloorConfig.Enabled != null)
                Plugin.Log.LogInfo(
                    $"[Everheim] 42_TreasureFloor 有効={TreasureFloorConfig.Enabled.Value} " +
                    $"種類の下限={TreasureFloorConfig.MinDropKinds.Value} 確率の下限={TreasureFloorConfig.MinDropChance.Value:0.##} " +
                    $"目玉の重みx{TreasureFloorConfig.TargetWeightMultiplier.Value:0.##} " +
                    $"宝箱={TreasureFloorConfig.ApplyToChests.Value} 鉱脈={TreasureFloorConfig.ApplyToMineRocks.Value}");

            // 44_DungeonEnemies
            if (DungeonEnemiesConfig.Enabled != null)
                Plugin.Log.LogInfo(
                    $"[Everheim] 44_DungeonEnemies 有効={DungeonEnemiesConfig.Enabled.Value} " +
                    $"最低星={DungeonEnemiesConfig.MinStars.Value} 拠点にも={DungeonEnemiesConfig.ApplyToCamps.Value}");
        }
    }
}
