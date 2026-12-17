using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 深層ダンジョンの端の転移（要件 D-07・D-08・2026-11-23 に PoC として作り、2026-11-24 から本番で稼働中（V-633・V-712・V-724））。
    ///
    /// 作者の言葉:「鍵のかかった扉にしよう。そして、海を越えない＆距離制限を設ければ、多分霧の地や極北のダンジョンに飛ぶことはないでしょう。」
    ///   仕様は docs/design/dungeon_spec.md の D-07・D-08（経緯は dungeon_design.md §V「詰め（6回目）」）。
    ///
    /// 仕組み:
    ///   - 部屋を置き終えたあと、行き止まりの蓋（Room.m_endCap）になった出口を全部「転移の口」の候補にする。
    ///   - 口の向き = 部屋の重心 → 蓋。地上の入口からその向きへ EdgeSeaProbe m の中に海があれば、その口は蓋のまま（海の側）。
    ///   - 相手 = その向き（左右 EdgeCone 度）でいちばん近いダンジョン（種類を問わない・ヒルディルの場所は除く）。
    ///     地上の入口どうしを結ぶ線が海を通る相手は飛ばす。EdgeMaxDistance m より遠ければ蓋のまま。
    ///   - 相手が自分より後の段階なら閉じた口（鍵の扉）。開ける条件は TierKeys（沼=沼の鍵を持つ・山以降=前のボスの印）。同じ段階・前の段階はいつも開いている。
    ///   - 着地は相手の同じ層の入口の部屋。相手がまだ読み込まれていなければ相手の地上の入口（未確認）。
    /// </summary>
    internal static class DeepEdge
    {
        internal const string Tag = "[Everheim/深層・端]";
        internal const string RpcTry = "EvhDeep_Try";
        private static readonly float[] Limits = { 100f, 150f, 200f, 250f, 300f, 400f, 600f, 1000f };
        private static readonly float[] Radii = { 0f, 20f, 30f, 40f, 50f, 60f, 80f, 100f };
        private static readonly int[] _mouthsAtR = new int[Radii.Length], _zeroAtR = new int[Radii.Length];
        private static int _rooms, _behind, _seaSkipped;
        private static readonly int[] _sector = new int[8];
        private static float _reachSum;
        private static float _nearestMin = float.MaxValue;
        private static readonly List<float> _nearestList = new List<float>();

        // 検証の累計
        private static int _dungeons, _caps, _sea, _withTarget, _noTarget, _locked, _measured;
        private static readonly int[] _foundAt = new int[Limits.Length];
        private static readonly Dictionary<string, int> _pairs = new Dictionary<string, int>();
        private static readonly HashSet<int> _lockTested = new HashSet<int>();
        private static bool _census, _landingTested;

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v.sqrMagnitude > 1e-6f ? v.normalized : Vector3.zero; }
        private static float XZDist(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        private static IEnumerable<string> Words(string raw) =>
            (raw ?? "").Split(',').Select(w => w.Trim()).Where(w => w.Length > 0);

        internal static int TierOf(string locName)
        {
            if (string.IsNullOrEmpty(locName)) return 0;
            foreach (string ex in Words(DeepDungeonConfig.EdgeExclude.Value))
                if (locName.IndexOf(ex, StringComparison.OrdinalIgnoreCase) >= 0) return 0;
            foreach (string pair in Words(DeepDungeonConfig.DungeonTiers.Value))
            {
                int eq = pair.IndexOf('=');
                if (eq <= 0) continue;
                if (locName.IndexOf(pair.Substring(0, eq).Trim(), StringComparison.OrdinalIgnoreCase) >= 0 &&
                    int.TryParse(pair.Substring(eq + 1).Trim(), out int t)) return t;
            }
            return 0;
        }

        /// <summary>段階 tier の口を開ける条件（kind = "item" / "key"）。無ければ false（条件なし＝開いている）。</summary>
        internal static bool Spec(int tier, out string kind, out string name)
        {
            kind = name = null;
            foreach (string pair in Words(DeepDungeonConfig.TierKeys.Value))
            {
                int eq = pair.IndexOf('='), colon = pair.IndexOf(':');
                if (eq <= 0 || colon <= eq) continue;
                if (!int.TryParse(pair.Substring(0, eq).Trim(), out int t) || t != tier) continue;
                kind = pair.Substring(eq + 1, colon - eq - 1).Trim();
                name = pair.Substring(colon + 1).Trim();
                return true;
            }
            return false;
        }

        private static string ItemSharedName(string prefab)
        {
            GameObject go = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(prefab) : null;
            ItemDrop id = go != null ? go.GetComponent<ItemDrop>() : null;
            return id != null ? id.m_itemData.m_shared.m_name : null;
        }

        /// <summary>req（相手の段階・0 なら開いている）の口を、この持ち物で開けられるか。端末側でも試験でも同じ関数を使う。</summary>
        internal static bool Unlocked(int req, Inventory inv)
        {
            if (req <= 0 || !Spec(req, out string kind, out string name)) return true;
            if (kind == "item")
            {
                string sn = ItemSharedName(name);
                return inv != null && sn != null && inv.HaveItem(sn, false);
            }
            if (kind == "key") return ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey(name);
            return true;
        }

        private static string NeedText(int req)
        {
            if (!Spec(req, out string kind, out string name)) return "";
            string what = kind == "item" ? (ItemSharedName(name) ?? name)
                : name == "defeated_bonemass" ? "$enemy_bonemass"
                : name == "defeated_dragon" ? "$enemy_dragon"
                : name == "defeated_goblinking" ? "$enemy_goblinking"
                : name == "defeated_queen" ? "$enemy_seekerqueen"
                : name;
            return Localization.instance != null ? Localization.instance.Localize("$msg_door_needkey", what) : what;
        }

        internal static bool OwnLocation(DungeonGenerator dg, out ZoneSystem.LocationInstance li)
        {
            li = default;
            return ZoneSystem.instance != null &&
                   ZoneSystem.instance.m_locationInstances.TryGetValue(ZoneSystem.GetZone(dg.transform.position), out li);
        }

        private static bool IsOcean(float x, float z) =>
            WorldGenerator.instance != null && WorldGenerator.instance.GetBiome(x, z) == Heightmap.Biome.Ocean;

        private static bool CrossesSea(Vector3 a, Vector3 b)
        {
            float d = XZDist(a, b);
            int steps = Mathf.Max(1, Mathf.CeilToInt(d / 8f));
            for (int i = 1; i < steps; i++)
            {
                Vector3 p = Vector3.Lerp(a, b, i / (float)steps);
                if (IsOcean(p.x, p.z)) return true;
            }
            return false;
        }

        private static bool SeaSide(Vector3 own, Vector3 dir)
        {
            float probe = DeepDungeonConfig.EdgeSeaProbe.Value;
            for (float d = 10f; d <= probe; d += 5f)
            {
                Vector3 p = own + dir * d;
                if (IsOcean(p.x, p.z)) return true;
            }
            return false;
        }

        private struct Cand { public ZoneSystem.LocationInstance Li; public float D; public Vector3 Dir; public int Tier; }

        private static List<Cand> Candidates(ZoneSystem.LocationInstance own, float max)
        {
            var list = new List<Cand>();
            Vector2s ownZone = ZoneSystem.GetZone(own.m_position);
            foreach (var kv in ZoneSystem.instance.m_locationInstances)
            {
                if (kv.Key == ownZone) continue;
                int t = TierOf(kv.Value.m_location?.m_prefabName);
                if (t <= 0) continue;
                float d = XZDist(own.m_position, kv.Value.m_position);
                if (d < 1f || d > max) continue;
                list.Add(new Cand { Li = kv.Value, D = d, Dir = Flat(kv.Value.m_position - own.m_position), Tier = t });
            }
            list.Sort((a, b) => a.D.CompareTo(b.D));
            return list;
        }

        private static bool FindTarget(ZoneSystem.LocationInstance own, List<Cand> cands, Vector3 dir, out Cand best)
        {
            float cos = Mathf.Cos(DeepDungeonConfig.EdgeCone.Value * Mathf.Deg2Rad);
            foreach (Cand c in cands)
            {
                if (Vector3.Dot(c.Dir, dir) < cos) continue;
                if (CrossesSea(own.m_position, c.Li.m_position)) { _seaSkipped++; continue; }
                best = c;
                return true;
            }
            best = default;
            return false;
        }

        // ───────────────────────── 生成の後: 口を置く

        internal static int Place(DungeonGenerator dg, ZDO zdo, int layer, List<Room> rooms, int n)
        {
            if (!OwnLocation(dg, out var own)) { FirstN.Log("dd_edge_noloc", 3, $"{Tag} 層{layer} 地上の場所が見つからないので口を置かない（{dg.transform.position}）"); return n; }
            string ownName = own.m_location?.m_prefabName ?? "?";
            int ownTier = TierOf(ownName);
            if (ownTier <= 0) { Plugin.Log.LogInfo($"{Tag} 層{layer} {ownName}: 段階の無い場所（ヒルディルなど）なので口を置かない"); return n; }
            bool bench = DeepDungeonConfig.EdgeBench.Value && layer == 1;
            if (bench && !_census) { _census = true; Census(); }

            Vector3 center = Vector3.zero;
            foreach (Room r in rooms) center += r.transform.position;
            center /= Mathf.Max(1, rooms.Count);
            Vector3 g = dg.transform.position;
            Room start = rooms.Count > 0 ? rooms.OrderBy(r => (r.transform.position - g).sqrMagnitude).First() : null;
            Vector3 sp = start != null ? start.transform.position : g;
            Vector3 fwd = Flat(center - sp);
            Vector3 efwd = Flat(sp - g);   // 入口の向き（入口 → 入口の部屋）
            int behind = efwd == Vector3.zero ? 0 : rooms.Count(r => r != start && !r.m_endCap && Vector3.Dot(Flat(r.transform.position - sp), efwd) < 0f);
            int body = rooms.Count(r => !r.m_endCap);
            var sec = new int[8];
            float reach = 0f;
            if (efwd != Vector3.zero)
                foreach (Room r in rooms)
                {
                    if (r.m_endCap || r == start) continue;
                    sec[DeepCircle_GetOpenConnection.Sector(r.transform.position - sp, efwd, 8)]++;
                    reach = Mathf.Max(reach, XZDist(r.transform.position, sp));
                }
            float radius = DeepDungeonConfig.EdgeRadius.Value;
            var mouthDist = new List<float>();   // 海の側でなく相手が見つかった蓋の、入口からの距離（半径を測る用）
            int inner = 0;
            float nearest = float.MaxValue;
            List<Room> caps = rooms.Where(r => r.m_endCap).ToList();
            float max = DeepDungeonConfig.EdgeMaxDistance.Value;
            List<Cand> cands = Candidates(own, Mathf.Max(max, Limits[Limits.Length - 1]));

            int sea = 0, none = 0, open = 0, locked = 0;
            string openName = "-", lockedName = "-";
            var lockedReqs = new HashSet<int>();
            Vector3 firstOpenTarget = Vector3.zero;
            foreach (Room cap in caps)
            {
                Vector3 dir = Flat(cap.transform.position - center);
                if (dir == Vector3.zero) continue;
                if (SeaSide(own.m_position, dir)) { sea++; continue; }
                bool found = FindTarget(own, cands, dir, out Cand t);
                if (bench)
                {
                    _measured++;
                    if (found) for (int k = 0; k < Limits.Length; k++) if (t.D <= Limits[k]) _foundAt[k]++;
                }
                if (!found || t.D > max) { none++; continue; }
                float rd = XZDist(cap.transform.position, sp);
                mouthDist.Add(rd);
                if (rd < radius) { inner++; continue; }
                nearest = Mathf.Min(nearest, rd);
                int req = t.Tier > ownTier ? t.Tier : 0;
                Vector3 pos = cap.transform.position - dir * 1.5f + Vector3.up * 0.2f;
                GameObject go = DeepDungeon.SpawnMarker(req > 0 ? DeepDungeonConfig.EdgeLockedPrefab.Value : DeepDungeonConfig.EdgeOpenPrefab.Value,
                    pos, Quaternion.LookRotation(dir));
                if (go == null) continue;
                zdo.Set($"evh_dd_m{n}", pos);
                zdo.Set($"evh_dd_k{n}", 2);
                zdo.Set($"evh_dd_t{n}", t.Li.m_position);
                zdo.Set($"evh_dd_r{n}", req);
                n++;
                if (req > 0) { locked++; lockedName = DeepDungeon.LastMarkerName; lockedReqs.Add(req); }
                else { open++; openName = DeepDungeon.LastMarkerName; if (firstOpenTarget == Vector3.zero) firstOpenTarget = t.Li.m_position; }
                string key = $"{ownTier}→{t.Tier}{(req > 0 ? "閉" : "開")}";
                if (bench) _pairs[key] = _pairs.TryGetValue(key, out int c0) ? c0 + 1 : 1;
            }
            Plugin.Log.LogInfo($"{Tag} 層{layer} {ownName}(段{ownTier})@({own.m_position.x:F0},{own.m_position.z:F0}) 部屋{body}（入口の後ろ半分{behind}・蓋を除く・円形 {(DeepDungeonConfig.CircleEnabled.Value ? "入" : "切")}）・蓋{caps.Count}: 転移の口{open + locked}（開{open}・閉{locked}・入口から最も近い口 {(nearest < float.MaxValue ? nearest.ToString("F0") + "m" : "-")}）・海の側で蓋{sea}・{max:F0}m 以内に相手なしで蓋{none}・半径{radius:F0}m の内側で蓋{inner}・目印 開={openName} 閉={lockedName}");

            if (bench)
            {
                _rooms += body; _behind += behind; _reachSum += reach;
                for (int k = 0; k < 8; k++) _sector[k] += sec[k];
                for (int k = 0; k < Radii.Length; k++) { int m = mouthDist.Count(d => d >= Radii[k]); _mouthsAtR[k] += m; if (m == 0) _zeroAtR[k]++; }
                if (nearest < float.MaxValue) { _nearestMin = Mathf.Min(_nearestMin, nearest); _nearestList.Add(nearest); }
                _dungeons++; _caps += caps.Count; _sea += sea; _withTarget += open + locked; _noTarget += none; _locked += locked;
                string hist = string.Join("・", Limits.Select((l, k) => $"{l:F0}m {(_measured > 0 ? _foundAt[k] * 100f / _measured : 0f):F0}%"));
                string pairs = string.Join(" ", _pairs.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}×{kv.Value}"));
                Plugin.Log.LogInfo($"{Tag} [試] 累計 墓{_dungeons}: 蓋{_caps}・転移の口{_withTarget}（閉{_locked}）・海の側で蓋{_sea}・上限内に相手なし{_noTarget}・海を越えるので飛ばした相手{_seaSkipped}");
                Plugin.Log.LogInfo($"{Tag} [試] 距離ごとの相手が見つかる割合（海の側を除く {_measured} 口）: {hist}");
                Plugin.Log.LogInfo($"{Tag} [試] 円形（{(DeepDungeonConfig.CircleEnabled.Value ? "入" : "切")}・選んだ{DeepCircle_GetOpenConnection.Picked}回）: 部屋{_rooms}（蓋を除く）のうち入口の後ろ半分 {(_rooms > 0 ? _behind * 100f / _rooms : 0f):F0}%・入口から最も近い転移の口 最小{(_nearestMin < float.MaxValue ? _nearestMin.ToString("F0") : "-")}m（墓ごと {string.Join(",", _nearestList.Select(v => v.ToString("F0")))}）");
                int secSum = Mathf.Max(1, _sector.Sum());
                Plugin.Log.LogInfo($"{Tag} [試] 向きごとの部屋（入口の向き=前から時計回りに8方向・%）: [{string.Join(",", _sector.Select(v => (v * 100f / secSum).ToString("F0")))}]（真後ろ2方向 {(_sector[3] + _sector[4]) * 100f / secSum:F0}%）・入口の部屋から最も遠い部屋 平均{_reachSum / _dungeons:F0}m");
                Plugin.Log.LogInfo($"{Tag} [試] 半径ごとの転移の口（相手が{max:F0}m 以内に見つかる蓋のうち半径の外・墓あたり / 口が0の墓）: " +
                    string.Join("・", Radii.Select((r, k) => $"{r:F0}m {(_mouthsAtR[k] / (float)_dungeons):F1}/{_zeroAtR[k]}")));
                Plugin.Log.LogInfo($"{Tag} [試] 段階の組（自分→相手・開/閉）: {pairs}");
                foreach (int req in lockedReqs) if (_lockTested.Add(req)) LockTest(req);
                if (!_landingTested && firstOpenTarget != Vector3.zero) LandingTest(dg, firstOpenTarget);
            }
            return n;
        }

        // ───────────────────────── 転移（サーバーが着地を決め、端末が鍵を見る）

        /// <summary>
        /// 相手の墓の1層目の選び方（判断だけ・offline_check の DeepEdgePeer が試す）。自分の墓（層は LayerAbove で真上に積む＝XZ が 1m 未満）を外し、
        /// 相手の場所から 100m 以内でいちばん近いもの。無ければ -1。
        /// 前は「100m 以内の最初の1層目」で自分を外しておらず、相手の墓が 81m 先で読み込まれていないとき、自分の1層目を相手と取り違えて
        /// 自分の層5の入口へ戻した（2026-11-27 の E2E 2回目の C2・I6。TargetLoaded も同じ理由で「読み込み済み」と誤り、相手を読み込ませて待つ処理が働かなかった）。
        /// </summary>
        internal static int PickPeer(IList<Vector3> roots, Vector3 me, bool hasMe, Vector3 target)
        {
            int best = -1;
            float bd = float.MaxValue;
            for (int i = 0; i < roots.Count; i++)
            {
                if (hasMe && XZDist(roots[i], me) < 1f) continue;   // 自分の墓
                float dd = XZDist(roots[i], target);
                if (dd < 100f && dd < bd) { bd = dd; best = i; }
            }
            return best;
        }

        /// <summary>読み込まれている相手の墓の1層目（PickPeer）。ready なら、作り直しの途中（KConv）の物は数えない。</summary>
        private static DungeonGenerator PeerRoot(DungeonGenerator from, Vector3 target, bool ready)
        {
            var list = DeepDungeon.Live.Where(d => d != null && DeepDungeon.LayerOf(d) == 1 && DeepDungeon.Rooms(d).Count > 0
                                                   && (!ready || d.GetComponent<ZNetView>()?.GetZDO()?.GetInt(DeepDungeon.KConv, 0) != 1)).ToList();
            int i = PickPeer(list.Select(d => d.transform.position).ToList(), from != null ? from.transform.position : Vector3.zero, from != null, target);
            return i >= 0 ? list[i] : null;
        }

        internal static Vector3 Landing(DungeonGenerator from, Vector3 target)
        {
            int layer = Mathf.Max(1, DeepDungeon.LayerOf(from));
            DungeonGenerator b = PeerRoot(from, target, false);
            if (b == null) return target + Vector3.up;   // 相手が読み込まれていない: 地上の入口（未確認）
            DungeonGenerator cur = b;
            for (int l = 2; l <= layer; l++)
            {
                DungeonGenerator next = DeepDungeon.LayerAbove(cur, create: true);
                if (next == null) break;
                cur = next;
            }
            return DeepDungeon.StartPos(cur);
        }

        internal static bool TargetLoaded(DungeonGenerator from, Vector3 target) => PeerRoot(from, target, true) != null;

        private sealed class Wait { public DeepDungeon.Visitor Peer; public DungeonGenerator From; public Vector3 Target; public int Req; public float Until; }
        private static readonly Dictionary<long, Wait> Waits = new Dictionary<long, Wait>();

        /// <summary>
        /// 専用サーバーでは相手の墓が読み込まれていない（人が近くにいない）ので、相手の1層目の生成器を読み込ませ、最大10秒待ってから送る（2026-11-26）。
        /// 待たないと Landing が相手の地上の入口を返し、同じ層へ着けなかった。相手の生成器が見つからなければ false（今までどおり地上の入口へ）。
        /// </summary>
        internal static bool Defer(DeepDungeon.Visitor peer, DungeonGenerator from, Vector3 target, int req)
        {
            if (!DeepServerLoad.On || Waits.ContainsKey(peer.m_uid)) return Waits.ContainsKey(peer.m_uid);
            ZDO z = DeepServerLoad.FindLayer1(target);
            if (z == null) return false;
            DeepServerLoad.Add(z, 60f);
            Waits[peer.m_uid] = new Wait { Peer = peer, From = from, Target = target, Req = req, Until = Time.time + 10f };
            Plugin.Log.LogInfo($"{Tag} {peer.m_playerName} の転移の相手（{target.x:F0},{target.z:F0}）をサーバーに読み込ませて待つ");
            return true;
        }

        /// <summary>見回りから毎回: 相手が読み込まれた（作り直しが済んで1層目になった）ら送る。10秒で読み込めなければ地上の入口へ。</summary>
        internal static void TickDeferred()
        {
            if (Waits.Count == 0) return;
            foreach (var kv in Waits.ToList())
            {
                Wait w = kv.Value;
                bool ready = TargetLoaded(w.From, w.Target);
                if (!ready && Time.time < w.Until) continue;
                Waits.Remove(kv.Key);
                if (w.From == null) continue;
                Vector3 to = Landing(w.From, w.Target);
                ZRoutedRpc.instance.InvokeRoutedRPC(w.Peer.m_uid, RpcTry, to, w.Req);
                Plugin.Log.LogInfo($"{Tag} {w.Peer.m_playerName} が端の口に着いた（段{w.Req}{(w.Req > 0 ? "・鍵は端末で見る" : "・開いている")}・相手{(ready ? "を読み込めた" : "を10秒で読み込めず地上の入口へ")}）→ {to}");
            }
        }

        internal static void RegisterRpc()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.Register(RpcTry, new Action<long, Vector3, int>((sender, pos, req) =>
            {
                Player p = Player.m_localPlayer;
                if (p == null) return;
                if (Unlocked(req, p.GetInventory())) p.TeleportTo(pos, p.transform.rotation, true);
                else p.Message(MessageHud.MessageType.Center, NeedText(req));
            }));
        }

        // ───────────────────────── 検証

        /// <summary>段階の違うダンジョンが EdgeMaxDistance 以内で、海を越えずに並ぶ組を近い順に k 組（両方の場所）。</summary>
        internal static List<KeyValuePair<string, Vector3>> PairSites(int k)
        {
            var res = new List<KeyValuePair<string, Vector3>>();
            if (ZoneSystem.instance == null) return res;
            float max = DeepDungeonConfig.EdgeMaxDistance.Value;
            var forest = new List<ZoneSystem.LocationInstance>();
            var swamp = new List<ZoneSystem.LocationInstance>();
            foreach (var li in ZoneSystem.instance.m_locationInstances.Values)
            {
                int t = TierOf(li.m_location?.m_prefabName);
                if (t == 2) forest.Add(li); else if (t == 3) swamp.Add(li);   // 生成器を持つ黒い森と沼の墓だけ（深層の対象）
            }
            var pairs = new List<(float d, ZoneSystem.LocationInstance a, ZoneSystem.LocationInstance b)>();
            foreach (var a in forest)
                foreach (var b in swamp)
                {
                    float d = XZDist(a.m_position, b.m_position);
                    if (d <= max) pairs.Add((d, a, b));
                }
            pairs.Sort((x, y) => x.d.CompareTo(y.d));
            var used = new HashSet<Vector2s>();
            int got = 0;
            foreach (var p in pairs)
            {
                if (got >= k) break;
                Vector2s za = ZoneSystem.GetZone(p.a.m_position), zb = ZoneSystem.GetZone(p.b.m_position);
                if (used.Contains(za) || used.Contains(zb) || CrossesSea(p.a.m_position, p.b.m_position)) continue;
                used.Add(za); used.Add(zb); got++;
                res.Add(new KeyValuePair<string, Vector3>(p.a.m_location.m_prefabName, p.a.m_position));
                res.Add(new KeyValuePair<string, Vector3>(p.b.m_location.m_prefabName, p.b.m_position));
                Plugin.Log.LogInfo($"{Tag} [試] 段階の違う組を先に生成: {p.a.m_location.m_prefabName}({p.a.m_position.x:F0},{p.a.m_position.z:F0}) と {p.b.m_location.m_prefabName}({p.b.m_position.x:F0},{p.b.m_position.z:F0}) {p.d:F0}m");
            }
            Plugin.Log.LogInfo($"{Tag} [試] 黒い森と沼の墓が {max:F0}m 以内に並ぶ組: {pairs.Count}（先に生成するのは {got} 組）");
            return res;
        }

        private static void Census()
        {
            var byName = new Dictionary<string, int>();
            foreach (var kv in ZoneSystem.instance.m_locationInstances)
            {
                string nm = kv.Value.m_location?.m_prefabName ?? "";
                if (TierOf(nm) <= 0 && nm.IndexOf("Hildir", StringComparison.OrdinalIgnoreCase) < 0 &&
                    nm.IndexOf("Crypt", StringComparison.OrdinalIgnoreCase) < 0 && nm.IndexOf("Cave", StringComparison.OrdinalIgnoreCase) < 0 &&
                    nm.IndexOf("Dvergr", StringComparison.OrdinalIgnoreCase) < 0 && nm.IndexOf("Fortress", StringComparison.OrdinalIgnoreCase) < 0) continue;
                byName[nm] = byName.TryGetValue(nm, out int c) ? c + 1 : 1;
            }
            Plugin.Log.LogInfo($"{Tag} [試] ダンジョンらしい場所の名前（名前×数=段階）: " +
                string.Join(" ", byName.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}×{kv.Value}={TierOf(kv.Key)}")));
            for (int t = 2; t <= 7; t++) if (_lockTested.Add(t)) LockTest(t);
            {
                var rng = new System.Random(1);
                int ocean = 0, nearSea = 0, sunk = 0;
                for (int i = 0; i < 2000; i++)
                {
                    float x = (float)(rng.NextDouble() * 20000 - 10000), z = (float)(rng.NextDouble() * 20000 - 10000);
                    if (x * x + z * z > 1e8f) { i--; continue; }
                    if (IsOcean(x, z)) ocean++;
                }
                foreach (var li in ZoneSystem.instance.m_locationInstances.Values)
                {
                    if (TierOf(li.m_location?.m_prefabName) != 3) continue;
                    sunk++;
                    for (int a = 0; a < 16; a++)
                    {
                        Vector3 d = Quaternion.Euler(0, a * 22.5f, 0) * Vector3.forward;
                        if (SeaSide(li.m_position, d)) { nearSea++; break; }
                    }
                }
                Plugin.Log.LogInfo($"{Tag} [試] 海の判定の点検: 世界の2000点のうち海 {ocean * 100f / 2000f:F0}%・沼の墓 {sunk} か所のうち、どれかの向き {DeepDungeonConfig.EdgeSeaProbe.Value:F0}m 以内に海があるもの {nearSea}");
            }
            foreach (string names in new[] { DeepDungeonConfig.EdgeOpenPrefab.Value, DeepDungeonConfig.EdgeLockedPrefab.Value })
                Plugin.Log.LogInfo($"{Tag} [試] 目印の候補 {names}: " +
                    string.Join(" ", Words(names).Select(w => $"{w}={(ZNetScene.instance.GetPrefab(w) != null ? "ある" : "無い")}")));
        }

        private static void LockTest(int req)
        {
            if (!Spec(req, out string kind, out string name)) { Plugin.Log.LogInfo($"{Tag} [試] 鍵 段{req}: 条件が無い（いつも開いている）"); return; }
            bool before, after;
            if (kind == "item")
            {
                var inv = new Inventory("evh_edge_test", null, 8, 4);
                before = Unlocked(req, inv);
                GameObject pf = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(name) : null;
                bool added = pf != null && inv.AddItem(pf, 1);
                after = Unlocked(req, inv);
                Plugin.Log.LogInfo($"{Tag} [試] 鍵 段{req}（持ち物 {name}{(added ? "" : "・持たせられなかった")}）: 持たない→{(before ? "開" : "閉")} / 持つ→{(after ? "開" : "閉")}");
            }
            else
            {
                ZoneSystem zs = ZoneSystem.instance;
                bool had = zs.GetGlobalKey(name);
                if (had) zs.RemoveGlobalKey(name);
                before = Unlocked(req, null);
                zs.SetGlobalKey(name);
                after = Unlocked(req, null);
                if (!had) zs.RemoveGlobalKey(name);
                Plugin.Log.LogInfo($"{Tag} [試] 鍵 段{req}（ボスの印 {name}）: 印なし→{(before ? "開" : "閉")} / 印あり→{(after ? "開" : "閉")}（試験の後は元に戻した）");
            }
        }

        private static void LandingTest(DungeonGenerator from, Vector3 target)
        {
            DungeonGenerator b = PeerRoot(from, target, false);
            Vector3 to = Landing(from, target);
            Plugin.Log.LogInfo($"{Tag} [試] 開いた口の着地: 相手({target.x:F0},{target.z:F0}) → {to}（{(b != null ? $"相手の入口の部屋・層{DeepDungeon.LayerAt(to)}" : "相手が読み込まれていないので地上の入口")}）");
            if (b != null) _landingTested = true;
        }
    }
}
