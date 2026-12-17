using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// R1 近くの箱から使う（CraftFromContainers の作り直し・2026-11-18）。
    ///
    /// 作り方（元の mod とは違う。行は写していない）:
    ///   元の mod は「材料の判定」「必要数の表示」「消費」を1つずつ書き直していた。
    ///   ここはバニラの判定をそのまま走らせ、その間だけ「手持ちの数」に近くの箱の数を足す（範囲＝BoxCraft の文脈）。
    ///     Player.HaveRequirementItems（作る・強化）・Player.HaveRequirements(Piece)（建てる）・InventoryGui.SetupRequirement（必要数の表示）
    ///       → その間 Inventory.CountItems / HaveItem（手持ちの持ち物に対してだけ）に箱の数を足す。
    ///     Player.ConsumeResources（作る・建てる）
    ///       → その間 Inventory.RemoveItem(名前, 数) で、手持ちで足りない分を近くの箱から抜く。
    ///   炉・窯・焚き火・料理台・バリスタは、手持ちに無いときだけ箱から1つ手持ちへ移し、バニラの「入れる」にそのまま渡す。
    ///   FillAllKey（Shift）を押していれば、入るだけ繰り返す。
    /// 範囲:
    ///   作る・建てる＝台（作業台・炉床など）の建てられる範囲 × StationRangeMult（1.5）を台の位置から。台が無いときは BaseRange × 1.5 を自分の位置から。
    ///   外に置く物＝BaseRange × OutdoorRangeMult（2）をその物の位置から。
    /// 🔴 表示（必要数・作れるかの色）は、だれも開いていない箱を持ち主かどうかを問わず数える（受け渡しを頼まない）。
    ///   作る・置くの直前の判定と抜くとき（commit＝DoCrafting・UpdatePlacement の中）は「自分が持ち主で、だれも開いていない箱」だけ
    ///   （数えた箱と抜く箱を同じにして、ただで作れる・二重に抜くを起こさない）。受け渡しは「作る」を押したとき・建てる品を選んで足りないときだけ頼む。
    ///   2026-12-05: 前は表示のために近くの箱の持ち主を全部取り、画面を開いている間ずっと渡さなかった（もう1人が何もできなかった）。
    /// </summary>
    internal static class BoxCraft
    {
        private static int _scope, _commit;
        private static bool _consuming, _raw;
        private static Vector3 _c;
        private static float _r;

        /// <summary>範囲ごとの「使える箱」と数（1秒持つ。建てる画面は台ごとに範囲が変わるので、範囲ごとに分けて持つ）。</summary>
        private sealed class Ctx
        {
            public List<Container> List;      // 自分が持ち主の箱（作る・置くの直前と抜くとき）
            public List<Container> Readable;  // 数えてよい箱（表示）
            public float At;
            public readonly Dictionary<string, int> Counts = new Dictionary<string, int>();
        }

        private static readonly Dictionary<string, Ctx> _ctx = new Dictionary<string, Ctx>();

        internal static bool Active => Boxes.CraftOn && !Boxes.Held(Boxes.PreventKey.Value) && Player.m_localPlayer != null;

        internal static void Invalidate()
        {
            _ctx.Clear();
        }

        private static string KeyOf(Vector3 c, float r)
        {
            return Mathf.RoundToInt(c.x * 2f) + "," + Mathf.RoundToInt(c.y * 2f) + "," + Mathf.RoundToInt(c.z * 2f) + "," + Mathf.RoundToInt(r * 10f);
        }

        private static Ctx Get(Vector3 c, float r)
        {
            string k = KeyOf(c, r);
            if (_ctx.TryGetValue(k, out Ctx x) && Time.time - x.At < 1f) return x;
            if (_ctx.Count > 32) _ctx.Clear();
            x = new Ctx { List = Boxes.Usable(c, r, false), Readable = Boxes.Readable(c, r), At = Time.time };
            _ctx[k] = x;
            return x;
        }

        /// <summary>作る・置くを押してから使い終わるまでの箱（数秒だけ）。この間だけ、ほかの人の受け渡しの頼みを断る。</summary>
        private static readonly Dictionary<int, float> _hold = new Dictionary<int, float>();

        internal static bool Holding(Container b)
        {
            return b != null && _hold.TryGetValue(b.GetInstanceID(), out float t) && Time.time < t;
        }

        internal static void HoldOwned(Vector3 c, float r, float seconds)
        {
            foreach (Container b in Boxes.Usable(c, r, false)) _hold[b.GetInstanceID()] = Time.time + seconds;
        }

        private static float _actUntil;

        /// <summary>作る・置くを押した直後（3秒）。この間に受け取った箱も、使い終わるまで渡さない。</summary>
        internal static void MarkAct(float seconds) { _actUntil = Mathf.Max(_actUntil, Time.time + seconds); }

        internal static void OnGranted(Container b)
        {
            if (b != null && Time.time < _actUntil) _hold[b.GetInstanceID()] = _actUntil;
            Invalidate();
        }

        internal static bool InCommit => _commit > 0;
        internal static void BeginCommit() { _commit++; }
        internal static void EndCommit() { if (_commit > 0) _commit--; }

        private static float _wantAt;

        /// <summary>
        /// 要る品が入っている、持ち主でない近くの箱に受け渡しを頼む（作る・置くの前だけ）。
        /// onlyShort なら、手持ちと自分が持ち主の箱で足りない品だけ（建てる品を選んでいる間、毎こま呼ばれても頼みすぎないように）。
        /// </summary>
        internal static void Want(Player p, Vector3 c, float r, Piece.Requirement[] reqs, int quality, int multiplier, bool onlyShort)
        {
            if (!Active || p == null || reqs == null) return;
            var names = new HashSet<string>();
            Inventory inv = p.GetInventory();
            foreach (Piece.Requirement req in reqs)
            {
                if (req == null || req.m_resItem == null) continue;
                string name = req.m_resItem.m_itemData.m_shared.m_name;
                if (onlyShort)
                {
                    int need = req.GetAmount(quality) * multiplier;
                    int have;
                    _raw = true;
                    try { have = inv.CountItems(name); }
                    finally { _raw = false; }
                    foreach (Container b in Boxes.Usable(c, r, false)) have += b.GetInventory().CountItems(name);
                    if (have >= need) continue;
                }
                names.Add(name);
            }
            if (names.Count == 0) return;
            long pid = p.GetPlayerID();
            foreach (Container b in Boxes.Readable(c, r))
            {
                ZNetView nv = Boxes.Nv(b);
                bool has = false;
                foreach (string n in names) if (b.GetInventory().HaveItem(n, false)) { has = true; break; }
                if (BoxRules.ShouldAsk(intent: true, isOwner: nv.IsOwner(), openedByOther: false, hasNeeded: has)) BoxLease.Ask(b, pid);
            }
        }

        /// <summary>建てる品を選んでいる間、足りなければ（1秒に1回まで）頼む。</summary>
        internal static void WantBuild(Player p, Piece piece)
        {
            if (piece == null || Time.time < _wantAt) return;
            _wantAt = Time.time + 1f;
            BuildCtx(p, piece, out Vector3 c, out float r);
            MarkAct(1.5f);
            Want(p, c, r, piece.m_resources, 1, 1, onlyShort: true);
        }

        internal static List<Container> Sources(Vector3 c, float r) => Get(c, r).List;

        private static float StationRange(CraftingStation st)
        {
            float r = st != null ? st.GetStationBuildRange() : 0f;
            return (r > 0f ? r : Boxes.Base) * Boxes.StationM;
        }

        internal static void CraftCtx(Player p, out Vector3 c, out float r)
        {
            CraftingStation st = p.GetCurrentCraftingStation();
            c = st != null ? st.transform.position : p.transform.position;
            r = StationRange(st);
        }

        internal static void BuildCtx(Player p, Piece piece, out Vector3 c, out float r)
        {
            CraftingStation st = null;
            if (piece != null && piece.m_craftingStation != null)
                st = CraftingStation.HaveBuildStationInRange(piece.m_craftingStation.m_name, p.transform.position);
            c = st != null ? st.transform.position : p.transform.position;
            r = StationRange(st);
        }

        internal static bool Enter(Vector3 c, float r)
        {
            if (!Active) return false;
            if (_scope++ == 0) { _c = c; _r = r; }
            return true;
        }

        internal static void Exit(bool entered)
        {
            if (entered && _scope > 0) _scope--;
        }

        private static bool IsMine(Inventory inv)
        {
            Player p = Player.m_localPlayer;
            return p != null && inv == p.GetInventory();
        }

        /// <summary>箱にある数（同じ文脈の中では1秒まとめて数える）。</summary>
        internal static int Extra(string name, int quality, bool wl)
        {
            Ctx x = Get(_c, _r);
            string key = name + "|" + quality.ToString(CultureInfo.InvariantCulture) + "|" + (wl ? "1" : "0");
            if (x.Counts.TryGetValue(key, out int n)) return n;
            n = 0;
            if (_commit > 0)
            {
                foreach (Container b in x.List)
                    if (StillMine(b)) n += b.GetInventory().CountItems(name, quality, wl);
            }
            else
            {
                foreach (Container b in x.Readable)
                    if (StillReadable(b)) n += b.GetInventory().CountItems(name, quality, wl);
            }
            x.Counts[key] = n;
            return n;
        }

        /// <summary>まだ自分が持ち主で、だれも開いていないか（一覧を作った後に、ほかの人が開いて持ち主が移ることがある）。</summary>
        internal static bool StillMine(Container b)
        {
            if (b == null) return false;
            ZNetView nv = Boxes.Nv(b);
            return nv != null && nv.IsValid() && nv.IsOwner() && !Boxes.InUse(b);
        }

        /// <summary>まだだれも開いていないか（表示の数えるとき）。</summary>
        internal static bool StillReadable(Container b)
        {
            if (b == null) return false;
            ZNetView nv = Boxes.Nv(b);
            return nv != null && nv.IsValid() && !Boxes.InUse(b);
        }

        internal static bool InScope(Inventory inv) => _scope > 0 && !_raw && IsMine(inv);

        internal static void OnCount(Inventory inv, string name, int quality, bool wl, ref int result)
        {
            if (!InScope(inv) || name == null) return;
            result += Extra(name, quality, wl);
        }

        internal static void OnHave(Inventory inv, string name, bool wl, ref bool result)
        {
            if (result || !InScope(inv) || name == null) return;
            result = Extra(name, -1, wl) > 0;
        }

        /// <summary>消費: 手持ちで足りない分を箱から抜き、手持ちから抜く数を手持ちの数に減らす。</summary>
        internal static void OnRemove(Inventory inv, string name, ref int amount, int quality, bool wl)
        {
            if (!_consuming || !InScope(inv) || name == null || amount <= 0) return;
            _raw = true;
            int have;
            try { have = inv.CountItems(name, quality, wl); }
            finally { _raw = false; }
            if (have >= amount) return;
            int need = amount - have;
            foreach (Container b in Sources(_c, _r))
            {
                if (need <= 0) break;
                if (!StillMine(b)) continue;
                need -= Take(b.GetInventory(), name, need, quality, wl, keepOne: false);
            }
            if (need > 0) FirstN.Log("box.short", 5, "[Everheim/箱] 箱から抜く数が足りなかった: " + name + " 残り " + need);
            HoldOwned(_c, _r, 2f);
            amount = have;
            Invalidate();
        }

        /// <summary>箱の持ち物から name を最大 n 抜く。keepOne なら各品を1つ残す。抜いた数を返す。</summary>
        internal static int Take(Inventory inv, string name, int n, int quality, bool wl, bool keepOne)
        {
            int taken = 0;
            int left = keepOne ? inv.CountItems(name, quality, wl) - 1 : int.MaxValue;
            if (left <= 0) return 0;
            List<ItemDrop.ItemData> items = inv.GetAllItems();
            for (int i = items.Count - 1; i >= 0 && taken < n && left > 0; i--)
            {
                ItemDrop.ItemData it = items[i];
                if (it.m_shared.m_name != name) continue;
                if (quality >= 0 && it.m_quality != quality) continue;
                if (wl && it.m_worldLevel < Game.m_worldLevel) continue;
                int k = Mathf.Min(it.m_stack, Mathf.Min(n - taken, left));
                it.m_stack -= k;
                taken += k;
                left -= k;
                if (it.m_stack <= 0) items.RemoveAt(i);
            }
            if (taken > 0) Boxes.Changed(inv);
            return taken;
        }

        internal static void BeginConsume() { _consuming = true; }
        internal static void EndConsume() { _consuming = false; }

        // ---- 外に置く物（炉・焚き火・料理台・バリスタ）へ、手持ちに無いとき箱から1つ移す ----

        internal static bool OutdoorActive => Active;

        /// <summary>prefabNames のどれかを、center の外の範囲の箱から手持ちへ count 個まで移す。移した数。</summary>
        internal static int PullToPlayer(Vector3 center, IList<ItemDrop> candidates, int count, string disallow)
        {
            Player p = Player.m_localPlayer;
            if (p == null || candidates == null || count <= 0) return 0;
            HashSet<string> no = Boxes.Split(disallow);
            Inventory inv = p.GetInventory();
            int moved = 0;
            foreach (Container b in Boxes.Usable(center, Boxes.OutdoorRange, true))
            {
                foreach (ItemDrop cand in candidates)
                {
                    if (cand == null || no.Contains(cand.gameObject.name)) continue;
                    string name = cand.m_itemData.m_shared.m_name;
                    if (BoxLock.Locked(b, name)) continue;   // 箱の中の品の錠（炉・窯・焚き火・料理台へ入れない）
                    // 山ごとにまとめて移す（2026-11-26・1個ずつだと移すたびに箱の保存と持ち物の更新が走り、
                    //   Shift+E で炭焼き窯へ箱の木を25本入れる瞬間が重かった）。まとめて入らないときだけ1個ずつ。
                    while (moved < count)
                    {
                        ItemDrop.ItemData it = b.GetInventory().GetItem(name);
                        if (it == null) break;
                        int k = Math.Min(count - moved, it.m_stack);
                        if (k > 1 && MoveOut(b.GetInventory(), it, k, inv)) { moved += k; continue; }
                        if (!MoveOut(b.GetInventory(), it, 1, inv)) break;
                        moved++;
                    }
                    if (moved >= count) return moved;
                }
            }
            return moved;
        }

        /// <summary>from の山 it から k 個を to へ移す（写しを入れてから元を減らす。入りきらないなら何もしない）。</summary>
        internal static bool MoveOut(Inventory from, ItemDrop.ItemData it, int k, Inventory to)
        {
            if (k <= 0 || it.m_stack < k) return false;
            ItemDrop.ItemData part = it.Clone();
            part.m_stack = k;
            if (!to.CanAddItem(part, k) || !to.AddItem(part)) return false;
            it.m_stack -= k;
            if (it.m_stack <= 0) from.RemoveItem(it);
            else Boxes.Changed(from);
            return true;
        }

        internal static void PullRecipe(Player p, Piece.Requirement[] reqs, int quality, int multiplier)
        {
            CraftCtx(p, out Vector3 c, out float r);
            Inventory inv = p.GetInventory();
            int moved = 0;
            foreach (Piece.Requirement req in reqs)
            {
                if (req.m_resItem == null) continue;
                string name = req.m_resItem.m_itemData.m_shared.m_name;
                int need = req.GetAmount(quality) * multiplier - inv.CountItems(name);
                foreach (Container b in Boxes.Usable(c, r, true))
                {
                    if (need <= 0) break;
                    while (need > 0)
                    {
                        ItemDrop.ItemData it = b.GetInventory().GetItem(name);
                        if (it == null) break;
                        int k = Mathf.Min(need, it.m_stack);
                        if (!MoveOut(b.GetInventory(), it, k, inv)) { need = 0; break; }
                        need -= k;
                        moved += k;
                    }
                }
            }
            Invalidate();
            if (moved > 0) InventoryGui.instance?.m_moveItemEffects.Create(p.transform.position, Quaternion.identity);
        }
    }

    // ------------------------------------------------------------------
    // 数える・持っている・抜く（手持ちの持ち物に対してだけ、文脈の中で）
    // ------------------------------------------------------------------

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.CountItems), new[] { typeof(string), typeof(int), typeof(bool) })]
    public static class BoxCraft_CountItems
    {
        private static void Postfix(Inventory __instance, string name, int quality, bool matchWorldLevel, ref int __result)
        {
            try { BoxCraft.OnCount(__instance, name, quality, matchWorldLevel, ref __result); }
            catch (Exception e) { FirstN.Log("box.count", 3, "[Everheim/箱] 数えるところで落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.HaveItem), new[] { typeof(string), typeof(bool) })]
    public static class BoxCraft_HaveItem
    {
        private static void Postfix(Inventory __instance, string name, bool matchWorldLevel, ref bool __result)
        {
            try { BoxCraft.OnHave(__instance, name, matchWorldLevel, ref __result); }
            catch (Exception e) { FirstN.Log("box.have", 3, "[Everheim/箱] 持っているかで落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.RemoveItem), new[] { typeof(string), typeof(int), typeof(int), typeof(bool) })]
    public static class BoxCraft_RemoveItem
    {
        private static void Prefix(Inventory __instance, string name, ref int amount, int itemQuality, bool worldLevelBased)
        {
            try { BoxCraft.OnRemove(__instance, name, ref amount, itemQuality, worldLevelBased); }
            catch (Exception e) { FirstN.Log("box.remove", 3, "[Everheim/箱] 抜くところで落ちた: " + e.Message); }
        }
    }

    // ------------------------------------------------------------------
    // 文脈（どこから・どこまでの箱を使うか）
    // ------------------------------------------------------------------

    [HarmonyPatch(typeof(Player), "HaveRequirementItems")]
    public static class BoxCraft_HaveRequirementItems
    {
        private static void Prefix(Player __instance, bool discover, out bool __state)
        {
            __state = false;
            if (discover || __instance != Player.m_localPlayer) return;
            BoxCraft.CraftCtx(__instance, out Vector3 c, out float r);
            __state = BoxCraft.Enter(c, r);
        }

        private static void Finalizer(bool __state) => BoxCraft.Exit(__state);
    }

    [HarmonyPatch(typeof(Player), nameof(Player.HaveRequirements), new[] { typeof(Piece), typeof(Player.RequirementMode) })]
    public static class BoxCraft_HaveRequirementsPiece
    {
        private static void Prefix(Player __instance, Piece piece, Player.RequirementMode mode, out bool __state)
        {
            __state = false;
            if (mode == Player.RequirementMode.IsKnown || __instance != Player.m_localPlayer) return;
            BoxCraft.BuildCtx(__instance, piece, out Vector3 c, out float r);
            __state = BoxCraft.Enter(c, r);
            if (__state && !BoxCraft.InCommit && mode == Player.RequirementMode.CanBuild && piece != null && piece == __instance.GetSelectedPiece())
            {
                try { BoxCraft.WantBuild(__instance, piece); }
                catch (Exception e) { FirstN.Log("box.wantbuild", 3, "[Everheim/箱] 建てる品の受け渡しで落ちた: " + e.Message); }
            }
        }

        private static void Finalizer(bool __state) => BoxCraft.Exit(__state);
    }

    /// <summary>必要数の表示: 手持ちと箱を足した数を「持っている数/必要数」で出す（説明の文は付けない）。</summary>
    [HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.SetupRequirement))]
    public static class BoxCraft_SetupRequirement
    {
        private static void Prefix(Player player, bool craft, out bool __state)
        {
            __state = false;
            if (player == null || player != Player.m_localPlayer) return;
            Vector3 c; float r;
            if (craft) BoxCraft.CraftCtx(player, out c, out r);
            else BoxCraft.BuildCtx(player, player.GetSelectedPiece(), out c, out r);
            __state = BoxCraft.Enter(c, r);
        }

        private static void Postfix(Transform elementRoot, Piece.Requirement req, Player player, int quality, int craftMultiplier, bool __state, bool __result)
        {
            try
            {
                if (!__state || !__result || req == null || req.m_resItem == null) return;
                int need = req.GetAmount(quality) * craftMultiplier;
                if (need <= 0) return;
                int have = player.GetInventory().CountItems(req.m_resItem.m_itemData.m_shared.m_name);
                TMP_Text t = elementRoot.Find("res_amount")?.GetComponent<TMP_Text>();
                if (t != null) t.text = have.ToString(CultureInfo.InvariantCulture) + "/" + need.ToString(CultureInfo.InvariantCulture);
            }
            catch (Exception e) { FirstN.Log("box.req", 3, "[Everheim/箱] 必要数の表示で落ちた: " + e.Message); }
        }

        private static void Finalizer(bool __state) => BoxCraft.Exit(__state);
    }

    [HarmonyPatch(typeof(Player), nameof(Player.ConsumeResources))]
    public static class BoxCraft_ConsumeResources
    {
        private static void Prefix(Player __instance, out bool __state)
        {
            __state = false;
            if (__instance != Player.m_localPlayer) return;
            Vector3 c; float r;
            if (InventoryGui.IsVisible()) BoxCraft.CraftCtx(__instance, out c, out r);
            else BoxCraft.BuildCtx(__instance, __instance.GetSelectedPiece(), out c, out r);
            __state = BoxCraft.Enter(c, r);
            if (__state) BoxCraft.BeginConsume();
        }

        private static void Finalizer(bool __state)
        {
            if (__state) BoxCraft.EndConsume();
            BoxCraft.Exit(__state);
        }
    }

    /// <summary>作る・置くの直前に数え直させる（1秒前の数で判定して、足りないまま作らない）。</summary>
    /// 🔴 作る（DoCrafting）と置く（UpdatePlacement＝「足りるか」の判定・TryPlacePiece・ConsumeResources が入っている）の中だけ commit:
    ///   自分が持ち主の箱だけを数える（表示は持ち主を問わず数えるので、判定と抜く箱をここで揃える）。
    [HarmonyPatch(typeof(InventoryGui), "DoCrafting")]
    public static class BoxCraft_DoCrafting
    {
        private static void Prefix() { BoxCraft.Invalidate(); BoxCraft.BeginCommit(); }
        private static void Finalizer() { BoxCraft.EndCommit(); BoxCraft.Invalidate(); }
    }

    [HarmonyPatch(typeof(Player), "UpdatePlacement")]
    public static class BoxCraft_UpdatePlacement
    {
        private static void Prefix(Player __instance, out bool __state)
        {
            __state = __instance == Player.m_localPlayer;
            if (__state) { BoxCraft.Invalidate(); BoxCraft.BeginCommit(); }
        }

        private static void Finalizer(bool __state)
        {
            if (!__state) return;
            BoxCraft.EndCommit();
            BoxCraft.Invalidate();
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.TryPlacePiece))]
    public static class BoxCraft_TryPlacePiece
    {
        private static void Prefix() => BoxCraft.Invalidate();
    }

    /// <summary>PullKey（Ctrl）を押しながら「作る」: 作らずに足りない材料を箱から手持ちへ取り出す（元と同じ）。</summary>
    [HarmonyPatch(typeof(InventoryGui), "OnCraftPressed")]
    public static class BoxCraft_OnCraftPressed
    {
        // RecipeDataPair は InventoryGui の中の非公開の型なので、反射で中身を読む
        private static readonly FieldInfo Selected = AccessTools.Field(typeof(InventoryGui), "m_selectedRecipe");

        private static bool Prefix(InventoryGui __instance)
        {
            try
            {
                if (!BoxCraft.Active) return true;
                object sel = Selected.GetValue(__instance);
                Recipe recipe = Traverse.Create(sel).Property("Recipe").GetValue<Recipe>();
                ItemDrop.ItemData upgrade = Traverse.Create(sel).Property("ItemData").GetValue<ItemDrop.ItemData>();
                if (recipe == null) return true;
                int quality = upgrade == null ? 1 : upgrade.m_quality + 1;
                if (!Boxes.Held(Boxes.PullKey.Value))
                {
                    // 作るまでの間（バニラの m_craftDuration 2秒・技能で最短 0.8秒）に受け渡しを受け取り、持っている箱は使い終わるまで渡さない
                    Player p = Player.m_localPlayer;
                    BoxCraft.CraftCtx(p, out Vector3 c, out float r);
                    BoxCraft.Want(p, c, r, recipe.m_resources, quality, 1, onlyShort: false);
                    BoxCraft.HoldOwned(c, r, 3f);
                    BoxCraft.MarkAct(3f);
                    return true;
                }
                BoxCraft.PullRecipe(Player.m_localPlayer, recipe.m_resources, quality, 1);
                return false;
            }
            catch (Exception e) { FirstN.Log("box.pull", 3, "[Everheim/箱] 取り出しで落ちた: " + e.Message); return true; }
        }
    }

    // ------------------------------------------------------------------
    // 外に置く物: 手持ちに無ければ箱から1つ移して、バニラの「入れる」に渡す。Shift なら入るだけ
    // ------------------------------------------------------------------

    internal static class BoxOutdoor
    {
        internal static bool Repeating;

        internal static ZNetView Nv(Component c)
        {
            ZNetView nv = c.GetComponent<ZNetView>();
            return nv != null ? nv : c.GetComponentInParent<ZNetView>();
        }

        internal static bool FillAll => Boxes.Held(Boxes.FillAllKey.Value);
    }

    [HarmonyPatch(typeof(Smelter), "OnAddOre")]
    public static class BoxCraft_SmelterOre
    {
        private static readonly MethodInfo FindCookable = AccessTools.Method(typeof(Smelter), "FindCookableItem");
        private static readonly MethodInfo QueueSize = AccessTools.Method(typeof(Smelter), "GetQueueSize");
        private static readonly MethodInfo Self = AccessTools.Method(typeof(Smelter), "OnAddOre");

        private static void Prefix(Smelter __instance, Humanoid user, ItemDrop.ItemData item)
        {
            try
            {
                if (item != null || user != Player.m_localPlayer || !BoxCraft.OutdoorActive) return;
                if ((int)QueueSize.Invoke(__instance, null) >= __instance.m_maxOre) return;
                if (FindCookable.Invoke(__instance, new object[] { user.GetInventory() }) != null) return;
                var from = new List<ItemDrop>();
                foreach (Smelter.ItemConversion cv in __instance.m_conversion) if (cv.m_from != null) from.Add(cv.m_from);
                BoxCraft.PullToPlayer(__instance.transform.position, from, 1, Boxes.OreDisallow.Value);
            }
            catch (Exception e) { FirstN.Log("box.ore", 3, "[Everheim/箱] 炉へ入れるところで落ちた: " + e.Message); }
        }

        private static void Postfix(Smelter __instance, Switch sw, Humanoid user, ItemDrop.ItemData item, bool __result)
        {
            if (!__result || item != null || BoxOutdoor.Repeating || user != Player.m_localPlayer || !BoxCraft.OutdoorActive || !BoxOutdoor.FillAll) return;
            BoxOutdoor.Repeating = true;
            try
            {
                for (int i = 0; i < 100 && (int)QueueSize.Invoke(__instance, null) < __instance.m_maxOre; i++)
                    if (!(bool)Self.Invoke(__instance, new object[] { sw, user, null })) break;
            }
            catch (Exception e) { FirstN.Log("box.ore2", 3, "[Everheim/箱] 炉へ入るだけ入れるところで落ちた: " + e.Message); }
            finally { BoxOutdoor.Repeating = false; }
        }
    }

    [HarmonyPatch(typeof(Smelter), "OnAddFuel")]
    public static class BoxCraft_SmelterFuel
    {
        private static readonly MethodInfo GetFuel = AccessTools.Method(typeof(Smelter), "GetFuel");
        private static readonly MethodInfo Self = AccessTools.Method(typeof(Smelter), "OnAddFuel");

        private static void Prefix(Smelter __instance, Humanoid user, ItemDrop.ItemData item)
        {
            try
            {
                if (item != null || user != Player.m_localPlayer || !BoxCraft.OutdoorActive || __instance.m_fuelItem == null) return;
                if ((float)GetFuel.Invoke(__instance, null) > __instance.m_maxFuel - 1) return;
                if (user.GetInventory().HaveItem(__instance.m_fuelItem.m_itemData.m_shared.m_name)) return;
                BoxCraft.PullToPlayer(__instance.transform.position, new[] { __instance.m_fuelItem }, 1, Boxes.FuelDisallow.Value);
            }
            catch (Exception e) { FirstN.Log("box.fuel", 3, "[Everheim/箱] 炉の燃料で落ちた: " + e.Message); }
        }

        private static void Postfix(Smelter __instance, Switch sw, Humanoid user, ItemDrop.ItemData item, bool __result)
        {
            if (!__result || item != null || BoxOutdoor.Repeating || user != Player.m_localPlayer || !BoxCraft.OutdoorActive || !BoxOutdoor.FillAll) return;
            BoxOutdoor.Repeating = true;
            try
            {
                for (int i = 0; i < 100 && (float)GetFuel.Invoke(__instance, null) <= __instance.m_maxFuel - 1; i++)
                    if (!(bool)Self.Invoke(__instance, new object[] { sw, user, null })) break;
            }
            catch (Exception e) { FirstN.Log("box.fuel2", 3, "[Everheim/箱] 炉の燃料を入るだけ入れるところで落ちた: " + e.Message); }
            finally { BoxOutdoor.Repeating = false; }
        }
    }

    [HarmonyPatch(typeof(Fireplace), nameof(Fireplace.Interact))]
    public static class BoxCraft_Fireplace
    {
        private static bool Wants(Fireplace f, ZNetView nv, Humanoid user, bool hold, bool alt)
        {
            if (hold || user != Player.m_localPlayer || !BoxCraft.OutdoorActive) return false;
            if (!f.m_canRefill || f.m_infiniteFuel || f.m_fuelItem == null || nv == null || !nv.IsValid()) return false;
            float fuel = nv.GetZDO().GetFloat(ZDOVars.s_fuel);
            if (f.m_canTurnOff && !alt && fuel > 0f) return false;
            return Mathf.CeilToInt(fuel) < f.m_maxFuel;
        }

        private static void Prefix(Fireplace __instance, Humanoid user, bool hold, bool alt)
        {
            try
            {
                ZNetView nv = BoxOutdoor.Nv(__instance);
                if (!Wants(__instance, nv, user, hold, alt)) return;
                if (user.GetInventory().HaveItem(__instance.m_fuelItem.m_itemData.m_shared.m_name)) return;
                BoxCraft.PullToPlayer(__instance.transform.position, new[] { __instance.m_fuelItem }, 1, Boxes.FuelDisallow.Value);
            }
            catch (Exception e) { FirstN.Log("box.fire", 3, "[Everheim/箱] 焚き火の燃料で落ちた: " + e.Message); }
        }

        private static void Postfix(Fireplace __instance, Humanoid user, bool hold, bool alt, bool __result)
        {
            if (!__result || BoxOutdoor.Repeating || !BoxOutdoor.FillAll) return;
            BoxOutdoor.Repeating = true;
            try
            {
                ZNetView nv = BoxOutdoor.Nv(__instance);
                for (int i = 0; i < 100 && Wants(__instance, nv, user, false, true); i++)
                {
                    if (!user.GetInventory().HaveItem(__instance.m_fuelItem.m_itemData.m_shared.m_name)
                        && BoxCraft.PullToPlayer(__instance.transform.position, new[] { __instance.m_fuelItem }, 1, Boxes.FuelDisallow.Value) == 0) break;
                    if (!__instance.Interact(user, false, true)) break;
                }
            }
            catch (Exception e) { FirstN.Log("box.fire2", 3, "[Everheim/箱] 焚き火へ入るだけ入れるところで落ちた: " + e.Message); }
            finally { BoxOutdoor.Repeating = false; }
        }
    }

    [HarmonyPatch(typeof(CookingStation), "OnAddFuelSwitch")]
    public static class BoxCraft_CookingFuel
    {
        private static readonly MethodInfo GetFuel = AccessTools.Method(typeof(CookingStation), "GetFuel");

        private static void Prefix(CookingStation __instance, Humanoid user, ItemDrop.ItemData item)
        {
            try
            {
                if (item != null || user != Player.m_localPlayer || !BoxCraft.OutdoorActive || __instance.m_fuelItem == null) return;
                if ((float)GetFuel.Invoke(__instance, null) > __instance.m_maxFuel - 1) return;
                if (user.GetInventory().HaveItem(__instance.m_fuelItem.m_itemData.m_shared.m_name)) return;
                BoxCraft.PullToPlayer(__instance.transform.position, new[] { __instance.m_fuelItem }, 1, Boxes.FuelDisallow.Value);
            }
            catch (Exception e) { FirstN.Log("box.cfuel", 3, "[Everheim/箱] 料理台の燃料で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(CookingStation), "OnInteract")]
    public static class BoxCraft_CookingFood
    {
        private static readonly MethodInfo HaveDone = AccessTools.Method(typeof(CookingStation), "HaveDoneItem");
        private static readonly MethodInfo FindCookable = AccessTools.Method(typeof(CookingStation), "FindCookableItem");
        private static readonly MethodInfo FreeSlot = AccessTools.Method(typeof(CookingStation), "GetFreeSlot");
        private static readonly MethodInfo FireLit = AccessTools.Method(typeof(CookingStation), "IsFireLit");

        private static void Prefix(CookingStation __instance, Humanoid user)
        {
            try
            {
                if (user != Player.m_localPlayer || !BoxCraft.OutdoorActive) return;
                if ((bool)HaveDone.Invoke(__instance, null)) return;
                if ((int)FreeSlot.Invoke(__instance, null) < 0) return;
                if (__instance.m_requireFire && !(bool)FireLit.Invoke(__instance, null)) return;
                if (FindCookable.Invoke(__instance, new object[] { user.GetInventory() }) != null) return;
                var from = new List<ItemDrop>();
                foreach (CookingStation.ItemConversion cv in __instance.m_conversion) if (cv.m_from != null) from.Add(cv.m_from);
                BoxCraft.PullToPlayer(__instance.transform.position, from, 1, Boxes.OreDisallow.Value);
            }
            catch (Exception e) { FirstN.Log("box.cook", 3, "[Everheim/箱] 料理台へ置くところで落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Turret), nameof(Turret.UseItem))]
    public static class BoxCraft_Turret
    {
        private static readonly MethodInfo FindAmmo = AccessTools.Method(typeof(Turret), "FindAmmoItem");

        private static bool Wants(Turret t, Humanoid user)
        {
            if (t.m_maxAmmo <= 0 || t.GetAmmo() >= t.m_maxAmmo) return false;
            return FindAmmo.Invoke(t, new object[] { user.GetInventory(), true }) == null;
        }

        private static void Pull(Turret t)
        {
            var cands = new List<ItemDrop>();
            string cur = t.GetAmmo() > 0 ? t.GetAmmoType() : null;
            foreach (Turret.AmmoType a in t.m_allowedAmmo)
                if (a.m_ammo != null && (cur == null || a.m_ammo.gameObject.name == cur)) cands.Add(a.m_ammo);
            BoxCraft.PullToPlayer(t.transform.position, cands, 1, "");
        }

        private static void Prefix(Turret __instance, Humanoid user, ItemDrop.ItemData item)
        {
            try
            {
                if (item != null || user != Player.m_localPlayer || !BoxCraft.OutdoorActive) return;
                if (Wants(__instance, user)) Pull(__instance);
            }
            catch (Exception e) { FirstN.Log("box.turret", 3, "[Everheim/箱] バリスタの矢で落ちた: " + e.Message); }
        }

        private static void Postfix(Turret __instance, Humanoid user, ItemDrop.ItemData item, bool __result)
        {
            if (!__result || item != null || BoxOutdoor.Repeating || user != Player.m_localPlayer || !BoxCraft.OutdoorActive || !BoxOutdoor.FillAll) return;
            BoxOutdoor.Repeating = true;
            try
            {
                for (int i = 0; i < 200 && __instance.GetAmmo() < __instance.m_maxAmmo; i++)
                {
                    if (Wants(__instance, user)) Pull(__instance);
                    if (!__instance.UseItem(user, null)) break;
                }
            }
            catch (Exception e) { FirstN.Log("box.turret2", 3, "[Everheim/箱] バリスタへ入るだけ入れるところで落ちた: " + e.Message); }
            finally { BoxOutdoor.Repeating = false; }
        }
    }
}
