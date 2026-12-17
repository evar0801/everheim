using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 140_MountainWhiteout — 山で遭難（[V-130] の作者の発案を、山の「当たり前を1つ壊す」趣向として作った・`docs/design/mountain_whiteout.md`）。
    ///
    /// 壊す当たり前: 「霜の耐性（狼の鎧・霜耐性の蜂蜜酒）を一度そろえれば、山の寒さはもう気にしなくていい」。
    ///
    /// 流れ（1回の吹雪）:
    ///   予告 WarnSeconds 秒 … 天気がバニラの「吹雪」（SnowStorm）になる。まだ耐性は効く・門も動く。
    ///   白い闇 … 天気を吹雪の霧を濃くした写し（Everheim_Whiteout）に替え、範囲の中の山では
    ///            ①霜の耐性が効かない（凍えの判定の中だけ耐性を「なし」と読ませる。焚き火・屋根・温泉・EpicLoot の温もりはバニラどおり効く）
    ///            ②門（ポータル）から出られない（入ってくるのは止めない＝助けに来られる）
    ///            ③地図から仲間の印が消える（中の人からは誰も見えず、外からは中の人が見えない。ピン打ちは届く）
    ///   終わり … 範囲の中で生き残った人の近くに、先に遭難した者の荷（バニラの山の宝箱 TreasureChest_mountains）を1つ出す。空になると消える。
    ///
    /// 誰が何をするか（97_ModerRaid と同じ型）:
    ///   サーバー   … 抽選（各プレイヤーが自分の ZDO に書いた重みを読む）・器（RandomEvent）の開始・終わりの見張りと荷の頼み
    ///   各端末     … 自分の重みを書く・段（予告／白い闇）に合わせて天気を替える・凍え・門・地図の判定（器はサーバーから2秒おきに届く）
    ///   荷を頼まれた人 … 自分の近くに宝箱を出す（出した人が持ち主になる）
    /// </summary>
    internal static class MountainWhiteoutConfig
    {
        public const string Section = "140_MountainWhiteout";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> IntervalMinutes;
        public static ConfigEntry<float> Chance;
        public static ConfigEntry<string> RequiredGlobalKey;
        public static ConfigEntry<int> BaseValueLimit;
        public static ConfigEntry<float> WarnSeconds;
        public static ConfigEntry<float> DurationSeconds;
        public static ConfigEntry<float> Radius;
        public static ConfigEntry<float> FogDensity;
        public static ConfigEntry<bool> IgnoreFrostResistance;
        public static ConfigEntry<bool> ArmorAndMeadResist;
        public static ConfigEntry<bool> FreezePortals;
        public static ConfigEntry<bool> HideMapPlayers;
        public static ConfigEntry<bool> SurvivorCache;
        public static ConfigEntry<string> CachePrefab;
        public static ConfigEntry<bool> HoldVanillaRaids;
        public static ConfigEntry<bool> SelfTest;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で山の吹雪（遭難）を起こす（[V-130]・docs/design/mountain_whiteout.md）。false で抽選を止め、凍え・門・地図の扱いもバニラに戻す。");
            IntervalMinutes = config.Bind(Section, "IntervalMinutes", 20f,
                new ConfigDescription("サーバーが抽選する間隔（分）。", new AcceptableValueRange<float>(1f, 600f)));
            Chance = config.Bind(Section, "Chance", 0.25f,
                new ConfigDescription("1回の抽選で吹雪が起きる確率（0〜1）。山にいて屋根の下でも地下でもなく、拠点から離れた人が1人でもいるときだけ振る。既定 0.25 は、20分の区切りに候補がいる回だけ数えて平均80分に1回。ワールドの「襲撃の頻度」で間隔×rate・確率÷rate（0 なら起きない）。",
                    new AcceptableValueRange<float>(0f, 1f)));
            RequiredGlobalKey = config.Bind(Section, "RequiredGlobalKey", "defeated_bonemass",
                "このワールドの鍵が立つまで吹雪を起こさない（既定はボーンマス討伐＝山へ行く段階・97_ModerRaid と同じ）。空にすると鍵を見ない。");
            BaseValueLimit = config.Bind(Section, "BaseValueLimit", 3,
                new ConfigDescription("拠点の近く（バニラの拠点の値 GetBaseValue がこの値以上）にいる人は、吹雪の中心に選ばない。バニラの襲撃が「拠点」とみなす線が 3。",
                    new AcceptableValueRange<int>(1, 100)));
            WarnSeconds = config.Bind(Section, "WarnSeconds", 30f,
                new ConfigDescription("予告の長さ（秒）。この間はバニラの吹雪で、耐性も門も効く。火と屋根を探す時間。",
                    new AcceptableValueRange<float>(0f, 300f)));
            DurationSeconds = config.Bind(Section, "DurationSeconds", 240f,
                new ConfigDescription("吹雪の全体の長さ（秒・予告を含む）。白い闇は DurationSeconds − WarnSeconds 秒。" +
                                      "凍えはバニラで 1秒に HP −1・HP の回復なしなので、既定（白い闇 210秒）を火も屋根もなく過ごすと、霜の耐性のある人は HP −210、耐性の無い人は予告の吹雪から凍えるので −240（鎧で減るかは未検証）。",
                    new AcceptableValueRange<float>(30f, 3600f)));
            Radius = config.Bind(Section, "Radius", 150f,
                new ConfigDescription("吹雪の半径（m）。範囲は地図に円で出る（バニラの襲撃の印と同じ）。走って抜けるか、火を起こして待つか。",
                    new AcceptableValueRange<float>(30f, 500f)));
            FogDensity = config.Bind(Section, "FogDensity", 0.15f,
                new ConfigDescription("白い闇の霧の濃さ。比べる相手（ゲーム本体の値）: 山の雪 0.004・バニラの吹雪 0.05・霧の夜 0.15・沈んだ墓の中 0.20。既定 0.15 は吹雪の3倍。",
                    new AcceptableValueRange<float>(0.01f, 0.5f)));
            IgnoreFrostResistance = config.Bind(Section, "IgnoreFrostResistance", true,
                "true で白い闇の中は霜の耐性が効かない（凍えの判定の中だけ）。焚き火に当たると凍え→寒さ、屋根の下で焚き火なら温まる（バニラの耐性なしと同じ）。");
            ArmorAndMeadResist = config.Bind(Section, "ArmorAndMeadResist", true,
                "true で、霜に耐える防具（狼の鎧など）と霜の耐性の蜂蜜酒を併用していれば、白い闇の中でも耐性が効く（凍えではなく寒さで済む）。片方だけでは効かない（2026-10-30 作者「耐寒ポーションと狼装備の併用で耐えられるように」）。");
            FreezePortals = config.Bind(Section, "FreezePortals", true,
                "true で白い闇の範囲の中の門（ポータル）から出られない。外から入ってくるのは止めない（助けに来られる）。");
            HideMapPlayers = config.Bind(Section, "HideMapPlayers", true,
                "true で白い闇の中の人は地図に映らず、中の人の地図には仲間が映らない（はぐれ）。ピン打ちは届く。");
            SurvivorCache = config.Bind(Section, "SurvivorCache", true,
                "true で吹雪が時間どおりに終わったとき、範囲の中で生き残った人の近くに、先に遭難した者の荷を1つ出す（空になると消える）。");
            CachePrefab = config.Bind(Section, "CachePrefab", "TreasureChest_mountains",
                "荷に使う入れ物の prefab。既定はバニラの山の宝箱（抽選 3〜5 回。中身の一覧は未検証）。");
            HoldVanillaRaids = config.Bind(Section, "HoldVanillaRaids", true,
                "true で Everheim の吹雪とモデルの襲撃の最中は、バニラの襲撃の抽選を見送る（バニラは今のイベントを確かめずに置き換えるため、途中で切られる）。");
            SelfTest = config.Bind(Section, "WhiteoutSelfTest", false,
                "検証用（🔴 名前を SelfTest にしない: verify_boot.ps1 が `SelfTest = ` の行を全部 false に書き換える）。" +
                "true にすると専用サーバーが起動後に1回、人のいない山で吹雪を起こし、段の移り変わり・門・地図・荷の出し入れをログに出す（複製だけで使う）。");

            ServerConfig.Register("mwOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("mwInt", () => ServerConfig.Num(IntervalMinutes.Value));
            ServerConfig.Register("mwChance", () => ServerConfig.Num(Chance.Value));
            ServerConfig.Register("mwBase", () => ServerConfig.Num(BaseValueLimit.Value));
            ServerConfig.Register("mwWarn", () => ServerConfig.Num(WarnSeconds.Value));
            ServerConfig.Register("mwDur", () => ServerConfig.Num(DurationSeconds.Value));
            ServerConfig.Register("mwR", () => ServerConfig.Num(Radius.Value));
            ServerConfig.Register("mwFog", () => ServerConfig.Num(FogDensity.Value));
            ServerConfig.Register("mwFrost", () => IgnoreFrostResistance.Value ? "1" : "0");
            ServerConfig.Register("mwBoth", () => ArmorAndMeadResist.Value ? "1" : "0");
            ServerConfig.Register("mwPortal", () => FreezePortals.Value ? "1" : "0");
            ServerConfig.Register("mwMap", () => HideMapPlayers.Value ? "1" : "0");
            ServerConfig.Register("mwCache", () => SurvivorCache.Value ? "1" : "0");

            Plugin.Log.LogInfo(MountainWhiteout.Tag + $"ready enabled={(Enabled.Value ? 1 : 0)} interval={ServerConfig.Num(IntervalMinutes.Value)}min" +
                               $" chance={ServerConfig.Num(Chance.Value)} warn={ServerConfig.Num(WarnSeconds.Value)}s duration={ServerConfig.Num(DurationSeconds.Value)}s" +
                               $" R={ServerConfig.Num(Radius.Value)} fog={ServerConfig.Num(FogDensity.Value)} frost={(IgnoreFrostResistance.Value ? 1 : 0)}" +
                               $" portal={(FreezePortals.Value ? 1 : 0)} map={(HideMapPlayers.Value ? 1 : 0)} cache={(SurvivorCache.Value ? 1 : 0)}" +
                               $" key={RequiredGlobalKey.Value} holdRaids={(HoldVanillaRaids.Value ? 1 : 0)} selftest={(SelfTest.Value ? 1 : 0)}");
        }

        public static bool IsOn() => Enabled != null && ServerConfig.GetInt("mwOn", Enabled.Value ? 1 : 0) == 1;
        public static float Interval => ServerConfig.GetFloat("mwInt", IntervalMinutes.Value);
        public static float ChanceNow => ServerConfig.GetFloat("mwChance", Chance.Value);
        public static int BaseLimit => ServerConfig.GetInt("mwBase", BaseValueLimit.Value);
        public static float Warn => ServerConfig.GetFloat("mwWarn", WarnSeconds.Value);
        public static float Duration => ServerConfig.GetFloat("mwDur", DurationSeconds.Value);
        public static float R => ServerConfig.GetFloat("mwR", Radius.Value);
        public static float Fog => ServerConfig.GetFloat("mwFog", FogDensity.Value);
        public static bool Frost => ServerConfig.GetInt("mwFrost", IgnoreFrostResistance.Value ? 1 : 0) == 1;
        public static bool Both => ServerConfig.GetInt("mwBoth", ArmorAndMeadResist.Value ? 1 : 0) == 1;
        public static bool Portal => ServerConfig.GetInt("mwPortal", FreezePortals.Value ? 1 : 0) == 1;
        public static bool Map => ServerConfig.GetInt("mwMap", HideMapPlayers.Value ? 1 : 0) == 1;
        public static bool Cache => ServerConfig.GetInt("mwCache", SurvivorCache.Value ? 1 : 0) == 1;
    }

    internal static class MountainWhiteout
    {
        public const string Tag = "[MountainWhiteout] ";
        public const string EventName = "everheim_whiteout";
        /// <summary>
        /// 予告も白い闇も天気はバニラの吹雪のまま（名前で吹雪を見ている mod＝EpicLoot の StormRider・Shawesome の外套・湧きの条件が、白い闇でも吹雪と読む）。
        /// 白い闇は、中にいる端末でだけこの天気の霧を濃くして作る（UpdateFog）。
        /// </summary>
        public const string WarnEnv = "SnowStorm";
        public const string ModerRaidEvent = "everheim_moder_raid";

        public const string MsgStart = "吹雪が来る――火と屋根を探せ";
        public const string MsgWhiteout = "白い闇に呑まれた。霜の耐性は効かない――風を防いだ火に当たれ";
        public const string MsgPortal = "門が凍りついて動かない。吹雪が去るまで待て";
        public const string MsgEnd = "吹雪が去った";
        public const string MsgCache = "雪の下から、先に遭難した者の荷が出てきた";

        /// <summary>各プレイヤーが自分の ZDO に書く、抽選の重み（0 = 候補にならない）。</summary>
        public static readonly int KeyWeight = "everheim_whiteout_w".GetStableHashCode();
        /// <summary>吹雪の荷の印。空になったら消す（バニラの山の宝箱は m_autoDestroyEmpty = false のため）。</summary>
        public static readonly int KeyCache = "everheim_whiteout_cache".GetStableHashCode();

        public const string RpcForce = "Everheim_WhiteoutForce";
        public const string RpcEnd = "Everheim_WhiteoutEnd";
        public const string RpcCache = "Everheim_WhiteoutCache";
        public const string RpcCacheNo = "Everheim_WhiteoutCacheNo";

        private static RandomEvent _template;
        /// <summary>バニラの吹雪の天気（本体）と、その霧の元の値（夜・朝・昼・夕）。</summary>
        private static EnvSetup _storm;
        private static float[] _stormFog;
        private static float _nextTick, _nextWeight, _lotteryTimer;

        // --- サーバー: 今の吹雪の見張り（終わりを見つけたら荷を頼む） ---
        private static bool _tracking;
        private static Vector3 _trackPos;
        private static float _trackRange, _trackTime, _trackDur;
        /// <summary>白い闇が始まったときに範囲の中にいた人（キャラクターの ZDO）。荷を受け取れるのはこの人たちだけ（後から入った人・死んで生き返った人は ZDO が別）。</summary>
        private static readonly HashSet<ZDOID> _members = new HashSet<ZDOID>();
        /// <summary>荷を頼む順（近い順）。頼んだ相手が範囲の外か倒れていたら、次の人へ回す。</summary>
        private static readonly List<long> _cacheQueue = new List<long>();
        private static Vector3 _cacheCenter;
        private static float _cacheRange;

        // --- 端末: 白い闇の知らせを1回だけ出す・中にいるかの答えを短く控える ---
        private static Vector3 _announcedAt = new Vector3(float.NaN, 0f, 0f);
        private static bool _localIn;
        private static float _localAt = -1f;

        /// <summary>世界を出入りしたときに、前の世界の見張りを持ち越さない（RandEventSystem.Awake から呼ぶ）。</summary>
        public static void ResetState()
        {
            _tracking = false;
            _members.Clear();
            _cacheQueue.Clear();
            _lotteryTimer = 0f;
            _announcedAt = new Vector3(float.NaN, 0f, 0f);
            _localAt = -1f;
            _storm = null;
            _stormFog = null;
        }

        /// <summary>地図の仲間の印を作り直している間だけ真（ZNet.GetOtherPublicPlayers の後置きが読む）。</summary>
        [ThreadStatic] public static bool InPinUpdate;

        /// <summary>凍えの判定で耐性を「なし」と読ませた回数（自己検査とログ用）。</summary>
        public static int FrostOverrides;

        /// <summary>最後の荷が出た／出なかった理由（自己検査用）。</summary>
        public static string LastEnd = "";

        // =========================================================== 器と天気
        public static void AddTemplate(RandEventSystem res)
        {
            if (res == null || res.m_events == null) return;
            foreach (RandomEvent e in res.m_events)
                if (e != null && e.m_name == EventName) { _template = e; return; }
            _template = new RandomEvent
            {
                m_name = EventName,
                m_enabled = true,
                m_random = false,                 // バニラの抽選には出さない（Everheim が自前で抽選する）
                m_duration = MountainWhiteoutConfig.DurationSeconds.Value,
                m_nearBaseOnly = false,           // 🔴 既定 true＝拠点の近くだけ。山の野外で起こすので外す
                m_pauseIfNoPlayerInArea = false,  // 全員が抜けても時間どおりに終わる（器を居座らせない）
                m_eventRange = MountainWhiteoutConfig.Radius.Value,
                m_standaloneInterval = 0f,
                m_biome = Heightmap.Biome.Mountain, // 天気の差し替えは、範囲の中でも山にいる人だけ（RandomEvent.InEventBiome）
                m_startMessage = MsgStart,        // 予告の知らせ・地図の印の名前を兼ねる（RandomEvent.GetHudText）
                m_endMessage = MsgEnd,
                m_forceEnvironment = WarnEnv,
            };
            res.m_events.Add(_template);
            Plugin.Log.LogInfo(Tag + $"吹雪の器を RandEventSystem に足した（{res.m_events.Count} 件目・duration={ServerConfig.Num(_template.m_duration)}s range={ServerConfig.Num(_template.m_eventRange)}m）");
        }

        /// <summary>バニラの吹雪の天気の本体と霧の元の値を控える（天気は足さない）。</summary>
        public static void CaptureStorm(EnvMan em)
        {
            _storm = null;
            _stormFog = null;
            if (em == null || em.m_environments == null) return;
            foreach (EnvSetup e in em.m_environments)
                if (e != null && e.m_name == WarnEnv) { _storm = e; break; }
            if (_storm == null)
            {
                Plugin.Log.LogWarning(Tag + $"天気 '{WarnEnv}' が見つからない。白い闇の霧は濃くならない（吹雪のまま進む）");
                return;
            }
            _stormFog = new[] { _storm.m_fogDensityNight, _storm.m_fogDensityMorning, _storm.m_fogDensityDay, _storm.m_fogDensityEvening };
            Plugin.Log.LogInfo(Tag + $"天気 '{WarnEnv}' を控えた（霧 昼 {ServerConfig.Num(_storm.m_fogDensityDay)}・夜 {ServerConfig.Num(_storm.m_fogDensityNight)}" +
                               $" → 白い闇の中の端末だけ {ServerConfig.Num(MountainWhiteoutConfig.FogDensity.Value)}・凍える {(_storm.m_isFreezing ? 1 : 0)}・風 {ServerConfig.Num(_storm.m_windMin)}〜{ServerConfig.Num(_storm.m_windMax)}）");
        }

        public static bool StormCaptured() => _storm != null && _stormFog != null && _storm.m_isFreezing;

        /// <summary>
        /// 毎フレーム（端末だけ）。白い闇の中にいれば吹雪の霧を cfg の濃さへ、外なら元の値へ、少しずつ寄せる。
        /// EnvMan は遷移が済むと天気の本体をそのまま毎フレーム読む（EnvMan.SetEnv）ので、本体の値を動かせば霧が変わる。
        /// </summary>
        private static void UpdateFog(float dt)
        {
            if (_storm == null || _stormFog == null) return;
            bool inside = MountainWhiteoutConfig.IsOn() && LocalInWhiteout();
            float fog = MountainWhiteoutConfig.Fog;
            float[] cur = { _storm.m_fogDensityNight, _storm.m_fogDensityMorning, _storm.m_fogDensityDay, _storm.m_fogDensityEvening };
            for (int i = 0; i < 4; i++)
            {
                float want = inside ? Mathf.Max(fog, _stormFog[i]) : _stormFog[i];
                float rate = Mathf.Max(0.01f, Mathf.Abs(fog - _stormFog[i]) / 5f);   // 5秒ほどで濃くなり、5秒ほどで晴れる
                cur[i] = Mathf.MoveTowards(cur[i], want, rate * dt);
            }
            _storm.m_fogDensityNight = cur[0];
            _storm.m_fogDensityMorning = cur[1];
            _storm.m_fogDensityDay = cur[2];
            _storm.m_fogDensityEvening = cur[3];
        }

        // =========================================================== 今の吹雪
        /// <summary>今の器が吹雪なら返す（端末にはサーバーから2秒おきに届く）。</summary>
        public static RandomEvent Current()
        {
            RandEventSystem res = RandEventSystem.instance;
            RandomEvent cur = res != null ? res.GetCurrentRandomEvent() : null;
            return cur != null && cur.m_name == EventName ? cur : null;
        }

        public static bool IsWhiteout(RandomEvent cur) => cur != null && cur.m_time >= MountainWhiteoutConfig.Warn;

        /// <summary>
        /// その場所が白い闇に覆われているか（範囲の中・山・地下ではない・拠点の中ではない）。
        /// 拠点（その場所の拠点の値が BaseValueLimit 以上）は円の中でも覆わない＝門・地図・霜の耐性・霧がふだんどおり（収集は楽に）。
        /// </summary>
        public static bool Covers(RandomEvent cur, Vector3 pos)
        {
            if (!IsWhiteout(cur) || pos.y > 3000f) return false;
            if (Utils.DistanceXZ(pos, cur.m_pos) >= cur.m_eventRange) return false;
            WorldGenerator wg = WorldGenerator.instance;
            if (wg == null || (wg.GetBiome(pos) & Heightmap.Biome.Mountain) == 0) return false;
            return EffectArea.GetBaseValue(pos, 20f) < MountainWhiteoutConfig.BaseLimit;   // Player.GetBaseValue と同じ測り方（半径20m）
        }

        /// <summary>この端末のプレイヤーが白い闇の中にいるか（器が自分に働いていて、自分の位置が覆われている）。判定は Covers 1本にそろえる。</summary>
        public static bool LocalInWhiteout()
        {
            if (Time.time - _localAt < 0.25f && _localAt >= 0f) return _localIn;   // 凍えの判定と霧で毎フレーム呼ばれるので短く控える
            _localAt = Time.time;
            _localIn = false;
            if (!MountainWhiteoutConfig.IsOn()) return false;
            Player p = Player.m_localPlayer;
            RandomEvent cur = Current();
            if (p == null || p.IsDead() || !IsWhiteout(cur)) return false;
            RandEventSystem res = RandEventSystem.instance;
            if (res == null || res.GetActiveEvent() != cur) return false;   // 範囲の外か、ボス戦の器が優先されている
            _localIn = Covers(cur, p.transform.position);
            return _localIn;
        }

        public static bool PortalFrozen(Vector3 portalPos)
        {
            return MountainWhiteoutConfig.IsOn() && MountainWhiteoutConfig.Portal && Covers(Current(), portalPos);
        }

        // =========================================================== 凍え（Player.UpdateEnvStatusEffects の中の1か所を置き換える）
        private static bool HasFrostMod(List<HitData.DamageModPair> mods)
        {
            if (mods == null) return false;
            foreach (HitData.DamageModPair pair in mods)
                if (pair.m_type == HitData.DamageType.Frost
                    && (pair.m_modifier == HitData.DamageModifier.Resistant || pair.m_modifier == HitData.DamageModifier.VeryResistant
                        || pair.m_modifier == HitData.DamageModifier.Immune))
                    return true;
            return false;
        }

        /// <summary>霜に耐える防具と、霜の耐性の状態異常（蜂蜜酒など）の両方があるか。</summary>
        internal static bool HasArmorAndMead(Player p)
        {
            if (p == null || p.GetInventory() == null) return false;
            bool armor = false;
            foreach (ItemDrop.ItemData item in p.GetInventory().GetEquippedItems())
                if (item != null && item.m_shared != null && HasFrostMod(item.m_shared.m_damageModifiers)) { armor = true; break; }
            if (!armor) return false;
            foreach (StatusEffect se in p.GetSEMan().GetStatusEffects())
                if (se is SE_Stats stats && HasFrostMod(stats.m_mods)) return true;
            return false;
        }

        /// <summary>
        /// バニラの `damageModifiers.GetModifier(Frost)` の代わり。白い闇の中では霜の耐性を「なし」と答える。
        /// 判定の残り（焚き火・屋根・温泉の WarmCozyArea・EpicLoot の温もり）はバニラのまま効く。
        /// </summary>
        public static HitData.DamageModifier FrostForEnv(ref HitData.DamageModifiers mods, HitData.DamageType type)
        {
            HitData.DamageModifier m = mods.GetModifier(type);
            if (type != HitData.DamageType.Frost) return m;
            if (m != HitData.DamageModifier.Resistant && m != HitData.DamageModifier.VeryResistant &&
                m != HitData.DamageModifier.SlightlyResistant) return m;
            try
            {
                if (!MountainWhiteoutConfig.Frost || !LocalInWhiteout()) return m;
                if (MountainWhiteoutConfig.Both && HasArmorAndMead(Player.m_localPlayer)) return m;
            }
            catch (Exception e)
            {
                FirstN.Log("whiteout_frost", 3, Tag + "凍えの判定に失敗（バニラのまま）: " + e.Message);
                return m;
            }
            FrostOverrides++;
            if (FrostOverrides == 1) Plugin.Log.LogInfo(Tag + $"白い闇の中で霜の耐性（{m}）を「なし」と読ませた（1回目）");
            return HitData.DamageModifier.Normal;
        }

        // =========================================================== 地図
        public static void FilterPins(List<ZNet.PlayerInfo> list)
        {
            if (list == null || list.Count == 0 || !MountainWhiteoutConfig.IsOn() || !MountainWhiteoutConfig.Map) return;
            RandomEvent cur = Current();
            if (!IsWhiteout(cur)) return;
            if (LocalInWhiteout()) { list.Clear(); return; }
            list.RemoveAll(pi => Covers(cur, pi.m_position));
        }

        // =========================================================== 毎フレームの入口（ZNetScene.Update の後）
        public static void Tick()
        {
            if (ZNet.instance == null || MountainWhiteoutConfig.Enabled == null) return;
            if (ZNet.instance.IsServer()) ServerTick(Time.deltaTime);
            if (Player.m_localPlayer != null) UpdateFog(Time.deltaTime);
            if (Time.time < _nextTick) return;
            _nextTick = Time.time + 0.5f;

            UpdateTemplate();
            if (!MountainWhiteoutConfig.IsOn()) return;
            RandomEvent cur = Current();
            if (cur != null)
            {
                cur.m_eventRange = MountainWhiteoutConfig.R;
                if (cur.m_forceEnvironment != WarnEnv) cur.m_forceEnvironment = WarnEnv;
                // 🔴 端末の m_time はサーバーから2秒おきに届く（RandEventSystem.RPC_SetEvent）。白い闇への切り替えは端末ごとに最大2秒ほど遅れる
                if (LocalInWhiteout() && _announcedAt != cur.m_pos)
                {
                    _announcedAt = cur.m_pos;
                    if (MessageHud.instance != null) MessageHud.instance.ShowMessage(MessageHud.MessageType.Center, MsgWhiteout);
                    Plugin.Log.LogInfo(Tag + $"白い闇に入った（器の中心=({cur.m_pos.x:0},{cur.m_pos.z:0})・{ServerConfig.Num(cur.m_time)}s）");
                }
            }
            if (Time.time >= _nextWeight) { _nextWeight = Time.time + 5f; WriteLocalWeight(); }
        }

        private static void UpdateTemplate()
        {
            if (_template != null)
            {
                _template.m_duration = MountainWhiteoutConfig.Duration;
                _template.m_eventRange = MountainWhiteoutConfig.R;
            }
        }

        // =========================================================== プレイヤー側: 抽選の重み
        private static void WriteLocalWeight()
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            ZNetView nv = p.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            Vector3 pos = p.transform.position;
            // 候補＝山にいて、地下でも屋根の下でもなく、拠点から離れている人（吹雪の中心はこの人の足もと）
            bool ok = !p.IsDead() && (p.GetCurrentBiome() & Heightmap.Biome.Mountain) != 0 && !p.InInterior() && !p.InShelter() &&
                      pos.y < 3000f && p.GetBaseValue() < MountainWhiteoutConfig.BaseLimit;
            float w = ok ? 1f : 0f;
            ZDO zdo = nv.GetZDO();
            if (Mathf.Abs(zdo.GetFloat(KeyWeight, 0f) - w) > 0.001f) zdo.Set(KeyWeight, w);
        }

        // =========================================================== サーバー: 抽選・開始・終わりの見張り
        private static void ServerTick(float dt)
        {
            Watch();
            if (!MountainWhiteoutConfig.IsOn()) return;
            // ワールドの「襲撃の頻度」（Game.m_eventRate）をバニラと同じに効かせる: 0 なら起きない・間隔は ×rate・確率は ÷rate（RandEventSystem.UpdateRandomEvent）
            float rate = Game.m_eventRate;
            if (rate <= 0f) { _lotteryTimer = 0f; return; }
            _lotteryTimer += dt;
            if (_lotteryTimer < MountainWhiteoutConfig.Interval * 60f * rate) return;
            _lotteryTimer = 0f;
            Lottery(rate);
        }

        private static void Lottery(float rate)
        {
            RandEventSystem res = RandEventSystem.instance;
            if (res == null) return;
            if (res.GetCurrentRandomEvent() != null)
            {
                Plugin.Log.LogInfo(Tag + $"抽選: 別のイベント（{res.GetCurrentRandomEvent().m_name}）の最中なので見送り");
                return;
            }
            string key = MountainWhiteoutConfig.RequiredGlobalKey.Value?.Trim().ToLowerInvariant() ?? "";
            if (key.Length > 0 && !HasGlobalKey(key)) { Plugin.Log.LogInfo(Tag + $"抽選: 鍵 '{key}' が無いので見送り"); return; }

            var cands = new List<ZDO>();
            foreach (ZDO z in ZNet.instance.GetAllCharacterZDOS())
                if (z != null && z.GetFloat(KeyWeight, 0f) > 0f) cands.Add(z);
            if (cands.Count == 0) { Plugin.Log.LogInfo(Tag + "抽選: 拠点から離れて山の屋根の外にいる人がいないので見送り"); return; }
            float chance = Mathf.Clamp01(MountainWhiteoutConfig.ChanceNow / rate);
            float roll = UnityEngine.Random.value;
            if (roll >= chance)
            {
                Plugin.Log.LogInfo(Tag + $"抽選: 外れ（候補 {cands.Count} 人・確率 {ServerConfig.Num(chance)}・出目 {ServerConfig.Num(roll)}）");
                return;
            }
            ZDO target = cands[UnityEngine.Random.Range(0, cands.Count)];
            Plugin.Log.LogInfo(Tag + $"抽選: 当たり（候補 {cands.Count} 人・確率 {ServerConfig.Num(chance)}・出目 {ServerConfig.Num(roll)}）");
            StartStorm(target.GetPosition(), "抽選");
        }

        private static bool HasGlobalKey(string key)
        {
            List<string> keys = ZoneSystem.instance != null ? ZoneSystem.instance.GetGlobalKeys() : null;
            if (keys == null) return false;
            foreach (string k in keys)
                if (k != null && (k == key || k.StartsWith(key + " ", StringComparison.Ordinal))) return true;
            return false;
        }

        /// <summary>サーバーだけ。器を始める（場所は狙われた人の足もと）。</summary>
        public static bool StartStorm(Vector3 at, string why)
        {
            RandEventSystem res = RandEventSystem.instance;
            if (res == null) return false;
            RandomEvent other = res.GetCurrentRandomEvent();
            if (other != null)
            {
                // SetRandomEvent は今のイベントを確かめずに置き換える（モデルの襲撃・バニラの襲撃・走っている吹雪を黙って切ってしまう）
                Plugin.Log.LogInfo(Tag + $"吹雪を始めなかった（{why}・{(other.m_name == EventName ? "もう吹雪の最中" : "別のイベント " + other.m_name + " の最中")}）");
                return false;
            }
            if (!res.HaveEvent(EventName)) { Plugin.Log.LogWarning(Tag + $"吹雪を始めなかった（{why}・器が無い）"); return false; }
            _members.Clear();
            res.SetRandomEventByName(EventName, at);
            RandomEvent cur = Current();
            if (cur != null)
            {
                cur.m_duration = MountainWhiteoutConfig.Duration;
                cur.m_eventRange = MountainWhiteoutConfig.R;
                cur.m_forceEnvironment = WarnEnv;
            }
            Plugin.Log.LogInfo(Tag + $"吹雪を始めた（{why}・場所=({at.x:0},{at.y:0},{at.z:0})・器={(cur != null ? cur.m_name : "なし")}" +
                               $"・予告 {ServerConfig.Num(MountainWhiteoutConfig.Warn)}s・全体 {ServerConfig.Num(MountainWhiteoutConfig.Duration)}s・半径 {ServerConfig.Num(MountainWhiteoutConfig.R)}m）");
            return cur != null;
        }

        private static bool Alive(ZDO z) => z != null && !z.GetBool(ZDOVars.s_dead);

        /// <summary>サーバーだけ。吹雪が続いている間は場所と時間を控え、器が消えたら時間どおりの終わりかを見て荷を頼む。</summary>
        private static void Watch()
        {
            RandomEvent cur = Current();
            if (cur != null)
            {
                _tracking = true;
                _trackPos = cur.m_pos;
                _trackRange = cur.m_eventRange;
                _trackTime = cur.m_time;
                _trackDur = cur.m_duration;
                // 白い闇が始まった最初の見回りで、範囲の中にいる生きた人を覚える（荷を受け取れるのはこの人たちだけ）
                if (IsWhiteout(cur) && _members.Count == 0)
                {
                    foreach (ZDO z in ZNet.instance.GetAllCharacterZDOS())
                        if (Alive(z) && Covers(cur, z.GetPosition())) _members.Add(z.m_uid);
                    if (_members.Count == 0) _members.Add(ZDOID.None);   // 誰もいなかった（もう数え直さない）
                    Plugin.Log.LogInfo(Tag + $"白い闇が始まった（中にいた人 {(_members.Contains(ZDOID.None) ? 0 : _members.Count)} 人）");
                }
                return;
            }
            if (!_tracking) return;
            _tracking = false;
            bool natural = _trackDur > 0f && _trackTime >= _trackDur - 3f;
            if (!natural)
            {
                LastEnd = $"途中で終わった（{ServerConfig.Num(_trackTime)}/{ServerConfig.Num(_trackDur)}s）";
                Plugin.Log.LogInfo(Tag + $"吹雪が{LastEnd}。荷は出さない");
                return;
            }
            if (!MountainWhiteoutConfig.IsOn() || !MountainWhiteoutConfig.Cache)
            {
                LastEnd = "時間どおりに終わった（荷は無効）";
                Plugin.Log.LogInfo(Tag + "吹雪が" + LastEnd);
                return;
            }
            // 生き残り＝白い闇の始まりに中にいて、今も生きていて、範囲の中の山にいる人（後から入った人・死んで生き返った人は ZDO が別なので入らない）
            var survivors = new List<KeyValuePair<float, long>>();
            foreach (ZDO z in ZNet.instance.GetAllCharacterZDOS())
            {
                if (!Alive(z) || !_members.Contains(z.m_uid)) continue;
                Vector3 p = z.GetPosition();
                if (p.y > 3000f || Utils.DistanceXZ(p, _trackPos) >= _trackRange) continue;
                WorldGenerator wg = WorldGenerator.instance;
                if (wg != null && (wg.GetBiome(p) & Heightmap.Biome.Mountain) == 0) continue;
                survivors.Add(new KeyValuePair<float, long>(Utils.DistanceXZ(p, _trackPos), z.GetOwner()));
            }
            _members.Clear();
            if (survivors.Count == 0)
            {
                LastEnd = "時間どおりに終わった（範囲の中に生き残った人なし）";
                Plugin.Log.LogInfo(Tag + "吹雪が" + LastEnd + "。荷は出さない");
                return;
            }
            survivors.Sort((a, b) => a.Key.CompareTo(b.Key));
            _cacheQueue.Clear();
            foreach (var s in survivors) _cacheQueue.Add(s.Value);
            _cacheCenter = _trackPos;
            _cacheRange = _trackRange;
            LastEnd = $"時間どおりに終わった（生き残り {survivors.Count} 人・荷を頼んだ相手={_cacheQueue[0]}）";
            Plugin.Log.LogInfo(Tag + "吹雪が" + LastEnd);
            AskNextCache();
        }

        /// <summary>サーバーだけ。荷を頼む順の先頭の人に頼む（辞退されたら次へ）。</summary>
        private static void AskNextCache()
        {
            if (_cacheQueue.Count == 0) { Plugin.Log.LogInfo(Tag + "荷を受け取れる人がいなくなった。荷は出さない"); return; }
            long who = _cacheQueue[0];
            _cacheQueue.RemoveAt(0);
            if (ZRoutedRpc.instance != null) ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, RpcCache, _cacheCenter, who);
        }

        /// <summary>コマンドの RPC を通してよい相手か（サーバー自身か管理者。バニラの RPC_ConsoleStartRandomEvent と同じ確かめ方）。</summary>
        private static bool Allowed(long sender)
        {
            if (sender == ZNet.GetUID()) return true;
            ZNetPeer peer = ZNet.instance.GetPeer(sender);
            if (peer != null && peer.m_socket != null && ZNet.instance.IsAdmin(peer.m_socket.GetHostName())) return true;
            if (peer != null) ZNet.instance.RemotePrint(peer.m_rpc, "everheim_whiteout: 管理者ではない");
            Plugin.Log.LogInfo(Tag + $"管理者でない相手（{sender}）からの吹雪のコマンドを断った");
            return false;
        }

        // =========================================================== RPC
        public static void RegisterRpcs()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.Register<Vector3>(RpcForce, RPC_Force);
            ZRoutedRpc.instance.Register(RpcEnd, new Action<long>(RPC_End));
            ZRoutedRpc.instance.Register<Vector3, long>(RpcCache, RPC_Cache);
            ZRoutedRpc.instance.Register<Vector3>(RpcCacheNo, RPC_CacheNo);
        }

        private static void RPC_Force(long sender, Vector3 at)
        {
            if (!ZNet.instance.IsServer() || !Allowed(sender)) return;
            StartStorm(at, "コマンド");
        }

        private static void RPC_CacheNo(long sender, Vector3 center)
        {
            if (!ZNet.instance.IsServer() || (center - _cacheCenter).sqrMagnitude > 1f) return;
            Plugin.Log.LogInfo(Tag + $"荷を頼んだ相手（{sender}）が範囲の外か倒れていた。次の人へ回す");
            AskNextCache();
        }

        private static void RPC_End(long sender)
        {
            if (!ZNet.instance.IsServer() || !Allowed(sender)) return;
            RandEventSystem res = RandEventSystem.instance;
            if (Current() != null) res.ResetRandomEvent();
            Plugin.Log.LogInfo(Tag + "サーバー: コマンドで吹雪を止めた");
        }

        private static void RPC_Cache(long sender, Vector3 center, long spawner)
        {
            if (spawner != ZNet.GetUID()) return;
            Player p = Player.m_localPlayer;
            float range = MountainWhiteoutConfig.R;
            if (p == null || p.IsDead() || Utils.DistanceXZ(p.transform.position, center) > range + 20f)
            {
                // 頼まれた間に倒れたか、範囲の外へ出た → サーバーへ辞退を返し、次の人へ回してもらう
                if (ZRoutedRpc.instance != null) ZRoutedRpc.instance.InvokeRoutedRPC(RpcCacheNo, center);
                return;
            }
            Vector3 fwd = p.transform.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            GameObject go = SpawnCache(p.transform.position + fwd.normalized * 6f);
            if (go != null && MessageHud.instance != null) MessageHud.instance.ShowMessage(MessageHud.MessageType.Center, MsgCache);
        }

        /// <summary>荷（宝箱）を地面に出して印を付ける。出した端末が持ち主（中身もこの端末で入る）。</summary>
        public static GameObject SpawnCache(Vector3 near)
        {
            string name = MountainWhiteoutConfig.CachePrefab.Value?.Trim() ?? "";
            GameObject prefab = ZNetScene.instance != null && name.Length > 0 ? ZNetScene.instance.GetPrefab(name) : null;
            if (prefab == null || prefab.GetComponent<Container>() == null)
            {
                Plugin.Log.LogWarning(Tag + $"荷の入れ物 '{name}' が見つからない（Container が無い）。荷は出さない");
                return null;
            }
            Vector3 pos = near + new Vector3(UnityEngine.Random.Range(-1.5f, 1.5f), 0f, UnityEngine.Random.Range(-1.5f, 1.5f));
            if (ZoneSystem.instance != null) pos.y = ZoneSystem.instance.GetGroundHeight(pos) + 0.05f;
            GameObject go = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f));
            ZNetView nv = go.GetComponent<ZNetView>();
            if (nv != null && nv.IsValid()) nv.GetZDO().Set(KeyCache, true);
            Container c = go.GetComponent<Container>();
            if (c != null) c.m_autoDestroyEmpty = true;
            Plugin.Log.LogInfo(Tag + $"荷を出した（{name}・({pos.x:0},{pos.y:0},{pos.z:0})・中身 {(c != null && c.GetInventory() != null ? c.GetInventory().NrOfItems() : -1)} 種）");
            return go;
        }

        /// <summary>サーバーかホストが、吹雪とモデルの襲撃の最中にバニラの襲撃の抽選を見送るか。</summary>
        public static bool HoldsVanillaRaid()
        {
            if (MountainWhiteoutConfig.HoldVanillaRaids == null || !MountainWhiteoutConfig.HoldVanillaRaids.Value) return false;
            RandEventSystem res = RandEventSystem.instance;
            RandomEvent cur = res != null ? res.GetCurrentRandomEvent() : null;
            if (cur == null || (cur.m_name != EventName && cur.m_name != ModerRaidEvent)) return false;
            Plugin.Log.LogInfo(Tag + $"バニラの襲撃の抽選を見送った（{cur.m_name} の最中・{ServerConfig.Num(cur.m_time)}/{ServerConfig.Num(cur.m_duration)}s）");
            return true;
        }

        /// <summary>起動時に1回、バニラの凍え・寒さの値をログに出す（設計の前提＝凍え 1秒に −1 の裏取り）。</summary>
        public static void LogColdEffects()
        {
            if (ObjectDB.instance == null) return;
            foreach (int hash in new[] { SEMan.s_statusEffectFreezing, SEMan.s_statusEffectCold })
            {
                SE_Stats se = ObjectDB.instance.GetStatusEffect(hash) as SE_Stats;
                if (se == null) continue;
                Plugin.Log.LogInfo(Tag + $"バニラの {se.name}: 1回 {ServerConfig.Num(se.m_healthPerTick)}（{ServerConfig.Num(se.m_tickInterval)}秒おき）" +
                                   $"・HP の回復 ×{ServerConfig.Num(se.m_healthRegenMultiplier)}・スタミナの回復 ×{ServerConfig.Num(se.m_staminaRegenMultiplier)}");
            }
        }

        // =========================================================== コンソール
        public static void Install()
        {
            new Terminal.ConsoleCommand("everheim_whiteout",
                "[start|status|end] start=自分の近くで吹雪を起こす / status=器・段・自分の重み / end=吹雪を止める",
                Command, isCheat: true);
            Plugin.Log.LogInfo(Tag + "コンソールコマンド everheim_whiteout を足した");
        }

        private static void Command(Terminal.ConsoleEventArgs args)
        {
            string sub = args.Length > 1 ? args[1].ToLowerInvariant() : "status";
            Player p = Player.m_localPlayer;
            if (sub == "start")
            {
                if (p == null) { args.Context.AddString("プレイヤーがいない"); return; }
                if (ZNet.instance.IsServer())
                    args.Context.AddString(StartStorm(p.transform.position, "コマンド") ? "吹雪を始めた" : "吹雪を始めなかった（別のイベントか吹雪の最中。ログを見る）");
                else
                {
                    ZRoutedRpc.instance.InvokeRoutedRPC(RpcForce, p.transform.position);
                    args.Context.AddString("吹雪を頼んだ（管理者だけ通る）");
                }
                return;
            }
            if (sub == "end")
            {
                if (ZNet.instance.IsServer()) RPC_End(ZNet.GetUID());
                else ZRoutedRpc.instance.InvokeRoutedRPC(RpcEnd);
                args.Context.AddString("吹雪を止めるよう頼んだ");
                return;
            }
            RandomEvent cur = Current();
            args.Context.AddString($"器: {(cur != null ? $"{cur.m_name} {ServerConfig.Num(cur.m_time)}/{ServerConfig.Num(cur.m_duration)}s 中心=({cur.m_pos.x:0},{cur.m_pos.z:0}) 半径 {ServerConfig.Num(cur.m_eventRange)}m 天気={cur.m_forceEnvironment}" : "なし")}");
            args.Context.AddString($"白い闇の中: {(LocalInWhiteout() ? 1 : 0)}・耐性を読み替えた回数 {FrostOverrides}・最後の終わり: {(LastEnd.Length > 0 ? LastEnd : "-")}");
            if (p != null)
            {
                ZNetView nv = p.GetComponent<ZNetView>();
                float w = nv != null && nv.IsValid() ? nv.GetZDO().GetFloat(KeyWeight, 0f) : 0f;
                args.Context.AddString($"自分の重み {ServerConfig.Num(w)}（地域 {p.GetCurrentBiome()}・拠点の値 {p.GetBaseValue()}・屋根の下 {(p.InShelter() ? 1 : 0)}）");
            }
        }
    }

    // ================================================================= 自己検査（専用サーバーだけ・複製で使う）
    internal static class MountainWhiteoutSelfTest
    {
        private static Vector3 _origin;
        private static int _step = -1;
        private static float _at, _readyAt, _lastWait;
        private static bool _ok = true;
        private static readonly List<string> _notes = new List<string>();
        private static Container _box;

        /// <summary>cfg の WhiteoutSelfTest か、config フォルダの目印のファイル `everheim_whiteout_selftest`（cfg は複製の起動で書き直されることがある）。</summary>
        private static bool Wanted()
        {
            if (MountainWhiteoutConfig.SelfTest != null && MountainWhiteoutConfig.SelfTest.Value) return true;
            try
            {
                // 目印のファイルは読んだら消す（置き忘れて本番の起動で走らないように）
                string mark = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "everheim_whiteout_selftest");
                if (!System.IO.File.Exists(mark)) return false;
                System.IO.File.Delete(mark);
                return true;
            }
            catch { return false; }
        }

        /// <summary>🔴 本物のプレイヤーが繋いでいたら走らせない（吹雪と荷がその人に当たる）。途中で来たら吹雪を止めて中止する。</summary>
        private static bool SomeoneConnected() => ZNet.instance != null && ZNet.instance.GetPeers().Count > 0;

        private static void Log(string s) => Plugin.Log.LogInfo(MountainWhiteout.Tag + "selftest " + s);
        private static void Check(bool cond, string what)
        {
            if (!cond) _ok = false;
            _notes.Add((cond ? "OK " : "NG ") + what);
            Log((cond ? "OK " : "NG ") + what);
        }

        /// <summary>中心から外へ回りながら、山の地点を探す（WorldGenerator は計算だけなので、ゾーンを読み込まなくてよい）。</summary>
        private static bool FindMountain(out Vector3 at)
        {
            at = Vector3.zero;
            WorldGenerator wg = WorldGenerator.instance;
            if (wg == null) return false;
            for (float r = 500f; r <= 8000f; r += 250f)
                for (float a = 0f; a < 360f; a += 10f)
                {
                    Vector3 p = new Vector3(Mathf.Cos(a * Mathf.Deg2Rad) * r, 0f, Mathf.Sin(a * Mathf.Deg2Rad) * r);
                    if (wg.GetBiome(p) != Heightmap.Biome.Mountain) continue;
                    // 半径の中がほぼ山であること（端だと「範囲の中の山」の確かめがぶれる）
                    bool allMountain = true;
                    foreach (Vector3 o in new[] { new Vector3(40f, 0f, 0f), new Vector3(-40f, 0f, 0f), new Vector3(0f, 0f, 40f), new Vector3(0f, 0f, -40f) })
                        if (wg.GetBiome(p + o) != Heightmap.Biome.Mountain) { allMountain = false; break; }
                    if (!allMountain) continue;
                    at = p;
                    return true;
                }
            return false;
        }

        public static void Tick()
        {
            if (_step == 99) return;
            if (_step == -1 && !Wanted()) { _step = 99; return; }
            if (ZNet.instance == null || ZNetScene.instance == null || ZoneSystem.instance == null || RandEventSystem.instance == null) return;
            if (!ZNet.instance.IsDedicated()) { _step = 99; return; }
            if (SomeoneConnected())
            {
                Check(false, "接続している人がいるので中止（自己検査は誰も繋いでいない複製で回す）");
                if (MountainWhiteout.Current() != null) RandEventSystem.instance.ResetRandomEvent();
                Finish();
                return;
            }
            try { Step(); }
            catch (Exception e) { _ok = false; Log("中止: " + e); Finish(); }
        }

        private static void Step()
        {
            if (_step >= 0 && _step < 4) ZNet.instance.SetReferencePosition(_origin);
            float t = Time.realtimeSinceStartup;
            switch (_step)
            {
                case -1:
                    if (!FindMountain(out _origin)) { _step = 0; Check(false, "山の地点が見つからない"); Finish(); return; }
                    _step = 0; _readyAt = t;
                    Log($"始める（山の地点 ({_origin.x:0},{_origin.z:0})・ゾーンの読み込みを待つ）");
                    return;
                case 0:
                    if (!ZoneSystem.instance.IsZoneLoaded(_origin))
                    {
                        if (t - _lastWait >= 15f) { _lastWait = t; Log($"待っている {t - _readyAt:0}s"); }
                        if (t - _readyAt > 300f) { Check(false, "ゾーンが300秒で読み込まれない"); Finish(); }
                        return;
                    }
                    _step = 1; _at = t; return;
                case 1:
                {
                    if (t - _at < 3f) return;
                    float g = ZoneSystem.instance.GetGroundHeight(_origin);
                    _origin.y = g;
                    Check(RandEventSystem.instance.HaveEvent(MountainWhiteout.EventName), "器が RandEventSystem にある");
                    Check(MountainWhiteoutPatches.FrostReplaced == 1, $"凍えの判定の霜の耐性の読み取りを置き換えた（{MountainWhiteoutPatches.FrostReplaced} か所）");
                    Check(MountainWhiteout.StormCaptured(), "吹雪の天気を控えた（凍える・霧を濃くする先がある）");
                    MountainWhiteout.StartStorm(_origin, "selftest");
                    RandomEvent cur = MountainWhiteout.Current();
                    Check(cur != null, "器が始まった");
                    if (cur == null) { Finish(); return; }
                    Check(!MountainWhiteout.Covers(cur, _origin), "予告の間は白い闇ではない");
                    Check(!MountainWhiteout.PortalFrozen(_origin), "予告の間は門が動く");
                    cur.m_time = MountainWhiteoutConfig.Warn + 1f;
                    Check(MountainWhiteout.Covers(cur, _origin), "予告の後は中心が白い闇に覆われる");
                    Check(MountainWhiteout.PortalFrozen(_origin + new Vector3(10f, 0f, 0f)), "白い闇の中の門は凍る");
                    Check(!MountainWhiteout.PortalFrozen(_origin + new Vector3(cur.m_eventRange + 30f, 0f, 0f)), "範囲の外の門は動く");
                    var list = new List<ZNet.PlayerInfo>
                    {
                        new ZNet.PlayerInfo { m_name = "inside", m_position = _origin + new Vector3(5f, 0f, 5f) },
                        new ZNet.PlayerInfo { m_name = "outside", m_position = _origin + new Vector3(cur.m_eventRange + 50f, 0f, 0f) },
                    };
                    MountainWhiteout.FilterPins(list);
                    Check(list.Count == 1 && list[0].m_name == "outside", $"地図: 中の人は映らず、外の人は映る（残り {list.Count} 人）");
                    _box = null;
                    GameObject go = MountainWhiteout.SpawnCache(_origin + new Vector3(3f, 0f, 3f));
                    _box = go != null ? go.GetComponent<Container>() : null;
                    Check(_box != null && _box.GetInventory() != null && _box.GetInventory().NrOfItems() > 0,
                        $"荷が出て中身が入った（{(_box != null && _box.GetInventory() != null ? _box.GetInventory().NrOfItems() : -1)} 種）");
                    ZNetView nv = go != null ? go.GetComponent<ZNetView>() : null;
                    Check(nv != null && nv.IsValid() && nv.GetZDO().GetBool(MountainWhiteout.KeyCache), "荷に印が付いた");
                    if (_box != null) _box.GetInventory().RemoveAll();
                    _step = 2; _at = t; return;
                }
                case 2:
                {
                    if (t - _at < 3f) return;
                    Check(_box == null, "空にした荷が消えた（1秒ごとの見回りで）");
                    RandomEvent cur = MountainWhiteout.Current();
                    if (cur != null) cur.m_time = cur.m_duration - 1f;
                    Log("時間どおりの終わりを待つ");
                    _step = 3; _at = t; return;
                }
                case 3:
                {
                    if (MountainWhiteout.Current() != null && t - _at < 10f) return;
                    Check(MountainWhiteout.Current() == null, "器が閉じた");
                    Check(MountainWhiteout.LastEnd.StartsWith("時間どおりに終わった", StringComparison.Ordinal),
                        $"時間どおりの終わりと見分けた（{MountainWhiteout.LastEnd}）");
                    _notes.Add("未検証 凍え・門・地図のプレイヤー側（人がいない）・霧の見た目");
                    Finish();
                    return;
                }
            }
        }

        public static void HoldReference()
        {
            if (_step >= 0 && _step < 4 && ZNet.instance != null) ZNet.instance.SetReferencePosition(_origin);
        }

        private static void Finish()
        {
            _step = 99;
            Log($"done ok={(_ok ? 1 : 0)} | {string.Join(" / ", _notes)}");
        }
    }

    // ================================================================= Harmony
    internal static class MountainWhiteoutPatches
    {
        /// <summary>何か所置き換えたか（起動ログと自己検査に使う。1 でなければ置き換えない）。</summary>
        public static int FrostReplaced = -1;
    }

    [HarmonyPatch(typeof(RandEventSystem), "Awake")]
    public static class RandEventSystem_Awake_MountainWhiteout
    {
        private static void Postfix(RandEventSystem __instance)
        {
            // 🔴 手元の Enabled に関係なく器は足す（バニラの抽選には出ない）。手元で false の端末に器が無いと、サーバーが始めた吹雪がその端末だけ起きない。
            try { MountainWhiteout.ResetState(); if (MountainWhiteoutConfig.Enabled != null) MountainWhiteout.AddTemplate(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(MountainWhiteout.Tag + "器を足せなかった: " + e); }
        }
    }

    [HarmonyPatch(typeof(EnvMan), "Awake")]
    public static class EnvMan_Awake_MountainWhiteout
    {
        private static void Postfix(EnvMan __instance)
        {
            try { if (MountainWhiteoutConfig.Enabled != null) MountainWhiteout.CaptureStorm(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(MountainWhiteout.Tag + "吹雪の天気を控えられなかった: " + e); }
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    public static class Game_Start_MountainWhiteout
    {
        private static void Postfix()
        {
            try { MountainWhiteout.RegisterRpcs(); }
            catch (Exception e) { Plugin.Log.LogWarning(MountainWhiteout.Tag + "RPC を登録できなかった: " + e); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_MountainWhiteout
    {
        private static void Postfix()
        {
            try { MountainWhiteout.LogColdEffects(); }
            catch (Exception e) { FirstN.Log("whiteout_cold", 1, MountainWhiteout.Tag + "凍えの値を読めなかった: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_MountainWhiteout
    {
        private static void Postfix()
        {
            try { MountainWhiteout.Tick(); MountainWhiteoutSelfTest.Tick(); }
            catch (Exception e) { FirstN.Log("whiteout_tick", 3, MountainWhiteout.Tag + "毎フレームの処理に失敗: " + e); }
        }
    }

    [HarmonyPatch(typeof(Game), "FixedUpdate")]
    public static class Game_FixedUpdate_MountainWhiteoutSelfTest
    {
        private static void Postfix() => MountainWhiteoutSelfTest.HoldReference();
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    public static class Terminal_InitTerminal_MountainWhiteout
    {
        private static void Postfix()
        {
            try { MountainWhiteout.Install(); }
            catch (Exception e) { Plugin.Log.LogWarning(MountainWhiteout.Tag + "コンソールコマンドを足せなかった: " + e.Message); }
        }
    }

    /// <summary>凍えの判定の中の `damageModifiers.GetModifier(Frost)`（1か所）を MountainWhiteout.FrostForEnv に置き換える。</summary>
    [HarmonyPatch(typeof(Player), "UpdateEnvStatusEffects")]
    public static class Player_UpdateEnvStatusEffects_MountainWhiteout
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var codes = new List<CodeInstruction>(instructions);
            var getModifier = AccessTools.Method(typeof(HitData.DamageModifiers), nameof(HitData.DamageModifiers.GetModifier));
            var hits = new List<int>();
            for (int i = 0; i < codes.Count; i++)
                if (getModifier != null && codes[i].Calls(getModifier))
                    hits.Add(i);
            if (hits.Count != 1 || getModifier == null)
            {
                MountainWhiteoutPatches.FrostReplaced = 0;
                Plugin.Log.LogWarning(MountainWhiteout.Tag + $"UpdateEnvStatusEffects の GetModifier が {hits.Count} か所（1 を想定）。白い闇でも霜の耐性はバニラのまま効く");
                return codes;
            }
            // ldloca V_0; ldc.i4.s 64; call GetModifier → 同じ引数のまま call FrostForEnv(ref DamageModifiers, DamageType)。ラベルは命令に付いたまま残る
            codes[hits[0]].opcode = OpCodes.Call;
            codes[hits[0]].operand = AccessTools.Method(typeof(MountainWhiteout), nameof(MountainWhiteout.FrostForEnv));
            MountainWhiteoutPatches.FrostReplaced = 1;
            Plugin.Log.LogInfo(MountainWhiteout.Tag + "UpdateEnvStatusEffects の霜の耐性の読み取りを置き換えた（1 か所）");
            return codes;
        }
    }

    /// <summary>白い闇の中の門からは出られない（入ってくるのは止めない）。</summary>
    [HarmonyPatch(typeof(TeleportWorld), nameof(TeleportWorld.Teleport))]
    public static class TeleportWorld_Teleport_MountainWhiteout
    {
        private static readonly System.Reflection.MethodInfo TargetFound = AccessTools.Method(typeof(TeleportWorld), "TargetFound");

        private static bool Prefix(TeleportWorld __instance, Player __0)
        {
            try
            {
                if (__instance == null || !MountainWhiteout.PortalFrozen(__instance.transform.position)) return true;
                // つながっていない門はバニラが黙って抜ける（TeleportWorld.Teleport の最初の TargetFound）。そこで「凍った」と出さない
                if (TargetFound != null && !(bool)TargetFound.Invoke(__instance, null)) return true;
                if (__0 != null) __0.Message(MessageHud.MessageType.Center, MountainWhiteout.MsgPortal);
                FirstN.Log("whiteout_portal", 3, MountainWhiteout.Tag + "白い闇の中の門で転送を止めた");
                return false;
            }
            catch (Exception e)
            {
                FirstN.Log("whiteout_portal_err", 3, MountainWhiteout.Tag + "門の判定に失敗（バニラのまま）: " + e.Message);
                return true;
            }
        }
    }

    /// <summary>地図の仲間の印を作り直す間だけ、ZNet.GetOtherPublicPlayers の結果から白い闇の中の人を除く。</summary>
    [HarmonyPatch(typeof(Minimap), "UpdatePlayerPins")]
    public static class Minimap_UpdatePlayerPins_MountainWhiteout
    {
        private static void Prefix() => MountainWhiteout.InPinUpdate = true;
        private static Exception Finalizer(Exception __exception)
        {
            MountainWhiteout.InPinUpdate = false;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(ZNet), nameof(ZNet.GetOtherPublicPlayers))]
    public static class ZNet_GetOtherPublicPlayers_MountainWhiteout
    {
        private static void Postfix(List<ZNet.PlayerInfo> __0)
        {
            if (!MountainWhiteout.InPinUpdate) return;
            try { MountainWhiteout.FilterPins(__0); }
            catch (Exception e) { FirstN.Log("whiteout_map", 3, MountainWhiteout.Tag + "地図の印の絞り込みに失敗（バニラのまま）: " + e.Message); }
        }
    }

    /// <summary>
    /// 吹雪の荷（印つき）は、空になったら消す。印は ZDO にあるので、持ち主が替わっても効く。
    /// 🔴 バニラの m_autoDestroyEmpty だけでは足りない: CheckForChanges は Load() が「版が変わった」と返したときしか空を見ず、
    ///    持ち主が自分で取り出した分は Save() が版を控え直すので、閉じた後も空のまま残る筋がある。
    ///    だからバニラの見回りの後で、持ち主・使っていない・一度は読み込んだ（m_lastRevision が初期値でない）・空、なら消す。
    /// </summary>
    [HarmonyPatch(typeof(Container), "CheckForChanges")]
    public static class Container_CheckForChanges_MountainWhiteout
    {
        private static void Postfix(Container __instance, ZNetView ___m_nview, uint ___m_lastRevision)
        {
            if (__instance == null || ___m_nview == null || !___m_nview.IsValid() || !___m_nview.IsOwner()) return;
            if (___m_lastRevision == uint.MaxValue || __instance.IsInUse()) return;
            if (!___m_nview.GetZDO().GetBool(MountainWhiteout.KeyCache)) return;
            Inventory inv = __instance.GetInventory();
            if (inv == null || inv.NrOfItems() > 0) return;
            FirstN.Log("whiteout_cache_gone", 3, MountainWhiteout.Tag + "空になった荷を消した");
            ___m_nview.Destroy();
        }
    }

    /// <summary>Everheim の吹雪とモデルの襲撃の最中は、バニラの襲撃の抽選を見送る（バニラは今のイベントを確かめずに置き換える）。</summary>
    [HarmonyPatch(typeof(RandEventSystem), nameof(RandEventSystem.StartRandomEvent))]
    public static class RandEventSystem_StartRandomEvent_MountainWhiteout
    {
        private static bool Prefix()
        {
            try { return !MountainWhiteout.HoldsVanillaRaid(); }
            catch (Exception e) { FirstN.Log("whiteout_hold", 3, MountainWhiteout.Tag + "襲撃の見送りの判定に失敗（バニラのまま）: " + e.Message); return true; }
        }
    }

    /// <summary>
    /// 単独で起きるイベント（m_standaloneInterval > 0）は StartRandomEvent を通らず SetRandomEvent を直接呼ぶ（RandEventSystem.UpdateRandomEvent）。
    /// サーバーだけ、吹雪とモデルの襲撃の最中に「別のイベントへの置き換え」を止める（終わらせる null と、同じ名前は通す）。
    /// 🔴 端末の RPC_SetEvent も SetRandomEvent を通るので、端末では止めない（止めるとサーバーとずれる）。
    /// </summary>
    [HarmonyPatch(typeof(RandEventSystem), "SetRandomEvent", new[] { typeof(RandomEvent), typeof(Vector3) })]
    public static class RandEventSystem_SetRandomEvent_MountainWhiteout
    {
        private static bool Prefix(RandEventSystem __instance, RandomEvent __0)
        {
            try
            {
                if (__0 == null || ZNet.instance == null || !ZNet.instance.IsServer()) return true;
                RandomEvent cur = __instance.GetCurrentRandomEvent();
                if (cur == null || cur.m_name == __0.m_name || !MountainWhiteout.HoldsVanillaRaid()) return true;
                FirstN.Log("whiteout_hold_set", 5, MountainWhiteout.Tag + $"{cur.m_name} の最中に {__0.m_name} への置き換えを止めた");
                return false;
            }
            catch (Exception e) { FirstN.Log("whiteout_hold_set_err", 3, MountainWhiteout.Tag + "置き換えの判定に失敗（バニラのまま）: " + e.Message); return true; }
        }
    }
}
