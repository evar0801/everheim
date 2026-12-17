using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 97_ModerGround — 地上のモデル（段2・召喚の個体）を強くする（2026-10-21 作者「地上に降りてくるときの方が怖いぐらいにしたい」）。
    ///
    /// バニラで弱かった理由（逆コンパイルと prefab の値で確かめた）:
    ///   ① 近接技（噛みつき・左右のひっかき・挑発）の `m_aiAttackInterval` が各 30 秒。全部が待ち時間だと
    ///      `Humanoid.EquipBestWeapon` は使えない技を無作為に構え、`MonsterAI.UpdateAI` はその射程の内側で `StopMoving()` する。
    ///      挑発（射程 50m）やブレス（20m）を構えると、離れた所で立ち止まる＝「すぐ向かってこない」。
    ///   ② 走る速さ 6・加速 0.3・振り向き 60〜80 度/秒。プレイヤーの走り（7）より遅く、後ろへ回られると2秒以上向けない。
    ///   ③ 経路探しの体格が `HugeSize`。`MoveTo` は経路が見つからないとその場で `StopMoving()` する＝「地形に挟まって一方的に殴られる」。
    ///
    /// ここでやること（どれも段2か召喚の個体だけ。段1の襲撃・去る段には効かない）:
    ///   ① 技を出した直後に、次に出せる時刻を前へずらす（共有の定義は書き換えない。ModerRaid の空中のブレスと同じ手）。
    ///      全部が待ち時間なら、いちばん早く使える近接技を構え直す（近づき続ける）。
    ///   ② 歩く・走る・振り向く速さと加速を上げる（個体の値だけ）。
    ///   ③ 止まっている／技を出せていない状態が続いたら、飛び上がって狙った相手の目の前へ降りる（飛びかかり）。
    ///   ④ 降りた瞬間（バニラの着地・飛びかかりの両方）に、周りの敵へ衝撃（打撃＋冷気・押し出し）。見た目と画面の揺れは全員の画面で。
    ///   ⑤ 止まったとき（経路が無い・進めない・技を出せない）は、まず「地ならし」: 吠えながら足元と相手の側の地面を自分の高さに
    ///      ならし、周りの木と岩を砕く（2026-10-21 作者「止まるを選んだ時、地形を平らにする攻撃を出させたい」）。
    ///      近くにプレイヤーの建物があるときと、地ならしの待ち時間の間は、③の飛びかかりにする。
    ///      地ならしは全員の機械で部品帳（ObjectDB の TerrainOp）に足した `everheim_moder_level` で行う（地形の変更は部品の名前で届くため）。
    ///   ⑥ パリィされたら、次の技までを長くする（2026-10-21 作者「パリィに価値を出したいので、パリィしたら、ちょっと次の技までが長くなるにしよう」）。
    ///      判定はパリィしたプレイヤーの機械（Humanoid.BlockAttack）で取り、モデルの持ち主へ RPC で知らせる。
    /// 走るのはモデルの持ち主（`MonsterAI.UpdateAI` は持ち主でだけ回る）。値はサーバーの cfg に揃える（ServerConfig）。
    /// </summary>
    internal static class ModerGroundConfig
    {
        public const string Section = "97_ModerGround";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> RunSpeed, WalkSpeed, TurnSpeed, RunTurnSpeed, Acceleration;
        public static ConfigEntry<float> BiteInterval, ClawInterval, BreathInterval, TauntInterval, MinAttackInterval;
        public static ConfigEntry<float> StuckSeconds, StuckDistance, NoAttackSeconds, LeapCooldown, LeapMaxSeconds, LeapLandDistance;
        public static ConfigEntry<float> QuakeRadius, QuakeBlunt, QuakeFrost, QuakePush;
        public static ConfigEntry<float> LevelRadius, LevelCooldown, ParryDelay;
        public static ConfigEntry<float> TestLeapEverySeconds, TestLevelEverySeconds;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で地上のモデル（段2・召喚の個体）を強くする。false でバニラの地上の動きに戻す。");
            RunSpeed = config.Bind(Section, "RunSpeed", 9f,
                new ConfigDescription("走る速さ（バニラ 6。プレイヤーの走りは 7）。", new AcceptableValueRange<float>(1f, 30f)));
            WalkSpeed = config.Bind(Section, "WalkSpeed", 7f,
                new ConfigDescription("歩く速さ（バニラ 5）。", new AcceptableValueRange<float>(1f, 30f)));
            TurnSpeed = config.Bind(Section, "TurnSpeed", 120f,
                new ConfigDescription("歩くときの振り向き（度/秒・バニラ 60）。", new AcceptableValueRange<float>(10f, 720f)));
            RunTurnSpeed = config.Bind(Section, "RunTurnSpeed", 160f,
                new ConfigDescription("走るときの振り向き（度/秒・バニラ 80）。", new AcceptableValueRange<float>(10f, 720f)));
            Acceleration = config.Bind(Section, "Acceleration", 1f,
                new ConfigDescription("加速（バニラ 0.3。大きいほど動き出しが速い）。", new AcceptableValueRange<float>(0.05f, 10f)));
            BiteInterval = config.Bind(Section, "BiteInterval", 3f,
                new ConfigDescription("噛みつきの間隔（秒・バニラ 30）。", new AcceptableValueRange<float>(1f, 60f)));
            ClawInterval = config.Bind(Section, "ClawInterval", 4f,
                new ConfigDescription("左右のひっかき、それぞれの間隔（秒・バニラ 30）。", new AcceptableValueRange<float>(1f, 60f)));
            BreathInterval = config.Bind(Section, "BreathInterval", 6f,
                new ConfigDescription("地上のブレス（dragon_coldbreath）の間隔（秒・バニラ 8）。", new AcceptableValueRange<float>(1f, 60f)));
            TauntInterval = config.Bind(Section, "TauntInterval", 60f,
                new ConfigDescription("挑発（何もしない 4.6 秒の動き）の間隔（秒・バニラ 30）。長くすると挑発が減って技が増える。", new AcceptableValueRange<float>(5f, 600f)));
            MinAttackInterval = config.Bind(Section, "MinAttackInterval", 1f,
                new ConfigDescription("技と技の最短の間（秒・バニラ 2）。", new AcceptableValueRange<float>(0.2f, 10f)));
            StuckSeconds = config.Bind(Section, "StuckSeconds", 3f,
                new ConfigDescription("この秒数のあいだ 1.5m も進めず、相手が StuckDistance より遠いと、飛びかかる。", new AcceptableValueRange<float>(0.5f, 30f)));
            StuckDistance = config.Bind(Section, "StuckDistance", 12f,
                new ConfigDescription("止まっているとみなす相手との最短の距離（m）。ひっかきの届く 12m より内側なら、止まっていても飛ばない。", new AcceptableValueRange<float>(0f, 100f)));
            NoAttackSeconds = config.Bind(Section, "NoAttackSeconds", 8f,
                new ConfigDescription("相手が 40m 以内にいるのに、この秒数のあいだ技を1つも出せないと、飛びかかる（届かない所から殴られている）。", new AcceptableValueRange<float>(2f, 120f)));
            LeapCooldown = config.Bind(Section, "LeapCooldown", 12f,
                new ConfigDescription("飛びかかりの最短の間隔（秒）。", new AcceptableValueRange<float>(1f, 300f)));
            LeapMaxSeconds = config.Bind(Section, "LeapMaxSeconds", 6f,
                new ConfigDescription("飛びかかりで飛んでいる最長の秒数。過ぎたら相手が遠くても降りる。", new AcceptableValueRange<float>(1f, 30f)));
            LeapLandDistance = config.Bind(Section, "LeapLandDistance", 6f,
                new ConfigDescription("飛びかかりで、相手から水平にこの距離まで来たら降りる（m）。", new AcceptableValueRange<float>(1f, 30f)));
            QuakeRadius = config.Bind(Section, "QuakeRadius", 9f,
                new ConfigDescription("降りた瞬間の衝撃の半径（m）。0 で衝撃なし。", new AcceptableValueRange<float>(0f, 40f)));
            QuakeBlunt = config.Bind(Section, "QuakeBlunt", 80f,
                new ConfigDescription("衝撃の打撃ダメージ（参考: バニラの噛みつきは刺 120、ひっかきは斬 110）。", new AcceptableValueRange<float>(0f, 2000f)));
            QuakeFrost = config.Bind(Section, "QuakeFrost", 60f,
                new ConfigDescription("衝撃の冷気ダメージ（参考: バニラの地上のブレスは冷気 200）。", new AcceptableValueRange<float>(0f, 2000f)));
            QuakePush = config.Bind(Section, "QuakePush", 150f,
                new ConfigDescription("衝撃の押し出し（参考: バニラのひっかきは 120、噛みつきは 50）。", new AcceptableValueRange<float>(0f, 1000f)));
            LevelRadius = config.Bind(Section, "LevelRadius", 8f,
                new ConfigDescription("地ならしの半径（m）。足元と、相手の側へこの距離だけ進んだ所の2か所を、モデルの足の高さにならす。0 で地ならしなし（止まったら飛びかかる）。", new AcceptableValueRange<float>(0f, 20f)));
            LevelCooldown = config.Bind(Section, "LevelCooldown", 15f,
                new ConfigDescription("地ならしの最短の間隔（秒）。この間にまた止まったら飛びかかる。", new AcceptableValueRange<float>(1f, 600f)));
            ParryDelay = config.Bind(Section, "ParryDelay", 4f,
                new ConfigDescription("パリィされたあと、次の技を出すまでの秒数（普段の技と技の最短の間は MinAttackInterval）。0 でパリィの効果なし。", new AcceptableValueRange<float>(0f, 30f)));
            TestLeapEverySeconds = config.Bind(Section, "TestLeapEverySeconds", 0f,
                new ConfigDescription("検証用。0 より大きいと、止まっていなくてもこの秒数ごとに飛びかかる（複製の combat_probe で飛びかかりと衝撃を確かめる）。本番は 0。", new AcceptableValueRange<float>(0f, 600f)));
            TestLevelEverySeconds = config.Bind(Section, "TestLevelEverySeconds", 0f,
                new ConfigDescription("検証用。0 より大きいと、止まっていなくてもこの秒数ごとに地ならしする。本番は 0。", new AcceptableValueRange<float>(0f, 600f)));

            ServerConfig.Register("mgOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("mgRun", () => ServerConfig.Num(RunSpeed.Value));
            ServerConfig.Register("mgWalk", () => ServerConfig.Num(WalkSpeed.Value));
            ServerConfig.Register("mgTurn", () => ServerConfig.Num(TurnSpeed.Value));
            ServerConfig.Register("mgRTurn", () => ServerConfig.Num(RunTurnSpeed.Value));
            ServerConfig.Register("mgAcc", () => ServerConfig.Num(Acceleration.Value));
            ServerConfig.Register("mgBite", () => ServerConfig.Num(BiteInterval.Value));
            ServerConfig.Register("mgClaw", () => ServerConfig.Num(ClawInterval.Value));
            ServerConfig.Register("mgBreath", () => ServerConfig.Num(BreathInterval.Value));
            ServerConfig.Register("mgTaunt", () => ServerConfig.Num(TauntInterval.Value));
            ServerConfig.Register("mgMinAtk", () => ServerConfig.Num(MinAttackInterval.Value));
            ServerConfig.Register("mgStuckS", () => ServerConfig.Num(StuckSeconds.Value));
            ServerConfig.Register("mgStuckD", () => ServerConfig.Num(StuckDistance.Value));
            ServerConfig.Register("mgNoAtk", () => ServerConfig.Num(NoAttackSeconds.Value));
            ServerConfig.Register("mgLeapCd", () => ServerConfig.Num(LeapCooldown.Value));
            ServerConfig.Register("mgLeapMax", () => ServerConfig.Num(LeapMaxSeconds.Value));
            ServerConfig.Register("mgLeapLand", () => ServerConfig.Num(LeapLandDistance.Value));
            ServerConfig.Register("mgQR", () => ServerConfig.Num(QuakeRadius.Value));
            ServerConfig.Register("mgQB", () => ServerConfig.Num(QuakeBlunt.Value));
            ServerConfig.Register("mgQF", () => ServerConfig.Num(QuakeFrost.Value));
            ServerConfig.Register("mgQP", () => ServerConfig.Num(QuakePush.Value));
            ServerConfig.Register("mgLvR", () => ServerConfig.Num(LevelRadius.Value));
            ServerConfig.Register("mgLvCd", () => ServerConfig.Num(LevelCooldown.Value));
            ServerConfig.Register("mgParry", () => ServerConfig.Num(ParryDelay.Value));

            Plugin.Log.LogInfo($"[ModerGround] ready enabled={(Enabled.Value ? 1 : 0)} run={ServerConfig.Num(RunSpeed.Value)} turn={ServerConfig.Num(RunTurnSpeed.Value)}" +
                               $" bite={ServerConfig.Num(BiteInterval.Value)}s claw={ServerConfig.Num(ClawInterval.Value)}s breath={ServerConfig.Num(BreathInterval.Value)}s" +
                               $" stuck={ServerConfig.Num(StuckSeconds.Value)}s quake=r{ServerConfig.Num(QuakeRadius.Value)} level=r{ServerConfig.Num(LevelRadius.Value)} parry={ServerConfig.Num(ParryDelay.Value)}s" +
                               $" test={ServerConfig.Num(TestLeapEverySeconds.Value)}/{ServerConfig.Num(TestLevelEverySeconds.Value)}");
        }

        public static bool IsOn() => Enabled != null && ServerConfig.GetInt("mgOn", Enabled.Value ? 1 : 0) == 1;
        public static float F(string key, ConfigEntry<float> e) => ServerConfig.GetFloat(key, e.Value);
    }

    internal static class ModerGround
    {
        public const string Tag = "[ModerGround] ";
        public const string RpcQuake = "Everheim_ModerQuake";

        private sealed class State
        {
            public bool Applied;
            public Vector3 SamplePos;
            public float SampleTime, LastAttack, NextLeap, LeapStart, QuakeArmedAt;
            /// <summary>パリィの遅れが明ける時刻。この間は地ならし・飛びかかりも出さない（2026-10-22 の戦わせる検査で、パリィの 0.01 秒後に地ならしが出た）。</summary>
            public float ParriedUntil;
            public bool Leaping, WasFlying, QuakeArmed;
            public float NextTest, NextTestLevel, NextLevel, NoPathSince = -1f;
        }

        private static readonly Dictionary<int, State> _states = new Dictionary<int, State>();
        private static readonly List<Character> _tmpChars = new List<Character>();

        private static readonly AccessTools.FieldRef<BaseAI, float> RandomFlyTimer = AccessTools.FieldRefAccess<BaseAI, float>("m_randomFlyTimer");
        private static readonly AccessTools.FieldRef<BaseAI, bool> LastFindPathResult = AccessTools.FieldRefAccess<BaseAI, bool>("m_lastFindPathResult");
        private static readonly Func<BaseAI, float, Vector3, float, bool, bool> MoveTo =
            AccessTools.MethodDelegate<Func<BaseAI, float, Vector3, float, bool, bool>>(AccessTools.Method(typeof(BaseAI), "MoveTo"));

        /// <summary>地上で強くする対象か（段2か、召喚の個体）。</summary>
        public static bool Applies(Character c)
        {
            return c != null && ModerGroundConfig.IsOn() && ModerRaid.ModerSet.Contains(c) && !c.IsDead()
                   && ModerRaid.EffectiveStage(c) == ModerRaid.StageBoss;
        }

        private static State Get(Character c)
        {
            int id = c.GetInstanceID();
            if (!_states.TryGetValue(id, out State s))
            {
                if (_states.Count > 32) _states.Clear();   // 消えた個体の分を捨てる（同時に読み込まれるモデルは数体）
                s = new State { SamplePos = c.transform.position, SampleTime = Time.time, LastAttack = Time.time, WasFlying = c.IsFlying() };
                _states[id] = s;
            }
            return s;
        }

        /// <summary>技の種類（アニメーションの名前で引く。dragon_attacks_ai.txt）。</summary>
        public static float IntervalFor(ItemDrop.ItemData w)
        {
            if (w == null || w.m_shared == null || w.m_shared.m_attack == null || w.m_shared.m_aiWhenFlying) return -1f;
            if (ModerMoves.IsOurs(w)) return -1f;   // 200_ModerMoves の技は動きを流用しているだけ。間隔はその技の値のまま
            switch (w.m_shared.m_attack.m_attackAnimation)
            {
                case "attack_bite": return ModerGroundConfig.F("mgBite", ModerGroundConfig.BiteInterval);
                case "attack_claw_left":
                case "attack_claw_right": return ModerGroundConfig.F("mgClaw", ModerGroundConfig.ClawInterval);
                case "attack_breath": return ModerGroundConfig.F("mgBreath", ModerGroundConfig.BreathInterval);
                case "attack_taunt": return ModerGroundConfig.F("mgTaunt", ModerGroundConfig.TauntInterval);
                default: return -1f;
            }
        }

        private static bool IsMelee(ItemDrop.ItemData w)
        {
            if (w == null || w.m_shared == null || w.m_shared.m_attack == null || ModerMoves.IsOurs(w)) return false;
            string a = w.m_shared.m_attack.m_attackAnimation;
            return a == "attack_bite" || a == "attack_claw_left" || a == "attack_claw_right";
        }

        /// <summary>バニラの判定（`time - m_lastAttackTime > m_aiAttackInterval`）で、あと何秒で使えるか。</summary>
        private static float Remaining(ItemDrop.ItemData w) => w.m_shared.m_aiAttackInterval - (Time.time - w.m_lastAttackTime);

        // =========================================================== ① 技の間隔
        public static void OnAttackStarted(Humanoid h, ItemDrop.ItemData w)
        {
            if (!Applies(h)) return;
            Get(h).LastAttack = Time.time;
            float iv = IntervalFor(w);
            if (iv <= 0f) return;
            float vanilla = w.m_shared.m_aiAttackInterval;
            // 次に使える時刻 = 今 + iv にする（バニラは 今 + vanilla）
            w.m_lastAttackTime = Time.time - (vanilla - iv);
            FirstN.Log("modergr_iv_" + w.m_shared.m_attack.m_attackAnimation, 2,
                Tag + $"技 {w.m_shared.m_attack.m_attackAnimation}: 次は {ServerConfig.Num(iv)} 秒後から（バニラ {ServerConfig.Num(vanilla)} 秒）");
        }

        /// <summary>全部の技が待ち時間なら、いちばん早く使える近接技を構え直す（構えた技の射程の内側で立ち止まらないように）。</summary>
        public static void AfterEquipBest(Humanoid h, Character target)
        {
            if (target == null || h.IsFlying() || h.InAttack() || !Applies(h)) return;
            ItemDrop.ItemData cur = h.GetCurrentWeapon();
            if (cur != null && Remaining(cur) <= 0f) return;      // 構えた技が使える＝バニラのまま
            ItemDrop.ItemData best = null;
            float bestRem = float.MaxValue;
            foreach (ItemDrop.ItemData it in h.GetInventory().GetAllItems())
            {
                if (!IsMelee(it) || !it.m_shared.m_aiWhenWalking) continue;
                float rem = Remaining(it);
                if (rem < bestRem) { bestRem = rem; best = it; }
            }
            if (best == null || best == cur) return;
            h.EquipItem(best, false);
            FirstN.Log("modergr_equip", 3, Tag + $"全部が待ち時間なので、近接技 {best.m_shared.m_attack.m_attackAnimation} を構え直した（あと {ServerConfig.Num(Mathf.Max(0f, bestRem))} 秒・前は {(cur != null ? cur.m_shared.m_attack.m_attackAnimation : "なし")}）");
        }

        // =========================================================== ②③④ 毎フレーム（持ち主）
        public static void AfterUpdateAI(MonsterAI ai, float dt)
        {
            Character c = ai.GetComponent<Character>();
            if (!Applies(c)) return;
            State s = Get(c);
            CheckGroundLater();

            if (!s.Applied)
            {
                s.Applied = true;
                float r0 = c.m_runSpeed, t0 = c.m_runTurnSpeed;
                c.m_runSpeed = ModerGroundConfig.F("mgRun", ModerGroundConfig.RunSpeed);
                c.m_walkSpeed = ModerGroundConfig.F("mgWalk", ModerGroundConfig.WalkSpeed);
                c.m_speed = Mathf.Max(c.m_speed, c.m_walkSpeed);
                c.m_turnSpeed = ModerGroundConfig.F("mgTurn", ModerGroundConfig.TurnSpeed);
                c.m_runTurnSpeed = ModerGroundConfig.F("mgRTurn", ModerGroundConfig.RunTurnSpeed);
                c.m_acceleration = ModerGroundConfig.F("mgAcc", ModerGroundConfig.Acceleration);
                ai.m_minAttackInterval = ModerGroundConfig.F("mgMinAtk", ModerGroundConfig.MinAttackInterval);
                s.LastAttack = Time.time;
                s.NextTest = Time.time + ModerGroundConfig.TestLeapEverySeconds.Value;
                s.NextTestLevel = Time.time + ModerGroundConfig.TestLevelEverySeconds.Value;
                Plugin.Log.LogInfo(Tag + $"地上の動きを強くした: 走る {ServerConfig.Num(r0)}→{ServerConfig.Num(c.m_runSpeed)}・振り向き {ServerConfig.Num(t0)}→{ServerConfig.Num(c.m_runTurnSpeed)}度/秒・加速 →{ServerConfig.Num(c.m_acceleration)}");
            }

            bool flying = c.IsFlying();
            Character target = ai.GetTargetCreature();
            Vector3 pos = c.transform.position;

            // ④ 降りた → 地面に着いたら衝撃
            if (s.WasFlying && !flying) { s.QuakeArmed = true; s.QuakeArmedAt = Time.time; }
            s.WasFlying = flying;
            if (s.QuakeArmed && !flying && (c.IsOnGround() || Time.time - s.QuakeArmedAt > 3f))
            {
                s.QuakeArmed = false;
                s.LastAttack = Time.time;
                s.SamplePos = pos;
                s.SampleTime = Time.time;
                Quake(c);
                ModerMoves.OnLanded(c);   // 着地の後隙（200_ModerMoves・企画 R2）
            }

            // ③ 飛びかかりの最中: 相手へ向かって飛び、近くで降りる
            if (s.Leaping)
            {
                if (!flying) { s.Leaping = false; return; }
                float since = Time.time - s.LeapStart;
                float landD = ModerGroundConfig.F("mgLeapLand", ModerGroundConfig.LeapLandDistance);
                float d = target != null ? Utils.DistanceXZ(target.transform.position, pos) : 0f;
                if (target != null && since < 0.8f + ModerGroundConfig.F("mgLeapMax", ModerGroundConfig.LeapMaxSeconds) && d > landD)
                {
                    MoveTo(ai, dt, target.transform.position, 0f, true);
                }
                else if (since > 0.8f && !c.InAttack())
                {
                    s.Leaping = false;
                    RandomFlyTimer(ai) = 0f;   // 地上にいる時間を数え直す（そのままだと着いてすぐ飛び立つ）
                    c.Land();
                    Plugin.Log.LogInfo(Tag + $"飛びかかり: 降りる（{ServerConfig.Num(since)} 秒・相手まで {ServerConfig.Num(d)}m）");
                }
                return;
            }

            if (flying || c.InAttack() || target == null) return;

            float dist = Utils.DistanceXZ(target.transform.position, pos);
            float stuckD = ModerGroundConfig.F("mgStuckD", ModerGroundConfig.StuckDistance);
            string why = null;
            bool forceLevel = false;
            float test = ModerGroundConfig.TestLeapEverySeconds.Value;
            float testLv = ModerGroundConfig.TestLevelEverySeconds.Value;
            if (testLv > 0f && Time.time >= s.NextTestLevel) { why = "検証（地ならし）"; forceLevel = true; s.NextTestLevel = Time.time + testLv; }
            else if (test > 0f && Time.time >= s.NextTest) why = "検証";
            // 経路が見つからない（MoveTo が StopMoving を選んだ）が 1.5 秒続いた
            if (!LastFindPathResult(ai) && dist > stuckD)
            {
                if (s.NoPathSince < 0f) s.NoPathSince = Time.time;
                else if (why == null && Time.time - s.NoPathSince > 1.5f) why = "経路が無い";
            }
            else s.NoPathSince = -1f;
            if (Time.time - s.SampleTime >= ModerGroundConfig.F("mgStuckS", ModerGroundConfig.StuckSeconds))
            {
                float moved = Utils.DistanceXZ(pos, s.SamplePos);
                if (why == null && moved < 1.5f && dist > stuckD)
                    why = $"止まっている（{ServerConfig.Num(ModerGroundConfig.F("mgStuckS", ModerGroundConfig.StuckSeconds))} 秒で {ServerConfig.Num(moved)}m）";
                s.SamplePos = pos;
                s.SampleTime = Time.time;
            }
            if (why == null && dist < 40f && Time.time - s.LastAttack > ModerGroundConfig.F("mgNoAtk", ModerGroundConfig.NoAttackSeconds))
                why = $"技を出せていない（{ServerConfig.Num(Time.time - s.LastAttack)} 秒）";
            if (why == null) return;
            // パリィの遅れの間は、地ならし・飛びかかりも「次の技」として待たせる（作者「パリィしたら、ちょっと次の技までが長くなる」）
            if (!forceLevel && Time.time < s.ParriedUntil) return;
            // 門が効いたかをログで見るため（[P-049] の完了判定）: パリィの遅れが明けてから何秒か（負なら遅れの最中に出た）。
            // 明けて 30 秒より後は付けない（一度パリィすると、その後の行に毎回「明けて 300 秒」と付いていた）
            if (s.ParriedUntil > 0f && Time.time - s.ParriedUntil < 30f) why += $"・パリィの遅れが明けて {ServerConfig.Num(Time.time - s.ParriedUntil)} 秒";

            // ⑤ まず地ならし（建物が近い・待ち時間の間は飛びかかりへ）
            if ((forceLevel || Time.time >= s.NextLevel) && TryLevel(c, target, why))
            {
                s.NextLevel = Time.time + ModerGroundConfig.F("mgLvCd", ModerGroundConfig.LevelCooldown);
                s.LastAttack = Time.time;
                s.SamplePos = pos;
                s.SampleTime = Time.time;
                s.NoPathSince = -1f;
                return;
            }
            if (forceLevel || Time.time < s.NextLeap) return;

            s.Leaping = true;
            s.LeapStart = Time.time;
            s.NextLeap = Time.time + ModerGroundConfig.F("mgLeapCd", ModerGroundConfig.LeapCooldown);
            s.NextTest = Time.time + test;
            s.LastAttack = Time.time;
            RandomFlyTimer(ai) = 0f;     // 飛び立ちの最中として数える（降りる判定と、空中の技を止める）
            c.TakeOff();
            Plugin.Log.LogInfo(Tag + $"飛びかかり: 飛ぶ（{why}・相手まで {ServerConfig.Num(dist)}m）");
        }

        // =========================================================== ⑤ 地ならし
        public const string LevelOpName = "everheim_moder_level";
        private static GameObject _levelHolder;
        private static TerrainOp _levelOp;
        private static readonly List<Piece> _tmpPieces = new List<Piece>();

        /// <summary>全員の機械で、部品帳にモデルの地ならしの部品を足す（ObjectDB.Awake と CopyOtherDB の後）。</summary>
        public static void RegisterLevelOp(ObjectDB db)
        {
            if (db == null || db.m_terrainOps == null) return;
            int hash = LevelOpName.GetStableHashCode();
            if (_levelOp == null)
            {
                // 設定は下で全部書き換えるので、もとは何でもよい（塗りの曲線などを持つ本物の部品を写すため）。鍬の「地面をならす」を優先
                TerrainOp src = null, anyLevel = null, any = null;
                var names = new List<string>();
                foreach (TerrainOp op in db.m_terrainOps)
                {
                    if (op == null || op.m_settings == null) continue;
                    if (names.Count < 16) names.Add(op.name + (op.m_settings.m_level ? "(L)" : "") + (op.m_settings.m_raise ? "(R)" : ""));
                    if (any == null) any = op;
                    if (op.m_settings.m_level && anyLevel == null) anyLevel = op;
                    if (src == null && op.name.StartsWith("mud_road", StringComparison.Ordinal)) src = op;
                }
                src = src ?? anyLevel ?? any;
                if (src == null)
                {
                    FirstN.Log("modergr_lvsrc", 3, Tag + $"地ならし: 部品帳の TerrainOp が {db.m_terrainOps.Count} 件で、写せる部品が無い（次の呼び出しで探し直す）");
                    return;
                }
                _levelHolder = new GameObject("everheim_moder_level_holder");
                _levelHolder.SetActive(false);                      // 型は動かさない（Awake を走らせない）
                UnityEngine.Object.DontDestroyOnLoad(_levelHolder);
                GameObject go = UnityEngine.Object.Instantiate(src.gameObject, _levelHolder.transform);
                go.name = LevelOpName;
                _levelOp = go.GetComponent<TerrainOp>();
                float r = ModerGroundConfig.LevelRadius.Value;
                TerrainOp.Settings st = _levelOp.m_settings;
                st.m_level = true;
                st.m_levelOffset = 0f;
                st.m_levelRadius = Mathf.Max(1f, r);
                st.m_square = false;
                st.m_raise = false;
                st.m_smooth = true;
                st.m_smoothRadius = Mathf.Max(1f, r) + 3f;
                st.m_smoothPower = 3f;
                st.m_paintRadius = Mathf.Max(1f, r);
                _levelOp.m_spawnOnPlaced = null;                     // 石や土を落とさない
                Plugin.Log.LogInfo(Tag + $"地ならしの部品を作った（もと {src.name}・半径 {ServerConfig.Num(st.m_levelRadius)}m・ならした縁を {ServerConfig.Num(st.m_smoothRadius)}m までなめらかに）" +
                                   $" 部品帳の TerrainOp {db.m_terrainOps.Count} 件: {string.Join(", ", names)}");
            }
            if (!db.m_terrainOps.Contains(_levelOp)) db.m_terrainOps.Add(_levelOp);
            db.m_terrainOpsByHash[hash] = _levelOp;
        }

        private static bool BuildingNear(Vector3 at, float r)
        {
            _tmpPieces.Clear();
            Piece.GetAllPiecesInRadius(at, r, _tmpPieces);
            foreach (Piece p in _tmpPieces) if (p != null && p.IsPlacedByPlayer()) return true;
            return false;
        }

        /// <summary>吠えて、足元と相手の側の地面をならし、周りの木と岩を砕く。建物が近い・部品が無いときは false（飛びかかりへ）。</summary>
        private static bool TryLevel(Character c, Character target, string why)
        {
            float r = ModerGroundConfig.F("mgLvR", ModerGroundConfig.LevelRadius);
            if (r <= 0f || _levelOp == null || target == null) return false;
            Vector3 at = c.transform.position;
            Vector3 fwd = target.transform.position - at;
            fwd.y = 0f;
            fwd = fwd.sqrMagnitude > 0.01f ? fwd.normalized : c.transform.forward;
            Vector3 ahead = at + fwd * r;
            ahead.y = at.y;
            if (BuildingNear(at, r + 4f) || BuildingNear(ahead, r + 4f))
            {
                FirstN.Log("modergr_lvbuild", 5, Tag + $"地ならし: 近くにプレイヤーの建物があるのでしない（{why}）→ 飛びかかりへ");
                return false;
            }
            float h0 = GroundAt(ahead);
            _lvAt = ahead; _lvBefore = h0; _lvTime = Time.time;
            UnityEngine.Object.Instantiate(_levelOp.gameObject, at, Quaternion.identity);       // Awake で地形を変えて自分で消える
            UnityEngine.Object.Instantiate(_levelOp.gameObject, ahead, Quaternion.identity);
            int broke = ClearObstacles(c, at, r) + ClearObstacles(c, ahead, r);

            // 吠える（挑発の動き）。動きが始まらなくても地ならし自体は済んでいる
            Humanoid h = c as Humanoid;
            if (h != null)
                foreach (ItemDrop.ItemData it in h.GetInventory().GetAllItems())
                    if (it.m_shared?.m_attack != null && it.m_shared.m_attack.m_attackAnimation == "attack_taunt")
                    {
                        h.EquipItem(it, false);
                        c.StartAttack(target, false);
                        break;
                    }
            ZRoutedRpc.instance?.InvokeRoutedRPC(ZRoutedRpc.Everybody, RpcQuake, at, r);
            Plugin.Log.LogInfo(Tag + $"地ならし（{why}・相手まで {ServerConfig.Num(Utils.DistanceXZ(target.transform.position, at))}m）: 半径 {ServerConfig.Num(r)}m を2か所・" +
                               $"足の高さ {ServerConfig.Num(at.y)}・前の地面 {ServerConfig.Num(h0)}→（次のコマで変わる）・砕いた木と岩 {broke}");
            return true;
        }

        private static float GroundAt(Vector3 p) => ZoneSystem.instance != null ? ZoneSystem.instance.GetGroundHeight(p) : p.y;

        private static readonly Collider[] _hits = new Collider[128];
        private static readonly HashSet<IDestructible> _seen = new HashSet<IDestructible>();
        private static int ClearObstacles(Character c, Vector3 at, float r)
        {
            int n = Physics.OverlapSphereNonAlloc(at + Vector3.up * 2f, r, _hits);
            _seen.Clear();
            int broke = 0;
            for (int i = 0; i < n && broke < 40; i++)
            {
                Collider col = _hits[i];
                if (col == null || col.GetComponentInParent<Character>() != null || col.GetComponentInParent<Piece>() != null) continue;
                IDestructible d = col.GetComponentInParent<IDestructible>();
                if (d == null || !_seen.Add(d)) continue;
                if (!(d is TreeBase || d is TreeLog || d is MineRock || d is MineRock5 || d is Destructible)) continue;
                HitData hit = new HitData();
                hit.m_damage.m_chop = 2000f;
                hit.m_damage.m_pickaxe = 2000f;
                hit.m_toolTier = 10;
                hit.m_point = col.ClosestPoint(at);
                Vector3 dir = hit.m_point - at;
                dir.y = 0f;
                hit.m_dir = dir.sqrMagnitude > 0.01f ? dir.normalized : Vector3.forward;
                hit.SetAttacker(c);
                d.Damage(hit);
                broke++;
            }
            return broke;
        }

        // 検証の印: 地ならしの 1.5 秒後に、前の地面の高さが変わったかを出す
        private static Vector3 _lvAt;
        private static float _lvBefore, _lvTime = -1f;

        private static void CheckGroundLater()
        {
            if (_lvTime < 0f || Time.time - _lvTime < 1.5f) return;
            _lvTime = -1f;
            float now = GroundAt(_lvAt);
            Plugin.Log.LogInfo(Tag + $"地ならしの結果: 前の地面 {ServerConfig.Num(_lvBefore)}→{ServerConfig.Num(now)}（差 {ServerConfig.Num(now - _lvBefore)}m）");
        }

        // =========================================================== ⑥ パリィ
        public const string RpcParried = "Everheim_ModerParried";

        /// <summary>パリィしたプレイヤーの機械で呼ぶ。モデルの持ち主へ知らせる。</summary>
        public static void OnParried(Character attacker)
        {
            if (attacker == null || !ModerRaid.ModerSet.Contains(attacker) || !ModerGroundConfig.IsOn()) return;
            if (ModerGroundConfig.F("mgParry", ModerGroundConfig.ParryDelay) <= 0f) return;
            ZNetView nv = attacker.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid()) return;
            ZDOID id = nv.GetZDO().m_uid;
            long owner = nv.GetZDO().GetOwner();
            if (nv.IsOwner()) ApplyParry(id);
            else ZRoutedRpc.instance?.InvokeRoutedRPC(owner, RpcParried, id);
        }

        private static void RPC_Parried(long sender, ZDOID id) => ApplyParry(id);

        private static void ApplyParry(ZDOID id)
        {
            GameObject go = ZNetScene.instance != null ? ZNetScene.instance.FindInstance(id) : null;
            Humanoid h = go != null ? go.GetComponent<Humanoid>() : null;
            if (h == null || !Applies(h)) return;
            float delay = ModerGroundConfig.F("mgParry", ModerGroundConfig.ParryDelay);
            Get(h).ParriedUntil = Time.time + delay;
            int n = 0;
            foreach (ItemDrop.ItemData it in h.GetInventory().GetAllItems())
            {
                if (IntervalFor(it) <= 0f) continue;
                // 使えるまでの残りを、少なくとも delay にする
                if (Remaining(it) < delay) { it.m_lastAttackTime = Time.time - (it.m_shared.m_aiAttackInterval - delay); n++; }
            }
            Plugin.Log.LogInfo(Tag + $"パリィされた: 次の技まで {ServerConfig.Num(delay)} 秒（遅らせた技 {n}）");
        }

        // =========================================================== ④ 着地の衝撃
        private static void Quake(Character c)
        {
            float r = ModerGroundConfig.F("mgQR", ModerGroundConfig.QuakeRadius);
            if (r <= 0f) return;
            Vector3 at = c.transform.position;
            _tmpChars.Clear();
            Character.GetCharactersInRange(at, r, _tmpChars);
            int n = 0;
            foreach (Character o in _tmpChars)
            {
                if (o == null || o == c || o.IsDead() || !BaseAI.IsEnemy(c, o)) continue;
                Vector3 dir = o.transform.position - at;
                dir.y = 0f;
                dir = dir.sqrMagnitude > 0.01f ? dir.normalized : c.transform.forward;
                HitData hit = new HitData();
                hit.m_blockable = true;   // 2026-11-21: 付け忘れで盾を抜けていた（HitData の既定は false）
                hit.m_dodgeable = true;
                hit.m_damage.m_blunt = ModerGroundConfig.F("mgQB", ModerGroundConfig.QuakeBlunt);
                hit.m_damage.m_frost = ModerGroundConfig.F("mgQF", ModerGroundConfig.QuakeFrost);
                hit.m_pushForce = ModerGroundConfig.F("mgQP", ModerGroundConfig.QuakePush);
                hit.m_staggerMultiplier = 1f;
                hit.m_point = o.GetCenterPoint();
                hit.m_dir = (dir + Vector3.up * 0.4f).normalized;
                hit.m_hitType = HitData.HitType.EnemyHit;
                hit.SetAttacker(c);
                o.Damage(hit);
                n++;
            }
            ZRoutedRpc.instance?.InvokeRoutedRPC(ZRoutedRpc.Everybody, RpcQuake, at, r);
            Plugin.Log.LogInfo(Tag + $"着地の衝撃: 半径 {ServerConfig.Num(r)}m・当てた {n} 体（打撃 {ServerConfig.Num(ModerGroundConfig.F("mgQB", ModerGroundConfig.QuakeBlunt))}＋冷気 {ServerConfig.Num(ModerGroundConfig.F("mgQF", ModerGroundConfig.QuakeFrost))}・押し出し {ServerConfig.Num(ModerGroundConfig.F("mgQP", ModerGroundConfig.QuakePush))}）");
        }

        public static void RegisterRpcs()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.Register<Vector3, float>(RpcQuake, RPC_Quake);
            ZRoutedRpc.instance.Register<ZDOID>(RpcParried, RPC_Parried);
        }

        /// <summary>全員の画面: 冷気のブレスが地面に当たったときの見た目を輪に並べ、画面を揺らす。</summary>
        private static void RPC_Quake(long sender, Vector3 at, float r)
        {
            try
            {
                if (GameCamera.instance != null) GameCamera.instance.AddShake(at, r * 4f, 3f, false);
                EffectList fx = BreathTerrainEffect();
                if (fx == null) { FirstN.Log("modergr_fx", 1, Tag + "着地の見た目: 冷気のブレスの効果が見つからない（揺れだけ）"); return; }
                fx.Create(at, Quaternion.identity);
                for (int i = 0; i < 6; i++)
                {
                    float a = i * Mathf.PI / 3f;
                    Vector3 p = at + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (r * 0.6f);
                    if (ZoneSystem.instance != null) p.y = ZoneSystem.instance.GetGroundHeight(p);
                    fx.Create(p, Quaternion.identity);
                }
            }
            catch (Exception e) { FirstN.Log("modergr_fx_err", 2, Tag + "着地の見た目を出せなかった: " + e.Message); }
        }

        private static EffectList _fx;
        private static EffectList BreathTerrainEffect()
        {
            if (_fx != null) return _fx;
            GameObject go = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab("dragon_coldbreath") : null;
            if (go == null && ObjectDB.instance != null) go = ObjectDB.instance.GetItemPrefab("dragon_coldbreath");
            ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
            if (d == null) return null;
            ItemDrop.ItemData.SharedData sh = d.m_itemData.m_shared;
            if (sh.m_hitTerrainEffect != null && sh.m_hitTerrainEffect.HasEffects()) _fx = sh.m_hitTerrainEffect;
            else if (sh.m_hitEffect != null && sh.m_hitEffect.HasEffects()) _fx = sh.m_hitEffect;
            return _fx;
        }
    }

    [HarmonyPatch(typeof(MonsterAI), nameof(MonsterAI.UpdateAI))]
    public static class MonsterAI_UpdateAI_ModerGround
    {
        private static void Postfix(MonsterAI __instance, float dt)
        {
            try { if (ModerRaid.ModerSet.Count > 0) ModerGround.AfterUpdateAI(__instance, dt); }
            catch (Exception e) { FirstN.Log("modergr_tick", 3, ModerGround.Tag + "毎フレームの処理に失敗: " + e); }
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.EquipBestWeapon))]
    public static class Humanoid_EquipBestWeapon_ModerGround
    {
        private static void Postfix(Humanoid __instance, Character targetCreature)
        {
            try { if (ModerRaid.ModerSet.Count > 0) ModerGround.AfterEquipBest(__instance, targetCreature); }
            catch (Exception e) { FirstN.Log("modergr_equip_err", 3, ModerGround.Tag + "構え直しに失敗: " + e); }
        }
    }

    [HarmonyPatch(typeof(Attack), nameof(Attack.Start))]
    public static class Attack_Start_ModerGround
    {
        private static void Postfix(bool __result, Humanoid ___m_character, ItemDrop.ItemData ___m_weapon)
        {
            if (!__result || ___m_weapon == null || ___m_character == null) return;
            try { ModerGround.OnAttackStarted(___m_character, ___m_weapon); }
            catch (Exception e) { FirstN.Log("modergr_atk_err", 3, ModerGround.Tag + "技の間隔の処理に失敗: " + e); }
        }
    }

    /// <summary>パリィの成立を、本体の条件（盾のパリィ倍率 &gt; 1・構えて 0.25 秒以内）で前置きで取り、受けられた後に知らせる。</summary>
    [HarmonyPatch(typeof(Humanoid), "BlockAttack")]
    public static class Humanoid_BlockAttack_ModerGround
    {
        private static readonly AccessTools.FieldRef<Humanoid, float> BlockTimer = AccessTools.FieldRefAccess<Humanoid, float>("m_blockTimer");
        private static readonly Func<Humanoid, ItemDrop.ItemData> GetCurrentBlocker =
            AccessTools.MethodDelegate<Func<Humanoid, ItemDrop.ItemData>>(AccessTools.Method(typeof(Humanoid), "GetCurrentBlocker"));   // protected なので反射で呼ぶ

        private static void Prefix(Humanoid __instance, Character attacker, out bool __state)
        {
            __state = false;
            try
            {
                if (attacker == null || !ModerRaid.ModerSet.Contains(attacker)) return;
                ItemDrop.ItemData b = GetCurrentBlocker(__instance);
                float t = BlockTimer(__instance);
                __state = b != null && b.m_shared.m_timedBlockBonus > 1f && t != -1f && t < 0.25f;
            }
            catch { __state = false; }
        }

        private static void Postfix(bool __result, Character attacker, bool __state)
        {
            if (!__result || !__state) return;
            try { ModerGround.OnParried(attacker); }
            catch (Exception e) { FirstN.Log("modergr_parry_err", 3, ModerGround.Tag + "パリィの処理に失敗: " + e); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_ModerGround
    {
        private static void Postfix(ObjectDB __instance)
        {
            try { ModerGround.RegisterLevelOp(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(ModerGround.Tag + "地ならしの部品を足せなかった: " + e); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ObjectDB_CopyOtherDB_ModerGround
    {
        private static void Postfix(ObjectDB __instance)
        {
            try { ModerGround.RegisterLevelOp(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(ModerGround.Tag + "地ならしの部品を足せなかった: " + e); }
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    public static class Game_Start_ModerGround
    {
        private static void Postfix()
        {
            try { ModerGround.RegisterRpcs(); }
            catch (Exception e) { Plugin.Log.LogWarning(ModerGround.Tag + "RPC を登録できなかった: " + e); }
        }
    }
}
