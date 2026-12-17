using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 296_Magic — 魔法の仕組み（設計の正本 docs/design/magic_system.md・DECISIONS を `魔法の仕組みの大枠` で Grep）。
    ///
    /// 「杖は媒介、魔法は習得する知識、腕前は属性スキル」。入っている魔法 mod（Vikings Magic・MagicPlugin・MagicRevamp・Wizardry）と
    /// バニラの杖を、品の名前ではなく品の作り（スキルの種類・弾の種類）で拾い、同じ物差しに載せる。
    ///
    /// ファイルの分かれ方（dev/Everheim/Magic/）:
    ///   MagicApi.cs      画面が呼ぶ窓口
    ///   MagicCore.cs     設定・魔法の登録（品 → 魔法）・習得の保存（Player.m_customData）
    ///   MagicCast.cs     習得した魔法をどの杖でも撃つ（仮の杖・仮の巻物）・習得点・反動
    ///   MagicElements.cs 属性スキル6つ（炎・氷・雷・毒・霊・回復）と、元素魔法スキルの読み替え
    ///   MagicCeiling.cs  火力の天井（段階ごとの近接武器と同じまで）
    ///   MagicSummon.cs   召喚の封印（最大体力を封印して呼ぶ）
    ///   MagicAccess.cs   入手の変更（リペア＝ガチャ限定・ウッドカット＝商人）
    ///   MagicCommands.cs 確かめる用のコマンド（everheim_magic）
    /// </summary>
    internal static class MagicConfig
    {
        public const string Section = "296_Magic";
        public const string Tag = "[Magic]";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> LearnNeed;
        public static ConfigEntry<float> PointsPerCast;
        public static ConfigEntry<float> GainHome, GainSame, GainOther;
        public static ConfigEntry<float> RecoilPushback, RecoilSkillLevel;
        public static ConfigEntry<bool> CeilingEnabled;
        public static ConfigEntry<string> Caps;
        public static ConfigEntry<string> Tiers;
        public static ConfigEntry<string> ElementHints;
        public static ConfigEntry<string> HealHints;
        public static ConfigEntry<bool> SealEnabled;
        public static ConfigEntry<float> SealRatio, SealBloodBonus, SealMissingSeconds;
        public static ConfigEntry<bool> UnlimitedSummons;
        public static ConfigEntry<bool> AccessEnabled;
        public static ConfigEntry<string> RepairPrefabs;
        public static ConfigEntry<float> RepairGachaChance;
        public static ConfigEntry<string> WoodcutPrefabs;
        public static ConfigEntry<string> WoodcutKeys;
        public static ConfigEntry<string> WoodcutPrices;
        public static ConfigEntry<int> WoodcutStack;
        public static ConfigEntry<bool> LogCasts;
        public static ConfigEntry<bool> ScrollConsume;
        public static ConfigEntry<float> ScrollEitrScale, EitrBonusCap;
        public static ConfigEntry<string> ScrollEitrFixed;
        public static ConfigEntry<float> ComfortSeconds;

        /// <summary>
        /// 段階の下敷き（cfg の Tiers より先に入れ、cfg が同じ品を書けば cfg が勝つ）。2026-11-27 火力の帯（MagicPower）で、AutoCaps でも段階が分からなかった攻撃魔法だけを
        /// 強化の素材の段（MagicPlugin）・作る素材の段（MagicRevamp）・写し元の杖（FW_/SP_）・黒い鍛冶場（NT*）から決めた。cfg に保存済みの Tiers は既定値を書き換えても変わらないので、ここに置く。
        /// </summary>
        public const string BuiltinTiers =
                // MagicPlugin: 最大まで強化する素材の段（AutoCaps と同じ見方。ワンドは品質5に霧の地の素材が要る）
                "BMP_LightningScepter=ミストランズ,BMP_ThunderStaff=ミストランズ,BMP_LightningWand=ミストランズ,BMP_PoisonWand=ミストランズ,BMP_PoisonStaff=沼," +
                // MagicRevamp の弾の側がダメージを持つ巻物: 作る素材の段（強化は無い）
                "BMR_ClusterBombScroll=灰の地,BMR_FrostBombScroll=山,BMR_FrostSpikeScroll=山,BMR_LightningStormScroll=黒い森,BMR_MeteorScroll=ミストランズ,BMR_PoisonMistScroll=沼," +
                // レシピの無い写し（バニラの杖の写し）と黒い鍛冶場の品
                "FW_StaffFireball=ミストランズ,SP_StaffFireball=ミストランズ,FW_StaffLightning=灰の地,SP_StaffLightning=灰の地,NTSTAFF=ミストランズ,ntrifle=ミストランズ";

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "魔法の仕組み（習得・属性スキル・反動・火力の天井・召喚の封印）を入れる。false で全部止まり、各 mod の元の動きに戻る。");
            // 2026-11-30 作者「習得までの回数を100回にしよう。」: 必要点を 500→200 に下げる（今までの点はそのまま＝進みを引き継ぐ）。
            // 🔴 前の鍵 LearnPoints は、友人とサーバーの cfg に 500 が保存されていて既定値を変えても効かないので、新しい鍵にした。
            LearnNeed = config.Bind(Section, "LearnNeed", 200f, "魔法1つを習得するのに要る習得点（200÷2＝100回）。");
            PointsPerCast = config.Bind(Section, "PointsPerCast", 2f, "その魔法を持つ杖、または本物の巻物で1発撃つごとに入る習得点（200÷2＝100回で習得）。");
            GainHome = config.Bind(Section, "SkillGainHome", 2f, "属性スキルの伸びの倍率: その魔法を元から持つ杖で撃ったとき。");
            GainSame = config.Bind(Section, "SkillGainSame", 1f, "属性スキルの伸びの倍率: 同じ属性の杖（巻物の魔法は、巻物を込められる杖も）で撃ったとき。");
            GainOther = config.Bind(Section, "SkillGainOther", 0.5f, "属性スキルの伸びの倍率: 別の杖で撃ったとき。");
            RecoilPushback = config.Bind(Section, "RecoilPushback", 40f,
                "反動の強さ（霧の地の石弓 CrossbowArbalest と同じ 40）。習得していない魔法・属性スキルが下の値に届かない魔法を撃つと付く。0 で反動なし。");
            RecoilSkillLevel = config.Bind(Section, "RecoilSkillLevel", 20f, "属性スキルがこの値以上で反動が消える（20レベルの特典）。");
            CeilingEnabled = config.Bind(Section, "CeilingEnabled", true, "攻撃魔法の1発を、同じ段階の近接武器（最大まで強化）と同じまでに抑える。");
            Caps = config.Bind(Section, "Caps", "草原=43,黒い森=63,沼=88,山=113,平地=128,ミストランズ=168,灰の地=198,極北=255",
                "段階ごとの天井（最大まで強化した杖の1発の合計。伐採・採掘は数えない）。出どころは docs/research/gear_stats_1.0.md のバニラの近接武器。");
            Tiers = config.Bind(Section, "Tiers",
                "StaffFireball=ミストランズ,StaffIceShards=ミストランズ,StaffShield=ミストランズ,StaffSkeleton=ミストランズ," +
                "StaffLightning=灰の地,StaffClusterbomb=灰の地,StaffGreenRoots=灰の地,StaffRedTroll=灰の地," +
                "Scroll1=草原,Scroll2=黒い森,Scroll3=沼,Scroll4=山,Scroll5=平地,Scroll6=ミストランズ",
                "魔法の段階の上書き（prefab名=段階）。無い品は、レシピの素材から決める（AutoCaps と同じ判定）。" +
                "末尾が「Scroll＋数字」の巻物は ScrollN=段階 で決める。");
            ElementHints = config.Bind(Section, "ElementHints",
                "fire=Fire,flame=Fire,ember=Fire,meteor=Fire,cluster=Fire,blaze=Fire,frost=Frost,ice=Frost,arctic=Frost,lightning=Lightning,thunder=Lightning,storm=Lightning,poison=Poison,venom=Poison,spirit=Spirit",
                "ダメージの値から属性が分からない元素魔法の品を、prefab 名に含まれる語で属性に当てる（語=Fire|Frost|Lightning|Poison|Spirit）。先に書いた語が勝つ。");
            HealHints = config.Bind(Section, "HealHints", "heal", "prefab 名にこの語（カンマ区切り）を含む魔法の品は「回復」の魔法。");
            SealEnabled = config.Bind(Section, "SealEnabled", true, "召喚は最大体力を封印して呼ぶ（封印1につき召喚の体力 SealRatio）。倒れるか解くと、SummonReturnSeconds 秒かけて戻る。");
            SealRatio = config.Bind(Section, "SealRatio", 5f, "封印1につき召喚の体力いくつか（血の魔法 0 のとき）。");
            SealBloodBonus = config.Bind(Section, "SealBloodBonus", 1f,
                "血の魔法 100 で、変換の効率がどれだけ増えるか（1 なら2倍＝封印1につき10）。途中はレベルに比例。");
            SealMissingSeconds = config.Bind(Section, "SealMissingSeconds", 30f,
                "封印した召喚が近くに見つからない時間がこの秒数つづいたら、倒れたものとして封印を戻す（置き去り・ログアウトで消えた分の後始末）。");
            UnlimitedSummons = config.Bind(Section, "UnlimitedSummons", true, "召喚の同時の数の上限（バニラ3体・MagicRevamp の Max Summon）を外す。封印が上限の代わり。");
            AccessEnabled = config.Bind(Section, "AccessEnabled", true, "入手の変更（リペア＝レシピを外してガチャ限定・ウッドカット＝レシピを外して商人が売る）を入れる。");
            RepairPrefabs = config.Bind(Section, "RepairPrefabs", "BMR_RepairScroll", "レシピを外して、ガチャ石の鑑定の限定品にする品（カンマ区切り）。");
            RepairGachaChance = config.Bind(Section, "RepairGachaChance", 0.003f, "ガチャ石の鑑定1品ごとに、限定品（リペアの巻物）へ差し替わる確率（荘厳な兜と同じ 0.3%）。");
            WoodcutPrefabs = config.Bind(Section, "WoodcutPrefabs",
                "BMR_WoodCuttingScroll1,BMR_WoodCuttingScroll2,BMR_WoodCuttingScroll3,BMR_WoodCuttingScroll4,BMR_WoodCuttingScroll5,BMR_WoodCuttingScroll6",
                "レシピを外して、商人（ハルドール）が売る品。左から I〜VI。");
            WoodcutKeys = config.Bind(Section, "WoodcutKeys",
                ",defeated_eikthyr,defeated_gdking,defeated_bonemass,defeated_dragon,defeated_goblinking",
                "ウッドカット I〜VI を商人が並べる条件（倒したボスのキー）。左から I〜VI。空は初めから。");
            WoodcutPrices = config.Bind(Section, "WoodcutPrices", "60,120,200,300,420,560", "ウッドカット I〜VI の値段（1束）。");
            WoodcutStack = config.Bind(Section, "WoodcutStack", 1, "商人が1回に売る枚数（巻物は減らない媒介で、重ならないので 1）。");
            // 2026-11-30 作者「どうやら、スクロールの魔法が無限に打てるみたい。」: 前の鍵 ScrollKeep（true が友人とサーバーの cfg に保存されている）は使わず、新しい鍵にした。
            ScrollConsume = config.Bind(Section, "ScrollConsume", true,
                "巻物（魔法の弾の品すべて・召喚と暮らしの巻物も）は1発ごとに1枚減る。作業台には1枚と20枚のレシピが並ぶ。習得した後は、枠に入れれば巻物なしで撃てる（減らない）。" +
                "false で減らない媒介（2026-11-23 の形: 撃っても減らない・製作は1枚・重ならない）に戻る。習得の回数は変わらない。");
            LogCasts = config.Bind(Section, "LogCasts", false, "撃つたびに、魔法・習得点・属性スキルの伸び・反動・天井をログへ1行（確かめる用）。");
            // 2026-12-06 作者「エイトルの再生がいくらなんでもおかしい」→ 見直し案（docs/design/eitr_and_magic_defense_review.md）を「全部のナーフ案採用」
            ScrollEitrScale = config.Bind(Section, "ScrollEitrScale", 2.5f, new ConfigDescription(
                "巻物を込めて撃つ魔法のエイトルに掛ける倍率（巻物の値 × この倍率 × スキルの割引）。召喚の巻物には掛けない。1 で巻物の値のまま。",
                new AcceptableValueRange<float>(0f, 20f)));
            // 2026-12-06 作者「誰でも200エイトルにしよう。」（リコール＝帰還の巻物。V-623 で 8→40 にしていた）
            ScrollEitrFixed = config.Bind(Section, "ScrollEitrFixed", "BMR_PortalScroll=200",
                "巻物ごとに決めたエイトル（prefab=値・カンマ区切り）。書いた巻物は倍率を掛けずにこの値（スキルの割引は掛かる）。");
            // 2026-12-06 作者「コンフォートを大きくナーフすべきじゃない？10秒でも多いわ。」（MagicRevamp の BMR_Comfort1〜6_SE は 600〜1200 秒）
            ComfortSeconds = config.Bind(Section, "ComfortSeconds", 5f, new ConfigDescription(
                "コンフォート I〜VI の効果時間（秒）。快適度を足すのは、この間に休息が始まる・延びるときだけ。0 で元の mod の長さのまま。",
                new AcceptableValueRange<float>(0f, 3600f)));
            EitrBonusCap = config.Bind(Section, "EitrBonusCap", 1f, new ConfigDescription(
                "装備・Wisdom・EpicLoot が足すエイトルの回復の補正の合計の上限（1 ＝ +100%）。休息・焚き火・セット効果・蜂蜜酒（状態効果）は別で、上限に入らない。負の値で上限なし。",
                new AcceptableValueRange<float>(-1f, 20f)));

            ServerConfig.Register("magOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("magLn", () => ServerConfig.Num(LearnNeed.Value));
            ServerConfig.Register("magPc", () => ServerConfig.Num(PointsPerCast.Value));
            ServerConfig.Register("magGh", () => ServerConfig.Num(GainHome.Value));
            ServerConfig.Register("magGs", () => ServerConfig.Num(GainSame.Value));
            ServerConfig.Register("magGo", () => ServerConfig.Num(GainOther.Value));
            ServerConfig.Register("magRp", () => ServerConfig.Num(RecoilPushback.Value));
            ServerConfig.Register("magRl", () => ServerConfig.Num(RecoilSkillLevel.Value));
            ServerConfig.Register("magCe", () => CeilingEnabled.Value ? "1" : "0");
            ServerConfig.Register("magCaps", () => Caps.Value);
            ServerConfig.Register("magTiers", () => Tiers.Value);
            ServerConfig.Register("magSe", () => SealEnabled.Value ? "1" : "0");
            ServerConfig.Register("magSr", () => ServerConfig.Num(SealRatio.Value));
            ServerConfig.Register("magSb", () => ServerConfig.Num(SealBloodBonus.Value));
            SummonConfig.Bind(config);   // 召喚のコスト・詠唱の封印・星（SummonRule.cs・2026-11-30）
            ServerConfig.Register("magUs", () => UnlimitedSummons.Value ? "1" : "0");
            ServerConfig.Register("magAc", () => AccessEnabled.Value ? "1" : "0");
            ServerConfig.Register("magSu", () => ScrollConsume.Value ? "1" : "0");
            ServerConfig.Register("magEs", () => ServerConfig.Num(ScrollEitrScale.Value));
            ServerConfig.Register("magEf", () => ScrollEitrFixed.Value ?? "");
            ServerConfig.Register("magEc", () => ServerConfig.Num(EitrBonusCap.Value));
        }

        public static float ScrollEitrScaleNow => ScrollEitrScale == null ? 1f : Mathf.Max(0f, ServerConfig.GetFloat("magEs", ScrollEitrScale.Value));
        public static float EitrBonusCapNow => EitrBonusCap == null ? -1f : ServerConfig.GetFloat("magEc", EitrBonusCap.Value);

        /// <summary>巻物ごとに決めたエイトル（ScrollEitrFixed）。書いていなければ 0。</summary>
        public static float ScrollEitrFixedOf(string prefab)
        {
            if (string.IsNullOrEmpty(prefab) || ScrollEitrFixed == null) return 0f;
            foreach (KeyValuePair<string, string> kv in Pairs(ServerConfig.GetString("magEf", ScrollEitrFixed.Value ?? "")))
                if (kv.Key == prefab && float.TryParse(kv.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) return v;
            return 0f;
        }

        /// <summary>この巻物のエイトルの素の値（倍率・決めた値込み・スキルの割引の前）。</summary>
        public static float ScrollEitrBase(ItemDrop.ItemData scroll)
        {
            float raw = scroll?.m_shared?.m_attack?.m_attackEitr ?? 0f;
            if (scroll == null) return raw;
            string prefab = scroll.m_dropPrefab != null ? scroll.m_dropPrefab.name : null;
            bool summon = MagicSpells.OfItem(scroll)?.IsSummon ?? MagicSpells.Summons(scroll.m_shared.m_attack);
            return MagicCastRule.ScrollBase(raw, summon, On ? ScrollEitrScaleNow : 1f, On ? ScrollEitrFixedOf(prefab) : 0f);
        }

        public static bool On => Enabled != null && ServerConfig.GetInt("magOn", Enabled.Value ? 1 : 0) == 1;
        public static float LearnPointsNow => LearnNeed == null ? 200f : Mathf.Max(1f, ServerConfig.GetFloat("magLn", LearnNeed.Value));
        /// <summary>巻物が減らない媒介か（既定は false＝1発1枚減る）。</summary>
        public static bool ScrollKeepNow => On && ScrollConsume != null && ServerConfig.GetInt("magSu", ScrollConsume.Value ? 1 : 0) == 0;
        public static float PointsPerCastNow => PointsPerCast == null ? 2f : ServerConfig.GetFloat("magPc", PointsPerCast.Value);
        public static float GainHomeNow => ServerConfig.GetFloat("magGh", GainHome.Value);
        public static float GainSameNow => ServerConfig.GetFloat("magGs", GainSame.Value);
        public static float GainOtherNow => ServerConfig.GetFloat("magGo", GainOther.Value);
        public static float RecoilNow => ServerConfig.GetFloat("magRp", RecoilPushback.Value);
        public static float RecoilLevelNow => ServerConfig.GetFloat("magRl", RecoilSkillLevel.Value);
        public static bool CeilingOn => On && ServerConfig.GetInt("magCe", CeilingEnabled.Value ? 1 : 0) == 1;
        public static string CapsNow => ServerConfig.GetString("magCaps", Caps.Value);
        public static string TiersNow => ServerConfig.GetString("magTiers", Tiers.Value);
        public static bool SealOn => On && ServerConfig.GetInt("magSe", SealEnabled.Value ? 1 : 0) == 1;
        public static float SealRatioNow => Mathf.Max(0.01f, ServerConfig.GetFloat("magSr", SealRatio.Value));
        public static float SealBloodBonusNow => ServerConfig.GetFloat("magSb", SealBloodBonus.Value);
        public static bool UnlimitedOn => On && ServerConfig.GetInt("magUs", UnlimitedSummons.Value ? 1 : 0) == 1;
        public static bool AccessOn => On && ServerConfig.GetInt("magAc", AccessEnabled.Value ? 1 : 0) == 1;
        public static bool Verbose => LogCasts != null && LogCasts.Value;

        public static string N(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        /// <summary>「a=b,c=d」を順番つきで読む。</summary>
        public static List<KeyValuePair<string, string>> Pairs(string s)
        {
            var list = new List<KeyValuePair<string, string>>();
            foreach (string part in (s ?? "").Split(','))
            {
                int i = part.IndexOf('=');
                if (i <= 0) continue;
                string k = part.Substring(0, i).Trim(), v = part.Substring(i + 1).Trim();
                if (k.Length > 0) list.Add(new KeyValuePair<string, string>(k, v));
            }
            return list;
        }
    }

    /// <summary>登録した魔法1つぶん（内側の情報つき）。</summary>
    internal sealed class MagicSpell
    {
        public MagicSpellInfo Info;
        public GameObject Prefab;                      // 元の品（杖か巻物）
        public ItemDrop.ItemData.SharedData Shared;
        public bool IsSummon;                          // 弾が生き物を呼ぶ
        public string AmmoType;                        // 巻物: 弾の種類（$ammo_spells）
        public bool Secondary;                         // 杖の副次攻撃を1つの呪文にしたもの（ID＝杖の prefab 名＋MagicNames.SecSuffix）
    }

    /// <summary>魔法の登録（品 → 魔法）。ObjectDB の品が変わったら作り直す。</summary>
    internal static class MagicSpells
    {
        public const string SpellAmmo = "$ammo_spells";

        private static readonly List<MagicSpellInfo> Infos = new List<MagicSpellInfo>();
        private static readonly Dictionary<string, MagicSpell> ById = new Dictionary<string, MagicSpell>(StringComparer.Ordinal);
        private static readonly Dictionary<ItemDrop.ItemData.SharedData, MagicSpell> ByShared = new Dictionary<ItemDrop.ItemData.SharedData, MagicSpell>();
        /// <summary>杖・巻物の品 → 段階（魔法として登録しない「巻物を込める杖」も入る）。</summary>
        private static readonly Dictionary<ItemDrop.ItemData.SharedData, string> TierByShared = new Dictionary<ItemDrop.ItemData.SharedData, string>();
        // 🔴 拾った品・Instantiate を通った品は、prefab と別の SharedData を持つ（Unity が写しを作る）。参照で引けなければ prefab の名前、その次に品の名前（$item_…）で引く。
        private static readonly Dictionary<string, MagicSpell> ByToken = new Dictionary<string, MagicSpell>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> TierByName = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> TierByToken = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly List<string> UnknownTier = new List<string>();
        private static ObjectDB _db;
        private static int _count = -1;
        private static string _sig, _lang;
        private static float _next;

        private static readonly string[] TierOrder = { "草原", "黒い森", "沼", "山", "平地", "ミストランズ", "灰の地", "極北" };

        public static IReadOnlyList<MagicSpellInfo> All() { Ensure(); return Infos; }

        public static MagicSpellInfo Get(string id)
        {
            MagicSpell s = Find(id);
            return s?.Info;
        }

        public static MagicSpell Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            Ensure();
            return ById.TryGetValue(id, out MagicSpell s) ? s : null;
        }

        public static MagicSpell OfItem(ItemDrop.ItemData item)
        {
            if (item == null || item.m_shared == null) return null;
            Ensure();
            if (ByShared.TryGetValue(item.m_shared, out MagicSpell s)) return s;
            if (item.m_dropPrefab != null && ById.TryGetValue(item.m_dropPrefab.name, out s)) return s;
            return !string.IsNullOrEmpty(item.m_shared.m_name) && ByToken.TryGetValue(item.m_shared.m_name, out s) ? s : null;
        }

        /// <summary>魔法の杖（元素魔法か血の魔法のスキルの武器）か。</summary>
        public static bool IsStaff(ItemDrop.ItemData item)
        {
            if (item == null || item.m_shared == null) return false;
            return IsStaffShared(item.m_shared);
        }

        public static bool IsStaffShared(ItemDrop.ItemData.SharedData s)
        {
            if (s == null) return false;
            if (s.m_skillType != Skills.SkillType.ElementalMagic && s.m_skillType != Skills.SkillType.BloodMagic) return false;
            ItemDrop.ItemData.ItemType t = s.m_itemType;
            if (t != ItemDrop.ItemData.ItemType.OneHandedWeapon && t != ItemDrop.ItemData.ItemType.TwoHandedWeapon &&
                t != ItemDrop.ItemData.ItemType.TwoHandedWeaponLeft) return false;
            return s.m_attack != null && !string.IsNullOrEmpty(s.m_attack.m_attackAnimation);
        }

        public static bool IsScrollShared(ItemDrop.ItemData.SharedData s)
        {
            return s != null && s.m_itemType == ItemDrop.ItemData.ItemType.Ammo && s.m_ammoType == SpellAmmo;
        }

        public static string TierOfShared(ItemDrop.ItemData.SharedData s)
        {
            if (s == null) return null;
            Ensure();
            if (TierByShared.TryGetValue(s, out string t)) return t;
            return !string.IsNullOrEmpty(s.m_name) && TierByToken.TryGetValue(s.m_name, out t) ? t : null;
        }

        /// <summary>品の段階（参照 → prefab の名前 → 品の名前 の順で引く）。</summary>
        public static string TierOfItem(ItemDrop.ItemData item)
        {
            if (item == null || item.m_shared == null) return null;
            Ensure();
            if (TierByShared.TryGetValue(item.m_shared, out string t)) return t;
            if (item.m_dropPrefab != null && TierByName.TryGetValue(item.m_dropPrefab.name, out t)) return t;
            return !string.IsNullOrEmpty(item.m_shared.m_name) && TierByToken.TryGetValue(item.m_shared.m_name, out t) ? t : null;
        }

        public static int TierIndex(string tier)
        {
            int i = Array.IndexOf(TierOrder, tier ?? "");
            return i;
        }

        /// <summary>1秒に1回まで、ObjectDB が変わっていないか見る（他の mod が後から品を足す）。</summary>
        public static void Ensure()
        {
            ObjectDB db = ObjectDB.instance;
            if (db == null || db.m_items == null || db.m_items.Count == 0) return;
            string lang = Localization.instance != null ? Localization.instance.GetSelectedLanguage() : "";
            bool changed = db != _db || db.m_items.Count != _count || lang != _lang;
            if (!changed)
            {
                if (Time.unscaledTime < _next) return;
                _next = Time.unscaledTime + 1f;
                string sig = MagicConfig.TiersNow + "|" + MagicConfig.ElementHints.Value + "|" + MagicConfig.HealHints.Value;
                bool late = false;   // AutoCaps が後から段階を決めた品が無いか
                foreach (string n in UnknownTier)
                    if (AutoCaps.WeaponCapOfHash(n.GetStableHashCode(), out _, out string tt, out _) && TierIndex(tt) >= 0) { late = true; break; }
                if (sig == _sig && !late) return;
            }
            Rebuild(db, lang);
        }

        private static void Rebuild(ObjectDB db, string lang)
        {
            _db = db; _count = db.m_items.Count; _lang = lang;
            _sig = MagicConfig.TiersNow + "|" + MagicConfig.ElementHints.Value + "|" + MagicConfig.HealHints.Value;
            _next = Time.unscaledTime + 1f;
            Infos.Clear(); ById.Clear(); ByShared.Clear(); TierByShared.Clear(); UnknownTier.Clear(); ByToken.Clear(); TierByName.Clear(); TierByToken.Clear();
            MagicCeiling.Invalidate();
            MagicCast.InvalidateCurrent();

            var tierOv = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> kv in MagicConfig.Pairs(MagicConfig.BuiltinTiers)) tierOv[kv.Key] = kv.Value;
            foreach (KeyValuePair<string, string> kv in MagicConfig.Pairs(MagicConfig.TiersNow)) tierOv[kv.Key] = kv.Value;
            List<KeyValuePair<string, string>> hints = MagicConfig.Pairs(MagicConfig.ElementHints.Value);
            var heal = new List<string>();
            foreach (string h in MagicConfig.HealHints.Value.Split(',')) if (h.Trim().Length > 0) heal.Add(h.Trim().ToLowerInvariant());

            int staffs = 0, scrolls = 0, summons = 0, carriers = 0, seconds = 0;
            MagicNames.Generic.Clear();
            foreach (GameObject go in db.m_items)
            {
                if (go == null) continue;
                ItemDrop drop = go.GetComponent<ItemDrop>();
                ItemDrop.ItemData.SharedData s = drop != null && drop.m_itemData != null ? drop.m_itemData.m_shared : null;
                if (s == null || ById.ContainsKey(go.name) || ByShared.ContainsKey(s)) continue;
                bool staff = IsStaffShared(s), scroll = !staff && IsScrollShared(s);
                if (!staff && !scroll) continue;
                string tierName = TierOf(go.name, tierOv);
                TierByShared[s] = tierName;
                TierByName[go.name] = tierName;
                if (!string.IsNullOrEmpty(s.m_name) && !TierByToken.ContainsKey(s.m_name)) TierByToken[s.m_name] = tierName;
                if (TierIndex(tierName) < 0) UnknownTier.Add(go.name);
                if (staff && s.m_ammoType == SpellAmmo) { carriers++; continue; }   // 巻物を込める杖は媒介だけ（自分の魔法を持たない）
                if (s.m_icons == null || s.m_icons.Length == 0) continue;   // 弾の見た目だけの品（アイコン無し）は魔法にしない

                var spell = new MagicSpell { Prefab = go, Shared = s };
                var info = new MagicSpellInfo
                {
                    Id = go.name,
                    SourcePrefab = go.name,
                    Kind = staff ? MagicSpellKind.Staff : MagicSpellKind.Scroll,
                    Icon = s.m_icons[0],
                    Name = Localization.instance != null ? Localization.instance.Localize(s.m_name) : s.m_name,
                };
                info.Elements = ElementsOf(go.name, s, hints, heal);
                info.IsAttack = DmgSum(s.m_damages) > 0f || (info.Elements & ~MagicElement.Heal) != MagicElement.None;
                info.Tier = tierName;
                spell.Info = info;
                spell.IsSummon = Summons(s.m_attack);
                spell.AmmoType = scroll ? s.m_ammoType : null;
                ById[go.name] = spell;
                ByShared[s] = spell;
                if (!string.IsNullOrEmpty(s.m_name) && !ByToken.ContainsKey(s.m_name)) ByToken[s.m_name] = spell;
                Infos.Add(info);
                if (staff) staffs++; else scrolls++;
                if (spell.IsSummon) summons++;
                if (staff && AddSecondary(go, s, info)) seconds++;
            }
            Infos.Sort((a, b) =>
            {
                int ta = TierIndex(a.Tier), tb = TierIndex(b.Tier);
                if (ta < 0) ta = 99;
                if (tb < 0) tb = 99;
                if (ta != tb) return ta.CompareTo(tb);
                return string.Compare(a.Name, b.Name, StringComparison.Ordinal);
            });
            int noTier = 0;
            var noTierNames = new StringBuilder();
            foreach (MagicSpellInfo i in Infos)
                if (i.IsAttack && TierIndex(i.Tier) < 0) { noTier++; if (noTier <= 12) noTierNames.Append(' ').Append(i.Id); }
            Plugin.Log.LogInfo($"{MagicConfig.Tag} 魔法の登録: 杖 {staffs}・巻物 {scrolls}（うち召喚 {summons}）・副次攻撃の呪文 {seconds}・巻物を込める杖 {carriers}・段階が分からない攻撃魔法 {noTier}{noTierNames}");
        }

        /// <summary>杖に副次攻撃があれば、1つの呪文として登録する（2026-11-27 作者「福次攻撃も一つの呪文として命名し、学習余地を持たせるのはどう？」）。</summary>
        private static bool AddSecondary(GameObject go, ItemDrop.ItemData.SharedData s, MagicSpellInfo main)
        {
            Attack a = s.m_secondaryAttack;
            if (a == null || string.IsNullOrEmpty(a.m_attackAnimation)) return false;
            string id = go.name + MagicNames.SecSuffix;
            if (ById.ContainsKey(id)) return false;
            bool two = s.m_itemType != ItemDrop.ItemData.ItemType.OneHandedWeapon;
            bool summon = Summons(a);
            MagicName mainName = MagicNames.Get(go.name) ?? new MagicName { Ja = main.Name, En = main.Name };
            string kind = MagicNames.SecondaryKind(two, s.m_attack != null ? s.m_attack.m_attackAnimation : "", s.m_skillType == Skills.SkillType.BloodMagic, summon, main.IsAttack);
            MagicName n = MagicNames.SecondaryNameOf(mainName, kind);
            if (string.IsNullOrEmpty(mainName.SecJa)) MagicNames.Generic[id] = n;
            bool ja = Localization.instance == null || Localization.instance.GetSelectedLanguage() == "Japanese";
            var info = new MagicSpellInfo
            {
                Id = id,
                SourcePrefab = id,
                Kind = MagicSpellKind.Staff,
                Icon = main.Icon,
                Name = ja ? n.Ja : (n.En ?? n.Ja),
                Elements = main.Elements,
                IsAttack = main.IsAttack,
                Tier = main.Tier,
            };
            ById[id] = new MagicSpell { Info = info, Prefab = go, Shared = s, IsSummon = summon, Secondary = true };
            Infos.Add(info);
            return true;
        }

        internal static float DmgSum(HitData.DamageTypes d) =>
            d.m_damage + d.m_blunt + d.m_slash + d.m_pierce + d.m_fire + d.m_frost + d.m_lightning + d.m_poison + d.m_spirit;

        private static MagicElement ElementsOf(string name, ItemDrop.ItemData.SharedData s, List<KeyValuePair<string, string>> hints, List<string> heal)
        {
            string lower = name.ToLowerInvariant();
            foreach (string h in heal) if (lower.Contains(h)) return MagicElement.Heal;
            MagicElement e = MagicElement.None;
            HitData.DamageTypes d = s.m_damages;
            if (d.m_fire > 0f) e |= MagicElement.Fire;
            if (d.m_frost > 0f) e |= MagicElement.Frost;
            if (d.m_lightning > 0f) e |= MagicElement.Lightning;
            if (d.m_poison > 0f) e |= MagicElement.Poison;
            if (d.m_spirit > 0f) e |= MagicElement.Spirit;
            if (e != MagicElement.None) return e;
            // 値に属性が無い元素魔法の品（弾の側がダメージを持つ巻物など）は、名前の語で当てる。召喚（弾が生き物を呼ぶ）には当てない。
            if (s.m_skillType != Skills.SkillType.ElementalMagic || Summons(s.m_attack)) return MagicElement.None;
            if (DmgSum(d) > 0f && !IsScrollShared(s)) return MagicElement.None;   // 打撃だけの杖（巻物を込める杖）は属性なし
            foreach (KeyValuePair<string, string> kv in hints)
                if (lower.Contains(kv.Key.ToLowerInvariant()) && Enum.TryParse(kv.Value, true, out MagicElement m)) return m;
            return MagicElement.None;
        }

        internal static bool Summons(Attack a)
        {
            if (a == null || a.m_attackProjectile == null) return false;
            SpawnAbility sa = a.m_attackProjectile.GetComponent<SpawnAbility>();
            if (sa == null || sa.m_spawnPrefab == null) return false;
            foreach (GameObject p in sa.m_spawnPrefab)
                if (p != null && p.GetComponent<Character>() != null) return true;
            return false;
        }

        private static string TierOf(string name, Dictionary<string, string> ov)
        {
            if (ov.TryGetValue(name, out string t)) return t;
            // 末尾が「Scroll＋数字」（MagicRevamp の I〜VI）は段で決める
            int i = name.LastIndexOf("Scroll", StringComparison.Ordinal);
            if (i >= 0 && i + 7 == name.Length && char.IsDigit(name[name.Length - 1]) && ov.TryGetValue("Scroll" + name[name.Length - 1], out t)) return t;
            if (AutoCaps.WeaponCapOfHash(name.GetStableHashCode(), out _, out string tier, out _) && TierIndex(tier) >= 0) return tier;
            return "不明";
        }

        /// <summary>AutoCaps が段階を決め直した後に呼ぶ（段階の表を取り直す）。</summary>
        public static void Invalidate() { _count = -1; }
    }

    /// <summary>習得の保存（Player.m_customData）。キーは変えない。</summary>
    internal static class MagicBook
    {
        public const string PointsKey = "everheim_magic_pts";     // "id:点,id:点"
        public const string ActiveKey = "everheim_magic_active";  // いま撃つ魔法の ID
        private static float _testSeal;   // 検証用の封印の量（保存しない）

        private static Player _cachePlayer;
        private static string _cacheRaw;
        private static readonly Dictionary<string, float> Cache = new Dictionary<string, float>(StringComparer.Ordinal);

        private static Dictionary<string, float> Load(Player p)
        {
            string raw = null;
            if (p.m_customData != null) p.m_customData.TryGetValue(PointsKey, out raw);
            raw = raw ?? "";
            if (ReferenceEquals(p, _cachePlayer) && raw == _cacheRaw) return Cache;
            Cache.Clear();
            foreach (string part in raw.Split(','))
            {
                int i = part.LastIndexOf(':');
                if (i <= 0) continue;
                if (float.TryParse(part.Substring(i + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
                    Cache[part.Substring(0, i)] = v;
            }
            _cachePlayer = p; _cacheRaw = raw;
            return Cache;
        }

        private static void Save(Player p, Dictionary<string, float> d)
        {
            if (p.m_customData == null) return;
            var sb = new StringBuilder();
            foreach (KeyValuePair<string, float> kv in d)
            {
                if (sb.Length > 0) sb.Append(',');
                sb.Append(kv.Key).Append(':').Append(kv.Value.ToString("0.##", CultureInfo.InvariantCulture));
            }
            string raw = sb.ToString();
            p.m_customData[PointsKey] = raw;
            _cachePlayer = p; _cacheRaw = raw;
        }

        public static float Points(Player p, string id)
        {
            if (p == null || string.IsNullOrEmpty(id)) return 0f;
            return Load(p).TryGetValue(id, out float v) ? Mathf.Min(v, MagicConfig.LearnPointsNow) : 0f;
        }

        public static bool IsLearned(Player p, string id)
        {
            if (p == null || string.IsNullOrEmpty(id)) return false;
            return Load(p).TryGetValue(id, out float v) && v + 1e-3f >= MagicConfig.LearnPointsNow;
        }

        /// <summary>習得点を足す。習得に届いた瞬間なら true。</summary>
        public static bool AddPoints(Player p, string id, float amount)
        {
            if (p == null || string.IsNullOrEmpty(id) || amount <= 0f) return false;
            Dictionary<string, float> d = Load(p);
            d.TryGetValue(id, out float v);
            float need = MagicConfig.LearnPointsNow;
            if (v + 1e-3f >= need) return false;
            float nv = Mathf.Min(need, v + amount);
            d[id] = nv;
            Save(p, d);
            MagicApi.RaisePointsChanged(id);
            return nv + 1e-3f >= need;
        }

        public static void SetPoints(Player p, string id, float value)
        {
            if (p == null || string.IsNullOrEmpty(id)) return;
            Dictionary<string, float> d = Load(p);
            if (value <= 0f) d.Remove(id); else d[id] = value;
            Save(p, d);
            if (GetActive(p) == id && !IsLearned(p, id)) SetActive(p, "");
            MagicApi.RaisePointsChanged(id);
            MagicApi.RaiseChanged();
        }

        public static string GetActive(Player p)
        {
            if (p == null || p.m_customData == null) return "";
            return p.m_customData.TryGetValue(ActiveKey, out string v) && v != null ? v : "";
        }

        public static void SetActive(Player p, string id)
        {
            if (p == null || p.m_customData == null) return;
            if (string.IsNullOrEmpty(id)) p.m_customData.Remove(ActiveKey);
            else p.m_customData[ActiveKey] = id;
            MagicCast.InvalidateCurrent();   // 選んだ直後の Current が古い値を返さないように
        }

        /// <summary>検証用に決めた封印の量（everheim_magic seal・devcommands の間だけ）。0＝決めていない＝詠唱で決まる（2026-11-30）。</summary>
        public static float SealAmount(Player p) => Terminal.m_cheat ? _testSeal : 0f;

        public static void SetSealAmount(Player p, float v) { _testSeal = Terminal.m_cheat ? Mathf.Max(0f, v) : 0f; }
    }

    /// <summary>キャラクターが入ったら、画面へ「変わった」を知らせる。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class Magic_Player_OnSpawned
    {
        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            try
            {
                MagicSpells.Ensure();
                int learned = MagicApi.Learned(__instance).Count;
                Plugin.Log.LogInfo($"{MagicConfig.Tag} キャラクターが入った: 習得 {learned}／{MagicSpells.All().Count}・選んでいる魔法「{MagicBook.GetActive(__instance)}」・召喚コスト {MagicSummon.CostUsed(__instance)}/{MagicSummon.Capacity(__instance)}");
                MagicApi.RaiseChanged();
            }
            catch (Exception e) { FirstN.Log("magic_spawned", 3, $"{MagicConfig.Tag} 入ったときの処理で落ちた: {e.Message}"); }
        }
    }
}
