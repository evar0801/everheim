using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 灰の地の熱の炉と製作の縛り（節 `171_AshlandsForge`・設計 docs/design/ashlands_heat.md・決裁 [V-193]・[V-193追記]）。
    ///
    /// 何をするか:
    ///   ・灰の地の品（炎金を使うレシピ・`AshlandsItems.IsAshRecipe`）は、プレイヤーが灰の地の中にいるときだけ作れる・強化できる。
    ///     荷車の作業台（CraftyCarts）もバニラの CraftingStation なので同じく縛られる。説明欄に理由を出す。
    ///   ・灰の地の中の炉で、燃料が石炭（cfg `HeatFuels`）のものは燃料が要らない（いつも満タンに見える）。
    ///   ・灰の地の外の炉では炎金の鉱石を溶かせない（炉ごとに `m_conversion` から外す）。
    ///
    /// 逆コンパイルで確かめた土台（1.0 実機 dll・mod は 2026-10-30）:
    ///   ・`Smelter.GetFuel()`（private）は誰も当てていない。OdinsSteelworks のトランスパイラは `m_maxFuel`・`m_secPerProduct` の読み出しだけを
    ///     自分の関数へ向け直すので、GetFuel の後置きは効く。`UpdateSmelter` は GetFuel から少し引いて SetFuel するだけなので、満タンを返し続けても負にならない。
    ///   ・CraftFromContainers は炉への投入で `m_conversion` を見て箱から鉱石を抜く。投入で断ると、抜いた鉱石が消える道がある。
    ///     だから断らずに、炉の `Awake` で一覧から外す（箱から抜く前の一覧に無いので、どの道からも入らない）。
    ///   ・外した後も、前から炉に入っていた炎金の鉱石は「焼けて」`Spawn(ore)` へ来る。バニラは変換が無いと何も出さず鉱石が消えるので、
    ///     `Spawn` の後置きで鉱石そのものを出し直す（失わない）。
    ///   ・`Player.HaveRequirementItems` は製作ボタンの判定と `DoCrafting` の中の確かめの両方が通る。discover（レシピ一覧の表示）は触らない。
    /// </summary>
    internal static class AshlandsForgeConfig
    {
        public const string Section = "171_AshlandsForge";
        public const string DeepNorthMaterials =
            "TrophyMoose,MooseSinew,Gold,MooseHide,Frostwood,NornThread,SealHide,ElakingHairBundle,BjornHide,BjornPaw,Leatherstraps,OrbThunderBlood,OrbFrostFire,IceCrystal,Fenrirhide,OozeMork,TrophyBlob_Morkhalla," +
            // ショーサムの神器の素材（AutoCaps の段階表の「独自系統」。神器は全品 極北の扱い＝offtable_gear.md §2）
            "Arcanium,Thunderstorm_Item";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> CraftLock;
        public static ConfigEntry<bool> HeatFurnace;
        public static ConfigEntry<bool> OutsideNoFlametal;
        public static ConfigEntry<string> HeatMaterials;
        public static ConfigEntry<string> ExcludeMaterials;
        public static ConfigEntry<string> HeatOres;
        public static ConfigEntry<string> HeatFuels;

        internal static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "灰の地の熱の炉と製作の縛り（[V-193]）を有効にする。false なら何もしない。");
            CraftLock = config.Bind(Section, "CraftLock", true,
                "灰の地の品（炎金を使うレシピ）は、灰の地の中にいるときだけ作れる・強化できる。");
            HeatFurnace = config.Bind(Section, "HeatFurnace", true,
                "灰の地の中の炉は、燃料（HeatFuels）が要らない。");
            OutsideNoFlametal = config.Bind(Section, "OutsideNoFlametal", true,
                "灰の地の外の炉では、炎金の鉱石（HeatOres）を溶かせない。前から入っていた鉱石は焼けた後に鉱石のまま出てくる。");
            HeatMaterials = config.Bind(Section, "HeatMaterials", "FlametalNew,Flametal",
                "これを使うレシピを灰の地の品とする（カンマ区切り）。熱を持つ武器の見分け（170_AshlandsHeat）にも使う。");
            ExcludeMaterials = config.Bind(Section, "ExcludeMaterials", DeepNorthMaterials,
                "これを使うレシピは灰の地の品にしない（極北の素材＝AutoCaps の段階表の極北と、ショーサムの神器の素材＝同じ表の独自系統）。");
            HeatOres = config.Bind(Section, "HeatOres", "FlametalOreNew,FlametalOre",
                "灰の地の外の炉で溶かせない鉱石の prefab 名（カンマ区切り）。");
            HeatFuels = config.Bind(Section, "HeatFuels", "Coal",
                "灰の地の中で要らなくなる燃料の prefab 名（カンマ区切り）。薪の炉（窯など）はそのまま。");

            ServerConfig.Register("afOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("afLock", () => CraftLock.Value ? "1" : "0");
            ServerConfig.Register("afFurn", () => HeatFurnace.Value ? "1" : "0");
            ServerConfig.Register("afOut", () => OutsideNoFlametal.Value ? "1" : "0");
            ServerConfig.Register("afMat", () => HeatMaterials.Value);
            ServerConfig.Register("afEx", () => ExcludeMaterials.Value);
            ServerConfig.Register("afOre", () => HeatOres.Value);
            ServerConfig.Register("afFuel", () => HeatFuels.Value);
        }

        public static bool On { get { return Enabled != null && ServerConfig.GetInt("afOn", Enabled.Value ? 1 : 0) == 1; } }
        public static bool LockNow { get { return On && ServerConfig.GetInt("afLock", CraftLock.Value ? 1 : 0) == 1; } }
        public static bool FurnaceNow { get { return On && ServerConfig.GetInt("afFurn", HeatFurnace.Value ? 1 : 0) == 1; } }
        public static bool OutsideNow { get { return On && ServerConfig.GetInt("afOut", OutsideNoFlametal.Value ? 1 : 0) == 1; } }
        public static string MaterialsNow { get { return HeatMaterials == null ? "FlametalNew,Flametal" : ServerConfig.GetString("afMat", HeatMaterials.Value); } }
        public static string ExcludeNow { get { return ExcludeMaterials == null ? DeepNorthMaterials : ServerConfig.GetString("afEx", ExcludeMaterials.Value); } }
        public static string OresNow { get { return HeatOres == null ? "" : ServerConfig.GetString("afOre", HeatOres.Value); } }
        public static string FuelsNow { get { return HeatFuels == null ? "" : ServerConfig.GetString("afFuel", HeatFuels.Value); } }
    }

    internal static class AshlandsForge
    {
        public const string Tag = "[AshlandsForge] ";

        // ------------------------------------------------------------------
        // 核（純粋な関数。自己検査は 170 の AshlandsHeatCheck が数える）
        // ------------------------------------------------------------------

        public static bool CraftAllowed(bool lockOn, bool isAshRecipe, bool inAsh)
        {
            return !lockOn || !isAshRecipe || inAsh;
        }

        public static bool FuelFree(bool furnaceOn, bool inAsh, string fuelName, HashSet<string> fuels)
        {
            return furnaceOn && inAsh && fuelName != null && fuels.Contains(fuelName);
        }

        public static bool StripOre(bool outsideOn, bool inAsh, string oreName, HashSet<string> ores)
        {
            return outsideOn && !inAsh && oreName != null && ores.Contains(oreName);
        }

        // ------------------------------------------------------------------
        // 炉
        // ------------------------------------------------------------------

        // 外した変換を炉ごとに覚える（壊すときに一時だけ戻し、入っていた鉱石を鉱石のまま落とすため）
        private static readonly ConditionalWeakTable<Smelter, List<Smelter.ItemConversion>> _stripped =
            new ConditionalWeakTable<Smelter, List<Smelter.ItemConversion>>();

        private static bool Known(out bool inAsh, Vector3 pos)
        {
            inAsh = false;
            if (WorldGenerator.instance == null) return false;   // 🔴 世界が決まっていない間は、外と決めつけない
            inAsh = AshlandsItems.InAshlands(pos);
            return true;
        }

        public static bool IsFuelFree(Smelter s)
        {
            if (s == null || s.m_fuelItem == null || s.m_maxFuel <= 0 || !AshlandsForgeConfig.FurnaceNow) return false;
            bool inAsh;
            if (!Known(out inAsh, s.transform.position)) return false;
            return FuelFree(true, inAsh, s.m_fuelItem.gameObject.name, AshlandsItems.Csv(AshlandsForgeConfig.FuelsNow));
        }

        public static void OnAwake(Smelter s)
        {
            if (s == null || s.m_conversion == null || !AshlandsForgeConfig.OutsideNow) return;
            bool inAsh;
            if (!Known(out inAsh, s.transform.position) || inAsh) return;
            HashSet<string> ores = AshlandsItems.Csv(AshlandsForgeConfig.OresNow);
            var gone = s.m_conversion.FindAll(c => c != null && c.m_from != null && StripOre(true, false, c.m_from.gameObject.name, ores));
            int removed = gone.Count;
            if (removed <= 0) return;
            s.m_conversion.RemoveAll(c => gone.Contains(c));
            List<Smelter.ItemConversion> kept;
            if (_stripped.TryGetValue(s, out kept)) kept.AddRange(gone); else _stripped.Add(s, gone);
            FirstN.Log("ash-strip", 3, Tag + "灰の地の外の炉から炎金の鉱石を外した: " + s.gameObject.name + "（" + removed + " 件）");
        }

        public static bool IsStripped(Smelter s)
        {
            List<Smelter.ItemConversion> _;
            return s != null && _stripped.TryGetValue(s, out _);
        }

        /// <summary>
        /// 炉を壊す前（Smelter.DropAllItems の前）。
        ///   ・燃料が要らない炉は、ZDO の燃料を 0 にする。GetFuel が満タンを返すので UpdateSmelter が毎回「満タン−消費」を書いており、
        ///     そのままだと壊すたびに石炭が湧く（2026-10-30 の敵対性評価・高）。
        ///   ・外した炉は変換を一時だけ戻す。DropAllItems は変換の無い鉱石を何も出さずに捨てるので、戻すと鉱石のまま落ちる。
        /// </summary>
        public static void OnBeforeDropAll(Smelter s)
        {
            if (s == null) return;
            if (IsFuelFree(s))
            {
                ZNetView nv = s.GetComponent<ZNetView>();
                if (nv != null && nv.IsValid() && nv.IsOwner()) nv.GetZDO().Set(ZDOVars.s_fuel, 0f);
            }
            List<Smelter.ItemConversion> gone;
            if (_stripped.TryGetValue(s, out gone))
                foreach (Smelter.ItemConversion c in gone) if (!s.m_conversion.Contains(c)) s.m_conversion.Add(c);
        }

        /// <summary>前から入っていた炎金の鉱石が焼けたとき、バニラは何も出さない（変換が無い）。鉱石のまま出し直す。</summary>
        public static void OnSpawn(Smelter s, string ore, int stack)
        {
            if (!IsStripped(s) || string.IsNullOrEmpty(ore) || stack <= 0) return;
            foreach (Smelter.ItemConversion c in s.m_conversion)
                if (c != null && (c.m_from == null || c.m_from.gameObject.name == ore)) return;   // バニラが作った
            if (!AshlandsItems.Csv(AshlandsForgeConfig.OresNow).Contains(ore)) return;
            GameObject prefab = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(ore) : null;
            if (prefab == null) return;
            Transform at = s.m_outputPoint != null ? s.m_outputPoint : s.transform;
            ItemDrop drop = UnityEngine.Object.Instantiate(prefab, at.position, at.rotation).GetComponent<ItemDrop>();
            if (drop == null) return;
            drop.m_itemData.m_stack = stack;
            ItemDrop.OnCreateNew(drop);
            FirstN.Log("ash-return", 3, Tag + "灰の地の外の炉に残っていた炎金の鉱石を出し直した: " + ore + " ×" + stack);
        }
    }

    // ---------------- 差し込み ----------------

    [HarmonyPatch(typeof(Player), "HaveRequirementItems",
        new[] { typeof(Recipe), typeof(bool), typeof(int), typeof(int) })]
    public static class AshlandsForge_Player_HaveRequirementItems
    {
        [HarmonyPriority(Priority.Last)]
        [HarmonyAfter(ContainerBridge.Guid)]
        private static void Postfix(Player __instance, ref bool __result, Recipe piece, bool discover)
        {
            try
            {
                // discover はレシピ一覧の表示に使われる。締めるとレシピが隠れるので触らない（71_MaxQualityLock と同じ）。
                if (!__result || discover || piece == null || !AshlandsForgeConfig.LockNow) return;
                if (!AshlandsItems.IsAshRecipe(piece)) return;
                bool inAsh = AshlandsItems.InAshlands(__instance.transform.position);
                if (!AshlandsForge.CraftAllowed(true, true, inAsh)) __result = false;
            }
            catch (Exception e) { FirstN.Log("ash-craft", 3, AshlandsForge.Tag + "製作の縛りで失敗（縛らない）: " + e.GetType().Name + ": " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetTooltip),
        new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool) })]
    public static class AshlandsForge_ItemData_GetTooltip
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ItemDrop.ItemData item, bool crafting, ref string __result)
        {
            try
            {
                if (!crafting || string.IsNullOrEmpty(__result) || item == null || !AshlandsForgeConfig.LockNow) return;
                if (!AshlandsItems.IsAshItem(item)) return;
                Player p = Player.m_localPlayer;
                bool inAsh = p != null && AshlandsItems.InAshlands(p.transform.position);
                __result += "\n\n<color=orange>灰の地の品</color>: 灰の地の中でだけ作れる・強化できる。";
                if (!inAsh) __result += "\n<color=#ff7070>いまは灰の地の外にいるので作れない。</color>";
            }
            catch (Exception e) { FirstN.Log("ash-craft-tip", 3, AshlandsForge.Tag + "説明欄で失敗: " + e.GetType().Name + ": " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Smelter), "GetFuel")]
    public static class AshlandsForge_Smelter_GetFuel
    {
        private static void Postfix(Smelter __instance, ref float __result)
        {
            try { if (AshlandsForge.IsFuelFree(__instance)) __result = __instance.m_maxFuel; }
            catch (Exception e) { FirstN.Log("ash-fuel", 3, AshlandsForge.Tag + "燃料で失敗: " + e.GetType().Name + ": " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Smelter), "Awake")]
    public static class AshlandsForge_Smelter_Awake
    {
        private static void Postfix(Smelter __instance)
        {
            try { AshlandsForge.OnAwake(__instance); }
            catch (Exception e) { FirstN.Log("ash-awake", 3, AshlandsForge.Tag + "炉の準備で失敗: " + e.GetType().Name + ": " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Smelter), "Spawn")]
    public static class AshlandsForge_Smelter_Spawn
    {
        private static void Postfix(Smelter __instance, string ore, int stack)
        {
            try { AshlandsForge.OnSpawn(__instance, ore, stack); }
            catch (Exception e) { FirstN.Log("ash-spawn", 3, AshlandsForge.Tag + "鉱石の出し直しで失敗: " + e.GetType().Name + ": " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Smelter), "DropAllItems")]
    public static class AshlandsForge_Smelter_DropAllItems
    {
        private static void Prefix(Smelter __instance)
        {
            try { AshlandsForge.OnBeforeDropAll(__instance); }
            catch (Exception e) { FirstN.Log("ash-drop", 3, AshlandsForge.Tag + "炉を壊す前の片付けで失敗: " + e.GetType().Name + ": " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Smelter), "OnHoverAddFuel")]
    public static class AshlandsForge_Smelter_OnHoverAddFuel
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Smelter __instance, ref string __result)
        {
            try
            {
                if (string.IsNullOrEmpty(__result) || !AshlandsForge.IsFuelFree(__instance)) return;
                __result += "\n<color=orange>灰の地の熱で燃えている — 石炭は要らない</color>";
            }
            catch (Exception e) { FirstN.Log("ash-hover-fuel", 3, AshlandsForge.Tag + "説明で失敗: " + e.GetType().Name + ": " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Smelter), "OnHoverAddOre")]
    public static class AshlandsForge_Smelter_OnHoverAddOre
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Smelter __instance, ref string __result)
        {
            try
            {
                if (string.IsNullOrEmpty(__result) || !AshlandsForge.IsStripped(__instance)) return;
                __result += "\n<color=#ff7070>灰の地の外の炉では炎金の鉱石は溶けない</color>";
            }
            catch (Exception e) { FirstN.Log("ash-hover-ore", 3, AshlandsForge.Tag + "説明で失敗: " + e.GetType().Name + ": " + e.Message); }
        }
    }
}
