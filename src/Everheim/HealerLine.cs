using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 回復の軸（魔術・回復）の空いた段を、Vikings Magic の癒し手の服の写しで埋める（2026-11-27・MagicAxes）。
    ///   作者「学習速度を上げる緑の副系統以外で、各段に空きが生まれることのないようにゲームの数値とartifactの数値を変更していってほしい。」
    ///   黒い森＝薬師・沼＝施療師（写す元は修練士）・平地＝司祭（聖別）・灰の地＝聖者（大司祭）。山の聖別・霧の地の大司祭は元の品のまま。
    ///   prefab 名は EH_Healer_&lt;段&gt;_&lt;部位&gt;（magic-defense の画面がこの頭で魔法の服として拾う）。見た目・絵・説明は元の服のまま。
    ///   セット効果は元の服のセット効果を写した別の実体（中身は MagicAxes.Apply が段の値で書く）。
    ///   レシピ: 同じ段の Vikings Magic のローブと同じ作業台・素材。前の段の服を1つ食う分は MagicAxes の鎖が足す。
    ///   Vikings Magic の「癒し手の服を外した後しばらく着直せない」（HealerArmorEquipCooldown）は元の名前の品だけに掛かり、写しには掛からない。
    /// 登録の仕方は AccessoryRing と同じ（Jotunn に頼らない＝[V-002]）: 型は1回だけ作り、ObjectDB と ZNetScene のたびに足す。
    ///   Vikings Magic（ItemManager）は ObjectDB.Awake／CopyOtherDB の前置き（優先度 700）で品を入れるので、後置きの優先度 High で写す。
    ///   GearTweaks（後置き・Last）が防御とセット効果を当てる前に、品とセット効果が ObjectDB に居るようにする。
    /// </summary>
    internal static class HealerLine
    {
        internal const string Tag = "[Everheim/回復の写し] ";
        internal const string Prefix = "EH_Healer_";

        private static readonly string[] PartKeys = { "Helmet", "Chest", "Legs", "Cape" };
        private static readonly string[] SrcParts = { "helmet", "chest", "legs", "cape" };
        private static readonly string[] RobeParts = { "hat", "chest", "legs", "cape" };
        private static readonly string[] PartJa = { "フード", "ローブ", "ズボン", "マント" };
        private static readonly string[] PartEn = { "Hood", "Robe", "Trousers", "Mantle" };

        /// <summary>段・写す元（RDM_&lt;src&gt;_&lt;部位&gt;）・同じ段のローブ（レシピの元）・名前。</summary>
        internal static readonly (string Band, string Src, string Robe, string Ja, string En)[] Defs =
        {
            ("BlackForest", "bforest_healer", "bforest", "薬師", "Apothecary"),
            ("Swamp", "bforest_healer", "swamp", "施療師", "Mender"),
            ("Plains", "mountain_healer", "plains", "司祭", "Priest"),
            ("Ashlands", "mistlands_healer", "ashlands", "聖者", "Saint"),
        };

        internal static string Name(string band, int part) => Prefix + band + "_" + PartKeys[part];
        internal static string[] Pieces(string band) => new[] { Name(band, 0), Name(band, 1), Name(band, 2), Name(band, 3) };
        private static string Token(string band, int part) => "$everheim_ehh_" + band.ToLowerInvariant() + "_" + PartKeys[part].ToLowerInvariant();
        internal static string SeName(string band) => "SetEffect_EH_Healer_" + band;

        private static GameObject _holder;
        private static readonly Dictionary<string, GameObject> _templates = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private static readonly Dictionary<string, SE_Stats> _ses = new Dictionary<string, SE_Stats>(StringComparer.Ordinal);
        private static readonly MethodInfo AddWordMethod = AccessTools.Method(typeof(Localization), "AddWord");
        private static readonly AccessTools.FieldRef<ObjectDB, Dictionary<int, GameObject>> ItemByHash =
            AccessTools.FieldRefAccess<ObjectDB, Dictionary<int, GameObject>>("m_itemByHash");
        private static readonly AccessTools.FieldRef<ZNetScene, Dictionary<int, GameObject>> NamedPrefabs =
            AccessTools.FieldRefAccess<ZNetScene, Dictionary<int, GameObject>>("m_namedPrefabs");

        internal static int Count => _templates.Count;

        /// <summary>型を作る（足りない分だけ）。戻り値は今ある型の数。</summary>
        private static int EnsureTemplates(ObjectDB db, List<string> missing)
        {
            foreach (var d in Defs)
            {
                SE_Stats se = null;
                for (int i = 0; i < 4; i++)
                {
                    string name = Name(d.Band, i);
                    if (_templates.ContainsKey(name)) { se = se ?? _ses[d.Band]; continue; }
                    GameObject src = db.GetItemPrefab($"RDM_{d.Src}_{SrcParts[i]}");
                    if (src == null || src.GetComponent<ItemDrop>() == null) { missing.Add($"RDM_{d.Src}_{SrcParts[i]}"); continue; }
                    if (se == null && !_ses.TryGetValue(d.Band, out se))
                    {
                        if (!(src.GetComponent<ItemDrop>().m_itemData.m_shared.m_setStatusEffect is SE_Stats srcSe)) { missing.Add($"RDM_{d.Src} のセット効果"); continue; }
                        se = UnityEngine.Object.Instantiate(srcSe);
                        se.name = SeName(d.Band);
                        _ses[d.Band] = se;
                    }
                    if (_holder == null)
                    {
                        _holder = new GameObject("Everheim_HealerLineHolder");
                        _holder.SetActive(false);
                        UnityEngine.Object.DontDestroyOnLoad(_holder);
                    }
                    GameObject go = UnityEngine.Object.Instantiate(src, _holder.transform, false);
                    go.name = name;
                    ItemDrop drop = go.GetComponent<ItemDrop>();
                    ItemDrop.ItemData.SharedData s = drop.m_itemData.m_shared;
                    s.m_name = Token(d.Band, i);
                    s.m_setName = "everheim_healer_" + d.Band;
                    s.m_setSize = 3;
                    s.m_setStatusEffect = se;
                    drop.m_itemData.m_quality = 1;
                    drop.m_itemData.m_dropPrefab = go;
                    if (drop.m_itemData.m_customData != null) drop.m_itemData.m_customData.Clear();
                    _templates[name] = go;
                }
            }
            return _templates.Count;
        }

        internal static void RegisterObjectDB(ObjectDB db, string when)
        {
            if (db == null || db.m_items == null || db.m_items.Count == 0) return;
            var missing = new List<string>();
            int n = EnsureTemplates(db, missing);
            if (n == 0) { FirstN.Log("ehh_nosrc", 3, $"{Tag} 写す元がまだ無い（{when}）: {string.Join(",", missing.ToArray())}"); return; }

            var listed = new HashSet<string>(StringComparer.Ordinal);
            foreach (GameObject g in db.m_items) if (g != null && g.name.StartsWith(Prefix, StringComparison.Ordinal)) listed.Add(g.name);
            Dictionary<int, GameObject> byHash = ItemByHash(db);
            int added = 0;
            foreach (KeyValuePair<string, GameObject> kv in _templates)
            {
                if (!listed.Contains(kv.Key)) { db.m_items.Add(kv.Value); added++; }
                int hash = kv.Key.GetStableHashCode();
                if (byHash != null && !byHash.ContainsKey(hash)) byHash[hash] = kv.Value;
            }
            if (db.m_StatusEffects != null)
                foreach (SE_Stats se in _ses.Values) if (!db.m_StatusEffects.Contains(se)) db.m_StatusEffects.Add(se);

            int recipes = AddRecipes(db, missing);
            if (ZNetScene.instance != null) RegisterZNetScene(ZNetScene.instance);
            Plugin.Log.LogInfo($"{Tag}ObjectDB に登録（{when}）品 {n}（足した {added}）・レシピ {recipes}"
                               + (missing.Count > 0 ? "（見つからない: " + string.Join(",", missing.ToArray()) + "）" : "") + " EHH_REGISTER_OK");
        }

        internal static void RegisterZNetScene(ZNetScene scene)
        {
            if (scene == null || _templates.Count == 0) return;
            Dictionary<int, GameObject> named = NamedPrefabs(scene);
            foreach (KeyValuePair<string, GameObject> kv in _templates)
            {
                if (scene.m_prefabs != null && !scene.m_prefabs.Contains(kv.Value)) scene.m_prefabs.Add(kv.Value);
                int hash = kv.Key.GetStableHashCode();
                if (named != null && !named.ContainsKey(hash)) named[hash] = kv.Value;
            }
        }

        /// <summary>レシピ: 同じ段のローブのレシピから作業台・段・素材を写す（無ければ足さない）。戻り値は今あるレシピの数。</summary>
        private static int AddRecipes(ObjectDB db, List<string> missing)
        {
            if (db.m_recipes == null) return 0;
            var have = new HashSet<string>(StringComparer.Ordinal);
            var byItem = new Dictionary<string, Recipe>(StringComparer.Ordinal);
            foreach (Recipe r in db.m_recipes)
            {
                if (r == null || r.m_item == null) continue;
                string k = r.m_item.gameObject.name;
                if (k.StartsWith(Prefix, StringComparison.Ordinal)) have.Add(k);
                if (!byItem.ContainsKey(k)) byItem[k] = r;
            }
            foreach (var d in Defs)
                for (int i = 0; i < 4; i++)
                {
                    string name = Name(d.Band, i);
                    if (have.Contains(name) || !_templates.TryGetValue(name, out GameObject go)) continue;
                    string robe = $"RDM_{d.Robe}_{RobeParts[i]}";
                    if (!byItem.TryGetValue(robe, out Recipe src)) { missing.Add("recipe:" + robe); continue; }
                    var reqs = new List<Piece.Requirement>();
                    if (src.m_resources != null)
                        foreach (Piece.Requirement q in src.m_resources)
                            if (q?.m_resItem != null)
                                reqs.Add(new Piece.Requirement { m_resItem = q.m_resItem, m_amount = q.m_amount, m_amountPerLevel = q.m_amountPerLevel, m_recover = q.m_recover, m_extraAmountOnlyOneIngredient = q.m_extraAmountOnlyOneIngredient });
                    Recipe recipe = ScriptableObject.CreateInstance<Recipe>();
                    recipe.name = "Recipe_" + name;
                    recipe.m_item = go.GetComponent<ItemDrop>();
                    recipe.m_amount = 1;
                    recipe.m_enabled = true;
                    recipe.m_craftingStation = src.m_craftingStation;
                    recipe.m_repairStation = src.m_repairStation;
                    recipe.m_minStationLevel = src.m_minStationLevel;
                    recipe.m_resources = reqs.ToArray();
                    db.m_recipes.Add(recipe);
                    have.Add(name);
                }
            return have.Count;
        }

        internal static void AddWords(Localization loc, string language)
        {
            if (loc == null || AddWordMethod == null) return;
            bool ja = language == "Japanese";
            foreach (var d in Defs)
                for (int i = 0; i < 4; i++)
                    AddWordMethod.Invoke(loc, new object[] { Token(d.Band, i).Substring(1), ja ? d.Ja + "の" + PartJa[i] : d.En + "'s " + PartEn[i] });
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class HealerLine_ObjectDB_Awake
    {
        [HarmonyPriority(Priority.High)]
        private static void Postfix(ObjectDB __instance)
        {
            try { HealerLine.RegisterObjectDB(__instance, "Awake"); }
            catch (Exception e) { Plugin.Log.LogWarning($"{HealerLine.Tag}登録で落ちた（Awake）: {e}"); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), nameof(ObjectDB.CopyOtherDB))]
    public static class HealerLine_ObjectDB_CopyOtherDB
    {
        [HarmonyPriority(Priority.High)]
        private static void Postfix(ObjectDB __instance)
        {
            try { HealerLine.RegisterObjectDB(__instance, "CopyOtherDB"); }
            catch (Exception e) { Plugin.Log.LogWarning($"{HealerLine.Tag}登録で落ちた（CopyOtherDB）: {e}"); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class HealerLine_ZNetScene_Awake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ZNetScene __instance)
        {
            try
            {
                if (HealerLine.Count == 0 && ObjectDB.instance != null) HealerLine.RegisterObjectDB(ObjectDB.instance, "ZNetScene.Awake");
                HealerLine.RegisterZNetScene(__instance);
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{HealerLine.Tag}登録で落ちた（ZNetScene）: {e}"); }
        }
    }

    [HarmonyPatch(typeof(Localization), nameof(Localization.SetupLanguage))]
    public static class HealerLine_Localization_SetupLanguage
    {
        private static void Postfix(Localization __instance, string language)
        {
            try { HealerLine.AddWords(__instance, language); }
            catch (Exception e) { FirstN.Log("ehh_words", 3, $"{HealerLine.Tag}文言の差し込みで落ちた: {e.Message}"); }
        }
    }
}
