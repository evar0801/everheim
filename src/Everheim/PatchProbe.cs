using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// どの mod の差し込みが落ちているかを名指しする（2026-11-21）。
    ///
    /// 作者の言葉:「友人気にせずサーバーおとしていいよ。そして、すぐに修正して」
    /// 友人の端末で Player.HaveRequirementItems が全部のレシピで NullReferenceException になる。Finalizer の付いたメソッドは
    /// Harmony が例外を投げ直すので、スタックには DMD の枠しか残らず、どの差し込みで落ちたかが見えない。
    /// → 対象のメソッドに付いた前処理・後処理を1つずつ直接呼び、バニラの本体も同じ順で再現して、落ちたものの持ち主・メソッド名・
    ///   本当のスタック（反射で呼ぶので内側の例外に残る）を返す。中で呼ぶ Inventory.CountItems の差し込みも同じように試す。
    /// </summary>
    internal static class PatchProbe
    {
        private static object Default(Type t)
        {
            if (t.IsByRef) t = t.GetElementType();
            return t.IsValueType ? Activator.CreateInstance(t) : null;
        }

        private static object[] Args(MethodInfo patch, MethodBase target, object instance, object[] orig, object result,
            Dictionary<Type, object> states)
        {
            ParameterInfo[] tp = target.GetParameters();
            ParameterInfo[] ps = patch.GetParameters();
            var args = new object[ps.Length];
            for (int i = 0; i < ps.Length; i++)
            {
                ParameterInfo p = ps[i];
                string n = p.Name ?? "";
                Type pt = p.ParameterType.IsByRef ? p.ParameterType.GetElementType() : p.ParameterType;
                if (n == "__instance") args[i] = instance;
                else if (n == "__result") args[i] = result ?? Default(pt);
                else if (n == "__state") args[i] = states.TryGetValue(patch.DeclaringType, out object s) ? s : Default(pt);
                else if (n == "__exception") args[i] = null;
                else if (n == "__runOriginal") args[i] = true;
                else if (n == "__originalMethod") args[i] = target;
                else if (n == "__args") args[i] = orig;
                else if (n.StartsWith("__") && int.TryParse(n.Substring(2), out int idx) && idx < orig.Length) args[i] = orig[idx];
                else
                {
                    int k = Array.FindIndex(tp, x => x.Name == n);
                    if (k < 0) k = Array.FindIndex(tp, x => pt.IsAssignableFrom(x.ParameterType));
                    args[i] = k >= 0 && k < orig.Length ? orig[k] : Default(pt);
                }
            }
            return args;
        }

        private static string Short(Exception e)
        {
            Exception x = e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e;
            string st = (x.StackTrace ?? "").Replace("\r", "");
            string top = string.Join(" | ", st.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(3));
            return x.GetType().Name + ": " + x.Message + " @ " + top;
        }

        private static string Name(Patch p) => (p.owner ?? "?") + " " + p.PatchMethod.DeclaringType?.FullName + "." + p.PatchMethod.Name;

        /// <summary>target に付いた差し込みを順に呼ぶ。落ちたものを out に足す。body は前処理と後処理の間で呼ぶ（バニラの再現）。</summary>
        private static void Run(MethodBase target, object instance, object[] orig, object result, Action body, List<string> outList)
        {
            Patches info = Harmony.GetPatchInfo(target);
            var states = new Dictionary<Type, object>();
            if (info != null)
            {
                foreach (Patch p in info.Prefixes.OrderByDescending(x => x.priority))
                    Call(p, target, instance, orig, result, states, outList, "前");
            }
            try { body?.Invoke(); }
            catch (Exception e) { outList.Add("バニラの本体: " + Short(e)); }
            if (info != null)
            {
                foreach (Patch p in info.Postfixes.OrderByDescending(x => x.priority))
                    Call(p, target, instance, orig, result, states, outList, "後");
                foreach (Patch p in info.Finalizers.OrderByDescending(x => x.priority))
                    Call(p, target, instance, orig, result, states, null, "終");
            }
        }

        private static void Call(Patch p, MethodBase target, object instance, object[] orig, object result,
            Dictionary<Type, object> states, List<string> outList, string kind)
        {
            MethodInfo m = p.PatchMethod;
            object[] a = Args(m, target, instance, orig, result, states);
            try
            {
                m.Invoke(null, a);
                int si = Array.FindIndex(m.GetParameters(), x => x.Name == "__state");
                if (si >= 0 && kind == "前") states[m.DeclaringType] = a[si];
            }
            catch (Exception e) { outList?.Add(kind + " " + Name(p) + ": " + Short(e)); }
        }

        /// <summary>材料の判定を、差し込みごとに試す。</summary>
        internal static string HaveRequirementItems(Player player, Recipe recipe)
        {
            var found = new List<string>();
            try
            {
                MethodInfo target = AccessTools.Method(typeof(Player), "HaveRequirementItems",
                    new[] { typeof(Recipe), typeof(bool), typeof(int), typeof(int) });
                MethodInfo count = AccessTools.Method(typeof(Inventory), nameof(Inventory.CountItems),
                    new[] { typeof(string), typeof(int), typeof(bool) });
                Inventory inv = player.GetInventory();
                object[] orig = { recipe, false, 1, 1 };
                Run(target, player, orig, true, () =>
                {
                    CraftingStation st = player.GetCurrentCraftingStation();
                    foreach (Piece.Requirement r in recipe.m_resources)
                    {
                        if ((st != null && st.m_upgrader != r.m_upgraderResource) || (st == null && r.m_upgraderResource) || !r.m_resItem) continue;
                        string name = r.m_resItem.m_itemData.m_shared.m_name;
                        for (int j = 1; j < r.m_resItem.m_itemData.m_shared.m_maxQuality + 1; j++)
                        {
                            int q = j;
                            var sub = new List<string>();
                            Run(count, inv, new object[] { name, q, true }, 0, () => CountRaw(inv, name, q), sub);
                            foreach (string s in sub) found.Add($"CountItems({name},{q}) の{s}");
                            if (sub.Count > 0) return;
                        }
                    }
                }, found);
            }
            catch (Exception e) { found.Add("試す途中で落ちた: " + Short(e)); }
            return found.Count == 0 ? "どの差し込みも単独では落ちなかった" : string.Join(" ／ ", found.Distinct().Take(6));
        }

        private static readonly AccessTools.FieldRef<Inventory, List<ItemDrop.ItemData>> Items =
            AccessTools.FieldRefAccess<Inventory, List<ItemDrop.ItemData>>("m_inventory");

        /// <summary>バニラの CountItems と同じ数え方（差し込みを通さない）。</summary>
        private static int CountRaw(Inventory inv, string name, int quality)
        {
            int n = 0;
            foreach (ItemDrop.ItemData it in Items(inv))
                if ((name == null || it.m_shared.m_name == name) && (quality < 0 || quality == it.m_quality) && it.m_worldLevel >= Game.m_worldLevel)
                    n += it.m_stack;
            return n;
        }
    }
}

namespace Everheim
{
    /// <summary>
    /// 他の mod の差し込みが CountItems・HaveRequirementItems の中で落ちても、作成の一覧を空にしない（2026-11-21）。
    /// 最後に走る Finalizer で例外を飲み、バニラと同じ数え方（差し込みを通さない）で答えを返す。落ちた差し込みは PatchProbe で名指しして1回だけ送る。
    /// </summary>
    internal static class CraftSafety
    {
        internal static bool Sent;
        internal static void Report(string where, Exception e, Func<string> probe)
        {
            if (Sent) return;
            Sent = true;
            string who = "";
            try { who = probe(); } catch (Exception x) { who = "名指しに失敗: " + x.Message; }
            string msg = $"[Everheim/作成の守り] {where} の例外を飲んでバニラの数え方で返した。落ちた差し込み: {who}";
            Plugin.Log.LogWarning(msg + "\n" + e);
            ClientErrors.Report(msg, e);
        }

        private static readonly AccessTools.FieldRef<Inventory, List<ItemDrop.ItemData>> Items =
            AccessTools.FieldRefAccess<Inventory, List<ItemDrop.ItemData>>("m_inventory");

        internal static int CountRaw(Inventory inv, string name, int quality, bool wl)
        {
            int n = 0;
            foreach (ItemDrop.ItemData it in Items(inv))
                if (it?.m_shared != null && (name == null || it.m_shared.m_name == name) && (quality < 0 || quality == it.m_quality) && (!wl || it.m_worldLevel >= Game.m_worldLevel))
                    n += it.m_stack;
            return n;
        }

        private static readonly AccessTools.FieldRef<Player, HashSet<string>> Known =
            AccessTools.FieldRefAccess<Player, HashSet<string>>("m_knownMaterial");

        internal static bool HaveRaw(Player p, Recipe piece, bool discover, int qualityLevel, int amount)
        {
            CraftingStation st = p.GetCurrentCraftingStation();
            Inventory inv = p.GetInventory();
            foreach (Piece.Requirement r in piece.m_resources)
            {
                if ((st != null && st.m_upgrader != r.m_upgraderResource) || (st == null && r.m_upgraderResource) || !r.m_resItem) continue;
                string name = r.m_resItem.m_itemData.m_shared.m_name;
                if (discover)
                {
                    if (r.m_amount <= 0) continue;
                    bool k = Known(p) != null && Known(p).Contains(name);
                    if (piece.m_requireOnlyOneIngredient) { if (k) return true; }
                    else if (!k) return false;
                    continue;
                }
                int need = r.GetAmount(qualityLevel) * amount, have = 0;
                for (int j = 1; j < r.m_resItem.m_itemData.m_shared.m_maxQuality + 1; j++)
                {
                    int c;
                    try { c = inv.CountItems(name, j); } catch (Exception) { c = CountRaw(inv, name, j, true); }
                    if (c > have) have = c;
                }
                if (piece.m_requireOnlyOneIngredient) { if (have >= need) return true; }
                else if (have < need) return false;
            }
            return !piece.m_requireOnlyOneIngredient;
        }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.CountItems), new[] { typeof(string), typeof(int), typeof(bool) })]
    public static class CraftSafety_CountItems
    {
        [HarmonyPriority(Priority.Last)]
        private static Exception Finalizer(Exception __exception, Inventory __instance, string name, int quality, bool matchWorldLevel, ref int __result)
        {
            if (__exception == null || __instance == null) return __exception;
            try
            {
                __result = CraftSafety.CountRaw(__instance, name, quality, matchWorldLevel);
                Inventory inv = __instance;
                CraftSafety.Report("Inventory.CountItems", __exception, () =>
                {
                    MethodInfo m = AccessTools.Method(typeof(Inventory), nameof(Inventory.CountItems), new[] { typeof(string), typeof(int), typeof(bool) });
                    Patches info = Harmony.GetPatchInfo(m);
                    var bad = new List<string>();
                    if (info != null)
                        foreach (Patch p in info.Prefixes.Concat(info.Postfixes))
                        {
                            try
                            {
                                ParameterInfo[] ps = p.PatchMethod.GetParameters();
                                var a = new object[ps.Length];
                                for (int i = 0; i < ps.Length; i++)
                                {
                                    string n = ps[i].Name;
                                    Type t = ps[i].ParameterType.IsByRef ? ps[i].ParameterType.GetElementType() : ps[i].ParameterType;
                                    a[i] = n == "__instance" ? inv : n == "__result" ? (object)0 : n == "name" ? name : n == "quality" ? (object)quality
                                        : n == "matchWorldLevel" ? (object)matchWorldLevel : n == "__runOriginal" ? (object)true : (t.IsValueType ? Activator.CreateInstance(t) : null);
                                }
                                p.PatchMethod.Invoke(null, a);
                            }
                            catch (Exception e)
                            {
                                Exception x = e.InnerException ?? e;
                                bad.Add((p.owner ?? "?") + " " + p.PatchMethod.DeclaringType?.FullName + "." + p.PatchMethod.Name + ": " + x.GetType().Name + " @ " + (x.StackTrace ?? "").Split('\n')[0].Trim());
                            }
                        }
                    return bad.Count == 0 ? "単独では落ちなかった（" + name + "）" : string.Join(" ／ ", bad);
                });
                return null;
            }
            catch (Exception) { return __exception; }
        }
    }

    [HarmonyPatch(typeof(Player), "HaveRequirementItems", new[] { typeof(Recipe), typeof(bool), typeof(int), typeof(int) })]
    public static class CraftSafety_HaveRequirementItems
    {
        [HarmonyPriority(Priority.Last)]
        private static Exception Finalizer(Exception __exception, Player __instance, Recipe piece, bool discover, int qualityLevel, int amount, ref bool __result)
        {
            if (__exception == null || __instance == null || piece == null || piece.m_resources == null) return __exception;
            try
            {
                __result = CraftSafety.HaveRaw(__instance, piece, discover, qualityLevel, amount);
                Player pl = __instance;
                CraftSafety.Report("Player.HaveRequirementItems", __exception, () => PatchProbe.HaveRequirementItems(pl, piece));
                return null;
            }
            catch (Exception) { return __exception; }
        }
    }
}
