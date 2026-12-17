using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 魔法の服の4軸（2026-11-27）。剣術・重装／剣術・軽装と同じ形で、軸ごとに1つのセット効果の名前を全部の段に並べる。
    ///   作者の言葉（逐語）:「魔法modの全装備の段を剣術みたいに綺麗な段になるようにしたい。」
    ///   「軸は既存の3つ+1あって、artifactに書いてあるのだけど、万能型と止まっているときの火力特化型と回復型と血魔法型です。
    ///    学習速度を上げる緑の副系統以外で、各段に空きが生まれることのないようにゲームの数値とartifactの数値を変更していってほしい。
    ///    他の近接軸みたいに軸となるセット効果を先に決めるとやりやすいかもね。」
    ///
    ///   軸と服（黒い森〜灰の地の6段・兜／胴／脚の3部位でセット。マントは同じセットに入るが数に要らない）:
    ///     万能＝BMR の6組（根織り→影葉→霜牙→秘術織り→スカラベ→業火織り）。セット効果は元から無いので、ここで作る。
    ///     火力＝魔導士の一式5組とレイス（FirepowerSet・BlackForestLines が中身を持つ。ここは防御と名前の並びだけ）。
    ///     回復＝Vikings Magic の癒し手（山＝聖別・霧の地＝大司祭）と、写しで足した4組（HealerLine: 黒い森・沼・平地・灰の地）。
    ///     血＝Vikings Magic のローブ6組（ルーン→荒れ野→冬→秘術師→妖術師→大賢者）。
    ///   修練士の装束（緑の副系統・InitiateSet）は4軸とも黒い森の分かれ道で、ここでは触らない。
    ///
    ///   セット効果（段で伸びる +N は魔導士の一式と同じ 15・20・25・30・35・40）:
    ///     魔術・万能: 属性魔法と血の魔法 +N の半分・魔法のエイトルの消費 −15%（品ごとのエイトルと再生は元のまま）
    ///     魔術・火力: 属性魔法と血の魔法 +N・止まっている間のスキルと詠唱の速さ（属性の耐性は 2026-12-06 に外した・FirepowerSet）
    ///     魔術・回復: 回復の魔法のスキル +N・回復の魔法の詠唱の速さ +50%（動いていても）・体力とスタミナとエイトルの再生 ×1.30〜1.55・与えるダメージ −50%
    ///     魔術・血:   血の魔法 +N・エイトルが足りない分を体力で払って撃てる（エイトル1＝体力2・払った後に最大体力の 20% が残るときだけ）・魔法で与えたダメージの 5% を吸う
    ///   防御（作った時の1部位）: 黒い森 2・沼 8・山 14・平地 20・霧の地 26・灰の地 32、1段ごとに +2（最大品質4で +6＝前の段の最大が次の段の作った時）。
    ///     分かれ道の霜巨人（霧の地 26）・エイトル織り（霧の地 26）・エンブラ（灰の地 32）も同じ並び。
    ///   作り方: 4軸とも、前の段の同じ部位を1つ素材に食う（火力は GearRoutes ⑥ が前から持つ）。
    /// 足し方は MagicTuning（実効スキルも詠唱の速さも足し算）。呼ぶのは GearRoutes.ApplyItems（GearTweaks の控えに入るので、調整を切れば元へ戻る）。
    /// </summary>
    internal static class MagicAxes
    {
        internal const string Tag = "[Everheim/魔法の4軸] ";

        internal const string NameAll = "魔術・万能", NameFire = "魔術・火力", NameHeal = "魔術・回復", NameBlood = "魔術・血";

        internal const float AllEitr = 0.85f;        // 万能: 魔法のエイトルの消費 ×0.85
        internal static float HealCast => CastSpeed.Frac("@heal");   // 回復: 回復の魔法の詠唱速度（tools/cast_speed.tsv）
        internal const float HealDamage = 0.5f;      // 回復: 与えるダメージ ×0.5
        internal const float BloodHpPerEitr = 2f;    // 血: 足りないエイトル1を体力2で払う
        internal const float BloodKeepFrac = 0.2f;   // 血: 払った後に最大体力のこの割合が残るときだけ払える
        internal const float BloodSteal = 0.05f;     // 血: 魔法で与えたダメージの 5% を吸う
        internal const float BloodStealCap = 0.05f;  // 血: 1秒に吸えるのは最大体力のこの割合まで（範囲の魔法で当たった数だけ吸い続けない）
        internal const float ArmorPerLevel = 2f;

        internal static readonly string[] Bands = { "黒い森", "沼", "山", "平地", "霧の地", "灰の地" };
        private static readonly string[] BandKeys = { "BlackForest", "Swamp", "Mountain", "Plains", "Mistlands", "Ashlands" };

        // ---- 段の値（純粋な関数・ValueCheck が呼ぶ） ----
        internal static float Skill(int band) => 15f + 5f * band;
        internal static float AllSkill(int band) => Mathf.Ceil(Skill(band) / 2f);

        // ---- U1（霧の地の万能だけ・2026-12-06） ----
        // 作者「万能型は、色んなことが出来るけど、火力があまり伸びないのが理想。」→「U1 品に最大エイトル (推奨)」
        // スカラベ（BMR_Seeker*）の最大エイトル 30/40/40 と回復 15% は MagicPlugin の cfg（サーバーが配る・P-373 の適用）。
        // ここではセット効果（属性・血 +18 → +10。回復の巻物は血の魔法のスキルを読むので、回復も +10）と、
        // バニラのエイトル織り（最大エイトルの仕組みが無い）の最大エイトル・回復・セット効果を受け持つ。
        internal const int U1Band = 4;
        internal const float U1Skill = 10f;
        internal const float U1Regen = 0.15f;
        internal static readonly string[] WeavePieces = P("HelmetMage", "ArmorMageChest", "ArmorMageLegs");
        internal static readonly float[] U1Eitr = { 30f, 40f, 40f };
        internal static float AllSetSkill(int band) => band == U1Band ? U1Skill : AllSkill(band);

        /// <summary>エイトル織りの最大エイトルの装備効果（名前のハッシュ → 足す量）。</summary>
        private static readonly Dictionary<int, float> _wornEitr = new Dictionary<int, float>();

        /// <summary>着ている品の装備効果で足す最大エイトル（エイトル織り）。</summary>
        internal static float WornEitr(Character c)
        {
            if (c == null || _wornEitr.Count == 0 || !GearTweaksConfig.On) return 0f;
            SEMan m = c.GetSEMan();
            if (m == null) return 0f;
            float sum = 0f;
            foreach (KeyValuePair<int, float> kv in _wornEitr) if (m.HaveStatusEffect(kv.Key)) sum += kv.Value;
            return sum;
        }
        internal static float Armor(int band) => 2f + 6f * band;
        internal static float ArmorMax(int band) => Armor(band) + ArmorPerLevel * 3f;
        internal static float HealRegen(int band) => 1.30f + 0.05f * band;

        /// <summary>
        /// 魔法の服のセット効果から外す属性の耐性（炎・氷・雷・毒・霊・2026-12-06）。
        /// 作者「M3 耐性を全部外す＋×0.6」: 魔法の服は物理で重い鎧にほぼ並び、魔法で重い鎧の3倍硬かった（灰の地 21%／60%・tools/eitr_magic_review.py）。
        /// 品そのものが持つ耐性（根織りのズボンの毒・聖別のローブの氷など）は残す。
        /// </summary>
        internal static readonly HashSet<HitData.DamageType> ElementTypes = new HashSet<HitData.DamageType>
        {
            HitData.DamageType.Fire, HitData.DamageType.Frost, HitData.DamageType.Lightning, HitData.DamageType.Poison, HitData.DamageType.Spirit,
        };

        /// <summary>セット効果の耐性から、属性（physical なら打撃・斬撃・刺突も）を外す。外した数を返す。</summary>
        internal static int StripResists(SE_Stats se, bool physical)
        {
            if (se?.m_mods == null) return 0;
            return se.m_mods.RemoveAll(m => ElementTypes.Contains(m.m_type) || (physical && PhysicalTypes.Contains(m.m_type)));
        }

        /// <summary>修練士の装束（黒い森の「覚える間は」の一式・InitiateSet）の部位。</summary>
        internal static readonly string[] InitiatePieces = P("RDM_bforest_healer_helmet", "RDM_bforest_healer_chest", "RDM_bforest_healer_legs", "RDM_bforest_healer_cape");

        /// <summary>回復のセット効果から外す耐性の種類（打撃・斬撃・刺突・2026-12-06）。</summary>
        internal static readonly HashSet<HitData.DamageType> PhysicalTypes = new HashSet<HitData.DamageType>
        {
            HitData.DamageType.Blunt, HitData.DamageType.Slash, HitData.DamageType.Pierce,
        };

        /// <summary>血: 足りないエイトルを体力で払えるか。払える（または足りている）なら true、hpCost に払う体力。</summary>
        internal static bool BloodPay(float eitr, float need, float hp, float maxHp, out float hpCost)
        {
            hpCost = 0f;
            float lack = need - eitr;
            if (lack <= 0f) return true;
            hpCost = lack * BloodHpPerEitr;
            return hp - hpCost >= maxHp * BloodKeepFrac;
        }

        internal static float Steal(float damage) => damage > 0f ? damage * BloodSteal : 0f;

        /// <summary>属性スキルの読みに足す分: 回復の軸は回復の魔法のとき、血の軸は血の魔法の武器のとき、その段の +N。band が −1 なら着ていない。</summary>
        internal static float ExtraLevels(int healBand, int bloodBand, bool healSpell, bool bloodWeapon)
        {
            float lv = 0f;
            if (healBand >= 0 && healSpell) lv += Skill(healBand);
            if (bloodBand >= 0 && bloodWeapon) lv += Skill(bloodBand);
            return lv;
        }

        // ---- 服の表（段 → 兜・胴・脚・マント。マントが無ければ null） ----
        private static string[] P(params string[] a) => a;

        internal static readonly string[][] AllPieces =
        {
            P("BMR_TatteredHelm", "BMR_TatteredChest", "BMR_TatteredLegs", "BMR_TatteredCape"),
            P("BMR_SorcerersHat", "BMR_SorcerersTunic", "BMR_SorcerersTrousers", "BMR_SorcerersCape"),
            P("BMR_PolarWolfHood", "BMR_PolarWolfChest", "BMR_PolarWolfLegs", "BMR_PolarWolfCape"),
            P("BMR_WarlocksHood", "BMR_WarlocksVest", "BMR_WarlocksPants", "BMR_WarlocksCape"),
            P("BMR_SeekerHat", "BMR_SeekerChest", "BMR_SeekerLegs", "BMR_SeekerCape"),
            P("BMR_CrimsonHood", "BMR_CrimsonChest", "BMR_CrimsonLegs", "BMR_CrimsonCape"),
        };

        internal static readonly string[][] FirePieces =
        {
            P("HelmetSpellslinger_BlackForest_TW", "ArmorSpellSlingerChest_BlackForest_TW", "ArmorSpellslingerLegs_BlackForest_TW", null),
            P("HelmetSpellslinger_Swamp_TW", "ArmorSpellSlingerChest_Swamp_TW", "ArmorSpellslingerLegs_Swamp_TW", null),
            P("HelmetSpellslinger_Mountain_TW", "ArmorSpellSlingerChest_Mountain_TW", "ArmorSpellslingerLegs_Mountain_TW", null),
            P("HelmetSpellslinger_Plains_TW", "ArmorSpellSlingerChest_Plains_TW", "ArmorSpellslingerLegs_Plains_TW", null),
            P("HelmetSpellslinger_Mistlands_TW", "ArmorSpellSlingerChest_Mistlands_TW", "ArmorSpellslingerLegs_Mistlands_TW", null),
            P("ss_wraithhelm", "ss_wraithchest", "ss_wraithlegs", null),
        };

        internal static readonly string[][] HealPieces =
        {
            HealerLine.Pieces("BlackForest"),
            HealerLine.Pieces("Swamp"),
            P("RDM_mountain_healer_helmet", "RDM_mountain_healer_chest", "RDM_mountain_healer_legs", "RDM_mountain_healer_cape"),
            HealerLine.Pieces("Plains"),
            P("RDM_mistlands_healer_helmet", "RDM_mistlands_healer_chest", "RDM_mistlands_healer_legs", "RDM_mistlands_healer_cape"),
            HealerLine.Pieces("Ashlands"),
        };

        internal static readonly string[][] BloodPieces = Robes();
        private static string[][] Robes()
        {
            string[] k = { "bforest", "swamp", "mountain", "plains", "mistlands", "ashlands" };
            var a = new string[k.Length][];
            for (int i = 0; i < k.Length; i++) a[i] = P($"RDM_{k[i]}_hat", $"RDM_{k[i]}_chest", $"RDM_{k[i]}_legs", $"RDM_{k[i]}_cape");
            return a;
        }

        /// <summary>分かれ道に置いた服（段・兜／胴／脚）。防御だけ同じ並びにする。</summary>
        internal static readonly (int Band, string[] Pieces)[] AltPieces =
        {
            (4, P("frostmagehelm", "frostmagechest", "frostmagelegs")),             // 霜巨人（火力の分かれ道）
            (4, P("HelmetMage", "ArmorMageChest", "ArmorMageLegs")),                 // エイトル織り（万能の分かれ道・バニラ）
            (5, P("HelmetMage_Ashlands", "ArmorMageChest_Ashlands", "ArmorMageLegs_Ashlands")),   // エンブラ（万能の分かれ道・バニラ）
        };

        /// <summary>防御を決める品（兜・胴・脚）と段。</summary>
        internal static IEnumerable<(string Prefab, int Band)> ArmorPieces()
        {
            foreach (string[][] axis in new[] { AllPieces, FirePieces, HealPieces, BloodPieces })
                for (int b = 0; b < axis.Length; b++)
                    for (int p = 0; p < 3; p++) yield return (axis[b][p], b);
            foreach (var a in AltPieces)
                foreach (string p in a.Pieces) yield return (p, a.Band);
        }

        /// <summary>前の段の同じ部位を素材にする組（万能・回復・血。火力は GearRoutes.FirepowerChain）。</summary>
        internal static IEnumerable<(string Item, string Prev)> Chain()
        {
            foreach (string[][] axis in new[] { AllPieces, HealPieces, BloodPieces })
                for (int b = 1; b < axis.Length; b++)
                    for (int p = 0; p < 4; p++)
                        if (axis[b][p] != null && axis[b - 1][p] != null) yield return (axis[b][p], axis[b - 1][p]);
        }

        private static HashSet<string> _armorSet;
        internal static bool DecidesArmor(string prefab)
        {
            if (_armorSet == null)
            {
                var h = new HashSet<string>(StringComparer.Ordinal);
                foreach (var a in ArmorPieces()) h.Add(a.Prefab);
                _armorSet = h;
            }
            return _armorSet.Contains(prefab);
        }

        // ---- 着ている軸（セット効果の名前のハッシュ → 段） ----
        private static readonly Dictionary<int, int> _allBand = new Dictionary<int, int>();
        private static readonly Dictionary<int, int> _healBand = new Dictionary<int, int>();
        private static readonly Dictionary<int, int> _bloodBand = new Dictionary<int, int>();
        private static readonly Dictionary<string, SE_Stats> _made = new Dictionary<string, SE_Stats>(StringComparer.Ordinal);

        private static int BandOf(Character c, Dictionary<int, int> table)
        {
            if (c == null || table.Count == 0 || !GearTweaksConfig.On) return -1;
            SEMan m = c.GetSEMan();
            if (m == null) return -1;
            int best = -1;
            foreach (KeyValuePair<int, int> kv in table) if (kv.Value > best && m.HaveStatusEffect(kv.Key)) best = kv.Value;
            return best;
        }

        internal static int AllBand(Character c) => BandOf(c, _allBand);
        internal static int HealBand(Character c) => BandOf(c, _healBand);
        internal static int BloodBand(Character c) => BandOf(c, _bloodBand);

        internal static bool HealSpell(Player p)
        {
            if (p == null || !MagicConfig.On) return false;
            MagicSpellInfo s = MagicCast.Current(p);
            return s != null && (s.Elements & MagicElement.Heal) != 0;
        }

        internal static bool BloodWeapon(Player p)
        {
            ItemDrop.ItemData w = p != null ? p.GetCurrentWeapon() : null;
            return w?.m_shared != null && w.m_shared.m_skillType == Skills.SkillType.BloodMagic;
        }

        /// <summary>MagicTuning.ElementBonus に足す分（属性スキルに読み替えるとき）。</summary>
        internal static float ElementLevels(Player p)
        {
            int hb = HealBand(p), bb = BloodBand(p);
            if (hb < 0 && bb < 0) return 0f;
            return ExtraLevels(hb, bb, hb >= 0 && HealSpell(p), bb >= 0 && BloodWeapon(p));
        }

        /// <summary>MagicTuning.CastSpeed に足す分。</summary>
        internal static float CastAdd(Player p) => HealBand(p) >= 0 && HealSpell(p) ? HealCast : 0f;

        internal static string HealTooltip(int band) =>
            $"回復の魔法のスキル +{Skill(band):0}・回復の魔法の詠唱速度 +{Mathf.RoundToInt(HealCast * 100f)}%（動いていても）。与えるダメージ −{Mathf.RoundToInt((1f - HealDamage) * 100f)}%。";
        internal static string AllTooltip => $"魔法のエイトルの消費 −{Mathf.RoundToInt((1f - AllEitr) * 100f)}%。";
        internal static string BloodTooltip =>
            $"エイトルが足りない分を体力で払って撃てる（エイトル1＝体力{BloodHpPerEitr:0}・最大体力の{Mathf.RoundToInt(BloodKeepFrac * 100f)}%は残す）。魔法で与えたダメージの{Mathf.RoundToInt(BloodSteal * 100f)}%を体力として吸う（1秒に最大体力の{Mathf.RoundToInt(BloodStealCap * 100f)}%まで）。";

        /// <summary>エイトル織り（霧の地の万能の分かれ道）: 最大エイトル 30/40/40・回復 15%・スカラベと同じセット効果（U1）。</summary>
        private static void ApplyWeave(SE_Stats allSet, List<string> missing)
        {
            _wornEitr.Clear();
            Point(WeavePieces, "everheim_magicall_Mistlands_weave", allSet, missing);
            for (int i = 0; i < WeavePieces.Length; i++)
            {
                if (!(GearTweaks.Shared(WeavePieces[i], missing) is ItemDrop.ItemData.SharedData s)) continue;
                s.m_eitrRegenModifier = U1Regen;
                SE_Stats eq = Make("everheim_addeitr_" + WeavePieces[i].ToLowerInvariant(), "", null);
                eq.m_tooltip = $"最大エイトル +{U1Eitr[i]:0}";
                Register(eq);
                s.m_equipStatusEffect = eq;
                _wornEitr[eq.name.GetStableHashCode()] = U1Eitr[i];
            }
        }

        private static SE_Stats Make(string name, string label, Sprite icon)
        {
            if (!_made.TryGetValue(name, out SE_Stats se) || se == null)
            {
                se = ScriptableObject.CreateInstance<SE_Stats>();
                se.name = name;
                se.m_startMessage = "";
                se.m_stopMessage = "";
                _made[name] = se;
            }
            se.m_name = label;
            if (icon != null) se.m_icon = icon;
            return se;
        }

        private static Sprite IconOf(ItemDrop.ItemData.SharedData s) => s?.m_icons != null && s.m_icons.Length > 0 ? s.m_icons[0] : null;

        /// <summary>品のセットを向け直す（マントも同じセットに入れる・数は3）。</summary>
        private static int Point(string[] pieces, string setName, SE_Stats se, List<string> missing)
        {
            int n = 0;
            foreach (string p in pieces)
            {
                if (p == null) continue;
                if (!(GearTweaks.Shared(p, missing) is ItemDrop.ItemData.SharedData s)) continue;
                if (setName != null) s.m_setName = setName;
                s.m_setSize = 3;
                s.m_setStatusEffect = se;
                n++;
            }
            return n;
        }

        /// <summary>品が今持っているセット効果（胴 → 兜 → 脚の順に探す）。</summary>
        private static SE_Stats SetOf(string[] pieces)
        {
            foreach (int i in new[] { 1, 0, 2 })
            {
                GameObject go = ObjectDB.instance.GetItemPrefab(pieces[i]);
                if (go?.GetComponent<ItemDrop>()?.m_itemData?.m_shared?.m_setStatusEffect is SE_Stats se) return se;
            }
            return null;
        }

        private static void Register(StatusEffect se)
        {
            var list = ObjectDB.instance.m_StatusEffects;
            if (list != null && se != null && !list.Contains(se)) list.Add(se);
        }

        internal static void Apply(List<string> done, List<string> missing)
        {
            if (ObjectDB.instance == null) return;
            _allBand.Clear(); _healBand.Clear(); _bloodBand.Clear();

            // ① 防御（作った時と1段の伸び）
            int an = 0;
            foreach (var a in ArmorPieces())
                if (GearTweaks.Shared(a.Prefab, missing) is ItemDrop.ItemData.SharedData s) { s.m_armor = Armor(a.Band); s.m_armorPerLevel = ArmorPerLevel; an++; }

            int nAll = 0, nHeal = 0, nBlood = 0;
            for (int b = 0; b < Bands.Length; b++)
            {
                // ② 万能（BMR）: 元はセット効果が無いので作る
                ItemDrop.ItemData.SharedData chest = GearTweaks.Shared(AllPieces[b][1], missing);
                if (chest != null)
                {
                    SE_Stats se = Make("SE_Everheim_MagicAll_" + BandKeys[b], NameAll, IconOf(chest));
                    se.m_skillLevel = Skills.SkillType.ElementalMagic; se.m_skillLevelModifier = AllSetSkill(b);
                    se.m_skillLevel2 = Skills.SkillType.BloodMagic; se.m_skillLevelModifier2 = AllSetSkill(b);
                    se.m_tooltip = AllTooltip;
                    Register(se);
                    if (Point(AllPieces[b], "everheim_magicall_" + BandKeys[b], se, missing) > 0) { _allBand[se.name.GetStableHashCode()] = b; nAll++; }
                    if (b == U1Band) ApplyWeave(se, missing);
                }

                // ③ 回復（癒し手と写し）
                if (SetOf(HealPieces[b]) is SE_Stats h)
                {
                    h.m_name = NameHeal;
                    h.m_healthRegenMultiplier = h.m_staminaRegenMultiplier = h.m_eitrRegenMultiplier = HealRegen(b);
                    // 2026-12-06 作者「物理の耐性を外す (推奨)」: 元の mod のセット効果の打撃・斬撃・刺突の耐性（山・平地・霧の地・灰の地）で、
                    // 回復の服が物理でも重い鎧より硬かった（灰の地で受ける割合 29% ／重い鎧 35%・tools/eitr_magic_review.py）。
                    StripResists(h, true);
                    h.m_modifyAttackSkill = Skills.SkillType.All;   // 魔法だけでなく与えるダメージ全部（元の mod と同じ範囲）
                    h.m_damageModifier = HealDamage;
                    h.m_tooltip = HealTooltip(b);
                    Register(h);
                    if (Point(HealPieces[b], null, h, missing) > 0) { _healBand[h.name.GetStableHashCode()] = b; nHeal++; }
                }
                else missing.Add(HealPieces[b][1] + " のセット効果");

                // ④ 血（Vikings Magic のローブ）
                if (SetOf(BloodPieces[b]) is SE_Stats r)
                {
                    r.m_name = NameBlood;
                    r.m_skillLevel = Skills.SkillType.BloodMagic; r.m_skillLevelModifier = Skill(b);
                    r.m_tooltip = BloodTooltip;
                    StripResists(r, false);   // 2026-12-06 作者「M3 耐性を全部外す＋×0.6」
                    Register(r);
                    if (Point(BloodPieces[b], null, r, missing) > 0) { _bloodBand[r.name.GetStableHashCode()] = b; nBlood++; }
                }
                else missing.Add(BloodPieces[b][1] + " のセット効果");
            }
            if (SetOf(InitiatePieces) is SE_Stats init) StripResists(init, false);   // 修練士の装束（炎・氷・毒の耐性）
            // コンフォート I〜VI の効果時間（2026-12-06 作者「10秒でも多いわ。」・cfg 296_Magic ComfortSeconds）
            float comfort = MagicConfig.ComfortSeconds?.Value ?? 0f;
            if (comfort > 0f)
                for (int n = 1; n <= 6; n++)
                    if (GearTweaks.FindStatusEffect("BMR_Comfort" + n + "_SE") is StatusEffect cse) cse.m_ttl = comfort;
                    else missing.Add("BMR_Comfort" + n + "_SE");

            // ⑤ 前の段の同じ部位を素材に（作るときに1つ・強化には要らない）
            int fr = 0;
            var recipes = ObjectDB.instance.m_recipes;
            if (recipes != null)
            {
                var byItem = new Dictionary<string, List<Recipe>>(StringComparer.Ordinal);
                foreach (Recipe r in recipes)
                {
                    if (r == null || r.m_item == null) continue;
                    string k = r.m_item.gameObject.name;
                    if (!byItem.TryGetValue(k, out List<Recipe> l)) byItem[k] = l = new List<Recipe>();
                    l.Add(r);
                }
                foreach (var (item, prev) in Chain())
                {
                    if (!byItem.TryGetValue(item, out List<Recipe> rs)) { missing.Add("recipe:" + item); continue; }
                    bool ok = false;
                    foreach (Recipe r in rs) ok |= GearTweaks.EnsureRequirement(r, prev, 1, 0, missing);
                    if (ok) fr++;
                }
            }
            done.Add($"魔法の4軸: 防御 {an}部位・万能 {nAll}段・回復 {nHeal}段・血 {nBlood}段・前の段の服を素材に {fr}品");
        }
    }

    /// <summary>万能: 魔法のエイトルの消費 −15%。</summary>
    [HarmonyPatch(typeof(Attack), nameof(Attack.GetAttackEitr), new[] { typeof(Character), typeof(ItemDrop.ItemData) })]
    public static class MagicAxes_AllEitr
    {
        private static void Postfix(Character character, ItemDrop.ItemData weapon, ref float __result)
        {
            try
            {
                if (__result <= 0f || !(character is Player p) || p != Player.m_localPlayer || !MagicTuning.IsMagic(weapon)) return;
                if (MagicAxes.AllBand(p) >= 0) __result *= MagicAxes.AllEitr;
            }
            catch (Exception e) { FirstN.Log("axes_eitr", 3, MagicAxes.Tag + "万能のエイトルで失敗: " + e.Message); }
        }
    }

    /// <summary>
    /// 血の払いが働く場面（2026-11-27 検証役の指摘で、攻撃の中だけに絞った）。
    ///   0＝外（帽子の飛行・他の mod の消費など。本体のまま）
    ///   1＝攻撃がエイトルを使う所（Attack.Update の撃ち始め・FireProjectileBurst の連射）: 足りない分を体力で払う
    ///   2＝溜めの間（Player.UpdateAttackBowDraw）: エイトルが無くても溜められる。溜めの分は体力で払わせない（毎フレーム画面が赤く光るのを避ける）
    /// </summary>
    internal static class BloodCtx
    {
        internal static int Now;

        internal static bool Caster(Player p) => p != null && p == Player.m_localPlayer && MagicTuning.IsMagic(p.GetCurrentWeapon()) && MagicAxes.BloodBand(p) >= 0;

        /// <summary>今あるエイトル（最大値が 0 の人は 0）。</summary>
        internal static float Eitr(Player p) => p.GetMaxEitr() > 0f ? p.GetEitr() : 0f;
    }

    [HarmonyPatch(typeof(Attack), nameof(Attack.Update))]
    public static class MagicAxes_BloodCtxUpdate
    {
        private static void Prefix(out int __state) { __state = BloodCtx.Now; BloodCtx.Now = 1; }
        private static Exception Finalizer(Exception __exception, int __state) { BloodCtx.Now = __state; return __exception; }
    }

    [HarmonyPatch(typeof(Attack), "FireProjectileBurst")]
    public static class MagicAxes_BloodCtxBurst
    {
        private static void Prefix(out int __state) { __state = BloodCtx.Now; BloodCtx.Now = 1; }
        private static Exception Finalizer(Exception __exception, int __state) { BloodCtx.Now = __state; return __exception; }
    }

    [HarmonyPatch(typeof(Player), "UpdateAttackBowDraw")]
    public static class MagicAxes_BloodCtxDraw
    {
        private static void Prefix(out int __state) { __state = BloodCtx.Now; BloodCtx.Now = 2; }
        private static Exception Finalizer(Exception __exception, int __state) { BloodCtx.Now = __state; return __exception; }
    }

    /// <summary>
    /// 血: 撃ち始めの判定（Attack.Start → Character.TryUseEitr。本体はここで「エイトルの最大値が 0 なら断る」「足りなければ断る」を見るだけで、減らすのは Attack.Update）。
    /// 体力で払えるなら通す。エイトルの食べ物を食べていない（最大値 0）人も撃てる。
    /// </summary>
    [HarmonyPatch(typeof(Character), nameof(Character.TryUseEitr))]
    public static class MagicAxes_BloodTry
    {
        private static bool Prefix(Character __instance, float eitrUse, ref bool __result)
        {
            try
            {
                if (eitrUse <= 0f || !(__instance is Player p) || !BloodCtx.Caster(p)) return true;
                float eitr = BloodCtx.Eitr(p);
                if (p.GetMaxEitr() > 0f && eitr > eitrUse + 0.1f) return true;   // 足りている: 本体のまま
                if (!MagicAxes.BloodPay(eitr, eitrUse * Game.m_eitrRate, p.GetHealth(), p.GetMaxHealth(), out _)) return true;   // 払えない: 本体が断る
                __result = true;
                return false;
            }
            catch (Exception e) { FirstN.Log("axes_btry", 3, MagicAxes.Tag + "血の払いの撃ち始めの判定で失敗: " + e.Message); return true; }
        }
    }

    /// <summary>血: 攻撃の中でエイトルが足りなくても、体力で払えるなら続ける（連射の1回ごとの判定）。溜めの間は止めない。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.HaveEitr))]
    public static class MagicAxes_BloodHave
    {
        private static void Postfix(Player __instance, float amount, ref bool __result)
        {
            try
            {
                if (__result || BloodCtx.Now == 0 || !BloodCtx.Caster(__instance)) return;
                if (BloodCtx.Now == 2) { __result = true; return; }
                if (MagicAxes.BloodPay(BloodCtx.Eitr(__instance), amount * Game.m_eitrRate, __instance.GetHealth(), __instance.GetMaxHealth(), out _)) __result = true;
            }
            catch (Exception e) { FirstN.Log("axes_bhave", 3, MagicAxes.Tag + "血の払いの判定で失敗: " + e.Message); }
        }
    }

    /// <summary>血: 攻撃が使うエイトルの足りない分を体力で払う（エイトルは 0 で止まる）。判定と同じ量（ワールドの倍率込み）で数える。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.UseEitr))]
    public static class MagicAxes_BloodUse
    {
        private static void Prefix(Player __instance, float v)
        {
            try
            {
                if (v <= 0f || BloodCtx.Now != 1 || !BloodCtx.Caster(__instance)) return;
                float hp = __instance.GetHealth();
                if (MagicAxes.BloodPay(BloodCtx.Eitr(__instance), v * Game.m_eitrRate, hp, __instance.GetMaxHealth(), out float cost) && cost > 0f)
                {
                    __instance.UseHealth(Mathf.Min(cost, hp - 1f));
                    FirstN.Log("axes_bpaid", 3, MagicAxes.Tag + $"BLOODPAY_OK hp={cost:0.0}");
                }
            }
            catch (Exception e) { FirstN.Log("axes_buse", 3, MagicAxes.Tag + "血の払いで失敗: " + e.Message); }
        }
    }

    /// <summary>
    /// 血: 魔法で与えたダメージの 5% を体力として吸う（撃った本人の側で、当てた瞬間に）。
    /// 相手の耐性・無効を当てた後の値で数え（炎の効かない相手に炎を当てても吸わない）、1秒に吸えるのは最大体力の 5% まで。
    /// 相手の防御・回避は相手の持ち主の側で決まるので見ない。
    /// </summary>
    [HarmonyPatch(typeof(Character), nameof(Character.Damage))]
    public static class MagicAxes_BloodSteal
    {
        private static float _winStart = -10f, _inWin;

        private static void Prefix(Character __instance, HitData hit)
        {
            try
            {
                if (hit == null || __instance == null || __instance.IsPlayer() || !MagicTuning.IsMagic(hit.m_skill)) return;
                Player p = Player.m_localPlayer;
                if (p == null || hit.GetAttacker() != p || MagicAxes.BloodBand(p) < 0 || __instance.IsDead()) return;
                HitData h = hit.Clone();
                h.ApplyResistance(__instance.GetDamageModifiers(), out _);
                float heal = MagicAxes.Steal(h.GetTotalDamage());
                float now = Time.time;
                if (now - _winStart >= 1f || now < _winStart) { _winStart = now; _inWin = 0f; }
                heal = Mathf.Min(heal, p.GetMaxHealth() * MagicAxes.BloodStealCap - _inWin);
                if (heal <= 0f) return;
                _inWin += heal;
                p.Heal(heal, true);
            }
            catch (Exception e) { FirstN.Log("axes_steal", 3, MagicAxes.Tag + "血の吸いで失敗: " + e.Message); }
        }
    }

    /// <summary>エイトル織りの最大エイトル（U1・2026-12-06）。MagicPlugin が BMR の服で最大エイトルを足すのと同じ所（Player.GetTotalFoodValue の後置き）。</summary>
    [HarmonyPatch(typeof(Player), "GetTotalFoodValue")]
    public static class MagicAxes_WeaveEitr
    {
        private static void Postfix(Player __instance, ref float eitr)
        {
            eitr += MagicAxes.WornEitr(__instance);
        }
    }
}
