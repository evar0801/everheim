using System;
using System.Collections.Generic;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 巻物のレシピを「1枚」と「20枚」の2つにする（2026-11-30 作者
    /// 「1枚でいいよ。ただし、1枚のやつを正しく作りこめたやつだけ、単純に五倍の量作れるのも残して」
    /// 「20枚一気に作るのを残しておけば、shiftキー押しているときの5倍で材料さえあれば習得できるまでの枚数を一気に作れるでしょ？」）。
    ///
    /// 元のレシピ（MagicRevamp 1.5.1・段B）は 20枚が50品・10枚が10品（II と IV）・5枚が30品（召喚）。
    ///   ・元が20枚: そのまま20枚のレシピとして残し、1枚のレシピを足す。
    ///   ・元が10枚・5枚: 元を一覧から隠し、材料を同じ割合で増やした20枚のレシピと、1枚のレシピを足す（×5 で 100枚になるように）。
    /// 1枚の材料は、20枚の材料の20分の1を切り上げ。
    /// 元のレシピの材料は書き換えない（MagicRevamp は設定が変わると書き戻す）。元を読んで、足したレシピの側を5秒ごとに合わせる。
    /// </summary>
    internal static class ScrollRecipes
    {
        private sealed class Pair { public Recipe One, Batch; public bool Hidden; }
        private static readonly Dictionary<Recipe, Pair> Pairs = new Dictionary<Recipe, Pair>();
        private static readonly HashSet<Recipe> Added = new HashSet<Recipe>();
        private static int _lastOne = -1, _lastBatch = -1;

        /// <summary>直近の見直しで、1枚と20枚が並んでいる巻物のレシピの数（確かめる用）。</summary>
        internal static int Ones, Batches;

        internal static bool IsAdded(Recipe r) => r != null && Added.Contains(r);

        /// <summary>この品の1枚のレシピ（無ければ null）。</summary>
        internal static Recipe OneOf(string prefab)
        {
            foreach (KeyValuePair<Recipe, Pair> kv in Pairs)
                if (kv.Key != null && kv.Key.m_item != null && kv.Value.One != null && kv.Value.One.m_enabled && kv.Key.m_item.name == prefab) return kv.Value.One;
            return null;
        }

        /// <summary>on＝巻物が減る決まり（1枚と20枚を並べる）。blocked＝入手の変更でレシピを外してある品。</summary>
        internal static void Apply(ObjectDB db, bool on, HashSet<string> blocked)
        {
            if (db == null || db.m_recipes == null) return;
            var present = new HashSet<Recipe>();
            var origs = new List<Recipe>();
            foreach (Recipe r in db.m_recipes)
            {
                if (r == null) continue;
                present.Add(r);
                if (r.m_item != null && r.m_item.m_itemData != null && !Added.Contains(r) && MagicSpells.IsScrollShared(r.m_item.m_itemData.m_shared)) origs.Add(r);
            }
            int ones = 0, batches = 0;
            foreach (Recipe r in origs)
            {
                if (!Pairs.TryGetValue(r, out Pair pair)) Pairs[r] = pair = new Pair();
                bool off = blocked.Contains(r.m_item.name);
                bool clone = on && ScrollRecipeRule.NeedsBatchClone(r.m_amount);
                if (clone && r.m_enabled) { pair.Hidden = true; r.m_enabled = false; }
                else if (!clone && pair.Hidden) { pair.Hidden = false; r.m_enabled = !off; }
                bool enabled = on && !off && (r.m_enabled || pair.Hidden);
                // 一覧の並び: 20枚 → 1枚
                if (clone) Sync(db, present, r, ref pair.Batch, true, enabled);
                else if (pair.Batch != null) pair.Batch.m_enabled = false;
                if (on) Sync(db, present, r, ref pair.One, false, enabled);
                else if (pair.One != null) pair.One.m_enabled = false;
                if (enabled) { ones++; batches++; }
            }
            Ones = ones; Batches = batches;
            if (ones != _lastOne || batches != _lastBatch)
            {
                _lastOne = ones; _lastBatch = batches;
                Plugin.Log.LogInfo($"{MagicConfig.Tag} SCROLLRECIPES 巻物のレシピ: 1枚 {ones} 件・{ScrollRecipeRule.Batch}枚 {batches} 件（元のレシピ {origs.Count} 件）");
            }
        }

        private static void Sync(ObjectDB db, HashSet<Recipe> present, Recipe from, ref Recipe to, bool batch, bool enabled)
        {
            if (to == null)
            {
                to = ScriptableObject.CreateInstance<Recipe>();
                to.name = from.name + (batch ? "_EvX20" : "_EvOne");
                Added.Add(to);
            }
            to.m_item = from.m_item;
            to.m_amount = batch ? ScrollRecipeRule.Batch : 1;
            to.m_enabled = enabled;
            to.m_qualityResultAmountMultiplier = from.m_qualityResultAmountMultiplier;
            to.m_listSortWeight = from.m_listSortWeight;
            to.m_noCraftOnlyUpgrade = from.m_noCraftOnlyUpgrade;
            to.m_craftingStation = from.m_craftingStation;
            to.m_repairStation = from.m_repairStation;
            to.m_minStationLevel = from.m_minStationLevel;
            to.m_requireOnlyOneIngredient = from.m_requireOnlyOneIngredient;
            Piece.Requirement[] want = Scale(from.m_resources, from.m_amount, batch);
            if (!Same(to.m_resources, want)) to.m_resources = want;
            if (!present.Contains(to)) { db.m_recipes.Add(to); present.Add(to); }
        }

        internal static Piece.Requirement[] Scale(Piece.Requirement[] src, int origAmount, bool batch)
        {
            var list = new List<Piece.Requirement>();
            foreach (Piece.Requirement q in src ?? new Piece.Requirement[0])
            {
                if (q == null) continue;
                list.Add(new Piece.Requirement
                {
                    m_resItem = q.m_resItem,
                    m_amount = batch ? ScrollRecipeRule.BatchCost(q.m_amount, origAmount) : ScrollRecipeRule.OneCost(q.m_amount, origAmount),
                    m_extraAmountOnlyOneIngredient = q.m_extraAmountOnlyOneIngredient,
                    m_amountPerLevel = q.m_amountPerLevel,
                    m_upgraderResource = q.m_upgraderResource,
                    m_recover = q.m_recover,
                });
            }
            return list.ToArray();
        }

        private static bool Same(Piece.Requirement[] a, Piece.Requirement[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] == null || a[i].m_resItem != b[i].m_resItem || a[i].m_amount != b[i].m_amount || a[i].m_amountPerLevel != b[i].m_amountPerLevel) return false;
            return true;
        }
    }
}
