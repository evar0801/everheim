using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **全ボス共通の連携**（2026-11-11・企画 `docs/design/boss_frenzy.md`）。
    ///
    /// 作者の逐語:「HP50%以下を切ったら攻撃テンポが速くなるボスです。それも、一定の回数と、咆哮という目立ちやすい目印付きで。
    /// 咆哮をしたあと、わざ5回分後隙っていうか、次の技につながるまでの時間を0で技を回数文繰り出す仕組みを作りたい。」
    ///
    /// 仕組み（土台は `Combo.cs`。決まった順のセットの代わりに、毎回その場で技を選ぶ）:
    ///   HP が BelowHealth を切った／前の連携から Cooldown 秒 → 咆哮（ボスごとの既存の動き） → 技を Count 回
    ///   ・技は手番が来た時点で選ぶ: 除外（召喚・長いブレス・咆哮・連携の中だけの技）でなく、今の距離で撃てるもの。直前と同じ技は避ける
    ///   ・その技の**最後の当たりの合図**が済み、飛び道具を撃ち切ったら、残りの動き（後隙）を FastRecover 倍で流して次の技へ
    ///   ・最後の1回だけは後隙を LastRecover 倍（遅く流す＝長い隙）
    /// 🔴 モデルの咆哮は `dragon_taunt`（バニラの吠え）。天墜は同じ動きにボス出現の音を重ねているので、音で区別できる（音は足さない）。
    /// </summary>
    internal static class FrenzyConfig
    {
        public const string Section = "57_Combo";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Bosses;
        public static ConfigEntry<float> BelowHealth;
        public static ConfigEntry<float> Cooldown;
        public static ConfigEntry<int> Count;
        public static ConfigEntry<float> FastRecover;
        public static ConfigEntry<float> LastRecover;
        public static ConfigEntry<string> Roars;
        public static ConfigEntry<string> CountPer;
        public static ConfigEntry<string> Exclude;
        public static ConfigEntry<string> ChainClips;
        public static ConfigEntry<string> RoarSound;
        public static ConfigEntry<string> FastRecoverPer;
        public static ConfigEntry<string> GapPer;
        public static ConfigEntry<string> WindupPer;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "FrenzyEnabled", true,
                "🔴 全ボス共通の連携（2026-11-11）。HP が FrenzyBelowHealth を切ったら咆哮し、技を FrenzyCount 回、間を空けずに出す。" +
                "ここに書いたボスでは、前のボスごとの連携（Set1〜3・ヤグルス・大骨の連携）は使わない。");
            Bosses = config.Bind(Section, "FrenzyBosses", "gd_king,Bonemass,Dragon,GoblinKing,SeekerQueen,Fader,FrozenKing,FrozenKing_p3",
                "連携を使うボス（prefab 名のカンマ区切り）。エイクシュルは入れない（2026-11-10 作者「エイクシュルは放置」）。");
            BelowHealth = config.Bind(Section, "FrenzyBelowHealth", 0.5f,
                new ConfigDescription("体力がこの割合以下で連携が始まる（0.5 = 50%）。", new AcceptableValueRange<float>(0.05f, 1f)));
            Cooldown = config.Bind(Section, "FrenzyCooldown", 40f,
                new ConfigDescription("連携が終わってから次の連携までの秒。", new AcceptableValueRange<float>(5f, 600f)));
            Count = config.Bind(Section, "FrenzyCount", 5,
                new ConfigDescription("咆哮の後に出す技の回数。", new AcceptableValueRange<int>(1, 12)));
            // 2026-11-25 作者「推奨で直して」（長老の連撃を5回→3回。体力半分の後に呼び出しと連撃が重なって崩れるのを避ける）
            CountPer = config.Bind(Section, "FrenzyCountPer", "gd_king=3",
                "ボスごとの技の回数（prefab=回数 のカンマ区切り）。書いていないボスは FrenzyCount。");
            FastRecover = config.Bind(Section, "FrenzyFastRecover", 6f,
                new ConfigDescription("最後の当たりの後の動き（後隙）を流す速さの倍率。大きいほど次の技が早い。", new AcceptableValueRange<float>(1f, 20f)));
            LastRecover = config.Bind(Section, "FrenzyLastRecover", 2f,
                new ConfigDescription("最後の1回の後隙を何倍に伸ばすか（2 = 2倍＝動きを半分の速さで流す）。", new AcceptableValueRange<float>(1f, 5f)));
            // 2026-11-27 友人「長老さん連撃のモーションがきもすぎる」「瞬時に攻撃してくるからよけられない」「モーションキャンセルして攻撃してくる」（作者「以下のバグ修正をして」）
            //   長老だけ、後隙を速めない・技と技の間を空ける・2手目からの出だしをゆっくり流す（溜め）。ほかのボスは今のまま。
            FastRecoverPer = config.Bind(Section, "FrenzyFastRecoverPer", "gd_king=1",
                "ボスごとの FrenzyFastRecover（prefab=倍率 のカンマ区切り）。1 で後隙を速めない（動きを最後まで流す）。書いていないボスは FrenzyFastRecover。");
            GapPer = config.Bind(Section, "FrenzyGapPer", "gd_king=1",
                "ボスごとの、連携の技が終わってから次の技を始めるまでの秒（prefab=秒 のカンマ区切り）。書いていないボスは 0（間を空けない）。");
            WindupPer = config.Bind(Section, "FrenzyWindupPer", "gd_king=0.7",
                "ボスごとの、連携の2手目からの出だし（動き始めから最初の当たりまで）を流す速さ（prefab=倍率 のカンマ区切り・0.7＝出だしが約1.4倍の長さ）。書いていないボスは 1（そのまま）。");
            ServerConfig.Register("frzFastPer", () => FastRecoverPer.Value);
            ServerConfig.Register("frzGapPer", () => GapPer.Value);
            ServerConfig.Register("frzWindPer", () => WindupPer.Value);
            Roars = config.Bind(Section, "FrenzyRoars",
                "gd_king=gd_king_scream,Bonemass=Everheim_bonemass_roar,Dragon=dragon_taunt,GoblinKing=GoblinKing_Taunt," +
                "SeekerQueen=Everheim_SeekerQueen_Roar,Fader=Fader_Roar,FrozenKing=Everheim_FrozenKing_Roar,FrozenKing_p3=Everheim_FrozenKing_p3_Roar",
                "ボスごとの咆哮の技（prefab=アイテム名）。女王と氷の王は、眠っている咆哮の動き（taunt・attack_taunt）を鳴らす技を Everheim が作る。");
            Exclude = config.Bind(Section, "FrenzyExclude",
                // 召喚（長老の大量召喚と根・女王の呼び寄せ・氷の王の触手・大骨のバニラの投げ）／長いブレス／瞬間移動／二つ目の咆哮
                "Everheim_gd_king_rage,gd_king_rootspawn,Everheim_gd_king_highroot,SeekerQueen_Call,FrozenKing_tendrilspawn,bonemass_attack_throw," +
                "dragon_coldbreath,Fader_Flamebreath,GoblinKing_Beam,SeekerQueen_Teleport,Fader_Roar_Intense," +
                // EpicBossFights（coemt）が長老に足す技: coe_eld3＝弾を投げて生き物を呼ぶ（cfg の Elder Spawn）・coe_eldheal＝自分を回復
                "coe_eld3,coe_eldheal",
                "連携に入れない技（アイテム名のカンマ区切り）。咆哮の技と「連携の中だけ」の技は書かなくても入らない。" +
                "（2026-11-11 作者「召喚を連携に入れたくない」・企画 F5）");
            ChainClips = config.Bind(Section, "FrenzyChainClips", "Attack Slash Combo 1|Attack Slash Combo 2",
                "この動きの最後の当たりの後は、後隙を切らない（同じ技が次の動きへ続く＝女王の乱れ斬り）。動きの名前を | で区切る。");

            RoarSound = config.Bind(Section, "FrenzyRoarSound", "Dragon",
                "連携の咆哮に「ボスが出た音」（モデルの祭壇の音・天墜と同じ）を重ねるボス（prefab のカンマ区切り）。" +
                "（2026-11-11 作者「咆哮は音を付けて。分かりやすく知らせたいわけじゃない。象徴的なものとして…置きたいというだけ」）");
            ServerConfig.Register("frzSfx", () => RoarSound.Value);
            ServerConfig.Register("frzOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("frzWho", () => Bosses.Value);
            ServerConfig.Register("frzHp", () => BelowHealth.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("frzCd", () => Cooldown.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("frzN", () => Count.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("frzFast", () => FastRecover.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("frzLast", () => LastRecover.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("frzRoar", () => Roars.Value);
            ServerConfig.Register("frzNPer", () => CountPer.Value);
            ServerConfig.Register("frzEx", () => Exclude.Value);
        }

        public static bool On() => Enabled != null && ServerConfig.GetInt("frzOn", Enabled.Value ? 1 : 0) == 1;
        public static float Gate() => ServerConfig.GetFloat("frzHp", BelowHealth.Value);
        public static float Cd() => ServerConfig.GetFloat("frzCd", Cooldown.Value);
        public static int N() => Mathf.Clamp(ServerConfig.GetInt("frzN", Count.Value), 1, 12);
        public static int NFor(string prefab)
        {
            foreach (string pair in ServerConfig.GetString("frzNPer", CountPer != null ? CountPer.Value : "").Split(','))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0 && pair.Substring(0, eq).Trim() == prefab && int.TryParse(pair.Substring(eq + 1).Trim(), out int n)) return Mathf.Clamp(n, 1, 12);
            }
            return N();
        }
        public static float Fast() => Mathf.Max(1f, ServerConfig.GetFloat("frzFast", FastRecover.Value));
        public static float Last() => Mathf.Max(1f, ServerConfig.GetFloat("frzLast", LastRecover.Value));

        /// <summary>そのボスの後隙の倍率（FrenzyFastRecoverPer に無ければ FrenzyFastRecover）。</summary>
        public static float FastFor(string prefab)
        {
            float v;
            return FrenzyRule.TryPer(ServerConfig.GetString("frzFastPer", FastRecoverPer != null ? FastRecoverPer.Value : ""), prefab, out v) ? Mathf.Clamp(v, 1f, 20f) : Fast();
        }

        /// <summary>そのボスの、技と技の間の秒（無ければ 0）。</summary>
        public static float GapFor(string prefab)
        {
            float v;
            return FrenzyRule.TryPer(ServerConfig.GetString("frzGapPer", GapPer != null ? GapPer.Value : ""), prefab, out v) ? Mathf.Clamp(v, 0f, 5f) : 0f;
        }

        /// <summary>そのボスの、2手目からの出だしを流す速さ（無ければ 1）。</summary>
        public static float WindupFor(string prefab)
        {
            float v;
            return FrenzyRule.TryPer(ServerConfig.GetString("frzWindPer", WindupPer != null ? WindupPer.Value : ""), prefab, out v) ? Mathf.Clamp(v, 0.3f, 1f) : 1f;
        }
    }

    /// <summary>判断だけ（ゲームの物を触らない。tools/offline_check の値の試験から呼ぶ）。</summary>
    internal static class FrenzyRule
    {
        /// <summary>「prefab=値,prefab=値」から prefab の値を引く。</summary>
        public static bool TryPer(string raw, string prefab, out float value)
        {
            value = 0f;
            if (string.IsNullOrEmpty(raw) || string.IsNullOrEmpty(prefab)) return false;
            foreach (string pair in raw.Split(','))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0 && pair.Substring(0, eq).Trim() == prefab
                    && float.TryParse(pair.Substring(eq + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return true;
            }
            return false;
        }

        /// <summary>
        /// 連携の手が終わった直後に書く「前の攻撃からの秒」（Humanoid.m_timeSinceLastAttack）。
        /// 本体の MonsterAI.UpdateAI は「これが m_minAttackInterval 以上」で次の攻撃を始める（1.0 を逆コンパイルして読んだ）。
        /// gap が 0 なら今までどおり 100（待たせない）。gap があれば「あと gap 秒で m_minAttackInterval に届く」値にする（今の値より大きくはしない）。
        /// </summary>
        public static float SinceAttackAfterStep(float gap, float minAttackInterval, float current)
        {
            if (gap <= 0f) return 100f;
            return Mathf.Min(current, minAttackInterval - gap);
        }

        /// <summary>
        /// 出だしの溜め（Animator を遅く流す）を掛けるか。2手目から（咆哮は掛けない）・その手が動き始めた後・まだ最初の当たりの前・後隙に入っていない。
        /// </summary>
        public static bool WindupLive(float windup, int index, bool swung, bool inAttack, int hitStep, int recoverStep)
        {
            return windup < 0.999f && index >= 1 && swung && inAttack && hitStep != index && recoverStep != index;
        }

        /// <summary>
        /// 溜めを外すときの扱い。0＝まだ待つ（当たりの一瞬止めの最中＝速さがほぼ 0）／1＝溜める前の速さへ戻す（今の速さがこちらの書いた値）／
        /// 2＝見張りだけ捨てる（ほかの処理が速さを書き替えた）。
        /// </summary>
        public static int WindupRelease(float windSet, float speed)
        {
            if (speed < 0.01f) return 0;
            return Mathf.Abs(speed - windSet) < 0.001f ? 1 : 2;
        }

        /// <summary>間を空けた手の打ち切り時間（間の分だけ延ばす）。</summary>
        public static float StepTimeoutWithGap(float timeout, float gap)
        {
            return gap > 0f ? timeout + gap : timeout;
        }
    }

    internal static class Frenzy
    {
        public const string Tag = "[Everheim/frenzy] ";
        public const string Star = "*";
        private static readonly HashSet<string> _once = new HashSet<string>();   // 記録を1回だけ書く印

        public static readonly ComboProfile Profile = new ComboProfile
        {
            Name = "連携",
            Who = () => "",
            Gate = FrenzyConfig.Gate,
            Cooldown = FrenzyConfig.Cd,
            Sets = new Func<string>[0],
            Opener = () => "",
            OpenedZdo = null,
            StepsSkipInterval = true,
            StepTimeout = () => 4f,
            Frenzy = true,
        };

        public static bool Covers(string prefab)
        {
            if (!FrenzyConfig.On() || string.IsNullOrEmpty(prefab)) return false;
            foreach (string s in ServerConfig.GetString("frzWho", FrenzyConfig.Bosses.Value).Split(','))
                if (s.Trim() == prefab) return true;
            return false;
        }

        public static string RoarFor(string prefab)
        {
            foreach (string pair in ServerConfig.GetString("frzRoar", FrenzyConfig.Roars.Value).Split(','))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0 && pair.Substring(0, eq).Trim() == prefab) return pair.Substring(eq + 1).Trim();
            }
            return "";
        }

        /// <summary>咆哮 → 「*」×回数。「*」は手番が来たときに <see cref="Resolve"/> が技の名前に置き換える。</summary>
        public static string[] Steps(Humanoid hum)
        {
            string who = Utils.GetPrefabName(hum.gameObject);
            var list = new List<string>();
            string roar = RoarFor(who);
            if (roar.Length > 0 && BossFights.FindItem(hum, roar) != null) list.Add(roar);
            else FirstN.Log("frz_noroar_" + who, 2, Tag + $"{who}: 咆哮の技「{roar}」が無いので、咆哮なしで始める。");
            for (int i = 0; i < FrenzyConfig.NFor(who); i++) list.Add(Star);
            if (_once.Add("kit_" + who) && hum.m_defaultItems != null)
                foreach (GameObject g in hum.m_defaultItems)
                {
                    ItemDrop.ItemData.SharedData sh = g != null ? BossFights.SharedOf(g) : null;
                    if (sh == null || sh.m_attack == null) continue;
                    Attack at = sh.m_attack;
                    Plugin.Log.LogInfo(Tag + $"{who} の技: {g.name} anim={at.m_attackAnimation} type={at.m_attackType} proj={(at.m_attackProjectile != null ? at.m_attackProjectile.name : "-")} " +
                        $"射程(AI) {ServerConfig.Num(sh.m_aiAttackRangeMin)}〜{ServerConfig.Num(sh.m_aiAttackRange)} 間隔 {ServerConfig.Num(sh.m_aiAttackInterval)}");
                }
            return list.ToArray();
        }

        private static readonly Func<BaseAI, ItemDrop.ItemData, bool> _canUse =
            AccessTools.MethodDelegate<Func<BaseAI, ItemDrop.ItemData, bool>>(AccessTools.Method(typeof(BaseAI), "CanUseAttack"));

        /// <summary>今の手番が「*」なら、撃てる技を1つ選んで名前を書き込む。選べなければ false。</summary>
        public static bool Resolve(MonsterAI ai, Humanoid hum, ComboState st)
        {
            if (st.Steps == null || st.Index >= st.Steps.Length || st.Steps[st.Index] != Star) return true;
            string who = Utils.GetPrefabName(hum.gameObject);
            var ex = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string s in ServerConfig.GetString("frzEx", FrenzyConfig.Exclude.Value).Split(',')) if (s.Trim().Length > 0) ex.Add(s.Trim());
            string roar = RoarFor(who);
            if (roar.Length > 0) ex.Add(roar);
            string prev = st.Index > 0 ? st.Steps[st.Index - 1] : "";

            Character tgt = ai != null ? ai.GetTargetCreature() : null;
            float dist = 0f;
            if (tgt != null)
            {
                Vector3 d = tgt.transform.position - hum.transform.position;
                d.y = 0f;
                dist = Mathf.Max(0f, d.magnitude - tgt.GetRadius());
            }

            var inRange = new List<string>();
            var all = new List<string>();
            string longest = null; float longestRange = -1f;
            Inventory inv = hum.GetInventory();
            if (hum.m_defaultItems != null && inv != null)
                foreach (GameObject g in hum.m_defaultItems)
                {
                    if (g == null || ex.Contains(g.name) || g.name == prev) continue;
                    ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(g);
                    if (sh == null || sh.m_attack == null || string.IsNullOrEmpty(sh.m_attack.m_attackAnimation)) continue;
                    if (ComboOnlyGate.Names.Contains(sh.m_name)) continue;
                    // 🔴 動きの合図がこのボスのアニメーションに無い技は出せない（EpicBossFights が長老の技 coe_eld1〜3 をモデルにも持たせていて、
                    //    モデルには scream / stomp / punch が無いので、選ぶと技に入らず打ち切りまで固まった・2026-11-11 の録画）
                    if (!HasAnim(hum, sh.m_attack.m_attackAnimation)) { FirstN.Log("frz_noanim_" + who + g.name, 1, Tag + $"{who}: 「{g.name}」は動き {sh.m_attack.m_attackAnimation} がこのボスに無いので連携に入れない。"); continue; }
                    ItemDrop.ItemData data = null;
                    foreach (ItemDrop.ItemData it in inv.GetAllItems()) if (BossFights.SameItem(g, it)) { data = it; break; }
                    if (data == null) continue;
                    try { if (ai != null && _canUse != null && !_canUse(ai, data)) continue; } catch (Exception) { }
                    all.Add(g.name);
                    float max = sh.m_aiAttackRange, min = sh.m_aiAttackRangeMin;
                    if (tgt == null || (dist <= max && dist >= min)) inRange.Add(g.name);
                    if (max > longestRange) { longestRange = max; longest = g.name; }
                }

            string pick = inRange.Count > 0 ? inRange[UnityEngine.Random.Range(0, inRange.Count)] : longest;
            if (pick == null)
            {
                FirstN.Log("frz_none_" + who, 3, Tag + $"{hum.name}: {st.Index}手目に撃てる技が無い（候補 {all.Count}）。連携を終える。");
                return false;
            }
            st.Steps[st.Index] = pick;
            Plugin.Log.LogInfo(Tag + $"{hum.name}: {st.Index}/{st.Steps.Length - 1}手目に「{pick}」（距離 {ServerConfig.Num(dist)}m・届く技 {inRange.Count}/{all.Count}）");
            return true;
        }

        /// <summary>連携の咆哮が動き始めたときに呼ぶ。対象のボスなら「ボスが出た音」を全員に鳴らす（1回の連携で1度だけ）。</summary>
        public static void OnRoarStart(Humanoid hum, ComboState st)
        {
            if (st.RoarSfxDone || Time.time - st.RoarSfxAt < 5f) return;   // 連携の始まりが続けて2回来ても二重に鳴らさない
            st.RoarSfxDone = true;
            st.RoarSfxAt = Time.time;
            string who = Utils.GetPrefabName(hum.gameObject);
            foreach (string s in ServerConfig.GetString("frzSfx", FrenzyConfig.RoarSound.Value).Split(','))
                if (string.Equals(s.Trim(), who, StringComparison.OrdinalIgnoreCase))
                {
                    ModerMoves.PlayBossSpawnSound(hum.transform.position);
                    Plugin.Log.LogInfo(Tag + $"{hum.name}: 連携の咆哮に「ボスが出た音」を重ねた。");
                    return;
                }
        }

        private static readonly Dictionary<int, HashSet<string>> _params = new Dictionary<int, HashSet<string>>();

        /// <summary>ボスの Animator にその動きの合図（トリガー）があるか。連打の段（attack1・attack2 …）も同じ名前で始まるものとして数える。</summary>
        internal static bool HasAnim(Humanoid hum, string anim)
        {
            // 女王の乱れ斬り・返し斬りは偽のトリガー名を RPC_SetTrigger で横取りして CrossFade で鳴らす（[V-344]）。Animator の引数には無いが出せる
            if (anim.StartsWith(QueenMoves.TrigPrefix, StringComparison.Ordinal)) return true;
            Animator an = _anim(hum);
            if (an == null || an.runtimeAnimatorController == null) return true;   // 分からないときは外さない
            int key = an.runtimeAnimatorController.GetInstanceID();
            HashSet<string> set;
            if (!_params.TryGetValue(key, out set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                foreach (AnimatorControllerParameter p in an.parameters) set.Add(p.name);
                _params[key] = set;
            }
            if (set.Count == 0 || set.Contains(anim)) return true;
            foreach (string n in set) if (n.StartsWith(anim, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>
        /// 🔴 連携が進まなくなったら打ち切る（2026-11-11 の録画で、氷の王が技を選んだまま 40秒以上なにもしなかった。2回目以降は再現せず原因は未特定）。
        /// 手番が変わる・技に入る、のどちらも 15秒 起きなければ、連携を終えて間隔へ入れる。毎コマの更新から呼ぶ。
        /// </summary>
        public static void Watch(Humanoid hum, ComboState st)
        {
            if (st == null || st.Prof == null || !st.Prof.Frenzy) return;
            if (st.Steps == null) { st.WatchIdx = -1; return; }
            int sig = st.Index * 2 + (st.Swung ? 1 : 0);
            if (sig != st.WatchIdx) { st.WatchIdx = sig; st.WatchAt = Time.time; return; }
            if (Time.time - st.WatchAt < 15f) return;
            Plugin.Log.LogWarning(Tag + $"{hum.name}: {st.Index}手目「{(st.Index < st.Steps.Length ? st.Steps[st.Index] : "-")}」から 15秒 進まないので連携を打ち切る（攻撃中={(hum.InAttack() ? 1 : 0)}）。");
            Combo.EndCombo(hum, st);
            st.WatchIdx = -1;
        }

        // ---------------------------------------------------------------- 後隙を切る

        private static readonly AccessTools.FieldRef<Character, Animator> _anim = AccessTools.FieldRefAccess<Character, Animator>("m_animator");
        private static readonly AccessTools.FieldRef<Humanoid, Attack> _curAttack = AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");
        private static readonly AccessTools.FieldRef<Attack, int> _burstsFired = AccessTools.FieldRefAccess<Attack, int>("m_projectileBurstsFired");

        /// <summary>当たりの合図（OnAttackTrigger の後）。今の動きにこの後の当たりの合図が無ければ、後隙に入ったと印を付ける。</summary>
        public static void OnTrigger(Humanoid hum, ComboState st)
        {
            if (st == null || st.Prof == null || !st.Prof.Frenzy || st.Steps == null || st.Index < 1) return;
            if (st.Steps[st.Index] == Star) return;
            if (st.HitSeenStep != st.Index)
            {
                st.HitSeenStep = st.Index;   // 出だしの溜めはここまで（次のコマの Tick で速さを戻す）
                if (st.WindSet >= 0f)
                    Plugin.Log.LogInfo(Tag + $"{hum.name}: {st.Index}手目の出だし {ServerConfig.Num(Time.time - st.StepSwungAt)}s（溜め ×{ServerConfig.Num(FrenzyConfig.WindupFor(Utils.GetPrefabName(hum.gameObject)))}）");
            }
            Animator an = _anim(hum);
            if (an == null) return;
            AnimatorClipInfo[] ci = an.GetCurrentAnimatorClipInfo(0);
            if (ci.Length == 0 || ci[0].clip == null) return;
            AnimationClip clip = ci[0].clip;
            if (("|" + FrenzyConfig.ChainClips.Value + "|").Contains("|" + clip.name + "|")) return;
            float t = (an.GetCurrentAnimatorStateInfo(0).normalizedTime % 1f) * clip.length;
            if (_once.Add("ev_" + clip.name))
            {
                var evs = new List<string>();
                foreach (AnimationEvent e in clip.events) evs.Add(e.functionName + "@" + ServerConfig.Num(e.time));
                Plugin.Log.LogInfo(Tag + $"{hum.name}: 当たりの合図 動き={clip.name} 今={ServerConfig.Num(t)}/{ServerConfig.Num(clip.length)} 合図=[{string.Join(", ", evs.ToArray())}] 移り中={(an.IsInTransition(0) ? 1 : 0)}");
            }
            foreach (AnimationEvent e in clip.events)
                if ((e.functionName == "OnAttackTrigger" || e.functionName == "Hit") && e.time > t + 0.02f) return;   // Everheim の動きは Hit   // まだ当たりの合図が残っている
            st.RecoverFrom = Time.time;
            st.RecoverStep = st.Index;
        }

        /// <summary>CharacterAnimEvent.CustomFixedUpdate の後（ほかの技の速さの処理の後）。後隙の間だけ速さを掛ける。</summary>
        public static void Tick(Humanoid hum, ComboState st)
        {
            if (st == null) return;
            Windup(hum, st);
            if (st.RecoverStep < 0) return;
            Animator an = _anim(hum);
            if (an == null) return;
            bool live = st.Steps != null && st.Index == st.RecoverStep && hum.InAttack();
            if (!live)
            {
                if (st.SpeedSet >= 0f && an.speed >= 0.01f) an.speed = st.SpeedBase;
                if (st.Steps == null || st.Index != st.RecoverStep)
                    Plugin.Log.LogInfo(Tag + $"{hum.name}: {st.RecoverStep}手目の後隙 {ServerConfig.Num(Time.time - st.RecoverFrom)}s");
                st.RecoverStep = -1; st.SpeedSet = -1f;
                return;
            }
            Attack a = _curAttack(hum);
            if (a != null && a.m_projectileBursts > 1 && _burstsFired(a) < a.m_projectileBursts) return;   // 飛び道具を撃ち切るまで待つ
            if (an.speed < 0.01f) return;   // 当たりの一瞬止め
            bool last = st.RecoverStep >= st.Steps.Length - 1;
            float factor = last ? 1f / FrenzyConfig.Last() : FrenzyConfig.FastFor(Utils.GetPrefabName(hum.gameObject));
            float cur = an.speed;
            if (st.SpeedSet < 0f || Mathf.Abs(cur - st.SpeedSet) > 0.001f) st.SpeedBase = cur;
            float want = st.SpeedBase * factor;
            if (st.SpeedSet < 0f)
                Plugin.Log.LogInfo(Tag + $"{hum.name}: {st.RecoverStep}手目の後隙に入った（合図から {ServerConfig.Num(Time.time - st.RecoverFrom)}s・速さ ×{ServerConfig.Num(factor)}）");
            an.speed = want;
            st.SpeedSet = want;
        }

        /// <summary>
        /// 出だしの溜め（2026-11-27・長老）: 2手目からの技は、動き始めから最初の当たりの合図まで Animator を FrenzyWindupPer 倍で流す。
        /// 当たりの合図（OnTrigger）が来たら、次のコマで元の速さへ戻す。後隙の処理（下）と同じく、ほかの処理が速さを書いたらそれを元として読み直す。
        /// </summary>
        private static void Windup(Humanoid hum, ComboState st)
        {
            if (st.WindSet < 0f && (st.Steps == null || st.Index < 1 || !st.Swung)) return;   // 毎コマ文字列を読まない
            Animator an = _anim(hum);
            if (an == null) return;
            float wf = st.Prof != null && st.Prof.Frenzy ? FrenzyConfig.WindupFor(Utils.GetPrefabName(hum.gameObject)) : 1f;
            bool live = st.Steps != null && st.Index < st.Steps.Length && st.Steps[st.Index] != Star
                && FrenzyRule.WindupLive(wf, st.Index, st.Swung, hum.InAttack(), st.HitSeenStep, st.RecoverStep);
            if (!live)
            {
                if (st.WindSet >= 0f)
                {
                    // 🔴 当たりの一瞬止め（CharacterAnimEvent.FreezeFrame）は止める前の速さ＝溜めの速さを覚えて、明けたらそれへ戻す（1.0 を逆コンパイルして読んだ）。
                    //    止めの間に見張りを捨てると、明けた後の残りが溜めの速さのまま流れる（出す前の反証 7-a）。明けるまで待ってから戻す。
                    int act = FrenzyRule.WindupRelease(st.WindSet, an.speed);
                    if (act == 0) return;
                    if (act == 1) an.speed = st.WindBase;
                    st.WindSet = -1f;
                }
                return;
            }
            if (an.speed < 0.01f) return;   // 当たりの一瞬止め
            float cur = an.speed;
            if (st.WindSet < 0f || Mathf.Abs(cur - st.WindSet) > 0.001f) st.WindBase = cur;
            float want = st.WindBase * wf;
            an.speed = want;
            st.WindSet = want;
        }

        // ---------------------------------------------------------------- 咆哮の技を作る（女王・氷の王）

        public static void Build(ZNetScene scene)
        {
            var made = new List<string>();
            made.Add(MakeRoar(scene, "SeekerQueen", "SeekerQueen_Bite", "Everheim_SeekerQueen_Roar", "taunt"));
            made.Add(MakeRoar(scene, "FrozenKing", "FrozenKing_ChainWhirl", "Everheim_FrozenKing_Roar", "attack_taunt"));
            made.Add(MakeRoar(scene, "FrozenKing_p3", "FrozenKing_DoubleSweep", "Everheim_FrozenKing_p3_Roar", "attack_taunt"));
            Plugin.Log.LogInfo(Tag + "咆哮の技: " + string.Join(" / ", made.ToArray()));
        }

        private static string MakeRoar(ZNetScene scene, string prefab, string baseName, string name, string anim)
        {
            GameObject go = scene.GetPrefab(prefab);
            Humanoid hum = go != null ? go.GetComponent<Humanoid>() : null;
            if (hum == null) return name + "（🔴 " + prefab + " が無い）";
            if (BossFights.FindItem(hum, name) != null) return name + "（作成済み）";
            GameObject src = BossFights.FindItem(hum, baseName);
            if (src == null) return name + "（🔴 土台 " + baseName + " が無い）";
            GameObject item = BossFights.Clone(src, name);
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(item);
            Attack atk = BossFights.AttackOf(item);
            if (sh == null || atk == null) return name + "（🔴 複製に Attack が無い）";
            sh.m_name = "$everheim_frenzy_roar";
            atk.m_attackAnimation = anim;
            atk.m_attackRandomAnimations = 0;
            atk.m_attackChainLevels = 0;
            atk.m_attackType = Attack.AttackType.None;
            atk.m_attackProjectile = null;
            atk.m_attackRange = 0f;
            sh.m_damages = new HitData.DamageTypes();
            // 連携の外では選ばれない（体力0%以下でだけ＝実際には無い）。連携の中は Combo が直接持たせて始める
            sh.m_aiAttackRange = 100f;
            sh.m_aiAttackRangeMin = 0f;
            sh.m_aiAttackMaxAngle = 180f;
            sh.m_aiAttackInterval = 9999f;
            sh.m_aiPrioritized = false;
            sh.m_aiMaxHealthPercentage = 0f;
            sh.m_aiMinHealthPercentage = 0f;
            BossFights.RegisterInObjectDB(item);
            BossFights.Append(hum, item);
            return name + "（" + anim + "）";
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_Frenzy
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ZNetScene __instance)
        {
            try { Frenzy.Build(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(Frenzy.Tag + "咆哮の技を作れなかった: " + e); }
        }
    }

    /// <summary>🔴 ボス本体の毎コマの更新で回す（CharacterAnimEvent の更新は専用サーバーで回らない見込み・2026-11-11 の検査で後隙の処理が一度も走らなかった）。</summary>
    [HarmonyPatch(typeof(Character), nameof(Character.CustomFixedUpdate))]
    public static class Character_CustomFixedUpdate_Frenzy
    {
        private static readonly AccessTools.FieldRef<Character, ZNetView> _nview = AccessTools.FieldRefAccess<Character, ZNetView>("m_nview");

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Character __instance)
        {
            try
            {
                Humanoid h = __instance as Humanoid;
                if (h == null) return;
                ComboState st = Combo.StateOf(h);
                if (st == null) return;
                ZNetView nv = _nview(__instance);
                if (nv != null && nv.IsValid() && !nv.IsOwner()) { Combo.Forget(h); return; }   // 持ち主でない端末では回さない（出す前の反証 7-b）
                Frenzy.Watch(h, st); Frenzy.Tick(h, st);
            }
            catch (Exception e) { FirstN.Log("frz_tick", 3, Frenzy.Tag + "後隙の処理で落ちた: " + e.Message); }
        }
    }
}
