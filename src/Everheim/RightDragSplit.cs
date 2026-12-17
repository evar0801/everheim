using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 持ち物と箱の画面で、山を右クリックのドラッグで掴むと半分を掴む（2026-11-18 作者「右クリドラッグで半分を導入する」）。
    ///
    /// バニラの右クリックは InventoryGrid.OnRightDown（ボタンを押した瞬間）で m_onRightClick → InventoryGui.OnRightClickItem（使う・食べる）を呼ぶ。
    /// そのままでは押した瞬間に食べてしまうので、品のあるマスでは次の形にする（1個の品も。2026-11-21 までは2つ以上の山だけだった）:
    ///   ・押したときは保留する（OnRightDown の前処理で止める）
    ///   ・動かさずに離した → 保留していた m_onRightClick をそのまま呼ぶ（バニラの「使う」・EpicLoot の前処理もそのまま通る）
    ///   ・押したまま一定の距離を動かした → 半分（端数は掴む側を多く＝(n+1)/2。1個ならその1個）を SetupDragItem で掴む
    ///   ・掴んだまま離した先が枠の上 → バニラの左クリックで置くのと同じ OnSelectedItem(Select) に渡す。枠の外 → 掴んだまま（左クリックで置く・右クリックで取り消すのはバニラどおり）
    /// 掴んでいる最中・パッド・タッチ・持ち物と箱以外の枠（EpicLoot の差し込み枠など）は、バニラのまま押した瞬間に動く。
    /// バニラの UpdateItemDrag は「右ボタンが押されていたら掴みを取り消す」ので、右ドラッグの間だけそこを false に見せる（転写）。
    /// Shift＋左クリックの分割の窓（ShowSplitDialog）には触らない。
    /// </summary>
    internal static class RightDragSplit
    {
        private const string Section = "270_RightDragSplit";
        internal static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "持ち物と箱の画面で、2つ以上の山を右クリックのまま動かすと半分（端数は掴む側）を掴む。動かさずに離せばバニラどおり使う。");
        }

        private static readonly AccessTools.FieldRef<InventoryGui, GameObject> DragGo = AccessTools.FieldRefAccess<InventoryGui, GameObject>("m_dragGo");
        private static readonly AccessTools.FieldRef<InventoryGui, InventoryGrid> ContainerGrid = AccessTools.FieldRefAccess<InventoryGui, InventoryGrid>("m_containerGrid");
        private static readonly AccessTools.FieldRef<InventoryGui, Container> CurrentContainer = AccessTools.FieldRefAccess<InventoryGui, Container>("m_currentContainer");
        private static readonly MethodInfo SetupDrag = AccessTools.Method(typeof(InventoryGui), "SetupDragItem");
        private static readonly MethodInfo SelectItem = AccessTools.Method(typeof(InventoryGui), "OnSelectedItem");
        private static readonly MethodInfo ButtonPos = AccessTools.Method(typeof(InventoryGrid), "GetButtonPos");
        private static readonly MethodInfo Hovered = AccessTools.Method(typeof(InventoryGrid), "GetHoveredElement");
        private static readonly MethodInfo ElementPos = AccessTools.Method(typeof(InventoryGrid), "GetElementPos");

        // 押して保留している山
        private static InventoryGrid _grid;
        private static ItemDrop.ItemData _item;
        private static Vector2i _pos;
        private static Vector3 _start;
        // 右ドラッグで掴んでいる最中（右ボタンを離すまで）
        private static bool _dragging;

        private static bool IsOurGrid(InventoryGui gui, InventoryGrid grid)
            => grid != null && (grid == gui.m_playerGrid || grid == ContainerGrid(gui));

        // OnRightDown の前処理。false で止めたら、離すか動かすまで保留する
        internal static bool TryHold(InventoryGrid grid, GameObject go)
        {
            if (Enabled == null || !Enabled.Value) return true;
            InventoryGui gui = InventoryGui.instance;
            if (gui == null || !IsOurGrid(gui, grid)) return true;
            if (ZInput.IsTouchActive() || !ZInput.IsMouseActive()) return true;
            if (DragGo(gui) != null) return true;
            var pos = (Vector2i)ButtonPos.Invoke(grid, new object[] { go });
            ItemDrop.ItemData item = grid.GetInventory()?.GetItemAt(pos.x, pos.y);
            // 2026-11-21 作者「右クリック長押しでアイテムをドラッグさ、ご飯をドラックしたら食べちゃうよね？」
            // 以前は2つ以上の山だけ保留していたので、1個の品は押した瞬間に食べていた。1個も保留し、動かしたら1個まるごと掴む。
            if (item == null) return true;
            _grid = grid;
            _item = item;
            _pos = pos;
            _start = ZInput.pointerPosition;
            return false;
        }

        internal static void Reset()
        {
            ClearHold();
            _dragging = false;
        }

        private static void ClearHold()
        {
            _grid = null;
            _item = null;
        }

        // InventoryGui.Update の後処理（UpdateItemDrag の後に走る）
        internal static void Tick(InventoryGui gui)
        {
            if (!InventoryGui.IsVisible())
            {
                ClearHold();
                _dragging = false;
                return;
            }
            bool held = ZInput.GetMouseButton(1);

            if (_grid != null)
            {
                Inventory inv = _grid.GetInventory();
                if (inv == null || !inv.ContainsItem(_item))
                {
                    ClearHold();
                }
                else if (!held)
                {
                    // 動かさずに離した＝バニラの右クリック（使う）
                    InventoryGrid grid = _grid;
                    Vector2i pos = _pos;
                    ClearHold();
                    ItemDrop.ItemData now = inv.GetItemAt(pos.x, pos.y);
                    grid.m_onRightClick?.Invoke(grid, now, pos);
                    return;
                }
                else if ((ZInput.pointerPosition - _start).magnitude >= Mathf.Max(6f, Screen.height * 0.012f))
                {
                    int half = (_item.m_stack + 1) / 2;
                    SetupDrag.Invoke(gui, new object[] { _item, inv, half });
                    ClearHold();
                    _dragging = DragGo(gui) != null;
                    return;
                }
            }

            if (_dragging && !held)
            {
                _dragging = false;
                if (DragGo(gui) == null) return;
                if (TryHover(gui.m_playerGrid, out Vector2i p))
                    Drop(gui, gui.m_playerGrid, p);
                else if (CurrentContainer(gui) != null && TryHover(ContainerGrid(gui), out p))
                    Drop(gui, ContainerGrid(gui), p);
                // 枠の外で離したら掴んだまま（バニラと同じく左クリックで置く・右クリックで取り消す）
            }
        }

        private static bool TryHover(InventoryGrid grid, out Vector2i pos)
        {
            pos = new Vector2i(-1, -1);
            if (grid == null || !grid.isActiveAndEnabled) return false;
            object el = Hovered.Invoke(grid, null);
            if (el == null) return false;
            pos = (Vector2i)ElementPos.Invoke(grid, new[] { el });
            return pos.x >= 0;
        }

        private static void Drop(InventoryGui gui, InventoryGrid grid, Vector2i pos)
        {
            ItemDrop.ItemData at = grid.GetInventory()?.GetItemAt(pos.x, pos.y);
            SelectItem.Invoke(gui, new object[] { grid, at, pos, InventoryGrid.Modifier.Select });
        }

        // UpdateItemDrag の「右ボタンで掴みを取り消す」を、右ドラッグの間だけ無効にする
        internal static bool MouseButtonForCancel(int button)
        {
            if (button == 1 && _dragging) return false;
            return ZInput.GetMouseButton(button);
        }
    }

    [HarmonyPatch(typeof(InventoryGrid), "OnRightDown")]
    internal static class RightDragSplit_OnRightDown
    {
        private static bool Prefix(InventoryGrid __instance, UIInputHandler element)
        {
            try { return element == null || RightDragSplit.TryHold(__instance, element.gameObject); }
            catch (Exception e)
            {
                RightDragSplit.Reset();
                FirstN.Log("rightdrag.hold", 3, "[Everheim/右ドラッグ] 押したときに落ちたのでバニラの右クリックに任せた: " + e.Message);
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(InventoryGui), "Update")]
    internal static class RightDragSplit_Update
    {
        private static void Postfix(InventoryGui __instance) => SafeTick(__instance);

        // 2026-11-21: 他の処理で Update が途中で落ちると後置きが走らず、押して保留した右クリックが解けない（食べられない・使えない）。
        // 落ちたときも保留だけは解く。例外はそのまま返す（出どころは箱のボタンの Finalizer がサーバーへ送る）。
        private static Exception Finalizer(InventoryGui __instance, Exception __exception)
        {
            if (__exception != null) SafeTick(__instance);
            return __exception;
        }

        private static void SafeTick(InventoryGui gui)
        {
            try { RightDragSplit.Tick(gui); }
            catch (Exception e)
            {
                RightDragSplit.Reset();
                FirstN.Log("rightdrag.tick", 3, "[Everheim/右ドラッグ] 落ちたので保留を解いた: " + e.Message);
                ClientErrors.Report("[Everheim/右ドラッグ] 落ちたので保留を解いた", e);
            }
        }
    }

    [HarmonyPatch(typeof(InventoryGui), "UpdateItemDrag")]
    internal static class RightDragSplit_UpdateItemDrag
    {
        private static readonly MethodInfo GetMouseButton = AccessTools.Method(typeof(ZInput), nameof(ZInput.GetMouseButton), new[] { typeof(int) });
        private static readonly MethodInfo Replacement = AccessTools.Method(typeof(RightDragSplit), nameof(RightDragSplit.MouseButtonForCancel));

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            int n = 0;
            foreach (CodeInstruction ci in instructions)
            {
                if (ci.Calls(GetMouseButton))
                {
                    ci.opcode = OpCodes.Call;
                    ci.operand = Replacement;
                    n++;
                }
                yield return ci;
            }
            if (n == 0) Plugin.Log?.LogWarning("[RightDragSplit] UpdateItemDrag に GetMouseButton が見つからない（右ドラッグの掴みが即座に取り消される）");
        }
    }
}
