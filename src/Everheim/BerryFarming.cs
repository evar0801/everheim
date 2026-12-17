using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// **ブルーベリーとラズベリーを、バニラ式の地面栽培にする**（作者の決裁 [V-070]→[V-082]）。
    ///
    /// SeedBed（mod）は 1.0 で `TypeLoadException` を出して壊れており、しかも製作コストが
    /// `YmirRemains:5, BronzeNails:8`（商人＋青銅時代）で黒い森の導線に間に合わなかった。
    /// ⇒ **捨てて、耕作鍬にニンジンと同じ形で苗を足す。**
    ///
    /// 仕組み（IL で確認・`refs/dumps/assembly_valheim_1.0.txt`）:
    ///   バニラの苗 `sapling_carrot` は `Plant` ＋ `Piece` を持つ。
    ///     Plant::m_grownPrefabs  GameObject[]   ← 育つと何になるか
    ///     Plant::m_growTime / m_growTimeMax     ← 秒
    ///     Plant::m_biome                        ← 育つバイオーム（フラグ）
    ///     Plant::m_needCultivatedGround         ← 耕した地面が要るか
    ///     Piece::m_resources  Requirement[]     ← 材料（Requirement::m_resItem ItemDrop / m_amount）
    ///     Piece::m_icon / m_name
    ///   耕作鍬 `Cultivator` の `m_shared.m_buildPieces`（PieceTable）の `m_pieces` に足すと一覧に出る。
    ///
    /// やること: `sapling_carrot` を複製 → 育つ先を `BlueberryBush` / `RaspberryBush` に →
    ///           材料をベリー1個に → ZNetScene と耕作鍬の一覧に登録。
    ///
    /// 🔴 育った茂みはバニラの `Pickable` そのものなので、収穫後はバニラの周期で実が戻る。
    /// 🔴 新しいアセットは1つも使っていない（苗の見た目はニンジンの苗のまま）。
    /// </summary>
    internal static class BerryFarmingConfig
    {
        public const string Section = "55_Berries";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> BlueberryGrowTime;
        public static ConfigEntry<float> BlueberryGrowTimeMax;
        public static ConfigEntry<float> RaspberryGrowTime;
        public static ConfigEntry<float> RaspberryGrowTimeMax;
        public static ConfigEntry<int> Cost;
        public static ConfigEntry<float> GrowRadius;
        public static ConfigEntry<bool> AnyBiome;
        public static ConfigEntry<float> FarmRespawnMinutes;
        public static ConfigEntry<bool> MoreCrops;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "ブルーベリーとラズベリーを耕作鍬で植えられるようにする（バニラのニンジンと同じ形）。\n" +
                "🔴 SeedBed（mod）の代わり。SeedBed は 1.0 で壊れており、製作にも青銅が要った。");

            BlueberryGrowTime = config.Bind(
                Section, "BlueberryGrowTime", 5000f,
                new ConfigDescription("ブルーベリーの苗が育つ秒数（下限）。ニンジンは 4000。", new AcceptableValueRange<float>(60f, 40000f)));
            BlueberryGrowTimeMax = config.Bind(
                Section, "BlueberryGrowTimeMax", 6500f,
                new ConfigDescription("同・上限。", new AcceptableValueRange<float>(60f, 40000f)));

            RaspberryGrowTime = config.Bind(
                Section, "RaspberryGrowTime", 4000f,
                new ConfigDescription("ラズベリーの苗が育つ秒数（下限）。", new AcceptableValueRange<float>(60f, 40000f)));
            RaspberryGrowTimeMax = config.Bind(
                Section, "RaspberryGrowTimeMax", 5500f,
                new ConfigDescription("同・上限。", new AcceptableValueRange<float>(60f, 40000f)));

            Cost = config.Bind(
                Section, "Cost", 1,
                new ConfigDescription("苗1本に要るベリーの個数。", new AcceptableValueRange<int>(1, 20)));

            GrowRadius = config.Bind(
                Section, "GrowRadius", 1.0f,
                new ConfigDescription("苗どうしの必要間隔 m。ニンジンは 0.5。茂みは大きいので広めに。", new AcceptableValueRange<float>(0.25f, 4f)));

            AnyBiome = config.Bind(
                Section, "AnyBiome", false,
                "true にすると、どのバイオームでも育つ。\n" +
                "既定 false: 草原と黒い森で育つ（ニンジンと同じ範囲）。");

            ServerConfig.Register("berryOn", () => Enabled.Value ? "1" : "0");
            FarmRespawnMinutes = config.Bind(
                Section, "FarmRespawnMinutes", 90f,
                new ConfigDescription(
                    "植えた茂み（耕した地面に立つ茂み）の実が戻るまでの分（ゲームの時間・1日＝30分）。0 でバニラのまま。\n" +
                    "バニラの茂みは 300 分（約10日）で1個しか戻らず、植えても「一回育ったらもう実らない」に見えた（2026-11-21 友人の報告）。\n" +
                    "野生の茂み（耕していない地面）はバニラの 300 分のまま。",
                    new AcceptableValueRange<float>(0f, 300f)));

            // 2026-12-05 友人「キノコ,クラウドベリー栽培できない」（作者は友人の案を「推奨の順に全部直す」を選んだ・キュー fb1205 の J-9）
            MoreCrops = config.Bind(
                Section, "MoreCrops", true,
                "true にすると、キノコ（赤・黄・青）・クラウドベリー・リンゴンベリーも耕作鍬で植えられる。" +
                "キノコはニンジンの苗、クラウドベリーとリンゴンベリーは大麦の苗と同じ場所・同じ育つ時間（バニラの苗から写す）。");
            ServerConfig.Register("farmMore", () => MoreCrops.Value ? "1" : "0");

            ServerConfig.Register("berryResp", () => ServerConfig.Num(FarmRespawnMinutes.Value));
            ServerConfig.Register("berryBgt", () => ServerConfig.Num(BlueberryGrowTime.Value));
            ServerConfig.Register("berryBgtx", () => ServerConfig.Num(BlueberryGrowTimeMax.Value));
            ServerConfig.Register("berryRgt", () => ServerConfig.Num(RaspberryGrowTime.Value));
            ServerConfig.Register("berryRgtx", () => ServerConfig.Num(RaspberryGrowTimeMax.Value));
            ServerConfig.Register("berryCost", () => ServerConfig.Num(Cost.Value));
            ServerConfig.Register("berryRad", () => ServerConfig.Num(GrowRadius.Value));
            ServerConfig.Register("berryAny", () => AnyBiome.Value ? "1" : "0");
        }
    }

    /// <summary>
    /// 足す作物の表と判断（Unity の物に触らない・ロジックテスト tools/offline_check/PatchAll/Checks/FarmCropCheck.cs）。2026-12-05。
    /// </summary>
    internal static class FarmRules
    {
        internal const int LikeBerry = 0, LikeCarrot = 1, LikeBarley = 2;

        internal struct Crop
        {
            public string Sapling, Shown, Grown, Item;
            public int Kind;
            public Crop(string sapling, string shown, string grown, string item, int kind) { Sapling = sapling; Shown = shown; Grown = grown; Item = item; Kind = kind; }
        }

        /// <summary>MoreCrops で足す苗。育った姿はバニラの摘める物（Pickable）そのもの。</summary>
        internal static readonly Crop[] More =
        {
            new Crop("Everheim_sapling_mushroom", "キノコの苗", "Pickable_Mushroom", "Mushroom", LikeCarrot),
            new Crop("Everheim_sapling_mushroom_yellow", "黄色いキノコの苗", "Pickable_Mushroom_yellow", "MushroomYellow", LikeCarrot),
            new Crop("Everheim_sapling_mushroom_blue", "青いキノコの苗", "Pickable_Mushroom_blue", "MushroomBlue", LikeCarrot),
            new Crop("Everheim_sapling_cloudberry", "クラウドベリーの苗", "CloudberryBush", "Cloudberry", LikeBarley),
            // 2026-12-11 友人「リンゴンベリーが植えられない（キノコみたいに）」。極北の実。クラウドベリーと同じく大麦の苗の場所・育つ時間
            new Crop("Everheim_sapling_lingonberry", "リンゴンベリーの苗", "LingonberryBush", "Lingonberry", LikeBarley),
        };

        /// <summary>育つ場所。any なら全部。ニンジンと同じ作物はニンジンの苗の場所、大麦と同じ作物は大麦の苗の場所、ベリーは草原と黒い森（前からの値）。</summary>
        internal static Heightmap.Biome BiomeFor(int kind, bool any, Heightmap.Biome carrot, Heightmap.Biome barley)
        {
            if (any) return (Heightmap.Biome)~0;
            if (kind == LikeCarrot) return carrot;
            if (kind == LikeBarley) return barley;
            return Heightmap.Biome.Meadows | Heightmap.Biome.BlackForest;
        }

        /// <summary>植えた（耕した地面に立つ）ときに実を早く戻す摘める物か。</summary>
        internal static bool IsFarmPickable(string prefabName)
        {
            if (prefabName == "RaspberryBush" || prefabName == "BlueberryBush") return true;
            foreach (Crop c in More) if (c.Grown == prefabName) return true;
            return false;
        }
    }

    internal static class BerryFarming
    {
        private static readonly AccessTools.FieldRef<ZNetScene, Dictionary<int, GameObject>> NamedRef =
            AccessTools.FieldRefAccess<ZNetScene, Dictionary<int, GameObject>>("m_namedPrefabs");

        public static GameObject Find(ZNetScene s, string name)
        {
            for (int i = 0; i < s.m_prefabs.Count; i++)
            {
                GameObject go = s.m_prefabs[i];
                if (go != null && go.name == name) return go;
            }
            return null;
        }

        // 🔴 耕作鍬の PieceTable はアセットなので、ワールドを抜けて入り直しても前回足した苗が残っている
        //    （ZNetScene は読み込みごとに作り直されるので、こちらの登録だけが消える）。
        public static GameObject InTable(PieceTable table, string name)
        {
            for (int i = 0; i < table.m_pieces.Count; i++)
            {
                GameObject go = table.m_pieces[i];
                if (go != null && go.name == name) return go;
            }
            return null;
        }

        public static void Apply(ZNetScene scene)
        {
            if (BerryFarmingConfig.Enabled == null) return;
            if (scene == null || scene.m_prefabs == null) return;
            if (ServerConfig.GetInt("berryOn", BerryFarmingConfig.Enabled.Value ? 1 : 0) != 1)
            {
                // 切ったワールドでは、前のワールドで足した苗を建築メニューから外す（置けても他の人の ZNetScene に無い）
                GameObject c = Find(scene, "Cultivator");
                ItemDrop cd = c != null ? c.GetComponent<ItemDrop>() : null;
                PieceTable t = cd != null && cd.m_itemData != null && cd.m_itemData.m_shared != null
                    ? cd.m_itemData.m_shared.m_buildPieces : null;
                if (t != null && t.m_pieces != null)
                    t.m_pieces.RemoveAll(go => go != null && go.name.StartsWith("Everheim_sapling_", StringComparison.Ordinal));
                return;
            }

            GameObject template = Find(scene, "sapling_carrot");
            GameObject cultivator = Find(scene, "Cultivator");
            if (template == null || cultivator == null)
            {
                Plugin.Log.LogWarning(
                    $"[Everheim] 55_Berries: 土台が無い（sapling_carrot={(template != null)} Cultivator={(cultivator != null)}）。");
                return;
            }

            ItemDrop cult = cultivator.GetComponent<ItemDrop>();
            PieceTable table = cult != null && cult.m_itemData != null && cult.m_itemData.m_shared != null
                ? cult.m_itemData.m_shared.m_buildPieces : null;
            if (table == null || table.m_pieces == null)
            {
                Plugin.Log.LogWarning("[Everheim] 55_Berries: 耕作鍬の PieceTable が取れない。");
                return;
            }

            bool any = ServerConfig.GetInt("berryAny", BerryFarmingConfig.AnyBiome.Value ? 1 : 0) == 1;
            Heightmap.Biome biome = any
                ? (Heightmap.Biome)~0
                : (Heightmap.Biome.Meadows | Heightmap.Biome.BlackForest);
            int cost = ServerConfig.GetInt("berryCost", BerryFarmingConfig.Cost.Value);
            float radius = ServerConfig.GetFloat("berryRad", BerryFarmingConfig.GrowRadius.Value);

            int made = 0;
            made += Make(scene, table, template, "Everheim_sapling_blueberry", "ブルーベリーの苗",
                         "BlueberryBush", "Blueberries", biome, cost, radius,
                         ServerConfig.GetFloat("berryBgt", BerryFarmingConfig.BlueberryGrowTime.Value),
                         ServerConfig.GetFloat("berryBgtx", BerryFarmingConfig.BlueberryGrowTimeMax.Value)) ? 1 : 0;
            made += Make(scene, table, template, "Everheim_sapling_raspberry", "ラズベリーの苗",
                         "RaspberryBush", "Raspberry", biome, cost, radius,
                         ServerConfig.GetFloat("berryRgt", BerryFarmingConfig.RaspberryGrowTime.Value),
                         ServerConfig.GetFloat("berryRgtx", BerryFarmingConfig.RaspberryGrowTimeMax.Value)) ? 1 : 0;

            Plugin.Log.LogInfo(
                $"[Everheim] ベリーの苗を {made} 種類、耕作鍬に足した（材料 ベリー{cost}個 / 間隔 {ServerConfig.Num(radius)}m / " +
                $"{(any ? "全バイオーム" : "草原+黒い森")}）。");

            // キノコとクラウドベリー（2026-12-05）。場所と育つ時間はバニラの苗（ニンジン・大麦）から写す
            if (ServerConfig.GetInt("farmMore", BerryFarmingConfig.MoreCrops != null && BerryFarmingConfig.MoreCrops.Value ? 1 : 0) == 1)
            {
                Plant carrot = template.GetComponent<Plant>();
                GameObject barleyGo = Find(scene, "sapling_barley");
                Plant barley = barleyGo != null ? barleyGo.GetComponent<Plant>() : null;
                Heightmap.Biome cb = carrot != null ? carrot.m_biome : (Heightmap.Biome.Meadows | Heightmap.Biome.BlackForest);
                Heightmap.Biome bb = barley != null ? barley.m_biome : Heightmap.Biome.Plains;
                int more = 0;
                foreach (FarmRules.Crop c in FarmRules.More)
                {
                    Plant like = c.Kind == FarmRules.LikeBarley && barley != null ? barley : carrot;
                    float g = like != null ? like.m_growTime : 4000f, gx = like != null ? like.m_growTimeMax : 5000f;
                    float rad = c.Kind == FarmRules.LikeBarley ? radius : (like != null ? like.m_growRadius : 0.5f);
                    more += Make(scene, table, template, c.Sapling, c.Shown, c.Grown, c.Item,
                                 FarmRules.BiomeFor(c.Kind, any, cb, bb), cost, rad, g, gx) ? 1 : 0;
                }
                Plugin.Log.LogInfo($"[Everheim] FARM_MORE キノコとクラウドベリーの苗を {more}/{FarmRules.More.Length} 種類、耕作鍬に足した（キノコ={cb}・クラウドベリー={bb}{(any ? "・全バイオーム" : "")}）。");
            }
            else
            {
                // 切ったワールドでは、前のワールドで足したキノコとクラウドベリーの苗を建築メニューから外す
                int removed = table.m_pieces.RemoveAll(go => go != null && Array.Exists(FarmRules.More, c => c.Sapling == go.name));
                if (removed > 0) Plugin.Log.LogInfo($"[Everheim] キノコとクラウドベリーの苗 {removed} 種類を耕作鍬から外した（MoreCrops が切）。");
            }
        }

        private static bool Make(ZNetScene scene, PieceTable table, GameObject template,
                                 string name, string shown, string bushName, string itemName,
                                 Heightmap.Biome biome, int cost, float radius, float grow, float growMax)
        {
            if (Find(scene, name) != null)
            {
                Plugin.Log.LogInfo($"[Everheim] 55_Berries: {name} は登録済み。飛ばす。");
                return true;
            }

            GameObject bush = Find(scene, bushName);
            GameObject itemGo = Find(scene, itemName);
            if (bush == null || itemGo == null)
            {
                Plugin.Log.LogWarning(
                    $"[Everheim] 55_Berries: {shown} の素材が無い（{bushName}={(bush != null)} {itemName}={(itemGo != null)}）。" +
                    "🔴 prefab 名が違う。49_BossProbe ではなく ZNetScene の一覧で実名を確かめる。");
                return false;
            }

            ItemDrop item = itemGo.GetComponent<ItemDrop>();
            if (item == null) { Plugin.Log.LogWarning($"[Everheim] 55_Berries: {itemName} に ItemDrop が無い。"); return false; }

            // 2回目以降のワールド読み込みでは、耕作鍬に残っている前回の苗を使い回す（作り直すと同名の苗がメニューに2つ並ぶ）
            GameObject sapling = InTable(table, name);
            bool reused = sapling != null;
            if (!reused) sapling = BossFights.Clone(template, name);

            Plant plant = sapling.GetComponent<Plant>();
            Piece piece = sapling.GetComponent<Piece>();
            if (plant == null || piece == null)
            {
                Plugin.Log.LogWarning("[Everheim] 55_Berries: 複製した苗に Plant/Piece が無い。");
                if (!reused) UnityEngine.Object.DestroyImmediate(sapling);
                return false;
            }

            plant.m_name = shown;
            plant.m_grownPrefabs = new[] { bush };
            plant.m_growTime = Mathf.Min(grow, growMax);
            plant.m_growTimeMax = Mathf.Max(grow, growMax);
            plant.m_biome = biome;
            plant.m_needCultivatedGround = true;
            plant.m_growRadius = radius;

            piece.m_name = shown;
            piece.m_icon = item.m_itemData != null ? item.m_itemData.GetIcon() : piece.m_icon;
            piece.m_cultivatedGroundOnly = true;
            var req = new Piece.Requirement();
            req.m_resItem = item;
            req.m_amount = cost;
            req.m_recover = false;
            piece.m_resources = new[] { req };

            // ネットワークで生成できるように ZNetScene に登録する（名前ハッシュも）。
            scene.m_prefabs.Add(sapling);
            var named = NamedRef(scene);
            if (named != null) named[name.GetStableHashCode()] = sapling;

            if (!reused) table.m_pieces.Add(sapling);

            Plugin.Log.LogInfo(
                $"[Everheim] 55_Berries: {shown}（{name}）→ {bushName}、{ServerConfig.Num(plant.m_growTime)}〜{ServerConfig.Num(plant.m_growTimeMax)}s" +
                (reused ? "（前回の苗を使い回し）" : ""));
            return true;
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_Berries
    {
        private static void Postfix(ZNetScene __instance)
        {
            try { BerryFarming.Apply(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim] 55_Berries で例外: {e}"); }
        }
    }

    /// <summary>
    /// 植えた茂みは早く実を戻す（2026-11-21）。友人の報告「農業で、ベリー系が一回育ったらもう実らない」。
    /// 育った茂みはバニラの RaspberryBush / BlueberryBush そのもので、Pickable.m_respawnTimeMinutes は 300（prefab を読んで確かめた）。
    /// 植えた苗はニンジンと同じく耕した地面でしか育たない（Plant.m_needCultivatedGround）ので、「耕した地面に立つ茂み＝植えたもの」と見なす。
    /// これで、この直しより前に育った茂みにも効く。摘んだ時刻（picked_time）を「(300 − FarmRespawnMinutes) 分だけ前」にずらすだけで、
    /// 戻す処理はバニラの UpdateRespawn のまま（採集スキルの短縮はこの後に重なる）。走るのは茂みの持ち主の端末（RPC_SetPicked は持ち主で値を書く）。
    /// </summary>
    [HarmonyPatch(typeof(Pickable), "RPC_SetPicked")]
    public static class Pickable_RPC_SetPicked_FarmedBerries
    {
        private static void Postfix(Pickable __instance, bool picked)
        {
            try
            {
                if (!picked || __instance == null || __instance.m_respawnTimeMinutes <= 0f) return;
                if (ServerConfig.GetInt("berryOn", BerryFarmingConfig.Enabled.Value ? 1 : 0) != 1) return;
                string name = Utils.GetPrefabName(__instance.gameObject);
                if (!FarmRules.IsFarmPickable(name)) return;
                float farm = ServerConfig.GetFloat("berryResp", BerryFarmingConfig.FarmRespawnMinutes.Value);
                if (farm <= 0f || farm >= __instance.m_respawnTimeMinutes) return;
                ZNetView v = __instance.GetComponent<ZNetView>();
                if (v == null || !v.IsValid() || !v.IsOwner()) return;
                Vector3 pos = __instance.transform.position;
                Heightmap hm = Heightmap.FindHeightmap(pos);
                if (hm == null || !hm.IsCultivated(pos)) return;
                long now = ZNet.instance.GetTime().Ticks;
                long shifted = now - TimeSpan.FromMinutes(__instance.m_respawnTimeMinutes - farm).Ticks;
                v.GetZDO().Set(ZDOVars.s_pickedTime, Math.Max(2L, shifted));
                FirstN.Log("berry_farm", 5, $"[Everheim/ベリー] 植えた {name} を摘んだ。{ServerConfig.Num(farm)} 分で実が戻る（野生は {ServerConfig.Num(__instance.m_respawnTimeMinutes)} 分）");
            }
            catch (Exception e) { FirstN.Log("berry_farm_err", 3, "[Everheim/ベリー] 植えた茂みの処理で落ちた: " + e.Message); }
        }
    }

    /// <summary>
    /// 植えたベリーの苗が、育つ時間を過ぎても育たないとき、その理由を専用サーバーへ1回だけ送る（2026-11-21）。
    /// 作者の言葉:「ブルーベリーやラズベリーなどのもともと植えられない作物がラズベリーが育たないらしい。修正して。」
    /// 苗の条件（場所が草原か黒い森・耕した地面・屋根が無い・半径の中に物が無い）はバニラの Plant.UpdateHealth が決める。
    /// どれで止まっているかが友人の端末にしか無いので、持ち主の端末で見て ClientErrors.Note で送る。
    /// </summary>
    [HarmonyPatch(typeof(Plant), "UpdateHealth")]
    public static class Plant_UpdateHealth_BerryWatch
    {
        private static readonly System.Collections.Generic.HashSet<ZDOID> Sent = new System.Collections.Generic.HashSet<ZDOID>();
        private static readonly System.Reflection.MethodInfo GrowTime = AccessTools.Method(typeof(Plant), "GetGrowTime");

        private static void Postfix(Plant __instance, double timeSincePlanted)
        {
            try
            {
                if (__instance == null || !__instance.name.StartsWith("Everheim_sapling_", StringComparison.Ordinal)) return;
                Plant.Status st = __instance.GetStatus();
                if (st == Plant.Status.Healthy) return;
                float grow = GrowTime != null ? (float)GrowTime.Invoke(__instance, null) : __instance.m_growTimeMax;
                if (timeSincePlanted < grow) return;
                ZNetView nv = __instance.GetComponent<ZNetView>();
                if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
                if (Sent.Count > 200 || !Sent.Add(nv.GetZDO().m_uid)) return;
                Vector3 p = __instance.transform.position;
                Heightmap hm = Heightmap.FindHeightmap(p);
                string biome = hm != null ? hm.GetBiome(p).ToString() : "?";
                string line = $"[Everheim/ベリー] 育たない苗: {__instance.name.Replace("(Clone)", "")} 状態={st} 地域={biome} 植えてから {timeSincePlanted:0} 秒（育つ時間 {grow:0} 秒）位置 ({p.x:0},{p.z:0})";
                Plugin.Log.LogWarning(line);
                ClientErrors.Note(line);
            }
            catch (Exception e) { FirstN.Log("berry_watch_err", 3, "[Everheim/ベリー] 苗の見張りで落ちた: " + e.Message); }
        }
    }
}
