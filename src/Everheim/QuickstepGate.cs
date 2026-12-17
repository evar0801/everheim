using System;
using System.Reflection;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// ステップを SP で覚える（105_SkillSystem の StepCost・2026-11-14）。
    ///
    /// 作者の言葉:「ナイフ盛った時の回避がステップになっているけど、ほかにもステップの武器あるの？
    ///   正直、ステップを使うか回避を使うかは、スキルポイントの割り振りで変更・獲得できるようにしたいと思っている。」
    ///
    /// ステップは Quickstep 1.0.15（shudnal.Quickstep）。武器の種類ごとの設定（いまはナイフと素手だけ true）で、回避の代わりにステップを出す。
    /// ここでは Quickstep.AllowQuickstep の後で、自分のプレイヤーについて:
    ///   覚えていない → どの武器でもステップにしない（前転）
    ///   覚えた       → どの武器でもステップ（タワーシールドの縛りは Quickstep の設定どおり）。回避を2回押すと前転（Quickstep の Dodge on double click）
    /// スキルの仕組み（105_SkillSystem）が切ってあるときは何もしない（Quickstep の設定のまま）。
    /// </summary>
    [HarmonyPatch]
    public static class QuickstepGate
    {
        private static FieldInfo _preventTower;

        private static bool Prepare() => Target() != null;

        private static MethodBase Target()
        {
            Type t = AccessTools.TypeByName("Quickstep.Quickstep");
            return t == null ? null : AccessTools.Method(t, "AllowQuickstep");
        }

        private static MethodBase TargetMethod()
        {
            MethodBase m = Target();
            _preventTower = AccessTools.Field(m.DeclaringType, "preventQuickStepWithTowerShields");
            Plugin.Log.LogInfo("[QuickstepGate] ステップを SP で覚える形にした（Quickstep.AllowQuickstep）");
            return m;
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Player player, ref bool __result, ref float dashForceWeapon)
        {
            try
            {
                if (player == null || player != Player.m_localPlayer) return;
                SkillState st = SkillSystem.Of(player);
                if (st == null) return;
                if (!DodgeChoice.UseStep(player, st)) { __result = false; return; }
                // 装備の移動速度がマイナスの間はステップを出さない（重い鎧・大盾など。跳び退きは Quickstep を通らないので止まらない・2026-11-25）
                if (ServerConfig.GetString("dcNoStepSlow", DodgeConfig.NoStepWhenSlowed != null && DodgeConfig.NoStepWhenSlowed.Value ? "1" : "0") == "1"
                    && player.GetEquipmentMovementModifier() < -0.0001f)
                { __result = false; FirstN.Log("qs_slow", 3, $"[QuickstepGate] 装備の移動速度 {player.GetEquipmentMovementModifier() * 100f:0}% なのでステップを出さない"); return; }   // 覚えていない・回避の枠で「回避」を選んだ（DodgeChoice.cs・2026-11-18）
                // 🔴 2026-11-21: 前は `dashForceWeapon <= 0f` でも抜けていた。武器ごとの Dash force は cfg で全部 0＝「全体の値（Dash force 50）を使う」の意味
                //    （Quickstep.Dash が `dashForceWeapon == 0f ? dashForce.Value : …`）。そのためナイフ・素手以外ではステップに設定しても前転が出ていた。
                if (__result) return;
                // 🔴 2026-11-21: 塔の盾でもステップを出す（作者「盾がダメかも」「ステップは全てをキャンセルできるようにして」）。前は Quickstep の塔の盾の設定を見て止めていた。
                __result = true;
            }
            catch (Exception e) { FirstN.Log("qs_gate", 3, $"[QuickstepGate] 判定で落ちた: {e.Message}"); }
        }

        private static bool TowerPrevented()
        {
            try
            {
                object entry = _preventTower?.GetValue(null);
                object v = entry?.GetType().GetProperty("Value")?.GetValue(entry);
                return !(v is bool b) || b;
            }
            catch { return true; }
        }
    }

    /// <summary>
    /// 座っている・椅子・ベッド・エモートの間に来た回避の押しを捨てる（2026-11-23）。
    /// 作者「休息中にステップが効く」→（選択式）「座る・寝る間に出る」。
    /// バニラの SetControls は、座っている間に動くキーを押すと同じフレームで立ち上がらせ（StopEmote・AttachStop）、そのあと回避の押しを列に積む。
    /// Quickstep の UpdateQuickstep は InEmote・IsAttached を見るが、その時はもう立っているので、座ったまま押した回避がステップになっていた。
    /// </summary>
    [HarmonyPatch(typeof(Player), nameof(Player.SetControls))]
    internal static class QuickstepGate_NoDodgeWhileSeated
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Player __instance, ref bool dodge)
        {
            try
            {
                if (!dodge || __instance == null || __instance != Player.m_localPlayer) return;
                if (__instance.IsAttached() || __instance.InEmote() || __instance.InBed())
                {
                    dodge = false;
                }
            }
            catch (Exception e) { FirstN.Log("qs_seat", 3, $"[QuickstepGate] 座っている間の回避の判定で落ちた: {e.Message}"); }
        }
    }
}
