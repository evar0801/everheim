// BepInEx のロガーを Plugin.Awake を通さずに用意する。null のままだと Transpiler の中の Log 呼び出しで落ちる（試験の誤検知）。
// 警告とエラーは "LOG" の行で標準出力へ。OFFLINE_LOG_ALL があれば Info も出す。
using System; using System.Reflection; using BepInEx.Logging;
static class Logs {
  sealed class Out : ILogListener {
    public static int Warn, Err, Info;
    static readonly bool All = Environment.GetEnvironmentVariable("OFFLINE_LOG_ALL") != null;
    public void LogEvent(object sender, LogEventArgs e){
      if ((e.Level & (LogLevel.Error|LogLevel.Fatal)) != 0) Err++;
      else if ((e.Level & LogLevel.Warning) != 0) Warn++;
      else Info++;
      if (All || (e.Level & (LogLevel.Error|LogLevel.Fatal|LogLevel.Warning)) != 0)
        System.Console.WriteLine("LOG " + e.Level + " [" + e.Source.SourceName + "] " + e.Data);
      if (Environment.GetEnvironmentVariable("OFFLINE_TRACE") != null && (e.Level & LogLevel.Error) != 0) System.Console.WriteLine(Environment.StackTrace);
    }
    public void Dispose(){}
  }
  public static int Fill(Type[] types){
    BepInEx.Logging.Logger.Listeners.Add(new Out());
    int n = 0;
    foreach (var t in types){
      FieldInfo[] fs; try { fs = t.GetFields(BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic); } catch { continue; }
      foreach (var f in fs){
        try { if (f.FieldType != typeof(ManualLogSource) || f.IsLiteral) continue; if (f.GetValue(null) == null){ f.SetValue(null, BepInEx.Logging.Logger.CreateLogSource(t.Name)); n++; } } catch {}
      }
    }
    return n;
  }
  public static string Summary => $"log warn={Out.Warn} error={Out.Err} info={Out.Info}";
}
