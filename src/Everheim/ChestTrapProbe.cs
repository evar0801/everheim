using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 299_ChestTrapProbe — 宝箱の罠3種を複製の専用サーバーの中で発動させて数える（検証専用・既定は無効・PoC 2026-11-23）。
    ///
    /// CombatProbe と同じ作り方: 上空 400m に床を出し、飼いならした骸骨の的（AI を止め、体力 10万、ダメージの効き目は全部「普通」）を
    /// 箱の位置のまわりに Dummies 体置く。引き寄せを数えるため、同じ高さの Enemies 体と、1つ上の床（+HeightGap m）の敵を置く。
    /// 矢 → タール → 毒の煙の順に ChestTrap.Fire を呼び、当たった数・ダメージ・毒の回数・狙いが的に向いた敵の数をログに出す。
    /// 最後の行は COMBAT_PROBE_END（tools/combat_probe.py の目印をそのまま使う）。
    /// </summary>
    internal static class ChestTrapProbeConfig
    {
        public const string Section = "299_ChestTrapProbe";
        public static ConfigEntry<bool> Run;
        public static ConfigEntry<int> Dummies, Enemies;
        public static ConfigEntry<float> EnemyDistance, HeightGap, PoisonWait;
        public static ConfigEntry<string> Dummy, Enemy;

        public static void Bind(ConfigFile c)
        {
            Run = c.Bind(Section, "Run", false, "🔴 検証用。true で、専用サーバーの起動後に罠3種を的へ発動させて数える（クライアントでは走らない）。");
            Dummies = c.Bind(Section, "Dummies", 3, "的（近くのプレイヤーの代わり）の数。");
            Dummy = c.Bind(Section, "Dummy", "Skeleton", "的にする生き物（飼いならし・AI を止める）。");
            Enemy = c.Bind(Section, "Enemy", "Skeleton", "引き寄せを数える敵。");
            Enemies = c.Bind(Section, "Enemies", 4, "同じ階層に置く敵の数（もう2体を1つ上の階層に置く）。");
            EnemyDistance = c.Bind(Section, "EnemyDistance", 45f, "敵を置く距離（m・骸骨が自分で的に気づかない遠さ）。");
            HeightGap = c.Bind(Section, "HeightGap", 20f, "上の階層の床の高さの差（m）。");
            PoisonWait = c.Bind(Section, "PoisonWait", 70f, "毒の煙のあと、毒が切れるまで待つ最長の秒数。");
        }
    }

    internal static class ChestTrapProbe
    {
        private const string Tag = "[Everheim/罠の検査] ";
        private static readonly Vector3 BasePos = new Vector3(60f, 400f, 0f);
        private enum Phase { Idle, Waiting, Running, Done }
        private static Phase _phase = Phase.Idle;
        private static float _readyAt, _lastWaitLog, _stepAt;
        private static int _step;
        private static Vector3 _origin;
        private static bool _refSaved;
        private static Vector3 _origRef;
        private static readonly List<GameObject> _spawned = new List<GameObject>();
        private static readonly List<Character> _dummies = new List<Character>();
        private static readonly List<Character> _enemiesSame = new List<Character>();
        private static readonly List<Character> _enemiesUp = new List<Character>();
        private static ChestTrapCast _cur;
        private static int _exceptions;
        private static string _firstException;
        private static readonly AccessTools.FieldRef<MonsterAI, Character> _target = AccessTools.FieldRefAccess<MonsterAI, Character>("m_targetCreature");
        private static string N(float v) => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

        public static void OnSceneUpdate()
        {
            if (_phase == Phase.Done) return;
            try
            {
                if (ChestTrapProbeConfig.Run == null || !ChestTrapProbeConfig.Run.Value) { _phase = Phase.Done; return; }
                if (ZNet.instance == null) return;
                if (!ZNet.instance.IsDedicated()) { _phase = Phase.Done; Plugin.Log.LogInfo(Tag + "専用サーバーではないので走らない。"); return; }
                if (_phase == Phase.Idle)
                {
                    if (ZNetScene.instance == null || ObjectDB.instance == null || ZoneSystem.instance == null || Game.instance == null) return;
                    _readyAt = Time.realtimeSinceStartup;
                    _phase = Phase.Waiting;
                    Plugin.Log.LogInfo(Tag + "有効。ゾーンが読み込まれたら、的と敵を出す。");
                    return;
                }
                if (_phase == Phase.Waiting)
                {
                    float waited = Time.realtimeSinceStartup - _readyAt;
                    if (waited < 3f) return;
                    if (!_refSaved) { _refSaved = true; _origRef = ZNet.instance.GetReferencePosition(); }
                    ZNet.instance.SetReferencePosition(BasePos);
                    if (!ZoneSystem.instance.IsZoneLoaded(BasePos))
                    {
                        if (waited - _lastWaitLog >= 15f) { _lastWaitLog = waited; Plugin.Log.LogInfo(Tag + $"待っている {N(waited)}s"); }
                        return;
                    }
                    _phase = Phase.Running;
                    Spawn();
                    return;
                }
                ZNet.instance.SetReferencePosition(BasePos);
                Tick();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError(Tag + "中止: " + e);
                Finish("中止（例外）");
            }
        }

        public static void HoldReference()
        {
            if ((_phase == Phase.Waiting || _phase == Phase.Running) && _refSaved && ZNet.instance != null)
                ZNet.instance.SetReferencePosition(BasePos);
        }

        private static GameObject Floor(Vector3 pos, float size)
        {
            var f = new GameObject("EverheimChestTrapProbeFloor");
            int layer = LayerMask.NameToLayer("static_solid");
            if (layer >= 0) f.layer = layer;
            f.transform.position = pos + new Vector3(0f, -0.5f, 0f);
            f.AddComponent<BoxCollider>().size = new Vector3(size, 1f, size);
            _spawned.Add(f);
            return f;
        }

        private static Character Make(string prefabName, Vector3 pos, bool dummy)
        {
            GameObject prefab = ZNetScene.instance.GetPrefab(prefabName) ?? throw new InvalidOperationException("無い: " + prefabName);
            GameObject go = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.LookRotation(_origin - pos == Vector3.zero ? Vector3.forward : (_origin - pos).normalized));
            _spawned.Add(go);
            Character c = go.GetComponent<Character>() ?? throw new InvalidOperationException("Character が無い: " + prefabName);
            if (dummy)
            {
                c.SetTamed(true);
                c.SetMaxHealth(100000f);
                c.SetHealth(100000f);
                c.m_damageModifiers = new HitData.DamageModifiers();   // ダメージの効き目は全部「普通」（骸骨の打撃に弱い等を外す）
                BaseAI ai = c.GetComponent<BaseAI>();
                if (ai != null) ai.enabled = false;
            }
            return c;
        }

        private static void Spawn()
        {
            Application.logMessageReceived += OnUnityLog;
            _origin = BasePos + new Vector3(0f, 0.1f, 0f);
            Floor(BasePos, 200f);
            Floor(BasePos + Vector3.up * ChestTrapProbeConfig.HeightGap.Value, 200f);
            int nd = Mathf.Max(1, ChestTrapProbeConfig.Dummies.Value);
            for (int i = 0; i < nd; i++)
            {
                float a = i * Mathf.PI * 2f / nd;
                float d = 4f + 2f * i;   // 4m・6m・8m…
                _dummies.Add(Make(ChestTrapProbeConfig.Dummy.Value, _origin + new Vector3(Mathf.Cos(a) * d, 0f, Mathf.Sin(a) * d), true));
            }
            int ne = Mathf.Max(0, ChestTrapProbeConfig.Enemies.Value);
            float ed = ChestTrapProbeConfig.EnemyDistance.Value;
            for (int i = 0; i < ne; i++)
            {
                float a = (i + 0.5f) * Mathf.PI * 2f / Mathf.Max(1, ne);
                _enemiesSame.Add(Make(ChestTrapProbeConfig.Enemy.Value, _origin + new Vector3(Mathf.Cos(a) * ed, 0f, Mathf.Sin(a) * ed), false));
            }
            for (int i = 0; i < 2; i++)
                _enemiesUp.Add(Make(ChestTrapProbeConfig.Enemy.Value, _origin + new Vector3(i == 0 ? 10f : -10f, ChestTrapProbeConfig.HeightGap.Value + 0.1f, 5f), false));
            _step = 0;
            _stepAt = Time.time + 4f;
            Plugin.Log.LogInfo(Tag + $"開始 的={nd}（{ChestTrapProbeConfig.Dummy.Value}・4〜{4 + 2 * (nd - 1)}m） 同じ階層の敵={ne}（{N(ed)}m） 上の階層の敵=2（+{N(ChestTrapProbeConfig.HeightGap.Value)}m）" +
                               $" 罠の値: 矢 {ChestTrapConfig.ArrowCount.Value}本×{N(ChestTrapConfig.ArrowDamage.Value)} タール {N(ChestTrapConfig.TarSeconds.Value)}s/{N(ChestTrapConfig.TarInterval.Value)}s×{N(ChestTrapConfig.TarDamage.Value)}" +
                               $" 毒 半径{N(ChestTrapConfig.PoisonRadius.Value)}m 合計{N(ChestTrapConfig.PoisonDamage.Value)} 長さ×{N(ChestTrapConfig.PoisonTtlMult.Value)} 間隔×{N(ChestTrapConfig.PoisonIntervalMult.Value)}");
        }

        private static int Targeting(IEnumerable<Character> enemies, out int anyTarget)
        {
            int n = 0; anyTarget = 0;
            foreach (Character e in enemies)
            {
                MonsterAI ai = e != null ? e.GetBaseAI() as MonsterAI : null;
                if (ai == null) continue;
                Character t = _target(ai);
                if (t != null) anyTarget++;
                if (t != null && _dummies.Contains(t)) n++;
            }
            return n;
        }

        private static float DistToDummies(Character e) => _dummies.Where(d => d != null).Select(d => Vector3.Distance(d.transform.position, e.transform.position)).DefaultIfEmpty(-1f).Min();

        private static void Tick()
        {
            foreach (Character d in _dummies) if (d != null && d.GetHealth() < 50000f) d.SetHealth(100000f);
            if (Time.time < _stepAt) return;
            switch (_step)
            {
                case 0:
                {
                    int t0 = Targeting(_enemiesSame, out int a0), u0 = Targeting(_enemiesUp, out int ua0);
                    Plugin.Log.LogInfo(Tag + $"罠の前: 同じ階層の敵で的を狙っている={t0}（何かを狙っている={a0}） 上の階層={u0}（{ua0}）");
                    _cur = ChestTrap.Fire(ChestTrapKind.Arrows, _origin + Vector3.up * 0.8f, _dummies, "検査");
                    _step = 1; _stepAt = Time.time + 1f; break;
                }
                case 1:
                    if (!_cur.Done) return;
                    Report(_cur);
                    _cur = ChestTrap.Fire(ChestTrapKind.Tar, _origin + Vector3.up * 0.8f, _dummies, "検査");
                    _step = 2; _stepAt = Time.time + 1f; break;
                case 2:
                {
                    if (!_cur.Done) return;
                    Report(_cur);
                    int t = Targeting(_enemiesSame, out int a), u = Targeting(_enemiesUp, out int ua);
                    Plugin.Log.LogInfo(Tag + $"タールの直後: 同じ階層の敵で的を狙っている={t}/{_enemiesSame.Count}（何かを狙っている={a}） 上の階層={u}/{_enemiesUp.Count}（{ua}）" +
                                       " 的までの距離=" + string.Join(",", _enemiesSame.Select(e => e != null ? N(DistToDummies(e)) : "-")));
                    _step = 3; _stepAt = Time.time + 8f; break;
                }
                case 3:
                    Plugin.Log.LogInfo(Tag + "タールの8秒後: 同じ階層の敵の的までの距離=" + string.Join(",", _enemiesSame.Select(e => e != null ? N(DistToDummies(e)) : "-")) +
                                       $"（初めは {N(ChestTrapProbeConfig.EnemyDistance.Value)}m 前後） 上の階層=" + string.Join(",", _enemiesUp.Select(e => e != null ? N(DistToDummies(e)) : "-")));
                    // 毒の前に敵を片づける（敵の攻撃が的のダメージに混ざらないように）
                    foreach (Character e in _enemiesSame.Concat(_enemiesUp)) if (e != null) { ZNetView nv = e.GetComponent<ZNetView>(); if (nv != null && nv.IsValid()) nv.Destroy(); }
                    _cur = ChestTrap.Fire(ChestTrapKind.Poison, _origin + Vector3.up * 0.8f, _dummies, "検査");
                    _step = 4; _stepAt = Time.time + 1f; break;
                case 4:
                {
                    bool any = _dummies.Any(d => d != null && d.GetSEMan().HaveStatusEffect("Poison".GetStableHashCode()));
                    if (_cur.Done && (!any || Time.time - _cur.StartTime > ChestTrapProbeConfig.PoisonWait.Value))
                    {
                        Report(_cur);
                        Finish("終了");
                    }
                    break;
                }
            }
        }

        private static void Report(ChestTrapCast c)
        {
            var parts = new List<string>();
            int i = 0;
            foreach (Character d in _dummies)
            {
                i++;
                if (d == null) { parts.Add($"的{i}=消えた"); continue; }
                c.Damage.TryGetValue(d, out float dmg);
                c.PoisonTicks.TryGetValue(d, out int ticks);
                bool tared = d.GetSEMan().HaveStatusEffect("Tared".GetStableHashCode());
                parts.Add($"的{i}({N(Vector3.Distance(d.transform.position, _origin))}m) 当たった={(c.HitChars.Contains(d) ? "はい" : "いいえ")} ダメージ={N(dmg)}" +
                          (c.Kind == ChestTrapKind.Poison ? $" 毒の回数={ticks}" : "") + (c.Kind == ChestTrapKind.Tar ? $" タール中={(tared ? "はい" : "いいえ")}" : ""));
            }
            Plugin.Log.LogInfo(Tag + $"結果 {c.Kind}: 弾={c.Shots} 当たり={c.Hits} 当たった人数={c.HitChars.Count}/{_dummies.Count} 引き寄せ（送った数）={c.Lured} 毒を付けた人数={c.Poisoned} 秒={N(Time.time - c.StartTime)} | " + string.Join(" | ", parts));
        }

        private static void OnUnityLog(string msg, string st, LogType type)
        {
            if (type != LogType.Exception) return;
            _exceptions++;
            if (_firstException == null) _firstException = msg.Length > 200 ? msg.Substring(0, 200) : msg;
        }

        private static void Finish(string why)
        {
            if (_phase == Phase.Done) return;
            _phase = Phase.Done;
            Application.logMessageReceived -= OnUnityLog;
            foreach (GameObject g in _spawned)
            {
                if (g == null) continue;
                ZNetView nv = g.GetComponent<ZNetView>();
                if (nv != null && nv.IsValid()) nv.Destroy(); else UnityEngine.Object.Destroy(g);
            }
            if (_refSaved && ZNet.instance != null) ZNet.instance.SetReferencePosition(_origRef);
            Plugin.Log.LogInfo(Tag + $"{why} Unity の例外={_exceptions}" + (_exceptions > 0 ? " 最初=" + _firstException : "") + " COMBAT_PROBE_END");
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_ChestTrapProbe
    {
        private static void Postfix() => ChestTrapProbe.OnSceneUpdate();
    }

    [HarmonyPatch(typeof(Game), "FixedUpdate")]
    public static class Game_FixedUpdate_ChestTrapProbe
    {
        private static void Postfix() => ChestTrapProbe.HoldReference();
    }
}
