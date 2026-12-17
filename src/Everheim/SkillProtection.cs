using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;

namespace Everheim
{
    /// 🔴🔴 **2026-09-15 に退役した。本番の cfg は `SkillProtection.Enabled = false`。**
    ///
    ///   置き換え先: `DeathPenalty.cs`（`[63_DeathPenalty]`）＝ **死ぬたび全スキル −1 レベル**、
    ///   かつ **バニラの「前回の死から約10分は無罰」も消す**（作者の指示・2026-09-15・[V-123]）。
    ///
    ///   🔴 **方針が正反対なので、両方を同時に有効にしてはいけない。**
    ///   こちらは「指定スキルを死んでも減らさない」、あちらは「死ぬたび必ず減らす」。
    ///   両方 true だと `DeathPenaltyConfig.Bind` が起動時に警告を出し、
    ///   検査 `dp04_no_conflict` が FAIL する。
    ///
    ///   **このファイルを消さない理由**: `CLAUDE.md` の status 運用で `deprecated` は
    ///   「取り下げた理由を次の設計の制約として読む」ために残すと決めてある。
    ///   当時の意図（下記）は「魔法の修練を積む気になるように」で、それ自体は否定されていない。
    ///   否定されたのは**手段**（特定スキルだけ保護する）であって、
    ///   代わりに「ペナルティ自体を予測可能な固定値にする」を採った。
    ///
    /// <summary>
    /// 死んでもスキルが減りにくくする。
    ///
    /// なぜ要るか（作者の発案・[V-023] / [V-024]）:
    ///   「この練習で得た経験値は、死んでも消えにくいみたいな要素があればモチベもかなりわく」
    ///
    ///   序盤（草原）に「魔法の修練」という行為を足すのが本題だが、修練で積んだものが
    ///   死ぬたびに削られるなら、そもそも積む気にならない。**保護は修練の前提条件**。
    ///
    /// なぜこれを最初に作るか（[V-024]）:
    ///   序盤施策は3プラン（低4pt / 中14pt / 高27pt）を入れ子で用意して、
    ///   1.0 の中身を見てから選ぶ形にした。この機能は **どのプランにも入る共通の土台**で、
    ///   しかも *コンテンツ追加ではなくバニラ挙動の変更* なので、
    ///   **公式が草原に何を足しても衝突しない**。だから決裁を待たずに着手できる唯一の施策。
    ///
    /// 仕組み:
    ///   `Skills.OnDeath()` を Prefix / Postfix で挟み、保護対象スキルの値を控えて戻す。
    ///   `LowerAllSkills(float)` ではなく `OnDeath()` を挟むのは、
    ///   **死亡経路だけを保護したい**ため（LowerAllSkills はコンソール等からも呼ばれうる）。
    ///
    /// 実測で確認した前提（`refs/dumps/assembly_valheim_pre1.0.txt`。記憶で書いていない）:
    ///   METHOD Skills::OnDeath        Void ()                  : Public
    ///   METHOD Skills::GetSkillList   List&lt;Skill&gt; ()     : Public
    ///   FIELD  Skill::m_level         Single                   : Public
    ///   FIELD  Skill::m_accumulator   Single                   : Public
    ///   FIELD  Skill::m_info          SkillDef                 : Public
    ///   FIELD  SkillDef::m_skill      SkillType                : Public
    ///   → publicize もリフレクションも要らない。
    ///
    /// 🔴 未検証: バニラの死亡時スキル減少率の実数値（`Skills::m_DeathLowerFactor`）。
    ///    これは Unity のインスペクタで設定される値なので dll のダンプには出ない。
    ///    保護率の既定を決めるための基準になるので、実機で1度確かめること。
    /// </summary>
    internal static class SkillProtectionConfig
    {
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> ProtectedSkills;
        public static ConfigEntry<float> ProtectionRate;
        public static ConfigEntry<bool> LogOnDeath;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                "SkillProtection", "Enabled", false,
                "true にすると、死亡時に一部スキルの低下を軽減する。" +
                "🔴 公式が同じことをしたら false にして退役させる（[V-003] 捨てやすく作る）。" +
                "🔴 2026-09-15 に退役（[V-123]）。63_DeathPenalty がサーバーで有効な間は、ここが true でも保護しない。");

            ProtectedSkills = config.Bind(
                "SkillProtection", "ProtectedSkills", "BloodMagic, ElementalMagic",
                "保護するスキル名をカンマ区切りで。バニラの SkillType 名をそのまま書く。" +
                "例: BloodMagic, ElementalMagic, Bows, Blocking。" +
                "空にすると何も保護しない。");

            ProtectionRate = config.Bind(
                "SkillProtection", "ProtectionRate", 1.0f,
                new ConfigDescription(
                    "保護の強さ。1.0 = 全く減らない / 0.5 = 減少量が半分 / 0.0 = 保護しない。",
                    new AcceptableValueRange<float>(0f, 1f)));

            LogOnDeath = config.Bind(
                "SkillProtection", "LogOnDeath", false,
                "true にすると、死亡時に保護したスキルと数値をログへ出す（検証用）。");
        }

        /// <summary>
        /// 設定文字列を SkillType の集合へ。読めない名前は捨てて、ログに1行残す。
        /// 設定ミスで黙って無効になるのが一番困るため。
        /// </summary>
        public static HashSet<Skills.SkillType> ParseProtectedSkills()
        {
            var result = new HashSet<Skills.SkillType>();
            string raw = ProtectedSkills.Value;
            if (string.IsNullOrEmpty(raw))
                return result;

            foreach (string part in raw.Split(','))
            {
                string name = part.Trim();
                if (name.Length == 0)
                    continue;

                try
                {
                    var parsed = (Skills.SkillType)Enum.Parse(typeof(Skills.SkillType), name, true);
                    result.Add(parsed);
                }
                catch (Exception)
                {
                    Plugin.Log.LogWarning(
                        $"[Everheim] SkillProtection: '{name}' というスキルは存在しないので無視した。");
                }
            }

            return result;
        }
    }

    /// <summary>
    /// 死亡時に控えたスキルの値。Prefix → Postfix の受け渡しに使う。
    /// </summary>
    internal struct SkillSnapshot
    {
        public float Level;
        public float Accumulator;
    }

    // 対象: Skills.OnDeath() — public void OnDeath() が実在することを
    // pre1.0 のアセンブリダンプで確認済み。
    [HarmonyPatch(typeof(Skills), nameof(Skills.OnDeath))]
    public static class Skills_OnDeath_Patch
    {
        private static void Prefix(Skills __instance, out Dictionary<Skills.SkillType, SkillSnapshot> __state)
        {
            __state = null;

            if (!SkillProtectionConfig.Enabled.Value)
                return;
            // 🔴 退役（[V-123]）。保護は手元の cfg だけで決まるので、cfg を作り直した人（既定が true だった）だけ
            //    魔法スキルが死んでも減らない、が起きうる。死亡ペナルティがサーバーで有効なら、手元が true でも保護しない
            //    （2026-10-30 草原の敵対性評価）。
            if (DeathPenaltyConfig.Enabled != null
                && ServerConfig.GetInt("dpOn", DeathPenaltyConfig.Enabled.Value ? 1 : 0) == 1)
                return;
            if (SkillProtectionConfig.ProtectionRate.Value <= 0f)
                return;

            var targets = SkillProtectionConfig.ParseProtectedSkills();
            if (targets.Count == 0)
                return;

            var snapshot = new Dictionary<Skills.SkillType, SkillSnapshot>();
            foreach (var skill in __instance.GetSkillList())
            {
                if (skill == null || skill.m_info == null)
                    continue;
                if (!targets.Contains(skill.m_info.m_skill))
                    continue;

                snapshot[skill.m_info.m_skill] = new SkillSnapshot
                {
                    Level = skill.m_level,
                    Accumulator = skill.m_accumulator,
                };
            }

            if (snapshot.Count > 0)
                __state = snapshot;
        }

        private static void Postfix(Skills __instance, Dictionary<Skills.SkillType, SkillSnapshot> __state)
        {
            if (__state == null)
                return;

            float rate = SkillProtectionConfig.ProtectionRate.Value;

            foreach (var skill in __instance.GetSkillList())
            {
                if (skill == null || skill.m_info == null)
                    continue;

                SkillSnapshot before;
                if (!__state.TryGetValue(skill.m_info.m_skill, out before))
                    continue;

                // 減った分を rate の割合だけ戻す。rate=1.0 なら死ぬ前の値に完全に戻る。
                // 「減った分」を基準にするので、m_DeathLowerFactor の実数値を知らなくても正しく効く。
                float restoredLevel = skill.m_level + (before.Level - skill.m_level) * rate;
                float restoredAcc = skill.m_accumulator + (before.Accumulator - skill.m_accumulator) * rate;

                if (SkillProtectionConfig.LogOnDeath.Value)
                {
                    Plugin.Log.LogInfo(
                        $"[Everheim] SkillProtection: {skill.m_info.m_skill} " +
                        $"{before.Level:F2} → {skill.m_level:F2} → {restoredLevel:F2}（保護率 {rate:F2}）");
                }

                skill.m_level = restoredLevel;
                skill.m_accumulator = restoredAcc;
            }
        }
    }
}
