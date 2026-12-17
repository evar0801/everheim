using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 素材の別名表。レシピに書かれた素材の代わりに、別名の素材でも数えて・消費できるようにする。
    /// 既定は TrophyObsidianGolem ⇔ TrophyObsidianGolem_TW（[V-141] の見直し）。
    ///
    /// 逆コンパイルで確かめた土台（1.0 実機 dll・ilspycmd）:
    ///   ・作る/強化の可否: `Player.HaveRequirements(Recipe,bool,int,int)` → private `HaveRequirementItems`
    ///     が `m_inventory.CountItems(m_shared.m_name, j)` で数える。強化も `InventoryGui` から同じ
    ///     `HaveRequirements(recipe, false, quality+1)` を呼ぶ。
    ///   ・建築の可否: `Player.HaveRequirements(Piece, RequirementMode.CanBuild)` が `CountItems(name)`。
    ///   ・画面の「持っている数」: static `InventoryGui.SetupRequirement` が `GetInventory().CountItems(name)`。
    ///   ・消費: `Player.ConsumeResources(Requirement[], int, int, int)` が `m_inventory.RemoveItem(name, num, itemQuality)`。
    ///   ・`Piece.Requirement.GetAmount(q)` は q≤1 で m_amount、q≥2 で
    ///     floor(k*m_amountPerLevel + (m_upgraderResource ? m_amount : 0))、k = q&lt;4 ? q-1 : 4+(q-4)/2（非線形）。
    ///
    /// CraftFromContainers（aedenthorn.CraftFromContainers 3.5.7・rendl0449 版）との共存:
    ///   ・向こうは数える3経路をすべて Postfix で足し、`GetInventory().CountItems` と箱の `CountItems` を呼ぶ。
    ///   ・向こうの `ConsumeResources` は Priority 指定なし（Normal）の Prefix で、手持ち → 箱の順に引いて `return false`。
    ///   ・HarmonyX 2.9 は Prefix を**全部**呼び、戻り値の AND で原本を飛ばすかだけ決める
    ///     （`HarmonyManipulator.WritePrefixes`）。だから「こちらも差し替えて false」だと二重に引かれる。
    ///   ・向こうは `Harmony.CreateAndPatchAll(asm, null)` で Harmony ID を持たないので、HarmonyBefore は効かない。
    ///     順序は Priority.First（800 ＞ Normal 400）だけで保証している。
    ///
    /// 作り:
    ///   ・数える: 上の3経路の間だけ深さカウンタを立て、`Inventory.CountItems` の Postfix で別名の数を足す。
    ///     🔴 足すのは**ローカルのプレイヤー自身の手持ち**を数えたときだけ（箱の別名は数えない＝消費と揃える）。
    ///   ・消費: `ConsumeResources` を**置き換えない**。Priority.First の Prefix で、別名を持つ素材について
    ///     「レシピの方の手持ちが足りない分」だけ手持ちの別名を引き、その分だけ個数を減らした写しの配列を
    ///     `ref requirements` で後ろ（CraftFromContainers の Prefix・原本）へ渡す。残りは後ろが今までどおり引く。
    ///   ・限界: 箱の中の別名は使えない（数えもしない）。減らした個数が GetAmount の式で表せないとき
    ///     （品質4以上かつ multiplier や段の倍率で割り切れない等）は、表せる範囲まで別名の取り分を減らす。
    ///     その差のぶんは後ろが「レシピの方」を探し、見つからなければ引けない（警告ログを出す）。
    ///     今の既定（強化1/段・multiplier 1）ではこの状況は起きない。
    /// </summary>
    internal static class TrophyAliasConfig
    {
        private const string Section = "88_TrophyAlias";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Groups;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "素材の別名表を使う。false ならバニラどおり（レシピに書かれた prefab だけを数える）。");
            Groups = config.Bind(Section, "Groups", "TrophyObsidianGolem,TrophyObsidianGolem_TW",
                "別名の組。組の中は ',' で prefab 名を並べ、組どうしは ';' で区切る。組の中はすべて互いに代わりになる（双方向）。");
        }
    }

    internal static class TrophyAlias
    {
        internal const string Tag = "[Everheim/トロフィーの別名]";

        /// <summary>m_shared.m_name → 代わりに使える m_shared.m_name（自分は含まない・表の順）。</summary>
        private static Dictionary<string, List<string>> _map = new Dictionary<string, List<string>>();

        [ThreadStatic] internal static int CountScope;

        private static readonly MethodInfo CloneMethod =
            typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);

        internal static List<string> AliasesOf(string sharedName)
        {
            if (TrophyAliasConfig.Enabled == null || !TrophyAliasConfig.Enabled.Value) return null;
            if (sharedName == null) return null;
            return _map.TryGetValue(sharedName, out var list) ? list : null;
        }

        internal static void Rebuild(string when)
        {
            var db = ObjectDB.instance;
            if (db == null) return;
            var map = new Dictionary<string, List<string>>();
            var lines = new List<string>();
            foreach (var group in (TrophyAliasConfig.Groups.Value ?? "").Split(';'))
            {
                var prefabs = group.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
                if (prefabs.Count < 2) continue;
                var shared = new List<string>();
                var shown = new List<string>();
                foreach (var p in prefabs)
                {
                    var go = db.GetItemPrefab(p);
                    var drop = go != null ? go.GetComponent<ItemDrop>() : null;
                    if (drop == null)
                    {
                        Plugin.Log.LogWarning($"{Tag} {p} が ObjectDB に無い（{when}）。この名前は別名表から外す");
                        continue;
                    }
                    string n = drop.m_itemData.m_shared.m_name;
                    if (!shared.Contains(n)) shared.Add(n);
                    shown.Add($"{p}({n})");
                }
                if (shared.Count < 2)
                {
                    Plugin.Log.LogWarning($"{Tag} 組 [{group}] は ObjectDB で見つかった名前が2つ未満。使わない");
                    continue;
                }
                foreach (var n in shared)
                {
                    if (!map.TryGetValue(n, out var l)) map[n] = l = new List<string>();
                    foreach (var other in shared)
                        if (other != n && !l.Contains(other)) l.Add(other);
                }
                lines.Add(string.Join(" ⇔ ", shown));
            }
            _map = map;
            Plugin.Log.LogInfo($"{Tag} 当てた（{when}）: 組 {lines.Count} 件"
                + (lines.Count > 0 ? " — " + string.Join(" / ", lines) : ""));
        }

        /// <summary>別名を足さずに数える（CountScope を一時的に 0 にする）。</summary>
        internal static int CountRaw(Inventory inv, string name, int itemQuality)
        {
            int saved = CountScope;
            CountScope = 0;
            try { return inv.CountItems(name, itemQuality, true); }
            finally { CountScope = saved; }
        }

        /// <summary>手持ちの別名（表の順）から amount 個引く。レシピの方は引かない（後ろが引く）。</summary>
        internal static void RemoveAliases(Inventory inv, List<string> aliases, int amount, int itemQuality)
        {
            int saved = CountScope;
            CountScope = 0;
            try
            {
                foreach (var n in aliases)
                {
                    if (amount <= 0) break;
                    int have = inv.CountItems(n, itemQuality, true);
                    int take = Math.Min(have, amount);
                    if (take <= 0) continue;
                    inv.RemoveItem(n, take, itemQuality, true);
                    amount -= take;
                }
            }
            finally { CountScope = saved; }
        }

        /// <summary>
        /// req の写しで GetAmount(qualityLevel) * multiplier == total になるものを作る。表せなければ null。
        /// 答えは実際に写しの GetAmount を呼んで確かめる（式を二重に持たない）。
        /// </summary>
        internal static Piece.Requirement WithTotal(Piece.Requirement req, int qualityLevel, int multiplier, int total)
        {
            if (multiplier <= 0 || total < 0 || total % multiplier != 0) return null;
            int per = total / multiplier;
            var c = (Piece.Requirement)CloneMethod.Invoke(req, null);
            if (qualityLevel <= 1 || c.m_upgraderResource)
            {
                // q≤1 は m_amount そのまま。q≥2 でも upgrader なら perLevel=0 にすれば m_amount そのまま。
                c.m_amount = per;
                if (qualityLevel > 1) c.m_amountPerLevel = 0;
                return c.GetAmount(qualityLevel) == per ? c : null;
            }
            c.m_amount = 0;
            for (int p = 0; p <= per; p++)
            {
                c.m_amountPerLevel = p;
                int got = c.GetAmount(qualityLevel);
                if (got == per) return c;
                if (got > per) break;
            }
            return null;
        }
    }

    // ── 数える経路（ここにいる間だけ CountItems に別名を足す） ──

    [HarmonyPatch(typeof(Player), "HaveRequirementItems")]
    public static class TrophyAlias_Player_HaveRequirementItems
    {
        private static void Prefix() { TrophyAlias.CountScope++; }
        private static Exception Finalizer(Exception __exception) { TrophyAlias.CountScope--; return __exception; }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.HaveRequirements), new[] { typeof(Piece), typeof(Player.RequirementMode) })]
    public static class TrophyAlias_Player_HaveRequirements_Piece
    {
        private static void Prefix() { TrophyAlias.CountScope++; }
        private static Exception Finalizer(Exception __exception) { TrophyAlias.CountScope--; return __exception; }
    }

    [HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.SetupRequirement))]
    public static class TrophyAlias_InventoryGui_SetupRequirement
    {
        private static void Prefix() { TrophyAlias.CountScope++; }
        private static Exception Finalizer(Exception __exception) { TrophyAlias.CountScope--; return __exception; }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.CountItems))]
    public static class TrophyAlias_Inventory_CountItems
    {
        private static void Postfix(Inventory __instance, string name, int quality, bool matchWorldLevel, ref int __result)
        {
            if (TrophyAlias.CountScope <= 0) return;
            try
            {
                var aliases = TrophyAlias.AliasesOf(name);
                if (aliases == null) return;
                // 🔴 別名を足すのはローカルのプレイヤー自身の手持ちだけ。CraftFromContainers が同じ経路の
                // Postfix で箱の CountItems を呼んでも、箱の別名は数えない（消費が手持ちの別名しか引かないため）。
                var local = Player.m_localPlayer;
                if (local == null || !ReferenceEquals(__instance, local.GetInventory())) return;
                int saved = TrophyAlias.CountScope;
                TrophyAlias.CountScope = 0;   // 別名を数える呼び出しで再び足さない
                try
                {
                    foreach (var a in aliases)
                        __result += __instance.CountItems(a, quality, matchWorldLevel);
                }
                finally { TrophyAlias.CountScope = saved; }
            }
            catch (Exception e) { Plugin.Log.LogError($"{TrophyAlias.Tag} Inventory.CountItems で失敗: {e}"); }
        }
    }

    // ── 消費（置き換えない。別名で払う分だけ個数を減らした写しを後ろへ渡す） ──

    [HarmonyPatch(typeof(Player), nameof(Player.ConsumeResources))]
    public static class TrophyAlias_Player_ConsumeResources
    {
        /// <summary>
        /// 別名を持つ素材が1つも無ければ何もしない（配列も差し替えない）。
        /// あれば、原本と同じ条件で見る要求ごとに:
        ///   不足 S = 必要数 − 手持ちのレシピの方。S&gt;0 なら手持ちの別名から T 個（S ≤ T、表せる最小）引き、
        ///   その要求を「必要数 − T」の写しに差し替える。残りは後ろ（CraftFromContainers・原本）が引く。
        /// 常に true 相当（void）なので、後ろの Prefix と原本の動きは変えない。
        /// </summary>
        [HarmonyPriority(Priority.First)]
        [HarmonyBefore(ContainerBridge.Guid)]
        private static void Prefix(Player __instance, ref Piece.Requirement[] requirements, int qualityLevel, int itemQuality, int multiplier)
        {
            try
            {
                if (requirements == null || __instance == null) return;
                bool any = false;
                foreach (var r in requirements)
                    if (r != null && r.m_resItem && TrophyAlias.AliasesOf(r.m_resItem.m_itemData.m_shared.m_name) != null) { any = true; break; }
                if (!any) return;

                var inv = __instance.GetInventory();
                var station = __instance.GetCurrentCraftingStation();
                Piece.Requirement[] copy = null;
                for (int i = 0; i < requirements.Length; i++)
                {
                    var req = requirements[i];
                    if (req == null || !req.m_resItem) continue;
                    // 原本 Player.ConsumeResources と同じ条件（原本が見ない要求には手を出さない）
                    if (station != null && station.m_upgrader != req.m_upgraderResource) continue;
                    if (station == null && req.m_upgraderResource) continue;
                    string name = req.m_resItem.m_itemData.m_shared.m_name;
                    var aliases = TrophyAlias.AliasesOf(name);
                    if (aliases == null) continue;
                    int need = req.GetAmount(qualityLevel) * multiplier;
                    if (need <= 0) continue;

                    int have = TrophyAlias.CountRaw(inv, name, itemQuality);
                    int shortfall = need - have;
                    if (shortfall <= 0) continue;   // レシピの方で足りる＝後ろに任せる

                    int aliasHave = 0;
                    foreach (var a in aliases) aliasHave += TrophyAlias.CountRaw(inv, a, itemQuality);
                    int cap = Math.Min(aliasHave, need);
                    if (cap <= 0) continue;         // 手持ちに別名が無い＝後ろに任せる（箱のレシピの方は向こうが引く）

                    // 取り分 T: まず S..cap で表せる最小（残りは手持ちのレシピの方で足りる）、
                    // 無ければ cap から下へ（残りの一部は箱のレシピの方＝CraftFromContainers 頼み）。
                    int take = -1;
                    Piece.Requirement replaced = null;
                    for (int t = Math.Min(shortfall, cap); t <= cap && replaced == null; t++)
                        if (t >= shortfall && (replaced = TrophyAlias.WithTotal(req, qualityLevel, multiplier, need - t)) != null) take = t;
                    if (replaced == null)
                        for (int t = Math.Min(cap, shortfall - 1); t >= 1 && replaced == null; t--)
                            if ((replaced = TrophyAlias.WithTotal(req, qualityLevel, multiplier, need - t)) != null) take = t;
                    if (replaced == null || take <= 0)
                    {
                        Plugin.Log.LogWarning($"{TrophyAlias.Tag} {name} ×{need}: 別名で払う分を個数で表せない。別名は使わず後ろに任せる");
                        continue;
                    }
                    if (take < shortfall)
                        Plugin.Log.LogWarning($"{TrophyAlias.Tag} {name} ×{need}: 手持ちの別名 {aliasHave} のうち {take} だけ使う（個数の式の都合）。残り {need - take} はレシピの方から");

                    TrophyAlias.RemoveAliases(inv, aliases, take, itemQuality);
                    // 🔴 レシピが持っている配列そのものを書き換えない（レシピが壊れる）。写しを差し替える。
                    if (copy == null) copy = (Piece.Requirement[])requirements.Clone();
                    copy[i] = replaced;
                }
                if (copy != null) requirements = copy;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"{TrophyAlias.Tag} Player.ConsumeResources で失敗（原本と他 mod に任せる）: {e}");
            }
        }
    }

    // ── 起動時に表を作る ──

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class TrophyAlias_ObjectDB_Awake
    {
        private static void Postfix()
        {
            try { TrophyAlias.Rebuild("ObjectDB.Awake"); }
            catch (Exception e) { Plugin.Log.LogError($"{TrophyAlias.Tag} ObjectDB.Awake で失敗: {e}"); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class TrophyAlias_ObjectDB_CopyOtherDB
    {
        private static void Postfix()
        {
            try { TrophyAlias.Rebuild("ObjectDB.CopyOtherDB"); }
            catch (Exception e) { Plugin.Log.LogError($"{TrophyAlias.Tag} ObjectDB.CopyOtherDB で失敗: {e}"); }
        }
    }
}
