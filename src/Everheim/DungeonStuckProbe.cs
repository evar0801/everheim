using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **ダンジョンの中で敵が挟まって動けなくなる数を、複製の専用サーバーで数える**（検証専用・既定は無効・節 `98_DungeonStuckProbe`・2026-11-23 PoC）。
    ///
    /// 作者の言葉:「Everheimの立場としてダンジョンに求めているのはガチャ石とコインのおもな集める手段と環境になることです。
    ///   それ以外では拡張だったり、てきが挟まったりをなくしたり、ダンジョン層をめっちゃ広くして、ほかの出入り口と接続したいことです」
    ///
    /// 何をするか（専用サーバーでだけ・1回だけ）:
    ///   1. ワールドの場所の一覧から、`Locations` の名前ごとに原点に近い1か所を選ぶ。
    ///   2. 1か所ずつ、ZNet の基準位置をそこへ置いてゾーンを読み込ませ、ダンジョンの部屋が並ぶのを待つ（`SettleSeconds`）。
    ///   3. ダンジョンの中の湧き点（CreatureSpawner）を全部その場で湧かせる（湧き点はプレイヤーが近くにいないと湧かないので、private の Spawn を呼ぶ）。
    ///   4. 入口の部屋にプレイヤーの人形（死なない）を置き、ダンジョンの中の敵全員にそれを狙わせ続ける（見失って諦めないよう、毎秒狙い直させる）。
    ///   5. `TrackSeconds` のあいだ 1 秒ごとに敵の位置を採り、次の4つに分ける:
    ///        届いた   … 人形まで `ReachMeters` 以内に来た
    ///        落ちた   … 部屋の床より 3m 以上下へ抜けた
    ///        挟まり   … 人形から遠いのに、`StuckSeconds` 続けて `StuckMove` も動かなかった（攻撃中は数えない）
    ///        動いている … それ以外
    ///      挟まりの敵は、その場の様子（経路の有無・足元の経路網・近くの扉・壁の中か・部屋の名前）を1行で出す。
    ///   6. 片づけて次の場所へ。最後に合計の行（`DUNGEON_STUCK_PROBE_END`）。読むのは `tools/dungeon_stuck_probe.py`。
    ///
    /// 🔴 遊びの挙動は変えない（実運用では Run=false のまま。クライアントでは true でも走らない）。
    /// </summary>
    internal static class DungeonStuckProbeConfig
    {
        public const string Section = "98_DungeonStuckProbe";
        public static ConfigEntry<bool> Run;
        public static ConfigEntry<string> Locations;
        public static ConfigEntry<float> SettleSeconds, TrackSeconds, StuckSeconds, StuckMove, ReachMeters, MudHole;
        public static ConfigEntry<int> MaxEnemies, Repeat;
        public static ConfigEntry<bool> OpenDoors, AB;

        public static void Bind(ConfigFile c)
        {
            Run = c.Bind(Section, "Run", false, "検証専用。専用サーバー（複製）でだけ走る。ダンジョンの敵を人形へ向かわせ、挟まった数をログに出す。🔴 実運用では false のまま。");
            Locations = c.Bind(Section, "Locations", "Crypt3,Crypt4,SunkenCrypt4,TrollCave02,MountainCave02,Mistlands_DvergrTownEntrance1",
                "測る場所の名前（部分一致・カンマ区切り）。名前ごとに原点に近い場所を選ぶ。");
            Repeat = c.Bind(Section, "Repeat", 1, new ConfigDescription("名前ごとに何か所測るか（近い順）。", new AcceptableValueRange<int>(1, 10)));
            SettleSeconds = c.Bind(Section, "SettleSeconds", 8f, "部屋が並んでから、敵を湧かせるまで待つ秒数。");
            TrackSeconds = c.Bind(Section, "TrackSeconds", 60f, "敵を追う秒数。");
            StuckSeconds = c.Bind(Section, "StuckSeconds", 10f, "この秒数続けて StuckMove も動かなければ挟まり。");
            StuckMove = c.Bind(Section, "StuckMove", 1f, "挟まりとみなす移動の幅（m）。");
            ReachMeters = c.Bind(Section, "ReachMeters", 4f, "人形までこの距離（m）に来たら届いた。");
            OpenDoors = c.Bind(Section, "OpenDoors", true, "true: 始める前にダンジョンの扉を全部開ける（プレイヤーは扉を開けながら進む。閉じた扉の向こうで待つのはバニラの作り）。");
            AB = c.Bind(Section, "AB", true, "true: 1か所ごとに、対策なし→（敵を片づけて同じ湧き点から出し直し）→対策あり の2回を、同じダンジョンで測る。");
            MudHole = c.Bind(Section, "MudHole", 0f, "0 より大きければ、名前に mud を含む泥の山（MineRock5）の、長い向きの真ん中 ±この幅（m）の塊を掘っておく（プレイヤーが途中まで掘った跡。両脇に残りかすが残る・2026-11-23 作者「泥の山に引っかかって」）。");
            MaxEnemies = c.Bind(Section, "MaxEnemies", 60, "1か所で追う敵の上限。");
        }
    }

    internal static class DungeonStuckProbe
    {
        public const string Tag = "[Everheim/挟まりの検査] ";
        public const string FinalMark = "DUNGEON_STUCK_PROBE_END";

        private enum Phase { Idle, Next, Loading, Settling, Tracking, Done }
        private static Phase _phase = Phase.Idle;
        private static readonly List<KeyValuePair<string, Vector3>> _plan = new List<KeyValuePair<string, Vector3>>();
        private static int _planIndex = -1;
        private static string _locName;
        private static Vector3 _locPos;
        private static float _phaseAt;
        private static bool _refSaved;
        private static Vector3 _origRef;
        private static Vector3 _ref;
        private static DungeonGenerator _gen;
        private static Bounds _bounds;
        private static float _floorMin;
        private static Player _puppet;
        internal static Player Puppet => _puppet;
        private static float _nextSample, _nextForce;
        private static float _trackT0;
        private static readonly List<Watch> _watch = new List<Watch>();

        /// <summary>-1: cfg のまま。0: 対策を止める。1: 対策を効かせる（AB のとき、測る回ごとに切り替える）。</summary>
        internal static int ForceUnstuck = -1;
        private static int _pass;   // AB のとき 0=対策なし 1=対策あり

        // 合計（回ごと）
        private static int _tSkipped;
        private static readonly int[] _tLoc = new int[2], _tEnemies = new int[2], _tReached = new int[2], _tFell = new int[2], _tStuck = new int[2], _tMoving = new int[2], _tGone = new int[2], _tStuckEnd = new int[2], _tUnstuck = new int[2];
        private static readonly Dictionary<string, int>[] _tCause = { new Dictionary<string, int>(), new Dictionary<string, int>() };
        private static int Pass => DungeonStuckProbeConfig.AB.Value ? _pass : (DungeonUnstuckConfig.Enabled != null && DungeonUnstuckConfig.Enabled.Value ? 1 : 0);
        private static string PassName => Pass == 1 ? "対策あり" : "対策なし";

        private sealed class Watch
        {
            public MonsterAI AI;
            public Character C;
            public string Name;
            public bool Spawned;
            public Vector3 Start;
            public readonly List<Vector3> Hist = new List<Vector3>();
            public bool Reached, Fell, Gone;
            public float StillSince = -1f;
            public float MaxStill;
            public bool StuckLogged;
            public bool StuckNow;
        }

        private static readonly AccessTools.FieldRef<MonsterAI, Character> _target = AccessTools.FieldRefAccess<MonsterAI, Character>("m_targetCreature");
        private static readonly AccessTools.FieldRef<MonsterAI, Vector3> _lastKnown = AccessTools.FieldRefAccess<MonsterAI, Vector3>("m_lastKnownTargetPos");
        private static readonly AccessTools.FieldRef<MonsterAI, bool> _beenAtLast = AccessTools.FieldRefAccess<MonsterAI, bool>("m_beenAtLastPos");
        private static readonly AccessTools.FieldRef<MonsterAI, float> _sensed = AccessTools.FieldRefAccess<MonsterAI, float>("m_timeSinceSensedTargetCreature");
        private static readonly AccessTools.FieldRef<MonsterAI, float> _sinceAttack = AccessTools.FieldRefAccess<MonsterAI, float>("m_timeSinceAttacking");
        internal static readonly AccessTools.FieldRef<BaseAI, bool> PathOk = AccessTools.FieldRefAccess<BaseAI, bool>("m_lastFindPathResult");
        private static readonly MethodInfo _setAlerted = AccessTools.Method(typeof(BaseAI), "SetAlerted");
        private static readonly MethodInfo _wakeup = AccessTools.Method(typeof(MonsterAI), "Wakeup");
        private static readonly MethodInfo _spawn = AccessTools.Method(typeof(CreatureSpawner), "Spawn");

        private static string N(float v) => v.ToString("0.0", CultureInfo.InvariantCulture);
        private static string P(Vector3 p) => $"({N(p.x)},{N(p.y)},{N(p.z)})";

        public static bool Active => _phase == Phase.Loading || _phase == Phase.Settling || _phase == Phase.Tracking;

        public static void OnSceneUpdate()
        {
            if (_phase == Phase.Done) return;
            try
            {
                if (DungeonStuckProbeConfig.Run == null || !DungeonStuckProbeConfig.Run.Value) { _phase = Phase.Done; return; }
                if (ZNet.instance == null || ZNetScene.instance == null || ZoneSystem.instance == null || ZDOMan.instance == null || Game.instance == null) return;
                if (!ZNet.instance.IsDedicated()) { _phase = Phase.Done; Plugin.Log.LogInfo(Tag + "専用サーバーではないので走らない。"); return; }
                switch (_phase)
                {
                    case Phase.Idle: Plan(); break;
                    case Phase.Next: Next(); break;
                    case Phase.Loading: Loading(); break;
                    case Phase.Settling: Settling(); break;
                    case Phase.Tracking: Tracking(); break;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError(Tag + "中止: " + e);
                Finish("中止（例外）");
            }
        }

        public static void HoldReference()
        {
            if (Active && _refSaved && ZNet.instance != null) ZNet.instance.SetReferencePosition(_ref);
        }

        private static void Plan()
        {
            var lis = ZoneSystem.instance.m_locationInstances;
            if (lis == null || lis.Count == 0) return;   // まだ並んでいない
            string[] names = DungeonStuckProbeConfig.Locations.Value.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            int rep = DungeonStuckProbeConfig.Repeat.Value;
            foreach (string n in names)
            {
                var hits = new List<KeyValuePair<string, Vector3>>();
                foreach (var kv in lis)
                {
                    var inst = kv.Value;
                    string pn = inst.m_location != null ? inst.m_location.m_prefabName : null;
                    if (pn == null || pn.IndexOf(n, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (n == "Crypt3" || n == "Crypt4") { if (pn.IndexOf("Sunken", StringComparison.OrdinalIgnoreCase) >= 0) continue; }
                    hits.Add(new KeyValuePair<string, Vector3>(pn, inst.m_position));
                }
                foreach (var h in hits.OrderBy(h => new Vector2(h.Value.x, h.Value.z).magnitude).Take(rep)) _plan.Add(h);
                if (hits.Count == 0) Plugin.Log.LogInfo(Tag + $"場所が無い: {n}");
            }
            _origRef = ZNet.instance.GetReferencePosition();
            _refSaved = true;
            Plugin.Log.LogInfo(Tag + $"有効。{_plan.Count} か所を測る: {string.Join(", ", _plan.Select(p => p.Key + P(p.Value)).ToArray())}" +
                               $"（AB={DungeonStuckProbeConfig.AB.Value}）");
            _phase = Phase.Next;
        }

        private static void Next()
        {
            _planIndex++;
            if (_planIndex >= _plan.Count) { Finish("終了"); return; }
            _pass = 0;
            if (DungeonStuckProbeConfig.AB.Value) ForceUnstuck = 0;
            _locName = _plan[_planIndex].Key;
            _locPos = _plan[_planIndex].Value;
            _ref = _locPos;
            _gen = null;
            _phaseAt = Time.time;
            _phase = Phase.Loading;
            ZNet.instance.SetReferencePosition(_ref);
        }

        private static void Loading()
        {
            ZNet.instance.SetReferencePosition(_ref);
            if (Time.time - _phaseAt > 90f)
            {
                _tSkipped++;
                Plugin.Log.LogInfo(Tag + $"場所 {_locName} {P(_locPos)}: 90 秒待ってもダンジョンが並ばなかったので飛ばす");
                _phase = Phase.Next;
                return;
            }
            if (!ZoneSystem.instance.IsZoneLoaded(_locPos)) return;
            DungeonGenerator best = null;
            float bd = 80f;
            foreach (DungeonGenerator g in UnityEngine.Object.FindObjectsOfType<DungeonGenerator>())
            {
                float d = Utils.DistanceXZ(g.transform.position, _locPos);
                if (d < bd) { bd = d; best = g; }
            }
            if (best == null) return;
            Room[] rooms = best.GetComponentsInChildren<Room>();
            if (rooms.Length == 0) return;
            _gen = best;
            if (DungeonStuckProbeConfig.MudHole.Value > 0f) BreakMud();
            _phaseAt = Time.time;
            _phase = Phase.Settling;
        }

        private static void Settling()
        {
            ZNet.instance.SetReferencePosition(_ref);
            if (_gen == null) { _phase = Phase.Next; return; }
            if (Time.time - _phaseAt < DungeonStuckProbeConfig.SettleSeconds.Value) return;
            StartTracking();
        }

        private static bool RoomBounds(DungeonGenerator g, out Bounds b, out Room entrance, out int count)
        {
            b = default;
            entrance = null;
            count = 0;
            bool any = false;
            _floorMin = float.MaxValue;
            foreach (Room r in g.GetComponentsInChildren<Room>())
            {
                if (r == null || (r.m_size.x == 0 && r.m_size.z == 0)) continue;
                count++;
                Vector3 size = r.transform.rotation * new Vector3(r.m_size.x, r.m_size.y, r.m_size.z);
                var rb = new Bounds(r.transform.position, new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z)));
                if (!any) { b = rb; any = true; } else b.Encapsulate(rb);
                _floorMin = Mathf.Min(_floorMin, rb.min.y);
                if (r.m_entrance && entrance == null) entrance = r;
            }
            return any;
        }

        private static void StartTracking()
        {
            if (_gen == null || !RoomBounds(_gen, out _bounds, out Room entrance, out int roomCount))
            {
                _tSkipped++;
                _phase = Phase.Next;
                return;
            }
            _bounds.Expand(new Vector3(6f, 10f, 6f));
            _tLoc[Pass]++;

            // 入口の部屋の床に人形を置く
            Vector3 tp = entrance != null ? entrance.transform.position : _bounds.center;
            if (ZoneSystem.instance.FindFloor(tp + Vector3.up * 2f, out float fy)) tp.y = fy + 0.1f;
            // 人形は人型の経路網の上に置く（階段の上・段の上に置くと、敵は真下で止まる＝はめの場所で、挟まりではない・2026-11-23 3回目で踏んだ）
            if (DungeonNav.Nearest(entrance != null ? entrance.transform.position : tp, Pathfinding.AgentType.Humanoid, out Vector3 vp)) tp = vp + Vector3.up * 0.1f;
            GameObject pp = ZNetScene.instance.GetPrefab("Player");
            _puppet = MakePlayer(pp, tp);
            _puppet.SetPlayerID(9898L, "EvStuckProbe");
            _puppet.SetMaxHealth(1000000f);
            _puppet.SetHealth(1000000f);
            _ref = tp;

            if (Pass == 0 || !DungeonStuckProbeConfig.AB.Value) DigMud();

            // 湧き点を全部湧かせる
            int spawners = 0, spawned = 0;
            foreach (CreatureSpawner cs in UnityEngine.Object.FindObjectsOfType<CreatureSpawner>())
            {
                if (cs == null || !_bounds.Contains(cs.transform.position)) continue;
                spawners++;
                try { if (_spawn.Invoke(cs, null) != null) spawned++; }
                catch (Exception e) { FirstN.Log("dsp_spawn", 3, Tag + "湧かせられなかった: " + (e.InnerException ?? e).Message); }
            }

            // 扉の数（閉まっているもの）
            int doors = 0, closed = 0;
            foreach (Door d in UnityEngine.Object.FindObjectsOfType<Door>())
            {
                if (d == null || !_bounds.Contains(d.transform.position)) continue;
                doors++;
                if (DoorClosed(d))
                {
                    closed++;
                    if (DungeonStuckProbeConfig.OpenDoors.Value && d.m_keyItem == null)
                    {
                        ZNetView v = d.GetComponent<ZNetView>();
                        if (v != null && v.IsOwner()) v.GetZDO().Set(ZDOVars.s_state, 1);
                    }
                }
            }

            _watch.Clear();
            _trackT0 = Time.time;
            _nextSample = Time.time;
            _nextForce = Time.time;
            CollectEnemies(true);
            DungeonUnstuck.TakeCount();
            Plugin.Log.LogInfo(Tag + $"場所 {_locName} 回={PassName} {P(_locPos)} 部屋={roomCount} 湧き点={spawners} 湧いた={spawned} 扉={doors}（閉={closed}） " +
                               $"敵={_watch.Count} 人形={P(tp)} 床の下端={N(_floorMin)} 箱={P(_bounds.size)}");
            _phase = Phase.Tracking;
        }

        private static readonly MethodInfo _saveHealth = AccessTools.Method(typeof(MineRock5), "SaveHealth");
        private static readonly MethodInfo _setAreaHealth = AccessTools.Method(typeof(MineRock5), "RPC_SetAreaHealth");

        /// <summary>無傷の泥の山（mudpile・Destructible）を壊して、塊の形（mudpile_frac・MineRock5）に置き換える。プレイヤーが一度叩いた状態。</summary>
        private static void BreakMud()
        {
            if (!RoomBounds(_gen, out Bounds b, out Room _, out int _)) return;
            b.Expand(new Vector3(6f, 10f, 6f));
            int n = 0;
            foreach (Destructible d in UnityEngine.Object.FindObjectsOfType<Destructible>())
            {
                if (d == null || !b.Contains(d.transform.position)) continue;
                if (Utils.GetPrefabName(d.gameObject).IndexOf("mud", StringComparison.OrdinalIgnoreCase) < 0) continue;
                d.DestroyNow();
                n++;
            }
            Plugin.Log.LogInfo(Tag + $"泥の山 {n} 個を叩いて塊の形にした");
        }

        /// <summary>泥の山の真ん中だけを掘る（体力を 0 にして、メッシュと当たりを作り直す）。</summary>
        private static void DigMud()
        {
            float half = DungeonStuckProbeConfig.MudHole.Value;
            if (half <= 0f) return;
            int piles = 0, dug = 0, kept = 0;
            foreach (MineRock5 m in UnityEngine.Object.FindObjectsOfType<MineRock5>())
            {
                if (m == null || !_bounds.Contains(m.transform.position)) continue;
                string pn = Utils.GetPrefabName(m.gameObject);
                if (pn.IndexOf("mud", StringComparison.OrdinalIgnoreCase) < 0) { FirstN.Log("dsp_rock_" + pn, 1, Tag + $"泥ではない MineRock5 は掘らない: {pn}"); continue; }
                ZNetView v = m.GetComponent<ZNetView>();
                if (v == null || !v.IsOwner()) continue;
                var areas = Traverse.Create(m).Field("m_hitAreas").GetValue() as System.Collections.IList;
                if (areas == null || areas.Count == 0) continue;
                Bounds pb = default;
                bool any = false;
                foreach (object a in areas)
                {
                    Collider col = Traverse.Create(a).Field("m_collider").GetValue<Collider>();
                    if (col == null) continue;
                    if (!any) { pb = col.bounds; any = true; } else pb.Encapsulate(col.bounds);
                }
                if (!any) continue;
                piles++;
                bool alongX = pb.size.x >= pb.size.z;
                for (int i = 0; i < areas.Count; i++)
                {
                    Collider col = Traverse.Create(areas[i]).Field("m_collider").GetValue<Collider>();
                    if (col == null) continue;
                    float off = alongX ? col.bounds.center.x - pb.center.x : col.bounds.center.z - pb.center.z;
                    if (Mathf.Abs(off) > half) { kept++; continue; }
                    Traverse.Create(areas[i]).Field("m_health").SetValue(0f);
                    dug++;
                }
                _saveHealth.Invoke(m, null);
                for (int i = 0; i < areas.Count; i++)
                {
                    float h = Traverse.Create(areas[i]).Field("m_health").GetValue<float>();
                    _setAreaHealth.Invoke(m, new object[] { 0L, i, h });
                }
            }
            Plugin.Log.LogInfo(Tag + $"泥の山 {piles} 個の真ん中 ±{N(half)}m を掘った（掘った塊 {dug}・残した塊 {kept}）");
        }

        private static bool DoorClosed(Door d)
        {
            ZNetView v = d.GetComponent<ZNetView>();
            return v != null && v.GetZDO() != null && v.GetZDO().GetInt(ZDOVars.s_state) == 0;
        }

        private static void CollectEnemies(bool first)
        {
            if (_watch.Count >= DungeonStuckProbeConfig.MaxEnemies.Value) return;
            var have = new HashSet<MonsterAI>(_watch.Select(w => w.AI));
            foreach (MonsterAI ai in UnityEngine.Object.FindObjectsOfType<MonsterAI>())
            {
                if (ai == null || have.Contains(ai)) continue;
                Character c = ai.GetComponent<Character>();
                if (c == null || c.IsPlayer() || c.IsTamed() || c.IsDead() || c.IsFlying() || c.IsBoss()) continue;
                if (!_bounds.Contains(c.transform.position)) continue;
                _watch.Add(new Watch { AI = ai, C = c, Name = Utils.GetPrefabName(c.gameObject), Spawned = !first, Start = c.transform.position });
                if (_watch.Count >= DungeonStuckProbeConfig.MaxEnemies.Value) break;
            }
        }

        private static void Force()
        {
            foreach (Watch w in _watch)
            {
                if (w.AI == null || w.C == null || w.C.IsDead()) continue;
                try
                {
                    _wakeup?.Invoke(w.AI, null);
                    _setAlerted?.Invoke(w.AI, new object[] { true });
                    _target(w.AI) = _puppet;
                    _lastKnown(w.AI) = _puppet.transform.position;
                    _beenAtLast(w.AI) = false;
                    _sensed(w.AI) = 0f;
                    _sinceAttack(w.AI) = 0f;
                }
                catch (Exception e) { FirstN.Log("dsp_force", 3, Tag + "狙わせられなかった: " + (e.InnerException ?? e).Message); }
            }
        }

        private static void Tracking()
        {
            ZNet.instance.SetReferencePosition(_ref);
            if (_puppet == null || _puppet.IsDead()) { Plugin.Log.LogInfo(Tag + "人形が消えた"); EndLocation(); return; }
            if (_puppet.GetHealth() < 900000f) _puppet.SetHealth(1000000f);
            float t = Time.time - _trackT0;
            if (Time.time >= _nextForce) { _nextForce = Time.time + 1f; if (t < 5f) CollectEnemies(false); Force(); }
            if (Time.time >= _nextSample)
            {
                _nextSample = Time.time + 1f;
                Sample(t);
            }
            if (t >= DungeonStuckProbeConfig.TrackSeconds.Value) EndLocation();
        }

        private static void Sample(float t)
        {
            Vector3 tp = _puppet.transform.position;
            float stuckSec = DungeonStuckProbeConfig.StuckSeconds.Value;
            float stuckMove = DungeonStuckProbeConfig.StuckMove.Value;
            int win = Mathf.Max(2, Mathf.RoundToInt(stuckSec));
            foreach (Watch w in _watch)
            {
                if (w.Gone || w.Fell) continue;
                if (w.C == null || w.AI == null) { w.Gone = true; continue; }
                if (w.C.IsDead()) { w.Gone = true; continue; }
                Vector3 p = w.C.transform.position;
                w.Hist.Add(p);
                if (p.y < _floorMin - 3f) { w.Fell = true; Plugin.Log.LogInfo(Tag + $"落ちた {w.Name} t={N(t)} 位置={P(p)} 出た位置={P(w.Start)}"); continue; }
                float dist = Vector3.Distance(p, tp);
                if (dist <= DungeonStuckProbeConfig.ReachMeters.Value) w.Reached = true;
                // 直近 win 秒の動いた幅（水平・最大の広がり）
                bool still = false;
                if (w.Hist.Count > win && dist > DungeonStuckProbeConfig.ReachMeters.Value && !w.C.InAttack())
                {
                    float span = 0f;
                    Vector3 a = w.Hist[w.Hist.Count - 1];
                    for (int i = w.Hist.Count - 1 - win; i < w.Hist.Count - 1; i++) span = Mathf.Max(span, Utils.DistanceXZ(a, w.Hist[i]) + Mathf.Abs(a.y - w.Hist[i].y));
                    still = span < stuckMove;
                }
                if (still)
                {
                    if (w.StillSince < 0f) w.StillSince = t - win;
                    w.MaxStill = Mathf.Max(w.MaxStill, t - w.StillSince);
                    if (!w.StuckLogged && t - w.StillSince >= stuckSec)
                    {
                        w.StuckLogged = true;
                        string cause = Describe(w, p, tp, out string why);
                        _tCause[Pass].TryGetValue(why, out int n);
                        _tCause[Pass][why] = n + 1;
                        Plugin.Log.LogInfo(Tag + $"挟まり {PassName} {w.Name} t={N(t)} 筋={why} 位置={P(p)} 距離={N(dist)} {cause}");
                    }
                }
                else w.StillSince = -1f;
                w.StuckNow = still && w.StillSince >= 0f && t - w.StillSince >= stuckSec;
            }
        }

        /// <summary>挟まった敵のその場の様子。why は筋の分類（扉・壁の中・経路網の外・経路なし・段差 のどれか）。</summary>
        private static string Describe(Watch w, Vector3 p, Vector3 tp, out string why)
        {
            bool pathOk = PathOk(w.AI);
            bool full = Pathfinding.instance != null && Pathfinding.instance.GetPath(p, tp, null, w.AI.m_pathAgentType, true);
            // 🔴 バニラの FindValidPoint は経路網の種類の番号を取り違えていて（(int)m_agentType を渡す）ほぼ必ず無しと返す。GetPath の最初の点で見る
            bool near = DungeonNav.Nearest(p, w.AI.m_pathAgentType, out Vector3 np);
            float meshGap = near ? Vector3.Distance(np, p) : -1f;
            bool partial = DungeonNav.PartialEnd(p, tp, w.AI.m_pathAgentType, out Vector3 pend);
            bool inWall = InsideSolid(w.C);
            Door nd = null;
            float ndd = 999f;
            foreach (Door d in UnityEngine.Object.FindObjectsOfType<Door>())
            {
                if (d == null) continue;
                float dd = Vector3.Distance(d.transform.position, p);
                if (dd < ndd) { ndd = dd; nd = d; }
            }
            bool doorClosed = nd != null && DoorClosed(nd);
            string room = NearestRoom(p);
            float mud = 999f;
            foreach (MineRock5 m in UnityEngine.Object.FindObjectsOfType<MineRock5>())
                if (m != null && Utils.GetPrefabName(m.gameObject).IndexOf("mud", StringComparison.OrdinalIgnoreCase) >= 0)
                    mud = Mathf.Min(mud, Vector3.Distance(m.transform.position, p));
            if (inWall) why = "壁の中";
            else if (!full && mud < 3f) why = "泥の山の残り";
            else if (nd != null && ndd < 4f && doorClosed) why = "閉じた扉";
            else if (!near || meshGap > 1.5f) why = "経路網の外";
            else if (!full && partial && Vector3.Distance(pend, p) < 2.5f) why = "途中までの経路の端";
            else if (!full) why = "経路なし";
            else why = "経路あり・進めない";
            return $"体格={w.AI.m_pathAgentType} 半径={N(w.C.GetRadius())} 地面={(w.C.IsOnGround() ? "立つ" : "浮く")} AIの経路={(pathOk ? "有" : "無")} 全経路={(full ? "有" : "無")} " +
                   $"経路網まで={(near ? N(meshGap) + "m" : "12m以内に無し")} 途中の端={(partial ? P(pend) + "・" + N(Vector3.Distance(pend, p)) + "m先" : "-")} 壁の中={(inWall ? "はい" : "いいえ")} 扉={(nd != null ? N(ndd) + "m・" + (doorClosed ? "閉" : "開") + "・" + Utils.GetPrefabName(nd.gameObject) : "無し")} 泥の山={(mud < 900f ? N(mud) + "m" : "無し")} 部屋={room} 出た位置={P(w.Start)}";
        }

        private static readonly Collider[] _hits = new Collider[32];

        internal static bool InsideSolid(Character c)
        {
            int mask = LayerMask.GetMask("Default", "static_solid", "Default_small", "piece");
            Vector3 center = c.transform.position + Vector3.up * Mathf.Max(0.5f, c.GetHeight() * 0.5f);
            int n = Physics.OverlapSphereNonAlloc(center, Mathf.Max(0.15f, c.GetRadius() * 0.4f), _hits, mask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                Collider col = _hits[i];
                if (col == null) continue;
                if (col.attachedRigidbody != null) continue;   // 生き物・動く物
                if (col.GetComponentInParent<Character>() != null) continue;
                return true;
            }
            return false;
        }

        private static string NearestRoom(Vector3 p)
        {
            if (_gen == null) return "?";
            Room best = null;
            float bd = float.MaxValue;
            foreach (Room r in _gen.GetComponentsInChildren<Room>())
            {
                float d = Vector3.Distance(r.transform.position, p);
                if (d < bd) { bd = d; best = r; }
            }
            return best != null ? Utils.GetPrefabName(best.gameObject) : "?";
        }

        private static void EndLocation()
        {
            int reached = 0, fell = 0, stuck = 0, moving = 0, gone = 0, stuckEnd = 0;
            foreach (Watch w in _watch)
            {
                if (w.Reached) reached++;
                else if (w.Fell) fell++;
                else if (w.StuckLogged) stuck++;
                else if (w.Gone) gone++;
                else moving++;
                if (w.StuckNow && !w.Reached) stuckEnd++;
            }
            int k = Pass;
            int unstuck = DungeonUnstuck.TakeCount();
            _tEnemies[k] += _watch.Count; _tReached[k] += reached; _tFell[k] += fell; _tStuck[k] += stuck; _tMoving[k] += moving; _tGone[k] += gone; _tStuckEnd[k] += stuckEnd; _tUnstuck[k] += unstuck;
            Plugin.Log.LogInfo(Tag + $"結果 {_locName} 回={PassName} 敵={_watch.Count} 届いた={reached} 挟まり={stuck} 最後まで挟まり={stuckEnd} 落ちた={fell} 動いている={moving} 消えた={gone} 抜けさせた={unstuck}");
            try
            {
                foreach (Watch w in _watch)
                    if (w.C != null && !w.C.IsDead()) ZNetScene.instance.Destroy(w.C.gameObject);
                if (_puppet != null) ZNetScene.instance.Destroy(_puppet.gameObject);
            }
            catch (Exception e) { Plugin.Log.LogWarning(Tag + "片づけで例外: " + e.Message); }
            _puppet = null;
            _watch.Clear();
            if (DungeonStuckProbeConfig.AB.Value && _pass == 0)
            {
                // 同じダンジョンで、対策ありをもう1回（湧き点から出し直す）
                _pass = 1;
                ForceUnstuck = 1;
                _phaseAt = Time.time - DungeonStuckProbeConfig.SettleSeconds.Value + 3f;   // 片づけの反映を3秒待つ
                _phase = Phase.Settling;
                return;
            }
            _phase = Phase.Next;
        }

        private static void Finish(string why)
        {
            _phase = Phase.Done;
            if (_refSaved && ZNet.instance != null) ZNet.instance.SetReferencePosition(_origRef);
            ForceUnstuck = -1;
            for (int k = 0; k < 2; k++)
            {
                if (_tLoc[k] == 0) continue;
                string causes = string.Join(" ", _tCause[k].OrderByDescending(x => x.Value).Select(x => x.Key + "=" + x.Value).ToArray());
                Plugin.Log.LogInfo(Tag + $"合計 回={(k == 1 ? "対策あり" : "対策なし")} 場所={_tLoc[k]} 敵={_tEnemies[k]} 届いた={_tReached[k]} 挟まり={_tStuck[k]} 最後まで挟まり={_tStuckEnd[k]} " +
                                   $"落ちた={_tFell[k]} 動いている={_tMoving[k]} 消えた={_tGone[k]} 筋=[{causes}] 抜けさせた={_tUnstuck[k]}");
            }
            Plugin.Log.LogInfo(Tag + $"{why} 飛ばした={_tSkipped} " + FinalMark);
        }

        /// <summary>サーバーが接続者のプレイヤーを作るのと同じ道で人形を作る（CombatProbe.MakePlayer と同じ）。</summary>
        private static Player MakePlayer(GameObject prefab, Vector3 pos)
        {
            int hash = prefab.name.GetStableHashCode();
            ZDO zdo = ZDOMan.instance.CreateNewZDO(pos, hash);
            GameObject go;
            bool prevUse = ZNetView.m_useInitZDO;
            ZDO prevInit = ZNetView.m_initZDO;
            try
            {
                zdo.Persistent = false;
                zdo.SetPrefab(hash);
                zdo.SetOwner(0L);
                ZNetView.m_useInitZDO = true;
                ZNetView.m_initZDO = zdo;
                go = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.identity);
            }
            finally
            {
                ZNetView.m_initZDO = prevInit;
                ZNetView.m_useInitZDO = prevUse;
                zdo.SetOwner(ZDOMan.GetSessionID());
            }
            Player p = go != null ? go.GetComponent<Player>() : null;
            if (p == null) throw new InvalidOperationException("プレイヤーの人形が作れなかった");
            return p;
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_DungeonStuckProbe
    {
        private static void Postfix() => DungeonStuckProbe.OnSceneUpdate();
    }

    /// <summary>バニラの Player.FixedUpdate は「持ち主が自分なのにローカルのプレイヤーでない Player」を消す（Destroying old local player）。人形だけ飛ばす。</summary>
    [HarmonyPatch(typeof(Player), "FixedUpdate")]
    public static class Player_FixedUpdate_DungeonStuckProbe
    {
        private static bool Prefix(Player __instance) => DungeonStuckProbe.Puppet == null || __instance != DungeonStuckProbe.Puppet;
    }

    [HarmonyPatch(typeof(Game), "FixedUpdate")]
    public static class Game_FixedUpdate_DungeonStuckProbe
    {
        private static void Postfix() => DungeonStuckProbe.HoldReference();
    }
}
