using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 灰の地の武器の熱とオーバーヒート（節 `170_AshlandsHeat`・設計 docs/design/ashlands_heat.md・決裁 [V-192]）。
    ///
    /// 何をするか（数字は §1 の推奨・cfg で変えられる。種類ごとの罰の数字（§2）はこのファイルの定数）:
    ///   ・灰の地の武器（`AshlandsItems.IsHeatItem`）は、敵に当てると熱が溜まる（1振り1回・+10・最大 100）。
    ///     最後に溜まってから4秒後から毎秒 −10 で冷める。熱が多いほど一撃に炎が乗る（満タンで 25%）。
    ///   ・副攻撃を振り始めたとき熱が 30 以上なら解放する。副攻撃のダメージ ×(1+熱/100)。弓は「焔の弦」（5秒の強化）、弩は焼き印の起爆。
    ///   ・満タンのまま主攻撃を振り始めるとオーバーヒート（その振りは出ない・熱は 0）。罰は武器の種類ごと（§2）。
    ///     片手の武器で盾を持っていれば、盾が肩代わりする（5秒 構えられない・武器は振れる）。
    ///   ・盾で受けると右手の灰の地の武器に熱が溜まる（受け +5・パリィ +15）。
    ///
    /// 逆コンパイルで確かめた土台（1.0 実機 dll）:
    ///   ・`Humanoid.StartAttack(target, secondaryAttack)` が `m_attack`/`m_secondaryAttack` の写しを作り、`Attack.Start` が通れば
    ///     `m_currentAttack` に置く。写しの `m_damageMultiplier` は当たりの計算（`Attack.ModifyDamage`）で掛かる＝近接・範囲・投射物のどれも。
    ///   ・`SEMan.ModifyAttack(skill, ref hitData)` は近接（DoMeleeAttack）・範囲（DoAreaAttack）・投射物（FireProjectileBurst）の全部で呼ばれる。
    ///   ・`Character.Damage(hit)` は攻撃した本人の端末で呼ばれる（投射物も持ち主の端末で当たる）。
    ///   ・`Humanoid.BlockAttack` は受けた本人の端末（`RPC_Damage`）で呼ばれ、受けたら true。パリィは
    ///     `m_timedBlockBonus > 1 && m_blockTimer != -1 && m_blockTimer < 受付の秒数`（受付の秒数は 75_Shields の `Shields.ParryWindow`）。
    ///   ・SecondaryAttacks（sighsorry）は `StartAttack` の前置きで武器の副攻撃をバニラの Attack の写しに差し替え、後置きで戻す。
    ///     弓・弩の副攻撃はこの mod が足すもの（弓＝Barrage・弩＝Burst）。こちらの解放は「結果 true の後置き」なので、どのプリセットにも同じく効く。
    ///
    /// 状態（熱・使えない時間）は武器の品ごとに、この端末の本人ぶんだけを持つ。熱は保存しない（入り直すと 0）。
    /// </summary>
    internal static class AshlandsHeatConfig
    {
        public const string Section = "170_AshlandsHeat";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> ExtraWeapons;
        public static ConfigEntry<string> ExcludeWeapons;
        public static ConfigEntry<float> HeatPerHit;
        public static ConfigEntry<float> BlockHeat;
        public static ConfigEntry<float> ParryHeat;
        public static ConfigEntry<float> CoolDelay;
        public static ConfigEntry<float> CoolPerSecond;
        public static ConfigEntry<float> FireAtFull;
        public static ConfigEntry<float> ReleaseMin;
        public static ConfigEntry<float> ReleaseAtFull;
        public static ConfigEntry<string> ReleaseKey;
        public static ConfigEntry<float> StageCap;
        public static ConfigEntry<float> OverheatGrace;
        public static ConfigEntry<float> LockSeconds;
        public static ConfigEntry<bool> ShowBar;
        public static ConfigEntry<float> BarOffsetY;
        public static ConfigEntry<bool> SelfCheck;
        public static ConfigEntry<bool> SelfCheckSabotage;

        internal static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "灰の地の武器の熱とオーバーヒート（[V-192]）を有効にする。false なら何もしない。");
            ExtraWeapons = config.Bind(Section, "ExtraWeapons", "StaffGreenRoots,StaffClusterbomb",
                "炎金を使わないが熱を持たせる武器の prefab 名（カンマ区切り）。既定は灰の地の杖2本。");
            ExcludeWeapons = config.Bind(Section, "ExcludeWeapons", "",
                "炎金を使っていても熱を持たせない武器の prefab 名（カンマ区切り）。");
            HeatPerHit = config.Bind(Section, "HeatPerHit", 10f,
                "敵に当てたときに溜まる熱（1振りで何体に当てても1回ぶん）。熱は 0〜100。");
            BlockHeat = config.Bind(Section, "BlockHeat", 5f,
                "盾で受けたとき、右手の灰の地の武器に溜まる熱。");
            ParryHeat = config.Bind(Section, "ParryHeat", 15f,
                "盾でパリィしたとき、右手の灰の地の武器に溜まる熱。");
            CoolDelay = config.Bind(Section, "CoolDelay", 4f,
                "最後に熱が溜まってから冷め始めるまでの秒数。");
            CoolPerSecond = config.Bind(Section, "CoolPerSecond", 10f,
                "冷め始めてから毎秒減る熱。");
            FireAtFull = config.Bind(Section, "FireAtFull", 0.25f,
                "熱が満タンのとき一撃に乗る炎（一撃のダメージに対する割合）。熱に比例する。武器＋炎が StageCap を超える分は乗せない。");
            ReleaseMin = config.Bind(Section, "ReleaseMin", 30f,
                "解放できる熱の下限。これ未満では解放のキーを押しても出ない。");
            ReleaseKey = config.Bind(Section, "ReleaseKey", "V",
                "熱の解放の専用キー（Unity の KeyCode の名前。2026-10-30 作者「専用のキーで起動したい」）。押すと副攻撃の動きで解放する。ふつうの副攻撃では熱を使わない。空にすると前と同じく副攻撃で解放する。各自の端末の設定。");
            ReleaseAtFull = config.Bind(Section, "ReleaseAtFull", 1f,
                "満タンで解放したときに副攻撃へ足す倍率（1 なら ×2）。熱に比例する。StageCap ÷ 武器のダメージ を超えない所で頭打ち。");
            StageCap = config.Bind(Section, "StageCap", 400f,
                "灰の地の武器の上限（[V-179] の灰の地 400）。炎と解放の頭打ちに使う。");
            OverheatGrace = config.Bind(Section, "OverheatGrace", 0.6f,
                "満タンになってからこの秒数の間は、主攻撃を振ってもオーバーヒートしない（連撃の途中で満タンになった1振りを罰しないため）。");
            LockSeconds = config.Bind(Section, "LockSeconds", 5f,
                "オーバーヒートで武器が振れない秒数（片手剣・片手斧・片手棍・短剣）と、盾が肩代わりしたとき盾が構えられない秒数。");
            ShowBar = config.Bind(Section, "ShowBar", true,
                "熱のバーを画面に描く（スタミナのバーを複製して使う）。専用サーバーでは描かない。");
            BarOffsetY = config.Bind(Section, "BarOffsetY", 80f,
                "熱のバーを、スタミナのバーからどれだけ上にずらすか（画面の単位）。マントの飛行のバー（74_CapeFlight・40）と重ならない高さ。");
            SelfCheck = config.Bind(Section, "SelfCheck", false,
                "検証専用。専用サーバー（複製）でだけ走る。熱の計算・灰の地の品の数・熱の炉の判定を起動後に1回だけ数え、\n" +
                "`[AshlandsHeatCheck] PASS <条件名>: <実測>` の形でログに出す。実運用では false のままにする。");
            SelfCheckSabotage = config.Bind(Section, "SelfCheckSabotage", false,
                "検証専用。true の間、炎と解放の頭打ち（StageCap）が効かない（わざと壊す）。自己検査が FAIL を出すことを確かめるためのもの。\n" +
                "🔴 実運用では false のままにする。");

            // マルチではサーバーの値に揃える。バーの描き方（ShowBar・BarOffsetY）は各自の画面のことなので揃えない。
            ServerConfig.Register("ahOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("ahExtra", () => ExtraWeapons.Value);
            ServerConfig.Register("ahNoHeat", () => ExcludeWeapons.Value);
            ServerConfig.Register("ahHit", () => ServerConfig.Num(HeatPerHit.Value));
            ServerConfig.Register("ahBlk", () => ServerConfig.Num(BlockHeat.Value));
            ServerConfig.Register("ahPar", () => ServerConfig.Num(ParryHeat.Value));
            ServerConfig.Register("ahCD", () => ServerConfig.Num(CoolDelay.Value));
            ServerConfig.Register("ahCPS", () => ServerConfig.Num(CoolPerSecond.Value));
            ServerConfig.Register("ahFire", () => ServerConfig.Num(FireAtFull.Value));
            ServerConfig.Register("ahRMin", () => ServerConfig.Num(ReleaseMin.Value));
            ServerConfig.Register("ahRFull", () => ServerConfig.Num(ReleaseAtFull.Value));
            ServerConfig.Register("ahCap", () => ServerConfig.Num(StageCap.Value));
            ServerConfig.Register("ahGrace", () => ServerConfig.Num(OverheatGrace.Value));
            ServerConfig.Register("ahLock", () => ServerConfig.Num(LockSeconds.Value));
        }

        public static bool On
        {
            get { return Enabled != null && ServerConfig.GetInt("ahOn", Enabled.Value ? 1 : 0) == 1; }
        }

        public static string ExtraNow { get { return ExtraWeapons == null ? "" : ServerConfig.GetString("ahExtra", ExtraWeapons.Value); } }
        public static string ExcludeWeaponsNow { get { return ExcludeWeapons == null ? "" : ServerConfig.GetString("ahNoHeat", ExcludeWeapons.Value); } }
        public static float PerHit { get { return F("ahHit", HeatPerHit); } }
        public static float Block { get { return F("ahBlk", BlockHeat); } }
        public static float Parry { get { return F("ahPar", ParryHeat); } }
        public static float Delay { get { return F("ahCD", CoolDelay); } }
        public static float CoolRate { get { return F("ahCPS", CoolPerSecond); } }
        public static float FireFull { get { return F("ahFire", FireAtFull); } }
        public static float RMin { get { return F("ahRMin", ReleaseMin); } }
        public static float RFull { get { return F("ahRFull", ReleaseAtFull); } }
        public static float Cap { get { return F("ahCap", StageCap); } }
        public static float Grace { get { return F("ahGrace", OverheatGrace); } }
        public static float Lock { get { return F("ahLock", LockSeconds); } }
        public static bool Sabotage { get { return SelfCheckSabotage != null && SelfCheckSabotage.Value; } }

        private static float F(string key, ConfigEntry<float> e)
        {
            return e == null ? 0f : ServerConfig.GetFloat(key, e.Value);
        }
    }

    internal static class AshlandsHeat
    {
        public const string Tag = "[AshlandsHeat] ";
        public const float Max = 100f;
        private const float Eps = 0.001f;

        // 種類ごとの罰（設計 §2 の推奨。cfg にはしない＝表と同じ数字をここに1か所だけ持つ）
        public const float ThrowLockSeconds = 8f;       // 槍: 投げられない
        public const float BowLockSeconds = 10f;        // 弓: 撃てない
        public const float GreatswordBurn = 20f;        // 大剣: 自分に返る
        public const float SledgeBurn = 40f;            // 大槌: 足元が噴く
        public const float FistBurnPerPunch = 5f;       // 拳: 殴るたびに
        public const float FistBurnSeconds = 5f;
        public const float BattleaxeStaminaAtFull = 5f; // 両手斧: 当てるたびに戻るスタミナ（満タンで）
        public const float StaggerAtFull = 0.5f;        // 棍・大槌: よろめかせる力（満タンで +50%）
        public const float PushAtFull = 0.5f;           // 拳: 吹き飛ばす力（満タンで +50%）
        public const float PolearmSlow = 0.5f;          // 長柄: 足 −50%
        public const float PolearmSlowSeconds = 5f;
        public const float CrossbowSlow = 0.8f;         // 弩: 足 −80%
        public const float CrossbowSlowSeconds = 10f;
        public const float EitrStopSeconds = 8f;        // 炎の杖: エイトルが戻らない
        public const float BleedPerSecond = 4f;         // 血の杖: 毎秒
        public const float BleedSeconds = 5f;
        public const float BowBuffSeconds = 5f;         // 弓: 焔の弦
        public const int BrandMinSeconds = 5;           // 弩: 焼き印 5＋熱÷20 秒
        public const int BrandMaxSeconds = 10;
        public const float BrandDamagePerSecond = 0.1f; // 弩: 起爆 = 残り秒数 × 弩のダメージ × 10%
        public const float BrandRange = 50f;
        public const float SwingGap = 0.25f;            // 1振り1回: これより短い間の当たりは同じ振り

        // ------------------------------------------------------------------
        // 核（純粋な関数。自己検査はここを数える）
        // ------------------------------------------------------------------

        /// <summary>いまの熱。最後に溜まったとき（lastGain）の熱 baseHeat から、delay 秒後に毎秒 perSecond ずつ冷める。</summary>
        public static float HeatAt(float baseHeat, float lastGain, float now, float delay, float perSecond)
        {
            float cooling = now - lastGain - Mathf.Max(0f, delay);
            float v = cooling <= 0f ? baseHeat : baseHeat - Mathf.Max(0f, perSecond) * cooling;
            return Mathf.Clamp(v, 0f, Max);
        }

        public static float Gain(float heat, float add)
        {
            return Mathf.Clamp(heat + add, 0f, Max);
        }

        public static bool IsFull(float heat)
        {
            return heat >= Max - Eps;
        }

        /// <summary>一撃に乗る炎の割合（一撃のダメージに対して）。武器のダメージ＋炎が上限 stageCap を超えない所で頭打ち。</summary>
        public static float FireRatio(float heat, float atFull, float itemTotal, float stageCap, bool sabotage)
        {
            float r = Mathf.Max(0f, atFull) * Mathf.Clamp01(heat / Max);
            if (sabotage || itemTotal <= 0f || stageCap <= 0f) return r;   // 🔴 sabotage は自己検査用のわざとの壊し方
            return Mathf.Min(r, Mathf.Max(0f, stageCap / itemTotal - 1f));
        }

        public static bool CanRelease(float heat, float min)
        {
            return heat > 0f && heat >= min;
        }

        /// <summary>解放の倍率。1＋熱/100×atFull。上限 stageCap ÷ 武器のダメージ を超えない（強い武器ほど伸びが小さい）。</summary>
        public static float ReleaseMult(float heat, float atFull, float itemTotal, float stageCap, bool sabotage)
        {
            float m = 1f + Mathf.Max(0f, atFull) * Mathf.Clamp01(heat / Max);
            if (sabotage || itemTotal <= 0f || stageCap <= 0f) return m;
            return Mathf.Min(m, Mathf.Max(1f, stageCap / itemTotal));
        }

        /// <summary>オーバーヒートするか。主攻撃・満タン・満タンになってから grace 秒より後。</summary>
        public static bool ShouldOverheat(float heat, bool secondary, float fullFor, float grace)
        {
            return !secondary && IsFull(heat) && fullFor >= grace;
        }

        /// <summary>焼き印の秒数（5＋熱÷20 を整数に丸め、5〜10）。</summary>
        public static int BrandSeconds(float heat)
        {
            int s = Mathf.RoundToInt(BrandMinSeconds + Mathf.Clamp(heat, 0f, Max) / 20f);
            return Mathf.Clamp(s, BrandMinSeconds, BrandMaxSeconds);
        }

        /// <summary>片手で、盾が肩代わりできる種類か。</summary>
        public static bool ShieldCanTake(AshlandsItems.Kind k)
        {
            return k == AshlandsItems.Kind.Sword || k == AshlandsItems.Kind.Axe || k == AshlandsItems.Kind.Club ||
                   k == AshlandsItems.Kind.Knife || k == AshlandsItems.Kind.Spear;
        }

        // ------------------------------------------------------------------
        // 状態効果（表示と罰。ObjectDB に足す）
        // ------------------------------------------------------------------

        public const string SeLock = "EverheimAsh_Lock";
        public const string SeThrowLock = "EverheimAsh_ThrowLock";
        public const string SeShieldLock = "EverheimAsh_ShieldLock";
        public const string SeSlow50 = "EverheimAsh_Slow50";
        public const string SeSlow80 = "EverheimAsh_Slow80";
        public const string SeNoEitr = "EverheimAsh_NoEitr";
        public const string SeBleed = "EverheimAsh_Bleed";
        public const string SeFistBurn = "EverheimAsh_FistBurn";
        public const string SeBowstring = "EverheimAsh_Bowstring";
        public const string SeBrandPrefix = "EverheimAshBrand";
        public const string SeBrandClear = "EverheimAshBrandClear";

        public static readonly int BrandClearHash = SeBrandClear.GetStableHashCode();
        private static readonly Dictionary<int, int> BrandSecondsByHash = new Dictionary<int, int>();
        public static readonly List<int> BrandHashes = new List<int>();

        static AshlandsHeat()
        {
            for (int s = BrandMinSeconds; s <= BrandMaxSeconds; s++)
            {
                int h = (SeBrandPrefix + s.ToString(CultureInfo.InvariantCulture)).GetStableHashCode();
                BrandSecondsByHash[h] = s;
                BrandHashes.Add(h);
            }
        }

        public static int BrandHash(int seconds)
        {
            return (SeBrandPrefix + Mathf.Clamp(seconds, BrandMinSeconds, BrandMaxSeconds).ToString(CultureInfo.InvariantCulture)).GetStableHashCode();
        }

        public static void RegisterEffects(ObjectDB db)
        {
            if (db == null || db.m_StatusEffects == null) return;
            var have = new HashSet<string>(StringComparer.Ordinal);
            Sprite icon = null, wet = null;
            foreach (StatusEffect s in db.m_StatusEffects)
            {
                if (s == null) continue;
                have.Add(s.name);
                if (s.name == "Burning" && s.m_icon != null) icon = s.m_icon;
                if (s.name == "Wet" && s.m_icon != null) wet = s.m_icon;
            }
            if (icon == null) icon = wet;

            int added = 0;
            added += Add(db, have, Stats(SeLock, "オーバーヒート", "熱で武器が振れない。持ち替えれば別の武器は振れる。", icon, 5f));
            added += Add(db, have, Stats(SeThrowLock, "オーバーヒート（投げ）", "熱で槍が投げられない。突きは出る。", icon, ThrowLockSeconds));
            added += Add(db, have, Stats(SeShieldLock, "盾が焼けている", "盾が熱を肩代わりした。しばらく構えられない。武器は振れる。", icon, 5f));
            SE_Stats slow50 = Stats(SeSlow50, "オーバーヒート（足）", "熱で足が重い。", icon, PolearmSlowSeconds);
            slow50.m_speedModifier = -PolearmSlow;
            added += Add(db, have, slow50);
            SE_Stats slow80 = Stats(SeSlow80, "オーバーヒート（足）", "熱で足がほとんど動かない。", icon, CrossbowSlowSeconds);
            slow80.m_speedModifier = -CrossbowSlow;
            added += Add(db, have, slow80);
            SE_Stats noEitr = Stats(SeNoEitr, "オーバーヒート（エイトル）", "熱でエイトルが戻らない。", icon, EitrStopSeconds);
            noEitr.m_eitrRegenMultiplier = 0f;
            added += Add(db, have, noEitr);
            added += Add(db, have, Stats(SeBleed, "オーバーヒート（血）", "熱で血が流れる。毎秒体力が減る（体力1で止まる）。", icon, BleedSeconds));
            added += Add(db, have, Stats(SeFistBurn, "拳が焼けている", "殴るたびに自分の体力が減る（体力1で止まる）。", icon, FistBurnSeconds));
            added += Add(db, have, Stats(SeBowstring, "焔の弦", "熱を解放した。しばらく矢が強い。", icon, BowBuffSeconds));

            for (int s = BrandMinSeconds; s <= BrandMaxSeconds; s++)
            {
                SE_Stats brand = Stats(SeBrandPrefix + s.ToString(CultureInfo.InvariantCulture), "焼き印", "弩の焼き印。物理に弱くなる。", icon, s);
                brand.m_mods = new List<HitData.DamageModPair>
                {
                    new HitData.DamageModPair { m_type = HitData.DamageType.Blunt, m_modifier = HitData.DamageModifier.SlightlyWeak },
                    new HitData.DamageModPair { m_type = HitData.DamageType.Slash, m_modifier = HitData.DamageModifier.SlightlyWeak },
                    new HitData.DamageModPair { m_type = HitData.DamageType.Pierce, m_modifier = HitData.DamageModifier.SlightlyWeak },
                };
                added += Add(db, have, brand);
            }
            if (!have.Contains(SeBrandClear))
            {
                SE_AshBrandClear clear = ScriptableObject.CreateInstance<SE_AshBrandClear>();
                clear.name = SeBrandClear;
                clear.m_name = "焼き印の起爆";
                clear.m_ttl = 0.1f;
                db.m_StatusEffects.Add(clear);
                have.Add(SeBrandClear);
                added++;
            }

            if (added == 0) return;
            var upd = AccessTools.Method(typeof(ObjectDB), "UpdateRegisters");
            if (upd != null)
            {
                try { upd.Invoke(db, null); }
                catch (Exception e) { Plugin.Log.LogWarning(Tag + "ObjectDB.UpdateRegisters で例外: " + e.Message); }
            }
            Plugin.Log.LogInfo(Tag + "状態効果を " + added + " 件登録した（オーバーヒートの罰・焔の弦・焼き印 " + BrandMinSeconds + "〜" + BrandMaxSeconds + "秒・起爆）。");
        }

        private static SE_Stats Stats(string assetName, string shown, string tip, Sprite icon, float ttl)
        {
            SE_Stats se = ScriptableObject.CreateInstance<SE_Stats>();
            se.name = assetName;   // 🔴 ハッシュはこの name から取られる
            se.m_name = shown;
            se.m_tooltip = tip;
            se.m_icon = icon;
            se.m_ttl = ttl;
            return se;
        }

        private static int Add(ObjectDB db, HashSet<string> have, StatusEffect se)
        {
            if (have.Contains(se.name)) { UnityEngine.Object.Destroy(se); return 0; }
            db.m_StatusEffects.Add(se);
            have.Add(se.name);
            return 1;
        }

        /// <summary>本人に効果を付ける（あれば時間を戻す）。秒数は呼ぶ側の値で上書きする（サーバーの値に揃えるため）。</summary>
        private static void ApplySE(Player p, string name, float ttl)
        {
            SEMan sem = p.GetSEMan();
            if (sem == null) return;
            int hash = name.GetStableHashCode();
            StatusEffect se = sem.GetStatusEffect(hash);
            if (se == null) se = sem.AddStatusEffect(hash, true);
            if (se == null) return;
            se.m_ttl = ttl;
            se.ResetTime();
        }

        // ------------------------------------------------------------------
        // 状態（この端末の本人ぶん。武器の品ごと）
        // ------------------------------------------------------------------

        private sealed class State
        {
            public float Base;
            public float LastGain = -9999f;
            public float FullSince = -1f;
            public float LastSwingGain = -9999f;
            public float LockUntil;
            public float ThrowLockUntil;
            public float PrimaryHoldUntil;
            public bool Announced;
        }

        private static readonly ConditionalWeakTable<ItemDrop.ItemData, State> _states = new ConditionalWeakTable<ItemDrop.ItemData, State>();
        private static float _blockLockUntil, _fistBurnUntil, _bleedUntil, _bleedAcc;
        private static float _bowBuffUntil, _bowBuffMult = 1f;
        private static ItemDrop.ItemData _bowBuffItem;
        private static readonly Dictionary<ZDOID, float> _brands = new Dictionary<ZDOID, float>();
        private static float _lastLockMsg = -9999f;

        private static readonly AccessTools.FieldRef<Humanoid, Attack> RCurrentAttack =
            AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");
        private static readonly AccessTools.FieldRef<Player, float> RQueuedAttackTimer =
            AccessTools.FieldRefAccess<Player, float>("m_queuedAttackTimer");
        private const float PrimaryHoldSeconds = 0.6f;   // オーバーヒートの直後に主攻撃を落とす秒数（押しっぱなしの再試行を止める）
        private static readonly AccessTools.FieldRef<Humanoid, float> RBlockTimer =
            AccessTools.FieldRefAccess<Humanoid, float>("m_blockTimer");
        private static readonly Func<Humanoid, bool> DHaveQueuedChain =
            AccessTools.MethodDelegate<Func<Humanoid, bool>>(AccessTools.Method(typeof(Humanoid), "HaveQueuedChain"));

        private static State StateOf(ItemDrop.ItemData item)
        {
            return _states.GetValue(item, _ => new State());
        }

        private static float HeatOf(State s, float now)
        {
            return HeatAt(s.Base, s.LastGain, now, AshlandsHeatConfig.Delay, AshlandsHeatConfig.CoolRate);
        }

        /// <summary>その品のいまの熱（HUD・自己検査・ほかのモジュール用）。</summary>
        public static float HeatOf(ItemDrop.ItemData item)
        {
            if (item == null) return 0f;
            State s;
            return _states.TryGetValue(item, out s) ? HeatOf(s, Time.time) : 0f;
        }

        private static float FullFor(State s, float heat, float now)
        {
            if (!IsFull(heat)) { s.FullSince = -1f; return 0f; }
            if (s.FullSince < 0f) s.FullSince = now;
            return now - s.FullSince;
        }

        private static void AddHeat(Player p, ItemDrop.ItemData item, State s, float amount, float now)
        {
            float before = HeatOf(s, now);
            float after = Gain(before, amount);
            s.Base = after;
            s.LastGain = now;
            if (IsFull(after))
            {
                if (!IsFull(before) || s.FullSince < 0f) s.FullSince = now;
                if (!s.Announced)
                {
                    s.Announced = true;
                    p.Message(MessageHud.MessageType.Center, "熱が満タン — " + ReleaseLabel() + "で解放（このまま振るとオーバーヒート）");
                }
            }
            else
            {
                s.FullSince = -1f;
                s.Announced = false;
            }
        }

        private static void ResetHeat(State s, float now)
        {
            s.Base = 0f;
            s.LastGain = now;
            s.FullSince = -1f;
            s.Announced = false;
        }

        /// <summary>自分への罰。鎧で消えないよう体力を直に減らす（血の魔法と同じ UseHealth）。体力1で止める。</summary>
        private static void SelfHurt(Player p, float amount)
        {
            if (p == null || p.IsDead() || amount <= 0f) return;
            float take = Mathf.Min(amount, Mathf.Max(0f, p.GetHealth() - 1f));
            if (take > 0f) p.UseHealth(take);
        }

        private static bool IsLocal(Character c, out Player p)
        {
            p = c as Player;
            return p != null && p == Player.m_localPlayer;
        }

        private static bool HeatWeapon(Player p, out ItemDrop.ItemData w)
        {
            w = p.GetCurrentWeapon();
            return w != null && AshlandsItems.IsHeatItem(w) && AshlandsItems.KindOf(w) != AshlandsItems.Kind.Shield;
        }

        /// <summary>バニラの StartAttack が攻撃を始めない場面（先頭の条件と同じ）。そこでは熱の罰を出さない。</summary>
        private static bool WouldRefuse(Player p, ItemDrop.ItemData w)
        {
            if ((p.InAttack() && !DHaveQueuedChain(p)) || p.InDodge() || !p.CanMove() || p.IsKnockedBack() || p.IsStaggering() || p.InMinorAction())
                return true;
            if (!w.HavePrimaryAttack()) return true;
            // Attack.Start が後で断る場面（装填・スタミナ・エイトル）。消費は技能や効果で減るので、半分も無いときだけ「振れない」とみなす
            Attack a = w.m_shared.m_attack;
            if (a.m_requiresReload && !p.IsWeaponLoaded()) return true;
            if (a.m_attackStamina > 0f && !p.HaveStamina(a.m_attackStamina * 0.5f)) return true;
            if (a.m_attackEitr > 0f && !p.HaveEitr(a.m_attackEitr * 0.5f)) return true;
            return false;
        }

        // ------------------------------------------------------------------
        // 攻撃の始まり（Humanoid.StartAttack の前と後）
        // ------------------------------------------------------------------

        /// <summary>false を返すと攻撃を始めない（使えない間・オーバーヒート）。</summary>
        public static bool OnStartAttackPrefix(Humanoid h, bool secondary)
        {
            if (!AshlandsHeatConfig.On) return true;
            Player p;
            if (!IsLocal(h, out p)) return true;
            ItemDrop.ItemData w;
            if (!HeatWeapon(p, out w)) return true;
            float now = Time.time;
            State s = StateOf(w);

            if (!secondary && now < s.PrimaryHoldUntil) return false;
            float until = Mathf.Max(s.LockUntil, secondary ? s.ThrowLockUntil : 0f);
            if (now < until)
            {
                if (now - _lastLockMsg > 1f)
                {
                    _lastLockMsg = now;
                    p.Message(MessageHud.MessageType.TopLeft, "オーバーヒート中（あと " + Mathf.CeilToInt(until - now) + " 秒）");
                }
                return false;
            }
            if (secondary || WouldRefuse(p, w)) return true;

            float heat = HeatOf(s, now);
            if (!ShouldOverheat(heat, false, FullFor(s, heat, now), AshlandsHeatConfig.Grace)) return true;
            Overheat(p, w, s, now);
            return false;
        }

        public static void OnStartAttackPostfix(Humanoid h, bool secondary, bool result)
        {
            if (!result || !AshlandsHeatConfig.On) return;
            Player p;
            if (!IsLocal(h, out p)) return;
            ItemDrop.ItemData w;
            if (!HeatWeapon(p, out w)) return;
            float now = Time.time;
            AshlandsItems.Kind k = AshlandsItems.KindOf(w);
            if (k == AshlandsItems.Kind.Fist && now < _fistBurnUntil) SelfHurt(p, FistBurnPerPunch);
            if (!secondary) return;
            if (ReleaseKeyName() != null && now >= _releaseArmedUntil) return;   // 専用キーのときは、ふつうの副攻撃で熱を使わない
            _releaseArmedUntil = -1f;

            State s = StateOf(w);
            float heat = HeatOf(s, now);
            if (!CanRelease(heat, AshlandsHeatConfig.RMin)) return;
            float itemTotal = w.GetDamage().GetTotalDamage();
            float mult = ReleaseMult(heat, AshlandsHeatConfig.RFull, itemTotal, AshlandsHeatConfig.Cap, AshlandsHeatConfig.Sabotage);

            if (k == AshlandsItems.Kind.Bow)
            {
                _bowBuffItem = w;
                _bowBuffMult = mult;
                _bowBuffUntil = now + BowBuffSeconds;
                ApplySE(p, SeBowstring, BowBuffSeconds);
                p.Message(MessageHud.MessageType.TopLeft, "焔の弦 — " + BowBuffSeconds.ToString("0", CultureInfo.InvariantCulture) + "秒 矢 ×" + mult.ToString("0.00", CultureInfo.InvariantCulture));
            }
            else if (k == AshlandsItems.Kind.Crossbow)
            {
                int n = Detonate(p, w, now);
                p.Message(MessageHud.MessageType.TopLeft, n > 0 ? "焼き印を起爆（" + n + " 体）" : "焼き印の付いた敵がいない");
            }
            else
            {
                Attack a = RCurrentAttack(p);
                if (a == null) return;
                a.m_damageMultiplier *= mult;
                p.Message(MessageHud.MessageType.TopLeft, "熱を解放 ×" + mult.ToString("0.00", CultureInfo.InvariantCulture));
            }
            FirstN.Log("ash-release", 5, Tag + "解放 kind=" + k + " heat=" + heat.ToString("0", CultureInfo.InvariantCulture) +
                       " 倍率=" + mult.ToString("0.00", CultureInfo.InvariantCulture) + " 武器=" + itemTotal.ToString("0", CultureInfo.InvariantCulture));
            ResetHeat(s, now);
        }

        private static void Overheat(Player p, ItemDrop.ItemData w, State s, float now)
        {
            ResetHeat(s, now);
            // 🔴 バニラ（Player.UpdateAttack）は StartAttack が失敗すると予約を残し、次の物理更新でもう一度振る。
            //    熱は 0 になっているので、そのままだと罰と振りの両方が出る。予約を消し、押しっぱなしの分も少しの間落とす。
            RQueuedAttackTimer(p) = 0f;
            s.PrimaryHoldUntil = now + PrimaryHoldSeconds;
            AshlandsItems.Kind k = AshlandsItems.KindOf(w);
            float lockSec = AshlandsHeatConfig.Lock;
            ItemDrop.ItemData left = p.LeftItem;
            bool shield = ShieldCanTake(k) && left != null && left.m_shared.m_itemType == ItemDrop.ItemData.ItemType.Shield;
            string what;
            if (shield)
            {
                _blockLockUntil = now + lockSec;
                ApplySE(p, SeShieldLock, lockSec);
                what = "盾が肩代わりした（" + Sec(lockSec) + "秒 構えられない）";
            }
            else
            {
                switch (k)
                {
                    case AshlandsItems.Kind.Greatsword:
                        SelfHurt(p, GreatswordBurn);
                        what = "炎が自分に返った（体力 −" + Sec(GreatswordBurn) + "）";
                        break;
                    case AshlandsItems.Kind.Battleaxe:
                        float rate = Game.m_staminaRate > 0f ? Game.m_staminaRate : 1f;
                        p.UseStamina(p.GetStamina() / rate + 1f);
                        what = "息が切れた（スタミナ 0）";
                        break;
                    case AshlandsItems.Kind.Sledge:
                        SelfHurt(p, SledgeBurn);
                        what = "足元が噴いた（体力 −" + Sec(SledgeBurn) + "）";
                        break;
                    case AshlandsItems.Kind.Spear:
                        s.ThrowLockUntil = now + ThrowLockSeconds;
                        ApplySE(p, SeThrowLock, ThrowLockSeconds);
                        what = Sec(ThrowLockSeconds) + "秒 投げられない（突きは出る）";
                        break;
                    case AshlandsItems.Kind.Polearm:
                        ApplySE(p, SeSlow50, PolearmSlowSeconds);
                        what = Sec(PolearmSlowSeconds) + "秒 足が重い";
                        break;
                    case AshlandsItems.Kind.Fist:
                        _fistBurnUntil = now + FistBurnSeconds;
                        ApplySE(p, SeFistBurn, FistBurnSeconds);
                        what = Sec(FistBurnSeconds) + "秒 殴るたびに拳が焼ける";
                        break;
                    case AshlandsItems.Kind.Bow:
                        s.LockUntil = now + BowLockSeconds;
                        ApplySE(p, SeLock, BowLockSeconds);
                        what = Sec(BowLockSeconds) + "秒 撃てない";
                        break;
                    case AshlandsItems.Kind.Crossbow:
                        ApplySE(p, SeSlow80, CrossbowSlowSeconds);
                        what = Sec(CrossbowSlowSeconds) + "秒 足がほとんど動かない";
                        break;
                    case AshlandsItems.Kind.FireStaff:
                        ApplySE(p, SeNoEitr, EitrStopSeconds);
                        what = Sec(EitrStopSeconds) + "秒 エイトルが戻らない";
                        break;
                    case AshlandsItems.Kind.BloodStaff:
                        _bleedUntil = now + BleedSeconds;
                        _bleedAcc = 0f;
                        ApplySE(p, SeBleed, BleedSeconds);
                        what = Sec(BleedSeconds) + "秒 血が流れる";
                        break;
                    default:   // 片手剣・片手斧・片手棍・短剣
                        s.LockUntil = now + lockSec;
                        ApplySE(p, SeLock, lockSec);
                        what = Sec(lockSec) + "秒 振れない";
                        break;
                }
            }
            p.Message(MessageHud.MessageType.Center, "オーバーヒート — " + what);
            FirstN.Log("ash-overheat", 5, Tag + "オーバーヒート kind=" + k + " 盾が肩代わり=" + shield);
        }

        private static string Sec(float v)
        {
            return v.ToString("0", CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------------
        // 当たり（攻撃した本人の端末）
        // ------------------------------------------------------------------

        /// <summary>Character.Damage の後。熱が溜まる・両手斧のスタミナ・焼き印の記録。</summary>
        public static void OnDamage(Character victim, HitData hit)
        {
            if (!AshlandsHeatConfig.On || victim == null || hit == null) return;
            if (hit.m_statusEffectHash == BrandClearHash) return;   // 起爆そのものでは溜めない
            Player p;
            if (!IsLocal(hit.GetAttacker(), out p) || victim == p) return;
            // 相手の持ち主の端末で捨てられる当たり（死んだ相手・回避の無敵）では溜めない
            if (victim.IsDead() || (hit.m_dodgeable && victim.InDodge())) return;
            ItemDrop.ItemData w;
            if (!HeatWeapon(p, out w) || hit.m_skill != w.m_shared.m_skillType) return;
            float now = Time.time;

            int brandSec;
            if (BrandSecondsByHash.TryGetValue(hit.m_statusEffectHash, out brandSec))
            {
                if (_brands.Count > 64) Prune(now);
                _brands[victim.GetZDOID()] = now + brandSec;
            }

            if (hit.GetTotalDamage() <= 0f) return;
            State s = StateOf(w);
            if (now - s.LastSwingGain < SwingGap) return;   // 1振りで何体に当てても1回
            s.LastSwingGain = now;
            float before = HeatOf(s, now);
            if (AshlandsItems.KindOf(w) == AshlandsItems.Kind.Battleaxe)
                p.AddStamina(BattleaxeStaminaAtFull * before / Max);
            AddHeat(p, w, s, AshlandsHeatConfig.PerHit, now);
        }

        private static void Prune(float now)
        {
            var dead = new List<ZDOID>();
            foreach (KeyValuePair<ZDOID, float> kv in _brands) if (kv.Value <= now) dead.Add(kv.Key);
            foreach (ZDOID id in dead) _brands.Remove(id);
        }

        /// <summary>弩の解放。50m 以内の焼き印の付いた敵へ、残り秒数 × 弩のダメージ × 10% の炎。印は起爆の状態効果で消す。</summary>
        private static int Detonate(Player p, ItemDrop.ItemData w, float now)
        {
            float per = w.GetDamage().GetTotalDamage() * BrandDamagePerSecond;
            int n = 0;
            List<Character> all = Character.GetAllCharacters();
            for (int i = 0; i < all.Count; i++)
            {
                Character c = all[i];
                if (c == null || c == p || c.IsDead()) continue;
                float until;
                if (!_brands.TryGetValue(c.GetZDOID(), out until)) continue;
                float remain = until - now;
                if (remain <= 0f) continue;
                if (Vector3.Distance(c.transform.position, p.transform.position) > BrandRange) continue;
                HitData hit = new HitData();
                hit.m_damage.m_fire = remain * per;
                hit.m_point = c.GetCenterPoint();
                hit.m_dir = Vector3.up;
                hit.m_skill = Skills.SkillType.Crossbows;
                hit.m_hitType = HitData.HitType.PlayerHit;
                hit.m_statusEffectHash = BrandClearHash;
                hit.m_ranged = true;
                hit.m_blockable = false;
                hit.m_dodgeable = false;
                hit.SetAttacker(p);
                c.Damage(hit);
                _brands.Remove(c.GetZDOID());   // 起爆した相手だけ消す（50m の外の印は残す）
                n++;
            }
            Prune(now);
            return n;
        }

        /// <summary>SEMan.ModifyAttack の後。炎・焔の弦・焼き印・よろめき・吹き飛ばし。</summary>
        public static void OnModifyAttack(Character attacker, Skills.SkillType skill, ref HitData hit)
        {
            if (!AshlandsHeatConfig.On || hit == null) return;
            Player p;
            if (!IsLocal(attacker, out p)) return;
            ItemDrop.ItemData w;
            if (!HeatWeapon(p, out w) || skill != w.m_shared.m_skillType) return;
            float now = Time.time;
            State s;
            float heat = _states.TryGetValue(w, out s) ? HeatOf(s, now) : 0f;
            float frac = heat / Max;
            AshlandsItems.Kind k = AshlandsItems.KindOf(w);

            if (k == AshlandsItems.Kind.Bow && w == _bowBuffItem && now < _bowBuffUntil && _bowBuffMult > 1f)
                hit.m_damage.Modify(_bowBuffMult);

            if (heat > 0f)
            {
                float total = hit.GetTotalDamage();
                float ratio = FireRatio(heat, AshlandsHeatConfig.FireFull, w.GetDamage().GetTotalDamage(), AshlandsHeatConfig.Cap, AshlandsHeatConfig.Sabotage);
                if (total > 0f && ratio > 0f) hit.m_damage.m_fire += total * ratio;
                if (k == AshlandsItems.Kind.Club || k == AshlandsItems.Kind.Sledge) hit.m_staggerMultiplier *= 1f + StaggerAtFull * frac;
                if (k == AshlandsItems.Kind.Fist) hit.m_pushForce *= 1f + PushAtFull * frac;
            }

            if (k == AshlandsItems.Kind.Crossbow && hit.m_statusEffectHash == 0)
                hit.m_statusEffectHash = BrandHash(BrandSeconds(heat));
        }

        /// <summary>Humanoid.BlockAttack の後（受けた本人の端末）。盾で受けたら右手の灰の地の武器に熱。</summary>
        public static void OnBlocked(Humanoid h, bool blocked)
        {
            if (!blocked || !AshlandsHeatConfig.On) return;
            Player p;
            if (!IsLocal(h, out p)) return;
            if (!p.HaveStamina() || p.IsStaggering()) return;   // 崩された受け（BlockAttack は true でも受けられていない）
            ItemDrop.ItemData blocker = Shields.BlockerOf(p);
            if (blocker == null || blocker.m_shared.m_itemType != ItemDrop.ItemData.ItemType.Shield) return;
            ItemDrop.ItemData w = p.RightItem;
            if (w == null || !AshlandsItems.IsHeatItem(w) || AshlandsItems.KindOf(w) == AshlandsItems.Kind.Shield) return;
            float timer = RBlockTimer(p);
            bool parry = blocker.m_shared.m_timedBlockBonus > 1f && timer != -1f && timer < Shields.ParryWindow(p);
            AddHeat(p, w, StateOf(w), parry ? AshlandsHeatConfig.Parry : AshlandsHeatConfig.Block, Time.time);
        }

        // ------------------------------------------------------------------
        // 入力（Player.SetControls の前）: 使えない間の入力を落とす
        // ------------------------------------------------------------------

        public static void OnControls(Player p, ref bool attack, ref bool attackHold, ref bool secondaryAttack,
            ref bool secondaryAttackHold, ref bool block, ref bool blockHold)
        {
            if (!AshlandsHeatConfig.On || p == null || p != Player.m_localPlayer) return;
            float now = Time.time;
            if (now < _blockLockUntil) { block = false; blockHold = false; }
            ItemDrop.ItemData w;
            bool heatWeapon = HeatWeapon(p, out w);
            bool pressed = ReleaseKeyPressed();
            if (!heatWeapon) return;
            State s;
            if (!_states.TryGetValue(w, out s)) return;
            if (pressed && CanRelease(HeatOf(s, now), AshlandsHeatConfig.RMin) && !TextFocus())
            {
                // 専用キーは副攻撃の入力に変える。攻撃の始まりの後置きがこの印を見て解放する。
                _releaseArmedUntil = now + 0.4f;
                secondaryAttack = true;
                secondaryAttackHold = true;
            }
            if (now < s.LockUntil) { attack = false; attackHold = false; secondaryAttack = false; secondaryAttackHold = false; }
            else if (now < s.ThrowLockUntil) { secondaryAttack = false; secondaryAttackHold = false; }
            if (now < s.PrimaryHoldUntil) { attack = false; attackHold = false; }
        }

        // ------------------------------------------------------------------
        // 毎フレーム（Hud.Update の後）: 短剣のしゃがみ・血の杖・熱のバー
        // ------------------------------------------------------------------

        private static float _releaseArmedUntil = -1f;
        private static bool _releaseDown;
        private static string _releaseKeyName;
        private static KeyCode _releaseKey;

        private static string ReleaseKeyName()
        {
            string n = AshlandsHeatConfig.ReleaseKey == null ? "" : AshlandsHeatConfig.ReleaseKey.Value.Trim();
            if (n.Length == 0) return null;
            if (n != _releaseKeyName)
            {
                _releaseKeyName = n;
                try { _releaseKey = (KeyCode)Enum.Parse(typeof(KeyCode), n, true); }
                catch { _releaseKey = KeyCode.None; Plugin.Log.LogWarning(Tag + "解放のキー名 '" + n + "' を読めない"); }
            }
            return _releaseKey == KeyCode.None ? null : n;
        }

        private static string ReleaseLabel()
        {
            string n = ReleaseKeyName();
            return n == null ? "副攻撃" : n + " キー";
        }

        /// <summary>物理更新の中で呼ばれるので、GetKeyDown ではなく押された瞬間を自分で見る。</summary>
        private static bool ReleaseKeyPressed()
        {
            bool down = ReleaseKeyName() != null && Input.GetKey(_releaseKey);
            bool pressed = down && !_releaseDown;
            _releaseDown = down;
            return pressed;
        }

        private static bool TextFocus()
        {
            return InventoryGui.IsVisible() || Menu.IsVisible() || Minimap.IsOpen() || StoreGui.IsVisible()
                   || TextInput.IsVisible() || Console.IsVisible() || (Chat.instance != null && Chat.instance.HasFocus());
        }

        private static GameObject _barRoot;
        private static GuiBar[] _bars;
        private static readonly List<Animator> _barAnims = new List<Animator>();
        private static bool _barFailed;
        private static readonly Color Warm = new Color(1f, 0.55f, 0.15f, 1f);
        private static readonly Color Hot = new Color(1f, 0.15f, 0.1f, 1f);
        private static readonly Color Blink = new Color(1f, 0.95f, 0.6f, 1f);

        public static void OnHudUpdate(Hud hud)
        {
            if (hud == null) return;
            Player p = Player.m_localPlayer;
            if (!AshlandsHeatConfig.On || p == null || p.IsDead())
            {
                HideBar();
                return;
            }
            float now = Time.time;

            if (now < _bleedUntil)
            {
                _bleedAcc += Time.deltaTime;
                while (_bleedAcc >= 1f) { _bleedAcc -= 1f; SelfHurt(p, BleedPerSecond); }
            }

            ItemDrop.ItemData w;
            if (!HeatWeapon(p, out w)) { HideBar(); return; }
            State s = StateOf(w);
            float heat = HeatOf(s, now);
            float delay = AshlandsHeatConfig.Delay;
            // 短剣: しゃがんでいる間は冷めない（冷め始める点を今へずらし続ける）
            if (AshlandsItems.KindOf(w) == AshlandsItems.Kind.Knife && p.IsCrouching() && now - s.LastGain > delay)
            {
                s.Base = heat;
                s.LastGain = now - delay;
            }
            if (!IsFull(heat)) { s.FullSince = -1f; s.Announced = false; }
            DrawBar(hud, heat, now);
        }

        private static void HideBar()
        {
            if (_barRoot != null && _barRoot.activeSelf) _barRoot.SetActive(false);
        }

        private static void DrawBar(Hud hud, float heat, float now)
        {
            if (_barFailed) return;
            try
            {
                if (AshlandsHeatConfig.ShowBar == null || !AshlandsHeatConfig.ShowBar.Value) { HideBar(); return; }
                if (_barRoot == null && !BuildBar(hud)) return;
                if (!_barRoot.activeSelf) _barRoot.SetActive(true);
                Color c = Color.Lerp(Warm, Hot, heat / Max);
                if (IsFull(heat) && Mathf.Repeat(now, 0.5f) < 0.25f) c = Blink;   // 満タンは点滅で知らせる
                foreach (Animator a in _barAnims)
                    if (a != null) a.SetBool("Visible", true);
                foreach (GuiBar bar in _bars)
                {
                    if (bar == null) continue;
                    bar.SetMaxValue(Max);
                    bar.SetValue(heat);
                    bar.SetColor(c);
                }
            }
            catch (Exception e)
            {
                _barFailed = true;
                Plugin.Log.LogWarning(Tag + "熱のバーを描けなかったので、バーだけ止めた: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static bool BuildBar(Hud hud)
        {
            RectTransform src = hud.m_staminaBar2Root;
            if (src == null) { _barFailed = true; return false; }
            GameObject go = UnityEngine.Object.Instantiate(src.gameObject, src.parent);
            go.name = "Everheim_AshlandsHeatBar";
            RectTransform rt = go.transform as RectTransform;
            if (rt != null)
                rt.anchoredPosition = src.anchoredPosition + new Vector2(0f, AshlandsHeatConfig.BarOffsetY.Value);

            // スタミナの数字（TextMeshPro）は複製に残さない。型を参照していないので、名前で見分けて止める（74_CapeFlight と同じ）。
            foreach (Behaviour b in go.GetComponentsInChildren<Behaviour>(true))
                if (b != null && b.GetType().Name.IndexOf("TextMeshPro", StringComparison.Ordinal) >= 0) b.enabled = false;

            _barAnims.Clear();
            foreach (Animator a in go.GetComponentsInChildren<Animator>(true))
            {
                if (a == null) continue;
                foreach (AnimatorControllerParameter prm in a.parameters)
                    if (prm.name == "Visible") { _barAnims.Add(a); break; }
            }
            _bars = go.GetComponentsInChildren<GuiBar>(true);
            _barRoot = go;
            if (_bars.Length == 0)
            {
                _barFailed = true;
                go.SetActive(false);
                Plugin.Log.LogWarning(Tag + "スタミナのバーの複製に GuiBar が無かったので、熱のバーを描かない。");
                return false;
            }
            return true;
        }

        // ------------------------------------------------------------------
        // 説明欄（武器の種類ごとの熱の決まり）
        // ------------------------------------------------------------------

        public static string TooltipLines(ItemDrop.ItemData item)
        {
            AshlandsItems.Kind k = AshlandsItems.KindOf(item);
            if (k == AshlandsItems.Kind.Shield)
                return "\n\n<color=orange>灰の地の熱</color>: 盾は熱を持たない。受けると右手の灰の地の武器に熱が溜まる（受け +" +
                       Sec(AshlandsHeatConfig.Block) + "・パリィ +" + Sec(AshlandsHeatConfig.Parry) + "）。";
            string passive, release = "副攻撃が強くなる（満タンで ×" + (1f + AshlandsHeatConfig.RFull).ToString("0.#", CultureInfo.InvariantCulture) + "・上限 " + Sec(AshlandsHeatConfig.Cap) + " まで）";
            string lockText = Sec(AshlandsHeatConfig.Lock) + "秒 振れない（盾を持っていれば盾が " + Sec(AshlandsHeatConfig.Lock) + "秒 構えられない）";
            string over;
            switch (k)
            {
                case AshlandsItems.Kind.Greatsword: passive = "炎が乗る"; over = "炎が自分に返る（体力 −" + Sec(GreatswordBurn) + "）"; break;
                case AshlandsItems.Kind.Battleaxe: passive = "炎が乗る。当てるたびにスタミナが戻る（満タンで +" + Sec(BattleaxeStaminaAtFull) + "）"; over = "スタミナが 0 になる"; break;
                case AshlandsItems.Kind.Club: passive = "炎が乗る。よろめかせる力が増す（満タンで ×1.5）"; over = lockText; break;
                case AshlandsItems.Kind.Sledge: passive = "炎が乗る。よろめかせる力が増す（満タンで ×1.5）"; over = "足元が噴く（体力 −" + Sec(SledgeBurn) + "）"; break;
                case AshlandsItems.Kind.Spear: passive = "炎が乗る（投げ槍にも）"; release = "投げが強くなる（満タンで ×2・上限 " + Sec(AshlandsHeatConfig.Cap) + " まで）"; over = Sec(ThrowLockSeconds) + "秒 投げられない（突きは出る。盾を持っていれば盾が肩代わり）"; break;
                case AshlandsItems.Kind.Polearm: passive = "炎が乗る"; over = Sec(PolearmSlowSeconds) + "秒 足が半分の速さ"; break;
                case AshlandsItems.Kind.Knife: passive = "炎が乗る。しゃがんでいる間は冷めない"; over = lockText; break;
                case AshlandsItems.Kind.Fist: passive = "炎が乗る。吹き飛ばす力が増す（満タンで ×1.5）"; over = Sec(FistBurnSeconds) + "秒の間、殴るたびに体力 −" + Sec(FistBurnPerPunch); break;
                case AshlandsItems.Kind.Bow: passive = "炎が乗る"; release = Sec(BowBuffSeconds) + "秒の間 矢が強くなる（満タンで ×2）"; over = Sec(BowLockSeconds) + "秒 撃てない"; break;
                case AshlandsItems.Kind.Crossbow: passive = "炎が乗る。当てた敵に焼き印（" + BrandMinSeconds + "〜" + BrandMaxSeconds + "秒・物理に弱くなる ×1.25）"; release = Sec(BrandRange) + "m 以内の焼き印を起爆（残り秒数 × 弩のダメージの 10% の炎）"; over = Sec(CrossbowSlowSeconds) + "秒 足がほとんど動かない（−80%）"; break;
                case AshlandsItems.Kind.FireStaff: passive = "炎が乗る"; over = Sec(EitrStopSeconds) + "秒 エイトルが戻らない"; break;
                case AshlandsItems.Kind.BloodStaff: passive = "炎が乗る"; over = Sec(BleedSeconds) + "秒 毎秒 体力 −" + Sec(BleedPerSecond); break;
                default: passive = "炎が乗る"; over = lockText; break;   // 片手剣・片手斧
            }
            return "\n\n<color=orange>灰の地の熱</color>: 敵に当てると溜まる（+" + Sec(AshlandsHeatConfig.PerHit) + "・満タン " + Sec(Max) + "）。熱が多いほど" + passive + "。\n" +
                   "<color=orange>" + ReleaseLabel() + "で解放</color>（熱 " + Sec(AshlandsHeatConfig.RMin) + " 以上）: " + release + "。\n" +
                   "<color=#ff7070>満タンのまま振るとオーバーヒート</color>: " + over + "。";
        }
    }

    /// <summary>弩の起爆で敵に付ける効果。付いた瞬間に焼き印を全部外す（起爆の当たりの状態効果として相手の持ち主の端末で付く）。</summary>
    public class SE_AshBrandClear : StatusEffect
    {
        public override void Setup(Character character)
        {
            base.Setup(character);
            try
            {
                SEMan sem = character != null ? character.GetSEMan() : null;
                if (sem == null) return;
                foreach (int h in AshlandsHeat.BrandHashes) sem.RemoveStatusEffect(h, true);
            }
            catch (Exception e) { Plugin.Log.LogWarning(AshlandsHeat.Tag + "焼き印を外せなかった: " + e.Message); }
        }
    }

    /// <summary>
    /// 自己検査（検証専用・既定は無効）。専用サーバー（複製）の中で、起動後に1回だけ走る。
    /// プレイヤーが居ないので、核の関数を数え、灰の地の品と状態効果は ObjectDB から読み戻す。熱の炉（171）の判定もここで数える。
    /// </summary>
    internal static class AshlandsHeatCheck
    {
        private const string Tag = "[AshlandsHeatCheck] ";

        private static bool _done;
        private static int _pass, _fail;

        public static void OnSceneUpdate()
        {
            if (_done) return;
            if (AshlandsHeatConfig.SelfCheck == null || !AshlandsHeatConfig.SelfCheck.Value) { _done = true; return; }
            if (ZNet.instance == null) return;
            if (!ZNet.instance.IsDedicated()) { _done = true; return; }
            if (ZNetScene.instance == null || ObjectDB.instance == null || ObjectDB.instance.m_recipes == null || ObjectDB.instance.m_recipes.Count == 0) return;
            _done = true;   // 🔴 走らせる前に進める（途中で落ちても2回目は走らない）
            try { RunAll(); }
            catch (Exception e)
            {
                _fail++;
                Plugin.Log.LogWarning(Tag + "FAIL 検査の枠組み: 期待=最後まで走る 実測=" + e.GetType().Name + ": " + e.Message);
            }
            string line = Tag + "done pass=" + _pass + " fail=" + _fail;
            if (_fail == 0) Plugin.Log.LogInfo(line); else Plugin.Log.LogWarning(line);
        }

        private static void RunAll()
        {
            bool sab = AshlandsHeatConfig.Sabotage;
            float cap = AshlandsHeatConfig.StageCap.Value;
            float full = AshlandsHeatConfig.FireAtFull.Value;
            float rfull = AshlandsHeatConfig.ReleaseAtFull.Value;

            // 1. 10回当てると満タン、11回目も 100 のまま
            {
                float h = 0f;
                for (int i = 0; i < 10; i++) h = AshlandsHeat.Gain(h, AshlandsHeatConfig.HeatPerHit.Value);
                float h11 = AshlandsHeat.Gain(h, AshlandsHeatConfig.HeatPerHit.Value);
                Judge("10回当てると満タン", AshlandsHeat.IsFull(h) && Mathf.Approximately(h11, 100f), "10回=100・11回=100", "10回=" + N(h) + "・11回=" + N(h11));
            }

            // 2. 冷め方: 満タンから 4秒は 100、9秒で 50、14秒で 0
            {
                float a = AshlandsHeat.HeatAt(100f, 0f, 4f, 4f, 10f);
                float b = AshlandsHeat.HeatAt(100f, 0f, 9f, 4f, 10f);
                float c = AshlandsHeat.HeatAt(100f, 0f, 14f, 4f, 10f);
                Judge("冷め方", Mathf.Approximately(a, 100f) && Mathf.Approximately(b, 50f) && Mathf.Approximately(c, 0f),
                    "4秒=100・9秒=50・14秒=0", "4秒=" + N(a) + "・9秒=" + N(b) + "・14秒=" + N(c));
            }

            // 3. 炎の割合と上限: 武器 153 は 25%、340 は 400 を超えない所（約 17.6%）、400 は 0
            {
                float r153 = AshlandsHeat.FireRatio(100f, full, 153f, cap, sab);
                float r340 = AshlandsHeat.FireRatio(100f, full, 340f, cap, sab);
                float r400 = AshlandsHeat.FireRatio(100f, full, 400f, cap, sab);
                float r50 = AshlandsHeat.FireRatio(50f, full, 153f, cap, sab);
                bool ok = Mathf.Approximately(r153, 0.25f) && Mathf.Abs(r340 - (400f / 340f - 1f)) < 0.0005f && r400 <= 0.0001f && Mathf.Approximately(r50, 0.125f);
                Judge("炎の割合と上限", ok, "153=0.25・340=0.176・400=0・熱50で153=0.125",
                    "153=" + N(r153) + "・340=" + N(r340) + "・400=" + N(r400) + "・熱50で153=" + N(r50));
            }

            // 4. 解放の倍率と上限: 武器 153 は ×2、300 は ×1.333、熱 50 は ×1.5、熱 20 は解放しない
            {
                float m153 = AshlandsHeat.ReleaseMult(100f, rfull, 153f, cap, sab);
                float m300 = AshlandsHeat.ReleaseMult(100f, rfull, 300f, cap, sab);
                float m50 = AshlandsHeat.ReleaseMult(50f, rfull, 153f, cap, sab);
                bool can20 = AshlandsHeat.CanRelease(20f, AshlandsHeatConfig.ReleaseMin.Value);
                bool can30 = AshlandsHeat.CanRelease(30f, AshlandsHeatConfig.ReleaseMin.Value);
                bool ok = Mathf.Approximately(m153, 2f) && Mathf.Abs(m300 - 400f / 300f) < 0.0005f && Mathf.Approximately(m50, 1.5f) && !can20 && can30;
                Judge("解放の倍率と上限", ok, "153=×2・300=×1.333・熱50=×1.5・熱20=解放しない・熱30=解放する",
                    "153=×" + N(m153) + "・300=×" + N(m300) + "・熱50=×" + N(m50) + "・熱20=" + can20 + "・熱30=" + can30);
            }

            // 5. オーバーヒートの判定: 満タンの主攻撃だけ・満タンになってすぐの1振りは許す
            {
                float g = AshlandsHeatConfig.OverheatGrace.Value;
                bool a = AshlandsHeat.ShouldOverheat(100f, false, g + 0.1f, g);
                bool b = AshlandsHeat.ShouldOverheat(99.5f, false, 10f, g);
                bool c = AshlandsHeat.ShouldOverheat(100f, true, 10f, g);
                bool d = AshlandsHeat.ShouldOverheat(100f, false, 0f, g);
                Judge("オーバーヒートの判定", a && !b && !c && !d, "満タンの主攻撃=True・99.5=False・副攻撃=False・満タン直後=False",
                    "満タンの主攻撃=" + a + "・99.5=" + b + "・副攻撃=" + c + "・満タン直後=" + d);
            }

            // 6. 焼き印の秒数: 熱 0=5秒・50=8秒・100=10秒。どの秒数の効果も ObjectDB にあり、物理に弱くなる
            {
                int s0 = AshlandsHeat.BrandSeconds(0f), s50 = AshlandsHeat.BrandSeconds(50f), s100 = AshlandsHeat.BrandSeconds(100f);
                int found = 0, weak = 0;
                for (int s = AshlandsHeat.BrandMinSeconds; s <= AshlandsHeat.BrandMaxSeconds; s++)
                {
                    SE_Stats se = ObjectDB.instance.GetStatusEffect(AshlandsHeat.BrandHash(s)) as SE_Stats;
                    if (se == null) continue;
                    found++;
                    if (se.m_mods != null && se.m_mods.Count == 3 && Mathf.Approximately(se.m_ttl, s)) weak++;
                }
                bool clear = ObjectDB.instance.GetStatusEffect(AshlandsHeat.BrandClearHash) is SE_AshBrandClear;
                int want = AshlandsHeat.BrandMaxSeconds - AshlandsHeat.BrandMinSeconds + 1;
                Judge("焼き印の秒数と効果", s0 == 5 && s50 == 8 && s100 == 10 && found == want && weak == want && clear,
                    "0=5・50=8・100=10・効果 " + want + "/" + want + "（物理3種が弱く・秒数どおり）・起爆の効果あり",
                    "0=" + s0 + "・50=" + s50 + "・100=" + s100 + "・効果 " + found + "/" + want + "（うち正しい " + weak + "）・起爆の効果=" + clear);
            }

            // 7. 罰の状態効果が ObjectDB にある（足の遅さ・エイトル）
            {
                SE_Stats s50 = ObjectDB.instance.GetStatusEffect(AshlandsHeat.SeSlow50.GetStableHashCode()) as SE_Stats;
                SE_Stats s80 = ObjectDB.instance.GetStatusEffect(AshlandsHeat.SeSlow80.GetStableHashCode()) as SE_Stats;
                SE_Stats ne = ObjectDB.instance.GetStatusEffect(AshlandsHeat.SeNoEitr.GetStableHashCode()) as SE_Stats;
                bool ok = s50 != null && Mathf.Approximately(s50.m_speedModifier, -0.5f) && s80 != null && Mathf.Approximately(s80.m_speedModifier, -0.8f) &&
                          ne != null && Mathf.Approximately(ne.m_eitrRegenMultiplier, 0f);
                Judge("罰の状態効果", ok, "長柄 −0.5・弩 −0.8・エイトル ×0",
                    "長柄 " + (s50 != null ? N(s50.m_speedModifier) : "無い") + "・弩 " + (s80 != null ? N(s80.m_speedModifier) : "無い") +
                    "・エイトル " + (ne != null ? N(ne.m_eitrRegenMultiplier) : "無い"));
            }

            // 8. 灰の地の品（実データ）: 炎金の剣・弩・盾は灰の地、鉄の剣は違う。杖2本は熱を持つ。種類の見分け
            {
                ObjectDB db = ObjectDB.instance;
                bool sword = IsAsh(db, "SwordNiedhogg"), xbow = IsAsh(db, "CrossbowRipper"), shield = IsAsh(db, "ShieldFlametal"), iron = IsAsh(db, "SwordIron");
                // ショーサムの神器は極北の扱い（素材のアルカニウムで外す）。mod が無い複製では品が無いので false で通る
                bool divine = IsAsh(db, "Buildnir") || IsAsh(db, "Arcanium");
                iron = iron || divine;
                bool heatSword = IsHeat(db, "SwordNiedhogg"), heatStaff = IsHeat(db, "StaffGreenRoots"), heatShovel = IsHeat(db, "Shovel");
                string kSword = KindOf(db, "SwordNiedhogg"), kXbow = KindOf(db, "CrossbowRipper"), kSlayer = KindOf(db, "THSwordSlayer"), kShield = KindOf(db, "ShieldFlametal");
                bool ok = sword && xbow && shield && !iron && heatSword && heatStaff && !heatShovel &&
                          kSword == "Sword" && kXbow == "Crossbow" && kSlayer == "Greatsword" && kShield == "Shield";
                Judge("灰の地の品の見分け", ok,
                    "Niedhogg/Ripper/炎金の盾=灰の地・鉄の剣と神器（Buildnir・アルカニウム）=違う・熱: Niedhogg=True 杖=True シャベル=False・種類 Sword/Crossbow/Greatsword/Shield",
                    "Niedhogg=" + sword + " Ripper=" + xbow + " 盾=" + shield + " 鉄の剣か神器=" + iron + "（神器=" + divine + "）・熱: Niedhogg=" + heatSword + " 杖=" + heatStaff +
                    " シャベル=" + heatShovel + "・種類 " + kSword + "/" + kXbow + "/" + kSlayer + "/" + kShield +
                    "・数: レシピ " + AshlandsItems.AshRecipeCount + "・熱の品 " + AshlandsItems.HeatItemCount);
            }

            // 9. 熱の炉の判定（171_AshlandsForge の核）
            {
                var fuels = AshlandsItems.Csv("Coal");
                var ores = AshlandsItems.Csv("FlametalOreNew,FlametalOre");
                bool f1 = AshlandsForge.FuelFree(true, true, "Coal", fuels);
                bool f2 = AshlandsForge.FuelFree(true, false, "Coal", fuels);
                bool f3 = AshlandsForge.FuelFree(true, true, "Wood", fuels);
                bool o1 = AshlandsForge.StripOre(true, false, "FlametalOreNew", ores);
                bool o2 = AshlandsForge.StripOre(true, true, "FlametalOreNew", ores);
                bool o3 = AshlandsForge.StripOre(true, false, "IronOre", ores);
                bool c1 = AshlandsForge.CraftAllowed(true, true, false);
                bool c2 = AshlandsForge.CraftAllowed(true, true, true);
                bool c3 = AshlandsForge.CraftAllowed(true, false, false);
                bool ok = f1 && !f2 && !f3 && o1 && !o2 && !o3 && !c1 && c2 && c3;
                Judge("熱の炉と製作の縛り", ok,
                    "燃料: 灰の地の石炭=要らない 外=要る 灰の地の薪=要る・鉱石: 外の炎金=外す 灰の地の炎金=残す 外の鉄=残す・製作: 外の灰の地の品=作れない 中=作れる 外のほかの品=作れる",
                    "燃料 " + f1 + "/" + f2 + "/" + f3 + "・鉱石 " + o1 + "/" + o2 + "/" + o3 + "・製作 " + c1 + "/" + c2 + "/" + c3);
            }
        }

        private static bool IsAsh(ObjectDB db, string name)
        {
            ItemDrop d = Drop(db, name);
            return d != null && AshlandsItems.IsAshItem(d.m_itemData);
        }

        private static bool IsHeat(ObjectDB db, string name)
        {
            ItemDrop d = Drop(db, name);
            return d != null && AshlandsItems.IsHeatItem(d.m_itemData);
        }

        private static string KindOf(ObjectDB db, string name)
        {
            ItemDrop d = Drop(db, name);
            return d == null ? "無い" : AshlandsItems.KindOf(d.m_itemData).ToString();
        }

        private static ItemDrop Drop(ObjectDB db, string name)
        {
            GameObject prefab = db.GetItemPrefab(name);
            return prefab != null ? prefab.GetComponent<ItemDrop>() : null;
        }

        private static void Judge(string name, bool ok, string expected, string actual)
        {
            if (ok)
            {
                _pass++;
                Plugin.Log.LogInfo(Tag + "PASS " + name + ": " + actual);
            }
            else
            {
                _fail++;
                Plugin.Log.LogWarning(Tag + "FAIL " + name + ": 期待=" + expected + " 実測=" + actual);
            }
        }

        private static string N(float v)
        {
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }

    // ---------------- 差し込み ----------------

    [HarmonyPatch(typeof(Humanoid), "StartAttack")]
    public static class AshlandsHeat_Humanoid_StartAttack
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Humanoid __instance, bool secondaryAttack, ref bool __result)
        {
            try
            {
                if (AshlandsHeat.OnStartAttackPrefix(__instance, secondaryAttack)) return true;
                __result = false;
                return false;
            }
            catch (Exception e)
            {
                FirstN.Log("ash-start-pre", 3, AshlandsHeat.Tag + "攻撃の前で失敗（そのまま攻撃させる）: " + e.GetType().Name + ": " + e.Message);
                return true;
            }
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Humanoid __instance, bool secondaryAttack, bool __result)
        {
            try { AshlandsHeat.OnStartAttackPostfix(__instance, secondaryAttack, __result); }
            catch (Exception e) { FirstN.Log("ash-start-post", 3, AshlandsHeat.Tag + "解放で失敗: " + e.GetType().Name + ": " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.Damage))]
    public static class AshlandsHeat_Character_Damage
    {
        private static void Postfix(Character __instance, HitData hit)
        {
            try { AshlandsHeat.OnDamage(__instance, hit); }
            catch (Exception e) { FirstN.Log("ash-damage", 3, AshlandsHeat.Tag + "熱を溜めるところで失敗: " + e.GetType().Name + ": " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(SEMan), nameof(SEMan.ModifyAttack))]
    public static class AshlandsHeat_SEMan_ModifyAttack
    {
        private static void Postfix(Character ___m_character, Skills.SkillType skill, ref HitData hitData)
        {
            try { AshlandsHeat.OnModifyAttack(___m_character, skill, ref hitData); }
            catch (Exception e) { FirstN.Log("ash-modify", 3, AshlandsHeat.Tag + "炎を乗せるところで失敗: " + e.GetType().Name + ": " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Humanoid), "BlockAttack")]
    public static class AshlandsHeat_Humanoid_BlockAttack
    {
        private static void Postfix(Humanoid __instance, bool __result)
        {
            try { AshlandsHeat.OnBlocked(__instance, __result); }
            catch (Exception e) { FirstN.Log("ash-block", 3, AshlandsHeat.Tag + "盾の熱で失敗: " + e.GetType().Name + ": " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Player), "SetControls")]
    public static class AshlandsHeat_Player_SetControls
    {
        private static void Prefix(Player __instance, ref bool attack, ref bool attackHold, ref bool secondaryAttack,
            ref bool secondaryAttackHold, ref bool block, ref bool blockHold)
        {
            try { AshlandsHeat.OnControls(__instance, ref attack, ref attackHold, ref secondaryAttack, ref secondaryAttackHold, ref block, ref blockHold); }
            catch (Exception e) { FirstN.Log("ash-controls", 3, AshlandsHeat.Tag + "入力で失敗: " + e.GetType().Name + ": " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Hud), "Update")]
    public static class AshlandsHeat_Hud_Update
    {
        private static void Postfix(Hud __instance)
        {
            try { AshlandsHeat.OnHudUpdate(__instance); }
            catch (Exception e) { FirstN.Log("ash-hud", 3, AshlandsHeat.Tag + "毎フレームの処理で失敗: " + e.GetType().Name + ": " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetTooltip),
        new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool) })]
    public static class AshlandsHeat_ItemData_GetTooltip
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ItemDrop.ItemData item, ref string __result)
        {
            try
            {
                if (string.IsNullOrEmpty(__result) || item == null || !AshlandsHeatConfig.On) return;
                if (!AshlandsItems.IsHeatItem(item)) return;
                __result += AshlandsHeat.TooltipLines(item);
            }
            catch (Exception e) { FirstN.Log("ash-tooltip", 3, AshlandsHeat.Tag + "説明欄で失敗: " + e.GetType().Name + ": " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class AshlandsHeat_ObjectDB_Awake
    {
        private static void Postfix(ObjectDB __instance)
        {
            try { AshlandsHeat.RegisterEffects(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(AshlandsHeat.Tag + "状態効果の登録で例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class AshlandsHeat_ObjectDB_CopyOtherDB
    {
        private static void Postfix(ObjectDB __instance)
        {
            try { AshlandsHeat.RegisterEffects(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(AshlandsHeat.Tag + "状態効果の登録で例外: " + e.Message); }
        }
    }

    /// <summary>ワールドの読み込みが済んだ後に1回だけ自己検査を走らせる。無効なら最初の1回で降りる。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_AshlandsHeatCheck
    {
        private static void Postfix()
        {
            AshlandsHeatCheck.OnSceneUpdate();
        }
    }
}
