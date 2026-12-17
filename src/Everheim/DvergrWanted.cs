using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **手配度（★）と目撃者**（docs/design/dvergr_standing.md §3）。
    ///
    /// ## バニラの敵対（逆コンパイルで確認）
    ///
    /// ```
    /// 建造物を殴る: Destructible/WearNTear.RPC_Damage
    ///                 → PrivateArea.OnObjectDamaged(point, attacker, destroyed)   ← static。ここ1か所に集まる
    ///                   → 守りの半径×2 にいる同じ勢力の MonsterAI.OnPrivateAreaAttacked → SetAggravated(true)
    /// 本体を殴る:   Character.RPC_Damage → BaseAI.AggravateAllInArea(20m)
    /// 敵か:         BaseAI.IsEnemy(a, b) … 怒ったドヴェルグは**全プレイヤー**を敵とみなす（1体に1つの ON/OFF）
    /// ```
    ///
    /// ⇒ バニラの仕組みでは「追われるのは本人だけ」が作れない。そこで:
    ///   ①ドヴェルグ（霧の地）への SetAggravated を止める
    ///   ②PrivateArea.OnObjectDamaged をドヴェルグの守りに限って横取りし、目撃者を数える
    ///   ③BaseAI.IsEnemy のドヴェルグ×プレイヤーの組だけを、**そのプレイヤーの★と罪の場所**で決め直す
    ///
    /// ## 目撃者
    ///
    /// 罪の場所から <c>WitnessRange</c> 以内のドヴェルグのうち、`BaseAI.CanSeeTarget(犯人)` が真のもの。
    /// バニラのこの判定は**距離・視野角・遮蔽物・隠密（しゃがみ）・霧（ParticleMist.IsMistBlocked）**を全部見る。
    /// 殴られた本人は、見えていなくても目撃者に数える。
    ///
    /// ## 通報と口封じ
    ///
    /// 目撃されると★はその場で付く（範囲は罪の場所の周り＝ScopeRadius の1つ目）。
    /// <c>ReportDelay</c> 秒後に目撃者が1人でも生きていれば**通報**＝★に応じて範囲が広がり、全員の信用が下がる。
    /// 全員倒していれば**口封じ**＝★は残るが広まらず、信用は翌朝に少しだけ下がる。
    ///
    /// ## 状態の置き場所
    ///
    /// 本人のキャラクター（Player.m_customData）が正本。敵か味方かは**他人のゲーム**（そのドヴェルグの所有者）が
    /// 判定するので、本人の ZDO に写す（点数・通報済み・罪の場所）。
    /// </summary>
    internal static class DvergrWanted
    {
        private const string SaveKey = "evar.everheim.dvergr.wanted";
        /// <summary>受けた恩赦の印（DvergrConfig.Amnesty）。</summary>
        private const string AmnestyKey = "evar.everheim.dvergr.amnesty";

        public static readonly int ZPts = "evdv_pts".GetStableHashCode();
        public static readonly int ZRep = "evdv_rep".GetStableHashCode();
        public static readonly int ZCx = "evdv_cx".GetStableHashCode();
        public static readonly int ZCz = "evdv_cz".GetStableHashCode();

        /// <summary>追っ手の印（ZDO・long＝追っている相手の PlayerID）。</summary>
        public static readonly int ZPursuerOf = "evdv_pursuer".GetStableHashCode();
        /// <summary>雇われの印（ZDO・long＝雇い主の PlayerID）。</summary>
        public static readonly int ZHiredBy = "evdv_hired".GetStableHashCode();
        /// <summary>殺しを数えた印（二重に数えない）。</summary>
        public static readonly int ZKillCounted = "evdv_kc".GetStableHashCode();

        private sealed class Pending
        {
            public float Due;
            public int Points;
            public int CreditPoints;   // 信用に響く点数（追っ手への抵抗は★だけ上げ、信用は動かさない）
            public int Capped;         // 上限（IncidentCap）に数える点数の合計（殺し・強奪は外）
            public Vector3 Pos;
            public string Kind;
            public List<ZDOID> Witnesses;
        }

        // ── 本人の状態（ローカルプレイヤーだけ）──
        private static float _pts;
        private static bool _reported;
        private static Vector3 _center;
        private static readonly List<Pending> _pending = new List<Pending>();
        private static bool _loaded;
        private static float _pursuerTimer;
        private static int _lastStars;

        public static void ResetSession()
        {
            _pts = 0f;
            _reported = false;
            _center = Vector3.zero;
            _pending.Clear();
            _loaded = false;
            _pursuerTimer = 0f;
            _lastStars = 0;
        }

        public static float Points => _pts;
        public static bool Reported => _reported;
        public static int PendingCount => _pending.Count;

        public static int StarsOf(float pts) => DvergrWantedRules.Stars(pts, DvergrConfig.Stars);

        public static int Stars => StarsOf(_pts);

        public static string StarText(int stars)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < 5; i++) sb.Append(i < stars ? '★' : '☆');
            return sb.ToString();
        }

        // ── 保存と ZDO への写し ──

        private static void Load(Player p)
        {
            _loaded = true;
            string raw;
            if (p.m_customData == null || !p.m_customData.TryGetValue(SaveKey, out raw) || string.IsNullOrEmpty(raw))
            {
                Mirror(p);
                return;
            }
            string[] a = raw.Split('|');
            int unpaid = 0;
            if (a.Length >= 4)
            {
                float.TryParse(a[0], NumberStyles.Float, CultureInfo.InvariantCulture, out _pts);
                _reported = a[1] == "1";
                float x, z;
                float.TryParse(a[2], NumberStyles.Float, CultureInfo.InvariantCulture, out x);
                float.TryParse(a[3], NumberStyles.Float, CultureInfo.InvariantCulture, out z);
                _center = new Vector3(x, 0f, z);
            }
            if (a.Length >= 5) int.TryParse(a[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out unpaid);
            _lastStars = Stars;
            Mirror(p);
            if (_pts > 0f)
                Plugin.Log.LogInfo($"[Everheim][Dvergr] 手配を読み戻した: {StarText(Stars)}（{_pts:0.#}点・{(_reported ? "通報済み" : "未通報")}）");
            // 🔴 通報待ちのまま抜けた・死んだ罪は「通報された扱い」（設計 §5-1）。★だけでなく、全員の信用もここで下げる。
            //    直す前は★だけが通報済みになり、信用の減りが飛ばされていた（抜ければ逃げ得・2026-10-30 の敵対性評価）。
            if (unpaid > 0)
            {
                int loss = Mathf.CeilToInt(unpaid * ServerConfig.GetFloat("dvPen", DvergrConfig.CreditPenaltyPerPoint.Value));
                if (loss > 0)
                    DvergrCredit.Add(-loss, $"{p.GetPlayerName()} が姿を消す前の罪が、ドヴェルグたちに知れ渡った");
                DvergrConfig.Verbose($"通報待ちのまま抜けた罪 {unpaid}点 → 信用 -{loss}");
                Save(p);   // 払い済みにする（待ちは空なので 0 で書き直される）
            }
        }

        private static void Save(Player p)
        {
            if (p.m_customData == null) return;
            // 🔴 通報待ちは保存しない（抜けて入り直すと、その罪は「口封じ」と同じ扱いになる）。
            //    逃げ得にならないよう、保存の時点で待ちが残っていれば通報済みにしてしまう。
            bool rep = _reported || _pending.Count > 0;
            // 5つ目: 通報待ちの罪のうち、信用に響く点数の合計。抜けて入り直したとき（Load）に信用の減りとして払わせる。
            int unpaid = 0;
            foreach (Pending q in _pending) unpaid += q.CreditPoints;
            if (_pts <= 0f) p.m_customData.Remove(SaveKey);
            else
                p.m_customData[SaveKey] = string.Join("|", new[]
                {
                    _pts.ToString("0.##", CultureInfo.InvariantCulture), rep ? "1" : "0",
                    _center.x.ToString("0.#", CultureInfo.InvariantCulture), _center.z.ToString("0.#", CultureInfo.InvariantCulture),
                    unpaid.ToString(CultureInfo.InvariantCulture),
                });
        }

        private static void Mirror(Player p)
        {
            ZDO z = DvergrUtil.Zdo(p);
            if (z == null) return;
            z.Set(ZPts, Mathf.CeilToInt(_pts));
            z.Set(ZRep, _reported ? 1 : 0);
            z.Set(ZCx, _center.x);
            z.Set(ZCz, _center.z);
        }

        /// <summary>🔴 恩赦（2026-12-05）。サーバーの印が変わったら、手配を1回だけ解く。印は本人のキャラに残す。</summary>
        private static void CheckAmnesty(Player p)
        {
            if (p == null || p.m_customData == null) return;
            string stamp = ServerConfig.GetString("dvAmn", DvergrConfig.Amnesty != null ? DvergrConfig.Amnesty.Value : "");
            string applied;
            p.m_customData.TryGetValue(AmnestyKey, out applied);
            if (!DvergrWantedRules.AmnestyDue(stamp, applied)) return;
            p.m_customData[AmnestyKey] = stamp;
            if (_pts <= 0f && _pending.Count == 0) return;
            Plugin.Log.LogInfo($"[Everheim][Dvergr] DVAMNESTY {p.GetPlayerName()}: {_pts:0.#}点 → 0（恩赦 {stamp}）");
            Clear(p, "ドヴェルグたちが過去の罪を水に流した。手配が解けた");
        }

        private static void Changed(Player p)
        {
            Save(p);
            Mirror(p);
            int s = Stars;
            if (s != _lastStars)
            {
                if (s == 0)
                    DvergrUtil.Msg("ドヴェルグの手配が解けた", MessageHud.MessageType.TopLeft);
                else if (s > _lastStars)
                    DvergrUtil.Msg($"ドヴェルグの手配 {StarText(s)}");
                _lastStars = s;
            }
            DvergrHud.Refresh(p);
        }

        // ── 敵か味方か（どのクライアントでも呼ばれる）──

        private static readonly AccessTools.FieldRef<Character, ZNetView> CharView =
            AccessTools.FieldRefAccess<Character, ZNetView>("m_nview");

        private static ZDO ZdoOf(Character c)
        {
            ZNetView v = CharView(c);
            return v != null && v.IsValid() ? v.GetZDO() : null;
        }

        public static long PursuerTarget(Character dvergr)
        {
            ZDO z = ZdoOf(dvergr);
            return z != null ? z.GetLong(ZPursuerOf, 0L) : 0L;
        }

        public static long HiredBy(Character dvergr)
        {
            ZDO z = ZdoOf(dvergr);
            return z != null ? z.GetLong(ZHiredBy, 0L) : 0L;
        }

        /// <summary>そのプレイヤーの★（他人のでも ZDO から読める）。</summary>
        public static int StarsOf(Player p)
        {
            if (p == Player.m_localPlayer) return Stars;
            ZDO z = ZdoOf(p);
            return z != null ? StarsOf(z.GetInt(ZPts, 0)) : 0;
        }

        public static int PointsOf(Player p)
        {
            if (p == Player.m_localPlayer) return Mathf.CeilToInt(_pts);
            ZDO z = ZdoOf(p);
            return z != null ? z.GetInt(ZPts, 0) : 0;
        }

        /// <summary>🔴 このドヴェルグは、このプレイヤーを敵とみなすか。</summary>
        public static bool IsHostile(Character dvergr, Player player)
        {
            ZDO dz = ZdoOf(dvergr);
            long pid = player.GetPlayerID();
            if (dz != null)
            {
                long target = dz.GetLong(ZPursuerOf, 0L);
                if (target != 0L) return target == pid;
                if (dz.GetLong(ZHiredBy, 0L) != 0L) return false;
            }

            ZDO pz = ZdoOf(player);
            if (pz == null) return false;
            int pts = pz.GetInt(ZPts, 0);
            int stars = StarsOf(pts);
            if (stars <= 0) return false;
            bool reported = pz.GetInt(ZRep, 0) == 1;
            float[] scopes = DvergrConfig.Scopes;
            float radius = reported ? scopes[Mathf.Clamp(stars - 1, 0, scopes.Length - 1)] : scopes[0];
            if (radius <= 0f) return true;
            Vector3 c = new Vector3(pz.GetFloat(ZCx, 0f), 0f, pz.GetFloat(ZCz, 0f));
            return Utils.DistanceXZ(dvergr.transform.position, c) <= radius;
        }

        // ── 罪（その物体の所有者のゲームで起きる）──

        public const string KindHit = "hit", KindDestroy = "destroy", KindTheft = "theft", KindAssault = "assault", KindMurder = "murder",
                            KindResist = "resist";

        public static string KindName(string kind)
        {
            switch (kind)
            {
                case KindHit: return "拠点の物を殴った";
                case KindDestroy: return "拠点の物を壊した";
                case KindTheft: return "抽出機を奪った";
                case KindAssault: return "ドヴェルグに手を上げた";
                case KindMurder: return "ドヴェルグを殺めた";
                case KindResist: return "追っ手に抵抗した";
                default: return kind;
            }
        }

        /// <summary>
        /// 罪を記録する。目撃者を数えて、犯人のゲームへ送る。
        /// victim: 殴られたドヴェルグ（生きていれば、見えていなくても目撃者に数える）。
        /// </summary>
        public static void Crime(Character attacker, string kind, Vector3 pos, int points, Character victim)
        {
            if (points <= 0) return;
            Player p = attacker as Player;
            if (p == null)
            {
                // 犯人がいない（荷車をぶつけた等）。強奪だけは翌朝に気づかれる。
                if (kind == KindTheft)
                    ZRoutedRpc.instance?.InvokeRoutedRPC(DvergrRpc.Discovery, points);
                DvergrConfig.Verbose($"犯人なしの{KindName(kind)}（{points}点）");
                return;
            }

            var witnesses = new List<ZDOID>();
            var near = new List<Character>();
            float range = ServerConfig.GetFloat("dvWit", DvergrConfig.WitnessRange.Value);
            Character.GetCharactersInRange(pos, range, near);
            long pid = p.GetPlayerID();
            foreach (Character c in near)
            {
                if (!DvergrUtil.IsDvergr(c) || c.IsDead()) continue;
                if (HiredBy(c) == pid) continue;   // 雇った魔術師は告げ口しない
                bool sees = c == victim;
                if (!sees)
                {
                    BaseAI ai = c.GetBaseAI();
                    sees = ai != null && ai.CanSeeTarget(p);
                }
                if (sees) witnesses.Add(c.GetZDOID());
            }

            var pkg = new ZPackage();
            pkg.Write(kind);
            pkg.Write(points);
            pkg.Write(pos);
            pkg.Write(witnesses.Count);
            foreach (ZDOID id in witnesses) pkg.Write(id);

            DvergrConfig.Verbose($"罪: {p.GetPlayerName()} が{KindName(kind)}（{points}点・目撃 {witnesses.Count}）");

            long peer = DvergrUtil.OwnerPeer(p);
            if (p == Player.m_localPlayer || peer == 0L)
                RPC_Crime(0L, pkg);
            else
                ZRoutedRpc.instance?.InvokeRoutedRPC(peer, DvergrRpc.Crime, pkg);
        }

        /// <summary>犯人のゲームで受け取る。</summary>
        public static void RPC_Crime(long sender, ZPackage pkg)
        {
            Player p = Player.m_localPlayer;
            if (p == null || !DvergrConfig.On) return;
            if (!_loaded) Load(p);
            pkg.SetPos(0);
            string kind = pkg.ReadString();
            int points = pkg.ReadInt();
            Vector3 pos = pkg.ReadVector3();
            int n = pkg.ReadInt();
            var witnesses = new List<ZDOID>(n);
            for (int i = 0; i < n; i++) witnesses.Add(pkg.ReadZDOID());

            int creditPts = kind == KindResist ? 0 : points;
            if (witnesses.Count == 0)
            {
                if (creditPts > 0) ZRoutedRpc.instance?.InvokeRoutedRPC(DvergrRpc.Discovery, creditPts);
                DvergrUtil.Msg($"{KindName(kind)}……誰にも見られていない", MessageHud.MessageType.TopLeft);
                return;
            }

            int before = Stars;
            float delay = ServerConfig.GetFloat("dvDelay", DvergrConfig.ReportDelay.Value);

            // 同じ場所の続けざまの罪は、1つの通報待ちにまとめる（目撃者も合わせる）。
            Pending merge = null;
            foreach (Pending q in _pending)
                if (Utils.DistanceXZ(q.Pos, pos) < 30f) { merge = q; break; }

            // 🔴 1つの騒ぎで上がる点に上限（殺し・強奪は外）。2026-12-05: 殴り合いだけで★5に届いていた。
            bool uncapped = kind == KindMurder || kind == KindTheft;
            int cap = ServerConfig.GetInt("dvCap", DvergrConfig.IncidentCap.Value);
            int add = DvergrWantedRules.CapIncident(merge != null ? merge.Capped : 0, points, cap, uncapped);
            if (add < points)
            {
                creditPts = kind == KindResist ? 0 : add;
                DvergrConfig.Verbose($"騒ぎの上限 {cap}: {points}点 → {add}点");
            }
            points = add;
            _pts += points;
            _center = pos;

            if (merge != null)
            {
                merge.Points += points;
                merge.CreditPoints += creditPts;
                if (!uncapped) merge.Capped += points;
                if (kind != KindResist) merge.Kind = kind;
                foreach (ZDOID id in witnesses)
                    if (!merge.Witnesses.Contains(id)) merge.Witnesses.Add(id);
            }
            else
            {
                _pending.Add(new Pending { Due = Time.time + delay, Points = points, CreditPoints = creditPts, Capped = uncapped ? 0 : points, Pos = pos, Kind = kind, Witnesses = witnesses });
                if (kind != KindResist)
                    DvergrUtil.Msg($"{KindName(kind)}ところを見られた（{witnesses.Count}人）。{delay:0}秒で通報される", MessageHud.MessageType.TopLeft);
            }
            if (Stars > before) _lastStars = before;
            Changed(p);
        }

        /// <summary>他人が詫び金を払ってくれた。</summary>
        public static void RPC_Clear(long sender, long playerId)
        {
            Player p = Player.m_localPlayer;
            if (p == null || p.GetPlayerID() != playerId) return;
            Clear(p, "仲間が詫び金を払ってくれた。ドヴェルグの手配が解けた");
        }

        public static void Clear(Player p, string message)
        {
            _pts = 0f;
            _reported = false;
            _pending.Clear();
            _lastStars = 0;
            Changed(p);
            if (!string.IsNullOrEmpty(message)) DvergrUtil.Msg(message);
        }

        // ── 毎フレーム・毎秒 ──

        public static void LocalUpdate(Player p, float dt)
        {
            if (!_loaded) Load(p);
        }

        public static void LocalTick(Player p, float dt)
        {
            if (!_loaded) Load(p);
            CheckAmnesty(p);
            bool inMist = DvergrUtil.InMist(p.transform.position);

            // 通報の締め切り
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                Pending q = _pending[i];
                if (Time.time < q.Due) continue;
                _pending.RemoveAt(i);
                bool alive = false;
                foreach (ZDOID id in q.Witnesses)
                    if (ZDOMan.instance != null && ZDOMan.instance.GetZDO(id) != null) { alive = true; break; }
                if (alive)
                {
                    bool wasReported = _reported;
                    _reported = true;
                    int loss = Mathf.CeilToInt(q.CreditPoints * ServerConfig.GetFloat("dvPen", DvergrConfig.CreditPenaltyPerPoint.Value));
                    if (loss > 0)
                        DvergrCredit.Add(-loss, $"{p.GetPlayerName()} が{KindName(q.Kind)}と、ドヴェルグたちに知れ渡った");
                    else if (!wasReported)
                        DvergrUtil.Msg("通報された", MessageHud.MessageType.TopLeft);
                    DvergrConfig.Verbose($"通報: {q.Kind} {q.Points}点（信用に響く {q.CreditPoints}） → 信用 -{loss}");
                }
                else
                {
                    if (q.CreditPoints > 0) ZRoutedRpc.instance?.InvokeRoutedRPC(DvergrRpc.Discovery, q.CreditPoints);
                    DvergrUtil.Msg("目撃者は全員黙った（口封じ）。★は残るが、広まってはいない", MessageHud.MessageType.TopLeft);
                    DvergrConfig.Verbose($"口封じ: {q.Kind} {q.Points}点");
                }
                Changed(p);
            }

            // 🔴 手配は時間で下がる（霧の外は速く・霧の中は遅く）。2026-12-05 まで★3以上は一切下がらず、
            //    ★5 のまま霧の地に入れなくなっていた（友人のキャラの控えで 98点が48本ぶん同じ値のまま）。
            if (_pts > 0f && _pending.Count == 0)
            {
                float next = DvergrWantedRules.Decay(_pts, dt, inMist, false,
                    ServerConfig.GetFloat("dvDecay", DvergrConfig.DecayPerMinute.Value),
                    ServerConfig.GetFloat("dvDecayM", DvergrConfig.DecayInMistPerMinute.Value),
                    ServerConfig.GetInt("dvPerm", DvergrConfig.PermanentFromStar.Value),
                    DvergrConfig.Stars);
                int before = Mathf.CeilToInt(_pts);
                _pts = next;
                if (_pts <= 0f)
                {
                    _reported = false;
                    Changed(p);
                }
                else if (Mathf.CeilToInt(_pts) != before)
                {
                    Save(p);
                    Mirror(p);
                    if (StarsOf(_pts) != _lastStars) Changed(p);
                }
            }

            DvergrHud.Tick(p, inMist);
            TickPursuers(p, dt, inMist);
        }

        // ── 追っ手 ──

        private static readonly List<Character> _tmp = new List<Character>();

        public static int CountPursuers(long pid, Vector3 around, float radius)
        {
            _tmp.Clear();
            Character.GetCharactersInRange(around, radius, _tmp);
            int n = 0;
            foreach (Character c in _tmp)
                if (!c.IsDead() && DvergrUtil.IsDvergr(c) && PursuerTarget(c) == pid) n++;
            return n;
        }

        private static void TickPursuers(Player p, float dt, bool inMist)
        {
            int stars = Stars;
            if (stars <= 0 || !_reported || !inMist || p.IsDead() || p.InInterior() || ZNetScene.instance == null) return;
            int[] counts = DvergrConfig.PursuerN;
            int want = counts[Mathf.Clamp(stars - 1, 0, counts.Length - 1)];
            if (want <= 0) return;

            _pursuerTimer -= dt;
            if (_pursuerTimer > 0f) return;
            _pursuerTimer = ServerConfig.GetFloat("dvPurI", DvergrConfig.PursuerInterval.Value);

            long pid = p.GetPlayerID();
            int have = CountPursuers(pid, p.transform.position, 150f);
            int spawn = Mathf.Min(2, want - have);
            if (spawn <= 0) return;

            string[] tiers = ServerConfig.GetString("dvPurP", DvergrConfig.PursuerPrefabs.Value).Split('|');
            string[] names = tiers[Mathf.Clamp(stars - 1, 0, tiers.Length - 1)].Split(',');
            for (int i = 0; i < spawn; i++)
            {
                string name = names[UnityEngine.Random.Range(0, names.Length)].Trim();
                GameObject prefab = ZNetScene.instance.GetPrefab(name);
                if (prefab == null)
                {
                    FirstN.Log("Dvergr.pursuer." + name, 1, $"[Everheim][Dvergr] 追っ手の prefab が無い: {name}");
                    continue;
                }
                // 背後の扇形（±70°）の 35〜50m 先。目の前に湧かせない。
                float ang = UnityEngine.Random.Range(-70f, 70f);
                Vector3 dir = Quaternion.Euler(0f, ang, 0f) * -p.transform.forward;
                Vector3 pos = DvergrUtil.Ground(p.transform.position + dir.normalized * UnityEngine.Random.Range(35f, 50f));
                GameObject go = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.LookRotation(-dir));
                Character c = go.GetComponent<Character>();
                if (c == null) continue;
                // 🔴 追っ手の星は手配度の★と同じ（設計 §3-2a）。CreatureLevels の抽選（最初の SetLevel を表で振り直す）を
                //    この1回だけ止める。止めないと★3の追っ手が星0で出ていた（2026-10-30 の敵対性評価・TickHost と同じ直し方）。
                bool prevRoll = CreatureLevels.SuppressRoll;
                CreatureLevels.SuppressRoll = true;
                try { c.SetLevel(stars + 1); }   // Valheim の level は「星＋1」
                finally { CreatureLevels.SuppressRoll = prevRoll; }
                ZDO z = DvergrUtil.Zdo(c);
                if (z != null) z.Set(ZPursuerOf, pid);
                BaseAI ai = c.GetBaseAI();
                if (ai != null) ai.Alert();
                DvergrConfig.Verbose($"追っ手: {name} 星{stars} を {Vector3.Distance(pos, p.transform.position):0}m 先に出した");
            }
            if (have == 0)
                DvergrUtil.Msg($"ドヴェルグの追っ手が来る {StarText(stars)}", MessageHud.MessageType.TopLeft);
        }

        // ── 詫び金 ──

        public static int AtonementCost(int points)
        {
            return DvergrWantedRules.AtonementCost(points,
                ServerConfig.GetInt("dvAtone", DvergrConfig.AtonementCoinsPerPoint.Value),
                ServerConfig.GetInt("dvAtoneMax", DvergrConfig.AtonementMax.Value));
        }

        /// <summary>payer が target の詫び金を払う。成功で true。</summary>
        public static bool Atone(Player payer, Player target, Character talker)
        {
            int pts = PointsOf(target);
            if (pts <= 0) return false;
            if (target == payer && _pending.Count > 0)
            {
                DvergrUtil.Msg("通報されるかどうかの最中は、詫びを受け付けてもらえない", MessageHud.MessageType.TopLeft);
                return false;
            }
            int cost = AtonementCost(pts);
            if (!DvergrUtil.PayCoins(payer, cost))
            {
                DvergrUtil.Msg($"詫び金が足りない（{cost} コイン）", MessageHud.MessageType.TopLeft);
                return false;
            }
            if (talker != null) DvergrUtil.Say(talker, "……いいだろう。今回は水に流す。");
            if (target == payer)
                Clear(payer, $"詫び金 {cost} コインを払った。ドヴェルグの手配が解けた");
            else
            {
                ZRoutedRpc.instance?.InvokeRoutedRPC(ZRoutedRpc.Everybody, DvergrRpc.Clear, target.GetPlayerID());
                DvergrUtil.Msg($"{target.GetPlayerName()} の詫び金 {cost} コインを肩代わりした");
            }
            return true;
        }

        // ── 同じ相手への暴行の間隔（殴られた側の所有者のゲームで数える）──
        private static readonly Dictionary<long, float> _lastHit = new Dictionary<long, float>();

        public static bool TakeHitSlot(Character victim, long pid)
        {
            ZDOID id = victim.GetZDOID();
            long key = ((long)id.GetHashCode() << 32) ^ pid;
            float last;
            if (!_lastHit.TryGetValue(key, out last)) last = -1f;
            float now = Time.time;
            if (!DvergrWantedRules.CountHit(now, last, ServerConfig.GetFloat("dvHitCd", DvergrConfig.AssaultCooldown.Value))) return false;
            if (_lastHit.Count > 512) _lastHit.Clear();
            _lastHit[key] = now;
            return true;
        }

        // ── 現在の壊されている物（RPC_Damage の間だけ）──
        [ThreadStatic] public static GameObject CurrentDamaged;
    }

    // ────────────────────────────── Harmony ──────────────────────────────

    /// <summary>①ドヴェルグの「全員に怒る」スイッチを止める（霧の地だけ）。</summary>
    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.SetAggravated))]
    public static class BaseAI_SetAggravated_Dvergr
    {
        private static readonly AccessTools.FieldRef<BaseAI, Character> Owner =
            AccessTools.FieldRefAccess<BaseAI, Character>("m_character");

        private static bool Prefix(BaseAI __instance, bool aggro)
        {
            if (!aggro || !DvergrConfig.On) return true;
            Character c = Owner(__instance);
            if (!DvergrUtil.IsDvergr(c) || !DvergrUtil.InMist(c)) return true;
            return false;
        }
    }

    /// <summary>③敵か味方か。ドヴェルグ×プレイヤーの組だけ、手配度で決め直す。</summary>
    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.IsEnemy), new[] { typeof(Character), typeof(Character) })]
    public static class BaseAI_IsEnemy_Dvergr
    {
        private static void Postfix(Character a, Character b, ref bool __result)
        {
            if (a == null || b == null || !DvergrConfig.On) return;
            Player pl;
            Character dv;
            if (a is Player pa && DvergrUtil.IsDvergr(b)) { pl = pa; dv = b; }
            else if (b is Player pb && DvergrUtil.IsDvergr(a)) { pl = pb; dv = a; }
            else return;
            if (DvergrWanted.PursuerTarget(dv) == 0L && !DvergrUtil.InMist(dv)) return;   // 灰の地などはバニラのまま
            __result = DvergrWanted.IsHostile(dv, pl);
        }
    }

    /// <summary>②建造物への被害。ドヴェルグの守りの中なら、目撃者を数えて罪にする（バニラの敵対は起こさない）。</summary>
    [HarmonyPatch(typeof(PrivateArea), nameof(PrivateArea.OnObjectDamaged), new[] { typeof(Vector3), typeof(Character), typeof(bool) })]
    public static class PrivateArea_OnObjectDamaged_Dvergr
    {
        private static readonly System.Reflection.MethodInfo Flash = AccessTools.Method(typeof(PrivateArea), "FlashShield", new[] { typeof(bool) });

        private static bool Prefix(Vector3 point, Character attacker, bool destroyed, ref bool __result)
        {
            if (!DvergrConfig.On) return true;
            DvergrWard ward = DvergrWard.Find(point);
            if (ward == null || !DvergrUtil.InMist(point)) return true;

            try { Flash?.Invoke(ward.Area, new object[] { false }); } catch { }
            __result = true;

            GameObject obj = DvergrWanted.CurrentDamaged;
            bool theft = destroyed && obj != null && DvergrCrate.IsExtractorCrate(obj);
            string kind = theft ? DvergrWanted.KindTheft : destroyed ? DvergrWanted.KindDestroy : DvergrWanted.KindHit;
            int pts = DvergrConfig.Pts(theft ? 2 : destroyed ? 1 : 0);
            DvergrWanted.Crime(attacker, kind, point, pts, null);
            return false;
        }
    }

    [HarmonyPatch(typeof(Destructible), "RPC_Damage", new[] { typeof(long), typeof(HitData) })]
    public static class Destructible_RPC_Damage_Track
    {
        private static void Prefix(Destructible __instance) { DvergrWanted.CurrentDamaged = __instance.gameObject; }
        private static void Finalizer() { DvergrWanted.CurrentDamaged = null; }
    }

    [HarmonyPatch(typeof(WearNTear), "RPC_Damage", new[] { typeof(long), typeof(HitData) })]
    public static class WearNTear_RPC_Damage_Track
    {
        private static void Prefix(WearNTear __instance) { DvergrWanted.CurrentDamaged = __instance.gameObject; }
        private static void Finalizer() { DvergrWanted.CurrentDamaged = null; }
    }

    /// <summary>
    /// ドヴェルグ本体への被害と、殺しの集計（依頼の「〜を倒せ」）。
    /// 🔴 RPC_Damage は**殴られた側の所有者**のゲームで走る。犯人のゲームへは RPC で送る。
    /// </summary>
    [HarmonyPatch(typeof(Character), "RPC_Damage", new[] { typeof(long), typeof(HitData) })]
    public static class Character_RPC_Damage_Dvergr
    {
        private static void Prefix(Character __instance, out bool __state)
        {
            __state = __instance != null && !__instance.IsDead() && __instance.GetHealth() > 0f;
        }

        private static void Postfix(Character __instance, HitData hit, bool __state)
        {
            if (!__state || hit == null || !DvergrConfig.On) return;
            try
            {
                Character attacker = hit.GetAttacker();
                Player p = attacker as Player;
                if (p == null) return;
                bool dead = __instance.GetHealth() <= 0f;

                if (dead)
                {
                    ZDO z = DvergrUtil.Zdo(__instance);
                    if (z != null && !z.GetBool(DvergrWanted.ZKillCounted))
                    {
                        z.Set(DvergrWanted.ZKillCounted, true);
                        string prefab = Utils.GetPrefabName(__instance.gameObject);
                        bool mist = DvergrUtil.InMist(__instance.transform.position);
                        long peer = DvergrUtil.OwnerPeer(p);
                        if (p == Player.m_localPlayer || peer == 0L) DvergrRequests.RPC_Kill(0L, prefab, mist);
                        else ZRoutedRpc.instance?.InvokeRoutedRPC(peer, DvergrRpc.Kill, prefab, mist);
                    }
                }

                if (!DvergrUtil.IsDvergr(__instance)) return;
                if (MistSkirmishConfig.On && MistSkirmish.IsSkirmishDvergr(__instance)) return;   // 小競り合いのドヴェルグは当たらない＝罪にしない（MistlandsSkirmish.cs）
                long pursuing = DvergrWanted.PursuerTarget(__instance);
                if (pursuing == 0L && !DvergrUtil.InMist(__instance)) return;
                if (DvergrWanted.HiredBy(__instance) == p.GetPlayerID()) return;   // 雇った魔術師への誤射は罪にしない
                bool pursuer = pursuing != 0L;
                // 🔴 もう襲ってきているドヴェルグを殴るのは「抵抗」（信用は下げない）。直す前は殴り返すたびに暴行4点。
                bool hostile = !pursuer && DvergrWanted.IsHostile(__instance, p);
                // 🔴 同じ相手への暴行・抵抗は AssaultCooldown 秒に1回だけ数える（連撃・継続ダメージ・範囲攻撃で積もらない）。
                if (!dead && !DvergrWanted.TakeHitSlot(__instance, p.GetPlayerID())) return;
                int idx = DvergrWantedRules.HitPtsIndex(pursuer, hostile, dead);
                string kind = DvergrWantedRules.HitKind(pursuer, hostile, dead);
                DvergrWanted.Crime(p, kind, __instance.transform.position, DvergrConfig.Pts(idx), dead ? null : __instance);
            }
            catch (Exception e)
            {
                FirstN.Log("Dvergr.damage", 3, $"[Everheim][Dvergr] 被害の集計で例外: {e.Message}");
            }
        }
    }

    // ────────────────────────────── ★の表示 ──────────────────────────────

    /// <summary>画面右の状態アイコン（★と信用）。アイコンの下の文字で★を見せる（GTA の星の代わり）。</summary>
    public class SE_DvergrWanted : StatusEffect
    {
        public override string GetIconText()
        {
            return DvergrWanted.StarText(DvergrWanted.Stars) + (DvergrWanted.PendingCount > 0 ? " !" : "");
        }
    }

    public class SE_DvergrCredit : StatusEffect
    {
        public override string GetIconText()
        {
            return DvergrCredit.Received ? DvergrTier.Name(DvergrTier.Current) : "";
        }
    }

    internal static class DvergrHud
    {
        public const string WantedName = "EvDvWanted";
        public const string CreditName = "EvDvCredit";
        private static SE_DvergrWanted _wanted;
        private static SE_DvergrCredit _credit;

        public static void Register(ObjectDB db)
        {
            if (db == null) return;
            if (_wanted == null)
            {
                _wanted = ScriptableObject.CreateInstance<SE_DvergrWanted>();
                _wanted.name = WantedName;
                _wanted.m_name = "ドヴェルグの手配";
                _wanted.m_tooltip = "ドヴェルグに追われている。\n時間で下がる（霧の地の外だと速い）。\nすぐ消すなら、ドヴェルグかハルドール・ヒルディルに詫び金を払う。";
                _credit = ScriptableObject.CreateInstance<SE_DvergrCredit>();
                _credit.name = CreditName;
                _credit.m_name = "ドヴェルグとの関係";
                _credit.m_tooltip = "ドヴェルグとの信用（サーバー全員で共有）。拠点防衛・依頼・霧の地の素材の売却で上がる。";
            }
            Sprite trophy = Icon(db, "TrophyDvergr");
            Sprite circlet = Icon(db, "DvergerCirclet") ?? trophy;
            if (trophy != null) _wanted.m_icon = trophy;
            if (circlet != null) _credit.m_icon = circlet;
            if (!db.m_StatusEffects.Contains(_wanted)) db.m_StatusEffects.Add(_wanted);
            if (!db.m_StatusEffects.Contains(_credit)) db.m_StatusEffects.Add(_credit);
        }

        private static Sprite Icon(ObjectDB db, string prefab)
        {
            GameObject go = db.GetItemPrefab(prefab);
            ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
            Sprite[] icons = d != null ? d.m_itemData.m_shared.m_icons : null;
            return icons != null && icons.Length > 0 ? icons[0] : null;
        }

        public static void Refresh(Player p)
        {
            if (p == null || _wanted == null) return;
            SEMan se = p.GetSEMan();
            int hash = _wanted.NameHash();
            if (DvergrWanted.Stars > 0)
            {
                if (!se.HaveStatusEffect(hash)) se.AddStatusEffect(_wanted);
            }
            else if (se.HaveStatusEffect(hash)) se.RemoveStatusEffect(hash, true);
        }

        public static void Tick(Player p, bool inMist)
        {
            if (p == null || _credit == null) return;
            Refresh(p);
            SEMan se = p.GetSEMan();
            int hash = _credit.NameHash();
            if (inMist && DvergrCredit.Received)
            {
                if (!se.HaveStatusEffect(hash)) se.AddStatusEffect(_credit);
            }
            else if (se.HaveStatusEffect(hash)) se.RemoveStatusEffect(hash, true);
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_DvergrHud
    {
        private static void Postfix(ObjectDB __instance)
        {
            try { DvergrHud.Register(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim][Dvergr] 状態アイコンの登録に失敗: {e.Message}"); }
        }
    }

    /// <summary>自分の手配度を他人から見える場所（ZDO）へ、生まれ直したときにも写し直す。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class Player_OnSpawned_DvergrWanted
    {
        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer || !DvergrConfig.On) return;
            DvergrWanted.ResetSession();
            DvergrWanted.LocalUpdate(__instance, 0f);
            DvergrHud.Refresh(__instance);
            ZRoutedRpc.instance?.InvokeRoutedRPC(DvergrRpc.CreditReq);
        }
    }
}
