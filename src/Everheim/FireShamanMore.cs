using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 火のシャーマンの追加（2026-11-21 その2）。作者の言葉:
    ///   「火焔をまく攻撃があったよね？あれの直後火の痕跡という攻撃を発動したい。・火の痕跡は、移動した地面に持続ダメージが入るあとを残す。・効果は10秒。クールタイムはなし。」
    ///   「…スキルmodにあったナイフの煙を焚くすきるあったじゃん。あのコードを参考にしながら、煙を半径10mの広範囲に見えなくなる密度で出すのはどう？それと、その範囲内はHPのゲージと名前が見えなくなるようにしたい。」
    ///   「索敵範囲をめっちゃ広くしよう。絶対にモブが先に気づくぐらい。」
    ///   「ファイアーボールの発動射程圏内を今の5倍にして索敵したらすぐ打てるぐらいにしよう。ファイアーボールの弾の大きさを3倍にして…」
    ///   「逃げる動きはやめよう。プレイヤーが弓を構えたら、エフェクトを増加させた火焔をまく攻撃をその場で使い、プレイヤーから見て左右に動いて位置を隠すようにしたい。」
    ///   「高い属性魔法耐性と火属性耐性を持たせる。」
    ///
    /// 火焔をまく攻撃＝全周の技（FireNova）。当たりの合図で ①煙（MM94 の煙隠れと同じバニラの smokebomb_explosion を、半径 SmokeRadius に広げ濃くした写し）
    /// ②火の痕跡（TrailSeconds 秒、動いた地面に小さな燃える床を残す）を始める。煙の中の生き物は、名前と HP のゲージを出さない（EnemyHud.TestShow）。
    /// 弓: 狙っているプレイヤーが弓を引き始めたら、その場で全周の技を撃ち（間隔を無視）、StrafeSeconds 秒、プレイヤーから見て左右へ動く。
    /// </summary>
    internal static class FireShamanMoreConfig
    {
        public const string Section = FireShamanConfig.Section;

        public static ConfigEntry<bool> Trail;
        public static ConfigEntry<float> TrailSeconds, TrailStep, TrailRadius, TrailLife, TrailFire;
        public static ConfigEntry<bool> Smoke;
        public static ConfigEntry<float> SmokeRadius, SmokeSeconds, SmokeDensity;
        public static ConfigEntry<int> SmokeMax, SmokePuffs, SmokeParticleCap;
        public static ConfigEntry<bool> SmokeHidesHud;
        public static ConfigEntry<float> SenseRange, ViewRange;
        public static ConfigEntry<float> FireballAiRange, FireballSize, FireballGrowPer, FireballGrowMax, FireballPassUntil, AlertRange;
        public static ConfigEntry<bool> BowReact;
        public static ConfigEntry<float> BowReactCooldown, StrafeSeconds, StrafeFlip;
        public static ConfigEntry<string> Resist;
        public static ConfigEntry<float> ProbeBowEvery;

        public static void Bind(ConfigFile c)
        {
            Trail = c.Bind(Section, "Trail", true, "全周の技（火焔をまく攻撃）の後、火の痕跡を残す（2026-11-21 作者「火の痕跡は、移動した地面に持続ダメージが入るあとを残す」）。");
            TrailSeconds = c.Bind(Section, "TrailSeconds", 10f, new ConfigDescription("火の痕跡を残し続ける秒数（作者「効果は10秒」）。間隔はない（全周の技のたびに始まる）。", new AcceptableValueRange<float>(1f, 60f)));
            TrailStep = c.Bind(Section, "TrailStep", 1.2f, new ConfigDescription("この距離（m）動くごとに痕跡を1つ置く。", new AcceptableValueRange<float>(0.3f, 5f)));
            TrailRadius = c.Bind(Section, "TrailRadius", 1.2f, new ConfigDescription("痕跡1つの半径（m・起動時に作る）。", new AcceptableValueRange<float>(0.3f, 4f)));
            TrailLife = c.Bind(Section, "TrailLife", 6f, new ConfigDescription("痕跡1つが燃え続ける秒数（起動時に作る）。", new AcceptableValueRange<float>(1f, 30f)));
            TrailFire = c.Bind(Section, "TrailFire", 3f, new ConfigDescription("痕跡の火のダメージ（0.5 秒ごと・起動時に作る）。", new AcceptableValueRange<float>(0f, 100f)));
            Smoke = c.Bind(Section, "Smoke", true, "全周の技の当たりで、見えなくなるほど濃い煙を広く出す（2026-11-21 作者「煙を半径10mの広範囲に見えなくなる密度で」）。");
            SmokeRadius = c.Bind(Section, "SmokeRadius", 10f, new ConfigDescription("煙の半径（m）。名前と HP を隠す範囲もこれ。", new AcceptableValueRange<float>(2f, 25f)));
            SmokeSeconds = c.Bind(Section, "SmokeSeconds", 20f, new ConfigDescription("煙が残る秒数（作者「持続もめっちゃ残して」）。", new AcceptableValueRange<float>(3f, 60f)));
            SmokeDensity = c.Bind(Section, "SmokeDensity", 1.5f, new ConfigDescription("煙の粒の出る量の倍率（大きいほど濃く・重い）。2026-11-21 作者「煙幕量全然ない」で 4 → 6、2026-11-23 作者「煙幕がめっちゃラグい…もっと軽くしてほしい」で 6 → 1.5（粒を減らし、1粒を SmokeSize 倍に大きくして同じ広さを覆う）。", new AcceptableValueRange<float>(0.5f, 12f)));
            if (Mathf.Approximately(SmokeDensity.Value, 4f) || Mathf.Approximately(SmokeDensity.Value, 6f)) SmokeDensity.Value = 1.5f;
            SmokePuffs = c.Bind(Section, "SmokePuffs", 7, new ConfigDescription("煙の塊の数（真ん中に1つ、残りを半径の内側に輪に置いて 10m を埋める）。", new AcceptableValueRange<int>(1, 12)));
            SmokeParticleCap = c.Bind(Section, "SmokeParticleCap", 120, new ConfigDescription("煙の塊1つの、粒の系統ごとの上限（重くならないため・起動時に作る）。2026-11-23 600 → 120（軽くする）。", new AcceptableValueRange<int>(20, 3000)));
            if (SmokeParticleCap.Value == 600) SmokeParticleCap.Value = 120;
            SmokeMax = c.Bind(Section, "SmokeMax", 4, new ConfigDescription("世界に同時に出せる煙の数（重くならないための上限）。", new AcceptableValueRange<int>(1, 20)));
            SmokeHidesHud = c.Bind(Section, "SmokeHidesHud", true, "煙の中にいる生き物の名前と HP のゲージを出さない（各自の画面）。");
            SenseRange = c.Bind(Section, "SenseRange", 100f, new ConfigDescription("この距離（m）のプレイヤーには、見えていなくても必ず気づく（作者「絶対にモブが先に気づくぐらい」）。0 で足さない。", new AcceptableValueRange<float>(0f, 300f)));
            ViewRange = c.Bind(Section, "ViewRange", 100f, new ConfigDescription("目と耳の届く距離（m・全周を見る）。0 で変えない。", new AcceptableValueRange<float>(0f, 300f)));
            FireballAiRange = c.Bind(Section, "FireballAiRange", 5f, new ConfigDescription("火の玉を撃ち始める距離の倍率（元 19m・作者「発動射程圏内を今の5倍」）。", new AcceptableValueRange<float>(0.5f, 10f)));
            FireballSize = c.Bind(Section, "FireballSize", 4f, new ConfigDescription("火の玉の弾の大きさ（見た目と当たり）の倍率（作者「弾の大きさを3倍」→ 同日「もっとデカく」で 4）。遠いほど FireballGrowPer でさらに大きくなる。", new AcceptableValueRange<float>(0.5f, 10f)));
            if (Mathf.Approximately(FireballSize.Value, 3f)) FireballSize.Value = 4f;
            FireballGrowPer = c.Bind(Section, "FireballGrowPer", 25f, new ConfigDescription("撃つときの相手までの距離がこの m 増えるごとに、弾が1倍ぶん大きくなる（25 なら 25m で x2・50m で x3・100m で x5。作者「遠ければ遠いほど比例して弾のサイズを大きく」）。0 で変えない。", new AcceptableValueRange<float>(0f, 200f)));
            FireballGrowMax = c.Bind(Section, "FireballGrowMax", 5f, new ConfigDescription("距離で大きくする倍率の上限。", new AcceptableValueRange<float>(1f, 10f)));
            FireballPassUntil = c.Bind(Section, "FireballPassUntil", 10f, new ConfigDescription("相手がこれより遠いときに撃った火の玉は、相手までこの距離（m）に近づくまで地形や建物に当たらずすり抜ける（作者「プレイヤーと弾までの距離が10mになるまで障害物に弾が当たらないように」）。0 で切る。", new AcceptableValueRange<float>(0f, 50f)));
            AlertRange = c.Bind(Section, "AlertRange", 100f, new ConfigDescription("見えた相手にこの距離（m）から ! で身構える（作者「100m先でも!マークでファイアーボールで狙撃」）。0 で変えない。", new AcceptableValueRange<float>(0f, 300f)));
            BowReact = c.Bind(Section, "BowReact", true, "狙っているプレイヤーが弓を引き始めたら、その場で全周の技（煙）を撃ち、左右へ動いて位置を隠す。");
            BowReactCooldown = c.Bind(Section, "BowReactCooldown", 4f, new ConfigDescription("弓への反応の最短の間隔（秒・1体ごと）。", new AcceptableValueRange<float>(0f, 60f)));
            StrafeSeconds = c.Bind(Section, "StrafeSeconds", 4f, new ConfigDescription("弓への反応の後、左右へ動き続ける秒数。", new AcceptableValueRange<float>(0.5f, 20f)));
            StrafeFlip = c.Bind(Section, "StrafeFlip", 1.2f, new ConfigDescription("左右を入れ替える秒数（少しゆらぐ）。", new AcceptableValueRange<float>(0.3f, 5f)));
            Resist = c.Bind(Section, "Resist", "Fire:VeryResistant,Frost:VeryResistant,Lightning:VeryResistant,Spirit:VeryResistant,Poison:Resistant",
                "受けるダメージの耐性（属性:Normal/SlightlyResistant/Resistant/VeryResistant/Immune）。VeryResistant は 1/4。作者「高い属性魔法耐性と火属性耐性」。空で変えない。");

            ProbeBowEvery = c.Bind(Section, "ProbeBowEvery", 0f, new ConfigDescription("検証用: 戦闘の検査（CombatProbe）の中で、この秒数ごとに「弓を構えられた」ときの反応を起こす。0 で起こさない。本番では 0 のまま。", new AcceptableValueRange<float>(0f, 60f)));
            ServerConfig.Register("fsTrl", () => Trail.Value ? "1" : "0");
            ServerConfig.Register("fsTrlS", () => ServerConfig.Num(TrailSeconds.Value));
            ServerConfig.Register("fsTrlD", () => ServerConfig.Num(TrailStep.Value));
            ServerConfig.Register("fsSmk", () => Smoke.Value ? "1" : "0");
            ServerConfig.Register("fsSmkN", () => ServerConfig.Num(SmokeMax.Value));
            ServerConfig.Register("fsSense", () => ServerConfig.Num(SenseRange.Value));
            ServerConfig.Register("fsBow", () => BowReact.Value ? "1" : "0");
            ServerConfig.Register("fsBowC", () => ServerConfig.Num(BowReactCooldown.Value));
            ServerConfig.Register("fsStrS", () => ServerConfig.Num(StrafeSeconds.Value));
            ServerConfig.Register("fsStrF", () => ServerConfig.Num(StrafeFlip.Value));
            ServerConfig.Register("fsSmkP", () => ServerConfig.Num(SmokePuffs.Value));
            ServerConfig.Register("fsFbG", () => ServerConfig.Num(FireballGrowPer.Value));
            ServerConfig.Register("fsFbGM", () => ServerConfig.Num(FireballGrowMax.Value));
            ServerConfig.Register("fsFbPass", () => ServerConfig.Num(FireballPassUntil.Value));
            FireShamanThirdConfig.Bind(c);
            FireShamanFixConfig.Bind(c);
        }
    }

    /// <summary>煙の目印。どの端末でも、煙が居る間だけ一覧に入る（名前と HP を隠す範囲の判定）。</summary>
    public class EverheimShamanSmoke : MonoBehaviour
    {
        internal static readonly List<EverheimShamanSmoke> Live = new List<EverheimShamanSmoke>();
        public float Radius = 10f;
        public float Seconds = 20f;
        private float _t0;
        private bool _stopped;

        private void OnEnable() { _t0 = Time.time; _stopped = false; if (!Live.Contains(this)) Live.Add(this); }
        private void OnDisable() { Live.Remove(this); }

        private void Update()
        {
            // 終わりの3秒前に出すのをやめ、粒が消えていく間に終わる（ぷつっと消えないように）
            if (!_stopped && Time.time - _t0 > Seconds - 3f)
            {
                _stopped = true;
                foreach (ParticleSystem p in GetComponentsInChildren<ParticleSystem>()) p.Stop(false, ParticleSystemStopBehavior.StopEmitting);
            }
        }

        internal static bool Covers(Vector3 pos)
        {
            for (int i = Live.Count - 1; i >= 0; i--)
            {
                EverheimShamanSmoke s = Live[i];
                if (s == null) { Live.RemoveAt(i); continue; }
                if (s._stopped) continue;
                Vector3 d = pos - s.transform.position;
                d.y *= 0.5f;
                if (d.sqrMagnitude < s.Radius * s.Radius) return true;
            }
            return false;
        }
    }

    internal static partial class FireShamanTactics
    {
        internal const string TrailName = "Everheim_GreydwarfMage_FireTrail";
        internal const string SmokeName = "Everheim_GreydwarfMage_Smoke";
        internal const string BigFireballName = "Everheim_GreydwarfMage_FireballBig";

        private static GameObject _trail, _smoke, _bigFireball;
        private static float _fbRange0 = -1f;

        // ---------------------------------------------------------------- 起動時: 痕跡・煙・大きな火の玉・目と耳・耐性

        internal static void BuildMore(ZNetScene scene, GameObject go, Humanoid hum, List<string> notes)
        {
            var C = FireShamanMoreConfig.Section;
            // 痕跡（燃える床と同じ元を小さく）
            if (_trail == null && _floorSrc != null)
                _trail = CloneAoe(_floorSrc, TrailName, FireShamanMoreConfig.TrailRadius.Value, FireShamanMoreConfig.TrailLife.Value, FireShamanMoreConfig.TrailFire.Value, out _);
            if (_trail != null) { FireShaman.Register(scene, _trail); notes.Add($"火の痕跡（半径 {FireShamanMoreConfig.TrailRadius.Value:0.#}m・{FireShamanMoreConfig.TrailLife.Value:0.#}秒・火 {FireShamanMoreConfig.TrailFire.Value:0.#}/0.5秒）"); }

            // 煙
            if (_smoke == null) _smoke = MakeSmoke(scene, notes);
            if (_smoke != null) FireShaman.Register(scene, _smoke);

            // 火の玉: 撃ち始める距離と弾の大きさ
            foreach (GameObject g in hum.m_defaultItems ?? new GameObject[0])
            {
                if (g == null || g.name != FireShaman.FireballName) continue;
                ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(g);
                Attack a = BossFights.AttackOf(g);
                if (sh == null || a == null) continue;
                if (_fbRange0 < 0f) _fbRange0 = sh.m_aiAttackRange;
                sh.m_aiAttackRange = _fbRange0 * FireShamanMoreConfig.FireballAiRange.Value;
                if (a.m_attackProjectile != null && a.m_attackProjectile.name != BigFireballName)
                {
                    if (_bigFireball == null)
                    {
                        _bigFireball = BossFights.Clone(a.m_attackProjectile, BigFireballName);
                        float k = FireShamanMoreConfig.FireballSize.Value;
                        _bigFireball.transform.localScale = _bigFireball.transform.localScale * k;
                        foreach (ParticleSystem p in _bigFireball.GetComponentsInChildren<ParticleSystem>(true)) { var m = p.main; m.scalingMode = ParticleSystemScalingMode.Hierarchy; }
                        Projectile pr = _bigFireball.GetComponent<Projectile>();
                        if (pr != null)
                        {
                            pr.m_rayRadius = Mathf.Max(pr.m_rayRadius, 0.1f) * k;
                            float need = sh.m_aiAttackRange / Mathf.Max(1f, a.m_projectileVel) + 1f;
                            if (pr.m_ttl > 0f && pr.m_ttl < need) pr.m_ttl = need;
                        }
                    }
                    a.m_attackProjectile = _bigFireball;
                    FireShamanLook.FixImpact(scene, _bigFireball, notes);
                }
                if (_bigFireball != null) FireShaman.Register(scene, _bigFireball);
                Projectile bp = _bigFireball != null ? _bigFireball.GetComponent<Projectile>() : null;
                notes.Add($"火の玉: 撃ち始め {sh.m_aiAttackRange:0.#}m・弾 x{FireShamanMoreConfig.FireballSize.Value:0.#}（当たりの半径 {(bp != null ? bp.m_rayRadius : 0f):0.##}・寿命 {(bp != null ? bp.m_ttl : 0f):0.#}s）");
            }

            // 目と耳
            MonsterAI mai = go.GetComponent<MonsterAI>();
            float view = FireShamanMoreConfig.ViewRange.Value;
            if (mai != null && view > 0f)
            {
                float hear = Mathf.Max(mai.m_hearRange, view);   // 🔴 耳は元が 9999（音の届く距離で決まる）なので、縮めない
                notes.Add($"目 {mai.m_viewRange:0.#}→{Mathf.Max(mai.m_viewRange, view):0.#}m・耳 {mai.m_hearRange:0.#}→{hear:0.#}m・見える角 {mai.m_viewAngle:0.#}→360");
                mai.m_viewRange = Mathf.Max(mai.m_viewRange, view);
                mai.m_hearRange = hear;
                mai.m_viewAngle = 360f;
            }
            if (mai != null && FireShamanMoreConfig.AlertRange.Value > 0f)
            {
                notes.Add($"身構える距離 {mai.m_alertRange:0.#}→{Mathf.Max(mai.m_alertRange, FireShamanMoreConfig.AlertRange.Value):0.#}m");
                mai.m_alertRange = Mathf.Max(mai.m_alertRange, FireShamanMoreConfig.AlertRange.Value);
            }
            FireShamanThird.Build(scene, go, hum, notes);

            // 耐性
            string res = FireShamanMoreConfig.Resist.Value ?? "";
            if (res.Trim().Length > 0)
            {
                HitData.DamageModifiers dm = hum.m_damageModifiers;
                foreach (string part in res.Split(','))
                {
                    string[] kv = part.Trim().Split(':');
                    if (kv.Length != 2) continue;
                    HitData.DamageModifier v;
                    try { v = (HitData.DamageModifier)Enum.Parse(typeof(HitData.DamageModifier), kv[1].Trim(), true); }
                    catch { continue; }
                    switch (kv[0].Trim().ToLowerInvariant())
                    {
                        case "fire": dm.m_fire = v; break;
                        case "frost": dm.m_frost = v; break;
                        case "lightning": dm.m_lightning = v; break;
                        case "spirit": dm.m_spirit = v; break;
                        case "poison": dm.m_poison = v; break;
                        case "blunt": dm.m_blunt = v; break;
                        case "slash": dm.m_slash = v; break;
                        case "pierce": dm.m_pierce = v; break;
                    }
                }
                hum.m_damageModifiers = dm;
                notes.Add($"耐性 火 {dm.m_fire}・氷 {dm.m_frost}・雷 {dm.m_lightning}・霊 {dm.m_spirit}・毒 {dm.m_poison}");
            }
        }

        /// <summary>煙の prefab を作る。legacy は 2026-11-23 より前の作り（重さを比べる検証用・粒の量 6 倍・上限 600・光あり）。</summary>
        internal static GameObject MakeSmoke(ZNetScene scene, List<string> notes, string name = SmokeName, bool legacy = false)
        {
            if (!legacy && !FireShamanMoreConfig.Smoke.Value) return null;
            GameObject src = scene.GetPrefab("smokebomb_explosion");
            if (src == null) { notes.Add("煙: 元の smokebomb_explosion が無いので作らない"); return null; }
            GameObject g = BossFights.Clone(src, name);
            // MM94 の煙隠れと同じく、煙の塊を撒く仕組み・当たり・効果の範囲は止めて、見た目だけにする
            foreach (SmokeSpawner sp in g.GetComponentsInChildren<SmokeSpawner>(true)) sp.enabled = false;
            foreach (Collider col in g.GetComponentsInChildren<Collider>(true)) col.enabled = false;
            foreach (EffectArea ea in g.GetComponentsInChildren<EffectArea>(true)) ea.enabled = false;
            foreach (Aoe a in g.GetComponentsInChildren<Aoe>(true)) a.enabled = false;
            float sec = FireShamanMoreConfig.SmokeSeconds.Value, r = FireShamanMoreConfig.SmokeRadius.Value, dens = legacy ? 6f : FireShamanMoreConfig.SmokeDensity.Value;
            int cap = legacy ? 600 : FireShamanMoreConfig.SmokeParticleCap.Value;
            float r0 = 0f;
            int ps = 0, total = 0;
            foreach (ParticleSystem p in g.GetComponentsInChildren<ParticleSystem>(true))
            {
                var sh = p.shape;
                if (sh.enabled) r0 = Mathf.Max(r0, sh.radius * p.transform.lossyScale.x);
            }
            if (r0 < 0.5f) r0 = 3f;
            float puffR = FireShamanMoreConfig.SmokePuffs.Value > 1 ? r * 0.5f : r;   // 塊を輪に並べるので、1つは半径の半分
            float k = Mathf.Clamp(puffR / r0, 1f, 30f);
            g.transform.localScale = g.transform.localScale * k;
            foreach (ParticleSystem p in g.GetComponentsInChildren<ParticleSystem>(true))
            {
                var m = p.main;
                m.scalingMode = ParticleSystemScalingMode.Hierarchy;
                m.loop = true;
                m.duration = Mathf.Max(m.duration, 2f);
                m.startLifetimeMultiplier = Mathf.Max(m.startLifetimeMultiplier, 4f);
                m.maxParticles = Mathf.Min(cap, Mathf.Max(m.maxParticles, 50) * Mathf.CeilToInt(dens));
                var em = p.emission;
                em.rateOverTimeMultiplier = Mathf.Max(em.rateOverTimeMultiplier, 10f) * dens;
                if (em.burstCount > 0)
                {
                    var bursts = new ParticleSystem.Burst[em.burstCount];
                    em.GetBursts(bursts);
                    for (int i = 0; i < bursts.Length; i++) bursts[i].count = new ParticleSystem.MinMaxCurve(bursts[i].count.constantMax * dens);
                    em.SetBursts(bursts);
                }
                // 世界の座標で飛ぶ粒は、大きさを変えても広がらないので、速さも広げる
                if (m.simulationSpace == ParticleSystemSimulationSpace.World) m.startSpeedMultiplier *= k;
                total += m.maxParticles;
                ps++;
            }
            foreach (TimedDestruction t in g.GetComponentsInChildren<TimedDestruction>(true)) t.m_timeout = sec;
            if (g.GetComponentInChildren<TimedDestruction>(true) == null) { var td = g.AddComponent<TimedDestruction>(); td.m_timeout = sec; td.m_triggerOnAwake = true; }
            if (g.GetComponent<ZNetView>() == null) g.AddComponent<ZNetView>();
            var mark = g.AddComponent<EverheimShamanSmoke>();
            mark.Radius = puffR;
            mark.Seconds = sec;
            string light = FireShamanFix.Lighten(g, legacy);
            notes.Add($"煙（元 smokebomb_explosion・元の半径 {r0:0.#}m → x{k:0.#}・{sec:0.#}秒・粒の量 x{dens:0.#}・系統ごとの上限 {cap}・{light}）");
            return g;
        }

        // ---------------------------------------------------------------- 全周の技の当たり: 煙と火の痕跡

        private static readonly Dictionary<Humanoid, float> _trailUntil = new Dictionary<Humanoid, float>();
        private static readonly Dictionary<Humanoid, Vector3> _trailLast = new Dictionary<Humanoid, Vector3>();

        internal static void OnNova(Humanoid h)
        {
            if (!FireShamanConfig.On()) return;
            if (_smoke != null && FireShamanTacticsConfig.B("fsSmk", FireShamanMoreConfig.Smoke))
            {
                int max = ServerConfig.GetInt("fsSmkN", FireShamanMoreConfig.SmokeMax.Value);
                int puffs = Mathf.Max(1, ServerConfig.GetInt("fsSmkP", FireShamanMoreConfig.SmokePuffs.Value));
                if (EverheimShamanSmoke.Live.Count < max * puffs)
                {
                    float r = FireShamanMoreConfig.SmokeRadius.Value;
                    Vector3 c0 = h.transform.position;
                    float a0 = UnityEngine.Random.Range(0f, 360f);
                    for (int i = 0; i < puffs; i++)
                    {
                        Vector3 pos = c0;
                        if (i > 0)
                        {
                            float ang = (a0 + 360f * (i - 1) / (puffs - 1)) * Mathf.Deg2Rad;
                            pos += new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * (r * 0.55f);
                            float gy;
                            if (ZoneSystem.instance != null && ZoneSystem.instance.GetSolidHeight(pos + Vector3.up * 5f, out gy, 1000) && Mathf.Abs(gy - c0.y) < 8f) pos.y = gy;
                        }
                        UnityEngine.Object.Instantiate(_smoke, pos, Quaternion.identity);
                    }
                    FirstN.Log("fs_smoke", 20, Tag + $"全周の技で煙を出した（塊 {puffs}・半径 {r:0.#}m・{FireShamanMoreConfig.SmokeSeconds.Value:0.#}秒・今ある塊 {EverheimShamanSmoke.Live.Count}）");
                }
                else FirstN.Log("fs_smoke_cap", 6, Tag + $"煙は上限 {max} 個なので出さない");
            }
            if (_trail != null && FireShamanTacticsConfig.B("fsTrl", FireShamanMoreConfig.Trail))
            {
                if (_trailUntil.Count > 64) { _trailUntil.Clear(); _trailLast.Clear(); }
                _trailUntil[h] = Time.time + FireShamanTacticsConfig.F("fsTrlS", FireShamanMoreConfig.TrailSeconds);
                _trailLast.Remove(h);
                FirstN.Log("fs_trail_on", 20, Tag + "全周の技の後、火の痕跡を残し始めた");
            }
        }

        private static int _trailDrops;

        private static void TrailTick(Humanoid h)
        {
            float until;
            if (!_trailUntil.TryGetValue(h, out until)) return;
            if (Time.time > until || h.IsDead())
            {
                _trailUntil.Remove(h); _trailLast.Remove(h);
                FirstN.Log("fs_trail_off", 20, Tag + $"火の痕跡をやめた（ここまでに置いた痕跡 {_trailDrops}）");
                return;
            }
            Vector3 p = h.transform.position;
            Vector3 last;
            if (_trailLast.TryGetValue(h, out last))
            {
                Vector3 d = p - last; d.y = 0f;
                if (d.magnitude < FireShamanTacticsConfig.F("fsTrlD", FireShamanMoreConfig.TrailStep)) return;
            }
            _trailLast[h] = p;
            GameObject go = UnityEngine.Object.Instantiate(_trail, p, Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f));
            var hit = new HitData();
            hit.m_damage.m_fire = FireShamanMoreConfig.TrailFire.Value;
            hit.SetAttacker(h);
            IProjectile ip = go.GetComponent<IProjectile>();
            if (ip != null) ip.Setup(h, Vector3.zero, 0f, hit, null, null);
            _trailDrops++;
            FirstN.Log("fs_trail", 12, Tag + $"火の痕跡を置いた（{_trailDrops} 個目）");
        }

        // ---------------------------------------------------------------- 毎コマ: 痕跡・遠くの気づき・弓への反応・左右の動き

        private static readonly Dictionary<Humanoid, float> _senseNext = new Dictionary<Humanoid, float>();
        private static readonly Dictionary<Humanoid, float> _bowReady = new Dictionary<Humanoid, float>();
        private static readonly Dictionary<Player, float> _drawPrev = new Dictionary<Player, float>();
        private static readonly Dictionary<Player, bool> _drawFired = new Dictionary<Player, bool>();
        private static readonly Dictionary<Player, bool> _aimPrev = new Dictionary<Player, bool>();
        private static readonly int BowAimHash = ZSyncAnimation.GetHash("bow_aim");
        private sealed class Strafe { public float Until, NextFlip, Side; public Character Foe; public bool NovaDone; public float NovaBy; }
        private static readonly Dictionary<Humanoid, Strafe> _strafe = new Dictionary<Humanoid, Strafe>();
        private static readonly AccessTools.FieldRef<Character, Animator> _animF = AccessTools.FieldRefAccess<Character, Animator>("m_animator");

        /// <summary>火のシャーマンの持ち主の毎コマ。動きを決めたコマは true（ほかの動きを上書きしない）。</summary>
        internal static bool Tick(MonsterAI ai, Humanoid h)
        {
            if (h.IsDead() || !Owner(h)) return false;
            TrailTick(h);
            Sense(ai, h);
            BowWatch(ai, h);
            ProbeBow(h);
            return StrafeTick(ai, h);
        }

        private static void Sense(MonsterAI ai, Humanoid h)
        {
            float r = FireShamanTacticsConfig.F("fsSense", FireShamanMoreConfig.SenseRange);
            if (r <= 0f || SetTargetM == null) return;
            float next;
            if (_senseNext.TryGetValue(h, out next) && Time.time < next) return;
            if (_senseNext.Count > 128) _senseNext.Clear();
            _senseNext[h] = Time.time + 0.5f;
            if (ai.GetTargetCreature() != null) return;
            Player best = null;
            float bd = r;
            foreach (Player p in Player.GetAllPlayers())
            {
                if (p == null || p.IsDead() || p.InGhostMode()) continue;
                float d = Vector3.Distance(p.transform.position, h.transform.position);
                if (d < bd) { bd = d; best = p; }
            }
            if (best == null) return;
            SetTargetM.Invoke(ai, new object[] { best });
            if (!ai.IsAlerted() && SetAlertedM != null) SetAlertedM.Invoke(ai, new object[] { true });
            FirstN.Log("fs_sense", 12, Tag + $"遠くのプレイヤーに気づいた（{bd:0.0}m）");
        }

        /// <summary>プレイヤーが弓を引き始めたか（持ち主の端末のプレイヤーは IsDrawingBow、ほかは同期されるアニメの drawpercent の上がり始め）。</summary>
        private static bool DrawStarted(Player p)
        {
            float now;
            if (p == Player.m_localPlayer) now = p.IsDrawingBow() ? Mathf.Max(0.05f, p.GetAttackDrawPercentage()) : 0f;
            else
            {
                // 🔴 離れた端末のアニメの drawpercent は、プレイヤーの同期の一覧に無いと届かない。
                // 持ち主が ZDO に書く値（ZSyncAnimation の 438569＋名前のハッシュ。bow_aim は引いている間 1）を直接読む
                ZNetView nv = p.GetComponent<ZNetView>();
                ZDO z = nv != null && nv.IsValid() ? nv.GetZDO() : null;
                bool aim = z != null && z.GetInt(438569 + BowAimHash, 0) != 0;
                bool was;
                _aimPrev.TryGetValue(p, out was);
                _aimPrev[p] = aim;
                // drawpercent は放しても 0 に戻らない（0.01 未満の変化は書かれない）ので、引き始めは bow_aim の立ち上がりで見る
                if (aim && !was) { _drawPrev[p] = 0f; _drawFired[p] = true; return true; }
                if (!aim) _drawFired[p] = false;
                return false;
            }
            float prev;
            _drawPrev.TryGetValue(p, out prev);
            _drawPrev[p] = now;
            bool fired;
            _drawFired.TryGetValue(p, out fired);
            if (now < prev - 0.001f || now <= 0.001f) { _drawFired[p] = false; return false; }   // 放した・引き直し
            if (!fired && now > prev + 0.0005f && now > 0.01f) { _drawFired[p] = true; return true; }
            return false;
        }

        private static void BowWatch(MonsterAI ai, Humanoid h)
        {
            if (!FireShamanTacticsConfig.B("fsBow", FireShamanMoreConfig.BowReact)) return;
            if (_drawPrev.Count > 64) { _drawPrev.Clear(); _drawFired.Clear(); _aimPrev.Clear(); }
            Player foe = ai.GetTargetCreature() as Player;
            if (foe == null || foe.IsDead()) return;
            if (!DrawStarted(foe)) return;
            float ready;
            if (_bowReady.TryGetValue(h, out ready) && Time.time < ready) { FirstN.Log("fs_bow_cd", 6, Tag + "弓を構えられたが反応は待ち"); return; }
            if (_bowReady.Count > 64) _bowReady.Clear();
            _bowReady[h] = Time.time + FireShamanTacticsConfig.F("fsBowC", FireShamanMoreConfig.BowReactCooldown);
            if (_strafe.Count > 64) _strafe.Clear();
            _strafe[h] = new Strafe
            {
                Until = Time.time + 1.5f + FireShamanTacticsConfig.F("fsStrS", FireShamanMoreConfig.StrafeSeconds),
                NextFlip = 0f, Side = UnityEngine.Random.value < 0.5f ? -1f : 1f, Foe = foe, NovaBy = Time.time + 1.5f
            };
            FirstN.Log("fs_bow", 20, Tag + $"弓を構えられた（{Vector3.Distance(foe.transform.position, h.transform.position):0.0}m）→ 煙の全周の技と左右の動き");
        }

        private static float _probeBowNext;

        /// <summary>検証用: 戦闘の検査の的が弓を構えたことにする（検出の部分だけは確かめられない）。</summary>
        private static void ProbeBow(Humanoid h)
        {
            float every = FireShamanMoreConfig.ProbeBowEvery != null ? FireShamanMoreConfig.ProbeBowEvery.Value : 0f;
            if (every <= 0f || h != CombatProbe.Boss || CombatProbe.Target == null || Time.time < _probeBowNext || _strafe.ContainsKey(h)) return;
            _probeBowNext = Time.time + every;
            _strafe[h] = new Strafe
            {
                Until = Time.time + 1.5f + FireShamanTacticsConfig.F("fsStrS", FireShamanMoreConfig.StrafeSeconds),
                NextFlip = 0f, Side = 1f, Foe = CombatProbe.Target, NovaBy = Time.time + 1.5f
            };
            FirstN.Log("fs_bow", 20, Tag + $"検証: 弓を構えられたことにする（{Vector3.Distance(CombatProbe.Target.transform.position, h.transform.position):0.0}m）→ 煙の全周の技と左右の動き");
        }

        private static bool StrafeTick(MonsterAI ai, Humanoid h)
        {
            Strafe s;
            if (!_strafe.TryGetValue(h, out s)) return false;
            if (Time.time > s.Until || s.Foe == null || s.Foe.IsDead()) { _strafe.Remove(h); FirstN.Log("fs_strafe_end", 10, Tag + "左右の動きをやめた"); return false; }
            if (h.InAttack() || Backstep.Active(h) || h.IsStaggering()) return true;
            if (!s.NovaDone)
            {
                if (Time.time > s.NovaBy) { s.NovaDone = true; }   // 撃てないまま時間が来たら、動くだけ
                else
                {
                    ItemDrop.ItemData nova = FireShaman.EquipByName(h, FireShaman.NovaName);
                    if (nova != null)
                    {
                        nova.m_lastAttackTime = Time.time - nova.m_shared.m_aiAttackInterval - 0.01f;
                        _sinceAttack(h) = 100f;
                        if (h.StartAttack(s.Foe, false)) { s.NovaDone = true; FirstN.Log("fs_bow_nova", 20, Tag + "弓への反応で全周の技を撃った"); return true; }
                    }
                    return true;
                }
            }
            if (Time.time >= s.NextFlip)
            {
                s.Side = -s.Side;
                s.NextFlip = Time.time + FireShamanTacticsConfig.F("fsStrF", FireShamanMoreConfig.StrafeFlip) * UnityEngine.Random.Range(0.7f, 1.3f);
                FirstN.Log("fs_strafe", 20, Tag + $"左右に動く（{(s.Side > 0 ? "右" : "左")}）");
            }
            Vector3 to = s.Foe.transform.position - h.transform.position;
            to.y = 0f;
            if (to.sqrMagnitude < 0.01f) return true;
            Vector3 side = Vector3.Cross(Vector3.up, to.normalized) * s.Side;
            ai.MoveTowards(side, true);
            return true;
        }
    }

    [HarmonyPatch(typeof(EnemyHud), "TestShow")]
    public static class EnemyHud_TestShow_ShamanSmoke
    {
        private static void Postfix(Character c, ref bool __result)
        {
            if (!__result || c == null || EverheimShamanSmoke.Live.Count == 0) return;
            try
            {
                if (FireShamanMoreConfig.SmokeHidesHud != null && FireShamanMoreConfig.SmokeHidesHud.Value && EverheimShamanSmoke.Covers(c.GetCenterPoint()))
                    __result = false;
            }
            catch (Exception e) { FirstN.Log("fs_hud_err", 3, FireShaman.Tag + "名前を隠すところで例外: " + e.Message); }
        }
    }
}
