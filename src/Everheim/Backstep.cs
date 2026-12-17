using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 跳び退き（バックステップ）の部品（節 `280_Backstep`・2026-11-21）。
    ///
    /// 作者の言葉:「蠅取りのバッグステップを活かして、プレイヤーのスキルや、mobのモーションに使えないかためしたい。APIみたいに作れる？」
    ///
    /// ## 蠅取りの跳び退きは何でできているか（MonsterLabZ を読んだ結果）
    /// <code>
    ///   GreenSpider（$enemy_jumpingspider）の持ち物 spider_dodgeb（種類＝なし・トリガー dodgeb・aiAttackRange 4）
    ///     → Animator の状態 Dodge Back（速さ×1.4）→ クリップ Spider_Dash_Back 0.8333秒
    ///     → クリップの root motion: 始点 z=+0.03 → 終点 z=−3.47（後ろへ 3.5m）
    ///   MonsterLabZ.dll の C# には跳び退きの処理が無い（攻撃の品を登録しているだけ）。動きは全部クリップの root motion。
    /// </code>
    /// ⇒ 後ろへ 3.5m を 0.8333÷1.4＝約0.6秒。左右（Spider_Dash_Left/Right）も 3.5m。
    /// 🔴 クリップはクモの骨格（Generic）専用なので、プレイヤー（Humanoid）や他の敵には流せない。
    ///    だから借りるのは「軌跡（距離と時間）」で、動かし方は蠅取りと同じ root motion の経路に乗せる。
    ///
    /// ## 動かし方（本体の `Character` を読んだ結果）
    /// `UpdateWalking` / `UpdateFlying` の中の `ApplyRootMotion` が「`m_rootMotion`×55 が今の速さより大きければ、それを速さにする」。
    /// 跳び退きの間だけ、その直前に `m_rootMotion` へ目標の速さ÷55 を書き、`m_moveDir`（歩く入力）を 0 にする。
    /// 🔴 `AddRootMotion` は攻撃中・回避中・エモート中しか受け付けないので、欄へ直接書く。
    /// 🔴 速度（Rigidbody）を外から1回入れる形は、接地中は歩きの処理（`AddForce(VelocityChange)`）に毎フレーム戻されるので使わない。
    /// 🔴 物理は持ち主の端末が持つ。持ち主でない端末からは呼べない（false を返す）。
    ///
    /// ## 呼び方（API）
    /// <code>
    ///   Backstep.Back(who)                         // 向いている向きの真後ろへ、蠅取りと同じ 3.5m・約0.6秒
    ///   Backstep.AwayFrom(who, attacker.position)  // ある点から離れる向きへ
    ///   Backstep.Do(who, dir, dist, time, trigger) // 向き・距離（m）・時間（秒）・鳴らすアニメのトリガー（任意）を全部指定
    ///   Backstep.Active(who)                       // 跳び退きの最中か
    /// </code>
    /// 呼んでいるところ: ①技の表（techniques.tsv）の anim 列が `backstep[:距離[:秒]]` の技（SkillSystem.cs の Techniques.TryUse）
    /// ②この節の Mobs に名前を書いた敵が、近くから殴られたとき（下の RPC_Damage の後）③録画の回 Player:backstep / Player:backstep_foe。
    /// </summary>
    internal static class BackstepConfig
    {
        public const string Section = "280_Backstep";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> Distance;
        public static ConfigEntry<float> Duration;
        public static ConfigEntry<float> Ease;
        public static ConfigEntry<string> Mobs;
        public static ConfigEntry<float> MobChance;
        public static ConfigEntry<float> MobCooldown;
        public static ConfigEntry<float> MobReach;
        public static ConfigEntry<int> SkillSp;
        public static ConfigEntry<float> SkillInvincible;
        public static ConfigEntry<float> SkillStamina;
        public static ConfigEntry<string> SkillAnimation;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "跳び退き（バックステップ）の部品を使うか。false にすると、技・敵・録画のどこから呼んでも何もしない。");
            Distance = config.Bind(Section, "Distance", Backstep.SpiderDistance,
                "距離を指定せずに呼んだときの距離（m）。既定は蠅取り（MonsterLabZ の GreenSpider）の跳び退きと同じ 3.5。");
            Duration = config.Bind(Section, "Duration", Backstep.SpiderDuration,
                "時間を指定せずに呼んだときの時間（秒）。既定は蠅取りと同じ約0.6（クリップ 0.8333秒 × 速さ1.4）。");
            Ease = config.Bind(Section, "Ease", 1f,
                "速さの落ち方。0＝ずっと同じ速さ、1＝出だしが平均の1.5倍で終わりが0.5倍。距離は変わらない。");
            Mobs = config.Bind(Section, "Mobs", "",
                "近くから殴られたときに跳び退く敵の prefab の名前（カンマ区切り）。`名前:トリガー` と書くと、そのアニメのトリガーも鳴らす。\n" +
                "空なら敵は跳び退かない。例: Greydwarf,Skeleton");
            MobChance = config.Bind(Section, "MobChance", 0.35f, "殴られたときに跳び退く確率（0〜1）。");
            MobCooldown = config.Bind(Section, "MobCooldown", 4f, "同じ敵が次に跳び退けるまでの秒数。");
            MobReach = config.Bind(Section, "MobReach", 3.5f, "殴った相手がこの距離（m）より近いときだけ跳び退く（弓で撃たれたときは跳ばない）。");

            SkillSp = config.Bind(Section, "SkillSp", 3,
                "回避の仲間「跳び退き」を覚える SP（スキルの画面のアクティブ・ステップと同じ値段）。");
            SkillInvincible = config.Bind(Section, "SkillInvincibleSeconds", 0.25f,
                "跳び退きの出だしの無敵（秒）。バニラの回避と同じく、避けられる攻撃だけを受けない。");
            SkillStamina = config.Bind(Section, "SkillStaminaMult", 1f,
                "跳び退きのスタミナ（バニラの回避と同じ量 × この倍率）。");
            SkillAnimation = config.Bind(Section, "SkillAnimation", "bundle:backstep",
                "跳び退きの体の動き（`bundle:<名前>` は PlayerMotions の .pmotion・空なら動きを鳴らさない）。各自の端末の設定。");
            ServerConfig.Register("bsSp", () => SkillSp.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ServerConfig.Register("bsInv", () => ServerConfig.Num(SkillInvincible.Value));
            ServerConfig.Register("bsSta", () => ServerConfig.Num(SkillStamina.Value));
            ServerConfig.Register("bsOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("bsDist", () => ServerConfig.Num(Distance.Value));
            ServerConfig.Register("bsTime", () => ServerConfig.Num(Duration.Value));
            ServerConfig.Register("bsEase", () => ServerConfig.Num(Ease.Value));
            ServerConfig.Register("bsMobs", () => Mobs.Value ?? "");
            ServerConfig.Register("bsMobP", () => ServerConfig.Num(MobChance.Value));
            ServerConfig.Register("bsMobCd", () => ServerConfig.Num(MobCooldown.Value));
            ServerConfig.Register("bsMobR", () => ServerConfig.Num(MobReach.Value));
        }
    }

    internal static class Backstep
    {
        public const string Tag = "[Everheim/backstep]";

        /// <summary>蠅取りの Spider_Dash_Back の root motion（後ろへの距離・m）。</summary>
        public const float SpiderDistance = 3.5f;
        /// <summary>蠅取りの跳び退きの時間（秒）＝クリップ 0.8333秒 ÷ 状態の速さ 1.4。</summary>
        public const float SpiderDuration = 0.8333f / 1.4f;
        /// <summary>本体の `ApplyRootMotion` が `m_rootMotion` に掛ける数。</summary>
        private const float RootMotionScale = 55f;

        private sealed class Run
        {
            public Vector3 Dir, P0;
            public float Dist, Dur, Ease, T0;
            public string Why;
        }

        private static readonly Dictionary<Character, Run> _runs = new Dictionary<Character, Run>();

        private static readonly AccessTools.FieldRef<Character, Vector3> _rootMotion = AccessTools.FieldRefAccess<Character, Vector3>("m_rootMotion");
        private static readonly AccessTools.FieldRef<Character, Vector3> _moveDir = AccessTools.FieldRefAccess<Character, Vector3>("m_moveDir");
        private static readonly AccessTools.FieldRef<Character, Rigidbody> _body = AccessTools.FieldRefAccess<Character, Rigidbody>("m_body");
        private static readonly AccessTools.FieldRef<Character, ZSyncAnimation> _zanim = AccessTools.FieldRefAccess<Character, ZSyncAnimation>("m_zanim");

        public static bool On => BackstepConfig.Enabled != null && ServerConfig.GetInt("bsOn", BackstepConfig.Enabled.Value ? 1 : 0) == 1;
        public static float DefaultDistance => ServerConfig.GetFloat("bsDist", BackstepConfig.Distance != null ? BackstepConfig.Distance.Value : SpiderDistance);
        public static float DefaultDuration => ServerConfig.GetFloat("bsTime", BackstepConfig.Duration != null ? BackstepConfig.Duration.Value : SpiderDuration);

        /// <summary>向いている向きの真後ろへ跳び退く。dist・time が 0 以下なら設定の既定（蠅取りと同じ）。</summary>
        public static bool Back(Character who, float dist = -1f, float time = -1f, string trigger = null, string why = "")
            => who != null && Do(who, -who.transform.forward, dist, time, trigger, why);

        /// <summary>点 from から離れる向きへ跳び退く（殴った相手・技の中心など）。</summary>
        public static bool AwayFrom(Character who, Vector3 from, float dist = -1f, float time = -1f, string trigger = null, string why = "")
            => who != null && Do(who, who.transform.position - from, dist, time, trigger, why);

        /// <summary>
        /// 跳び退きを始める。dir は水平に直して使う（長さは問わない）。dist（m）・time（秒）が 0 以下なら設定の既定。
        /// trigger を渡すと、そのアニメのトリガーも鳴らす（その生き物の Animator に無い名前なら何も起きない）。
        /// 持ち主の端末でだけ動く。始められたら true。
        /// </summary>
        public static bool Do(Character who, Vector3 dir, float dist = -1f, float time = -1f, string trigger = null, string why = "")
        {
            if (!On || who == null || who.IsDead() || !who.IsOwner()) return false;
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-4f) dir = -who.transform.forward;
            dir.y = 0f;
            if (dir.sqrMagnitude < 1e-4f) return false;
            if (dist <= 0f) dist = DefaultDistance;
            if (time <= 0f) time = DefaultDuration;
            time = Mathf.Max(0.05f, time);
            float ease = Mathf.Clamp(ServerConfig.GetFloat("bsEase", BackstepConfig.Ease != null ? BackstepConfig.Ease.Value : 1f), 0f, 1.9f);
            if (_runs.Count > 64)
                foreach (Character k in new List<Character>(_runs.Keys))
                    if (k == null) _runs.Remove(k);
            _runs[who] = new Run { Dir = dir.normalized, P0 = who.transform.position, Dist = dist, Dur = time, Ease = ease, T0 = Time.time, Why = why ?? "" };
            if (!string.IsNullOrEmpty(trigger))
            {
                ZSyncAnimation z = _zanim(who);
                if (z != null) z.SetTrigger(trigger);
            }
            FirstN.Log("bs_start", 20, $"{Tag} {who.name} が跳び退き始めた: 予定 {ServerConfig.Num(dist)}m・{ServerConfig.Num(time)}秒 理由={why}");
            return true;
        }

        /// <summary>跳び退きの最中か。</summary>
        public static bool Active(Character who) => who != null && _runs.ContainsKey(who);

        /// <summary>`UpdateWalking` / `UpdateFlying` の前に呼ぶ。最中なら、この物理の1コマの root motion を書く。</summary>
        internal static void Drive(Character c)
        {
            if (_runs.Count == 0 || c == null) return;
            Run r;
            if (!_runs.TryGetValue(c, out r)) return;
            float since = Time.time - r.T0;
            float u = since / r.Dur;
            if (u >= 1f || c.IsDead())
            {
                _runs.Remove(c);
                Vector3 d = c.transform.position - r.P0;
                d.y = 0f;
                FirstN.Log("bs_end", 20, $"{Tag} {c.name} が跳び退いた: {ServerConfig.Num(d.magnitude)}m（予定 {ServerConfig.Num(r.Dist)}m）・" +
                                         $"{ServerConfig.Num(since)}秒（予定 {ServerConfig.Num(r.Dur)}秒） 理由={r.Why}");
                return;
            }
            // 次の物理の1コマの終わりに居たい位置（予定の軌跡）まで、今の位置から取り返す速さにする。
            // 🔴 速さを予定どおりに入れるだけだと、始まりの1コマの遅れで 3.5m が 3.30m になった（2026-11-21 の録画）。位置を追うと遅れを次のコマで取り返す。
            float avg = r.Dist / r.Dur;
            float dt = Mathf.Max(0.005f, Time.fixedDeltaTime);
            float uNext = Mathf.Min(1f, (since + dt) / r.Dur);
            float moved = Vector3.Dot(c.transform.position - r.P0, r.Dir);
            float speed = Mathf.Clamp((PathAt(r, uNext) - moved) / dt, 0f, avg * 3f);
            Rigidbody body = _body(c);
            Vector3 v = r.Dir * speed;
            v.y = body != null ? body.linearVelocity.y : 0f;
            _rootMotion(c) = v / RootMotionScale;
            _moveDir(c) = Vector3.zero;   // 跳んでいる間は歩く入力で曲げない
        }

        /// <summary>
        /// 予定の軌跡: 時刻 u（0〜1）までに進む距離（m）。速さは 平均×(1＋Ease×(0.5−u)) なので、積むと
        /// Dist×(u×(1＋Ease/2) − Ease×u²/2)。u＝1 でちょうど Dist（Ease に依らない）。
        /// </summary>
        private static float PathAt(Run r, float u) => r.Dist * (u * (1f + r.Ease * 0.5f) - r.Ease * u * u * 0.5f);

        // ---- 敵: 名指しした敵が近くから殴られたら跳び退く ----

        private static string _mobsSig;
        private static readonly Dictionary<string, string> _mobs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<Character, float> _mobReady = new Dictionary<Character, float>();

        private static Dictionary<string, string> MobTable()
        {
            string s = ServerConfig.GetString("bsMobs", BackstepConfig.Mobs != null ? BackstepConfig.Mobs.Value : "") ?? "";
            if (s == _mobsSig) return _mobs;
            _mobsSig = s;
            _mobs.Clear();
            foreach (string raw in s.Split(','))
            {
                string e = raw.Trim();
                if (e.Length == 0) continue;
                int i = e.IndexOf(':');
                if (i < 0) _mobs[e] = null;
                else _mobs[e.Substring(0, i).Trim()] = e.Substring(i + 1).Trim();
            }
            return _mobs;
        }

        internal static void OnDamaged(Character c, HitData hit)
        {
            if (!On || c == null || c is Player || hit == null || c.IsDead() || !c.IsOwner()) return;
            var table = MobTable();
            if (table.Count == 0) return;
            string trigger;
            if (!table.TryGetValue(Utils.GetPrefabName(c.gameObject), out trigger)) return;
            Character attacker = hit.GetAttacker();
            if (attacker == null) return;
            float reach = ServerConfig.GetFloat("bsMobR", BackstepConfig.MobReach.Value);
            Vector3 d = c.transform.position - attacker.transform.position;
            d.y = 0f;
            if (d.magnitude > reach) return;
            float ready;
            if (_mobReady.TryGetValue(c, out ready) && Time.time < ready) return;
            if (UnityEngine.Random.value > ServerConfig.GetFloat("bsMobP", BackstepConfig.MobChance.Value)) return;
            if (_mobReady.Count > 128)
                foreach (Character k in new List<Character>(_mobReady.Keys))
                    if (k == null) _mobReady.Remove(k);
            _mobReady[c] = Time.time + ServerConfig.GetFloat("bsMobCd", BackstepConfig.MobCooldown.Value);
            AwayFrom(c, attacker.transform.position, -1f, -1f, trigger, "hit");
        }

        // ---- プレイヤーの技: 技の表の anim 列が backstep[:距離[:秒]] ----

        /// <summary>技の表の anim が `backstep` で始まるか。</summary>
        internal static bool IsTechnique(string anim) => !string.IsNullOrEmpty(anim) && anim.StartsWith("backstep", StringComparison.OrdinalIgnoreCase);

        /// <summary>技として跳び退く。スタミナは表の値（-1 なら回避と同じ量）。</summary>
        internal static bool UseAsTechnique(Player p, Technique t, out string why)
        {
            why = "";
            float dist = -1f, time = -1f;
            string[] a = t.Anim.Split(':');
            if (a.Length > 1) float.TryParse(a[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out dist);
            if (a.Length > 2) float.TryParse(a[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out time);
            float cost = t.Stamina >= 0f ? t.Stamina : p.m_dodgeStaminaUsage;
            if (Active(p)) { why = "busy"; return false; }
            if (!p.HaveStamina(cost)) { why = "stamina"; return false; }
            if (!Back(p, dist, time, null, "tech:" + t.Key)) { why = "start"; return false; }
            p.UseStamina(cost);
            return true;
        }
    }

    /// <summary>
    /// 回避の仲間「跳び退き」（2026-11-21 作者「SPで覚えさせます。無敵判定ありでステップとは違って、後ろ方向にしか行けないけど、
    /// 少しの無敵判定があるし、隙が少ない。技はキャンセルできない。」）。
    ///   ・SP で覚える（SkillRanks の段1つだけ）。回避のキー（4つ目の枠）か Z・X・C に載せると、回避の代わりにこれが出る（DodgeChoice.cs）。
    ///   ・向きは見ている向きの真後ろだけ（移動の向きは見ない）。距離と時間は蠅取りと同じ 3.5m・約0.6秒。
    ///   ・出だしの SkillInvincibleSeconds 秒だけ、避けられる攻撃を受けない（Player.IsDodgeInvincible の後置き）。
    ///   ・隙が少ない: 跳び退き自体に止まる時間を足さない（終われば、すぐ次の行動に移れる）。
    ///   ・技はキャンセルできない: 攻撃・技の最中には出ない（ステップは攻撃を取り消して引けるが、跳び退きはできない）。
    /// </summary>
    internal static class BackstepSkill
    {
        private static float _invUntil;
        private static Player _invFor;

        internal static int Sp() => Math.Max(0, ServerConfig.GetInt("bsSp", BackstepConfig.SkillSp != null ? BackstepConfig.SkillSp.Value : 3));
        internal static float InvincibleSeconds() => Mathf.Max(0f, ServerConfig.GetFloat("bsInv", BackstepConfig.SkillInvincible != null ? BackstepConfig.SkillInvincible.Value : 0.25f));
        internal static float StaminaMult() => Mathf.Max(0f, ServerConfig.GetFloat("bsSta", BackstepConfig.SkillStamina != null ? BackstepConfig.SkillStamina.Value : 1f));

        internal static bool Learned(Player p) => (SkillSystem.Of(p)?.RankOf(SkillCatalog.Backstep) ?? 0) > 0;

        /// <summary>
        /// 専用の動き（PlayerMotions/backstep.pmotion・0.6秒）を、当たりの無い技として鳴らす（挑発と同じ形・Taunt.cs）。
        /// 動きが読めていない画面では何も鳴らさない（体は後ろ歩きの姿勢で滑る）。持っている物（素手を含む）の攻撃を写して中身を消す。
        /// </summary>
        private static void PlayMotion(Player p)
        {
            try
            {
                string anim = PlayerMotion.ResolveAnim(BackstepConfig.SkillAnimation != null ? BackstepConfig.SkillAnimation.Value : "");
                if (string.IsNullOrEmpty(anim)) return;
                ItemDrop.ItemData item = p.GetCurrentWeapon();
                if (item?.m_shared == null) return;
                Attack a = item.m_shared.m_attack != null ? item.m_shared.m_attack.Clone() : new Attack();
                a.m_attackAnimation = anim;
                a.m_attackType = Attack.AttackType.Horizontal;
                a.m_attackRandomAnimations = 0;
                a.m_attackChainLevels = 0;
                a.m_loopingAttack = false;
                a.m_bowDraw = false;
                a.m_requiresReload = false;
                a.m_attackProjectile = null;
                a.m_attackStamina = 0f;
                a.m_attackEitr = 0f;
                a.m_attackHealth = 0f;
                a.m_attackHealthPercentage = 0f;
                a.m_attackAdrenaline = 0f;
                a.m_drawStaminaDrain = 0f;
                a.m_speedFactor = 1f;
                a.m_speedFactorRotation = 0f;   // 跳んでいる間は向きを変えない
                a.m_damageMultiplier = 0f;
                a.m_forceMultiplier = 0f;
                a.m_staggerMultiplier = 0f;
                a.m_attackRange = 0f;
                a.m_hitTerrain = false;
                a.m_cantUseInDungeon = false;
                if (!CustomAttack.Start(p, a, item)) FirstN.Log("bs_motion_no", 3, $"{Backstep.Tag} 跳び退きの動きが始まらなかった（{anim}）");
            }
            catch (Exception e) { FirstN.Log("bs_motion_err", 3, $"{Backstep.Tag} 跳び退きの動きで落ちた: {e.Message}"); }
        }

        internal static bool Invincible(Player p) => p != null && ReferenceEquals(p, _invFor) && Time.time < _invUntil;

        /// <summary>跳び退きを出す。覚えていない・攻撃や技の最中・よろめき中・空中・スタミナ不足なら出ない。</summary>
        internal static bool TryStart(Player p, out string why)
        {
            why = "";
            if (p == null || !Learned(p)) { why = "not learned"; return false; }
            if (Backstep.Active(p)) { why = "active"; return false; }
            if (p.IsDead() || p.InAttack() || p.IsStaggering() || !p.IsOnGround() || p.IsEncumbered()) { why = "state"; return false; }
            float sta = p.m_dodgeStaminaUsage * StaminaMult();
            if (!p.HaveStamina(sta)) { Hud.instance?.StaminaBarEmptyFlash(); why = "stamina"; return false; }
            Vector3 look = p.GetLookDir();
            look.y = 0f;
            if (look.sqrMagnitude < 1e-4f) look = p.transform.forward;
            look.Normalize();
            p.transform.rotation = Quaternion.LookRotation(look);   // 見ている向きを向いたまま、真後ろへ
            if (!Backstep.Do(p, -look, -1f, -1f, null, "skill")) { why = "start"; return false; }
            p.UseStamina(sta);
            PlayMotion(p);
            _invFor = p;
            _invUntil = Time.time + InvincibleSeconds();
            p.RaiseSkill(Skills.SkillType.Dodge, 0.1f);
            return true;
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.IsDodgeInvincible))]
    public static class Player_IsDodgeInvincible_Backstep
    {
        private static void Postfix(Player __instance, ref bool __result)
        {
            if (!__result && BackstepSkill.Invincible(__instance)) __result = true;
        }
    }

    [HarmonyPatch(typeof(Character), "UpdateWalking")]
    public static class Character_UpdateWalking_Backstep
    {
        private static void Prefix(Character __instance)
        {
            try { Backstep.Drive(__instance); }
            catch (Exception e) { FirstN.Log("bs_err", 3, $"{Backstep.Tag} 落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Character), "UpdateFlying")]
    public static class Character_UpdateFlying_Backstep
    {
        private static void Prefix(Character __instance)
        {
            try { Backstep.Drive(__instance); }
            catch (Exception e) { FirstN.Log("bs_err", 3, $"{Backstep.Tag} 落ちた: {e.Message}"); }
        }
    }

    /// <summary>🔴 持ち主の端末で走る `RPC_Damage` の後に見る（`Character.Damage` は殴った側の端末で走るので使わない）。</summary>
    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    public static class Character_RPC_Damage_Backstep
    {
        private static void Postfix(Character __instance, HitData hit)
        {
            try { Backstep.OnDamaged(__instance, hit); }
            catch (Exception e) { FirstN.Log("bs_err", 3, $"{Backstep.Tag} 落ちた: {e.Message}"); }
        }
    }
}
