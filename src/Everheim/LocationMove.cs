using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 施設（ロケーション）を、今のワールドのまま別の場所へ移す（2026-11-19）。
    ///
    /// 作者の言葉:「いや、このワールドでやるけど、どちらかというとハルドールの場所を変えるAPIを用意する方が手っ取り早いと思う。
    ///   ハルドールはいろんな機能を持たせている重要な存在だから。」「お願い、施設を移すコマンドを並列セッションで作って」
    ///
    /// 仕組み（ZoneSystem を逆コンパイルして確認・Valheim 1.0）:
    ///   ロケーションは ZoneSystem.m_locationInstances（ゾーン → LocationInstance{m_location, m_position, m_placed}）にある。
    ///   m_placed=false の行は、そのゾーンが初めて生成されるとき PlaceLocations が建てる。ワールドの保存はこの表（位置と建ったか）そのもの。
    ///   だから「元の行を消して、行き先に未生成の行を登録する」だけで移る。行き先のゾーンがもう生成済みなら、そのゾーンの物を全部消して
    ///   未生成に戻す（次に誰かが近づいたとき、バニラの生成で木や岩を避けて建つ）。元の場所がもう建っていたら、そのゾーンも同じく作り直す。
    ///   🔴 プレイヤーの建てた物（creator のある ZDO）・墓があるゾーンは作り直さない（force でだけ通す）。近くに人がいるときもしない。
    ///   🔴 ハルドールのような一つだけの施設（m_unique）は、候補の行が何か所もある（建った1つ以外は建った時点で消える）。全部消してから1行足す。
    ///
    /// 聖花の導き（Guidance.cs）との関係: 導きはサーバーの表を引く（Game.DiscoverClosestLocation）ので、表を直せば新しい場所を指す。
    ///   古い場所へ導かれた人の地図の印は、ワールドの印 everheim_locmove_&lt;prefab&gt; &lt;印の番号&gt; を見て、導きの側が消して導き直す。
    ///
    /// 使い方（サーバーの BepInEx/EverheimOps/location_orders.txt に1行ずつ書く。5秒以内に読み、結果を location_log.txt に足して消す）:
    ///   status &lt;prefab&gt;                                  その施設の行（位置・建ったか・ゾーンが生成済みか・スポーンからの距離）
    ///   candidates &lt;prefab&gt; [件数=10] [最大距離=1500]       スポーンの近くで建てられる場所（バイオーム・高さ・傾き・海を渡らずに歩けるか）
    ///   move &lt;prefab&gt; &lt;x&gt; &lt;z&gt; [from &lt;fx&gt; &lt;fz&gt;] [force]  移す（一つだけの施設は全部の行を、それ以外は from に一番近い1行を）
    ///   save                                             すぐ保存する
    /// クリエイティブの /ev からも同じ: ev moveloc &lt;上の1行&gt;（サーバーが管理者にだけ答える）。
    /// </summary>
    internal static class LocationMove
    {
        internal const string Tag = "[LocMove]";
        private const string RpcAsk = "Everheim_LocMove";
        private const string RpcAns = "Everheim_LocMoveAns";
        internal const string MovedKeyPrefix = "everheim_locmove_";
        private const float WaterLevel = 30f;
        private const float PeopleRange = 200f;

        private static float _nextPoll;
        private static bool _registered;

        internal static string Dir => Path.Combine(Paths.BepInExRootPath, "EverheimOps");
        internal static string OrderPath => Path.Combine(Dir, "location_orders.txt");
        internal static string LogPath => Path.Combine(Dir, "location_log.txt");

        /// <summary>ワールドの印（値＝移した番号）。導きの側が読む。</summary>
        internal static string MovedKey(string prefab) => (MovedKeyPrefix + prefab).ToLowerInvariant();

        // ---- 反射（private の当たり先） ----
        private static readonly MethodInfo MGetLocation = AccessTools.Method(typeof(ZoneSystem), "GetLocation", new[] { typeof(string) });
        private static readonly MethodInfo MRegister = AccessTools.Method(typeof(ZoneSystem), "RegisterLocation");
        private static readonly MethodInfo MSendIcons = AccessTools.Method(typeof(ZoneSystem), "SendLocationIcons");
        private static readonly FieldInfo FGenerated = AccessTools.Field(typeof(ZoneSystem), "m_generatedZones");
        private static readonly FieldInfo[] FCaches =
        {
            AccessTools.Field(typeof(ZoneSystem), "m_locationIDCache"),
            AccessTools.Field(typeof(ZoneSystem), "m_locationGroupCache"),
            AccessTools.Field(typeof(ZoneSystem), "m_locationMaxGroupCache"),
        };
        private static readonly MethodInfo MFindObjects = AccessTools.Method(typeof(ZDOMan), "FindObjects");

        internal static string Missing()
        {
            var m = new List<string>();
            if (MGetLocation == null) m.Add("ZoneSystem.GetLocation(string)");
            if (MRegister == null) m.Add("ZoneSystem.RegisterLocation");
            if (MSendIcons == null) m.Add("ZoneSystem.SendLocationIcons");
            if (FGenerated == null) m.Add("ZoneSystem.m_generatedZones");
            if (FCaches.Any(f => f == null)) m.Add("ZoneSystem の場所キャッシュ");
            if (MFindObjects == null) m.Add("ZDOMan.FindObjects");
            return m.Count == 0 ? "-" : string.Join(",", m);
        }

        // ------------------------------------------------------------ 指示のファイル（サーバー）

        private static readonly List<Vector2s> _gen = new List<Vector2s>();
        private static float _genUntil;
        private static readonly MethodInfo MSpawnZone = AccessTools.Method(typeof(ZoneSystem), "SpawnZone");

        /// <summary>検証用の generate の続き（毎フレーム）。地形の準備ができるまで SpawnZone が false を返すので、できるまで呼ぶ。</summary>
        private static void PumpGenerate()
        {
            if (_gen.Count == 0 || ZoneSystem.instance == null || MSpawnZone == null) return;
            var zs = ZoneSystem.instance;
            for (int i = _gen.Count - 1; i >= 0; i--)
            {
                Vector2s zone = _gen[i];
                object[] args = { zone, ZoneSystem.SpawnMode.Ghost, null };
                if (Generated(zs).Contains(zone) || (bool)MSpawnZone.Invoke(zs, args))
                {
                    _gen.RemoveAt(i);
                    zs.m_locationInstances.TryGetValue(zone, out var li);
                    Plugin.Log.LogInfo($"{Tag} 生成した: ゾーン{zone}・表の行={(li.m_location != null ? li.m_location.m_prefabName + (li.m_placed ? "（建った）" : "（まだ）") : "無し")}");
                }
            }
            if (_gen.Count > 0 && Time.unscaledTime > _genUntil)
            {
                Plugin.Log.LogWarning($"{Tag} 生成できなかった（60秒）: {string.Join(" ", _gen)}");
                _gen.Clear();
            }
        }

        internal static void Poll()
        {
            if (ZNet.instance != null && ZNet.instance.IsServer()) PumpGenerate();
            if (Time.unscaledTime < _nextPoll) return;
            _nextPoll = Time.unscaledTime + 5f;
            ZNet z = ZNet.instance;
            ZoneSystem zs = ZoneSystem.instance;
            if (z == null || !z.IsServer() || zs == null || ZDOMan.instance == null || !zs.LocationsGenerated) return;
            if (!File.Exists(OrderPath)) return;
            string[] lines;
            try
            {
                lines = File.ReadAllLines(OrderPath, Encoding.UTF8);
                File.Delete(OrderPath);
            }
            catch (Exception e)
            {
                FirstN.Log("locmove_read", 3, $"{Tag} 指示のファイルが読めない: {e.Message}");
                return;
            }
            var sb = new StringBuilder();
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                string ans;
                try { ans = Execute(line); }
                catch (Exception e) { ans = "!落ちた: " + e; }
                sb.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] > {line}");
                sb.AppendLine(ans.TrimEnd());
                foreach (string l in ans.TrimEnd().Split('\n'))
                    Plugin.Log.LogInfo($"{Tag} {l.TrimEnd()}");
            }
            try { File.AppendAllText(LogPath, sb.ToString(), Encoding.UTF8); }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag} 結果のファイルに書けない: {e.Message}"); }
        }

        // ------------------------------------------------------------ /ev moveloc（管理者 → サーバー）

        internal static void Register()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.Register(RpcAsk, new Action<long, string>(RPC_Ask));
            ZRoutedRpc.instance.Register(RpcAns, new Action<long, string>(RPC_Ans));
            _registered = true;
        }

        /// <summary>/ev の続き。扱わないコマンドなら null。</summary>
        internal static string RunEv(Player p, string[] a)
        {
            string c = a[0].ToLowerInvariant();
            if (c != "moveloc" && c != "locmove") return null;
            if (a.Length < 2) return "書き方: moveloc status|candidates|move|save …（例 moveloc candidates Vendor_BlackForest）";
            string line = string.Join(" ", a.Skip(1));
            ZNet z = ZNet.instance;
            if (z != null && z.IsServer()) return Execute(line);
            if (!_registered || ZRoutedRpc.instance == null || z == null) return "サーバーとつながっていない";
            ZNetPeer server = z.GetServerPeer();
            if (server == null) return "サーバーとつながっていない";
            ZRoutedRpc.instance.InvokeRoutedRPC(server.m_uid, RpcAsk, line);
            return "サーバーに頼んだ…";
        }

        private static void RPC_Ask(long sender, string line)
        {
            try
            {
                ZNet z = ZNet.instance;
                if (z == null || !z.IsServer()) return;
                ZNetPeer peer = z.GetPeer(sender);
                bool admin = peer != null && peer.m_socket != null && z.IsAdmin(peer.m_socket.GetHostName());
                string ans = admin ? Execute(line) : "!管理者ではない";
                if (admin) Plugin.Log.LogInfo($"{Tag} /ev から: {line}\n{ans}");
                ZRoutedRpc.instance.InvokeRoutedRPC(sender, RpcAns, ans);
            }
            catch (Exception e) { FirstN.Log("locmove_ask", 3, $"{Tag} 頼まれごとで落ちた: {e.Message}"); }
        }

        private static void RPC_Ans(long sender, string ans)
        {
            if (Console.instance == null) return;
            foreach (string l in (ans ?? "").TrimEnd().Split('\n'))
                Console.instance.AddString(l.TrimEnd());
        }

        // ------------------------------------------------------------ 本体（サーバーで走る）

        internal static string Execute(string line)
        {
            ZoneSystem zs = ZoneSystem.instance;
            if (zs == null || ZNet.instance == null || !ZNet.instance.IsServer()) return "!サーバーではない";
            string miss = Missing();
            if (miss != "-") return "!当たり先が足りない: " + miss;
            string[] a = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (a.Length == 0) return "!空";
            switch (a[0].ToLowerInvariant())
            {
                case "status": return a.Length >= 2 ? Status(zs, a[1]) : "!書き方: status <prefab>";
                case "candidates":
                case "cand":
                    if (a.Length < 2) return "!書き方: candidates <prefab> [件数] [最大距離]";
                    return Candidates(zs, a[1], a.Length >= 3 ? Int(a[2], 10) : 10, a.Length >= 4 ? Flt(a[3], 1500f) : 1500f);
                case "move": return Move(zs, a);
                case "guide":
                {
                    // 聖花の導き（Game.RPC_DiscoverClosestLocation → ZoneSystem.FindClosestLocation）がその点から引く先
                    if (a.Length < 2) return "!書き方: guide <prefab> [x z]";
                    Vector3 from = Spawn(zs);
                    if (a.Length >= 4 && TryF(a[2], out float gx) && TryF(a[3], out float gz)) from = new Vector3(gx, 0f, gz);
                    if (!zs.FindClosestLocation(a[1], from, out var c)) return $"!{a[1]} が表に無い（導きは「見つからない」になる）";
                    return $"導きの行き先: ({from.x:0},{from.z:0}) から {a[1]} → ({c.m_position.x:0},{c.m_position.z:0})・{Dist2D(from, c.m_position):0}m・建った={(c.m_placed ? "はい" : "まだ")}";
                }
                case "generate":
                {
                    // 検証用: そのゾーンをサーバーで生成させる（人が近づいたときと同じ SpawnZone(Ghost)）。数フレームかかるので見回りで続ける
                    if (!PointArg(zs, a, out Vector3 gp)) return "!書き方: generate <x> <z> または generate <prefab>（その施設の一番近い行）";
                    var zone = ZoneSystem.GetZone(gp);
                    if (Generated(zs).Contains(zone)) return $"ゾーン{zone}はもう生成済み";
                    _gen.Add(zone);
                    _genUntil = Time.unscaledTime + 60f;
                    return $"ゾーン{zone}の生成を頼んだ（終わったらログに『生成した』が出る）";
                }
                case "zone":
                {
                    // 検証用: そのゾーンの物を名前で数える
                    if (!PointArg(zs, a, out Vector3 gp)) return "!書き方: zone <x> <z> または zone <prefab>";
                    var zone = ZoneSystem.GetZone(gp);
                    var names = ZoneZdos(zone).Select(d => ZNetScene.instance?.GetPrefab(d.GetPrefab())?.name ?? d.GetPrefab().ToString())
                        .GroupBy(s => s).OrderByDescending(g => g.Count()).Select(g => $"{g.Key}×{g.Count()}");
                    zs.m_locationInstances.TryGetValue(zone, out var li);
                    return $"ゾーン{zone}: 生成済み={(Generated(zs).Contains(zone) ? "はい" : "いいえ")}・表の行={(li.m_location != null ? li.m_location.m_prefabName + (li.m_placed ? "（建った）" : "（まだ）") : "無し")}・物: " +
                           string.Join(", ", names.Take(25));
                }
                case "save":
                    ZNet.instance.Save(false);
                    return "保存を始めた";
                default: return "!知らない指示: " + a[0] + "（status / candidates / move / save）";
            }
        }

        private static ZoneSystem.ZoneLocation Loc(ZoneSystem zs, string prefab)
        {
            var l = MGetLocation.Invoke(zs, new object[] { prefab }) as ZoneSystem.ZoneLocation;
            if (l != null) return l;
            return zs.m_locations?.FirstOrDefault(x => x != null && string.Equals(x.m_prefabName, prefab, StringComparison.OrdinalIgnoreCase));
        }

        private static Vector3 Spawn(ZoneSystem zs)
        {
            foreach (var li in zs.m_locationInstances.Values)
                if (li.m_location != null && li.m_location.m_prefabName == "StartTemple") return li.m_position;
            return Vector3.zero;
        }

        private static HashSet<Vector2s> Generated(ZoneSystem zs) => (HashSet<Vector2s>)FGenerated.GetValue(zs);

        private static List<KeyValuePair<Vector2s, ZoneSystem.LocationInstance>> Rows(ZoneSystem zs, string prefab) =>
            zs.m_locationInstances.Where(kv => kv.Value.m_location != null &&
                                               string.Equals(kv.Value.m_location.m_prefabName, prefab, StringComparison.OrdinalIgnoreCase)).ToList();

        private static string Status(ZoneSystem zs, string prefab)
        {
            var loc = Loc(zs, prefab);
            if (loc == null) return "!そんな施設は無い: " + prefab;
            Vector3 sp = Spawn(zs);
            var gen = Generated(zs);
            var rows = Rows(zs, prefab).OrderBy(kv => Dist2D(kv.Value.m_position, sp)).ToList();
            var sb = new StringBuilder();
            sb.AppendLine($"{loc.m_prefabName}: {rows.Count}行（一つだけ={(loc.m_unique ? "はい" : "いいえ")}・半径 外{loc.m_exteriorRadius:0}/内{loc.m_interiorRadius:0}・" +
                          $"地図の印={(loc.m_iconAlways ? "いつも" : loc.m_iconPlaced ? "建ったら" : "無し")}）スポーン=({sp.x:0},{sp.z:0})");
            zs.GetGlobalKey(MovedKey(loc.m_prefabName), out string stamp);
            if (!string.IsNullOrEmpty(stamp)) sb.AppendLine($"  移した印: {MovedKey(loc.m_prefabName)} {stamp}");
            foreach (var kv in rows)
                sb.AppendLine($"  ({kv.Value.m_position.x:0},{kv.Value.m_position.z:0}) ゾーン{kv.Key} 建った={(kv.Value.m_placed ? "はい" : "まだ")} " +
                              $"ゾーン生成済み={(gen.Contains(kv.Key) ? "はい" : "いいえ")} スポーンから{Dist2D(kv.Value.m_position, sp):0}m");
            return sb.ToString();
        }

        // ------------------------------------------------------------ 候補を探す

        private static readonly Dictionary<string, List<Vector3>> _lastCands = new Dictionary<string, List<Vector3>>();

        private struct Cand
        {
            public Vector3 Pos; public float Dist; public bool Walk; public bool Gen; public float Delta;
        }

        private static string Candidates(ZoneSystem zs, string prefab, int count, float maxDist)
        {
            var loc = Loc(zs, prefab);
            if (loc == null) return "!そんな施設は無い: " + prefab;
            WorldGenerator wg = WorldGenerator.instance;
            if (wg == null) return "!WorldGenerator が無い";
            Vector3 sp = Spawn(zs);
            var gen = Generated(zs);
            float r = Mathf.Max(loc.m_exteriorRadius, loc.m_interiorRadius);
            Vector2s sz = ZoneSystem.GetZone(sp);
            int n = Mathf.CeilToInt(maxDist / 64f) + 1;
            var found = new List<Cand>();
            int sawBiome = 0, blockedBuild = 0;
            for (int dx = -n; dx <= n; dx++)
            for (int dy = -n; dy <= n; dy++)
            {
                var zone = new Vector2s(sz.x + dx, sz.y + dy);
                Vector3 zc = ZoneSystem.GetZonePos(zone);
                if (Dist2D(zc, sp) > maxDist) continue;
                if (zs.m_locationInstances.TryGetValue(zone, out var other) &&
                    !string.Equals(other.m_location?.m_prefabName, loc.m_prefabName, StringComparison.OrdinalIgnoreCase)) continue;
                Cand best = default;
                bool any = false;
                float step = Mathf.Max(4f, (32f - r) / 2f);
                for (float ox = -32f + r; ox <= 32f - r + 0.01f; ox += step)
                for (float oz = -32f + r; oz <= 32f - r + 0.01f; oz += step)
                {
                    Vector3 p = new Vector3(zc.x + ox, 0f, zc.z + oz);
                    if ((wg.GetBiome(p) & loc.m_biome) == 0) continue;
                    sawBiome++;
                    if (!Fits(wg, loc, p, r, out float delta)) continue;
                    if (!any || delta < best.Delta)
                    {
                        best = new Cand { Pos = p, Delta = delta };
                        any = true;
                    }
                }
                if (!any) continue;
                best.Gen = gen.Contains(zone);
                if (best.Gen && Blockers(zone, out _) > 0) { blockedBuild++; continue; }
                best.Pos.y = wg.GetHeight(best.Pos.x, best.Pos.z);
                best.Dist = Dist2D(best.Pos, sp);
                best.Walk = Walkable(wg, sp, best.Pos);
                found.Add(best);
            }
            var top = found.OrderByDescending(c => c.Walk).ThenBy(c => c.Dist).Take(Mathf.Max(1, count)).ToList();
            _lastCands[loc.m_prefabName.ToLowerInvariant()] = top.Select(c => c.Pos).ToList();
            var sb = new StringBuilder();
            sb.AppendLine($"{loc.m_prefabName} の候補: スポーン({sp.x:0},{sp.z:0})から {maxDist:0}m 以内・{found.Count}か所" +
                          $"（バイオームが合う点={sawBiome}・人の建てた物があり外した={blockedBuild}）。並びは 歩いて行ける→近い順");
            int i = 1;
            foreach (var c in top)
                sb.AppendLine($"  {i++}. ({c.Pos.x:0},{c.Pos.z:0}) スポーンから{c.Dist:0}m・方角{Bearing(sp, c.Pos)}・高さ{c.Pos.y - WaterLevel:0}m・" +
                              $"傾き差{c.Delta:0.0}m・歩いて行ける={(c.Walk ? "はい" : "いいえ（海を挟む）")}・ゾーン生成済み={(c.Gen ? "はい（作り直す）" : "いいえ")}" +
                              $"  → move {loc.m_prefabName} {c.Pos.x:0} {c.Pos.z:0}（= move {loc.m_prefabName} cand {i - 1}）");
            return sb.ToString();
        }

        /// <summary>高さ・傾きが、その施設の生成の条件に合うか（ZoneLocation の min/max）。</summary>
        private static bool Fits(WorldGenerator wg, ZoneSystem.ZoneLocation loc, Vector3 p, float r, out float delta)
        {
            float h = wg.GetHeight(p.x, p.z);
            float alt = h - WaterLevel;
            delta = 0f;
            if (alt < Mathf.Max(loc.m_minAltitude, 1f)) return false;
            if (loc.m_maxAltitude > loc.m_minAltitude && alt > loc.m_maxAltitude) return false;
            float lo = h, hi = h;
            for (int k = 0; k < 8; k++)
            {
                float ang = k * Mathf.PI / 4f;
                float y = wg.GetHeight(p.x + Mathf.Cos(ang) * r, p.z + Mathf.Sin(ang) * r);
                if (y < WaterLevel + 1f) return false;
                lo = Mathf.Min(lo, y);
                hi = Mathf.Max(hi, y);
            }
            delta = hi - lo;
            if (loc.m_maxTerrainDelta > 0f && delta > loc.m_maxTerrainDelta) return false;
            if (delta < loc.m_minTerrainDelta) return false;
            return true;
        }

        /// <summary>スポーンから真っすぐ歩いて、海（水面より下）を通らずに着くか。島が同じかの目安。</summary>
        private static bool Walkable(WorldGenerator wg, Vector3 a, Vector3 b)
        {
            float d = Dist2D(a, b);
            int steps = Mathf.Max(1, Mathf.CeilToInt(d / 8f));
            for (int i = 0; i <= steps; i++)
            {
                Vector3 p = Vector3.Lerp(a, b, i / (float)steps);
                if (wg.GetHeight(p.x, p.z) < WaterLevel + 0.5f) return false;
            }
            return true;
        }

        // ------------------------------------------------------------ 移す

        private static string Move(ZoneSystem zs, string[] a)
        {
            if (a.Length < 4) return "!書き方: move <prefab> <x> <z> [from <fx> <fz>] [force]";
            var loc = Loc(zs, a[1]);
            if (loc == null) return "!そんな施設は無い: " + a[1];
            float x, z;
            if (a[2].Equals("cand", StringComparison.OrdinalIgnoreCase))
            {
                if (!_lastCands.TryGetValue(loc.m_prefabName.ToLowerInvariant(), out var cl) || cl.Count == 0) return "!先に candidates " + loc.m_prefabName;
                int ci = Int(a[3], 0);
                if (ci < 1 || ci > cl.Count) return $"!候補の番号は 1〜{cl.Count}";
                x = cl[ci - 1].x;
                z = cl[ci - 1].z;
            }
            else if (!TryF(a[2], out x) || !TryF(a[3], out z)) return "!座標が読めない";
            bool force = a.Any(s => s.Equals("force", StringComparison.OrdinalIgnoreCase));
            Vector3? from = null;
            int fi = Array.FindIndex(a, s => s.Equals("from", StringComparison.OrdinalIgnoreCase));
            if (fi >= 0)
            {
                if (fi + 2 >= a.Length || !TryF(a[fi + 1], out float fx) || !TryF(a[fi + 2], out float fz)) return "!from の座標が読めない";
                from = new Vector3(fx, 0f, fz);
            }

            // 行き先: ゾーンの中に、施設の半径ぶん収まるように寄せる（SpawnLocationMidGame と同じ）
            float r = Mathf.Max(loc.m_exteriorRadius, loc.m_interiorRadius);
            Vector3 target = new Vector3(x, 0f, z);
            Vector2s tz = ZoneSystem.GetZone(target);
            Vector3 zc = ZoneSystem.GetZonePos(tz);
            target.x = Mathf.Clamp(target.x, zc.x - 32f + r, zc.x + 32f - r);
            target.z = Mathf.Clamp(target.z, zc.z - 32f + r, zc.z + 32f - r);
            target.y = WorldGenerator.instance != null ? WorldGenerator.instance.GetHeight(target.x, target.z) : 0f;

            // 消す行
            var rows = Rows(zs, loc.m_prefabName);
            List<KeyValuePair<Vector2s, ZoneSystem.LocationInstance>> olds;
            if (from.HasValue)
                olds = rows.OrderBy(kv => Dist2D(kv.Value.m_position, from.Value)).Take(1).ToList();
            else if (loc.m_unique || rows.Count <= 1)
                olds = rows;
            else
                return $"!{loc.m_prefabName} は {rows.Count} か所ある（一つだけの施設ではない）。どれを移すか from <x> <z> で指す";

            if (zs.m_locationInstances.TryGetValue(tz, out var there) && !olds.Any(kv => kv.Key.Equals(tz)))
                return $"!行き先のゾーン{tz}には、もう {there.m_location?.m_prefabName} がある。少しずらす";

            // 作り直すゾーン: 行き先（生成済みなら）と、もう建っていた元の場所
            var gen = Generated(zs);
            var resets = new List<Vector2s>();
            if (gen.Contains(tz)) resets.Add(tz);
            foreach (var kv in olds)
                if ((kv.Value.m_placed || gen.Contains(kv.Key)) && !resets.Contains(kv.Key)) resets.Add(kv.Key);

            foreach (var rz in resets)
            {
                string who = PeopleNear(ZoneSystem.GetZonePos(rz));
                if (who != null) return $"!ゾーン{rz}の近く（{PeopleRange:0}m）に人がいる（{who}）。離れてからもう一度";
                int b = Blockers(rz, out string what);
                if (b > 0 && !force) return $"!ゾーン{rz}に人の建てた物・墓が {b} 個ある（{what}）。作り直すと消えるので止めた。消してよいなら force";
            }

            // ---- ここから書き換える ----
            var sb = new StringBuilder();
            foreach (var kv in olds)
            {
                RemoveRow(zs, kv.Key, kv.Value);
                sb.AppendLine($"  消した行: ({kv.Value.m_position.x:0},{kv.Value.m_position.z:0}) ゾーン{kv.Key} 建った={(kv.Value.m_placed ? "はい" : "まだ")}");
            }
            foreach (var rz in resets)
            {
                int k = ResetZone(zs, rz);
                sb.AppendLine($"  作り直すゾーン{rz}: 物を {k} 個消して未生成に戻した");
            }
            MRegister.Invoke(zs, new object[] { loc, target, false });
            if (!zs.m_locationInstances.TryGetValue(tz, out var added) || added.m_location != loc)
                return "!登録できなかった（ログの Location already exist を見る）\n" + sb;

            // 印: 移した番号（導きの側が古い地図の印を消して導き直す）・聖花の「導き済み」を戻す
            zs.GetGlobalKey(MovedKey(loc.m_prefabName), out string prev);
            int stamp = (int.TryParse(prev, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pv) ? pv : 0) + 1;
            zs.SetGlobalKey(MovedKey(loc.m_prefabName) + " " + stamp.ToString(CultureInfo.InvariantCulture));
            string seikaKey = (GuidanceConfig.KeyPrefix + loc.m_prefabName).ToLowerInvariant();
            if (zs.GetGlobalKey(seikaKey)) zs.RemoveGlobalKey(seikaKey);
            try { MSendIcons.Invoke(zs, new object[] { 0L }); } catch { }
            ZNet.instance.Save(false);

            Vector3 sp = Spawn(zs);
            return $"移した: {loc.m_prefabName} → ({target.x:0},{target.z:0}) ゾーン{tz}（スポーンから{Dist2D(target, sp):0}m）・移した印={stamp}・保存を始めた\n" + sb +
                   "  次に誰かがそのゾーンへ近づいたとき、バニラの生成で建つ";
        }

        private static void RemoveRow(ZoneSystem zs, Vector2s key, ZoneSystem.LocationInstance li)
        {
            zs.m_locationInstances.Remove(key);
            foreach (FieldInfo f in FCaches)
            {
                if (!(f.GetValue(zs) is IDictionary dict)) continue;
                foreach (object v in dict.Values)
                    if (v is List<ZoneSystem.LocationInstance> list)
                        list.RemoveAll(x => x.m_location == li.m_location && x.m_position == li.m_position);
            }
        }

        private static List<ZDO> ZoneZdos(Vector2s zone)
        {
            var list = new List<ZDO>();
            MFindObjects.Invoke(ZDOMan.instance, new object[] { zone, list, new HashSet<ZoneSystem.SectorIndex>() });
            return list.Distinct().Where(d => d != null && ZoneSystem.GetZone(d.GetPosition()).Equals(zone)).ToList();
        }

        /// <summary>作り直すと困る物（プレイヤーの建てた物・墓）の数。</summary>
        private static int Blockers(Vector2s zone, out string what)
        {
            var names = new Dictionary<string, int>();
            foreach (ZDO d in ZoneZdos(zone))
            {
                string name = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(d.GetPrefab())?.name ?? "?" : "?";
                bool built = d.GetLong(ZDOVars.s_creator, 0L) != 0L;
                bool grave = name.IndexOf("tombstone", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!built && !grave) continue;
                names[name] = names.TryGetValue(name, out int c) ? c + 1 : 1;
            }
            what = string.Join(", ", names.OrderByDescending(kv => kv.Value).Take(5).Select(kv => $"{kv.Key}×{kv.Value}"));
            return names.Values.Sum();
        }

        private static int ResetZone(ZoneSystem zs, Vector2s zone)
        {
            int n = 0;
            long me = ZDOMan.GetSessionID();
            foreach (ZDO d in ZoneZdos(zone))
            {
                d.SetOwner(me);
                ZNetView inst = ZNetScene.instance != null ? ZNetScene.instance.FindInstance(d) : null;
                if (inst != null) ZNetScene.instance.Destroy(inst.gameObject);
                else ZDOMan.instance.DestroyZDO(d);
                n++;
            }
            Generated(zs).Remove(zone);
            return n;
        }

        private static string PeopleNear(Vector3 p)
        {
            ZNet z = ZNet.instance;
            if (z == null) return null;
            foreach (ZNetPeer peer in z.GetPeers())
                if (peer != null && Dist2D(peer.m_refPos, p) < PeopleRange) return peer.m_playerName;
            if (Player.m_localPlayer != null && Dist2D(Player.m_localPlayer.transform.position, p) < PeopleRange) return Player.m_localPlayer.GetPlayerName();
            return null;
        }

        // ------------------------------------------------------------ 小物

        private static float Dist2D(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        private static string Bearing(Vector3 from, Vector3 to)
        {
            float ang = Mathf.Atan2(to.x - from.x, to.z - from.z) * Mathf.Rad2Deg;   // 0=北（+z）
            string[] dirs = { "北", "北東", "東", "南東", "南", "南西", "西", "北西" };
            return dirs[(Mathf.RoundToInt(((ang % 360f) + 360f) % 360f / 45f)) % 8];
        }

        /// <summary>「x z」か「prefab」（スポーンに一番近い行の位置）。</summary>
        private static bool PointArg(ZoneSystem zs, string[] a, out Vector3 p)
        {
            p = Vector3.zero;
            if (a.Length >= 3 && TryF(a[1], out float x) && TryF(a[2], out float z)) { p = new Vector3(x, 0f, z); return true; }
            if (a.Length < 2) return false;
            Vector3 sp = Spawn(zs);
            var rows = Rows(zs, a[1]);
            if (rows.Count == 0) return false;
            p = rows.OrderBy(kv => Dist2D(kv.Value.m_position, sp)).First().Value.m_position;
            return true;
        }

        private static bool TryF(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        private static float Flt(string s, float d) => TryF(s, out float v) ? v : d;
        private static int Int(string s, int d) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : d;
    }

    [HarmonyPatch(typeof(ZoneSystem), "Update")]
    public static class LocationMove_ZoneSystem_Update
    {
        private static void Postfix()
        {
            try { LocationMove.Poll(); }
            catch (Exception e) { FirstN.Log("locmove_poll", 3, $"{LocationMove.Tag} 見回りで落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    public static class LocationMove_Game_Start
    {
        private static void Postfix()
        {
            try
            {
                LocationMove.Register();
                string miss = LocationMove.Missing();
                Plugin.Log.LogInfo($"{LocationMove.Tag} ready orders={LocationMove.OrderPath} missing={miss}");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{LocationMove.Tag} 登録で落ちた: {e.Message}"); }
        }
    }
}
