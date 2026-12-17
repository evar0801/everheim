using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 通し試験の命令: ダンジョンの不具合の直り（2026-11-23 task1・2・6）だけを確かめる。場面は tools/e2e/dungeon_fix.txt。
    ///   pickuptest &lt;prefab,…&gt; [数]   … 敵の落とし物と同じ道（CharacterDrop.DropItems）で目の前に落とし、6秒後に持ち物へ入ったかを確かめる。
    ///                                     残った品は「拾えない理由」（バニラの Player.AutoPickup / Humanoid.Pickup の条件）を1つずつログに出す。
    ///   pathbench &lt;種の数&gt; [最大の割合]  … 今いるダンジョンの上に試しの層を1つ作り、同じ種で「道を伸ばす」切→入で生成し直して行き止まりを数える。
    ///   tombprep &lt;prefab&gt; &lt;数&gt;       … ホットバーの外へ品を入れ（死ぬと墓石へ行く）、ダンジョンの地上の入口を控える。
    ///   tombcheck &lt;prefab&gt; &lt;数&gt;      … 生き返った後、自分の墓石が地上（入口から 30m 以内）にあり、品がそろっているかを確かめる。
    /// 確かめは命令の中で Expect を出す（台本の点検 lint が SkillRecorderUiScript*.cs の case を見るので、expect の種類は足さない）。
    /// </summary>
    internal sealed partial class SkillRecorderHost
    {
        private Vector3 _tombEntrance;
        private bool _tombInDungeon;

        private bool DungeonFixCmd(string cmd, string arg, string[] a, ref IEnumerator step)
        {
            switch (cmd)
            {
                case "pickuptest": step = PickupTest(a.Length > 0 ? a[0] : "BMR_PoisonEssence", a.Length > 1 ? Mathf.Max(1, (int)ParseF(a[1], 3f)) : 3,
                                                    a.Length > 2 && a[2].Equals("full", StringComparison.OrdinalIgnoreCase)); return true;
                case "pathbench": step = PathBench(a.Length > 0 ? Mathf.Max(1, (int)ParseF(a[0], 4f)) : 4, a.Length > 1 ? ParseF(a[1], 0.9f) : 0.9f); return true;
                case "tombprep": TombPrep(a.Length > 0 ? a[0] : "Wood", a.Length > 1 ? Mathf.Max(1, (int)ParseF(a[1], 7f)) : 7); step = WaitFrames(3); return true;
                case "tombcheck": TombCheck(a.Length > 0 ? a[0] : "Wood", a.Length > 1 ? Mathf.Max(1, (int)ParseF(a[1], 7f)) : 7); return true;
                case "ddtarget": DdTarget(a.Length > 0 ? a[0] : ""); return true;
                case "ddconvert": step = DdConvert(); return true;
                case "ddchests": DdChests(); return true;
                case "ddroom": DdRoom(a.Length > 0 ? a[0] : ""); return true;
                case "kitplaced": KitPlaced(); return true;
            }
            return SeaFixCmd(cmd, arg, a, ref step);   // 2026-11-24 海で死んだら船か筏の上（SkillRecorderUiScriptSeaFix.cs）
        }

        // ───────────────────────── 2026-11-23 追加: 墓所も深層・生成済みも深層に・罠と段の箱

        /// <summary>今いるダンジョンが深層の対象で、層の印と目印（下り口など）を持つか。語を渡すと生成器の名前も確かめる。</summary>
        private void DdTarget(string word)
        {
            DungeonGenerator g = CurDg();
            if (g == null) { Expect("ddtarget", false, "ダンジョンの中にいない"); return; }
            string n = Utils.GetPrefabName(g.gameObject);
            ZDO z = DeepDungeon.Zdo(g);
            int layer = DeepDungeon.LayerOf(g), marks = z != null ? z.GetInt("evh_dd_nm", 0) : 0;
            bool nameOk = word.Length == 0 || n.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
            Expect("ddtarget 深層の対象" + (word.Length > 0 ? "（" + word + "）" : ""), nameOk && DeepDungeon.Target(g) && layer >= 1 && marks > 0,
                   $"生成器 {n}・対象={DeepDungeon.Target(g)}・層 {layer}・目印 {marks}・見回り={DeepDungeon.Live.Contains(g)}");
        }

        /// <summary>今いる墓を「生成済みで印の無い墓」に戻し、読み込みの時の処理（ConvertIfOld）を通す。中にいる間は作り直さず、外へ出て1日進めると作り直されて深層になるか。</summary>
        private IEnumerator DdConvert()
        {
            Player p = Player.m_localPlayer;
            DungeonGenerator g = CurDg();
            ZDO z = DeepDungeon.Zdo(g);
            if (p == null || g == null || z == null) { Expect("ddconvert", false, "ダンジョンの中にいない"); yield break; }
            z.Set("evh_dd_layer", 0); z.Set("evh_dd_day", -1); z.Set(DeepDungeon.KConv, 0);
            DeepDungeon.Live.Remove(g);
            DeepDungeon.ConvertIfOld(g);
            Expect("ddconvert 生成済みの墓に印が付く", DeepDungeon.LayerOf(g) == 1 && z.GetInt(DeepDungeon.KConv, 0) == 1 && DeepDungeon.Live.Contains(g),
                   $"層 {DeepDungeon.LayerOf(g)}・作り直し待ち {z.GetInt(DeepDungeon.KConv, 0)}・日 {z.GetInt("evh_dd_day", -1)}");
            // 中にいる間に日が進んでも作り直さない
            DeepDungeon.DayOffset++;
            yield return new WaitForSecondsRealtime(3f);
            Expect("ddconvert 中にいる間は作り直さない", z.GetInt(DeepDungeon.KConv, 0) == 1, $"作り直し待ち {z.GetInt(DeepDungeon.KConv, 0)}");
            // 地上の入口へ出ると作り直される
            Vector3 surface = DeepDungeon.SurfaceEntrance(g) + Vector3.up;
            p.TeleportTo(surface, p.transform.rotation, true);
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 40f && z.GetInt(DeepDungeon.KConv, 0) == 1) yield return new WaitForSecondsRealtime(1f);
            yield return new WaitForSecondsRealtime(2f);
            Expect("ddconvert 外へ出ると作り直されて深層になる", z.GetInt(DeepDungeon.KConv, 0) == 0 && z.GetInt("evh_dd_day", -1) == DeepDungeon.Today() && z.GetInt("evh_dd_nm", 0) > 0,
                   $"作り直し待ち {z.GetInt(DeepDungeon.KConv, 0)}・日 {z.GetInt("evh_dd_day", -1)}/{DeepDungeon.Today()}・目印 {z.GetInt("evh_dd_nm", 0)}");
            p = Player.m_localPlayer;
            if (p != null && g != null)
            {
                Vector3 to = DeepDungeon.SafeSpot(DeepDungeon.StartPos(g), 0);
                p.TeleportTo(to, p.transform.rotation, true);
                yield return Ready(p, 60f);
                yield return HoldAt(to, 0.5f);
            }
        }

        /// <summary>今いるダンジョンに、段の付いた箱と罠のある箱があるか。</summary>
        private void DdChests()
        {
            DungeonGenerator g = CurDg();
            if (g == null) { Expect("ddchests", false, "ダンジョンの中にいない"); return; }
            Bounds b = DeepDungeon.BoundsOf(g);
            int n = 0, graded = 0, trap = 0;
            foreach (Container c in UnityEngine.Object.FindObjectsOfType<Container>())
            {
                if (c == null || !b.Contains(c.transform.position) || !ChestTrap.Eligible(c)) continue;
                ZNetView nv = c.GetComponent<ZNetView>();
                if (nv == null || !nv.IsValid()) continue;
                n++;
                if (nv.GetZDO().GetInt("everheim_chest_grade", 0) > 0) graded++;
                if (ChestTrap.KindFor(nv.GetZDO().m_uid) != ChestTrapKind.None) trap++;
            }
            string d = $"箱 {n}・段つき {graded}・罠 {trap}・有効 罠={ChestTrapConfig.Enabled.Value} 段={ChestTierConfig.Enabled.Value} 新しい部屋={KitRoomsConfig.Enabled.Value}";
            Expect("ddchests 段の付いた箱がある", graded > 0, d);
            Expect("ddchests 罠のある箱がある", trap > 0, d);
        }

        /// <summary>
        /// 立っている場所が墓の部屋の中か（2026-11-24 親: 沈んだ墓の入口の写真に「屋外に晒されている」が出て、天井が無く見えた）。
        /// 部屋（Room の箱）・環境の名前（EnvMan）・屋根の下か（Player.InShelter）・真上の天井までを書き、部屋の中・天井あり・環境の名前に Crypt を含む、を確かめる。
        /// </summary>
        private void DdRoom(string label)
        {
            Player p = Player.m_localPlayer;
            DungeonGenerator g = CurDg();
            if (p == null || g == null) { Expect("ddroom " + label, false, "ダンジョンの中にいない"); return; }
            Vector3 pos = p.transform.position;
            Room inRoom = null;
            foreach (Room r in g.GetComponentsInChildren<Room>())
            {
                if (r == null) continue;
                Vector3 l = Quaternion.Inverse(r.transform.rotation) * (pos - r.transform.position);
                if (Mathf.Abs(l.x) <= r.m_size.x / 2f + 0.5f && Mathf.Abs(l.z) <= r.m_size.z / 2f + 0.5f && Mathf.Abs(l.y) <= r.m_size.y / 2f + 2f) { inRoom = r; break; }
            }
            string env = EnvMan.instance != null && EnvMan.instance.GetCurrentEnvironment() != null ? EnvMan.instance.GetCurrentEnvironment().m_name : "?";
            bool shelter = p.InShelter();
            float ceil = -1f;
            Vector3 head = p.GetHeadPoint() + Vector3.up * 0.4f;
            foreach (RaycastHit h in Physics.RaycastAll(head, Vector3.up, 60f, ~0, QueryTriggerInteraction.Ignore).OrderBy(h => h.distance))
                if (h.collider != null && h.collider.GetComponentInParent<Character>() == null) { ceil = h.distance; break; }
            string roomName = inRoom != null ? Utils.GetPrefabName(inRoom.gameObject) : "なし";
            string d = $"立った場所 ({pos.x:0.0},{pos.y:0.0},{pos.z:0.0})・部屋 {roomName}・環境 {env}・屋根の下={shelter}・真上の天井 {(ceil < 0 ? "なし（60m 先まで）" : ceil.ToString("0.0") + "m")}・層 {DeepDungeon.LayerAt(pos)}";
            Plugin.Log.LogInfo(T + "uiscript: ddroom " + label + " " + d);
            Expect("ddroom 墓の部屋の中に立っている" + (label.Length > 0 ? "（" + label + "）" : ""), inRoom != null && ceil >= 0f && env.IndexOf("Crypt", StringComparison.OrdinalIgnoreCase) >= 0, d);
        }

        /// <summary>新しい部屋（KitRooms）がこの起動で1つ以上置かれたか。今いる層の中の新しい部屋の数も書く。</summary>
        private void KitPlaced()
        {
            DungeonGenerator g = CurDg();
            int here = 0;
            if (g != null) foreach (Room r in g.GetComponentsInChildren<Room>()) if (r != null && r.name.IndexOf("_kit_", StringComparison.OrdinalIgnoreCase) >= 0) here++;
            string by = string.Join("・", KitRooms.PlacedBy.Select(kv => kv.Key + " " + kv.Value));
            string d = $"置いた {KitRooms.Placed}（{(by.Length > 0 ? by : "なし")}）・今いる層の中 {here}・有効={KitRoomsConfig.Enabled.Value}";
            Expect("kitplaced 新しい部屋が置かれた", KitRooms.Placed > 0, d);
        }

        // ───────────────────────── task1: 落ちた品を拾えるか

        private static int CountInv(Player p, string prefab)
            => p == null ? 0 : p.GetInventory().GetAllItems().Where(i => i?.m_dropPrefab != null && i.m_dropPrefab.name.Equals(prefab, StringComparison.OrdinalIgnoreCase)).Sum(i => i.m_stack);

        private IEnumerator PickupTest(string names, int n, bool full)
        {
            Player p = Player.m_localPlayer;
            if (p == null || ObjectDB.instance == null) { Expect("pickuptest", false, "プレイヤーが無い"); yield break; }
            if (full)
            {
                // 持ち物を、重ならない品（棍棒）で AddItem が受け付けなくなるまで埋める（追加の枠の mod の空きの数え方も通る）
                GameObject club = ObjectDB.instance.GetItemPrefab("Club");
                int filled = 0;
                for (int i = 0; i < 200 && club != null; i++)
                {
                    ItemDrop.ItemData c = club.GetComponent<ItemDrop>().m_itemData.Clone();
                    c.m_dropPrefab = club; c.m_stack = 1;
                    if (!p.GetInventory().AddItem(c)) break;
                    filled++;
                }
                Plugin.Log.LogInfo(T + $"uiscript: pickuptest 持ち物を棍棒 {filled} 本で埋めた（空き {p.GetInventory().GetEmptySlots()}）");
            }
            string[] list = names.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            var before = new Dictionary<string, int>();
            var drops = new List<KeyValuePair<GameObject, int>>();
            foreach (string s in list)
            {
                GameObject pf = ObjectDB.instance.GetItemPrefab(s);
                if (pf == null) { Expect("pickuptest " + s, false, "品が無い"); continue; }
                before[s] = CountInv(p, s);
                drops.Add(new KeyValuePair<GameObject, int>(pf, n));
            }
            if (drops.Count == 0) yield break;
            Vector3 fwd = p.transform.forward; fwd.y = 0f; if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward; fwd.Normalize();
            Vector3 at = p.transform.position + fwd * 2f + Vector3.up * 0.6f;
            Plugin.Log.LogInfo(T + $"uiscript: pickuptest {names}×{n} を {at}（高さ {at.y:0}）に敵の落とし物と同じ道で落とす・持ち物の重さ {p.GetInventory().GetTotalWeight():0.#}/{p.GetMaxCarryWeight():0}");
            var had = new HashSet<ItemDrop>(UnityEngine.Object.FindObjectsOfType<ItemDrop>());
            CharacterDrop.DropItems(drops, at, 0.5f, false);
            // 落ちた品が拾える距離（バニラ 2m）の外へ転がったり水に沈んだりすると、拾う道を通らないまま測ることになる（2026-11-24 のまとめての E2E で、落とした所が体から水平 2m・胸まで 2.9m だった）。
            // 敵を倒して落とし物の上へ歩いていった形にそろえるため、1秒後に新しく出た品を体の前 1m へ動かしてから待つ。
            yield return new WaitForSecondsRealtime(1f);
            p = Player.m_localPlayer;
            int moved = 0;
            foreach (ItemDrop d in UnityEngine.Object.FindObjectsOfType<ItemDrop>())
            {
                if (d == null || had.Contains(d) || !list.Any(s => Utils.GetPrefabName(d.gameObject).Equals(s, StringComparison.OrdinalIgnoreCase))) continue;
                ZNetView dnv = d.GetComponent<ZNetView>();
                if (dnv != null && dnv.IsValid() && !dnv.IsOwner()) dnv.ClaimOwnership();
                Vector3 to = p.transform.position + fwd * 1f + Vector3.up * (0.3f + 0.2f * moved);
                d.transform.position = to;
                Rigidbody rb = d.GetComponent<Rigidbody>();
                if (rb != null) { rb.position = to; rb.velocity = Vector3.zero; }
                if (dnv != null && dnv.IsValid()) dnv.GetZDO().SetPosition(to);
                moved++;
            }
            Plugin.Log.LogInfo(T + $"uiscript: pickuptest 落ちた品 {moved} 山を体の前 1m へ動かした");
            yield return new WaitForSecondsRealtime(5f);
            p = Player.m_localPlayer;
            foreach (string s in list)
            {
                if (!before.ContainsKey(s)) continue;
                int got = CountInv(p, s) - before[s];
                var left = UnityEngine.Object.FindObjectsOfType<ItemDrop>()
                    .Where(d => d != null && d.m_itemData?.m_dropPrefab != null && Utils.GetPrefabName(d.gameObject).Equals(s, StringComparison.OrdinalIgnoreCase)
                                && (d.transform.position - p.transform.position).sqrMagnitude < 12f * 12f).ToList();
                Vector3 chest = p.transform.position + Vector3.up;
                int stuck = left.Count(d => Vector3.Distance(d.transform.position, chest) < 0.6f);
                foreach (ItemDrop d in left) Plugin.Log.LogInfo(T + "uiscript: pickuptest 残った " + s + ": " + WhyNot(p, d));
                if (full) Expect("pickuptest（持ち物が一杯）" + s, stuck == 0, $"拾えた {got}/{n}・体に寄って止まった {stuck} 個・近くに残った {left.Count} 個");
                else Expect("pickuptest " + s, got >= n && stuck == 0, $"拾えた {got}/{n}・体に寄って止まった {stuck} 個・近くに残った {left.Count} 個");
            }
            if (full) p.GetInventory().RemoveAll();
        }

        private static readonly AccessTools.FieldRef<ItemDrop, float> FSpawnTime = AccessTools.FieldRefAccess<ItemDrop, float>("m_spawnTime");

        /// <summary>バニラの拾う条件を順に見て、どれで止まっているかを書く。最後に Humanoid.Pickup を直接呼んだ結果も書く。</summary>
        private static string WhyNot(Player p, ItemDrop d)
        {
            var sb = new System.Text.StringBuilder();
            try
            {
                ZNetView nv = d.GetComponent<ZNetView>();
                Vector3 chest = p.transform.position + Vector3.up;
                ItemDrop.ItemData it = d.m_itemData;
                d.Load();
                sb.Append($"位置 ({d.transform.position.x:0.0},{d.transform.position.y:0.0},{d.transform.position.z:0.0})・胸まで {Vector3.Distance(d.transform.position, chest):0.00}m");
                sb.Append($"・autoPickup={d.m_autoPickup}・piece={d.IsPiece()}・nview={(nv != null && nv.IsValid())}・持ち主={(nv != null && nv.IsValid() && nv.IsOwner())}");
                sb.Append($"・出て{Time.time - FSpawnTime(d):0.0}秒・CanPickup={d.CanPickup()}・InTar={d.InTar()}・UniqueKey={p.HaveUniqueKey(it.m_shared.m_name)}");
                int icons = it.m_shared.m_icons != null ? it.m_shared.m_icons.Length : -1;
                sb.Append($"・絵 {icons}・variant {it.m_variant}・quality {it.m_quality}・stack {it.m_stack}/{it.m_shared.m_maxStackSize}");
                sb.Append($"・ContainsItem={p.GetInventory().ContainsItem(it)}・CanAddItem={p.GetInventory().CanAddItem(it)}・重さ {it.GetWeight():0.##}");
                sb.Append($"・Teleporting={p.IsTeleporting()}・Pickup有効={AccessTools.Field(typeof(Player), "m_enableAutoPickup")?.GetValue(p)}");
                sb.Append($"・customData {it.m_customData?.Count ?? 0}・shared名 {it.m_shared.m_name}");
                Rigidbody rb = d.GetComponent<Rigidbody>();
                sb.Append($"・剛体={(rb != null)}{(rb != null ? (rb.isKinematic ? "(kinematic)" : "") + (rb.useGravity ? "" : "(重力なし)") : "")}");
                bool picked = p.Pickup(d.gameObject, true, false);
                sb.Append($"・Pickup を直接呼ぶと {picked}");
            }
            catch (Exception e) { sb.Append("・調べる途中で例外 " + e.Message); }
            return sb.ToString();
        }

        // ───────────────────────── task2: 行き止まりの割合

        private IEnumerator PathBench(int seeds, float maxRatio)
        {
            Player p = Player.m_localPlayer;
            DungeonGenerator dg = CurDg();
            if (p == null || dg == null) { Expect("pathbench", false, "ダンジョンの中にいない"); yield break; }
            DungeonGenerator layer = DeepDungeon.LayerAbove(dg, create: true);
            if (layer == null) { Expect("pathbench", false, "試しの層を作れなかった"); yield break; }
            yield return new WaitForSecondsRealtime(1f);
            int[] bBody = new int[2], bCaps = new int[2], bOne = new int[2];
            var rows = new List<string>();
            int c0 = DungeonPaths.Continued, br0 = DungeonPaths.Branched, o0 = DungeonPaths.OneDoorAvoided;
            for (int i = 0; i < seeds; i++)
            {
                int seed = 4211 + i * 7919;
                for (int m = 0; m < 2; m++)
                {
                    DungeonPaths.Force = m == 1;
                    try
                    {
                        DeepDungeon.Purge(layer, DeepDungeon.BoundsOf(layer), destroyDg: false);
                        DeepDungeon.Busy = true;
                        DeepDungeon.GenerateWithSeed(layer, seed);
                    }
                    catch (Exception e) { Plugin.Log.LogWarning(T + "uiscript: pathbench 生成で例外 " + e.Message); }
                    finally { DeepDungeon.Busy = false; DungeonPaths.Force = null; }
                    var (body, caps, one) = DungeonPaths.Count(layer);
                    bBody[m] += body; bCaps[m] += caps; bOne[m] += one;
                    rows.Add($"種{seed} {(m == 0 ? "切" : "入")}: 部屋{body}・蓋{caps}・一つ口{one}・行き止まり/部屋 {(body > 0 ? (caps + one) * 100f / body : 0f):0}%");
                    yield return new WaitForSecondsRealtime(0.5f);
                }
            }
            foreach (string r in rows) Plugin.Log.LogInfo(T + "uiscript: pathbench " + r);
            float before = bBody[0] > 0 ? (bCaps[0] + bOne[0]) / (float)bBody[0] : 0f;
            float after = bBody[1] > 0 ? (bCaps[1] + bOne[1]) / (float)bBody[1] : 0f;
            string sum = $"行き止まり/部屋 前 {before * 100f:0}%（部屋{bBody[0]}・蓋{bCaps[0]}・一つ口{bOne[0]}）→ 後 {after * 100f:0}%（部屋{bBody[1]}・蓋{bCaps[1]}・一つ口{bOne[1]}）" +
                         $"・選び直し 続け{DungeonPaths.Continued - c0}・枝{DungeonPaths.Branched - br0}・一つ口を避け{DungeonPaths.OneDoorAvoided - o0}";
            Plugin.Log.LogInfo(T + "uiscript: pathbench " + sum);
            Expect("pathbench 行き止まりが減る", bBody[0] > 0 && bBody[1] > 0 && after < before * maxRatio, sum);
            int redo = DungeonPaths.Continued - c0 + DungeonPaths.Branched - br0 + DungeonPaths.OneDoorAvoided - o0;
            Expect("pathbench 道の直しが働いた（部屋の選び直しが 0 より多い）", redo > 0, sum);
            Expect("pathbench 部屋の数が大きく減らない", bBody[1] >= bBody[0] * 0.8f, $"部屋 {bBody[0]} → {bBody[1]}");
            // 試しの層を消し、元の層の入口の部屋へ戻る
            try { DeepDungeon.Purge(layer, DeepDungeon.BoundsOf(layer), destroyDg: true); DeepDungeon.Live.Remove(layer); } catch (Exception) { }
            Vector3 to = DeepDungeon.SafeSpot(DeepDungeon.StartPos(dg), 0);
            p = Player.m_localPlayer;
            if (p != null) { p.TeleportTo(to, p.transform.rotation, true); yield return Ready(p, 60f); yield return HoldAt(to, 0.5f); }
        }

        // ───────────────────────── task6: 墓石が地上へ移る

        private void TombPrep(string prefab, int n)
        {
            Player p = Player.m_localPlayer;
            GameObject pf = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(prefab) : null;
            if (p == null || pf == null) { Expect("tombprep", false, "プレイヤーか品が無い " + prefab); return; }
            Inventory inv = p.GetInventory();
            Vector2i slot = new Vector2i(-1, -1);
            for (int y = inv.GetHeight() - 1; y >= 1 && slot.x < 0; y--)
                for (int x = 0; x < inv.GetWidth(); x++)
                    if (inv.GetItemAt(x, y) == null) { slot = new Vector2i(x, y); break; }
            if (slot.x < 0) { Expect("tombprep", false, "ホットバーの外に空きが無い"); return; }
            ItemDrop.ItemData it = pf.GetComponent<ItemDrop>().m_itemData.Clone();
            it.m_dropPrefab = pf; it.m_stack = Mathf.Min(n, it.m_shared.m_maxStackSize);
            bool ok = inv.AddItem(it, slot);
            _tombInDungeon = RespawnChoice.DungeonEntrance(p.GetCenterPoint(), out _tombEntrance);
            Plugin.Log.LogInfo(T + $"uiscript: tombprep {prefab}×{it.m_stack} を ({slot.x},{slot.y}) へ {(ok ? "入れた" : "入れられなかった")}・ダンジョンの中={_tombInDungeon}・地上の入口 {_tombEntrance}");
            Expect("tombprep", ok && _tombInDungeon, $"入れた={ok}・ダンジョンの中={_tombInDungeon}（{RespawnChoice.LastEntranceNote}）");
        }

        private void TombCheck(string prefab, int n)
        {
            long me = Game.instance != null ? Game.instance.GetPlayerProfile().GetPlayerID() : 0L;
            TombStone best = null; float bd = float.MaxValue;
            foreach (TombStone t in UnityEngine.Object.FindObjectsOfType<TombStone>())
            {
                ZNetView nv = t != null ? t.GetComponent<ZNetView>() : null;
                if (nv == null || !nv.IsValid() || nv.GetZDO().GetLong(ZDOVars.s_owner, 0L) != me) continue;
                float d = new Vector2(t.transform.position.x - _tombEntrance.x, t.transform.position.z - _tombEntrance.z).magnitude + (t.transform.position.y > 1000f ? 10000f : 0f);
                if (d < bd) { bd = d; best = t; }
            }
            if (best == null) { Expect("tombcheck", false, "自分の墓石が見つからない"); return; }
            Vector3 tp = best.transform.position;
            float flat = new Vector2(tp.x - _tombEntrance.x, tp.z - _tombEntrance.z).magnitude;
            Container c = best.GetComponent<Container>();
            int have = 0;
            if (c != null) have = c.GetInventory().GetAllItems().Where(i => i?.m_dropPrefab != null && i.m_dropPrefab.name.Equals(prefab, StringComparison.OrdinalIgnoreCase)).Sum(i => i.m_stack);
            string detail = $"墓石 ({tp.x:F0},{tp.y:F0},{tp.z:F0})・地上の入口から水平 {flat:F1}m・高さ {tp.y:F0}・{prefab} {have}/{n}・移した記録 {DungeonTombLift.LastMoved}（{DungeonTombLift.LastFrom} → {DungeonTombLift.LastTo}）";
            Expect("tombcheck 墓石が地上の入口の近く", tp.y < 1000f && flat <= 30f, detail);
            Expect("tombcheck 中身がそろう", have >= n, detail);
            Vector3 dp = Game.instance.GetPlayerProfile().GetDeathPoint();
            Expect("tombcheck 地図の死んだ場所の印も地上", dp.y < 1000f && new Vector2(dp.x - tp.x, dp.z - tp.z).magnitude < 5f, $"印 ({dp.x:F0},{dp.y:F0},{dp.z:F0})");
        }
    }
}
