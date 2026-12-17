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
    /// 深層の層の大きさと部屋の並びを、要件（docs/design/dungeon_spec.md の D-02・D-09〜D-18。経緯は dungeon_design.md §V の12〜14回目・R1〜R3）どおりにする（2026-11-26）。
    ///
    /// 作者の言葉:「沈んだ墓をちゃんと大きくなっているか、これまでのEverheimダンジョン要件定義の構造になっているか、あらいだして完遂契約でsession-dispatchを起動して作業してほしい。」
    ///
    /// 洗い出しで分かったこと:
    ///   - 沈んだ墓の1つの層は、蓋を除いて 36〜43 部屋だった（段A・11/24 の通し試験の pathbench）。要件 R1 は 1層目 約85部屋・深いほど +10・上限 約150。
    ///   - 沈んだ墓の prefab は必須の部屋が0（m_minRequiredRooms 0・段B・tools/prefab_read.py）。バニラの打ち切り
    ///     「CheckRequiredRooms() && 置いた数 > m_minRooms」の前半がいつも偽になり（逆コンパイルで確かめた）、下限 85 は効かず、
    ///     試しの回数（90×1.6）を使い切って止まっていた。部屋を置ける箱（128m）も先に一杯になる。
    ///   - 墓は部屋を重みなしで選ぶ（m_alternativeFunctionality 0 → GetRandomRoom は一様）。キットの部屋（層の主・休憩・水）は
    ///     バニラの部屋と同じ確率で、どこにでも何個でも置かれていた（休憩の部屋が1回の試験で103回）。
    ///
    /// ここでやること（深層の対象の生成器だけ・LayoutEnabled）:
    ///   1. 層の狙いの部屋の数 = 85 + 10×(層−1)、上限150（LayerRooms）。下限を狙いの数に、試しを狙い×LayerTries に、
    ///      箱を狙いに合わせて広げ（LayerZone × √(狙い÷85)）、必須の部屋の無い生成器では打ち切りの判定を真にして、狙いの数で止める。
    ///   2. キットの部屋を無作為の選び方から外し（部屋の一覧から抜く）、並べ終えた後・蓋の前に、決まった数だけ置く:
    ///      層の主 1（下り口のある2本の道のどちらか1本の奥。その道の下り口は層の主の部屋の奥）／休憩 40%／水（釣り・景色・浸水のどれか）50%。
    ///   3. 目印: 2層目から、入口の部屋に上り階段（ひとつ上の層の下り口のそばへ戻る）。5の倍数の層の地上への口も入口の部屋に置く。
    ///   4. レア: 下り口の無い道の奥の部屋を必ず1つ、他の普通の部屋を 3%（10層で 6%）レアにする。レアの部屋の箱はレアの段（DeepChestGrades）、
    ///      箱が無ければ1つ置く。R3 の「重みの低いバニラの部屋」は、実物では墓所に0種・沈んだ墓に1種（宝の無い通路 Corridor2）しかなかったので、
    ///      部屋の種類ではなく、置いた部屋への印で決めた（推奨で進めた・作者未決裁）。
    /// </summary>
    internal static class DeepLayoutConfig
    {
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> LayerRooms;
        public static ConfigEntry<float> LayerTries;
        public static ConfigEntry<float> LayerZone;
        public static ConfigEntry<string> RareChance;
        public static ConfigEntry<float> RestChance;
        public static ConfigEntry<float> WaterChance;
        public static ConfigEntry<string> WaterKinds;
        public static ConfigEntry<bool> BossEnabled;
        public static ConfigEntry<string> UpOnePrefab;
        public static ConfigEntry<float> MarkerGap;

        public static void Bind(ConfigFile c)
        {
            string s = DeepDungeonConfig.Section;
            Enabled = c.Bind(s, "LayoutEnabled", true,
                "層の大きさと部屋の並びを要件（R1・R2）どおりにする（DeepLayout.cs・2026-11-26）: 層ごとの部屋の数・層の主・休憩・水・レア・入口の部屋の上り階段。false で前のまま（部屋の数は 43_DungeonScale・キットの部屋は無作為）。");
            LayerRooms = c.Bind(s, "LayerRooms", "85,10,150",
                "1層目の部屋の数, 1層深くなるごとに足す数, 上限（行き止まりの蓋は数えない・入口と層の主などの部屋は数える）。");
            LayerTries = c.Bind(s, "LayerTries", 5f, new ConfigDescription(
                "部屋を置く試しの回数 = 狙いの部屋の数 × この倍（ぶつかって置けない回があるので余らせる。狙いに届いたらそこで止まる）。", new AcceptableValueRange<float>(1f, 20f)));
            LayerZone = c.Bind(s, "LayerZone", 3.5f, new ConfigDescription(
                "部屋を置ける箱の倍率（狙いが1層目の数のとき）。深い層は √(狙い÷1層目の数) 倍に広げる。2.0（43_DungeonScale の値）では約40部屋で一杯だった。", new AcceptableValueRange<float>(1f, 6f)));
            RareChance = c.Bind(s, "RareChance", "3,6,10",
                "普通の部屋がレアになる確率（%）: 1層目, 深い層, その深さ（間はまっすぐ・それより深い層は同じ）。下り口の無い道の奥の部屋は別に必ず1つレアになる。");
            RestChance = c.Bind(s, "RestChance", 0.4f, new ConfigDescription("層に休憩の部屋を1つ置く確率。", new AcceptableValueRange<float>(0f, 1f)));
            WaterChance = c.Bind(s, "WaterChance", 0.5f, new ConfigDescription("層に水の部屋（釣りの地底湖・景色の地底湖・浸水区域のどれか）を1つ置く確率。", new AcceptableValueRange<float>(0f, 1f)));
            WaterKinds = c.Bind(s, "WaterKinds", "FishingLake,ScenicLake,Flooded",
                "水の部屋に選ぶ種類（カンマ区切り。FishingLake＝釣りの地底湖・ScenicLake＝景色の地底湖・Flooded＝浸水区域）。この中から1つを無作為に選ぶ。");
            BossEnabled = c.Bind(s, "BossEnabled", true, "層に層の主の部屋を1つ置く（下り口のある2本の道のどちらか1本の奥。その道の下り口は層の主の部屋の奥）。");
            UpOnePrefab = c.Bind(s, "UpOnePrefab", "piece_groundtorch",
                "2層目からの入口の部屋の上り階段（ひとつ上の層へ戻る）の目印（左から、あるものを使う）。下り口は青・地上への口は緑の松明。");
            MarkerGap = c.Bind(s, "MarkerGap", 5f, new ConfigDescription(
                "入口の部屋の上り階段・地上への口を、着く所（入口の部屋の真ん中）とほかの目印からこれだけ離す（m・近づくと移る距離 2.5m より大きく）。", new AcceptableValueRange<float>(3f, 12f)));

            // 部屋を並べるのはサーバー（と一人遊び）だが、値がずれると見た目と実体が食い違うので、サーバーの値で揃える（43_DungeonScale と同じ）
            ServerConfig.Register("ddLayOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("ddLayRooms", () => LayerRooms.Value ?? "");
            ServerConfig.Register("ddLayTries", () => ServerConfig.Num(LayerTries.Value));
            ServerConfig.Register("ddLayZone", () => ServerConfig.Num(LayerZone.Value));
            ServerConfig.Register("ddRare", () => RareChance.Value ?? "");
            ServerConfig.Register("ddRest", () => ServerConfig.Num(RestChance.Value));
            ServerConfig.Register("ddWater", () => ServerConfig.Num(WaterChance.Value));
            ServerConfig.Register("ddWaterKinds", () => WaterKinds.Value ?? "");
            ServerConfig.Register("ddBoss", () => BossEnabled.Value ? "1" : "0");
            ServerConfig.Register("ddDown", () => ServerConfig.Num(DeepDungeonConfig.DownCount.Value));   // 下り口の数も揃える（並べる乱数の回数が変わるため・出す前の反証 #8）
        }
    }

    internal static class DeepLayout
    {
        internal const string Tag = "[Everheim/深層・並び]";
        internal static readonly string[] AllWaterKinds = { "FishingLake", "ScenicLake", "Flooded" };
        internal const string BossKind = "LayerLord", RestKind = "Rest";

        private static readonly FieldInfo AvailF = AccessTools.Field(typeof(DungeonGenerator), "m_availableRooms");
        private static readonly MethodInfo PlaceRoomM = AccessTools.Method(typeof(DungeonGenerator), "PlaceRoom",
            new[] { typeof(RoomConnection), typeof(DungeonDB.RoomData), typeof(ZoneSystem.SpawnMode) });

        // ───────────────────────── 純粋な計算（ValueCheck で試す）

        /// <summary>必須の部屋がある墓（黒い森の墓所）で、必須の部屋が置けないままでも止める置いた数（狙いの 1.25 倍・切り上げ）。</summary>
        internal static int OvershootCap(int target) => Mathf.CeilToInt(Mathf.Max(1, target) * 1.25f);

        /// <summary>
        /// 普通の部屋を止める置いた数。特別な部屋（層の主・休憩・水）は止めた後に PlaceSpecials が足すので、その分を先に引く
        /// （引かないと止める数を 1〜2 部屋超える＝2026-12-06 生成の通しテストで 108・109・121 部屋）。
        /// </summary>
        internal static int StopAt(int target, int specials) => Math.Max(1, OvershootCap(target) - Math.Max(0, specials));

        /// <summary>上り階段で着く所の、下り口からの距離（近づくと移る距離の外に 2m 以上）。</summary>
        internal static float UpLanding(float trigger) => Mathf.Max(4.5f, trigger + 2f);

        /// <summary>入口の目印どうしと着く所からの間（1日の作り直しで移す先は真ん中から 1.2m までずれるので、近づくと移る距離＋2.5m 以上）。</summary>
        internal static float EntranceGap(float markerGap, float trigger) => Mathf.Max(markerGap, trigger + 2.5f);

        /// <summary>部屋の箱（中心 pos・半分 half）が boxes のどれかと重なるか（触れているだけは重ならない）。</summary>
        internal static bool AnyOverlap(List<DungeonGrow.Box> boxes, Vector3 pos, Vector3 half) => AnyOverlapRot(boxes, pos, half, 0f);

        /// <summary>Y 回りに yaw 度回した部屋の箱（half はその部屋の向きでの半分）が boxes のどれかと重なるか（回した箱どうしで判定・2026-12-05）。</summary>
        internal static bool AnyOverlapRot(List<DungeonGrow.Box> boxes, Vector3 pos, Vector3 half, float yaw)
        {
            if (boxes == null) return false;
            foreach (DungeonGrow.Box b in boxes)
                if (DungeonGrow.ObbOverlap(pos, half, yaw, b.Center, b.Half, b.Yaw)) return true;
            return false;
        }

        internal static int[] Ints(string s, int[] def)
        {
            var r = new List<int>();
            foreach (string t in (s ?? "").Split(','))
                if (int.TryParse(t.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int v)) r.Add(v);
            return r.Count > 0 ? r.ToArray() : def;
        }

        internal static float[] Floats(string s, float[] def)
        {
            var r = new List<float>();
            foreach (string t in (s ?? "").Split(','))
                if (float.TryParse(t.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v)) r.Add(v);
            return r.Count > 0 ? r.ToArray() : def;
        }

        /// <summary>層の狙いの部屋の数 = first + add×(層−1)、上限 cap（0 以下なら上限なし）。</summary>
        internal static int TargetRooms(int layer, int first, int add, int cap)
        {
            if (layer < 1) layer = 1;
            long t = (long)first + (long)add * (layer - 1);
            if (cap > 0 && t > cap) t = cap;
            return (int)Math.Max(1L, t);
        }

        /// <summary>箱の倍率 = zoneAtFirst × √(狙い÷1層目の数)。部屋の数は面積に比べて増えるので、辺は平方根で広げる。</summary>
        internal static float ZoneMult(int target, int first, float zoneAtFirst)
        {
            if (first <= 0) first = 1;
            float m = zoneAtFirst * Mathf.Sqrt(Mathf.Max(1, target) / (float)first);
            return Mathf.Clamp(m, 1f, 8f);
        }

        /// <summary>普通の部屋がレアになる確率（%）。1層目 p1 から n 層目 pN までまっすぐ、それより深い層は pN。</summary>
        internal static float RarePct(int layer, float p1, float pN, int n)
        {
            if (layer <= 1 || n <= 1) return p1;
            if (layer >= n) return pN;
            return p1 + (pN - p1) * (layer - 1) / (n - 1);
        }

        /// <summary>
        /// 候補の点（水平）から、着く所から gap 以上・出口から minConn 以上・選んだ点どうしも gap 以上離れた点を、着く所から遠い順に need 個選ぶ。
        /// 戻り値は候補の番号。
        /// </summary>
        internal static List<int> PickSpots(IList<Vector2> cand, Vector2 arrival, IList<Vector2> conns, float gap, float minConn, int need)
        {
            var order = Enumerable.Range(0, cand.Count).OrderByDescending(i => (cand[i] - arrival).sqrMagnitude).ToList();
            var got = new List<int>();
            foreach (int i in order)
            {
                if (got.Count >= need) break;
                Vector2 p = cand[i];
                if ((p - arrival).magnitude < gap) continue;
                if (conns.Any(c => (c - p).magnitude < minConn)) continue;
                if (got.Any(j => (cand[j] - p).magnitude < gap)) continue;
                got.Add(i);
            }
            return got;
        }

        // ───────────────────────── サーバーから配った値

        internal static bool On =>
            DeepDungeon.On && DeepLayoutConfig.Enabled != null && ServerConfig.GetInt("ddLayOn", DeepLayoutConfig.Enabled.Value ? 1 : 0) == 1;

        private static int[] RoomsCfg() =>
            Ints(ServerConfig.GetString("ddLayRooms", DeepLayoutConfig.LayerRooms != null ? DeepLayoutConfig.LayerRooms.Value : "85,10,150"), new[] { 85, 10, 150 });

        internal static int TargetFor(int layer)
        {
            int[] a = RoomsCfg();
            return TargetRooms(layer, a[0], a.Length > 1 ? a[1] : 0, a.Length > 2 ? a[2] : 0);
        }

        internal static float ZoneFor(int target)
        {
            int[] a = RoomsCfg();
            return ZoneMult(target, a[0], ServerConfig.GetFloat("ddLayZone", DeepLayoutConfig.LayerZone != null ? DeepLayoutConfig.LayerZone.Value : 3.5f));
        }

        private static float _radius = -1f;
        private static string _radiusKey;

        /// <summary>層の生成器から、その層の部屋がありうる水平の距離（m）。箱の半分の対角＋部屋の大きさ。LayerAt が使う。</summary>
        internal static float LayerRadius()
        {
            string key = ServerConfig.GetString("ddLayRooms", DeepLayoutConfig.LayerRooms?.Value ?? "") + "|" + ServerConfig.GetFloat("ddLayZone", DeepLayoutConfig.LayerZone?.Value ?? 3.5f);
            if (_radius > 0f && key == _radiusKey) return _radius;
            int[] a = RoomsCfg();
            int cap = a.Length > 2 && a[2] > 0 ? a[2] : a[0] + 20 * Math.Max(0, a.Length > 1 ? a[1] : 0);
            _radius = Mathf.Max(160f, 32f * ZoneFor(Math.Max(a[0], cap)) * 1.45f + 24f);
            _radiusKey = key;
            return _radius;
        }

        // ───────────────────────── 生成の間（Generate の前置き〜後始末）

        internal static DungeonGenerator Gen;
        internal static int GenLayer, GenTarget;
        internal static Plan Current;
        internal static readonly Dictionary<string, DungeonDB.RoomData> Kit = new Dictionary<string, DungeonDB.RoomData>();
        internal static readonly Dictionary<DungeonGenerator, Plan> Plans = new Dictionary<DungeonGenerator, Plan>();

        internal sealed class Plan
        {
            public int Layer, Target, PlacedBefore;
            public bool WantBoss, WantRest, WantWater;
            public int Specials => (WantBoss ? 1 : 0) + (WantRest ? 1 : 0) + (WantWater ? 1 : 0);
            public Room Start;
            public readonly List<Vector3> Dirs = new List<Vector3>();
            public readonly List<int> Chosen = new List<int>();
            public Room Boss, Rest, Water;
            public int BossPath = -1;
            public Vector3 BossEntry;
            public string WaterKind = "";
        }

        /// <summary>
        /// 43_DungeonScale の Generate の前置きから呼ぶ。深層の対象なら、層の狙いの数から 下限・試し・箱の倍率 を返し、生成の間の印を立てる。
        /// 値は前置きが退避した元の値へ後始末で戻る（DungeonGenerator_Generate_Scale の Finalizer）。
        /// </summary>
        internal static bool SizeFor(DungeonGenerator dg, out int minRooms, out int maxRooms, out float zoneMult)
        {
            minRooms = maxRooms = 0;
            zoneMult = 1f;
            if (!On || dg == null || dg.m_algorithm != DungeonGenerator.Algorithm.Dungeon || !DeepDungeon.Target(dg)) return false;
            int layer = Mathf.Max(1, DeepDungeon.LayerOf(dg));
            int target = TargetFor(layer);
            float tries = ServerConfig.GetFloat("ddLayTries", DeepLayoutConfig.LayerTries.Value);
            minRooms = Mathf.Max(1, target - 1);   // バニラは「置いた数 > m_minRooms」で止める（入口の部屋も数える）
            maxRooms = Mathf.Max(target, Mathf.CeilToInt(target * Mathf.Max(1f, tries)));
            zoneMult = ZoneFor(target);
            Gen = dg;
            GenLayer = layer;
            GenTarget = target;
            Current = null;
            Kit.Clear();
            CollectNeighbors(dg, zoneMult);
            return true;
        }

        internal static void EndGen(DungeonGenerator dg)
        {
            if (Gen != dg) return;
            Gen = null;
            Current = null;
            Kit.Clear();
        }

        internal static bool Generating(DungeonGenerator dg) => Gen != null && dg != null && Gen == dg;

        /// <summary>部屋の一覧（SetupAvailableRooms の後）からキットの部屋を抜き、種類ごとに控える。無作為の選び方（バニラ・道の直し）に出さない。</summary>
        internal static void TakeKitRooms()
        {
            Kit.Clear();
            if (KitRooms.Loader == null || AvailF == null) return;
            if (!(AvailF.GetValue(AvailF.IsStatic ? null : Gen) is List<DungeonDB.RoomData> list)) return;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                DungeonDB.RoomData rd = list[i];
                if (rd == null || !KitRooms.Loader.Assets.TryGetValue(rd.m_prefab.m_assetID, out GameObject go) || go == null) continue;
                if (KitRooms.Plans.TryGetValue(go.name, out KitRoomPlan plan) && plan != null && !Kit.ContainsKey(plan.Kind)) Kit[plan.Kind] = rd;
                list.RemoveAt(i);
            }
        }

        /// <summary>設定（WaterKinds）にある水の部屋の種類のうち、この生成で使えるもの（設定の順・重なりなし）。</summary>
        internal static List<string> WaterChoices()
        {
            var list = new List<string>();
            foreach (string w in ServerConfig.GetString("ddWaterKinds", DeepLayoutConfig.WaterKinds?.Value ?? "").Split(','))
            {
                string k = AllWaterKinds.FirstOrDefault(x => x.Equals(w.Trim(), StringComparison.OrdinalIgnoreCase));
                if (k != null && Kit.ContainsKey(k) && !list.Contains(k)) list.Add(k);
            }
            return list;
        }

        /// <summary>PlaceRooms の前: 置く特別な部屋を決め（ゲームの乱数＝種で決まる）、その分だけ普通の部屋の止める数を減らす。</summary>
        internal static void BeforePlaceRooms(DungeonGenerator dg)
        {
            var p = new Plan { Layer = GenLayer, Target = GenTarget };
            p.WantBoss = ServerConfig.GetInt("ddBoss", DeepLayoutConfig.BossEnabled.Value ? 1 : 0) == 1 && Kit.ContainsKey(BossKind);
            p.WantRest = Kit.ContainsKey(RestKind) && UnityEngine.Random.value < ServerConfig.GetFloat("ddRest", DeepLayoutConfig.RestChance.Value);
            p.WantWater = WaterChoices().Count > 0 && UnityEngine.Random.value < ServerConfig.GetFloat("ddWater", DeepLayoutConfig.WaterChance.Value);
            dg.m_minRooms = Mathf.Max(1, p.Target - 1 - p.Specials);
            Current = p;
        }

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.forward; }
        private static float FlatDist(Vector3 a, Vector3 b) { a.y = 0f; b.y = 0f; return (a - b).magnitude; }

        /// <summary>入口の部屋の出口の向きで道を分ける（DeepDungeon.PlaceMarkers と同じ決め方）。出口が2つ未満なら入口の向きから3本に分ける。</summary>
        internal static List<Vector3> PathDirs(DungeonGenerator dg, Room start, out int exits)
        {
            var dirs = new List<Vector3>();
            RoomConnection[] cs = start != null ? start.GetConnections() : null;
            if (cs != null)
                foreach (RoomConnection c in cs)
                {
                    if (c == null || c.m_entrance) continue;
                    Vector3 d = Flat(c.transform.position - start.transform.position);
                    if (dirs.All(x => Vector3.Dot(x, d) < 0.9f)) dirs.Add(d);
                }
            exits = dirs.Count;
            if (dirs.Count < 2)
            {
                Vector3 f = start != null ? Flat(start.transform.position - dg.transform.position) : Vector3.forward;
                if (dirs.Count == 1) f = dirs[0];
                dirs = new List<Vector3> { Quaternion.Euler(0, -60, 0) * f, f, Quaternion.Euler(0, 60, 0) * f };
            }
            return dirs;
        }

        internal static int PathOf(List<Vector3> dirs, Vector3 from, Vector3 p)
        {
            Vector3 d = Flat(p - from);
            int idx = 0;
            float bd = float.MinValue;
            for (int i = 0; i < dirs.Count; i++)
            {
                float v = Vector3.Dot(dirs[i], d);
                if (v > bd) { bd = v; idx = i; }
            }
            return idx;
        }

        private static void Shuffle<T>(List<T> l)
        {
            for (int i = l.Count - 1; i > 0; i--)
            {
                int j = UnityEngine.Random.Range(0, i + 1);
                T t = l[i]; l[i] = l[j]; l[j] = t;
            }
        }

        /// <summary>PlaceRooms の後（蓋の前）: 道を分けて下り口の道を決め、層の主・休憩・水の部屋を開いた出口へ置く。</summary>
        internal static void PlaceSpecials(DungeonGenerator dg, Plan p, ZoneSystem.SpawnMode mode)
        {
            List<Room> placed = DungeonGrow.Placed();
            if (placed == null || placed.Count == 0) return;
            p.PlacedBefore = placed.Count;
            Room start = placed[0];   // PlaceStartRoom が最初に置く
            p.Start = start;
            p.Dirs.Clear();
            p.Dirs.AddRange(PathDirs(dg, start, out _));
            int n = p.Dirs.Count;
            Vector3 s = start.transform.position;
            var far = new Room[n];
            var farD = new float[n];
            foreach (Room r in placed)
            {
                if (r == null || r == start || r.m_endCap) continue;
                int i = PathOf(p.Dirs, s, r.transform.position);
                float d = (r.transform.position - s).sqrMagnitude;
                if (far[i] == null || d > farD[i]) { far[i] = r; farD[i] = d; }
            }
            // 下り口は奥まで伸びた道から選ぶ（いちばん奥の DeepFar 倍以上の道を先に・その中は無作為。足りなければ奥の深い順）。
            // 2026-11-27 の E2E: 無作為に選んで「3部屋・奥25m」の道が下り口になり、目印が入口から 49m（いちばん遠い部屋 134m の4割）だった。
            var cand = Enumerable.Range(0, n).Where(i => far[i] != null).ToList();
            int wantDown = Mathf.Max(1, ServerConfig.GetInt("ddDown", DeepDungeonConfig.DownCount.Value));
            float maxD = cand.Count > 0 ? cand.Max(i => farD[i]) : 0f;
            var deep = cand.Where(i => farD[i] >= maxD * DeepFar * DeepFar).ToList();
            Shuffle(deep);
            var shallow = cand.Where(i => !deep.Contains(i)).OrderByDescending(i => farD[i]).ToList();
            p.Chosen.Clear();
            p.Chosen.AddRange(deep.Concat(shallow).Take(wantDown));

            if (p.WantBoss && Kit.TryGetValue(BossKind, out DungeonDB.RoomData boss))
            {
                // 層の主は下り口の道（奥の深い順）→ 下り口でない深い道 の順に、道の上の開いた出口を遠い順に MaxBossTries か所まで試す。
                // 浅すぎる出口（いちばん奥の BossNear 倍未満）には置かない（層の主の奥に置く下り口が入口の近くになるため）。
                // 2026-11-27 の E2E: 64 か所まででは、53部屋の道でも大部屋（20×10×20）が箱の端で置けなかった。
                float minAt = Mathf.Sqrt(maxD) * BossNear;
                var order = p.Chosen.OrderByDescending(i => farD[i])
                                    .Concat(deep.Where(i => !p.Chosen.Contains(i)).OrderByDescending(i => farD[i])).ToList();
                foreach (int path in order)
                {
                    int want = path;
                    if (TryPlace(dg, boss, mode, c => PathOf(p.Dirs, s, c.transform.position) == want && (c.transform.position - s).magnitude >= minAt,
                                 true, s, out Room got, out Vector3 entry, MaxBossTries))
                    {
                        p.Boss = got; p.BossPath = path; p.BossEntry = entry;
                        if (!p.Chosen.Contains(path))
                        {
                            // 下り口でない道に置けたら、その道を下り口にする（いちばん浅い下り口と入れ替える）＝層の主の手前を通って降りる
                            if (p.Chosen.Count >= wantDown) p.Chosen.Remove(p.Chosen.OrderBy(i => farD[i]).First());
                            p.Chosen.Add(path);
                        }
                        break;
                    }
                }
            }
            if (p.WantRest && Kit.TryGetValue(RestKind, out DungeonDB.RoomData rest) && TryPlace(dg, rest, mode, null, false, s, out Room rr, out _, MaxSpecialTries))
                p.Rest = rr;
            if (p.WantWater)
            {
                var kinds = WaterChoices();
                int k0 = kinds.Count > 0 ? UnityEngine.Random.Range(0, kinds.Count) : 0;
                for (int j = 0; j < kinds.Count && p.Water == null; j++)
                {
                    string kind = kinds[(k0 + j) % kinds.Count];
                    if (TryPlace(dg, Kit[kind], mode, null, false, s, out Room wr, out _, MaxSpecialTries)) { p.Water = wr; p.WaterKind = kind; }
                }
            }
            // 特別な部屋が置けなかった分は、普通の部屋で数を戻す（止める数を特別な部屋の分だけ先に減らしているため・出す前の反証 #3）
            int wantCount = Mathf.Min(p.Target, p.PlacedBefore + (p.WantBoss ? 1 : 0) + (p.WantRest ? 1 : 0) + (p.WantWater ? 1 : 0));
            int filled = FillTo(dg, wantCount, mode);
            Plugin.Log.LogInfo($"{Tag} 層{p.Layer}（{Utils.GetPrefabName(dg.gameObject)}・{mode}）: 狙い {p.Target} 部屋・並べ終え {p.PlacedBefore}・" +
                               $"層の主 {(p.Boss != null ? "道" + p.BossPath : p.WantBoss ? "置けない" : "なし")}・休憩 {(p.Rest != null ? "1" : p.WantRest ? "置けない" : "0")}・" +
                               $"水 {(p.Water != null ? p.WaterKind : p.WantWater ? "置けない" : "なし")}・下り口の道 [{string.Join(",", p.Chosen)}]/{n}・" +
                               $"普通の部屋を足した {filled}・近くの別のダンジョンの部屋 {NbBoxes.Count}（生成器 {NbGens}）・避けた {NbBlocked}");
        }

        private const int MaxPlaceTries = 64;   // 16 では層の主の大部屋（20×10×20）が箱の端で置けない層があった（出す前の反証 #3）
        private const int MaxBossTries = 400;   // 層の主は道の上の出口をほぼ全部試す（64 では置けない層があった・2026-11-27 の E2E）。1回はバニラの重なりの確かめだけで軽い
        private const int MaxSpecialTries = 200;   // 休憩・水の部屋（湖は大きい）
        internal const float DeepFar = 0.7f;   // 下り口の道に選ぶ奥の深さ（いちばん奥の道の何倍以上か）。E2E の downfar（0.6）より少し厳しく取る
        internal const float BossNear = 0.65f;   // 層の主を置く出口の、入口からの近さの下限（いちばん奥の何倍以上か）

        /// <summary>開いた出口に、決めた部屋を置く（バニラの PlaceRoom・ぶつかる／箱の外なら置けない）。遠い出口から、または無作為に maxTries か所まで試す。</summary>
        private static bool TryPlace(DungeonGenerator dg, DungeonDB.RoomData rd, ZoneSystem.SpawnMode mode, Func<RoomConnection, bool> filter,
                                     bool farthestFirst, Vector3 from, out Room got, out Vector3 entry, int maxTries = MaxPlaceTries)
        {
            got = null;
            entry = Vector3.zero;
            List<RoomConnection> open = DungeonGrow.Open();
            List<Room> placed = DungeonGrow.Placed();
            if (open == null || placed == null || rd == null || PlaceRoomM == null) return false;
            Room proto;
            try { proto = rd.RoomInPrefab; }
            catch (Exception) { proto = null; }
            if (proto == null) return false;
            // 型の合わない出口に置くと GetConnection が null を返して落ちるので、先に HaveConnection で絞る（バニラの GetRandomRoom と同じ条件）
            var list = open.Where(c => c != null && proto.HaveConnection(c) && c.m_placeOrder >= proto.m_minPlaceOrder && (filter == null || filter(c))).ToList();
            if (farthestFirst) list = list.OrderByDescending(c => (c.transform.position - from).sqrMagnitude).ToList();
            else Shuffle(list);
            int tries = 0;
            foreach (RoomConnection c in list)
            {
                if (++tries > maxTries) break;
                Vector3 at = c.transform.position;
                int before = placed.Count;
                bool ok;
                try { ok = (bool)PlaceRoomM.Invoke(dg, new object[] { c, rd, mode }); }
                catch (Exception e)
                {
                    FirstN.Log("dl_place_ex", 3, $"{Tag} 部屋を置くときに例外（置かずに続ける）: {(e.InnerException ?? e).Message}");
                    return false;
                }
                if (ok && placed.Count > before) { got = placed[placed.Count - 1]; entry = at; return true; }
            }
            return false;
        }

        private static readonly MethodInfo PlaceOneRoomM = AccessTools.Method(typeof(DungeonGenerator), "PlaceOneRoom", new[] { typeof(ZoneSystem.SpawnMode) });

        /// <summary>置いた数が want に届くまで、バニラの PlaceOneRoom（開いた出口に普通の部屋を1つ）を足りない数の4倍まで呼ぶ。足した数を返す。</summary>
        private static int FillTo(DungeonGenerator dg, int want, ZoneSystem.SpawnMode mode)
        {
            List<Room> placed = DungeonGrow.Placed();
            if (placed == null || PlaceOneRoomM == null || placed.Count >= want) return 0;
            int before = placed.Count, calls = (want - before) * 4;
            for (int i = 0; i < calls && placed.Count < want; i++)
            {
                try { PlaceOneRoomM.Invoke(dg, new object[] { mode }); }
                catch (Exception e) { FirstN.Log("dl_fill_ex", 3, $"{Tag} 普通の部屋を足すときに例外（足さずに続ける）: {(e.InnerException ?? e).Message}"); break; }
            }
            return placed.Count - before;
        }

        internal static void KeepPlan(DungeonGenerator dg, Plan p)
        {
            foreach (DungeonGenerator k in Plans.Keys.Where(k => k == null).ToList()) Plans.Remove(k);
            if (dg != null && p != null) Plans[dg] = p;
        }

        /// <summary>生成（Full）の後の目印置きで使う。並びの計画（PlaceRooms の後に作った物）を取り出して消す。</summary>
        internal static Plan TakePlan(DungeonGenerator dg)
        {
            if (dg == null || !Plans.TryGetValue(dg, out Plan p)) return null;
            Plans.Remove(dg);
            return p != null && p.Start != null ? p : null;
        }

        // ───────────────────────── 目印の置き場所（サーバー・生成の後）

        /// <summary>床の点（少し上から真下へ線を引く）。</summary>
        internal static bool Floor(Vector3 w, out Vector3 at)
        {
            at = w;
            if (Physics.Raycast(w + Vector3.up * 2f, Vector3.down, out RaycastHit hit, 8f, ~0, QueryTriggerInteraction.Ignore))
            {
                at = hit.point + Vector3.up * 0.2f;
                return true;
            }
            return false;
        }

        /// <summary>部屋の中の床の点（部屋の向きの 5×5 の格子・端は edge の割合まで）。away から minAway 以上・出口から minConn 以上離れたものを、away から遠い順に。</summary>
        internal static List<Vector3> RoomSpots(Room r, Vector3 away, float minAway, float minConn, float edge = 0.8f)
        {
            var res = new List<KeyValuePair<Vector3, float>>();
            if (r == null) return new List<Vector3>();
            var conns = (r.GetConnections() ?? new RoomConnection[0]).Where(c => c != null).Select(c => c.transform.position).ToList();
            float hx = r.m_size.x * 0.5f, hz = r.m_size.z * 0.5f;
            for (int ix = -2; ix <= 2; ix++)
                for (int iz = -2; iz <= 2; iz++)
                {
                    Vector3 local = new Vector3(ix * 0.5f * edge * hx, 0f, iz * 0.5f * edge * hz);
                    Vector3 w = r.transform.position + r.transform.rotation * local;
                    float da = FlatDist(w, away);
                    if (da < minAway) continue;
                    if (conns.Any(c => FlatDist(c, w) < minConn)) continue;
                    if (!Floor(w, out Vector3 f)) continue;
                    res.Add(new KeyValuePair<Vector3, float>(f, da));
                }
            return res.OrderByDescending(x => x.Value).Select(x => x.Key).ToList();
        }

        /// <summary>入口の部屋（足りなければ入口のそばの8部屋）の中で、着く所から EntranceGap 以上・出口から 3m（足りなければ 1.5m）以上・目印どうしも EntranceGap 以上離れた床の点を need 個。</summary>
        internal static List<Vector3> EntranceSpots(Room start, List<Room> rooms, int need)
        {
            var res = new List<Vector3>();
            if (start == null || need <= 0) return res;
            float gap = EntranceGap(DeepLayoutConfig.MarkerGap.Value, DeepDungeonConfig.TriggerRadius.Value);
            Vector3 arrival = start.transform.position;
            var near = new List<Room> { start };
            near.AddRange(rooms.Where(x => x != null && x != start && !x.m_endCap && !IsKit(x))
                               .OrderBy(x => (x.transform.position - arrival).sqrMagnitude).Take(8));
            // 1回目は出口から 3m、足りなければ 1.5m まで寄せて探す（入口の部屋が狭い墓・出す前の反証 #6）
            foreach (float minConn in new[] { 3f, 1.5f })
                foreach (Room r in near)
                    foreach (Vector3 p in RoomSpots(r, arrival, gap, minConn, minConn < 3f ? 0.9f : 0.8f))
                    {
                        if (res.Any(q => FlatDist(q, p) < gap)) continue;
                        res.Add(p);
                        if (res.Count >= need) return res;
                    }
            return res;
        }

        /// <summary>層の主の部屋の奥（入ってきた出口からいちばん遠く、ほかの出口から 3m 以上離れた床）。下り口をここに置く。</summary>
        internal static Vector3 BehindBoss(Plan p)
        {
            if (p?.Boss == null) return Vector3.zero;
            Vector3 at = RoomSpots(p.Boss, p.BossEntry, 0f, 3f).FirstOrDefault();
            if (at != Vector3.zero) return at;
            return Floor(p.Boss.transform.position, out Vector3 f) ? f : p.Boss.transform.position;
        }

        // ───────────────────────── レア（サーバー・生成の後）

        internal static readonly HashSet<Room> RareNow = new HashSet<Room>();

        internal static bool IsRare(Room r) => r != null && RareNow.Contains(r);

        internal static bool IsKit(Room r) =>
            r != null && r.name != null && r.name.StartsWith("EH_", StringComparison.Ordinal) && r.name.IndexOf("_kit_", StringComparison.Ordinal) > 0;

        internal static bool InRoom(Room r, Vector3 p)
        {
            Vector3 l = Quaternion.Inverse(r.transform.rotation) * (p - r.transform.position);
            return Mathf.Abs(l.x) <= r.m_size.x / 2f + 0.5f && Mathf.Abs(l.z) <= r.m_size.z / 2f + 0.5f && Mathf.Abs(l.y) <= r.m_size.y / 2f + 2f;
        }

        /// <summary>
        /// 下り口の無い道の奥の部屋を必ず1つ、他の普通の部屋を RareChance の確率でレアにする。レアの部屋に宝箱が無ければ1つ置く。
        /// 箱の段（DeepChestGrades.Assign）はこの後に走り、レアの部屋の箱をレアの段にする。戻り値はログの一言。
        /// </summary>
        internal static string MarkRare(DungeonGenerator dg, int layer, List<Room> rooms, Room start, Room[] best, List<int> chosen, int seed)
        {
            RareNow.Clear();
            var down = new HashSet<Room>(chosen.Where(i => i >= 0 && i < best.Length && best[i] != null).Select(i => best[i]));
            int sure = 0;
            for (int i = 0; i < best.Length; i++)
                if (!chosen.Contains(i) && best[i] != null && !IsKit(best[i]) && RareNow.Add(best[i])) sure++;
            if (sure == 0)
            {
                // 道が2本しか無い層: 下り口でない、入口からいちばん遠い普通の部屋
                Room f = rooms.Where(r => r != null && r != start && !r.m_endCap && !IsKit(r) && !down.Contains(r))
                              .OrderByDescending(r => (r.transform.position - start.transform.position).sqrMagnitude).FirstOrDefault();
                if (f != null && RareNow.Add(f)) sure++;
            }
            float[] rc = Floats(ServerConfig.GetString("ddRare", DeepLayoutConfig.RareChance.Value), new[] { 3f, 6f, 10f });
            float pct = RarePct(layer, rc[0], rc.Length > 1 ? rc[1] : rc[0], rc.Length > 2 ? Mathf.RoundToInt(rc[2]) : 10) / 100f;
            var rng = new System.Random(unchecked(seed ^ (layer * 31337) ^ 0x2545F491));
            int extra = 0;
            foreach (Room r in rooms.Where(x => x != null).OrderBy(x => x.transform.position.x).ThenBy(x => x.transform.position.z))
            {
                if (r == start || r.m_endCap || IsKit(r) || down.Contains(r) || RareNow.Contains(r)) continue;
                if (rng.NextDouble() < pct) { RareNow.Add(r); extra++; }
            }
            // 箱の無いレアの部屋に、その墓の宝箱を1つ置く（出口から離れた隅の床・部屋の真ん中を向く）
            string chestName = Utils.GetPrefabName(dg.gameObject).IndexOf("Sunken", StringComparison.OrdinalIgnoreCase) >= 0 ? "TreasureChest_sunkencrypt" : "TreasureChest_forestcrypt";
            GameObject pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(chestName) : null;
            var chests = UnityEngine.Object.FindObjectsOfType<Container>()
                .Where(c => c != null && Utils.GetPrefabName(c.gameObject).IndexOf("TreasureChest", StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(c => c.transform.position).ToList();
            int added = 0, noSpot = 0;
            foreach (Room r in RareNow)
            {
                if (chests.Any(p => InRoom(r, p))) continue;
                if (pf == null) break;
                Vector3 at = RoomSpots(r, r.transform.position, 0f, 2.5f, 0.6f).FirstOrDefault();
                if (at == Vector3.zero) { noSpot++; continue; }
                Vector3 look = r.transform.position - at;
                look.y = 0f;
                UnityEngine.Object.Instantiate(pf, at, look.sqrMagnitude > 0.01f ? Quaternion.LookRotation(look.normalized) : r.transform.rotation);
                added++;
            }
            return $"レア {RareNow.Count}（道の奥 {sure}・{pct * 100f:0.#}% で {extra}・箱を足した {added}{(noSpot > 0 ? $"・置き場の無い部屋 {noSpot}" : "")}）";
        }

        // ───────────────────────── 上り階段（サーバーの見回り）

        /// <summary>だれがどの層のどの下り口から降りたか（上り階段で、その下り口のそばへ戻す）。</summary>
        private static readonly Dictionary<long, KeyValuePair<DungeonGenerator, Vector3>> LastDown = new Dictionary<long, KeyValuePair<DungeonGenerator, Vector3>>();

        internal static void NoteDown(long uid, DungeonGenerator from, Vector3 marker) => LastDown[uid] = new KeyValuePair<DungeonGenerator, Vector3>(from, marker);

        /// <summary>ひとつ上の層（空の高さでは LayerGap 下）の生成器。消えていれば（古い日の層は誰もいなければ消す）作り直す。1層目は元の生成器。</summary>
        internal static DungeonGenerator LayerBelow(DungeonGenerator from, bool create)
        {
            int layer = DeepDungeon.LayerOf(from);
            if (from == null || layer <= 1) return null;
            Vector3 pos = from.transform.position - Vector3.up * DeepDungeonConfig.LayerGap.Value;
            foreach (DungeonGenerator d in DeepDungeon.Live)
                if (d != null && (d.transform.position - pos).sqrMagnitude < 4f) return d;
            foreach (DungeonGenerator d in UnityEngine.Object.FindObjectsOfType<DungeonGenerator>())
                if (d != null && (d.transform.position - pos).sqrMagnitude < 4f && DeepDungeon.Target(d)) return d;
            if (!create || layer - 1 < 2) return null;
            int seed = unchecked((DeepDungeon.Zdo(from)?.GetInt("evh_dd_seed0", from.GetSeed()) ?? 0) - layer * 104729 + DeepDungeon.Today() * 7919);
            return DeepDungeon.CreateLayer(from, pos, layer - 1, seed);
        }

        /// <summary>上り階段の行き先: ひとつ上の層の、降りてきた下り口のそば（その下り口が今は無い・下り口から来ていないなら、その層の入口の部屋）。戻る層が無ければ地上の入口。</summary>
        internal static Vector3 UpTarget(DungeonGenerator dg, long uid)
        {
            DungeonGenerator prev = LayerBelow(dg, create: true);
            if (prev == null) return DeepDungeon.SurfaceEntrance(dg);
            // 1日の作り直しで並びが変わると、控えた位置は今の下り口ではない（壁の中・部屋の外になりうる）。今もその位置に下り口があるときだけ使う（出す前の反証 #2・#7）
            if (!LastDown.TryGetValue(uid, out var ld) || ld.Key != prev || !HasMarkerAt(prev, 0, ld.Value)) return DeepDungeon.StartPos(prev);
            Vector3 m = ld.Value;
            float dist = UpLanding(DeepDungeonConfig.TriggerRadius.Value);
            // 下り口から dist m（近づくと移る距離の外）の床。壁を抜けない向きを選ぶ
            for (int i = 0; i < 8; i++)
            {
                Vector3 dir = Quaternion.Euler(0f, i * 45f, 0f) * Vector3.forward;
                Vector3 p = m + dir * dist;
                if (Physics.Linecast(m + Vector3.up * 1f, p + Vector3.up * 1f, ~0, QueryTriggerInteraction.Ignore)) continue;
                if (Floor(p, out Vector3 f)) return f + Vector3.up * 0.1f;
            }
            return DeepDungeon.StartPos(prev);
        }

        private static bool HasMarkerAt(DungeonGenerator dg, int kind, Vector3 at)
        {
            ZDO z = DeepDungeon.Zdo(dg);
            if (z == null) return false;
            int n = z.GetInt("evh_dd_nm", 0);
            for (int i = 0; i < n; i++)
                if (z.GetInt($"evh_dd_k{i}", 0) == kind && (z.GetVec3($"evh_dd_m{i}", Vector3.zero) - at).sqrMagnitude < 1f) return true;
            return false;
        }

        // ───────────────────────── 近くの別のダンジョンの部屋（出す前の反証 #1・2026-11-26）
        // 端の転移は EdgeMaxDistance（300m）以内の同じ深さの隣の墓へつなぐので、広げた箱どうしが同じ高さで重なりうる。
        // DungeonGrow は隣の層1（地上＋5000m）の、部屋の角が入った区画しか見ない（隣の深い層・区画をまたいだはみ出しは見ない）。
        // 深層の生成の間は、近くの別の生成器（同じ高さの帯）の部屋の箱と重なる位置に部屋を置かせない（入口の部屋と蓋は除く）。

        private static readonly HashSet<int> GenPrefabs = new HashSet<int>();
        private static readonly List<DungeonGrow.Box> NbBoxes = new List<DungeonGrow.Box>();
        internal static int NbGens, NbBlocked;
        private const float NbBand = 200f;   // 同じ高さの帯（同じ墓の層どうしは LayerGap＝300m 離れている）

        internal static void CollectNeighbors(DungeonGenerator dg, float zoneMult)
        {
            NbBoxes.Clear();
            NbGens = NbBlocked = 0;
            try
            {
                if (dg == null || ZDOMan.instance == null || ZNetScene.instance == null) return;
                if (GenPrefabs.Count == 0)
                    foreach (GameObject go in ZNetScene.instance.m_prefabs)
                        if (go != null && go.GetComponent<DungeonGenerator>() != null) GenPrefabs.Add(go.name.GetStableHashCode());
                Vector3 c = dg.transform.position;
                Vector2s zone = ZoneSystem.GetZone(c);
                Vector3 zc = ZoneSystem.GetZonePos(zone);
                float half = 32f * zoneMult + 2f;                 // この層の箱の半分（区画の真ん中から）
                float reach = half * 1.42f + LayerRadius();       // 隣の生成器の部屋がこの箱に届く距離
                ZDO own = DeepDungeon.Zdo(dg);
                var near = new List<ZDO>();
                ZDOMan.instance.FindSectorObjects(zone, new SimulationDistance(Mathf.CeilToInt(reach / 64f) + 1, 0, true), near, null);
                var tmp = new List<DungeonGrow.Box>();
                foreach (ZDO z in near)
                {
                    if (z == null || z == own || !GenPrefabs.Contains(z.GetPrefab())) continue;
                    Vector3 p = z.GetPosition();
                    if (Mathf.Abs(p.y - c.y) >= NbBand || (p - c).sqrMagnitude < 1f || FlatDist(p, zc) > reach) continue;
                    byte[] data = z.GetByteArray(ZDOVars.s_roomData, null);
                    if (data == null) continue;
                    tmp.Clear();
                    // 1つの隣が読めなくても、ほかの隣は避ける（前は1件の例外で全部を捨てて「避けずに続ける」になっていた）
                    try { DungeonGrow.ReadRooms(data, tmp); }
                    catch (Exception e) { FirstN.Log("dl_nb_one", 3, $"{Tag} 近くのダンジョン1つの部屋を読めない（その1つだけ飛ばす）: {e.Message}"); continue; }
                    NbGens++;
                    foreach (DungeonGrow.Box b in tmp)
                    {
                        Vector3 ah = DungeonGrow.AabbHalf(b);   // 回した箱を囲む箱で絞る（Half はその部屋の向きでの半分）
                        if (Mathf.Abs(b.Center.x - zc.x) < half + ah.x && Mathf.Abs(b.Center.z - zc.z) < half + ah.z) NbBoxes.Add(b);
                    }
                }
            }
            catch (Exception e)
            {
                FirstN.Log("dl_nb_ex", 3, $"{Tag} 近くのダンジョンの部屋を読めない（避けずに続ける）: {e.Message}");
                NbBoxes.Clear();
            }
        }

        /// <summary>
        /// 普通の部屋を隣の部屋からあける水平のすき間（m）。蓋（沈んだ墓の Endcap2 は 4×10×4m）は出口から外へ 4m 出るが、蓋そのものは避けさせられない
        /// （合う蓋が無い出口は開いたまま虚空へ抜ける）。部屋の側を 4m 離せば、その出口に付く蓋も隣の部屋に届かない（2026-12-05・保存の写しで食い込む組 208 のうち 54 が蓋）。
        /// </summary>
        internal const float NbCapGap = 4f;

        internal static bool HitsNeighbor(Room room, Vector3 pos, Quaternion rot)
        {
            if (room == null || NbBoxes.Count == 0) return false;
            return HitsNeighborBox(NbBoxes, DungeonGrow.MakeBox(pos, room.m_size, rot.eulerAngles));
        }

        /// <summary>部屋の箱 me（すき間 NbCapGap を足す）が隣の部屋の箱のどれかと重なるか（ゲームの外で試験できる）。</summary>
        internal static bool HitsNeighborBox(List<DungeonGrow.Box> nb, DungeonGrow.Box me) =>
            AnyOverlapRot(nb, me.Center, new Vector3(me.Half.x + NbCapGap, me.Half.y, me.Half.z + NbCapGap), me.Yaw);
    }

    // ───────────────────────── 差し込み

    /// <summary>
    /// 必須の部屋の無い深層の生成器（沈んだ墓）では、打ち切りの判定を真にする＝「置いた数 > m_minRooms」で止まる。
    /// 必須の部屋がある墓（黒い森の墓所）は、必須の部屋が置けないままでも狙いの 1.25 倍で止める（試しを使い切ると狙いを大きく超える・出す前の反証 #4）。
    /// バニラが CheckRequiredRooms を使うのは PlaceRooms の打ち切りの1か所だけ（DungeonGenerator.PlaceRooms を逆コンパイルして確かめた）。
    /// </summary>
    [HarmonyPatch(typeof(DungeonGenerator), "CheckRequiredRooms")]
    internal static class DeepLayout_CheckRequiredRooms
    {
        private static void Postfix(DungeonGenerator __instance, ref bool __result)
        {
            if (__result || !DeepLayout.Generating(__instance)) return;
            if (__instance.m_minRequiredRooms == 0) { __result = true; return; }
            List<Room> placed = DungeonGrow.Placed();
            if (placed != null && placed.Count >= DeepLayout.StopAt(DeepLayout.GenTarget, DeepLayout.Current?.Specials ?? 0)) __result = true;
        }
    }

    [HarmonyPatch(typeof(DungeonGenerator), "SetupAvailableRooms")]
    internal static class DeepLayout_SetupAvailableRooms
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(DungeonGenerator __instance)
        {
            if (!DeepLayout.Generating(__instance)) return;
            try { DeepLayout.TakeKitRooms(); }
            catch (Exception e) { FirstN.Log("dl_kit_ex", 3, $"{DeepLayout.Tag} キットの部屋を抜くときに例外: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(DungeonGenerator), "PlaceRooms")]
    internal static class DeepLayout_PlaceRooms
    {
        [HarmonyPriority(Priority.High)]
        private static void Prefix(DungeonGenerator __instance)
        {
            if (!DeepLayout.Generating(__instance)) return;
            try { DeepLayout.BeforePlaceRooms(__instance); }
            catch (Exception e) { FirstN.Log("dl_before_ex", 3, $"{DeepLayout.Tag} 並べる前の準備で例外: {e.Message}"); }
        }

        private static void Postfix(DungeonGenerator __instance, ZoneSystem.SpawnMode mode)
        {
            if (!DeepLayout.Generating(__instance) || DeepLayout.Current == null) return;
            try { DeepLayout.PlaceSpecials(__instance, DeepLayout.Current, mode); }
            catch (Exception e) { FirstN.Log("dl_special_ex", 3, $"{DeepLayout.Tag} 特別な部屋を置くときに例外: {e}"); }
            // 計画を使うのはサーバーの Full の後の目印置きだけ（ゴースト・手元の生成で残さない・出す前の反証 #9）
            if (mode == ZoneSystem.SpawnMode.Full && DeepDungeon.IsServer) DeepLayout.KeepPlan(__instance, DeepLayout.Current);
        }
    }

    /// <summary>深層の生成の間、近くの別のダンジョンの部屋と重なる位置に部屋を置かせない（入口の部屋と蓋は除く・出す前の反証 #1）。</summary>
    [HarmonyPatch(typeof(DungeonGenerator), "IsInsideDungeon")]
    internal static class DeepLayout_IsInsideDungeon
    {
        private static void Postfix(DungeonGenerator __instance, Room room, Vector3 pos, Quaternion rot, ref bool __result)
        {
            if (!__result || room == null || room.m_endCap || room.m_entrance || !DeepLayout.Generating(__instance)) return;
            if (DeepLayout.HitsNeighbor(room, pos, rot)) { __result = false; DeepLayout.NbBlocked++; }
        }
    }
}
