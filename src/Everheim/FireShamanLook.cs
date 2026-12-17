using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 火のシャーマン その5（2026-11-23・見た目の直し）。作者の言葉:
    ///   「火のドワーフシャーマンの煙幕、なんかデカい正方形が散っているのですが、これは消せる？それと、ファイアーボールの着弾地点が放つみどりの光を消すのは？
    ///    それと、火のブレス終わり際に余韻を残したい。」
    ///
    /// ① 煙幕の正方形: 元の smokebomb_explosion の子 bits が pixel_lit_opaque（不透明の四角いドットの素材）で描かれ、
    ///    それを煙ごと x10 に広げ、さらに1粒を x2.2 にしていた（prefab_read.py で読んだ）。その素材の粒の系統を止める。
    /// ② 着弾の緑: 火の玉の弾（Wizardry の GreydwarfMage_projectile_fireball_TW）が当たると出す燃える床
    ///    GreydwarfMage_fireburn_AOE_TW の粒 splash spawner の色が黄緑〜緑（0.85,0.58,0 〜 0.28,0.52,0）で、子の炎もその上に出る。
    ///    光（Point light）は橙と赤で、粒が光を出す段はどれも切れていた。→ 緑の色を持つ着弾の演出・床は、写して炎の色に塗り直す。
    ///    燃える床（全周の技の後）と火の痕跡も同じ元から写していて、元が火の Aoe なので塗っていなかった。緑があれば塗る。
    /// ③ ブレスの余韻: 前は吐き終わった瞬間に見た目（モデルの息）を消していた。今は粒を出すのをやめ、残った粒を BreathLinger 秒で
    ///    ゆっくり（速さ半分で）消し、光も同じ秒で落としてから消す。当たり判定は吐き終わりで止めたまま（余韻には載せない）。
    ///    友人の画面でも同じに見えるよう、見た目の世界の記録（ZDO）に「止めた・余韻の秒」を置き、各自の画面で始める。
    /// </summary>
    internal static class FireShamanLookConfig
    {
        public const string Section = FireShamanConfig.Section;
        public static ConfigEntry<string> SmokeDropMaterials;
        public static ConfigEntry<bool> ImpactNoGreen;
        public static ConfigEntry<float> BreathLinger;
        public static ConfigEntry<bool> BreathSmallHits;

        public static void Bind(ConfigFile c)
        {
            SmokeDropMaterials = c.Bind(Section, "SmokeDropMaterials", "pixel", "煙幕で止める粒の素材の名前（一部・カンマ区切り）。pixel＝不透明の四角いドット（大きく広げると「デカい正方形」になる・2026-11-23 作者）。空で止めない。起動時に作る。");
            ImpactNoGreen = c.Bind(Section, "ImpactNoGreen", true, "火の玉の着弾の演出・燃える床に緑の色があれば、写して炎の色に塗り直す（2026-11-23 作者「着弾地点が放つみどりの光を消す」）。起動時に作る。");
            BreathSmallHits = c.Bind(Section, "BreathSmallHits", true, "ブレスの火を 0.1 秒ごとの小さな当たりとして、その場で体力から引く（2026-11-24 作者「1秒に1回ではなく、1秒で10回小さなダメージを食らうのが理想です」）。バニラは受けた火を「燃える」状態に回し、1 秒に1回まとめて減らす（Character.RPC_Damage → AddFireDamage → SE_Burning.m_damageInterval 1 秒）。耐性と鎧は掛け、よろめき・押し・当たりの音と光は出さない。false で前の形（燃える状態に回す）。");
            BreathLinger = c.Bind(Section, "BreathLinger", 0.8f, new ConfigDescription("ブレスを吐き終わった後、炎の粒と光がゆっくり消えていく秒数（2026-11-23 作者「火のブレス終わり際に余韻を残したい」）。当たり判定は載せない。0 で前と同じく即座に消す。", new AcceptableValueRange<float>(0f, 3f)));
        }
    }

    internal static class FireShamanLook
    {
        private const string Tag = FireShaman.Tag;

        // ---------------------------------------------------------------- ① 煙幕の四角い粒

        internal static bool IsSquare(ParticleSystem p)
        {
            ParticleSystemRenderer r = p != null ? p.GetComponent<ParticleSystemRenderer>() : null;
            if (r == null || r.sharedMaterial == null) return false;
            string mat = r.sharedMaterial.name.ToLowerInvariant();
            foreach (string raw in (FireShamanLookConfig.SmokeDropMaterials.Value ?? "").Split(','))
            {
                string k = raw.Trim().ToLowerInvariant();
                if (k.Length > 0 && mat.Contains(k)) return true;
            }
            return false;
        }

        /// <summary>四角い粒の系統を止める（出さない・描かない）。止めた系統の名前を返す。</summary>
        internal static List<string> DropSquares(GameObject g)
        {
            var names = new List<string>();
            foreach (ParticleSystem p in g.GetComponentsInChildren<ParticleSystem>(true))
            {
                if (!IsSquare(p)) continue;
                var em = p.emission; em.enabled = false;
                var m = p.main; m.maxParticles = 0;
                ParticleSystemRenderer r = p.GetComponent<ParticleSystemRenderer>();
                if (r != null) r.enabled = false;
                names.Add(p.name + "/" + (r != null && r.sharedMaterial != null ? r.sharedMaterial.name : "-"));
            }
            return names;
        }

        /// <summary>描かれる四角い粒の、いま生きている数（検証用）。</summary>
        internal static int LiveSquares(GameObject g)
        {
            int n = 0;
            foreach (ParticleSystem p in g.GetComponentsInChildren<ParticleSystem>())
            {
                if (!IsSquare(p)) continue;
                ParticleSystemRenderer r = p.GetComponent<ParticleSystemRenderer>();
                if (r != null && r.enabled) n += p.particleCount;
            }
            return n;
        }

        // ---------------------------------------------------------------- ② 着弾の緑

        internal static bool IsGreen(Color c) => c.g > 0.2f && c.g > c.r * 1.15f && c.g > c.b * 1.15f;

        private static bool GradGreen(Gradient g)
        {
            if (g == null) return false;
            foreach (GradientColorKey k in g.colorKeys) if (IsGreen(k.color)) return true;
            return false;
        }

        private static bool MinMaxGreen(ParticleSystem.MinMaxGradient m)
        {
            switch (m.mode)
            {
                case ParticleSystemGradientMode.Color: return IsGreen(m.color);
                case ParticleSystemGradientMode.TwoColors: return IsGreen(m.colorMin) || IsGreen(m.colorMax);
                case ParticleSystemGradientMode.Gradient: return GradGreen(m.gradient);
                case ParticleSystemGradientMode.TwoGradients: return GradGreen(m.gradientMin) || GradGreen(m.gradientMax);
                default: return GradGreen(m.gradient);
            }
        }

        /// <summary>粒の色・色の移り変わり・素材の色・光のどれかが緑なら、その場所の名前を返す（無ければ空）。</summary>
        internal static List<string> GreenParts(GameObject g)
        {
            var found = new List<string>();
            if (g == null) return found;
            foreach (ParticleSystem p in g.GetComponentsInChildren<ParticleSystem>(true))
            {
                if (MinMaxGreen(p.main.startColor)) found.Add(p.name + "の粒の色");
                if (p.colorOverLifetime.enabled && MinMaxGreen(p.colorOverLifetime.color)) found.Add(p.name + "の色の移り変わり");
                ParticleSystemRenderer r = p.GetComponent<ParticleSystemRenderer>();
                Material mat = r != null ? r.sharedMaterial : null;
                if (mat != null)
                    foreach (string prop in new[] { "_Color", "_TintColor", "_EmissionColor", "_BaseColor" })
                        if (mat.HasProperty(prop) && IsGreen(mat.GetColor(prop))) { found.Add(p.name + "の素材 " + mat.name + prop); break; }
            }
            foreach (Light l in g.GetComponentsInChildren<Light>(true)) if (IsGreen(l.color)) found.Add(l.name + "の光");
            return found;
        }

        internal static bool HasGreen(GameObject g) => GreenParts(g).Count > 0;

        /// <summary>緑のある演出を写して炎の色に塗り、写しを返す（緑が無ければ元のまま）。</summary>
        private static GameObject NoGreen(ZNetScene scene, GameObject src, List<string> notes)
        {
            if (src == null) return null;
            List<string> parts = GreenParts(src);
            if (parts.Count == 0) return src;
            string nn = "Everheim_FsFire_" + src.name;
            GameObject fx = scene.GetPrefab(nn);
            if (fx == null)
            {
                fx = BossFights.Clone(src, nn);
                FireShaman.PaintFire(fx, 0f);
                FireShaman.Register(scene, fx);
            }
            notes.Add($"{src.name}（緑: {string.Join("・", parts.ToArray())}）→ {nn}（残りの緑 {GreenParts(fx).Count}）");
            return fx;
        }

        private static EffectList NoGreen(ZNetScene scene, EffectList src, List<string> notes)
        {
            if (src == null || src.m_effectPrefabs == null || src.m_effectPrefabs.Length == 0) return src;
            var outList = new EffectList { m_effectPrefabs = new EffectList.EffectData[src.m_effectPrefabs.Length] };
            for (int i = 0; i < src.m_effectPrefabs.Length; i++)
            {
                EffectList.EffectData e = src.m_effectPrefabs[i];
                if (e == null || e.m_prefab == null) { outList.m_effectPrefabs[i] = e; continue; }
                var c = (EffectList.EffectData)HarmonyLib.AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(e, null);
                c.m_prefab = NoGreen(scene, e.m_prefab, notes);
                outList.m_effectPrefabs[i] = c;
            }
            return outList;
        }

        /// <summary>火の玉の弾の着弾の演出と、当たって出す物（燃える床）から緑を消す。</summary>
        internal static void FixImpact(ZNetScene scene, GameObject projectile, List<string> notes)
        {
            if (!FireShamanLookConfig.ImpactNoGreen.Value || scene == null || projectile == null) return;
            Projectile pr = projectile.GetComponent<Projectile>();
            if (pr == null) return;
            var n = new List<string>();
            pr.m_hitEffects = NoGreen(scene, pr.m_hitEffects, n);
            pr.m_hitWaterEffects = NoGreen(scene, pr.m_hitWaterEffects, n);
            pr.m_spawnOnHitEffects = NoGreen(scene, pr.m_spawnOnHitEffects, n);
            if (pr.m_spawnOnHit != null) pr.m_spawnOnHit = NoGreen(scene, pr.m_spawnOnHit, n);
            notes.Add("着弾の緑: " + (n.Count > 0 ? string.Join(" / ", n.ToArray()) : "緑なし"));
        }

        /// <summary>検証: 弾の着弾の演出と当たって出す物に残った緑を数えてログへ。</summary>
        internal static void LogImpact()
        {
            GameObject pj = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(FireShamanTactics.BigFireballName) : null;
            Projectile pr = pj != null ? pj.GetComponent<Projectile>() : null;
            if (pr == null) { Plugin.Log.LogWarning(Tag + "[検証] 着弾の色: 火の玉の弾が見つからない"); return; }
            var all = new List<GameObject>();
            foreach (EffectList el in new[] { pr.m_hitEffects, pr.m_hitWaterEffects, pr.m_spawnOnHitEffects })
                if (el != null && el.m_effectPrefabs != null)
                    foreach (EffectList.EffectData e in el.m_effectPrefabs) if (e != null && e.m_prefab != null) all.Add(e.m_prefab);
            if (pr.m_spawnOnHit != null) all.Add(pr.m_spawnOnHit);
            int green = 0;
            var names = new List<string>();
            foreach (GameObject g in all)
            {
                List<string> parts = GreenParts(g);
                green += parts.Count;
                names.Add(g.name + (parts.Count > 0 ? "（緑の所: " + string.Join("・", parts.ToArray()) + "）" : ""));
            }
            Plugin.Log.LogInfo(Tag + $"[検証] 着弾の色: {string.Join(" / ", names.ToArray())}・着弾の緑 {green}");
        }
    }

    /// <summary>
    /// ブレスの小さな当たり（2026-11-24）。シャーマンの持ち主が 0.1 秒ごとに「火 n」を相手の持ち主の端末へ送り、
    /// 受けた端末で耐性と鎧だけ掛けて ApplyDamage で直接引く（RPC_Damage を通さないので、燃える状態・よろめき・押し・当たりの演出が出ない）。
    /// 1 秒ごとに回数・1回の大きさ・合計をログへ（検証）。
    /// </summary>
    internal static class FireShamanBreathTick
    {
        internal const string Rpc = "Everheim_FsBreathTick";
        private sealed class Win { public float T0; public int N; public float Sum; public float Max; }
        private static readonly Dictionary<Character, Win> _win = new Dictionary<Character, Win>();

        /// <summary>シャーマンの持ち主から: 小さな当たりを送る。前の形なら素の Damage。</summary>
        internal static void Send(Humanoid from, Character c, float fire, HitData oldHit)
        {
            ZNetView nv = c != null ? c.GetComponent<ZNetView>() : null;
            if (!FireShamanLookConfig.BreathSmallHits.Value || nv == null || !nv.IsValid()) { c.Damage(oldHit); return; }
            ZNetView fv = from != null ? from.GetComponent<ZNetView>() : null;
            ZDOID fid = fv != null && fv.IsValid() ? fv.GetZDO().m_uid : ZDOID.None;
            nv.InvokeRPC(Rpc, fire, fid);
        }

        internal static void Register(Character c)
        {
            ZNetView nv = c != null ? c.GetComponent<ZNetView>() : null;
            if (nv == null || !nv.IsValid()) return;
            nv.Register<float, ZDOID>(Rpc, (sender, fire, from) => OnTick(c, fire, from));
        }

        private static void OnTick(Character c, float fire, ZDOID from)
        {
            if (c == null || c.IsDead()) return;
            ZNetView nv = c.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            // 鎧は1秒分の合計に掛けてから、1回分に割り戻す（2026-11-25 作者「火炎放射、エフェクト的には当たっているのにダメージがありません」）。
            // バニラの鎧は ダメージ² ÷（鎧×4）（ダメージが鎧の2倍未満のとき）なので、0.1 秒ごとの「火 3」に1回ずつ掛けると、鎧30で1回 0.075（1秒 0.75）まで消えていた。
            float perSec = 1f / Mathf.Max(0.05f, FireShamanConfig.F("fsBrPul", FireShamanConfig.BreathPulse));
            var hit = new HitData();
            hit.m_damage.m_fire = fire * perSec;
            hit.m_point = c.GetCenterPoint();
            hit.m_attacker = from;
            hit.m_hitType = HitData.HitType.EnemyHit;
            hit.ApplyResistance(c.GetDamageModifiers(), out HitData.DamageModifier sig);
            if (c.IsPlayer()) hit.ApplyArmor(c.GetBodyArmor());
            hit.m_damage.Modify(1f / perSec);
            float before = c.GetHealth();
            c.ApplyDamage(hit, true, false, sig);   // 当たりの音・光は出さない（10 倍にならない）
            float dealt = Mathf.Max(0f, before - c.GetHealth());
            if (_win.Count > 32) _win.Clear();
            if (!_win.TryGetValue(c, out Win w) || Time.time - w.T0 > 1.5f) { w = new Win { T0 = Time.time }; _win[c] = w; }
            w.N++; w.Sum += dealt; w.Max = Mathf.Max(w.Max, dealt);
            if (Time.time - w.T0 >= 0.95f)
            {
                float avg = w.Sum / Mathf.Max(1, w.N);
                float ratio = w.Sum > 0f ? avg / w.Sum : 0f;
                bool nOk = w.N >= 8 && w.N <= 12, rOk = ratio >= 0.07f && ratio <= 0.14f;
                FirstN.Log("fs_breath_small", 20, FireShaman.Tag + $"{FireShaman.NameBreath}の小さな当たり: {c.m_name} が 1 秒で {w.N} 回・1回 {avg:0.##}（最大 {w.Max:0.##}）・合計 {w.Sum:0.#}（前の形なら 1 秒に1回 {w.Sum:0.#}＝1回はその {ratio:0.00}）・" +
                    $"{(nOk ? "回数 OK" : "回数 NG")}・{(rOk ? "1回の大きさ OK" : "1回の大きさ NG")}");
                _win.Remove(c);
            }
        }
    }

    /// <summary>
    /// ブレスの見た目（モデルの息）に付ける。持ち主が吐き終わりで世界の記録に余韻の秒を置くと、どの画面でも粒を出すのをやめ、
    /// 残った粒を余韻の秒で消えるように寿命を詰め（色の移り変わりは続きのまま）、速さを半分にし、光を落とす。持ち主は余韻の後に消す。
    /// </summary>
    internal sealed class EverheimBreathLinger : MonoBehaviour
    {
        internal const string Key = "everheim_brLinger";
        private static ParticleSystem.Particle[] _buf = new ParticleSystem.Particle[512];
        private ZNetView _nv;
        private bool _ending, _logged;
        private float _t0, _sec, _goneAt = -1f;
        private int _p0;
        private Light[] _lights;
        private float[] _li0;

        private void Awake() { _nv = GetComponent<ZNetView>(); }

        internal void Begin(float sec)
        {
            if (_ending) return;
            _ending = true;
            _t0 = Time.time;
            _sec = Mathf.Max(0.05f, sec);
            _p0 = 0;
            foreach (ParticleSystem p in GetComponentsInChildren<ParticleSystem>())
            {
                p.Stop(false, ParticleSystemStopBehavior.StopEmitting);
                int n = p.particleCount;
                if (n <= 0) continue;
                if (_buf.Length < n) _buf = new ParticleSystem.Particle[Mathf.Min(n, 20000)];
                n = p.GetParticles(_buf, Mathf.Min(n, _buf.Length));
                for (int i = 0; i < n; i++)
                {
                    float rem = _buf[i].remainingLifetime;
                    if (rem > _sec)
                    {
                        // 残りの寿命を余韻の秒に詰める。始めの寿命も同じ割合で詰めると、年の割合（色・透けの移り変わり）が跳ばない
                        _buf[i].startLifetime = _buf[i].startLifetime * (_sec / rem);
                        _buf[i].remainingLifetime = _sec;
                    }
                    _buf[i].velocity *= 0.5f;
                }
                p.SetParticles(_buf, n);
                _p0 += n;
            }
            _lights = GetComponentsInChildren<Light>();
            _li0 = new float[_lights.Length];
            for (int i = 0; i < _lights.Length; i++) _li0[i] = _lights[i] != null ? _lights[i].intensity : 0f;
        }

        private void Update()
        {
            if (!_ending)
            {
                if (_nv != null && _nv.IsValid())
                {
                    float s = _nv.GetZDO().GetFloat(Key, 0f);
                    if (s > 0f) Begin(s);
                }
                return;
            }
            float t = Time.time - _t0;
            float k = Mathf.Clamp01(1f - t / _sec);
            for (int i = 0; i < _lights.Length; i++) if (_lights[i] != null) _lights[i].intensity = _li0[i] * k;
            int live = 0;
            foreach (ParticleSystem p in GetComponentsInChildren<ParticleSystem>()) live += p.particleCount;
            if (_goneAt < 0f && live == 0) _goneAt = t;
            if (!_logged && (live == 0 || t >= _sec + 0.05f))
            {
                _logged = true;
                FirstN.Log("fs_breath_linger", 20, FireShaman.Tag + $"{FireShaman.NameBreath}の余韻: 吐き終わってから粒が消えるまで {(_goneAt >= 0f ? _goneAt : t):0.00}秒（余韻の設定 {_sec:0.##}秒・粒 {_p0} → {live}・光 {_lights.Length} を落とした）");
            }
            if (t >= _sec + 0.1f)
            {
                if (_nv != null && _nv.IsValid())
                {
                    if (_nv.IsOwner() && ZNetScene.instance != null) ZNetScene.instance.Destroy(gameObject);
                }
                else Destroy(gameObject);
            }
        }
    }
}
