using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **寄生の仕組み（TickHost.cs）を、複製サーバーの中で自動で確かめる**（検証専用・既定は無効・節 `53_TickProbe`）。
    ///
    /// なぜ要るか:
    ///   「寄生 → 湧く → 湧いた1匹だけが10秒、湧かせた本人を狙わない → 免疫なしでまた寄生する」は、
    ///   人がゲームを遊んで毒を受けないと確かめられなかった。ここでは TickHost の入口を直接呼び、PASS/FAIL をログに出す。
    ///   🔴 入口を直接呼ぶ段（S2〜S9）は、バニラの `RPC_Damage` が毒を 0 にする段を通らない。S10 だけは本物の当たりの道を通す
    ///   （2026-10-30 まで、寄生は実戦で一度も起きていなかったのに S1〜S9 は全部 PASS だった）。
    ///
    /// 何をするか（1フレームの中で同期的に済ませる）:
    ///   S0 準備（ダミーのプレイヤー A・B と、攻撃者にする本物のティック T0 を作る）
    ///   S1 設定の実効値 / S2 体力が高いと寄生しない / S3 体力40%以下で寄生する / S4 湧く
    ///   S5 宿主中は重ねて寄生しない / S6 狙わない / S7 10秒たつと狙う / S8 免疫なし / S9 連鎖の星
    ///   S10 本物の当たりの道（`Character.Damage` → `RPC_Damage` → `AddPoisonDamage`）で寄生する
    ///   後片付け（作った物を ZDO ごと消す。消えたかどうかは数フレーム後に数える）
    ///
    /// 🔴 走る条件は「`Run` = true」かつ「専用サーバー（`ZNet.IsDedicated()`）」。クライアントでは走らない。1回の起動で1回だけ。
    ///
    /// 🔴 TickHost.cs は書き換えない（いま置いてあるコードそのものを確かめるのが目的）。
    ///   private な時刻（_spawnAt / _hostUntil / _immuneUntil）と _chained は反射で読み書きする。
    ///
    /// 🔴 「待ち」の進め方: TickHost は `Time.time` と3つの期限を比べるだけなので、
    ///   **3つの期限を同じ秒数だけ前へずらす**と「その秒数だけ時間が進んだ」のと同じになる。
    ///   _hostUntil だけを過去にすると _immuneUntil（＝ _hostUntil ＋ 免疫の秒数）が未来に残り、
    ///   実際には起きない「免疫中」になってしまう（検査の側の作り物）。だから必ず3つまとめてずらす。
    ///
    /// 🔴 ダミーのプレイヤーの作り方: prefab をそのまま `Instantiate` すると、ZDO の持ち主として `Player.Awake` が走り、
    ///   `UpdateKnownRecipesList` → `AddKnownRecipe` が `MessageHud.instance`（専用サーバーには無い）を触って落ちうる。
    ///   サーバーが接続者のプレイヤーを作るのと同じ道（`ZNetView.m_initZDO` を渡す＝持ち主でない Awake）で作り、
    ///   Awake が終わってから持ち主を取る（TickHost は「本人の端末＝持ち主」を前提にしているため）。
    /// </summary>
    internal static class TickProbeConfig
    {
        public const string Section = "53_TickProbe";

        public static ConfigEntry<bool> Run;

        public static void Bind(ConfigFile config)
        {
            Run = config.Bind(
                Section, "Run", false,
                "検証専用。専用サーバー（複製）でだけ走る。寄生の仕組み（84_TickHost）を起動時に1回だけ自動で確かめ、\n" +
                "`[Everheim/寄生の自己検査] S1 PASS …` の形でログに出す。読むのは tools/checks/check_tick_probe.py。\n" +
                "🔴 実運用では false のままにする（クライアントでは true でも走らない）。");
        }
    }

    internal static class TickProbe
    {
        public const string Tag = "[Everheim/寄生の自己検査] ";

        /// <summary>必要な物が揃ってから走らせるまでの秒数（実時間）。</summary>
        private const float StartDelay = 2f;
        /// <summary>消してから「消えたか」を数えるまでの秒数（実時間）とフレーム数。ZDO の破棄は次の ZDOMan.Update で反映される。</summary>
        private const float VerifyDelay = 0.5f;
        private const int VerifyFrames = 3;

        private const long IdA = 111L;
        private const long IdB = 222L;
        /// <summary>A の最大HP。星の表（100,150,200,250,300）の最上段に乗せ、連鎖の星の上限が効いているかを見分けられるようにする。</summary>
        private const float MaxHpA = 300f;
        /// <summary>原点の上空。既存の物に当たらない（y が 3000 を超えると「屋内」扱いになるので超えない）。</summary>
        private static readonly Vector3 BasePos = new Vector3(0f, 500f, 0f);

        private enum Phase { Idle, Waiting, Ran, Done }
        private static Phase _phase = Phase.Idle;
        private static float _readyAt;
        private static float _verifyAt;
        private static int _verifyFrame;

        private static int _pass, _fail, _skip;
        private static readonly List<string> _bad = new List<string>();

        private static int _unityExceptions;
        private static int _cleanupExceptions;
        /// <summary>今の段（または後片付け）で最初に記録された例外の先頭3行。段の頭で空に戻す。</summary>
        private static string _unityExceptionFirst = "";

        private sealed class Made
        {
            public string Label;
            public GameObject Go;
            public bool HadGo;
            public ZDOID Id;
            public bool IsPlayer;
        }
        private static readonly List<Made> _made = new List<Made>();
        private static readonly List<string> _cleanupNotes = new List<string>();

        private static Player _origLocal;
        private static int _basePlayers;
        private static int _baseCharacters;
        private static HashSet<Character> _baseline;

        private static Player _a, _b;
        private static Character _t0, _t1, _t2;
        private static HitData _hitT0;

        private static readonly FieldInfo FSpawnAt = AccessTools.Field(typeof(TickHost), "_spawnAt");
        private static readonly FieldInfo FHostUntil = AccessTools.Field(typeof(TickHost), "_hostUntil");
        private static readonly FieldInfo FImmuneUntil = AccessTools.Field(typeof(TickHost), "_immuneUntil");
        private static readonly FieldInfo FChained = AccessTools.Field(typeof(TickHost), "_chained");

        // ------------------------------------------------------------------
        // いつ走るか
        // ------------------------------------------------------------------

        public static void OnSceneUpdate()
        {
            if (_phase == Phase.Done) return;
            try
            {
                if (TickProbeConfig.Run == null || !TickProbeConfig.Run.Value) { _phase = Phase.Done; return; }
                if (ZNet.instance == null) return;
                if (!ZNet.instance.IsDedicated())
                {
                    _phase = Phase.Done;
                    Plugin.Log.LogInfo(Tag + "専用サーバーではないので走らない（Run = true でも、クライアントでは何もしない）。");
                    return;
                }

                float real = Time.realtimeSinceStartup;
                if (_phase == Phase.Idle)
                {
                    if (!Ready()) return;
                    _readyAt = real;
                    _phase = Phase.Waiting;
                    return;
                }
                if (_phase == Phase.Waiting)
                {
                    if (real - _readyAt < StartDelay || !Ready()) return;
                    _phase = Phase.Ran;                 // 🔴 走らせる前に進める（途中で落ちても2回目は走らない）
                    RunAll();
                    _verifyAt = Time.realtimeSinceStartup + VerifyDelay;
                    _verifyFrame = Time.frameCount + VerifyFrames;
                    return;
                }
                if (_phase == Phase.Ran)
                {
                    if (real < _verifyAt || Time.frameCount < _verifyFrame) return;
                    _phase = Phase.Done;
                    VerifyCleanupAndReport();
                }
            }
            catch (Exception e)
            {
                _phase = Phase.Done;
                _fail++;
                Plugin.Log.LogWarning(Tag + "検査の枠組みが落ちた: " + Describe(e));
                Plugin.Log.LogWarning(Tag + "結果: PASS " + _pass + " / FAIL " + _fail + " / SKIP " + _skip);
            }
        }

        private static bool Ready()
        {
            return ZNetScene.instance != null && ZNet.instance != null && ObjectDB.instance != null &&
                   ZDOMan.instance != null && ZoneSystem.instance != null && Game.instance != null;
        }

        // ------------------------------------------------------------------
        // 本体（1フレームで済ませる）
        // ------------------------------------------------------------------

        private static void RunAll()
        {
            Plugin.Log.LogInfo(Tag + "開始（専用サーバー・Time.time=" + Num(Time.time) + "・サーバーの値=" +
                               (ServerConfig.HasServerValues ? "あり" : "なし") + "）。");
            Application.logMessageReceived += OnUnityLog;
            try
            {
                Step("S0", "準備", null, S0Prepare);
                Step("S1", "設定の実効値", null, S1Config);
                Step("S2", "体力が高いと寄生しない", Need(true, false, true, false), S2HighHp);
                Step("S3", "体力40%以下で寄生する", Need(true, false, true, false), S3Parasite);
                Step("S4", "湧く", Need(true, false, false, false), S4Spawn);
                Step("S5", "宿主中は重ねて寄生しない", Need(true, false, true, false), S5NoStack);
                Step("S6", "狙わない", Need(true, true, true, true), S6Avoid);
                Step("S7", "10秒たつと狙う", Need(true, false, false, true), S7AvoidEnds);
                Step("S8", "免疫なし", Need(true, false, false, true), S8NoImmunity);
                Step("S9", "連鎖の星", Need(true, false, false, true), S9ChainStars);
                Step("S10", "本物の当たりの道で寄生する", Need(true, false, true, false), S10RealPath);
            }
            finally
            {
                try { Cleanup(); }
                catch (Exception e) { _cleanupNotes.Add("後片付けが落ちた: " + Describe(e)); }
                Application.logMessageReceived -= OnUnityLog;
            }
        }

        private static string S0Prepare()
        {
            _origLocal = Player.m_localPlayer;
            _basePlayers = Player.GetAllPlayers().Count;
            _baseline = new HashSet<Character>(Character.GetAllCharacters());
            _baseCharacters = _baseline.Count;
            TickHost.ResetSession();

            Expect(FSpawnAt != null && FHostUntil != null && FImmuneUntil != null && FChained != null,
                "TickHost の private な時刻と _chained", "4つとも見つかる", "見つからないものがある");
            Expect(TickHostConfig.On, "84_TickHost.Enabled", "有効", "無効");

            GameObject playerPrefab = Game.instance.m_playerPrefab;
            if (playerPrefab == null) playerPrefab = ZNetScene.instance.GetPrefab("Player");
            GameObject tickPrefab = ZNetScene.instance.GetPrefab(TickHostConfig.TickPrefab.Value);
            Expect(playerPrefab != null, "プレイヤーの prefab", "ある", "無い");
            Expect(tickPrefab != null, "ティックの prefab（" + TickHostConfig.TickPrefab.Value + "）", "ある", "無い");

            if (playerPrefab != null)
            {
                _a = MakePlayer(playerPrefab, BasePos, IdA, "EvProbeA", "A");
                _b = MakePlayer(playerPrefab, BasePos + new Vector3(0f, 0f, 3f), IdB, "EvProbeB", "B");
            }
            if (tickPrefab != null)
                _t0 = MakeTick(tickPrefab, BasePos + new Vector3(-4f, 0f, 0f), "T0");

            if (_a != null)
            {
                _a.SetMaxHealth(MaxHpA, false);
                _a.SetHealth(MaxHpA);
            }
            if (_t0 != null) _hitT0 = PoisonHit(_t0);

            Expect(_a != null && Owned(_a), "A", "作れて ZDO の持ち主", _a == null ? "作れなかった" : "持ち主でない");
            Expect(_b != null && Owned(_b), "B", "作れて ZDO の持ち主", _b == null ? "作れなかった" : "持ち主でない");
            Expect(_t0 != null && Owned(_t0), "T0", "作れて ZDO の持ち主", _t0 == null ? "作れなかった" : "持ち主でない");
            if (_a != null)
            {
                Expect(_a.GetPlayerID() == IdA, "A の PlayerID", IdA.ToString(), _a.GetPlayerID().ToString());
                Expect(Mathf.Approximately(_a.GetMaxHealth(), MaxHpA) && Mathf.Approximately(_a.GetHealth(), MaxHpA),
                    "A の体力", Num(MaxHpA) + "/" + Num(MaxHpA), Num(_a.GetHealth()) + "/" + Num(_a.GetMaxHealth()));
                Expect(Player.GetAllPlayers().Contains(_a), "A がプレイヤーの名簿に", "いる", "いない");
            }
            if (_b != null)
            {
                Expect(_b.GetPlayerID() == IdB, "B の PlayerID", IdB.ToString(), _b.GetPlayerID().ToString());
                Expect(Player.GetAllPlayers().Contains(_b), "B がプレイヤーの名簿に", "いる", "いない");
            }
            if (_hitT0 != null)
            {
                Character att = _hitT0.GetAttacker();
                Expect(att == _t0 && TickHost.IsTickOrGjall(att), "毒の当たりの攻撃者", "T0（ティック）", Name(att));
                Expect(_hitT0.m_damage.m_poison > 0f, "毒の当たりの毒", "0 より大きい", Num(_hitT0.m_damage.m_poison));
            }
            Expect(Player.m_localPlayer == _origLocal, "Player.m_localPlayer", Name(_origLocal), Name(Player.m_localPlayer));

            return "プレイヤー2（PlayerID " + IdA + "・" + IdB + "）とティック1（T0）を作った・場所 " + BasePos +
                   "・A の体力 " + (_a != null ? Num(_a.GetHealth()) + "/" + Num(_a.GetMaxHealth()) : "?") +
                   "・元の Player.m_localPlayer=" + Name(_origLocal) + "・元からいた生き物 " + _baseCharacters;
        }

        private static string S1Config()
        {
            float imm = ServerConfig.GetFloat("thImm", TickHostConfig.Immunity.Value);
            int chain = ServerConfig.GetInt("thChainStar", TickHostConfig.ChainMaxStars.Value);
            int cap = ServerConfig.GetInt("thCap", TickHostConfig.MaxHostTicks.Value);
            float host = ServerConfig.GetFloat("thHost", TickHostConfig.HostDuration.Value);
            float delay = ServerConfig.GetFloat("thDelay", TickHostConfig.ParasiteDelay.Value);
            float hp = ServerConfig.GetFloat("thHp", TickHostConfig.HpThreshold.Value);
            Expect(imm == 0f, "thImm", "0", Num(imm));
            Expect(chain == 5, "thChainStar", "5", chain.ToString());
            Expect(cap == 0, "thCap", "0", cap.ToString());
            Expect(host == 10f, "thHost", "10", Num(host));
            Expect(delay == 5f, "thDelay", "5", Num(delay));
            Expect(Mathf.Abs(hp - 0.4f) < 0.0001f, "thHp", "0.4", Num(hp));
            return "thImm=" + Num(imm) + "・thChainStar=" + chain + "・thCap=" + cap + "・thHost=" + Num(host) +
                   "・thDelay=" + Num(delay) + "・thHp=" + Num(hp) + "・サーバーの値=" + (ServerConfig.HasServerValues ? "あり" : "なし");
        }

        private static string S2HighHp()
        {
            float ratio = _a.GetHealth() / _a.GetMaxHealth();
            Expect(ratio > Threshold(), "呼ぶ前の A の体力の割合", "しきい値 " + Num(Threshold()) + " より上", Num(ratio));
            Expect(GetF(FSpawnAt) == 0f && GetF(FHostUntil) == 0f, "呼ぶ前の _spawnAt / _hostUntil", "0 / 0",
                Num(GetF(FSpawnAt)) + " / " + Num(GetF(FHostUntil)));
            CallOnDamaged(_a, _hitT0);
            Expect(GetF(FSpawnAt) == 0f, "_spawnAt", "0", Num(GetF(FSpawnAt)));
            Expect(!HasSe(_a, TickHost.ParasiteSeName), "状態異常 " + TickHost.ParasiteSeName, "無い", "ある");
            return "HP " + Num(_a.GetHealth()) + "/" + Num(_a.GetMaxHealth()) + "・_spawnAt=" + Num(GetF(FSpawnAt));
        }

        private static string S3Parasite()
        {
            _a.SetHealth(_a.GetMaxHealth() * 0.3f);
            float ratio = _a.GetHealth() / _a.GetMaxHealth();
            Expect(ratio <= Threshold(), "呼ぶ前の A の体力の割合", "しきい値 " + Num(Threshold()) + " 以下", Num(ratio));
            float delay = ServerConfig.GetFloat("thDelay", TickHostConfig.ParasiteDelay.Value);
            CallOnDamaged(_a, _hitT0);
            float spawnAt = GetF(FSpawnAt);
            Expect(spawnAt > 0f, "_spawnAt", "0 より大きい", Num(spawnAt));
            Expect(Mathf.Abs(spawnAt - (Time.time + delay)) < 0.05f, "_spawnAt", "今＋" + Num(delay) + "秒（" + Num(Time.time + delay) + "）", Num(spawnAt));
            Expect(HasSe(_a, TickHost.ParasiteSeName), "状態異常 " + TickHost.ParasiteSeName, "ある", "無い");
            Expect(Player.m_localPlayer == _origLocal, "Player.m_localPlayer", Name(_origLocal), Name(Player.m_localPlayer));
            return "HP " + Num(_a.GetHealth()) + "/" + Num(_a.GetMaxHealth()) + "・_spawnAt=" + Num(spawnAt) +
                   "（今 " + Num(Time.time) + "＋" + Num(delay) + "秒）・状態異常 " + TickHost.ParasiteSeName + " あり";
        }

        private static string S4Spawn()
        {
            float delay = ServerConfig.GetFloat("thDelay", TickHostConfig.ParasiteDelay.Value);
            float host = ServerConfig.GetFloat("thHost", TickHostConfig.HostDuration.Value);
            Expect(GetF(FSpawnAt) > 0f, "呼ぶ前の _spawnAt（S3 の寄生）", "0 より大きい", Num(GetF(FSpawnAt)));

            HashSet<Character> before = new HashSet<Character>(Character.GetAllCharacters());
            AdvanceClock(delay + 0.5f);
            TickHost.LocalUpdate(_a);
            List<Character> born = NewCharacters(before);
            foreach (Character c in born) Track(c.gameObject, "S4で湧いた" + TickHost.Bare(c.name), false);

            Expect(born.Count == 1, "増えた生き物", "1匹", born.Count + "匹");
            if (born.Count >= 1) _t1 = born[0];
            long avoidIn = 0L;
            if (_t1 != null)
            {
                RenameMade(_t1.gameObject, "T1");
                Expect(TickHost.IsTick(_t1), "増えたのは", "ティック", TickHost.Bare(_t1.name));
                ZDO tz = Zdo(_t1);
                Expect(tz != null, "T1 の ZDO", "ある", "無い");
                if (tz != null)
                {
                    Expect(tz.GetBool(TickHost.ZHostTick, false), TickHost.ZHostTick, "True", "False");
                    Expect(tz.GetLong(TickHost.ZHostOf, 0L) == _a.GetPlayerID(), TickHost.ZHostOf, _a.GetPlayerID().ToString(),
                        tz.GetLong(TickHost.ZHostOf, 0L).ToString());
                    avoidIn = tz.GetLong(TickHost.ZAvoidUntil, 0L) - NowMs();
                    long want = (long)(host * 1000f);
                    Expect(Math.Abs(avoidIn - want) <= 1000L, TickHost.ZAvoidUntil, "今＋" + want + "ms（±1000ms）", "今＋" + avoidIn + "ms");
                }
            }
            Expect(HasSe(_a, TickHost.HostSeName), "状態異常 " + TickHost.HostSeName, "ある", "無い");
            Expect(GetF(FHostUntil) > 0f, "_hostUntil", "0 より大きい", Num(GetF(FHostUntil)));
            Expect(GetF(FSpawnAt) == 0f, "_spawnAt", "0", Num(GetF(FSpawnAt)));
            return "ティックが1匹増えた（T1・level " + (_t1 != null ? _t1.GetLevel().ToString() : "?") + "）・" +
                   TickHost.ZHostTick + "=True・" + TickHost.ZHostOf + "=" + _a.GetPlayerID() + "・" +
                   TickHost.ZAvoidUntil + "=今＋" + avoidIn + "ms・状態異常 " + TickHost.HostSeName + " あり・_hostUntil=" +
                   Num(GetF(FHostUntil)) + "（今 " + Num(Time.time) + "）";
        }

        private static string S5NoStack()
        {
            float ratio = _a.GetHealth() / _a.GetMaxHealth();
            Expect(ratio <= Threshold(), "呼ぶ前の A の体力の割合", "しきい値 " + Num(Threshold()) + " 以下", Num(ratio));
            Expect(GetF(FHostUntil) > 0f, "呼ぶ前の _hostUntil（宿主中）", "0 より大きい", Num(GetF(FHostUntil)));
            CallOnDamaged(_a, _hitT0);
            Expect(GetF(FSpawnAt) == 0f, "_spawnAt", "0", Num(GetF(FSpawnAt)));
            return "HP " + Num(_a.GetHealth()) + "/" + Num(_a.GetMaxHealth()) + "・_hostUntil=" + Num(GetF(FHostUntil)) +
                   "・_spawnAt=" + Num(GetF(FSpawnAt));
        }

        private static string S6Avoid()
        {
            // 実際に動いているプレイヤーと同じように、ティックから「聞こえる」状態にする（Retarget のタンクの枝は感知できた人だけを候補にする）。
            _a.AddNoise(30f);
            _b.AddNoise(30f);

            bool t1a = TickHost.Avoids(_t1, _a);
            bool t1b = TickHost.Avoids(_t1, _b);
            bool t0a = TickHost.Avoids(_t0, _a);
            Expect(t1a, "Avoids(T1, A)", "True", "False");
            Expect(!t1b, "Avoids(T1, B)", "False", "True");
            Expect(!t0a, "Avoids(T0, A)", "False", "True");

            BaseAI ai1 = _t1.GetBaseAI();
            Expect(ai1 != null, "T1 の BaseAI", "ある", "無い");
            string ra = "?", rb = "?", sense = "?";
            if (ai1 != null)
            {
                Character toA = TickHost.Retarget(ai1, _a);
                Character toB = TickHost.Retarget(ai1, _b);
                ra = Name(toA);
                rb = Name(toB);
                Expect(toA != _a, "Retarget(T1, A)", "A 以外", ra);
                Expect(toB != null && toB != _a, "Retarget(T1, B)", "B（null でも A でもない相手）", rb);
                sense = "A=" + ai1.CanSenseTarget(_a) + " B=" + ai1.CanSenseTarget(_b);
            }
            BaseAI ai0 = _t0.GetBaseAI();
            string r0 = ai0 != null ? Name(TickHost.Retarget(ai0, _a)) : "?";
            return "Avoids(T1,A)=" + t1a + "・Avoids(T1,B)=" + t1b + "・Avoids(T0,A)=" + t0a +
                   "・Retarget(T1,A)→" + ra + "・Retarget(T1,B)→" + rb + "・Retarget(T0,A)→" + r0 +
                   "・T1 からの感知 " + sense + "・thTank=" + ServerConfig.GetInt("thTank", TickHostConfig.TankTarget.Value ? 1 : 0);
        }

        private static string S7AvoidEnds()
        {
            ZDO tz = Zdo(_t1);
            Expect(tz != null, "T1 の ZDO", "ある", "無い");
            if (tz == null) return "";
            Expect(TickHost.Avoids(_t1, _a), "書き換える前の Avoids(T1, A)", "True", "False");
            tz.Set(TickHost.ZAvoidUntil, NowMs() - 1L);
            bool avoids = TickHost.Avoids(_t1, _a);
            Expect(!avoids, "Avoids(T1, A)", "False", "True");
            BaseAI ai1 = _t1.GetBaseAI();
            Character toA = ai1 != null ? TickHost.Retarget(ai1, _a) : null;
            Expect(toA != null, "Retarget(T1, A)", "null でない", "null");
            return TickHost.ZAvoidUntil + " を今−1ms に書き換えた・Avoids(T1,A)=" + avoids + "・Retarget(T1,A)→" + Name(toA);
        }

        private static string S8NoImmunity()
        {
            float host = ServerConfig.GetFloat("thHost", TickHostConfig.HostDuration.Value);
            ZDO az = Zdo(_a);
            bool flagBefore = az != null && az.GetBool(TickHost.ZHost, false);
            Expect(flagBefore, "進める前の " + TickHost.ZHost, "True", "False");
            Expect(GetF(FHostUntil) > 0f, "進める前の _hostUntil", "0 より大きい", Num(GetF(FHostUntil)));

            AdvanceClock(host + 0.5f);
            TickHost.LocalUpdate(_a);
            bool flagAfter = az != null && az.GetBool(TickHost.ZHost, false);
            Expect(GetF(FHostUntil) == 0f, "_hostUntil", "0", Num(GetF(FHostUntil)));
            Expect(!flagAfter, TickHost.ZHost, "False", "True");

            float ratio = _a.GetHealth() / _a.GetMaxHealth();
            Expect(ratio <= Threshold(), "呼ぶ前の A の体力の割合", "しきい値 " + Num(Threshold()) + " 以下", Num(ratio));
            float immuneLeft = GetF(FImmuneUntil) - Time.time;
            // 引き金は T1（宿主から湧いたティック）。S9 で連鎖の星を見るため。
            CallOnDamaged(_a, PoisonHit(_t1));
            float spawnAt = GetF(FSpawnAt);
            Expect(spawnAt > 0f, "_spawnAt（宿主が終わった直後の毒）", "0 より大きい", Num(spawnAt));
            return "宿主の " + Num(host) + "秒が過ぎた・_hostUntil=" + Num(GetF(FHostUntil)) + "・" + TickHost.ZHost + " " + flagBefore + "→" + flagAfter +
                   "・免疫の残り " + Num(immuneLeft) + "秒・HP " + Num(_a.GetHealth()) + "/" + Num(_a.GetMaxHealth()) +
                   " で T1 の毒 → _spawnAt=" + Num(spawnAt) + "（すぐにまた寄生した）";
        }

        private static string S9ChainStars()
        {
            float delay = ServerConfig.GetFloat("thDelay", TickHostConfig.ParasiteDelay.Value);
            bool chained = FChained != null && (bool)FChained.GetValue(null);
            Expect(chained, "_chained（引き金が宿主から湧いたティック T1）", "True", "False");
            Expect(GetF(FSpawnAt) > 0f, "呼ぶ前の _spawnAt（S8 の寄生）", "0 より大きい", Num(GetF(FSpawnAt)));

            float maxHp = _a.GetMaxHealth();
            int table = TickHost.StarsFor(maxHp);
            int capped = TickHost.CappedStars(maxHp, true);
            Expect(capped == table, "CappedStars(" + Num(maxHp) + ", 連鎖)", "表どおり 星" + table, "星" + capped);
            foreach (float hp in new[] { 99f, 100f, 150f, 200f, 250f, 300f })
                Expect(TickHost.CappedStars(hp, true) == TickHost.StarsFor(hp), "CappedStars(" + Num(hp) + ", 連鎖)",
                    "表どおり 星" + TickHost.StarsFor(hp), "星" + TickHost.CappedStars(hp, true));

            HashSet<Character> before = new HashSet<Character>(Character.GetAllCharacters());
            AdvanceClock(delay + 0.5f);
            TickHost.LocalUpdate(_a);
            List<Character> born = NewCharacters(before);
            foreach (Character c in born) Track(c.gameObject, "S9で湧いた" + TickHost.Bare(c.name), false);
            Expect(born.Count == 1, "増えた生き物", "1匹", born.Count + "匹");
            if (born.Count >= 1) _t2 = born[0];
            int level = 0;
            if (_t2 != null)
            {
                RenameMade(_t2.gameObject, "T2");
                level = _t2.GetLevel();
                Expect(TickHost.IsTick(_t2), "増えたのは", "ティック", TickHost.Bare(_t2.name));
                Expect(level == table + 1, "T2 の level", (table + 1) + "（星" + table + "）", level + "（星" + (level - 1) + "）");
                Expect(TickHost.IsHostTick(_t2), "T2 の " + TickHost.ZHostTick, "True", "False");
            }
            return "引き金 T1（_chained=" + chained + "）・最大HP " + Num(maxHp) + " → 表の星" + table + "・CappedStars(連鎖)=星" + capped +
                   "・湧いた T2 の level " + level + "（星" + (level - 1) + "）・HP 99〜300 の6点でも表どおり";
        }

        /// <summary>
        /// 🔴 本物の当たりの道（`Character.Damage` → `RPC_Damage` → `AddPoisonDamage`）で寄生するか。
        /// S2〜S9 は TickHost の入口を直接呼ぶので、バニラが `RPC_Damage` の中で毒を 0 にする段を通らない
        /// （2026-10-30 まで、その段のせいで寄生は実戦で一度も起きていなかったのに、S1〜S9 は全部 PASS だった）。
        /// </summary>
        private static string S10RealPath()
        {
            float host = ServerConfig.GetFloat("thHost", TickHostConfig.HostDuration.Value);
            // S9 の宿主を終わらせ、寄生の状態異常も外して「寄生していない・体力が低い」から始める
            AdvanceClock(host + 0.5f);
            TickHost.LocalUpdate(_a);
            _a.GetSEMan().RemoveStatusEffect(TickHost.ParasiteSeName.GetStableHashCode(), true);
            _a.SetHealth(_a.GetMaxHealth() * 0.3f);
            Expect(GetF(FSpawnAt) == 0f && GetF(FHostUntil) == 0f, "呼ぶ前の _spawnAt / _hostUntil", "0 / 0",
                Num(GetF(FSpawnAt)) + " / " + Num(GetF(FHostUntil)));
            Expect(!HasSe(_a, TickHost.ParasiteSeName), "呼ぶ前の状態異常 " + TickHost.ParasiteSeName, "無い", "ある");

            Player prev = Player.m_localPlayer;
            try
            {
                Player.m_localPlayer = _a;
                _a.Damage(PoisonHit(_t0));   // 持ち主はこの端末なので、RPC_Damage はこの呼び出しの中で同期的に走る
            }
            finally { Player.m_localPlayer = prev; }

            float spawnAt = GetF(FSpawnAt);
            Expect(spawnAt > 0f, "_spawnAt", "0 より大きい", Num(spawnAt));
            Expect(HasSe(_a, TickHost.ParasiteSeName), "状態異常 " + TickHost.ParasiteSeName, "ある", "無い");
            Expect(HasSe(_a, "Poison"), "毒の状態異常（バニラの AddPoisonDamage が入れる）", "ある", "無い");
            Expect(TickHost.CurrentHit == null, "当たりの預かり（呼んだ後）", "空", "残っている");
            Expect(Player.m_localPlayer == _origLocal, "Player.m_localPlayer", Name(_origLocal), Name(Player.m_localPlayer));
            return "宿主を終わらせ HP " + Num(_a.GetHealth()) + "/" + Num(_a.GetMaxHealth()) +
                   " で T0 の毒20を Character.Damage で当てた → _spawnAt=" + Num(spawnAt);
        }

        // ------------------------------------------------------------------
        // 後片付け（同じフレームで消す）と、消えたかどうかの確認（数フレーム後）
        // ------------------------------------------------------------------

        private static void Cleanup()
        {
            int exBefore = _unityExceptions;
            _unityExceptionFirst = "";
            try { CleanupCore(); }
            finally { _cleanupExceptions = _unityExceptions - exBefore; }
        }

        private static void CleanupCore()
        {
            if (Player.m_localPlayer != _origLocal)
            {
                _cleanupNotes.Add("Player.m_localPlayer が " + Name(Player.m_localPlayer) + " のままだったので戻した");
                Player.m_localPlayer = _origLocal;
            }

            // 追っていない生き物が残っていないか（途中で落ちた段が湧かせた分）
            if (_baseline != null)
                foreach (Character c in NewCharacters(_baseline))
                    if (!IsTracked(c.gameObject)) Track(c.gameObject, "追っていなかった" + TickHost.Bare(c.name), c is Player);

            foreach (Made m in _made)
            {
                try
                {
                    if (m.Go == null) continue;
                    ZNetView nv = m.Go.GetComponent<ZNetView>();
                    if (nv != null && nv.IsValid()) nv.ClaimOwnership();   // 持ち主でないと ZDO が消えない
                    if (ZNetScene.instance != null) ZNetScene.instance.Destroy(m.Go);
                    // 🔴 同じフレームの残り（LateUpdate など）で、ZDO の無い作りかけが動かないよう、その場で消す。
                    if (m.Go != null) UnityEngine.Object.DestroyImmediate(m.Go);
                }
                catch (Exception e) { _cleanupNotes.Add(m.Label + " を消すときに落ちた: " + Describe(e)); }
            }
            TickHost.ResetSession();
            _a = null; _b = null; _t0 = null; _t1 = null; _t2 = null; _hitT0 = null;
        }

        private static void VerifyCleanupAndReport()
        {
            try
            {
                Step("後片付け", "作った物を消した", null, delegate
                {
                    int players = 0, ticks = 0, gone = 0;
                    List<string> left = new List<string>();
                    foreach (Made m in _made)
                    {
                        if (m.IsPlayer) players++; else ticks++;
                        bool goGone = !m.HadGo || m.Go == null;
                        bool zdoGone = m.Id.IsNone() || ZDOMan.instance == null || ZDOMan.instance.GetZDO(m.Id) == null;
                        if (goGone && zdoGone) gone++;
                        else left.Add(m.Label + (goGone ? "" : " の物") + (zdoGone ? "" : " の ZDO"));
                    }
                    Expect(gone == _made.Count, "消した数", _made.Count.ToString(),
                        gone + (left.Count > 0 ? "（残り: " + string.Join("、", left) + "）" : ""));
                    Expect(Player.m_localPlayer == _origLocal, "Player.m_localPlayer", Name(_origLocal), Name(Player.m_localPlayer));
                    Expect(Player.GetAllPlayers().Count == _basePlayers, "プレイヤーの名簿", _basePlayers + "人", Player.GetAllPlayers().Count + "人");
                    Expect(GetF(FSpawnAt) == 0f && GetF(FHostUntil) == 0f && GetF(FImmuneUntil) == 0f, "ResetSession の後の時刻", "0 / 0 / 0",
                        Num(GetF(FSpawnAt)) + " / " + Num(GetF(FHostUntil)) + " / " + Num(GetF(FImmuneUntil)));
                    Expect(_cleanupNotes.Count == 0, "後片付けの途中の問題", "無い", string.Join("；", _cleanupNotes));
                    Expect(_cleanupExceptions == 0, "消す間に Unity が記録した例外", "0件", _cleanupExceptions + "件 " + _unityExceptionFirst);
                    return "作った " + _made.Count + "（プレイヤー" + players + "・ティック" + ticks + "）/ 消した " + gone +
                           "（物も ZDO も残っていない）・Player.m_localPlayer=" + Name(Player.m_localPlayer) +
                           "・プレイヤーの名簿 " + _basePlayers + "→" + Player.GetAllPlayers().Count + "人" +
                           "・生き物の名簿 " + _baseCharacters + "→" + Character.GetAllCharacters().Count;
                });
            }
            finally
            {
                string line = Tag + "結果: PASS " + _pass + " / FAIL " + _fail + " / SKIP " + _skip;
                if (_fail == 0 && _skip == 0) Plugin.Log.LogInfo(line);
                else Plugin.Log.LogWarning(line);
            }
        }

        // ------------------------------------------------------------------
        // 部品
        // ------------------------------------------------------------------

        /// <summary>1段ぶん。落ちても FAIL にして次の段へ進む。</summary>
        private static void Step(string id, string title, string blocked, Func<string> body)
        {
            if (blocked != null)
            {
                _skip++;
                Plugin.Log.LogWarning(Tag + id + " SKIP " + title + "（理由: " + blocked + "）");
                return;
            }
            _bad.Clear();
            int exBefore = _unityExceptions;
            _unityExceptionFirst = "";
            string detail = "";
            try { detail = body() ?? ""; }
            catch (Exception e) { _bad.Add("途中で落ちた 期待 最後まで走る 実際 " + Describe(e)); }
            if (_unityExceptions > exBefore)
                _bad.Add("この段の間に Unity が記録した例外 期待 0件 実際 " + (_unityExceptions - exBefore) + "件 " + _unityExceptionFirst);

            if (_bad.Count == 0)
            {
                _pass++;
                Plugin.Log.LogInfo(Tag + id + " PASS " + title + "（" + detail + "）");
            }
            else
            {
                _fail++;
                Plugin.Log.LogWarning(Tag + id + " FAIL " + title + "（" + string.Join("／", _bad) +
                                      (detail.Length > 0 ? "｜" + detail : "") + "）");
            }
        }

        private static void Expect(bool ok, string what, string expected, string actual)
        {
            if (!ok) _bad.Add(what + " 期待 " + expected + " 実際 " + actual);
        }

        /// <summary>その段に要るダミーが揃っているか。揃っていなければ SKIP の理由を返す。</summary>
        private static string Need(bool a, bool b, bool t0, bool t1)
        {
            List<string> miss = new List<string>();
            if (a && _a == null) miss.Add("プレイヤー A");
            if (b && _b == null) miss.Add("プレイヤー B");
            if (t0 && (_t0 == null || _hitT0 == null)) miss.Add("ティック T0");
            if (t1 && _t1 == null) miss.Add("湧いたティック T1（S4）");
            return miss.Count == 0 ? null : string.Join("・", miss) + " が無い";
        }

        /// <summary>
        /// サーバーが接続者のプレイヤーを作るのと同じ道（ZDO を先に用意し、持ち主でない状態で Awake）で作り、
        /// Awake の後に持ち主を取る。ZDO は保存対象にしない。
        /// </summary>
        private static Player MakePlayer(GameObject prefab, Vector3 pos, long id, string name, string label)
        {
            int hash = prefab.name.GetStableHashCode();
            ZDO zdo = ZDOMan.instance.CreateNewZDO(pos, hash);
            ZDOID uid = zdo.m_uid;
            GameObject go = null;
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
                bool unused = ZNetView.m_initZDO != null;
                ZNetView.m_initZDO = prevInit;
                ZNetView.m_useInitZDO = prevUse;
                zdo.SetOwner(ZDOMan.GetSessionID());
                Made m = new Made { Label = label, Go = go, HadGo = go != null, Id = uid, IsPlayer = true };
                _made.Add(m);
                if (go == null || unused)
                {
                    // ZNetView が ZDO を受け取らなかった。ZDO だけが残らないよう、ここで消す。
                    ZDOMan.instance.DestroyZDO(zdo);
                    _cleanupNotes.Add(label + " の ZDO を ZNetView が受け取らなかった");
                }
            }
            Player p = go.GetComponent<Player>();
            if (p == null) throw new InvalidOperationException(label + " に Player が付いていない");
            p.SetPlayerID(id, name);
            return p;
        }

        private static Character MakeTick(GameObject prefab, Vector3 pos, string label)
        {
            GameObject go = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.identity);
            Track(go, label, false);
            Character c = go.GetComponent<Character>();
            if (c == null) throw new InvalidOperationException(label + " に Character が付いていない");
            return c;
        }

        private static void Track(GameObject go, string label, bool isPlayer)
        {
            if (go == null || IsTracked(go)) return;
            ZNetView nv = go.GetComponent<ZNetView>();
            ZDOID id = nv != null && nv.IsValid() ? nv.GetZDO().m_uid : ZDOID.None;
            _made.Add(new Made { Label = label, Go = go, HadGo = true, Id = id, IsPlayer = isPlayer });
        }

        private static bool IsTracked(GameObject go)
        {
            foreach (Made m in _made) if (m.Go == go) return true;
            return false;
        }

        private static void RenameMade(GameObject go, string label)
        {
            foreach (Made m in _made) if (m.Go == go) m.Label = label;
        }

        private static HitData PoisonHit(Character attacker)
        {
            HitData hit = new HitData();
            hit.m_damage.m_poison = 20f;
            hit.SetAttacker(attacker);
            return hit;
        }

        /// <summary>🔴 OnDamaged は「被害者＝この端末の本人」のときだけ進む。呼び出しの間だけ本人にし、必ず元へ戻す。</summary>
        private static void CallOnDamaged(Player me, HitData hit)
        {
            Player prev = Player.m_localPlayer;
            try
            {
                Player.m_localPlayer = me;
                TickHost.OnDamaged(me, hit);
            }
            finally { Player.m_localPlayer = prev; }
        }

        /// <summary>
        /// 時間を sec 秒進めたのと同じ状態にする（TickHost の3つの期限を同じ量だけ前へずらす）。
        /// 0 は「無し」の意味なので、過ぎた期限は 0 にせず小さな正の値で止める。
        /// </summary>
        private static void AdvanceClock(float sec)
        {
            float s = GetF(FSpawnAt);
            if (s > 0f) SetF(FSpawnAt, Mathf.Max(s - sec, 0.0001f));
            float h = GetF(FHostUntil);
            if (h > 0f) SetF(FHostUntil, Mathf.Max(h - sec, 0.0001f));
            float i = GetF(FImmuneUntil);
            if (i > 0f) SetF(FImmuneUntil, i - sec);
        }

        private static List<Character> NewCharacters(HashSet<Character> before)
        {
            List<Character> list = new List<Character>();
            foreach (Character c in Character.GetAllCharacters())
                if (c != null && !before.Contains(c)) list.Add(c);
            return list;
        }

        private static float Threshold()
        {
            return ServerConfig.GetFloat("thHp", TickHostConfig.HpThreshold.Value);
        }

        private static bool HasSe(Character c, string seName)
        {
            return c != null && c.GetSEMan() != null && c.GetSEMan().HaveStatusEffect(seName.GetStableHashCode());
        }

        private static ZDO Zdo(Component c)
        {
            if (c == null) return null;
            ZNetView nv = c.GetComponent<ZNetView>();
            return nv != null && nv.IsValid() ? nv.GetZDO() : null;
        }

        private static bool Owned(Component c)
        {
            ZDO z = Zdo(c);
            return z != null && z.IsOwner();
        }

        private static long NowMs()
        {
            return (long)(ZNet.instance.GetTimeSeconds() * 1000.0);
        }

        private static float GetF(FieldInfo f) { return (float)f.GetValue(null); }
        private static void SetF(FieldInfo f, float v) { f.SetValue(null, v); }
        private static string Num(float v) { return ServerConfig.Num(v); }

        private static string Name(Character c)
        {
            if (c == null) return "null";
            if (c == _a) return "A";
            if (c == _b) return "B";
            if (c == _t0) return "T0";
            if (c == _t1) return "T1";
            if (c == _t2) return "T2";
            return c.name;
        }

        /// <summary>例外の先頭3行（種類とメッセージ ＋ スタックの先頭2行）。</summary>
        private static string Describe(Exception e)
        {
            string[] st = (e.StackTrace ?? "").Split('\n');
            string s = e.GetType().Name + ": " + e.Message;
            for (int i = 0; i < st.Length && i < 2; i++) s += " ← " + st[i].Trim();
            return s;
        }

        /// <summary>Awake の中の例外などは Unity が握って記録するだけなので、検査の間だけ数える。</summary>
        private static void OnUnityLog(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Exception) return;
            _unityExceptions++;
            if (_unityExceptionFirst.Length > 0) return;
            string[] st = (stackTrace ?? "").Split('\n');
            string s = condition;
            for (int i = 0; i < st.Length && i < 2; i++) s += " ← " + st[i].Trim();
            _unityExceptionFirst = s;
        }
    }

    /// <summary>ワールドの読み込みが済んだ後（ZNetScene が回り始めてから）に1回だけ走らせる。無効なら最初の1回で降りる。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_TickProbe
    {
        private static void Postfix()
        {
            TickProbe.OnSceneUpdate();
        }
    }
}
