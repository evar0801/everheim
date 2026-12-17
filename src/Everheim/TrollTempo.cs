using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// トロルの技の間合いの手触り（2026-11-21 作者）。
    ///   作者の言葉:「丸太攻撃をした後、すぐに次の丸太攻撃に移る可能性を50%の確率で用意しておいて。」
    ///   「素手で殴った時、丸太の攻撃(バニラの殴りの後隙のこと)みたいな後隙の2分の1で次の攻撃に移るようにしてほしい。足でけるのは丸太と同じ後隙でいいよ。」
    ///
    /// 後隙の正体（逆コンパイルで確認）: 「攻撃中」は Humanoid.InAttack ＝アニメーターの attack の印の動きが流れている間。
    ///   当たった後もその動きの残りが終わるまで次の技を出せず、終わった後も MonsterAI.SelectBestAttack が
    ///   1秒おき（m_updateWeaponTimer）にしか技を選び直さない。この2つで後隙ができている。
    ///
    /// ① 丸太の連撃: 丸太（swing_logv / swing_logh）を振り終えた瞬間に LogChainChance で、丸太を構え直し、間隔を明けた状態にして保つ。
    ///    次のフレームで、届く距離なら続けてもう1回振る。連撃の後は連撃しない（無限に続けない）。
    /// ② 素手の後隙: 殴り（punch）・叩きつけ（attack）は、当たった後の動きの残りが「丸太の後隙 × UnarmedRecoverRatio（0.5）」になる速さで流し
    ///    （速くするだけ・最大4倍）、振り終えた後の選び直しの待ちも UnarmedReselectScale 倍にする。丸太はバニラのまま。
    ///    蹴り（everheim_troll_kick）も 2026-11-21 から素手の組（作者「素手の時と同じ扱いにして。すぐに攻撃ね」。その前の「丸太と同じ後隙まで遅く」は取り下げ）。
    ///    複製の実測（2026-11-21）: 当たってから終わるまで 丸太 約2.2秒・蹴り 約1.3秒・殴り 約0.9秒・叩きつけ 約3.6秒。
    ///    なので殴りはもともと丸太の半分（約1.1秒）より短く触らず、叩きつけを約3.3倍速にする。
    ///
    /// 走るのはトロルの持ち主の端末（MonsterAI.UpdateAI・Humanoid.OnAttackTrigger は持ち主でだけ回る）。
    /// 動きの速さは ZSyncAnimation が ZDO で全員に配るので、ほかの端末でも同じ速さに見える。
    /// </summary>
    internal static class TrollTempo
    {
        private sealed class State
        {
            public bool WasInAttack;
            public string Anim = "";
            public bool Chained;       // 今振っているのが連撃（その後は連撃しない）
            public bool ChainNext;     // 次に始まる丸太は連撃
            public float StartAt;
            public float TriggerAt = -1f;
            public bool Fast;
            public float SpeedUsed = 1f;
            public bool SlowNext;      // 次に始まる殴りは遅い殴り
            public bool Slow;          // 今振っているのが遅い殴り
            public bool Retreating;
            public Vector3 RetreatFrom;
            public float LastHealth = -1f;
            public float LastHurtAt = -999f;
        }

        private static readonly ConditionalWeakTable<Humanoid, State> States = new ConditionalWeakTable<Humanoid, State>();
        private static readonly AccessTools.FieldRef<MonsterAI, float> WeaponTimer = AccessTools.FieldRefAccess<MonsterAI, float>("m_updateWeaponTimer");

        private static bool On => TrollCombatConfig.Enabled != null && ServerConfig.GetInt("trEnabled", TrollCombatConfig.Enabled.Value ? 1 : 0) == 1;

        private static bool Applies(Humanoid h) => h != null && TrollCombat.IsTroll(Utils.GetPrefabName(h.gameObject));

        internal static bool IsLogAnim(string an) => an == "swing_logv" || an == "swing_logh";
        // 2026-11-21 作者「トロルの蹴り、外れたときがなんかめっちゃ遅い。素手の時と同じ扱いにして。すぐに攻撃ね」→ 蹴りも素手の組（後隙は丸太の半分・選び直しの待ちも半分）。
        //   それまでの「丸太と同じ後隙まで遅く流す」（KickRecoverRatio・trKickRecR）は読まなくなった。
        private static bool IsFastAnim(string an) => an == "punch" || an == "attack" || an == "everheim_troll_kick";

        private static string AnimOf(ItemDrop.ItemData it) => it?.m_shared?.m_attack?.m_attackAnimation ?? "";

        private static void SetSpeed(Humanoid h, float f)
        {
            ZSyncAnimation z = h.GetComponent<ZSyncAnimation>();
            if (z != null) z.SetSpeed(f);
        }

        /// <summary>当たりの合図（持ち主）。殴り・叩きつけは、ここから動きの残りを速く流す。</summary>
        public static void OnTrigger(Humanoid h)
        {
            if (!On || !Applies(h) || !States.TryGetValue(h, out State s) || !s.WasInAttack || s.TriggerAt >= 0f) return;
            s.TriggerAt = Time.time;
            s.SpeedUsed = 1f;
            float sp;
            if (IsFastAnim(s.Anim))
            {
                // 丸太の後隙 × 割合 に合う速さ（速くするだけ・最大4倍）
                float ratio = ServerConfig.GetFloat("trUnRecR", TrollCombatConfig.UnarmedRecoverRatio.Value);
                float want = LogTail() * Mathf.Clamp(ratio, 0.1f, 1f);
                sp = want > 0.05f ? Mathf.Clamp(NaturalTail(s.Anim) / want, 1f, 4f) : 1f;
            }
            else return;
            // 遅い殴りは振りかぶりを遅く流しているので、当たった瞬間に必ず速さを入れ直す（1 倍でも戻す）。
            // 2026-11-21 の複製: 戻さずに抜けていて、遅い殴りの後隙が 4.08 秒（普通の殴りは 0.45〜1.16 秒）に延びていた。
            if (s.Slow)
            {
                SetSpeed(h, sp);
                s.Fast = true;
                s.SpeedUsed = sp;
                return;
            }
            if (Mathf.Abs(sp - 1f) < 0.001f) return;
            SetSpeed(h, sp);
            s.Fast = true;
            s.SpeedUsed = sp;
        }

        // 当たってから動きが終わるまでの、元の速さでの長さ（秒）。初期値は複製の実測（2026-11-21 combat_probe troll_throw_20261121_113112）。
        // 遊んでいる間も実測（観測した長さ × 掛けた速さ）で少しずつ合わせ直す。
        private static readonly System.Collections.Generic.Dictionary<string, float> Tails = new System.Collections.Generic.Dictionary<string, float>
        {
            { "swing_logv", 2.18f }, { "swing_logh", 2.30f }, { "punch", 0.90f }, { "attack", 3.58f }, { "everheim_troll_kick", 1.31f },
        };

        private static float NaturalTail(string an) => Tails.TryGetValue(an, out float t) ? t : 0f;
        private static float LogTail() => (NaturalTail("swing_logv") + NaturalTail("swing_logh")) * 0.5f;

        private static void Learn(string an, float natural)
        {
            if (natural < 0.1f || natural > 8f || !Tails.TryGetValue(an, out float old)) return;
            Tails[an] = old * 0.8f + natural * 0.2f;
        }

        /// <summary>毎フレーム（持ち主）。技の始まりと終わりを見張る。</summary>
        private sealed class Who { public Humanoid H; }
        private static readonly ConditionalWeakTable<MonsterAI, Who> Trolls = new ConditionalWeakTable<MonsterAI, Who>();

        public static void AfterUpdateAI(MonsterAI ai)
        {
            // 全部の敵で毎フレーム回るので、トロルかどうかは敵ごとに1回だけ調べて覚える
            Humanoid h = Trolls.GetValue(ai, a =>
            {
                Humanoid x = a.GetComponent<Humanoid>();
                return new Who { H = Applies(x) ? x : null };
            }).H;
            if (h == null) return;
            State s = States.GetOrCreateValue(h);
            bool inAtk = h.InAttack();
            if (inAtk && !s.WasInAttack)
            {
                s.Anim = AnimOf(h.GetCurrentWeapon());
                s.StartAt = Time.time;
                s.TriggerAt = -1f;
                s.Chained = s.ChainNext && IsLogAnim(s.Anim);
                s.ChainNext = false;
                s.Slow = s.SlowNext && s.Anim == "punch";
                s.SlowNext = false;
                if (s.Slow)
                {
                    float sp = Mathf.Clamp(ServerConfig.GetFloat("trSlowP", TrollCombatConfig.SlowPunchSpeed.Value), 0.25f, 1f);
                    SetSpeed(h, sp);
                    s.Fast = true;
                    FirstN.Log("tr_slowpunch", 15, $"[Everheim/トロル] 遅い殴り（振りかぶり x{ServerConfig.Num(sp)}）");
                }
            }
            else if (!inAtk && s.WasInAttack)
            {
                OnAttackEnd(h, ai, s);
            }
            s.WasInAttack = inAtk;
            Retreat(h, ai, s);
        }

        /// <summary>体力が減って近くにプレイヤーがいなければ、離れ続けて回復する（持ち主）。</summary>
        private static void Retreat(Humanoid h, MonsterAI ai, State s)
        {
            float hp = h.GetHealth();
            if (s.LastHealth >= 0f && hp < s.LastHealth - 0.01f) s.LastHurtAt = Time.time;
            s.LastHealth = hp;
            float line = ServerConfig.GetFloat("trRetHp", TrollCombatConfig.RetreatHealth.Value);
            if (!On || line <= 0f || h.IsDead() || h.InAttack() || FleeM == null) { s.Retreating = false; return; }
            float pct = h.GetHealthPercentage();
            float range = ServerConfig.GetFloat("trRetRange", TrollCombatConfig.RetreatNoPlayerRange.Value);
            bool playerNear = Player.IsPlayerInRange(h.transform.position, range);
            if (!s.Retreating && pct <= line && !playerNear)
            {
                Character tgt = ai.GetTargetCreature();
                s.RetreatFrom = tgt != null ? tgt.transform.position : h.transform.position - h.transform.forward * 5f;
                s.Retreating = true;
                FirstN.Log("tr_retreat", 10, $"[Everheim/トロル] 近くにプレイヤーがいないので離れて回復する（体力 {pct * 100f:0}%）");
            }
            if (!s.Retreating) return;
            if (playerNear || pct >= 0.999f) { s.Retreating = false; return; }
            FleeM.Invoke(ai, new object[] { Time.deltaTime, s.RetreatFrom });
            float quiet = ServerConfig.GetFloat("trRetQuiet", TrollCombatConfig.RetreatQuietSec.Value);
            float regen = ServerConfig.GetFloat("trRetRegen", TrollCombatConfig.RetreatRegenPerSec.Value);
            if (regen > 0f && Time.time - s.LastHurtAt >= quiet)
            {
                h.Heal(h.GetMaxHealth() * regen * Time.deltaTime, false);
                s.LastHealth = h.GetHealth();
            }
        }

        private static readonly System.Reflection.MethodInfo FleeM = AccessTools.Method(typeof(BaseAI), "Flee", new[] { typeof(float), typeof(Vector3) });

        private sealed class Opt { public string Key; public float W; public ItemDrop.ItemData It; }

        /// <summary>殴りの直後に、重みで次の技を選んで構える。選んだ技は間隔を明けて保つ（遅い殴りは殴りを構え直す）。</summary>
        private static void PunchFollow(Humanoid h, MonsterAI ai, State s, float now)
        {
            string spec = ServerConfig.GetString("trPunchFol", TrollCombatConfig.PunchFollowWeights.Value);
            if (string.IsNullOrWhiteSpace(spec) || ai.GetTargetCreature() == null) return;
            var opts = new System.Collections.Generic.List<Opt>();
            foreach (string part in spec.Split(','))
            {
                string[] kv = part.Split('=');
                if (kv.Length != 2) continue;
                if (!float.TryParse(kv[1].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float w) || w <= 0f) continue;
                string key = kv[0].Trim();
                if (key == "none") { opts.Add(new Opt { Key = key, W = w }); continue; }
                string an = key == "slowpunch" ? "punch" : key == "kick" ? "everheim_troll_kick" : key;
                ItemDrop.ItemData best = null;
                foreach (ItemDrop.ItemData it in h.GetInventory().GetAllItems())
                {
                    if (!it.IsWeapon() || AnimOf(it) != an || !ai.CanUseAttack(it)) continue;
                    if (key != "slowpunch" && now - it.m_lastAttackTime < it.m_shared.m_aiAttackInterval) continue;
                    if (best == null || it.m_shared.m_aiAttackInterval > best.m_shared.m_aiAttackInterval) best = it;   // 畳みかけの複製より元の技を選ぶ
                }
                if (best != null) opts.Add(new Opt { Key = key, W = w, It = best });
            }
            float sum = 0f;
            foreach (Opt o in opts) sum += o.W;
            if (sum <= 0f) return;
            float r = UnityEngine.Random.value * sum;
            Opt pick = opts[opts.Count - 1];
            foreach (Opt o in opts) { r -= o.W; if (r <= 0f) { pick = o; break; } }
            if (pick.It == null) return;
            if (pick.Key == "slowpunch")
            {
                pick.It.m_lastAttackTime = now - pick.It.m_shared.m_aiAttackInterval - 0.1f;
                s.SlowNext = true;
            }
            h.EquipItem(pick.It, true);
            Humanoid_EquipBestWeapon_TrollUnarmed.SetHold(h, pick.It, 2.5f);
            FirstN.Log("tr_punchfol", 20, $"[Everheim/トロル] 殴りの後に続ける: {pick.Key}");
        }

        private static void OnAttackEnd(Humanoid h, MonsterAI ai, State s)
        {
            float now = Time.time;
            if (s.Fast)
            {
                SetSpeed(h, 1f);
                s.Fast = false;
            }
            if (!On) return;
            string tail = "-";
            if (s.TriggerAt >= 0f)
            {
                float seen = now - s.TriggerAt;
                tail = ServerConfig.Num(seen);
                // 連撃（構え直した直後）は動きの入り方が違うことがあるので学ばない
                if (!s.Chained) Learn(s.Anim, seen * s.SpeedUsed);
            }
            FirstN.Log("tr_tempo", 30,
                $"[Everheim/トロル] 技の終わり {s.Anim}（始めから {ServerConfig.Num(now - s.StartAt)} 秒・当たりから {tail} 秒・速さ x{ServerConfig.Num(s.SpeedUsed)}）" + (s.Chained ? "・連撃" : ""));
            s.SpeedUsed = 1f;

            if (IsFastAnim(s.Anim))
            {
                float k = ServerConfig.GetFloat("trUnResel", TrollCombatConfig.UnarmedReselectScale.Value);
                ref float t = ref WeaponTimer(ai);
                if (k < 1f && t > 0f) t *= Mathf.Max(0f, k);
                bool wasSlow = s.Slow;
                s.Slow = false;
                if (s.Anim == "punch" && !wasSlow) PunchFollow(h, ai, s, now);
                return;
            }

            if (!IsLogAnim(s.Anim) || s.Chained) return;
            float p = ServerConfig.GetFloat("trLogChain", TrollCombatConfig.LogChainChance.Value);
            if (p <= 0f || UnityEngine.Random.value >= p) return;
            if (ai.GetTargetCreature() == null) return;

            // 丸太（縦・横）のどちらかを構え直し、間隔を明けた状態にする
            ItemDrop.ItemData pick = null;
            int n = 0;
            foreach (ItemDrop.ItemData it in h.GetInventory().GetAllItems())
            {
                if (!it.IsWeapon() || !IsLogAnim(AnimOf(it)) || !ai.CanUseAttack(it)) continue;
                n++;
                if (UnityEngine.Random.Range(0, n) == 0) pick = it;   // 等確率で1つ
            }
            if (pick == null) return;
            pick.m_lastAttackTime = now - pick.m_shared.m_aiAttackInterval - 0.1f;
            h.EquipItem(pick, true);
            Humanoid_EquipBestWeapon_TrollUnarmed.SetHold(h, pick, 2f);
            s.ChainNext = true;
            FirstN.Log("tr_logchain", 15, $"[Everheim/トロル] 丸太の連撃: {s.Anim} → {AnimOf(pick)}");
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.OnAttackTrigger))]
    public static class Humanoid_OnAttackTrigger_TrollTempo
    {
        private static void Postfix(Humanoid __instance)
        {
            try { TrollTempo.OnTrigger(__instance); }
            catch (Exception e) { FirstN.Log("tr_tempo_trig_err", 3, "[Everheim/トロル] 当たりの合図の処理で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(MonsterAI), nameof(MonsterAI.UpdateAI))]
    public static class MonsterAI_UpdateAI_TrollTempo
    {
        private static void Postfix(MonsterAI __instance)
        {
            try { TrollTempo.AfterUpdateAI(__instance); }
            catch (Exception e) { FirstN.Log("tr_tempo_err", 3, "[Everheim/トロル] 技の間合いの処理で落ちた: " + e.Message); }
        }
    }
}
