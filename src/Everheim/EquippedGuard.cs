using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 着ている装備と ExtraSlots の枠（頭部・背中・胸鎧・脚部・装飾1〜5・弾・食べ物・クイック）の品を、
    /// EpicLoot の付呪台の「供物にする」（壊して素材にする）・ルーン抽出・セット抽出・解呪の一覧から外す（2026-11-27）。
    /// 友人の声「装備欄にある装備解体できないようにして」。
    ///
    /// 原因（逆コンパイルで読んだ・段B）:
    /// - EpicLoot 0.12 の新しい付呪台（EpicLoot.CraftingV2.EnchantingUIController.GetSacrificeItems ほか）は
    ///   「m_equipped が false で、InventoryManagement.GetBoundItems()（＝ホットバー）に無い品」をすべて出す。
    /// - ExtraSlots は装備の枠に「装備を外した品」を置いたままにできる（枠の透明度の設定 EpicLoot unequipped item alpha があるほど）。
    ///   その品は m_equipped が false なので、供物の一覧に出て壊せてしまう。弾・食べ物・クイックの枠の品も同じ。
    /// - ExtraSlots 自身の除外は、旧い口（EpicLoot.Crafting.EnchantCostsHelper.GetSacrificeProducts）と
    ///   EpicLoot.API.RegisterSacrificeFilter にしか掛かっていない。今の EpicLoot はその登録を一覧に使っていない（API.cs で数えた: 読むのは一覧表示だけ）。
    /// 直し方: GetBoundItems の結果に「装備中か ExtraSlots の枠にある手持ちの品」を足す。EpicLoot の各一覧は
    /// 「ホットバーの品は出さない」を既に守っているので、それに相乗りする（ShowEquippedAndHotbarItemsInSacrificeTab を true にした人には今までどおり出る）。
    /// </summary>
    internal static class EquippedGuard
    {
        internal const string BoundType = "EpicLoot_UnityLib.InventoryManagement";

        /// <summary>
        /// 供物などの一覧から外すか。装備中か、ExtraSlots の枠にあるか、お気に入りの印（Alt＋クリック・品かマス＝FavStore）があれば外す。
        /// お気に入りは 2026-12-05 友人「お気に入りマークをつけている物も供物にできないようにして欲しい」。
        /// </summary>
        internal static bool Hide(bool equipped, bool inExtraSlot, bool favorite) => equipped || inExtraSlot || favorite;

        internal static bool IsFavorite(ItemDrop.ItemData i)
        {
            try { return i != null && FavStore.Protected(i); }
            catch (Exception e) { FirstN.Log("eqguard_fav", 2, "[Everheim/装備] お気に入りを読めなかった: " + e.Message); return false; }
        }
    }

    [HarmonyPatch]
    internal static class EquippedGuard_GetBoundItems_Patch
    {
        private static bool Prepare() => AccessTools.TypeByName(EquippedGuard.BoundType) != null;

        private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName(EquippedGuard.BoundType), "GetBoundItems");

        private static void Postfix(List<ItemDrop.ItemData> __result)
        {
            if (__result == null) return;
            Player p = Player.m_localPlayer;
            if (p == null) return;
            Inventory inv = p.GetInventory();
            if (inv == null) return;
            int added = 0;
            foreach (ItemDrop.ItemData i in inv.GetAllItems())
            {
                if (i == null || __result.Contains(i)) continue;
                if (!EquippedGuard.Hide(i.m_equipped, ExtraSlotsGuard.InSlot(i), EquippedGuard.IsFavorite(i))) continue;
                __result.Add(i);
                added++;
            }
            if (added > 0) FirstN.Log("eqguard", 2, "[Everheim/装備] EQGUARD_HIDE 付呪台の壊す一覧から装備中・枠・お気に入りの品を外した: " + added + " 個");
        }
    }
}

namespace Everheim
{
    /// <summary>
    /// 通し試験の命令（tools/e2e/equipped_guard.txt から）。
    /// everheim_eqguard [unequip] = unequip なら ExtraSlots の装備の枠の品を外す（枠には残る＝友人の件の形）。
    /// そのあと EpicLoot の供物の一覧（EnchantingUIController.GetSacrificeItems）を本物で引き、装備中・枠の品が混ざっていなければ EQGUARD_OK、混ざれば EQGUARD_LEAK。
    /// </summary>
    internal static class EquippedGuardTest
    {
        private const string Tag = "[Everheim/装備] ";

        [HarmonyPatch(typeof(Terminal), "InitTerminal")]
        internal static class EquippedGuardTest_InitTerminal
        {
            private static void Postfix()
            {
                try
                {
                    new Terminal.ConsoleCommand("everheim_eqguard", "[unequip] = 付呪台の壊す一覧に装備中・ExtraSlots の枠の品が出ないか（EQGUARD_OK / EQGUARD_LEAK）", a =>
                    {
                        try { Run(a.Length > 1 && a[1] == "unequip"); }
                        catch (Exception e) { Plugin.Log.LogWarning(Tag + "EQGUARD_ERR " + e.Message); }
                    }, isCheat: true);
                }
                catch (Exception e) { FirstN.Log("eqguard_cmd", 3, Tag + "命令を足せなかった: " + e.Message); }
            }
        }

        private static void Run(bool unequip)
        {
            Player p = Player.m_localPlayer;
            if (p == null) { Plugin.Log.LogWarning(Tag + "EQGUARD_ERR プレイヤーがいない"); return; }
            var inv = p.GetInventory();
            int unequipped = 0;
            if (unequip)
                foreach (ItemDrop.ItemData i in new List<ItemDrop.ItemData>(inv.GetAllItems()))
                    if (i != null && i.m_equipped && ExtraSlotsGuard.InSlot(i)) { p.UnequipItem(i, false); unequipped++; }

            var guarded = new List<ItemDrop.ItemData>();
            int slotNotWorn = 0;
            foreach (ItemDrop.ItemData i in inv.GetAllItems())
            {
                if (i == null) continue;
                bool slot = ExtraSlotsGuard.InSlot(i);
                if (EquippedGuard.Hide(i.m_equipped, slot, EquippedGuard.IsFavorite(i))) guarded.Add(i);
                if (slot && !i.m_equipped) slotNotWorn++;
            }

            Type ui = MajesticGacha.ElType("EpicLoot.CraftingV2.EnchantingUIController");
            MethodInfo get = ui != null ? AccessTools.Method(ui, "GetSacrificeItems") : null;
            if (get == null) { Plugin.Log.LogWarning(Tag + "EQGUARD_ERR GetSacrificeItems が無い"); return; }
            ParameterInfo[] ps = get.GetParameters();
            object[] args = new object[ps.Length];
            for (int k = 0; k < ps.Length; k++) args[k] = ps[k].HasDefaultValue ? ps[k].DefaultValue : Activator.CreateInstance(ps[k].ParameterType);
            var listed = new List<ItemDrop.ItemData>();
            if (get.Invoke(null, args) is IEnumerable els)
                foreach (object e in els)
                {
                    object it = e == null ? null : (AccessTools.Field(e.GetType(), "Item")?.GetValue(e) ?? AccessTools.Property(e.GetType(), "Item")?.GetValue(e, null));
                    if (it is ItemDrop.ItemData d) listed.Add(d);
                }
            // 守る品のうち、EpicLoot が供物にできる（素材を返す）品の数。0 なら一覧に出ないのは当たり前で、試験にならない
            Type costs = MajesticGacha.ElType("EpicLoot.Crafting.EnchantCostsHelper");
            MethodInfo prod = costs != null ? AccessTools.Method(costs, "GetSacrificeProducts", new[] { typeof(ItemDrop.ItemData) }) : null;
            int breakable = 0;
            if (prod != null) foreach (ItemDrop.ItemData g in guarded) { try { if (prod.Invoke(null, new object[] { g }) != null) breakable++; } catch (Exception) { } }
            int leak = 0;
            foreach (ItemDrop.ItemData g in guarded) if (listed.Contains(g)) { leak++; Plugin.Log.LogWarning(Tag + "一覧に出た: " + g.m_shared.m_name + (g.m_equipped ? "（装備中）" : "（枠）")); }
            string mark = leak > 0 ? "EQGUARD_LEAK" : breakable == 0 ? "EQGUARD_VACUOUS" : "EQGUARD_OK";
            Plugin.Log.LogInfo(Tag + mark +
                               $" 外した {unequipped}・守る品 {guarded.Count}（枠にあって装備していない {slotNotWorn}・供物にできる {breakable}）・一覧 {listed.Count}・漏れ {leak}");
        }
    }
}
