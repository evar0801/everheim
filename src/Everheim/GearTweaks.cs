using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 作者の沼まわりの指示（[V-164]）のうち、**数値・レシピ・セット効果・ドロップ・ボスの強さ**をまとめて当てる。
    ///
    /// なぜ cfg ではなくコードか:
    ///   ・武器のダメージ・セット効果の数値・既存ドロップの確率・ボスの HP は、どの mod の cfg にも出ていない
    ///     （docs/research/requests_20260919_gear.md で1件ずつ確認）。
    ///   ・レシピは各 mod の cfg/yml にあるが、第三者 mod の設定を本番に置くのは作者の作業で、
    ///     r2modman の更新で消えうる。**Everheim 1本に入れれば全員に同じものが届く。**
    ///
    /// 🔴 当て方: 「今の値から足し引き」ではなく**決めた値を代入する**（何度当てても同じ結果）。
    ///   他の mod がワールドに入った後でレシピや値を作り直すことがある（Therzie はサーバーの cfg が
    ///   届いたとき、Warfare は「ワールド読み込み時に本家レシピを無効化」）ので、
    ///   ObjectDB/ZNetScene の起動時・スポーン時・インベントリを開いたときに当て直す。
    /// </summary>
    internal static class GearTweaksConfig
    {
        public const string Section = "70_GearTweaks";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> VrykolathasHealthMultiplier;
        public static ConfigEntry<float> VrykolathasDamageMultiplier;
        public static ConfigEntry<float> VrykolathasScytheChance;
        public static ConfigEntry<float> ElderWeaponChance;
        public static ConfigEntry<float> RootCrownDarkSwordBonus;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "[V-164] の数値・レシピ・セット効果・ドロップ・ボスの強さの調整をまとめて当てる。");
            VrykolathasHealthMultiplier = config.Bind(Section, "VrykolathasHealthMultiplier", 100f,
                "沼のミニボス ヴリコラカスの HP 倍率（元の 5,000 に掛ける）。100＝500,000 で、大骨（95_BossHealth の ×108＝540,000）に並ぶが超えない" +
                "（2026-10-30 作者「体力は大骨と並ぶくらいには」・原則「バニラのボスは、その地域のサブボスを上回る」。前は A20 の 1.5）。");
            VrykolathasDamageMultiplier = config.Bind(Section, "VrykolathasDamageMultiplier", 1f,
                "ヴリコラカスが与えるダメージの倍率（2026-10-30 作者「それなら1.0に戻していいよ」で 1。[V-165追記]「平手 斬45 は触らない」と揃う。前は A20 の 1.2）。");
            VrykolathasScytheChance = config.Bind(Section, "VrykolathasScytheChance", 50f,
                "ヴリコラカスが鎌（吸血の鎌／血への渇望）の**どちらか1本**を落とす確率%（A20）。");
            ElderWeaponChance = config.Bind(Section, "ElderWeaponChance", 10f,
                "長老が落とすハートレンダー・頭蓋砕きの確率%（A11。元は各4%）。");
            RootCrownDarkSwordBonus = config.Bind(Section, "RootCrownDarkSwordBonus", 15f,
                "根の王冠を被ってダークソードで攻撃したときのダメージ増加%（A7。当て値）。");

            ServerConfig.Register("gearTweaks", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("vrykHp", () => ServerConfig.Num(VrykolathasHealthMultiplier.Value));
            ServerConfig.Register("vrykDmg", () => ServerConfig.Num(VrykolathasDamageMultiplier.Value));
            ServerConfig.Register("vrykScythe", () => ServerConfig.Num(VrykolathasScytheChance.Value));
            ServerConfig.Register("elderWeapon", () => ServerConfig.Num(ElderWeaponChance.Value));
            ServerConfig.Register("rootCrownDs", () => ServerConfig.Num(RootCrownDarkSwordBonus.Value));
            ServerConfig.Register("armorCapsSig", GearTweaks.ArmorCapsSignature);   // [V-212] 丸めの表の指紋（版違いの検知）
        }

        public static bool On =>
            ServerConfig.GetString("gearTweaks", Enabled != null && Enabled.Value ? "1" : "0") == "1";
    }

    internal static class GearTweaks
    {
        // ---- 名前（prefab）----------------------------------------------------------------
        private const string DarkSword = "BWA_DarkSword";
        private const string RootCrown = "HelmetRootCrown";
        private const string Vrykolathas = "BossVrykolathas_TW";
        private const string ScytheA = "ScytheVampiric_TW";          // 吸血の鎌
        private const string ScytheB = "DualScytheBloodthirst_TW";   // 血への渇望

        /// <summary>セット効果の書き換え（A12・A16・騎士・防具8ライン）。</summary>
        private class SetEffectSpec
        {
            public string Se;
            public Skills.SkillType Skill1;
            public float Skill1Mod;
            public Skills.SkillType Skill2;
            public float Skill2Mod;
            public Skills.SkillType DamageSkill;
            public float DamageMod;
            public Skills.SkillType ExtraDamageSkill;   // SE_Stats は1スキルにしか倍率を掛けないので、2つ目は後置きで足す
            public string Name;                         // null なら名前は変えない
            public string Tooltip;
            // 以下は指定したときだけ書く（null なら触らない）。値は SE_Stats の意味どおり
            // （stamina/stagger/speed は足し算の割合: -0.25 で 25% 減。healthRegen は掛け算の倍率）。
            public float? RunStaminaMod;
            public float? AttackStaminaMod;
            public float? BlockStaminaMod;
            public float? StaggerMod;       // SE_Stats.ModifyStagger: damage += base * m_staggerModifier（負で受けるよろけが減る）
            public float? HealthRegenMult;
            public float? SpeedMod;
            public bool ResetStamina;       // true なら Therzie が段ごとに入れたスタミナ類・よろけ・移動・再生を既定値へ戻してから書く（#26 全段同じ）
            public bool ResetRegen;         // true ならスタミナとエイトルの再生の倍率も 1 へ戻す（southsil のセット効果を武器術へ付け替えるとき・2026-11-23）
            public string Line;             // done に出すライン名（null なら単体）
            public WeaponArts.Kind Kind;    // 武器術の種類（軽装・重装・拳。2026-11-22 作者）。攻撃の速さ・防ぐ力は WeaponArts が当てる
        }

        /// <summary>1ラインの全段に同じ効果を配る。damageMod=1 なら与ダメの補正なし。</summary>
        private static IEnumerable<SetEffectSpec> Line(string line, string[] ses, Skills.SkillType skill, float damageMod,
            string tooltip, float? run = null, float? attack = null, float? block = null, float? stagger = null,
            float? regen = null, float? speed = null, WeaponArts.Kind kind = WeaponArts.Kind.None,
            Skills.SkillType skill2 = Skills.SkillType.None, bool resetRegen = false)
        {
            if (kind == WeaponArts.Kind.Light || kind == WeaponArts.Kind.Fist) attack = WeaponArts.LightAttackStamina;
            if (kind == WeaponArts.Kind.Heavy) stagger = WeaponArts.HeavyStagger;
            tooltip += WeaponArts.Tail(kind);
            foreach (string se in ses)
            {
                yield return new SetEffectSpec
                {
                    Se = se,
                    Skill1 = skill, Skill1Mod = 20f,
                    Skill2 = skill2, Skill2Mod = skill2 != Skills.SkillType.None ? 20f : 0f,
                    DamageSkill = damageMod != 1f ? skill : Skills.SkillType.None, DamageMod = damageMod,
                    ExtraDamageSkill = damageMod != 1f ? skill2 : Skills.SkillType.None,   // 槍術: 槍とポールアームの両方に同じ与ダメ
                    Name = line, Tooltip = tooltip,
                    RunStaminaMod = run, AttackStaminaMod = attack, BlockStaminaMod = block,
                    StaggerMod = stagger, HealthRegenMult = regen, SpeedMod = speed,
                    ResetStamina = true, ResetRegen = resetRegen, Line = line, Kind = kind,
                };
            }
        }

        // 防具8ラインのセット効果（[V-183追記] #25〜#28）。2026-11-22 作者「"〇術"みたいな感じが良い。そしてそれをその後の同じ系統の装備でずっと使い続ける」で名前を武器術にそろえ、
        // 「軽装系は消費スタミナ-20%と攻撃速度を固定で+20%ずつ上昇、それ以外は両手武器のブロック力*1.2倍とよろけ-25%を固定」にした（WeaponArts）。黒い森の段は 125_BlackForestLines が同じ名前で持つ。
        private static readonly SetEffectSpec[] LineEffects = new[]
        {
            Line("短剣術", new[] { "SE_RogueBronze_TW", "SE_RogueIron_TW", "SE_RogueSilver_TW", "SE_RogueBM_TW", "SE_RogueCarapace_TW" },
                Skills.SkillType.Knives, 1.05f, "ナイフのダメージ +5%。", kind: WeaponArts.Kind.Light),
            Line("斧術", new[] { "SE_VigorousBronze_TW", "SE_VigorousIron_TW", "SE_VigorousSilver_TW", "SE_VigorousBM_TW", "SE_VigorousCarapace_TW" },
                Skills.SkillType.Axes, 1.05f, "斧のダメージ +5%。", kind: WeaponArts.Kind.Heavy),
            Line("棍棒術・重装", new[] { "SE_WarriorIron_TW", "SE_WarriorSilver_TW", "SE_WarriorBM_TW", "SE_WarriorCarapace_TW", "SE_WarriorFlametal_TW" },
                Skills.SkillType.Clubs, 1.05f, "棍棒のダメージ +5%。", kind: WeaponArts.Kind.Heavy),
            // 盾術（板金）は 125_BlackForestLines へ移した（"ArmorPlateIronHelmetJD" はセットの名前で、セット効果の実体の名前ではなく、ずっと見つからなかった・2026-11-22）
            Line("拳術", new[] { "SE_FenrirSilver_TW", "SE_FenrirBM_TW", "SE_FenrirCarapace_TW" },
                Skills.SkillType.Unarmed, 1.05f, "素手のダメージ +5%。", kind: WeaponArts.Kind.Fist),
            // ヴィーザルは剣術から外して棍棒術の軽装へ（2026-11-23 作者「ヴィーザル装備全体的に軽装って感じしない！別の構成に持っていこう」
            //   「剣術みたいに棍棒術の軽装枠にして」）。効果は棍棒術・重装と同じ、差は歩く速さ（GearRoutes）
            //   2026-11-25 作者「全セット効果の重装と書かれた方は、攻撃スタミナ減少と攻撃速度をなくし、受けるよろけ −25%・両手武器で防ぐ力 ×1.2に変えておいて。逆に、軽装と書かれた方は攻撃スタミナ減少と攻撃速度で統一してほしい。」＝軽装は WeaponArts の軽装（攻撃のスタミナ −20%・攻撃の速さ +20%）
            Line("棍棒術・軽装", new[] { "SE_Vidar_TW", "SE_VidarBM_TW", "SE_VidarCarapace_TW", "SE_VidarFlametal_TW" },
                Skills.SkillType.Clubs, 1.05f, "棍棒のダメージ +5%。", kind: WeaponArts.Kind.Light),
            // 槍術と長柄術を1本の槍術に（2026-11-22 作者「槍とポールアーム=長柄武器のことでしょ？…融合して空きを埋めていきたい。効果も統一性を持たせよう」、
            //   2026-11-23「ほかの剣術や棍棒術や斧術みたいにセット効果を合わせつつ、槍術は槍と長柄武器がどちらも盛りつつ、槍術の重装と軽装を保留枠や特別枠からとってきてほしい」）。
            //   斧槍兵（Bold）＝重装、散兵（Legion）＝軽装。沼のボーンタイタン・山のドラゴンスレイヤー・平地のシールドメイデンは GearRoutes が同じ実体へ向ける
            Line("槍術・重装", new[] { "SE_BMBold_TW", "SE_CarapaceBold_TW", "SE_FlametalBold_TW" },
                Skills.SkillType.Spears, 1.05f, "槍とポールアームのダメージ +5%。", kind: WeaponArts.Kind.Heavy, skill2: Skills.SkillType.Polearms),
            Line("槍術・軽装", new[] { "SE_LegionCarapace_TW", "SE_LegionFlametal_TW" },
                Skills.SkillType.Spears, 1.05f, "槍とポールアームのダメージ +5%。", kind: WeaponArts.Kind.Light, skill2: Skills.SkillType.Polearms),
            // 剣術・重装（騎士の道。2026-11-23 作者「守りの誓いを剣術・重装に変えよう」「軽装と重装はしっかり移動速度と防御力で差を付けたい」）。
            //   効果は剣術・軽装（蛮族）と同じ。騎士の実体は平地の黒金属の重装騎士・山の軍団兵（GearRoutes）も使う。防御は今の値のまま（2026-11-22 作者「騎士四着、防御力を下げる必要なくなったね」）
            //   2026-11-25 に重装の決まり（受けるよろけ −25%・両手武器で防ぐ力 ×1.2）へ替えた（上の棍棒術・軽装の作者の言葉）
            Line("剣術・重装", new[] { "SetEffect_Knight", "SetEffect_Runic", "SetEffect_Sainthood" },
                Skills.SkillType.Swords, 1.05f, "剣のダメージ +5%。", kind: WeaponArts.Kind.Heavy, resetRegen: true),
            // ヴァルドルの鎧は剣術・軽装（2026-11-23 作者「山のヴァルドルの鎧とか剣術・軽装に持っていけそうじゃない？」）
            Line("剣術・軽装", new[] { "SetEffect_Valdr" },
                Skills.SkillType.Swords, 1.05f, "剣のダメージ +5%。", kind: WeaponArts.Kind.Light, resetRegen: true),
            // 霧の地・灰の地の図のセット効果（2026-12-06 装備DB の F19。図の札が「今 〜（英語のまま）」＝決めたが未実装と書いていた9セット。弓術の2つは下の SetEffects）。
            //   作者（2026-12-06）「私たちが作ったDBを上手く活用してほしい。穴もそれを使用してつぶしていって。」。値と文は同じ系統の既存の行と同じ（推奨で進めた＝作者未決裁）
            Line("剣術・軽装", new[] { "SetEffect_Seekurai" },   // シーカー武者（霧の地）
                Skills.SkillType.Swords, 1.05f, "剣のダメージ +5%。", kind: WeaponArts.Kind.Light, resetRegen: true),
            Line("剣術・重装", new[] { "SetEffect_Demonic" },    // 将軍（灰の地）
                Skills.SkillType.Swords, 1.05f, "剣のダメージ +5%。", kind: WeaponArts.Kind.Heavy, resetRegen: true),
            Line("斧術", new[] { "SetEffect_Odr" },              // オーズの毛皮（灰の地）
                Skills.SkillType.Axes, 1.05f, "斧のダメージ +5%。", kind: WeaponArts.Kind.Heavy),
            Line("短剣術", new[] { "ArmorMistlandsHelmet" },     // 焦熱の鎧（灰の地）。GearDump のセット効果の名前のまま
                Skills.SkillType.Knives, 1.05f, "ナイフのダメージ +5%。", kind: WeaponArts.Kind.Light),
            Line("拳術", new[] { "SetEffect_HeavyFenrir", "SetEffect_DragonLord" },   // 重装狼王（霧の地）・竜王（灰の地）
                Skills.SkillType.Unarmed, 1.05f, "素手のダメージ +5%。", kind: WeaponArts.Kind.Fist),
            Line("盾術", new[] { "SetEffect_BearArmor 2", "SetEffect_Frode", "SetEffect_Onslaught" },   // ヨトゥン骨（霧の地）・テティス・猛襲（灰の地）。黒い森の盾術（125_BlackForestLines）と同じ
                Skills.SkillType.Blocking, 1f, "盾で防ぐときのスタミナ −30%。体力の再生 +10%。", block: -0.30f, regen: 1.10f),
        }.SelectMany(x => x).ToArray();

        /// <summary>猟師の一式の弓術（どの段も同じ値）。SetEffectSpec は class なので1つずつ作る。</summary>
        private static SetEffectSpec Bow(string se) => new SetEffectSpec
        {
            Se = se,
            Skill1 = Skills.SkillType.Bows, Skill1Mod = 20f,
            Skill2 = Skills.SkillType.Crossbows, Skill2Mod = 20f,
            DamageSkill = Skills.SkillType.Bows, DamageMod = 1.10f,
            ExtraDamageSkill = Skills.SkillType.Crossbows,
            Name = "弓術",   // 2026-11-22 作者「"〇術"みたいな感じが良い」。黒い森の黒革の猟師も同じ名前（125_BlackForestLines）
            Tooltip = "弓とクロスボウのダメージ +10%。" + WeaponArts.Tail(WeaponArts.Kind.Light),   // スキル +20 の行はゲームが自動で出す（SE_Stats.GetTooltipString）
            AttackStaminaMod = WeaponArts.LightAttackStamina,
            ResetStamina = true,
            Kind = WeaponArts.Kind.Light,
        };

        private static readonly SetEffectSpec[] SetEffects =
        {
            // A12 腐った革の猟師（Therzie-Armory・元は弓/クロスボウ +4 のみ）
            Bow("SE_Hunter_Iron_TW"),
            // 山の氷霜・平地の焔・霧の地の甲皮の猟師も同じ弓術（2026-11-27 装備DB の F19 で、Iron だけが作り替えられ、残りの3つが Therzie の元の「猟師」のままだったと分かった。
            //   図は3つとも「弓術: 弓・クロスボウ +20・ダメージ +10%・攻撃のスタミナ −20%・攻撃の速さ +20%」。2026-11-22 作者「"〇術"みたいな感じが良い。そしてそれをその後の同じ系統の装備でずっと使い続ける」）
            Bow("SE_Hunter_Silver_TW"),
            Bow("SE_Hunter_BM_TW"),
            Bow("SE_Hunter_Carapace_TW"),
            Bow("Set_Gjall1"),              // グャル狩り（霧の地）2026-12-06 装備DB の F19（図は弓術）
            Bow("SetEffect_RootArmor 2"),   // 竜騎士の黒板金鎧（灰の地）同上
            // A16 学士は 125_BlackForestLines へ移した（2026-11-22 作者「沼以降の魔法系装備も-20%は変動なしでずっと同じ値を付けていく。」。ダメージ +10% は全段そろえるために外した）
            // 騎士（SetEffect_Knight）の「守りの誓い」は 2026-11-23 に剣術・重装へ替えた（上の LineEffects）。
            // スヴェンの鎧（southsil・元は Dragon Queen's Favour＝弓 +15）。2026-11-23 作者「スヴェンの鎧は、単純に蒼天穿ちという弓武器との相性を最高にしたいので、
            //   合計移動速度低下-10%にし、セット効果を天空:弓レベル+30。ダメージ+10%。攻撃のスタミナ −20%。弓とクロスボウを引いている最中、装備の移動速度低下を一時的に無効にする。」
            //   歩く速さ −10% と「引いている間は無効」は GearRoutes。
            new SetEffectSpec
            {
                Se = GearRoutes.SvenSe,
                Skill1 = Skills.SkillType.Bows, Skill1Mod = 30f,
                Skill2 = Skills.SkillType.None, Skill2Mod = 0f,
                DamageSkill = Skills.SkillType.Bows, DamageMod = 1.10f,
                ExtraDamageSkill = Skills.SkillType.None,
                Name = "天空",
                Tooltip = "弓のダメージ +10%。攻撃のスタミナ −20%。弓とクロスボウを引いている間、装備で遅くなる分を無効にする。",
                AttackStaminaMod = -0.20f,
                ResetStamina = true,
                ResetRegen = true,
            },
        };

        // ---- 状態 --------------------------------------------------------------------------
        [NoCarry] private static readonly Dictionary<string, float> OriginalHealth = global::Everheim.Orig.Shared("GearTweaks.OriginalHealth", () => new Dictionary<string, float>());
        private static readonly Dictionary<string, SetEffectSpec> ExtraBySe = new Dictionary<string, SetEffectSpec>();
        private static string _lastSummary;
        /// <summary>ログの一覧を先頭 {n} 件だけにする（長い1行はコンソール出力を壊す・上の summary の注）。</summary>
        private static string Head(List<string> xs, string sep, int n = 12) =>
            xs.Count <= n ? string.Join(sep, xs.ToArray()) : string.Join(sep, xs.GetRange(0, n).ToArray()) + $"{sep}ほか {xs.Count - n} 件";
        /// <summary>当てたレシピの m_resources 配列と m_enabled。他 mod が作り直したら参照が変わる。</summary>
        private static readonly Dictionary<Recipe, KeyValuePair<Piece.Requirement[], bool>> AppliedRecipes =
            new Dictionary<Recipe, KeyValuePair<Piece.Requirement[], bool>>();
        private static ObjectDB _appliedDb;
        private static List<Recipe> _appliedList;
        private static int _appliedCount;

        /// <summary>A9・A14 で素材にした装備の m_shared.m_name（消費順を守る対象）。</summary>
        private static readonly HashSet<string> GearMaterialNames = new HashSet<string>();
        private static readonly string[] GearMaterialPrefabs =
            { "BWA_IronSpikedMace", "HelmetIron", "ArmorIronChest", "ArmorIronLegs" };

        /// <summary>
        /// インベントリを開いたとき、当てたレシピが**作り直されていたら**だけ当て直す（全レシピ走査が重いので・R15）。
        /// 🔴 時間で間引かない: JudesEquipment はサーバー設定を受け取るたびに m_resources を新しい配列で作り直し、
        ///   板金の追加分が消える（3体目のレビュー F5）。配列の参照と m_enabled を見れば安く分かる。
        /// </summary>
        public static void ApplyItemsIfChanged(string origin)
        {
            if (ObjectDB.instance == null)
            {
                return;
            }
            bool changed = _appliedDb != ObjectDB.instance || AppliedRecipes.Count == 0
                || !ReferenceEquals(_appliedList, ObjectDB.instance.m_recipes)
                || (ObjectDB.instance.m_recipes != null && ObjectDB.instance.m_recipes.Count != _appliedCount);
            if (!changed)
            {
                foreach (KeyValuePair<Recipe, KeyValuePair<Piece.Requirement[], bool>> kv in AppliedRecipes)
                {
                    if (kv.Key == null || !ReferenceEquals(kv.Key.m_resources, kv.Value.Key)
                        || kv.Key.m_enabled != kv.Value.Value)
                    {
                        changed = true;
                        break;
                    }
                }
            }
            if (changed)
            {
                ApplyItems(origin);
            }
        }

        // [V-179] 防具の防御の上限（setName の先頭 $ を除いた名前 → 1部位の最大強化時の防御）。値は tools/gear_classify.py の cap_of()。
        //   灰の地の5件とショーサムの6セットは 2026-10-29 に入れた（灰の地は gear_classify.py の cap_of()、ショーサムは [V-277] の推奨値）。
        //   ルーン騎士（Runic 40）・ドルイド（Druidic 36）は重い鎧として扱う（霧の地の重い鎧の上限 44 の内側なので丸めない）。
        //   🔴 魔道士の2セットには額冠8種（HelmetCircletBronze_*／HelmetCircletIron_*）が同じセット名で入っていて、一緒に丸まる。
        //   これは決めたうえでのこと（[V-200] #8「A: 魔道士のフードと一緒に丸める」）。外したくなったら setName ではなく prefab で除外する。
        /// <summary>丸めるときの強化1段の伸びの上限（バニラの防具の伸び）。</summary>
        internal const float ArmorCapMaxPerLevel = 2f;

        internal static readonly Dictionary<string, int> ArmorCaps = new Dictionary<string, int>
        {
            { "set_spellslinger_BF_TW", 8 },     // 黒い森・魔法
            { "set_spellslinger_Swamp_TW", 10 }, // 沼・魔法
            { "fenrir_silver", 16 },             // 山・走行
            { "fenrir_bm", 22 },                 // 平地・走行
            { "fenrir_carapace", 28 },           // ミストランズ・走行
            { "Blademaster", 28 },               // ミストランズ・走行
            { "Moonlight", 28 },                 // ミストランズ・走行
            { "Pureheart", 50 },             // 灰の地・重装（最後の英雄 56→50）
            { "Ragnarok", 50 },              // 灰の地・重装（世界蛇 56→50）
            { "Gift of Thetis", 46 },        // 灰の地・中装（テティス 50→46）
            { "Dragon Lord", 34 },           // 灰の地・走行（竜王 46→34）
            { "Jade Dragon Soul", 34 },      // 灰の地・魔法（翠竜 80→34。まだ普通に作れるのでガチャ石の一段は付けない）
            // ショーサムの神器の防具6セット（[V-277]・docs/design/offtable_gear.md §2-2。段階は全部 極北、数字は推奨）
            { "One True Armour", 53 },       // 皇帝 90→53
            { "Hero of Legend", 50 },        // アルカニウムの聖騎士 80→50（兜 #13 の推奨 46 はセット単位なので 50 にそろえた）
            { "Fimbulvetr", 50 },            // ヴァフスルーズニル 75→50
            { "Oblivion", 50 },              // 業火 75→50
            { "Rainment of the Skitarii", 45 }, // 技術将軍 70→45
            { "Mythical Sage", 40 },         // 野生の賢者 80→40
        };

        // [V-220] エイトル回復（m_eitrRegenModifier）の上限。部位ごとに「その部位のバニラの最大」まで。
        //   バニラの最大: 兜 0.40（コーラーの頭飾り）・胴と脚 0.60（コーラーのローブ／ズボン）・マント 0.20（召喚者のマント）。
        //   マントは「召喚者のマント未満」なので 0.19。武器・盾・その他はバニラに無いのでマントと同じ 0.19。
        //   🔴 全部の品に当てる（バニラの品は元から上限以下なので変わらない）。上限ちょうどのバニラの1件だけ名前で外す。
        private static readonly Dictionary<ItemDrop.ItemData.ItemType, float> EitrCaps = new Dictionary<ItemDrop.ItemData.ItemType, float>
        {
            { ItemDrop.ItemData.ItemType.Helmet, 0.40f },
            { ItemDrop.ItemData.ItemType.Chest, 0.60f },
            { ItemDrop.ItemData.ItemType.Legs, 0.60f },
        };
        private const float EitrCapOther = 0.19f;
        private static readonly HashSet<string> EitrCapExempt = new HashSet<string> { "CapeDeepNorthMage" };

        // [V-220] マント2枚の仮の値（ApplyItemsBody と、版違いの検知の指紋の両方が読む）。
        private const float GreenCapeArmor = 12f, GreenCapeArmorPerLevel = 2f;
        // [V-222] ショーサムの外套（最大品質7）: 4+4/段（最大28）→ 6+2/段（最大18＝バニラの灰のマントの最大と同じ）。
        private const float ShawesomeCapeArmor = 6f, ShawesomeCapeArmorPerLevel = 2f;
        // [V-222] 戦乙女の羽衣: 歩く速さ +12% → 0、エイトル回復 +19% → 0（効果は盾・飛行・復活・風走りへ入れ替える）。
        private const float ValkyrieArmor = 6f, ValkyrieArmorPerLevel = 2f, ValkyrieMove = 0f, ValkyrieEitrRegen = 0f;
        // 戦乙女の羽衣の装備中の効果（InfinityEffect）。元は 体力回復 ×11・スタミナ回復 ×11・走りのスタミナ消費 −100（＝ゼロ）。
        //   [V-220] の仮の値（体力・スタミナ回復 ×2・走りのスタミナ消費 −44%）を、[V-222] で外した（×1・0）。
        //   全スキル +25 を外すのと風走りを足すのは ValkyrieCape.cs が持つ。落下ダメージ無効・落下がゆっくり、は触らない。
        private const float ValkyrieRegen = 1f, ValkyrieRunDrain = 0f;

        /// <summary>丸めた部位の「丸める前」と「丸めた後」（prefab 名 → 値）。</summary>
        internal struct ArmorCapRecord
        {
            public float BeforeArmor, BeforePerLevel, AfterArmor, AfterPerLevel;
        }

        /// <summary>
        /// [V-212] 丸めた部位ごとに、丸める前の値を覚えておく（実際に書き換えたときだけ記録＝2回目以降は上書きしない）。
        ///   ・GearDump は ApplyItems の後に動くので、これが無いと「丸めた後の値」が元の値として表に残る（[V-195] 敵対性評価の中2）。
        ///   ・サーバーが調整を切ったとき、ここから元へ戻す（中3）。
        /// </summary>
        internal static readonly Dictionary<string, ArmorCapRecord> ArmorCapped = new Dictionary<string, ArmorCapRecord>();

        /// <summary>
        /// [V-212] 丸めの表の指紋（サーバーとクライアントで表が同じかを比べる。中4）。
        ///   防御の計算は被弾したプレイヤー自身の端末で走る（Character.RPC_Damage は IsOwner でなければ return し、
        ///   その後で GetBodyArmor → ApplyArmor。refs/post1.0_build25185596 を逆コンパイルして確認）＝サーバーでは直せない。
        ///   string.GetHashCode は実行環境で変わりうるので使わず、FNV-1a 32bit で作る。
        /// </summary>
        internal static string ArmorCapsSignature()
        {
            var keys = new List<string>(ArmorCaps.Keys);
            keys.Sort(StringComparer.Ordinal);
            // 🔴 v2（[V-220]）: エイトル回復の上限とマント2枚の仮の値も入れる。どれも各自の端末で効く値なので、
            //    古い dll の人が元の値のまま遊んでいたら、その人の画面に警告が出る（この検知を持つ [V-212] 入りの dll から）。
            // v3（2026-10-29）: 丸めるときの伸びの上限（2/段）も入れる。式が違う dll とは品質1〜3の防御が食い違うため。
            var sb = new System.Text.StringBuilder("v3|perMax=").Append(SigNum(ArmorCapMaxPerLevel));
            foreach (string k in keys) sb.Append('|').Append(k).Append('=').Append(ArmorCaps[k]);
            var eitr = new List<string>();
            foreach (KeyValuePair<ItemDrop.ItemData.ItemType, float> kv in EitrCaps) eitr.Add(kv.Key + "=" + SigNum(kv.Value));
            eitr.Sort(StringComparer.Ordinal);
            sb.Append("|eitr:").Append(string.Join(",", eitr.ToArray())).Append(",other=").Append(SigNum(EitrCapOther));
            sb.Append("|capes:").Append(SigNum(GreenCapeArmor)).Append('+').Append(SigNum(GreenCapeArmorPerLevel))
              .Append(',').Append(SigNum(ValkyrieArmor)).Append('+').Append(SigNum(ValkyrieArmorPerLevel))
              .Append(",mv").Append(SigNum(ValkyrieMove))
              .Append(",rg").Append(SigNum(ValkyrieRegen)).Append(",rd").Append(SigNum(ValkyrieRunDrain));
            // [V-222] ショーサムの外套の防御と、翠竜のケープ・不死鳥の炎羽の元の効果を外したこと（capefx）も入れる。
            sb.Append(",sh").Append(SigNum(ShawesomeCapeArmor)).Append('+').Append(SigNum(ShawesomeCapeArmorPerLevel))
              .Append(",capefx1").Append(",er").Append(SigNum(ValkyrieEitrRegen));
            uint h = 2166136261;
            foreach (byte b in System.Text.Encoding.UTF8.GetBytes(sb.ToString()))
            {
                h ^= b;
                h *= 16777619;
            }
            return h.ToString("x8");
        }

        private static string SigNum(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

        private static bool _capsMismatchShown;

        /// <summary>
        /// [V-212] サーバーが配った丸めの表の指紋と手元を比べ、違えばログと画面の中央に1回だけ出す。
        ///   Everheim の入っていないサーバー・シングルプレイ（サーバー値なし）では何もしない。
        ///   🔴 検知できるのはこの仕組みを持つ dll どうしだけ。これより古い dll のクライアントは自分では気づけない。
        /// </summary>
        public static void CheckArmorCapsVersion()
        {
            if (!ServerConfig.HasServerValues || !GearTweaksConfig.On) return;
            string mine = ArmorCapsSignature();
            string server = ServerConfig.GetString("armorCapsSig", "");
            if (server == mine) return;
            string why = server.Length == 0 ? "サーバーの Everheim が丸めの表を配っていない（サーバーの dll が古い）" : "サーバーと手元で丸めの表が違う";
            Plugin.Log.LogWarning($"[Everheim/防御の丸め] {why}（手元 {mine}・サーバー {(server.Length == 0 ? "なし" : server)}）。防御・エイトル回復・マントの値は各自の端末で計算されるので、版を揃えるまで人によって性能が違う");
            if (!_capsMismatchShown && Player.m_localPlayer != null)
            {
                _capsMismatchShown = true;
                Player.m_localPlayer.Message(MessageHud.MessageType.Center, "Everheim の版がサーバーと違います（装備の調整）");
            }
        }

        // ---- [V-214] 切ったら戻す（当てる前の値を覚えておく）----------------------------------
        //   クライアントは起動時（ObjectDB.Awake）に手元の設定で当てる。サーバーの gearTweaks=0 が届くのはその後なので、
        //   戻さないと「切り忘れた人だけ性能が違う」状態になる（[V-212] 中3 の「ついでに直したい」）。
        //   🔴 当てる直前に**全部の品・レシピ**と、書き換えるセット効果の値を覚え、当てた後の値も覚える。
        //     表（ApplyItems の中身・WeaponLines の表）に何を足しても戻す側を直さずに済むよう、対象を名前で列挙しない。
        //     当てても値が変わらなかったものは記録から捨てる。
        //   🔴 戻すのは「当てた後の値のまま残っているもの」だけ。他の mod が後から作り直した・書き換えたものは触らない
        //     （[V-212] の丸めと同じ流儀）。当て直すときに他の mod が変えていたら、その値を新しい「当てる前」にする。

        /// <summary>品の、GearTweaks と WeaponLines が書き換える欄。</summary>
        private sealed class ItemState
        {
            public HitData.DamageTypes Damages, DamagesPerLevel;
            public float Armor, ArmorPerLevel, BlockPower, BlockPowerPerLevel, Deflection, DeflectionPerLevel, TimedBlock;
            public float Movement, EitrRegen;   // [V-220] マントの歩く速さ・エイトル回復の丸め
            public string SetName;
            public int SetSize, MaxQuality;
            public StatusEffect SetEffect, EquipEffect;   // EquipEffect: スヴェンの兜の装備効果を外す（2026-11-23 GearRoutes）

            public static ItemState Of(ItemDrop.ItemData.SharedData s) => new ItemState
            {
                Damages = s.m_damages, DamagesPerLevel = s.m_damagesPerLevel,
                Armor = s.m_armor, ArmorPerLevel = s.m_armorPerLevel,
                BlockPower = s.m_blockPower, BlockPowerPerLevel = s.m_blockPowerPerLevel,
                Deflection = s.m_deflectionForce, DeflectionPerLevel = s.m_deflectionForcePerLevel,
                TimedBlock = s.m_timedBlockBonus,
                Movement = s.m_movementModifier, EitrRegen = s.m_eitrRegenModifier,
                SetName = s.m_setName, SetSize = s.m_setSize, SetEffect = s.m_setStatusEffect, EquipEffect = s.m_equipStatusEffect,
                MaxQuality = s.m_maxQuality,
            };

            public bool Same(ItemState o) =>
                Damages.Equals(o.Damages) && DamagesPerLevel.Equals(o.DamagesPerLevel)
                && Armor == o.Armor && ArmorPerLevel == o.ArmorPerLevel
                && BlockPower == o.BlockPower && BlockPowerPerLevel == o.BlockPowerPerLevel
                && Deflection == o.Deflection && DeflectionPerLevel == o.DeflectionPerLevel
                && TimedBlock == o.TimedBlock && Movement == o.Movement && EitrRegen == o.EitrRegen
                && SetName == o.SetName && SetSize == o.SetSize
                && ReferenceEquals(SetEffect, o.SetEffect) && ReferenceEquals(EquipEffect, o.EquipEffect) && MaxQuality == o.MaxQuality;

            public void To(ItemDrop.ItemData.SharedData s)
            {
                s.m_damages = Damages; s.m_damagesPerLevel = DamagesPerLevel;
                s.m_armor = Armor; s.m_armorPerLevel = ArmorPerLevel;
                s.m_blockPower = BlockPower; s.m_blockPowerPerLevel = BlockPowerPerLevel;
                s.m_deflectionForce = Deflection; s.m_deflectionForcePerLevel = DeflectionPerLevel;
                s.m_timedBlockBonus = TimedBlock;
                s.m_movementModifier = Movement; s.m_eitrRegenModifier = EitrRegen;
                s.m_setName = SetName; s.m_setSize = SetSize; s.m_setStatusEffect = SetEffect; s.m_equipStatusEffect = EquipEffect;
                s.m_maxQuality = MaxQuality;
            }
        }

        /// <summary>
        /// レシピの、GearTweaks と WeaponLines が書き換える欄。
        ///   🔴 素材（Piece.Requirement）は**配列を作り直す**場合と**中身をその場で書き換える**場合の両方がある
        ///   （EnsureRequirement・ReplaceRequirement・WeaponLines.ApplyReqs）。配列の参照と、各素材の中身の両方を覚える。
        /// </summary>
        private sealed class RecipeState
        {
            public Piece.Requirement[] Resources;
            public ItemDrop[] ResItem;
            public int[] Amount, PerLevel;
            public bool Enabled, NoCraft;
            public CraftingStation Station;
            public int MinLevel;

            public static RecipeState Of(Recipe r)
            {
                Piece.Requirement[] res = r.m_resources;
                int n = res != null ? res.Length : 0;
                var st = new RecipeState
                {
                    Resources = res, ResItem = new ItemDrop[n], Amount = new int[n], PerLevel = new int[n],
                    Enabled = r.m_enabled, NoCraft = r.m_noCraftOnlyUpgrade,
                    Station = r.m_craftingStation, MinLevel = r.m_minStationLevel,
                };
                for (int i = 0; i < n; i++)
                {
                    if (res[i] == null) continue;
                    st.ResItem[i] = res[i].m_resItem;
                    st.Amount[i] = res[i].m_amount;
                    st.PerLevel[i] = res[i].m_amountPerLevel;
                }
                return st;
            }

            public bool Same(RecipeState o)
            {
                if (!ReferenceEquals(Resources, o.Resources) || Enabled != o.Enabled || NoCraft != o.NoCraft
                    || !ReferenceEquals(Station, o.Station) || MinLevel != o.MinLevel) return false;
                for (int i = 0; i < ResItem.Length; i++)
                {
                    if (!ReferenceEquals(ResItem[i], o.ResItem[i]) || Amount[i] != o.Amount[i] || PerLevel[i] != o.PerLevel[i]) return false;
                }
                return true;
            }

            public void To(Recipe r)
            {
                for (int i = 0; i < ResItem.Length; i++)
                {
                    if (Resources[i] == null) continue;
                    Resources[i].m_resItem = ResItem[i];
                    Resources[i].m_amount = Amount[i];
                    Resources[i].m_amountPerLevel = PerLevel[i];
                }
                r.m_resources = Resources;
                r.m_enabled = Enabled;
                r.m_noCraftOnlyUpgrade = NoCraft;
                r.m_craftingStation = Station;
                r.m_minStationLevel = MinLevel;
            }
        }

        /// <summary>セット効果の、ApplySetEffects が書き換える欄。</summary>
        private sealed class SeState
        {
            public Skills.SkillType Skill1, Skill2, DamageSkill;
            public float Skill1Mod, Skill2Mod, DamageMod, Run, RunDrain, Sneak, Attack, Block, Stagger, Speed, Regen, StaminaRegen;
            public string Name, Tooltip;
            public HitData.DamageTypes Pct;   // 全部の与ダメの % 上乗せ（元の mod が持っていることがある・2026-11-22 黒鉄の狩人の +1%）

            public static SeState Of(SE_Stats s) => new SeState
            {
                Skill1 = s.m_skillLevel, Skill1Mod = s.m_skillLevelModifier,
                Skill2 = s.m_skillLevel2, Skill2Mod = s.m_skillLevelModifier2,
                DamageSkill = s.m_modifyAttackSkill, DamageMod = s.m_damageModifier,
                Name = s.m_name, Tooltip = s.m_tooltip,
                Run = s.m_runStaminaUseModifier, RunDrain = s.m_runStaminaDrainModifier,
                Sneak = s.m_sneakStaminaUseModifier, Attack = s.m_attackStaminaUseModifier,
                Block = s.m_blockStaminaUseModifier, Stagger = s.m_staggerModifier,
                Speed = s.m_speedModifier, Regen = s.m_healthRegenMultiplier, StaminaRegen = s.m_staminaRegenMultiplier,
                Pct = s.m_percentigeDamageModifiers,
            };

            private static bool SameDt(HitData.DamageTypes a, HitData.DamageTypes b) =>
                a.m_damage == b.m_damage && a.m_blunt == b.m_blunt && a.m_slash == b.m_slash && a.m_pierce == b.m_pierce && a.m_chop == b.m_chop
                && a.m_pickaxe == b.m_pickaxe && a.m_fire == b.m_fire && a.m_frost == b.m_frost && a.m_lightning == b.m_lightning
                && a.m_poison == b.m_poison && a.m_spirit == b.m_spirit;

            public bool Same(SeState o) =>
                Skill1 == o.Skill1 && Skill1Mod == o.Skill1Mod && Skill2 == o.Skill2 && Skill2Mod == o.Skill2Mod
                && DamageSkill == o.DamageSkill && DamageMod == o.DamageMod && Name == o.Name && Tooltip == o.Tooltip
                && Run == o.Run && RunDrain == o.RunDrain && Sneak == o.Sneak && Attack == o.Attack
                && Block == o.Block && Stagger == o.Stagger && Speed == o.Speed && Regen == o.Regen
                && StaminaRegen == o.StaminaRegen && SameDt(Pct, o.Pct);

            public void To(SE_Stats s)
            {
                s.m_skillLevel = Skill1; s.m_skillLevelModifier = Skill1Mod;
                s.m_skillLevel2 = Skill2; s.m_skillLevelModifier2 = Skill2Mod;
                s.m_modifyAttackSkill = DamageSkill; s.m_damageModifier = DamageMod;
                s.m_name = Name; s.m_tooltip = Tooltip;
                s.m_runStaminaUseModifier = Run; s.m_runStaminaDrainModifier = RunDrain;
                s.m_sneakStaminaUseModifier = Sneak; s.m_attackStaminaUseModifier = Attack;
                s.m_blockStaminaUseModifier = Block; s.m_staggerModifier = Stagger;
                s.m_speedModifier = Speed; s.m_healthRegenMultiplier = Regen; s.m_staminaRegenMultiplier = StaminaRegen;
                s.m_percentigeDamageModifiers = Pct;
            }
        }

        /// <summary>当てる前（Before）と当てた後（After）。After が無いのは「当てている途中で例外が出た」。</summary>
        private sealed class Snap<T> where T : class
        {
            public T Before, After;
        }

        private static readonly Dictionary<ItemDrop.ItemData.SharedData, Snap<ItemState>> ItemSnaps =
            new Dictionary<ItemDrop.ItemData.SharedData, Snap<ItemState>>();
        private static readonly Dictionary<Recipe, Snap<RecipeState>> RecipeSnaps = new Dictionary<Recipe, Snap<RecipeState>>();
        private static readonly Dictionary<SE_Stats, Snap<SeState>> SeSnaps = new Dictionary<SE_Stats, Snap<SeState>>();

        /// <summary>
        /// 当てる前: 記録が無い・他の mod が当てた後の値を変えていたら、今の値を「当てる前」として覚える。
        ///   当てた後の値のまま（＝前回当てたのが残っている）なら、最初の「当てる前」を残す。
        ///   After が無い（前回は途中で例外）なら、今の値は当てかけなので「当てる前」を上書きしない。
        /// </summary>
        private static void Remember<TKey, T>(Dictionary<TKey, Snap<T>> snaps, TKey key, T now, Func<T, T, bool> same)
            where T : class
        {
            if (snaps.TryGetValue(key, out Snap<T> s) && (s.After == null || same(now, s.After))) return;
            snaps[key] = new Snap<T> { Before = now };
        }

        /// <summary>当てた後: After を覚え、当てても変わらなかったものは捨てる。</summary>
        private static void Settle<TKey, T>(Dictionary<TKey, Snap<T>> snaps, Func<TKey, T> read, Func<T, T, bool> same)
            where T : class
        {
            var drop = new List<TKey>();
            foreach (KeyValuePair<TKey, Snap<T>> kv in snaps)
            {
                kv.Value.After = read(kv.Key);
                if (same(kv.Value.Before, kv.Value.After)) drop.Add(kv.Key);
            }
            foreach (TKey k in drop) snaps.Remove(k);
        }

        /// <summary>[V-313追記3] Everheim が値を決めた状態異常の名前（SpeedClamp の状態異常の出口が「許す側」に入れる）。</summary>
        internal static HashSet<string> DecidedStatusEffectNames()
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (SE_Stats s in TweakedStatusEffects()) if (s != null) names.Add(s.name);
            return names;
        }

        private static IEnumerable<SE_Stats> TweakedStatusEffects()
        {
            foreach (SetEffectSpec spec in SetEffects.Concat(LineEffects))
            {
                if (FindStatusEffect(spec.Se) is SE_Stats s) yield return s;
            }
            if (ValkyrieEffect() is SE_Stats v) yield return v;
        }

        /// <summary>戦乙女の羽衣の装備中の効果（InfinityEffect）。ObjectDB の効果の一覧には無く、品が直接持っている。</summary>
        private static SE_Stats ValkyrieEffect()
        {
            GameObject go = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab("jmcgoddess") : null;
            ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
            if (drop == null || drop.m_itemData == null || drop.m_itemData.m_shared == null) return null;
            return drop.m_itemData.m_shared.m_equipStatusEffect as SE_Stats;
        }

        private static void RememberBeforeApply()
        {
            foreach (GameObject go in ObjectDB.instance.m_items)
            {
                ItemDrop idp = go != null ? go.GetComponent<ItemDrop>() : null;
                if (idp == null || idp.m_itemData?.m_shared == null) continue;
                Remember(ItemSnaps, idp.m_itemData.m_shared, ItemState.Of(idp.m_itemData.m_shared), (a, b) => a.Same(b));
            }
            if (ObjectDB.instance.m_recipes != null)
            {
                foreach (Recipe r in ObjectDB.instance.m_recipes)
                {
                    if (r != null) Remember(RecipeSnaps, r, RecipeState.Of(r), (a, b) => a.Same(b));
                }
            }
            foreach (SE_Stats s in TweakedStatusEffects())
            {
                Remember(SeSnaps, s, SeState.Of(s), (a, b) => a.Same(b));
            }
        }

        private static void SettleAfterApply()
        {
            Settle(ItemSnaps, ItemState.Of, (a, b) => a.Same(b));
            Settle(RecipeSnaps, RecipeState.Of, (a, b) => a.Same(b));
            Settle(SeSnaps, SeState.Of, (a, b) => a.Same(b));
        }

        /// <summary>
        /// [V-220] Everheim が当てる前の値（当てて変わった品だけ true）。GearDump が「当てる前」の列に出す。
        ///   エイトル回復・歩く速さは丸めた後の値しか表に残らないと、元の値を表から数え直せなくなる（敵対性評価 7-1）。
        /// </summary>
        /// <summary>
        /// [V-313] 全 mod に適応: GearTweaks が自分で値を決めた欄（防御・ダメージ・受け値）。AutoCaps はここに当たる欄を触らない。
        ///   当てる前と当てた後（GearTweaks 自身の After）を比べる。今の値と比べると、後から AutoCaps が丸めた分まで「決めた」に見える。
        /// </summary>
        internal static void TweakedFields(ItemDrop.ItemData.SharedData s, out bool armor, out bool damage, out bool block)
        {
            armor = damage = block = false;
            if (s == null || !ItemSnaps.TryGetValue(s, out Snap<ItemState> snap) || snap.Before == null || snap.After == null) return;
            ItemState b = snap.Before, a = snap.After;
            armor = b.Armor != a.Armor || b.ArmorPerLevel != a.ArmorPerLevel;
            damage = !b.Damages.Equals(a.Damages) || !b.DamagesPerLevel.Equals(a.DamagesPerLevel);
            block = b.BlockPower != a.BlockPower || b.BlockPowerPerLevel != a.BlockPowerPerLevel;
        }

        internal static bool TryBeforeTweaks(ItemDrop.ItemData.SharedData s,
            out float armor, out float armorPerLevel, out float movement, out float eitrRegen)
        {
            armor = armorPerLevel = movement = eitrRegen = 0f;
            if (s == null || !ItemSnaps.TryGetValue(s, out Snap<ItemState> snap) || snap.Before == null) return false;
            armor = snap.Before.Armor;
            armorPerLevel = snap.Before.ArmorPerLevel;
            movement = snap.Before.Movement;
            eitrRegen = snap.Before.EitrRegen;
            return true;
        }

        private static MethodInfo _updateEquipmentSe;

        /// <summary>
        /// [V-214] サーバーが調整を切ったとき（gearTweaks=0）、当てた調整を全部「当てる前」へ戻す。
        ///   品（武器のダメージ・里織り・bp 一式・WeaponLines の数値・防御の丸め）・レシピ・セット効果。
        ///   ボスの HP（ApplyCreatures）・ドロップ・攻撃速度・根の王冠・2つ目のスキルの与ダメは、元から On を見ているのでここでは触らない。
        ///   🔴 セット効果は、身に着けている間は**複製**が効いている（SEMan.AddStatusEffect が StatusEffect.Clone＝MemberwiseClone で写す）。
        ///     元を戻しても複製は古いままなので、手元のプレイヤーの複製にも同じ値を写し、bp 一式のセットの組み直しは
        ///     Humanoid.UpdateEquipmentStatusEffects（private）に任せる。
        /// </summary>
        private static void RestoreAll(string origin)
        {
            int items = 0, recipes = 0, ses = 0, skipped = 0;
            foreach (KeyValuePair<ItemDrop.ItemData.SharedData, Snap<ItemState>> kv in ItemSnaps)
            {
                if (kv.Value.After != null && ItemState.Of(kv.Key).Same(kv.Value.After)) { kv.Value.Before.To(kv.Key); items++; }
                else skipped++;
            }
            foreach (KeyValuePair<Recipe, Snap<RecipeState>> kv in RecipeSnaps)
            {
                if (kv.Key != null && kv.Value.After != null && RecipeState.Of(kv.Key).Same(kv.Value.After)) { kv.Value.Before.To(kv.Key); recipes++; }
                else skipped++;
            }
            var restoredSe = new Dictionary<string, SE_Stats>();
            foreach (KeyValuePair<SE_Stats, Snap<SeState>> kv in SeSnaps)
            {
                if (kv.Key != null && kv.Value.After != null && SeState.Of(kv.Key).Same(kv.Value.After))
                {
                    kv.Value.Before.To(kv.Key);
                    restoredSe[kv.Key.name] = kv.Key;
                    ses++;
                }
                else skipped++;
            }
            ItemSnaps.Clear();
            RecipeSnaps.Clear();
            SeSnaps.Clear();
            ExtraBySe.Clear();
            AppliedRecipes.Clear();
            _lastSummary = null;

            // 丸めは上の「品」で一緒に戻っている（丸める前＝当てる前）。記録を消すために呼ぶ（GearDump が読む）。
            RestoreArmorCaps(origin);

            int clones = 0;
            Player me = Player.m_localPlayer;
            if (me != null && (ses > 0 || items > 0))
            {
                if (restoredSe.Count > 0 && me.GetSEMan() != null)
                {
                    foreach (StatusEffect active in me.GetSEMan().GetStatusEffects())
                    {
                        if (active is SE_Stats st && restoredSe.TryGetValue(st.name, out SE_Stats asset) && !ReferenceEquals(st, asset))
                        {
                            SeState.Of(asset).To(st);
                            clones++;
                        }
                    }
                }
                try
                {
                    if (_updateEquipmentSe == null) _updateEquipmentSe = AccessTools.Method(typeof(Humanoid), "UpdateEquipmentStatusEffects");
                    _updateEquipmentSe?.Invoke(me, null);
                }
                catch (Exception e) { GearTweaksGuard.Report("RestoreAll.UpdateEquipmentStatusEffects", e); }
            }

            if (items + recipes + ses + skipped > 0)
            {
                Plugin.Log.LogInfo($"[Everheim/{origin}] サーバーが装備調整を切っているので、当てる前へ戻した: 品 {items}・レシピ {recipes}・セット効果 {ses}"
                    + (clones > 0 ? $"（身に着けている効果 {clones}）" : "")
                    + (skipped > 0 ? $"・他の mod が後から変えていたので戻さなかった {skipped}" : ""));
            }
        }

        /// <summary>
        /// [V-212] サーバーが調整を切ったとき（gearTweaks=0）、丸めた部位を元へ戻す。
        ///   丸めた後の値のまま残っている部位だけ戻す（他の mod が後から値を変えていたら触らない）。戻した部位は記録から消す。
        ///   [V-214] 以降は RestoreAll が品ごと先に戻すので、ここは記録を消す役（品の記録から漏れた部位があれば戻す）。
        /// </summary>
        private static void RestoreArmorCaps(string origin)
        {
            if (ArmorCapped.Count == 0 || ObjectDB.instance == null) return;
            int n = 0;
            foreach (KeyValuePair<string, ArmorCapRecord> kv in new List<KeyValuePair<string, ArmorCapRecord>>(ArmorCapped))
            {
                GameObject go = ObjectDB.instance.GetItemPrefab(kv.Key);
                ItemDrop idp = go != null ? go.GetComponent<ItemDrop>() : null;
                if (idp != null)
                {
                    ItemDrop.ItemData.SharedData sd = idp.m_itemData.m_shared;
                    if (sd.m_armor == kv.Value.AfterArmor && sd.m_armorPerLevel == kv.Value.AfterPerLevel)
                    {
                        sd.m_armor = kv.Value.BeforeArmor;
                        sd.m_armorPerLevel = kv.Value.BeforePerLevel;
                        n++;
                    }
                }
                ArmorCapped.Remove(kv.Key);
            }
            if (n > 0) Plugin.Log.LogInfo($"[Everheim/{origin}] サーバーが調整を切っているので、防御の丸めを {n} 部位ぶん元へ戻した");
        }

        public static void ApplyItems(string origin)
        {
            if (!GearTweaksConfig.On)
            {
                RestoreAll(origin);
                return;
            }
            if (ObjectDB.instance == null || ObjectDB.instance.m_items == null
                || ObjectDB.instance.m_items.Count == 0)
            {
                return;
            }

            // [V-214] 当てる前の値を覚える（切ったとき RestoreAll が戻す）。途中で例外が出ても当てた後を必ず覚える。
            RememberBeforeApply();
            try
            {
                ApplyItemsBody(origin);
            }
            finally
            {
                SettleAfterApply();
            }
        }

        private static void ApplyItemsBody(string origin)
        {
            var done = new List<string>();
            var missing = new List<string>();

            // A6 ダークソードを沼の最上位: 斬 75（元のまま）+10/段・炎 32 → ★1 107 / ★4 137（沼の他の★4 は最高 110）。
            //    A7 根の王冠の +15% を掛けて 158＝沼の上限 160 の内側。★4 を 160 に置くと王冠で 184 に抜ける
            //    （敵対レビュー [V-164追記]。当初の斬110 は★1 で 142 になり沼の全武器の★4 を超えていた）。
            if (Shared(DarkSword, missing) is ItemDrop.ItemData.SharedData ds)
            {
                ds.m_damages.m_slash = 75f;
                ds.m_damagesPerLevel.m_slash = 10f;
                done.Add("ダークソード 斬75+10/段");
            }

            // クリスタルの戦斧: 斬90 霊30・+20/+20 → ★4 斬150 霊90（合計240＝山の上限）。
            //    出どころ [V-183追記] #18・spec_mountain_weapon_lines.md:50-51。
            if (Shared("BattleaxeCrystal", missing) is ItemDrop.ItemData.SharedData bc)
            {
                bc.m_damages.m_slash = 90f;
                bc.m_damages.m_spirit = 30f;
                bc.m_damagesPerLevel.m_slash = 20f;
                bc.m_damagesPerLevel.m_spirit = 20f;
                done.Add("クリスタルの戦斧 斬90霊30 +20/+20");
            }

            // A8 ナイフレンチを鉄のナイフに揃える（合計44・+2/段）。種類（打＋刺）は残す。
            //    元の per level が「斬+3」になっていた不整合もここで直す。
            if (Shared("KnifeWrench_TW", missing) is ItemDrop.ItemData.SharedData kw)
            {
                kw.m_damages.m_blunt = 22f;
                kw.m_damages.m_pierce = 22f;
                kw.m_damages.m_slash = 0f;
                kw.m_damagesPerLevel.m_blunt = 1f;
                kw.m_damagesPerLevel.m_pierce = 1f;
                kw.m_damagesPerLevel.m_slash = 0f;
                done.Add("ナイフレンチ 打22刺22");
            }
            if (Shared("KnifeIron_TW", missing) is ItemDrop.ItemData.SharedData ki)
            {
                ki.m_damages.m_slash = 22f;
                ki.m_damages.m_pierce = 22f;
                ki.m_damagesPerLevel.m_slash = 1f;
                ki.m_damagesPerLevel.m_pierce = 1f;
                done.Add("鉄のナイフ 斬22刺22");
            }

            // [V-165追記] 数値の案 ⑤⑥: ボスの鎌（ヴリコラカスの落とし物・ボーンマスのトロフィーで作る）を沼の上限の内側へ。
            //   吸血の鎌 ★1 130（斬65 刺65）+10/段 → ★4 160（上限ちょうど）。血への渇望は 0.9 倍＝★1 117 +9/段 → ★4 144。
            //   元の実測（gear_stats_1.0.md:480, 492）: 吸血 84→108（斬42刺42・+4/+4）、血への渇望 62→77（斬62・+5）。
            //   決裁はあるのにコードに無かった（2026-10-30 沼セッションの敵対レビュー B #2）。根の王冠（A7）はダークソードだけなので掛からない。
            if (Shared("ScytheVampiric_TW", missing) is ItemDrop.ItemData.SharedData scyV)
            {
                scyV.m_damages.m_slash = 65f;
                scyV.m_damages.m_pierce = 65f;
                scyV.m_damagesPerLevel.m_slash = 5f;
                scyV.m_damagesPerLevel.m_pierce = 5f;
                done.Add("吸血の鎌 斬65刺65 +5/+5");
            }
            if (Shared("DualScytheBloodthirst_TW", missing) is ItemDrop.ItemData.SharedData scyB)
            {
                scyB.m_damages.m_slash = 117f;
                scyB.m_damagesPerLevel.m_slash = 9f;
                done.Add("血への渇望 斬117 +9");
            }

            // [V-177追記] 里織り（Halfling・胴 9bchest / 脚 9bGreaves）を **走行クラスの上限 8** へ。
            //   🔴 これは「防御で強い装備」から「移動 +9%・重量0.4・料理/鍛冶 +30 の発明で存在理由を作る装備」
            //   への作り替え（[V-174] 決裁B2・[V-175] §7）。移動修正と重量はここで触らない。
            //   数値は 2/4/6/8 ＝ **草原のバニラ革鎧と同じカーブ**（[V-175] の「Per Level は +2 固定で Q1 を逆算」）。
            //   元は 胴 4+4/段（Q4 16）・脚 5+5/段（Q4 20）＝ 上限に対し +12。
            foreach (string prefab in new[] { "9bchest", "9bGreaves" })
            {
                if (Shared(prefab, missing) is ItemDrop.ItemData.SharedData hf)
                {
                    hf.m_armor = 2f;
                    hf.m_armorPerLevel = 2f;
                    done.Add(prefab + " 防御2+2/段(Q4=8)");
                }
            }

            // [V-183追記] #7 bp 一式（southsil）を平地の重い鎧へ: 防御 32+2/段（Q4=38＝平地の重い鎧の上限）、
            //   3部位そろえて「守りの誓い」（SetEffect_Knight。ObjectDB から名前で引く＝騎士の書き換えと同じ実体）。移動修正は触らない。
            {
                StatusEffect knight = FindStatusEffect("SetEffect_Knight");
                if (knight == null) missing.Add("SetEffect_Knight");
                int bpN = 0;
                foreach (string prefab in new[] { "bphelm", "bpchest", "bplegs" })
                {
                    if (Shared(prefab, missing) is ItemDrop.ItemData.SharedData bp)
                    {
                        bp.m_armor = 32f;
                        bp.m_armorPerLevel = 2f;
                        if (knight != null)
                        {
                            bp.m_setName = "Everheim_BlackmetalHeavyKnight";
                            bp.m_setSize = 3;
                            bp.m_setStatusEffect = knight;
                        }
                        bpN++;
                    }
                }
                if (bpN > 0) done.Add($"黒金属の重装騎士 防御32+2/段{(knight != null ? "・剣術・重装" : "")} {bpN}部位");
            }

            // [V-169] #17・[V-171] スヴェンの兜（sven・southsil）は兜1部位で「Sven's Aim」が付いていた。
            //   胸甲（svenchest）・腰甲（svenlegs）を同じセットに入れ、setSize 1→3＝3部位そろえないと効果が出ないようにする。
            //   セット名と効果は兜のものをそのまま使う（southsil が作った実体）。防御の数字は触らない（[V-181] の 26）。
            if (Shared("sven", missing) is ItemDrop.ItemData.SharedData svenHelm && svenHelm.m_setStatusEffect != null)
            {
                int svN = 0;
                foreach (string prefab in new[] { "sven", "svenchest", "svenlegs" })
                {
                    if (Shared(prefab, missing) is ItemDrop.ItemData.SharedData sv)
                    {
                        sv.m_setName = svenHelm.m_setName;
                        sv.m_setSize = 3;
                        sv.m_setStatusEffect = svenHelm.m_setStatusEffect;
                        svN++;
                    }
                }
                done.Add($"スヴェン 3部位でセット効果（{svenHelm.m_setName}） {svN}部位");
            }

            // [V-179][V-180] 上限を超えている防具は「防御の数字だけ」を上限へ丸める（セット効果・移動・重さ・素材は触らない）。
            //   強化1段の増分（2/段を超えるものは 2 に下げる）を残して armor を下げ、最大強化の防御＝上限にする。何度当てても同じ（上限以下は触らない）。
            {
                int capN = 0;
                foreach (KeyValuePair<string, int> kv in ArmorCaps)
                {
                    int hit = 0;
                    foreach (GameObject go in ObjectDB.instance.m_items)
                    {
                        ItemDrop idp = go != null ? go.GetComponent<ItemDrop>() : null;
                        if (idp == null) continue;
                        ItemDrop.ItemData.SharedData sd = idp.m_itemData.m_shared;
                        if (sd.m_setName == null || sd.m_setName.TrimStart('$') != kv.Key) continue;
                        hit++;
                        int steps = Math.Max(0, sd.m_maxQuality - 1);
                        float max = sd.m_armor + sd.m_armorPerLevel * steps;
                        if (max <= kv.Value) continue;
                        var rec = new ArmorCapRecord { BeforeArmor = sd.m_armor, BeforePerLevel = sd.m_armorPerLevel };
                        // 2026-10-29: 伸びはバニラの 2/段まで（ショーサムや翠竜は 10〜20/段で、元の伸びのまま丸めると品質1が 0〜6 になる）。
                        float per = Math.Min(sd.m_armorPerLevel, ArmorCapMaxPerLevel);
                        float a = kv.Value - per * steps;
                        if (a < 0f)
                        {
                            sd.m_armor = 0f;
                            sd.m_armorPerLevel = steps > 0 ? (float)kv.Value / steps : 0f;
                        }
                        else
                        {
                            sd.m_armor = a;
                            sd.m_armorPerLevel = per;
                        }
                        rec.AfterArmor = sd.m_armor;
                        rec.AfterPerLevel = sd.m_armorPerLevel;
                        ArmorCapped[go.name] = rec;
                        capN++;
                    }
                    if (hit == 0) missing.Add("setName:" + kv.Key);
                }
                if (capN > 0) done.Add($"防御を上限へ丸め {capN}部位");
            }

            // [V-220] マント2枚の仮の値（効果の企画が固まるまで、元の値を本番に出さない）。
            //   比べる相手＝バニラの灰のマント 12+2/段（最大18＝マントの最大）。
            //   翠竜のケープ（最大品質4）: 60+10/段（最大90）→ 12+2/段（最大18）。
            //   戦乙女の羽衣（最大品質7）: 10+10/段（最大70）→ 6+2/段（最大18）、歩く速さ +100% → +12%。
            //   歩く速さの補正は走り・跳び・回避のスタミナ消費も同じ率で減らす（Player.CheckRun ほか）ので、+100% だと3つとも 0 になる。
            //   エイトル回復は下の丸めが当てる。マントは防御の上限の対象外（[V-176追記5]）なので ArmorCaps には入れない。
            if (Shared("shawesomeslayercape", missing) is ItemDrop.ItemData.SharedData gc)
            {
                gc.m_armor = GreenCapeArmor;
                gc.m_armorPerLevel = GreenCapeArmorPerLevel;
                done.Add("翠竜のケープ 防御12+2/段");
                // [V-222] 着けている間の 体力回復×2・スタミナ回復×2・帆走の力 を外す（代わりに盾を持つ＝CapeShield.cs）。
                if (gc.m_equipStatusEffect is SE_Stats gse)
                {
                    gse.m_healthRegenMultiplier = 1f;
                    gse.m_staminaRegenMultiplier = 1f;
                    gse.m_attributes = StatusEffect.StatusAttribute.None;
                    done.Add("翠竜のケープの効果 体力回復×2・スタミナ回復×2・帆走の力を外した");
                }
                else
                {
                    missing.Add("shawesomeslayercape の装備中の効果");
                }
            }
            // [V-222] ショーサムの外套: 防御 4+4/段（最大28）→ 6+2/段（最大18）。飛行は CapeFlight.cs が持つ。
            if (Shared("ShawesomeCape", missing) is ItemDrop.ItemData.SharedData sc)
            {
                sc.m_armor = ShawesomeCapeArmor;
                sc.m_armorPerLevel = ShawesomeCapeArmorPerLevel;
                done.Add("ショーサムの外套 防御6+2/段");
            }
            // [V-222] 不死鳥の炎羽: 着けている間の 体力回復×2・落下ダメージ−60% を外す（代わりに復活を持つ＝CapeRevive.cs）。
            //   弓 +40・元素魔法 +40・寒さへの耐性は残す。防御は触らない。
            if (Shared("FireGodSurturCape", missing) is ItemDrop.ItemData.SharedData fg)
            {
                if (fg.m_equipStatusEffect is SE_Stats fse)
                {
                    fse.m_healthRegenMultiplier = 1f;
                    fse.m_fallDamageModifier = 0f;
                    done.Add("不死鳥の炎羽の効果 体力回復×2・落下ダメージ−60%を外した");
                }
                else
                {
                    missing.Add("FireGodSurturCape の装備中の効果");
                }
            }
            if (Shared("jmcgoddess", missing) is ItemDrop.ItemData.SharedData jg)
            {
                jg.m_armor = ValkyrieArmor;
                jg.m_armorPerLevel = ValkyrieArmorPerLevel;
                jg.m_movementModifier = ValkyrieMove;
                jg.m_eitrRegenModifier = ValkyrieEitrRegen;   // 下の丸めは上限以下を触らないので、0 のまま残る
                done.Add("戦乙女の羽衣 防御6+2/段・歩く速さ0・エイトル回復0");
                // 効果は ObjectDB の一覧に無く、品が直接持っている（GearDump の attachedTo で確認）。
                if (jg.m_equipStatusEffect is SE_Stats inf)
                {
                    inf.m_healthRegenMultiplier = ValkyrieRegen;
                    inf.m_staminaRegenMultiplier = ValkyrieRegen;
                    inf.m_runStaminaDrainModifier = ValkyrieRunDrain;
                    done.Add("戦乙女の羽衣の効果 体力回復×2・スタミナ回復×2・走りのスタミナ−44%を外した");
                }
                else
                {
                    missing.Add("jmcgoddess の装備中の効果");
                }
            }

            // [V-220] エイトル回復を、部位ごとのバニラの最大まで丸める（EitrCaps）。何度当てても同じ（上限以下は触らない）。
            {
                int eitrN = 0;
                float eitrMax = 0f;
                foreach (GameObject go in ObjectDB.instance.m_items)
                {
                    ItemDrop idp = go != null ? go.GetComponent<ItemDrop>() : null;
                    if (idp == null || idp.m_itemData?.m_shared == null || EitrCapExempt.Contains(go.name)) continue;
                    ItemDrop.ItemData.SharedData sd = idp.m_itemData.m_shared;
                    if (!EitrCaps.TryGetValue(sd.m_itemType, out float cap)) cap = EitrCapOther;
                    if (sd.m_eitrRegenModifier <= cap + 0.0001f) continue;
                    if (sd.m_eitrRegenModifier > eitrMax) eitrMax = sd.m_eitrRegenModifier;
                    sd.m_eitrRegenModifier = cap;
                    eitrN++;
                }
                if (eitrN > 0) done.Add($"エイトル回復を丸め {eitrN}件（元の最大 +{eitrMax * 100f:0}%）");
            }

            // 霧の地④ W1: 武器の導線の数値（WeaponLines.cs の表を回す）
            WeaponLines.ApplyItems(done, missing);

            // [V-134][V-137] 攻撃速度の係数（prefab 名で引く）。ここでは「ObjectDB に居るか」を数えて記録するだけ。
            //   速度そのものは Attack.Start の後置きで ZSyncAnimation.SetSpeed に渡す（下の GearTweaks_Attack_*）。
            {
                var bySpeed = new SortedDictionary<float, int>();
                foreach (KeyValuePair<string, float> kv in AttackSpeed)
                {
                    if (ObjectDB.instance.GetItemPrefab(kv.Key) == null)
                    {
                        missing.Add(kv.Key);
                        continue;
                    }
                    bySpeed.TryGetValue(kv.Value, out int n);
                    bySpeed[kv.Value] = n + 1;
                }
                var parts = new List<string>();
                foreach (KeyValuePair<float, int> kv in bySpeed.Reverse())
                {
                    parts.Add($"×{kv.Key:0.00} {kv.Value}本");
                }
                done.Add("攻撃速度 " + string.Join("・", parts.ToArray()));
            }

            GearMaterialNames.Clear();
            foreach (string prefab in GearMaterialPrefabs)
            {
                GameObject go = ObjectDB.instance.GetItemPrefab(prefab);
                ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
                if (drop != null)
                {
                    GearMaterialNames.Add(drop.m_itemData.m_shared.m_name);
                }
            }

            ApplyRecipes(done, missing);
            GearRoutes.ApplyItems(done, missing);   // 装備の道すじ（2026-11-23）: 歩く速さ・軍団兵ほかのセットの付け替え・スヴェンの兜
            ApplySetEffects(done, missing);

            // 🔴 1行を短く保つ（2026-11-27）。この行が約6300バイトになったとき、BepInEx のコンソール出力（ConsoleEncoding.ReadByteBuffer）が
            //    配列の範囲外で落ち、以後は短い行でも落ち続けて複製のサーバーが固まった（6027バイトの版では落ちない）。一覧は先頭だけ出す
            string summary = $"[Everheim/装備調整] {origin}: 当てた {done.Count} 件"
                + (missing.Count > 0 ? $"・見つからない {missing.Count} 件（{Head(missing, ", ")}）" : "")
                + $" — {Head(done, " / ")}";
            if (summary != _lastSummary)
            {
                Plugin.Log.LogInfo(summary);
                _lastSummary = summary;
            }
        }

        private static void ApplyRecipes(List<string> done, List<string> missing)
        {
            List<Recipe> recipes = ObjectDB.instance.m_recipes;
            if (recipes == null)
            {
                return;
            }

            var chitinFixed = new List<string>();
            AppliedRecipes.Clear();
            _appliedDb = ObjectDB.instance;
            _appliedList = recipes;
            _appliedCount = recipes.Count;
            foreach (Recipe r in recipes)
            {
                if (r == null || r.m_item == null)
                {
                    continue;
                }
                string item = r.m_item.gameObject.name;

                switch (item)
                {
                    // A5 鉄の大ハンマーは Warfare 版を作れなくし、バニラ版を作れるようにする（同名衝突の決着）
                    case "SledgeIron_TW":
                        r.m_enabled = false;
                        done.Add("Warfare の鉄の大ハンマーを製作不可");
                        break;
                    case "SledgeIron":
                        r.m_enabled = true;
                        done.Add("バニラの鉄の大ハンマーを製作可");
                        break;
                    // A9 毒のトゲメイスに鉄のトゲメイスを要求
                    case "BWA_PoisonousSpikedMace":
                        if (EnsureRequirement(r, "BWA_IronSpikedMace", 1, 0, missing))
                        {
                            done.Add("毒のトゲメイス←鉄のトゲメイス");
                        }
                        break;
                    // A13 板金のケープのトロフィーを死霊のトロフィーへ（強化も）
                    case "ArmorPlateCape":
                        if (ReplaceRequirement(r, "TrophyBoar", "TrophyWraith", missing))
                        {
                            // 猪の数量（製作3）のままだと★4 までに10個。死霊のトロフィーは夜に5%で、
                            // ヴリコラカスの再召喚（決裁は×1・[V-165追記] #22。決めた当時は×2。2026-10-30 に×3）と奪い合うので製作を1に（★4 までに8個）。
                            foreach (Piece.Requirement q in r.m_resources)
                            {
                                if (q?.m_resItem != null && q.m_resItem.gameObject.name == "TrophyWraith")
                                {
                                    q.m_amount = 1;
                                }
                            }
                            done.Add("板金のケープ←死霊のトロフィー×1");
                        }
                        break;
                    // A14 板金シリーズは対応する部位のバニラ鉄装備を要求
                    case "ArmorPlateIronHelmetJD":
                        if (EnsureRequirement(r, "HelmetIron", 1, 0, missing)) done.Add("板金の兜←鉄の兜");
                        break;
                    case "ArmorPlateIronChestJD":
                        if (EnsureRequirement(r, "ArmorIronChest", 1, 0, missing)) done.Add("板金の胴当て←鉄の胴");
                        break;
                    case "ArmorPlateIronLegsJD":
                        if (EnsureRequirement(r, "ArmorIronLegs", 1, 0, missing)) done.Add("板金の脚当て←鉄の脚");
                        break;
                    // [V-136] クリスタルの戦斧（バニラ）の強化コスト: クリスタル P=100・銀 P=25。
                    //   作成数はバニラのまま（クリスタル10・銀30）。GetAmount の係数は Q2=1・Q3=2・Q4=4 なので
                    //   強化1回の必要数は P/2P/4P＝クリスタル 100/200/400・銀 25/50/100 になる（Q4 だけ4倍）。
                    //   ログにはバニラの GetAmount 自身が返した値を出す（式の読み違いがあればログで分かる）。
                    case "BattleaxeCrystal":
                        if (EnsureRequirement(r, "Crystal", CrystalAxeCrystal, CrystalAxeCrystalPerLevel, missing)
                            & EnsureRequirement(r, "Silver", CrystalAxeSilver, CrystalAxeSilverPerLevel, missing))
                        {
                            done.Add("クリスタルの戦斧 強化 クリスタル " + UpgradeCosts(r, "Crystal")
                                + "・銀 " + UpgradeCosts(r, "Silver"));
                        }
                        break;
                    // 2026-10-30 作者「品質強化コストも大幅に上げよう」: ボスの鎌2本の強化の素材を全部2倍に（作成の数はそのまま）。
                    //   再召喚した個体が落とす鎌を、ボーンマスの前に拾っても強化で追いつけないようにする。
                    case ScytheA:
                    case ScytheB:
                        {
                            var costs = new List<string>();
                            foreach (KeyValuePair<string, int> kv in item == ScytheA ? ScytheAPerLevel : ScytheBPerLevel)
                            {
                                if (SetPerLevel(r, kv.Key, kv.Value, missing)) costs.Add(kv.Key + " " + UpgradeCosts(r, kv.Key));
                            }
                            done.Add((item == ScytheA ? "吸血の鎌" : "血への渇望") + " 強化 " + string.Join("・", costs.ToArray()));
                        }
                        break;
                    // [V-220] 戦乙女の羽衣の素材からアークマゴスの法衣を外す（法衣は別の役割へ作り替えるので保留）
                    case "jmcgoddess":
                        if (RemoveRequirement(r, "DhakharCape")) done.Add("戦乙女の羽衣の素材からアークマゴスの法衣を外した");
                        break;
                    // 2026-12-06 装備DB の F18: スヴェンの鎧は図で山（蒼天穿ちと組む弓の鎧）なのに、胸甲・腰甲に平地の素材が要っていた（兜は山の竜の涙）。
                    //   山の物へ替える。ロックスの皮→狼革は同じ数、亜麻糸 40→赤いジュート 10（+2/段・山の洞窟の布。数は推奨で進めた＝作者未決裁）
                    case "svenchest":
                        if (ReplaceRequirement(r, "LoxPelt", "WolfPelt", missing)) done.Add("スヴェンの胸甲: ロックスの皮→狼革");
                        break;
                    // 2026-12-06 装備DB の F04（前の段の素材だけで作れる）: 同じセットのほかの部位と揃える（推奨で進めた＝作者未決裁）
                    case "bplegs":   // 黒金属の重装騎士の脚当て: 黒金属が作成 0（強化だけ 5）＝山の素材で作れた。胴と同じ 20（+5/段）に
                        if (EnsureRequirement(r, "BlackMetal", 20, 5, missing)) done.Add("黒金属の重装騎士の脚当て: 黒金属 0→20");
                        break;
                    case "ArmorBerserkerChest":   // 熊の模様（2026-12-06 装備DB の F04）: 図は沼なのに黒い森の素材だけ。木の根の鎧と合わせる段なので古い根を足す
                    case "ArmorBerserkerLegs":
                    case "HelmetBerserkerHood":
                        if (EnsureRequirement(r, "Root", 3, 1, missing)) done.Add(r.m_item.name + ": 古い根 3（強化ごと +1）を足した");
                        break;
                    case "BMR_TatteredLegs":   // 根織りのズボン: 草原の素材だけ。兜と同じグレイドワーフの目（骨の欠片と同じ4個）に
                        if (ReplaceRequirement(r, "BoneFragments", "GreydwarfEye", missing)) done.Add("根織りのズボン: 骨の欠片→グレイドワーフの目");
                        break;
                    case "svenlegs":
                        if (RemoveRequirement(r, "LinenThread") && EnsureRequirement(r, "JuteRed", 10, 2, missing))
                            done.Add("スヴェンの腰甲: 亜麻糸 40→赤いジュート 10");
                        break;
                }

                // A10 キチンを使う品は青銅と古代の樹皮を使わない（製作も強化も）
                bool chitin = HasRequirement(r, "Chitin");
                if (chitin && (RemoveRequirement(r, "Bronze") | RemoveRequirement(r, "ElderBark")))
                {
                    chitinFixed.Add(item);
                }

                if (chitin || Array.IndexOf(WatchedRecipes, item) >= 0)
                {
                    AppliedRecipes[r] = new KeyValuePair<Piece.Requirement[], bool>(r.m_resources, r.m_enabled);
                }
            }
            // 霧の地④ W2・W3・W6・W7: 武器の導線のレシピ（WeaponLines.cs の表を回す）。当てたレシピは作り直しの見張りへ。
            foreach (Recipe r in WeaponLines.ApplyRecipes(recipes, done, missing))
            {
                AppliedRecipes[r] = new KeyValuePair<Piece.Requirement[], bool>(r.m_resources, r.m_enabled);
            }
            // 2026-12-06 作業台の段の床（StationFloor.cs・tools/station_floor.tsv）。武器の導線の後に当てる（表で段を決めた品は床の表に載らない）
            foreach (Recipe r in StationFloor.ApplyRecipes(recipes, done, missing))
            {
                AppliedRecipes[r] = new KeyValuePair<Piece.Requirement[], bool>(r.m_resources, r.m_enabled);
            }
            if (chitinFixed.Count > 0)
            {
                // 外した品の名前を残す（実機ログで調査メモの11件＋BWA_Greatsword と照合するため・R18）。
                // 2回目以降は外すものが無いので出ない＝最初の1回だけ。
                done.Add($"キチンの品から青銅・古代の樹皮を外した {chitinFixed.Count} 件（{string.Join(", ", chitinFixed.ToArray())}）");
            }
        }

        private static void ApplySetEffects(List<string> done, List<string> missing)
        {
            var lineCount = new Dictionary<string, int>();
            foreach (SetEffectSpec spec in SetEffects.Concat(LineEffects))
            {
                StatusEffect se = FindStatusEffect(spec.Se);
                if (!(se is SE_Stats stats))
                {
                    missing.Add(spec.Se);
                    continue;
                }
                stats.m_skillLevel = spec.Skill1;
                stats.m_skillLevelModifier = spec.Skill1Mod;
                stats.m_skillLevel2 = spec.Skill2;
                stats.m_skillLevelModifier2 = spec.Skill2Mod;
                stats.m_modifyAttackSkill = spec.DamageSkill;
                stats.m_damageModifier = spec.DamageMod;
                if (spec.Name != null)
                {
                    stats.m_name = spec.Name;
                }
                stats.m_tooltip = spec.Tooltip;
                if (spec.ResetStamina)
                {
                    stats.m_runStaminaUseModifier = 0f;
                    stats.m_runStaminaDrainModifier = 0f;
                    stats.m_sneakStaminaUseModifier = 0f;
                    stats.m_attackStaminaUseModifier = 0f;
                    stats.m_blockStaminaUseModifier = 0f;
                    stats.m_staggerModifier = 0f;
                    stats.m_speedModifier = 0f;
                    stats.m_healthRegenMultiplier = 1f;
                    stats.m_percentigeDamageModifiers = default(HitData.DamageTypes);   // 説明に無い「全部の与ダメ %」を残さない（2026-11-22 測りで黒鉄の狩人に +1% が残っていた）
                }
                if (spec.ResetRegen)
                {
                    stats.m_staminaRegenMultiplier = 1f;
                    stats.m_eitrRegenMultiplier = 1f;
                    stats.m_healthRegenMultiplier = 1f;
                }
                var extra = new List<string>();
                int repointed = Repoint(spec.Se, stats);
                if (repointed > 0) extra.Add($"同名の別の実体を指していた品 {repointed} 件を向け直した");
                if (spec.RunStaminaMod.HasValue) { stats.m_runStaminaUseModifier = spec.RunStaminaMod.Value; extra.Add($"run={spec.RunStaminaMod.Value}"); }
                if (spec.AttackStaminaMod.HasValue) { stats.m_attackStaminaUseModifier = spec.AttackStaminaMod.Value; extra.Add($"attack={spec.AttackStaminaMod.Value}"); }
                if (spec.BlockStaminaMod.HasValue) { stats.m_blockStaminaUseModifier = spec.BlockStaminaMod.Value; extra.Add($"block={spec.BlockStaminaMod.Value}"); }
                if (spec.StaggerMod.HasValue) { stats.m_staggerModifier = spec.StaggerMod.Value; extra.Add($"stagger={spec.StaggerMod.Value}"); }
                if (spec.HealthRegenMult.HasValue) { stats.m_healthRegenMultiplier = spec.HealthRegenMult.Value; extra.Add($"regen={spec.HealthRegenMult.Value}"); }
                if (spec.SpeedMod.HasValue) { stats.m_speedModifier = spec.SpeedMod.Value; extra.Add($"speed={spec.SpeedMod.Value}"); }
                ExtraBySe[stats.name] = spec;
                WeaponArts.Register(stats.name, spec.Kind);
                if (spec.Line != null)
                {
                    lineCount.TryGetValue(spec.Line, out int n);
                    lineCount[spec.Line] = n + 1;
                    continue;
                }
                done.Add(extra.Count > 0 ? $"{spec.Se}({string.Join(" ", extra.ToArray())})" : $"{spec.Se}");
            }
            foreach (KeyValuePair<string, int> kv in lineCount)
            {
                done.Add($"{kv.Key}×{kv.Value}段");
            }
        }

        /// <summary>A20: ボスの HP を prefab に当てる。ドロップは prefab の確率を触らず GenerateDropList の後置きで引き直す。</summary>
        public static void ApplyCreatures(string origin)
        {
            if (ZNetScene.instance == null)
            {
                return;
            }
            // 2026-12-05: 95_BossHealth の MatchTo で骨の塊にそろえているボスには、ここの体力の倍率を掛けない（体力は BossHealth が決める）
            if (BossHealthConfig.Matches(Vrykolathas)) return;
            GameObject vryk = ZNetScene.instance.GetPrefab(Vrykolathas);
            Character c = vryk != null ? vryk.GetComponent<Character>() : null;
            if (c == null)
            {
                Plugin.Log.LogInfo($"[Everheim/装備調整] {origin}: 敵の調整対象が見つからない（{Vrykolathas}）");
                return;
            }
            if (!OriginalHealth.TryGetValue(Vrykolathas, out float baseHp))
            {
                baseHp = c.m_health;
                OriginalHealth[Vrykolathas] = baseHp;
            }
            // 切ったとき（サーバーが gearTweaks=0 を配った等）は元の HP へ戻す（R6）
            float mult = GearTweaksConfig.On
                ? ServerConfig.GetFloat("vrykHp", GearTweaksConfig.VrykolathasHealthMultiplier.Value)
                : 1f;
            float hp = baseHp * mult;
            if (!Mathf.Approximately(c.m_health, hp))
            {
                c.m_health = hp;
                Plugin.Log.LogInfo($"[Everheim/装備調整] {origin}: ヴリコラカス HP {baseHp:0}→{hp:0}");
            }
        }

        // ---- 後置き・前置きから呼ぶ ---------------------------------------------------------

        /// <summary>
        /// A11・A20: ドロップの抽選をここで引き直す。
        ///   🔴 prefab の m_chance を書き換えない。確率 0.3 以下のドロップにはバニラの「疑似乱数」が掛かり
        ///   （初回は指定の半分。残り回数は撃破した人の手元のメモリにしか無い）、長老のように1回ずつしか
        ///   倒さない相手では 10% が実質 5% になる（敵対レビュー R3）。0 にすると 1/0 の整数化に落ちる（R5）。
        ///   ここで真の乱数で引き、切ったとき（Enabled=false）は元の表のまま＝バニラの挙動へ戻る（R6）。
        /// </summary>
        public static void AdjustBossDrops(Character character, List<KeyValuePair<GameObject, int>> result)
        {
            if (!GearTweaksConfig.On || character == null || result == null || ZNetScene.instance == null)
            {
                return;
            }
            // 最初から居るミニボスは BossGate が「トロフィーだけ」に絞っている（[V-165追記] #22・安全版）。
            // こちらは Priority.Last で後に走るので、ここで足すと決裁が破れる。判定は BossGate のものを使う。
            if (character.IsBoss() && MiniBoss.IsPrespawned(character))
            {
                return;
            }
            string prefabName = Utils.GetPrefabName(character.gameObject);
            if (prefabName == Vrykolathas)
            {
                // 表の鎌（各6%）と他の経路で入った鎌を取り除き、「どちらか1本」を1回だけ引く
                result.RemoveAll(kv => kv.Key != null && (kv.Key.name == ScytheA || kv.Key.name == ScytheB));
                float chance = ServerConfig.GetFloat("vrykScythe", GearTweaksConfig.VrykolathasScytheChance.Value);
                if (UnityEngine.Random.Range(0f, 100f) < chance)
                {
                    string pick = UnityEngine.Random.value < 0.5f ? ScytheA : ScytheB;
                    GameObject prefab = ZNetScene.instance.GetPrefab(pick);
                    if (prefab != null)
                    {
                        result.Add(new KeyValuePair<GameObject, int>(prefab, 1));
                        Plugin.Log.LogInfo($"[Everheim/装備調整] ヴリコラカスが {pick} を落とした（{chance:0}%・どちらか1本）");
                    }
                }
            }
            else if (prefabName == "gd_king")
            {
                // 長老のハートレンダー・頭蓋砕き: それぞれ独立に真の乱数で1本（41_Loot のボス3倍は掛けない・R4）
                float chance = ServerConfig.GetFloat("elderWeapon", GearTweaksConfig.ElderWeaponChance.Value);
                result.RemoveAll(kv => kv.Key != null && Array.IndexOf(ElderWeapons, kv.Key.name) >= 0);
                foreach (string w in ElderWeapons)
                {
                    if (UnityEngine.Random.Range(0f, 100f) >= chance) continue;
                    GameObject prefab = ZNetScene.instance.GetPrefab(w);
                    if (prefab != null)
                    {
                        result.Add(new KeyValuePair<GameObject, int>(prefab, 1));
                        Plugin.Log.LogInfo($"[Everheim/装備調整] 長老が {w} を落とした（{chance:0}%）");
                    }
                }
            }
        }

        private static readonly string[] ElderWeapons = { "WarpikeElder_TW", "BattlehammerElder_TW" };

        /// <summary>ApplyRecipes が switch で触るレシピ（作り直しの見張り対象）。</summary>
        private static readonly string[] WatchedRecipes = new[]
        {
            "SledgeIron_TW", "SledgeIron", "BWA_PoisonousSpikedMace", "ArmorPlateCape",
            "ArmorPlateIronHelmetJD", "ArmorPlateIronChestJD", "ArmorPlateIronLegsJD",
            "BattleaxeCrystal", "jmcgoddess", ScytheA, ScytheB,
            "svenchest", "svenlegs", "bplegs", "BMR_TatteredLegs", "ArmorBerserkerChest", "ArmorBerserkerLegs", "HelmetBerserkerHood",   // 2026-12-06 装備DB の F18・F04
        }.Concat(WeaponLines.RecipePrefabs).Concat(StationFloor.RecipePrefabs).ToArray();   // 霧の地④ 武器の導線（WeaponLines.cs の表でレシピを触る品）

        // ---- [V-136] クリスタルの戦斧の強化コスト（spec_mountain_weapon_lines.md §0 §1）----------
        private const int CrystalAxeCrystal = 10;           // 作成（バニラのまま）
        private const int CrystalAxeCrystalPerLevel = 100;  // P → 100/200/400
        private const int CrystalAxeSilver = 30;            // 作成（バニラのまま）
        private const int CrystalAxeSilverPerLevel = 25;    // P → 25/50/100

        // ---- 2026-10-30 ボスの鎌の強化コスト（Monstrum の元の P の2倍。GetAmount の係数で ★2/★3/★4 は P/2P/4P）----
        private static readonly KeyValuePair<string, int>[] ScytheAPerLevel =
        {
            new KeyValuePair<string, int>("Iron", 40),           // 元 20 → 40/80/160
            new KeyValuePair<string, int>("WitheredBone", 18),   // 元 9
            new KeyValuePair<string, int>("Bloodbag", 16),       // 元 8
            new KeyValuePair<string, int>("TrophyBonemass", 2),  // 元 1 → 2/4/8（★4 までに 14。ボスは 41_Loot で3個落とす）
        };
        private static readonly KeyValuePair<string, int>[] ScytheBPerLevel =
        {
            new KeyValuePair<string, int>("Iron", 40),           // 元 20
            new KeyValuePair<string, int>("RottenPelt_TW", 20),  // 元 10
            new KeyValuePair<string, int>("Bloodbag", 20),       // 元 10
            new KeyValuePair<string, int>("TrophyBonemass", 2),  // 元 1
        };

        /// <summary>強化1段あたりの数（m_amountPerLevel）だけを書く。作成の数は触らず、レシピに無い素材は足さない。</summary>
        private static bool SetPerLevel(Recipe r, string item, int perLevel, List<string> missing)
        {
            if (r.m_resources != null)
            {
                foreach (Piece.Requirement q in r.m_resources)
                {
                    if (q?.m_resItem != null && q.m_resItem.gameObject.name == item)
                    {
                        q.m_amountPerLevel = perLevel;
                        return true;
                    }
                }
            }
            missing.Add(r.m_item.gameObject.name + ":" + item);
            return false;
        }

        /// <summary>Q2〜Q4 の強化1回ぶんの必要数を、バニラの GetAmount で出す（"100/200/400" の形）。</summary>
        private static string UpgradeCosts(Recipe r, string item)
        {
            foreach (Piece.Requirement q in r.m_resources)
            {
                if (q?.m_resItem != null && q.m_resItem.gameObject.name == item)
                {
                    return $"{q.GetAmount(2)}/{q.GetAmount(3)}/{q.GetAmount(4)}";
                }
            }
            return "?";
        }

        // ---- [V-134][V-137] 攻撃速度（spec_buster_swords.md §2・spec_mountain_weapon_lines.md §2）----
        //   🔴 バニラにアイテム単位の攻撃速度は無い。Animator 全体の速度（ZSyncAnimation.SetSpeed）を
        //   攻撃中だけ変える。係数は装備中の prefab 名で引くので、同じアニメを共有していても干渉しない。
        //   戻しはバニラ自身が持っている: CharacterAnimEvent.CustomFixedUpdate が「攻撃中でなく動ける」ときに
        //   毎フレーム speed=1 に戻す（持ち替え・死亡・ログアウトもこれで戻る）。Stop/Abort でも明示的に戻す。
        //   他プレイヤーへは ZSyncAnimation.SyncParameters が m_animator.speed を ZDO で配る（逆コンパイルで確認）。
        /// <summary>攻撃中のアニメの速さ。溜めの無い魔法の武器は「武器の係数 × 詠唱速度の合計」（MagicTuning.RapidSpeed。溜めの魔法は秒数に効くので掛けない）、ほかは「武器の係数 × 軽装の +20%」。</summary>
        internal static float SpeedOf(Character c, ItemDrop.ItemData w) => AttackSpeedFactor(w) * (MagicTuning.IsMagic(w) ? MagicTuning.RapidSpeed(c, w) : WeaponArts.AttackSpeed(c));

        internal static readonly Dictionary<string, float> AttackSpeed = new Dictionary<string, float>
        {
            // バスタードソード系 ×1.30（[V-137]・7本）
            { "BastardFlint_TW", 1.30f }, { "BastardBone_TW", 1.30f }, { "BastardChitin_TW", 1.30f },
            { "BastardSilver_TW", 1.30f }, { "BastardBlackmetal_TW", 1.30f }, { "BastardDvergr_TW", 1.30f },
            { "BastardFlametal_TW", 1.30f },
            // クレイモア系 ×1.20（[V-134]・仕様の列挙は9 prefab。「計10本」との差は未検証）
            { "ClaymoreBone_TW", 1.20f }, { "ClaymoreBronze_TW", 1.20f }, { "ClaymoreIron_TW", 1.20f },
            { "ClaymoreChitin_TW", 1.20f }, { "ClaymoreSilver_TW", 1.20f }, { "ClaymoreBlackmetal_TW", 1.20f },
            { "ClaymoreDvergr_TW", 1.20f }, { "BWA_Claymore", 1.20f }, { "rh_sapphire_claymore", 1.20f },
            // バスターソード系 ×0.90（[V-134]・3本）
            { "BWA_ObsidianGreatsword", 0.90f }, { "ObsidianGreatSwordHTD", 0.90f }, { "BWA_DraconicGreatSword", 0.90f },
            // 霧の地④ W5 フルゴール ×1.10（作者指定）・ドヴェルグの戦槌 ×1.10（DECISIONS.md:13961）
            { "rh_brutality", 1.10f }, { "BattlehammerDvergr_TW", 1.10f },
        };

        public static float AttackSpeedFactor(ItemDrop.ItemData weapon)
        {
            if (!GearTweaksConfig.On || weapon?.m_dropPrefab == null)
            {
                return 1f;
            }
            return AttackSpeed.TryGetValue(weapon.m_dropPrefab.name, out float f) ? f : 1f;
        }

        private static MethodInfo _inventoryChanged;
        private static MethodInfo _isMagicItem;
        private static bool _isMagicResolved;

        /// <summary>
        /// A9・A14 の素材になった装備を、**装備していない → 付呪なし → ★の低い**順に消費する（敵対レビュー R1）。
        /// バニラは名前一致で先頭から消すので、着ている★4 の付呪品が消えることがある。
        /// 代わりが無ければ最後は装備中の品も消える（数え方はバニラのままなので、消さないと只で作れてしまう）。
        /// </summary>
        public static bool RemoveGearGently(Inventory inv, List<ItemDrop.ItemData> items, string name, int amount,
            int itemQuality, bool worldLevelBased)
        {
            // 🔴 On を見ない: サーバーが gearTweaks=0 を配ったとき、書き換えたレシピは RestoreAll が戻す（[V-214]）が、
            //   他の mod が作り直していたレシピは戻さないので残りうる。そのとき消費順だけバニラへ戻ると、
            //   装備中の付呪品から消える最悪の組み合わせになる（F6）。バニラのレシピに対しても害は無い（消す順が優しいだけ）。
            if (name == null || !GearMaterialNames.Contains(name) || items == null)
            {
                return true;   // 対象外はバニラへ
            }
            List<ItemDrop.ItemData> cands = items
                .Where(i => i != null && i.m_shared.m_name == name
                    && (itemQuality < 0 || i.m_quality == itemQuality)
                    && (!worldLevelBased || i.m_worldLevel >= Game.m_worldLevel))
                .OrderBy(i => i.m_equipped ? 1 : 0)
                .ThenBy(i => IsMagic(i) ? 1 : 0)
                .ThenBy(i => i.m_quality)
                .ToList();
            // ここから先は書き換えが始まる。🔴 以後の例外で true（バニラ）へ戻すと二重に減る（F1）ので、
            // 書き換えの後は何があっても false を返す。
            Player player = Player.m_localPlayer;
            bool ownInventory = player != null && player.GetInventory() == inv;
            foreach (ItemDrop.ItemData item in cands)
            {
                if (amount <= 0) break;
                int n = Mathf.Min(item.m_stack, amount);
                if (item.m_equipped && ownInventory && n >= item.m_stack)
                {
                    // 装備枠に参照が残る「幽霊」を作らない（バニラも強化時は外してから消す・F4）
                    try { player.UnequipItem(item, false); }
                    catch (Exception e) { GearTweaksGuard.Report("RemoveGearGently.Unequip", e); }
                }
                item.m_stack -= n;
                amount -= n;
            }
            items.RemoveAll(x => x.m_stack <= 0);
            try
            {
                if (_inventoryChanged == null)
                {
                    _inventoryChanged = AccessTools.Method(typeof(Inventory), "Changed");
                    if (_inventoryChanged == null)
                    {
                        Plugin.Log.LogWarning("[Everheim/装備調整] Inventory.Changed が見つからない（重さと画面の更新が遅れる）");
                    }
                }
                _inventoryChanged?.Invoke(inv, new object[] { false, false });
            }
            catch (Exception e)
            {
                GearTweaksGuard.Report("RemoveGearGently.Changed", e);
            }
            return false;
        }

        private static bool IsMagic(ItemDrop.ItemData item)
        {
            if (!_isMagicResolved)
            {
                _isMagicResolved = true;
                Type api = AccessTools.TypeByName("EpicLoot.API");
                _isMagicItem = api != null ? AccessTools.Method(api, "IsMagicItem") : null;
            }
            if (_isMagicItem == null) return false;
            try
            {
                return (bool)_isMagicItem.Invoke(null, new object[] { item });
            }
            catch
            {
                return false;
            }
        }

        public static void ScaleVrykolathasHit(HitData hit)
        {
            if (!GearTweaksConfig.On || hit == null)
            {
                return;
            }
            Character attacker = hit.GetAttacker();
            if (attacker == null || Utils.GetPrefabName(attacker.gameObject) != Vrykolathas)
            {
                return;
            }
            hit.m_damage.Modify(ServerConfig.GetFloat("vrykDmg", GearTweaksConfig.VrykolathasDamageMultiplier.Value));
        }

        public static void ExtraSetDamage(SE_Stats se, Skills.SkillType skill, ref HitData hit)
        {
            if (!GearTweaksConfig.On || se == null || hit == null)
            {
                return;
            }
            if (ExtraBySe.TryGetValue(se.name, out SetEffectSpec spec)
                && spec.ExtraDamageSkill != Skills.SkillType.None
                && skill == spec.ExtraDamageSkill
                && spec.ExtraDamageSkill != spec.DamageSkill)
            {
                hit.m_damage.Modify(spec.DamageMod);
            }
        }

        public static void RootCrownBonus(Character character, Skills.SkillType skill, ref HitData hit)
        {
            if (!GearTweaksConfig.On || !(character is Player player) || hit == null)
            {
                return;
            }
            ItemDrop.ItemData weapon = player.GetCurrentWeapon();
            if (weapon?.m_dropPrefab == null || weapon.m_dropPrefab.name != DarkSword)
            {
                return;
            }
            bool crown = false;
            foreach (ItemDrop.ItemData item in player.GetInventory().GetAllItems())
            {
                if (item.m_equipped && item.m_dropPrefab != null && item.m_dropPrefab.name == RootCrown)
                {
                    crown = true;
                    break;
                }
            }
            if (crown)
            {
                float pct = ServerConfig.GetFloat("rootCrownDs", GearTweaksConfig.RootCrownDarkSwordBonus.Value);
                hit.m_damage.Modify(1f + pct / 100f);
            }
        }

        // ---- 小道具 ------------------------------------------------------------------------

        internal static ItemDrop.ItemData.SharedData Shared(string prefab, List<string> missing)
        {
            GameObject go = ObjectDB.instance.GetItemPrefab(prefab);
            ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
            if (drop == null)
            {
                missing.Add(prefab);
                return null;
            }
            return drop.m_itemData.m_shared;
        }

        /// <summary>
        /// 同じ名前のセット効果・装備の効果の実体が複数あるとき、品が指す物を書き換えた実体へ向け直す（2026-11-22）。
        /// FindStatusEffect は ObjectDB の一覧の最初の1つしか返さない。守りの誓い（SetEffect_Knight）は、騎士の一式（Knighthood）の品が別の実体を指していて、
        /// 説明だけ「防ぐスタミナ −25%・よろけ −30%」で、効き目は元の mod のまま（防御 +15 のみ）だった。品の控え（ItemState.SetEffect）に入るので、調整を切れば元へ戻る。
        /// </summary>
        private static int Repoint(string name, SE_Stats keep)
        {
            int n = 0;
            foreach (GameObject go in ObjectDB.instance.m_items)
            {
                ItemDrop.ItemData.SharedData sh = go != null ? go.GetComponent<ItemDrop>()?.m_itemData?.m_shared : null;
                if (sh == null) continue;
                if (sh.m_setStatusEffect != null && !ReferenceEquals(sh.m_setStatusEffect, keep) && sh.m_setStatusEffect.name == name) { sh.m_setStatusEffect = keep; n++; }
                if (sh.m_equipStatusEffect != null && !ReferenceEquals(sh.m_equipStatusEffect, keep) && sh.m_equipStatusEffect.name == name) { sh.m_equipStatusEffect = keep; n++; }
            }
            return n;
        }

        internal static StatusEffect FindStatusEffect(string name)
        {
            foreach (StatusEffect se in ObjectDB.instance.m_StatusEffects)
            {
                if (se != null && se.name == name)
                {
                    return se;
                }
            }
            return null;
        }

        private static bool HasRequirement(Recipe r, string item)
        {
            if (r.m_resources == null) return false;
            foreach (Piece.Requirement q in r.m_resources)
            {
                if (q?.m_resItem != null && q.m_resItem.gameObject.name == item) return true;
            }
            return false;
        }

        private static bool RemoveRequirement(Recipe r, string item)
        {
            if (r.m_resources == null) return false;
            var kept = new List<Piece.Requirement>();
            bool removed = false;
            foreach (Piece.Requirement q in r.m_resources)
            {
                if (q?.m_resItem != null && q.m_resItem.gameObject.name == item)
                {
                    removed = true;
                    continue;
                }
                kept.Add(q);
            }
            if (removed) r.m_resources = kept.ToArray();
            return removed;
        }

        internal static bool EnsureRequirement(Recipe r, string item, int amount, int perLevel, List<string> missing)
        {
            GameObject go = ObjectDB.instance.GetItemPrefab(item);
            ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
            if (drop == null)
            {
                missing.Add(item);
                return false;
            }
            var list = new List<Piece.Requirement>(r.m_resources ?? new Piece.Requirement[0]);
            foreach (Piece.Requirement q in list)
            {
                if (q?.m_resItem != null && q.m_resItem.gameObject.name == item)
                {
                    q.m_amount = amount;
                    q.m_amountPerLevel = perLevel;
                    return true;
                }
            }
            list.Add(new Piece.Requirement
            {
                m_resItem = drop,
                m_amount = amount,
                m_amountPerLevel = perLevel,
                m_recover = true,
            });
            r.m_resources = list.ToArray();
            return true;
        }

        private static bool ReplaceRequirement(Recipe r, string from, string to, List<string> missing)
        {
            GameObject go = ObjectDB.instance.GetItemPrefab(to);
            ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
            if (drop == null)
            {
                missing.Add(to);
                return false;
            }
            if (r.m_resources == null) return false;
            bool hit = false;
            foreach (Piece.Requirement q in r.m_resources)
            {
                if (q?.m_resItem == null) continue;
                string n = q.m_resItem.gameObject.name;
                if (n == from)
                {
                    q.m_resItem = drop;
                    hit = true;
                }
                else if (n == to)
                {
                    hit = true;   // 既に置き換え済み
                }
            }
            return hit;
        }
    }

    // ---- 当てるタイミング -----------------------------------------------------------------
    // 🔴 どのパッチも例外を外へ出さない（前置きで投げると元の処理が丸ごと止まる＝インベントリが開かない・
    //    ドロップが消える・ダメージが入らない、になる・敵対レビュー R2）。記録は箇所ごとに最初の1回だけ。

    internal static class GearTweaksGuard
    {
        private static readonly HashSet<string> Reported = new HashSet<string>();

        public static void Report(string where, Exception e)
        {
            if (Reported.Add(where))
            {
                Plugin.Log.LogError($"[Everheim/装備調整] {where} で例外（以後この箇所は記録しない）: {e}");
            }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class GearTweaks_ObjectDB_Awake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try { GearTweaks.ApplyItems("ObjectDB.Awake"); }
            catch (Exception e) { GearTweaksGuard.Report("ObjectDB.Awake", e); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class GearTweaks_ObjectDB_CopyOtherDB
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try { GearTweaks.ApplyItems("ObjectDB.CopyOtherDB"); }
            catch (Exception e) { GearTweaksGuard.Report("ObjectDB.CopyOtherDB", e); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class GearTweaks_ZNetScene_Awake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try { GearTweaks.ApplyCreatures("ZNetScene.Awake"); }
            catch (Exception e) { GearTweaksGuard.Report("ZNetScene.Awake", e); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class GearTweaks_Player_OnSpawned
    {
        private static void Postfix()
        {
            try
            {
                GearTweaks.ApplyItems("スポーン");
                GearTweaks.ApplyCreatures("スポーン");
                GearTweaks.CheckArmorCapsVersion();
            }
            catch (Exception e) { GearTweaksGuard.Report("Player.OnSpawned", e); }
        }
    }

    [HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.Show))]
    public static class GearTweaks_InventoryGui_Show
    {
        private static void Prefix()
        {
            try { GearTweaks.ApplyItemsIfChanged("インベントリを開いた"); }
            catch (Exception e) { GearTweaksGuard.Report("InventoryGui.Show", e); }
        }
    }

    [HarmonyPatch(typeof(CharacterDrop), nameof(CharacterDrop.GenerateDropList))]
    public static class GearTweaks_CharacterDrop_GenerateDropList
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Character ___m_character, ref List<KeyValuePair<GameObject, int>> __result)
        {
            try { GearTweaks.AdjustBossDrops(___m_character, __result); }
            catch (Exception e) { GearTweaksGuard.Report("CharacterDrop.GenerateDropList", e); }
        }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.RemoveItem),
        new[] { typeof(string), typeof(int), typeof(int), typeof(bool) })]
    public static class GearTweaks_Inventory_RemoveItem
    {
        private static bool Prefix(Inventory __instance, List<ItemDrop.ItemData> ___m_inventory,
            string name, int amount, int itemQuality, bool worldLevelBased)
        {
            try
            {
                return GearTweaks.RemoveGearGently(__instance, ___m_inventory, name, amount, itemQuality, worldLevelBased);
            }
            catch (Exception e)
            {
                GearTweaksGuard.Report("Inventory.RemoveItem", e);
                return true;   // 失敗したらバニラの消し方へ
            }
        }
    }

    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    public static class GearTweaks_Character_RPC_Damage
    {
        private static void Prefix(HitData hit)
        {
            try { GearTweaks.ScaleVrykolathasHit(hit); }
            catch (Exception e) { GearTweaksGuard.Report("Character.RPC_Damage", e); }
        }
    }

    [HarmonyPatch(typeof(SE_Stats), nameof(SE_Stats.ModifyAttack))]
    public static class GearTweaks_SE_Stats_ModifyAttack
    {
        private static void Postfix(SE_Stats __instance, Skills.SkillType skill, ref HitData hitData)
        {
            try { GearTweaks.ExtraSetDamage(__instance, skill, ref hitData); }
            catch (Exception e) { GearTweaksGuard.Report("SE_Stats.ModifyAttack", e); }
        }
    }

    // ---- [V-134][V-137] 攻撃速度 -------------------------------------------------------------
    // 引数名はダンプに無いので位置で受ける: Start(Humanoid __0, Rigidbody, ZSyncAnimation __2, CharacterAnimEvent,
    // VisEquipment, ItemData __5, Attack, float, float)。

    [HarmonyPatch(typeof(Attack), nameof(Attack.Start))]
    public static class GearTweaks_Attack_Start
    {
        private static bool _logged;

        private static void Postfix(bool __result, Humanoid __0, ZSyncAnimation __2, ItemDrop.ItemData __5)
        {
            try
            {
                if (!__result || __2 == null) return;
                float f = GearTweaks.SpeedOf(__0, __5);   // 武器術の軽装 +20%（2026-11-22 作者）
                if (Mathf.Approximately(f, 1f)) return;
                __2.SetSpeed(f);
                if (!_logged)
                {
                    _logged = true;
                    Plugin.Log.LogInfo($"[Everheim/装備調整] 攻撃速度を掛けた（初回のみ記録）: {__5.m_dropPrefab.name} ×{f:0.00}");
                }
            }
            catch (Exception e) { GearTweaksGuard.Report("Attack.Start", e); }
        }
    }

    /// <summary>
    /// 攻撃アニメのイベント「Speed」が振りの途中で animator.speed を上書きするので、そこにも係数を掛ける
    /// （掛けないと、イベントの後は等倍に戻ってしまう）。攻撃中の人間型だけ。
    /// </summary>
    [HarmonyPatch(typeof(CharacterAnimEvent), nameof(CharacterAnimEvent.Speed))]
    public static class GearTweaks_CharacterAnimEvent_Speed
    {
        private static void Prefix(Character ___m_character, ref float speedScale)
        {
            try
            {
                if (___m_character is Humanoid h && h.InAttack())
                {
                    speedScale *= GearTweaks.SpeedOf(h, h.GetCurrentWeapon());
                }
            }
            catch (Exception e) { GearTweaksGuard.Report("CharacterAnimEvent.Speed", e); }
        }
    }

    /// <summary>
    /// 🔴 2026-11-22: 攻撃の始めに掛けた係数が、0.03秒後にバニラの CharacterAnimEvent.CustomFixedUpdate に 1 へ戻されていた。
    ///   バニラは「攻撃中でなければ速さを 1 に」を毎コマ行い、攻撃を始めた直後はアニメがまだ攻撃の状態へ移っていないので InAttack が false になる。
    ///   剣だと最初の Speed の合図（約0.38秒）まで等倍のままで、+20% が攻撃の秒で約 −8% にしかならなかった（録画の測る回 meas_arts_sword の速さの経過）。
    ///   攻撃の本体（m_currentAttack）があるのに速さが 1 に戻されていたら、係数を掛け直す。
    /// </summary>
    [HarmonyPatch(typeof(CharacterAnimEvent), "CustomFixedUpdate")]
    public static class GearTweaks_CharacterAnimEvent_KeepSpeed
    {
        private static readonly AccessTools.FieldRef<Humanoid, Attack> CurrentAttack = AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");

        private static void Postfix(Character ___m_character, Animator ___m_animator)
        {
            try
            {
                if (!(___m_character is Humanoid h) || ___m_animator == null || CurrentAttack(h) == null) return;
                if (Mathf.Abs(___m_animator.speed - 1f) > 0.0005f) return;
                float f = GearTweaks.SpeedOf(h, h.GetCurrentWeapon());
                if (!Mathf.Approximately(f, 1f)) ___m_animator.speed = f;
            }
            catch (Exception e) { GearTweaksGuard.Report("CharacterAnimEvent.CustomFixedUpdate", e); }
        }
    }

    [HarmonyPatch(typeof(Attack), nameof(Attack.Stop))]
    public static class GearTweaks_Attack_Stop
    {
        private static void Postfix(ZSyncAnimation ___m_zanim, ItemDrop.ItemData ___m_weapon, Humanoid ___m_character)
        {
            try
            {
                // 係数を掛けた武器のときだけ戻す（他 mod が掛けた速度を巻き込まない）
                if (___m_zanim != null && !Mathf.Approximately(GearTweaks.SpeedOf(___m_character, ___m_weapon), 1f))
                {
                    ___m_zanim.SetSpeed(1f);
                }
            }
            catch (Exception e) { GearTweaksGuard.Report("Attack.Stop", e); }
        }
    }

    [HarmonyPatch(typeof(Attack), nameof(Attack.Abort))]
    public static class GearTweaks_Attack_Abort
    {
        private static void Postfix(ZSyncAnimation ___m_zanim, ItemDrop.ItemData ___m_weapon, Humanoid ___m_character)
        {
            try
            {
                if (___m_zanim != null && !Mathf.Approximately(GearTweaks.SpeedOf(___m_character, ___m_weapon), 1f))
                {
                    ___m_zanim.SetSpeed(1f);
                }
            }
            catch (Exception e) { GearTweaksGuard.Report("Attack.Abort", e); }
        }
    }

    [HarmonyPatch(typeof(SEMan), nameof(SEMan.ModifyAttack))]
    public static class GearTweaks_SEMan_ModifyAttack
    {
        private static void Postfix(Character ___m_character, Skills.SkillType skill, ref HitData hitData)
        {
            try { GearTweaks.RootCrownBonus(___m_character, skill, ref hitData); }
            catch (Exception e) { GearTweaksGuard.Report("SEMan.ModifyAttack", e); }
        }
    }
}
