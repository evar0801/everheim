using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 黒い森の防具の系統を組み直す（125_BlackForestLines・2026-11-22 作者）。
    ///
    /// 作者の言葉（逐語・抜粋）:
    ///   「次に青銅装備(Q1でもいい)とトロル装備(Q1でもいい)を融合して、トロル狩りの鎧を作れるようにする。この鎧の性能を変える。セットで槍と長柄武器のスキルレベルを+20ずつ足し、攻撃スタミナ-5%。防御力を青銅板の鎧と同等にする。」
    ///   「そうなると、蛮族と戦士と牙猪の鎧が余るから、ここをあなたの推奨で空いた性能的な枠で納めて。」
    ///   「古代の鎧の性能を変える。1部位18で最高にして、セット効果に板金と同じ受け止めを持たせ、実質的な最硬にする。」
    ///   「戦猪の鎧の性能を変える。1部位14にして、ほかの武器種の強化みたいに両手で持つ武器のセット効果を推奨で。」
    ///   「見習い魔導士装備の性能を変える。属性魔法・血の魔法+15と消費エイトル-20%でいこう。沼以降の魔法系装備も-20%は変動なしでずっと同じ値を付けていく。変えるのは属性・血魔法のスキルレベルを一段階に5ずつ足していくだけ。」
    ///   「荘厳な鎧の性能を変える。Q1で12スタートで、Q12まで上げられる装備。Q5-8は鉄、Q9-12は銀で要求量をそれぞれ100/200/300/400使わせよう。他にもあなたの推奨で素材入れておいて。」
    ///
    /// ① 7系統（防御は最大まで強化したときの1部位。セット効果は3部位で、Everheim が作った物に付け替える＝元の mod の共有のセット効果は触らない）
    ///   名前は武器術（2026-11-22 作者「"〇術"みたいな感じが良い。そしてそれをその後の同じ系統の装備でずっと使い続ける」）。軽装・重装の決まった値は WeaponArts。
    ///   トロル狩り 14  槍術・重装 槍 +20・ポールアーム +20・槍とポールアームのダメージ +5% ＋重装（前段は 124_BlackForestGear の青銅＋トロル革）
    ///   古代       18  盾術    盾 +20・盾で防ぐスタミナ −30%・体力の再生 +10%（板金と同じ。武器術の決まりの外）
    ///   戦猪       14  剣術・重装 剣 +20・剣のダメージ +5% ＋重装（2026-11-25 作者。名前の重装・軽装と効果を揃えた）
    ///   戦士       14  棍棒術・重装 棍棒 +20・棍棒のダメージ +5% ＋重装（沼の戦士の鱗鎧と同じ系統）
    ///   蛮族       12  剣術・軽装 剣 +20・剣のダメージ +5% ＋軽装（トロル革から作る）
    ///   牙猪       12  拳術    素手 +20・素手のダメージ +5% ＋軽装＋パリィの受付 0.06秒・素手で防ぐ力 +30
    ///   黒革の猟師 そのまま 弓術 弓・クロスボウ +20・ダメージ +10% ＋軽装（沼の腐った革の猟師と同じ）
    /// ② 荘厳な兜 trollhelm: 12＋2/段・最大品質 16（2026-12-05 に 12→16・平地まで）。作れず強化だけ（m_noCraftOnlyUpgrade）。黒い森・沼・山のガチャ石の鑑定で 0.3%（MajesticGacha）。
    ///    Q2〜4 は元の素材、Q5〜8 は鉄・古木の樹皮・しなびた骨、Q9〜12 は銀・狼の毛皮・黒曜石、Q13〜16 はブラックメタル・亜麻糸・針。台の段は 105_StationCap の表（荘厳な兜 3）で上限がかかる。
    /// ③ 魔導士の一式（HelmetSpellslinger_*_TW のセット効果・名前は「魔術」）: 属性魔法・血の魔法 = 黒い森 15 から1段階ごとに +5。エイトルの消費 −20%（全段同じ）。
    ///    沼の学士にあった「ダメージ +10%」（GearTweaks A16）は、全段そろえるために外した。
    /// 🔴 身に着けている間のセット効果は複製なので、変えた値は着け直したとき（次の出現）から効く。
    /// </summary>
    internal static class BlackForestLinesConfig
    {
        public const string Section = "125_BlackForestLines";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> MageEitr;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "黒い森の防具の系統（トロル狩り・古代・戦猪・戦士・蛮族・牙猪）と荘厳な兜・魔導士の一式を Everheim の値にする。false なら mod の値のまま。");
            MageEitr = config.Bind(Section, "MageEitr", 0.8f, "魔導士の一式をそろえたときのエイトルの消費の倍率（0.8 = −20%）。");
            ServerConfig.Register("bflOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("bflEitr", () => ServerConfig.Num(MageEitr.Value));
        }

        public static bool IsOn() => Enabled != null && ServerConfig.GetString("bflOn", Enabled.Value ? "1" : "0") == "1";
        public static float Eitr => MageEitr == null ? 0.8f : ServerConfig.GetFloat("bflEitr", MageEitr.Value);
    }

    internal static class BlackForestLines
    {
        internal const string Tag = "[BlackForestLines] ";

        private sealed class LineDef
        {
            public string Key, Label, Tooltip;
            public string[] Pieces;
            public float Armor, PerLevel;
            public Action<SE_Stats> Setup;
            public bool Speed;
            public bool CombatMul;   // true なら SE_EverheimCombatMul（両手の近接だけ）
            public bool DualDmg;     // true なら SE_EverheimDualDamage（2つ目のスキルにも同じ与ダメ）
            public WeaponArts.Kind Kind;
        }

        // 2026-11-22 作者「"〇術"みたいな感じが良い」「軽装系は消費スタミナ-20%と攻撃速度を固定で+20%ずつ上昇、それ以外は両手武器のブロック力*1.2倍とよろけ-25%を固定」。
        // 名前は沼から先の同じ系統（GearTweaks の8ライン・A12）と同じ。Armor < 0 なら防御は触らない（黒革の猟師）。
        // 2026-11-25 防御を図の版19へ（作者「一旦近接の修正した内容を反映させて。」・青銅の最大 14 を次の作った時に）:
        //   槍術・盾術・剣術重装・棍棒術重装 8/12 → 14、剣術軽装 6 → 8（重装 −6）、拳術 6 → 7（等価交換）。黒い森より先は GearRoutes の Armors
        private static readonly LineDef[] Lines =
        {
            // 2026-11-23 作者「ほかの剣術や棍棒術や斧術みたいにセット効果を合わせつつ、槍術は槍と長柄武器がどちらも盛りつつ」＝槍とポールアームの両方に +20・ダメージ +5%（槍術と長柄術を1本に）
            new LineDef { Key = "Spear", Label = "槍術・重装", Tooltip = "槍とポールアームのダメージ +5%。", Kind = WeaponArts.Kind.Heavy, DualDmg = true,
                Pieces = new[] { "bronzetrollhelm", "trollchest", "trolllegs" }, Armor = 14f, PerLevel = 2f,
                Setup = s => { Skill(s, Skills.SkillType.Spears, 20f, Skills.SkillType.Polearms, 20f); Dmg(s, Skills.SkillType.Spears, 1.05f); ((SE_EverheimDualDamage)s).m_extraSkill = Skills.SkillType.Polearms; } },
            new LineDef { Key = "Block", Label = "盾術", Tooltip = "盾で防ぐときのスタミナ −30%。体力の再生 +10%。",
                Pieces = new[] { "ancienthelm", "ancientchest", "ancientlegs" }, Armor = 14f, PerLevel = 2f,
                Setup = s => { Skill(s, Skills.SkillType.Blocking, 20f, Skills.SkillType.None, 0f); s.m_blockStaminaUseModifier = -0.30f; s.m_healthRegenMultiplier = 1.1f; } },
            // 沼の板金（JudesEquipment）。セット効果の実体の名前が品の名前と違い、GearTweaks の名前探しでは見つからなかったので、ここで古代と同じ物を付ける（防御は元のまま）
            new LineDef { Key = "BlockPlate", Label = "盾術", Tooltip = "盾で防ぐときのスタミナ −30%。体力の再生 +10%。",
                Pieces = new[] { "ArmorPlateIronHelmetJD", "ArmorPlateIronChestJD", "ArmorPlateIronLegsJD" }, Armor = -1f, PerLevel = -1f,
                Setup = s => { Skill(s, Skills.SkillType.Blocking, 20f, Skills.SkillType.None, 0f); s.m_blockStaminaUseModifier = -0.30f; s.m_healthRegenMultiplier = 1.1f; } },
            // 2026-11-23 作者「戦猪の鎧のセット効果名は剣術でいいよ。蛮族と同じでいい。違うのは、移動速度と防御力。…守りの誓いを剣術・重装に変えよう」（両手術はなくした・V-546）
            // 2026-11-25 作者「全セット効果の重装と書かれた方は、攻撃スタミナ減少と攻撃速度をなくし、受けるよろけ −25%・両手武器で防ぐ力 ×1.2に変えておいて。逆に、軽装と書かれた方は攻撃スタミナ減少と攻撃速度で統一してほしい。」
            new LineDef { Key = "Heavy", Label = "剣術・重装", Tooltip = "剣のダメージ +5%。", Kind = WeaponArts.Kind.Heavy,
                Pieces = new[] { "heavybronzehelm", "heavybronzechest", "heavybronzelegs" }, Armor = 14f, PerLevel = 2f,
                Setup = s => { Skill(s, Skills.SkillType.Swords, 20f, Skills.SkillType.None, 0f); Dmg(s, Skills.SkillType.Swords, 1.05f); } },
            new LineDef { Key = "Club", Label = "棍棒術・重装", Tooltip = "棍棒のダメージ +5%。", Kind = WeaponArts.Kind.Heavy,
                Pieces = new[] { "ArmorWarriorHelmet", "ArmorWarriorChest", "ArmorWarriorLegs" }, Armor = 14f, PerLevel = 2f,
                Setup = s => { Skill(s, Skills.SkillType.Clubs, 20f, Skills.SkillType.None, 0f); Dmg(s, Skills.SkillType.Clubs, 1.05f); } },
            new LineDef { Key = "Sword", Label = "剣術・軽装", Tooltip = "剣のダメージ +5%。", Kind = WeaponArts.Kind.Light,
                Pieces = new[] { "ArmorBarbarianBronzeHelmetJD", "ArmorBarbarianBronzeChestJD", "ArmorBarbarianBronzeLegsJD" }, Armor = 8f, PerLevel = 2f,
                Setup = s => { Skill(s, Skills.SkillType.Swords, 20f, Skills.SkillType.None, 0f); Dmg(s, Skills.SkillType.Swords, 1.05f); } },
            new LineDef { Key = "Fist", Label = "拳術", Tooltip = "素手のダメージ +5%。", Kind = WeaponArts.Kind.Fist,
                Pieces = new[] { "HelmetRazorback_TW", "ArmorRazorbackChest_TW", "ArmorRazorbackLegs_TW" }, Armor = 7f, PerLevel = 2f,
                Setup = s => { Skill(s, Skills.SkillType.Unarmed, 20f, Skills.SkillType.None, 0f); Dmg(s, Skills.SkillType.Unarmed, 1.05f); } },
            new LineDef { Key = "Bow", Label = "弓術", Tooltip = "弓とクロスボウのダメージ +10%。", Kind = WeaponArts.Kind.Light, DualDmg = true,
                Pieces = new[] { "HelmetHunter_TW", "ArmorHunterChest_TW", "ArmorHunterLegs_TW" }, Armor = -1f, PerLevel = -1f,
                Setup = s => { Skill(s, Skills.SkillType.Bows, 20f, Skills.SkillType.Crossbows, 20f); Dmg(s, Skills.SkillType.Bows, 1.10f); ((SE_EverheimDualDamage)s).m_extraSkill = Skills.SkillType.Crossbows; } },
            // ---- 沼から先で、図で道に置いたのにセット効果が元のままだった5つ（2026-11-27 装備DB の F19・[V-696] で防御だけ合わせた物）。
            //   作者（選択式）「図どおり入れる」。防御は GearRoutes の Armors が持つので触らない（Armor = -1）。マントは元のセット名のまま残るので、3部位では元の効果は出ない
            //   沼の影の外衣（Southsil の影の一式）: 元は影走り（76_ShadowSet＝走ると +40%）→ 剣術・軽装
            new LineDef { Key = "SwordWraith", Label = "剣術・軽装", Tooltip = "剣のダメージ +5%。", Kind = WeaponArts.Kind.Light,
                Pieces = new[] { "ss_lightwraithhelm", "ss_lightwraith", "ss_lightwraith_legs" }, Armor = -1f, PerLevel = -1f,
                Setup = s => { Skill(s, Skills.SkillType.Swords, 20f, Skills.SkillType.None, 0f); Dmg(s, Skills.SkillType.Swords, 1.05f); } },
            //   沼の熊の模様（バニラの狂戦士）: 元は体力の再生 ×1.3 ほか → 拳術
            new LineDef { Key = "FistBear", Label = "拳術", Tooltip = "素手のダメージ +5%。", Kind = WeaponArts.Kind.Fist,
                Pieces = new[] { "HelmetBerserkerHood", "ArmorBerserkerChest", "ArmorBerserkerLegs" }, Armor = -1f, PerLevel = -1f,
                Setup = s => { Skill(s, Skills.SkillType.Unarmed, 20f, Skills.SkillType.None, 0f); Dmg(s, Skills.SkillType.Unarmed, 1.05f); } },
            //   山のストーンゴーレムの鎧（元は魔法の石＝再生 ×1.1・氷に耐性）→ 盾術
            new LineDef { Key = "BlockGolem", Label = "盾術", Tooltip = "盾で防ぐときのスタミナ −30%。体力の再生 +10%。",
                Pieces = new[] { "skoghelm", "skogchest", "skoglegs" }, Armor = -1f, PerLevel = -1f,
                Setup = s => { Skill(s, Skills.SkillType.Blocking, 20f, Skills.SkillType.None, 0f); s.m_blockStaminaUseModifier = -0.30f; s.m_healthRegenMultiplier = 1.1f; } },
            //   平地の蛇の鱗の鎧（元は水泳 +30・再生 ×1.15・マントまでの4部位）→ 盾術。図「水泳 +30（元の効果から残す）」
            new LineDef { Key = "BlockSerpent", Label = "盾術", Tooltip = "盾で防ぐときのスタミナ −30%。体力の再生 +10%。",
                Pieces = new[] { "ArmorSerpentHelmet", "ArmorSerpentChest", "ArmorSerpentLegs" }, Armor = -1f, PerLevel = -1f,
                Setup = s => { Skill(s, Skills.SkillType.Blocking, 20f, Skills.SkillType.Swim, 30f); s.m_blockStaminaUseModifier = -0.30f; s.m_healthRegenMultiplier = 1.1f; } },
            //   平地の放浪者の服（元は剣 +15・スタミナの再生 ×1.15・運べる重さ +50）→ 剣術・軽装
            new LineDef { Key = "SwordWanderer", Label = "剣術・軽装", Tooltip = "剣のダメージ +5%。", Kind = WeaponArts.Kind.Light,
                Pieces = new[] { "ArmorWandererHelmet", "ArmorWandererChest", "ArmorWandererLegs" }, Armor = -1f, PerLevel = -1f,
                Setup = s => { Skill(s, Skills.SkillType.Swords, 20f, Skills.SkillType.None, 0f); Dmg(s, Skills.SkillType.Swords, 1.05f); } },
        };

        /// <summary>前の値を消してから書く（同じ物を何度も当て直すので）。</summary>
        private static void Clear(SE_Stats s)
        {
            Skill(s, Skills.SkillType.None, 0f, Skills.SkillType.None, 0f);
            s.m_modifyAttackSkill = Skills.SkillType.None; s.m_damageModifier = 1f;
            s.m_attackStaminaUseModifier = 0f; s.m_blockStaminaUseModifier = 0f; s.m_runStaminaUseModifier = 0f; s.m_runStaminaDrainModifier = 0f;
            s.m_staggerModifier = 0f; s.m_speedModifier = 0f; s.m_healthRegenMultiplier = 1f;
        }

        private static void Skill(SE_Stats s, Skills.SkillType a, float av, Skills.SkillType b, float bv)
        {
            s.m_skillLevel = a; s.m_skillLevelModifier = av; s.m_skillLevel2 = b; s.m_skillLevelModifier2 = bv;
        }
        private static void Dmg(SE_Stats s, Skills.SkillType k, float m) { s.m_modifyAttackSkill = k; s.m_damageModifier = m; }

        // 荘厳な兜
        internal const string Majestic = "trollhelm";
        private const float MajArmor = 12f, MajPerLevel = 2f;
        // 2026-12-05 作者（友人「荘厳な兜のティア上限を挙げたほうがいい」への選択式）:「平地まで伸ばす」→ 品質13〜16 は平地の素材・防御は1段ごとに +2（品質16で 42）。
        internal const int MajMaxQuality = 16;
        /// <summary>足す素材: 名前 → 品質ごとの量（添字＝品質。0〜4 は 0）。🔴 長さは MajMaxQuality+1。足りないと、その品質の強化がタダになる（GetAmount は配列の外を 0・元の素材は品質5から 0）。</summary>
        private static readonly Dictionary<string, int[]> MajExtra = new Dictionary<string, int[]>(StringComparer.Ordinal)
        {
            { "Iron",         new[] { 0, 0, 0, 0, 0, 100, 200, 300, 400, 0, 0, 0, 0, 0, 0, 0, 0 } },
            { "ElderBark",    new[] { 0, 0, 0, 0, 0, 20, 40, 60, 80, 0, 0, 0, 0, 0, 0, 0, 0 } },
            { "WitheredBone", new[] { 0, 0, 0, 0, 0, 10, 20, 30, 40, 0, 0, 0, 0, 0, 0, 0, 0 } },
            { "Silver",       new[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 100, 200, 300, 400, 0, 0, 0, 0 } },
            { "WolfPelt",     new[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 10, 20, 30, 40, 0, 0, 0, 0 } },
            { "Obsidian",     new[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 25, 50, 75, 100, 0, 0, 0, 0 } },
            { "BlackMetal",   new[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 100, 200, 300, 400 } },
            { "LinenThread",  new[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 20, 40, 60, 80 } },
            { "Needle",       new[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 10, 20, 30, 40 } },
        };

        /// <summary>その品質へ上げるときに足す素材の量（offline_check の値の試験が呼ぶ）。表に無い素材・範囲の外は 0。</summary>
        public static int MajesticCost(string mat, int quality)
            => MajExtra.TryGetValue(mat ?? "", out int[] a) && quality >= 0 && quality < a.Length ? a[quality] : 0;

        /// <summary>その品質へ上げるときに足す素材の合計（品質5以上は元の素材が 0 なので、これが 0 ならタダで上がる）。</summary>
        public static int MajesticTotal(int quality)
        {
            int n = 0;
            foreach (string k in MajExtra.Keys) n += MajesticCost(k, quality);
            return n;
        }

        /// <summary>その品質の防御（12＋2/段）。</summary>
        public static float MajesticArmor(int quality) => MajArmor + MajPerLevel * (quality - 1);

        // 魔導士の一式（段階 → 属性魔法・血の魔法）
        private static readonly Dictionary<string, float> MageBands = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase)
        {
            { "BlackForest", 15f }, { "Swamp", 20f }, { "Mountain", 25f }, { "Plains", 30f }, { "Mistlands", 35f },
            { "AshLands", 40f }, { "DeepNorth", 45f },
        };
        private const string MagePrefix = "HelmetSpellslinger_";

        // ---- 状態 ----
        private sealed class ItemOrig { public float Armor, PerLevel; public string SetName; public int SetSize; public StatusEffect SetSe; public int MaxQuality; }
        private sealed class MageOrig { public Skills.SkillType S1, S2; public float V1, V2; public string Tooltip, Name; }

        [NoCarry] private static readonly Dictionary<string, ItemOrig> _items = global::Everheim.Orig.Shared("BlackForestLines._items", () => new Dictionary<string, ItemOrig>(StringComparer.Ordinal));
        [NoCarry] private static readonly Dictionary<StatusEffect, MageOrig> _mage = global::Everheim.Orig.Shared("BlackForestLines._mage", () => new Dictionary<StatusEffect, MageOrig>());
        private static readonly Dictionary<string, StatusEffect> _se = new Dictionary<string, StatusEffect>(StringComparer.Ordinal);
        private static readonly HashSet<string> _decided = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, int> _displaced = new Dictionary<string, int>(StringComparer.Ordinal);
        private static readonly HashSet<int> _mageSeHashes = new HashSet<int>();
        /// <summary>荘厳な兜の素材: 品質ごとの量を決めた要件（足した物）と、Q5 から 0 にする元の要件。</summary>
        internal static readonly Dictionary<Piece.Requirement, int[]> CustomAmount = new Dictionary<Piece.Requirement, int[]>();
        internal static readonly HashSet<Piece.Requirement> ZeroFrom5 = new HashSet<Piece.Requirement>();
        private static Recipe _majRecipe;
        private static bool? _majCraftOrig;
        private static Piece.Requirement[] _majApplied;
        private static string _appliedSig;
        private static float _nextCheck;

        private static string SetName(LineDef l) => "everheim_bfl_" + l.Key;
        private static string SeName(LineDef l) => "SE_Everheim_BFL_" + l.Key;

        /// <summary>100_AutoCaps: この防具の防御は Everheim が名前で決めた（丸めない）。</summary>
        public static bool DecidesArmor(string prefab)
        {
            if (!BlackForestLinesConfig.IsOn()) return false;
            if (prefab == Majestic) return true;
            foreach (LineDef l in Lines) if (l.Armor >= 0f && Array.IndexOf(l.Pieces, prefab) >= 0) return true;
            return false;
        }

        /// <summary>101_SpeedClamp: このセット効果の速さを残すか（駆け抜け）。</summary>
        public static bool AllowsSpeed(string seName) => BlackForestLinesConfig.IsOn() && _decided.Contains(seName);

        /// <summary>魔導士の一式をそろえているか（エイトルの消費）。</summary>
        public static bool HasMageSet(Character c)
        {
            if (c == null || _mageSeHashes.Count == 0 || !BlackForestLinesConfig.IsOn()) return false;
            SEMan m = c.GetSEMan();
            if (m == null) return false;
            foreach (int h in _mageSeHashes) if (m.HaveStatusEffect(h)) return true;
            return false;
        }

        private static string Signature() => BlackForestLinesConfig.IsOn() ? "1|" + ServerConfig.Num(BlackForestLinesConfig.Eitr) : "0";

        private static T MakeSe<T>(string name, string label, string tooltip, Sprite icon) where T : SE_Stats
        {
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
            if (icon != null) se.m_icon = icon;
            return (T)se;
        }

        private static ItemDrop.ItemData.SharedData Shared(ObjectDB db, string prefab)
        {
            GameObject go = db.GetItemPrefab(prefab);
            ItemDrop idp = go != null ? go.GetComponent<ItemDrop>() : null;
            return idp != null ? idp.m_itemData.m_shared : null;
        }

        private static ItemOrig Remember(string prefab, ItemDrop.ItemData.SharedData s)
        {
            if (!_items.TryGetValue(prefab, out ItemOrig o))
                _items[prefab] = o = new ItemOrig { Armor = s.m_armor, PerLevel = s.m_armorPerLevel, SetName = s.m_setName, SetSize = s.m_setSize, SetSe = s.m_setStatusEffect, MaxQuality = s.m_maxQuality };
            return o;
        }

        private static int StripOrphans(ObjectDB db, bool on)
        {
            var moved = new HashSet<string>(StringComparer.Ordinal);
            var origSize = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (LineDef l in Lines)
                foreach (string p in l.Pieces)
                {
                    moved.Add(p);
                    if (_items.TryGetValue(p, out ItemOrig o) && !string.IsNullOrEmpty(o.SetName) && o.SetSize > 0) origSize[o.SetName] = o.SetSize;
                }
            foreach (var kv in _displaced) origSize[kv.Key] = kv.Value;
            if (origSize.Count == 0) return 0;
            var left = new List<(string Prefab, ItemDrop.ItemData.SharedData S, string Set)>();
            var count = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (GameObject go in db.m_items)
            {
                if (go == null || moved.Contains(go.name)) continue;
                ItemDrop idp = go.GetComponent<ItemDrop>();
                ItemDrop.ItemData.SharedData s = idp != null ? idp.m_itemData.m_shared : null;
                if (s == null) continue;
                string set = _items.TryGetValue(go.name, out ItemOrig o) ? o.SetName : s.m_setName;
                if (string.IsNullOrEmpty(set) || !origSize.ContainsKey(set)) continue;
                left.Add((go.name, s, set));
                count[set] = count.TryGetValue(set, out int c) ? c + 1 : 1;
            }
            int n = 0;
            foreach (var x in left)
            {
                if (count[x.Set] >= origSize[x.Set]) continue;
                ItemOrig o = Remember(x.Prefab, x.S);
                if (on) { x.S.m_setName = ""; x.S.m_setSize = 0; x.S.m_setStatusEffect = null; }
                else { x.S.m_setName = o.SetName; x.S.m_setSize = o.SetSize; x.S.m_setStatusEffect = o.SetSe; }
                n++;
            }
            return n;
        }

        internal static void Apply(ObjectDB db, string origin)
        {
            if (db == null || db.m_items == null || db.m_items.Count == 0 || BlackForestLinesConfig.Enabled == null) return;
            bool on = BlackForestLinesConfig.IsOn();
            var done = new List<string>();
            var missing = new List<string>();

            // ① 6系統
            int lineN = 0;
            foreach (LineDef l in Lines)
            {
                ItemDrop.ItemData.SharedData head = Shared(db, l.Pieces[0]);
                Sprite icon = head != null && head.m_icons != null && head.m_icons.Length > 0 ? head.m_icons[0] : null;
                SE_Stats se = null;
                if (on)
                {
                    string tip = l.Tooltip + WeaponArts.Tail(l.Kind);
                    se = l.CombatMul ? MakeSe<SE_EverheimCombatMul>(SeName(l), l.Label, tip, icon)
                       : l.DualDmg ? MakeSe<SE_EverheimDualDamage>(SeName(l), l.Label, tip, icon)
                       : MakeSe<SE_Stats>(SeName(l), l.Label, tip, icon);
                    Clear(se);
                    l.Setup(se);
                    WeaponArts.WriteStats(se, l.Kind);
                    WeaponArts.Register(se.name, l.Kind);
                    if (l.Speed) _decided.Add(se.name);
                    if (db.m_StatusEffects != null && !db.m_StatusEffects.Contains(se)) db.m_StatusEffects.Add(se);
                }
                int n = 0;
                foreach (string p in l.Pieces)
                {
                    ItemDrop.ItemData.SharedData s = Shared(db, p);
                    if (s == null) { missing.Add(p); continue; }
                    ItemOrig o = Remember(p, s);
                    if (on)
                    {
                        if (l.Armor >= 0f) { s.m_armor = l.Armor; s.m_armorPerLevel = l.PerLevel; }
                        // mod が後からセット名を付け直すことがある（蛇の鱗）。上書きする前のセットも「元のセット」として覚える（①b が外套を外すため）
                        if (!string.IsNullOrEmpty(s.m_setName) && s.m_setName != SetName(l) && s.m_setSize > 0) _displaced[s.m_setName] = s.m_setSize;
                        s.m_setName = SetName(l); s.m_setSize = 3; s.m_setStatusEffect = se;
                    }
                    else
                    {
                        s.m_armor = o.Armor; s.m_armorPerLevel = o.PerLevel;
                        s.m_setName = o.SetName; s.m_setSize = o.SetSize; s.m_setStatusEffect = o.SetSe;
                    }
                    n++;
                }
                if (n > 0) lineN++;
            }
            done.Add($"系統 {lineN}/{Lines.Length}");

            // ①b 系統へ移した部位の元のセットに取り残された部位（影の肩掛け・蛇の鱗のマントなど）。
            //     もう揃わないのに説明にセット効果が出るので、揃わなくなったセットだけ外す（切れば元へ戻す）。
            int orphanN = StripOrphans(db, on);
            if (orphanN > 0) done.Add($"揃わなくなったセットを外した {orphanN}");

            // ② 荘厳な兜
            ItemDrop.ItemData.SharedData maj = Shared(db, Majestic);
            if (maj != null)
            {
                ItemOrig o = Remember(Majestic, maj);
                maj.m_armor = on ? MajArmor : o.Armor;
                maj.m_armorPerLevel = on ? MajPerLevel : o.PerLevel;
                maj.m_maxQuality = on ? MajMaxQuality : o.MaxQuality;
                done.Add($"荘厳な兜 {ServerConfig.Num(maj.m_armor)}+{ServerConfig.Num(maj.m_armorPerLevel)}/段・最大品質 {maj.m_maxQuality}");
            }
            else missing.Add(Majestic);
            int added = ApplyMajesticRecipe(db, on, missing);
            if (added >= 0) done.Add($"荘厳な兜の素材 {added}件を足した");

            // ③ 魔導士
            _mageSeHashes.Clear();
            int mageN = 0;
            foreach (GameObject go in db.m_items)
            {
                if (go == null || !go.name.StartsWith(MagePrefix, StringComparison.Ordinal)) continue;
                string band = go.name.Substring(MagePrefix.Length);
                int us = band.IndexOf('_');
                if (us > 0) band = band.Substring(0, us);
                if (!MageBands.TryGetValue(band, out float lv)) continue;
                ItemDrop idp = go.GetComponent<ItemDrop>();
                if (!(idp?.m_itemData?.m_shared?.m_setStatusEffect is SE_Stats ms)) { missing.Add(go.name + " のセット効果"); continue; }
                if (!_mage.TryGetValue(ms, out MageOrig mo))
                    _mage[ms] = mo = new MageOrig { S1 = ms.m_skillLevel, V1 = ms.m_skillLevelModifier, S2 = ms.m_skillLevel2, V2 = ms.m_skillLevelModifier2, Tooltip = ms.m_tooltip, Name = ms.m_name };
                if (on)
                {
                    Skill(ms, Skills.SkillType.ElementalMagic, lv, Skills.SkillType.BloodMagic, lv);
                    ms.m_name = MagicAxes.NameFire;   // 2026-11-22 作者「"〇術"みたいな感じが良い」→ 2026-11-27 4軸の名前（魔術・火力）
                    ms.m_tooltip = FirepowerSet.Tooltip;   // 2026-11-25 止まっている間だけ（FirepowerSet）
                    _mageSeHashes.Add(ms.name.GetStableHashCode());
                }
                else
                {
                    Skill(ms, mo.S1, mo.V1, mo.S2, mo.V2);
                    ms.m_tooltip = mo.Tooltip;
                    ms.m_name = mo.Name;
                }
                mageN++;
            }
            done.Add($"魔導士の一式 {mageN}段階");

            _appliedSig = Signature();
            Plugin.Log.LogInfo(Tag + $"{origin}: on={(on ? 1 : 0)} " + string.Join("／", done.ToArray())
                               + (missing.Count > 0 ? "（見つからない: " + string.Join(",", missing.ToArray()) + "）" : ""));
        }

        /// <summary>荘厳な兜のレシピに Q5〜12 の素材を足す（量は 0 で入れ、GetAmount の後置きで品質ごとに決める）。戻り値は足した数（無ければ −1）。</summary>
        private static int ApplyMajesticRecipe(ObjectDB db, bool on, List<string> missing)
        {
            if (db.m_recipes == null) return -1;
            Recipe r = null;
            foreach (Recipe x in db.m_recipes) if (x != null && x.m_item != null && x.m_item.gameObject.name == Majestic) { r = x; break; }
            if (r == null) { missing.Add(Majestic + " のレシピ"); return -1; }
            _majRecipe = r;
            if (!_majCraftOrig.HasValue) _majCraftOrig = r.m_noCraftOnlyUpgrade;
            r.m_noCraftOnlyUpgrade = on || _majCraftOrig.Value;   // 2026-11-22 作者「荘厳な兜はガチャ石から出るようにしよう。」＝作れず、強化だけ
            var list = new List<Piece.Requirement>();
            if (r.m_resources != null)
                foreach (Piece.Requirement q in r.m_resources)
                    if (q != null && !CustomAmount.ContainsKey(q)) list.Add(q);   // 前に足した物は外してから足し直す
            ZeroFrom5.Clear();
            int added = 0;
            if (on)
            {
                foreach (Piece.Requirement q in list) ZeroFrom5.Add(q);
                foreach (KeyValuePair<string, int[]> kv in MajExtra)
                {
                    GameObject ig = db.GetItemPrefab(kv.Key);
                    ItemDrop res = ig != null ? ig.GetComponent<ItemDrop>() : null;
                    if (res == null) { missing.Add(kv.Key); continue; }
                    Piece.Requirement req = null;
                    foreach (KeyValuePair<Piece.Requirement, int[]> c in CustomAmount) if (c.Key.m_resItem == res) { req = c.Key; break; }
                    if (req == null) { req = new Piece.Requirement { m_resItem = res, m_amount = 0, m_amountPerLevel = 0, m_recover = true }; CustomAmount[req] = kv.Value; }
                    list.Add(req);
                    added++;
                }
            }
            r.m_resources = list.ToArray();
            _majApplied = r.m_resources;
            return added;
        }

        /// <summary>1秒おきに、設定が変わった・他の部品が戻した（防御・レシピ）なら当て直す。</summary>
        internal static void OnUpdate()
        {
            if (Time.time < _nextCheck || _appliedSig == null || ObjectDB.instance == null) return;
            _nextCheck = Time.time + 1f;
            if (Signature() != _appliedSig) { Apply(ObjectDB.instance, "設定の受信"); return; }
            if (!BlackForestLinesConfig.IsOn()) return;
            if (_majRecipe != null && !ReferenceEquals(_majRecipe.m_resources, _majApplied)) { Apply(ObjectDB.instance, "荘厳な兜のレシピが作り直された"); return; }
            foreach (LineDef l in Lines)
            {
                ItemDrop.ItemData.SharedData s = Shared(ObjectDB.instance, l.Pieces[0]);
                if (s != null && ((l.Armor >= 0f && Mathf.Abs(s.m_armor - l.Armor) > 0.01f) || s.m_setName != SetName(l))) { Apply(ObjectDB.instance, "防御かセットが戻された"); return; }
            }
            ItemDrop.ItemData.SharedData m = Shared(ObjectDB.instance, Majestic);
            if (m != null && (Mathf.Abs(m.m_armor - MajArmor) > 0.01f || m.m_maxQuality != MajMaxQuality)) Apply(ObjectDB.instance, "荘厳な兜が戻された");
        }
    }

    [HarmonyPatch(typeof(Piece.Requirement), nameof(Piece.Requirement.GetAmount))]
    public static class BlackForestLines_GetAmount
    {
        private static void Postfix(Piece.Requirement __instance, int qualityLevel, ref int __result)
        {
            if (__instance == null || !BlackForestLinesConfig.IsOn()) return;
            if (BlackForestLines.CustomAmount.TryGetValue(__instance, out int[] a))
                __result = qualityLevel >= 0 && qualityLevel < a.Length ? a[qualityLevel] : 0;
            else if (qualityLevel >= 5 && BlackForestLines.ZeroFrom5.Contains(__instance))
                __result = 0;
        }
    }

    // 魔導士の一式の「エイトルの消費 −20%」（BlackForestLines_Eitr）は 2026-11-25 にやめた。止まっている間だけ下げるのは FirepowerSet_Eitr。

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_BlackForestLines
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { BlackForestLines.Apply(__instance, "ObjectDB の準備"); }
            catch (Exception e) { Plugin.Log.LogWarning(BlackForestLines.Tag + "125_BlackForestLines の適用に失敗した: " + e); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ObjectDB_CopyOtherDB_BlackForestLines
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { BlackForestLines.Apply(__instance, "ObjectDB の写し"); }
            catch (Exception e) { Plugin.Log.LogWarning(BlackForestLines.Tag + "125_BlackForestLines の適用に失敗した: " + e); }
        }
    }

    /// <summary>2つのスキルに同じ与ダメを掛けるセット効果（弓術＝弓とクロスボウ）。SE_Stats は1つにしか掛けないので、2つ目はここで足す。</summary>
    public class SE_EverheimDualDamage : SE_Stats
    {
        public Skills.SkillType m_extraSkill = Skills.SkillType.None;

        public override void ModifyAttack(Skills.SkillType skill, ref HitData hitData)
        {
            base.ModifyAttack(skill, ref hitData);
            if (hitData != null && m_extraSkill != Skills.SkillType.None && skill == m_extraSkill && skill != m_modifyAttackSkill)
                hitData.m_damage.Modify(m_damageModifier);
        }
    }

    /// <summary>
    /// 荘厳な兜をガチャ石から出す（2026-11-22 作者「荘厳な兜はガチャ石から出るようにしよう。対象領域は黒い森・沼・山の未鑑定品から0.3%出るようにしよう。」）。
    /// EpicLoot の鑑定は「表の一覧を混ぜて1つ選び、そこから1品」を引く（EnchantingUIController.LootRollSelectedItems → LootRoller.RollLootNoTableWithSpecifics）ので、
    /// 表の重みでは 0.3% にならない。鑑定で出た1品ごとに 0.3% で荘厳な兜（品質1）へ差し替える。未鑑定品の段階は GetLootTablesForIdentifyStyle の引数から読む。
    /// </summary>
    internal static class MajesticGacha
    {
        internal const float Chance = 0.003f;
        internal static bool Identifying;
        internal static Heightmap.Biome Biome = Heightmap.Biome.None;

        /// <summary>EpicLoot の型を名前で直接引く（AccessTools.TypeByName は全アセンブリを走査し、MonsterLabZ の TypeLoadException の警告を毎回出すので使わない）。</summary>
        internal static Type ElType(string full)
        {
            foreach (System.Reflection.Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                if (a.GetName().Name == "EpicLoot") return a.GetType(full, false);
            return null;
        }

        internal static bool Target(Heightmap.Biome b) => b == Heightmap.Biome.BlackForest || b == Heightmap.Biome.Swamp || b == Heightmap.Biome.Mountain;

        internal static ItemDrop.ItemData MakeHelm()
        {
            GameObject go = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab("trollhelm") : null;
            ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
            if (d == null) return null;
            ItemDrop.ItemData it = d.m_itemData.Clone();
            it.m_dropPrefab = go;
            it.m_quality = 1;
            it.m_stack = 1;
            it.m_durability = it.GetMaxDurability();
            return it;
        }
    }

    [HarmonyPatch]
    public static class MajesticGacha_Identify
    {
        private static bool Prepare() => MajesticGacha.ElType("EpicLoot.CraftingV2.EnchantingUIController") != null;
        private static System.Reflection.MethodBase TargetMethod() => AccessTools.Method(MajesticGacha.ElType("EpicLoot.CraftingV2.EnchantingUIController"), "LootRollSelectedItems");
        private static void Prefix() { MajesticGacha.Identifying = true; MajesticGacha.Biome = Heightmap.Biome.None; }
        private static void Finalizer() { MajesticGacha.Identifying = false; }
    }

    [HarmonyPatch]
    public static class MajesticGacha_Biome
    {
        private static bool Prepare() => MajesticGacha.ElType("EpicLoot.CraftingV2.EnchantingUIController") != null;
        private static System.Reflection.MethodBase TargetMethod() => AccessTools.Method(MajesticGacha.ElType("EpicLoot.CraftingV2.EnchantingUIController"), "GetLootTablesForIdentifyStyle");
        private static void Prefix(Heightmap.Biome biome) { if (MajesticGacha.Identifying) MajesticGacha.Biome = biome; }
    }

    [HarmonyPatch]
    public static class MajesticGacha_Roll
    {
        private static bool Prepare() => MajesticGacha.ElType("EpicLoot.LootRoller") != null;
        private static System.Reflection.MethodBase TargetMethod() => AccessTools.Method(MajesticGacha.ElType("EpicLoot.LootRoller"), "RollLootNoTableWithSpecifics");

        /// <summary>引数を控える（限定の武器を同じ場所・希少度で引き直すため・GachaLimited.RollSet）。</summary>
        private static void Prefix(object[] __args) { LastArgs = __args; }
        internal static object[] LastArgs;

        /// <summary>2026-11-23 から、荘厳な兜だけでなく段階の限定全部を、ガラクタ掘り 0.3%・財宝掘り 10% で差し替える（GachaLimited.cs）。</summary>
        private static void Postfix(List<ItemDrop.ItemData> __result)
        {
            try { GachaLimited.Apply(__result, LastArgs); }
            catch (Exception e) { FirstN.Log("bfl_gacha", 3, BlackForestLines.Tag + "ガチャ石の差し替えで失敗: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_BlackForestLines
    {
        private static void Postfix()
        {
            try { BlackForestLines.OnUpdate(); }
            catch (Exception e) { FirstN.Log("bfl_upd", 3, BlackForestLines.Tag + "当て直しで失敗: " + e.Message); }
        }
    }
}
