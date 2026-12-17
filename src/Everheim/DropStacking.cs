using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 敵の落とし物のうち、重ねられる品（コイン・素材など）を、同じ品は1つの山にまとめて出す（2026-11-23 作者）。
    ///
    /// 作者の言葉:「コインなどのかさばるアイテムがバラバラで敵からドロップしないように、一つになって出てくる修正」
    ///             「コインは大量に出すとゲームが固まるので。」
    ///
    /// バニラ `CharacterDrop.DropItems`（1.0・ilspycmd で確認）は、リストの各項目について
    /// **個数の回数だけ `Object.Instantiate` する**（コイン 300 枚なら 300 個の物体と ZDO ができる）。
    /// 地面で寄せる `ItemDrop.AutoStackItems` は、物体が 200 個を超えたときの SlowUpdate（10 秒おき）でしか動かず、
    /// 固まるのはその前の生成の瞬間なので間に合わない。
    ///
    /// ここでは DropItems の前置き（一番最後に走る）で、重ねられる品（`m_maxStackSize` が 2 以上）を
    /// 品ごとに合計し、最大スタック数ずつの山として自分で出す。残り（重ねられない品・魔法の品）は
    /// バニラにそのまま渡す。量は GenerateDropList の後置き（LootControl の倍率・CreatureDrops の追加・
    /// Hunting の倍など）で決まった後の値なので、それらは壊さない。
    /// </summary>
    internal static class DropStackingConfig
    {
        public const string Section = "69_DropStacking";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> MergeOnGround;
        public static ConfigEntry<float> MergeRange;

        public static void Bind(ConfigFile config)
        {
            MergeOnGround = config.Bind(
                Section, "MergeOnGround", true,
                "木・石・鉱石・精錬炉や窯の出来上がりなど、1個ずつ地面に出る品（ItemDrop.OnCreateNew を通る物）を、" +
                "近くにある同じ品の山へその場で足す（2026-11-23 作者「この前の木とコインなどのスタックまとめる仕組みを拡張したい」）。");
            MergeRange = config.Bind(
                Section, "MergeRange", 4f,
                "MergeOnGround で山を探す半径（m）。バニラの地面の寄せ（AutoStackItems）と同じ 4。");
            Enabled = config.Bind(
                Section, "Enabled", true,
                "敵の落とし物のうち重ねられる品を、同じ品ごとに1つの山（最大スタック数を超える分は山を増やす）にまとめて出す。" +
                "コインを大量に落としたときに固まるのを防ぐ。");
        }
    }

    [HarmonyPatch(typeof(CharacterDrop), nameof(CharacterDrop.DropItems))]
    public static class CharacterDrop_DropItems_Stacking
    {
        private const string Tag = "[Everheim] 69_DropStacking:";

        [HarmonyPriority(Priority.Last)]
        private static void Prefix(ref List<KeyValuePair<GameObject, int>> drops, Vector3 centerPos, float dropArea, bool cheated)
        {
            if (DropStackingConfig.Enabled == null || !DropStackingConfig.Enabled.Value || drops == null || drops.Count == 0)
                return;

            // ---- 1) 仕分け（ここでは何も生成しない）
            List<KeyValuePair<GameObject, int>> rest = null;
            List<GameObject> order = null;
            Dictionary<GameObject, int> totals = null;
            try
            {
                foreach (KeyValuePair<GameObject, int> d in drops)
                {
                    if (d.Value > 0 && IsStackable(d.Key))
                    {
                        if (totals == null) { totals = new Dictionary<GameObject, int>(); order = new List<GameObject>(); }
                        int t;
                        if (!totals.TryGetValue(d.Key, out t)) order.Add(d.Key);
                        totals[d.Key] = t + d.Value;
                    }
                    else
                    {
                        if (rest == null) rest = new List<KeyValuePair<GameObject, int>>();
                        rest.Add(d);
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{Tag} 仕分けで例外。バニラのまま出す: {e.Message}");
                return;
            }

            if (totals == null)
                return;

            // 1個ずつ出しても山にしても数が変わらないなら、バニラに任せる。
            int units = 0, piles = 0;
            foreach (GameObject p in order)
            {
                units += totals[p];
                piles += PileCount(p, totals[p]);
            }
            if (piles >= units)
                return;

            // ---- 2) 山を出す。ここから先で例外が出ても、出した分を二重に出さないよう drops は必ず差し替える。
            var detail = new System.Text.StringBuilder();
            try
            {
                foreach (GameObject prefab in order)
                {
                    int remaining = totals[prefab];
                    int max = MaxStack(prefab);
                    int n = 0;
                    while (remaining > 0)
                    {
                        int amount = Mathf.Min(remaining, max);
                        SpawnPile(prefab, amount, centerPos, dropArea, cheated);
                        remaining -= amount;
                        n++;
                    }
                    if (detail.Length > 0) detail.Append(", ");
                    detail.Append(prefab.name).Append(' ').Append(totals[prefab]).Append("→").Append(n);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{Tag} 山を出す途中で例外: {e.Message}");
            }

            drops = rest ?? new List<KeyValuePair<GameObject, int>>();

            string msg = $"{Tag} {units}個を{piles}山にまとめた（{detail}）";
            FirstN.Log("69", 10, msg);
            if (units >= 50) FirstN.Log("69big", 20, msg);
        }

        private static bool IsStackable(GameObject prefab)
        {
            if (prefab == null) return false;
            ItemDrop id = prefab.GetComponent<ItemDrop>();
            if (id == null || id.m_itemData == null || id.m_itemData.m_shared == null) return false;
            if (id.m_itemData.m_shared.m_maxStackSize <= 1) return false;          // 武器・防具・魔法の品は 1
            if (id.m_itemData.m_customData != null && id.m_itemData.m_customData.Count > 0) return false; // 中身つきの品は触らない
            return true;
        }

        private static int MaxStack(GameObject prefab)
        {
            return Mathf.Max(1, prefab.GetComponent<ItemDrop>().m_itemData.m_shared.m_maxStackSize);
        }

        private static int PileCount(GameObject prefab, int total)
        {
            int max = MaxStack(prefab);
            return (total + max - 1) / max;
        }

        /// <summary>バニラ DropItems の1個分と同じ出し方（向き・散らし・世界レベル・cheated・はじき）で、個数だけ山にする。</summary>
        private static void SpawnPile(GameObject prefab, int amount, Vector3 centerPos, float dropArea, bool cheated)
        {
            Quaternion rotation = Quaternion.Euler(0f, UnityEngine.Random.Range(0, 360), 0f);
            Vector3 offset = UnityEngine.Random.insideUnitSphere * dropArea;
            GameObject go = UnityEngine.Object.Instantiate(prefab, centerPos + offset, rotation);

            ItemDrop item = go.GetComponent<ItemDrop>();
            if ((object)item != null)
            {
                item.m_itemData.m_worldLevel = (byte)Game.m_worldLevel;
                item.m_itemData.m_cheated = cheated;
                item.m_itemData.m_stack = amount;   // ZNetView が無効でも数は持たせる（Start の Save で書かれる）
                item.SetStack(amount);              // 持ち主なら ZDO へすぐ書く
            }

            Rigidbody body = go.GetComponent<Rigidbody>();
            if ((bool)body)
            {
                Vector3 push = UnityEngine.Random.insideUnitSphere;
                if (push.y < 0f) push.y = -push.y;
                body.AddForce(push * 5f, ForceMode.VelocityChange);
            }
        }
    }
    /// <summary>
    /// 1個ずつ地面に出る品（木を割った木材・岩の石と鉱石・精錬炉や窯の出来上がり・壊した物の落とし物）を、
    /// 出た瞬間に近くの同じ品の山へ足す（2026-11-23 作者「task5.アイテムスタックするようにしてほしい。この前の木とコインなどのスタックまとめる仕組みを拡張したい。」）。
    /// バニラの TreeLog・DropOnDestroyed・MineRock・MineRock5・Smelter はどれも、出した直後に ItemDrop.OnCreateNew を呼ぶ（1.0 を ilspycmd で確認）。
    /// その後置きで、同じ品（名前・品質・見た目・世界レベル・cheated が同じ・中身の印なし・置物でない）の山が半径内にあり、
    /// その山の持ち主がこの端末で、足しても最大スタック数を超えないなら、山に足して今出た物を消す。
    /// 重ねられない品（最大1＝武器・防具・巻物）は触らない。
    /// </summary>
    [HarmonyPatch(typeof(ItemDrop), nameof(ItemDrop.OnCreateNew), new[] { typeof(ItemDrop), typeof(bool) })]
    public static class ItemDrop_OnCreateNew_Merge
    {
        private static readonly AccessTools.FieldRef<List<ItemDrop>> FInstances = AccessTools.StaticFieldRefAccess<List<ItemDrop>>(AccessTools.Field(typeof(ItemDrop), "s_instances"));
        private static readonly AccessTools.FieldRef<ItemDrop, ZNetView> FView = AccessTools.FieldRefAccess<ItemDrop, ZNetView>("m_nview");
        internal static int Merged;

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ItemDrop item)
        {
            if (DropStackingConfig.MergeOnGround == null || !DropStackingConfig.MergeOnGround.Value || item == null) return;
            try
            {
                ItemDrop.ItemData d = item.m_itemData;
                if (!Mergeable(item)) return;
                ZNetView mine = FView(item);
                if (mine == null || !mine.IsValid() || !mine.IsOwner()) return;
                float r = Mathf.Max(0.5f, DropStackingConfig.MergeRange.Value);
                float r2 = r * r;
                Vector3 pos = item.transform.position;
                List<ItemDrop> all = FInstances();
                ItemDrop best = null;
                float bestD = float.MaxValue;
                for (int i = 0; i < all.Count; i++)
                {
                    ItemDrop o = all[i];
                    if (o == null || o == item || !Mergeable(o)) continue;
                    ItemDrop.ItemData od = o.m_itemData;
                    if (od.m_shared.m_name != d.m_shared.m_name || od.m_quality != d.m_quality || od.m_variant != d.m_variant
                        || od.m_worldLevel != d.m_worldLevel || od.m_cheated != d.m_cheated) continue;
                    if (od.m_stack + d.m_stack > od.m_shared.m_maxStackSize) continue;
                    float dist = (o.transform.position - pos).sqrMagnitude;
                    if (dist > r2 || dist >= bestD) continue;
                    ZNetView ov = FView(o);
                    if (ov == null || !ov.IsValid() || !ov.IsOwner()) continue;
                    best = o; bestD = dist;
                }
                if (best == null) return;
                int add = d.m_stack;
                best.SetStack(best.m_itemData.m_stack + add);
                mine.Destroy();
                Merged++;
                FirstN.Log("69merge", 10, $"[Everheim] 69_DropStacking: 地面の {best.name} に {add} 個を足した（山 {best.m_itemData.m_stack}・この起動で {Merged} 回目）");
            }
            catch (Exception e) { FirstN.Log("69merge_err", 3, "[Everheim] 69_DropStacking: 地面の山へ足せなかった: " + e.Message); }
        }

        private static bool Mergeable(ItemDrop it)
        {
            ItemDrop.ItemData d = it.m_itemData;
            if (d?.m_shared == null || d.m_shared.m_maxStackSize <= 1 || !d.m_shared.m_autoStack) return false;
            if (d.m_customData != null && d.m_customData.Count > 0) return false;
            if (it.IsPiece()) return false;
            return d.m_stack > 0;
        }
    }
}
