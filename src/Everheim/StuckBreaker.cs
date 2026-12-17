using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 272_StuckBreaker — 大きい敵が木などに挟まって動けなくなったら、迂回し、だめなら周りの木を倒して抜ける（2026-11-19）。
    ///
    /// 作者の言葉:「デカいmobが機などに挟まって動けないの良くないので、しばらく動けなかったら、経路変更もしくは、周りのものを破壊するようにしたいです。」
    ///
    /// 大きい敵＝経路探しの体格（BaseAI.m_pathAgentType）が大きい物（トロール・巨体・馬・大きい人型・ゴブリンの大男・アボミネーション・セイカーの女王）か、
    ///   当たりの半径が BigRadius 以上。飛んでいるもの・飼いならしたもの（IncludeTamed=false のとき）・地上のモデル（ModerGround が持つ）は見ない。
    /// 挟まった＝相手（生き物か建物）を狙っていて、相手が近くないのに、StuckSeconds のあいだ StuckMove も進めない（経路が見つからない状態が続く、も含む）。
    ///   ① 1回目は、相手への向きの横へ DetourSeconds だけよける（迂回。次は反対の横）。
    ///   ② よけた後もまた挟まったら、前と周りの木・倒木・切り株（BreakRocks=true なら岩も）を倒す。プレイヤーの建物（Piece）と生き物は壊さない。
    ///      倒すのは BreakCooldown 秒に1回まで。倒す物が無ければ反対の横へよける。
    /// 走るのは敵の持ち主の機械（MonsterAI.UpdateAI は持ち主でだけ回る）。値はサーバーの cfg に揃える（ServerConfig）。
    /// </summary>
    internal static class StuckBreakerConfig
    {
        public const string Section = "272_StuckBreaker";
        public static ConfigEntry<bool> Enabled, BreakRocks, IncludeTamed;
        public static ConfigEntry<float> StuckSeconds, StuckMove, DetourSeconds, BreakCooldown, BreakReach, BigRadius;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "大きい敵が挟まって動けないとき、迂回し、だめなら周りの木を倒して抜ける。");
            StuckSeconds = c.Bind(Section, "StuckSeconds", 4f, new ConfigDescription("この秒数のあいだ StuckMove も進めなければ「挟まった」とみなす。", new AcceptableValueRange<float>(1f, 30f)));
            StuckMove = c.Bind(Section, "StuckMove", 1f, new ConfigDescription("StuckSeconds のあいだに、これ（m）より進めなければ挟まった。", new AcceptableValueRange<float>(0.1f, 10f)));
            DetourSeconds = c.Bind(Section, "DetourSeconds", 2.5f, new ConfigDescription("1回目に横へよける秒数。", new AcceptableValueRange<float>(0.5f, 10f)));
            BreakCooldown = c.Bind(Section, "BreakCooldown", 10f, new ConfigDescription("周りの物を倒すのは、この秒数に1回まで（1体ごと）。", new AcceptableValueRange<float>(1f, 120f)));
            BreakReach = c.Bind(Section, "BreakReach", 2.5f, new ConfigDescription("体の半径にこれ（m）を足した範囲の物を倒す。", new AcceptableValueRange<float>(0.5f, 10f)));
            BigRadius = c.Bind(Section, "BigRadius", 0.9f, new ConfigDescription("経路探しの体格が人型でも、当たりの半径がこれ（m）以上なら大きい敵として扱う。", new AcceptableValueRange<float>(0.3f, 10f)));
            BreakRocks = c.Bind(Section, "BreakRocks", false, "true: 木に加えて岩（鉱脈を含む）も壊す。");
            IncludeTamed = c.Bind(Section, "IncludeTamed", false, "true: 飼いならした大きい生き物（ロックスなど）にも効かせる。");
            ServerConfig.Register("sbOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("sbSec", () => ServerConfig.Num(StuckSeconds.Value));
            ServerConfig.Register("sbMove", () => ServerConfig.Num(StuckMove.Value));
            ServerConfig.Register("sbDet", () => ServerConfig.Num(DetourSeconds.Value));
            ServerConfig.Register("sbCd", () => ServerConfig.Num(BreakCooldown.Value));
            ServerConfig.Register("sbReach", () => ServerConfig.Num(BreakReach.Value));
            ServerConfig.Register("sbRad", () => ServerConfig.Num(BigRadius.Value));
            ServerConfig.Register("sbRock", () => BreakRocks.Value ? "1" : "0");
            ServerConfig.Register("sbTame", () => IncludeTamed.Value ? "1" : "0");
        }

        public static bool On() => Enabled != null && ServerConfig.GetInt("sbOn", Enabled.Value ? 1 : 0) == 1;
        public static float F(string key, ConfigEntry<float> e) => ServerConfig.GetFloat(key, e.Value);
        public static bool B(string key, ConfigEntry<bool> e) => ServerConfig.GetInt(key, e.Value ? 1 : 0) == 1;
    }

    internal static class StuckBreaker
    {
        internal const string Tag = "[Everheim/挟まり] ";

        private sealed class State
        {
            public Vector3 SamplePos;
            public float SampleTime;
            public float NoPathSince = -1f;
            public bool Detoured;        // 1回よけた後
            public float DetourUntil = -1f;
            public Vector3 DetourDir;
            public float Side = 1f;
            public float NextBreak;
        }

        private static readonly Dictionary<MonsterAI, State> _states = new Dictionary<MonsterAI, State>();
        private static float _nextPurge;

        private static readonly AccessTools.FieldRef<BaseAI, bool> LastFindPathResult = AccessTools.FieldRefAccess<BaseAI, bool>("m_lastFindPathResult");

        private static readonly HashSet<Pathfinding.AgentType> BigTypes = new HashSet<Pathfinding.AgentType>
        {
            Pathfinding.AgentType.TrollSize, Pathfinding.AgentType.HugeSize, Pathfinding.AgentType.HorseSize,
            Pathfinding.AgentType.HumanoidBig, Pathfinding.AgentType.GoblinBruteSize, Pathfinding.AgentType.HumanoidBigNoSwim,
            Pathfinding.AgentType.Abomination, Pathfinding.AgentType.SeekerQueen,
        };

        private static readonly HashSet<string> _loggedPrefabs = new HashSet<string>();

        private static bool IsBig(MonsterAI ai, Character c)
        {
            if (BigTypes.Contains(ai.m_pathAgentType)) return true;
            return c.GetRadius() >= StuckBreakerConfig.F("sbRad", StuckBreakerConfig.BigRadius);
        }

        internal static void Tick(MonsterAI ai)
        {
            if (!StuckBreakerConfig.On()) return;
            Character c = ai.GetComponent<Character>();
            if (c == null || c.IsPlayer() || c.IsDead() || c.IsFlying()) return;
            if (c.IsTamed() && !StuckBreakerConfig.B("sbTame", StuckBreakerConfig.IncludeTamed)) return;
            if (ModerRaid.ModerSet.Contains(c)) return;   // 地上のモデルは ModerGround が持つ（地ならし・飛びかかり）
            if (!IsBig(ai, c)) return;

            if (Time.time >= _nextPurge)
            {
                _nextPurge = Time.time + 30f;
                var dead = new List<MonsterAI>();
                foreach (MonsterAI k in _states.Keys) if (k == null) dead.Add(k);
                foreach (MonsterAI k in dead) _states.Remove(k);
            }
            if (!_states.TryGetValue(ai, out State s))
            {
                s = new State { SamplePos = c.transform.position, SampleTime = Time.time };
                _states[ai] = s;
            }

            Vector3 pos = c.transform.position;
            // よけている最中: 横へ歩かせる（AI がこのフレームに決めた動きを上書きする）
            if (s.DetourUntil > 0f)
            {
                if (Time.time < s.DetourUntil && !c.InAttack())
                {
                    ai.MoveTowards(s.DetourDir, true);
                    return;
                }
                s.DetourUntil = -1f;
                s.Detoured = true;
                s.SamplePos = pos;
                s.SampleTime = Time.time;
                return;
            }

            Vector3 targetPos;
            Character tc = ai.GetTargetCreature();
            StaticTarget st = ai.GetStaticTarget();
            if (tc != null) targetPos = tc.transform.position;
            else if (st != null) targetPos = st.transform.position;
            else { Reset(s, pos); return; }

            float radius = c.GetRadius();
            float dist = Utils.DistanceXZ(targetPos, pos);
            if (dist < radius + 3f || c.InAttack() || !c.IsOnGround()) { Reset(s, pos); return; }

            bool noPath = !LastFindPathResult(ai);
            if (noPath) { if (s.NoPathSince < 0f) s.NoPathSince = Time.time; }
            else s.NoPathSince = -1f;

            float stuckSec = StuckBreakerConfig.F("sbSec", StuckBreakerConfig.StuckSeconds);
            string why = null;
            if (s.NoPathSince > 0f && Time.time - s.NoPathSince > stuckSec) why = "経路が無い";
            if (Time.time - s.SampleTime >= stuckSec)
            {
                float moved = Utils.DistanceXZ(pos, s.SamplePos);
                if (why == null && moved < StuckBreakerConfig.F("sbMove", StuckBreakerConfig.StuckMove))
                    why = $"{ServerConfig.Num(stuckSec)} 秒で {ServerConfig.Num(moved)}m";
                else if (moved >= StuckBreakerConfig.F("sbMove", StuckBreakerConfig.StuckMove)) s.Detoured = false;   // 抜けた
                s.SamplePos = pos;
                s.SampleTime = Time.time;
            }
            if (why == null) return;
            s.NoPathSince = -1f;

            Vector3 fwd = targetPos - pos;
            fwd.y = 0f;
            fwd = fwd.sqrMagnitude > 0.01f ? fwd.normalized : c.transform.forward;
            string name = Utils.GetPrefabName(c.gameObject);
            if (_loggedPrefabs.Add(name))
                Plugin.Log.LogInfo(Tag + $"{name}: 体格 {ai.m_pathAgentType}・半径 {ServerConfig.Num(radius)}m を大きい敵として見ている");

            if (!s.Detoured)
            {
                StartDetour(s, fwd);
                FirstN.Log("sb_detour", 10, Tag + $"{name} が挟まった（{why}）→ 横へよける");
                return;
            }
            if (Time.time < s.NextBreak)
            {
                StartDetour(s, fwd);
                return;
            }
            s.NextBreak = Time.time + StuckBreakerConfig.F("sbCd", StuckBreakerConfig.BreakCooldown);
            float reach = radius + StuckBreakerConfig.F("sbReach", StuckBreakerConfig.BreakReach);
            int broke = Clear(c, pos + fwd * (radius * 0.5f), reach, StuckBreakerConfig.B("sbRock", StuckBreakerConfig.BreakRocks));
            FirstN.Log("sb_break", 10, Tag + $"{name} がよけても抜けない（{why}）→ 周りの {broke} 個を倒した（半径 {ServerConfig.Num(reach)}m）");
            s.Detoured = false;
            if (broke == 0) StartDetour(s, fwd);
        }

        private static void Reset(State s, Vector3 pos)
        {
            s.NoPathSince = -1f;
            s.SamplePos = pos;
            s.SampleTime = Time.time;
            s.Detoured = false;
        }

        private static void StartDetour(State s, Vector3 fwd)
        {
            s.Side = -s.Side;
            s.DetourDir = (Vector3.Cross(Vector3.up, fwd) * s.Side - fwd * 0.3f).normalized;
            s.DetourUntil = Time.time + StuckBreakerConfig.F("sbDet", StuckBreakerConfig.DetourSeconds);
        }

        private static readonly Collider[] _hits = new Collider[128];
        private static readonly HashSet<IDestructible> _seen = new HashSet<IDestructible>();

        private static int Clear(Character c, Vector3 at, float r, bool rocks)
        {
            int n = Physics.OverlapSphereNonAlloc(at + Vector3.up * 1.5f, r, _hits);
            _seen.Clear();
            int broke = 0;
            for (int i = 0; i < n && broke < 20; i++)
            {
                Collider col = _hits[i];
                if (col == null || col.GetComponentInParent<Character>() != null || col.GetComponentInParent<Piece>() != null) continue;
                IDestructible d = col.GetComponentInParent<IDestructible>();
                if (d == null || !_seen.Add(d)) continue;
                bool tree = d is TreeBase || d is TreeLog || (d is Destructible ds && ds.m_destructibleType == DestructibleType.Tree);
                bool rock = d is MineRock || d is MineRock5 || (d is Destructible dr && dr.m_destructibleType == DestructibleType.Default && dr.m_minToolTier > 0 && dr.GetComponent<DropOnDestroyed>() != null && !dr.m_spawnWhenDestroyed);
                if (!tree && !(rocks && rock)) continue;
                HitData hit = new HitData();
                hit.m_damage.m_chop = 2000f;
                if (rocks) hit.m_damage.m_pickaxe = 2000f;
                hit.m_toolTier = 10;
                hit.m_point = col.ClosestPoint(at);
                Vector3 dir = hit.m_point - at;
                dir.y = 0f;
                hit.m_dir = dir.sqrMagnitude > 0.01f ? dir.normalized : Vector3.forward;
                hit.SetAttacker(c);
                d.Damage(hit);
                broke++;
            }
            return broke;
        }
    }

    [HarmonyPatch(typeof(MonsterAI), nameof(MonsterAI.UpdateAI))]
    internal static class StuckBreaker_UpdateAI
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(MonsterAI __instance)
        {
            try { StuckBreaker.Tick(__instance); }
            catch (Exception e) { FirstN.Log("sb_err", 3, StuckBreaker.Tag + "落ちた: " + e.Message); }
        }
    }
}
