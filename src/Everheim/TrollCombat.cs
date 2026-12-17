using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **トロルを「洞窟の主」にする**（作者の要望・2026-09-12・[V-073]）。
    ///
    /// きっかけ（作者の口述）:
    ///   「両手がフリーなトロルの投石攻撃をありえんぐらい精度良くするようにしたい。
    ///     移動先を読んで投げるぐらい。遠投もこなす。たまに三連投もしたい。
    ///     たまにつかみ攻撃もしたい。発生の速いけり攻撃も用意したい。
    ///     複数のモーションを組み合わせる連携攻撃をたまに発動させたい。
    ///     連携攻撃の頻度は星の数で決まるのはどう？」
    ///
    /// ## 実測で分かったこと（[V-073]）
    ///
    /// トロルは `m_defaultItems` が**空**で、`m_randomSets` に**排他の2セット**を持っている。
    /// <code>
    ///   randomSet[Unarmed]   ← 「両手がフリーなトロル」
    ///     troll_punch       anim=punch       Horizontal  range=5     打60
    ///     troll_groundslam  anim=attack      Vertical    range=4.5   打70
    ///     troll_throw       anim=throw       Projectile  range=2.16  打50  proj=troll_throw_projectile
    ///   randomSet[Log]       ← 丸太持ち
    ///     troll_log_swing_v anim=swing_logv  Vertical    range=9   chain=1  打70
    ///     troll_log_swing_h anim=swing_logh  Horizontal  range=10  chain=1  打60
    ///
    ///   troll_animator のトリガー: jump, attack, punch, throw, swing_logv, swing_logh, stagger
    ///   ⇒ **眠っているモーションは無い。5つ全部が使われている。**
    /// </code>
    ///
    /// 🔴 **1体のトロルはどちらか片方しか持たない。**
    ///    「投石してくるトロル」と「丸太を振るトロル」は別個体で、同じ個体が両方やることはない。
    ///    ⇒ **一番安くて一番効くのは、両方を持たせること**（モーションが 3種 → 5種）。
    ///
    /// ## 🔴 「連携攻撃」に `m_attackChainLevels` は使えない
    ///
    /// `Attack::Start` の実物（[V-074] で全文を読んだ）:
    /// <code>
    ///   if (m_attackChainLevels &gt; 1) m_zanim.SetTrigger(m_attackAnimation + chainLevel);   // 0 始まり
    ///   else if (m_attackRandomAnimations &gt;= 2) m_zanim.SetTrigger(m_attackAnimation + r); // 0 始まり
    ///   else m_zanim.SetTrigger(m_attackAnimation);
    /// </code>
    ///
    /// ⇒ チェインを入れると `punch0` / `punch1` を鳴らそうとするが、
    ///    トロルの Animator にあるのは **`punch` だけ**（連番は無い）。
    ///    **女王とまったく同じ添字ズレを自分で作ることになる**（[V-074]）。
    ///
    /// **だから連携は「畳みかけ」で作る。** 攻撃間隔の短い複製を用意し、
    /// **星の数が足りている個体だけがそれを使える**ようにする
    /// （`BaseAI::CanUseAttack` の Postfix で門を作る）。
    /// 見た目は「同じモーションを速く繋げてくる」になり、**連携として成立する**。
    /// </summary>
    internal static class TrollCombatConfig
    {
        public const string Section = "51_Troll";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> MergeSets;

        public static ConfigEntry<float> ThrowSpreadMultiplier;
        public static ConfigEntry<float> ThrowRangeMultiplier;
        public static ConfigEntry<float> ThrowVelocityMultiplier;
        public static ConfigEntry<int> ThrowBursts;
        public static ConfigEntry<float> ThrowBurstInterval;
        public static ConfigEntry<float> VolleyIntervalMultiplier;
        public static ConfigEntry<float> VolleyFirstDelay;
        public static ConfigEntry<bool> ThrowArc;
        public static ConfigEntry<float> ThrowLead;

        public static ConfigEntry<float> InterceptTimeMin;
        public static ConfigEntry<float> InterceptTimeMax;

        public static ConfigEntry<int> ComboMinStars;
        public static ConfigEntry<float> ComboIntervalMultiplier;

        public static ConfigEntry<float> IntervalJitterMin;
        public static ConfigEntry<float> IntervalJitterMax;

        public static ConfigEntry<float> HealthMultiplier;

        public static ConfigEntry<float> UnarmedCloseRange;
        public static ConfigEntry<float> UnarmedCloseChance;
        public static ConfigEntry<float> UnarmedMidChance;

        public static ConfigEntry<float> LogChainChance;
        public static ConfigEntry<float> UnarmedRecoverRatio;
        public static ConfigEntry<float> UnarmedReselectScale;
        public static ConfigEntry<float> KickRecoverRatio;
        public static ConfigEntry<string> PunchFollowWeights;
        public static ConfigEntry<float> SlowPunchSpeed;
        public static ConfigEntry<float> RetreatHealth;
        public static ConfigEntry<float> RetreatNoPlayerRange;
        public static ConfigEntry<float> RetreatQuietSec;
        public static ConfigEntry<float> RetreatRegenPerSec;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "トロルの戦い方に手を入れる。トロルが元から持っている5つのモーション（punch / attack / throw / swing_logv / swing_logh）を使う。" +
                "突き出し蹴りだけは `.motion`（troll_kick）で足した新しい動き。");

            MergeSets = config.Bind(
                Section, "MergeSets", true,
                "🔴 **1体のトロルに「素手」と「丸太」の両方の攻撃を持たせる。**\n" +
                "\n" +
                "バニラのトロルは `m_randomSets` で**どちらか片方しか持たない**（実測）。\n" +
                "素手なら 殴る/叩きつける/投げる の3種、丸太なら 縦振り/横薙ぎ の2種。\n" +
                "両方持たせると **3種 → 5種**になり、同じ相手でも毎回違う攻撃が飛んでくる。\n" +
                "\n" +
                "🔴 **新規アセットは一切要らない。** どちらもバニラのトロルが持っているもの。\n" +
                "🔴 見た目の丸太は持っていない個体でも丸太モーションを振る可能性がある（未検証）。" +
                "気になるなら false にする。");

            // ---- 投石 ----

            ThrowSpreadMultiplier = config.Bind(
                Section, "ThrowSpreadMultiplier", 0.2f,
                new ConfigDescription(
                    "投石のブレの倍率。**小さいほど正確**。0.2 なら**ブレが5分の1**。\n" +
                    "当て先は `Attack.m_projectileAccuracy` / `m_projectileAccuracyMin`（角度のブレ）。\n" +
                    "🔴 バニラの値は個体ではなく prefab に入っているので、起動ログに前後の値を出す。",
                    new AcceptableValueRange<float>(0f, 3f)));

            ThrowRangeMultiplier = config.Bind(
                Section, "ThrowRangeMultiplier", 2.5f,
                new ConfigDescription(
                    "投石の届く距離の倍率（**遠投**）。AI が投げ始める距離 `m_aiAttackRange` に掛かる。\n" +
                    "🔴 距離だけ伸ばして速度を上げないと、**山なりに飛んで当たらなくなる**。" +
                    "`ThrowVelocityMultiplier` と一緒に上げること。",
                    new AcceptableValueRange<float>(1f, 6f)));

            ThrowVelocityMultiplier = config.Bind(
                Section, "ThrowVelocityMultiplier", 1.4f,
                new ConfigDescription(
                    "投石の速さの倍率。速いほど避けにくく、遠くまで素直に飛ぶ。",
                    new AcceptableValueRange<float>(0.5f, 4f)));

            ThrowBursts = config.Bind(
                Section, "ThrowBursts", 3,
                new ConfigDescription(
                    "🔴 **三連投（たまにしか出さない別の技）で何発投げるか。** 1 で三連投を作らない。\n" +
                    "ふつうの投石はバニラどおり1発（2026-11-14 作者「三連投は、たまにしか出さない技にしよう」）。\n" +
                    "当て先は複製した投石の `Attack.m_projectileBursts`（長老の根の射撃は 25）。",
                    new AcceptableValueRange<int>(1, 10)));

            VolleyIntervalMultiplier = config.Bind(
                Section, "VolleyIntervalMultiplier", 4f,
                new ConfigDescription(
                    "三連投の間隔を、ふつうの投石の間隔（バニラ 10秒）の何倍にするか。4 なら約40秒に1回まで" +
                    "（技の間隔のばらつき IntervalJitter が掛かるので、実際は約20〜64秒）。",
                    new AcceptableValueRange<float>(1f, 20f)));

            VolleyFirstDelay = config.Bind(
                Section, "VolleyFirstDelay", 0.5f,
                new ConfigDescription(
                    "戦い始めてから三連投を最初に出せるまでの待ち（三連投の間隔に対する割合）。0 で、出会ってすぐ撃てる。\n" +
                    "🔴 待ちを入れないと、まだどの技も使っていない出会い頭に、三連投がほかの技と同じ確率で選ばれる。",
                    new AcceptableValueRange<float>(0f, 1f)));

            ThrowBurstInterval = config.Bind(
                Section, "ThrowBurstInterval", 0.35f,
                new ConfigDescription(
                    "連投の間隔（秒）。短いと一気に、長いとバラけて飛んでくる。",
                    new AcceptableValueRange<float>(0.05f, 2f)));

            // ---- 移動先を読む ----

            InterceptTimeMin = config.Bind(
                Section, "InterceptTimeMin", 0.6f,
                new ConfigDescription(
                    "🔴 **相手の移動先を何秒ぶん先読みするか（最小）。**\n" +
                    "当て先は `MonsterAI.m_interceptTimeMin`（**バニラに既にある機能**）。\n" +
                    "0 にすると「今いる場所」を狙うので、横に走るだけで当たらない。",
                    new AcceptableValueRange<float>(0f, 5f)));

            InterceptTimeMax = config.Bind(
                Section, "InterceptTimeMax", 1.6f,
                new ConfigDescription(
                    "移動先の先読みの最大（秒）。\n" +
                    "🔴 **大きくしすぎると「読みすぎ」て、止まっている相手に当たらなくなる。**\n" +
                    "Min と Max の幅が「読みのばらつき」になるので、**幅を残す**と自然になる。",
                    new AcceptableValueRange<float>(0f, 6f)));

            ThrowArc = config.Bind(
                Section, "ThrowArc", true,
                "投石を、相手へ落ちる放物線で投げる（どこへ落とすかは ThrowLead）。\n" +
                "🔴 バニラは一直線に狙って落下を補正しないので、平地だと約20mで地面に落ち、投げ始める距離 50m に届かない。");

            ThrowLead = config.Bind(
                Section, "ThrowLead", 1f,
                new ConfigDescription(
                    "投石で相手の移動先をどこまで読むか（ThrowArc が true のときだけ効く）。\n" +
                    "0 = 今いる場所へ投げる（横へ走れば避けられる）。1 = 今の速さのまま進んだ先へぴったり。0.5 = その半分。\n" +
                    "🔴 読むのは投げた瞬間の速さだけなので、投げた後に向きを変える・止まる・転がると外れる（避け方が「走り続ける」から「切り返す」に変わる）。",
                    new AcceptableValueRange<float>(0f, 1.5f)));

            // ---- 星で解禁される畳みかけ ----

            ComboMinStars = config.Bind(
                Section, "ComboMinStars", 1,
                new ConfigDescription(
                    "🔴 **星がいくつ以上なら「畳みかけ」を使えるか。** 0 で無効（誰も使わない）。\n" +
                    "\n" +
                    "作者の案「連携攻撃の頻度は星の数で決まる」の実装。\n" +
                    "🔴 **`m_attackChainLevels` は使えない。** 使うと `punch0`/`punch1` を鳴らそうとするが、\n" +
                    "トロルの Animator にあるのは `punch` だけで、**女王と同じ添字ズレ**（[V-074]）を\n" +
                    "自分で作ることになる。\n" +
                    "\n" +
                    "代わりに**攻撃間隔の短い複製**を用意し、`BaseAI::CanUseAttack` の Postfix で\n" +
                    "**星が足りている個体だけに使わせる**。見た目は「同じ技を速く繋げてくる」になる。",
                    new AcceptableValueRange<int>(0, 5)));

            ComboIntervalMultiplier = config.Bind(
                Section, "ComboIntervalMultiplier", 0.4f,
                new ConfigDescription(
                    "畳みかけ側の攻撃間隔の倍率。0.4 なら**間隔が 4 割＝2.5 倍の速さ**で振ってくる。",
                    new AcceptableValueRange<float>(0.1f, 1f)));

            // ---- 技の間隔のばらつき ----

            IntervalJitterMin = config.Bind(
                Section, "IntervalJitterMin", 0.5f,
                new ConfigDescription(
                    "技を振るたび、次に同じ技を使えるまでの間隔に掛ける倍率の下限。上限と両方 1 でばらつきなし。\n" +
                    "🔴 候補から等確率で選ぶだけのバニラでは、間隔が固定だと並びが固定になる" +
                    "（投石 10秒と丸太の振り 3.5秒で、投石がちょうど3手に1回＝2026-10-31 の試験）。",
                    new AcceptableValueRange<float>(0.1f, 1f)));

            IntervalJitterMax = config.Bind(
                Section, "IntervalJitterMax", 1.6f,
                new ConfigDescription(
                    "同じ倍率の上限。",
                    new AcceptableValueRange<float>(1f, 3f)));

            HealthMultiplier = config.Bind(
                Section, "HealthMultiplier", 1f,
                new ConfigDescription(
                    "トロルの体力の倍率。1 で触らない（バニラは 600）。\n" +
                    "🔴 まず攻撃の質から変える方が「強い」より「怖い」になる。体力は最後の手段。",
                    new AcceptableValueRange<float>(0.5f, 5f)));

            UnarmedCloseRange = config.Bind(
                Section, "UnarmedCloseRange", 6f,
                new ConfigDescription(
                    "相手がこの距離（m・体の半径を引いた距離）以内なら「近い間合い」。素手の技（殴り・叩きつけ・蹴り）を選びやすくする。\n" +
                    "バニラは「今の距離で届く技」からしか選ばないので、丸太（届く 9〜10m）で止まってしまい、素手（4.5〜5m）がほとんど出ない（2026-11-20）。",
                    new AcceptableValueRange<float>(2f, 12f)));
            UnarmedCloseChance = config.Bind(
                Section, "UnarmedCloseChance", 0.7f,
                new ConfigDescription("近い間合いで、丸太を選んだときに素手の技へ替える確率。", new AcceptableValueRange<float>(0f, 1f)));
            UnarmedMidChance = config.Bind(
                Section, "UnarmedMidChance", 0.35f,
                new ConfigDescription("丸太の間合い（近い間合いの外）で、丸太を選んだときに素手の技へ替えて踏み込ませる確率。", new AcceptableValueRange<float>(0f, 1f)));

            LogChainChance = config.Bind(
                Section, "LogChainChance", 0.5f,
                new ConfigDescription(
                    "丸太を振り終えた直後に、すぐもう一度丸太を振る確率（2026-11-21 作者「丸太攻撃をした後、すぐに次の丸太攻撃に移る可能性を50%の確率で」）。\n" +
                    "振り終えた瞬間に丸太（縦・横のどちらか）を構え直し、間隔を明けた状態にする。続けて振るのは1回だけ（連撃の後は連撃しない）。",
                    new AcceptableValueRange<float>(0f, 1f)));
            UnarmedRecoverRatio = config.Bind(
                Section, "UnarmedRecoverRatio", 0.5f,
                new ConfigDescription(
                    "殴り・叩きつけが当たった後の動きの残り（後隙）を、丸太の後隙の何倍にするか（2026-11-21 作者「素手で殴った時、丸太の攻撃みたいな後隙の2分の1で次の攻撃に移る」）。\n" +
                    "技ごとに再生速度を決めて合わせる（速くするだけで遅くはしない・最大4倍速）。複製の実測で、丸太 約2.2秒・殴り 約0.9秒・叩きつけ 約3.6秒。\n" +
                    "蹴りと丸太はバニラのまま（作者「足でけるのは丸太と同じ後隙でいい」）。",
                    new AcceptableValueRange<float>(0.1f, 1f)));
            UnarmedReselectScale = config.Bind(
                Section, "UnarmedReselectScale", 0.5f,
                new ConfigDescription(
                    "殴り・叩きつけの後、次の技を選び直すまでの待ち（バニラは最大1秒）に掛ける倍率。0.5 で半分。",
                    new AcceptableValueRange<float>(0f, 1f)));
            KickRecoverRatio = config.Bind(
                Section, "KickRecoverRatio", 1f,  // 2026-11-21 から読まない（蹴りは素手の組＝UnarmedRecoverRatio）
                new ConfigDescription(
                    "蹴りが当たった後の動きの残り（後隙）を、丸太の後隙の何倍にするか（2026-11-21 作者「蹴りも丸太と同じ後隙に延ばして」）。\n" +
                    "蹴りはもともと約1.3秒で丸太（約2.2秒）より短いので、1 だと遅く流して延ばす（最も遅くて 0.25 倍速）。",
                    new AcceptableValueRange<float>(0.1f, 2f)));

            // 2026-11-21 作者「素手のひっかきの後、高確率で足攻撃が出ている。確率の重さを調整。個人的には、ひっかきの後に遅いひっかき、叩きつけなどを少し使う量を多くしてもいい。ただ、足攻撃はめっちゃ好き。」
            PunchFollowWeights = config.Bind(Section, "PunchFollowWeights", "kick=1,attack=1.3,slowpunch=1.3",
                "殴りの直後に続ける次の技の重み（kick=蹴り・attack=叩きつけ・slowpunch=遅い殴り・none=続けずバニラに任せる）。使えない技は外して残りで割る。空でこの仕組みを止める。");
            SlowPunchSpeed = config.Bind(Section, "SlowPunchSpeed", 0.55f,
                new ConfigDescription("遅い殴り: 殴りの振りかぶり（当たるまで）をこの速さで流す。0.55 で当たるまで約1.8倍の時間。早めの回避を誘って、避け終わりに当てる。",
                    new AcceptableValueRange<float>(0.25f, 1f)));
            // 2026-11-21 作者「プレイヤーが周辺にいない＆体力が50%以下だったら、その場から離れ続け、自然回復するようにしたい。」
            RetreatHealth = config.Bind(Section, "RetreatHealth", 0.5f,
                new ConfigDescription("体力がこの割合以下で、近くにプレイヤーがいなければ、離れ続けて回復する。0 で止める。", new AcceptableValueRange<float>(0f, 1f)));
            RetreatNoPlayerRange = config.Bind(Section, "RetreatNoPlayerRange", 30f,
                new ConfigDescription("この距離（m）以内にプレイヤーが1人もいないときだけ離れて回復する。", new AcceptableValueRange<float>(5f, 100f)));
            RetreatQuietSec = config.Bind(Section, "RetreatQuietSec", 10f,
                new ConfigDescription("最後に傷を受けてからこの秒数がたつまでは回復しない（遠くから矢で撃たれている間に治らないように）。", new AcceptableValueRange<float>(0f, 60f)));
            RetreatRegenPerSec = config.Bind(Section, "RetreatRegenPerSec", 0.01f,
                new ConfigDescription("離れている間、毎秒この割合（最大体力に対して）だけ回復する。0.01 で 50% から全快まで約50秒。", new AcceptableValueRange<float>(0f, 0.1f)));

            ServerConfig.Register("trEnabled", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("trPunchFol", () => PunchFollowWeights.Value);
            ServerConfig.Register("trSlowP", () => ServerConfig.Num(SlowPunchSpeed.Value));
            ServerConfig.Register("trRetHp", () => ServerConfig.Num(RetreatHealth.Value));
            ServerConfig.Register("trRetRange", () => ServerConfig.Num(RetreatNoPlayerRange.Value));
            ServerConfig.Register("trRetQuiet", () => ServerConfig.Num(RetreatQuietSec.Value));
            ServerConfig.Register("trRetRegen", () => ServerConfig.Num(RetreatRegenPerSec.Value));
            ServerConfig.Register("trMerge", () => MergeSets.Value ? "1" : "0");
            ServerConfig.Register("trSpread", () => ServerConfig.Num(ThrowSpreadMultiplier.Value));
            ServerConfig.Register("trRange", () => ServerConfig.Num(ThrowRangeMultiplier.Value));
            ServerConfig.Register("trVel", () => ServerConfig.Num(ThrowVelocityMultiplier.Value));
            ServerConfig.Register("trBursts", () => ServerConfig.Num(ThrowBursts.Value));
            ServerConfig.Register("trBurstInt", () => ServerConfig.Num(ThrowBurstInterval.Value));
            ServerConfig.Register("trVolInt", () => ServerConfig.Num(VolleyIntervalMultiplier.Value));
            ServerConfig.Register("trVolFirst", () => ServerConfig.Num(VolleyFirstDelay.Value));
            ServerConfig.Register("trIcpMin", () => ServerConfig.Num(InterceptTimeMin.Value));
            ServerConfig.Register("trIcpMax", () => ServerConfig.Num(InterceptTimeMax.Value));
            ServerConfig.Register("trComboStars", () => ServerConfig.Num(ComboMinStars.Value));
            ServerConfig.Register("trComboInt", () => ServerConfig.Num(ComboIntervalMultiplier.Value));
            ServerConfig.Register("trArc", () => ThrowArc.Value ? "1" : "0");
            ServerConfig.Register("trLead", () => ServerConfig.Num(ThrowLead.Value));
            ServerConfig.Register("trJitMin", () => ServerConfig.Num(IntervalJitterMin.Value));
            ServerConfig.Register("trJitMax", () => ServerConfig.Num(IntervalJitterMax.Value));
            ServerConfig.Register("trHp", () => ServerConfig.Num(HealthMultiplier.Value));
            ServerConfig.Register("trUnClose", () => ServerConfig.Num(UnarmedCloseRange.Value));
            ServerConfig.Register("trUnCloseP", () => ServerConfig.Num(UnarmedCloseChance.Value));
            ServerConfig.Register("trUnMidP", () => ServerConfig.Num(UnarmedMidChance.Value));
            ServerConfig.Register("trLogChain", () => ServerConfig.Num(LogChainChance.Value));
            ServerConfig.Register("trUnRecR", () => ServerConfig.Num(UnarmedRecoverRatio.Value));
            ServerConfig.Register("trUnResel", () => ServerConfig.Num(UnarmedReselectScale.Value));
            ServerConfig.Register("trKickRecR", () => ServerConfig.Num(KickRecoverRatio.Value));
        }
    }

    internal static class TrollCombat
    {
        /// <summary>
        /// 🔴 **畳みかけ用の攻撃アイテムの名前**。`BaseAI::CanUseAttack` の門がこれを見る。
        /// 名前で判定するのは、`ItemData` に「Everheim が作った」という印を付ける場所が無いため。
        /// </summary>
        public const string ComboPrefix = "Everheim_combo_";

        /// <summary>三連投（投石の複製）のアイテム名の頭（後ろに元の投石の名前が付く）と、門が見る m_name。</summary>
        public const string VolleyItem = "Everheim_troll_volley";
        public const string VolleyName = "$everheim_troll_volley";

        /// <summary>いま有効な「畳みかけを使える最低の星数」。0 なら門は閉じっぱなし。</summary>
        public static int ComboMinStars;

        /// <summary>
        /// 🔴 **もう倍率を掛けた攻撃 prefab**。
        ///
        /// 実測で踏んだ罠（2026-09-12）:
        ///   `Troll` / `Troll_sleeping` / `Troll_Summoned` は**同じ攻撃 prefab を共有している**。
        ///   クリーチャーごとに倍率を掛けると**累積**し、投石の AI 射程が 20 → 50 → 125 になった。
        ///   ⇒ **prefab 単位で「もう当てた」を憶える。**
        /// </summary>
        public static readonly HashSet<GameObject> Tuned = new HashSet<GameObject>();

        /// <summary>
        /// `m_defaultItems` から**アニメーション名**で1件引く。
        /// 🔴 名前（`troll_throw`）ではなくアニメーション名（`throw`）で探すのは、
        ///    派生クリーチャーがアイテム名を変えていても当たるようにするため
        ///    （`Troll_Summoned` で名前検索が外れた）。
        /// </summary>
        public static bool IsTroll(string prefab) =>
            prefab == "Troll" || prefab == "Troll_sleeping" || prefab == "Troll_Summoned";

        private static readonly AccessTools.FieldRef<Projectile, Vector3> ProjVel = AccessTools.FieldRefAccess<Projectile, Vector3>("m_vel");
        private static readonly AccessTools.FieldRef<Projectile, Character> ProjOwner = AccessTools.FieldRefAccess<Projectile, Character>("m_owner");

        /// <summary>
        /// 投げた直後（Projectile.Setup の後）に、速さを相手の今の中心へ落ちる放物線に差し替える（大骨の投擲と同じ式）。
        /// 水平の速さは元のまま、ブレはバニラが乗せた分（相手へ一直線の向きとの差）を残す。
        /// </summary>
        public static void AimThrow(Projectile p)
        {
            if (p == null || !p.name.StartsWith("troll_throw_projectile", StringComparison.Ordinal)) return;
            if (ServerConfig.GetInt("trArc", TrollCombatConfig.ThrowArc.Value ? 1 : 0) == 0) return;
            Character owner = ProjOwner(p);
            if (owner == null || !IsTroll(Utils.GetPrefabName(owner.gameObject))) return;
            Character tgt = owner.GetBaseAI()?.GetTargetCreature();
            if (tgt == null) return;

            Vector3 orig = ProjVel(p);
            Vector3 from = p.transform.position;
            Vector3 aim = tgt.GetCenterPoint();
            Vector3 to = aim - from;
            Vector3 flat = to; flat.y = 0f;
            float speed = new Vector3(orig.x, 0f, orig.z).magnitude;
            if (flat.sqrMagnitude < 1f || speed < 1f) return;

            // 移動先の先読み: 相手の水平の速さ × 飛ぶ時間 × 読みの強さ だけ先へ落とす。
            // 飛ぶ時間は落ちる先までの水平の距離で決まるので、2回まわして寄せる（横へ走る相手で約1割の差まで詰まる）。
            float lead = ServerConfig.GetFloat("trLead", TrollCombatConfig.ThrowLead.Value);
            Vector3 v = tgt.GetVelocity(); v.y = 0f;
            float t = flat.magnitude / speed;
            Vector3 at = aim;
            if (lead > 0f && v.sqrMagnitude > 0.01f)
            {
                for (int i = 0; i < 2; i++)
                {
                    at = aim + v * (t * lead);
                    Vector3 f2 = at - from; f2.y = 0f;
                    if (f2.sqrMagnitude < 1f) { at = aim; break; }
                    t = f2.magnitude / speed;
                }
            }
            Vector3 toAt = at - from;

            Vector3 vel = toAt / t + Vector3.up * (0.5f * p.m_gravity * t);
            // ブレはバニラが乗せた分（今の中心へ一直線の向きとの差）をそのまま残す。
            ProjVel(p) = Quaternion.FromToRotation(to, orig) * vel;
            p.m_ttl = Mathf.Max(p.m_ttl, t + 2f);
            FirstN.Log("troll_arc", 6, $"[Everheim] 投石の放物線: 水平 {ServerConfig.Num(flat.magnitude)}m・{ServerConfig.Num(t)}秒・初速 {ServerConfig.Num(vel.magnitude)}m/s・相手の速さ {ServerConfig.Num(v.magnitude)}m/s を読んで {ServerConfig.Num((at - aim).magnitude)}m 先へ");
        }

        public static GameObject FindByAnim(Humanoid hum, string anim)
        {
            Humanoid.ItemSet set;
            return FindByAnim(hum, anim, out set);
        }

        /// <summary>
        /// 上と同じ。見つかった攻撃が `m_randomSets` の中にあったときは、そのセットを `set` に返す（`m_defaultItems` なら null）。
        /// 🔴 `MergeSets = false` のトロルは `m_defaultItems` が空のまま（攻撃は全部セットの中）なので、セットの中も探す。
        ///    探さないと、投石の作り直しも畳みかけも黙って何もしない（2026-10-30）。
        /// </summary>
        public static GameObject FindByAnim(Humanoid hum, string anim, out Humanoid.ItemSet set)
        {
            set = null;
            if (hum == null)
                return null;

            GameObject g = MatchAnim(hum.m_defaultItems, anim);
            if (g != null || hum.m_randomSets == null)
                return g;

            for (int s = 0; s < hum.m_randomSets.Length; s++)
            {
                Humanoid.ItemSet rs = hum.m_randomSets[s];
                if (rs == null)
                    continue;
                g = MatchAnim(rs.m_items, anim);
                if (g != null)
                {
                    set = rs;
                    return g;
                }
            }
            return null;
        }

        private static GameObject MatchAnim(GameObject[] items, string anim)
        {
            if (items == null)
                return null;

            for (int i = 0; i < items.Length; i++)
            {
                GameObject g = items[i];
                if (g == null)
                    continue;
                if (g.name.StartsWith(ComboPrefix, StringComparison.Ordinal))
                    continue;   // 自分で作った複製は拾わない
                Attack a = BossFights.AttackOf(g);
                if (a != null && string.Equals(a.m_attackAnimation, anim, StringComparison.Ordinal))
                    return g;
            }
            return null;
        }
    }

    /// <summary>
    /// 起動時に、トロルの攻撃一式を組み立てる。
    /// 🔴 `ZNetScene.Awake` は prefab が全部揃った後なので、ここで作るのが確実。
    /// </summary>
    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_TrollCombat
    {
        private static bool _done;

        private static void Postfix(ZNetScene __instance)
        {
            if (TrollCombatConfig.Enabled == null || !TrollCombatConfig.Enabled.Value)
                return;
            if (__instance == null || _done)
                return;

            TrollCombat.ComboMinStars =
                ServerConfig.GetInt("trComboStars", TrollCombatConfig.ComboMinStars.Value);

            // 🔴 `Troll_sleeping` と `Troll_Summoned` も同じ中身なので全部に当てる（実測で確認）。
            string[] targets = { "Troll", "Troll_sleeping", "Troll_Summoned" };

            try
            {
                for (int t = 0; t < targets.Length; t++)
                {
                    GameObject go = __instance.GetPrefab(targets[t]);
                    if (go == null)
                        continue;
                    Apply(go, targets[t]);
                }
                _done = true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim] 51_Troll の適用に失敗した: {e}");
            }
        }

        private static void Apply(GameObject go, string label)
        {
            Humanoid hum = go.GetComponent<Humanoid>();
            if (hum == null)
                return;

            // すでに当ててあるなら二度やらない（`ZNetScene.Awake` が複数回走る場面がある）。
            if (!TrollCombat.Tuned.Add(go))
                return;

            // --- 1. 両方のセットを1つにまとめる ---
            bool merge = ServerConfig.GetInt("trMerge", TrollCombatConfig.MergeSets.Value ? 1 : 0) == 1;
            var all = new List<GameObject>(hum.m_defaultItems ?? new GameObject[0]);

            if (merge && hum.m_randomSets != null)
            {
                for (int s = 0; s < hum.m_randomSets.Length; s++)
                {
                    Humanoid.ItemSet set = hum.m_randomSets[s];
                    if (set == null || set.m_items == null)
                        continue;
                    for (int i = 0; i < set.m_items.Length; i++)
                        if (set.m_items[i] != null && !all.Contains(set.m_items[i]))
                            all.Add(set.m_items[i]);
                }

                // 🔴 セットを空にしないと、`GiveDefaultItems` が上から抽選で1セット被せてくる。
                hum.m_randomSets = new Humanoid.ItemSet[0];
                hum.m_defaultItems = all.ToArray();
            }

            // --- 2. 投石を作り直す ---
            TuneThrow(hum, label);
            BuildVolley(hum, label);

            // --- 3. 星で解禁される畳みかけ ---
            BuildCombo(hum, label);

            // --- 4. 移動先の先読み ---
            MonsterAI ai = go.GetComponent<MonsterAI>();
            if (ai != null)
            {
                float icpMin = ServerConfig.GetFloat("trIcpMin", TrollCombatConfig.InterceptTimeMin.Value);
                float icpMax = ServerConfig.GetFloat("trIcpMax", TrollCombatConfig.InterceptTimeMax.Value);
                Plugin.Log.LogInfo(
                    $"[Everheim] {label}: 先読み {ServerConfig.Num(ai.m_interceptTimeMin)}〜" +
                    $"{ServerConfig.Num(ai.m_interceptTimeMax)}s → " +
                    $"{ServerConfig.Num(icpMin)}〜{ServerConfig.Num(icpMax)}s");
                ai.m_interceptTimeMin = icpMin;
                ai.m_interceptTimeMax = Mathf.Max(icpMin, icpMax);
            }

            // --- 5. 体力 ---
            float hpMul = ServerConfig.GetFloat("trHp", TrollCombatConfig.HealthMultiplier.Value);
            if (hpMul != 1f)
            {
                Character ch = go.GetComponent<Character>();
                if (ch != null)
                {
                    ch.m_health = global::Everheim.Orig.Get(global::Everheim.Orig.Key(ch, "m_health"), ch.m_health) * hpMul;   // 控えた元の値から（何回当てても同じ）
                    Plugin.Log.LogInfo($"[Everheim] {label}: 体力 x{ServerConfig.Num(hpMul)} → {ServerConfig.Num(ch.m_health)}");
                }
            }

            Plugin.Log.LogInfo(
                $"[Everheim] {label}: 攻撃 {(hum.m_defaultItems != null ? hum.m_defaultItems.Length : 0)} 種になった" +
                (merge ? "（素手と丸太を1体にまとめた）" : "") + "。");
        }

        /// <summary>投石を「精度・遠投・連投」の3点で作り直す。</summary>
        private static void TuneThrow(Humanoid hum, string label)
        {
            // 🔴 アニメーション名で探す（`Troll_Summoned` は名前が違って外れた・実測）。
            GameObject throwItem = TrollCombat.FindByAnim(hum, "throw");
            if (throwItem == null)
            {
                Plugin.Log.LogInfo($"[Everheim] {label}: anim='throw' の攻撃が無いので投石は触らない。");
                return;
            }

            // 🔴 `Troll` / `Troll_sleeping` / `Troll_Summoned` は**同じ prefab を共有している**。
            //    prefab 単位で弾かないと倍率が累積する（実測で 射程 20→50→125 になった）。
            if (!TrollCombat.Tuned.Add(throwItem))
            {
                Plugin.Log.LogInfo(
                    $"[Everheim] {label}: 投石 '{throwItem.name}' は別のトロルと共有で適用済み。飛ばす。");
                return;
            }

            Attack atk = BossFights.AttackOf(throwItem);
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(throwItem);
            if (atk == null || sh == null)
                return;

            float spread = ServerConfig.GetFloat("trSpread", TrollCombatConfig.ThrowSpreadMultiplier.Value);
            float rangeM = ServerConfig.GetFloat("trRange", TrollCombatConfig.ThrowRangeMultiplier.Value);
            float velM = ServerConfig.GetFloat("trVel", TrollCombatConfig.ThrowVelocityMultiplier.Value);

            // 🔴 バニラの値をログに残す。**設定値ではなく結果で確かめる**ため。
            Plugin.Log.LogInfo(
                $"[Everheim] {label}/投石 バニラ値: ブレ={ServerConfig.Num(atk.m_projectileAccuracy)}" +
                $"/{ServerConfig.Num(atk.m_projectileAccuracyMin)} " +
                $"速さ={ServerConfig.Num(atk.m_projectileVel)}/{ServerConfig.Num(atk.m_projectileVelMin)} " +
                $"AI射程={ServerConfig.Num(sh.m_aiAttackRange)} 連投={atk.m_projectileBursts}");

            // 控えた元の値から計算して代入する（何回当てても同じ。差し替えで Tuned の印が空になっても重ならない）
            atk.m_projectileAccuracy = global::Everheim.Orig.Get(global::Everheim.Orig.Key(throwItem, "attack.m_projectileAccuracy"), atk.m_projectileAccuracy) * spread;
            atk.m_projectileAccuracyMin = global::Everheim.Orig.Get(global::Everheim.Orig.Key(throwItem, "attack.m_projectileAccuracyMin"), atk.m_projectileAccuracyMin) * spread;
            atk.m_projectileVel = global::Everheim.Orig.Get(global::Everheim.Orig.Key(throwItem, "attack.m_projectileVel"), atk.m_projectileVel) * velM;
            atk.m_projectileVelMin = global::Everheim.Orig.Get(global::Everheim.Orig.Key(throwItem, "attack.m_projectileVelMin"), atk.m_projectileVelMin) * velM;
            sh.m_aiAttackRange = global::Everheim.Orig.Get(global::Everheim.Orig.Key(throwItem, "shared.m_aiAttackRange"), sh.m_aiAttackRange) * rangeM;
            // 🔴 連投はここでは付けない。三連投は間隔の長い別の技（BuildVolley）にする（2026-11-14 作者）。

            Plugin.Log.LogInfo(
                $"[Everheim] {label}/投石 変更後: ブレ={ServerConfig.Num(atk.m_projectileAccuracy)}" +
                $"/{ServerConfig.Num(atk.m_projectileAccuracyMin)} " +
                $"速さ={ServerConfig.Num(atk.m_projectileVel)}/{ServerConfig.Num(atk.m_projectileVelMin)} " +
                $"AI射程={ServerConfig.Num(sh.m_aiAttackRange)} 連投={atk.m_projectileBursts} 速さの乱数={atk.m_randomVelocity} 打ち出し角={atk.m_launchAngle} 重力={atk.m_attackProjectile?.GetComponent<Projectile>()?.m_gravity}");
        }

        /// <summary>
        /// 投石を複製して、たまにしか出さない「三連投」を作る（2026-11-14 作者「三連投は、たまにしか出さない技にしよう」）。
        /// 作り直した後の投石（精度・速さ・射程）を元にするので TuneThrow の後に呼ぶ。弾は同じなので、放物線と先読み（AimThrow）もそのまま効く。
        /// 🔴 3体は投石の元 prefab を共有しているので、複製は1つだけ作って使い回す（BuildCombo と同じ罠・2026-10-30）。
        /// </summary>
        private static void BuildVolley(Humanoid hum, string label)
        {
            int bursts = ServerConfig.GetInt("trBursts", TrollCombatConfig.ThrowBursts.Value);
            if (bursts <= 1)
                return;

            Humanoid.ItemSet set;
            GameObject src = TrollCombat.FindByAnim(hum, "throw", out set);
            if (src == null)
                return;
            // 🔴 元の投石ごとに名前を分ける（同名の複製が ObjectDB に2つ並ぶと m_itemByHash.Add が落ちる・2026-10-30）。
            string name = TrollCombat.VolleyItem + "_" + src.name;
            if (BossFights.FindItem(hum, name) != null || InSet(set, name))
                return;

            GameObject made;
            if (!Volleys.TryGetValue(src, out made) || made == null)
            {
                GameObject clone = BossFights.Clone(src, name);
                ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(clone);
                Attack atk = BossFights.AttackOf(clone);
                if (sh == null || atk == null)
                    return;

                float burstInt = ServerConfig.GetFloat("trBurstInt", TrollCombatConfig.ThrowBurstInterval.Value);
                float ivMul = ServerConfig.GetFloat("trVolInt", TrollCombatConfig.VolleyIntervalMultiplier.Value);
                atk.m_projectileBursts = bursts;
                atk.m_burstInterval = burstInt;
                atk.m_attackChainLevels = 0;
                sh.m_aiAttackInterval = sh.m_aiAttackInterval * ivMul;
                sh.m_name = TrollCombat.VolleyName;

                BossFights.RegisterInObjectDB(clone);
                Volleys[src] = clone;
                made = clone;
                Plugin.Log.LogInfo(
                    $"[Everheim] {label}: 三連投を作った（{bursts}発・{ServerConfig.Num(burstInt)}秒おき・" +
                    $"間隔 {ServerConfig.Num(sh.m_aiAttackInterval)}秒＝ふつうの投石の x{ServerConfig.Num(ivMul)}・元 '{src.name}'）。ふつうの投石は1発。");
            }
            Give(hum, set, made);
        }

        /// <summary>投石の元 prefab → その三連投の複製。元が同じトロルどうしで共有する（上の BuildVolley）。</summary>
        private static readonly Dictionary<GameObject, GameObject> Volleys = new Dictionary<GameObject, GameObject>();

        /// <summary>
        /// 近接だけを複製して「間隔の短い版」を作る。
        /// 🔴 **投石は複製しない。** 遠距離で畳みかけられると避けようがない。
        /// </summary>
        private static void BuildCombo(Humanoid hum, string label)
        {
            int minStars = TrollCombat.ComboMinStars;
            if (minStars <= 0)
                return;

            float mul = ServerConfig.GetFloat("trComboInt", TrollCombatConfig.ComboIntervalMultiplier.Value);

            // 🔴 アイテム名ではなく**アニメーション名**で探す。
            //    `punch`=殴り / `attack`=叩きつけ / `swing_logv`=丸太の縦振り / `swing_logh`=横薙ぎ。
            //    🔴 `throw`（投石）は入れない。**遠距離で畳みかけられると避けようがない。**
            string[] meleeAnims = { "punch", "attack", "swing_logv", "swing_logh" };
            int made = 0, shared = 0;

            for (int i = 0; i < meleeAnims.Length; i++)
            {
                Humanoid.ItemSet set;
                GameObject src = TrollCombat.FindByAnim(hum, meleeAnims[i], out set);
                if (src == null)
                    continue;

                string name = TrollCombat.ComboPrefix + meleeAnims[i];
                if (BossFights.FindItem(hum, name) != null || InSet(set, name))
                    continue;

                // 🔴 3体は攻撃の元 prefab を共有している。元ごとに複製を1つだけ作って使い回す
                //    （体ごとに作ると同名の複製が3つ ObjectDB に並び、UpdateRegisters の m_itemByHash.Add が同名で落ちる・2026-10-30）
                GameObject made1;
                if (Combos.TryGetValue(src, out made1) && made1 != null)
                {
                    Give(hum, set, made1);
                    made++;
                    shared++;
                    continue;
                }

                GameObject clone = BossFights.Clone(src, name);
                ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(clone);
                Attack atk = BossFights.AttackOf(clone);
                if (sh == null || atk == null)
                    continue;

                // 🔴 チェインは使わない（`punch0` を鳴らして無反応になるため・[V-074]）。
                atk.m_attackChainLevels = 0;
                atk.m_attackRandomAnimations = 0;

                sh.m_aiAttackInterval = Mathf.Max(0.3f, sh.m_aiAttackInterval * mul);
                sh.m_name = "$everheim_troll_combo";

                Combos[src] = clone;
                BossFights.RegisterInObjectDB(clone);
                Give(hum, set, clone);
                made++;
            }

            if (made > 0)
                Plugin.Log.LogInfo(
                    $"[Everheim] {label}: 畳みかけを {made} 本作った（星 {minStars} 以上の個体だけが使う。" +
                    $"間隔 x{ServerConfig.Num(mul)}）。" +
                    (shared > 0 ? $"うち {shared} 本は別のトロルと同じ複製を共有。" : ""));
        }

        /// <summary>攻撃の元 prefab → その畳みかけの複製。3体で共有する（上の BuildCombo）。</summary>
        private static readonly Dictionary<GameObject, GameObject> Combos = new Dictionary<GameObject, GameObject>();

        /// <summary>
        /// 元の攻撃と同じ所に足す。`m_randomSets` の中にあった元なら同じセットへ
        /// （`MergeSets = false` で素手のトロルに丸太の畳みかけが付かないように）。
        /// </summary>
        private static void Give(Humanoid hum, Humanoid.ItemSet set, GameObject item)
        {
            if (set == null)
            {
                BossFights.Append(hum, item);
                return;
            }
            var list = new List<GameObject>(set.m_items ?? new GameObject[0]);
            int at = item == null ? -1 : list.FindIndex(g => g != null && g.name == item.name);
            if (at >= 0) list[at] = item; else list.Add(item);   // 同じ名前があれば置き換える（何回当てても1つ）
            set.m_items = list.ToArray();
        }

        private static bool InSet(Humanoid.ItemSet set, string name)
        {
            if (set == null || set.m_items == null)
                return false;
            for (int i = 0; i < set.m_items.Length; i++)
                if (set.m_items[i] != null && string.Equals(set.m_items[i].name, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
    }

    [HarmonyPatch(typeof(Projectile), nameof(Projectile.Setup))]
    public static class Projectile_Setup_TrollThrow
    {
        private static void Postfix(Projectile __instance)
        {
            try { TrollCombat.AimThrow(__instance); }
            catch (Exception e) { FirstN.Log("troll_arc_err", 3, "[Everheim] 投石の狙いで落ちた: " + e.Message); }
        }
    }

    /// <summary>
    /// 🔴 **技を振るたびに、その技の次の間隔をばらつかせる。**
    ///
    /// バニラの選び方は「間隔が明けた技から等確率」なので、技の間隔と動きの長さが固定だと、並びも固定になる。
    /// 素手のトロルの「殴り3回の後に叩きつけ」も、丸太の間合いの「投石が3手に1回」も同じ理由。
    /// `Attack.Start` が今の時刻を入れた `m_lastAttackTime` をずらすだけなので、選び方と門には触らない。
    /// </summary>
    [HarmonyPatch(typeof(MonsterAI), "DoAttack")]
    public static class MonsterAI_DoAttack_TrollJitter
    {
        private static void Postfix(MonsterAI __instance, bool __result)
        {
            if (!__result || ServerConfig.GetInt("trEnabled", TrollCombatConfig.Enabled.Value ? 1 : 0) != 1)
                return;
            Humanoid hum = __instance.GetComponent<Humanoid>();
            if (hum == null)
                return;
            string who = Utils.GetPrefabName(hum.gameObject);
            if (!TrollCombat.IsTroll(who))
                return;
            ItemDrop.ItemData item = hum.GetCurrentWeapon();
            if (item == null || item.m_shared == null)
                return;

            float min = ServerConfig.GetFloat("trJitMin", TrollCombatConfig.IntervalJitterMin.Value);
            float max = ServerConfig.GetFloat("trJitMax", TrollCombatConfig.IntervalJitterMax.Value);
            item.m_lastAttackTime += item.m_shared.m_aiAttackInterval * (UnityEngine.Random.Range(min, max) - 1f);
        }
    }

    /// <summary>
    /// 🔴 **三連投を出会い頭に撃たせない。**
    /// 持ち物の `m_lastAttackTime` は一度も使っていないと 0 なので、バニラの判定（`Time.time - m_lastAttackTime > m_aiAttackInterval`）を
    /// 最初から通ってしまい、ほかの技と同じ確率で選ばれる。初めて選ばれかけたときに「間隔の (1 - VolleyFirstDelay) だけ前に使った」ことにして断る。
    /// </summary>
    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.CanUseAttack))]
    public static class BaseAI_CanUseAttack_TrollVolleyFirst
    {
        private static void Postfix(ItemDrop.ItemData item, ref bool __result)
        {
            if (!__result || item == null || item.m_shared == null || item.m_shared.m_name != TrollCombat.VolleyName)
                return;
            if (item.m_lastAttackTime != 0f)
                return;
            float first = ServerConfig.GetFloat("trVolFirst", TrollCombatConfig.VolleyFirstDelay.Value);
            if (first <= 0f)
                return;
            item.m_lastAttackTime = Time.time - item.m_shared.m_aiAttackInterval * (1f - first);
            __result = false;
        }
    }

    /// <summary>
    /// 🔴 **星が足りない個体には畳みかけを使わせない。**
    ///
    /// 作者の案「連携攻撃の頻度は星の数で決まる」の門。
    /// `BaseAI::CanUseAttack(ItemData)` はバニラが**攻撃を選ぶたびに**呼ぶので、ここが正しい場所。
    /// （バニラ自身も `m_aiInDungeonOnly` や `m_aiMinHealthPercentage` を同じ場所で見ている）
    /// </summary>
    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.CanUseAttack))]
    public static class BaseAI_CanUseAttack_ComboGate
    {
        private static void Postfix(Character ___m_character, ItemDrop.ItemData item, ref bool __result)
        {
            if (!__result)
                return;   // バニラが既に断っているなら触らない
            if (TrollCombat.ComboMinStars <= 0)
                return;
            if (___m_character == null || item == null || item.m_shared == null)
                return;

            // 畳みかけ用かどうかは名前で見る（`ItemData` に印を付ける場所が無いため）。
            if (item.m_shared.m_name != "$everheim_troll_combo")
                return;

            // 🔴 `GetLevel()` は「星の数 + 1」。星0 なら 1 が返る。
            int stars = Mathf.Max(0, ___m_character.GetLevel() - 1);
            if (stars < TrollCombat.ComboMinStars)
                __result = false;
        }
    }

    /// <summary>
    /// 🔴 **近い間合いでは素手の技（殴り・叩きつけ・蹴り）を使わせる**（2026-11-20）。
    ///
    /// 作者の言葉:「トロルの近接が丸太だけになっているのも直したい。たしか、素手のモーション結構あったよね？追加した蹴りだったり」
    ///
    /// バニラの `Humanoid.EquipBestWeapon` は「今の距離で届く技」からしか選ばない。丸太は届く距離が 9〜10m、素手は 4.5〜5m なので、
    /// 近づいてくるトロルは 9m 前後で丸太を構え、その射程で止まって振る（`MonsterAI` は構えた技の射程の内側で止まる）。素手の間合いまで寄らない。
    /// ⇒ 丸太を選んだ後に、近い間合いなら UnarmedCloseChance、それより遠ければ UnarmedMidChance で、使える素手の技へ替える
    ///   （遠くで素手を構えると、その射程まで踏み込んでくる）。投石・はめ対策の投げを選んだときは触らない。
    /// </summary>
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.EquipBestWeapon))]
    public static class Humanoid_EquipBestWeapon_TrollUnarmed
    {
        private static readonly string[] Trolls = { "Troll", "Troll_sleeping", "Troll_Summoned" };
        private static readonly List<ItemDrop.ItemData> Pick = new List<ItemDrop.ItemData>();

        /// <summary>素手を選んだトロル → その技を保つ期限。バニラは1秒ごとに選び直し、近づく途中で丸太へ戻してしまうため、振るまで保つ。</summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Humanoid, Hold> Holds = new System.Runtime.CompilerServices.ConditionalWeakTable<Humanoid, Hold>();
        private sealed class Hold { public ItemDrop.ItemData Item; public float Until; }
        private const float HoldSec = 4f;

        /// <summary>この技を振るまで（最大 sec 秒）保つ。丸太の連撃（TrollTempo）からも使う。</summary>
        internal static void SetHold(Humanoid h, ItemDrop.ItemData item, float sec)
        {
            Hold hold = Holds.GetOrCreateValue(h);
            hold.Item = item;
            hold.Until = Time.time + sec;
        }

        private static bool Holding(Humanoid h, ItemDrop.ItemData cur) =>
            Holds.TryGetValue(h, out Hold x) && x.Item != null && x.Item == cur && Time.time < x.Until;

        /// <summary>素手を保っている間は、バニラの選び直しを飛ばす。振った（間隔が始まった）・使えなくなった・期限が来たら手放す。</summary>
        [HarmonyPriority(Priority.High)]
        private static bool Prefix(Humanoid __instance)
        {
            try
            {
                if (__instance == null || !Holds.TryGetValue(__instance, out Hold h) || h.Item == null) return true;
                ItemDrop.ItemData cur = __instance.GetCurrentWeapon();
                BaseAI ai = __instance.GetBaseAI();
                bool keep = Time.time < h.Until && cur == h.Item && ai != null && ai.CanUseAttack(cur)
                            && Time.time - cur.m_lastAttackTime >= cur.m_shared.m_aiAttackInterval;
                if (keep) return false;
                h.Item = null;
            }
            catch { }
            return true;
        }

        private static bool IsUnarmed(ItemDrop.ItemData it)
        {
            Attack a = it?.m_shared?.m_attack;
            if (a == null || a.m_attackType == Attack.AttackType.Projectile) return false;
            string an = a.m_attackAnimation ?? "";
            return an == "punch" || an == "attack" || an == "everheim_troll_kick";
        }

        private static bool IsLog(ItemDrop.ItemData it)
        {
            string an = it?.m_shared?.m_attack?.m_attackAnimation ?? "";
            return an == "swing_logv" || an == "swing_logh";
        }

        [HarmonyPriority(Priority.Low)]
        private static void Postfix(Humanoid __instance, Character targetCreature)
        {
            try
            {
                if (TrollCombatConfig.Enabled == null || ServerConfig.GetInt("trEnabled", TrollCombatConfig.Enabled.Value ? 1 : 0) != 1) return;
                if (__instance == null || targetCreature == null || __instance.InAttack()) return;
                if (Array.IndexOf(Trolls, Utils.GetPrefabName(__instance.gameObject)) < 0) return;
                ItemDrop.ItemData cur = __instance.GetCurrentWeapon();
                if (!IsLog(cur)) return;
                if (Holding(__instance, cur)) return;   // 丸太の連撃で構え直した丸太は、素手へ替えない（前置きが false でも後置きは走る）

                BaseAI ai = __instance.GetBaseAI();
                if (ai == null) return;
                float dist = Vector3.Distance(targetCreature.transform.position, __instance.transform.position) - targetCreature.GetRadius();
                float close = ServerConfig.GetFloat("trUnClose", TrollCombatConfig.UnarmedCloseRange.Value);
                float p = dist <= close
                    ? ServerConfig.GetFloat("trUnCloseP", TrollCombatConfig.UnarmedCloseChance.Value)
                    : ServerConfig.GetFloat("trUnMidP", TrollCombatConfig.UnarmedMidChance.Value);
                if (p <= 0f || UnityEngine.Random.value >= p) return;

                float now = Time.time;
                Pick.Clear();
                foreach (ItemDrop.ItemData it in __instance.GetInventory().GetAllItems())
                {
                    if (!IsUnarmed(it) || !it.IsWeapon() || !ai.CanUseAttack(it)) continue;
                    if (now - it.m_lastAttackTime < it.m_shared.m_aiAttackInterval) continue;
                    if (dist < it.m_shared.m_aiAttackRangeMin) continue;
                    Pick.Add(it);
                }
                if (Pick.Count == 0) return;
                ItemDrop.ItemData use = Pick[UnityEngine.Random.Range(0, Pick.Count)];
                __instance.EquipItem(use, true);
                Hold hold = Holds.GetOrCreateValue(__instance);
                hold.Item = use;
                hold.Until = now + HoldSec;
                FirstN.Log("tr_unarmed", 10, $"[Everheim/トロル] 丸太 → 素手（{use.m_shared.m_attack.m_attackAnimation}・{dist:0.0}m）");
            }
            catch (Exception e) { FirstN.Log("tr_unarmed_err", 3, $"[Everheim/トロル] 素手への切り替えで落ちた: {e.Message}"); }
        }
    }
}
