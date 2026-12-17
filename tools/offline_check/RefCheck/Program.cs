// 参照の解決の点検（2026-11-23・DECISIONS を「参照の解決の点検」で Grep）
// dll の中のすべてのメソッド・フィールド・型の参照と、[HarmonyPatch(typeof(X), "名前")] の当たり先が、
// 今のゲームの dll で解決するかを Mono.Cecil で見る。V-500（1.0 で消えた PlayerProfile.m_itemCraftStats を読んでいた）の型。
//
//   RefCheck.exe --target <dll> [--target <dll>]... --plugins <dir> --search <dir>... [--json <path>]
//   --search は先に書いた方が勝つ（--first で 1.0 前の本体を先に読ませると、版の違いで解決しない参照が出る）
//   --target に付けた dll のうち、最初の1つ（--main）が「自分の mod」。終了コード: 2＝自分の mod に解決しない参照、1＝他人の mod だけ、0＝無し
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;

class Resolver : IAssemblyResolver
{
    readonly Dictionary<string, string> paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, AssemblyDefinition> cache = new Dictionary<string, AssemblyDefinition>(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, string> Origin = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public void AddDir(string dir, string origin, bool recursive)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var f in Directory.GetFiles(dir, "*.dll", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly))
        {
            var n = Path.GetFileNameWithoutExtension(f);
            if (!paths.ContainsKey(n)) { paths[n] = f; Origin[n] = origin; }
        }
    }
    public string PathOf(string name) => paths.TryGetValue(name, out var p) ? p : null;
    public AssemblyDefinition Resolve(AssemblyNameReference name) => Resolve(name, new ReaderParameters());
    public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
    {
        if (cache.TryGetValue(name.Name, out var a)) return a;
        var p = PathOf(name.Name);
        if (p == null) throw new AssemblyResolutionException(name);
        a = AssemblyDefinition.ReadAssembly(p, new ReaderParameters { AssemblyResolver = this });
        cache[name.Name] = a;
        return a;
    }
    public void Dispose() { foreach (var a in cache.Values) a.Dispose(); }
}

class Miss
{
    public string Dll, Kind, Asm, Target, Category;
    public SortedSet<string> From = new SortedSet<string>();
}

static class Program
{
    static Resolver R;
    static readonly Dictionary<string, Miss> misses = new Dictionary<string, Miss>();

    static string Scope(TypeReference t)
    {
        while (t is TypeSpecification ts) t = ts.ElementType;
        while (t.DeclaringType != null) t = t.DeclaringType;
        if (t.Scope is AssemblyNameReference an) return an.Name;
        if (t.Scope is ModuleDefinition md) return md.Assembly.Name.Name;
        return t.Scope?.Name ?? "?";
    }

    static void Add(string dll, string kind, string asm, string target, string from)
    {
        var key = dll + "|" + kind + "|" + target;
        if (!misses.TryGetValue(key, out var m))
        {
            string cat;
            var o = R.PathOf(asm) == null ? null : R.Origin[asm];
            if (o == null) cat = "依存先なし";          // 参照先の dll がどこにも無い（入っていない他の mod への任意の依存など）
            else if (o == "plugins") cat = "他のmod";
            else cat = "ゲーム";                         // ゲームの Managed・refs・BepInEx の core
            misses[key] = m = new Miss { Dll = dll, Kind = kind, Asm = asm, Target = target, Category = cat };
        }
        if (from != null) m.From.Add(from);
    }

    // 解決すれば true。依存先の dll が無いときは例外を飲んで false
    static bool Try(Func<object> f)
    {
        try { return f() != null; }
        catch (AssemblyResolutionException) { return false; }
        catch (Exception) { return false; }
    }

    static void CheckType(string dll, TypeReference t, string from)
    {
        if (t == null || t is GenericParameter) return;
        if (t is TypeSpecification ts)
        {
            CheckType(dll, ts.ElementType, from);
            if (t is GenericInstanceType git) foreach (var a in git.GenericArguments) CheckType(dll, a, from);
            return;
        }
        if (t is TypeDefinition) return;
        if (!Try(() => t.Resolve())) Add(dll, "type", Scope(t), t.FullName, from);
    }

    static void CheckMember(string dll, MemberReference mr, string from)
    {
        switch (mr)
        {
            case MethodDefinition _: case FieldDefinition _: return;
            case GenericInstanceMethod gim:
                CheckMember(dll, gim.ElementMethod, from);
                foreach (var a in gim.GenericArguments) CheckType(dll, a, from);
                return;
            case MethodReference m:
                CheckType(dll, m.DeclaringType, from);
                if (m.DeclaringType is ArrayType) return;   // 多次元配列の Get/Set/.ctor は実行時が作る（定義が無いのが正しい）
                if (Try(() => m.DeclaringType.Resolve()) && !Try(() => m.Resolve()))
                    Add(dll, "method", Scope(m.DeclaringType), m.FullName, from);
                return;
            case FieldReference f:
                CheckType(dll, f.DeclaringType, from);
                if (Try(() => f.DeclaringType.Resolve()) && !Try(() => f.Resolve()))
                    Add(dll, "field", Scope(f.DeclaringType), f.FullName, from);
                return;
            case TypeReference t:
                CheckType(dll, t, from);
                return;
        }
    }

    static IEnumerable<TypeDefinition> AllTypes(ModuleDefinition m)
    {
        var st = new Stack<TypeDefinition>(m.Types);
        while (st.Count > 0) { var t = st.Pop(); yield return t; foreach (var n in t.NestedTypes) st.Push(n); }
    }

    // [HarmonyPatch(typeof(X), "名前")] の当たり先が名前で見つかるか（クラスとメソッドの属性を重ねて読む）
    static void CheckHarmony(string dll, TypeDefinition t)
    {
        TypeReference ctype = null; string cname = null;
        Read(t.CustomAttributes, ref ctype, ref cname);
        var hasClassAttr = t.CustomAttributes.Any(IsHP);
        if (hasClassAttr && cname != null && ctype != null) Look(dll, ctype, cname, t.FullName);
        foreach (var m in t.Methods)
        {
            if (!m.CustomAttributes.Any(IsHP)) continue;
            TypeReference mt = ctype; string mn = cname;
            Read(m.CustomAttributes, ref mt, ref mn);
            if (mt != null && mn != null && (mn != cname || mt != ctype)) Look(dll, mt, mn, t.FullName + "::" + m.Name);
        }
    }
    static bool IsHP(CustomAttribute a) => a.AttributeType.FullName == "HarmonyLib.HarmonyPatch";
    static void Read(IEnumerable<CustomAttribute> attrs, ref TypeReference type, ref string name)
    {
        foreach (var a in attrs.Where(IsHP))
        {
            bool special = false;
            foreach (var arg in a.ConstructorArguments)
            {
                if (arg.Value is TypeReference tr && arg.Type.FullName == "System.Type") type = tr;
                else if (arg.Value is string s && arg.Type.FullName == "System.String") name = s;
                else if (arg.Type.FullName == "HarmonyLib.MethodType" && Convert.ToInt32(arg.Value) != 0) special = true;
            }
            if (special) name = null;   // コンストラクタ・プロパティなどは名前で見ない（見落としうる）
        }
    }
    static void Look(string dll, TypeReference tr, string name, string from)
    {
        TypeDefinition td = null;
        if (!Try(() => td = tr.Resolve())) { CheckType(dll, tr, from); return; }
        for (var cur = td; cur != null;)
        {
            if (cur.Methods.Any(x => x.Name == name) || cur.Properties.Any(x => x.Name == name) || cur.Fields.Any(x => x.Name == name)) return;
            TypeDefinition b = null;
            if (cur.BaseType == null || !Try(() => b = cur.BaseType.Resolve())) break;
            cur = b;
        }
        Add(dll, "harmony", Scope(tr), tr.FullName + "::" + name, from);
    }

    static int Scan(string path, out int refs)
    {
        refs = 0;
        var dll = Path.GetFileName(path);
        ModuleDefinition mod;
        try { mod = ModuleDefinition.ReadModule(path, new ReaderParameters { AssemblyResolver = R }); }
        catch (BadImageFormatException) { return -1; }
        using (mod)
        {
            foreach (var t in AllTypes(mod))
            {
                CheckType(dll, t.BaseType, t.FullName);
                foreach (var i in t.Interfaces) CheckType(dll, i.InterfaceType, t.FullName);
                foreach (var f in t.Fields) CheckType(dll, f.FieldType, t.FullName + "::" + f.Name);
                CheckHarmony(dll, t);
                foreach (var m in t.Methods)
                {
                    var from = t.FullName + "::" + m.Name;
                    CheckType(dll, m.ReturnType, from);
                    foreach (var pa in m.Parameters) CheckType(dll, pa.ParameterType, from);
                    if (!m.HasBody) continue;
                    foreach (var v in m.Body.Variables) CheckType(dll, v.VariableType, from);
                    foreach (var ins in m.Body.Instructions)
                    {
                        if (ins.Operand is MemberReference mr) { refs++; CheckMember(dll, mr, from); }
                    }
                }
            }
            // 本体の中で使われない参照（属性・署名だけに出るもの）も拾う
            foreach (var mr in mod.GetMemberReferences()) CheckMember(dll, mr, null);
            foreach (var tr in mod.GetTypeReferences()) CheckType(dll, tr, null);
        }
        return misses.Values.Count(x => x.Dll == dll);
    }

    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        // 埋め込みの資源を取り出す（EpicLoot.dll が同梱する最初の baseconfig の json。check_epicloot_patches.py が使う）
        //   RefCheck.exe --extract <dll> <出力 dir> [名前に含む語]
        if (args.Length >= 3 && args[0] == "--extract")
        {
            Directory.CreateDirectory(args[2]);
            int n = 0;
            using (var md = ModuleDefinition.ReadModule(args[1]))
                foreach (var r in md.Resources.OfType<EmbeddedResource>())
                {
                    if (args.Length >= 4 && r.Name.IndexOf(args[3], StringComparison.OrdinalIgnoreCase) < 0) continue;
                    File.WriteAllBytes(Path.Combine(args[2], r.Name), r.GetResourceData());
                    Console.WriteLine("extract " + r.Name); n++;
                }
            return n > 0 ? 0 : 1;
        }
        var targets = new List<string>(); var search = new List<string>(); string plugins = null, json = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--target": targets.Add(args[++i]); break;
                case "--search": search.Add(args[++i]); break;
                case "--plugins": plugins = args[++i]; break;
                case "--json": json = args[++i]; break;
            }
        }
        R = new Resolver();
        foreach (var d in search) R.AddDir(d, "game", false);
        if (plugins != null) R.AddDir(plugins, "plugins", true);
        foreach (var t in targets) R.AddDir(Path.GetDirectoryName(Path.GetFullPath(t)), "plugins", false);
        var all = new List<string>(targets);
        if (plugins != null && Directory.Exists(plugins))
        {
            var mine = new HashSet<string>(targets.Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
            all.AddRange(Directory.GetFiles(plugins, "*.dll", SearchOption.AllDirectories)
                .Where(f => !mine.Contains(Path.GetFileName(f))).OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
        }
        var main = targets.Count > 0 ? Path.GetFileName(targets[0]) : null;
        int scanned = 0, totalRefs = 0;
        // 型の表にだけあって、本体・署名・フィールドのどこからも使われない型参照は、実行時に解決されないので「表だけ」（知らせるだけ）
        var perDll = new List<(string dll, string path, int game, int mod, int nodep)>();
        foreach (var p in all)
        {
            var n = Scan(p, out var refs);
            if (n < 0) continue;
            scanned++; totalRefs += refs;
            var d = Path.GetFileName(p);
            foreach (var x in misses.Values.Where(x => x.Dll == d && x.Kind == "type" && x.From.Count == 0 && x.Category != "依存先なし")) x.Category = "表だけ";
            var mine = misses.Values.Where(x => x.Dll == d).ToList();
            perDll.Add((d, p, mine.Count(x => x.Category == "ゲーム"), mine.Count(x => x.Category == "他のmod"), mine.Count(x => x.Category == "依存先なし")));
        }
        Console.WriteLine($"refcheck: dll {scanned} 個・命令の参照 {totalRefs} 本を見た");
        foreach (var g in misses.Values.Where(x => x.Category != "依存先なし" && x.Category != "表だけ").GroupBy(x => x.Dll).OrderBy(g => g.Key != main).ThenBy(g => g.Key))
        {
            Console.WriteLine($"UNRESOLVED {g.Key}: {g.Count()} 件" + (g.Key == main ? "（自分の mod）" : ""));
            foreach (var m in g.OrderBy(x => x.Kind).ThenBy(x => x.Target))
            {
                var from = m.From.Count == 0 ? "（署名・属性だけ）" : string.Join(", ", m.From.Take(3)) + (m.From.Count > 3 ? $" ほか{m.From.Count - 3}" : "");
                Console.WriteLine($"  [{m.Kind}] {m.Asm}: {m.Target}  ← {from}");
            }
        }
        var tableOnly = misses.Values.Where(x => x.Category == "表だけ").ToList();
        if (tableOnly.Count > 0)
            Console.WriteLine("参考（型の表にだけあり、どこからも使われない＝実行時に解決されない。知らせるだけ）: " +
                string.Join(" / ", tableOnly.Select(x => $"{x.Dll}→{x.Target}")));
        var nodep = misses.Values.Where(x => x.Category == "依存先なし").GroupBy(x => x.Dll).ToList();
        if (nodep.Count > 0)
            Console.WriteLine("参考（参照先の dll が入っていない＝任意の依存。知らせるだけ）: " +
                string.Join(" / ", nodep.Select(g => $"{g.Key}→{string.Join(",", g.Select(x => x.Asm).Distinct())}({g.Count()})")));
        bool Counted(Miss x) => x.Category == "ゲーム" || x.Category == "他のmod";
        int mainN = misses.Values.Count(x => x.Dll == main && Counted(x));
        int othersN = misses.Values.Count(x => x.Dll != main && Counted(x));
        Console.WriteLine($"refcheck: 自分の mod（{main}）{mainN} 件・他人の mod {othersN} 件（{misses.Values.Where(x => x.Dll != main && Counted(x)).Select(x => x.Dll).Distinct().Count()} 個）");
        if (json != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(json)));
            var sb = new StringBuilder("{\"main\":" + Q(main) + ",\"scanned\":" + scanned + ",\"refs\":" + totalRefs + ",\"dlls\":[");
            sb.Append(string.Join(",", perDll.Select(x => $"{{\"dll\":{Q(x.dll)},\"path\":{Q(x.path)},\"game\":{x.game},\"mod\":{x.mod},\"nodep\":{x.nodep}}}")));
            sb.Append("],\"misses\":[");
            sb.Append(string.Join(",", misses.Values.Select(m => $"{{\"dll\":{Q(m.Dll)},\"kind\":{Q(m.Kind)},\"asm\":{Q(m.Asm)},\"target\":{Q(m.Target)},\"category\":{Q(m.Category)},\"from\":[{string.Join(",", m.From.Select(Q))}]}}")));
            sb.Append("]}");
            File.WriteAllText(json, sb.ToString(), new UTF8Encoding(false));
        }
        R.Dispose();
        return mainN > 0 ? 2 : othersN > 0 ? 1 : 0;
    }
    static string Q(string s) => s == null ? "null" : "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
