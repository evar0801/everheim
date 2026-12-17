using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 友人の体の動きの様子を、専用サーバーのログへ送る（2026-11-27・367_MotionTrace）。
    ///
    /// 友人C（キャラ 友人B）:「俺の体がずっとぴくぴくしてる 再起動してもなってる」
    /// 作者:「友人Bのやつはサーバー側だけで解決できないの？」→「足して」
    ///   原因の候補（魔法の溜めの構え・素手の構えの差し替え・沼）はコードを読んで外れた（V-757）。
    ///   どの処理が回っているかは端末の Info の行にしか出ず、サーバーには例外しか届かない（ClientErrors）。
    ///   本人に LogOutput.log を頼まずに追えるよう、端末で次の3つを1分ごとに数え、ClientErrors.Note でサーバーへ送る。
    ///   ①ログの行を出どころの札（行頭の [..]・無ければ出どころの名前）ごとに数え、1分に TagPerMin 回以上の札
    ///   ②立ち止まっている間（地面の上・ほぼ動かない・攻撃/防御/溜め/座り/踊り/乗り物でない）に、アニメの層ごとの状態が切り替わった回数と、その時のクリップの名前
    ///   ③アニメの Controller が差し替わった回数（構えの差し替えの取り合いの印）
    ///   送るのは、①〜③のどれかが線を越えた1分と、遊び始めて3分後の1回（線を越えなくても、ふだんの様子と比べるため）。
    ///   1回の接続で MaxReports 回まで・間は Gap 秒（ClientErrors の 20 件の枠を食い尽くさない）。
    /// サーバーのログでは `[Everheim/端末の例外] <名前>: [Everheim/端末の動き] …` の行になる。
    /// </summary>
    public static class MotionTraceConfig
    {
        public const string Section = "367_MotionTrace";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<int> TagPerMin;
        public static ConfigEntry<int> IdleSwitchPerMin;
        public static ConfigEntry<int> SwapPerMin;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "友人の端末で体の動きの様子（多いログの行・立ち止まり中のアニメの切り替わり・構えの差し替え）を1分ごとに数え、多ければサーバーのログへ送る。");
            TagPerMin = config.Bind(Section, "TagPerMin", 60,
                "同じ出どころの札のログが1分にこの回数以上出たら送る。");
            IdleSwitchPerMin = config.Bind(Section, "IdleSwitchPerMin", 20,
                "立ち止まっている間にアニメの状態が1分にこの回数以上切り替わったら送る。");
            SwapPerMin = config.Bind(Section, "SwapPerMin", 3,
                "アニメの Controller が1分にこの回数以上差し替わったら送る。");
            if (BepInEx.Paths.ProcessName.IndexOf("server", StringComparison.OrdinalIgnoreCase) < 0)
                MotionTrace.Hook();
        }
    }

    internal static class MotionTrace
    {
        internal const string Tag = "[Everheim/端末の動き]";
        private const float Window = 60f;
        private const float BaselineAt = 180f;
        private const int MaxReports = 5;
        private const float Gap = 120f;

        private static readonly AccessTools.FieldRef<Character, Animator> _anim = AccessTools.FieldRefAccess<Character, Animator>("m_animator");
        private static readonly Listener _listener = new Listener();
        private static bool _hooked;

        private static Player _for;
        private static float _start, _windowEnd, _nextAllowed;
        private static int _sent;
        private static bool _baselineSent;
        private static RuntimeAnimatorController _ctrl;
        private static int[] _state = new int[8];
        private static int _swaps, _idleSwitch, _idleFrames, _frames;
        private static readonly Dictionary<string, int> _clips = new Dictionary<string, int>();

        internal static void Hook()
        {
            if (_hooked) return;
            _hooked = true;
            if (!BepInEx.Logging.Logger.Listeners.Contains(_listener)) BepInEx.Logging.Logger.Listeners.Add(_listener);
        }

        /// <summary>ログの行の出どころの札。行頭が [..] ならそれ（40字まで）、無ければ出どころの名前。</summary>
        internal static string TagOf(string line, string source)
        {
            if (!string.IsNullOrEmpty(line) && line[0] == '[')
            {
                int e = line.IndexOf(']');
                if (e > 1 && e <= 40) return line.Substring(0, e + 1);
            }
            return string.IsNullOrEmpty(source) ? "?" : source;
        }

        /// <summary>送るかの判定。線を越えたものを「、」で並べる。越えなければ空。</summary>
        internal static string Over(int tagMax, int idleSwitch, int swaps, int tagLine, int idleLine, int swapLine)
        {
            var why = new List<string>();
            if (tagLine > 0 && tagMax >= tagLine) why.Add("多いログ");
            if (idleLine > 0 && idleSwitch >= idleLine) why.Add("立ち止まり中の切り替わり");
            if (swapLine > 0 && swaps >= swapLine) why.Add("構えの差し替え");
            return string.Join("、", why);
        }

        internal sealed class Listener : ILogListener
        {
            internal readonly Dictionary<string, int> Counts = new Dictionary<string, int>();
            internal readonly Dictionary<string, string> First = new Dictionary<string, string>();

            public void LogEvent(object sender, LogEventArgs e)
            {
                try
                {
                    if (e == null || e.Level == LogLevel.Error || e.Level == LogLevel.Fatal) return;   // 例外とエラーは ClientErrors が送る
                    string s = e.Data as string ?? e.Data?.ToString() ?? "";
                    if (s.StartsWith(Tag, StringComparison.Ordinal)) return;
                    string t = TagOf(s, e.Source?.SourceName);
                    lock (Counts)
                    {
                        Counts[t] = Counts.TryGetValue(t, out int c) ? c + 1 : 1;
                        if (!First.ContainsKey(t) && First.Count < 200) First[t] = s.Length > 140 ? s.Substring(0, 140) : s;
                    }
                }
                catch (Exception) { }
            }

            public void Dispose() { }

            internal List<KeyValuePair<string, int>> TakeTop(int n, out Dictionary<string, string> first)
            {
                lock (Counts)
                {
                    var top = Counts.OrderByDescending(x => x.Value).Take(n).ToList();
                    first = new Dictionary<string, string>(First);
                    Counts.Clear();
                    First.Clear();
                    return top;
                }
            }
        }

        internal static void Sample(Player p)
        {
            if (MotionTraceConfig.Enabled == null || !MotionTraceConfig.Enabled.Value) return;
            if (p == null || p != Player.m_localPlayer || ZNet.instance == null || ZNet.instance.IsServer()) return;
            float now = Time.unscaledTime;
            if (_for != p)
            {
                _for = p; _start = now; _windowEnd = now + Window; _nextAllowed = 0f; _sent = 0; _baselineSent = false;
                ResetWindow();
                _listener.TakeTop(0, out _);
            }
            Animator a = _anim(p);
            if (a != null)
            {
                if (_ctrl != a.runtimeAnimatorController) { if (_ctrl != null) _swaps++; _ctrl = a.runtimeAnimatorController; }
                bool idle = Idle(p);
                _frames++;
                if (idle) _idleFrames++;
                int layers = Mathf.Min(a.layerCount, _state.Length);
                for (int i = 0; i < layers; i++)
                {
                    int h = a.GetCurrentAnimatorStateInfo(i).shortNameHash;
                    if (h == _state[i]) continue;
                    _state[i] = h;
                    if (!idle) continue;
                    _idleSwitch++;
                    if (_clips.Count < 40)
                    {
                        AnimatorClipInfo[] ci = a.GetCurrentAnimatorClipInfo(i);
                        string k = $"L{i}:" + (ci.Length > 0 && ci[0].clip != null ? ci[0].clip.name : h.ToString());
                        _clips[k] = _clips.TryGetValue(k, out int c) ? c + 1 : 1;
                    }
                }
            }
            if (now < _windowEnd) return;
            _windowEnd = now + Window;
            Flush(p, now);
        }

        private static bool Idle(Player p)
        {
            Vector3 v = p.GetVelocity(); v.y = 0f;
            return p.IsOnGround() && v.sqrMagnitude < 0.04f && !p.InAttack() && !p.IsBlocking() && !p.IsDrawingBow()
                   && !p.IsAttached() && !p.InEmote() && !p.IsSitting() && !p.IsTeleporting();
        }

        private static void Flush(Player p, float now)
        {
            try
            {
                var top = _listener.TakeTop(6, out Dictionary<string, string> first);
                int tagMax = top.Count > 0 ? top[0].Value : 0;
                string why = Over(tagMax, _idleSwitch, _swaps, MotionTraceConfig.TagPerMin.Value, MotionTraceConfig.IdleSwitchPerMin.Value, MotionTraceConfig.SwapPerMin.Value);
                bool baseline = !_baselineSent && now - _start >= BaselineAt;
                bool send = why.Length > 0 ? (_sent < MaxReports && now >= _nextAllowed) : baseline;
                if (send)
                {
                    if (why.Length > 0) { _sent++; _nextAllowed = now + Gap; }
                    if (baseline) _baselineSent = true;
                    ClientErrors.Note(Build(p, why.Length > 0 ? why : "3分後のふだんの様子", top, first));
                }
            }
            catch (Exception e) { FirstN.Log("motion_trace", 3, Tag + " 送る途中で落ちた: " + e.Message); }
            ResetWindow();
        }

        private static string Build(Player p, string why, List<KeyValuePair<string, int>> top, Dictionary<string, string> first)
        {
            string logs = string.Join(" ", top.Select(x => $"{x.Key}×{x.Value}" + (first.TryGetValue(x.Key, out string f) && f.Length > x.Key.Length ? $"「{f.Substring(Math.Min(f.Length, x.Key.Length)).Trim()}」" : "")));
            string clips = string.Join(" ", _clips.OrderByDescending(x => x.Value).Take(8).Select(x => $"{x.Key}×{x.Value}"));
            string weapon = p.GetCurrentWeapon()?.m_shared?.m_name ?? "-";
            string ses = string.Join(" ", p.GetSEMan().GetStatusEffects().Take(8).Select(s => s?.m_name ?? "?"));
            int idlePct = _frames > 0 ? _idleFrames * 100 / _frames : 0;
            return $"{Tag} 1分（{why}）: 立ち止まり {idlePct}% の間の切り替わり {_idleSwitch} 回 [{clips}]・構えの差し替え {_swaps} 回・手 {weapon}・状態 [{ses}] | 多いログ: {logs}";
        }

        private static void ResetWindow()
        {
            _swaps = 0; _idleSwitch = 0; _idleFrames = 0; _frames = 0; _clips.Clear();
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class MotionTrace_Player_Update
    {
        private static void Postfix(Player __instance)
        {
            try { MotionTrace.Sample(__instance); }
            catch (Exception e) { FirstN.Log("motion_trace", 3, MotionTrace.Tag + " 数える途中で落ちた: " + e.Message); }
        }
    }
}
