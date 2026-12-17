using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 299_DungeonUnstuck — ダンジョンの中で敵が挟まって動けなくなったら、近くの歩ける床へ戻す（2026-11-23 に PoC として作り、2026-11-24 から本番で稼働中（V-633・V-712・V-724））。
    ///
    /// 作者の言葉:「Everheimの立場としてダンジョンに求めているのはガチャ石とコインのおもな集める手段と環境になることです。
    ///   それ以外では拡張だったり、てきが挟まったりをなくしたり、ダンジョン層をめっちゃ広くして、ほかの出入り口と接続したいことです」
    ///
    /// なぜ立ち止まるか（バニラを読んだ・段B）:
    ///   BaseAI.MoveTo は、経路が見つからないと（Pathfinding.GetPath が false）その場で StopMoving する。GetPath は敵の位置から
    ///   12m 以内に経路網（NavMesh）の床が無いと false。湧いた位置が壁・柱・瓦礫の中だったり、段差（人型の登れる高さは 0.3m）の上に
    ///   乗ったりすると、狙いがあっても動かない。経路網のある床に立っていても、体が角に引っかかって前へ進めないことがある。
    ///
    /// やること（敵の持ち主の機械で・ダンジョンの中＝高さ 3000m より上だけ）:
    ///   狙い（生き物）があり、相手まで「半径＋3m」より遠いのに、CheckSeconds で CheckMove も動けないと「挟まった」。
    ///   ① 壁の中にいる・足元 1m 以内に経路網が無い → 近くの経路網の点（2・4・8m の順に探す）へ移す。
    ///   ② 経路網の上にいて相手までの経路がある → 経路の次の角へ向かって NudgeMeters だけ移す（角の引っかかり・段差を越えさせる）。
    ///   ③ 経路網が途中で切れていて、その端で立ち尽くしている（複製で数えた挟まりのほぼ全部がこれ）→ 相手の側から見た
    ///      こちらにいちばん近い経路網の点が、横 BridgeMeters・高さ BridgeHeight 以内なら、そこへ渡す。それより遠ければ
    ///      別の階・壁の向こう・閉じた扉の向こうとして何もしない（扉の向こうへ抜けさせない）。
    ///   同じ敵は Cooldown 秒に1回まで。ボス・飛ぶもの・飼いならしたもの・攻撃中は触らない。
    ///   277_AntiCheese の押し出しは「近くで殴り合っているだけでも動けないに数えた」ので外した。ここは相手が遠いときだけ数える。
    /// </summary>
    internal static class DungeonUnstuckConfig
    {
        public const string Section = "299_DungeonUnstuck";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> CheckSeconds, CheckMove, Cooldown, NudgeMeters, MaxJump, BridgeMeters, BridgeHeight;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "ダンジョンの中で挟まって動けない敵を、近くの歩ける床へ戻す。");
            CheckSeconds = c.Bind(Section, "CheckSeconds", 3f, new ConfigDescription("この秒数のあいだ CheckMove も動けなければ挟まった。", new AcceptableValueRange<float>(1f, 30f)));
            CheckMove = c.Bind(Section, "CheckMove", 0.75f, new ConfigDescription("挟まったとみなす移動の幅（m）。", new AcceptableValueRange<float>(0.1f, 5f)));
            Cooldown = c.Bind(Section, "Cooldown", 5f, new ConfigDescription("同じ敵を動かすのは、この秒数に1回まで。", new AcceptableValueRange<float>(1f, 120f)));
            NudgeMeters = c.Bind(Section, "NudgeMeters", 1.2f, new ConfigDescription("経路の上で引っかかったとき、経路に沿って移す距離（m）。", new AcceptableValueRange<float>(0.2f, 5f)));
            MaxJump = c.Bind(Section, "MaxJump", 3f, new ConfigDescription("壁の中・経路網の外から戻すとき、探す距離の上限（m）。", new AcceptableValueRange<float>(1f, 20f)));
            BridgeMeters = c.Bind(Section, "BridgeMeters", 3f, new ConfigDescription("経路網の切れ目を渡すのは、両側の端がこの距離（m・水平）以内のときだけ。", new AcceptableValueRange<float>(0.5f, 10f)));
            BridgeHeight = c.Bind(Section, "BridgeHeight", 2f, new ConfigDescription("経路網の切れ目を渡すのは、両側の端の高さの差がこれ（m）以内のときだけ（別の階へは渡さない）。", new AcceptableValueRange<float>(0.2f, 5f)));
            ServerConfig.Register("duBridge", () => ServerConfig.Num(BridgeMeters.Value));
            ServerConfig.Register("duBridgeH", () => ServerConfig.Num(BridgeHeight.Value));
            ServerConfig.Register("duOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("duSec", () => ServerConfig.Num(CheckSeconds.Value));
            ServerConfig.Register("duMove", () => ServerConfig.Num(CheckMove.Value));
            ServerConfig.Register("duCd", () => ServerConfig.Num(Cooldown.Value));
            ServerConfig.Register("duNudge", () => ServerConfig.Num(NudgeMeters.Value));
            ServerConfig.Register("duJump", () => ServerConfig.Num(MaxJump.Value));
        }

        public static bool On() => DungeonStuckProbe.ForceUnstuck >= 0 ? DungeonStuckProbe.ForceUnstuck == 1
                                   : Enabled != null && ServerConfig.GetInt("duOn", Enabled.Value ? 1 : 0) == 1;
        public static float F(string key, ConfigEntry<float> e) => ServerConfig.GetFloat(key, e.Value);
    }

    internal static class DungeonUnstuck
    {
        internal const string Tag = "[Everheim/ダンジョンの挟まり] ";
        internal static int Total;
        private static int _sinceTake;

        private sealed class State
        {
            public Vector3 SamplePos;
            public float SampleTime;
            public float NextAct;
        }

        private static readonly Dictionary<MonsterAI, State> _states = new Dictionary<MonsterAI, State>();
        private static float _nextPurge;
        private static readonly List<Vector3> _path = new List<Vector3>();
        private static readonly AccessTools.FieldRef<MonsterAI, Character> _target = AccessTools.FieldRefAccess<MonsterAI, Character>("m_targetCreature");

        internal static int TakeCount() { int n = _sinceTake; _sinceTake = 0; return n; }

        private static readonly List<Vector3> _cand = new List<Vector3>();
        private static readonly List<(float dist, float dy, bool reaches)> _candInfo = new List<(float, float, bool)>();

        private static void AddCandidate(Vector3 from, Vector3 probe, Pathfinding.AgentType at, Vector3 target)
        {
            if (!DungeonNav.Nearest(probe, at, out Vector3 p)) return;
            for (int i = 0; i < _cand.Count; i++) if ((_cand[i] - p).sqrMagnitude < 0.04f) return;   // 同じ点
            bool reaches = Pathfinding.instance != null && Pathfinding.instance.GetPath(p, target, null, at, true);
            _cand.Add(p);
            _candInfo.Add((Vector3.Distance(from, p), Mathf.Abs(p.y - from.y), reaches));
        }

        /// <summary>
        /// 壁の中・経路網の外から戻す点を選ぶ（offline_check の ValueCheck が呼ぶ純粋な関数・2026-12-05）。
        /// 距離 max 以内・高さの差 maxDy 以内の候補のうち、相手まで道が通る点のいちばん近い物。無ければ道が通らなくてもいちばん近い物。どれも外なら -1。
        /// </summary>
        internal static int BackPick(IList<(float dist, float dy, bool reaches)> c, float max, float maxDy)
        {
            int bestReach = -1, bestAny = -1;
            for (int i = 0; i < c.Count; i++)
            {
                if (c[i].dist > max || c[i].dy > maxDy) continue;
                if (bestAny < 0 || c[i].dist < c[bestAny].dist) bestAny = i;
                if (c[i].reaches && (bestReach < 0 || c[i].dist < c[bestReach].dist)) bestReach = i;
            }
            return bestReach >= 0 ? bestReach : bestAny;
        }

        internal static void Tick(MonsterAI ai)
        {
            if (!DungeonUnstuckConfig.On()) return;
            Character c = ai.GetComponent<Character>();
            if (c == null || c.IsPlayer() || c.IsDead() || c.IsFlying() || c.IsTamed() || c.IsBoss()) return;
            Vector3 pos = c.transform.position;
            if (pos.y < 3000f) return;   // ダンジョンの中（屋内）だけ

            if (Time.time >= _nextPurge)
            {
                _nextPurge = Time.time + 30f;
                var dead = new List<MonsterAI>();
                foreach (MonsterAI k in _states.Keys) if (k == null) dead.Add(k);
                foreach (MonsterAI k in dead) _states.Remove(k);
            }
            if (!_states.TryGetValue(ai, out State s))
            {
                s = new State { SamplePos = pos, SampleTime = Time.time };
                _states[ai] = s;
            }

            Character tc = _target(ai);
            if (tc == null || c.InAttack()) { s.SamplePos = pos; s.SampleTime = Time.time; return; }
            Vector3 tp = tc.transform.position;
            if (Vector3.Distance(tp, pos) < c.GetRadius() + 3f) { s.SamplePos = pos; s.SampleTime = Time.time; return; }

            float sec = DungeonUnstuckConfig.F("duSec", DungeonUnstuckConfig.CheckSeconds);
            if (Time.time - s.SampleTime < sec) return;
            float moved = Vector3.Distance(pos, s.SamplePos);
            s.SamplePos = pos;
            s.SampleTime = Time.time;
            if (moved >= DungeonUnstuckConfig.F("duMove", DungeonUnstuckConfig.CheckMove)) return;
            if (Time.time < s.NextAct) return;
            s.NextAct = Time.time + DungeonUnstuckConfig.F("duCd", DungeonUnstuckConfig.Cooldown);

            Pathfinding pf = Pathfinding.instance;
            if (pf == null) return;
            Pathfinding.AgentType at = ai.m_pathAgentType;
            string name = Utils.GetPrefabName(c.gameObject);
            bool inWall = DungeonStuckProbe.InsideSolid(c);
            bool onMesh = DungeonNav.Nearest(pos, at, out Vector3 near) && Vector3.Distance(near, pos) < 1f;

            if (inWall || !onMesh)
            {
                // ① 近くの経路網の点へ戻す（相手まで道が通る点を優先）
                float max = DungeonUnstuckConfig.F("duJump", DungeonUnstuckConfig.MaxJump);
                // 2026-12-05: いちばん近い点だけだと、壁の向こうの「相手まで道の無い側」へ戻して、また立ち尽くすことがあった。
                //   近くの候補（真下と、周り 1.5m・3m の8方向）を集め、相手まで道が通る点を先に選ぶ（BackPick）。壁から湧く見た目（③の渡し）はそのまま
                _cand.Clear(); _candInfo.Clear();
                AddCandidate(pos, pos, at, tp);
                for (int k = 0; k < 8; k++)
                {
                    Vector3 dir = Quaternion.Euler(0f, k * 45f, 0f) * Vector3.forward;
                    AddCandidate(pos, pos + dir * 1.5f, at, tp);
                    AddCandidate(pos, pos + dir * 3f, at, tp);
                }
                int pick = BackPick(_candInfo, max, 3f);
                bool found = pick >= 0;
                Vector3 best = found ? _cand[pick] : Vector3.zero;   // 上下の別の階へは移さない（BackPick が高さ 3m を見る）
                if (!found) { FirstN.Log("du_none", 10, Tag + $"{name} が挟まった（{(inWall ? "壁の中" : "経路網の外")}）が、{max}m 以内に戻す床が無い 位置={pos}"); return; }
                Move(c, best + Vector3.up * 0.1f);
                FirstN.Log("du_back", 20, Tag + $"{name} を {(inWall ? "壁の中" : "経路網の外")} から {Vector3.Distance(pos, best):0.0}m 戻した");
                return;
            }

            // ③ 経路網が途中で切れていて、その端で立ち尽くしている → 切れ目が小さければ向こう側へ渡す
            if (DungeonNav.PartialEnd(pos, tp, at, out Vector3 endA))
            {
                if (Vector3.Distance(endA, pos) > 2.5f) return;                      // まだ端まで歩いていない（引っかかりは次の回で）
                if (!DungeonNav.PartialEnd(tp, pos, at, out Vector3 endB)) return;  // 相手の側から見た、こちらにいちばん近い点
                float gap = Utils.DistanceXZ(endA, endB), dh = Mathf.Abs(endA.y - endB.y);
                if (gap > DungeonUnstuckConfig.F("duBridge", DungeonUnstuckConfig.BridgeMeters) || dh > DungeonUnstuckConfig.F("duBridgeH", DungeonUnstuckConfig.BridgeHeight))
                {
                    FirstN.Log("du_far", 10, Tag + $"{name} は経路網の切れ目の端にいるが、向こう側まで {gap:0.0}m・高さ {dh:0.0}m で遠いので渡さない");
                    return;                                                            // 別の階・壁の向こう・閉じた扉の向こう
                }
                Move(c, endB + Vector3.up * 0.1f);
                FirstN.Log("du_bridge", 20, Tag + $"{name} を経路網の切れ目（{gap:0.0}m・高さ {dh:0.0}m）の向こうへ渡した");
                return;
            }

            // ② 経路の上で引っかかった → 経路に沿って少し移す
            _path.Clear();
            if (!pf.GetPath(pos, tp, _path, at, true) || _path.Count < 2) return;
            float nudge = DungeonUnstuckConfig.F("duNudge", DungeonUnstuckConfig.NudgeMeters);
            Vector3 goal = Along(_path, nudge);
            if (!DungeonNav.Nearest(goal, at, out Vector3 g) || Vector3.Distance(g, goal) > 0.6f) return;
            if (Mathf.Abs(g.y - pos.y) > 1.5f) return;
            Move(c, g + Vector3.up * 0.1f);
            FirstN.Log("du_nudge", 20, Tag + $"{name} を経路に沿って {Vector3.Distance(pos, g):0.0}m 押し出した");
        }

        /// <summary>経路の始めから d m 進んだ点。</summary>
        private static Vector3 Along(List<Vector3> path, float d)
        {
            for (int i = 1; i < path.Count; i++)
            {
                float seg = Vector3.Distance(path[i - 1], path[i]);
                if (seg >= d) return Vector3.Lerp(path[i - 1], path[i], d / Mathf.Max(seg, 0.001f));
                d -= seg;
            }
            return path[path.Count - 1];
        }

        private static void Move(Character c, Vector3 p)
        {
            c.transform.position = p;
            Rigidbody rb = c.GetComponent<Rigidbody>();
            if (rb != null) { rb.position = p; rb.velocity = Vector3.zero; }
            Total++;
            _sinceTake++;
        }
    }

    /// <summary>
    /// 経路網の引き方。🔴 バニラの Pathfinding.FindValidPoint は種類の番号を取り違えていて（(int)m_agentType を agentTypeID に渡す。
    ///   経路探しの本体 GetPath は m_build.agentTypeID）、ほぼ必ず false を返す。ここは公開の GetPath だけで引く
    ///   （GetPath は出発点を 1.5→3→6→12m の順に経路網へ寄せるので、返る経路の最初の点が「いちばん近い歩ける床」）。
    /// </summary>
    internal static class DungeonNav
    {
        private static readonly List<Vector3> _p = new List<Vector3>();

        /// <summary>p にいちばん近い経路網の点（12m 以内）。</summary>
        public static bool Nearest(Vector3 p, Pathfinding.AgentType at, out Vector3 hit)
        {
            hit = p;
            if (Pathfinding.instance == null) return false;
            _p.Clear();
            if (!Pathfinding.instance.GetPath(p, p + new Vector3(0.05f, 0f, 0f), _p, at, false, false) || _p.Count == 0) return false;
            hit = _p[0];
            return true;
        }

        /// <summary>a から b への経路が途中までしか無いとき true。end はその端。</summary>
        public static bool PartialEnd(Vector3 a, Vector3 b, Pathfinding.AgentType at, out Vector3 end)
        {
            end = a;
            if (Pathfinding.instance == null) return false;
            if (Pathfinding.instance.GetPath(a, b, null, at, true)) return false;   // 全部ある
            _p.Clear();
            if (!Pathfinding.instance.GetPath(a, b, _p, at, false, false) || _p.Count == 0) return false;
            end = _p[_p.Count - 1];
            return true;
        }
    }

    [HarmonyPatch(typeof(MonsterAI), nameof(MonsterAI.UpdateAI))]
    internal static class DungeonUnstuck_UpdateAI
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(MonsterAI __instance)
        {
            try { DungeonUnstuck.Tick(__instance); }
            catch (Exception e) { FirstN.Log("du_err", 3, DungeonUnstuck.Tag + "落ちた: " + e.Message); }
        }
    }
}
