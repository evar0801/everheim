using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 行き止まりを減らし、先へ進める道を増やす（2026-11-23 task2・設定は 297_DeepDungeon の Paths*）。
    ///
    /// 作者の言葉:「task2.ダンジョンの行き止まりが多くて引き返す回数が多い。もっと道を進めるようにして。」
    ///
    /// バニラの並べ方（assembly_valheim 1.0 を ilspycmd で読んだ・DungeonGenerator）:
    ///   PlaceRooms が「開いている出口」を無作為に1つ選び（GetOpenConnection）、合う部屋を無作為に選んで置く（GetRandomRoom / GetRandomWeightedRoom）。
    ///   部屋を置き終えたとき開いたまま残った出口は、PlaceEndCaps が全部「行き止まりの蓋」で塞ぐ（向かい合った2つだけは輪としてつなぐ）。
    ///   ⇒ 行き止まりの数 ≒ 最後に残った開いた出口の数 ＋ 出口が1つしかない部屋の数。
    ///      出口3つ以上の部屋（十字路・広間）を置くたびに開いた出口が増え、その多くが最後に蓋になる。
    ///
    /// ここでやること（部屋を選んだ直後の後置き・サーバー＝生成する端末だけで効く）:
    ///   ・開いた出口が PathsMaxOpen 以上 → 出口2つ（入る口と出る口）の部屋だけから選び直す＝今ある道を伸ばす。
    ///   ・開いた出口が PathsMinOpen 以下 → 出口3つ以上の部屋から選び直す＝道が尽きて部屋が少なくなるのを防ぐ。
    ///   ・それ以外で出口1つの部屋が出たら、PathsOneDoorKeep の確率だけ残し、残りは出口2つ以上から選び直す。
    ///   ・🆕 枝分かれ型（PathsBranchWords・既定 DG_ForestCrypt・2026-12-06）: 出口2つの部屋へは寄せない。出口1つの部屋は必ず選び直す（2つ以上へ）。
    ///     開いた出口が PathsBranchMinOpen 以下なら出口3つ以上へ。黒い森の墓所は出口2つの部屋が曲がり角と階段なので、上の「道を伸ばす」が
    ///     通路をくねらせて自分の部屋にぶつけ、深層の層が狙いの 1/4〜2/3 で止まっていた（生成の通しテスト tools/dungeon_gen.py・空の上の層 4/4 で狙いに届いた形）。
    ///   選び直すのは、バニラがその出口に合うと絞った候補（m_tempRooms）の中だけ。重みもバニラと同じに使う。
    ///   乱数はバニラと同じ UnityEngine.Random（種で決まる）なので、同じ種なら同じ形になる。
    ///
    /// 🔴 新しく生成する（深層は日ごとに作り直す）ダンジョンから効く。今ある部屋は変わらない。
    /// </summary>
    internal static class DungeonPaths
    {
        internal const string Tag = "[Everheim/深層・道]";
        // 🔴 m_openConnections・m_tempRooms はバニラで static の欄（assembly_valheim_1.0.txt: Private, Static）。
        //   インスタンス用の FieldRefAccess で取ると型の初期化で落ちる（2026-11-24 のまとめての E2E で TypeInitializationException）
        private static readonly System.Reflection.FieldInfo FiOpen = AccessTools.Field(typeof(DungeonGenerator), "m_openConnections");
        private static readonly System.Reflection.FieldInfo FiTemp = AccessTools.Field(typeof(DungeonGenerator), "m_tempRooms");
        private static List<RoomConnection> FOpen(DungeonGenerator dg) => FiOpen?.GetValue(FiOpen.IsStatic ? null : dg) as List<RoomConnection>;
        private static List<DungeonDB.RoomData> FTemp(DungeonGenerator dg) => FiTemp?.GetValue(FiTemp.IsStatic ? null : dg) as List<DungeonDB.RoomData>;
        private static readonly Dictionary<Room, int> DoorCache = new Dictionary<Room, int>();
        private static readonly List<DungeonDB.RoomData> Pool = new List<DungeonDB.RoomData>();

        /// <summary>検証用: 置き換えた回数（続けて・枝・出口1つを避けた）。</summary>
        internal static int Continued, Branched, OneDoorAvoided;
        /// <summary>検証で前→後を比べるため、一時的に切る（null なら設定どおり）。</summary>
        internal static bool? Force;

        /// <summary>道の直しの型。Straight＝道を伸ばす（沈んだ墓）・Branch＝枝分かれ（黒い森の墓所）。</summary>
        internal enum Mode { Off, Straight, Branch }

        internal static bool On(DungeonGenerator dg) => ModeOf(dg) != Mode.Off;

        internal static Mode ModeOf(DungeonGenerator dg)
        {
            bool on = Force ?? (DeepDungeonConfig.PathsEnabled != null && DeepDungeonConfig.PathsEnabled.Value);
            if (!on || dg == null) return Mode.Off;
            return ModeFor(Utils.GetPrefabName(dg.gameObject), DeepDungeonConfig.PathsWords.Value, DeepDungeonConfig.PathsBranchWords.Value);
        }

        /// <summary>名前から型を決める。枝分かれの語が先（Crypt と ForestCrypt の両方に当たれば枝分かれ）。offline_check の DungeonLogic が試す。</summary>
        internal static Mode ModeFor(string prefabName, string straightWords, string branchWords)
        {
            if (Matches(prefabName, branchWords)) return Mode.Branch;
            if (Matches(prefabName, straightWords)) return Mode.Straight;
            return Mode.Off;
        }

        /// <summary>
        /// 選び直すか、選び直すなら出口の数の範囲 [lo, hi]。rand はバニラと同じ乱数（Straight で、前と同じ所でだけ引く＝同じ種なら同じ形）。
        /// offline_check の DungeonLogic が表と突き合わせる。
        /// </summary>
        internal static bool Want(Mode mode, int nOpen, int doors, Func<float> rand, int maxOpen, int minOpen, float continueChance, float oneDoorKeep,
                                  int branchMinOpen, out int lo, out int hi)
        {
            lo = hi = 0;
            if (mode == Mode.Branch)
            {
                if (nOpen <= branchMinOpen) { if (doors >= 3) return false; lo = 3; hi = 99; return true; }
                if (doors != 1) return false;
                lo = 2; hi = 99; return true;
            }
            if (mode != Mode.Straight) return false;
            if (nOpen >= maxOpen) { if (doors == 2 || rand() >= continueChance) return false; lo = 2; hi = 2; return true; }
            if (nOpen <= minOpen) { if (doors >= 3) return false; lo = 3; hi = 99; return true; }
            if (doors != 1) return false;
            if (rand() < oneDoorKeep) return false;
            lo = 2; hi = 99; return true;
        }

        /// <summary>生成器の名前が、対象の語（カンマ区切り・部分一致・大文字小文字を見ない）のどれかを含むか。offline_check の DungeonLogic が試す。</summary>
        internal static bool Matches(string prefabName, string words)
        {
            if (string.IsNullOrEmpty(prefabName)) return false;
            foreach (string w in (words ?? "").Split(','))
            {
                string t = w.Trim();
                if (t.Length > 0 && prefabName.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        /// <summary>部屋の出口の数（入ってきた口も数える）。</summary>
        internal static int Doors(Room r)
        {
            if (r == null) return 0;
            if (DoorCache.TryGetValue(r, out int n)) return n;
            RoomConnection[] cs = r.GetConnections();
            n = cs != null ? cs.Length : 0;
            DoorCache[r] = n;
            return n;
        }

        internal static int Doors(DungeonDB.RoomData d)
        {
            try { return d != null && d.RoomInPrefab != null ? Doors(d.RoomInPrefab) : 0; }
            catch (Exception) { return 0; }
        }

        private static RoomConnection _conn;
        private static int _try;

        internal static void Adjust(DungeonGenerator dg, RoomConnection conn, bool weighted, ref DungeonDB.RoomData result)
        {
            if (result == null) return;
            Mode mode = ModeOf(dg);
            if (mode == Mode.Off) return;
            // 🔴 バニラの PlaceOneRoom は1つの出口に10回まで部屋を試し、置けなければその回を捨てる（PlaceRooms は回数 m_maxRooms で止まる）。
            //   10回とも細い通路に絞ると、ぶつかって置けない回が続き、部屋が 1/3 に減った（2026-11-24 の E2E・部屋 167 → 57）。
            //   選び直すのは1つの出口の最初の PathsTries 回だけにし、残りはバニラの選び方に任せる。
            if (conn != _conn) { _conn = conn; _try = 0; } else _try++;
            if (_try >= DeepDungeonConfig.PathsTries.Value) return;
            List<RoomConnection> open = FOpen(dg);
            List<DungeonDB.RoomData> temp = FTemp(dg);
            if (open == null || temp == null || temp.Count < 2) return;
            int doors = Doors(result);
            int nOpen = open.Count;
            // 選び直す範囲（出口の数）
            if (!Want(mode, nOpen, doors, () => UnityEngine.Random.value,
                      DeepDungeonConfig.PathsMaxOpen.Value, DeepDungeonConfig.PathsMinOpen.Value,
                      DeepDungeonConfig.PathsContinueChance.Value, DeepDungeonConfig.PathsOneDoorKeep.Value,
                      DeepDungeonConfig.PathsBranchMinOpen.Value, out int lo, out int hi)) return;

            Pool.Clear();
            foreach (DungeonDB.RoomData d in temp)
            {
                int k = Doors(d);
                if (k >= lo && k <= hi) Pool.Add(d);
            }
            if (Pool.Count == 0)
            {
                // 枝が欲しいのに無い → 出口2つでもよい（出口1つよりまし）
                if (lo == 3) foreach (DungeonDB.RoomData d in temp) if (Doors(d) == 2) Pool.Add(d);
                if (Pool.Count == 0) return;
            }
            DungeonDB.RoomData pick = weighted ? Weighted(Pool) : Pool[UnityEngine.Random.Range(0, Pool.Count)];
            if (pick == null) return;
            if (lo == 2 && hi == 2) Continued++;
            else if (lo == 3) Branched++;
            else OneDoorAvoided++;
            result = pick;
        }

        private static DungeonDB.RoomData Weighted(List<DungeonDB.RoomData> rooms)
        {
            float sum = 0f;
            foreach (DungeonDB.RoomData r in rooms) sum += r.RoomInPrefab.m_weight;
            float x = UnityEngine.Random.Range(0f, sum), acc = 0f;
            foreach (DungeonDB.RoomData r in rooms)
            {
                acc += r.RoomInPrefab.m_weight;
                if (x <= acc) return r;
            }
            return rooms[0];
        }

        /// <summary>置き終えた生成器の行き止まりを数える。蓋＝行き止まりの蓋の部屋、一つ口＝出口1つの部屋（入口の部屋を除く）、体＝蓋でない部屋。</summary>
        internal static (int body, int caps, int oneDoor) Count(DungeonGenerator dg)
        {
            int body = 0, caps = 0, one = 0;
            if (dg == null) return (0, 0, 0);
            foreach (Room r in dg.GetComponentsInChildren<Room>())
            {
                if (r == null) continue;
                if (r.m_endCap) { caps++; continue; }
                body++;
                if (!r.m_entrance && r.GetConnections() != null && r.GetConnections().Length == 1) one++;
            }
            return (body, caps, one);
        }
    }

    [HarmonyPatch(typeof(DungeonGenerator), "GetRandomRoom", new[] { typeof(RoomConnection) })]
    public static class DungeonPaths_GetRandomRoom
    {
        private static void Postfix(DungeonGenerator __instance, RoomConnection connection, ref DungeonDB.RoomData __result)
        {
            try { DungeonPaths.Adjust(__instance, connection, false, ref __result); }
            catch (Exception e) { FirstN.Log("ddPathsEx", 3, $"{DungeonPaths.Tag} 部屋の選び直しで例外（バニラの選んだ部屋のまま）: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(DungeonGenerator), "GetRandomWeightedRoom", new[] { typeof(RoomConnection) })]   // 重ねの bool perimeterRoom（野営地の格子・外周）は出口を伸ばさないので当てない
    public static class DungeonPaths_GetRandomWeightedRoom
    {
        private static void Postfix(DungeonGenerator __instance, RoomConnection connection, ref DungeonDB.RoomData __result)
        {
            try { DungeonPaths.Adjust(__instance, connection, true, ref __result); }
            catch (Exception e) { FirstN.Log("ddPathsEx", 3, $"{DungeonPaths.Tag} 部屋の選び直しで例外（バニラの選んだ部屋のまま）: {e.Message}"); }
        }
    }

    /// <summary>
    /// 道の直しが効く生成の間だけ、試しの回数（m_maxRooms）を PathsIterBoost 倍にする（2026-11-24・7回目の E2E で部屋 132→93）。
    /// バニラの PlaceRooms は「for i &lt; m_maxRooms { PlaceOneRoom; 必須の部屋がそろい m_minRooms を超えたら打ち切り }」（IL で確かめた）。
    /// 細い通路を外へ伸ばすと、ぶつかって置けない回（PlaceOneRoom が false）が増え、同じ回数では置ける部屋が減る。
    /// 打ち切りの線（m_minRooms）は触らないので、部屋の数の上限は増えない＝失った回数を返すだけ。置けた・置けなかった回数をログに出す。
    /// </summary>
    [HarmonyPatch(typeof(DungeonGenerator), "PlaceRooms")]
    public static class DungeonPaths_PlaceRooms
    {
        internal static int Placed, Failed, Iter, NoOpen;
        private static int _saved = -1;

        private static void Prefix(DungeonGenerator __instance)
        {
            Placed = Failed = NoOpen = 0; Iter = __instance.m_maxRooms; _saved = -1;
            if (!DungeonPaths.On(__instance)) return;
            float k = DeepDungeonConfig.PathsIterBoost != null ? DeepDungeonConfig.PathsIterBoost.Value : 1f;
            if (k <= 1.001f) return;
            _saved = __instance.m_maxRooms;
            __instance.m_maxRooms = Mathf.CeilToInt(__instance.m_maxRooms * k);
            Iter = __instance.m_maxRooms;
        }

        private static Exception Finalizer(DungeonGenerator __instance, Exception __exception)
        {
            if (_saved >= 0 && __instance != null) __instance.m_maxRooms = _saved;
            if (__instance != null)
                FirstN.Log("ddPathsIter", 12, $"{DungeonPaths.Tag} {__instance.name}: 試し {Iter} 回{(_saved >= 0 ? $"（{_saved} から {DeepDungeonConfig.PathsIterBoost.Value:0.##} 倍）" : "")}・置けた {Placed}・置けなかった {Failed}（出口が尽きて試せなかった {NoOpen}・終わりに残った出口 {DungeonGrow.Open()?.Count ?? -1}）・道の直し {DungeonPaths.ModeOf(__instance) switch { DungeonPaths.Mode.Straight => "道を伸ばす", DungeonPaths.Mode.Branch => "枝分かれ", _ => "切" }}");
            _saved = -1;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(DungeonGenerator), "PlaceOneRoom")]
    public static class DungeonPaths_PlaceOneRoom
    {
        // 置けなかった回のうち、開いた出口が1つも無かった回（バニラの GetOpenConnection が null を返し、部屋を1つも試さない）を分けて数える
        private static void Prefix(out bool __state)
        {
            List<RoomConnection> open = DungeonGrow.Open();
            __state = open != null && open.Count == 0;
        }

        private static void Postfix(bool __result, bool __state)
        {
            if (__result) DungeonPaths_PlaceRooms.Placed++;
            else { DungeonPaths_PlaceRooms.Failed++; if (__state) DungeonPaths_PlaceRooms.NoOpen++; }
        }
    }
}
