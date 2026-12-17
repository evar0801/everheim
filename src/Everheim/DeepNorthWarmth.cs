using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 180_DeepNorth — 極北の「寒さは時計」（設計 docs/design/deepnorth_warmth.md・DECISIONS を「寒さは時計」で Grep）。
    ///
    /// 壊す当たり前: 「寒さはマント・蜂蜜酒（氷の耐性）で消える」。
    ///   ・極北の中では体温（0〜100%）が下がり続ける。氷の耐性は下がるのを遅くするだけで、止めない。
    ///   ・戻る: 火のそば（Heat の EffectArea＝焚き火・かまど・火鉢）／湯船（WarmCozyArea）／温かい料理を食べる／敵に攻撃を当てる。
    ///   ・下がり方が変わる: 天気（吹雪は速い）・夜・濡れ（速い）・屋根の下（遅い）。ダンジョンの中は下がらない。氷のダメージを受けると一気に下がる。
    ///   ・4割を切ると「寒さ」、0 で「凍結」。どちらもバニラの状態効果をそのまま使う（効き目の数字はバニラのまま）。
    ///     付け外しには幅を持たせる（寒さを外すのは線＋5%、凍結を外すのは 5%）。線のまわりで行き来して開始の文言が出続けないように。
    ///   ・極北の外では体温は戻っていくだけ。死んだら 100% に戻る。
    ///
    /// 仕組み:
    ///   ・`Player.UpdateEnvStatusEffects` は本人の端末でだけ呼ばれる（`Player.FixedUpdate` の IsOwner・m_localPlayer の枝の中の UpdateStats）。
    ///     極北の中でだけ前置きで元を飛ばし、元と同じ順で 濡れ・屋根・火・休息 を当てたうえで、寒さと凍結だけを体温で決める。
    ///     （元をそのまま走らせて後から直すと、元が外した寒さを毎フレーム付け直すことになり、開始の文言が出続ける）
    ///     元の手順は 2026-10-29 のゲーム（assembly_valheim.dll を ilspycmd で逆コンパイル）を読み、同じ順で書き直した（THIRD_PARTY_NOTICES.md）。ゲームの更新で元が変わったら、ここも見直す。
    ///     極北の端でバイオームが行き来しても揺れないよう、極北を出てから 5 秒は極北の扱いを続ける。
    ///     例外が出たら、そのセッションの残りはバニラの寒さに戻す（毎フレーム落ち続けない）。
    ///   ・攻撃を当てた: `Character.Damage(HitData)` は攻撃した側の端末で呼ばれ、RPC で相手の持ち主へ送られる。後置きで、攻撃者が自分のときだけ数える。
    ///   ・氷を浴びた: `SE_Frost.AddDamage(float)` は受けた側の端末で、耐性・防御・難易度が掛かった後の氷の量で呼ばれる
    ///     （docs/knowledge/仕組み/氷ダメージはどう入るのか（属性ごとの適用経路・耐性・減速の式）.md §2）。
    ///   ・温かい料理: 食べ物の prefab 名に「スープ・シチュー・焼き物」などの語が入っているもの（大鍋のジャム・干し肉・アイスは入らない）と、
    ///     調理台・オーブンなど CookingStation が焼き上げる食べ物。起動後に ObjectDB と ZNetScene から集める（mod の料理も入る）。
    ///   ・寒さに強いマント（状態効果に ColdResistance の印があるもの）は、氷に「強い」として数える。バニラの 1.0 はこの印をどこでも読んでいない。
    ///   ・天気の名前は 1.0 の極北の環境名（Twilight_Snow・Twilight_Clear・Twilight_SnowStorm）。ゲームの資材 SoftRef/Bundles/d59cfac の
    ///     LocationList から読んだ（2026-10-30）。自己検査が、表の名前がゲームの天気にあるかを数える。
    ///   ・体温は Player.m_customData に置き、`Player.Save` の直前にも書く（キャラクターのセーブに残る）。値はサーバーから配る（ServerConfig）。
    /// </summary>
    internal static class DeepNorthConfig
    {
        public const string Section = "180_DeepNorth";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> MinutesNone;
        public static ConfigEntry<float> MinutesSlight;
        public static ConfigEntry<float> MinutesResistant;
        public static ConfigEntry<float> MinutesVeryResistant;
        public static ConfigEntry<float> MinutesImmune;
        public static ConfigEntry<string> Weather;
        public static ConfigEntry<float> Night;
        public static ConfigEntry<float> Wet;
        public static ConfigEntry<float> Shelter;
        public static ConfigEntry<float> FireSeconds;
        public static ConfigEntry<float> CozySeconds;
        public static ConfigEntry<float> OutsideSeconds;
        public static ConfigEntry<float> ColdBelow;
        public static ConfigEntry<float> WarmFood;
        public static ConfigEntry<string> WarmWords;
        public static ConfigEntry<string> WarmFoodExtra;
        public static ConfigEntry<string> WarmFoodExclude;
        public static ConfigEntry<float> HitPer100;
        public static ConfigEntry<float> HitPerSecond;
        public static ConfigEntry<float> FrostChill;
        public static ConfigEntry<bool> SelfCheck;

        public const string DefaultWeather = "Twilight_SnowStorm=1.5,Twilight_Snow=1,Twilight_Clear=0.8";
        public const string DefaultWarmWords =
            "Soup,Stew,Broth,Porridge,Oatmeal,Omelette,Pudding,Medley,Kebab,Skewer,Grill,Sauce,Mashed,Meatball,Pulled,Pancake,Sausage,Cooked,Baked,Roast,Pie,Feast";

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、極北の中だけ「体温」が下がり続ける（マント・蜂蜜酒は下がるのを遅くするだけ）。false でバニラの寒さに戻す。");
            MinutesNone = config.Bind(Section, "MinutesWithoutResistance", 8f,
                "氷の耐性が無いとき、体温が 100% から 0% になるまでの分（屋外・乾いている・昼・ふつうの雪の天気）。" +
                "バニラは耐性が無いと極北に入った瞬間から凍結する。");
            MinutesSlight = config.Bind(Section, "MinutesSlightlyResistant", 15f,
                "氷に少し強いとき（SlightlyResistant）の分。");
            MinutesResistant = config.Bind(Section, "MinutesResistant", 25f,
                "氷に強いとき（Resistant。凍結耐性蜂蜜酒・狼やロックスのマントなど）の分。寒さに強いマント（ColdResistance の印）もここに数える。" +
                "バニラはこれで寒さが消える。");
            MinutesVeryResistant = config.Bind(Section, "MinutesVeryResistant", 40f,
                "氷にとても強いとき（VeryResistant）の分。");
            MinutesImmune = config.Bind(Section, "MinutesImmune", 60f,
                "氷が効かないとき（Immune）の分。それでも下がる（止まる手段は火・湯船・料理・戦い）。");
            Weather = config.Bind(Section, "WeatherMultipliers", DefaultWeather,
                "天気の名前=下がる速さの倍率 をカンマ区切りで。名前は EnvMan の環境名。1.0 の極北の天気は Twilight_Snow（重み1）・" +
                "Twilight_Clear（1）・Twilight_SnowStorm（0.5）の3つ（ゲームの資材から読んだ）。表に無い天気は 1。");
            Night = config.Bind(Section, "NightMultiplier", 1.25f, "夜の間、下がる速さに掛ける倍率。");
            Wet = config.Bind(Section, "WetMultiplier", 1.5f, "濡れている間、下がる速さに掛ける倍率。");
            Shelter = config.Bind(Section, "ShelterMultiplier", 0.25f, "屋根の下（バニラの「避難場所」）にいる間、下がる速さに掛ける倍率。");
            FireSeconds = config.Bind(Section, "FireSecondsToFull", 30f, "火のそばで体温が 0% から 100% に戻るまでの秒数。");
            CozySeconds = config.Bind(Section, "CozySecondsToFull", 20f, "湯船（WarmCozyArea）で体温が 0% から 100% に戻るまでの秒数。");
            OutsideSeconds = config.Bind(Section, "OutsideSecondsToFull", 60f, "極北の外で体温が 0% から 100% に戻るまでの秒数。");
            ColdBelow = config.Bind(Section, "ColdBelowPercent", 40f,
                "体温がこの % を切ると「寒さ」（バニラの状態効果）。外れるのはこの % ＋5 まで戻ったとき。0% で「凍結」（外れるのは 5% まで戻ったとき）。");
            WarmFood = config.Bind(Section, "WarmFoodPercent", 30f, "温かい料理を1つ食べると戻る体温（%）。");
            WarmWords = config.Bind(Section, "WarmFoodWords", DefaultWarmWords,
                "食べ物の prefab 名にこの語（カンマ区切り・大文字と小文字は区別しない）が入っていれば「温かい料理」。" +
                "名前に Uncooked を含むもの・Raw で始まるものは入れない。調理台・オーブンなど焼き上げる台（CookingStation）の料理はいつも入る。");
            WarmFoodExtra = config.Bind(Section, "WarmFoodExtra", "",
                "上の決まりで拾えない温かい料理の prefab 名（カンマ区切り）。");
            WarmFoodExclude = config.Bind(Section, "WarmFoodExclude", "",
                "上の決まりで拾われてしまう冷たい物の prefab 名（カンマ区切り）。ここに並べたものは温かい料理にしない。");
            HitPer100 = config.Bind(Section, "HitWarmthPer100Damage", 0.5f,
                "敵に攻撃を当てたとき、ダメージ 100 あたりに戻る体温（%）。耐性が掛かる前の値で数える。");
            HitPerSecond = config.Bind(Section, "HitWarmthPerSecondMax", 1.5f,
                "攻撃で戻る体温の、1秒あたりの上限（%）。範囲攻撃で何体も殴っても、これ以上は戻らない。");
            FrostChill = config.Bind(Section, "FrostChillFactor", 2f,
                "氷のダメージを受けたときに下がる体温＝ 受けた氷の量 ÷ 最大 HP × 100% × この倍率。0 で下がらない。");
            SelfCheck = config.Bind(Section, "SelfCheck", false,
                "検証専用。専用サーバー（複製）でだけ走る。体温の計算・温かい料理の一覧・天気の名前・当て先を確かめて `[DeepNorthCheck] PASS …` の形でログに出す。\n" +
                "🔴 実運用では false のままにする（クライアントでは true でも走らない）。");

            ServerConfig.Register("dnwOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("dnM0", () => ServerConfig.Num(MinutesNone.Value));
            ServerConfig.Register("dnM1", () => ServerConfig.Num(MinutesSlight.Value));
            ServerConfig.Register("dnM2", () => ServerConfig.Num(MinutesResistant.Value));
            ServerConfig.Register("dnM3", () => ServerConfig.Num(MinutesVeryResistant.Value));
            ServerConfig.Register("dnM4", () => ServerConfig.Num(MinutesImmune.Value));
            ServerConfig.Register("dnWx", () => Weather.Value);
            ServerConfig.Register("dnNt", () => ServerConfig.Num(Night.Value));
            ServerConfig.Register("dnWet", () => ServerConfig.Num(Wet.Value));
            ServerConfig.Register("dnSh", () => ServerConfig.Num(Shelter.Value));
            ServerConfig.Register("dnFire", () => ServerConfig.Num(FireSeconds.Value));
            ServerConfig.Register("dnCozy", () => ServerConfig.Num(CozySeconds.Value));
            ServerConfig.Register("dnOut", () => ServerConfig.Num(OutsideSeconds.Value));
            ServerConfig.Register("dnCold", () => ServerConfig.Num(ColdBelow.Value));
            ServerConfig.Register("dnFood", () => ServerConfig.Num(WarmFood.Value));
            ServerConfig.Register("dnWw", () => WarmWords.Value);
            ServerConfig.Register("dnFx", () => WarmFoodExtra.Value);
            ServerConfig.Register("dnFxx", () => WarmFoodExclude.Value);
            ServerConfig.Register("dnHit", () => ServerConfig.Num(HitPer100.Value));
            ServerConfig.Register("dnHitS", () => ServerConfig.Num(HitPerSecond.Value));
            ServerConfig.Register("dnChill", () => ServerConfig.Num(FrostChill.Value));
        }

        public static bool IsOn() { return Enabled != null && ServerConfig.GetInt("dnwOn", Enabled.Value ? 1 : 0) == 1; }

        private static float F(string key, ConfigEntry<float> e, float fallback)
        {
            return e == null ? fallback : ServerConfig.GetFloat(key, e.Value);
        }

        private static string S(string key, ConfigEntry<string> e, string fallback)
        {
            return e == null ? fallback : ServerConfig.GetString(key, e.Value);
        }

        public static float Minutes0() { return F("dnM0", MinutesNone, 8f); }
        public static float Minutes1() { return F("dnM1", MinutesSlight, 15f); }
        public static float Minutes2() { return F("dnM2", MinutesResistant, 25f); }
        public static float Minutes3() { return F("dnM3", MinutesVeryResistant, 40f); }
        public static float Minutes4() { return F("dnM4", MinutesImmune, 60f); }
        public static string WeatherTable() { return S("dnWx", Weather, DefaultWeather); }
        public static float NightMul() { return F("dnNt", Night, 1.25f); }
        public static float WetMul() { return F("dnWet", Wet, 1.5f); }
        public static float ShelterMul() { return F("dnSh", Shelter, 0.25f); }
        public static float FireSec() { return F("dnFire", FireSeconds, 30f); }
        public static float CozySec() { return F("dnCozy", CozySeconds, 20f); }
        public static float OutsideSec() { return F("dnOut", OutsideSeconds, 60f); }
        public static float ColdPercent() { return F("dnCold", ColdBelow, 40f); }
        public static float FoodPercent() { return F("dnFood", WarmFood, 30f); }
        public static string Words() { return S("dnWw", WarmWords, DefaultWarmWords); }
        public static string FoodExtra() { return S("dnFx", WarmFoodExtra, ""); }
        public static string FoodExclude() { return S("dnFxx", WarmFoodExclude, ""); }
        public static float HitPer100Damage() { return F("dnHit", HitPer100, 0.5f); }
        public static float HitCap() { return F("dnHitS", HitPerSecond, 1.5f); }
        public static float Chill() { return F("dnChill", FrostChill, 2f); }
    }

    internal static class DeepNorthWarmth
    {
        public const string Tag = "[Everheim/極北] ";
        public const string SaveKey = "everheim_dn_warmth";
        public const string MeterName = "EvDnWarmth";

        /// <summary>寒さを外すのは「線＋この %」まで戻ったとき。</summary>
        internal const float ColdMargin = 5f;
        /// <summary>凍結を外すのは、体温がこの % まで戻ったとき。</summary>
        internal const float FreezeExit = 5f;
        /// <summary>極北を出てから、この秒数は極北の扱いを続ける（端でバイオームが行き来しても揺れない）。</summary>
        internal const float NorthGrace = 5f;

        private static readonly int WarmHash = "Warm".GetStableHashCode();

        /// <summary>本人の体温（%）。表示（SE_DeepNorthWarmth）もここを読む。</summary>
        internal static float Warmth = 100f;
        /// <summary>前置きが例外を出した印。立ったら、そのセッションの残りはバニラの寒さに任せる。</summary>
        internal static bool Broken;

        /// <summary>体温を読んだ相手。生まれ直すと Player の実体が変わるので、実体が変わったら読み直す。</summary>
        private static Player _loadedFor;
        /// <summary>死んだキャラクター（PlayerProfile の ID）。そのキャラが生まれ直した直後に、セーブに残った死ぬ前の体温を読まずに 100% にする。</summary>
        private static long _forceFullId;
        private static int _state;
        private static float _northUntil = float.NegativeInfinity;
        private static bool _wasNorth;
        private static bool _hinted;
        private static float _saveAt;
        private static float _hitWindowStart = float.NegativeInfinity;
        private static float _hitGained;
        private static SE_DeepNorthWarmth _meter;

        private static string _weatherSig;
        private static Dictionary<string, float> _weather = new Dictionary<string, float>(StringComparer.Ordinal);

        private static readonly HashSet<string> _warmPrefabs = new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> _warmNames = new HashSet<string>(StringComparer.Ordinal);
        private static string _warmSig;

        // ------------------------------------------------------------------
        // 核（純粋な関数。SelfCheck が同じものを呼ぶ）
        // ------------------------------------------------------------------

        /// <summary>氷の耐性ごとの「100% → 0% の分」。弱い（Weak 系）は耐性なしと同じに扱う。</summary>
        internal static float MinutesFor(HitData.DamageModifier frost, float none, float slight, float resistant, float very, float immune)
        {
            switch (frost)
            {
                case HitData.DamageModifier.SlightlyResistant: return slight;
                case HitData.DamageModifier.Resistant: return resistant;
                case HitData.DamageModifier.VeryResistant: return very;
                case HitData.DamageModifier.Immune:
                case HitData.DamageModifier.Ignore: return immune;
                default: return none;
            }
        }

        /// <summary>寒さに強いマント（ColdResistance の印）を着ていれば、氷の耐性を少なくとも「強い」として数える。</summary>
        internal static HitData.DamageModifier EffectiveFrost(HitData.DamageModifier frost, bool coldResistance)
        {
            if (!coldResistance) return frost;
            switch (frost)
            {
                case HitData.DamageModifier.Resistant:
                case HitData.DamageModifier.VeryResistant:
                case HitData.DamageModifier.Immune:
                case HitData.DamageModifier.Ignore: return frost;
                default: return HitData.DamageModifier.Resistant;
            }
        }

        /// <summary>1秒あたりに下がる体温（%）。ダンジョンの中（interior）は下がらない。</summary>
        internal static float DrainPerSecond(float minutes, float weather, bool night, float nightMul, bool wet, float wetMul,
                                             bool shelter, float shelterMul, bool interior)
        {
            if (interior || minutes <= 0f) return 0f;
            float r = 100f / (minutes * 60f) * Mathf.Max(0f, weather);
            if (night) r *= nightMul;
            if (wet) r *= wetMul;
            if (shelter) r *= shelterMul;
            return Mathf.Max(0f, r);
        }

        /// <summary>dt 秒後の体温。火・湯船のそばでは戻るだけで、下がらない。</summary>
        internal static float Step(float warmth, float dt, bool fire, bool cozy, float drain, float fireSeconds, float cozySeconds)
        {
            float gain = 0f;
            if (fire && fireSeconds > 0f) gain = Mathf.Max(gain, 100f / fireSeconds);
            if (cozy && cozySeconds > 0f) gain = Mathf.Max(gain, 100f / cozySeconds);
            float next = gain > 0f ? warmth + gain * dt : warmth - drain * dt;
            return Mathf.Clamp(next, 0f, 100f);
        }

        /// <summary>
        /// 0 = 何も無し／1 = 寒さ／2 = 凍結。prev は前のフレームの状態。
        /// 寒さは線を切ったら付き、線＋5% まで戻ったら外れる。凍結は 0% で付き、5% まで戻ったら外れる。
        /// </summary>
        internal static int StateFor(float warmth, float coldBelow, int prev)
        {
            if (warmth <= 0f) return 2;
            if (prev == 2 && warmth < FreezeExit) return 2;
            if (warmth < coldBelow) return 1;
            if (prev >= 1 && warmth < coldBelow + ColdMargin) return 1;
            return 0;
        }

        internal struct EnvState
        {
            public bool Freezing, Cold, Resting, SafeInHome;
        }

        /// <summary>
        /// 元（Player.UpdateEnvStatusEffects）と同じ決め方で、休息と「家で安全」を決める。寒さ・凍結は体温の状態（state）から。
        /// 休息の「濡れていても休める」は、元と同じく湯船の中（cozyArea）だけ。
        /// </summary>
        internal static EnvState Decide(int state, bool fire, bool cozyArea, bool shelter, bool wet, bool sensed, bool sitting, bool burning, int baseValue)
        {
            EnvState s;
            s.Freezing = state == 2;
            s.Cold = state == 1;
            s.Resting = !sensed && (sitting || shelter) && !s.Cold && !s.Freezing && (!wet || cozyArea) && !burning && fire;
            s.SafeInHome = s.Resting && shelter && baseValue >= 1;
            return s;
        }

        /// <summary>攻撃を当てたときに戻る体温（%）。上限はかけていない（呼ぶ側が1秒あたりで切る）。</summary>
        internal static float HitGain(float damage, float per100)
        {
            return damage <= 0f || per100 <= 0f ? 0f : damage / 100f * per100;
        }

        /// <summary>氷を浴びたときに下がる体温（%）。</summary>
        internal static float FrostLoss(float frost, float maxHealth, float factor)
        {
            return frost <= 0f || maxHealth <= 0f || factor <= 0f ? 0f : Mathf.Clamp01(frost / maxHealth) * 100f * factor;
        }

        /// <summary>食べ物の prefab 名が温かい料理の語を含むか。Uncooked を含む・Raw で始まる名前は入れない。</summary>
        internal static bool IsWarmName(string prefab, string[] words)
        {
            if (string.IsNullOrEmpty(prefab) || words == null) return false;
            if (prefab.IndexOf("Uncooked", StringComparison.OrdinalIgnoreCase) >= 0 || prefab.StartsWith("Raw", StringComparison.OrdinalIgnoreCase))
                return false;
            foreach (string w in words)
                if (w.Length > 0 && prefab.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>「名前=倍率,…」を読む。読めない項は飛ばす。</summary>
        internal static Dictionary<string, float> ParseTable(string table)
        {
            var d = new Dictionary<string, float>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(table)) return d;
            foreach (string raw in table.Split(','))
            {
                int eq = raw.IndexOf('=');
                if (eq <= 0) continue;
                string k = raw.Substring(0, eq).Trim();
                float v;
                if (k.Length > 0 && float.TryParse(raw.Substring(eq + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                    d[k] = v;
            }
            return d;
        }

        internal static string[] SplitList(string list)
        {
            var r = new List<string>();
            if (string.IsNullOrEmpty(list)) return r.ToArray();
            foreach (string s in list.Split(','))
                if (s.Trim().Length > 0) r.Add(s.Trim());
            return r.ToArray();
        }

        // ------------------------------------------------------------------
        // 実行時（本人の端末）
        // ------------------------------------------------------------------

        internal static bool InNorth(Player p)
        {
            return p != null && p.GetCurrentBiome() == Heightmap.Biome.DeepNorth;
        }

        /// <summary>極北の中か、極北を出てから NorthGrace 秒以内か。</summary>
        internal static bool NorthMode(Player p)
        {
            if (InNorth(p))
            {
                _northUntil = Time.time + NorthGrace;
                return true;
            }
            return Time.time < _northUntil;
        }

        internal static float WeatherMultiplier()
        {
            string table = DeepNorthConfig.WeatherTable();
            if (!string.Equals(table, _weatherSig, StringComparison.Ordinal))
            {
                _weatherSig = table;
                _weather = ParseTable(table);
            }
            EnvMan env = EnvMan.instance;
            EnvSetup cur = env != null ? env.GetCurrentEnvironment() : null;
            float m;
            return cur != null && cur.m_name != null && _weather.TryGetValue(cur.m_name, out m) ? m : 1f;
        }

        /// <summary>前置きの中身（極北の中）。戻り値は寒さの状態（0/1/2）。湯船の中では寒さも凍結も付けない（元と同じ）。</summary>
        internal static int TickNorth(Player p, float dt, bool fire, bool cozyArea, bool warmSe, bool shelter, bool wet,
                                      HitData.DamageModifier frost, bool coldResistance)
        {
            Load(p);
            if (!_wasNorth)
            {
                _wasNorth = true;
                Hint(p);
            }
            float minutes = MinutesFor(EffectiveFrost(frost, coldResistance), DeepNorthConfig.Minutes0(), DeepNorthConfig.Minutes1(),
                                       DeepNorthConfig.Minutes2(), DeepNorthConfig.Minutes3(), DeepNorthConfig.Minutes4());
            float drain = DrainPerSecond(minutes, WeatherMultiplier(), EnvMan.IsNight(), DeepNorthConfig.NightMul(),
                                         wet, DeepNorthConfig.WetMul(), shelter, DeepNorthConfig.ShelterMul(), p.InInterior());
            Warmth = Step(Warmth, dt, fire, cozyArea || warmSe, drain, DeepNorthConfig.FireSec(), DeepNorthConfig.CozySec());
            Meter(p, true);
            MaybeSave(p);
            _state = cozyArea ? 0 : StateFor(Warmth, DeepNorthConfig.ColdPercent(), _state);
            return _state;
        }

        /// <summary>極北の外: 体温は戻っていくだけ。100% になったら書いて、表示を外す。寒さ・凍結はバニラに任せる。</summary>
        internal static void TickOutside(Player p, float dt)
        {
            Load(p);
            _wasNorth = false;
            _state = 0;
            if (Warmth < 100f)
            {
                float sec = DeepNorthConfig.OutsideSec();
                Warmth = sec > 0f ? Mathf.Min(100f, Warmth + 100f / sec * dt) : 100f;
                if (Warmth >= 100f) Save(p);
                else MaybeSave(p);
            }
            Meter(p, Warmth < 100f);
        }

        /// <summary>切ってあるとき: 表示を外し、体温を満タンに戻す（次に入れたときに古い値で凍えないように）。</summary>
        internal static void Off(Player p)
        {
            _state = 0;
            if (Warmth < 100f)
            {
                Warmth = 100f;
                Save(p);
            }
            Meter(p, false);
        }

        internal static void OnHitLanded(Player me, float damage)
        {
            if (!NorthMode(me)) return;
            float gain = HitGain(damage, DeepNorthConfig.HitPer100Damage());
            if (gain <= 0f) return;
            float now = Time.time;
            if (now - _hitWindowStart >= 1f)
            {
                _hitWindowStart = now;
                _hitGained = 0f;
            }
            gain = Mathf.Min(gain, Mathf.Max(0f, DeepNorthConfig.HitCap() - _hitGained));
            if (gain <= 0f) return;
            _hitGained += gain;
            Load(me);
            Warmth = Mathf.Min(100f, Warmth + gain);
        }

        internal static void OnFrost(Player me, float frost)
        {
            if (!NorthMode(me)) return;
            float loss = FrostLoss(frost, me.GetMaxHealth(), DeepNorthConfig.Chill());
            if (loss <= 0f) return;
            Load(me);
            Warmth = Mathf.Max(0f, Warmth - loss);
        }

        internal static void OnAte(Player me, ItemDrop.ItemData item)
        {
            if (!IsWarmFood(item)) return;
            float add = DeepNorthConfig.FoodPercent();
            if (add <= 0f) return;
            Load(me);
            if (Warmth >= 100f) return;
            Warmth = Mathf.Min(100f, Warmth + add);
            Save(me);
            me.Message(MessageHud.MessageType.TopLeft, "体が温まった（体温 " + Mathf.RoundToInt(Warmth) + "%）");
        }

        internal static void OnDied(Player me)
        {
            Warmth = 100f;
            _state = 0;
            _forceFullId = ProfileId();
            Save(me);
        }

        /// <summary>生まれ直したとき（ログイン・死んだあと）に、セーブから読み直す。</summary>
        internal static void ResetSession()
        {
            _loadedFor = null;
            _wasNorth = false;
            _state = 0;
            _northUntil = float.NegativeInfinity;
        }

        /// <summary>`Player.Save` の直前に呼ぶ。読んだ相手のときだけ、今の体温を書く（5 秒ごとの書き込みの間の変化も残す）。</summary>
        internal static void SaveIfLoaded(Player p)
        {
            if (p != null && ReferenceEquals(p, _loadedFor)) Save(p);
        }

        private static long ProfileId()
        {
            PlayerProfile profile = Game.instance != null ? Game.instance.GetPlayerProfile() : null;
            return profile != null ? profile.GetPlayerID() : 0L;
        }

        private static void Hint(Player p)
        {
            if (_hinted || p == null) return;
            _hinted = true;
            p.Message(MessageHud.MessageType.Center, "極北の寒さが体温を奪っていく。火のそばで温まれ。");
        }

        private static void Load(Player p)
        {
            if (p == null || ReferenceEquals(p, _loadedFor)) return;
            _loadedFor = p;
            _state = 0;
            if (_forceFullId != 0L && ProfileId() == _forceFullId)
            {
                _forceFullId = 0L;
                Warmth = 100f;
                Save(p);
                return;
            }
            string v;
            float f;
            Warmth = p.m_customData != null && p.m_customData.TryGetValue(SaveKey, out v)
                     && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out f)
                ? Mathf.Clamp(f, 0f, 100f)
                : 100f;
        }

        private static void MaybeSave(Player p)
        {
            if (Time.time < _saveAt) return;
            _saveAt = Time.time + 5f;
            Save(p);
        }

        private static void Save(Player p)
        {
            if (p == null || p.m_customData == null) return;
            p.m_customData[SaveKey] = Warmth.ToString("0.##", CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------------
        // 温かい料理
        // ------------------------------------------------------------------

        internal static bool IsWarmFood(ItemDrop.ItemData item)
        {
            if (item == null || item.m_shared == null) return false;
            EnsureWarmFood();
            string prefab = item.m_dropPrefab != null ? item.m_dropPrefab.name : null;
            return (prefab != null && _warmPrefabs.Contains(prefab)) || _warmNames.Contains(item.m_shared.m_name ?? "");
        }

        /// <summary>温かい料理の一覧を作る（設定が変わったとき・まだ空のときだけ）。戻り値は件数。</summary>
        internal static int EnsureWarmFood()
        {
            ObjectDB db = ObjectDB.instance;
            ZNetScene scene = ZNetScene.instance;
            if (db == null || db.m_items == null || db.m_items.Count == 0 || scene == null) return _warmPrefabs.Count;
            string sig = DeepNorthConfig.Words() + "|" + DeepNorthConfig.FoodExtra() + "|" + DeepNorthConfig.FoodExclude() + "|" + db.m_items.Count;
            if (_warmPrefabs.Count > 0 && string.Equals(sig, _warmSig, StringComparison.Ordinal)) return _warmPrefabs.Count;
            _warmSig = sig;
            _warmPrefabs.Clear();
            _warmNames.Clear();

            string[] words = SplitList(DeepNorthConfig.Words());
            var exclude = new HashSet<string>(SplitList(DeepNorthConfig.FoodExclude()), StringComparer.Ordinal);

            int fromWords = 0, fromCooking = 0, fromExtra = 0;
            foreach (GameObject go in db.m_items)
            {
                if (go == null || !IsWarmName(StripClone(go.name), words)) continue;
                if (AddFood(go.GetComponent<ItemDrop>(), exclude)) fromWords++;
            }
            if (scene.m_prefabs != null)
            {
                foreach (GameObject go in scene.m_prefabs)
                {
                    CookingStation cs = go != null ? go.GetComponent<CookingStation>() : null;
                    if (cs == null || cs.m_conversion == null) continue;
                    foreach (CookingStation.ItemConversion c in cs.m_conversion)
                        if (c != null && AddFood(c.m_to, exclude)) fromCooking++;
                }
            }
            foreach (string n in SplitList(DeepNorthConfig.FoodExtra()))
            {
                GameObject go = db.GetItemPrefab(n);
                if (go != null && AddFood(go.GetComponent<ItemDrop>(), exclude)) fromExtra++;
            }
            Plugin.Log.LogInfo(Tag + "温かい料理 " + _warmPrefabs.Count + " 品（名前の語 " + fromWords + "・焼き上げる台 " + fromCooking +
                               "・追加 " + fromExtra + "・外す " + exclude.Count + "。重なりは1つに数える）");
            return _warmPrefabs.Count;
        }

        private static bool AddFood(ItemDrop drop, HashSet<string> exclude)
        {
            if (drop == null || drop.m_itemData == null || drop.m_itemData.m_shared == null) return false;
            ItemDrop.ItemData.SharedData s = drop.m_itemData.m_shared;
            if (s.m_food <= 0f && s.m_foodStamina <= 0f && s.m_foodEitr <= 0f) return false;
            string prefab = StripClone(drop.gameObject.name);
            if (exclude != null && exclude.Contains(prefab)) return false;
            bool added = _warmPrefabs.Add(prefab);
            if (!string.IsNullOrEmpty(s.m_name)) _warmNames.Add(s.m_name);
            return added;
        }

        internal static string StripClone(string name)
        {
            if (name == null) return "";
            int i = name.IndexOf("(Clone)", StringComparison.Ordinal);
            return i >= 0 ? name.Substring(0, i).Trim() : name;
        }

        internal static bool IsWarmPrefab(string prefab)
        {
            EnsureWarmFood();
            return prefab != null && _warmPrefabs.Contains(prefab);
        }

        internal static string WarmList()
        {
            EnsureWarmFood();
            var l = new List<string>(_warmPrefabs);
            l.Sort(StringComparer.Ordinal);
            return string.Join(",", l.ToArray());
        }

        // ------------------------------------------------------------------
        // 表示（画面右の状態アイコン。アイコンの下に % を出す）
        // ------------------------------------------------------------------

        internal static void RegisterMeter(ObjectDB db)
        {
            if (db == null || db.m_StatusEffects == null) return;
            if (_meter == null)
            {
                _meter = ScriptableObject.CreateInstance<SE_DeepNorthWarmth>();
                _meter.name = MeterName;
                _meter.m_name = "体温";
            }
            _meter.m_tooltip =
                "極北では体温が下がり続ける。氷に強い装備や凍結耐性蜂蜜酒は、下がるのを遅くするだけ。\n" +
                "火のそば・湯船・温かい料理（スープ・シチュー・焼いた肉など）・敵に攻撃を当てると戻る。\n" +
                "吹雪・夜・濡れていると速く下がり、屋根の下では遅い。ダンジョンの中では下がらない。氷の攻撃を受けると一気に下がる。\n" +
                "体温が " + Mathf.RoundToInt(DeepNorthConfig.ColdPercent()) + "% を切ると「寒さ」、0% で「凍結」。";
            Sprite icon = null;
            foreach (StatusEffect s in db.m_StatusEffects)
            {
                if (s == null || s.m_icon == null) continue;
                if (s.name == "CampFire") { icon = s.m_icon; break; }
                if (s.name == "Cold" && icon == null) icon = s.m_icon;
            }
            if (icon != null) _meter.m_icon = icon;
            if (!db.m_StatusEffects.Contains(_meter)) db.m_StatusEffects.Add(_meter);
        }

        internal static void Meter(Player p, bool show)
        {
            if (_meter == null || p == null) return;
            SEMan se = p.GetSEMan();
            if (se == null) return;
            int h = _meter.NameHash();
            bool have = se.HaveStatusEffect(h);
            if (show && !have) se.AddStatusEffect(_meter);
            else if (!show && have) se.RemoveStatusEffect(h, true);
        }

        internal static bool HasWarmStatus(SEMan seman)
        {
            return seman != null && seman.HaveStatusEffect(WarmHash);
        }
    }

    /// <summary>画面右の「体温」。アイコンの下に % を出す。</summary>
    public class SE_DeepNorthWarmth : StatusEffect
    {
        public override string GetIconText()
        {
            return Mathf.RoundToInt(DeepNorthWarmth.Warmth).ToString(CultureInfo.InvariantCulture) + "%";
        }
    }

    // ----------------------------------------------------------------------
    // 割り込み
    // ----------------------------------------------------------------------

    /// <summary>
    /// 極北の中でだけ元を飛ばし、元と同じ順で状態効果を当て直す。寒さと凍結だけを体温で決める。
    /// 元（2026-10-29 のゲーム）: 氷の耐性（少し強い・強い・とても強い）か湯船の中なら寒さ・凍結を付けない／
    /// 凍える天気で火も屋根も無ければ凍結／寒い天気で火が無いか、凍える天気で火か屋根の片方だけなら寒さ。
    /// 山の「白い闇」（MountainWhiteout.cs）は同じ元を Transpiler で書き換えている。極北の中では元ごと飛ぶが、白い闇は山の中だけなので重ならない。
    /// </summary>
    // EpicLoot の温もりは、元の前置きで立てる印の中でだけ凍え・寒さを止める。極北が先に走ると印の外で付けてしまい、温もりが極北で効かなくなる（台帳 C5）。
    [HarmonyPatch(typeof(Player), "UpdateEnvStatusEffects")]
    [HarmonyAfter("randyknapp.mods.epicloot")]
    public static class Player_UpdateEnvStatusEffects_DeepNorth
    {
        private static bool Prefix(Player __instance, float dt, ref float ___m_nearFireTimer, bool ___m_underRoof, ref bool ___m_safeInHome)
        {
            if (__instance == null || __instance != Player.m_localPlayer || DeepNorthWarmth.Broken) return true;
            bool timerAdded = false;
            try
            {
                if (!DeepNorthConfig.IsOn())
                {
                    DeepNorthWarmth.Off(__instance);
                    return true;
                }
                if (__instance.IsDead() || !DeepNorthWarmth.NorthMode(__instance))
                {
                    DeepNorthWarmth.TickOutside(__instance, dt);
                    return true;
                }
                ___m_nearFireTimer += dt;
                timerAdded = true;
                SEMan seman = __instance.GetSEMan();
                Vector3 pos = __instance.transform.position;
                bool fire = ___m_nearFireTimer < 0.25f;
                bool burning = seman.HaveStatusEffect(SEMan.s_statusEffectBurning);
                bool shelter = __instance.InShelter();
                HitData.DamageModifier frost = __instance.GetDamageModifiers().GetModifier(HitData.DamageType.Frost);
                bool coldResistance = seman.HaveStatusAttribute(StatusEffect.StatusAttribute.ColdResistance);
                bool envWet = EnvMan.IsWet();
                bool sensed = __instance.IsSensed();
                bool wet = seman.HaveStatusEffect(SEMan.s_statusEffectWet);
                bool sitting = __instance.IsSitting();
                bool cozyArea = (bool)EffectArea.IsPointInsideArea(pos, EffectArea.Type.WarmCozyArea, 1f);
                bool warmSe = DeepNorthWarmth.HasWarmStatus(seman);
                bool inShield = ShieldGenerator.IsInsideShield(pos);

                int state = DeepNorthWarmth.TickNorth(__instance, dt, fire, cozyArea, warmSe, shelter, wet, frost, coldResistance);
                DeepNorthWarmth.EnvState s = DeepNorthWarmth.Decide(state, fire, cozyArea, shelter, wet, sensed, sitting, burning, __instance.GetBaseValue());

                if (envWet && !___m_underRoof && !inShield)
                    seman.AddStatusEffect(SEMan.s_statusEffectWet, true);
                if (shelter) seman.AddStatusEffect(SEMan.s_statusEffectShelter);
                else seman.RemoveStatusEffect(SEMan.s_statusEffectShelter);
                if (fire) seman.AddStatusEffect(SEMan.s_statusEffectCampFire);
                else seman.RemoveStatusEffect(SEMan.s_statusEffectCampFire);

                if (s.Resting) seman.AddStatusEffect(SEMan.s_statusEffectResting);
                else seman.RemoveStatusEffect(SEMan.s_statusEffectResting);
                ___m_safeInHome = s.SafeInHome;

                if (s.Freezing)
                {
                    if (!seman.RemoveStatusEffect(SEMan.s_statusEffectCold, true))
                        seman.AddStatusEffect(SEMan.s_statusEffectFreezing);
                }
                else if (s.Cold)
                {
                    if (!seman.RemoveStatusEffect(SEMan.s_statusEffectFreezing, true) && seman.AddStatusEffect(SEMan.s_statusEffectCold) != null)
                        __instance.ShowTutorial("cold");
                }
                else
                {
                    seman.RemoveStatusEffect(SEMan.s_statusEffectCold);
                    seman.RemoveStatusEffect(SEMan.s_statusEffectFreezing);
                }
                return false;
            }
            catch (Exception e)
            {
                if (timerAdded) ___m_nearFireTimer -= dt;   // 元がもう一度足すので、二重に進めない
                DeepNorthWarmth.Broken = true;
                Plugin.Log.LogWarning(DeepNorthWarmth.Tag + "体温の計算で例外。このセッションの残りはバニラの寒さに戻す: " + e);
                return true;
            }
        }
    }

    /// <summary>攻撃を当てた側の端末で呼ばれる（相手へは RPC で送られる）。攻撃者が自分のときだけ体温を足す。</summary>
    [HarmonyPatch(typeof(Character), nameof(Character.Damage))]
    public static class Character_Damage_DeepNorthHeat
    {
        private static void Postfix(Character __instance, HitData hit)
        {
            try
            {
                if (hit == null || __instance == null || DeepNorthWarmth.Broken || !DeepNorthConfig.IsOn()) return;
                Player me = Player.m_localPlayer;
                if (me == null || __instance == me || __instance.IsPlayer() || __instance.IsTamed()) return;
                if (hit.m_attacker != me.GetZDOID()) return;
                DeepNorthWarmth.OnHitLanded(me, hit.GetTotalDamage());
            }
            catch (Exception e) { FirstN.Log("dn.hit", 3, DeepNorthWarmth.Tag + "攻撃の体温で例外: " + e.Message); }
        }
    }

    /// <summary>氷を浴びた量（耐性・防御・難易度の後）で体温を下げる。受けた本人の端末で呼ばれる。</summary>
    [HarmonyPatch(typeof(SE_Frost), nameof(SE_Frost.AddDamage))]
    public static class SE_Frost_AddDamage_DeepNorthChill
    {
        private static void Postfix(SE_Frost __instance, float damage)
        {
            try
            {
                if (__instance == null || DeepNorthWarmth.Broken || !DeepNorthConfig.IsOn()) return;
                Player me = Player.m_localPlayer;
                if (me == null || !ReferenceEquals(__instance.m_character, me)) return;
                DeepNorthWarmth.OnFrost(me, damage);
            }
            catch (Exception e) { FirstN.Log("dn.frost", 3, DeepNorthWarmth.Tag + "氷の体温で例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.EatFood))]
    public static class Player_EatFood_DeepNorthWarmFood
    {
        private static void Postfix(Player __instance, ItemDrop.ItemData item, bool __result)
        {
            try
            {
                if (!__result || __instance == null || __instance != Player.m_localPlayer || DeepNorthWarmth.Broken || !DeepNorthConfig.IsOn()) return;
                DeepNorthWarmth.OnAte(__instance, item);
            }
            catch (Exception e) { FirstN.Log("dn.food", 3, DeepNorthWarmth.Tag + "温かい料理で例外: " + e.Message); }
        }
    }

    /// <summary>本当に死んだときだけ呼ばれる（マントの復活は CheckDeath の前に体力を戻すので、ここまで来ない）。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.OnDeath))]
    public static class Player_OnDeath_DeepNorth
    {
        private static void Postfix(Player __instance)
        {
            try { if (__instance != null && __instance == Player.m_localPlayer) DeepNorthWarmth.OnDied(__instance); }
            catch (Exception e) { FirstN.Log("dn.death", 3, DeepNorthWarmth.Tag + "死んだときの体温で例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class Player_OnSpawned_DeepNorth
    {
        private static void Postfix(Player __instance)
        {
            try { if (__instance != null && __instance == Player.m_localPlayer) DeepNorthWarmth.ResetSession(); }
            catch (Exception e) { FirstN.Log("dn.spawn", 3, DeepNorthWarmth.Tag + "生まれ直しの体温で例外: " + e.Message); }
        }
    }

    /// <summary>キャラクターのセーブの直前に、今の体温を書く（5 秒ごとの書き込みの間の変化を落とさない）。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.Save), new[] { typeof(ZPackage) })]
    public static class Player_Save_DeepNorth
    {
        private static void Prefix(Player __instance)
        {
            try { if (__instance != null && __instance == Player.m_localPlayer) DeepNorthWarmth.SaveIfLoaded(__instance); }
            catch (Exception e) { FirstN.Log("dn.save", 3, DeepNorthWarmth.Tag + "体温の書き込みで例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_DeepNorth
    {
        private static void Postfix(ObjectDB __instance)
        {
            try { DeepNorthWarmth.RegisterMeter(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(DeepNorthWarmth.Tag + "体温の表示の登録に失敗: " + e.Message); }
        }
    }

    // ----------------------------------------------------------------------
    // 自己検査（複製の専用サーバーでだけ走る）
    // 専用サーバーには本人（m_localPlayer）がいないので、前置きの中で状態効果を付け外しするところは走らない。
    // そこで使う決め方（StateFor・Decide・EffectiveFrost）は純粋な関数に出してあり、それを数える。付け外しそのものは遊んで確かめる。
    // ----------------------------------------------------------------------

    internal static class DeepNorthCheck
    {
        public const string CheckTag = "[DeepNorthCheck] ";
        private enum Phase { Idle, Waiting, Done }
        private static Phase _phase = Phase.Idle;
        private static float _readyAt;
        private const float StartDelay = 3f;
        private static int _pass, _fail;

        internal static void OnSceneUpdate()
        {
            if (_phase == Phase.Done) return;
            try
            {
                if (DeepNorthConfig.SelfCheck == null || !DeepNorthConfig.SelfCheck.Value) { _phase = Phase.Done; return; }
                if (ZNet.instance == null) return;
                if (!ZNet.instance.IsDedicated()) { _phase = Phase.Done; return; }
                if (ObjectDB.instance == null || ZNetScene.instance == null) return;
                float real = Time.realtimeSinceStartup;
                if (_phase == Phase.Idle) { _readyAt = real; _phase = Phase.Waiting; return; }
                if (real - _readyAt < StartDelay) return;
                _phase = Phase.Done;   // 走らせる前に進める（途中で落ちても2回目は走らない）
                Run();
            }
            catch (Exception e)
            {
                _phase = Phase.Done;
                _fail++;
                Plugin.Log.LogWarning(CheckTag + "FAIL 検査の枠組み: 期待=最後まで走る 実測=" + e.GetType().Name + ": " + e.Message);
                Plugin.Log.LogWarning(CheckTag + "done pass=" + _pass + " fail=" + _fail);
            }
        }

        private static void Run()
        {
            // 1. 耐性ごとの分（cfg とは別の、互いに違う値で、枝の取り違えを見つける）
            HitData.DamageModifier[] mods = { HitData.DamageModifier.Normal, HitData.DamageModifier.SlightlyResistant, HitData.DamageModifier.Resistant,
                                              HitData.DamageModifier.VeryResistant, HitData.DamageModifier.Immune };
            float[] probe = { 1f, 2f, 3f, 4f, 5f };
            for (int i = 0; i < mods.Length; i++)
            {
                float m = DeepNorthWarmth.MinutesFor(mods[i], probe[0], probe[1], probe[2], probe[3], probe[4]);
                float drain = DeepNorthWarmth.DrainPerSecond(m, 1f, false, 1.25f, false, 1.5f, false, 0.25f, false);
                float toZero = drain > 0f ? 100f / drain / 60f : float.PositiveInfinity;
                Near("耐性 " + mods[i] + " で 100%→0% の分", toZero, probe[i], 0.001f);
            }
            Near("弱い（Weak）は耐性なしと同じ分", DeepNorthWarmth.MinutesFor(HitData.DamageModifier.Weak, 1f, 2f, 3f, 4f, 5f), 1f, 0f);
            Eq("寒さに強いマントで、耐性なしは「強い」へ",
               (int)DeepNorthWarmth.EffectiveFrost(HitData.DamageModifier.Normal, true), (int)HitData.DamageModifier.Resistant);
            Eq("寒さに強いマントで、少し強いも「強い」へ",
               (int)DeepNorthWarmth.EffectiveFrost(HitData.DamageModifier.SlightlyResistant, true), (int)HitData.DamageModifier.Resistant);
            Eq("寒さに強いマントでも、とても強いは下げない",
               (int)DeepNorthWarmth.EffectiveFrost(HitData.DamageModifier.VeryResistant, true), (int)HitData.DamageModifier.VeryResistant);
            Eq("マントが無ければそのまま", (int)DeepNorthWarmth.EffectiveFrost(HitData.DamageModifier.Normal, false), (int)HitData.DamageModifier.Normal);
            float[] cfgMins = { DeepNorthConfig.Minutes0(), DeepNorthConfig.Minutes1(), DeepNorthConfig.Minutes2(), DeepNorthConfig.Minutes3(), DeepNorthConfig.Minutes4() };
            Ok("cfg の分が耐性の順に伸びている（なし＜少し＜強い＜とても＜無効）",
               cfgMins[0] < cfgMins[1] && cfgMins[1] < cfgMins[2] && cfgMins[2] < cfgMins[3] && cfgMins[3] < cfgMins[4],
               string.Join("/", Array.ConvertAll(cfgMins, x => ServerConfig.Num(x))));

            // 2. 倍率と例外
            float baseDrain = DeepNorthWarmth.DrainPerSecond(10f, 1f, false, 1.25f, false, 1.5f, false, 0.25f, false);
            Near("吹雪 ×1.5 で速さ ×1.5", DeepNorthWarmth.DrainPerSecond(10f, 1.5f, false, 1.25f, false, 1.5f, false, 0.25f, false) / baseDrain, 1.5f, 0.001f);
            Near("夜・濡れ・屋根の下が掛け算", DeepNorthWarmth.DrainPerSecond(10f, 1f, true, 1.25f, true, 1.5f, true, 0.25f, false) / baseDrain, 1.25f * 1.5f * 0.25f, 0.001f);
            Near("ダンジョンの中は下がらない", DeepNorthWarmth.DrainPerSecond(10f, 1f, true, 1.25f, true, 1.5f, false, 0.25f, true), 0f, 0f);

            // 3. 一歩ずつ（火のそばでは下がらない・上下に頭打ち）
            Near("火のそば 15秒で 0%→50%（30秒で満タン）", DeepNorthWarmth.Step(0f, 15f, true, false, 99f, 30f, 20f), 50f, 0.01f);
            Near("湯船は火より速い（20秒で満タン）", DeepNorthWarmth.Step(0f, 10f, true, true, 99f, 30f, 20f), 50f, 0.01f);
            Near("100% から上には行かない", DeepNorthWarmth.Step(95f, 10f, true, false, 0f, 30f, 20f), 100f, 0f);
            Near("0% から下には行かない", DeepNorthWarmth.Step(1f, 60f, false, false, 1f, 30f, 20f), 0f, 0f);

            // 4. 状態（幅つき。線 40 なら 40 を切ると寒さ、45 で外れる。0 で凍結、5 で外れる）
            Eq("体温 100% は何も無し", DeepNorthWarmth.StateFor(100f, 40f, 0), 0);
            Eq("線ちょうどは何も無し", DeepNorthWarmth.StateFor(40f, 40f, 0), 0);
            Eq("線を少し切ると寒さ", DeepNorthWarmth.StateFor(39.9f, 40f, 0), 1);
            Eq("寒さは線＋5% までは外れない（42%）", DeepNorthWarmth.StateFor(42f, 40f, 1), 1);
            Eq("寒さは線＋5% で外れる（45%）", DeepNorthWarmth.StateFor(45f, 40f, 1), 0);
            Eq("0% は凍結", DeepNorthWarmth.StateFor(0f, 40f, 1), 2);
            Eq("凍結は 5% までは外れない（3%）", DeepNorthWarmth.StateFor(3f, 40f, 2), 2);
            Eq("凍結は 5% で寒さへ", DeepNorthWarmth.StateFor(5f, 40f, 2), 1);
            Eq("凍結から料理で一気に 50% なら何も無し", DeepNorthWarmth.StateFor(50f, 40f, 2), 0);

            // 5. 休息と「家で安全」（元と同じ決め方）
            DeepNorthWarmth.EnvState r = DeepNorthWarmth.Decide(0, true, false, true, false, false, false, false, 3);
            Ok("屋根の下・火のそば・乾いている → 休息と家で安全", r.Resting && r.SafeInHome, r.Resting + "/" + r.SafeInHome);
            r = DeepNorthWarmth.Decide(0, true, false, true, true, false, false, false, 3);
            Ok("濡れていると休めない（湯船の外）", !r.Resting, r.Resting.ToString());
            r = DeepNorthWarmth.Decide(0, true, true, true, true, false, false, false, 3);
            Ok("湯船の中なら濡れていても休める", r.Resting, r.Resting.ToString());
            r = DeepNorthWarmth.Decide(1, true, false, true, false, false, false, false, 3);
            Ok("寒さの間は休めない", !r.Resting && r.Cold && !r.Freezing, r.Resting + "/" + r.Cold + "/" + r.Freezing);
            r = DeepNorthWarmth.Decide(0, true, false, true, false, false, false, false, 0);
            Ok("拠点の印が無ければ家で安全にならない", r.Resting && !r.SafeInHome, r.Resting + "/" + r.SafeInHome);
            r = DeepNorthWarmth.Decide(0, false, false, true, false, false, true, false, 3);
            Ok("火が無ければ休めない", !r.Resting, r.Resting.ToString());

            // 6. 戦いと氷（cfg の値に依らない形で）
            Near("ダメージ 250・100 あたり 0.5% で +1.25%", DeepNorthWarmth.HitGain(250f, 0.5f), 1.25f, 0.001f);
            Near("氷 30 を最大 HP 300 で受け、倍率 2 で −20%", DeepNorthWarmth.FrostLoss(30f, 300f, 2f), 20f, 0.001f);

            // 7. 温かい料理（実データ）
            int n = DeepNorthWarmth.EnsureWarmFood();
            Ok("温かい料理が1品以上ある", n > 0, n + " 品");
            Plugin.Log.LogInfo(CheckTag + "温かい料理の一覧: " + DeepNorthWarmth.WarmList());
            foreach (string p in new[] { "SealSoup", "FishSoup", "CookedMooseMeat", "CookedMeat", "MooseKebab", "OatmealLingonberryJam", "YggdrasilPorridge" })
                Ok("温かい料理に " + p + " が入っている", DeepNorthWarmth.IsWarmPrefab(p), DeepNorthWarmth.IsWarmPrefab(p) ? "入っている" : "入っていない");
            foreach (string p in new[] { "Eyescream", "QueensJam", "Salad", "BoarJerky", "ShocklateSmoothie", "SeekerAspic", "SmokedMooseMeat",
                                         "Lingondricka", "Raspberry", "Blueberries", "Honey", "BakedPoteitrUncooked" })
                Ok("温かい料理に " + p + " は入らない", !DeepNorthWarmth.IsWarmPrefab(p), DeepNorthWarmth.IsWarmPrefab(p) ? "入っている" : "入っていない");

            // 8. 天気の名前（表の名前がゲームの天気にあるか・極北の天気が表に全部あるか）
            CheckWeather();

            // 9. 当て先（他の mod と並んでいても Everheim の前置き・後置きが当たっているか）
            Patched("Player.UpdateEnvStatusEffects", AccessTools.Method(typeof(Player), "UpdateEnvStatusEffects"), true);
            Patched("Character.Damage", AccessTools.Method(typeof(Character), nameof(Character.Damage)), false);
            Patched("SE_Frost.AddDamage", AccessTools.Method(typeof(SE_Frost), nameof(SE_Frost.AddDamage)), false);
            Patched("Player.EatFood", AccessTools.Method(typeof(Player), nameof(Player.EatFood)), false);
            Patched("Player.OnDeath", AccessTools.Method(typeof(Player), nameof(Player.OnDeath)), false);
            Patched("Player.OnSpawned", AccessTools.Method(typeof(Player), nameof(Player.OnSpawned)), false);
            Patched("Player.Save", AccessTools.Method(typeof(Player), nameof(Player.Save), new[] { typeof(ZPackage) }), true);
            Patched("ObjectDB.Awake", AccessTools.Method(typeof(ObjectDB), "Awake"), false);

            // 10. 表示
            Ok("体温の表示が ObjectDB に登録されている", BossRoar.FindSE(DeepNorthWarmth.MeterName) != null, BossRoar.FindSE(DeepNorthWarmth.MeterName) != null ? "ある" : "無い");

            DeepNorthCompat.SelfCheck(Ok);

            Plugin.Log.LogInfo(CheckTag + "done pass=" + _pass + " fail=" + _fail);
        }

        private static void CheckWeather()
        {
            EnvMan env = EnvMan.instance;
            if (env == null || env.m_environments == null || env.m_biomes == null)
            {
                Plugin.Log.LogInfo(CheckTag + "SKIP 天気の名前（EnvMan が無い）");
                return;
            }
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (EnvSetup e in env.m_environments)
                if (e != null && e.m_name != null) names.Add(e.m_name);
            Dictionary<string, float> table = DeepNorthWarmth.ParseTable(DeepNorthConfig.WeatherTable());
            foreach (string k in table.Keys)
                Ok("天気の表の " + k + " がゲームの天気にある", names.Contains(k), names.Contains(k) ? "ある" : "無い（天気 " + names.Count + " 件）");
            BiomeEnvSetup north = null;
            foreach (BiomeEnvSetup b in env.m_biomes)
                if (b != null && b.m_biome == Heightmap.Biome.DeepNorth) { north = b; break; }
            if (north == null || north.m_environments == null)
            {
                Ok("極北の天気の組がゲームにある", false, "無い");
                return;
            }
            var seen = new List<string>();
            foreach (EnvEntry x in north.m_environments)
            {
                if (x == null || x.m_environment == null) continue;
                seen.Add(x.m_environment + "=" + ServerConfig.Num(x.m_weight));
                Ok("極北の天気 " + x.m_environment + " が天気の表にある", table.ContainsKey(x.m_environment), table.ContainsKey(x.m_environment) ? "ある" : "無い（×1 になる）");
            }
            Plugin.Log.LogInfo(CheckTag + "極北の天気（名前=重み）: " + string.Join(",", seen.ToArray()));
        }

        private static void Patched(string what, System.Reflection.MethodBase m, bool prefix)
        {
            if (m == null) { Ok(what + " がゲームにある", false, "無い"); return; }
            Patches info = Harmony.GetPatchInfo(m);
            bool mine = false;
            if (info != null)
            {
                foreach (Patch p in prefix ? info.Prefixes : info.Postfixes)
                    if (p.owner == Plugin.PluginGuid && p.PatchMethod != null && p.PatchMethod.DeclaringType != null
                        && p.PatchMethod.DeclaringType.Name.IndexOf("DeepNorth", StringComparison.Ordinal) >= 0) mine = true;
            }
            Ok(what + " に極北の" + (prefix ? "前置き" : "後置き") + "が当たっている", mine, mine ? "当たっている" : "当たっていない");
        }

        internal static void Ok(string what, bool ok, string actual)
        {
            if (ok) { _pass++; Plugin.Log.LogInfo(CheckTag + "PASS " + what + "（" + actual + "）"); }
            else { _fail++; Plugin.Log.LogWarning(CheckTag + "FAIL " + what + "（実測=" + actual + "）"); }
        }

        private static void Near(string what, float actual, float expected, float tol)
        {
            Ok(what, Mathf.Abs(actual - expected) <= tol, "期待=" + ServerConfig.Num(expected) + " 実測=" + ServerConfig.Num(actual));
        }

        private static void Eq(string what, int actual, int expected)
        {
            Ok(what, actual == expected, "期待=" + expected + " 実測=" + actual);
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_DeepNorth
    {
        private static void Postfix()
        {
            try { DeepNorthCheck.OnSceneUpdate(); }
            catch (Exception e) { FirstN.Log("dn.check", 3, DeepNorthCheck.CheckTag + "落ちた: " + e); }
            try { DeepNorthCompat.OnUpdate(); }
            catch (Exception e) { FirstN.Log("dn.compat", 3, DeepNorthCompat.Tag + "落ちた: " + e); }
        }
    }
}
