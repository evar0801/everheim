using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 95_BossHealth — 全ボス（エイクシュル以外）の HP を「1人・その段階の最強武器を最大強化・素で30分」から
    /// 逆算した倍率で上げる（[V-283]・`docs/design/moder_raid.md` §5）。
    ///   - 当てるのは prefab の `Character.m_health`（控えたバニラ値 × 倍率）。30 分は1人の値・ボスの星は BossStars で 0。
    ///   - 人数: バニラは HP ではなく「受けるダメージ ÷ (1 + 0.3×(人数−1))」で効かせる（`Character.ApplyDamage`・
    ///     人数はボスから水平 100m 以内・5人まで）。表のボスだけ、これを「÷ (1 + HealthPerPlayer×(人数−1))」・
    ///     MaxPlayers 人までに置き換える（`docs/design/boss_hp_player_scaling.md`）。
    ///   - 倍率は1か所に寄せる。EpicBossFights の Health はエイクシュル以外 1 に戻す（cfg 側・§5）。
    ///   - 氷の王・第2形態（`FrozenKing_p2`）は近接が全部通らず式で決まらないので、既定の表に入れない（バニラのまま）。
    ///   - 値の組はサーバーから届いたものを優先し、届いたら当て直す（GjallTweaks と同じ型）。
    /// </summary>
    internal static class BossHealthConfig
    {
        public const string Section = "95_BossHealth";

        /// <summary>§5 の「base の倍率」（帯の中の最強の近接で 30 分）。</summary>
        public const string DefaultTable =
            "gd_king=4,Bonemass=6,Dragon=5.4,GoblinKing=5,SeekerQueen=5.6,Fader=4,FrozenKing=10,FrozenKing_p3=3.4";

        public const float DefaultPerPlayer = 0.7f;
        public const int DefaultMaxPlayers = 10;

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Multipliers;
        public static ConfigEntry<float> HealthPerPlayer;
        public static ConfigEntry<int> MaxPlayers;
        public static ConfigEntry<bool> AspectsMatchReal;
        public static ConfigEntry<string> MatchTo;

        /// <summary>
        /// 体力をほかのボスとそろえる組の既定（2026-12-05）。友人「ヴリコラカスのHP量多い可能性大」→ 作者（選択式の答え）「沼のバニラボスおおこつにあわせよう」。
        /// ヴリコラカス（Monstrum の沼のミニボス）を、骨の塊（Bonemass）の今の体力（表の倍率込み）と同じにし、人数の上乗せも骨の塊と同じ（1 + HealthPerPlayer×(人数−1)）に扱う。
        /// </summary>
        public const string DefaultMatch = "BossVrykolathas_TW=Bonemass";

        /// <summary>氷の王・第2形態が呼ぶ化身 → 本物のボス（2026-10-22 作者「化身の体力を本物と同レベルにしよう」→ Everheim の本物と同じ）。</summary>
        public static readonly string[][] Aspects =
        {
            new[] { "Aspect_Eikthyr", "Eikthyr" }, new[] { "Aspect_Elder", "gd_king" }, new[] { "Aspect_Bonemass", "Bonemass" },
            new[] { "Aspect_Moder", "Dragon" }, new[] { "Aspect_Yagluth", "GoblinKing" }, new[] { "Aspect_SeekerQueen", "SeekerQueen" },
            new[] { "Aspect_Fader", "Fader" },
        };

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true でボスの HP を下の倍率で上げる（[V-283]）。false でバニラの HP に戻す。");
            Multipliers = config.Bind(Section, "Multipliers", DefaultTable,
                "prefab 名=倍率 をカンマ区切りで。倍率は prefab の m_health（バニラ値）に掛ける。" +
                "既定は「1人・その段階の最強武器を最大強化・素で30分」から逆算した値（moder_raid.md §5）。" +
                "エイクシュル（Eikthyr）と氷の王・第2形態（FrozenKing_p2）は既定に入れていない。");

            HealthPerPlayer = config.Bind(Section, "HealthPerPlayer", DefaultPerPlayer,
                new ConfigDescription("表のボスだけ、1人増えるごとに実効の HP をこの割合で上乗せする（受けるダメージを 1 + 値×(人数−1) で割る）。" +
                                      "バニラは 0.3。0.7 なら 4人で ×3.1＝1人の30分が理想で約23分（boss_hp_player_scaling.md）。",
                    new AcceptableValueRange<float>(0f, 2f)));
            MaxPlayers = config.Bind(Section, "MaxPlayers", DefaultMaxPlayers,
                new ConfigDescription("上の上乗せで数える人数の上限（ボスから水平 100m 以内の人数。バニラは 5）。",
                    new AcceptableValueRange<int>(1, 25)));

            AspectsMatchReal = config.Bind(Section, "AspectsMatchReal", true,
                "true で、氷の王・第2形態が呼ぶ化身7体（エイクシュル〜フェーダー）の体力を、その本物のボスの今の体力（上の倍率込み）と同じにする。" +
                "人数の上乗せも本物と同じに扱う。🔵 第2形態の体力 7,000 は化身が倒れたときの爆発（プレイヤー以外へ 1,000）で減る作りなので、化身を強くすると第2形態が長くなる（2026-10-22・作者決裁）。");
            MatchTo = config.Bind(Section, "MatchTo", DefaultMatch,
                "prefab 名=そろえる相手 をカンマ区切りで。左のボスの体力を、右のボスの今の体力（上の倍率込み）と同じにし、人数の上乗せも右と同じに扱う。" +
                "ここに入れたボスには 70_GearTweaks の体力の倍率（VrykolathasHealthMultiplier）を掛けない。空にすると前のまま。");
            ServerConfig.Register("bhMatch", () => MatchTo.Value);
            ServerConfig.Register("bhEnabled", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("bhAspects", () => AspectsMatchReal.Value ? "1" : "0");
            ServerConfig.Register("bhTable", () => Multipliers.Value);
            ServerConfig.Register("bhPerPlayer", () => ServerConfig.Num(HealthPerPlayer.Value));
            ServerConfig.Register("bhMaxPlayers", () => ServerConfig.Num(MaxPlayers.Value));
        }

        public static float PerPlayer()
        {
            return HealthPerPlayer == null ? DefaultPerPlayer : ServerConfig.GetFloat("bhPerPlayer", HealthPerPlayer.Value);
        }

        public static int MaxCount()
        {
            return MaxPlayers == null ? DefaultMaxPlayers : Math.Max(1, ServerConfig.GetInt("bhMaxPlayers", MaxPlayers.Value));
        }

        /// <summary>n 人のときの実効 HP の倍率（1人＝1）。</summary>
        public static float Factor(int n, float perPlayer)
        {
            return 1f + (n - 1) * perPlayer;
        }

        public static bool IsOn()
        {
            return Enabled != null && ServerConfig.GetInt("bhEnabled", Enabled.Value ? 1 : 0) == 1;
        }

        public static bool AspectsOn()
        {
            return AspectsMatchReal != null && ServerConfig.GetInt("bhAspects", AspectsMatchReal.Value ? 1 : 0) == 1;
        }

        public static string MatchText()
        {
            return MatchTo == null ? DefaultMatch : ServerConfig.GetString("bhMatch", MatchTo.Value);
        }

        /// <summary>そろえる組（左の名前 → 右の名前）。今の設定で、表が有効なときだけ。GearTweaks が自分の体力の倍率を止めるのに使う。</summary>
        public static bool Matches(string prefab)
        {
            if (!IsOn() || string.IsNullOrEmpty(prefab)) return false;
            return ParseMatch(MatchText(), new List<string>()).ContainsKey(prefab);
        }

        /// <summary>"name=target,name=target" を読む。読めない項目・自分自身へ向けた項目は飛ばして bad へ。</summary>
        public static Dictionary<string, string> ParseMatch(string text, List<string> bad)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(text)) return map;
            foreach (string raw in text.Split(','))
            {
                string part = raw.Trim();
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                string a = eq > 0 ? part.Substring(0, eq).Trim() : "", b = eq > 0 ? part.Substring(eq + 1).Trim() : "";
                if (a.Length == 0 || b.Length == 0 || a == b) { bad.Add(part); continue; }
                map[a] = b;
            }
            return map;
        }

        /// <summary>
        /// 判断（ロジックテスト tools/offline_check/PatchAll/Checks/BossMatchCheck.cs）: 表の倍率とそろえる組から、各ボスの1人の体力と「人数の上乗せを表と同じに扱うか」を決める。
        /// vanilla はバニラの m_health。そろえる相手が表にあればその倍率込み、無ければ相手のバニラ値。相手が分からなければ自分のバニラ値のまま。
        /// </summary>
        public static Dictionary<string, float> Plan(IDictionary<string, float> vanilla, IDictionary<string, float> table, IDictionary<string, string> match, ISet<string> scaled)
        {
            var hp = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var kv in vanilla)
            {
                float mul = table != null && table.TryGetValue(kv.Key, out float m) ? m : 1f;
                hp[kv.Key] = kv.Value * mul;
                if (mul != 1f) scaled?.Add(kv.Key);
            }
            if (match == null) return hp;
            foreach (var kv in match)
            {
                if (!vanilla.ContainsKey(kv.Key) || !hp.TryGetValue(kv.Value, out float want)) continue;
                hp[kv.Key] = want;
                if (scaled != null) { if (scaled.Contains(kv.Value)) scaled.Add(kv.Key); else scaled.Remove(kv.Key); }
            }
            return hp;
        }

        public static string Table()
        {
            return Multipliers == null ? DefaultTable : ServerConfig.GetString("bhTable", Multipliers.Value);
        }

        /// <summary>"name=mul,name=mul" を読む。読めない項目は飛ばして bad へ。</summary>
        public static Dictionary<string, float> Parse(string text, List<string> bad)
        {
            var map = new Dictionary<string, float>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(text)) return map;
            foreach (string raw in text.Split(','))
            {
                string part = raw.Trim();
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                float mul;
                if (eq <= 0 || !float.TryParse(part.Substring(eq + 1).Trim(), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out mul) || mul <= 0f)
                {
                    bad.Add(part);
                    continue;
                }
                map[part.Substring(0, eq).Trim()] = mul;
            }
            return map;
        }
    }

    internal static class BossHealthApply
    {
        /// <summary>prefab 名 → 控えたバニラの m_health（当て直しで倍率が重ならないように）。</summary>
        [NoCarry] private static readonly Dictionary<string, float> _orig = global::Everheim.Orig.Shared("BossHealthApply._orig", () => new Dictionary<string, float>(StringComparer.Ordinal));
        /// <summary>人数の上乗せを置き換えるボス（いま倍率が当たっている prefab 名）。</summary>
        private static readonly HashSet<string> _scaled = new HashSet<string>(StringComparer.Ordinal);
        private static readonly AccessTools.FieldRef<Game, int> _forcePlayers = AccessTools.FieldRefAccess<Game, int>("m_forcePlayers");
        private static string _appliedSig;
        private static float _nextCheck;

        public static bool IsScaled(Character ch)
        {
            return _scaled.Count > 0 && _scaled.Contains(Utils.GetPrefabName(ch.gameObject));
        }

        /// <summary>
        /// ApplyDamage の前に掛ける倍率。後でバニラが掛ける 1/(1+0.3×(nv−1)) を打ち消し、1/(1+per×(n−1)) にする。
        /// nv はバニラの人数（5人まで）、n はこちらの人数（MaxPlayers まで）。コンソールの `players N` で固定されていればそれを使う。
        /// </summary>
        public static float ExtraScale(Vector3 pos, out int n, out int nv)
        {
            Game g = Game.instance;
            n = nv = 1;
            if (g == null) return 1f;
            nv = g.GetPlayerDifficulty(pos);
            int forced = _forcePlayers(g);
            n = forced > 0 ? forced : Player.GetPlayersInRangeXZ(pos, g.m_difficultyScaleRange);
            n = Mathf.Clamp(n, 1, BossHealthConfig.MaxCount());
            float vanilla = BossHealthConfig.Factor(nv, g.m_healthScalePerPlayer);
            float ours = BossHealthConfig.Factor(n, BossHealthConfig.PerPlayer());
            return ours <= 0f ? 1f : vanilla / ours;
        }

        public static void OnAwake(ZNetScene scene)
        {
            _appliedSig = null;
            Ensure(scene, "ワールドに入った時点");
        }

        public static void OnUpdate(ZNetScene scene)
        {
            if (Time.time < _nextCheck) return;
            _nextCheck = Time.time + 1f;
            Ensure(scene, ServerConfig.HasServerValues ? "サーバーの値が届いたので当て直した" : "設定が変わったので当て直した");
        }

        private static void Ensure(ZNetScene scene, string why)
        {
            if (scene == null || BossHealthConfig.Enabled == null) return;
            bool on = BossHealthConfig.IsOn();
            string table = BossHealthConfig.Table();
            float per = BossHealthConfig.PerPlayer();
            int max = BossHealthConfig.MaxCount();
            bool asp = on && BossHealthConfig.AspectsOn();
            string matchText = on ? BossHealthConfig.MatchText() : "";
            string sig = (on ? "1|" : "0|") + (asp ? "a|" : "-|") + table + "|" + ServerConfig.Num(per) + "|" + ServerConfig.Num(max) + "|" + matchText;
            if (sig == _appliedSig) return;
            // 一度も当てておらず、無効なら何もしない（バニラのまま）。
            if (_appliedSig == null && !on) { _appliedSig = sig; return; }

            var bad = new List<string>();
            Dictionary<string, float> map = BossHealthConfig.Parse(table, bad);

            // 前に当てたが今回の表から消えたものは、バニラへ戻す。
            var names = new HashSet<string>(map.Keys, StringComparer.Ordinal);
            foreach (string n in _orig.Keys) names.Add(n);

            _scaled.Clear();
            int applied = 0;
            var missing = new List<string>();
            var texts = new List<string>();
            foreach (string name in names)
            {
                float mul = 1f;
                if (on && map.TryGetValue(name, out float m)) mul = m;
                GameObject go = scene.GetPrefab(name);
                Character ch = go != null ? go.GetComponent<Character>() : null;
                if (ch == null)
                {
                    if (map.ContainsKey(name)) missing.Add(name);
                    continue;
                }
                if (!_orig.TryGetValue(name, out float vanilla))
                {
                    vanilla = ch.m_health;
                    _orig[name] = vanilla;
                }
                ch.m_health = vanilla * mul;
                if (mul != 1f) { applied++; _scaled.Add(name); }
                texts.Add($"{name} {ServerConfig.Num(vanilla)}→{ServerConfig.Num(ch.m_health)}");
            }
            // そろえる組（2026-12-05・ヴリコラカス＝骨の塊）: 相手の今の体力（表の倍率込み）をそのまま写し、人数の上乗せも相手と同じに扱う
            var matchMap = BossHealthConfig.ParseMatch(matchText, bad);
            if (matchMap.Count > 0)
            {
                var vanillaMap = new Dictionary<string, float>(StringComparer.Ordinal);
                foreach (var kv in matchMap)
                    foreach (string nm in new[] { kv.Key, kv.Value })
                    {
                        if (vanillaMap.ContainsKey(nm)) continue;
                        GameObject g2 = scene.GetPrefab(nm);
                        Character c2 = g2 != null ? g2.GetComponent<Character>() : null;
                        if (c2 == null) { missing.Add(nm); continue; }
                        if (!_orig.TryGetValue(nm, out float v2)) { v2 = c2.m_health; _orig[nm] = v2; }
                        vanillaMap[nm] = v2;
                    }
                var plan = BossHealthConfig.Plan(vanillaMap, on ? map : null, matchMap, _scaled);
                foreach (var kv in matchMap)
                {
                    GameObject g3 = scene.GetPrefab(kv.Key);
                    Character c3 = g3 != null ? g3.GetComponent<Character>() : null;
                    if (c3 == null || !plan.TryGetValue(kv.Key, out float hp3) || !plan.ContainsKey(kv.Value)) continue;
                    c3.m_health = hp3;
                    applied++;
                    texts.Add($"{kv.Key} {ServerConfig.Num(vanillaMap[kv.Key])}→{ServerConfig.Num(hp3)}（{kv.Value} と同じ・BOSSHP_MATCH）");
                }
            }
            // 化身: 本物の今の体力をそのまま写す（本物の倍率を変えたら一緒に変わる）。無効なら化身のバニラへ戻す。
            foreach (string[] pair in BossHealthConfig.Aspects)
            {
                GameObject ago = scene.GetPrefab(pair[0]);
                Character ach = ago != null ? ago.GetComponent<Character>() : null;
                if (ach == null) { if (asp) missing.Add(pair[0]); continue; }
                if (!_orig.TryGetValue(pair[0], out float av)) { av = ach.m_health; _orig[pair[0]] = av; }
                GameObject rgo = scene.GetPrefab(pair[1]);
                Character rch = rgo != null ? rgo.GetComponent<Character>() : null;
                float want = asp && rch != null ? rch.m_health : av;
                ach.m_health = want;
                if (asp && rch != null)
                {
                    applied++;
                    if (_scaled.Contains(pair[1])) _scaled.Add(pair[0]);
                    texts.Add($"{pair[0]} {ServerConfig.Num(av)}→{ServerConfig.Num(want)}（{pair[1]} と同じ）");
                }
            }
            _appliedSig = sig;

            var curve = new List<string>();
            for (int n = 1; n <= Math.Min(max, 6); n++)
                curve.Add($"{n}人×{BossHealthConfig.Factor(n, per):0.##}");
            Plugin.Log.LogInfo($"[BossHealth] applied={applied} missing={(missing.Count == 0 ? "-" : string.Join(",", missing))}" +
                               $" bad={(bad.Count == 0 ? "-" : string.Join(",", bad))} on={(on ? 1 : 0)}" +
                               $" perPlayer={ServerConfig.Num(per)} maxPlayers={max}（{why}）: " +
                               string.Join(" / ", texts) + " ｜ 実効HP " + string.Join(" ", curve));
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_BossHealth
    {
        private static void Postfix(ZNetScene __instance)
        {
            try { BossHealthApply.OnAwake(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/ボスのHP] 95_BossHealth の適用に失敗した: {e}"); }
        }
    }

    /// <summary>
    /// 表のボスが受けるダメージに、人数の上乗せの置き換え分を掛ける。バニラの ÷(1+0.3×(人数−1)) は本体の中で後から掛かる。
    /// ApplyDamage はボスの持ち主（近くのクライアント）で走るので、人数もそこで数える。
    /// </summary>
    [HarmonyPatch(typeof(Character), nameof(Character.ApplyDamage))]
    public static class Character_ApplyDamage_BossHealth
    {
        private static void Prefix(Character __instance, HitData hit)
        {
            try
            {
                if (hit == null || __instance.IsPlayer() || !BossHealthApply.IsScaled(__instance)) return;
                if (PlayerHpScaleConfig.On()) return;   // 364_PlayerHpScale が人数の分を最大体力へ移している（2026-11-27）
                float k = BossHealthApply.ExtraScale(__instance.transform.position, out int n, out int nv);
                if (k == 1f) return;
                hit.ApplyModifier(k);
                FirstN.Log("bosshp_pp", 5, $"[BossHealth] 人数 {n}（バニラの数え {nv}）: {Utils.GetPrefabName(__instance.gameObject)} の受けるダメージ ×{k:0.###}");
            }
            catch (Exception e) { FirstN.Log("bosshp_pp_err", 3, $"[Everheim/ボスのHP] 人数の上乗せに失敗した: {e.Message}"); }
        }
    }

    /// <summary>サーバーの値が後から届いたときに当て直す（1秒おきに値の組を比べるだけ）。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_BossHealth
    {
        private static void Postfix(ZNetScene __instance)
        {
            try { BossHealthApply.OnUpdate(__instance); }
            catch (Exception e) { FirstN.Log("bosshp_upd", 3, $"[Everheim/ボスのHP] 当て直しに失敗した: {e.Message}"); }
        }
    }
}
