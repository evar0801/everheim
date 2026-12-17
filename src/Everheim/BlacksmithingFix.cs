using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// Smoothbrain-Blacksmithing の製作の直し（2026-11-14）。
    ///
    /// 作者の言葉:「尖り杭が4つ出た理由が分かった。手持ちの素材がなくなるまで作る処理になっている。修正して。」
    ///
    /// 真因: Blacksmithing は DoCrafting に「鍛冶スキルを上げる」呼び出し（IncreaseCraftingSkill.CheckBlacksmithingIncrease）を差し込む。
    ///   その中身が 1.0 で消えた PlayerProfile.m_itemCraftStats を読む（1.0 では PlayerProfile.m_playerStats[i].m_itemCraftStats へ移った）ので、
    ///   呼ぶたびに MissingFieldException が出る。DoCrafting が途中で落ちると、製作の待ち時間が戻らず、次のフレームでまた DoCrafting が呼ばれ、
    ///   素材が尽きるまで作り続ける（作者のログ 19:24 に9回）。
    /// 直し: DoCrafting の書き換えの最後（Priority.Last）で、その呼び出しを Everheim で書き直した物（1.0 の場所を読む・例外を外へ出さない）へ差し替える。
    ///   Blacksmithing が書き換えを足すのはタイトル画面（FejdStartup.Awake）なので、そのとき Harmony が書き換えを組み直し、Everheim のものが最後に走る。
    /// </summary>
    [HarmonyPatch(typeof(InventoryGui), "DoCrafting")]
    public static class BlacksmithingFix_DoCrafting
    {
        internal const string Tag = "[BlacksmithingFix]";
        private static int _replaced = -1;

        [HarmonyPriority(Priority.Last)]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo fixedM = AccessTools.Method(typeof(BlacksmithingFix_DoCrafting), nameof(CheckBlacksmithingIncrease));
            int n = 0;
            foreach (CodeInstruction ci in instructions)
            {
                if ((ci.opcode == OpCodes.Call || ci.opcode == OpCodes.Callvirt) && ci.operand is MethodInfo m
                    && m.Name == "CheckBlacksmithingIncrease" && m.DeclaringType != null && m.DeclaringType.Assembly.GetName().Name == "Blacksmithing")
                {
                    ci.opcode = OpCodes.Call;
                    ci.operand = fixedM;
                    n++;
                }
                yield return ci;
            }
            if (n != _replaced)
            {
                _replaced = n;
                if (n > 0) Plugin.Log.LogInfo($"{Tag} DoCrafting の中の Blacksmithing の呼び出しを {n} 件、1.0 向けの書き直しへ差し替えた");
            }
        }

        private static Type _bs;
        private static MethodInfo _isBsItem, _raise;
        private static FieldInfo _thr, _pow, _first;
        private static readonly AccessTools.FieldRef<InventoryGui, Recipe> FCraftRecipe = AccessTools.FieldRefAccess<InventoryGui, Recipe>("m_craftRecipe");

        private static bool Resolve()
        {
            if (_bs != null) return _isBsItem != null && _raise != null;
            _bs = AccessTools.TypeByName("Blacksmithing.Blacksmithing") ?? typeof(object);
            _isBsItem = AccessTools.Method(_bs, "CheckBlacksmithingItem");
            _thr = AccessTools.Field(_bs, "experienceReductionThreshold");
            _pow = AccessTools.Field(_bs, "experienceReductionPower");
            _first = AccessTools.Field(_bs, "firstCraftBonus");
            // Blacksmithing が持つ SkillManager の拡張 RaiseSkill(Character, string, float)
            foreach (Type t in AccessTools.GetTypesFromAssembly(_bs.Assembly))
            {
                MethodInfo m = AccessTools.Method(t, "RaiseSkill", new[] { typeof(Character), typeof(string), typeof(float) });
                if (m != null && m.IsStatic) { _raise = m; break; }
            }
            if (_isBsItem == null || _raise == null)
                Plugin.Log.LogWarning($"{Tag} Blacksmithing の部品が見つからない（判定 {_isBsItem != null}・スキル {_raise != null}）。鍛冶スキルは上がらないが、製作は1回で止まる");
            return _isBsItem != null && _raise != null;
        }

        private static object Val(FieldInfo f) =>
            f == null ? null : f.GetValue(null)?.GetType().GetProperty("Value")?.GetValue(f.GetValue(null));

        /// <summary>Blacksmithing の CheckBlacksmithingIncrease と同じ式で書き直した物（1.0 の m_playerStats[0] を読む）。何があっても例外を外へ出さない。</summary>
        public static void CheckBlacksmithingIncrease()
        {
            try
            {
                InventoryGui gui = InventoryGui.instance;
                Recipe r = gui != null ? FCraftRecipe(gui) : null;
                if (r == null || r.m_item == null || Player.m_localPlayer == null || !Resolve()) return;
                ItemDrop.ItemData.SharedData shared = r.m_item.m_itemData.m_shared;
                if (!(_isBsItem.Invoke(null, new object[] { shared }) is bool yes) || !yes) return;
                float value = 0f;
                PlayerProfile prof = Game.instance != null ? Game.instance.GetPlayerProfile() : null;
                if (prof != null && prof.m_playerStats != null && prof.m_playerStats.Length > 0 && prof.m_playerStats[0] != null)
                    prof.m_playerStats[0].m_itemCraftStats.TryGetValue(shared.m_name, out value);
                int thr = Val(_thr) is int i ? i : 0;
                float pow = Val(_pow) is float f ? f : 1f;
                int first = Val(_first) is int b ? b : 0;
                float num = 15f * (thr > 0 ? UnityEngine.Mathf.Max(1f - value / thr * pow, 0f) : 1f);
                if (value <= 0f) num += first;
                _raise.Invoke(null, new object[] { Player.m_localPlayer, "Blacksmithing", num });
            }
            catch (Exception e)
            {
                FirstN.Log("bs_fix", 3, $"{Tag} 鍛冶スキルの計算で落ちた（製作は続く）: {e.GetType().Name}: {e.Message}");
            }
        }
    }
}
