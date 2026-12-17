// 他人の mod の差し込みも同じ Mono の上で当て、Everheim が差し込むメソッドごとに、ほかの差し込みを並べる（ぶつかり地図）。
// 当て方は2つ: ①[HarmonyPatch] 属性のクラス（PatchAll と同じ）②静的コンストラクタの中で Harmony.Patch を呼ぶ型（ItemManager など）の
//   静的コンストラクタを走らせる。Awake などそれ以外の場所で手で当てる分は当てず、「手で当てる（未対応）」として数える。
// 印（知らせるだけ。終了コードには足さない）:
//   SAME  … Everheim と同じ種類（前置き／後置き）・同じ優先度で、同じ ref 引数（__result など）を書き換えうる別の持ち主。
//           前後は読み込み順で決まり、後に走った方が上書きする（P-171 の型）
//   AFTER … 同じ ref 引数を書き換えうる別の持ち主が、Everheim より低い優先度＝必ず後に走る（読み込み順に関係なく上書きしうる）
//   SKIP? … Everheim が Transpiler を当てたメソッドに、別の持ち主の bool を返す前置きがある（false で元の処理＝書き換えた本体ごと飛ぶ）。
//           HarmonyX は false でも他の前置き・後置きは止めない（0Harmony の HarmonyManipulator.WritePrefixes を読んで確かめた）ので、前置き・後置きには付けない
//   TRANS … Everheim と別の持ち主の Transpiler が同じメソッドに重なる
//   参考の数（印にしない）: 同じ種類・同じ優先度だが ref 引数が重ならないもの
// 優先度の読み替え（負の対照用）: --as-priority <Everheim のクラス名>=<値> で、そのクラスの差し込みの優先度を読み替えて判定する。
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection; using System.Runtime.CompilerServices; using System.Text; using HarmonyLib;
static class Others {
  public static Dictionary<string,int> AsPriority = new Dictionary<string,int>();
  // 読み終えた印の台帳（2026-11-23）。1行＝「メソッド	種類	持ち主	差し込み	印	判定	理由」。
  // 印まで同じ行だけを「読み終え」とする（優先度が変わって印が変わったら、また新しい印として出る）。
  public static string ReviewedPath;
  static Dictionary<string,string> Reviewed;
  // 地図の書き出しは知らせるだけなので、書けなくても落とさない（2026-11-23）。
  //   別のセッションや画面が同じファイルを開いていると Sharing violation の例外になり、受け止めないと Mono がプロセスごと終了コード 1 で閉じて、
  //   値の試験も走らず、関所には理由の行が見えなかった（P-195 の起動の台本の1回目）。
  static void SafeWrite(string path, Action write){
    for (int i = 1; ; i++){
      try { write(); return; }
      catch (IOException ex){
        if (i >= 5){ System.Console.WriteLine($"map: 🟡 書けなかった（知らせるだけ・値の試験は続ける）: {path}: {ex.Message}"); return; }
        System.Threading.Thread.Sleep(1000);
      }
    }
  }
  static void LoadReviewed(){
    Reviewed = new Dictionary<string,string>();
    if (ReviewedPath == null || !File.Exists(ReviewedPath)) return;
    foreach (var line in File.ReadAllLines(ReviewedPath, Encoding.UTF8)){
      if (line.Length == 0 || line.StartsWith("#")) continue;
      var c = line.Split('	'); if (c.Length < 6) continue;
      Reviewed[string.Join("	", c.Take(5))] = c[5];
    }
  }
  static readonly Dictionary<Assembly,string> ModOf = new Dictionary<Assembly,string>();
  static readonly List<string> Manual = new List<string>(), NgList = new List<string>();

  // 指定の plugins の下の dll を全部読み、差し込みを当てる。読めた mod の数などを1行で出す
  // 読み込み順（2026-11-23）: ゲームのログの「Loading [..] (GUID)」の順。Everheim はローダー（evar.everheim.loader）の位置で当たる。
  //   同じ優先度の差し込みは先に当てた方が先に走るので、Everheim より先に読まれる mod は Everheim より先に当てないと、実物と順が逆になる。
  public static List<string> Order;
  static string GuidOf(string path){
    try {
      using (var ad = Mono.Cecil.AssemblyDefinition.ReadAssembly(path))
        foreach (var ty in ad.MainModule.Types)
          foreach (var ca in ty.CustomAttributes)
            if (ca.AttributeType.Name == "BepInPlugin" && ca.ConstructorArguments.Count > 0) return ca.ConstructorArguments[0].Value as string;
    } catch {}
    return null;
  }
  public static bool IsBefore(string guid){
    if (Order == null || guid == null) return false;
    int me = Order.IndexOf("evar.everheim.loader"), i = Order.IndexOf(guid);
    return me >= 0 && i >= 0 && i < me;
  }
  // group: null＝全部（順の情報なし）、true＝Everheim より先に読まれる mod だけ、false＝それ以外
  public static void PatchAll(string pluginsDir, Assembly everheim, bool? group = null){
    ModOf[everheim] = "Everheim";
    // 本物では BepInEx の Chainloader はどの mod よりも先に初期化される。ここで先に走らせないと、ServerSync が ConfigEntryBase の保存に
    //   差し込んだ後で Chainloader の初期化（設定の保存）が初めて起き、ServerSync.VersionCheck の初期化が落ちて、Jotunn の AssetManager・
    //   ExtraSlots の互換の差し込みまで巻き添えで NG になっていた（誤報・2026-11-25 Q-49）。
    try { System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(BepInEx.Bootstrap.Chainloader).TypeHandle); System.Console.WriteLine("others: Chainloader を先に初期化した"); }
    catch (Exception ex){ System.Console.WriteLine("others: Chainloader の初期化が落ちた: " + Inner(ex).GetType().Name + ": " + Short(Inner(ex).Message)); }
    System.Console.WriteLine("others: 当てる組 = " + (group == null ? "全部（読み込み順の情報なし・名前の順）" : group.Value ? "Everheim より先に読まれる mod" : "Everheim より後に読まれる mod"));
    var dlls = Directory.GetFiles(pluginsDir, "*.dll", SearchOption.AllDirectories)
      .Where(p => !p.Replace('/', '\\').Contains("\\Everheim.Loader\\")).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
    int modsWithPatches = 0, classOk = 0, classNg = 0, cctorOk = 0, cctorNg = 0, notLoaded = 0;
    var manual = Manual; var why = new Dictionary<string,int>();
    foreach (var path in dlls){
      var mod = Path.GetFileName(Path.GetDirectoryName(path)) + "/" + Path.GetFileNameWithoutExtension(path);
      Assembly asm; Type[] types;
      // 組で分けるときは、読み込む前にメタデータだけで GUID を見る。読み込むと TypeByName に見えてしまい、
      //   実物では Everheim の時点でまだ無い型（例 Quickstep.Quickstep）が見えて、Everheim の当て方が実物と変わる（2026-11-23 に踏んだ）。
      if (group.HasValue && IsBefore(GuidOf(path)) != group.Value) continue;
      try { asm = Assembly.LoadFrom(path); } catch (Exception ex){ notLoaded++; Count(why, "読めない: " + ex.GetType().Name); continue; }
      if (asm == everheim) continue;
      ModOf[asm] = mod;
      try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException ex){ types = ex.Types.Where(t => t != null).ToArray(); }
      catch (Exception ex){ notLoaded++; Count(why, "型が読めない: " + ex.GetType().Name); continue; }
      RegisterPluginInfos(path, types);
      SetJotunnInstance(asm);
      var h = new Harmony("offline.other." + mod);
      bool any = false;
      foreach (var t in types){
        bool isPatch;
        try { isPatch = t.GetCustomAttributesData().Any(c => c.AttributeType.Name == "HarmonyPatch"); } catch { continue; }
        if (!isPatch) continue;
        any = true;
        try { h.CreateClassProcessor(t).Patch(); classOk++; }
        catch (Exception ex){ classNg++; var m = Inner(ex); Count(why, "クラス: " + m.GetType().Name + ": " + Short(m.Message)); NgList.Add(mod + " " + t.FullName + ": " + Short(m.Message)); Trace(mod + " " + t.FullName, ex); }
      }
      foreach (var t in types){
        foreach (var mb in Methods(t)){
          int kind = CallsHarmonyPatch(mb);
          if (kind != 2) continue;   // PatchAll だけなら属性のクラスで当て済み
          any = true;
          if (mb.Name == ".cctor"){   // Mono では IsConstructor が当てにならないので名前で見る
            try { RuntimeHelpers.RunClassConstructor(t.TypeHandle); cctorOk++; }
            catch (Exception ex){ cctorNg++; var m = Inner(ex); Count(why, "静的コンストラクタ: " + m.GetType().Name + ": " + Short(m.Message)); NgList.Add(mod + " " + t.FullName + "..cctor: " + Short(m.Message)); Trace(mod + " " + t.FullName + "..cctor", ex); }
          } else manual.Add(mod + " " + t.Name + "." + mb.Name);
        }
      }
      if (any) modsWithPatches++;
    }
    System.Console.WriteLine($"others: PluginInfos に並べた={pluginInfos}（本物の Chainloader と同じく当てる前に）");
    System.Console.WriteLine($"others: dll={dlls.Count} 読めない={notLoaded} 差し込みを持つ={modsWithPatches} クラス OK={classOk} NG={classNg} 静的コンストラクタ OK={cctorOk} NG={cctorNg} 手で当てる（未対応）={manual.Count}");
    foreach (var kv in why.OrderByDescending(k => k.Value)) System.Console.WriteLine($"others NG {kv.Value,4}  {kv.Key}");
    foreach (var s in NgList) System.Console.WriteLine("others NG " + s);
  }

  // Everheim が差し込むメソッドごとに、全部の差し込みを並べて印を付ける。印の数を返す
  public static int Map(Assembly everheim, string mapPath){
    var sb = new StringBuilder();
    sb.AppendLine("# 差し込みのぶつかり地図（offline_check が生成・手で書き換えない）");
    sb.AppendLine();
    sb.AppendLine("| 印 | メソッド | 種類 | 持ち主 | 優先度 | 差し込み |");
    sb.AppendLine("|---|---|---|---|---|---|");
    int methods = 0, shared = 0; var marks = new Dictionary<string,int>{{"SAME",0},{"AFTER",0},{"SKIP?",0},{"TRANS",0}}; var loose = new HashSet<Patch>();
    var flagged = new List<string>(); var newRows = new List<string>(); int reviewedMarks = 0; LoadReviewed();
    if (Environment.GetEnvironmentVariable("OFFLINE_FAKE_TRANS") == "1") FakeTrans.Apply();   // 知らせが鳴るかの試験（下の FakeTrans）
    var transTargets = new List<MethodBase>();
    foreach (var target in Harmony.GetAllPatchedMethods().ToList()){
      var info = Harmony.GetPatchInfo(target); if (info == null) continue;
      var all = new List<(string kind, Patch p)>();
      foreach (var p in info.Prefixes) all.Add(("Prefix", p));
      foreach (var p in info.Postfixes) all.Add(("Postfix", p));
      foreach (var p in info.Transpilers) all.Add(("Transpiler", p));
      foreach (var p in info.Finalizers) all.Add(("Finalizer", p));
      var mine = all.Where(x => Owner(x.p) == "Everheim").ToList();
      if (mine.Count == 0) continue;
      methods++;
      var others = all.Where(x => Owner(x.p) != "Everheim").ToList();
      if (others.Count == 0) continue;
      shared++;
      var name = target.DeclaringType?.Name + "." + target.Name;
      if (mine.Any(e => e.kind == "Transpiler") && others.Any(o => o.kind == "Transpiler")) transTargets.Add(target);
      var lineMarks = new Dictionary<Patch,List<string>>();
      foreach (var e in mine){
        int ep = Prio(e.p);
        foreach (var o in others){
          if ((e.kind == "Prefix" || e.kind == "Postfix") && o.kind == e.kind){
            bool overlap = RefArgs(e.p).Overlaps(RefArgs(o.p));
            if (Prio(o.p) == ep){ if (overlap) Add(lineMarks, o.p, "SAME"); else loose.Add(o.p); }
            else if (Prio(o.p) < ep && overlap) Add(lineMarks, o.p, "AFTER");
          }
          if (e.kind == "Transpiler" && o.kind == "Transpiler") Add(lineMarks, o.p, "TRANS");
          if (e.kind == "Transpiler" && o.kind == "Prefix" && o.p.PatchMethod.ReturnType == typeof(bool)) Add(lineMarks, o.p, "SKIP?");
        }
      }
      foreach (var x in all.OrderBy(x => x.kind).ThenByDescending(x => Prio(x.p)).ThenBy(x => x.p.index)){
        var mk = lineMarks.TryGetValue(x.p, out var l) ? string.Join(" ", l.Distinct()) : "";
        foreach (var k in (l ?? new List<string>()).Distinct()) marks[k]++;
        var pname = $"{x.p.PatchMethod.DeclaringType?.Name}.{x.p.PatchMethod.Name}";
        string verdict = null;
        bool done = mk != "" && Reviewed.TryGetValue($"{name}	{x.kind}	{Owner(x.p)}	{pname}	{mk}", out verdict);
        if (done) reviewedMarks++;
        else if (mk != "") newRows.Add($"{name}	{x.kind}	{Owner(x.p)}	{pname}	{mk}		");
        var row = $"| {mk}{(done ? " ✓" + verdict : "")} | {name} | {x.kind} | {Owner(x.p)} | {Prio(x.p)} | {pname} |";
        sb.AppendLine(row);
        if (mk != "" && !done) flagged.Add($"MARK {mk,-10} {name} {x.kind} {Owner(x.p)} prio={Prio(x.p)} ({x.p.PatchMethod.DeclaringType?.Name}.{x.p.PatchMethod.Name}) vs Everheim " +
          string.Join(",", mine.Where(e => e.kind == x.kind || (x.kind == "Prefix" && e.kind == "Transpiler")).Select(e => e.kind + "@" + Prio(e.p) + ":" + e.p.PatchMethod.DeclaringType?.Name)));
      }
    }
    if (Environment.GetEnvironmentVariable("OFFLINE_MARKS_QUIET") == null) foreach (var f in flagged) System.Console.WriteLine(f);
    System.Console.WriteLine($"map: Everheim のメソッド={methods} 他の mod と共有={shared} SAME={marks["SAME"]} AFTER={marks["AFTER"]} SKIP?={marks["SKIP?"]} TRANS={marks["TRANS"]} 同順位（ref が重ならない・参考）={loose.Count}" + (mapPath != null ? " → " + mapPath : ""));
    System.Console.WriteLine($"map: 新しい印={newRows.Count}（読み終え={reviewedMarks}・台帳 {(ReviewedPath ?? "なし")}）");
    if (mapPath != null){
      var np = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(mapPath)), "conflicts_new.tsv");
      SafeWrite(np, () => File.WriteAllLines(np, new[]{ "# 新しい印（読み終えたら 判定・理由 を埋めて conflicts_reviewed.tsv へ写す）。列: メソッド 種類 持ち主 差し込み 印 判定 理由" }.Concat(newRows), new UTF8Encoding(false)));
    }
    TransEffects(transTargets, sb);
    sb.AppendLine();
    sb.AppendLine("## 当てられなかった差し込み（地図に載っていない）");
    sb.AppendLine();
    foreach (var x in NgList) sb.AppendLine("- NG " + x);
    foreach (var x in Manual.Distinct()) sb.AppendLine("- 手で当てる（静的コンストラクタの外・未対応） " + x);
    if (mapPath != null){ Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(mapPath))); SafeWrite(mapPath, () => File.WriteAllText(mapPath, sb.ToString(), new UTF8Encoding(false))); }
    return marks.Values.Sum();
  }

  // Transpiler の重なり: 実際に走る順（優先度の高い順・同じなら当てた順）に1つずつ足し、中身が変わったかを数える。
  // 何も変えなかった他人の Transpiler は「外れたかも」。元の中身にだけ当てて変わるなら「Everheim の書き換えで外れた」。
  static void TransEffects(List<MethodBase> targets, StringBuilder sb){
    sb.AppendLine(); sb.AppendLine("## Transpiler の重なり（実際の順で1つずつ足したときの変化）"); sb.AppendLine();
    sb.AppendLine("| メソッド | 順 | 持ち主 | 優先度 | Transpiler | 変えた命令の数 | 単独で元に当てたとき |"); sb.AppendLine("|---|---|---|---|---|---|---|");
    int none = 0, lost = 0, total = 0;
    foreach (var target in targets){
      var info = Harmony.GetPatchInfo(target);
      var order = info.Transpilers.OrderByDescending(p => p.priority).ThenBy(p => p.index).ToList();
      List<string> prev = null;
      for (int k = 0; k <= order.Count; k++){
        List<string> cur;
        try { cur = PatchProcessor.GetCurrentInstructions(target, k, null).Select(Repr).ToList(); }
        catch (Exception ex){ sb.AppendLine($"| {target.DeclaringType?.Name}.{target.Name} | {k} | - | - | 取り出せない: {Short(Inner(ex).Message)} | - | - |"); prev = null; continue; }
        if (k > 0 && prev != null){
          var p = order[k - 1]; var own = Owner(p); total++;
          int changed = Diff(prev, cur);
          string alone = "-";
          if (own != "Everheim" && changed == 0){
            none++;
            alone = Alone(target, p);
            if (alone.StartsWith("変わる")) lost++;
          }
          sb.AppendLine($"| {target.DeclaringType?.Name}.{target.Name} | {k} | {own} | {p.priority} | {p.PatchMethod.DeclaringType?.Name}.{p.PatchMethod.Name} | {changed} | {alone} |");
          if (own != "Everheim" && changed == 0) System.Console.WriteLine($"TRANS-NOOP {target.DeclaringType?.Name}.{target.Name} {own} {p.PatchMethod.DeclaringType?.Name}.{p.PatchMethod.Name} 単独で元に: {alone}");
        }
        prev = cur;
      }
    }
    System.Console.WriteLine($"trans: 重なるメソッド={targets.Count} Transpiler={total} 何も変えなかった他人の={none}（うち元にだけ当てると変わる＝Everheim の後で外れた={lost}）");
  }
  // その Transpiler だけを元の中身に当てたときに変わるか（引数は instructions・ILGenerator・MethodBase の並びに合わせて渡す）
  static string Alone(MethodBase target, Patch p){
    try {
      System.Reflection.Emit.ILGenerator gen; var orig = PatchProcessor.GetOriginalInstructions(target, out gen);
      var before = orig.Select(Repr).ToList();
      var m = p.PatchMethod; var args = m.GetParameters().Select(pa =>
        typeof(IEnumerable<CodeInstruction>).IsAssignableFrom(pa.ParameterType) ? (object)orig.Select(i => new CodeInstruction(i)).ToList() :
        typeof(System.Reflection.Emit.ILGenerator).IsAssignableFrom(pa.ParameterType) ? gen :
        typeof(MethodBase).IsAssignableFrom(pa.ParameterType) ? target : null).ToArray();
      var res = (IEnumerable<CodeInstruction>)m.Invoke(null, args);
      int c = Diff(before, res.Select(Repr).ToList());
      return c > 0 ? $"変わる（{c}）" : "変わらない（条件つきか、元から何もしない）";
    } catch (Exception ex){ return "試せない: " + Short(Inner(ex).Message); }
  }
  static string Repr(CodeInstruction i) => i.opcode.Name + " " + (i.operand is MemberInfo mi ? mi.DeclaringType?.Name + "::" + mi.Name : i.operand is System.Reflection.Emit.Label ? "label" : i.operand?.ToString() ?? "");
  static int Diff(List<string> a, List<string> b){
    int n = Math.Max(a.Count, b.Count), d = 0;
    for (int i = 0; i < n; i++) if (i >= a.Count || i >= b.Count || a[i] != b[i]) d++;
    return d;
  }

  // 差し込みが書き換えうる引数の名前（ref / out の引数。__result・__state 以外の元の引数名も含む）
  static HashSet<string> RefArgs(Patch p){
    var h = new HashSet<string>();
    foreach (var pa in p.PatchMethod.GetParameters()) if (pa.ParameterType.IsByRef && pa.Name != "__state") h.Add(pa.Name);
    return h;
  }

  static string Owner(Patch p){
    var a = p.PatchMethod.DeclaringType?.Assembly;
    return a != null && ModOf.TryGetValue(a, out var m) ? m : p.owner;
  }
  static int Prio(Patch p){
    var t = p.PatchMethod.DeclaringType;
    if (t != null && Owner(p) == "Everheim" && AsPriority.TryGetValue(t.Name, out var v)) return v;
    return p.priority;
  }
  static void Add(Dictionary<Patch,List<string>> d, Patch p, string m){ if (!d.TryGetValue(p, out var l)) d[p] = l = new List<string>(); l.Add(m); }
  static void Count(Dictionary<string,int> d, string k){ d[k] = d.TryGetValue(k, out var c) ? c + 1 : 1; }
  // 本物の Chainloader は、どの mod の Awake よりも先に全部の mod の PluginInfo を Chainloader.PluginInfos に並べる。
  //   ハーネスでは空のままなので、Jotunn の BepInExUtils.GetSourceModMetadata が Main.Instance（null）まで落ちて、
  //   AssetManager の静的コンストラクタが NullReference になり、そこへ当てる Everheim.KitRooms_JotunnIsReady が誤報の NG になっていた（2026-11-25 Q-49）。
  static int pluginInfos = 0;
  static void RegisterPluginInfos(string path, Type[] types){
    foreach (var t in types){
      BepInEx.BepInPlugin meta;
      try { meta = t.GetCustomAttributes(typeof(BepInEx.BepInPlugin), false).OfType<BepInEx.BepInPlugin>().FirstOrDefault(); } catch { continue; }
      if (meta == null || BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(meta.GUID)) continue;
      try {
        var pi = (BepInEx.PluginInfo)Activator.CreateInstance(typeof(BepInEx.PluginInfo), true);
        AccessTools.Property(typeof(BepInEx.PluginInfo), "Metadata").SetValue(pi, meta, null);
        AccessTools.Property(typeof(BepInEx.PluginInfo), "TypeName").SetValue(pi, t.FullName, null);
        AccessTools.Property(typeof(BepInEx.PluginInfo), "Location").SetValue(pi, path, null);
        BepInEx.Bootstrap.Chainloader.PluginInfos[meta.GUID] = pi; pluginInfos++;
      } catch (Exception ex){ System.Console.WriteLine("others: PluginInfo を並べられない " + t.FullName + ": " + Short(Inner(ex).Message)); }
    }
  }
  // 本物では Jotunn の Main.Awake が1行目で Main.Instance を置き、その後で AssetManager などの静的コンストラクタが走る。
  //   ハーネスは Awake を呼ばないので、Everheim が AssetManager.IsReady に当てた瞬間に初めて静的コンストラクタが走り、
  //   Main.LogInit → GetSourceModMetadata が呼び出し元（MonoMod）の PluginInfo を探せず Main.Instance（null）を引いて落ちていた（2026-11-25 Q-49）。
  //   本物と同じく、Jotunn を読んだ直後に Main.Instance と Info だけを置く（Unity の初期化はしない。その先は Program の ENGINE に分かれる）。
  static void SetJotunnInstance(Assembly asm){
    var main = asm.GetType("Jotunn.Main", false);
    if (main == null) return;
    try {
      var inst = AccessTools.Field(main, "Instance");
      if (inst == null || inst.GetValue(null) != null) return;
      var meta = main.GetCustomAttributes(typeof(BepInEx.BepInPlugin), false).OfType<BepInEx.BepInPlugin>().FirstOrDefault();
      BepInEx.PluginInfo pi = null;
      if (meta != null) BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(meta.GUID, out pi);
      object obj = System.Runtime.Serialization.FormatterServices.GetUninitializedObject(main);
      AccessTools.Field(typeof(BepInEx.BaseUnityPlugin), "<Info>k__BackingField").SetValue(obj, pi);
      inst.SetValue(null, obj);
      System.Console.WriteLine("others: Jotunn の Main.Instance を置いた（本物の Awake の1行目と同じ）" + (pi == null ? "・Info は無し" : ""));
    } catch (Exception ex){ System.Console.WriteLine("others: Jotunn の Main.Instance を置けない: " + Inner(ex).GetType().Name + ": " + Short(Inner(ex).Message)); }
  }
  static Exception Inner(Exception e){ while (e.InnerException != null) e = e.InnerException; return e; }
  static string Short(string s){ s = (s ?? "").Split('\n')[0]; return s.Length > 80 ? s.Substring(0, 80) : s; }
  static void Trace(string where, Exception ex){ if (Environment.GetEnvironmentVariable("OFFLINE_TRACE") != null) System.Console.WriteLine("TRACE " + where + "\n" + ex); }

  static IEnumerable<MethodBase> Methods(Type t){
    const BindingFlags F = BindingFlags.DeclaredOnly|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
    MethodBase[] ms, cs;
    try { ms = t.GetMethods(F); } catch { ms = new MethodBase[0]; }
    try { cs = t.GetConstructors(F); } catch { cs = new MethodBase[0]; }
    return ms.Concat(cs);
  }

  // IL を走査して Harmony.Patch / PatchAll への呼び出しがあるかを見る（call=0x28・callvirt=0x6F の後ろ4バイトのトークンを解く）
  // 戻り値: 0＝呼ばない 1＝PatchAll だけ 2＝Patch（手で当てる）を呼ぶ
  static int CallsHarmonyPatch(MethodBase mb){
    byte[] il; int found = 0;
    try { il = mb.GetMethodBody()?.GetILAsByteArray(); } catch { return 0; }
    if (il == null) return 0;
    for (int i = 0; i + 4 < il.Length; i++){
      if (il[i] != 0x28 && il[i] != 0x6F) continue;
      int tok = BitConverter.ToInt32(il, i + 1);
      if ((tok >> 24) != 0x0A && (tok >> 24) != 0x06) continue;
      try {
        var m = mb.Module.ResolveMethod(tok);
        if (m.DeclaringType?.FullName != "HarmonyLib.Harmony") continue;
        if (m.Name == "Patch") return 2;
        if (m.Name == "PatchAll" || m.Name == "CreateAndPatchAll") found = 1;
      } catch {}
    }
    return found;
  }
}

// 🔴 試験用（OFFLINE_FAKE_TRANS=1 のときだけ当てる・2026-11-23）: TRANS-NOOP の知らせが本当に鳴るかを見る偽物の Transpiler 2本。
//   Noop: 何も書き換えない → 「何も変えなかった」と出るはず。
//   Lost: Character.IsSwimming の呼び出しの前に nop を足す。Everheim の泳ぎの Transpiler（SwimHands_EquipItem・優先度 400）が
//         先にその呼び出しを自前の関数へ差し替えるので、後（優先度 Last）に当たる Lost は何も見つけられない。
//         元の命令列に単独で当てると変わる → 「Everheim の後で外れた」と出るはず。
static class FakeTrans {
  public static void Apply(){
    var t = AccessTools.Method(typeof(Humanoid), nameof(Humanoid.EquipItem));
    var h = new Harmony("offline.fake");
    h.Patch(t, transpiler: new HarmonyMethod(typeof(FakeTrans), nameof(Noop)){ priority = Priority.Normal });
    h.Patch(t, transpiler: new HarmonyMethod(typeof(FakeTrans), nameof(Lost)){ priority = Priority.Last });
    System.Console.WriteLine("fake: Humanoid.EquipItem に偽物の Transpiler を2本当てた（Noop・Lost）");
  }
  static IEnumerable<CodeInstruction> Noop(IEnumerable<CodeInstruction> ins) => ins;
  static IEnumerable<CodeInstruction> Lost(IEnumerable<CodeInstruction> ins){
    var isSwim = AccessTools.Method(typeof(Character), nameof(Character.IsSwimming));
    foreach (var i in ins){
      if (i.Calls(isSwim)) yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Nop);
      yield return i;
    }
  }
}
