using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 353_DragonEggStock — ドラゴンの卵を重ねられるようにして、箱にため込めるようにする（2026-12-05）。
    /// 友人「ドラゴンの卵がストックできない」（作者は友人の案を「推奨の順に全部直す」を選んだ・キュー fb1205 の J-6）
    ///
    /// 原因（段B・本番プロファイルの ItemStacksItemWeights の一覧 `Items stacks and weights.txt` の DragonEgg の行＝重ねる数 1・重さ 200）:
    ///   卵の重ねる数はバニラのまま 1 で、箱の1マスに1つしか入らない。352_StackAll は「重ねる数 2〜998 の品だけ上げる」
    ///   （1 の品＝重ねられない物は触らない）ので、卵は上がらなかった。卵を5つ使うレシピ（Southsil の鎧など）がある。
    ///   バニラの Container・Inventory に、品の種類で箱へ入れるのを止める処理は無い（止めていたのは重ねる数だけ）。
    /// 直し: 卵の重ねる数を、352_StackAll が入っていればその値（既定 9999。卵を 2 以上にすると StackAll が次の見直しで
    ///   どのみちその値へ上げるので、初めからそろえる）、StackAll が切ってあれば 20 にする。重さ 200 と、転送できない（m_teleportable = false）はそのまま残す。
    ///   かける場所は ScrollStack と同じ（ObjectDB の読み込み・品が生まれたとき・持ち物へ入れる前）。ItemStacksItemWeights が
    ///   一覧に無い品を元へ戻す PatchShared の後にも、ScrollStack の後置き（Apply）を経て持ち物へ入れる前にかけ直す。
    /// </summary>
    internal static class DragonEggStock
    {
        internal const string Section = "353_DragonEggStock";
        internal const string EggName = "$item_dragonegg";
        internal const int DefaultMax = 20;

        private static ConfigEntry<bool> _enabled;
        private static bool _bound;

        private static void Ensure()
        {
            if (_bound || Plugin.Cfg == null) return;
            _bound = true;
            try
            {
                _enabled = Plugin.Cfg.Bind(Section, "Enabled", true,
                    "true にすると、ドラゴンの卵を重ねられるようにする（箱にため込める）。重さと、転送できないのはそのまま。");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim/卵] 設定を結べなかった: " + e.Message); }
        }

        /// <summary>
        /// 判断（ロジックテスト tools/offline_check/PatchAll/Checks/DragonEggStockCheck.cs）: 品の名前と今の重ねる数から、上げる値を返す。上げないなら 0。
        /// 卵だけ・今より大きくするときだけ（ほかの mod がもっと大きくしていたら下げない）。
        /// </summary>
        internal static int WantOf(string name, int current, int max, bool on)
        {
            if (!on || name != EggName || max <= 1) return 0;
            return current < max ? max : 0;
        }

        /// <summary>上げる値: 352_StackAll が入っていればその値、切ってあれば 20。</summary>
        internal static int Target => StackAll.On ? StackAllConfig.Max.Value : DefaultMax;

        internal static void Apply(ItemDrop.ItemData.SharedData s)
        {
            if (s == null) return;
            Ensure();
            bool on = _enabled == null || _enabled.Value;
            int max = Target;
            int w = WantOf(s.m_name, s.m_maxStackSize, max, on);
            if (w > 0) s.m_maxStackSize = w;
        }

        internal static int ApplyAll(ObjectDB db)
        {
            if (db?.m_items == null) return 0;
            int n = 0;
            foreach (GameObject go in db.m_items)
            {
                ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                var s = d?.m_itemData?.m_shared;
                if (s == null || s.m_name != EggName) continue;
                int before = s.m_maxStackSize;
                Apply(s);
                if (s.m_maxStackSize != before) n++;
            }
            if (n > 0) FirstN.Log("dragon_egg_stock", 2, $"[Everheim/卵] DRAGONEGG_STACK ドラゴンの卵の重ねる数を {Target} にした（重さと転送の制限はそのまま）");
            return n;
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    internal static class DragonEggStock_ObjectDBAwake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance) { try { DragonEggStock.ApplyAll(__instance); } catch (Exception) { } }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    internal static class DragonEggStock_ObjectDBCopy
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance) { try { DragonEggStock.ApplyAll(__instance); } catch (Exception) { } }
    }

    [HarmonyPatch(typeof(ItemDrop), "Awake")]
    internal static class DragonEggStock_ItemDropAwake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ItemDrop __instance) { try { DragonEggStock.Apply(__instance?.m_itemData?.m_shared); } catch (Exception) { } }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.AddItem), new[] { typeof(ItemDrop.ItemData) })]
    internal static class DragonEggStock_AddItem
    {
        private static void Prefix(ItemDrop.ItemData item) { try { DragonEggStock.Apply(item?.m_shared); } catch (Exception) { } }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.AddItem), new[] { typeof(ItemDrop.ItemData), typeof(Vector2i) })]
    internal static class DragonEggStock_AddItemAt
    {
        private static void Prefix(ItemDrop.ItemData item) { try { DragonEggStock.Apply(item?.m_shared); } catch (Exception) { } }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.CanAddItem), new[] { typeof(ItemDrop.ItemData), typeof(int) })]
    internal static class DragonEggStock_CanAddItem
    {
        private static void Prefix(ItemDrop.ItemData item) { try { DragonEggStock.Apply(item?.m_shared); } catch (Exception) { } }
    }
}
