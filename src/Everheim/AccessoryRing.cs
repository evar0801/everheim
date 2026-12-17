using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// Everheim 専用のアクセサリー: 矢除けの指輪（節 `119_AccessoryRing`・2026-11-18 作者）。
    ///   ・便利枠の指輪（作者の選択）。バニラの便利枠1＋ExtraSlots の追加4に入る。
    ///   ・見た目は EpicLoot の指輪（アンドヴァラノウト）を写す（作者「epiclootの指輪のテクスチャを利用しよう」）。
    ///     写すのは見た目と形だけ。宝探しの装備効果・EpicLoot が prefab に焼いた魔法の品は持ってこない。
    ///   ・メインステータス＝発射物耐性（ProjectileResist.cs）。名前はメインステータスに沿わせる
    ///     （作者「いずれ…イラストのアイテム使用したいから、メインステータスの効果に沿った名前にしたい」）。
    ///   ・サブステータス＝EpicLoot の魔法の効果（便利枠に付く22種＋発射物耐性）。作った指輪はエンチャント台で、
    ///     チェストから出た指輪は最初から付いている（patches/Everheim/Everheim_LootTables_ProjectileRing.json）。
    ///
    /// 登録の仕方（Jotunn に頼らない＝[V-002]）:
    ///   ・型（テンプレート）は1回だけ作り、DontDestroyOnLoad の非アクティブな入れ物の下に置く（Awake を走らせない）。
    ///   ・ObjectDB（メニューの CopyOtherDB とゲームの Awake）と ZNetScene.Awake のたびに、名前表・ハッシュ表・レシピへ足す。
    ///     同名が既にあれば足さない（m_itemByHash は同名で例外＝BossFights.RegisterInObjectDB の注記）。
    ///   ・写す元は ObjectDB の Andvaranaut → EpicLoot の資材の束の Andvaranaut → バニラの叉骨（Wishbone）の順。
    /// </summary>
    internal static class AccessoryRingConfig
    {
        public const string Section = "119_AccessoryRing";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Recipe;
        public static ConfigEntry<string> UpgradeResource;
        public static ConfigEntry<int> MaxQuality;

        internal static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "矢除けの指輪を足す。🔴 false にすると持っている指輪が読めなくなって消えるので、一度遊んだワールドでは切らない。");
            Recipe = config.Bind(Section, "Recipe", "Bronze:3,TrollHide:2",
                "作るときの素材（'prefab名:個数' をカンマ区切り）。作業台は鍛冶場。比べる相手: 青銅の剣は 青銅8・木2。");
            UpgradeResource = config.Bind(Section, "UpgradeResource", "Iron:2",
                "強化1段ごとに増える素材（'prefab名:段ごとの個数'）。強化2＝×1・強化3＝×2・強化4＝×3。鍛冶場の段も強化ごとに1上がる。");
            MaxQuality = config.Bind(Section, "MaxQuality", 4, "強化の上限。");
        }

        public static bool IsOn() => Enabled != null && Enabled.Value;
    }

    internal static class AccessoryRing
    {
        internal const string Tag = "[Everheim/矢除けの指輪]";
        internal const string PrefabName = "EvRingProjectileWard";
        internal const string NameToken = "$everheim_item_ring_projward";
        internal const string DescToken = "$everheim_item_ring_projward_desc";

        private static GameObject _holder;
        private static GameObject _template;
        private static string _source = "-";
        private static readonly MethodInfo AddWordMethod = AccessTools.Method(typeof(Localization), "AddWord");
        private static readonly AccessTools.FieldRef<ObjectDB, Dictionary<int, GameObject>> ItemByHash =
            AccessTools.FieldRefAccess<ObjectDB, Dictionary<int, GameObject>>("m_itemByHash");
        private static readonly AccessTools.FieldRef<ZNetScene, Dictionary<int, GameObject>> NamedPrefabs =
            AccessTools.FieldRefAccess<ZNetScene, Dictionary<int, GameObject>>("m_namedPrefabs");

        internal static GameObject Template => _template;

        /// <summary>写す元を探す。見つからなければ null。</summary>
        private static GameObject FindSource(ObjectDB db)
        {
            GameObject g = db != null ? db.GetItemPrefab("Andvaranaut") : null;
            if (g != null) { _source = "ObjectDB:Andvaranaut"; return g; }
            try
            {
                BepInEx.PluginInfo info;
                if (Chainloader.PluginInfos.TryGetValue(GuaranteedEnchant.EpicLootGuid, out info) && info != null && info.Instance != null)
                {
                    Type assets = info.Instance.GetType().Assembly.GetType("EpicLoot.EpicAssets", false);
                    FieldInfo f = assets != null ? assets.GetField("AssetBundle", BindingFlags.Public | BindingFlags.Static) : null;
                    AssetBundle bundle = f != null ? f.GetValue(null) as AssetBundle : null;
                    g = bundle != null ? bundle.LoadAsset<GameObject>("Andvaranaut") : null;
                    if (g != null) { _source = "EpicAssets:Andvaranaut"; return g; }
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag} EpicLoot の資材を引けなかった: {e.Message}"); }
            g = db != null ? db.GetItemPrefab("Wishbone") : null;
            if (g != null) { _source = "ObjectDB:Wishbone"; return g; }
            return null;
        }

        /// <summary>型を1回だけ作る。作れなければ false（次の機会にもう一度試す）。</summary>
        private static bool EnsureTemplate(ObjectDB db)
        {
            if (_template != null) return true;
            GameObject src = FindSource(db);
            if (src == null || src.GetComponent<ItemDrop>() == null) return false;

            if (_holder == null)
            {
                _holder = new GameObject("Everheim_AccessoryHolder");
                _holder.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(_holder);
            }
            GameObject go = UnityEngine.Object.Instantiate(src, _holder.transform, false);
            go.name = PrefabName;
            ItemDrop drop = go.GetComponent<ItemDrop>();
            ItemDrop.ItemData.SharedData s = drop.m_itemData.m_shared;
            s.m_name = NameToken;
            s.m_description = DescToken;
            s.m_itemType = ItemDrop.ItemData.ItemType.Utility;
            s.m_maxQuality = Mathf.Max(1, AccessoryRingConfig.MaxQuality != null ? AccessoryRingConfig.MaxQuality.Value : 4);
            s.m_equipStatusEffect = null;   // 宝探し（Andvaranaut）・埋まった物探し（叉骨）は持ってこない
            s.m_setStatusEffect = null;
            s.m_setName = "";
            s.m_setSize = 0;
            s.m_useDurability = false;
            s.m_weight = 0.1f;
            s.m_value = 0;
            s.m_teleportable = true;
            s.m_maxStackSize = 1;
            drop.m_itemData.m_quality = 1;
            drop.m_itemData.m_dropPrefab = go;
            if (drop.m_itemData.m_customData != null) drop.m_itemData.m_customData.Clear();
            _template = go;
            Plugin.Log.LogInfo($"{Tag} 型を作った source={_source} type={s.m_itemType} maxQuality={s.m_maxQuality}");
            return true;
        }

        internal static void RegisterObjectDB(ObjectDB db, string when)
        {
            if (!AccessoryRingConfig.IsOn() || db == null || db.m_items == null || db.m_items.Count == 0) return;
            if (!EnsureTemplate(db)) { FirstN.Log("ring_nosrc", 3, $"{Tag} 写す元がまだ無い（{when}）。次の機会に作る。"); return; }

            bool listed = false;
            foreach (GameObject g in db.m_items)
                if (g != null && g.name == PrefabName) { listed = true; break; }
            if (!listed) db.m_items.Add(_template);
            Dictionary<int, GameObject> byHash = ItemByHash(db);
            int hash = PrefabName.GetStableHashCode();
            if (byHash != null && !byHash.ContainsKey(hash)) byHash[hash] = _template;

            bool recipe = AddRecipe(db);
            if (ZNetScene.instance != null) RegisterZNetScene(ZNetScene.instance);
            Plugin.Log.LogInfo($"{Tag} ObjectDB に登録（{when}）items={(listed ? "既に有" : "足した")} recipe={(recipe ? "有" : "無")}");
        }

        internal static void RegisterZNetScene(ZNetScene scene)
        {
            if (!AccessoryRingConfig.IsOn() || scene == null || _template == null) return;
            if (scene.m_prefabs != null && !scene.m_prefabs.Contains(_template)) scene.m_prefabs.Add(_template);
            Dictionary<int, GameObject> named = NamedPrefabs(scene);
            int hash = PrefabName.GetStableHashCode();
            if (named != null && !named.ContainsKey(hash)) named[hash] = _template;
        }

        /// <summary>'名前:数,名前:数' を (名前,数) の並びに。</summary>
        internal static List<KeyValuePair<string, int>> ParsePairs(string s)
        {
            var list = new List<KeyValuePair<string, int>>();
            if (string.IsNullOrEmpty(s)) return list;
            foreach (string part in s.Split(','))
            {
                int at = part.IndexOf(':');
                if (at <= 0) continue;
                int n;
                if (int.TryParse(part.Substring(at + 1).Trim(), out n) && n > 0)
                    list.Add(new KeyValuePair<string, int>(part.Substring(0, at).Trim(), n));
            }
            return list;
        }

        private static bool AddRecipe(ObjectDB db)
        {
            if (db.m_recipes == null) return false;
            foreach (Recipe r in db.m_recipes)
                if (r != null && r.m_item != null && r.m_item.gameObject.name == PrefabName) return true;

            // 鍛冶場は既存のレシピ（青銅の剣）から借りる（ZNetScene が無いメニューでも引ける）
            CraftingStation forge = null;
            foreach (Recipe r in db.m_recipes)
                if (r != null && r.m_item != null && r.m_item.gameObject.name == "SwordBronze" && r.m_craftingStation != null)
                { forge = r.m_craftingStation; break; }
            if (forge == null) { FirstN.Log("ring_noforge", 3, $"{Tag} 鍛冶場が引けない（レシピは足さない）。"); return false; }

            var reqs = new List<Piece.Requirement>();
            var seen = new Dictionary<string, Piece.Requirement>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in ParsePairs(AccessoryRingConfig.Recipe.Value))
            {
                GameObject m = db.GetItemPrefab(kv.Key);
                ItemDrop md = m != null ? m.GetComponent<ItemDrop>() : null;
                if (md == null) { Plugin.Log.LogWarning($"{Tag} 素材 {kv.Key} が無い。"); continue; }
                var q = new Piece.Requirement { m_resItem = md, m_amount = kv.Value, m_amountPerLevel = 0, m_recover = true };
                reqs.Add(q); seen[kv.Key] = q;
            }
            foreach (var kv in ParsePairs(AccessoryRingConfig.UpgradeResource.Value))
            {
                Piece.Requirement have;
                if (seen.TryGetValue(kv.Key, out have)) { have.m_amountPerLevel = kv.Value; continue; }
                GameObject m = db.GetItemPrefab(kv.Key);
                ItemDrop md = m != null ? m.GetComponent<ItemDrop>() : null;
                if (md == null) { Plugin.Log.LogWarning($"{Tag} 強化の素材 {kv.Key} が無い。"); continue; }
                reqs.Add(new Piece.Requirement { m_resItem = md, m_amount = 0, m_amountPerLevel = kv.Value, m_recover = true });
            }
            if (reqs.Count == 0) return false;

            Recipe recipe = ScriptableObject.CreateInstance<Recipe>();
            recipe.name = "Recipe_" + PrefabName;
            recipe.m_item = _template.GetComponent<ItemDrop>();
            recipe.m_amount = 1;
            recipe.m_enabled = true;
            recipe.m_craftingStation = forge;
            recipe.m_repairStation = forge;
            recipe.m_minStationLevel = 1;
            recipe.m_resources = reqs.ToArray();
            db.m_recipes.Add(recipe);
            return true;
        }

        internal static void AddWords(Localization loc, string language)
        {
            if (loc == null || AddWordMethod == null) return;
            bool ja = language == "Japanese";
            AddWordMethod.Invoke(loc, new object[] { NameToken.Substring(1), ja ? "矢除けの指輪" : "Ring of Arrow Warding" });
            AddWordMethod.Invoke(loc, new object[] { DescToken.Substring(1), ja
                ? "飛んでくる矢や弾を逸らすという指輪。"
                : "A ring said to turn aside arrows and missiles." });
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class AccessoryRing_ObjectDB_Awake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { AccessoryRing.RegisterObjectDB(__instance, "Awake"); }
            catch (Exception e) { Plugin.Log.LogWarning($"{AccessoryRing.Tag} 登録で落ちた（Awake）: {e}"); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), nameof(ObjectDB.CopyOtherDB))]
    public static class AccessoryRing_ObjectDB_CopyOtherDB
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { AccessoryRing.RegisterObjectDB(__instance, "CopyOtherDB"); }
            catch (Exception e) { Plugin.Log.LogWarning($"{AccessoryRing.Tag} 登録で落ちた（CopyOtherDB）: {e}"); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class AccessoryRing_ZNetScene_Awake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ZNetScene __instance)
        {
            try
            {
                if (AccessoryRing.Template == null && ObjectDB.instance != null) AccessoryRing.RegisterObjectDB(ObjectDB.instance, "ZNetScene.Awake");
                AccessoryRing.RegisterZNetScene(__instance);
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{AccessoryRing.Tag} 登録で落ちた（ZNetScene）: {e}"); }
        }
    }
}
