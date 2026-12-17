using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ダンジョンの規模を底上げする（[V-057]）。
    ///
    /// 狙い（作者の言葉・2026-09-12）:
    ///   「頑張って見つけたダンジョンが、資源が少なかったり中が狭かったりすると、めちゃくちゃ萎える」
    ///   ⇒ **不満は「反復が足りない」ではなく「当たり外れの分散が大きい」**。
    ///      再出現で薄めるのではなく、**下限を上げて外れを消す**。
    ///
    /// バニラの部屋数ロジック（`DungeonGenerator::PlaceRooms` の IL を読んだ実物）:
    /// <code>
    ///   for (i = 0; i &lt; m_maxRooms; i++) {
    ///       PlaceOneRoom(mode);
    ///       if (CheckRequiredRooms() &amp;&amp; m_placedRooms.Count &gt; m_minRooms) {
    ///           // "All required rooms have been placed, stopping generation"
    ///           return;            // ← ここで打ち切られるから「外れ」が出る
    ///       }
    ///   }
    /// </code>
    ///
    /// ⇒ 効かせ方は3段。**弱い方から順に、必要な分だけ使う。**
    ///
    ///   1. **`m_minRooms` を `m_maxRooms` へ寄せる** … 打ち切りが起きなくなり、**ゾーン内を使い切る**
    ///   2. **`m_maxRooms` を倍率で上げる** … 試行回数そのものを増やす＝**バニラの上限を超える**
    ///   3. **`m_zoneSize` を倍率で上げる** … 部屋を置ける箱そのものを広げる（既定は 1.0 ＝ 触らない）
    ///
    /// 🔴 **上限を上げても必ず増えるとは限らない。**
    ///   `PlaceOneRoom` は衝突判定（`TestCollision`）と範囲判定（`IsInsideDungeon`）で失敗しうる。
    ///   `m_maxRooms` は「試行回数」であって「保証」ではない。
    ///   範囲判定は `Bounds(m_zoneCenter, m_zoneSize)` なので、頭打ちになったら段3 を使う。
    ///
    /// 🔴 **既に生成済みのダンジョンには効かない。** 生成結果は ZDO に焼かれていて、
    ///   再訪時は `Generate` ではなく `Load` が走る。**新しいワールドなら全部に効く。**
    ///
    /// 🔴 **未検証（実機で見る）**:
    ///   ① 部屋数を増やすと「必須部屋」が重複して置かれないか
    ///      （`Room` に「1つまで」を表すフィールドは無い。バニラも `m_minRooms` まで置き続けるので
    ///        重複は元から起きうるが、倍率を上げると頻度が変わる）
    ///   ② 生成時間・ZDO 数・セーブサイズへの影響
    ///   ③ ゾーンを広げたとき、外殻のコライダー（`m_colliderA/B`）と実際の部屋範囲がズレないか
    ///
    /// 実測は `DungeonDiagnostics.cs` の `[Everheim/diag] dungeon ...` 行で取る。
    /// </summary>
    internal static class DungeonScaleConfig
    {
        public const string Section = "43_DungeonScale";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> MinRoomsRatio;
        public static ConfigEntry<float> MaxRoomsMultiplier;
        public static ConfigEntry<float> ZoneSizeMultiplier;
        public static ConfigEntry<bool> ApplyToCamps;
        public static ConfigEntry<float> ResourceRoomWeightMultiplier;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "ダンジョンの規模を底上げする。🔴 **新しく生成されるダンジョンにだけ効く**" +
                "（既存のものは ZDO に焼かれているので変わらない）。");

            MinRoomsRatio = config.Bind(
                Section, "MinRoomsRatio", 0.95f,
                new ConfigDescription(
                    "部屋数の下限を「上限の何割」まで引き上げるか。\n" +
                    "🔴 **ここが「外れを消す」本体。** バニラは下限を超えた時点で生成を打ち切るので、" +
                    "1.0 に近いほど打ち切りが起きず、常に上限規模になる。\n" +
                    "0 にすると下限を触らない（バニラのばらつきのまま）。",
                    new AcceptableValueRange<float>(0f, 1f)));

            MaxRoomsMultiplier = config.Bind(
                Section, "MaxRoomsMultiplier", 3.0f,
                new ConfigDescription(
                    "部屋数の上限（＝試行回数）の倍率。1.0 でバニラのまま。\n" +
                    "🔴 **バニラの上限を超えて大きくするのはここ。** ただし置ける場所が無ければ増えないので、" +
                    "頭打ちになったら ZoneSizeMultiplier を上げる。",
                    new AcceptableValueRange<float>(1f, 5f)));

            ZoneSizeMultiplier = config.Bind(
                Section, "ZoneSizeMultiplier", 2.0f,
                new ConfigDescription(
                    "部屋を置ける箱（`m_zoneSize`）の倍率。1.0 で触らない。\n" +
                    "2026-11-19 に 2.0 へ上げた（作者「全ダンジョンをめっちゃ大きく」）。1.0 では墓所が 57〜60 部屋の設定に対し 13〜26 部屋で頭打ちだった。" +
                    "m_colliderA/B は部屋どうしの重なり判定で、外殻ではない（逆コンパイルで確認）。隣の内部との重なりと暗い環境の箱は DungeonGrow.cs が見る。",
                    new AcceptableValueRange<float>(1f, 3f)));

            ApplyToCamps = config.Bind(
                Section, "ApplyToCamps", false,
                "地上のキャンプ（フューリング村・ドラウグル村など、`Algorithm` が CampGrid / CampRadial のもの）" +
                "にも適用するか。\n" +
                "🔴 既定 false。地上の見た目が大きく変わるうえ、キャンプは `m_campRadius` で頭打ちになるため。");

            ResourceRoomWeightMultiplier = config.Bind(
                Section, "ResourceRoomWeightMultiplier", 2.5f,
                new ConfigDescription(
                    "🔴 **資源を多く持つ部屋の、抽選されやすさの倍率。**\n" +
                    "ダンジョンは決まった数の部屋を並べて作る。部屋数を増やしても、" +
                    "**資源の薄い部屋ばかり引けば中身は増えない。**\n" +
                    "`Room::m_weight`（Public）は部屋の抽選重みなので、ここを上げると" +
                    "**同じ部屋数でも中の資源が増える。**\n" +
                    "1.0 で無効。上げすぎると同じ部屋が並んで単調になる。",
                    new AcceptableValueRange<float>(1f, 20f)));

            // ダンジョンはサーバーが生成するが、クライアントも見た目の生成（SpawnMode.Client / Ghost）を走らせる。
            // 値がズレると見た目と実体が食い違うので、必ずサーバー権威で配る。
            DungeonGrowConfig.Bind(config);

            ServerConfig.Register("dgMinRatio", () => ServerConfig.Num(MinRoomsRatio.Value));
            ServerConfig.Register("dgMaxMult", () => ServerConfig.Num(MaxRoomsMultiplier.Value));
            ServerConfig.Register("dgZoneMult", () => ServerConfig.Num(ZoneSizeMultiplier.Value));
            ServerConfig.Register("dgCamps", () => ApplyToCamps.Value ? "1" : "0");
            ServerConfig.Register("dgResWeight", () => ServerConfig.Num(ResourceRoomWeightMultiplier.Value));
        }
    }

    /// <summary>
    /// `Generate` の間だけ値を差し替え、**必ず元へ戻す**。
    /// 戻しても結果は残る（部屋はもう置かれている）ので、フィールドを汚したまま持ち回らずに済む。
    /// </summary>
    [HarmonyPatch(typeof(DungeonGenerator), nameof(DungeonGenerator.Generate), new[] { typeof(ZoneSystem.SpawnMode) })]
    public static class DungeonGenerator_Generate_Scale
    {
        /// <summary>退避した元の値。null なら何も触っていない。</summary>
        internal class State
        {
            public int MinRooms;
            public int MaxRooms;
            public Vector3 ZoneSize;
        }

        /// <summary>
        /// 直近に `Generate` が呼ばれたダンジョンの名前。
        /// `SetupAvailableRooms` はどのダンジョンのものか引数で分からないので、ここを見る。
        /// </summary>
        internal static string LastGeneratorName = "";

        private static void Prefix(DungeonGenerator __instance, out State __state)
        {
            __state = null;

            if (__instance != null && __instance.gameObject != null)
                LastGeneratorName = __instance.gameObject.name;

            // 🔴 深層の層（沈んだ墓・埋葬室）は、層ごとの狙いの部屋の数で決める（DeepLayout.cs・要件 R1「85 から深いほど +10・上限150」・2026-11-26）。
            //    ここで退避した元の値へ、後始末（Finalizer）で戻る。
            if (__instance != null && DeepLayout.SizeFor(__instance, out int dMin, out int dMax, out float dZone))
            {
                __state = new State { MinRooms = __instance.m_minRooms, MaxRooms = __instance.m_maxRooms, ZoneSize = __instance.m_zoneSize };
                __instance.m_minRooms = dMin;
                __instance.m_maxRooms = dMax;
                Vector3 z0 = __state.ZoneSize;
                // 高さは広げすぎない（層どうしの間は LayerGap＝300m。部屋は出口の高さに並ぶので、200m あれば足りる）
                __instance.m_zoneSize = new Vector3(z0.x * dZone, Mathf.Max(z0.y, Mathf.Min(z0.y * dZone, 200f)), z0.z * dZone);
                Plugin.Log.LogInfo($"[Everheim] ダンジョンを拡張: {__instance.gameObject.name} [深層 層{DeepLayout.GenLayer}・狙い {DeepLayout.GenTarget} 部屋] " +
                                   $"rooms {__state.MinRooms}-{__state.MaxRooms} -> {__instance.m_minRooms}-{__instance.m_maxRooms} zone {z0} -> {__instance.m_zoneSize}");
                return;
            }

            if (DungeonScaleConfig.Enabled == null || !DungeonScaleConfig.Enabled.Value || __instance == null)
                return;

            bool isCamp = __instance.m_algorithm != DungeonGenerator.Algorithm.Dungeon;
            bool applyToCamps =
                ServerConfig.GetInt("dgCamps", DungeonScaleConfig.ApplyToCamps.Value ? 1 : 0) == 1;
            if (isCamp && !applyToCamps)
                return;

            float maxMult = ServerConfig.GetFloat("dgMaxMult", DungeonScaleConfig.MaxRoomsMultiplier.Value);
            float minRatio = ServerConfig.GetFloat("dgMinRatio", DungeonScaleConfig.MinRoomsRatio.Value);
            float zoneMult = ServerConfig.GetFloat("dgZoneMult", DungeonScaleConfig.ZoneSizeMultiplier.Value);

            // 🔴 このダンジョン専用の上書きがあれば、そちらを優先する（[V-063] の土台）。
            DungeonOverrides.Entry ov = DungeonOverrides.For(__instance.gameObject.name);
            if (ov != null)
            {
                if (ov.Rooms.HasValue) maxMult = ov.Rooms.Value;
                if (ov.MinRatio.HasValue) minRatio = ov.MinRatio.Value;
                if (ov.Zone.HasValue) zoneMult = ov.Zone.Value;
            }

            __state = new State
            {
                MinRooms = __instance.m_minRooms,
                MaxRooms = __instance.m_maxRooms,
                ZoneSize = __instance.m_zoneSize,
            };

            if (maxMult > 1f)
                __instance.m_maxRooms = Mathf.Max(__instance.m_maxRooms, Mathf.CeilToInt(__instance.m_maxRooms * maxMult));

            if (minRatio > 0f)
            {
                int floor = Mathf.FloorToInt(__instance.m_maxRooms * minRatio);
                // 下限は上限を超えさせない（超えると打ち切り条件が永久に成立しないだけで害は無いが、意図が読めなくなる）。
                __instance.m_minRooms = Mathf.Clamp(
                    Mathf.Max(__instance.m_minRooms, floor), 0, __instance.m_maxRooms);
            }

            if (zoneMult > 1f)
                __instance.m_zoneSize = __instance.m_zoneSize * zoneMult;

            Plugin.Log.LogInfo(
                $"[Everheim] ダンジョンを拡張: {__instance.gameObject.name}" +
                (ov != null ? $" [上書き {ov.Match}]" : "") + " " +
                $"rooms {__state.MinRooms}-{__state.MaxRooms} -> {__instance.m_minRooms}-{__instance.m_maxRooms}" +
                (zoneMult > 1f ? $" zone {__state.ZoneSize} -> {__instance.m_zoneSize}" : ""));
        }

        private static Exception Finalizer(DungeonGenerator __instance, State __state, Exception __exception)
        {
            if (__state != null && __instance != null)
            {
                __instance.m_minRooms = __state.MinRooms;
                __instance.m_maxRooms = __state.MaxRooms;
                __instance.m_zoneSize = __state.ZoneSize;
            }
            DeepLayout.EndGen(__instance);   // 深層の並びの印を下ろす（生成の外で部屋の一覧を触らない）
            return __exception;
        }
    }

    /// <summary>
    /// 🔴 **鉱脈の数を増やす本体。**
    ///
    /// 狙い（作者の指摘・2026-09-12）:
    ///   「増やしてほしいのは**鉱脈の数**」。
    ///   部屋数を増やしても、`DG_ForestCrypt` のように**置ける限界で頭打ち**になるダンジョンがあるし、
    ///   そもそも**鉱脈を持たない部屋ばかり引けば資源は増えない**（[V-059]）。
    ///
    /// やること:
    ///   `SetupAvailableRooms`（使える部屋を並べ終えた直後）で、
    ///   **鉱脈を含む部屋の `Room::m_weight` を倍率で上げる**。
    ///   バニラの `GetWeightedRoom` がこの重みで抽選するので、**同じ部屋数でも鉱脈の数が増える**。
    ///
    /// 🔴 **累積させない。** `SetupAvailableRooms` は生成のたびに呼ばれ、`Room` は prefab の
    ///   コンポーネント（使い回される）。毎回掛けると重みが指数的に膨らむので、
    ///   **元の値を憶えておいて「元 × 倍率」を毎回入れ直す**。
    ///
    /// 🔴 `GetComponentsInChildren` は重いので、部屋ごとの鉱脈数も1回だけ数えて憶える。
    /// </summary>
    [HarmonyPatch(typeof(DungeonGenerator), "SetupAvailableRooms")]
    public static class DungeonGenerator_SetupAvailableRooms_OreWeight
    {
        // Room は prefab のコンポーネントなので、同じ参照が使い回される。
        [NoCarry] private static readonly Dictionary<Room, float> OriginalWeight = global::Everheim.Orig.Shared("DungeonScale.OriginalWeight", () => new Dictionary<Room, float>());
        private static readonly Dictionary<Room, int> ScoreCache = new Dictionary<Room, int>();

        private static void Postfix()
        {
            if (DungeonScaleConfig.Enabled == null || !DungeonScaleConfig.Enabled.Value)
                return;

            float mult = ServerConfig.GetFloat("dgResWeight", DungeonScaleConfig.ResourceRoomWeightMultiplier.Value);

            // 🔴 `SetupAvailableRooms` は静的な部屋一覧を作る処理で、どのダンジョンのものかを引数で受け取らない。
            // 直前に `Generate` が走ったダンジョンの名前を覚えておいて、それで上書きを引く。
            DungeonOverrides.Entry ov = DungeonOverrides.For(DungeonGenerator_Generate_Scale.LastGeneratorName);
            if (ov != null && ov.OreWeight.HasValue)
                mult = ov.OreWeight.Value;

            try
            {
                object rooms = AccessTools.Field(typeof(DungeonGenerator), "m_availableRooms")?.GetValue(null);
                IEnumerable list = rooms as IEnumerable;
                if (list == null)
                    return;

                // 🔴 「資源を持つか / 持たないか」の二択では効かない。
                // 黒い森の墓所は**全部屋が pickable を持っている**（5〜17個）ので、
                // 「持つ部屋を優遇」だと全部が等しく上がって何も変わらない（実測・[V-060]）。
                // ⇒ **そのダンジョンの中で資源が濃い部屋**を優遇する。基準は中央値。
                var entries = new List<KeyValuePair<Room, int>>();
                foreach (object rd in list)
                {
                    if (rd == null)
                        continue;

                    Room room = AccessTools.Field(rd.GetType(), "m_loadedRoom")?.GetValue(rd) as Room;
                    if (room == null)
                        continue;

                    int score;
                    if (!ScoreCache.TryGetValue(room, out score))
                    {
                        score = DungeonDiagnostics.CountResourceScore(room.gameObject);
                        ScoreCache[room] = score;
                    }
                    entries.Add(new KeyValuePair<Room, int>(room, score));
                }

                int total = entries.Count;
                if (total == 0)
                    return;

                var scores = new List<int>();
                for (int i = 0; i < entries.Count; i++)
                    scores.Add(entries[i].Value);
                scores.Sort();
                int median = scores[scores.Count / 2];

                int boosted = 0;
                for (int i = 0; i < entries.Count; i++)
                {
                    Room room = entries[i].Key;

                    float original;
                    if (!OriginalWeight.TryGetValue(room, out original))
                    {
                        original = room.m_weight;
                        OriginalWeight[room] = original;
                    }

                    // 元の値から入れ直す（累積を防ぐ）。
                    bool rich = entries[i].Value > median;
                    room.m_weight = rich ? original * mult : original;
                    if (rich)
                        boosted++;
                }

                if (mult > 1f && boosted > 0)
                {
                    Plugin.Log.LogInfo(
                        $"[Everheim] 資源が濃い部屋の重みを {ServerConfig.Num(mult)} 倍にした" +
                        $"（{boosted}/{total} 部屋 / 中央値 score={median}）。");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim] 部屋の重み調整に失敗した: {e.Message}");
            }
        }
    }
}
