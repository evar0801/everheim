using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 97_ModerRaid — モデル（`Dragon`）の出現を Everheim 独自の襲撃イベントにする（[V-283]・`docs/design/moder_raid.md` §3・§4）。
    ///
    /// 段（ZDO の印 `everheim_moder_raid` の値）:
    ///   1 = 襲撃（飛んだまま・空中のブレス `dragon_spit_shotgun` を2倍の頻度）
    ///   2 = ボス戦（時間内に HP を 5% 削られたら。バニラの AI に戻す）
    ///   3 = 去る（時間切れ・全員が死ぬか離れた。数秒後に消える）
    ///   印なし = 祭壇で召喚した個体。ApplyToSummoned のとき段2と同じに扱う（回復・去る・湧き止め）。
    ///
    /// 誰が何をするか:
    ///   サーバー   … 抽選（各プレイヤーが自分の ZDO に書いた重みを読む）・襲撃イベント（HUD・文言・BGM）の開始と終了
    ///   狙われた人 … モデルを1体出して ZDO に印を立てる（RPC で頼まれる。SpawnSystem と同じく出した人が持ち主になる）
    ///   モデルの持ち主 … 段の移り変わり（5% の関門・時間切れ・去る）
    ///   ゾーンの持ち主 … 半径内の湧きを止める（`SpawnSystem.UpdateSpawnList` の前置き）
    ///   倒れた本人 … 近くの段2のモデルを最大 HP の 10% 回復させる（`Character.Heal` が持ち主へ RPC で届ける）
    /// HP は書かない（95_BossHealth が prefab に掛ける）。
    /// </summary>
    internal static class ModerRaidConfig
    {
        public const string Section = "97_ModerRaid";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> IntervalMinutes;
        public static ConfigEntry<float> Chance;
        public static ConfigEntry<float> EggBonus;
        public static ConfigEntry<string> RequiredGlobalKey;
        public static ConfigEntry<float> DurationSeconds;
        public static ConfigEntry<float> Radius;
        public static ConfigEntry<float> Gate;
        public static ConfigEntry<float> HealPerDeath;
        public static ConfigEntry<float> AirAttackRate;
        public static ConfigEntry<float> AirAimTurn;
        public static ConfigEntry<float> AirBulletMultiplier;
        public static ConfigEntry<float> AirMinGap;
        public static ConfigEntry<float> AirStandoff;
        public static ConfigEntry<float> AirMinHeight;
        public static ConfigEntry<float> LeaveGraceSeconds;
        public static ConfigEntry<bool> ApplyToSummoned;
        public static ConfigEntry<float> SpawnDistance;
        public static ConfigEntry<float> SpawnHeight;
        public static ConfigEntry<bool> SelfTest;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true でモデルを襲撃イベントとして出す（[V-283]）。false で抽選を止め、印の付いた個体もバニラの動きに戻す。");
            IntervalMinutes = config.Bind(Section, "IntervalMinutes", 20f,
                new ConfigDescription("サーバーが抽選する間隔（分）。", new AcceptableValueRange<float>(1f, 600f)));
            // 2026-12-05 友人「モデルの襲来頻度が多すぎる」→ 0.3 の半分。前のキー Chance は友人とサーバーの cfg に 0.3 で保存されていて
            //   既定を変えても効かないので、新しいキー Chance2 にした（前の Chance はもう読まない）。
            Chance = config.Bind(Section, "Chance2", ModerRaidRules.DefaultChance,
                new ConfigDescription("1回の抽選で襲撃が起きる確率（0〜1）。候補のいちばん大きい重みを掛ける（卵を持つ人がいると上がる）。前のキー Chance（0.3）は読まない。",
                    new AcceptableValueRange<float>(0f, 1f)));
            EggBonus = config.Bind(Section, "EggBonus", 1f,
                new ConfigDescription("ドラゴンの卵1個あたりの重みの上乗せ。重み = 1 + EggBonus × 卵の数（既定 1 で、卵1個なら ×2）。",
                    new AcceptableValueRange<float>(0f, 10f)));
            RequiredGlobalKey = config.Bind(Section, "RequiredGlobalKey", "defeated_bonemass",
                "このワールドの鍵が立つまで襲撃しない（既定はボーンマス討伐＝山へ行く段階）。空にすると鍵を見ない。");
            DurationSeconds = config.Bind(Section, "DurationSeconds", 300f,
                new ConfigDescription("襲撃の長さ（秒）。この間に HP を Gate だけ削れなければ飛び去る。" +
                                      "既定 300 は「山の最強の弓（ドラウグルの牙 最大強化＋黒曜石の矢・1秒に1射と置いた）1人で 5% を削る時間の 1.5 倍」（moder_raid.md §7）。",
                    new AcceptableValueRange<float>(30f, 3600f)));
            Radius = config.Bind(Section, "Radius", 100f,
                new ConfigDescription("半径 R（m）。湧きを止める範囲・去る距離・回復が届く範囲・襲撃の HUD が出る範囲を兼ねる。",
                    new AcceptableValueRange<float>(30f, 300f)));
            Gate = config.Bind(Section, "Gate", 0.05f,
                new ConfigDescription("襲撃の間に削るとボス戦に移る、最大 HP に対する割合。", new AcceptableValueRange<float>(0.001f, 0.9f)));
            HealPerDeath = config.Bind(Section, "HealPerDeath", 0.1f,
                new ConfigDescription("ボス戦の間にプレイヤーが1人倒れるたびに回復する、最大 HP に対する割合（上限なし＝作者決裁）。",
                    new AcceptableValueRange<float>(0f, 1f)));
            AirAttackRate = config.Bind(Section, "AirAttackRate", 2f,
                new ConfigDescription("襲撃の間、空中のブレス（dragon_spit_shotgun・バニラは8秒おき）の待ち時間を 1/倍率 にする。襲撃の個体だけに効く。🔴 2026-10-22 の戦わせる検査では、撃つ間隔は倍率に関係なく約8秒だった（撃つ動き 3.3秒＋通り過ぎて回り直す時間で決まり、待ち時間は毎回もう明けている）。",
                    new AcceptableValueRange<float>(1f, 8f)));
            AirAimTurn = config.Bind(Section, "AirAimTurn", 360f,
                new ConfigDescription("段1（襲撃の空）の間、空中で撃てる状態のとき、相手へ向き直る速さ（度/秒・0 で無効）。" +
                                      "撃つ間隔は待ち時間ではなく「通り過ぎて回り直す時間」で約8秒に決まっていたので、向き直らせて詰める（2026-10-22・作者「4秒かつ、弾の量も増やそう」）。" +
                                      "AirStandoff・AirMinHeight と組で使う（向き直らせるだけだと相手の真上に居座って当たらない）。AirMinGap 0.4 と組で約4.1秒おき（2026-10-29 の検査）。",
                    new AcceptableValueRange<float>(0f, 1440f)));
            AirMinGap = config.Bind(Section, "AirMinGap", 0.4f,
                new ConfigDescription("段1の間の、技と技の最短の間（秒・個体ごとの MonsterAI.m_minAttackInterval。バニラは 2）。撃つ動きが約3.6秒あるので、0.4 で約4秒おきになる。",
                    new AcceptableValueRange<float>(0f, 2f)));
            AirStandoff = config.Bind(Section, "AirStandoff", 12f,
                new ConfigDescription("段1の間、AirAimTurn で向き直らせているとき、相手から水平にこの距離（m）より近いと、相手を向いたまま外へ下がる（0 で下がらない）。" +
                                      "飛ぶ動きは正面へ進む作りなので、向き直らせるだけだと相手の真上まで寄り、弾が足元を抜けて当たらなかった（2026-10-22 の検査 E）。",
                    new AcceptableValueRange<float>(0f, 40f)));
            AirMinHeight = config.Bind(Section, "AirMinHeight", 10f,
                new ConfigDescription("段1の間、AirAimTurn で向き直らせているとき、相手よりこの高さ（m）より低いと上がる（0 で上がらない）。" +
                                      "止まって向き直る間はバニラが高さを直さず、撃つ動きのたびに少しずつ下がって床に触れ、飛び直す間 撃てなかった（2026-10-29 の検査 F1・24秒の空き）。",
                    new AcceptableValueRange<float>(0f, 40f)));
            AirBulletMultiplier = config.Bind(Section, "AirBulletMultiplier", 2f,
                new ConfigDescription("段1の空中のブレス1回の弾の数の倍率（襲撃の個体だけ・1回ごとの写しの Attack に掛けるので、ほかのモデルには効かない）。",
                    new AcceptableValueRange<float>(1f, 4f)));
            LeaveGraceSeconds = config.Bind(Section, "LeaveGraceSeconds", 6f,
                new ConfigDescription("半径の中に生きているプレイヤーが0人のまま、この秒数たつと飛び去る。", new AcceptableValueRange<float>(1f, 120f)));
            ApplyToSummoned = config.Bind(Section, "ApplyToSummoned", true,
                "true で祭壇で召喚したモデルにも、回復・去る・湧き止めを効かせる（段2と同じ・[V-283] の決裁）。全員が離れると飛び去り、卵は戻らない。");
            SpawnDistance = config.Bind(Section, "SpawnDistance", 60f,
                new ConfigDescription("狙われた人から水平に何 m 離れた上空に出すか。", new AcceptableValueRange<float>(10f, 150f)));
            SpawnHeight = config.Bind(Section, "SpawnHeight", 35f,
                new ConfigDescription("出す高さ（地面か狙われた人の高い方から何 m 上か）。", new AcceptableValueRange<float>(5f, 100f)));
            SelfTest = config.Bind(Section, "RaidSelfTest", false,
                "検証用（🔴 名前を SelfTest にしない: verify_boot.ps1 が `SelfTest = ` の行を全部 false に書き換える）。true にすると専用サーバーが起動後に1回、人のいない場所で襲撃を起こし、段1→段2→回復→去る をログに出す（複製だけで使う）。");

            ServerConfig.Register("mrOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("mrInt", () => ServerConfig.Num(IntervalMinutes.Value));
            ServerConfig.Register("mrChance", () => ServerConfig.Num(Chance.Value));
            ServerConfig.Register("mrEgg", () => ServerConfig.Num(EggBonus.Value));
            ServerConfig.Register("mrDur", () => ServerConfig.Num(DurationSeconds.Value));
            ServerConfig.Register("mrR", () => ServerConfig.Num(Radius.Value));
            ServerConfig.Register("mrGate", () => ServerConfig.Num(Gate.Value));
            ServerConfig.Register("mrHeal", () => ServerConfig.Num(HealPerDeath.Value));
            ServerConfig.Register("mrRate", () => ServerConfig.Num(AirAttackRate.Value));
            // 🔴 鍵は mrAim ではなく mrAim2（2026-10-29）。10-22 の dll（本番に置いた 7ffb9fee…・友人の一式）は向き直りだけで下がらないので、
            //   サーバーから 360 を受け取って持ち主になると、相手の真上に居座って当たらない（検査 E・0/23）。古い dll はこの鍵を読まず、自分の cfg（既定 0）で飛ぶ。
            ServerConfig.Register("mrAim2", () => ServerConfig.Num(AirAimTurn.Value));
            ServerConfig.Register("mrBullet", () => ServerConfig.Num(AirBulletMultiplier.Value));
            ServerConfig.Register("mrGap", () => ServerConfig.Num(AirMinGap.Value));
            ServerConfig.Register("mrStand", () => ServerConfig.Num(AirStandoff.Value));
            ServerConfig.Register("mrMinUp", () => ServerConfig.Num(AirMinHeight.Value));
            ServerConfig.Register("mrGrace", () => ServerConfig.Num(LeaveGraceSeconds.Value));
            ServerConfig.Register("mrSum", () => ApplyToSummoned.Value ? "1" : "0");

            Plugin.Log.LogInfo($"[ModerRaid] ready enabled={(Enabled.Value ? 1 : 0)} interval={ServerConfig.Num(IntervalMinutes.Value)}min" +
                               $" chance={ServerConfig.Num(Chance.Value)} duration={ServerConfig.Num(DurationSeconds.Value)}s R={ServerConfig.Num(Radius.Value)}" +
                               $" gate={ServerConfig.Num(Gate.Value)} heal={ServerConfig.Num(HealPerDeath.Value)} rate=x{ServerConfig.Num(AirAttackRate.Value)}" +
                               $" aim={ServerConfig.Num(AirAimTurn.Value)} gap={ServerConfig.Num(AirMinGap.Value)} stand={ServerConfig.Num(AirStandoff.Value)}m up={ServerConfig.Num(AirMinHeight.Value)}m bullets=x{ServerConfig.Num(AirBulletMultiplier.Value)}" +
                               $" key={RequiredGlobalKey.Value} selftest={(SelfTest.Value ? 1 : 0)}");
        }

        public static bool IsOn() => Enabled != null && ServerConfig.GetInt("mrOn", Enabled.Value ? 1 : 0) == 1;
        public static float R => ServerConfig.GetFloat("mrR", Radius.Value);
        public static float Duration => ServerConfig.GetFloat("mrDur", DurationSeconds.Value);
        public static float GateValue => ServerConfig.GetFloat("mrGate", Gate.Value);
        public static float Heal => ServerConfig.GetFloat("mrHeal", HealPerDeath.Value);
        public static float Rate => ServerConfig.GetFloat("mrRate", AirAttackRate.Value);
        public static float Aim => ServerConfig.GetFloat("mrAim2", AirAimTurn.Value);
        public static float Bullet => ServerConfig.GetFloat("mrBullet", AirBulletMultiplier.Value);
        public static float Gap => ServerConfig.GetFloat("mrGap", AirMinGap.Value);
        public static float Standoff => ServerConfig.GetFloat("mrStand", AirStandoff.Value);
        public static float MinHeight => ServerConfig.GetFloat("mrMinUp", AirMinHeight.Value);
        public static float Grace => ServerConfig.GetFloat("mrGrace", LeaveGraceSeconds.Value);
        public static float Egg => ServerConfig.GetFloat("mrEgg", EggBonus.Value);
        public static bool Summoned => ServerConfig.GetInt("mrSum", ApplyToSummoned.Value ? 1 : 0) == 1;
    }

    /// <summary>
    /// 襲撃の判断（Unity の物に触らない・ロジックテスト tools/offline_check/PatchAll/Checks/ModerRaidRuleCheck.cs）。2026-12-05。
    /// 友人「ボス戦中にモデルが襲来する」「モデルの襲来頻度が多すぎる」
    /// </summary>
    internal static class ModerRaidRules
    {
        /// <summary>1回の抽選の確率の既定。前の 0.3 の半分（推奨で進めた）。</summary>
        internal const float DefaultChance = 0.15f;

        /// <summary>
        /// player の近く（radius の球の中）に、戦っているボスがいるか。raidStage が 0 以外のボス（襲撃のモデル自身）は数えない。
        /// 高さも距離に入れる（女王のような、空の上に置かれるダンジョンの中のボスは、地上の人の近くに数えない）。
        /// </summary>
        internal static bool BossFightNear(Vector3 player, IList<Vector3> bosses, IList<int> raidStage, float radius)
        {
            if (bosses == null) return false;
            float r2 = radius * radius;
            for (int i = 0; i < bosses.Count; i++)
            {
                if (raidStage != null && i < raidStage.Count && raidStage[i] != 0) continue;
                Vector3 d = bosses[i] - player;
                if (d.x * d.x + d.y * d.y + d.z * d.z <= r2) return true;
            }
            return false;
        }
    }

    internal static class ModerRaid
    {
        public const string Tag = "[ModerRaid] ";
        public const string ModerPrefab = "Dragon";
        public const string EggPrefab = "DragonEgg";
        public const string EventName = "everheim_moder_raid";

        public const int StageNone = 0, StageRaid = 1, StageBoss = 2, StageLeaving = 3;

        public static readonly int KeyStage = "everheim_moder_raid".GetStableHashCode();
        public static readonly int KeyUntil = "everheim_moder_raid_until".GetStableHashCode();
        public static readonly int KeyLeaveAt = "everheim_moder_raid_leave".GetStableHashCode();
        public static readonly int KeyNoticed = "everheim_moder_summon_noticed".GetStableHashCode();
        /// <summary>各プレイヤーが自分の ZDO に書く、抽選の重み（0 = 候補にならない）。</summary>
        public static readonly int KeyWeight = "everheim_moder_w".GetStableHashCode();

        public const string RpcSpawn = "Everheim_ModerRaidSpawn";
        public const string RpcForce = "Everheim_ModerRaidForce";
        public const string RpcStage2 = "Everheim_ModerRaidStage2";
        public const string RpcEnd = "Everheim_ModerRaidEnd";

        /// <summary>今この機械に読み込まれているモデル（0.5秒ごとに作り直す）。</summary>
        public static readonly List<Character> Moders = new List<Character>();
        public static readonly HashSet<Character> ModerSet = new HashSet<Character>();
        private static readonly Dictionary<ZDOID, float> _emptyFor = new Dictionary<ZDOID, float>();
        private static readonly List<Player> _tmpPlayers = new List<Player>();

        private static float _nextTick, _nextWeight;
        private static RandomEvent _template;
        private static bool _musicCopied;

        // --- サーバーの抽選 ---
        private static float _lotteryTimer;
        private static bool _raidActive;
        private static double _raidStartedAt;

        /// <summary>検証の間だけ「誰もいないので去る」を止める。</summary>
        public static bool HoldLeave;

        /// <summary>ワールドの時刻（ミリ秒）。🔴 人のいない専用サーバーでは進まない（2026-10-15 の自己検査で去るのが止まった）。</summary>
        public static long NowMs => ZNet.instance != null ? (long)(ZNet.instance.GetTimeSeconds() * 1000d) : 0L;
        public static double Now => NowMs / 1000d;
        private static readonly Dictionary<ZDOID, float> _leavingSince = new Dictionary<ZDOID, float>();

        public static int StageOf(Character c)
        {
            if (c == null) return StageNone;
            ZNetView nv = c.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid()) return StageNone;
            return nv.GetZDO().GetInt(KeyStage, StageNone);
        }

        /// <summary>回復・去る・湧き止めの扱いの段（召喚の個体は段2として数える）。</summary>
        public static int EffectiveStage(Character c)
        {
            int s = StageOf(c);
            if (s == StageNone && ModerRaidConfig.Summoned) return StageBoss;
            return s;
        }

        public static bool IsRaidStage1(Character c)
        {
            return c != null && ModerSet.Contains(c) && ModerRaidConfig.IsOn() && StageOf(c) == StageRaid;
        }

        // =========================================================== 器（RandomEvent）
        public static void AddTemplate(RandEventSystem res)
        {
            if (res == null || res.m_events == null) return;
            foreach (RandomEvent e in res.m_events)
                if (e != null && e.m_name == EventName) { _template = e; return; }
            _template = new RandomEvent
            {
                m_name = EventName,
                m_enabled = true,
                m_random = false,              // バニラの抽選には出さない（Everheim が自前で抽選する）
                m_duration = ModerRaidConfig.DurationSeconds.Value,
                m_nearBaseOnly = false,        // 🔴 既定 true＝拠点の近くだけ。山・平地の野外で起こすので外す
                m_pauseIfNoPlayerInArea = false, // 去るのはモデルの側が決める
                m_eventRange = ModerRaidConfig.Radius.Value,
                m_standaloneInterval = 0f,
                m_biome = Heightmap.Biome.Mountain | Heightmap.Biome.Plains,
                m_startMessage = "モデルの襲撃！",
                m_endMessage = "",
            };
            res.m_events.Add(_template);
            _musicCopied = false;
            Plugin.Log.LogInfo(Tag + $"襲撃の器を RandEventSystem に足した（{res.m_events.Count} 件目・duration={ServerConfig.Num(_template.m_duration)}s range={ServerConfig.Num(_template.m_eventRange)}m）");
        }

        /// <summary>サーバーの値に合わせ、BGM をバニラのモデル戦（Dragon の m_bossEvent の器）から写す。</summary>
        private static void UpdateTemplate()
        {
            if (_template == null) return;
            _template.m_duration = ModerRaidConfig.Duration;
            _template.m_eventRange = ModerRaidConfig.R;
            if (_musicCopied || ZNetScene.instance == null || RandEventSystem.instance == null) return;
            _musicCopied = true;
            GameObject p = ZNetScene.instance.GetPrefab(ModerPrefab);
            Character ch = p != null ? p.GetComponent<Character>() : null;
            string boss = ch != null ? ch.m_bossEvent : "";
            foreach (RandomEvent e in RandEventSystem.instance.m_events)
            {
                if (e == null || e.m_name != boss || string.IsNullOrEmpty(boss)) continue;
                _template.m_forceMusic = ModerMusic.Apply(e);   // 既定はバニラの曲のまま。cfg で差し替える（ModerMusic.cs・99_ModerMusic）
                _template.m_forceEnvironment = e.m_forceEnvironment;
                Plugin.Log.LogInfo(Tag + $"BGM を '{boss}' から写した（music='{e.m_forceMusic}' env='{e.m_forceEnvironment}'）");
                return;
            }
            Plugin.Log.LogWarning(Tag + $"モデル戦の器 '{boss}' が見つからないので、襲撃の BGM は無い");
        }

        // =========================================================== 毎フレームの入口（ZNetScene.Update の後）
        public static void Tick()
        {
            if (ZNet.instance == null || ModerRaidConfig.Enabled == null) return;
            float dt = Time.deltaTime;
            if (ZNet.instance.IsServer()) ServerTick(dt);
            if (Time.time < _nextTick) return;
            float step = Time.time - (_nextTick - 0.5f);
            _nextTick = Time.time + 0.5f;

            UpdateTemplate();
            RefreshModers();
            if (!ModerRaidConfig.IsOn()) return;
            foreach (Character c in Moders) OwnerTick(c, Mathf.Clamp(step, 0f, 2f));
            if (Time.time >= _nextWeight) { _nextWeight = Time.time + 5f; WriteLocalWeight(); }
        }

        private static void RefreshModers()
        {
            Moders.Clear();
            ModerSet.Clear();
            foreach (Character c in Character.GetAllCharacters())
            {
                if (c == null || c.IsDead() || c is Player) continue;
                if (Utils.GetPrefabName(c.gameObject) != ModerPrefab) continue;
                Moders.Add(c);
                ModerSet.Add(c);
            }
        }

        // =========================================================== プレイヤー側: 抽選の重み
        private static void WriteLocalWeight()
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            ZNetView nv = p.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            float w = 0f;
            Vector3 pos = p.transform.position;
            bool biomeOk = (p.GetCurrentBiome() & (Heightmap.Biome.Mountain | Heightmap.Biome.Plains)) != 0;
            bool outdoors = pos.y < 3000f && !p.InInterior() && !p.InShelter();
            if (!p.IsDead() && biomeOk && outdoors)
                w = 1f + ModerRaidConfig.Egg * CountEggs(p);
            ZDO zdo = nv.GetZDO();
            if (Mathf.Abs(zdo.GetFloat(KeyWeight, 0f) - w) > 0.001f) zdo.Set(KeyWeight, w);
        }

        public static int CountEggs(Player p)
        {
            int n = 0;
            Inventory inv = p != null ? p.GetInventory() : null;
            if (inv == null) return 0;
            foreach (ItemDrop.ItemData it in inv.GetAllItems())
                if (it != null && it.m_dropPrefab != null && it.m_dropPrefab.name == EggPrefab) n += Mathf.Max(1, it.m_stack);
            return n;
        }

        // =========================================================== サーバー: 抽選と器の開閉
        private static void ServerTick(float dt)
        {
            if (!ModerRaidConfig.IsOn()) return;
            if (_raidActive && Now - _raidStartedAt > ModerRaidConfig.Duration + 3600d)
            {
                _raidActive = false;
                Plugin.Log.LogInfo(Tag + "襲撃の印が古くなったので外した（終わりの知らせが届かなかった）");
            }
            _lotteryTimer += dt;
            float interval = ServerConfig.GetFloat("mrInt", ModerRaidConfig.IntervalMinutes.Value) * 60f;
            if (_lotteryTimer < interval) return;
            _lotteryTimer = 0f;
            Lottery();
        }

        private static void Lottery()
        {
            RandEventSystem res = RandEventSystem.instance;
            if (res == null) return;
            if (_raidActive) { Plugin.Log.LogInfo(Tag + "抽選: 襲撃中なので見送り"); return; }
            if (res.GetCurrentRandomEvent() != null)
            {
                Plugin.Log.LogInfo(Tag + $"抽選: 別の襲撃（{res.GetCurrentRandomEvent().m_name}）の最中なので見送り");
                return;
            }
            string key = ModerRaidConfig.RequiredGlobalKey.Value?.Trim().ToLowerInvariant() ?? "";
            if (key.Length > 0 && !HasGlobalKey(key)) { Plugin.Log.LogInfo(Tag + $"抽選: 鍵 '{key}' が無いので見送り"); return; }

            var cands = new List<KeyValuePair<ZDO, float>>();
            float maxW = 0f, sumW = 0f;
            foreach (ZDO z in ZNet.instance.GetAllCharacterZDOS())
            {
                if (z == null) continue;
                float w = z.GetFloat(KeyWeight, 0f);
                if (w <= 0f) continue;
                cands.Add(new KeyValuePair<ZDO, float>(z, w));
                maxW = Mathf.Max(maxW, w);
                sumW += w;
            }
            if (cands.Count == 0) { Plugin.Log.LogInfo(Tag + "抽選: 山か平地の屋外にいる人がいないので見送り"); return; }
            // 2026-12-05 友人「ボス戦中にモデルが襲来する」→ 近く（襲撃の半径）でボスが生きている人は候補から外す
            int before = cands.Count;
            float r = ModerRaidConfig.R;
            for (int i = cands.Count - 1; i >= 0; i--)
                if (BossNear(cands[i].Key.GetPosition(), r)) cands.RemoveAt(i);
            if (cands.Count == 0) { Plugin.Log.LogInfo(Tag + $"抽選: 候補 {before} 人ともボス戦の最中なので見送り（MRAID_BOSSFIGHT_SKIP）"); return; }
            if (cands.Count < before) Plugin.Log.LogInfo(Tag + $"抽選: ボス戦の最中の {before - cands.Count} 人を候補から外した");
            maxW = 0f; sumW = 0f;
            foreach (var kv in cands) { maxW = Mathf.Max(maxW, kv.Value); sumW += kv.Value; }
            float chance = Mathf.Clamp01(ServerConfig.GetFloat("mrChance", ModerRaidConfig.Chance.Value) * maxW);
            float roll = UnityEngine.Random.value;
            if (roll >= chance)
            {
                Plugin.Log.LogInfo(Tag + $"抽選: 外れ（候補 {cands.Count} 人・確率 {ServerConfig.Num(chance)}・出目 {ServerConfig.Num(roll)}）");
                return;
            }
            float pick = UnityEngine.Random.value * sumW;
            ZDO target = cands[cands.Count - 1].Key;
            foreach (var kv in cands)
            {
                if (pick < kv.Value) { target = kv.Key; break; }
                pick -= kv.Value;
            }
            Plugin.Log.LogInfo(Tag + $"抽選: 当たり（候補 {cands.Count} 人・確率 {ServerConfig.Num(chance)}・出目 {ServerConfig.Num(roll)}）");
            StartRaid(target.GetPosition(), target.GetOwner(), "抽選");
        }

        private static HashSet<int> _bossHashes;
        private static readonly List<ZDO> _near = new List<ZDO>();
        private static readonly List<Vector3> _bossPos = new List<Vector3>();
        private static readonly List<int> _bossStage = new List<int>();

        /// <summary>ボスの prefab（Character.m_boss）の名前の hash。サーバーの ZNetScene から1回だけ作る。</summary>
        private static HashSet<int> BossHashes()
        {
            if (_bossHashes != null) return _bossHashes;
            var set = new HashSet<int>();
            if (ZNetScene.instance == null) return set;
            foreach (GameObject go in ZNetScene.instance.m_prefabs)
            {
                if (go == null) continue;
                Character c = go.GetComponent<Character>();
                if (c != null && c.m_boss) set.Add(go.name.GetStableHashCode());
            }
            _bossHashes = set;
            Plugin.Log.LogInfo(Tag + $"ボスの prefab {set.Count} 種を数えた（ボス戦の最中は襲撃しない）");
            return set;
        }

        /// <summary>サーバーだけ。pos の近く（radius）に生きているボスがいるか（襲撃のモデル自身は数えない）。ZDO で見るのでサーバーに体が無くても引ける。</summary>
        internal static bool BossNear(Vector3 pos, float radius)
        {
            HashSet<int> hashes = BossHashes();
            if (hashes.Count == 0 || ZDOMan.instance == null) return false;
            _near.Clear(); _bossPos.Clear(); _bossStage.Clear();
            ZDOMan.instance.FindSectorObjects(ZoneSystem.GetZone(pos), new SimulationDistance(Mathf.CeilToInt(radius / 64f) + 1, 0, true), _near, null);
            foreach (ZDO z in _near)
            {
                if (z == null || !hashes.Contains(z.GetPrefab())) continue;
                if (z.GetFloat(ZDOVars.s_health, 1f) <= 0f) continue;
                _bossPos.Add(z.GetPosition());
                _bossStage.Add(z.GetInt(KeyStage, StageNone));
            }
            return ModerRaidRules.BossFightNear(pos, _bossPos, _bossStage, radius);
        }

        private static bool HasGlobalKey(string key)
        {
            List<string> keys = ZoneSystem.instance != null ? ZoneSystem.instance.GetGlobalKeys() : null;
            if (keys == null) return false;
            foreach (string k in keys)
                if (k != null && (k == key || k.StartsWith(key + " ", StringComparison.Ordinal))) return true;
            return false;
        }

        /// <summary>サーバーだけ。器を始め、狙われた人にモデルを出させる。</summary>
        public static void StartRaid(Vector3 at, long peer, string why)
        {
            RandEventSystem res = RandEventSystem.instance;
            if (res == null || ZRoutedRpc.instance == null) return;
            _raidActive = true;
            _raidStartedAt = Now;
            res.SetRandomEventByName(EventName, at);
            RandomEvent cur = res.GetCurrentRandomEvent();
            if (cur != null && cur.m_name == EventName) { cur.m_duration = ModerRaidConfig.Duration; cur.m_eventRange = ModerRaidConfig.R; }
            ZRoutedRpc.instance.InvokeRoutedRPC(peer, RpcSpawn, at);
            Plugin.Log.LogInfo(Tag + $"襲撃を始めた（{why}・場所=({at.x:0},{at.y:0},{at.z:0})・出す人={peer}・器={(cur != null ? cur.m_name : "なし")}）");
        }

        public static void RegisterRpcs()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.Register<Vector3>(RpcSpawn, RPC_Spawn);
            ZRoutedRpc.instance.Register<Vector3>(RpcForce, RPC_Force);
            ZRoutedRpc.instance.Register(RpcStage2, new Action<long>(RPC_Stage2));
            ZRoutedRpc.instance.Register(RpcEnd, new Action<long>(RPC_End));
        }

        private static void RPC_Force(long sender, Vector3 at)
        {
            if (!ZNet.instance.IsServer()) return;
            StartRaid(at, sender, "コマンド");
        }

        private static void RPC_Stage2(long sender)
        {
            if (!ZNet.instance.IsServer()) return;
            RandomEvent cur = RandEventSystem.instance != null ? RandEventSystem.instance.GetCurrentRandomEvent() : null;
            // ボス戦の間は器を時間で終わらせない（HUD とバニラの曲を保つ）。持ち主が落ちても1時間で閉じる。
            if (cur != null && cur.m_name == EventName) cur.m_duration = cur.m_time + 3600f;
            _raidStartedAt = Now;
            Plugin.Log.LogInfo(Tag + "サーバー: ボス戦に移ったと知らせを受けた（器を1時間延ばした）");
        }

        private static void RPC_End(long sender)
        {
            if (!ZNet.instance.IsServer()) return;
            _raidActive = false;
            RandEventSystem res = RandEventSystem.instance;
            RandomEvent cur = res != null ? res.GetCurrentRandomEvent() : null;
            if (cur != null && cur.m_name == EventName) res.ResetRandomEvent();
            Plugin.Log.LogInfo(Tag + "サーバー: 襲撃の終わりを受けた（器を閉じた）");
        }

        private static void SendToServer(string rpc)
        {
            if (ZRoutedRpc.instance == null) return;
            if (ZNet.instance.IsServer())
            {
                if (rpc == RpcEnd) RPC_End(ZNet.GetUID()); else RPC_Stage2(ZNet.GetUID());
                return;
            }
            ZRoutedRpc.instance.InvokeRoutedRPC(rpc);
        }

        // =========================================================== 狙われた人: モデルを出す
        private static void RPC_Spawn(long sender, Vector3 near)
        {
            if (ZNetScene.instance == null) return;
            float ang = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            Vector3 pos = near + new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * ModerRaidConfig.SpawnDistance.Value;
            float ground = ZoneSystem.instance != null ? ZoneSystem.instance.GetGroundHeight(pos) : near.y;
            pos.y = Mathf.Max(ground, near.y) + ModerRaidConfig.SpawnHeight.Value;
            Character c = SpawnRaidModer(pos, near);
            if (c != null)
                Player.MessageAllInRange(near, ModerRaidConfig.R, MessageHud.MessageType.TopLeft,
                    $"空のモデルの体力を {Mathf.RoundToInt(ModerRaidConfig.GateValue * 100f)}% 削れば、地上に降りてくる（残り {Mathf.RoundToInt(ModerRaidConfig.Duration)} 秒）", null);
        }

        public static Character SpawnRaidModer(Vector3 pos, Vector3 lookAt)
        {
            GameObject prefab = ZNetScene.instance.GetPrefab(ModerPrefab);
            if (prefab == null) { Plugin.Log.LogWarning(Tag + "prefab 'Dragon' が無いので出せない"); return null; }
            Vector3 dir = lookAt - pos; dir.y = 0f;
            GameObject go = UnityEngine.Object.Instantiate(prefab, pos, dir.sqrMagnitude > 0.01f ? Quaternion.LookRotation(dir) : Quaternion.identity);
            ZNetView nv = go.GetComponent<ZNetView>();
            Character c = go.GetComponent<Character>();
            if (nv == null || !nv.IsValid() || c == null) { Plugin.Log.LogWarning(Tag + "出したモデルに ZNetView / Character が無い"); return null; }
            ZDO zdo = nv.GetZDO();
            zdo.Set(KeyStage, StageRaid);
            zdo.Set(KeyUntil, NowMs + (long)(ModerRaidConfig.Duration * 1000f));
            if (!c.IsFlying()) c.TakeOff();
            BaseAI ai = go.GetComponent<BaseAI>();
            if (ai != null) ai.SetHuntPlayer(true);
            Plugin.Log.LogInfo(Tag + $"モデルを出した（段1・場所=({pos.x:0},{pos.y:0},{pos.z:0})・HP {c.GetHealth():0}/{c.GetMaxHealth():0}・飛行={(c.IsFlying() ? 1 : 0)}）");
            return c;
        }

        // =========================================================== モデルの持ち主: 段の移り変わり
        private static void OwnerTick(Character c, float step)
        {
            ZNetView nv = c.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            ZDO zdo = nv.GetZDO();
            int stage = zdo.GetInt(KeyStage, StageNone);
            Vector3 pos = c.transform.position;

            if (stage == StageNone)
            {
                if (!ModerRaidConfig.Summoned) return;
                if (!zdo.GetBool(KeyNoticed, false))
                {
                    zdo.Set(KeyNoticed, true);
                    Player.MessageAllInRange(pos, ModerRaidConfig.R, MessageHud.MessageType.Center,
                        "全員が倒れるか離れると、モデルは飛び去る（捧げた卵は戻らない）", null);
                    Plugin.Log.LogInfo(Tag + "召喚のモデルを見つけた（段2と同じ扱い・告知を出した）");
                }
            }
            else if (stage == StageRaid)
            {
                if (c.GetHealthPercentage() < 1f - ModerRaidConfig.GateValue)
                {
                    zdo.Set(KeyStage, StageBoss);
                    BaseAI ai = c.GetComponent<BaseAI>();
                    // 次に低く飛んだときすぐ降りるよう、飛んでいる時間を満了にする（降り方はバニラのまま）。
                    if (ai != null) AccessTools.Field(typeof(BaseAI), "m_randomFlyTimer").SetValue(ai, ai.m_airDuration + 1f);
                    Player.MessageAllInRange(pos, ModerRaidConfig.R * 1.5f, MessageHud.MessageType.Center, "モデルが降りてくる！", null);
                    Plugin.Log.LogInfo(Tag + $"段1→段2（HP {c.GetHealthPercentage() * 100f:0.0}%・関門 {ModerRaidConfig.GateValue * 100f:0.#}%）");
                    SendToServer(RpcStage2);
                    return;
                }
                if (NowMs > zdo.GetLong(KeyUntil, long.MaxValue))
                {
                    Leave(c, zdo, "時間切れ");
                    return;
                }
                if (!c.IsFlying() && !c.InAttack()) c.TakeOff();
            }
            else if (stage == StageLeaving)
            {
                // ワールドの時刻か手元の時計の早い方で3秒（時刻が止まっていても消える）
                float since;
                if (!_leavingSince.TryGetValue(zdo.m_uid, out since)) { since = Time.time; _leavingSince[zdo.m_uid] = since; }
                if (NowMs >= zdo.GetLong(KeyLeaveAt, 0L) || Time.time - since >= 3f)
                {
                    _leavingSince.Remove(zdo.m_uid);
                    Plugin.Log.LogInfo(Tag + "段3: 飛び去って消えた");
                    _emptyFor.Remove(zdo.m_uid);
                    nv.Destroy();
                }
                return;
            }

            // 全員が死ぬか離れたら去る（段1・段2・召喚）
            if (HoldLeave) return;
            _tmpPlayers.Clear();
            Player.GetPlayersInRange(pos, ModerRaidConfig.R, _tmpPlayers);
            int alive = 0;
            foreach (Player p in _tmpPlayers) if (p != null && !p.IsDead()) alive++;
            float empty;
            _emptyFor.TryGetValue(zdo.m_uid, out empty);
            empty = alive > 0 ? 0f : empty + step;
            _emptyFor[zdo.m_uid] = empty;
            if (empty >= ModerRaidConfig.Grace) Leave(c, zdo, "全員が倒れたか離れた");
        }

        public static void Leave(Character c, ZDO zdo, string why)
        {
            bool raid = zdo.GetInt(KeyStage, StageNone) != StageNone;
            zdo.Set(KeyStage, StageLeaving);
            zdo.Set(KeyLeaveAt, NowMs + 3000L);
            if (!c.IsFlying()) c.TakeOff();
            Player.MessageAllInRange(c.transform.position, ModerRaidConfig.R * 2f, MessageHud.MessageType.Center, "モデルは飛び去った", null);
            Plugin.Log.LogInfo(Tag + $"段3: 去る（{why}・HP {c.GetHealthPercentage() * 100f:0.0}%）");
            if (raid) SendToServer(RpcEnd);
        }

        /// <summary>倒されたら器を閉じる（持ち主で走る）。</summary>
        public static void OnModerDeath(Character c)
        {
            if (!ModerSet.Contains(c) && Utils.GetPrefabName(c.gameObject) != ModerPrefab) return;
            ZNetView nv = c.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            if (nv.GetZDO().GetInt(KeyStage, StageNone) == StageNone) return;
            Plugin.Log.LogInfo(Tag + "襲撃のモデルが倒された");
            SendToServer(RpcEnd);
        }

        // =========================================================== 倒れた本人: 10% 回復
        public static int OnPlayerDied(Vector3 at)
        {
            if (!ModerRaidConfig.IsOn()) return 0;
            float heal = ModerRaidConfig.Heal;
            if (heal <= 0f) return 0;
            int n = 0;
            foreach (Character m in Moders)
            {
                if (m == null || m.IsDead() || EffectiveStage(m) != StageBoss) continue;
                if (Vector3.Distance(m.transform.position, at) > ModerRaidConfig.R) continue;
                float before = m.GetHealth();
                m.Heal(m.GetMaxHealth() * heal, true);
                n++;
                Plugin.Log.LogInfo(Tag + $"プレイヤーが倒れたのでモデルを {heal * 100f:0.#}% 回復させた（前 {before:0}・最大 {m.GetMaxHealth():0}）");
            }
            return n;
        }

        // =========================================================== 湧き止め
        public static bool ShouldBlockSpawn(Vector3 zoneCenter)
        {
            if (Moders.Count == 0 || !ModerRaidConfig.IsOn()) return false;
            float r = ModerRaidConfig.R;
            foreach (Character m in Moders)
            {
                if (m == null) continue;
                int s = EffectiveStage(m);
                if (s != StageRaid && s != StageBoss) continue;
                if (Utils.DistanceXZ(m.transform.position, zoneCenter) < r) return true;
            }
            return false;
        }

        // =========================================================== コンソール
        public static void Install()
        {
            new Terminal.ConsoleCommand("everheim_moder_raid",
                "[start|status|end] start=自分の近くで襲撃を起こす / status=重み・近くのモデル・器 / end=近くのモデルを去らせる",
                Command, isCheat: true);
            Plugin.Log.LogInfo(Tag + "コンソールコマンド everheim_moder_raid を足した");
        }

        private static void Command(Terminal.ConsoleEventArgs args)
        {
            string sub = args.Length > 1 ? args[1].ToLowerInvariant() : "status";
            Player p = Player.m_localPlayer;
            if (sub == "start")
            {
                if (p == null) { args.Context.AddString("プレイヤーがいない"); return; }
                if (ZNet.instance.IsServer()) StartRaid(p.transform.position, ZNet.GetUID(), "コマンド");
                else ZRoutedRpc.instance.InvokeRoutedRPC(RpcForce, p.transform.position);
                args.Context.AddString("襲撃を頼んだ");
                return;
            }
            RefreshModers();
            if (sub == "end")
            {
                int n = 0;
                foreach (Character m in Moders)
                {
                    ZNetView nv = m.GetComponent<ZNetView>();
                    if (nv == null || !nv.IsValid() || !nv.IsOwner()) continue;
                    Leave(m, nv.GetZDO(), "コマンド"); n++;
                }
                args.Context.AddString($"去らせた: {n} 体（持ち主が自分のものだけ）");
                return;
            }
            if (p != null)
            {
                ZNetView pnv = p.GetComponent<ZNetView>();
                float w = pnv != null && pnv.IsValid() ? pnv.GetZDO().GetFloat(KeyWeight, 0f) : 0f;
                args.Context.AddString($"自分の重み {ServerConfig.Num(w)}（卵 {CountEggs(p)} 個・地域 {p.GetCurrentBiome()}・屋根の下 {(p.InShelter() ? 1 : 0)}）");
            }
            RandomEvent cur = RandEventSystem.instance != null ? RandEventSystem.instance.GetCurrentRandomEvent() : null;
            args.Context.AddString($"器: {(cur != null ? cur.m_name + " " + ServerConfig.Num(cur.m_time) + "/" + ServerConfig.Num(cur.m_duration) + "s" : "なし")}");
            foreach (Character m in Moders)
                args.Context.AddString($"モデル 段{StageOf(m)} HP {m.GetHealthPercentage() * 100f:0.0}% 飛行 {(m.IsFlying() ? 1 : 0)} 距離 {(p != null ? Vector3.Distance(p.transform.position, m.transform.position) : 0f):0}m");
            if (Moders.Count == 0) args.Context.AddString("近くにモデルはいない");
        }
    }

    // ================================================================= Harmony
    [HarmonyPatch(typeof(RandEventSystem), "Awake")]
    public static class RandEventSystem_Awake_ModerRaid
    {
        private static void Postfix(RandEventSystem __instance)
        {
            try { if (ModerRaidConfig.Enabled != null && ModerRaidConfig.Enabled.Value) ModerRaid.AddTemplate(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(ModerRaid.Tag + "器を足せなかった: " + e); }
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    public static class Game_Start_ModerRaid
    {
        private static void Postfix()
        {
            try { ModerRaid.RegisterRpcs(); }
            catch (Exception e) { Plugin.Log.LogWarning(ModerRaid.Tag + "RPC を登録できなかった: " + e); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_ModerRaid
    {
        private static void Postfix()
        {
            try { ModerRaid.Tick(); ModerRaidSelfTest.Tick(); }
            catch (Exception e) { FirstN.Log("moderraid_tick", 3, ModerRaid.Tag + "毎フレームの処理に失敗: " + e); }
        }
    }

    /// <summary>段1の間は降りない。飛んでいる時間は数え続ける（止めると IsTakingOff が真のままで撃たなくなる）。</summary>
    [HarmonyPatch(typeof(Game), "FixedUpdate")]
    public static class Game_FixedUpdate_ModerRaidSelfTest
    {
        private static void Postfix() => ModerRaidSelfTest.HoldReference();
    }

    [HarmonyPatch(typeof(BaseAI), "UpdateTakeoffLanding")]
    public static class BaseAI_UpdateTakeoffLanding_ModerRaid
    {
        private static bool Prefix(float dt, Character ___m_character, ref float ___m_randomFlyTimer)
        {
            if (!ModerRaid.IsRaidStage1(___m_character)) return true;
            ___m_randomFlyTimer += dt;
            if (!___m_character.IsFlying() && !___m_character.InAttack() && !___m_character.IsStaggering())
            {
                ___m_character.TakeOff();
                ___m_randomFlyTimer = 0f;
            }
            return false;
        }
    }

    /// <summary>
    /// 段1の間、空中のブレスを撃ったら「最後に撃った時刻」を前へずらし、間隔を 1/倍率 にする。
    /// 🔴 `m_aiAttackInterval` は prefab の共有の欄（召喚のモデルも見る）なので書き換えない。
    ///    `m_lastAttackTime` は個体の持ち物（ItemData）にあるので、襲撃の個体だけに効く。
    /// </summary>
    [HarmonyPatch(typeof(Attack), nameof(Attack.Start))]
    public static class Attack_Start_ModerRaid
    {
        private static void Postfix(bool __result, Humanoid ___m_character, ItemDrop.ItemData ___m_weapon)
        {
            if (!__result || ___m_weapon == null || ___m_character == null) return;
            if (!ModerRaid.ModerSet.Contains(___m_character) || !ModerRaid.IsRaidStage1(___m_character)) return;
            if (!___m_weapon.m_shared.m_aiWhenFlying) return;   // バニラの6種のうち空中で撃つのは dragon_spit_shotgun だけ（Everheim の氷の雨・急降下は段1では選ばせない＝ModerAirMoves.cs）
            float rate = ModerRaidConfig.Rate;
            if (rate <= 1f) return;
            float iv = ___m_weapon.m_shared.m_aiAttackInterval;
            ___m_weapon.m_lastAttackTime -= iv - iv / rate;
            FirstN.Log("moderraid_shot", 5, ModerRaid.Tag + $"段1の空中のブレス: 次は {ServerConfig.Num(iv / rate)} 秒後から（バニラ {ServerConfig.Num(iv)} 秒）");
        }
    }

    /// <summary>
    /// 段1の空中のブレス1回の弾を増やす。🔴 Humanoid.StartAttack は技ごとに m_attack を Clone してから Start を呼ぶので、
    ///    ここで書き換えるのはその1回の写しだけ（共有の定義・召喚のモデルには効かない）。
    /// </summary>
    [HarmonyPatch(typeof(Attack), nameof(Attack.Start))]
    public static class Attack_Start_ModerRaidBullets
    {
        private static void Prefix(Attack __instance, Humanoid character, ItemDrop.ItemData weapon)
        {
            if (character == null || weapon == null || !weapon.m_shared.m_aiWhenFlying) return;
            if (!ModerRaid.ModerSet.Contains(character) || !ModerRaid.IsRaidStage1(character)) return;
            float k = ModerRaidConfig.Bullet;
            if (k <= 1f || __instance.m_projectiles <= 0) return;
            int before = __instance.m_projectiles;
            __instance.m_projectiles = Mathf.Max(before, Mathf.RoundToInt(before * k));
            FirstN.Log("moderraid_bullets", 3, ModerRaid.Tag + $"段1の空中のブレスの弾: {before}→{__instance.m_projectiles}（×{ServerConfig.Num(k)}）");
        }
    }

    /// <summary>
    /// 段1の間、空中で相手へ向き直らせる。バニラは撃った後に相手を通り過ぎ、大きく回って正面（向きの許容 5度）へ戻るまで撃てず、
    /// 撃つ間隔が待ち時間に関係なく約8秒になっていた（2026-10-22 の戦わせる検査）。AI が向きを決めた後に、相手の方へ回す。
    /// 水平に AirStandoff より近いときは、向いたまま外へ下がらせる（真上に居座ると弾が当たらない・2026-10-29）。
    /// </summary>
    [HarmonyPatch(typeof(MonsterAI), "UpdateAI")]
    public static class MonsterAI_UpdateAI_ModerRaidAim
    {
        private static float _baseGap = -1f;

        private static void Postfix(MonsterAI __instance, float dt, Character ___m_character)
        {
            Character c = ___m_character;
            if (c == null || !ModerRaid.ModerSet.Contains(c)) return;
            bool raid = ModerRaid.IsRaidStage1(c);
            // 技と技の最短の間（個体ごとの欄）: 段1だけ詰め、段2・召喚はバニラへ戻す
            if (_baseGap < 0f)
            {
                GameObject pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(ModerRaid.ModerPrefab) : null;
                MonsterAI pai = pf != null ? pf.GetComponent<MonsterAI>() : null;
                _baseGap = pai != null ? pai.m_minAttackInterval : __instance.m_minAttackInterval;
            }
            float gap = raid ? Mathf.Min(_baseGap, ModerRaidConfig.Gap) : _baseGap;
            if (Mathf.Abs(__instance.m_minAttackInterval - gap) > 0.001f) __instance.m_minAttackInterval = gap;
            if (!raid || !c.IsFlying() || c.InAttack()) return;
            float turn = ModerRaidConfig.Aim;
            if (turn <= 0f) return;
            Character t = __instance.GetTargetCreature();
            if (t == null) return;
            Vector3 d = t.transform.position - c.transform.position;
            d.y = 0f;
            float flat = d.magnitude;
            if (flat >= 1f)
            {
                c.SetLookDir(d / flat);
                c.transform.rotation = Quaternion.RotateTowards(c.transform.rotation, Quaternion.LookRotation(d), turn * dt);
            }
            // 近すぎたら、相手を向いたまま外へ下がる。飛ぶ動きは正面へ進む作りなので、向き直らせると相手へ寄り続け、
            // 真上（水平 約1.6m）に居座って弾が足元を抜けた（2026-10-22 の検査 E・当たり 0/23）。
            // 低すぎたら上がる。止まって向き直る間はバニラが高さを直さず、撃つ動きのたびに少しずつ下がって床に触れ、
            // 着地扱いで飛び直す間（IsTakingOff）撃てなかった（2026-10-29 の検査 F1・24秒の空き）。
            float stand = ModerRaidConfig.Standoff;
            bool near = stand > 0f && flat < stand;
            float minUp = ModerRaidConfig.MinHeight;
            float up = c.transform.position.y - t.transform.position.y;
            bool low = minUp > 0f && up < minUp;
            if (!near && !low) return;
            Vector3 move = near ? (flat >= 1f ? -d / flat : -new Vector3(c.transform.forward.x, 0f, c.transform.forward.z).normalized) : c.GetMoveDir();
            if (low) move.y = 1f;
            if (move.sqrMagnitude > 1f) move.Normalize();
            c.SetMoveDir(move);
            c.SetRun(true);
            if (near) FirstN.Log("moderraid_standoff", 3, ModerRaid.Tag + $"段1: 相手に水平 {ServerConfig.Num(flat)}m まで寄ったので、向いたまま外へ下がる（{ServerConfig.Num(stand)}m まで）");
            if (low) FirstN.Log("moderraid_lowfly", 3, ModerRaid.Tag + $"段1: 相手より {ServerConfig.Num(up)}m 上まで下がったので上がる（{ServerConfig.Num(minUp)}m まで）");
        }
    }

    /// <summary>モデルの周りの半径では普段の湧きを止める（襲撃のリスト e_ は元から空）。</summary>
    [HarmonyPatch(typeof(SpawnSystem), "UpdateSpawnList")]
    public static class SpawnSystem_UpdateSpawnList_ModerRaid
    {
        private static bool Prefix(SpawnSystem __instance, bool eventSpawners)
        {
            if (eventSpawners) return true;
            try
            {
                if (!ModerRaid.ShouldBlockSpawn(__instance.transform.position)) return true;
                FirstN.Log("moderraid_block", 3, ModerRaid.Tag + $"モデルの近くなので湧きを止めた（ゾーン中心 {__instance.transform.position.x:0},{__instance.transform.position.z:0}）");
                return false;
            }
            catch (Exception e) { FirstN.Log("moderraid_block_err", 3, ModerRaid.Tag + "湧き止めの判定に失敗: " + e.Message); return true; }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnDeath))]
    public static class Player_OnDeath_ModerRaid
    {
        private static void Postfix(Player __instance)
        {
            try { if (__instance != null && __instance == Player.m_localPlayer) ModerRaid.OnPlayerDied(__instance.transform.position); }
            catch (Exception e) { FirstN.Log("moderraid_death", 3, ModerRaid.Tag + "回復の処理に失敗: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.OnDeath))]
    public static class Character_OnDeath_ModerRaid
    {
        private static void Prefix(Character __instance)
        {
            try { if (__instance != null && !(__instance is Player)) ModerRaid.OnModerDeath(__instance); }
            catch (Exception e) { FirstN.Log("moderraid_mdeath", 3, ModerRaid.Tag + "倒された処理に失敗: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    public static class Terminal_InitTerminal_ModerRaid
    {
        [NoCarry] private static bool _done;   // コマンドの登録の印（差し替えたら登録し直す）
        private static void Postfix()
        {
            if (_done) return;
            _done = true;
            try { ModerRaid.Install(); }
            catch (Exception e) { Plugin.Log.LogWarning(ModerRaid.Tag + "コマンドを足せなかった: " + e.Message); }
        }
    }

    /// <summary>
    /// 検証用（SelfTest = true・専用サーバーだけ）。人のいない場所で襲撃の段を順に通してログに出す。
    /// 爆撃の間隔（Attack.Start）と抽選の重みは、狙う相手・プレイヤーがいないので通らない（未検証として出す）。
    /// </summary>
    internal static class ModerRaidSelfTest
    {
        private static readonly Vector3 Origin = new Vector3(600f, 0f, -600f);
        private static int _step = -1;
        private static float _at, _readyAt, _lastWait;
        private static Character _moder;
        private static float _hpBefore;
        private static bool _ok = true;
        private static readonly List<string> _notes = new List<string>();

        /// <summary>
        /// cfg の RaidSelfTest か、config フォルダの目印のファイル `everheim_moder_raid_selftest`。
        /// 🔴 複製は別のセッションも起動するので、cfg は起動のたびに書き直されることがある（2026-10-15 に2回消えた）。目印のファイルは消されない。
        /// </summary>
        private static bool Wanted()
        {
            if (ModerRaidConfig.SelfTest != null && ModerRaidConfig.SelfTest.Value) return true;
            try { return System.IO.File.Exists(System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "everheim_moder_raid_selftest")); }
            catch { return false; }
        }

        private static void Log(string s) => Plugin.Log.LogInfo(ModerRaid.Tag + "selftest " + s);
        private static void Check(bool cond, string what)
        {
            if (!cond) _ok = false;
            _notes.Add((cond ? "OK " : "NG ") + what);
            Log((cond ? "OK " : "NG ") + what);
        }

        public static void Tick()
        {
            if (_step == 99) return;
            if (_step == -1 && !Wanted()) { _step = 99; return; }
            if (ZNet.instance == null || ZNetScene.instance == null || ZoneSystem.instance == null || RandEventSystem.instance == null) return;
            if (!ZNet.instance.IsDedicated()) { _step = 99; return; }
            try { Step(); }
            catch (Exception e) { _ok = false; Log("中止: " + e); Finish(); }
        }

        private static void Step()
        {
            if (_step < 2) ZNet.instance.SetReferencePosition(Origin);
            float t = Time.realtimeSinceStartup;
            switch (_step)
            {
                case -1: _step = 0; _readyAt = t; ModerRaid.HoldLeave = true; Log("始める（ゾーンの読み込みを待つ）"); return;
                case 0:
                    if (!ZoneSystem.instance.IsZoneLoaded(Origin))
                    {
                        if (t - _lastWait >= 15f) { _lastWait = t; Log($"待っている {t - _readyAt:0}s（基準位置 {ZNet.instance.GetReferencePosition()}）"); }
                        if (t - _readyAt > 300f) { Check(false, "ゾーンが300秒で読み込まれない"); Finish(); }
                        return;
                    }
                    _step = 1; _at = t; return;
                case 1:
                {
                    if (t - _at < 3f) return;
                    Check(RandEventSystem.instance.HaveEvent(ModerRaid.EventName), "器が RandEventSystem にある");
                    float g = ZoneSystem.instance.GetGroundHeight(Origin);
                    Vector3 at = new Vector3(Origin.x, g, Origin.z);
                    ModerRaid.StartRaid(at, ZNet.GetUID(), "selftest");
                    RandomEvent cur = RandEventSystem.instance.GetCurrentRandomEvent();
                    Check(cur != null && cur.m_name == ModerRaid.EventName, "器が始まった（" + (cur != null ? cur.m_name + " near_base=" + (cur.m_nearBaseOnly ? 1 : 0) : "なし") + "）");
                    _step = 2; _at = t; return;
                }
                case 2:
                {
                    ZNet.instance.SetReferencePosition(Origin);
                    if (t - _at < 5f) return;
                    foreach (Character m in ModerRaid.Moders) { _moder = m; break; }
                    Check(_moder != null, "モデルが出た");
                    if (_moder == null) { Finish(); return; }
                    Check(ModerRaid.StageOf(_moder) == ModerRaid.StageRaid, "段1の印");
                    Check(_moder.IsFlying(), $"段1で飛んでいる（高さ {_moder.transform.position.y - ZoneSystem.instance.GetGroundHeight(_moder.transform.position):0.0}m）");
                    Check(ModerRaid.ShouldBlockSpawn(_moder.transform.position + new Vector3(50f, 0f, 0f)), "50m 先のゾーンの湧きを止める");
                    Check(!ModerRaid.ShouldBlockSpawn(_moder.transform.position + new Vector3(150f, 0f, 0f)), "150m 先のゾーンは止めない");
                    _moder.SetHealth(_moder.GetMaxHealth() * (1f - ModerRaidConfig.GateValue - 0.01f));
                    Log($"HP を {(1f - ModerRaidConfig.GateValue - 0.01f) * 100f:0}% にした");
                    _step = 3; _at = t; return;
                }
                case 3:
                {
                    ZNet.instance.SetReferencePosition(Origin);
                    if (t - _at < 2f) return;
                    Check(ModerRaid.StageOf(_moder) == ModerRaid.StageBoss, "関門を越えて段2へ移った");
                    RandomEvent cur = RandEventSystem.instance.GetCurrentRandomEvent();
                    Check(cur != null && cur.m_duration > ModerRaidConfig.Duration, $"段2で器が延びた（{(cur != null ? ServerConfig.Num(cur.m_duration) : "-")}s）");
                    _moder.SetHealth(_moder.GetMaxHealth() * 0.5f);   // 頭打ちにならないよう半分から（94% からだと 100% で止まる）
                    _hpBefore = _moder.GetHealth();
                    int n = ModerRaid.OnPlayerDied(_moder.transform.position);
                    float gained = _moder.GetHealth() - _hpBefore;
                    Check(n == 1 && Mathf.Abs(gained - _moder.GetMaxHealth() * ModerRaidConfig.Heal) < 1f,
                        $"倒れた1人ぶん回復した（+{gained:0}／最大 {_moder.GetMaxHealth():0}）");
                    ModerRaid.HoldLeave = false;
                    Log("誰もいないので去るのを待つ");
                    _step = 4; _at = t; return;
                }
                case 4:
                {
                    ZNet.instance.SetReferencePosition(Origin);
                    bool gone = _moder == null || !ModerRaid.ModerSet.Contains(_moder);
                    if (!gone && t - _at < ModerRaidConfig.Grace + 10f) return;
                    Check(gone, $"全員いないので飛び去って消えた（{t - _at:0.0}s）");
                    Check(RandEventSystem.instance.GetCurrentRandomEvent() == null, "器が閉じた");
                    _notes.Add("未検証 空中のブレスの間隔（狙う相手がいない）・抽選の重み（プレイヤーがいない）");
                    Finish();
                    return;
                }
            }
        }

        /// <summary>
        /// 🔴 人のいない専用サーバーは、ZNet が基準位置を (1000000, 1000000) へ戻す。ZNetScene.Update だけで置いても
        ///    ゾーンが読み込まれない（2026-10-15 に300秒待っても出なかった）。CombatProbe と同じく Game.FixedUpdate でも握り直す。
        /// </summary>
        public static void HoldReference()
        {
            if (_step >= 0 && _step < 99 && ZNet.instance != null) ZNet.instance.SetReferencePosition(Origin);
        }

        private static void Finish()
        {
            _step = 99;
            ModerRaid.HoldLeave = false;
            Log($"done ok={(_ok ? 1 : 0)} | {string.Join(" / ", _notes)}");
        }
    }
}
