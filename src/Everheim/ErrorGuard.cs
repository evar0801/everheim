using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Everheim
{
    /// <summary>
    /// 例外が毎フレーム出てゲームが極端に重くなるのを止める（2026-11-24）。
    ///
    /// 作者の言葉:「何かエラーをはくたびに信じられないぐらい重くなる事態を対策したい。エラー吐いたものを切り捨てる構造でもいい。何かいい案ない？」
    /// （親が案を2つ出したあと）「2つとも作って」
    ///
    /// 実例: ① Jotunn の AssetManager.IsReady → EpicLoot の TooltipBoxPatches.AddScrollbar が毎フレーム落ち、30秒の平均 22fps・最悪 2.8秒。
    ///       ② Everheim の DungeonPickup の静的初期化が毎フレーム落ちた（例外 34,738 回）。
    ///
    /// 1. 切り離し: Everheim の差し込み（前置き・後置き・後始末）から出た例外が、同じ元のメソッドで DetachWindowSec 秒に DetachCount 回
    ///    出たら、そのメソッドに付いた Everheim の差し込みだけを Harmony.Unpatch で外し、バニラの動きに戻す。他人の mod の差し込みは外さない。
    ///    差し込みから出たかは、例外の経路のフレームに、Everheim が当てた差し込みのメソッドがあるかで決める（型の初期化の失敗も同じ）。
    /// 2. 間引き: 同じ例外・エラー（種類と出どころが同じもの）は最初の KeepCount 回だけ書き、以後は書かずに数えて、ReportSec 秒ごとに
    ///    「同じ例外を N 回省いた」を1行出す。重いのは Unity が経路をファイル情報つきで文字に起こす所（StackTraceUtility）と、
    ///    BepInEx がそれをディスクへ書く所なので、そこより前で止める:
    ///    - Unity が捕まえた例外（Update などから漏れたもの）: StackTraceUtility.ExtractStringFromExceptionInternal の前置き
    ///    - Debug.LogException / Debug.LogError: DebugLogHandler.LogException / LogFormat の前置き（ネイティブの書き出しごと止まる）
    ///    - それ以外の Unity のエラー: Application.CallLogCallback の前置き（BepInEx と ClientErrors へ配る口）
    ///    - BepInEx の Error / Fatal の行: BepInEx.Logging.Logger.InternalLogEvent の前置き
    ///    ClientErrors は同じものを1回しか送らないので、最初の数回が通る限り今までどおり届く。
    /// 前置きの中ではログを書かない（書くと自分に戻ってくる）。書くのは毎フレームの Tick だけ。
    /// </summary>
    internal static class ErrorGuardConfig
    {
        internal const string Section = "350_ErrorGuard";
        internal static ConfigEntry<bool> Detach;
        internal static ConfigEntry<int> DetachCount;
        internal static ConfigEntry<int> DetachWindowSec;
        internal static ConfigEntry<bool> Throttle;
        internal static ConfigEntry<int> KeepCount;
        internal static ConfigEntry<int> ReportSec;
        internal static ConfigEntry<string> Test;

        internal static void Bind(ConfigFile c)
        {
            Detach = c.Bind(Section, "Detach", true,
                "true にすると、Everheim の差し込みが同じメソッドで短い間に何度も例外を出したとき、そのメソッドの Everheim の差し込みだけを外してバニラの動きに戻す（この起動の間だけ）。他人の mod の差し込みは外さない。");
            DetachCount = c.Bind(Section, "DetachCount", 3, "切り離すまでの例外の回数。");
            DetachWindowSec = c.Bind(Section, "DetachWindowSec", 10, "DetachCount 回を数える時間（秒）。");
            Throttle = c.Bind(Section, "Throttle", true,
                "true にすると、同じ例外・エラー（種類と出どころが同じもの）は最初の KeepCount 回だけログに書き、以後は書かずに数えて ReportSec 秒ごとに省いた数を1行出す（他人の mod の分も）。");
            KeepCount = c.Bind(Section, "KeepCount", 3, "同じ例外を書く回数。");
            ReportSec = c.Bind(Section, "ReportSec", 60, "省いた数を出す間隔（秒）。");
            Test = c.Bind(Section, "Test", "",
                "🔴 検証用。わざと例外を出す（カンマ区切り: patch=Everheim の差し込みから / unity=毎フレーム Unity が捕まえる例外 / logerror=毎フレーム Debug.LogError / bepinex=毎フレーム BepInEx の Error / bench=間引きの前後の重さを測る）。既定は空＝何もしない。");
        }
    }

    internal static class ErrorGuard
    {
        internal const string HarmonyId = "evar.everheim.errorguard";
        internal const string TestHarmonyId = "evar.everheim.errorguard.test";
        private const string Tag = "[Everheim/例外の守り] ";

        private static readonly object _lock = new object();
        private static readonly Stopwatch _clock = Stopwatch.StartNew();
        private static Assembly _self;
        private static int _mainThread;
        private static bool _installed;

        // ---- 間引き ----
        private sealed class Seen { public int Count; public int Skipped; public long TotalSkipped; public string Label; public double Last; }
        private static readonly Dictionary<string, Seen> _seen = new Dictionary<string, Seen>();
        [ThreadStatic] private static string _dropNext;     // Extract で省いた例外の文。直後の CallLogCallback で落とす
        [ThreadStatic] private static bool _passNext;       // 既に通すと決めた。直後の CallLogCallback で数え直さない
        [ThreadStatic] private static Exception _decided;   // LogException で決めた例外。続く Extract で数え直さない
        internal static volatile bool Bypass;              // bench の「間引きなし」の側
        private static double _nextReport;

        // ---- 切り離し ----
        private sealed class PatchRef { public readonly HashSet<MethodBase> Originals = new HashSet<MethodBase>(); public string Name; public string TypeName; }
        private sealed class Pending { public MethodBase Original; public string Patch; public string Reason; public int Hits; }
        private static Dictionary<string, PatchRef> _patchMap;
        private static double _mapBuiltAt = -1e9;
        private static readonly Dictionary<MethodBase, List<double>> _hits = new Dictionary<MethodBase, List<double>>();
        private static readonly HashSet<MethodBase> _detached = new HashSet<MethodBase>();
        private static readonly List<Pending> _pending = new List<Pending>();
        private static readonly List<string> _detachLog = new List<string>();

        private static double Now => _clock.Elapsed.TotalSeconds;

        internal static void Install(Harmony h, GameObject host)
        {
            if (_installed) return;
            _installed = true;
            _self = typeof(ErrorGuard).Assembly;
            _mainThread = Thread.CurrentThread.ManagedThreadId;
            var g = new Harmony(HarmonyId);
            Type dlh = AccessTools.TypeByName("UnityEngine.DebugLogHandler");   // internal なので名前で引く
            int ok = 0;
            ok += Try(g, AccessTools.Method(typeof(StackTraceUtility), "ExtractStringFromExceptionInternal"), nameof(ExtractPrefix));
            ok += Try(g, AccessTools.Method(dlh, "LogException", new[] { typeof(Exception), typeof(UnityEngine.Object) }), nameof(LogExceptionPrefix));
            ok += Try(g, AccessTools.Method(dlh, "LogFormat", new[] { typeof(LogType), typeof(UnityEngine.Object), typeof(string), typeof(object[]) }), nameof(LogFormatPrefix));
            ok += Try(g, AccessTools.Method(dlh, "LogFormat", new[] { typeof(LogType), typeof(LogOption), typeof(UnityEngine.Object), typeof(string), typeof(object[]) }), nameof(LogFormatPrefix));
            ok += Try(g, AccessTools.Method(typeof(Application), "CallLogCallback"), nameof(CallLogCallbackPrefix));
            ok += Try(g, AccessTools.Method(typeof(BepInEx.Logging.Logger), "InternalLogEvent"), nameof(InternalLogEventPrefix));
            if (host != null) host.AddComponent<ErrorGuardRunner>();
            Plugin.Log.LogInfo($"{Tag}入口 {ok}/6 に当てた（切り離し {(ErrorGuardConfig.Detach.Value ? "有効" : "無効")}・間引き {(ErrorGuardConfig.Throttle.Value ? "有効" : "無効")}）");
        }

        private static int Try(Harmony g, MethodInfo target, string prefix)
        {
            if (target == null) { Plugin.Log.LogWarning($"{Tag}入口が見つからない: {prefix}"); return 0; }
            try
            {
                g.Patch(target, prefix: new HarmonyMethod(typeof(ErrorGuard), prefix) { priority = Priority.First });
                return 1;
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag}{target.DeclaringType?.Name}.{target.Name} に当てられなかった: {e.Message}"); return 0; }
        }

        private static bool ThrottleOn => !Bypass && ErrorGuardConfig.Throttle != null && ErrorGuardConfig.Throttle.Value;

        // ================= 前置き（ここではログを書かない） =================

        // Unity が捕まえた例外の経路を文字に起こす所。ここを飛ばすと、ファイル情報つきの StackTrace の組み立てが消える。
        private static bool ExtractPrefix(object exceptiono, ref string message, ref string stackTrace)
        {
            try
            {
                if (!(exceptiono is Exception ex)) return true;
                if (ReferenceEquals(ex, _decided)) { _decided = null; _passNext = true; return true; }
                if (Decide(ex)) { _passNext = true; return true; }
                message = ex.GetType().Name + ": " + ex.Message;
                stackTrace = "";
                _dropNext = message;
                return false;
            }
            catch (Exception) { return true; }
        }

        private static bool LogExceptionPrefix(Exception exception)
        {
            try
            {
                if (exception == null) return true;
                if (Decide(exception)) { _decided = exception; return true; }
                return false;   // ネイティブの書き出し・経路の組み立て・配る口をまとめて飛ばす
            }
            catch (Exception) { return true; }
        }

        private static bool LogFormatPrefix(LogType logType, string format, object[] args)
        {
            try
            {
                if (logType != LogType.Error && logType != LogType.Exception && logType != LogType.Assert) return true;
                if (!ThrottleOn) return true;
                string msg = args == null || args.Length == 0 ? format : string.Format(format, args);
                string line = FirstLine(msg);
                if (Allow("U" + (int)logType + "|" + line, logType + "・" + line)) { _passNext = true; return true; }
                return false;
            }
            catch (Exception) { return true; }
        }

        private static bool CallLogCallbackPrefix(string logString, LogType type)
        {
            try
            {
                string d = _dropNext;
                if (d != null) { _dropNext = null; if (logString == d) return false; }
                if (_passNext) { _passNext = false; return true; }
                if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return true;
                if (!ThrottleOn) return true;
                string line = FirstLine(logString);
                return Allow("N" + (int)type + "|" + line, type + "・" + line);
            }
            catch (Exception) { return true; }
        }

        private static bool InternalLogEventPrefix(LogEventArgs eventArgs)
        {
            try
            {
                if (eventArgs == null || (eventArgs.Level & (LogLevel.Error | LogLevel.Fatal)) == 0) return true;
                if (!ThrottleOn) return true;
                string src = eventArgs.Source != null ? eventArgs.Source.SourceName : "?";
                if (src == "Unity Log") return true;   // Unity の分は上の口で決めてある
                string line = FirstLine(eventArgs.Data != null ? eventArgs.Data.ToString() : "");
                return Allow("B|" + src + "|" + line, src + "・" + line);
            }
            catch (Exception) { return true; }
        }

        // ================= 判定 =================

        /// <summary>例外1件を数える。true＝ログに書く。</summary>
        private static bool Decide(Exception ex)
        {
            StackTrace st = null;
            try { st = new StackTrace(ex, false); } catch (Exception) { }
            if (ErrorGuardConfig.Detach != null && ErrorGuardConfig.Detach.Value)
            {
                try { CountForDetach(ex, st); } catch (Exception) { }
            }
            if (!ThrottleOn) return true;
            string top = TopFrame(st);
            return Allow("E|" + ex.GetType().FullName + "|" + top, ex.GetType().Name + "・" + top);
        }

        private static bool Allow(string key, string label)
        {
            int keep = ErrorGuardConfig.KeepCount != null ? Math.Max(1, ErrorGuardConfig.KeepCount.Value) : 3;
            lock (_lock)
            {
                if (!_seen.TryGetValue(key, out Seen s))
                {
                    if (_seen.Count >= 4000) _seen.Clear();
                    s = new Seen { Label = label.Length > 240 ? label.Substring(0, 240) : label };
                    _seen[key] = s;
                }
                s.Last = Now;
                s.Count++;
                if (s.Count <= keep) return true;
                s.Skipped++;
                s.TotalSkipped++;
                return false;
            }
        }

        private static string FirstLine(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            int n = s.IndexOf('\n');
            if (n >= 0) s = s.Substring(0, n);
            s = s.TrimEnd('\r');
            return s.Length > 200 ? s.Substring(0, 200) : s;
        }

        private static string TopFrame(StackTrace st)
        {
            if (st == null) return "?";
            for (int i = 0; i < st.FrameCount && i < 6; i++)
            {
                string d = Describe(Original(st.GetFrame(i)));
                if (d != null) return d;
            }
            return "?";
        }

        /// <summary>フレームのメソッド。Harmony の置き換えなら元のメソッドに直す。</summary>
        private static MethodBase Original(StackFrame f)
        {
            if (f == null) return null;
            MethodBase m = f.GetMethod();
            // 🔴 Harmony.GetMethodFromStackframe は全部の置き換えをなめるので重い（1回 十数 ms。2026-11-24 の bench で、間引きの側が 20倍重くなった）。
            //    普通のメソッドのフレームでは呼ばない。置き換え（DMD）のフレームだけ、まず辞書を引く GetOriginalMethod で元に直す。
            if (m != null && m.DeclaringType != null && !m.Name.StartsWith("DMD<", StringComparison.Ordinal)) return m;
            if (m is MethodInfo mi)
            {
                try { MethodBase o = Harmony.GetOriginalMethod(mi); if (o != null) return o; } catch (Exception) { }
            }
            if (m == null)
            {
                try
                {
                    MethodBase r = Harmony.GetMethodFromStackframe(f);
                    if (r is MethodInfo ri) { MethodBase o = Harmony.GetOriginalMethod(ri); if (o != null) return o; }
                    if (r != null) return r;
                }
                catch (Exception) { }
            }
            return m;
        }

        private static string Describe(MethodBase m)
        {
            if (m == null || m.DeclaringType == null) return null;
            return m.DeclaringType.FullName + "." + m.Name;
        }

        private static string Id(MethodBase m)
        {
            try { return m.Module.ScopeName + ":" + m.MetadataToken; } catch (Exception) { return m.ToString(); }
        }

        private static bool IsOurs(string owner)
        {
            return owner != null && owner.StartsWith("evar.everheim", StringComparison.Ordinal) && owner != HarmonyId;
        }

        private static void BuildMap()
        {
            var map = new Dictionary<string, PatchRef>();
            foreach (MethodBase orig in Harmony.GetAllPatchedMethods())
            {
                Patches info;
                try { info = Harmony.GetPatchInfo(orig); } catch (Exception) { continue; }
                if (info == null) continue;
                AddPatches(map, orig, info.Prefixes);
                AddPatches(map, orig, info.Postfixes);
                AddPatches(map, orig, info.Finalizers);
            }
            _patchMap = map;
            _mapBuiltAt = Now;
        }

        private static void AddPatches(Dictionary<string, PatchRef> map, MethodBase orig, IEnumerable<Patch> patches)
        {
            if (patches == null) return;
            foreach (Patch p in patches)
            {
                if (p == null || p.PatchMethod == null || !IsOurs(p.owner)) continue;
                string k = Id(p.PatchMethod);
                if (!map.TryGetValue(k, out PatchRef r))
                {
                    Type t = p.PatchMethod.DeclaringType;
                    r = new PatchRef { Name = (t != null ? t.Name + "." : "") + p.PatchMethod.Name, TypeName = t != null ? t.FullName : "" };
                    map[k] = r;
                }
                r.Originals.Add(orig);
            }
        }

        /// <summary>例外の経路に Everheim の差し込みがあれば、元のメソッドごとに数える。</summary>
        private static void CountForDetach(Exception ex, StackTrace st)
        {
            Exception e = ex;
            StackTrace s = st;
            for (int depth = 0; depth < 3 && e != null; depth++)
            {
                if (s != null && CountIn(ex, s)) return;
                e = e.InnerException;
                if (e == null) break;
                try { s = new StackTrace(e, false); } catch (Exception) { s = null; }
            }
            // 差し込みのクラス自身の静的初期化が落ちたときは、例外が置き換えのフレーム（呼ぶ側）で出るので、経路に Everheim のフレームが無い。
            // そのときは TypeInitializationException の型の名前で差し込みを引き、経路の頭の元のメソッドに絞る。
            for (Exception x = ex; x != null; x = x.InnerException)
            {
                if (!(x is TypeInitializationException tie) || string.IsNullOrEmpty(tie.TypeName)) continue;
                List<PatchRef> refs = LookupType(tie.TypeName);
                if (refs.Count == 0) return;
                MethodBase top = null;
                if (st != null)
                    for (int i = 0; i < st.FrameCount && i < 3 && top == null; i++)
                    {
                        MethodBase o = Original(st.GetFrame(i));
                        foreach (PatchRef r in refs) if (o != null && r.Originals.Contains(o)) { top = o; break; }
                    }
                foreach (PatchRef r in refs)
                {
                    if (top != null) { if (r.Originals.Contains(top)) Hit(top, r.Name, ex); }
                    else foreach (MethodBase o in new List<MethodBase>(r.Originals)) Hit(o, r.Name, ex);
                }
                return;
            }
        }

        private static List<PatchRef> LookupType(string typeName)
        {
            var list = new List<PatchRef>();
            string nested = typeName + "+";
            lock (_lock)
            {
                if (_patchMap == null || Now - _mapBuiltAt > 30) BuildMap();
                foreach (PatchRef r in _patchMap.Values)
                    if (r.TypeName == typeName || r.TypeName.StartsWith(nested, StringComparison.Ordinal)) list.Add(r);
            }
            return list;
        }

        private static bool CountIn(Exception ex, StackTrace s)
        {
            for (int i = 0; i < s.FrameCount; i++)
            {
                StackFrame f = s.GetFrame(i);
                MethodBase m = f.GetMethod();
                if (m == null || m.DeclaringType == null || m.DeclaringType.Assembly != _self) continue;
                if (m.DeclaringType == typeof(ErrorGuard)) continue;
                PatchRef r = Lookup(m);
                if (r == null) continue;

                var targets = new List<MethodBase>();
                for (int j = i + 1; j < s.FrameCount && j <= i + 3 && targets.Count == 0; j++)
                {
                    MethodBase o = Original(s.GetFrame(j));
                    if (o != null && r.Originals.Contains(o)) targets.Add(o);
                }
                if (targets.Count == 0) targets.AddRange(r.Originals);
                foreach (MethodBase o in targets) Hit(o, r.Name, ex);
                return true;
            }
            return false;
        }

        private static PatchRef Lookup(MethodBase m)
        {
            lock (_lock)
            {
                // 後から当てた差し込み（Guidance など）のため、30秒に1回まで作り直す（毎回作ると重い）
                if (_patchMap == null || Now - _mapBuiltAt > 30) BuildMap();
                return _patchMap.TryGetValue(Id(m), out PatchRef r) ? r : null;
            }
        }

        private static void Hit(MethodBase orig, string patch, Exception ex)
        {
            int need = Math.Max(1, ErrorGuardConfig.DetachCount.Value);
            double win = Math.Max(1, ErrorGuardConfig.DetachWindowSec.Value);
            Pending p = null;
            lock (_lock)
            {
                if (_detached.Contains(orig)) return;
                if (!_hits.TryGetValue(orig, out List<double> list)) { list = new List<double>(); _hits[orig] = list; }
                double now = Now;
                list.Add(now);
                list.RemoveAll(t => now - t > win);
                if (list.Count < need) return;
                _detached.Add(orig);
                string msg = ex.Message ?? "";
                if (ex is TypeInitializationException && ex.InnerException != null)
                    msg += " ← " + ex.InnerException.GetType().Name + ": " + ex.InnerException.Message;
                if (msg.Length > 300) msg = msg.Substring(0, 300);
                p = new Pending { Original = orig, Patch = patch, Reason = ex.GetType().Name + ": " + msg, Hits = list.Count };
                _hits.Remove(orig);
            }
            // その場で外せるなら外す（メインスレッドで、外す元のメソッドが今の呼び出しの途中に無いとき）。だめなら次の Tick で。
            if (Thread.CurrentThread.ManagedThreadId == _mainThread && !OnStack(orig))
            {
                if (DoDetach(p)) return;
            }
            lock (_lock) _pending.Add(p);
        }

        private static bool OnStack(MethodBase orig)
        {
            try
            {
                var st = new StackTrace(false);
                for (int i = 0; i < st.FrameCount; i++)
                    if (Original(st.GetFrame(i)) == orig) return true;
                return false;
            }
            catch (Exception) { return true; }
        }

        private static bool DoDetach(Pending p)
        {
            var owners = new List<string>();
            try
            {
                Patches info = Harmony.GetPatchInfo(p.Original);
                if (info != null)
                    foreach (string o in info.Owners)
                        if (IsOurs(o) && !owners.Contains(o)) owners.Add(o);
                foreach (string o in owners)
                    new Harmony(o).Unpatch(p.Original, HarmonyPatchType.All, o);
            }
            catch (Exception e)
            {
                lock (_lock) _detachLog.Add($"{Tag}🔴 {Describe(p.Original)} の Everheim の差し込みを外せなかった: {e.GetType().Name}: {e.Message}");
                return true;   // 何度も試さない
            }
            string line = $"[Everheim/切り離し] {Describe(p.Original)} に付いた Everheim の差し込み（{p.Patch}・持ち主 {string.Join(",", owners.ToArray())}）を外した。"
                          + $"{ErrorGuardConfig.DetachWindowSec.Value}秒に{p.Hits}回の例外: {p.Reason}。この起動の間はバニラの動き";
            lock (_lock)
            {
                _detachLog.Add(line);
                _mapBuiltAt = -1e9;
            }
            return true;
        }

        // ================= 毎フレーム（ここでだけログを書く） =================

        internal static void Tick()
        {
            List<Pending> todo = null;
            List<string> lines = null;
            lock (_lock)
            {
                if (_pending.Count > 0) { todo = new List<Pending>(_pending); _pending.Clear(); }
            }
            if (todo != null) foreach (Pending p in todo) DoDetach(p);
            lock (_lock)
            {
                if (_detachLog.Count > 0) { lines = new List<string>(_detachLog); _detachLog.Clear(); }
            }
            if (lines != null)
                foreach (string l in lines)
                {
                    Plugin.Log.LogWarning(l);
                    try { ClientErrors.Note(l); } catch (Exception) { }
                }

            double now = Now;
            if (now >= _nextReport)
            {
                _nextReport = now + Math.Max(5, ErrorGuardConfig.ReportSec.Value);
                Report(now);
            }
        }

        private static void Report(double now)
        {
            var outLines = new List<string>();
            int restKinds = 0;
            long restCount = 0;
            lock (_lock)
            {
                var drop = new List<string>();
                foreach (KeyValuePair<string, Seen> kv in _seen)
                {
                    Seen s = kv.Value;
                    if (s.Skipped > 0)
                    {
                        if (outLines.Count < 8) outLines.Add($"[Everheim/例外の間引き] 同じ例外を {s.Skipped} 回省いた（{s.Label}・これまで計 {s.TotalSkipped} 回）");
                        else { restKinds++; restCount += s.Skipped; }
                        s.Skipped = 0;
                    }
                    else if (now - s.Last > 300) drop.Add(kv.Key);   // 5分出ていないものは忘れる（また出たら最初の数回は書く）
                }
                foreach (string k in drop) _seen.Remove(k);
            }
            foreach (string l in outLines) Plugin.Log.LogWarning(l);
            if (restKinds > 0) Plugin.Log.LogWarning($"[Everheim/例外の間引き] ほかに {restKinds} 種類で {restCount} 回省いた");
        }

        // ================= 試し（Test・既定は空） =================

        private static string _testSpec;
        private static bool _testOn, _testPatch, _testUnity, _testLogError, _testBepInEx, _testBench;
        private static double _testStart = -1, _testEnd;
        private static bool _testDone;
        internal static int TestPatchThrows;
        private static int _benchFrame;
        private static readonly double[] _benchMs = new double[3], _benchDt = new double[3];
        private static readonly int[] _benchN = new int[3];
        private const int BenchFrames = 100, BenchPerFrame = 20;

        /// <summary>Tick の後に呼ぶ（unity の試しは最後に投げる）。</summary>
        internal static void TestTick()
        {
            string spec = ErrorGuardConfig.Test != null ? (ErrorGuardConfig.Test.Value ?? "") : "";
            if (spec.Trim().Length == 0 || _testDone) return;
            if (ZNet.instance == null) return;   // 世界ができてから
            if (_testStart < 0)
            {
                _testSpec = spec.ToLowerInvariant();
                _testPatch = _testSpec.Contains("patch");
                _testUnity = _testSpec.Contains("unity");
                _testLogError = _testSpec.Contains("logerror");
                _testBepInEx = _testSpec.Contains("bepinex");
                _testBench = _testSpec.Contains("bench");
                _testStart = Now;
                _testEnd = _testStart + (_testSpec.Contains("bench") ? 200 : 75);   // 省いた数の行が1回出るまで（bench は3区間×100フレーム）
                _testOn = true;
                Plugin.Log.LogWarning($"{Tag}試し 開始: {_testSpec}");
                if (_testPatch)
                {
                    try
                    {
                        new Harmony(TestHarmonyId).Patch(AccessTools.Method(typeof(ZNet), "Update"),
                            postfix: new HarmonyMethod(typeof(ErrorGuardTestPatch), nameof(ErrorGuardTestPatch.Postfix)));
                        Plugin.Log.LogWarning($"{Tag}試し patch: ZNet.Update に、毎回投げる後置きを当てた");
                    }
                    catch (Exception e) { Plugin.Log.LogWarning($"{Tag}試し patch を当てられなかった: {e.Message}"); }
                }
            }
            if (!_testOn) return;
            double now = Now;
            if (now >= _testEnd)
            {
                _testOn = false;
                _testDone = true;
                bool stillPatched = false;
                try
                {
                    Patches info = Harmony.GetPatchInfo(AccessTools.Method(typeof(ZNet), "Update"));
                    if (info != null) foreach (string o in info.Owners) if (o == TestHarmonyId) stillPatched = true;
                }
                catch (Exception) { }
                if (_testPatch)
                    Plugin.Log.LogWarning($"{Tag}試し patch: 投げた回数 {TestPatchThrows}・差し込みは{(stillPatched ? "🔴 まだ付いている" : "外れた")}");
                if (_testBench)
                    Plugin.Log.LogWarning($"{Tag}試し bench: Debug.LogException を1フレームに{BenchPerFrame}回（同じ例外）・各{BenchFrames}フレーム。"
                        + $"例外なし 投げる所 {Avg(_benchMs[0], _benchN[0]):F2} ms（フレームの間 {Avg(_benchDt[0], _benchN[0]):F1} ms）"
                        + $"／間引きなし {Avg(_benchMs[1], _benchN[1]):F2} ms（フレームの間 {Avg(_benchDt[1], _benchN[1]):F1} ms）"
                        + $"／間引きあり {Avg(_benchMs[2], _benchN[2]):F2} ms（フレームの間 {Avg(_benchDt[2], _benchN[2]):F1} ms）");
                Report(now);
                Plugin.Log.LogWarning($"{Tag}ERRORGUARD_TEST_END");
                return;
            }

            if (_testBench && _benchFrame < BenchFrames * 3)
            {
                int phase = _benchFrame / BenchFrames;   // 0=例外なし 1=間引きなし 2=間引きあり
                Bypass = phase == 1;
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < BenchPerFrame; i++)
                {
                    try { if (phase > 0) ThrowBench(); }
                    catch (Exception e) { Debug.LogException(e); }
                }
                sw.Stop();
                Bypass = false;
                double dt = Time.unscaledDeltaTime * 1000.0;
                if (_benchFrame % BenchFrames > 1)   // 切り替えの直後の2フレームは数えない（前の区間の重さが乗る）
                {
                    _benchMs[phase] += sw.Elapsed.TotalMilliseconds; _benchDt[phase] += dt; _benchN[phase]++;
                }
                _benchFrame++;
            }
            if (_testLogError) Debug.LogError("[ErrorGuard 試し] 毎フレーム同じエラー（Debug.LogError）");
            if (_testBepInEx) Plugin.Log.LogError("[ErrorGuard 試し] 毎フレーム同じエラー（BepInEx）");
            if (_testUnity) throw new InvalidOperationException("ErrorGuard の試し: 毎フレーム同じ例外（Unity が捕まえる）");
        }

        private static double Avg(double sum, int n) => n > 0 ? sum / n : 0;

        private static void ThrowBench() { throw new InvalidOperationException("ErrorGuard の試し: bench"); }
    }

    internal static class ErrorGuardTestPatch
    {
        internal static void Postfix()
        {
            ErrorGuard.TestPatchThrows++;
            throw new InvalidOperationException("ErrorGuard の試し: Everheim の差し込みからわざと投げた");
        }
    }

    internal sealed class ErrorGuardRunner : MonoBehaviour
    {
        private void Update()
        {
            try { ErrorGuard.Tick(); }
            catch (Exception) { }
            ErrorGuard.TestTick();
        }
    }
}
