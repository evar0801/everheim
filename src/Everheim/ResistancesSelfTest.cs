using System;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 毒耐性と「死亡の −1 を SkillsReworked の管理するものに当てない」の自己検査（検証専用・専用サーバーだけ・1回の起動で1回）。
    /// ログの形（凍結）: `[ResistancesCheck] PASS|FAIL|SKIP <条件名>: …`、最後に `[ResistancesCheck] done pass=<n> fail=<m>`。
    /// 🔴 プレイヤーが居ないので、毒を実際に食らう流れ・スキル画面・死亡そのものは見ない（受け入れ条件 #1〜#5 は人が要る）。
    /// </summary>
    internal static class ResistancesSelfTest
    {
        private const string Tag = "[ResistancesCheck] ";
        private const float StartDelay = 2f;

        private enum Phase { Idle, Waiting, Done }
        private static Phase _phase = Phase.Idle;
        private static float _readyAt;
        private static int _pass, _fail;

        /// <summary>ZNetScene.Awake の後に呼ぶ（中身は Update で進む）。</summary>
        internal static void Arm() { }

        public static void OnSceneUpdate()
        {
            if (_phase == Phase.Done) return;
            try
            {
                if (ResistancesConfig.SelfTest == null || !ResistancesConfig.SelfTest.Value) { _phase = Phase.Done; return; }
                if (ZNet.instance == null) return;
                if (!ZNet.instance.IsDedicated()) { _phase = Phase.Done; return; }
                bool ready = ZNetScene.instance != null && ObjectDB.instance != null && ObjectDB.instance.m_items.Count > 0;
                float real = Time.realtimeSinceStartup;
                if (_phase == Phase.Idle)
                {
                    if (!ready) return;
                    _readyAt = real;
                    _phase = Phase.Waiting;
                    return;
                }
                if (real - _readyAt < StartDelay || !ready) return;
                _phase = Phase.Done;
                RunAll();
            }
            catch (Exception e)
            {
                _phase = Phase.Done;
                Fail("検査の枠組み", "最後まで走る", e.Message);
                Plugin.Log.LogInfo(Tag + $"done pass={_pass} fail={_fail}");
            }
        }

        private static void RunAll()
        {
            bool sab = ResistancesConfig.SelfTestSabotage != null && ResistancesConfig.SelfTestSabotage.Value;
            Plugin.Log.LogInfo(Tag + $"start sabotage={(sab ? 1 : 0)}");

            // 1. 曲線（設計 §4-1 の表: 0/25/40/50/100 → 0/15/19/21/30%）
            float max = 0.30f;
            float[] lv = { 0f, 25f, 40f, 50f, 100f };
            float[] want = { 0f, 0.15f, 0.1897f, 0.2121f, 0.30f };
            bool ok = true; string got = "";
            float prev = -1f;
            for (int i = 0; i < lv.Length; i++)
            {
                float r = PoisonResist.Reduction(lv[i], max, false);
                got += PoisonResist.N(r * 100f) + "% ";
                if (Mathf.Abs(r - want[i]) > 0.002f || r < prev || r > max + 1e-6f) ok = false;
                prev = r;
            }
            Cond("曲線 √（上限 30%）", ok, "0/15/19/21/30%", got.TrimEnd());

            // 2. 刻み: Lv0 に溜まり 9 を入れると Lv3・残り 2.988（1.0＋1.914＋3.098 を使う）。1回で Raise するとバニラどおり Lv1・残り0
            var skill = new Skills.Skill(PoisonResist.Skill.Def);
            ResistSkill.AddAccumulator(skill, 9f, 100, sab);
            Cond("刻んで上げる（あふれを捨てない）", Mathf.Approximately(skill.m_level, 3f) && Mathf.Abs(skill.m_accumulator - 2.988f) < 0.01f,
                "Lv3・残り 2.988", "Lv" + PoisonResist.N(skill.m_level) + "・残り " + skill.m_accumulator.ToString("0.###"));

            // 3. 上限: Lv39 に大量に入れても 40 で止まる
            var capped = new Skills.Skill(PoisonResist.Skill.Def) { m_level = 39f };
            ResistSkill.AddAccumulator(capped, 10000f, 40, sab);
            ResistSkill.AddAccumulator(capped, 10000f, 40, sab);
            Cond("上限で止まる", Mathf.Approximately(capped.m_level, 40f), "Lv40", "Lv" + PoisonResist.N(capped.m_level));

            // 4. ボスの数の表
            string table = "20,30,40,50,60,70,80,100";
            int c0 = ResistSkill.CapFor(0, table), c2 = ResistSkill.CapFor(2, table), c7 = ResistSkill.CapFor(7, table), c9 = ResistSkill.CapFor(9, table);
            Cond("ボスの数の上限", c0 == 20 && c2 == 40 && c7 == 100 && c9 == 100, "0体20・2体40・7体100・9体100",
                $"0体{c0}・2体{c2}・7体{c7}・9体{c9}");

            // 5. バニラの当て先
            bool poisonField = AccessTools.Field(typeof(SE_Poison), "m_damageLeft") != null;
            bool addPoison = AccessTools.Method(typeof(Character), "AddPoisonDamage", new[] { typeof(float), typeof(short) }) != null;
            Cond("バニラの当て先", poisonField && addPoison, "SE_Poison.m_damageLeft と Character.AddPoisonDamage(float, short)",
                $"m_damageLeft={(poisonField ? 1 : 0)} AddPoisonDamage={(addPoison ? 1 : 0)}");

            // 6. SkillsReworked との橋渡し（居なければ SKIP）
            SkillsReworkedBridge.Init();
            if (!SkillsReworkedBridge.Found)
            {
                Skip("SkillsReworked の橋渡し", "SkillsReworked が居ない（missing=" + string.Join(",", SkillsReworkedBridge.Missing) + "）");
                Skip("死亡の −1 の当て先", "SkillsReworked が居ない");
            }
            else
            {
                bool? mine = SkillsReworkedBridge.IsManaged(PoisonResist.Skill.Id);
                bool? swords = SkillsReworkedBridge.IsManaged(Skills.SkillType.Swords);
                Cond("SkillsReworked の橋渡し", mine == false && swords == true && SkillsReworkedBridge.Patched,
                    "毒耐性は属性で上書きされない・剣は上書きされる",
                    $"毒耐性 managed={Show(mine)}・剣 managed={Show(swords)}・patched={(SkillsReworkedBridge.Patched ? 1 : 0)}（SkillsReworked {SkillsReworkedBridge.Version}）");

                Skills.SkillType? level = SkillsReworkedBridge.LevelSkill();
                bool lvSkip = level.HasValue && !DeathPenaltyConfig.ShouldLower(level.Value);
                bool swSkip = !DeathPenaltyConfig.ShouldLower(Skills.SkillType.Swords);
                bool mineLower = DeathPenaltyConfig.ShouldLower(PoisonResist.Skill.Id);
                Cond("死亡の −1 の当て先", lvSkip && swSkip && mineLower,
                    "キャラクターのレベル・剣には当てない／毒耐性には当てる",
                    $"レベル {(lvSkip ? "当てない" : "当てる")}・剣 {(swSkip ? "当てない" : "当てる")}・毒耐性 {(mineLower ? "当てる" : "当てない")}（SkipSkillsReworked={(DeathPenaltyConfig.SkipSkillsReworkedNow ? 1 : 0)}）");
            }

            Plugin.Log.LogInfo(Tag + $"done pass={_pass} fail={_fail}");
        }

        private static string Show(bool? b) { return b.HasValue ? (b.Value ? "1" : "0") : "-"; }

        private static void Cond(string name, bool ok, string expect, string actual)
        {
            if (ok) { _pass++; Plugin.Log.LogInfo(Tag + "PASS " + name + ": " + actual); }
            else Fail(name, expect, actual);
        }

        private static void Fail(string name, string expect, string actual)
        {
            _fail++;
            Plugin.Log.LogWarning(Tag + "FAIL " + name + ": 期待=" + expect + " 実測=" + actual);
        }

        private static void Skip(string name, string why) { Plugin.Log.LogInfo(Tag + "SKIP " + name + ": " + why); }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_ResistancesSelfTest
    {
        private static void Postfix() { ResistancesSelfTest.OnSceneUpdate(); }
    }
}
