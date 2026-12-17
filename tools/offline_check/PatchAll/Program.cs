// Everheim.dll の [HarmonyPatch] クラスを1つずつ当てて OK/NG を数える（起動しない試験）。
// 使い方: PatchAll.exe [--cfg <evar.everheim.cfg の写し>] [--value] <Everheim.dll> <探す dir>...
//   --cfg   : cfg を写しから読み、Everheim の Bind(ConfigFile) を全部呼ぶ（写しは書き換わる。本物を渡さない）
//   --value : 差し込みの後に値の試験（ValueCheck）を流す。--cfg が要る
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection; using HarmonyLib;
static class P {
  static string[] Dirs;
  static int Main(string[] a){
    string cfgCopy = null, others = null, mapPath = null, serverKeys = null; bool value = false;
    while (a.Length > 0 && a[0].StartsWith("--")){
      if (a[0] == "--cfg"){ cfgCopy = a[1]; a = a.Skip(2).ToArray(); }
      else if (a[0] == "--value"){ value = true; a = a.Skip(1).ToArray(); }
      else if (a[0] == "--others"){ others = a[1]; a = a.Skip(2).ToArray(); }
      else if (a[0] == "--server-keys"){ serverKeys = a[1]; a = a.Skip(2).ToArray(); }
      else if (a[0] == "--map"){ mapPath = a[1]; a = a.Skip(2).ToArray(); }
      else if (a[0] == "--reviewed"){ Others.ReviewedPath = a[1]; a = a.Skip(2).ToArray(); }
      else if (a[0] == "--order"){ Others.Order = File.ReadAllLines(a[1]).Where(x => x.Length > 0).ToList(); a = a.Skip(2).ToArray(); }
      else if (a[0] == "--as-priority"){ var kv = a[1].Split('='); Others.AsPriority[kv[0]] = int.Parse(kv[1]); a = a.Skip(2).ToArray(); }
      else { System.Console.WriteLine("unknown option " + a[0]); return 2; }
    }
    Dirs = a.Skip(1).ToArray();
    if (others != null) Dirs = Dirs.Concat(Directory.GetDirectories(others, "*", SearchOption.AllDirectories).Prepend(others)).ToArray();
    AppDomain.CurrentDomain.AssemblyResolve += (s,e)=>{
      var n = new AssemblyName(e.Name).Name + ".dll";
      foreach (var d in Dirs){ var p = Path.Combine(d,n); if (File.Exists(p)) return Assembly.LoadFrom(p); }
      return null; };
    System.Console.WriteLine("runtime: " + (Type.GetType("Mono.Runtime") != null ? "Mono " + Type.GetType("Mono.Runtime").GetMethod("GetDisplayName", BindingFlags.NonPublic|BindingFlags.Static)?.Invoke(null,null) : "CLR " + Environment.Version));
    if (Type.GetType("Mono.Runtime") != null && Environment.GetEnvironmentVariable("OFFLINE_NO_STUBS") == null){
      var managed = Dirs.FirstOrDefault(d => File.Exists(Path.Combine(d, "UnityEngine.CoreModule.dll")));
      if (managed != null) System.Console.WriteLine("unity icall stubs: " + UnityStubs.Register(managed));
    }
    var asm = Assembly.LoadFrom(a[0]);
    Type[] types; try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException ex){ types = ex.Types.Where(t=>t!=null).ToArray(); System.Console.WriteLine("TypeLoad issues: "+ex.LoaderExceptions.Length+" first: "+ex.LoaderExceptions[0]?.Message); }
    System.Console.WriteLine("log sources filled: " + Logs.Fill(types));
    if (cfgCopy != null) ValueCheck.BindAll(types, cfgCopy);
    if (serverKeys != null){ if (ValueCheck.Cfg == null){ System.Console.WriteLine("--server-keys には --cfg が要る"); return 2; } ServerKeys.Write(asm, ValueCheck.Cfg, serverKeys); }
    if (others != null && Others.Order != null) Others.PatchAll(others, asm, true);   // 実物で Everheim より先に読まれる mod を先に当てる
    var h = new Harmony("everheim.offline");
    int ok=0, ng=0, methods=0, skipped=0, needsEngine=0;
    var why = new Dictionary<string,int>();
    foreach (var t in types){
      bool isPatch;
      try { isPatch = t.GetCustomAttributesData().Any(c=>c.AttributeType.Name=="HarmonyPatch"); }
      catch (Exception ex){ skipped++; System.Console.WriteLine("SKIP "+t.FullName+": "+ex.GetType().Name); continue; }
      if (!isPatch) continue;
      try { var r = h.CreateClassProcessor(t).Patch(); ok++; methods += r?.Count ?? 0; }
      catch (Exception ex){
        var m = ex; while (m.InnerException != null) m = m.InnerException;
        // 当てる先の「他人の mod の型」の初期化が、Unity 本体（GameObject など）を要して落ちたものは、ここでは試せない。
        //   本物ではその mod の Awake の後に初期化済みなので、NG ではなく「起動しないと試せない」に分ける（Jotunn の AssetManager・2026-11-25 Q-49）。
        //   Everheim 自身の型の初期化や、Unity を経ない落ち方は今までどおり NG。
        var tie = Chain(ex).OfType<TypeInitializationException>().FirstOrDefault();
        var tieType = tie != null ? AppDomain.CurrentDomain.GetAssemblies().Select(x => { try { return x.GetType(tie.TypeName, false); } catch { return null; } }).FirstOrDefault(x => x != null) : null;
        if (tieType != null && tieType.Assembly != asm && (Chain(ex).Last().StackTrace ?? "").Contains("UnityEngine.")){
          needsEngine++;
          System.Console.WriteLine("ENGINE "+t.FullName+": 当てる先 "+tie.TypeName+" の初期化が Unity 本体を要する（"+m.GetType().Name+"）＝起動しないと試せない");
          if (Environment.GetEnvironmentVariable("OFFLINE_TRACE") != null) System.Console.WriteLine(ex.ToString());
          continue;
        }
        ng++;
        var first = m.Message.Split('\n')[0];
        System.Console.WriteLine("NG "+t.FullName+": "+m.GetType().Name+": "+first);
        if (Environment.GetEnvironmentVariable("OFFLINE_TRACE") != null) System.Console.WriteLine(ex.ToString());
        var key = m.GetType().Name+": "+(first.Length>90?first.Substring(0,90):first);
        why[key] = why.TryGetValue(key, out var c) ? c+1 : 1;
      }
    }
    System.Console.WriteLine("--- NG by cause ---");
    foreach (var kv in why.OrderByDescending(k=>k.Value)) System.Console.WriteLine($"{kv.Value,5}  {kv.Key}");
    System.Console.WriteLine(Logs.Summary);
    System.Console.WriteLine($"classes OK={ok} NG={ng} 起動しないと試せない={needsEngine} patchedMethods={methods} skippedTypes={skipped}");
    int lateNg = 0;
    if (others != null){ Others.PatchAll(others, asm, Others.Order != null ? (bool?)false : null); lateNg = LatePass(asm, h, types); Others.Map(asm, mapPath); }
    int rc = ng + lateNg;
    if (value) rc += ValueCheck.Run(h, asm);
    return rc;
  }

  static IEnumerable<Exception> Chain(Exception e){ for (; e != null; e = e.InnerException) yield return e; }

  // 実物のメニュー画面と同じ「後から当てる」（Everheim_LatePatchAll.Postfix）を、他人の mod を全部当てた後に本物のまま呼ぶ（2026-11-25）。
  // それまでは Everheim を先に当てるだけで、他人の mod の型に当てる差し込み（Prepare で相手を探す物）は一度も試されていなかった。
  // 出す行: late: 後から当てた=N（名前）／ late: まだ当たっていない Prepare 持ち=M（名前）＝相手の mod が無いか、探す名前が違う
  static HashSet<Type> Owned(Harmony h){
    var s = new HashSet<Type>();
    foreach (var m in Harmony.GetAllPatchedMethods()){
      var info = Harmony.GetPatchInfo(m); if (info == null) continue;
      foreach (var p in info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers))
        if (p.owner == h.Id && p.PatchMethod?.DeclaringType != null) s.Add(p.PatchMethod.DeclaringType);
    }
    return s;
  }
  static int LatePass(Assembly asm, Harmony h, Type[] types){
    var late = asm.GetType("Everheim.Everheim_LatePatchAll"); var plugin = asm.GetType("Everheim.Plugin");
    if (late == null || plugin == null){ System.Console.WriteLine("late: Everheim_LatePatchAll が無い（飛ばす）"); return 0; }
    AccessTools.Field(plugin, "HarmonyInstance").SetValue(null, h);
    var before = Owned(h);
    try { AccessTools.Method(late, "Postfix").Invoke(null, null); }
    catch (Exception e){ System.Console.WriteLine("late NG 本物の後から当てるが落ちた: " + (e.InnerException ?? e).Message); return 1; }
    var after = Owned(h);
    var added = after.Where(t => !before.Contains(t)).Select(t => t.Name).OrderBy(x => x).ToList();
    var still = types.Where(t => t != null && !after.Contains(t) && AccessTools.DeclaredMethod(t, "Prepare") != null
                                 && t.GetCustomAttributesData().Any(c => c.AttributeType.Name == "HarmonyPatch"))
                     .Select(t => t.Name).OrderBy(x => x).ToList();
    System.Console.WriteLine($"late: 後から当てた={added.Count}" + (added.Count > 0 ? "（" + string.Join(", ", added) + "）" : ""));
    System.Console.WriteLine($"late: まだ当たっていない Prepare 持ち={still.Count}" + (still.Count > 0 ? "（" + string.Join(", ", still) + "）" : ""));
    return 0;   // 当たらない物には相手の mod が入っていない物もあるので、数は知らせるだけ
  }
}
