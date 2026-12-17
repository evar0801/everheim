using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 防御を「物理の防御」と「魔法防御」に分ける（節 `366_MagicDefense`・2026-11-27）。
    ///
    /// 作者の言葉:「今現在の防御力を、刺し斬り叩き3つの物理防御力と、それ以外の属性系魔法の魔法防御力の二つに分けるようにしたい。
    /// 従来の防御力は変えなくていい。しかしそれは全て物理に影響を及ぼすだけにしたい。魔法系は後から追加する魔法防御力を持つ装備(魔法modの装備群が高い耐性を持つ)
    /// じゃないと火や氷、霊や雷もろもろなどがダメージが全然カットされないようにしたい。ていうか初期は0。
    /// このステータスの実装と、すべての魔法系の装備の防御力と同じ数をとりあえず魔法防御力として足すようにしてほしい。」
    ///
    /// ── バニラ（refs/post1.0_build26870846 の assembly_valheim を ilspycmd で読んだ）──
    ///   Character.RPC_Damage: … ApplyResistance（耐性・弱点の倍率）→ プレイヤーなら hit.ApplyArmor(GetBodyArmor()) → 炎・毒・霊を持続へ回す。
    ///   HitData.ApplyArmor(ac) → DamageTypes.ApplyArmor(ac): 叩き+斬り+刺し+炎+氷+雷+毒+霊+nonPlayer の合計 T に
    ///     ApplyArmor(T, ac)（ac &lt; T/2 なら T−ac、そうでなければ T²/(4ac)）を当て、同じ割合で全種類を縮める。伐採・採掘・m_damage は防御の外。
    ///   持続（燃える・毒）は防御を当てた後の値から作られるので、ここ1か所で持続にも効く。
    /// ── ここでやること ──
    ///   プレイヤーが受ける当たりだけ、2つの山に分けて同じ式を別々に当てる:
    ///     物理の山 = 叩き+斬り+刺し+nonPlayer   ← 従来の防御（GetBodyArmor。値はそのまま）
    ///     魔法の山 = 炎+氷+雷+毒+霊             ← 魔法防御（魔法の服の防御の合計。ほかは 0 ＝そのまま通る）
    ///   耐性・弱点の倍率、盾の受け、伐採・採掘は本体のまま。
    /// ── 2026-12-06 式を割合型へ替えた（docs/design/defense_ratio_formula.md）──
    ///   作者の言葉:「単純に式を変えたい。アステリオス計算式とまではいかなくても分かりやすく、なおかつ数値が高いとちゃんと大技に対しても実感できる仕組みが良い。
    ///   状態異常も、もっと火力通るようにしたいので、防御力を、物理防御力と魔法防御力で分けて考えよう。」
    ///   受けるダメージ ＝ ダメージ × K ÷ (K ＋ 防御)（K 既定 50＝防御50で半分・100で3分の1）。割合はダメージの大きさによらないので、大技にも同じ割合で効く。
    ///   氷・雷は魔法防御を全部、炎・毒・霊（持続へ回る3つ）は魔法防御 × DotShare（既定 0.5）で受ける。K ≤ 0 で前の式（バニラの引き算と2乗・山の合計）に戻る。
    ///   当たりの判定は受けた本人の端末（RPC_Damage の持ち主）で走るので、入り切りと値はサーバーが配る（ServerConfig `mdfOn` ほか）。
    /// </summary>
    internal static class MagicDefenseConfig
    {
        public const string Section = "366_MagicDefense";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> Rate;
        public static ConfigEntry<string> Prefixes;
        public static ConfigEntry<string> ExtraNames;
        public static ConfigEntry<float> ArmorShare;
        public static ConfigEntry<float> MagicBonus;
        public static ConfigEntry<float> K;
        public static ConfigEntry<float> DotShare;
        public static ConfigEntry<float> GuardShare;
        public static ConfigEntry<float> GuardDelay;
        public static ConfigEntry<float> GuardRegen;

        public const string DefaultPrefixes = "BMR_,RDM_,EH_Healer_";

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、プレイヤーが受ける当たりの防御を2つに分ける。従来の防御は叩き・斬り・刺しだけを減らし、炎・氷・雷・毒・霊は魔法防御だけが減らす。false でバニラ（防御が全部を減らす）。");
            Rate = config.Bind(Section, "Rate", 1f,
                "魔法の服の防御に掛けて魔法防御にする倍率。1 で防御と同じ数。");
            Prefixes = config.Bind(Section, "Prefixes", DefaultPrefixes,
                "魔法の服と見なす prefab 名の頭（カンマ区切り）。兜・胴・脚・肩のうち、これで始まる物が魔法防御を持つ。");
            ExtraNames = config.Bind(Section, "ExtraNames", "",
                "魔法の服と見なす prefab 名の追加（カンマ区切り）。図の「魔法」の群に載る物（MagicDefenseNames.cs）には最初から入っている。");
            // 2026-11-27 友人「この仕様だと魔法防御上がらんからタンク役でも魔法受けたら全裸と同じ…すでにある装備に魔法防御力を付けるかしたほうがいい」。
            // 既定 0 は作者の決めた形（魔法の服だけが魔法防御を持つ）のまま。値を入れると、魔法の服でない兜・胴・脚・肩の防御 × この割合も魔法防御に足す。
            ArmorShare = config.Bind(Section, "ArmorShare", 0f, new ConfigDescription(
                "魔法の服でない兜・胴・脚・肩の防御のうち、魔法防御にも数える割合。0 で数えない（魔法の服だけ）。0.5 なら防御の半分。",
                new AcceptableValueRange<float>(0f, 1f)));
            // 2026-11-27 作者「魔法系の服は物理装備の物理防御力並みに魔法防御力を高くしよう。物理は決めていた設計通りに。」
            // 魔法の服の物理の防御は V-748 の段（8→14→20→26→32→38）で、同じ段の普通の鎧の基準（14→20→26→32→38→44）よりちょうど 6 低い。
            // 兜・胴・脚に 1 部位 +6 を魔法防御だけへ足すと、どの段・どの品質でも魔法防御＝その段の普通の鎧の基準になる（肩＝マントには足さない）。
            MagicBonus = config.Bind(Section, "MagicBonus", 6f, new ConfigDescription(
                "魔法の服の兜・胴・脚 1 部位ごとに、魔法防御だけへ足す数（物理の防御は変えない）。6 で、魔法防御が同じ段の普通の鎧の基準と同じになる。0 で足さない。",
                new AcceptableValueRange<float>(0f, 100f)));
            // 2026-12-06 作者「単純に式を変えたい…数値が高いとちゃんと大技に対しても実感できる仕組みが良い」（推奨で K=50・DotShare=0.5・作者未決裁）
            K = config.Bind(Section, "K", 50f, new ConfigDescription(
                "受けるダメージ ＝ ダメージ × K ÷ (K ＋ 防御)。物理の防御と魔法防御のどちらにも使う。50 で防御50が半分・100が3分の1。0 で前の式（バニラの引き算と2乗）に戻す。",
                new AcceptableValueRange<float>(0f, 1000f)));
            DotShare = config.Bind(Section, "DotShare", 0.5f, new ConfigDescription(
                "炎・毒・霊（燃える・毒・霊の持続へ回る3つ）に効かせる魔法防御の割合。1 で氷・雷と同じだけ効く。0.5 で半分だけ効き、状態異常が通りやすい。",
                new AcceptableValueRange<float>(0f, 1f)));
            // 2026-12-06 作者「推奨①の防御力の一部をHPみたいにするの面白い案だと思う。採用で。」（守りの層・GuardLayer.cs。値は推奨・作者未決裁）
            // 防御を分ける（作者の「防御力の一部をHPみたいに」）: 割合の式に効く防御 ＝ 防御 × (1 − この割合)、守りの最大 ＝ 防御 × この割合。
            // 0.3 は比べる表（docs/design/defense_ratio_formula.md §5）で、代表の敵の3連撃で受ける量が守りなしとほぼ同じになる値。
            GuardShare = config.Bind(Section, "GuardShare", 0.3f, new ConfigDescription(
                "物理の防御のうち、守りの層に回す割合。守りの最大 ＝ 防御 × この割合、割合の式に効く防御 ＝ 防御 × (1 − この割合)。守りは割合の式の後に、叩き・斬り・刺しだけを先に吸う（炎・氷・雷・毒・霊は吸わない）。0 で守りの層を付けない（防御は全部割合の式へ）。",
                new AcceptableValueRange<float>(0f, 1f)));
            GuardDelay = config.Bind(Section, "GuardDelay", 3f, new ConfigDescription(
                "最後に叩き・斬り・刺しを受けてから、守りが戻り始めるまでの秒。",
                new AcceptableValueRange<float>(0f, 30f)));
            GuardRegen = config.Bind(Section, "GuardRegen", 0.2f, new ConfigDescription(
                "戻り始めた後、毎秒戻る量（守りの最大に対する割合）。着ている兜・胴・脚・肩の歩く速さの補正の合計で 1＋合計 倍（下限 0.5 倍）にする。",
                new AcceptableValueRange<float>(0f, 1f)));
            // 2026-12-06 作者「耐性系も、乗算なら全部%落としてほしい。50%っておかしいでしょ。」（ResistSum.cs・同じ節に置く）
            ResistSum.Bind(config, Section);
            ServerConfig.Register("mdfGs", () => GuardShare.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("mdfGd", () => GuardDelay.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("mdfGr", () => GuardRegen.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("mdfK", () => K.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("mdfDot", () => DotShare.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("mdfOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("mdfRate", () => Rate.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("mdfBonus", () => MagicBonus.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("mdfShare", () => ArmorShare.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("mdfPre", () => Prefixes.Value ?? "");
            ServerConfig.Register("mdfX", () => ExtraNames.Value ?? "");
        }

        internal static bool On() => Enabled != null && ServerConfig.GetString("mdfOn", Enabled.Value ? "1" : "0") == "1";
        internal static float GetRate() => Rate == null ? 1f : Mathf.Max(0f, ServerConfig.GetFloat("mdfRate", Rate.Value));
        internal static float GetBonus() => MagicBonus == null ? 0f : Mathf.Max(0f, ServerConfig.GetFloat("mdfBonus", MagicBonus.Value));
        internal static float GetShare() => ArmorShare == null ? 0f : Mathf.Clamp01(ServerConfig.GetFloat("mdfShare", ArmorShare.Value));
        internal static float GetK() => K == null ? 50f : Mathf.Max(0f, ServerConfig.GetFloat("mdfK", K.Value));
        internal static float GetDotShare() => DotShare == null ? 0.5f : Mathf.Clamp01(ServerConfig.GetFloat("mdfDot", DotShare.Value));
        internal static float GetGuardShare() => GuardShare == null ? 0f : Mathf.Clamp01(ServerConfig.GetFloat("mdfGs", GuardShare.Value));

        /// <summary>割合の式に効く物理の防御（守りの層に回した分を引く。守りが付くのは手元のプレイヤーで、割合型の式のときだけ）。</summary>
        internal static float RatioArmor(float armor, bool guarded) => guarded && GetK() > 0f ? MagicDefense.RatioArmor(armor, GetGuardShare()) : armor;
        internal static float GetGuardDelay() => GuardDelay == null ? 3f : Mathf.Max(0f, ServerConfig.GetFloat("mdfGd", GuardDelay.Value));
        internal static float GetGuardRegen() => GuardRegen == null ? 0.2f : Mathf.Max(0f, ServerConfig.GetFloat("mdfGr", GuardRegen.Value));
        internal static string GetPrefixes() => Prefixes == null ? DefaultPrefixes : ServerConfig.GetString("mdfPre", Prefixes.Value ?? "");
        internal static string GetExtra() => ExtraNames == null ? "" : ServerConfig.GetString("mdfX", ExtraNames.Value ?? "");
    }

    internal static class MagicDefense
    {
        public const string Tag = "[MagicDefense]";

        // ── 判断（ゲームの外で呼べる純粋な関数。tools/offline_check/PatchAll/ValueCheck.cs が全部の組み合わせで試す）──

        /// <summary>防御による減らし方。ゲームの防具の計算（HitData.DamageTypes.ApplyArmor）と同じ値になるよう作った（THIRD_PARTY_NOTICES.md）。
        /// 防御が攻撃の半分に届かないうちは差し引き、届いたら攻撃の二乗に比例して小さくする。</summary>
        public static float Reduce(float dmg, float ac)
        {
            if (ac <= 0f || dmg <= 0f) return dmg;
            return 2f * ac < dmg ? dmg - ac : Falloff(dmg, ac);
        }

        /// <summary>防御が攻撃の半分以上のとき: 攻撃 × 攻撃 ÷ (4 × 防御)。この枝では割合が 0.5 以下なので上限で切らなくてよい。</summary>
        static float Falloff(float dmg, float ac)
        {
            float share = dmg / (4f * ac);
            return share * dmg;
        }

        /// <summary>割合型の式: 受けるダメージの割合 ＝ K ÷ (K ＋ 防御)。ダメージの大きさによらない。防御 0 なら 1。</summary>
        public static float Ratio(float def, float k)
        {
            if (def <= 0f || k <= 0f) return 1f;
            return k / (k + def);
        }

        /// <summary>防御を分けたときの、割合の式に効く防御 ＝ 防御 × (1 − share)。</summary>
        public static float RatioArmor(float armor, float share) => armor * (1f - Mathf.Clamp01(share));

        /// <summary>物理の山の割合（叩き・斬り・刺し・nonPlayer に掛ける）。k ≤ 0 なら前の式（山の合計にバニラの式）。</summary>
        public static float PhysicalRatio(float blunt, float slash, float pierce, float nonPlayer, float armor, float k)
        {
            if (k > 0f) return Ratio(armor, k);
            float t = blunt + slash + pierce + nonPlayer;
            return t <= 0f || armor <= 0f ? 1f : Reduce(t, armor) / t;
        }

        /// <summary>前の式の魔法の山の割合（炎・氷・雷・毒・霊の合計にバニラの式。k ≤ 0 のときだけ使う）。</summary>
        public static float MagicRatioOld(float fire, float frost, float lightning, float poison, float spirit, float mdef)
        {
            float t = fire + frost + lightning + poison + spirit;
            return t <= 0f || mdef <= 0f ? 1f : Reduce(t, mdef) / t;
        }

        /// <summary>氷・雷の割合（魔法防御を全部効かせる）。</summary>
        public static float MagicRatio(float mdef, float k) => Ratio(mdef, k);

        /// <summary>炎・毒・霊の割合（持続へ回る3つ。魔法防御 × dotShare だけ効かせる）。</summary>
        public static float DotRatio(float mdef, float k, float dotShare) => Ratio(mdef * Mathf.Clamp01(dotShare), k);

        /// <summary>当たりのダメージを2つの山に分けて減らす（RPC_Damage の中の ApplyArmor の代わり）。</summary>
        public static void Split(ref HitData.DamageTypes d, float armor, float mdef, float k, float dotShare)
        {
            float p = PhysicalRatio(d.m_blunt, d.m_slash, d.m_pierce, d.m_nonPlayer, armor, k);
            float m, dot;
            if (k > 0f) { m = MagicRatio(mdef, k); dot = DotRatio(mdef, k, dotShare); }
            else m = dot = MagicRatioOld(d.m_fire, d.m_frost, d.m_lightning, d.m_poison, d.m_spirit, mdef);
            d.m_blunt *= p; d.m_slash *= p; d.m_pierce *= p; d.m_nonPlayer *= p;
            d.m_frost *= m; d.m_lightning *= m;
            d.m_fire *= dot; d.m_poison *= dot; d.m_spirit *= dot;
        }

        public static void Split(ref HitData.DamageTypes d, float armor, float mdef)
            => Split(ref d, armor, mdef, MagicDefenseConfig.GetK(), MagicDefenseConfig.GetDotShare());

        /// <summary>prefab 名が魔法の服か（頭の一致・図の群の名前・追加の名前）。</summary>
        public static bool IsMagicName(string prefab, string prefixes, string extra)
        {
            if (string.IsNullOrEmpty(prefab)) return false;
            foreach (string raw in (prefixes ?? "").Split(','))
            {
                string s = raw.Trim();
                if (s.Length > 0 && prefab.StartsWith(s, StringComparison.Ordinal)) return true;
            }
            if (RouteSet.Contains(prefab)) return true;
            foreach (string raw in (extra ?? "").Split(','))
                if (raw.Trim() == prefab) return true;
            return false;
        }

        /// <summary>
        /// 図に載らない魔法の品（2026-11-27 検証役の指摘）。図の札は一式の代表（兜・胴・脚とマント）だけなので、
        /// Wizardry の肩と額冠・極北の魔導士の外套・ドルイドの一式が MagicDefenseNames から落ちる。
        /// 見つけ方: 実測の表（docs/research/gear_stats_1.0.md）で、魔法の作業台で作る・魔法のスキルが付く防具のうち、見分けに入らない物。
        /// 羽の外套・アスクスヴィンの外套（魔術台で作るだけ）と格闘の一式（shawfire・shawfrost）は魔法の服に数えない。
        /// </summary>
        internal static readonly string[] OffRoutes =
        {
            "CapeSpellslinger_Blackforest_TW", "CapeSpellslinger_Swamp_TW", "CapeSpellslinger_Mountain_TW", "CapeSpellslinger_Plains_TW", "CapeSpellslinger_Mistlands_TW",
            "CapeDeepNorthMage", "druidchest", "druidhelm", "druidlegs",
        };

        private static HashSet<string> BuildRouteSet()
        {
            var set = new HashSet<string>(MagicDefenseNames.FromRoutes, StringComparer.Ordinal);
            foreach (string n in OffRoutes) set.Add(n);
            // Wizardry の額冠（素の5つと、魔導士のセットに入る4種×5段）
            foreach (string metal in new[] { "Bronze", "Iron", "Silver", "BM", "Carapace" })
            {
                set.Add("HelmetCirclet" + metal + "_TW");
                foreach (string kind in new[] { "Elemental", "Hunter", "Sneak", "Stamina" }) set.Add("HelmetCirclet" + metal + "_" + kind + "_TW");
            }
            return set;
        }

        private static readonly HashSet<string> RouteSet = BuildRouteSet();

        // ── ゲームの物に触る所 ──

        /// <summary>兜・胴・脚・肩か（GetBodyArmor が数える枠）。</summary>
        public static bool IsArmorSlot(ItemDrop.ItemData item)
        {
            if (item?.m_shared == null) return false;
            var t = item.m_shared.m_itemType;
            return t == ItemDrop.ItemData.ItemType.Helmet || t == ItemDrop.ItemData.ItemType.Chest
                || t == ItemDrop.ItemData.ItemType.Legs || t == ItemDrop.ItemData.ItemType.Shoulder;
        }

        public static string PrefabOf(ItemDrop.ItemData item)
        {
            if (item == null) return null;
            if (item.m_dropPrefab != null) return item.m_dropPrefab.name;
            return null;
        }

        public static bool IsMagic(ItemDrop.ItemData item)
            => IsArmorSlot(item) && IsMagicName(PrefabOf(item), MagicDefenseConfig.GetPrefixes(), MagicDefenseConfig.GetExtra());

        /// <summary>1つの品の魔法防御（品質込みの防御 × 倍率）。魔法の服でなければ 防御 × ArmorShare（既定 0）。</summary>
        public static float OfItem(ItemDrop.ItemData item, int quality, float worldLevel)
        {
            if (IsMagic(item))
            {
                ItemDrop.ItemData.ItemType t = item.m_shared.m_itemType;
                bool body = t == ItemDrop.ItemData.ItemType.Helmet || t == ItemDrop.ItemData.ItemType.Chest || t == ItemDrop.ItemData.ItemType.Legs;
                return item.GetArmor(quality, worldLevel) * MagicDefenseConfig.GetRate() + (body ? MagicDefenseConfig.GetBonus() : 0f);
            }
            float share = MagicDefenseConfig.GetShare();
            return share > 0f && IsArmorSlot(item) ? item.GetArmor(quality, worldLevel) * share : 0f;
        }

        public static float OfItem(ItemDrop.ItemData item) => item == null ? 0f : OfItem(item, item.m_quality, item.m_worldLevel);

        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> Chest = AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_chestItem");
        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> Legs = AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_legItem");
        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> Helmet = AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_helmetItem");
        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> Shoulder = AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_shoulderItem");

        internal static ItemDrop.ItemData ChestOf(Humanoid h) => h == null ? null : Chest(h);
        internal static ItemDrop.ItemData LegsOf(Humanoid h) => h == null ? null : Legs(h);
        internal static ItemDrop.ItemData HelmetOf(Humanoid h) => h == null ? null : Helmet(h);
        internal static ItemDrop.ItemData ShoulderOf(Humanoid h) => h == null ? null : Shoulder(h);

        /// <summary>着ている魔法の服の魔法防御の合計（GetBodyArmor と同じ4つの枠）。切ってあるときも表示用に数える。</summary>
        public static float Of(Player p)
        {
            if (p == null) return 0f;
            return OfItem(Chest(p)) + OfItem(Legs(p)) + OfItem(Helmet(p)) + OfItem(Shoulder(p));
        }

        // ── 当たりの文脈（RPC_Damage の中で、受け手がプレイヤーかどうか）──
        // 0 = 文脈なし（RPC_Damage の外）、1 = プレイヤーが受けている、2 = プレイヤー以外が受けている
        [ThreadStatic] internal static int _ctx;
        [ThreadStatic] internal static float _ctxMdef;
        [ThreadStatic] internal static bool _ctxLocal;   // 受け手が手元のプレイヤー（守りの層を当てる）
        [ThreadStatic] internal static Character _ctxChar;   // 受け手（耐性の足し算 ResistSum が出どころを数える）
        private static int _applied;

        /// <summary>試験用: 文脈を置く（ValueCheck が本物の HitData.ApplyArmor を通すときに使う）。守りの層は当てない。</summary>
        public static void TestArm(int ctx, float mdef) { _ctx = ctx; _ctxMdef = mdef; _ctxLocal = false; _ctxChar = null; }

        /// <summary>試験用: 受け手 c がプレイヤーとして受ける文脈を置く（耐性の足し算の APIテスト）。</summary>
        public static void TestArmChar(int ctx, Character c) { _ctx = ctx; _ctxChar = c; _ctxLocal = false; _ctxMdef = 0f; }

        /// <summary>試験用: 手元のプレイヤーが守り guard を持って受ける文脈を置く。</summary>
        public static void TestArmGuard(int ctx, float mdef, float guard) { _ctx = ctx; _ctxMdef = mdef; _ctxLocal = true; GuardLayer.Guard = guard; GuardLayer.Fresh = false; }

        public static float TestGuard() => GuardLayer.Guard;

        internal static bool TryApply(HitData hit, float ac)
        {
            if (hit == null) return true;
            float mdef;
            bool local = _ctxLocal;
            if (_ctx == 1) mdef = _ctxMdef;
            else if (_ctx == 2) return true;
            else
            {
                // RPC_Damage の外で `hit.ApplyArmor(c.GetBodyArmor())` と呼ぶ所（FireShamanLook の火炎放射の小さな当たり）:
                // 自分の防御と同じ数なら自分が受けている当たりとみなす。
                Player me = Player.m_localPlayer;
                if (me == null || Mathf.Abs(me.GetBodyArmor() - ac) > 0.01f) return true;
                mdef = Of(me);
                local = true;
                if (ac <= 0f && mdef <= 0f && GuardLayer.Guard <= 0f) return true;   // 防御も魔法防御も 0: 本体のまま（防御 0 でも魔法防御があれば分けて当てる）
            }
            float s0 = hit.m_damage.m_slash, f0 = hit.m_damage.m_fire;
            bool guarded = local && MagicDefenseConfig.GetGuardShare() > 0f;
            Split(ref hit.m_damage, MagicDefenseConfig.RatioArmor(ac, guarded), mdef);   // 守りに回した分は割合の式から外す
            MagicDefenseProbe.Check(s0, f0, ac, mdef, hit.m_damage.m_slash, hit.m_damage.m_fire);
            if (guarded) GuardLayer.AbsorbHit(ref hit.m_damage);   // 割合の後に、物理の山だけ守りが吸う
            if (_applied < 3)
            {
                _applied++;
                Plugin.Log.LogInfo($"{Tag} MDEF_SPLIT armor={ServerConfig.Num(ac)} mdef={ServerConfig.Num(mdef)}");
            }
            return false;
        }
    }

    /// <summary>受け手がプレイヤーかを、RPC_Damage の間だけ覚える（入れ子に備えて前の値を戻す）。</summary>
    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    internal static class MagicDefense_RpcDamage
    {
        internal struct Saved { public int Ctx; public float Mdef; public bool Local; public Character Char; }

        [HarmonyPriority(Priority.First)]
        private static void Prefix(Character __instance, out Saved __state)
        {
            __state = new Saved { Ctx = MagicDefense._ctx, Mdef = MagicDefense._ctxMdef, Local = MagicDefense._ctxLocal, Char = MagicDefense._ctxChar };
            try
            {
                MagicDefense._ctxLocal = false;
                MagicDefense._ctxChar = __instance;
                if (__instance == null || !MagicDefenseConfig.On()) { MagicDefense._ctx = 0; return; }
                if (__instance is Player p) { MagicDefense._ctx = 1; MagicDefense._ctxMdef = MagicDefense.Of(p); MagicDefense._ctxLocal = ReferenceEquals(p, Player.m_localPlayer); }
                else MagicDefense._ctx = 2;
            }
            catch (Exception e) { MagicDefense._ctx = 0; FirstN.Log("mdf.ctx", 3, MagicDefense.Tag + " 文脈を置くところで落ちた: " + e.Message); }
        }

        private static Exception Finalizer(Exception __exception, Saved __state)
        {
            MagicDefense._ctx = __state.Ctx;
            MagicDefense._ctxMdef = __state.Mdef;
            MagicDefense._ctxLocal = __state.Local;
            MagicDefense._ctxChar = __state.Char;
            return __exception;
        }
    }

    /// <summary>プレイヤーが受ける当たりでは、防御を2つの山に分けて当てる。</summary>
    [HarmonyPatch(typeof(HitData), nameof(HitData.ApplyArmor), new[] { typeof(float) })]
    internal static class MagicDefense_ApplyArmor
    {
        private static bool Prefix(HitData __instance, float ac)
        {
            try
            {
                if (MagicDefense._ctx == 0 && !MagicDefenseConfig.On()) return true;
                return MagicDefense.TryApply(__instance, ac);
            }
            catch (Exception e) { FirstN.Log("mdf.apply", 3, MagicDefense.Tag + " 防御を分けるところで落ちた（バニラで当てる）: " + e.Message); return true; }
        }
    }

    /// <summary>魔法の服の説明の窓に、魔法防御の行を足す（防御の行のすぐ下）。</summary>
    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetTooltip),
        new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool) })]
    internal static class MagicDefense_Tooltip
    {
        // EpicLoot・SecondaryAttacks の後置き（優先度 0）が説明の窓を組み直した後に足す（offline_check --others の地図で見た）。ModSlots（-1000）よりは前。
        [HarmonyPriority(-500)]
        private static void Postfix(ItemDrop.ItemData item, int qualityLevel, float worldLevel, ref string __result)
        {
            try
            {
                if (__result == null || !MagicDefenseConfig.On() || !MagicDefense.IsMagic(item)) return;
                __result = MagicDefenseUi.InsertTooltipLine(__result, MagicDefense.OfItem(item, qualityLevel, worldLevel), MagicDefenseUi.EitrHex());
            }
            catch (Exception e) { FirstN.Log("mdf.tip", 3, MagicDefense.Tag + " 説明の窓で落ちた: " + e.Message); }
        }
    }

    /// <summary>
    /// everheim_mdef [status|hit &lt;斬り&gt; &lt;炎&gt; [#名前]]（起動の試験の台本 tools/e2e/magic_defense.txt が使う）。
    /// hit: 自分に本物の Character.Damage の道で当てる。防御を当てる所で、届いた斬りと炎が「斬りは防御だけ・炎は魔法防御だけ」で減ったかを、
    /// ゲーム本体の HitData.DamageTypes.ApplyArmor（静的）で別に出した値と比べて `MDEF_PROBE_PASS_名前`／`MDEF_PROBE_FAIL_名前` をログへ出す（印は英字1語）。
    /// </summary>
    internal static class MagicDefenseProbe
    {
        private static string _mark;
        private static float _armor, _mdef;

        internal static void Check(float slashIn, float fireIn, float ac, float mdef, float slashOut, float fireOut)
        {
            if (_mark == null) return;
            string mark = _mark; _mark = null;
            // 見本: 斬りは防御だけ、炎は魔法防御 × DotShare だけで、割合型の式（K ≤ 0 ならバニラの式を山ごと）
            float k = MagicDefenseConfig.GetK(), dsh = MagicDefenseConfig.GetDotShare();
            float wantS = k > 0f ? slashIn * MagicDefense.Ratio(MagicDefenseConfig.RatioArmor(ac, MagicDefenseConfig.GetGuardShare() > 0f), k) : slashIn > 0f && ac > 0f ? HitData.DamageTypes.ApplyArmor(slashIn, ac) : slashIn;
            float wantF = k > 0f ? fireIn * MagicDefense.DotRatio(mdef, k, dsh) : fireIn > 0f && mdef > 0f ? HitData.DamageTypes.ApplyArmor(fireIn, mdef) : fireIn;
            bool ok = Mathf.Abs(wantS - slashOut) < 0.01f && Mathf.Abs(wantF - fireOut) < 0.01f
                      && Mathf.Abs(ac - _armor) < 0.01f && Mathf.Abs(mdef - _mdef) < 0.01f;
            Plugin.Log.LogInfo($"MDEF_PROBE_{(ok ? "PASS" : "FAIL")}_{mark} armor={ServerConfig.Num(ac)}(want {ServerConfig.Num(_armor)}) mdef={ServerConfig.Num(mdef)}(want {ServerConfig.Num(_mdef)}) " +
                               $"slash {ServerConfig.Num(slashIn)}->{ServerConfig.Num(slashOut)}(want {ServerConfig.Num(wantS)}) fire {ServerConfig.Num(fireIn)}->{ServerConfig.Num(fireOut)}(want {ServerConfig.Num(wantF)})");
        }

        internal static void Install()
        {
            new Terminal.ConsoleCommand("everheim_mdef", "[status|hit <斬り> <炎> [#名前]] 防御と魔法防御（自分に当てて、防御を当てる所の値をログへ）", args =>
            {
                Player p = Player.m_localPlayer;
                if (p == null) { args.Context.AddString("プレイヤーがいない"); return; }
                string sub = args.Length > 1 ? args[1].ToLowerInvariant() : "status";
                string mark = "";
                for (int i = 1; i < args.Length; i++) if (args[i].StartsWith("#")) mark = args[i].Substring(1);
                if (mark.Length == 0) mark = "x";
                float armor = p.GetBodyArmor(), mdef = MagicDefense.Of(p);
                if (sub == "hit")
                {
                    float sl = args.Length > 2 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float a) ? a : 40f;
                    float fi = args.Length > 3 && float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float b) ? b : 40f;
                    _mark = mark; _armor = armor; _mdef = mdef;
                    var hit = new HitData();
                    hit.m_damage.m_slash = sl; hit.m_damage.m_fire = fi;
                    hit.m_point = p.GetCenterPoint();
                    hit.m_dir = -p.transform.forward;
                    hit.m_hitType = HitData.HitType.EnemyHit;
                    p.Damage(hit);
                    Plugin.Log.LogInfo($"MDEF_HIT_{mark} sent slash={ServerConfig.Num(sl)} fire={ServerConfig.Num(fi)}");
                    return;
                }
                string line = $"MDEF_STATUS_{mark} MDEF_{(mdef > 0f ? "HAS" : "NONE")}_{mark} on={(MagicDefenseConfig.On() ? 1 : 0)} armor={ServerConfig.Num(armor)} mdef={ServerConfig.Num(mdef)}";
                Plugin.Log.LogInfo(line);
                args.Context.AddString(line);
            });
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    internal static class MagicDefense_InitTerminal
    {
        private static void Postfix()
        {
            try { MagicDefenseProbe.Install(); }
            catch (Exception e) { FirstN.Log("mdf.cmd", 3, MagicDefense.Tag + " コマンドの登録で落ちた: " + e.Message); }
        }
    }
}
