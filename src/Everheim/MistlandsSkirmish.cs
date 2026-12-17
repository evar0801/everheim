using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **霧の中の小競り合い**（160_MistSkirmish・docs/design/mistlands_skirmish.md）。
    ///
    /// 霧の地を歩いていると、ときどき霧の向こうでドヴェルグの一隊とシーカーの群れが戦い始める。
    /// バニラの勢力どうし（Dverger と MistlandsMonsters）は互いに敵なので、近くに出すだけで勝手に戦う
    /// （`BaseAI.IsEnemy` を 1.0.17 の IL で確認・2026-10-30）。
    /// 加勢して（シーカーを1回でも殴って）ドヴェルグが1人でも生き残れば、信用（サーバー全体）・コイン・礼の品。
    /// 放っておけば、どちらかが勝つ。ドヴェルグが全滅すれば何ももらえない。
    ///
    /// 流れ（拠点防衛 `DvergrDefense` と同じ型）:
    ///   ①霧の地にいるプレイヤーのゲームが、CheckInterval ごとにサーバーへ「始めてよいか」を聞く
    ///   ②サーバーが確率と待ち時間（サーバー全体で1つ）で許可し、番号を振る
    ///   ③聞いたゲームが 45〜70m 先に両陣営を出して見届ける（近くの全員へ「戦いの音」と地図の印）
    ///   ④シーカーが殴られたら、殴られた側の持ち主のゲームから「誰が加勢したか」が届く
    ///   ⑤決着を見届けたゲームがサーバーへ結果を送り、サーバーが信用を1回だけ動かして全員へ知らせる
    ///
    /// 🔴 小競り合いのドヴェルグには、プレイヤーの攻撃が当たらない（杖の範囲攻撃の巻き添えで手配が付かないように）。
    /// 🔴 星は `40_CreatureLevels` の表で決まる（自然に湧く敵と同じ・SetLevel(1) を呼んで抽選させる）。
    /// 🔴 出した敵とドヴェルグは ZDO に期限を持ち、期限を過ぎて近くにプレイヤーがいなければ持ち主が消す（世界に溜めない）。
    /// 🔴 ドヴェルグとの信用と手配度（72_Dvergr）が無効なら起きない（報酬の信用と、誤射を罪にしない処理がそちらに乗っている）。
    /// </summary>
    internal static class MistSkirmishConfig
    {
        public const string Section = "160_MistSkirmish";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> CheckInterval;
        public static ConfigEntry<float> Chance;
        public static ConfigEntry<float> CooldownMin;
        public static ConfigEntry<string> Distance;
        public static ConfigEntry<string> DvergrPrefabs;
        public static ConfigEntry<int> DvergrCount;
        public static ConfigEntry<string> SeekerPrefabs;
        public static ConfigEntry<int> SeekerBase;
        public static ConfigEntry<int> SeekerPerPlayer;
        public static ConfigEntry<int> SeekerMax;
        public static ConfigEntry<int> CreditReward;
        public static ConfigEntry<int> CoinReward;
        public static ConfigEntry<string> Gifts;
        public static ConfigEntry<float> TimeoutMin;
        public static ConfigEntry<float> ExpireMin;
        public static ConfigEntry<bool> MapPin;
        public static ConfigEntry<bool> VerboseLog;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "霧の中の小競り合い（docs/design/mistlands_skirmish.md）。霧の地を歩いていると、ときどき霧の向こうでドヴェルグの一隊とシーカーの群れが戦い始める。"
                + "加勢してドヴェルグが1人でも生き残れば、信用・コイン・礼の品。72_Dvergr の Enabled が false のときは起きない。");
            CheckInterval = config.Bind(Section, "CheckInterval", 60f,
                "霧の地にいるプレイヤーのゲームが、サーバーへ「始めてよいか」を聞く間隔(秒)。10 未満は 10 として扱う。");
            Chance = config.Bind(Section, "Chance", 0.15f,
                "1回聞かれたときに始まる確率。1人で霧の地にいるとき、待ち時間が明けてから平均 約7分で起きる（60秒ごと・15%）。");
            CooldownMin = config.Bind(Section, "CooldownMin", 25f,
                "1回始まってから、サーバー全体で次が始まれるまでの分数（実時間）。拠点防衛の待ち時間（拠点ごと）は 40分。");
            Distance = config.Bind(Section, "Distance", "45,70",
                "戦いが起きる場所までの距離(m)の下限,上限。霧で見えない距離に出す（バニラの霧の中で見えるのは20〜30m）。");
            DvergrPrefabs = config.Bind(Section, "DvergrPrefabs", "Dverger,DvergerMageFire,DvergerMageIce,DvergerMageSupport",
                "ドヴェルグの一隊の顔ぶれ（, 区切り）。1人目（隊長）は必ず先頭の prefab、2人目からは残りから無作為。");
            DvergrCount = config.Bind(Section, "DvergrCount", 3,
                new ConfigDescription("ドヴェルグの人数。", new AcceptableValueRange<int>(1, 6)));
            SeekerPrefabs = config.Bind(Section, "SeekerPrefabs", "Seeker,Seeker,SeekerBrute",
                "シーカーの群れの顔ぶれ（, 区切り・先頭から順に繰り返す）。拠点防衛の1つの波と同じ顔ぶれ。");
            SeekerBase = config.Bind(Section, "SeekerBase", 4,
                new ConfigDescription("シーカーの数（近く(80m)にいるのが1人のとき）。", new AcceptableValueRange<int>(1, 12)));
            SeekerPerPlayer = config.Bind(Section, "SeekerPerPlayer", 1,
                new ConfigDescription("近く(80m)のプレイヤーが1人増えるごとに足すシーカーの数。", new AcceptableValueRange<int>(0, 4)));
            SeekerMax = config.Bind(Section, "SeekerMax", 8,
                new ConfigDescription("シーカーの数の上限。", new AcceptableValueRange<int>(1, 16)));
            CreditReward = config.Bind(Section, "CreditReward", 4,
                "加勢してドヴェルグが生き残ったときに上がる信用（サーバー全体で1つ）。比べる相手: 拠点防衛 10・依頼 8・物々交換は1人1日 5 まで。");
            CoinReward = config.Bind(Section, "CoinReward", 80,
                "加勢した人それぞれがもらうコイン。比べる相手: 拠点防衛は近くにいた人それぞれに 150。");
            Gifts = config.Bind(Section, "Gifts", "BlackCore:1:0.25,Sap:5:0.6,Softtissue:3:0.5",
                "隊長（倒れていれば生き残りの1人）が足元に置いていく礼の品（prefab:個数:確率 を , 区切り）。1項目ずつ抽選する。加勢した人がいなければ置かない。");
            TimeoutMin = config.Bind(Section, "TimeoutMin", 4f,
                "決着がつかないまま、この分数が過ぎたら見届けをやめる（報酬なし）。");
            ExpireMin = config.Bind(Section, "ExpireMin", 8f,
                "出したドヴェルグとシーカーの期限(分)。過ぎてから、近く(40m)にプレイヤーがいなくなった時点で消える（世界に溜めない）。");
            MapPin = config.Bind(Section, "MapPin", true,
                "戦いの場所を地図に一時的な印で出す（近く(150m)にいる人だけ・保存しない・決着で消える）。各自の画面だけの設定。");
            VerboseLog = config.Bind(Section, "VerboseLog", false, "始まり・加勢・決着・期限切れを1件ずつログへ出す（検証用）。");

            ServerConfig.Register("mlSkOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("mlSkInt", () => ServerConfig.Num(CheckInterval.Value));
            ServerConfig.Register("mlSkP", () => ServerConfig.Num(Chance.Value));
            ServerConfig.Register("mlSkCd", () => ServerConfig.Num(CooldownMin.Value));
            ServerConfig.Register("mlSkDist", () => Distance.Value);
            ServerConfig.Register("mlSkDvP", () => DvergrPrefabs.Value);
            ServerConfig.Register("mlSkDvN", () => ServerConfig.Num(DvergrCount.Value));
            ServerConfig.Register("mlSkSkP", () => SeekerPrefabs.Value);
            ServerConfig.Register("mlSkSkB", () => ServerConfig.Num(SeekerBase.Value));
            ServerConfig.Register("mlSkSkPP", () => ServerConfig.Num(SeekerPerPlayer.Value));
            ServerConfig.Register("mlSkSkMax", () => ServerConfig.Num(SeekerMax.Value));
            ServerConfig.Register("mlSkCr", () => ServerConfig.Num(CreditReward.Value));
            ServerConfig.Register("mlSkCoin", () => ServerConfig.Num(CoinReward.Value));
            ServerConfig.Register("mlSkGift", () => Gifts.Value);
            ServerConfig.Register("mlSkTo", () => ServerConfig.Num(TimeoutMin.Value));
            ServerConfig.Register("mlSkExp", () => ServerConfig.Num(ExpireMin.Value));
        }

        // ── サーバー値を優先して読む窓口 ──

        public static bool On => Enabled != null && DvergrConfig.On
                                 && ServerConfig.GetString("mlSkOn", Enabled.Value ? "1" : "0") == "1";

        public static float AskInterval => Mathf.Max(10f, ServerConfig.GetFloat("mlSkInt", CheckInterval.Value));
        public static float ChanceValue => ServerConfig.GetFloat("mlSkP", Chance.Value);
        public static float CooldownSec => ServerConfig.GetFloat("mlSkCd", CooldownMin.Value) * 60f;
        public static float TimeoutSec => Mathf.Max(30f, ServerConfig.GetFloat("mlSkTo", TimeoutMin.Value) * 60f);
        public static float ExpireSec => Mathf.Max(60f, ServerConfig.GetFloat("mlSkExp", ExpireMin.Value) * 60f);

        public static void Verbose(string message)
        {
            if (VerboseLog != null && VerboseLog.Value)
                Plugin.Log.LogInfo(MistSkirmish.Tag + " " + message);
        }
    }

    /// <summary>決着の知らせ（ゲーム → サーバー → 全員で同じ形）。</summary>
    internal sealed class MistSkirmishResult
    {
        public const int Won = 1, Lost = 2, Abandoned = 3, NoSpot = 4;

        public int Id;
        public int Outcome;
        public Vector3 Pos;
        public readonly List<long> Helpers = new List<long>();
        public readonly List<string> Names = new List<string>();

        public ZPackage Write()
        {
            var pkg = new ZPackage();
            pkg.Write(Id);
            pkg.Write(Outcome);
            pkg.Write(Pos);
            pkg.Write(Helpers.Count);
            for (int i = 0; i < Helpers.Count; i++)
            {
                pkg.Write(Helpers[i]);
                pkg.Write(i < Names.Count ? Names[i] : "?");
            }
            return pkg;
        }

        public static MistSkirmishResult Read(ZPackage pkg)
        {
            try
            {
                pkg.SetPos(0);
                var r = new MistSkirmishResult { Id = pkg.ReadInt(), Outcome = pkg.ReadInt(), Pos = pkg.ReadVector3() };
                int n = Mathf.Clamp(pkg.ReadInt(), 0, 16);
                for (int i = 0; i < n; i++)
                {
                    r.Helpers.Add(pkg.ReadLong());
                    r.Names.Add(pkg.ReadString());
                }
                return r;
            }
            catch (Exception e)
            {
                FirstN.Log("MistSkirmish.read", 3, $"{MistSkirmish.Tag} 決着の知らせを読めなかった: {e.Message}");
                return null;
            }
        }

        public string NamesText() => Names.Count == 0 ? "" : string.Join("・", Names.ToArray());
    }

    /// <summary>サーバーの受付。番号と待ち時間はサーバーだけが持つ（メモリだけ・再起動で空く）。</summary>
    internal static class MistSkirmishServer
    {
        private static int _nextId;
        private static int _activeId;
        private static double _activeUntil;
        private static double _cooldownUntil;

        public static void Reset()
        {
            // 再起動の前の番号と重ならないように、始まりの番号を散らす。
            _nextId = UnityEngine.Random.Range(1, 1000000);
            _activeId = 0;
            _activeUntil = 0d;
            _cooldownUntil = 0d;
        }

        private static bool IsServer => ZNet.instance != null && ZNet.instance.IsServer();
        private static double Now => ZNet.instance != null ? ZNet.instance.GetTimeSeconds() : 0d;

        public static void RPC_Req(long sender, Vector3 pos)
        {
            if (!IsServer || !MistSkirmishConfig.On) return;
            double now = Now;
            if (_activeId != 0 && now < _activeUntil) return;
            if (now < _cooldownUntil) return;
            if (UnityEngine.Random.value > MistSkirmishConfig.ChanceValue) return;
            _activeId = _nextId++;
            _activeUntil = now + MistSkirmishConfig.TimeoutSec + 120d;
            _cooldownUntil = now + MistSkirmishConfig.CooldownSec;
            MistSkirmishConfig.Verbose($"許可: #{_activeId} → peer {sender}");
            ZRoutedRpc.instance.InvokeRoutedRPC(sender, MistSkirmishRpc.Start, _activeId, pos);
        }

        public static void RPC_End(long sender, ZPackage pkg)
        {
            if (!IsServer) return;
            MistSkirmishResult r = MistSkirmishResult.Read(pkg);
            if (r == null || r.Id == 0 || r.Id != _activeId) return;   // 🔴 二重の報告・古い番号は数えない
            _activeId = 0;
            if (r.Outcome == MistSkirmishResult.NoSpot)
            {
                // 出す場所が見つからなかっただけ。待ち時間を丸ごと使わせず、少し後にまた聞けるようにする。
                _cooldownUntil = Now + 120d;
            }
            if (r.Outcome == MistSkirmishResult.Won && r.Helpers.Count > 0)
            {
                int credit = ServerConfig.GetInt("mlSkCr", MistSkirmishConfig.CreditReward.Value);
                if (credit > 0)
                    DvergrLedger.ApplyCredit(credit, $"{r.NamesText()} が霧の中でドヴェルグに加勢した");
            }
            MistSkirmishConfig.Verbose($"決着: #{r.Id} 結果 {r.Outcome}・加勢 {r.Helpers.Count} 人");
            ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, MistSkirmishRpc.Result, r.Write());
        }
    }

    /// <summary>見届け（湧かせたゲーム）と、全員の画面への知らせ。</summary>
    internal static class MistSkirmish
    {
        public const string Tag = "[Everheim][小競り合い]";

        /// <summary>出した個体の印（ZDO）。番号・役（1 ドヴェルグ／2 シーカー）・見届けるゲーム・期限（ワールド時刻の秒）。</summary>
        public static readonly int ZRun = "mlsk_run".GetStableHashCode();
        public static readonly int ZRole = "mlsk_role".GetStableHashCode();
        public static readonly int ZPeer = "mlsk_peer".GetStableHashCode();
        public static readonly int ZExpire = "mlsk_exp".GetStableHashCode();
        public const int RoleDvergr = 1, RoleSeeker = 2;

        private sealed class Run
        {
            public int Id;
            public Vector3 Center;
            public float EndAt;
            public Character Leader;
            public readonly List<Character> Dvergr = new List<Character>();
            public readonly List<Character> Seekers = new List<Character>();
            public readonly List<long> Helpers = new List<long>();
            public readonly List<string> Names = new List<string>();
        }

        private static Run _run;
        private static float _ask = 30f;
        private static float _sweep;
        private static readonly HashSet<string> _helpSent = new HashSet<string>();
        private static readonly Dictionary<int, KeyValuePair<float, Minimap.PinData>> _pins =
            new Dictionary<int, KeyValuePair<float, Minimap.PinData>>();

        private static readonly AccessTools.FieldRef<MonsterAI, Character> Target =
            AccessTools.FieldRefAccess<MonsterAI, Character>("m_targetCreature");

        private static double Now => ZNet.instance != null ? ZNet.instance.GetTimeSeconds() : 0d;

        public static void ResetSession()
        {
            _run = null;
            _ask = 30f;
            _sweep = 0f;
            _helpSent.Clear();
            _pins.Clear();   // 地図はワールドに入るたびに作り直されるので、印は持ち越さない
        }

        // ── 小競り合いの個体か（どのゲームでも呼べる）──

        public static int RoleOf(Character c)
        {
            ZDO z = DvergrUtil.Zdo(c);
            return z != null ? z.GetInt(ZRole, 0) : 0;
        }

        /// <summary>小競り合いのドヴェルグ（プレイヤーの攻撃が当たらない・罪にならない）。</summary>
        public static bool IsSkirmishDvergr(Character c) => c != null && RoleOf(c) == RoleDvergr;

        // ── 毎秒（見回り役から）──

        public static void LocalTick(Player p, float dt)
        {
            SweepPins();
            _sweep -= dt;
            if (_sweep <= 0f)
            {
                _sweep = 5f;
                SweepExpired();
            }
            if (_run != null)
            {
                Tick(p);
                return;
            }
            _ask -= dt;
            if (_ask > 0f) return;
            _ask = MistSkirmishConfig.AskInterval;
            if (!CanAsk(p)) return;
            ZRoutedRpc.instance?.InvokeRoutedRPC(MistSkirmishRpc.Req, p.transform.position);
        }

        private static bool CanAsk(Player p)
        {
            if (p == null || p.IsDead() || p.InInterior() || p.IsTeleporting()) return false;
            Vector3 pos = p.transform.position;
            if (!DvergrUtil.InMist(pos)) return false;
            if (DvergrWanted.Stars > 0) return false;                                   // 手配中はドヴェルグに頼られない
            if (DvergrWard.Nearest(pos, 120f) != null) return false;                    // 拠点の近くは拠点防衛の持ち場
            if (EffectArea.IsPointInsideArea(pos, EffectArea.Type.PlayerBase, 30f) != null) return false;   // 自分たちの拠点では起こさない
            return true;
        }

        // ── 始まり（湧かせるゲーム）──

        public static void RPC_Start(long sender, int id, Vector3 askedAt)
        {
            Player p = Player.m_localPlayer;
            // 受けられない（二重・死んでいる）なら何も返さない。サーバーの「進行中」は制限時間＋2分で自然に空く。
            if (p == null || p.IsDead() || _run != null || ZNetScene.instance == null) return;

            Vector3 center;
            if (!FindSpot(p, out center))
            {
                MistSkirmishConfig.Verbose($"#{id} 出す場所が見つからなかった");
                Report(new MistSkirmishResult { Id = id, Outcome = MistSkirmishResult.NoSpot, Pos = p.transform.position });
                return;
            }

            var r = new Run { Id = id, Center = center, EndAt = Time.time + MistSkirmishConfig.TimeoutSec };
            Spawn(r, p);
            if (r.Dvergr.Count == 0 || r.Seekers.Count == 0)
            {
                foreach (Character c in r.Dvergr) Despawn(c);
                foreach (Character c in r.Seekers) Despawn(c);
                Report(new MistSkirmishResult { Id = id, Outcome = MistSkirmishResult.NoSpot, Pos = center });
                return;
            }
            _run = r;
            MistSkirmishConfig.Verbose($"#{id} 始まり: ドヴェルグ {r.Dvergr.Count}・シーカー {r.Seekers.Count}・{Utils.DistanceXZ(p.transform.position, center):0}m 先");
            ZRoutedRpc.instance?.InvokeRoutedRPC(ZRoutedRpc.Everybody, MistSkirmishRpc.Begin, id, center);
        }

        /// <summary>霧の向こう（Distance の距離）で、水・岩・崖・他人の目の前・拠点を避けた地点。</summary>
        private static bool FindSpot(Player p, out Vector3 spot)
        {
            spot = Vector3.zero;
            ZoneSystem zs = ZoneSystem.instance;
            if (zs == null) return false;
            float[] d = DvergrConfig.Floats(ServerConfig.GetString("mlSkDist", MistSkirmishConfig.Distance.Value), new[] { 45f, 70f });
            float min = Mathf.Max(20f, d[0]);
            float max = Mathf.Max(min, d.Length > 1 ? d[1] : min + 20f);
            Vector3 from = p.transform.position;
            for (int i = 0; i < 16; i++)
            {
                Vector3 dir = Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f) * Vector3.forward;
                Vector3 c = from + dir * UnityEngine.Random.Range(min, max);
                if (!DvergrUtil.InMist(c)) continue;
                float ground;
                if (!zs.GetGroundHeight(c, out ground)) continue;
                if (ground < zs.m_waterLevel + 1f) continue;                    // 水の中に出さない
                if (Mathf.Abs(ground - from.y) > 20f) continue;                 // 崖の上・谷底に出さない
                if (zs.GetSolidHeight(c) - ground > 1.5f) continue;             // 岩・骨・木の中に埋めない（上に物がある）
                c.y = ground + 0.3f;
                if (Character.InInterior(c)) continue;
                if (Player.IsPlayerInRange(c, 30f)) continue;                   // 誰かの目の前に湧かせない
                if (DvergrWard.Nearest(c, 80f) != null) continue;               // 拠点のそばは拠点防衛の持ち場
                if (EffectArea.IsPointInsideArea(c, EffectArea.Type.PlayerBase, 20f) != null) continue;
                spot = c;
                return true;
            }
            return false;
        }

        private static int CountPlayersNear(Vector3 pos, float radius)
        {
            int n = 0;
            foreach (Player q in Player.GetAllPlayers())
                if (q != null && !q.IsDead() && Utils.DistanceXZ(q.transform.position, pos) <= radius) n++;
            return Mathf.Max(1, n);
        }

        private static string[] Names(string raw)
        {
            var list = new List<string>();
            foreach (string s in (raw ?? "").Split(','))
                if (s.Trim().Length > 0) list.Add(s.Trim());
            return list.ToArray();
        }

        private static void Spawn(Run r, Player p)
        {
            Vector3 away = r.Center - p.transform.position;
            away.y = 0f;
            if (away.sqrMagnitude < 0.01f) away = Vector3.forward;
            away.Normalize();
            long me = ZDOMan.GetSessionID();
            float expire = (float)(Now + MistSkirmishConfig.ExpireSec);

            // ドヴェルグ: 中心の周り 3m。プレイヤーの側に並ぶ（駆けつけると背中から加勢する形になる）。
            string[] dv = Names(ServerConfig.GetString("mlSkDvP", MistSkirmishConfig.DvergrPrefabs.Value));
            int dvN = Mathf.Clamp(ServerConfig.GetInt("mlSkDvN", MistSkirmishConfig.DvergrCount.Value), 1, 6);
            for (int i = 0; i < dvN && dv.Length > 0; i++)
            {
                string name = i == 0 || dv.Length == 1 ? dv[0] : dv[UnityEngine.Random.Range(1, dv.Length)];
                Vector2 o = UnityEngine.Random.insideUnitCircle * 3f;
                Vector3 pos = DvergrUtil.Ground(r.Center + new Vector3(o.x, 0f, o.y));
                Character c = SpawnOne(name, pos, Quaternion.LookRotation(away), r.Id, RoleDvergr, me, expire);
                if (c == null) continue;
                r.Dvergr.Add(c);
                if (r.Leader == null) r.Leader = c;
            }

            // シーカー: 中心からプレイヤーと反対側へ 9〜13m（±50°）。
            string[] sk = Names(ServerConfig.GetString("mlSkSkP", MistSkirmishConfig.SeekerPrefabs.Value));
            int players = CountPlayersNear(p.transform.position, 80f);
            int skN = ServerConfig.GetInt("mlSkSkB", MistSkirmishConfig.SeekerBase.Value)
                      + ServerConfig.GetInt("mlSkSkPP", MistSkirmishConfig.SeekerPerPlayer.Value) * (players - 1);
            skN = Mathf.Clamp(skN, 1, Mathf.Clamp(ServerConfig.GetInt("mlSkSkMax", MistSkirmishConfig.SeekerMax.Value), 1, 16));
            for (int i = 0; i < skN && sk.Length > 0; i++)
            {
                Vector3 side = Quaternion.Euler(0f, UnityEngine.Random.Range(-50f, 50f), 0f) * away;
                Vector3 pos = DvergrUtil.Ground(r.Center + side * UnityEngine.Random.Range(9f, 13f));
                Character c = SpawnOne(sk[i % sk.Length], pos, Quaternion.LookRotation(-side), r.Id, RoleSeeker, me, expire);
                if (c != null) r.Seekers.Add(c);
            }

            // 狙いを向け合わせる（まだ自分が持ち主のうちに。あとは AI が近い敵を選び直す）。
            foreach (Character s in r.Seekers) Aim(s, Pick(r.Dvergr));
            foreach (Character d in r.Dvergr) Aim(d, Pick(r.Seekers));
            if (r.Leader != null) DvergrUtil.Say(r.Leader, "シーカーどもめ、霧の中から……！　誰か、手を貸してくれ！");
        }

        private static Character SpawnOne(string name, Vector3 pos, Quaternion rot, int run, int role, long me, float expire)
        {
            GameObject prefab = ZNetScene.instance.GetPrefab(name);
            if (prefab == null)
            {
                FirstN.Log("MistSkirmish.prefab." + name, 1, $"{Tag} prefab が無い: {name}");
                return null;
            }
            GameObject go = UnityEngine.Object.Instantiate(prefab, pos, rot);
            Character c = go.GetComponent<Character>();
            if (c == null)
            {
                ZNetScene.instance.Destroy(go);
                return null;
            }
            ZDO z = DvergrUtil.Zdo(c);
            if (z != null)
            {
                z.Set(ZRun, run);
                z.Set(ZRole, role);
                z.Set(ZPeer, me);
                z.Set(ZExpire, expire);
            }
            // 星は 40_CreatureLevels の表で抽選させる（まだ level の無い個体への最初の SetLevel を、あちらの Prefix が振り直す）。
            c.SetLevel(1);
            c.GetBaseAI()?.Alert();
            return c;
        }

        private static Character Pick(List<Character> list)
        {
            Character best = null;
            int seen = 0;
            foreach (Character c in list)
            {
                if (!Alive(c)) continue;
                seen++;
                if (UnityEngine.Random.Range(0, seen) == 0) best = c;
            }
            return best;
        }

        private static void Aim(Character c, Character target)
        {
            if (!Alive(c) || !Alive(target)) return;
            MonsterAI ai = c.GetComponent<MonsterAI>();
            ZNetView nv = c.GetComponent<ZNetView>();
            if (ai == null || nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            Target(ai) = target;
            ai.Alert();
        }

        private static bool Alive(Character c) => c != null && !c.IsDead() && c.GetHealth() > 0f;

        private static void Despawn(Character c)
        {
            if (c == null || ZNetScene.instance == null) return;
            ZNetView nv = c.GetComponent<ZNetView>();
            if (nv != null && nv.IsValid() && nv.IsOwner()) ZNetScene.instance.Destroy(c.gameObject);
        }

        // ── 見届け（湧かせたゲームだけ・毎秒）──

        private static void Tick(Player p)
        {
            Run r = _run;
            // 🔴 120m より離れると、見届けるゲームから個体が消えて「全員倒れた」と見誤るので、そこでやめる。
            if (p == null || p.IsDead() || Utils.DistanceXZ(p.transform.position, r.Center) > 120f)
            {
                Finish(MistSkirmishResult.Abandoned, null);
                return;
            }
            Character survivor = null;
            int dv = 0, sk = 0;
            foreach (Character c in r.Dvergr)
            {
                if (!Alive(c)) continue;
                dv++;
                if (survivor == null) survivor = c;
            }
            foreach (Character c in r.Seekers)
            {
                if (!Alive(c)) continue;
                sk++;
                MonsterAI ai = c.GetComponent<MonsterAI>();
                if (ai != null && ai.GetTargetCreature() == null) Aim(c, Pick(r.Dvergr));
            }
            if (dv == 0) { Finish(MistSkirmishResult.Lost, null); return; }
            if (sk == 0) { Finish(MistSkirmishResult.Won, survivor); return; }
            if (Time.time >= r.EndAt) Finish(MistSkirmishResult.Abandoned, null);
        }

        private static void Finish(int outcome, Character survivor)
        {
            Run r = _run;
            _run = null;
            if (r == null) return;
            var res = new MistSkirmishResult { Id = r.Id, Outcome = outcome, Pos = r.Center };
            res.Helpers.AddRange(r.Helpers);
            res.Names.AddRange(r.Names);
            if (outcome == MistSkirmishResult.Won)
            {
                Character speaker = Alive(r.Leader) ? r.Leader : survivor;
                if (res.Helpers.Count > 0)
                {
                    DvergrUtil.Say(speaker, "助かった、よそ者。これは礼だ、受け取ってくれ。");
                    if (speaker != null) DropGifts(speaker.transform.position);
                }
                else
                {
                    DvergrUtil.Say(speaker, "……ふん、片付いたか。");
                }
            }
            Report(res);
        }

        private static void Report(MistSkirmishResult res)
        {
            ZRoutedRpc.instance?.InvokeRoutedRPC(MistSkirmishRpc.End, res.Write());
        }

        /// <summary>礼の品を足元に置く（プレイヤーが拾う。誰が拾ってもよい）。</summary>
        private static void DropGifts(Vector3 pos)
        {
            if (ObjectDB.instance == null) return;
            foreach (string raw in ServerConfig.GetString("mlSkGift", MistSkirmishConfig.Gifts.Value).Split(','))
            {
                string[] a = raw.Trim().Split(':');
                if (a.Length < 3) continue;
                int n;
                float chance;
                if (!int.TryParse(a[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out n)
                    || !float.TryParse(a[2], NumberStyles.Float, CultureInfo.InvariantCulture, out chance)) continue;
                if (n <= 0 || UnityEngine.Random.value > chance) continue;
                GameObject prefab = ObjectDB.instance.GetItemPrefab(a[0].Trim());
                ItemDrop d = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
                if (d == null)
                {
                    FirstN.Log("MistSkirmish.gift." + a[0], 1, $"{Tag} 礼の品の prefab が無い: {a[0]}");
                    continue;
                }
                int max = Mathf.Max(1, d.m_itemData.m_shared.m_maxStackSize);
                while (n > 0)
                {
                    int k = Mathf.Min(max, n);
                    ItemDrop.ItemData data = d.m_itemData.Clone();
                    data.m_dropPrefab = prefab;
                    ItemDrop.DropItem(data, k, pos + Vector3.up + UnityEngine.Random.insideUnitSphere * 0.5f, Quaternion.identity);
                    n -= k;
                }
            }
        }

        // ── 加勢（シーカーの持ち主のゲーム → 見届けるゲーム）──

        /// <summary>
        /// 小競り合いの個体が殴られた（殴られた側の持ち主のゲームで、RPC_Damage の前に呼ばれる）。
        /// ドヴェルグなら当たりを消し、シーカーなら「誰が加勢したか」を見届けるゲームへ送る。
        /// </summary>
        public static void OnDamage(Character victim, HitData hit)
        {
            ZNetView nv = victim.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            ZDO z = nv.GetZDO();
            int role = z.GetInt(ZRole, 0);
            if (role == 0) return;
            Player p = hit.GetAttacker() as Player;
            if (p == null) return;

            if (role == RoleDvergr)
            {
                // 🔴 プレイヤーの攻撃を当てない（杖の範囲攻撃・弓の流れ弾で手配が付かないように）。罪の側は DvergrWanted が見て外す。
                hit.m_damage = new HitData.DamageTypes();
                hit.m_pushForce = 0f;
                hit.m_staggerMultiplier = 0f;
                hit.m_statusEffectHash = 0;
                return;
            }

            int run = z.GetInt(ZRun, 0);
            if (role != RoleSeeker || run == 0) return;
            long pid = p.GetPlayerID();
            if (!_helpSent.Add(run.ToString(CultureInfo.InvariantCulture) + ":" + pid.ToString(CultureInfo.InvariantCulture))) return;
            long watcher = z.GetLong(ZPeer, 0L);
            if (watcher == 0L || watcher == ZDOMan.GetSessionID())
                RPC_Help(0L, run, pid, p.GetPlayerName());
            else
                ZRoutedRpc.instance?.InvokeRoutedRPC(watcher, MistSkirmishRpc.Help, run, pid, p.GetPlayerName());
        }

        public static void RPC_Help(long sender, int id, long pid, string name)
        {
            Run r = _run;
            if (r == null || r.Id != id || pid == 0L || r.Helpers.Contains(pid)) return;
            r.Helpers.Add(pid);
            r.Names.Add(string.IsNullOrEmpty(name) ? "?" : name);
            MistSkirmishConfig.Verbose($"#{id} 加勢: {name}");
        }

        // ── 全員の画面 ──

        public static void RPC_Begin(long sender, int id, Vector3 center)
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            float dist = Utils.DistanceXZ(p.transform.position, center);
            if (dist > 150f) return;
            int rounded = Mathf.Max(5, Mathf.RoundToInt(dist / 5f) * 5);
            DvergrUtil.Msg($"霧の向こうで戦いの音がする（{Bearing(p.transform.position, center)}・約{rounded}m）");
            if (MistSkirmishConfig.MapPin == null || !MistSkirmishConfig.MapPin.Value || Minimap.instance == null || _pins.ContainsKey(id)) return;
            Minimap.PinData pin = Minimap.instance.AddPin(center, Minimap.PinType.RandomEvent, "霧の中の戦い", false, false, 0L);
            if (pin == null) return;
            pin.m_animate = true;
            _pins[id] = new KeyValuePair<float, Minimap.PinData>(Time.time + MistSkirmishConfig.TimeoutSec + 60f, pin);
        }

        public static void RPC_Result(long sender, ZPackage pkg)
        {
            MistSkirmishResult r = MistSkirmishResult.Read(pkg);
            if (r == null) return;
            RemovePin(r.Id);
            Player p = Player.m_localPlayer;
            if (p == null) return;
            long me = p.GetPlayerID();
            bool helped = r.Helpers.Contains(me);
            bool near = Utils.DistanceXZ(p.transform.position, r.Pos) <= 150f;
            switch (r.Outcome)
            {
                case MistSkirmishResult.Won:
                    if (helped)
                    {
                        int coins = ServerConfig.GetInt("mlSkCoin", MistSkirmishConfig.CoinReward.Value);
                        DvergrUtil.GiveCoins(p, coins);
                        DvergrUtil.Msg($"霧の中でドヴェルグに加勢した（+{coins} コイン）", MessageHud.MessageType.TopLeft);
                    }
                    else if (near)
                    {
                        DvergrUtil.Msg("ドヴェルグたちは自力で霧の中の戦いを切り抜けた", MessageHud.MessageType.TopLeft);
                    }
                    break;
                case MistSkirmishResult.Lost:
                    if (helped || near) DvergrUtil.Msg("ドヴェルグたちは霧に呑まれた", MessageHud.MessageType.TopLeft);
                    break;
            }
        }

        private static string Bearing(Vector3 from, Vector3 to)
        {
            // 0° が北（+z）。8方位。
            float ang = Mathf.Atan2(to.x - from.x, to.z - from.z) * Mathf.Rad2Deg;
            if (ang < 0f) ang += 360f;
            string[] names = { "北", "北東", "東", "南東", "南", "南西", "西", "北西" };
            return names[Mathf.RoundToInt(ang / 45f) % 8];
        }

        private static void RemovePin(int id)
        {
            KeyValuePair<float, Minimap.PinData> e;
            if (!_pins.TryGetValue(id, out e)) return;
            _pins.Remove(id);
            if (Minimap.instance != null && e.Value != null) Minimap.instance.RemovePin(e.Value);
        }

        private static readonly List<int> _expiredPins = new List<int>();

        private static void SweepPins()
        {
            if (_pins.Count == 0) return;
            _expiredPins.Clear();
            foreach (var kv in _pins)
                if (Time.time >= kv.Value.Key) _expiredPins.Add(kv.Key);
            foreach (int id in _expiredPins) RemovePin(id);
        }

        /// <summary>
        /// 期限を過ぎた小競り合いの個体を消す（持ち主のゲームだけ・近く(40m)にプレイヤーがいないときだけ）。
        /// 見届けをやめた・抜けた・決着の後に残ったものを、世界に溜めない。
        /// </summary>
        private static void SweepExpired()
        {
            if (ZNet.instance == null || ZNetScene.instance == null) return;
            double now = Now;
            List<Character> all = Character.GetAllCharacters();
            for (int i = all.Count - 1; i >= 0; i--)
            {
                Character c = all[i];
                if (c == null || c.IsPlayer() || c.IsDead()) continue;
                ZNetView nv = c.GetComponent<ZNetView>();
                if (nv == null || !nv.IsValid() || !nv.IsOwner()) continue;
                ZDO z = nv.GetZDO();
                if (z.GetInt(ZRole, 0) == 0) continue;
                float exp = z.GetFloat(ZExpire, 0f);
                if (exp <= 0f || now < exp) continue;
                if (_run != null && (_run.Dvergr.Contains(c) || _run.Seekers.Contains(c))) continue;   // まだ見届けている
                if (Player.IsPlayerInRange(c.transform.position, 40f)) continue;
                MistSkirmishConfig.Verbose($"期限切れで消した: {Utils.GetPrefabName(c.gameObject)}");
                ZNetScene.instance.Destroy(c.gameObject);
            }
        }
    }

    /// <summary>RPC の名前と登録。`Game.Start` で毎回登録し直す（ZRoutedRpc はワールドに入るたびに作り直される）。</summary>
    internal static class MistSkirmishRpc
    {
        public const string Req = "EvMs_Req";
        public const string Start = "EvMs_Start";
        public const string Begin = "EvMs_Begin";
        public const string Help = "EvMs_Help";
        public const string End = "EvMs_End";
        public const string Result = "EvMs_Result";

        public static void Register()
        {
            ZRoutedRpc r = ZRoutedRpc.instance;
            if (r == null) return;
            r.Register<Vector3>(Req, MistSkirmishServer.RPC_Req);
            r.Register<int, Vector3>(Start, MistSkirmish.RPC_Start);
            r.Register<int, Vector3>(Begin, MistSkirmish.RPC_Begin);
            r.Register<int, long, string>(Help, MistSkirmish.RPC_Help);
            r.Register<ZPackage>(End, MistSkirmishServer.RPC_End);
            r.Register<ZPackage>(Result, MistSkirmish.RPC_Result);
        }
    }

    /// <summary>毎秒の見回り役。`Game` のオブジェクトに付く（サーバーにもクライアントにも居る）。</summary>
    internal sealed class MistSkirmishRunner : MonoBehaviour
    {
        private float _local;

        private void Update()
        {
            if (!MistSkirmishConfig.On) return;
            _local += Time.deltaTime;
            if (_local < 1f) return;
            float step = _local;
            _local = 0f;
            try
            {
                Player p = Player.m_localPlayer;
                if (p == null) return;
                MistSkirmish.LocalTick(p, step);
            }
            catch (Exception e)
            {
                FirstN.Log("MistSkirmish.tick", 5, $"{MistSkirmish.Tag} 見回りで例外: {e}");
            }
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    public static class Game_Start_MistSkirmish
    {
        private static void Postfix(Game __instance)
        {
            try
            {
                MistSkirmish.ResetSession();
                MistSkirmishServer.Reset();
                MistSkirmishRpc.Register();
                if (__instance.GetComponent<MistSkirmishRunner>() == null)
                    __instance.gameObject.AddComponent<MistSkirmishRunner>();
                // 複製で確かめる目印（サーバーの値が届く前なので、ここに出るのは手元の値）
                Plugin.Log.LogInfo($"{MistSkirmish.Tag} ready on={(MistSkirmishConfig.On ? 1 : 0)} " +
                                   $"間隔{ServerConfig.Num(MistSkirmishConfig.AskInterval)}秒・確率{ServerConfig.Num(MistSkirmishConfig.ChanceValue)}・" +
                                   $"冷却{ServerConfig.Num(MistSkirmishConfig.CooldownSec / 60f)}分・制限{ServerConfig.Num(MistSkirmishConfig.TimeoutSec / 60f)}分");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"{MistSkirmish.Tag} 初期化に失敗: {e}");
            }
        }
    }

    /// <summary>
    /// 小競り合いの個体への被害（殴られた側の持ち主のゲームで走る）。
    /// 🔴 ほかの Prefix より先に当たりを消す（あとの Prefix・Postfix は 0 の被害を見る）。
    /// </summary>
    [HarmonyPatch(typeof(Character), "RPC_Damage", new[] { typeof(long), typeof(HitData) })]
    public static class Character_RPC_Damage_MistSkirmish
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Character __instance, HitData hit)
        {
            if (__instance == null || hit == null || !MistSkirmishConfig.On) return;
            try { MistSkirmish.OnDamage(__instance, hit); }
            catch (Exception e) { FirstN.Log("MistSkirmish.damage", 3, $"{MistSkirmish.Tag} 被害の処理で例外: {e.Message}"); }
        }
    }
}
