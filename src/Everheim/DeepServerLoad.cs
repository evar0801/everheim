using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 専用サーバーに、人の近くの埋葬室・沈んだ墓の生成器（DungeonGenerator）だけを読み込ませる（2026-11-26）。
    ///
    /// 作者の言葉:「埋葬室のコードを徹底的にチェックして。埋葬室の端はどうなってる？しっかり円形になってる？その方向のダンジョンにワープするようになってる？沈んだ墓で同じ問題はない？」
    ///
    /// 見つけたこと（段B・専用サーバーの assembly_valheim を ilspycmd で読んだ）:
    ///   ・ZNetScene.CreateDestroyObjects は ZNet.GetReferencePosition() の周りの物しか実体にしない。専用サーバーではこの位置を誰も動かさない
    ///     （SetReferencePosition は手元のプレイヤーが呼ぶ）ので、世界の中心の周りしか実体ができない。
    ///   ・墓の生成もサーバーではゴースト（ZoneSystem.CreateGhostZones → SpawnZone(Ghost)）で、DeepDungeon.AfterGenerate は Full だけを見ている。
    ///   ⇒ 本番では、深層の見回り（DeepDungeon.Live）が墓を1つも持てず、1日ごとの作り直し・下り口・端の転移の口・箱の段が働いていなかった。
    ///     試験はどれも主のいる世界（手元のプレイヤーがいる）で回していたので出なかった。
    /// ここでやること（専用サーバーだけ）:
    ///   1秒ごとに、つながっている人の近くの区画から、深層の対象の生成器の ZDO を拾い、ZNetScene.CreateObjects へ渡す一覧に足す。
    ///   足した物は消す側（RemoveObjects）も同じ一覧を見るので、人が近くにいる間は実体が残る。読み込むのは生成器だけ
    ///   （部屋の形を並べるだけ。中の箱・敵・扉は別の ZDO なので実体にしない）。
    /// </summary>
    internal static class DeepServerLoad
    {
        internal const string Tag = "[Everheim/深層・サーバーで読み込む]";
        internal static readonly List<ZDO> Keep = new List<ZDO>();
        private static readonly HashSet<ZDO> KeepSet = new HashSet<ZDO>();
        private static readonly HashSet<int> Prefabs = new HashSet<int>();
        private static readonly List<ZDO> Tmp = new List<ZDO>();
        private static string _wordsRaw;
        private static float _next;
        private static int _lastCount = -1;
        private static readonly Dictionary<ZDO, float> Pinned = new Dictionary<ZDO, float>();

        internal static bool On => DeepDungeon.On && DeepDungeonConfig.ServerLoad != null && DeepDungeonConfig.ServerLoad.Value
                                   && ZNet.instance != null && ZNet.instance.IsDedicated();

        private static void EnsurePrefabs()
        {
            string raw = DeepDungeonConfig.LocationWords.Value ?? "";
            if (raw == _wordsRaw && Prefabs.Count > 0) return;
            _wordsRaw = raw;
            Prefabs.Clear();
            foreach (GameObject go in ZNetScene.instance.m_prefabs)
            {
                if (go == null || go.GetComponent<DungeonGenerator>() == null || DeepRebuild.ExcludedName(go.name)) continue;
                foreach (string w in raw.Split(','))
                    if (w.Trim().Length > 0 && go.name.IndexOf(w.Trim(), StringComparison.OrdinalIgnoreCase) >= 0) { Prefabs.Add(go.name.GetStableHashCode()); break; }
            }
            Plugin.Log.LogInfo($"{Tag} 対象の生成器 {Prefabs.Count} 種");
        }

        /// <summary>見回り（サーバー・1秒おき）から呼ぶ。</summary>
        internal static void Tick()
        {
            if (!On || ZDOMan.instance == null || ZNetScene.instance == null) { if (Keep.Count > 0) { Keep.Clear(); KeepSet.Clear(); } return; }
            if (Time.time < _next) return;
            _next = Time.time + 1f;
            EnsurePrefabs();
            Keep.Clear();
            KeepSet.Clear();
            SimulationDistance sd = ZNet.instance.GetSyncedSimulationDistance();
            foreach (ZNetPeer p in ZNet.instance.GetPeers())
            {
                if (p == null) continue;
                Tmp.Clear();
                ZDOMan.instance.FindSectorObjects(ZoneSystem.GetZone(p.m_refPos), sd, Tmp, null);
                foreach (ZDO z in Tmp)
                    if (z != null && z.IsValid() && Prefabs.Contains(z.GetPrefab()) && KeepSet.Add(z)) Keep.Add(z);
            }
            foreach (var kv in new List<KeyValuePair<ZDO, float>>(Pinned))
            {
                if (Time.time > kv.Value || kv.Key == null || !kv.Key.IsValid()) { Pinned.Remove(kv.Key); continue; }
                if (KeepSet.Add(kv.Key)) Keep.Add(kv.Key);
            }
            if (Keep.Count != _lastCount)
            {
                _lastCount = Keep.Count;
                Plugin.Log.LogInfo($"{Tag} 人の近くの墓の生成器 {Keep.Count} 個を読み込んでおく");
            }
        }

        /// <summary>今作った生成器（下の層）・転移の相手の生成器を、人が近くにいなくても seconds 秒は読み込んでおく。</summary>
        internal static void Add(ZDO z, float seconds = 30f)
        {
            if (z == null || !On) return;
            Pinned[z] = Time.time + seconds;
            if (KeepSet.Add(z)) Keep.Add(z);
        }

        /// <summary>地上の入口 target から水平 100m 以内にある、1層目（まだ深層でない墓も）の生成器の ZDO。</summary>
        internal static ZDO FindLayer1(Vector3 target)
        {
            if (ZDOMan.instance == null || ZNetScene.instance == null) return null;
            EnsurePrefabs();
            Tmp.Clear();
            ZDOMan.instance.FindSectorObjects(ZoneSystem.GetZone(target), ZNet.instance.GetSyncedSimulationDistance(), Tmp, null);
            ZDO best = null;
            float bd = 100f * 100f;
            foreach (ZDO z in Tmp)
            {
                if (z == null || !z.IsValid() || !Prefabs.Contains(z.GetPrefab()) || z.GetInt("evh_dd_layer", 0) > 1) continue;
                Vector3 p = z.GetPosition();
                float d = (p.x - target.x) * (p.x - target.x) + (p.z - target.z) * (p.z - target.z);
                if (d < bd) { bd = d; best = z; }
            }
            return best;
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "CreateObjects")]
    public static class DeepServerLoad_CreateObjects
    {
        private static void Prefix(List<ZDO> currentNearObjects)
        {
            try
            {
                if (DeepServerLoad.Keep.Count == 0 || currentNearObjects == null) return;
                foreach (ZDO z in DeepServerLoad.Keep)
                    if (z != null && z.IsValid() && !currentNearObjects.Contains(z)) currentNearObjects.Add(z);
            }
            catch (Exception e) { FirstN.Log("dd_srvload", 3, $"{DeepServerLoad.Tag} 一覧に足すところで落ちた: {e.Message}"); }
        }
    }
}
