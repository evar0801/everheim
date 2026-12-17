using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 106_Replace の探検 — Smoothbrain-Exploration 1.0.4 と Advize-CartographySkill 3.2.0 を1つの「探検」にまとめた作り直し（2026-11-14）。
    ///   元の挙動は逆コンパイルを読んで書き直した（行は写していない）:
    ///   ・地図の開く半径 ×(1 + 探検/100 × 250%)。新しく開いた画素 1つにつき 0.075 × 伸び率 を探検に足す。
    ///   ・ウィッシュボーンの探知の半径 ×(1 + 探検/100 × 50%)。
    ///   ・宝箱（TreasureChest_*）を最初に開けた人に探検 +35。探検が段階以上なら、一定の確率で中身が倍。
    ///     🔴 上流は「段階/100 >= スキル」で説明と逆向きだった。SmoothbrainFix と同じく説明どおり「スキルが段階以上」にする。
    ///     開けた印は上流と同じ ZDO の鍵（"Exploration Treasure Looted"）なので、上流で開けた宝箱は二度と倍にならない。
    /// 入れなかったもの（元にはあった）:
    ///   ・探検100で走り・歩き +15%（作者のバランス観「移動速度を上げるものは消す」。101_SpeedClamp が既に消していた）。
    ///   ・地図作成台の読み書きに要るレベル（本番の cfg がどちらも 0＝無効だった）。
    ///   ・地図作成（CartographySkill）の「基本の半径 100＋レベルごとに +1」。探検の倍率と二重に足していたので、探検の倍率1つにした。
    ///     地図作成のレベルは、セーブを読んだときに探検へまとめる（高い方を取る）。地図作成のスキルそのものは次の保存で消える。
    /// </summary>
    internal static class ReplaceExplorationConfig
    {
        private const string Section = "106_Replace.Exploration";

        public static ConfigEntry<int> RadiusIncrease, WishboneIncrease, TreasureLevel, TreasureChance;
        public static ConfigEntry<float> GainFactor;
        public static ConfigEntry<float> GainScale;

        public static void Bind(ConfigFile c)
        {
            RadiusIncrease = c.Bind(Section, "RadiusIncrease", 250, "探検100で地図の開く半径を何%増やすか（Smoothbrain-Exploration の本番の値 250）。");
            WishboneIncrease = c.Bind(Section, "WishboneIncrease", 50, "探検100でウィッシュボーンの探知の半径を何%増やすか（本番の値 50）。");
            TreasureLevel = c.Bind(Section, "TreasureLevel", 50, "宝箱の中身が倍になり得る探検のレベル。0 で倍化しない（本番の値 50）。");
            TreasureChance = c.Bind(Section, "TreasureChance", 25, "段階に届いているとき、宝箱の中身が倍になる確率（%・本番の値 25）。");
            GainFactor = c.Bind(Section, "GainFactor", 2f, "探検の伸びの倍率（本番の Skill Experience Gain Factor = 2）。");
            GainScale = c.Bind(Section, "GainScale", 0.25f,
                "探検の伸びに、最後に掛ける倍率（元の mod でも置き換えでも効く・サーバーと同期）。" +
                "2026-11-18 作者「探検のレベル上昇速度をかなり落とそう」: 0.25＝今までの4分の1。1 で今までどおり。");
            ServerConfig.Register("exGain", () => ServerConfig.Num(GainScale.Value));
        }
    }

    /// <summary>探検の伸びを GainScale 倍にする（元の Smoothbrain-Exploration も置き換えも RaiseSkill を通る）。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.RaiseSkill))]
    public static class ReplaceExploration_GainScale
    {
        private static void Prefix(Player __instance, Skills.SkillType skill, ref float value)
        {
            if (skill != ReplaceExploration.Skill.Id || __instance != Player.m_localPlayer || ReplaceExplorationConfig.GainScale == null) return;
            value *= Mathf.Max(0f, ServerConfig.GetFloat("exGain", ReplaceExplorationConfig.GainScale.Value));
        }
    }

    internal static class ReplaceExploration
    {
        internal const string Guid = "org.bepinex.plugins.exploration";
        internal const string CartographyGuid = "advize.CartographySkill";
        internal const Skills.SkillType CartographyId = (Skills.SkillType)1337;   // CartographySkill の SKILL_TYPE
        internal const string LootedKey = "Exploration Treasure Looted";        // 上流と同じ鍵

        internal static readonly ReplacedSkill Skill = new ReplacedSkill("Exploration",
            "探検", "Exploration",
            "地図を新しく開くほど伸び、伸びるほど地図の開く範囲とウィッシュボーンの探知の範囲が広がる。宝箱を初めて開けたときにも伸び、高くなると中身が倍になることがある。",
            "Grows as you uncover the map. Widens the map reveal radius and the wishbone range. Opening a treasure chest for the first time also trains it; at higher levels the contents may double.",
            "Wishbone", () => Active);

        internal static bool Active => Replace.On(Replace.Exploration, Guid);

        internal static bool MergeCartography => Active && !Replace.Has(CartographyGuid);

        internal static float Factor(Character c)
        {
            return c == null ? 0f : c.GetSkillFactor(Skill.Id);
        }
    }

    // ------------------------------------------------------------------
    // 地図の開く半径と、伸び
    // ------------------------------------------------------------------

    [HarmonyPatch(typeof(Minimap), "Explore", new[] { typeof(Vector3), typeof(float) })]
    public static class ReplaceExploration_Minimap_ExploreRadius
    {
        internal static int Pixels;

        private static void Prefix(ref float radius)
        {
            Pixels = 0;
            if (!ReplaceExploration.Active || Player.m_localPlayer == null) return;
            radius *= 1f + ReplaceExploration.Factor(Player.m_localPlayer) * (ReplaceExplorationConfig.RadiusIncrease.Value / 100f);
        }

        private static void Postfix()
        {
            try
            {
                if (Pixels <= 0 || !ReplaceExploration.Active || Player.m_localPlayer == null) return;
                Player.m_localPlayer.RaiseSkill(ReplaceExploration.Skill.Id, 0.075f * Pixels * ReplaceExplorationConfig.GainFactor.Value);
            }
            catch (Exception e) { FirstN.Log("replace.expl.raise", 3, "[Everheim/置き換え] 探検の伸びで落ちた: " + e.Message); }
            finally { Pixels = 0; }
        }
    }

    [HarmonyPatch(typeof(Minimap), "Explore", new[] { typeof(int), typeof(int) })]
    public static class ReplaceExploration_Minimap_ExplorePixel
    {
        private static void Postfix(bool __result)
        {
            if (__result) ReplaceExploration_Minimap_ExploreRadius.Pixels++;
        }
    }

    // ------------------------------------------------------------------
    // ウィッシュボーンの探知の半径（Beacon.m_range を読んだ直後に倍率を掛ける＝上流と同じ書き換え）
    // ------------------------------------------------------------------

    [HarmonyPatch]
    public static class ReplaceExploration_BeaconRange
    {
        private static readonly FieldInfo Range = AccessTools.DeclaredField(typeof(Beacon), "m_range");

        private static IEnumerable<MethodBase> TargetMethods()
        {
            MethodBase[] all =
            {
                AccessTools.DeclaredMethod(typeof(SE_Finder), "UpdateStatusEffect"),
                AccessTools.DeclaredMethod(typeof(Beacon), "FindBeaconsInRange"),
                AccessTools.DeclaredMethod(typeof(Beacon), "FindClosestBeaconInRange"),
            };
            return all.Where(m => m != null);
        }

        internal static float Modify(float range)
        {
            if (!ReplaceExploration.Active || Player.m_localPlayer == null) return range;
            return range * (1f + ReplaceExplorationConfig.WishboneIncrease.Value / 100f * ReplaceExploration.Factor(Player.m_localPlayer));
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo mod = AccessTools.Method(typeof(ReplaceExploration_BeaconRange), nameof(Modify));
            foreach (CodeInstruction ci in instructions)
            {
                yield return ci;
                if (Range != null && ci.LoadsField(Range)) yield return new CodeInstruction(OpCodes.Call, mod);
            }
        }
    }

    // ------------------------------------------------------------------
    // 宝箱
    // ------------------------------------------------------------------

    [HarmonyPatch(typeof(Container), "RPC_OpenResponse", new[] { typeof(long), typeof(bool) })]
    public static class ReplaceExploration_Container_OpenResponse
    {
        private static void Prefix(Container __instance, object[] __args)
        {
            try
            {
                if (!ReplaceExploration.Active) return;
                Player me = Player.m_localPlayer;
                if (me == null || __args.Length < 2 || !(__args[1] is bool granted) || !granted) return;
                if (__instance == null || !__instance.name.StartsWith("TreasureChest_", StringComparison.Ordinal)) return;
                ZNetView nv = __instance.GetComponent<ZNetView>();
                ZDO zdo = nv == null ? null : nv.GetZDO();
                if (zdo == null || zdo.GetBool(ReplaceExploration.LootedKey, false)) return;
                zdo.Set(ReplaceExploration.LootedKey, true);
                int level = ReplaceExplorationConfig.TreasureLevel.Value;
                if (level > 0 && ReplaceExploration.Factor(me) >= level / 100f
                    && UnityEngine.Random.value < ReplaceExplorationConfig.TreasureChance.Value / 100f)
                {
                    Inventory inv = __instance.GetInventory();
                    foreach (ItemDrop.ItemData it in inv.GetAllItems().ToArray())
                        if (it.m_dropPrefab != null) inv.AddItem(it.m_dropPrefab, it.m_stack);
                    Plugin.Log.LogInfo("[Everheim/置き換え] 探検: 宝箱の中身を倍にした（" + __instance.name + "）");
                }
                me.RaiseSkill(ReplaceExploration.Skill.Id, 35f);
            }
            catch (Exception e) { FirstN.Log("replace.expl.treasure", 3, "[Everheim/置き換え] 探検: 宝箱で落ちた: " + e.Message); }
        }
    }

    // ------------------------------------------------------------------
    // 地図作成（CartographySkill）のレベルを探検へまとめる
    //   Skills.Load は IsSkillValid が false の 1337 を読み飛ばすので、読む前に包みを覗いて値だけ拾い、読んだ後で探検へ移す。
    // ------------------------------------------------------------------

    [HarmonyPatch(typeof(Skills), nameof(Skills.Load))]
    public static class ReplaceExploration_Skills_Load
    {
        private static void Prefix(ZPackage pkg, out float __state)
        {
            __state = -1f;
            if (pkg == null || !ReplaceExploration.MergeCartography) return;
            int pos = pkg.GetPos();
            try
            {
                int version = pkg.ReadInt();
                int n = pkg.ReadInt();
                for (int i = 0; i < n; i++)
                {
                    int type = pkg.ReadInt();
                    float level = pkg.ReadSingle();
                    if (version >= 2) pkg.ReadSingle();
                    if (type == (int)ReplaceExploration.CartographyId) __state = level;
                }
            }
            catch (Exception e) { FirstN.Log("replace.expl.carto", 3, "[Everheim/置き換え] 地図作成のレベルを読めなかった: " + e.Message); __state = -1f; }
            finally { pkg.SetPos(pos); }
        }

        private static void Postfix(Skills __instance, float __state)
        {
            try
            {
                if (__state <= 0f) return;
                Skills.Skill expl = ResistSkill.Get(__instance, ReplaceExploration.Skill.Id);
                if (expl == null || expl.m_info == null) return;
                if (__state > expl.m_level)
                {
                    Plugin.Log.LogInfo("[Everheim/置き換え] 地図作成 Lv " + __state.ToString("0.#") + " を探検（Lv " + expl.m_level.ToString("0.#") + "）へまとめた");
                    expl.m_level = Mathf.Clamp(Mathf.Floor(__state), 0f, 100f);
                    expl.m_accumulator = 0f;
                }
            }
            catch (Exception e) { FirstN.Log("replace.expl.carto2", 3, "[Everheim/置き換え] 地図作成のまとめで落ちた: " + e.Message); }
        }
    }
}
