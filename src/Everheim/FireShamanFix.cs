using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 火のシャーマン その4（2026-11-23・作者が遊んだ後の直し）。作者の言葉:
    ///   「黒い森の火のドワーフシャーマンの火のブレスがダメージ判定が描画している判定と重なっていないです。描画している判定に重ねてほしい。
    ///    そして、近距離いかれたときの煙幕がめっちゃラグいです。緑の光をなくしてほしい。そして、もっと軽くしてほしい。
    ///    それと、ファイアーボールは直撃した場合、最低10%は割合で削って欲しい。炎のdotダメージに10%を載せないでね。」
    ///
    /// ① ブレスの当たり: 前は「口から狙いの向きへ 70m・太さ 2.5m の筒」で、見た目（モデルの息の粒）の長さと関係なく当てていた。
    ///    今は、吐いている見た目の粒（ParticleSystem の生きている粒）の上に体が重なったときだけ当てる。粒が無い所（見た目の先）には当たらない。
    /// ② 煙幕: 光（Light）を全部外す（緑の光）。粒の数を減らし、1粒を大きくして同じ広さを覆う。粒の当たり・影・光の段も切る。
    /// ③ 火の玉の直撃: 弾が体に直接当たった時だけ、受けたダメージが最大体力の FireballMinPct に届かなければ、足りない分を足す。
    ///    燃える継続ダメージ（燃える床・燃焼の状態）は弾の直撃の口を通らないので、割合は載らない。
    ///    直撃の知らせは、弾の持ち主から相手の持ち主の端末へ送る（相手の体力はその端末が持つ）。
    /// </summary>
    internal static class FireShamanFixConfig
    {
        public const string Section = FireShamanConfig.Section;
        public static ConfigEntry<bool> BreathOnVisual;
        public static ConfigEntry<float> BreathVisualPad;
        public static ConfigEntry<float> FireballMinPct;
        public static ConfigEntry<bool> SmokeNoLights;
        public static ConfigEntry<float> SmokeSize;

        public static void Bind(ConfigFile c)
        {
            BreathOnVisual = c.Bind(Section, "BreathOnVisual", true, "ブレスは、見えている炎の粒の上に体が重なったときだけ当てる（2026-11-23 作者「描画している判定に重ねてほしい」）。false で前の筒（口から狙いの向きへ届く距離・太さ BreathWidth）。");
            BreathVisualPad = c.Bind(Section, "BreathVisualPad", 0.3f, new ConfigDescription("粒の縁から、体の縁までの許し（m）。", new AcceptableValueRange<float>(0f, 3f)));
            FireballMinPct = c.Bind(Section, "FireballMinPct", 0.1f, new ConfigDescription("火の玉が体に直撃したとき、最低でも削る最大体力の割合（0.1＝10%）。燃える継続ダメージには載せない。0 で足さない。", new AcceptableValueRange<float>(0f, 1f)));
            SmokeNoLights = c.Bind(Section, "SmokeNoLights", true, "煙幕の光（緑の光）を外す（起動時に作る）。");
            SmokeSize = c.Bind(Section, "SmokeSize", 2.2f, new ConfigDescription("煙幕の1粒の大きさの倍率（粒を減らした分を大きさで覆う・起動時に作る）。", new AcceptableValueRange<float>(0.5f, 6f)));
            ServerConfig.Register("fsBrVis", () => BreathOnVisual.Value ? "1" : "0");
            ServerConfig.Register("fsFbPct", () => ServerConfig.Num(FireballMinPct.Value));
            FireShamanLookConfig.Bind(c);
        }
    }

    internal static class FireShamanFix
    {
        private const string Tag = FireShaman.Tag;
        internal const string RpcPct = "Everheim_FsFireballPct";

        // ---------------------------------------------------------------- ① ブレスの粒

        private static ParticleSystem.Particle[] _buf = new ParticleSystem.Particle[1024];
        private static readonly Dictionary<GameObject, ParticleSystem[]> _systems = new Dictionary<GameObject, ParticleSystem[]>();

        /// <summary>見た目の粒の中で、点 pt にいちばん近い粒の縁までの距離（m・負なら粒の中）。粒が1つも無ければ +∞。reach に口から狙いの向きへの粒の届き（m）。</summary>
        internal static float NearestParticle(GameObject stream, Vector3 mouth, Vector3 aim, Vector3[] pts, out float reach, out int count)
        {
            reach = 0f; count = 0;
            float best = float.PositiveInfinity;
            if (stream == null) return best;
            if (!_systems.TryGetValue(stream, out ParticleSystem[] ps) || ps == null)
            {
                if (_systems.Count > 32) _systems.Clear();
                ps = stream.GetComponentsInChildren<ParticleSystem>(true);
                _systems[stream] = ps;
            }
            foreach (ParticleSystem s in ps)
            {
                if (s == null) continue;
                int max = s.main.maxParticles;
                if (_buf.Length < max) _buf = new ParticleSystem.Particle[Mathf.Min(max, 20000)];
                int n = s.GetParticles(_buf);
                if (n <= 0) continue;
                ParticleSystem.MainModule m = s.main;
                Transform space = m.simulationSpace == ParticleSystemSimulationSpace.World ? null
                                : m.simulationSpace == ParticleSystemSimulationSpace.Custom && m.customSimulationSpace != null ? m.customSimulationSpace : s.transform;
                float scale = m.scalingMode == ParticleSystemScalingMode.Hierarchy || space != null ? Mathf.Abs(s.transform.lossyScale.x) : 1f;
                for (int i = 0; i < n; i++)
                {
                    Vector3 pos = space == null ? _buf[i].position : space.TransformPoint(_buf[i].position);
                    float rad = 0.5f * _buf[i].GetCurrentSize(s) * scale;
                    float along = Vector3.Dot(pos - mouth, aim);
                    if (along > reach) reach = along;
                    count++;
                    for (int k = 0; k < pts.Length; k++)
                    {
                        float d = Vector3.Distance(pos, pts[k]) - rad;
                        if (d < best) best = d;
                    }
                }
            }
            return best;
        }

        // ---------------------------------------------------------------- ③ 火の玉の直撃

        private static readonly MethodInfo MFindHit = AccessTools.Method(typeof(Projectile), "FindHitObject");
        private static readonly AccessTools.FieldRef<Projectile, Character> _owner = AccessTools.FieldRefAccess<Projectile, Character>("m_owner");
        private static readonly AccessTools.FieldRef<Projectile, ItemDrop.ItemData> _weapon = AccessTools.FieldRefAccess<Projectile, ItemDrop.ItemData>("m_weapon");

        /// <summary>この弾がシャーマンの火の玉か。</summary>
        internal static bool IsShamanFireball(Projectile p)
        {
            if (p == null) return false;
            Character o = _owner(p);
            if (o == null || !FireShaman.IsMage(o)) return false;
            if (p.gameObject.name.StartsWith(FireShamanTactics.BigFireballName, StringComparison.Ordinal)) return true;
            ItemDrop.ItemData w = _weapon(p);
            return w != null && FireShaman.NameOf(o as Humanoid, w) == FireShaman.FireballName;
        }

        /// <summary>弾の当たり（持ち主の端末）の前: 体に直接当たったなら、その相手を返す。</summary>
        internal static Character DirectTarget(Projectile p, Collider col)
        {
            if (col == null || MFindHit == null || !IsShamanFireball(p)) return null;
            GameObject go = MFindHit.Invoke(null, new object[] { col }) as GameObject;
            Character c = go != null ? go.GetComponent<Character>() : null;
            if (c == null || c.IsDead()) return null;
            Character o = _owner(p);
            return BaseAI.IsEnemy(o, c) ? c : null;
        }

        /// <summary>弾の当たりの後: 直撃の知らせを相手の持ち主の端末へ。</summary>
        internal static void SendDirect(Projectile p, Character target)
        {
            float pct = FireShamanConfig.F("fsFbPct", FireShamanFixConfig.FireballMinPct);
            if (pct <= 0f || target == null) return;
            ZNetView nv = target.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid()) return;
            Character o = _owner(p);
            ZDOID from = o != null && o.GetComponent<ZNetView>() != null && o.GetComponent<ZNetView>().IsValid() ? o.GetComponent<ZNetView>().GetZDO().m_uid : ZDOID.None;
            nv.InvokeRPC(RpcPct, pct, from, p.transform.position);
        }

        // 受けた側（相手の持ち主）: 直前に受けたダメージを覚えておき、知らせが来たら足りない分を足す
        private struct Taken { public ZDOID From; public float Amount; public float At; }
        private static readonly Dictionary<Character, Taken> _taken = new Dictionary<Character, Taken>();
        [ThreadStatic] private static float _before;

        internal static void BeforeApply(Character c) { _before = c != null ? c.GetHealth() : 0f; }

        internal static void AfterApply(Character c, HitData hit)
        {
            if (c == null || hit == null) return;
            ZDOID from = hit.m_attacker;
            if (from == ZDOID.None) return;
            float dealt = Mathf.Max(0f, _before - c.GetHealth());
            if (_taken.Count > 64) _taken.Clear();
            Taken t;
            if (_taken.TryGetValue(c, out t) && t.From == from && Time.time - t.At < 0.05f) dealt += t.Amount;   // 同じコマに続いた分は足す
            _taken[c] = new Taken { From = from, Amount = dealt, At = Time.time };
            if (c == FireShamanProbe.Watch)
                Plugin.Log.LogInfo(Tag + $"[検証] {c.m_name} が受けた: {Mathf.Max(0f, _before - c.GetHealth()):0.#}（種類 {hit.m_hitType}・火 {hit.m_damage.m_fire:0.#}・ダメージ {hit.m_damage.m_damage:0.#}・残り {c.GetHealth():0.#}/{c.GetMaxHealth():0.#}）");
        }

        internal static void RegisterRpc(Character c)
        {
            ZNetView nv = c != null ? c.GetComponent<ZNetView>() : null;
            if (nv == null || !nv.IsValid()) return;
            nv.Register<float, ZDOID, Vector3>(RpcPct, (sender, pct, from, at) => OnDirect(c, pct, from, at));
        }

        private static void OnDirect(Character c, float pct, ZDOID from, Vector3 at)
        {
            if (c == null || c.IsDead()) return;
            ZNetView nv = c.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            // 避けた・受け流した（体力が減っていない・無敵）は、直撃とみなさない
            if (c is Player pl && (pl.IsDodgeInvincible() || pl.InGodMode())) { FirstN.Log("fs_pct_skip", 10, Tag + "火の玉の直撃: 避けた・無敵なので割合は足さない"); return; }
            float dealt = 0f;
            if (_taken.TryGetValue(c, out Taken t) && t.From == from && Time.time - t.At < 1.5f) dealt = t.Amount;
            else { FirstN.Log("fs_pct_none", 10, Tag + $"火の玉の直撃: {c.m_name} の受けたダメージが見つからない（防いだか、届く前に知らせが来た）ので割合は足さない"); return; }
            float max = c.GetMaxHealth();
            float floor = max * pct;
            float extra = floor - dealt;
            _taken.Remove(c);
            if (extra <= 0.01f)
            {
                FirstN.Log("fs_pct", 30, Tag + $"火の玉の直撃: {c.m_name} 受けた {dealt:0.#}（最大体力 {max:0.#} の {dealt / max * 100f:0.#}%）≧ 下限 {pct * 100f:0.#}% なので足さない");
                return;
            }
            var hit = new HitData();
            hit.m_damage.m_damage = extra;
            hit.m_point = at;
            hit.m_attacker = from;
            hit.m_hitType = HitData.HitType.EnemyHit;
            c.ApplyDamage(hit, true, false);
            FirstN.Log("fs_pct", 30, Tag + $"火の玉の直撃: {c.m_name} 受けた {dealt:0.#} → 下限 {pct * 100f:0.#}%（{floor:0.#}）まで {extra:0.#} を足した（最大体力 {max:0.#}・残り {c.GetHealth():0.#}）");
        }

        // ---------------------------------------------------------------- ② 煙幕を軽く（起動時に作った煙の prefab に掛ける）

        /// <summary>光を外し、粒を減らして大きくし、当たり・影・光の段を切る。数を返す。</summary>
        internal static string Lighten(GameObject g, bool legacy)
        {
            int lights = 0, ps = 0, total = 0, mods = 0;
            if (!legacy && FireShamanFixConfig.SmokeNoLights.Value)
                foreach (Light l in g.GetComponentsInChildren<Light>(true)) { UnityEngine.Object.DestroyImmediate(l); lights++; }
            if (!legacy && FireShamanFixConfig.SmokeNoLights.Value)
                foreach (LightFlicker f in g.GetComponentsInChildren<LightFlicker>(true)) UnityEngine.Object.DestroyImmediate(f);
            float size = legacy ? 1f : FireShamanFixConfig.SmokeSize.Value;
            List<string> squares = legacy ? new List<string>() : FireShamanLook.DropSquares(g);
            foreach (ParticleSystem p in g.GetComponentsInChildren<ParticleSystem>(true))
            {
                if (!legacy)
                {
                    var m = p.main;
                    m.startSizeMultiplier *= size;
                    var col = p.collision; if (col.enabled) { col.enabled = false; mods++; }
                    var lm = p.lights; if (lm.enabled) { lm.enabled = false; mods++; }
                    var sub = p.subEmitters; if (sub.enabled) { sub.enabled = false; mods++; }
                    var tr = p.trails; if (tr.enabled) { tr.enabled = false; mods++; }
                    var nz = p.noise; if (nz.enabled) { nz.enabled = false; mods++; }
                    ParticleSystemRenderer r = p.GetComponent<ParticleSystemRenderer>();
                    if (r != null) { r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false; }
                }
                total += p.main.maxParticles;
                ps++;
            }
            return $"光を外した {lights}・粒の系統 {ps}・粒の上限の合計 {total}・切った段 {mods}・1粒の大きさ x{size:0.#}・止めた四角い粒 {squares.Count}{(squares.Count > 0 ? "（" + string.Join("・", squares.ToArray()) + "）" : "")}";
        }

        internal static int LiveLights(GameObject g) { int n = 0; foreach (Light l in g.GetComponentsInChildren<Light>()) if (l.enabled) n++; return n; }
    }

    // ---------------------------------------------------------------- 差し込み

    [HarmonyPatch(typeof(Projectile), nameof(Projectile.OnHit))]
    public static class Projectile_OnHit_FireShamanPct
    {
        private static void Prefix(Projectile __instance, Collider collider, out Character __state)
        {
            __state = null;
            try { if (FireShamanConfig.On()) __state = FireShamanFix.DirectTarget(__instance, collider); }
            catch (Exception e) { FirstN.Log("fs_pct_err", 3, FireShaman.Tag + "火の玉の直撃（前）で例外: " + e.Message); }
        }

        private static void Postfix(Projectile __instance, Character __state)
        {
            if (__state == null) return;
            try { FireShamanFix.SendDirect(__instance, __state); }
            catch (Exception e) { FirstN.Log("fs_pct_err2", 3, FireShaman.Tag + "火の玉の直撃（後）で例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.ApplyDamage))]
    public static class Character_ApplyDamage_FireShamanPct
    {
        private static void Prefix(Character __instance) { FireShamanFix.BeforeApply(__instance); }

        private static void Postfix(Character __instance, HitData hit)
        {
            try { FireShamanFix.AfterApply(__instance, hit); }
            catch (Exception e) { FirstN.Log("fs_pct_err3", 3, FireShaman.Tag + "受けたダメージを覚える所で例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Character), "Awake")]
    public static class Character_Awake_FireShamanPct
    {
        private static void Postfix(Character __instance)
        {
            try { FireShamanFix.RegisterRpc(__instance); FireShamanBreathTick.Register(__instance); }
            catch (Exception e) { FirstN.Log("fs_pct_err4", 3, FireShaman.Tag + "直撃の知らせの登録で例外: " + e.Message); }
        }
    }

    /// <summary>
    /// 検証用のコンソール命令 everheim_fsprobe（E2E の台本 tools/e2e/summon_fix.txt から）。
    ///   smoke old|new [秒]  前の作り（粒の量 6 倍・上限 600・光あり）か今の作りの煙を、全周の技と同じ並べ方（7塊）で自分の周りに出し、
    ///                       出す前 2 秒と出している間のコマの時間（ms）・生きている粒の数・点いている光の数をログへ。
    ///   fireball [的の prefab]  近くの火のシャーマンから、近くの的（飼いならしにする）へ火の玉を1発撃ち、受けたダメージを1回ずつログへ。
    /// </summary>
    internal sealed class FireShamanProbe : MonoBehaviour
    {
        internal static Character Watch;
        private static FireShamanProbe _host;
        private static readonly Dictionary<bool, GameObject> _smokes = new Dictionary<bool, GameObject>();
        private static bool _cmd;

        internal static void Install()
        {
            if (_cmd) return;
            _cmd = true;
            new Terminal.ConsoleCommand("everheim_fsprobe", "[smoke old|new [秒] | fireball [的]] 火のシャーマンの直し（煙幕の重さ・火の玉の直撃の割合）を測ってログへ", args =>
            {
                if (_host == null) { var go = new GameObject("Everheim_FsProbe"); DontDestroyOnLoad(go); _host = go.AddComponent<FireShamanProbe>(); }
                string sub = args.Length > 1 ? args[1] : "";
                if (sub == "smoke")
                {
                    bool legacy = args.Length > 2 && args[2] == "old";
                    float sec = args.Length > 3 && float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : 8f;
                    _host.StartCoroutine(_host.Smoke(legacy, sec));
                }
                else if (sub == "fireball") _host.StartCoroutine(_host.Fireball(args.Length > 2 ? args[2] : "Troll"));
                else if (sub == "impact") FireShamanLook.LogImpact();
                else if (sub == "arena") Arena(args.Length > 2 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float ar) ? ar : 30f);
                else if (sub == "fight") _host.StartCoroutine(_host.Fight(args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 0,
                                                                            args.Length > 3 && float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float fs) ? fs : 20f));
                else if (sub == "lights") _host.StartCoroutine(_host.Lights(args.Length > 2 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float ls) ? ls : 15f));
                else args.Context.AddString("everheim_fsprobe smoke old|new [秒] / fireball [的] / impact / lights [秒] / arena [半径]");
            });
        }

        private System.Collections.IEnumerator Smoke(bool legacy, float sec)
        {
            string label = legacy ? "前の作り" : "今の作り";
            Player p = Player.m_localPlayer;
            if (p == null || ZNetScene.instance == null) yield break;
            if (!_smokes.TryGetValue(legacy, out GameObject pf) || pf == null)
            {
                var notes = new List<string>();
                pf = FireShamanTactics.MakeSmoke(ZNetScene.instance, notes, "Everheim_FsProbeSmoke_" + (legacy ? "old" : "new"), legacy);
                if (pf == null) { Plugin.Log.LogWarning(FireShaman.Tag + "[検証] 煙を作れない"); yield break; }
                ZNetView nv = pf.GetComponent<ZNetView>();
                if (nv != null) DestroyImmediate(nv);   // 検証の写しは世界に記録しない
                Plugin.Log.LogInfo(FireShaman.Tag + $"[検証] 煙（{label}）: " + string.Join(" ", notes.ToArray()));
                _smokes[legacy] = pf;
            }
            float t0 = Time.realtimeSinceStartup; int frames0 = 0;
            while (Time.realtimeSinceStartup - t0 < 2f) { frames0++; yield return null; }
            float base0 = (Time.realtimeSinceStartup - t0) * 1000f / Mathf.Max(1, frames0);
            int puffs = Mathf.Max(1, FireShamanMoreConfig.SmokePuffs.Value);
            float r = FireShamanMoreConfig.SmokeRadius.Value;
            Vector3 c0 = p.transform.position;
            var made = new List<GameObject>();
            for (int i = 0; i < puffs; i++)
            {
                Vector3 pos = c0;
                if (i > 0) { float ang = 360f * (i - 1) / (puffs - 1) * Mathf.Deg2Rad; pos += new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * (r * 0.55f); }
                GameObject g = Instantiate(pf, pos, Quaternion.identity);
                g.SetActive(true);
                made.Add(g);
            }
            float t1 = Time.realtimeSinceStartup; int frames1 = 0, maxLive = 0, lights = 0, squares = 0; float worst = 0f, last = t1;
            while (Time.realtimeSinceStartup - t1 < sec)
            {
                yield return null;
                frames1++;
                float now = Time.realtimeSinceStartup;
                worst = Mathf.Max(worst, (now - last) * 1000f);
                last = now;
                int live = 0, li = 0, sq = 0;
                foreach (GameObject g in made) if (g != null) { foreach (ParticleSystem ps in g.GetComponentsInChildren<ParticleSystem>()) live += ps.particleCount; li += FireShamanFix.LiveLights(g); sq += FireShamanLook.LiveSquares(g); }
                maxLive = Mathf.Max(maxLive, live); lights = Mathf.Max(lights, li); squares = Mathf.Max(squares, sq);
            }
            float during = (Time.realtimeSinceStartup - t1) * 1000f / Mathf.Max(1, frames1);
            foreach (GameObject g in made) if (g != null) Destroy(g);
            Plugin.Log.LogInfo(FireShaman.Tag + $"[検証] 煙幕の重さ（{label}）: 塊 {puffs}・生きている粒 最大 {maxLive}・点いている光 {lights}・四角い粒 {squares}・1コマ 出す前 {base0:0.0}ms → 出している間 {during:0.0}ms（最悪 {worst:0.0}ms）");
        }

        /// <summary>
        /// 星 stars の火のシャーマンを 8m 先に置いて sec 秒戦わせ、1秒ごとのコマの時間と、周りの物の数（粒・光・弾・Aoe・生き物）をログへ（2026-11-26・星5で全員が重い件）。
        /// </summary>
        private System.Collections.IEnumerator Fight(int stars, float sec)
        {
            Player p = Player.m_localPlayer;
            GameObject pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(FireShamanConfig.Creature.Value) : null;
            if (p == null || pf == null) { Plugin.Log.LogWarning(FireShaman.Tag + "[検証] 戦わせられない（プレイヤーか prefab が無い）"); yield break; }
            Vector3 fwd = p.transform.forward; fwd.y = 0f; if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward; fwd.Normalize();
            float t0 = Time.realtimeSinceStartup; int f0 = 0;
            while (Time.realtimeSinceStartup - t0 < 2f) { f0++; yield return null; }
            float base0 = (Time.realtimeSinceStartup - t0) * 1000f / Mathf.Max(1, f0);
            GameObject go = Instantiate(pf, p.transform.position + fwd * 8f + Vector3.up * 0.5f, Quaternion.LookRotation(-fwd));
            Character ch = go.GetComponent<Character>();
            if (ch != null) ch.SetLevel(stars + 1);
            yield return null;
            var shPs = go.GetComponentsInChildren<ParticleSystem>(true);
            Plugin.Log.LogInfo(FireShaman.Tag + $"[検証] 戦い 星{stars}: 置いた（レベル {(ch != null ? ch.GetLevel() : -1)}・大きさ {go.transform.localScale.x:0.00}・体の粒の系統 {shPs.Length}・体の光 {go.GetComponentsInChildren<Light>(true).Length}・描く物 {go.GetComponentsInChildren<Renderer>(true).Length}）・置く前の1コマ {base0:0.0}ms");
            float tEnd = Time.realtimeSinceStartup + sec;
            int gc0 = System.GC.CollectionCount(0);
            float allSum = 0f; int allN = 0; float allWorst = 0f;
            while (Time.realtimeSinceStartup < tEnd && go != null)
            {
                float s0 = Time.realtimeSinceStartup, last = s0, worst = 0f; int n = 0;
                while (Time.realtimeSinceStartup - s0 < 1f) { yield return null; n++; float now = Time.realtimeSinceStartup; worst = Mathf.Max(worst, (now - last) * 1000f); last = now; }
                float avg = (Time.realtimeSinceStartup - s0) * 1000f / Mathf.Max(1, n);
                allSum += avg; allN++; allWorst = Mathf.Max(allWorst, worst);
                int live = 0, sys = 0; foreach (ParticleSystem ps in FindObjectsOfType<ParticleSystem>()) { if (ps.isPlaying || ps.particleCount > 0) { sys++; live += ps.particleCount; } }
                int lights = 0; foreach (Light l in FindObjectsOfType<Light>()) if (l.enabled && l.gameObject.activeInHierarchy) lights++;
                int proj = FindObjectsOfType<Projectile>().Length, aoe = FindObjectsOfType<Aoe>().Length, chars = Character.GetAllCharacters().Count;
                int bodyLive = 0; if (go != null) foreach (ParticleSystem ps in go.GetComponentsInChildren<ParticleSystem>()) bodyLive += ps.particleCount;
                Plugin.Log.LogInfo(FireShaman.Tag + $"[検証] 戦い 星{stars} {allN}秒目: 1コマ {avg:0.0}ms（最悪 {worst:0.0}ms）・粒 {live}（系統 {sys}・体 {bodyLive}）・光 {lights}・弾 {proj}・Aoe {aoe}・生き物 {chars}・GC {System.GC.CollectionCount(0) - gc0}・体力 {(ch != null ? ch.GetHealth() : 0f):0}");
            }
            Plugin.Log.LogInfo(FireShaman.Tag + $"[検証] 戦いの重さ 星{stars}: 置く前 {base0:0.0}ms → 平均 {(allN > 0 ? allSum / allN : 0f):0.0}ms（最悪 {allWorst:0.0}ms）・GC {System.GC.CollectionCount(0) - gc0} 回");
            if (go != null) { ZNetView nv = go.GetComponent<ZNetView>(); if (nv != null && nv.IsValid()) { nv.ClaimOwnership(); ZNetScene.instance.Destroy(go); } else Destroy(go); }
        }

        /// <summary>sec 秒のあいだ、自分の 25m 以内で点いた光（Light）を、出どころの物の名前・色ごとに1回ずつログへ。</summary>
        private System.Collections.IEnumerator Lights(float sec)
        {
            var seen = new HashSet<string>();
            // 始める前から点いている光（落ちている品・松明など）と、地面に落ちている品の光は数えない。シャーマンの技で新しく点いた光だけを見る
            //（2026-11-24 の E2E で、バニラの落とし物 AncientSeed の黄緑の明かりを「緑」と数えて落ちた）
            var before = new HashSet<Light>();
            foreach (Light l in FindObjectsOfType<Light>()) if (l != null) before.Add(l);
            int skipped = 0;
            float t0 = Time.time;
            while (Time.time - t0 < sec)
            {
                Player p = Player.m_localPlayer;
                if (p != null)
                    foreach (Light l in FindObjectsOfType<Light>())
                    {
                        if (l == null || !l.enabled || l.type == LightType.Directional) continue;
                        if (Vector3.Distance(l.transform.position, p.transform.position) > 25f) continue;
                        Transform root = l.transform.root;
                        if (before.Contains(l) || root.GetComponent<ItemDrop>() != null) { if (seen.Add("skip/" + l.GetInstanceID())) skipped++; continue; }
                        Color c = l.color;
                        bool green = c.g > c.r * 1.2f && c.g > c.b;
                        string key = root.name + "/" + l.name + "/" + c.ToString("0.00");
                        if (!seen.Add(key)) continue;
                        Plugin.Log.LogInfo(FireShaman.Tag + $"[検証] 光: {root.name} の {l.name}・色 {c.ToString("0.00")}{(green ? "（緑）" : "")}・強さ {l.intensity:0.##}・届き {l.range:0.#}m・{Time.time - t0:0.0}秒");
                    }
                yield return new WaitForSeconds(0.2f);
            }
            Plugin.Log.LogInfo(FireShaman.Tag + $"[検証] 光を見終えた（技で点いた光 {seen.Count - skipped} 種・前から点いていた光と落ちている品の光 {skipped} 個は数えない）");
        }

        /// <summary>周りの木・倒木・岩・壊せる物（切り株・茂み）を消して、開けた場所にする。
        /// 2026-11-24 のまとめての E2E は森の中で回り、シャーマンが木に挟まって技を1つも出さなかった（3回目の開けた場所では出ていた）。</summary>
        private static void Arena(float radius)
        {
            Player p = Player.m_localPlayer;
            if (p == null || ZNetScene.instance == null) return;
            Vector3 c = p.transform.position;
            int n = 0;
            foreach (ZNetView nv in FindObjectsOfType<ZNetView>())
            {
                if (nv == null || !nv.IsValid()) continue;
                GameObject go = nv.gameObject;
                if (go.GetComponent<Character>() != null || go.GetComponent<Piece>() != null) continue;
                bool block = go.GetComponent<TreeBase>() != null || go.GetComponent<TreeLog>() != null
                    || go.GetComponent<MineRock>() != null || go.GetComponent<MineRock5>() != null || go.GetComponent<Destructible>() != null;
                if (!block || Vector3.Distance(go.transform.position, c) > radius) continue;
                if (!nv.IsOwner()) nv.ClaimOwnership();
                ZNetScene.instance.Destroy(go);
                n++;
            }
            Plugin.Log.LogInfo(FireShaman.Tag + $"[検証] 開けた場所にした: 半径 {radius:0}m の木・岩・壊せる物 {n} 個を消した（{c}）");
        }

        /// <summary>火のシャーマンの持ち物から、火の玉の弾を持つ品を探す。m_defaultItems に無い持たせ方（ランダムの武器）でも見つける。</summary>
        private static ItemDrop.ItemData FindFireball(Humanoid mage)
        {
            if (mage == null || mage.GetInventory() == null) return null;
            foreach (ItemDrop.ItemData it in mage.GetInventory().GetAllItems())
            {
                GameObject pj = it?.m_shared?.m_attack?.m_attackProjectile;
                if (pj == null) continue;
                string nm = FireShaman.NameOf(mage, it);
                if (nm == FireShaman.FireballName || pj.name.StartsWith(FireShamanTactics.BigFireballName, StringComparison.Ordinal)
                    || pj.name.IndexOf("fireball", StringComparison.OrdinalIgnoreCase) >= 0) return it;
            }
            return null;
        }

        private System.Collections.IEnumerator Fireball(string targetName)
        {
            Player p = Player.m_localPlayer;
            if (p == null) yield break;
            Humanoid mage = null; Character tgt = null;
            foreach (Character c in Character.GetAllCharacters())
            {
                if (c == null || c.IsDead()) continue;
                if (mage == null && FireShaman.IsMage(c)) mage = c as Humanoid;
                else if (tgt == null && Utils.GetPrefabName(c.gameObject) == targetName) tgt = c;
            }
            if (mage == null || tgt == null) { Plugin.Log.LogWarning(FireShaman.Tag + $"[検証] 火のシャーマン（{mage != null}）か的 {targetName}（{tgt != null}）が見つからない"); yield break; }
            // 技の最中（ブレス・全周の技）は持ち替えられないので、終わるまで最大 8 秒試し直す（2026-11-24 の E2E で1発も撃てずに落ちた）
            ItemDrop.ItemData w = null;
            float tw = Time.time;
            while (Time.time - tw < 8f)
            {
                if (mage == null || mage.IsDead()) break;
                if (!mage.InAttack()) w = FireShaman.EquipByName(mage, FireShaman.FireballName);
                if (w != null && w.m_shared.m_attack != null && w.m_shared.m_attack.m_attackProjectile != null) break;
                yield return new WaitForSeconds(0.25f);
            }
            GameObject proj = w != null && w.m_shared.m_attack != null ? w.m_shared.m_attack.m_attackProjectile : null;
            if (proj == null && mage != null)
            {
                // 2回続けて「弾が見つからない」で落ちた（持たせ方が m_defaultItems でなく、名前で探せなかった）。持ち物の中から弾を持つ品を探す
                w = FindFireball(mage);
                proj = w != null ? w.m_shared.m_attack.m_attackProjectile : null;
            }
            if (proj == null)
            {
                var have = new List<string>();
                if (mage != null && mage.GetInventory() != null)
                    foreach (ItemDrop.ItemData it in mage.GetInventory().GetAllItems())
                        have.Add($"{FireShaman.NameOf(mage, it)}|{it?.m_shared?.m_name}|弾 {it?.m_shared?.m_attack?.m_attackProjectile?.name ?? "なし"}");
                Plugin.Log.LogWarning(FireShaman.Tag + $"[検証] 火の玉の弾が見つからない（シャーマン {(mage != null && !mage.IsDead())}・持ち物 {have.Count}: {string.Join(" / ", have)}）");
                yield break;
            }
            tgt.SetTamed(true);
            yield return new WaitForSeconds(0.5f);
            Watch = tgt;
            float hp0 = tgt.GetHealth();
            Vector3 from = mage.GetCenterPoint() + mage.transform.forward * 1.2f + Vector3.up * 0.5f;
            Vector3 dir = (tgt.GetCenterPoint() - from).normalized;
            GameObject go = Instantiate(proj, from, Quaternion.LookRotation(dir));
            Projectile pr = go.GetComponent<Projectile>();
            var hit = new HitData();
            hit.m_damage = w.GetDamage();
            hit.m_pushForce = w.m_shared.m_attackForce;
            hit.m_skill = w.m_shared.m_skillType;
            hit.SetAttacker(mage);
            float speed = Mathf.Max(10f, w.m_shared.m_attack.m_projectileVel);
            pr.Setup(mage, dir * speed, 10f, hit, w, null);
            Plugin.Log.LogInfo(FireShaman.Tag + $"[検証] 火の玉を撃った: {mage.m_name} → {tgt.m_name}（{Vector3.Distance(from, tgt.GetCenterPoint()):0.0}m・弾 {proj.name}・火 {hit.m_damage.m_fire:0.#}・体力 {hp0:0.#}/{tgt.GetMaxHealth():0.#}）");
            yield return new WaitForSeconds(1.5f);
            float hp1 = tgt.GetHealth();
            Plugin.Log.LogInfo(FireShaman.Tag + $"[検証] 火の玉の直撃の後: 体力 {hp0:0.#} → {hp1:0.#}（-{hp0 - hp1:0.#}・最大体力の {(hp0 - hp1) / tgt.GetMaxHealth() * 100f:0.#}%）");
            yield return new WaitForSeconds(6f);
            float hp2 = tgt.GetHealth();
            tgt.SetTamed(false);   // 的を戻す（clearenemies で消え、次の検証でシャーマンが的と戦い続けないように）
            Plugin.Log.LogInfo(FireShaman.Tag + $"[検証] その後 6 秒（燃える継続ダメージ）: 体力 {hp1:0.#} → {hp2:0.#}（-{hp1 - hp2:0.#}・最大体力の {(hp1 - hp2) / tgt.GetMaxHealth() * 100f:0.#}%）");
            Watch = null;
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_FireShamanProbe
    {
        private static void Postfix() { try { FireShamanProbe.Install(); } catch (Exception e) { FirstN.Log("fs_probe_err", 3, FireShaman.Tag + "検証の命令の登録で例外: " + e.Message); } }
    }
}
