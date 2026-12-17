using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 霧の地の3本に、EpicLoot の魔法の品になったとき決まった効果を必ず付ける（[V-203] #1・[V-209]・直し [V-221]・[V-222] D4）。
    ///   ・境界銀のクレイモア（BWA_Claymore）・境界銀のフィスト（SilverFistsHTD） … 輝き（Glowing）＋霊ダメージ（AddSpiritDamage）
    ///   ・ドラゴンブレイド（BWA_DragonBlade） … 炎ダメージ（AddFireDamage）
    /// 枠が足りないとき（最低レアで枠1つ）は、表の前の方から付ける（境界銀は輝きだけ・[V-203] #13）。
    ///
    /// 逆コンパイルで確かめた土台（🔴 EpicLoot 0.14.13・`backup/el_decomp_0.14.13/`）:
    ///   ・魔法の品の書き込みは全部 <c>MagicItemComponent.SetMagicItem(MagicItem)</c> を通る（`EpicLoot/MagicItemComponent.cs:20`）。
    ///     理由は <c>API.WithChangeReason</c> が private static の <c>API._activeChangeReason</c> に入れる（`EpicLoot/API.cs:766`）。
    ///     理由の一覧は `API.cs:182-202`。エンチャント台 = "Enchant"、ドロップと鑑定 = "LootRoll"、魔法の品を素材にした作成 = "Transfer"。
    ///   ・🔴 [D4-2] 付けるのはこの3つの理由のときだけ。付け直し（Augment）・ルーン（Rune）・焼き入れ（Temper）・ソケット・
    ///     理由なしの書き込み（ソケットの並べ直し `SocketsUI.cs:424`・prefab からの写し `ItemDataExtensions.cs:392`・欠片 `Shards.cs:312`・
    ///     外部 API `API.cs:1146`）・読み込み（`SetMagicItemQuietly`＝`API.SuppressChangeEvents` が立っている）では付けない。
    ///     一度消えた確定の効果は戻さない。cfg の Reasons は3つの中から減らすことしかできない。
    ///   ・🔴 [D4-1] レジェンダリ（`MagicItem.LegendaryID` がある個体）の決まった効果（`LegendaryInfo.GuaranteedMagicEffects`）は
    ///     1つも消さない。確定の効果は「同じ種類が無い・決まった効果と排他でない・抽選の枠が空けられる」ものだけ入れる。
    ///   ・輝きの <c>AllowedItemTypes</c>（防具・装身具だけ）を見るのはランダム抽選（GetAvailableEffects）と Transfer とソケットだけ。
    ///     ここでは効果を直接足すので、輝きを両手武器へ開くパッチは要らない＝他の両手武器に輝きは出ない。
    ///   ・`MagicItemEffectDefinitions.Get` は定義が無くても作り物の定義を返す（`MagicItemEffectDefinitions.cs:56`）。
    ///     効果名の打ち間違いが品に焼き付くので、引くのは <c>TryGet</c> だけ。
    ///   ・`MagicItemEffectDefinition.Type` はプロパティ（`MagicItemEffectDefinition.cs:91`）。フィールドとして引くと準備ごと落ちる。
    ///
    /// 🔴 EpicLoot への参照は全部反射。Everheim は EpicLoot より先に読まれる（GUID の並び。同梱パッチの配置がそれに頼っている・
    ///    Plugin.cs の DataInstaller の注記）ので、PatchAll の時点では EpicLoot の型がまだ無い。ObjectDB.Awake で1回だけ当てる。
    ///    BepInDependency を足すと読み込み順が逆になり、同梱パッチが EpicLoot に読まれる前に間に合わなくなるので足さない。
    /// 🔴 型は EpicLoot のプラグインのアセンブリからだけ引く（`Assembly.GetType`）。`AccessTools.TypeByName` は全アセンブリの
    ///    全型を走査し、読めない mod の `TypeLoadException` をログに増やす（[V-221]・2件 → 10件）。同名の型を持つ別 mod とも取り違える。
    /// </summary>
    internal static class GuaranteedEnchantConfig
    {
        private const string Section = "89_GuaranteedEnchant";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Targets;
        public static ConfigEntry<string> Reasons;
        public static ConfigEntry<bool> SelfCheck;
        public static ConfigEntry<bool> SelfCheckSabotage;

        internal static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "霧の地の3本に決まったエンチャントを必ず付ける。false なら EpicLoot のまま（ランダム）。");
            Targets = config.Bind(Section, "Targets",
                "BWA_Claymore:Glowing,AddSpiritDamage;SilverFistsHTD:Glowing,AddSpiritDamage;BWA_DragonBlade:AddFireDamage",
                "対象と付ける効果。'prefab名:効果,効果' を ';' で区切る。効果は EpicLoot の効果名。" +
                "枠が足りないときは前の方から付ける。EpicLoot に無い効果名は付けず、ログに1行出す。");
            Reasons = config.Bind(Section, "Reasons", "Enchant,LootRoll,Transfer",
                "効果を足す書き込みの理由（EpicLoot の ChangeReason）。Enchant=エンチャント台 LootRoll=ドロップと鑑定 " +
                "Transfer=魔法の品を素材にした作成。この3つから減らすことだけできる。" +
                "付け直し（Augment）・ルーン（Rune）・焼き入れ（Temper）などは書いても無視する（消えた確定の効果は戻さない）。");
            SelfCheck = config.Bind(Section, "SelfCheck", false,
                "検証専用。専用サーバー（複製）でだけ走る。起動時に1回、確定エンチャントの仕組みを自動で確かめ、\n" +
                "`[GuaranteedEnchantCheck] PASS <条件名>: <実測>` の形でログに出す。\n" +
                "🔴 実運用では false のままにする（クライアントでは true でも走らない）。");
            SelfCheckSabotage = config.Bind(Section, "SelfCheckSabotage", false,
                "検証専用。自己検査が走っている間だけ、仕組みの核を1か所わざと壊す（レジェンダリの決まった効果を守らない）。\n" +
                "このとき自己検査に FAIL が出れば、検査が効いていると分かる。SelfCheck = false なら何もしない。");
        }

        public static bool IsOn() => Enabled != null && Enabled.Value;
    }

    internal static class GuaranteedEnchant
    {
        internal const string Tag = "[Everheim/確定エンチャント]";
        internal const string EpicLootGuid = "randyknapp.mods.epicloot";

        /// <summary>[D4-2] 確定の効果を付けてよい理由。これ以外では付けない（cfg でも足せない）。</summary>
        internal static readonly string[] CreationReasons = { "Enchant", "LootRoll", "Transfer" };

        internal enum State { NotTried, NoEpicLoot, Failed, Patched }

        [NoCarry] internal static State Status = State.NotTried;   // 差し替え後は新しい中身がパッチを当て直すので、「当てた」を引き継がない
        internal static string FailReason = "";
        internal static string EpicLootVersion = "?";
        internal static Assembly Asm;
        internal static int MemberCount;
        internal static readonly List<string> Missing = new List<string>();

        /// <summary>prefab 名 → 付ける効果（前が優先）。</summary>
        private static Dictionary<string, List<string>> _byPrefab = new Dictionary<string, List<string>>();
        /// <summary>m_shared.m_name → 付ける効果。m_dropPrefab が空の品のための控え。同じ名前の品が他にあるときは載せない。</summary>
        private static Dictionary<string, List<string>> _bySharedName = new Dictionary<string, List<string>>();
        /// <summary>_bySharedName に載せるかどうかを決め終えた prefab 名。</summary>
        private static HashSet<string> _sharedResolved = new HashSet<string>();
        private static HashSet<string> _reasons = new HashSet<string>();

        // ---- 失敗の知らせ（同じ鍵は1回だけ） ----
        private static readonly HashSet<string> _reported = new HashSet<string>();
        internal static int ReportCount;

        // ---- 自己検査だけが触る印 ----
        /// <summary>true の間、レジェンダリの決まった効果を守らない（わざと壊した核）。</summary>
        internal static bool Sabotage;
        /// <summary>true の間、品ごとの「付けた」のログを出さない（失敗の知らせは出す）。</summary>
        internal static bool Quiet;
        /// <summary>true の間、効果の一覧を消した直後にわざと落とす（途中で落ちても元へ戻ることを確かめる）。</summary>
        internal static bool TestThrowInMutation;

        // ---- ドロップの強さ補正の受け渡し（LootRoller.RollMagicItem の戻り値と、そのときの補正） ----
        internal static object LastRolled;
        internal static float LastPower = 1f;

        // ---- 反射で引く EpicLoot の部品（0.14.13 で確かめた） ----
        internal static Type TMagicItem, TRarity, TDef, TValueDef;
        internal static MethodInfo MSetMagicItem;     // MagicItemComponent.SetMagicItem(MagicItem)
        internal static PropertyInfo PItem;           // CustomItemData.Item（MagicItemComponent の親）
        internal static FieldInfo FReason;            // API._activeChangeReason（private static string）
        internal static FieldInfo FSuppress;          // API.SuppressChangeEvents（internal static bool）
        internal static FieldInfo FEffects;           // MagicItem.Effects
        internal static FieldInfo FRarity;            // MagicItem.Rarity
        internal static FieldInfo FLegendaryID;       // MagicItem.LegendaryID
        internal static FieldInfo FDisplayName;       // MagicItem.DisplayName
        internal static PropertyInfo PEffectType;     // MagicItemEffect.EffectType
        internal static FieldInfo FAllDefinitions;    // MagicItemEffectDefinitions.AllDefinitions
        internal static MethodInfo MTryGet;           // MagicItemEffectDefinitions.TryGet(string, out MagicItemEffectDefinition)
        internal static MethodInfo MGetAvailable;     // MagicItemEffectDefinitions.GetAvailableEffects(item, magicItem, int, bool, bool, bool)
        internal static PropertyInfo PDefType;        // MagicItemEffectDefinition.Type（🔴 プロパティ）
        internal static FieldInfo FWeight;            // MagicItemEffectDefinition.SelectionWeight
        internal static FieldInfo FRequirements;      // MagicItemEffectDefinition.Requirements
        internal static FieldInfo FExclusive;         // MagicItemEffectRequirements.ExclusiveEffectTypes
        internal static MethodInfo MRollEffect;       // LootRoller.RollEffect(def, rarity, ValueDef, float)
        internal static MethodInfo MRollMagicItem;    // LootRoller.RollMagicItem(rarity, item, float, float)
        internal static MethodInfo MGetNameForItem;   // MagicItemNames.GetNameForItem(item, magicItem)
        internal static FieldInfo FLegendaryDict;     // UniqueLegendaryHelper.LegendaryInfo（ID → LegendaryInfo）
        internal static FieldInfo FMythicDict;        // UniqueLegendaryHelper.MythicInfo（ID → LegendaryInfo）
        internal static FieldInfo FGuaranteed;        // LegendaryInfo.GuaranteedMagicEffects
        internal static FieldInfo FGuaranteedType;    // GuaranteedMagicEffect.Type

        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        // ------------------------------------------------------------------
        // 準備（ObjectDB.Awake から。EpicLoot が居れば1回だけ当てる）
        // ------------------------------------------------------------------

        /// <summary>対象表は毎回作り直す（cfg が変わりうる）。準備は成功・失敗のどちらでも1回だけ。</summary>
        internal static void OnObjectDB(ObjectDB db)
        {
            if (!GuaranteedEnchantConfig.IsOn())
                return;
            BuildTargets();
            if (Status != State.NotTried)
                return;
            Prepare();
        }

        private static void Prepare()
        {
            try
            {
                BepInEx.PluginInfo info;
                if (!Chainloader.PluginInfos.TryGetValue(EpicLootGuid, out info) || info == null || info.Instance == null)
                {
                    Status = State.NoEpicLoot;
                    FailReason = "プラグイン " + EpicLootGuid + " が居ない";
                    Plugin.Log.LogInfo($"{Tag} EpicLoot が居ないので何もしない");
                    return;
                }
                Asm = info.Instance.GetType().Assembly;
                EpicLootVersion = info.Metadata != null && info.Metadata.Version != null ? info.Metadata.Version.ToString() : "?";

                if (!Resolve(Asm))
                {
                    Fail("EpicLoot " + EpicLootVersion + " に無い型・メンバー " + Missing.Count + " 件: " + Short(Missing, 8));
                    return;
                }

                // SetMagicItem を最後に当てる（こちらが当たって初めて効く。先の1本だけ当たっても害は無い）。
                var harmony = new Harmony(Plugin.PluginGuid);
                harmony.Patch(MRollMagicItem,
                    postfix: new HarmonyMethod(typeof(GuaranteedEnchant), nameof(RollMagicItemPostfix)));
                harmony.Patch(MSetMagicItem,
                    prefix: new HarmonyMethod(typeof(GuaranteedEnchant), nameof(SetMagicItemPrefix)));
                Status = State.Patched;

                var lines = new List<string>();
                foreach (var kv in _byPrefab)
                    lines.Add(kv.Key + "=" + string.Join("+", kv.Value));
                Plugin.Log.LogInfo($"{Tag} 当てた（EpicLoot {EpicLootVersion}・MagicItemComponent.SetMagicItem と LootRoller.RollMagicItem・" +
                                   $"反射 {MemberCount} 件）: {string.Join(" / ", lines)}（理由: {string.Join(",", _reasons)}）");
                ValidateEffectNames();
            }
            catch (Exception e)
            {
                Fail("当てている途中で落ちた: " + Describe(e));
            }
        }

        /// <summary>準備の失敗は必ずこの1行で出す（[V-221] 指摘10）。状態は Failed に残り、自己検査の「反射」「パッチ」が拾う。</summary>
        private static void Fail(string why)
        {
            Status = State.Failed;
            FailReason = why;
            Plugin.Log.LogWarning($"{Tag} 準備に失敗: {why}。確定エンチャントは効かない");
        }

        private static bool Resolve(Assembly asm)
        {
            Missing.Clear();
            MemberCount = 0;

            Type mic = T(asm, "EpicLoot.MagicItemComponent");
            Type api = T(asm, "EpicLoot.API");
            TMagicItem = T(asm, "EpicLoot.MagicItem");
            Type effect = T(asm, "EpicLoot.MagicItemEffect");
            Type defs = T(asm, "EpicLoot.MagicItemEffectDefinitions");
            TDef = T(asm, "EpicLoot.MagicItemEffectDefinition");
            TValueDef = T(asm, "EpicLoot.MagicItemEffectDefinition+ValueDef");
            Type req = T(asm, "EpicLoot.MagicItemEffectRequirements");
            TRarity = T(asm, "EpicLoot.ItemRarity");
            Type roller = T(asm, "EpicLoot.LootRoller");
            Type names = T(asm, "EpicLoot.MagicItemNames");
            Type legHelper = T(asm, "EpicLoot.LegendarySystem.UniqueLegendaryHelper");
            Type legInfo = T(asm, "EpicLoot.LegendarySystem.LegendaryInfo");
            Type guaranteed = T(asm, "EpicLoot.LegendarySystem.GuaranteedMagicEffect");
            Type item = typeof(ItemDrop.ItemData);

            MSetMagicItem = M(Missing, mic, "SetMagicItem", TMagicItem);
            PItem = P(Missing, mic, "Item");
            FReason = F(Missing, api, "_activeChangeReason");
            FSuppress = F(Missing, api, "SuppressChangeEvents");
            FEffects = F(Missing, TMagicItem, "Effects");
            FRarity = F(Missing, TMagicItem, "Rarity");
            FLegendaryID = F(Missing, TMagicItem, "LegendaryID");
            FDisplayName = F(Missing, TMagicItem, "DisplayName");
            PEffectType = P(Missing, effect, "EffectType");
            FAllDefinitions = F(Missing, defs, "AllDefinitions");
            MTryGet = M(Missing, defs, "TryGet", typeof(string), TDef != null ? TDef.MakeByRefType() : null);
            MGetAvailable = M(Missing, defs, "GetAvailableEffects", item, TMagicItem, typeof(int), typeof(bool), typeof(bool), typeof(bool));
            PDefType = P(Missing, TDef, "Type");
            FWeight = F(Missing, TDef, "SelectionWeight");
            FRequirements = F(Missing, TDef, "Requirements");
            FExclusive = F(Missing, req, "ExclusiveEffectTypes");
            MRollEffect = M(Missing, roller, "RollEffect", TDef, TRarity, TValueDef, typeof(float));
            MRollMagicItem = M(Missing, roller, "RollMagicItem", TRarity, item, typeof(float), typeof(float));
            MGetNameForItem = M(Missing, names, "GetNameForItem", item, TMagicItem);
            FLegendaryDict = F(Missing, legHelper, "LegendaryInfo");
            FMythicDict = F(Missing, legHelper, "MythicInfo");
            FGuaranteed = F(Missing, legInfo, "GuaranteedMagicEffects");
            FGuaranteedType = F(Missing, guaranteed, "Type");

            return Missing.Count == 0;
        }

        // 🔴 型はこのアセンブリの中だけを名前で引く（全型を走査しない）。
        private static Type T(Assembly asm, string fullName)
        {
            MemberCount++;
            Type t = asm.GetType(fullName, false);
            if (t == null)
                Missing.Add(fullName);
            return t;
        }

        internal static FieldInfo F(List<string> missing, Type type, string name)
        {
            MemberCount++;
            for (Type t = type; t != null; t = t.BaseType)
            {
                FieldInfo f = t.GetField(name, All | BindingFlags.DeclaredOnly);
                if (f != null)
                    return f;
            }
            missing.Add((type != null ? type.Name : "?") + "." + name + "（フィールド）");
            return null;
        }

        internal static PropertyInfo P(List<string> missing, Type type, string name)
        {
            MemberCount++;
            for (Type t = type; t != null; t = t.BaseType)
            {
                PropertyInfo p = t.GetProperty(name, All | BindingFlags.DeclaredOnly);
                if (p != null && p.GetGetMethod(true) != null)
                    return p;
            }
            missing.Add((type != null ? type.Name : "?") + "." + name + "（プロパティ）");
            return null;
        }

        internal static MethodInfo M(List<string> missing, Type type, string name, params Type[] args)
        {
            MemberCount++;
            bool ok = type != null;
            foreach (Type a in args)
                if (a == null) ok = false;
            MethodInfo m = ok ? type.GetMethod(name, All, null, args, null) : null;
            if (m == null)
                missing.Add((type != null ? type.Name : "?") + "." + name + "（引数 " + args.Length + " 個のメソッド）");
            return m;
        }

        private static void BuildTargets()
        {
            var byPrefab = new Dictionary<string, List<string>>();
            string targets = GuaranteedEnchantConfig.Targets != null ? GuaranteedEnchantConfig.Targets.Value ?? "" : "";
            foreach (string entry in targets.Split(';'))
            {
                int colon = entry.IndexOf(':');
                if (colon <= 0)
                    continue;
                string prefab = entry.Substring(0, colon).Trim();
                var effects = new List<string>();
                foreach (string e in entry.Substring(colon + 1).Split(','))
                    if (e.Trim().Length > 0 && !effects.Contains(e.Trim()))
                        effects.Add(e.Trim());
                if (prefab.Length == 0 || effects.Count == 0)
                    continue;
                byPrefab[prefab] = effects;
            }
            _byPrefab = byPrefab;
            _bySharedName = new Dictionary<string, List<string>>();
            _sharedResolved = new HashSet<string>();

            // [D4-2] 理由は作成・ドロップ・エンチャント台の3つの中からだけ選べる。
            var reasons = new HashSet<string>();
            string cfg = GuaranteedEnchantConfig.Reasons != null ? GuaranteedEnchantConfig.Reasons.Value ?? "" : "";
            foreach (string r in cfg.Split(','))
            {
                string reason = r.Trim();
                if (reason.Length == 0)
                    continue;
                if (Array.IndexOf(CreationReasons, reason) >= 0)
                    reasons.Add(reason);
                else
                    ReportOnce("reason:" + reason,
                        $"失敗: 理由 {reason} は使えない（[89_GuaranteedEnchant] Reasons。使えるのは {string.Join(",", CreationReasons)} だけ）。無視する");
            }
            _reasons = reasons;
        }

        /// <summary>cfg の効果名が EpicLoot に在るかを、準備のときに1回見る（定義がまだ1件も無いときは見ない）。</summary>
        private static void ValidateEffectNames()
        {
            IDictionary all = FAllDefinitions.GetValue(null) as IDictionary;
            if (all == null || all.Count == 0)
                return;
            foreach (var kv in _byPrefab)
                foreach (string name in kv.Value)
                    if (TryGetDef(name) == null)
                        ReportUnknownEffect(name);
        }

        // ------------------------------------------------------------------
        // 対象の品かどうか
        // ------------------------------------------------------------------

        internal static IEnumerable<KeyValuePair<string, List<string>>> Targets() => _byPrefab;
        internal static bool ReasonIsOn(string reason) => _reasons.Contains(reason);

        internal static List<string> WantedFor(ItemDrop.ItemData item)
        {
            if (item == null)
                return null;
            if (item.m_dropPrefab != null)
            {
                // prefab が分かる品は prefab 名だけで決める（名前が同じ別の品に当てない・[V-221] 指摘13）。
                List<string> byPrefab;
                return _byPrefab.TryGetValue(Utils.GetPrefabName(item.m_dropPrefab), out byPrefab) ? byPrefab : null;
            }
            // prefab が空の品だけ、表示名の鍵（m_shared.m_name）で引く。同じ鍵の品が ObjectDB に2つ以上あるなら引かない。
            if (_sharedResolved.Count < _byPrefab.Count)
                ResolveSharedNames();
            string shared = item.m_shared != null ? item.m_shared.m_name : null;
            List<string> byShared;
            return shared != null && _bySharedName.TryGetValue(shared, out byShared) ? byShared : null;
        }

        private static void ResolveSharedNames()
        {
            ObjectDB db = ObjectDB.instance;
            if (db == null || db.m_items == null)
                return;
            foreach (var kv in _byPrefab)
            {
                if (_sharedResolved.Contains(kv.Key))
                    continue;
                GameObject prefab = db.GetItemPrefab(kv.Key);
                ItemDrop drop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
                string name = drop != null && drop.m_itemData != null && drop.m_itemData.m_shared != null ? drop.m_itemData.m_shared.m_name : null;
                if (string.IsNullOrEmpty(name))
                    continue;   // 他 mod の品がまだ ObjectDB に居ない。次に呼ばれたときに引き直す
                _sharedResolved.Add(kv.Key);
                int same = CountSharedName(db, name);
                if (same == 1)
                    _bySharedName[name] = kv.Value;
                else
                    ReportOnce("shared:" + kv.Key,
                        $"失敗: {kv.Key} と同じ名前の鍵（{name}）の品が {same} 件あるので、prefab が空の品には確定の効果を付けない");
            }
        }

        internal static int CountSharedName(ObjectDB db, string sharedName)
        {
            int n = 0;
            foreach (GameObject go in db.m_items)
            {
                ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                if (d != null && d.m_itemData != null && d.m_itemData.m_shared != null && d.m_itemData.m_shared.m_name == sharedName)
                    n++;
            }
            return n;
        }

        // ------------------------------------------------------------------
        // 入口（Harmony）
        // ------------------------------------------------------------------

        /// <summary>[D4-2] この書き込みで確定の効果を付けるか。理由なし・読み込み中・3つ以外の理由では付けない。</summary>
        internal static bool ShouldApply(string reason, bool suppressed)
        {
            return reason != null && !suppressed && _reasons.Contains(reason);
        }

        /// <summary>LootRoller.RollMagicItem(rarity, baseItem, luckFactor, powerlevelMod) の Postfix。ドロップの強さ補正を、できた品と組で控える。</summary>
        private static void RollMagicItemPostfix(object __result, float __3)
        {
            LastRolled = __result;
            LastPower = float.IsNaN(__3) || __3 <= 0f ? 1f : __3;   // EpicLoot と同じ丸め（LootRoller.cs:1088）
        }

        /// <summary>MagicItemComponent.SetMagicItem(MagicItem magicItem) の Prefix。書き込まれる前に中身を直す。</summary>
        private static void SetMagicItemPrefix(object __instance, object __0)
        {
            if (__0 == null || Status != State.Patched || !GuaranteedEnchantConfig.IsOn())
                return;
            try
            {
                string reason = FReason.GetValue(null) as string;
                if (!ShouldApply(reason, (bool)FSuppress.GetValue(null)))
                    return;
                var item = PItem.GetValue(__instance, null) as ItemDrop.ItemData;
                List<string> wanted = WantedFor(item);
                if (wanted == null)
                    return;
                // 抽選でできたばかりの品なら、そのときの強さ補正を確定の効果にも掛ける（[V-221] 指摘6）。
                float power = ReferenceEquals(__0, LastRolled) ? LastPower : 1f;
                ApplyTo(item, __0, wanted, reason, power);
            }
            catch (Exception e)
            {
                Exception inner = Unwrap(e);
                ReportOnce("apply:" + inner.GetType().FullName,
                    $"失敗: 確定の効果を付けられなかった（品の効果は元のまま。同じ種類の失敗は1回だけ知らせる）: {Describe(e)}");
            }
        }

        // ------------------------------------------------------------------
        // 核（純粋な計算）
        // ------------------------------------------------------------------

        internal sealed class PlanResult
        {
            /// <summary>枠ごとの効果名（元の並びのまま）。</summary>
            public string[] Type;
            /// <summary>元の何番目の効果をそのまま使うか。-1 は新しく引く。</summary>
            public int[] Source;
            /// <summary>確定の効果と排他で外した枠（あとで EpicLoot の抽選で埋め直す）。</summary>
            public bool[] Hole;
            public bool Changed;
            /// <summary>入らなかった確定の効果と、その理由。</summary>
            public readonly List<string> Skipped = new List<string>();
        }

        /// <summary>
        /// どの枠に何を入れるかを決める。並びは変えない（付け直し・焼き入れの印は枠の番号で持たれている）。
        ///   ・同じ種類が既にあれば、その値のまま残す。
        ///   ・守る枠（レジェンダリの決まった効果）と、先に入れた確定の効果とは排他なら入れない（[D4-1]）。
        ///   ・入れる先は、排他の相手 → 後ろの枠 の順。守る枠と確定の効果の枠には入れない。空けられる枠が無ければ入れない。
        /// </summary>
        internal static PlanResult Plan(IList<string> existing, IList<string> wanted, bool[] isProtected,
                                        Func<string, string, bool> clash, bool sabotage)
        {
            int n = existing.Count;
            var r = new PlanResult { Type = new string[n], Source = new int[n], Hole = new bool[n] };
            var prot = new bool[n];
            var want = new bool[n];
            for (int i = 0; i < n; i++)
            {
                r.Type[i] = existing[i];
                r.Source[i] = i;
                // 🔴 わざと壊すのはここ1か所: 守る枠を無かったことにする（枠の数も確定の効果も満たすが、レジェンダリの効果が消える）。
                prot[i] = !sabotage && isProtected != null && isProtected[i];
            }

            foreach (string w in wanted)
            {
                int same = -1;
                for (int i = 0; i < n && same < 0; i++)
                    if (!r.Hole[i] && r.Type[i] == w) same = i;
                if (same >= 0)
                {
                    want[same] = true;
                    continue;
                }

                int blocker = -1;
                for (int i = 0; i < n && blocker < 0; i++)
                    if (!r.Hole[i] && (prot[i] || want[i]) && clash(w, r.Type[i])) blocker = i;
                if (blocker >= 0)
                {
                    r.Skipped.Add(w + "（" + r.Type[blocker] + " と排他）");
                    continue;
                }

                int target = -1;
                for (int i = 0; i < n && target < 0; i++)
                    if (!r.Hole[i] && !prot[i] && !want[i] && clash(w, r.Type[i])) target = i;
                for (int i = 0; i < n && target < 0; i++)
                    if (r.Hole[i]) target = i;
                for (int i = n - 1; i >= 0 && target < 0; i--)
                    if (!prot[i] && !want[i]) target = i;
                if (target < 0)
                {
                    r.Skipped.Add(w + "（空けられる枠が無い）");
                    continue;
                }

                r.Type[target] = w;
                r.Source[target] = -1;
                r.Hole[target] = false;
                want[target] = true;
                r.Changed = true;
                for (int i = 0; i < n; i++)
                    if (!r.Hole[i] && !prot[i] && !want[i] && clash(w, r.Type[i]))
                        r.Hole[i] = true;
            }
            return r;
        }

        // ------------------------------------------------------------------
        // 品に当てる
        // ------------------------------------------------------------------

        /// <summary>
        /// 渡された MagicItem に確定の効果を入れる。変えたら true。
        /// 落ちたときは効果の一覧を元へ戻してから投げ直す（減ったまま保存させない・[V-221] 指摘4）。
        /// </summary>
        internal static bool ApplyTo(ItemDrop.ItemData item, object magicItem, List<string> wantedNames, string reason, float power)
        {
            IList effects = FEffects.GetValue(magicItem) as IList;
            if (effects == null || effects.Count == 0)
                return false;
            int slots = effects.Count;
            object rarity = FRarity.GetValue(magicItem);

            // 1. 付ける効果。EpicLoot に定義が無い名前は付けない（打ち間違いを品に焼き付けない・指摘3）。
            var wanted = new List<string>();
            var wantDefs = new Dictionary<string, object>();
            foreach (string name in wantedNames)
            {
                if (wantDefs.ContainsKey(name))
                    continue;
                object def = TryGetDef(name);
                if (def == null)
                {
                    ReportUnknownEffect(name);
                    continue;
                }
                wanted.Add(name);
                wantDefs[name] = def;
            }
            if (wanted.Count == 0)
                return false;

            // 2. いまの効果と、守る枠（[D4-1] レジェンダリの決まった効果。情報が引けない個体は全部守る）。
            var before = new List<string>(slots);
            foreach (object e in effects)
                before.Add(TypeOf(e));
            string legendaryId = FLegendaryID.GetValue(magicItem) as string;
            bool legendary = !string.IsNullOrEmpty(legendaryId);
            // [V-221] 指摘9・[V-303] レジェンダリの個体では輝きの光が出ない。EpicLoot はレジェンダリだと LegendaryInfo.EquipFx だけを使い、
            //   効果の EquipFx（輝き＝GlowingAura）を見ない（`VisEquipment_Patch.cs:357-379` GetEquipFxName）。輝きは光るだけの効果なので、
            //   入れると抽選の枠を1つ無駄にする。レジェンダリには入れず、残りの効果（霊ダメージ）に枠を回す。
            if (legendary && wanted.Remove("Glowing") && wanted.Count == 0)
                return false;
            var prot = new bool[slots];
            if (legendary)
            {
                HashSet<string> fixedTypes = GuaranteedTypes(legendaryId);
                for (int i = 0; i < slots; i++)
                    prot[i] = fixedTypes == null || fixedTypes.Contains(before[i]);
            }

            // 3. どこへ入れるか。
            PlanResult plan = Plan(before, wanted, prot, Clashes, Sabotage);
            if (!plan.Changed)
            {
                if (legendary && plan.Skipped.Count > 0 && !Quiet)
                    Plugin.Log.LogInfo($"{Tag} {NameOf(item)}（{reason}・{rarity}・レジェンダリ {legendaryId}）: 見送り {string.Join("、", plan.Skipped)}");
                return false;   // 何も変えない＝名前も振り直さない（指摘7）
            }

            // 4. 新しく引く分は、一覧を触る前に引き終える。
            var next = new List<object>(slots);
            for (int i = 0; i < slots; i++)
            {
                if (plan.Hole[i])
                    continue;
                next.Add(plan.Source[i] >= 0 ? effects[plan.Source[i]] : RollEffect(wantDefs[plan.Type[i]], rarity, power));
            }

            // 5. 入れ替える。途中で落ちたら元へ戻す。
            var backup = new List<object>(slots);
            foreach (object e in effects)
                backup.Add(e);
            int unfilled;
            try
            {
                effects.Clear();
                if (TestThrowInMutation)
                    throw new InvalidOperationException("自己検査: 入れ替えの途中でわざと落とした");
                foreach (object e in next)
                    effects.Add(e);
                Refill(item, magicItem, effects, slots, rarity, power);
                unfilled = slots - effects.Count;
            }
            catch
            {
                effects.Clear();
                foreach (object e in backup)
                    effects.Add(e);
                throw;
            }

            // 6. 名前は効果から決まるので付け直す（レジェンダリの固有名はそのまま）。名前で落ちても効果は残す。
            if (!legendary)
            {
                try
                {
                    FDisplayName.SetValue(magicItem, MGetNameForItem.Invoke(null, new object[] { item, magicItem }));
                }
                catch (Exception e)
                {
                    ReportOnce("name", $"失敗: 名前を付け直せなかった（効果は付いている。1回だけ知らせる）: {Describe(e)}");
                }
            }

            if (!Quiet)
            {
                var after = new List<string>();
                foreach (object e in effects)
                    after.Add(TypeOf(e));
                Plugin.Log.LogInfo($"{Tag} {NameOf(item)}（{reason}・{rarity}{(legendary ? "・レジェンダリ " + legendaryId : "")}・強さ補正 {power:0.##}）: "
                                   + $"[{string.Join(",", before)}] → [{string.Join(",", after)}]"
                                   + (plan.Skipped.Count > 0 ? "・見送り " + string.Join("、", plan.Skipped) : "")
                                   + (unfilled > 0 ? "・埋め直せなかった枠 " + unfilled : ""));
            }
            return true;
        }

        /// <summary>排他で外した分の空きを、EpicLoot の抽選（重み SelectionWeight）で埋め直す。候補が尽きたら減ったまま。</summary>
        private static void Refill(ItemDrop.ItemData item, object magicItem, IList effects, int slots, object rarity, float power)
        {
            while (effects.Count < slots)
            {
                var avail = MGetAvailable.Invoke(null, new object[] { item, magicItem, -1, true, false, false }) as IEnumerable;
                var pool = new List<object>();
                float total = 0f;
                if (avail != null)
                {
                    foreach (object def in avail)
                    {
                        string type = PDefType.GetValue(def, null) as string;
                        if (type == null || ClashesWithAny(effects, type))
                            continue;
                        pool.Add(def);
                        total += Math.Max(0f, (float)FWeight.GetValue(def));
                    }
                }
                if (pool.Count == 0)
                    break;
                float roll = UnityEngine.Random.Range(0f, total);
                object pick = pool[pool.Count - 1];
                foreach (object def in pool)
                {
                    roll -= Math.Max(0f, (float)FWeight.GetValue(def));
                    if (roll <= 0f) { pick = def; break; }
                }
                effects.Add(RollEffect(pick, rarity, power));
            }
        }

        // ------------------------------------------------------------------
        // EpicLoot を引く小さな部品
        // ------------------------------------------------------------------

        /// <summary>効果の定義。無ければ null（🔴 Get ではなく TryGet。Get は無い名前にも作り物を返す）。</summary>
        internal static object TryGetDef(string type)
        {
            if (string.IsNullOrEmpty(type))
                return null;
            object[] args = { type, null };
            return (bool)MTryGet.Invoke(null, args) ? args[1] : null;
        }

        internal static object RollEffect(object def, object rarity, float power)
        {
            return MRollEffect.Invoke(null, new object[] { def, rarity, null, power });
        }

        internal static string TypeOf(object effect) => PEffectType.GetValue(effect, null) as string;

        /// <summary>2つの効果がぶつかるか（同じ種類、またはどちら向きでも排他）。</summary>
        internal static bool Clashes(string a, string b)
        {
            if (a == b)
                return true;
            List<string> ea = ExclusiveOf(a);
            if (ea != null && ea.Contains(b))
                return true;
            List<string> eb = ExclusiveOf(b);
            return eb != null && eb.Contains(a);
        }

        private static bool ClashesWithAny(IList effects, string type)
        {
            foreach (object e in effects)
                if (Clashes(type, TypeOf(e)))
                    return true;
            return false;
        }

        internal static List<string> ExclusiveOf(string type)
        {
            object def = TryGetDef(type);
            object req = def != null ? FRequirements.GetValue(def) : null;
            return req != null ? FExclusive.GetValue(req) as List<string> : null;
        }

        /// <summary>
        /// レジェンダリの決まった効果の種類。情報が引けなければ null（呼び出し側は全部守る）。
        /// 🔴 同じ ID がレジェンダリの表とミシックの表の両方にあることがある（実データで 43 件。`UllrBow` は中身も違い、
        ///    レジェンダリの側にだけ AddFrostDamage がある）。`UniqueLegendaryHelper.TryGetLegendaryInfo` はミシックの表を先に引く
        ///    （`UniqueLegendaryHelper.cs:137`）ので、それに任せるとレジェンダリの個体の決まった効果が守られない。
        ///    個体がどちらの定義で作られたかは ID からは決まらないので、**両方の表の和集合**を守る。
        /// </summary>
        internal static HashSet<string> GuaranteedTypes(string legendaryId)
        {
            HashSet<string> types = null;
            if (string.IsNullOrEmpty(legendaryId))
                return null;
            foreach (FieldInfo table in new[] { FLegendaryDict, FMythicDict })
            {
                IDictionary d = table.GetValue(null) as IDictionary;
                object info = d != null && d.Contains(legendaryId) ? d[legendaryId] : null;
                if (info == null)
                    continue;
                if (types == null)
                    types = new HashSet<string>();
                var list = FGuaranteed.GetValue(info) as IEnumerable;
                if (list == null)
                    continue;
                foreach (object g in list)
                {
                    string t = g != null ? FGuaranteedType.GetValue(g) as string : null;
                    if (t != null)
                        types.Add(t);
                }
            }
            return types;
        }

        private static void ReportUnknownEffect(string name)
        {
            ReportOnce("effect:" + name,
                $"失敗: 効果名 {name} が EpicLoot に無い（[89_GuaranteedEnchant] Targets の打ち間違い？）。この効果は付けない");
        }

        /// <summary>失敗を1行で知らせる。同じ鍵は1回だけ。</summary>
        internal static void ReportOnce(string key, string message)
        {
            if (!_reported.Add(key))
                return;
            ReportCount++;
            Plugin.Log.LogWarning($"{Tag} {OneLine(message)}");
        }

        private static string NameOf(ItemDrop.ItemData item)
        {
            if (item == null)
                return "?";
            if (item.m_dropPrefab != null)
                return Utils.GetPrefabName(item.m_dropPrefab);
            return item.m_shared != null ? item.m_shared.m_name : "?";
        }

        internal static Exception Unwrap(Exception e)
        {
            while (e is TargetInvocationException && e.InnerException != null)
                e = e.InnerException;
            return e;
        }

        /// <summary>例外の種類とメッセージ ＋ スタックの先頭2行（1行にまとめる）。</summary>
        internal static string Describe(Exception e)
        {
            e = Unwrap(e);
            string[] st = (e.StackTrace ?? "").Split('\n');
            string s = e.GetType().Name + ": " + e.Message;
            for (int i = 0; i < st.Length && i < 2; i++)
                if (st[i].Trim().Length > 0) s += " ← " + st[i].Trim();
            return OneLine(s);
        }

        internal static string OneLine(string s) => (s ?? "").Replace("\r", " ").Replace("\n", " ");

        internal static string Short(List<string> list, int max)
        {
            if (list.Count <= max)
                return string.Join("、", list);
            return string.Join("、", list.GetRange(0, max)) + " ほか " + (list.Count - max) + " 件";
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class GuaranteedEnchant_ObjectDB_Awake
    {
        private static void Postfix(ObjectDB __instance)
        {
            try
            {
                GuaranteedEnchant.OnObjectDB(__instance);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{GuaranteedEnchant.Tag} 準備に失敗: {GuaranteedEnchant.Describe(e)}。確定エンチャントは効かない");
            }
        }
    }

    /// <summary>
    /// 🔴 確定エンチャントを、複製の専用サーバーの中で自動で確かめる（検証専用・cfg `SelfCheck`・既定は無効）。
    /// 作りは TickProbe.cs と同じ: ZNetScene が回り始めてから1回だけ、1フレームの中で済ませる。
    ///
    /// 専用サーバーにプレイヤーは居ないので、品は ObjectDB の prefab の ItemData を写して作る（世界には置かない）。
    /// 魔法の品の中身は EpicLoot の実データ（効果の定義・レジェンダリの一覧）から組み、EpicLoot 自身の
    /// `API.WithChangeReason` → `ItemDataExtensions.SaveMagicItem` で書き込んで、書かれた結果を読み戻して数える
    /// （＝ Harmony の Prefix と理由の読み取りまで、本番と同じ道を通る）。
    ///
    /// ログの形（凍結）: `[GuaranteedEnchantCheck] PASS|FAIL|SKIP <条件名>: …`、最後に `[GuaranteedEnchantCheck] done pass=<n> fail=<m>`。
    /// </summary>
    internal static class GuaranteedEnchantCheck
    {
        private const string Tag = "[GuaranteedEnchantCheck] ";
        private const float StartDelay = 2f;
        private const string Typo = "Glowing_打ち間違いの検査";
        private const string UnknownLegendary = "everheim_selfcheck_unknown_legendary";

        private enum Phase { Idle, Waiting, Done }
        private static Phase _phase = Phase.Idle;
        private static float _readyAt;
        private static int _pass, _fail;

        // 検査だけが使う EpicLoot の部品。
        private static readonly List<string> MissingCheck = new List<string>();
        private static bool _checkResolved;
        private static MethodInfo MWithChangeReason;   // API.WithChangeReason(string, Action)
        private static MethodInfo MSaveMagicItem;      // ItemDataExtensions.SaveMagicItem(item, magicItem)
        private static MethodInfo MGetMagicItem;       // ItemDataExtensions.GetMagicItem(item)
        private static MethodInfo MGetValuesForRarity; // MagicItemEffectDefinition.GetValuesForRarity(rarity)
        private static ConstructorInfo CMagicItem;     // new MagicItem()
        private static FieldInfo FEffectValue;         // MagicItemEffect.EffectValue
        private static FieldInfo FGuaranteedValues;    // GuaranteedMagicEffect.Values
        private static FieldInfo FMin, FMax;           // ValueDef.MinValue / MaxValue

        private static List<string> _neutral = new List<string>();
        private static readonly List<KeyValuePair<string, List<string>>> _targets = new List<KeyValuePair<string, List<string>>>();

        private struct R
        {
            public int Kind;   // 0 PASS 1 FAIL 2 SKIP
            public string A, B;
        }
        private static R Pass(string actual) => new R { Kind = 0, A = actual };
        private static R Fail(string expected, string actual) => new R { Kind = 1, A = expected, B = actual };
        private static R Skip(string reason) => new R { Kind = 2, A = reason };

        // ------------------------------------------------------------------
        // いつ走るか
        // ------------------------------------------------------------------

        internal static void OnSceneUpdate()
        {
            if (_phase == Phase.Done) return;
            try
            {
                if (GuaranteedEnchantConfig.SelfCheck == null || !GuaranteedEnchantConfig.SelfCheck.Value) { _phase = Phase.Done; return; }
                if (ZNet.instance == null) return;
                if (!ZNet.instance.IsDedicated())
                {
                    _phase = Phase.Done;
                    Plugin.Log.LogInfo($"{GuaranteedEnchant.Tag} 自己検査は専用サーバーでだけ走る（SelfCheck = true でも、クライアントでは何もしない）");
                    return;
                }
                bool ready = ZNetScene.instance != null && ObjectDB.instance != null && Game.instance != null;
                float real = Time.realtimeSinceStartup;
                if (_phase == Phase.Idle)
                {
                    if (!ready) return;
                    _readyAt = real;
                    _phase = Phase.Waiting;
                    return;
                }
                if (real - _readyAt < StartDelay || !ready) return;
                _phase = Phase.Done;   // 🔴 走らせる前に進める（途中で落ちても2回目は走らない）
                RunAll();
            }
            catch (Exception e)
            {
                _phase = Phase.Done;
                _fail++;
                Plugin.Log.LogWarning(Tag + "FAIL 検査の枠組み: 期待=最後まで走る 実測=" + GuaranteedEnchant.Describe(e));
                Plugin.Log.LogInfo(Tag + "done pass=" + _pass + " fail=" + _fail);
            }
        }

        // ------------------------------------------------------------------
        // 本体
        // ------------------------------------------------------------------

        private static void RunAll()
        {
            _pass = 0;
            _fail = 0;
            bool sabotage = GuaranteedEnchantConfig.SelfCheckSabotage != null && GuaranteedEnchantConfig.SelfCheckSabotage.Value;
            Plugin.Log.LogInfo($"{GuaranteedEnchant.Tag} 自己検査を始める（わざと壊す={sabotage}・状態={GuaranteedEnchant.Status}）");

            GuaranteedEnchant.Sabotage = sabotage;
            GuaranteedEnchant.Quiet = true;
            try
            {
                string off = GuaranteedEnchantConfig.IsOn() ? null : "[89_GuaranteedEnchant] Enabled = false";
                string el = off ?? Prepare();

                Cond("反射", off, CReflection);
                Cond("パッチ", off, CPatched);
                Cond("設定の読み戻し", el, CConfig);
                Cond("作成で付く", el, CCreation);
                Cond("抽選の品でも付く", el, CRolled);
                Cond("強さ補正", el, CPower);
                Cond("レジェンダリを残す_計算", null, CLegendaryPure);
                Cond("レジェンダリを残す_実データ", el, CLegendaryReal);
                Cond("付け直しでは付けない", el, CNoReapply);
                Cond("打ち間違い", el, CTypo);
                Cond("失敗で戻る", el, CRollback);
                Cond("名前を振り直さない", el, CNoRename);
                Cond("同名の品", el, CSharedName);
                Cond("訳の印の行", null, CLocalizationParse);
                Cond("訳の一語の置き換え", null, CLocalizationReplace);
            }
            finally
            {
                GuaranteedEnchant.Sabotage = false;
                GuaranteedEnchant.Quiet = false;
                GuaranteedEnchant.TestThrowInMutation = false;
            }
            Plugin.Log.LogInfo(Tag + "done pass=" + _pass + " fail=" + _fail);
        }

        private static void Cond(string name, string blocked, Func<R> body)
        {
            R r;
            if (blocked != null)
            {
                r = Skip(blocked);
            }
            else
            {
                try { r = body(); }
                catch (Exception e) { r = Fail("最後まで走る", "途中で落ちた " + GuaranteedEnchant.Describe(e)); }
            }
            if (r.Kind == 0)
            {
                _pass++;
                Plugin.Log.LogInfo(Tag + "PASS " + name + ": " + GuaranteedEnchant.OneLine(r.A));
            }
            else if (r.Kind == 1)
            {
                _fail++;
                Plugin.Log.LogWarning(Tag + "FAIL " + name + ": 期待=" + GuaranteedEnchant.OneLine(r.A) + " 実測=" + GuaranteedEnchant.OneLine(r.B));
            }
            else
            {
                Plugin.Log.LogInfo(Tag + "SKIP " + name + ": " + GuaranteedEnchant.OneLine(r.A));
            }
        }

        /// <summary>EpicLoot の実データを使う条件の下ごしらえ。使えないときは SKIP の理由を返す。</summary>
        private static string Prepare()
        {
            if (GuaranteedEnchant.Status != GuaranteedEnchant.State.Patched)
                return "確定エンチャントの準備ができていない（" + GuaranteedEnchant.Status + "・" + GuaranteedEnchant.FailReason + "）";
            ResolveCheckOnly();
            if (MissingCheck.Count > 0)
                return "検査用の EpicLoot の部品が無い: " + GuaranteedEnchant.Short(MissingCheck, 6);

            _targets.Clear();
            var allWanted = new HashSet<string>();
            foreach (var kv in GuaranteedEnchant.Targets())
            {
                _targets.Add(kv);
                foreach (string w in kv.Value) allWanted.Add(w);
            }
            if (_targets.Count == 0)
                return "[89_GuaranteedEnchant] Targets が空";

            // 詰め物にする効果: 確定の効果のどれともぶつからない実在の効果を、名前順に4つ。
            var keys = new List<string>();
            IDictionary all = GuaranteedEnchant.FAllDefinitions.GetValue(null) as IDictionary;
            if (all != null)
                foreach (object k in all.Keys) keys.Add((string)k);
            keys.Sort(StringComparer.Ordinal);
            _neutral = new List<string>();
            foreach (string k in keys)
            {
                if (_neutral.Count >= 4) break;
                if (allWanted.Contains(k)) continue;
                bool clash = false;
                foreach (string w in allWanted)
                    if (GuaranteedEnchant.Clashes(w, k)) { clash = true; break; }
                if (!clash) _neutral.Add(k);
            }
            if (_neutral.Count < 4)
                return "詰め物にできる効果が EpicLoot に " + _neutral.Count + " 件しか無い（定義 " + keys.Count + " 件）";
            return null;
        }

        private static void ResolveCheckOnly()
        {
            if (_checkResolved) return;
            _checkResolved = true;
            MissingCheck.Clear();
            int production = GuaranteedEnchant.MemberCount;   // 検査用の分は本体の件数に混ぜない（下で戻す）
            Assembly asm = GuaranteedEnchant.Asm;
            Type api = asm.GetType("EpicLoot.API", false);
            Type ext = asm.GetType("EpicLoot.ItemDataExtensions", false);
            Type effect = asm.GetType("EpicLoot.MagicItemEffect", false);
            Type guaranteed = asm.GetType("EpicLoot.LegendarySystem.GuaranteedMagicEffect", false);
            Type item = typeof(ItemDrop.ItemData);

            MWithChangeReason = GuaranteedEnchant.M(MissingCheck, api, "WithChangeReason", typeof(string), typeof(Action));
            MSaveMagicItem = GuaranteedEnchant.M(MissingCheck, ext, "SaveMagicItem", item, GuaranteedEnchant.TMagicItem);
            MGetMagicItem = GuaranteedEnchant.M(MissingCheck, ext, "GetMagicItem", item);
            MGetValuesForRarity = GuaranteedEnchant.M(MissingCheck, GuaranteedEnchant.TDef, "GetValuesForRarity", GuaranteedEnchant.TRarity);
            FEffectValue = GuaranteedEnchant.F(MissingCheck, effect, "EffectValue");
            FGuaranteedValues = GuaranteedEnchant.F(MissingCheck, guaranteed, "Values");
            FMin = GuaranteedEnchant.F(MissingCheck, GuaranteedEnchant.TValueDef, "MinValue");
            FMax = GuaranteedEnchant.F(MissingCheck, GuaranteedEnchant.TValueDef, "MaxValue");
            CMagicItem = GuaranteedEnchant.TMagicItem != null ? GuaranteedEnchant.TMagicItem.GetConstructor(Type.EmptyTypes) : null;
            if (CMagicItem == null) MissingCheck.Add("MagicItem..ctor()");
            GuaranteedEnchant.MemberCount = production;
        }

        // ------------------------------------------------------------------
        // 条件
        // ------------------------------------------------------------------

        private static R CReflection()
        {
            var s = GuaranteedEnchant.Status;
            if (s == GuaranteedEnchant.State.NoEpicLoot)
                return Fail("EpicLoot が居て、反射で引く型・メンバーが全部見つかる", GuaranteedEnchant.FailReason);
            if (s == GuaranteedEnchant.State.NotTried)
                return Fail("準備が済んでいる", "準備がまだ走っていない（ObjectDB.Awake の後処理が呼ばれていない）");
            if (GuaranteedEnchant.Missing.Count > 0 || GuaranteedEnchant.Asm == null)
                return Fail("全 " + GuaranteedEnchant.MemberCount + " 件",
                    (GuaranteedEnchant.MemberCount - GuaranteedEnchant.Missing.Count) + "/" + GuaranteedEnchant.MemberCount +
                    " 件・無い=" + GuaranteedEnchant.Short(GuaranteedEnchant.Missing, 8) + "（EpicLoot " + GuaranteedEnchant.EpicLootVersion + "）");
            int before = GuaranteedEnchant.MemberCount;
            ResolveCheckOnly();
            const int checkOnly = 9;
            if (MissingCheck.Count > 0)
                return Fail("全 " + (before + checkOnly) + " 件（うち検査用 " + checkOnly + " 件）",
                    "検査用の " + MissingCheck.Count + " 件が無い=" + GuaranteedEnchant.Short(MissingCheck, 8));
            return Pass(before + " 件＋検査用 " + checkOnly + " 件が全部見つかった（EpicLoot " + GuaranteedEnchant.EpicLootVersion + "）");
        }

        private static R CPatched()
        {
            if (GuaranteedEnchant.Status != GuaranteedEnchant.State.Patched)
                return Fail("SetMagicItem と RollMagicItem に当たっている", "状態=" + GuaranteedEnchant.Status + "・" + GuaranteedEnchant.FailReason);
            bool a = HasOurPatch(GuaranteedEnchant.MSetMagicItem, true);
            bool b = HasOurPatch(GuaranteedEnchant.MRollMagicItem, false);
            if (!a || !b)
                return Fail("SetMagicItem=当たり RollMagicItem=当たり", "SetMagicItem=" + (a ? "当たり" : "無し") + " RollMagicItem=" + (b ? "当たり" : "無し"));
            return Pass("MagicItemComponent.SetMagicItem の前処理と LootRoller.RollMagicItem の後処理が当たっている");
        }

        private static bool HasOurPatch(MethodBase target, bool prefix)
        {
            Patches info = Harmony.GetPatchInfo(target);
            if (info == null) return false;
            foreach (Patch p in prefix ? info.Prefixes : info.Postfixes)
                if (p.PatchMethod != null && p.PatchMethod.DeclaringType == typeof(GuaranteedEnchant))
                    return true;
            return false;
        }

        private static R CConfig()
        {
            var bad = new List<string>();
            var effects = new HashSet<string>();
            foreach (var kv in _targets)
            {
                GameObject prefab = ObjectDB.instance.GetItemPrefab(kv.Key);
                if (prefab == null || prefab.GetComponent<ItemDrop>() == null)
                    bad.Add("品 " + kv.Key + " が ObjectDB に無い");
                foreach (string w in kv.Value)
                {
                    effects.Add(w);
                    if (GuaranteedEnchant.TryGetDef(w) == null)
                        bad.Add("効果 " + w + " が EpicLoot に無い");
                }
            }
            var reasons = new List<string>();
            foreach (string r in GuaranteedEnchant.CreationReasons)
                if (GuaranteedEnchant.ReasonIsOn(r)) reasons.Add(r);
            if (reasons.Count == 0)
                bad.Add("有効な理由が0件");
            if (bad.Count > 0)
                return Fail("対象の品と効果が全部実在し、理由が1つ以上ある", GuaranteedEnchant.Short(bad, 6));
            return Pass("対象 " + _targets.Count + " 件・効果 " + effects.Count + " 種が実在・理由=" + string.Join(",", reasons));
        }

        private static R CCreation()
        {
            int cases = 0;
            var bad = new List<string>();
            foreach (var kv in _targets)
            {
                if (ObjectDB.instance.GetItemPrefab(kv.Key) == null) { bad.Add(kv.Key + " が無い"); continue; }
                string clashType = ClashTypeFor(kv.Value);
                foreach (string reason in GuaranteedEnchant.CreationReasons)
                {
                    if (!GuaranteedEnchant.ReasonIsOn(reason)) continue;
                    for (int slots = 1; slots <= 3; slots++)
                    {
                        for (int shape = 0; shape < 2; shape++)
                        {
                            if (shape == 1 && clashType == null) continue;
                            var fill = new List<string>();
                            if (shape == 1) fill.Add(clashType);
                            for (int i = 0; fill.Count < slots; i++) fill.Add(_neutral[i]);

                            ItemDrop.ItemData item = NewItem(kv.Key);
                            object mi = NewMagicItem(slots - 1, null, fill);   // 枠1=Magic 枠2=Rare 枠3=Epic
                            Save(item, mi, reason, false);
                            List<string> got = TypesOf(MGetMagicItem.Invoke(null, new object[] { item }));
                            List<string> expected = ExpectedWanted(kv.Value, slots);
                            cases++;

                            int kept = 0;
                            foreach (string f in fill) if (got.Contains(f)) kept++;
                            string why = null;
                            if (got.Count != slots) why = "枠 " + slots + " → " + got.Count;
                            foreach (string w in expected)
                                if (!got.Contains(w)) why = w + " が付いていない";
                            if (why == null && kept != slots - expected.Count) why = "残った元の効果 " + kept + "（期待 " + (slots - expected.Count) + "）";
                            if (why == null && shape == 1 && got.Contains(clashType))
                                foreach (string w in expected)
                                    if (GuaranteedEnchant.Clashes(w, clashType)) why = "排他の " + clashType + " が残った";
                            if (why != null)
                                bad.Add(kv.Key + "/" + reason + "/枠" + slots + (shape == 1 ? "/排他入り" : "") + ": " + why + " [" + string.Join(",", got) + "]");
                        }
                    }
                }
            }
            if (cases == 0) return Skip("確かめられる組が0件（対象の品が無い、または理由が全部無効）");
            if (bad.Count > 0)
                return Fail(cases + " 通りすべてで、枠の数まで前から付く", bad.Count + " 通りで外れ: " + GuaranteedEnchant.Short(bad, 3));
            return Pass(cases + " 通り（対象×理由×枠1〜3×排他の有無）すべてで、枠の数まで前から付いた");
        }

        private static R CRolled()
        {
            int cases = 0, unique = 0, zero = 0, shrunk = 0;
            var bad = new List<string>();
            foreach (var kv in _targets)
            {
                if (ObjectDB.instance.GetItemPrefab(kv.Key) == null) continue;
                for (int rarity = 0; rarity <= 4; rarity++)
                {
                    for (int trial = 0; trial < 4; trial++)
                    {
                        ItemDrop.ItemData item = NewItem(kv.Key);
                        object mi;
                        try
                        {
                            mi = GuaranteedEnchant.MRollMagicItem.Invoke(null,
                                new object[] { Enum.ToObject(GuaranteedEnchant.TRarity, rarity), item, 0f, 1f });
                        }
                        catch (Exception e)
                        {
                            if (cases == 0)
                                return Skip("専用サーバーでは EpicLoot の抽選（LootRoller.RollMagicItem）が走らない: " + GuaranteedEnchant.Describe(e));
                            throw;
                        }
                        List<string> before = TypesOf(mi);
                        string legendaryId = GuaranteedEnchant.FLegendaryID.GetValue(mi) as string;
                        HashSet<string> fixedTypes = string.IsNullOrEmpty(legendaryId) ? null : GuaranteedEnchant.GuaranteedTypes(legendaryId);
                        Save(item, mi, "LootRoll", false);
                        List<string> got = TypesOf(MGetMagicItem.Invoke(null, new object[] { item }));
                        cases++;
                        if (before.Count == 0) { zero++; continue; }
                        if (got.Count < before.Count) shrunk++;

                        string why = null;
                        if (got.Count > before.Count) why = "枠が増えた " + before.Count + " → " + got.Count;
                        if (string.IsNullOrEmpty(legendaryId))
                        {
                            foreach (string w in ExpectedWanted(kv.Value, before.Count))
                                if (!got.Contains(w)) why = w + " が付いていない";
                        }
                        else
                        {
                            unique++;
                            foreach (string b in before)
                                if ((fixedTypes == null || fixedTypes.Contains(b)) && !got.Contains(b)) why = "レジェンダリ " + legendaryId + " の " + b + " が消えた";
                        }
                        if (why != null)
                            bad.Add(kv.Key + "/レア度" + rarity + ": " + why + " [" + string.Join(",", before) + "]→[" + string.Join(",", got) + "]");
                    }
                }
            }
            if (cases == 0) return Skip("対象の品が ObjectDB に無い");
            if (bad.Count > 0)
                return Fail(cases + " 個すべてで確定の効果が付き、レジェンダリの決まった効果が残る", bad.Count + " 個で外れ: " + GuaranteedEnchant.Short(bad, 3));
            return Pass(cases + " 個（対象×レア度5段×4回・うちレジェンダリ固有 " + unique + "・枠0 " + zero + "・枠が減った " + shrunk + "）で外れなし");
        }

        private static R CPower()
        {
            const float power = 5f;
            object rare = Enum.ToObject(GuaranteedEnchant.TRarity, 1);
            foreach (var kv in _targets)
            {
                if (ObjectDB.instance.GetItemPrefab(kv.Key) == null) continue;
                List<string> expected = ExpectedWanted(kv.Value, 3);
                foreach (string w in expected)
                {
                    object vd = MGetValuesForRarity.Invoke(GuaranteedEnchant.TryGetDef(w), new[] { rare });
                    if (vd == null) continue;
                    float min = (float)FMin.GetValue(vd), max = (float)FMax.GetValue(vd);
                    if (min <= 0f || min * power <= max) continue;

                    ItemDrop.ItemData item = NewItem(kv.Key);
                    object mi = GuaranteedEnchant.MRollMagicItem.Invoke(null, new object[] { rare, item, 0f, power });
                    if (!ReferenceEquals(GuaranteedEnchant.LastRolled, mi) || Math.Abs(GuaranteedEnchant.LastPower - power) > 0.001f)
                        return Fail("抽選の後、できた品と補正 " + power + " が控えられている", "控えの補正=" + GuaranteedEnchant.LastPower + "・品が同じ=" + ReferenceEquals(GuaranteedEnchant.LastRolled, mi));
                    IList effects = (IList)GuaranteedEnchant.FEffects.GetValue(mi);
                    effects.Clear();
                    for (int i = 0; i < 3; i++)
                        effects.Add(GuaranteedEnchant.RollEffect(GuaranteedEnchant.TryGetDef(_neutral[i]), rare, 1f));
                    Save(item, mi, "LootRoll", false);
                    object back = MGetMagicItem.Invoke(null, new object[] { item });
                    foreach (object e in (IList)GuaranteedEnchant.FEffects.GetValue(back))
                    {
                        if (GuaranteedEnchant.TypeOf(e) != w) continue;
                        float value = (float)FEffectValue.GetValue(e);
                        if (value < min * power - 0.001f)
                            return Fail(w + " の値が " + (min * power) + " 以上（下限 " + min + " × 補正 " + power + "）", value + "（補正なしの幅 " + min + "〜" + max + "）");
                        return Pass(kv.Key + " の " + w + " = " + value + "（補正 " + power + "・補正なしの幅 " + min + "〜" + max + "）");
                    }
                    return Fail(w + " が付く", "付いていない");
                }
            }
            return Skip("値の幅を持つ確定の効果（下限×5 が上限を超えるもの）が無い");
        }

        private static R CLegendaryPure()
        {
            // 作り物の排他: G1 と W2 だけがぶつかる。X と W2 もぶつかる。
            Func<string, string, bool> clash = (a, b) =>
                a == b || (a == "G1" && b == "W2") || (a == "W2" && b == "G1") || (a == "X" && b == "W2") || (a == "W2" && b == "X");
            bool sab = GuaranteedEnchant.Sabotage;
            var bad = new List<string>();

            var p1 = GuaranteedEnchant.Plan(new[] { "G1", "R1" }, new[] { "W1", "W2" }, new[] { true, false }, clash, sab);
            if (string.Join(",", p1.Type) != "G1,W1" || p1.Hole[0] || p1.Hole[1] || p1.Skipped.Count != 1)
                bad.Add("決まった効果と排他: 期待 G1,W1・見送り1 実測 " + string.Join(",", p1.Type) + "・見送り" + p1.Skipped.Count);

            var p2 = GuaranteedEnchant.Plan(new[] { "G1" }, new[] { "W1" }, new[] { true }, clash, sab);
            if (p2.Changed || p2.Type[0] != "G1")
                bad.Add("枠が決まった効果だけ: 期待 変えない 実測 " + string.Join(",", p2.Type));

            var p3 = GuaranteedEnchant.Plan(new[] { "G1", "R1", "R2" }, new[] { "W1", "W3" }, new[] { true, false, false }, clash, sab);
            if (string.Join(",", p3.Type) != "G1,W3,W1")
                bad.Add("抽選の枠へ入れる: 期待 G1,W3,W1 実測 " + string.Join(",", p3.Type));

            var p4 = GuaranteedEnchant.Plan(new[] { "X", "R1" }, new[] { "W2" }, new[] { false, false }, clash, sab);
            if (string.Join(",", p4.Type) != "W2,R1")
                bad.Add("レジェンダリでない品: 期待 W2,R1 実測 " + string.Join(",", p4.Type));

            if (bad.Count > 0)
                return Fail("4通りすべてで、守る枠が1つも変わらない", GuaranteedEnchant.Short(bad, 4));
            return Pass("4通り（排他で見送る・枠が無くて見送る・抽選の枠へ入れる・レジェンダリでない品は置き換える）とも期待どおり");
        }

        private static R CLegendaryReal()
        {
            int cases = 0, infos = 0, skipped = 0, both = 0;
            var bad = new List<string>();
            var present = new List<KeyValuePair<string, List<string>>>();
            foreach (var kv in _targets)
                if (ObjectDB.instance.GetItemPrefab(kv.Key) != null) present.Add(kv);
            if (present.Count == 0) return Skip("対象の品が ObjectDB に無い");

            for (int dict = 0; dict < 2; dict++)
            {
                IDictionary d = (dict == 0 ? GuaranteedEnchant.FLegendaryDict : GuaranteedEnchant.FMythicDict).GetValue(null) as IDictionary;
                if (d == null) continue;
                IDictionary other = (dict == 0 ? GuaranteedEnchant.FMythicDict : GuaranteedEnchant.FLegendaryDict).GetValue(null) as IDictionary;
                int rarity = dict == 0 ? 3 : 4;
                object rarityObj = Enum.ToObject(GuaranteedEnchant.TRarity, rarity);
                foreach (DictionaryEntry entry in d)
                {
                    string id = entry.Key as string;
                    var list = GuaranteedEnchant.FGuaranteed.GetValue(entry.Value) as IEnumerable;
                    var fixedEffects = new List<object>();
                    bool usable = !string.IsNullOrEmpty(id) && list != null;
                    if (usable)
                    {
                        foreach (object g in list)
                        {
                            object def = GuaranteedEnchant.TryGetDef(GuaranteedEnchant.FGuaranteedType.GetValue(g) as string);
                            if (def == null) { usable = false; break; }
                            fixedEffects.Add(GuaranteedEnchant.MRollEffect.Invoke(null, new[] { def, rarityObj, FGuaranteedValues.GetValue(g), 1f }));
                        }
                    }
                    if (!usable || fixedEffects.Count == 0) { skipped++; continue; }
                    infos++;
                    if (dict == 0 && other != null && other.Contains(id)) both++;   // 同じ ID が2つの表にある（守る種類は和集合）
                    var target = present[infos % present.Count];

                    for (int shape = 0; shape < 2; shape++)
                    {
                        ItemDrop.ItemData item = NewItem(target.Key);
                        object mi = NewMagicItem(rarity, id, null);
                        IList effects = (IList)GuaranteedEnchant.FEffects.GetValue(mi);
                        var want = new Dictionary<string, float>();
                        foreach (object e in fixedEffects)
                        {
                            object copy = Activator.CreateInstance(e.GetType(), GuaranteedEnchant.TypeOf(e), (float)FEffectValue.GetValue(e));
                            effects.Add(copy);
                            want[GuaranteedEnchant.TypeOf(e)] = (float)FEffectValue.GetValue(e);
                        }
                        if (shape == 1)
                        {
                            string filler = null;
                            foreach (string nt in _neutral)
                                if (!want.ContainsKey(nt)) { filler = nt; break; }
                            if (filler == null) continue;
                            effects.Add(GuaranteedEnchant.RollEffect(GuaranteedEnchant.TryGetDef(filler), rarityObj, 1f));
                        }
                        int slots = effects.Count;
                        GuaranteedEnchant.FDisplayName.SetValue(mi, "検査用の固有名");
                        Save(item, mi, "Enchant", false);
                        object back = MGetMagicItem.Invoke(null, new object[] { item });
                        cases++;

                        var got = new Dictionary<string, float>();
                        IList backEffects = (IList)GuaranteedEnchant.FEffects.GetValue(back);
                        foreach (object e in backEffects)
                            got[GuaranteedEnchant.TypeOf(e)] = (float)FEffectValue.GetValue(e);
                        string why = null;
                        foreach (var w in want)
                        {
                            float v;
                            if (!got.TryGetValue(w.Key, out v)) why = w.Key + " が消えた";
                            else if (Math.Abs(v - w.Value) > 0.0001f) why = w.Key + " の値が変わった " + w.Value + " → " + v;
                        }
                        if (why == null && backEffects.Count != slots) why = "枠 " + slots + " → " + backEffects.Count;
                        if (why == null && (GuaranteedEnchant.FDisplayName.GetValue(back) as string) != "検査用の固有名") why = "固有名が変わった";
                        if (why != null)
                            bad.Add(id + "→" + target.Key + (shape == 1 ? "（+抽選の枠1）" : "（決まった効果だけ）") + ": " + why);
                    }
                }
            }

            // 情報が引けないレジェンダリは、全部の効果を守る。
            {
                var target = present[0];
                ItemDrop.ItemData item = NewItem(target.Key);
                var fill = new List<string> { _neutral[0], _neutral[1] };
                object mi = NewMagicItem(3, UnknownLegendary, fill);
                Save(item, mi, "Enchant", false);
                List<string> got = TypesOf(MGetMagicItem.Invoke(null, new object[] { item }));
                cases++;
                if (string.Join(",", got) != string.Join(",", fill))
                    bad.Add("情報の無いレジェンダリ: 期待 変えない 実測 [" + string.Join(",", got) + "]");
            }

            if (bad.Count > 0)
                return Fail(cases + " 通りすべてで、決まった効果が1つも減らず値も変わらない", bad.Count + " 通りで外れ: " + GuaranteedEnchant.Short(bad, 3));
            return Pass(cases + " 通り（EpicLoot のレジェンダリ・ミシック " + infos + " 件×2つの形＋情報の無い個体1。両方の表にある ID " + both + " 件・使えなかった定義 " + skipped + " 件）で、決まった効果は1つも減らなかった");
        }

        private static R CNoReapply()
        {
            string[] reasons = { "Augment", "Disenchant", "Rune", "Temper", "Socket", "Unsocket", "AddSocket", "Unspecified" };
            int cases = 0;
            var bad = new List<string>();
            foreach (var kv in _targets)
            {
                if (ObjectDB.instance.GetItemPrefab(kv.Key) == null) continue;
                var fill = new List<string> { _neutral[0], _neutral[1], _neutral[2] };
                for (int i = 0; i < reasons.Length + 2; i++)
                {
                    string label = i < reasons.Length ? reasons[i] : (i == reasons.Length ? "理由なし" : "読み込み中の Enchant");
                    ItemDrop.ItemData item = NewItem(kv.Key);
                    object mi = NewMagicItem(1, null, fill);
                    if (i < reasons.Length) Save(item, mi, reasons[i], false);
                    else if (i == reasons.Length) Save(item, mi, null, false);
                    else Save(item, mi, "Enchant", true);
                    List<string> got = TypesOf(MGetMagicItem.Invoke(null, new object[] { item }));
                    cases++;
                    if (string.Join(",", got) != string.Join(",", fill))
                        bad.Add(kv.Key + "/" + label + ": [" + string.Join(",", got) + "]");
                }
            }
            if (cases == 0) return Skip("対象の品が ObjectDB に無い");
            if (bad.Count > 0)
                return Fail(cases + " 通りすべてで効果が変わらない", bad.Count + " 通りで付け直した: " + GuaranteedEnchant.Short(bad, 3));
            return Pass(cases + " 通り（対象×付け直し・ルーン・焼き入れ・ソケットなど8つの理由＋理由なし＋読み込み中）で1つも付け直さなかった");
        }

        private static R CTypo()
        {
            var target = FirstPresent();
            if (target.Key == null) return Skip("対象の品が ObjectDB に無い");
            var wanted = new List<string> { Typo };
            wanted.AddRange(target.Value);
            int reportsBefore = GuaranteedEnchant.ReportCount;
            var bad = new List<string>();
            List<string> expected = ExpectedWanted(target.Value, 3);
            for (int i = 0; i < 2; i++)
            {
                ItemDrop.ItemData item = NewItem(target.Key);
                object mi = NewMagicItem(1, null, new List<string> { _neutral[0], _neutral[1], _neutral[2] });
                GuaranteedEnchant.ApplyTo(item, mi, wanted, "Enchant", 1f);
                List<string> got = TypesOf(mi);
                if (got.Contains(Typo)) bad.Add("無い効果名が品に入った");
                foreach (string w in expected)
                    if (!got.Contains(w)) bad.Add("正しい効果 " + w + " まで付かなかった");
            }
            int lines = GuaranteedEnchant.ReportCount - reportsBefore;
            if (lines != 1) bad.Add("失敗の行が " + lines + " 行（2回当てて1行のはず）");
            if (bad.Count > 0)
                return Fail("品に焼き付き0・失敗の行1", GuaranteedEnchant.Short(bad, 4));
            return Pass("無い効果名は品に入らず（2個）、失敗の行は1行だけ出て、正しい効果は付いた");
        }

        private static R CRollback()
        {
            var target = FirstPresent();
            if (target.Key == null) return Skip("対象の品が ObjectDB に無い");
            ItemDrop.ItemData item = NewItem(target.Key);
            object mi = NewMagicItem(1, null, new List<string> { _neutral[0], _neutral[1], _neutral[2] });
            IList effects = (IList)GuaranteedEnchant.FEffects.GetValue(mi);
            var refs = new List<object>();
            foreach (object e in effects) refs.Add(e);

            bool thrown = false;
            GuaranteedEnchant.TestThrowInMutation = true;
            try { GuaranteedEnchant.ApplyTo(item, mi, target.Value, "Enchant", 1f); }
            catch (InvalidOperationException) { thrown = true; }
            finally { GuaranteedEnchant.TestThrowInMutation = false; }

            bool same = effects.Count == refs.Count;
            for (int i = 0; same && i < refs.Count; i++)
                same = ReferenceEquals(effects[i], refs[i]);
            if (!thrown || !same)
                return Fail("途中で落ち、効果 3 つが元の並びのまま残る", "落ちた=" + thrown + "・残った効果 " + effects.Count + "・元と同じ=" + same);
            return Pass("入れ替えの途中でわざと落としても、効果 3 つは元のまま残った");
        }

        private static R CNoRename()
        {
            var target = FirstPresent();
            if (target.Key == null) return Skip("対象の品が ObjectDB に無い");
            List<string> expected = ExpectedWanted(target.Value, 3);
            var fill = new List<string>(expected);
            for (int i = 0; fill.Count < 3; i++) fill.Add(_neutral[i]);
            ItemDrop.ItemData item = NewItem(target.Key);
            object mi = NewMagicItem(1, null, fill);
            GuaranteedEnchant.FDisplayName.SetValue(mi, "検査用の名前");
            Save(item, mi, "Enchant", false);
            object back = MGetMagicItem.Invoke(null, new object[] { item });
            string name = GuaranteedEnchant.FDisplayName.GetValue(back) as string;
            List<string> got = TypesOf(back);
            if (name != "検査用の名前" || string.Join(",", got) != string.Join(",", fill))
                return Fail("名前も効果もそのまま", "名前=" + name + " 効果=[" + string.Join(",", got) + "]");
            return Pass("確定の効果を既に持つ品は、名前も効果も触らなかった");
        }

        private static R CSharedName()
        {
            int cases = 0;
            var bad = new List<string>();
            var notes = new List<string>();
            foreach (var kv in _targets)
            {
                GameObject prefab = ObjectDB.instance.GetItemPrefab(kv.Key);
                if (prefab == null) continue;
                ItemDrop.ItemData item = prefab.GetComponent<ItemDrop>().m_itemData.Clone();
                item.m_dropPrefab = null;
                int same = GuaranteedEnchant.CountSharedName(ObjectDB.instance, item.m_shared.m_name);
                bool applies = GuaranteedEnchant.WantedFor(item) != null;
                cases++;
                notes.Add(kv.Key + "=" + same);
                if (applies != (same == 1))
                    bad.Add(kv.Key + ": 同じ名前の品 " + same + " 件なのに、対象" + (applies ? "にした" : "にしなかった"));
            }
            if (cases == 0) return Skip("対象の品が ObjectDB に無い");
            if (bad.Count > 0)
                return Fail("prefab が空の品は、同じ名前の品が1件だけのときに限り対象にする", GuaranteedEnchant.Short(bad, 3));
            return Pass("prefab が空の品 " + cases + " 件: 同じ名前の品の数 " + string.Join("・", notes) + "（1件のときだけ対象）");
        }

        private static R CLocalizationParse()
        {
            var bad = new List<string>();
            string key, value;
            bool raw;
            if (!LocalizationInject.RawRules.TryParseLine("=Shroud\t覆い", out key, out value, out raw) || key != "Shroud" || value != "覆い" || !raw)
                bad.Add("印付きの一語");
            if (!LocalizationInject.RawRules.TryParseLine("$item_x\t名前", out key, out value, out raw) || key != "item_x" || raw)
                bad.Add("$ の鍵");
            if (!LocalizationInject.RawRules.TryParseLine("Valkyrie's Grace\t戦乙女の羽衣", out key, out value, out raw) || key != "Valkyrie's Grace" || !raw)
                bad.Add("空白入りの英語名");
            if (LocalizationInject.RawRules.TryParseLine("# 見出し\tx", out key, out value, out raw))
                bad.Add("コメント行");
            if (LocalizationInject.RawRules.TryParseLine("=\tx", out key, out value, out raw))
                bad.Add("印だけの行");
            if (bad.Count > 0)
                return Fail("5通りの行を正しく仕分ける", "外れ: " + string.Join("・", bad));
            return Pass("5通り（印付きの一語・$ の鍵・空白入りの英語名・コメント行・印だけの行）を正しく仕分けた（作り物の行。辞書の印付きの行は " + LocalizationInject.RawRules.MarkedRows + " 件）");
        }

        private static R CLocalizationReplace()
        {
            var names = new[]
            {
                new KeyValuePair<string, string>("Dark Shroud", "闇の覆い"),
                new KeyValuePair<string, string>("Shroud", "覆い"),
            };
            var whole = new[] { LocalizationInject.RawRules.IsSingleWord(names[0].Key), LocalizationInject.RawRules.IsSingleWord(names[1].Key) };
            string[,] cases =
            {
                { "Shroud", "覆い" },
                { "You got Shroud.", "You got 覆い." },
                { "<b>Shroud</b> x2", "<b>覆い</b> x2" },
                { "Shrouded in mist", "Shrouded in mist" },
                { "Enshroud", "Enshroud" },
                { "Shroud Shrouded Shroud", "覆い Shrouded 覆い" },
                { "a Dark Shroud here", "a 闇の覆い here" },
            };
            var bad = new List<string>();
            for (int i = 0; i < cases.GetLength(0); i++)
            {
                string got = LocalizationInject.RawRules.ReplaceNames(cases[i, 0], names, whole);
                if (got != cases[i, 1])
                    bad.Add("「" + cases[i, 0] + "」→「" + got + "」（期待「" + cases[i, 1] + "」）");
            }
            if (bad.Count > 0)
                return Fail("7通りすべてで、一語の英語名は語の途中では置き換えない", GuaranteedEnchant.Short(bad, 3));
            return Pass("7通り（語として出たら置き換える・Shrouded や Enshroud の途中では置き換えない）とも期待どおり");
        }

        // ------------------------------------------------------------------
        // 部品
        // ------------------------------------------------------------------

        private static KeyValuePair<string, List<string>> FirstPresent()
        {
            foreach (var kv in _targets)
                if (ObjectDB.instance.GetItemPrefab(kv.Key) != null) return kv;
            return default(KeyValuePair<string, List<string>>);
        }

        private static ItemDrop.ItemData NewItem(string prefabName)
        {
            GameObject prefab = ObjectDB.instance.GetItemPrefab(prefabName);
            ItemDrop.ItemData item = prefab.GetComponent<ItemDrop>().m_itemData.Clone();
            item.m_dropPrefab = prefab;
            return item;
        }

        private static object NewMagicItem(int rarity, string legendaryId, List<string> effectTypes)
        {
            object mi = CMagicItem.Invoke(null);
            object rarityObj = Enum.ToObject(GuaranteedEnchant.TRarity, rarity);
            GuaranteedEnchant.FRarity.SetValue(mi, rarityObj);
            if (legendaryId != null)
                GuaranteedEnchant.FLegendaryID.SetValue(mi, legendaryId);
            if (effectTypes != null)
            {
                IList effects = (IList)GuaranteedEnchant.FEffects.GetValue(mi);
                foreach (string t in effectTypes)
                    effects.Add(GuaranteedEnchant.RollEffect(GuaranteedEnchant.TryGetDef(t), rarityObj, 1f));
            }
            return mi;
        }

        /// <summary>EpicLoot 自身の書き込みの道（WithChangeReason → SaveMagicItem → SetMagicItem）で書く。</summary>
        private static void Save(ItemDrop.ItemData item, object magicItem, string reason, bool suppressed)
        {
            Action write = () => MSaveMagicItem.Invoke(null, new object[] { item, magicItem });
            if (suppressed)
            {
                Action inner = write;
                write = () =>
                {
                    object old = GuaranteedEnchant.FSuppress.GetValue(null);
                    GuaranteedEnchant.FSuppress.SetValue(null, true);
                    try { inner(); }
                    finally { GuaranteedEnchant.FSuppress.SetValue(null, old); }
                };
            }
            if (reason == null) write();
            else MWithChangeReason.Invoke(null, new object[] { reason, write });
        }

        private static List<string> TypesOf(object magicItem)
        {
            var types = new List<string>();
            if (magicItem == null) return types;
            foreach (object e in (IList)GuaranteedEnchant.FEffects.GetValue(magicItem))
                types.Add(GuaranteedEnchant.TypeOf(e));
            return types;
        }

        /// <summary>枠の数まで、前から、互いに排他でないものだけ（核の計算とは別に数える）。</summary>
        private static List<string> ExpectedWanted(List<string> wanted, int slots)
        {
            var accepted = new List<string>();
            foreach (string w in wanted)
            {
                if (accepted.Count >= slots) break;
                if (GuaranteedEnchant.TryGetDef(w) == null) continue;
                bool clash = false;
                foreach (string a in accepted)
                    if (GuaranteedEnchant.Clashes(a, w)) { clash = true; break; }
                if (!clash) accepted.Add(w);
            }
            return accepted;
        }

        /// <summary>この対象の確定の効果と排他で、確定の効果そのものではない実在の効果を1つ。</summary>
        private static string ClashTypeFor(List<string> wanted)
        {
            foreach (string w in wanted)
            {
                List<string> ex = GuaranteedEnchant.ExclusiveOf(w);
                if (ex == null) continue;
                foreach (string x in ex)
                    if (!wanted.Contains(x) && GuaranteedEnchant.TryGetDef(x) != null)
                        return x;
            }
            return null;
        }
    }

    /// <summary>ワールドの読み込みが済んだ後（ZNetScene が回り始めてから）に1回だけ走らせる。無効なら最初の1回で降りる。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_GuaranteedEnchantCheck
    {
        private static void Postfix()
        {
            GuaranteedEnchantCheck.OnSceneUpdate();
        }
    }
}
