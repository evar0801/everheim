using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// 310_DungeonMapping — ダンジョンの中のローグライクなオートマッピング（要件 D-24・2026-11-23 に PoC として作り、2026-11-24 から本番で稼働中（V-633・V-712・V-724））。
    ///
    /// 作者の言葉:「6.ローグライクなマッピングスキルを追加すればいい。」
    ///   （深層ダンジョンは今の5倍の広さで円形の層になり迷いやすい。ダンジョンの中は地上の約5000m上で、バニラの地図は外の地形しか出ない。）
    ///
    ///   ・段のあるパッシブ「マッピング」（SkillRanks の仲間・SP 1/1/2/2/3）。覚えていなければ何も出ない（バニラのまま）。
    ///   ・入った部屋（DungeonGenerator が置いた Room の箱＝位置・向き・m_size）だけを地図に描く。部屋の形は箱そのもの（壁の細部は描かない）。
    ///   ・2026-11-25 作者（逐語）:「マッピングスキルは、ダンジョンの中をローグライクなゲームのマッピングみたいに通った道を記録するスキルにしたいです。」
    ///     → 入った部屋を箱ごと塗る形から、歩いた所のまわり（TrailRadius m）を 1m のマス目で覚えて塗る形にした（通った道）。部屋の形は Lv2 から薄く重ねる。
    ///   ・段: Lv1 通った道と自分の向き ／ Lv2 入った部屋の形（薄く）とつながる部屋の輪郭 ／ Lv3 箱の印 ／ Lv4 出口（Teleport）の印をどこでも
    ///         ／ Lv5 自分から RevealRadius m の中の部屋は入らなくても描く（段の割り振りは推奨で決めた＝作者未決裁）。
    ///   ・表示は小地図・大きい地図の枠の上に専用の絵を重ねる（ダンジョンの中だけ。バニラの M キー・小地図の切り替えがそのまま使える＝推奨で決めた）。
    ///     小地図は自分を中心に SmallViewMeters m 四方、大きい地図は描いた範囲全体。北が上。字は置かない（色と印だけ）。
    ///   ・覚えた部屋はゲームを閉じるまで（ダンジョンの位置ごと）。セーブには残さない（深層は1日で作り直すので持たない）。
    ///   ・検証用: ProbeLocation に場所の名前（Crypt3 など）を入れると、ワールドに入った後でその場所へ飛び、部屋を幾つか順に歩いて
    ///     段ごとに画面を撮る（tools/dungeon_map_shot.py が録画用のゲームで使う。既定は空＝動かない）。
    /// </summary>
    internal static class DungeonMappingConfig
    {
        public const string Section = "310_DungeonMapping";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> SpCsv;
        public static ConfigEntry<float> RevealRadius, SmallViewMeters, TrailRadius;
        public static ConfigEntry<int> ForceLevel;
        public static ConfigEntry<string> ProbeLocation, ProbeOut;
        public static ConfigEntry<int> ProbeRooms;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "true でスキル「マッピング」（ダンジョンの中で入った部屋を地図に描く）を動かす。");
            SpCsv = c.Bind(Section, "Sp", "1,1,2,2,3", "マッピングの Lv1〜5 に上げる SP（カンマ区切り）。");
            RevealRadius = c.Bind(Section, "RevealRadius", 24f, "Lv5: 自分からこの距離（m）の中の部屋は、入らなくても描く。");
            TrailRadius = c.Bind(Section, "TrailRadius", 2.5f, "通った道として、歩いた所のまわりこの半径（m）を地図に塗る（1m のマス目）。");
            SmallViewMeters = c.Bind(Section, "SmallViewMeters", 64f, "小地図に出す広さ（自分を中心にした一辺・m）。");
            ForceLevel = c.Bind(Section, "ForceLevel", -1, "検証用: 0〜5 ならスキルの段の代わりにこの段で描く。-1 はスキルどおり。");
            ProbeLocation = c.Bind(Section, "ProbeLocation", "", "検証用: 場所の名前（例 Crypt3,SunkenCrypt4）。入れるとワールドに入った後でそこへ飛んで部屋を歩き、段ごとに画面を撮る。空なら動かない。");
            ProbeOut = c.Bind(Section, "ProbeOut", "", "検証用: 撮った画面（.rgb）を置くフォルダ。");
            ProbeRooms = c.Bind(Section, "ProbeRooms", 5, "検証用: 歩く部屋の数（入口から順に）。");
            ServerConfig.Register("dmOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("dmSp", () => SpCsv.Value);
            ServerConfig.Register("dmR", () => RevealRadius.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("dmTr", () => TrailRadius.Value.ToString(CultureInfo.InvariantCulture));
        }

        public static bool On() => Enabled != null && ServerConfig.GetInt("dmOn", Enabled.Value ? 1 : 0) == 1;
        public static float Radius() => Mathf.Max(0f, ServerConfig.GetFloat("dmR", RevealRadius?.Value ?? 24f));
        public static float Trail() => Mathf.Clamp(ServerConfig.GetFloat("dmTr", TrailRadius?.Value ?? 2.5f), 0.5f, 12f);

        public static int Sp(int lv)
        {
            string raw = ServerConfig.GetString("dmSp", SpCsv?.Value ?? "1,1,2,2,3");
            string[] p = (raw ?? "").Split(',');
            if (lv >= 1 && lv <= p.Length && int.TryParse(p[lv - 1].Trim(), out int v)) return Math.Max(0, v);
            return 1;
        }
    }

    internal static class DungeonMapping
    {
        public const string Id = "mapping";
        public const string Tag = "[Everheim] 310_DungeonMapping:";
        /// <summary>検証の中で段を差し替える（-1 は使わない）。</summary>
        internal static int ProbeLevel = -1;

        internal static int Level(Player p)
        {
            if (!DungeonMappingConfig.On()) return 0;
            if (ProbeLevel >= 0) return Mathf.Clamp(ProbeLevel, 0, 5);
            int f = DungeonMappingConfig.ForceLevel?.Value ?? -1;
            if (f >= 0) return Mathf.Clamp(f, 0, 5);
            SkillState st = SkillSystem.Of(p);
            return st == null || st.PassiveOff.Contains(Id) ? 0 : st.RankOf(Id);
        }

        /// <summary>スキルの説明窓の1段ぶん（数値と記号だけ）。</summary>
        internal static string TipAt(int lv, bool ja)
        {
            switch (lv)
            {
                case 1: return ja ? "通った道" : "Trail";
                case 2: return ja ? "通った道＋部屋＋隣" : "Trail + rooms + next";
                case 3: return ja ? "通った道＋部屋＋隣＋箱" : "Trail + rooms + next + chests";
                case 4: return ja ? "通った道＋部屋＋隣＋箱＋出口" : "Trail + rooms + next + chests + exits";
                default: return (ja ? "通った道＋部屋＋隣＋箱＋出口＋半径 " : "Trail + rooms + next + chests + exits + radius ") + ServerConfig.Num(DungeonMappingConfig.Radius()) + "m";
            }
        }

        // ---------------- 1つのダンジョンの地図 ----------------

        internal sealed class RoomBox
        {
            public Vector3 C;
            public Quaternion R, Inv;
            public float Hx, Hy, Hz;
            public string Key;
            public readonly List<int> Next = new List<int>();
            public Rect Aabb;   // xz

            public bool Contains(Vector3 w, float pad = 0f)
            {
                Vector3 l = Inv * (w - C);
                return Mathf.Abs(l.x) <= Hx + pad && Mathf.Abs(l.z) <= Hz + pad && Mathf.Abs(l.y) <= Hy + 2f;
            }
        }

        internal sealed class Map
        {
            public DungeonGenerator Gen;
            public string Key;
            public readonly List<RoomBox> Rooms = new List<RoomBox>();
            public Rect World;            // xz
            public float Y;
            public float Ppm;
            public Texture2D Tex;
            public bool Dirty = true;
            public readonly List<Vector3> Chests = new List<Vector3>();
            public readonly List<Vector3> Exits = new List<Vector3>();
            public int DrawnLevel = -1;
            public int CurRoom = -1;
            /// <summary>今の絵（描き足しに使う）。</summary>
            public Color32[] Px;
            /// <summary>Lv3 の箱を出す部屋（描き直しのときに決める）。</summary>
            public bool[] Shown;
            /// <summary>前に描いてから増えた通った道のマス（全部を描き直さずに描き足す）。</summary>
            public readonly List<long> Fresh = new List<long>();
        }

        /// <summary>通った道: 歩いた所のまわりの 1m のマス目（xz）。</summary>
        internal sealed class Trail
        {
            public readonly HashSet<long> Cells = new HashSet<long>();
            public Rect Bounds;
            public bool Any;
        }

        /// <summary>ダンジョンの位置ごとの、通った道（ゲームを閉じるまで）。</summary>
        private static readonly Dictionary<string, Trail> Trails = new Dictionary<string, Trail>();
        internal static Trail TrailOf(string key) { if (!Trails.TryGetValue(key, out var t)) Trails[key] = t = new Trail(); return t; }
        private static long Cell(int x, int z) => ((long)x << 32) | (uint)z;
        private static int CellX(long c) => (int)(c >> 32);
        private static int CellZ(long c) => unchecked((int)(uint)(c & 0xFFFFFFFFL));

        /// <summary>pos のまわり（半径 rad m）のマスを覚える。増えたマスは m.Fresh へ。</summary>
        internal static int Walk(Map m, Vector3 pos, float rad)
        {
            Trail t = TrailOf(m.Key);
            int n = 0, r = Mathf.CeilToInt(rad);
            int cx = Mathf.FloorToInt(pos.x), cz = Mathf.FloorToInt(pos.z);
            for (int dz = -r; dz <= r; dz++)
                for (int dx = -r; dx <= r; dx++)
                {
                    float ox = cx + dx + 0.5f - pos.x, oz = cz + dz + 0.5f - pos.z;
                    if (ox * ox + oz * oz > rad * rad) continue;
                    long c = Cell(cx + dx, cz + dz);
                    if (!t.Cells.Add(c)) continue;
                    m.Fresh.Add(c);
                    n++;
                    var cr = new Rect(cx + dx, cz + dz, 1f, 1f);
                    t.Bounds = t.Any ? Rect.MinMaxRect(Mathf.Min(t.Bounds.xMin, cr.xMin), Mathf.Min(t.Bounds.yMin, cr.yMin), Mathf.Max(t.Bounds.xMax, cr.xMax), Mathf.Max(t.Bounds.yMax, cr.yMax)) : cr;
                    t.Any = true;
                }
            return n;
        }

        /// <summary>ダンジョンの位置ごとの、入った部屋の鍵。</summary>
        private static readonly Dictionary<string, HashSet<string>> Visited = new Dictionary<string, HashSet<string>>();
        /// <summary>Lv5 で入らずに見えた部屋（入った部屋とは色を分ける）。</summary>
        private static readonly Dictionary<string, HashSet<string>> Seen = new Dictionary<string, HashSet<string>>();

        internal static HashSet<string> VisitedOf(string key) { if (!Visited.TryGetValue(key, out var s)) Visited[key] = s = new HashSet<string>(); return s; }
        internal static HashSet<string> SeenOf(string key) { if (!Seen.TryGetValue(key, out var s)) Seen[key] = s = new HashSet<string>(); return s; }

        private static string K(Vector3 v) => Mathf.RoundToInt(v.x) + "," + Mathf.RoundToInt(v.y) + "," + Mathf.RoundToInt(v.z);

        internal static Map Build(DungeonGenerator g)
        {
            var m = new Map { Gen = g, Key = K(g.transform.position) };
            bool any = false;
            Rect w = default;
            float ysum = 0f;
            foreach (Room r in g.GetComponentsInChildren<Room>())
            {
                if (r == null || (r.m_size.x == 0 && r.m_size.z == 0)) continue;
                var b = new RoomBox
                {
                    C = r.transform.position, R = r.transform.rotation, Inv = Quaternion.Inverse(r.transform.rotation),
                    Hx = r.m_size.x * 0.5f, Hy = Mathf.Max(2f, r.m_size.y * 0.5f), Hz = r.m_size.z * 0.5f,
                };
                b.Key = K(b.C);
                float minx = float.MaxValue, maxx = float.MinValue, minz = float.MaxValue, maxz = float.MinValue;
                for (int i = 0; i < 4; i++)
                {
                    Vector3 c = b.C + b.R * new Vector3((i & 1) == 0 ? b.Hx : -b.Hx, 0f, (i & 2) == 0 ? b.Hz : -b.Hz);
                    minx = Mathf.Min(minx, c.x); maxx = Mathf.Max(maxx, c.x); minz = Mathf.Min(minz, c.z); maxz = Mathf.Max(maxz, c.z);
                }
                b.Aabb = Rect.MinMaxRect(minx, minz, maxx, maxz);
                m.Rooms.Add(b);
                ysum += b.C.y;
                w = any ? Rect.MinMaxRect(Mathf.Min(w.xMin, minx), Mathf.Min(w.yMin, minz), Mathf.Max(w.xMax, maxx), Mathf.Max(w.yMax, maxz)) : b.Aabb;
                any = true;
            }
            if (!any) return null;
            m.Y = ysum / m.Rooms.Count;
            // つながり: 箱の外形（xz）が 0.6m の幅で触れ合い、高さも重なる部屋どうし
            for (int i = 0; i < m.Rooms.Count; i++)
                for (int j = i + 1; j < m.Rooms.Count; j++)
                {
                    RoomBox a = m.Rooms[i], b = m.Rooms[j];
                    if (Mathf.Abs(a.C.y - b.C.y) > a.Hy + b.Hy) continue;
                    Rect ea = Rect.MinMaxRect(a.Aabb.xMin - 0.6f, a.Aabb.yMin - 0.6f, a.Aabb.xMax + 0.6f, a.Aabb.yMax + 0.6f);
                    if (!ea.Overlaps(b.Aabb)) continue;
                    // 角だけの接し方は数えない（重なりの短い辺が 1m 以上）
                    float ox = Mathf.Min(ea.xMax, b.Aabb.xMax) - Mathf.Max(ea.xMin, b.Aabb.xMin);
                    float oz = Mathf.Min(ea.yMax, b.Aabb.yMax) - Mathf.Max(ea.yMin, b.Aabb.yMin);
                    if (Mathf.Max(ox, oz) < 1.5f) continue;
                    a.Next.Add(j); b.Next.Add(i);
                }
            const float margin = 6f;
            m.World = Rect.MinMaxRect(w.xMin - margin, w.yMin - margin, w.xMax + margin, w.yMax + margin);
            float big = Mathf.Max(m.World.width, m.World.height);
            m.Ppm = Mathf.Clamp(1024f / big, 0.5f, 4f);
            int tw = Mathf.Max(8, Mathf.CeilToInt(m.World.width * m.Ppm)), th = Mathf.Max(8, Mathf.CeilToInt(m.World.height * m.Ppm));
            m.Tex = new Texture2D(tw, th, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "EverheimDungeonMap" };
            Plugin.Log.LogInfo($"{Tag} 地図を用意した: 部屋 {m.Rooms.Count}・つながり {m.Rooms.Sum(r => r.Next.Count) / 2}・広さ {m.World.width:0}x{m.World.height:0}m・{tw}x{th}px（{m.Ppm:0.##}px/m）・鍵 {m.Key}");
            return m;
        }

        internal static int RoomAt(Map m, Vector3 pos)
        {
            if (m.CurRoom >= 0 && m.CurRoom < m.Rooms.Count && m.Rooms[m.CurRoom].Contains(pos)) return m.CurRoom;
            for (int i = 0; i < m.Rooms.Count; i++) if (m.Rooms[i].Contains(pos)) return i;
            return -1;
        }

        /// <summary>自分のいる部屋と通った道を覚える。描き直しが要るほど増えたら true（通った道だけなら m.Fresh に溜まり、描き足しで済む）。</summary>
        internal static bool Step(Map m, Vector3 pos, int lv)
        {
            bool changed = false;
            Walk(m, pos, DungeonMappingConfig.Trail());
            int r = RoomAt(m, pos);
            m.CurRoom = r;
            if (r >= 0 && VisitedOf(m.Key).Add(m.Rooms[r].Key) && lv >= 2) changed = true;
            if (lv >= 5)
            {
                float rad = DungeonMappingConfig.Radius();
                HashSet<string> seen = SeenOf(m.Key);
                foreach (RoomBox b in m.Rooms)
                {
                    // 箱の一番近い点までの距離
                    Vector3 l = b.Inv * (pos - b.C);
                    float dx = Mathf.Max(0f, Mathf.Abs(l.x) - b.Hx), dz = Mathf.Max(0f, Mathf.Abs(l.z) - b.Hz);
                    if (dx * dx + dz * dz <= rad * rad && Mathf.Abs(b.C.y - pos.y) <= b.Hy + 6f && seen.Add(b.Key)) changed = true;
                }
            }
            return changed;
        }

        // ---------------- 描く ----------------

        private static readonly Color32 Clear = new Color32(0, 0, 0, 0);
        private static readonly Color32 FillVisited = new Color32(206, 186, 146, 255);   // 通った道
        private static readonly Color32 FillRoom = new Color32(104, 92, 72, 215);         // 入った部屋の形（Lv2・通った道より暗く）
        private static readonly Color32 EdgeVisited = new Color32(92, 74, 50, 255);
        private static readonly Color32 FillSeen = new Color32(128, 116, 92, 235);
        private static readonly Color32 EdgeSeen = new Color32(70, 60, 46, 255);
        private static readonly Color32 FillNext = new Color32(60, 60, 64, 150);
        private static readonly Color32 EdgeNext = new Color32(150, 150, 156, 230);
        private static readonly Color32 ChestCol = new Color32(255, 200, 40, 255);
        private static readonly Color32 ExitCol = new Color32(70, 220, 255, 255);

        internal static void Redraw(Map m, int lv)
        {
            int w = m.Tex.width, h = m.Tex.height;
            var px = new Color32[w * h];
            for (int i = 0; i < px.Length; i++) px[i] = Clear;
            HashSet<string> vis = VisitedOf(m.Key), seen = SeenOf(m.Key);
            var shown = new bool[m.Rooms.Count];
            // 隣（Lv2）を先に描き、上に入った部屋を重ねる
            if (lv >= 2)
                for (int i = 0; i < m.Rooms.Count; i++)
                {
                    if (!vis.Contains(m.Rooms[i].Key)) continue;
                    foreach (int j in m.Rooms[i].Next)
                        if (!vis.Contains(m.Rooms[j].Key) && !(lv >= 5 && seen.Contains(m.Rooms[j].Key))) FillBox(m, px, m.Rooms[j], FillNext, EdgeNext);
                }
            for (int i = 0; i < m.Rooms.Count && lv >= 2; i++)
            {
                RoomBox b = m.Rooms[i];
                if (vis.Contains(b.Key)) { FillBox(m, px, b, FillRoom, EdgeVisited); shown[i] = true; }
                else if (lv >= 5 && seen.Contains(b.Key)) { FillBox(m, px, b, FillSeen, EdgeSeen); shown[i] = true; }
            }
            // 通った道（どの段でも・部屋の上に重ねる）
            foreach (long c in TrailOf(m.Key).Cells) PaintCell(m, px, c);
            m.Fresh.Clear();
            m.Px = px;
            m.Shown = shown;
            Marks(m, px, lv);
            m.Tex.SetPixels32(px);
            m.Tex.Apply(false);
            m.Dirty = false;
            m.DrawnLevel = lv;
        }

        private static void Marks(Map m, Color32[] px, int lv)
        {
            if (lv >= 3 && m.Shown != null)
                foreach (Vector3 c in m.Chests)
                {
                    int r = RoomAt(m, c);
                    if (r >= 0 && r < m.Shown.Length && m.Shown[r]) Dot(m, px, c, 0.9f, ChestCol, false);
                }
            if (lv >= 4)
                foreach (Vector3 e in m.Exits) Dot(m, px, e, 1.3f, ExitCol, true);
        }

        /// <summary>前に描いてから増えた通った道だけを描き足す（全部を描き直さない）。</summary>
        internal static void PaintFresh(Map m, int lv)
        {
            if (m.Px == null || m.Px.Length != m.Tex.width * m.Tex.height) { Redraw(m, lv); return; }
            foreach (long c in m.Fresh) PaintCell(m, m.Px, c);
            m.Fresh.Clear();
            Marks(m, m.Px, lv);   // 印は道より上
            m.Tex.SetPixels32(m.Px);
            m.Tex.Apply(false);
        }

        private static void PaintCell(Map m, Color32[] px, long c)
        {
            int w = m.Tex.width, h = m.Tex.height;
            float wx = CellX(c), wz = CellZ(c);
            int x0 = Mathf.Max(0, Mathf.FloorToInt((wx - m.World.xMin) * m.Ppm)), x1 = Mathf.Min(w - 1, Mathf.CeilToInt((wx + 1f - m.World.xMin) * m.Ppm) - 1);
            int y0 = Mathf.Max(0, Mathf.FloorToInt((wz - m.World.yMin) * m.Ppm)), y1 = Mathf.Min(h - 1, Mathf.CeilToInt((wz + 1f - m.World.yMin) * m.Ppm) - 1);
            x1 = Mathf.Max(x0, x1); y1 = Mathf.Max(y0, y1);   // 1m が1ピクセル未満の大きいダンジョンでも1つは塗る
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++) px[y * w + x] = FillVisited;
        }

        private static void FillBox(Map m, Color32[] px, RoomBox b, Color32 fill, Color32 edge)
        {
            int w = m.Tex.width, h = m.Tex.height;
            int x0 = Mathf.Clamp(Mathf.FloorToInt((b.Aabb.xMin - m.World.xMin) * m.Ppm), 0, w - 1);
            int x1 = Mathf.Clamp(Mathf.CeilToInt((b.Aabb.xMax - m.World.xMin) * m.Ppm), 0, w - 1);
            int y0 = Mathf.Clamp(Mathf.FloorToInt((b.Aabb.yMin - m.World.yMin) * m.Ppm), 0, h - 1);
            int y1 = Mathf.Clamp(Mathf.CeilToInt((b.Aabb.yMax - m.World.yMin) * m.Ppm), 0, h - 1);
            float edgeM = Mathf.Max(0.5f, 1.2f / m.Ppm);
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    var wpos = new Vector3(m.World.xMin + (x + 0.5f) / m.Ppm, b.C.y, m.World.yMin + (y + 0.5f) / m.Ppm);
                    Vector3 l = b.Inv * (wpos - b.C);
                    float ax = Mathf.Abs(l.x), az = Mathf.Abs(l.z);
                    if (ax > b.Hx || az > b.Hz) continue;
                    bool isEdge = ax > b.Hx - edgeM || az > b.Hz - edgeM;
                    px[y * w + x] = isEdge ? edge : fill;
                }
        }

        private static void Dot(Map m, Color32[] px, Vector3 c, float radiusM, Color32 col, bool diamond)
        {
            int w = m.Tex.width, h = m.Tex.height;
            float cx = (c.x - m.World.xMin) * m.Ppm, cy = (c.z - m.World.yMin) * m.Ppm;
            float r = Mathf.Max(2f, radiusM * m.Ppm);
            for (int y = Mathf.FloorToInt(cy - r); y <= Mathf.CeilToInt(cy + r); y++)
                for (int x = Mathf.FloorToInt(cx - r); x <= Mathf.CeilToInt(cx + r); x++)
                {
                    if (x < 0 || y < 0 || x >= w || y >= h) continue;
                    float dx = Mathf.Abs(x + 0.5f - cx), dy = Mathf.Abs(y + 0.5f - cy);
                    bool inside = diamond ? dx + dy <= r : (dx <= r && dy <= r);
                    if (!inside) continue;
                    bool rim = diamond ? dx + dy > r - 1.2f : (dx > r - 1f || dy > r - 1f);
                    px[y * w + x] = rim ? new Color32(20, 20, 20, 255) : col;
                }
        }

        /// <summary>描いた範囲（入った部屋・見えた部屋・出口）を包む xz の箱。何も無ければ false。</summary>
        internal static bool DrawnBounds(Map m, int lv, out Rect r)
        {
            r = default;
            bool any = false;
            HashSet<string> vis = VisitedOf(m.Key), seen = SeenOf(m.Key);
            Trail tr = TrailOf(m.Key);
            if (tr.Any) { r = tr.Bounds; any = true; }
            foreach (RoomBox b in m.Rooms)
            {
                if (lv < 2) break;   // Lv1 は通った道だけ
                bool on = vis.Contains(b.Key) || (lv >= 5 && seen.Contains(b.Key));
                if (!on && lv >= 2) on = b.Next.Any(j => vis.Contains(m.Rooms[j].Key));
                if (!on) continue;
                r = any ? Rect.MinMaxRect(Mathf.Min(r.xMin, b.Aabb.xMin), Mathf.Min(r.yMin, b.Aabb.yMin), Mathf.Max(r.xMax, b.Aabb.xMax), Mathf.Max(r.yMax, b.Aabb.yMax)) : b.Aabb;
                any = true;
            }
            if (lv >= 4)
                foreach (Vector3 e in m.Exits)
                {
                    r = any ? Rect.MinMaxRect(Mathf.Min(r.xMin, e.x), Mathf.Min(r.yMin, e.z), Mathf.Max(r.xMax, e.x), Mathf.Max(r.yMax, e.z)) : new Rect(e.x, e.z, 0f, 0f);
                    any = true;
                }
            return any;
        }

        internal static Sprite ArrowSprite()
        {
            const int n = 32;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
            var px = new Color32[n * n];
            // 上向きの三角（下の辺の中央を少し欠いた矢じり）
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float fy = (y + 0.5f) / n, fx = Mathf.Abs((x + 0.5f) / n - 0.5f);
                    bool tri = fy >= 0.06f && fy <= 0.96f && fx <= (0.96f - fy) * 0.48f;
                    bool notch = fy < 0.32f && fx < (0.32f - fy) * 1.0f;
                    bool inside = tri && !notch;
                    bool rimC = inside && (fy < 0.12f || fx > (0.96f - fy) * 0.48f - 0.06f);
                    px[y * n + x] = !inside ? new Color32(0, 0, 0, 0) : rimC ? new Color32(20, 20, 20, 255) : new Color32(255, 255, 255, 255);
                }
            t.SetPixels32(px);
            t.Apply();
            return Sprite.Create(t, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f));
        }
    }

    // ---------------- 画面 ----------------

    [HarmonyPatch(typeof(Minimap), "Start")]
    internal static class DungeonMapping_Minimap_Start
    {
        private static void Postfix(Minimap __instance)
        {
            try { if (__instance.GetComponent<DungeonMappingHud>() == null) __instance.gameObject.AddComponent<DungeonMappingHud>(); }
            catch (Exception e) { FirstN.Log("dmap.add", 3, DungeonMapping.Tag + " 付けられなかった: " + e.Message); }
        }
    }

    internal sealed class DungeonMappingHud : MonoBehaviour
    {
        private Minimap _mm;
        private RectTransform _small, _large;
        private RawImage _smallImg, _largeImg;
        private RectTransform _smallArrow, _largeArrow;
        private DungeonMapping.Map _map;
        private float _nextScan, _nextTick, _nextObjs;
        private int _lastLevel = -1;
        private Coroutine _probe;

        private void Start()
        {
            _mm = GetComponent<Minimap>();
            try { Build(); }
            catch (Exception e) { FirstN.Log("dmap.build", 3, DungeonMapping.Tag + " 画面を作れなかった: " + e.Message); }
            string loc = DungeonMappingConfig.ProbeLocation?.Value ?? "";
            if (loc.Trim().Length > 0) _probe = StartCoroutine(Probe(loc));
        }

        private void Build()
        {
            Sprite arrow = DungeonMapping.ArrowSprite();
            _small = Panel("EverheimDungeonMapSmall", _mm.m_smallRoot, out _smallImg, out _smallArrow, arrow, 18f);
            _large = Panel("EverheimDungeonMapLarge", _mm.m_largeRoot, out _largeImg, out _largeArrow, arrow, 26f);
            Plugin.Log.LogInfo(DungeonMapping.Tag + " 地図の重ね絵を用意した");
        }

        /// <summary>バニラの地図の枠（root）と同じ親・同じ位置に、最後の兄弟として重ねる。root が隠れても自分は出せる。</summary>
        private static RectTransform Panel(string name, GameObject root, out RawImage img, out RectTransform arrow, Sprite arrowSprite, float arrowSize)
        {
            var src = (RectTransform)root.transform;
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(src.parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = src.anchorMin; rt.anchorMax = src.anchorMax; rt.pivot = src.pivot;
            rt.anchoredPosition = src.anchoredPosition; rt.sizeDelta = src.sizeDelta;
            rt.localScale = src.localScale; rt.localRotation = src.localRotation;
            rt.SetAsLastSibling();
            var bg = go.AddComponent<Image>();
            bg.color = new Color(0.05f, 0.05f, 0.06f, 0.92f);
            bg.raycastTarget = false;
            go.AddComponent<RectMask2D>();
            var ig = new GameObject("map", typeof(RectTransform));
            ig.transform.SetParent(rt, false);
            var irt = (RectTransform)ig.transform;
            irt.anchorMin = Vector2.zero; irt.anchorMax = Vector2.one; irt.offsetMin = new Vector2(6f, 6f); irt.offsetMax = new Vector2(-6f, -6f);
            img = ig.AddComponent<RawImage>();
            img.raycastTarget = false;
            var ag = new GameObject("me", typeof(RectTransform));
            ag.transform.SetParent(irt, false);
            arrow = (RectTransform)ag.transform;
            arrow.anchorMin = arrow.anchorMax = new Vector2(0.5f, 0.5f);
            arrow.sizeDelta = new Vector2(arrowSize, arrowSize);
            var ai = ag.AddComponent<Image>();
            ai.sprite = arrowSprite;
            ai.raycastTarget = false;
            go.SetActive(false);
            return rt;
        }

        private void Update()
        {
            try { Tick(); }
            catch (Exception e) { FirstN.Log("dmap.tick", 3, DungeonMapping.Tag + " 落ちた: " + e.Message); }
        }

        private void Tick()
        {
            Player p = Player.m_localPlayer;
            int lv = p != null ? DungeonMapping.Level(p) : 0;
            bool inside = p != null && lv > 0 && p.InInterior() && !p.IsDead();
            if (!inside)
            {
                Show(false, false);
                return;
            }
            Vector3 pos = p.transform.position;
            float now = Time.time;
            bool lost = _map == null || _map.Gen == null;
            if ((lost || DungeonMapping.RoomAt(_map, pos) < 0) && now >= _nextScan)
            {
                // 別のダンジョンへ移ったかもしれない（部屋の外＝通路の継ぎ目でも来るので 2秒に1回だけ探す）
                _nextScan = now + 2f;
                DungeonGenerator found = Find(pos);
                if (found != null && (lost || found != _map.Gen)) { _map = DungeonMapping.Build(found); _nextObjs = 0f; }
                else if (found == null && lost) _map = null;
            }
            if (_map == null) { Show(false, false); return; }
            if (now >= _nextObjs) { _nextObjs = now + 3f; if (Objects(_map)) _map.Dirty = true; }
            if (now >= _nextTick) { _nextTick = now + 0.2f; if (DungeonMapping.Step(_map, pos, lv)) _map.Dirty = true; }
            if (lv != _lastLevel) { _lastLevel = lv; _map.Dirty = true; }
            if (_map.Dirty) DungeonMapping.Redraw(_map, lv);
            else if (_map.Fresh.Count > 0) DungeonMapping.PaintFresh(_map, lv);

            bool large = _mm.m_mode == Minimap.MapMode.Large;
            bool small = _mm.m_mode == Minimap.MapMode.Small;
            Show(small, large);
            float yaw = -p.transform.eulerAngles.y;
            if (small) Place(_smallImg, _smallArrow, pos, yaw, CenterRect(pos, DungeonMappingConfig.SmallViewMeters?.Value ?? 64f, _smallImg));
            if (large)
            {
                Rect r;
                if (!DungeonMapping.DrawnBounds(_map, lv, out r)) r = new Rect(pos.x, pos.z, 0f, 0f);
                r = Rect.MinMaxRect(Mathf.Min(r.xMin, pos.x) - 8f, Mathf.Min(r.yMin, pos.z) - 8f, Mathf.Max(r.xMax, pos.x) + 8f, Mathf.Max(r.yMax, pos.z) + 8f);
                Place(_largeImg, _largeArrow, pos, yaw, FitRect(r, _largeImg));
            }
        }

        private void Show(bool small, bool large)
        {
            if (_small != null && _small.gameObject.activeSelf != small) _small.gameObject.SetActive(small);
            if (_large != null && _large.gameObject.activeSelf != large) _large.gameObject.SetActive(large);
        }

        /// <summary>自分を中心にした size m 四方（枠の縦横比に合わせる）。</summary>
        private static Rect CenterRect(Vector3 pos, float size, RawImage img)
        {
            Rect pr = img.rectTransform.rect;
            float aspect = pr.height > 1f ? pr.width / pr.height : 1f;
            float wm = aspect >= 1f ? size * aspect : size, hm = aspect >= 1f ? size : size / aspect;
            return new Rect(pos.x - wm / 2f, pos.z - hm / 2f, wm, hm);
        }

        /// <summary>r（xz）が枠に収まるよう、縦横比を保って広げる。</summary>
        private static Rect FitRect(Rect r, RawImage img)
        {
            Rect pr = img.rectTransform.rect;
            float aspect = pr.height > 1f ? pr.width / pr.height : 1f;
            float w = Mathf.Max(r.width, 24f), h = Mathf.Max(r.height, 24f);
            if (w / h < aspect) w = h * aspect; else h = w / aspect;
            return new Rect(r.center.x - w / 2f, r.center.y - h / 2f, w, h);
        }

        private void Place(RawImage img, RectTransform arrow, Vector3 pos, float yaw, Rect view)
        {
            img.texture = _map.Tex;
            Rect wr = _map.World;
            img.uvRect = new Rect((view.xMin - wr.xMin) / wr.width, (view.yMin - wr.yMin) / wr.height, view.width / wr.width, view.height / wr.height);
            Rect pr = img.rectTransform.rect;
            arrow.anchoredPosition = new Vector2((pos.x - view.center.x) / view.width * pr.width, (pos.z - view.center.y) / view.height * pr.height);
            arrow.localRotation = Quaternion.Euler(0f, 0f, yaw);
        }

        private static DungeonGenerator Find(Vector3 pos)
        {
            DungeonGenerator best = null;
            float bd = float.MaxValue;
            foreach (DungeonGenerator g in FindObjectsOfType<DungeonGenerator>())
            {
                if (g == null) continue;
                foreach (Room r in g.GetComponentsInChildren<Room>())
                {
                    if (r == null) continue;
                    Vector3 l = Quaternion.Inverse(r.transform.rotation) * (pos - r.transform.position);
                    if (Mathf.Abs(l.x) <= r.m_size.x * 0.5f + 1f && Mathf.Abs(l.z) <= r.m_size.z * 0.5f + 1f && Mathf.Abs(l.y) <= Mathf.Max(2f, r.m_size.y * 0.5f) + 2f)
                        return g;
                }
                float d = (g.transform.position - pos).sqrMagnitude;
                if (d < bd) { bd = d; best = g; }
            }
            return bd < 200f * 200f ? best : null;
        }

        /// <summary>箱（Container）と出口（Teleport）をダンジョンの範囲から拾い直す。変わったら true。</summary>
        private static bool Objects(DungeonMapping.Map m)
        {
            int before = m.Chests.Count * 1000 + m.Exits.Count;
            m.Chests.Clear();
            m.Exits.Clear();
            Rect wr = m.World;
            foreach (Container c in FindObjectsOfType<Container>())
            {
                if (c == null) continue;
                Vector3 p = c.transform.position;
                if (!wr.Contains(new Vector2(p.x, p.z)) || Mathf.Abs(p.y - m.Y) > 60f) continue;
                if (c.GetComponentInParent<Player>() != null) continue;
                m.Chests.Add(p);
            }
            foreach (Teleport t in FindObjectsOfType<Teleport>())
            {
                if (t == null) continue;
                Vector3 p = t.transform.position;
                if (!wr.Contains(new Vector2(p.x, p.z)) || Mathf.Abs(p.y - m.Y) > 60f) continue;
                m.Exits.Add(p);
            }
            return before != m.Chests.Count * 1000 + m.Exits.Count;
        }

        // ---------------- 検証（ProbeLocation が空でないときだけ） ----------------

        private IEnumerator Probe(string locs)
        {
            string T = DungeonMapping.Tag + " ";
            string outDir = DungeonMappingConfig.ProbeOut?.Value ?? "";
            Plugin.Log.LogInfo(T + "DMAP_PROBE_BEGIN " + locs + " → " + outDir);
            float t0 = Time.realtimeSinceStartup;
            while (Player.m_localPlayer == null || ZoneSystem.instance == null || Player.m_localPlayer.IsTeleporting())
            {
                if (Time.realtimeSinceStartup - t0 > 400f) { Plugin.Log.LogWarning(T + "DMAP_PROBE_FAIL no player"); yield break; }
                yield return new WaitForSeconds(1f);
            }
            yield return new WaitForSeconds(6f);
            Player p = Player.m_localPlayer;
            try { p.SetGodMode(true); } catch (Exception) { }
            ZoneSystem.LocationInstance li = default;
            string used = null;
            foreach (string raw in locs.Split(','))
            {
                string n = raw.Trim();
                if (n.Length == 0) continue;
                if (ZoneSystem.instance.FindClosestLocation(n, p.transform.position, out li)) { used = n; break; }
            }
            if (used == null) { Plugin.Log.LogWarning(T + "DMAP_PROBE_FAIL no location " + locs); yield break; }
            Plugin.Log.LogInfo(T + "場所 " + used + " " + li.m_position + " へ飛ぶ");
            p.TeleportTo(li.m_position + Vector3.up * 2f, Quaternion.identity, true);
            DungeonGenerator g = null;
            t0 = Time.realtimeSinceStartup;
            while (g == null)
            {
                if (Time.realtimeSinceStartup - t0 > 120f) { Plugin.Log.LogWarning(T + "DMAP_PROBE_FAIL no dungeon"); yield break; }
                yield return new WaitForSeconds(1f);
                if (p.IsTeleporting()) continue;
                foreach (DungeonGenerator d in FindObjectsOfType<DungeonGenerator>())
                {
                    Vector3 dp = d.transform.position;
                    if (new Vector2(dp.x - li.m_position.x, dp.z - li.m_position.z).magnitude < 80f && d.GetComponentsInChildren<Room>().Length > 0) { g = d; break; }
                }
            }
            yield return new WaitForSeconds(2f);
            DungeonMapping.Map m = DungeonMapping.Build(g);
            if (m == null) { Plugin.Log.LogWarning(T + "DMAP_PROBE_FAIL no rooms"); yield break; }
            // 入口の部屋から、つながりを一本道でたどる（行き止まりなら来た道の別の枝へ）
            int start = 0;
            Room[] rooms = g.GetComponentsInChildren<Room>().Where(r => r != null && !(r.m_size.x == 0 && r.m_size.z == 0)).ToArray();
            for (int i = 0; i < rooms.Length && i < m.Rooms.Count; i++) if (rooms[i].m_entrance) { start = i; break; }
            var path = new List<int> { start };
            var used2 = new HashSet<int> { start };
            int want = Mathf.Max(2, DungeonMappingConfig.ProbeRooms?.Value ?? 5);
            int guard = 0;
            while (path.Count < want && guard++ < 200)
            {
                int cur = path[path.Count - 1];
                int nx = m.Rooms[cur].Next.Where(j => !used2.Contains(j)).OrderBy(j => (m.Rooms[j].C - m.Rooms[start].C).sqrMagnitude).Reverse().FirstOrDefault(-1);
                if (nx < 0)
                {
                    // 今までの道のどこかから分かれる
                    nx = path.SelectMany(i => m.Rooms[i].Next).FirstOrDefault(j => !used2.Contains(j), -1);
                    if (nx < 0) break;
                }
                path.Add(nx); used2.Add(nx);
            }
            Plugin.Log.LogInfo(T + "歩く部屋: " + string.Join(" → ", path.Select(i => i + "(" + m.Rooms[i].Key + ")")) + "／全 " + m.Rooms.Count);
            ProbeLevel = 1;
            _map = null;
            Vector3 prev = m.Rooms[path[0]].C + Vector3.up * 0.6f;
            foreach (int i in path)
            {
                // transform だけ動かすと剛体が元の位置へ戻す（1回目の撮影で5部屋中1部屋しか入らなかった）。剛体の位置も毎こま合わせる
                // 前の部屋の真ん中から歩くように動かす（通った道が線で残る・2026-11-25）。壁は抜ける（検証の動かし方）
                Vector3 c = m.Rooms[i].C + Vector3.up * 0.6f, from = prev;
                prev = c;
                Rigidbody rb = p.GetComponent<Rigidbody>();
                float t0w = Time.time, until = Time.time + 1.6f;
                while (Time.time < until)
                {
                    Vector3 at = Vector3.Lerp(from, c, Mathf.Clamp01((Time.time - t0w) / 1.0f));
                    p.transform.position = at;
                    if (rb != null) { rb.position = at; rb.linearVelocity = Vector3.zero; }
                    yield return null;
                }
                Plugin.Log.LogInfo(T + $"DMAP_STEP room={i} at={p.transform.position} in_room={m.Rooms[i].Contains(p.transform.position)} visited={DungeonMapping.VisitedOf(m.Key).Contains(m.Rooms[i].Key)}");
            }
            // 最後の部屋の中で、入口の方を向く
            Vector3 toStart = m.Rooms[start].C - p.transform.position; toStart.y = 0f;
            if (toStart.sqrMagnitude > 0.1f) p.transform.rotation = Quaternion.LookRotation(toStart.normalized);
            var vis = DungeonMapping.VisitedOf(m.Key);
            int inPath = path.Count(i => vis.Contains(m.Rooms[i].Key));
            int outPath = m.Rooms.Where((b, i) => !path.Contains(i) && vis.Contains(b.Key)).Count();
            Plugin.Log.LogInfo(T + $"DMAP_VISITED path={path.Count} visited_in_path={inPath} visited_outside={outPath} total_rooms={m.Rooms.Count} trail_cells={DungeonMapping.TrailOf(m.Key).Cells.Count}");
            _mm.SetMapMode(Minimap.MapMode.Small);
            foreach (int lv in new[] { 1, 2, 3, 4, 5 })
            {
                DungeonMapping.ProbeLevel = lv;
                yield return new WaitForSeconds(0.8f);
                yield return Grab(outDir, "small_lv" + lv);
            }
            foreach (int lv in new[] { 1, 5 })
            {
                DungeonMapping.ProbeLevel = lv;
                _mm.SetMapMode(Minimap.MapMode.Large);
                yield return new WaitForSeconds(1.0f);
                yield return Grab(outDir, "large_lv" + lv);
            }
            // 覚えていない（Lv0）ときはバニラのまま
            DungeonMapping.ProbeLevel = 0;
            _mm.SetMapMode(Minimap.MapMode.Small);
            yield return new WaitForSeconds(0.8f);
            yield return Grab(outDir, "small_lv0");
            DungeonMapping.ProbeLevel = -1;
            Plugin.Log.LogInfo(T + "DMAP_PROBE_DONE w=" + Screen.width + " h=" + Screen.height);
        }

        private static IEnumerator Grab(string dir, string name)
        {
            yield return new WaitForEndOfFrame();
            Texture2D t = null;
            try
            {
                t = ScreenCapture.CaptureScreenshotAsTexture();
                Color32[] px = t.GetPixels32();
                var bytes = new byte[px.Length * 3];
                for (int i = 0; i < px.Length; i++) { bytes[i * 3] = px[i].r; bytes[i * 3 + 1] = px[i].g; bytes[i * 3 + 2] = px[i].b; }
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, name + ".rgb"), bytes);
                Plugin.Log.LogInfo(DungeonMapping.Tag + " DMAP_FRAME " + name + " " + t.width + "x" + t.height);
            }
            catch (Exception e) { Plugin.Log.LogWarning(DungeonMapping.Tag + " DMAP_FRAME_FAIL " + name + " " + e.Message); }
            finally { if (t != null) Destroy(t); }
        }

        private static int ProbeLevel { set { DungeonMapping.ProbeLevel = value; } }
    }

    internal static class DungeonMappingLinq
    {
        public static int FirstOrDefault(this IEnumerable<int> s, int def) { foreach (int x in s) return x; return def; }
        public static int FirstOrDefault(this IEnumerable<int> s, Func<int, bool> f, int def) { foreach (int x in s) if (f(x)) return x; return def; }
    }
}
