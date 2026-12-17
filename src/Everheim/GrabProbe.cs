using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 検証専用。掴みの腕の向け直し（`GrabAim.cs`・`66_GrabAim`）を、複製の専用サーバーの中で測る（[V-249] の①〜④）。
    ///
    /// 何をするか:
    ///   原点の上空に床を置き、長老と身代わり（手なずけた扱いの人型の生き物。AI は止める）を出す。
    ///   固定の測定: 長老の AI を止め、身代わりを決めた位置に固定して掴みを出す。「測るだけ」と「効かせる」で1回ずつ。
    ///   自然な測定: 長老の AI を動かし、第一セット（咆哮 → 踏みつけ → 掴み）を出させて、時刻と身代わりの高さを取る。
    ///
    /// 🔴 走る条件は「`Run` = true」かつ「専用サーバー」。1回の起動で1回だけ。
    /// 🔴 どの道を通っても、最後に `GRABPROBE_END` の行を出す（失敗の中身はその前の行）。
    /// 🔴 このモジュールは数字をログへ出すだけ。表にするのは `docs/research/motion_grab_aim/parse_grab_probe.py`。
    ///
    /// ログの行の種類（先頭の1語）: I=条件 / T=測定の始まり / S=掴みの間の1コマ / E=出来事 / D=身代わりの高さ / A=ステートの切り替わり / TEND=測定の終わり
    /// </summary>
    internal static class GrabProbeConfig
    {
        public const string Section = "53_GrabProbe";

        public static ConfigEntry<bool> Run;
        public static ConfigEntry<string> Dummy;
        public static ConfigEntry<string> Item;
        public static ConfigEntry<string> Positions;
        public static ConfigEntry<int> NaturalRuns;
        public static ConfigEntry<float> NaturalDist;

        public static void Bind(ConfigFile config)
        {
            Run = config.Bind(Section, "Run", false,
                "検証専用。専用サーバー（複製）でだけ走る。掴みの腕の向け直し（66_GrabAim）を起動時に1回だけ測り、\n" +
                "`[Everheim/grabprobe] …` の形でログに出す。最後に必ず `GRABPROBE_END` の行を出す。\n" +
                "🔴 実運用では false のままにする（クライアントでは true でも走らない）。");
            Dummy = config.Bind(Section, "Dummy", "Skeleton", "身代わりにする生き物（prefab 名）。手なずけた扱いにして AI を止める。");
            Item = config.Bind(Section, "Item", "Everheim_elder_grab", "固定の測定で出す攻撃（アイテム名）。");
            Positions = config.Bind(Section, "Positions", "0,0,4;0,3,4;0,6,4;2.5,4,3.5;0,14,4",
                "固定の測定で身代わりの足元を置く位置。長老の足元から見た「右,上,前」（m）を `;` で区切る。");
            NaturalRuns = config.Bind(Section, "NaturalRuns", 1, "自然な測定（第一セット）を、測るだけ・効かせるのそれぞれで何回やるか。");
            NaturalDist = config.Bind(Section, "NaturalDist", 4f, "自然な測定で、身代わりを長老の前の何 m に置くか。");
        }
    }

    internal static class GrabProbe
    {
        public const string Tag = "[Everheim/grabprobe] ";
        public const string EndMark = "GRABPROBE_END";

        /// <summary>原点の上空（専用サーバーは原点のまわりを常に読み込んでいる。`ZNet.m_referencePosition` の既定が原点）。</summary>
        private static readonly Vector3 BasePos = new Vector3(0f, 400f, 0f);
        private const float StartDelay = 2f;
        private const float MaxRealSeconds = 420f;
        private const int MaxFrames = 500;

        private static bool _done;
        private static float _readyAt = -1f;
        private static float _startReal;
        private static int _startFrame;
        private static float _startTime;
        private static readonly Stack<IEnumerator> _stack = new Stack<IEnumerator>();
        private static bool _started;
        private static bool _setupDone, _lostLogged;
        private static Vector3 _refBefore;

        private static GameObject _floor, _bossGo, _dummyGo;
        private static Humanoid _boss;
        private static Character _dummy;
        private static MonsterAI _bossAi;
        private static BaseAI _dummyAi;
        private static Animator _anim;
        private static Rigidbody _bossBody, _dummyBody;
        private static Transform _hand;

        private static bool _holdOn;
        private static Vector3 _hold;
        private static float _speedAtUpdate = 1f;
        private static int _animMoves, _handMoves, _settleFrames;
        private static float _lastNorm = -1f;
        private static Vector3 _lastHandLocal;

        private static int _tests, _fails;
        private static int _unityExceptions;
        private static string _unityExceptionFirst = "";

        private sealed class Frame
        {
            public float T;
            public GrabAim.Sample S;
            public float SpeedUpd, SpeedNow;
            public Vector3 BossPos;
            public Quaternion BossRot;
        }

        private sealed class Rec
        {
            public string Id;
            public float T0;
            public bool Trace;
            public bool GrabStarted;
            public bool GrabTrigger;     // 掴みの当たる合図が出た
            public bool GrabSeen;        // 掴みのステートに入った
            public bool GrabLeft;        // 入った後で出た
            public string LastG = "";
            public bool AnyAttack;
            public int LastState;
            public bool LastGround = true;
            public float LastTraceAt = -10f;
            public readonly List<Frame> Frames = new List<Frame>();
        }
        private static Rec _rec;

        private static readonly AccessTools.FieldRef<Character, Rigidbody> _charBody =
            AccessTools.FieldRefAccess<Character, Rigidbody>("m_body");
        private static readonly FieldInfo _atkChar = AccessTools.Field(typeof(Attack), "m_character");
        private static readonly FieldInfo _atkWeapon = AccessTools.Field(typeof(Attack), "m_weapon");
        private static readonly FieldInfo _humCurAttack = AccessTools.Field(typeof(Humanoid), "m_currentAttack");
        private static readonly FieldInfo _atkDone = AccessTools.Field(typeof(Attack), "m_attackDone");
        private static readonly FieldInfo _atkWasIn = AccessTools.Field(typeof(Attack), "m_wasInAttack");
        private static readonly int AttackTag = Animator.StringToHash("attack");
        private static readonly MethodInfo _aiSetTarget =
            AccessTools.Method(typeof(MonsterAI), "SetTarget", new Type[] { typeof(Character) });

        // ------------------------------------------------------------------
        // いつ走るか
        // ------------------------------------------------------------------

        public static void OnSceneUpdate()
        {
            if (_done) return;
            try
            {
                if (GrabProbeConfig.Run == null || !GrabProbeConfig.Run.Value) { _done = true; return; }
                if (ZNet.instance == null) return;
                if (!ZNet.instance.IsDedicated())
                {
                    _done = true;
                    Info("専用サーバーではないので走らない。");
                    Info(EndMark + " ok=0 reason=not_dedicated");
                    return;
                }

                if (!_started)
                {
                    if (!Ready()) return;
                    if (_readyAt < 0f) { _readyAt = Time.realtimeSinceStartup; return; }
                    if (Time.realtimeSinceStartup - _readyAt < StartDelay) return;
                    _started = true;
                    _startReal = Time.realtimeSinceStartup;
                    _startFrame = Time.frameCount;
                    _startTime = Time.time;
                    Application.logMessageReceived += OnUnityLog;
                    _refBefore = ZNet.instance.GetReferencePosition();
                    _stack.Push(Script());
                }

                HoldReference();
                FrameTick();
                if (Time.realtimeSinceStartup - _startReal > MaxRealSeconds)
                    throw new TimeoutException("全体の時間切れ（" + MaxRealSeconds + " 秒）");
                if (!Step()) Finish(true, "");
            }
            catch (Exception e)
            {
                Finish(false, Describe(e));
            }
        }

        /// <summary>
        /// 🔴 読み込みの中心を床へ向ける。専用サーバーでは本体の `Game.FixedUpdate` が毎回
        ///    (1000000, 0, 1000000) へ戻すので、その直後にも呼ぶ（下のパッチ）。
        ///    向けないと、出した長老と身代わりは次の `ZNetScene.Update` で片づけられる（実測: 2コマで消えた）。
        /// </summary>
        public static void HoldReference()
        {
            if (!_started || _done || ZNet.instance == null) return;
            ZNet.instance.SetReferencePosition(BasePos);
        }

        private static bool Ready()
        {
            return ZNetScene.instance != null && ZNet.instance != null && ObjectDB.instance != null &&
                   ZDOMan.instance != null && ZoneSystem.instance != null && Game.instance != null;
        }

        /// <summary>入れ子の手順を1コマぶん進める。false = 全部終わった。</summary>
        private static bool Step()
        {
            while (_stack.Count > 0)
            {
                IEnumerator top = _stack.Peek();
                if (!top.MoveNext()) { _stack.Pop(); continue; }
                IEnumerator child = top.Current as IEnumerator;
                if (child != null) { _stack.Push(child); continue; }
                return true;
            }
            return false;
        }

        private static void Finish(bool ok, string why)
        {
            _done = true;
            if (!ok) { _fails++; Plugin.Log.LogWarning(Tag + "FAIL 枠組みが止まった: " + why); }
            try { Cleanup(); }
            catch (Exception e) { Plugin.Log.LogWarning(Tag + "後片付けが落ちた: " + Describe(e)); }
            Application.logMessageReceived -= OnUnityLog;
            float real = Time.realtimeSinceStartup - _startReal;
            int frames = Time.frameCount - _startFrame;
            Info("I kind=run real=" + F(real) + " game=" + F(Time.time - _startTime) + " frames=" + frames +
                 " fps=" + F(frames / Mathf.Max(0.01f, real)) + " fixedDt=" + F(Time.fixedDeltaTime) +
                 " exceptions=" + _unityExceptions + " first=" + Tok(_unityExceptionFirst));
            Info(EndMark + " ok=" + (ok ? 1 : 0) + " tests=" + _tests + " fails=" + _fails);
        }

        private static void Cleanup()
        {
            GrabAim.Probe = null;
            GrabAim.ProbeTarget = null;
            GrabAim.ProbeOverride = -1;
            AttackState.ProbeOverride = -1;
            _rec = null;
            _holdOn = false;
            if (ZNetScene.instance != null)
            {
                if (_bossGo != null) ZNetScene.instance.Destroy(_bossGo);
                if (_dummyGo != null) ZNetScene.instance.Destroy(_dummyGo);
            }
            if (_floor != null) UnityEngine.Object.Destroy(_floor);
            _bossGo = null; _dummyGo = null; _floor = null;
        }

        // ------------------------------------------------------------------
        // 手順
        // ------------------------------------------------------------------

        private static IEnumerator Script()
        {
            Setup();
            // 攻撃の印（tag `attack`）が、差し替える前のコントローラーにあるか・差し替えた後にあるか。
            RuntimeAnimatorController curCtrl = _anim.runtimeAnimatorController;
            Info("X kind=ctrl origCaptured=" + B(_origCaptured) + " orig=" + Tok(CtrlName(_origCtrl)) + " cur=" + Tok(CtrlName(curCtrl)) +
                 " same=" + B(_origCtrl == curCtrl) + " fixOn=" + B(AttackStateConfig.Enabled.Value));
            DumpTags("orig", _origCtrl, null);
            DumpTags("cur", curCtrl, null);
            // 骨の無い仮のアニメーターで動かなかったときの控え: 長老のアニメーターで、差し替える前のものを1回だけ回す。
            DumpTags("origBoss", _origCtrl, _anim);
            _settleFrames = 0; _animMoves = 0; _handMoves = 0;
            yield return Wait(3f);
            ReportSettle();

            List<Vector3> pos = ParsePositions(GrabProbeConfig.Positions.Value);
            for (int mode = 0; mode <= 1; mode++)
                for (int i = 0; i < pos.Count; i++)
                    yield return FixedTest(mode, i, pos[i]);

            yield return LaunchTest();

            int n = Mathf.Clamp(GrabProbeConfig.NaturalRuns.Value, 0, 5);
            // 攻撃の印の直し（AttackState）を、効かせない → 効かせる の順で同じ起動の中で比べる。
            for (int fix = 0; fix <= 1; fix++)
            {
                AttackState.ProbeOverride = fix;
                Info("I kind=fix value=" + fix + " ids=N*-" + (fix * n) + ".." + (fix * n + n - 1));
                yield return Wait(1f);
                for (int mode = 0; mode <= 1; mode++)
                    for (int k = 0; k < n; k++)
                        yield return NaturalTest(mode, fix * n + k);
            }
            AttackState.ProbeOverride = -1;

            // ふだんの遊びと同じ形: 検証の上書きを外し、cfg の値（サーバーが配った値）だけで向け直しが効くかを見る。
            Info("I kind=cfgrun enabled=" + B(GrabAimConfig.Enabled.Value) + " gaOn=" + ServerConfig.GetInt("gaOn", -1) +
                 " fixEnabled=" + B(AttackStateConfig.Enabled.Value) + " ids=NC-0.." + (n - 1));
            for (int k = 0; k < n; k++)
                yield return NaturalTest(-1, k);

            // 掴みの遅れの再現: 踏みつけが当たる直前に、相手を掴みの AI の届く距離ぎりぎり（水平）へ置く。
            // 当たった直後の手で高さを数えない始め方（`Combo.StartOverHeight`）を、止める → 働かせる の順で比べる。id は `NP-0`・`NP-1`。
            if (n > 0)
                for (int flat = 0; flat <= 1; flat++)
                {
                    Combo.ProbeFlat = flat;
                    Info("I kind=pinrun flat=" + flat + " id=NP-" + flat);
                    yield return NaturalTest(-1, flat, true);
                }
            Combo.ProbeFlat = -1;
        }

        /// <summary>踏みつけの当たる合図が届いたら、相手を掴みの AI の届く距離ぎりぎりへ置く（`NP` の回だけ）。</summary>
        private static bool _pin;

        private static void PinAtEdge(Humanoid h, string weapon)
        {
            if (("," + ComboConfig.AdvanceOnHit.Value.Replace(" ", "") + ",").IndexOf("," + weapon + ",", StringComparison.Ordinal) < 0) return;
            _pin = false;
            GameObject go = BossFights.FindItem(h, GrabProbeConfig.Item.Value);
            ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
            if (drop == null || _dummyGo == null) return;
            float range = drop.m_itemData.m_shared.m_aiAttackRange;
            Vector3 f = _bossGo.transform.forward;
            f.y = 0f;
            f.Normalize();
            float want = range + _dummy.GetRadius() - 0.005f;
            Vector3 p = _bossGo.transform.position + f * want;
            p.y = _dummyGo.transform.position.y;
            _hold = p;
            PlaceDummy();
            Physics.SyncTransforms();
            Info("E id=" + _rec.Id + " t=" + F(Time.time - _rec.T0) + " kind=pin range=" + F(range) +
                 " radius=" + F(_dummy.GetRadius()) + " flat=" + F(want) + DummyNow());
        }

        private static RuntimeAnimatorController _origCtrl;
        private static bool _origCaptured;

        /// <summary>
        /// `MotionPack` がコントローラーを差し替える前（`ZNetScene.Awake` の頭）に、長老の prefab のコントローラーを覚える。
        /// </summary>
        public static void CaptureOriginal(ZNetScene scene)
        {
            if (_origCaptured || GrabProbeConfig.Run == null || !GrabProbeConfig.Run.Value) return;
            if (scene == null || scene.m_prefabs == null) return;
            string who = GrabAimConfig.Creature.Value;
            foreach (GameObject p in scene.m_prefabs)
            {
                if (p == null || p.name != who) continue;
                Animator a = p.GetComponentInChildren<Animator>(true);
                _origCtrl = a != null ? a.runtimeAnimatorController : null;
                _origCaptured = true;
                return;
            }
        }

        private static string CtrlName(RuntimeAnimatorController c)
        {
            return c == null ? "none" : c.name + "/" + c.GetType().Name;
        }

        /// <summary>
        /// コントローラーのトリガーを1つずつ引き、移った先のステートの tag を記録に出す。
        /// ステートの一覧は実行中には取れないので、トリガーを引いて移った先で見る。
        /// `use` が null なら骨の無い仮のアニメーターで回す（長老には触らない）。
        /// </summary>
        private static void DumpTags(string kind, RuntimeAnimatorController rac, Animator use)
        {
            if (rac == null) { Info("X kind=" + kind + " ctrl=none"); return; }
            GameObject go = null;
            Animator a = use;
            RuntimeAnimatorController keep = null;
            bool fire = true;
            try
            {
                if (a == null)
                {
                    go = new GameObject("EverheimTagProbe");
                    a = go.AddComponent<Animator>();
                    a.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                }
                else { keep = a.runtimeAnimatorController; fire = a.fireEvents; }
                a.fireEvents = false;
                a.runtimeAnimatorController = rac;
                // 🔴 始まりのステートは、何もしなくても次へ移ることがある（本体のコントローラーは 0.6秒 以内に待機へ移った）。
                //    落ち着いた先を「元のステート」にする。7回目はここを待たず、どのトリガーも「待機へ移った」と記録した。
                int def = Settle(a);
                AnimatorControllerParameter[] ps = a.parameters;
                int moved = 0, tagged = 0, triggers = 0;
                foreach (AnimatorControllerParameter p in ps)
                {
                    if (p.type != AnimatorControllerParameterType.Trigger) continue;
                    triggers++;
                    a.Rebind();
                    Settle(a);
                    a.SetTrigger(p.nameHash);
                    AnimatorStateInfo si = a.GetCurrentAnimatorStateInfo(0);
                    bool next = false;
                    for (int k = 0; k < 12; k++)
                    {
                        a.Update(0.05f);
                        next = a.IsInTransition(0);
                        si = next ? a.GetNextAnimatorStateInfo(0) : a.GetCurrentAnimatorStateInfo(0);
                        if (si.shortNameHash != def) break;
                    }
                    bool mv = si.shortNameHash != def;
                    AnimatorClipInfo[] ci = next ? a.GetNextAnimatorClipInfo(0) : a.GetCurrentAnimatorClipInfo(0);
                    string clip = ci != null && ci.Length > 0 && ci[0].clip != null ? ci[0].clip.name : "-";
                    if (mv) moved++;
                    if (mv && si.tagHash == AttackTag) tagged++;
                    Info("X kind=" + kind + " trigger=" + Tok(p.name) + " moved=" + B(mv) + " state=" + si.shortNameHash +
                         " nameIsTrigger=" + B(si.shortNameHash == Animator.StringToHash(p.name)) + " tag=" + si.tagHash +
                         " atkTag=" + B(si.tagHash == AttackTag) + " inSet=" + B(AttackState.IsAttackState(_boss, si.shortNameHash)) +
                         " clip=" + Tok(clip));
                }
                Info("X kind=" + kind + " sum=1 ctrl=" + Tok(CtrlName(rac)) + " params=" + ps.Length + " triggers=" + triggers +
                     " moved=" + moved + " atkTag=" + tagged + " def=" + def);
            }
            catch (Exception e) { Info("X kind=" + kind + " error=" + Tok(Describe(e))); }
            finally
            {
                if (go != null) UnityEngine.Object.Destroy(go);
                else if (a != null)
                {
                    a.runtimeAnimatorController = keep;
                    a.fireEvents = fire;
                    a.Rebind();
                    a.Update(0f);
                }
            }
        }

        private static int Settle(Animator a)
        {
            a.Update(0f);
            for (int k = 0; k < 40; k++) a.Update(0.1f);
            return a.GetCurrentAnimatorStateInfo(0).shortNameHash;
        }

        private static IEnumerator Wait(float sec)
        {
            float until = Time.time + sec;
            while (Time.time < until) yield return null;
        }

        private static void Setup()
        {
            string who = GrabAimConfig.Creature.Value;
            GameObject bossPrefab = ZNetScene.instance.GetPrefab(who);
            GameObject dummyPrefab = ZNetScene.instance.GetPrefab(GrabProbeConfig.Dummy.Value);
            if (bossPrefab == null) throw new InvalidOperationException("長老の prefab が無い: " + who);
            if (dummyPrefab == null) throw new InvalidOperationException("身代わりの prefab が無い: " + GrabProbeConfig.Dummy.Value);

            _floor = new GameObject("EverheimGrabProbeFloor");
            int layer = LayerMask.NameToLayer("static_solid");
            if (layer >= 0) _floor.layer = layer;
            _floor.transform.position = BasePos + new Vector3(0f, -0.5f, 0f);
            BoxCollider bc = _floor.AddComponent<BoxCollider>();
            bc.size = new Vector3(80f, 1f, 80f);

            _bossGo = UnityEngine.Object.Instantiate(bossPrefab, BasePos + new Vector3(0f, 0.1f, 0f), Quaternion.identity);
            _boss = _bossGo.GetComponent<Humanoid>();
            if (_boss == null) throw new InvalidOperationException("長老に Humanoid が付いていない");
            _bossAi = _bossGo.GetComponent<MonsterAI>();
            if (_bossAi != null) _bossAi.enabled = false;
            _bossBody = _charBody(_boss);
            _anim = _bossGo.GetComponentInChildren<Animator>();
            if (_anim == null) throw new InvalidOperationException("長老に Animator が無い");
            AnimatorCullingMode cullBefore = _anim.cullingMode;
            // 🔴 窓なしでは描画されないので、既定のままだと骨が書かれない（MotionPlayTest.cs 108行と同じ）。
            _anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            try { if (_anim.isHuman && _anim.avatar != null) _hand = _anim.GetBoneTransform(HumanBodyBones.RightHand); }
            catch (Exception) { _hand = null; }

            float dist = GrabProbeConfig.NaturalDist.Value;
            _dummyGo = UnityEngine.Object.Instantiate(dummyPrefab, BasePos + new Vector3(0f, 0.1f, dist),
                Quaternion.LookRotation(Vector3.back));
            _dummy = _dummyGo.GetComponent<Character>();
            if (_dummy == null) throw new InvalidOperationException("身代わりに Character が付いていない");
            _dummyAi = _dummyGo.GetComponent<BaseAI>();
            if (_dummyAi != null) _dummyAi.enabled = false;
            _dummyBody = _charBody(_dummy);
            _dummy.SetTamed(true);
            _dummy.SetMaxHealth(1000000f);
            _dummy.SetHealth(1000000f);

            GrabAim.Probe = OnSample;

            CapsuleCollider bc2 = _boss.GetCollider(), dc = _dummy.GetCollider();
            Info("I kind=setup boss=" + Tok(_bossGo.name) + " bossOwner=" + B(_boss.IsOwner()) + " isHuman=" + B(_anim.isHuman) +
                 " avatar=" + Tok(_anim.avatar != null ? _anim.avatar.name : "none") + " cullBefore=" + cullBefore +
                 " updateMode=" + _anim.updateMode + " hand=" + Tok(_hand != null ? _hand.name : "none") +
                 " bossScale=" + V(_bossGo.transform.lossyScale) +
                 " bossCol=" + (bc2 != null ? F(bc2.height) + "/" + F(bc2.radius) + "/" + V(bc2.center) : "none") +
                 " bossAi=" + B(_bossAi != null));
            Info("I kind=dummy name=" + Tok(_dummyGo.name) + " owner=" + B(_dummy.IsOwner()) + " tamed=" + B(_dummy.IsTamed()) +
                 " enemy=" + B(BaseAI.IsEnemy(_boss, _dummy)) +
                 " col=" + (dc != null ? F(dc.height) + "/" + F(dc.radius) + "/" + V(dc.center) : "none") +
                 " mass=" + F(_dummyBody != null ? _dummyBody.mass : -1f) + " drag=" + F(_dummyBody != null ? _dummyBody.drag : -1f) +
                 " gravity=" + B(_dummyBody != null && _dummyBody.useGravity) + " g=" + F(Physics.gravity.y));

            GameObject pp = Game.instance.m_playerPrefab;
            if (pp != null)
            {
                Rigidbody pb = pp.GetComponent<Rigidbody>();
                CapsuleCollider pc = pp.GetComponent<CapsuleCollider>();
                Info("I kind=player col=" + (pc != null ? F(pc.height) + "/" + F(pc.radius) + "/" + V(pc.center) : "none") +
                     " mass=" + F(pb != null ? pb.mass : -1f) + " drag=" + F(pb != null ? pb.drag : -1f) +
                     " gravity=" + B(pb != null && pb.useGravity));
            }
            Info("I kind=times t0=" + F(GrabAimConfig.ReachStart.Value) + " t1=" + F(GrabAimConfig.HitTime.Value) +
                 " t2=" + F(GrabAimConfig.GrabTime.Value) + " t3=" + F(GrabAimConfig.ReleaseEnd.Value) +
                 " handSpeed=" + F(GrabAimConfig.HandSpeed.Value) + " min=" + F(GrabAimConfig.MinAnimSpeed.Value) +
                 " max=" + F(GrabAimConfig.MaxAnimSpeed.Value) + " maxReach=" + F(GrabAimConfig.MaxReach.Value) +
                 " side=" + F(GrabAimConfig.MaxSideAngle.Value) + " states=" + Tok(GrabAimConfig.States.Value) +
                 " item=" + Tok(GrabProbeConfig.Item.Value) + " launchPow=" + F(LaunchConfig.Power.Value) +
                 " launchPO=" + B(LaunchConfig.PlayersOnly.Value) + " refBefore=" + V(_refBefore));
            _setupDone = true;
        }

        private static void ReportSettle()
        {
            if (_bossGo == null || _boss == null) throw new InvalidOperationException("長老が消えた（落ち着くのを待つ間）");
            if (_dummyGo == null || _dummy == null) throw new InvalidOperationException("身代わりが消えた（落ち着くのを待つ間）");
            AnimatorStateInfo si = _anim.GetCurrentAnimatorStateInfo(0);
            Info("I kind=settle frames=" + _settleFrames + " animMoves=" + _animMoves + " handMoves=" + _handMoves +
                 " bossY=" + F(_bossGo.transform.position.y - BasePos.y) + " bossGround=" + B(_boss.IsOnGround()) +
                 " dummyY=" + F(_dummyGo.transform.position.y - BasePos.y) + " dummyGround=" + B(_dummy.IsOnGround()) +
                 " state=" + si.shortNameHash + " norm=" + F(si.normalizedTime) + " len=" + F(si.length) +
                 " clip=" + Tok(ClipName()) + " bossHp=" + F(_boss.GetHealth()) + " dummyHp=" + F(_dummy.GetHealth()));
        }

        private static IEnumerator FixedTest(int mode, int idx, Vector3 p)
        {
            string id = "F" + mode + "-" + idx;
            _tests++;
            Alive();
            GrabAim.ProbeOverride = mode;
            GrabAim.ProbeTarget = _dummy;
            ResetBoss();
            _hold = BasePos + p;
            _holdOn = true;
            PlaceDummy();
            yield return Wait(0.5f);
            Alive();

            BeginRec(id, false);
            Info("T id=" + id + " kind=fixed mode=" + mode + " feet=" + V(p) + " center=" + V(Local(_dummy.GetCenterPoint())) +
                 " bossPos=" + V(_bossGo.transform.position - BasePos) + " bossYaw=" + F(_bossGo.transform.eulerAngles.y));

            float until = Time.time + 5f;
            bool started = false;
            string why = "";
            while (Time.time < until)
            {
                ItemDrop.ItemData w = Combo.Equip(_boss, GrabProbeConfig.Item.Value);
                if (w != null && _boss.StartAttack(_dummy, false)) { started = true; break; }
                why = w == null ? "equip" : "start";
                yield return null;
            }
            if (!started)
            {
                _fails++;
                EndRec("nostart_" + why + "_inAttack" + B(_boss.InAttack()));
                yield break;
            }

            // 🔴 `InAttack()` は掴みのステートでは false のまま。終わりはステートの出入りで見る。
            float end = Time.time + 10f;
            while (Time.time < end && !_rec.GrabLeft) yield return null;
            yield return Wait(0.3f);
            string status = !_rec.GrabSeen ? "nostate" : !_rec.GrabLeft ? "noleave" : !_rec.GrabTrigger ? "notrigger" : "ok";
            if (status != "ok") _fails++;
            EndRec(status);
        }

        /// <summary>
        /// 踏みつけの打ち上げだけを測る（AI は止めたまま、踏みつけを1回出す）。
        /// AI を動かすと、攻撃の途中で武器が持ち替えられて当たりが消えることがある（攻撃の印が無いため）。
        /// </summary>
        private static IEnumerator LaunchTest()
        {
            const string id = "L0-0";
            _tests++;
            Alive();
            GrabAim.ProbeOverride = 0;
            GrabAim.ProbeTarget = null;
            ResetBoss();
            _holdOn = false;
            _hold = BasePos + new Vector3(0f, 0.05f, 3.3f);
            PlaceDummy();
            yield return Wait(1f);
            Alive();

            BeginRec(id, true);
            Info("T id=" + id + " kind=natural mode=0 feet=" + V(_dummyGo.transform.position - BasePos) +
                 " center=" + V(Local(_dummy.GetCenterPoint())) + " bossPos=" + V(_bossGo.transform.position - BasePos) +
                 " bossYaw=" + F(_bossGo.transform.eulerAngles.y));
            float until = Time.time + 5f;
            bool started = false;
            while (Time.time < until)
            {
                ItemDrop.ItemData w = Combo.Equip(_boss, "gd_king_stomp");
                if (w != null && _boss.StartAttack(_dummy, false)) { started = true; break; }
                yield return null;
            }
            yield return Wait(4f);
            if (!started) _fails++;
            EndRec(started ? "ok" : "nostart");
        }

        private static IEnumerator NaturalTest(int mode, int k, bool pin = false)
        {
            // mode -1 = 検証の上書きなし（cfg の値どおり）。id は `NC-<k>`。pin = 遅れの再現の回（`NP-<k>`）。
            string id = pin ? "NP-" + k : mode < 0 ? "NC-" + k : "N" + mode + "-" + k;
            _pin = false;
            _tests++;
            Alive();
            GrabAim.ProbeOverride = mode;
            GrabAim.ProbeTarget = null;
            ResetBoss();
            _holdOn = false;
            _hold = BasePos + new Vector3(0f, 0.05f, GrabProbeConfig.NaturalDist.Value);
            PlaceDummy();
            yield return Wait(1f);
            Alive();

            BeginRec(id, true);
            _pin = pin;
            Info("T id=" + id + " kind=natural mode=" + mode + " feet=" + V(_dummyGo.transform.position - BasePos) +
                 " center=" + V(Local(_dummy.GetCenterPoint())) + " bossPos=" + V(_bossGo.transform.position - BasePos) +
                 " bossYaw=" + F(_bossGo.transform.eulerAngles.y));
            if (_bossAi != null)
            {
                _bossAi.enabled = true;
                try { if (_aiSetTarget != null) _aiSetTarget.Invoke(_bossAi, new object[] { _dummy }); }
                catch (Exception e) { Info("I kind=note id=" + id + " setTarget=" + Tok(Describe(e))); }
            }
            yield return Wait(0.5f);
            Character tgt = _bossAi != null ? _bossAi.GetTargetCreature() : null;
            string msg = Combo.ForceStart(_boss, 1);
            Info("E id=" + id + " t=" + F(Time.time - _rec.T0) + " kind=force target=" + Tok(tgt != null ? tgt.name : "none") +
                 " msg=" + Tok(msg));

            float end = Time.time + 60f;
            string status = "timeout";
            while (Time.time < end)
            {
                Alive();
                // 掴みの当たる合図が出るまで待つ。合図が無いままステートを出たら、そこで終わり。
                if (_rec.GrabTrigger) { status = "ok"; break; }
                if (_rec.GrabStarted && _rec.GrabLeft) { status = "notrigger"; break; }
                if (_rec.AnyAttack && !_rec.GrabStarted && !_boss.InAttack() && !Combo.IsRunning(_boss) && Time.time - _rec.T0 > 4f) { status = "nograb"; break; }
                yield return null;
            }
            float leave = Time.time + 3f;
            while (Time.time < leave && !_rec.GrabLeft) yield return null;
            // 連携の状態が片づくのを待つ（次の AI の更新で「撃ち終えた」になる）。
            float tidy = Time.time + 3f;
            while (Time.time < tidy && Combo.IsRunning(_boss)) yield return null;
            yield return Wait(1.5f);
            if (_bossAi != null) _bossAi.enabled = false;
            float stop = Time.time + 8f;
            float clipNow;
            while (Time.time < stop && (_boss.InAttack() || GrabAim.TryClipTime(_anim, out clipNow))) yield return null;
            if (status != "ok") _fails++;
            _pin = false;
            EndRec(status);
        }

        // ------------------------------------------------------------------
        // 毎コマ
        // ------------------------------------------------------------------

        private static void FrameTick()
        {
            if (_setupDone && !_lostLogged && (_bossGo == null || _dummyGo == null))
            {
                _lostLogged = true;
                Info("I kind=lost boss=" + B(_bossGo != null) + " dummy=" + B(_dummyGo != null) +
                     " t=" + F(Time.time - _startTime) + " frames=" + (Time.frameCount - _startFrame) +
                     " ref=" + V(ZNet.instance.GetReferencePosition()));
            }
            if (_bossGo == null || _anim == null) return;
            _speedAtUpdate = _anim.speed;
            _settleFrames++;

            AnimatorStateInfo si = _anim.GetCurrentAnimatorStateInfo(0);
            if (_lastNorm >= 0f && Mathf.Abs(si.normalizedTime - _lastNorm) > 0.0001f) _animMoves++;
            _lastNorm = si.normalizedTime;
            if (_hand != null)
            {
                Vector3 hl = Local(_hand.position);
                if ((hl - _lastHandLocal).sqrMagnitude > 0.000001f) _handMoves++;
                _lastHandLocal = hl;
            }

            if (_holdOn && _dummyGo != null) PlaceDummy();

            Rec r = _rec;
            if (r == null) return;
            float t = Time.time - r.T0;
            if (si.shortNameHash != r.LastState)
            {
                r.LastState = si.shortNameHash;
                Info("A id=" + r.Id + " t=" + F(t) + " state=" + si.shortNameHash + " len=" + F(si.length) +
                     " norm=" + F(si.normalizedTime) + " clip=" + Tok(ClipName()) + " inAttack=" + B(_boss.InAttack()) +
                     " speed=" + F(_anim.speed) + " tag=" + si.tagHash + " atkTag=" + B(si.tagHash == AttackTag));
            }
            float gc;
            bool inGrab = GrabAim.TryClipTime(_anim, out gc);
            if (inGrab) r.GrabSeen = true;
            else if (r.GrabSeen) r.GrabLeft = true;
            // 攻撃の印・攻撃の実体の変わり目だけを出す（合図が出ない原因の切り分け用）。
            bool tr = _anim.IsInTransition(0);
            Attack cur = _humCurAttack != null ? _humCurAttack.GetValue(_boss) as Attack : null;
            string gs = "ia=" + B(_boss.InAttack()) + " curTag=" + B(si.tagHash == AttackTag) +
                       " nextTag=" + B(tr && _anim.GetNextAnimatorStateInfo(0).tagHash == AttackTag) + " trans=" + B(tr) +
                       " grab=" + B(inGrab) + " atk=" + B(cur != null) +
                       " done=" + B(cur != null && _atkDone != null && (bool)_atkDone.GetValue(cur)) +
                       " wasIn=" + B(cur != null && _atkWasIn != null && (bool)_atkWasIn.GetValue(cur));
            if (gs != r.LastG)
            {
                r.LastG = gs;
                Info("G id=" + r.Id + " t=" + F(t) + " " + gs + " state=" + si.shortNameHash + " stateT=" + F(si.normalizedTime * si.length));
            }
            if (r.Trace && _dummyGo != null)
            {
                float y = _dummyGo.transform.position.y - BasePos.y;
                bool g = _dummy.IsOnGround();
                if (y > 0.08f || g != r.LastGround || t - r.LastTraceAt >= 0.5f)
                {
                    r.LastGround = g;
                    r.LastTraceAt = t;
                    Vector3 l = Local(_dummyGo.transform.position);
                    Info("D id=" + r.Id + " t=" + F(t) + " y=" + F(y) + " vy=" + F(_dummy.GetVelocity().y) + " g=" + B(g) +
                         " l=" + V(l) + " bossPos=" + V(_bossGo.transform.position - BasePos) +
                         " bossYaw=" + F(_bossGo.transform.eulerAngles.y));
                }
            }
        }

        private static void OnSample(GrabAim.Sample s)
        {
            Rec r = _rec;
            if (r == null || s.Who != _boss || r.Frames.Count >= MaxFrames) return;
            r.Frames.Add(new Frame
            {
                T = Time.time - r.T0, S = s, SpeedUpd = _speedAtUpdate, SpeedNow = _anim != null ? _anim.speed : 0f,
                BossPos = _bossGo.transform.position, BossRot = _bossGo.transform.rotation
            });
        }

        private static void BeginRec(string id, bool trace)
        {
            _rec = new Rec { Id = id, T0 = Time.time, Trace = trace };
        }

        private static void EndRec(string status)
        {
            Rec r = _rec;
            _rec = null;
            if (r == null) return;
            float t3 = GrabAimConfig.ReleaseEnd.Value + 0.25f;
            int n = 0;
            foreach (Frame f in r.Frames)
            {
                if (f.S.Clip > t3) continue;
                n++;
                Quaternion inv = Quaternion.Inverse(f.BossRot);
                Info("S id=" + r.Id + " t=" + F(f.T) + " clip=" + F(f.S.Clip) + " w=" + F(f.S.Weight) +
                     " spdSet=" + F(f.S.SpeedSet) + " spdUpd=" + F(f.SpeedUpd) + " spdNow=" + F(f.SpeedNow) +
                     " has=" + B(f.S.HasTarget) + " rch=" + B(f.S.Reachable) + " ap=" + B(f.S.Applied) +
                     " reach=" + F(f.S.Reach) + " arm=" + F(f.S.ArmLen) +
                     " sh=" + V(inv * (f.S.Shoulder - f.BossPos)) + " b=" + V(inv * (f.S.Before - f.BossPos)) +
                     " a=" + V(inv * (f.S.After - f.BossPos)) + " tg=" + V(inv * (f.S.Target - f.BossPos)));
            }
            Info("TEND id=" + r.Id + " status=" + status + " frames=" + r.Frames.Count + " printed=" + n);
        }

        // ------------------------------------------------------------------
        // 出来事（パッチから呼ばれる）
        // ------------------------------------------------------------------

        private static bool IsBossAttack(Attack atk, out string weapon)
        {
            weapon = "";
            if (_rec == null || atk == null || _boss == null) return false;
            if (_atkChar == null || !ReferenceEquals(_atkChar.GetValue(atk), _boss)) return false;
            ItemDrop.ItemData w = _atkWeapon != null ? _atkWeapon.GetValue(atk) as ItemDrop.ItemData : null;
            weapon = BossFights.ItemNameOf(_boss, w);
            if (weapon.Length == 0) weapon = "unknown";
            return true;
        }

        private static string DummyNow()
        {
            if (_dummyGo == null || _bossGo == null) return " dummyY=none";
            Vector3 d = _dummyGo.transform.position - _bossGo.transform.position;
            float y = _dummyGo.transform.position.y - BasePos.y;
            d.y = 0f;
            return " dummyY=" + F(y) + " dist=" + F(d.magnitude) + " dummyG=" + B(_dummy.IsOnGround());
        }

        public static void OnStartAttack(Humanoid h, bool result)
        {
            Rec r = _rec;
            if (r == null || h != _boss || !result) return;
            ItemDrop.ItemData w = h.GetCurrentWeapon();
            string name = BossFights.ItemNameOf(h, w);
            if (name.Length == 0) name = "unknown";
            r.AnyAttack = true;
            if (name == GrabProbeConfig.Item.Value) r.GrabStarted = true;
            Info("E id=" + r.Id + " t=" + F(Time.time - r.T0) + " kind=start weapon=" + Tok(name) +
                 " anim=" + Tok(w != null ? w.m_shared.m_attack.m_attackAnimation : "") + DummyNow() +
                 " bossYaw=" + F(_bossGo.transform.eulerAngles.y));
        }

        public static void OnTrigger(Attack atk)
        {
            string weapon;
            if (!IsBossAttack(atk, out weapon)) return;
            float clip;
            if (!GrabAim.TryClipTime(_anim, out clip)) clip = -1f;
            if (weapon == GrabProbeConfig.Item.Value) _rec.GrabTrigger = true;
            AnimatorStateInfo si = _anim.GetCurrentAnimatorStateInfo(0);
            Info("E id=" + _rec.Id + " t=" + F(Time.time - _rec.T0) + " kind=trigger weapon=" + Tok(weapon) +
                 " clip=" + F(clip) + " stateT=" + F(si.normalizedTime * si.length) + " speed=" + F(_anim.speed) + DummyNow());
        }

        /// <summary>動きの中の当たる合図が長老へ届いた時点（攻撃の実体へ渡る前）。</summary>
        public static void OnHumTrigger(Humanoid h)
        {
            Rec r = _rec;
            if (r == null || h != _boss) return;
            Attack cur = _humCurAttack != null ? _humCurAttack.GetValue(h) as Attack : null;
            ItemDrop.ItemData w = h.GetCurrentWeapon();
            Info("E id=" + r.Id + " t=" + F(Time.time - r.T0) + " kind=htrigger atk=" + B(cur != null) +
                 " weapon=" + Tok(w != null ? BossFights.ItemNameOf(h, w) : "none") + " owner=" + B(h.IsOwner()));
            if (_pin && w != null) PinAtEdge(h, BossFights.ItemNameOf(h, w));
        }

        public static void OnMelee(Attack atk)
        {
            string weapon;
            if (!IsBossAttack(atk, out weapon)) return;
            Info("E id=" + _rec.Id + " t=" + F(Time.time - _rec.T0) + " kind=melee weapon=" + Tok(weapon) +
                 " h=" + F(atk.m_attackHeight) + " r=" + F(atk.m_attackRange) + " ang=" + F(atk.m_attackAngle) +
                 " yA=" + F(atk.m_maxYAngle) + " w=" + F(atk.m_attackRayWidth) + " off=" + F(atk.m_attackOffset) +
                 " joint=" + Tok(atk.m_attackOriginJoint) + " look=" + V(_boss.GetLookDir()) + DummyNow());
        }

        public static void OnDamage(Character c, HitData hit)
        {
            Rec r = _rec;
            if (r == null || c == null || c != _dummy || hit == null) return;
            Info("E id=" + r.Id + " t=" + F(Time.time - r.T0) + " kind=damage dmg=" + F(hit.GetTotalDamage()) +
                 " push=" + F(hit.m_pushForce) + " se=" + hit.m_statusEffectHash + " point=" + V(Local(hit.m_point)) + DummyNow());
        }

        // ------------------------------------------------------------------
        // 小物
        // ------------------------------------------------------------------

        private static void Alive()
        {
            if (_bossGo == null || _boss == null) throw new InvalidOperationException("長老が消えた");
            if (_dummyGo == null || _dummy == null) throw new InvalidOperationException("身代わりが消えた");
        }

        private static void ResetBoss()
        {
            Vector3 p = BasePos + new Vector3(0f, 0.02f, 0f);
            _bossGo.transform.position = p;
            _bossGo.transform.rotation = Quaternion.identity;
            if (_bossBody != null)
            {
                _bossBody.position = p;
                _bossBody.rotation = Quaternion.identity;
                _bossBody.velocity = Vector3.zero;
                _bossBody.angularVelocity = Vector3.zero;
            }
            _boss.SetLookDir(Vector3.forward, 0f);
        }

        private static void PlaceDummy()
        {
            Quaternion rot = Quaternion.LookRotation(Vector3.back);
            _dummyGo.transform.position = _hold;
            _dummyGo.transform.rotation = rot;
            if (_dummyBody != null)
            {
                _dummyBody.position = _hold;
                _dummyBody.rotation = rot;
                _dummyBody.velocity = Vector3.zero;
                _dummyBody.angularVelocity = Vector3.zero;
            }
        }

        /// <summary>長老から見た位置（右・上・前）。長老の拡大率は掛けない。</summary>
        private static Vector3 Local(Vector3 world)
        {
            return Quaternion.Inverse(_bossGo.transform.rotation) * (world - _bossGo.transform.position);
        }

        private static string ClipName()
        {
            try
            {
                AnimatorClipInfo[] ci = _anim.GetCurrentAnimatorClipInfo(0);
                return ci != null && ci.Length > 0 && ci[0].clip != null ? ci[0].clip.name : "none";
            }
            catch (Exception) { return "err"; }
        }

        private static List<Vector3> ParsePositions(string raw)
        {
            var list = new List<Vector3>();
            foreach (string part in (raw ?? "").Split(';'))
            {
                string[] v = part.Split(',');
                if (v.Length != 3) continue;
                float x, y, z;
                if (float.TryParse(v[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out x) &&
                    float.TryParse(v[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out y) &&
                    float.TryParse(v[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out z))
                    list.Add(new Vector3(x, y, z));
            }
            return list;
        }

        private static void Info(string s) { Plugin.Log.LogInfo(Tag + s); }
        private static string F(float v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }
        private static string B(bool v) { return v ? "1" : "0"; }
        private static string V(Vector3 v) { return F(v.x) + "," + F(v.y) + "," + F(v.z); }
        private static string Tok(string s) { return string.IsNullOrEmpty(s) ? "-" : s.Replace(' ', '_').Replace('\n', '_').Replace('\r', '_'); }

        private static string Describe(Exception e)
        {
            string[] st = (e.StackTrace ?? "").Split('\n');
            string s = e.GetType().Name + ": " + e.Message;
            for (int i = 0; i < st.Length && i < 3; i++) s += " ← " + st[i].Trim();
            return s;
        }

        private static void OnUnityLog(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Exception) return;
            _unityExceptions++;
            if (_unityExceptionFirst.Length > 0) return;
            string[] st = (stackTrace ?? "").Split('\n');
            string s = condition;
            for (int i = 0; i < st.Length && i < 2; i++) s += "<-" + st[i].Trim();
            _unityExceptionFirst = s;
        }
    }

    /// <summary>コントローラーが差し替えられる前（`MotionPack` は同じ `Awake` の後ろ）に、元のものを覚える。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_GrabProbe
    {
        private static void Prefix(ZNetScene __instance)
        {
            try { GrabProbe.CaptureOriginal(__instance); } catch (Exception) { }
        }
    }

    /// <summary>ワールドの読み込みが済んだ後に1回だけ走らせる。無効なら最初の1回で降りる。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_GrabProbe
    {
        private static void Postfix() { GrabProbe.OnSceneUpdate(); }
    }

    /// <summary>本体が読み込みの中心を遠くへ戻した直後に、床へ向け直す（検証が走っている間だけ）。</summary>
    [HarmonyPatch(typeof(Game), "FixedUpdate")]
    public static class Game_FixedUpdate_GrabProbe
    {
        private static void Postfix() { GrabProbe.HoldReference(); }
    }

    [HarmonyPatch(typeof(Humanoid), "StartAttack", new Type[] { typeof(Character), typeof(bool) })]
    public static class Humanoid_StartAttack_GrabProbe
    {
        private static void Postfix(Humanoid __instance, bool __result)
        {
            try { GrabProbe.OnStartAttack(__instance, __result); } catch (Exception) { }
        }
    }

    [HarmonyPatch(typeof(Humanoid), "OnAttackTrigger")]
    public static class Humanoid_OnAttackTrigger_GrabProbe
    {
        private static void Prefix(Humanoid __instance)
        {
            try { GrabProbe.OnHumTrigger(__instance); } catch (Exception) { }
        }
    }

    [HarmonyPatch(typeof(Attack), "OnAttackTrigger")]
    public static class Attack_OnAttackTrigger_GrabProbe
    {
        private static void Prefix(Attack __instance)
        {
            try { GrabProbe.OnTrigger(__instance); } catch (Exception) { }
        }
    }

    [HarmonyPatch(typeof(Attack), "DoMeleeAttack", new Type[0])]
    public static class Attack_DoMeleeAttack_GrabProbe
    {
        private static void Postfix(Attack __instance)
        {
            try { GrabProbe.OnMelee(__instance); } catch (Exception) { }
        }
    }

    [HarmonyPatch(typeof(Character), "Damage", new Type[] { typeof(HitData) })]
    public static class Character_Damage_GrabProbe
    {
        private static void Prefix(Character __instance, HitData __0)
        {
            try { GrabProbe.OnDamage(__instance, __0); } catch (Exception) { }
        }
    }
}
