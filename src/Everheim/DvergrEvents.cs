using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 依頼板（docs/design/dvergr_standing.md §2「稼ぎ方」）。
    ///
    /// ・拠点ごとに1件。**サーバーが持つ「世代」番号**と拠点の鍵から、全員が同じ依頼を見る。
    ///   誰かが納めると世代が進み、次の依頼に替わる（2人が同時に納めても信用は1回ぶん・サーバーで判定）。
    /// ・受けられるのは1人1件。進み具合は本人のキャラクター（m_customData）に保存する。
    /// ・「倒せ」は本人が霧の地で倒した数だけ数える（殴られた側の所有者のゲームから RPC で届く）。
    /// </summary>
    internal static class DvergrRequests
    {
        private const string SaveKey = "evar.everheim.dvergr.req";

        internal sealed class Def
        {
            public string Raw;
            public string Kind;     // kill / give
            public string Prefab;
            public int Count;
            public int Reward;
            public string Text;
            public Sprite Icon;
        }

        internal sealed class Active
        {
            public string Key;
            public int Epoch;
            public Def Def;
            public int Kills;
        }

        private static readonly Dictionary<string, int> _epochs = new Dictionary<string, int>();
        private static Active _active;
        private static bool _loaded;

        public static Active Current => _active;

        public static void ResetSession()
        {
            _epochs.Clear();
            _active = null;
            _loaded = false;
        }

        private static List<string> Pool()
        {
            var list = new List<string>();
            foreach (string e in ServerConfig.GetString("dvReq", DvergrConfig.Requests.Value).Split(','))
                if (e.Split(':').Length == 4) list.Add(e.Trim());
            return list;
        }

        public static Def Parse(string raw)
        {
            string[] a = raw.Split(':');
            if (a.Length != 4) return null;
            int count, reward;
            if (!int.TryParse(a[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out count)
                || !int.TryParse(a[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out reward)) return null;
            var d = new Def { Raw = raw, Kind = a[0].Trim(), Prefab = a[1].Trim(), Count = Mathf.Max(1, count), Reward = Mathf.Max(0, reward) };
            if (d.Kind == "kill")
            {
                string name = d.Prefab;
                GameObject go = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(d.Prefab) : null;
                Character c = go != null ? go.GetComponent<Character>() : null;
                if (c != null) name = Localization.instance.Localize(c.m_name);
                d.Text = $"{name}を {d.Count} 体倒す";
                d.Icon = Icon("Trophy" + d.Prefab) ?? Icon("DvergerCirclet");
            }
            else
            {
                string name = d.Prefab;
                GameObject go = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(d.Prefab) : null;
                ItemDrop item = go != null ? go.GetComponent<ItemDrop>() : null;
                if (item != null) name = Localization.instance.Localize(item.m_itemData.m_shared.m_name);
                d.Text = $"{name}を {d.Count} 個届ける";
                d.Icon = Icon(d.Prefab) ?? Icon("DvergerCirclet");
            }
            return d;
        }

        private static Sprite Icon(string prefab)
        {
            GameObject go = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(prefab) : null;
            ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
            Sprite[] icons = d != null ? d.m_itemData.m_shared.m_icons : null;
            return icons != null && icons.Length > 0 ? icons[0] : null;
        }

        /// <summary>その拠点のいまの依頼。世代がまだ届いていなければ null（問い合わせる）。</summary>
        public static Def For(string key)
        {
            int epoch;
            if (!_epochs.TryGetValue(key, out epoch))
            {
                ZRoutedRpc.instance?.InvokeRoutedRPC(DvergrRpc.EpochReq, key);
                return null;
            }
            List<string> pool = Pool();
            if (pool.Count == 0) return null;
            int idx = (int)((uint)(key + "#" + epoch.ToString(CultureInfo.InvariantCulture)).GetStableHashCode() % (uint)pool.Count);
            return Parse(pool[idx]);
        }

        public static bool IsStale(Active a)
        {
            int epoch;
            return a != null && _epochs.TryGetValue(a.Key, out epoch) && epoch != a.Epoch;
        }

        public static int Progress(Active a, Player p)
        {
            if (a == null) return 0;
            if (a.Def.Kind == "kill") return a.Kills;
            GameObject go = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(a.Def.Prefab) : null;
            ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
            return d != null ? p.GetInventory().CountItems(d.m_itemData.m_shared.m_name) : 0;
        }

        public static bool IsComplete(Active a, Player p) => a != null && Progress(a, p) >= a.Def.Count;

        public static void Accept(string key, Player p, Character talker)
        {
            if (_active != null || string.IsNullOrEmpty(key)) return;
            int epoch;
            if (!_epochs.TryGetValue(key, out epoch)) return;
            Def d = For(key);
            if (d == null) return;
            _active = new Active { Key = key, Epoch = epoch, Def = d, Kills = 0 };
            Save(p);
            DvergrUtil.Say(talker, d.Kind == "kill" ? "頼んだぞ。あいつらには手を焼いている。" : "集まったら持ってきてくれ。");
            DvergrUtil.Msg($"依頼を受けた: {d.Text}（報酬 {d.Reward} コイン）", MessageHud.MessageType.TopLeft);
        }

        public static void TurnIn(Player p, Character talker)
        {
            Active a = _active;
            if (a == null || !IsComplete(a, p)) return;
            if (IsStale(a))
            {
                DvergrUtil.Msg("この依頼は先に他の者が済ませていた", MessageHud.MessageType.TopLeft);
                Abandon(p);
                return;
            }
            if (a.Def.Kind == "give")
            {
                GameObject go = ObjectDB.instance.GetItemPrefab(a.Def.Prefab);
                ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                if (d == null) return;
                p.GetInventory().RemoveItem(d.m_itemData.m_shared.m_name, a.Def.Count);
            }
            DvergrUtil.GiveCoins(p, a.Def.Reward);
            ZRoutedRpc.instance?.InvokeRoutedRPC(DvergrRpc.ReqDone, a.Key, a.Epoch, p.GetPlayerName());
            DvergrUtil.Say(talker, "よくやった。約束の礼だ。");
            DvergrUtil.Msg($"依頼を納めた: {a.Def.Text}（+{a.Def.Reward} コイン）", MessageHud.MessageType.TopLeft);
            _active = null;
            Save(p);
        }

        public static void Abandon(Player p)
        {
            if (_active == null) return;
            DvergrUtil.Msg("依頼をやめた", MessageHud.MessageType.TopLeft);
            _active = null;
            Save(p);
        }

        private static void Save(Player p)
        {
            if (p == null || p.m_customData == null) return;
            if (_active == null) { p.m_customData.Remove(SaveKey); return; }
            p.m_customData[SaveKey] = string.Join("|", new[]
            {
                _active.Key, _active.Epoch.ToString(CultureInfo.InvariantCulture), _active.Def.Raw, _active.Kills.ToString(CultureInfo.InvariantCulture),
            });
        }

        private static void Load(Player p)
        {
            _loaded = true;
            string raw;
            if (p.m_customData == null || !p.m_customData.TryGetValue(SaveKey, out raw) || string.IsNullOrEmpty(raw)) return;
            string[] a = raw.Split('|');
            if (a.Length < 4) return;
            int epoch, kills;
            int.TryParse(a[1], out epoch);
            int.TryParse(a[3], out kills);
            Def d = Parse(a[2]);
            if (d == null) return;
            _active = new Active { Key = a[0], Epoch = epoch, Def = d, Kills = kills };
            ZRoutedRpc.instance?.InvokeRoutedRPC(DvergrRpc.EpochReq, a[0]);
        }

        public static void LocalTick(Player p)
        {
            if (!_loaded) Load(p);
        }

        public static void RPC_Epoch(long sender, string key, int epoch)
        {
            _epochs[key] = epoch;
        }

        /// <summary>自分が何かを倒した（殴られた側の所有者のゲームから届く）。</summary>
        public static void RPC_Kill(long sender, string prefab, bool inMist)
        {
            Player p = Player.m_localPlayer;
            if (p == null || _active == null || _active.Def.Kind != "kill" || !inMist) return;
            if (!string.Equals(prefab, _active.Def.Prefab, StringComparison.Ordinal)) return;
            _active.Kills++;
            Save(p);
            string done = _active.Kills >= _active.Def.Count ? "。拠点へ報告に戻ろう" : "";
            DvergrUtil.Msg($"依頼: {_active.Def.Text}（{Mathf.Min(_active.Kills, _active.Def.Count)}/{_active.Def.Count}）{done}", MessageHud.MessageType.TopLeft);
        }
    }

    /// <summary>
    /// 拠点防衛（§2「稼ぎ方」の一番重いもの）。シーカーの群れがドヴェルグの拠点を襲う。
    ///
    /// ・拠点の 40m 以内にいるプレイヤーのゲームが、20秒ごとにサーバーへ「始めてよいか」を聞く。
    ///   サーバーが確率（DefenseChance）と拠点ごとの待ち時間で許可すると、そのゲームが波を出して見届ける。
    /// ・倒しきった時点で拠点のドヴェルグが1人でも生きていれば成功＝信用が上がり、近くの全員がコインをもらう。
    /// ・★が付いている人は頼まれない（ドヴェルグの敵なので）。
    /// </summary>
    internal static class DvergrDefense
    {
        private sealed class Run
        {
            public string Key;
            public Vector3 Pos;
            public float Radius;
            public int WavesLeft;
            public float NextWaveAt;
            public float EndAt;
            public readonly List<Character> Spawned = new List<Character>();
        }

        private static Run _run;
        private static float _ask = 10f;

        private static readonly AccessTools.FieldRef<MonsterAI, Character> Target =
            AccessTools.FieldRefAccess<MonsterAI, Character>("m_targetCreature");

        public static void ResetSession()
        {
            _run = null;
            _ask = 10f;
        }

        public static void LocalTick(Player p, float dt)
        {
            if (_run != null) { Tick(p); return; }
            _ask -= dt;
            if (_ask > 0f) return;
            _ask = 20f;
            if (p.IsDead() || DvergrWanted.Stars > 0 || !DvergrUtil.InMist(p.transform.position) || p.InInterior()) return;
            DvergrWard w = DvergrWard.Nearest(p.transform.position, 40f);
            if (w == null || string.IsNullOrEmpty(w.Key)) return;
            ZRoutedRpc.instance?.InvokeRoutedRPC(DvergrRpc.DefReq, w.Key, w.transform.position);
        }

        public static void RPC_DefStart(long sender, string key, Vector3 pos)
        {
            Player p = Player.m_localPlayer;
            if (p == null || _run != null)
            {
                // 受けられない（二重）。失敗で返すと近くの人に「守りきれなかった」が出てしまうので、何も返さない。
                // サーバーの「進行中」は制限時間＋2分で自然に空く（DvergrLedger.RPC_DefReq）。
                return;
            }
            float radius = 12f;
            foreach (DvergrWard w in DvergrWard.All)
                if (w != null && w.Key == key) { radius = w.Radius; break; }
            _run = new Run
            {
                Key = key, Pos = pos, Radius = radius,
                WavesLeft = Mathf.Max(1, ServerConfig.GetInt("dvDefW", DvergrConfig.DefenseWaves.Value)),
                EndAt = Time.time + ServerConfig.GetFloat("dvDefT", DvergrConfig.DefenseTimeoutMin.Value) * 60f,
            };
            DvergrUtil.Msg("シーカーの群れがドヴェルグの拠点を襲っている！　守り抜け");
            SpawnWave();
        }

        private static void SpawnWave()
        {
            Run r = _run;
            if (r == null || ZNetScene.instance == null) return;
            r.WavesLeft--;
            r.NextWaveAt = Time.time + 45f;
            foreach (string raw in ServerConfig.GetString("dvDefE", DvergrConfig.DefensePrefabs.Value).Split(','))
            {
                string name = raw.Trim();
                GameObject prefab = ZNetScene.instance.GetPrefab(name);
                if (prefab == null)
                {
                    FirstN.Log("Dvergr.def." + name, 1, $"[Everheim][Dvergr] 防衛戦の敵の prefab が無い: {name}");
                    continue;
                }
                Vector3 dir = Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f) * Vector3.forward;
                Vector3 pos = DvergrUtil.Ground(r.Pos + dir * UnityEngine.Random.Range(r.Radius + 16f, r.Radius + 26f));
                GameObject go = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.LookRotation(-dir));
                Character c = go.GetComponent<Character>();
                if (c == null) continue;
                if (UnityEngine.Random.value < 0.3f)
                {
                    // 🔴 CreatureLevels の抽選に振り直させない（狙いは「3割が星1」。止めないと表の抽選で星0に戻っていた）。
                    bool prevRoll = CreatureLevels.SuppressRoll;
                    CreatureLevels.SuppressRoll = true;
                    try { c.SetLevel(2); }
                    finally { CreatureLevels.SuppressRoll = prevRoll; }
                }
                c.GetBaseAI()?.Alert();
                r.Spawned.Add(c);
            }
            DvergrConfig.Verbose($"防衛戦: 波を出した（残り {r.WavesLeft}・出した累計 {r.Spawned.Count}）");
        }

        private static void Tick(Player p)
        {
            Run r = _run;
            int alive = 0;
            foreach (Character c in r.Spawned)
            {
                if (c == null || c.IsDead()) continue;
                alive++;
                // 拠点へ向かわせる: 狙いが無ければ、拠点のドヴェルグ（いなければプレイヤー）を狙う
                MonsterAI ai = c.GetComponent<MonsterAI>();
                if (ai != null && Target(ai) == null)
                {
                    Character t = NearestDvergr(r) ?? (Character)p;
                    Target(ai) = t;
                    ai.Alert();
                }
            }

            bool near = Vector3.Distance(p.transform.position, r.Pos) < 100f;
            if (r.WavesLeft > 0 && (alive <= 1 || Time.time >= r.NextWaveAt))
            {
                SpawnWave();
                return;
            }
            if (r.WavesLeft <= 0 && alive == 0 && near)
            {
                bool ok = NearestDvergr(r) != null;
                End(ok);
                return;
            }
            if (Time.time >= r.EndAt) End(false);
        }

        private static Character NearestDvergr(Run r)
        {
            var list = new List<Character>();
            Character.GetCharactersInRange(r.Pos, r.Radius * 2f + 5f, list);
            Character best = null;
            float bestD = float.MaxValue;
            foreach (Character c in list)
            {
                if (!DvergrUtil.IsDvergr(c) || c.IsDead() || DvergrWanted.PursuerTarget(c) != 0L) continue;
                float d = Vector3.Distance(c.transform.position, r.Pos);
                if (d < bestD) { bestD = d; best = c; }
            }
            return best;
        }

        private static void End(bool success)
        {
            Run r = _run;
            _run = null;
            if (r == null) return;
            DvergrConfig.Verbose($"防衛戦の終わり: {(success ? "成功" : "失敗")} {r.Key}");
            ZRoutedRpc.instance?.InvokeRoutedRPC(DvergrRpc.DefEnd, r.Key, success, r.Pos);
        }

        /// <summary>全員に届く。近く(80m)にいた人だけが報酬と結果を受け取る。</summary>
        public static void RPC_DefResult(long sender, string key, bool success, Vector3 pos)
        {
            Player p = Player.m_localPlayer;
            if (p == null || Vector3.Distance(p.transform.position, pos) > 80f) return;
            if (success)
            {
                int coins = ServerConfig.GetInt("dvDefC", DvergrConfig.DefenseCoinReward.Value);
                DvergrUtil.GiveCoins(p, coins);
                DvergrUtil.Msg($"拠点を守り抜いた（+{coins} コイン）", MessageHud.MessageType.TopLeft);
            }
            else
            {
                DvergrUtil.Msg("拠点を守りきれなかった", MessageHud.MessageType.TopLeft);
            }
        }
    }
}
