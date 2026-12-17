using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// release の後、専用サーバーが起き上がったときに、ワールドにある生成済みの埋葬室（黒い森の墓所）と沈んだ墓を全部、1回だけ作り直す（2026-11-24）。
    ///
    /// 作者の言葉:「ダンジョンの直しは、つぎのreleaseですべての埋葬室・沈んだ墓ダンジョンを再構築しよう。」
    ///
    /// 作り:
    ///   ・1回だけ: cfg の `[297_DeepDungeon] RebuildAllToken`（空なら何もしない）と、サーバーの記録
    ///     （BepInEx/config/Everheim/deep_rebuild_&lt;ワールド名&gt;.txt）を比べ、違うときだけ走らせて記録を書く。同じ印で再起動しても2回目は走らない。印を変えればまた1回。
    ///   ・🔴 墓はゾーンが読み込まれている間しか実体（DungeonGenerator）が無いので、起き上がったその場で全部を作り直すことはできない。
    ///     そこでサーバーの全部の ZDO（GetAllZDOsWithPrefabIterative・見回り1回に1区切りずつ＝固まらない）から生成器を探し、
    ///     部屋のある墓へ「1層目の印・古い日・初回の作り直し待ち（evh_dd_conv）」を付ける。誰かが近づいて読み込まれると、
    ///     見回りが日の古い層として作り直す（中に人がいる間は待ち、出たら作り直す＝V-633 と同じ道）。墓石は地上の入口へ移り、中に置いた物は消える（作者了承済み）。
    ///   ・空の上の2層目以降の ZDO は、古い日にするだけ（次に読み込まれたとき、誰もいなければ消え、下り口に着いたら作り直される）。
    ///   ・ヒルディルの墓（黒い森の墓所と同じ生成器）は、場所の名前で除く（DeepDungeon.Target と同じ）。
    ///   ・まだ部屋の無い墓（これから生成される）は飛ばす（生成の後置きが深層の印を付ける）。
    /// </summary>
    internal static class DeepRebuild
    {
        internal const string Tag = "[Everheim/深層・全部作り直し]";
        private static bool _checked, _running;
        private static string _token = "";
        private static readonly List<string> Prefabs = new List<string>();
        private static int _prefabIdx, _sectorIdx;
        private static readonly List<ZDO> Found = new List<ZDO>();
        internal static int Marked, Layers, Hildir, NotYet, Already;

        internal static string RecordPath()
        {
            string world = ZNet.instance != null ? ZNet.instance.GetWorldName() : "world";
            foreach (char c in Path.GetInvalidFileNameChars()) world = world.Replace(c, '_');
            return Path.Combine(BepInEx.Paths.ConfigPath, "Everheim", "deep_rebuild_" + world + ".txt");
        }

        /// <summary>見回り（サーバー）から毎回呼ぶ。最初の1回で印を比べ、走らせるなら1区切りずつ進める。</summary>
        internal static void Tick()
        {
            if (!_checked) Begin();
            if (!_running) return;
            var sw = System.Diagnostics.Stopwatch.StartNew();   // 見回り1回（1秒おき）に 4ms まで＝サーバーが固まらない
            do Step(); while (_running && sw.ElapsedMilliseconds < 4);
        }

        private static void Begin()
        {
            if (ZDOMan.instance == null || ZNetScene.instance == null || ZoneSystem.instance == null || EnvMan.instance == null) return;
            _checked = true;
            _token = (DeepDungeonConfig.RebuildAllToken?.Value ?? "").Trim();
            if (_token.Length == 0) return;
            string path = RecordPath(), done = "";
            try { if (File.Exists(path)) done = File.ReadAllText(path).Trim(); } catch (Exception) { }
            if (done == _token) { Plugin.Log.LogInfo($"{Tag} 印 {_token} は済んでいる（{path}）。今回は走らせない"); return; }
            Prefabs.Clear();
            foreach (GameObject go in ZNetScene.instance.m_prefabs)
            {
                if (go == null || go.GetComponent<DungeonGenerator>() == null || ExcludedName(go.name)) continue;   // DG_Hildir_ForestCrypt など
                foreach (string w in (DeepDungeonConfig.LocationWords.Value ?? "").Split(','))
                    if (w.Trim().Length > 0 && go.name.IndexOf(w.Trim(), StringComparison.OrdinalIgnoreCase) >= 0) { Prefabs.Add(go.name); break; }
            }
            _prefabIdx = 0; _sectorIdx = 0; Found.Clear();
            Marked = Layers = Hildir = NotYet = Already = 0;
            _running = Prefabs.Count > 0;
            Plugin.Log.LogInfo($"{Tag} 新しい印 {_token}（前 {(done.Length > 0 ? done : "なし")}）。生成器 {string.Join(",", Prefabs)} の墓を全部、次に読み込まれたときに作り直す印を付け始める");
        }

        private static void Step()
        {
            if (_prefabIdx >= Prefabs.Count) { Finish(); return; }
            Found.Clear();
            bool end = ZDOMan.instance.GetAllZDOsWithPrefabIterative(Prefabs[_prefabIdx], Found, ref _sectorIdx);
            int today = DeepDungeon.Today();
            foreach (ZDO z in Found)
            {
                if (z == null || !z.IsValid()) continue;
                int layer = z.GetInt("evh_dd_layer", 0);
                if (layer > 1) { z.Set("evh_dd_day", today - 1); Layers++; continue; }
                if (Excluded(z.GetPosition())) { Hildir++; continue; }
                if (z.GetByteArray(ZDOVars.s_roomData, null) == null) { NotYet++; continue; }
                if (layer == 1 && z.GetInt(DeepDungeon.KConv, 0) == 1) { Already++; continue; }
                if (layer <= 0) z.Set("evh_dd_layer", 1);   // 種は作り直しが生成器の種（DungeonGenerator.GetSeed）から取る
                z.Set("evh_dd_day", today - 1);
                z.Set(DeepDungeon.KConv, 1);
                Marked++;
            }
            if (end) { _prefabIdx++; _sectorIdx = 0; }
        }

        internal static bool ExcludedName(string name)
        {
            foreach (string w in (DeepDungeonConfig.EdgeExclude.Value ?? "").Split(','))
                if (w.Trim().Length > 0 && name.IndexOf(w.Trim(), StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static bool Excluded(Vector3 pos)
        {
            if (ZoneSystem.instance.m_locationInstances == null || !ZoneSystem.instance.m_locationInstances.TryGetValue(ZoneSystem.GetZone(pos), out var li)) return false;
            string loc = li.m_location?.m_prefabName ?? "";
            foreach (string w in (DeepDungeonConfig.EdgeExclude.Value ?? "").Split(','))
                if (w.Trim().Length > 0 && loc.IndexOf(w.Trim(), StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static void Finish()
        {
            _running = false;
            string path = RecordPath();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, _token);
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag} 記録を書けなかった（次の起動でもう一度走る）: {e.Message}"); }
            // 今読み込まれている墓は、見回りの対象へ入れる（読み込み済みのものは Awake を通らないため）
            foreach (DungeonGenerator dg in UnityEngine.Object.FindObjectsOfType<DungeonGenerator>())
                if (dg != null && DeepDungeon.Target(dg) && DeepDungeon.LayerOf(dg) > 0) DeepDungeon.Live.Add(dg);
            Plugin.Log.LogInfo($"{Tag} 印 {_token}: 作り直す印を付けた墓 {Marked}・空の上の層を古い日に {Layers}・ヒルディルで飛ばした {Hildir}・まだ部屋の無い墓で飛ばした {NotYet}・前から作り直し待ち {Already}。" +
                               "どれも誰かが近づいて読み込まれたとき（中に人がいれば出た後）に作り直す。記録 " + path);
        }
    }
}
