using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ExtraSlots の装備の枠を、ドラッグだけで外す・置くだけで装備する（2026-11-25）。
    ///
    /// 作者の言葉:「task1.extraslotの中にある装備中をわざわざ外さずにドラッグだけで簡単に外れるようにしたい。
    /// そして、装備欄につけるだけで装備し始めるようにしたい。」
    ///
    /// 今までの動き（ExtraSlots 1.2.24 とバニラ 1.0 の InventoryGui.OnSelectedItem を逆コンパイルして確認）:
    ///   ・外せない: ExtraSlots の前処理 InventoryInteraction.PassDropItem が、装備中の品を装備の枠から普通のマスへ置くのを止める
    ///     （"Prevented dropping equipped item … into regular inventory"）。通ったとしても、バニラは「動かす前に装備していた品」を
    ///     動かした後に EquipItem し直すので、ExtraSlots の検査がまた装備の枠へ戻す。
    ///   ・置いても装備しない: バニラは動かす前に装備していなかった品を装備しない。ExtraSlots も置けるかを見るだけ。
    ///     装備中の品がある枠へは、装備の枠から来た品でなければ置かせない（"into occupied equipment slot"）。
    ///
    /// この作り（OnSelectedItem の前処理を ExtraSlots より先に、後処理を後に）:
    ///   ・前処理: 持ち物の中で掴んでいる品を置く直前に
    ///       ① 掴んでいるのが装備の枠の装備中の品で、置く先が装備の枠でない → その品を外す（ExtraSlots の止めが外れ、バニラも装備し直さない）
    ///       ② 置く先が装備の枠で、そこに装備中の品があり、掴んでいる品がその枠に入る → 枠の品を外す（入れ替えになる）
    ///     ExtraSlots が同じ置き方を別の理由で止める形（入れ替えで枠に合わない品が入る）は、前処理で先に見て何もしない。
    ///   ・後処理: 置いた先と元の場所のうち、装備の枠にある未装備の品を、右クリックと同じ Player.ToggleEquipped で装備する
    ///     （装備にかかる時間・攻撃中は装備しない、はバニラどおり）。
    ///     置けなかった（品が元の場所のまま）ときは、前処理で外した品を装備し直す。
    /// 持ち物と箱の間の移動はバニラが外すので触らない。ExtraSlots が無いときは当てない（Prepare）。
    /// </summary>
    internal static class ExtraSlotsDragConfig
    {
        public const string Section = "267_ExtraSlotsDrag";
        public static ConfigEntry<bool> Enabled;

        internal static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true,
                "true で、ExtraSlots の装備の枠から装備中の品をドラッグで持ち出すと外れ、装備の枠へ置くと装備する（入れ替えもできる）。");
        }
    }

    [HarmonyPatch(typeof(InventoryGui), "OnSelectedItem")]
    internal static class ExtraSlotsDragPatch
    {
        private static MethodInfo _slotInGrid;     // ExtraSlots.Slots.GetSlotInGrid(Vector2i) → Slot
        private static MethodInfo _isEquipSlot;    // Slot.IsEquipmentSlot の getter
        private static MethodInfo _itemFits;       // Slot.ItemFits(ItemData)
        private static readonly MethodInfo ToggleEquipped = AccessTools.Method(typeof(Player), "ToggleEquipped", new[] { typeof(ItemDrop.ItemData) });
        private static readonly AccessTools.FieldRef<InventoryGui, GameObject> DragGo = AccessTools.FieldRefAccess<InventoryGui, GameObject>("m_dragGo");
        private static readonly AccessTools.FieldRef<InventoryGui, ItemDrop.ItemData> DragItem = AccessTools.FieldRefAccess<InventoryGui, ItemDrop.ItemData>("m_dragItem");
        private static readonly AccessTools.FieldRef<InventoryGui, Inventory> DragInventory = AccessTools.FieldRefAccess<InventoryGui, Inventory>("m_dragInventory");

        internal sealed class State
        {
            public Player Player;
            public Inventory Inv;
            public ItemDrop.ItemData Dragged;
            public Vector2i From;
            public Vector2i To;
            public ItemDrop.ItemData UnequippedDragged;   // ① で外した品
            public ItemDrop.ItemData UnequippedTarget;    // ② で外した品
        }

        private static bool Prepare()
        {
            Type slots = AccessTools.TypeByName("ExtraSlots.Slots");
            Type slot = AccessTools.TypeByName("ExtraSlots.Slots+Slot");
            if (slots == null || slot == null || ToggleEquipped == null) return false;
            _slotInGrid = AccessTools.Method(slots, "GetSlotInGrid", new[] { typeof(Vector2i) });
            _isEquipSlot = AccessTools.PropertyGetter(slot, "IsEquipmentSlot");
            _itemFits = AccessTools.Method(slot, "ItemFits", new[] { typeof(ItemDrop.ItemData) });
            bool ok = _slotInGrid != null && _isEquipSlot != null && _itemFits != null;
            if (!ok) Plugin.Log?.LogWarning("[Everheim/ExtraSlots のドラッグ] ExtraSlots の GetSlotInGrid・IsEquipmentSlot・ItemFits が見つからない。当てない");
            return ok;
        }

        private static object SlotAt(Vector2i pos) => _slotInGrid.Invoke(null, new object[] { pos });
        private static bool IsEquipSlot(object slot) => slot != null && (bool)_isEquipSlot.Invoke(slot, null);
        private static bool Fits(object slot, ItemDrop.ItemData item) => slot != null && item != null && (bool)_itemFits.Invoke(slot, new object[] { item });

        /// <summary>マスの種類: 0＝普通のマス（ExtraSlots の枠でない）・1＝装備の枠・2＝装備でない枠（クイック・弾・食べ物など）</summary>
        internal const int Regular = 0, EquipSlot = 1, OtherSlot = 2;
        private static int Kind(object slot) => slot == null ? Regular : IsEquipSlot(slot) ? EquipSlot : OtherSlot;

        /// <summary>None＝何もしない／Watch＝後処理だけ（置いた先が装備の枠）／UnequipDragged＝①／UnequipTarget＝②</summary>
        internal enum Act { None = 0, Watch = 1, UnequipDragged = 2, UnequipTarget = 3 }

        /// <summary>
        /// 前処理の判断だけを Unity から切り離した物（offline_check の値の試験が全部の組み合わせを流す）。
        /// toFitsDragged＝置く先の枠に掴んだ品が入るか（置く先が普通のマスなら false で渡すが使わない）／fromFitsTarget＝元の枠に置く先の品が入るか（同上）。
        /// </summary>
        internal static Act Decide(int from, int to, bool draggedEquipped, bool hasTarget, bool targetEquipped, bool toFitsDragged, bool fromFitsTarget)
        {
            // ① 装備の枠の装備中の品を、装備の枠でない所へ → 外す。ExtraSlots が同じ置き方を止める形（枠に合わない・入れ替えで合わない品が入る）は何もしない
            if (from == EquipSlot && to != EquipSlot && draggedEquipped)
            {
                if (to == OtherSlot && !toFitsDragged) return Act.None;
                if (hasTarget && !fromFitsTarget) return Act.None;
                return Act.UnequipDragged;
            }
            // ② 装備中の品がある装備の枠へ、その枠に入る品を置く → 枠の品を外す（入れ替え）
            if (to == EquipSlot && from != EquipSlot && hasTarget && targetEquipped && toFitsDragged)
            {
                if (from == OtherSlot && !fromFitsTarget) return Act.None;
                return Act.UnequipTarget;
            }
            return from == EquipSlot || to == EquipSlot ? Act.Watch : Act.None;
        }

        [HarmonyPriority(Priority.First)]
        private static void Prefix(InventoryGui __instance, InventoryGrid grid, Vector2i pos, out State __state)
        {
            __state = null;
            try
            {
                if (ExtraSlotsDragConfig.Enabled == null || !ExtraSlotsDragConfig.Enabled.Value) return;
                Player p = Player.m_localPlayer;
                if (p == null || p.IsTeleporting() || DragGo(__instance) == null || grid == null) return;
                ItemDrop.ItemData dragged = DragItem(__instance);
                Inventory inv = p.GetInventory();
                if (dragged?.m_shared == null || inv == null || DragInventory(__instance) != inv || grid.GetInventory() != inv) return;
                if (!inv.ContainsItem(dragged) || dragged.m_gridPos == pos) return;

                object fromSlot = SlotAt(dragged.m_gridPos);
                object toSlot = SlotAt(pos);
                ItemDrop.ItemData target = inv.GetItemAt(pos.x, pos.y);
                if (target == dragged) target = null;

                var st = new State { Player = p, Inv = inv, Dragged = dragged, From = dragged.m_gridPos, To = pos };
                Act act = Decide(Kind(fromSlot), Kind(toSlot), p.IsItemEquiped(dragged), target != null, target != null && p.IsItemEquiped(target),
                                 Fits(toSlot, dragged), Fits(fromSlot, target));
                if (act == Act.None) return;
                if (act == Act.UnequipDragged)
                {
                    p.RemoveEquipAction(dragged);
                    p.UnequipItem(dragged);
                    st.UnequippedDragged = dragged;
                    FirstN.Log("exsl_drag_out", 5, "[Everheim/ExtraSlots のドラッグ] 持ち出したので外した: " + dragged.m_shared.m_name);
                }
                else if (act == Act.UnequipTarget)
                {
                    p.RemoveEquipAction(target);
                    p.UnequipItem(target);
                    st.UnequippedTarget = target;
                    FirstN.Log("exsl_drag_swap", 5, "[Everheim/ExtraSlots のドラッグ] 入れ替えのため外した: " + target.m_shared.m_name);
                }
                __state = st;
            }
            catch (Exception e) { FirstN.Log("exsl_drag_pre", 3, "[Everheim/ExtraSlots のドラッグ] 前処理で落ちた: " + e.Message); }
        }

        private static void Postfix(State __state)
        {
            if (__state == null) return;
            try
            {
                Player p = __state.Player;
                if (p == null) return;
                Inventory inv = __state.Inv;
                bool moved = !inv.ContainsItem(__state.Dragged) || __state.Dragged.m_gridPos != __state.From;

                if (!moved)
                {
                    // 置けなかった: 前処理で外した品を元に戻す
                    if (__state.UnequippedDragged != null && inv.ContainsItem(__state.UnequippedDragged)) p.EquipItem(__state.UnequippedDragged, false);
                    if (__state.UnequippedTarget != null && inv.ContainsItem(__state.UnequippedTarget)) p.EquipItem(__state.UnequippedTarget, false);
                    FirstN.Log("exsl_drag_back", 5, "[Everheim/ExtraSlots のドラッグ] 置けなかったので装備を戻した");
                    return;
                }

                // 置いた先と元の場所のうち、装備の枠にある未装備の品を装備する（右クリックと同じ手順）
                EquipIfInSlot(p, inv, __state.To);
                EquipIfInSlot(p, inv, __state.From);
            }
            catch (Exception e) { FirstN.Log("exsl_drag_post", 3, "[Everheim/ExtraSlots のドラッグ] 後処理で落ちた: " + e.Message); }
        }

        private static void EquipIfInSlot(Player p, Inventory inv, Vector2i pos)
        {
            object slot = SlotAt(pos);
            if (!IsEquipSlot(slot)) return;
            ItemDrop.ItemData item = inv.GetItemAt(pos.x, pos.y);
            if (item?.m_shared == null || !item.IsEquipable() || p.IsItemEquiped(item) || !Fits(slot, item)) return;
            ToggleEquipped.Invoke(p, new object[] { item });
            FirstN.Log("exsl_drag_in", 5, "[Everheim/ExtraSlots のドラッグ] 装備の枠へ置いたので装備: " + item.m_shared.m_name);
        }
    }

    /// <summary>
    /// 試験の命令 everheim_exsldrag（tools/e2e/extraslots_drag_fix.txt が使う）。持ち物の画面を開いた状態で、
    /// 本物の道（InventoryGui.SetupDragItem → OnSelectedItem）を通して、兜の枠との間でドラッグを再現し、結果をログに1行で出す。
    ///   prep  … 兜（革）を2つ持たせ、1つを装備する（ExtraSlots が兜の枠へ動かす）
    ///   out   … 装備中の兜を兜の枠から普通のマスへ → EXSLDRAG_OUT_OK（外れて普通のマスにある・数が増えていない）か _NG
    ///   in    … その兜を兜の枠へ戻す（装備にかかる時間があるので、判定は check で）
    ///   swap  … もう1つの兜を、装備中の兜がある枠へ → 判定は check で
    ///   check … 兜の枠の品が装備中で、兜の装備が1つだけ・数が2のまま → EXSLDRAG_CHECK_OK か _NG
    /// </summary>
    internal static class ExtraSlotsDragTest
    {
        private const string Tag = "[Everheim/ExtraSlots のドラッグ] ";
        private const string Helmet = "HelmetLeather";
        /// <summary>入れ替えで置いた方の目印（ItemData.Clone が m_customData を写す＝逆コンパイルして読んだ）。確かめたら外す。</summary>
        private const string ProbeMark = "everheim_exsl_probe";
        private static readonly MethodInfo SetupDrag = AccessTools.Method(typeof(InventoryGui), "SetupDragItem");
        private static readonly MethodInfo Select = AccessTools.Method(typeof(InventoryGui), "OnSelectedItem");

        internal static void Install()
        {
            new Terminal.ConsoleCommand("everheim_exsldrag",
                "prep / out / in / swap / check = ExtraSlots の兜の枠でドラッグを再現する（EXSLDRAG_* の行）",
                a =>
                {
                    try
                    {
                        string sub = a.Length > 1 ? a[1].ToLowerInvariant() : "check";
                        Player p = Player.m_localPlayer;
                        if (p == null) { Plugin.Log.LogWarning(Tag + "EXSLDRAG_NG プレイヤーがいない"); return; }
                        if (sub == "prep") Prep(p);
                        else if (sub == "out") Out(p);
                        else if (sub == "in") In(p);
                        else if (sub == "swap") Swap(p);
                        else Check(p);
                    }
                    catch (Exception e) { Plugin.Log.LogWarning(Tag + "EXSLDRAG_NG 命令で落ちた: " + e); }
                });
        }

        private static Vector2i SlotPos()
        {
            MethodInfo find = AccessTools.Method(AccessTools.TypeByName("ExtraSlots.API"), "FindSlot");
            object slot = find?.Invoke(null, new object[] { "Helmet" });
            if (slot == null) return new Vector2i(-1, -1);
            return (Vector2i)AccessTools.PropertyGetter(slot.GetType(), "GridPosition").Invoke(slot, null);
        }

        private static List<ItemDrop.ItemData> Helmets(Player p)
        {
            var list = new List<ItemDrop.ItemData>();
            foreach (ItemDrop.ItemData it in p.GetInventory().GetAllItems())
                if (it?.m_dropPrefab != null && it.m_dropPrefab.name == Helmet) list.Add(it);
            return list;
        }

        private static string Describe(Player p)
        {
            var sb = new System.Text.StringBuilder();
            foreach (ItemDrop.ItemData it in Helmets(p)) sb.Append($" [{it.m_gridPos.x},{it.m_gridPos.y} 装備={p.IsItemEquiped(it)}]");
            return $"枠={SlotPos().x},{SlotPos().y} 兜{Helmets(p).Count}個:" + sb;
        }

        private static bool Drag(Player p, ItemDrop.ItemData item, Vector2i to)
        {
            InventoryGui gui = InventoryGui.instance;
            if (gui == null || !InventoryGui.IsVisible()) { Plugin.Log.LogWarning(Tag + "EXSLDRAG_NG 持ち物の画面が開いていない（台本で inv を先に）"); return false; }
            Inventory inv = p.GetInventory();
            SetupDrag.Invoke(gui, new object[] { item, inv, item.m_stack });
            Select.Invoke(gui, new object[] { gui.m_playerGrid, inv.GetItemAt(to.x, to.y), to, InventoryGrid.Modifier.Select });
            SetupDrag.Invoke(gui, new object[] { null, null, 1 });   // 置けなかったときに掴んだまま残さない
            return true;
        }

        private static Vector2i EmptyRegular(Inventory inv)
        {
            for (int y = 0; y < 4; y++)
                for (int x = 0; x < inv.GetWidth(); x++)
                    if (inv.GetItemAt(x, y) == null) return new Vector2i(x, y);
            return new Vector2i(-1, -1);
        }

        private static void Prep(Player p)
        {
            foreach (ItemDrop.ItemData it in Helmets(p)) { p.UnequipItem(it, false); p.GetInventory().RemoveItem(it); }
            p.GetInventory().AddItem(Helmet, 1, 1, 0, 0L, "", false);
            p.GetInventory().AddItem(Helmet, 1, 1, 0, 0L, "", false);
            List<ItemDrop.ItemData> hs = Helmets(p);
            if (hs.Count != 2) { Plugin.Log.LogWarning(Tag + "EXSLDRAG_PREP_NG 兜を2つ持たせられなかった " + Describe(p)); return; }
            p.EquipItem(hs[0], false);
            Plugin.Log.LogInfo(Tag + "EXSLDRAG_PREP_DONE " + Describe(p));
        }

        private static void Out(Player p)
        {
            Vector2i slot = SlotPos();
            ItemDrop.ItemData worn = p.GetInventory().GetItemAt(slot.x, slot.y);
            if (worn == null || !p.IsItemEquiped(worn)) { Plugin.Log.LogWarning(Tag + "EXSLDRAG_OUT_NG 兜の枠に装備中の兜が無い（prep の後に wait を） " + Describe(p)); return; }
            Vector2i to = EmptyRegular(p.GetInventory());
            if (!Drag(p, worn, to)) return;
            // ゲーム本体は動かした先に品の写し（Clone）を作って元を消す（Inventory.AddItem を逆コンパイルして読んだ・2026-11-27）。
            // 動かす前の worn ではなく、置いた先のマスの品で見る（前は worn の位置を見て、動いたのに NG と出ていた）
            ItemDrop.ItemData at = p.GetInventory().GetItemAt(to.x, to.y);
            bool ok = at != null && Helmets(p).Contains(at) && !p.IsItemEquiped(at) && p.GetInventory().GetItemAt(slot.x, slot.y) == null
                      && Helmets(p).Count == 2 && Helmets(p).TrueForAll(x => !p.IsItemEquiped(x));
            Plugin.Log.LogInfo(Tag + (ok ? "EXSLDRAG_OUT_OK " : "EXSLDRAG_OUT_NG ") + Describe(p));
        }

        private static void In(Player p)
        {
            Vector2i slot = SlotPos();
            if (p.GetInventory().GetItemAt(slot.x, slot.y) != null) { Plugin.Log.LogWarning(Tag + "EXSLDRAG_IN_NG 兜の枠が空いていない " + Describe(p)); return; }
            ItemDrop.ItemData h = Helmets(p).Find(x => !p.IsItemEquiped(x));
            if (h == null || !Drag(p, h, slot)) return;
            Plugin.Log.LogInfo(Tag + "EXSLDRAG_IN_DONE " + Describe(p));
        }

        private static void Swap(Player p)
        {
            Vector2i slot = SlotPos();
            ItemDrop.ItemData worn = p.GetInventory().GetItemAt(slot.x, slot.y);
            ItemDrop.ItemData other = Helmets(p).Find(x => x != worn);
            if (worn == null || other == null || !p.IsItemEquiped(worn)) { Plugin.Log.LogWarning(Tag + "EXSLDRAG_SWAP_NG 入れ替えの前の形になっていない " + Describe(p)); return; }
            // 動かすと品は写し（Clone）に替わるので、置く品に目印を付け、枠の品が目印つきかで見る（m_customData は写しにも写る）
            if (other.m_customData == null) other.m_customData = new Dictionary<string, string>();
            other.m_customData[ProbeMark] = "1";
            Vector2i otherFrom = other.m_gridPos;
            if (!Drag(p, other, slot)) return;
            ItemDrop.ItemData inSlot = p.GetInventory().GetItemAt(slot.x, slot.y);
            ItemDrop.ItemData back = p.GetInventory().GetItemAt(otherFrom.x, otherFrom.y);
            bool ok = inSlot != null && inSlot.m_customData != null && inSlot.m_customData.ContainsKey(ProbeMark)
                      && back != null && Helmets(p).Contains(back) && !p.IsItemEquiped(back) && Helmets(p).Count == 2;
            foreach (ItemDrop.ItemData it in Helmets(p)) it.m_customData?.Remove(ProbeMark);
            Plugin.Log.LogInfo(Tag + (ok ? "EXSLDRAG_SWAP_DONE " : "EXSLDRAG_SWAP_NG 入れ替わらなかった ") + Describe(p));
        }

        private static void Check(Player p)
        {
            Vector2i slot = SlotPos();
            ItemDrop.ItemData inSlot = p.GetInventory().GetItemAt(slot.x, slot.y);
            List<ItemDrop.ItemData> hs = Helmets(p);
            int worn = hs.FindAll(x => p.IsItemEquiped(x)).Count;
            bool ok = inSlot != null && p.IsItemEquiped(inSlot) && worn == 1 && hs.Count == 2;
            Plugin.Log.LogInfo(Tag + (ok ? "EXSLDRAG_CHECK_OK " : "EXSLDRAG_CHECK_NG ") + Describe(p));
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    internal static class ExtraSlotsDragTest_InitTerminal
    {
        private static void Postfix()
        {
            try { if (AccessTools.TypeByName("ExtraSlots.API") != null) ExtraSlotsDragTest.Install(); }
            catch (Exception e) { FirstN.Log("exsl_drag_cmd", 3, "[Everheim/ExtraSlots のドラッグ] 命令を足せなかった: " + e.Message); }
        }
    }
}
