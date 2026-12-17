using System;
using System.Collections.Generic;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 作成の一覧を、1件のレシピの例外で丸ごと空にしない（2026-11-19）。
    ///
    /// 作者の言葉:「またバグっているらしいよ。反映できていないかも。」「何方にせよ、原因を絞れるでしょ？」
    /// 友人の画面で、作成の一覧が空（手で作れる物も出ない）・箱の中身が出ない・ボタンが無い、が同時に起きた。作者の端末では同じ版で起きない。
    /// バニラの InventoryGui.UpdateRecipeList は、GetAvailableRecipes で集めたレシピを1件ずつ HaveRequirements → AddRecipeToList するので、
    /// どれか1件で例外が出ると一覧が途中で止まり、その後の箱を開く手順・ボタンの更新も走らない。キャラが知っているレシピは人ごとに違うので、
    /// 落ちるレシピを知っている人だけに起きる（271_RecipeReveal は、バニラなら覚えないレシピも覚えさせるので、ここに当たりうる）。
    /// → Player.GetAvailableRecipes の後で、一覧が呼ぶのと同じ手順（材料の判定・強化の段の判定・アイコン・名前）を1件ずつ試し、
    ///   落ちたレシピだけ外す。外したレシピは、名前と例外をログと専用サーバー（ClientErrors）へ1回だけ出す。
    ///   GetAvailableRecipes そのものが落ちたときは、レシピを1件ずつ試しながら一覧を作り直す。
    /// </summary>
    internal static class CraftGuard
    {
        private const string Tag = "[Everheim/作成の一覧]";

        private static readonly AccessTools.FieldRef<Player, HashSet<string>> KnownRecipes =
            AccessTools.FieldRefAccess<Player, HashSet<string>>("m_knownRecipes");
        private static readonly AccessTools.FieldRef<Player, bool> NoPlacementCost =
            AccessTools.FieldRefAccess<Player, bool>("m_noPlacementCost");

        private static readonly HashSet<string> _reported = new HashSet<string>();

        private static string NameOf(Recipe r)
        {
            try { return r?.m_item != null ? r.m_item.gameObject.name : (r != null ? r.name : "null"); }
            catch (Exception) { return "?"; }
        }

        /// <summary>一覧が呼ぶのと同じ手順を試す。落ちたら例外を返す。</summary>
        private static Exception Probe(Player p, Recipe r)
        {
            try
            {
                if (r == null) return new NullReferenceException("レシピが null");
                if (r.m_item == null) return new NullReferenceException("m_item が null");
                ItemDrop.ItemData.SharedData sh = r.m_item.m_itemData.m_shared;
                if (sh.m_name == null) return new NullReferenceException("m_name が null");
                p.HaveRequirements(r, false, 1);
                if (sh.m_maxQuality > 1) p.HaveRequirements(r, false, 2);
                r.m_item.m_itemData.GetIcon();
                Localization.instance.Localize(sh.m_name);
                return null;
            }
            catch (Exception e) { return e; }
        }

        private static void Drop(Recipe r, Exception e)
        {
            string name = NameOf(r);
            if (!_reported.Add(name)) return;
            Plugin.Log.LogWarning($"{Tag} 一覧に出すと落ちるので外した: {name}（{e.GetType().Name}: {e.Message}）\n{e.StackTrace}");
            // 専用サーバーへは最初の3件だけ（全部のレシピが同じ理由で外れると、巻き添えで送る枠を使い切る）
            if (_reported.Count <= 3) ClientErrors.Report($"{Tag} 外したレシピ {name}", e);
        }

        internal static void Filter(Player p, List<Recipe> available)
        {
            if (p == null || p != Player.m_localPlayer || available == null) return;
            bool repaired = false;
            for (int i = available.Count - 1; i >= 0; i--)
            {
                Exception e = Probe(p, available[i]);
                if (e == null) continue;
                // 2026-11-21: 友人の端末で全部のレシピが同じ例外で外れ、一覧が空になった。レシピ1件ずつの問題ではなく、
                // 持ち物の側（中身の無い品が1つ混じると、材料を数えるたびに落ちる）を疑い、1回だけ持ち物を直してから試し直す。
                if (!repaired)
                {
                    repaired = true;
                    if (InventoryRepair.Run(p, e)) e = Probe(p, available[i]);
                    if (e == null) continue;
                }
                Drop(available[i], e);
                available.RemoveAt(i);
            }
        }

        /// <summary>GetAvailableRecipes が落ちたとき、バニラと同じ決まり（季節と検索の絞り込みは除く）で1件ずつ作り直す。</summary>
        internal static void Rebuild(Player p, List<Recipe> available)
        {
            available.Clear();
            ObjectDB db = ObjectDB.instance;
            if (db == null || db.m_recipes == null) return;
            HashSet<string> known = KnownRecipes(p);
            bool free = NoPlacementCost(p);
            bool all = ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey(GlobalKeys.AllRecipesUnlocked);
            foreach (Recipe r in db.m_recipes)
            {
                try
                {
                    if (r == null || !r.m_enabled || r.m_item == null) continue;
                    string dlc = r.m_item.m_itemData.m_shared.m_dlc;
                    if (!string.IsNullOrEmpty(dlc) && (DLCMan.instance == null || !DLCMan.instance.IsDLCInstalled(dlc))) continue;
                    if (!(free || all || (known != null && known.Contains(r.m_item.m_itemData.m_shared.m_name)))) continue;
                    if (!free && !p.RequiredCraftingStation(r, 1, false)) continue;
                    available.Add(r);
                }
                catch (Exception e) { Drop(r, e); }
            }
        }
    }

    /// <summary>
    /// 手持ちの持ち物に混じった壊れた品（null・m_shared が null）を直す（2026-11-21）。
    /// バニラの Inventory.CountItems は品を1つずつ item.m_shared.m_name で比べるので、壊れた品が1つあると、材料を数えるたび
    /// （作成の一覧・材料の表示・荷物の枠の描画）に NullReferenceException になる。友人の作成の一覧が空で、荷物の表示も欠けた件の原因の候補。
    /// 直し方: null は抜く。m_shared が null の品は、落とす形（m_dropPrefab）があればその m_shared を当て直し、無ければ抜く。
    /// 直したら中身をログと専用サーバー（ClientErrors）へ出す。何も見つからなければ、どこで落ちているかを段ごとに試して出す。
    /// </summary>
    internal static class InventoryRepair
    {
        private static readonly AccessTools.FieldRef<Inventory, List<ItemDrop.ItemData>> Items =
            AccessTools.FieldRefAccess<Inventory, List<ItemDrop.ItemData>>("m_inventory");

        private static float _last = -999f;
        private static bool _diagSent;

        /// <summary>直したものがあれば true。</summary>
        internal static bool Run(Player p, Exception first)
        {
            if (p == null) return false;
            if (UnityEngine.Time.time - _last < 5f) return false;
            _last = UnityEngine.Time.time;
            Inventory inv = p.GetInventory();
            if (inv == null) return false;
            List<ItemDrop.ItemData> list = Items(inv);
            if (list == null) return false;

            var notes = new List<string>();
            for (int i = list.Count - 1; i >= 0; i--)
            {
                ItemDrop.ItemData it = list[i];
                if (it == null)
                {
                    list.RemoveAt(i);
                    notes.Add("null の品を抜いた");
                    continue;
                }
                if (it.m_shared != null) continue;
                string pre = it.m_dropPrefab != null ? it.m_dropPrefab.name : "形なし";
                ItemDrop drop = it.m_dropPrefab != null ? it.m_dropPrefab.GetComponent<ItemDrop>() : null;
                if (drop != null && drop.m_itemData != null && drop.m_itemData.m_shared != null)
                {
                    it.m_shared = drop.m_itemData.m_shared;
                    notes.Add($"中身の無い品 {pre}（{it.m_gridPos.x},{it.m_gridPos.y}・{it.m_stack} 個）を当て直した");
                }
                else
                {
                    list.RemoveAt(i);
                    notes.Add($"中身の無い品 {pre}（{it.m_gridPos.x},{it.m_gridPos.y}・{it.m_stack} 個）を抜いた");
                }
            }

            if (notes.Count > 0)
            {
                try { AccessTools.Method(typeof(Inventory), "Changed")?.Invoke(inv, new object[] { false, false }); } catch (Exception) { }
                string msg = "[Everheim/持ち物の修理] " + string.Join("・", notes);
                Plugin.Log.LogWarning(msg);
                ClientErrors.Report(msg, first);
                return true;
            }

            if (!_diagSent)
            {
                _diagSent = true;
                string where = Diagnose(p, inv, list);
                Plugin.Log.LogWarning("[Everheim/持ち物の修理] 壊れた品は無かった。落ちた所: " + where);
                ClientErrors.Report("[Everheim/持ち物の修理] 壊れた品なし・落ちた所: " + where, first);
            }
            return false;
        }

        /// <summary>材料の判定を段ごとに試し、最初に落ちた段を返す。</summary>
        private static string Diagnose(Player p, Inventory inv, List<ItemDrop.ItemData> list)
        {
            try { p.GetCurrentCraftingStation(); }
            catch (Exception e) { return "作業台を探す: " + e.GetType().Name + " " + Top(e); }
            try { inv.CountItems("$item_wood"); }
            catch (Exception e) { return "数える（品 " + list.Count + " 個）: " + e.GetType().Name + " " + Top(e); }
            try { p.GetInventory().HaveItem("$item_wood"); }
            catch (Exception e) { return "持っているか: " + e.GetType().Name + " " + Top(e); }
            return "段ごとでは落ちなかった（品 " + list.Count + " 個）";
        }

        private static string Top(Exception e)
        {
            string st = e.StackTrace ?? "";
            int n = st.IndexOf('\n');
            return (n > 0 ? st.Substring(0, n) : st).Trim();
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.GetAvailableRecipes))]
    public static class CraftGuard_GetAvailableRecipes
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Player __instance, ref List<Recipe> available)
        {
            try { CraftGuard.Filter(__instance, available); }
            catch (Exception e) { FirstN.Log("craft_guard", 3, "[Everheim/作成の一覧] 試す途中で落ちた: " + e.Message); }
        }

        private static Exception Finalizer(Player __instance, ref List<Recipe> available, Exception __exception)
        {
            if (__exception == null) return null;
            if (__instance == null || __instance != Player.m_localPlayer || available == null) return __exception;
            try
            {
                FirstN.Log("craft_guard_rebuild", 3, "[Everheim/作成の一覧] 一覧づくりが落ちたので作り直した: " + __exception.GetType().Name + ": " + __exception.Message);
                ClientErrors.Report("[Everheim/作成の一覧] GetAvailableRecipes が落ちた", __exception);
                CraftGuard.Rebuild(__instance, available);
                CraftGuard.Filter(__instance, available);
                return null;
            }
            catch (Exception) { return __exception; }
        }
    }
}
