using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 起動の台本のうち、星（40_CreatureLevels）と宝箱（265_ChestLoot）を確かめるもの（2026-11-23）。
    /// どれも「修正を切った状態」と「入れた状態」を同じ場で走らせ、結果が変わることまで見る。
    /// </summary>
    internal static class BootProbeScenarios
    {
        private const string Creature = "Greyling";

        private static Character SpawnCreature(Vector3 at)
        {
            GameObject p = ZNetScene.instance.GetPrefab(Creature);
            if (p == null) throw new InvalidOperationException("生き物が無い: " + Creature);
            return UnityEngine.Object.Instantiate(p, at, Quaternion.identity).GetComponent<Character>();
        }

        private static void Kill(Component c)
        {
            if (c == null) return;
            ZNetView nv = c.GetComponent<ZNetView>();
            if (nv != null && nv.IsValid()) ZNetScene.instance.Destroy(c.gameObject);
            else UnityEngine.Object.Destroy(c.gameObject);
        }

        private static string F(float v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

        // ------------------------------------------------------------------
        /// <summary>
        /// star_health（P-174）: ボス以外の最大HPが 基礎 × 2^星の数 になっているか。
        /// 修正なし＝HealthPowerBase を 0（足し算・星ごとに +100%）にした値と比べ、違うことまで見る。
        /// </summary>
        public static BootProbe.Result StarHealth(Vector3 at)
        {
            if (!CreatureLevels.Enabled) return new BootProbe.Result(false, "40_CreatureLevels が無効（CLLC が入っている？）");
            Character c = SpawnCreature(at);
            float origPow = CreatureLevelsConfig.HealthPowerBase.Value;
            try
            {
                const int level = 4;   // 星3
                float baseHp = c.GetMaxHealthBase();
                CreatureLevels.SuppressRoll = true;
                CreatureLevelsConfig.HealthPowerBase.Value = 0f;
                ServerConfig.PublishIfServer();   // 🔴 HP は配る値（hpPow）から読むので、cfg を変えたら出し直す（1回目はこれが無くて比べになっていなかった）
                c.SetLevel(level);
                float off = c.GetMaxHealth();
                CreatureLevelsConfig.HealthPowerBase.Value = origPow;
                ServerConfig.PublishIfServer();
                c.SetLevel(level);
                float on = c.GetMaxHealth();
                float wantOn = baseHp * Mathf.Pow(origPow, level - 1);
                float wantOff = baseHp * (1f + CreatureLevels.HealthPerStar * (level - 1));
                bool offOk = Mathf.Abs(off - wantOff) < 0.5f && Mathf.Abs(off - on) > 0.5f;
                bool onOk = Mathf.Abs(on - wantOn) < 0.5f;
                string d = $"{Creature} 星{level - 1}（基礎 {F(baseHp)}・2乗の底 {F(origPow)}）／修正なし（足し算）: 最大HP {F(off)}（期待 {F(wantOff)}）／" +
                           $"修正あり: 最大HP {F(on)}（期待 {F(wantOn)} ＝ ×{F(wantOn / baseHp)}）";
                if (Mathf.Abs(off - on) <= 0.5f) d += "／🔴 修正なしでも同じ値＝この台本は違いを測れていない";
                return new BootProbe.Result(offOk && onOk, d);
            }
            finally
            {
                CreatureLevels.SuppressRoll = false;
                if (CreatureLevelsConfig.HealthPowerBase.Value != origPow) { CreatureLevelsConfig.HealthPowerBase.Value = origPow; ServerConfig.PublishIfServer(); }
                Kill(c);
            }
        }

        // ------------------------------------------------------------------
        /// <summary>
        /// spawn_roll（P-159）: バニラで星0のまま湧いた敵にも、星5までの抽選が回るか。
        /// 湧かせる関数の差し込み（SpawnRoll.Begin/End）で囲んで N 体出したときと、囲まずに出したとき（バニラの星0の湧き方）を比べる。
        /// 期待する星付きの割合は、同じ抽選（RollLevel）を多数回まわして数える。
        /// 🔴 バニラの湧かせる関数そのもの（SpawnSystem.Spawn 等）は呼んでいない。そこに当たっていることは起動ログの段C。
        /// </summary>
        public static BootProbe.Result SpawnRollScenario(Vector3 at)
        {
            if (!CreatureLevels.Enabled) return new BootProbe.Result(false, "40_CreatureLevels が無効（CLLC が入っている？）");
            const int n = 150;
            int offStar = Spawn(at, n, false, out int offSet);
            int onStar = Spawn(at, n, true, out int onSet);

            Character probe = SpawnCreature(at);
            int trials = 20000, hit = 0;
            try { for (int i = 0; i < trials; i++) if (CreatureLevels.RollLevel(probe) > 1) hit++; }
            finally { Kill(probe); }
            double p = (double)hit / trials;
            double mean = n * p, sd = Math.Sqrt(n * p * (1 - p));
            bool offOk = offStar == 0;
            bool onOk = onSet == n && (p == 0 ? onStar == 0 : onStar > 0 && Math.Abs(onStar - mean) <= 4 * sd + 1);
            string d = $"{Creature}×{n}（世界レベル {Game.m_worldLevel}・抽選の星付き率 {p * 100:0.0}%）／" +
                       $"囲まない（バニラ）: 星付き {offStar}・星が書かれた {offSet}／" +
                       $"囲む（修正）: 星付き {onStar}（期待 {mean:0.0} ± {4 * sd:0.0}）・星が書かれた {onSet}（期待 {n}）";
            if (p == 0) d += "／🔴 今の世界レベルの表は星付き 0%（違いが出ない）";
            return new BootProbe.Result(offOk && onOk && p > 0, d);
        }

        private static int Spawn(Vector3 at, int n, bool wrap, out int levelSet)
        {
            var list = new List<Character>();
            int star = 0; levelSet = 0;
            try
            {
                if (wrap) SpawnRoll.Begin();
                try
                {
                    for (int i = 0; i < n; i++)
                        list.Add(SpawnCreature(at + new Vector3((i % 15) * 1.2f - 9f, 0f, (i / 15) * 1.2f - 6f)));
                }
                finally { if (wrap) SpawnRoll.End(); }
                foreach (Character c in list)
                {
                    if (c == null) continue;
                    if (c.GetLevel() > 1) star++;
                    ZNetView nv = c.GetComponent<ZNetView>();
                    if (nv != null && nv.IsValid() && nv.GetZDO().GetInt(ZDOVars.s_level, -1) != -1) levelSet++;
                }
            }
            finally { foreach (Character c in list) Kill(c); }
            return star;
        }

        // ------------------------------------------------------------------
        private static readonly string[] Cut = { "ArrowWood", "ArrowFlint", "Feathers", "Flint", "Torch", "LeatherScraps", "DeerHide", "Club", "Raspberry", "Blueberries", "Mushroom" };

        /// <summary>
        /// chest_loot（P-089）: バニラの宝箱に、お金が元の幅 × CoinMult で必ず入り、外した品（矢・羽・松明…）が入らないか。
        /// 修正なし＝265_ChestLoot.Enabled を切って同じ数の箱を開けたとき（表からお金は外れているので、お金が入らない）と比べる。
        /// </summary>
        public static BootProbe.Result ChestLootScenario(Vector3 at)
        {
            var coins = (Dictionary<string, Vector2Int>)AccessTools.Field(typeof(ChestLoot), "_coins").GetValue(null);
            if (coins == null || coins.Count == 0) return new BootProbe.Result(false, "宝箱の表を絞っていない（265_ChestLoot の Rewrite が走っていない）");
            string chest = coins.ContainsKey("TreasureChest_meadows") ? "TreasureChest_meadows" : coins.Keys.First(k => coins[k].y > 0);
            Vector2Int r = coins[chest];
            float mult = ServerConfig.GetFloat("clCoin", ChestLootConfig.CoinMult.Value);
            int lo = Mathf.RoundToInt(r.x * mult), hi = Mathf.RoundToInt(r.y * mult);
            const int n = 20;
            bool orig = ChestLootConfig.Enabled.Value;
            try
            {
                ChestLootConfig.Enabled.Value = false;
                Open(chest, at, n, out int offCoinChests, out _, out _, out _);
                ChestLootConfig.Enabled.Value = orig;
                Open(chest, at, n, out int onCoinChests, out int inRange, out var seen, out var bad);
                bool offOk = offCoinChests == 0;
                bool onOk = onCoinChests == n && inRange == n && bad.Count == 0;
                string d = $"{chest}×{n}（元のお金 {r.x}-{r.y} × {F(mult)} ＝ {lo}-{hi}）／修正なし: お金の入った箱 {offCoinChests}／" +
                           $"修正あり: お金の入った箱 {onCoinChests}・幅の中 {inRange}（期待 {n}）・外した品 {bad.Count} 種" +
                           (bad.Count > 0 ? "［" + string.Join(",", bad) + "］" : "") + "／入っていた品: " + string.Join(",", seen.OrderByDescending(kv => kv.Value).Select(kv => kv.Key + "×" + kv.Value));
                return new BootProbe.Result(offOk && onOk, d);
            }
            finally { ChestLootConfig.Enabled.Value = orig; }
        }

        private static void Open(string chest, Vector3 at, int n, out int coinChests, out int inRange,
                                 out Dictionary<string, int> seen, out List<string> bad)
        {
            coinChests = 0; inRange = 0;
            seen = new Dictionary<string, int>();
            bad = new List<string>();
            GameObject prefab = ZNetScene.instance.GetPrefab(chest);
            Vector2Int r = ((Dictionary<string, Vector2Int>)AccessTools.Field(typeof(ChestLoot), "_coins").GetValue(null))[chest];
            float mult = ServerConfig.GetFloat("clCoin", ChestLootConfig.CoinMult.Value);
            int lo = Mathf.RoundToInt(r.x * mult), hi = Mathf.RoundToInt(r.y * mult);
            var add = AccessTools.Method(typeof(Container), "AddDefaultItems");
            for (int i = 0; i < n; i++)
            {
                GameObject go = UnityEngine.Object.Instantiate(prefab, at + new Vector3(i * 1.5f - 15f, 0f, 8f), Quaternion.identity);
                Container c = go.GetComponent<Container>();
                try
                {
                    ZNetView nv = go.GetComponent<ZNetView>();
                    // バニラは持ち主の Awake で1回だけ中身を入れる。入っていなければここで1回だけ呼ぶ。
                    if (nv != null && nv.IsValid() && !nv.GetZDO().GetBool(ZDOVars.s_addedDefaultItems) && c.GetInventory().NrOfItems() == 0)
                        add.Invoke(c, null);
                    int money = 0;
                    foreach (ItemDrop.ItemData it in c.GetInventory().GetAllItems())
                    {
                        string name = it.m_dropPrefab != null ? it.m_dropPrefab.name : it.m_shared.m_name;
                        if (name == "Coins") { money += it.m_stack; continue; }
                        seen[name] = (seen.TryGetValue(name, out int k) ? k : 0) + 1;
                        if (Cut.Contains(name) && !bad.Contains(name)) bad.Add(name);
                    }
                    if (money > 0) coinChests++;
                    if (money >= lo && money <= hi) inRange++;
                }
                finally { Kill(c); }
            }
        }

        // ------------------------------------------------------------------
        /// <summary>
        /// chest_epicloot（P-089 の EpicLoot の側）: 宝箱に、EpicLoot の表（patches/Everheim/Everheim_LootTables_Chests.json）の品が入るか。
        /// 🔴 本番の EpicLoot は `Defer Chest Loot Roll = true` で、品はプレイヤーが箱を開けた時（Container.Interact）に抽選される。
        ///   サーバーの中で開けた直後は「後で抽選」の印（ZDO の EpicLoot.ChestLootPending）が付くだけなので、
        ///   開ける前＝印が付いて EpicLoot の品が 0、開けた後＝EpicLoot の抽選（PendingChestLoot.Roll。TryRoll はプレイヤーが要るので直に呼ぶ）で品が入る、を比べる。
        /// </summary>
        public static BootProbe.Result ChestEpicLoot(Vector3 at)
        {
            BootProbe.Result a = ChestEpicLootOne(at, "TreasureChest_meadows");
            BootProbe.Result b = ChestEpicLootOne(at + new Vector3(0f, 0f, -4f), "TreasureChest_blackforest");
            return new BootProbe.Result(a.Pass && b.Pass, a.Detail + "　||　" + b.Detail);
        }

        private static BootProbe.Result ChestEpicLootOne(Vector3 at, string chest)
        {
            Type pcl = AccessTools.TypeByName("EpicLoot.PendingChestLoot");
            if (pcl == null) return new BootProbe.Result(false, "EpicLoot が無い");
            var tryGet = AccessTools.Method(pcl, "TryGetLootTables");
            var roll = AccessTools.Method(pcl, "Roll");
            GameObject prefab = ZNetScene.instance.GetPrefab(chest);
            if (prefab == null) return new BootProbe.Result(false, "箱が無い: " + chest);
            const int n = 20;
            int pending = 0, noTable = 0, beforeItems = 0, afterItems = 0, withEpic = 0, magic = 0;
            var seen = new Dictionary<string, int>();
            for (int i = 0; i < n; i++)
            {
                GameObject go = UnityEngine.Object.Instantiate(prefab, at + new Vector3(i * 1.5f - 15f, 0f, -8f), Quaternion.identity);
                Container c = go.GetComponent<Container>();
                try
                {
                    ZNetView cnv = go.GetComponent<ZNetView>(); ZDO zdo = cnv != null && cnv.IsValid() ? cnv.GetZDO() : null;
                    if (zdo != null && zdo.GetBool("EpicLoot.ChestLootPending", false)) pending++;
                    int before = c.GetInventory().NrOfItems();
                    beforeItems += before;
                    object[] args = { c, null, null };
                    if (!(bool)tryGet.Invoke(null, args)) { noTable++; continue; }
                    if (zdo != null) zdo.Set("EpicLoot.ChestLootPending", false);   // TryRoll と同じく印を下ろしてから振る
                    roll.Invoke(null, new[] { c, args[1], args[2] });
                    var items = c.GetInventory().GetAllItems();
                    int added = items.Count - before;
                    afterItems += items.Count;
                    if (added > 0) withEpic++;
                    for (int k = before; k < items.Count; k++)
                    {
                        ItemDrop.ItemData it = items[k];
                        string name = it.m_dropPrefab != null ? it.m_dropPrefab.name : it.m_shared.m_name;
                        seen[name] = (seen.TryGetValue(name, out int m) ? m : 0) + 1;
                        if (it.m_customData != null && it.m_customData.Keys.Any(key => key.IndexOf("MagicItem", StringComparison.OrdinalIgnoreCase) >= 0)) magic++;
                    }
                }
                finally { Kill(c); }
            }
            bool ok = pending == n && noTable == 0 && withEpic == n;   // パッチの Drops は 0個の目が無い（草原 1〜3・黒い森以降 2〜4）
            string d = $"{chest}×{n}／開ける前: 後で抽選の印 {pending}（期待 {n}）・中身の行 {beforeItems}／" +
                       $"開けた後（EpicLoot の抽選）: 品が増えた箱 {withEpic}（期待 {n}）・表の無い箱 {noTable}・中身の行 {afterItems}・魔法の品 {magic}／" +
                       "増えた品: " + string.Join(",", seen.OrderByDescending(kv => kv.Value).Select(kv => kv.Key + "×" + kv.Value));
            return new BootProbe.Result(ok, d);
        }
    
        // ------------------------------------------------------------------
        /// <summary>
        /// keen_summon_tear（P-195）: KeenCombat の Primal Rally で呼んだドレイク（ZDO "KeenCombat_PrimalRally"）に、
        /// Everheim が竜の涙を足し戻さないか。涙の確率を 100% にして、ドレイク2体（印なし・印あり）の落とし物の一覧を作らせる。
        /// 修正なし＝CreatureDrops.ProbeIgnoreKeen を true にして、印ありにも涙が入ることまで見る（直す前の再現）。
        /// </summary>
        public static BootProbe.Result KeenSummonTear(Vector3 at)
        {
            GameObject p = ZNetScene.instance.GetPrefab(PlainsConfig.DrakePrefab);
            if (p == null) return new BootProbe.Result(false, "生き物が無い: " + PlainsConfig.DrakePrefab);
            var field = AccessTools.Field(typeof(CharacterDrop), "m_character");
            float origTear = PlainsApply.TearNow;
            bool origIgnore = CreatureDrops.ProbeIgnoreKeen;
            try
            {
                PlainsApply.TearNow = 100f;
                Count plain = Roll(p, at, false, false, field);
                Count fixedOn = Roll(p, at + new Vector3(6f, 0f, 0f), true, false, field);
                Count fixedOff = Roll(p, at + new Vector3(12f, 0f, 0f), true, true, field);
                if (plain.Error != null || fixedOn.Error != null || fixedOff.Error != null)
                    return new BootProbe.Result(false, "作れなかった: " + (plain.Error ?? fixedOn.Error ?? fixedOff.Error));
                bool ok = plain.Tears == 1 && fixedOn.Tears == 0 && fixedOff.Tears >= 1;
                string d = $"涙の確率 100%／印なしのドレイク: 涙 {plain.Tears}（期待 1）・一覧 {plain.Items}／" +
                           $"印あり（直した状態）: 涙 {fixedOn.Tears}（期待 0）・一覧 {fixedOn.Items}／" +
                           $"印あり（直しを切った状態）: 涙 {fixedOff.Tears}（期待 1 以上）・一覧 {fixedOff.Items}";
                if (plain.Tears != 1) d += "／🔴 印なしで涙が入らない＝この台本は違いを測れていない";
                if (fixedOff.Tears == 0) d += "／🔴 直しを切っても涙が入らない＝直す前の状態を再現できていない";
                return new BootProbe.Result(ok, d);
            }
            finally
            {
                PlainsApply.TearNow = origTear;
                CreatureDrops.ProbeIgnoreKeen = origIgnore;
            }
        }

        private struct Count { public int Tears; public int Items; public string Error; }

        private static Count Roll(GameObject prefab, Vector3 at, bool mark, bool ignoreKeen, System.Reflection.FieldInfo field)
        {
            var c = new Count();
            Character ch = null;
            try
            {
                ch = UnityEngine.Object.Instantiate(prefab, at, Quaternion.identity).GetComponent<Character>();
                CharacterDrop cd = ch != null ? ch.GetComponent<CharacterDrop>() : null;
                if (cd == null) { c.Error = "CharacterDrop が無い"; return c; }
                ZNetView nv = ch.GetComponent<ZNetView>();
                ZDO zdo = nv != null && nv.IsValid() ? nv.GetZDO() : null;
                if (mark)
                {
                    if (zdo == null) { c.Error = "ZDO が無い"; return c; }
                    zdo.Set("KeenCombat_PrimalRally", true);
                }
                field?.SetValue(cd, ch);   // Start の前なので m_character を入れておく（涙の後置きはこれを見る）
                CreatureDrops.ProbeIgnoreKeen = ignoreKeen;
                var list = cd.GenerateDropList();
                c.Items = list.Count;
                foreach (var kv in list)
                    if (kv.Key != null && kv.Key.name == PlainsConfig.TearPrefab) c.Tears += kv.Value;
            }
            catch (Exception e) { c.Error = e.GetType().Name + ": " + e.Message; }
            finally { Kill(ch); }
            return c;
        }
    }
}
