using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using BepInEx.Logging;

namespace Everheim.Preloader
{
    /// <summary>
    /// 🔴 **計測専用**。どの mod の読み込みに何秒かかったかを名指しする。
    ///
    /// なぜ要るのか（2026-09-14 実測）:
    ///   起動に **89秒**かかっており、そのうち **82秒が「68個の mod の Awake」**の区間だった
    ///   （`valheim.exe` 17:34:00 → ローカライズ 17:34:06 → Steam 初期化 17:35:28）。
    ///   🔴 **しかしどの mod が重いかは分からなかった。**
    ///   BepInEx の `LogOutput.log` は**既定でタイムスタンプを付けない**ので、
    ///   行ごとの所要時間が測れない（時刻が付くのは `Unity Log` 経由の行だけ）。
    ///
    ///   作者の見立て「一つ一つの mod のロードの始まりと終わりが長い」は方向として正しいが、
    ///   **68個をまとめる案は採れない**（他人の mod のソース取り込みになるうえ、
    ///   遅いのは読み込みそのものではなく `Awake` の中身なので、まとめても時間は減らない）。
    ///   ⇒ **重い mod を名指しして、そこだけ手当てする**しかない。そのための計測。
    ///
    /// 仕組み:
    ///   `Everheim.Preloader` は Chainloader より**先に**走るので、ここで
    ///   `BepInEx.Logging.Logger.Listeners` に自分を挿すと、
    ///   **以後すべての mod のログを横取りできる**。各 mod は Awake で必ず何か出すので、
    ///   「ログの発信元が切り替わった時刻の差」がその mod の所要時間の近似になる。
    ///   `Chainloader startup complete` を検出した時点で集計を吐き、以後は何もしない。
    ///
    /// 🔴 **読むだけ。何も書き換えない。** IL も触らないので、
    ///   [V-102追記] の「Harmony の曖昧一致」のような副作用は原理的に起きない。
    /// 🔴 **近似であることを承知で使う**: ログを一度も出さない mod は測れず、
    ///   その分は「次にログを出した mod」の時間に混ざる。
    ///   だから結果は「犯人の当たりを付ける」ために使い、**断定には使わない。**
    ///
    /// 🔴 これは使命②「空白期間の応急処置」。**重い mod を特定したら、このファイルごと退役させる。**
    /// </summary>
    public sealed class LoadTiming : ILogListener, IDisposable
    {
        /// <summary>これより長くかかった発信元だけを結果に出す（ミリ秒）。</summary>
        private const double NoticeMs = 300.0;

        private static readonly ManualLogSource Log =
            Logger.CreateLogSource("Everheim.Timing");

        private static bool _installed;

        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private readonly Dictionary<string, double> _total = new Dictionary<string, double>();
        private readonly List<string> _order = new List<string>();
        private string _current;
        private double _currentStartMs;
        private bool _reported;

        /// <summary>Patcher から1回だけ呼ぶ。</summary>
        public static void Install()
        {
            if (_installed)
            {
                return;
            }
            _installed = true;
            try
            {
                Logger.Listeners.Add(new LoadTiming());
                Log.LogInfo("読み込み時間の計測を開始した（結果は Chainloader 完了時に出る）");
            }
            catch (Exception e)
            {
                Log.LogWarning("計測を始められなかった: " + e.Message);
            }
        }

        public void LogEvent(object sender, LogEventArgs args)
        {
            if (_reported || args == null)
            {
                return;
            }

            try
            {
                double now = _sw.Elapsed.TotalMilliseconds;
                string src = args.Source != null ? args.Source.SourceName : "(不明)";

                // 発信元が切り替わった ＝ 前の発信元の仕事が終わったとみなす
                if (_current == null)
                {
                    _current = src;
                    _currentStartMs = now;
                }
                else if (src != _current)
                {
                    Accumulate(_current, now - _currentStartMs);
                    _current = src;
                    _currentStartMs = now;
                }

                // Chainloader が終わったら1回だけ吐く
                if (!_reported && IsChainloaderDone(args))
                {
                    Accumulate(_current, now - _currentStartMs);
                    _reported = true;
                    Report(now);
                }
            }
            catch (Exception)
            {
                // 🔴 計測が本体を巻き込んで落とすことだけは避ける。
            }
        }

        private static bool IsChainloaderDone(LogEventArgs args)
        {
            if (args.Data == null)
            {
                return false;
            }
            string s = args.Data.ToString();
            return s != null && s.IndexOf("Chainloader startup complete", StringComparison.Ordinal) >= 0;
        }

        private void Accumulate(string src, double ms)
        {
            if (string.IsNullOrEmpty(src) || ms <= 0)
            {
                return;
            }
            if (!_total.ContainsKey(src))
            {
                _total[src] = 0;
                _order.Add(src);
            }
            _total[src] += ms;
        }

        private void Report(double totalMs)
        {
            var list = new List<KeyValuePair<string, double>>(_total);
            list.Sort(delegate (KeyValuePair<string, double> a, KeyValuePair<string, double> b)
            {
                return b.Value.CompareTo(a.Value);
            });

            var sb = new StringBuilder();
            sb.Append("読み込みにかかった時間（Preloader が計測を始めてから Chainloader 完了まで ")
              .Append((totalMs / 1000.0).ToString("0.0")).Append(" 秒）\n");
            sb.Append("  🔴 これは「ログの発信元が切り替わった間隔」の合計で、**近似**。\n");
            sb.Append("     ログを一度も出さない mod は測れず、その分は次の発信元に混ざる。\n");
            sb.Append("  ── ").Append(NoticeMs.ToString("0")).Append("ms 以上かかった発信元 ──\n");

            int shown = 0;
            foreach (KeyValuePair<string, double> kv in list)
            {
                if (kv.Value < NoticeMs)
                {
                    break;
                }
                shown++;
                sb.Append("    ")
                  .Append((kv.Value / 1000.0).ToString("0.00").PadLeft(7)).Append(" 秒  ")
                  .Append(kv.Key).Append('\n');
            }
            if (shown == 0)
            {
                sb.Append("    該当なし（どの発信元も ").Append(NoticeMs.ToString("0")).Append("ms 未満）\n");
            }
            sb.Append("  ── 発信元は全部で ").Append(_total.Count).Append(" 種類 ──");

            Log.LogInfo(sb.ToString());
        }

        public void Dispose()
        {
        }
    }
}
