using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// **大骨（ボーンマス）の企画の残り**（[V-269] の作者の答え・2026-10-21 に実装）。
    ///
    /// | 技 | 中身 | 器 |
    /// |---|---|---|
    /// | 攻撃 ×2.0（[V-165追記]） | バニラのひっかき（打80/毒50）と毒まき（毒130）を倍にする | prefab の値（控えたバニラ値 × 倍率） |
    /// | 咆哮 | HP 5割を切った瞬間に1回必ず吐く（第2段階の合図）。以後は第2段階の単独の技 | 焼いた動き `everheim_bonemass_roar`（`.motion` が足す）を Area 攻撃にする |
    /// | 投擲 | 移動先を読んで投げる。当たれば 50・足 −20%。落ちた所に近接スケルトン 3〜4体。第2段階はドラウグルの近接1・弓1、間隔を大きく縮める | バニラの召喚の投げ（`Throw_blob`）を複製して差し替える |
    /// | 毒まき・第2段階 | 範囲 ×3・ダメージ約 1/3・動き 2倍の長さ・霧の濃さと持続 ×3。第2段階だけ | バニラの `Puke` を速さ 0.5 で鳴らすステート（`.motion` が足す）に、毒霧を複製して大きくしたものを持たせる |
    /// | 両腕の叩きつけ 2本 | 焼いた動き2本。数値は `.motion` に書く（このファイルは触らない） | `docs/research/motion_bonemass_slam/` |
    ///
    /// 🔴 `.motion` が足す技（咆哮・毒まき）は `MotionPack` の `ZNetScene.Awake` の後置きが作る。
    ///    ここはそれより後に走る必要があるので `HarmonyPriority(Priority.Last)` を付ける。
    /// 🔴 prefab は世界に入り直しても同じ物が使い回される。倍率は「控えたバニラ値 × 倍率」で当て、重ねない（`BossHealth` と同じ）。
    /// </summary>
    internal static class BonemassConfig
    {
        public const string Section = "99_Bonemass";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> AttackMultiplier;
        public static ConfigEntry<float> Phase2Health;

        public static ConfigEntry<float> RoarRange;
        public static ConfigEntry<string> RoarSound;
        public static ConfigEntry<float> RoarHalfAngle;
        public static ConfigEntry<float> RoarSlow;
        public static ConfigEntry<float> RoarSlowDuration;

        public static ConfigEntry<float> ThrowDamage;
        public static ConfigEntry<float> ThrowSlow;
        public static ConfigEntry<float> ThrowSlowDuration;
        public static ConfigEntry<float> ThrowInterval1;
        public static ConfigEntry<float> ThrowInterval2;
        public static ConfigEntry<float> ThrowRange;
        public static ConfigEntry<bool> ThrowLead;
        public static ConfigEntry<string> Minions1;
        public static ConfigEntry<int> Minions1Min;
        public static ConfigEntry<int> Minions1Max;
        public static ConfigEntry<string> Minions2;
        public static ConfigEntry<int> MinionMaxStars;
        public static ConfigEntry<int> MinionCap;
        public static ConfigEntry<bool> KeepVanillaThrow;
        public static ConfigEntry<float> SlamTurn;
        public static readonly ConfigEntry<string>[] ComboSets = new ConfigEntry<string>[6];
        public static ConfigEntry<float> SlamLungeSpeed;
        public static ConfigEntry<float> SlamLungeStop;

        public static ConfigEntry<bool> SlamPoison;
        public static ConfigEntry<float> SlamPoisonRadius;
        public static ConfigEntry<float> SlamPoisonDuration;
        public static ConfigEntry<float> SlamPoisonDamage;

        public static ConfigEntry<float> PukeRadius;
        public static ConfigEntry<float> PukeDamage;
        public static ConfigEntry<float> PukeDensity;
        public static ConfigEntry<float> PukeDuration;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "大骨（ボーンマス）の攻撃 ×2.0・咆哮・投擲・毒まきの第2段階（[V-269]・[V-165追記]）。");

            AttackMultiplier = config.Bind(Section, "AttackMultiplier", 2.5f,
                new ConfigDescription("バニラのひっかき・毒まきのダメージ倍率（[V-165追記] の決裁は 2.0・2026-11-27 に 2.5 へ＝沼の段飛ばしの後始末）。🔴 `.motion` で足した技（遅いひっかき・叩きつけ）は `.motion` に書いた値のまま。",
                    new AcceptableValueRange<float>(0.1f, 10f)));

            Phase2Health = config.Bind(Section, "Phase2Health", 0.5f,
                new ConfigDescription("体力がこの割合を切ったら第2段階（0.5 = 5割）。切った瞬間に咆哮を1回必ず吐く。",
                    new AcceptableValueRange<float>(0.05f, 1f)));

            // 咆哮（2026-10-22 作者「プレイヤーに向いてから前方半径45°距離は結構遠くまで」「食らうとダメージはないけど、強い移動速度低下に
            // かかる。私の想定では-40%」）。前は体の周りの球（内側 6m・外側の輪 14m・打10・押し出しあり）だった。
            // 🔴 前の項目（RoarInnerRadius・RoarOuterRadius・RoarStrongSlow など）は使わない。cfg に残っていても読まれない
            RoarRange = config.Bind(Section, "RoarConeRange", 20f,
                new ConfigDescription("咆哮が届く距離 m（前方の扇）。🔴 咆哮を撃ち始める距離もこれ。「結構遠くまで」から推奨で決めた値。", new AcceptableValueRange<float>(2f, 80f)));
            RoarHalfAngle = config.Bind(Section, "RoarConeHalfAngle", 45f,
                new ConfigDescription("咆哮の扇の広さ: 正面から左右へ何度まで（45 = 正面 ±45°・全体で 90°）。", new AcceptableValueRange<float>(5f, 180f)));
            RoarSlow = config.Bind(Section, "RoarSlow", 0.40f,
                new ConfigDescription("咆哮の弱体: 移動速度の低下率（0.40 = −40%）。ダメージは無し。", new AcceptableValueRange<float>(0f, 0.9f)));
            // 🔴 2026-11-10 作者「咆哮はバニラでボスが出現するときの音でいいよ。既存アセットの流用を目指そう。」
            //    前は大骨の警戒の声（MonsterAI.m_wakeupEffects = sfx_Bonemass_alert）を鳴らしていた
            RoarSound = config.Bind(Section, "RoarSound", "sfx_spawn",
                "咆哮の瞬間に鳴らすバニラの音のプレハブ名（カンマ区切り）。読み込み済みの大骨の祭壇があれば、その「ボスが出た」効果（OfferingBowl.m_spawnBossDoneffects）の音を先に使う。" +
                "どちらも無ければ大骨の警戒の声（前の音）。空にすると警戒の声に戻る。");
            RoarSlowDuration = config.Bind(Section, "RoarSlowDuration", 8f,
                new ConfigDescription("咆哮の弱体の持続秒。", new AcceptableValueRange<float>(1f, 60f)));

            // 投擲（作者の答え: 当たれば 50・移動速度 −20%・近接スケルトン 3〜4体・第2段階はドラウグルの近接1と弓1・星の上限 3）
            ThrowDamage = config.Bind(Section, "ThrowDamage", 50f,
                new ConfigDescription("投擲が当たったときの打撃ダメージ（作者の答え 50。攻撃 ×2.0 は掛けない）。", new AcceptableValueRange<float>(0f, 500f)));
            ThrowSlow = config.Bind(Section, "ThrowSlow", 0.2f,
                new ConfigDescription("投擲が当たった相手の移動速度の低下率（0.2 = −20%）。", new AcceptableValueRange<float>(0f, 0.9f)));
            ThrowSlowDuration = config.Bind(Section, "ThrowSlowDuration", 6f,
                new ConfigDescription("投擲の足止めの持続秒。", new AcceptableValueRange<float>(1f, 60f)));
            ThrowInterval1 = config.Bind(Section, "ThrowInterval", 25f,
                new ConfigDescription("第1段階の投擲の間隔（秒）。バニラの召喚の投げは 50秒。", new AcceptableValueRange<float>(3f, 300f)));
            ThrowInterval2 = config.Bind(Section, "ThrowIntervalPhase2", 10f,
                new ConfigDescription("第2段階の投擲の間隔（秒）。「第2段階では投擲を出す確率を大きく上げる」をこれで出す。", new AcceptableValueRange<float>(3f, 300f)));
            ThrowRange = config.Bind(Section, "ThrowRange", 25f,
                new ConfigDescription("投擲を撃ち始める距離 m。", new AcceptableValueRange<float>(5f, 60f)));
            ThrowLead = config.Bind(Section, "ThrowLead", true,
                "投擲を、相手の今の速さから読んだ移動先へ投げる（false ならバニラの投げ方のまま）。");
            Minions1 = config.Bind(Section, "Minions", "Skeleton",
                "第1段階で投擲の落ちた所に出す敵（prefab 名のカンマ区切り。数は MinionsMin〜MinionsMax の間でこの並びを繰り返す）。");
            Minions1Min = config.Bind(Section, "MinionsMin", 3,
                new ConfigDescription("第1段階で1回に出す数の下限。", new AcceptableValueRange<int>(0, 10)));
            Minions1Max = config.Bind(Section, "MinionsMax", 4,
                new ConfigDescription("第1段階で1回に出す数の上限。", new AcceptableValueRange<int>(0, 10)));
            Minions2 = config.Bind(Section, "MinionsPhase2", "Draugr,Draugr_Ranged",
                "第2段階で1回に出す敵（prefab 名のカンマ区切り。書いた分を1体ずつ出す）。");
            MinionMaxStars = config.Bind(Section, "MinionMaxStars", 3,
                new ConfigDescription("出す敵の星の上限（作者の答え 3）。星は世界の星の抽選（40_CreatureLevels）で振って、ここで頭を押さえる。", new AcceptableValueRange<int>(0, 5)));
            MinionCap = config.Bind(Section, "MinionCap", 12,
                new ConfigDescription("投擲で出した敵が、落ちた所から 50m 以内に生きている数の上限。超える分は出さない（第2段階で間隔を縮めた分、湧きすぎないように）。", new AcceptableValueRange<int>(1, 60)));
            KeepVanillaThrow = config.Bind(Section, "KeepVanillaThrow", false,
                "バニラの召喚の投げ（スライム・ウーザー・スケルトンを出す）も残す。既定は外して、この投擲に置き換える。");
            // 両腕の叩きつけの追従（2026-10-22 作者「プレイヤーをついじゅうするって方が正しい？」→ 推奨で「組んだ拳を地面へ」と両方やる）
            SlamTurn = config.Bind(Section, "SlamTurnFactor", 2f,
                new ConfigDescription("両腕の叩きつけ（a・b）の最中に相手の方へ回る速さの倍率（Attack.m_speedFactorRotation）。回るのは当たりの 0.30秒前（Stop）まで。前は 1（ひっかきから写した値）。", new AcceptableValueRange<float>(0f, 5f)));
            // 連携（第2段階だけ・間隔は Profile.Cooldown の 20秒）。並びは作者の答えの①②③⑤⑥⑦（④は選ばれなかった）
            string[] sets =
            {
                "Everheim_bonemass_slow_claw_a,Everheim_bonemass_slam_a",                                // ① 遅いひっかき a → 叩きつけ a
                "Everheim_bonemass_slow_claw_c,Everheim_bonemass_throw",                                 // ② 遅いひっかき c → 投擲
                "Everheim_bonemass_roar,Everheim_bonemass_slam_b",                                       // ③ 咆哮 → 叩きつけ b
                "Everheim_bonemass_slow_claw_a,Everheim_bonemass_slow_claw_c,Everheim_bonemass_slam_b",  // ⑤ 遅いひっかき a → c → 叩きつけ b
                "Everheim_bonemass_roar,Everheim_bonemass_throw",                                        // ⑥ 咆哮 → 投擲
                "Everheim_bonemass_throw,Everheim_bonemass_puke_slow",                                   // ⑦ 投擲 → 毒まき第2段階
            };
            // 🔴 2026-11-10 作者「連携はいったん捨てるか。」→ 消さずに、既定を空にして出ないようにした（上の sets が前の値。戻すときは cfg に書き戻す）。
            //    cfg に前の既定のまま残っている欄は空にする（手で変えた値には触らない）。段階の合図（咆哮）は連携と別の仕組みなので残る
            for (int i = 0; i < sets.Length; i++)
            {
                ComboSets[i] = config.Bind(Section, $"ComboSet{i + 1}", "",
                    $"連携の第{i + 1}セット（技のゲーム内部の名前をカンマで区切る・空なら使わない）。第2段階でだけ、ランダムに1本選んで撃つ。" +
                    $"2026-11-10 に連携を外した（前の値: {sets[i]}）。");
                if (ComboSets[i].Value == sets[i]) ComboSets[i].Value = "";
            }
            SlamLungeSpeed = config.Bind(Section, "SlamLungeSpeed", 6f,
                new ConfigDescription("両腕の叩きつけの溜めの間に、相手へ踏み込む速さ m/s（0 で踏み込まない）。AI は 8.5m で叩きつけを選ぶが、組んだ拳は体の 2.5m 前に落ちるので、溜めの間に寄る。止まるのは当たりの 0.30秒前（Stop）。", new AcceptableValueRange<float>(0f, 12f)));
            SlamLungeStop = config.Bind(Section, "SlamLungeStop", 2.5f,
                new ConfigDescription("踏み込みを止める距離 m（大骨の中心から相手の体の縁まで）。組んだ拳が落ちる所（体の前 約2.5m）に合わせた。", new AcceptableValueRange<float>(0f, 10f)));

            // 叩きつけの毒のエリア（2026-11-10 作者「叩きつけした周辺に毒のエリア出したい。」）。
            // 大きさ・時間・強さは推奨で決めた（作者未決裁）: バニラの毒まきの毒霧（bonemass_aoe・半径 9m・15秒・1秒ごと）を基準に、
            // 半径 0.4倍（3.6m＝叩きつけの当たりの円 3.5m とほぼ同じ）・持続 0.5倍（7.5秒）・強さは今の毒まきの 1/3（第2段階の毒まきと同じ）
            SlamPoison = config.Bind(Section, "SlamPoison", true,
                "両腕の叩きつけ（a・b）が地面を叩いた所に、毒のエリア（バニラの毒まきの毒霧を小さくしたもの）を出す。");
            SlamPoisonRadius = config.Bind(Section, "SlamPoisonRadius", 0.4f,
                new ConfigDescription("毒のエリアの半径の倍率（バニラの毒まきの毒霧 9m に対して。0.4 = 3.6m）。", new AcceptableValueRange<float>(0.1f, 2f)));
            SlamPoisonDuration = config.Bind(Section, "SlamPoisonDuration", 0.5f,
                new ConfigDescription("毒のエリアの持続の倍率（バニラの毒まきの毒霧 15秒 に対して。0.5 = 7.5秒）。", new AcceptableValueRange<float>(0.1f, 3f)));
            SlamPoisonDamage = config.Bind(Section, "SlamPoisonDamage", 1f / 3f,
                new ConfigDescription("毒のエリアの毒の強さの倍率（攻撃 ×2.0 を掛けた後のバニラの毒まきに対して。1/3 ＝ 第2段階の毒まきと同じ）。", new AcceptableValueRange<float>(0.05f, 2f)));

            // 毒まき・第2段階（作者の答え: 範囲 3倍・ダメージ約 1/3・動き 2倍の長さ・濃さと持続 3倍）
            PukeRadius = config.Bind(Section, "Phase2PukeRadius", 3f,
                new ConfigDescription("第2段階の毒まきの範囲の倍率（半径）。", new AcceptableValueRange<float>(1f, 6f)));
            PukeDamage = config.Bind(Section, "Phase2PukeDamage", 1f / 3f,
                new ConfigDescription("第2段階の毒まきのダメージの倍率（攻撃 ×2.0 を掛けた後の毒まきに対して。1/3 ＝ 約0.333）。", new AcceptableValueRange<float>(0.05f, 2f)));
            PukeDensity = config.Bind(Section, "Phase2PukeDensity", 3f,
                new ConfigDescription("第2段階の毒霧の濃さの倍率（同じ広さあたりの粒の数）。", new AcceptableValueRange<float>(1f, 6f)));
            PukeDuration = config.Bind(Section, "Phase2PukeDuration", 3f,
                new ConfigDescription("第2段階の毒霧の持続の倍率。", new AcceptableValueRange<float>(1f, 6f)));

            ServerConfig.Register("bmOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("bmAtk", () => ServerConfig.Num(AttackMultiplier.Value));
            ServerConfig.Register("bmHp", () => ServerConfig.Num(Phase2Health.Value));
            for (int i = 0; i < ComboSets.Length; i++) { int k = i; ServerConfig.Register($"bmSet{k + 1}", () => ComboSets[k].Value); }
            ServerConfig.Register("bmRRange", () => ServerConfig.Num(RoarRange.Value));
            ServerConfig.Register("bmRAngle", () => ServerConfig.Num(RoarHalfAngle.Value));
            ServerConfig.Register("bmTI1", () => ServerConfig.Num(ThrowInterval1.Value));
            ServerConfig.Register("bmTLead", () => ThrowLead.Value ? "1" : "0");
            ServerConfig.Register("bmMin1", () => Minions1.Value);
            ServerConfig.Register("bmMin1a", () => ServerConfig.Num(Minions1Min.Value));
            ServerConfig.Register("bmMin1b", () => ServerConfig.Num(Minions1Max.Value));
            ServerConfig.Register("bmMin2", () => Minions2.Value);
            ServerConfig.Register("bmMinSt", () => ServerConfig.Num(MinionMaxStars.Value));
            ServerConfig.Register("bmMinCap", () => ServerConfig.Num(MinionCap.Value));
        }

        public static bool On() { return Enabled != null && ServerConfig.GetInt("bmOn", Enabled.Value ? 1 : 0) == 1; }
        public static float Gate() { return ServerConfig.GetFloat("bmHp", Phase2Health.Value); }
        public static float RoarReach() { return ServerConfig.GetFloat("bmRRange", RoarRange.Value); }
        public static float RoarAngle() { return ServerConfig.GetFloat("bmRAngle", RoarHalfAngle.Value); }
    }

    internal static class BonemassFight
    {
        public const string Prefab = "Bonemass";
        public const string Punch = "bonemass_attack_punch";
        public const string Aoe = "bonemass_attack_aoe";
        public const string VanillaThrow = "bonemass_attack_throw";

        // `.motion` が足す技（MotionPack の MakeAttack は "Everheim_" + name で作る）
        public const string RoarItem = "Everheim_bonemass_roar";
        public const string RoarAnim = "everheim_bonemass_roar";
        public const string PukeItem = "Everheim_bonemass_puke_slow";
        public const string SlamA = "Everheim_bonemass_slam_a";
        public const string SlamB = "Everheim_bonemass_slam_b";
        /// <summary>叩きつけ2本の表示名の鍵（m_shared.m_name）。世界に入り直すと技は作り直されるが、鍵は同じ。</summary>
        internal static readonly HashSet<string> SlamNames = new HashSet<string>();
        private static readonly AccessTools.FieldRef<Humanoid, Attack> _curAttack = AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");

        /// <summary>
        /// 叩きつけの溜めの間、相手へ踏み込ませる（2026-10-22 作者「プレイヤーをついじゅうする」）。MonsterAI は技の最中に自分から歩かないので、
        /// AI の更新の後で体を相手へすべらせる。止めるのは ①相手の体の縁まで SlamLungeStop を切った ②Stop の合図（当たりの 0.30秒前）で技の歩く倍率が 0 になった（Humanoid.OnStopMoving）。
        /// </summary>
        public static void Lunge(MonsterAI ai, float dt)
        {
            Humanoid h = ai.GetComponent<Humanoid>();
            if (h == null || !h.InAttack()) return;
            ItemDrop.ItemData w = h.GetCurrentWeapon();
            if (w == null || w.m_shared == null || !SlamNames.Contains(w.m_shared.m_name)) return;
            Attack cur = _curAttack(h);
            Character tgt = ai.GetTargetCreature();
            Vector3 d = tgt != null ? tgt.transform.position - h.transform.position : Vector3.zero; d.y = 0f;
            float gap = tgt != null ? d.magnitude - tgt.GetRadius() : -1f;
            if (cur != _lungeAtk)
            {
                _lungeAtk = cur; _lungeDone = false;
                FirstN.Log("bm_lunge_go", 30, $"[Everheim/大骨] 叩きつけの踏み込み 始め: 相手の縁まで {ServerConfig.Num(gap)}m・歩く倍率 {ServerConfig.Num(cur != null ? cur.m_speedFactor : -1f)}・{w.m_shared.m_name}");
            }
            string why = cur == null ? "技が無い" : cur.m_speedFactor <= 0f ? "Stop の合図" : tgt == null ? "相手がいない" : gap <= BonemassConfig.SlamLungeStop.Value ? "届いた" : null;
            if (why != null)
            {
                h.SetMoveDir(Vector3.zero);
                if (!_lungeDone) { _lungeDone = true; FirstN.Log("bm_lunge_end", 30, $"[Everheim/大骨] 叩きつけの踏み込み 終わり（{why}）: 相手の縁まで {ServerConfig.Num(gap)}m"); }
                return;
            }
            // 🔴 歩かせる形（SetMoveDir＋歩く倍率）では、大骨の歩き出しの加速が遅く、溜めの間に 0.1〜1.5m しか寄れなかった（狙い 3〜6m・2026-10-22 の検査）。
            //    体を直接すべらせる（物理の MovePosition。地面への接地は本体の次の更新が直す）
            Rigidbody body = h.GetComponent<Rigidbody>();
            if (body == null) return;
            // 🔴 体の正面へだけ進む（2026-11-10 作者「叩きつけなんか横移動してない？」）。前は相手の方へまっすぐすべらせていたので、
            //    相手が正面から外れていると、体の向きは変わらないまま横へすべって見えた。向きは技の回る速さ（SlamTurnFactor）が相手へ合わせる。
            //    相手が正面から 60°より外なら進まない（回るのを待つ）
            Vector3 fwd = h.transform.forward; fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-4f) return;
            fwd.Normalize();
            float along = Vector3.Dot(d, fwd) - tgt.GetRadius();
            if (Vector3.Angle(fwd, d) > 60f) return;
            float step = UnityEngine.Mathf.Min(BonemassConfig.SlamLungeSpeed.Value * dt, along - BonemassConfig.SlamLungeStop.Value);
            if (step > 0f) body.MovePosition(body.position + fwd * step);
        }

        private static Attack _lungeAtk;
        private static bool _lungeDone;

        // ここで作る物
        public const string ThrowItem = "Everheim_bonemass_throw";
        public const string ThrowProj = "Everheim_bonemass_throw_projectile";
        public const string PukeProj = "Everheim_bonemass_aoe_phase2";
        public const string PukeCloud = "Everheim_bonemass_aoe_phase2_cloud";

        public const string RoarStrong = "Everheim_BmRoarStrong";
        public const string ThrowSlowSE = "Everheim_BmThrowSlow";
        public const string MinionKey = "everheim_bm_minion";

        public static int RoarHash { get { return RoarStrong.GetStableHashCode(); } }

        /// <summary>咆哮の声（大骨の起き上がりの声）。吼える瞬間（当たりの時刻）に鳴らす。溜めの頭で鳴らすと、溜め 1.5秒の間に声が終わってしまう。</summary>
        internal static EffectList RoarFx;

        /// <summary>連携（`Combo.cs`）が読む大骨の設定。段階の合図（咆哮）と、第2段階の連携6本。</summary>
        public static readonly ComboProfile Profile = new ComboProfile
        {
            Name = "大骨",
            Who = () => Prefab,
            Gate = () => BonemassConfig.Gate(),
            Cooldown = () => 20f,
            // 🔴 連携は6本（2026-10-22 作者「はでなれんけいこうげきはいらないかもね。その分、特殊な攻撃多いし,① 遅a→叩a,② 遅c→投擲,③ 咆哮→叩b」
            //    「⑤ 遅a→遅c→叩b,⑥ 咆哮→投擲,⑦ 投擲→毒まき2」「第2段階だけ」）。長老のような浮かせて掴む連携は持たない
            Sets = new Func<string>[]
            {
                () => ServerConfig.GetString("bmSet1", BonemassConfig.ComboSets[0].Value),
                () => ServerConfig.GetString("bmSet2", BonemassConfig.ComboSets[1].Value),
                () => ServerConfig.GetString("bmSet3", BonemassConfig.ComboSets[2].Value),
                () => ServerConfig.GetString("bmSet4", BonemassConfig.ComboSets[3].Value),
                () => ServerConfig.GetString("bmSet5", BonemassConfig.ComboSets[4].Value),
                () => ServerConfig.GetString("bmSet6", BonemassConfig.ComboSets[5].Value),
            },
            Opener = () => RoarItem,
            OpenedZdo = "everheim_bm_phase2",
            StepsSkipInterval = true,   // 連携の手は技ごとの間隔を待たない（咆哮・叩きつけなどの間隔の中で、持たせた手が打ち切り時間まで出ずに飛ばないように）
            StepTimeout = () => 6f,     // 大骨は歩きが遅く、共通の 3秒 では離れた相手へ寄る前に手が飛ぶ（6秒 で 11手中 3手が距離で飛んだ・2026-10-22 の戦わせる検査）
        };

        /// <summary>第2段階か（体力が Gate 以下）。</summary>
        public static bool Phase2(Character c)
        {
            if (c == null) return false;
            float max = c.GetMaxHealth();
            return max > 0f && c.GetHealth() / max <= BonemassConfig.Gate();
        }

        public static bool IsBonemass(Character c)
        {
            return c != null && c.name.StartsWith(Prefab, StringComparison.Ordinal) && !c.name.StartsWith("Bonemass_", StringComparison.Ordinal);
        }

        // ---- 弱体（SE）の登録 ----

        private static readonly List<KeyValuePair<ItemDrop.ItemData.SharedData, string>> _pending =
            new List<KeyValuePair<ItemDrop.ItemData.SharedData, string>>();

        public static void Register(ObjectDB db)
        {
            if (db == null || db.m_StatusEffects == null || !BonemassConfig.On()) return;
            bool haveS = false, haveT = false;
            Sprite icon = null;
            foreach (StatusEffect s in db.m_StatusEffects)
            {
                if (s == null) continue;
                if (s.name == RoarStrong) haveS = true;
                if (s.name == ThrowSlowSE) haveT = true;
                if (icon == null && s.name == "Wet" && s.m_icon != null) icon = s.m_icon;
            }
            if (haveS && haveT) return;

            float sSlow = BonemassConfig.RoarSlow.Value, sDur = BonemassConfig.RoarSlowDuration.Value;
            float tSlow = BonemassConfig.ThrowSlow.Value, tDur = BonemassConfig.ThrowSlowDuration.Value;
            if (!haveS) db.m_StatusEffects.Add(BossRoar.Make(RoarStrong, "大骨の咆哮", "腐臭に足がすくむ。", icon, sDur, -sSlow, 1f));
            if (!haveT) db.m_StatusEffects.Add(BossRoar.Make(ThrowSlowSE, "粘る骨の塊", "べたつく塊に足を取られる。", icon, tDur, -tSlow, 1f));

            var upd = AccessTools.Method(typeof(ObjectDB), "UpdateRegisters");
            if (upd != null)
            {
                try { upd.Invoke(db, null); }
                catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/大骨] ObjectDB.UpdateRegisters で例外: {e.Message}"); }
            }
            Plugin.Log.LogInfo($"[Everheim/大骨] 弱体を登録した: 咆哮（速度-{sSlow * 100f:0}% {sDur:0}s・ダメージ無し）/ 投擲（速度-{tSlow * 100f:0}% {tDur:0}s）");
        }

        /// <summary>ZNetScene.Awake の時点で SE が無かった（専用サーバー）技に、ObjectDB が揃った後で結び直す。</summary>
        public static void LateBind()
        {
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                StatusEffect se = BossRoar.FindSE(_pending[i].Value);
                if (se == null) continue;
                _pending[i].Key.m_attackStatusEffect = se;
                _pending[i].Key.m_attackStatusEffectChance = 1f;
                Plugin.Log.LogInfo($"[Everheim/大骨] 「{_pending[i].Value}」を技に結び直した（ObjectDB が揃った後）。");
                _pending.RemoveAt(i);
            }
        }

        private static void BindSE(ItemDrop.ItemData.SharedData sh, string seName)
        {
            StatusEffect se = BossRoar.FindSE(seName);
            if (se != null) { sh.m_attackStatusEffect = se; sh.m_attackStatusEffectChance = 1f; }
            else _pending.Add(new KeyValuePair<ItemDrop.ItemData.SharedData, string>(sh, seName));
        }

        // ---- 組み立て（ZNetScene.Awake の最後） ----

        // 複製した飛翔体（世界に入り直しても作り直さず、新しい ZNetScene に登録し直す）
        private static GameObject _throwProj, _pukeProj, _pukeCloud, _slamAoe;
        public const string SlamAoeName = "Everheim_bonemass_slam_aoe";
        public const string SlamAnimA = "everheim_bonemass_slam_a";
        public const string SlamAnimB = "everheim_bonemass_slam_b";
        private static float _slamPoison;

        /// <summary>叩きつけの毒のエリアを作る（バニラの毒まきの毒霧 bonemass_aoe を小さく・短くした写し）。</summary>
        private static string ArmSlamPoison(ZNetScene scene, Humanoid hum, float poisonNow)
        {
            if (!BonemassConfig.SlamPoison.Value) return "出さない（SlamPoison = false）";
            _slamPoison = Mathf.Round(poisonNow * BonemassConfig.SlamPoisonDamage.Value);
            if (_slamAoe == null)
            {
                Attack vatk = BossFights.AttackOf(BossFights.FindItem(hum, Aoe));
                if (vatk == null || vatk.m_attackProjectile == null || vatk.m_attackProjectile.GetComponentInChildren<Aoe>(true) == null)
                    return "（🔴 バニラの毒まきの毒霧が無い）";
                _slamAoe = BossFights.Clone(vatk.m_attackProjectile, SlamAoeName);
                foreach (Aoe a in _slamAoe.GetComponentsInChildren<Aoe>(true)) a.m_attachToCaster = false;
                Scale(_slamAoe, BonemassConfig.SlamPoisonRadius.Value, 1f, BonemassConfig.SlamPoisonDuration.Value, 1f);
            }
            RegisterPrefab(scene, _slamAoe);
            Aoe first = _slamAoe.GetComponentInChildren<Aoe>(true);
            return $"毒{ServerConfig.Num(_slamPoison)}（今の毒まき {ServerConfig.Num(poisonNow)} の x{ServerConfig.Num(BonemassConfig.SlamPoisonDamage.Value)}）・" +
                   $"半径 {ServerConfig.Num(first != null ? first.m_radius : 0f)}m・{ServerConfig.Num(first != null ? first.m_ttl : 0f)}秒";
        }

        private static readonly AccessTools.FieldRef<Attack, ItemDrop.ItemData> _atkWeapon = AccessTools.FieldRefAccess<Attack, ItemDrop.ItemData>("m_weapon");

        /// <summary>叩きつけが地面を叩いた瞬間（当たりの時刻）に、当たりの円の中心へ毒のエリアを出す。技を出した端末（大骨の受け持ち）だけで呼ばれる。</summary>
        internal static void SlamLanded(Attack atk, Humanoid boss)
        {
            if (_slamAoe == null || !BonemassConfig.SlamPoison.Value) return;
            Transform tr = boss.transform;
            Vector3 fwd = tr.forward; fwd.y = 0f; fwd.Normalize();
            Vector3 pos = tr.position + fwd * (atk.m_attackRange + atk.m_attackOffset);
            float ground;
            if (ZoneSystem.instance != null && ZoneSystem.instance.GetGroundHeight(pos, out ground)) pos.y = ground;
            GameObject go = UnityEngine.Object.Instantiate(_slamAoe, pos, Quaternion.LookRotation(fwd));
            var hit = new HitData();
            hit.m_damage.m_poison = _slamPoison;
            hit.SetAttacker(boss);
            IProjectile ip = go.GetComponent<IProjectile>();
            if (ip != null) ip.Setup(boss, Vector3.zero, 0f, hit, _atkWeapon(atk), null);
            FirstN.Log("bm_slam_poison", 20, $"[Everheim/大骨] 叩きつけの毒のエリアを出した: {atk.m_attackAnimation}・体の前 {ServerConfig.Num(atk.m_attackRange)}m・毒{ServerConfig.Num(_slamPoison)}");
        }

        /// <summary>控えたバニラのダメージ（prefab は使い回されるので、倍率を重ねないため）。</summary>
        [NoCarry] private static readonly Dictionary<ItemDrop.ItemData.SharedData, HitData.DamageTypes> _baseDamage =
            global::Everheim.Orig.Shared("Bonemass._baseDamage", () => new Dictionary<ItemDrop.ItemData.SharedData, HitData.DamageTypes>());

        private static HitData.DamageTypes Base(ItemDrop.ItemData.SharedData sh)
        {
            HitData.DamageTypes d;
            if (!_baseDamage.TryGetValue(sh, out d)) { d = sh.m_damages; _baseDamage[sh] = d; }
            return d;
        }

        public static void Build(ZNetScene scene)
        {
            if (!BonemassConfig.On() || scene == null) return;
            GameObject boss = scene.GetPrefab(Prefab);
            Humanoid hum = boss != null ? boss.GetComponent<Humanoid>() : null;
            if (hum == null) { Plugin.Log.LogWarning("[Everheim/大骨] Bonemass が見つからない。"); return; }

            float mul = BonemassConfig.AttackMultiplier.Value;
            float gate = BonemassConfig.Gate();
            var done = new List<string>();

            // ① 攻撃 ×2.0（バニラのひっかき・毒まき）
            foreach (string n in new[] { Punch, Aoe })
            {
                GameObject it = BossFights.FindItem(hum, n);
                ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(it);
                if (sh == null) { Plugin.Log.LogWarning($"[Everheim/大骨] {n} が無い。"); continue; }
                HitData.DamageTypes b = Base(sh);
                HitData.DamageTypes d = b;
                d.Modify(mul);
                sh.m_damages = d;
                done.Add($"{n} 打{ServerConfig.Num(b.m_blunt)}→{ServerConfig.Num(d.m_blunt)}/毒{ServerConfig.Num(b.m_poison)}→{ServerConfig.Num(d.m_poison)}");
            }

            // バニラの毒まきは第1段階だけ（第2段階は下の版に置き換える）
            ItemDrop.ItemData.SharedData aoeSh = BossFights.SharedOf(BossFights.FindItem(hum, Aoe));
            bool havePuke = Has(hum, PukeItem);
            if (aoeSh != null && havePuke) aoeSh.m_aiMinHealthPercentage = gate;

            // ② 咆哮
            int roars = ArmRoar(hum);

            // ②' 両腕の叩きつけの追従（当たりの値は `.motion`。ここは回る速さだけ）
            int slams = 0;
            float lunge = BonemassConfig.SlamLungeSpeed.Value;
            foreach (GameObject g in hum.m_defaultItems ?? new GameObject[0])
            {
                if (g == null || (g.name != SlamA && g.name != SlamB)) continue;
                Attack atk = BossFights.AttackOf(g);
                ItemDrop.ItemData.SharedData ssh = BossFights.SharedOf(g);
                if (atk == null || ssh == null) continue;
                atk.m_speedFactorRotation = BonemassConfig.SlamTurn.Value;
                SlamNames.Add(ssh.m_name);
                slams++;
            }

            // ③ 投擲
            string th = BuildThrow(scene, hum);

            // ④ 毒まき・第2段階
            string pk = havePuke && aoeSh != null ? ArmPuke(scene, hum, BossFights.FindItem(hum, Aoe), Base(aoeSh).m_poison * mul) : "（`.motion` の技が無いので作らない）";

            // ⑤ 叩きつけの毒のエリア
            string sp = slams > 0 && aoeSh != null ? ArmSlamPoison(scene, hum, Base(aoeSh).m_poison * mul) : "（叩きつけが無いので作らない）";

            Plugin.Log.LogInfo(
                $"[Everheim/大骨] 組み立てた: 攻撃 x{ServerConfig.Num(mul)}（{string.Join(" / ", done.ToArray())}）・" +
                $"咆哮 {roars} 本・叩きつけの追従 {slams} 本（回る速さ x{ServerConfig.Num(BonemassConfig.SlamTurn.Value)}・大骨の回る速さ {ServerConfig.Num(hum.m_turnSpeed)}°/s・" +
                $"踏み込み {ServerConfig.Num(lunge)}m/s で相手の縁から {ServerConfig.Num(BonemassConfig.SlamLungeStop.Value)}m まで・大骨の歩く速さ {ServerConfig.Num(hum.m_speed)}/走る {ServerConfig.Num(hum.m_runSpeed)}/加速 {ServerConfig.Num(hum.m_acceleration)}）・" +
                $"投擲 {th}・毒まき第2段階 {pk}・叩きつけの毒のエリア {sp}・第2段階 体力{ServerConfig.Num(gate * 100f)}%以下");
        }

        private static bool Has(Humanoid hum, string name)
        {
            foreach (GameObject g in hum.m_defaultItems ?? new GameObject[0])
                if (g != null && g.name == name) return true;
            return false;
        }

        /// <summary>
        /// `.motion` が足した咆哮を「前方の扇に足止めだけ」の技にする。🔴 同じ名前が複数あっても全部当てる（世界に入り直すと MotionPack が足し直す）。
        /// 当たりそのもの（Area の球）は何にも当てない大きさにし、扇の判定と弱体は `Attack_DoAreaAttack_BonemassRoar` がやる（当たりの時刻＝吼える瞬間）。
        /// </summary>
        /// <summary>バニラでボスが出現するときの音（2026-11-10 作者の答え）。①読み込み済みの大骨の祭壇の「ボスが出た」効果の音 ②cfg RoarSound の名前の音。無ければ null。</summary>
        private static EffectList SpawnSound(out string from)
        {
            from = "";
            if (string.IsNullOrEmpty(BonemassConfig.RoarSound.Value)) return null;
            try
            {
                foreach (OfferingBowl b in Resources.FindObjectsOfTypeAll<OfferingBowl>())
                {
                    if (b == null || b.m_bossPrefab == null || b.m_spawnBossDoneffects == null || b.m_spawnBossDoneffects.m_effectPrefabs == null) continue;
                    var names = new List<string>();
                    foreach (EffectList.EffectData e in b.m_spawnBossDoneffects.m_effectPrefabs)
                        if (e != null && e.m_prefab != null) names.Add(e.m_prefab.name);
                    Plugin.Log.LogInfo($"[Everheim/大骨] 祭壇 {b.m_bossPrefab.name} の「ボスが出た」効果: {string.Join(", ", names.ToArray())}");
                    if (b.m_bossPrefab.name != "Bonemass") continue;
                    var sfx = new List<EffectList.EffectData>();
                    foreach (EffectList.EffectData e in b.m_spawnBossDoneffects.m_effectPrefabs)
                        if (e != null && e.m_prefab != null && e.m_prefab.GetComponentInChildren<AudioSource>(true) != null)
                            sfx.Add(new EffectList.EffectData { m_prefab = e.m_prefab, m_enabled = true });
                    if (sfx.Count > 0) { from = "大骨の祭壇の「ボスが出た」効果"; return new EffectList { m_effectPrefabs = sfx.ToArray() }; }
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim/大骨] 祭壇の効果を読めなかった: " + e.Message); }
            if (ZNetScene.instance == null) return null;
            var list = new List<EffectList.EffectData>();
            foreach (string raw in BonemassConfig.RoarSound.Value.Split(','))
            {
                string n = raw.Trim();
                if (n.Length == 0) continue;
                GameObject p = ZNetScene.instance.GetPrefab(n);
                if (p == null) { Plugin.Log.LogWarning($"[Everheim/大骨] 咆哮の音 {n} が見つからない"); continue; }
                list.Add(new EffectList.EffectData { m_prefab = p, m_enabled = true });
            }
            if (list.Count == 0) return null;
            from = "cfg RoarSound";
            return new EffectList { m_effectPrefabs = list.ToArray() };
        }

        private static int ArmRoar(Humanoid hum)
        {
            float reach = BonemassConfig.RoarReach();
            MonsterAI mai = hum.GetComponent<MonsterAI>();
            RoarFx = SpawnSound(out string roarFrom);
            if (RoarFx == null)
            {
                roarFrom = "大骨の警戒の声（前の音）";
                if (mai != null && mai.m_wakeupEffects != null && mai.m_wakeupEffects.HasEffects()) RoarFx = mai.m_wakeupEffects;
                else if (mai != null && mai.m_alertedEffects != null && mai.m_alertedEffects.HasEffects()) RoarFx = mai.m_alertedEffects;
            }
            Plugin.Log.LogInfo("[Everheim/大骨] 咆哮の音の出どころ: " + roarFrom);
            if (RoarFx != null && RoarFx.m_effectPrefabs != null)
            {
                var fxNames = new List<string>();
                foreach (EffectList.EffectData e in RoarFx.m_effectPrefabs)
                    if (e != null && e.m_prefab != null) fxNames.Add(e.m_prefab.name);
                Plugin.Log.LogInfo($"[Everheim/大骨] 咆哮の声（吼える瞬間に鳴らす）: {string.Join(", ", fxNames.ToArray())}");
            }

            int n = 0;
            foreach (GameObject g in hum.m_defaultItems ?? new GameObject[0])
            {
                if (g == null || g.name != RoarItem) continue;
                Attack atk = BossFights.AttackOf(g);
                ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(g);
                if (atk == null || sh == null) continue;
                // 🔴 Area の球の中心は「足元 + 前 × m_attackRange」、半径は m_attackRayWidth（Attack.DoAreaAttack の IL）。
                //    球では扇にできないので、球は体の真ん中の小さな点にして、何にも当てない（ダメージも押し出しも 0）
                atk.m_attackType = Attack.AttackType.Area;
                atk.m_attackRayWidth = 0.01f;
                atk.m_attackRange = 0f;
                atk.m_attackOffset = 0f;
                atk.m_attackHeight = 1f;
                atk.m_hitTerrain = false;
                atk.m_attackProjectile = null;
                atk.m_attackStamina = 0f;
                sh.m_damages = new HitData.DamageTypes();
                sh.m_attackForce = 0f;
                sh.m_attackStatusEffect = null;
                sh.m_startEffect = new EffectList();
                // 🔴 AI は届く距離を甘く見る（戦わせる検査で、選ぶ距離 20 のとき吼える瞬間の相手は 20.2〜21.4m 先で、6回中4回が扇の外だった・2026-10-22）。
                //    選ぶ距離は扇の 85% にする
                sh.m_aiAttackRange = reach * 0.85f;
                sh.m_aiAttackRangeMin = 0f;
                // 🔴 プレイヤーの方を向いてから吼える（2026-10-22 作者「プレイヤーに向いてから」）。AI はこの角度の内に相手が入るまで向き直す。
                //    溜めの間も Stop（当たりの 0.30秒前）までは向きを追う
                sh.m_aiAttackMaxAngle = 15f;
                n++;
            }
            return n;
        }

        /// <summary>バニラの召喚の投げを複製して、投擲（当たり・足止め・確定の召喚）にする。</summary>
        private static string BuildThrow(ZNetScene scene, Humanoid hum)
        {
            GameObject van = BossFights.FindItem(hum, VanillaThrow);
            if (Has(hum, ThrowItem))
            {
                // 🔴 世界に入り直すと ZNetScene は新しく作られ、名前表が空に戻る。prefab の技は残っているので、飛翔体の登録だけやり直す
                if (_throwProj != null) RegisterPrefab(scene, _throwProj);
                if (van != null && !BonemassConfig.KeepVanillaThrow.Value) BossFights.Remove(hum, VanillaThrow);
                return "（作り済み・飛翔体を登録し直した）";
            }
            Attack vatk = BossFights.AttackOf(van);
            if (vatk == null || vatk.m_attackProjectile == null) return "（🔴 バニラの投げが無い）";

            GameObject proj = _throwProj;
            if (proj == null)
            {
                proj = _throwProj = BossFights.Clone(vatk.m_attackProjectile, ThrowProj);
                Projectile p = proj.GetComponent<Projectile>();
                if (p != null)
                {
                    Plugin.Log.LogInfo($"[Everheim/大骨] バニラの投げの飛翔体: {Describe(vatk.m_attackProjectile)}");
                    p.m_spawnOnHit = null;
                    p.m_spawnOnHitChance = 0f;
                    p.m_randomSpawnOnHit = new List<GameObject>();
                    p.m_randomSpawnOnHitCount = 0;
                    p.m_ttl = Mathf.Max(p.m_ttl, 6f);
                }
            }
            RegisterPrefab(scene, proj);

            GameObject item = BossFights.Clone(van, ThrowItem);
            Attack atk = BossFights.AttackOf(item);
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(item);
            atk.m_attackProjectile = proj;
            sh.m_name = "$everheim_bonemass_throw";
            var d = new HitData.DamageTypes();
            d.m_blunt = BonemassConfig.ThrowDamage.Value;
            sh.m_damages = d;
            sh.m_aiAttackInterval = BonemassConfig.ThrowInterval2.Value;   // 第1段階の長い間隔は門（CanUseAttack）で足す
            sh.m_aiAttackRange = BonemassConfig.ThrowRange.Value;
            sh.m_aiAttackRangeMin = 3f;
            sh.m_aiAttackMaxAngle = 60f;
            sh.m_aiMaxHealthPercentage = 1f;
            sh.m_aiMinHealthPercentage = 0f;
            sh.m_aiPrioritized = false;
            BindSE(sh, ThrowSlowSE);

            BossFights.RegisterInObjectDB(item);
            BossFights.Append(hum, item);
            if (!BonemassConfig.KeepVanillaThrow.Value) BossFights.Remove(hum, VanillaThrow);
            return $"打{ServerConfig.Num(d.m_blunt)}+足止め・射程{ServerConfig.Num(sh.m_aiAttackRange)}・間隔 第1 {ServerConfig.Num(BonemassConfig.ThrowInterval1.Value)}s / 第2 {ServerConfig.Num(sh.m_aiAttackInterval)}s" +
                   (BonemassConfig.KeepVanillaThrow.Value ? "（バニラの召喚の投げも残す）" : "（バニラの召喚の投げを置き換え）");
        }

        /// <summary>`.motion` が足した遅い毒まきに、大きくした毒霧を持たせる。</summary>
        private static string ArmPuke(ZNetScene scene, Humanoid hum, GameObject vanAoe, float poisonNow)
        {
            Attack vatk = BossFights.AttackOf(vanAoe);
            if (vatk == null || vatk.m_attackProjectile == null) return "（🔴 バニラの毒まきの飛翔体が無い）";
            float r = BonemassConfig.PukeRadius.Value, dens = BonemassConfig.PukeDensity.Value, dur = BonemassConfig.PukeDuration.Value;
            float poison = Mathf.Round(poisonNow * BonemassConfig.PukeDamage.Value);

            GameObject proj = _pukeProj;
            string how = "（作り済み）";
            if (proj == null)
            {
                Plugin.Log.LogInfo($"[Everheim/大骨] バニラの毒まきの飛翔体: {Describe(vatk.m_attackProjectile)}");
                proj = _pukeProj = BossFights.Clone(vatk.m_attackProjectile, PukeProj);
                Projectile p = proj.GetComponent<Projectile>();
                how = "飛翔体[" + Scale(proj, r, dens, dur, BonemassConfig.PukeDamage.Value) + "]";
                if (p != null && p.m_spawnOnHit != null)
                {
                    Plugin.Log.LogInfo($"[Everheim/大骨] バニラの毒霧: {Describe(p.m_spawnOnHit)}");
                    _pukeCloud = BossFights.Clone(p.m_spawnOnHit, PukeCloud);
                    how += " 毒霧[" + Scale(_pukeCloud, r, dens, dur, BonemassConfig.PukeDamage.Value) + "]";
                    p.m_spawnOnHit = _pukeCloud;
                }
            }
            if (_pukeCloud != null) RegisterPrefab(scene, _pukeCloud);
            RegisterPrefab(scene, proj);

            int n = 0;
            foreach (GameObject g in hum.m_defaultItems ?? new GameObject[0])
            {
                if (g == null || g.name != PukeItem) continue;
                Attack atk = BossFights.AttackOf(g);
                ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(g);
                if (atk == null || sh == null) continue;
                atk.m_attackType = Attack.AttackType.Projectile;
                atk.m_attackProjectile = proj;
                var d = new HitData.DamageTypes();
                d.m_poison = poison;
                sh.m_damages = d;
                sh.m_aiMaxHealthPercentage = BonemassConfig.Gate();
                n++;
            }
            return $"{n} 本・毒{ServerConfig.Num(poison)}（今の毒まき {ServerConfig.Num(poisonNow)} の x{ServerConfig.Num(BonemassConfig.PukeDamage.Value)}）・半径 x{ServerConfig.Num(r)}・濃さ x{ServerConfig.Num(dens)}・持続 x{ServerConfig.Num(dur)} {how}";
        }

        /// <summary>
        /// 毒霧を大きく・濃く・長くする。🔴 粒の大きさは変えない（遠目で別物に見えないように）。
        /// 濃さは「同じ広さあたりの粒の数」なので、出す量は 濃さ × 半径² 倍（ただし 15 倍で頭を押さえる）。
        /// </summary>
        private static string Scale(GameObject go, float r, float dens, float dur, float dmg)
        {
            var parts = new List<string>();
            foreach (Aoe a in go.GetComponentsInChildren<Aoe>(true))
            {
                a.m_radius *= r;
                if (a.m_ttl > 0f) a.m_ttl *= dur;
                if (a.m_ttlMax > 0f) a.m_ttlMax *= dur;
                if (!a.m_useAttackSettings) a.m_damage.Modify(dmg);
                parts.Add($"Aoe r{ServerConfig.Num(a.m_radius)} ttl{ServerConfig.Num(a.m_ttl)} 技の値{(a.m_useAttackSettings ? "を使う" : "を使わない")}");
            }
            Projectile p = go.GetComponent<Projectile>();
            if (p != null && p.m_aoe > 0f) { p.m_aoe *= r; parts.Add($"飛翔体の範囲 {ServerConfig.Num(p.m_aoe)}"); }

            float emit = Mathf.Min(15f, dens * r * r);
            int ps = 0;
            foreach (ParticleSystem s in go.GetComponentsInChildren<ParticleSystem>(true))
            {
                // 🔴 形の大きさは scale だけで変える（球の radius と両方掛けると r² 倍になる）
                var shape = s.shape;
                if (shape.enabled) shape.scale = shape.scale * r;
                var em = s.emission;
                em.rateOverTimeMultiplier *= emit;
                for (int i = 0; i < em.burstCount; i++)
                {
                    ParticleSystem.Burst b = em.GetBurst(i);
                    ParticleSystem.MinMaxCurve c = b.count;
                    c.constant *= emit; c.constantMin *= emit; c.constantMax *= emit;
                    b.count = c;
                    em.SetBurst(i, b);
                }
                var main = s.main;
                main.maxParticles = Mathf.CeilToInt(main.maxParticles * emit);
                if (!main.loop) main.duration *= dur;
                ps++;
            }
            if (ps > 0) parts.Add($"粒 {ps} 系統（出す量 x{ServerConfig.Num(emit)}）");

            foreach (SphereCollider c in go.GetComponentsInChildren<SphereCollider>(true)) if (c.isTrigger) c.radius *= r;
            foreach (CapsuleCollider c in go.GetComponentsInChildren<CapsuleCollider>(true)) if (c.isTrigger) c.radius *= r;
            foreach (TimedDestruction t in go.GetComponentsInChildren<TimedDestruction>(true))
            {
                t.m_timeout *= dur;
                parts.Add($"消えるまで {ServerConfig.Num(t.m_timeout)}s");
            }
            return string.Join("・", parts.ToArray());
        }

        private static string Describe(GameObject go)
        {
            if (go == null) return "null";
            var parts = new List<string> { go.name };
            Projectile p = go.GetComponent<Projectile>();
            if (p != null)
                parts.Add($"Projectile(重力{ServerConfig.Num(p.m_gravity)} ttl{ServerConfig.Num(p.m_ttl)} 範囲{ServerConfig.Num(p.m_aoe)} " +
                          $"spawnOnHit={(p.m_spawnOnHit != null ? p.m_spawnOnHit.name : "-")} 確率{ServerConfig.Num(p.m_spawnOnHitChance)} " +
                          $"random={(p.m_randomSpawnOnHit != null ? p.m_randomSpawnOnHit.Count : 0)}x{p.m_randomSpawnOnHitCount})");
            SpawnAbility sa = go.GetComponent<SpawnAbility>();
            if (sa != null && sa.m_spawnPrefab != null)
            {
                var names = new List<string>();
                foreach (GameObject g in sa.m_spawnPrefab) if (g != null) names.Add(g.name);
                parts.Add($"SpawnAbility({string.Join(",", names.ToArray())} {sa.m_minToSpawn}〜{sa.m_maxToSpawn} 上限{sa.m_maxSpawned})");
            }
            foreach (Aoe a in go.GetComponentsInChildren<Aoe>(true))
                parts.Add($"Aoe(r{ServerConfig.Num(a.m_radius)} ttl{ServerConfig.Num(a.m_ttl)} 間隔{ServerConfig.Num(a.m_hitInterval)} 毒{ServerConfig.Num(a.m_damage.m_poison)} 技の値{(a.m_useAttackSettings ? "○" : "×")})");
            int ps = go.GetComponentsInChildren<ParticleSystem>(true).Length;
            if (ps > 0) parts.Add($"粒{ps}");
            foreach (TimedDestruction t in go.GetComponentsInChildren<TimedDestruction>(true))
                parts.Add($"消える{ServerConfig.Num(t.m_timeout)}s");
            parts.Add(go.GetComponent<ZNetView>() != null ? "ZNetViewあり" : "ZNetViewなし");
            return string.Join(" ", parts.ToArray());
        }

        /// <summary>複製した prefab を ZNetScene の名前表へ入れる（ZNetView があるとき。無いと他の端末に見えない）。</summary>
        private static void RegisterPrefab(ZNetScene scene, GameObject go)
        {
            if (go.GetComponent<ZNetView>() == null) return;
            if (scene.m_prefabs != null && !scene.m_prefabs.Contains(go)) scene.m_prefabs.Add(go);
            try
            {
                Dictionary<int, GameObject> named =
                    AccessTools.FieldRefAccess<ZNetScene, Dictionary<int, GameObject>>("m_namedPrefabs")(scene);
                int hash = go.name.GetStableHashCode();
                if (named != null) named[hash] = go;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim/大骨] 「{go.name}」を名前表へ入れられなかった: {e.Message}");
            }
        }

        // ---- 投擲: 移動先を読む・落ちた所に出す ----

        private static readonly AccessTools.FieldRef<Projectile, Vector3> _vel = AccessTools.FieldRefAccess<Projectile, Vector3>("m_vel");
        private static readonly AccessTools.FieldRef<Projectile, Character> _owner = AccessTools.FieldRefAccess<Projectile, Character>("m_owner");
        private static readonly AccessTools.FieldRef<Projectile, ZNetView> _pview = AccessTools.FieldRefAccess<Projectile, ZNetView>("m_nview");

        /// <summary>
        /// 投げた直後（Projectile.Setup の後）に、速さを「読んだ移動先へ落ちる放物線」に差し替える。
        /// 🔴 バニラは相手の今の中心へ向けた向きを打ち上げ角で起こすだけで、相手の動きは読まない（Attack.GetProjectileSpawnPoint の IL）。
        /// 飛ぶ時間 T は水平の距離から決め（14m/s・0.6〜1.8秒）、相手の水平の速さ × T だけ先を狙う。重力は m_gravity（FixedUpdate で m_vel に足される）。
        /// </summary>
        public static void Lead(Projectile p)
        {
            if (p == null || !p.name.StartsWith(ThrowProj, StringComparison.Ordinal)) return;
            if (ServerConfig.GetInt("bmTLead", BonemassConfig.ThrowLead.Value ? 1 : 0) == 0) return;
            Character owner = _owner(p);
            BaseAI ai = owner != null ? owner.GetComponent<BaseAI>() : null;
            Character tgt = ai != null ? ai.GetTargetCreature() : null;
            if (tgt == null) return;

            Vector3 from = p.transform.position;
            Vector3 aim = tgt.GetCenterPoint();
            Vector3 flat = aim - from; flat.y = 0f;
            float t = Mathf.Clamp(flat.magnitude / 14f, 0.6f, 1.8f);
            Vector3 v = tgt.GetVelocity(); v.y = 0f;
            Vector3 at = aim + v * t;
            Vector3 vel = (at - from) / t + Vector3.up * (0.5f * p.m_gravity * t);
            _vel(p) = vel;
            p.m_ttl = Mathf.Max(p.m_ttl, t + 2f);
            FirstN.Log("bm_lead", 6,
                $"[Everheim/大骨] 投擲: 相手の速さ {ServerConfig.Num(v.magnitude)}m/s を読んで {ServerConfig.Num((at - aim).magnitude)}m 先へ（飛ぶ時間 {ServerConfig.Num(t)}s・水平 {ServerConfig.Num(flat.magnitude)}m）");
        }

        private static readonly HashSet<int> _landed = new HashSet<int>();

        /// <summary>投擲が落ちた所に敵を出す。🔴 投げた端末（飛翔体の持ち主）だけが出す。</summary>
        public static void Landed(Projectile p, Vector3 at)
        {
            if (p == null || !p.name.StartsWith(ThrowProj, StringComparison.Ordinal)) return;
            ZNetView nv = _pview(p);
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            if (!_landed.Add(p.GetInstanceID())) return;
            if (_landed.Count > 256) _landed.Clear();

            Character boss = _owner(p);
            bool ph2 = Phase2(boss);
            var names = new List<string>();
            if (ph2)
            {
                foreach (string s in ServerConfig.GetString("bmMin2", BonemassConfig.Minions2.Value).Split(','))
                    if (s.Trim().Length > 0) names.Add(s.Trim());
            }
            else
            {
                var pool = new List<string>();
                foreach (string s in ServerConfig.GetString("bmMin1", BonemassConfig.Minions1.Value).Split(','))
                    if (s.Trim().Length > 0) pool.Add(s.Trim());
                int lo = ServerConfig.GetInt("bmMin1a", BonemassConfig.Minions1Min.Value);
                int hi = Mathf.Max(lo, ServerConfig.GetInt("bmMin1b", BonemassConfig.Minions1Max.Value));
                int n = UnityEngine.Random.Range(lo, hi + 1);
                for (int i = 0; i < n && pool.Count > 0; i++) names.Add(pool[i % pool.Count]);
            }
            if (names.Count == 0) return;

            int cap = ServerConfig.GetInt("bmMinCap", BonemassConfig.MinionCap.Value);
            int alive = 0;
            foreach (Character c in Character.GetAllCharacters())
            {
                if (c == null || c.IsDead() || Vector3.Distance(c.transform.position, at) > 50f) continue;
                ZNetView cv = c.GetComponent<ZNetView>();
                if (cv != null && cv.IsValid() && cv.GetZDO().GetBool(MinionKey, false)) alive++;
            }
            int room = Mathf.Max(0, cap - alive);
            int maxLevel = ServerConfig.GetInt("bmMinSt", BonemassConfig.MinionMaxStars.Value) + 1;

            var made = new List<string>();
            float step = 360f / names.Count;
            for (int i = 0; i < names.Count && i < room; i++)
            {
                GameObject pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(names[i]) : null;
                if (pf == null) { FirstN.Log("bm_nopf_" + names[i], 2, $"[Everheim/大骨] 🔴 出す敵「{names[i]}」が無い。"); continue; }
                float ang = (i * step + UnityEngine.Random.Range(-20f, 20f)) * Mathf.Deg2Rad;
                Vector3 pos = at + new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * 2.5f;
                float h;
                if (ZoneSystem.instance != null && ZoneSystem.instance.GetSolidHeight(pos, out h, 1000)) pos.y = h;
                GameObject go = UnityEngine.Object.Instantiate(pf, pos, Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f));
                Character ch = go.GetComponent<Character>();
                if (ch == null) continue;
                int level = 1;
                CreatureLevels.SuppressRoll = true;
                try
                {
                    level = CreatureLevels.Enabled ? CreatureLevels.RollLevel(ch) : 1;
                    level = Mathf.Clamp(level, 1, maxLevel);
                    ch.SetLevel(level);
                }
                finally { CreatureLevels.SuppressRoll = false; }
                ZNetView cnv = go.GetComponent<ZNetView>();
                if (cnv != null && cnv.IsValid()) cnv.GetZDO().Set(MinionKey, true);
                BaseAI cai = go.GetComponent<BaseAI>();
                if (cai != null) cai.Alert();
                made.Add($"{names[i]}★{level - 1}");
            }
            Plugin.Log.LogInfo(
                $"[Everheim/大骨] 投擲が落ちた（第{(ph2 ? 2 : 1)}段階）: {(made.Count > 0 ? string.Join(", ", made.ToArray()) : "出さない")}" +
                $"（近くに生きている手下 {alive}・上限 {cap}）");
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_Bonemass
    {
        // 🔴 MotionPack（`.motion` の技を足す）より後に走らせる
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ZNetScene __instance)
        {
            try { BonemassFight.Build(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/大骨] 組み立てで例外: {e}"); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_Bonemass
    {
        private static void Postfix(ObjectDB __instance) { try { BonemassFight.Register(__instance); BonemassFight.LateBind(); } catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/大骨] 弱体の登録で例外: {e.Message}"); } }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ObjectDB_CopyOtherDB_Bonemass
    {
        private static void Postfix(ObjectDB __instance) { try { BonemassFight.Register(__instance); BonemassFight.LateBind(); } catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/大骨] 弱体の登録で例外: {e.Message}"); } }
    }

    /// <summary>投擲の第1段階の長い間隔（アイテムの間隔は第2段階の短い方にしてある）。</summary>
    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.CanUseAttack))]
    public static class BaseAI_CanUseAttack_BonemassThrow
    {
        private static void Postfix(Character ___m_character, ItemDrop.ItemData item, ref bool __result)
        {
            try
            {
                if (!__result || !BonemassConfig.On()) return;
                if (item == null || item.m_shared == null || item.m_shared.m_name != "$everheim_bonemass_throw") return;
                if (BonemassFight.Phase2(___m_character)) return;
                float i1 = ServerConfig.GetFloat("bmTI1", BonemassConfig.ThrowInterval1.Value);
                if (Time.time - item.m_lastAttackTime < i1) __result = false;
            }
            catch (Exception e) { FirstN.Log("bm_gate_err", 3, "[Everheim/大骨] 投擲の門で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(MonsterAI), "UpdateAI")]
    public static class MonsterAI_UpdateAI_BonemassLunge
    {
        private static void Postfix(MonsterAI __instance, float dt)
        {
            try
            {
                if (BonemassFight.SlamNames.Count == 0 || !NameCache.Starts(__instance, BonemassFight.Prefab)) return;
                if (BonemassConfig.SlamLungeSpeed.Value <= 0f || !BonemassConfig.On()) return;
                BonemassFight.Lunge(__instance, dt);
            }
            catch (Exception e) { FirstN.Log("bm_lunge_err", 3, "[Everheim/大骨] 叩きつけの踏み込みで落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Projectile), nameof(Projectile.Setup))]
    public static class Projectile_Setup_BonemassLead
    {
        private static void Postfix(Projectile __instance)
        {
            try { BonemassFight.Lead(__instance); }
            catch (Exception e) { FirstN.Log("bm_lead_err", 3, "[Everheim/大骨] 投擲の狙いで落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Projectile), nameof(Projectile.OnHit))]
    public static class Projectile_OnHit_BonemassMinions
    {
        // OnHit(Collider, Vector3 hitPoint, bool water, Vector3 normal)。引数は位置で受ける（名前に依らない）
        private static void Postfix(Projectile __instance, Vector3 __1)
        {
            try { BonemassFight.Landed(__instance, __1); }
            catch (Exception e) { FirstN.Log("bm_land_err", 3, "[Everheim/大骨] 投擲の召喚で落ちた: " + e.Message); }
        }
    }

    /// <summary>吼える瞬間に、大骨の前方の扇（距離 RoarConeRange・正面から左右 RoarConeHalfAngle 度）にいる相手へ足止めを付ける。ダメージは無し。</summary>
    [HarmonyPatch(typeof(Attack), "DoAreaAttack")]
    public static class Attack_DoAreaAttack_BonemassRoar
    {
        private static void Postfix(Attack __instance, Humanoid ___m_character)
        {
            if (!BonemassConfig.On() || __instance == null || ___m_character == null) return;
            if (__instance.m_attackAnimation == BonemassFight.SlamAnimA || __instance.m_attackAnimation == BonemassFight.SlamAnimB)
            {
                if (!BonemassFight.IsBonemass(___m_character)) return;
                try { BonemassFight.SlamLanded(__instance, ___m_character); }
                catch (Exception e) { FirstN.Log("bm_slam_poison_err", 3, "[Everheim/大骨] 叩きつけの毒のエリアで落ちた: " + e.Message); }
                return;
            }
            if (__instance.m_attackAnimation != BonemassFight.RoarAnim) return;
            if (!BonemassFight.IsBonemass(___m_character)) return;

            // 🔴 段階の合図を吐いた印は、ここ（当たりが実際に出た時点）で残す。
            //    Combo の印は「連携の見張りが技の最中を見たとき」に付くが、大骨では一度も付かず、合図が 20秒ごとにくり返された
            //    （2026-10-21 の戦わせる検査で 7回。ヤグルスは 1回で止まる）。当たりが出なかったときは、これまでどおり後でもう一度吐く
            ZNetView nv = ___m_character.GetComponent<ZNetView>();
            if (nv != null && nv.IsValid() && nv.IsOwner() && !nv.GetZDO().GetBool(BonemassFight.Profile.OpenedZdo, false))
            {
                nv.GetZDO().Set(BonemassFight.Profile.OpenedZdo, true);
                Plugin.Log.LogInfo("[Everheim/大骨] 段階の合図（咆哮）を吐いた印を残した（以後、合図としては吐かない）。");
            }

            Vector3 origin = ___m_character.GetCenterPoint();
            Transform tr = ___m_character.transform;
            if (BonemassFight.RoarFx != null) BonemassFight.RoarFx.Create(origin, tr.rotation);

            float reach = BonemassConfig.RoarReach(), half = BonemassConfig.RoarAngle();
            Vector3 fwd = tr.forward; fwd.y = 0f; fwd.Normalize();
            // 当てる相手はプレイヤー。戦わせる検査（94_CombatProbe）の的は骸骨の身代わりなので、それも数える
            var targets = new List<Character>();
            foreach (Player p in Player.GetAllPlayers()) if (p != null) targets.Add(p);
            if (CombatProbe.Target != null && !targets.Contains(CombatProbe.Target)) targets.Add(CombatProbe.Target);
            int n = 0;
            var seen = new List<string>();
            foreach (Character c in targets)
            {
                if (c == null || c.IsDead()) continue;
                Vector3 to = c.GetCenterPoint() - origin; to.y = 0f;
                float dist = to.magnitude;
                float ang = dist > 0.01f ? Vector3.Angle(fwd, to) : 0f;
                seen.Add($"{ServerConfig.Num(dist)}m/{ServerConfig.Num(ang)}°");
                if (dist > reach || ang > half) continue;
                // 🔴 ダメージが 0 でも弱体は付く（Character.RPC_Damage は m_statusEffectHash を、ダメージの量を見ずに当てる・2026-10-22 に逆コンパイルで確認）
                var hit = new HitData();
                hit.m_point = c.GetCenterPoint();
                hit.m_dir = to.normalized;
                hit.m_pushForce = 0f;
                hit.m_dodgeable = false;
                hit.m_blockable = false;
                hit.m_ranged = true;
                hit.m_hitType = HitData.HitType.EnemyHit;
                hit.m_statusEffectHash = BonemassFight.RoarHash;
                hit.m_itemLevel = 1;
                hit.SetAttacker(___m_character);
                c.Damage(hit);
                n++;
            }
            Plugin.Log.LogInfo($"[Everheim/大骨] 咆哮が出た（吼える瞬間）: 扇（{ServerConfig.Num(reach)}m・左右 {ServerConfig.Num(half)}°）に {n} 人へ足止め" +
                               $"（相手の距離/正面からの角度: {(seen.Count > 0 ? string.Join(", ", seen.ToArray()) : "-")}）");
        }
    }
}
