using System.Collections.Generic;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 蓋の部屋（end cap）が1つも合わない出口で、ダンジョンの生成が例外で落ちるのを止める（2026-11-27）。
    ///
    /// 作者の言葉:「これまじでなに 急にラグくなってこの画面いったら再起必須だから直して」
    ///
    /// 根（段B・assembly_valheim を ilspycmd で読んだ／段A・`専用サーバーのログ`）:
    ///   16:35:45〜16:50:53 に、専用サーバーがヒルディルの平地の砦（DG_Hildir_PlainsFortress・同じ種）を 279 回作り直し、
    ///   毎回 ArgumentOutOfRangeException で落ちていた（ZoneSystem.CreateGhostZones → SpawnLocation → DungeonGenerator.Generate）。
    ///   ゾーンが作れないので、近くに人が居る間は毎コマ作り直す（1回 約1.5秒）＝サーバーの本線がほぼ止まり、友人の端末が急にラグった。
    ///   バニラの PlaceEndCaps は m_alternativeFunctionality の生成器で、出口に合う蓋の部屋を FindEndCaps で m_tempRooms に集め、
    ///   GetWeightedRoom(m_tempRooms) を5回引く。GetWeightedRoom は一覧が空だと最後の `return m_tempRooms[0];` に落ちる＝空の一覧の [0]。
    ///   Everheim は 43_DungeonScale で砦の部屋を 3 倍（To place:1536）・箱を 2 倍にしているので、バニラでは残らない種類の出口（蓋の無い種類）が
    ///   最後まで開いたまま残り、そこで落ちる（ログでは落ちる直前の行が毎回 PlaceEndCaps の中の行＝「Cyclic detected …」「cyclic detected and door types match」）。
    ///
    /// 直し: 空の一覧からは選ばず null を返し、null の部屋を置こうとしたら「置けなかった」にする。
    ///   その後はバニラの続き（ほかの候補を試し、だめなら「Failed to place end cap」を出して次の出口へ）。
    ///   開いたままの出口が1つ残るだけで、生成は最後まで通る。
    /// </summary>
    internal static class DungeonEndCapGuard
    {
        /// <summary>false で直す前の動き（値の試験の負の対照に使う）。</summary>
        internal static bool Enabled = true;

        /// <summary>この起動で、空の一覧から選ぶのを止めた回数。</summary>
        internal static int Skipped;

        /// <summary>重みつきで選ぶ一覧（数）から選ばずに null を返すか。</summary>
        internal static bool SkipPick(int count) => Enabled && count <= 0;

        /// <summary>部屋を置く前に「置けなかった」で返すか（部屋が無い）。</summary>
        internal static bool SkipPlace(bool roomIsNull) => Enabled && roomIsNull;
    }

    [HarmonyPatch(typeof(DungeonGenerator), "GetWeightedRoom")]
    internal static class DungeonEndCapGuard_GetWeightedRoom
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(List<DungeonDB.RoomData> rooms, ref DungeonDB.RoomData __result)
        {
            if (!DungeonEndCapGuard.SkipPick(rooms?.Count ?? 0)) return true;
            __result = null;
            DungeonEndCapGuard.Skipped++;
            FirstN.Log("dg_endcap_empty", 5, $"[Everheim/ダンジョン] 合う蓋の部屋が無い出口があった（{DungeonGenerator_Generate_Scale.LastGeneratorName}）。" +
                                             $"例外にせず開いたまま残す（この起動で {DungeonEndCapGuard.Skipped} 回目）");
            return false;
        }
    }

    [HarmonyPatch(typeof(DungeonGenerator), "PlaceRoom",
        new[] { typeof(RoomConnection), typeof(DungeonDB.RoomData), typeof(ZoneSystem.SpawnMode) })]
    internal static class DungeonEndCapGuard_PlaceRoom
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(DungeonDB.RoomData roomData, ref bool __result)
        {
            if (!DungeonEndCapGuard.SkipPlace(roomData == null)) return true;
            __result = false;
            return false;
        }
    }
}
