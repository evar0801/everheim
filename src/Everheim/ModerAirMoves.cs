using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 201_ModerAirMoves — 空中のモデル（段2・召喚の個体）に技を2本足す（2026-11-11 作者「空中のモデルから」）。
    ///
    /// なぜ: 本体の `BaseAI.CanUseAttack` は、飛んでいる間 `m_aiWhenFlying` の技しか通さない。モデルの6種のうち空中で撃てるのは
    ///       氷の散弾 `dragon_spit_shotgun` だけで、連携（Frenzy.cs）の5手が散弾の繰り返しか、1手で終わっていた（[V-353] の数え）。
    ///
    /// | 技 | 動き | 避け方（散弾との違い） |
    /// |---|---|---|
    /// | 氷の雨 `Everheim_moder_icerain` | 散弾と同じ `attack_iceball`（AirAttack2・空中の本物の動き） | 相手の周りの空から氷の粒が降る。狙われた所から走って抜ける（散弾は正面からの扇・5m より近いと撃てない） |
    /// | 急降下 `Everheim_moder_swoop` | 飛び立ちの羽ばたき `fly_takeoff` で上へ溜め → 飛ぶ動きのまま相手の所へ低く突っ込み、抜けて上がる | 突っ込む線から横へ逃げる。通り抜けた後は低いので叩ける |
    ///
    /// 🔴 見た目が散弾と同じ技があるのは、作者の「見た目の区別がつかないのは難易度が上がるだけでGoodポイント」（2026-11-10）に沿う。
    /// 🔴 段1の襲撃の個体には出させない（`BaseAI.CanUseAttack` の後置きで外す）。襲撃は空中の散弾だけで組んである（ModerRaid.cs）。
    /// 走るのはモデルの持ち主（MonsterAI.UpdateAI・Humanoid.OnAttackTrigger は持ち主でだけ回る）。値はサーバーの cfg に揃える（ServerConfig）。
    /// </summary>
    internal static class ModerAirConfig
    {
        public const string Section = "201_ModerAirMoves";

        public static ConfigEntry<bool> Enabled, Rain, Swoop;
        public static ConfigEntry<float> RainInterval, RainRadius, RainSeconds, RainHeight, RainSpeed, RainLead;
        public static ConfigEntry<int> RainShards;
        public static ConfigEntry<float> SwoopInterval, SwoopRise, SwoopSpeed, SwoopBottom, SwoopPass, SwoopClimb, SwoopHitRadius, SwoopBlunt, SwoopFrost, SwoopPush;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true, "true で空中のモデルに技（氷の雨・急降下）を足す。false で足さない（起動し直しで効く）。");
            Rain = config.Bind(Section, "IceRain", true, "氷の雨（散弾と同じ動きで、相手の周りの空から氷の粒を降らせる）を足す。");
            Swoop = config.Bind(Section, "Swoop", true, "急降下（羽ばたいて上がり、相手の所へ低く突っ込んで抜ける）を足す。");

            RainInterval = config.Bind(Section, "RainInterval", 12f, new ConfigDescription("氷の雨の間隔（秒・参考: 散弾 8）。", new AcceptableValueRange<float>(2f, 120f)));
            RainShards = config.Bind(Section, "RainShards", 24, new ConfigDescription("降らせる粒の数（参考: 散弾は 16 発を正面へ）。", new AcceptableValueRange<int>(1, 80)));
            RainRadius = config.Bind(Section, "RainRadius", 7f, new ConfigDescription("粒が降る円の半径（m）。中心は相手（半分は相手の動く先）。", new AcceptableValueRange<float>(1f, 30f)));
            RainSeconds = config.Bind(Section, "RainSeconds", 1.6f, new ConfigDescription("全部の粒を降らせ終えるまで（秒）。", new AcceptableValueRange<float>(0.1f, 8f)));
            RainHeight = config.Bind(Section, "RainHeight", 22f, new ConfigDescription("粒を出す高さ（相手から何 m 上か）。", new AcceptableValueRange<float>(5f, 60f)));
            RainSpeed = config.Bind(Section, "RainSpeed", 28f, new ConfigDescription("粒の落ちる速さ（m/秒）。高さ÷速さ が、見えてから当たるまでの秒数。", new AcceptableValueRange<float>(5f, 100f)));
            RainLead = config.Bind(Section, "RainLead", 0.8f, new ConfigDescription("半分の粒の中心を、相手が今の速さでこの秒数だけ進んだ先にする（走って逃げる先を塞ぐ）。", new AcceptableValueRange<float>(0f, 3f)));

            SwoopInterval = config.Bind(Section, "SwoopInterval", 20f, new ConfigDescription("急降下の間隔（秒）。", new AcceptableValueRange<float>(2f, 120f)));
            SwoopRise = config.Bind(Section, "SwoopRise", 1.2f, new ConfigDescription("羽ばたいて上がる溜めの秒数（読める溜め）。", new AcceptableValueRange<float>(0.2f, 5f)));
            SwoopSpeed = config.Bind(Section, "SwoopSpeed", 26f, new ConfigDescription("突っ込む速さ（m/秒・参考: モデルの普段の飛ぶ速さは 10 前後）。", new AcceptableValueRange<float>(5f, 80f)));
            SwoopBottom = config.Bind(Section, "SwoopBottom", 4f, new ConfigDescription("突っ込んだときの一番低い高さ（相手の足から何 m 上か）。低すぎると地面に触れて降りてしまう。", new AcceptableValueRange<float>(1f, 15f)));
            SwoopPass = config.Bind(Section, "SwoopPass", 8f, new ConfigDescription("相手の所を抜けてから、低いまま進む距離（m）。この間は叩ける。", new AcceptableValueRange<float>(0f, 60f)));
            SwoopClimb = config.Bind(Section, "SwoopClimb", 2.5f, new ConfigDescription("抜けた後に上がる最長の秒数。", new AcceptableValueRange<float>(0.5f, 10f)));
            SwoopHitRadius = config.Bind(Section, "SwoopHitRadius", 5f, new ConfigDescription("突っ込みの当たりの半径（m・モデルの体の中心から）。", new AcceptableValueRange<float>(1f, 15f)));
            SwoopBlunt = config.Bind(Section, "SwoopBlunt", 90f, new ConfigDescription("突っ込みの打撃（1回の急降下で1人に1回だけ）。", new AcceptableValueRange<float>(0f, 2000f)));
            SwoopFrost = config.Bind(Section, "SwoopFrost", 60f, new ConfigDescription("突っ込みの冷気。", new AcceptableValueRange<float>(0f, 2000f)));
            SwoopPush = config.Bind(Section, "SwoopPush", 90f, new ConfigDescription("突っ込みの押し出し（参考: ひっかき 120）。", new AcceptableValueRange<float>(0f, 1000f)));

            ServerConfig.Register("mairOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("mairRnN", () => RainShards.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ServerConfig.Register("mairRnR", () => ServerConfig.Num(RainRadius.Value));
            ServerConfig.Register("mairRnS", () => ServerConfig.Num(RainSeconds.Value));
            ServerConfig.Register("mairRnH", () => ServerConfig.Num(RainHeight.Value));
            ServerConfig.Register("mairRnV", () => ServerConfig.Num(RainSpeed.Value));
            ServerConfig.Register("mairRnL", () => ServerConfig.Num(RainLead.Value));
            ServerConfig.Register("mairSwRise", () => ServerConfig.Num(SwoopRise.Value));
            ServerConfig.Register("mairSwV", () => ServerConfig.Num(SwoopSpeed.Value));
            ServerConfig.Register("mairSwLow", () => ServerConfig.Num(SwoopBottom.Value));
            ServerConfig.Register("mairSwPass", () => ServerConfig.Num(SwoopPass.Value));
            ServerConfig.Register("mairSwClimb", () => ServerConfig.Num(SwoopClimb.Value));
            ServerConfig.Register("mairSwR", () => ServerConfig.Num(SwoopHitRadius.Value));
            ServerConfig.Register("mairSwB", () => ServerConfig.Num(SwoopBlunt.Value));
            ServerConfig.Register("mairSwF", () => ServerConfig.Num(SwoopFrost.Value));
            ServerConfig.Register("mairSwP", () => ServerConfig.Num(SwoopPush.Value));
        }

        public static bool IsOn() => Enabled != null && ServerConfig.GetInt("mairOn", Enabled.Value ? 1 : 0) == 1;
        public static float F(string key, ConfigEntry<float> e) => ServerConfig.GetFloat(key, e.Value);
    }

    internal static class ModerAirMoves
    {
        public const string Tag = "[ModerAir] ";
        public const string RainItem = "Everheim_moder_icerain";
        public const string SwoopItem = "Everheim_moder_swoop";
        public const string RainName = "氷の雨";
        public const string SwoopName = "急降下";
        private const string SpitItem = "dragon_spit_shotgun";

        private enum Kind { None, Rain, Swoop }
        private enum SwoopPhase { Rise, Dive, Pass, Climb }

        private sealed class Drop { public float At; public Vector3 Point; }

        private sealed class State
        {
            public Kind Active;
            public float StartAt, PhaseAt;
            public SwoopPhase Phase;
            public Vector3 Aim, PassDir, StartDir;
            public float PassFrom;
            public float SlowBase = -1f, FastBase = -1f, TurnBase = -1f;
            public float NextHit;
            public readonly HashSet<int> Hit = new HashSet<int>();
            public readonly List<Drop> Drops = new List<Drop>();
            public HitData RainHit;
            public ItemDrop.ItemData RainWeapon;
            public int RainHits;
            public float RainUntil = -1f;
        }

        private static readonly Dictionary<int, State> _states = new Dictionary<int, State>();
        private static readonly List<Character> _tmp = new List<Character>();
        private static readonly AccessTools.FieldRef<BaseAI, float> RandomFlyTimer = AccessTools.FieldRefAccess<BaseAI, float>("m_randomFlyTimer");
        private static GameObject _shard;
        private const float MinRun = 14f;   // 急降下で突っ込み始めるのに要る水平の距離（m）

        private static State Get(Character c)
        {
            int id = c.GetInstanceID();
            if (!_states.TryGetValue(id, out State s))
            {
                if (_states.Count > 32) _states.Clear();
                s = new State();
                _states[id] = s;
            }
            return s;
        }

        /// <summary>段2・召喚の個体だけ（地上の技と同じ門）。襲撃の段1には出させない。</summary>
        public static bool Applies(Character c) => c != null && ModerAirConfig.IsOn() && ModerGround.Applies(c);

        public static bool IsOurs(ItemDrop.ItemData w)
        {
            string n = w?.m_shared?.m_name;
            return n == RainName || n == SwoopName;
        }

        private static Kind KindOf(ItemDrop.ItemData w)
        {
            switch (w?.m_shared?.m_name)
            {
                case RainName: return Kind.Rain;
                case SwoopName: return Kind.Swoop;
                default: return Kind.None;
            }
        }

        // =========================================================== 技の札を作る（ZNetScene.Awake の後）
        private static bool _built;

        public static void Build(ZNetScene scene)
        {
            if (_built || scene == null || !ModerAirConfig.Enabled.Value) return;
            GameObject dragon = scene.GetPrefab(ModerRaid.ModerPrefab);
            Humanoid hum = dragon != null ? dragon.GetComponent<Humanoid>() : null;
            if (hum == null) { Plugin.Log.LogWarning(Tag + "Dragon が見つからないので技を足さない"); return; }
            _built = true;
            GameObject spit = BossFights.FindItem(hum, SpitItem);
            ItemDrop.ItemData.SharedData spitSh = BossFights.SharedOf(spit);
            _shard = spitSh?.m_attack?.m_attackProjectile;
            var made = new List<string>();
            if (ModerAirConfig.Rain.Value)
                made.Add(Make(hum, RainItem, RainName, sh =>
                {
                    sh.m_aiAttackInterval = ModerAirConfig.RainInterval.Value;
                    sh.m_aiAttackRange = 40f;      // 空から降るので遠くても届く（散弾は 25m）
                    sh.m_aiAttackRangeMin = 0f;    // 真下にいても降らせられる（散弾は 5m より近いと撃てない）
                    // 空から降るので向きは要らない。狭いと、急降下で背を向けた後に空中でゆっくり振り向く間、連携の手が 4 秒で飛ばされた（2026-11-11 の戦闘の検査）
                    sh.m_aiAttackMaxAngle = 180f;
                }));
            if (ModerAirConfig.Swoop.Value)
                made.Add(Make(hum, SwoopItem, SwoopName, sh =>
                {
                    sh.m_aiAttackInterval = ModerAirConfig.SwoopInterval.Value;
                    sh.m_aiAttackRange = 45f;
                    sh.m_aiAttackRangeMin = 10f;
                    sh.m_aiAttackMaxAngle = 180f;   // 溜め（羽ばたき）の間に自分で相手へ向き直る
                    sh.m_attack.m_attackAnimation = "fly_takeoff";   // 羽ばたいて上がる動き（空中で鳴らしても飛ぶ動きへ戻る）
                    // 🔴 技の最中に飛ぶ速さへ掛かる倍率（Humanoid.GetAttackSpeedFactorMovement は飛んでいても m_speedFactor を掛ける）。
                    //    散弾の値のままだと、上げた速さ 26 が毎秒約6m に落ちた（2026-11-11 の録画）
                    sh.m_attack.m_speedFactor = 1f;
                    sh.m_attack.m_speedFactorRotation = 1f;
                }));
            Plugin.Log.LogInfo(Tag + $"技を足した: {string.Join(" / ", made.ToArray())}・粒 {(_shard != null ? _shard.name : "無し")}・Dragon の持ち物 {hum.m_defaultItems.Length} 件");
        }

        private static string Make(Humanoid hum, string item, string shown, Action<ItemDrop.ItemData.SharedData> tune)
        {
            GameObject src = BossFights.FindItem(hum, SpitItem);
            if (src == null) return $"{shown}=もと {SpitItem} が無い";
            if (BossFights.FindItem(hum, item) != null) return $"{shown}=もうある";
            GameObject go = BossFights.Clone(src, item);
            ItemDrop d = go.GetComponent<ItemDrop>();
            ItemDrop.ItemData.SharedData sh = d.m_itemData.m_shared;
            // 🔴 SharedData は複製でもバニラと同じ参照になりうるので、写してから書き換える（散弾の値を変えないため）
            sh = (ItemDrop.ItemData.SharedData)AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(sh, null);
            sh.m_attack = sh.m_attack.Clone();
            d.m_itemData.m_shared = sh;
            sh.m_name = shown;
            sh.m_aiWhenWalking = false;
            sh.m_aiWhenFlying = true;
            sh.m_aiWhenSwiming = false;
            // 弾は自分で出す（氷の雨）か出さない（急降下）。本体の散弾の撃ち方は使わない
            sh.m_attack.m_attackType = Attack.AttackType.None;
            sh.m_attack.m_attackProjectile = null;
            sh.m_attack.m_projectileBursts = 1;
            sh.m_attack.m_projectiles = 1;
            tune(sh);
            BossFights.Append(hum, go);
            BossFights.RegisterInObjectDB(go);
            return $"{shown}（{item}・動き {sh.m_attack.m_attackAnimation}・射程 {ServerConfig.Num(sh.m_aiAttackRangeMin)}〜{ServerConfig.Num(sh.m_aiAttackRange)}m・間隔 {ServerConfig.Num(sh.m_aiAttackInterval)}s）";
        }

        // =========================================================== 技の始まり（持ち主）
        public static void OnAttackStarted(Humanoid h, ItemDrop.ItemData w)
        {
            if (!Applies(h)) return;
            Kind k = KindOf(w);
            State s = Get(h);
            if (k == Kind.None) { if (s.Active == Kind.Swoop) End(h, s, "別の技"); return; }
            if (s.Active == Kind.Swoop) End(h, s, "次の技");
            s.Active = k;
            s.StartAt = Time.time;
            s.PhaseAt = Time.time;
            s.Hit.Clear();
            Character target = (h.GetComponent<MonsterAI>())?.GetTargetCreature();
            if (k == Kind.Rain)
            {
                s.RainWeapon = w;
                s.RainHit = new HitData();
                s.RainHit.m_damage = w.GetDamage();
                s.RainHit.m_pushForce = w.m_shared.m_attackForce;
                s.RainHit.m_staggerMultiplier = 1f;
                s.RainHit.m_dodgeable = true;
                s.RainHit.m_blockable = true;
                s.RainHit.m_hitType = HitData.HitType.EnemyHit;
                s.RainHit.SetAttacker(h);
            }
            else
            {
                s.Phase = SwoopPhase.Rise;
                if (s.SlowBase < 0f) { s.SlowBase = h.m_flySlowSpeed; s.FastBase = h.m_flyFastSpeed; s.TurnBase = h.m_flyTurnSpeed; }
            }
            Plugin.Log.LogInfo(Tag + $"技 {w.m_shared.m_name} 始め（相手まで {(target != null ? ServerConfig.Num(Utils.DistanceXZ(target.transform.position, h.transform.position)) : "-")}m・" +
                               $"高さ {(target != null ? ServerConfig.Num(h.transform.position.y - target.transform.position.y) : "-")}m・飛んでいる={(h.IsFlying() ? 1 : 0)}）");
        }

        /// <summary>動きの当たりの合図（持ち主）。氷の雨の粒を降らせる予定を立てる。</summary>
        public static void OnTrigger(Humanoid h)
        {
            if (!Applies(h)) return;
            State s = Get(h);
            if (s.Active != Kind.Rain || s.Drops.Count > 0) return;
            Character target = (h.GetComponent<MonsterAI>())?.GetTargetCreature();
            Vector3 c0 = target != null ? target.transform.position : h.transform.position + h.transform.forward * 10f;
            Vector3 vel = target != null ? target.GetVelocity() : Vector3.zero;
            vel.y = 0f;
            Vector3 c1 = c0 + vel * ModerAirConfig.F("mairRnL", ModerAirConfig.RainLead);
            int n = Mathf.Clamp(ServerConfig.GetInt("mairRnN", ModerAirConfig.RainShards.Value), 1, 80);
            float r = ModerAirConfig.F("mairRnR", ModerAirConfig.RainRadius);
            float secs = ModerAirConfig.F("mairRnS", ModerAirConfig.RainSeconds);
            for (int i = 0; i < n; i++)
            {
                Vector3 center = (i % 2 == 0) ? c0 : c1;
                // 最初の1粒は相手の真上（狙われたと分かる）。残りは円の中に散らす（中心寄りを少し濃く）
                Vector2 o = i == 0 ? Vector2.zero : UnityEngine.Random.insideUnitCircle * r;
                s.Drops.Add(new Drop { At = Time.time + secs * i / Mathf.Max(1, n - 1), Point = center + new Vector3(o.x, 0f, o.y) });
            }
            s.RainHits = 0;
            s.RainUntil = Time.time + secs + 3f;
            _rainOwner = h;
            Plugin.Log.LogInfo(Tag + $"氷の雨 降らせる: {n} 粒・半径 {ServerConfig.Num(r)}m・{ServerConfig.Num(secs)} 秒・動く先へ {ServerConfig.Num(Utils.DistanceXZ(c0, c1))}m");
        }

        // =========================================================== 毎フレーム（持ち主）
        public static void AfterUpdateAI(MonsterAI ai, float dt)
        {
            Character c = ai.GetComponent<Character>();
            if (!Applies(c)) return;
            State s = Get(c);
            if (s.Drops.Count > 0) TickRain(c, s);
            if (s.Active == Kind.Rain)
            {
                if (s.Drops.Count == 0 && !c.InAttack() && Time.time - s.StartAt > 0.4f) End(c, s, "動きが終わった");
                else if (Time.time - s.StartAt > 10f) End(c, s, "時間切れ");
                return;
            }
            if (s.Active == Kind.Swoop) TickSwoop(ai, c, s);
        }

        private static void TickRain(Character c, State s)
        {
            if (_shard == null) { s.Drops.Clear(); return; }
            float h = ModerAirConfig.F("mairRnH", ModerAirConfig.RainHeight);
            float v = ModerAirConfig.F("mairRnV", ModerAirConfig.RainSpeed);
            for (int i = s.Drops.Count - 1; i >= 0; i--)
            {
                Drop d = s.Drops[i];
                if (Time.time < d.At) continue;
                s.Drops.RemoveAt(i);
                // 真下より少しだけモデルの側から斜めに落とす（空から降ってくる向きが分かる）
                Vector3 side = c.transform.position - d.Point;
                side.y = 0f;
                side = side.sqrMagnitude > 0.01f ? side.normalized * 2f : Vector3.zero;
                Vector3 from = d.Point + side + Vector3.up * h;
                Vector3 dir = (d.Point - from).normalized;
                try
                {
                    GameObject go = UnityEngine.Object.Instantiate(_shard, from, Quaternion.LookRotation(dir));
                    IProjectile p = go.GetComponent<IProjectile>();
                    HitData hit = s.RainHit != null ? s.RainHit.Clone() : new HitData();
                    p?.Setup(c, dir * v, -1f, hit, s.RainWeapon, null);
                    s.RainHits++;
                }
                catch (Exception e) { FirstN.Log("ma_rain_err", 3, Tag + "氷の雨の粒を出せなかった: " + e.Message); s.Drops.Clear(); return; }
            }
            if (s.Drops.Count == 0) Plugin.Log.LogInfo(Tag + $"氷の雨 降らせ終えた（{s.RainHits} 粒）");
        }

        private static void TickSwoop(MonsterAI ai, Character c, State s)
        {
            Character target = ai.GetTargetCreature();
            float since = Time.time - s.PhaseAt;
            // 技の間にバニラの「ランダムな着陸」（時計が m_airDuration を超える）をさせない。
            // 🔴 0 に戻さない: BaseAI.IsTakingOff は時計が m_takeoffTime より小さい間を「飛び立ち中」として技を出させず、
            //    急降下の後の連携の手が 4 秒で飛ばされた（2026-11-11 の戦闘の検査・3回続けて）
            float lo = ai.m_takeoffTime + 0.1f;
            RandomFlyTimer(ai) = Mathf.Clamp(RandomFlyTimer(ai), lo, Mathf.Max(lo, ai.m_airDuration - 3f));
            if (Time.time - s.StartAt > 12f) { End(c, s, "時間切れ"); return; }
            if (!c.IsFlying()) { End(c, s, "降りてしまった"); return; }
            Vector3 pos = c.transform.position;
            float baseY = target != null ? target.transform.position.y : pos.y - 10f;
            float low = ModerAirConfig.F("mairSwLow", ModerAirConfig.SwoopBottom);
            switch (s.Phase)
            {
                case SwoopPhase.Rise:
                {
                    // 羽ばたいて少し上がりながら相手を向く（読める溜め）。近すぎたら、相手を向いたまま外へ下がって突っ込む距離を取る
                    Vector3 away = target != null ? pos - target.transform.position : -c.transform.forward;
                    away.y = 0f;
                    float flatD = away.magnitude;
                    bool near = target != null && flatD < MinRun;
                    if (target != null) Face(c, -away);
                    c.SetMoveDir(near ? (away / Mathf.Max(0.01f, flatD) + Vector3.up * 0.4f).normalized : Vector3.up * 0.7f);
                    c.SetRun(near);
                    float rise = ModerAirConfig.F("mairSwRise", ModerAirConfig.SwoopRise);
                    if (since < rise || (near && since < rise + 2.5f)) return;
                    if (target == null) { End(c, s, "相手がいない"); return; }
                    s.StartDir = -away / Mathf.Max(0.01f, flatD);
                    Vector3 vel = target.GetVelocity(); vel.y = 0f;
                    s.Aim = target.transform.position + vel * 0.5f;
                    s.Phase = SwoopPhase.Dive;
                    s.PhaseAt = Time.time;
                    SetFly(c, s, ModerAirConfig.F("mairSwV", ModerAirConfig.SwoopSpeed));
                    Plugin.Log.LogInfo(Tag + $"急降下 突っ込む（相手まで {ServerConfig.Num(Utils.DistanceXZ(target.transform.position, pos))}m・高さ {ServerConfig.Num(pos.y - baseY)}m）");
                    return;
                }
                case SwoopPhase.Dive:
                {
                    // 相手が動いたら狙いを少しだけ寄せる（曲がりきれない＝横へ逃げれば外れる）
                    if (target != null) s.Aim = Vector3.MoveTowards(s.Aim, target.transform.position, 3f * Time.deltaTime);
                    Vector3 goal = new Vector3(s.Aim.x, s.Aim.y + low, s.Aim.z);
                    Vector3 to = goal - pos;
                    Vector3 flat = new Vector3(to.x, 0f, to.z);
                    // 抜けた（狙いの所を越えた）・狙いの真上に来た・時間切れ、のどれかで低く抜ける
                    if (flat.magnitude < 3f || Vector3.Dot(flat, s.StartDir) < 0f || since > 5f)
                    {
                        s.PassDir = flat.sqrMagnitude > 0.01f ? flat.normalized : new Vector3(c.transform.forward.x, 0f, c.transform.forward.z).normalized;
                        s.PassFrom = Time.time;
                        s.Phase = SwoopPhase.Pass;
                        s.PhaseAt = Time.time;
                        Plugin.Log.LogInfo(Tag + $"急降下 抜ける（突っ込んで {ServerConfig.Num(since)} 秒・高さ {ServerConfig.Num(pos.y - baseY)}m・当てた {s.Hit.Count} 体）");
                        return;
                    }
                    Face(c, flat);
                    c.SetMoveDir(to.normalized);
                    c.SetRun(true);
                    HitAround(c, s);
                    return;
                }
                case SwoopPhase.Pass:
                {
                    float dist = ModerAirConfig.F("mairSwPass", ModerAirConfig.SwoopPass);
                    float speed = Mathf.Max(1f, ModerAirConfig.F("mairSwV", ModerAirConfig.SwoopSpeed));
                    Vector3 dir = s.PassDir;
                    float dy = (baseY + low) - pos.y;
                    dir.y = Mathf.Clamp(dy * 0.3f, -0.5f, 0.5f);
                    Face(c, s.PassDir);
                    c.SetMoveDir(dir.normalized);
                    c.SetRun(true);
                    HitAround(c, s);
                    if (since < dist / speed + 0.3f) return;
                    s.Phase = SwoopPhase.Climb;
                    s.PhaseAt = Time.time;
                    SetFly(c, s, -1f);
                    return;
                }
                case SwoopPhase.Climb:
                {
                    // 上がりながら相手の方へ回り込む（抜けた向きのまま上がると、終わりに相手から 30m 以上離れ、次の技の届く範囲の外で
                    // 連携の手が 4 秒で飛ばされた・2026-11-11 の戦闘の検査）
                    Vector3 back = target != null ? target.transform.position - pos : s.PassDir;
                    back.y = 0f;
                    back = back.sqrMagnitude > 0.01f ? back.normalized : s.PassDir;
                    Vector3 turn = Vector3.Slerp(s.PassDir, back, Mathf.Clamp01(since / 1.2f));
                    Vector3 dir = turn * 0.6f + Vector3.up;
                    Face(c, turn);
                    c.SetMoveDir(dir.normalized);
                    c.SetRun(true);
                    if (since < ModerAirConfig.F("mairSwClimb", ModerAirConfig.SwoopClimb) && pos.y - baseY < 12f) return;
                    End(c, s, "上がりきった");
                    return;
                }
            }
        }

        private static void Face(Character c, Vector3 d)
        {
            d.y = 0f;
            if (d.sqrMagnitude > 0.01f) c.SetLookDir(d.normalized);
        }

        private static void HitAround(Character c, State s)
        {
            if (Time.time < s.NextHit) return;
            s.NextHit = Time.time + 0.1f;
            float r = ModerAirConfig.F("mairSwR", ModerAirConfig.SwoopHitRadius);
            float low = ModerAirConfig.F("mairSwLow", ModerAirConfig.SwoopBottom);
            // 🔴 当たりは「水平の距離が r 以内」かつ「相手の足がモデルの足から low+3m より下でない」で見る。
            //    体の中心どうしの球で見ると、モデルの体の中心が高く、相手の 4.5m 上を抜けても 0 体だった（2026-11-11 の録画）
            Vector3 pos = c.transform.position;
            _tmp.Clear();
            Character.GetCharactersInRange(pos, r + low + 4f, _tmp);
            foreach (Character o in _tmp)
            {
                if (o == null || o == c || o.IsDead() || !BaseAI.IsEnemy(c, o)) continue;
                if (Utils.DistanceXZ(o.transform.position, pos) > r || o.transform.position.y < pos.y - (low + 3f) || o.transform.position.y > pos.y + 3f) continue;
                if (!s.Hit.Add(o.GetInstanceID())) continue;
                Vector3 away = o.transform.position - c.transform.position;
                away.y = 0f;
                Vector3 push = (s.PassDir * 0.6f + (away.sqrMagnitude > 0.01f ? away.normalized : Vector3.zero) * 0.4f).normalized;
                HitData hit = new HitData();
                hit.m_damage.m_blunt = ModerAirConfig.F("mairSwB", ModerAirConfig.SwoopBlunt);
                hit.m_damage.m_frost = ModerAirConfig.F("mairSwF", ModerAirConfig.SwoopFrost);
                hit.m_pushForce = ModerAirConfig.F("mairSwP", ModerAirConfig.SwoopPush);
                hit.m_staggerMultiplier = 1f;
                hit.m_point = o.GetCenterPoint();
                hit.m_dir = (push + Vector3.up * 0.3f).normalized;
                hit.m_hitType = HitData.HitType.EnemyHit;
                hit.m_dodgeable = true;
                hit.m_blockable = true;
                hit.SetAttacker(c);
                o.Damage(hit);
                Plugin.Log.LogInfo(Tag + $"急降下 当てた: {o.m_name}（水平 {ServerConfig.Num(Utils.DistanceXZ(o.transform.position, pos))}m・モデルが {ServerConfig.Num(pos.y - o.transform.position.y)}m 上）");
            }
        }

        /// <summary>飛ぶ速さを一時的に上げる（v &lt; 0 で元へ戻す）。個体の欄なので、ほかのモデルには効かない。</summary>
        private static void SetFly(Character c, State s, float v)
        {
            if (s.SlowBase < 0f) return;
            if (v < 0f) { c.m_flySlowSpeed = s.SlowBase; c.m_flyFastSpeed = s.FastBase; c.m_flyTurnSpeed = s.TurnBase; return; }
            c.m_flySlowSpeed = v;
            c.m_flyFastSpeed = v;
            c.m_flyTurnSpeed = Mathf.Max(s.TurnBase, 90f);
        }

        private static void End(Character c, State s, string why)
        {
            if (s.Active == Kind.Swoop) SetFly(c, s, -1f);
            Plugin.Log.LogInfo(Tag + $"技 {s.Active} 終わり（{why}・{ServerConfig.Num(Time.time - s.StartAt)} 秒）");
            s.Active = Kind.None;
        }

        private static Character _rainOwner;

        /// <summary>診断: 氷の雨の粒が誰かに当たったら記録する（粒は散弾と同じ弾なので、降らせている間のモデルの刺突＋冷気を数える）。</summary>
        public static void OnDamage(Character victim, HitData hit)
        {
            Character owner = _rainOwner;
            if (owner == null || victim == null || hit == null || victim == owner) return;
            if (!_states.TryGetValue(owner.GetInstanceID(), out State s) || Time.time > s.RainUntil) return;
            if (hit.GetAttacker() != owner || hit.m_damage.m_pierce <= 0f || hit.m_damage.m_frost <= 0f) return;
            Plugin.Log.LogInfo(Tag + $"氷の雨 当たった: {victim.m_name}（刺 {ServerConfig.Num(hit.m_damage.m_pierce)}・冷 {ServerConfig.Num(hit.m_damage.m_frost)}）");
        }

        /// <summary>急降下の間は「技の最中」として扱う（AI が別の技を出さず、連携も次の手へ進まない）。</summary>
        public static bool ForceInAttack(Humanoid h)
        {
            if (h == null || ModerRaid.ModerSet.Count == 0 || !ModerRaid.ModerSet.Contains(h)) return false;
            return _states.TryGetValue(h.GetInstanceID(), out State s) && s.Active == Kind.Swoop;
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_ModerAirMoves
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ZNetScene __instance)
        {
            try { ModerAirMoves.Build(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(ModerAirMoves.Tag + "技を足せなかった: " + e); }
        }
    }

    [HarmonyPatch(typeof(Attack), nameof(Attack.Start))]
    public static class Attack_Start_ModerAirMoves
    {
        private static void Postfix(bool __result, Humanoid ___m_character, ItemDrop.ItemData ___m_weapon)
        {
            if (!__result || ___m_weapon == null || ___m_character == null || ModerRaid.ModerSet.Count == 0) return;
            try { ModerAirMoves.OnAttackStarted(___m_character, ___m_weapon); }
            catch (Exception e) { FirstN.Log("ma_atk_err", 3, ModerAirMoves.Tag + "技の始まりの処理に失敗: " + e); }
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.OnAttackTrigger))]
    public static class Humanoid_OnAttackTrigger_ModerAirMoves
    {
        private static void Postfix(Humanoid __instance)
        {
            if (ModerRaid.ModerSet.Count == 0) return;
            try { ModerAirMoves.OnTrigger(__instance); }
            catch (Exception e) { FirstN.Log("ma_trig_err", 3, ModerAirMoves.Tag + "当たりの合図の処理に失敗: " + e); }
        }
    }

    [HarmonyPatch(typeof(MonsterAI), nameof(MonsterAI.UpdateAI))]
    public static class MonsterAI_UpdateAI_ModerAirMoves
    {
        private static void Postfix(MonsterAI __instance, float dt)
        {
            if (ModerRaid.ModerSet.Count == 0) return;
            try { ModerAirMoves.AfterUpdateAI(__instance, dt); }
            catch (Exception e) { FirstN.Log("ma_tick_err", 3, ModerAirMoves.Tag + "毎フレームの処理に失敗: " + e); }
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.InAttack))]
    public static class Humanoid_InAttack_ModerAirMoves
    {
        private static void Postfix(Humanoid __instance, ref bool __result)
        {
            if (__result) return;
            if (ModerAirMoves.ForceInAttack(__instance)) __result = true;
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.Damage))]
    public static class Character_Damage_ModerAirMoves
    {
        private static void Prefix(Character __instance, HitData hit)
        {
            if (ModerRaid.ModerSet.Count == 0) return;
            try { ModerAirMoves.OnDamage(__instance, hit); }
            catch (Exception) { }
        }
    }

    /// <summary>足した空中の技は、段2・召喚の個体だけが使える（襲撃の段1・cfg で切ったときは選ばせない）。</summary>
    [HarmonyPatch(typeof(BaseAI), "CanUseAttack")]
    public static class BaseAI_CanUseAttack_ModerAirMoves
    {
        private static void Postfix(Character ___m_character, ItemDrop.ItemData __0, ref bool __result)
        {
            if (!__result || !ModerAirMoves.IsOurs(__0)) return;
            if (!ModerAirMoves.Applies(___m_character)) __result = false;
        }
    }
}
