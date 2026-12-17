using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **ボスの技を、複製の専用サーバーの中で実際に戦わせて確かめる**（検証専用・既定は無効・節 `94_CombatProbe`）。
    ///
    /// なぜ要るか（2026-10-15・作者「毎回私がゲームを起動しているのは効率が悪い。私たちで定石を作ろう」）:
    ///   `MotionPlayTest`（`52_MotionForge`）は Animator に動きを1本再生させるだけで、
    ///   **AI が相手を見て技を選ぶ・当たる・相手が飛ぶ**は出ない。ここはそこを埋める。
    ///
    /// 何をするか（専用サーバーでだけ・1回だけ）:
    ///   1. 原点の上空（高さ 400m）に 400m 四方の床を置き、その上に的とボスを出す（`GrabProbe` と同じ場所の作り方）。
    ///      専用サーバーは接続者がいないと基準位置を (1000000, 0, 1000000) に置き、そこから遠い物を片づけるので、
    ///      検査の間は基準位置を床へ向け続ける（`Game.FixedUpdate` の直後にも）。的は既定で**プレイヤーの人形**（`TickProbe` と同じ作り方）。生き物の名前を書けば、飼いならした生き物を的にする。
    ///   2. **平時**（`CalmSeconds` 秒）: ボスの体力を満タンに保つ。連携（`57_Combo`）は体力が下がるまで始まらない。
    ///   3. **連携**（`ComboSeconds` 秒）: ボスの体力を `ComboHealth` に下げて保つ。
    ///   4. ボスが始めた技・的に当たった技・その時の的の高さ（地面から）・押し出しで飛んだ水平距離を、
    ///      `[Everheim/戦闘の検査] 技 …`／`当たり …`／`飛んだ …` の行で出す。最後に `終了` の行。
    ///   判定は `tools/combat_probe.py` がログを読んで出す。
    ///
    /// 🔴 的は動かない（AI を切る）。体力は毎フレーム満タンに戻す（死なせない）。ボスは攻撃されないので体力は下がらない。
    /// 🔴 押し出しの距離は `Character.ApplyPushback` の式（力 × 鎧の補正 ÷ 体の重さ）で決まる。プレイヤーの人形なら
    ///   **鎧なしのプレイヤーと同じ**。生き物を的にしたときは重さが違うので、距離は参考にしかならない。
    /// </summary>
    internal static class CombatProbeConfig
    {
        public const string Section = "94_CombatProbe";

        public static ConfigEntry<bool> Run;
        public static ConfigEntry<string> Creature;
        public static ConfigEntry<string> Target;
        public static ConfigEntry<float> Distance;
        public static ConfigEntry<float> CalmSeconds;
        public static ConfigEntry<float> ComboSeconds;
        public static ConfigEntry<float> ComboHealth;
        public static ConfigEntry<float> TrackSeconds;
        public static ConfigEntry<float> OriginX;
        public static ConfigEntry<float> OriginZ;
        public static ConfigEntry<float> FlyEvery;
        public static ConfigEntry<int> ComboLevel;

        public static void Bind(ConfigFile config)
        {
            Run = config.Bind(Section, "Run", false,
                "検証専用。専用サーバー（複製）でだけ走る。ボスと的を出して戦わせ、`[Everheim/戦闘の検査] …` の行をログに出す。\n" +
                "読むのは tools/combat_probe.py。🔴 実運用では false のままにする（クライアントでは true でも走らない）。");
            Creature = config.Bind(Section, "Creature", "gd_king", "戦わせるボス（ゲーム内部の名前）。");
            Target = config.Bind(Section, "Target", "Skeleton",
                "的にする生き物（飼いならした扱いにして AI を止める）。体の重さと空気抵抗はプレイヤーに揃える。\n" +
                "🔴 `Player`（プレイヤーの人形）は 0.16 秒で片づけられて使えなかった（2026-10-15）。");
            Distance = config.Bind(Section, "Distance", 8f, "最初のボスと的の距離（m）。");
            CalmSeconds = config.Bind(Section, "CalmSeconds", 60f, "平時（ボスの体力を満タンに保つ）の長さ（秒）。");
            ComboSeconds = config.Bind(Section, "ComboSeconds", 120f, "連携（ボスの体力を下げて保つ）の長さ（秒）。");
            ComboHealth = config.Bind(Section, "ComboHealth", 0.25f, "連携の段で保つボスの体力の割合。`57_Combo.BelowHealth`（既定 0.3）より下にする。");
            TrackSeconds = config.Bind(Section, "TrackSeconds", 3f, "当たってから、的が飛んだ距離を数え続ける秒数。");
            OriginX = config.Bind(Section, "OriginX", 0f, "的を出す位置（x）。原点の上空の床（400m 四方）の中心からのずれ。");
            OriginZ = config.Bind(Section, "OriginZ", 0f, "的を出す位置（z）。床の中心からのずれ。");
            FlyEvery = config.Bind(Section, "FlyEvery", 0f, "0 より大きければ、ボスが地上で技の最中でないとき、この秒数ごとに飛び立たせる（モデルの空中の技を確かめる・2026-11-11）。0 で飛ばせない。");
            ComboLevel = config.Bind(Section, "ComboLevel", 0, "0 より大きければ、連携の段に入るときボスの星の段（Character.SetLevel・1＝星0）をこの値にする。星で解禁する雑魚の技（骸骨の技・SkeletonMoves.cs）を確かめる用（2026-11-23）。0 で変えない。");
        }
    }

    internal static class CombatProbe
    {
        public const string Tag = "[Everheim/戦闘の検査] ";

        private enum Phase { Idle, Waiting, Calm, Combo, Done }
        private static Phase _phase = Phase.Idle;
        private static float _t0;           // 平時の始まり（Time.time）
        private static float _comboAt;      // 連携の始まり
        private static float _endAt;
        private static float _readyAt;
        private static float _lastWaitLog = -999f;
        private static float _lastFly = -999f;
        private static bool _refSaved;
        private static Vector3 _origRef;
        private static Vector3 _origin;
        private static GameObject _floor;
        private const float TargetHp = 100000f;
        /// <summary>床の一辺（m）。踏みつけの打ち上げと押し出しで的は 50m 飛び、80m の床から落ちた（2026-10-15）。</summary>
        private const float FloorSize = 400f;
        /// <summary>原点の上空（GrabProbe と同じ。y が 3000 を超えると「屋内」扱いになるので超えない）。高さはここ（床の上面）から測る。</summary>
        private static readonly Vector3 BasePos = new Vector3(0f, 400f, 0f);

        internal static Humanoid Boss;
        internal static Character Target;
        private static GameObject _bossGo, _targetGo;
        private static float _bossMax;
        private static float _lastStompHit = -999f;
        private static string _stompName = "gd_king_stomp";

        private sealed class Track
        {
            public string Name; public float Push; public float T; public Vector3 P0; public float Max;
        }
        private static readonly List<Track> _tracks = new List<Track>();
        private static readonly Dictionary<string, int> _starts = new Dictionary<string, int>();
        private static int _hits, _exceptions;
        private static string _firstException = "";
        // 当たる前（耐性を掛ける前）の打・毒。RPC_Damage は hit を書き換えるので、前で控える（攻撃の倍率を確かめるため）
        private static float _preBlunt, _prePoison;
        // 毒霧（Aoe）を見た時刻。5秒おきに半径・持続・粒の数を出す（毒まき第2段階の大きさと重さの目安）
        private static readonly Dictionary<int, float> _aoeSeen = new Dictionary<int, float>();
        private static float _lastAoeScan = -999f;
        private const float AoeScanSeconds = 5f;
        // 踏みつけの当たりの直後、物理の1コマごとに的の状態を出す（押し出しと打ち上げの順番を確かめる・[V-284追記] の宿題）
        private static float _traceUntil = -999f, _traceT0;
        private const float TraceSeconds = 0.8f;
        private static float _lastComboDiag = -999f;
        private static readonly AccessTools.FieldRef<ZNet, double> _netTime = AccessTools.FieldRefAccess<ZNet, double>("m_netTime");
        private static readonly AccessTools.FieldRef<Character, Vector3> _push = AccessTools.FieldRefAccess<Character, Vector3>("m_pushForce");
        private static readonly AccessTools.FieldRef<Character, float> _groundTouch = AccessTools.FieldRefAccess<Character, float>("m_lastGroundTouch");
        private static readonly AccessTools.FieldRef<Character, bool> _groundContact = AccessTools.FieldRefAccess<Character, bool>("m_groundContact");
        private static readonly AccessTools.FieldRef<Character, float> _jumpTimer = AccessTools.FieldRefAccess<Character, float>("m_jumpTimer");
        private static readonly AccessTools.FieldRef<Character, Vector3> _moveDir = AccessTools.FieldRefAccess<Character, Vector3>("m_moveDir");

        private static string PhaseName => _phase == Phase.Combo ? "連携" : "平時";
        private static float T => Time.time - _t0;
        private static string N(float v) => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

        public static void OnSceneUpdate()
        {
            if (_phase == Phase.Done) return;
            try
            {
                if (CombatProbeConfig.Run == null || !CombatProbeConfig.Run.Value) { _phase = Phase.Done; return; }
                if (ZNet.instance == null) return;
                if (!ZNet.instance.IsDedicated())
                {
                    _phase = Phase.Done;
                    Plugin.Log.LogInfo(Tag + "専用サーバーではないので走らない。");
                    return;
                }
                if (_phase == Phase.Idle)
                {
                    if (!Ready()) return;
                    _readyAt = Time.realtimeSinceStartup;
                    _phase = Phase.Waiting;
                    Plugin.Log.LogInfo(Tag + "有効。ゾーンが読み込まれたら、的とボスを出す。");
                    return;
                }
                if (_phase == Phase.Waiting)
                {
                    float waited = Time.realtimeSinceStartup - _readyAt;
                    if (waited < 3f) return;
                    // 🔴 サーバーがゾーンを作り、物を出して AI を動かすのは ZNet の基準位置の周りだけ。
                    //   接続者のいない専用サーバーの基準位置は (1000000, 1000000)（2026-10-15 実測）で、どのゾーンも読み込まれない。
                    //   だから検査の間だけ、基準位置を的のそばへ置く（毎フレーム。終わったら元へ戻す）。
                    Vector3 r = ZNet.instance.GetReferencePosition();
                    Vector3 o = BasePos + new Vector3(CombatProbeConfig.OriginX.Value, 0f, CombatProbeConfig.OriginZ.Value);
                    if (!_refSaved) { _refSaved = true; _origRef = r; }
                    ZNet.instance.SetReferencePosition(o);
                    bool loaded = ZoneSystem.instance.IsZoneLoaded(o);
                    if (!loaded)
                    {
                        if (waited - _lastWaitLog >= 15f)
                        {
                            _lastWaitLog = waited;
                            Plugin.Log.LogInfo(Tag + $"待っている {N(waited)}s: 基準位置=({N(r.x)},{N(r.z)}) 的の位置=({N(o.x)},{N(o.z)}) のゾーンがまだ読み込まれていない");
                        }
                        return;
                    }
                    _phase = Phase.Calm;   // 🔴 出す前に進める（途中で落ちても2回目は出さない）
                    _origin = o;
                    Plugin.Log.LogInfo(Tag + $"ゾーンが読み込まれた {N(waited)}s（元の基準位置=({N(_origRef.x)},{N(_origRef.z)})）");
                    Spawn(o);
                    return;
                }
                Tick();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError(Tag + "中止: " + e);
                Finish("中止（例外）");
            }
        }

        private static bool Ready()
        {
            return ZNetScene.instance != null && ObjectDB.instance != null && ZDOMan.instance != null &&
                   ZoneSystem.instance != null && Game.instance != null;
        }

        private static void Spawn(Vector3 o)
        {
            Application.logMessageReceived += OnUnityLog;
            GameObject bossPrefab = ZNetScene.instance.GetPrefab(CombatProbeConfig.Creature.Value);
            if (bossPrefab == null) throw new InvalidOperationException("ボスが無い: " + CombatProbeConfig.Creature.Value);
            string tname = CombatProbeConfig.Target.Value;
            GameObject targetPrefab = ZNetScene.instance.GetPrefab(tname);
            if (targetPrefab == null) throw new InvalidOperationException("的が無い: " + tname);

            // 地形ではなく上空の床で戦わせる（GrabProbe と同じ。ゾーンの地形の読み込みを待たなくてよく、高さの基準がはっきりする）
            _floor = new GameObject("EverheimCombatProbeFloor");
            int layer = LayerMask.NameToLayer("static_solid");
            if (layer >= 0) _floor.layer = layer;
            _floor.transform.position = BasePos + new Vector3(0f, -0.5f, 0f);
            _floor.AddComponent<BoxCollider>().size = new Vector3(FloorSize, 1f, FloorSize);
            o.y = BasePos.y + 0.1f;
            Vector3 b = o + new Vector3(CombatProbeConfig.Distance.Value, 0f, 0f);

            if (tname == "Player")
            {
                Player p = MakePlayer(targetPrefab, o);
                p.SetPlayerID(9494L, "EvCombatProbe");
                Target = p;
            }
            else
            {
                GameObject tg = UnityEngine.Object.Instantiate(targetPrefab, o, Quaternion.identity);
                Target = tg.GetComponent<Character>();
                if (Target == null) throw new InvalidOperationException("的に Character が付いていない: " + tname);
                Target.SetTamed(true);
                // 押し出しの式は 力 × 鎧の補正 ÷ 体の重さ。重さと空気抵抗をプレイヤーに揃え、飛ぶ距離をプレイヤーに近づける
                Rigidbody tb = Target.GetComponent<Rigidbody>();
                Rigidbody pb = ZNetScene.instance.GetPrefab("Player")?.GetComponent<Rigidbody>();
                if (tb != null && pb != null)
                {
                    Plugin.Log.LogInfo(Tag + $"的の体をプレイヤーに揃える: 重さ {N(tb.mass)}→{N(pb.mass)}・空気抵抗 {N(tb.drag)}→{N(pb.drag)}・" +
                                       $"鎧の補正 {N(Target.GetEquipmentMovementModifier())}");
                    tb.mass = pb.mass;
                    tb.drag = pb.drag;
                }
            }
            _targetGo = Target.gameObject;
            // 🔴 毎フレーム満タンに戻すだけでは、一撃で最大体力を超えると死ぬ（骸骨は 10 秒で消えた・2026-10-15）。最大体力を大きくする
            Target.SetMaxHealth(TargetHp);
            Target.SetHealth(TargetHp);
            BaseAI tai = Target.GetComponent<BaseAI>();
            if (tai != null) tai.enabled = false;     // 的は動かない

            _bossGo = UnityEngine.Object.Instantiate(bossPrefab, b, Quaternion.LookRotation(o - b));
            Boss = _bossGo.GetComponent<Humanoid>();
            if (Boss == null) throw new InvalidOperationException("ボスに Humanoid が付いていない");
            _bossMax = Boss.GetMaxHealth();

            Rigidbody rb = Target.GetComponent<Rigidbody>();
            _t0 = Time.time;
            ModerRaid.HoldLeave = true;   // 人のいない複製では、モデルが「全員が離れた」として飛び去る（2026-11-11・開始 9 秒で消えた）
            _comboAt = _t0 + CombatProbeConfig.CalmSeconds.Value;
            _endAt = _comboAt + CombatProbeConfig.ComboSeconds.Value;
            Plugin.Log.LogInfo(Tag + $"開始 ボス={Boss.name} 的={Target.name} 的の重さ={N(rb != null ? rb.mass : 0f)} " +
                               $"距離={N(Vector3.Distance(o, b))} 平時={N(CombatProbeConfig.CalmSeconds.Value)}s " +
                               $"連携={N(CombatProbeConfig.ComboSeconds.Value)}s 連携の体力={N(CombatProbeConfig.ComboHealth.Value)} 位置=({N(o.x)},{N(o.y)},{N(o.z)})");
        }

        /// <summary>サーバーが接続者のプレイヤーを作るのと同じ道（持ち主でない Awake）で作る。理由は TickProbe の注記。</summary>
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

        private static void Tick()
        {
            ZNet.instance.SetReferencePosition(RefPoint());
            // 🔴 本体はプレイヤーが1人もいないと世界の時刻を進めない（`ZNet.UpdateNetTime`: `GetNrOfPlayers() > 0` のときだけ足す）。
            //   連携の間隔は ZDO に世界の時刻で載る（`57_Combo`）ので、進めないと第一セットの後の 20秒 が永久に来ない（2026-10-22 実測・2040.00 のまま）。
            //   検査の間は、プレイヤーがいるときと同じ分だけ進める。
            if (ZNet.instance.GetNrOfPlayers() == 0) _netTime(ZNet.instance) += Time.deltaTime;
            if (Boss == null || Target == null || Boss.IsDead() || Target.IsDead())
            {
                Finish("中止（" + Why("ボス", Boss) + "・" + Why("的", Target) + "）");
                return;
            }
            if (_phase == Phase.Calm && Time.time >= _comboAt)
            {
                _phase = Phase.Combo;
                Plugin.Log.LogInfo(Tag + $"段 t={N(T)} 連携へ（ボスの体力を {N(CombatProbeConfig.ComboHealth.Value * 100f)}% にする）");
                int lv = CombatProbeConfig.ComboLevel.Value;
                if (lv > 0)
                {
                    // 🔴 Everheim の星の抽選（CreatureLevels）は ZDO に星の無い個体への最初の SetLevel を振り直す。その1回だけ止める（2026-11-23）
                    bool prev = CreatureLevels.SuppressRoll;
                    CreatureLevels.SuppressRoll = true;
                    try { Boss.SetLevel(lv); } finally { CreatureLevels.SuppressRoll = prev; }
                    _bossMax = Boss.GetMaxHealth();
                    Plugin.Log.LogInfo(Tag + $"段 t={N(T)} ボスの星の段を {lv}（星 {lv - 1}）にした（体力の上限 {N(_bossMax)}）");
                }
            }
            if (Time.time >= _endAt) { Finish("終了"); return; }

            float want = _phase == Phase.Combo ? _bossMax * CombatProbeConfig.ComboHealth.Value : _bossMax;
            if (Mathf.Abs(Boss.GetHealth() - want) > 1f) Boss.SetHealth(want);
            float flyEvery = CombatProbeConfig.FlyEvery.Value;
            if (flyEvery > 0f && !Boss.IsFlying() && !Boss.InAttack() && Time.time - _lastFly >= flyEvery)
            {
                _lastFly = Time.time;
                Boss.TakeOff();
                Plugin.Log.LogInfo(Tag + $"飛ばせた t={N(T)}");
            }
            if (Target.GetHealth() < Target.GetMaxHealth()) Target.SetHealth(Target.GetMaxHealth());

            for (int i = _tracks.Count - 1; i >= 0; i--)
            {
                Track k = _tracks[i];
                float d = Flat(Target.transform.position - k.P0);
                if (d > k.Max) k.Max = d;
                if (Time.time - k.T >= CombatProbeConfig.TrackSeconds.Value)
                {
                    Plugin.Log.LogInfo(Tag + $"飛んだ t={N(T)} 技名={k.Name} 押し出し={N(k.Push)} 最大の水平距離={N(k.Max)} " +
                                       $"{N(CombatProbeConfig.TrackSeconds.Value)}秒後={N(d)}");
                    _tracks.RemoveAt(i);
                }
            }
            if (Time.time - _lastAoeScan >= AoeScanSeconds) { _lastAoeScan = Time.time; ScanAoe(); }
            if (_phase == Phase.Combo && Time.time - _lastComboDiag >= 10f)
            {
                _lastComboDiag = Time.time;
                Plugin.Log.LogInfo(Tag + $"連携の状態 t={N(T)} {Combo.Diag(Boss)} 水平={N(Flat(Target.transform.position - Boss.transform.position))}");
            }
        }

        /// <summary>的の物理の状態（水平の速さ・上下の速さ・押し出し・接地）を1行の断片にする。</summary>
        private static string Phys(Character c)
        {
            Rigidbody rb = c.GetComponent<Rigidbody>();
            Vector3 v = rb != null ? rb.velocity : Vector3.zero;
            return $"高さ={N(Height(c))} 水平の速さ={N(Flat(v))} 上下の速さ={N(v.y)} 押し出し={N(_push(c).magnitude)} " +
                   $"接地={(c.IsOnGround() ? 1 : 0)} 接地からの秒={N(_groundTouch(c))} 接触={(_groundContact(c) ? 1 : 0)} " +
                   $"跳びの秒={N(_jumpTimer(c))} 眠り={(rb != null && rb.IsSleeping() ? 1 : 0)} よろめき={(c.IsStaggering() ? 1 : 0)} " +
                   $"歩く向き={N(_moveDir(c).magnitude)}";
        }

        /// <summary>`Character.CustomFixedUpdate` の後に呼ぶ。踏みつけの当たりから `TraceSeconds` の間だけ出す。</summary>
        internal static void TraceFixed(Character c)
        {
            if (c != Target || Time.time > _traceUntil) return;
            Plugin.Log.LogInfo(Tag + $"物理 踏みつけから={N(Time.time - _traceT0)} {Phys(c)}");
        }

        /// <summary>ボスの近く（60m）の Aoe を、名前・半径・持続・生まれてからの秒数・粒の数（子の ParticleSystem の合計）で出す。</summary>
        private static void ScanAoe()
        {
            foreach (Aoe a in UnityEngine.Object.FindObjectsOfType<Aoe>())
            {
                if (a == null || Flat(a.transform.position - Boss.transform.position) > 60f) continue;
                int id = a.GetInstanceID();
                if (!_aoeSeen.TryGetValue(id, out float born)) { born = Time.time; _aoeSeen[id] = born; }
                int particles = 0, systems = 0;
                foreach (ParticleSystem ps in a.GetComponentsInChildren<ParticleSystem>())
                {
                    systems++;
                    particles += ps.particleCount;
                }
                Plugin.Log.LogInfo(Tag + $"毒霧 t={N(T)} 段={PhaseName} 名前={a.name} id={id} 半径={N(a.m_radius)} 持続={N(a.m_ttl)} " +
                                   $"生まれてから={N(Time.time - born)} 粒={particles} 粒の系統={systems} " +
                                   $"的との水平={N(Flat(Target.transform.position - a.transform.position))}");
            }
        }

        internal static void BeforeTargetDamaged(HitData hit)
        {
            _preBlunt = hit.m_damage.m_blunt;
            _prePoison = hit.m_damage.m_poison;
        }

        private static string SeName(int hash)
        {
            if (hash == 0 || ObjectDB.instance == null) return "-";
            StatusEffect se = ObjectDB.instance.GetStatusEffect(hash);
            return se != null ? se.name : hash.ToString();
        }

        /// <summary>
        /// 🔴 本体の `Game.FixedUpdate` は専用サーバーで毎回、基準位置を (1000000, 0, 1000000) へ戻す（GrabProbe の実測）。
        ///   戻されたままだと、出したボスと的は次の `ZNetScene.Update` で片づけられる。その直後にも置き直す（下のパッチ）。
        /// </summary>
        public static void HoldReference()
        {
            if ((_phase == Phase.Waiting || _phase == Phase.Calm || _phase == Phase.Combo) && _refSaved && ZNet.instance != null)
                ZNet.instance.SetReferencePosition(RefPoint());
        }

        /// <summary>基準位置は的に付いていく（的が飛んでも、サーバーの読み込み範囲から外れて片づけられないように）。</summary>
        private static Vector3 RefPoint()
        {
            if (Target != null) return Target.transform.position;
            return _origin == Vector3.zero ? BasePos : _origin;
        }

        private static float Flat(Vector3 v) { v.y = 0f; return v.magnitude; }

        /// <summary>ボスの正面と、ボスから相手への向きの開き（度・水平）。追従の目安。</summary>
        private static float FacingAngle(Character from, Character to)
        {
            Vector3 f = from.transform.forward; f.y = 0f;
            Vector3 d = to.transform.position - from.transform.position; d.y = 0f;
            return d.sqrMagnitude < 1e-4f ? 0f : Vector3.Angle(f, d);
        }

        private static string Why(string label, Character c)
        {
            if (c == null) return label + "が消えた";
            if (c.IsDead()) return label + "が死んだ（体力 " + N(c.GetHealth()) + "）";
            return label + "は無事";
        }

        private static float Height(Character c)
        {
            Vector3 p = c.transform.position;
            return p.y - BasePos.y;
        }

        internal static string ItemName(Humanoid h)
        {
            ItemDrop.ItemData w = h != null ? h.GetCurrentWeapon() : null;
            if (w == null) return "-";
            // 攻撃一式（m_defaultItems）から同じ m_shared を持つものを探し、ゲーム内部の名前で出す。
            // 🔴 m_dropPrefab を先に見ない。Everheim が複製した技は m_dropPrefab が EpicLoot の EL_DummyPrefab を指したままで、
            //   大骨の足した技が全部 EL_DummyPrefab と数えられた（[V-301] 躓き5・Q-15）。
            if (h.m_defaultItems != null)
                foreach (GameObject go in h.m_defaultItems)
                {
                    ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                    if (d != null && d.m_itemData.m_shared == w.m_shared) return go.name;
                }
            // m_dropPrefab は、その prefab が同じ m_shared を持つとき（ふつうの武器）だけ信じる。
            ItemDrop dp = w.m_dropPrefab != null ? w.m_dropPrefab.GetComponent<ItemDrop>() : null;
            if (dp != null && dp.m_itemData.m_shared == w.m_shared) return w.m_dropPrefab.name;
            // 🔴 長老の Everheim の技では参照が一致せず、表示名の鍵のまま出た（2026-10-15）。鍵（$everheim_…）が同じものを攻撃一式から探す。
            // 🔴 鍵が同じものが複数あるときは、動きの名前も同じものを選ぶ。モデルは EpicBossFights が攻撃一式を作り直していて参照が一致せず、
            //   左右のひっかきが同じ鍵の噛みつき（先に並ぶ）と数えられた（Q-18・2026-10-29）。動きの同じものが無ければ、前と同じく最初の1つ。
            if (h.m_defaultItems != null)
            {
                string anim = w.m_shared.m_attack != null ? w.m_shared.m_attack.m_attackAnimation : null;
                GameObject first = null;
                foreach (GameObject go in h.m_defaultItems)
                {
                    ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                    if (d == null || d.m_itemData.m_shared == null || d.m_itemData.m_shared.m_name != w.m_shared.m_name) continue;
                    if (first == null) first = go;
                    if (d.m_itemData.m_shared.m_attack != null && d.m_itemData.m_shared.m_attack.m_attackAnimation == anim) return go.name;
                }
                if (first != null) return first.name;
            }
            // 判定側（combat_probe.py）は $ と大文字小文字を無視して突き合わせる
            if (w.m_dropPrefab != null && w.m_dropPrefab.name != "EL_DummyPrefab") return w.m_dropPrefab.name;
            return w.m_shared.m_name;
        }

        internal static void OnAttackStarted(Humanoid h)
        {
            if (_phase != Phase.Calm && _phase != Phase.Combo) return;
            string name = ItemName(h);
            _starts[PhaseName + "|" + name] = (_starts.TryGetValue(PhaseName + "|" + name, out int c) ? c : 0) + 1;
            string sinceStomp = _lastStompHit > 0f ? N(Time.time - _lastStompHit) : "-";
            Plugin.Log.LogInfo(Tag + $"技 t={N(T)} 段={PhaseName} 体力={N(h.GetHealthPercentage() * 100f)}% 技名={name} " +
                               $"相手の高さ={N(Height(Target))} 水平={N(Flat(Target.transform.position - h.transform.position))} " +
                               $"踏みつけの当たりから={sinceStomp}");
        }

        internal static void OnTargetDamaged(Character victim, HitData hit)
        {
            if (_phase != Phase.Calm && _phase != Phase.Combo) return;
            Humanoid att = hit.GetAttacker() as Humanoid;
            if (att != Boss) return;
            string name = ItemName(att);
            _hits++;
            if (name == _stompName)
            {
                _lastStompHit = Time.time;
                _traceT0 = Time.time;
                _traceUntil = Time.time + TraceSeconds;
                // RPC_Damage の Postfix ＝ 本体の ApplyPushback と、打ち上げ（SE が付いた所の Launch.Kick）が済んだ後
                Plugin.Log.LogInfo(Tag + $"物理 踏みつけから=当たり直後 {Phys(victim)}");
            }
            Plugin.Log.LogInfo(Tag + $"当たり t={N(T)} 段={PhaseName} 技名={name} 押し出し={N(hit.m_pushForce)} " +
                               $"ダメージ={N(hit.GetTotalDamage())} 相手の高さ={N(Height(victim))} " +
                               $"元の打={N(_preBlunt)} 元の毒={N(_prePoison)} 付ける弱体={SeName(hit.m_statusEffectHash)} " +
                               $"的の状態=[{string.Join(",", victim.GetSEMan().GetStatusEffects().Select(s => s.name).ToArray())}] " +
                               $"水平={N(Flat(victim.transform.position - att.transform.position))} 正面からの角度={N(FacingAngle(att, victim))}");
            if (hit.m_pushForce > 0f)
                _tracks.Add(new Track { Name = name, Push = hit.m_pushForce, T = Time.time, P0 = victim.transform.position });
        }

        private static void Finish(string why)
        {
            if (_phase == Phase.Done) return;
            _phase = Phase.Done;
            ModerRaid.HoldLeave = false;
            Application.logMessageReceived -= OnUnityLog;
            string starts = string.Join(" ", _starts.OrderBy(kv => kv.Key).Select(kv => kv.Key.Replace('|', ':') + "=" + kv.Value));
            try
            {
                if (_bossGo != null) ZNetScene.instance.Destroy(_bossGo);
                if (_targetGo != null) ZNetScene.instance.Destroy(_targetGo);
            }
            catch (Exception e) { Plugin.Log.LogWarning(Tag + "後片付けで例外: " + e.Message); }
            if (_floor != null) UnityEngine.Object.Destroy(_floor);
            if (_refSaved && ZNet.instance != null) ZNet.instance.SetReferencePosition(_origRef);
            Boss = null; Target = null;
            // 🔴 最後の行の目印は英字だけ（tools/combat_probe.py が PowerShell へ渡す。日本語は渡る途中で化けた・2026-10-15）
            Plugin.Log.LogInfo(Tag + $"{why} t={N(Time.time - _t0)} 当たり={_hits} 始めた技=[{starts}] " +
                               $"Unity の例外={_exceptions}" + (_exceptions > 0 ? " 最初=" + _firstException : "") + " COMBAT_PROBE_END");
        }

        private static void OnUnityLog(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Exception) return;
            if (_exceptions++ == 0)
            {
                string[] st = (stackTrace ?? "").Split('\n');
                _firstException = condition + (st.Length > 0 ? " ← " + st[0].Trim() : "");
            }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_CombatProbe
    {
        private static void Postfix() => CombatProbe.OnSceneUpdate();
    }

    [HarmonyPatch(typeof(Game), "FixedUpdate")]
    public static class Game_FixedUpdate_CombatProbe
    {
        private static void Postfix() => CombatProbe.HoldReference();
    }

    [HarmonyPatch(typeof(Character), nameof(Character.CustomFixedUpdate))]
    public static class Character_CustomFixedUpdate_CombatProbe
    {
        private static void Postfix(Character __instance)
        {
            if (CombatProbe.Target == null || __instance != CombatProbe.Target) return;
            CombatProbe.TraceFixed(__instance);
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.StartAttack))]
    public static class Humanoid_StartAttack_CombatProbe
    {
        private static void Postfix(Humanoid __instance, bool __result)
        {
            if (!__result || CombatProbe.Boss == null || __instance != CombatProbe.Boss) return;
            CombatProbe.OnAttackStarted(__instance);
        }
    }

    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    public static class Character_RPC_Damage_CombatProbe
    {
        private static void Prefix(Character __instance, HitData hit)
        {
            if (CombatProbe.Target == null || __instance != CombatProbe.Target || hit == null) return;
            CombatProbe.BeforeTargetDamaged(hit);
        }

        private static void Postfix(Character __instance, HitData hit)
        {
            if (CombatProbe.Target == null || __instance != CombatProbe.Target || hit == null) return;
            CombatProbe.OnTargetDamaged(__instance, hit);
        }
    }
}
