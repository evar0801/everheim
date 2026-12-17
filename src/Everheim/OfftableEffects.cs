using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 98_OfftableEffects — 段階の表に載っていない装備のうち、数字だけ入れて固有効果がまだだった13品に固有効果を足す
    /// （設計 `docs/design/offtable_gear.md` §4-3（鋼の鍛冶場の11品）と §3-1（スヴァリン・灰の地のイージス））。
    ///
    /// 当て方（バニラの仕組みを先に使う）:
    ///   ・当てた敵に付く効果は、武器の `m_attackStatusEffect` に載せる。バニラの攻撃が当たりに効果の印（`HitData.m_statusEffectHash`）を
    ///     乗せ、被弾者の所有者の端末の `Character.RPC_Damage` が付ける（近接・範囲・矢のどれも同じ道）。
    ///     凍えはバニラの「凍え」（`SE_Frost`）の写しに長さを決めて載せる。毒・霊・雷・炎はバニラのダメージの種類で当て、
    ///     バニラの状態異常（毒・霊・雷・燃焼）が付く。
    ///   ・印だけの効果（毒の溜め・不意打ちの出血・空を飛ぶ敵）は、`RPC_Damage` の前置きで印を読んで当たりを書き換え、印を消す（敵に効果は残さない）。
    ///   ・持っている間の効果（炎の耐性・スタミナの戻り）は `m_equipStatusEffect` の `SE_Stats`（バニラの装備効果）。
    ///   ・攻撃する側で決まるもの（夜の強さ・パリィの後・連撃の最後・副攻撃の地割れ・狐火）は、攻撃した本人の端末で当たりを書き換えるか、
    ///     周りの敵へ `Character.Damage` を送る（被弾者の所有者へ RPC で届く）。
    ///   ・数字（ダメージ・受け値）は書き換えない（[V-288]・[V-289] で済み）。効果の文は品の説明の最後に足す。
    ///   ・無効にすると控えた元へ戻す。値は `Values`（キー=値）で、サーバーの値を配る。
    /// </summary>
    internal static class OfftableEffectsConfig
    {
        public const string Section = "98_OfftableEffects";

        /// <summary>数の既定。キーの意味は Bind の説明。</summary>
        public const string DefaultValues =
            "paxSlow=1.5,munifexStacks=3,munifexBurst=0.6,tiffanyBleed=1,tiffanyTime=5,halfMoonNight=1.2,halfMoonDay=0.9," +
            "duelWindow=2,houyiFlying=1.5,yukiSlow=2,yukiRadius=6,yukiFrost=20,yukiStamina=0.85,foxTime=4,foxRadius=2.5,foxSpirit=12," +
            "scarfuldRange=6,scarfuldAngle=90,scarfuldBlunt=20,ortaLightning=0.5,rasalhagueFire=0.3,aegisStone=3,aegisCooldown=10,aegisStamina=0.9";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Values;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、表に載っていない装備13品（鋼の鍛冶場の11品・スヴァリン・灰の地のイージス）に固有効果を付ける。false で元へ戻す。");
            Values = config.Bind(Section, "Values", DefaultValues,
                "効果の数（キー=値 をカンマ区切り）。秒・倍率・半径(m)・ダメージ。\n" +
                "paxSlow=Pax Regis の凍えの秒 / munifexStacks・munifexBurst=Munifex の何回目で弾けるか・弾ける毒（その当たりの何倍）/\n" +
                "tiffanyBleed・tiffanyTime=Tiffany の出血の総量（不意打ちの前の当たりの何倍）と秒 / halfMoonNight・halfMoonDay=Half Moon の夜・昼の倍率 /\n" +
                "duelWindow=Duellicosa のパリィ後に構えが続く秒 / houyiFlying=Houyi Wings の空を飛ぶ敵への倍率 /\n" +
                "yukiSlow・yukiRadius・yukiFrost・yukiStamina=雪女の凍えの秒・倒したときに冷気が広がる半径と冷気のダメージ・持っている間のスタミナの戻り /\n" +
                "foxTime・foxRadius・foxSpirit=狐火の残る秒・半径・1秒ごとの霊のダメージ / scarfuldRange・scarfuldAngle・scarfuldBlunt=地割れの届く距離・前の角度・ダメージ /\n" +
                "ortaLightning=Orta の連撃の最後の雷（その当たりの何倍）/ rasalhagueFire=Rasalhague が返す炎（受けた当たりの何倍）/\n" +
                "aegisStone・aegisCooldown・aegisStamina=イージスの石化の秒・次に石にできるまでの秒・持っている間のスタミナの戻り。");

            ServerConfig.Register("oeEnabled", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("oeValues", () => Values.Value);
        }

        public static bool On => Enabled != null && ServerConfig.GetInt("oeEnabled", Enabled.Value ? 1 : 0) == 1;

        private static string _raw;
        private static readonly Dictionary<string, float> _vals = new Dictionary<string, float>(StringComparer.Ordinal);
        private static readonly Dictionary<string, float> _defaults = Parse(DefaultValues, null);

        public static string Raw => Values == null ? DefaultValues : ServerConfig.GetString("oeValues", Values.Value);

        public static float V(string key)
        {
            string raw = Raw;
            if (!ReferenceEquals(raw, _raw) && raw != _raw)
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

    // ---------------- 専用の効果 ----------------

    /// <summary>印だけの効果。当たりの前置きで読んで消すので、敵には付かない（付いても次の更新で外れる）。</summary>
    public class SE_EverheimMark : StatusEffect
    {
        public override bool IsDone() { return true; }
    }

    /// <summary>Munifex の毒の溜め。数だけ持つ（見た目は無い）。</summary>
    public class SE_EverheimVenom : StatusEffect
    {
        public int m_stacks;
    }

    /// <summary>Tiffany の出血。1秒ごとに決まった量を削る（鎧・耐性に左右されない素のダメージ）。被弾者の所有者の端末で進む。</summary>
    public class SE_EverheimBleed : StatusEffect
    {
        public float m_perTick;
        private float m_timer = 1f;

        public override void UpdateStatusEffect(float dt)
        {
            base.UpdateStatusEffect(dt);
            m_timer -= dt;
            if (m_timer > 0f || m_perTick <= 0f || m_character == null) return;
            m_timer = 1f;
            var hit = new HitData();
            hit.m_point = m_character.GetCenterPoint();
            hit.m_damage.m_damage = m_perTick;
            m_character.ApplyDamage(hit, true, false);
        }
    }

    /// <summary>イージスの石化。付いた瞬間によろめかせ、続く間は動けない（攻撃の動きは止めない）。</summary>
    public class SE_EverheimStone : StatusEffect
    {
        public override void Setup(Character character)
        {
            base.Setup(character);
            try
            {
                if (character != null && !character.IsDead()) character.Stagger(-character.transform.forward);
            }
            catch (Exception e) { FirstN.Log("oe_stone", 3, OfftableEffects.Tag + "石化のよろめきで失敗: " + e.Message); }
        }

        public override void ModifySpeed(float baseSpeed, ref float speed, Character character, Vector3 dir)
        {
            speed = 0f;
        }
    }

    internal static class OfftableEffects
    {
        public const string Tag = "[Everheim/表外の固有効果] ";

        // 品の内部名
        public const string PaxRegis = "CWS_Sword_7", Munifex = "CWS_Sword_1", Tiffany = "CWS_Dagger_4", HalfMoon = "CWS_Axe_8",
            Duellicosa = "CWS_Mace_8", Houyi = "CWS_Bow_7", Yuki = "CWS_Atgeir_1", Fox = "CWS_Sledge_11", Scarfuld = "CWS_TH_Axe_10",
            Orta = "CWS_TH_Axe_7", Rasalhague = "CWS_Tower_Shield_4", Svalinn = "SunBlock4000", Aegis = "shawfireproof";

        // 効果の名前（ObjectDB に足す）
        private const string SePax = "SE_Everheim_PaxRegisFrost", SeYuki = "SE_Everheim_YukiFrost", SeMunifex = "SE_Everheim_MunifexMark",
            SeTiffany = "SE_Everheim_TiffanyMark", SeHouyi = "SE_Everheim_HouyiMark", SeVenom = "SE_Everheim_Venom", SeBleed = "SE_Everheim_Bleed",
            SeStone = "SE_Everheim_Stone", SeYukiChill = "SE_Everheim_YukiChill", SeSvalinn = "SE_Everheim_SvalinnCool", SeAegis = "SE_Everheim_AegisWeight";

        public static readonly int HashMunifex = SeMunifex.GetStableHashCode(), HashTiffany = SeTiffany.GetStableHashCode(),
            HashHouyi = SeHouyi.GetStableHashCode(), HashYuki = SeYuki.GetStableHashCode(), HashVenom = SeVenom.GetStableHashCode(),
            HashBleed = SeBleed.GetStableHashCode(), HashStone = SeStone.GetStableHashCode();

        private const string DescMark = "<color=#ffb75c>固有効果</color>";

        /// <summary>品ごとの説明の足し文。</summary>
        private static string EffectText(string prefab)
        {
            Func<string, string> n = k => ServerConfig.Num(OfftableEffectsConfig.V(k));
            Func<string, string> pct = k => ServerConfig.Num((int)Math.Round((OfftableEffectsConfig.V(k) - 1f) * 100f));
            switch (prefab)
            {
                case PaxRegis: return $"当てた敵の動きを {n("paxSlow")} 秒遅くする（凍え）。";
                case Munifex: return $"当てるたびに毒が溜まり、{n("munifexStacks")} 回目でまとめて弾けて毒になる。";
                case Tiffany: return $"背後からの一撃（不意打ち）で、{n("tiffanyTime")} 秒の出血（続けて減る）。";
                case HalfMoon: return $"夜の間はダメージ +{pct("halfMoonNight")}%（三日月）。代償: 昼はダメージ {pct("halfMoonDay")}%。";
                case Duellicosa: return "パリィ（弾き）に成功した直後の一撃が、必ず敵をよろめかせる（決闘）。";
                case Houyi: return $"空を飛ぶ敵へのダメージ +{pct("houyiFlying")}%（后羿）。";
                case Yuki: return $"突いた敵を凍えさせる。凍えている敵を倒すと、周り {n("yukiRadius")} m へ冷気が広がる（雪女の抱擁）。代償: 持っている間、自分も冷える（スタミナの戻りが遅い）。";
                case Fox: return $"叩いた場所に狐火が {n("foxTime")} 秒残り、触れた敵を霊のダメージで焼く。";
                case Scarfuld: return "副攻撃（中ボタン）で地面を割り、前の敵をまとめてよろめかせる。";
                case Orta: return "連撃の最後の一撃に雷が乗る。";
                case Rasalhague: return "ブロックした相手に炎を返し、燃やす。";
                case Svalinn: return "持っている間、炎のダメージに強い（太陽の前に立ち、大地を焼かせない盾）。";
                case Aegis: return $"パリィに成功すると、攻撃してきた敵がよろめき、{n("aegisStone")} 秒その場から動けなくなる（石化。ボスはよろめくだけ・{n("aegisCooldown")} 秒に1回）。代償: 持っている間、スタミナの戻りが遅い。";
            }
            return null;
        }

        private static readonly string[] Prefabs =
            { PaxRegis, Munifex, Tiffany, HalfMoon, Duellicosa, Houyi, Yuki, Fox, Scarfuld, Orta, Rasalhague, Svalinn, Aegis };

        private sealed class Orig
        {
            public StatusEffect AttackSe;
            public float AttackChance;
            public StatusEffect EquipSe;
            public string Desc;
        }

        private static readonly Dictionary<string, Orig> _orig = new Dictionary<string, Orig>(StringComparer.Ordinal);
        private static readonly Dictionary<string, StatusEffect> _se = new Dictionary<string, StatusEffect>(StringComparer.Ordinal);
        private static string _appliedSig;
        private static float _nextCheck;

        /// <summary>効果を ObjectDB に足す（無いものだけ作る）。数は毎回書き直す（値が変わったときに追いつく）。</summary>
        private static void EnsureEffects(ObjectDB db, List<string> missing)
        {
            StatusEffect frost = db.GetStatusEffect(SEMan.s_statusEffectFrost);
            if (frost == null) missing.Add("Frost");

            if (frost != null)
            {
                MakeClone(db, frost, SePax, "凍え（Pax Regis）", OfftableEffectsConfig.V("paxSlow"));
                MakeClone(db, frost, SeYuki, "凍え（雪女の抱擁）", OfftableEffectsConfig.V("yukiSlow"));
            }
            Make<SE_EverheimMark>(db, SeMunifex, "毒の溜め", "当てるたびに毒が溜まり、決まった回数でまとめて弾ける。");
            Make<SE_EverheimMark>(db, SeTiffany, "不意打ちの出血", "背後からの一撃で、しばらく出血する。");
            Make<SE_EverheimMark>(db, SeHouyi, "后羿の矢", "空を飛ぶ敵へのダメージが上がる。");
            Make<SE_EverheimVenom>(db, SeVenom, "毒の溜め", "").m_ttl = 10f;
            Make<SE_EverheimBleed>(db, SeBleed, "出血", "続けて体力が減る。").m_ttl = OfftableEffectsConfig.V("tiffanyTime");
            Make<SE_EverheimStone>(db, SeStone, "石化", "その場から動けない。").m_ttl = OfftableEffectsConfig.V("aegisStone");

            SE_Stats chill = Make<SE_Stats>(db, SeYukiChill, "雪女の冷え", "持っている間、自分も冷える。");
            chill.m_staminaRegenMultiplier = OfftableEffectsConfig.V("yukiStamina");
            SE_Stats cool = Make<SE_Stats>(db, SeSvalinn, "スヴァリンの陰", "太陽の前に立ち、大地を焼かせない盾。");
            cool.m_mods = new List<HitData.DamageModPair>
                { new HitData.DamageModPair { m_type = HitData.DamageType.Fire, m_modifier = HitData.DamageModifier.Resistant } };
            SE_Stats weight = Make<SE_Stats>(db, SeAegis, "石の重み", "見る者を石にする盾は、持つ者の体も重くする。");
            weight.m_staminaRegenMultiplier = OfftableEffectsConfig.V("aegisStamina");

            // 出血・石化・燃焼の見た目はバニラの効果から借りる（あれば）
            StatusEffect burning = db.GetStatusEffect(SEMan.s_statusEffectBurning);
            if (frost != null) _se[SeStone].m_startEffects = frost.m_startEffects;
            if (burning != null && _se[SeBleed].m_icon == null) _se[SeBleed].m_icon = burning.m_icon;
        }

        private static T Make<T>(ObjectDB db, string name, string label, string tooltip) where T : StatusEffect
        {
            // 🔴 型も見る（差し替えの前の Everheim が作った物は、名前が同じでも古い型。(T) で落ちる）
            if (!_se.TryGetValue(name, out StatusEffect se) || !(se is T))
            {
                se = ScriptableObject.CreateInstance<T>();
                se.name = name;
                se.m_name = label;
                se.m_tooltip = tooltip;
                se.m_startMessage = "";
                se.m_stopMessage = "";
                _se[name] = se;
            }
            if (!db.m_StatusEffects.Contains(se)) db.m_StatusEffects.Add(se);
            return (T)se;
        }

        private static void MakeClone(ObjectDB db, StatusEffect src, string name, string label, float ttl)
        {
            if (!_se.TryGetValue(name, out StatusEffect se) || se == null)
            {
                se = UnityEngine.Object.Instantiate(src);
                se.name = name;
                se.m_name = label;
                _se[name] = se;
            }
            se.m_ttl = ttl;
            if (!db.m_StatusEffects.Contains(se)) db.m_StatusEffects.Add(se);
        }

        private static StatusEffect Se(string name) { return _se.TryGetValue(name, out StatusEffect se) ? se : null; }

        public static void Apply(ObjectDB db, string why, bool force)
        {
            if (db == null || db.m_items == null || db.m_items.Count == 0 || db.m_StatusEffects == null || OfftableEffectsConfig.Enabled == null) return;
            bool on = OfftableEffectsConfig.On;
            string sig = (on ? "1|" : "0|") + OfftableEffectsConfig.Raw + "|" + DescSig(db);
            if (!force && sig == _appliedSig) return;

            var missing = new List<string>();
            EnsureEffects(db, missing);

            int wired = 0;
            var texts = new List<string>();
            foreach (string prefab in Prefabs)
            {
                GameObject go = db.GetItemPrefab(prefab);
                ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
                if (drop == null || drop.m_itemData == null || drop.m_itemData.m_shared == null) { missing.Add(prefab); continue; }
                ItemDrop.ItemData.SharedData s = drop.m_itemData.m_shared;
                if (!_orig.TryGetValue(prefab, out Orig o))
                {
                    object[] a = global::Everheim.Orig.Get("OfftableEffects|" + prefab, new object[] { s.m_attackStatusEffect, s.m_attackStatusEffectChance, s.m_equipStatusEffect, s.m_description });
                    o = new Orig { AttackSe = a[0] as StatusEffect, AttackChance = a[1] is float ch ? ch : s.m_attackStatusEffectChance, EquipSe = a[2] as StatusEffect, Desc = a[3] as string };
                    _orig[prefab] = o;
                }
                else if (s.m_description != null && !s.m_description.Contains(DescMark) && s.m_description != o.Desc)
                {
                    o.Desc = s.m_description;   // 別の mod が説明を書き直した。新しい方を元として控え直す
                    object[] a = global::Everheim.Orig.Peek<object[]>("OfftableEffects|" + prefab);
                    if (a != null && a.Length > 3) a[3] = o.Desc;
                }

                s.m_attackStatusEffect = o.AttackSe;
                s.m_attackStatusEffectChance = o.AttackChance;
                s.m_equipStatusEffect = o.EquipSe;
                s.m_description = o.Desc;
                if (!on) continue;

                string attack = null, equip = null;
                switch (prefab)
                {
                    case PaxRegis: attack = SePax; break;
                    case Munifex: attack = SeMunifex; break;
                    case Tiffany: attack = SeTiffany; break;
                    case Houyi: attack = SeHouyi; break;
                    case Yuki: attack = SeYuki; equip = SeYukiChill; break;
                    case Svalinn: equip = SeSvalinn; break;
                    case Aegis: equip = SeAegis; break;
                }
                if (attack != null)
                {
                    StatusEffect a = Se(attack);
                    if (a == null) { missing.Add(prefab + ":" + attack); continue; }
                    s.m_attackStatusEffect = a;
                    s.m_attackStatusEffectChance = 1f;
                }
                if (equip != null) s.m_equipStatusEffect = Se(equip);
                s.m_description = (o.Desc ?? "") + "\n\n" + DescMark + ": " + EffectText(prefab);
                wired++;
                texts.Add(prefab + (attack != null ? " 当て=" + attack : "") + (equip != null ? " 装備=" + equip : ""));
            }
            _appliedSig = (on ? "1|" : "0|") + OfftableEffectsConfig.Raw + "|" + DescSig(db);

            Plugin.Log.LogInfo($"[OfftableEffects] ready n={wired} missing={(missing.Count == 0 ? "-" : string.Join(",", missing))} on={(on ? 1 : 0)}（{why}）: " +
                               (texts.Count == 0 ? "-" : string.Join(" / ", texts)));
        }

        /// <summary>説明に足し文が残っているか（別の mod が後から書き直したら当て直す）。</summary>
        private static string DescSig(ObjectDB db)
        {
            int n = 0;
            foreach (string prefab in Prefabs)
            {
                GameObject go = db.GetItemPrefab(prefab);
                ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
                string d = drop?.m_itemData?.m_shared?.m_description;
                if (d != null && d.Contains(DescMark)) n++;
            }
            return n.ToString(CultureInfo.InvariantCulture);
        }

        public static void OnUpdate()
        {
            FoxTick();
            if (Time.time < _nextCheck) return;
            _nextCheck = Time.time + 1f;
            Apply(ObjectDB.instance, ServerConfig.HasServerValues ? "サーバーの値が届いたので当て直した" : "設定か説明が変わったので当て直した", false);
        }

        public static string PrefabOf(ItemDrop.ItemData item)
        {
            return item != null && item.m_dropPrefab != null ? item.m_dropPrefab.name : null;
        }

        // ---------------- 被弾者の所有者の端末（RPC_Damage） ----------------

        /// <summary>印を読んで当たりを書き換える。戻り値は「雪女の凍えが付いていた」か（倒したときの冷気に使う）。</summary>
        public static bool BeforeDamage(Character target, HitData hit, BaseAI baseAI, float backstabTime)
        {
            int h = hit.m_statusEffectHash;
            if (h == 0) return false;
            SEMan seman = target.GetSEMan();
            if (seman == null) return false;

            if (h == HashHouyi)
            {
                if (target.IsFlying()) hit.m_damage.Modify(OfftableEffectsConfig.V("houyiFlying"));
                hit.m_statusEffectHash = 0;
            }
            else if (h == HashMunifex)
            {
                var venom = (seman.GetStatusEffect(HashVenom) ?? seman.AddStatusEffect(HashVenom, true)) as SE_EverheimVenom;
                if (venom != null)
                {
                    venom.ResetTime();
                    venom.m_stacks++;
                    if (venom.m_stacks >= Math.Max(1, (int)OfftableEffectsConfig.V("munifexStacks")))
                    {
                        venom.m_stacks = 0;
                        hit.m_damage.m_poison += hit.GetTotalDamage() * OfftableEffectsConfig.V("munifexBurst");
                    }
                }
                hit.m_statusEffectHash = 0;
            }
            else if (h == HashTiffany)
            {
                // バニラの不意打ちと同じ条件（RPC_Damage の中の backstab の if。PassiveMobs の分は省く）
                if (baseAI != null && !baseAI.IsAlerted() && hit.m_backstabBonus > 1f && Time.time - backstabTime > 300f)
                {
                    float total = hit.GetTotalDamage() * OfftableEffectsConfig.V("tiffanyBleed");
                    float time = Math.Max(1f, OfftableEffectsConfig.V("tiffanyTime"));
                    var bleed = seman.AddStatusEffect(HashBleed, true) as SE_EverheimBleed;
                    if (bleed != null) { bleed.m_ttl = time; bleed.m_perTick = total / time; }
                }
                hit.m_statusEffectHash = 0;
            }
            else if (h == HashYuki)
            {
                return seman.HaveStatusEffect(HashYuki) || seman.HaveStatusEffect(SEMan.s_statusEffectFrost);
            }
            return false;
        }

        /// <summary>雪女: 凍えている敵を倒したら、周りの敵へ冷気（凍えつき）を送る。</summary>
        public static void AfterDamage(Character target, HitData hit)
        {
            if (target.GetHealth() > 0f && !target.IsDead()) return;
            Character attacker = hit.GetAttacker();
            if (attacker == null) return;
            var list = new List<Character>();
            Character.GetCharactersInRange(target.transform.position, OfftableEffectsConfig.V("yukiRadius"), list);
            foreach (Character c in list)
            {
                if (c == null || c == target || c == attacker || c.IsDead() || !BaseAI.IsEnemy(attacker, c)) continue;
                var cold = new HitData();
                cold.m_damage.m_frost = OfftableEffectsConfig.V("yukiFrost");
                cold.m_point = c.GetCenterPoint();
                cold.m_dir = (c.transform.position - target.transform.position).normalized;
                cold.m_statusEffectHash = HashYuki;
                cold.SetAttacker(attacker);
                c.Damage(cold);
            }
        }

        // ---------------- 攻撃した本人の端末 ----------------

        private static float _duelUntil;

        /// <summary>SEMan.ModifyAttack の後置き（攻撃した本人の端末）。夜の強さ・パリィの後のよろめき・連撃の最後の雷。</summary>
        public static void ModifyAttack(Character attacker, ref HitData hit)
        {
            if (!(attacker is Player p) || p != Player.m_localPlayer) return;
            string w = PrefabOf(p.GetCurrentWeapon());
            if (w == null) return;
            switch (w)
            {
                case HalfMoon:
                    hit.m_damage.Modify(OfftableEffectsConfig.V(EnvMan.IsNight() ? "halfMoonNight" : "halfMoonDay"));
                    break;
                case Duellicosa:
                    if (Time.time <= _duelUntil)
                    {
                        hit.m_staggerMultiplier = Math.Max(hit.m_staggerMultiplier, 100f);   // RPC_Damage の「100 以上は必ずよろめく」
                        _duelUntil = Math.Min(_duelUntil, Time.time + 0.3f);                   // 同じ振りのほかの当たりにも乗せ、次の振りへは持ち越さない
                    }
                    break;
                case Orta:
                    Attack a = CurrentAttack(p);
                    if (a != null && a.m_attackChainLevels > 1 && ChainLevel(a) == a.m_attackChainLevels - 1)
                        hit.m_damage.m_lightning += hit.GetTotalDamage() * OfftableEffectsConfig.V("ortaLightning");
                    break;
            }
        }

        private static readonly AccessTools.FieldRef<Humanoid, Attack> CurrentAttackRef = AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");
        private static readonly AccessTools.FieldRef<Humanoid, bool> SecondaryRef = AccessTools.FieldRefAccess<Humanoid, bool>("m_currentAttackIsSecondary");
        private static readonly AccessTools.FieldRef<Attack, int> ChainRef = AccessTools.FieldRefAccess<Attack, int>("m_currentAttackCainLevel");
        private static readonly AccessTools.FieldRef<Humanoid, float> BlockTimerRef = AccessTools.FieldRefAccess<Humanoid, float>("m_blockTimer");

        private static Attack CurrentAttack(Humanoid h) { return h == null ? null : CurrentAttackRef(h); }
        private static int ChainLevel(Attack a) { return ChainRef(a); }

        /// <summary>近接・範囲の当たりの瞬間（攻撃した本人の端末）。狐火を置く・副攻撃の地割れ。</summary>
        public static void OnAttackTrigger(Attack attack, Humanoid character, ItemDrop.ItemData weapon)
        {
            if (!(character is Player p) || p != Player.m_localPlayer) return;
            string w = PrefabOf(weapon);
            if (w == Fox)
            {
                Vector3 at = p.transform.position + p.transform.forward * Math.Max(1f, attack.m_attackRange);
                _fox.Add(new FoxZone { Pos = at, Until = Time.time + OfftableEffectsConfig.V("foxTime"), Next = Time.time });
                if (_fox.Count > 4) _fox.RemoveAt(0);
            }
            else if (w == Scarfuld && SecondaryRef(p))
            {
                float range = OfftableEffectsConfig.V("scarfuldRange"), half = OfftableEffectsConfig.V("scarfuldAngle") * 0.5f;
                var list = new List<Character>();
                Character.GetCharactersInRange(p.transform.position, range, list);
                foreach (Character c in list)
                {
                    if (c == null || c == p || c.IsDead() || !BaseAI.IsEnemy(p, c)) continue;
                    Vector3 to = c.transform.position - p.transform.position;
                    to.y = 0f;
                    if (to.sqrMagnitude > 0.01f && Vector3.Angle(p.transform.forward, to) > half) continue;
                    var crack = new HitData();
                    crack.m_damage.m_blunt = OfftableEffectsConfig.V("scarfuldBlunt");
                    crack.m_staggerMultiplier = 100f;
                    crack.m_pushForce = 20f;
                    crack.m_point = c.GetCenterPoint();
                    crack.m_dir = to.normalized;
                    crack.SetAttacker(p);
                    c.Damage(crack);
                }
            }
        }

        private sealed class FoxZone { public Vector3 Pos; public float Until; public float Next; }
        private static readonly List<FoxZone> _fox = new List<FoxZone>();

        private static void FoxTick()
        {
            if (_fox.Count == 0) return;
            Player p = Player.m_localPlayer;
            if (p == null || !OfftableEffectsConfig.On) { _fox.Clear(); return; }
            float now = Time.time;
            _fox.RemoveAll(z => now > z.Until);
            var list = new List<Character>();
            foreach (FoxZone z in _fox)
            {
                if (now < z.Next) continue;
                z.Next = now + 1f;
                list.Clear();
                Character.GetCharactersInRange(z.Pos, OfftableEffectsConfig.V("foxRadius"), list);
                foreach (Character c in list)
                {
                    if (c == null || c == p || c.IsDead() || !BaseAI.IsEnemy(p, c)) continue;
                    var fire = new HitData();
                    fire.m_damage.m_spirit = OfftableEffectsConfig.V("foxSpirit");
                    fire.m_point = c.GetCenterPoint();
                    fire.m_dir = (c.transform.position - z.Pos).normalized;
                    fire.SetAttacker(p);
                    c.Damage(fire);
                }
            }
        }

        // ---------------- ブロック（受けた本人の端末） ----------------

        public struct BlockState { public bool Parry; public float Total; }

        public static BlockState BeforeBlock(Humanoid h, HitData hit)
        {
            var st = new BlockState { Total = hit != null ? hit.GetTotalDamage() : 0f };
            ItemDrop.ItemData blocker = Shields.BlockerOf(h);
            if (blocker != null && blocker.m_shared.m_timedBlockBonus > 1f)
            {
                float t = BlockTimerRef(h);
                st.Parry = t != -1f && t < Shields.ParryWindow(h);   // Shields.cs が置き換えた受付時間と同じ線
            }
            return st;
        }

        private static float _aegisReady;

        public static void AfterBlock(Humanoid h, HitData hit, Character attacker, BlockState st)
        {
            if (!(h is Player p) || p != Player.m_localPlayer) return;
            string blocker = PrefabOf(Shields.BlockerOf(h));
            if (st.Parry && PrefabOf(p.GetCurrentWeapon()) == Duellicosa)
                _duelUntil = Time.time + OfftableEffectsConfig.V("duelWindow");
            if (attacker == null || attacker == h || attacker.IsDead()) return;

            if (blocker == Rasalhague && st.Total > 0f)
            {
                var fire = new HitData();
                fire.m_damage.m_fire = st.Total * OfftableEffectsConfig.V("rasalhagueFire");
                fire.m_point = attacker.GetCenterPoint();
                fire.m_dir = (attacker.transform.position - h.transform.position).normalized;
                fire.SetAttacker(h);
                attacker.Damage(fire);
            }
            else if (blocker == Aegis && st.Parry && Time.time >= _aegisReady)
            {
                _aegisReady = Time.time + OfftableEffectsConfig.V("aegisCooldown");
                if (attacker.IsBoss()) attacker.Stagger(-attacker.transform.forward);
                else attacker.GetSEMan()?.AddStatusEffect(HashStone, true);   // 所有者が別の端末なら RPC で届く
            }
        }
    }

    // ---------------- 差し込み ----------------
    // 🔴 どのパッチも例外を外へ出さない（ダメージ・ブロックの途中で投げると元の処理が止まる）。記録は箇所ごとに最初の3回だけ。

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_OfftableEffects
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { OfftableEffects.Apply(__instance, "ObjectDB の準備", true); }
            catch (Exception e) { Plugin.Log.LogWarning(OfftableEffects.Tag + "98_OfftableEffects の適用に失敗した: " + e); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ObjectDB_CopyOtherDB_OfftableEffects
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { OfftableEffects.Apply(__instance, "ObjectDB の写し", true); }
            catch (Exception e) { Plugin.Log.LogWarning(OfftableEffects.Tag + "98_OfftableEffects の適用に失敗した: " + e); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_OfftableEffects
    {
        private static void Postfix()
        {
            try { OfftableEffects.OnUpdate(); }
            catch (Exception e) { FirstN.Log("oe_upd", 3, OfftableEffects.Tag + "当て直し・狐火で失敗: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    public static class Character_RPC_Damage_OfftableEffects
    {
        private static void Prefix(Character __instance, HitData hit, ZNetView ___m_nview, BaseAI ___m_baseAI, float ___m_backstabTime, out bool __state)
        {
            __state = false;
            try
            {
                if (hit == null || ___m_nview == null || !___m_nview.IsOwner() || !OfftableEffectsConfig.On) return;
                __state = OfftableEffects.BeforeDamage(__instance, hit, ___m_baseAI, ___m_backstabTime);
            }
            catch (Exception e) { FirstN.Log("oe_dmg_pre", 3, OfftableEffects.Tag + "当たりの前で失敗: " + e.Message); }
        }

        private static void Postfix(Character __instance, HitData hit, bool __state)
        {
            try
            {
                if (__state && hit != null && hit.m_statusEffectHash == OfftableEffects.HashYuki) OfftableEffects.AfterDamage(__instance, hit);
            }
            catch (Exception e) { FirstN.Log("oe_dmg_post", 3, OfftableEffects.Tag + "当たりの後で失敗: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(SEMan), nameof(SEMan.ModifyAttack))]
    public static class SEMan_ModifyAttack_OfftableEffects
    {
        private static void Postfix(Character ___m_character, ref HitData hitData)
        {
            try { if (hitData != null && OfftableEffectsConfig.On) OfftableEffects.ModifyAttack(___m_character, ref hitData); }
            catch (Exception e) { FirstN.Log("oe_mod", 3, OfftableEffects.Tag + "攻撃の書き換えで失敗: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Attack), "DoMeleeAttack")]
    public static class Attack_DoMeleeAttack_OfftableEffects
    {
        private static void Postfix(Attack __instance, Humanoid ___m_character, ItemDrop.ItemData ___m_weapon)
        {
            try { if (OfftableEffectsConfig.On) OfftableEffects.OnAttackTrigger(__instance, ___m_character, ___m_weapon); }
            catch (Exception e) { FirstN.Log("oe_melee", 3, OfftableEffects.Tag + "近接の当たりで失敗: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Attack), "DoAreaAttack")]
    public static class Attack_DoAreaAttack_OfftableEffects
    {
        private static void Postfix(Attack __instance, Humanoid ___m_character, ItemDrop.ItemData ___m_weapon)
        {
            try { if (OfftableEffectsConfig.On) OfftableEffects.OnAttackTrigger(__instance, ___m_character, ___m_weapon); }
            catch (Exception e) { FirstN.Log("oe_area", 3, OfftableEffects.Tag + "範囲の当たりで失敗: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Humanoid), "BlockAttack")]
    public static class Humanoid_BlockAttack_OfftableEffects
    {
        private static void Prefix(Humanoid __instance, HitData hit, out OfftableEffects.BlockState __state)
        {
            __state = default(OfftableEffects.BlockState);
            try { if (OfftableEffectsConfig.On && __instance == Player.m_localPlayer) __state = OfftableEffects.BeforeBlock(__instance, hit); }
            catch (Exception e) { FirstN.Log("oe_block_pre", 3, OfftableEffects.Tag + "ブロックの前で失敗: " + e.Message); }
        }

        private static void Postfix(Humanoid __instance, HitData hit, Character attacker, bool __result, OfftableEffects.BlockState __state)
        {
            try { if (__result && OfftableEffectsConfig.On) OfftableEffects.AfterBlock(__instance, hit, attacker, __state); }
            catch (Exception e) { FirstN.Log("oe_block_post", 3, OfftableEffects.Tag + "ブロックの後で失敗: " + e.Message); }
        }
    }
}
