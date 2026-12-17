using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 火のシャーマン その3（2026-11-21・作者が遊んだ後の直し）。作者の言葉:
    ///   「光が緑だし、煙幕量全然ないし、10m覆いつくすぐらいの煙幕じゃないし、火のブレスもプレイヤーを追従しないし、ファイアーボールはもっとデカくしたい。
    ///    火のブレスは、もっとエフェクト量を増やすか大きくしてほしい。今のバニラの黒い森シャーマンのブレスに加えて、モデルのエフェクトを借りるとか。全部色合わせてね。
    ///    索敵は、100m先でも!マークでファイアーボールで狙撃するようにしたい。プレイヤーとモブの距離に遠ければ遠いほど比例して弾のサイズを大きくしてほしい。
    ///    10m以上離れていたら、プレイヤーと弾までの距離が10mになるまで障害物に弾が当たらないようにして。」
    ///   「攻撃テンポを上げて。もっとポンポン打つようにしたい。それと、足の速さを今の2倍にして。火炎放射もプレイヤーの位置に合わせて上下左右動かせるようにして。
    ///    あと、一回も火焔をまく攻撃使ってなかったけど？多分処理がおかしくなってる。」
    ///
    /// ① ブレスの見た目: バニラのシャーマンの吐きの光（vfx_greydwarf_shaman_pray）は、素材の絵そのものが緑だったので色を掛けても緑が残った。
    ///    素材をフェーダーの炎の息（Fader_Flamebreath_AOE）の素材に差し替える。加えて、モデルの地上のブレス（vfx_dragon_coldbreath）を写して炎の色にし、
    ///    口元から相手へ向けて吐き続ける（ZNetView を持たせて、持ち主が動かした向きをほかの端末にも送る）。
    /// ② ブレスの当たりと向き: 吐いている間、狙いを相手の胴へ BreathTurn 度/秒で回す（上下左右）。当たりは 0.1 秒ごとに、口元から狙いの向きへ伸ばした
    ///    筒（半径 BreathWidth・長さはブレスの届く距離）の中の敵に火を入れる（前のバニラの横なぎは体の水平の向きにしか当たらなかった）。
    /// ③ 火の玉: 撃つときの相手までの距離に比例して弾を大きくする（見た目と当たりの半径・ZSyncTransform で大きさも送る）。
    ///    相手が FireballPassUntil より遠いときに撃った弾は、相手まで FireballPassUntil に近づくまで地形と建物をすり抜ける（体には当たる）。
    /// ④ 全周の技: 殴られたとき、全周の技が撃てるなら跳び退く代わりに全周の技を撃つ（跳び退きで間合いが開き、使い始め 3m に入らず一度も出なかった）。
    /// </summary>
    internal static class FireShamanThirdConfig
    {
        public const string Section = FireShamanConfig.Section;

        public static ConfigEntry<float> BreathTurn, BreathWidth, BreathStreamScale;
        public static ConfigEntry<bool> BreathStream, BreathFireMaterial, NovaOnHit;

        public static void Bind(ConfigFile c)
        {
            BreathTurn = c.Bind(Section, "BreathTurn", 90f, new ConfigDescription("ブレスの狙いが相手を追う速さ（度/秒・上下左右）。大きいほど逃げにくい（作者「火炎放射もプレイヤーの位置に合わせて上下左右動かせるように」）。", new AcceptableValueRange<float>(10f, 720f)));
            BreathWidth = c.Bind(Section, "BreathWidth", 2.5f, new ConfigDescription("ブレスの当たりの太さ（狙いの線からの半径 m）。", new AcceptableValueRange<float>(0.5f, 8f)));
            BreathStream = c.Bind(Section, "BreathStream", true, "ブレスに、モデルの地上のブレスの見た目（炎の色にしたもの）を足す（作者「モデルのエフェクトを借りるとか。全部色合わせてね」）。");
            BreathStreamScale = c.Bind(Section, "BreathStreamScale", 1f, new ConfigDescription("モデルのブレスの見た目の大きさの倍率（起動時に作る）。", new AcceptableValueRange<float>(0.2f, 4f)));
            BreathFireMaterial = c.Bind(Section, "BreathFireMaterial", true, "ブレスの粒の素材を、フェーダーの炎の息の素材に差し替える（バニラのシャーマンの吐きの絵が緑なので、色を掛けるだけでは緑が残る）。");
            NovaOnHit = c.Bind(Section, "NovaOnHit", true, "殴られたとき、全周の技が撃てるなら、跳び退く代わりに全周の技を撃つ。");
            ServerConfig.Register("fsBrT", () => ServerConfig.Num(BreathTurn.Value));
            ServerConfig.Register("fsBrW", () => ServerConfig.Num(BreathWidth.Value));
            ServerConfig.Register("fsNovaHit", () => NovaOnHit.Value ? "1" : "0");
        }
    }

    internal static class FireShamanThird
    {
        private const string Tag = FireShaman.Tag;
        internal const string StreamName = "Everheim_FireBreath_ModerStream";

        private static GameObject _stream;
        private static List<Material> _fireMats;
        internal static float BreathReach = 70f;

        // ---------------------------------------------------------------- 起動時

        internal static void Build(ZNetScene scene, GameObject go, Humanoid hum, List<string> notes)
        {
            if (_stream == null && FireShamanThirdConfig.BreathStream.Value) _stream = MakeStream(scene, notes);
            if (_stream != null) FireShaman.Register(scene, _stream);
            // 大きな火の玉は大きさも送る（撃つたびに距離で大きさを変えるので）
            GameObject big = scene.GetPrefab(FireShamanTactics.BigFireballName);
            if (big != null)
            {
                ZSyncTransform zs = big.GetComponent<ZSyncTransform>();
                if (zs != null) zs.m_syncScale = true;
                notes.Add($"火の玉: 距離 {FireShamanMoreConfig.FireballGrowPer.Value:0.#}m ごとに x1 大きく（上限 x{FireShamanMoreConfig.FireballGrowMax.Value:0.#}）・{FireShamanMoreConfig.FireballPassUntil.Value:0.#}m まですり抜け・大きさの同期 {(zs != null ? "あり" : "なし")}");
            }
        }

        /// <summary>炎の素材（フェーダーの炎の息 → 火のシャーマンの全周の技 → 燃える床 の順に探す）。</summary>
        internal static List<Material> FireMats()
        {
            if (_fireMats != null) return _fireMats;
            _fireMats = new List<Material>();
            ZNetScene scene = ZNetScene.instance;
            if (scene == null) return _fireMats;
            var from = new List<string>();
            foreach (string n in new[] { "Fader_Flamebreath_AOE", "vfx_greydwarfmage_firenova_TW", "charred_fireball_aoe" })
            {
                GameObject p = scene.GetPrefab(n);
                if (p == null) continue;
                foreach (ParticleSystemRenderer r in p.GetComponentsInChildren<ParticleSystemRenderer>(true))
                {
                    Material m = r.sharedMaterial;
                    if (m == null || m.mainTexture == null || _fireMats.Contains(m)) continue;
                    if (r.renderMode == ParticleSystemRenderMode.Mesh) continue;
                    _fireMats.Add(m);
                    from.Add(n + ":" + m.name);
                }
                if (_fireMats.Count >= 2) break;
            }
            Plugin.Log.LogInfo(Tag + "炎の素材: " + (from.Count > 0 ? string.Join(" ", from.ToArray()) : "見つからない（色を掛けるだけにする）"));
            return _fireMats;
        }

        /// <summary>素材のすべての色の欄を炎の色にする（HDR の明るさは残す）。</summary>
        internal static Material Recolor(Material src)
        {
            var mat = new Material(src);
            Shader sh = mat.shader;
            if (sh == null) return mat;
            for (int i = 0; i < sh.GetPropertyCount(); i++)
            {
                if (sh.GetPropertyType(i) != UnityEngine.Rendering.ShaderPropertyType.Color) continue;
                string n = sh.GetPropertyName(i);
                Color c = mat.GetColor(n);
                float hdr = Mathf.Max(1f, Mathf.Max(c.r, Mathf.Max(c.g, c.b)));
                Color f = n.IndexOf("Emission", StringComparison.OrdinalIgnoreCase) >= 0 ? new Color(1.6f, 0.6f, 0.1f) : new Color(1f, 0.5f, 0.12f);
                mat.SetColor(n, new Color(f.r * hdr, f.g * hdr, f.b * hdr, c.a));
            }
            return mat;
        }

        private static GameObject MakeStream(ZNetScene scene, List<string> notes)
        {
            GameObject src = scene.GetPrefab("vfx_dragon_coldbreath");
            if (src == null) { notes.Add("モデルのブレス: vfx_dragon_coldbreath が無いので足さない"); return null; }
            GameObject g = BossFights.Clone(src, StreamName);
            float k = FireShamanThirdConfig.BreathStreamScale.Value;
            if (Mathf.Abs(k - 1f) > 0.01f) g.transform.localScale = g.transform.localScale * k;
            float dur = FireShamanConfig.BreathSeconds.Value + 1f;
            int ps = 0, mats = 0;
            foreach (ParticleSystem p in g.GetComponentsInChildren<ParticleSystem>(true))
            {
                ParticleSystem.MainModule m = p.main;
                m.loop = true;
                m.scalingMode = ParticleSystemScalingMode.Hierarchy;
                Color a0 = m.startColor.color;
                m.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 0.85f, 0.4f, a0.a > 0f ? a0.a : 1f), new Color(1f, 0.35f, 0.05f, a0.a > 0f ? a0.a : 1f));
                ParticleSystem.ColorOverLifetimeModule col = p.colorOverLifetime;
                if (col.enabled) col.color = new ParticleSystem.MinMaxGradient(FireGrad());
                ps++;
                ParticleSystemRenderer r = p.GetComponent<ParticleSystemRenderer>();
                if (r != null && r.sharedMaterial != null) { r.sharedMaterial = Recolor(r.sharedMaterial); mats++; }
            }
            foreach (Light l in g.GetComponentsInChildren<Light>(true)) l.color = new Color(1f, 0.5f, 0.12f);
            float life = dur + 1f + FireShamanLookConfig.BreathLinger.Value;   // 余韻の分だけ長く残す（消すのは余韻の後に持ち主）
            foreach (TimedDestruction t in g.GetComponentsInChildren<TimedDestruction>(true)) t.m_timeout = life;
            if (g.GetComponent<TimedDestruction>() == null) { var td = g.AddComponent<TimedDestruction>(); td.m_timeout = life; td.m_triggerOnAwake = true; }
            if (g.GetComponent<EverheimBreathLinger>() == null) g.AddComponent<EverheimBreathLinger>();
            if (g.GetComponent<ZNetView>() == null) g.AddComponent<ZNetView>();
            ZSyncTransform zs = g.GetComponent<ZSyncTransform>() ?? g.AddComponent<ZSyncTransform>();
            zs.m_syncPosition = true;
            zs.m_syncRotation = true;
            notes.Add($"モデルのブレスを炎の色で足した（{StreamName}・粒 {ps}・素材 {mats}・x{k:0.#}）");
            return g;
        }

        private static Gradient _grad;
        private static Gradient FireGrad()
        {
            if (_grad != null) return _grad;
            _grad = new Gradient();
            _grad.SetKeys(
                new[] { new GradientColorKey(new Color(1f, 0.95f, 0.6f), 0f), new GradientColorKey(new Color(1f, 0.5f, 0.08f), 0.35f), new GradientColorKey(new Color(0.6f, 0.1f, 0.02f), 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.85f, 0.6f), new GradientAlphaKey(0f, 1f) });
            return _grad;
        }

        // ---------------------------------------------------------------- ブレスを吐いている間（持ち主）

        private sealed class Breath { public Vector3 Aim; public GameObject Stream; public int Hits; public int TubeHits, TubeOutside, Pulses; public float TubeOffMax, HitOffMax = float.NegativeInfinity, ReachMax; public int ParticlesMax; }
        private static readonly Dictionary<Humanoid, Breath> _breath = new Dictionary<Humanoid, Breath>();
        private static int _blockMask;

        private static Vector3 Mouth(Humanoid h)
        {
            Transform j = Utils.FindChild(h.transform, "CastJoint");
            return j != null ? j.position : h.GetHeadPoint();
        }

        internal static void BreathBegin(Humanoid h)
        {
            if (_breath.Count > 32) _breath.Clear();
            BaseAI ai = h.GetBaseAI();
            Character t = ai != null ? ai.GetTargetCreature() : null;
            Vector3 m = Mouth(h);
            Vector3 aim = t != null ? (t.GetCenterPoint() - m) : h.transform.forward;
            if (aim.sqrMagnitude < 0.01f) aim = h.transform.forward;
            var b = new Breath { Aim = aim.normalized };
            if (_stream != null && FireShamanThirdConfig.BreathStream.Value)
                b.Stream = UnityEngine.Object.Instantiate(_stream, m, Quaternion.LookRotation(b.Aim));
            _breath[h] = b;
            FirstN.Log("fs_breath_begin", 20, Tag + $"{FireShaman.NameBreath}を吐き始めた（相手まで {(t != null ? Vector3.Distance(t.transform.position, h.transform.position) : 0f):0.0}m・モデルの見た目 {(b.Stream != null ? "あり" : "なし")}）");
        }

        /// <summary>毎コマ: 狙いを相手へ回し、体と見た目をその向きに合わせる。</summary>
        internal static void BreathTick(Humanoid h)
        {
            Breath b;
            if (!_breath.TryGetValue(h, out b)) return;
            BaseAI ai = h.GetBaseAI();
            Character t = ai != null ? ai.GetTargetCreature() : null;
            Vector3 m = Mouth(h);
            if (t != null)
            {
                Vector3 want = t.GetCenterPoint() - m;
                if (want.sqrMagnitude > 0.01f)
                    b.Aim = Vector3.RotateTowards(b.Aim, want.normalized, FireShamanConfig.F("fsBrT", FireShamanThirdConfig.BreathTurn) * Mathf.Deg2Rad * Time.deltaTime, 0f).normalized;
            }
            Vector3 flat = new Vector3(b.Aim.x, 0f, b.Aim.z);
            if (flat.sqrMagnitude > 0.001f) h.transform.rotation = Quaternion.LookRotation(flat.normalized);
            if (b.Stream != null) { b.Stream.transform.position = m; b.Stream.transform.rotation = Quaternion.LookRotation(b.Aim); }
        }

        /// <summary>
        /// 0.1 秒ごと: 見えている炎の粒の上に体が重なった敵に火を入れる（2026-11-23 作者「描画している判定に重ねてほしい」）。
        /// 前の筒（口から狙いの向きへ届く距離・太さ BreathWidth）の判定も並べて数え、見た目の外で当たっていた回数とずれ（m）を終わりに出す。
        /// </summary>
        internal static void BreathHit(Humanoid h)
        {
            Breath b;
            if (!_breath.TryGetValue(h, out b)) return;
            if (_blockMask == 0) _blockMask = LayerMask.GetMask("Default", "static_solid", "terrain", "piece");
            Vector3 m = Mouth(h);
            float reach = BreathReach;
            float w = FireShamanConfig.F("fsBrW", FireShamanThirdConfig.BreathWidth);
            float fire = FireShamanConfig.BreathFire.Value > 0f ? FireShamanConfig.BreathFire.Value : 3f;
            bool onVisual = b.Stream != null && FireShamanConfig.B("fsBrVis", FireShamanFixConfig.BreathOnVisual);
            float pad = FireShamanFixConfig.BreathVisualPad.Value;
            b.Pulses++;
            foreach (Character c in Character.GetAllCharacters())
            {
                if (c == null || c == h || c.IsDead() || !BaseAI.IsEnemy(h, c)) continue;
                Vector3 v = c.GetCenterPoint() - m;
                float along = Vector3.Dot(v, b.Aim);
                float perp = (v - b.Aim * along).magnitude;
                bool tube = along >= -0.5f && along <= reach && perp <= w + c.GetRadius();
                if (!tube && (along > reach + 5f || along < -2f)) continue;
                float off = float.PositiveInfinity, vreach = 0f; int count = 0;
                if (b.Stream != null)
                {
                    Vector3[] pts = { c.GetCenterPoint(), c.transform.position + Vector3.up * 0.4f, c.GetHeadPoint() };
                    off = FireShamanFix.NearestParticle(b.Stream, m, b.Aim, pts, out vreach, out count) - c.GetRadius();
                    if (vreach > b.ReachMax) b.ReachMax = vreach;
                    if (count > b.ParticlesMax) b.ParticlesMax = count;
                }
                bool visual = off <= pad;
                if (tube)
                {
                    b.TubeHits++;
                    if (!visual) { b.TubeOutside++; if (!float.IsInfinity(off) && off > b.TubeOffMax) b.TubeOffMax = off; }
                }
                bool hitNow = onVisual ? visual : tube;
                if (!hitNow) continue;
                if (Physics.Linecast(m, c.GetCenterPoint(), _blockMask)) continue;
                var hit = new HitData();
                hit.m_damage.m_fire = fire;
                hit.m_point = c.GetCenterPoint();
                hit.m_dir = b.Aim;
                hit.SetAttacker(h);
                FireShamanBreathTick.Send(h, c, fire, hit);   // 0.1 秒ごとの小さな当たり（燃える状態に回すと 1 秒に1回になる・2026-11-24）
                b.Hits++;
                if (!float.IsInfinity(off) && off > b.HitOffMax) b.HitOffMax = off;
                FirstN.Log("fs_breath_hit", 20, Tag + $"{FireShaman.NameBreath}が {c.m_name} に当たった（{along:0.0}m 先・狙いの線から {perp:0.0}m・見た目の粒の縁から {(float.IsInfinity(off) ? "粒なし" : off.ToString("0.00") + "m")}・粒の届き {vreach:0.0}m・判定 {(onVisual ? "見た目" : "筒")}）");
            }
        }

        internal static void BreathEnd(Humanoid h)
        {
            Breath b;
            if (!_breath.TryGetValue(h, out b)) return;
            _breath.Remove(h);
            if (b.Stream != null)
            {
                ZNetView nv = b.Stream.GetComponent<ZNetView>();
                EverheimBreathLinger lg = b.Stream.GetComponent<EverheimBreathLinger>();
                float lin = FireShamanLookConfig.BreathLinger.Value;
                if (lg != null && lin > 0.01f)
                {
                    // 余韻: 当たりはここで止め（_breath から外した）、見た目だけ lin 秒で消えていく。友人の画面へは世界の記録で伝える
                    if (nv != null && nv.IsValid()) nv.GetZDO().Set(EverheimBreathLinger.Key, lin);
                    lg.Begin(lin);
                }
                else if (nv != null && nv.IsValid() && ZNetScene.instance != null) ZNetScene.instance.Destroy(b.Stream);
                else UnityEngine.Object.Destroy(b.Stream);
            }
            FirstN.Log("fs_breath_hits", 20, Tag + $"{FireShaman.NameBreath}の当たり {b.Hits} 回（見た目の粒の上・当たった所の粒の縁からのずれ 最大 {(float.IsNegativeInfinity(b.HitOffMax) ? "-" : b.HitOffMax.ToString("0.00"))}m）・" +
                $"前の筒の判定なら {b.TubeHits} 回（うち見た目の外 {b.TubeOutside} 回・ずれ 最大 {b.TubeOffMax:0.0}m）・粒の届き 最大 {b.ReachMax:0.0}m（筒は {BreathReach:0.#}m）・粒 最大 {b.ParticlesMax}・なぎ払い {b.Pulses} 回");
        }

        // ---------------------------------------------------------------- 殴られたら全周の技（持ち主）

        private static readonly Dictionary<Humanoid, float> _novaReq = new Dictionary<Humanoid, float>();

        /// <summary>殴られたとき、全周の技が撃てるならそれを頼んで true（跳び退かない）。</summary>
        internal static bool TryNovaOnHit(Humanoid h, float dist)
        {
            if (!FireShamanConfig.B("fsNovaHit", FireShamanThirdConfig.NovaOnHit)) return false;
            if (dist > FireShamanConfig.F("fsNovaU", FireShamanConfig.NovaStartRange)) return false;
            ItemDrop.ItemData nova = FindNova(h);
            if (nova == null || Time.time - nova.m_lastAttackTime < nova.m_shared.m_aiAttackInterval) return false;
            if (_novaReq.Count > 64) _novaReq.Clear();
            _novaReq[h] = Time.time;
            return true;
        }

        private static ItemDrop.ItemData FindNova(Humanoid h)
        {
            GameObject go = BossFights.FindItem(h, FireShaman.NovaName);
            if (go == null || h.GetInventory() == null) return null;
            foreach (ItemDrop.ItemData it in h.GetInventory().GetAllItems())
                if (it != null && BossFights.SameItem(go, it)) return it;
            return null;
        }

        private static readonly AccessTools.FieldRef<Humanoid, float> _sinceAttack = AccessTools.FieldRefAccess<Humanoid, float>("m_timeSinceLastAttack");

        /// <summary>毎コマ（持ち主）: 頼まれた全周の技を撃つ。動きを決めたコマは true。</summary>
        internal static bool Tick(MonsterAI ai, Humanoid h)
        {
            float at;
            if (!_novaReq.TryGetValue(h, out at)) return false;
            if (h.IsDead() || Time.time - at > 1.5f) { _novaReq.Remove(h); return false; }
            if (h.InAttack() || h.IsStaggering() || Backstep.Active(h)) return true;
            Character tgt = ai.GetTargetCreature();
            ItemDrop.ItemData nova = FireShaman.EquipByName(h, FireShaman.NovaName);
            if (nova == null) { _novaReq.Remove(h); return false; }
            _sinceAttack(h) = 100f;
            if (!h.StartAttack(tgt, false)) return true;   // 次のコマでもう一度
            _novaReq.Remove(h);
            FirstN.Log("fs_nova_hit", 30, Tag + $"殴られたので全周の技を撃った（{Time.time - at:0.00}s 後）");
            return true;
        }

        // ---------------------------------------------------------------- 火の玉: 距離で大きく・遠い間は障害物をすり抜ける

        private sealed class Pass { public Character Target; public float Until; public float T0; }
        private static readonly Dictionary<Projectile, Pass> _pass = new Dictionary<Projectile, Pass>();
        private static readonly FieldInfo RayMaskF = AccessTools.Field(typeof(Projectile), "s_rayMaskSolids");
        private static int _charMask;

        internal static void OnSetup(Projectile p, Character owner)
        {
            if (p == null || !FireShamanConfig.On() || !FireShaman.IsMage(owner)) return;
            if (!p.gameObject.name.StartsWith(FireShamanTactics.BigFireballName, StringComparison.Ordinal)) return;
            BaseAI ai = owner.GetBaseAI();
            Character t = ai != null ? ai.GetTargetCreature() : null;
            if (t == null) return;
            float dist = Vector3.Distance(t.GetCenterPoint(), p.transform.position);
            float per = FireShamanConfig.F("fsFbG", FireShamanMoreConfig.FireballGrowPer);
            float g = per > 0f ? Mathf.Clamp(1f + dist / per, 1f, FireShamanConfig.F("fsFbGM", FireShamanMoreConfig.FireballGrowMax)) : 1f;
            if (g > 1.01f)
            {
                p.transform.localScale = p.transform.localScale * g;
                p.m_rayRadius *= g;
            }
            float until = FireShamanConfig.F("fsFbPass", FireShamanMoreConfig.FireballPassUntil);
            bool pass = until > 0f && dist > until;
            if (pass)
            {
                if (_pass.Count > 64) _pass.Clear();
                _pass[p] = new Pass { Target = t, Until = until, T0 = Time.time };
            }
            FirstN.Log("fs_fb_size", 20, Tag + $"火の玉: 相手まで {dist:0.0}m → 弾 x{g:0.0}（当たりの半径 {p.m_rayRadius:0.00}）{(pass ? $"・{until:0.#}m まで障害物をすり抜ける" : "")}");
        }

        /// <summary>弾の毎コマの前: すり抜け中なら、当たりを調べる層を体だけにする（戻すのは後置き）。</summary>
        internal static bool BeforeFixed(Projectile p, out int saved)
        {
            saved = 0;
            if (_pass.Count == 0 || RayMaskF == null) return false;
            Pass s;
            if (!_pass.TryGetValue(p, out s)) return false;
            if (s.Target == null || s.Target.IsDead() || Time.time - s.T0 > 20f || Vector3.Distance(p.transform.position, s.Target.GetCenterPoint()) <= s.Until)
            {
                _pass.Remove(p);
                FirstN.Log("fs_fb_pass_end", 12, Tag + $"火の玉のすり抜けをやめた（{Time.time - s.T0:0.00}s・相手まで {(s.Target != null ? Vector3.Distance(p.transform.position, s.Target.GetCenterPoint()) : 0f):0.0}m）");
                return false;
            }
            if (_charMask == 0) _charMask = LayerMask.GetMask("character", "character_net", "character_ghost", "hitbox", "character_noenv");
            saved = (int)RayMaskF.GetValue(null);
            if (saved == 0) return false;
            RayMaskF.SetValue(null, _charMask);
            return true;
        }

        internal static void AfterFixed(int saved)
        {
            if (saved != 0 && RayMaskF != null) RayMaskF.SetValue(null, saved);
        }
    }

    [HarmonyPatch(typeof(Projectile), nameof(Projectile.Setup))]
    public static class Projectile_Setup_FireShamanThird
    {
        private static void Postfix(Projectile __instance, Character __0)
        {
            try { FireShamanThird.OnSetup(__instance, __0); }
            catch (Exception e) { FirstN.Log("fs_fb3_err", 3, FireShaman.Tag + "火の玉の大きさで例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Projectile), "FixedUpdate")]
    public static class Projectile_FixedUpdate_FireShamanPass
    {
        private static void Prefix(Projectile __instance, out int __state)
        {
            __state = 0;
            try { FireShamanThird.BeforeFixed(__instance, out __state); }
            catch (Exception e) { FirstN.Log("fs_pass_err", 3, FireShaman.Tag + "すり抜けで例外: " + e.Message); }
        }

        // 例外で抜けても層を必ず戻す（戻し忘れると、全部の弾が地形をすり抜ける）
        private static Exception Finalizer(Exception __exception, int __state)
        {
            FireShamanThird.AfterFixed(__state);
            return __exception;
        }
    }
}
