using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ダンジョンの中で、自分から遠い部屋の光と粒子を、この端末では止める（2026-12-05）。
    ///
    /// 作者の言葉:「task3.ダンジョン全体的に死ぬほど重いのも結構急務。」「・山、霧の地のダンジョンが重い」
    ///
    /// 根（段A＝友人の「[Everheim/重さ]」・段B＝部屋の prefab を読んだ）:
    ///   墓の中は 光 205〜388・動いている粒子 1495〜2513（V-756）、感染した鉱山・山の洞窟も粒子 1038〜1289。地上の拠点は光 46〜52。
    ///   部屋1つに光 7〜12・粒子 10〜14 が入っていて（sunkencrypt_new_Room4: 光 12 のうち LightLod 付き 4・粒子 10／forestcrypt_Bend1: 光 6・LightLod 0）、
    ///   LightLod（バニラが光を 40m で消す部品）の無い光と粒子は、どれだけ遠くても点いて回り続ける。
    ///   深層は1層 85 部屋で、DeepUnload は生成器（床・壁・その子の光と粒子）を外さないので、別の層の部屋の分も残る。
    ///
    /// 作り: 2秒ごとにダンジョンの高さ（298_DeepFreeze の MinY より上）の光と粒子を集め、0.5秒ごとに自分からの距離で
    ///   CullRadius＋3m より遠ければ止め、CullRadius より近づけば戻す（境目でちらつかない幅 3m）。
    ///   光は enabled を切る（LightLod の付いた光は LightLod が自分で消すので触らない）。粒子は止めて描かない（再生していた物だけ）。
    ///   生き物・プレイヤーの持ち物の光と粒子は触らない。ダンジョンを出たら全部戻す。見た目だけで、当たりや同期は変えない。
    ///   専用サーバーでは何もしない。CullRadius 0 で前の動き。
    /// </summary>
    internal static class DeepCull
    {
        private const string Tag = "[DeepCull]";
        internal const float Hysteresis = 3f;

        private static readonly List<Light> Lights = new List<Light>();
        private static readonly List<ParticleSystem> Systems = new List<ParticleSystem>();
        private static readonly HashSet<Light> OffLights = new HashSet<Light>();
        private static readonly HashSet<ParticleSystem> OffSystems = new HashSet<ParticleSystem>();
        private static readonly Dictionary<int, bool> Eligible = new Dictionary<int, bool>();
        private static float _nextCollect, _nextEval, _nextLog;
        private static bool _inside;

        /// <summary>今止めているか → 次に止めるか（offline_check の ValueCheck が呼ぶ純粋な関数）。radius 0 以下は止めない。</summary>
        internal static bool Decide(bool culled, float dist, float radius, float hyst)
        {
            if (radius <= 0f) return false;
            if (culled) return dist >= radius;          // 止めている物は radius より近づくまで止めたまま
            return dist > radius + hyst;                // 動いている物は radius＋幅 より遠くなったら止める
        }

        /// <summary>今止めている数（FpsReport などから見る用）。</summary>
        internal static int OffCount => OffLights.Count + OffSystems.Count;

        internal static void Tick(Player me)
        {
            if (DeepFreezeConfig.CullRadius == null || ZNet.instance == null || ZNet.instance.IsDedicated()) return;
            float radius = DeepFreezeConfig.CullRadius.Value;
            float minY = DeepFreezeConfig.MinY.Value;
            Vector3 p = me.transform.position;
            bool inside = radius > 0f && p.y > minY;
            if (!inside)
            {
                if (_inside) RestoreAll("ダンジョンを出た");
                _inside = false;
                return;
            }
            _inside = true;
            float now = Time.unscaledTime;
            if (now >= _nextCollect) { _nextCollect = now + 2f; Collect(minY); }
            if (now < _nextEval) return;
            _nextEval = now + 0.5f;

            for (int i = 0; i < Lights.Count; i++)
            {
                Light l = Lights[i];
                if (l == null) continue;
                bool was = OffLights.Contains(l);
                bool off = Decide(was, Vector3.Distance(p, l.transform.position), radius, Hysteresis);
                if (off == was) continue;
                if (off) { if (!l.enabled) continue; l.enabled = false; OffLights.Add(l); }
                else { l.enabled = true; OffLights.Remove(l); }
            }
            for (int i = 0; i < Systems.Count; i++)
            {
                ParticleSystem ps = Systems[i];
                if (ps == null) continue;
                bool was = OffSystems.Contains(ps);
                bool off = Decide(was, Vector3.Distance(p, ps.transform.position), radius, Hysteresis);
                if (off == was) continue;
                if (off) { if (!ps.isPlaying) continue; Stop(ps); OffSystems.Add(ps); }
                else { Start(ps); OffSystems.Remove(ps); }
            }
            if (now >= _nextLog)
            {
                _nextLog = now + 60f;
                FirstN.Log("deepcull", 20, $"{Tag} 遠くて止めている 光 {OffLights.Count}/{Lights.Count}・粒子 {OffSystems.Count}/{Systems.Count}（{radius:0}m より遠い・高さ {minY:0}m より上）");
            }
        }

        private static void Collect(float minY)
        {
            Lights.Clear();
            foreach (Light l in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (l != null && l.transform.position.y > minY && l.GetComponent<LightLod>() == null && Ok(l)) Lights.Add(l);
            foreach (Light l in OffLights) if (l != null && !Lights.Contains(l)) Lights.Add(l);   // 止めた物は FindObjectsOfType でも拾えるが念のため
            Systems.Clear();
            foreach (ParticleSystem ps in Object.FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None))
                if (ps != null && ps.transform.position.y > minY && Ok(ps)) Systems.Add(ps);
            OffLights.RemoveWhere(x => x == null);
            OffSystems.RemoveWhere(x => x == null);
            if (Eligible.Count > 20000) Eligible.Clear();
        }

        /// <summary>生き物（プレイヤーとその持ち物を含む）と、拾える品・飛んでいる弾の光と粒子は触らない。</summary>
        private static bool Ok(Component c)
        {
            int id = c.GetInstanceID();
            if (Eligible.TryGetValue(id, out bool ok)) return ok;
            ok = c.GetComponentInParent<Character>() == null && c.GetComponentInParent<ItemDrop>() == null && c.GetComponentInParent<Projectile>() == null;
            Eligible[id] = ok;
            return ok;
        }

        private static void Stop(ParticleSystem ps)
        {
            ps.Pause(false);
            ParticleSystemRenderer r = ps.GetComponent<ParticleSystemRenderer>();
            if (r != null) r.enabled = false;
        }

        private static void Start(ParticleSystem ps)
        {
            ParticleSystemRenderer r = ps.GetComponent<ParticleSystemRenderer>();
            if (r != null) r.enabled = true;
            ps.Play(false);
        }

        private static void RestoreAll(string why)
        {
            int n = OffLights.Count + OffSystems.Count;
            foreach (Light l in OffLights) if (l != null) l.enabled = true;
            foreach (ParticleSystem ps in OffSystems) if (ps != null) Start(ps);
            OffLights.Clear();
            OffSystems.Clear();
            Lights.Clear();
            Systems.Clear();
            if (n > 0) FirstN.Log("deepcull_restore", 10, $"{Tag} {why}ので、止めていた光と粒子 {n} 個を戻した");
        }
    }

    /// <summary>
    /// 投げられた例外（catch で握りつぶされた物も）を30秒ごとに数え、友人の「[Everheim/重さ]」の行に足す（2026-12-06）。
    /// 作者の言葉:「ダンジョンの異常なラグはどうなった？エラーの処理構造がダメすぎると仮設しているのですが」。dev/Everheim には中身の無い catch が 199 あり、
    /// 握りつぶした例外はログに出ない。AppDomain.FirstChanceException は catch の前に必ず通るので、場所ごとに手を入れずに全部（ほかの mod も）数えられる。
    /// 数えるのは例外が出たときだけ（出なければ何もしない）。LagWatch（既定は切）と同じ数え方を、軽くして常に点ける。
    /// </summary>
    internal static class ThrowCount
    {
        private static readonly Dictionary<string, int> Sites = new Dictionary<string, int>();
        private static int _total;
        private static bool _on;
        private static readonly object Lock = new object();

        internal static void Install()
        {
            if (_on) return;
            _on = true;
            System.AppDomain.CurrentDomain.FirstChanceException += (s, e) =>
            {
                try
                {
                    System.Exception x = e.Exception;
                    System.Reflection.MethodBase m = x?.TargetSite;
                    string key = (x?.GetType().Name ?? "?") + "@" + (m != null ? m.DeclaringType?.Name + "." + m.Name : "?");
                    lock (Lock) { Sites.TryGetValue(key, out int n); Sites[key] = n + 1; _total++; }
                }
                catch { }
            };
        }

        /// <summary>この30秒の数と多い順の3つ（例「例外 0」「例外 412: NullReferenceException@Foo.Bar×400 …」）を返して数え直す。</summary>
        internal static string Take()
        {
            lock (Lock)
            {
                string r = Text(_total, Sites);
                _total = 0; Sites.Clear();
                return r;
            }
        }

        /// <summary>数と場所から重さの行の文字（ゲームの外で試験できる）。</summary>
        internal static string Text(int total, Dictionary<string, int> sites)
        {
            if (total <= 0) return "例外 0";
            var top = new List<KeyValuePair<string, int>>(sites);
            top.Sort((a, b) => b.Value.CompareTo(a.Value));
            var sb = new System.Text.StringBuilder("例外 " + total + ":");
            for (int i = 0; i < top.Count && i < 3; i++) sb.Append(' ').Append(top[i].Key).Append('×').Append(top[i].Value);
            return sb.ToString();
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    internal static class DeepCull_Player_Update
    {
        private static void Postfix(Player __instance)
        {
            if (__instance == null || __instance != Player.m_localPlayer) return;
            ThrowCount.Install();
            try { DeepCull.Tick(__instance); }
            catch (System.Exception e) { FirstN.Log("deepcull_err", 3, "[DeepCull] 落ちた（この回は飛ばす）: " + e.Message); }
        }
    }
}
