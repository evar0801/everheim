using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 通し試験（E2E）の命令の続き（2026-11-27・たまった確認待ちをまとめて確かめる回で足した）。
    /// 作者の言葉:「たまった確認内容でE2Eを回してほしい。なるべく一回で修正し切って。E2E稼働上限は2回までね。」
    /// 黒熊（342_BlackBear）・熊のレシピ・重ねる数（352_StackAll）・更新の窓（ローダーの BigPopup）を、ゲームの中の値で見るために足した。
    ///   kill &lt;prefab&gt; [半径]                 近くのその生き物を倒す（ゲームの被弾の道＝死んで落とし物を落とす）
    ///   waitdrop &lt;prefab&gt; [秒] [半径]        近くにその品が落ちるまで待つ（ラグドールが消えてから落とす生き物がいる）
    ///   gobiome &lt;Biome&gt; [最小距離]            いちばん近いその地方の陸（周りも同じ地方）へ飛び、地面へ下ろす（例 BlackForest）
    ///   notespopup [big|small]               更新の窓を出す。big＝ローダーの BigPopup で広げる・small＝バニラの大きさ（比べる相手）
    ///   popupok                              窓の OK を押す（本物のボタンの onClick＝ローダーが渡した閉じ方を通る）
    ///   edgelock [段]                        今の層の開いた端の口1つに段の鍵を付ける（既定 7＝女王。閉じた口が自然に出ない所で C4 を確かめる）
    ///   attackhold on|off                    ゲーム本体の攻撃の入力を押す（押した瞬間＋押し続け・エイトルとスタミナを満たす）／離す。press Mouse0 は届かない
    ///   expect bootlog/nobootlog &lt;文字&gt;    起動からのログ（BepInEx/LogOutput.log）にあるか。台本より前に出る行（起動時の登録）を見る
    ///   expect drops &lt;prefab&gt; &lt;最小&gt; [半径] 近くに落ちている品の数
    ///   expect recipe &lt;品&gt; &lt;素材:数[+強化ごと]&gt; …  レシピの素材（数を * にすると数は見ない）
    ///   expect stack &lt;prefab&gt; &lt;数&gt;           品の重ねられる数
    ///   expect spawnlist &lt;prefab&gt; [on|off]    今ある湧きの仕組みに、その生き物の行が付いているか（と、入っているか）
    ///   expect popupsize &lt;下&gt; [上]            今の窓（本文の枠の親）の縦横が、画面の何割か（両方が下〜上に入るか）
    /// </summary>
    internal sealed partial class SkillRecorderHost
    {
        private bool ConfirmCmd(string cmd, string arg, string[] a, ref IEnumerator step)
        {
            Player p = Player.m_localPlayer;
            switch (cmd)
            {
                case "kill": KillNear(p, a); return true;
                case "waitdrop": step = WaitDrop(p, a.Length > 0 ? a[0] : "", a.Length > 1 ? ParseF(a[1], 20f) : 20f, a.Length > 2 ? ParseF(a[2], 30f) : 30f); return true;
                case "gobiome": step = GoBiome(p, a.Length > 0 ? a[0] : "", a.Length > 1 ? ParseF(a[1], 100f) : 100f); return true;
                case "notespopup": NotesPopupTest(a.Length > 0 && a[0].Equals("small", StringComparison.OrdinalIgnoreCase)); step = WaitFrames(10); return true;
                case "popupok": PopupOk(); step = WaitFrames(10); return true;
                case "edgelock": EdgeLock(a.Length > 0 ? (int)ParseF(a[0], 7f) : 7); return true;
                case "attackhold":
                {
                    // press Mouse0 は TestInput（自前の画面だけが読む）に入り、ゲーム本体の攻撃の入力（ZInput の Attack）には届かない。
                    // 本物のマウスと同じ並び（押した瞬間 → 押し続け → 離す）を Player.SetControls の前置きで足す（2026-11-27 の E2E で bare_cast_motion が一度も撃てていなかった）
                    bool on = !(a.Length > 0 && a[0].Equals("off", StringComparison.OrdinalIgnoreCase));
                    if (on) { FillEitr(p); SkillRecorderMagicChargeState.ForceAttackDown = true; SkillRecorderMagicChargeState.ForceAttackHold = true; }
                    else ReleaseForcedAttack();
                    Plugin.Log.LogInfo(T + $"uiscript: ゲーム本体の攻撃の入力を{(on ? "押した（押した瞬間＋押し続け）" : "離した")}");
                    step = WaitFrames(2);
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// 試験用: 今の層の端の口のうち開いている1つに、段 tier の鍵を付ける（目印の ZDO の evh_dd_r を書き換える。見回りは毎回 ZDO から読む）。
        /// 近くの墓が全部同じ段だと閉じた口が自然には出ない（2026-11-27 の E2E: 段3→段3 の口だけ 23 個で、C4 の「〜が必要です」を一度も見られなかった）。
        /// 今の持ち物で閉じている口がもうあれば何もしない。段 tier が今の持ち物・世界の鍵で開いてしまうなら不合格にする。
        /// </summary>
        private void EdgeLock(int tier)
        {
            DungeonGenerator g = CurDg();
            ZDO z = g != null ? DeepDungeon.Zdo(g) : null;
            if (z == null) { Expect("edgelock", false, "深層の層の中にいない"); return; }
            Inventory inv = Player.m_localPlayer != null ? Player.m_localPlayer.GetInventory() : null;
            if (!DeepEdge.Spec(tier, out string kind, out string name)) { Expect("edgelock", false, $"段{tier} の鍵の決まりが無い（TierKeys）"); return; }
            if (DeepEdge.Unlocked(tier, inv)) { Expect("edgelock", false, $"段{tier}（{kind}:{name}）は今の持ち物・世界の鍵で開いてしまう"); return; }
            int n = z.GetInt("evh_dd_nm", 0), open = -1;
            for (int i = 0; i < n; i++)
            {
                if (z.GetInt($"evh_dd_k{i}", 0) != 2) continue;
                int req = z.GetInt($"evh_dd_r{i}", 0);
                if (!DeepEdge.Unlocked(req, inv)) { Plugin.Log.LogInfo(T + $"uiscript: 閉じた端の口がもうある（目印 {i}・段{req}）"); return; }
                if (open < 0) open = i;
            }
            if (open < 0) { Expect("edgelock", false, $"端の口が無い（目印 {n}）"); return; }
            z.Set($"evh_dd_r{open}", tier);
            Plugin.Log.LogInfo(T + $"uiscript: 端の口（目印 {open}）に段{tier} の鍵を付けた（{kind}:{name}・ZDO の持ち主 {(z.IsOwner() ? "自分" : "他")}）");
        }

        private static void KillNear(Player p, string[] a)
        {
            if (p == null || a.Length == 0) return;
            float r = a.Length > 1 ? ParseF(a[1], 30f) : 30f;
            int n = 0;
            foreach (Character c in Character.GetAllCharacters().ToList())
            {
                if (c == null || c.IsPlayer() || c.IsDead()) continue;
                if (!Utils.GetPrefabName(c.gameObject).Equals(a[0], StringComparison.OrdinalIgnoreCase)) continue;
                if (Vector3.Distance(c.transform.position, p.transform.position) > r) continue;
                var hit = new HitData();
                hit.m_damage.m_damage = 1e10f;
                hit.m_point = c.GetCenterPoint();
                hit.m_dir = Vector3.down;
                hit.SetAttacker(p);
                c.Damage(hit);
                n++;
            }
            Plugin.Log.LogInfo(T + $"uiscript: 倒した {a[0]} {n} 体（半径 {r:0}m）");
        }

        private static int CountDrops(Player p, string prefab, float r)
        {
            if (p == null) return 0;
            int n = 0;
            foreach (ItemDrop d in UnityEngine.Object.FindObjectsOfType<ItemDrop>())
            {
                if (d == null || d.m_itemData == null) continue;
                if (!Utils.GetPrefabName(d.gameObject).Equals(prefab, StringComparison.OrdinalIgnoreCase)) continue;
                if (Vector3.Distance(d.transform.position, p.transform.position) > r) continue;
                n += Math.Max(1, d.m_itemData.m_stack);
            }
            return n;
        }

        private static IEnumerator WaitDrop(Player p, string prefab, float limit, float r)
        {
            float t0 = Time.realtimeSinceStartup;
            int n = 0;
            while (Time.realtimeSinceStartup - t0 < limit && (n = CountDrops(p, prefab, r)) == 0) yield return new WaitForSecondsRealtime(0.25f);
            Plugin.Log.LogInfo(T + $"uiscript: {prefab} が落ちるのを待った {Time.realtimeSinceStartup - t0:0.0}秒（{n} 個・半径 {r:0}m）");
        }

        private IEnumerator GoBiome(Player p, string biomeName, float minDist)
        {
            string name = "gobiome " + biomeName;
            if (p == null || WorldGenerator.instance == null || ZoneSystem.instance == null) { Expect(name, false, "プレイヤーか地形の作りが無い"); yield break; }
            Heightmap.Biome want;
            try { want = (Heightmap.Biome)Enum.Parse(typeof(Heightmap.Biome), biomeName, true); }
            catch (Exception) { Expect(name, false, "知らない地方"); yield break; }
            WorldGenerator wg = WorldGenerator.instance;
            Vector3 me = p.transform.position;
            float water = ZoneSystem.instance.m_waterLevel;
            Vector3 found = Vector3.zero;
            bool ok = false;
            for (float r = Mathf.Max(0f, minDist); r <= 6000f && !ok; r += 64f)
            {
                int steps = Mathf.Max(8, (int)(r / 32f));
                for (int i = 0; i < steps && !ok; i++)
                {
                    float ang = i * Mathf.PI * 2f / steps;
                    float x = me.x + Mathf.Cos(ang) * r, z = me.z + Mathf.Sin(ang) * r;
                    if (wg.GetBiome(new Vector3(x, 0f, z)) != want) continue;
                    float h = wg.GetHeight(x, z);
                    if (h < water + 4f) continue;
                    // 境目を避ける（周りの4点も同じ地方・陸）
                    bool inner = true;
                    foreach (Vector2 d in new[] { new Vector2(32f, 0f), new Vector2(-32f, 0f), new Vector2(0f, 32f), new Vector2(0f, -32f) })
                        if (wg.GetBiome(new Vector3(x + d.x, 0f, z + d.y)) != want || wg.GetHeight(x + d.x, z + d.y) < water + 2f) { inner = false; break; }
                    if (!inner) continue;
                    found = new Vector3(x, h + 2f, z);
                    ok = true;
                }
            }
            if (!ok) { Expect(name, false, "近くに見つからない"); yield break; }
            float t0 = Time.realtimeSinceStartup;
            p.TeleportTo(found, p.transform.rotation, true);
            yield return new WaitForSecondsRealtime(0.5f);
            while ((p.IsTeleporting() || !ZoneSystem.instance.IsZoneLoaded(found)) && Time.realtimeSinceStartup - t0 < 60f) yield return null;
            Ground();
            yield return Ready(p, 30f);
            Heightmap.Biome now = wg.GetBiome(p.transform.position);
            Expect(name, now == want, $"{Vector3.Distance(me, p.transform.position):0}m 先の {p.transform.position} へ {Time.realtimeSinceStartup - t0:0.0}秒で飛んだ（地方 {now}）");
        }

        private static void NotesPopupTest(bool small)
        {
            var sb = new System.Text.StringBuilder("【サーバーに入り直すだけで反映】\n\n11月27日\n");
            for (int i = 1; i <= 12; i++)
                sb.Append("・黒い森に黒熊がまた出るようになる（倒すと熊の毛皮・熊の肉・ときどき黒熊のトロフィー）").Append(i).Append('\n');
            Type big = AccessTools.TypeByName("Everheim.Loader.BigPopup");
            MethodInfo close = big != null ? AccessTools.Method(big, "Close") : null;
            MethodInfo apply = big != null ? AccessTools.Method(big, "Apply") : null;
            PopupButtonCallback ok = !small && close != null
                ? (PopupButtonCallback)Delegate.CreateDelegate(typeof(PopupButtonCallback), close)
                : UnifiedPopup.Pop;
            UnifiedPopup.Push(new WarningPopup("Everheim の更新", sb.ToString(), ok, false));
            if (!small)
            {
                if (apply == null) Plugin.Log.LogWarning(T + "uiscript: ローダーに BigPopup が無い（古いローダー）");
                else apply.Invoke(null, null);
            }
            Plugin.Log.LogInfo(T + $"uiscript: 更新の窓を出した（{(small ? "バニラの大きさ" : "BigPopup")}・ローダーの BigPopup {(big != null ? "あり" : "なし")}）");
        }

        private static void PopupOk()
        {
            var inst = Traverse.Create(typeof(UnifiedPopup)).Field("instance").GetValue<UnifiedPopup>();
            var btn = inst != null ? Traverse.Create(inst).Field("buttonCenter").GetValue<UnityEngine.UI.Button>() : null;
            if (btn == null || !btn.gameObject.activeInHierarchy) { Plugin.Log.LogWarning(T + "uiscript: 窓の OK が無い"); return; }
            btn.onClick.Invoke();
            Plugin.Log.LogInfo(T + "uiscript: 窓の OK を押した");
        }

        private static Vector2 ScreenSize(RectTransform rt)
        {
            if (rt == null) return Vector2.zero;
            var c = new Vector3[4];
            rt.GetWorldCorners(c);
            Canvas cv = rt.GetComponentInParent<Canvas>();
            Camera cam = cv != null && cv.renderMode != RenderMode.ScreenSpaceOverlay ? cv.worldCamera : null;
            Vector2 p0 = RectTransformUtility.WorldToScreenPoint(cam, c[0]), p2 = RectTransformUtility.WorldToScreenPoint(cam, c[2]);
            return new Vector2(Mathf.Abs(p2.x - p0.x), Mathf.Abs(p2.y - p0.y));
        }

        private static bool HasRes(Recipe r, string want)
        {
            string[] s = want.Split(':');
            string amt = s.Length > 1 ? s[1] : "*";
            foreach (Piece.Requirement q in r.m_resources ?? new Piece.Requirement[0])
            {
                if (q?.m_resItem == null || !Utils.GetPrefabName(q.m_resItem.gameObject).Equals(s[0], StringComparison.OrdinalIgnoreCase)) continue;
                if (amt == "*") return true;
                string[] ap = amt.Split('+');
                if (int.TryParse(ap[0], out int n) && q.m_amount != n) return false;
                if (ap.Length > 1 && int.TryParse(ap[1], out int per) && q.m_amountPerLevel != per) return false;
                return true;
            }
            return false;
        }

        private bool ExpectConfirm(Player p, string name, string k, string[] a)
        {
            switch (k)
            {
                case "bootlog":
                case "nobootlog":
                    {
                        string want = string.Join(" ", a.Skip(1).ToArray());
                        string path = Path.Combine(BepInEx.Paths.BepInExRootPath, "LogOutput.log");
                        int hits = 0;
                        string first = null;
                        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        using (var rd = new StreamReader(fs, System.Text.Encoding.UTF8))
                        {
                            string line;
                            while ((line = rd.ReadLine()) != null)
                                if (line.IndexOf(want, StringComparison.Ordinal) >= 0) { hits++; if (first == null) first = line; }
                        }
                        Expect(name, k == "bootlog" ? hits > 0 : hits == 0, hits + " 行（起動から）" + (first != null ? "（最初: " + Short(first) + "）" : ""));
                        return true;
                    }
                case "drops":
                    {
                        int min = a.Length > 2 ? (int)ParseF(a[2], 1f) : 1;
                        float r = a.Length > 3 ? ParseF(a[3], 20f) : 20f;
                        int n = CountDrops(p, a[1], r);
                        Expect(name, n >= min, $"半径 {r:0}m に {n} 個");
                        return true;
                    }
                case "recipe":
                    {
                        ObjectDB db = ObjectDB.instance;
                        List<Recipe> rs = db != null && db.m_recipes != null
                            ? db.m_recipes.Where(r => r != null && r.m_item != null && Utils.GetPrefabName(r.m_item.gameObject).Equals(a[1], StringComparison.OrdinalIgnoreCase)).ToList()
                            : new List<Recipe>();
                        if (rs.Count == 0) { Expect(name, false, "レシピが無い"); return true; }
                        string have = string.Join(" / ", rs.Select(r => string.Join(",", (r.m_resources ?? new Piece.Requirement[0])
                            .Where(q => q?.m_resItem != null)
                            .Select(q => Utils.GetPrefabName(q.m_resItem.gameObject) + ":" + q.m_amount + (q.m_amountPerLevel > 0 ? "+" + q.m_amountPerLevel : "")).ToArray())).ToArray());
                        bool ok = rs.Any(r => a.Skip(2).All(w => HasRes(r, w)));
                        Expect(name, ok, "素材 " + have);
                        return true;
                    }
                case "stack":
                    {
                        GameObject go = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(a[1]) : null;
                        ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
                        int got = drop != null ? drop.m_itemData.m_shared.m_maxStackSize : -1;
                        int want = a.Length > 2 ? (int)ParseF(a[2], 0f) : 0;
                        Expect(name, drop != null && got == want, drop == null ? "品が無い" : "重ねられる数 " + got);
                        return true;
                    }
                case "spawnlist":
                    {
                        int systems = 0, rows = 0;
                        string state = "";
                        foreach (SpawnSystem ss in UnityEngine.Object.FindObjectsOfType<SpawnSystem>())
                        {
                            systems++;
                            if (ss.m_spawnLists == null) continue;
                            foreach (SpawnSystemList l in ss.m_spawnLists)
                                if (l != null && l.m_spawners != null)
                                    foreach (SpawnSystem.SpawnData sd in l.m_spawners)
                                        if (sd?.m_prefab != null && sd.m_prefab.name.Equals(a[1], StringComparison.OrdinalIgnoreCase))
                                        {
                                            rows++;
                                            state = $"on={sd.m_enabled} 確率={sd.m_spawnChance:0.#}% 抽選={sd.m_spawnInterval:0}秒 地方={sd.m_biome}";
                                        }
                        }
                        bool wantOn = a.Length < 3 || !a[2].Equals("off", StringComparison.OrdinalIgnoreCase);
                        bool ok = rows > 0 && (a.Length < 3 || state.StartsWith("on=" + wantOn, StringComparison.Ordinal));
                        Expect(name, ok, $"湧きの仕組み {systems} 個に {rows} 行 {state}");
                        return true;
                    }
                case "popupsize":
                    {
                        float lo = a.Length > 1 ? ParseF(a[1], 0f) : 0f, hi = a.Length > 2 ? ParseF(a[2], 1f) : 1f;
                        var inst = Traverse.Create(typeof(UnifiedPopup)).Field("instance").GetValue<UnifiedPopup>();
                        TextMeshProUGUI body = inst != null ? Traverse.Create(inst).Field("bodyText").GetValue<TextMeshProUGUI>() : null;
                        RectTransform panel = body != null ? body.rectTransform.parent as RectTransform : null;
                        if (panel == null || !UnifiedPopup.IsVisible()) { Expect(name, false, "窓が出ていない"); return true; }
                        Vector2 sz = ScreenSize(panel);
                        float fx = sz.x / Mathf.Max(1, Screen.width), fy = sz.y / Mathf.Max(1, Screen.height);
                        GameObject root = Traverse.Create(inst).Field("popupUIParent").GetValue<GameObject>();
                        Vector2 rs = root != null ? ScreenSize(root.transform as RectTransform) : Vector2.zero;
                        Vector2 bs = ScreenSize(body.rectTransform);
                        Expect(name, fx >= lo && fx <= hi && fy >= lo && fy <= hi,
                            $"本文の枠の親 {PathOf(panel)} が画面の 横 {fx:0.00}・縦 {fy:0.00}（本文の枠 {bs.x / Mathf.Max(1, Screen.width):0.00}×{bs.y / Mathf.Max(1, Screen.height):0.00}・字 {body.fontSize:0.#}・popupUIParent {rs.x / Mathf.Max(1, Screen.width):0.00}×{rs.y / Mathf.Max(1, Screen.height):0.00}）");
                        return true;
                    }
            }
            return false;
        }
    }
}
