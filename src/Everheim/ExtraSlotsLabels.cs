using System;
using System.Reflection;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// ExtraSlots の装飾の枠の名前に番号を付ける（2026-11-18）。
    ///
    /// 作者の言葉:「表記が重複してる！」（装備の枠に「装飾」が5つ並んでいた）
    ///
    /// ExtraSlots は、普通の装飾の枠（Utility）と足した枠（ExtraUtility1〜4）に同じ名前の鍵
    /// $exsl_slot_equipment_utility_label を使う（ExtraSlots 1.x を逆コンパイルして確認・Slots.cs の AddSlot）。
    /// 枠の名前は Slots.Slot.Name で引かれるので、その後置きで Utility＝1、ExtraUtility n＝n+1 を後ろに足す。
    /// ExtraSlots が無いときは当てない（Prepare）。
    /// </summary>
    [HarmonyPatch]
    internal static class ExtraSlotsLabelsPatch
    {
        private static Type _slot;
        private static AccessTools.FieldRef<object, string> _id;

        private static bool Prepare()
        {
            _slot = AccessTools.TypeByName("ExtraSlots.Slots+Slot");
            if (_slot == null || AccessTools.Field(_slot, "_id") == null) return false;
            _id = AccessTools.FieldRefAccess<string>(_slot, "_id");
            return true;
        }

        private static MethodBase TargetMethod() => AccessTools.PropertyGetter(_slot, "Name");

        private static void Postfix(object __instance, ref string __result)
        {
            try
            {
                if (string.IsNullOrEmpty(__result)) return;
                string id = _id(__instance);
                if (id == "Utility") __result += "1";
                else if (id != null && id.StartsWith("ExtraUtility", StringComparison.Ordinal)
                         && int.TryParse(id.Substring("ExtraUtility".Length), out int n))
                    __result += (n + 1).ToString();
            }
            catch (Exception e) { FirstN.Log("exsl_label", 3, "[Everheim/枠の名前] 番号を付けられなかった: " + e.Message); }
        }
    }
}
