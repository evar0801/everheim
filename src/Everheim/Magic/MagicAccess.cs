using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 入手の変更（設計の 17・25）。
    ///   ・リペアの巻物: レシピを外し、ガチャ石の鑑定の限定品にする（鑑定1品ごとに RepairGachaChance で差し替え。荘厳な兜と同じ仕組み）。
    ///   ・ウッドカットの巻物 I〜VI: レシピを外し、ハルドールが売る。並ぶのは、倒したボスに合う段の1つだけ。
    /// レシピは消さずに m_enabled を切る（他の mod が設定の受信で作り直すので、5秒に1回見直す）。
    ///   ・巻物は1発1枚減り、1枚と20枚のレシピを並べる（ScrollConsume・2026-11-30・ScrollRecipes.cs）。
    ///     ScrollConsume を切ると、前の形（減らない媒介・製作1枚・重ならない）に戻す。MagicRevamp は設定の変更で値を書き戻すので、どちらも5秒ごとに見直す。
    /// </summary>
    internal static class MagicAccess
    {
        private static float _next;
        private static readonly Dictionary<Recipe, bool> Orig = new Dictionary<Recipe, bool>();
        private static readonly Dictionary<Recipe, int> OrigAmount = new Dictionary<Recipe, int>();
        private static readonly Dictionary<ItemDrop.ItemData.SharedData, int> OrigStack = new Dictionary<ItemDrop.ItemData.SharedData, int>();
        /// <summary>直近の見直しで1枚・重ならないにしてある巻物の品の数とレシピの数（確かめる用）。</summary>
        internal static int KeepItems, KeepRecipes;
        private static readonly List<Trader.TradeItem> Rows = new List<Trader.TradeItem>();
        private static string _rowsSig;

        internal static List<string> Names(string csv)
        {
            var list = new List<string>();
            foreach (string s in (csv ?? "").Split(',')) list.Add(s.Trim());
            return list;
        }

        internal static void Tick()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 5f;
            ApplyRecipes(false);
        }

        internal static void ApplyRecipes(bool force)
        {
            ObjectDB db = ObjectDB.instance;
            if (db == null || db.m_recipes == null || MagicConfig.RepairPrefabs == null) return;
            var block = new HashSet<string>(StringComparer.Ordinal);
            if (MagicConfig.AccessOn)
            {
                foreach (string n in Names(MagicConfig.RepairPrefabs.Value)) if (n.Length > 0) block.Add(n);
                foreach (string n in Names(MagicConfig.WoodcutPrefabs.Value)) if (n.Length > 0) block.Add(n);
            }
            int off = 0, back = 0, total = 0;
            foreach (Recipe r in db.m_recipes)
            {
                if (r == null || r.m_item == null || ScrollRecipes.IsAdded(r)) continue;
                bool blocked = block.Contains(r.m_item.name);
                if (blocked)
                {
                    total++;
                    if (r.m_enabled) { Orig[r] = true; r.m_enabled = false; off++; }
                }
                else if (Orig.TryGetValue(r, out bool was))
                {
                    r.m_enabled = was; Orig.Remove(r); back++;
                }
            }
            if (off > 0 || back > 0 || force)
                Plugin.Log.LogInfo($"{MagicConfig.Tag} 入手: レシピを外した {off} 件・戻した {back} 件（外してあるレシピの合計 {total}・リペア＝ガチャ限定・ウッドカット＝商人）");
            ApplyScrollKeep(db, force);
            ScrollRecipes.Apply(db, MagicConfig.On && !MagicConfig.ScrollKeepNow, block);
        }

        /// <summary>品が巻物なら、その品の共有データ（写し）も重ならないにする。</summary>
        internal static void OneStack(ItemDrop.ItemData it)
        {
            // MagicRevamp のスクロールは重ねる（ScrollStack の 9999・2026-11-25／26 作者の新しい方の依頼が勝つ）。撃っても減らないのは ScrollKeep のまま
            if (it != null && it.m_shared != null && it.m_shared.m_maxStackSize != 1 && MagicSpells.IsScrollShared(it.m_shared) && !ScrollStack.IsMagicRevampScroll(it.m_shared)) it.m_shared.m_maxStackSize = 1;
        }

        /// <summary>巻物を1枚・重ならないにする（ScrollKeep が切れたら元へ戻す）。</summary>
        internal static void ApplyScrollKeep(ObjectDB db, bool force)
        {
            bool on = MagicConfig.ScrollKeepNow;
            int setStack = 0, setAmount = 0, back = 0, items = 0, recipes = 0;
            if (db.m_items != null)
                foreach (GameObject go in db.m_items)
                {
                    ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                    ItemDrop.ItemData.SharedData s = d != null && d.m_itemData != null ? d.m_itemData.m_shared : null;
                    if (s == null || !MagicSpells.IsScrollShared(s) || ScrollStack.IsMagicRevampScroll(s)) continue;
                    if (on)
                    {
                        items++;
                        if (s.m_maxStackSize != 1)
                        {
                            if (!OrigStack.ContainsKey(s)) OrigStack[s] = s.m_maxStackSize;
                            s.m_maxStackSize = 1; setStack++;
                        }
                    }
                    else if (OrigStack.TryGetValue(s, out int was)) { s.m_maxStackSize = was; OrigStack.Remove(s); back++; }
                }
            foreach (Recipe r in db.m_recipes)
            {
                ItemDrop.ItemData.SharedData s = r != null && r.m_item != null && r.m_item.m_itemData != null ? r.m_item.m_itemData.m_shared : null;
                if (s == null || !MagicSpells.IsScrollShared(s) || ScrollRecipes.IsAdded(r)) continue;
                if (on)
                {
                    recipes++;
                    if (r.m_amount != 1)
                    {
                        if (!OrigAmount.ContainsKey(r)) OrigAmount[r] = r.m_amount;
                        r.m_amount = 1; setAmount++;
                    }
                }
                else if (OrigAmount.TryGetValue(r, out int was)) { r.m_amount = was; OrigAmount.Remove(r); back++; }
            }
            // 持ち物の品は prefab の共有データの写しを持つ（作った時・読み込んだ時の値のまま。2026-11-23 の通し試験で 2回作ると1枠に2枚になった）。
            // 手元の持ち物の巻物も、重ならないに直す
            if (on && Player.m_localPlayer != null && Player.m_localPlayer.GetInventory() != null)
                foreach (ItemDrop.ItemData it in Player.m_localPlayer.GetInventory().GetAllItems())
                    OneStack(it);
            KeepItems = items; KeepRecipes = recipes;
            if (setStack > 0 || setAmount > 0 || back > 0 || (force && on))
                Plugin.Log.LogInfo($"{MagicConfig.Tag} 巻物は媒介: 重ならないにした {setStack} 品・製作を1枚にした {setAmount} 件・戻した {back} 件（対象の巻物 {items} 品・レシピ {recipes} 件）");
        }

        /// <summary>いま商人が並べるウッドカットの段（0〜5）。条件のキーを満たす一番上の段。</summary>
        internal static int WoodcutStage()
        {
            List<string> keys = Names(MagicConfig.WoodcutKeys.Value);
            int stage = 0;
            for (int i = 0; i < keys.Count; i++)
                if (keys[i].Length == 0 || (ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey(keys[i]))) stage = i;
            return stage;
        }

        /// <summary>ハルドールの売り物に、段に合うウッドカットを1つ足す。行は使い回す（StoreGui は選んだ行を参照の一致で探す）。</summary>
        internal static void AppendToTrader(Trader tr, List<Trader.TradeItem> items)
        {
            if (!MagicConfig.AccessOn || tr == null || items == null || ObjectDB.instance == null) return;
            if (tr.m_name == null || tr.m_name.IndexOf("haldor", StringComparison.OrdinalIgnoreCase) < 0) return;
            List<string> prefabs = Names(MagicConfig.WoodcutPrefabs.Value);
            List<string> prices = Names(MagicConfig.WoodcutPrices.Value);
            string sig = MagicConfig.WoodcutPrefabs.Value + "|" + MagicConfig.WoodcutPrices.Value + "|" + MagicConfig.WoodcutStack.Value + "|" + ObjectDB.instance.GetInstanceID();
            if (sig != _rowsSig)
            {
                _rowsSig = sig;
                Rows.Clear();
                for (int i = 0; i < prefabs.Count; i++)
                {
                    GameObject go = prefabs[i].Length > 0 ? ObjectDB.instance.GetItemPrefab(prefabs[i]) : null;
                    ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
                    int price = 100;
                    if (i < prices.Count) int.TryParse(prices[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out price);
                    Rows.Add(drop == null ? null : new Trader.TradeItem
                    {
                        m_prefab = drop,
                        m_stack = Mathf.Max(1, MagicConfig.WoodcutStack.Value),
                        m_price = Mathf.Max(1, price),
                        m_requiredGlobalKey = "",
                    });
                }
            }
            if (Rows.Count == 0) return;
            int stage = Mathf.Clamp(WoodcutStage(), 0, Rows.Count - 1);
            Trader.TradeItem row = Rows[stage];
            if (row == null || items.Contains(row)) return;
            foreach (Trader.TradeItem it in items) if (it != null && it.m_prefab == row.m_prefab) return;   // もう並んでいる
            items.Add(row);
            FirstN.Log("magic_trader", 3, $"{MagicConfig.Tag} 入手: ハルドールがウッドカットの段 {stage + 1}（{row.m_prefab.name}・{row.m_price} コイン）を並べた");
        }

        internal static ItemDrop.ItemData MakeRepair()
        {
            List<string> names = Names(MagicConfig.RepairPrefabs.Value);
            names.RemoveAll(n => n.Length == 0);
            if (names.Count == 0 || ObjectDB.instance == null) return null;
            GameObject go = ObjectDB.instance.GetItemPrefab(names[UnityEngine.Random.Range(0, names.Count)]);
            ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
            if (d == null) return null;
            ItemDrop.ItemData it = d.m_itemData.Clone();
            it.m_dropPrefab = go;
            it.m_quality = 1;
            it.m_stack = 1;
            it.m_durability = it.GetMaxDurability();
            return it;
        }
    }

    /// <summary>持ち物へ入る巻物は、入る前に重ならないにする（作る・拾う・買う・動かす。品ごとの写しの共有データに効かせる）。</summary>
    [HarmonyPatch(typeof(Inventory), nameof(Inventory.AddItem), new Type[] { typeof(ItemDrop.ItemData) })]
    public static class Magic_Inventory_AddItem_ScrollOne
    {
        private static void Prefix(ItemDrop.ItemData item)
        {
            if (item != null && MagicConfig.ScrollKeepNow) MagicAccess.OneStack(item);
        }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.AddItem), new Type[] { typeof(ItemDrop.ItemData), typeof(Vector2i) })]
    public static class Magic_Inventory_AddItemAt_ScrollOne
    {
        private static void Prefix(ItemDrop.ItemData item)
        {
            if (item != null && MagicConfig.ScrollKeepNow) MagicAccess.OneStack(item);
        }
    }

    [HarmonyPatch(typeof(Inventory), "AddItem", new Type[] { typeof(ItemDrop.ItemData), typeof(int), typeof(int), typeof(int), typeof(bool) })]
    public static class Magic_Inventory_AddItemMove_ScrollOne
    {
        private static void Prefix(ItemDrop.ItemData item)
        {
            if (item != null && MagicConfig.ScrollKeepNow) MagicAccess.OneStack(item);
        }
    }

    [HarmonyPatch(typeof(Trader), nameof(Trader.GetAvailableItems))]
    public static class Magic_Trader_GetAvailableItems
    {
        private static void Postfix(Trader __instance, List<Trader.TradeItem> __result)
        {
            try { MagicAccess.AppendToTrader(__instance, __result); }
            catch (Exception e) { FirstN.Log("magic_trader_err", 3, $"{MagicConfig.Tag} 商人の売り物へ足す所で落ちた: {e.Message}"); }
        }
    }

    /// <summary>ガチャ石の鑑定で、まれにリペアの巻物へ差し替える（MajesticGacha と同じ口。相手の型が後から来るので LatePatchAll が当て直す）。</summary>
    [HarmonyPatch]
    public static class Magic_Gacha_Roll
    {
        private static bool Prepare() => MajesticGacha.ElType("EpicLoot.LootRoller") != null;
        private static System.Reflection.MethodBase TargetMethod() => AccessTools.Method(MajesticGacha.ElType("EpicLoot.LootRoller"), "RollLootNoTableWithSpecifics");

        [HarmonyPriority(Priority.Low)]
        private static void Postfix(List<ItemDrop.ItemData> __result)
        {
            try
            {
                if (!MajesticGacha.Identifying || __result == null || !MagicConfig.AccessOn) return;
                float chance = MagicConfig.RepairGachaChance.Value;
                for (int i = 0; i < __result.Count; i++)
                {
                    if (chance <= 0f || UnityEngine.Random.value >= chance) continue;
                    ItemDrop.ItemData scroll = MagicAccess.MakeRepair();
                    if (scroll == null) return;
                    Plugin.Log.LogInfo($"{MagicConfig.Tag} 入手: ガチャ石（{MajesticGacha.Biome}）からリペアの巻物が出た（{(__result[i]?.m_shared?.m_name ?? "?")} の代わり）");
                    __result[i] = scroll;
                }
            }
            catch (Exception e) { FirstN.Log("magic_gacha", 3, $"{MagicConfig.Tag} ガチャ石の差し替えで落ちた: {e.Message}"); }
        }
    }
}
