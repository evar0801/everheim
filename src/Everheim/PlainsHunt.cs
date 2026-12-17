using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 150_PlainsHunt — 平地の趣向「弱いやつから落とされる」の残り（[V-168]・[V-168追記] で作者が形を確定し、未実装だった分）。
    /// 種族ごとの倍率（HP ×2・攻撃 ×1.5）は 78_Plains（Plains.cs）が持つ。ここは「狙い」と「動き」。
    ///
    /// 作者の逐語（2026-09-19）:「一番防御力のないプレイヤーを優先して狙うかつ、一拍置く攻撃のパターンを増やすなど」
    /// 反証のあとの確定（[V-168追記]）: 防御最低のプレイヤーを名指し（原案のまま）／一拍は回り込みだけ（間にゆらぎ・予告なし）／
    /// 強さは種族ごとの倍率＋動き（回り込み・技の順番のゆらぎを平地の雑魚へ広げる）。
    ///
    /// ## 3つの仕組み
    ///
    /// | 何を | どこで | 中身 |
    /// |---|---|---|
    /// | 狙い | `BaseAI.FindEnemy` の後置き | 表の種族（既定はデスキート）は、感知できるプレイヤーのうち防御力の合計が一番低い人を返す。同点（差 0.5 以内）は近い人 |
    /// | 回り込み | prefab と生きている個体の `MonsterAI.m_circulateWhileCharging(Flying)` | 次の攻撃が使えるようになるまで、相手の周りを回る（バニラの動き）。半径は `RandomMovementArroundPoint` の前置きで表の値に差し替える |
    /// | 間のゆらぎ | `Attack.Start` の後置き | `m_lastAttackTime` を ±Jitter × 技の間隔 ずらす（56_Unpredictable と同じ型。間隔の倍率は掛けない） |
    ///
    /// 🔴 狙いを選び直すのはバニラの間隔のまま（`MonsterAI.UpdateTarget` が攻撃中でないとき2秒おきに `FindEnemy` を呼ぶ。1.0.17 を逆コンパイルして確認）。
    /// 🔴 他人の Player は手元で装備の枠が空なので、防御力は本人が ZDO に書いた値（`Threat.ArmorOf`・`ev_bodyarmor`）で比べる。
    /// 🔴 Shawesome の透明マント（しゃがみ＋肩の `ninebytecloak`）は同じ `FindEnemy` の後置きで狙いを消す。
    ///    こちらは優先度を上げて先に走り、透明な人を候補から外す（後から選び直して透明を破らない）。
    /// 🔴 半径を prefab の `m_randomMoveRange` で変えないのは、待機中にうろつく広さ（`RandomMovement` が同じ値の2倍を使う）まで変わるから。
    /// </summary>
    internal static class PlainsHuntConfig
    {
        public const string Section = "150_PlainsHunt";

        /// <summary>防御力の一番低いプレイヤーを狙う種族（prefab 名・カンマ区切り）。</summary>
        public const string DefaultLowest = "Deathsquito";

        /// <summary>回り込む種族と半径（prefab 名=m）。Hildir の頭目（GoblinBruteBros・GoblinShaman_Hildir）と船の個体は入れない（雑魚だけ）。</summary>
        public const string DefaultCircle =
            "Deathsquito=6,Goblin=4,GoblinArcher=10,GoblinShaman=8,GoblinBrute=5,GoblinMage_TW=8," +
            "DwarfGoblin=4,DwarfGoblinLoot=4,DwarfGoblinShaman=8";

        /// <summary>攻撃の間にゆらぎを入れる種族（prefab 名）。平地の雑魚ぜんぶ（78_Plains の HP の表から Hildir の頭目を除いたもの）。</summary>
        public const string DefaultJitterTargets =
            "Deathsquito,Goblin,GoblinArcher,GoblinShaman,GoblinBrute,Lox,BlobTar,Unbjorn,Prowler_TW,GoblinMage_TW," +
            "DwarfGoblin,DwarfGoblinShaman,DwarfGoblinLoot,DwarfGoblin_Boat,DwarfGoblinShaman_Boat";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> LowestArmor;
        public static ConfigEntry<string> Circle;
        public static ConfigEntry<float> Jitter;
        public static ConfigEntry<string> JitterTargets;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で平地の敵の狙いと動きを変える（[V-168]「弱いやつから落とされる」）。false でバニラに戻す。");
            LowestArmor = config.Bind(Section, "LowestArmor", DefaultLowest,
                "防御力の合計が一番低いプレイヤーを名指しで狙う種族（prefab 名をカンマ区切り）。空で無効。\n" +
                "感知できる人の中から選ぶ（壁の裏の人は透視しない）。同点（差 0.5 以内）は近い人。");
            Circle = config.Bind(Section, "Circle", DefaultCircle,
                "次の攻撃が使えるようになるまで相手の周りを回る種族と、その半径（prefab 名=メートル）。空で無効。\n" +
                "弓・魔法の種族は半径を大きくすると、間合いを取って回る。");
            Jitter = config.Bind(Section, "Jitter", 0.35f,
                new ConfigDescription(
                    "攻撃の間隔のゆらぎ幅（0〜0.8）。0.35 なら次に攻撃できるようになる時刻が ±35% ばらつく＝回る時間が毎回違う。0 で無効。",
                    new AcceptableValueRange<float>(0f, 0.8f)));
            JitterTargets = config.Bind(Section, "JitterTargets", DefaultJitterTargets,
                "攻撃の間隔にゆらぎを入れる種族（prefab 名をカンマ区切り）。56_Unpredictable の対象に入っている種族は二重に入れない。");

            ServerConfig.Register("plhOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("plhLow", () => LowestArmor.Value);
            ServerConfig.Register("plhCirc", () => Circle.Value);
            ServerConfig.Register("plhJit", () => ServerConfig.Num(Jitter.Value));
            ServerConfig.Register("plhJitT", () => JitterTargets.Value);
        }

        public static bool IsOn()
        {
            return Enabled != null && ServerConfig.GetInt("plhOn", Enabled.Value ? 1 : 0) == 1;
        }

        public static string LowestTable() { return LowestArmor == null ? DefaultLowest : ServerConfig.GetString("plhLow", LowestArmor.Value); }
        public static string CircleTable() { return Circle == null ? DefaultCircle : ServerConfig.GetString("plhCirc", Circle.Value); }
        public static float JitterAmount() { return Jitter == null ? 0.35f : ServerConfig.GetFloat("plhJit", Jitter.Value); }
        public static string JitterTable() { return JitterTargets == null ? DefaultJitterTargets : ServerConfig.GetString("plhJitT", JitterTargets.Value); }
    }

    internal static class PlainsHunt
    {
        /// <summary>同点とみなす防御力の差（防御力の合計で 0.5）。</summary>
        public const float ArmorTie = 0.5f;

        /// <summary>Shawesome の透明マントの prefab 名（Shawesomes_Divine_Armaments 5.0.4 の `InvisCloakAIPatch.invisCloakName`）。</summary>
        public const string InvisCloak = "ninebytecloak";

        private struct Orig { public bool Walk, Fly; }

        /// <summary>prefab 名 → 控えた元の回り込みの印（当て直しと無効化で戻すため）。</summary>
        private static readonly Dictionary<string, Orig> _orig = new Dictionary<string, Orig>(StringComparer.Ordinal);
        private static string _appliedSig;
        private static float _nextCheck;
        private static bool _checked;

        /// <summary>いま効いている表（後置き・前置きが読む）。無効なら空。</summary>
        internal static HashSet<string> LowestNow = new HashSet<string>(StringComparer.Ordinal);
        internal static Dictionary<string, float> CircleNow = new Dictionary<string, float>(StringComparer.Ordinal);
        internal static HashSet<string> JitterNow = new HashSet<string>(StringComparer.Ordinal);
        internal static float JitterNowAmount;

        /// <summary>個体 → 回る半径（表に無ければ -1）。表が変わったら作り直す（名前の文字列を毎フレーム作らないため）。</summary>
        private static readonly Dictionary<BaseAI, float> _radiusOf = new Dictionary<BaseAI, float>();

        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> _shoulder =
            AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_shoulderItem");

        public static void OnAwake(ZNetScene scene)
        {
            _appliedSig = null;
            Ensure(scene, "ワールドに入った時点");
            if (!_checked) { _checked = true; PlainsHuntCheck.Run(); }
        }

        public static void OnUpdate(ZNetScene scene)
        {
            if (Time.time < _nextCheck) return;
            _nextCheck = Time.time + 1f;
            Ensure(scene, ServerConfig.HasServerValues ? "サーバーの値が届いたので当て直した" : "設定が変わったので当て直した");
        }

        private static void Ensure(ZNetScene scene, string why)
        {
            if (scene == null || PlainsHuntConfig.Enabled == null) return;
            bool on = PlainsHuntConfig.IsOn();
            string lowRaw = PlainsHuntConfig.LowestTable(), circRaw = PlainsHuntConfig.CircleTable(), jitRaw = PlainsHuntConfig.JitterTable();
            float jit = Mathf.Clamp(PlainsHuntConfig.JitterAmount(), 0f, 0.8f);
            string sig = (on ? "1|" : "0|") + lowRaw + "|" + circRaw + "|" + ServerConfig.Num(jit) + "|" + jitRaw;
            if (sig == _appliedSig) return;
            if (_appliedSig == null && !on && _orig.Count == 0)
            {
                _appliedSig = sig; Clear(); return;
            }

            var bad = new List<string>();
            var missing = new List<string>();
            Dictionary<string, float> circle = ParseRadii(circRaw, bad);
            HashSet<string> lowest = ParseNames(lowRaw);
            HashSet<string> jitter = ParseNames(jitRaw);

            // 回り込み: prefab の印。前に当てたが表から消えたものは元へ戻す。
            var names = new HashSet<string>(circle.Keys, StringComparer.Ordinal);
            foreach (string n in _orig.Keys) names.Add(n);
            var circleNow = new Dictionary<string, float>(StringComparer.Ordinal);
            var firstSeen = new List<string>();
            foreach (string name in names)
            {
                GameObject go = scene.GetPrefab(name);
                MonsterAI ai = go != null ? go.GetComponent<MonsterAI>() : null;
                if (ai == null) { if (circle.ContainsKey(name)) missing.Add(name); continue; }
                if (!_orig.TryGetValue(name, out Orig o))
                {
                    o = new Orig
                    {
                        Walk = global::Everheim.Orig.Get(global::Everheim.Orig.Key(ai, "m_circulateWhileCharging"), ai.m_circulateWhileCharging),
                        Fly = global::Everheim.Orig.Get(global::Everheim.Orig.Key(ai, "m_circulateWhileChargingFlying"), ai.m_circulateWhileChargingFlying),
                    };
                    _orig[name] = o;
                    firstSeen.Add(Describe(go, ai, o));
                }
                bool want = on && circle.ContainsKey(name);
                SetCircle(ai, o, want);
                if (want) circleNow[name] = circle[name];
            }

            // 生きている個体にも同じ印を当てる（prefab を変えても、もう居る個体は元の値のまま）。
            int live = 0;
            foreach (Character c in Character.GetAllCharacters())
            {
                if (c == null || c.IsPlayer()) continue;
                string n = CreatureDrops.Clean(c.gameObject.name);
                if (!_orig.TryGetValue(n, out Orig o)) continue;
                MonsterAI ai = c.GetComponent<MonsterAI>();
                if (ai == null) continue;
                SetCircle(ai, o, circleNow.ContainsKey(n));
                live++;
            }

            // 狙いとゆらぎ: 実在する種族だけを効かせる。
            var lowestNow = new HashSet<string>(StringComparer.Ordinal);
            foreach (string n in lowest)
            {
                GameObject go = scene.GetPrefab(n);
                if (go == null || go.GetComponent<BaseAI>() == null) { if (!missing.Contains(n)) missing.Add(n); continue; }
                if (on) lowestNow.Add(n);
            }
            var jitterNow = new HashSet<string>(StringComparer.Ordinal);
            foreach (string n in jitter)
            {
                GameObject go = scene.GetPrefab(n);
                if (go == null || go.GetComponent<Humanoid>() == null) { if (!missing.Contains(n)) missing.Add(n); continue; }
                if (on && jit > 0f) jitterNow.Add(n);
            }

            LowestNow = lowestNow;
            CircleNow = circleNow;
            JitterNow = jitterNow;
            JitterNowAmount = on ? jit : 0f;
            _radiusOf.Clear();
            _appliedSig = sig;

            Plugin.Log.LogInfo($"[PlainsHunt] ready lowest={lowestNow.Count} circle={circleNow.Count} jitter={jitterNow.Count}" +
                               $" amount={ServerConfig.Num(JitterNowAmount)} live={live}" +
                               $" missing={(missing.Count == 0 ? "-" : string.Join(",", missing))}" +
                               $" bad={(bad.Count == 0 ? "-" : string.Join(",", bad))} on={(on ? 1 : 0)}（{why}）");
            foreach (string line in firstSeen) Plugin.Log.LogInfo("[PlainsHunt] 元の値 " + line);
        }

        private static void Clear()
        {
            LowestNow = new HashSet<string>(StringComparer.Ordinal);
            CircleNow = new Dictionary<string, float>(StringComparer.Ordinal);
            JitterNow = new HashSet<string>(StringComparer.Ordinal);
            JitterNowAmount = 0f;
            _radiusOf.Clear();
        }

        private static void SetCircle(MonsterAI ai, Orig o, bool want)
        {
            // 歩き・飛びの両方を立てる（どちらを読むかは `IsFlying()` で決まる。読まない方は害が無い）。外すときは元の印へ。
            ai.m_circulateWhileCharging = want || o.Walk;
            ai.m_circulateWhileChargingFlying = want || o.Fly;
        }

        /// <summary>元の値の1行（複製のログで「一拍」の長さを見積もるため。技の間隔と射程も添える）。</summary>
        private static string Describe(GameObject go, MonsterAI ai, Orig o)
        {
            var sb = new StringBuilder();
            sb.Append(go.name).Append(": 回り込み 歩き=").Append(o.Walk).Append(" 飛び=").Append(o.Fly)
              .Append(" 半径=").Append(ServerConfig.Num(ai.m_randomMoveRange))
              .Append(" 最短の間=").Append(ServerConfig.Num(ai.m_minAttackInterval)).Append('s');
            Humanoid hum = go.GetComponent<Humanoid>();
            if (hum != null)
                foreach (GameObject item in Weapons(hum))
                {
                    ItemDrop drop = item.GetComponent<ItemDrop>();
                    ItemDrop.ItemData.SharedData sh = drop != null && drop.m_itemData != null ? drop.m_itemData.m_shared : null;
                    if (sh == null || sh.m_attack == null) continue;
                    sb.Append(" / ").Append(item.name).Append(" 間隔=").Append(ServerConfig.Num(sh.m_aiAttackInterval))
                      .Append("s 射程=").Append(ServerConfig.Num(sh.m_aiAttackRange));
                    // 即決の印（m_aiPrioritized）が付いた技は、ゆらぎを入れても空けば必ず選ばれる。
                    // 56_Unpredictable の DropPriority は平地の雑魚に当たらないので、付いているかだけ複製のログで見る。
                    if (sh.m_aiPrioritized) sb.Append(" 即決");
                }
            return sb.ToString();
        }

        private static IEnumerable<GameObject> Weapons(Humanoid hum)
        {
            if (hum.m_defaultItems != null)
                foreach (GameObject g in hum.m_defaultItems) if (g != null) yield return g;
            if (hum.m_randomWeapon != null)
                foreach (GameObject g in hum.m_randomWeapon) if (g != null) yield return g;
            if (hum.m_randomSets != null)
                foreach (Humanoid.ItemSet set in hum.m_randomSets)
                    if (set != null && set.m_items != null)
                        foreach (GameObject g in set.m_items) if (g != null) yield return g;
        }

        internal static HashSet<string> ParseNames(string text)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(text)) return set;
            foreach (string raw in text.Split(','))
            {
                string n = raw.Trim();
                if (n.Length > 0) set.Add(n);
            }
            return set;
        }

        /// <summary>`名前=半径` の表。半径は 1〜30m（外れたものは bad へ）。</summary>
        internal static Dictionary<string, float> ParseRadii(string text, List<string> bad)
        {
            var map = new Dictionary<string, float>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(text)) return map;
            foreach (string raw in text.Split(','))
            {
                string part = raw.Trim();
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                if (eq <= 0 || !float.TryParse(part.Substring(eq + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float r)
                    || r < 1f || r > 30f)
                {
                    bad.Add(part);
                    continue;
                }
                map[part.Substring(0, eq).Trim()] = r;
            }
            return map;
        }

        // ---------------------------------------------------------------- 狙い

        /// <summary>候補1人ぶん（純粋な選び方を自己検査で確かめるために、Player から切り離してある）。</summary>
        internal struct Cand { public float Armor, Dist; }

        /// <summary>防御力が一番低い候補の番号。同点（差 <see cref="ArmorTie"/> 以内）は近い方。空なら -1。</summary>
        internal static int PickLowest(List<Cand> cands)
        {
            if (cands == null || cands.Count == 0) return -1;
            float min = float.MaxValue;
            foreach (Cand c in cands) if (c.Armor < min) min = c.Armor;
            int best = -1;
            float bestDist = float.MaxValue;
            for (int i = 0; i < cands.Count; i++)
            {
                if (cands[i].Armor > min + ArmorTie) continue;
                if (cands[i].Dist < bestDist) { bestDist = cands[i].Dist; best = i; }
            }
            return best;
        }

        /// <summary>Shawesome の透明マントで隠れている人か（Shawesome と同じ判定。他人の端末では肩の枠が空なので分からない）。</summary>
        internal static bool LooksInvisible(Player p)
        {
            if (p == null || !p.IsCrouching()) return false;
            ItemDrop.ItemData s = _shoulder(p);
            return s != null && s.m_dropPrefab != null && s.m_dropPrefab.name == InvisCloak;
        }

        private static readonly List<Player> _players = new List<Player>();
        private static readonly List<Cand> _cands = new List<Cand>();

        /// <summary>この個体が狙うべき人（防御最低）。表の種族でない・候補が居ないなら null。</summary>
        internal static Character LowestArmorTarget(BaseAI ai)
        {
            if (ai == null || LowestNow.Count == 0) return null;
            if (!LowestNow.Contains(CreatureDrops.Clean(ai.gameObject.name))) return null;
            Vector3 here = ai.transform.position;
            _players.Clear();
            _cands.Clear();
            foreach (Player p in Player.GetAllPlayers())
            {
                if (p == null || p.IsDead() || p.InGhostMode() || p.InDebugFlyMode() || p.m_aiSkipTarget) continue;
                if (p == Player.m_localPlayer && CinematicsManager.IsPlaying()) continue;
                if (LooksInvisible(p)) continue;
                if (!ai.IsEnemy(p) || !ai.CanSenseTarget(p)) continue;
                _players.Add(p);
                _cands.Add(new Cand { Armor = Threat.ArmorOf(p), Dist = Vector3.Distance(here, p.transform.position) });
            }
            int i = PickLowest(_cands);
            Character pick = i >= 0 ? _players[i] : null;
            _players.Clear();
            return pick;
        }

        // ---------------------------------------------------------------- 回り込みの半径・間のゆらぎ

        /// <summary>この個体が回る半径。表に無ければ -1。</summary>
        internal static float RadiusOf(BaseAI ai)
        {
            if (ai == null || CircleNow.Count == 0) return -1f;
            if (_radiusOf.TryGetValue(ai, out float r)) return r;
            if (_radiusOf.Count > 1024) _radiusOf.Clear();   // 消えた個体を溜め込まない
            r = CircleNow.TryGetValue(CreatureDrops.Clean(ai.gameObject.name), out float v) ? v : -1f;
            _radiusOf[ai] = r;
            return r;
        }

        /// <summary>攻撃が始まった後で、次に使えるようになる時刻をずらす（個体ごとの ItemData なので他の個体に漏れない）。</summary>
        internal static void Jitter(Humanoid who, ItemDrop.ItemData weapon)
        {
            if (JitterNow.Count == 0 || JitterNowAmount <= 0f || who == null || weapon == null || weapon.m_shared == null) return;
            if (who.IsPlayer()) return;
            string name = CreatureDrops.Clean(who.gameObject.name);
            if (!JitterNow.Contains(name)) return;
            if (UnpredictableJitters(name)) return;   // 56_Unpredictable が同じ個体をずらすなら二重にしない
            float iv = weapon.m_shared.m_aiAttackInterval;
            if (iv <= 0f) return;
            weapon.m_lastAttackTime += UnityEngine.Random.Range(-JitterNowAmount, JitterNowAmount) * iv;
        }

        private static bool UnpredictableJitters(string name)
        {
            if (UnpredictableConfig.Enabled == null) return false;
            bool on = ServerConfig.GetInt("unpEnabled", UnpredictableConfig.Enabled.Value ? 1 : 0) == 1;
            return on && ServerConfig.GetFloat("unpJitter", UnpredictableConfig.Jitter.Value) > 0f && Unpredictable.IsTarget(name);
        }
    }

    /// <summary>
    /// 起動時の自己検査（`[PlainsHuntCheck] PASS|FAIL|done`）。選び方の純粋な部分と、パッチが載っているかを見る。
    /// 実際に狙いが変わるか・回るかは、ワールドの中でしか分からない（PENDING）。
    /// </summary>
    internal static class PlainsHuntCheck
    {
        private static int _pass, _fail;

        public static void Run()
        {
            _pass = 0; _fail = 0;
            try
            {
                var c = new List<PlainsHunt.Cand>();
                Expect("空なら選ばない", PlainsHunt.PickLowest(c), -1);
                c.Add(new PlainsHunt.Cand { Armor = 30f, Dist = 5f });
                Expect("1人ならその人", PlainsHunt.PickLowest(c), 0);
                c.Clear();
                c.Add(new PlainsHunt.Cand { Armor = 50f, Dist = 2f }); c.Add(new PlainsHunt.Cand { Armor = 20f, Dist = 30f });
                Expect("遠くても防御の低い人", PlainsHunt.PickLowest(c), 1);
                c.Clear();
                c.Add(new PlainsHunt.Cand { Armor = 20f, Dist = 10f }); c.Add(new PlainsHunt.Cand { Armor = 20.3f, Dist = 2f });
                Expect("同点（差0.5以内）は近い人", PlainsHunt.PickLowest(c), 1);
                c.Clear();
                c.Add(new PlainsHunt.Cand { Armor = 20f, Dist = 10f }); c.Add(new PlainsHunt.Cand { Armor = 21f, Dist = 2f });
                Expect("差が0.5を超えたら近くても選ばない", PlainsHunt.PickLowest(c), 0);
                c.Clear();
                c.Add(new PlainsHunt.Cand { Armor = 0f, Dist = 50f }); c.Add(new PlainsHunt.Cand { Armor = 100f, Dist = 1f }); c.Add(new PlainsHunt.Cand { Armor = 0.4f, Dist = 40f });
                Expect("裸の2人のうち近い方", PlainsHunt.PickLowest(c), 2);

                var bad = new List<string>();
                Dictionary<string, float> r = PlainsHunt.ParseRadii("A=6, B=0.5,C=x,D=31,=4,E=10", bad);
                Expect("半径の表の読み（良い行）", r.Count, 2);
                Expect("半径の表の読み（悪い行）", bad.Count, 4);

                Patched(AccessTools.Method(typeof(BaseAI), "FindEnemy"), typeof(BaseAI_FindEnemy_PlainsHunt), false, "BaseAI.FindEnemy の後置き");
                Patched(AccessTools.Method(typeof(BaseAI), "RandomMovementArroundPoint"), typeof(BaseAI_RandomMovementArroundPoint_PlainsHunt), true, "BaseAI.RandomMovementArroundPoint の前置き");
                Patched(AccessTools.Method(typeof(Attack), "Start"), typeof(Attack_Start_PlainsHunt), false, "Attack.Start の後置き");
            }
            catch (Exception e)
            {
                _fail++;
                Plugin.Log.LogWarning("[PlainsHuntCheck] FAIL 検査そのものが落ちた: " + e.Message);
            }
            Plugin.Log.LogInfo($"[PlainsHuntCheck] done pass={_pass} fail={_fail}");
        }

        private static void Expect(string what, int got, int want)
        {
            if (got == want) { _pass++; Plugin.Log.LogInfo($"[PlainsHuntCheck] PASS {what}"); }
            else { _fail++; Plugin.Log.LogWarning($"[PlainsHuntCheck] FAIL {what}（期待 {want}・実際 {got}）"); }
        }

        private static void Patched(System.Reflection.MethodBase target, Type patchClass, bool prefix, string what)
        {
            bool found = false;
            Patches info = target != null ? Harmony.GetPatchInfo(target) : null;
            if (info != null)
                foreach (Patch p in prefix ? info.Prefixes : info.Postfixes)
                    if (p.PatchMethod != null && p.PatchMethod.DeclaringType == patchClass) { found = true; break; }
            if (found) { _pass++; Plugin.Log.LogInfo($"[PlainsHuntCheck] PASS {what} が載っている"); }
            else { _fail++; Plugin.Log.LogWarning($"[PlainsHuntCheck] FAIL {what} が載っていない（対象 {(target == null ? "無し" : "有り")}）"); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_PlainsHunt
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ZNetScene __instance)
        {
            try { PlainsHunt.OnAwake(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/平地の狩り] 150_PlainsHunt の適用に失敗した: {e}"); }
        }
    }

    /// <summary>サーバーの値が後から届いたときに当て直す（1秒おきに値の組を比べるだけ）。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_PlainsHunt
    {
        private static void Postfix(ZNetScene __instance)
        {
            try { PlainsHunt.OnUpdate(__instance); }
            catch (Exception e) { FirstN.Log("plainshunt_upd", 3, $"[Everheim/平地の狩り] 当て直しに失敗した: {e.Message}"); }
        }
    }

    /// <summary>デスキートの狙いを、感知できるプレイヤーのうち防御力の一番低い人にする。</summary>
    [HarmonyPatch(typeof(BaseAI), "FindEnemy")]
    public static class BaseAI_FindEnemy_PlainsHunt
    {
        // Shawesome の透明マントの後置き（既定の優先度）が最後に狙いを見られるよう、先に走る。
        [HarmonyPriority(Priority.High)]
        private static void Postfix(BaseAI __instance, ref Character __result)
        {
            if (__result == null || PlainsHunt.LowestNow.Count == 0) return;   // 感知している敵が居ないときは触らない
            try
            {
                Character pick = PlainsHunt.LowestArmorTarget(__instance);
                if (pick != null && pick != __result)
                {
                    FirstN.Log("plainshunt_pick", 5,
                        $"[PlainsHunt] {CreatureDrops.Clean(__instance.gameObject.name)} の狙いを {__result.GetHoverName()} から " +
                        $"{pick.GetHoverName()}（防御 {ServerConfig.Num(Threat.ArmorOf(pick))}）へ替えた");
                    __result = pick;
                }
            }
            catch (Exception e) { FirstN.Log("plainshunt_find", 3, $"[Everheim/平地の狩り] 狙いの選び直しに失敗した: {e.Message}"); }
        }
    }

    /// <summary>
    /// 回り込みの半径を表の値に差し替える。MonsterAI の「次の攻撃まで回る」分岐は `m_randomMoveRange` を渡すので、
    /// 渡された値がそれと同じときだけ替える（炎から逃げる・ほかの回り方の呼び出しは触らない）。
    /// </summary>
    [HarmonyPatch(typeof(BaseAI), "RandomMovementArroundPoint")]
    public static class BaseAI_RandomMovementArroundPoint_PlainsHunt
    {
        // 引数は位置で束縛する（__2 = distance）。名前で束縛すると Iron Gate が引数名を変えただけで落ちる（Threat.cs と同じ）。
        private static void Prefix(BaseAI __instance, ref float __2)
        {
            if (PlainsHunt.CircleNow.Count == 0 || __instance == null) return;
            try
            {
                if (!Mathf.Approximately(__2, __instance.m_randomMoveRange)) return;
                float r = PlainsHunt.RadiusOf(__instance);
                if (r > 0f) __2 = r;
            }
            catch (Exception e) { FirstN.Log("plainshunt_circ", 3, $"[Everheim/平地の狩り] 回り込みの半径の差し替えに失敗した: {e.Message}"); }
        }
    }

    /// <summary>平地の雑魚の攻撃の間隔にゆらぎを入れる（`m_lastAttackTime` が書かれた後でずらすので後置き）。</summary>
    [HarmonyPatch(typeof(Attack), "Start")]
    public static class Attack_Start_PlainsHunt
    {
        private static void Postfix(Humanoid character, ItemDrop.ItemData weapon, bool __result)
        {
            if (!__result || PlainsHunt.JitterNow.Count == 0) return;
            try { PlainsHunt.Jitter(character, weapon); }
            catch (Exception e) { FirstN.Log("plainshunt_jit", 3, $"[Everheim/平地の狩り] 間のゆらぎに失敗した: {e.Message}"); }
        }
    }
}
