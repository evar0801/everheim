using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 121_BlackForestScatter — 散り散りの黒い森（[V-100] 作者の原案・[V-173] A1 で黒い森の趣向に決めた・`docs/design/blackforest_scatter.md`）。
    ///
    /// 壊す当たり前: 「拠点は地続きで広がっていく」。エイクシュルの後、本土と陸続きでない黒い森の島へ散り散りに渡る。
    /// 家へは歩いて帰れない。帰り道は自分で作る（仲間と合流する・ポータルを建てる・船を作る）。
    ///
    /// 形（2026-11-10 作者決裁「倒れた場にいた人を3分後にまとめて強制的に飛ばす形にしておいて。来る日が違う人は、普通に倒させればいい。一人でエイクシュルをね。」）:
    ///   S1 Forced … 既定。エイクシュルが倒れた場にいた人（ForcedRadius の中・まだ渡っていない人）を、DelaySeconds 秒後にまとめて渡す。
    ///              来る日が違う人は、自分でエイクシュルを呼び直して倒す（倒れるたびに動く）。渡った人は場にいても数えない。
    ///      Stone  … 決10 の既定だった形。祭壇（捧げ物の台）に「渡りの石」。ワールドでエイクシュルが倒されていれば、
    ///              Shift+E で触れると渡る。触れてから GroupSeconds 秒の間に触れた仲間は同じ島へ渡る（一人ひとり、一度きり）。
    ///      Both   … 両方。
    ///   S2 渡るたびに「まだ誰も渡っていない島」を選ぶ（使った島はワールドの鍵 everheim_isle_&lt;番号&gt; に残る）。
    ///      同じ組の人は同じ島の、互いに ScatterMeters ほど離れた場所へ。島が尽きたら本土の最も遠い黒い森。
    ///   S4 島にいる間に死ぬと、ホットバーを残さない（装備中の物だけ残る・65_DeathDrops に1行で効かせる）。
    ///   S3 帰り道には何も足さない（ポータルのレシピは自己検査がゲームから読んでログに出す）。
    ///
    /// 誰が何をするか:
    ///   サーバー … 島の索引（起動後に WorldGenerator を格子で引く・計算だけでゾーンは読まない）・組の受付・行き先と着地点の決定・使った島の鍵
    ///   各端末   … 石に触れる（サーバーへ頼む）・行き先を受けて自分で飛ぶ（Player.TeleportTo の遠距離。着地はバニラの UpdateTeleport が床を探す）
    ///              ・渡った印（Player の uniques）と島の範囲（m_customData）を自分のキャラクターに残す
    ///   🔴 サーバーから他人の Player.TeleportTo は呼ばない（反証 R3）。行き先を RPC で渡し、本人の端末が飛ぶ。
    /// </summary>
    internal static class BlackForestScatterConfig
    {
        public const string Section = "121_BlackForestScatter";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Mode;
        public static ConfigEntry<float> GroupSeconds;
        public static ConfigEntry<float> DelaySeconds;
        public static ConfigEntry<float> ForcedRadius;
        public static ConfigEntry<float> ScatterMeters;
        public static ConfigEntry<int> MinIslandCells;
        public static ConfigEntry<float> MaxDistance;
        public static ConfigEntry<bool> IslandDropsHotbar;
        public static ConfigEntry<bool> IncludeNearby;
        public static ConfigEntry<float> ArrivalShieldSeconds;
        public static ConfigEntry<float> IslandRespawnMinutes;
        public static ConfigEntry<bool> SelfTestFlag;
        public static ConfigEntry<bool> PortalAtBed;
        public static ConfigEntry<string> PortalName;
        public static ConfigEntry<bool> GraveRespawnUntilPortal;
        public static ConfigEntry<float> PortalSpacing;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で散り散りの黒い森（エイクシュルの後、本土と陸続きでない黒い森の島へ渡る）を有効にする。false で石も強制の渡りも止める。");
            Mode = config.Bind(Section, "Mode", "Forced",
                new ConfigDescription(
                    "Forced＝エイクシュルが倒れた場にいた人（まだ渡っていない人）を DelaySeconds 秒後にまとめて渡す（既定・2026-11-10 作者決裁。来る日が違う人は自分でエイクシュルを倒し直す）。" +
                    "Stone＝祭壇の渡りの石に各自が好きなときに触れて渡る。Both＝両方。",
                    new AcceptableValueList<string>("Stone", "Forced", "Both")));
            GroupSeconds = config.Bind(Section, "GroupSeconds", 20f,
                new ConfigDescription("石に最初に触れてから渡るまでの秒数。この間に石に触れた人は同じ島へ渡る（仲間と揃って渡れる）。",
                    new AcceptableValueRange<float>(3f, 120f)));
            DelaySeconds = config.Bind(Section, "DelaySeconds", 15f,
                new ConfigDescription("Forced: エイクシュルが倒れてから渡るまでの秒数。戦利品を拾うだけの時間（2026-11-19 作者「結構すぐTPさせないと荷物をしまいに行けちゃう」で 180→15）。",
                    new AcceptableValueRange<float>(5f, 1800f)));
            // 前の既定（180＝原案の3分）のままの cfg は新しい既定へ移す（作者が手で変えた値は触らない）
            if (Mathf.Approximately(DelaySeconds.Value, 180f)) DelaySeconds.Value = 15f;
            ForcedRadius = config.Bind(Section, "ForcedRadius", 120f,
                new ConfigDescription("Forced: IncludeNearby = true のとき、エイクシュルが倒れた場所からこの半径（m）の中にいた人も渡す。",
                    new AcceptableValueRange<float>(10f, 1000f)));
            ScatterMeters = config.Bind(Section, "ScatterMeters", 200f,
                new ConfigDescription("同じ組の人どうしを、島の中でこのくらい離して降ろす（m）。島が小さければ島の中で最も離れた所。0 で同じ場所。",
                    new AcceptableValueRange<float>(0f, 2000f)));
            MinIslandCells = config.Bind(Section, "MinIslandCells", 6,
                new ConfigDescription("島とみなす黒い森の広さの下限（64m 四方のマス目の数。6 で約 2.5 万㎡＝約 160m 四方）。小島に降ろさないため。",
                    new AcceptableValueRange<int>(1, 1000)));
            MaxDistance = config.Bind(Section, "MaxDistance", 7000f,
                new ConfigDescription("ワールドの中心からこの距離（m）より遠い島は選ばない（霧の地・灰の地・極北の近くへ飛ばさないため）。",
                    new AcceptableValueRange<float>(1000f, 10000f)));
            IncludeNearby = config.Bind(Section, "IncludeNearby", false,
                "Forced: false＝ボスを殴った人だけ渡す（バニラがボスに付ける「殴った人」の印。戦いの途中でやられて家で起きた人も、殴っていれば渡る・既定）。" +
                "true＝殴っていなくても、倒れた場所から ForcedRadius の中にいた人も渡す。");
            ArrivalShieldSeconds = config.Bind(Section, "ArrivalShieldSeconds", 20f,
                new ConfigDescription("着地してからこの秒数はダメージを受けない（飛んでいる間・読み込み中はバニラでも受けない）。島で起き上がった直後も同じ。着いてすぐ湧いた敵に殴られて、何もできずに倒れないため。",
                    new AcceptableValueRange<float>(0f, 120f)));
            IslandRespawnMinutes = config.Bind(Section, "IslandRespawnMinutes", 30f,
                new ConfigDescription("着地してからこの分数のうちに島で倒れると、家ではなく上陸地点で起き上がる（墓標は島にあり、すぐ取り戻せる）。その間に島で寝床を作れば、以降はバニラどおりそこで起きる。0 で使わない（倒れると家で起きる）。",
                    new AcceptableValueRange<float>(0f, 600f)));
            IslandDropsHotbar = config.Bind(Section, "IslandDropsHotbar", true,
                "true で、渡った島で倒れて島の外（家の寝床）で起きるときだけ、ホットバーを残さない（装備中の物だけ残る）。死に戻りを家への近道にしないため（反証 R2）。" +
                "上陸地点で起きる（IslandRespawnMinutes の中）・島に作った寝床で起きる、ならいつもどおり残す。");
            SelfTestFlag = config.Bind(Section, "ScatterSelfTest", false,
                "検証用（🔴 名前を SelfTest にしない: verify_boot.ps1 が `SelfTest = ` の行を全部 false に書き換える）。" +
                "true か、config フォルダに目印のファイル everheim_scatter_selftest を置くと、専用サーバーが起動後に1回、" +
                "島の索引・行き先の決定・着地点の床・エイクシュルを倒したときの流れをログに出す（複製だけで使う）。");

            PortalAtBed = config.Bind(Section, "PortalAtBed", true,
                "true で、島へ渡る直前に、寝床（無ければ今いる場所）のそばの空いた所へポータルを自動で建てる（2026-11-19 作者「ベッドの近くの空きスペースにポータルを自動で設置するようにしたい」）。" +
                "寝床のそばに同じ名前のポータルがもうあれば建てない。");
            PortalName = config.Bind(Section, "PortalName", "最初の大陸", "自動で建てるポータルの名前。");
            GraveRespawnUntilPortal = config.Bind(Section, "GraveRespawnUntilPortal", true,
                "true で、渡ってから自動で建てたポータル（PortalName）のそばへ来るまでは、倒れたら墓標のそばで起き上がる（2026-11-19 作者「建てられたポータルにアクセスするまで自動的に死んだ墓の近くでスポーンする」）。");

            ServerConfig.Register("scOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("scPortal", () => PortalAtBed.Value ? "1" : "0");
            ServerConfig.Register("scPortalName", () => PortalName.Value);
            PortalSpacing = config.Bind(Section, "PortalSpacing", 100f,
                "自動で建てたポータルの周り何mには、ほかの人のポータルを建てない（その人は近くのポータルを使う）。" +
                "名前は、スキルの最高レベルが高い人から順に PortalName・PortalName+B・+C…と空いているものを取る（2026-11-19 作者）。");
            ServerConfig.Register("scGrave", () => GraveRespawnUntilPortal.Value ? "1" : "0");
            ServerConfig.Register("scMode", () => Mode.Value);
            ServerConfig.Register("scWin", () => ServerConfig.Num(GroupSeconds.Value));
            ServerConfig.Register("scHb", () => IslandDropsHotbar.Value ? "1" : "0");
            ServerConfig.Register("scShield", () => ServerConfig.Num(ArrivalShieldSeconds.Value));
            ServerConfig.Register("scResp", () => ServerConfig.Num(IslandRespawnMinutes.Value));

            Plugin.Log.LogInfo(BlackForestScatter.Tag + $"ready enabled={(Enabled.Value ? 1 : 0)} mode={Mode.Value}" +
                               $" group={ServerConfig.Num(GroupSeconds.Value)}s delay={ServerConfig.Num(DelaySeconds.Value)}s" +
                               $" R={ServerConfig.Num(ForcedRadius.Value)} scatter={ServerConfig.Num(ScatterMeters.Value)}" +
                               $" minCells={MinIslandCells.Value} maxDist={ServerConfig.Num(MaxDistance.Value)}" +
                               $" hotbar={(IslandDropsHotbar.Value ? 1 : 0)} nearby={(IncludeNearby.Value ? 1 : 0)}" +
                               $" shield={ServerConfig.Num(ArrivalShieldSeconds.Value)}s respawn={ServerConfig.Num(IslandRespawnMinutes.Value)}min");
        }

        public static bool On() => Enabled != null && ServerConfig.GetInt("scOn", Enabled.Value ? 1 : 0) == 1;
        /// <summary>サーバー自身は自分の cfg を読む（ServerConfig の控えは端末へ配る用で、起動時の値のまま）。端末はサーバーから届いた値。</summary>
        public static string ModeNow => Mode == null ? "Forced"
            : (ZNet.instance != null && ZNet.instance.IsServer()) ? Mode.Value : ServerConfig.GetString("scMode", Mode.Value);
        public static bool StoneOn() => On() && (ModeNow == "Stone" || ModeNow == "Both");
        public static bool ForcedOn() => On() && (ModeNow == "Forced" || ModeNow == "Both");
        public static float Window => ServerConfig.GetFloat("scWin", GroupSeconds.Value);
        public static float ShieldSeconds => ArrivalShieldSeconds == null ? 20f : ServerConfig.GetFloat("scShield", ArrivalShieldSeconds.Value);
        public static float RespawnMinutes => IslandRespawnMinutes == null ? 30f : ServerConfig.GetFloat("scResp", IslandRespawnMinutes.Value);
        public static bool PortalOn() => PortalAtBed != null && ServerConfig.GetInt("scPortal", PortalAtBed.Value ? 1 : 0) == 1;
        public static string PortalTag => PortalName == null ? "最初の大陸" : ServerConfig.GetString("scPortalName", PortalName.Value);
        public static float Spacing => PortalSpacing == null ? 100f : PortalSpacing.Value;   // サーバーだけが使う
        public static bool GraveOn() => GraveRespawnUntilPortal != null && ServerConfig.GetInt("scGrave", GraveRespawnUntilPortal.Value ? 1 : 0) == 1;
        public static bool HotbarDrops() => IslandDropsHotbar != null && ServerConfig.GetInt("scHb", IslandDropsHotbar.Value ? 1 : 0) == 1;
    }

    internal static class BlackForestScatter
    {
        public const string Tag = "[Everheim][Scatter] ";
        public const string BossKey = "defeated_eikthyr";
        public const string FiredKey = "everheim_scatter_fired";   // 強制の渡りを1回やった印（ワールドの鍵）
        public const string CrossedKey = "everheim_scatter_crossed";
        /// <summary>プレイヤーの ZDO に出す「渡った」印。uniques はサーバーから読めないので、本人の端末が自分の ZDO に写す（Forced で渡った人を数えないため）。</summary>
        public const string CrossedZdoKey = "everheim_sc_crossed";
        public const string IsleData = "everheim_scatter_isle";
        public const string IsleSpotData = "everheim_scatter_spot";     // 上陸地点 x,y,z
        public const string IsleUntilData = "everheim_scatter_until";
        public const string GraveData = "everheim_scatter_grave";      // 1＝自動で建てたポータルのそばへ来るまで、倒れたら墓標のそばで起きる   // 島で起きる猶予の終わり（ZNet の時刻・秒）
        public const string UsedKeyPrefix = "everheim_isle_";
        public const string PortalNameData = "everheim_scatter_portal";  // 自分の「最初の大陸」の名前（共有したら相手の名前）
        public const string GuardData = "everheim_scatter_guarding";     // 1＝自分が建てたポータルにまだ守りが掛かっている
        /// <summary>自動で建てたポータルの ZDO: 建てた人の playerID と、本人が近づくまでの守り。</summary>
        public const string ZdoPortalOwner = "everheim_sc_portal_owner";
        public const string ZdoPortalGuard = "everheim_sc_portal_guard";

        private const string RpcAsk = "Everheim_Scatter_Ask";
        private const string RpcGo = "Everheim_Scatter_Go";
        private const string RpcMsg = "Everheim_Scatter_Msg";
        private const string RpcKill = "Everheim_Scatter_Kill";
        private const string RpcPortalAsk = "Everheim_Scatter_PortalAsk";
        private const string RpcPortalAns = "Everheim_Scatter_PortalAns";

        // ================================================================ 島の索引（サーバー）
        public const float Step = 64f;
        public const float WorldRadius = 10000f;
        private static int _n;                 // 1辺のマス数
        private static byte[] _cell;           // 0=海・端 1=陸 2=陸かつ黒い森
        private static int[] _comp;            // 陸の塊の番号（-1=海）
        private static int _scan = -1;         // 索引を作った行（-1=まだ／_n=済み）
        public static int Mainland = -1;
        public static Vector3 MainlandAnchor;
        public static readonly List<Island> Islands = new List<Island>();
        public static int LandComps;
        public static float IndexSeconds;
        private static float _scanStart;

        public class Island
        {
            public int Id;                     // 塊の中の最小のマス番号（ワールドの生成は決まっているので、起動ごとに同じ）
            public Vector3 Center;             // 黒い森のマスの重心
            public float Radius;               // 塊の全マスの重心からの最大距離＋1マス
            public readonly List<int> Forest = new List<int>();
            public bool HasElder;              // 長老の祭壇（GDKing）がこの島にある
            public string Key => UsedKeyPrefix + Id;
        }

        public static bool IndexReady => _scan >= 0 && _n > 0 && _scan >= _n;

        private static Vector3 CellPos(int i) => new Vector3(-WorldRadius + (i % _n + 0.5f) * Step, 0f, -WorldRadius + (i / _n + 0.5f) * Step);

        private static int CellOf(Vector3 p)
        {
            int x = Mathf.Clamp(Mathf.FloorToInt((p.x + WorldRadius) / Step), 0, _n - 1);
            int z = Mathf.Clamp(Mathf.FloorToInt((p.z + WorldRadius) / Step), 0, _n - 1);
            return z * _n + x;
        }

        /// <summary>1フレームに数行ずつ格子を引く（約 9.8 万マス）。終わったら塊を数えて島を選ぶ。</summary>
        public static void BuildIndexStep()
        {
            WorldGenerator wg = WorldGenerator.instance;
            if (wg == null) return;
            if (_scan < 0)
            {
                _n = Mathf.CeilToInt(2f * WorldRadius / Step);
                _cell = new byte[_n * _n];
                _scan = 0;
                _scanStart = Time.realtimeSinceStartup;
            }
            if (_scan >= _n) return;
            int rows = 0;
            while (_scan < _n && rows < 8)
            {
                int z = _scan;
                for (int x = 0; x < _n; x++)
                {
                    int i = z * _n + x;
                    Vector3 p = CellPos(i);
                    if (p.x * p.x + p.z * p.z > WorldRadius * WorldRadius) continue;
                    Heightmap.Biome b = wg.GetBiome(p.x, p.z);
                    if (b == Heightmap.Biome.Ocean || b == Heightmap.Biome.AshLands || b == Heightmap.Biome.DeepNorth) continue;
                    _cell[i] = (byte)(b == Heightmap.Biome.BlackForest ? 2 : 1);
                }
                _scan++;
                rows++;
            }
            if (_scan >= _n) FinishIndex();
        }

        private static void FinishIndex()
        {
            _comp = new int[_n * _n];
            for (int i = 0; i < _comp.Length; i++) _comp[i] = -1;
            var stack = new Stack<int>();
            var compCells = new List<List<int>>();
            for (int s = 0; s < _cell.Length; s++)
            {
                if (_cell[s] == 0 || _comp[s] >= 0) continue;
                int id = compCells.Count;
                var cells = new List<int>();
                compCells.Add(cells);
                _comp[s] = id;
                stack.Push(s);
                while (stack.Count > 0)
                {
                    int c = stack.Pop();
                    cells.Add(c);
                    int cx = c % _n, cz = c / _n;
                    // 8 近傍（斜めに触れている陸も地続きとみなす＝島を少なめに数える側へ倒す）
                    for (int dz = -1; dz <= 1; dz++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dz == 0) continue;
                            int nx = cx + dx, nz = cz + dz;
                            if (nx < 0 || nz < 0 || nx >= _n || nz >= _n) continue;
                            int nb = nz * _n + nx;
                            if (_cell[nb] == 0 || _comp[nb] >= 0) continue;
                            _comp[nb] = id;
                            stack.Push(nb);
                        }
                }
            }
            LandComps = compCells.Count;

            // 本土＝スタート地点（StartTemple）のある塊。見つからなければ中心に最も近い陸の塊。
            MainlandAnchor = Vector3.zero;
            try
            {
                if (ZoneSystem.instance != null && ZoneSystem.instance.FindClosestLocation("StartTemple", Vector3.zero, out ZoneSystem.LocationInstance li))
                    MainlandAnchor = li.m_position;
            }
            catch { }
            Mainland = NearestLandComp(MainlandAnchor);

            // 2026-11-21 作者「エイクシュル後tpイベントは長老のいる大陸がいい。」→ 長老の祭壇がある陸の塊を控える
            var elderComps = new HashSet<int>();
            try
            {
                if (ZoneSystem.instance != null)
                    foreach (ZoneSystem.LocationInstance loc in ZoneSystem.instance.GetLocationList())
                        if (loc.m_location != null && loc.m_location.m_prefabName == "GDKing")
                        {
                            int c = _comp[CellOf(loc.m_position)];
                            if (c < 0) c = NearestLandComp(loc.m_position);
                            if (c >= 0) elderComps.Add(c);
                        }
            }
            catch (System.Exception e) { Plugin.Log.LogWarning(Tag + "長老の祭壇を数えられなかった: " + e.Message); }

            Islands.Clear();
            int minCells = BlackForestScatterConfig.MinIslandCells != null ? BlackForestScatterConfig.MinIslandCells.Value : 6;
            float maxDist = BlackForestScatterConfig.MaxDistance != null ? BlackForestScatterConfig.MaxDistance.Value : 7000f;
            for (int id = 0; id < compCells.Count; id++)
            {
                if (id == Mainland) continue;
                List<int> cells = compCells[id];
                var isl = new Island { Id = int.MaxValue };
                Vector3 all = Vector3.zero, bf = Vector3.zero;
                foreach (int c in cells)
                {
                    if (c < isl.Id) isl.Id = c;
                    all += CellPos(c);
                    if (_cell[c] == 2) { isl.Forest.Add(c); bf += CellPos(c); }
                }
                if (isl.Forest.Count < minCells) continue;
                bf /= isl.Forest.Count;
                all /= cells.Count;
                if (bf.magnitude > maxDist) continue;
                float r = 0f;
                foreach (int c in cells) r = Mathf.Max(r, (CellPos(c) - all).magnitude);
                isl.Center = all;
                isl.Radius = r + Step;
                isl.HasElder = elderComps.Contains(id);
                Islands.Add(isl);
            }
            // 中心（＝スタート地点の側）に近い島から使う
            // 長老の祭壇がある島を先に、その中で中心に近いものから
            Islands.Sort((a, b) => a.HasElder != b.HasElder ? (a.HasElder ? -1 : 1) : ForestCentroid(a).magnitude.CompareTo(ForestCentroid(b).magnitude));
            int elderIsles = 0;
            foreach (Island i in Islands) if (i.HasElder) elderIsles++;
            Plugin.Log.LogInfo(Tag + $"長老の祭壇: 陸の塊 {elderComps.Count} 個（本土に {(elderComps.Contains(Mainland) ? "あり" : "なし")}）・長老のいる島 {elderIsles} 個を先に使う");
            IndexSeconds = Time.realtimeSinceStartup - _scanStart;
            Plugin.Log.LogInfo(Tag + $"島の索引: マス {_n}x{_n}（{Step:0}m）・陸の塊 {LandComps}・本土={Mainland}" +
                               $"（起点 ({MainlandAnchor.x:0},{MainlandAnchor.z:0})）・黒い森の島 {Islands.Count}・使用済み {UsedCount()}・{IndexSeconds:0.0}s");
        }

        public static Vector3 ForestCentroid(Island isl)
        {
            Vector3 s = Vector3.zero;
            foreach (int c in isl.Forest) s += CellPos(c);
            return isl.Forest.Count > 0 ? s / isl.Forest.Count : isl.Center;
        }

        private static int NearestLandComp(Vector3 p)
        {
            int best = -1;
            float bd = float.MaxValue;
            int c0 = CellOf(p);
            int cx0 = c0 % _n, cz0 = c0 / _n;
            for (int r = 0; r < 40 && best < 0; r++)
                for (int dz = -r; dz <= r; dz++)
                    for (int dx = -r; dx <= r; dx++)
                    {
                        int nx = cx0 + dx, nz = cz0 + dz;
                        if (nx < 0 || nz < 0 || nx >= _n || nz >= _n) continue;
                        int i = nz * _n + nx;
                        if (_comp[i] < 0) continue;
                        float d = (CellPos(i) - p).sqrMagnitude;
                        if (d < bd) { bd = d; best = _comp[i]; }
                    }
            return best;
        }

        public static int CompAt(Vector3 p) => IndexReady ? _comp[CellOf(p)] : -2;

        public static bool Used(Island isl) => ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey(isl.Key);

        public static int UsedCount()
        {
            int k = 0;
            foreach (Island i in Islands) if (Used(i)) k++;
            return k;
        }

        // ================================================================ 行き先の決定（サーバー）
        public class Plan
        {
            public Island Isle;                // null なら本土の遠い黒い森（島が尽きた）
            public Vector3 Center;
            public float Radius;
            public readonly List<Vector3> Spots = new List<Vector3>();
            public string Where => Isle != null ? $"島 {Isle.Id}{(Isle.HasElder ? "・長老あり" : "")}（({Isle.Center.x:0},{Isle.Center.z:0})・黒い森 {Isle.Forest.Count} マス）" : "本土の遠い黒い森（島が尽きた）";
        }

        /// <summary>n 人の組の行き先。まだ誰も渡っていない島のうち、中心に近いもの。島の中で互いに ScatterMeters ほど離す。</summary>
        public static Plan MakePlan(int n, Vector3 from)
        {
            if (!IndexReady || n <= 0) return null;
            var plan = new Plan();
            List<int> pool = null;
            foreach (Island isl in Islands)
            {
                if (Used(isl)) continue;
                plan.Isle = isl;
                plan.Center = isl.Center;
                plan.Radius = isl.Radius;
                pool = isl.Forest;
                break;
            }
            if (pool == null)
            {
                // 島が尽きた: 本土の黒い森のうち、組のいる所から最も遠い（MaxDistance の内側）マスの周り
                float maxDist = BlackForestScatterConfig.MaxDistance != null ? BlackForestScatterConfig.MaxDistance.Value : 7000f;
                int far = -1;
                float fd = -1f;
                for (int i = 0; i < _cell.Length; i++)
                {
                    if (_cell[i] != 2 || _comp[i] != Mainland) continue;
                    Vector3 p = CellPos(i);
                    if (p.magnitude > maxDist) continue;
                    float d = (p - from).sqrMagnitude;
                    if (d > fd) { fd = d; far = i; }
                }
                if (far < 0) return null;
                pool = new List<int>();
                Vector3 fp = CellPos(far);
                for (int i = 0; i < _cell.Length; i++)
                    if (_cell[i] == 2 && _comp[i] == Mainland && (CellPos(i) - fp).magnitude <= 600f) pool.Add(i);
                plan.Center = fp;
                plan.Radius = 600f;
            }
            ChooseSpots(pool, n, plan.Spots);
            return plan.Spots.Count == n ? plan : null;
        }

        private static bool LandHeight(Vector3 p, out float h)
        {
            h = 0f;
            WorldGenerator wg = WorldGenerator.instance;
            if (wg == null) return false;
            h = wg.GetHeight(p.x, p.z);
            float water = ZoneSystem.instance != null ? ZoneSystem.instance.m_waterLevel : 30f;
            return h > water + 1f && wg.GetBiome(p.x, p.z) == Heightmap.Biome.BlackForest;
        }

        /// <summary>最初の1人は黒い森の重心に最も近いマス。2人目からは、既に選んだ所から ScatterMeters 以上離れたうちで最も近いマス（無ければ最も離れたマス）。</summary>
        private static void ChooseSpots(List<int> pool, int n, List<Vector3> spots)
        {
            float scatter = BlackForestScatterConfig.ScatterMeters != null ? BlackForestScatterConfig.ScatterMeters.Value : 200f;
            var cand = new List<Vector3>();
            foreach (int c in pool)
            {
                Vector3 p = CellPos(c);
                if (LandHeight(p, out float h)) { p.y = h; cand.Add(p); }
            }
            if (cand.Count == 0) return;
            Vector3 cen = Vector3.zero;
            foreach (Vector3 p in cand) cen += p;
            cen /= cand.Count;
            int first = 0;
            float fd = float.MaxValue;
            for (int i = 0; i < cand.Count; i++)
            {
                float d = Flat(cand[i] - cen);
                if (d < fd) { fd = d; first = i; }
            }
            spots.Add(cand[first]);
            while (spots.Count < n)
            {
                int pick = -1, far = -1;
                float pd = float.MaxValue, md = -1f;
                for (int i = 0; i < cand.Count; i++)
                {
                    float d = float.MaxValue;
                    foreach (Vector3 s in spots) d = Mathf.Min(d, Flat(cand[i] - s));
                    if (d >= scatter && d < pd) { pd = d; pick = i; }
                    if (d > md) { md = d; far = i; }
                }
                spots.Add(cand[pick >= 0 ? pick : far]);
            }
            for (int i = 0; i < spots.Count; i++) spots[i] += Vector3.up * 1.5f;   // 着地は UpdateTeleport の FindFloor が下へ探す
        }

        public static float Flat(Vector3 v) => new Vector2(v.x, v.z).magnitude;

        // ================================================================ 組の受付（サーバー）
        private static readonly Dictionary<long, string> _group = new Dictionary<long, string>();   // 石: 宛先→名前
        private static float _groupEnds = -1f;
        private static Vector3 _groupFrom;
        private class Pending { public float At; public Vector3 Pos; public readonly List<string> Who = new List<string>(); }
        private static readonly List<Pending> _forced = new List<Pending>();
        public static int KillsSeen;
        public static int SkippedCrossed;

        public static bool CrossedZdo(ZDO z) => z != null && z.GetBool(CrossedZdoKey, false);

        /// <summary>本人の端末: uniques の「渡った」を自分の ZDO へ写す（入り直すたび・渡った直後）。</summary>
        public static void MirrorCrossed(Player p)
        {
            if (p == null || p != Player.m_localPlayer || !Crossed(p)) return;
            ZNetView nv = p.GetComponent<ZNetView>();
            if (nv != null && nv.IsValid() && nv.IsOwner()) nv.GetZDO().Set(CrossedZdoKey, true);
        }
        public static string LastSend = "";

        public static bool BossDown() => ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey(BossKey);

        private static void RPC_Ask(long sender, Vector3 pos)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer()) return;
            if (!BlackForestScatterConfig.StoneOn()) { SendMsg(sender, "渡りの石は眠っている（この世界では使わない設定）。"); return; }
            if (!BossDown()) { SendMsg(sender, "渡りの石は眠っている。エイクシュルを倒すと目を覚ます。"); return; }
            if (!IndexReady) { SendMsg(sender, "渡りの石が海の向こうを探っている。少し待ってからもう一度。"); return; }
            if (_groupEnds < 0f)
            {
                _groupEnds = Time.time + BlackForestScatterConfig.Window;
                _groupFrom = pos;
            }
            _group[sender] = NameOf(sender);
            float left = Mathf.Max(0f, _groupEnds - Time.time);
            SendMsg(sender, $"渡りの石が光った。{left:0} 秒後に海の向こうの黒い森へ渡る。その間に石に触れた仲間も同じ島へ。");
            Plugin.Log.LogInfo(Tag + $"石に触れた: {NameOf(sender)}（組 {_group.Count} 人・残り {left:0.0}s）");
        }

        private static void RPC_Kill(long sender, Vector3 pos, ZPackage names)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer()) return;
            var list = new List<string>();
            int n = names.ReadInt();
            for (int i = 0; i < n; i++) list.Add(names.ReadString());
            OnKill(pos, list);
        }

        /// <summary>
        /// サーバーでエイクシュルの死を受けた。Forced なら、ボスを殴った人（＋ IncludeNearby なら倒れた場の近くにいた人）を、
        /// DelaySeconds 後に渡す予約を入れる。戦いの途中でやられて家で起きた人も、殴っていれば飛ぶ（2026-11-10 作者「ボスを殴った人にマークを付けて」）。
        /// </summary>
        public static void OnKill(Vector3 pos, List<string> attackers)
        {
            KillsSeen++;
            if (!BlackForestScatterConfig.ForcedOn())
            {
                Plugin.Log.LogInfo(Tag + $"エイクシュルが倒れた ({pos.x:0},{pos.z:0})。渡りの石が目を覚ます（Mode={BlackForestScatterConfig.ModeNow}）");
                return;
            }
            // 2026-11-21 作者「今回は実験のためいいけど、2戦目以降はこのイベントを発火しないようにしてほしい。」
            // → 強制の渡りはワールドで1回だけ。1回目に印（ワールドの鍵）を立て、2回目以降は渡さない（渡りの石の形は前どおり）
            if (ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey(FiredKey))
            {
                Plugin.Log.LogInfo(Tag + $"エイクシュルが倒れた ({pos.x:0},{pos.z:0})。強制の渡りはこのワールドで済んでいるので、今回は飛ばさない（鍵 {FiredKey}）");
                return;
            }
            ZoneSystem.instance?.SetGlobalKey(FiredKey);
            var p = new Pending { At = Time.time + BlackForestScatterConfig.DelaySeconds.Value, Pos = pos };
            int skipped0 = SkippedCrossed;
            if (attackers != null)
                foreach (string name in attackers)
                    if (!string.IsNullOrEmpty(name) && !p.Who.Contains(name) && !CrossedByName(name)) p.Who.Add(name);
            int marked = p.Who.Count;
            if (BlackForestScatterConfig.IncludeNearby.Value)
                foreach (string name in Nearby(pos, BlackForestScatterConfig.ForcedRadius.Value))
                    if (!p.Who.Contains(name)) p.Who.Add(name);
            _forced.Add(p);
            foreach (string name in p.Who)
            {
                long uid = UidOf(name);
                if (uid != 0) SendMsg(uid, $"エイクシュルの角が森を呼んでいる。{BlackForestScatterConfig.DelaySeconds.Value:0} 秒後、ボスに挑んだ者は海の向こうの黒い森へ散り散りに飛ばされる。");
            }
            Plugin.Log.LogInfo(Tag + $"エイクシュルが倒れた ({pos.x:0},{pos.z:0})。殴った人 {marked} 人・近くの人 {p.Who.Count - marked} 人を {BlackForestScatterConfig.DelaySeconds.Value:0}s 後に渡す" +
                               $"（もう渡った人 {SkippedCrossed - skipped0} 人は数えない）: {string.Join(", ", p.Who.ToArray())}");
        }

        /// <summary>ボスを受け持っていた端末: ボスの ZDO の印（バニラが殴った人の名前で付ける `ZDOVars.s_attackers + 名前`）を読む。</summary>
        public static List<string> Attackers(ZDO boss, List<ZNet.PlayerInfo> players)
        {
            var d = new List<string>();
            if (boss == null || players == null) return d;
            foreach (ZNet.PlayerInfo pi in players)
                if (!string.IsNullOrEmpty(pi.m_name) && boss.GetBool(ZDOVars.s_attackers + pi.m_name) && !d.Contains(pi.m_name)) d.Add(pi.m_name);
            return d;
        }

        /// <summary>サーバー: 接続している人（と、サーバー自身がプレイヤーを持つならその人）のうち、pos から r の中にいる、まだ渡っていない人の名前。</summary>
        public static List<string> Nearby(Vector3 pos, float r)
        {
            var d = new List<string>();
            if (ZNet.instance == null) return d;
            foreach (ZNetPeer peer in ZNet.instance.GetPeers())
            {
                if (peer == null || !peer.IsReady() || Flat(peer.m_refPos - pos) > r) continue;
                if (CrossedByName(peer.m_playerName)) continue;
                d.Add(peer.m_playerName);
            }
            if (!ZNet.instance.IsDedicated() && Player.m_localPlayer != null && Flat(Player.m_localPlayer.transform.position - pos) <= r
                && !CrossedByName(Player.m_localPlayer.GetPlayerName()))
                d.Add(Player.m_localPlayer.GetPlayerName());
            return d;
        }

        /// <summary>サーバー: その名前の人がもう渡ったか（本人の端末が自分の ZDO に写した印）。分からなければ false（端末の側でもう一度はじく）。</summary>
        public static bool CrossedByName(string name)
        {
            if (ZNet.instance == null) return false;
            if (!ZNet.instance.IsDedicated() && Player.m_localPlayer != null && Player.m_localPlayer.GetPlayerName() == name)
            {
                if (Crossed(Player.m_localPlayer)) { SkippedCrossed++; return true; }
                return false;
            }
            foreach (ZNetPeer peer in ZNet.instance.GetPeers())
            {
                if (peer == null || peer.m_playerName != name) continue;
                ZDO z = ZDOMan.instance != null ? ZDOMan.instance.GetZDO(peer.m_characterID) : null;
                if (CrossedZdo(z)) { SkippedCrossed++; return true; }
            }
            return false;
        }

        /// <summary>サーバー: 名前から、いま繋いでいる人の宛先（0 なら繋いでいない）。</summary>
        public static long UidOf(string name)
        {
            if (ZNet.instance == null) return 0;
            if (!ZNet.instance.IsDedicated() && Player.m_localPlayer != null && Player.m_localPlayer.GetPlayerName() == name) return ZNet.GetUID();
            foreach (ZNetPeer peer in ZNet.instance.GetPeers())
                if (peer != null && peer.IsReady() && peer.m_playerName == name) return peer.m_uid;
            return 0;
        }

        private static string NameOf(long uid)
        {
            if (ZNet.instance == null) return uid.ToString();
            ZNetPeer peer = ZNet.instance.GetPeer(uid);
            if (peer != null) return peer.m_playerName;
            if (uid == ZNet.GetUID() && Player.m_localPlayer != null) return Player.m_localPlayer.GetPlayerName();
            return uid.ToString();
        }

        // 行き先を決めたが、そのとき繋いでいなかった人（サーバーを止めるまで覚えておき、繋いだら送る）
        private class Owed { public Vector3 Spot, Center; public float Radius; }
        private static readonly Dictionary<string, Owed> _owed = new Dictionary<string, Owed>();
        private static float _owedCheck;
        public static int OwedCount => _owed.Count;

        public static void ServerTick()
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer()) return;
            if (_asksEnd >= 0f && Time.time >= _asksEnd) { _asksEnd = -1f; ProcessPortalAsks(); }
            if (!IndexReady) { if (BlackForestScatterConfig.On()) BuildIndexStep(); return; }
            if (_groupEnds >= 0f && Time.time >= _groupEnds)
            {
                var who = new List<string>();
                foreach (string name in _group.Values) if (!who.Contains(name)) who.Add(name);
                _group.Clear();
                _groupEnds = -1f;
                Send(who, _groupFrom, "石");
            }
            for (int i = _forced.Count - 1; i >= 0; i--)
            {
                if (Time.time < _forced[i].At) continue;
                Pending p = _forced[i];
                _forced.RemoveAt(i);
                Send(p.Who, p.Pos, "強制");
            }
            if (_owed.Count > 0 && Time.time - _owedCheck > 2f)
            {
                _owedCheck = Time.time;
                foreach (string name in new List<string>(_owed.Keys))
                {
                    long uid = UidOf(name);
                    if (uid == 0 || ZRoutedRpc.instance == null) continue;
                    Owed o = _owed[name];
                    _owed.Remove(name);
                    ZRoutedRpc.instance.InvokeRoutedRPC(uid, RpcGo, o.Spot, o.Center, o.Radius);
                    Plugin.Log.LogInfo(Tag + $"繋いだので行き先を送った: {name}→({o.Spot.x:0},{o.Spot.z:0})");
                }
            }
        }

        /// <summary>組の全員へ行き先を送る。島は送った時点で使用済みにする（後から来た組は別の島へ）。繋いでいない人には、繋いだときに送る。</summary>
        public static Plan Send(List<string> who, Vector3 from, string why)
        {
            if (who.Count == 0) { LastSend = why + ": 誰もいない"; Plugin.Log.LogInfo(Tag + LastSend); return null; }
            Plan plan = MakePlan(who.Count, from);
            if (plan == null)
            {
                LastSend = why + ": 行き先が見つからない";
                Plugin.Log.LogWarning(Tag + LastSend);
                foreach (string name in who) { long u = UidOf(name); if (u != 0) SendMsg(u, "海の向こうの黒い森が見つからなかった。"); }
                return null;
            }
            if (plan.Isle != null && ZoneSystem.instance != null) ZoneSystem.instance.SetGlobalKey(plan.Isle.Key);
            int k = 0;
            var names = new List<string>();
            foreach (string name in who)
            {
                Vector3 spot = plan.Spots[k++];
                long uid = UidOf(name);
                if (uid != 0 && ZRoutedRpc.instance != null)
                {
                    ZRoutedRpc.instance.InvokeRoutedRPC(uid, RpcGo, spot, plan.Center, plan.Radius);
                    names.Add($"{name}→({spot.x:0},{spot.z:0})");
                }
                else
                {
                    _owed[name] = new Owed { Spot = spot, Center = plan.Center, Radius = plan.Radius };
                    names.Add($"{name}→({spot.x:0},{spot.z:0})・繋いでいないので繋いだら送る");
                }
            }
            LastSend = $"{why}: {who.Count} 人を {plan.Where} へ: {string.Join(" / ", names.ToArray())}";
            Plugin.Log.LogInfo(Tag + LastSend);
            return plan;
        }

        // ================================================================ 「最初の大陸」の割り振り（サーバー）
        private struct PortalAsk { public long Uid; public Vector3 Home; public int Skill; }
        private static readonly List<PortalAsk> _asks = new List<PortalAsk>();
        private static float _asksEnd = -1f;
        /// <summary>割り振ったがまだ ZDO が見えないもの（名前・寝床の位置・割り振った時刻）。</summary>
        private static readonly List<KeyValuePair<string, Vector3>> _reserved = new List<KeyValuePair<string, Vector3>>();

        /// <summary>同じ組は同じコマに行き先が届くので、2秒だけ集めてからスキルの高い順に割り振る。</summary>
        private static void RPC_PortalAsk(long sender, Vector3 home, int skill)
        {
            if (ZNet.instance == null || !ZNet.instance.IsServer()) return;
            _asks.Add(new PortalAsk { Uid = sender, Home = home, Skill = skill });
            if (_asksEnd < 0f) _asksEnd = Time.time + 2f;
        }

        public static bool IsAutoName(string tag, string baseName) =>
            !string.IsNullOrEmpty(tag) && (tag == baseName || (tag.StartsWith(baseName) && tag.Length <= baseName.Length + 3));

        private static void ProcessPortalAsks()
        {
            string baseName = BlackForestScatterConfig.PortalTag;
            float spacing = BlackForestScatterConfig.Spacing;
            var taken = new List<KeyValuePair<string, Vector3>>(_reserved);
            if (ZDOMan.instance != null)
                foreach (List<ZDO> list in ZDOMan.instance.GetPortals().Values)
                    foreach (ZDO z in list)
                    {
                        string tag = z.GetString(ZDOVars.s_tag);
                        if (IsAutoName(tag, baseName)) taken.Add(new KeyValuePair<string, Vector3>(tag, z.GetPosition()));
                    }
            _asks.Sort((a, b) => b.Skill.CompareTo(a.Skill));
            foreach (PortalAsk a in _asks)
            {
                string near = null; Vector3 nearPos = Vector3.zero; float best = spacing;
                foreach (var kv in taken)
                {
                    float d = Flat(kv.Value - a.Home);
                    if (d <= best) { best = d; near = kv.Key; nearPos = kv.Value; }
                }
                string who = NameOf(a.Uid);
                if (near != null)
                {
                    ZRoutedRpc.instance.InvokeRoutedRPC(a.Uid, RpcPortalAns, near, nearPos, 0);
                    Plugin.Log.LogInfo(Tag + $"ポータル: {who}（スキル最高 {a.Skill}）は {best:0}m 先の「{near}」を使う");
                    continue;
                }
                string name = baseName;
                for (int i = 0; taken.Exists(kv => kv.Key == name); i++)
                    name = baseName + (i < 25 ? ((char)('B' + i)).ToString() : (i - 23).ToString());
                taken.Add(new KeyValuePair<string, Vector3>(name, a.Home));
                _reserved.Add(new KeyValuePair<string, Vector3>(name, a.Home));
                ZRoutedRpc.instance.InvokeRoutedRPC(a.Uid, RpcPortalAns, name, a.Home, 1);
                Plugin.Log.LogInfo(Tag + $"ポータル: {who}（スキル最高 {a.Skill}）に「{name}」を割り振った ({a.Home.x:0},{a.Home.z:0})");
            }
            _asks.Clear();
        }

        private static void SendMsg(long uid, string text)
        {
            if (ZRoutedRpc.instance != null) ZRoutedRpc.instance.InvokeRoutedRPC(uid, RpcMsg, text);
        }

        // ================================================================ 各端末
        /// <summary>サーバーの UID（ZRoutedRpc.GetServerPeerID は private なので ZNet から取る）。宛先なしの InvokeRoutedRPC はサーバー宛て。</summary>
        private static long ServerUid()
        {
            if (ZNet.instance.IsServer()) return ZNet.GetUID();
            ZNetPeer sp = ZNet.instance.GetServerPeer();
            return sp != null ? sp.m_uid : 0L;
        }

        public static bool Crossed(Player p) => p != null && p.HaveUniqueKey(CrossedKey);

        public static void Touch(Player p)
        {
            if (p == null || ZRoutedRpc.instance == null) return;
            if (Crossed(p)) { p.Message(MessageHud.MessageType.Center, "もう海を渡った。渡りの石は二度は応えない。"); return; }
            ZRoutedRpc.instance.InvokeRoutedRPC(RpcAsk, p.transform.position);
        }

        // 届いた行き先（倒れている・起き上がった直後で飛べないときは、飛べるまで持っておく）
        private static bool _goPending;
        private static Vector3 _goSpot, _goCenter;
        private static float _goRadius;
        // 上陸の守り: 飛んでから床に着くまで（バニラも転移中はダメージを受けない）と、着いてから ShieldSeconds 秒はダメージを受けない
        private static float _shieldUntil = -1f;
        private static bool _awaitLanding;
        // 島で起きる: 上陸の猶予の中に島で死んだら、家ではなく上陸地点で起きる
        private static bool _isleRespawn, _justIsleRespawned;
        private static Vector3 _isleRespawnSpot;

        private static void RPC_Go(long sender, Vector3 spot, Vector3 center, float radius)
        {
            if (ZNet.instance == null || sender != ServerUid()) return;   // 行き先はサーバーからだけ受ける
            Player p = Player.m_localPlayer;
            if (p != null && Crossed(p)) { Plugin.Log.LogInfo(Tag + "行き先が届いたが、もう渡っているので飛ばない"); return; }
            _goPending = true;
            _goSpot = spot; _goCenter = center; _goRadius = radius;
            Plugin.Log.LogInfo(Tag + $"行き先が届いた ({spot.x:0},{spot.z:0})" + (p == null || p.IsDead() ? "・いまは倒れているので、起き上がったら飛ぶ" : ""));
        }

        /// <summary>各端末で毎フレーム: 持っている行き先へ飛ぶ・着地を待って守りを付ける。</summary>
        public static void ClientTick()
        {
            Player p = Player.m_localPlayer;
            if (p == null || ZNet.instance == null) return;
            CheckGraveEnd(p);
            if (_goPending && !p.IsDead() && !p.IsTeleporting())
            {
                if (Crossed(p)) { _goPending = false; return; }
                // 島へ飛ぶ前に、寝床のそばへポータルを建てる。名前と、建てるか（100m 以内に誰かのがあれば使うだけ）はサーバーが決める。
                // 寝床が遠いと周りが読み込まれておらず空きを調べられないので、一度寝床へ飛び、着いた同じコマでポータルを建てて島へ飛ぶ（家で荷物を触る暇は無い）。
                if (BlackForestScatterConfig.PortalOn() && !_portalDone)
                {
                    PlayerProfile prof = Game.instance != null ? Game.instance.GetPlayerProfile() : null;
                    bool bed = prof != null && prof.HaveCustomSpawnPoint();
                    Vector3 home = bed ? prof.GetCustomSpawnPoint() : p.transform.position;
                    if (_askedAt < 0f)
                    {
                        _askedAt = Time.time;
                        _portalName = null;
                        _askHome = home;
                        int skill = MaxSkill(p);
                        ZRoutedRpc.instance.InvokeRoutedRPC(RpcPortalAsk, home, skill);
                        Plugin.Log.LogInfo(Tag + $"ポータルの割り振りを頼んだ（寝床={bed}・スキル最高 {skill}）");
                        return;
                    }
                    if (_portalName == null && Time.time - _askedAt < 10f) return;   // 答え待ち（ふつう2秒）
                    if (_portalName == null) Plugin.Log.LogWarning(Tag + "ポータルの割り振りの答えが来ない。建てずに渡る");
                    else if (_portalPlace)
                    {
                        if (bed && _homeStage == 0 && Flat(home - p.transform.position) > 40f)
                        {
                            if (p.TeleportTo(home, p.transform.rotation, true))
                            {
                                _homeStage = 1;
                                _shieldUntil = float.MaxValue;
                                Plugin.Log.LogInfo(Tag + $"ポータルを建てるため、先に寝床のそば ({home.x:0},{home.z:0}) へ寄る");
                            }
                            return;
                        }
                        try { PlaceHomePortal(p, home, bed, _portalName); }
                        catch (Exception e) { Plugin.Log.LogWarning(Tag + "ポータルを建てられなかった: " + e.Message); }
                    }
                    _portalDone = true;
                }
                if (p.TeleportTo(_goSpot, Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f), true))
                {
                    _goPending = false;
                    p.AddUniqueKey(CrossedKey);
                    MirrorCrossed(p);
                    if (p.m_customData != null)
                    {
                        var ci = System.Globalization.CultureInfo.InvariantCulture;
                        p.m_customData[IsleData] = $"{ServerConfig.Num(_goCenter.x)},{ServerConfig.Num(_goCenter.z)},{ServerConfig.Num(_goRadius)}";
                        p.m_customData[IsleSpotData] = $"{ServerConfig.Num(_goSpot.x)},{ServerConfig.Num(_goSpot.y)},{ServerConfig.Num(_goSpot.z)}";
                        double until = ZNet.instance.GetTimeSeconds() + BlackForestScatterConfig.RespawnMinutes * 60.0;
                        p.m_customData[IsleUntilData] = until.ToString("0", ci);
                    }
                    _shieldUntil = float.MaxValue;
                    _awaitLanding = true;
                    _portalDone = false;
                    _homeStage = 0;
                    _askedAt = -1f;
                    p.Message(MessageHud.MessageType.Center, "海の向こうの黒い森へ。家へは歩いて帰れない。");
                    Plugin.Log.LogInfo(Tag + $"渡る: ({_goSpot.x:0},{_goSpot.y:0},{_goSpot.z:0})・島の中心 ({_goCenter.x:0},{_goCenter.z:0}) 半径 {_goRadius:0}");
                }
            }
            if (_awaitLanding && !p.IsTeleporting())
            {
                _awaitLanding = false;
                float sec = BlackForestScatterConfig.ShieldSeconds;
                _shieldUntil = Time.time + sec;
                float min = BlackForestScatterConfig.RespawnMinutes;
                if (BlackForestScatterConfig.GraveOn() && p.m_customData != null && !string.IsNullOrEmpty(_portalName))
                {
                    p.m_customData[GraveData] = "1";
                    p.m_customData[PortalNameData] = _portalName;
                    Plugin.Log.LogInfo(Tag + $"「{_portalName}」のポータルのそばへ来るまで、倒れたら墓標のそばで起きる");
                }
                p.Message(MessageHud.MessageType.Center,
                    $"上陸した。{sec:0} 秒は傷を負わない。" + (min > 0f ? $"{min:0} 分のうちに倒れても、ここで起き上がる。その間に寝床を作れ。" : ""));
                Plugin.Log.LogInfo(Tag + $"着地 ({p.transform.position.x:0},{p.transform.position.y:0},{p.transform.position.z:0})・守り {sec:0}s・島で起きる猶予 {min:0}分");
            }
        }

        private static bool _portalDone;
        private static int _homeStage;
        private static float _graveCheck;
        private static bool _graveRespawn;
        private static float _askedAt = -1f;
        private static Vector3 _askHome;
        private static string _portalName;
        private static bool _portalPlace;

        private static void RPC_PortalAns(long sender, string name, Vector3 pos, int place)
        {
            if (ZNet.instance == null || sender != ServerUid() || _askedAt < 0f) return;
            _portalName = name;
            _portalPlace = place == 1;
            Plugin.Log.LogInfo(Tag + (_portalPlace ? $"「{name}」を建てる" : $"{Flat(pos - _askHome):0}m 先の「{name}」を使う（建てない）"));
        }

        private static int MaxSkill(Player p)
        {
            int best = 0;
            try { foreach (Skills.Skill s in p.GetSkills().GetSkillList()) best = Mathf.Max(best, Mathf.FloorToInt(s.m_level)); }
            catch (Exception) { }
            return best;
        }

        /// <summary>
        /// 2秒ごと: 自分の「最初の大陸」のそば 6m へ来たら、墓標のそばで起きるのをやめる（xportal で着いたときも、歩いて寄ったときも）。
        /// 自分が建てたポータルなら、壊れない守りも外す。
        /// </summary>
        private static void CheckGraveEnd(Player p)
        {
            if (p.m_customData == null || Time.time - _graveCheck < 2f || p.IsTeleporting()) return;
            bool grave = p.m_customData.ContainsKey(GraveData), guard = p.m_customData.ContainsKey(GuardData);
            if (!grave && !guard) return;
            _graveCheck = Time.time;
            p.m_customData.TryGetValue(PortalNameData, out string mine);
            if (string.IsNullOrEmpty(mine)) mine = BlackForestScatterConfig.PortalTag;
            long me = p.GetPlayerID();
            foreach (TeleportWorld tw in UnityEngine.Object.FindObjectsOfType<TeleportWorld>())
            {
                if (tw == null || Vector3.Distance(tw.transform.position, p.transform.position) > 6f) continue;
                ZNetView nv = tw.GetComponent<ZNetView>();
                ZDO z = nv != null ? nv.GetZDO() : null;
                if (guard && z != null && z.GetLong(ZdoPortalOwner, 0L) == me && z.GetBool(ZdoPortalGuard, false))
                {
                    nv.ClaimOwnership();
                    z.Set(ZdoPortalGuard, false);
                    p.m_customData.Remove(GuardData);
                    guard = false;
                    Plugin.Log.LogInfo(Tag + $"自分の「{tw.GetText()}」のそばへ来た。壊れない守りを外した");
                }
                if (grave && tw.GetText() == mine)
                {
                    p.m_customData.Remove(GraveData);
                    grave = false;
                    Plugin.Log.LogInfo(Tag + $"「{mine}」のポータルのそばへ来た。倒れたら寝床で起きる（バニラどおり）に戻す");
                }
            }
        }

        /// <summary>自動で建てたポータルで、建てた人がまだ近づいていない（壊れない）か。</summary>
        public static bool Guarded(ZNetView nv)
        {
            if (nv == null || !nv.IsValid()) return false;
            ZDO z = nv.GetZDO();
            return z != null && z.GetBool(ZdoPortalGuard, false);
        }

        /// <summary>寝床（無ければ今いる場所）のそばの空いた所へポータルを建て、建てた本人が近づくまで壊れないようにする。</summary>
        private static void PlaceHomePortal(Player p, Vector3 home, bool bed, string name)
        {
            GameObject prefab = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab("portal_wood") : null;
            if (prefab == null) { Plugin.Log.LogWarning(Tag + "portal_wood が見つからないのでポータルを建てられない"); return; }
            int ground = LayerMask.GetMask("terrain", "piece", "Default", "static_solid");
            int block = LayerMask.GetMask("piece", "piece_nonsolid", "Default", "static_solid", "vehicle", "character", "character_net", "item");
            var half = new Vector3(1.7f, 1.75f, 0.6f);
            for (float r = 3f; r <= 30f; r += 1.5f)
            {
                int steps = 16;
                float start = UnityEngine.Random.Range(0f, 360f);
                for (int i = 0; i < steps; i++)
                {
                    float a = (start + i * 360f / steps) * Mathf.Deg2Rad;
                    Vector3 c = home + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * r;
                    if (!Physics.Raycast(c + Vector3.up * 8f, Vector3.down, out RaycastHit hit, 20f, ground)) continue;
                    if (hit.normal.y < 0.85f || Mathf.Abs(hit.point.y - home.y) > 5f) continue;
                    if (hit.point.y < ZoneSystem.instance.m_waterLevel + 0.3f) continue;   // 水の中には建てない
                    Vector3 face = home - hit.point; face.y = 0f;
                    Quaternion rot = face.sqrMagnitude > 0.01f ? Quaternion.LookRotation(face.normalized) : Quaternion.identity;
                    if (Physics.CheckBox(hit.point + Vector3.up * (half.y + 0.25f), half, rot, block)) continue;
                    GameObject go = UnityEngine.Object.Instantiate(prefab, hit.point, rot);
                    Piece pc = go.GetComponent<Piece>();
                    if (pc != null) pc.SetCreator(p.GetPlayerID(), Splatform.PlatformManager.DistributionPlatform.LocalUser.PlatformUserID);
                    ZNetView nv = go.GetComponent<ZNetView>();
                    if (nv != null && nv.GetZDO() != null)
                    {
                        nv.GetZDO().Set(ZdoPortalOwner, p.GetPlayerID());
                        nv.GetZDO().Set(ZdoPortalGuard, true);
                        if (p.m_customData != null) p.m_customData[GuardData] = "1";
                    }
                    TeleportWorld tp = go.GetComponent<TeleportWorld>();
                    if (tp != null) tp.SetText(name);
                    PortalListFix.RequestLater("ポータルを自動で建てた");   // XPortal に知らせる（PlacePiece を通らないので）
                    Plugin.Log.LogInfo(Tag + $"「{name}」のポータルを建てた ({hit.point.x:0},{hit.point.y:0},{hit.point.z:0})・{(bed ? "寝床" : "今いる場所")}から {r:0.#}m・本人が近づくまで壊れない");
                    return;
                }
            }
            Plugin.Log.LogWarning(Tag + $"{(bed ? "寝床" : "今いる場所")}のそば 30m の中に、ポータルを建てる空きが無かった");
        }

        public static bool Shielded(Character c) => c != null && c == Player.m_localPlayer && Time.time < _shieldUntil;

        /// <summary>本人の端末: 死んだ瞬間（墓標を作る前）。上陸の猶予の中に島で死んだら、起きる場所を上陸地点にする。</summary>
        public static void OnLocalDeath(Player p)
        {
            _isleRespawn = false;
            _graveRespawn = false;
            if (p == null || p != Player.m_localPlayer || p.m_customData == null || ZNet.instance == null) return;
            if (GraveForced(p))
            {
                _graveRespawn = true;
                if (RespawnChoiceConfig.IsOn())
                {
                    // 起きる場所はリス地の選択が「最後に死んだ周辺」を自動で選んで決める（RespawnChoice.OnLocalDeath）
                    Plugin.Log.LogInfo(Tag + $"「{MyPortal(p)}」のポータルへまだ来ていない。リス地の選択で「最後に死んだ周辺」を選ぶ");
                    return;
                }
                float a = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                _isleRespawn = true;
                _isleRespawnSpot = p.transform.position + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * 2f;
                Plugin.Log.LogInfo(Tag + $"「{MyPortal(p)}」のポータルへまだ来ていない。墓標のそば ({_isleRespawnSpot.x:0},{_isleRespawnSpot.z:0}) で起き上がる");
                return;
            }
            if (!IsleRespawnWanted(p, out Vector3 v)) return;
            _isleRespawn = true;
            _isleRespawnSpot = v;
            Plugin.Log.LogInfo(Tag + $"上陸の猶予の中に島で倒れた。上陸地点 ({v.x:0},{v.z:0}) で起き上がる");
        }

        /// <summary>自分の「最初の大陸」へまだ来ていない（倒れたら墓標のそばで起きる）か。死んだ瞬間の順番に関わらず customData だけで決める。</summary>
        public static bool GraveForced(Player p) =>
            p != null && p.m_customData != null && BlackForestScatterConfig.GraveOn() && p.m_customData.ContainsKey(GraveData);

        private static string MyPortal(Player p) =>
            p.m_customData != null && p.m_customData.TryGetValue(PortalNameData, out string n) && !string.IsNullOrEmpty(n) ? n : BlackForestScatterConfig.PortalTag;

        /// <summary>上陸の猶予の中に島で倒れたか（上陸地点で起きる）。</summary>
        public static bool IsleRespawnWanted(Player p, out Vector3 spot)
        {
            spot = Vector3.zero;
            if (p == null || p.m_customData == null || ZNet.instance == null || GraveForced(p)) return false;
            if (!p.m_customData.TryGetValue(IsleData, out string isle) || !InIsle(isle, p.transform.position)) return false;
            if (!p.m_customData.TryGetValue(IsleUntilData, out string until) || !p.m_customData.TryGetValue(IsleSpotData, out string s)) return false;
            return RespawnActive(until, ZNet.instance.GetTimeSeconds()) && ParseV3(s, out spot);
        }

        /// <summary>リス地の選択が、墓標のそばで起こし終えた（起きた直後に守りと知らせを出す）。</summary>
        public static void MarkGraveRespawned()
        {
            _graveRespawn = true;
            _justIsleRespawned = true;
        }

        public static bool RespawnActive(string until, double now)
        {
            if (BlackForestScatterConfig.RespawnMinutes <= 0f || string.IsNullOrEmpty(until)) return false;
            return double.TryParse(until, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double u) && now < u;
        }

        private static bool ParseV3(string s, out Vector3 v)
        {
            v = Vector3.zero;
            string[] a = (s ?? "").Split(',');
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            if (a.Length != 3) return false;
            if (!float.TryParse(a[0], System.Globalization.NumberStyles.Float, ci, out float x)) return false;
            if (!float.TryParse(a[1], System.Globalization.NumberStyles.Float, ci, out float y)) return false;
            if (!float.TryParse(a[2], System.Globalization.NumberStyles.Float, ci, out float z)) return false;
            v = new Vector3(x, y, z);
            return true;
        }

        private static readonly System.Reflection.FieldInfo RespawnWait = AccessTools.Field(typeof(Game), "m_respawnWait");
        private static readonly System.Reflection.FieldInfo RespawnAfterDeath = AccessTools.Field(typeof(Game), "m_respawnAfterDeath");
        public static bool SpawnFieldsFound => RespawnWait != null && RespawnAfterDeath != null;

        /// <summary>Game.FindSpawnPoint の前: 島で起きるときは、バニラのログアウト地点の枝と同じ手順で上陸地点に起こす。false を返すとバニラを飛ばす。</summary>
        public static bool FindIsleSpawn(Game g, ref Vector3 point, ref bool usedLogoutPoint, float dt, ref bool result)
        {
            if (!_isleRespawn || !SpawnFieldsFound) return true;
            if (!(bool)RespawnAfterDeath.GetValue(g)) return true;
            float wait = (float)RespawnWait.GetValue(g) + dt;
            RespawnWait.SetValue(g, wait);
            usedLogoutPoint = false;
            point = Vector3.zero;
            result = false;
            ZNet.instance.SetReferencePosition(_isleRespawnSpot);
            if (wait > g.m_respawnLoadDuration && ZNetScene.instance.IsAreaReady(_isleRespawnSpot))
            {
                _isleRespawn = false;
                if (!ZoneSystem.instance.GetGroundHeight(_isleRespawnSpot, out float h))
                {
                    Plugin.Log.LogWarning(Tag + "上陸地点に地面が無い。バニラの起き上がりに任せる");
                    RespawnWait.SetValue(g, 0f);
                    return false;
                }
                point = _isleRespawnSpot;
                if (point.y < h) point.y = h;
                point.y += 0.25f;
                _justIsleRespawned = true;
                result = true;
            }
            return false;
        }

        /// <summary>起き上がった直後: 島で起きたなら守りを付ける（湧いた敵にすぐ殴られないように）。</summary>
        public static void AfterSpawn(Player p)
        {
            if (!_justIsleRespawned || p == null || p != Player.m_localPlayer) return;
            _justIsleRespawned = false;
            float sec = BlackForestScatterConfig.ShieldSeconds;
            _shieldUntil = Time.time + sec;
            p.Message(MessageHud.MessageType.Center, _graveRespawn ? $"墓標のそばで起き上がった。{sec:0} 秒は傷を負わない。" : $"上陸地点で起き上がった。{sec:0} 秒は傷を負わない。墓標はこの島にある。");
            Plugin.Log.LogInfo(Tag + $"{(_graveRespawn ? "墓標のそば" : "上陸地点")}で起き上がった・守り {sec:0}s");
            _graveRespawn = false;
        }

        private static void RPC_Msg(long sender, string text)
        {
            Player p = Player.m_localPlayer;
            if (p != null) p.Message(MessageHud.MessageType.Center, text);
        }

        /// <summary>
        /// 65_DeathDrops から呼ぶ: ホットバーを残さないか。**この死で島を離れる（家で起きる）ときだけ**残さない＝死に戻りを家への近道にしない。
        /// 上陸地点で起きる（猶予の中）・島に作った寝床で起きる、なら島に残るので普段どおり残す（2026-11-10 作者「全ロスなのやばくない？」）。
        /// </summary>
        public static bool DropHotbarHere(Player p)
        {
            try
            {
                if (p == null || !BlackForestScatterConfig.On() || !BlackForestScatterConfig.HotbarDrops()) return false;
                if (p.m_customData == null || !p.m_customData.TryGetValue(IsleData, out string v)) return false;
                return WouldLeaveIsle(v, p.transform.position, _isleRespawn || GraveForced(p),
                    Game.instance != null ? Game.instance.GetPlayerProfile() : null);
            }
            catch { return false; }
        }

        /// <summary>島の上で死に、起きる場所が島の外（家の寝床・スタート地点）になるか。</summary>
        public static bool WouldLeaveIsle(string isle, Vector3 deathPos, bool isleRespawn, PlayerProfile prof)
        {
            if (!InIsle(isle, deathPos)) return false;
            if (isleRespawn) return false;
            if (prof != null && prof.HaveCustomSpawnPoint() && InIsle(isle, prof.GetCustomSpawnPoint())) return false;
            return true;
        }

        public static bool InIsle(string data, Vector3 pos)
        {
            if (string.IsNullOrEmpty(data)) return false;
            string[] s = data.Split(',');
            if (s.Length != 3) return false;
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            if (!float.TryParse(s[0], System.Globalization.NumberStyles.Float, ci, out float x)) return false;
            if (!float.TryParse(s[1], System.Globalization.NumberStyles.Float, ci, out float z)) return false;
            if (!float.TryParse(s[2], System.Globalization.NumberStyles.Float, ci, out float r)) return false;
            return Flat(pos - new Vector3(x, 0f, z)) <= r;
        }

        public static bool IsEikthyrBowl(OfferingBowl b) => b != null && b.m_bossPrefab != null && b.m_bossPrefab.name == "Eikthyr";

        public static bool IsEikthyr(Character c) => c != null && Utils.GetPrefabName(c.gameObject) == "Eikthyr";

        public static bool RpcsRegistered;

        public static void RegisterRpcs()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.Register<Vector3>(RpcAsk, RPC_Ask);
            ZRoutedRpc.instance.Register<Vector3, ZPackage>(RpcKill, RPC_Kill);
            ZRoutedRpc.instance.Register<Vector3, Vector3, float>(RpcGo, RPC_Go);
            ZRoutedRpc.instance.Register<string>(RpcMsg, RPC_Msg);
            ZRoutedRpc.instance.Register<Vector3, int>(RpcPortalAsk, RPC_PortalAsk);
            ZRoutedRpc.instance.Register<string, Vector3, int>(RpcPortalAns, RPC_PortalAns);
            RpcsRegistered = true;
        }

        /// <summary>ボスを受け持っていた端末で走る。殴った人の名前と場所をサーバーへ送る（サーバー自身なら直接）。</summary>
        public static void BossDied(Character c)
        {
            if (ZNet.instance == null) return;
            Vector3 pos = c.transform.position;
            ZNetView nv = c.GetComponent<ZNetView>();
            List<string> names = Attackers(nv != null && nv.IsValid() ? nv.GetZDO() : null, ZNet.instance.GetPlayerList());
            if (ZNet.instance.IsServer()) { OnKill(pos, names); return; }
            var pkg = new ZPackage();
            pkg.Write(names.Count);
            foreach (string s in names) pkg.Write(s);
            if (ZRoutedRpc.instance != null) ZRoutedRpc.instance.InvokeRoutedRPC(RpcKill, pos, pkg);
        }

        public static void ResetForTest() { _group.Clear(); _groupEnds = -1f; _forced.Clear(); _owed.Clear(); }
        public static int ForcedQueued => _forced.Count;
        public static List<string> ForcedWho(int i) => _forced[i].Who;
    }

    // ===================================================================== 自己検査（複製の専用サーバーだけ）
    internal static class BlackForestScatterSelfTest
    {
        private static int _step = -1;
        private static bool _ok = true;
        private static float _at, _lastWait;
        private static readonly List<string> _notes = new List<string>();
        private static Vector3 _ref;
        private static BlackForestScatter.Plan _plan;
        private static int _spotIdx;
        private static bool _hadKey;
        private static int _killsBefore;
        private static Character _boss;
        private static readonly HashSet<string> _usedAtStart = new HashSet<string>();

        private static bool Wanted()
        {
            if (BlackForestScatterConfig.SelfTestFlag != null && BlackForestScatterConfig.SelfTestFlag.Value) return true;
            try
            {
                string mark = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "everheim_scatter_selftest");
                if (!System.IO.File.Exists(mark)) return false;
                System.IO.File.Delete(mark);   // 置き忘れて本番の起動で走らないように
                return true;
            }
            catch { return false; }
        }

        private static void Log(string s) => Plugin.Log.LogInfo(BlackForestScatter.Tag + "selftest " + s);
        private static void Check(bool cond, string what)
        {
            if (!cond) _ok = false;
            _notes.Add((cond ? "OK " : "NG ") + what);
            Log((cond ? "OK " : "NG ") + what);
        }

        public static void HoldReference()
        {
            if (_step >= 0 && _step < 90 && ZNet.instance != null && _ref != Vector3.zero) ZNet.instance.SetReferencePosition(_ref);
        }

        public static void Tick()
        {
            if (_step == 99) return;
            if (_step == -1 && !Wanted()) { _step = 99; return; }
            if (ZNet.instance == null || ZNetScene.instance == null || ZoneSystem.instance == null) return;
            if (!ZNet.instance.IsDedicated()) { _step = 99; return; }
            if (ZNet.instance.GetPeers().Count > 0)
            {
                Check(false, "接続している人がいるので中止（自己検査は誰も繋いでいない複製で回す）");
                Cleanup();
                Finish();
                return;
            }
            try { Step(); }
            catch (Exception e) { _ok = false; Log("中止: " + e); Cleanup(); Finish(); }
        }

        private static void Step()
        {
            HoldReference();
            float t = Time.realtimeSinceStartup;
            switch (_step)
            {
                case -1:
                    _step = 0; _at = t;
                    Log("始める（島の索引ができるのを待つ）");
                    return;
                case 0:
                {
                    if (!BlackForestScatter.IndexReady)
                    {
                        if (t - _lastWait >= 15f) { _lastWait = t; Log($"索引を待っている {t - _at:0}s"); }
                        if (t - _at > 300f) { Check(false, "島の索引が300秒でできない"); Finish(); }
                        return;
                    }
                    Check(BlackForestScatter.RpcsRegistered, "RPC を登録した");
                    Check(BlackForestScatterPatches.Patched >= 6, $"Harmony の当たり先 {BlackForestScatterPatches.Patched} 件（祭壇の案内・祭壇の操作・ボスの死・上陸の守り・島で倒れた瞬間・起きる場所）");
                    Check(BlackForestScatter.Mainland >= 0, $"本土の塊を見つけた（{BlackForestScatter.Mainland}・起点 ({BlackForestScatter.MainlandAnchor.x:0},{BlackForestScatter.MainlandAnchor.z:0})）");
                    Check(BlackForestScatter.CompAt(BlackForestScatter.MainlandAnchor) == BlackForestScatter.Mainland || BlackForestScatter.MainlandAnchor == Vector3.zero,
                        "スタート地点のマスが本土の塊にある");
                    Check(BlackForestScatter.Islands.Count >= 2, $"黒い森の島が2つ以上ある（{BlackForestScatter.Islands.Count}）");
                    bool allOff = true;
                    foreach (var isl in BlackForestScatter.Islands)
                        if (BlackForestScatter.CompAt(BlackForestScatter.ForestCentroid(isl)) == BlackForestScatter.Mainland) allOff = false;
                    Check(allOff, "どの島も本土と別の塊");
                    LogPortalRecipe();

                    // 3人の組の行き先
                    _hadKey = BlackForestScatter.BossDown();
                    int usedBefore = BlackForestScatter.UsedCount();
                    _plan = BlackForestScatter.MakePlan(3, BlackForestScatter.MainlandAnchor);
                    Check(_plan != null && _plan.Isle != null, "3人の組の行き先が島に決まった" + (_plan != null ? "（" + _plan.Where + "）" : ""));
                    if (_plan == null || _plan.Isle == null) { Finish(); return; }
                    float minPair = float.MaxValue;
                    bool allForest = true, allIsle = true, allIn = true;
                    for (int i = 0; i < _plan.Spots.Count; i++)
                    {
                        Vector3 s = _plan.Spots[i];
                        if (WorldGenerator.instance.GetBiome(s.x, s.z) != Heightmap.Biome.BlackForest) allForest = false;
                        if (BlackForestScatter.CompAt(s) == BlackForestScatter.Mainland) allIsle = false;
                        if (BlackForestScatter.Flat(s - _plan.Center) > _plan.Radius) allIn = false;
                        for (int j = i + 1; j < _plan.Spots.Count; j++) minPair = Mathf.Min(minPair, BlackForestScatter.Flat(s - _plan.Spots[j]));
                    }
                    Check(allForest, "降ろす3か所がどれも黒い森");
                    Check(allIsle, "降ろす3か所がどれも本土ではない");
                    Check(allIn, "降ろす3か所がどれも島の範囲（死亡時のホットバーの判定に使う円）の中");
                    Check(minPair >= 60f, $"3人が散り散りになる（最も近い2人の間 {minPair:0}m・目標 {BlackForestScatterConfig.ScatterMeters.Value:0}m・島が小さければ島の中で最も離れた所）");
                    string data = $"{ServerConfig.Num(_plan.Center.x)},{ServerConfig.Num(_plan.Center.z)},{ServerConfig.Num(_plan.Radius)}";
                    Check(BlackForestScatter.InIsle(data, _plan.Spots[0]) && !BlackForestScatter.InIsle(data, BlackForestScatter.MainlandAnchor),
                        "島の上ではホットバーを残さない・本土のスタート地点では残す（判定の関数）");

                    // 送ると島が使用済みになり、次の組は別の島へ。繋いでいない人には、繋いだときに送る
                    _usedAtStart.Clear();
                    foreach (var isl in BlackForestScatter.Islands) if (BlackForestScatter.Used(isl)) _usedAtStart.Add(isl.Key);
                    var fake = new List<string> { "test_a", "test_b", "test_c" };
                    BlackForestScatter.Plan sent = BlackForestScatter.Send(fake, BlackForestScatter.MainlandAnchor, "selftest");
                    Check(BlackForestScatter.OwedCount == 3, $"繋いでいない3人の行き先を覚えた（繋いだら送る・{BlackForestScatter.OwedCount} 人）");
                    Check(sent != null && sent.Isle != null && sent.Isle.Id == _plan.Isle.Id && BlackForestScatter.Used(sent.Isle),
                        $"送った島が使用済みになった（使用済み {usedBefore}→{BlackForestScatter.UsedCount()}）");
                    BlackForestScatter.Plan next = BlackForestScatter.MakePlan(1, BlackForestScatter.MainlandAnchor);
                    Check(next != null && next.Isle != null && next.Isle.Id != _plan.Isle.Id, "次の組はまだ誰も渡っていない別の島へ" + (next != null ? "（" + next.Where + "）" : ""));

                    // 着地点の床を実物で確かめる（ゾーンを読み込み、FindFloor が陸を返すか）
                    _spotIdx = 0;
                    _ref = _plan.Spots[0];
                    _step = 1; _at = t;
                    Log($"着地点 ({_ref.x:0},{_ref.z:0}) のゾーンの読み込みを待つ");
                    return;
                }
                case 1:
                {
                    if (!ZoneSystem.instance.IsZoneLoaded(_ref) || t - _at < 5f)
                    {
                        if (t - _at > 240f) { Check(false, "着地点のゾーンが240秒で読み込まれない"); _step = 2; }
                        return;
                    }
                    Vector3 s = _plan.Spots[_spotIdx];
                    bool floor = ZoneSystem.instance.FindFloor(s, out float fh);
                    float water = ZoneSystem.instance.m_waterLevel;
                    Check(floor && fh > water, $"着地点 {_spotIdx + 1} に床がある（床 {fh:0.0}・水面 {water:0.0}・狙った高さ {s.y:0.0}）");
                    _spotIdx++;
                    if (_spotIdx < _plan.Spots.Count) { _ref = _plan.Spots[_spotIdx]; _at = t; return; }
                    _step = 2; _at = t;
                    return;
                }
                case 2:
                {
                    // エイクシュルを倒したときの流れ: 本物のエイクシュルを出して倒す → 死の当たり先がサーバーで拾い、石が目を覚ます
                    _ref = BlackForestScatter.MainlandAnchor + new Vector3(40f, 0f, 40f);
                    if (!ZoneSystem.instance.IsZoneLoaded(_ref)) { if (t - _at > 240f) { Check(false, "スタート地点のゾーンが読み込まれない"); Cleanup(); Finish(); } return; }
                    if (t - _at < 3f) return;
                    GameObject prefab = ZNetScene.instance.GetPrefab("Eikthyr");
                    Check(prefab != null, "エイクシュルの prefab がある");
                    if (prefab == null) { Cleanup(); Finish(); return; }
                    Vector3 pos = _ref;
                    pos.y = ZoneSystem.instance.GetGroundHeight(_ref) + 0.5f;
                    _killsBefore = BlackForestScatter.KillsSeen;
                    _boss = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.identity).GetComponent<Character>();
                    _step = 3; _at = t;
                    return;
                }
                case 3:
                {
                    if (t - _at < 2f) return;
                    if (_boss == null) { Check(false, "エイクシュルが出なかった"); Cleanup(); Finish(); return; }
                    var hit = new HitData();
                    hit.m_damage.m_damage = 1e7f;
                    hit.m_point = _boss.transform.position;
                    _boss.Damage(hit);
                    _step = 4; _at = t;
                    return;
                }
                case 4:
                {
                    if (BlackForestScatter.KillsSeen == _killsBefore && t - _at < 10f) return;
                    Check(BlackForestScatter.KillsSeen == _killsBefore + 1, "エイクシュルの死をサーバーで拾った");
                    Check(BlackForestScatter.BossDown(), "倒すとワールドの鍵 defeated_eikthyr が立つ");
                    bool forced = BlackForestScatterConfig.ForcedOn();
                    Check(forced, $"既定の形は Forced（ボスを殴った人を {BlackForestScatterConfig.DelaySeconds.Value:0} 秒後にまとめて渡す）・Mode={BlackForestScatterConfig.ModeNow}");
                    Check(!forced || (BlackForestScatter.ForcedQueued == 1 && BlackForestScatter.ForcedWho(0).Count == 0),
                        $"本物のエイクシュルが倒れると予約が入る（予約 {BlackForestScatter.ForcedQueued} 件・殴った人は0人）");
                    BlackForestScatter.ResetForTest();
                    // 殴った人の印（バニラがボスの ZDO に付ける ZDOVars.s_attackers + 名前）を読む
                    ZDO boss = ZDOMan.instance.CreateNewZDO(_ref + Vector3.up * 200f, "Eikthyr".GetStableHashCode());
                    boss.Set(ZDOVars.s_attackers + "alice", true);
                    var players = new List<ZNet.PlayerInfo>
                    {
                        new ZNet.PlayerInfo { m_name = "alice", m_characterID = new ZDOID(111L, 1u) },
                        new ZNet.PlayerInfo { m_name = "bob", m_characterID = new ZDOID(222L, 1u) },
                    };
                    List<string> att = BlackForestScatter.Attackers(boss, players);
                    ZDOMan.instance.DestroyZDO(boss);
                    Check(att.Count == 1 && att[0] == "alice", $"ボスを殴った人だけを拾う（殴った alice・見ていただけの bob → {string.Join(",", att.ToArray())}）");
                    // 殴った人は、倒れたときに場にいなくても（やられて家で起きていても）予約に入る
                    BlackForestScatter.OnKill(_ref, att);
                    Check(!forced || (BlackForestScatter.ForcedQueued == 1 && BlackForestScatter.ForcedWho(0).Count == 1),
                        "殴った人は場にいなくても予約に入る（倒し直すたびにも入る）");
                    BlackForestScatter.ResetForTest();
                    // もう渡った人は数えない（プレイヤーの ZDO の印）
                    ZDO z = ZDOMan.instance.CreateNewZDO(_ref + Vector3.up * 200f, "Player".GetStableHashCode());
                    bool before = BlackForestScatter.CrossedZdo(z);
                    z.Set(BlackForestScatter.CrossedZdoKey, true);
                    bool after = BlackForestScatter.CrossedZdo(z);
                    ZDOMan.instance.DestroyZDO(z);
                    Check(!before && after && !BlackForestScatter.CrossedZdo(null), "渡った印の読み取り（印なし→数える・印あり→数えない）");
                    // 上陸の猶予（島で起きる）と、ホットバーを残さない条件
                    Check(BlackForestScatter.SpawnFieldsFound, "起きる場所を決める処理の中身（m_respawnWait・m_respawnAfterDeath）を見つけた");
                    Check(BlackForestScatter.RespawnActive("1000", 999.0) && !BlackForestScatter.RespawnActive("1000", 1001.0) && !BlackForestScatter.RespawnActive("", 0.0),
                        $"島で起きる猶予の判定（{BlackForestScatterConfig.RespawnMinutes:0} 分）");
                    string isle = $"{ServerConfig.Num(_plan.Center.x)},{ServerConfig.Num(_plan.Center.z)},{ServerConfig.Num(_plan.Radius)}";
                    Check(BlackForestScatter.WouldLeaveIsle(isle, _plan.Spots[0], false, null)
                          && !BlackForestScatter.WouldLeaveIsle(isle, _plan.Spots[0], true, null)
                          && !BlackForestScatter.WouldLeaveIsle(isle, BlackForestScatter.MainlandAnchor, false, null),
                        "ホットバーを残さないのは、島で倒れて家で起きるときだけ（上陸地点で起きる・本土で倒れる、なら残す）");
                    _notes.Add("未検証 端末側（3分後に飛ぶ・倒れていた人が起きてから飛ぶ・着地の守り20秒・島で起きる・渡った人の印の写し）は人が入った日に見る");
                    Cleanup();
                    Finish();
                    return;
                }
            }
        }

        /// <summary>S3: 1.0 のポータルのレシピ（核の個数）を実物から読む。</summary>
        private static void LogPortalRecipe()
        {
            foreach (string name in new[] { "portal_wood", "portal_stone" })
            {
                GameObject go = ZNetScene.instance.GetPrefab(name);
                Piece pc = go != null ? go.GetComponent<Piece>() : null;
                if (pc == null) { Log($"レシピ {name}: 見つからない"); continue; }
                var parts = new List<string>();
                foreach (Piece.Requirement r in pc.m_resources)
                    if (r != null && r.m_resItem != null) parts.Add(r.m_resItem.name + " x" + r.m_amount);
                Log($"レシピ {name}: {string.Join(", ", parts.ToArray())}・作業台 {(pc.m_craftingStation != null ? pc.m_craftingStation.name : "なし")}");
            }
        }

        /// <summary>複製のワールドを元に戻す（試しに立てた鍵を消す）。</summary>
        private static void Cleanup()
        {
            try
            {
                BlackForestScatter.ResetForTest();
                if (ZoneSystem.instance == null) return;
                foreach (var isl in BlackForestScatter.Islands)
                    if (BlackForestScatter.Used(isl) && !_usedAtStart.Contains(isl.Key)) ZoneSystem.instance.RemoveGlobalKey(isl.Key);
                if (!_hadKey && BlackForestScatter.BossDown()) ZoneSystem.instance.RemoveGlobalKey(BlackForestScatter.BossKey);
                Log($"後始末: 試しの鍵を消した（使用済み {BlackForestScatter.UsedCount()}・defeated_eikthyr={(BlackForestScatter.BossDown() ? 1 : 0)}）");
            }
            catch (Exception e) { Log("後始末に失敗: " + e.Message); }
        }

        private static void Finish()
        {
            _step = 99;
            Log($"done ok={(_ok ? 1 : 0)} | {string.Join(" / ", _notes.ToArray())}");
        }
    }

    // ===================================================================== Harmony
    internal static class BlackForestScatterPatches
    {
        public static int Patched;
    }

    [HarmonyPatch(typeof(Game), "Start")]
    public static class Game_Start_BlackForestScatter
    {
        private static void Postfix()
        {
            try { BlackForestScatter.RegisterRpcs(); }
            catch (Exception e) { Plugin.Log.LogWarning(BlackForestScatter.Tag + "RPC を登録できなかった: " + e); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_BlackForestScatter
    {
        private static void Postfix()
        {
            try { BlackForestScatter.ServerTick(); BlackForestScatter.ClientTick(); BlackForestScatterSelfTest.Tick(); }
            catch (Exception e) { FirstN.Log("scatter_tick", 3, BlackForestScatter.Tag + "毎フレームの処理に失敗: " + e); }
        }
    }

    [HarmonyPatch(typeof(Game), "FixedUpdate")]
    public static class Game_FixedUpdate_BlackForestScatterSelfTest
    {
        private static void Postfix() => BlackForestScatterSelfTest.HoldReference();
    }

    /// <summary>入り直すたびに「渡った」印を自分の ZDO へ写す（サーバーが Forced で渡った人を数えないため）。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class Player_OnSpawned_BlackForestScatter
    {
        private static void Postfix(Player __instance)
        {
            try { BlackForestScatter.MirrorCrossed(__instance); BlackForestScatter.AfterSpawn(__instance); }
            catch (Exception e) { FirstN.Log("scatter_spawn", 2, BlackForestScatter.Tag + "渡った印の写しで失敗: " + e.Message); }
        }
    }

    /// <summary>上陸の守り: 守りの間は自分へのダメージを受け付けない（バニラが転移中に受け付けないのと同じ場所で止める）。</summary>
    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    public static class Character_RPC_Damage_BlackForestScatter
    {
        private static void Prepare(System.Reflection.MethodBase original) { if (original != null) BlackForestScatterPatches.Patched++; }
        private static bool Prefix(Character __instance) => !BlackForestScatter.Shielded(__instance);
    }

    /// <summary>島で倒れた瞬間（墓標を作る前）に、起きる場所を決める。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.OnDeath))]
    public static class Player_OnDeath_BlackForestScatter
    {
        private static void Prepare(System.Reflection.MethodBase original) { if (original != null) BlackForestScatterPatches.Patched++; }
        private static void Prefix(Player __instance)
        {
            try { BlackForestScatter.OnLocalDeath(__instance); }
            catch (Exception e) { FirstN.Log("scatter_pdeath", 2, BlackForestScatter.Tag + "島で倒れたときの処理で失敗: " + e.Message); }
        }
    }

    /// <summary>上陸の猶予の中に島で倒れたら、上陸地点で起こす。</summary>
    [HarmonyPatch(typeof(WearNTear), nameof(WearNTear.ApplyDamage))]
    public static class BlackForestScatter_Guard_Damage
    {
        private static readonly AccessTools.FieldRef<WearNTear, ZNetView> NView = AccessTools.FieldRefAccess<WearNTear, ZNetView>("m_nview");
        private static bool Prefix(WearNTear __instance, ref bool __result)
        {
            if (!BlackForestScatter.Guarded(NView(__instance))) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(WearNTear), nameof(WearNTear.Remove))]
    public static class BlackForestScatter_Guard_Remove
    {
        private static readonly AccessTools.FieldRef<WearNTear, ZNetView> NView = AccessTools.FieldRefAccess<WearNTear, ZNetView>("m_nview");
        private static bool Prefix(WearNTear __instance) => !BlackForestScatter.Guarded(NView(__instance));
    }

    [HarmonyPatch(typeof(Player), "CheckCanRemovePiece")]
    public static class BlackForestScatter_Guard_Hammer
    {
        private static bool Prefix(Player __instance, Piece piece, ref bool __result)
        {
            if (piece == null || !BlackForestScatter.Guarded(piece.GetComponent<ZNetView>())) return true;
            __instance.Message(MessageHud.MessageType.Center, "まだ壊せない");
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(Game), "FindSpawnPoint")]
    public static class Game_FindSpawnPoint_BlackForestScatter
    {
        private static void Prepare(System.Reflection.MethodBase original) { if (original != null) BlackForestScatterPatches.Patched++; }
        private static bool Prefix(Game __instance, ref Vector3 point, ref bool usedLogoutPoint, float dt, ref bool __result)
        {
            try { return BlackForestScatter.FindIsleSpawn(__instance, ref point, ref usedLogoutPoint, dt, ref __result); }
            catch (Exception e) { FirstN.Log("scatter_spawnpt", 2, BlackForestScatter.Tag + "島で起こす処理で失敗: " + e.Message); return true; }
        }
    }

    /// <summary>エイクシュルの祭壇に「渡りの石」の案内を足す。</summary>
    [HarmonyPatch(typeof(OfferingBowl), nameof(OfferingBowl.GetHoverText))]
    public static class OfferingBowl_GetHoverText_BlackForestScatter
    {
        private static void Prepare(System.Reflection.MethodBase original) { if (original != null) BlackForestScatterPatches.Patched++; }

        private static void Postfix(OfferingBowl __instance, ref string __result)
        {
            try
            {
                if (!BlackForestScatter.IsEikthyrBowl(__instance) || !BlackForestScatterConfig.StoneOn()) return;
                if (!BlackForestScatter.BossDown()) return;
                if (BlackForestScatter.Crossed(Player.m_localPlayer))
                {
                    __result += "\n渡りの石（もう海を渡った）";
                    return;
                }
                __result += "\n[<color=yellow><b>" + Localization.instance.Localize("$KEY_AltPlace") + " + " + Localization.instance.Localize("$KEY_Use") +
                            "</b></color>] 渡りの石に触れる（海の向こうの黒い森へ・一度きり）";
            }
            catch (Exception e) { FirstN.Log("scatter_hover", 2, BlackForestScatter.Tag + "祭壇の案内で失敗: " + e.Message); }
        }
    }

    /// <summary>エイクシュルの祭壇を Shift+E で触ると渡りの石に触れる（バニラはこの祭壇の Interact で何もしない）。</summary>
    [HarmonyPatch(typeof(OfferingBowl), nameof(OfferingBowl.Interact))]
    public static class OfferingBowl_Interact_BlackForestScatter
    {
        private static void Prepare(System.Reflection.MethodBase original) { if (original != null) BlackForestScatterPatches.Patched++; }

        private static bool Prefix(OfferingBowl __instance, Humanoid user, bool hold, bool alt, ref bool __result)
        {
            try
            {
                if (hold || !alt || !BlackForestScatter.IsEikthyrBowl(__instance) || !BlackForestScatterConfig.StoneOn()) return true;
                if (!(user is Player p) || p != Player.m_localPlayer) return true;
                BlackForestScatter.Touch(p);
                __result = true;
                return false;
            }
            catch (Exception e) { FirstN.Log("scatter_interact", 2, BlackForestScatter.Tag + "祭壇の操作で失敗: " + e.Message); return true; }
        }
    }

    /// <summary>エイクシュルの死（ボスを受け持っていた端末で走る）。</summary>
    [HarmonyPatch(typeof(Character), nameof(Character.OnDeath))]
    public static class Character_OnDeath_BlackForestScatter
    {
        private static void Prepare(System.Reflection.MethodBase original) { if (original != null) BlackForestScatterPatches.Patched++; }

        private static void Prefix(Character __instance)
        {
            try
            {
                if (!BlackForestScatter.IsEikthyr(__instance)) return;
                ZNetView nv = __instance.GetComponent<ZNetView>();
                if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
                BlackForestScatter.BossDied(__instance);
            }
            catch (Exception e) { FirstN.Log("scatter_death", 2, BlackForestScatter.Tag + "エイクシュルの死で失敗: " + e.Message); }
        }
    }

}
