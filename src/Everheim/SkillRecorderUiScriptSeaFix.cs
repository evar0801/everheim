using System;
using System.Collections;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 通し試験の命令: 海で死んだら船か筏の上で起きる（V-521・SeaRespawn.cs）を確かめる。場面は tools/e2e/sea_fix.txt。
    ///   seago [深さ]                  … 今いる所から、海底が海面より「深さ」m（既定 15）以上下で、80m 以内に船の無い海へ飛び、泳いでいる状態にする。
    ///   seaship &lt;prefab&gt; [距離]      … 目の前「距離」m（既定 15）の海面に船（Karve など）を置く。後の seadie ship はこの船を見る。
    ///   seadie &lt;grave|start|bed&gt; &lt;raft|ship|land&gt;
    ///                                 … 自分を倒し、生き返りの画面で選び、起きて3秒落ち着いた後の足元を確かめる。
    ///                                   raft＝死んだ場所の近くの筏（Raft）の上・ship＝seaship で置いた船の上・land＝船の上ではなく陸に立つ。
    ///                                   どれも「溺れていない（泳いでいない）」と「体の高さ」を見る。高さの線は凪の海面ではなく、船の上なら船の高さ、陸なら波の水面（嵐の波で船ごと海面より数 m 下がるため）。
    /// 確かめは命令の中で Expect を出す（台本の点検 lint が SkillRecorderUiScript*.cs の case を見るので、expect の種類は足さない）。
    /// 🔴 die と違い、生き返った後に Ground()（地面へ下ろす）を呼ばない。呼ぶと海底へ沈めてしまう。
    /// </summary>
    internal sealed partial class SkillRecorderHost
    {
        private GameObject _seaShip;
        private Vector3 _seaDeath;

        private bool SeaFixCmd(string cmd, string arg, string[] a, ref IEnumerator step)
        {
            switch (cmd)
            {
                case "seago": step = SeaGo(a.Length > 0 ? ParseF(a[0], 15f) : 15f); return true;
                case "seaship": step = SeaShip(a.Length > 0 ? a[0] : "Karve", a.Length > 1 ? ParseF(a[1], 15f) : 15f); return true;
                case "seadie": step = SeaDie(a.Length > 0 ? a[0].ToLowerInvariant() : "grave", a.Length > 1 ? a[1].ToLowerInvariant() : "raft"); return true;
            }
            return ConfirmCmd(cmd, arg, a, ref step);   // 2026-11-27 たまった確認待ちの E2E（SkillRecorderUiScriptConfirm.cs）
        }

        private static float Water => ZoneSystem.instance != null ? ZoneSystem.instance.m_waterLevel : 30f;

        private static float NearestShip(Vector3 pos)
        {
            float best = float.PositiveInfinity;
            foreach (IMonoUpdater u in Ship.Instances)
            {
                Ship s = u as Ship;
                if (s == null) continue;
                Vector3 d = s.transform.position - pos; d.y = 0f;
                best = Mathf.Min(best, d.magnitude);
            }
            return best;
        }

        /// <summary>深い海（周り 20m も深い）で、80m 以内に船の無い所を、今いる所から渦巻きに探して飛ぶ。</summary>
        private IEnumerator SeaGo(float depth)
        {
            Player p = Player.m_localPlayer;
            WorldGenerator wg = WorldGenerator.instance;
            if (p == null || wg == null) { Expect("seago", false, "プレイヤーか世界が無い"); yield break; }
            float water = Water;
            Vector3 c = p.transform.position;
            Vector3 to = Vector3.zero;
            bool found = false;
            for (float r = 150f; r <= 6000f && !found; r += 100f)
            {
                int n = Mathf.Max(8, (int)(r / 40f));
                for (int i = 0; i < n && !found; i++)
                {
                    float ang = (i / (float)n) * Mathf.PI * 2f;
                    Vector3 q = new Vector3(c.x + Mathf.Cos(ang) * r, water, c.z + Mathf.Sin(ang) * r);
                    if (q.magnitude > 9500f) continue;
                    bool deep = true;
                    for (int k = 0; k < 5 && deep; k++)
                    {
                        Vector3 o = k == 0 ? Vector3.zero : Quaternion.Euler(0f, k * 90f, 0f) * new Vector3(20f, 0f, 0f);
                        deep = wg.GetHeight(q.x + o.x, q.z + o.z) < water - depth;
                    }
                    if (!deep || NearestShip(q) < 80f) continue;
                    to = q; found = true;
                }
            }
            if (!found) { Expect("seago", false, $"6000m 以内に深さ {depth:0}m の海が無い"); yield break; }
            p.TeleportTo(new Vector3(to.x, water + 0.5f, to.z), p.transform.rotation, true);
            yield return Ready(p, 60f);
            float t0 = Time.realtimeSinceStartup;
            p = Player.m_localPlayer;
            while (p != null && !p.IsSwimming() && Time.realtimeSinceStartup - t0 < 10f) { yield return new WaitForSecondsRealtime(0.25f); p = Player.m_localPlayer; }
            if (p == null) { Expect("seago", false, "プレイヤーが消えた"); yield break; }
            Vector3 at = p.transform.position;
            float floor = wg.GetHeight(at.x, at.z);
            Expect("seago（深い海で泳いでいる・近くに船が無い）", p.IsSwimming() && floor < water - 2f && NearestShip(at) > SeaRespawnConfig.ShipSearch.Value,
                $"泳いでいる={p.IsSwimming()}・体の高さ={at.y:0.0}・海面={water:0.0}・海底={floor:0.0}・いちばん近い船={NearestShip(at):0}m・場所=({at.x:0},{at.z:0})");
        }

        private IEnumerator SeaShip(string prefab, float dist)
        {
            Player p = Player.m_localPlayer;
            GameObject pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(prefab) : null;
            if (p == null || pf == null) { Expect("seaship " + prefab, false, pf == null ? "prefab が無い" : "プレイヤーが無い"); yield break; }
            Vector3 f = p.transform.forward; f.y = 0f;
            if (f.sqrMagnitude < 0.01f) f = Vector3.forward;
            Vector3 at = p.transform.position + f.normalized * dist;
            at.y = Water;
            _seaShip = UnityEngine.Object.Instantiate(pf, at, Quaternion.LookRotation(f.normalized));
            yield return new WaitForSecondsRealtime(3f);   // 浮いて落ち着くのを待つ
            bool ok = _seaShip != null && _seaShip.GetComponent<Ship>() != null;
            Vector3 sp = ok ? _seaShip.transform.position : at;
            Vector3 d = sp - p.transform.position; d.y = 0f;
            Expect("seaship " + prefab + "（40m 以内に船がある）", ok && d.magnitude < SeaRespawnConfig.ShipSearch.Value,
                $"置けた={ok}・距離={d.magnitude:0.0}m・船の高さ={sp.y:0.0}");
        }

        /// <summary>足元の当たり（真下へ 3m）が、どの船のものか。無ければ null。</summary>
        private static Ship UnderFoot(Player p, out string hitName)
        {
            hitName = "なし";
            Vector3 o = p.transform.position + Vector3.up * 0.5f;
            RaycastHit[] hits = Physics.RaycastAll(o, Vector3.down, 3f, ~0, QueryTriggerInteraction.Ignore);
            Array.Sort(hits, (x, y) => x.distance.CompareTo(y.distance));
            foreach (RaycastHit h in hits)
            {
                if (h.collider == null || h.collider.transform.root == p.transform.root) continue;
                hitName = h.collider.name + "@" + h.collider.transform.root.name;
                return h.collider.GetComponentInParent<Ship>();
            }
            return null;
        }

        private IEnumerator SeaDie(string pick, string want)
        {
            string name = $"seadie {pick} {want}";
            Player p = Player.m_localPlayer;
            if (p == null) { Expect(name, false, "プレイヤーが無い"); yield break; }
            _seaDeath = p.transform.position;
            bool swimming = p.IsSwimming();
            p.SetGodMode(false); p.SetGhostMode(false);
            p.SetHealth(1f);   // 「死中に活」で耐えないよう先に 1 に
            p.Damage(new HitData { m_damage = { m_damage = 99999f } });
            Plugin.Log.LogInfo(T + $"uiscript: 海で自分を倒した ({_seaDeath.x:0},{_seaDeath.y:0.0},{_seaDeath.z:0})・泳いでいた={swimming}");
            yield return new WaitForSecondsRealtime(1f);
            p = Player.m_localPlayer;
            bool dead = p == null || p.IsDead();
            bool atSea = SeaRespawn.AtSea;
            RespawnPick k = pick == "start" ? RespawnPick.Start : pick == "bed" ? RespawnPick.Bed : RespawnPick.Grave;
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < 120f)
            {
                if (Aborted()) yield break;
                Player q = Player.m_localPlayer;
                if (q != null && !q.IsDead() && !q.IsTeleporting() && Time.realtimeSinceStartup - t0 > 2f) break;
                if (RespawnChoice.Active && RespawnChoice.Pick == RespawnPick.None) RespawnChoice.Choose(k);
                yield return new WaitForSecondsRealtime(0.5f);
            }
            p = Player.m_localPlayer;
            if (p == null || p.IsDead()) { Expect(name, false, $"倒れた={dead}・120秒たっても生き返らない"); yield break; }
            yield return Ready(p, 30f);
            yield return new WaitForSecondsRealtime(3f);   // 起きた後に足場から落ちて泳ぎ出さないかを見る
            p = Player.m_localPlayer;
            if (p == null) { Expect(name, false, "生き返った後にプレイヤーが消えた"); yield break; }
            p.SetGodMode(true);   // この後の撮影の間に溺れないように
            Vector3 at = p.transform.position;
            float water = Water;
            Ship foot = UnderFoot(p, out string hitName);
            Ship stand = p.GetStandingOnShip();
            Ship on = foot != null ? foot : stand;
            string onName = on != null ? Utils.GetPrefabName(on.gameObject) : "なし";
            Vector3 dd = at - _seaDeath; dd.y = 0f;
            // 2026-11-24 直し: 嵐の波で筏も船も凪の海面（m_waterLevel=30）より 3〜4m 下の谷に入る（3回目の E2E で 25.95・26.90）。
            // 線は凪の海面ではなく、その場の波の水面（Floating.GetLiquidLevel）と、乗っている船の高さにする。
            float surface = Floating.GetLiquidLevel(at, 1f, LiquidType.Water);
            float hull = on != null ? on.transform.position.y : float.NaN;
            string detail = $"倒れた={dead}・海の上と判定={atSea}・足元={hitName}・乗っている船={onName}・泳いでいる={p.IsSwimming()}・体の高さ={at.y:0.00}（波の水面 {surface:0.00}・凪の海面 {water:0.00}・船の高さ {hull:0.00}）・死んだ場所から {dd.magnitude:0.0}m";
            bool dry = !p.IsSwimming() && (on != null ? at.y >= hull - 0.5f : at.y > surface - 0.5f);
            switch (want)
            {
                case "raft":
                    Expect(name + "（死んだ場所の筏の上で起きる）", dead && atSea && dry && on != null && onName == "Raft" && dd.magnitude < 15f, detail);
                    break;
                case "ship":
                    Expect(name + "（近くの船の上で起きる）", dead && atSea && dry && on != null && _seaShip != null && on.gameObject == _seaShip, detail
                        + $"・置いた船={(_seaShip != null ? Utils.GetPrefabName(_seaShip) : "なし")}");
                    break;
                default:   // land: 船を選ばなかったので今までどおり陸（ベッドか初期の場所）
                    {
                        string where = "";
                        if (k == RespawnPick.Start && Game.instance != null && ZoneSystem.instance.GetLocationIcon(Game.instance.m_StartLocation, out Vector3 sp))
                        {
                            Vector3 ds = at - sp; ds.y = 0f;
                            where = $"・初期の場所から {ds.magnitude:0}m";
                            dry &= ds.magnitude < 40f;
                        }
                        Expect(name + "（船ではなく陸で起きる）", dead && dry && on == null && dd.magnitude > 100f, detail + where);
                        break;
                    }
            }
        }
    }
}
