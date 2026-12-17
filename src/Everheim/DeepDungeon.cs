using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 生きている深層ダンジョン（要件 D-02〜D-13・2026-11-23 に PoC として作り、2026-11-24 から本番で稼働中（V-633・V-712・V-724））— ①ゲームの1日ごとの作り直し ②階層。
    /// 🔴 仕様の正本は docs/design/dungeon_spec.md（1枚・要件↔コード↔試験）。経緯は dungeon_design.md。
    ///
    /// 作者の言葉:「作り直しと階層のPoCも文脈を持っている並列セッションに作らせて」
    ///   経緯は docs/design/dungeon_design.md §V（扇型→円形に改めた・下り口は3本中2本の奥・5の倍数の層に地上へ・階層ごとの星）。
    ///
    /// 前の PoC（poc/crypt-stairs）は1層目の並べ方の途中に割り込み、1層目が箱を埋め切って2層目が0部屋だった。
    /// ここでは並べ方に割り込まない。**生成器そのもの（DG_SunkenCrypt）をもう1つ、空の上（LayerGap m 上）に置き、
    /// 公開の DungeonGenerator.Generate(seed, Full) で走らせる。** 箱は層ごとに別なので取り合いが起きない。
    ///
    /// 使うゲームの中身（全部公開）: DungeonGenerator.Generate(int, SpawnMode)・Clear()・GetSeed()・m_originalPosition、
    ///   ZNetScene.GetPrefab / FindInstance / Destroy、ZDOMan.FindSectorObjects / DestroyZDO、EnvMan.GetDay、ZNet.GetPeers（m_refPos）。
    /// 非公開は1つだけ: 友人の端末で部屋の並びが変わったときに読み直す DungeonGenerator.Awake（Unity の決まった名前）。
    ///
    /// 仕組み:
    ///   - 部屋そのものは生成器の ZDO（s_roomData）に保存され、各端末が並べ直す。箱・湧き場所・扉は独立した ZDO になる。
    ///     ⇒ 作り直し = 層の範囲の中の箱・敵・湧き場所などの ZDO を消し（墓石は地上の入口へ移す）、種を変えて Generate し直す。
    ///   - 階層 n の生成器は、1つ上の層の生成器の真上 LayerGap m に置く。誰かが下り口に着いたときに初めて作る。
    ///   - 古い日の階層（2層目以降）は作り直さずに消す（次に下り口に着いたときに作り直す＝セーブが膨らまない）。
    ///   - 下り口: 入口の部屋の出口の向きで部屋を通路に分け（扇型）、各通路のいちばん深い部屋のうち DownCount 本に置く。
    ///   - 星: Everheim の CreatureLevels.RollLevel の前置きで、深層の中の敵は StarTable の階層の行で振る。
    /// </summary>
    internal static class DeepDungeonConfig
    {
        public const string Section = "297_DeepDungeon";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> LocationWords;
        public static ConfigEntry<float> LayerGap;
        public static ConfigEntry<int> DownCount;
        public static ConfigEntry<int> ReturnEvery;
        public static ConfigEntry<string> StarTable;
        public static ConfigEntry<string> DownPrefab;
        public static ConfigEntry<string> UpPrefab;
        public static ConfigEntry<float> TriggerRadius;
        public static ConfigEntry<float> CheckSeconds;
        public static ConfigEntry<int> BenchLayers;
        public static ConfigEntry<int> BenchMaxDungeons;
        // 端の転移（2026-11-23 詰め6回目）
        public static ConfigEntry<bool> EdgeEnabled;
        public static ConfigEntry<float> EdgeMaxDistance;
        public static ConfigEntry<float> EdgeRadius;
        public static ConfigEntry<float> EdgeCone;
        public static ConfigEntry<float> EdgeSeaProbe;
        public static ConfigEntry<string> DungeonTiers;
        public static ConfigEntry<string> EdgeExclude;
        public static ConfigEntry<string> TierKeys;
        public static ConfigEntry<string> EdgeOpenPrefab;
        public static ConfigEntry<string> EdgeLockedPrefab;
        public static ConfigEntry<bool> EdgeBench;
        public static ConfigEntry<bool> RespawnBench;
        public static ConfigEntry<float> EnemyScale;
        public static ConfigEntry<string> RumbleSfx;
        public static ConfigEntry<bool> RefreshBench;
        public static ConfigEntry<bool> RefreshWhileInside;
        public static ConfigEntry<bool> ViewDump;
        public static ConfigEntry<bool> CircleEnabled;
        public static ConfigEntry<float> CircleBias;
        public static ConfigEntry<int> CircleSectors;

        public const string DefaultTable =
            "70,25,5,0,0|50,35,13,2,0|50,35,13,2,0|49,20,20,10,1|49,20,20,10,1|49,20,20,10,1|20,30,30,15,5|20,30,30,15,5|20,30,30,15,5|0,30,35,25,10";

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "生きている深層ダンジョン（作り直し・階層・要件 D-02〜D-13）。新しく生成される墓から効く。");
            LocationWords = c.Bind(Section, "LocationWords2", "SunkenCrypt,ForestCrypt", "対象の生成器の名前に含まれる語（カンマ区切り）。ForestCrypt＝黒い森の墓所（2026-11-23 作者決裁「墓所と沈んだ墓」。古い鍵 LocationWords は本番の cfg に SunkenCrypt だけで書かれているので使わない）。場所の名前に EdgeExclude の語（Hildir）があるものは除く。");
            RebuildAllToken = c.Bind(Section, "RebuildAllToken", "", "印（好きな文字）。サーバーの記録（BepInEx/config/Everheim/deep_rebuild_<ワールド名>.txt）と違えば、起き上がったときにワールドの生成済みの埋葬室と沈んだ墓を全部、次に読み込まれたときに1回だけ作り直す（DeepRebuild.cs）。空なら何もしない。");
            ConvertExisting = c.Bind(Section, "ConvertExisting", true, "もう生成済みの墓（層の印が無い）も、次のゲームの1日の作り直しで深層にする（中に誰もいないときだけ・墓石は地上の入口へ移す・中に置いた物は消える＝作者了承済み）。");
            LayerGap = c.Bind(Section, "LayerGap", 300f, new ConfigDescription("階層どうしの高さの差（m）。", new AcceptableValueRange<float>(50f, 2000f)));
            DownCount = c.Bind(Section, "DownCount", 2, new ConfigDescription("下り口を置く通路の数（扇型の通路のうち、いちばん奥の部屋）。", new AcceptableValueRange<int>(1, 6)));
            ReturnEvery = c.Bind(Section, "ReturnEvery", 5, new ConfigDescription("この倍数の層に地上へ戻る口を置く。", new AcceptableValueRange<int>(1, 100)));
            StarTable = c.Bind(Section, "StarTable", DefaultTable,
                "階層ごとの星の確率（%）。`|` で 1層,2層,… を区切り、`,` で 星1,星2,星3,星4,星5。残りは星0。行が足りない層は最後の行。");
            DownPrefab = c.Bind(Section, "DownPrefab", "piece_groundtorch_blue", "下り口の目印にする prefab（無ければ piece_groundtorch）。");
            UpPrefab = c.Bind(Section, "UpPrefab", "piece_groundtorch_green", "地上へ戻る口の目印にする prefab（無ければ piece_groundtorch）。");
            TriggerRadius = c.Bind(Section, "TriggerRadius", 2.5f, new ConfigDescription("目印にこれだけ近づいたら移す（m）。", new AcceptableValueRange<float>(0.5f, 10f)));
            CheckSeconds = c.Bind(Section, "CheckSeconds", 1f, new ConfigDescription("作り直し・目印の見回りの間隔（秒）。", new AcceptableValueRange<float>(0.2f, 60f)));
            BenchLayers = c.Bind(Section, "BenchLayers", 0,
                new ConfigDescription("🔴 検証用。0 なら何もしない。試験場のベンチで墓が生成されたとき、その場で作り直しを1回試し、この層まで階層を作ってログに数字を出す。", new AcceptableValueRange<int>(0, 30)));
            BenchMaxDungeons = c.Bind(Section, "BenchMaxDungeons", 6, new ConfigDescription("検証で試す墓の数。", new AcceptableValueRange<int>(1, 100)));
            EdgeEnabled = c.Bind(Section, "EdgeEnabled", true, "端の転移: 部屋を置いたあと行き止まりの蓋になった出口を、その向きでいちばん近いダンジョンへの転移の口にする。");
            EdgeMaxDistance = c.Bind(Section, "EdgeMaxDistance", 300f, new ConfigDescription("転移の相手を探す距離の上限（m・地上の入口どうし）。2026-11-23 の詰め12回目の作者決裁「300m以内のダンジョンとだけつなぐ」（2026-11-26 に既定を 200 から 300 へ・相手が見つかる口 61%→79%）。", new AcceptableValueRange<float>(50f, 2000f)));
            EdgeRadius = c.Bind(Section, "EdgeRadius", 40f, new ConfigDescription("入口の部屋からこの距離（m・水平）より内側の蓋は転移の口にしない（入口の近くで転移できないように。層は円形）。", new AcceptableValueRange<float>(0f, 300f)));
            EdgeCone = c.Bind(Section, "EdgeCone", 45f, new ConfigDescription("口の向きから左右この角度（度）の中で相手を探す。", new AcceptableValueRange<float>(5f, 180f)));
            EdgeSeaProbe = c.Bind(Section, "EdgeSeaProbe", 40f, new ConfigDescription("地上の入口から口の向きへこの距離（m）の中に海があれば、その口は蓋のまま（海の側）。", new AcceptableValueRange<float>(0f, 500f)));
            DungeonTiers = c.Bind(Section, "DungeonTiers", "SunkenCrypt=3,Crypt=2,MountainCave=4,DvergrTown=6,CharredFortress=7",
                "転移の相手にするダンジョン（場所の名前に含まれる語=段階。左から先に当てる）。2=黒い森 3=沼 4=山 6=霧の地 7=灰の地。");
            EdgeExclude = c.Bind(Section, "EdgeExclude", "Hildir", "相手にしない場所の名前に含まれる語（カンマ区切り）。");
            TierKeys = c.Bind(Section, "TierKeys", "3=item:CryptKey,4=key:defeated_bonemass,5=key:defeated_dragon,6=key:defeated_goblinking,7=key:defeated_queen",
                "自分より後の段階への口を開ける条件。item:持ち物の prefab 名（持っていれば開く）／key:ボスの印（世界の鍵）。");
            EdgeOpenPrefab = c.Bind(Section, "EdgeOpenMarker", "piece_groundtorch,piece_groundtorch_wood",
                "開いた転移の口の目印（左から、あるものを使う）。2026-11-28 にウィスプの松明をやめた（壊すとユグドラシルとウィスプが手に入り、霧の地の素材を先に取れた）。前の名前 EdgeOpenPrefab の値は読まない。");
            EdgeLockedPrefab = c.Bind(Section, "EdgeLockedPrefab", "iron_grate,piece_groundtorch_wood", "閉じた転移の口の目印（左から、あるものを使う）。");
            RespawnBench = c.Bind(Section, "RespawnBench", false, "🔴 検証用。墓が生成されたら3層目まで作り、奥で死んだことにして生き返り先と、墓石が作り直しで入口へ移るかをログに出す（2か所まで）。");
            EnemyScale = c.Bind(Section, "EnemyScale", 1.3f, new ConfigDescription("層の敵の湧き場所をこの倍にする（生成のあと、湧き場所の隣に同じ湧き場所を足す）。", new AcceptableValueRange<float>(1f, 3f)));
            RumbleSfx = c.Bind(Section, "RumbleSfx", "sfx_rock_wall_crumble,sfx_gdking_rock_destroyed,sfx_stonegolem_wakeup,sfx_rock_destroyed",
                "作り直すときに、その層にいる人へ重ねて鳴らすバニラの音（カンマ区切り・あるものだけ鳴る）。画面も揺らす。");
            RefreshWhileInside = c.Bind(Section, "RefreshWhileInside", false,
                "true で前の動き（日が変わったら中に人がいても層を作り直し、中の人を入口の部屋へ移す）。false（既定）は、中に人がいる層は全員が出るまで作り直しを待つ（2026-12-05 友人「ダンジョンで勝手にワープするのをやめてほしい」）。");
            RefreshBench = c.Bind(Section, "RefreshBench", false, "🔴 検証用。最初の墓で、中に人形を置いたまま1日進め、作り直し・人形の移り先と床・音・敵の数をログに出す。");
            ViewDump = c.Bind(Section, "ViewDump", false, "🔴 検証用。最初の墓で5層目まで作り、層ごとの部屋・蓋・目印の座標を BepInEx/deep_view.json へ書く（俯瞰の画像にする材料）。");
            CircleEnabled = c.Bind(Section, "CircleEnabled", true, "層を円形に並べる: 部屋の少ない向きの出口を先に伸ばし、入口の左右の道を後ろへ回り込ませる。");
            CircleBias = c.Bind(Section, "CircleBias", 0.8f, new ConfigDescription("出口を選ぶときに円形の選び方を使う確率（残りはバニラの無作為）。", new AcceptableValueRange<float>(0f, 1f)));
            CircleSectors = c.Bind(Section, "CircleSectors", 8, new ConfigDescription("入口の部屋のまわりを何等分して部屋の数を比べるか。", new AcceptableValueRange<int>(3, 24)));
            EdgeBench = c.Bind(Section, "EdgeBench", false, "🔴 検証用。墓が生成されるたび、口の数・海・距離ごとの見つかる割合・鍵の開け閉めをログに出す。");
            // ── 2026-11-23 task2（行き止まり）・task6（墓）
            TombToSurface = c.Bind(Section, "TombToSurface", true, "ダンジョンの中（深層の各層も）で死んだら、自分の墓石をそのダンジョンの地上の入口の近くの陸へすぐ移す（DungeonTombLift.cs）。");
            PathsEnabled = c.Bind(Section, "PathsEnabled", true, "行き止まりを減らす: 部屋を選ぶとき、開いている出口が多ければ枝分かれする部屋・出口1つの部屋を避けて道を伸ばす部屋を選ぶ（DungeonPaths.cs・サーバーの生成で効く）。");
            PathsWords = c.Bind(Section, "PathsWords2", "SunkenCrypt", "行き止まりを減らす対象の生成器の名前に含まれる語（カンマ区切り）。沈んだ墓だけ（2026-12-06）: 黒い森の墓所（DG_ForestCrypt）は部屋の形が不揃いで、道を伸ばす部屋へ寄せると自分の通路にぶつかって行き詰まり、深層の層が狙いの 1/4〜2/3 で止まった（生成の通しテスト tools/dungeon_gen.py・置けなかった回の約99%が「置いた部屋とぶつかる」）。古い鍵 PathsWords は本番の cfg に Crypt（両方）で残っているので使わない。");
            PathsBranchWords = c.Bind(Section, "PathsBranchWords", "DG_ForestCrypt", "行き止まりを減らす「枝分かれ型」の対象の生成器の名前に含まれる語（カンマ区切り・PathsWords2 より先に見る・ヒルディルの墓所 DG_Hildir_ForestCrypt には当てない）。出口2つの部屋へは寄せず、出口1つの部屋は必ず選び直し、開いている出口が PathsBranchMinOpen 以下なら枝分かれする部屋を選ぶ。黒い森の墓所は出口2つの部屋が曲がり角と階段なので、道を伸ばす型だと通路がくねって自分にぶつかる（2026-12-06 生成の通しテスト）。");
            PathsBranchMinOpen = c.Bind(Section, "PathsBranchMinOpen", 6, new ConfigDescription("枝分かれ型で、開いている出口がこの数以下なら出口3つ以上の部屋を選ぶ。", new AcceptableValueRange<int>(0, 50)));
            PathsMaxOpen = c.Bind(Section, "PathsMaxOpen", 4, new ConfigDescription("開いている出口がこの数以上なら、出口2つ（入る口と出る口）の部屋だけを選ぶ。", new AcceptableValueRange<int>(1, 50)));
            PathsMinOpen = c.Bind(Section, "PathsMinOpen", 2, new ConfigDescription("開いている出口がこの数以下なら、枝分かれする部屋（出口3つ以上）を選ぶ（道が尽きて部屋が少なくなるのを防ぐ）。", new AcceptableValueRange<int>(0, 50)));
            PathsOneDoorKeep = c.Bind(Section, "PathsOneDoorKeep", 0.25f, new ConfigDescription("出口1つの部屋（入ったら戻るしかない部屋）が選ばれたとき、そのまま残す確率。", new AcceptableValueRange<float>(0f, 1f)));
            PathsTries = c.Bind(Section, "PathsTries", 1, new ConfigDescription("1つの出口で部屋を選び直すのは、バニラの10回の試しのうち最初の何回か。残りはバニラの選び方（2026-11-24: 10回とも絞ると置けずに部屋が 1/3 に減った）。", new AcceptableValueRange<int>(1, 10)));
            PathsIterBoost = c.Bind(Section, "PathsIterBoost", 1.6f, new ConfigDescription("道の直しが効く生成の間だけ、部屋を置く試しの回数（m_maxRooms）をこの倍にする。細い通路を外へ伸ばすとぶつかって置けない回が増え、同じ回数では部屋が約3割減ったため（2026-11-24 の E2E・部屋 132→93）。止める線（m_minRooms）は触らないので、部屋の上限は増えない。1.0 で触らない。", new AcceptableValueRange<float>(1f, 4f)));
            PathsContinueChance = c.Bind(Section, "PathsContinueChance", 0.5f, new ConfigDescription("開いている出口が PathsMaxOpen 以上のとき、出口2つの部屋へ選び直す確率（1 で毎回。毎回だと細い通路ばかりになる）。", new AcceptableValueRange<float>(0f, 1f)));
            ServerLoad = c.Bind(Section, "ServerLoad", true, "専用サーバーに、人の近くの墓の生成器だけを読み込ませる（DeepServerLoad.cs・2026-11-26）。false だと専用サーバーでは深層の作り直し・下り口・端の転移が働かない（サーバーは世界の中心の周りしか読み込まないため）。");
            ServerConfig.Register("ddTomb", () => TombToSurface.Value ? "1" : "0");   // 墓石を移すのは死んだ本人の端末なので、サーバーの値を配る
            ServerConfig.Register(DungeonGauge.BuildKey, DungeonGauge.ServerBuild);   // 計器: 出ている版を友人の端末へ（D-40）
            DeepLayoutConfig.Bind(c);   // 層の大きさと部屋の並び（DeepLayout.cs・2026-11-26）
        }

        public static ConfigEntry<bool> TombToSurface;
        public static ConfigEntry<bool> ServerLoad;
        public static ConfigEntry<bool> ConvertExisting;
        public static ConfigEntry<string> RebuildAllToken;
        public static ConfigEntry<bool> PathsEnabled;
        public static ConfigEntry<string> PathsWords, PathsBranchWords;
        public static ConfigEntry<int> PathsBranchMinOpen;
        public static ConfigEntry<int> PathsMaxOpen, PathsMinOpen;
        public static ConfigEntry<float> PathsOneDoorKeep, PathsContinueChance;
        public static ConfigEntry<int> PathsTries;
        public static ConfigEntry<float> PathsIterBoost;
    }

    internal static class DeepDungeon
    {
        internal const string Tag = "[Everheim/深層]";
        private const string KLayer = "evh_dd_layer", KDay = "evh_dd_day", KSeed = "evh_dd_seed0", KCount = "evh_dd_nm";
        internal const string RpcGo = "EvhDeep_Go";   // 計器の作り直し（DungeonGauge）も頼んだ人をこれで入口へ移す

        internal static readonly HashSet<DungeonGenerator> Live = new HashSet<DungeonGenerator>();
        internal static bool Busy;
        internal static int DayOffset;
        internal static (int before, int after) LastEnemies;   // 検証用: 日が進んだことにする
        private static int _benchDone, _respawnDone;
        private static bool _viewDone, _refreshDone;
        private static readonly List<(DungeonGenerator dg, int no, float at)> RespawnQueue = new List<(DungeonGenerator, int, float)>();
        private static readonly Dictionary<long, float> Cooldown = new Dictionary<long, float>();

        internal static bool On => DeepDungeonConfig.Enabled != null && DeepDungeonConfig.Enabled.Value;
        internal static bool IsServer => ZNet.instance != null && ZNet.instance.IsServer();

        internal static bool Target(DungeonGenerator dg)
        {
            if (dg == null) return false;
            string name = Utils.GetPrefabName(dg.gameObject);
            bool hit = false;
            foreach (string w in (DeepDungeonConfig.LocationWords.Value ?? "").Split(','))
                if (w.Trim().Length > 0 && name.IndexOf(w.Trim(), StringComparison.OrdinalIgnoreCase) >= 0) { hit = true; break; }
            if (!hit || DeepRebuild.ExcludedName(name)) return false;   // 生成器の名前に Hildir（DG_Hildir_ForestCrypt）
            // ヒルディルの墓は黒い森の墓所と同じ生成器（DG_ForestCrypt）なので、場所の名前で除く（場所の一覧はサーバーと一人遊びが持つ）
            if (ZoneSystem.instance != null && ZoneSystem.instance.m_locationInstances != null &&
                ZoneSystem.instance.m_locationInstances.TryGetValue(ZoneSystem.GetZone(dg.transform.position), out var li))
            {
                string loc = li.m_location?.m_prefabName ?? "";
                foreach (string w in (DeepDungeonConfig.EdgeExclude.Value ?? "").Split(','))
                    if (w.Trim().Length > 0 && loc.IndexOf(w.Trim(), StringComparison.OrdinalIgnoreCase) >= 0) return false;
            }
            return true;
        }

        internal const string KConv = "evh_dd_conv";

        /// <summary>生成済みの墓（層の印が無い・地上の約5000m の高さの本来の生成器）に、1層目の印と今日の日を付ける。次の日の見回りで作り直されて深層になる。</summary>
        internal static void ConvertIfOld(DungeonGenerator dg)
        {
            if (DeepDungeonConfig.ConvertExisting == null || !DeepDungeonConfig.ConvertExisting.Value) return;
            ZDO z = Zdo(dg);
            if (z == null || z.GetInt(KLayer, 0) > 0) return;
            if (z.GetByteArray(ZDOVars.s_roomData, null) == null) return;   // まだ部屋が無い＝これから生成される（生成の後置きが印を付ける）
            z.Set(KLayer, 1);
            z.Set(KSeed, dg.GetSeed());
            z.Set(KDay, Today() - 1);   // 読み込まれたらすぐ（中に誰もいなければ）深層にする（2026-11-26・専用サーバーの墓はゴーストで生成され、生成の後置きを通らないため）
            z.Set(KConv, 1);
            Live.Add(dg);
            Plugin.Log.LogInfo($"{Tag} 生成済みの墓に1層目の印を付けた。中に誰もいなければ次の見回りで作り直して深層になる（{Utils.GetPrefabName(dg.gameObject)} {dg.transform.position}・日{Today()}）");
        }

        internal static ZDO Zdo(DungeonGenerator dg)
        {
            ZNetView nv = dg != null ? dg.GetComponent<ZNetView>() : null;
            return nv != null && nv.IsValid() ? nv.GetZDO() : null;
        }

        internal static int Today() => (EnvMan.instance != null ? EnvMan.instance.GetDay() : 0) + DayOffset;
        internal static int LayerOf(DungeonGenerator dg) { ZDO z = Zdo(dg); return z != null ? z.GetInt(KLayer, 0) : 0; }
        /// <summary>その層を作った（作り直した）ゲームの日。印が無ければ -1。</summary>
        internal static int DayOf(DungeonGenerator dg) { ZDO z = Zdo(dg); return z != null ? z.GetInt(KDay, -1) : -1; }

        internal static List<Room> Rooms(DungeonGenerator dg)
        {
            var list = new List<Room>();
            foreach (Transform t in dg.transform)
            {
                Room r = t.GetComponent<Room>();
                if (r != null) list.Add(r);
            }
            return list;
        }

        internal static Bounds BoundsOf(DungeonGenerator dg, List<Room> rooms = null)
        {
            rooms = rooms ?? Rooms(dg);
            var b = new Bounds(dg.transform.position, Vector3.one * 4f);
            foreach (Room r in rooms)
            {
                float h = Mathf.Max(r.m_size.x, r.m_size.z) * 0.75f + 2f;
                b.Encapsulate(new Bounds(r.transform.position, new Vector3(h * 2f, Mathf.Max(8f, r.m_size.y + 6f), h * 2f)));
            }
            b.Expand(6f);
            return b;
        }

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward; }

        // ───────────────────────── 生成の後: 層の印と下り口

        internal static void AfterGenerate(DungeonGenerator dg, int seed, ZoneSystem.SpawnMode mode)
        {
            if (!On || !IsServer || mode != ZoneSystem.SpawnMode.Full || !Target(dg)) return;
            ZDO zdo = Zdo(dg);
            if (zdo == null) return;
            int layer = zdo.GetInt(KLayer, 0);
            if (layer <= 0) { layer = 1; zdo.Set(KLayer, 1); zdo.Set(KSeed, seed); }
            zdo.Set(KDay, Today());
            Live.Add(dg);
            List<Room> rooms = Rooms(dg);
            DungeonGauge.Stamp(zdo, rooms.Count);   // 計器: どの版で何部屋で作ったか（D-39）
            PlaceMarkers(dg, zdo, layer, rooms, seed);
            try { DeepChestGrades.Assign(dg, layer, rooms, seed); }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag} 箱の段で落ちた（段なしのまま）: {e.Message}"); }
            if (DeepDungeonConfig.EnemyScale.Value > 1.001f)
            {
                var (eb, ea) = ScaleEnemies(dg, seed);
                LastEnemies = (eb, ea);
                Plugin.Log.LogInfo($"{Tag} 層{layer} 敵の湧き場所 {eb}→{ea}（{DeepDungeonConfig.EnemyScale.Value:0.##}倍）");
            }

            if (layer == 1 && !Busy && DeepDungeonConfig.RefreshBench.Value && !_refreshDone)
            {
                _refreshDone = true;
                try { RefreshTest(dg); }
                catch (Exception e) { Plugin.Log.LogError($"{Tag} [試] 作り直しの検証で落ちた: {e}"); }
                finally { Busy = false; BenchDummies.Clear(); }
            }
            if (layer == 1 && !Busy && DeepDungeonConfig.ViewDump.Value && !_viewDone)
            {
                _viewDone = true;
                try { DumpView(dg); }
                catch (Exception e) { Plugin.Log.LogError($"{Tag} [試] 俯瞰の書き出しで落ちた: {e}"); }
                finally { Busy = false; }
            }
            if (layer == 1 && !Busy && DeepDungeonConfig.RespawnBench.Value && _respawnDone < 2)
            {
                _respawnDone++;
                // ベンチは誰もいないゾーンをすぐ片付けるので、生成のその場で試す（扉はまだ無いので、場所の一覧の入口を使う形になる）
                try { RespawnTest(dg, _respawnDone); }
                catch (Exception e) { Plugin.Log.LogError($"{Tag} [試] 生き返り{_respawnDone} の検証で落ちた: {e}"); }
                finally { Busy = false; }
            }
            if (layer == 1 && !Busy && DeepDungeonConfig.BenchLayers.Value > 0 && _benchDone < DeepDungeonConfig.BenchMaxDungeons.Value)
            {
                _benchDone++;
                try { Bench(dg, _benchDone); }
                catch (Exception e) { Plugin.Log.LogError($"{Tag} [試] 墓{_benchDone} の検証で落ちた: {e}"); }
                finally { Busy = false; }
            }
        }

        private static void PlaceMarkers(DungeonGenerator dg, ZDO zdo, int layer, List<Room> rooms, int seed)
        {
            DeepLayout.RareNow.Clear();
            if (rooms.Count == 0) { Plugin.Log.LogInfo($"{Tag} 層{layer} 部屋0（{dg.transform.position}）"); return; }
            Vector3 g = dg.transform.position;
            // 並びの計画（DeepLayout.cs・PlaceRooms の後に道を分けて下り口の道と層の主を決めた物）があれば、その入口と道を使う
            DeepLayout.Plan plan = DeepLayout.On ? DeepLayout.TakePlan(dg) : null;
            // 入口の部屋 = 生成器の位置（入口のつなぎ目）にいちばん近い部屋
            Room start = plan != null ? plan.Start : rooms.OrderBy(r => (r.transform.position - g).sqrMagnitude).First();
            List<Vector3> dirs;
            string dirNote;
            if (plan != null && plan.Dirs.Count > 0)
            {
                dirs = plan.Dirs;
                dirNote = $"道 {dirs.Count}（並びの計画）";
            }
            else
            {
                dirs = DeepLayout.PathDirs(dg, start, out int exits);
                dirNote = $"入口の部屋の出口 {exits}" + (exits < 2 ? "（足りないので入口の向きから3本に分けた）" : "");
            }

            var best = new Room[dirs.Count];
            var count = new int[dirs.Count];
            foreach (Room r in rooms)
            {
                if (r == start || r.m_endCap) continue;
                Vector3 d = Flat(r.transform.position - start.transform.position);
                int idx = 0; float bd = float.MinValue;
                for (int i = 0; i < dirs.Count; i++) { float v = Vector3.Dot(dirs[i], d); if (v > bd) { bd = v; idx = i; } }
                count[idx]++;
                // 新しい部屋（層の主・休憩・水）は下り口の置き場にしない（湖の真ん中に沈むなど）。層の主の道の下り口は層の主の部屋の奥に置く
                if (DeepLayout.IsKit(r)) continue;
                Room b = best[idx];
                float dist = (r.transform.position - start.transform.position).sqrMagnitude;
                // 一番奥 = 入口の部屋からいちばん遠い部屋（置いた順の遅さで選ぶと、入口のそばになることがあった・俯瞰の画像で見つけた）
                if (b == null || dist > (b.transform.position - start.transform.position).sqrMagnitude)
                    best[idx] = r;
            }

            List<int> chosen;
            if (plan != null) chosen = plan.Chosen.Where(i => i >= 0 && i < dirs.Count && best[i] != null).ToList();
            else
            {
                var cand = Enumerable.Range(0, dirs.Count).Where(i => best[i] != null).ToList();
                var rng = new System.Random(unchecked(seed ^ (layer * 7919)));
                cand = cand.OrderBy(_ => rng.Next()).ToList();
                chosen = cand.Take(DeepDungeonConfig.DownCount.Value).ToList();
            }

            int n = 0;
            bool bossDown = false;
            foreach (int i in chosen)
            {
                Vector3 at = best[i].transform.position + Vector3.up * 0.2f;
                if (plan?.Boss != null && plan.BossPath == i) { at = DeepLayout.BehindBoss(plan); bossDown = true; }   // 層の主の部屋の奥＝層の主の手前を通って降りる
                if (SpawnMarker(DeepDungeonConfig.DownPrefab.Value, at) != null)
                { zdo.Set($"evh_dd_m{n}", at); zdo.Set($"evh_dd_k{n}", 0); n++; }
            }
            bool up = layer % Mathf.Max(1, DeepDungeonConfig.ReturnEvery.Value) == 0 && chosen.Count > 0;
            int upOne = 0, surf = 0, fallback = 0;
            if (DeepLayout.On)
            {
                // 要件 R2: 入口の部屋に上り階段（2層目から・ひとつ上の層へ戻る）。5の倍数の層の地上への口も入口の近く
                int need = (layer >= 2 ? 1 : 0) + (up ? 1 : 0);
                List<Vector3> spots = DeepLayout.EntranceSpots(start, rooms, need);
                // 床の点が足りないときは、入口の部屋の真ん中から EntranceGap より離した左右へ（作り直しで移す先のすぐそばに置かない・出す前の反証 #6）
                float side = DeepLayout.EntranceGap(DeepLayoutConfig.MarkerGap.Value, DeepDungeonConfig.TriggerRadius.Value) + 0.5f;
                for (int k = 0; spots.Count < need && k < 2; k++)
                {
                    Vector3 w = start.transform.position + start.transform.right * (k == 0 ? side : -side);
                    spots.Add(DeepLayout.Floor(w, out Vector3 fl) ? fl : w + Vector3.up * 0.2f);
                    fallback++;
                }
                int si = 0;
                if (layer >= 2 && si < spots.Count && SpawnMarker(DeepLayoutConfig.UpOnePrefab.Value, spots[si]) != null)
                { zdo.Set($"evh_dd_m{n}", spots[si]); zdo.Set($"evh_dd_k{n}", 3); n++; upOne = 1; }
                if (layer >= 2) si++;
                if (up && si < spots.Count && SpawnMarker(DeepDungeonConfig.UpPrefab.Value, spots[si]) != null)
                { zdo.Set($"evh_dd_m{n}", spots[si]); zdo.Set($"evh_dd_k{n}", 1); n++; surf = 1; }
            }
            else if (up)
            {
                Room r0 = best[chosen[0]];
                Vector3 p = r0.transform.position + r0.transform.right * 3f;
                if (SpawnMarker(DeepDungeonConfig.UpPrefab.Value, p + Vector3.up * 0.2f) != null)
                { zdo.Set($"evh_dd_m{n}", p); zdo.Set($"evh_dd_k{n}", 1); n++; surf = 1; }
            }
            string rare = DeepLayout.On ? DeepLayout.MarkRare(dg, layer, rooms, start, best, chosen, seed) : "";
            if (DeepDungeonConfig.EdgeEnabled.Value) n = DeepEdge.Place(dg, zdo, layer, rooms, n);
            zdo.Set(KCount, n);
            string per = string.Join(",", Enumerable.Range(0, dirs.Count).Select(i =>
                $"{count[i]}部屋/奥{(best[i] != null ? Mathf.RoundToInt(Vector3.Distance(best[i].transform.position, start.transform.position)) + "m" : "-")}{(chosen.Contains(i) ? "★" : "")}"));
            string special = plan != null
                ? $"・層の主{(plan.Boss != null ? (bossDown ? "（下り口の手前）" : "（下り口の道の外）") : "なし")}・休憩{(plan.Rest != null ? 1 : 0)}・水{(plan.Water != null ? plan.WaterKind : "なし")}"
                : "";
            Plugin.Log.LogInfo($"{Tag} 層{layer} 部屋{rooms.Count}（蓋を除く {rooms.Count(r => !r.m_endCap)}）・{dirNote}・通路 [{per}]（★=下り口）・下り口{chosen.Count}・上り{upOne}・地上へ{surf}{(fallback > 0 ? $"（入口の床の点が足りず左右に置いた {fallback}）" : "")}{special}" +
                               $"{(rare.Length > 0 ? "・" + rare : "")}・高さ{g.y:F0}");
        }

        internal static string LastMarkerName = "";

        /// <summary>names はカンマ区切り。左からあるものを使う（無ければ piece_groundtorch）。</summary>
        internal static GameObject SpawnMarker(string names, Vector3 pos, Quaternion? rot = null)
        {
            if (ZNetScene.instance == null) return null;
            GameObject prefab = null;
            foreach (string n in (names ?? "").Split(','))
                if (n.Trim().Length > 0 && (prefab = ZNetScene.instance.GetPrefab(n.Trim())) != null) break;
            prefab = prefab ?? ZNetScene.instance.GetPrefab("piece_groundtorch");
            if (prefab == null) { FirstN.Log("dd_marker", 2, $"{Tag} 目印の prefab {names} が無い"); return null; }
            LastMarkerName = prefab.name;
            return UnityEngine.Object.Instantiate(prefab, pos, rot ?? Quaternion.identity);
        }

        // ───────────────────────── 作り直し・消す

        /// <summary>中にいる人（つながっている相手＋主の自分）。</summary>
        internal sealed class Visitor { public long m_uid; public Vector3 m_refPos; public string m_playerName; }

        /// <summary>
        /// 見回りの相手。つながっている相手（peer）に加えて、主の自分（ローカルの世界・録画用のゲーム）も数える。
        /// 主は ZNet.GetPeers() に入らないので、入れないと下り口・端の口・作り直しが主に反応しない（2026-11-23 通し試験の準備で見つけた。複製の専用サーバーでは主がいないので出なかった）。
        /// </summary>
        internal static List<Visitor> Visitors()
        {
            var l = new List<Visitor>();
            if (ZNet.instance == null) return l;
            foreach (ZNetPeer p in ZNet.instance.GetPeers())
                if (p != null) l.Add(new Visitor { m_uid = p.m_uid, m_refPos = p.m_refPos, m_playerName = p.m_playerName });
            Player lp = Player.m_localPlayer;
            if (lp != null && ZNet.instance.IsServer() && !ZNet.instance.IsDedicated())
                l.Add(new Visitor { m_uid = ZDOMan.GetSessionID(), m_refPos = lp.transform.position, m_playerName = lp.GetPlayerName() });
            return l;
        }

        internal static bool Occupied(Bounds b)
        {
            if (ZNet.instance != null)
                foreach (ZNetPeer p in ZNet.instance.GetPeers())
                    if (p != null && b.Contains(p.m_refPos)) return true;
            return Player.m_localPlayer != null && b.Contains(Player.m_localPlayer.transform.position);
        }

        private static readonly Type[] Removable =
        {
            typeof(Container), typeof(CreatureSpawner), typeof(Character), typeof(ItemDrop), typeof(Pickable), typeof(MineRock),
            typeof(MineRock5), typeof(Destructible), typeof(WearNTear), typeof(Door), typeof(SpawnArea), typeof(Ragdoll),
        };

        internal static Vector3 SurfaceEntrance(DungeonGenerator dg)
        {
            Vector2s z = ZoneSystem.GetZone(dg.transform.position);
            if (ZoneSystem.instance != null && ZoneSystem.instance.m_locationInstances.TryGetValue(z, out var li))
                return li.m_position + Vector3.up * 1f;
            return dg.transform.position;
        }

        /// <summary>範囲の中の箱・敵・湧き場所などを消す。墓石は地上の入口へ移す。生成器は destroyDg のときだけ消す。</summary>
        internal static string Purge(DungeonGenerator dg, Bounds b, bool destroyDg)
        {
            var near = new List<ZDO>(); var far = new List<ZDO>();
            ZDOMan.instance.FindSectorObjects(ZoneSystem.GetZone(b.center), new SimulationDistance(2, 2, true), near, far);
            long me = ZDOMan.GetSessionID();
            ZDO own = Zdo(dg);
            Vector3 surface = SurfaceEntrance(dg);
            int gone = 0, moved = 0, kept = 0;
            foreach (ZDO zdo in near.Concat(far).Distinct())
            {
                if (zdo == null || !b.Contains(zdo.GetPosition())) continue;
                GameObject prefab = ZNetScene.instance.GetPrefab(zdo.GetPrefab());
                if (prefab == null || prefab.GetComponent<Player>() != null || prefab.GetComponent<Teleport>() != null) { kept++; continue; }
                if (prefab.GetComponent<TombStone>() != null)
                {
                    zdo.SetOwner(me);
                    zdo.SetPosition(surface);
                    zdo.Set(ZDOVars.s_spawnPoint, surface);   // 生まれた位置も移す（TombStone.PositionCheck が元の位置へ戻すため）
                    ZNetView iv = ZNetScene.instance.FindInstance(zdo);
                    if (iv != null) iv.transform.position = surface;
                    moved++; continue;
                }
                bool isDg = prefab.GetComponent<DungeonGenerator>() != null;
                if (isDg && (!destroyDg || zdo != own)) { if (zdo != own) kept++; continue; }
                if (!isDg && !Removable.Any(t => prefab.GetComponent(t) != null)) { kept++; continue; }
                zdo.SetOwner(me);
                ZNetView inst = ZNetScene.instance.FindInstance(zdo);
                if (inst != null) ZNetScene.instance.Destroy(inst.gameObject);
                else ZDOMan.instance.DestroyZDO(zdo);
                gone++;
            }
            return $"消した{gone}・墓石を地上へ{moved}・残した{kept}";
        }

        /// <summary>1層目を作り直す（中に誰もいないときだけ）。2層目以降は消す。</summary>
        internal const string RpcRumble = "EvhDeep_Rumble";
        internal static int LastRumbleSent;
        internal static readonly List<Vector3> BenchDummies = new List<Vector3>();   // 検証用の人形（中にいる人の代わり）
        internal static readonly List<Vector3> LastMovedTo = new List<Vector3>();

        internal enum RefreshStep { Wait, Delete, Rebuild }

        /// <summary>
        /// 1日ごとの作り直しで、この層をどうするか（offline_check の ValueCheck が呼ぶ純粋な関数・2026-12-05）。
        /// 中に人がいる層は待つ（whileInside が false のとき・既定）。生成済みの墓を初めて深層にする（conv）のも、中に誰もいないときだけ。
        /// 誰もいない2層目より深い層は消し、それ以外は作り直す。whileInside が true なら前の動き（人がいても作り直して入口の部屋へ移す）。
        /// </summary>
        internal static RefreshStep Decide(int layer, int inside, bool conv, bool whileInside)
        {
            if (inside > 0 && (conv || !whileInside)) return RefreshStep.Wait;
            if (layer > 1 && inside == 0) return RefreshStep.Delete;
            return RefreshStep.Rebuild;
        }

        /// <summary>
        /// ゲームの1日ごとの作り直し（2026-11-23 作者「1日経ったら、中に人が居ても自動更新すればいい。ゴゴゴゴって感じのサウンドを追加出来たらアツイ。」）。
        /// 🔴 2026-12-05 から既定は「中に人がいる層は全員が出るまで待つ」（Decide・RefreshWhileInside=false）。友人「ダンジョンで勝手にワープするのをやめてほしい（確立で裏世界に行く）」。
        /// RefreshWhileInside=true のときだけ前の動き: 中に人がいても作り直し、その層にいる人へ地響き（音と揺れ）を送り、作り直したら入口の部屋の床へ移す。
        /// 2層目より深い層は、誰もいなければ消す（次に下り口に着いたら作り直す）。誰かいれば作り直す。
        /// </summary>
        internal static bool Refresh(DungeonGenerator dg)
        {
            ZDO zdo = Zdo(dg);
            if (zdo == null) return false;
            Bounds b = BoundsOf(dg);
            var peers = Visitors().Where(v => b.Contains(v.m_refPos)).ToList();
            var dummies = BenchDummies.Where(b.Contains).ToList();
            int inside = peers.Count + dummies.Count;
            int layer = zdo.GetInt(KLayer, 1);
            // 検証の人形（RefreshBench など）は前の動きを確かめる物なので、人形がいるときは前の動きのまま
            bool whileInside = DeepDungeonConfig.RefreshWhileInside.Value || dummies.Count > 0;
            RefreshStep step = Decide(layer, inside, zdo.GetInt(KConv, 0) == 1, whileInside);
            if (step == RefreshStep.Wait)
            {
                FirstN.Log("deep_wait_" + layer, 20, $"{Tag} 層{layer} に {inside} 人いるので、作り直しは全員が出るまで待つ（勝手に移さない）");
                return false;
            }
            zdo.Set(KConv, 0);
            if (step == RefreshStep.Delete)
            {
                string r = Purge(dg, b, destroyDg: true);
                Live.Remove(dg);
                Plugin.Log.LogInfo($"{Tag} 古い日の層{layer} を消した（{r}）");
                return true;
            }
            LastRumbleSent = 0;
            foreach (Visitor p in peers) { ZRoutedRpc.instance.InvokeRoutedRPC(p.m_uid, RpcRumble, p.m_refPos); LastRumbleSent++; }
            LastRumbleSent += dummies.Count;
            if (inside > 0) Plugin.Log.LogInfo($"{Tag} 層{layer} に {inside} 人いるまま作り直す。地響きを送った（{LastRumbleSent} 人）");

            Rebuild(dg, zdo, b, layer);

            LastMovedTo.Clear();
            Vector3 st = StartPos(dg);
            int i = 0;
            foreach (Visitor p in peers)
            {
                Vector3 to = SafeSpot(st, i++);
                ZRoutedRpc.instance.InvokeRoutedRPC(p.m_uid, RpcGo, to, Quaternion.identity);
                LastMovedTo.Add(to);
                Plugin.Log.LogInfo($"{Tag} {p.m_playerName} を作り直した層{layer} の入口の部屋へ移す（{to}）");
            }
            foreach (Vector3 _ in dummies) LastMovedTo.Add(SafeSpot(st, i++));
            return true;
        }

        /// <summary>
        /// 層の作り直しの本体（範囲の中を片づけ、今日の種で組み直し、作った日を今日にする）。
        /// 1日ごとの作り直し（Refresh）と、管理者の命令（DungeonGauge.RPC_Rebuild）が同じ道を通るように切り出した（2026-12-06・挙動は変えていない）。
        /// 中にいる人を移すのは呼ぶ側の仕事（誰を移すかが2つで違うため）。
        /// </summary>
        internal static string Rebuild(DungeonGenerator dg, ZDO zdo, Bounds b, int layer)
        {
            string res = Purge(dg, b, destroyDg: false);
            int seed = unchecked(zdo.GetInt(KSeed, dg.GetSeed()) + Today() * 7919);
            Busy = true;
            try { GenerateWithSeed(dg, seed); }
            finally { Busy = false; }
            zdo.Set(KDay, Today());
            Plugin.Log.LogInfo($"{Tag} 層{layer} を日{Today()} の種で作り直した（{res}）");
            return res;
        }

        /// <summary>入口の部屋の床の上（真下へ線を引いて床を探す。無ければ部屋の中心の少し上）。</summary>
        internal static Vector3 SafeSpot(Vector3 start, int i)
        {
            Vector3 off = new Vector3((i % 3 - 1) * 1.2f, 0f, (i / 3 % 3 - 1) * 1.2f);
            Vector3 from = start + off + Vector3.up * 2.5f;
            if (Physics.Raycast(from, Vector3.down, out RaycastHit hit, 8f, ~0, QueryTriggerInteraction.Ignore))
                return hit.point + Vector3.up * 0.3f;
            return start + off;
        }

        /// <summary>床までの距離（真下へ線を引く。床が無ければ -1）。</summary>
        internal static float FloorBelow(Vector3 p)
        {
            if (Physics.Raycast(p + Vector3.up * 0.5f, Vector3.down, out RaycastHit hit, 20f, ~0, QueryTriggerInteraction.Ignore))
                return hit.distance - 0.5f;
            return -1f;
        }

        /// <summary>生成のあと、層の中の湧き場所を EnemyScale 倍にする（隣に同じ湧き場所を足す）。戻り値は 前→後。</summary>
        internal static (int before, int after) ScaleEnemies(DungeonGenerator dg, int seed)
        {
            float scale = DeepDungeonConfig.EnemyScale.Value;
            Bounds b = BoundsOf(dg);
            var list = UnityEngine.Object.FindObjectsOfType<CreatureSpawner>()
                .Where(c => c != null && b.Contains(c.transform.position) && c.GetComponent<ZNetView>() != null && c.GetComponent<ZNetView>().IsValid())
                .OrderBy(c => c.transform.position.x).ThenBy(c => c.transform.position.z).ToList();
            int add = Mathf.RoundToInt(list.Count * (scale - 1f));
            if (add <= 0 || ZNetScene.instance == null) return (list.Count, list.Count);
            var rng = new System.Random(unchecked(seed * 31 + 7));
            int done = 0;
            foreach (CreatureSpawner c in list.OrderBy(_ => rng.Next()).Take(add).ToList())
            {
                GameObject prefab = ZNetScene.instance.GetPrefab(Utils.GetPrefabName(c.gameObject));
                if (prefab == null) continue;
                float a = (float)(rng.NextDouble() * Math.PI * 2);
                Vector3 pos = c.transform.position + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * 1.2f;
                UnityEngine.Object.Instantiate(prefab, pos, c.transform.rotation);
                done++;
            }
            return (list.Count, list.Count + done);
        }

        internal static void GenerateWithSeed(DungeonGenerator dg, int seed)
        {
            DungeonGenerator.m_forceSeed = seed;
            dg.m_generatedSeed = seed;
            dg.Generate(ZoneSystem.SpawnMode.Full);
            DungeonGenerator.m_forceSeed = int.MinValue;
        }

        // ───────────────────────── 階層

        internal static DungeonGenerator LayerAbove(DungeonGenerator from, bool create)
        {
            int layer = LayerOf(from);
            Vector3 pos = from.transform.position + Vector3.up * DeepDungeonConfig.LayerGap.Value;
            foreach (DungeonGenerator d in Live)
                if (d != null && (d.transform.position - pos).sqrMagnitude < 4f) return d;
            if (!create) return null;
            int seed = unchecked((Zdo(from)?.GetInt(KSeed, from.GetSeed()) ?? 0) + (layer + 1) * 104729 + Today() * 7919);
            return CreateLayer(from, pos, layer + 1, seed);
        }

        /// <summary>from と同じ生成器を pos に置き、layer の印と種を付けて生成する（下り口で次の層・上り階段で消えていた上の層）。</summary>
        internal static DungeonGenerator CreateLayer(DungeonGenerator from, Vector3 pos, int layer, int seed)
        {
            GameObject prefab = ZNetScene.instance.GetPrefab(Utils.GetPrefabName(from.gameObject));
            if (prefab == null) { Plugin.Log.LogWarning($"{Tag} 生成器の prefab が ZNetScene に無い: {Utils.GetPrefabName(from.gameObject)}"); return null; }
            GameObject go = UnityEngine.Object.Instantiate(prefab, pos, from.transform.rotation);
            DungeonGenerator ng = go.GetComponent<DungeonGenerator>();
            ng.m_originalPosition = from.m_originalPosition;
            ZDO z = Zdo(ng);
            if (z == null) { Plugin.Log.LogWarning($"{Tag} 新しい層の ZDO が無い"); return null; }
            z.Set(KLayer, layer);
            z.Set(KSeed, seed);
            DeepServerLoad.Add(z);
            Busy = true;
            try { GenerateWithSeed(ng, seed); }
            finally { Busy = false; }
            return ng;
        }

        /// <summary>層の目印のうち、種類 kind（0 下り口・1 地上・2 端・3 上り階段）の最初の1つの位置。</summary>
        internal static bool MarkerOf(DungeonGenerator dg, int kind, out Vector3 pos)
        {
            pos = Vector3.zero;
            ZDO z = Zdo(dg);
            if (z == null) return false;
            int n = z.GetInt(KCount, 0);
            for (int i = 0; i < n; i++)
                if (z.GetInt($"evh_dd_k{i}", 0) == kind) { pos = z.GetVec3($"evh_dd_m{i}", Vector3.zero); return true; }
            return false;
        }

        internal static Vector3 StartPos(DungeonGenerator dg)
        {
            List<Room> rooms = Rooms(dg);
            if (rooms.Count == 0) return dg.transform.position + Vector3.up;
            Room s = rooms.OrderBy(r => (r.transform.position - dg.transform.position).sqrMagnitude).First();
            return s.transform.position + Vector3.up * 0.5f;
        }

        internal static int LayerAt(Vector3 pos)
        {
            float gap = DeepDungeonConfig.LayerGap.Value;
            // 層の部屋がありうる水平の距離（2026-11-26: 箱を層の狙いの部屋の数に合わせて広げたので、160m 固定では外側の部屋の敵に層の星の表が当たらない）
            float rad = DeepLayout.LayerRadius();
            // 近くに別の墓の層があるときは、高さ（と水平の距離）のいちばん近い層を選ぶ（並びの先に当たった墓を返さない・出す前の反証 #1）
            int best = 0;
            float bestScore = float.MaxValue;
            foreach (DungeonGenerator d in Live)
            {
                if (d == null) continue;
                Vector3 p = d.transform.position;
                float dy = Mathf.Abs(pos.y - p.y), h2 = new Vector2(pos.x - p.x, pos.z - p.z).sqrMagnitude;
                if (dy >= gap * 0.4f || h2 >= rad * rad) continue;
                float score = dy + Mathf.Sqrt(h2) * 0.1f;
                if (score < bestScore) { bestScore = score; best = LayerOf(d); }
            }
            return best;
        }

        internal static float[] Row(int layer)
        {
            string[] rows = (DeepDungeonConfig.StarTable.Value ?? DeepDungeonConfig.DefaultTable).Split('|');
            string row = rows[Mathf.Clamp(layer - 1, 0, rows.Length - 1)];
            return row.Split(',').Select(s => float.TryParse(s.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v) ? v : 0f).ToArray();
        }

        internal static int RollStars(int layer)
        {
            float[] ch = Row(layer);
            float roll = UnityEngine.Random.Range(0f, 100f), acc = 0f;
            for (int s = 1; s <= ch.Length; s++) { acc += ch[s - 1]; if (roll < acc) return s; }
            return 0;
        }

        // ───────────────────────── 見回り（サーバー）: 日が変わった層・目印に着いた人

        internal static void Tick()
        {
            if (!On || !IsServer || ZNetScene.instance == null) return;
            DeepServerLoad.Tick();
            DeepRebuild.Tick();
            for (int q = RespawnQueue.Count - 1; q >= 0; q--)
            {
                var it = RespawnQueue[q];
                if (Time.time < it.at) continue;
                RespawnQueue.RemoveAt(q);
                if (it.dg == null) continue;
                try { RespawnTest(it.dg, it.no); }
                catch (Exception e) { Plugin.Log.LogError($"{Tag} [試] 生き返り{it.no} の検証で落ちた: {e}"); }
                finally { Busy = false; }
            }
            int today = Today();
            bool refreshed = false;   // 作り直しは1回の見回りで1つまで（大きな層の生成が同じ一瞬に重なってサーバーが止まらないように・出す前の反証 #5）
            foreach (DungeonGenerator dg in Live.ToList())
            {
                if (dg == null) { Live.Remove(dg); continue; }
                ZDO z = Zdo(dg);
                if (z == null) continue;
                int day = z.GetInt(KDay, -1);
                // 🔴 読み込んだ直後は部屋の型紙を非同期で読んでいて部屋が0（DungeonGenerator.Awake → LoadRoomPrefabsAsync）。
                //   そのまま作り直すと層の範囲が生成器のまわりだけになり、古い箱・敵を消し残す（専用サーバーで読み込ませるようにした 2026-11-26）
                if (!refreshed && day >= 0 && day < today && dg.transform.childCount > 0 && Rooms(dg).Count > 0) refreshed = Refresh(dg);   // 待った層（中に人がいる）で、ほかの層の作り直しを止めない
            }
            if (ZNet.instance == null) return;
            DeepEdge.TickDeferred();
            float r2 = DeepDungeonConfig.TriggerRadius.Value * DeepDungeonConfig.TriggerRadius.Value;
            foreach (Visitor peer in Visitors())
            {
                if (peer == null) continue;
                if (Cooldown.TryGetValue(peer.m_uid, out float until) && Time.time < until) continue;
                foreach (DungeonGenerator dg in Live.ToList())
                {
                    ZDO z = Zdo(dg);
                    if (z == null) continue;
                    int n = z.GetInt(KCount, 0);
                    for (int i = 0; i < n; i++)
                    {
                        Vector3 m = z.GetVec3($"evh_dd_m{i}", Vector3.zero);
                        if ((m - peer.m_refPos).sqrMagnitude > r2) continue;
                        Vector3 to;
                        int kind = z.GetInt($"evh_dd_k{i}", 0);
                        Cooldown[peer.m_uid] = Time.time + 5f;
                        if (kind == 2)
                        {
                            int req = z.GetInt($"evh_dd_r{i}", 0);
                            Vector3 tgt = z.GetVec3($"evh_dd_t{i}", Vector3.zero);
                            if (!DeepEdge.TargetLoaded(dg, tgt) && DeepEdge.Defer(peer, dg, tgt, req)) goto nextPeer;   // 相手の墓をサーバーに読み込ませてから送る
                            to = DeepEdge.Landing(dg, tgt);
                            ZRoutedRpc.instance.InvokeRoutedRPC(peer.m_uid, DeepEdge.RpcTry, to, req);
                            Plugin.Log.LogInfo($"{Tag} {peer.m_playerName} が端の口に着いた（段{req}{(req > 0 ? "・鍵は端末で見る" : "・開いている")}）→ {to}");
                            goto nextPeer;
                        }
                        if (kind == 0)
                        {
                            DungeonGenerator next = LayerAbove(dg, create: true);
                            if (next == null) continue;
                            DeepLayout.NoteDown(peer.m_uid, dg, m);   // 上り階段で、この下り口のそばへ戻すため
                            to = StartPos(next);
                        }
                        else if (kind == 3) to = DeepLayout.UpTarget(dg, peer.m_uid);   // 上り階段: ひとつ上の層の下り口のそば
                        else to = SurfaceEntrance(dg);
                        ZRoutedRpc.instance.InvokeRoutedRPC(peer.m_uid, RpcGo, to, Quaternion.identity);
                        Plugin.Log.LogInfo($"{Tag} {peer.m_playerName} を {(kind == 0 ? "次の層" : kind == 3 ? "ひとつ上の層" : "地上")} へ移す（{to}）");
                        goto nextPeer;
                    }
                }
                nextPeer:;
            }
        }

        /// <summary>地響き（端末）: バニラの音を重ねて鳴らし、画面を揺らす。文字は出さない。</summary>
        internal static int Rumble(Vector3 pos)
        {
            int played = 0;
            if (ZNetScene.instance != null)
                foreach (string n in (DeepDungeonConfig.RumbleSfx.Value ?? "").Split(','))
                {
                    GameObject pf = n.Trim().Length > 0 ? ZNetScene.instance.GetPrefab(n.Trim()) : null;
                    if (pf == null) continue;
                    UnityEngine.Object.Instantiate(pf, pos, Quaternion.identity);
                    played++;
                }
            if (GameCamera.instance != null) GameCamera.instance.AddShake(pos, 50f, 3f, false);
            return played;
        }

        internal static void RegisterRpc()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.Register(RpcGo, new Action<long, Vector3, Quaternion>((sender, pos, rot) =>
            {
                if (Player.m_localPlayer != null) Player.m_localPlayer.TeleportTo(pos, rot, true);
            }));
            ZRoutedRpc.instance.Register(RpcRumble, new Action<long, Vector3>((sender, pos) => Rumble(pos)));
            DungeonGauge.RegisterRpc();
        }

        // ───────────────────────── 検証（試験場のベンチ）

        private static List<string> RoomSig(DungeonGenerator dg) =>
            Rooms(dg).Select(r => $"{r.name}@{Mathf.RoundToInt(r.transform.position.x)},{Mathf.RoundToInt(r.transform.position.y)},{Mathf.RoundToInt(r.transform.position.z)}").ToList();

        private static Dictionary<string, string> ChestSig(DungeonGenerator dg)
        {
            Bounds b = BoundsOf(dg);
            var d = new Dictionary<string, string>();
            foreach (Container c in UnityEngine.Object.FindObjectsOfType<Container>())
            {
                ZNetView nv = c.GetComponent<ZNetView>();
                if (nv == null || !nv.IsValid() || !b.Contains(c.transform.position)) continue;
                Vector3 p = c.transform.position;
                string key = $"{Mathf.RoundToInt(p.x)},{Mathf.RoundToInt(p.y)},{Mathf.RoundToInt(p.z)}";
                var items = c.GetInventory()?.GetAllItems().Select(i => $"{i.m_dropPrefab?.name ?? i.m_shared.m_name}x{i.m_stack}").OrderBy(s => s) ?? Enumerable.Empty<string>();
                d[key] = string.Join(" ", items);
            }
            return d;
        }

        private static string F(float v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

        private static void RefreshTest(DungeonGenerator dg)
        {
            string tag = $"{Tag} [試] 作り直し";
            var words = new[] { "rock", "quake", "rumble", "collapse", "fall", "earth", "boss", "stone", "cave", "destroy" };
            var names = ZNetScene.instance.m_prefabs.Concat(ZNetScene.instance.m_nonNetViewPrefabs)
                .Where(p => p != null && p.name.StartsWith("sfx_") && words.Any(w => p.name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0))
                .Select(p => p.name).Distinct().OrderBy(n => n).ToList();
            Plugin.Log.LogInfo($"{tag} 地響きに使えそうなバニラの音 {names.Count}: {string.Join(" ", names)}");
            Plugin.Log.LogInfo($"{tag} 設定の音: " + string.Join(" ", (DeepDungeonConfig.RumbleSfx.Value ?? "").Split(',').Select(n => $"{n.Trim()}={(ZNetScene.instance.GetPrefab(n.Trim()) != null ? "ある" : "無い")}")));

            DungeonGenerator l2 = LayerAbove(dg, create: true);
            foreach (var (d, ln) in new[] { (dg, 1), (l2, 2) })
            {
                if (d == null) continue;
                var enemiesFirst = LastEnemies;
                BenchDummies.Clear();
                Vector3 far = FarRoom(d);
                BenchDummies.Add(far);
                BenchDummies.Add(StartPos(d) + (far - StartPos(d)) * 0.5f);
                int roomsBefore = Rooms(d).Count;
                DayOffset++;
                bool ok = Refresh(d);
                bool alive = d != null && Live.Contains(d);
                int roomsAfter = alive ? Rooms(d).Count : 0;
                Plugin.Log.LogInfo($"{tag} 層{ln}: 人形{BenchDummies.Count}体を置いたまま日を進めた → 作り直し{(ok ? "あり" : "なし")}・層は{(alive ? "残った" : "消えた")}・部屋 {roomsBefore}→{roomsAfter}・地響きを送った相手 {LastRumbleSent}");
                for (int k = 0; k < LastMovedTo.Count; k++)
                {
                    Vector3 to = LastMovedTo[k];
                    float fl = FloorBelow(to);
                    Plugin.Log.LogInfo($"{tag} 層{ln} 人形{k + 1}: {BenchDummies[k]} → {to}（床まで {(fl < 0 ? "床なし" : fl.ToString("0.00") + "m")}・入口の部屋から {Vector3.Distance(to, StartPos(d)):0.0}m）");
                }
                Plugin.Log.LogInfo($"{tag} 層{ln} 敵の湧き場所（作り直しの後の生成）: {LastEnemies.before}→{LastEnemies.after}（{DeepDungeonConfig.EnemyScale.Value:0.##}倍）");
            }
            int played = Rumble(StartPos(dg));
            Plugin.Log.LogInfo($"{tag} 地響きをサーバーの上でも1回鳴らしてみた: 鳴った音 {played}");
        }

        private static void DumpView(DungeonGenerator dg)
        {
            var layers = new List<DungeonGenerator> { dg };
            DungeonGenerator cur = dg;
            for (int n = 2; n <= 5; n++) { cur = LayerAbove(cur, create: true); if (cur == null) break; layers.Add(cur); }
            var sb = new System.Text.StringBuilder();
            OwnSurface(dg, out Vector3 surf, out string locName);
            sb.Append("{\"location\":\"").Append(locName).Append("\",\"surface\":[").Append(F(surf.x)).Append(',').Append(F(surf.z)).Append("],\"layers\":[");
            for (int i = 0; i < layers.Count; i++)
            {
                DungeonGenerator d = layers[i];
                ZDO z = Zdo(d);
                if (i > 0) sb.Append(',');
                Vector3 g = d.transform.position, st = StartPos(d);
                sb.Append("{\"layer\":").Append(LayerOf(d)).Append(",\"gen\":[").Append(F(g.x)).Append(',').Append(F(g.z)).Append("],\"start\":[").Append(F(st.x)).Append(',').Append(F(st.z)).Append("],\"rooms\":[");
                bool first = true;
                foreach (Room r in Rooms(d))
                {
                    if (!first) sb.Append(','); first = false;
                    Vector3 p = r.transform.position;
                    sb.Append("[").Append(F(p.x)).Append(',').Append(F(p.z)).Append(',').Append(F(r.m_size.x)).Append(',').Append(F(r.m_size.z)).Append(',').Append(F(r.transform.eulerAngles.y)).Append(',').Append(r.m_endCap ? 1 : 0).Append("]");
                }
                sb.Append("],\"markers\":[");
                int n = z != null ? z.GetInt(KCount, 0) : 0;
                for (int k = 0; k < n; k++)
                {
                    if (k > 0) sb.Append(',');
                    Vector3 m = z.GetVec3($"evh_dd_m{k}", Vector3.zero);
                    sb.Append("[").Append(F(m.x)).Append(',').Append(F(m.z)).Append(',').Append(z.GetInt($"evh_dd_k{k}", 0)).Append(',').Append(z.GetInt($"evh_dd_r{k}", 0)).Append("]");
                }
                sb.Append("]}");
            }
            sb.Append("]}");
            string path = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "deep_view.json");
            System.IO.File.WriteAllText(path, sb.ToString());
            Plugin.Log.LogInfo($"{Tag} [試] 俯瞰の材料を書いた: {path}（{layers.Count} 層）");
        }

        private static void OwnSurface(DungeonGenerator dg, out Vector3 pos, out string name)
        {
            pos = SurfaceEntrance(dg); name = "?";
            if (ZoneSystem.instance != null && ZoneSystem.instance.m_locationInstances.TryGetValue(ZoneSystem.GetZone(dg.transform.position), out var li))
                name = li.m_location?.m_prefabName ?? "?";
        }

        private static Vector3 FarRoom(DungeonGenerator d)
        {
            Vector3 st = StartPos(d);
            Room far = Rooms(d).Where(r => !r.m_endCap).OrderByDescending(r => (r.transform.position - st).sqrMagnitude).FirstOrDefault();
            return far != null ? far.transform.position + Vector3.up * 0.5f : st;
        }

        private static ZDO PlaceTomb(Vector3 pos)
        {
            GameObject tp = ZNetScene.instance.GetPrefab("Player_tombstone");
            if (tp == null) return null;
            GameObject go = UnityEngine.Object.Instantiate(tp, pos, Quaternion.identity);
            ZNetView nv = go.GetComponent<ZNetView>();
            return nv != null && nv.IsValid() ? nv.GetZDO() : null;
        }

        private static void RespawnTest(DungeonGenerator dg, int no)
        {
            string tag = $"{Tag} [試] 生き返り{no}";
            Vector3 surface = SurfaceEntrance(dg);
            DungeonGenerator l2 = LayerAbove(dg, create: true);
            DungeonGenerator l3 = l2 != null ? LayerAbove(l2, create: true) : null;
            foreach (var (d, ln) in new[] { (dg, 1), (l3, 3) })
            {
                if (d == null) { Plugin.Log.LogWarning($"{tag} 層{ln} が無い"); continue; }
                Vector3 death = FarRoom(d);
                bool inDg = RespawnChoice.DungeonEntrance(death, out Vector3 ent);
                Vector3 sp = Vector3.zero;
                bool land = inDg && RespawnChoice.EntranceLand(ent, out sp);
                Plugin.Log.LogInfo($"{tag} 層{ln} の奥 ({death.x:F0},{death.y:F0},{death.z:F0}) で死んだら: ダンジョンの中={inDg}（{RespawnChoice.LastEntranceNote}）・陸={land}・入口 ({ent.x:F0},{ent.y:F0},{ent.z:F0})・生き返り先 ({sp.x:F0},{sp.y:F0},{sp.z:F0})（入口から {new Vector2(sp.x - ent.x, sp.z - ent.z).magnitude:F0}m・地上の入口の場所から {new Vector2(sp.x - surface.x, sp.z - surface.z).magnitude:F0}m）");
                ZDO tomb = PlaceTomb(death);
                if (tomb == null) { Plugin.Log.LogWarning($"{tag} 墓石を置けなかった"); continue; }
                Vector3 before = tomb.GetPosition();
                DayOffset++;
                bool done = Refresh(d);
                Vector3 after = tomb.GetPosition();
                Plugin.Log.LogInfo($"{tag} 層{ln} の墓石: 作り直し{(done ? "" : "（されなかった）")}の前 ({before.x:F0},{before.y:F0},{before.z:F0}) → 後 ({after.x:F0},{after.y:F0},{after.z:F0})（地上の入口 ({surface.x:F0},{surface.y:F0},{surface.z:F0}) から {Vector3.Distance(after, surface):F1}m）・墓石の ZDO は{(tomb.IsValid() ? "残った" : "消えた")}");
            }
        }

        private static void Bench(DungeonGenerator dg, int no)
        {
            string tag = $"{Tag} [試] 墓{no}";
            List<string> r1 = RoomSig(dg); var c1 = ChestSig(dg);
            DayOffset++;
            bool ok = Refresh(dg);
            List<string> r2 = RoomSig(dg); var c2 = ChestSig(dg);
            int sameRooms = r1.Intersect(r2).Count();
            int samePos = c1.Keys.Intersect(c2.Keys).Count();
            int sameItems = c1.Keys.Intersect(c2.Keys).Count(k => c1[k] == c2[k]);
            Plugin.Log.LogInfo($"{tag} 作り直し{(ok ? "" : "（されなかった）")}: 部屋 {r1.Count}→{r2.Count}（同じ部品が同じ位置 {sameRooms}）・箱 {c1.Count}→{c2.Count}（同じ位置 {samePos}・そのうち中身も同じ {sameItems}）");
            string ex1 = c1.Values.FirstOrDefault(v => v.Length > 0) ?? "-", ex2 = c2.Values.FirstOrDefault(v => v.Length > 0) ?? "-";
            Plugin.Log.LogInfo($"{tag} 箱の中身の例: 前 [{ex1}] → 後 [{ex2}]");

            var layers = new List<DungeonGenerator>();
            DungeonGenerator cur = dg;
            for (int n = 2; n <= DeepDungeonConfig.BenchLayers.Value; n++)
            {
                DungeonGenerator next = LayerAbove(cur, create: true);
                if (next == null) { Plugin.Log.LogWarning($"{tag} 層{n} を作れなかった"); break; }
                layers.Add(next);
                cur = next;
            }
            DungeonGenerator again = LayerAbove(dg, create: true);
            Plugin.Log.LogInfo($"{tag} 層2 をもう一度求めたら{(layers.Count > 0 && again == layers[0] ? "同じ物を使い回した" : "別の物になった")}");

            if (layers.Count > 0)
            {
                DayOffset++;
                int gone = 0;
                foreach (DungeonGenerator l in layers) if (l != null && Refresh(l)) gone++;
                Plugin.Log.LogInfo($"{tag} 日が進んだので深い層を消した: {gone}/{layers.Count}（次に下り口に着いたら作り直す）");
            }

            if (no == 1)
                for (int layer = 1; layer <= Mathf.Max(1, DeepDungeonConfig.BenchLayers.Value); layer++)
                {
                    var hist = new int[6];
                    for (int i = 0; i < 4000; i++) hist[RollStars(layer)]++;
                    Plugin.Log.LogInfo($"{Tag} [試] 星の表 層{layer}: 表 [{string.Join(",", Row(layer))}] → 4000回振って 星0..5 = [{string.Join(",", hist.Select(h => (h * 100f / 4000f).ToString("F1")))}]%");
                }
        }
    }

    // ───────────────────────── 当て先

    [HarmonyPatch(typeof(DungeonGenerator), nameof(DungeonGenerator.Generate), new[] { typeof(int), typeof(ZoneSystem.SpawnMode) })]
    public static class DeepDungeon_Generate
    {
        private static void Postfix(DungeonGenerator __instance, int seed, ZoneSystem.SpawnMode mode)
        {
            try { DeepDungeon.AfterGenerate(__instance, seed, mode); }
            catch (Exception e) { Plugin.Log.LogError($"{DeepDungeon.Tag} 生成の後で落ちた: {e}"); }
        }
    }

    [HarmonyPatch(typeof(DungeonGenerator), "Awake")]
    public static class DeepDungeon_Awake
    {
        private static void Postfix(DungeonGenerator __instance)
        {
            try
            {
                if (!DeepDungeon.On || !DeepDungeon.Target(__instance)) return;
                if (DeepDungeon.IsServer)
                {
                    if (DeepDungeon.LayerOf(__instance) > 0) DeepDungeon.Live.Add(__instance);
                    else DeepDungeon.ConvertIfOld(__instance);
                }
                else if (__instance.GetComponent<DeepDungeonWatch>() == null)
                    __instance.gameObject.AddComponent<DeepDungeonWatch>();
            }
            catch (Exception e) { FirstN.Log("dd_awake", 2, $"{DeepDungeon.Tag} Awake の後で落ちた: {e.Message}"); }
        }
    }

    /// <summary>友人の端末: サーバーが作り直して部屋の並び（s_roomData）が変わったら、並べ直す（未確認・クライアントで試していない）。</summary>
    internal class DeepDungeonWatch : MonoBehaviour
    {
        private static readonly MethodInfo AwakeM = AccessTools.Method(typeof(DungeonGenerator), "Awake");
        private DungeonGenerator _dg;
        private int _hash;
        private float _next;

        private static int Hash(DungeonGenerator dg)
        {
            ZDO z = DeepDungeon.Zdo(dg);
            byte[] b = z?.GetByteArray(ZDOVars.s_roomData, null);
            if (b == null) return 0;
            unchecked { int h = (int)2166136261; foreach (byte x in b) h = (h ^ x) * 16777619; return h ^ b.Length; }
        }

        private void Start() { _dg = GetComponent<DungeonGenerator>(); _hash = Hash(_dg); }

        private void Update()
        {
            if (_dg == null || Time.time < _next) return;
            _next = Time.time + 1f;
            int h = Hash(_dg);
            if (h == 0 || h == _hash) return;
            _hash = h;
            _dg.Clear();
            AwakeM?.Invoke(_dg, null);
            Plugin.Log.LogInfo($"{DeepDungeon.Tag} サーバーが作り直したので部屋を並べ直した（{_dg.transform.position}）");
        }
    }

    [HarmonyPatch(typeof(CreatureLevels), nameof(CreatureLevels.RollLevel))]
    public static class DeepDungeon_RollLevel
    {
        private static bool Prefix(Character character, ref int __result)
        {
            if (!DeepDungeon.On || character == null || character.IsBoss()) return true;
            int layer = DeepDungeon.LayerAt(character.transform.position);
            if (layer <= 0) return true;
            int level = DeepDungeon.RollStars(layer) + 1;
            if (CreatureLevels.MinLevelHint > level) level = CreatureLevels.MinLevelHint;
            __result = level;
            FirstN.Log("dd_star", 5, $"{DeepDungeon.Tag} 層{layer} の {character.name} を階層の表で星{level - 1}にした");
            return false;
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    public static class DeepDungeon_Game_Start
    {
        private static void Postfix(Game __instance)
        {
            try
            {
                DeepDungeon.RegisterRpc();
                DeepEdge.RegisterRpc();
                __instance.gameObject.AddComponent<DeepDungeonTicker>();
                Plugin.Log.LogInfo($"{DeepDungeon.Tag} 見回りを付けた（{__instance.gameObject.name}）");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{DeepDungeon.Tag} 登録で落ちた: {e.Message}"); }
        }
    }

    internal class DeepDungeonTicker : MonoBehaviour
    {
        private float _next;
        private int _runs;
        private void Update()
        {
            if (Time.time < _next) return;
            _runs++;
            if (_runs == 1 || _runs % 60 == 0) Plugin.Log.LogInfo($"{DeepDungeon.Tag} 見回り {_runs} 回目（サーバー={DeepDungeon.IsServer}・有効={DeepDungeon.On}）");
            _next = Time.time + (DeepDungeonConfig.CheckSeconds?.Value ?? 1f);
            try { DeepDungeon.Tick(); }
            catch (Exception e) { FirstN.Log("dd_tick", 3, $"{DeepDungeon.Tag} 見回りで落ちた: {e}"); }
        }
    }
}
