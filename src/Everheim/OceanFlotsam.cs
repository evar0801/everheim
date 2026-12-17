using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 190_OceanFlotsam — 海の漂流物（設計 docs/design/ocean_design.md §4）。
    /// 航海中、船の前方に積み荷の箱（バニラの `CargoCrate`＝船が沈んだときに浮かぶ箱）が流れてくる。
    /// 中身は倒したボスの数（ワールド共通の defeated_* キー）で決まる段の表から引く。ときどき罠で、開けると海蛇が出る。
    /// 嵐（ThunderStorm）の間は、流れてくる回数・中身・罠がどれも増える（危ないが実入りがよい）。
    ///
    /// 仕組み（assembly_valheim 1.0.17 を逆コンパイルして確認・2026-10-30）:
    ///   ・`Ship.GetLocalShip()` は手元のプレイヤーが乗っている船（`OnTriggerEnter` で `s_currentShips` に入る）。
    ///     出すのは**その船の持ち主の端末だけ**（`Ship.IsOwner()`）＝1隻に1人。乗っている全員が出すと箱が人数分になる。
    ///   ・箱は手元で `Instantiate` する（新しい ZDO の持ち主は自分）。`GetInventory().AddItem` で入れると
    ///     `OnContainerChanged` → `Save()` が ZDO の `s_items`（バイト列）へ書く。
    ///   ・開ける要求 `RPC_RequestOpen` は**持ち主の端末で**走り、持ち主を開けた人へ移してから返事を送る。
    ///     罠はその前置きで（まだ持ち主のうちに）印を「済み」にして海蛇を出す＝1つの箱で1回しか出ない。
    ///   ・空になった箱は `m_autoDestroyEmpty` で消える（`Container.CheckForChanges`・1秒ごと・持ち主だけ）。
    ///   ・手つかずの箱は、持ち主の端末が寿命（既定 600 秒）で消す。プレイヤーの品が入っていたら消さずに管理を外す
    ///     （QuickStack などで自分の品を入れた人の物を消さない）。
    ///   ・誰も近くにいない箱はサーバーが持ち主を 0 に外す（`ZDOMan.ReleaseNearbyZDOS`）。その箱は、中身のバイト列が
    ///     出したときのままなら、サーバーが `OrphanSeconds`（既定 3600 秒）で消す。
    /// 🔴 船が壊れたときのバニラの積み荷の箱（同じ `CargoCrate`）は、Everheim の印（`evh_fl_t`）が無いので一切触らない。
    /// </summary>
    internal static class OceanFlotsamConfig
    {
        public const string Section = "190_OceanFlotsam";

        /// <summary>既定の中身の表。`品:最小-最大:重み:段の始め-段の終わり`（段の終わりを省くと最後の段まで）。段＝倒したボスの数（0〜8）。</summary>
        public const string DefaultPool =
            // 0 草原
            "Wood:5-10:20:0-1,Resin:3-6:12:0-2,Flint:2-4:8:0-1,LeatherScraps:2-4:10:0-2,DeerHide:1-3:8:0-1,Coins:5-15:14:0-1,Amber:1-1:5:0," +
            // 1 黒い森（エイクシュルの後）
            "CopperOre:2-4:10:1-2,TinOre:2-4:8:1-2,FineWood:3-6:8:1-3,TrollHide:1-2:5:1-3,AmberPearl:1-1:3:1,FishingBaitOcean:2-4:4:1," +
            // 2 沼（長老の後）
            "IronScrap:2-4:10:2-4,ElderBark:3-5:6:2-3,Guck:1-3:5:2-3,Chain:1-1:3:2-4,Ruby:1-1:3:2,Thunderstone:1-1:1:2,Coins:15-40:12:2-3," +
            // 3 山（ボーンマスの後）
            "SilverOre:2-4:9:3-5,Obsidian:3-6:6:3-4,WolfPelt:1-2:5:3-4,Crystal:1-2:4:3-5,SerpentScale:2-4:5:3-5,SilverNecklace:1-1:3:3," +
            // 4 平地（モデルの後）
            "BlackMetalScrap:2-4:9:4-6,LinenThread:2-4:5:4-5,Tar:2-4:5:4-5,Needle:2-4:4:4-5,Chitin:2-3:3:4-6,Coins:30-70:12:4-5," +
            // 5 霧の地（ヤグルスの後）
            "Carapace:2-4:7:5-7,Sap:2-4:4:5-6,ScaleHide:1-3:4:5-6,Mandible:1-1:2:5-6,BlackCore:1-1:1:5," +
            // 6 灰の地（女王の後）
            "FlametalOreNew:2-4:7:6-8,CharredBone:2-4:5:6-7,AskHide:1-2:4:6-7,Grausten:3-6:5:6-7,Coins:50-120:12:6," +
            // 7 極北（フェーダーの後）
            "Frostwood:3-6:7:7-8,SealHide:1-2:4:7-8,SealBlubber:1-2:4:7-8";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> IntervalSeconds;
        public static ConfigEntry<float> Chance;
        public static ConfigEntry<float> StormChanceFactor;
        public static ConfigEntry<int> Rolls;
        public static ConfigEntry<int> StormExtraRolls;
        public static ConfigEntry<float> TrapChance;
        public static ConfigEntry<float> TrapChanceStorm;
        public static ConfigEntry<string> TrapPrefab;
        public static ConfigEntry<int> MaxNearby;
        public static ConfigEntry<float> MinShipSpeed;
        public static ConfigEntry<float> MinDepth;
        public static ConfigEntry<float> LifetimeSeconds;
        public static ConfigEntry<float> OrphanSeconds;
        public static ConfigEntry<string> Pool;
        public static ConfigEntry<bool> LogSpawns;
        public static ConfigEntry<bool> SelfCheck;
        public static ConfigEntry<bool> SelfCheckSabotage;

        internal static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "航海中に漂流物（積み荷の箱）が流れてくるようにする。false でも、もう浮かんでいる箱の片付けは続ける。");
            IntervalSeconds = config.Bind(Section, "IntervalSeconds", 30f,
                "流れてくるかを抽選する間隔（秒）。船の持ち主の端末で、船が走っている間だけ数える。");
            Chance = config.Bind(Section, "Chance", 0.15f,
                "1回の抽選で流れてくる確率（0〜1）。既定 30 秒 × 0.15 ＝ 平均で約 200 秒に1箱。比べる相手: 島から島への1回の航海は 1〜5 分。");
            StormChanceFactor = config.Bind(Section, "StormChanceFactor", 2f,
                "嵐（ThunderStorm）の間、流れてくる確率に掛ける倍率。既定 2 ＝ 平均で約 100 秒に1箱。");
            Rolls = config.Bind(Section, "Rolls", 3,
                "1箱に入る品の抽選の回数（同じ品が2回出たら1つにまとめる）。");
            StormExtraRolls = config.Bind(Section, "StormExtraRolls", 1,
                "嵐の間に流れてきた箱だけ、品の抽選を増やす回数。");
            TrapChance = config.Bind(Section, "TrapChance", 0.15f,
                "箱が罠である確率（0〜1）。罠の箱を開けると海蛇（TrapPrefab）が近くに現れる。既定 0.15 ＝ 約7箱に1箱。");
            TrapChanceStorm = config.Bind(Section, "TrapChanceStorm", 0.30f,
                "嵐の間に流れてきた箱が罠である確率（0〜1）。");
            TrapPrefab = config.Bind(Section, "TrapPrefab", "Serpent",
                "罠で現れる生き物の prefab 名。星は Everheim の星（41_Levels・ワールドの進み）で決まる。");
            MaxNearby = config.Bind(Section, "MaxNearby", 2,
                "船の 150m 以内に浮かんでいる漂流物がこの数に届いていたら、新しく流さない。");
            MinShipSpeed = config.Bind(Section, "MinShipSpeed", 1.5f,
                "船の前向きの速さ（m/秒）がこれより遅い間は流さない（止まって待つだけでは出ない）。比べる相手: 漕ぎは約 2〜3、帆は約 5〜10。");
            MinDepth = config.Bind(Section, "MinDepth", 4f,
                "箱を置く場所の水深の下限（m）。浅瀬や岸には流さない。");
            LifetimeSeconds = config.Bind(Section, "LifetimeSeconds", 600f,
                "流れてきてから、手つかず（または出した品だけが残っている）の箱を消すまでの秒数。プレイヤーの品が入っていたら消さない。");
            OrphanSeconds = config.Bind(Section, "OrphanSeconds", 3600f,
                "誰も近くにいない箱をサーバーが消すまでの秒数。中身が出したときのままの箱だけを消す。");
            Pool = config.Bind(Section, "Pool", DefaultPool,
                "中身の表。`品:最小-最大:重み:段の始め-段の終わり` をカンマで区切る（段の終わりを省くと最後の段まで）。\n" +
                "段＝倒したボスの数（defeated_eikthyr〜defeated_frozenking の8つ・ワールド共通）。0 ＝ まだ誰も倒していない。\n" +
                "ObjectDB に無い品は飛ばす（起動ログに1回だけ出す）。");
            LogSpawns = config.Bind(Section, "LogSpawns", true,
                "流れてきたとき・罠が出たとき・片付けたときに、ログへ1行出す（数字を直す材料）。");
            SelfCheck = config.Bind(Section, "SelfCheck", false,
                "検証専用。専用サーバー（複製）でだけ走る。起動後に1回、表・段・箱・罠・片付けを確かめて\n" +
                "`[OceanFlotsamCheck] PASS|FAIL …` を出す。🔴 実運用では false のままにする。");
            SelfCheckSabotage = config.Bind(Section, "SelfCheckSabotage", false,
                "検証専用。true の間、中身の抽選が段を見なくなる（どの段の品も出る）。自己検査が FAIL を出せるか確かめるためだけに使う。");

            // マルチではサーバーの値に揃える（箱を出すのは船の持ち主の端末なので、端末ごとに数字が違うと困る）。
            ServerConfig.Register("ofOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("ofInt", () => ServerConfig.Num(IntervalSeconds.Value));
            ServerConfig.Register("ofCh", () => ServerConfig.Num(Chance.Value));
            ServerConfig.Register("ofStF", () => ServerConfig.Num(StormChanceFactor.Value));
            ServerConfig.Register("ofRo", () => ServerConfig.Num(Rolls.Value));
            ServerConfig.Register("ofStR", () => ServerConfig.Num(StormExtraRolls.Value));
            ServerConfig.Register("ofTr", () => ServerConfig.Num(TrapChance.Value));
            ServerConfig.Register("ofTrS", () => ServerConfig.Num(TrapChanceStorm.Value));
            ServerConfig.Register("ofTrP", () => TrapPrefab.Value);
            ServerConfig.Register("ofMax", () => ServerConfig.Num(MaxNearby.Value));
            ServerConfig.Register("ofSpd", () => ServerConfig.Num(MinShipSpeed.Value));
            ServerConfig.Register("ofDep", () => ServerConfig.Num(MinDepth.Value));
            ServerConfig.Register("ofLife", () => ServerConfig.Num(LifetimeSeconds.Value));
            ServerConfig.Register("ofOrph", () => ServerConfig.Num(OrphanSeconds.Value));
            ServerConfig.Register("ofPool", () => Pool.Value);
        }

        public static bool On { get { return Enabled != null && ServerConfig.GetInt("ofOn", Enabled.Value ? 1 : 0) == 1; } }
        public static float IntervalNow { get { return Mathf.Max(5f, ServerConfig.GetFloat("ofInt", IntervalSeconds.Value)); } }
        public static float ChanceNow { get { return ServerConfig.GetFloat("ofCh", Chance.Value); } }
        public static float StormFactorNow { get { return ServerConfig.GetFloat("ofStF", StormChanceFactor.Value); } }
        public static int RollsNow { get { return Math.Max(1, ServerConfig.GetInt("ofRo", Rolls.Value)); } }
        public static int StormRollsNow { get { return Math.Max(0, ServerConfig.GetInt("ofStR", StormExtraRolls.Value)); } }
        public static float TrapNow { get { return ServerConfig.GetFloat("ofTr", TrapChance.Value); } }
        public static float TrapStormNow { get { return ServerConfig.GetFloat("ofTrS", TrapChanceStorm.Value); } }
        public static string TrapPrefabNow { get { return ServerConfig.GetString("ofTrP", TrapPrefab.Value); } }
        public static int MaxNearbyNow { get { return ServerConfig.GetInt("ofMax", MaxNearby.Value); } }
        public static float MinSpeedNow { get { return ServerConfig.GetFloat("ofSpd", MinShipSpeed.Value); } }
        public static float MinDepthNow { get { return ServerConfig.GetFloat("ofDep", MinDepth.Value); } }
        public static float LifetimeNow { get { return ServerConfig.GetFloat("ofLife", LifetimeSeconds.Value); } }
        public static float OrphanNow { get { return ServerConfig.GetFloat("ofOrph", OrphanSeconds.Value); } }
        public static string PoolNow { get { return ServerConfig.GetString("ofPool", Pool.Value); } }
        public static bool Sabotage { get { return SelfCheckSabotage != null && SelfCheckSabotage.Value; } }
        public static bool Log { get { return LogSpawns == null || LogSpawns.Value; } }
    }

    /// <summary>中身の表の1行。</summary>
    internal sealed class FlotsamEntry
    {
        public string Item;
        public int Min, Max;
        public float Weight;
        public int TierFrom, TierTo;

        public bool InTier(int tier) { return TierFrom <= tier && tier <= TierTo; }
    }

    internal static class OceanFlotsam
    {
        internal const string Tag = "[OceanFlotsam] ";
        internal const string CratePrefab = "CargoCrate";

        // ZDO の印（Everheim が出した箱だけが持つ）。
        internal const string KTime = "evh_fl_t";      // 出した時刻（ZNet.GetTime().Ticks）。0 ＝ 管理していない
        internal const string KTrap = "evh_fl_trap";   // 0 ＝ 罠でない・1 ＝ 罠（まだ）・2 ＝ 罠（済み）
        internal const string KTier = "evh_fl_tier";   // 出したときの段
        internal const string KSig = "evh_fl_sig";     // 出したときの中身（`品:数,…`）
        internal const string KHash = "evh_fl_h";      // 出したときの s_items のバイト列のハッシュ

        /// <summary>段＝この8つのうち立っているキーの数（ワールド共通・`boss_codex.md` の撃破キー）。</summary>
        internal static readonly string[] BossKeys =
        {
            "defeated_eikthyr", "defeated_gdking", "defeated_bonemass", "defeated_dragon",
            "defeated_goblinking", "defeated_queen", "defeated_fader", "defeated_frozenking",
        };
        internal const int MaxTier = 8;

        // 置く場所: 船の前方 45〜80m・左右 25m 以内。
        private const float AheadMin = 45f, AheadMax = 80f, Side = 25f;
        private const float NearRadius = 150f;
        private const float SweepEvery = 5f, OrphanScanEvery = 300f;

        private static readonly AccessTools.FieldRef<Inventory, string> InvName =
            AccessTools.FieldRefAccess<Inventory, string>("m_name");

        private static readonly List<Container> _live = new List<Container>();
        private static float _nextCheck, _nextSweep, _nextOrphanScan;
        private static int _orphanIdx = -1;
        private static readonly List<ZDO> _orphanList = new List<ZDO>();

        private static string _poolRaw;
        private static List<FlotsamEntry> _pool = new List<FlotsamEntry>();
        private static readonly HashSet<string> _warnedMissing = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>罠で出した生き物の数と最後の1体（自己検査が数える）。</summary>
        internal static int TrapsSprung;
        internal static GameObject LastTrapCreature;

        // ---- 表 ----

        /// <summary>`品:最小-最大:重み:段の始め-段の終わり` をカンマで区切った表を読む。読めない行は errors に足して飛ばす。</summary>
        internal static List<FlotsamEntry> ParsePool(string raw, List<string> errors)
        {
            var list = new List<FlotsamEntry>();
            if (string.IsNullOrEmpty(raw)) return list;
            foreach (string part in raw.Split(','))
            {
                string t = part.Trim();
                if (t.Length == 0) continue;
                string[] f = t.Split(':');
                int min, max, from, to;
                float w;
                if (f.Length != 4 || f[0].Trim().Length == 0
                    || !Range(f[1], int.MaxValue, out min, out max)
                    || !float.TryParse(f[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out w)
                    || !Range(f[3], MaxTier, out from, out to)
                    || min < 1 || max < min || w <= 0f || from < 0 || to < from)
                {
                    if (errors != null) errors.Add(t);
                    continue;
                }
                list.Add(new FlotsamEntry { Item = f[0].Trim(), Min = min, Max = max, Weight = w, TierFrom = from, TierTo = Math.Min(to, MaxTier) });
            }
            return list;
        }

        /// <summary>`a-b` か `a`。`a` だけのとき、終わりは openEnd（段なら最後の段・量なら a と同じ）。</summary>
        private static bool Range(string s, int openEnd, out int a, out int b)
        {
            a = b = 0;
            string t = s.Trim();
            int dash = t.IndexOf('-');
            if (dash < 0)
            {
                if (!int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out a)) return false;
                b = openEnd == int.MaxValue ? a : openEnd;
                return true;
            }
            return int.TryParse(t.Substring(0, dash).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out a)
                && int.TryParse(t.Substring(dash + 1).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out b);
        }

        /// <summary>いま効いている表（サーバーの値があればそれ）。文字列が変わったときだけ読み直す。</summary>
        internal static List<FlotsamEntry> CurrentPool()
        {
            string raw = OceanFlotsamConfig.PoolNow;
            if (raw == _poolRaw) return _pool;
            var errors = new List<string>();
            _pool = ParsePool(raw, errors);
            _poolRaw = raw;
            if (errors.Count > 0)
                Plugin.Log.LogWarning(Tag + "中身の表に読めない行がある（" + errors.Count + "件・飛ばした）: " + string.Join(" / ", errors.ToArray()));
            return _pool;
        }

        /// <summary>
        /// 抽選の1回分（まとめる前）。段に合う行の中から重みで rolls 回引く。
        /// sabotage は自己検査の「わざと壊す」用で、段を見ずに全部の行から引く。
        /// </summary>
        internal static List<KeyValuePair<FlotsamEntry, int>> RollPicks(List<FlotsamEntry> pool, int tier, int rolls, System.Random rng, bool sabotage)
        {
            var picks = new List<KeyValuePair<FlotsamEntry, int>>();
            var eligible = new List<FlotsamEntry>();
            float total = 0f;
            foreach (FlotsamEntry e in pool)
            {
                if (!sabotage && !e.InTier(tier)) continue;
                eligible.Add(e);
                total += e.Weight;
            }
            if (eligible.Count == 0 || total <= 0f) return picks;
            for (int i = 0; i < rolls; i++)
            {
                double r = rng.NextDouble() * total;
                FlotsamEntry pick = eligible[eligible.Count - 1];
                foreach (FlotsamEntry e in eligible)
                {
                    r -= e.Weight;
                    if (r < 0) { pick = e; break; }
                }
                int n = pick.Max > pick.Min ? rng.Next(pick.Min, pick.Max + 1) : pick.Min;
                picks.Add(new KeyValuePair<FlotsamEntry, int>(pick, n));
            }
            return picks;
        }

        /// <summary>同じ品をまとめる（出た順を保つ）。</summary>
        internal static List<KeyValuePair<string, int>> Merge(List<KeyValuePair<FlotsamEntry, int>> picks)
        {
            var order = new List<string>();
            var sum = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (KeyValuePair<FlotsamEntry, int> p in picks)
            {
                if (!sum.ContainsKey(p.Key.Item)) { sum[p.Key.Item] = 0; order.Add(p.Key.Item); }
                sum[p.Key.Item] += p.Value;
            }
            var list = new List<KeyValuePair<string, int>>();
            foreach (string item in order) list.Add(new KeyValuePair<string, int>(item, sum[item]));
            return list;
        }

        /// <summary>いまの段（倒したボスの数）。</summary>
        internal static int Tier()
        {
            ZoneSystem zs = ZoneSystem.instance;
            if (zs == null) return 0;
            int n = 0;
            foreach (string k in BossKeys) if (zs.GetGlobalKey(k)) n++;
            return n;
        }

        // ---- 海の判定 ----

        /// <summary>海（Ocean）で、水深が minDepth 以上か。ワールド生成の値で見る（ゾーンが読み込まれていなくても使える）。</summary>
        internal static bool IsOpenSea(Vector3 p, float minDepth)
        {
            WorldGenerator wg = WorldGenerator.instance;
            if (wg == null) return false;
            if (wg.GetBiome(p) != Heightmap.Biome.Ocean) return false;
            return WaterLevel() - wg.GetHeight(p.x, p.z) >= minDepth;
        }

        internal static float WaterLevel()
        {
            return ZoneSystem.instance != null ? ZoneSystem.instance.m_waterLevel : 30f;
        }

        internal static bool IsStorm()
        {
            EnvMan env = EnvMan.instance;
            return env != null && env.IsEnvironment("ThunderStorm");
        }

        /// <summary>船の前方に置ける場所を探す。dir は「右前方」などの知らせの言葉。</summary>
        private static bool FindSpot(Ship ship, out Vector3 pos, out string dir)
        {
            pos = Vector3.zero;
            dir = "";
            Vector3 fwd = ship.transform.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            fwd.Normalize();
            Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);   // Cross(up, fwd)
            for (int i = 0; i < 8; i++)
            {
                float d = UnityEngine.Random.Range(AheadMin, AheadMax);
                float s = UnityEngine.Random.Range(-Side, Side);
                Vector3 p = ship.transform.position + fwd * d + right * s;
                if (!IsOpenSea(p, OceanFlotsamConfig.MinDepthNow)) continue;
                if (ZoneSystem.instance != null && !ZoneSystem.instance.IsZoneLoaded(p)) continue;
                p.y = WaterLevel() + 0.5f;
                pos = p;
                dir = s > 8f ? "右前方" : s < -8f ? "左前方" : "正面";
                return true;
            }
            return false;
        }

        private static int CountNear(Vector3 p, float r)
        {
            int n = 0;
            float r2 = r * r;
            foreach (Container c in _live)
                if (c != null && (c.transform.position - p).sqrMagnitude <= r2) n++;
            return n;
        }

        // ---- 名前 ----

        internal static bool Ja()
        {
            try { return Localization.instance != null && Localization.instance.GetSelectedLanguage() == "Japanese"; }
            catch { return false; }
        }

        internal static string DisplayName() { return Ja() ? "漂流物" : "Flotsam"; }

        /// <summary>Everheim の箱にだけ当てる見た目の手当て（名前・空になったら消える）。</summary>
        private static void ApplyLocal(Container c)
        {
            c.m_name = DisplayName();
            c.m_autoDestroyEmpty = true;
            Inventory inv = c.GetInventory();
            if (inv != null) InvName(inv) = c.m_name;
        }

        private static bool IsOurs(ZDO zdo) { return zdo != null && zdo.GetLong(KTime, 0L) != 0L; }

        // ---- 出す ----

        /// <summary>毎フレーム（ZNetScene.Update の後）。抽選・片付け・サーバーの置き去りの片付け。</summary>
        internal static void Tick()
        {
            if (OceanFlotsamConfig.Enabled == null || ZNet.instance == null || ZNetScene.instance == null) return;
            float now = Time.time;
            if (now >= _nextSweep)
            {
                _nextSweep = now + SweepEvery;
                SweepLoaded(false);
            }
            if (ZNet.instance.IsServer()) TickOrphans(now);

            if (!OceanFlotsamConfig.On) return;
            Player p = Player.m_localPlayer;
            if (p == null || p.IsDead()) return;
            if (now < _nextCheck) return;
            _nextCheck = now + OceanFlotsamConfig.IntervalNow;
            TrySpawnForLocalShip();
        }

        private static void TrySpawnForLocalShip()
        {
            Ship ship = Ship.GetLocalShip();
            if (ship == null || !ship.IsOwner()) return;                   // 1隻に1人（持ち主）だけが出す
            if (Mathf.Abs(ship.GetSpeed()) < OceanFlotsamConfig.MinSpeedNow) return;
            Vector3 sp = ship.transform.position;
            if (!IsOpenSea(sp, OceanFlotsamConfig.MinDepthNow)) return;
            if (CountNear(sp, NearRadius) >= OceanFlotsamConfig.MaxNearbyNow) return;

            bool storm = IsStorm();
            float chance = OceanFlotsamConfig.ChanceNow * (storm ? OceanFlotsamConfig.StormFactorNow : 1f);
            if (UnityEngine.Random.value >= chance) return;

            Vector3 pos;
            string dir;
            if (!FindSpot(ship, out pos, out dir)) return;
            bool trap = UnityEngine.Random.value < (storm ? OceanFlotsamConfig.TrapStormNow : OceanFlotsamConfig.TrapNow);
            int tier = Tier();
            int rolls = OceanFlotsamConfig.RollsNow + (storm ? OceanFlotsamConfig.StormRollsNow : 0);
            Container c = Spawn(pos, tier, rolls, trap, new System.Random(UnityEngine.Random.Range(int.MinValue, int.MaxValue)));
            if (c == null) return;

            string msg = storm ? "嵐の海に積み荷が流れてきた（" + dir + "）" : "漂流物が流れてきた（" + dir + "）";
            Player.MessageAllInRange(sp, 25f, MessageHud.MessageType.TopLeft, msg, null);
        }

        /// <summary>箱を出して中身を入れ、印を付ける。手元が持ち主になる。出せなければ null。</summary>
        internal static Container Spawn(Vector3 pos, int tier, int rolls, bool trap, System.Random rng)
        {
            GameObject prefab = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(CratePrefab) : null;
            if (prefab == null)
            {
                FirstN.Log("oceanflotsam_noprefab", 1, Tag + CratePrefab + " が ZNetScene に無い。漂流物を出さない");
                return null;
            }
            GameObject go = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f));
            ZNetView nv = go.GetComponent<ZNetView>();
            Container c = go.GetComponent<Container>();
            if (nv == null || !nv.IsValid() || c == null || c.GetInventory() == null)
            {
                Plugin.Log.LogWarning(Tag + CratePrefab + " に ZNetView か Container が無い（版が変わった？）。出した物を消す");
                if (nv != null && nv.IsValid()) nv.Destroy(); else UnityEngine.Object.Destroy(go);
                return null;
            }
            ZDO zdo = nv.GetZDO();
            zdo.Set(KTime, ZNet.instance.GetTime().Ticks);
            zdo.Set(KTrap, trap ? 1 : 0);
            zdo.Set(KTier, tier);
            ApplyLocal(c);

            Inventory inv = c.GetInventory();
            var items = Merge(RollPicks(CurrentPool(), tier, rolls, rng, OceanFlotsamConfig.Sabotage));
            var added = new List<string>();
            foreach (KeyValuePair<string, int> it in items)
            {
                if (ObjectDB.instance == null || ObjectDB.instance.GetItemPrefab(it.Key) == null)
                {
                    if (_warnedMissing.Add(it.Key))
                        Plugin.Log.LogWarning(Tag + "中身の表の「" + it.Key + "」が ObjectDB に無い。飛ばす（この警告は1品につき1回）");
                    continue;
                }
                if (inv.AddItem(it.Key, it.Value, 1, 0, 0L, "", false) != null) added.Add(it.Key + ":" + it.Value);
            }
            if (added.Count == 0) inv.AddItem("Coins", 10, 1, 0, 0L, "", false);   // 空の箱は流さない（空だと次の1秒で消える）

            zdo.Set(KSig, Signature(inv));
            zdo.Set(KHash, Hash(zdo.GetByteArray(ZDOVars.s_items, null)));
            Register(c);
            if (OceanFlotsamConfig.Log)
                Plugin.Log.LogInfo(Tag + "流した: 段" + tier + "・" + rolls + "回・" + (trap ? "罠" : "罠でない") + "・" + Signature(inv)
                    + " @" + Mathf.RoundToInt(pos.x) + "," + Mathf.RoundToInt(pos.z));
            return c;
        }

        internal static void Register(Container c)
        {
            if (c != null && !_live.Contains(c)) _live.Add(c);
        }

        /// <summary>見回りの一覧から外す（自己検査で、置き去りの道だけを試すときに使う）。</summary>
        internal static void Unregister(Container c) { _live.Remove(c); }

        // ---- 中身の写し ----

        /// <summary>品ごとの合計を名前順に `品:数,…` で。</summary>
        internal static string Signature(Inventory inv)
        {
            var sum = Sums(inv);
            var names = new List<string>(sum.Keys);
            names.Sort(StringComparer.Ordinal);
            var sb = new StringBuilder();
            foreach (string n in names)
            {
                if (sb.Length > 0) sb.Append(',');
                sb.Append(n).Append(':').Append(sum[n].ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private static Dictionary<string, int> Sums(Inventory inv)
        {
            var sum = new Dictionary<string, int>(StringComparer.Ordinal);
            if (inv == null) return sum;
            foreach (ItemDrop.ItemData d in inv.GetAllItems())
            {
                string n = d.m_dropPrefab != null ? d.m_dropPrefab.name : d.m_shared.m_name;
                int v;
                sum.TryGetValue(n, out v);
                sum[n] = v + d.m_stack;
            }
            return sum;
        }

        /// <summary>いまの中身が、出したときの中身の一部だけか（プレイヤーの品が入っていない）。</summary>
        internal static bool OnlyFrom(Inventory inv, string sig)
        {
            var orig = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string part in (sig ?? "").Split(','))
            {
                int colon = part.LastIndexOf(':');
                int v;
                if (colon <= 0 || !int.TryParse(part.Substring(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) continue;
                orig[part.Substring(0, colon)] = v;
            }
            foreach (KeyValuePair<string, int> kv in Sums(inv))
            {
                int o;
                if (!orig.TryGetValue(kv.Key, out o) || kv.Value > o) return false;
            }
            return true;
        }

        /// <summary>FNV-1a（64bit）。null は 0。</summary>
        internal static long Hash(byte[] b)
        {
            if (b == null) return 0L;
            ulong h = 14695981039346656037UL;
            foreach (byte x in b) { h ^= x; h *= 1099511628211UL; }
            return h == 0UL ? 1L : unchecked((long)h);
        }

        private static double AgeSeconds(long ticks)
        {
            return (ZNet.instance.GetTime().Ticks - ticks) / (double)TimeSpan.TicksPerSecond;
        }

        // ---- 片付け ----

        /// <summary>
        /// 手元に読み込まれていて、自分が持ち主の箱を見回る。寿命を過ぎ、使っている人がいなければ、
        /// 出した品だけなら消す・プレイヤーの品が入っていれば管理を外す。force は自己検査用（間隔を待たない）。
        /// 戻り値は消した数。
        /// </summary>
        internal static int SweepLoaded(bool force)
        {
            int removed = 0;
            float life = OceanFlotsamConfig.LifetimeNow;
            for (int i = _live.Count - 1; i >= 0; i--)
            {
                Container c = _live[i];
                ZNetView nv = c != null ? c.GetComponent<ZNetView>() : null;
                if (nv == null || !nv.IsValid()) { _live.RemoveAt(i); continue; }
                if (!nv.IsOwner()) continue;
                ZDO zdo = nv.GetZDO();
                long t = zdo.GetLong(KTime, 0L);
                if (t == 0L) { _live.RemoveAt(i); continue; }
                if (AgeSeconds(t) < life || c.IsInUse()) continue;
                if (OnlyFrom(c.GetInventory(), zdo.GetString(KSig, "")))
                {
                    if (OceanFlotsamConfig.Log)
                        Plugin.Log.LogInfo(Tag + "寿命で消した: " + Signature(c.GetInventory()) + "（出したとき " + zdo.GetString(KSig, "") + "）");
                    nv.Destroy();
                    _live.RemoveAt(i);
                    removed++;
                }
                else
                {
                    zdo.Set(KTime, 0L);   // プレイヤーの品が入っている＝その人の箱。消さずに管理を外す
                    _live.RemoveAt(i);
                    if (OceanFlotsamConfig.Log)
                        Plugin.Log.LogInfo(Tag + "プレイヤーの品が入っているので消さずに管理を外した: " + Signature(c.GetInventory()));
                }
            }
            return removed;
        }

        /// <summary>サーバー: 持ち主のいない（または自分が持ち主の）古い箱を、全セクタを少しずつ回って探して消す。</summary>
        private static void TickOrphans(float now)
        {
            if (ZDOMan.instance == null) return;
            if (_orphanIdx < 0)
            {
                if (now < _nextOrphanScan) return;
                _orphanIdx = 0;
                _orphanList.Clear();
            }
            if (!ZDOMan.instance.GetAllZDOsWithPrefabIterative(CratePrefab, _orphanList, ref _orphanIdx)) return;   // 1回 400 セクタずつ
            int n = ProcessOrphans(_orphanList, OceanFlotsamConfig.OrphanNow);
            if (n > 0 && OceanFlotsamConfig.Log) Plugin.Log.LogInfo(Tag + "置き去りの漂流物を " + n + " 箱消した");
            _orphanIdx = -1;
            _orphanList.Clear();
            _nextOrphanScan = now + OrphanScanEvery;
        }

        /// <summary>置き去りの箱を消す（中身が出したときのままのものだけ）。戻り値は消した数。</summary>
        internal static int ProcessOrphans(List<ZDO> zdos, float orphanSeconds)
        {
            int n = 0;
            long me = ZDOMan.GetSessionID();
            foreach (ZDO zdo in zdos)
            {
                if (zdo == null || !zdo.IsValid()) continue;
                long t = zdo.GetLong(KTime, 0L);
                if (t == 0L || AgeSeconds(t) < orphanSeconds) continue;
                if (zdo.HasOwner() && zdo.GetOwner() != me) continue;          // 近くに人がいる＝その人の端末が片付ける
                long h = zdo.GetLong(KHash, 0L);
                if (h == 0L || Hash(zdo.GetByteArray(ZDOVars.s_items, null)) != h) continue;   // 誰かが触った箱は消さない
                zdo.SetOwner(me);
                ZDOMan.instance.DestroyZDO(zdo);
                n++;
            }
            return n;
        }

        // ---- 罠 ----

        /// <summary>
        /// 開ける要求を持ち主の端末が受けたとき（`Container.RPC_RequestOpen` の前置き）。
        /// まだ持ち主のうちに印を「済み」にして海蛇を出す。断られる要求（他の人が開けている）では出さない。
        /// </summary>
        internal static void OnRequestOpen(Container c, long uid)
        {
            if (c == null || !OceanFlotsamConfig.On) return;
            ZNetView nv = c.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            ZDO zdo = nv.GetZDO();
            if (!IsOurs(zdo) || zdo.GetInt(KTrap, 0) != 1) return;
            if (c.IsInUse() && uid != ZNet.GetUID()) return;
            zdo.Set(KTrap, 2);
            SpringTrap(c.transform.position);
        }

        /// <summary>箱の 14〜22m 先の海に生き物を出し、近くの人を狙わせる。</summary>
        internal static GameObject SpringTrap(Vector3 at)
        {
            string name = OceanFlotsamConfig.TrapPrefabNow;
            GameObject pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(name) : null;
            if (pf == null)
            {
                FirstN.Log("oceanflotsam_notrap", 1, Tag + "罠の生き物「" + name + "」が ZNetScene に無い。罠は空振り");
                return null;
            }
            Vector3 spot = at + Vector3.forward * 16f;
            for (int i = 0; i < 10; i++)
            {
                float ang = UnityEngine.Random.Range(0f, 360f);
                float r = UnityEngine.Random.Range(14f, 22f);
                Vector3 p = at + Quaternion.Euler(0f, ang, 0f) * Vector3.forward * r;
                if (IsOpenSea(p, 3f)) { spot = p; break; }
            }
            spot.y = WaterLevel() - 1f;
            Vector3 look = at - spot;
            look.y = 0f;
            GameObject go = UnityEngine.Object.Instantiate(pf, spot, look.sqrMagnitude > 0.01f ? Quaternion.LookRotation(look) : Quaternion.identity);
            Character ch = go.GetComponent<Character>();
            if (ch != null) ch.SetLevel(1);   // 星は 41_Levels（ワールドの進み）が振る。止めてあれば星0
            BaseAI ai = go.GetComponent<BaseAI>();
            if (ai != null) { ai.SetHuntPlayer(true); ai.Alert(); }
            TrapsSprung++;
            LastTrapCreature = go;
            Player.MessageAllInRange(at, 40f, MessageHud.MessageType.Center, "罠だ！ 積み荷の陰から" + (name == "Serpent" ? "海蛇" : name) + "が現れた", null);
            if (OceanFlotsamConfig.Log)
                Plugin.Log.LogInfo(Tag + "罠: " + name + "（星 " + (ch != null ? Mathf.Max(0, ch.GetLevel() - 1) : 0) + "）@" + Mathf.RoundToInt(spot.x) + "," + Mathf.RoundToInt(spot.z));
            return go;
        }

        // ---- 読み込み ----

        /// <summary>Container.Awake の前: Everheim の箱なら、インベントリが作られる前に名前を替える。</summary>
        internal static void OnAwakePrefix(Container c)
        {
            ZNetView nv = c.GetComponent<ZNetView>();
            if (nv == null || !IsOurs(nv.GetZDO())) return;
            c.m_name = DisplayName();
            c.m_autoDestroyEmpty = true;
        }

        /// <summary>Container.Awake の後: Everheim の箱なら見回りの一覧に入れる。</summary>
        internal static void OnAwakePostfix(Container c)
        {
            ZNetView nv = c.GetComponent<ZNetView>();
            if (nv != null && IsOurs(nv.GetZDO())) Register(c);
        }

        internal static void LogStatus()
        {
            if (OceanFlotsamConfig.Enabled == null) return;
            var errors = new List<string>();
            List<FlotsamEntry> pool = ParsePool(OceanFlotsamConfig.Pool.Value, errors);
            Plugin.Log.LogInfo(Tag + "190_OceanFlotsam 有効=" + OceanFlotsamConfig.Enabled.Value
                + " 間隔=" + ServerConfig.Num(OceanFlotsamConfig.IntervalSeconds.Value) + "秒 確率=" + ServerConfig.Num(OceanFlotsamConfig.Chance.Value)
                + "（嵐×" + ServerConfig.Num(OceanFlotsamConfig.StormChanceFactor.Value) + "） 品=" + OceanFlotsamConfig.Rolls.Value
                + " 罠=" + ServerConfig.Num(OceanFlotsamConfig.TrapChance.Value) + "/" + ServerConfig.Num(OceanFlotsamConfig.TrapChanceStorm.Value)
                + " 寿命=" + ServerConfig.Num(OceanFlotsamConfig.LifetimeSeconds.Value) + "秒 表=" + pool.Count + "行"
                + (errors.Count > 0 ? "（読めない行 " + errors.Count + "）" : ""));
        }
    }

    /// <summary>自己検査（検証専用・専用サーバーだけ・1回の起動で1回）。ログの形は凍結。</summary>
    internal static class OceanFlotsamCheck
    {
        private const string Tag = "[OceanFlotsamCheck] ";
        private const float StartDelay = 3f, AfterDelay = 3f;

        private enum Phase { Idle, Waiting, After, Done }
        private static Phase _phase = Phase.Idle;
        private static float _readyAt, _afterAt;
        private static int _pass, _fail;
        private static bool _refSaved;
        private static Vector3 _origRef;
        private static ZDOID _orphanId = ZDOID.None;
        private static readonly List<GameObject> _cleanup = new List<GameObject>();

        public static void OnSceneUpdate()
        {
            if (_phase == Phase.Done) return;
            try
            {
                if (OceanFlotsamConfig.SelfCheck == null || !OceanFlotsamConfig.SelfCheck.Value) { _phase = Phase.Done; return; }
                if (ZNet.instance == null) return;
                if (!ZNet.instance.IsDedicated()) { _phase = Phase.Done; return; }
                bool ready = ZNetScene.instance != null && ObjectDB.instance != null && ObjectDB.instance.m_items.Count > 0
                    && WorldGenerator.instance != null && ZDOMan.instance != null;
                float real = Time.realtimeSinceStartup;
                if (_phase == Phase.Idle)
                {
                    if (!ready) return;
                    _readyAt = real;
                    _phase = Phase.Waiting;
                    return;
                }
                if (_phase == Phase.Waiting)
                {
                    if (real - _readyAt < StartDelay || !ready) return;
                    _phase = Phase.After;                // 走らせる前に進める（途中で落ちても2回目は走らない）
                    _afterAt = real + AfterDelay;
                    RunAll();
                    return;
                }
                if (real < _afterAt) return;
                _phase = Phase.Done;
                RunAfter();
                Finish();
            }
            catch (Exception e)
            {
                _phase = Phase.Done;
                Fail("検査の枠組み", "最後まで走る", e.GetType().Name + ": " + e.Message);
                Finish();
            }
        }

        /// <summary>
        /// 全部を1フレームの中で走らせ、出した物の片付けと参照位置の戻しまで同じフレームで済ませる
        /// （同じ起動で走る他の検査と、参照位置を奪い合わない）。後で見るのは置き去りの箱の ZDO だけ。
        /// </summary>
        private static void RunAll()
        {
            try { RunChecks(); }
            finally { Cleanup(); RestoreRef(); }
        }

        private static void RunChecks()
        {
            bool sab = OceanFlotsamConfig.Sabotage;
            Run("cfg の実効値", delegate
            {
                string got = N(OceanFlotsamConfig.IntervalSeconds.Value) + "秒×" + N(OceanFlotsamConfig.Chance.Value)
                    + "・嵐×" + N(OceanFlotsamConfig.StormChanceFactor.Value) + "・" + OceanFlotsamConfig.Rolls.Value + "品"
                    + "・罠" + N(OceanFlotsamConfig.TrapChance.Value) + "/" + N(OceanFlotsamConfig.TrapChanceStorm.Value)
                    + "・寿命" + N(OceanFlotsamConfig.LifetimeSeconds.Value) + "秒・置き去り" + N(OceanFlotsamConfig.OrphanSeconds.Value) + "秒";
                Judge("cfg の実効値", "30秒×0.15・嵐×2・3品・罠0.15/0.3・寿命600秒・置き去り3600秒", got);
            });

            var errors = new List<string>();
            List<FlotsamEntry> pool = OceanFlotsam.ParsePool(OceanFlotsamConfig.Pool.Value, errors);
            Run("中身の表が読める", delegate
            {
                Judge("中身の表が読める", "読めない行 0", "読めない行 " + errors.Count + (errors.Count > 0 ? "（" + string.Join(" / ", errors.ToArray()) + "）" : ""));
            });
            Run("表の品が全部ある", delegate
            {
                var missing = new List<string>();
                foreach (FlotsamEntry e in pool)
                    if (ObjectDB.instance.GetItemPrefab(e.Item) == null && !missing.Contains(e.Item)) missing.Add(e.Item);
                Judge("表の品が全部ある", "無い品 0（" + pool.Count + "行）",
                    "無い品 " + missing.Count + (missing.Count > 0 ? "（" + string.Join(",", missing.ToArray()) + "）" : "") + "（" + pool.Count + "行）");
            });
            Run("どの段にも品がある", delegate
            {
                var empty = new List<string>();
                for (int t = 0; t <= OceanFlotsam.MaxTier; t++)
                {
                    int n = 0;
                    foreach (FlotsamEntry e in pool) if (e.InTier(t)) n++;
                    if (n == 0) empty.Add(t.ToString(CultureInfo.InvariantCulture));
                }
                Judge("どの段にも品がある", "品の無い段 0", "品の無い段 " + empty.Count + (empty.Count > 0 ? "（" + string.Join(",", empty.ToArray()) + "）" : ""));
            });
            Run("段の外の品が出ない", delegate
            {
                var rng = new System.Random(20261030);
                int outTier = 0, outAmount = 0, picks = 0;
                for (int t = 0; t <= OceanFlotsam.MaxTier; t++)
                    for (int k = 0; k < 2000; k++)
                        foreach (KeyValuePair<FlotsamEntry, int> p in OceanFlotsam.RollPicks(pool, t, 3, rng, sab))
                        {
                            picks++;
                            if (!p.Key.InTier(t)) outTier++;
                            if (p.Value < p.Key.Min || p.Value > p.Key.Max) outAmount++;
                        }
                Judge("段の外の品が出ない", "9段×2000箱で段の外0・量の外0", "9段×2000箱で段の外" + outTier + "・量の外" + outAmount, "（" + picks + "回）");
            });
            Run("段の数え方", delegate
            {
                Judge("段の数え方", "キー8つ・最後の段8", "キー" + OceanFlotsam.BossKeys.Length + "つ・最後の段" + OceanFlotsam.MaxTier);
            });

            Vector3 sea;
            bool found = FindTestSea(out sea);
            Run("海の見つけ方", delegate
            {
                bool center = OceanFlotsam.IsOpenSea(Vector3.zero, 4f);
                Judge("海の見つけ方", "海が見つかる・世界の中心は海ではない",
                    (found ? "海が見つかる" : "海が見つからない") + "・世界の中心は" + (center ? "海" : "海ではない"));
            });
            if (!found) { Skip("箱・罠・片付け", "試す海が見つからない"); return; }

            _origRef = ZNet.instance.GetReferencePosition();
            _refSaved = true;
            ZNet.instance.SetReferencePosition(sea);   // 試す場所を手元の範囲に入れる（CombatProbe と同じ流儀）

            Container crate = null;
            Run("箱を出す", delegate
            {
                crate = OceanFlotsam.Spawn(sea, 3, 3, true, new System.Random(7));
                if (crate == null) { Fail("箱を出す", "出せる", "出せなかった（null）"); return; }
                _cleanup.Add(crate.gameObject);
                ZDO z = crate.GetComponent<ZNetView>().GetZDO();
                int items = crate.GetInventory().NrOfItems();
                Judge("箱を出す", "印あり・罠1・段3・品1件以上・空なら消える・名前=" + OceanFlotsam.DisplayName() + "・写しあり",
                    (z.GetLong(OceanFlotsam.KTime, 0L) != 0L ? "印あり" : "印なし") + "・罠" + z.GetInt(OceanFlotsam.KTrap, 0)
                    + "・段" + z.GetInt(OceanFlotsam.KTier, -1) + "・品" + (items >= 1 ? "1件以上" : items + "件")
                    + "・空なら" + (crate.m_autoDestroyEmpty ? "消える" : "残る") + "・名前=" + crate.m_name
                    + "・写し" + (z.GetString(OceanFlotsam.KSig, "").Length > 0 && z.GetLong(OceanFlotsam.KHash, 0L) != 0L ? "あり" : "なし"));
            });
            Run("箱の中身は段3の品だけ", delegate
            {
                if (crate == null) { Skip("箱の中身は段3の品だけ", "箱が無い"); return; }
                var allowed = new HashSet<string>(StringComparer.Ordinal);
                foreach (FlotsamEntry e in pool) if (e.InTier(3)) allowed.Add(e.Item);
                allowed.Add("Coins");   // 空のときの埋め草
                var bad = new List<string>();
                foreach (ItemDrop.ItemData d in crate.GetInventory().GetAllItems())
                {
                    string n = d.m_dropPrefab != null ? d.m_dropPrefab.name : d.m_shared.m_name;
                    if (!allowed.Contains(n)) bad.Add(n);
                }
                Judge("箱の中身は段3の品だけ", "段の外 0", "段の外 " + bad.Count + (bad.Count > 0 ? "（" + string.Join(",", bad.ToArray()) + "）" : ""), "・" + OceanFlotsam.Signature(crate.GetInventory()));
            });
            Run("罠は1回だけ", delegate
            {
                if (crate == null) { Skip("罠は1回だけ", "箱が無い"); return; }
                int before = OceanFlotsam.TrapsSprung;
                OceanFlotsam.OnRequestOpen(crate, ZNet.GetUID());
                GameObject first = OceanFlotsam.LastTrapCreature;
                OceanFlotsam.OnRequestOpen(crate, ZNet.GetUID());
                int sprung = OceanFlotsam.TrapsSprung - before;
                if (first != null) _cleanup.Add(first);
                Character ch = first != null ? first.GetComponent<Character>() : null;
                ZDO z = crate.GetComponent<ZNetView>().GetZDO();
                Judge("罠は1回だけ", "2回開けて出たのは1体・" + OceanFlotsamConfig.TrapPrefab.Value + "・印2",
                    "2回開けて出たのは" + sprung + "体・" + (ch != null ? Utils.GetPrefabName(first) : "無し") + "・印" + z.GetInt(OceanFlotsam.KTrap, 0));
            });
            Run("罠でない箱は何も出ない", delegate
            {
                Container calm = OceanFlotsam.Spawn(sea + new Vector3(6f, 0f, 0f), 0, 3, false, new System.Random(11));
                if (calm == null) { Fail("罠でない箱は何も出ない", "出せる", "出せなかった"); return; }
                _cleanup.Add(calm.gameObject);
                int before = OceanFlotsam.TrapsSprung;
                OceanFlotsam.OnRequestOpen(calm, ZNet.GetUID());
                Judge("罠でない箱は何も出ない", "出たのは0体", "出たのは" + (OceanFlotsam.TrapsSprung - before) + "体");
            });
            Run("手つかずは寿命で消える", delegate
            {
                Container old = OceanFlotsam.Spawn(sea + new Vector3(-6f, 0f, 0f), 1, 3, false, new System.Random(13));
                if (old == null) { Fail("手つかずは寿命で消える", "出せる", "出せなかった"); return; }
                ZNetView nv = old.GetComponent<ZNetView>();
                Age(nv.GetZDO(), OceanFlotsamConfig.LifetimeSeconds.Value + 5f);
                int removed = OceanFlotsam.SweepLoaded(true);
                bool gone = !nv.IsValid();
                if (!gone) _cleanup.Add(old.gameObject);
                Judge("手つかずは寿命で消える", "消えた（1箱）", (gone ? "消えた" : "残った") + "（" + removed + "箱）");
            });
            Run("若い箱は消えない", delegate
            {
                Container young = OceanFlotsam.Spawn(sea + new Vector3(0f, 0f, 6f), 1, 3, false, new System.Random(17));
                if (young == null) { Fail("若い箱は消えない", "出せる", "出せなかった"); return; }
                _cleanup.Add(young.gameObject);
                ZNetView nv = young.GetComponent<ZNetView>();
                Age(nv.GetZDO(), OceanFlotsamConfig.LifetimeSeconds.Value - 60f);
                OceanFlotsam.SweepLoaded(true);
                Judge("若い箱は消えない", "残った", nv.IsValid() ? "残った" : "消えた");
            });
            Run("プレイヤーの品が入った箱は消さない", delegate
            {
                Container mine = OceanFlotsam.Spawn(sea + new Vector3(0f, 0f, -6f), 1, 3, false, new System.Random(19));
                if (mine == null) { Fail("プレイヤーの品が入った箱は消さない", "出せる", "出せなかった"); return; }
                _cleanup.Add(mine.gameObject);
                mine.GetInventory().AddItem("Coal", 5, 1, 0, 0L, "", false);   // 表に無い品＝プレイヤーが入れた物
                ZNetView nv = mine.GetComponent<ZNetView>();
                Age(nv.GetZDO(), OceanFlotsamConfig.LifetimeSeconds.Value + 5f);
                OceanFlotsam.SweepLoaded(true);
                Judge("プレイヤーの品が入った箱は消さない", "残った・管理を外した",
                    (nv.IsValid() ? "残った" : "消えた") + "・" + (nv.IsValid() && nv.GetZDO().GetLong(OceanFlotsam.KTime, 0L) == 0L ? "管理を外した" : "管理したまま"));
            });
            Run("置き去りの箱をサーバーが消す", delegate
            {
                Container orphan = OceanFlotsam.Spawn(sea + new Vector3(6f, 0f, 6f), 2, 3, false, new System.Random(23));
                if (orphan == null) { Fail("置き去りの箱をサーバーが消す", "出せる", "出せなかった"); return; }
                OceanFlotsam.Unregister(orphan);   // 見回り（寿命）の方で消えないように外す＝置き去りの道だけを試す
                ZDO z = orphan.GetComponent<ZNetView>().GetZDO();
                _orphanId = z.m_uid;
                Age(z, OceanFlotsamConfig.OrphanSeconds.Value + 5f);
                // 触られた箱（バイト列が変わった）は消さない
                Container touched = OceanFlotsam.Spawn(sea + new Vector3(-6f, 0f, -6f), 2, 3, false, new System.Random(29));
                ZNetView tnv = touched != null ? touched.GetComponent<ZNetView>() : null;
                if (touched != null)
                {
                    OceanFlotsam.Unregister(touched);
                    _cleanup.Add(touched.gameObject);
                    touched.GetInventory().AddItem("Coal", 1, 1, 0, 0L, "", false);
                    Age(tnv.GetZDO(), OceanFlotsamConfig.OrphanSeconds.Value + 5f);
                }
                var list = new List<ZDO> { z };
                if (tnv != null) list.Add(tnv.GetZDO());
                int n = OceanFlotsam.ProcessOrphans(list, OceanFlotsamConfig.OrphanSeconds.Value);
                Judge("置き去りの箱をサーバーが消す", "消す印を付けたのは1箱（手つかずの方）",
                    "消す印を付けたのは" + n + "箱" + (n == 1 && z.IsOwner() ? "（手つかずの方）" : ""));
            });
        }

        /// <summary>
        /// 消した ZDO が実際に消えるのは次の送信（`ZDOMan.SendDestroyed`）のあと。数秒待ってから ZDO の id で見る
        /// （GameObject は参照位置を戻すと読み込みの外で消えるので、それでは判定しない）。
        /// </summary>
        private static void RunAfter()
        {
            if (_orphanId == ZDOID.None) return;
            Run("置き去りの箱が実際に消えた", delegate
            {
                ZDO left = ZDOMan.instance.GetZDO(_orphanId);
                Judge("置き去りの箱が実際に消えた", "消えた", left == null ? "消えた" : "残った");
                if (left != null) { left.SetOwner(ZDOMan.GetSessionID()); ZDOMan.instance.DestroyZDO(left); }   // 複製のワールドに残さない
            });
        }

        /// <summary>試しに出した物を消す。読み込みの範囲にあるうち（同じフレーム）に呼ぶ。</summary>
        private static void Cleanup()
        {
            foreach (GameObject go in _cleanup)
            {
                if (go == null) continue;
                ZNetView nv = go.GetComponent<ZNetView>();
                if (nv != null && nv.IsValid()) { if (!nv.IsOwner()) nv.ClaimOwnership(); nv.Destroy(); }
            }
            _cleanup.Clear();
        }

        private static void RestoreRef()
        {
            if (_refSaved && ZNet.instance != null) ZNet.instance.SetReferencePosition(_origRef);
            _refSaved = false;
        }

        private static void Finish()
        {
            Cleanup();
            RestoreRef();
            Plugin.Log.LogInfo(Tag + "done pass=" + _pass + " fail=" + _fail);
        }

        /// <summary>世界の中心から外へ、16方向で水深 6m 以上の海を探す（ワールド生成の値で見る）。</summary>
        private static bool FindTestSea(out Vector3 sea)
        {
            sea = Vector3.zero;
            for (float r = 400f; r <= 6000f; r += 100f)
                for (int k = 0; k < 16; k++)
                {
                    float a = k * Mathf.PI / 8f;
                    Vector3 p = new Vector3(Mathf.Cos(a) * r, 0f, Mathf.Sin(a) * r);
                    if (!OceanFlotsam.IsOpenSea(p, 6f)) continue;
                    p.y = OceanFlotsam.WaterLevel() + 0.5f;
                    sea = p;
                    return true;
                }
            return false;
        }

        /// <summary>出した時刻を seconds 秒だけ昔にずらす。</summary>
        private static void Age(ZDO zdo, float seconds)
        {
            zdo.Set(OceanFlotsam.KTime, ZNet.instance.GetTime().Ticks - (long)(seconds * TimeSpan.TicksPerSecond));
        }

        private static void Run(string name, Action body)
        {
            try { body(); }
            catch (Exception e) { Fail(name, "最後まで走る", e.GetType().Name + ": " + e.Message); }
        }

        /// <summary>expected と actual を字面で比べる。note は比べずにログへ添えるだけ（回数・中身など）。</summary>
        private static void Judge(string name, string expected, string actual, string note = "")
        {
            if (expected == actual) { _pass++; Plugin.Log.LogInfo(Tag + "PASS " + name + ": " + actual + note); }
            else Fail(name, expected, actual + note);
        }

        private static void Fail(string name, string expected, string actual)
        {
            _fail++;
            Plugin.Log.LogWarning(Tag + "FAIL " + name + ": 期待=" + expected + " 実測=" + actual);
        }

        private static void Skip(string name, string reason)
        {
            Plugin.Log.LogInfo(Tag + "SKIP " + name + ": " + reason);
        }

        private static string N(float v)
        {
            return ((float)Math.Round(v, 2)).ToString("0.##", CultureInfo.InvariantCulture);
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_OceanFlotsam
    {
        private static void Postfix()
        {
            try { OceanFlotsam.Tick(); }
            catch (Exception e) { FirstN.Log("oceanflotsam_tick", 3, OceanFlotsam.Tag + "落ちた: " + e); }
            OceanFlotsamCheck.OnSceneUpdate();
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_OceanFlotsam
    {
        private static void Postfix()
        {
            try { OceanFlotsam.LogStatus(); }
            catch (Exception e) { Plugin.Log.LogWarning(OceanFlotsam.Tag + "状態の行を出せなかった: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Container), "Awake")]
    public static class Container_Awake_OceanFlotsam
    {
        private static void Prefix(Container __instance)
        {
            try { OceanFlotsam.OnAwakePrefix(__instance); }
            catch (Exception e) { FirstN.Log("oceanflotsam_awake", 3, OceanFlotsam.Tag + "Container.Awake の前で落ちた: " + e.Message); }
        }

        private static void Postfix(Container __instance)
        {
            try { OceanFlotsam.OnAwakePostfix(__instance); }
            catch (Exception e) { FirstN.Log("oceanflotsam_awake2", 3, OceanFlotsam.Tag + "Container.Awake の後で落ちた: " + e.Message); }
        }
    }

    /// <summary>罠: 開ける要求を持ち主の端末が受けたとき（持ち主が移る前）。</summary>
    [HarmonyPatch(typeof(Container), "RPC_RequestOpen")]
    public static class Container_RPC_RequestOpen_OceanFlotsam
    {
        private static void Prefix(Container __instance, long uid)
        {
            try { OceanFlotsam.OnRequestOpen(__instance, uid); }
            catch (Exception e) { FirstN.Log("oceanflotsam_open", 3, OceanFlotsam.Tag + "RPC_RequestOpen の前で落ちた: " + e.Message); }
        }
    }
}
