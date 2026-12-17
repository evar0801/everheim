using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **数字を決めるための実測ツール**（ゲームの挙動は1ミリも変えない。ログを出すだけ）。
    ///
    /// なぜ要るか:
    ///   ダンジョンの規模も宝箱の中身も、**prefab のインスペクタ値**として持たれている。
    ///   アセンブリのダンプには**出てこない**（[V-054] の `m_hardDeathCooldown` と同じ壁）。
    ///   「`m_minRooms` を上げる」と決めても、**今いくつなのかが分からないと倍率も下限も決められない**。
    ///
    ///   ⇒ 1回ワールドに入れば、次の3つが実測で埋まる。
    ///      ① ダンジョンごとの `m_minRooms` / `m_maxRooms` / **実際に置かれた部屋数**
    ///      ② 宝箱（`Container.m_defaultItems`）の中身・個数・重み
    ///      ③ 鉱脈（`MineRock5.m_dropItems`）の中身
    ///
    /// 出力は `BepInEx/LogOutput.log` に `[Everheim/diag]` で出る。
    /// **prefab の種類ごとに1回だけ**出すので、ログは膨らまない。
    ///
    /// バニラの部屋数ロジック（`DungeonGenerator::PlaceRooms` の IL を読んだ実物）:
    /// <code>
    ///   for (i = 0; i &lt; m_maxRooms; i++) {
    ///       PlaceOneRoom(mode);
    ///       if (CheckRequiredRooms() &amp;&amp; m_placedRooms.Count &gt; m_minRooms) {
    ///           // "All required rooms have been placed, stopping generation"
    ///           return;
    ///       }
    ///   }
    /// </code>
    /// ⇒ **`m_minRooms` が実質の下限、`m_maxRooms` が試行回数の上限。**
    ///    `PlaceOneRoom` は衝突（`TestCollision`）で失敗しうるので、**上限を上げても必ず増えるとは限らない**。
    /// </summary>
    internal static class DungeonDiagnosticsConfig
    {
        public const string Section = "90_Diagnostics";

        public static ConfigEntry<bool> LogDungeons;
        public static ConfigEntry<bool> LogLootTables;
        public static ConfigEntry<string> ProbePrefabs;

        public static void Bind(ConfigFile config)
        {
            LogDungeons = config.Bind(
                Section, "LogDungeons", true,
                "ダンジョンが生成されるたびに、規模（min/max/実際に置かれた部屋数）をログへ出す。\n" +
                "🔴 数字を決めるための実測用。挙動は変えない。決まったら false にしてよい。");

            ProbePrefabs = config.Bind(
                Section, "ProbePrefabNames", "",
                "指定した文字列を名前に含む prefab の**コンポーネント構成**をログへ出す（`,` 区切り・空で無効）。\n" +
                "🔴 「壊して採れるもの」がどの型で実装されているかを調べるための道具。\n" +
                "例: `MudPile` を指定すると、沈んだ墓の粘液塊が `MineRock5` なのか `Destructible` なのかが分かる。");

            LogLootTables = config.Bind(
                Section, "LogLootTables", true,
                "宝箱（Container）と鉱脈（MineRock5）の中身を、prefab の種類ごとに1回だけログへ出す。\n" +
                "🔴 prefab のインスペクタ値はダンプに出ないので、これでしか分からない。");
        }
    }

    internal static class DungeonDiagnostics
    {
        // 同じ prefab を何百回も出さないための記録。
        private static readonly HashSet<string> SeenContainers = new HashSet<string>();
        private static readonly HashSet<string> SeenMineRocks = new HashSet<string>();
        private static readonly HashSet<string> SeenDestructibles = new HashSet<string>();

        /// <summary>
        /// 直前の `PlaceRooms` で実際に置かれた部屋数。
        /// 🔴 `Generate` は**末尾で `m_placedRooms.Clear()` する**ので、Generate の Postfix で数えると必ず 0 になる
        /// （実測で踏んだ）。`PlaceRooms` の Postfix で拾っておく。
        /// </summary>
        internal static int LastPlacedRooms = -1;

        /// <summary>DropTable の中身を1行にまとめる。</summary>
        public static string DescribeDropTable(DropTable table)
        {
            if (table == null)
                return "(null)";

            var sb = new StringBuilder();
            sb.Append("chance=").Append(ServerConfig.Num(table.m_dropChance))
              .Append(" drops=").Append(table.m_dropMin).Append("-").Append(table.m_dropMax)
              .Append(" oneOfEach=").Append(table.m_oneOfEach)
              .Append(" [");

            if (table.m_drops != null)
            {
                for (int i = 0; i < table.m_drops.Count; i++)
                {
                    DropTable.DropData d = table.m_drops[i];
                    if (i > 0) sb.Append(", ");
                    string itemName = d.m_item != null ? d.m_item.name : "(null)";
                    sb.Append(itemName)
                      .Append(" x").Append(d.m_stackMin).Append("-").Append(d.m_stackMax)
                      .Append(" w=").Append(ServerConfig.Num(d.m_weight));
                    if (d.m_dontScale)
                        sb.Append(" dontScale");
                }
            }

            sb.Append("]");
            return sb.ToString();
        }

        public static void ReportContainer(Container container)
        {
            if (container == null || container.m_defaultItems == null)
                return;

            // m_drops が空の器（プレイヤーが建てたチェスト等）は報告しない。
            if (container.m_defaultItems.m_drops == null || container.m_defaultItems.m_drops.Count == 0)
                return;

            string name = CleanName(container.gameObject);
            if (!SeenContainers.Add(name))
                return;

            Plugin.Log.LogInfo($"[Everheim/diag] chest {name}: {DescribeDropTable(container.m_defaultItems)}");
        }

        public static void ReportMineRock(MineRock5 rock)
        {
            if (rock == null || rock.m_dropItems == null)
                return;

            string name = CleanName(rock.gameObject);
            if (!SeenMineRocks.Add(name))
                return;

            Plugin.Log.LogInfo(
                $"[Everheim/diag] minerock {name}: hp={ServerConfig.Num(rock.m_health)} " +
                $"minTool={rock.m_minToolTier} {DescribeDropTable(rock.m_dropItems)}");
        }

        /// <summary>
        /// 壊すとアイテムが出るもの（`DropOnDestroyed`）を prefab ごとに1回だけ記録する。
        /// 🔴 **沈んだ墓の粘液塊はここにいる可能性が高い**（`MineRock` 系はダンジョン内に1つも無かった・[V-060]）。
        /// ドロップを持たない純粋な装飾（骨・壺）は記録しない。灰の地の遺跡では 757 個あり、
        /// 全部出すとログが埋まる。
        /// </summary>
        public static void ReportDestructible(DropOnDestroyed dod)
        {
            if (dod == null || dod.m_dropWhenDestroyed == null)
                return;
            if (dod.m_dropWhenDestroyed.m_drops == null || dod.m_dropWhenDestroyed.m_drops.Count == 0)
                return;

            string name = CleanName(dod.gameObject);
            if (!SeenDestructibles.Add(name))
                return;

            Plugin.Log.LogInfo(
                $"[Everheim/diag] destructible {name}: {DescribeDropTable(dod.m_dropWhenDestroyed)}");
        }

        public static void ReportMineRockLegacy(MineRock rock)
        {
            if (rock == null || rock.m_dropItems == null)
                return;

            string name = CleanName(rock.gameObject);
            if (!SeenMineRocks.Add(name))
                return;

            Plugin.Log.LogInfo(
                $"[Everheim/diag] minerock {name}: hp={ServerConfig.Num(rock.m_health)} " +
                $"minTool={rock.m_minToolTier} {DescribeDropTable(rock.m_dropItems)}");
        }

        // 部屋 prefab ごとの資源数を1回だけ出すための記録。
        private static readonly HashSet<string> SeenRooms = new HashSet<string>();

        /// <summary>
        /// 🔴 **「掘れば資源になる塊」の数**（沈んだ墓の粘液塊がこれ）。
        ///
        /// 実測で分かった構造（[V-061]）:
        /// <code>
        ///   mudpile       → Destructible            壊すと mudpile_frac に変わる
        ///   mudpile_frac  → MineRock5 (chance 0.3)  掘ると IronScrap
        ///   mudpile2_frac → MineRock5 (chance 0.2)  掘ると IronScrap(w5)/WitheredBone/LeatherScraps
        /// </code>
        ///
        /// ⇒ **ダンジョンに置かれているのは `Destructible` の方**で、`MineRock5` は壊した後に生まれる。
        ///    だから `MineRock` 系を数えると **0** になる（実測でそうなった）。
        ///    **壊した先が採掘物になる `Destructible` を数えるのが正しい。**
        /// </summary>
        public static int CountOreNodes(GameObject root)
        {
            if (root == null)
                return 0;

            Destructible[] all = root.GetComponentsInChildren<Destructible>(true);
            int n = 0;
            for (int i = 0; i < all.Length; i++)
            {
                if (IsOreNode(all[i]))
                    n++;
            }
            return n;
        }

        /// <summary>壊した先が「掘れるもの / 中身が出るもの」なら資源の塊とみなす。</summary>
        public static bool IsOreNode(Destructible d)
        {
            if (d == null || d.m_spawnWhenDestroyed == null)
                return false;

            GameObject next = d.m_spawnWhenDestroyed;
            return next.GetComponent<MineRock>() != null
                || next.GetComponent<MineRock5>() != null
                || next.GetComponent<DropOnDestroyed>() != null;
        }

        /// <summary>
        /// 壊すとアイテムが出る破壊物の数。純粋な装飾（ドロップ表が空）は数えない。
        /// </summary>
        public static int CountLootyDestructibles(GameObject root)
        {
            if (root == null)
                return 0;

            DropOnDestroyed[] all = root.GetComponentsInChildren<DropOnDestroyed>(true);
            int n = 0;
            for (int i = 0; i < all.Length; i++)
            {
                DropOnDestroyed d = all[i];
                if (d == null || d.m_dropWhenDestroyed == null)
                    continue;
                if (d.m_dropWhenDestroyed.m_drops == null || d.m_dropWhenDestroyed.m_drops.Count == 0)
                    continue;
                n++;
            }
            return n;
        }

        /// <summary>
        /// その GameObject 以下の湧き場（`CreatureSpawner`）が、**どの敵を湧かせるか**をまとめる。
        ///
        /// 🔴 これが要る理由（作者の要望・[V-063]）:
        ///   ・**灰の地の城砦がどの prefab か**を、湧く敵で判別したい
        ///   ・**山の洞窟の「人工物エリア（邪教徒が湧く側）」**と「ウルヴだけの側」を部屋ごとに見分けたい
        ///     — 後者には毛皮・爪の経路が無いので、前者の部屋だけ増やしたい
        /// </summary>
        public static string DescribeSpawners(GameObject root)
        {
            if (root == null)
                return "";

            CreatureSpawner[] spawners = root.GetComponentsInChildren<CreatureSpawner>(true);
            if (spawners.Length == 0)
                return "";

            var counts = new Dictionary<string, int>();
            for (int i = 0; i < spawners.Length; i++)
            {
                CreatureSpawner sp = spawners[i];
                if (sp == null || sp.m_creaturePrefab == null)
                    continue;
                string n = CleanName(sp.m_creaturePrefab);
                int c;
                counts.TryGetValue(n, out c);
                counts[n] = c + 1;
            }

            if (counts.Count == 0)
                return "";

            var names = new List<string>(counts.Keys);
            names.Sort(StringComparer.Ordinal);

            var sb = new StringBuilder(" spawns=[");
            for (int i = 0; i < names.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(names[i]).Append("x").Append(counts[names[i]]);
            }
            sb.Append("]");
            return sb.ToString();
        }

        /// <summary>その GameObject 以下にある「採れるもの」を数える。</summary>
        public static string CountResources(GameObject root)
        {
            if (root == null)
                return "(null)";

            int mineRock = root.GetComponentsInChildren<MineRock>(true).Length;
            int mineRock5 = root.GetComponentsInChildren<MineRock5>(true).Length;
            int pickable = root.GetComponentsInChildren<Pickable>(true).Length;
            int container = root.GetComponentsInChildren<Container>(true).Length;
            int dropOnDestroyed = root.GetComponentsInChildren<DropOnDestroyed>(true).Length;

            return $"mineRock={mineRock} mineRock5={mineRock5} oreNode={CountOreNodes(root)} " +
                   $"pickable={pickable} chest={container} destructible={dropOnDestroyed} " +
                   $"oreLike={CountLootyDestructibles(root)}";
        }

        /// <summary>
        /// その GameObject 以下で「採れるもの」の数＝**資源スコア**。
        ///
        /// 🔴 **「鉱脈」だけで数えると黒い森の墓所がゼロになる**（実測・[V-060]）。
        ///   あそこの資源は `Pickable`（サートリング核の山・キノコ）で、`MineRock` は1つも無い。
        ///   一方で沈んだ墓は粘液塊（`MineRock` 系）が主。**biome ごとに資源の器が違う。**
        ///   ⇒ 採掘・採取・宝箱をまとめて1つのスコアにする。
        ///
        /// 🔴 `DropOnDestroyed`（破壊物）は**数えない**。
        ///   灰の地の遺跡で 754 個、要塞で 486 個あり、その大半は資源ではなく装飾。
        ///   混ぜるとスコアが装飾の量で決まってしまう。
        /// </summary>
        public static int CountResourceScore(GameObject root)
        {
            if (root == null)
                return 0;

            int mineRock = root.GetComponentsInChildren<MineRock>(true).Length;
            int mineRock5 = root.GetComponentsInChildren<MineRock5>(true).Length;
            int pickable = root.GetComponentsInChildren<Pickable>(true).Length;
            int chest = root.GetComponentsInChildren<Container>(true).Length;
            int oreLike = CountLootyDestructibles(root);
            int oreNode = CountOreNodes(root);

            // 宝箱と鉱脈は1つの価値が大きいので重めに見る。
            // 🔴 `oreLike`（壊すとアイテムが出る破壊物）を入れたのは、沈んだ墓の粘液塊のように
            //     **鉱脈でも採取物でもない形で置かれた資源**があるため（[V-060]）。
            // 🔴 oreNode（粘液塊のような「掘れば資源になる塊」）は、鉱脈と同格に重く見る。
            return pickable + (mineRock + mineRock5 + oreNode) * 3 + chest * 5 + oreLike * 2;
        }

        /// <summary>部屋 prefab ごとの資源の内訳を1回だけ出す。どの部屋が資源を持つかが分かる。</summary>
        public static void ReportRoom(Room room, float weight)
        {
            if (room == null || room.gameObject == null)
                return;

            string name = CleanName(room.gameObject);
            if (!SeenRooms.Add(name))
                return;

            string body = CountResources(room.gameObject);
            string spawns = DescribeSpawners(room.gameObject);

            // 資源も敵も無い部屋（純粋な通路）は数が多くログが埋まるので出さない。
            bool noResource = body.Contains("mineRock=0") && body.Contains("mineRock5=0")
                && body.Contains("oreNode=0") && body.Contains("pickable=0")
                && body.Contains("chest=0") && body.Contains("destructible=0");
            if (noResource && spawns.Length == 0)
                return;

            Plugin.Log.LogInfo(
                $"[Everheim/diag] room {name}: weight={ServerConfig.Num(weight)} " +
                $"score={CountResourceScore(room.gameObject)} {body}" +
                DescribeSpawners(room.gameObject));
        }

        /// <summary>"Foo(Clone)" を "Foo" に戻す。</summary>
        private static string CleanName(GameObject go)
        {
            if (go == null)
                return "(null)";
            string n = go.name;
            int idx = n.IndexOf("(Clone)", StringComparison.Ordinal);
            return idx >= 0 ? n.Substring(0, idx) : n;
        }
    }

    /// <summary>
    /// ダンジョンの規模を実測する。
    /// `m_placedRooms` は `Private, Static` なので、型（`Room`）を知らずに数だけ取れる
    /// `ICollection` 経由で読む。
    /// </summary>
    [HarmonyPatch(typeof(DungeonGenerator), nameof(DungeonGenerator.Generate), new[] { typeof(ZoneSystem.SpawnMode) })]
    public static class DungeonGenerator_Generate_Diagnostics
    {
        private static void Postfix(DungeonGenerator __instance)
        {
            if (DungeonDiagnosticsConfig.LogDungeons == null || !DungeonDiagnosticsConfig.LogDungeons.Value)
                return;

            try
            {
                // 🔴 Generate の末尾で m_placedRooms は Clear 済み。PlaceRooms の Postfix で拾った値を使う。
                int placed = DungeonDiagnostics.LastPlacedRooms;

                string name = __instance.gameObject != null ? __instance.gameObject.name : "(null)";
                Plugin.Log.LogInfo(
                    $"[Everheim/diag] dungeon {name}: algorithm={__instance.m_algorithm} " +
                    $"minRooms={__instance.m_minRooms} maxRooms={__instance.m_maxRooms} " +
                    $"minRequired={__instance.m_minRequiredRooms} placed={placed} " +
                    $"campRadius={ServerConfig.Num(__instance.m_campRadiusMin)}-{ServerConfig.Num(__instance.m_campRadiusMax)} " +
                    $"seed={__instance.m_generatedSeed} " +
                    // 🔴 ここが本題。「規模」＝部屋数ではなく、中に何個採れるものが入っているか。
                    DungeonDiagnostics.CountResources(__instance.gameObject) +
                    DungeonDiagnostics.DescribeSpawners(__instance.gameObject));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim/diag] ダンジョンの計測に失敗した: {e.Message}");
            }
        }
    }

    /// <summary>
    /// 使える部屋 prefab を並べ終えた時点で、**どの部屋に鉱脈が入っているか**を記録する。
    ///
    /// 🔴 これが「鉱脈の数を増やす」の土台になる。
    ///   部屋数を増やしても、**鉱脈を持たない部屋ばかり引けば資源は増えない**。
    ///   `Room::m_weight`（Public）は部屋の抽選重みなので、
    ///   **鉱脈を持つ部屋の重みを上げれば、同じ部屋数でも鉱脈が増える。**
    ///   そのために、まず「どの部屋が何を持っているか」を実測する。
    /// </summary>
    [HarmonyPatch(typeof(DungeonGenerator), "SetupAvailableRooms")]
    public static class DungeonGenerator_SetupAvailableRooms_Diagnostics
    {
        private static void Postfix()
        {
            if (DungeonDiagnosticsConfig.LogLootTables == null || !DungeonDiagnosticsConfig.LogLootTables.Value)
                return;

            try
            {
                object rooms = AccessTools.Field(typeof(DungeonGenerator), "m_availableRooms")?.GetValue(null);
                IEnumerable list = rooms as IEnumerable;
                if (list == null)
                    return;

                foreach (object rd in list)
                {
                    if (rd == null)
                        continue;

                    Room room = AccessTools.Field(rd.GetType(), "m_loadedRoom")?.GetValue(rd) as Room;
                    if (room == null)
                        continue;

                    DungeonDiagnostics.ReportRoom(room, room.m_weight);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim/diag] 部屋の計測に失敗した: {e.Message}");
            }
        }
    }

    /// <summary>宝箱の中身を prefab ごとに1回だけ記録する。</summary>
    [HarmonyPatch(typeof(Container), "Awake")]
    public static class Container_Awake_Diagnostics
    {
        private static void Postfix(Container __instance)
        {
            if (DungeonDiagnosticsConfig.LogLootTables == null || !DungeonDiagnosticsConfig.LogLootTables.Value)
                return;

            try
            {
                DungeonDiagnostics.ReportContainer(__instance);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim/diag] 宝箱の計測に失敗した: {e.Message}");
            }
        }
    }

    /// <summary>
    /// 実際に置かれた部屋数を数える。
    /// 🔴 `Generate` は末尾で `m_placedRooms.Clear()` するので、**ここで拾わないと 0 しか見えない**。
    /// </summary>
    [HarmonyPatch(typeof(DungeonGenerator), "PlaceRooms")]
    public static class DungeonGenerator_PlaceRooms_Count
    {
        private static void Postfix()
        {
            try
            {
                object rooms = AccessTools.Field(typeof(DungeonGenerator), "m_placedRooms")?.GetValue(null);
                ICollection collection = rooms as ICollection;
                DungeonDiagnostics.LastPlacedRooms = collection != null ? collection.Count : -1;
            }
            catch
            {
                DungeonDiagnostics.LastPlacedRooms = -1;
            }
        }
    }

    /// <summary>
    /// 鉱脈（`MineRock`・5 でない方）の中身。
    /// 🔴 `MineRock` には `Awake` が無く、`m_dropItems` を読むのは **`RPC_Hit` だけ**（実測）。
    /// 壊した瞬間にしか出ないが、中身の実名を取るにはそれで足りる。
    /// </summary>
    [HarmonyPatch(typeof(MineRock), "RPC_Hit")]
    public static class MineRock_RPC_Hit_Diagnostics
    {
        private static void Prefix(MineRock __instance)
        {
            if (DungeonDiagnosticsConfig.LogLootTables == null || !DungeonDiagnosticsConfig.LogLootTables.Value)
                return;

            try
            {
                DungeonDiagnostics.ReportMineRockLegacy(__instance);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim/diag] 鉱脈(MineRock)の計測に失敗した: {e.Message}");
            }
        }
    }

    /// <summary>
    /// 壊すとアイテムが出るものの正体を記録する。
    /// 🔴 沈んだ墓の粘液塊はここで見つかるはず（`MineRock` 系はダンジョンに1つも無かった）。
    /// </summary>
    [HarmonyPatch(typeof(DropOnDestroyed), "Awake")]
    public static class DropOnDestroyed_Awake_Diagnostics
    {
        private static void Postfix(DropOnDestroyed __instance)
        {
            if (DungeonDiagnosticsConfig.LogLootTables == null || !DungeonDiagnosticsConfig.LogLootTables.Value)
                return;

            try
            {
                DungeonDiagnostics.ReportDestructible(__instance);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim/diag] 破壊物の計測に失敗した: {e.Message}");
            }
        }
    }

    /// <summary>鉱脈（粘液塊・銅鉱脈など）の中身を prefab ごとに1回だけ記録する。</summary>
    [HarmonyPatch(typeof(MineRock5), "Awake")]
    public static class MineRock5_Awake_Diagnostics
    {
        private static void Postfix(MineRock5 __instance)
        {
            if (DungeonDiagnosticsConfig.LogLootTables == null || !DungeonDiagnosticsConfig.LogLootTables.Value)
                return;

            try
            {
                DungeonDiagnostics.ReportMineRock(__instance);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim/diag] 鉱脈の計測に失敗した: {e.Message}");
            }
        }
    }

    /// <summary>
    /// prefab を名前で引いて、どんなコンポーネントで出来ているかを出す。
    ///
    /// 🔴 **これが要る理由**: 「壊して採れるもの」の器が prefab ごとに違う。
    ///   `MineRock` / `MineRock5` / `Pickable` / `DropOnDestroyed` / `Destructible.m_spawnWhenDestroyed` の
    ///   どれで実装されているかは**実物を見ないと分からない**（実測で、ダンジョン内に
    ///   `MineRock` 系は1つも無いことが判明した・[V-060]）。
    ///
    /// `ZNetScene::m_prefabs`（Public）と `GetPrefabNames()`（Public）があるので、
    /// **ワールドを歩かなくても起動直後に調べられる。**
    /// </summary>
    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_PrefabProbe
    {
        private static void Postfix(ZNetScene __instance)
        {
            string raw = DungeonDiagnosticsConfig.ProbePrefabs != null
                ? DungeonDiagnosticsConfig.ProbePrefabs.Value
                : "";
            if (string.IsNullOrEmpty(raw) || __instance == null || __instance.m_prefabs == null)
                return;

            string[] needles = raw.Split(',');
            int hits = 0;

            try
            {
                for (int i = 0; i < __instance.m_prefabs.Count; i++)
                {
                    GameObject go = __instance.m_prefabs[i];
                    if (go == null)
                        continue;

                    bool match = false;
                    for (int n = 0; n < needles.Length; n++)
                    {
                        string needle = needles[n].Trim();
                        if (needle.Length == 0)
                            continue;
                        if (go.name.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            match = true;
                            break;
                        }
                    }
                    if (!match)
                        continue;

                    hits++;

                    var sb = new StringBuilder();
                    sb.Append("[Everheim/diag] prefab ").Append(go.name).Append(": ");

                    Component[] comps = go.GetComponents<Component>();
                    for (int c = 0; c < comps.Length; c++)
                    {
                        if (comps[c] == null)
                            continue;
                        if (c > 0) sb.Append(", ");
                        sb.Append(comps[c].GetType().Name);
                    }

                    // 資源としての中身が分かるものは、その場で展開する。
                    MineRock mr = go.GetComponent<MineRock>();
                    if (mr != null && mr.m_dropItems != null)
                        sb.Append(" | MineRock: ").Append(DungeonDiagnostics.DescribeDropTable(mr.m_dropItems));

                    MineRock5 mr5 = go.GetComponent<MineRock5>();
                    if (mr5 != null && mr5.m_dropItems != null)
                        sb.Append(" | MineRock5: ").Append(DungeonDiagnostics.DescribeDropTable(mr5.m_dropItems));

                    DropOnDestroyed dod = go.GetComponent<DropOnDestroyed>();
                    if (dod != null && dod.m_dropWhenDestroyed != null)
                        sb.Append(" | DropOnDestroyed: ").Append(DungeonDiagnostics.DescribeDropTable(dod.m_dropWhenDestroyed));

                    Destructible des = go.GetComponent<Destructible>();
                    if (des != null && des.m_spawnWhenDestroyed != null)
                        sb.Append(" | 壊すと→ ").Append(des.m_spawnWhenDestroyed.name);

                    Pickable pick = go.GetComponent<Pickable>();
                    if (pick != null && pick.m_itemPrefab != null)
                        sb.Append(" | Pickable: ").Append(pick.m_itemPrefab.name)
                          .Append(" x").Append(pick.m_amount)
                          .Append(" respawn=").Append(ServerConfig.Num(pick.m_respawnTimeMinutes)).Append("min");

                    Plugin.Log.LogInfo(sb.ToString());
                }

                Plugin.Log.LogInfo($"[Everheim/diag] prefab 調査: '{raw}' に一致したのは {hits} 件 / 全 {__instance.m_prefabs.Count} 件。");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim/diag] prefab 調査に失敗した: {e.Message}");
            }
        }
    }
}
