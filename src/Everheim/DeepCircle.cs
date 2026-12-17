using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 深層ダンジョンの層を円形にする並べ方（要件 D-06・2026-11-23 に PoC として作り、2026-11-24 から本番で稼働中（V-633・V-712・V-724））。
    ///
    /// 作者の言葉:「本当に扇型だったら、入り口付近で転移できちゃうじゃないですか。それになるくらいだったら円形が望ましいです。左右の道から後ろに広げるようにしてね。」
    ///
    /// 仕組み: バニラは開いた出口を無作為に選んで部屋を伸ばす（DungeonGenerator.GetOpenConnection）。
    ///   DungeonGrow が入口の近くを先に選ばなかったとき、確率 CircleBias で、入口の部屋を中心にした向き（CircleSectors 等分）のうち
    ///   置いた部屋の少ない向きにある出口を選ぶ。外向き（中心へ戻らない）の出口だけを候補にする。
    ///   前方は部屋で埋まっていくので、入口の左右から出た道が横へ、そして入口の後ろ側へ回り込む。
    /// </summary>
    [HarmonyPatch(typeof(DungeonGenerator), "GetOpenConnection")]
    [HarmonyPriority(Priority.Low)]
    internal static class DeepCircle_GetOpenConnection
    {
        internal static int Picked, Fallback;
        private static readonly Dictionary<RoomConnection, int> Tries = new Dictionary<RoomConnection, int>();
        private static DungeonGenerator _last;
        private static readonly List<RoomConnection> Best = new List<RoomConnection>();

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.zero; }

        private static bool Prefix(DungeonGenerator __instance, ref RoomConnection __result, bool __runOriginal)
        {
            if (!__runOriginal) return false;   // DungeonGrow がもう選んだ
            if (!DeepDungeon.On || DeepDungeonConfig.CircleEnabled == null || !DeepDungeonConfig.CircleEnabled.Value) return true;
            if (!DeepDungeon.Target(__instance)) return true;
            if (UnityEngine.Random.value > DeepDungeonConfig.CircleBias.Value) return true;
            if (_last != __instance) { _last = __instance; Tries.Clear(); }
            List<Room> placed = DungeonGrow.Placed();
            List<RoomConnection> open = DungeonGrow.Open();
            if (placed == null || placed.Count == 0 || open == null || open.Count == 0) return true;

            Vector3 g = __instance.transform.position;
            Vector3 s = placed[0].transform.position;   // 入口の部屋
            Vector3 fwd = Flat(s - g);
            if (fwd == Vector3.zero) fwd = Flat(__instance.transform.forward);
            int n = Mathf.Max(3, DeepDungeonConfig.CircleSectors.Value);
            var count = new int[n];
            foreach (Room r in placed)
                if (r != null && !r.m_endCap) count[Sector(r.transform.position - s, fwd, n)]++;

            Best.Clear();
            int bestCount = int.MaxValue;
            foreach (RoomConnection c in open)
            {
                if (c == null) continue;
                Vector3 rad = Flat(c.transform.position - s);
                if (rad == Vector3.zero || Vector3.Dot(Flat(c.transform.forward), rad) < -0.3f) continue;   // 中心へ戻る出口は除く
                Tries.TryGetValue(c, out int t);
                if (t >= 3) continue;
                int k = count[Sector(c.transform.position - s, fwd, n)];
                if (k < bestCount) { bestCount = k; Best.Clear(); }
                if (k == bestCount) Best.Add(c);
            }
            if (Best.Count == 0) { Fallback++; return true; }
            RoomConnection chosen = Best[UnityEngine.Random.Range(0, Best.Count)];
            Tries.TryGetValue(chosen, out int used);
            Tries[chosen] = used + 1;
            Picked++;
            __result = chosen;
            return false;
        }

        /// <summary>入口の向きを 0 として時計回りに n 等分した向きの番号。</summary>
        internal static int Sector(Vector3 d, Vector3 fwd, int n)
        {
            d = Flat(d);
            if (d == Vector3.zero) return 0;
            float a = Vector3.SignedAngle(fwd, d, Vector3.up);
            if (a < 0f) a += 360f;
            return Mathf.Clamp((int)(a / (360f / n)), 0, n - 1);
        }
    }
}
