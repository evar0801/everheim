using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// プレイヤーの耐性を、段（75%・50%…）の掛け算から、属性ごとの % の足し算にする（節 `366_MagicDefense` の Resist*・2026-12-06）。
    ///
    /// 作者の言葉:「耐性系も、乗算なら全部%落としてほしい。50%っておかしいでしょ。」
    ///
    /// ── バニラ（refs/post1.0_build26870846 の assembly_valheim を ilspycmd で読んだ）──
    ///   Character.GetDamageModifiers: 体の基本の段を写し → Player.ApplyArmorDamageMods（胴・脚・兜・肩の m_damageModifiers を DamageModifiers.Apply）
    ///     → SEMan.ApplyDamageMods（状態ごとに ModifyDamageMods。SE_Stats は m_mods を DamageModifiers.Apply）。Apply は ApplyIfBetter＝一番良い段だけが残る。
    ///   HitData.ApplyResistance(mods): 種類ごとに 少し耐性 ×0.75・耐性 ×0.5・強い耐性 ×0.25・少し弱い ×1.25・弱い ×1.5・とても弱い ×2・無効 0・無視 0。
    ///   EpicLoot 0.12.10: RPC_Damage の前置き（SharedCharacterRpcDamagePatch）が ModifyResistance.ModifyIncoming で、耐性% を段より前にダメージへ直接掛ける。
    /// ── ここでやること（プレイヤーが受ける当たりだけ。敵の耐性・弱点はバニラの段のまま）──
    ///   出どころ（体の基本・鎧・セット効果・蜂蜜酒や状態・ほかの mod が Apply で足した物）の段をそれぞれ % にして足し、EpicLoot の耐性% も同じ合計へ入れる。
    ///   合計は上限 ResistCap（既定 75%）、下限 −100%。受けるダメージ ＝ ダメージ × (1 − 合計)。無効・無視がどこかにあれば 0。
    ///   出どころは GetDamageModifiers の中の DamageModifiers.Apply(リスト) の呼び出しを数えて取る（呼び出しを1つずつ数えるので、ほかの mod の差し込みも拾う）。
    ///   Apply を通らずに段を直に書き換えた分は、本物の結果と数えた結果の段が違う種類だけ、本物の段を出どころ1つとして足す。
    /// </summary>
    internal static class ResistSum
    {
        public const string Tag = "[ResistSum]";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> Slight, Normal, Very, WeakSlight, Weak, WeakVery, Cap;

        internal static readonly HitData.DamageType[] Types =
        {
            HitData.DamageType.Blunt, HitData.DamageType.Slash, HitData.DamageType.Pierce, HitData.DamageType.Chop, HitData.DamageType.Pickaxe,
            HitData.DamageType.Fire, HitData.DamageType.Frost, HitData.DamageType.Lightning, HitData.DamageType.Poison, HitData.DamageType.Spirit,
            HitData.DamageType.NonPlayer,
        };

        internal static void Bind(ConfigFile config, string section)
        {
            Enabled = config.Bind(section, "ResistSum", true,
                "true で、プレイヤーの耐性・弱点を属性ごとの % の足し算にする（鎧・セット効果・蜂蜜酒・EpicLoot の耐性% を全部足す）。false でバニラの段（一番良い段だけ・掛け算）と EpicLoot の掛け算に戻す。敵の耐性は変えない。");
            Slight = Pct(config, section, "ResistSlight", 15f, "少し耐性 1つで減らす %。");
            Normal = Pct(config, section, "ResistNormal", 25f, "耐性 1つで減らす %。");
            Very = Pct(config, section, "ResistVery", 40f, "強い耐性 1つで減らす %。");
            WeakSlight = Pct(config, section, "WeakSlight", 15f, "少し弱い 1つで増やす %。");
            Weak = Pct(config, section, "WeakNormal", 25f, "弱い 1つで増やす %。");
            WeakVery = Pct(config, section, "WeakVery", 50f, "とても弱い 1つで増やす %。");
            Cap = Pct(config, section, "ResistCap", 75f, "1つの属性の耐性の合計の上限 %。");
            ServerConfig.Register("rsumOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("rsumPct", () => string.Join(",", Array.ConvertAll(new[] { Slight, Normal, Very, WeakSlight, Weak, WeakVery, Cap }, e => e.Value.ToString(CultureInfo.InvariantCulture))));
        }

        private static ConfigEntry<float> Pct(ConfigFile c, string s, string key, float def, string desc)
            => c.Bind(s, key, def, new ConfigDescription(desc, new AcceptableValueRange<float>(0f, 100f)));

        internal static bool On() => Enabled != null && MagicDefenseConfig.On() && ServerConfig.GetString("rsumOn", Enabled.Value ? "1" : "0") == "1";

        /// <summary>段ごとの %（少し耐性・耐性・強い耐性・少し弱い・弱い・とても弱い・上限）。サーバーの値があればそれ。</summary>
        internal static float[] Table()
        {
            float[] local = { V(Slight, 15f), V(Normal, 25f), V(Very, 40f), V(WeakSlight, 15f), V(Weak, 25f), V(WeakVery, 50f), V(Cap, 75f) };
            string s = ServerConfig.GetString("rsumPct", "");
            if (string.IsNullOrEmpty(s)) return local;
            string[] p = s.Split(',');
            if (p.Length != local.Length) return local;
            var r = new float[local.Length];
            for (int i = 0; i < r.Length; i++) r[i] = float.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? Mathf.Clamp(f, 0f, 100f) : local[i];
            return r;
        }

        private static float V(ConfigEntry<float> e, float d) => e == null ? d : e.Value;

        // ── 判断（ゲームの外で呼べる。tools/offline_check/PatchAll/Checks/ResistSumCheck.cs が試す）──

        /// <summary>段1つの割合（耐性は正、弱点は負）。t は Table() の並び（%）。無効・無視・普通は 0。</summary>
        public static float PctOf(HitData.DamageModifier m, float[] t)
        {
            switch (m)
            {
                case HitData.DamageModifier.SlightlyResistant: return t[0] / 100f;
                case HitData.DamageModifier.Resistant: return t[1] / 100f;
                case HitData.DamageModifier.VeryResistant: return t[2] / 100f;
                case HitData.DamageModifier.SlightlyWeak: return -t[3] / 100f;
                case HitData.DamageModifier.Weak: return -t[4] / 100f;
                case HitData.DamageModifier.VeryWeak: return -t[5] / 100f;
                default: return 0f;
            }
        }

        public static bool Blocks(HitData.DamageModifier m) => m == HitData.DamageModifier.Immune || m == HitData.DamageModifier.Ignore;

        /// <summary>合計を上限 cap と下限 −1 で切る。</summary>
        public static float Clamp(float sum, float cap) => Mathf.Clamp(sum, -1f, cap);

        /// <summary>受けるダメージに掛ける数 ＝ 1 − 合計（無効なら 0）。</summary>
        public static float Multiplier(float total, bool immune) => immune ? 0f : 1f - total;

        /// <summary>1つの属性の結果: 出どころの段と EpicLoot の割合を足し、上限で切った合計と、無効か。</summary>
        public static float Total(IList<HitData.DamageModifier> mods, float extra, float[] t, out bool immune)
        {
            immune = false;
            float sum = extra;
            if (mods != null)
                foreach (HitData.DamageModifier m in mods) { if (Blocks(m)) immune = true; sum += PctOf(m, t); }
            return Clamp(sum, t[6] / 100f);
        }

        internal static HitData.DamageModifier Get(ref HitData.DamageModifiers m, HitData.DamageType t) => m.GetModifier(t);

        // ── 出どころを数える（GetDamageModifiers の中の DamageModifiers.Apply）──
        [ThreadStatic] internal static List<List<HitData.DamageModPair>> _rec;

        /// <summary>
        /// プレイヤーの属性ごとの出どころの段（体の基本・Apply で足された物・直に書き換えられた分）。
        /// out final は本物の GetDamageModifiers の結果（一番良い段だけの形）。
        /// </summary>
        internal static Dictionary<HitData.DamageType, List<HitData.DamageModifier>> Sources(Character c, out HitData.DamageModifiers final)
        {
            var rec = new List<List<HitData.DamageModPair>>();
            var prev = _rec;
            _rec = rec;
            try { final = c.GetDamageModifiers(); }
            finally { _rec = prev; }
            return Collect(c.m_damageModifiers, rec, final);
        }

        /// <summary>数えた出どころを属性ごとに並べる（ゲームの外で呼べる）。</summary>
        public static Dictionary<HitData.DamageType, List<HitData.DamageModifier>> Collect(HitData.DamageModifiers baseMods, List<List<HitData.DamageModPair>> rec, HitData.DamageModifiers final)
        {
            var d = new Dictionary<HitData.DamageType, List<HitData.DamageModifier>>();
            foreach (HitData.DamageType t in Types) d[t] = new List<HitData.DamageModifier> { baseMods.GetModifier(t) };
            HitData.DamageModifiers vanilla = baseMods;   // 数えた出どころだけで一番良い段を出し直す（直に書き換えた分を見つける）
            foreach (List<HitData.DamageModPair> list in rec)
            {
                if (list == null) continue;
                _skip = true;
                try { vanilla.Apply(list); } finally { _skip = false; }
                foreach (HitData.DamageModPair p in list)
                    if (d.TryGetValue(p.m_type, out List<HitData.DamageModifier> l)) l.Add(p.m_modifier);
            }
            foreach (HitData.DamageType t in Types)
            {
                HitData.DamageModifier f = final.GetModifier(t);
                if (f != vanilla.GetModifier(t)) d[t].Add(f);
            }
            return d;
        }

        [ThreadStatic] internal static bool _skip;

        // ── EpicLoot の耐性% ──
        private static bool _elTried;
        private static MethodInfo _elEffect, _elGroup, _elFrac, _elUncapped;

        private static bool ElReady()
        {
            if (!_elTried)
            {
                _elTried = true;
                Type t = AccessTools.TypeByName("EpicLoot.MagicItemEffects.ModifyResistance");
                if (t != null)
                {
                    _elEffect = AccessTools.Method(t, "GetResistanceEffect");
                    _elGroup = AccessTools.Method(t, "GetGroupResistanceEffect");
                    _elFrac = AccessTools.Method(t, "GetResistanceFraction");
                    _elUncapped = AccessTools.Method(t, "GetUncappedResistanceFraction");
                }
            }
            return _elEffect != null && _elGroup != null && _elFrac != null && _elUncapped != null;
        }

        /// <summary>EpicLoot の耐性%（属性の付呪＋元素／物理のまとめた付呪。EpicLoot の付呪ごとの上限は EpicLoot のまま）。無ければ 0。</summary>
        /// <summary>試験用: EpicLoot の耐性% の代わり（null なら本物を読む）。</summary>
        internal static Func<Player, HitData.DamageType, float> TestEl;

        internal static float EpicLoot(Player p, HitData.DamageType t)
        {
            if (TestEl != null) return TestEl(p, t);
            if (p == null || !ElReady()) return 0f;
            try
            {
                string eff = _elEffect.Invoke(null, new object[] { t }) as string;
                if (eff == null) return 0f;
                string grp = _elGroup.Invoke(null, new object[] { t }) as string;
                float g = grp == null ? 0f : (float)_elUncapped.Invoke(null, new object[] { p, grp, 0f });
                return (float)_elFrac.Invoke(null, new object[] { p, eff, g });
            }
            catch (Exception e) { FirstN.Log("rs.el", 3, Tag + " EpicLoot の耐性% を読めなかった: " + e.Message); return 0f; }
        }

        /// <summary>プレイヤーの属性ごとの合計耐性（上限で切った割合）と無効か。ステータスの窓と当たりの両方が使う。</summary>
        internal static float TotalOf(Player p, HitData.DamageType t, Dictionary<HitData.DamageType, List<HitData.DamageModifier>> src, out bool immune)
        {
            src.TryGetValue(t, out List<HitData.DamageModifier> l);
            return Total(l, EpicLoot(p, t), Table(), out immune);
        }

        /// <summary>当たりのダメージに、属性ごとの (1 − 合計) を掛ける（HitData.ApplyResistance の代わり）。significant は表示の色のための代表の段。</summary>
        internal static void Apply(HitData hit, Player p, out HitData.DamageModifier significant)
        {
            var src = Sources(p, out _);
            float res = 0f, weak = 0f, normal = hit.m_damage.m_damage, immuneD = 0f;
            float Do(float v, HitData.DamageType t)
            {
                if (v == 0f) return 0f;
                float total = TotalOf(p, t, src, out bool imm);
                if (imm) immuneD += v; else if (total > 0.001f) res += v; else if (total < -0.001f) weak += v; else normal += v;
                return v * Multiplier(total, imm);
            }
            ref HitData.DamageTypes d = ref hit.m_damage;
            d.m_blunt = Do(d.m_blunt, HitData.DamageType.Blunt);
            d.m_slash = Do(d.m_slash, HitData.DamageType.Slash);
            d.m_pierce = Do(d.m_pierce, HitData.DamageType.Pierce);
            d.m_chop = Do(d.m_chop, HitData.DamageType.Chop);
            d.m_pickaxe = Do(d.m_pickaxe, HitData.DamageType.Pickaxe);
            d.m_fire = Do(d.m_fire, HitData.DamageType.Fire);
            d.m_frost = Do(d.m_frost, HitData.DamageType.Frost);
            d.m_lightning = Do(d.m_lightning, HitData.DamageType.Lightning);
            d.m_poison = Do(d.m_poison, HitData.DamageType.Poison);
            d.m_spirit = Do(d.m_spirit, HitData.DamageType.Spirit);
            d.m_nonPlayer = Do(d.m_nonPlayer, HitData.DamageType.NonPlayer);
            significant = HitData.DamageModifier.Normal;
            if (immuneD >= res && immuneD >= weak && immuneD >= normal) significant = HitData.DamageModifier.Immune;
            if (normal >= res && normal >= weak && normal >= immuneD) significant = HitData.DamageModifier.Normal;
            if (res >= weak && res >= immuneD && res >= normal) significant = HitData.DamageModifier.Resistant;
            if (weak >= res && weak >= immuneD && weak >= normal) significant = HitData.DamageModifier.Weak;
        }

        /// <summary>説明の窓の段の語の代わり（"+25%" / "−25%"）。無効・普通は null（バニラのまま）。</summary>
        public static string Label(HitData.DamageModifier m, float[] t)
        {
            if (Blocks(m) || m == HitData.DamageModifier.Normal) return null;
            float v = PctOf(m, t) * 100f;
            return (v >= 0f ? "+" : "−") + Mathf.Abs(v).ToString("0.#", CultureInfo.InvariantCulture) + "%";
        }
    }

    /// <summary>GetDamageModifiers の中で、出どころの段の並びを数える（_rec がある間だけ）。</summary>
    [HarmonyPatch(typeof(HitData.DamageModifiers), nameof(HitData.DamageModifiers.Apply))]
    internal static class ResistSum_Record
    {
        private static void Prefix(List<HitData.DamageModPair> modifiers)
        {
            if (ResistSum._rec == null || ResistSum._skip || modifiers == null) return;
            ResistSum._rec.Add(modifiers);
        }
    }

    /// <summary>プレイヤーが受ける当たり（RPC_Damage の中）だけ、耐性を足し算で当てる。</summary>
    [HarmonyPatch(typeof(HitData), nameof(HitData.ApplyResistance))]
    internal static class ResistSum_ApplyResistance
    {
        private static bool Prefix(HitData __instance, ref HitData.DamageModifier significantModifier)
        {
            try
            {
                if (MagicDefense._ctx != 1 || !(MagicDefense._ctxChar is Player p) || !ResistSum.On()) return true;
                ResistSum.Apply(__instance, p, out significantModifier);
                return false;
            }
            catch (Exception e) { FirstN.Log("rs.apply", 3, ResistSum.Tag + " 耐性の足し算で落ちた（バニラで当てる）: " + e.Message); return true; }
        }
    }

    /// <summary>EpicLoot の耐性% の掛け算を止める（同じ値は ResistSum の合計へ入れる）。EpicLoot が無ければ当てない。</summary>
    [HarmonyPatch]
    internal static class ResistSum_EpicLootIncoming
    {
        private static MethodBase Target() => AccessTools.Method(AccessTools.TypeByName("EpicLoot.MagicItemEffects.ModifyResistance"), "ModifyIncoming");
        private static bool Prepare() => Target() != null;
        private static MethodBase TargetMethod() => Target();
        private static bool Prefix(Character __0) => !(ResistSum.On() && __0 is Player);
    }

    /// <summary>品と状態の説明の窓の段の語を "+25%" / "−25%" にする（段の語の行の形はバニラのまま）。</summary>
    [HarmonyPatch(typeof(SE_Stats), nameof(SE_Stats.GetDamageModifiersTooltipString))]
    internal static class ResistSum_Tooltip
    {
        private static readonly Dictionary<HitData.DamageModifier, string> Keys = new Dictionary<HitData.DamageModifier, string>
        {
            { HitData.DamageModifier.SlightlyResistant, "$inventory_slightlyresistant" }, { HitData.DamageModifier.Resistant, "$inventory_resistant" },
            { HitData.DamageModifier.VeryResistant, "$inventory_veryresistant" }, { HitData.DamageModifier.SlightlyWeak, "$inventory_slightlyweak" },
            { HitData.DamageModifier.Weak, "$inventory_weak" }, { HitData.DamageModifier.VeryWeak, "$inventory_veryweak" },
        };

        /// <summary>バニラの行の段の語を % に置き換える（ゲームの外で呼べる）。</summary>
        public static string Rewrite(string s, float[] t)
        {
            if (string.IsNullOrEmpty(s)) return s;
            foreach (var kv in Keys)
            {
                string lab = ResistSum.Label(kv.Key, t);
                if (lab != null) s = s.Replace("<color=orange>" + kv.Value + "</color>", "<color=orange>" + lab + "</color>");
            }
            return s;
        }

        [HarmonyPriority(Priority.Low)]
        private static void Postfix(ref string __result)
        {
            try { if (ResistSum.On()) __result = Rewrite(__result, ResistSum.Table()); }
            catch (Exception e) { FirstN.Log("rs.tip", 3, ResistSum.Tag + " 説明の窓で落ちた: " + e.Message); }
        }
    }
}
