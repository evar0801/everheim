using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 探検（Smoothbrain Exploration）のスキルが上がらない件の診断（2026-11-14・直ったら外す）。
    ///
    /// 作者の言葉:「探検のスキルレベルが反映されていない。」
    /// コードの上では上がるはず（Minimap.Explore(Vector3,float) の後で、開いた画素 × 0.075 × 2 を RaiseSkill）。
    /// 何が止めているかを、地図が新しく開いた最初の8回だけ、開いた画素の数とスキルのレベル・累積を書き出して確かめる。
    /// </summary>
    [HarmonyPatch(typeof(Minimap), "Explore", new[] { typeof(Vector3), typeof(float) })]
    public static class ExplorationDiag
    {
        private static readonly Skills.SkillType Skill = (Skills.SkillType)Math.Abs("Exploration".GetStableHashCode());
        private static FieldInfo _pixels;
        private static bool _resolved;
        private static int _n;

        [HarmonyPriority(Priority.First)]
        private static void Prefix(out float __state)
        {
            __state = Accum();
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(float __state)
        {
            if (_n >= 8) return;
            try
            {
                if (!_resolved)
                {
                    _resolved = true;
                    Type t = AccessTools.TypeByName("Exploration.Exploration+IncreaseExplorationRadius");
                    _pixels = t == null ? null : AccessTools.Field(t, "exploredPixels");
                }
                int px = _pixels != null && _pixels.GetValue(null) is int v ? v : -1;
                if (px == 0) return;
                _n++;
                Player p = Player.m_localPlayer;
                Skills.Skill s = p == null ? null : Traverse.Create(p.GetSkills()).Method("GetSkill", Skill).GetValue<Skills.Skill>();
                Plugin.Log.LogInfo($"[探検の診断] 開いた画素 {px}・スキル Lv {(s == null ? -1f : s.m_level):0.##}・累積 {__state:0.##} → {Accum():0.##}" +
                                   (s == null ? "（スキルが見つからない）" : ""));
            }
            catch (Exception e) { FirstN.Log("expl_diag", 3, $"[探検の診断] 落ちた: {e.Message}"); }
        }

        private static float Accum()
        {
            try
            {
                Player p = Player.m_localPlayer;
                if (p == null) return -1f;
                Skills.Skill s = Traverse.Create(p.GetSkills()).Method("GetSkill", Skill).GetValue<Skills.Skill>();
                return s == null ? -1f : s.m_accumulator;
            }
            catch { return -1f; }
        }
    }
}
