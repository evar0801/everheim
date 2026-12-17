using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **連携攻撃**（[V-093]）。体力が一定以下になったら、**決まった順序で技をつなげる**。
    ///
    /// 作者の逐語:「30%以下から連携攻撃を使わせたい。連携攻撃とは、everheim から取り入れたい
    /// 攻撃モーションを複数つなげてプレイヤーを殺す攻撃性の高いモーションセットアップシステムです。」
    ///
    /// ## なぜ Harmony が要るのか
    ///
    /// バニラの AI に「順番」という概念が無い。`MonsterAI::SelectBestAttack` は
    /// `Humanoid::EquipBestWeapon` を1秒ごとに呼び、候補から `Random.Range` で1つ選ぶだけ（[V-092]）。
    /// ⇒ **選択結果を横取りしないと連携は作れない。**
    ///
    /// ## 仕組み
    ///
    /// ```
    /// 体力が閾値以下 かつ クールダウン明け
    ///   ↓
    /// セットを1つランダムに選ぶ（第一/第二/第三）
    ///   ↓
    /// SelectBestAttack の Postfix で、セットの技を**順番に**返す
    ///   ↓  各技は Character::InAttack() が false に戻ったら「終わった」とみなす
    /// 最後まで撃ったらクールダウンへ
    /// ```
    ///
    /// 🔴 **1手目は必ず咆哮**（作者の指示①）。
    /// 「目を光らせる」ような専用の演出は作らず、**既にある咆哮を合図として使い回す**。
    /// プレイヤーは咆哮を見たら「連携が来る」と分かる ＝ **読み合いが生まれる**。
    ///
    /// 🔴 これは `56_Unpredictable`（順番を読めなくする）と**正反対の仕掛け**だが矛盾しない。
    ///    通常時はランダムで読めず、**終盤だけ「読める代わりに濃い」**という緩急になる。
    /// </summary>
    internal static class ComboConfig
    {
        public const string Section = "57_Combo";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Creature;
        public static ConfigEntry<float> BelowHealth;
        public static ConfigEntry<float> Cooldown;
        public static ConfigEntry<float> StepTimeout;
        public static ConfigEntry<string> Set1;
        public static ConfigEntry<string> Set2;
        public static ConfigEntry<string> Set3;
        public static ConfigEntry<string> AdvanceOnHit;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "🔴 連携攻撃。体力が一定以下になったら、決まった順序で技をつなげる。");

            Creature = config.Bind(
                Section, "Creature", "gd_king",
                "連携攻撃を使う生き物。");

            BelowHealth = config.Bind(
                Section, "BelowHealth", 0.3f,
                new ConfigDescription(
                    "体力がこの割合以下で解禁（0.3 = 30%）。",
                    new AcceptableValueRange<float>(0.05f, 1f)));

            Cooldown = config.Bind(
                Section, "Cooldown", 20f,
                new ConfigDescription(
                    "連携が終わってから次の連携までの間隔（秒）。",
                    new AcceptableValueRange<float>(3f, 180f)));

            StepTimeout = config.Bind(
                Section, "StepTimeout", 3f,
                new ConfigDescription(
                    "1手あたりの打ち切り時間（秒）。これを超えたら次へ進む。\n" +
                    "🔴 これが無いと、射程外などで技が出せないときに連携が固まる。",
                    new AcceptableValueRange<float>(2f, 30f)));

            // 🔴 名前は **アイテム名**（`49_BossProbe` の一覧に出るもの）。トリガー名ではない。
            // 🔴 2026-11-10 作者「なんかもっさりしていて有り体言えばめちゃ弱いモーションになってる。…いったん連携攻撃は外して考えよう。」
            //    連携は消さずに、セットを空にして出ないようにした（cfg に前のセットが残っていれば空にする。戻すときは下の「前の値」を書き戻す）。
            //    前の値: Set1 = gd_king_scream,gd_king_stomp,Everheim_elder_airgrab / Set2 = gd_king_scream,Everheim_gd_king_punch,Everheim_elder_smash /
            //            Set3 = gd_king_scream,gd_king_shoot,Everheim_gd_king_highroot
            Set1 = config.Bind(
                Section, "Set1", "",
                "第一セット: 咆哮 → 踏みつけ → 空中用の掴み。\n" +
                "🔴 踏みつけで浮かせて（58_Launch）、浮いているところを掴む。\n" +
                "空中用の掴みは `attack.comboOnly` なので連携の外では出ない。地上用の掴みは単独の技として残る。");
            // 🔴 以前の既定は地上用の掴み（`Everheim_elder_grab`）だった。既定のまま残っている cfg だけ移す（[V-284]）。
            //    2026-11-10 に連携を外したので、前の既定（地上用・空中用の掴み）のまま残っている cfg は空にする。
            if (Set1.Value == "gd_king_scream,gd_king_stomp,Everheim_elder_grab" || Set1.Value == "gd_king_scream,gd_king_stomp,Everheim_elder_airgrab")
                Set1.Value = "";

            Set2 = config.Bind(
                Section, "Set2", "",
                "第二セット: 咆哮 → 薙ぎ払い → 叩きつけ。");

            Set3 = config.Bind(
                Section, "Set3", "",
                "第三セット: 咆哮 → 根の射撃 → **追い上げの根**。\n" +
                "🔴 **エリアデナイアル**（範囲拒否）。ダメージより「そこに居られなくする」のが狙い。\n" +
                "🔴 3手目は `60_HighGround` が作る版を使う。バニラの `gd_king_rootspawn` は\n" +
                "経路判定を通るので、狙った相手ではなく**歩いて行ける適当な場所**に出てしまう。");
            if (Set2.Value == "gd_king_scream,Everheim_gd_king_punch,Everheim_elder_smash") Set2.Value = "";
            if (Set3.Value == "gd_king_scream,gd_king_shoot,Everheim_gd_king_highroot") Set3.Value = "";

            ServerConfig.Register("comboOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("comboHp", () => BelowHealth.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ServerConfig.Register("comboCd", () => Cooldown.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ServerConfig.Register("comboTo", () => StepTimeout.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ServerConfig.Register("comboWho", () => Creature.Value);
            ServerConfig.Register("comboS1", () => Set1.Value);
            ServerConfig.Register("comboS2", () => Set2.Value);
            ServerConfig.Register("comboS3", () => Set3.Value);

            AdvanceOnHit = config.Bind(
                Section, "AdvanceOnHit", "gd_king_stomp",
                "当たる合図が済んだら、振り終わりを待たずに次の手へ進む手（アイテム名のカンマ区切り）。\n" +
                "🔴 踏みつけで浮いている間に掴みを届かせるため。空にすると、どの手も振り終わってから次へ進む。\n" +
                "`67_AttackState` が無効のときは働かない。");
            ServerConfig.Register("comboHit", () => AdvanceOnHit.Value);
        }
    }

    /// <summary>1つの連携セットの定義。🔴 `No` は**設定した第N**（詰めた配列の添字ではない）。</summary>
    internal class ComboSet
    {
        public int No;
        public string Name;
        public string Raw;
    }

    /// <summary>1体ぶんの連携の進み具合。</summary>
    internal class ComboState
    {
        public string[] Steps;      // 残りの手（アイテム名）
        public int Index;           // いま何手目か
        public float StepStarted;   // その手を始めた時刻
        public bool Swung;          // その手で実際に攻撃モーションへ入ったか
        public float NextAllowed;   // 次の連携が撃てる時刻
        public string SetName;
        public int SetNo;           // 🔴 1〜6（大骨は6本・長老は3本）。`61_Threat` が「第三セットか」を見るのに使う
        public float HitAt;         // 当たった直後に次の手へ進めた時刻（`AdvanceOnHit`）
        public int HitStep = -1;    // そのとき進めた先の手（この手だけ、届く距離の判定で高さを数えない）
        public ComboProfile Prof;   // どのボスの設定で動いているか
        public bool Opened;         // 段階の合図（`ComboProfile.Opener`）を吐き終えたか（ZDO が無いときの控え）
        // ---- 全ボス共通の連携（Frenzy.cs）: 後隙を切る ----
        public int RecoverStep = -1;   // 後隙に入った手（-1 = 入っていない）
        public float RecoverFrom;      // 後隙に入った時刻
        public float SpeedBase;        // 速さを掛ける前の Animator.speed
        public float SpeedSet = -1f;   // こちらが最後に書いた Animator.speed（-1 = 書いていない）
        public float StepSwungAt;      // その手が動き始めた時刻（記録用）
        public float RoarSfxAt = -100f;
        public bool RoarSfxDone;       // この連携で咆哮の音を鳴らしたか（Frenzy.OnRoarStart）
        public int WatchIdx = -1;      // 連携が進んでいるかの見張り（Frenzy.Watch）
        public float WatchAt;
        // ---- 出だしの溜め（Frenzy.Windup・2026-11-27）----
        public int HitSeenStep = -1;   // 最初の当たりの合図が来た手（それまでが出だし）
        public float WindBase;         // 溜めを掛ける前の Animator.speed
        public float WindSet = -1f;    // こちらが最後に書いた Animator.speed（-1 = 書いていない）
    }

    /// <summary>
    /// 1体のボスぶんの連携の設定。長老は `57_Combo`、ヤグルスは `97_Yagluth`（[V-291]）。
    /// 🔴 値は毎回 `ServerConfig` から引く（サーバーの値が後から届くので、作った時点で固めない）。
    /// </summary>
    internal class ComboProfile
    {
        public string Name;                 // ログ用
        public Func<string> Who;            // 生き物の prefab 名
        public Func<float> Gate;            // 体力がこの割合以下で解禁
        public Func<float> Cooldown;        // 連携の間隔（秒）
        public Func<string>[] Sets;         // 第一〜第六セット（アイテム名のカンマ区切り）
        public Func<string> Opener;         // 体力が Gate を初めて切ったときに1回だけ必ず撃つ手（空なら無し）
        public string OpenedZdo;            // 合図を吐き終えたことを ZDO に残す鍵
        public bool StepsSkipInterval;      // 連携の手は技ごとの間隔（m_aiAttackInterval）を待たない（大骨だけ。長老は待つ）
        public Func<float> StepTimeout;     // 1手の打ち切り時間（秒）。null なら `57_Combo.StepTimeout`（長老・ヤグルス）
        public bool Frenzy;                 // 全ボス共通の連携（Frenzy.cs）。セットの代わりに「咆哮 → その場で選ぶ技×回数」
    }

    internal static class Combo
    {
        // 🔴 個体ごとに持つ。prefab ではなく**実体**に紐づけるので、複数体いても混ざらない。
        private static readonly Dictionary<Character, ComboState> _states =
            new Dictionary<Character, ComboState>();

        private static bool On =>
            ComboConfig.Enabled != null &&
            ServerConfig.GetInt("comboOn", ComboConfig.Enabled.Value ? 1 : 0) == 1;

        /// <summary>長老（`57_Combo`）。</summary>
        private static readonly ComboProfile Elder = new ComboProfile
        {
            Name = "長老",
            Who = () => ServerConfig.GetString("comboWho", ComboConfig.Creature.Value),
            Gate = () => ServerConfig.GetFloat("comboHp", ComboConfig.BelowHealth.Value),
            Cooldown = () => ServerConfig.GetFloat("comboCd", ComboConfig.Cooldown.Value),
            Sets = new Func<string>[]
            {
                () => ServerConfig.GetString("comboS1", ComboConfig.Set1.Value),
                () => ServerConfig.GetString("comboS2", ComboConfig.Set2.Value),
                () => ServerConfig.GetString("comboS3", ComboConfig.Set3.Value),
            },
            Opener = () => "",
            OpenedZdo = null,
        };

        /// <summary>そのボスの設定。連携を持たない生き物なら null。</summary>
        public static ComboProfile ProfileFor(Humanoid hum)
        {
            if (hum == null) return null;
            string who = hum.name.Replace("(Clone)", "");
            if (Frenzy.Covers(who)) return Frenzy.Profile;   // 🔴 全ボス共通の連携（2026-11-11）。ボスごとの連携より先
            if (who == Elder.Who()) return Elder;
            if (YagluthConfig.On() && who == YagluthRoar.Prefab) return YagluthRoar.Profile;
            if (BonemassConfig.On() && who == BonemassFight.Prefab) return BonemassFight.Profile;   // 段階の合図（咆哮）だけ（Bonemass.cs）
            if (VrykolathasConfig.On() && who == VrykolathasFight.Prefab) return VrykolathasFight.Profile;   // 沼のミニボス（SwampVrykolathas.cs・132_Vrykolathas）
            return null;
        }

        /// <summary>`SelectBestAttack` の Postfix から呼ぶ。返り値を横取りする。</summary>
        public static ItemDrop.ItemData Pick(MonsterAI ai, Humanoid hum, ItemDrop.ItemData chosen)
        {
            if (!On || ai == null || hum == null) return chosen;

            Character c = hum;
            ComboProfile prof = ProfileFor(hum);
            if (prof == null) return chosen;

            ComboState st;
            if (!_states.TryGetValue(c, out st))
            {
                st = new ComboState();
                _states[c] = st;
                Prune();
            }
            st.Prof = prof;

            // ---- 連携中か ----
            if (st.Steps != null)
            {
                ItemDrop.ItemData next = Advance(ai, hum, st);
                if (next != null) return next;
                // 終わった → 通常へ戻す
            }

            // ---- 段階の合図（体力が初めて閾値を切ったら1回だけ必ず撃つ）----
            if (NeedsOpener(c, st, prof))
            {
                StartOpener(hum, st, prof);
                ItemDrop.ItemData op = Equip(hum, st.Steps[0]);
                return op ?? chosen;
            }

            // ---- 始めるか ----
            if (!ShouldStart(c, st, prof)) return chosen;

            StartCombo(hum, st, prof);
            if (st.Steps == null) return chosen;
            if (prof.Frenzy && !Frenzy.Resolve(ai, hum, st)) { EndCombo(hum, st); return chosen; }

            ItemDrop.ItemData first = Ready(st, Equip(hum, st.Steps[0]));
            if (first != null && prof.Frenzy && st.Index == 0 && !hum.InAttack())
                hum.StartAttack(ai.GetTargetCreature(), false);   // 咆哮は距離・向きを問わずすぐ始める
            return first ?? chosen;
        }

        /// <summary>
        /// 🔴 リモコン（`59_Remote`）から連携を強制発動する。体力ゲートとクールダウンを無視する。
        /// `set` が 1〜3 ならそのセット、0 ならランダム。
        /// </summary>
        public static string ForceStart(Humanoid hum, int set)
        {
            if (hum == null) return "対象が居ない。";

            ComboState st;
            if (!_states.TryGetValue(hum, out st)) { st = new ComboState(); _states[hum] = st; }

            ComboProfile prof = ProfileFor(hum) ?? Elder;
            st.Prof = prof;
            st.NextAllowed = 0f;
            StartCombo(hum, st, prof, set);
            if (st.Steps == null) return $"セットが空。config の{prof.Name}の連携の節を見る。";
            if (prof.Frenzy && !Frenzy.Resolve(hum.GetBaseAI() as MonsterAI, hum, st)) { EndCombo(hum, st); return "撃てる技が無い。"; }

            Equip(hum, st.Steps[0]);
            return $"{st.SetName}セットを強制発動（{string.Join(" → ", st.Steps)}）。";
        }

        /// <summary>🔴 ZDO に載せるクールダウンの鍵。所有権が移っても引き継がれる。</summary>
        private const string ZdoKey = "everheim_combo_until";

        private static bool ShouldStart(Character c, ComboState st, ComboProfile prof)
        {
            if (Time.time < st.NextAllowed) return false;

            // 🔴 **攻撃モーションの最中に始めない**（敵対レビューの指摘）。
            //    `Humanoid::EquipItem` は `InAttack()` なら false を返して何もしないので、
            //    1手目を装備できないまま連携が始まり、その手が飛ぶ。
            Humanoid h = c as Humanoid;
            if (h != null && h.InAttack()) return false;

            // 🔴 **連携の状態は「所有者のクライアントのローカル変数」**（敵対レビューの指摘）。
            //    ZDO の所有権は戦闘中に普通に移る（`ZDOMan::ReleaseNearbyZDOS` がプレイヤーの位置で打ち直す）。
            //    移った先のクライアントは `_states` が空なので、**クールダウンを無視して即撃ち直す**。
            //    ⇒ せめてクールダウンだけは ZDO に載せて引き継ぐ。
            //    （連携の「途中まで」は引き継げない。移った瞬間に中断されて、次の機会まで待つ形になる）
            ZDO zdo = ZdoOf(c);
            if (zdo != null)
            {
                float until = zdo.GetFloat(ZdoKey, 0f);
                if (until > 0f && ZNet.instance != null
                    && ZNet.instance.GetTimeSeconds() < until) return false;
            }

            return BelowGate(c, prof);
        }

        private static bool BelowGate(Character c, ComboProfile prof)
        {
            float max = c.GetMaxHealth();
            if (max <= 0f) return false;
            return (c.GetHealth() / max) <= prof.Gate();
        }

        /// <summary>
        /// 段階の合図をまだ吐いていないか（[V-291] ヤグルスの咆哮＝第2段階の合図）。
        /// 🔴 吐いたかどうかは ZDO に残す（所有権が移っても、入り直しても2回目を吐かない）。
        /// </summary>
        private static bool NeedsOpener(Character c, ComboState st, ComboProfile prof)
        {
            if (prof.Opener == null || string.IsNullOrEmpty(prof.OpenedZdo)) return false;
            string op = prof.Opener();
            if (string.IsNullOrEmpty(op) || op.Trim().Length == 0) return false;
            if (st.Opened) return false;
            if (Time.time < st.NextAllowed) return false;
            Humanoid h = c as Humanoid;
            if (h != null && h.InAttack()) return false;
            ZDO zdo = ZdoOf(c);
            if (zdo != null && zdo.GetBool(prof.OpenedZdo, false)) { st.Opened = true; return false; }
            return BelowGate(c, prof);
        }

        private static void StartOpener(Humanoid hum, ComboState st, ComboProfile prof)
        {
            st.Steps = new[] { prof.Opener().Trim() };
            st.Index = 0;
            st.StepStarted = Time.time;
            st.Swung = false;
            st.SetName = "段階の合図";
            st.SetNo = 0;
            Plugin.Log.LogInfo(
                $"[Everheim/combo] {hum.name}: 体力 {ServerConfig.Num(hum.GetHealth() / Mathf.Max(1f, hum.GetMaxHealth()) * 100f)}% で" +
                $"閾値 {ServerConfig.Num(prof.Gate() * 100f)}% を切った。段階の合図「{st.Steps[0]}」を撃たせる。");
        }

        /// <summary>合図の手がモーションに入ったら、吐き終えたと記録する。</summary>
        private static void MarkOpened(Humanoid hum, ComboState st)
        {
            if (st.Opened || st.Prof == null || string.IsNullOrEmpty(st.Prof.OpenedZdo)) return;
            st.Opened = true;
            ZDO zdo = ZdoOf(hum);
            if (zdo != null)
            {
                try { zdo.Set(st.Prof.OpenedZdo, true); }
                catch { /* 所有者でなければ書けない。ローカルの印だけで我慢する */ }
            }
            Plugin.Log.LogInfo($"[Everheim/combo] {hum.name}: 段階の合図「{st.Steps[st.Index]}」を吐いた（以後は連携の中だけ）。");
        }

        private static void StartCombo(Humanoid hum, ComboState st, ComboProfile prof, int forced = 0)
        {
            if (prof.Frenzy)
            {
                st.Steps = Frenzy.Steps(hum);
                st.Index = 0;
                st.StepStarted = Time.time;
                st.Swung = false;
                st.SetName = "連携";
                st.SetNo = 9;
                st.RoarSfxDone = false;
                st.RecoverStep = -1;
                Plugin.Log.LogInfo(Frenzy.Tag + $"{hum.name}: 連携を始めた（{string.Join(" → ", st.Steps)}）。" +
                    $"体力 {ServerConfig.Num(hum.GetHealth() / Mathf.Max(1f, hum.GetMaxHealth()) * 100f)}%");
                return;
            }
            var sets = new List<ComboSet>();
            // 🔴 大骨は6本持つ（2026-10-22 作者の選択式の答え）。長老は3本のままなので、4本目以降は読まれない
            string[] names = { "第一", "第二", "第三", "第四", "第五", "第六" };
            for (int i = 0; i < prof.Sets.Length && i < names.Length; i++)
                Add(sets, i + 1, names[i], prof.Sets[i]());
            if (sets.Count == 0)
            {
                var raws = new List<string>();
                foreach (Func<string> f in prof.Sets) raws.Add(f() ?? "null");
                FirstN.Log("combo_empty_" + prof.Name, 3, $"[Everheim/combo] {hum.name}: {prof.Name}の連携のセットが空（{prof.Sets.Length} 本の欄・中身 [{string.Join(" | ", raws.ToArray())}]）。");
                st.Steps = null; return;
            }

            // 🔴 forced は**設定した第N**で探す（詰めた配列の添字ではない）。
            int idx = -1;
            if (forced >= 1)
                for (int i = 0; i < sets.Count; i++) if (sets[i].No == forced) { idx = i; break; }
            if (idx < 0) idx = UnityEngine.Random.Range(0, sets.Count);

            ComboSet pick = sets[idx];
            string[] steps = Split(pick.Raw);
            if (steps.Length == 0) { st.Steps = null; return; }

            st.Steps = steps;
            st.Index = 0;
            st.StepStarted = Time.time;
            st.Swung = false;
            st.SetName = pick.Name;
            st.SetNo = pick.No;

            Plugin.Log.LogInfo(
                $"[Everheim/combo] {hum.name}: {pick.Name}セットを開始（{string.Join(" → ", steps)}）。" +
                $"体力 {ServerConfig.Num(hum.GetHealth() / Mathf.Max(1f, hum.GetMaxHealth()) * 100f)}%");
        }

        /// <summary>いまの手が終わっていれば次へ進める。連携が終わったら null を返す。</summary>
        private static ItemDrop.ItemData Advance(MonsterAI ai, Humanoid hum, ComboState st)
        {
            float timeout = st.Prof != null && st.Prof.StepTimeout != null
                ? st.Prof.StepTimeout()
                : ServerConfig.GetFloat("comboTo", ComboConfig.StepTimeout.Value);
            // 2026-11-27 間（FrenzyGapPer）を空けた手は、その分だけ打ち切りを延ばす（近づく時間を前と同じに残す・出す前の反証 7-c）
            if (st.Prof != null && st.Prof.Frenzy && st.Index >= 1)
                timeout = FrenzyRule.StepTimeoutWithGap(timeout, FrenzyConfig.GapFor(Utils.GetPrefabName(hum.gameObject)));
            bool inAttack = hum.InAttack();

            // 🔴 **別の技の最中は、この手をまだ持てない**（AI が自分で始めた技・強制発動の直前の技）。
            //    `Humanoid::EquipItem` は攻撃中は何もしないので、下の `Equip` が null を返し、
            //    「技が存在しない」と同じ扱いでこの手が飛ぶ。飛ばさずに、その技が終わるのを待つ。
            if (inAttack && !Holding(hum, st.Steps[st.Index]))
            {
                st.StepStarted = Time.time;
                return hum.GetCurrentWeapon();
            }

            // 攻撃モーションへ入ったことを覚えておく。
            // 🔴 入る前に `InAttack()==false` を見て「終わった」と誤判定しないため。
            if (inAttack)
            {
                if (st.SetNo == 0 && !st.Swung) MarkOpened(hum, st);
                if (!st.Swung && st.Prof != null && st.Prof.Frenzy)
                {
                    st.StepSwungAt = Time.time;
                    Plugin.Log.LogInfo(Frenzy.Tag + $"{hum.name}: {st.Index}手目「{st.Steps[st.Index]}」が動き始めた（手番から {ServerConfig.Num(Time.time - st.StepStarted)}s）");
                    if (st.Index == 0) Frenzy.OnRoarStart(hum, st);
                    if (st.Index == 0 && hum.name.StartsWith(YagluthRoar.Prefab, StringComparison.Ordinal))
                    {
                        ZDO yz = ZdoOf(hum);   // ヤグルスの咆哮は、一度吠えたら連携の外でも単発の技として出る（YagluthRoar の門）
                        if (yz != null) { try { yz.Set(YagluthRoar.Profile.OpenedZdo, true); } catch { } }
                    }
                }
                st.Swung = true;
            }

            // 🔴 攻撃モーションの**最中**は打ち切らない。
            //    途中で武器を差し替えると、アニメーションイベントが参照する武器とずれる（敵対レビューの指摘）。
            bool done = (st.Swung && !inAttack)
                     || (!inAttack && (Time.time - st.StepStarted) > timeout);
            if (!done)
            {
                // まだこの手の途中。同じ武器を返し続ける。
                ItemDrop.ItemData hold = Equip(hum, st.Steps[st.Index]);
                if (hold != null) { Ready(st, hold); StartOverHeight(ai, hum, st, hold); return hold; }
                // 🔴 **装備できなかった**（`.motion` の置き忘れなどで技が存在しない）。
                //    ここで null を返すと呼び出し側が「連携が終わった」と誤解し、
                //    クールダウンを掛けないまま先頭から撃ち直す＝**咆哮ループ**になる（敵対レビューの指摘）。
                //    ⇒ その手を飛ばして次へ進む。
                FirstN.Log("combo_skip", 5,
                    $"[Everheim/combo] 「{st.Steps[st.Index]}」を装備できないので、この手を飛ばす。");
            }
            else if (!st.Swung && st.SetNo > 0)
            {
                // 持たせたまま打ち切り時間が過ぎた（射程の外・技ごとの間隔の中など）。黙って次へ進むと、飛んだ手が数えられない
                FirstN.Log("combo_to_" + (st.Prof ?? Elder).Name, 20,
                    $"[Everheim/combo] {hum.name}: {st.SetName}セットの「{st.Steps[st.Index]}」が {ServerConfig.Num(timeout)}s で技に入らなかったので、この手を飛ばす。");
            }

            st.Index++;
            st.StepStarted = Time.time;
            st.Swung = false;
            if (st.Prof != null && st.Prof.Frenzy && st.Index < st.Steps.Length)
            {
                if (!Frenzy.Resolve(ai, hum, st)) st.Index = st.Steps.Length;   // 撃てる技が無い → 連携を終える
                // 本体の「前の攻撃から m_minAttackInterval 秒」を待たせない（間を0に）。
                // 2026-11-27 長老だけ FrenzyGapPer 秒の間を空ける（友人「瞬時に攻撃してくるからよけられない」）
                //    連携を終えるとき（撃てる技が無い）は前どおり 100（連携の後の普通の攻撃を遅らせない・出す前の反証 7-d）
                float gap = st.Index < st.Steps.Length ? FrenzyConfig.GapFor(Utils.GetPrefabName(hum.gameObject)) : 0f;
                _sinceAttack(hum) = FrenzyRule.SinceAttackAfterStep(gap, ai != null ? ai.m_minAttackInterval : 0f, _sinceAttack(hum));
                if (gap > 0f)
                    Plugin.Log.LogInfo(Frenzy.Tag + $"{hum.name}: {st.Index}手目の前に {ServerConfig.Num(gap)}s 間を空ける");
            }

            if (st.Index >= st.Steps.Length)
            {
                float cd = (st.Prof ?? Elder).Cooldown();
                st.NextAllowed = Time.time + cd;
                WriteCooldown(hum, cd);
                st.Steps = null;
                Plugin.Log.LogInfo(
                    $"[Everheim/combo] {hum.name}: {st.SetName}セットを撃ち終えた。次は {ServerConfig.Num(cd)}s 後。");
                return null;
            }

            ItemDrop.ItemData eq = Equip(hum, st.Steps[st.Index]);
            if (eq != null) { Ready(st, eq); StartOverHeight(ai, hum, st, eq); return eq; }

            // 🔴 次の手も装備できない。連携を打ち切ってクールダウンへ入れる。
            //    **ここで NextAllowed を必ず書く**（書かないと同じ tick で撃ち直す）。
            {
                float cd2 = (st.Prof ?? Elder).Cooldown();
                st.NextAllowed = Time.time + cd2;
                WriteCooldown(hum, cd2);
                st.Steps = null;
                Plugin.Log.LogWarning(
                    $"[Everheim/combo] {hum.name}: {st.SetName}セットを最後まで撃てなかった" +
                    "（技が存在しない）。connection の `.motion` を確認する。");
            }
            return null;
        }

        /// <summary>
        /// `StepsSkipInterval` のボスでは、連携の手を技ごとの間隔の外に置く（本体の AI は
        /// `Time.time - m_lastAttackTime > m_aiAttackInterval` のときだけ技を始めるので、間隔の中の手は打ち切り時間まで持ったまま飛ぶ）。
        /// 技に入れば本体が `m_lastAttackTime` を今に書き直すので、連携の後の間隔はそこから数え直しになる。
        /// </summary>
        private static ItemDrop.ItemData Ready(ComboState st, ItemDrop.ItemData w)
        {
            if (w == null || w.m_shared == null || st.SetNo <= 0 || st.Prof == null || !st.Prof.StepsSkipInterval) return w;
            float t = Time.time - w.m_shared.m_aiAttackInterval - 0.01f;
            if (w.m_lastAttackTime > t) w.m_lastAttackTime = t;
            return w;
        }

        /// <summary>
        /// 🔴 **`__result` を差し替えるだけでは足りない。**
        /// `SelectBestAttack` は `EquipBestWeapon` で装備を変えてから `GetCurrentWeapon()` を返すので、
        /// こちらも `EquipItem` して**実際に持たせてから**返す。
        /// </summary>
        public static ItemDrop.ItemData Equip(Humanoid hum, string itemName)
        {
            GameObject go = BossFights.FindItem(hum, itemName);
            if (go == null)
            {
                FirstN.Log("combo_miss_" + itemName, 3,
                    $"[Everheim/combo] 🔴 「{itemName}」が {hum.name} に無い。連携の手を飛ばす。");
                return null;
            }

            // 🔴 **prefab の `m_itemData` を直接装備させてはいけない**（敵対レビューの指摘）。
            //    `FindItem` が返すのは `m_defaultItems` の **prefab**。その `ItemData` は
            //    その武器を使う**全個体で同一インスタンス**なので、
            //    ①`m_lastAttackTime` が個体間で混ざる（`56_Unpredictable` の前提が崩れる）
            //    ②インベントリに無い `ItemData` を装備することになる
            //    ⇒ **インベントリの中から同じ prefab の実体を探して、それを装備する。**
            ItemDrop.ItemData data = FromInventory(hum, go);
            if (data == null) return null;

            // 既に持っているなら付け直さない（毎フレーム呼ばれるので）。
            ItemDrop.ItemData cur = hum.GetCurrentWeapon();
            if (cur == data) return cur;

            // 🔴 **戻り値を見る**（敵対レビューの指摘・IL で裏取り済み）。
            //    `Humanoid::EquipItem` は `InAttack()` / `InDodge()` なら**何もせず false を返す**:
            //      001c: callvirt Character::InAttack()
            //      0021: brtrue.s → 002b: ldc.i4.0 / 002c: ret
            //    ここで `GetCurrentWeapon() ?? data` を返すと、**装備に失敗しても「今持っている別の武器」**が
            //    非 null で返り、呼び出し側が「撃たせた」と誤認する。
            //    ⇒ 技は1回も出ないのにクールダウンだけ焼ける。
            if (!hum.EquipItem(data, false))
            {
                FirstN.Log("combo_eqf_" + itemName, 3,
                    $"[Everheim/combo] {hum.name}: 「{itemName}」を EquipItem が断った（技の最中={(hum.InAttack() ? 1 : 0)}・装備済み={(hum.IsItemEquiped(data) ? 1 : 0)}・今の武器={(cur != null ? cur.m_shared.m_name : "-")}）。");
                return null;
            }
            ItemDrop.ItemData now = hum.GetCurrentWeapon();
            if (now != data)
                FirstN.Log("combo_eqw_" + itemName, 3,
                    $"[Everheim/combo] {hum.name}: 「{itemName}」を装備したが今の武器が別（{(now != null ? now.m_shared.m_name : "-")}・種類 {data.m_shared.m_itemType}）。");
            return now == data ? now : null;
        }

        private static readonly AccessTools.FieldRef<Humanoid, float> _sinceAttack =
            AccessTools.FieldRefAccess<Humanoid, float>("m_timeSinceLastAttack");

        /// <summary>
        /// 当たる合図（`Attack.OnAttackTrigger`）が済んだ直後に呼ぶ。
        /// `AdvanceOnHit` に書いた手なら、そのステートを「攻撃中」から外して、次の AI の更新で次の手へ進める
        /// （作者の決裁・踏みつけで浮いている間に掴みを届かせる）。
        /// </summary>
        public static void OnHit(Humanoid hum, ItemDrop.ItemData weapon)
        {
            if (!On || hum == null || weapon == null) return;
            ComboState st;
            if (!_states.TryGetValue(hum, out st) || st.Steps == null) return;
            if (st.Prof != null && st.Prof.Frenzy) { Frenzy.OnTrigger(hum, st); return; }
            if (st.Index >= st.Steps.Length - 1) return;    // 最後の手は進める先が無い

            string step = st.Steps[st.Index];
            bool listed = false;
            foreach (string s in Split(ServerConfig.GetString("comboHit", ComboConfig.AdvanceOnHit.Value)))
                if (s == step) { listed = true; break; }
            if (!listed) return;
            if (hum.GetCurrentWeapon() != weapon || !Holding(hum, step)) return;

            if (!AttackState.Release(hum)) return;
            st.Swung = true;
            st.HitAt = Time.time;
            st.HitStep = st.Index + 1;
            // 🔴 本体の AI は「前の攻撃が終わってから `m_minAttackInterval` 秒」は次の攻撃を始めない
            //    （`MonsterAI.UpdateAI`: `GetTimeSinceLastAttack() >= m_minAttackInterval`）。
            //    この秒数は攻撃中 0 に戻され続けるので、外した直後は 0 から数え直しになる。待たせない。
            _sinceAttack(hum) = 100f;
        }

        /// <summary>検証用: 0 = 高さを数えない始め方を止める／それ以外 = 働かせる。</summary>
        public static int ProbeFlat = -1;

        /// <summary>当たった直後に進めた手で、高さを数えない始め方を試す秒数（踏みつけで浮いている時間 約1.1秒 より少し長く）。</summary>
        private const float HitWindow = 1.5f;

        private static readonly Func<MonsterAI, Character, bool, bool> _doAttack =
            AccessTools.MethodDelegate<Func<MonsterAI, Character, bool, bool>>(
                AccessTools.Method(typeof(MonsterAI), "DoAttack"));

        /// <summary>
        /// 当たった直後に進めた手（`AdvanceOnHit` の次の手）を、相手が浮いていても始める。
        /// 🔴 本体の AI は「届くか」を高さ込みの距離で測る（`MonsterAI.UpdateAI`:
        ///    `Vector3.Distance(m_lastKnownTargetPos, transform.position) - GetRadius() &lt; m_aiAttackRange`）。
        ///    踏みつけで浮いた相手は、水平には届く距離に居ても高さの分だけ遠いと数えられ、
        ///    落ちてくるまで次の手が始まらない（[V-260] の 0.926秒 の遅れ）。
        /// ここでは同じ数字（`m_aiAttackRange`）を水平の距離だけで比べ、ほかの条件は本体と同じにして
        /// 本体の `DoAttack` を呼ぶ。高さ込みで届くときは何もしない（本体が自分で始める）。
        /// </summary>
        private static void StartOverHeight(MonsterAI ai, Humanoid hum, ComboState st, ItemDrop.ItemData w)
        {
            if (ProbeFlat == 0) return;
            if (st.Index != st.HitStep || Time.time - st.HitAt > HitWindow) return;
            if (w == null || w.m_shared == null || hum.InAttack()) return;
            Character tgt = ai.GetTargetCreature();
            if (tgt == null) return;

            Vector3 d = tgt.transform.position - hum.transform.position;
            float range = w.m_shared.m_aiAttackRange;
            float full = d.magnitude - tgt.GetRadius();
            if (full < range) return;
            float dy = d.y;
            d.y = 0f;
            float flat = d.magnitude - tgt.GetRadius();
            if (flat >= range) return;

            if (Time.time - w.m_lastAttackTime <= w.m_shared.m_aiAttackInterval) return;
            if (hum.GetTimeSinceLastAttack() < ai.m_minAttackInterval) return;
            if (!ai.IsAlerted() || !ai.CanSeeTarget(tgt)) return;
            if (!ai.IsLookingAt(tgt.transform.position, w.m_shared.m_aiAttackMaxAngle, w.m_shared.m_aiInvertAngleCheck)) return;
            if (!_doAttack(ai, tgt, false)) return;

            Plugin.Log.LogInfo(
                $"[Everheim/combo] {hum.name}: 浮いた相手へ「{st.Steps[st.Index]}」を始めた（届く距離 {ServerConfig.Num(range)}・" +
                $"高さ込み {ServerConfig.Num(full)}・水平 {ServerConfig.Num(flat)}・高さ {ServerConfig.Num(dy)}）。");
        }

        /// <summary>いま持っている武器が、その手の武器か。</summary>
        private static bool Holding(Humanoid hum, string itemName)
        {
            ItemDrop.ItemData cur = hum.GetCurrentWeapon();
            GameObject go = BossFights.FindItem(hum, itemName);
            return cur != null && go != null && BossFights.SameItem(go, cur);
        }

        /// <summary>
        /// 🔴 インベントリの中から、その prefab に対応する **個体の** `ItemData` を探す。
        /// `Humanoid::GiveDefaultItems` が `m_defaultItems` から作った実体がここに居る。
        /// </summary>
        private static ItemDrop.ItemData FromInventory(Humanoid hum, GameObject prefab)
        {
            Inventory inv = hum.GetInventory();
            if (inv == null) return null;
            List<ItemDrop.ItemData> all = inv.GetAllItems();
            if (all == null) return null;

            for (int i = 0; i < all.Count; i++)
            {
                ItemDrop.ItemData it = all[i];
                if (it == null) continue;
                // 🔴 攻撃の実体の `m_dropPrefab` は空か、身代わりの `EL_DummyPrefab` のことがある（`BossFights.SameItem` の説明）。
                if (BossFights.SameItem(prefab, it)) return it;
            }

            var seen = new List<string>();
            foreach (ItemDrop.ItemData it in all)
                if (it != null && it.m_shared != null)
                    seen.Add($"{(it.m_dropPrefab != null ? it.m_dropPrefab.name : "-")}/{it.m_shared.m_name}");
            FirstN.Log("combo_inv_" + prefab.name, 2,
                $"[Everheim/combo] {hum.name}: 「{prefab.name}」の実体が持ち物に無い（落とす元/品: {string.Join(", ", seen.ToArray())}）。");
            return null;
        }

        private static ZDO ZdoOf(Character c)
        {
            ZNetView v = c != null ? c.GetComponent<ZNetView>() : null;
            return (v != null && v.IsValid()) ? v.GetZDO() : null;
        }

        /// <summary>クールダウンを ZDO へ書く。所有者でないと書けないので、書けなくても止めない。</summary>
        private static void WriteCooldown(Character c, float seconds)
        {
            ZDO zdo = ZdoOf(c);
            if (zdo == null || ZNet.instance == null) return;
            try { zdo.Set(ZdoKey, (float)(ZNet.instance.GetTimeSeconds() + seconds)); }
            catch { /* 所有者でなければ書けない。ローカルのクールダウンだけで我慢する */ }
        }

        /// <summary>
        /// 🔴 **番号は「詰めた配列の添字」ではなく「設定した第N」を持つ。**
        /// 空でないセットだけを詰めて添字+1 を番号にすると、`Set1` を空にしただけで
        /// 第二セットが 1、第三セットが 2 になり、`61_Threat` の `Sets="3"` が永久に一致しなくなる
        /// （敵対レビューの指摘）。`everheim_combo 3` も別のセットを指してしまう。
        /// </summary>
        private static void Add(List<ComboSet> to, int no, string name, string raw)
        {
            if (!string.IsNullOrEmpty(raw) && raw.Trim().Length > 0)
                to.Add(new ComboSet { No = no, Name = name, Raw = raw });
        }

        private static string[] Split(string raw)
        {
            var list = new List<string>();
            foreach (string s in raw.Split(','))
                if (s.Trim().Length > 0) list.Add(s.Trim());
            return list.ToArray();
        }

        /// <summary>
        /// 🔴 **いま走っている連携セットの番号**（1/2/3）。走っていなければ 0。
        /// `61_Threat`（脅威度ターゲティング）が「第三セットの間だけ狙いを固定する」ために読む。
        /// </summary>
        public static int ActiveSetNo(Character c)
        {
            ComboState st;
            if (c == null || !_states.TryGetValue(c, out st)) return 0;
            return st.Steps != null ? st.SetNo : 0;
        }

        /// <summary>検証用（`94_CombatProbe`）: 次の連携が始まらない理由を探すための1行。</summary>
        public static string Diag(Humanoid hum)
        {
            if (hum == null) return "ボス=無し";
            ComboState st;
            bool has = _states.TryGetValue(hum, out st);
            ZDO zdo = ZdoOf(hum);
            float until = zdo != null ? zdo.GetFloat(ZdoKey, 0f) : 0f;
            double now = ZNet.instance != null ? ZNet.instance.GetTimeSeconds() : 0d;
            ComboProfile prof = ProfileFor(hum);
            return $"状態={(has ? 1 : 0)} 走っている={(has && st.Steps != null ? st.SetName + ":" + st.Index : "-")} " +
                   $"手元の残り={(has ? ServerConfig.Num(st.NextAllowed - Time.time) : "-")} " +
                   $"ZDOの期限={ServerConfig.Num(until)} 世界の秒={now.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} " +
                   $"ZDOの残り={(until > 0f ? (until - now).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "-")} " +
                   $"門の内={(prof != null && BelowGate(hum, prof) ? 1 : 0)} 攻撃中={(hum.InAttack() ? 1 : 0)} " +
                   $"持ち主={(zdo != null && zdo.IsOwner() ? 1 : 0)}";
        }

        /// <summary>その個体の連携の状態（無ければ null）。Frenzy.cs の後隙の処理が読む。</summary>
        public static ComboState StateOf(Character c)
        {
            ComboState st;
            return c != null && _states.TryGetValue(c, out st) ? st : null;
        }

        /// <summary>
        /// 持ち主でなくなった個体の連携の状態を捨てる（出す前の反証 7-b）。速さは書かない（持ち主でない端末の Animator の速さは
        /// ZSyncAnimation が ZDO の値で毎回上書きする・1.0 を逆コンパイルして読んだ）。間隔は ZDO に載っているので、新しい持ち主が引き継ぐ。
        /// </summary>
        internal static void Forget(Character c)
        {
            if (c != null && _states.Remove(c))
                FirstN.Log("combo_forget_" + c.name, 3, $"[Everheim/combo] {c.name}: 持ち主でなくなったので連携の状態を捨てた。");
        }

        /// <summary>連携を終えて間隔へ入れる。</summary>
        internal static void EndCombo(Humanoid hum, ComboState st)
        {
            float cd = (st.Prof ?? Elder).Cooldown();
            st.NextAllowed = Time.time + cd;
            WriteCooldown(hum, cd);
            st.Steps = null;
        }

        /// <summary>連携の最中か。`60_HighGround` が割り込まないために読む。</summary>
        public static bool IsRunning(Character c)
        {
            ComboState st;
            return c != null && _states.TryGetValue(c, out st) && st.Steps != null;
        }

        /// <summary>死んだ個体の状態を捨てる（辞書が育ち続けないように）。</summary>
        private static void Prune()
        {
            if (_states.Count < 32) return;
            var dead = new List<Character>();
            foreach (var kv in _states)
                if (kv.Key == null || kv.Key.IsDead()) dead.Add(kv.Key);
            foreach (Character d in dead) _states.Remove(d);
        }
    }

    [HarmonyPatch(typeof(MonsterAI), "SelectBestAttack")]
    public static class MonsterAI_SelectBestAttack_Combo
    {
        private static void Postfix(MonsterAI __instance, Humanoid humanoid, ref ItemDrop.ItemData __result)
        {
            try
            {
                ItemDrop.ItemData forced = Combo.Pick(__instance, humanoid, __result);
                if (forced != null) __result = forced;
            }
            catch (Exception e)
            {
                FirstN.Log("combo_err", 3, $"[Everheim/combo] 落ちた: {e.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(Attack), "OnAttackTrigger")]
    public static class Attack_OnAttackTrigger_Combo
    {
        private static readonly System.Reflection.FieldInfo _character = AccessTools.Field(typeof(Attack), "m_character");
        private static readonly System.Reflection.FieldInfo _weapon = AccessTools.Field(typeof(Attack), "m_weapon");

        // 🔴 当たりの処理が済んだ後（Postfix）で外す。先に外すと、当たりの前に持ち替えが通る。
        private static void Postfix(Attack __instance)
        {
            try
            {
                Combo.OnHit(_character.GetValue(__instance) as Humanoid,
                            _weapon.GetValue(__instance) as ItemDrop.ItemData);
            }
            catch (Exception e)
            {
                FirstN.Log("combo_hit_err", 3, $"[Everheim/combo] 落ちた: {e.Message}");
            }
        }
    }
}
