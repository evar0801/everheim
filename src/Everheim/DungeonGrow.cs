using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 43_DungeonScale の続き — ダンジョンを「入口から道が分かれ、中が広い」形にする（2026-11-19）。
    ///
    /// 作者の言葉:「全ダンジョンをめっちゃ大きくしたいっていう企画を実現した？入ったら、ちゃんと左真ん中右前部道があり、
    ///   すんごい中が広いようにはできてる？埋葬室が狭かったらしいから、実装できていないんじゃないかなと思って。」
    ///
    /// 実測（専用サーバーのログ・2026-11-19）: 黒い森の墓所は部屋数の設定 57〜60 に対して、置けたのは 13〜26。
    ///   部屋を置ける箱（m_zoneSize・ゾーン1枚分）が先に一杯になっていた。箱の倍率は 1.0 のままだった。
    ///
    /// ここでやること:
    ///   1. 入口から EntranceDepth 部屋目までの出口を、他より先に伸ばす（バニラは開いた出口を無作為に選ぶので、
    ///      入口の左右が試されないまま行き止まりの蓋で閉じられることがある）。
    ///   2. 箱を広げたとき、隣のゾーンに内部を持つ場所（別の墓所・洞窟など）があれば、そこへは部屋をはみ出させない
    ///      （空の上の中の部屋どうしが重ならないように）。
    ///   3. ダンジョンの暗い環境の箱（EnvZone）を、置いた部屋全体が入る大きさに広げる（外側の部屋で外の天気にならないように）。
    ///      これは各自の端末で、部屋を並べた直後（サーバーは Generate、友人は保存済みの部屋を並べる Spawn）に行う。
    /// </summary>
    internal static class DungeonGrowConfig
    {
        public static ConfigEntry<int> EntranceDepth;
        public static ConfigEntry<int> EntranceTries;
        public static ConfigEntry<bool> GrowEnvZone;
        public static ConfigEntry<string> InteriorLocationWords;

        public static void Bind(ConfigFile c)
        {
            string s = DungeonScaleConfig.Section;
            EntranceDepth = c.Bind(s, "EntranceDepth", 1, new ConfigDescription(
                "入口から何部屋目までの出口を先に伸ばすか（0＝入口の部屋だけ・1＝入口とその次の部屋）。-1 で無効（バニラの順）。",
                new AcceptableValueRange<int>(-1, 5)));
            EntranceTries = c.Bind(s, "EntranceTries", 6, new ConfigDescription(
                "先に伸ばす出口1つにつき、部屋を置こうとする回数（1回で部屋を10種まで試す）。置けなければ行き止まりになる。",
                new AcceptableValueRange<int>(1, 20)));
            GrowEnvZone = c.Bind(s, "GrowEnvZone", true,
                "ダンジョンの暗い環境の箱を、置いた部屋全体が入る大きさに広げる。各自の端末の設定。");
            InteriorLocationWords = c.Bind(s, "InteriorLocationWords", "Crypt,Cave,Dvergr,Hildir,Fortress,Morgen",
                "箱を広げたとき、隣のゾーンにこの語を名前に含む場所があれば、そこへは部屋をはみ出させない（カンマ区切り）。");
        }
    }

    internal static class DungeonGrow
    {
        internal const string Tag = "[Everheim/ダンジョン]";
        private static readonly FieldInfo PlacedF = AccessTools.Field(typeof(DungeonGenerator), "m_placedRooms");
        private static readonly FieldInfo OpenF = AccessTools.Field(typeof(DungeonGenerator), "m_openConnections");

        internal static bool Active;
        internal static readonly Dictionary<Room, int> Depth = new Dictionary<Room, int>();
        internal static readonly Dictionary<RoomConnection, int> Tries = new Dictionary<RoomConnection, int>();
        internal static readonly Dictionary<Vector2s, bool> InteriorZone = new Dictionary<Vector2s, bool>();
        internal static int Prioritized, Blocked;
        private static string[] _words;
        private static string _wordsRaw;

        // ---- 隣のダンジョンとの重なり（2026-11-26・task5）----
        internal const float NeighborClearY = 60f;                  // 隣の内部とこれだけ高さが離れていれば重ならない（部屋の高さは 10〜20m）
        private static readonly Vector3 UnknownHalf = new Vector3(12f, 6f, 12f);   // 大きさの分からない隣の部屋（キットの部屋が 20×10×20）
        internal static int Allowed;
        internal struct Box { public Vector3 Center, Half; public float Yaw; }   // Half はその部屋の向きでの半分・Yaw は Y 回りの角度（0 なら軸に沿った箱）
        internal static readonly Dictionary<Vector2s, List<Box>> NeighborCache = new Dictionary<Vector2s, List<Box>>();
        internal static readonly Dictionary<Vector2s, float> NeighborY = new Dictionary<Vector2s, float>();
        private static readonly Dictionary<int, Vector3> SizeByHash = new Dictionary<int, Vector3>();
        private static readonly int[] DgPrefabs = { "DG_ForestCrypt".GetStableHashCode(), "DG_SunkenCrypt".GetStableHashCode(),
                                                    "DG_Cave".GetStableHashCode(), "DG_DvergrTown".GetStableHashCode(), "DG_Hildir_ForestCrypt".GetStableHashCode(),
                                                    "DG_Hildir_Cave".GetStableHashCode(), "DG_CharredFortress".GetStableHashCode(), "DG_MorgenHole".GetStableHashCode() };

        /// <summary>隣の内部が置けない理由になるか（純粋な判断・ValueCheck で試す）。dy＝この部屋の高さ − 隣の内部の高さ。</summary>
        internal static bool NeighborBlocks(float dy, float clearY, bool roomsKnown, bool overlap)
        {
            if (Mathf.Abs(dy) >= clearY) return false;   // ①高さが離れている（深い層）
            if (!roomsKnown) return true;                // ③隣はまだ生成されていない＝今までどおりゾーンごと避ける
            return overlap;                              // ②隣の部屋と重なるときだけ
        }

        /// <summary>軸に沿った2つの箱が重なるか（触れているだけは重ならない）。</summary>
        internal static bool BoxesOverlap(Vector3 c1, Vector3 h1, Vector3 c2, Vector3 h2)
        {
            const float eps = 0.1f;
            return Mathf.Abs(c1.x - c2.x) < h1.x + h2.x - eps &&
                   Mathf.Abs(c1.y - c2.y) < h1.y + h2.y - eps &&
                   Mathf.Abs(c1.z - c2.z) < h1.z + h2.z - eps;
        }

        /// <summary>
        /// 回した部屋の箱を囲む、軸に沿った箱の半分（区画で絞るとき用）。
        /// 🔴 2026-12-05 まで |rot*size|/2（回した角の1つ）を返していた。90° の倍数でない向き（22.5°・45°・67.5°。場所ごと回るので墓では普通）では
        ///   片方の軸が大きく細り、本番の保存の写しで 0.5m 以上食い込む部屋の組 208 のうち 166 を「重ならない」と見逃していた（P-306 の残り・黒い板）。
        /// </summary>
        internal static Vector3 HalfExtents(Vector3 size, Quaternion rot)
        {
            Vector3 x = rot * new Vector3(size.x * 0.5f, 0f, 0f), y = rot * new Vector3(0f, size.y * 0.5f, 0f), z = rot * new Vector3(0f, 0f, size.z * 0.5f);
            return new Vector3(Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x), Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y), Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z));
        }

        /// <summary>部屋の箱（中心・その部屋の向きでの半分・Y 回りの角度）。向きが Y 回りだけでなければ、囲む箱で向き 0 にする（大きめに避ける側へ倒す）。</summary>
        internal static Box MakeBox(Vector3 center, Vector3 size, Vector3 euler)
        {
            float ex = Mathf.DeltaAngle(0f, euler.x), ez = Mathf.DeltaAngle(0f, euler.z);
            if (Mathf.Abs(ex) > 0.5f || Mathf.Abs(ez) > 0.5f)
                return new Box { Center = center, Half = HalfExtents(size, Quaternion.Euler(euler)), Yaw = 0f };
            return new Box { Center = center, Half = size * 0.5f, Yaw = euler.y };
        }

        /// <summary>回した箱を囲む、軸に沿った箱の半分。</summary>
        internal static Vector3 AabbHalf(Box b)
        {
            float a = b.Yaw * Mathf.Deg2Rad, c = Mathf.Abs(Mathf.Cos(a)), s = Mathf.Abs(Mathf.Sin(a));
            return new Vector3(c * b.Half.x + s * b.Half.z, b.Half.y, s * b.Half.x + c * b.Half.z);
        }

        /// <summary>
        /// Y 回りに回した2つの箱が重なるか（触れているだけは重ならない・ゲームの外で試験できる）。高さで分け、水平は両方の箱の辺の向きの4軸で分離を探す。
        /// 向きが両方 0 なら BoxesOverlap と同じ答え。
        /// </summary>
        internal static bool ObbOverlap(Vector3 c1, Vector3 h1, float yaw1, Vector3 c2, Vector3 h2, float yaw2)
        {
            const float eps = 0.1f;
            if (Mathf.Abs(c1.y - c2.y) >= h1.y + h2.y - eps) return false;
            float a1 = yaw1 * Mathf.Deg2Rad, a2 = yaw2 * Mathf.Deg2Rad;
            // Unity の Y 回り: 部屋の x 軸 → (cos, -sin)、z 軸 → (sin, cos)（x, z の順）
            float x1x = Mathf.Cos(a1), x1z = -Mathf.Sin(a1), z1x = Mathf.Sin(a1), z1z = Mathf.Cos(a1);
            float x2x = Mathf.Cos(a2), x2z = -Mathf.Sin(a2), z2x = Mathf.Sin(a2), z2z = Mathf.Cos(a2);
            float dx = c2.x - c1.x, dz = c2.z - c1.z;
            for (int i = 0; i < 4; i++)
            {
                float nx, nz;
                switch (i) { case 0: nx = x1x; nz = x1z; break; case 1: nx = z1x; nz = z1z; break; case 2: nx = x2x; nz = x2z; break; default: nx = z2x; nz = z2z; break; }
                float r1 = h1.x * Mathf.Abs(nx * x1x + nz * x1z) + h1.z * Mathf.Abs(nx * z1x + nz * z1z);
                float r2 = h2.x * Mathf.Abs(nx * x2x + nz * x2z) + h2.z * Mathf.Abs(nx * z2x + nz * z2z);
                if (Mathf.Abs(dx * nx + dz * nz) >= r1 + r2 - eps) return false;
            }
            return true;
        }

        internal static void RememberSize(Room room)
        {
            try { int h = room.GetHash(); if (!SizeByHash.ContainsKey(h)) SizeByHash[h] = new Vector3(room.m_size.x, room.m_size.y, room.m_size.z); }
            catch (Exception) { }
        }

        /// <summary>
        /// 隣のゾーンの内部の部屋の箱（ワールド座標）。隣の生成器がまだ部屋を持たなければ null。
        /// interiorY は隣の地上の場所の高さ＋5000m（Location.Awake が中の環境の箱を置く高さ）。
        /// </summary>
        internal static List<Box> NeighborRooms(Vector2s zone, out float interiorY)
        {
            if (!NeighborY.TryGetValue(zone, out interiorY))
            {
                interiorY = 5000f;
                ZoneSystem zs = ZoneSystem.instance;
                if (zs != null && zs.m_locationInstances != null && zs.m_locationInstances.TryGetValue(zone, out ZoneSystem.LocationInstance inst))
                    interiorY = inst.m_position.y + 5000f;
                NeighborY[zone] = interiorY;
            }
            if (NeighborCache.TryGetValue(zone, out List<Box> got)) return got;
            List<Box> boxes = null;
            try
            {
                if (ZDOMan.instance != null)
                {
                    var near = new List<ZDO>(); var far = new List<ZDO>();
                    ZDOMan.instance.FindSectorObjects(zone, new SimulationDistance(1, 1, true), near, far);
                    foreach (ZDO z in near)
                    {
                        if (z == null || Array.IndexOf(DgPrefabs, z.GetPrefab()) < 0 || ZoneSystem.GetZone(z.GetPosition()) != zone) continue;
                        if (Mathf.Abs(z.GetPosition().y - interiorY) >= NeighborClearY) continue;   // 隣の深い層は別の高さ
                        byte[] data = z.GetByteArray(ZDOVars.s_roomData, null);
                        if (data == null) continue;
                        if (boxes == null) boxes = new List<Box>();
                        int unknown = ReadRooms(data, boxes);
                        if (NeighborFallback(true, unknown))
                        {
                            // 大きさの分からない部屋がある隣は、見積もりの箱で食い込ませず、前どおりゾーンごと避ける（出す前の反証 5-a・2026-11-27）
                            FirstN.Log("dg_nb_unknown", 3, $"{Tag} 隣の部屋 {unknown} 個の大きさが分からない（ゾーンごと避ける）");
                            boxes = null;
                            break;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                FirstN.Log("dg_neighbor", 3, $"{Tag} 隣の部屋を読めない（ゾーンごと避ける）: {e.Message}");
                boxes = null;
            }
            NeighborCache[zone] = boxes;
            return boxes;
        }

        /// <summary>生成器の ZDO の部屋の並び（s_roomData）の1件。</summary>
        internal struct RoomRec { public int Hash; public Vector3 Pos; public Vector3 Euler; }

        /// <summary>
        /// s_roomData を読む（ゲームの外で試験できる）。形はバニラの DungeonGenerator.Save／Load と同じ:
        ///   部屋の数（int）, 部屋ごとに 名前の hash（int）・位置（float 3つ）・向き（float 3つ＝eulerAngles）。
        /// 🔴 2026-11-27 まで向きを float 4つ（Quaternion）で読んでいた。バニラの BinaryWriter.Write(Quaternion) は eulerAngles の3つを書く
        ///   （assembly_utils を ilspycmd で読んだ・ReadQuaternion も Quaternion.Euler(ReadVector3())）。1部屋ごとに4バイト読みすぎて必ず末尾を越え、
        ///   隣のダンジョンの部屋は1度も読めていなかった（本番の 23 回の層の生成で「近くの別のダンジョンの部屋 0（生成器 0）・避けた 0」）。
        /// </summary>
        internal static List<RoomRec> ParseRoomData(byte[] data)
        {
            var list = new List<RoomRec>();
            using (var r = new System.IO.BinaryReader(new System.IO.MemoryStream(data)))
            {
                int n = r.ReadInt32();
                for (int i = 0; i < n; i++)
                {
                    int hash = r.ReadInt32();
                    var p = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    var e = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    list.Add(new RoomRec { Hash = hash, Pos = p, Euler = e });
                }
            }
            return list;
        }

        /// <summary>
        /// 隣を部屋の箱で避けるか、ゾーンごと避けるか（ゲームの外で試験できる）。true＝ゾーンごと避ける。
        /// 部屋を持つ隣が無い（まだ生成されていない）か、大きさの分からない部屋が1つでもあれば、ゾーンごと避ける。
        /// </summary>
        internal static bool NeighborFallback(bool hasRooms, int unknown) => !hasRooms || unknown > 0;

        /// <summary>
        /// 部屋の実寸（Room.m_size）。この起動で置こうとした部屋（RememberSize）に無ければ、DungeonDB の部屋の prefab から引いて覚える。
        /// 2026-11-27 まで覚えた物だけを見ていたので、種類の違う隣の墓の部屋は全部が見積もり（12×6×12）に落ちていた（出す前の反証 5-a）。
        /// </summary>
        internal static bool TrySize(int hash, out Vector3 size)
        {
            if (SizeByHash.TryGetValue(hash, out size)) return true;
            try
            {
                DungeonDB.RoomData rd = DungeonDB.instance != null ? DungeonDB.instance.GetRoom(hash) : null;
                if (rd != null && rd.m_prefab.IsValid)
                {
                    rd.m_prefab.Load();
                    try
                    {
                        Room r = rd.m_prefab.Asset != null ? rd.m_prefab.Asset.GetComponent<Room>() : null;
                        if (r != null)
                        {
                            size = new Vector3(r.m_size.x, r.m_size.y, r.m_size.z);
                            SizeByHash[hash] = size;
                            return true;
                        }
                    }
                    finally { rd.m_prefab.Release(); }
                }
            }
            catch (Exception e) { FirstN.Log("dg_size", 3, $"{Tag} 部屋の大きさを引けない: {e.Message}"); }
            size = default;
            return false;
        }

        /// <summary>部屋の箱を足す。返り値は大きさの分からなかった部屋の数（その部屋は UnknownHalf で足す）。</summary>
        internal static int ReadRooms(byte[] data, List<Box> into)
        {
            int unknown = 0;
            foreach (RoomRec rr in ParseRoomData(data))
            {
                Vector3 half;
                if (TrySize(rr.Hash, out Vector3 size)) { into.Add(MakeBox(rr.Pos, size, rr.Euler)); continue; }
                half = UnknownHalf; unknown++;
                into.Add(new Box { Center = rr.Pos, Half = half });
            }
            return unknown;
        }

        internal static List<Room> Placed() => PlacedF?.GetValue(null) as List<Room>;
        internal static List<RoomConnection> Open() => OpenF?.GetValue(null) as List<RoomConnection>;

        internal static int DepthOf(Room r)
        {
            if (r == null) return 99;
            if (Depth.TryGetValue(r, out int d)) return d;
            List<Room> placed = Placed();
            return placed != null && placed.Count > 0 && placed[0] == r ? 0 : 99;
        }

        internal static bool ZoneHasInterior(Vector2s zone)
        {
            if (InteriorZone.TryGetValue(zone, out bool v)) return v;
            v = false;
            string raw = DungeonGrowConfig.InteriorLocationWords?.Value ?? "";
            if (_words == null || raw != _wordsRaw)
            {
                _wordsRaw = raw;
                var list = new List<string>();
                foreach (string w in raw.Split(','))
                    if (!string.IsNullOrWhiteSpace(w)) list.Add(w.Trim());
                _words = list.ToArray();
            }
            ZoneSystem zs = ZoneSystem.instance;
            if (zs != null && zs.m_locationInstances != null && zs.m_locationInstances.TryGetValue(zone, out ZoneSystem.LocationInstance inst))
            {
                string name = inst.m_location?.m_prefabName ?? "";
                foreach (string w in _words)
                    if (name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) { v = true; break; }
            }
            InteriorZone[zone] = v;
            return v;
        }

        /// <summary>置いた部屋の全体を包む箱（ワールド座標）。部屋が無ければ false。</summary>
        private static bool RoomBounds(DungeonGenerator g, out Bounds b)
        {
            b = default;
            bool any = false;
            foreach (Room r in g.GetComponentsInChildren<Room>())
            {
                if (r == null || (r.m_size.x == 0 && r.m_size.z == 0)) continue;
                Vector3 size = r.transform.rotation * new Vector3(r.m_size.x, r.m_size.y, r.m_size.z);
                var rb = new Bounds(r.transform.position, new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), Mathf.Abs(size.z)));
                if (!any) { b = rb; any = true; } else b.Encapsulate(rb);
            }
            return any;
        }

        /// <summary>ダンジョンの暗い環境の箱を、置いた部屋全体が入る大きさに広げる。</summary>
        internal static void GrowEnv(DungeonGenerator g, string when)
        {
            if (g == null || DungeonGrowConfig.GrowEnvZone == null || !DungeonGrowConfig.GrowEnvZone.Value) return;
            // 地上に置かれた生成器（牧草地の村・農場など）は広げない（2026-11-25 作者「廃村のロケーションの中に入ると、夜になったみたいに一瞬で変わる」）。
            // 広げるのは空の上（高さ 1000m より上）にある中のダンジョンのためで、地上では家などの小さな暗い箱が村全体に広がりうる。
            if (g.transform.position.y < 1000f)
            {
                FirstN.Log("dg_env_surface_" + Utils.GetPrefabName(g.gameObject), 1, $"{Tag} {g.name}: 地上の生成器なので環境の箱は広げない（高さ {g.transform.position.y:0}m）");
                return;
            }
            if (!RoomBounds(g, out Bounds rooms)) return;
            rooms.Expand(4f);
            Location loc = g.GetComponentInParent<Location>();
            Transform root = loc != null ? loc.transform : g.transform.root;
            int seen = 0;
            string holdEnv = null;
            foreach (EnvZone ez in root.GetComponentsInChildren<EnvZone>(true))
            {
                if (ez == null || ez.GetComponentInParent<Room>() != null) continue;      // 部屋ごとの箱は部屋が持っている
                if (Mathf.Abs(ez.transform.position.y - rooms.center.y) > 1000f) continue; // 地上側の箱は触らない
                seen++;
                if (holdEnv == null && ez.m_force && !string.IsNullOrEmpty(ez.m_environment)) holdEnv = ez.m_environment;
                BoxCollider bc = ez.GetComponent<BoxCollider>();
                if (bc == null) { FirstN.Log("dg_env_shape", 3, $"{Tag} {g.name}: 環境の箱が箱形でないので広げない（{ez.name}）"); continue; }
                Bounds cur = bc.bounds;
                if (cur.Contains(rooms.min) && cur.Contains(rooms.max)) continue;
                Bounds want = cur;
                want.Encapsulate(rooms);
                Transform t = bc.transform;
                Vector3 lossy = t.lossyScale;
                Vector3 local = Quaternion.Inverse(t.rotation) * want.size;
                bc.center = t.InverseTransformPoint(want.center);
                bc.size = new Vector3(
                    Mathf.Abs(local.x) / Mathf.Max(0.001f, Mathf.Abs(lossy.x)),
                    Mathf.Abs(local.y) / Mathf.Max(0.001f, Mathf.Abs(lossy.y)),
                    Mathf.Abs(local.z) / Mathf.Max(0.001f, Mathf.Abs(lossy.z)));
                FirstN.Log("dg_env_" + when, 6,
                    $"{Tag} {g.name}: 環境の箱を広げた（{when}） {cur.size} -> {bc.bounds.size}");
            }
            if (seen == 0 && loc == null) { SkyEnv(g, rooms); return; }
            if (seen == 0)
                FirstN.Log("dg_env_none_" + g.name, 1, $"{Tag} {g.name}: 中の環境の箱が場所の側に無い（部屋ごとに持つ作り）。広げない");
            if (holdEnv != null) DungeonEnvHold.Attach(g, holdEnv, when);
        }

        /// <summary>
        /// 深層の2層目から下（空の上に生成器だけを置いた層）には場所（Location）が無く、暗い環境の箱も無いので、外の天気（SwampRain など）になる
        /// （2026-11-24 のまとめての E2E: 2層目の部屋で 環境 SwampRain）。1層目の場所の箱を写した箱を、部屋全体が入る大きさで足す。
        /// 生成（サーバー）と読み込み（クライアント）の両方から呼ばれるので、どちらにも箱ができる。
        /// </summary>
        private static void SkyEnv(DungeonGenerator g, Bounds rooms)
        {
            EnvZone src = null;
            string want = Utils.GetPrefabName(g.gameObject);
            foreach (EnvZone ez in UnityEngine.Object.FindObjectsOfType<EnvZone>())
            {
                if (ez == null || ez.GetComponentInParent<Room>() != null || ez.transform.IsChildOf(g.transform)) continue;
                Location l = ez.GetComponentInParent<Location>();
                if (l == null) continue;
                DungeonGenerator d = l.GetComponentInChildren<DungeonGenerator>();
                if (d == null || Utils.GetPrefabName(d.gameObject) != want) continue;
                if (src == null || (ez.transform.position - g.transform.position).sqrMagnitude < (src.transform.position - g.transform.position).sqrMagnitude) src = ez;
            }
            string env = src != null ? src.m_environment : FallbackEnv(want);
            if (string.IsNullOrEmpty(env)) { FirstN.Log("dg_env_sky_none", 3, $"{Tag} {g.name}: 空の上の層に付ける環境の名前が分からない。箱を足さない"); return; }
            Transform t = g.transform.Find("evh_sky_env");
            GameObject go = t != null ? t.gameObject : new GameObject("evh_sky_env");
            if (t == null) go.transform.SetParent(g.transform, false);
            go.transform.position = rooms.center;
            go.transform.rotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            // 写し元が無いと Default の層のままで、弾（Projectile）の SphereCastAll（Default を含む・トリガーにも当たる・出た時点で重なっている物も距離 0 で拾う）が
            // 出た瞬間にこの箱へ当たって消えていた（2026-11-27 の E2E 2回目: 罠のタール 19 発が全部 evh_sky_env/Default に当たり、人に 0 発。半径のある火の玉・敵の弾も同じ）。
            // Ignore Raycast はバニラのどの当たりの表（GetMask）にも名前で入らない。暗さは DungeonEnvHold が部屋の範囲で毎フレーム当て直すので、トリガーが効かなくても保たれる
            go.layer = src != null ? src.gameObject.layer : LayerMask.NameToLayer("Ignore Raycast");
            BoxCollider bc = go.GetComponent<BoxCollider>() ?? go.AddComponent<BoxCollider>();
            bc.isTrigger = true;
            bc.center = Vector3.zero;
            Vector3 ls = go.transform.lossyScale;
            bc.size = new Vector3(rooms.size.x / Mathf.Max(0.001f, ls.x), rooms.size.y / Mathf.Max(0.001f, ls.y), rooms.size.z / Mathf.Max(0.001f, ls.z));
            EnvZone z = go.GetComponent<EnvZone>() ?? go.AddComponent<EnvZone>();
            z.m_environment = env;
            z.m_force = src == null || src.m_force;
            z.m_exteriorMesh = null;
            if (z.m_force) DungeonEnvHold.Attach(g, env, "空の上");
            FirstN.Log("dg_env_sky", 6, $"{Tag} {g.name}: 空の上の層に環境の箱を足した 環境 {env}（写し元 {(src != null ? src.name : "なし・名前から")}）大きさ {bc.bounds.size}");
        }

        private static string FallbackEnv(string prefab)
        {
            var list = EnvMan.instance != null ? EnvMan.instance.m_environments : null;
            string[] tries = prefab.IndexOf("Sunken", StringComparison.OrdinalIgnoreCase) >= 0 ? new[] { "SunkenCrypt", "Crypt" } : new[] { "Crypt" };
            foreach (string n in tries)
                if (list == null || list.Exists(e => e != null && e.m_name == n)) return n;
            return null;
        }
    }

    [HarmonyPatch(typeof(DungeonGenerator), "GenerateDungeon")]
    internal static class DungeonGrow_GenerateDungeon
    {
        private static void Prefix()
        {
            DungeonGrow.Active = true;
            DungeonGrow.Depth.Clear();
            DungeonGrow.Tries.Clear();
            DungeonGrow.InteriorZone.Clear();
            DungeonGrow.NeighborCache.Clear();
            DungeonGrow.NeighborY.Clear();
            DungeonGrow.Prioritized = 0;
            DungeonGrow.Blocked = 0;
            DungeonGrow.Allowed = 0;
        }

        private static Exception Finalizer(DungeonGenerator __instance, Exception __exception)
        {
            if (DungeonGrow.Active && __instance != null)
            {
                List<Room> placed = DungeonGrow.Placed();
                int nextToEntrance = 0;
                if (placed != null)
                    foreach (Room r in placed)
                        if (r != null && DungeonGrow.Depth.TryGetValue(r, out int d) && d == 1) nextToEntrance++;
                Plugin.Log.LogInfo($"{DungeonGrow.Tag} {__instance.name}: 部屋 {placed?.Count ?? 0}・入口の次の部屋 {nextToEntrance}・" +
                                   $"入口の近くを先に試した {DungeonGrow.Prioritized} 回・隣の内部へのはみ出しを止めた {DungeonGrow.Blocked} 回・隣と重ならないので通した {DungeonGrow.Allowed} 回");
            }
            DungeonGrow.Active = false;
            return __exception;
        }
    }

    /// <summary>新しく置いた部屋に「入口から何部屋目か」を付ける。</summary>
    [HarmonyPatch]
    internal static class DungeonGrow_PlaceRoom
    {
        private static MethodBase TargetMethod() => AccessTools.Method(typeof(DungeonGenerator), "PlaceRoom",
            new[] { typeof(RoomConnection), typeof(DungeonDB.RoomData), typeof(ZoneSystem.SpawnMode) });

        private static void Postfix(RoomConnection connection, bool __result)
        {
            if (!__result || !DungeonGrow.Active || connection == null) return;
            List<Room> placed = DungeonGrow.Placed();
            if (placed == null || placed.Count == 0) return;
            Room added = placed[placed.Count - 1];
            if (added == null || DungeonGrow.Depth.ContainsKey(added)) return;
            DungeonGrow.Depth[added] = DungeonGrow.DepthOf(connection.GetComponentInParent<Room>()) + 1;
        }
    }

    /// <summary>入口の近くの開いた出口を先に返す（置けなければ EntranceTries 回で諦め、バニラの順へ戻る）。</summary>
    [HarmonyPatch(typeof(DungeonGenerator), "GetOpenConnection")]
    internal static class DungeonGrow_GetOpenConnection
    {
        private static readonly List<RoomConnection> Pick = new List<RoomConnection>();

        private static bool Prefix(ref RoomConnection __result)
        {
            if (!DungeonGrow.Active) return true;
            int depth = DungeonGrowConfig.EntranceDepth?.Value ?? -1;
            if (depth < 0) return true;
            List<RoomConnection> open = DungeonGrow.Open();
            if (open == null || open.Count == 0) return true;
            int tries = DungeonGrowConfig.EntranceTries.Value;
            Pick.Clear();
            foreach (RoomConnection c in open)
            {
                if (c == null) continue;
                if (DungeonGrow.DepthOf(c.GetComponentInParent<Room>()) > depth) continue;
                DungeonGrow.Tries.TryGetValue(c, out int n);
                if (n < tries) Pick.Add(c);
            }
            if (Pick.Count == 0) return true;
            RoomConnection chosen = Pick[UnityEngine.Random.Range(0, Pick.Count)];
            DungeonGrow.Tries.TryGetValue(chosen, out int used);
            DungeonGrow.Tries[chosen] = used + 1;
            DungeonGrow.Prioritized++;
            __result = chosen;
            return false;
        }
    }

    /// <summary>
    /// 広げた箱が隣のゾーンの「内部を持つ場所」に重なる位置には、部屋を置かせない。
    /// 2026-11-26 作者「task5.真ん中と左がすぐいきどまりになってる。」— 前は隣のゾーンに内部があればゾーンごと避けていたので、
    /// 黒い森のように墓所が並ぶ所では、1回の生成で 77〜232 回止めて通路が 26〜50m で蓋になっていた（11/24 の E2E のログ）。
    /// しかも高さを見ず、300m 上の深い層まで同じように切っていた。今は
    ///   ①隣の内部（地上の場所の高さ＋5000m）と高さが NeighborClearY 以上離れていれば止めない（深い層）
    ///   ②隣の生成器がもう部屋を持っていれば（ZDO の s_roomData）、その部屋の箱と重なるときだけ止める
    ///   ③隣がまだ生成されていなければ、今までどおりゾーンごと避ける（後から生成される隣の入口の部屋とぶつからないように）
    /// </summary>
    [HarmonyPatch(typeof(DungeonGenerator), "IsInsideDungeon")]
    internal static class DungeonGrow_IsInsideDungeon
    {
        private static void Postfix(DungeonGenerator __instance, Room room, Vector3 pos, Quaternion rot, ref bool __result)
        {
            if (!__result || !DungeonGrow.Active || room == null || ZoneSystem.instance == null) return;
            Vector2s own = ZoneSystem.GetZone(__instance.transform.position);
            DungeonGrow.RememberSize(room);
            float hx = room.m_size.x * 0.5f, hz = room.m_size.z * 0.5f;
            DungeonGrow.Box me = DungeonGrow.MakeBox(pos, room.m_size, rot.eulerAngles);
            for (int i = 0; i < 4; i++)
            {
                Vector3 corner = pos + rot * new Vector3((i & 1) == 0 ? hx : -hx, 0f, (i & 2) == 0 ? hz : -hz);
                Vector2s z = ZoneSystem.GetZone(corner);
                if (z == own || !DungeonGrow.ZoneHasInterior(z)) continue;
                List<DungeonGrow.Box> boxes = DungeonGrow.NeighborRooms(z, out float interiorY);
                bool overlap = false;
                if (boxes != null)
                    foreach (DungeonGrow.Box b in boxes)
                        if (DungeonGrow.ObbOverlap(me.Center, me.Half, me.Yaw, b.Center, b.Half, b.Yaw)) { overlap = true; break; }
                if (!DungeonGrow.NeighborBlocks(pos.y - interiorY, DungeonGrow.NeighborClearY, boxes != null, overlap))
                {
                    DungeonGrow.Allowed++;
                    continue;
                }
                __result = false;
                DungeonGrow.Blocked++;
                return;
            }
        }
    }

    [HarmonyPatch(typeof(DungeonGenerator), nameof(DungeonGenerator.Generate), new[] { typeof(int), typeof(ZoneSystem.SpawnMode) })]
    internal static class DungeonGrow_EnvAfterGenerate
    {
        private static void Postfix(DungeonGenerator __instance)
        {
            try { DungeonGrow.GrowEnv(__instance, "生成"); }
            catch (Exception e) { FirstN.Log("dg_env_g", 3, $"{DungeonGrow.Tag} 環境の箱: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(DungeonGenerator), "Spawn")]
    internal static class DungeonGrow_EnvAfterSpawn
    {
        private static void Postfix(DungeonGenerator __instance)
        {
            try { DungeonGrow.GrowEnv(__instance, "読み込み"); }
            catch (Exception e) { FirstN.Log("dg_env_s", 3, $"{DungeonGrow.Tag} 環境の箱: {e.Message}"); }
        }
    }
}
