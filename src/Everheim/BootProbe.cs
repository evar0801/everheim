using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 起動の台本（検証専用・既定は無効・2026-11-23）。
    ///
    /// 作者の言葉:「こういう確認ができない時さ、ほかの判定方法ってないの？成否の判定基準を素早くこなせたら最強だよね？」「作って」
    ///
    /// 複製の専用サーバーが起動したついでに、名前を並べた台本を順に走らせ、1つごとに
    /// `[Everheim/起動の台本] PASS|FAIL <名前>: …` を1行出す。最後の行は英字の目印 `BOOT_PROBE_END`。
    /// 動かす道具は `tools/boot_probe.py`（cfg を書き、verify_boot.ps1 で起動し、元へ戻して合否を数える）。
    ///
    /// 台本の決まり: わざと壊した条件（修正を切った状態）でも1回走らせ、そちらでは違う結果になることを確かめる。
    /// 両方で同じ結果なら、その台本は何も測っていない（FAIL にする）。
    /// </summary>
    internal static class BootProbeConfig
    {
        public const string Section = "96_BootProbe";

        public static ConfigEntry<string> Scenarios;

        public static void Bind(ConfigFile config)
        {
            Scenarios = config.Bind(Section, "Scenarios", "",
                "🔴 検証用。専用サーバーの起動のついでに走らせる台本の名前（カンマ区切り）。空なら何もしない。" +
                "今ある台本: drop_stacking（敵の落とし物が1つの山にまとまるか）・star_health（星の体力が2乗で増えるか）・spawn_roll（星0で湧いた敵にも星の抽選が回るか）・chest_loot（宝箱にお金が3倍の幅で必ず入り、外した品が入らないか）・chest_epicloot（箱を開けたときに EpicLoot の表の品が入るか）・keen_summon_tear（KeenCombat の Primal Rally で呼んだドレイクに竜の涙を足さないか・P-195）。");
        }
    }

    internal static class BootProbe
    {
        public const string Tag = "[Everheim/起動の台本] ";
        private const string FinalMark = "BOOT_PROBE_END";   // 🔴 英字だけ（日本語は PowerShell へ渡る途中で化ける・2026-10-15）

        private enum Phase { Idle, Waiting, Done }
        private static Phase _phase = Phase.Idle;
        private static float _readyAt;
        private static bool _refSaved;
        private static Vector3 _origRef;
        private static GameObject _floor;

        // 原点の上空。地形の読み込みを待たず、落とした物が床の上に留まる。
        private static readonly Vector3 BasePos = new Vector3(0f, 300f, 0f);

        private static readonly Dictionary<string, Func<Vector3, Result>> Table =
            new Dictionary<string, Func<Vector3, Result>>(StringComparer.OrdinalIgnoreCase)
            {
                { "drop_stacking", DropStackingScenario.Run },
                { "star_health", BootProbeScenarios.StarHealth },
                { "spawn_roll", BootProbeScenarios.SpawnRollScenario },
                { "chest_loot", BootProbeScenarios.ChestLootScenario },
                { "chest_epicloot", BootProbeScenarios.ChestEpicLoot },
                { "keen_summon_tear", BootProbeScenarios.KeenSummonTear },
            };

        internal struct Result
        {
            public bool Pass;
            public string Detail;
            public Result(bool pass, string detail) { Pass = pass; Detail = detail; }
        }

        public static void OnSceneUpdate()
        {
            if (_phase == Phase.Done) return;
            try
            {
                if (BootProbeConfig.Scenarios == null || string.IsNullOrWhiteSpace(BootProbeConfig.Scenarios.Value)) { _phase = Phase.Done; return; }
                if (ZNet.instance == null) return;
                if (!ZNet.instance.IsDedicated())
                {
                    _phase = Phase.Done;
                    Plugin.Log.LogInfo(Tag + "専用サーバーではないので走らない。");
                    return;
                }
                if (_phase == Phase.Idle)
                {
                    if (!(ZNetScene.instance != null && ObjectDB.instance != null && ZDOMan.instance != null &&
                          ZoneSystem.instance != null && Game.instance != null)) return;
                    _readyAt = Time.realtimeSinceStartup;
                    _phase = Phase.Waiting;
                    Plugin.Log.LogInfo(Tag + "有効: " + BootProbeConfig.Scenarios.Value);
                    return;
                }
                // Waiting: 接続者のいない専用サーバーは基準位置が遠く、どのゾーンも読み込まれない（CombatProbe と同じ手当て）
                float waited = Time.realtimeSinceStartup - _readyAt;
                if (waited < 3f) return;
                if (!_refSaved) { _refSaved = true; _origRef = ZNet.instance.GetReferencePosition(); }
                ZNet.instance.SetReferencePosition(BasePos);
                if (!ZoneSystem.instance.IsZoneLoaded(BasePos))
                {
                    if (waited > 180f) Finish(0, 0, "中止（ゾーンが読み込まれない）");
                    return;
                }
                _phase = Phase.Done;   // 🔴 走らせる前に進める（途中で落ちても2回目は走らない）
                RunAll();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError(Tag + "中止: " + e);
                Finish(0, 1, "中止（例外）");
            }
        }

        /// <summary>Game.FixedUpdate の後置きから。待っている間、基準位置を毎フレーム押さえる（どこかが毎フレーム戻すため。CombatProbe と同じ）。</summary>
        public static void HoldReference()
        {
            if (_phase == Phase.Waiting && _refSaved && ZNet.instance != null)
                ZNet.instance.SetReferencePosition(BasePos);
        }

        private static void RunAll()
        {
            MakeFloor();
            int pass = 0, fail = 0;
            foreach (string raw in BootProbeConfig.Scenarios.Value.Split(','))
            {
                string name = raw.Trim();
                if (name.Length == 0) continue;
                Result r;
                if (!Table.TryGetValue(name, out Func<Vector3, Result> run))
                    r = new Result(false, "そういう台本は無い");
                else
                {
                    try { r = run(BasePos + Vector3.up * 1f); }
                    catch (Exception e) { r = new Result(false, "例外: " + e.GetType().Name + " " + e.Message); }
                }
                if (r.Pass) pass++; else fail++;
                Plugin.Log.LogInfo(Tag + (r.Pass ? "PASS " : "FAIL ") + name + ": " + r.Detail);
            }
            Finish(pass, fail, "終了");
        }

        private static void MakeFloor()
        {
            _floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _floor.name = "EverheimBootProbeFloor";
            int layer = LayerMask.NameToLayer("static_solid");
            if (layer >= 0) _floor.layer = layer;
            _floor.transform.position = BasePos + Vector3.down * 0.5f;
            _floor.transform.localScale = new Vector3(40f, 1f, 40f);
        }

        private static void Finish(int pass, int fail, string why)
        {
            _phase = Phase.Done;
            if (_floor != null) UnityEngine.Object.Destroy(_floor);
            if (_refSaved && ZNet.instance != null) ZNet.instance.SetReferencePosition(_origRef);
            Plugin.Log.LogInfo(Tag + $"{why} PASS={pass} FAIL={fail} " + FinalMark);
        }

        // ---- 台本が使う小道具

        /// <summary>中心から半径 r の中にある、名前が prefab と同じ ItemDrop を集める。</summary>
        internal static List<ItemDrop> ItemsNear(string prefabName, Vector3 center, float r)
        {
            var list = new List<ItemDrop>();
            foreach (ItemDrop d in UnityEngine.Object.FindObjectsOfType<ItemDrop>())
            {
                if (d == null) continue;
                string n = d.gameObject.name;
                if (!n.StartsWith(prefabName, StringComparison.Ordinal)) continue;
                if (n.Length > prefabName.Length && n[prefabName.Length] != '(') continue;
                if ((d.transform.position - center).sqrMagnitude > r * r) continue;
                list.Add(d);
            }
            return list;
        }

        internal static void DestroyAll(List<ItemDrop> items)
        {
            foreach (ItemDrop d in items)
            {
                if (d == null) continue;
                ZNetView nv = d.GetComponent<ZNetView>();
                if (nv != null && nv.IsValid()) ZNetScene.instance.Destroy(d.gameObject);
                else UnityEngine.Object.Destroy(d.gameObject);
            }
        }
    }

    /// <summary>
    /// 台本 drop_stacking: 敵の落とし物をまとめる修正（DropStacking.cs・69_DropStacking）が効いているか。
    /// バニラの CharacterDrop.DropItems をそのまま呼び、出た物体の数を数える。
    /// 修正を切った状態（わざと壊す）では1個ずつの物体になり、入れた状態では最大スタックごとの山になることを両方見る。
    /// </summary>
    internal static class DropStackingScenario
    {
        private static readonly (string prefab, int amount)[] Drops = { ("Coins", 300), ("Wood", 120) };

        public static BootProbe.Result Run(Vector3 at)
        {
            if (DropStackingConfig.Enabled == null) return new BootProbe.Result(false, "69_DropStacking が読み込まれていない");
            var list = new List<KeyValuePair<GameObject, int>>();
            int units = 0, wantPiles = 0;
            var maxes = new List<string>();
            foreach (var (name, amount) in Drops)
            {
                GameObject p = ObjectDB.instance.GetItemPrefab(name);
                if (p == null) return new BootProbe.Result(false, "品が無い: " + name);
                int max = Mathf.Max(1, p.GetComponent<ItemDrop>().m_itemData.m_shared.m_maxStackSize);
                list.Add(new KeyValuePair<GameObject, int>(p, amount));
                units += amount;
                wantPiles += (amount + max - 1) / max;
                maxes.Add($"{name}×{amount}(最大{max})");
            }

            bool orig = DropStackingConfig.Enabled.Value;
            try
            {
                Count off = Drop(list, at, false);
                Count on = Drop(list, at + new Vector3(10f, 0f, 0f), true);
                bool offOk = off.Objects == units;                       // 修正なし＝1個ずつ（台本が本当に違いを測れている）
                bool onOk = on.Objects == wantPiles && on.Stacks == units; // 修正あり＝山の数どおり・総数は変わらない
                string d = $"落とした {string.Join(" ", maxes)}／" +
                           $"修正なし: 物体 {off.Objects}（期待 {units}）・{off.Ms:0.0}ms／" +
                           $"修正あり: 物体 {on.Objects}（期待 {wantPiles}）・個数の合計 {on.Stacks}（期待 {units}）・{on.Ms:0.0}ms";
                if (!offOk) d += "／🔴 修正なしでも数が変わらない＝この台本は違いを測れていない";
                return new BootProbe.Result(offOk && onOk, d);
            }
            finally
            {
                DropStackingConfig.Enabled.Value = orig;
            }
        }

        private struct Count { public int Objects; public int Stacks; public double Ms; }

        private static Count Drop(List<KeyValuePair<GameObject, int>> src, Vector3 at, bool enabled)
        {
            DropStackingConfig.Enabled.Value = enabled;
            var copy = new List<KeyValuePair<GameObject, int>>(src);   // 前置きが drops を差し替えるので毎回写す
            var sw = Stopwatch.StartNew();
            CharacterDrop.DropItems(copy, at, 0.5f, false);
            sw.Stop();
            var c = new Count { Ms = sw.Elapsed.TotalMilliseconds };
            var found = new List<ItemDrop>();
            foreach (var (name, _) in Drops) found.AddRange(BootProbe.ItemsNear(name, at, 4f));
            foreach (ItemDrop d in found) { c.Objects++; c.Stacks += d.m_itemData.m_stack; }
            BootProbe.DestroyAll(found);
            return c;
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_BootProbe
    {
        private static void Postfix() => BootProbe.OnSceneUpdate();
    }

    [HarmonyPatch(typeof(Game), "FixedUpdate")]
    public static class Game_FixedUpdate_BootProbe
    {
        private static void Postfix() => BootProbe.HoldReference();
    }
}
