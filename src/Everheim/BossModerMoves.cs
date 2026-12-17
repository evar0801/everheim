using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 200_ModerMoves — 地上のモデル（段2・召喚の個体）に単発の技を3本足す（ボスの技の第2波・2026-11-10・企画 docs/design/boss_motion_wave2.md §3-1）。
    ///
    /// 🔴 モデルの攻撃のクリップ（Bite・Breath・ClawAttackLeft/Right・Taunt・AirAttack2）は全部バニラが使っていて、
    ///    眠っている Hover・Glide・FlyForward・TakeOff・Landing は飛ぶときの移動の動き（トリガーで呼ぶ攻撃ではない）。
    ///    そこで Unity で焼かず（R10）、今のトリガーを流用し、再生の速さとコードで足す当たりで別の技にする。
    ///
    /// | 技 | 流用するもの | 役割（今の技との違い） |
    /// |---|---|---|
    /// | 霜砕き `Everheim_moder_frostslam` | 左のひっかきの動き（速さを落とす）・冷気のブレスの着弾の見た目 | 前方 6〜14m の一点に冷気の衝撃（ひっかきは目の前の弧） |
    /// | 凍て薙ぎ `Everheim_moder_sweep` | 地上のブレスの動きと見た目 | 左から右へ首を振って横に広く薙ぐ（ブレスは正面の一直線） |
    /// | 天墜 `Everheim_moder_dive` | 挑発の動き（吠え）・ボスの出現の音・TakeOff/Landing の動き・97_ModerGround の着地の衝撃 | 遠い相手へ飛んで目の前に降りる（近づかないと何も届かなかった） |
    ///
    /// 作りの決まり（企画 §1）: R1 動きは遅めに（ひっかき 0.6 倍・ブレス 0.85 倍）／R2 技の後に叩ける時間（霜砕きは当たりの後を 0.45 倍・天墜は着地の後 3 秒）／
    /// R3 終わりはゆっくり（当たりの後を遅く鳴らす）／R4 後隙は足を止める（StopMoving）／R5 薙ぎは首を振り始める前に一度ゆっくり左へ構える／
    /// R6 霜砕きと薙ぎは相手を中心に向く／R7 動きは足さない（クリップはバニラのまま）／R8 当たりの位置は地上の相手に合わせる／R9 連携の仕組みは作らない／R10 上の表。
    /// 走るのはモデルの持ち主（MonsterAI.UpdateAI・Humanoid.OnAttackTrigger は持ち主でだけ回る）。値はサーバーの cfg に揃える（ServerConfig）。
    /// </summary>
    internal static class ModerMovesConfig
    {
        public const string Section = "200_ModerMoves";

        public static ConfigEntry<bool> Enabled, Slam, Sweep, Dive;
        public static ConfigEntry<float> SlamInterval, SlamWindupSpeed, SlamRecoverSpeed, SlamRadius, SlamBlunt, SlamFrost, SlamPush;
        public static ConfigEntry<float> SweepInterval, SweepSpeed, SweepHalfAngle, SweepTurnRate, SweepRange, SweepFrostPerTick, SweepSeconds;
        public static ConfigEntry<float> DiveInterval, DiveMinRange, DiveRoarSeconds, DiveMaxFlySeconds, DiveLandGap, DiveRecoverSeconds, LeapRecoverSeconds;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true, "true で地上のモデルに単発の技（霜砕き・凍て薙ぎ・天墜）を足す。false で足さない（起動し直しで効く）。");
            Slam = config.Bind(Section, "FrostSlam", true, "霜砕き（左のひっかきを遅く振り、前方の一点に冷気の衝撃）を足す。");
            Sweep = config.Bind(Section, "Sweep", true, "凍て薙ぎ（ブレスを左から右へ薙ぐ）を足す。");
            Dive = config.Bind(Section, "Dive", true, "天墜（吠えてから飛び、遠い相手の目の前へ降りる）を足す。");

            SlamInterval = config.Bind(Section, "SlamInterval", 14f, new ConfigDescription("霜砕きの間隔（秒）。", new AcceptableValueRange<float>(2f, 120f)));
            SlamWindupSpeed = config.Bind(Section, "SlamWindupSpeed", 0.45f, new ConfigDescription("霜砕きの振りかぶりの、当たりの直前の再生の速さ（バニラのひっかき = 1）。始めは 0.8 倍で、1.2 秒かけてこの速さまで徐々に遅くする（溜めが深くなって見える・R5）。", new AcceptableValueRange<float>(0.2f, 2f)));
            SlamRecoverSpeed = config.Bind(Section, "SlamRecoverSpeed", 0.45f, new ConfigDescription("霜砕きの当たりの後（戻り）の再生の速さ。小さいほど後隙が長い。", new AcceptableValueRange<float>(0.1f, 2f)));
            SlamRadius = config.Bind(Section, "SlamRadius", 5f, new ConfigDescription("霜砕きの衝撃の半径（m）。", new AcceptableValueRange<float>(1f, 20f)));
            SlamBlunt = config.Bind(Section, "SlamBlunt", 60f, new ConfigDescription("霜砕きの衝撃の打撃（参考: バニラのひっかきは斬 110。爪そのものの当たりは別にバニラの値で入る）。", new AcceptableValueRange<float>(0f, 2000f)));
            SlamFrost = config.Bind(Section, "SlamFrost", 60f, new ConfigDescription("霜砕きの衝撃の冷気。", new AcceptableValueRange<float>(0f, 2000f)));
            SlamPush = config.Bind(Section, "SlamPush", 80f, new ConfigDescription("霜砕きの衝撃の押し出し（参考: ひっかき 120）。", new AcceptableValueRange<float>(0f, 1000f)));

            SweepInterval = config.Bind(Section, "SweepInterval", 16f, new ConfigDescription("凍て薙ぎの間隔（秒）。", new AcceptableValueRange<float>(2f, 120f)));
            SweepSpeed = config.Bind(Section, "SweepSpeed", 0.85f, new ConfigDescription("凍て薙ぎの再生の速さ（バニラのブレス = 1）。", new AcceptableValueRange<float>(0.2f, 2f)));
            SweepHalfAngle = config.Bind(Section, "SweepHalfAngle", 55f, new ConfigDescription("薙ぐ幅の半分（度）。相手を中心に、左へこの角度から右へこの角度まで。", new AcceptableValueRange<float>(5f, 120f)));
            SweepTurnRate = config.Bind(Section, "SweepTurnRate", 50f, new ConfigDescription("薙ぐ首の振りの速さ（度/秒）。", new AcceptableValueRange<float>(5f, 360f)));
            SweepRange = config.Bind(Section, "SweepRange", 20f, new ConfigDescription("薙ぎの届く距離（m・バニラのブレスの AI の射程と同じ）。", new AcceptableValueRange<float>(3f, 40f)));
            SweepFrostPerTick = config.Bind(Section, "SweepFrostPerTick", 50f, new ConfigDescription("薙ぎの息に触れている間、0.25 秒ごとの冷気（参考: バニラのブレスは1回で冷気 200）。", new AcceptableValueRange<float>(0f, 500f)));
            SweepSeconds = config.Bind(Section, "SweepSeconds", 2.4f, new ConfigDescription("息を吐き始めてから薙ぎの当たりが続く秒数。", new AcceptableValueRange<float>(0.5f, 8f)));

            DiveInterval = config.Bind(Section, "DiveInterval", 30f, new ConfigDescription("天墜の間隔（秒）。", new AcceptableValueRange<float>(5f, 300f)));
            DiveMinRange = config.Bind(Section, "DiveMinRange", 10f, new ConfigDescription("相手がこれより遠いときだけ天墜を選ぶ（m・バニラの挑発の最短と同じ 10m。ひっかきの届く 10〜12m の外側）。", new AcceptableValueRange<float>(0f, 60f)));
            DiveRoarSeconds = config.Bind(Section, "DiveRoarSeconds", 1.8f, new ConfigDescription("吠え始めてから飛び立つまで（秒）。読める溜め。", new AcceptableValueRange<float>(0.2f, 5f)));
            DiveMaxFlySeconds = config.Bind(Section, "DiveMaxFlySeconds", 4f, new ConfigDescription("飛んでいる最長の秒数。過ぎたら相手が遠くても降りる（最短は 1.8 秒＝近くても一度は高く上がってから降りる）。", new AcceptableValueRange<float>(1f, 15f)));
            DiveLandGap = config.Bind(Section, "DiveLandGap", 5f, new ConfigDescription("相手の手前この距離（m）に降りる（着地の衝撃 97_ModerGround.QuakeRadius の内側にする）。", new AcceptableValueRange<float>(1f, 20f)));
            DiveRecoverSeconds = config.Bind(Section, "DiveRecoverSeconds", 3f, new ConfigDescription("天墜の着地の後、動かず技も出さない秒数（叩ける隙）。", new AcceptableValueRange<float>(0f, 15f)));
            LeapRecoverSeconds = config.Bind(Section, "LeapRecoverSeconds", 1.8f, new ConfigDescription("97_ModerGround の飛びかかり（止まったときの飛び立ち）の着地の後、動かず技も出さない秒数。0 で前のまま（すぐ動く）。", new AcceptableValueRange<float>(0f, 15f)));

            ServerConfig.Register("mmOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("mmSlamWs", () => ServerConfig.Num(SlamWindupSpeed.Value));
            ServerConfig.Register("mmSlamRs", () => ServerConfig.Num(SlamRecoverSpeed.Value));
            ServerConfig.Register("mmSlamR", () => ServerConfig.Num(SlamRadius.Value));
            ServerConfig.Register("mmSlamB", () => ServerConfig.Num(SlamBlunt.Value));
            ServerConfig.Register("mmSlamF", () => ServerConfig.Num(SlamFrost.Value));
            ServerConfig.Register("mmSlamP", () => ServerConfig.Num(SlamPush.Value));
            ServerConfig.Register("mmSwS", () => ServerConfig.Num(SweepSpeed.Value));
            ServerConfig.Register("mmSwA", () => ServerConfig.Num(SweepHalfAngle.Value));
            ServerConfig.Register("mmSwT", () => ServerConfig.Num(SweepTurnRate.Value));
            ServerConfig.Register("mmSwR", () => ServerConfig.Num(SweepRange.Value));
            ServerConfig.Register("mmSwF", () => ServerConfig.Num(SweepFrostPerTick.Value));
            ServerConfig.Register("mmSwSec", () => ServerConfig.Num(SweepSeconds.Value));
            ServerConfig.Register("mmDvRoar", () => ServerConfig.Num(DiveRoarSeconds.Value));
            ServerConfig.Register("mmDvFly", () => ServerConfig.Num(DiveMaxFlySeconds.Value));
            ServerConfig.Register("mmDvGap", () => ServerConfig.Num(DiveLandGap.Value));
            ServerConfig.Register("mmDvRec", () => ServerConfig.Num(DiveRecoverSeconds.Value));
            ServerConfig.Register("mmLpRec", () => ServerConfig.Num(LeapRecoverSeconds.Value));
        }

        public static bool IsOn() => Enabled != null && ServerConfig.GetInt("mmOn", Enabled.Value ? 1 : 0) == 1;
        public static float F(string key, ConfigEntry<float> e) => ServerConfig.GetFloat(key, e.Value);
    }

    internal static class ModerMoves
    {
        public const string Tag = "[ModerMoves] ";
        public const string SlamItem = "Everheim_moder_frostslam";
        public const string SweepItem = "Everheim_moder_sweep";
        public const string DiveItem = "Everheim_moder_dive";
        // 表示名（技の札）。翻訳の鍵ではなく日本語をそのまま入れる（録画の題・戦闘の検査の技名にそのまま出る）
        public const string SlamName = "霜砕き";
        public const string SweepName = "凍て薙ぎ";
        public const string DiveName = "天墜";

        private enum Kind { None, Slam, Sweep, Dive }
        private enum DivePhase { Roar, Fly, Landing }

        private sealed class State
        {
            public Kind Active;
            public float StartAt, TriggerAt = -1f, NextTick;
            public float SweepStartYaw, SweepEndYaw, SweepYaw;
            public DivePhase Phase;
            public Vector3 LandAt;
            public float FlyAt;
            public float RecoverUntil = -1f;
            public bool SpeedTouched;
        }

        private static readonly Dictionary<int, State> _states = new Dictionary<int, State>();
        private static readonly List<Character> _tmp = new List<Character>();
        private static readonly AccessTools.FieldRef<BaseAI, float> RandomFlyTimer = AccessTools.FieldRefAccess<BaseAI, float>("m_randomFlyTimer");
        private static readonly Func<BaseAI, float, Vector3, float, bool, bool> MoveTo =
            AccessTools.MethodDelegate<Func<BaseAI, float, Vector3, float, bool, bool>>(AccessTools.Method(typeof(BaseAI), "MoveTo"));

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

        private static bool Applies(Character c) => c != null && ModerMovesConfig.IsOn() && ModerGround.Applies(c);

        /// <summary>この技の札が Everheim の足した技か（97_ModerGround の間隔の上書き・構え直しから外すため）。</summary>
        public static bool IsOurs(ItemDrop.ItemData w)
        {
            string n = w?.m_shared?.m_name;
            return n == SlamName || n == SweepName || n == DiveName;
        }

        private static Kind KindOf(ItemDrop.ItemData w)
        {
            switch (w?.m_shared?.m_name)
            {
                case SlamName: return Kind.Slam;
                case SweepName: return Kind.Sweep;
                case DiveName: return Kind.Dive;
                default: return Kind.None;
            }
        }

        // =========================================================== 技の札を作る（ZNetScene.Awake の後）
        private static bool _built;

        public static void Build(ZNetScene scene)
        {
            if (_built || scene == null || !ModerMovesConfig.Enabled.Value) return;
            GameObject dragon = scene.GetPrefab(ModerRaid.ModerPrefab);
            Humanoid hum = dragon != null ? dragon.GetComponent<Humanoid>() : null;
            if (hum == null) { Plugin.Log.LogWarning(Tag + "Dragon が見つからないので技を足さない"); return; }
            _built = true;
            var made = new List<string>();
            if (ModerMovesConfig.Slam.Value)
                made.Add(Make(hum, "dragon_claw_left", SlamItem, SlamName, sh =>
                {
                    sh.m_aiAttackInterval = ModerMovesConfig.SlamInterval.Value;
                    sh.m_aiAttackRange = 14f;
                    sh.m_aiAttackRangeMin = 5f;
                    sh.m_aiAttackMaxAngle = 25f;
                    sh.m_attack.m_speedFactorRotation = 0.6f;   // 振りかぶる間は相手へ向き直る（R6）。当たりの後はバニラの合図で止まる
                }));
            if (ModerMovesConfig.Sweep.Value)
                made.Add(Make(hum, "dragon_coldbreath", SweepItem, SweepName, sh =>
                {
                    sh.m_aiAttackInterval = ModerMovesConfig.SweepInterval.Value;
                    sh.m_aiAttackRange = 16f;
                    sh.m_aiAttackRangeMin = 4f;
                    sh.m_aiAttackMaxAngle = 40f;
                }));
            if (ModerMovesConfig.Dive.Value)
                made.Add(Make(hum, "dragon_taunt", DiveItem, DiveName, sh =>
                {
                    sh.m_aiAttackInterval = ModerMovesConfig.DiveInterval.Value;
                    sh.m_aiAttackRange = 45f;
                    sh.m_aiAttackRangeMin = ModerMovesConfig.DiveMinRange.Value;
                    sh.m_aiAttackMaxAngle = 30f;
                }));
            Plugin.Log.LogInfo(Tag + $"技を足した: {string.Join(" / ", made.ToArray())}・Dragon の持ち物 {hum.m_defaultItems.Length} 件");
        }

        private static string Make(Humanoid hum, string from, string item, string shown, Action<ItemDrop.ItemData.SharedData> tune)
        {
            GameObject src = BossFights.FindItem(hum, from);
            if (src == null) return $"{shown}=もと {from} が無い";
            if (BossFights.FindItem(hum, item) != null) return $"{shown}=もうある";
            GameObject go = BossFights.Clone(src, item);
            ItemDrop d = go.GetComponent<ItemDrop>();
            ItemDrop.ItemData.SharedData sh = d.m_itemData.m_shared;
            // 🔴 SharedData は複製でもバニラと同じ参照になりうるので、写してから書き換える（バニラの技の値を変えないため）
            sh = (ItemDrop.ItemData.SharedData)AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(sh, null);
            sh.m_attack = sh.m_attack.Clone();
            d.m_itemData.m_shared = sh;
            sh.m_name = shown;
            sh.m_aiWhenWalking = true;
            sh.m_aiWhenFlying = false;
            sh.m_aiWhenSwiming = false;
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
            if (k == Kind.None) { s.Active = Kind.None; return; }
            s.Active = k;
            s.StartAt = Time.time;
            s.TriggerAt = -1f;
            Character target = (h.GetComponent<MonsterAI>())?.GetTargetCreature();
            Vector3 toT = target != null ? target.transform.position - h.transform.position : h.transform.forward;
            toT.y = 0f;
            if (toT.sqrMagnitude < 0.01f) toT = h.transform.forward;
            float yawT = Quaternion.LookRotation(toT).eulerAngles.y;
            switch (k)
            {
                case Kind.Slam:
                    SetSpeed(h, s, 0.8f);
                    break;
                case Kind.Sweep:
                    float half = ModerMovesConfig.F("mmSwA", ModerMovesConfig.SweepHalfAngle);
                    s.SweepStartYaw = yawT - half;
                    s.SweepEndYaw = yawT + half;
                    s.SweepYaw = h.transform.eulerAngles.y;
                    SetSpeed(h, s, ModerMovesConfig.F("mmSwS", ModerMovesConfig.SweepSpeed));
                    break;
                case Kind.Dive:
                    s.Phase = DivePhase.Roar;
                    PlayBossSpawnSound(h.transform.position);
                    break;
            }
            Plugin.Log.LogInfo(Tag + $"技 {w.m_shared.m_name} 始め（相手まで {(target != null ? ServerConfig.Num(Utils.DistanceXZ(target.transform.position, h.transform.position)) : "-")}m）");
        }

        /// <summary>動きの当たりの合図（持ち主）。霜砕きの衝撃・凍て薙ぎの息の始まり。</summary>
        public static void OnTrigger(Humanoid h)
        {
            if (!Applies(h)) return;
            State s = Get(h);
            if (s.Active == Kind.None || s.TriggerAt >= 0f) return;
            s.TriggerAt = Time.time;
            if (s.Active == Kind.Slam)
            {
                SetSpeed(h, s, ModerMovesConfig.F("mmSlamRs", ModerMovesConfig.SlamRecoverSpeed));
                // 衝撃の位置: 正面へ、相手までの距離（6〜14m に収める）。相手が正面から外れていても正面のまま（避けられる）
                Character target = (h.GetComponent<MonsterAI>())?.GetTargetCreature();
                float d = target != null ? Mathf.Clamp(Utils.DistanceXZ(target.transform.position, h.transform.position), 6f, 14f) : 10f;
                Vector3 at = h.transform.position + h.transform.forward * d;
                // 🔴 高さはボスの足に合わせる。地形の高さ（GetGroundHeight）で取ると、床や建物の上・検査の上空の床では下へずれて誰にも当たらない（2026-11-10 の戦わせる検査で 0 体）
                at.y = h.transform.position.y;
                float r = ModerMovesConfig.F("mmSlamR", ModerMovesConfig.SlamRadius);
                int n = AreaHit(h, at, r, ModerMovesConfig.F("mmSlamB", ModerMovesConfig.SlamBlunt), ModerMovesConfig.F("mmSlamF", ModerMovesConfig.SlamFrost),
                                ModerMovesConfig.F("mmSlamP", ModerMovesConfig.SlamPush), Vector3.zero, 180f);
                ZRoutedRpc.instance?.InvokeRoutedRPC(ZRoutedRpc.Everybody, ModerGround.RpcQuake, at, r);
                Plugin.Log.LogInfo(Tag + $"霜砕き 衝撃: 正面 {ServerConfig.Num(d)}m・半径 {ServerConfig.Num(r)}m・当てた {n} 体");
            }
            else if (s.Active == Kind.Sweep)
            {
                s.NextTick = Time.time;
                Plugin.Log.LogInfo(Tag + $"凍て薙ぎ 息を吐き始めた（向き {ServerConfig.Num(h.transform.eulerAngles.y)}°・{ServerConfig.Num(s.SweepStartYaw)}°→{ServerConfig.Num(s.SweepEndYaw)}°）");
            }
        }

        // =========================================================== 毎フレーム（持ち主）
        public static void AfterUpdateAI(MonsterAI ai, float dt)
        {
            Character c = ai.GetComponent<Character>();
            if (!Applies(c)) return;
            State s = Get(c);
            Humanoid h = c as Humanoid;

            // 後隙: 動かず技も出さない（InAttack を真にして止める・R2 R4）
            if (s.RecoverUntil > 0f)
            {
                if (Time.time < s.RecoverUntil) { ai.StopMoving(); return; }
                s.RecoverUntil = -1f;
                Plugin.Log.LogInfo(Tag + "後隙 終わり");
            }

            if (s.Active == Kind.Dive) { TickDive(ai, c, s, dt); return; }
            if (s.Active == Kind.None) return;

            bool inAtk = c.InAttack();
            if (!inAtk && Time.time - s.StartAt > 0.4f)
            {
                End(c, s, "動きが終わった");
                return;
            }
            if (s.Active == Kind.Sweep) TickSweep(c, s, dt);
            if (s.Active == Kind.Slam && s.TriggerAt < 0f)
            {
                // 溜めが徐々に深くなる（R5）: 0.8 倍から、1.2 秒かけて振りかぶりの速さまで落とす
                float k = Mathf.Clamp01((Time.time - s.StartAt) / 1.2f);
                SetSpeed(c, s, Mathf.Lerp(0.8f, ModerMovesConfig.F("mmSlamWs", ModerMovesConfig.SlamWindupSpeed), k));
            }
            if (Time.time - s.StartAt > 12f) End(c, s, "時間切れ");
        }

        private static void TickSweep(Character c, State s, float dt)
        {
            float rate = ModerMovesConfig.F("mmSwT", ModerMovesConfig.SweepTurnRate);
            // 息の前（溜め）: ゆっくり左の端へ構える（R5・読める）。息の間: 左から右へ一定の速さで振る
            float goal = s.TriggerAt < 0f ? s.SweepStartYaw : s.SweepEndYaw;
            float step = (s.TriggerAt < 0f ? rate * 0.6f : rate) * dt;
            s.SweepYaw = Mathf.MoveTowardsAngle(s.SweepYaw, goal, step);
            Quaternion q = Quaternion.Euler(0f, s.SweepYaw, 0f);
            c.transform.rotation = q;
            c.SetLookDir(q * Vector3.forward);
            if (s.TriggerAt < 0f) return;
            float secs = ModerMovesConfig.F("mmSwSec", ModerMovesConfig.SweepSeconds);
            if (Time.time - s.TriggerAt > secs || Time.time < s.NextTick) return;
            s.NextTick = Time.time + 0.25f;
            int n = AreaHit(c, c.transform.position, ModerMovesConfig.F("mmSwR", ModerMovesConfig.SweepRange), 0f,
                            ModerMovesConfig.F("mmSwF", ModerMovesConfig.SweepFrostPerTick), 10f, q * Vector3.forward, 14f);
            if (n > 0) FirstN.Log("mm_sweep_hit", 20, Tag + $"凍て薙ぎ 当てた {n} 体（向き {ServerConfig.Num(s.SweepYaw)}°）");
        }

        private static void TickDive(MonsterAI ai, Character c, State s, float dt)
        {
            Character target = ai.GetTargetCreature();
            float since = Time.time - s.StartAt;
            switch (s.Phase)
            {
                case DivePhase.Roar:
                    if (since < ModerMovesConfig.F("mmDvRoar", ModerMovesConfig.DiveRoarSeconds)) return;
                    if (target == null) { End(c, s, "相手がいない"); return; }
                    Vector3 back = c.transform.position - target.transform.position;
                    back.y = 0f;
                    back = back.sqrMagnitude > 0.01f ? back.normalized : -c.transform.forward;
                    s.LandAt = target.transform.position + back * ModerMovesConfig.F("mmDvGap", ModerMovesConfig.DiveLandGap);
                    s.Phase = DivePhase.Fly;
                    s.FlyAt = Time.time;
                    RandomFlyTimer(ai) = 0f;
                    c.TakeOff();
                    Plugin.Log.LogInfo(Tag + $"天墜 飛ぶ（相手まで {ServerConfig.Num(Utils.DistanceXZ(target.transform.position, c.transform.position))}m）");
                    return;
                case DivePhase.Fly:
                    if (target != null)
                    {
                        // 相手が動いたら降りる所も追う（手前 DiveLandGap m）
                        Vector3 b = c.transform.position - target.transform.position;
                        b.y = 0f;
                        if (b.sqrMagnitude > 0.01f) s.LandAt = target.transform.position + b.normalized * ModerMovesConfig.F("mmDvGap", ModerMovesConfig.DiveLandGap);
                    }
                    float d = Utils.DistanceXZ(s.LandAt, c.transform.position);
                    float fly = Time.time - s.FlyAt;
                    if (fly > 1.8f && (d < 2.5f || fly > ModerMovesConfig.F("mmDvFly", ModerMovesConfig.DiveMaxFlySeconds)))
                    {
                        s.Phase = DivePhase.Landing;
                        RandomFlyTimer(ai) = 0f;
                        c.Land();
                        Plugin.Log.LogInfo(Tag + $"天墜 降りる（飛んで {ServerConfig.Num(fly)} 秒・降りる所まで {ServerConfig.Num(d)}m）");
                        return;
                    }
                    MoveTo(ai, dt, s.LandAt, 0f, true);
                    if (target != null)
                    {
                        Vector3 look = target.transform.position - c.transform.position;
                        look.y = 0f;
                        if (d < 8f && look.sqrMagnitude > 0.01f) c.SetLookDir(look);   // 降りる前に相手へ向く（R6）
                    }
                    return;
                case DivePhase.Landing:
                    // 地面に着いたら 97_ModerGround が着地の衝撃を出し、OnLanded で後隙に入る
                    if (Time.time - s.FlyAt > 12f) End(c, s, "降りきれなかった");
                    return;
            }
        }

        /// <summary>97_ModerGround の着地の衝撃の直後に呼ぶ（天墜でも、止まったときの飛びかかりでも）。</summary>
        public static void OnLanded(Character c)
        {
            if (!Applies(c)) return;
            State s = Get(c);
            float rec;
            if (s.Active == Kind.Dive)
            {
                rec = ModerMovesConfig.F("mmDvRec", ModerMovesConfig.DiveRecoverSeconds);
                End(c, s, "着地");
            }
            else rec = ModerMovesConfig.F("mmLpRec", ModerMovesConfig.LeapRecoverSeconds);
            if (rec <= 0f) return;
            s.RecoverUntil = Time.time + rec;
            Plugin.Log.LogInfo(Tag + $"後隙 {ServerConfig.Num(rec)} 秒（着地の後）");
        }

        private static void End(Character c, State s, string why)
        {
            if (s.SpeedTouched) SetSpeed(c, s, 1f);
            s.SpeedTouched = false;
            Plugin.Log.LogInfo(Tag + $"技 {s.Active} 終わり（{why}・{ServerConfig.Num(Time.time - s.StartAt)} 秒）");
            s.Active = Kind.None;
        }

        /// <summary>天墜の飛んでいる間と、後隙の間は「技の最中」として扱う（AI が別の技を出さず、ランダムな着陸もしない）。</summary>
        public static bool ForceInAttack(Humanoid h)
        {
            if (h == null || ModerRaid.ModerSet.Count == 0 || !ModerRaid.ModerSet.Contains(h)) return false;
            if (!_states.TryGetValue(h.GetInstanceID(), out State s)) return false;
            return (s.Active == Kind.Dive && s.Phase != DivePhase.Roar) || (s.RecoverUntil > 0f && Time.time < s.RecoverUntil);
        }

        private static void SetSpeed(Character c, State s, float f)
        {
            ZSyncAnimation z = c.GetComponent<ZSyncAnimation>();
            if (z == null) return;
            z.SetSpeed(f);
            s.SpeedTouched = f != 1f;
        }

        /// <summary>半径の中の敵に当てる。dir が零でなければ、その向きから halfAngle 度の内側だけ。</summary>
        private static int AreaHit(Character c, Vector3 at, float r, float blunt, float frost, float push, Vector3 dir, float halfAngle)
        {
            _tmp.Clear();
            Character.GetCharactersInRange(at, r, _tmp);
            int n = 0;
            foreach (Character o in _tmp)
            {
                if (o == null || o == c || o.IsDead() || !BaseAI.IsEnemy(c, o)) continue;
                Vector3 to = o.transform.position - c.transform.position;
                to.y = 0f;
                if (dir != Vector3.zero && Vector3.Angle(dir, to) > halfAngle) continue;
                Vector3 away = o.transform.position - at;
                away.y = 0f;
                away = away.sqrMagnitude > 0.01f ? away.normalized : (to.sqrMagnitude > 0.01f ? to.normalized : c.transform.forward);
                HitData hit = new HitData();
                hit.m_blockable = true;   // 2026-11-21: 付け忘れで盾を抜けていた（HitData の既定は false）
                hit.m_dodgeable = true;
                hit.m_damage.m_blunt = blunt;
                hit.m_damage.m_frost = frost;
                hit.m_pushForce = push;
                hit.m_staggerMultiplier = 1f;
                hit.m_point = o.GetCenterPoint();
                hit.m_dir = (away + Vector3.up * 0.3f).normalized;
                hit.m_hitType = HitData.HitType.EnemyHit;
                hit.SetAttacker(c);
                o.Damage(hit);
                n++;
            }
            return n;
        }

        // =========================================================== 咆哮の音（バニラのボスが出現するときの音・R10）
        private static EffectList _spawnSfx;
        private static bool _spawnSfxLooked;

        internal static void PlayBossSpawnSound(Vector3 at)
        {
            ZRoutedRpc.instance?.InvokeRoutedRPC(ZRoutedRpc.Everybody, RpcRoar, at);
        }

        public const string RpcRoar = "Everheim_ModerMovesRoar";

        private static void RPC_Roar(long sender, Vector3 at)
        {
            try
            {
                if (!_spawnSfxLooked)
                {
                    _spawnSfxLooked = true;
                    _spawnSfx = FindSpawnSfx(out string from);
                    Plugin.Log.LogInfo(Tag + $"出現の音: {from}");
                }
                _spawnSfx?.Create(at, Quaternion.identity);
            }
            catch (Exception e) { FirstN.Log("mm_roar_err", 2, Tag + "出現の音を鳴らせなかった: " + e.Message); }
        }

        /// <summary>バニラのボスが出現するときの音。①モデルの祭壇（OfferingBowl の m_bossPrefab が Dragon）の「ボスが出た」効果の音（sfx_）
        /// ②祭壇が読み込まれていなければ、祭壇が鳴らす音の prefab `sfx_spawn`（Therzie が `sfx_spawn_TW` として写している元）。
        /// 🔴 ほかのボスの祭壇は使わない（2026-11-10 の検査で、mod のボスの祭壇 offeraltar_corsairs の音を拾った）。</summary>
        private static EffectList FindSpawnSfx(out string from)
        {
            var list = new List<EffectList.EffectData>();
            OfferingBowl bowl = null;
            foreach (OfferingBowl b in Resources.FindObjectsOfTypeAll<OfferingBowl>())
                if (b != null && b.m_bossPrefab != null && b.m_bossPrefab.name == ModerRaid.ModerPrefab) { bowl = b; break; }
            if (bowl != null && bowl.m_spawnBossDoneffects?.m_effectPrefabs != null)
                foreach (EffectList.EffectData e in bowl.m_spawnBossDoneffects.m_effectPrefabs)
                    if (e != null && e.m_prefab != null && e.m_prefab.name.StartsWith("sfx", StringComparison.OrdinalIgnoreCase)) list.Add(e);
            if (list.Count > 0)
            {
                from = $"モデルの祭壇（{bowl.name}）の {list[0].m_prefab.name}";
                return new EffectList { m_effectPrefabs = list.ToArray() };
            }
            GameObject sfx = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab("sfx_spawn") : null;
            if (sfx == null)
                foreach (GameObject g in Resources.FindObjectsOfTypeAll<GameObject>())
                    if (g != null && g.name == "sfx_spawn" && g.transform.parent == null) { sfx = g; break; }
            if (sfx == null) { from = "モデルの祭壇も sfx_spawn も見つからない（挑発の動きの声だけ）"; return null; }
            from = $"sfx_spawn（モデルの祭壇は読み込まれていない{(bowl != null ? "・祭壇に音が無い" : "")}）";
            return new EffectList { m_effectPrefabs = new[] { new EffectList.EffectData { m_prefab = sfx, m_enabled = true } } };
        }

        public static void RegisterRpcs()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.Register<Vector3>(RpcRoar, RPC_Roar);
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_ModerMoves
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ZNetScene __instance)
        {
            try { ModerMoves.Build(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(ModerMoves.Tag + "技を足せなかった: " + e); }
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    public static class Game_Start_ModerMoves
    {
        private static void Postfix()
        {
            try { ModerMoves.RegisterRpcs(); }
            catch (Exception e) { Plugin.Log.LogWarning(ModerMoves.Tag + "RPC を登録できなかった: " + e); }
        }
    }

    [HarmonyPatch(typeof(Attack), nameof(Attack.Start))]
    public static class Attack_Start_ModerMoves
    {
        private static void Postfix(bool __result, Humanoid ___m_character, ItemDrop.ItemData ___m_weapon)
        {
            if (!__result || ___m_weapon == null || ___m_character == null || ModerRaid.ModerSet.Count == 0) return;
            try { ModerMoves.OnAttackStarted(___m_character, ___m_weapon); }
            catch (Exception e) { FirstN.Log("mm_atk_err", 3, ModerMoves.Tag + "技の始まりの処理に失敗: " + e); }
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.OnAttackTrigger))]
    public static class Humanoid_OnAttackTrigger_ModerMoves
    {
        private static void Postfix(Humanoid __instance)
        {
            if (ModerRaid.ModerSet.Count == 0) return;
            try { ModerMoves.OnTrigger(__instance); }
            catch (Exception e) { FirstN.Log("mm_trig_err", 3, ModerMoves.Tag + "当たりの合図の処理に失敗: " + e); }
        }
    }

    [HarmonyPatch(typeof(MonsterAI), nameof(MonsterAI.UpdateAI))]
    public static class MonsterAI_UpdateAI_ModerMoves
    {
        private static void Postfix(MonsterAI __instance, float dt)
        {
            if (ModerRaid.ModerSet.Count == 0) return;
            try { ModerMoves.AfterUpdateAI(__instance, dt); }
            catch (Exception e) { FirstN.Log("mm_tick_err", 3, ModerMoves.Tag + "毎フレームの処理に失敗: " + e); }
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.InAttack))]
    public static class Humanoid_InAttack_ModerMoves
    {
        private static void Postfix(Humanoid __instance, ref bool __result)
        {
            if (__result) return;
            if (ModerMoves.ForceInAttack(__instance)) __result = true;
        }
    }
}
