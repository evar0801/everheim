using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 死亡ペナルティを「全スキル −1 レベル」の固定値にし、**10分の免除を無くす**。
    ///
    /// なぜ要るか（作者の指示・2026-09-15 逐語）:
    ///   「死んだ全スキル-1はすぐに実装してほしいのと、
    ///     バニラの10分間のデスペナ免除タイムはなくしてほしい。」
    ///
    /// 🔴 これは `SkillProtection`（死んでもスキルが減りにくくする）と**真逆の方針**。
    ///   `meadows_design.md` §1 が「死亡ペナルティを固定値化し、旧・負債案は破棄」と決めており、
    ///   そこで `SkillProtection` は退役すると書かれていた。**その退役をここで実施する。**
    ///   ⇒ 両方を同時に有効にしてはいけない。Bind のときに検出して警告を出す。
    ///
    /// ── バニラの実装（`assembly_valheim.dll` の IL を直接読んで確認。記憶で書いていない）──
    ///
    ///   Skills::OnDeath()
    ///     LowerAllSkills(m_DeathLowerFactor * Game::m_skillReductionRate)
    ///
    ///   Skills::LowerAllSkills(float factor)
    ///     foreach (skill in m_skillData)
    ///         skill.m_level -= skill.m_level * factor;   // 🔴 **割合**で減る
    ///         skill.m_accumulator = 0;
    ///
    ///   Player::OnDeath()
    ///     ... if (HardDeath()) { m_skills.OnDeath(); } ...   // 🔴 false なら**丸ごと飛ばす**
    ///
    ///   Player::HardDeath()
    ///     return m_timeSinceDeath > m_hardDeathCooldown;     // 🔴 これが「10分の免除」の正体
    ///
    /// ⇒ 直す場所は2つ:
    ///   ① `Skills::OnDeath` … 割合ではなく**固定で −1 レベル**にする（Prefix で置き換え）
    ///   ② `Player::HardDeath` … **常に true** にして免除を消す（Postfix）
    ///
    /// 🔴 なぜ `LowerAllSkills` を patch しないのか:
    ///   あれは割合を受け取る形なので、「−1 レベル」を表現できない
    ///   （レベル10なら factor=0.1、レベル50なら 0.02 と、スキルごとに変わってしまう）。
    ///   かつコンソールの `resetskill` 等からも呼ばれうるので、死亡経路だけを変えたい意図と合わない。
    ///
    /// 🔴 なぜ `Player::HardDeath` を文字列＋型配列で指定するのか:
    ///   `HardDeath` は **Private**（ダンプで確認）なので `nameof` が使えない。
    ///   そして 2026-09-14 に、型配列を省いた名前だけの指定が
    ///   オーバーロード追加で `Ambiguous match` を起こす事故を見ている（[V-102追記]）。
    ///   引数なしの1つしか無いと分かっていても、**明示しておけば将来増えても壊れない**。
    /// </summary>
    public static class DeathPenaltyConfig
    {
        private const string Section = "63_DeathPenalty";

        public static ConfigEntry<bool>  Enabled;
        public static ConfigEntry<float> LevelsLost;
        public static ConfigEntry<float> MinLevel;
        public static ConfigEntry<int>   TopCount;
        public static ConfigEntry<bool>  RemoveGraceWindow;
        public static ConfigEntry<bool>  LogOnDeath;
        public static ConfigEntry<bool>  SkipSkillsReworked;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "死亡ペナルティを「全スキル −N レベル」の固定値に置き換える。\n" +
                "false ならバニラのまま（レベルに比例した割合で減る）。");

            LevelsLost = config.Bind(
                Section, "LevelsLost", 1.0f,
                "死ぬたびに全スキルから引くレベル数。\n" +
                "🔴 バニラは「今のレベルの数%」なので、高レベルほど痛い。\n" +
                "  ここは固定値なので**低レベルほど相対的に痛い**（レベル2で -1 は半減）。\n" +
                "  0 未満にはならない。");

            TopCount = config.Bind(
                Section, "TopCount", 10,
                new ConfigDescription(
                    "死ぬたびに下げるのは、レベルの高い順にこの数のスキルだけ。同じレベルが並ぶ境目はランダムに選ぶ。0 で全スキル。\n" +
                    "2026-11-26 作者「死んだときのスキルレベル低下を全てのスキルではなく、最も高い上位10スキルを-1するようにしよう。」",
                    new AcceptableValueRange<int>(0, 200)));

            MinLevel = config.Bind(
                Section, "MinLevel", 1.0f,
                "死んで下がっても、この値より下げない（この値以下のスキルは減らさない）。\n" +
                "2026-11-18 作者「死んだら短剣がゼロになったらしい」: -1 の固定値だと、1 前後のスキルが 0 に戻っていた。");

            RemoveGraceWindow = config.Bind(
                Section, "RemoveGraceWindow", true,
                "🔴 バニラの「前回の死から一定時間は無罰」を無くす。\n" +
                "  バニラは Player::HardDeath() が `m_timeSinceDeath > m_hardDeathCooldown` の\n" +
                "  ときだけスキルを減らす。既定の猶予はおよそ10分で、\n" +
                "  その間に何度死んでもスキルは1も減らない。\n" +
                "  true にすると毎回必ず減る。");

            LogOnDeath = config.Bind(
                Section, "LogOnDeath", true,
                "死んだときに、どのスキルがいくつ下がったかをログに出す。");

            SkipSkillsReworked = config.Bind(
                Section, "SkipSkillsReworked", true,
                "🔴 SkillsReworked 2.0 が居るとき、それが持っているスキル（キャラクターのレベル・4つの属性）と、\n" +
                "  属性で上書きするスキル（剣・斧など）には -N を当てない。毒耐性など Everheim の耐性スキルには当てる。\n" +
                "  2.0 は自分で「死ぬとレベルの進み具合の 25% を失う」（Death XP loss）。ここを false にすると、\n" +
                "  Everheim の -1 がキャラクターのレベルにも当たり、続く 25% と合わせて1回の死で約 1.25 レベル下がる\n" +
                "  （属性の -1 は割り振っていない点として戻る）。[V-296追記]");

            // 🔴 真逆の方針のモジュールが同時に動いていないかを、起動時に必ず見る。
            if (Enabled.Value && SkillProtectionConfig.Enabled != null
                && SkillProtectionConfig.Enabled.Value)
            {
                Plugin.Log.LogWarning(
                    "[Everheim] 🔴 63_DeathPenalty と SkillProtection が**両方**有効になっている。" +
                    "前者は「死ぬたび全スキル -" + LevelsLost.Value + "」、" +
                    "後者は「指定スキルを死んでも減らさない」で、狙いが正反対。" +
                    "SkillProtection.Enabled = false にしてください" +
                    "（meadows_design.md §1 で SkillProtection は退役と決めてある）。");
            }

            ServerConfig.Register("dpOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("dpLevels", () => ServerConfig.Num(LevelsLost.Value));
            ServerConfig.Register("dpMin", () => ServerConfig.Num(MinLevel.Value));
            ServerConfig.Register("dpTop", () => TopCount.Value.ToString());
            ServerConfig.Register("dpNoGrace", () => RemoveGraceWindow.Value ? "1" : "0");
            ServerConfig.Register("dpSkipSR", () => SkipSkillsReworked.Value ? "1" : "0");

            Plugin.Log.LogInfo(string.Format(
                "[Everheim] 63_DeathPenalty: {0} / 死亡で全スキル -{1} / 10分の免除を無くす: {2}",
                Enabled.Value ? "有効" : "無効",
                ServerConfig.Num(LevelsLost.Value),
                RemoveGraceWindow.Value ? "はい" : "いいえ"));
        }

        public static bool SkipSkillsReworkedNow
        {
            get { return SkipSkillsReworked != null && ServerConfig.GetInt("dpSkipSR", SkipSkillsReworked.Value ? 1 : 0) == 1; }
        }

        /// <summary>死亡の -N をこのスキルに当てるか。SkillsReworked が持つ・上書きするスキルは当てない（SkipSkillsReworked のとき）。</summary>
        internal static bool ShouldLower(Skills.SkillType type)
        {
            if (!SkipSkillsReworkedNow) return true;
            SkillsReworkedBridge.Init();
            return !SkillsReworkedBridge.OwnsOrManages(type);
        }
    }

    /// <summary>① 割合ではなく固定で下げる。</summary>
    [HarmonyPatch(typeof(Skills), nameof(Skills.OnDeath))]
    public static class Skills_OnDeath_FixedLoss
    {
        /// 🔴 2026-11-26 作者「死んでも減らないスキルがある。知恵とか。もっとある。」
        ///   mod のスキルの部品（SkillManager・Wisdom/Endurance/Hunting/DualWielder/Warfare/Evasion/Packhorse/Tenacity など）は、
        ///   OnDeath の前置き（優先度 400）で自分の割合（blacks7ar の3本は 0%・ほかは 5%）だけ下げ、そのスキルを m_skillData から一時的に外す。
        ///   Everheim の −1 も 400 だったので、先に読み込まれた mod のスキルは −1 から漏れ（知恵・持久・狩猟は 0% なので一切減らない）、
        ///   後から読み込まれた mod のスキルは −1 と −5% の二重だった。
        ///   → この前置きを 700 にして先に回し、全スキルへ −1 を当てたあと、m_skillData を空にして後の前置きに触らせない。
        ///     戻すのは後置き（最優先＝SkillSystem の SP の差し引きの測りより前）と、後始末（落ちたとき）。
        private static readonly AccessTools.FieldRef<Skills, Dictionary<Skills.SkillType, Skills.Skill>> Data =
            AccessTools.FieldRefAccess<Skills, Dictionary<Skills.SkillType, Skills.Skill>>("m_skillData");
        private static Dictionary<Skills, Dictionary<Skills.SkillType, Skills.Skill>> _hidden = new Dictionary<Skills, Dictionary<Skills.SkillType, Skills.Skill>>();

        private static void Hide(Skills s)
        {
            var data = s != null ? Data(s) : null;
            if (data == null || _hidden.ContainsKey(s)) return;
            _hidden[s] = new Dictionary<Skills.SkillType, Skills.Skill>(data);
            data.Clear();
        }

        internal static void Restore(Skills s)
        {
            if (s == null || !_hidden.TryGetValue(s, out var d)) return;
            _hidden.Remove(s);
            var data = Data(s);
            foreach (var kv in d) data[kv.Key] = kv.Value;
        }

        [HarmonyPriority(Priority.First)]   // SkillSystem の SP の差し引き（Priority.Last の後置き）が測る前に戻す
        private static void Postfix(Skills __instance) => Restore(__instance);

        private static void Finalizer(Skills __instance) => Restore(__instance);

        [HarmonyPriority(700)]
        private static bool Prefix(Skills __instance)
        {
            // 🔴 死亡は本人のクライアントで処理されるので、サーバーの値で読む（敵対レビュー B-3。手元の cfg を変えても効かせない）。
            if (DeathPenaltyConfig.Enabled == null
                || ServerConfig.GetInt("dpOn", DeathPenaltyConfig.Enabled.Value ? 1 : 0) != 1)
            {
                return true;   // バニラに任せる
            }

            float lose = ServerConfig.GetFloat("dpLevels", DeathPenaltyConfig.LevelsLost.Value);
            if (lose <= 0f)
            {
                return false;  // 0 を指定したなら「減らさない」。バニラも走らせない
            }

            float floor = Mathf.Max(0f, ServerConfig.GetFloat("dpMin", DeathPenaltyConfig.MinLevel != null ? DeathPenaltyConfig.MinLevel.Value : 1f));
            int touched = 0, left = 0;
            var changed = new System.Text.StringBuilder();
            try
            {
                // GetSkillList() は Public（ダンプで確認）。m_skillData へ触らずに済む。
                // 🔴 SkillsReworked 2.0 の後置きが、キャラクターのレベルと属性の定義もこの一覧に入れる（[V-296追記]）。
                var cand = new List<Skills.Skill>();
                foreach (Skills.Skill skill in __instance.GetSkillList())
                {
                    if (skill == null || skill.m_level <= 0f || skill.m_level <= floor)
                    {
                        continue;
                    }
                    if (skill.m_info != null && !DeathPenaltyConfig.ShouldLower(skill.m_info.m_skill))
                    {
                        left++;   // SkillsReworked に任せる（あちらの Death XP loss が走る）
                        continue;
                    }
                    cand.Add(skill);
                }
                int top = ServerConfig.GetInt("dpTop", DeathPenaltyConfig.TopCount != null ? DeathPenaltyConfig.TopCount.Value : 10);
                foreach (Skills.Skill skill in PickTop(cand, top, s => s.m_level))
                {
                    float before = skill.m_level;
                    skill.m_level = Mathf.Max(floor, skill.m_level - lose);
                    // 🔴 途中の進捗も捨てる。バニラの LowerAllSkills も 0 にしている
                    //    （残すと「-1 したのに次のレベルまであと少し」という妙な状態になる）。
                    skill.m_accumulator = 0f;

                    if (before != skill.m_level)
                    {
                        touched++;
                        if (changed.Length < 300)
                        {
                            changed.Append(skill.m_info != null ? skill.m_info.m_skill.ToString() : "?")
                                   .Append(' ').Append(ServerConfig.Num(before))
                                   .Append("→").Append(ServerConfig.Num(skill.m_level)).Append(' ');
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Everheim] 63_DeathPenalty: 減算で例外: " + e.Message);
                return true;   // 🔴 こちらが壊れたらバニラの処理に戻す（無罰にしない）
            }

            Hide(__instance);   // 後の mod の前置き（自分の割合で下げて外す）に触らせない。後置きで戻す

            if (DeathPenaltyConfig.LogOnDeath.Value)
            {
                Plugin.Log.LogInfo(string.Format(
                    "[Everheim] 死亡: 上位 {4} スキル -{0}（{1} 件が下がった・SkillsReworked に任せた {3} 件） {2}",
                    ServerConfig.Num(lose), touched, changed.ToString().TrimEnd(), left,
                    ServerConfig.GetInt("dpTop", DeathPenaltyConfig.TopCount != null ? DeathPenaltyConfig.TopCount.Value : 10)));
            }

            return false;   // バニラの割合減少は走らせない
        }

        /// <summary>
        /// レベルの高い順に top 件を選ぶ（top &lt;= 0 なら全部）。同じレベルが境目に並ぶときはランダム
        /// （先に混ぜてから、混ぜた順を崩さない並べ方で高い順に並べる）。
        /// </summary>
        internal static List<T> PickTop<T>(List<T> items, int top, Func<T, float> level, System.Random rng = null)
        {
            var list = new List<T>(items);
            if (top <= 0 || list.Count <= top) return list;
            rng = rng ?? new System.Random();
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                T t = list[i]; list[i] = list[j]; list[j] = t;
            }
            var order = new List<KeyValuePair<int, T>>();
            for (int i = 0; i < list.Count; i++) order.Add(new KeyValuePair<int, T>(i, list[i]));
            order.Sort((a, b) => { int c = level(b.Value).CompareTo(level(a.Value)); return c != 0 ? c : a.Key.CompareTo(b.Key); });
            var res = new List<T>(top);
            for (int i = 0; i < top; i++) res.Add(order[i].Value);
            return res;
        }
    }

    /// <summary>② 「前回の死から一定時間は無罰」を無くす。</summary>
    [HarmonyPatch(typeof(Player), "HardDeath", new Type[0])]
    public static class Player_HardDeath_NoGrace
    {
        private static void Postfix(Player __instance, ref bool __result)
        {
            if (DeathPenaltyConfig.RemoveGraceWindow == null
                || ServerConfig.GetInt("dpNoGrace", DeathPenaltyConfig.RemoveGraceWindow.Value ? 1 : 0) != 1)
            {
                return;
            }
            if (!__result)
            {
                // 🔴 ここを通ったということは、バニラなら**今回の死は無罰**だった。
                //    ログに出しておかないと「なぜ減ったのか」が分からない。
                // 🔴 HardDeath は死んだときだけでなく、Player.UpdateStats からも毎物理フレーム（50回/秒）呼ばれる
                //    （猶予中に「スキルが減らない」の状態 SoftDeath を付けるかの判定。ここで true にするので付かない＝正しい）。
                //    ログは死んだ瞬間（体力 0 以下・Character.CheckDeath → OnDeath）の1回だけにする。
                //    直す前は、死ぬたびに猶予のあいだ（約10分）毎秒50行を書いていた（2026-10-30 草原の敵対性評価・逆コンパイルで確認）。
                if (__instance != null && __instance.GetHealth() <= 0f
                    && DeathPenaltyConfig.LogOnDeath != null && DeathPenaltyConfig.LogOnDeath.Value)
                {
                    Plugin.Log.LogInfo(
                        "[Everheim] 死亡: バニラなら猶予時間内で無罰だったが、" +
                        "63_DeathPenalty.RemoveGraceWindow により罰を適用する。");
                }
                __result = true;
            }
        }
    }
}
