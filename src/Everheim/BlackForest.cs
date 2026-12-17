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
    /// 120_BlackForest — 黒い森の発明6件（[V-174] §3。2026-09-20 に作者が決めた案。9/26 の夜間の票は成果物が残らず未実装だった＝[V-296]）。
    ///
    ///   品（内部名）                                  中身                                                              当て方
    ///   とんがり帽子 HelmetPointyHat                   杖を持って空中でもう一度ジャンプすると飛ぶ（品質1で2秒〜品質4で5秒・エイトルを使う） マントの飛行（CapeFlight.cs）の動かし方の写し
    ///   オーディンのフード HelmetOdin＋ケープ CapeOdin  2つでセット「オーディンの代償」＝与えるダメージ ×2・攻撃のスタミナ ×3              バニラのセット効果（m_setName / m_setSize / m_setStatusEffect）
    ///   里織りの衣 9bchest＋ズボン 9bGreaves            今のセット効果（スタミナ・体力の回復）に 料理 +30・鍛冶 +30 を足す                セット効果の SE を複製し、スキルの枠2つに入れる
    ///   荘厳な兜 trollhelm                             「トロルの一撃」＝両手の近接武器のダメージ +15%・よろけにくさ +30%              装備中の効果（m_equipStatusEffect）
    ///   族長の鹿頭飾り chiefhelmdeer                    「鹿の軸」＝走るスタミナ −25%・移動 +5%                                         同上。速さは 101_SpeedClamp の「Everheim が決めた速さ」側（AllowsSpeed）
    ///   族長の猪頭飾り chiefhelmboar                    「猪の目をした牧人」＝近くの動物のテイム ×2・繁殖 ×2・飼っている動物が逃げない    バニラの印 TamingBoost（下）
    ///
    /// 逆コンパイルで確かめた土台（1.0・refs/post1.0_build25185596）:
    ///   ・装備の効果は Humanoid.UpdateEquipmentStatusEffects が品の m_equipStatusEffect と、そろったセットの m_setStatusEffect を SEMan へ足す（持ち主の端末）。
    ///   ・SE_Stats.ModifyAttack は m_damageModifier を HitData.m_damage 全体に掛ける＝木（chop）と岩（pickaxe）も倍になる。
    ///     ここでは ModifyAttack を上書きし、戦いのダメージの種類だけに掛ける（SE_EverheimCombatMul）。
    ///   ・スキルの上乗せは Skills.GetSkillLevel が SEMan.ModifySkillLevel を通す（mod のスキルも同じ道）。
    ///     料理（Smoothbrain Cooking 1.2.2）はバニラの SkillType.Cooking＝105、鍛冶（Smoothbrain Blacksmithing 1.3.3）は Math.Abs("Blacksmithing" の安定ハッシュ)。
    ///   ・テイムの速さはバニラに蛇口がある: Tameable.DecreaseRemainingTime が 60m（m_tamingSpeedMultiplierRange）内のプレイヤーのうち
    ///     印 StatusAttribute.TamingBoost を持つ人ごとに ×2（m_tamingBoostMultiplier）。印は ZDO（s_seAttrib）で配られるので、持ち主でない端末からも読める。
    ///     繁殖（Procreation.Procreate）と逃げる判断（MonsterAI.UpdateAI）は、生き物の持ち主の端末で同じ印を見て、その1回だけ値を替える。
    ///
    /// 無効にすると控えた元へ戻す。値は Values（キー=値）で、サーバーの値を配る。
    /// </summary>
    internal static class BlackForestConfig
    {
        public const string Section = "120_BlackForest";

        /// <summary>数の既定。キーの意味は Bind の説明。</summary>
        public const string DefaultValues =
            "hatBase=1,hatPerQuality=1,hatEitrStart=5,hatEitrPerSec=2,odinDamage=2,odinStamina=3,halfCooking=30,halfSmith=30,halfStamRegen=1,halfHpRegen=1," +
            "trollDamage=1.2,trollDamage8=1.3,trollDamage12=1.4,trollHurt=0.7,trollStagger=0.7,deerRunStamina=0.75,deerSpeed=1.05,boarBreed=2,boarRange=60";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> HatFlight;
        public static ConfigEntry<bool> HoldGround;
        public static ConfigEntry<string> Values;
        public static ConfigEntry<bool> Check;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、黒い森の発明6件（とんがり帽子の飛行・オーディンの一式・里織り・荘厳な兜・族長の頭飾り2種）を効かせる。false で元へ戻す（[V-174] §3）。");
            HatFlight = config.Bind(Section, "HatFlight", true,
                "true で、とんがり帽子をかぶり杖を持っていると、空中でもう一度ジャンプして飛べる。false なら帽子は説明の文だけ（飛ばない）。");
            HoldGround = config.Bind(Section, "HoldGround", true,
                "true で、族長の猪頭飾りをかぶった人の近くでは、飼っている動物が傷ついても逃げない（体力が減ったとき・相手に届かないときの逃げを止める）。");
            Values = config.Bind(Section, "Values", DefaultValues,
                "効果の数（キー=値 をカンマ区切り）。\n" +
                "hatBase・hatPerQuality=とんがり帽子で飛べる秒（hatBase + 品質×hatPerQuality。既定で品質1=2秒〜品質4=5秒）/ hatEitrStart・hatEitrPerSec=飛び始めと1秒ごとに使うエイトル /\n" +
                "odinDamage・odinStamina=オーディンの一式の与えるダメージと攻撃のスタミナの倍率 / halfCooking・halfSmith=里織りの料理・鍛冶の上乗せ / halfStamRegen・halfHpRegen=里織りのスタミナ・体力の回復の倍率（元の mod は 2）/\n" +
                "trollDamage・trollDamage8・trollDamage12=荘厳な兜の両手の近接武器のダメージ倍率（品質1〜7・8〜11・12）/ trollHurt=攻撃している最中に受けるダメージの倍率 / trollStagger=よろけの溜まり方の倍率（0.7＝30% よろけにくい）/\n" +
                "deerRunStamina・deerSpeed=族長の鹿頭飾りの走るスタミナと移動の倍率 / boarBreed・boarRange=族長の猪頭飾りの繁殖の速さの倍率と、効く距離(m)。テイムの速さはバニラの ×2・60m のまま。");
            // 🔴 名前を SelfTest にしない: verify_boot.ps1 が `SelfTest = ` の行を全部 false に書き換える（[V-313追記2]）
            Check = config.Bind(Section, "BfCheck", false,
                "検証専用。専用サーバー（複製）でだけ走る。品への当て方と計算の関数を起動時に1回だけ数え、`[BlackForestCheck] PASS|FAIL …` をログに出す。実運用では false のまま。");

            ServerConfig.Register("bfOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("bfHat", () => HatFlight.Value ? "1" : "0");
            ServerConfig.Register("bfHold", () => HoldGround.Value ? "1" : "0");
            ServerConfig.Register("bfValues", () => Values.Value);
        }

        public static bool On => Enabled != null && ServerConfig.GetInt("bfOn", Enabled.Value ? 1 : 0) == 1;
        public static bool HatOn => On && HatFlight != null && ServerConfig.GetInt("bfHat", HatFlight.Value ? 1 : 0) == 1;
        public static bool HoldOn => On && HoldGround != null && ServerConfig.GetInt("bfHold", HoldGround.Value ? 1 : 0) == 1;

        private static string _raw;
        private static readonly Dictionary<string, float> _vals = new Dictionary<string, float>(StringComparer.Ordinal);
        private static readonly Dictionary<string, float> _defaults = Parse(DefaultValues, null);

        public static string Raw => Values == null ? DefaultValues : ServerConfig.GetString("bfValues", Values.Value);

        public static float V(string key)
        {
            string raw = Raw;
            if (raw != _raw)
            {
                _vals.Clear();
                Parse(raw, _vals);
                _raw = raw;
            }
            if (_vals.TryGetValue(key, out float v)) return v;
            return _defaults.TryGetValue(key, out float d) ? d : 0f;
        }

        private static Dictionary<string, float> Parse(string raw, Dictionary<string, float> into)
        {
            var d = into ?? new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (string part in (raw ?? "").Split(','))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                if (float.TryParse(part.Substring(eq + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
                    d[part.Substring(0, eq).Trim()] = v;
            }
            return d;
        }
    }

    /// <summary>
    /// 戦いのダメージだけを倍にする装備の効果（オーディンの代償・トロルの一撃）。
    /// 🔴 バニラの m_damageModifier は木（chop）と岩（pickaxe）まで倍にする＝採集の装備になってしまうので使わない。
    /// </summary>
    public class SE_EverheimCombatMul : SE_Stats
    {
        public float m_combatMul = 1f;
        /// <summary>true なら、両手の近接武器を振っているときだけ（トロルの一撃）。</summary>
        public bool m_twoHandedMeleeOnly;

        public override void ModifyAttack(Skills.SkillType skill, ref HitData hitData)
        {
            base.ModifyAttack(skill, ref hitData);
            if (hitData == null || Mathf.Abs(m_combatMul - 1f) < 1e-4f) return;
            if (m_twoHandedMeleeOnly)
            {
                Humanoid h = m_character as Humanoid;
                ItemDrop.ItemData w = h != null ? h.GetCurrentWeapon() : null;
                if (w == null || w.m_shared == null || !BlackForest.IsTwoHandedMelee(w.m_shared.m_itemType, w.m_shared.m_skillType)) return;
            }
            BlackForest.ScaleCombat(ref hitData.m_damage, m_combatMul);
        }
    }

    /// <summary>
    /// 荘厳な兜の「トロルの一撃」（2026-11-22 作者「両手武器のダメージを20%Q8で30%Q12で40%にしよう。攻撃している最中の被ダメージ-30%とよろけにくさ+30%。」）。
    /// 品質は着けている兜（m_helmetItem）から読む。被ダメージは SEMan.OnDamaged（ダメージを当てる前）で、攻撃の最中だけ減らす。
    /// </summary>
    public class SE_EverheimMajestic : SE_EverheimCombatMul
    {
        public float m_mul8 = 1f, m_mul12 = 1f, m_hurtInAttack = 1f;
        private static readonly HarmonyLib.AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> _helm = HarmonyLib.AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_helmetItem");
        private float _base = -1f;

        public override void ModifyAttack(Skills.SkillType skill, ref HitData hitData)
        {
            if (_base < 0f) _base = m_combatMul;
            float keep = m_combatMul;
            int q = Quality();
            m_combatMul = q >= 12 ? m_mul12 : q >= 8 ? m_mul8 : keep;
            try { base.ModifyAttack(skill, ref hitData); }
            finally { m_combatMul = keep; }
        }

        public override void OnDamaged(HitData hit, Character attacker)
        {
            base.OnDamaged(hit, attacker);
            if (hit == null || m_hurtInAttack >= 0.999f) return;
            if (m_character is Humanoid h && h.InAttack()) hit.ApplyModifier(m_hurtInAttack);
        }

        private int Quality()
        {
            try { return m_character is Humanoid h && _helm(h) != null ? _helm(h).m_quality : 1; }
            catch { return 1; }
        }
    }

    internal static class BlackForest
    {
        public const string Tag = "[BlackForest] ";

        // 品の内部名
        public const string PointyHat = "HelmetPointyHat", OdinHood = "HelmetOdin", OdinCape = "CapeOdin", HalfChest = "9bchest", HalfLegs = "9bGreaves",
            TrollHelm = "trollhelm", DeerHelm = "chiefhelmdeer", BoarHelm = "chiefhelmboar";

        private static readonly string[] Prefabs = { PointyHat, OdinHood, OdinCape, HalfChest, HalfLegs, TrollHelm, DeerHelm, BoarHelm };

        // 効果の名前（Unity の名前＝SEMan の鍵）
        private const string SeOdin = "SE_Everheim_OdinPrice", SeHalfling = "SE_Everheim_Halfling", SeTroll = "SE_Everheim_TrollStrike",
            SeDeer = "SE_Everheim_DeerAxis", SeBoar = "SE_Everheim_BoarHerder";

        /// <summary>オーディンの一式のセットの名前（品の m_setName。数えるのに使う）。</summary>
        public const string OdinSetName = "Everheim_Odin";

        /// <summary>鍛冶（Smoothbrain Blacksmithing）のスキル。SkillManager.Skill.fromName と同じ式。</summary>
        public static readonly Skills.SkillType SmithSkill = (Skills.SkillType)Math.Abs("Blacksmithing".GetStableHashCode());

        private const string DescMark = "<color=#ffb75c>固有効果</color>";

        // ------------------------------------------------------------------
        // 核（純粋な関数。自己検査はここを数える）
        // ------------------------------------------------------------------

        /// <summary>
        /// 両手の近接武器か（トロルの一撃の対象）。大剣・両手斧・大槌・長柄・拳など。
        /// 弓・弩・杖（魔法）と、つるはし・木こりの斧は外す（採集の道具を強くしない・トロルの「一撃」なので近接だけ）。
        /// </summary>
        public static bool IsTwoHandedMelee(ItemDrop.ItemData.ItemType type, Skills.SkillType skill)
        {
            if (type != ItemDrop.ItemData.ItemType.TwoHandedWeapon && type != ItemDrop.ItemData.ItemType.TwoHandedWeaponLeft) return false;
            switch (skill)
            {
                case Skills.SkillType.None:
                case Skills.SkillType.Bows:
                case Skills.SkillType.Crossbows:
                case Skills.SkillType.ElementalMagic:
                case Skills.SkillType.BloodMagic:
                case Skills.SkillType.Pickaxes:
                case Skills.SkillType.WoodCutting:
                    return false;
            }
            return true;
        }

        /// <summary>戦いのダメージの種類だけに掛ける。木（chop）と岩（pickaxe）はそのまま。</summary>
        public static void ScaleCombat(ref HitData.DamageTypes d, float mul)
        {
            d.m_damage *= mul;
            d.m_blunt *= mul;
            d.m_slash *= mul;
            d.m_pierce *= mul;
            d.m_fire *= mul;
            d.m_frost *= mul;
            d.m_lightning *= mul;
            d.m_poison *= mul;
            d.m_spirit *= mul;
        }

        /// <summary>とんがり帽子で1回に飛べる秒（品質1で2秒〜品質4で5秒が既定）。</summary>
        public static float HatSeconds(int quality, float baseSec, float perQuality)
        {
            return Mathf.Max(0f, baseSec + perQuality * Mathf.Max(1, quality));
        }

        /// <summary>
        /// 繁殖の「見送る確率」を速さ mul 倍に読み替える。バニラは 10 秒ごとに `Random.value <= m_pregnancyChance` で見送る
        /// （名前と逆で、大きいほど遅い）。進む確率 (1−p) を mul 倍にした値の残りを返す（p=0.5・mul=2 → 0＝毎回進む）。
        /// </summary>
        public static float BoostedSkipChance(float skip, float mul)
        {
            if (mul <= 1f) return skip;
            return 1f - Mathf.Min(1f, (1f - Mathf.Clamp01(skip)) * mul);
        }

        /// <summary>速さを許す状態異常か（101_SpeedClamp の状態異常の出口が使う）。鹿の軸の移動 +5% は Everheim が決めた速さ（[V-174] §3）。</summary>
        public static bool AllowsSpeed(string seName)
        {
            return seName == SeDeer;
        }

        // ------------------------------------------------------------------
        // 品への当て方（ObjectDB の準備・写しの後と、1秒ごとの見直し）
        // ------------------------------------------------------------------

        private sealed class Orig
        {
            public StatusEffect EquipSe;
            public StatusEffect SetSe;
            public string SetName;
            public int SetSize;
            public string Desc;
        }

        private static readonly Dictionary<string, Orig> _orig = new Dictionary<string, Orig>(StringComparer.Ordinal);
        private static readonly Dictionary<string, StatusEffect> _se = new Dictionary<string, StatusEffect>(StringComparer.Ordinal);
        private static string _appliedSig;
        private static float _nextCheck;
        /// <summary>里織りの元のセット効果（複製の元）。2回目からは控えたものを使う（複製に複製を重ねない）。</summary>
        private static StatusEffect _halfSrc;

        private static T Make<T>(string name, string label, string tooltip) where T : StatusEffect
        {
            // 🔴 型も見る（差し替えの前の Everheim が作った物は、名前が同じでも古い型。(T) で落ちる）
            if (!_se.TryGetValue(name, out StatusEffect se) || !(se is T))
            {
                se = ScriptableObject.CreateInstance<T>();
                se.name = name;
                se.m_startMessage = "";
                se.m_stopMessage = "";
                _se[name] = se;
            }
            se.m_name = label;
            se.m_tooltip = tooltip;
            return (T)se;
        }

        private static string N(float v) { return ServerConfig.Num(v); }
        private static string Pct(float mul) { return ServerConfig.Num((int)Math.Round((mul - 1f) * 100f)); }

        /// <summary>効果を作る（無いものだけ）。数は毎回書き直す（サーバーの値が後から届いても追いつく）。</summary>
        private static void EnsureEffects(ObjectDB db, List<string> missing)
        {
            SE_EverheimCombatMul odin = Make<SE_EverheimCombatMul>(SeOdin, "オーディンの代償",
                $"与えるダメージ ×{N(BlackForestConfig.V("odinDamage"))}（木と岩を叩く力は変わらない）。代償に、攻撃のスタミナが ×{N(BlackForestConfig.V("odinStamina"))}。");
            odin.m_combatMul = BlackForestConfig.V("odinDamage");
            odin.m_twoHandedMeleeOnly = false;
            odin.m_attackStaminaUseModifier = BlackForestConfig.V("odinStamina") - 1f;

            SE_EverheimMajestic troll = Make<SE_EverheimMajestic>(SeTroll, "トロルの一撃",
                $"両手の近接武器のダメージ +{Pct(BlackForestConfig.V("trollDamage"))}%（品質8で +{Pct(BlackForestConfig.V("trollDamage8"))}%・品質12で +{Pct(BlackForestConfig.V("trollDamage12"))}%）。" +
                $"攻撃している最中に受けるダメージ −{Pct(2f - BlackForestConfig.V("trollHurt"))}%。よろけにくさ +{Pct(2f - BlackForestConfig.V("trollStagger"))}%。");
            troll.m_combatMul = BlackForestConfig.V("trollDamage");
            troll.m_twoHandedMeleeOnly = true;
            troll.m_staggerModifier = BlackForestConfig.V("trollStagger") - 1f;
            troll.m_mul8 = BlackForestConfig.V("trollDamage8");
            troll.m_mul12 = BlackForestConfig.V("trollDamage12");
            troll.m_hurtInAttack = BlackForestConfig.V("trollHurt");

            SE_Stats deer = Make<SE_Stats>(SeDeer, "鹿の軸", "鹿のように軽く走る。");
            deer.m_runStaminaDrainModifier = BlackForestConfig.V("deerRunStamina") - 1f;
            deer.m_speedModifier = BlackForestConfig.V("deerSpeed") - 1f;

            SE_Stats boar = Make<SE_Stats>(SeBoar, "猪の目をした牧人",
                $"近く（60m）の動物のテイムが ×2 で進む。近く（{N(BlackForestConfig.V("boarRange"))}m）の飼っている動物は繁殖が ×{N(BlackForestConfig.V("boarBreed"))} になり、" +
                "傷ついても逃げずに戦う。");
            boar.m_attributes = StatusEffect.StatusAttribute.TamingBoost;

            // アイコンは品のものを借りる（状態の欄に兜の絵が出る）
            Icon(db, TrollHelm, troll);
            Icon(db, DeerHelm, deer);
            Icon(db, BoarHelm, boar);
            Icon(db, OdinHood, odin);

            // 里織り: 元のセット効果（スタミナ・体力の回復）を複製し、スキルの枠2つに 料理・鍛冶 を入れる
            SharedOf(db, HalfChest, out ItemDrop.ItemData.SharedData half);
            if (half == null) return;   // 品が無い（Shawesome が入っていない）。missing は Apply で数える
            if (_halfSrc == null)
            {
                _halfSrc = _orig.TryGetValue(HalfChest, out Orig o) && o.SetSe != null ? o.SetSe : half.m_setStatusEffect;
            }
            if (!(_halfSrc is SE_Stats src)) { missing.Add(HalfChest + ":セット効果が SE_Stats でない"); return; }
            if (src.m_skillLevel != Skills.SkillType.None || src.m_skillLevel2 != Skills.SkillType.None)
            {
                missing.Add(HalfChest + ":スキルの枠が埋まっている");
                return;
            }
            if (!_se.TryGetValue(SeHalfling, out StatusEffect hs) || hs == null)
            {
                hs = UnityEngine.Object.Instantiate(src);
                hs.name = SeHalfling;
                _se[SeHalfling] = hs;
            }
            SE_Stats h = (SE_Stats)hs;
            h.m_skillLevel = Skills.SkillType.Cooking;
            h.m_skillLevelModifier = BlackForestConfig.V("halfCooking");
            h.m_skillLevel2 = SmithSkill;
            h.m_skillLevelModifier2 = BlackForestConfig.V("halfSmith");
            // 2026-11-21 作者「里織の効果をさげよう。」: 元の mod の回復 ×2 を下げる（蛮族のスタミナの回復 ×1.25 と並べた）
            h.m_staminaRegenMultiplier = BlackForestConfig.V("halfStamRegen");
            h.m_healthRegenMultiplier = BlackForestConfig.V("halfHpRegen");
        }

        private static void Icon(ObjectDB db, string prefab, StatusEffect se)
        {
            if (se.m_icon != null) return;
            SharedOf(db, prefab, out ItemDrop.ItemData.SharedData s);
            if (s != null && s.m_icons != null && s.m_icons.Length > 0) se.m_icon = s.m_icons[0];
        }

        private static void SharedOf(ObjectDB db, string prefab, out ItemDrop.ItemData.SharedData s)
        {
            GameObject go = db.GetItemPrefab(prefab);
            ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
            s = drop != null && drop.m_itemData != null ? drop.m_itemData.m_shared : null;
        }

        private static StatusEffect Se(string name) { return _se.TryGetValue(name, out StatusEffect se) ? se : null; }

        /// <summary>品ごとの説明の足し文。</summary>
        private static string EffectText(string prefab)
        {
            switch (prefab)
            {
                case PointyHat:
                    return $"杖を持って、空中でもう一度ジャンプすると浮かんで飛べる（品質1で {N(HatSeconds(1, BlackForestConfig.V("hatBase"), BlackForestConfig.V("hatPerQuality")))} 秒・" +
                           $"品質4で {N(HatSeconds(4, BlackForestConfig.V("hatBase"), BlackForestConfig.V("hatPerQuality")))} 秒）。" +
                           $"飛び始めにエイトル {N(BlackForestConfig.V("hatEitrStart"))}、飛んでいる間は1秒ごとに {N(BlackForestConfig.V("hatEitrPerSec"))} を使う。" +
                           "もう一度ジャンプ・着地・エイトル切れで降りる。飛んでいる間は攻撃できない。";
                case OdinHood:
                case OdinCape:
                    return $"フードとケープをそろえると「オーディンの代償」: 与えるダメージ ×{N(BlackForestConfig.V("odinDamage"))}（木と岩を叩く力は変わらない）。" +
                           $"代償に、攻撃のスタミナが ×{N(BlackForestConfig.V("odinStamina"))}。";
                case HalfChest:
                case HalfLegs:
                    return $"衣とズボンをそろえると、料理 +{N(BlackForestConfig.V("halfCooking"))}・鍛冶 +{N(BlackForestConfig.V("halfSmith"))}（スタミナと体力の回復は ×{N(BlackForestConfig.V("halfStamRegen"))}・×{N(BlackForestConfig.V("halfHpRegen"))}）。";
                case TrollHelm:
                    return $"「トロルの一撃」: 両手の近接武器のダメージ +{Pct(BlackForestConfig.V("trollDamage"))}%（品質8で +{Pct(BlackForestConfig.V("trollDamage8"))}%・品質12で +{Pct(BlackForestConfig.V("trollDamage12"))}%）、" +
                           $"攻撃している最中に受けるダメージ −{Pct(2f - BlackForestConfig.V("trollHurt"))}%、よろけにくさ +{Pct(2f - BlackForestConfig.V("trollStagger"))}%。";
                case DeerHelm:
                    return $"「鹿の軸」: 走るときのスタミナ {Pct(BlackForestConfig.V("deerRunStamina"))}%・移動の速さ +{Pct(BlackForestConfig.V("deerSpeed"))}%。";
                case BoarHelm:
                    return $"「猪の目をした牧人」: 近く（60m）の動物のテイムが ×2 で進む。近く（{N(BlackForestConfig.V("boarRange"))}m）の飼っている動物は、" +
                           $"繁殖が ×{N(BlackForestConfig.V("boarBreed"))} になり、傷ついても逃げずに戦う。";
            }
            return null;
        }

        public static void Apply(ObjectDB db, string why, bool force)
        {
            if (db == null || db.m_items == null || db.m_items.Count == 0 || BlackForestConfig.Enabled == null) return;
            bool on = BlackForestConfig.On;
            string sig = Sig(db, on);
            if (!force && sig == _appliedSig) return;

            var missing = new List<string>();
            int wired = 0;
            var texts = new List<string>();

            // まず控えた元へ戻す（効果を作る前。里織りの複製の元を、当てた後の値で取らないため）
            foreach (string prefab in Prefabs)
            {
                SharedOf(db, prefab, out ItemDrop.ItemData.SharedData s);
                if (s == null) { missing.Add(prefab); continue; }
                if (!_orig.TryGetValue(prefab, out Orig o))
                {
                    // 元の値は差し替えで消えない控えから（新しい Everheim が、前の Everheim の当てた後の値を「元」と取らないように）
                    object[] a = global::Everheim.Orig.Get("BlackForest|" + prefab, new object[] { s.m_equipStatusEffect, s.m_setStatusEffect, s.m_setName, s.m_setSize, s.m_description });
                    o = new Orig { EquipSe = a[0] as StatusEffect, SetSe = a[1] as StatusEffect, SetName = a[2] as string, SetSize = a[3] is int n ? n : s.m_setSize, Desc = a[4] as string };
                    _orig[prefab] = o;
                }
                else if (s.m_description != null && !s.m_description.Contains(DescMark) && s.m_description != o.Desc)
                {
                    o.Desc = s.m_description;   // 別の mod が説明を書き直した。新しい方を元として控え直す
                    object[] a = global::Everheim.Orig.Peek<object[]>("BlackForest|" + prefab);
                    if (a != null && a.Length > 4) a[4] = o.Desc;
                }
                s.m_equipStatusEffect = o.EquipSe;
                s.m_setStatusEffect = o.SetSe;
                s.m_setName = o.SetName;
                s.m_setSize = o.SetSize;
                s.m_description = o.Desc;
            }

            if (on)
            {
                EnsureEffects(db, missing);
                foreach (string prefab in Prefabs)
                {
                    SharedOf(db, prefab, out ItemDrop.ItemData.SharedData s);
                    if (s == null) continue;
                    Orig o = _orig[prefab];
                    string what = null;
                    switch (prefab)
                    {
                        case PointyHat:
                            what = "説明だけ（飛行は入力と動きの前置き）";
                            break;
                        case OdinHood:
                        case OdinCape:
                            s.m_setName = OdinSetName;
                            s.m_setSize = 2;
                            s.m_setStatusEffect = Se(SeOdin);
                            what = "セット=" + SeOdin;
                            break;
                        case HalfChest:
                        case HalfLegs:
                            StatusEffect hs = Se(SeHalfling);
                            if (hs == null || o.SetSe == null || string.IsNullOrEmpty(o.SetName) || o.SetSize < 2) { missing.Add(prefab + ":セット"); continue; }
                            s.m_setStatusEffect = hs;
                            what = "セット=" + SeHalfling;
                            break;
                        case TrollHelm:
                            s.m_equipStatusEffect = Se(SeTroll);
                            what = "装備=" + SeTroll;
                            break;
                        case DeerHelm:
                            s.m_equipStatusEffect = Se(SeDeer);
                            what = "装備=" + SeDeer;
                            break;
                        case BoarHelm:
                            s.m_equipStatusEffect = Se(SeBoar);
                            what = "装備=" + SeBoar;
                            break;
                    }
                    if (o.EquipSe != null && s.m_equipStatusEffect != o.EquipSe)
                        FirstN.Log("bf_replace_" + prefab, 1, Tag + prefab + " の元の装備中の効果 " + o.EquipSe.name + " を置き換えた");
                    s.m_description = (o.Desc ?? "") + "\n\n" + DescMark + ": " + EffectText(prefab);
                    wired++;
                    texts.Add(prefab + " " + what);
                }
            }
            _appliedSig = Sig(db, on);

            Plugin.Log.LogInfo($"{Tag}ready n={wired} missing={(missing.Count == 0 ? "-" : string.Join(",", missing.ToArray()))} on={(on ? 1 : 0)} " +
                               $"hat={(BlackForestConfig.HatOn ? 1 : 0)} hold={(BlackForestConfig.HoldOn ? 1 : 0)} smith={(int)SmithSkill}（{why}）: " +
                               (texts.Count == 0 ? "-" : string.Join(" / ", texts.ToArray())));
        }

        /// <summary>当て直すかの印: 有効か・数・説明に足し文が残っている品の数（別の mod が後から書き直したら当て直す）。</summary>
        private static string Sig(ObjectDB db, bool on)
        {
            int n = 0;
            foreach (string prefab in Prefabs)
            {
                SharedOf(db, prefab, out ItemDrop.ItemData.SharedData s);
                if (s != null && s.m_description != null && s.m_description.Contains(DescMark)) n++;
            }
            return (on ? "1|" : "0|") + BlackForestConfig.Raw + "|" + n.ToString(CultureInfo.InvariantCulture);
        }

        public static void OnUpdate()
        {
            BlackForestCheck.OnSceneUpdate();
            if (Time.time < _nextCheck) return;
            _nextCheck = Time.time + 1f;
            Apply(ObjectDB.instance, ServerConfig.HasServerValues ? "サーバーの値が届いたので当て直した" : "設定か説明が変わったので当て直した", false);
        }

        // ------------------------------------------------------------------
        // とんがり帽子の飛行（この端末の本人ぶん。CapeFlight.cs と同じ動かし方）
        // ------------------------------------------------------------------

        private static bool _hatFlying;
        private static float _hatLeft;
        private static bool _hatFailed;

        public static bool HatFlying { get { return _hatFlying; } }

        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> RHelmet =
            AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_helmetItem");
        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> RRight =
            AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_rightItem");
        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> RLeft =
            AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_leftItem");
        private static readonly AccessTools.FieldRef<Character, Vector3> RMoveDir =
            AccessTools.FieldRefAccess<Character, Vector3>("m_moveDir");
        private static readonly AccessTools.FieldRef<Character, Vector3> RCurrentVel =
            AccessTools.FieldRefAccess<Character, Vector3>("m_currentVel");
        private static readonly AccessTools.FieldRef<Character, Rigidbody> RBody =
            AccessTools.FieldRefAccess<Character, Rigidbody>("m_body");
        private static readonly AccessTools.FieldRef<Character, Quaternion> RLookYaw =
            AccessTools.FieldRefAccess<Character, Quaternion>("m_lookYaw");
        private static readonly AccessTools.FieldRef<Character, float> RMaxAirAltitude =
            AccessTools.FieldRefAccess<Character, float>("m_maxAirAltitude");
        private static readonly AccessTools.FieldRef<Character, float> RLastGroundTouch =
            AccessTools.FieldRefAccess<Character, float>("m_lastGroundTouch");
        private static readonly Func<Character, float> DRunSpeedFactor =
            AccessTools.MethodDelegate<Func<Character, float>>(AccessTools.Method(typeof(Character), "GetRunSpeedFactor"));
        private static readonly Action<Character> DUpdateEyeRotation =
            AccessTools.MethodDelegate<Action<Character>>(AccessTools.Method(typeof(Character), "UpdateEyeRotation"));
        private static readonly Action<Character> DUpdateBodyFriction =
            AccessTools.MethodDelegate<Action<Character>>(AccessTools.Method(typeof(Character), "UpdateBodyFriction"));

        /// <summary>かぶっているとんがり帽子（無ければ null）。</summary>
        private static ItemDrop.ItemData Hat(Player p)
        {
            ItemDrop.ItemData item = RHelmet(p);
            return item != null && item.m_dropPrefab != null && item.m_dropPrefab.name == PointyHat ? item : null;
        }

        private static bool IsStaff(ItemDrop.ItemData item)
        {
            if (item == null || item.m_shared == null) return false;
            return item.m_shared.m_skillType == Skills.SkillType.ElementalMagic || item.m_shared.m_skillType == Skills.SkillType.BloodMagic;
        }

        private static bool HoldsStaff(Player p) { return IsStaff(RRight(p)) || IsStaff(RLeft(p)); }

        private static void StopHat(Player p)
        {
            if (!_hatFlying) return;
            _hatFlying = false;
            if (p == null) return;
            Rigidbody body = RBody(p);
            if (body != null) body.useGravity = true;
        }

        /// <summary>入力（Player.SetControls の前・マントの飛行より先）。</summary>
        public static void OnControls(Player p, ref bool attack, ref bool attackHold, ref bool secondaryAttack,
            ref bool secondaryAttackHold, ref bool block, ref bool blockHold, ref bool jump, ref bool crouch, ref bool dodge)
        {
            if (p == null || p != Player.m_localPlayer) return;
            if (!BlackForestConfig.HatOn || _hatFailed) { StopHat(p); return; }

            if (_hatFlying)
            {
                if (jump) StopHat(p);       // もう一度押すと降りる
                jump = false;               // 回避・立ち上がり・マントの飛行に回さない
                dodge = false;
                crouch = false;
                // 🔴 降りた回も攻撃・ブロックは落とす（同じ押下で杖を振らない）。
                CapeFlight.FilterControls(true, ref attack, ref attackHold, ref secondaryAttack, ref secondaryAttackHold, ref block, ref blockHold);
                return;
            }

            if (!jump) return;
            if (p.IsDead() || p.IsAttached() || p.IsSwimming() || p.IsTeleporting() || p.InPlaceMode() || p.IsOnGround()) return;
            if (CapeFlight.Flying) return;
            // 飛べるマントを着けていてゲージが残っていれば、マントに任せる（マントの方が長く飛べる）
            if (CapeFlightConfig.On && CapeFlight.WearsHolder(p) && CapeFlight.Gauge > 0f) return;
            ItemDrop.ItemData hat = Hat(p);
            if (hat == null || !HoldsStaff(p)) return;
            float start = BlackForestConfig.V("hatEitrStart");
            if (start > 0f && !p.HaveEitr(start)) return;

            if (start > 0f) p.UseEitr(start);
            _hatLeft = HatSeconds(hat.m_quality, BlackForestConfig.V("hatBase"), BlackForestConfig.V("hatPerQuality"));
            if (_hatLeft <= 0f) return;
            _hatFlying = true;
            jump = false;
            CapeFlight.FilterControls(true, ref attack, ref attackHold, ref secondaryAttack, ref secondaryAttackHold, ref block, ref blockHold);
        }

        /// <summary>動き（Character.UpdateMotion の前）。false を返すと元の処理を飛ばす。</summary>
        public static bool OnMotion(Character c, float dt)
        {
            if (!_hatFlying) return true;
            Player p = c as Player;
            if (p == null || p != Player.m_localPlayer) return true;
            try
            {
                if (!BlackForestConfig.HatOn || p.IsDead() || p.IsAttached() || p.IsSwimming() || p.IsTeleporting() || p.IsOnGround()
                    || Hat(p) == null || !HoldsStaff(p) || CapeFlight.Flying)
                {
                    StopHat(p);
                    return true;
                }
                float cost = BlackForestConfig.V("hatEitrPerSec") * dt;
                if (cost > 0f)
                {
                    if (!p.HaveEitr(cost)) { StopHat(p); return true; }   // エイトル切れ。そのまま落ちる
                    p.UseEitr(cost);
                }
                _hatLeft -= dt;
                if (_hatLeft <= 0f) { StopHat(p); return true; }
                Fly(p, dt);
                return false;
            }
            catch (Exception e)
            {
                // 動きが落ちたら、以後は飛ばない（毎フレーム落ち続けない）。
                _hatFailed = true;
                _hatFlying = false;
                try { Rigidbody body = RBody(p); if (body != null) body.useGravity = true; } catch { }
                Plugin.Log.LogWarning(Tag + "とんがり帽子の飛行の処理が落ちたので無効にした: " + e.GetType().Name + ": " + e.Message);
                return true;
            }
        }

        /// <summary>`CapeFlight.Fly` と同じ動かし方（`Character.UpdateDebugFly` の手順に沿う）。上下は見ている向きへ進む（CapeFlight.FlyDir）。</summary>
        private static void Fly(Player p, float dt)
        {
            DUpdateBodyFriction(p);

            float speed = p.m_runSpeed * DRunSpeedFactor(p);
            Vector3 target = CapeFlight.FlyDir(RMoveDir(p), p.GetLookDir()) * speed;

            Vector3 vel = Vector3.Lerp(RCurrentVel(p), target, 0.5f);
            RCurrentVel(p) = vel;
            Rigidbody body = RBody(p);
            body.linearVelocity = vel;
            body.useGravity = false;
            RLastGroundTouch(p) += Time.fixedDeltaTime;   // 本物の接地を残す（着地で降りる）
            RMaxAirAltitude(p) = p.transform.position.y;   // 降りた高さから落下を数える
            body.rotation = Quaternion.RotateTowards(p.transform.rotation, RLookYaw(p), p.m_turnSpeed * dt);
            body.angularVelocity = Vector3.zero;
            DUpdateEyeRotation(p);
        }

        // ------------------------------------------------------------------
        // 族長の猪頭飾り: 繁殖と踏みとどまり（生き物の持ち主の端末で、印 TamingBoost を見る）
        // ------------------------------------------------------------------

        private static readonly List<Player> _near = new List<Player>();

        /// <summary>pos から range 内に、印 TamingBoost を持つプレイヤーがいるか（印は ZDO で配られるので、他人の分も読める）。</summary>
        public static bool HerderNear(Vector3 pos, float range)
        {
            if (range <= 0f) return false;
            _near.Clear();
            Player.GetPlayersInRange(pos, range, _near);
            foreach (Player p in _near)
            {
                SEMan seman = p != null ? p.GetSEMan() : null;
                if (seman != null && seman.HaveStatusAttribute(StatusEffect.StatusAttribute.TamingBoost)) return true;
            }
            return false;
        }

        public sealed class BreedState { public float Skip; public float Duration; }

        public static BreedState BeforeProcreate(Procreation pr)
        {
            if (pr == null || !BlackForestConfig.On) return null;
            float mul = BlackForestConfig.V("boarBreed");
            if (mul <= 1f || !HerderNear(pr.transform.position, BlackForestConfig.V("boarRange"))) return null;
            var st = new BreedState { Skip = pr.m_pregnancyChance, Duration = pr.m_pregnancyDuration };
            pr.m_pregnancyChance = BoostedSkipChance(st.Skip, mul);
            pr.m_pregnancyDuration = st.Duration / mul;
            return st;
        }

        public static void AfterProcreate(Procreation pr, BreedState st)
        {
            if (pr == null || st == null) return;
            pr.m_pregnancyChance = st.Skip;
            pr.m_pregnancyDuration = st.Duration;
        }

        private sealed class HerdBox { public float Until; public bool Near; }
        private static readonly ConditionalWeakTable<MonsterAI, HerdBox> _herd = new ConditionalWeakTable<MonsterAI, HerdBox>();
        private static readonly AccessTools.FieldRef<BaseAI, Character> RAiChar = AccessTools.FieldRefAccess<BaseAI, Character>("m_character");

        public sealed class HoldState { public float FleeLow; public bool FleeUnreach; }

        /// <summary>飼っている動物の近くに牧人がいれば、この1回だけ「体力が減ったら逃げる」「届かない相手から逃げる」を止める。</summary>
        public static HoldState BeforeAi(MonsterAI ai)
        {
            if (ai == null || !BlackForestConfig.HoldOn) return null;
            Character c = RAiChar(ai);
            if (c == null || !c.IsTamed()) return null;
            if (ai.m_fleeIfLowHealth <= 0f && !ai.m_fleeIfHurtWhenTargetCantBeReached) return null;
            HerdBox box = _herd.GetValue(ai, _ => new HerdBox());
            if (Time.time >= box.Until)
            {
                box.Until = Time.time + 2f;   // 毎フレーム探さない
                box.Near = HerderNear(ai.transform.position, BlackForestConfig.V("boarRange"));
            }
            if (!box.Near) return null;
            var st = new HoldState { FleeLow = ai.m_fleeIfLowHealth, FleeUnreach = ai.m_fleeIfHurtWhenTargetCantBeReached };
            ai.m_fleeIfLowHealth = 0f;
            ai.m_fleeIfHurtWhenTargetCantBeReached = false;
            return st;
        }

        public static void AfterAi(MonsterAI ai, HoldState st)
        {
            if (ai == null || st == null) return;
            ai.m_fleeIfLowHealth = st.FleeLow;
            ai.m_fleeIfHurtWhenTargetCantBeReached = st.FleeUnreach;
        }

        // ------------------------------------------------------------------
        // 自己検査が読むもの
        // ------------------------------------------------------------------

        internal static StatusEffect SeOf(string name) { return Se(name); }
        internal static string SeNameOdin => SeOdin;
        internal static string SeNameHalfling => SeHalfling;
        internal static string SeNameTroll => SeTroll;
        internal static string SeNameDeer => SeDeer;
        internal static string SeNameBoar => SeBoar;
        internal static IEnumerable<string> AllPrefabs => Prefabs;
        internal static bool DescHasMark(string desc) { return desc != null && desc.Contains(DescMark); }
    }

    /// <summary>
    /// 自己検査（複製の専用サーバーでだけ・BfCheck=true のとき1回）。品への当て方と、計算の関数を数える。
    /// 🔴 飛行・テイム・繁殖の手触りはここでは測れない（プレイヤーが要る）。
    /// </summary>
    internal static class BlackForestCheck
    {
        private const string Tag = "[BlackForestCheck] ";
        private static bool _done;
        private static int _pass, _fail;

        public static void OnSceneUpdate()
        {
            if (_done) return;
            if (BlackForestConfig.Check == null || !BlackForestConfig.Check.Value) { _done = true; return; }
            if (ZNet.instance == null || !ZNet.instance.IsDedicated()) { _done = true; return; }
            if (ObjectDB.instance == null || ObjectDB.instance.m_items == null || ObjectDB.instance.m_items.Count == 0) return;
            _done = true;
            try { RunAll(); }
            catch (Exception e) { Plugin.Log.LogWarning(Tag + "FAIL 検査そのものが落ちた: " + e); }
        }

        private static void RunAll()
        {
            ObjectDB db = ObjectDB.instance;
            BlackForest.Apply(db, "自己検査の前", true);

            // ① 純粋な関数
            Judge("両手の近接（大剣）", BlackForest.IsTwoHandedMelee(ItemDrop.ItemData.ItemType.TwoHandedWeapon, Skills.SkillType.Swords), "true");
            Judge("両手の近接（拳）", BlackForest.IsTwoHandedMelee(ItemDrop.ItemData.ItemType.TwoHandedWeapon, Skills.SkillType.Unarmed), "true");
            Judge("両手でも杖は外す", !BlackForest.IsTwoHandedMelee(ItemDrop.ItemData.ItemType.TwoHandedWeapon, Skills.SkillType.ElementalMagic), "false");
            Judge("両手でもつるはしは外す", !BlackForest.IsTwoHandedMelee(ItemDrop.ItemData.ItemType.TwoHandedWeapon, Skills.SkillType.Pickaxes), "false");
            Judge("片手は外す", !BlackForest.IsTwoHandedMelee(ItemDrop.ItemData.ItemType.OneHandedWeapon, Skills.SkillType.Swords), "false");

            var d = new HitData.DamageTypes { m_blunt = 10f, m_slash = 10f, m_chop = 10f, m_pickaxe = 10f, m_fire = 10f };
            BlackForest.ScaleCombat(ref d, 2f);
            Judge("戦いのダメージだけ倍", Near(d.m_blunt, 20f) && Near(d.m_slash, 20f) && Near(d.m_fire, 20f) && Near(d.m_chop, 10f) && Near(d.m_pickaxe, 10f),
                  $"打20 斬20 火20 木10 岩10 → 打{Num(d.m_blunt)} 斬{Num(d.m_slash)} 火{Num(d.m_fire)} 木{Num(d.m_chop)} 岩{Num(d.m_pickaxe)}");

            float b = BlackForestConfig.V("hatBase"), q = BlackForestConfig.V("hatPerQuality");
            Judge("帽子の秒（品質1〜4）", Near(BlackForest.HatSeconds(1, b, q), b + q) && Near(BlackForest.HatSeconds(4, b, q), b + 4 * q),
                  $"{Num(BlackForest.HatSeconds(1, b, q))}/{Num(BlackForest.HatSeconds(2, b, q))}/{Num(BlackForest.HatSeconds(3, b, q))}/{Num(BlackForest.HatSeconds(4, b, q))}");
            Judge("繁殖の見送り（0.5 を ×2）", Near(BlackForest.BoostedSkipChance(0.5f, 2f), 0f), Num(BlackForest.BoostedSkipChance(0.5f, 2f)));
            Judge("繁殖の見送り（0.8 を ×2）", Near(BlackForest.BoostedSkipChance(0.8f, 2f), 0.6f), Num(BlackForest.BoostedSkipChance(0.8f, 2f)));

            // ② 品への当て方
            foreach (string prefab in BlackForest.AllPrefabs)
            {
                ItemDrop.ItemData.SharedData s = Shared(db, prefab);
                Judge("品がある: " + prefab, s != null, s == null ? "無い" : "ある");
                if (s != null) Judge("説明の足し文: " + prefab, BlackForest.DescHasMark(s.m_description), BlackForest.DescHasMark(s.m_description) ? "ある" : "無い");
            }

            foreach (string prefab in new[] { BlackForest.OdinHood, BlackForest.OdinCape })
            {
                ItemDrop.ItemData.SharedData s = Shared(db, prefab);
                if (s == null) continue;
                var se = s.m_setStatusEffect as SE_EverheimCombatMul;
                Judge("オーディンのセット: " + prefab, s.m_setName == BlackForest.OdinSetName && s.m_setSize == 2 && se != null
                      && Near(se.m_combatMul, BlackForestConfig.V("odinDamage")) && Near(se.m_attackStaminaUseModifier, BlackForestConfig.V("odinStamina") - 1f),
                      $"{s.m_setName}/{s.m_setSize}/{(se != null ? se.name + " ×" + Num(se.m_combatMul) + " スタミナ" + Num(se.m_attackStaminaUseModifier) : "なし")}");
            }

            foreach (string prefab in new[] { BlackForest.HalfChest, BlackForest.HalfLegs })
            {
                ItemDrop.ItemData.SharedData s = Shared(db, prefab);
                if (s == null) continue;
                var se = s.m_setStatusEffect as SE_Stats;
                Judge("里織りのスキル: " + prefab, se != null && se.name == BlackForest.SeNameHalfling
                      && se.m_skillLevel == Skills.SkillType.Cooking && Near(se.m_skillLevelModifier, BlackForestConfig.V("halfCooking"))
                      && se.m_skillLevel2 == BlackForest.SmithSkill && Near(se.m_skillLevelModifier2, BlackForestConfig.V("halfSmith")),
                      se == null ? "なし" : $"{se.name} {se.m_skillLevel}+{Num(se.m_skillLevelModifier)} {(int)se.m_skillLevel2}+{Num(se.m_skillLevelModifier2)}");
            }

            ItemDrop.ItemData.SharedData troll = Shared(db, BlackForest.TrollHelm);
            if (troll != null)
            {
                var se = troll.m_equipStatusEffect as SE_EverheimCombatMul;
                Judge("荘厳な兜", se != null && se.m_twoHandedMeleeOnly && Near(se.m_combatMul, BlackForestConfig.V("trollDamage"))
                      && Near(se.m_staggerModifier, BlackForestConfig.V("trollStagger") - 1f),
                      se == null ? "なし" : $"×{Num(se.m_combatMul)} 両手だけ={se.m_twoHandedMeleeOnly} よろけ{Num(se.m_staggerModifier)}");
            }
            ItemDrop.ItemData.SharedData deer = Shared(db, BlackForest.DeerHelm);
            if (deer != null)
            {
                var se = deer.m_equipStatusEffect as SE_Stats;
                Judge("族長の鹿頭飾り", se != null && Near(se.m_runStaminaDrainModifier, BlackForestConfig.V("deerRunStamina") - 1f)
                      && Near(se.m_speedModifier, BlackForestConfig.V("deerSpeed") - 1f) && SpeedClamp.AllowedSe(se),
                      se == null ? "なし" : $"走るスタミナ{Num(se.m_runStaminaDrainModifier)} 移動{Num(se.m_speedModifier)} 速さを許す={SpeedClamp.AllowedSe(se)}");
            }
            ItemDrop.ItemData.SharedData boar = Shared(db, BlackForest.BoarHelm);
            if (boar != null)
            {
                StatusEffect se = boar.m_equipStatusEffect;
                Judge("族長の猪頭飾り", se != null && (se.m_attributes & StatusEffect.StatusAttribute.TamingBoost) != 0,
                      se == null ? "なし" : se.name + " " + se.m_attributes);
            }

            Plugin.Log.LogInfo($"{Tag}done pass={_pass} fail={_fail}");
        }

        private static ItemDrop.ItemData.SharedData Shared(ObjectDB db, string prefab)
        {
            GameObject go = db.GetItemPrefab(prefab);
            ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
            return drop != null && drop.m_itemData != null ? drop.m_itemData.m_shared : null;
        }

        private static void Judge(string name, bool ok, string actual)
        {
            if (ok) _pass++; else _fail++;
            Plugin.Log.LogInfo($"{Tag}{(ok ? "PASS" : "FAIL")} {name}: {actual}");
        }

        private static bool Near(float a, float b) { return Mathf.Abs(a - b) < 1e-3f; }
        private static string Num(float v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }
    }

    // 🔴 どのパッチも例外を外へ出さない（入力・動き・AI の途中で投げると元の処理が止まる）。記録は箇所ごとに最初の3回だけ。

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_BlackForest
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { BlackForest.Apply(__instance, "ObjectDB の準備", true); }
            catch (Exception e) { Plugin.Log.LogWarning(BlackForest.Tag + "120_BlackForest の適用に失敗した: " + e); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ObjectDB_CopyOtherDB_BlackForest
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { BlackForest.Apply(__instance, "ObjectDB の写し", true); }
            catch (Exception e) { Plugin.Log.LogWarning(BlackForest.Tag + "120_BlackForest の適用に失敗した: " + e); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_BlackForest
    {
        private static void Postfix()
        {
            try { BlackForest.OnUpdate(); }
            catch (Exception e) { FirstN.Log("bf_upd", 3, BlackForest.Tag + "当て直しで失敗: " + e.Message); }
        }
    }

    /// <summary>🔴 マントの飛行（Player_SetControls_CapeFlight）より先に走らせる。帽子で飛んでいる間の押し直しを、マントに回さない。</summary>
    [HarmonyPatch(typeof(Player), "SetControls")]
    public static class Player_SetControls_BlackForestHat
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Player __instance, ref bool attack, ref bool attackHold, ref bool secondaryAttack,
            ref bool secondaryAttackHold, ref bool block, ref bool blockHold, ref bool jump, ref bool crouch, ref bool dodge)
        {
            try
            {
                BlackForest.OnControls(__instance, ref attack, ref attackHold, ref secondaryAttack, ref secondaryAttackHold,
                    ref block, ref blockHold, ref jump, ref crouch, ref dodge);
            }
            catch (Exception e) { FirstN.Log("bf_ctl", 3, BlackForest.Tag + "とんがり帽子の入力で失敗: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Character), "UpdateMotion")]
    public static class Character_UpdateMotion_BlackForestHat
    {
        private static bool Prefix(Character __instance, float dt)
        {
            return BlackForest.OnMotion(__instance, dt);
        }
    }

    [HarmonyPatch(typeof(Procreation), "Procreate")]
    public static class Procreation_Procreate_BlackForest
    {
        private static void Prefix(Procreation __instance, out BlackForest.BreedState __state)
        {
            __state = null;
            try { __state = BlackForest.BeforeProcreate(__instance); }
            catch (Exception e) { FirstN.Log("bf_breed", 3, BlackForest.Tag + "繁殖の前で失敗: " + e.Message); }
        }

        private static void Postfix(Procreation __instance, BlackForest.BreedState __state)
        {
            try { BlackForest.AfterProcreate(__instance, __state); }
            catch (Exception e) { FirstN.Log("bf_breed2", 3, BlackForest.Tag + "繁殖の後で失敗: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(MonsterAI), nameof(MonsterAI.UpdateAI))]
    public static class MonsterAI_UpdateAI_BlackForest
    {
        private static void Prefix(MonsterAI __instance, out BlackForest.HoldState __state)
        {
            __state = null;
            try { __state = BlackForest.BeforeAi(__instance); }
            catch (Exception e) { FirstN.Log("bf_hold", 3, BlackForest.Tag + "踏みとどまりの前で失敗: " + e.Message); }
        }

        private static void Postfix(MonsterAI __instance, BlackForest.HoldState __state)
        {
            try { BlackForest.AfterAi(__instance, __state); }
            catch (Exception e) { FirstN.Log("bf_hold2", 3, BlackForest.Tag + "踏みとどまりの後で失敗: " + e.Message); }
        }
    }
}
