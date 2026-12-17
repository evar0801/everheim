using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using Regions = VNEI.Logic.Compatibility.ProgressRegions;

namespace Everheim
{
    /// <summary>
    /// 271_RecipeReveal — その地域の素材を1つ手に入れたら、その地域のレシピを作業台に出す（2026-11-18）。
    ///
    /// 作者の言葉:「例えば、鹿の皮を入手したら、その時点で鹿人装備の他の素材を見れるようにしてほしいということ。
    ///   たしか、鹿人装備は前ティアの装備を要求したよね？そういう情報が知れたらもっと楽しめるじゃん？」
    ///
    /// バニラ（Player.UpdateKnownRecipesList・HaveRequirementItems の discover）は「材料を全部知った」レシピだけを覚える。
    /// ここでは、その後に次の決まりで足す（Player.UpdateKnownRecipesList の後置き・自分のプレイヤーだけ）:
    ///   ・レシピの地域＝材料のうち一番先の地域（地域の計算は VNEI のフォークの ProgressRegions.cs をそのまま使う。
    ///     種は tools/gen_gear_table.py の TIERS の写し）。地域の分からない材料は数えない。
    ///   ・そのレシピの地域の材料を1つでも知っていれば、レシピを覚える（作業台の段はバニラどおり、知っていること）。
    ///     例: 鹿の皮（草原）を拾うと、鹿の皮を使う草原のレシピ（前の段の装備を材料にするものも）が作業台に出る。
    ///     青銅の装備（黒い森）は鹿の皮では出ず、青銅などの黒い森の材料を知ったときに出る。
    ///   ・作れるかはバニラのまま（足りない材料は赤で出る）。覚えたレシピはバニラと同じく保存に残る（切っても消えない）。
    ///   ・この機能を初めて入れたときに一度に覚える分は知らせを出さない。その後は、バニラと同じ「新しいレシピ」の知らせが出る。
    /// </summary>
    internal static class RecipeRevealConfig
    {
        public const string Section = "271_RecipeReveal";
        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true,
                "その地域の素材を1つ手に入れたら、その地域でその素材を使うレシピを作業台に出す（材料を全部知る前に）。覚えたレシピは保存に残る。");
        }
    }

    internal static class RecipeReveal
    {
        private const string Tag = "[Everheim/レシピ]";

        private static readonly AccessTools.FieldRef<Player, HashSet<string>> KnownMaterial =
            AccessTools.FieldRefAccess<Player, HashSet<string>>("m_knownMaterial");
        private static readonly AccessTools.FieldRef<Player, HashSet<string>> KnownRecipes =
            AccessTools.FieldRefAccess<Player, HashSet<string>>("m_knownRecipes");
        private static readonly Func<Player, string, int, bool> KnowStationLevel =
            AccessTools.MethodDelegate<Func<Player, string, int, bool>>(AccessTools.Method(typeof(Player), "KnowStationLevel"));
        private static readonly Action<Player, Recipe> AddKnownRecipe =
            AccessTools.MethodDelegate<Action<Player, Recipe>>(AccessTools.Method(typeof(Player), "AddKnownRecipe"));

        /// <summary>レシピごとの「鍵の材料」（そのレシピの地域の材料の、表示名のトークン）。</summary>
        private static readonly Dictionary<Recipe, List<string>> _keys = new Dictionary<Recipe, List<string>>();
        private static int _builtFor = -1;
        private static bool _quiet = true;
        private static bool _busy;

        private static void Build()
        {
            ObjectDB db = ObjectDB.instance;
            if (db == null || db.m_recipes == null || db.m_recipes.Count == _builtFor) return;
            _keys.Clear();
            var list = new List<Regions.Recipe>();
            var names = new List<string>();
            foreach (GameObject go in db.m_items) if (go != null) names.Add(go.name);
            foreach (Recipe r in db.m_recipes)
            {
                if (r == null || r.m_item == null || r.m_resources == null) continue;
                var x = new Regions.Recipe();
                x.Outputs.Add(r.m_item.gameObject.name);
                foreach (Piece.Requirement q in r.m_resources)
                    if (q != null && q.m_resItem != null && q.m_amount > 0) x.Inputs.Add(q.m_resItem.gameObject.name);
                list.Add(x);
            }
            Dictionary<string, int> region = Regions.Compute(list, names, n => false, null);
            int n = 0;
            foreach (Recipe r in db.m_recipes)
            {
                if (r == null || r.m_item == null || r.m_resources == null) continue;
                int top = Regions.Unknown;
                foreach (Piece.Requirement q in r.m_resources)
                    if (q != null && q.m_resItem != null && q.m_amount > 0 && region.TryGetValue(q.m_resItem.gameObject.name, out int g) && g > top) top = g;
                if (top == Regions.Unknown) continue;
                var keys = new List<string>();
                foreach (Piece.Requirement q in r.m_resources)
                    if (q != null && q.m_resItem != null && q.m_amount > 0 && region.TryGetValue(q.m_resItem.gameObject.name, out int g) && g == top)
                        keys.Add(q.m_resItem.m_itemData.m_shared.m_name);
                if (keys.Count > 0) { _keys[r] = keys; n++; }
            }
            _builtFor = db.m_recipes.Count;
            Plugin.Log.LogInfo($"{Tag} レシピ {db.m_recipes.Count} 件のうち、地域の分かる {n} 件に鍵の材料を決めた");
        }

        internal static void After(Player p)
        {
            if (_busy || p == null || p != Player.m_localPlayer || !RecipeRevealConfig.Enabled.Value || Game.instance == null) return;
            _busy = true;
            try
            {
                Build();
                HashSet<string> mats = KnownMaterial(p);
                HashSet<string> known = KnownRecipes(p);
                int added = 0;
                foreach (KeyValuePair<Recipe, List<string>> kv in _keys)
                {
                    Recipe r = kv.Key;
                    if (r == null || !r.m_enabled || r.m_item == null) continue;
                    string name = r.m_item.m_itemData.m_shared.m_name;
                    if (known.Contains(name)) continue;
                    if (r.m_craftingStation != null && !KnowStationLevel(p, r.m_craftingStation.m_name, r.m_minStationLevel)) continue;
                    string dlc = r.m_item.m_itemData.m_shared.m_dlc;
                    if (!string.IsNullOrEmpty(dlc) && !DLCMan.instance.IsDLCInstalled(dlc)) continue;
                    bool hit = false;
                    foreach (string k in kv.Value) if (mats.Contains(k)) { hit = true; break; }
                    if (!hit) continue;
                    if (_quiet) known.Add(name); else AddKnownRecipe(p, r);
                    added++;
                }
                if (added > 0) Plugin.Log.LogInfo($"{Tag} 素材から先に覚えたレシピ {added} 件{(_quiet ? "（初回・知らせなし）" : "")}");
                _quiet = false;
            }
            finally { _busy = false; }
        }

        internal static void ResetForSpawn() => _quiet = true;
    }

    [HarmonyPatch(typeof(Player), "UpdateKnownRecipesList")]
    internal static class RecipeRevealPatch
    {
        private static void Postfix(Player __instance)
        {
            try { RecipeReveal.After(__instance); }
            catch (Exception e) { FirstN.Log("recipe_reveal", 3, "[Everheim/レシピ] 先に覚える処理で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Player), "OnSpawned")]
    internal static class RecipeRevealSpawnPatch
    {
        private static void Prefix(Player __instance)
        {
            if (__instance == Player.m_localPlayer || Player.m_localPlayer == null) RecipeReveal.ResetForSpawn();
        }
    }
}
