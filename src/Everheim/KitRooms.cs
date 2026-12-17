using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using SoftReferenceableAssets;
using SoftReferenceableAssets.SceneManagement;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// キットで組む新しい部屋（要件 D-14・D-18・2026-11-23 に PoC として作り、2026-11-24 から本番で稼働中（V-633・V-712・V-724）・スキル valheim-dungeon-parts）。
    ///
    /// 作者の言葉:「⑤一応、新しい部品で作るとなった時のクオリティをたたき出せる方式を組み立ててclaudeスキルにするのも並列して進めたいね。」
    ///
    /// 方式（kitbash）: バニラの部屋は建築キット（SunkenKit_int_wall_4x4 など）を4m格子に並べて作られている。
    ///   キットの部品は単体では読み込めない（manifest_extended にしか無い）ので、同じテーマのバニラの部屋の prefab を読み込み、
    ///   その子から部品を取り出して型紙（カタログ）にする。新しい部屋はその部品を並べた GameObject で、
    ///   ①ゲームの資産の読み込み器（Runtime.s_assetLoader・公開の IAssetLoader）を包んで自分の AssetID を答えさせ、
    ///   ②DungeonDB の部屋の一覧に足す。生成（PlaceRoom）は SoftReference 経由でしか部屋を読まないため、この2つで足りる。
    ///   湧き場所・箱など ZNetView を持つ物は型紙に入れず、生成（Full）のあとにこちらで置く（型紙は有効なまま遠くに置くので、
    ///   ZNetView を入れると Awake で ZDO ができてしまう）。友人の端末は保存された部屋の名前のハッシュから同じ型紙を引く（要 Everheim）。
    /// </summary>
    internal static class KitRoomsConfig
    {
        public const string Section = "298_KitRooms";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> Weight;
        public static ConfigEntry<bool> SelfTest;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled2", true, "（2026-11-23 に既定を有効にした・古い鍵 Enabled は使わない）キットで組んだ新しい部屋（層の主・休憩・釣りの地底湖・景色の地底湖・浸水区域 ×墓所と沈んだ墓）をダンジョンの部屋に足す。友人の端末にも同じ Everheim が要る。");
            Weight = c.Bind(Section, "Weight", 1f, new ConfigDescription("新しい部屋の出やすさ（バニラの部屋は 1）。試験では大きくする。", new AcceptableValueRange<float>(0f, 1000f)));
            SelfTest = c.Bind(Section, "SelfTest", true, "登録の後に、型紙を光線で検査してログに出す（床・壁の穴・出口・天井・箱の外へのはみ出し）。");
        }
    }

    /// <summary>ゲームの資産の読み込み器を包み、自分の AssetID だけ自分で答える（他は元へそのまま渡す）。</summary>
    internal sealed class KitAssetLoader : IAssetLoader
    {
        internal readonly IAssetLoader Inner;
        internal readonly Dictionary<AssetID, GameObject> Assets = new Dictionary<AssetID, GameObject>();
        internal readonly Dictionary<AssetID, string> Paths = new Dictionary<AssetID, string>();

        internal KitAssetLoader(IAssetLoader inner) { Inner = inner; }
        private bool Mine(AssetID id) => Assets.ContainsKey(id);

        public void IncrementReferenceCounter(AssetID a) { if (!Mine(a)) Inner.IncrementReferenceCounter(a); }
        public LoadResult Load(AssetID a) => Mine(a) ? LoadResult.Succeeded : Inner.Load(a);
        public LoadResult SwapLoad(AssetID l, AssetID u) => Inner.SwapLoad(l, u);
        public LoadResult SwapLoad(AssetID l, AssetID[] u) => Inner.SwapLoad(l, u);
        public LoadResult SwapLoad(AssetID[] l, AssetID[] u) => Inner.SwapLoad(l, u);
        public void LoadAsync(AssetID a) { if (!Mine(a)) Inner.LoadAsync(a); }
        public void CallbackWhenLoaded(AssetID a, LoadedHandler cb) { if (Mine(a)) cb?.Invoke(a, LoadResult.Succeeded); else Inner.CallbackWhenLoaded(a, cb); }
        public void WaitForLoadToComplete(AssetID a) { if (!Mine(a)) Inner.WaitForLoadToComplete(a); }
        public void Release(AssetID a) { if (!Mine(a)) Inner.Release(a); }
        public T Get<T>(AssetID a) where T : UnityEngine.Object => Assets.TryGetValue(a, out var go) ? go as T : Inner.Get<T>(a);
        public bool IsAvailable(AssetID a) => Mine(a) || Inner.IsAvailable(a);
        public bool IsLoading(AssetID a) => !Mine(a) && Inner.IsLoading(a);
        public bool IsLoaded(AssetID a) => Mine(a) || Inner.IsLoaded(a);
        public string GetPath(AssetID a) => Paths.TryGetValue(a, out var p) ? p : Inner.GetPath(a);
        // 2026-11-26: Valheim 1.0.30 で IAssetLoader に GetName が増えた（無いと型の読み込みで落ち、キット部屋が1つも登録されない）
        public string GetName(AssetID a) => Assets.TryGetValue(a, out var go) && go != null ? go.name : Inner.GetName(a);
        public void LoadScene(AssetID a, LoadSceneMode m) => Inner.LoadScene(a, m);
        public void LoadScene(string s, LoadSceneMode m) => Inner.LoadScene(s, m);
        public ILoadSceneAsyncOperation LoadSceneAsync(AssetID a, LoadSceneMode m) => Inner.LoadSceneAsync(a, m);
        public ILoadSceneAsyncOperation LoadSceneAsync(string s, LoadSceneMode m) => Inner.LoadSceneAsync(s, m);
        public Dictionary<string, AssetID> GetAllAssetPathsMappedToAssetID()
        {
            var d = Inner.GetAllAssetPathsMappedToAssetID();
            foreach (var kv in Paths) d[kv.Value] = kv.Key;
            return d;
        }
    }


    /// <summary>部屋の設計図（型紙を組む指示）。座標は部屋の原点から。出口の床の高さは様式ごと（沈んだ墓 -2.5・墓所 -1.5）。</summary>
    internal sealed class KitRoomPlan
    {
        internal struct Piece { public string Kit; public Vector3 Pos; public Vector3 Euler; public Vector3 Scale; public bool Ceiling; }
        internal struct Net { public string Prefab; public Vector3 Pos; public float Yaw; public float Chance; public int Level; public bool Fire; }
        internal struct Door { public Vector3 Pos; public float Yaw; public string Type; }
        internal struct Probe { public Vector3 Pos; public string What; }

        public string Name, Kind;
        public Room.Theme Theme;
        public Vector3Int Size;
        public float FloorTop, RayHigh, WallInset, DoorHalf;
        public float PitHx, PitHz, PitTop;              // 中央の窪み（湖・水路）。PitHx=0 なら無し
        public readonly List<Piece> Pieces = new List<Piece>();
        public readonly List<Net> Nets = new List<Net>();
        public readonly List<Door> Doors = new List<Door>();
        public readonly List<Vector3> Solids = new List<Vector3>();   // 床の検査で除く柱・明かり（x, z, 半径）
        public readonly List<Probe> Probes = new List<Probe>();       // 水の深さを測る点

        public void Add(string kit, float x, float y, float z, float ex = 0, float ey = 0, float ez = 0, Vector3? scale = null, bool ceiling = false)
            => Pieces.Add(new Piece { Kit = kit, Pos = new Vector3(x, y, z), Euler = new Vector3(ex, ey, ez), Scale = scale ?? Vector3.one, Ceiling = ceiling });
        public void Add(string kit, Vector3 p, float ey, Vector3? scale = null) => Add(kit, p.x, p.y, p.z, 0, ey, 0, scale);
        public void AddNet(string prefab, float x, float y, float z, float yaw = 0, float chance = 1f, int level = 0, bool fire = false)
            => Nets.Add(new Net { Prefab = prefab, Pos = new Vector3(x, y, z), Yaw = yaw, Chance = chance, Level = level, Fire = fire });
        public bool InPit(float x, float z) => PitHx > 0 && Mathf.Abs(x) < PitHx - 0.01f && Mathf.Abs(z) < PitHz - 0.01f;

        /// <summary>この点で床がどの高さにあるべきか（null＝検査しない）。</summary>
        public float? ExpectFloor(float x, float z)
        {
            foreach (var s in Solids) if (new Vector2(x - s.x, z - s.y).magnitude < s.z + 0.6f) return null;
            if (PitHx > 0 && Mathf.Abs(Mathf.Abs(x) - PitHx) < 0.6f && Mathf.Abs(z) < PitHz + 0.6f) return null;   // 縁
            if (PitHx > 0 && Mathf.Abs(Mathf.Abs(z) - PitHz) < 0.6f && Mathf.Abs(x) < PitHx + 0.6f) return null;
            return InPit(x, z) ? PitTop : FloorTop;
        }
    }

    /// <summary>部品の流儀（沈んだ墓は 4m の板、墓所は岩の板と 2m の床）。同じ設計の部屋を両方の様式で組む。</summary>
    internal abstract class KitStyle
    {
        public string Prefix, Chest, Pickable, Light;
        public Room.Theme Theme;
        public float FloorTop, CeilUnder, RayHigh, WallInset, DoorHalf;
        public string BossSpawner, MinionSpawner, ExtraSpawner, LakeFish;
        public abstract float Tile { get; }
        public abstract void FloorTile(KitRoomPlan p, float x, float z, float top);
        public abstract void Walls(KitRoomPlan p, int S, int doorMask);
        public abstract void Ceiling(KitRoomPlan p, int S);
        public abstract void PitWalls(KitRoomPlan p);
        public abstract void Pillar(KitRoomPlan p, float x, float z, float bottom);
        public virtual void Lights(KitRoomPlan p, IEnumerable<Vector2> at)
        {
            if (Light == null) return;
            // 墓所の地面の松明は ZNetView を持つ（型紙に入れられない）ので、生成のあとに置く物として足す。燃料は切れない
            foreach (var v in at) { p.AddNet(Light, v.x, FloorTop, v.y, 0, 1f, fire: true); p.Solids.Add(new Vector3(v.x, v.y, 0.4f)); }
        }
        protected static Quaternion Side(int i) => Quaternion.Euler(0, i * 90, 0);

        /// <summary>辺の長さ [-L, L] を部品の長さ len・間隔 step で覆う中心の位置（最後は端へ寄せる）。</summary>
        protected static List<float> Run(float L, float len, float step)
        {
            var r = new List<float>();
            for (float a = -L + len / 2; ; a += step)
            {
                if (a + len / 2 >= L - 0.01f) { r.Add(L - len / 2); break; }
                r.Add(a);
            }
            return r;
        }
    }

    internal sealed class SunkenStyle : KitStyle
    {
        const string W = "SunkenKit_int_wall_4x4", W2 = "SunkenKit_int_wall_2x4", F = "SunkenKit_int_floor_4x4";
        public SunkenStyle()
        {
            Prefix = "sunkencrypt"; Theme = Room.Theme.SunkenCrypt; FloorTop = -2.5f; CeilUnder = 4.5f; RayHigh = 2.5f; WallInset = 1.6f; DoorHalf = 1f;
            Chest = "TreasureChest_sunkencrypt"; Pickable = "Pickable_SunkenCryptRandom"; Light = null;
            BossSpawner = "Spawner_Draugr_Elite"; MinionSpawner = "Spawner_Draugr"; ExtraSpawner = "Spawner_Blob"; LakeFish = "Fish5";
        }
        public override float Tile => 4f;
        public override void FloorTile(KitRoomPlan p, float x, float z, float top) => p.Add(F, x, top - 0.5f, z);
        public override void Walls(KitRoomPlan p, int S, int doorMask)
        {
            float h = S / 2f - 1f;   // 内側の面（S は 12・20・28）
            for (int i = 0; i < 4; i++)
            {
                var q = Side(i);
                bool door = (doorMask & (1 << i)) != 0;
                for (float a = 3f; a + 2f <= h + 0.01f; a += 4f)
                    foreach (float sg in new[] { -1f, 1f })
                        foreach (float y in new[] { -0.5f, 3.5f })
                            p.Add(W, q * new Vector3(sg * a, y, h + 0.5f), i * 90);
                if (door)
                {
                    p.Add(W2, q * new Vector3(0, 2.5f, h + 0.5f), i * 90);                                   // まぐさ
                    p.Doors.Add(new KitRoomPlan.Door { Pos = q * new Vector3(0, -2.5f, S / 2f), Yaw = i * 90 + 180f, Type = "" });
                }
                else foreach (float y in new[] { -0.5f, 3.5f }) p.Add(W2, q * new Vector3(0, y, h + 0.5f), i * 90);
            }
        }
        public override void Ceiling(KitRoomPlan p, int S)
        {
            for (float x = -S / 2f + 2; x < S / 2f; x += 4) for (float z = -S / 2f + 2; z < S / 2f; z += 4) p.Add(W, x, 5f, z, -90f, ceiling: true);
        }
        public override void PitWalls(KitRoomPlan p)
        {
            float y = p.FloorTop - 2.25f;   // 4.44m の板の上端を床へ揃える（窪みは 4m まで）
            for (int i = 0; i < 4; i++)
            {
                bool alongX = i % 2 == 0;   // 0・2 は ±z の辺（x 方向に並ぶ）
                float L = alongX ? p.PitHx : p.PitHz, d = alongX ? p.PitHz : p.PitHx;
                foreach (float a in Run(L, 4f, 4f)) p.Add(W, Side(i) * new Vector3(a, y, d + 0.5f), i * 90);
            }
        }
        public override void Pillar(KitRoomPlan p, float x, float z, float bottom)
        {
            for (float y = bottom + 2f; y < 4f; y += 4f)
            {
                p.Add(W2, x, y, z - 0.5f);
                p.Add(W2, x, y, z + 0.5f);
            }
            p.Solids.Add(new Vector3(x, z, 1.2f));
        }
    }

    internal sealed class ForestStyle : KitStyle
    {
        const string SW = "stonewall", F2 = "StoneKit_int_floor_2x2", SP = "StonePillar";
        const float WallH = 4.84f, WallLen = 6.19f, WallT = 1.74f;
        public ForestStyle()
        {
            Prefix = "forestcrypt"; Theme = Room.Theme.ForestCrypt; FloorTop = -1.5f; CeilUnder = 2.7f; RayHigh = 2.35f; WallInset = 2.9f; DoorHalf = 2f;
            Chest = "TreasureChest_forestcrypt"; Pickable = "Pickable_ForestCryptRandom"; Light = "CastleKit_groundtorch";
            BossSpawner = "Spawner_Skeleton_poison"; MinionSpawner = "Spawner_Skeleton"; ExtraSpawner = "Spawner_Ghost"; LakeFish = "Fish2";
        }
        public override float Tile => 2f;
        public override void FloorTile(KitRoomPlan p, float x, float z, float top) => p.Add(F2, x, top - 0.5f, z, 0, 90);
        public override void Walls(KitRoomPlan p, int S, int doorMask)
        {
            float c = S / 2f - WallT / 2f - 0.06f;   // 岩の板の中心（外の面が箱の縁）
            float L = S / 2f - 0.2f;
            int n = Mathf.Max(1, Mathf.CeilToInt((L - 2f - 0.5f) / 5f));
            float seg = (L - 2f) / n, sz = Mathf.Min(1f, (seg + 1.0f) / WallLen);   // 出口の縁 2m から角まで n 枚・少し重ねる
            for (int i = 0; i < 4; i++)
            {
                var q = Side(i);
                bool door = (doorMask & (1 << i)) != 0;
                for (int k = 0; k < n; k++)
                {
                    float a = 2f + seg * (k + 0.5f);
                    foreach (float sg in new[] { -1f, 1f }) p.Add(SW, q * new Vector3(sg * a, -1.86f, c), i * 90 + 90, new Vector3(1, 1, sz));
                }
                if (door)
                {
                    p.Add(SW, q * new Vector3(0, 2.0f, c), i * 90 + 90, new Vector3(1, 0.6f, 0.8f));   // まぐさ（出口は幅4・高さ3.5）
                    p.Doors.Add(new KitRoomPlan.Door { Pos = q * new Vector3(0, -1.5f, S / 2f), Yaw = i * 90 + 180f, Type = "" });
                }
                else p.Add(SW, q * new Vector3(0, -1.86f, c), i * 90 + 90, new Vector3(1, 1, 5f / WallLen));
            }
        }
        public override void Ceiling(KitRoomPlan p, int S)
        {
            // 寝かせた岩の板は端が根元（x 方向へ -4.84・z ±3.1・厚さ 1.74）。下の面を CeilUnder に
            float y = CeilUnder + WallT / 2f;
            var xs = new List<float>(); for (float x = -S / 2f + WallH; ; x += 4.5f) { if (x >= S / 2f) { xs.Add(S / 2f); break; } xs.Add(x); }
            foreach (float x in xs) foreach (float z in Run(S / 2f, WallLen, 5.5f)) p.Add(SW, x, y, z, 0, 0, 90, ceiling: true);
        }
        public override void PitWalls(KitRoomPlan p)
        {
            float bottom = p.PitTop - 0.3f, sy = (p.FloorTop - 0.1f - bottom) / WallH;
            for (int i = 0; i < 4; i++)
            {
                bool alongX = i % 2 == 0;
                float L = alongX ? p.PitHx : p.PitHz, d = alongX ? p.PitHz : p.PitHx;
                float dd = Mathf.Min(d + WallT / 2f, p.Size.x / 2f - WallT / 2f - 0.06f);   // 水路の端が部屋の壁に届くときは壁と同じ面に
                foreach (float a in Run(L, Mathf.Min(WallLen, 2 * L), 5f)) p.Add(SW, Side(i) * new Vector3(a, bottom, dd), i * 90 + 90, new Vector3(1, sy, Mathf.Min(1f, 2 * L / WallLen)));
            }
        }
        public override void Pillar(KitRoomPlan p, float x, float z, float bottom)
        {
            float H = CeilUnder + 0.3f - bottom; int n = Mathf.CeilToInt(H / 4.0f); float sy = H / (n * 4.12f);
            for (int k = 0; k < n; k++) p.Add(SP, x, bottom + k * 4.12f * sy, z, 0, k * 47, 0, new Vector3(1, sy, 1));
            p.Solids.Add(new Vector3(x, z, 1.3f));
        }
    }

    internal static class KitRooms
    {
        internal const string Tag = "[Everheim/キット部屋]";
        private static readonly FieldInfo LoaderF = AccessTools.Field(typeof(Runtime), "s_assetLoader");
        private static readonly PropertyInfo LoaderP = AccessTools.Property(typeof(Runtime), "Loader");
        private static readonly FieldInfo ByHashF = AccessTools.Field(typeof(DungeonDB), "m_roomByHash");
        internal const string ZLevel = "EH_kitlvl", ZFire = "EH_kitfire";

        internal static KitAssetLoader Loader;
        internal static readonly Dictionary<string, KitRoomPlan> Plans = new Dictionary<string, KitRoomPlan>();
        internal static readonly Dictionary<string, int> PlacedBy = new Dictionary<string, int>();
        internal static readonly List<(KitRoomPlan plan, Vector3 pos, Quaternion rot)> RestThisGen = new List<(KitRoomPlan, Vector3, Quaternion)>();
        private static GameObject _holder;
        internal static int Placed;

        // ---------- 設計図: 5種 × 2様式 ----------
        private static KitRoomPlan New(KitStyle st, string kind, int S, int doorMask)
        {
            var p = new KitRoomPlan { Name = $"EH_{st.Prefix}_kit_{kind}", Kind = kind, Theme = st.Theme, Size = new Vector3Int(S, 10, S), FloorTop = st.FloorTop, RayHigh = st.RayHigh, WallInset = st.WallInset, DoorHalf = st.DoorHalf };
            return p;
        }

        private static void Shell(KitStyle st, KitRoomPlan p, int doorMask)
        {
            int S = p.Size.x; float t = st.Tile;
            if (p.PitHx > 0) p.Size = new Vector3Int(S, 16, S);   // 窪みの底まで箱に入れる（箱は原点を中心に上下へ伸びる）
            for (float x = -S / 2f + t / 2; x < S / 2f; x += t) for (float z = -S / 2f + t / 2; z < S / 2f; z += t)
                    st.FloorTile(p, x, z, p.InPit(x, z) ? p.PitTop : p.FloorTop);
            st.Walls(p, S, doorMask);
            st.Ceiling(p, S);
            if (p.PitHx > 0) st.PitWalls(p);
        }

        private static void Water(KitRoomPlan p, float surface, float sx, float depth, float sz)
            => p.Add("WaterCube_sunkencrypt", 0, surface, 0, 0, 0, 0, new Vector3(sx, depth, sz));

        internal static IEnumerable<KitRoomPlan> AllPlans()
        {
            foreach (KitStyle st in new KitStyle[] { new SunkenStyle(), new ForestStyle() })
            {
                bool sk = st is SunkenStyle;
                float F = st.FloorTop;

                // 1. 層の主（大部屋・出口3つ・星の高い敵と取り巻き・箱2）
                {
                    int S = sk ? 28 : 24; var p = New(st, "LayerLord", S, 0b0111);
                    Shell(st, p, 0b0111);
                    float r = S / 4f;
                    foreach (float sx in new[] { -r, r }) foreach (float sz in new[] { -r, r }) st.Pillar(p, sx, sz, F);
                    st.Lights(p, new[] { new Vector2(-r + 2, -r + 2), new Vector2(r - 2, -r + 2), new Vector2(-r + 2, r - 2), new Vector2(r - 2, r - 2) });
                    p.AddNet(st.BossSpawner, 0, F, -2f, 0, 1f, level: 3);
                    p.AddNet(st.MinionSpawner, -r, F, 0, 90, 1f, level: 2);
                    p.AddNet(st.MinionSpawner, r, F, 0, -90, 1f, level: 2);
                    p.AddNet(st.MinionSpawner, 0, F, r, 180, 0.7f, level: 1);
                    p.AddNet(st.ExtraSpawner, 0, F, -r - 2, 0, 0.5f);
                    p.AddNet(st.Chest, 0, F, -(S / 2f - 2.5f), 0, 1f);
                    p.AddNet(st.Chest, -(S / 2f - 2.5f), F, -(S / 2f - 2.5f), 45, 0.5f);
                    if (sk) { p.AddNet("mudpile2", r + 3, F + 0.34f, -r - 3, 30, 0.8f); p.AddNet("mudpile2", -r - 3, F + 0.34f, r + 3, 200, 0.8f); }
                    else { p.AddNet("Pickable_SurtlingCoreStand", r + 2.5f, F, -r - 2.5f, 0, 0.8f); p.AddNet("Pickable_SurtlingCoreStand", -r - 2.5f, F, r + 2.5f, 180, 0.8f); }
                    yield return p;
                }
                // 2. 休憩（敵の湧き場所なし・屋根と火・出口2つ）
                {
                    int S = 12; var p = New(st, "Rest", S, 0b0101);
                    Shell(st, p, 0b0101);
                    st.Lights(p, new[] { new Vector2(-4, -4), new Vector2(4, 4) });
                    p.AddNet("fire_pit", 0, F, 0, 0, 1f, fire: true);
                    p.Solids.Add(new Vector3(0, 0, 1.2f));
                    p.AddNet(st.Pickable, 4f, F, -4f, 30, 0.5f);
                    yield return p;
                }
                // 3. 釣りの地底湖（中央 12×12 の湖・深さ約4m・まわりに幅3の岸・出口4つ・魚）
                {
                    int S = 20; var p = New(st, "FishingLake", S, 0b1111);
                    p.PitHx = p.PitHz = 6; p.PitTop = F - 4f;
                    Shell(st, p, 0b1111);
                    Water(p, F - 0.3f, 12, 4.0f, 12);
                    foreach (var (x, z) in new[] { (-2.5f, -2.5f), (2.5f, 0f), (-1f, 3f) }) p.AddNet(st.LakeFish, x, F - 2f, z, x * 30, 0.9f);
                    p.AddNet("Fish4_cave", 1f, F - 2.5f, -3f, 0, 0.25f);
                    p.Probes.Add(new KitRoomPlan.Probe { Pos = new Vector3(0, F - 1.5f, 0), What = "湖の中央" });
                    p.Probes.Add(new KitRoomPlan.Probe { Pos = new Vector3(8, F + 0.1f, 0), What = "岸" });
                    st.Lights(p, new[] { new Vector2(-8, -8), new Vector2(8, 8) });
                    p.AddNet(st.MinionSpawner, 8f, F, -8f, -135, 0.6f);
                    yield return p;
                }
                // 4. 景色の地底湖（中央 20×20 の深い湖・柱4本が水から立つ・岸は幅3・出口2つ）
                {
                    int S = 28; var p = New(st, "ScenicLake", S, 0b0101);
                    p.PitHx = p.PitHz = 10; p.PitTop = F - 4f;
                    Shell(st, p, 0b0101);
                    Water(p, F - 0.3f, 20, 4.0f, 20);
                    foreach (float sx in new[] { -5f, 5f }) foreach (float sz in new[] { -5f, 5f }) st.Pillar(p, sx, sz, p.PitTop);
                    st.Lights(p, new[] { new Vector2(-11.5f, -11.5f), new Vector2(11.5f, -11.5f), new Vector2(-11.5f, 11.5f), new Vector2(11.5f, 11.5f), new Vector2(-11.5f, 0), new Vector2(11.5f, 0) });
                    p.Probes.Add(new KitRoomPlan.Probe { Pos = new Vector3(0, F - 1.5f, 0), What = "湖の中央" });
                    p.AddNet(st.Pickable, 12f, F, 6f, 0, 0.5f);
                    p.AddNet(st.Pickable, -12f, F, -6f, 0, 0.5f);
                    yield return p;
                }
                // 5. 水に浸かった区域（部屋じゅう膝下の水・真ん中を横切る泳ぐ深さの水路・出口2つ）
                {
                    int S = 20; var p = New(st, "Flooded", S, 0b0101);
                    p.PitHx = S / 2f - 1f; p.PitHz = 2f; p.PitTop = F - 2.6f;
                    Shell(st, p, 0b0101);
                    Water(p, F + 0.7f, S - 2, 0.9f, S - 2);
                    Water(p, F + 0.7f, S - 2, 3.4f, 4.4f);
                    p.Probes.Add(new KitRoomPlan.Probe { Pos = new Vector3(5, F + 0.1f, 6), What = "浅い所" });
                    p.Probes.Add(new KitRoomPlan.Probe { Pos = new Vector3(0, F - 1.5f, 0), What = "水路" });
                    st.Lights(p, new[] { new Vector2(-7, -7), new Vector2(7, 7) });
                    p.AddNet(st.MinionSpawner, -5f, F, 6f, 180, 1f);
                    p.AddNet(st.MinionSpawner, 5f, F, -6f, 0, 1f);
                    p.AddNet(st.ExtraSpawner, 0, F, 6f, 0, 0.6f);
                    if (sk) { p.AddNet("mudpile2", -7f, F + 0.34f, -6f, 30, 0.7f); p.AddNet("mudpile2", 7f, F + 0.34f, 6f, 200, 0.7f); }
                    else p.AddNet(st.Pickable, 7f, F, 7f, 0, 0.6f);
                    yield return p;
                }
            }
        }

        private static string BaseName(string n)
        {
            int i = n.IndexOf(" (", StringComparison.Ordinal);
            if (i > 0) n = n.Substring(0, i);
            return n.Replace("(Clone)", "").Trim();
        }

        private static AssetID IdFor(string name)
        {
            using (var md5 = MD5.Create())
            {
                byte[] h = md5.ComputeHash(Encoding.UTF8.GetBytes("Everheim.KitRooms/" + name));
                return new AssetID(BitConverter.ToUInt32(h, 0), BitConverter.ToUInt32(h, 4), BitConverter.ToUInt32(h, 8), BitConverter.ToUInt32(h, 12) | 1u);
            }
        }

        internal static void InstallLoader()
        {
            if (LoaderF == null || LoaderP == null) { FirstN.Log("kit_refl", 1, $"{Tag} 資産の読み込み器が見つからない（ゲームの中身が変わった）"); return; }
            var cur = LoaderP.GetValue(null) as IAssetLoader;
            if (cur is KitAssetLoader k) { Loader = k; return; }
            Loader = new KitAssetLoader(cur);
            LoaderF.SetValue(null, Loader);
        }

        private static bool IsPart(string b) => b.Contains("Kit_") || b.StartsWith("WaterCube", StringComparison.Ordinal)
            || b.StartsWith("stonewall", StringComparison.Ordinal) || b.StartsWith("StonePillar", StringComparison.Ordinal) || b.StartsWith("dirtfloor", StringComparison.Ordinal);

        /// <summary>テーマが重なるバニラの部屋の子から部品を集める（部品名 → 最初に見つかった物）。</summary>
        private static Dictionary<string, GameObject> Harvest(Room.Theme theme, out int rooms)
        {
            var cat = new Dictionary<string, GameObject>();
            rooms = 0;
            foreach (DungeonDB.RoomData rd in DungeonDB.GetRooms())
            {
                if ((rd.m_theme & theme) == 0 || Loader.Assets.ContainsKey(rd.m_prefab.m_assetID)) continue;
                if (rd.m_prefab.Load() != LoadResult.Succeeded || rd.m_prefab.Asset == null) continue;
                rooms++;
                foreach (Transform t in rd.m_prefab.Asset.GetComponentsInChildren<Transform>(true))
                {
                    string b = BaseName(t.name);
                    if (cat.ContainsKey(b) || t.GetComponentInChildren<ZNetView>(true) != null || t.GetComponent<Room>() != null) continue;
                    if (IsPart(b)) cat[b] = t.gameObject;
                }
            }
            return cat;
        }

        internal static void Register()
        {
            if (KitRoomsConfig.Enabled == null || !KitRoomsConfig.Enabled.Value || DungeonDB.instance == null) return;
            try
            {
                InstallLoader();
                if (Loader == null) return;
                var cat = Harvest(Room.Theme.SunkenCrypt | Room.Theme.ForestCrypt, out int nRooms);
                FirstN.Log("kit_cat", 1, $"{Tag} 部品を {nRooms} 部屋から {cat.Count} 種集めた: " + string.Join(",", cat.Keys.OrderBy(x => x)));
                if (_holder == null) { _holder = new GameObject("EH_KitRoomTemplates"); _holder.transform.position = new Vector3(0, -3000f, 0); }   // 🔴 -10000 より上に（ゲームは「水なし」を -10000 で表すので、その下の水面は無いと読まれた）
                int i = 0;
                foreach (var plan in AllPlans())
                {
                    var root = Build(plan, cat, new Vector3(i++ * 60f, 0, 0), out string light);
                    if (KitRoomsConfig.SelfTest.Value) { SelfTest(plan, root); DumpPlan(plan, light); }
                }
            }
            catch (Exception e) { Plugin.Log?.LogError($"{Tag} 登録で例外: {e}"); }
        }

        private static GameObject Build(KitRoomPlan plan, Dictionary<string, GameObject> cat, Vector3 offset, out string light)
        {
            light = cat.ContainsKey("CastleKit_groundtorch") ? "CastleKit_groundtorch" : null;
            var old = _holder.transform.Find(plan.Name);
            if (old != null) UnityEngine.Object.DestroyImmediate(old.gameObject);
            var root = new GameObject(plan.Name);
            root.transform.SetParent(_holder.transform, false);
            root.transform.localPosition = offset;   // 型紙どうしが重ならないように（検査の光線が隣に当たらない）
            var room = root.AddComponent<Room>();
            room.m_size = plan.Size; room.m_theme = plan.Theme; room.m_weight = KitRoomsConfig.Weight.Value;
            int built = 0, missing = 0;
            var miss = new HashSet<string>();
            foreach (var pc in plan.Pieces)
            {
                string kit = pc.Kit == "?light" ? light : pc.Kit;
                if (kit == null || !cat.TryGetValue(kit, out var src)) { missing++; miss.Add(pc.Kit); continue; }
                var go = UnityEngine.Object.Instantiate(src, root.transform, false);
                go.name = kit;
                go.transform.localPosition = pc.Pos; go.transform.localRotation = Quaternion.Euler(pc.Euler); go.transform.localScale = pc.Scale;
                built++;
            }
            foreach (var d in plan.Doors)
            {
                var c = new GameObject("Connection");
                c.transform.SetParent(root.transform, false);
                c.transform.localPosition = d.Pos; c.transform.localRotation = Quaternion.Euler(0, d.Yaw, 0);
                var rc = c.AddComponent<RoomConnection>();
                rc.m_type = d.Type; rc.m_allowDoor = false;
            }
            AssetID id = IdFor(plan.Name);
            Loader.Assets[id] = root;
            Loader.Paths[id] = "Everheim/KitRooms/" + plan.Name + ".prefab";
            Plans[plan.Name] = plan;
            var rd = new DungeonDB.RoomData { m_prefab = new SoftReference<GameObject>(id), m_enabled = true, m_theme = plan.Theme };
            var list = DungeonDB.GetRooms();
            list.RemoveAll(r => r.m_prefab.m_assetID.Equals(id));
            list.Add(rd);
            if (ByHashF?.GetValue(DungeonDB.instance) is Dictionary<int, DungeonDB.RoomData> byHash) byHash[rd.Hash] = rd;
            Plugin.Log?.LogInfo($"{Tag} 登録: {plan.Name} 箱 {plan.Size} 部品 {built}（無い {missing}: {string.Join(",", miss)}）出口 {plan.Doors.Count} 中の物 {plan.Nets.Count} 明かり={light ?? "なし"} 重み={room.m_weight}");
            return root;
        }

        private static float WaterAt(Vector3 p, out float solid)
        {
            // GetWaterLevel は水の層の印を自分で作らない（浮く物が1つも起きていないサーバーでは空のまま探す）。GetLiquidLevel は作る
            float level = Floating.GetLiquidLevel(p, 1f, LiquidType.Water);
            solid = float.NaN;
            // 魚と同じ測り方（Fish.GetPointDepth: 水の中なら、その点から真下の固い物まで）
            if (ZoneSystem.instance != null) { if (ZoneSystem.instance.GetSolidHeight(p, out float hh, 0)) solid = hh; }
            else if (Physics.Raycast(p, Vector3.down, out var h, 30f, ~0, QueryTriggerInteraction.Ignore)) solid = h.point.y;
            return level > -9999f ? level : float.NaN;
        }

        private static string WaterVerdict(float depth)
            => float.IsNaN(depth) ? "水なし" : depth > 1.6f ? $"泳ぐ深さ（{depth:0.00}m>1.6）＝濡れる" : depth > 0.4f ? $"膝より深い（{depth:0.00}m）＝遅くなる・座ると濡れる・遅さ {Mathf.Clamp01(depth / 0.62f) * 100:0}%" : $"浅い（{depth:0.00}m）";

        // ---------- 合格の見方のうち、機械で見られるもの ----------
        private static void SelfTest(KitRoomPlan plan, GameObject root)
        {
            var r = new List<string>();
            int fail = 0;
            void Check(bool ok, string what) { r.Add((ok ? "OK " : "NG ") + what); if (!ok) fail++; }
            int S = plan.Size.x; float F = plan.FloorTop;

            var rd = DungeonDB.instance.GetRoom(root.name.GetStableHashCode());
            Check(rd != null && rd.m_prefab.name == plan.Name, $"ハッシュから引ける（名前 {rd?.m_prefab.name}）");
            if (rd != null)
            {
                var inst = SoftReferenceableAssets.SoftReferenceUtility.Instantiate(rd.m_prefab, new Vector3(0, -12000f, 0), Quaternion.identity, null);
                Check(inst != null && inst.activeInHierarchy && inst.GetComponent<Room>() != null, "SoftReference から実体化して有効");
                if (inst != null) UnityEngine.Object.DestroyImmediate(inst);
            }

            Physics.SyncTransforms();
            Vector3 o = root.transform.position;
            int floorBad = 0, floorN = 0; var fb = new List<string>();
            float lim = S / 2f - plan.WallInset;
            for (float x = -lim; x <= lim + 0.01f; x += 1.7f) for (float z = -lim; z <= lim + 0.01f; z += 1.7f)
                {
                    float? want = plan.ExpectFloor(x, z);
                    if (want == null) continue;
                    floorN++;
                    bool hit = Physics.Raycast(o + new Vector3(x, 3.5f, z), Vector3.down, out var h, 20f, ~0, QueryTriggerInteraction.Ignore);
                    if (!hit || Mathf.Abs(h.point.y - (o.y + want.Value)) > 0.2f) { floorBad++; if (fb.Count < 5) fb.Add($"({x:0.0},{z:0.0})={(hit ? h.point.y - o.y : -99):0.00}≠{want:0.0}"); }
                }
            Check(floorBad == 0, $"床が決めた高さで続く（{floorN} 点・外れ {floorBad} {string.Join(" ", fb)}）");
            bool ceil = Physics.Raycast(o + new Vector3(2.5f, F + 1.5f, 2.5f), Vector3.up, out var hc, 12f, ~0, QueryTriggerInteraction.Ignore);
            Check(ceil && hc.point.y - o.y < 5.6f, $"天井がある（床から {(ceil ? hc.point.y - o.y - F : -1):0.0}m）");
            int leak = 0; var leaks = new List<string>();
            var doorDeg = new HashSet<int>(plan.Doors.Select(d => Mathf.RoundToInt(Mathf.Repeat(d.Yaw + 180f, 360f))));
            foreach (float y in new[] { F + 1f, plan.RayHigh })
                for (int deg = 0; deg < 360; deg += 15)
                {
                    Vector3 dir = Quaternion.Euler(0, deg, 0) * Vector3.forward;
                    Vector3 from = o + new Vector3(0, y, 0) + dir * 1.5f;
                    bool door = doorDeg.Contains(deg) && y < F + 1.5f;
                    bool hit = Physics.Raycast(from, dir, out var hw, S, ~0, QueryTriggerInteraction.Ignore);
                    if (door) { if (hit && (hw.point - o).magnitude < S / 2f - 0.3f) { leak++; leaks.Add($"出口{deg}が塞がる"); } }
                    else if (!hit && !(y < F + 3f && ThroughDoor(plan, dir))) { leak++; leaks.Add($"{deg}°/{y - F:0.0}"); }
                }
            Check(leak == 0, $"壁に穴が無く出口は抜ける（外れ {leak}: {string.Join(" ", leaks.Take(8))}）");

            var b = new Bounds(o, Vector3.zero); bool first = true;
            foreach (var rend in root.GetComponentsInChildren<Renderer>()) { if (first) { b = rend.bounds; first = false; } else b.Encapsulate(rend.bounds); }
            Vector3 ext = b.extents, half = (Vector3)plan.Size * 0.5f, cen = b.center - o;
            Check(Mathf.Abs(cen.x) + ext.x <= half.x + 0.6f && Mathf.Abs(cen.z) + ext.z <= half.z + 0.6f && Mathf.Abs(cen.y) + ext.y <= half.y + 1.1f,
                $"見た目が箱に収まる（x {cen.x - ext.x:0.0}〜{cen.x + ext.x:0.0}・y {cen.y - ext.y:0.0}〜{cen.y + ext.y:0.0}・z {cen.z - ext.z:0.0}〜{cen.z + ext.z:0.0} 箱 ±{half.x}/±{half.y}/±{half.z}）");
            int badDoor = 0;
            foreach (var c in root.GetComponentsInChildren<RoomConnection>())
            {
                Vector3 lp = c.transform.localPosition; Vector3 f = c.transform.localRotation * Vector3.forward;
                bool edge = Mathf.Abs(Mathf.Max(Mathf.Abs(lp.x), Mathf.Abs(lp.z)) - half.x) < 0.01f;
                bool inward = Vector3.Dot(new Vector3(lp.x, 0, lp.z).normalized, f) < -0.99f;
                if (!edge || !inward || c.transform.parent != root.transform || Mathf.Abs(lp.y - F) > 0.01f) badDoor++;
            }
            Check(badDoor == 0 && plan.Doors.Count >= 2, $"出口 {plan.Doors.Count} が箱の縁・内向き・床の高さ（外れ {badDoor}）");

            Check(root.GetComponentsInChildren<ZNetView>(true).Length == 0, "型紙に ZNetView が無い");
            var noPrefab = plan.Nets.Select(n => n.Prefab).Distinct().Where(n => ZNetScene.instance == null || ZNetScene.instance.GetPrefab(n) == null).ToList();
            Check(noPrefab.Count == 0, $"中に置く prefab がある（無い: {string.Join(",", noPrefab)}）");

            // 部屋の種類ごと
            if (plan.Kind == "Rest")
            {
                var sp = plan.Nets.Count(n => ZNetScene.instance?.GetPrefab(n.Prefab)?.GetComponent<CreatureSpawner>() != null);
                Check(sp == 0 && plan.Nets.Any(n => n.Fire), $"休憩: 湧き場所 {sp}・火 {plan.Nets.Count(n => n.Fire)}");
            }
            if (plan.Kind == "LayerLord")
            {
                var boss = plan.Nets.Where(n => n.Level >= 3).Select(n => $"{n.Prefab} Lv{n.Level}").ToList();
                Check(boss.Count > 0 && plan.Doors.Count >= 2, $"層の主: {string.Join(",", boss)}・取り巻き {plan.Nets.Count(n => n.Level > 0 && n.Level < 3)}");
            }
            foreach (var wv in root.GetComponentsInChildren<WaterVolume>(true))
            {
                var col = wv.GetComponent<Collider>();
                r.Add($"水の塊 {wv.name} 層 {LayerMask.LayerToName(wv.gameObject.layer)} 有効 {wv.isActiveAndEnabled} 当たり {(col ? col.GetType().Name + " " + col.enabled + " trigger " + col.isTrigger + " 範囲 " + (col.bounds.min - o).ToString("F1") + "〜" + (col.bounds.max - o).ToString("F1") : "無い")} 光線が引き金に当たる {Physics.queriesHitTriggers}");
            }
            foreach (var pr in plan.Probes)
            {
                float lv = WaterAt(o + pr.Pos, out float solid);
                float depth = lv - solid;
                r.Add($"水 {pr.What}: 水面 {lv - o.y:0.00} 床 {solid - o.y:0.00} → {WaterVerdict(depth)}");
                if (pr.What == "湖の中央") Check(depth > 1.6f, $"湖は泳ぐ深さ（{depth:0.00}m）");
                if (pr.What == "浅い所") Check(depth > 0.4f && depth < 1.6f, $"浅い所は膝〜泳がない深さ（{depth:0.00}m）");
                if (pr.What == "水路") Check(depth > 1.6f, $"水路は泳ぐ深さ（{depth:0.00}m）");
            }
            foreach (var n in plan.Nets.Where(n => n.Prefab.StartsWith("Fish", StringComparison.Ordinal)))
            {
                float lv = WaterAt(o + n.Pos, out float solid);
                Check(lv - solid >= 1.2f && lv > o.y + n.Pos.y, $"魚 {n.Prefab} の所の深さ {lv - solid:0.00}m（魚は 1.2m 以上で泳ぐ）・水の中");
            }
            Plugin.Log?.LogInfo($"{Tag} 検査 {plan.Name}: {(fail == 0 ? "PASS" : "FAIL " + fail)}\n  " + string.Join("\n  ", r));
        }

        /// <summary>中央から dir へ出た光線が、箱の縁で出口の幅の中を通るか（小さい部屋では出口が斜めからも見える）。</summary>
        private static bool ThroughDoor(KitRoomPlan plan, Vector3 dir)
        {
            float h = plan.Size.x / 2f, t = h / Mathf.Max(Mathf.Abs(dir.x), Mathf.Abs(dir.z));
            Vector3 e = dir * t;
            foreach (var d in plan.Doors)
            {
                Vector3 n = new Vector3(d.Pos.x, 0, d.Pos.z).normalized;
                if (Vector3.Dot(e.normalized, n) <= 0.5f) continue;
                Vector3 lat = e - n * Vector3.Dot(e, n);
                if (Mathf.Abs(Vector3.Dot(e, n) - h) < 0.05f && lat.magnitude < plan.DoorHalf + 0.3f) return true;
            }
            return false;
        }

        private static void DumpPlan(KitRoomPlan plan, string light)
        {
            try
            {
                string dir = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "Everheim", "kit_plans");
                System.IO.Directory.CreateDirectory(dir);
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                string V(Vector3 v) => string.Format(ci, "[{0:0.###},{1:0.###},{2:0.###}]", v.x, v.y, v.z);
                var sb = new StringBuilder();
                sb.Append("{\"name\":\"").Append(plan.Name).Append("\",\"theme\":\"").Append(plan.Theme).Append("\",\"size\":").Append(V(plan.Size)).Append(",\"pieces\":[");
                sb.Append(string.Join(",", plan.Pieces.Where(p => p.Kit != "?light" || light != null).Select(p =>
                    $"{{\"kit\":\"{(p.Kit == "?light" ? light : p.Kit)}\",\"pos\":{V(p.Pos)},\"euler\":{V(p.Euler)},\"scale\":{V(p.Scale)}{(p.Ceiling ? ",\"ceiling\":true" : "")}}}")));
                sb.Append("],\"doors\":[").Append(string.Join(",", plan.Doors.Select(d => $"{{\"pos\":{V(d.Pos)},\"yaw\":{d.Yaw.ToString(ci)}}}")));
                sb.Append("],\"nets\":[").Append(string.Join(",", plan.Nets.Select(n => $"{{\"prefab\":\"{n.Prefab}\",\"pos\":{V(n.Pos)}}}"))).Append("]}");
                System.IO.File.WriteAllText(System.IO.Path.Combine(dir, plan.Name + ".json"), sb.ToString());
            }
            catch (Exception e) { FirstN.Log("kit_dump", 1, $"{Tag} 設計図を書けない: {e.Message}"); }
        }

        /// <summary>生成（Full）で部屋を置いたあと、ZNetView を持つ物を置く（位置で決まる種で抽選・バニラの部屋と同じ式）。</summary>
        internal static void AfterPlace(DungeonDB.RoomData roomData, Vector3 pos, Quaternion rot, ZoneSystem.SpawnMode mode)
        {
            if (Loader == null || roomData == null || !Loader.Assets.ContainsKey(roomData.m_prefab.m_assetID)) return;
            if (!Plans.TryGetValue(roomData.m_prefab.name, out var plan)) return;
            if (mode != ZoneSystem.SpawnMode.Full) { FirstN.Log("kit_client", 3, $"{Tag} 並べ直し（{mode}）{plan.Name} @ {pos}"); return; }
            Placed++;
            PlacedBy[plan.Name] = PlacedBy.TryGetValue(plan.Name, out int c) ? c + 1 : 1;
            var st = UnityEngine.Random.state;
            UnityEngine.Random.InitState((int)pos.x * 4271 + (int)pos.y * 9187 + (int)pos.z * 2134 + 77);
            int n = 0; var lv = new List<string>();
            foreach (var net in plan.Nets)
            {
                if (UnityEngine.Random.value > net.Chance) continue;
                var pf = ZNetScene.instance?.GetPrefab(net.Prefab);
                if (pf == null) continue;
                var go = UnityEngine.Object.Instantiate(pf, pos + rot * net.Pos, rot * Quaternion.Euler(0, net.Yaw, 0));
                var zdo = go.GetComponent<ZNetView>()?.GetZDO();
                if (go.GetComponent<WearNTear>() != null) zdo?.Set(ZDOVars.s_preSnow, true);
                if (net.Level > 0 && go.GetComponent<CreatureSpawner>() is CreatureSpawner cs)
                {
                    cs.m_minLevel = cs.m_maxLevel = net.Level;
                    zdo?.Set(ZLevel, net.Level);
                    lv.Add($"{net.Prefab}=Lv{net.Level}");
                }
                if (net.Fire && go.GetComponent<Fireplace>() is Fireplace fp)
                {
                    fp.m_infiniteFuel = true;
                    zdo?.Set(ZDOVars.s_fuel, fp.m_maxFuel);
                    zdo?.Set(ZFire, 1);
                    foreach (var ea in go.GetComponentsInChildren<EffectArea>(true))
                        FirstN.Log("kit_fire_area", 4, $"{Tag} 火 {net.Prefab} の範囲: {ea.m_type} 半径 {(ea.GetComponent<SphereCollider>()?.radius ?? -1) * ea.transform.lossyScale.x:0.0}m 有効 {ea.gameObject.activeInHierarchy}");
                }
                n++;
            }
            UnityEngine.Random.state = st;
            if (plan.Kind == "Rest") RestThisGen.Add((plan, pos, rot));
            string water = "";
            if (plan.Probes.Count > 0 && PlacedBy[plan.Name] <= 2)
            {
                Physics.SyncTransforms();
                water = " 水: " + string.Join(" / ", plan.Probes.Select(pr => { float l = WaterAt(pos + rot * pr.Pos, out float s); return $"{pr.What} {WaterVerdict(l - s)}"; }));
            }
            Plugin.Log?.LogInfo($"{Tag} 置いた {plan.Name} @ {pos:F0} 向き {rot.eulerAngles.y:0} 中の物 {n}/{plan.Nets.Count}{(lv.Count > 0 ? " 星: " + string.Join(",", lv) : "")}（この部屋 {PlacedBy[plan.Name]} 回目・累計 {Placed}）{water}");
        }

        /// <summary>ダンジョン1つを作り終えたら、休憩の部屋の中に湧き場所が無いことと、火の拠点の範囲が部屋を覆うことを数える。</summary>
        internal static void AfterGenerate(DungeonGenerator gen)
        {
            if (RestThisGen.Count == 0) return;
            Physics.SyncTransforms();
            var spawners = UnityEngine.Object.FindObjectsByType<CreatureSpawner>(FindObjectsSortMode.None);
            foreach (var (plan, pos, rot) in RestThisGen)
            {
                Vector3 half = (Vector3)plan.Size * 0.5f;
                int inside = 0, nearBlocked = 0;
                foreach (var s in spawners)
                {
                    Vector3 l = Quaternion.Inverse(rot) * (s.transform.position - pos);
                    if (Mathf.Abs(l.x) < half.x && Mathf.Abs(l.z) < half.z && Mathf.Abs(l.y) < half.y) inside++;
                    else if ((s.transform.position - pos).magnitude < 25f && EffectArea.IsPointInsideArea(s.transform.position, EffectArea.Type.PlayerBase) != null) nearBlocked++;
                }
                int corners = 0;
                foreach (float sx in new[] { -1f, 1f }) foreach (float sz in new[] { -1f, 1f })
                        if (EffectArea.IsPointInsideArea(pos + rot * new Vector3(sx * (half.x - 1.5f), plan.FloorTop + 0.5f, sz * (half.z - 1.5f)), EffectArea.Type.PlayerBase) != null) corners++;
                bool heat = EffectArea.IsPointInsideArea(pos + rot * new Vector3(1.5f, plan.FloorTop + 0.5f, 1.5f), EffectArea.Type.Heat) != null;
                Plugin.Log?.LogInfo($"{Tag} 休憩の部屋 {plan.Name} @ {pos:F0}: 部屋の中の湧き場所 {inside}（0 で合格）・火の拠点の範囲が部屋の四隅 {corners}/4 を覆う・火の暖かさ {(heat ? "あり" : "なし")}・隣の湧き場所で拠点の範囲に入り止まる物 {nearBlocked}");
            }
            RestThisGen.Clear();
        }
    }

    [HarmonyPatch(typeof(DungeonDB), "Start")]
    internal static class KitRooms_DungeonDBStart
    {
        private static void Postfix() => KitRooms.Register();
    }

    [HarmonyPatch(typeof(DungeonGenerator), "PlaceRoom",
        new[] { typeof(DungeonDB.RoomData), typeof(Vector3), typeof(Quaternion), typeof(RoomConnection), typeof(ZoneSystem.SpawnMode) })]
    internal static class KitRooms_PlaceRoom
    {
        private static void Postfix(DungeonDB.RoomData roomData, Vector3 pos, Quaternion rot, ZoneSystem.SpawnMode mode)
        {
            try { KitRooms.AfterPlace(roomData, pos, rot, mode); }
            catch (Exception e) { FirstN.Log("kit_place_ex", 3, $"{KitRooms.Tag} 置くときに例外: {e}"); }
        }
    }

    [HarmonyPatch(typeof(DungeonGenerator), nameof(DungeonGenerator.Generate), new[] { typeof(ZoneSystem.SpawnMode) })]
    internal static class KitRooms_Generate
    {
        private static void Prefix() => KitRooms.RestThisGen.Clear();
        private static void Postfix(DungeonGenerator __instance)
        {
            try { KitRooms.AfterGenerate(__instance); }
            catch (Exception e) { FirstN.Log("kit_gen_ex", 3, $"{KitRooms.Tag} 作り終えの検査で例外: {e}"); }
        }
    }

    /// <summary>保存から読み直した湧き場所・火にも、置いたときの星と燃料切れなしを戻す（欄は prefab の既定に戻るため）。</summary>
    [HarmonyPatch(typeof(CreatureSpawner), "Awake")]
    internal static class KitRooms_SpawnerAwake
    {
        private static void Postfix(CreatureSpawner __instance)
        {
            var z = __instance.GetComponent<ZNetView>()?.GetZDO();
            int lv = z?.GetInt(KitRooms.ZLevel) ?? 0;
            if (lv > 0) __instance.m_minLevel = __instance.m_maxLevel = lv;
        }
    }

    [HarmonyPatch(typeof(Fireplace), "Awake")]
    internal static class KitRooms_FireAwake
    {
        private static void Postfix(Fireplace __instance)
        {
            var z = __instance.GetComponent<ZNetView>()?.GetZDO();
            if (z != null && z.GetInt(KitRooms.ZFire) == 1) __instance.m_infiniteFuel = true;
        }
    }

    /// <summary>
    /// Jotunn の AssetManager.IsReady は Runtime.s_assetLoader を AssetBundleLoader へ決めつけて変換する（Jotunn.dll を逆コンパイル）。
    /// KitRooms が読み込み器を KitAssetLoader で包むと、そこで InvalidCastException が出て、EpicLoot のアイテムの説明（スクロールバー）→
    /// InventoryGui.Update が毎フレーム落ち、作業台の作成が「作成中」のまま止まった（2026-11-24 作者「木の杖作れないし、ログすごいことになってるよ。」）。
    /// 包んだ中身（元の読み込み器）で答える。Jotunn が居なければ当てない。
    /// </summary>
    [HarmonyPatch]
    internal static class KitRooms_JotunnIsReady
    {
        private static MethodBase _target;
        private static readonly FieldInfo LoaderField = AccessTools.Field(typeof(Runtime), "s_assetLoader");

        private static bool Prepare()
        {
            Type t = AccessTools.TypeByName("Jotunn.Managers.AssetManager");
            _target = t != null ? AccessTools.Method(t, "IsReady", Type.EmptyTypes) : null;
            return _target != null;
        }

        private static MethodBase TargetMethod() => _target;

        private static bool Prefix(ref bool __result)
        {
            try
            {
                if (!(LoaderField?.GetValue(null) is KitAssetLoader k)) return true;   // 包んでいなければ Jotunn のまま
                object inner = k.Inner;
                PropertyInfo init = inner != null ? AccessTools.Property(inner.GetType(), "Initialized") : null;
                __result = init != null && init.GetValue(inner) is bool b && b;
                return false;
            }
            catch (Exception e)
            {
                FirstN.Log("kit_jotunn", 3, $"{KitRooms.Tag} Jotunn の IsReady の手当てで落ちた: {e.Message}");
                return true;
            }
        }
    }
}
