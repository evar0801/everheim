using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 105_SkillSystem — 自前のスキルの仕組み（SkillsReworked の置き換え・2026-11-14）。設計の正本は docs/design/skill_system_requirements.md。
    ///   ・スキルは全部バニラどおり使って上がる（SkillsReworked を外すだけで戻る）。
    ///   ・SP＝使って上げたスキルの合計（`Skills.GetTotalSkill`＝m_level の和）の「これまでの最高」÷ LevelsPerSp。
    ///     死んでスキルが下がると、その分を「これまでの最高」から引く＝SP も減る。使える SP が足りなければ次の SP までのゲージがマイナス（借金）になる（2026-11-23）。
    ///   ・SP で DaD の7能力値を上げる／スキルのレベルを買う（今のレベル÷20＋1 SP・上限なし）。買った分は `Skills.GetSkillLevel` に足す
    ///     （バニラのスキル画面が緑の「+N」で出す）。買った分は合計（SP の計算）に入らない。
    ///   ・振り直し＝スルトリングの核×5 で、能力値と買ったレベルを全部戻す。
    ///   ・持ち物は `Player.m_customData["everheim.ss"]`（キャラのセーブに乗る）。
    ///   強さの数字はまだ仮（作者「いったん後回し」）。設定はサーバーから配る。
    /// </summary>
    internal static class SkillSystemConfig
    {
        public const string Section = "105_SkillSystem";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<int> LevelsPerSp;
        public static ConfigEntry<bool> CountModSkills;
        public static ConfigEntry<string> RespecItem;
        public static ConfigEntry<int> RespecAmount;
        public static ConfigEntry<int> StepCost;
        public static ConfigEntry<string> MuleCosts, MuleStrength;
        public static ConfigEntry<string> AttrCurve;
        // 1点あたりの効き（仮の数字）
        public static ConfigEntry<float> StrMeleePct, StrCarry, VigHp, VigRegenPct, AgiStamina, AgiDodgePct, AgiSpeedPct,
            DexRangedPct, DexDrawPct, DexStaminaPct, WillMagicPct, KnoEitrPct, ResPickPct, ResActPct, ResObjPct;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "true で自前のスキルの仕組み（SP・能力値・レベルの購入）を動かす。");
            LevelsPerSp = c.Bind(Section, "LevelsPerSp", 10, "使って上げたスキルの合計（これまでの最高）がこの数ふえるごとに SP を 1。");
            CountModSkills = c.Bind(Section, "CountModSkills", false,
                "true で mod が足したスキル（探検・採掘・荷運び・粘りなど）も SP の合計に数える。false は Valheim 本体のスキルだけ" +
                "（2026-11-18 作者「獲得SPが多すぎる」。mod のスキルは13本以上あり、歩く・持つ・受けるだけで上がるものが多い）。");
            RespecItem = c.Bind(Section, "RespecItem", "SurtlingCore", "振り直しに払う品（ゲーム内部の名前）。");
            RespecAmount = c.Bind(Section, "RespecAmount", 5, "振り直しに払う数。");
            StepCost = c.Bind(Section, "StepCost", 3,
                "ステップ（Quickstep の素早い横移動）を覚える SP。覚えるとどの武器でも回避がステップになり、回避を2回押すと前転。覚えていない間はどの武器でも前転（2026-11-14 作者「ステップを使うか回避を使うかは、スキルポイントの割り振りで変更・獲得できるようにしたい」）。");
            MuleCosts = c.Bind(Section, "MuleCosts", "3,4,5,6,7",
                "ラバ（7DTD の Pack Mule のオマージュ）のランク1〜5を上げる SP（カンマ区切り）。ランクごとに持ち物が1段ふえ、ふえた段に入れた物の重さは半分（段と重さは ExtraSlots の Extra rows・Lightened slots が持つ。ランク N でプレイヤーの印 EverheimMule1〜N が付く）。ExtraSlots が無いと行が出ない（2026-11-14 作者「ラバはランク1から持ち物の段と軽くなるマスを同時に増やしていくスキルにしたい」）。");
            MuleStrength = c.Bind(Section, "MuleStrength", "1,3,5,7,10", "ラバのランク1〜5を上げるのに要る力（能力値・カンマ区切り）。");
            AttrCurve = c.Bind(Section, "AttrCurve", "dad",
                "能力値の1点あたりの伸び方。dad＝Dark and Darker の曲線（SP 0 を DaD の 15＝素の状態に当て、最初はよく伸び、振るほど鈍る・2026-11-19 作者「1SPあたりの上昇量をDADみたいにしてほしい」）。" +
                "linear＝下の「1点」の数字をそのまま掛ける（前の形）。dad でも、DaD に無い効き（運べる重さ・最大スタミナ・回避と攻撃のスタミナ）は下の数字を最初の区間に使い、35 点から半分・85 点から4分の1にする。");
            StrMeleePct = c.Bind(Section, "StrMeleePct", 0.3f, "力 1点: 近接武器の物理ダメージ +%。");
            StrCarry = c.Bind(Section, "StrCarry", 2f, "力 1点: 運べる重さ +。");
            VigHp = c.Bind(Section, "VigHp", 1f, "活力 1点: 最大体力 +。");
            VigRegenPct = c.Bind(Section, "VigRegenPct", 0.5f, "活力 1点: 体力の回復 +%。");
            AgiStamina = c.Bind(Section, "AgiStamina", 1f, "敏捷 1点: 最大スタミナ +。");
            AgiDodgePct = c.Bind(Section, "AgiDodgePct", 0.3f, "敏捷 1点: 回避のスタミナ消費 −%。");
            AgiSpeedPct = c.Bind(Section, "AgiSpeedPct", 0.15f, "敏捷 1点: 移動速度 +%（101_SpeedClamp はこの分を許す）。");
            DexRangedPct = c.Bind(Section, "DexRangedPct", 0.3f, "器用さ 1点: 弓・クロスボウのダメージ +%。");
            DexDrawPct = c.Bind(Section, "DexDrawPct", 0.3f, "器用さ 1点: 弓を引く・クロスボウを装填する速さ +%。");
            DexStaminaPct = c.Bind(Section, "DexStaminaPct", 0.3f, "器用さ 1点: 攻撃のスタミナ消費 −%。");
            WillMagicPct = c.Bind(Section, "WillMagicPct", 0.3f, "意志 1点: 魔法のスキル +（曲線が linear のとき）。");
            KnoEitrPct = c.Bind(Section, "KnoEitrPct", 0.3f, "知識 1点: 魔法の詠唱の速さ +%（曲線が linear のとき）。");
            ResPickPct = c.Bind(Section, "ResPickPct", 0.5f, "手腕 1点: 採集でもう1つ取れる確率 +%。");
            ResActPct = c.Bind(Section, "ResActPct", 2f,
                "手腕 1点: 時間のかかる装備の付け外し（防具を着る・脱ぐなど、行動の待ち行列に入る Equip / Unequip）の速さ +%。" +
                "バニラの武器は待ち時間が0ですぐ持ち替わるので、待ち時間を持つ品にだけ効く（2026-11-18 作者「手腕のステータス効果にイントラクト速度を上げられるのはどう？服を着るスピードや武器を持ち帰るときのスピードなど」）。");

            ResObjPct = c.Bind(Section, "ResObjPct", 1f,
                "手腕 1点: 物へのダメージ +%（木・倒木・岩・鉱脈・壊せる物・建物。35点まで1点ずつ、85点まで半分、その先4分の1）" +
                "（2026-11-19 作者「手腕の効果に、対物ダメージ上昇を新しくつけたい」）。");

            ServerConfig.Register("ssOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("ssLps", () => LevelsPerSp.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("ssMod", () => CountModSkills.Value ? "1" : "0");
            ServerConfig.Register("ssRi", () => RespecItem.Value);
            ServerConfig.Register("ssRa", () => RespecAmount.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("ssStep", () => StepCost.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("ssMuleC", () => MuleCosts.Value);
            ServerConfig.Register("ssMuleS", () => MuleStrength.Value);
            ServerConfig.Register("ssCurve", () => AttrCurve.Value);
            foreach (var kv in Floats())
            {
                ConfigEntry<float> e = kv.Value;
                ServerConfig.Register("ss" + kv.Key, () => e.Value.ToString("R", CultureInfo.InvariantCulture));
            }
        }

        private static IEnumerable<KeyValuePair<string, ConfigEntry<float>>> Floats()
        {
            yield return new KeyValuePair<string, ConfigEntry<float>>("StrM", StrMeleePct);
            yield return new KeyValuePair<string, ConfigEntry<float>>("StrC", StrCarry);
            yield return new KeyValuePair<string, ConfigEntry<float>>("VigH", VigHp);
            yield return new KeyValuePair<string, ConfigEntry<float>>("VigR", VigRegenPct);
            yield return new KeyValuePair<string, ConfigEntry<float>>("AgiS", AgiStamina);
            yield return new KeyValuePair<string, ConfigEntry<float>>("AgiD", AgiDodgePct);
            yield return new KeyValuePair<string, ConfigEntry<float>>("AgiV", AgiSpeedPct);
            yield return new KeyValuePair<string, ConfigEntry<float>>("DexR", DexRangedPct);
            yield return new KeyValuePair<string, ConfigEntry<float>>("DexD", DexDrawPct);
            yield return new KeyValuePair<string, ConfigEntry<float>>("DexS", DexStaminaPct);
            yield return new KeyValuePair<string, ConfigEntry<float>>("WilM", WillMagicPct);
            yield return new KeyValuePair<string, ConfigEntry<float>>("KnoE", KnoEitrPct);
            yield return new KeyValuePair<string, ConfigEntry<float>>("ResP", ResPickPct);
            yield return new KeyValuePair<string, ConfigEntry<float>>("ResA", ResActPct);
            yield return new KeyValuePair<string, ConfigEntry<float>>("ResO", ResObjPct);
        }

        public static bool On() => Enabled != null && ServerConfig.GetInt("ssOn", Enabled.Value ? 1 : 0) == 1;
        public static bool ModSkills() => CountModSkills != null && ServerConfig.GetInt("ssMod", CountModSkills.Value ? 1 : 0) == 1;
        public static int Lps() => Math.Max(1, LevelsPerSp == null ? 10 : ServerConfig.GetInt("ssLps", LevelsPerSp.Value));
        public static string RItem() => RespecItem == null ? "SurtlingCore" : ServerConfig.GetString("ssRi", RespecItem.Value);
        public static int RAmount() => RespecAmount == null ? 5 : ServerConfig.GetInt("ssRa", RespecAmount.Value);
        public static int StepSp() => Math.Max(0, StepCost == null ? 3 : ServerConfig.GetInt("ssStep", StepCost.Value));
        public const int MuleMax = 5;
        private static int[] Ints(string s, int[] def)
        {
            var r = (int[])def.Clone();
            if (string.IsNullOrEmpty(s)) return r;
            string[] a = s.Split(',');
            for (int i = 0; i < Math.Min(r.Length, a.Length); i++) if (int.TryParse(a[i].Trim(), out int v)) r[i] = Math.Max(0, v);
            return r;
        }
        /// <summary>ランク rank（1〜5）に上げる SP。</summary>
        public static int MuleSp(int rank) => Ints(MuleCosts == null ? null : ServerConfig.GetString("ssMuleC", MuleCosts.Value), new[] { 3, 4, 5, 6, 7 })[Mathf.Clamp(rank, 1, MuleMax) - 1];
        /// <summary>ランク rank（1〜5）に要る力。</summary>
        public static int MuleStr(int rank) => Ints(MuleStrength == null ? null : ServerConfig.GetString("ssMuleS", MuleStrength.Value), new[] { 1, 3, 5, 7, 10 })[Mathf.Clamp(rank, 1, MuleMax) - 1];

        public static bool Dad() => !string.Equals(AttrCurve == null ? "dad" : ServerConfig.GetString("ssCurve", AttrCurve.Value), "linear", StringComparison.OrdinalIgnoreCase);

        public static float F(string key, ConfigEntry<float> e)
        {
            if (e == null) return 0f;
            string s = ServerConfig.GetString("ss" + key, null);
            float v;
            return s != null && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : e.Value;
        }
    }

    /// <summary>DaD の7能力値（画面の並び順）。</summary>
    internal enum Attr { Strength, Vigor, Agility, Dexterity, Will, Knowledge, Resourcefulness }

    /// <summary>パッシブの名前（PassiveOff に入れる）。</summary>
    internal static class PassiveIds
    {
        public const string Step = "step", LastStand = "laststand", Mule = "mule";
        /// <summary>軽量化-資材と鉱石（段のあるパッシブ・SkillRanks.cs）。</summary>
        public const string Lighten = "lighten";
    }

    /// <summary>1人ぶんの持ち物（能力値・買ったレベル・合計の最高・レベルに使った SP）。</summary>
    internal sealed class SkillState
    {
        public const string Key = "everheim.ss";
        public readonly int[] Attrs = new int[7];
        public readonly Dictionary<Skills.SkillType, int> Bought = new Dictionary<Skills.SkillType, int>();
        public int MaxTotal;      // 全スキル（mod を含む）の合計の最高
        public int MaxVanilla = -1;   // Valheim 本体のスキルだけの合計の最高（-1＝まだ数えていない古い持ち物）
        public int SpentOnLevels;
        public bool Step;          // ステップを覚えた
        public int SpentOnStep;    // 覚えたときに払った SP（あとで値段を変えても、払った分を数える）
        public int Mule;           // ラバのランク（0〜5・ExtraSlots の段）
        public int SpentOnMule;
        public readonly HashSet<string> Learned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // 覚えた技（Technique.Key）。覚えたら使える（外す形は 2026-11-19 にやめた）
        public int SpentOnTech;    // 技を覚えるのに払った SP
        public bool Taunt;         // 挑発を覚えた（最大レベル 1・Taunt.cs）
        public int SpentOnTaunt;   // 覚えたときに払った SP
        public bool LastStandHave; // 死中に活を得るを覚えた（パッシブ・最大レベル 1・LastStand.cs）
        public int SpentOnLastStand;
        /// <summary>覚えていて、パッシブの欄でオフにしていない（LastStand.cs が読む）。</summary>
        public bool LastStand => LastStandHave && !PassiveOff.Contains(PassiveIds.LastStand);
        /// <summary>パッシブの欄でオフにしたもの（PassiveIds の名前・2026-11-19 作者「パッシブなら、別でオンオフする設定する領域を設けよう」）。</summary>
        public readonly HashSet<string> PassiveOff = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>効いているラバのランク（オフなら 0＝段を外す）。</summary>
        public int MuleActive => PassiveOff.Contains(PassiveIds.Mule) ? 0 : Mule;
        public readonly string[] Bar = new string[3];   // 2026-11-18 の前の形の枠（今は使わない・読んで書き戻すだけ）
        /// <summary>Z・X・C と4つ目（回避のキー）の枠に載せたアクティブ（SkillCatalog の id・ActiveBar.cs）。
        /// Z・X・C の null＝その段の武器の技（既定）。4つ目の null＝ローリング（既定）・"-"＝空。2026-11-19 作者「ZXCにアクティブスキルを載せる仕組みを作ろう」「4つにして、一つを初期設定altキーにして」</summary>
        public readonly string[] Zxc = new string[4];
        /// <summary>段のあるスキルの段（縮地・軽量化-資材と鉱石・SkillRanks.cs）。</summary>
        public readonly Dictionary<string, int> Rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public int SpentOnRank;
        public int RankOf(string id) { int n; return Rank.TryGetValue(id, out n) ? n : 0; }
        public readonly HashSet<string> BarSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // 一度は枠へ自動で入れたアクティブ（外した物を入れ直さない）

        public int Earned => (SkillSystemConfig.ModSkills() ? MaxTotal : Math.Max(0, MaxVanilla)) / SkillSystemConfig.Lps();
        public int CountedMax => SkillSystemConfig.ModSkills() ? MaxTotal : Math.Max(0, MaxVanilla);
        public int Spent => Attrs.Sum() + SpentOnLevels + SpentOnStep + SpentOnTech + SpentOnMule + SpentOnTaunt + SpentOnLastStand + SpentOnRank;
        /// <summary>まだ SP にしていない分（スキルのレベルの単位）＝数える最高 − 使った SP × LevelsPerSp。死んで減ってマイナスになったら借金（2026-11-23）。</summary>
        public int Bank => CountedMax - Spent * SkillSystemConfig.Lps();
        /// <summary>使える SP（借金の間は 0）。</summary>
        public int Available => Bank >= 0 ? Bank / SkillSystemConfig.Lps() : 0;
        /// <summary>次の SP までのゲージ（0〜LevelsPerSp−1）。マイナスは借金（返すまで SP は増えない）。</summary>
        public int Gauge => Bank >= 0 ? Bank % SkillSystemConfig.Lps() : Bank;

        /// <summary>死んでバニラのスキルが下がった分を、数える最高から引く（全部の合計と本体だけの合計それぞれ）。登り直せば同じだけ戻る。</summary>
        public void ApplyDeathLoss(int dropAll, int dropVanilla)
        {
            MaxTotal = Math.Max(0, MaxTotal - Math.Max(0, dropAll));
            if (MaxVanilla >= 0) MaxVanilla = Math.Max(0, MaxVanilla - Math.Max(0, dropVanilla));
        }
        public int BoughtOf(Skills.SkillType t) { int n; return Bought.TryGetValue(t, out n) ? n : 0; }

        /// <summary>今の表示のレベル（使った分＋買った分）から1つ上げる値段。</summary>
        public static int LevelCost(float shownLevel) => (int)Mathf.Floor(Mathf.Max(0f, shownLevel) / 20f) + 1;

        public string Serialize()
        {
            var sb = new StringBuilder("v1|");
            sb.Append(string.Join(",", Attrs.Select(a => a.ToString(CultureInfo.InvariantCulture))));
            sb.Append('|').Append(MaxTotal).Append('|').Append(SpentOnLevels).Append('|');
            sb.Append(string.Join(";", Bought.Where(kv => kv.Value > 0).Select(kv => ((int)kv.Key).ToString(CultureInfo.InvariantCulture) + ":" + kv.Value)));
            if (Step) sb.Append("|step:").Append(SpentOnStep.ToString(CultureInfo.InvariantCulture));   // 古い版は5つ目までしか読まないので、足しても壊れない
            if (Learned.Count > 0) sb.Append("|tech:").Append(string.Join(",", Learned.OrderBy(x => x))).Append("|techsp:").Append(SpentOnTech.ToString(CultureInfo.InvariantCulture));
            if (Mule > 0) sb.Append("|mule:").Append(Mule.ToString(CultureInfo.InvariantCulture)).Append(':').Append(SpentOnMule.ToString(CultureInfo.InvariantCulture));
            // off:（外した技）は 2026-11-19 から書かない＝覚えた技は全部使える形へ移る（古い持ち物の off: は読み飛ばす）
            if (Taunt) sb.Append("|taunt:").Append(SpentOnTaunt.ToString(CultureInfo.InvariantCulture));
            if (LastStandHave) sb.Append("|laststand:").Append(SpentOnLastStand.ToString(CultureInfo.InvariantCulture));
            if (PassiveOff.Count > 0) sb.Append("|poff:").Append(string.Join(",", PassiveOff.OrderBy(x => x)));
            if (Bar.Any(b => !string.IsNullOrEmpty(b))) sb.Append("|bar:").Append(string.Join(",", Bar.Select(b => b ?? "")));
            if (BarSeen.Count > 0) sb.Append("|barseen:").Append(string.Join(",", BarSeen.OrderBy(x => x)));
            if (Zxc.Any(z => !string.IsNullOrEmpty(z))) sb.Append("|zxc:").Append(string.Join(",", Zxc.Select(z => z ?? "")));
            if (Rank.Any(kv => kv.Value > 0))
                sb.Append("|rank:").Append(string.Join(",", Rank.Where(kv => kv.Value > 0).OrderBy(kv => kv.Key).Select(kv => kv.Key + "=" + kv.Value.ToString(CultureInfo.InvariantCulture))))
                  .Append("|ranksp:").Append(SpentOnRank.ToString(CultureInfo.InvariantCulture));
            if (MaxVanilla >= 0) sb.Append("|maxv:").Append(MaxVanilla.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        public static SkillState Parse(string s)
        {
            var st = new SkillState();
            if (string.IsNullOrEmpty(s)) return st;
            string[] p = s.Split('|');
            if (p.Length < 5 || p[0] != "v1") return st;
            string[] a = p[1].Split(',');
            for (int i = 0; i < Math.Min(7, a.Length); i++) int.TryParse(a[i], out st.Attrs[i]);
            int.TryParse(p[2], out st.MaxTotal);
            int.TryParse(p[3], out st.SpentOnLevels);
            foreach (string kv in p[4].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] x = kv.Split(':');
                int t, n;
                if (x.Length == 2 && int.TryParse(x[0], out t) && int.TryParse(x[1], out n) && n > 0) st.Bought[(Skills.SkillType)t] = n;
            }
            for (int i = 5; i < p.Length; i++)
            {
                if (p[i].StartsWith("step:", StringComparison.Ordinal) && int.TryParse(p[i].Substring(5), out int sp)) { st.Step = true; st.SpentOnStep = Math.Max(0, sp); }
                else if (p[i].StartsWith("tech:", StringComparison.Ordinal)) foreach (string k in p[i].Substring(5).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) st.Learned.Add(k);
                else if (p[i].StartsWith("techsp:", StringComparison.Ordinal) && int.TryParse(p[i].Substring(7), out int tsp)) st.SpentOnTech = Math.Max(0, tsp);
                else if (p[i].StartsWith("mule:", StringComparison.Ordinal))
                {
                    string[] m = p[i].Substring(5).Split(':');
                    if (m.Length == 2 && int.TryParse(m[0], out int mr) && int.TryParse(m[1], out int msp)) { st.Mule = Mathf.Clamp(mr, 0, SkillSystemConfig.MuleMax); st.SpentOnMule = Math.Max(0, msp); }
                }
                else if (p[i].StartsWith("off:", StringComparison.Ordinal)) { }   // 外した技（2026-11-19 まで）。今は覚えた技は全部使えるので読み捨てる
                else if (p[i].StartsWith("taunt:", StringComparison.Ordinal) && int.TryParse(p[i].Substring(6), out int tn)) { st.Taunt = true; st.SpentOnTaunt = Math.Max(0, tn); }
                else if (p[i].StartsWith("laststand:", StringComparison.Ordinal) && int.TryParse(p[i].Substring(10), out int ls)) { st.LastStandHave = true; st.SpentOnLastStand = Math.Max(0, ls); }
                else if (p[i].StartsWith("poff:", StringComparison.Ordinal)) foreach (string k in p[i].Substring(5).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) st.PassiveOff.Add(k);
                else if (p[i].StartsWith("bar:", StringComparison.Ordinal))
                {
                    string[] b = p[i].Substring(4).Split(',');
                    for (int j = 0; j < Math.Min(st.Bar.Length, b.Length); j++) st.Bar[j] = b[j].Length > 0 ? b[j] : null;
                }
                else if (p[i].StartsWith("zxc:", StringComparison.Ordinal))
                {
                    string[] z = p[i].Substring(4).Split(',');
                    for (int j = 0; j < Math.Min(st.Zxc.Length, z.Length); j++) st.Zxc[j] = z[j].Length > 0 ? z[j] : null;
                }
                else if (p[i].StartsWith("barseen:", StringComparison.Ordinal)) foreach (string k in p[i].Substring(8).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) st.BarSeen.Add(k);
                else if (p[i].StartsWith("rank:", StringComparison.Ordinal))
                    foreach (string kv in p[i].Substring(5).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        string[] r = kv.Split('=');
                        if (r.Length == 2 && int.TryParse(r[1], out int rv) && rv > 0) st.Rank[r[0]] = rv;
                    }
                else if (p[i].StartsWith("ranksp:", StringComparison.Ordinal) && int.TryParse(p[i].Substring(7), out int rsp)) st.SpentOnRank = Math.Max(0, rsp);
                else if (p[i].StartsWith("maxv:", StringComparison.Ordinal) && int.TryParse(p[i].Substring(5), out int mv)) st.MaxVanilla = Math.Max(0, mv);
            }
            return st;
        }
    }

    internal static class SkillSystem
    {
        public const string Tag = "[Everheim/スキル]";
        private static Player _owner;
        private static SkillState _state;

        /// <summary>
        /// Player.Load の途中か（2026-11-18 直し・作者「SP抜けるたび振った分がリセットされてる。」）。
        /// バニラの Player.Load は持ち物（m_inventory.Load）を customData より先に読む。持ち物を読んだときの知らせで
        /// ここを読むと「まだ空」を覚え、その空の状態を後で保存して、振った SP が消えていた（生き返るたび・入るたび）。
        /// 読み込みの間は覚えない・保存しない。読み込みが終わったら覚え直す（Player.Load の後置き）。
        /// </summary>
        internal static Player Loading;

        internal static void AfterLoad(Player p)
        {
            Loading = null;
            if (_owner == p) { _owner = null; _state = null; }
        }

        /// <summary>ローカルのプレイヤーの持ち物（無ければ customData から読む）。他人の Player では null。</summary>
        internal static SkillState Of(Player p)
        {
            if (p == null || p != Player.m_localPlayer || !SkillSystemConfig.On()) return null;
            if (Loading == p)
            {
                // 読み込みの途中: 今ある値で答えるが、覚えない（customData はまだ来ていないかもしれない）
                string half;
                p.m_customData.TryGetValue(SkillState.Key, out half);
                return SkillState.Parse(half);
            }
            if (_owner != p || _state == null)
            {
                string raw;
                p.m_customData.TryGetValue(SkillState.Key, out raw);
                _state = SkillState.Parse(raw);
                _owner = p;
                if (string.IsNullOrEmpty(raw)) Plugin.Log.LogInfo($"{Tag} 初めての読み込み（持ち物なし）");
            }
            return _state;
        }

        internal static void Save(Player p, SkillState st)
        {
            if (p == null || st == null || Loading == p) return;   // 読み込みの途中は書かない（空の状態で上書きしない）
            p.m_customData[SkillState.Key] = st.Serialize();
        }

        /// <summary>合計の最高を今の合計まで上げる。SP が増えたら知らせる。</summary>
        internal static void UpdateMax(Player p)
        {
            SkillState st = Of(p);
            if (st == null) return;
            int total = Mathf.FloorToInt(p.GetSkills().GetTotalSkill());
            int vanilla = Mathf.FloorToInt(VanillaTotal(p));
            bool first = st.MaxVanilla < 0;
            if (total <= st.MaxTotal && vanilla <= st.MaxVanilla) return;
            int before = first ? -1 : st.Available;   // 借金を返している間は増えない（Earned ではなく使える SP の差で知らせる）
            st.MaxTotal = Math.Max(st.MaxTotal, total);
            st.MaxVanilla = Math.Max(st.MaxVanilla, vanilla);
            if (first)
            {
                // 数え方を本体のスキルだけにした最初の1回: 使った SP がたまった SP を超えていたら、品を払わずに振り直す（ラバの段に物があるときは除く）
                if (st.Spent > st.Earned && !SkillMule.HasItemsInMuleRows(p, st))
                {
                    ResetAll(st);
                    SkillMule.Sync(p, st);
                    if (MessageHud.instance != null) MessageHud.instance.ShowMessage(MessageHud.MessageType.Center, "SP 振り直し");
                    Plugin.Log.LogInfo($"{Tag} 数え方を本体のスキルだけにしたので、品を払わずに振り直した（本体の合計 {st.MaxVanilla}・SP {st.Earned}）");
                }
                Save(p, st);
                return;
            }
            Save(p, st);
            int gained = st.Available - before;
            if (gained > 0 && MessageHud.instance != null)
                MessageHud.instance.ShowMessage(MessageHud.MessageType.TopLeft, "SP +" + gained);
        }

        /// <summary>死の後: 下がった合計を数える最高から引き、失った SP と借金を知らせる（SkillSystem_DeathLoss）。</summary>
        internal static void DeathLoss(Player p, float totalBefore, float vanillaBefore)
        {
            SkillState st = Of(p);
            if (st == null) return;
            int dropAll = Mathf.FloorToInt(totalBefore) - Mathf.FloorToInt(p.GetSkills().GetTotalSkill());
            int dropV = Mathf.FloorToInt(vanillaBefore) - Mathf.FloorToInt(VanillaTotal(p));
            if (dropAll <= 0 && dropV <= 0) return;
            int availBefore = st.Available, gaugeBefore = st.Gauge;
            st.ApplyDeathLoss(dropAll, dropV);
            Save(p, st);
            int lost = availBefore - st.Available;
            Plugin.Log.LogInfo($"{Tag} 死: スキルの合計 −{dropAll}（本体だけ −{dropV}）→ SP −{lost}（残り {st.Available}）・ゲージ {gaugeBefore} → {st.Gauge}{(st.Gauge < 0 ? "（借金）" : "")}");
            if (lost > 0 && MessageHud.instance != null) MessageHud.instance.ShowMessage(MessageHud.MessageType.TopLeft, "SP -" + lost);
        }

        /// <summary>Valheim 本体のスキル（SkillType の列挙に名前があるもの）だけの合計。mod のスキルは列挙に無い番号で入る。</summary>
        internal static float VanillaTotal(Player p)
        {
            float sum = 0f;
            foreach (Skills.Skill s in p.GetSkills().GetSkillList())
            {
                if (s?.m_info == null) continue;
                Skills.SkillType t = s.m_info.m_skill;
                if (t == Skills.SkillType.None || t == Skills.SkillType.All || !Enum.IsDefined(typeof(Skills.SkillType), t)) continue;
                sum += s.m_level;
            }
            return sum;
        }

        /// <summary>能力値・買ったレベル・ステップ・技・ラバ・挑発・死中に活を得るを全部戻す（払った SP は戻る）。</summary>
        internal static void ResetAll(SkillState st)
        {
            for (int i = 0; i < 7; i++) st.Attrs[i] = 0;
            st.Bought.Clear();
            st.SpentOnLevels = 0;
            st.Step = false;
            st.SpentOnStep = 0;
            st.Learned.Clear();
            st.SpentOnTech = 0;
            st.Mule = 0;
            st.SpentOnMule = 0;
            st.Taunt = false;
            st.SpentOnTaunt = 0;
            st.LastStandHave = false;
            st.SpentOnLastStand = 0;
            st.PassiveOff.Clear();
            st.Rank.Clear();
            st.SpentOnRank = 0;
            for (int i = 0; i < st.Zxc.Length; i++) st.Zxc[i] = null;   // アクティブも戻るので、枠は武器の技へ（4つ目はローリング）
        }

        internal static float AttrFactor(Player p, Attr a, string key, ConfigEntry<float> e, float scale = 0.01f)
        {
            SkillState st = Of(p);
            if (st == null) return 0f;
            return AttrCurves.Effect(st.Attrs, a, key, e) * scale;
        }

        /// <summary>敏捷の移動速度の倍率（1＋）。101_SpeedClamp が許す側と mod 込みの側の両方に掛ける。</summary>
        internal static float SpeedMultiplier(Player p) => 1f + AttrFactor(p, Attr.Agility, "AgiV", SkillSystemConfig.AgiSpeedPct);

        // ---------------- 操作（画面から呼ぶ） ----------------

        /// <summary>仮の振り（能力値の増分・レベルを買う回数）を確定する。足りなければ何もしない。</summary>
        internal static bool Commit(Player p, int[] attrAdd, Dictionary<Skills.SkillType, int> levelAdd, out string why) => Commit(p, attrAdd, levelAdd, false, out why);

        internal static bool Commit(Player p, int[] attrAdd, Dictionary<Skills.SkillType, int> levelAdd, bool stepAdd, out string why) => Commit(p, attrAdd, levelAdd, stepAdd, 0, out why);

        internal static bool Commit(Player p, int[] attrAdd, Dictionary<Skills.SkillType, int> levelAdd, bool stepAdd, int muleAdd, out string why) => Commit(p, attrAdd, levelAdd, stepAdd, muleAdd, false, out why);

        internal static bool Commit(Player p, int[] attrAdd, Dictionary<Skills.SkillType, int> levelAdd, bool stepAdd, int muleAdd, bool tauntAdd, out string why)
            => Commit(p, attrAdd, levelAdd, stepAdd, muleAdd, tauntAdd, false, out why);

        internal static bool Commit(Player p, int[] attrAdd, Dictionary<Skills.SkillType, int> levelAdd, bool stepAdd, int muleAdd, bool tauntAdd, bool lastStandAdd, out string why)
        {
            why = "";
            SkillState st = Of(p);
            if (st == null) { why = "off"; return false; }
            if (!SkillMule.Available()) muleAdd = 0;
            muleAdd = Mathf.Clamp(muleAdd, 0, SkillSystemConfig.MuleMax - st.Mule);
            int str = st.Attrs[(int)Attr.Strength] + Math.Max(0, attrAdd[(int)Attr.Strength]);
            if (muleAdd > 0 && SkillSystemConfig.MuleStr(st.Mule + muleAdd) > str) { why = "STR"; return false; }
            int cost = PendingCost(p, st, attrAdd, levelAdd, stepAdd, muleAdd, tauntAdd, lastStandAdd);
            if (cost > st.Available) { why = "SP"; return false; }
            for (int i = 0; i < 7; i++) st.Attrs[i] += Math.Max(0, attrAdd[i]);
            foreach (var kv in levelAdd)
            {
                if (kv.Value <= 0) continue;
                st.Bought[kv.Key] = st.BoughtOf(kv.Key) + kv.Value;
            }
            st.SpentOnLevels += LevelsCost(p, st, levelAdd, true);
            if (stepAdd && !st.Step) { st.Step = true; st.SpentOnStep = SkillSystemConfig.StepSp(); }
            for (int i = 0; i < muleAdd; i++) { st.Mule++; st.SpentOnMule += SkillSystemConfig.MuleSp(st.Mule); }
            if (tauntAdd && !st.Taunt) { st.Taunt = true; st.SpentOnTaunt = TauntConfig.Sp; }
            if (lastStandAdd && !st.LastStandHave) { st.LastStandHave = true; st.SpentOnLastStand = LastStandConfig.Sp; }
            Save(p, st);
            SkillMule.Sync(p, st);
            Plugin.Log.LogInfo($"{Tag} 決定: SP {cost} を使った（残り {st.Available}）{st.Serialize()}");
            return true;
        }

        /// <summary>仮の振りの値段（能力値は1点1・レベルは今の表示のレベル÷20＋1 を1つずつ）。</summary>
        internal static int PendingCost(Player p, SkillState st, int[] attrAdd, Dictionary<Skills.SkillType, int> levelAdd, bool stepAdd = false, int muleAdd = 0, bool tauntAdd = false, bool lastStandAdd = false)
        {
            return attrAdd.Sum(x => Math.Max(0, x)) + LevelsCost(p, st, levelAdd, false) + (stepAdd && !st.Step ? SkillSystemConfig.StepSp() : 0)
                + MuleCost(st, muleAdd) + (tauntAdd && !st.Taunt ? TauntConfig.Sp : 0) + (lastStandAdd && !st.LastStandHave ? LastStandConfig.Sp : 0);
        }

        /// <summary>ラバを今のランクから add だけ上げる SP。</summary>
        internal static int MuleCost(SkillState st, int add)
        {
            int c = 0;
            for (int r = st.Mule + 1; r <= Math.Min(SkillSystemConfig.MuleMax, st.Mule + add); r++) c += SkillSystemConfig.MuleSp(r);
            return c;
        }

        private static int LevelsCost(Player p, SkillState st, Dictionary<Skills.SkillType, int> levelAdd, bool alreadyApplied)
        {
            int cost = 0;
            foreach (var kv in levelAdd)
            {
                if (kv.Value <= 0) continue;
                float shown = p.GetSkills().GetSkillLevel(kv.Key) - (alreadyApplied ? kv.Value : 0);
                for (int i = 0; i < kv.Value; i++) cost += SkillState.LevelCost(shown + i);
            }
            return cost;
        }

        /// <summary>振り直し: 品を払い、能力値と買ったレベルを全部戻す。</summary>
        internal static bool Respec(Player p, out string why)
        {
            why = "";
            SkillState st = Of(p);
            if (st == null) { why = "off"; return false; }
            string item = SkillSystemConfig.RItem();
            int amount = SkillSystemConfig.RAmount();
            GameObject prefab = ObjectDB.instance == null ? null : ObjectDB.instance.GetItemPrefab(item);
            ItemDrop drop = prefab == null ? null : prefab.GetComponent<ItemDrop>();
            if (drop == null) { why = "item"; return false; }
            Inventory inv = p.GetInventory();
            string name = drop.m_itemData.m_shared.m_name;
            if (inv.CountItems(name) < amount) { why = "count"; return false; }
            if (SkillMule.HasItemsInMuleRows(p, st)) { why = "mule"; return false; }   // ラバの段が消えると中の物が落ちるので、先に空けてもらう
            inv.RemoveItem(name, amount);
            ResetAll(st);
            Save(p, st);
            SkillMule.Sync(p, st);
            Plugin.Log.LogInfo($"{Tag} 振り直した（{item}×{amount}）");
            return true;
        }

        internal static Sprite RespecIcon()
        {
            GameObject prefab = ObjectDB.instance == null ? null : ObjectDB.instance.GetItemPrefab(SkillSystemConfig.RItem());
            ItemDrop d = prefab == null ? null : prefab.GetComponent<ItemDrop>();
            return d == null ? null : d.m_itemData.GetIcon();
        }

        internal static bool IsMelee(Skills.SkillType t) =>
            t == Skills.SkillType.Swords || t == Skills.SkillType.Knives || t == Skills.SkillType.Clubs || t == Skills.SkillType.Polearms
            || t == Skills.SkillType.Spears || t == Skills.SkillType.Axes || t == Skills.SkillType.Unarmed;
    }

    /// <summary>
    /// 能力値の効き（2026-11-19 作者「力や活力といったメインステータスたちだね。あれを、1SPあたりの上昇量をDADみたいにしてほしい」・選択式「DaD の数字をそのまま使う」）。
    /// 曲線は DarkAndDarkerProject の knowledge「能力値の効果と計算式」の全曲線の表（Wiki Template:Stats_Data 版 68908＝Hotfix 128-1）。
    /// SP 0 を DaD の 15（ほぼ全部の曲線で素の状態）に当て、DaD の「15＋振った点」の値から「15」の値を引いた分を足す。DaD の 100 を超えた先は伸びない。
    ///   力: 近接の物理（物理力ボーナス）／器用さ: 弓・クロスボウ（物理力ボーナス）・引きと装填の速さ（行動速度＝敏捷×0.25＋器用さ×0.75）
    ///   活力: 最大体力（基礎体力＝力×0.25＋活力×0.75。力も少し体力になる）・体力の回復（体力回復）
    ///   敏捷: 移動速度（DaD の移動 300 に足す値を % に）／意志: 魔法のダメージ（魔法力ボーナス）
    ///   知識: エイトル消費（詠唱速度の伸び d を 1−1/(1+d) の軽さに）／手腕: 採集でもう1つ（CDR）・装備の付け外しの速さ（通常インタラクト速度＝器用さ×0.25＋手腕×0.75）
    ///   DaD に無い効き（運べる重さ・最大スタミナ・回避と攻撃のスタミナ）: 設定の「1点」を 0〜35 点に、35〜85 点は半分、85 点から4分の1。
    /// AttrCurve=linear なら前の形（振った点 × 設定の「1点」）。
    /// </summary>
    internal static class AttrCurves
    {
        private static readonly float[] PhysX = { 15f, 50f, 100f }, PhysY = { 0f, 35f, 60f };
        private static readonly float[] HpX = { 0f, 50f, 70f, 80f, 100f }, HpY = { 70f, 170f, 190f, 197.5f, 207.5f };
        private static readonly float[] RegX = { 15f, 25f, 35f, 84f, 100f }, RegY = { 0f, 70f, 120f, 218f, 250f };
        private static readonly float[] MovX = { 15f, 45f, 65f, 100f }, MovY = { 0f, 30f, 40f, 51.67f };
        private static readonly float[] ActX = { 15f, 25f, 41f, 50f, 100f }, ActY = { 0f, 10f, 34f, 43f, 68f };
        private static readonly float[] MagX = { 15f, 25f, 40f, 50f, 100f }, MagY = { 0f, 30f, 60f, 70f, 95f };
        private static readonly float[] CastX = { 1f, 30f, 40f, 100f }, CastY = { -95f, 50f, 80f, 200f };
        private static readonly float[] CdrX = { 0f, 20f, 50f, 100f }, CdrY = { -30f, 10f, 40f, 65f };
        private static readonly float[] IntX = { 15f, 25f, 35f, 84f, 100f }, IntY = { 0f, 70f, 120f, 218f, 250f };

        private static float Lerp(float x, float[] xs, float[] ys)
        {
            if (x <= xs[0]) return ys[0];
            for (int i = 1; i < xs.Length; i++)
                if (x <= xs[i]) return ys[i - 1] + (ys[i] - ys[i - 1]) * (x - xs[i - 1]) / (xs[i] - xs[i - 1]);
            return ys[ys.Length - 1];
        }

        /// <summary>DaD の曲線で、素（15）から v 点ぶん上げたときの伸び。</summary>
        internal static float Gain(float[] xs, float[] ys, float v) => Lerp(15f + Mathf.Max(0f, v), xs, ys) - Lerp(15f, xs, ys);

        /// <summary>DaD に無い効き: 0〜35 点は1点 v、35〜85 点は半分、85 点から4分の1。</summary>
        internal static float Halving(int p, float v) => (Mathf.Min(p, 35) + Mathf.Clamp(p - 35, 0, 50) * 0.5f + Mathf.Max(0, p - 85) * 0.25f) * v;

        /// <summary>その効きの量（% の効きは %、体力・重さ・スタミナはその数）。a は効きの元の能力値（linear のときに使う）。</summary>
        internal static float Effect(int[] at, Attr a, string key, ConfigEntry<float> e)
        {
            float v = SkillSystemConfig.F(key, e);
            if (!SkillSystemConfig.Dad()) return at[(int)a] * v;
            int str = at[0], vig = at[1], agi = at[2], dex = at[3], wil = at[4], kno = at[5], res = at[6];
            switch (key)
            {
                case "StrM": return Gain(PhysX, PhysY, str);
                case "VigH": return Gain(HpX, HpY, 0.25f * str + 0.75f * vig);
                case "VigR": return Gain(RegX, RegY, vig);
                case "AgiV": return Gain(MovX, MovY, agi) / 3f;   // DaD の移動 300 に足す値 → %
                case "DexR": return Gain(PhysX, PhysY, dex);
                case "DexD": return Gain(ActX, ActY, 0.25f * agi + 0.75f * dex);
                case "WilM": return Gain(MagX, MagY, wil);
                case "KnoE": return Gain(CastX, CastY, kno);   // 詠唱の速さ +%（2026-11-25 から速さそのもの。前はエイトルの軽さに換えていた）
                case "ResP": return Gain(CdrX, CdrY, res);
                case "ResA": return Gain(IntX, IntY, 0.25f * dex + 0.75f * res);
                default: return Halving(at[(int)a], v);   // StrC・AgiS・AgiD・DexS
            }
        }
    }

    /// <summary>
    /// ラバ: ランク N でプレイヤーの印 EverheimMule1〜N を付け、ExtraSlots に段の判定をやり直させる。
    /// 段を足す・重さを半分にする計算は ExtraSlots がする（設定: Extra row k の Player key = EverheimMule{k}・Lightened slots は Only extra rows）。
    /// ExtraSlots が無い間は行を出さず、印も触らない（ExtraSlots は soft な依存。リフレクションで呼ぶ）。
    /// </summary>
    internal static class SkillMule
    {
        public const string KeyPrefix = "EverheimMule";
        public const string Guid = "shudnal.ExtraSlots";
        private static System.Reflection.MethodInfo _update;
        private static bool _looked;

        internal static bool Available() => BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(Guid);

        /// <summary>持ち物の元の段数（バニラのポケットを含む・invrows）。ラバの段はこの下に足される。</summary>
        internal static int NativeRows(Player p) => p != null && p.TryGetUniqueKeyValue(Player.InventoryRowsKey, out string v) && int.TryParse(v, out int r) ? Mathf.Clamp(r, 0, 9) : 4;

        internal static bool HasItemsInMuleRows(Player p, SkillState st)
        {
            if (p == null || st == null || st.MuleActive <= 0 || !Available()) return false;
            int from = NativeRows(p), to = from + st.MuleActive;   // 今ある段（オフの間は段が無い）
            foreach (ItemDrop.ItemData it in p.GetInventory().GetAllItems())
                if (it.m_gridPos.y >= from && it.m_gridPos.y < to) return true;
            return false;
        }

        internal static void Sync(Player p, SkillState st)
        {
            if (p == null || st == null || p != Player.m_localPlayer || !Available()) return;
            try
            {
                bool changed = false;
                for (int k = 1; k <= SkillSystemConfig.MuleMax; k++)
                {
                    string key = KeyPrefix + k;
                    bool want = k <= st.MuleActive, has = p.HaveUniqueKey(key);
                    if (want == has) continue;
                    if (want) p.AddUniqueKey(key); else p.RemoveUniqueKey(key);
                    changed = true;
                }
                if (!changed) return;
                if (!_looked)
                {
                    _looked = true;
                    Type api = AccessTools.TypeByName("ExtraSlots.API");
                    _update = api == null ? null : AccessTools.Method(api, "UpdateSlots");
                    if (_update == null) Plugin.Log.LogWarning($"{SkillSystem.Tag} ExtraSlots.API.UpdateSlots が見つからない（段は次に入り直したときに変わる）");
                }
                _update?.Invoke(null, null);
                Plugin.Log.LogInfo($"{SkillSystem.Tag} ラバ: ランク {st.Mule}・効いている {st.MuleActive}（印 {KeyPrefix}1〜{st.MuleActive}）");
            }
            catch (Exception e) { FirstN.Log("ss_mule", 3, $"{SkillSystem.Tag} ラバの印で落ちた: {e}"); }
        }
    }

    // ======================= 効き =======================

    /// <summary>買ったレベルを足す（バニラのスキル画面は GetSkillLevel と m_level の差を緑の「+N」で出す）。</summary>
    [HarmonyPatch(typeof(Skills), nameof(Skills.GetSkillLevel))]
    internal static class SkillSystem_GetSkillLevel
    {
        private static void Postfix(Player ___m_player, Skills.SkillType skillType, ref float __result)
        {
            if (skillType == Skills.SkillType.None) return;
            SkillState st = SkillSystem.Of(___m_player);
            if (st == null) return;
            int b = st.BoughtOf(skillType);
            if (b > 0) __result += b;
        }
    }

    [HarmonyPatch(typeof(Skills), nameof(Skills.RaiseSkill))]
    internal static class SkillSystem_RaiseSkill
    {
        private static void Postfix(Player ___m_player)
        {
            try { SkillSystem.UpdateMax(___m_player); }
            catch (Exception e) { FirstN.Log("ss_raise", 3, $"{SkillSystem.Tag} 合計の更新で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    internal static class SkillSystem_OnSpawned
    {
        private static void Postfix(Player __instance)
        {
            try
            {
                if (__instance != Player.m_localPlayer) return;
                SkillSystem.UpdateMax(__instance);
                SkillState st = SkillSystem.Of(__instance);
                SkillMule.Sync(__instance, st);
                if (st != null) Plugin.Log.LogInfo($"{SkillSystem.Tag} 出現: 合計 {Mathf.FloorToInt(__instance.GetSkills().GetTotalSkill())}・最高 {st.MaxTotal}・本体だけの最高 {st.MaxVanilla}（数えるのは {(SkillSystemConfig.ModSkills() ? "全部" : "本体だけ")}）・SP {st.Earned}（残り {st.Available}）");
                SkillSystemSelfTest.Schedule(__instance);
            }
            catch (Exception e) { FirstN.Log("ss_spawn", 3, $"{SkillSystem.Tag} 出現の処理で落ちた: {e}"); }
        }
    }

    /// <summary>
    /// 死んで失ったスキルの分だけ SP も失う（2026-11-23 作者「死で失うスキルポイント分、SPも消えるようにしてほしい。もし所有SPが0なら、SP獲得までのゲージを-1みたいな感じで借金させてほしい」）。
    /// `Skills.OnDeath` の前後で合計を比べ、下がった分（保護・他の mod の戻しが済んだ後の実際の差）を数える最高から引く。
    /// 使える SP が足りない分は Bank がマイナス＝借金になり、登り直して返すまで次の SP は増えない。死の処理は死んだ本人の PC だけで走る。
    /// </summary>
    [HarmonyPatch(typeof(Skills), nameof(Skills.OnDeath))]
    internal static class SkillSystem_DeathLoss
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Player ___m_player, out float[] __state)
        {
            __state = null;
            try
            {
                if (___m_player == null || SkillSystem.Of(___m_player) == null) return;
                __state = new[] { ___m_player.GetSkills().GetTotalSkill(), SkillSystem.VanillaTotal(___m_player) };
            }
            catch (Exception e) { FirstN.Log("ss_death_pre", 3, $"{SkillSystem.Tag} 死の前の合計で落ちた: {e.Message}"); }
        }

        [HarmonyPriority(Priority.Last)]   // スキルの保護（SkillProtection）と他の mod の戻しの後に測る
        private static void Postfix(Player ___m_player, float[] __state)
        {
            if (__state == null) return;
            try { SkillSystem.DeathLoss(___m_player, __state[0], __state[1]); }
            catch (Exception e) { FirstN.Log("ss_death", 3, $"{SkillSystem.Tag} 死の SP の処理で落ちた: {e}"); }
        }
    }

    /// <summary>力（近接の物理）・器用さ（弓とクロスボウ）・意志（魔法）のダメージ。</summary>
    [HarmonyPatch(typeof(SEMan), nameof(SEMan.ModifyAttack))]
    internal static class SkillSystem_ModifyAttack
    {
        private static readonly AccessTools.FieldRef<SEMan, Character> Ch = AccessTools.FieldRefAccess<SEMan, Character>("m_character");

        private static void Postfix(SEMan __instance, Skills.SkillType skill, ref HitData hitData)
        {
            Player p = Ch(__instance) as Player;
            if (p == null || p != Player.m_localPlayer || hitData == null) return;
            if (SkillSystem.IsMelee(skill))
            {
                float f = 1f + SkillSystem.AttrFactor(p, Attr.Strength, "StrM", SkillSystemConfig.StrMeleePct);
                hitData.m_damage.m_blunt *= f; hitData.m_damage.m_slash *= f; hitData.m_damage.m_pierce *= f;
            }
            else if (skill == Skills.SkillType.Bows || skill == Skills.SkillType.Crossbows)
                hitData.m_damage.Modify(1f + SkillSystem.AttrFactor(p, Attr.Dexterity, "DexR", SkillSystemConfig.DexRangedPct));
            // 意志の魔法は 2026-11-25 から「魔法のスキル +」（MagicTuning の実効スキル）。ダメージの倍率は掛けない
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.GetMaxCarryWeight))]
    internal static class SkillSystem_Carry
    {
        private static void Postfix(Player __instance, ref float __result)
        {
            __result += SkillSystem.AttrFactor(__instance, Attr.Strength, "StrC", SkillSystemConfig.StrCarry, 1f);
        }
    }

    [HarmonyPatch(typeof(Player), "GetTotalFoodValue")]
    internal static class SkillSystem_Food
    {
        private static void Postfix(Player __instance, ref float hp, ref float stamina)
        {
            hp += SkillSystem.AttrFactor(__instance, Attr.Vigor, "VigH", SkillSystemConfig.VigHp, 1f);
            stamina += SkillSystem.AttrFactor(__instance, Attr.Agility, "AgiS", SkillSystemConfig.AgiStamina, 1f);
        }
    }

    internal static class SkillSystem_SeOwner
    {
        internal static readonly AccessTools.FieldRef<SEMan, Character> Ch = AccessTools.FieldRefAccess<SEMan, Character>("m_character");
        internal static Player Local(SEMan se) { Player p = Ch(se) as Player; return p != null && p == Player.m_localPlayer ? p : null; }
    }

    [HarmonyPatch(typeof(SEMan), nameof(SEMan.ModifyHealthRegen))]
    internal static class SkillSystem_Regen
    {
        private static void Postfix(SEMan __instance, ref float regenMultiplier)
        {
            Player p = SkillSystem_SeOwner.Local(__instance);
            if (p != null) regenMultiplier *= 1f + SkillSystem.AttrFactor(p, Attr.Vigor, "VigR", SkillSystemConfig.VigRegenPct);
        }
    }

    [HarmonyPatch(typeof(SEMan), nameof(SEMan.ModifyDodgeStaminaUsage))]
    internal static class SkillSystem_Dodge
    {
        private static void Postfix(SEMan __instance, ref float staminaUse)
        {
            Player p = SkillSystem_SeOwner.Local(__instance);
            if (p != null) staminaUse *= Mathf.Max(0f, 1f - SkillSystem.AttrFactor(p, Attr.Agility, "AgiD", SkillSystemConfig.AgiDodgePct));
        }
    }

    [HarmonyPatch(typeof(SEMan), nameof(SEMan.ModifyAttackStaminaUsage))]
    internal static class SkillSystem_AttackStamina
    {
        private static void Postfix(SEMan __instance, ref float staminaUse)
        {
            Player p = SkillSystem_SeOwner.Local(__instance);
            if (p != null) staminaUse *= Mathf.Max(0f, 1f - SkillSystem.AttrFactor(p, Attr.Dexterity, "DexS", SkillSystemConfig.DexStaminaPct));
        }
    }

    /// <summary>器用さ: 弓を引く速さ（引いている時間の進みを早める）。</summary>
    [HarmonyPatch(typeof(Player), "UpdateAttackBowDraw")]
    internal static class SkillSystem_BowDraw
    {
        private static void Prefix(Player __instance, ref float dt)
        {
            if (__instance == Player.m_localPlayer) dt *= 1f + SkillSystem.AttrFactor(__instance, Attr.Dexterity, "DexD", SkillSystemConfig.DexDrawPct);
        }
    }

    /// <summary>器用さ: クロスボウの装填の速さ（手に持っている武器だけ）。</summary>
    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetWeaponLoadingTime))]
    internal static class SkillSystem_Reload
    {
        private static void Postfix(ItemDrop.ItemData __instance, ref float __result)
        {
            Player p = Player.m_localPlayer;
            if (p == null || p.GetCurrentWeapon() != __instance) return;
            __result /= 1f + SkillSystem.AttrFactor(p, Attr.Dexterity, "DexD", SkillSystemConfig.DexDrawPct);
        }
    }

    // 知識は 2026-11-25 から「詠唱の速さ」（MagicTuning.CastSpeed で装備の分と足し算）。エイトルの消費は下げない

    /// <summary>手腕: 採集でもう1つ取れる（拾った人の手元に出す）。🔴 伐採・採掘の量と製作・修理はまだ当てていない。</summary>
    [HarmonyPatch(typeof(Pickable), nameof(Pickable.Interact))]
    internal static class SkillSystem_Pick
    {
        private static void Postfix(Pickable __instance, Humanoid character, bool __result)
        {
            Player p = character as Player;
            if (!__result || p == null || p != Player.m_localPlayer || __instance.m_itemPrefab == null) return;
            float chance = SkillSystem.AttrFactor(p, Attr.Resourcefulness, "ResP", SkillSystemConfig.ResPickPct);
            if (chance <= 0f || UnityEngine.Random.value >= chance) return;
            Vector3 pos = p.transform.position + Vector3.up;
            UnityEngine.Object.Instantiate(__instance.m_itemPrefab, pos, Quaternion.identity);
        }
    }

    /// <summary>
    /// 手腕: 物へのダメージ。自分が殴った木・倒木・岩・鉱脈・壊せる物・建物の傷を、手腕の分だけ増やす（殴った人の端末で、持ち主へ送る前に掛ける）。
    /// </summary>
    [HarmonyPatch]
    internal static class SkillSystem_ObjectDamage
    {
        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            foreach (System.Type t in new[] { typeof(TreeBase), typeof(TreeLog), typeof(MineRock), typeof(MineRock5), typeof(Destructible), typeof(WearNTear) })
            {
                System.Reflection.MethodInfo m = AccessTools.Method(t, "Damage", new[] { typeof(HitData) });
                if (m != null) yield return m;
            }
        }

        private static void Prefix(HitData hit)
        {
            Player p = Player.m_localPlayer;
            if (hit == null || p == null || !SkillSystemConfig.On() || hit.m_attacker != p.GetZDOID()) return;
            float k = SkillSystem.AttrFactor(p, Attr.Resourcefulness, "ResO", SkillSystemConfig.ResObjPct);
            if (k > 0f) hit.ApplyModifier(1f + k);
        }
    }

    /// <summary>
    /// 手腕: 装備の付け外しの速さ。行動の待ち行列（MinorActionData）の先頭が Equip / Unequip のときだけ、進む時間を早める。
    /// 待ち行列の進みは UpdateActionQueue の dt だけで決まるので、進みの表示（輪）も同じ速さで縮む。装填（Reload）は器用さの側なので触らない。
    /// </summary>
    [HarmonyPatch(typeof(Player), "UpdateActionQueue")]
    internal static class SkillSystem_EquipSpeed
    {
        private static readonly AccessTools.FieldRef<Player, List<Player.MinorActionData>> Queue =
            AccessTools.FieldRefAccess<Player, List<Player.MinorActionData>>("m_actionQueue");

        private static void Prefix(Player __instance, ref float dt)
        {
            if (__instance != Player.m_localPlayer || !SkillSystemConfig.On()) return;
            List<Player.MinorActionData> q = Queue(__instance);
            if (q == null || q.Count == 0) return;
            Player.MinorActionData.ActionType type = q[0].m_type;
            if (type != Player.MinorActionData.ActionType.Equip && type != Player.MinorActionData.ActionType.Unequip) return;
            dt *= 1f + SkillSystem.AttrFactor(__instance, Attr.Resourcefulness, "ResA", SkillSystemConfig.ResActPct);
        }
    }

    // ======================= 武器の技の道筋 =======================

    /// <summary>
    /// 武器の技（20 レベルごとに1つ・2026-11-14 作者「今は、経路だけ」）。表 `BepInEx/config/Everheim/techniques.tsv` の1行＝1技。
    ///   列: skill（SkillType の名前）・level（開くレベル）・id・name・anim（仮。`bundle:<名前>` は後で作者のモーション）・dmg（倍率）・stamina・cooldown（秒）。
    ///   開いたかは表示のレベル（使った分＋買った分）で見る。開いても知らせない（「気づいたら使えるようになっていた」）。
    ///   出し方（どの入力で出すか）はモーションのセッションで決める。ここにあるのは「今使える技の一覧」と「技を1つ出す」入口まで。
    /// </summary>
    internal sealed class Technique
    {
        public Skills.SkillType Skill;
        public int Level;
        public string Id, Name, Anim;
        public float Damage = 1f, Stamina = -1f, Cooldown = 5f;
        /// <summary>覚えた・外したの記録に使う名前（スキル:id）。</summary>
        public string Key => Skill + ":" + Id;
    }

    internal static class Techniques
    {
        public const string FileName = "techniques.tsv";
        private static List<Technique> _all = new List<Technique>();
        private static string _sig;
        private static readonly Dictionary<string, float> _readyAt = new Dictionary<string, float>();

        internal static string PathOf() => Path.Combine(Path.Combine(Paths.ConfigPath, "Everheim"), FileName);

        private const string Header =
            "# Everheim の武器の技（105_SkillSystem）。1行＝1技。タブ区切り。# で始まる行は読まない。\n" +
            "# skill\tlevel\tid\tname\tanim\tdmg\tstamina\tcooldown\n";

        internal static void Init()
        {
            string path = PathOf();
            try
            {
                if (!File.Exists(path)) { Directory.CreateDirectory(Path.GetDirectoryName(path)); File.WriteAllText(path, Header, new UTF8Encoding(false)); }
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{SkillSystem.Tag} 技の表を作れなかった: {e.Message}"); }
            ServerConfig.Register("ssTech", () => { try { return File.Exists(path) ? File.ReadAllText(path) : ""; } catch { return ""; } });
        }

        internal static List<Technique> All()
        {
            string text = ServerConfig.GetString("ssTech", null);
            if (text == null) { try { text = File.Exists(PathOf()) ? File.ReadAllText(PathOf()) : ""; } catch { text = ""; } }
            if (text == _sig) return _all;
            _sig = text;
            var list = new List<Technique>();
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.Length == 0 || line.StartsWith("#")) continue;
                string[] c = line.Split('\t');
                Skills.SkillType st;
                int lv;
                if (c.Length < 4 || !Enum.TryParse(c[0].Trim(), true, out st) || !int.TryParse(c[1].Trim(), out lv)) { FirstN.Log("tech_bad", 5, $"{SkillSystem.Tag} 技の表の読めない行: {line}"); continue; }
                var t = new Technique { Skill = st, Level = lv, Id = c[2].Trim(), Name = NameFor(st, c[2].Trim(), c[3].Trim()), Anim = c.Length > 4 ? c[4].Trim() : "" };
                float f;
                if (c.Length > 5 && float.TryParse(c[5], NumberStyles.Float, CultureInfo.InvariantCulture, out f)) t.Damage = f;
                if (c.Length > 6 && float.TryParse(c[6], NumberStyles.Float, CultureInfo.InvariantCulture, out f)) t.Stamina = f;
                if (c.Length > 7 && float.TryParse(c[7], NumberStyles.Float, CultureInfo.InvariantCulture, out f)) t.Cooldown = f;
                list.Add(t);
            }
            _all = list.OrderBy(t => t.Skill).ThenBy(t => t.Level).ToList();
            Plugin.Log.LogInfo($"{SkillSystem.Tag} 技の表を読んだ: {_all.Count} 件");
            return _all;
        }

        /// <summary>
        /// 技の名前（2026-11-19 作者「あるやつには絶対に名前を付けよう」）。表の name が空か段の呼び名（特技・秘技・奥義）のままなら、
        /// その武器で3つの mod が出す技（片手の武器の型・各 mod の設定の節の名前から）に当てた名前を返す。表に名前を書けばそちらが勝つ。
        ///   mm94＝MM94 SpecialAttack・sa＝SecondaryAttacks の近接の型・keen＝KeenCombat。
        /// </summary>
        internal static string NameFor(Skills.SkillType skill, string id, string tableName)
        {
            bool generic = string.IsNullOrEmpty(tableName) || tableName == "特技" || tableName == "秘技" || tableName == "奥義" || tableName == "-";
            if (!generic) return tableName;
            bool ja = Localization.instance == null || Localization.instance.GetSelectedLanguage() == "Japanese";
            if (BuiltinNames.TryGetValue(skill + ":" + id.ToLowerInvariant(), out string[] n)) return ja ? n[0] : n[1];
            return string.IsNullOrEmpty(tableName) ? id : tableName;
        }

        private static readonly Dictionary<string, string[]> BuiltinNames = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            // MM94 SpecialAttack（Lv20）
            { "Swords:mm94", new[] { "連環剣", "Sword Chain" } },            // SwordChain（片手剣の3連撃）
            { "Knives:mm94", new[] { "煙隠れ", "Smoke Vanish" } },           // SmokeVanish（煙玉・敵の目をそらす）
            { "Clubs:mm94", new[] { "脳天割り", "Concussion Blow" } },       // ConcussionBlow（よろめかせる一撃）
            { "Axes:mm94", new[] { "鉤投げ", "Hatchet Hook" } },             // HatchetHook（投げて刺さる手斧）
            { "Polearms:mm94", new[] { "螺旋突き", "Spiral Thrust" } },      // SpiralThrust
            { "Spears:mm94", new[] { "縫い止め", "Spear Pin" } },            // SpearPin（刺さって足を止める）
            { "Unarmed:mm94", new[] { "破滅の拳", "Doom Fist" } },           // DoomFist
            { "Bows:mm94", new[] { "狩人の斉射", "Hunter's Volley" } },      // HuntersVolley
            { "Crossbows:mm94", new[] { "眠りの矢", "Tranquilizer Bolt" } }, // TranquilizerBolt
            { "ElementalMagic:mm94", new[] { "杖の解放", "Staff Release" } }, // 杖ごとに GlacialBreath・NatureMend・Repulse・StormField
            // SecondaryAttacks の近接の型（Lv40）
            { "Swords:sa", new[] { "裂け目の軌跡", "Rift Trail" } },         // riftTrail（片手剣）
            { "Knives:sa", new[] { "忍び寄り", "Sneak Ambush" } },           // sneakAmbush
            { "Clubs:sa", new[] { "打ち上げ", "Launch Slam" } },             // launchSlam
            { "Axes:sa", new[] { "戻り斧", "Boomerang" } },                  // boomerang（片手斧）
            { "Polearms:sa", new[] { "回転薙ぎ", "Spinning Sweep" } },       // spinningSweep
            { "Spears:sa", new[] { "槍の雨", "Spear Rain" } },               // spearRain
            { "Unarmed:sa", new[] { "連撃の吹き飛ばし", "Knockback Chain" } }, // knockbackChain
            { "Pickaxes:sa", new[] { "亀裂の一線", "Fracture Line" } },      // fractureLine
            // KeenCombat（Lv60）
            { "Swords:keen", new[] { "瞬閃", "Blink Strike" } },             // Sword Blink Strike
            { "Knives:keen", new[] { "暗殺", "Assassination" } },            // Knife Assassination
            { "Clubs:keen", new[] { "鉄壁", "Bulwark" } },                   // Mace Bulwark
            { "Axes:keen", new[] { "狂斧", "Frenzy" } },                     // Axe Frenzy
            { "Polearms:keen", new[] { "隼の連撃", "Falcon Blitz" } },       // Atgeir Falcon Blitz
            { "Unarmed:keen", new[] { "猛襲", "Onslaught" } },               // Fist Onslaught
            { "Bows:keen", new[] { "原始の鼓舞", "Primal Rally" } },         // Bow Primal Rally
            { "Crossbows:keen", new[] { "速射", "Rapid Fire" } },            // Crossbow Rapid Fire
            { "ElementalMagic:keen", new[] { "大いなる魔法", "Grand Spell" } }, // 杖ごとに Meteor Strike・Ice Nova・Ragnarok・Regeneration・Thunderstruck
            { "BloodMagic:keen", new[] { "血の儀式", "Blood Rite" } },       // Charred Requiem・Sanctuary
        };

        /// <summary>そのスキルの技（開いているかどうかに関わらず）。スキル画面の印に使う。</summary>
        internal static List<Technique> Of(Skills.SkillType t) => All().Where(x => x.Skill == t).ToList();

        /// <summary>今その武器で使える技（表示のレベルが開くレベル以上）。</summary>
        internal static List<Technique> Available(Player p, ItemDrop.ItemData weapon)
        {
            if (p == null || weapon == null) return new List<Technique>();
            Skills.SkillType t = weapon.m_shared.m_skillType;
            float lv = p.GetSkills().GetSkillLevel(t);
            return All().Where(x => x.Skill == t && lv >= x.Level && SkillLoadout.Usable(p, x)).ToList();
        }

        /// <summary>技を1つ出す入口: 武器の2つ目の攻撃を、その場だけ技の内容に差し替えて出す。</summary>
        internal static bool TryUse(Player p, Technique t, out string why)
        {
            why = "";
            ItemDrop.ItemData w = p == null ? null : p.GetCurrentWeapon();
            if (w == null) { why = "weapon"; return false; }
            if (!Available(p, w).Contains(t)) { why = "locked"; return false; }
            float ready;
            if (_readyAt.TryGetValue(t.Id, out ready) && Time.time < ready) { why = "cooldown"; return false; }
            if (Backstep.IsTechnique(t.Anim))   // anim 列が backstep[:距離[:秒]] の技は、武器を振らずに跳び退く（Backstep.cs）
            {
                if (!Backstep.UseAsTechnique(p, t, out why)) return false;
                _readyAt[t.Id] = Time.time + t.Cooldown;
                return true;
            }
            Attack baseAtk = w.m_shared.m_secondaryAttack != null && !string.IsNullOrEmpty(w.m_shared.m_secondaryAttack.m_attackAnimation)
                ? w.m_shared.m_secondaryAttack : w.m_shared.m_attack;
            if (baseAtk == null) { why = "attack"; return false; }
            Attack atk = baseAtk.Clone();
            if (!string.IsNullOrEmpty(t.Anim) && !t.Anim.StartsWith("bundle:", StringComparison.Ordinal) && t.Anim != "-") atk.m_attackAnimation = t.Anim;
            atk.m_damageMultiplier *= t.Damage;
            if (t.Stamina >= 0f) atk.m_attackStamina = t.Stamina;
            Attack saved = w.m_shared.m_secondaryAttack;
            bool ok;
            try
            {
                w.m_shared.m_secondaryAttack = atk;
                ok = p.StartAttack(null, true);
            }
            finally { w.m_shared.m_secondaryAttack = saved; }
            if (ok) _readyAt[t.Id] = Time.time + t.Cooldown;
            else why = "start";
            return ok;
        }
    }

    [HarmonyLib.HarmonyPatch(typeof(Player), nameof(Player.Load))]
    internal static class SkillSystemLoadGuard
    {
        [HarmonyLib.HarmonyPriority(HarmonyLib.Priority.First)]
        private static void Prefix(Player __instance) => SkillSystem.Loading = __instance;

        [HarmonyLib.HarmonyPriority(HarmonyLib.Priority.First)]
        private static void Finalizer(Player __instance)
        {
            SkillSystem.AfterLoad(__instance);
            Plugin.Log.LogInfo($"{SkillSystem.Tag} 読み込みが終わったので、技の状態を読み直す");
        }
    }
}
