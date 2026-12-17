using System;
using System.Globalization;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// CLLC（Smoothbrain-CreatureLevelAndLootControl）の「星」まわりを Everheim に取り込んだもの。
    ///
    /// 🔴 取り込む範囲を決めたのは **実測**（2026-09-12）。
    ///   実機 cfg 630行のうち既定と違うのは **16件だけ**で、`CreatureConfig.yml` は
    ///   **`Use creature configuration yaml = Off`** ＝ **1行も効いていない**（あのファイルは配布物の例のまま）。
    ///   ⇒ 「バイオーム別の分布表」は最初から使われていない。星の分布は
    ///      **`Difficulty = Medium` のプリセット表1枚**で決まっていた。
    ///      これが効いているので、GlobalKeys に載る大きさで済む（自作 RPC は要らない）。
    ///
    /// 既定値の出どころ（CreatureLevelControl.dll の .cctor を Mono.Cecil で読んで抽出）:
    ///   levelConfig[Difficulty.Medium]（enum は Custom=0, Very_easy=1, Easy=2, **Medium=3**, ...）
    ///     world level 0: 15, 5, 1, 0,   0
    ///     world level 1: 18, 8, 2, 0.3, 0
    ///     world level 2: 22, 10, 3, 0.5, 0.3
    ///     world level 3: 25, 12, 5, 1,   0.5
    ///     world level 4: 30, 15, 8, 3,   1
    ///     world level 5: （4と同じ）
    ///     world level 6: （4と同じ）
    ///   数字は「1星/2星/3星/4星/5星になる確率(%)」。**合計が 100 を超えない**前提で、
    ///   残り（100 − 合計）が星0の確率。CLLC 同梱 yml のドキュメントに明記されている仕様。
    ///
    /// world level の出どころ:
    ///   実機は `Second factor = BossesKilled`。CLLC の `API::GetWorldLevel` を読むと、
    ///   **eikthyr / gdking / bonemass / dragon / goblinking / queen の6体**を数えている
    ///   （= `defeated_*` の GlobalKey）。Fader は入っていない。
    ///   🔴 したがって cfg の `[5 - Age of world]` の日数（50/100/150/200）は
    ///      **BossesKilled を選んでいる間まったく効いていない**。ここは取り込まない。
    ///
    /// バニラ側の足場（すべて refs/dumps/assembly_valheim_1.0.txt で実在を確認済み）:
    ///   Character::SetLevel        Void (Int32)  : Public      ← 星の決定はここを1点で捉える
    ///   Character::GetLevel        Int32 ()      : Public
    ///   Character::IsBoss          Boolean ()    : Public
    ///   Character::IsTamed         Boolean ()    : Public
    ///   Character::SetupMaxHealth  Void ()       : Private     ← 中身は SetMaxHealth(base * level)
    ///   Character::GetMaxHealthBase Single ()    : Public
    ///   Character::SetMaxHealth    Void (Single) : Public
    ///   Attack::GetLevelDamageFactor Single ()   : Private     ← 中身は 1 + max(0, level-1) * 0.5
    ///   ZDOVars::s_level           Int32         : Public, Static
    ///   ZNetView::GetZDO / IsValid / IsOwner     : Public
    ///
    /// 🔴 なぜ CLLC のように Spawner へ Transpiler を当てないか:
    ///   CLLC が 1.0 で壊れた原因がまさに Transpiler（[V-049]）。
    ///   `Character.SetLevel` の Prefix なら **SpawnSystem / SpawnArea / CreatureSpawner /
    ///   TriggerSpawner の全経路を1点で捉えられ**、IL の形に依存しない。
    ///   「初回設定か」の判定は **ZDO にまだ level が書かれていないこと**で行う
    ///   （SetLevel 自身が ZDO へ書くので、ロード復元時は必ず値が入っている）。
    /// </summary>
    internal static class CreatureLevelsConfig
    {
        public const string Section = "40_CreatureLevels";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> StarChanceTable;
        public static ConfigEntry<int> MaxStars;
        public static ConfigEntry<int> MinStars;
        public static ConfigEntry<int> BossStars;
        public static ConfigEntry<float> HealthPerStarPercent;
        public static ConfigEntry<float> HealthPowerBase;
        public static ConfigEntry<float> DamagePerStarPercent;
        public static ConfigEntry<float> BossHealthPerStarPercent;
        public static ConfigEntry<float> BossDamagePerStarPercent;
        public static ConfigEntry<bool> WorldLevelFromBossKills;
        public static ConfigEntry<string> EventNames;
        public static ConfigEntry<string> EventTable;
        public static ConfigEntry<bool> DungeonNoScale;

        /// <summary>CLLC の Difficulty=Medium プリセット（実測値）。行が world level、列が 1〜5 星の確率(%)。</summary>
        public const string DefaultTable =
            "15,5,1,0.5,0.1|18,8,2,0.3,0|22,10,3,0.5,0.3|25,12,5,1,0.5|30,15,8,3,1|30,15,8,3,1|30,15,8,3,1";

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "星（敵レベル）の決定と倍率を Everheim が受け持つ。" +
                "🔴 CLLC を入れたまま true にすると二重に効く。CLLC を外してから使う。");

            StarChanceTable = config.Bind(
                Section, "StarChanceTable", DefaultTable,
                "星の出現確率。`|` で world level 0,1,2,… を区切り、`,` で 1星,2星,3星,4星,5星 の確率(%)を並べる。\n" +
                "合計が 100 を超えないようにする（残りが星0の確率になる）。\n" +
                "既定値は CLLC の Difficulty=Medium と同一（dll から抽出した実測値）。\n" +
                "行数が world level より少ないときは最後の行を使う。");

            MaxStars = config.Bind(
                Section, "MaxStars", 5,
                new ConfigDescription(
                    "星の上限。CLLC の `Maximum stars = Five` に相当する。" +
                    "🔴 バニラの上限は敵ごとの m_maxLevel（多くは星2）なので、ここが星5構成の実体。",
                    new AcceptableValueRange<int>(0, 10)));

            MinStars = config.Bind(
                Section, "MinStars", 0,
                new ConfigDescription(
                    "星の下限。CLLC の `Minimum stars = None` に相当する。",
                    new AcceptableValueRange<int>(0, 10)));

            BossStars = config.Bind(
                Section, "BossStars", 0,
                new ConfigDescription(
                    "ボスに付ける星の数（固定）。実機 CLLC は " +
                    "`Use creature level chances for bosses = Off` かつ `Star chances for bosses = 0,0,…` " +
                    "＝ボスは星0。",
                    new AcceptableValueRange<int>(0, 10)));

            HealthPerStarPercent = config.Bind(
                Section, "HealthPerStarPercent", 100f,
                new ConfigDescription(
                    "星1つあたりの最大HP増加(%)。バニラと同じ +100%（HP = 基礎 × レベル）。" +
                    "[V-147] で星をバニラ式に戻した（旧値 30）。",
                    new AcceptableValueRange<float>(0f, 500f)));

            // 2026-11-21 作者「ドロップは2乗で増えていくじゃん？HPも2乗で増やしてほしい。ダメージは今のままの加算+50%ずつでいいよ。」
            HealthPowerBase = config.Bind(
                Section, "HealthPowerBase", 2f,
                new ConfigDescription(
                    "0 より大きいと、ボス以外の最大HPを 基礎 × この値^星の数 にする（2 なら 星1 ×2・星2 ×4・星3 ×8・星4 ×16・星5 ×32。ドロップと同じ増え方）。" +
                    "0 なら HealthPerStarPercent の足し算に戻す。",
                    new AcceptableValueRange<float>(0f, 4f)));

            DamagePerStarPercent = config.Bind(
                Section, "DamagePerStarPercent", 50f,
                new ConfigDescription(
                    "星1つあたりの与ダメージ増加(%)。バニラと同じ +50%（Attack::GetLevelDamageFactor が " +
                    "1 + max(0, level-1) * 0.5）。[V-147] で星をバニラ式に戻した（旧値 20）。",
                    new AcceptableValueRange<float>(0f, 500f)));

            BossHealthPerStarPercent = config.Bind(
                Section, "BossHealthPerStarPercent", 1f,
                new ConfigDescription(
                    "ボスの星1つあたりの最大HP増加(%)。BossStars=0 の間は出番がない。",
                    new AcceptableValueRange<float>(0f, 500f)));

            BossDamagePerStarPercent = config.Bind(
                Section, "BossDamagePerStarPercent", 1f,
                new ConfigDescription(
                    "ボスの星1つあたりの与ダメージ増加(%)。BossStars=0 の間は出番がない。",
                    new AcceptableValueRange<float>(0f, 500f)));

            WorldLevelFromBossKills = config.Bind(
                Section, "WorldLevelFromBossKills", false,
                "（2026-11-21 作者「倒したボスの数に比例して確率を上げるのなくしたい。」で既定を false にした）world level を「撃破したボスの数」で決める（CLLC の `Second factor = BossesKilled` と同じ）。\n" +
                "false にすると world level は常に 0 ＝ 表の1行目だけを使う。\n" +
                "🔴 経過日数で上げる方式（Age_of_world）は取り込んでいない。実機が BossesKilled を選んでいて、" +
                "cfg の日数設定は1日も効いていなかったため。");

            // サーバー権威で配る（CLLC の ServerSync に相当）。
            ServerConfig.Register("lvlTable", () => StarChanceTable.Value);
            ServerConfig.Register("lvlMax", () => ServerConfig.Num(MaxStars.Value));
            ServerConfig.Register("lvlMin", () => ServerConfig.Num(MinStars.Value));
            ServerConfig.Register("lvlBoss", () => ServerConfig.Num(BossStars.Value));
            ServerConfig.Register("hpStar", () => ServerConfig.Num(HealthPerStarPercent.Value));
            ServerConfig.Register("hpPow", () => ServerConfig.Num(HealthPowerBase.Value));
            ServerConfig.Register("dmgStar", () => ServerConfig.Num(DamagePerStarPercent.Value));
            ServerConfig.Register("hpStarBoss", () => ServerConfig.Num(BossHealthPerStarPercent.Value));
            ServerConfig.Register("dmgStarBoss", () => ServerConfig.Num(BossDamagePerStarPercent.Value));
            ServerConfig.Register("wlBossKills", () => WorldLevelFromBossKills.Value ? "1" : "0");

            // 2026-11-21 作者「エイクシュル討伐後のネックの星付きの倍率を変えよう。全部星付きにして、1段ずらすのと、星4.5を1%にしよう。」
            //   エイクシュルの後に森の獣（イノシシ・ネック）が来る襲撃 army_eikthyr で湧いた敵だけ、別の表で振る。
            EventNames = config.Bind(Section, "EventNames", "army_eikthyr",
                "EventTable で星を振る襲撃の名前（カンマ区切り）。襲撃で湧いた敵だけ（SpawnSystem の eventSpawner）。");
            EventTable = config.Bind(Section, "EventTable", "78,15,5,1,1",
                "EventNames の襲撃で湧いた敵の星の確率（%・星1,星2,星3,星4,星5）。合計 100 なら全員星付き。");
            ServerConfig.Register("lvlEvN", () => EventNames.Value);
            ServerConfig.Register("lvlEvT", () => EventTable.Value);
            // 2026-11-21 作者「ダンジョン内の星付きの敵の大きさを変えるのやめよう。道が通れなくて突っかかっている。」
            DungeonNoScale = config.Bind(Section, "DungeonNoScale", true,
                "true で、ダンジョンの中（高さ 4000m より上）では、星で敵の見た目を大きくしない（バニラの LevelEffects の大きさだけ戻す・色は残す）。");
            ServerConfig.Register("lvlDgNoScale", () => DungeonNoScale.Value ? "1" : "0");
        }
    }

    /// <summary>星の抽選と倍率の計算。設定はサーバー値を優先して読む。</summary>
    internal static class CreatureLevels
    {
        /// <summary>
        /// 繁殖（Procreation）で生まれた個体は親の設定どおりのレベルで生まれる。
        /// スポーンではないので抽選し直さない。true の間は Prefix が何もしない。
        /// </summary>
        internal static bool SuppressRoll;

        /// <summary>
        /// 湧き場が要求している最低レベル（0 なら無し）。
        /// 🔴 ダンジョン内の敵に「最低1星」を保証するために、`CreatureSpawner.Spawn` の間だけ立つ
        /// （`DungeonEnemies.cs`）。これが無いと、バニラが `SetLevel(2)` で呼んだものを
        /// Everheim のテーブルが引き直して星0に戻してしまう。
        /// </summary>
        internal static int MinLevelHint;

        /// <summary>CLLC の API::GetWorldLevel が数えている6体（dll の IL から直接読んだ）。</summary>
        private static readonly string[] BossKeys =
        {
            "defeated_eikthyr",
            "defeated_gdking",
            "defeated_bonemass",
            "defeated_dragon",
            "defeated_goblinking",
            "defeated_queen",
        };

        private static string _tableRaw;
        private static float[][] _table;

        public static bool Enabled
        {
            get
            {
                return !Plugin.CllcPresent
                    && CreatureLevelsConfig.Enabled != null
                    && CreatureLevelsConfig.Enabled.Value;
            }
        }

        public static int MaxStars { get { return ServerConfig.GetInt("lvlMax", CreatureLevelsConfig.MaxStars.Value); } }
        public static int MinStars { get { return ServerConfig.GetInt("lvlMin", CreatureLevelsConfig.MinStars.Value); } }
        public static int BossStars { get { return ServerConfig.GetInt("lvlBoss", CreatureLevelsConfig.BossStars.Value); } }

        public static float HealthPerStar
        {
            get { return ServerConfig.GetFloat("hpStar", CreatureLevelsConfig.HealthPerStarPercent.Value) / 100f; }
        }

        public static float DamagePerStar
        {
            get { return ServerConfig.GetFloat("dmgStar", CreatureLevelsConfig.DamagePerStarPercent.Value) / 100f; }
        }

        public static float BossHealthPerStar
        {
            get { return ServerConfig.GetFloat("hpStarBoss", CreatureLevelsConfig.BossHealthPerStarPercent.Value) / 100f; }
        }

        public static float BossDamagePerStar
        {
            get { return ServerConfig.GetFloat("dmgStarBoss", CreatureLevelsConfig.BossDamagePerStarPercent.Value) / 100f; }
        }

        /// <summary>撃破したボスの数。CLLC の world level と同じ数え方。</summary>
        public static int GetWorldLevel()
        {
            if (ServerConfig.GetInt("wlBossKills", CreatureLevelsConfig.WorldLevelFromBossKills.Value ? 1 : 0) == 0)
                return 0;

            ZoneSystem zs = ZoneSystem.instance;
            if (zs == null)
                return 0;

            int killed = 0;
            for (int i = 0; i < BossKeys.Length; i++)
            {
                if (zs.GetGlobalKey(BossKeys[i]))
                    killed++;
            }
            return killed;
        }

        /// <summary>今湧かせている敵が、EventNames の襲撃で湧いたか（SpawnSystem.Spawn の間だけ立つ）。</summary>
        [ThreadStatic] internal static bool EventCtx;

        internal static bool IsListedEvent()
        {
            try
            {
                RandEventSystem r = RandEventSystem.instance;
                RandomEvent ev = r != null ? (r.GetActiveEvent() ?? r.GetCurrentRandomEvent()) : null;
                if (ev == null || string.IsNullOrEmpty(ev.m_name)) return false;
                string raw = ServerConfig.GetString("lvlEvN", CreatureLevelsConfig.EventNames?.Value ?? "");
                foreach (string n in raw.Split(','))
                    if (string.Equals(n.Trim(), ev.m_name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            catch { }
            return false;
        }

        private static float[] EventChances()
        {
            string raw = ServerConfig.GetString("lvlEvT", CreatureLevelsConfig.EventTable?.Value ?? "78,15,5,1,1");
            var list = new System.Collections.Generic.List<float>();
            foreach (string c in raw.Split(','))
                if (float.TryParse(c.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) list.Add(v);
            return list.Count > 0 ? list.ToArray() : new float[] { 78f, 15f, 5f, 1f, 1f };
        }

        internal static bool DungeonNoScale() => ServerConfig.GetString("lvlDgNoScale", CreatureLevelsConfig.DungeonNoScale == null || CreatureLevelsConfig.DungeonNoScale.Value ? "1" : "0") == "1";

        /// <summary>設定文字列を表に直す。文字列が変わったときだけ作り直す。</summary>
        private static float[][] Table()
        {
            string raw = ServerConfig.GetString("lvlTable", CreatureLevelsConfig.StarChanceTable.Value);
            if (raw == _tableRaw && _table != null)
                return _table;

            float[][] rows;
            try
            {
                string[] lines = raw.Split('|');
                rows = new float[lines.Length][];
                for (int i = 0; i < lines.Length; i++)
                {
                    string[] cells = lines[i].Split(',');
                    rows[i] = new float[cells.Length];
                    for (int j = 0; j < cells.Length; j++)
                    {
                        float v;
                        float.TryParse(cells[j].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
                        rows[i][j] = v;
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Everheim] StarChanceTable を読めなかったので既定値に戻す: {e.Message}");
                rows = new float[][] { new float[] { 15f, 5f, 1f, 0f, 0f } };
            }

            if (rows.Length == 0)
                rows = new float[][] { new float[] { 15f, 5f, 1f, 0f, 0f } };

            _tableRaw = raw;
            _table = rows;
            return _table;
        }

        /// <summary>
        /// 星を1回の乱数で決める。CLLC 同梱 yml のドキュメントにある仕様どおり:
        /// 「配列 [50, 20] なら 1星が50%、2星が20%、星0が残りの30%」。
        /// </summary>
        public static int RollLevel(Character character)
        {
            if (character != null && character.IsBoss())
                return Mathf.Max(0, BossStars) + 1;

            float[][] table = Table();
            int wl = Mathf.Clamp(GetWorldLevel(), 0, table.Length - 1);
            // 2026-11-24 作者「序盤で星が出すぎている」: エイクシュル前の人の近くで湧いたら、序盤の表（340_EarlySafety）で振る。
            bool early = !EventCtx && character != null && EarlySafety.NearEarly(character.transform.position);
            float[] chances = EventCtx ? EventChances() : early ? EarlySafety.StarChances() : table[wl];

            int maxStars = Mathf.Max(0, MaxStars);
            int minStars = Mathf.Clamp(MinStars, 0, maxStars);

            float roll = UnityEngine.Random.Range(0f, 100f);
            float acc = 0f;
            int stars = 0;

            for (int s = 1; s <= chances.Length && s <= maxStars; s++)
            {
                acc += chances[s - 1];
                if (roll < acc)
                {
                    stars = s;
                    break;
                }
            }

            if (stars < minStars)
                stars = minStars;

            // Character のレベルは「星の数 + 1」（星0 = level 1）。
            int level = stars + 1;

            // 🔴 湧き場が最低レベルを要求しているなら、それを下回らせない（ダンジョン内の「全員星付き」）。
            if (MinLevelHint > level)
                level = MinLevelHint;

            return level;
        }

        /// <summary>この Character の星HP倍率。星0（level 1）なら 1。</summary>
        public static float HealthFactor(Character character)
        {
            int level = character.GetLevel();
            if (level <= 1)
                return 1f;
            if (!character.IsBoss())
            {
                float pow = ServerConfig.GetFloat("hpPow", CreatureLevelsConfig.HealthPowerBase.Value);
                if (pow > 0f) return Mathf.Pow(pow, level - 1);
            }
            float perStar = character.IsBoss() ? BossHealthPerStar : HealthPerStar;
            return 1f + perStar * (level - 1);
        }

        /// <summary>この Character の星ダメージ倍率。</summary>
        public static float DamageFactor(Character character)
        {
            int level = character.GetLevel();
            if (level <= 1)
                return 1f;
            float perStar = character.IsBoss() ? BossDamagePerStar : DamagePerStar;
            return 1f + perStar * (level - 1);
        }

        /// <summary>デバッグ用。今の world level と使っている行を1行で返す。</summary>
        public static string Describe()
        {
            float[][] table = Table();
            int wl = Mathf.Clamp(GetWorldLevel(), 0, table.Length - 1);
            var sb = new StringBuilder();
            sb.Append("worldLevel=").Append(GetWorldLevel()).Append(" row=[");
            for (int i = 0; i < table[wl].Length; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(ServerConfig.Num(table[wl][i]));
            }
            sb.Append("] maxStars=").Append(MaxStars);
            return sb.ToString();
        }
    }

    /// <summary>
    /// 星を決める唯一の場所。
    /// スポーン経路（SpawnSystem / SpawnArea / CreatureSpawner / TriggerSpawner）は
    /// どれも最終的にここへ来るので、1点で全部を捉えられる。
    ///
    /// 🔴 初回設定かどうかは **ZDO に level が書かれているか**で判定する。
    /// `Character.SetLevel` 自身が ZDO へ書くので、既存個体のロード復元では必ず値が入っている
    /// ＝ 既に生きている敵の星を後から変えてしまう事故が起きない。
    /// </summary>
    [HarmonyPatch(typeof(Character), nameof(Character.SetLevel))]
    public static class Character_SetLevel_RollStars
    {
        private static void Prefix(Character __instance, ref int level, ZNetView ___m_nview)
        {
            if (!CreatureLevels.Enabled || CreatureLevels.SuppressRoll)
                return;

            if (__instance == null || __instance is Player)
                return;

            // 所有者だけが決める。他人の敵のレベルを勝手に振り直さない。
            if (___m_nview == null || !___m_nview.IsValid() || !___m_nview.IsOwner())
                return;

            ZDO zdo = ___m_nview.GetZDO();
            if (zdo == null)
                return;

            // 既に星が決まっている個体（ロード復元・再設定）は触らない。
            // level は必ず 1 以上なので -1 は「未設定」を安全に表せる。
            if (zdo.GetInt(ZDOVars.s_level, -1) != -1)
                return;

            // テイム済みの個体は繁殖・手懐けの結果なので抽選しない。
            if (__instance.IsTamed())
                return;

            level = CreatureLevels.RollLevel(__instance);
        }
    }

    /// <summary>
    /// 繁殖で生まれた子は「親の設定どおりのレベル」で生まれる（Procreation::m_minOffspringLevel）。
    /// スポーンではないので抽選し直さない。
    /// </summary>
    [HarmonyPatch(typeof(Procreation), "Procreate")]
    public static class Procreation_Procreate_SuppressRoll
    {
        private static void Prefix()
        {
            CreatureLevels.SuppressRoll = true;
        }

        // Finalizer なら途中で例外が飛んでもフラグが立ちっぱなしにならない。
        private static Exception Finalizer(Exception __exception)
        {
            CreatureLevels.SuppressRoll = false;
            return __exception;
        }
    }

    /// <summary>
    /// 星あたりのHP。バニラは `SetMaxHealth(GetMaxHealthBase() * level)` ＝ 星ごとに +100%。
    /// Postfix で計算し直すだけで済むので、CLLC のような Transpiler は要らない。
    /// </summary>
    [HarmonyPatch(typeof(Character), "SetupMaxHealth")]
    public static class Character_SetupMaxHealth_StarFactor
    {
        private static void Postfix(Character __instance)
        {
            if (!CreatureLevels.Enabled)
                return;

            if (__instance == null || __instance is Player)
                return;

            int level = __instance.GetLevel();
            if (level <= 1)
                return;

            __instance.SetMaxHealth(__instance.GetMaxHealthBase() * CreatureLevels.HealthFactor(__instance));
        }
    }

    /// <summary>
    /// 星あたりの与ダメージ。バニラは `1 + max(0, level-1) * 0.5` ＝ 星ごとに +50%。
    /// </summary>
    [HarmonyPatch(typeof(Attack), "GetLevelDamageFactor")]
    public static class Attack_GetLevelDamageFactor_StarFactor
    {
        private static void Postfix(ref float __result, Humanoid ___m_character)
        {
            if (!CreatureLevels.Enabled)
                return;

            if (___m_character == null || ___m_character is Player)
                return;

            __result = CreatureLevels.DamageFactor(___m_character);
        }
    }

    /// <summary>
    /// 🔴 バニラの湧かせる側（SpawnSystem.Spawn・CreatureSpawner.Spawn・SpawnArea.SpawnOne）は、バニラの抽選で星が付いたとき
    /// （i &gt; 1）だけ SetLevel を呼ぶ（1.0 を逆コンパイルして確かめた・2026-11-21）。
    /// 星の抽選（Character_SetLevel_RollStars）は SetLevel の入口にあるので、バニラで星0になった敵（大半）には一度も回らず、
    /// 星5までの表がほとんど効いていなかった（作者「敵の星付きが5までになる自作API効果をなしていないです！修正」）。
    /// → 湧かせる関数の間に生まれた敵を控え、湧かせ終わったとき、まだ ZDO に level が無い（SetLevel が呼ばれなかった）敵にも
    ///   SetLevel を呼んで抽選を回す。level の値は前置きで振り直されるので、ここで渡す 1 は使われない。
    /// </summary>
    internal static class SpawnRoll
    {
        [ThreadStatic] private static System.Collections.Generic.List<Character> _born;
        internal static int Depth;

        internal static void Begin()
        {
            if (_born == null) _born = new System.Collections.Generic.List<Character>();
            if (Depth++ == 0) _born.Clear();
        }

        internal static void Born(Character c)
        {
            if (Depth > 0 && c != null && !(c is Player)) _born.Add(c);
        }

        internal static void End()
        {
            if (Depth <= 0) return;
            if (--Depth > 0) return;
            if (_born == null || _born.Count == 0 || !CreatureLevels.Enabled) { _born?.Clear(); return; }
            int rolled = 0;
            foreach (Character c in _born)
            {
                try
                {
                    if (c == null || c.IsTamed()) continue;
                    ZNetView nv = c.GetComponent<ZNetView>();
                    if (nv == null || !nv.IsValid() || !nv.IsOwner()) continue;
                    if (nv.GetZDO().GetInt(ZDOVars.s_level, -1) != -1) continue;   // バニラが SetLevel を呼んだ＝抽選済み
                    c.SetLevel(1);   // 前置き（Character_SetLevel_RollStars）が表で振り直す
                    rolled++;
                }
                catch (Exception e) { FirstN.Log("lvl_spawnroll", 3, "[Everheim/星] 湧いた敵の抽選で落ちた: " + e.Message); }
            }
            _born.Clear();
            if (rolled > 0) FirstN.Log("lvl_spawnroll_ok", 5, $"[Everheim/星] バニラで星0だった敵にも抽選を回した（{rolled} 体）");
        }
    }

    [HarmonyPatch(typeof(Character), "Awake")]
    public static class Character_Awake_SpawnRoll
    {
        private static void Postfix(Character __instance) { SpawnRoll.Born(__instance); }
    }

    [HarmonyPatch(typeof(SpawnSystem), "Spawn")]
    public static class SpawnSystem_Spawn_SpawnRoll
    {
        private static void Prefix(bool eventSpawner)
        {
            SpawnRoll.Begin();
            CreatureLevels.EventCtx = eventSpawner && CreatureLevels.IsListedEvent();
        }

        private static void Finalizer()
        {
            try
            {
                bool ev = CreatureLevels.EventCtx;
                SpawnRoll.End();
                if (ev) FirstN.Log("lvl_event", 5, "[Everheim/星] 襲撃の敵を襲撃用の表で振った");
            }
            finally { CreatureLevels.EventCtx = false; }
        }
    }

    /// <summary>ダンジョンの中では、星で見た目を大きくしない（色は残す）。</summary>
    [HarmonyPatch(typeof(LevelEffects), nameof(LevelEffects.SetupLevelVisualization))]
    public static class LevelEffects_DungeonNoScale
    {
        private static void Prefix(LevelEffects __instance, out Vector3 __state) => __state = __instance.transform.localScale;

        private static void Postfix(LevelEffects __instance, Vector3 __state)
        {
            try
            {
                if (__instance.transform.position.y < 4000f || !CreatureLevels.DungeonNoScale()) return;
                if (__instance.transform.localScale == __state) return;
                __instance.transform.localScale = __state;
                FirstN.Log("lvl_dg_scale", 3, $"[Everheim/星] ダンジョンの中なので {__instance.name} の大きさを戻した");
            }
            catch (Exception e) { FirstN.Log("lvl_dg_scale_err", 2, "[Everheim/星] 大きさを戻す途中で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(CreatureSpawner), "Spawn")]
    public static class CreatureSpawner_Spawn_SpawnRoll
    {
        private static void Prefix() { SpawnRoll.Begin(); }
        private static void Finalizer() { SpawnRoll.End(); }
    }

    [HarmonyPatch(typeof(SpawnArea), "SpawnOne")]
    public static class SpawnArea_SpawnOne_SpawnRoll
    {
        private static void Prefix() { SpawnRoll.Begin(); }
        private static void Finalizer() { SpawnRoll.End(); }
    }
}
