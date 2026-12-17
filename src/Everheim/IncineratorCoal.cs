using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 260_Incinerator — バニラの抹消機で、変換の表に当たらない品を木炭にするときの量を 1個につき DefaultMultiplier 個にする
    /// （2026-11-14 作者「本来のゴミ箱機能であるバニラの抹消機で捨てた場合の木炭の量を一つ当たり5倍にしよう」）。
    ///   バニラ: `Incinerator.Incinerate`（コルーチン）が、変換を当てたあと残った品の数（`Inventory.NrOfItemsIncludingStacks`）÷ m_defaultCost だけ木炭を足す。
    ///   ここではその数に倍率を掛ける（変換の表に当たった品＝隕石の欠片など は変えない）。
    ///   倍にすると箱に入りきらないことがあるので、入らなかった木炭は抹消機の前に落とす（バニラは黙って消える）。
    /// </summary>
    internal static class IncineratorCoalConfig
    {
        public const string Section = "260_Incinerator";
        public static ConfigEntry<int> DefaultMultiplier;

        internal static void Bind(ConfigFile c)
        {
            DefaultMultiplier = c.Bind(Section, "DefaultMultiplier", 5,
                new ConfigDescription("抹消機で、変換の表に当たらない品 1個から出る木炭の数（バニラは 1）。", new AcceptableValueRange<int>(1, 50)));
            ServerConfig.Register("incMul", () => DefaultMultiplier.Value.ToString(CultureInfo.InvariantCulture));
        }

        internal static int Mult() => Mathf.Clamp(DefaultMultiplier == null ? 1 : ServerConfig.GetInt("incMul", DefaultMultiplier.Value), 1, 50);
    }

    [HarmonyPatch]
    internal static class IncineratorCoal
    {
        private const string Tag = "[Everheim/抹消機]";
        private static Incinerator _current;   // いま MoveNext を回している抹消機（落とす場所に使う）
        private static int _dropped;

        private static MethodBase TargetMethod() => AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(Incinerator), "Incinerate"));

        private static void Prefix(object __instance)
        {
            try { _current = Traverse.Create(__instance).Field("<>4__this").GetValue<Incinerator>(); }
            catch { _current = null; }
            _dropped = 0;
        }

        private static void Postfix()
        {
            if (_dropped > 0) Plugin.Log.LogInfo($"{Tag} 箱に入りきらない木炭 {_dropped} 個を前に落とした");
            _current = null;
            _dropped = 0;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo count = AccessTools.Method(typeof(Inventory), nameof(Inventory.NrOfItemsIncludingStacks));
            MethodInfo add = AccessTools.Method(typeof(Inventory), nameof(Inventory.AddItem), new[] { typeof(GameObject), typeof(int) });
            int nCount = 0, nAdd = 0;
            foreach (CodeInstruction ci in instructions)
            {
                if (ci.Calls(count))
                {
                    yield return ci;
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(IncineratorCoal), nameof(Scale)));
                    nCount++;
                    continue;
                }
                if (ci.Calls(add))
                {
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(IncineratorCoal), nameof(AddOrDrop))).MoveLabelsFrom(ci);
                    nAdd++;
                    continue;
                }
                yield return ci;
            }
            if (nCount != 1 || nAdd != 1) Plugin.Log.LogWarning($"{Tag} 当て先の数が想定と違う（数={nCount}・足す={nAdd}。どちらも 1 のはず）");
            else Plugin.Log.LogInfo($"{Tag} 木炭の倍率を当てた");
        }

        private static int Scale(int n) => n * IncineratorCoalConfig.Mult();

        private static bool AddOrDrop(Inventory inv, GameObject prefab, int amount)
        {
            if (inv.AddItem(prefab, amount)) return true;
            if (_current == null || prefab == null) return false;
            try
            {
                Transform t = _current.transform;
                Vector3 pos = t.position + t.forward * 1.5f + Vector3.up;
                ItemDrop d = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.identity).GetComponent<ItemDrop>();
                if (d != null) d.m_itemData.m_stack = Mathf.Max(1, amount);
                _dropped += Mathf.Max(1, amount);
                return true;
            }
            catch (Exception e) { FirstN.Log("inc_drop", 3, $"{Tag} 木炭を落とせなかった: {e.Message}"); return false; }
        }
    }
}
