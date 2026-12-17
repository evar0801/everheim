using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ダンジョンの中の敵に**最低の星数**を保証する（作者の要望・2026-09-12）。
    ///
    /// 🔴 **バニラに公式の蛇口があった**（[V-041] の「mod で作る前にバニラを見る」がまた当たった）。
    ///
    /// <code>
    ///   Location::m_enemyMinLevelOverride  Int32  : Public   ← 最低レベルの上書き
    ///   Location::m_enemyMaxLevelOverride  Int32  : Public
    ///   Location::m_enemyLevelUpOverride   Single : Public
    ///   Location::m_excludeEnemyLevelOverrideGroups List&lt;Int32&gt; : Public
    ///   Location::m_generator              DungeonGenerator : Public   ← ダンジョンかどうか
    /// </code>
    ///
    /// `CreatureSpawner::Spawn` の IL（実物）:
    /// <code>
    ///   int minLevel = m_minLevel, maxLevel = m_maxLevel;
    ///   float chance = m_levelupChance;
    ///   if (m_location != null &amp;&amp; !m_location.m_excludeEnemyLevelOverrideGroups.Contains(m_spawnGroupID)) {
    ///       if (m_location.m_enemyMinLevelOverride &gt;= 0) minLevel = m_location.m_enemyMinLevelOverride;
    ///       if (m_location.m_enemyMaxLevelOverride &gt;= 0) maxLevel = m_location.m_enemyMaxLevelOverride;
    ///       if (m_location.m_enemyLevelUpOverride  &gt;= 0) chance   = m_location.m_enemyLevelUpOverride;
    ///   }
    ///   int level = minLevel;
    ///   while (level &lt; maxLevel &amp;&amp; Random.Range(0,100) &lt;= GetLevelUpChance(pos, chance)) level++;
    ///   if (level &gt; 1) character.SetLevel(level);     // 🔴 星0 だと SetLevel を呼ばない
    /// </code>
    ///
    /// ⇒ **`m_enemyMinLevelOverride` を 2（＝星1）にすれば、ダンジョンの敵は必ず星付きで湧く。**
    ///    Harmony で星を書き換える必要はない。バニラの抽選にそのまま乗る。
    ///
    /// 🔴 **ここで [V-054] の穴も見つかった。**
    ///    `if (level &gt; 1)` のせいで、**バニラが星0を出した敵には `SetLevel` が呼ばれない**。
    ///    Everheim の星抽選は `Character.SetLevel` の Prefix に置いてあるので、
    ///    **星0の敵には Everheim のテーブルが適用されていなかった**。
    ///    ダンジョン内はこの mod で最低レベルを上げるので解決するが、
    ///    **地上のランダム湧きには穴が残っている**（`SpawnSystem::Spawn` も同じ `level &gt; 1` を持つ）。
    ///    → `DECISIONS.md` の未解決に記録した。
    /// </summary>
    internal static class DungeonEnemiesConfig
    {
        public const string Section = "44_DungeonEnemies";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<int> MinStars;
        public static ConfigEntry<bool> ApplyToCamps;
        public static ConfigEntry<int> SpawnCap;
        public static ConfigEntry<float> SpawnCapRadius;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "ダンジョン内の敵に最低の星数を保証する。" +
                "🔴 **新しく生成されるロケーションにだけ効く**（既存のものは湧き場の設定が焼かれている）。");

            MinStars = config.Bind(
                Section, "MinStars", 1,
                new ConfigDescription(
                    "ダンジョン内の敵の**最低の星数**。1 なら「全員1星以上」。\n" +
                    "0 で無効（バニラのまま）。\n" +
                    "🔴 内部のレベルは「星の数 + 1」なので、1 星 = `m_enemyMinLevelOverride = 2`。",
                    new AcceptableValueRange<int>(0, 5)));

            ApplyToCamps = config.Bind(
                Section, "ApplyToCamps", false,
                "地上のキャンプ（フューリング村・ドラウグル村など `Algorithm` が CampGrid / CampRadial）" +
                "にも適用するか。🔴 既定 false（「ダンジョンの中」の話なので）。");

            SpawnCap = config.Bind(
                Section, "SpawnCap", 16,
                new ConfigDescription(
                    "ダンジョンの中（高さ 4000m より上）の湧き場は、SpawnCapRadius の内に生きている敵がこの数以上いれば湧かせない（減れば湧く）。0 で無効。\n" +
                    "43_DungeonScale で部屋を 3 倍にした洞窟は湧き場も 3 倍になり、40m の内に湧き場が 30〜60・生き物が 130 前後になって重かった（2026-12-06）。",
                    new AcceptableValueRange<int>(0, 200)));
            SpawnCapRadius = config.Bind(
                Section, "SpawnCapRadius", 40f,
                new ConfigDescription("SpawnCap で数える距離（m・湧き場から）。", new AcceptableValueRange<float>(5f, 200f)));

            ServerConfig.Register("deMinStars", () => ServerConfig.Num(MinStars.Value));
            ServerConfig.Register("deSpawnCap", () => ServerConfig.Num(SpawnCap.Value));
            ServerConfig.Register("deSpawnCapR", () => ServerConfig.Num(SpawnCapRadius.Value));
            ServerConfig.Register("deCamps", () => ApplyToCamps.Value ? "1" : "0");
        }
    }

    /// <summary>
    /// ロケーションが立ち上がった時点で、ダンジョンなら最低レベルを上書きする。
    /// 🔴 `m_enemyMinLevelOverride` は **-1 が「上書きしない」**（`>= 0` で採用される）。
    /// </summary>
    [HarmonyPatch(typeof(Location), "Awake")]
    public static class Location_Awake_MinStars
    {
        private static void Postfix(Location __instance)
        {
            if (DungeonEnemiesConfig.Enabled == null || !DungeonEnemiesConfig.Enabled.Value)
                return;

            if (__instance == null)
                return;

            // 🔴 [V-064] で見つかった穴の修正（2026-09-12）。
            //    以前はここで `m_generator == null` なら打ち切っていた。
            //    ところが実測の結果、**灰の地の城砦・モルゲン洞窟・巨人の骸骨は
            //    `DungeonGenerator` を持たない静的な建造物**だった（部屋を組み立てていない）。
            //    ⇒ 打ち切っていたせいで、作者の「城砦は全員2星以上」が**効いていなかった**。
            //    生成器が無くても `Location` 自身の名前で上書きを引けるようにする。
            DungeonGenerator gen = __instance.m_generator;

            if (gen != null)
            {
                bool isCamp = gen.m_algorithm != DungeonGenerator.Algorithm.Dungeon;
                bool applyToCamps =
                    ServerConfig.GetInt("deCamps", DungeonEnemiesConfig.ApplyToCamps.Value ? 1 : 0) == 1;
                if (isCamp && !applyToCamps)
                    return;
            }

            int minStars = ServerConfig.GetInt("deMinStars", DungeonEnemiesConfig.MinStars.Value);

            // 🔴 このダンジョン専用の上書きがあれば優先する（灰の地の城砦だけ2星、など）。
            //    生成器があればその名前で、無ければロケーション自身の名前で引く。
            DungeonOverrides.Entry ov = DungeonOverrides.For(
                gen != null ? gen.gameObject.name : __instance.gameObject.name);

            // 生成器の名前で当たらなかったときは、ロケーション名でもう一度試す
            // （`DG_Cave` と `Cave_forest` のように名前が別なことがある）。
            if (ov == null && gen != null)
                ov = DungeonOverrides.For(__instance.gameObject.name);

            if (ov != null && ov.MinStars.HasValue)
                minStars = ov.MinStars.Value;
            else if (gen == null)
                // 🔴 生成器を持たない建造物（城砦など）は「ダンジョンの中」とは限らない。
                //    名指しで minStars を書いたときだけ効かせる（地上の廃墟を巻き込まないため）。
                return;

            if (minStars <= 0)
                return;

            int minLevel = minStars + 1;   // 内部レベルは「星 + 1」
            if (__instance.m_enemyMinLevelOverride >= minLevel)
                return;                    // 元からもっと高いなら触らない

            __instance.m_enemyMinLevelOverride = minLevel;
            FirstN.Log("44", 5, $"[Everheim] 44_DungeonEnemies: {__instance.gameObject.name} の最低星を {minStars} にした");
        }
    }

    /// <summary>
    /// 湧き場が「最低レベル」を要求している間、Everheim の星抽選もそれを下限として尊重する。
    ///
    /// 🔴 これが無いと、バニラが `minLevel=2` で呼んだ `SetLevel(2)` を
    /// Everheim の Prefix が自分のテーブルで引き直し、**星0に戻してしまう**。
    /// </summary>
    [HarmonyPatch(typeof(CreatureSpawner), "Spawn")]
    public static class CreatureSpawner_Spawn_MinLevelHint
    {
        private static void Prefix(Location ___m_location, int ___m_spawnGroupID)
        {
            CreatureLevels.MinLevelHint = 0;

            if (___m_location == null)
                return;

            // バニラ自身が除外しているグループは尊重する（ボス部屋など）。
            if (___m_location.m_excludeEnemyLevelOverrideGroups != null &&
                ___m_location.m_excludeEnemyLevelOverrideGroups.Contains(___m_spawnGroupID))
                return;

            if (___m_location.m_enemyMinLevelOverride > 0)
                CreatureLevels.MinLevelHint = ___m_location.m_enemyMinLevelOverride;
        }

        private static Exception Finalizer(Exception __exception)
        {
            CreatureLevels.MinLevelHint = 0;
            return __exception;
        }
    }

    /// <summary>
    /// ダンジョンの中の湧き場の数の上限（2026-12-06・作者「ダンジョンの異常なラグはどうなった？」）。
    /// 根（段A＝本番の保存の写し・段B＝DungeonScale）: 43_DungeonScale の上書き `DG_Cave: rooms=3` と下限 0.95 で、山の洞窟は
    ///   バニラの 3〜64 部屋が 182〜192 部屋になり（ログ「rooms 3-64 -> 182-192」）、湧き場も同じ割合で増える。ヒルディルの洞窟 217 部屋・山の洞窟 195 部屋の
    ///   2つで、半径 200m に Spawner_Ulv 147・Spawner_Cultist_Hildir 126。湧き場は1つに1体を持つので、そのまま同時に生きている数になる。
    /// 作り: バニラの CreatureSpawner.UpdateSpawner（ilspycmd で読んだ）は、湧かせた敵が生きていなければ、人が近いときに Spawn か組みの SpawnWeighted を呼ぶ。
    ///   その前に、湧かせた敵がもう居ない湧き場だけ、近くに生きている敵の数を数え、上限以上なら今回は湧かせない（次の見回りでまた試す）。
    ///   湧かせた敵がまだ生きている湧き場はバニラのまま通す（生きている時刻 s_aliveTime の記録を崩さない）。部屋の数（大きさ）は変えない。
    ///   湧き場を動かすのは ZDO の持ち主（たいてい近くの友人の端末）なので、端末とサーバーの両方の dll で効く。
    /// </summary>
    internal static class DungeonSpawnCap
    {
        internal const float MinY = 4000f;
        internal static int Skipped;

        /// <summary>湧かせないか（純粋な判断・ValueCheck で試す）。y＝湧き場の高さ・nearAlive＝半径の内に生きている敵・hasLiving＝この湧き場の敵がまだ生きている。</summary>
        internal static bool Skip(float y, int nearAlive, int cap, bool hasLiving) =>
            cap > 0 && y > MinY && !hasLiving && nearAlive >= cap;

        internal static int CountAlive(Vector3 p, float radius)
        {
            float r2 = radius * radius;
            int n = 0;
            foreach (Character c in Character.GetAllCharacters())
            {
                if (c == null || c.IsPlayer() || c.IsDead() || c.IsTamed()) continue;
                if ((c.transform.position - p).sqrMagnitude < r2) n++;
            }
            return n;
        }
    }

    [HarmonyPatch(typeof(CreatureSpawner), "UpdateSpawner")]
    internal static class DungeonSpawnCap_UpdateSpawner
    {
        private static bool Prefix(CreatureSpawner __instance, ZNetView ___m_nview)
        {
            try
            {
                if (__instance == null || ___m_nview == null || !___m_nview.IsValid() || !___m_nview.IsOwner()) return true;
                Vector3 p = __instance.transform.position;
                if (p.y <= DungeonSpawnCap.MinY) return true;
                int cap = ServerConfig.GetInt("deSpawnCap", DungeonEnemiesConfig.SpawnCap?.Value ?? 0);
                if (cap <= 0) return true;
                ZDOID id = ___m_nview.GetZDO().GetConnectionZDOID(ZDOExtraData.ConnectionType.Spawned);
                bool living = !id.IsNone() && ZDOMan.instance != null && ZDOMan.instance.GetZDO(id) != null;
                if (living) return true;
                float r = ServerConfig.GetFloat("deSpawnCapR", DungeonEnemiesConfig.SpawnCapRadius?.Value ?? 40f);
                if (!DungeonSpawnCap.Skip(p.y, DungeonSpawnCap.CountAlive(p, r), cap, living)) return true;
                DungeonSpawnCap.Skipped++;
                FirstN.Log("de_cap", 3, $"[Everheim] ダンジョンの湧き場: {r:0}m の内に敵が {cap} 体以上いるので湧かせない（この起動で {DungeonSpawnCap.Skipped} 回目）");
                return false;
            }
            catch (Exception e)
            {
                FirstN.Log("de_cap_ex", 3, $"[Everheim] ダンジョンの湧き場の上限で例外（バニラのまま湧かせる）: {e.Message}");
                return true;
            }
        }
    }
    /// <summary>
    /// 卵（EggHatch・汚染された鉱山の SeekerEgg）にも同じ上限を掛ける（2026-12-06・作者「なんか、ほんとにダンジョンだけ異常な感じです。最近では汚染された鉱山かな？」）。
    /// バニラの EggHatch.CheckSpawn（ilspycmd で読んだ）は、持ち主の機械で1秒ごとに、5m 以内に人がいれば孵して卵を消す。湧き場（CreatureSpawner）を通らないので、
    /// 上の上限だけでは抑えられない。近くに生きている敵が上限以上なら今回は孵さない（卵は残り、減れば孵る）。
    /// </summary>
    [HarmonyPatch(typeof(EggHatch), "CheckSpawn")]
    internal static class DungeonSpawnCap_EggHatch
    {
        private static bool Prefix(EggHatch __instance, ZNetView ___m_nview)
        {
            try
            {
                if (__instance == null || ___m_nview == null || !___m_nview.IsValid() || !___m_nview.IsOwner()) return true;
                Vector3 p = __instance.transform.position;
                if (p.y <= DungeonSpawnCap.MinY) return true;
                int cap = ServerConfig.GetInt("deSpawnCap", DungeonEnemiesConfig.SpawnCap?.Value ?? 0);
                if (cap <= 0) return true;
                float r = ServerConfig.GetFloat("deSpawnCapR", DungeonEnemiesConfig.SpawnCapRadius?.Value ?? 40f);
                if (!DungeonSpawnCap.Skip(p.y, DungeonSpawnCap.CountAlive(p, r), cap, false)) return true;
                DungeonSpawnCap.Skipped++;
                FirstN.Log("de_cap_egg", 3, $"[Everheim] ダンジョンの卵: {r:0}m の内に敵が {cap} 体以上いるので孵さない（この起動で {DungeonSpawnCap.Skipped} 回目）");
                return false;
            }
            catch (Exception e)
            {
                FirstN.Log("de_cap_egg_ex", 3, $"[Everheim] ダンジョンの卵の上限で例外（バニラのまま孵す）: {e.Message}");
                return true;
            }
        }
    }
}
