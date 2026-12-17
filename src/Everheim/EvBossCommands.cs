using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// クリエイティブの /ev に、ボスと場所のコマンドを足す（2026-11-14）。
    ///
    /// 作者の言葉:「クリエイティブでのボスの位置ロケーションとノーコスト召喚とボスをワンパンで処理などのボスに関するコマンド系を用意できる？
    ///   それと、locate系とtp系も欲しい。」
    ///
    /// ev boss                 … ボスの祭壇（7体）の一番近い場所を、番号つきで並べて地図に印を付ける
    /// ev locate &lt;語&gt;          … 名前に語を含む場所（ダンジョン・祭壇・商人など）の近い順10件。地図に印
    /// ev tp &lt;番号&gt;           … 直前の boss / locate の結果の番号へ飛ぶ（座標・人の名前は今までどおり）
    /// ev tp spawn / ev tp bed … 始まりの石碑・自分の寝床へ
    /// ev summon [ボス]        … 近く（20m）の祭壇があれば素材なしでそのボスを呼ぶ。無ければ目の前に出す（名前が要る）
    /// ev killboss             … 150m 以内のボスを全部倒す
    /// ev onehit               … 自分の攻撃が当たった敵を一撃で倒す（切り替え・クリエイティブとスペクテイターの間だけ）
    /// 場所の一覧はサーバーしか持っていないので、サーバーへ聞く（Everheim_Locate）。サーバーは管理者にだけ答える。
    /// </summary>
    internal static class EvBossCommands
    {
        private const string Tag = "[EvBoss]";
        private const string RpcAsk = "Everheim_Locate";
        private const string RpcAns = "Everheim_LocateAns";

        private sealed class Boss
        {
            public string Key, Ja, Prefab; public string[] Locations, Aliases;
        }

        private static readonly Boss[] Bosses =
        {
            new Boss { Key = "eikthyr",   Ja = "エイクスュル", Prefab = "Eikthyr",     Locations = new[] { "Eikthyrnir" },                     Aliases = new[] { "eik", "鹿", "エイク" } },
            new Boss { Key = "elder",     Ja = "長老",         Prefab = "gd_king",     Locations = new[] { "GDKing" },                         Aliases = new[] { "gdking", "gd_king", "長老" } },
            new Boss { Key = "bonemass",  Ja = "ボーンマス",   Prefab = "Bonemass",    Locations = new[] { "Bonemass" },                       Aliases = new[] { "bone", "大骨", "ボーンマス" } },
            new Boss { Key = "moder",     Ja = "モーデル",     Prefab = "Dragon",      Locations = new[] { "Dragonqueen" },                    Aliases = new[] { "dragon", "モーデル", "モデル" } },
            new Boss { Key = "yagluth",   Ja = "ヤグルス",     Prefab = "GoblinKing",  Locations = new[] { "GoblinKing" },                     Aliases = new[] { "goblinking", "ヤグルス" } },
            new Boss { Key = "queen",     Ja = "クイーン",     Prefab = "SeekerQueen", Locations = new[] { "Mistlands_DvergrBossEntrance1" },  Aliases = new[] { "seekerqueen", "クイーン", "女王" } },
            new Boss { Key = "fader",     Ja = "フェーダー",   Prefab = "Fader",       Locations = new[] { "FaderLocation" },                  Aliases = new[] { "フェーダー" } },
        };

        private static readonly List<KeyValuePair<string, Vector3>> _last = new List<KeyValuePair<string, Vector3>>();
        private static bool _registered;
        private static Terminal _waiting;
        internal static bool OneHit;

        /// <summary>扱わないコマンドなら null（DevInbox へ回す）。</summary>
        internal static string Run(Player p, string[] a)
        {
            switch (a[0].ToLowerInvariant())
            {
                case "boss": Ask(p, "@boss"); return "サーバーに祭壇の場所を聞いている…";
                case "locate":
                case "loc":
                    if (a.Length < 2) return "書き方: locate <語>（例 locate crypt・locate trader）";
                    Ask(p, string.Join(" ", a.Skip(1))); return "サーバーに場所を聞いている…";
                case "summon": return Summon(p, a);
                case "killboss": return KillBoss(p);
                case "onehit":
                    OneHit = !OneHit;
                    return "一撃 " + (OneHit ? "入" : "切");
                default: return null;
            }
        }

        /// <summary>ev tp の続き。番号・spawn・bed なら飛んだ結果、違えば null。</summary>
        internal static string Tp(Player p, string[] a, Func<float, float, string> teleport)
        {
            if (a.Length != 2) return null;
            string s = a[1].ToLowerInvariant();
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n))
            {
                if (_last.Count == 0) return "先に boss か locate で探す";
                if (n < 1 || n > _last.Count) return $"番号は 1〜{_last.Count}";
                var kv = _last[n - 1];
                return teleport(kv.Value.x, kv.Value.z) + "（" + kv.Key + "）";
            }
            if (s == "spawn" || s == "start")
            {
                Ask(p, "@spawn");
                return "サーバーに始まりの石碑の場所を聞いている…";
            }
            if (s == "bed" || s == "home")
            {
                PlayerProfile prof = Game.instance?.GetPlayerProfile();
                if (prof == null || !prof.HaveCustomSpawnPoint()) return "寝床が無い";
                Vector3 b = prof.GetCustomSpawnPoint();
                return teleport(b.x, b.z) + "（寝床）";
            }
            return null;
        }

        // ------------------------------------------------------------ 場所（サーバーへ聞く）

        internal static void Register()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.Register(RpcAsk, new Action<long, string, Vector3>(RPC_Ask));
            ZRoutedRpc.instance.Register(RpcAns, new Action<long, string>(RPC_Ans));
            _registered = true;
        }

        private static void Ask(Player p, string q)
        {
            _waiting = Console.instance;
            ZNet z = ZNet.instance;
            if (z != null && z.IsServer()) { Show(Answer(q, p.transform.position)); return; }
            if (!_registered || ZRoutedRpc.instance == null || z == null) { Say("サーバーとつながっていない"); return; }
            ZNetPeer server = z.GetServerPeer();
            if (server == null) { Say("サーバーとつながっていない"); return; }
            ZRoutedRpc.instance.InvokeRoutedRPC(server.m_uid, RpcAsk, q, p.transform.position);
        }

        // サーバーで走る
        private static void RPC_Ask(long sender, string q, Vector3 from)
        {
            try
            {
                ZNet z = ZNet.instance;
                if (z == null || !z.IsServer()) return;
                ZNetPeer peer = z.GetPeer(sender);
                bool admin = peer != null && peer.m_socket != null && z.IsAdmin(peer.m_socket.GetHostName());
                string ans = admin ? Answer(q, from) : "!管理者ではない";
                ZRoutedRpc.instance.InvokeRoutedRPC(sender, RpcAns, ans);
            }
            catch (Exception e) { FirstN.Log("evboss_ask", 3, $"{Tag} 場所の問い合わせで落ちた: {e.Message}"); }
        }

        /// <summary>1行1件「名前\tx\ty\tz」。先頭が ! なら知らせ。</summary>
        private static string Answer(string q, Vector3 from)
        {
            ZoneSystem zs = ZoneSystem.instance;
            if (zs == null || zs.m_locationInstances == null) return "!場所の一覧が無い";
            var all = zs.m_locationInstances.Values.Where(l => l.m_location != null && !string.IsNullOrEmpty(l.m_location.m_prefabName)).ToList();
            var rows = new List<string>();
            if (q == "@boss")
            {
                foreach (Boss b in Bosses)
                {
                    var hit = all.Where(l => b.Locations.Any(n => string.Equals(l.m_location.m_prefabName, n, StringComparison.OrdinalIgnoreCase)))
                                 .OrderBy(l => Dist(l.m_position, from)).Take(1).ToList();
                    foreach (var l in hit) rows.Add(Row(b.Ja, l.m_position));
                    if (hit.Count == 0) rows.Add("!" + b.Ja + " の祭壇が見つからない");
                }
                return string.Join("\n", rows);
            }
            if (q == "@spawn")
            {
                var s = all.Where(l => l.m_location.m_prefabName == "StartTemple").Take(1).ToList();
                return s.Count == 0 ? "!始まりの石碑が見つからない" : Row("始まりの石碑", s[0].m_position);
            }
            foreach (var l in all.Where(l => l.m_location.m_prefabName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                                 .OrderBy(l => Dist(l.m_position, from)).Take(10))
                rows.Add(Row(l.m_location.m_prefabName, l.m_position));
            if (rows.Count == 0)
            {
                var names = all.Select(l => l.m_location.m_prefabName).Distinct().Where(n => n.IndexOf(q.Length > 2 ? q.Substring(0, 3) : q, StringComparison.OrdinalIgnoreCase) >= 0).Take(12);
                return "!「" + q + "」を含む場所は無い。近い名前: " + string.Join(" ", names);
            }
            return string.Join("\n", rows);
        }

        private static float Dist(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));

        private static string Row(string name, Vector3 v) =>
            string.Format(CultureInfo.InvariantCulture, "{0}\t{1:0}\t{2:0}\t{3:0}", name, v.x, v.y, v.z);

        // 自分の端末で走る
        private static void RPC_Ans(long sender, string ans) => Show(ans);

        private static void Show(string ans)
        {
            Player p = Player.m_localPlayer;
            var lines = new List<string>();
            var found = new List<KeyValuePair<string, Vector3>>();
            foreach (string row in (ans ?? "").Split('\n'))
            {
                if (row.Length == 0) continue;
                if (row[0] == '!') { lines.Add(row.Substring(1)); continue; }
                string[] c = row.Split('\t');
                if (c.Length < 4) continue;
                Vector3 v = new Vector3(F(c[1]), F(c[2]), F(c[3]));
                found.Add(new KeyValuePair<string, Vector3>(c[0], v));
            }
            if (found.Count > 0)
            {
                _last.Clear();
                _last.AddRange(found);
                for (int i = 0; i < found.Count; i++)
                {
                    float d = p != null ? Dist(found[i].Value, p.transform.position) : 0f;
                    lines.Add($"{i + 1}. {found[i].Key} ({found[i].Value.x:0},{found[i].Value.z:0}) {d:0}m");
                    try { Minimap.instance?.AddPin(found[i].Value, Minimap.PinType.Icon3, found[i].Key, false, false); } catch { }
                }
                lines.Add("ev tp <番号> で飛ぶ");
            }
            foreach (string l in lines) Say(l);
        }

        private static float F(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 0f;

        private static void Say(string s)
        {
            Terminal t = _waiting != null ? _waiting : Console.instance;
            try { t?.AddString(s); } catch { }
            Plugin.Log.LogInfo($"{Tag} {s}");
        }

        // ------------------------------------------------------------ 召喚・討伐

        private static Boss FindBoss(string s)
        {
            s = s.ToLowerInvariant();
            return Bosses.FirstOrDefault(b => b.Key == s || b.Prefab.ToLowerInvariant() == s || b.Ja == s || b.Aliases.Any(x => x.ToLowerInvariant() == s));
        }

        private static readonly MethodInfo MSpawnPos = AccessTools.Method(typeof(OfferingBowl), "GetSpawnPosition");
        private static readonly FieldInfo FBowlView = AccessTools.Field(typeof(OfferingBowl), "m_nview");

        private static string Summon(Player p, string[] a)
        {
            OfferingBowl bowl = UnityEngine.Object.FindObjectsByType<OfferingBowl>(FindObjectsSortMode.None)
                .Where(o => o != null && o.m_bossPrefab != null && Vector3.Distance(o.transform.position, p.transform.position) < 20f)
                .OrderBy(o => Vector3.Distance(o.transform.position, p.transform.position)).FirstOrDefault();
            if (a.Length < 2 && bowl != null)
            {
                ZNetView nv = FBowlView?.GetValue(bowl) as ZNetView;
                if (nv == null || !nv.IsValid() || MSpawnPos == null) return "祭壇を動かせない";
                Vector3 pos = (Vector3)MSpawnPos.Invoke(bowl, null);
                nv.InvokeRPC("RPC_SpawnBoss", pos, false);
                return "祭壇から素材なしで呼んだ: " + Localization.instance.Localize(bowl.m_bossPrefab.GetComponent<Character>()?.m_name ?? bowl.m_bossPrefab.name);
            }
            if (a.Length < 2) return "近くに祭壇が無い。書き方: summon <ボス>（" + string.Join("・", Bosses.Select(b => b.Ja)) + "）";
            Boss boss = FindBoss(a[1]);
            string prefabName = boss != null ? boss.Prefab : a[1];
            GameObject prefab = ZNetScene.instance?.GetPrefab(prefabName);
            if (prefab == null) return "そのボスが無い: " + a[1];
            Vector3 at = p.transform.position + p.transform.forward * 12f + Vector3.up * 2f;
            UnityEngine.Object.Instantiate(prefab, at, Quaternion.LookRotation(-p.transform.forward));
            return "目の前に出した: " + (boss?.Ja ?? prefabName);
        }

        private static string KillBoss(Player p)
        {
            int n = 0;
            foreach (Character c in Character.GetAllCharacters().ToList())
            {
                if (c == null || c.IsPlayer() || c.IsDead() || !c.IsBoss()) continue;
                if (Vector3.Distance(c.transform.position, p.transform.position) > 150f) continue;
                Lethal(c, p);
                n++;
            }
            return n == 0 ? "150m 以内にボスがいない" : $"ボス {n} 体を倒した";
        }

        internal static void Lethal(Character c, Player attacker)
        {
            var hit = new HitData();
            hit.m_damage.m_damage = 1e9f;
            hit.m_point = c.GetCenterPoint();
            hit.m_dir = Vector3.down;
            hit.SetAttacker(attacker);
            c.Damage(hit);
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    public static class EvBossCommands_Game_Start
    {
        private static void Postfix()
        {
            try { EvBossCommands.Register(); }
            catch (Exception e) { Plugin.Log.LogWarning($"[EvBoss] RPC の登録で落ちた: {e.Message}"); }
        }
    }

    /// <summary>ev onehit: クリエイティブ・スペクテイターの間、自分の攻撃が当たった敵を一撃で倒す。</summary>
    [HarmonyPatch(typeof(Character), nameof(Character.Damage))]
    public static class EvBossCommands_OneHit
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Character __instance, HitData hit)
        {
            try
            {
                if (!EvBossCommands.OneHit || hit == null || __instance == null || __instance.IsPlayer()) return;
                Player me = Player.m_localPlayer;
                if (me == null || !GameModes.Active(me) || hit.GetAttacker() != me) return;
                hit.m_damage.m_damage += 1e9f;
            }
            catch { }
        }
    }
}
