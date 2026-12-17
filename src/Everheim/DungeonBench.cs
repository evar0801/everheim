using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **プレイヤー無しで実測を取るためのベンチ**（検証専用。既定は無効）。
    ///
    /// なぜ要るか:
    ///   ダンジョンの中身は `DungeonGenerator::Generate` が走らないと決まらず、それが走るのは
    ///   **ゾーンがロードされたとき**。専用サーバーは**プレイヤーが近づいたゾーンしかロードしない**ので、
    ///   ただ起動しただけでは `DungeonDiagnostics` のログが1行も出ない。
    ///   ⇒ **こちらからゾーンを生成しに行く。** これで「実機でワールドを歩き回る」作業が要らなくなる。
    ///
    /// 何をするか:
    ///   1. ワールドのロケーション一覧（`ZoneSystem::m_locationInstances` は **Public**）を取る
    ///   2. そのうち指定数のゾーンを `SpawnZone` で順に生成する（1個ごとにフレームを跨ぐ）
    ///   3. 生成の副作用として `DungeonGenerator.Generate` / `Container.Awake` / `MineRock5.Awake` が走り、
    ///      `DungeonDiagnostics` の `[Everheim/diag]` 行が出る
    ///
    /// 🔴 **これは検証用の使い捨て環境でだけ回すもの。**
    ///   既定 0（無効）。実運用のサーバーで有効にすると、**遊んでいない土地まで生成されて**
    ///   セーブが膨らみ、起動も重くなる。終わったら 0 へ戻す。
    ///
    /// 実測で確認した足場:
    ///   ZoneSystem::m_locationInstances Dictionary&lt;Vector2s, LocationInstance&gt; : **Public**
    ///   LocationInstance::m_position    Vector3   : Public
    ///   LocationInstance::m_location    ZoneLocation : Public（`m_prefabName` が Public）
    ///   ZoneSystem::GetZone(Vector3)    Vector2s  : **Public, Static**
    ///   ZoneSystem::IsZoneLoaded(Vector2s) Boolean : Public
    ///   ZoneSystem::SpawnZone(Vector2s, SpawnMode, out GameObject) : Private ← ここだけ reflection
    ///   ZoneSystem::GenerateLocationsIfNeeded() : Public
    /// </summary>
    internal static class DungeonBenchConfig
    {
        public static ConfigEntry<int> ZoneCount;
        public static ConfigEntry<float> StartDelaySeconds;
        public static ConfigEntry<int> ZonesPerFrame;
        public static ConfigEntry<int> RetryFrames;
        public static ConfigEntry<string> NameFilter;

        public static void Bind(ConfigFile config)
        {
            ZoneCount = config.Bind(
                DungeonDiagnosticsConfig.Section, "BenchZoneCount", 0,
                new ConfigDescription(
                    "🔴 **検証用。既定 0（無効）。**\n" +
                    "起動後、ロケーションのあるゾーンをこの数だけ強制生成して実測ログを取る。\n" +
                    "プレイヤーが居なくてもダンジョンの規模と宝箱の中身が分かる＝**実機で歩き回らなくて済む**。\n" +
                    "🔴 実運用のサーバーで有効にしない（遊んでいない土地まで生成され、セーブが膨らむ）。",
                    new AcceptableValueRange<int>(0, 2000)));

            StartDelaySeconds = config.Bind(
                DungeonDiagnosticsConfig.Section, "BenchStartDelaySeconds", 15f,
                new ConfigDescription(
                    "ベンチを始めるまでの待ち時間（秒）。ワールドの読み込みとロケーション配置の完了を待つ。",
                    new AcceptableValueRange<float>(0f, 300f)));

            RetryFrames = config.Bind(
                DungeonDiagnosticsConfig.Section, "BenchRetryFrames", 120,
                new ConfigDescription(
                    "1ゾーンあたり、地形の準備ができるまで何フレーム粘るか。\n" +
                    "🔴 `ZoneSystem.SpawnZone` は **`HeightmapBuilder.IsTerrainReady` が false なら即 false を返す**" +
                    "（地形は別スレッドで非同期にビルドされる）。1回で諦めると1件も生成できない。",
                    new AcceptableValueRange<int>(1, 1000)));

            NameFilter = config.Bind(
                DungeonDiagnosticsConfig.Section, "BenchNameFilter", "",
                "対象にするロケーション名の部分一致（`,` 区切り）。空なら全部。\n" +
                "🔴 素直に拾うと**木や岩ばかり当たってダンジョンが数件しか出ない**（実測: 45件中5件）。\n" +
                "`Crypt,Cave,Mine,Ruin,Village,Camp,Tower` のように指定すると、狙って測れる。");

            ZonesPerFrame = config.Bind(
                DungeonDiagnosticsConfig.Section, "BenchZonesPerFrame", 1,
                new ConfigDescription(
                    "1フレームで生成するゾーン数。増やすと速いが、サーバーが固まる時間が延びる。",
                    new AcceptableValueRange<int>(1, 20)));
        }
    }

    [HarmonyPatch(typeof(ZoneSystem), "Start")]
    public static class ZoneSystem_Start_Bench
    {
        private static void Postfix(ZoneSystem __instance)
        {
            try
            {
                if (DungeonBenchConfig.ZoneCount == null || DungeonBenchConfig.ZoneCount.Value <= 0)
                    return;

                ZNet znet = ZNet.instance;
                if (znet == null || !znet.IsServer())
                {
                    Plugin.Log.LogWarning("[Everheim/bench] サーバーではないので、ベンチは走らせない。");
                    return;
                }

                __instance.StartCoroutine(DungeonBench.Run(__instance));
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Everheim/bench] 起動に失敗した: {e}");
            }
        }
    }

    internal static class DungeonBench
    {
        public static IEnumerator Run(ZoneSystem zs)
        {
            float delay = DungeonBenchConfig.StartDelaySeconds.Value;
            Plugin.Log.LogInfo($"[Everheim/bench] {delay} 秒後にゾーンの強制生成を始める。");
            yield return new WaitForSeconds(delay);

            // ロケーションの配置がまだなら、ここで走らせる（Public）。
            zs.GenerateLocationsIfNeeded();
            yield return null;

            MethodInfo spawnZone = AccessTools.Method(typeof(ZoneSystem), "SpawnZone");
            if (spawnZone == null)
            {
                Plugin.Log.LogError("[Everheim/bench] ZoneSystem.SpawnZone が見つからない。中止する。");
                yield break;
            }

            // m_locationInstances は Public。位置だけ取り出して、ゾーン単位に潰す。
            // 🔴 素直に先頭から取ると **同じ種類のダンジョンばかり**になる（実測: 40件が全部 SunkenCrypt）。
            // prefab 名でまとめてから1件ずつ回して拾う（round-robin）ことで、種類の偏りを消す。
            var byName = new Dictionary<string, List<Vector3>>();
            if (zs.m_locationInstances != null)
            {
                foreach (var kv in zs.m_locationInstances)
                {
                    ZoneSystem.LocationInstance inst = kv.Value;
                    string name = inst.m_location != null && inst.m_location.m_prefabName != null
                        ? inst.m_location.m_prefabName
                        : "(unknown)";

                    List<Vector3> list;
                    if (!byName.TryGetValue(name, out list))
                    {
                        list = new List<Vector3>();
                        byName[name] = list;
                    }
                    list.Add(inst.m_position);
                }
            }

            // 名前フィルタ（空なら素通し）。
            string rawFilter = DungeonBenchConfig.NameFilter != null ? DungeonBenchConfig.NameFilter.Value : "";
            string[] filters = string.IsNullOrEmpty(rawFilter)
                ? new string[0]
                : rawFilter.Split(',');

            if (filters.Length > 0)
            {
                var kept = new Dictionary<string, List<Vector3>>();
                foreach (var kv in byName)
                {
                    for (int f = 0; f < filters.Length; f++)
                    {
                        string needle = filters[f].Trim();
                        if (needle.Length == 0)
                            continue;
                        if (kv.Key.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            kept[kv.Key] = kv.Value;
                            break;
                        }
                    }
                }
                byName = kept;
                Plugin.Log.LogInfo($"[Everheim/bench] 名前フィルタ '{rawFilter}' で {byName.Count} 種類に絞った。");
            }

            var targets = new List<KeyValuePair<string, Vector3>>();
            var names = new List<string>(byName.Keys);
            names.Sort(StringComparer.Ordinal);
            for (int round = 0; ; round++)
            {
                bool any = false;
                for (int n = 0; n < names.Count; n++)
                {
                    List<Vector3> list = byName[names[n]];
                    if (round >= list.Count)
                        continue;
                    targets.Add(new KeyValuePair<string, Vector3>(names[n], list[round]));
                    any = true;
                }
                if (!any)
                    break;
            }

            // 試作（poc/deep-dungeon）: 深層の端の転移の検証で、段階の違うダンジョンが近い組を先に生成する
            if (DeepDungeonConfig.EdgeBench != null && DeepDungeonConfig.EdgeBench.Value)
                targets.InsertRange(0, DeepEdge.PairSites(3));

            // 🔴 ロケーション名の一覧を出す。
            // prefab 名が分からないものを狙って測るには、まず「どんな名前があるか」が要る
            // （霧の地の地上構造物や、灰の地のモルゲン洞窟など・[V-063]）。
            {
                var allNames = new List<string>(byName.Keys);
                allNames.Sort(StringComparer.Ordinal);
                var sb = new StringBuilder();
                for (int i = 0; i < allNames.Count; i++)
                {
                    if (sb.Length > 0) sb.Append(", ");
                    sb.Append(allNames[i]).Append("x").Append(byName[allNames[i]].Count);

                    // 1行が長くなりすぎないよう、適当なところで折る。
                    if (sb.Length > 900)
                    {
                        Plugin.Log.LogInfo($"[Everheim/bench] locations: {sb}");
                        sb.Length = 0;
                    }
                }
                if (sb.Length > 0)
                    Plugin.Log.LogInfo($"[Everheim/bench] locations: {sb}");
            }

            int want = DungeonBenchConfig.ZoneCount.Value;
            int perFrame = Mathf.Max(1, DungeonBenchConfig.ZonesPerFrame.Value);
            int retryFrames = Mathf.Max(1, DungeonBenchConfig.RetryFrames.Value);

            Plugin.Log.LogInfo(
                $"[Everheim/bench] ロケーション {targets.Count} 件（{names.Count} 種類）のうち、" +
                $"種類を1件ずつ回りながら {want} 件のゾーンを生成する。");

            int done = 0;
            int failed = 0;
            int inFrame = 0;
            var doneByName = new Dictionary<string, int>();
            var failedByName = new Dictionary<string, int>();

            for (int i = 0; i < targets.Count && done < want; i++)
            {
                Vector3 pos = targets[i].Value;
                var zoneId = ZoneSystem.GetZone(pos);

                if (zs.IsZoneLoaded(zoneId))
                    continue;

                // 🔴 SpawnZone は地形が非同期ビルド中だと false を返す（IsTerrainReady）。
                // 1回で諦めると1件も通らないので、準備ができるまで数フレーム粘る。
                bool ok = false;
                int attempt = 0;
                while (attempt < retryFrames && !ok)
                {
                    object[] args = new object[] { zoneId, ZoneSystem.SpawnMode.Full, null };
                    try
                    {
                        ok = (bool)spawnZone.Invoke(zs, args);
                    }
                    catch (Exception e)
                    {
                        Plugin.Log.LogWarning(
                            $"[Everheim/bench] {targets[i].Key} の生成で例外: {e.InnerException?.Message ?? e.Message}");
                        break;
                    }

                    if (ok)
                        break;

                    attempt++;
                    yield return null;   // 地形ビルドを1フレーム進ませる
                }

                if (ok)
                {
                    done++;
                    int dc;
                    doneByName.TryGetValue(targets[i].Key, out dc);
                    doneByName[targets[i].Key] = dc + 1;
                    inFrame++;
                    if (inFrame >= perFrame)
                    {
                        inFrame = 0;
                        yield return null;
                    }
                }
                else
                {
                    failed++;
                    // 🔴 どの種類が取れなかったのかを残す。
                    // 「50件生成したのに狙った構造物が1つも出ない」ときの手掛かりになる。
                    int c;
                    failedByName.TryGetValue(targets[i].Key, out c);
                    failedByName[targets[i].Key] = c + 1;
                }

                if (done > 0 && done % 50 == 0)
                    Plugin.Log.LogInfo($"[Everheim/bench] {done}/{want} 生成済み（失敗 {failed}）。");
            }

            Plugin.Log.LogInfo(
                $"[Everheim/bench] 完了。生成 {done} 件 / 失敗 {failed} 件。" +
                "ここまでに出た [Everheim/diag] の行が実測値。");

            // 種類ごとの成否。狙った構造物が取れなかったときに、これが手掛かりになる。
            var seen = new List<string>(doneByName.Keys);
            foreach (var k in failedByName.Keys)
                if (!seen.Contains(k)) seen.Add(k);
            seen.Sort(StringComparer.Ordinal);

            var report = new StringBuilder();
            for (int i = 0; i < seen.Count; i++)
            {
                int d, f;
                doneByName.TryGetValue(seen[i], out d);
                failedByName.TryGetValue(seen[i], out f);
                if (report.Length > 0) report.Append(", ");
                report.Append(seen[i]).Append(" ok=").Append(d).Append(" ng=").Append(f);
            }
            if (report.Length > 0)
                Plugin.Log.LogInfo($"[Everheim/bench] 種類ごとの成否: {report}");
        }
    }
}
