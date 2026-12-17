using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 友人の端末が重い・カクつくとき、どこで・周りに何が多いかをサーバーのログへ1行で知らせる（2026-11-21・287_FpsReport）。
    /// 作者の言葉:「友人Bさん家の近辺が重い。なぜ？」
    /// LagWatch は作者の端末にしか付けていないので、友人の端末の重さは手元に記録が残らなかった。
    /// こちらは時計を差し込まず、30秒ごとの平均の fps を数えるだけ。下回った回だけ、読み込み中の物を数えて送る（1回の接続で4回まで・3分おき）。
    /// サーバーのログには `[Everheim/端末の例外] <名前>: [Everheim/重さ] …` の形で出る。
    /// </summary>
    public static class FpsReportConfig
    {
        public const string Section = "287_FpsReport";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> FpsLine;
        public static ConfigEntry<float> HitchMs;
        public static ConfigEntry<int> HitchCount;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、端末の平均 fps が下回ったとき、位置と周りの物の数をサーバーのログへ知らせる。");
            FpsLine = config.Bind(Section, "FpsLine", 25f,
                new ConfigDescription("30秒の平均の fps がこれを下回ったら知らせる。", new AcceptableValueRange<float>(5f, 60f)));
            // 2026-11-21 作者「ガチで重いってよりカクつくってかんじらしい。」→ 平均は高いまま一瞬止まる形も拾う
            HitchMs = config.Bind(Section, "HitchMs", 100f,
                new ConfigDescription("1フレームがこのミリ秒を超えたら「引っかかり」と数える。", new AcceptableValueRange<float>(50f, 1000f)));
            HitchCount = config.Bind(Section, "HitchCount", 3,
                new ConfigDescription("30秒のうちに引っかかりがこの回数以上あれば知らせる（平均の fps が高くても）。", new AcceptableValueRange<int>(1, 100)));
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class FpsReport_Player_Update
    {
        private const float Window = 30f;
        private const float Gap = 180f;
        private const int MaxReports = 4;
        private static float _sum;
        private static int _frames;
        private static float _worst;
        private static float _nextAllowed;
        private static int _sent, _sentStrong;
        private const int MaxStrong = 6;      // 星4以上の敵が近くにいる間の報告（2026-11-26・星5の火のシャーマンで全員が重い件の記録が、入った直後の4回で尽きて残らなかった）
        private const float GapStrong = 45f;
        private static float _nextStrong;
        private static ZNet _for;
        private static readonly System.Collections.Generic.List<string> _hitches = new System.Collections.Generic.List<string>();
        private static int _hitchN;
        private static int _gc0;
        private static int _inst0;
        private static float _fixed0;
        // ボス戦と山は別の枠（2026-11-29 友人「山くそ重い」「大骨もめちゃ重い」）。入った直後の拠点の4回で枠が尽きて、戦いと山の記録が残らなかった
        private const int MaxPlace = 4;
        private const float GapPlace = 90f;
        private static readonly Dictionary<string, int> _placeSent = new Dictionary<string, int>();
        private static float _nextPlace;

        private static readonly AccessTools.FieldRef<ZNetScene, Dictionary<ZDO, ZNetView>> Instances =
            AccessTools.FieldRefAccess<ZNetScene, Dictionary<ZDO, ZNetView>>("m_instances");

        private static void Postfix(Player __instance)
        {
            try
            {
                if (__instance != Player.m_localPlayer || FpsReportConfig.Enabled == null || !FpsReportConfig.Enabled.Value) return;
                ZNet z = ZNet.instance;
                if (z == null || z.IsServer()) return;
                if (_for != z) { _for = z; _sent = 0; _sentStrong = 0; _nextStrong = 0f; _placeSent.Clear(); _nextPlace = 0f; Reset(); _nextAllowed = Time.unscaledTime + 60f; }
                float dt = Time.unscaledDeltaTime;
                _sum += dt;
                _frames++;
                if (dt > _worst) _worst = dt;
                if (dt * 1000f >= FpsReportConfig.HitchMs.Value)
                {
                    _hitchN++;
                    if (_hitches.Count < 12) _hitches.Add($"{_sum:0.0}s:{dt * 1000f:0}ms");
                }
                if (_sum < Window) return;
                float fps = _frames / _sum;
                float worst = _worst;
                int hitchN = _hitchN;
                string hitches = string.Join(" ", _hitches);
                int gc = System.GC.CollectionCount(0) - _gc0;
                int inst = InstCount() - _inst0;
                float steps = _frames > 0 ? (Time.fixedTime - _fixed0) / Time.fixedDeltaTime / _frames : 0f;   // 1コマあたりの物理の回数
                Reset();
                bool slow = fps < FpsReportConfig.FpsLine.Value;
                bool jerky = hitchN >= FpsReportConfig.HitchCount.Value;
                if (!slow && !jerky) return;
                if (__instance.IsTeleporting() || ZNetScene.instance == null) return;
                bool strong = _sentStrong < MaxStrong && Time.unscaledTime >= _nextStrong && Strong(__instance.transform.position) != null;
                if (strong) { _sentStrong++; _nextStrong = Time.unscaledTime + GapStrong; }
                else if (!PlaceQuota(__instance))
                {
                    if (_sent >= MaxReports || Time.unscaledTime < _nextAllowed) return;
                    _sent++;
                    _nextAllowed = Time.unscaledTime + Gap;
                }
                ClientErrors.NotePerf(Build(__instance, fps, worst, hitchN, hitches, gc, inst, steps));
            }
            catch (Exception e) { FirstN.Log("fps_report", 3, "[Everheim/重さ] 数える途中で落ちた: " + e.Message); }
        }

        /// <summary>ボスのそば・山なら、その場所の枠で送るか。</summary>
        private static bool PlaceQuota(Player p)
        {
            Character boss = NearBoss(p.transform.position);
            string place = boss != null ? "boss:" + Utils.GetPrefabName(boss.gameObject)
                : p.GetCurrentBiome() == Heightmap.Biome.Mountain ? "mountain" : null;
            if (place == null || Time.unscaledTime < _nextPlace) return false;
            _placeSent.TryGetValue(place, out int n);
            if (n >= MaxPlace) return false;
            _placeSent[place] = n + 1;
            _nextPlace = Time.unscaledTime + GapPlace;
            return true;
        }

        private static Character NearBoss(Vector3 me)
        {
            foreach (Character c in Character.GetAllCharacters())
                if (c != null && c.IsBoss() && (c.transform.position - me).sqrMagnitude < 80f * 80f) return c;
            return null;
        }

        private static void Reset()
        {
            _sum = 0f; _frames = 0; _worst = 0f; _hitchN = 0; _hitches.Clear();
            _gc0 = System.GC.CollectionCount(0);
            _inst0 = InstCount();
            _fixed0 = Time.fixedTime;
        }

        private static int InstCount()
        {
            try { return ZNetScene.instance != null ? Instances(ZNetScene.instance).Count : 0; } catch { return 0; }
        }

        /// <summary>今の天気の名前（2026-11-21 作者「雷の天気が重い可能性がある。雷エフェクトかな？」）。</summary>
        private static string Weather()
        {
            try { return EnvMan.instance?.GetCurrentEnvironment()?.m_name ?? "-"; } catch { return "-"; }
        }

        private static string Build(Player p, float fps, float worst, int hitchN, string hitches, int gc, int inst, float steps)
        {
            Vector3 me = p.transform.position;
            var near = new Dictionary<string, int>();
            int loaded = 0, inRange = 0, sky = 0;
            foreach (var kv in Instances(ZNetScene.instance))
            {
                loaded++;
                ZNetView nv = kv.Value;
                if (nv == null) continue;
                Vector3 pos = kv.Key.GetPosition();
                if (pos.y > 4000f && Mathf.Abs(pos.y - me.y) > 150f) sky++;
                if ((pos - me).sqrMagnitude > 40f * 40f) continue;
                inRange++;
                string n = Utils.GetPrefabName(nv.gameObject);
                near[n] = near.TryGetValue(n, out int c) ? c + 1 : 1;
            }
            int lights = 0, shadowLights = 0;
            foreach (Light l in UnityEngine.Object.FindObjectsOfType<Light>())
            {
                if (!l.isActiveAndEnabled) continue;
                lights++;
                if (l.shadows != LightShadows.None) shadowLights++;
            }
            int particles = 0;
            foreach (ParticleSystem ps in UnityEngine.Object.FindObjectsOfType<ParticleSystem>())
                if (ps.isPlaying) particles++;
            int chars = Character.GetAllCharacters().Count;
            Character boss = NearBoss(me);
            string top = string.Join(" ", near.OrderByDescending(x => x.Value).Take(12).Select(x => $"{x.Key}×{x.Value}"));
            return $"[Everheim/重さ] 30秒の平均 {fps:0}fps・最悪 {worst * 1000f:0}ms・引っかかり {hitchN} 回 [{hitches}]・GC {gc} 回・{ThrowCount.Take()}・読み込みの増減 {inst:+0;-0;0}・位置 ({me.x:0},{me.z:0})・天気 {Weather()}" +
                   $"・読み込み中の物 {loaded}・40m 内 {inRange}・生き物 {chars}・光 {lights}（影あり {shadowLights}）・動いている粒子 {particles}" +
                   $"・画面 {Screen.width}x{Screen.height}・地域 {p.GetCurrentBiome()}・ボス {(boss != null ? Utils.GetPrefabName(boss.gameObject) : "-")}・物理 {steps:0.0}回/コマ・頭上の物 {sky}（読み込まない {DeepUnload.Skipped}）・メモリ {System.GC.GetTotalMemory(false) / 1048576}MB | 40m 内: {top}" + StrongText(me);
        }

        /// <summary>40m 内の星4以上（レベル5以上）の生き物。無ければ null。</summary>
        private static List<Character> Strong(Vector3 me)
        {
            List<Character> l = null;
            foreach (Character c in Character.GetAllCharacters())
            {
                if (c == null || c.IsPlayer() || c.GetLevel() < 5 || (c.transform.position - me).sqrMagnitude > 40f * 40f) continue;
                (l ?? (l = new List<Character>())).Add(c);
            }
            return l;
        }

        private static string StrongText(Vector3 me)
        {
            List<Character> l = Strong(me);
            if (l == null) return "";
            string who = string.Join(" ", l.Take(6).Select(c => $"{Utils.GetPrefabName(c.gameObject)}★{c.GetLevel() - 1}({c.GetHealthPercentage() * 100f:0}%)"));
            int proj = UnityEngine.Object.FindObjectsOfType<Projectile>().Length, aoe = UnityEngine.Object.FindObjectsOfType<Aoe>().Length;
            int live = 0; foreach (ParticleSystem ps in UnityEngine.Object.FindObjectsOfType<ParticleSystem>()) live += ps.particleCount;
            return $" | 星4以上: {who}・弾 {proj}・Aoe {aoe}・粒 {live}・シャーマンの煙 {EverheimShamanSmoke.Live.Count}";
        }
    }
}
