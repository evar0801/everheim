using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 泳いでいても武器をしまわない・泳いでいても装備を持ち替えられる（節 `288_SwimHands`・2026-11-21）。
    ///
    /// 作者の言葉:「水中でも武器が持てるようにしておこう。」
    ///
    /// ── バニラ（assembly_valheim 1.0 を ilspycmd で読んだ）──
    ///   Humanoid.UpdateEquipment: プレイヤーが「泳いでいて足が着いていない」と毎フレーム HideHandItems（武器をしまう）。
    ///   Humanoid.EquipItem: 同じ条件で装備を断る。
    ///   Player の攻撃の入力も同じ条件で止めている（ここは触らない＝泳ぎながら振る動きは無いので、持つだけ）。
    /// ── ここでやること ──
    ///   UpdateEquipment の中で呼ばれた HideHandItems だけを止める。EquipItem の中の IsSwimming だけを「泳いでいない」に見せる。
    ///   R キー（自分でしまう）など、ほかの所から呼ばれた HideHandItems はバニラのまま。
    /// </summary>
    internal static class SwimHandsConfig
    {
        public const string Section = "288_SwimHands";
        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、泳いでいても手の武器をしまわず、泳いでいても装備を持ち替えられる（攻撃はバニラどおり泳ぎながらはできない）。サーバーの値が全員に配られる。");
            ServerConfig.Register("swimHands", () => Enabled.Value ? "1" : "0");
        }

        public static bool IsOn() => ServerConfig.GetString("swimHands", Enabled != null && Enabled.Value ? "1" : "0") == "1";
    }

    [HarmonyPatch(typeof(Humanoid), "UpdateEquipment")]
    internal static class SwimHands_UpdateEquipment
    {
        [ThreadStatic] internal static bool Inside;

        private static void Prefix() => Inside = true;

        private static Exception Finalizer(Exception __exception)
        {
            Inside = false;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.HideHandItems))]
    internal static class SwimHands_HideHandItems
    {
        private static bool Prefix(Humanoid __instance)
        {
            if (!SwimHands_UpdateEquipment.Inside) return true;
            try { return !(__instance is Player && SwimHandsConfig.IsOn()); }
            catch (Exception) { return true; }
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.EquipItem))]
    internal static class SwimHands_EquipItem
    {
        private static readonly MethodInfo IsSwimming = AccessTools.Method(typeof(Character), nameof(Character.IsSwimming));
        private static readonly MethodInfo Replacement = AccessTools.Method(typeof(SwimHands_EquipItem), nameof(SwimmingForEquip));

        internal static bool SwimmingForEquip(Character c)
        {
            if (c is Player && SwimHandsConfig.IsOn()) return false;
            return c.IsSwimming();
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            int n = 0;
            foreach (CodeInstruction ci in instructions)
            {
                if (ci.Calls(IsSwimming))
                {
                    ci.opcode = System.Reflection.Emit.OpCodes.Call;
                    ci.operand = Replacement;
                    n++;
                }
                yield return ci;
            }
            if (n == 0) Plugin.Log?.LogWarning("[SwimHands] EquipItem に IsSwimming が見つからない（泳いでいる間の持ち替えはバニラのまま）");
        }
    }
}
