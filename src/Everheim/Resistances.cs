using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 状態異常耐性スキル（節 `79_Resistances`・設計 docs/design/swamp_poison_resistance.md。§0-2 が SkillsReworked 2.0.0 への改訂）。
    /// 1本目は毒耐性: 毒を食らった量で伸び、伸びるほど毒の総量が減る（Lv100 で −30%・√）。
    ///
    /// 共通部品（後続の耐性も使う）と属性ごとの部分を分けてある（受け入れ条件 #7）:
    ///   ・共通: <see cref="ResistSkill"/>（スキルの登録・属性で上書きさせない・ボスの数の上限・1日の上限・1レベルずつ刻んで上げる）
    ///   ・毒だけ: <see cref="PoisonResist"/>（入口で生の毒を控える・延ばした割合・AddPoisonDamage で減らす）
    ///
    /// 🔴 SkillsReworked 2.0.0 では `Skills.RaiseSkill` を通すとどのスキルも上がらない（前置きが必ず false）。
    ///    だから `Skills.Skill.Raise` を直接呼び、上がったときの知らせ（`Player.OnSkillLevelup`）も自分で出す。
    /// 🔴 被弾の処理は本人の端末で走る（`Character.RPC_Damage` は所有者の端末）。伸びも軽減もローカルプレイヤーだけで完結する。
    /// </summary>
    internal static class ResistancesConfig
    {
        public const string Section = "79_Resistances";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> PoisonMaxReduction;
        public static ConfigEntry<float> PoisonCombinedCap;
        public static ConfigEntry<float> PoisonXpDivisor;
        public static ConfigEntry<float> PoisonXpPerDay;
        public static ConfigEntry<string> Curve;
        public static ConfigEntry<string> BossCaps;
        public static ConfigEntry<bool> LogEachHit;
        public static ConfigEntry<bool> SelfTest;
        public static ConfigEntry<bool> SelfTestSabotage;

        internal static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "毒耐性を有効にする。false でも登録はする（スキルの値はセーブに残る）。伸びも軽減も止まる。");
            PoisonMaxReduction = config.Bind(Section, "PoisonMaxReduction", 0.30f,
                "Lv100 で毒の総量を減らす割合（0〜1）。比べる相手: 毒耐性の蜂蜜酒は ×0.5（＝0.5 減る）。");
            PoisonCombinedCap = config.Bind(Section, "PoisonCombinedCap", 0.35f,
                "EpicLoot の毒耐性（AddPoisonResistancePercentage）と合わせた上限。EpicLoot が居なければ PoisonMaxReduction だけが効く。");
            PoisonXpDivisor = config.Bind(Section, "PoisonXpDivisor", 10f,
                "耐性・防具で減る前の毒をこの値で割ったものが経験値（延ばした割合を掛けたあと）。ブロブの放屁 90 → 9。");
            PoisonXpPerDay = config.Bind(Section, "PoisonXpPerDay", 100f,
                "ゲーム内1日あたりの経験値の上限（放置稼ぎの頭打ち）。0 以下で上限なし。");
            Curve = config.Bind(Section, "Curve", "Sqrt",
                "効き目の曲線。Sqrt＝上限×√(Lv/100)（序盤で体感できる）／Linear＝上限×Lv/100。");
            BossCaps = config.Bind(Section, "BossCaps", "20,30,40,50,60,70,80,100",
                "倒したボスの数（defeated_eikthyr〜defeated_fader の7つ・ワールド共通）ごとのレベルの上限。左から 0体,1体,…,7体。\n" +
                "SkillsReworked 2.0.0 にはボスごとの上限が無いので Everheim が持つ（1.8.0 の本番の値と同じ刻み）。");
            LogEachHit = config.Bind(Section, "LogEachHit", true,
                "毒を1回食らうごとに「生の毒・届いた毒・軽減後・延ばした割合・経験値・Lv」を1行ログに出す（係数を実測で直す材料）。");
            SelfTest = config.Bind(Section, "SelfCheck", false,  // 🔴 名前を SelfTest にしない（verify_boot.ps1 が `SelfTest = ` の行を全部 false に書き換える）
                "検証専用。専用サーバー（複製）でだけ走る。起動後に1回、曲線・刻み・上限・SkillsReworked との橋渡しを数えて\n" +
                "`[ResistancesCheck] PASS|FAIL <条件名>: <実測>` を出す。🔴 実運用では false のままにする。");
            SelfTestSabotage = config.Bind(Section, "SelfCheckSabotage", false,
                "検証専用。true の間、刻みをやめて Skill.Raise を1回で呼ぶ（バニラの「あふれた分を捨てる」に戻す）。自己検査が FAIL を出すか確かめるためのもの。");

            ServerConfig.Register("rsOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("rsMax", () => ServerConfig.Num(PoisonMaxReduction.Value));
            ServerConfig.Register("rsComb", () => ServerConfig.Num(PoisonCombinedCap.Value));
            ServerConfig.Register("rsDiv", () => ServerConfig.Num(PoisonXpDivisor.Value));
            ServerConfig.Register("rsDay", () => ServerConfig.Num(PoisonXpPerDay.Value));
            ServerConfig.Register("rsCurve", () => Curve.Value);
            ServerConfig.Register("rsCaps", () => BossCaps.Value);

            // ID を今決めて「属性で上書きさせない」一覧へ入れておく（SkillsReworked の Apply が最初に走る前に）。
            Plugin.Log.LogInfo($"{PoisonResist.Tag} 毒耐性のスキル ID = {(int)PoisonResist.Skill.Id}");
        }

        public static bool On { get { return Enabled != null && ServerConfig.GetInt("rsOn", Enabled.Value ? 1 : 0) == 1; } }
        public static float MaxNow { get { return Mathf.Clamp01(ServerConfig.GetFloat("rsMax", PoisonMaxReduction.Value)); } }
        public static float CombinedNow { get { return Mathf.Clamp01(ServerConfig.GetFloat("rsComb", PoisonCombinedCap.Value)); } }
        public static float DivisorNow { get { return Mathf.Max(0.01f, ServerConfig.GetFloat("rsDiv", PoisonXpDivisor.Value)); } }
        public static float PerDayNow { get { return ServerConfig.GetFloat("rsDay", PoisonXpPerDay.Value); } }
        public static bool LinearNow { get { return string.Equals(ServerConfig.GetString("rsCurve", Curve.Value), "Linear", StringComparison.OrdinalIgnoreCase); } }
        public static string CapsNow { get { return ServerConfig.GetString("rsCaps", BossCaps.Value); } }
    }

    /// <summary>耐性スキル1本ぶんの共通部品。</summary>
    internal sealed class ResistSkill
    {
        /// <summary>ボスの撃破のキー（ワールド共通の GlobalKeys）。BossCaps の「何体倒したか」はこの7つを数える。</summary>
        internal static readonly string[] BossKeys =
        {
            "defeated_eikthyr", "defeated_gdking", "defeated_bonemass", "defeated_dragon",
            "defeated_goblinking", "defeated_queen", "defeated_fader",
        };

        public readonly string Name;          // セーブに残る ID の元。変えない
        public readonly Skills.SkillType Id;
        public readonly string DayKey, XpKey; // Player.m_customData の鍵（1日の上限）
        public Skills.SkillDef Def;

        public ResistSkill(string name)
        {
            Name = name;
            Id = (Skills.SkillType)Math.Abs(name.GetStableHashCode());
            DayKey = "everheim_" + name + "_day";
            XpKey = "everheim_" + name + "_xp";
            Def = new Skills.SkillDef { m_skill = Id, m_description = "$skill_" + ((int)Id).ToString(CultureInfo.InvariantCulture) + "_description", m_increseStep = 1f };
            SkillsReworkedBridge.Unmanaged.Add(Id);
        }

        /// <summary>`Skills.GetSkill` は private（ダンプで確認）。無ければ定義（m_skills）から作って m_skillData に足す、バニラと同じ動き。</summary>
        private static readonly Func<Skills, Skills.SkillType, Skills.Skill> GetSkillFn =
            AccessTools.MethodDelegate<Func<Skills, Skills.SkillType, Skills.Skill>>(AccessTools.Method(typeof(Skills), "GetSkill", new[] { typeof(Skills.SkillType) }));

        public static Skills.Skill Get(Skills skills, Skills.SkillType type)
        {
            return skills != null && GetSkillFn != null ? GetSkillFn(skills, type) : null;
        }

        /// <summary>次のレベルまでに要る溜まり（バニラ `Skill.GetNextLevelRequirement` と同じ式・private なので写した）。</summary>
        public static float Requirement(float level)
        {
            return Mathf.Pow(Mathf.Floor(level + 1f), 1.5f) * 0.5f + 0.5f;
        }

        /// <summary>BossCaps の表から、倒したボスの数ぶんの上限。表が読めなければ 100。</summary>
        public static int CapFor(int defeated, string table)
        {
            var caps = new List<int>();
            foreach (string s in (table ?? "").Split(','))
            {
                int v;
                if (int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) caps.Add(Mathf.Clamp(v, 0, 100));
            }
            if (caps.Count == 0) return 100;
            return caps[Mathf.Clamp(defeated, 0, caps.Count - 1)];
        }

        public static int DefeatedCount()
        {
            if (ZoneSystem.instance == null) return 0;
            int n = 0;
            foreach (string k in BossKeys)
                if (ZoneSystem.instance.GetGlobalKey(k)) n++;
            return n;
        }

        /// <summary>
        /// 溜まりの単位で amount を足す。`Skill.Raise` はレベルが上がった瞬間に溜まりを 0 にしてあふれを捨てるので、
        /// 「次のレベルまでの残り」ごとに刻んで渡す（設計 §4-2 の注）。上限 cap に着いたら止める（残りは捨てる）。
        /// 返り値は上がったレベル数。
        /// </summary>
        public static int AddAccumulator(Skills.Skill skill, float amount, int cap, bool sabotage)
        {
            if (skill == null || skill.m_info == null || amount <= 0f) return 0;
            float perFactor = skill.m_info.m_increseStep * Game.m_skillGainRate;
            if (perFactor <= 0f) return 0;
            if (sabotage)
                return skill.m_level < cap && skill.Raise(amount / perFactor) ? 1 : 0;

            int ups = 0;
            for (int guard = 0; amount > 1e-6f && guard < 200; guard++)
            {
                if (skill.m_level >= cap || skill.m_level >= 100f) break;
                float need = Requirement(skill.m_level) - skill.m_accumulator;
                if (amount + 1e-5f >= need)
                {
                    // ちょうど need だと浮動小数で届かないことがあるので、ほんの少し多めに渡す（あふれは Raise が捨てる）。
                    if (skill.Raise((need + 1e-4f) / perFactor)) ups++;
                    amount -= need;
                }
                else
                {
                    skill.Raise(amount / perFactor);
                    amount = 0f;
                }
            }
            return ups;
        }

        /// <summary>
        /// 今日の残り枠に収めた経験値（Raise の factor の単位）。上限 0 以下なら削らない。数えた分は本人のデータに残す。
        /// </summary>
        public float TakeDaily(Player p, float xp, float perDay)
        {
            if (p == null || xp <= 0f) return 0f;
            if (perDay <= 0f) return xp;
            int day = EnvMan.instance != null ? EnvMan.instance.GetDay() : 0;
            string ds, xs;
            int savedDay = p.m_customData.TryGetValue(DayKey, out ds) && int.TryParse(ds, NumberStyles.Integer, CultureInfo.InvariantCulture, out int d) ? d : -1;
            float used = savedDay == day && p.m_customData.TryGetValue(XpKey, out xs) && float.TryParse(xs, NumberStyles.Float, CultureInfo.InvariantCulture, out float u) ? u : 0f;
            float take = Mathf.Clamp(perDay - used, 0f, xp);
            p.m_customData[DayKey] = day.ToString(CultureInfo.InvariantCulture);
            p.m_customData[XpKey] = (used + take).ToString(CultureInfo.InvariantCulture);
            return take;
        }

        /// <summary>経験値を入れて、上がったら知らせる。上限はボスの数で決まる。</summary>
        public void Grant(Player p, float xp, out int capNow)
        {
            capNow = CapFor(DefeatedCount(), ResistancesConfig.CapsNow);
            if (p == null || xp <= 0f) return;
            Skills skills = p.GetSkills();
            if (skills == null) return;
            Skills.Skill skill = ResistSkill.Get(skills, Id);
            if (skill == null) return;
            float perFactor = skill.m_info.m_increseStep * Game.m_skillGainRate;
            int ups = AddAccumulator(skill, xp * perFactor, capNow, ResistancesConfig.SelfTestSabotage != null && ResistancesConfig.SelfTestSabotage.Value);
            if (ups > 0) p.OnSkillLevelup(Id, skill.m_level);
        }

        public float Level(Player p)
        {
            Skills skills = p != null ? p.GetSkills() : null;
            if (skills == null) return 0f;
            Skills.Skill skill = ResistSkill.Get(skills, Id);
            return skill != null ? skill.m_level : 0f;
        }
    }

    /// <summary>毒耐性（毒だけの部分）。</summary>
    internal static class PoisonResist
    {
        public const string Tag = "[Resistances]";
        internal static readonly ResistSkill Skill = new ResistSkill("PoisonResistance");

        private static readonly FieldInfo DamageLeft = AccessTools.Field(typeof(SE_Poison), "m_damageLeft");
        private static MethodInfo _epicTotal;   // EpicLoot.API.GetTotalActiveMagicEffectValue(Player, ItemData, string, float)
        private static bool _epicTried;

        /// <summary>同じ RPC_Damage の中で控えた生の毒（耐性・防具の前）。外では -1。</summary>
        internal static float RawThisHit = -1f;

        internal static float Reduction(float level, float max, bool linear)
        {
            float t = Mathf.Clamp01(level / 100f);
            return Mathf.Clamp01(max) * (linear ? t : Mathf.Sqrt(t));
        }

        /// <summary>EpicLoot の毒耐性（割合・0〜1）。居なければ 0。🔴 足し算か掛け算かは未検証（設計 §4-1）。</summary>
        internal static float EpicLootPoison(Player p)
        {
            if (!_epicTried)
            {
                _epicTried = true;
                BepInEx.PluginInfo info;
                if (Chainloader.PluginInfos.TryGetValue(GuaranteedEnchant.EpicLootGuid, out info) && info != null && info.Instance != null)
                {
                    Type api = info.Instance.GetType().Assembly.GetType("EpicLoot.API");
                    _epicTotal = api != null ? api.GetMethod("GetTotalActiveMagicEffectValue", BindingFlags.Public | BindingFlags.Static, null,
                        new[] { typeof(Player), typeof(ItemDrop.ItemData), typeof(string), typeof(float) }, null) : null;
                }
            }
            if (_epicTotal == null || p == null) return 0f;
            try { return Mathf.Clamp01((float)_epicTotal.Invoke(null, new object[] { p, null, "AddPoisonResistancePercentage", 0.01f })); }
            catch (Exception e)
            {
                FirstN.Log("rs_epic", 3, $"{Tag} EpicLoot の毒耐性の読み取りで落ちた（0 として扱う）: {(e.InnerException ?? e).Message}");
                _epicTotal = null;
                return 0f;
            }
        }

        /// <summary>AddPoisonDamage の前置きから呼ぶ。延ばした割合で経験値を数え、毒を減らす。</summary>
        internal static void OnPoison(Character c, ref float damage)
        {
            Player p = c as Player;
            if (p == null || p != Player.m_localPlayer || damage <= 0f || !ResistancesConfig.On) return;

            float level = Skill.Level(p);
            float red = Reduction(level, ResistancesConfig.MaxNow, ResistancesConfig.LinearNow);
            float epic = EpicLootPoison(p);
            red = Mathf.Min(red, Mathf.Max(0f, ResistancesConfig.CombinedNow - epic));
            float post = damage;
            float after = post * (1f - red);

            // 「実際に毒を延ばした割合」: SE_Poison.AddDamage は残り以上の一撃でだけ上書きする（加算しない）。
            float left = 0f;
            SE_Poison se = c.GetSEMan() != null ? c.GetSEMan().GetStatusEffect(SEMan.s_statusEffectPoison) as SE_Poison : null;
            if (se != null && DamageLeft != null) left = (float)DamageLeft.GetValue(se);
            float r = after > 0f ? Mathf.Max(0f, after - left) / after : 0f;
            float raw = RawThisHit >= 0f ? RawThisHit : post;
            float xp = Skill.TakeDaily(p, raw * r / ResistancesConfig.DivisorNow, ResistancesConfig.PerDayNow);
            Skill.Grant(p, xp, out int cap);
            damage = after;

            if (ResistancesConfig.LogEachHit != null && ResistancesConfig.LogEachHit.Value)
                Plugin.Log.LogInfo($"{Tag} 毒: 生 {N(raw)}・届いた {N(post)}・軽減 {N(red * 100f)}%（EpicLoot {N(epic * 100f)}%）→ {N(after)}・残り {N(left)}・延ばした割合 {N(r)}・経験値 {N(xp)}・Lv {N(level)}→{N(Skill.Level(p))}（上限 {cap}）");
        }

        internal static string N(float v) { return v.ToString("0.##", CultureInfo.InvariantCulture); }

        private static readonly MethodInfo AddWordMethod = AccessTools.Method(typeof(Localization), "AddWord");

        internal static void AddWords(Localization loc, string language)
        {
            if (loc == null || AddWordMethod == null) return;
            bool ja = language == "Japanese";
            string id = ((int)Skill.Id).ToString(CultureInfo.InvariantCulture);
            AddWordMethod.Invoke(loc, new object[] { "skill_" + id, ja ? "毒耐性" : "Poison Resistance" });
            AddWordMethod.Invoke(loc, new object[] { "skill_" + id + "_description", ja
                ? "毒を食らうほど伸び、伸びるほど毒の総量が減る（Lv100 で 30%）。倒したボスの数で上限が上がる。"
                : "Grows as you take poison and reduces total poison damage (30% at level 100). The cap rises with bosses defeated." });
        }
    }

    // ---------------------------------------------------------------------
    // Harmony
    // ---------------------------------------------------------------------

    /// <summary>スキルの定義を足す。m_skills に入れておくと GetSkillDef・スキル画面（SkillsReworked の一覧を含む）がそのまま拾う。</summary>
    [HarmonyPatch(typeof(Skills), nameof(Skills.Awake))]
    public static class Resistances_Skills_Awake
    {
        private static void Postfix(Skills __instance)
        {
            try
            {
                Skills.SkillDef def = PoisonResist.Skill.Def;
                if (def.m_icon == null && ObjectDB.instance != null)
                {
                    StatusEffect se = ObjectDB.instance.GetStatusEffect(SEMan.s_statusEffectPoison);
                    if (se != null) def.m_icon = se.m_icon;
                }
                if (__instance.m_skills != null && !__instance.m_skills.Contains(def)) __instance.m_skills.Add(def);
            }
            catch (Exception e) { FirstN.Log("rs_awake", 3, $"{PoisonResist.Tag} スキルの登録で落ちた: {e.Message}"); }
        }
    }

    /// <summary>Skills.Load は IsSkillValid が false の ID を読み飛ばす（＝外したら消える）。自分の ID だけ true。</summary>
    [HarmonyPatch(typeof(Skills), "IsSkillValid")]
    public static class Resistances_Skills_IsSkillValid
    {
        private static void Postfix(Skills.SkillType type, ref bool __result)
        {
            if (!__result && type == PoisonResist.Skill.Id) __result = true;
        }
    }

    /// <summary>`raiseskill PoisonResistance 10` を通す（バニラは名前を enum で探すので "Skill not found" になる）。</summary>
    [HarmonyPatch(typeof(Skills), nameof(Skills.CheatRaiseSkill))]
    public static class Resistances_Skills_CheatRaiseSkill
    {
        private static bool Prefix(Skills __instance, string name, float value)
        {
            if (!string.Equals(name, PoisonResist.Skill.Name, StringComparison.OrdinalIgnoreCase)) return true;
            Skills.Skill skill = ResistSkill.Get(__instance, PoisonResist.Skill.Id);
            if (skill == null) return true;   // 反射の口が取れないときはバニラに任せる（null で落とさない）
            skill.m_level = Mathf.Clamp(skill.m_level + value, 0f, 100f);
            skill.m_accumulator = 0f;
            Plugin.Log.LogInfo($"{PoisonResist.Tag} raiseskill: 毒耐性 Lv {PoisonResist.N(skill.m_level)}");
            return false;
        }
    }

    [HarmonyPatch(typeof(Skills), nameof(Skills.CheatResetSkill))]
    public static class Resistances_Skills_CheatResetSkill
    {
        private static bool Prefix(Skills __instance, string name)
        {
            if (!string.Equals(name, PoisonResist.Skill.Name, StringComparison.OrdinalIgnoreCase)) return true;
            Skills.Skill skill = ResistSkill.Get(__instance, PoisonResist.Skill.Id);
            if (skill == null) return true;
            skill.m_level = 0f;
            skill.m_accumulator = 0f;
            return false;
        }
    }

    /// <summary>生の毒（耐性・防具の前）を控える。同じ RPC_Damage の中でだけ使い、出るときに消す。</summary>
    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    public static class Resistances_Character_RPC_Damage
    {
        private static void Prefix(Character __instance, HitData hit)
        {
            PoisonResist.RawThisHit = hit != null && __instance == Player.m_localPlayer ? hit.m_damage.m_poison : -1f;
        }

        private static void Postfix()
        {
            PoisonResist.RawThisHit = -1f;
        }
    }

    [HarmonyPatch(typeof(Character), "AddPoisonDamage")]
    public static class Resistances_Character_AddPoisonDamage
    {
        private static void Prefix(Character __instance, ref float damage)
        {
            try { PoisonResist.OnPoison(__instance, ref damage); }
            catch (Exception e) { FirstN.Log("rs_poison", 3, $"{PoisonResist.Tag} 毒の処理で落ちた（そのまま通す）: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Localization), nameof(Localization.SetupLanguage))]
    public static class Resistances_Localization_SetupLanguage
    {
        private static void Postfix(Localization __instance, string language)
        {
            try { PoisonResist.AddWords(__instance, language); }
            catch (Exception e) { FirstN.Log("rs_words", 3, $"{PoisonResist.Tag} 文言の差し込みで落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class Resistances_ZNetScene_Awake
    {
        private static void Postfix()
        {
            try
            {
                SkillsReworkedBridge.Init();
                bool? managed = SkillsReworkedBridge.IsManaged(PoisonResist.Skill.Id);
                Plugin.Log.LogInfo($"{PoisonResist.Tag} ready skill={(int)PoisonResist.Skill.Id} cap={PoisonResist.N(ResistancesConfig.MaxNow)} " +
                                   $"curve={(ResistancesConfig.LinearNow ? "linear" : "sqrt")} skillsreworked={(SkillsReworkedBridge.Found ? SkillsReworkedBridge.Version : "-")} " +
                                   $"managed={(managed.HasValue ? (managed.Value ? "1" : "0") : "-")} missing={(SkillsReworkedBridge.Missing.Count == 0 ? "-" : string.Join(",", SkillsReworkedBridge.Missing))}");
                ResistancesSelfTest.Arm();
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{PoisonResist.Tag} 準備で落ちた: {e}"); }
        }
    }
}
