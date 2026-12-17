using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// R4 送る・並べる・補充・全部入れる・捨てる・お気に入り（Quick Stack と SmarterContainers の作り直し・2026-11-18）。
    /// R5 近くの箱を全部まとめて仲間ごとに仕分ける（新しく足す）。
    ///
    /// 元の Quick Stack の本番の設定に合わせたこと:
    ///   ・キー P（送る）・O（並べる）・L（補充）・Delete（捨てる）・Alt＋クリック（お気に入り）。
    ///   ・ホットバー（いちばん上の段）は送らない・並べない・補充しない・捨てない（OverrideHotkeyBarBehavior = NeverAffectHotkeyBar）。
    ///   ・箱を開いているときは、送る・補充はその箱だけ（…BehaviorWhenContainerOpen = Only…CurrentContainer）。並べるも箱だけ。
    ///   ・並べ方は種類順・同じ物の山をまとめる・下の段から詰める・お気に入りのマスは空けておく。
    ///   ・補充は矢と食べ物・薬だけ。捨てる印の品は確かめの窓なしで捨てる。
    /// 元と違うこと:
    ///   ・近くの箱へ送る・補充は、マルチでも働く（元は MultiUserChest が無いマルチでは切っていた）。持ち主の受け渡し（BoxLease）で安全にした。
    ///     範囲は R1 の作る範囲と同じ（BaseRange × StationRangeMult を自分の位置から）。
    ///   ・同じ物の箱が無い品は、同じ仲間の箱（中身でいちばん多い仲間）へ送る（SmarterContainers の代わり。元は Ctrl を押しながら入れたときだけ）。
    ///   ・捨てる場所は小さな「捨てる」ボタンと Delete キー（元のごみ箱の絵は作らない）。
    /// </summary>
    internal static class BoxStack
    {
        private static Action _pending;
        private static float _pendingUntil;
        private static Vector3 _pendingC;
        private static float _pendingR;

        internal static bool Ja
        {
            get { try { return Localization.instance != null && Localization.instance.GetSelectedLanguage() == "Japanese"; } catch { return false; } }
        }

        private static void Say(Player p, string ja, string en, int n)
        {
            p.Message(MessageHud.MessageType.Center, (Ja ? ja : en) + " " + n.ToString(CultureInfo.InvariantCulture));
        }

        internal static float AreaRange => Boxes.Base * Boxes.StationM;

        /// <summary>近くの箱の持ち主を頼み、受け取れたら（最大0.6秒待って）action を走らせる。</summary>
        private static void WithArea(Player p, Action<List<Container>> action)
        {
            Vector3 c = p.transform.position;
            float r = AreaRange;
            Boxes.Usable(c, r, true);
            _pendingC = c;
            _pendingR = r;
            _pendingUntil = Time.time + 0.6f;
            _pending = () => action(Boxes.Usable(_pendingC, _pendingR, false));
        }

        internal static void Tick(Player p)
        {
            if (_pending == null) return;
            if (Time.time < _pendingUntil && Boxes.Usable(_pendingC, _pendingR, false).Count < Boxes.EligibleCount(_pendingC, _pendingR)) return;
            Action a = _pending;
            _pending = null;
            try { a(); }
            catch (Exception e) { FirstN.Log("box.area", 3, "[Everheim/箱] 近くの箱の操作で落ちた: " + e.Message); }
            BoxCraft.Invalidate();
        }

        private static Container Open => Boxes.OpenBox;

        /// <summary>手持ちのうち、送る・全部入れるの対象（ホットバー・お気に入り・装備中は外す）。</summary>
        private static List<ItemDrop.ItemData> Movable(Player p, bool stackableOnly)
        {
            var list = new List<ItemDrop.ItemData>();
            foreach (ItemDrop.ItemData i in p.GetInventory().GetAllItems())
            {
                if (i.m_gridPos.y == 0 || i.m_equipped || FavStore.Protected(i) || ExtraSlotsGuard.InSlot(i)) continue;
                if (stackableOnly && i.m_shared.m_maxStackSize <= 1) continue;
                list.Add(i);
            }
            list.Sort((a, b) => b.m_gridPos.y != a.m_gridPos.y ? b.m_gridPos.y.CompareTo(a.m_gridPos.y) : b.m_gridPos.x.CompareTo(a.m_gridPos.x));
            return list;
        }

        /// <summary>item を to へ移す。全部入れば元から外して true。一部だけ入ったときは元の数を減らして false。</summary>
        private static bool Move(Inventory from, ItemDrop.ItemData item, Inventory to)
        {
            int before = item.m_stack;
            if (to.AddItem(item))
            {
                from.RemoveItem(item);
                return true;
            }
            if (item.m_stack != before) Boxes.Changed(from);
            return false;
        }

        // ---------------- 送る ----------------

        internal static void QuickStack(Player p)
        {
            if (!Boxes.StackOn || p == null || p.IsTeleporting()) return;
            Boxes.ClearDrag();
            Container open = Open;
            if (open != null)
            {
                // 2026-12-05 友人「インベントリからチェストへの一括収納で、チェストに入ってないものは対象外にしてほしい」
                //   開いている箱へ送るときは、その箱に同じ品が既にある物だけ（仲間の箱へ回すのは近くの箱へ送るときだけ）。
                int n = StackInto(p, new List<Container> { open }, sameOnly: true);
                Say(p, "送った", "Stacked", n);
                return;
            }
            WithArea(p, boxes => Say(p, "送った", "Stacked", StackInto(p, boxes, sameOnly: false)));
        }

        private static int StackInto(Player p, List<Container> boxes, bool sameOnly)
        {
            int moved = StackFrom(p.GetInventory(), Movable(p, stackableOnly: true), boxes, sameOnly);
            // 2026-11-26 作者「task3.探検家の背負い袋に入っているものが自動回収されない」
            //   装備中の背負い袋（Backpacks・Smoothbrain）の中身も、同じ決まりで送る。袋の中はホットバーもお気に入りの枠も無いので、重ねられる品を全部。
            Inventory bag = BackpackBridge.Equipped();
            if (bag != null)
            {
                var bagItems = new List<ItemDrop.ItemData>();
                foreach (ItemDrop.ItemData i in bag.GetAllItems())
                    if (i.m_shared.m_maxStackSize > 1 && !FavStore.ItemFav(i)) bagItems.Add(i);
                int m = StackFrom(bag, bagItems, boxes, sameOnly);
                if (m > 0) FirstN.Log("box.bag", 5, $"[Everheim/箱] 背負い袋の中から {m} 山を送った");
                moved += m;
            }
            if (moved > 0) InventoryGui.instance?.m_moveItemEffects.Create(p.transform.position, Quaternion.identity);
            return moved;
        }

        private static int StackFrom(Inventory inv, List<ItemDrop.ItemData> items, List<Container> boxes, bool sameOnly)
        {
            int moved = 0;
            // ①同じ物が入っている箱
            for (int i = items.Count - 1; i >= 0; i--)
            {
                ItemDrop.ItemData it = items[i];
                foreach (Container b in boxes)
                {
                    if (!BoxCraft.StillMine(b) && b != Open) continue;
                    if (!BoxRules.StackInto(b.GetInventory().HaveItem(it.m_shared.m_name, false), false, false, sameOnly)) continue;
                    ExtraSlotsGuard.NoteMove("送る", inv, it);
                    if (Move(inv, it, b.GetInventory())) { moved++; items.RemoveAt(i); break; }
                }
            }
            // ②同じ仲間の箱（SmarterContainers の代わり）
            if (items.Count > 0 && BoxRules.StackInto(false, true, Boxes.GroupsOn && Boxes.StackToGroup.Value, sameOnly))
            {
                var groups = new Dictionary<Container, string>();
                foreach (Container b in boxes) groups[b] = Boxes.GroupOf(b.GetInventory());
                for (int i = items.Count - 1; i >= 0; i--)
                {
                    ItemDrop.ItemData it = items[i];
                    string g = Boxes.GroupOf(it);
                    foreach (Container b in boxes)
                    {
                        if (groups[b] != g || (!BoxCraft.StillMine(b) && b != Open)) continue;
                        ExtraSlotsGuard.NoteMove("送る", inv, it);
                        if (Move(inv, it, b.GetInventory())) { moved++; items.RemoveAt(i); break; }
                    }
                }
            }
            return moved;
        }

        // ---------------- 全部入れる ----------------

        internal static void StoreAll(Player p)
        {
            Container open = Open;
            if (!Boxes.StackOn || p == null || open == null) return;
            Boxes.ClearDrag();
            Inventory inv = p.GetInventory();
            int moved = 0;
            List<ItemDrop.ItemData> items = Movable(p, stackableOnly: false);
            items.Reverse();
            foreach (ItemDrop.ItemData it in items)
            {
                ExtraSlotsGuard.NoteMove("全部入れる", inv, it);
                if (Move(inv, it, open.GetInventory())) moved++;
            }
            Say(p, "入れた", "Stored", moved);
        }

        // ---------------- 補充 ----------------

        internal static void Restock(Player p)
        {
            if (!Boxes.StackOn || p == null || p.IsTeleporting()) return;
            Boxes.ClearDrag();
            Container open = Open;
            if (open != null)
            {
                Say(p, "補充", "Restocked", RestockFrom(p, new List<Container> { open }));
                return;
            }
            WithArea(p, boxes => Say(p, "補充", "Restocked", RestockFrom(p, boxes)));
        }

        private static int RestockFrom(Player p, List<Container> boxes)
        {
            Inventory inv = p.GetInventory();
            int filled = 0;
            foreach (ItemDrop.ItemData it in new List<ItemDrop.ItemData>(inv.GetAllItems()))
            {
                if (it.m_gridPos.y == 0 || it.m_stack >= it.m_shared.m_maxStackSize || it.m_shared.m_maxStackSize <= 1) continue;
                if (it.m_customData != null && it.m_customData.Count > 0) continue;
                var t = it.m_shared.m_itemType;
                if (Boxes.RestockOnlyAmmoFood.Value && t != ItemDrop.ItemData.ItemType.Ammo && t != ItemDrop.ItemData.ItemType.Consumable) continue;
                foreach (Container b in boxes)
                {
                    if (it.m_stack >= it.m_shared.m_maxStackSize) break;
                    if (!BoxCraft.StillMine(b) && b != Open) continue;
                    Inventory bi = b.GetInventory();
                    List<ItemDrop.ItemData> src = bi.GetAllItems();
                    for (int k = src.Count - 1; k >= 0 && it.m_stack < it.m_shared.m_maxStackSize; k--)
                    {
                        ItemDrop.ItemData s = src[k];
                        if (s.m_shared.m_name != it.m_shared.m_name || s.m_quality != it.m_quality) continue;
                        if (s.m_customData != null && s.m_customData.Count > 0) continue;
                        int n = Mathf.Min(s.m_stack, it.m_shared.m_maxStackSize - it.m_stack);
                        s.m_stack -= n;
                        it.m_stack += n;
                        if (s.m_stack <= 0) src.RemoveAt(k);
                    }
                    Boxes.Changed(bi);
                }
                if (it.m_stack >= it.m_shared.m_maxStackSize) filled++;
            }
            Boxes.Changed(inv);
            return filled;
        }

        // ---------------- 並べる ----------------

        internal static void Sort(Player p)
        {
            if (!Boxes.StackOn || p == null) return;
            Boxes.ClearDrag();
            Container open = Open;
            if (open != null) SortInventory(open.GetInventory(), player: false);
            else SortInventory(p.GetInventory(), player: true);
        }

        private static int Category(ItemDrop.ItemData i)
        {
            switch (i.m_shared.m_itemType)
            {
                case ItemDrop.ItemData.ItemType.Tool: return 0;
                case ItemDrop.ItemData.ItemType.OneHandedWeapon:
                case ItemDrop.ItemData.ItemType.TwoHandedWeapon:
                case ItemDrop.ItemData.ItemType.TwoHandedWeaponLeft:
                case ItemDrop.ItemData.ItemType.Bow:
                case ItemDrop.ItemData.ItemType.Torch: return 1;
                case ItemDrop.ItemData.ItemType.Shield: return 2;
                case ItemDrop.ItemData.ItemType.Ammo:
                case ItemDrop.ItemData.ItemType.AmmoNonEquipable: return 3;
                case ItemDrop.ItemData.ItemType.Helmet:
                case ItemDrop.ItemData.ItemType.Chest:
                case ItemDrop.ItemData.ItemType.Legs:
                case ItemDrop.ItemData.ItemType.Shoulder:
                case ItemDrop.ItemData.ItemType.Hands: return 4;
                case ItemDrop.ItemData.ItemType.Utility:
                case ItemDrop.ItemData.ItemType.Trinket: return 5;
                case ItemDrop.ItemData.ItemType.Consumable: return 6;
                case ItemDrop.ItemData.ItemType.Fish: return 7;
                case ItemDrop.ItemData.ItemType.Material: return 8;
                case ItemDrop.ItemData.ItemType.Trophy: return 9;
                default: return 10;
            }
        }

        private static int Compare(ItemDrop.ItemData a, ItemDrop.ItemData b)
        {
            int c = Category(a).CompareTo(Category(b));
            if (c == 0) c = string.CompareOrdinal(a.m_shared.m_name, b.m_shared.m_name);
            if (c == 0) c = -a.m_quality.CompareTo(b.m_quality);
            if (c == 0) c = -a.m_stack.CompareTo(b.m_stack);
            return c;
        }

        /// <summary>同じ物（名前・品質・世界の段階が同じで、品ごとの記録が無い）の山をまとめる。</summary>
        private static void Merge(Inventory inv, List<ItemDrop.ItemData> items)
        {
            var byKey = new Dictionary<string, List<ItemDrop.ItemData>>();
            foreach (ItemDrop.ItemData i in items)
            {
                if (i.m_shared.m_maxStackSize <= 1 || i.m_stack >= i.m_shared.m_maxStackSize) continue;
                if (i.m_customData != null && i.m_customData.Count > 0) continue;
                string k = i.m_shared.m_name + "|" + i.m_quality + "|" + i.m_worldLevel;
                if (!byKey.TryGetValue(k, out var l)) byKey[k] = l = new List<ItemDrop.ItemData>();
                l.Add(i);
            }
            foreach (var l in byKey.Values)
            {
                if (l.Count <= 1) continue;
                int total = 0;
                foreach (ItemDrop.ItemData i in l) total += i.m_stack;
                int max = l[0].m_shared.m_maxStackSize;
                foreach (ItemDrop.ItemData i in l)
                {
                    int n = Mathf.Min(max, total);
                    i.m_stack = n;
                    total -= n;
                    if (n <= 0)
                    {
                        inv.GetAllItems().Remove(i);
                        items.Remove(i);
                    }
                }
            }
        }

        internal static void SortInventory(Inventory inv, bool player)
        {
            var items = new List<ItemDrop.ItemData>();
            var kept = new HashSet<Vector2i>();
            foreach (ItemDrop.ItemData i in inv.GetAllItems())
            {
                if (player && (i.m_gridPos.y == 0 || FavStore.ItemFav(i) || FavStore.SlotFav(i.m_gridPos) || ExtraSlotsGuard.InSlot(i))) { kept.Add(i.m_gridPos); continue; }
                items.Add(i);
            }
            Merge(inv, items);
            items.Sort(Compare);
            var slots = new List<Vector2i>();
            int w = inv.GetWidth(), h = inv.GetHeight();
            for (int y = h - 1; y >= (player ? 1 : 0); y--)
                for (int x = 0; x < w; x++)
                {
                    var v = new Vector2i(x, y);
                    if (kept.Contains(v) || (player && (FavStore.SlotFav(v) || ExtraSlotsGuard.IsSlotPos(v)))) continue;
                    slots.Add(v);
                }
            if (slots.Count < items.Count)
            {
                // お気に入りのマスを空けると入りきらないときは、空けずに詰める
                slots.Clear();
                for (int y = h - 1; y >= (player ? 1 : 0); y--)
                    for (int x = 0; x < w; x++)
                    {
                        var v = new Vector2i(x, y);
                        if (!kept.Contains(v) && !(player && ExtraSlotsGuard.IsSlotPos(v))) slots.Add(v);
                    }
            }
            for (int k = 0; k < items.Count && k < slots.Count; k++) items[k].m_gridPos = slots[k];
            Boxes.Changed(inv);
        }

        // ---------------- R5 近くの箱を全部まとめて仕分ける ----------------

        internal static void BulkSort(Player p)
        {
            if (p == null || p.IsTeleporting()) return;
            WithArea(p, boxes =>
            {
                int n = BulkSortBoxes(boxes);
                Say(p, "仕分けた", "Sorted", n);
            });
        }

        /// <summary>
        /// 各箱の仲間を中身から決め（いちばん多い仲間）、仲間の違う品を、その仲間の箱へ移す。
        /// 移す先は、同じ物が入っている箱を先に、次に同じ仲間の箱を近い順に。どこにも入らない品はそのまま。
        /// 最後に、触った箱を並べ替える（同じ物の山をまとめる）。移した山の数を返す。
        /// </summary>
        internal static int BulkSortBoxes(List<Container> boxes)
        {
            boxes = boxes.FindAll(b => BoxCraft.StillMine(b) || b == Open);
            var group = new Dictionary<Container, string>();
            foreach (Container b in boxes) group[b] = Boxes.GroupOf(b.GetInventory());
            var touched = new HashSet<Container>();
            int moved = 0;
            foreach (Container a in boxes)
            {
                string ga = group[a];
                if (ga == null) continue;
                Inventory ai = a.GetInventory();
                foreach (ItemDrop.ItemData it in new List<ItemDrop.ItemData>(ai.GetAllItems()))
                {
                    string g = Boxes.GroupOf(it);
                    if (g == ga) continue;
                    Container best = null;
                    foreach (Container b in boxes)
                    {
                        if (b == a || group[b] != g) continue;
                        if (b.GetInventory().HaveItem(it.m_shared.m_name, false)) { best = b; break; }
                    }
                    var order = new List<Container>();
                    if (best != null) order.Add(best);
                    foreach (Container b in boxes) if (b != a && b != best && group[b] == g) order.Add(b);
                    foreach (Container b in order)
                    {
                        if (Move(ai, it, b.GetInventory())) { moved++; touched.Add(a); touched.Add(b); break; }
                        touched.Add(a); touched.Add(b);
                    }
                }
            }
            foreach (Container b in touched) SortInventory(b.GetInventory(), player: false);
            return moved;
        }

        // ---------------- 捨てる ----------------

        private static readonly AccessTools.FieldRef<InventoryGui, ItemDrop.ItemData> DragItem = AccessTools.FieldRefAccess<InventoryGui, ItemDrop.ItemData>("m_dragItem");
        private static readonly AccessTools.FieldRef<InventoryGui, Inventory> DragInv = AccessTools.FieldRefAccess<InventoryGui, Inventory>("m_dragInventory");
        private static readonly AccessTools.FieldRef<InventoryGui, int> DragAmount = AccessTools.FieldRefAccess<InventoryGui, int>("m_dragAmount");

        /// <summary>ドラッグ中なら捨てる（Alt なら捨てる印の入切）。ドラッグしていなければ、捨てる印の品をまとめて捨てる。</summary>
        internal static void Trash(Player p, bool fromKey)
        {
            if (!Boxes.StackOn || p == null || InventoryGui.instance == null || UnifiedPopup.IsVisible()) return;
            InventoryGui g = InventoryGui.instance;
            ItemDrop.ItemData item = DragItem(g);
            Inventory from = DragInv(g);
            int amount = DragAmount(g);
            if (item == null)
            {
                if (!fromKey) QuickTrash(p);
                return;
            }
            if (from == null || !from.ContainsItem(item)) return;
            if (Boxes.Held(Boxes.FavoriteKey.Value))
            {
                FavStore.ToggleTrash(item);   // お気に入りの品には付かない（元と同じ）
                return;
            }
            bool mine = from == p.GetInventory();
            if (mine && (item.m_gridPos.y == 0 || ExtraSlotsGuard.InSlot(item))) return;
            if ((mine && FavStore.SlotFav(item.m_gridPos)) || FavStore.ItemFav(item)) return;
            if (FavStore.Trash(item)) { DoTrash(p, from, item, amount); return; }
            string name = Localization.instance.Localize(item.m_shared.m_name) + " ×" + amount.ToString(CultureInfo.InvariantCulture);
            UnifiedPopup.Push(new YesNoPopup(Ja ? "捨てる" : "Trash", name,
                () => { UnifiedPopup.Pop(); if (from.ContainsItem(item)) DoTrash(p, from, item, Mathf.Min(amount, item.m_stack)); },
                () => UnifiedPopup.Pop(), false, false));
        }

        private static void DoTrash(Player p, Inventory from, ItemDrop.ItemData item, int amount)
        {
            if (amount >= item.m_stack)
            {
                p.RemoveEquipAction(item);
                p.UnequipItem(item, false);
                from.RemoveItem(item);
            }
            else from.RemoveItem(item, amount);
            Boxes.ClearDrag();
        }

        private static void QuickTrash(Player p)
        {
            Inventory inv = p.GetInventory();
            var list = new List<ItemDrop.ItemData>();
            foreach (ItemDrop.ItemData i in inv.GetAllItems())
                if (i.m_gridPos.y != 0 && !FavStore.SlotFav(i.m_gridPos) && !ExtraSlotsGuard.InSlot(i) && FavStore.Trash(i)) list.Add(i);
            if (list.Count == 0) return;
            UnifiedPopup.Push(new YesNoPopup(Ja ? "捨てる" : "Trash", "×" + list.Count.ToString(CultureInfo.InvariantCulture),
                () =>
                {
                    UnifiedPopup.Pop();
                    foreach (ItemDrop.ItemData i in list)
                    {
                        if (!inv.ContainsItem(i)) continue;
                        p.RemoveEquipAction(i);
                        p.UnequipItem(i, false);
                        inv.RemoveItem(i);
                    }
                },
                () => UnifiedPopup.Pop(), false, false));
        }

        // ---------------- 箱ごとの補給の入切 ----------------

        internal static void ToggleFeed()
        {
            Container open = Open;
            ZNetView nv = Boxes.Nv(open);
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            nv.GetZDO().Set(BoxLease.NoFeedKey, !nv.GetZDO().GetBool(BoxLease.NoFeedKey));
        }

        // ---------------- キー ----------------

        internal static void Keys(Player p)
        {
            if (Boxes.TypingOrMenu()) return;
            if (Boxes.BulkSortKey.Value.IsDown()) { BulkSort(p); return; }
            if (!Boxes.StackOn) return;
            if (Boxes.QuickStackKey.Value.IsDown()) QuickStack(p);
            else if (Boxes.SortKey.Value.IsDown()) Sort(p);
            else if (Boxes.RestockKey.Value.IsDown()) Restock(p);
            else if (InventoryGui.IsVisible() && Boxes.TrashKey.Value.IsDown()) Trash(p, fromKey: true);
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class BoxStack_Player_Update
    {
        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            try
            {
                Boxes.Ensure();
                BoxStack.Keys(__instance);
                BoxStack.Tick(__instance);
                BoxFeed.Tick(__instance);
            }
            catch (Exception e) { FirstN.Log("box.update", 3, "[Everheim/箱] 毎フレームの処理で落ちた: " + e.Message); }
        }
    }

    /// <summary>
    /// お気に入り: FavoriteKey（Alt）を押しながら、または持ち物の画面の星のマークを押した状態で、手持ちの品をクリック＝品のお気に入り、空のマス＝マスのお気に入り。
    /// 錠のマークを押した状態では、品があってもマスのお気に入り（ロック）を付け外しする。
    /// </summary>
    [HarmonyPatch(typeof(InventoryGui), "OnSelectedItem")]
    public static class BoxStack_OnSelectedItem
    {
        private static readonly AccessTools.FieldRef<InventoryGui, GameObject> DragGo = AccessTools.FieldRefAccess<InventoryGui, GameObject>("m_dragGo");
        internal static readonly AccessTools.FieldRef<InventoryGui, InventoryGrid> ContainerGrid = AccessTools.FieldRefAccess<InventoryGui, InventoryGrid>("m_containerGrid");

        private static bool Prefix(InventoryGui __instance, InventoryGrid grid, ItemDrop.ItemData item, Vector2i pos)
        {
            try
            {
                bool alt = Boxes.Held(Boxes.FavoriteKey.Value);
                BoxUi.ClickMode mode = BoxUi.Mode;
                if (Boxes.StackOn && (alt || mode == BoxUi.ClickMode.Lock) && grid == ContainerGrid(__instance) && DragGo(__instance) == null)
                {
                    // 箱の中の品の錠（BoxLock）。空のマスは何もしない
                    Container box = Boxes.OpenBox;
                    if (item != null && box != null && BoxLock.Toggle(box, item.m_shared.m_name))
                        grid.UpdateInventory(grid.GetInventory(), null, null);
                    return false;
                }
                if (!Boxes.StackOn || !(alt || mode != BoxUi.ClickMode.None) || grid != __instance.m_playerGrid || DragGo(__instance) != null) return true;
                if (!alt && mode == BoxUi.ClickMode.Lock) FavStore.ToggleSlot(pos);
                else if (item != null)
                {
                    if (!FavStore.ToggleItem(item)) return false;
                }
                else FavStore.ToggleSlot(pos);
                grid.UpdateInventory(grid.GetInventory(), Player.m_localPlayer, null);
                return false;
            }
            catch (Exception e) { FirstN.Log("box.fav", 3, "[Everheim/箱] お気に入りで落ちた: " + e.Message); return true; }
        }
    }

    /// <summary>
    /// ExtraSlots の枠（食べ物・弾・クイック・その他・装備）に入っている品を、送る・全部入れる・並べる・捨てるの対象から外す（2026-11-20）。
    /// 友人の声「飯欄においてある飯は送るボタンで送れないようにしてほしい」。元は手持ちのうちホットバー・装備中・お気に入りしか外しておらず、
    /// 食べ物の枠の飯が同じ物の箱へ送られていた。並べるも同じで、枠の中身を普通のマスへ並べ替えてしまう。
    /// ExtraSlots.API の IsItemInSlot（品）と IsGridPositionASlot（マス）を名前で探して呼ぶ。ExtraSlots が無いときは何もしない。
    /// </summary>
    internal static class ExtraSlotsGuard
    {
        private static bool _looked;
        private static MethodInfo _item, _pos, _allItems, _heightPlayer;
        private static readonly HashSet<string> _noted = new HashSet<string>();

        private static void Look()
        {
            if (_looked) return;
            _looked = true;
            Type api = AccessTools.TypeByName("ExtraSlots.API");
            if (api == null) return;
            foreach (MethodInfo m in api.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                ParameterInfo[] ps = m.GetParameters();
                // 2026-11-21: 枠の品の一覧と、枠の行の始まりも使う（行の判定だけでは弾の枠の矢が「全部入れる」で箱へ行った）
                if (ps.Length == 0 && m.Name == "GetAllExtraSlotsItems" && typeof(IEnumerable<ItemDrop.ItemData>).IsAssignableFrom(m.ReturnType)) { _allItems = m; continue; }
                if (ps.Length == 0 && m.Name == "GetInventoryHeightPlayer" && m.ReturnType == typeof(int)) { _heightPlayer = m; continue; }
                if (m.ReturnType != typeof(bool)) continue;
                if (ps.Length != 1) continue;
                if (m.Name == "IsItemInSlot" && ps[0].ParameterType == typeof(ItemDrop.ItemData)) _item = m;
                else if (m.Name == "IsGridPositionASlot" && ps[0].ParameterType == typeof(Vector2i)) _pos = m;
            }
            Plugin.Log.LogInfo("[Everheim/箱] ExtraSlots の枠を送る・並べる・捨てるから外す: 品=" + (_item != null) + "・マス=" + (_pos != null) + "・一覧=" + (_allItems != null) + "・行=" + (_heightPlayer != null));
        }

        internal static bool IsSlotPos(Vector2i v)
        {
            Look();
            if (_pos == null) return false;
            try { return (bool)_pos.Invoke(null, new object[] { v }); }
            catch (Exception e) { FirstN.Log("box.xslot", 3, "[Everheim/箱] ExtraSlots のマスの判定で落ちた: " + e.Message); return false; }
        }

        internal static bool InSlot(ItemDrop.ItemData i)
        {
            if (i == null) return false;
            Look();
            if (_item != null)
            {
                try { if ((bool)_item.Invoke(null, new object[] { i })) return true; }
                catch (Exception e) { FirstN.Log("box.xslot", 3, "[Everheim/箱] ExtraSlots の品の判定で落ちた: " + e.Message); }
            }
            if (IsSlotPos(i.m_gridPos)) return true;
            if (InList(i)) return true;
            int row = SlotRow();
            return row > 0 && i.m_gridPos.y >= row;
        }

        private static bool InList(ItemDrop.ItemData i)
        {
            if (_allItems == null) return false;
            try
            {
                if (_allItems.Invoke(null, null) is IEnumerable<ItemDrop.ItemData> list)
                    foreach (ItemDrop.ItemData x in list) if (ReferenceEquals(x, i)) return true;
            }
            catch (Exception e) { FirstN.Log("box.xslot.list", 3, "[Everheim/箱] ExtraSlots の枠の一覧で落ちた: " + e.Message); }
            return false;
        }

        /// <summary>枠の行の始まり（ExtraSlots の GetInventoryHeightPlayer）。分からなければ 0。</summary>
        private static int SlotRow()
        {
            if (_heightPlayer == null) return 0;
            try { return (int)_heightPlayer.Invoke(null, null); }
            catch (Exception e) { FirstN.Log("box.xslot.row", 3, "[Everheim/箱] ExtraSlots の行の判定で落ちた: " + e.Message); return 0; }
        }

        /// <summary>
        /// 矢・食べ物・薬を手持ちから箱へ動かすとき、位置と判定をサーバーへ知らせる（同じ品の名前と位置で1回だけ）。
        /// 2026-11-21 作者「一括収納のボタンです。そして、収納されるのは、装備されていない矢だけが収納される。」まだ漏れがあれば、次の1回で原因が分かる。
        /// </summary>
        internal static void NoteMove(string what, Inventory inv, ItemDrop.ItemData i)
        {
            try
            {
                var t = i.m_shared.m_itemType;
                if (t != ItemDrop.ItemData.ItemType.Ammo && t != ItemDrop.ItemData.ItemType.AmmoNonEquipable && t != ItemDrop.ItemData.ItemType.Consumable) return;
                string key = what + "|" + i.m_shared.m_name + "|" + i.m_gridPos.x + "," + i.m_gridPos.y;
                if (_noted.Count > 40 || !_noted.Add(key)) return;
                ClientErrors.Note($"[Everheim/箱] {what}で手持ちから動かした: {i.m_shared.m_name}×{i.m_stack} 位置({i.m_gridPos.x},{i.m_gridPos.y}) 持ち物 {inv.GetWidth()}x{inv.GetHeight()}・枠の行 {SlotRow()}・品の判定 {(_item != null ? "有" : "無")}・マス {IsSlotPos(i.m_gridPos)}・一覧 {InList(i)}・装備 {i.m_equipped}");
            }
            catch (Exception) { }
        }
    }

    /// <summary>
    /// バニラの箱の「まとめて入れる」（Inventory.StackAll）で、ExtraSlots の枠の品を動かさない（2026-11-21）。
    /// 作者の言葉:「矢が回収されるやつ治ってないらしい。弓の武器のところに集まるのかも。」
    /// StackAll は「箱にすでにある品と同じ名前の物を、装備中の物だけ除いて」持ち物から移す（assembly_valheim 1.0 を ilspycmd で読んだ）。
    /// ExtraSlots の枠は持ち物の一部なので、装備していない矢や食べ物がそこから箱へ行っていた（Everheim の「送る・全部入れる」は前から守っていた）。
    /// 「装備中か」（Humanoid.IsItemEquiped）の問いを「装備中か、ExtraSlots の枠にあるか」に差し替える。
    /// </summary>
    [HarmonyPatch(typeof(Inventory), nameof(Inventory.StackAll))]
    internal static class ExtraSlotsGuard_StackAll
    {
        private static readonly MethodInfo Orig = AccessTools.Method(typeof(Humanoid), nameof(Humanoid.IsItemEquiped));
        private static readonly MethodInfo Repl = AccessTools.Method(typeof(ExtraSlotsGuard_StackAll), nameof(Keep));

        internal static bool Keep(Humanoid h, ItemDrop.ItemData i)
        {
            if (h.IsItemEquiped(i)) return true;
            try
            {
                if (h is Player p && p == Player.m_localPlayer && ExtraSlotsGuard.InSlot(i))
                {
                    FirstN.Log("box.stackall.xslot", 5, $"[Everheim/箱] まとめて入れるで ExtraSlots の枠の {i.m_shared.m_name} を動かさなかった");
                    return true;
                }
            }
            catch (Exception) { }
            return false;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            int n = 0;
            foreach (CodeInstruction ci in instructions)
            {
                if (Orig != null && ci.Calls(Orig))
                {
                    ci.opcode = System.Reflection.Emit.OpCodes.Call;
                    ci.operand = Repl;
                    n++;
                }
                yield return ci;
            }
            if (n == 0) Plugin.Log?.LogWarning("[Everheim/箱] StackAll に IsItemEquiped が見つからない（まとめて入れるは ExtraSlots の枠も動かす）");
        }
    }
}

namespace Everheim
{
    /// <summary>Backpacks（Smoothbrain）の装備中の背負い袋の中身を、反射で取る（Backpacks.API.GetEquippedBackpackInventory・ilspycmd で確かめた）。入っていなければ null。</summary>
    internal static class BackpackBridge
    {
        private static System.Reflection.MethodInfo _m;
        private static bool _looked;

        internal static Inventory Equipped()
        {
            try
            {
                if (!_looked)
                {
                    _looked = true;
                    System.Type t = HarmonyLib.AccessTools.TypeByName("Backpacks.API");
                    _m = t != null ? HarmonyLib.AccessTools.Method(t, "GetEquippedBackpackInventory") : null;
                }
                return _m?.Invoke(null, null) as Inventory;
            }
            catch (System.Exception) { return null; }
        }
    }
}

namespace Everheim
{
    /// <summary>
    /// 試験の命令 everheim_boxsend（tools/e2e/box_send_same_only.txt が使う・2026-12-05）。結果をログに1行で出す（BOXSEND_*）。
    ///   place … 目の前 3m に木の箱を置き、箱へ木 5 を入れる。持ち物の 3 段目へ木 20・石 20 を入れる（ホットバーの段は送らないので避ける）
    ///   open  … 置いた箱を本物の道（Container.Interact）で開く
    ///   send  … 開いている箱へ「送る」（BoxStack.QuickStack・ボタンと P キーと同じ入口）。
    ///           木が箱へ全部移り（箱 25・持ち物 0）、箱に無い石が持ち物に 20 残れば BOXSEND_OK、違えば BOXSEND_NG
    /// </summary>
    internal static class BoxSendTest
    {
        private const string Tag = "[Everheim/箱] ";
        private static Container _box;

        internal static void Install()
        {
            new Terminal.ConsoleCommand("everheim_boxsend",
                "place / open / send = 開いた箱へ送るのは箱にある品だけかを確かめる（BOXSEND_* の行）",
                a =>
                {
                    try
                    {
                        Player p = Player.m_localPlayer;
                        if (p == null) { Plugin.Log.LogWarning(Tag + "BOXSEND_NG プレイヤーがいない"); return; }
                        string sub = a.Length > 1 ? a[1].ToLowerInvariant() : "send";
                        if (sub == "place") Place(p);
                        else if (sub == "open") { if (_box != null) _box.Interact(p, false, false); Plugin.Log.LogInfo(Tag + "BOXSEND_OPEN " + (_box != null)); }
                        else Send(p);
                    }
                    catch (Exception e) { Plugin.Log.LogWarning(Tag + "BOXSEND_NG 命令で落ちた: " + e); }
                });
        }

        private static ItemDrop.ItemData Make(string prefab, int n)
        {
            GameObject pf = ObjectDB.instance.GetItemPrefab(prefab);
            ItemDrop.ItemData it = pf.GetComponent<ItemDrop>().m_itemData.Clone();
            it.m_dropPrefab = pf;
            it.m_stack = n;
            return it;
        }

        private static void Place(Player p)
        {
            GameObject pf = ZNetScene.instance.GetPrefab("piece_chest_wood");
            if (pf == null) { Plugin.Log.LogWarning(Tag + "BOXSEND_NG 箱の prefab が無い"); return; }
            Vector3 pos = p.transform.position + p.transform.forward * 3f;
            GameObject go = UnityEngine.Object.Instantiate(pf, pos, Quaternion.LookRotation(-p.transform.forward));
            _box = go.GetComponentInChildren<Container>();
            _box.GetInventory().AddItem(Make("Wood", 5));
            Inventory inv = p.GetInventory();
            inv.AddItem(Make("Wood", 20), new Vector2i(0, 2));
            inv.AddItem(Make("Stone", 20), new Vector2i(1, 2));
            Plugin.Log.LogInfo(Tag + "BOXSEND_PLACED");
        }

        private static void Send(Player p)
        {
            if (_box == null || Boxes.OpenBox != _box) { Plugin.Log.LogWarning(Tag + "BOXSEND_NG 箱が開いていない"); return; }
            BoxStack.QuickStack(p);
            Inventory inv = p.GetInventory();
            int wood = inv.CountItems("$item_wood"), stone = inv.CountItems("$item_stone");
            int boxWood = _box.GetInventory().CountItems("$item_wood"), boxStone = _box.GetInventory().CountItems("$item_stone");
            bool ok = wood == 0 && boxWood == 25 && stone == 20 && boxStone == 0;
            Plugin.Log.LogInfo(Tag + (ok ? "BOXSEND_OK" : "BOXSEND_NG") + " 持ち物 木 " + wood + " 石 " + stone + " ／ 箱 木 " + boxWood + " 石 " + boxStone);
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    internal static class BoxSendTest_InitTerminal
    {
        private static void Postfix()
        {
            try { BoxSendTest.Install(); }
            catch (Exception e) { FirstN.Log("box.send.cmd", 1, "[Everheim/箱] 試験の命令を足せなかった: " + e.Message); }
        }
    }
}
