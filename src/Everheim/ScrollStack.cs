using System;
using System.Collections.Generic;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// MagicRevamp の品（呪文のスクロール・エッセンス・紙）の重ねる数を、Everheim の値に揃える。Everheim の値が一番後に勝つ。
    ///
    /// 作者の言葉:
    ///   2026-11-25「task1.スクロールの魔法がスタックできないので、9999までできるようにしてほしい。」
    ///   2026-11-26「task2.魔法を重ねられない（アイスボルト、ヒールなど）」
    ///   2026-11-26「エッセンス系統だけスタック数の修正が反映されていないから、あちらでスタックに手を入れている可能性がある。Everheimは全ての後から反映されるようにしたい。」
    ///
    /// 相手（段B・MagicRevamp 1.5.1 を ilspycmd で読んだ StatsSetup）:
    ///   SetScrollsMaxStackSize / SetEssencesMaxStackSize / SetPaperMaxStackSize が、品ごとに上限を
    ///   「Spells / Essence / Papers Max Stack Size」（本番は 100）にして、その設定の SettingChanged に「同じ値へ戻す」を品ごとに登録する。
    ///   設定は ServerSync でサーバーの値が届くので、入った瞬間に全部 100 へ戻っていた（ItemStacks の 999 も Everheim の 9999 も負ける）。
    /// 直し:
    ///   ①その3つの関数の後置きで、MagicRevamp が触った品の名前と Everheim の値を覚える（スクロール 9999・エッセンスと紙 999）。
    ///   ②3つの設定の SettingChanged の後（同じコマと次のコマ）・ObjectDB の読み込みの後・持ち物へ入れる前（AddItem・CanAddItem）に、覚えた値をかけ直す。
    ///   保存の上限（65535）には収まる（コインの 9999 と同じ・V-053）。
    /// </summary>
    internal static class ScrollStack
    {
        internal const int Max = 9999;           // 呪文のスクロール
        internal const int MaterialMax = 999;    // エッセンス・紙（ItemStacks の他の素材と同じ）
        internal const string Token = "$bmr_scroll_";

        /// <summary>品の名前（$…）→ Everheim の重ねる数。MagicRevamp の StatsSetup が触った品だけが入る。</summary>
        private static readonly Dictionary<string, int> Want = new Dictionary<string, int>();

        internal static bool IsMagicRevampScroll(ItemDrop.ItemData.SharedData s)
        {
            return s != null && s.m_name != null && s.m_name.IndexOf(Token, StringComparison.Ordinal) >= 0;
        }

        private static int WantOf(ItemDrop.ItemData.SharedData s)
        {
            if (s == null || s.m_name == null) return 0;
            // 352_StackAll が入っていれば、重ねられる品は全部そちらの値（既定 9999）。MagicRevamp の品も同じ（2026-11-27）
            if (StackAll.On) return StackAll.WantOf(s);
            if (Want.TryGetValue(s.m_name, out int w)) return w;
            return IsMagicRevampScroll(s) ? Max : 0;
        }

        internal static void Note(ItemDrop.ItemData.SharedData s, int max)
        {
            if (s == null || string.IsNullOrEmpty(s.m_name)) return;
            Want[s.m_name] = max;
            Apply(s);
        }

        internal static void Apply(ItemDrop.ItemData.SharedData s)
        {
            int w = WantOf(s);
            if (w > 0 && s.m_maxStackSize != w) s.m_maxStackSize = w;
        }

        internal static int ApplyAll(ObjectDB db, bool quiet = false)
        {
            if (db?.m_items == null) return 0;
            int n = 0, changed = 0;
            foreach (var go in db.m_items)
            {
                ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                var s = d?.m_itemData?.m_shared;
                // MagicRevamp の Init が Everheim の後置きより先に走ったときのため、品の名前でも拾う（BMR_FireEssence・BMR_PaperLow など）
                if (s != null && go.name.StartsWith("BMR_", StringComparison.Ordinal)
                    && (go.name.EndsWith("Essence", StringComparison.Ordinal) || go.name.StartsWith("BMR_Paper", StringComparison.Ordinal))
                    && !Want.ContainsKey(s.m_name ?? "")) Want[s.m_name ?? ""] = MaterialMax;
                if (WantOf(s) <= 0) continue;
                int before = s.m_maxStackSize;
                Apply(s);
                if (s.m_maxStackSize != before) changed++;
                n++;
            }
            if (quiet) return changed;
            if (StackAll.On) { if (changed > 0) FirstN.Log("stack_all", 3, $"{StackAll.Tag} {changed} 品の重ねる数を {StackAllConfig.Max.Value} にした（重ねられる品すべて）"); }
            else if (n > 0) FirstN.Log("scroll_stack", 2, $"[Everheim/スクロール] MagicRevamp の品 {n} 品の重ねる数を Everheim の値にした（スクロール {Max}・エッセンスと紙 {MaterialMax}）");
            return changed;
        }

        private static bool _hooked;

        /// <summary>MagicRevamp の3つの「Max Stack Size」が変わった（サーバーの値が届いた）後に、Everheim の値をかけ直す。</summary>
        internal static void HookMagicRevamp()
        {
            if (_hooked) return;
            Type t = AccessTools.TypeByName("MagicRevamp.Plugin");
            if (t == null) return;
            int hooked = 0;
            foreach (string name in new[] { "_scrollsStackSize", "_essencesStackSize", "_paperStackSize" })
            {
                var f = AccessTools.Field(t, name);
                if (!(f?.GetValue(null) is BepInEx.Configuration.ConfigEntry<int> e)) continue;
                e.SettingChanged += (s, a) =>
                {
                    try
                    {
                        // MagicRevamp の購読（品ごと）より後に走るとは限らないので、次のコマでもう一度かける
                        ApplyAll(ObjectDB.instance, quiet: true);
                        if (ObjectDB.instance != null) ObjectDB.instance.StartCoroutine(Later());
                    }
                    catch (Exception) { }
                };
                hooked++;
            }
            if (hooked == 0) return;
            _hooked = true;
            Plugin.Log.LogInfo($"[Everheim/スクロール] MagicRevamp の重ねる数の設定 {hooked} つが変わったら Everheim の値をかけ直す");
        }

        private static System.Collections.IEnumerator Later()
        {
            yield return null;
            try { ApplyAll(ObjectDB.instance, quiet: true); } catch (Exception) { }
        }

        /// <summary>MagicRevamp の StatsSetup の3つの関数に後置きを付ける（mod が無ければ何もしない）。</summary>
        internal static void PatchStatsSetup(Harmony h)
        {
            Type t = AccessTools.TypeByName("MagicRevamp.Functions.StatsSetup") ?? AccessTools.TypeByName("StatsSetup");
            if (t != null)
            {
                int n = 0;
                n += Post(h, t, "SetScrollsMaxStackSize", nameof(AfterScrollDrop));
                n += Post(h, t, "SetEssencesMaxStackSize", nameof(AfterEssenceDrop));
                n += Post(h, t, "SetPaperMaxStackSize", nameof(AfterPaperData));
                Plugin.Log.LogInfo($"[Everheim/スクロール] MagicRevamp の StatsSetup の {n}/3 関数の後で Everheim の重ねる数をかける");
            }

            // 2026-11-26 作者「魔法modのスクロール関連のスタック数まだ治ってない。なんか、あとから上書きされている感がある。」
            // 段B（ItemStacksItemWeights を ilspycmd で読んだ ItemProcessing.PatchShared）: 品ごとに「最初に覚えた元の値」へ戻してから、
            //   一覧（yml の StackSize）にある品だけ 999 にする。BMR の品は一覧に無いので元の 100 へ戻る。これが持ち物を開いたとき
            //   （InventoryGui.Show）・持ち物の画面が更新されるたび（InventoryGrid.UpdateInventory）・読み込み・品が生まれたときに走る。
            //   → その関数の後で Everheim の値をかけ直す。
            // 2026-11-27 作者「ほかのmod系のスタック数を変える処理を止めてすべてこれで変えられるようにしたい。」
            //   → StackAll が入っている間は、PatchShared の重ねる数の書き込み（元の値へ戻す・一覧の値・倍率）を前後ではさんで無かったことにする。重さの処理はそのまま。
            PatchItemStacks(h, "起動");
        }

        private static bool _iswPatched;

        /// <summary>
        /// ItemStacksItemWeights の PatchShared をはさむ。Everheim は ItemStacksItemWeights より先に読み込まれる（本番サーバーのログで 173 行目と 342 行目）ので、
        /// 起動（Awake）の時点では型が見えない。全部の mod が読み込まれた後の ObjectDB.Awake でもう一度呼ぶ（2026-11-27）。
        /// </summary>
        internal static void PatchItemStacks(Harmony h, string when)
        {
            if (_iswPatched || h == null) return;
            Type isw = AccessTools.TypeByName("ItemStacksItemWeights.ItemProcessing");
            var ps = isw != null ? AccessTools.Method(isw, "PatchShared") : null;
            if (ps == null)
            {
                if (when != "起動") Plugin.Log.LogInfo($"[Everheim/重ねる数] ItemStacksItemWeights の PatchShared が見つからない（{when}）");
                return;
            }
            try
            {
                h.Patch(ps,
                    prefix: new HarmonyMethod(AccessTools.Method(typeof(ScrollStack), nameof(BeforeItemStacksShared))) { priority = Priority.First },
                    postfix: new HarmonyMethod(AccessTools.Method(typeof(ScrollStack), nameof(AfterItemStacksShared))) { priority = Priority.Last });
                _iswPatched = true;
                Plugin.Log.LogInfo($"[Everheim/重ねる数] ItemStacksItemWeights の重ねる数の書き込みを止める（重さは残す）: 当てた（{when}）");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/重ねる数] PatchShared に当てられなかった（{when}）: {e.Message}"); }
        }

        private static void BeforeItemStacksShared(ItemDrop.ItemData.SharedData shared, out int __state)
        {
            __state = shared != null ? shared.m_maxStackSize : 0;
        }

        private static void AfterItemStacksShared(ItemDrop.ItemData.SharedData shared, int __state)
        {
            try
            {
                if (shared == null) return;
                if (StackAll.On && __state > 0) shared.m_maxStackSize = __state;   // ItemStacksItemWeights の重ねる数の変更を戻す
                Apply(shared);
            }
            catch (Exception) { }
        }

        private static int Post(Harmony h, Type t, string method, string post)
        {
            try
            {
                var m = AccessTools.Method(t, method);
                if (m == null) return 0;
                h.Patch(m, postfix: new HarmonyMethod(AccessTools.Method(typeof(ScrollStack), post)) { priority = Priority.Last });
                return 1;
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/スクロール] {method} に後置きを付けられなかった: {e.Message}"); return 0; }
        }

        private static void AfterScrollDrop(ItemDrop item) { try { Note(item?.m_itemData?.m_shared, Max); } catch (Exception) { } }
        private static void AfterEssenceDrop(ItemDrop item) { try { Note(item?.m_itemData?.m_shared, MaterialMax); } catch (Exception) { } }
        private static void AfterPaperData(ItemDrop.ItemData item) { try { Note(item?.m_shared, MaterialMax); } catch (Exception) { } }
    }

    [HarmonyPatch(typeof(ItemDrop), "Awake")]
    [HarmonyAfter("blacks7ar.MagicRevamp")]
    internal static class ScrollStack_ItemDropAwake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ItemDrop __instance)
        {
            try { ScrollStack.Apply(__instance?.m_itemData?.m_shared); }
            catch (Exception e) { FirstN.Log("scroll_stack_err", 3, "[Everheim/スクロール] 重ねる数の上書きで落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    internal static class ScrollStack_ObjectDBAwake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { ScrollStack.PatchItemStacks(Plugin.HarmonyInstance, "ObjectDB"); } catch (Exception) { }
            try { ScrollStack.ApplyAll(__instance); ScrollStack.HookMagicRevamp(); } catch (Exception) { }
        }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.AddItem), new[] { typeof(ItemDrop.ItemData) })]
    internal static class ScrollStack_AddItem
    {
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(ItemDrop.ItemData item) { try { ScrollStack.Apply(item?.m_shared); } catch (Exception) { } }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.CanAddItem), new[] { typeof(ItemDrop.ItemData), typeof(int) })]
    internal static class ScrollStack_CanAddItem
    {
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(ItemDrop.ItemData item) { try { ScrollStack.Apply(item?.m_shared); } catch (Exception) { } }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    internal static class ScrollStack_ObjectDBCopy
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance) { try { ScrollStack.ApplyAll(__instance); } catch (Exception) { } }
    }
}
