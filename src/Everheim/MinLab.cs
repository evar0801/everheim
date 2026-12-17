using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 最小の試験場（tools/minlab.py）のためのワールド。🔴 検証専用・既定は無効（95_MinLab）。
    ///
    /// Enabled が true で、ワールドの名前が "MinLab" で始まるか録画用の "EverheimRec" のときだけ効く:
    ///   ・地形をまっ平（全部 草原・高さ一定）にする … WorldGenerator.GetBiome / GetBiomeHeight を固定値で返す
    ///   ・川・湖の下計算（Pregenerate）を省く … 起動の数秒を削る
    ///   ・場所（ダンジョン・遺跡など）を置かない … バニラの新しいワールドで約26秒かかる「Generating locations」を
    ///     出発の祭壇（StartTemple）1つだけにする（降り立つ所が要るので残す）
    ///   ・木・岩（植生）を置かない／敵を湧かせない（SpawnSystem.UpdateSpawning を止める＝襲撃の湧きも止まる）
    ///   ・devcommands を最初から入れ、建築の費用をなくす（ホストのとき NoBuildCost の鍵）
    /// 地形はクライアント側でも種から作るので、専用サーバーへ入るクライアントにも同じ設定が要る（minlab.py が両方へ置く）。
    /// </summary>
    internal static class MinLabConfig
    {
        public const string Section = "95_MinLab";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> Height;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", false,
                "🔴 検証専用。tools/minlab.py の試験場でだけ true にする。true のとき、名前が MinLab で始まるワールドと録画用の EverheimRec を" +
                "まっ平・場所なし・植生なし・敵なし・devcommands 入りにする。実運用では false のままにする。");
            Height = config.Bind(Section, "Height", 40f,
                "まっ平の地面の高さ（水面は 30）。");
            TimeOfDay = config.Bind(Section, "TimeOfDay", 0.30f,
                "試験場の時刻（0〜1。0.5＝正午）。入った時点から快晴でこの時刻に固定し、録画でも舞台を作った直後に置き直す。録画（94_SkillRecorder）は昼 0.45 の快晴に固定していて白く飛んだので、" +
                "試験場では朝の低い日差しにする（2026-11-15 作者「試験場の明るさ落とさない?」）。負の値なら録画の既定のまま。");
        }

        public static ConfigEntry<float> TimeOfDay;
    }

    /// <summary>録画の舞台を作った直後に、試験場の時刻へ置き直す（SkillRecorder.cs は書き換えない）。</summary>
    [HarmonyPatch(typeof(SkillRecorderHost), "SetupStage")]
    public static class SkillRecorderHost_SetupStage_MinLab
    {
        private static void Postfix()
        {
            if (!MinLab.Active || EnvMan.instance == null || MinLabConfig.TimeOfDay.Value < 0f) return;
            EnvMan.instance.m_debugTimeOfDay = true;
            EnvMan.instance.m_debugTime = MinLabConfig.TimeOfDay.Value;
            Plugin.Log.LogInfo(MinLab.T + "録画の時刻を " + MinLabConfig.TimeOfDay.Value.ToString("F2") + " にした（快晴のまま）");
        }
    }

    internal static class MinLab
    {
        internal const string T = "[Everheim/MinLab] ";
        internal static bool Active;

        internal static bool Matches(World w)
        {
            if (w == null || w.m_menu || MinLabConfig.Enabled == null || !MinLabConfig.Enabled.Value) return false;
            string n = w.m_name ?? "";
            return n.StartsWith("MinLab", StringComparison.OrdinalIgnoreCase) || n == SkillRecorderConfig.WorldName;
        }
    }

    [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.Initialize))]
    public static class WorldGenerator_Initialize_MinLab
    {
        private static void Prefix(World world)
        {
            bool was = MinLab.Active;
            MinLab.Active = MinLab.Matches(world);
            if (MinLab.Active || was)
                Plugin.Log.LogInfo(MinLab.T + "MINLAB_WORLD name=" + world?.m_name + " active=" + MinLab.Active);
        }
    }

    [HarmonyPatch(typeof(WorldGenerator), "Pregenerate")]
    public static class WorldGenerator_Pregenerate_MinLab
    {
        private static bool Prefix() => !MinLab.Active;
    }

    [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetBiome),
        new[] { typeof(float), typeof(float), typeof(float), typeof(bool) })]
    public static class WorldGenerator_GetBiome_MinLab
    {
        private static bool Prefix(ref Heightmap.Biome __result)
        {
            if (!MinLab.Active) return true;
            __result = Heightmap.Biome.Meadows;
            return false;
        }
    }

    [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GetBiomeHeight))]
    public static class WorldGenerator_GetBiomeHeight_MinLab
    {
        private static bool Prefix(ref float __result, ref Color mask)
        {
            if (!MinLab.Active) return true;
            mask = Color.black;
            __result = MinLabConfig.Height.Value;
            return false;
        }
    }

    [HarmonyPatch(typeof(ZoneSystem), "GenerateLocationsTimeSliced", new Type[0])]
    public static class ZoneSystem_GenerateLocations_MinLab
    {
        private static void Prefix(ZoneSystem __instance)
        {
            if (!MinLab.Active) return;
            int off = 0;
            foreach (ZoneSystem.ZoneLocation z in __instance.m_locations)
            {
                if (z == null || z.m_prefabName == "StartTemple" || z.m_quantity == 0) continue;
                z.m_quantity = 0;
                off++;
            }
            Plugin.Log.LogInfo(MinLab.T + "場所を置かない（StartTemple 以外 " + off + " 種）");
        }
    }

    [HarmonyPatch(typeof(ZoneSystem), "PlaceVegetation")]
    public static class ZoneSystem_PlaceVegetation_MinLab
    {
        private static bool Prefix() => !MinLab.Active;
    }

    [HarmonyPatch(typeof(SpawnSystem), "UpdateSpawning")]
    public static class SpawnSystem_UpdateSpawning_MinLab
    {
        private static bool Prefix() => !MinLab.Active;
    }

    [HarmonyPatch(typeof(ZNet), nameof(ZNet.LocalPlayerIsAdminOrHost))]
    public static class ZNet_LocalPlayerIsAdminOrHost_MinLab
    {
        private static void Postfix(ref bool __result)
        {
            if (MinLab.Active) __result = true;
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class Player_OnSpawned_MinLab
    {
        private static void Postfix(Player __instance)
        {
            if (!MinLab.Active || __instance != Player.m_localPlayer) return;
            Terminal.m_cheat = true;
            if (EnvMan.instance != null && MinLabConfig.TimeOfDay.Value >= 0f)
            {
                // 試験場は入った時点から朝の低い日差し・快晴に固定（昼の快晴は白く飛ぶ・雨や霧で暗くもしない）。見た目だけでクライアントごとに効く
                EnvMan.instance.m_debugTimeOfDay = true;
                EnvMan.instance.m_debugTime = MinLabConfig.TimeOfDay.Value;
                EnvMan.instance.SetForceEnvironment("Clear");
            }
            bool host =ZNet.instance != null && ZNet.instance.IsServer();
            if (host && ZoneSystem.instance != null) ZoneSystem.instance.SetGlobalKey(GlobalKeys.NoBuildCost);
            Vector3 p = __instance.transform.position;
            float h = WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(p.x + 37f, p.z - 53f) : -1f;
            Plugin.Log.LogInfo(MinLab.T + "MINLAB_IN devcommands=" + Terminal.m_cheat + " host=" + host +
                               " pos=(" + p.x.ToString("F0") + "," + p.y.ToString("F1") + "," + p.z.ToString("F0") + ")" +
                               " ground=" + h.ToString("F1") + " biome=" + (WorldGenerator.instance != null ? WorldGenerator.instance.GetBiome(p).ToString() : "?") +
                               " nobuildcost=" + (ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey(GlobalKeys.NoBuildCost)));
        }
    }
}
