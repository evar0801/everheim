// 端末とサーバーの約束の点検（2026-11-27・DECISIONS を「端末とサーバーの約束の点検」で Grep）
// RPC の名前と引数の型、ZDO の鍵の名前と型を、呼ぶ側（送る・書く）と受ける側（登録・読む）で突き合わせる。Mono.Cecil で IL を読むだけ。
//
//   NetCheck.exe --target <自分の dll>... --scan <相手の dll>... --search <dir>... [--reviewed <tsv>] [--json <path>]
//
// 名前空間（呼ぶ口 → 受ける口）:
//   routed: ZRoutedRpc.InvokeRoutedRPC([long,] string, object[])        → ZRoutedRpc.Register(string, 処理)
//   view:   ZNetView.InvokeRPC([long,] string, object[])・ZRoutedRpc.InvokeRoutedRPC(long, ZDOID, string, object[]) → ZNetView.Register
//   peer:   ZRpc.Invoke(string, object[])                                → ZRpc.Register
//   zdo:    ZDO.Set(鍵, 値)                                              → ZDO.Get*(鍵)
// 受け取る型は Register<T...> の型引数（処理の第1引数の送り主 long／ZRpc は除いた残り）。送る型は object[] に詰めた値の静的な型（box の型・ローカル・フィールド・戻り値）。
// ZDO の入れ物（assembly_valheim を ilspycmd で読んだ・段B）: bool は int と同じ入れ物（Set(int,bool) は 1/0 の int）。ZDOID は「鍵_u」「鍵_i」の2つの long。
//   入れ物が違うと、読む側は黙って既定値を受け取る（例外も警告も出ない）。
//
// 出す印（Everheim が関わるものだけを数える。バニラ・他の mod だけのものは知らせる）:
//   呼ぶ先なし   … 呼ぶ名前を、どこも登録していない（バニラの Container の "discovered" の型）
//   型が合わない … 名前は登録にあるが、送る型の並びがどの登録とも一致しない
//   入れ物が違う … ZDO の鍵を、書く側と違う入れ物で読んでいる（書く側がその入れ物で一度も書かない）
//   （知らせ）呼ばれない・書く所が無い・引けない（名前や鍵が文字で引けない呼び出し）
// 終了コード: Everheim が関わる「新しい」食い違い（台帳に無いもの）の数（最大 100）。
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
    public void AddDir(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var f in Directory.GetFiles(dir, "*.dll", SearchOption.AllDirectories))
        {
            var n = Path.GetFileNameWithoutExtension(f);
            if (!paths.ContainsKey(n)) paths[n] = f;
        }
    }
    public void AddFile(string f) { var n = Path.GetFileNameWithoutExtension(f); if (!paths.ContainsKey(n)) paths[n] = f; }
    public AssemblyDefinition Resolve(AssemblyNameReference name) => Resolve(name, new ReaderParameters());
    public AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
    {
        if (cache.TryGetValue(name.Name, out var a)) return a;
        if (!paths.TryGetValue(name.Name, out var p)) throw new AssemblyResolutionException(name);
        a = AssemblyDefinition.ReadAssembly(p, new ReaderParameters { AssemblyResolver = this });
        cache[name.Name] = a;
        return a;
    }
    public void Dispose() { foreach (var a in cache.Values) a.Dispose(); }
}

class Site
{
    public string Asm, Where;
    public bool Self;
    public string Origin;        // 自分 / バニラ / 他のmod
    public string[] Types;       // RPC: 送る・受ける型の並び（null＝引けない）
    public string Family;        // ZDO: 入れ物
}

class Entry
{
    public string Ns, Name;
    public List<Site> Reg = new List<Site>(), Inv = new List<Site>();   // ZDO では Reg＝書く・Inv＝読む
}

class Issue
{
    public string Kind, Ns, Name, Detail, Owner;   // Owner: 自分 / バニラ / 他のmod
    public List<string> Where = new List<string>();
    public bool Reviewed;
    public string Verdict;
}

static class Program
{
    static readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>();
    static readonly Dictionary<string, string> hashFields = new Dictionary<string, string>();   // 静的な int の欄 → 鍵の名前
    static readonly List<string> unresolvedSelf = new List<string>();
    static int unresolvedOther;

    static Entry Get(string ns, string name)
    {
        var k = ns + "|" + name;
        if (!entries.TryGetValue(k, out var e)) entries[k] = e = new Entry { Ns = ns, Name = name };
        return e;
    }

    static string Where(MethodDefinition m, Instruction i) => $"{m.DeclaringType.FullName}::{m.Name}@IL_{i.Offset:x4}";

    // ---- 積み山の出入り（呼び出しは署名から） ----
    static int Pops(Instruction i, MethodDefinition owner)
    {
        var op = i.OpCode;
        if (op.Code == Code.Call || op.Code == Code.Callvirt)
        {
            var m = (MethodReference)i.Operand;
            return m.Parameters.Count + (m.HasThis ? 1 : 0);
        }
        if (op.Code == Code.Newobj) return ((MethodReference)i.Operand).Parameters.Count;
        if (op.Code == Code.Ret) return owner.ReturnType.MetadataType == MetadataType.Void ? 0 : 1;
        switch (op.StackBehaviourPop)
        {
            case StackBehaviour.Pop0: return 0;
            case StackBehaviour.Pop1: case StackBehaviour.Popi: case StackBehaviour.Popref: return 1;
            case StackBehaviour.Pop1_pop1: case StackBehaviour.Popi_pop1: case StackBehaviour.Popi_popi: case StackBehaviour.Popi_popi8:
            case StackBehaviour.Popi_popr4: case StackBehaviour.Popi_popr8: case StackBehaviour.Popref_pop1: case StackBehaviour.Popref_popi: return 2;
            case StackBehaviour.Popi_popi_popi: case StackBehaviour.Popref_popi_popi: case StackBehaviour.Popref_popi_popi8:
            case StackBehaviour.Popref_popi_popr4: case StackBehaviour.Popref_popi_popr8: case StackBehaviour.Popref_popi_popref: return 3;
            case StackBehaviour.PopAll: return -1;
            default: return -1;
        }
    }

    static int Pushes(Instruction i)
    {
        var op = i.OpCode;
        if (op.Code == Code.Call || op.Code == Code.Callvirt) return ((MethodReference)i.Operand).ReturnType.MetadataType == MetadataType.Void ? 0 : 1;
        if (op.Code == Code.Newobj) return 1;
        switch (op.StackBehaviourPush)
        {
            case StackBehaviour.Push0: return 0;
            case StackBehaviour.Push1_push1: return 2;
            case StackBehaviour.Varpush: return -1;
            default: return 1;
        }
    }

    // 分岐の行き先 → そこへ飛ぶ命令
    static readonly Dictionary<Instruction, List<Instruction>> jumpsTo = new Dictionary<Instruction, List<Instruction>>();

    // C# がデリゲートを使い回す形「ldsfld F; dup; brtrue L; pop; …; newobj; dup; stsfld F; L:」なら、その先頭の ldsfld を返す（値1つとして飛び越せる）
    static Instruction CachedDelegateStart(Instruction join)
    {
        if (!jumpsTo.TryGetValue(join, out var srcs) || srcs.Count != 1) return null;
        var br = srcs[0];
        if (br.OpCode.Code != Code.Brtrue && br.OpCode.Code != Code.Brtrue_S) return null;
        var dup = br.Previous;
        if (dup == null || dup.OpCode.Code != Code.Dup) return null;
        var ld = dup.Previous;
        if (ld == null || ld.OpCode.Code != Code.Ldsfld) return null;
        var st = join.Previous;
        if (st == null || st.OpCode.Code != Code.Stsfld || ((FieldReference)st.Operand).FullName != ((FieldReference)ld.Operand).FullName) return null;
        return ld;
    }

    // i の直前の積み山で、上から depth 番目（0＝いちばん上）の値を積んだ命令。分岐の合流をまたいだら null（どちらの道の値か決まらない）
    static Instruction Producer(Instruction i, int depth, MethodDefinition m, HashSet<Instruction> targets)
    {
        var p = i.Previous;
        int guard = 0;
        while (p != null && guard++ < 400)
        {
            if (targets.Contains(p.Next))
            {
                // C# では積み山に値を残したまま飛ぶのは ?: と ??（とデリゲートの使い回し）だけ。その値1つを飛び越して、下に積まれた値を探し続ける
                var join = p.Next;
                if (!jumpsTo.TryGetValue(join, out var srcs) || srcs.Count != 1) return null;
                var src = srcs[0];
                var sc = src.OpCode.Code;
                if ((sc == Code.Brtrue || sc == Code.Brtrue_S || sc == Code.Brfalse || sc == Code.Brfalse_S) && src.Previous?.OpCode.Code == Code.Dup)
                {
                    // a ?? b・デリゲートの使い回し: 「a; dup; brtrue L; pop; b; L:」。合流の値の下は、dup の前と同じ
                    if (depth == 0) return CachedDelegateStart(join);   // 値そのものは、使い回しの形ならその欄（どちらの道も同じ型）・ほかは決まらない
                    p = src.Previous.Previous;
                    continue;
                }
                if ((sc == Code.Br || sc == Code.Br_S) && src.Offset < join.Offset && jumpsTo.TryGetValue(src.Next, out var csrcs) && csrcs.Count == 1
                    && csrcs[0].OpCode.FlowControl == FlowControl.Cond_Branch && csrcs[0].Offset < src.Offset)
                {
                    // c ? a : b: 「c; brX L1; b; br L2; L1: a; L2:」。合流の値1つを除くと、下は条件の分岐の前と同じ（分岐が条件を取り去る）
                    if (depth == 0) return null;
                    var cb = csrcs[0];
                    int cp = Pops(cb, m);
                    if (cp < 0) return null;
                    depth = depth - 1 + cp;
                    p = cb.Previous;
                    continue;
                }
                return null;
            }
            var fc = p.OpCode.FlowControl;
            if (fc == FlowControl.Branch || fc == FlowControl.Cond_Branch || fc == FlowControl.Return || fc == FlowControl.Throw) return null;
            int q = Pushes(p), pp = Pops(p, m);
            if (q < 0 || pp < 0) return null;
            if (depth < q)
            {
                if (p.OpCode.Code == Code.Dup) return Producer(p, 0, m, targets);
                return p;
            }
            depth = depth - q + pp;
            p = p.Previous;
        }
        return null;
    }

    static HashSet<Instruction> Targets(MethodBody b)
    {
        var s = new HashSet<Instruction>();
        jumpsTo.Clear();
        foreach (var i in b.Instructions)
        {
            if (i.Operand is Instruction t) { s.Add(t); Jump(t, i); }
            else if (i.Operand is Instruction[] ts) foreach (var x in ts) { s.Add(x); Jump(x, i); }
        }
        foreach (var h in b.ExceptionHandlers)
        {
            if (h.HandlerStart != null) s.Add(h.HandlerStart);
            if (h.FilterStart != null) s.Add(h.FilterStart);
        }
        return s;
    }

    static void Jump(Instruction to, Instruction from)
    {
        if (!jumpsTo.TryGetValue(to, out var l)) jumpsTo[to] = l = new List<Instruction>();
        l.Add(from);
    }

    static bool IsHashCall(Instruction i) =>
        (i.OpCode.Code == Code.Call || i.OpCode.Code == Code.Callvirt) && i.Operand is MethodReference r
        && r.Name == "GetStableHashCode" && r.Parameters.Count == 1 && r.Parameters[0].ParameterType.MetadataType == MetadataType.String;

    // 文字の名前を引く（ldstr・1回だけ入れたローカル。$"前{n}" と "前" + n は「前…」の形にする＝同じ形で読む側と突き合わせる）
    static string StringOf(Instruction p, MethodDefinition m, HashSet<Instruction> targets, int hop = 0)
    {
        if (p == null || hop > 4) return null;
        if (p.OpCode.Code == Code.Ldstr) return (string)p.Operand;
        if (p.OpCode.Code == Code.Call && p.Operand is MethodReference cr && cr.DeclaringType.FullName == "System.String" && cr.Parameters.Count >= 1)
        {
            if (cr.Name == "Concat" && cr.Parameters.All(x => x.ParameterType.MetadataType == MetadataType.String || x.ParameterType.MetadataType == MetadataType.Object))
            {
                var first = StringOf(Producer(p, cr.Parameters.Count - 1, m, targets), m, targets, hop + 1);
                return first == null ? null : (first.EndsWith("…") ? first : first + "…");
            }
            if (cr.Name == "Format" && cr.Parameters[0].ParameterType.MetadataType == MetadataType.String)
            {
                var fmt = StringOf(Producer(p, cr.Parameters.Count - 1, m, targets), m, targets, hop + 1);
                return fmt == null ? null : System.Text.RegularExpressions.Regex.Replace(fmt, @"\{\d+(,[^}]*)?(:[^}]*)?\}", "…");
            }
        }
        var li = LocalIndex(p);
        if (li >= 0) { var st = SingleStore(m, li); return st == null ? null : StringOf(Producer(st, 0, m, targets), m, targets, hop + 1); }
        return null;
    }

    // ZDO の鍵の名前を引く。文字・GetStableHashCode(文字)・静的な int の欄（.cctor で GetStableHashCode(文字) を入れたもの）・1回だけ入れたローカル
    static string KeyOf(Instruction p, MethodDefinition m, HashSet<Instruction> targets, int hop = 0)
    {
        if (p == null || hop > 4) return null;
        if (p.OpCode.Code == Code.Ldstr || p.OpCode.Code == Code.Call && p.Operand is MethodReference sr && sr.DeclaringType.FullName == "System.String")
            return StringOf(p, m, targets, hop);
        if (IsHashCall(p)) return StringOf(Producer(p, 0, m, targets), m, targets);
        if (p.OpCode.Code == Code.Ldsfld && p.Operand is FieldReference f && hashFields.TryGetValue(FieldKey(f), out var n)) return n;
        if (p.OpCode.Code == Code.Call && p.Operand is MethodReference r && r.Name == "GetHashZDOID" && r.Parameters.Count == 1)
            return StringOf(Producer(p, 0, m, targets), m, targets);
        var li = LocalIndex(p);
        if (li >= 0) { var st = SingleStore(m, li); return st == null ? null : KeyOf(Producer(st, 0, m, targets), m, targets, hop + 1); }
        return null;
    }

    static string FieldKey(FieldReference f) => f.DeclaringType.FullName + "::" + f.Name;

    static int LocalIndex(Instruction i)
    {
        switch (i.OpCode.Code)
        {
            case Code.Ldloc_0: return 0; case Code.Ldloc_1: return 1; case Code.Ldloc_2: return 2; case Code.Ldloc_3: return 3;
            case Code.Ldloc: case Code.Ldloc_S: return ((VariableDefinition)i.Operand).Index;
        }
        return -1;
    }

    static int StoreIndex(Instruction i)
    {
        switch (i.OpCode.Code)
        {
            case Code.Stloc_0: return 0; case Code.Stloc_1: return 1; case Code.Stloc_2: return 2; case Code.Stloc_3: return 3;
            case Code.Stloc: case Code.Stloc_S: return ((VariableDefinition)i.Operand).Index;
        }
        return -1;
    }

    static Instruction SingleStore(MethodDefinition m, int idx)
    {
        Instruction found = null;
        foreach (var i in m.Body.Instructions)
        {
            if (StoreIndex(i) == idx) { if (found != null) return null; found = i; }
            if ((i.OpCode.Code == Code.Ldloca || i.OpCode.Code == Code.Ldloca_S) && ((VariableDefinition)i.Operand).Index == idx) return null;   // 参照で書き換えうる
        }
        return found;
    }

    // 値を積んだ命令から、その値の静的な型を引く（object・総称の型引数は「分からない」＝null）
    static string TypeOf(Instruction p, MethodDefinition m)
    {
        if (p == null) return null;
        TypeReference t = null;
        switch (p.OpCode.Code)
        {
            case Code.Box: t = (TypeReference)p.Operand; break;
            case Code.Ldstr: return "System.String";
            case Code.Ldnull: return "null";
            case Code.Ldfld: case Code.Ldsfld: t = ((FieldReference)p.Operand).FieldType; break;
            case Code.Call: case Code.Callvirt: t = ((MethodReference)p.Operand).ReturnType; break;
            case Code.Newobj: t = ((MethodReference)p.Operand).DeclaringType; break;
            case Code.Castclass: case Code.Isinst: t = (TypeReference)p.Operand; break;
            case Code.Newarr: return ((TypeReference)p.Operand).FullName + "[]";
            default:
                var li = LocalIndex(p);
                if (li >= 0) { t = m.Body.Variables[li].VariableType; break; }
                var ai = ArgIndex(p, m);
                if (ai == -2) { t = m.DeclaringType; break; }
                if (ai >= 0) { t = m.Parameters[ai].ParameterType; break; }
                return null;
        }
        if (t == null || t.ContainsGenericParameter || t.IsGenericParameter) return null;
        if (t is ByReferenceType br) t = br.ElementType;
        var n = t.FullName;
        return n == "System.Object" ? null : n;
    }

    static int ArgIndex(Instruction i, MethodDefinition m)
    {
        if (i == null) return -1;
        int k;
        switch (i.OpCode.Code)
        {
            case Code.Ldarg_0: k = 0; break; case Code.Ldarg_1: k = 1; break; case Code.Ldarg_2: k = 2; break; case Code.Ldarg_3: k = 3; break;
            case Code.Ldarg: case Code.Ldarg_S: return ((ParameterDefinition)i.Operand).Index;
            default: return -1;
        }
        if (m.HasThis) { if (k == 0) return -2; k--; }
        return k;
    }

    // object[] に詰めた値の型の並び。null＝引けない（詰め方が分からない）
    static string[] ArrayTypes(Instruction arr, Instruction call, MethodDefinition m, HashSet<Instruction> targets)
    {
        if (arr == null) return null;
        if (arr.OpCode.Code == Code.Call && arr.Operand is MethodReference em && em.Name == "Empty" && em.DeclaringType.FullName == "System.Array") return new string[0];
        if (arr.OpCode.Code != Code.Newarr) return null;
        var lenP = Producer(arr, 0, m, targets);
        int len = LdcValue(lenP);
        if (len < 0) return null;
        var types = new string[len];
        var seen = new bool[len];
        for (var i = arr.Next; i != null && i != call; i = i.Next)
        {
            if (i.OpCode.Code != Code.Stelem_Ref && i.OpCode.Code != Code.Stelem_Any) continue;
            var a = Producer(i, 2, m, targets);
            if (a != arr) continue;
            int idx = LdcValue(Producer(i, 1, m, targets));
            if (idx < 0 || idx >= len) return null;
            types[idx] = TypeOf(Producer(i, 0, m, targets), m);
            seen[idx] = true;
        }
        return seen.All(x => x) ? types : null;
    }

    static int LdcValue(Instruction i)
    {
        if (i == null) return -1;
        switch (i.OpCode.Code)
        {
            case Code.Ldc_I4_0: return 0; case Code.Ldc_I4_1: return 1; case Code.Ldc_I4_2: return 2; case Code.Ldc_I4_3: return 3;
            case Code.Ldc_I4_4: return 4; case Code.Ldc_I4_5: return 5; case Code.Ldc_I4_6: return 6; case Code.Ldc_I4_7: return 7; case Code.Ldc_I4_8: return 8;
            case Code.Ldc_I4_S: return (sbyte)i.Operand;
            case Code.Ldc_I4: return (int)i.Operand;
        }
        return -1;
    }

    static string Family(string methodName, MethodReference r)
    {
        switch (methodName)
        {
            case "GetInt": case "GetBool": return "Int";
            case "GetFloat": return "Float";
            case "GetLong": return "Long";
            case "GetString": return "String";
            case "GetVec3": return "Vec3";
            case "GetQuaternion": return "Quat";
            case "GetByteArray": return "Bytes";
            case "GetZDOID": return "ZDOID";
            case "Set":
                if (r.Parameters.Count < 2) return null;
                switch (r.Parameters[1].ParameterType.FullName)
                {
                    case "System.Int32": case "System.Boolean": return "Int";
                    case "System.Single": return "Float";
                    case "System.Int64": return "Long";
                    case "System.String": return "String";
                    case "UnityEngine.Vector3": return "Vec3";
                    case "UnityEngine.Quaternion": return "Quat";
                    case "System.Byte[]": return "Bytes";
                    case "ZDOID": return "ZDOID";
                }
                return null;
        }
        return null;
    }

    static IEnumerable<TypeDefinition> AllTypes(ModuleDefinition mod)
    {
        foreach (var t in mod.Types)
            foreach (var x in Nest(t)) yield return x;
    }
    static IEnumerable<TypeDefinition> Nest(TypeDefinition t)
    {
        yield return t;
        foreach (var n in t.NestedTypes) foreach (var x in Nest(n)) yield return x;
    }

    // 1周目: 静的な int の欄に GetStableHashCode(文字) を入れている所を集める（バニラの ZDOVars・Everheim の static readonly int）
    static void CollectHashFields(AssemblyDefinition asm)
    {
        foreach (var t in AllTypes(asm.MainModule))
            foreach (var m in t.Methods)
            {
                if (!m.HasBody) continue;
                var targets = Targets(m.Body);
                foreach (var i in m.Body.Instructions)
                {
                    if (i.OpCode.Code != Code.Stsfld) continue;
                    var f = (FieldReference)i.Operand;
                    if (f.FieldType.MetadataType != MetadataType.Int32) continue;
                    var p = Producer(i, 0, m, targets);
                    if (p == null || !IsHashCall(p)) continue;
                    var n = StringOf(Producer(p, 0, m, targets), m, targets);
                    if (n != null) hashFields[FieldKey(f)] = n;
                }
            }
    }

    // 2周目: 呼び出しを読む。1つの関数で落ちても残りは読む（落ちた数は集計の行に出す＝一部しか測っていないことを隠さない）
    static int failedMethods;
    // 自分（Everheim）の読み取りが欠けた数。0 でなければ測り切れていないので、食い違い 0 でも終了コード 104 にする（2026-11-27・黙って通らないように）
    static int selfBroken;
    static readonly List<string> failedWhere = new List<string>();
    static void Scan(AssemblyDefinition asm, bool self, string origin)
    {
        foreach (var t in AllTypes(asm.MainModule))
            foreach (var m in t.Methods)
            {
                if (!m.HasBody) continue;
                try { ScanMethod(m, asm.Name.Name, self, origin); }
                catch (Exception ex) { failedMethods++; if (self) selfBroken++; if (failedWhere.Count < 5 || self) failedWhere.Add($"{m.FullName}: {ex.GetType().Name}"); }
            }
    }

    static void ScanMethod(MethodDefinition m, string an, bool self, string origin)
    {
            {
                HashSet<Instruction> targets = null;
                foreach (var i in m.Body.Instructions)
                {
                    if (i.OpCode.Code != Code.Call && i.OpCode.Code != Code.Callvirt) continue;
                    var r = (MethodReference)i.Operand;
                    var dt = r.DeclaringType;
                    while (dt is TypeSpecification ts) dt = ts.ElementType;
                    var tn = dt.FullName;
                    if (tn != "ZRoutedRpc" && tn != "ZNetView" && tn != "ZRpc" && tn != "ZDO") continue;
                    targets = targets ?? Targets(m.Body);
                    int n = r.Parameters.Count;
                    Func<int, Instruction> arg = k => Producer(i, n - 1 - k, m, targets);
                    var site = new Site { Asm = an, Where = Where(m, i), Self = self, Origin = origin };

                    // 口の型の中（ZDO.Set(string) が Set(int) を呼ぶ・ZNetView.InvokeRPC が InvokeRoutedRPC へ渡す）で名前を引数から受け取る所は、中継にも「引けない」にもしない。
                    // 文字で書いた名前（ZRoutedRpc が登録する "RoutedRPC" など）は数える
                    bool api = IsApiType(m.DeclaringType);
                    if (tn == "ZDO")
                    {
                        var fam = Family(r.Name, r);
                        if (fam == null || n < 1) continue;
                        var kp = arg(0);
                        var key = KeyOf(kp, m, targets);
                        if (key == null && api) continue;
                        if (key == null && PassedArg(kp, m, targets) is int wk && wk >= 0)
                        {
                            AddWrapper(m, new Wrapper { Ns = "zdo", NameArg = wk, Family = fam, IsReg = r.Name == "Set", Inner = site.Where });
                            continue;
                        }
                        if (key == null) { Unresolved(self, $"ZDO.{r.Name} の鍵 {site.Where}"); continue; }
                        site.Family = fam;
                        var e = Get("zdo", key);
                        if (r.Name == "Set") e.Reg.Add(site); else e.Inv.Add(site);
                        continue;
                    }
                    string ns = null; int nameIdx = -1, arrIdx = -1; bool reg = false;
                    var ps = r.Parameters.Select(x => x.ParameterType.FullName).ToArray();
                    if (r.Name == "Register" && n == 2 && ps[0] == "System.String")
                    {
                        reg = true; nameIdx = 0;
                        ns = tn == "ZRoutedRpc" ? "routed" : tn == "ZNetView" ? "view" : "peer";
                    }
                    else if (tn == "ZRoutedRpc" && r.Name == "InvokeRoutedRPC")
                    {
                        if (n == 3 && ps[1] == "System.String") { ns = "routed"; nameIdx = 1; arrIdx = 2; }
                        else if (n == 4 && ps[2] == "System.String") { ns = "view"; nameIdx = 2; arrIdx = 3; }
                        else if (n == 2 && ps[0] == "System.String") { ns = "routed"; nameIdx = 0; arrIdx = 1; }
                    }
                    else if (tn == "ZNetView" && r.Name == "InvokeRPC")
                    {
                        if (n == 3 && ps[1] == "System.String") { ns = "view"; nameIdx = 1; arrIdx = 2; }
                        else if (n == 2 && ps[0] == "System.String") { ns = "view"; nameIdx = 0; arrIdx = 1; }
                    }
                    else if (tn == "ZRpc" && r.Name == "Invoke" && n == 2 && ps[0] == "System.String") { ns = "peer"; nameIdx = 0; arrIdx = 1; }
                    if (ns == null) continue;
                    var np = arg(nameIdx);
                    var name = StringOf(np, m, targets);
                    string[] types;
                    int passedArr = -1;
                    if (reg)
                    {
                        types = r is GenericInstanceMethod gm ? gm.GenericArguments.Select(g => g.ContainsGenericParameter ? null : g.FullName).ToArray() : new string[0];
                        if (types.Any(x => x == null)) types = null;
                    }
                    else
                    {
                        var ap = arg(arrIdx);
                        passedArr = ArgIndex(ap, m);
                        types = passedArr >= 0 ? null : ArrayTypes(ap, i, m, targets);
                    }
                    if (name == null && api) continue;
                    if (name == null && ArgIndex(np, m) is int wn && wn >= 0)
                    {
                        AddWrapper(m, new Wrapper { Ns = ns, IsReg = reg, NameArg = wn, ArrArg = passedArr, InnerTypes = types, Inner = site.Where });
                        continue;
                    }
                    if (name == null)
                    {
                        Unresolved(self, $"{tn}.{r.Name} の名前 {site.Where}");
                        if (reg) { var uk = an + "|" + ns; unresolvedReg[uk] = unresolvedReg.TryGetValue(uk, out var c0) ? c0 + 1 : 1; }
                        continue;
                    }
                    site.Types = types;
                    if (reg) Get(ns, name).Reg.Add(site); else Get(ns, name).Inv.Add(site);
                }
            }
    }

    // ---- 名前や鍵を引数で受け取って口へ渡す中継の関数（SwampRevenant.SendToServer(rpc, …)・ReplaceSkills.InvokeRaise(c, rpc, …) など） ----
    class Wrapper { public string Ns, Family, Inner; public bool IsReg; public int NameArg, ArrArg = -1; public string[] InnerTypes; }
    static readonly Dictionary<string, Wrapper> wrappers = new Dictionary<string, Wrapper>();
    static Dictionary<string, Wrapper> pendingWrappers = new Dictionary<string, Wrapper>();

    static bool IsApiType(TypeDefinition t)
    {
        while (t.DeclaringType != null) t = t.DeclaringType;
        return t.FullName == "ZRoutedRpc" || t.FullName == "ZNetView" || t.FullName == "ZRpc" || t.FullName == "ZDO";
    }

    static void AddWrapper(MethodDefinition m, Wrapper w)
    {
        if (!wrappers.ContainsKey(m.FullName) && !pendingWrappers.ContainsKey(m.FullName)) pendingWrappers[m.FullName] = w;
    }

    // 鍵がそのまま引数から来るか（GetStableHashCode(引数) も含む）。来るならその引数の番号、来なければ -1
    static int PassedArg(Instruction p, MethodDefinition m, HashSet<Instruction> targets)
    {
        if (p == null) return -1;
        if (IsHashCall(p)) p = Producer(p, 0, m, targets);
        return p == null ? -1 : ArgIndex(p, m);
    }

    // 中継の関数を呼ぶ所をたどって、名前・鍵を引く（中継の中継は3段まで）
    static void ResolveWrappers(List<(AssemblyDefinition a, bool self, string origin)> loaded)
    {
        for (int round = 0; round < 3 && pendingWrappers.Count > 0; round++)
        {
            var now = pendingWrappers;
            pendingWrappers = new Dictionary<string, Wrapper>();
            foreach (var kv in now) wrappers[kv.Key] = kv.Value;
            foreach (var (a, self, origin) in loaded)
                foreach (var t in AllTypes(a.MainModule))
                    foreach (var m in t.Methods)
                    {
                        if (!m.HasBody) continue;
                        HashSet<Instruction> targets = null;
                        foreach (var i in m.Body.Instructions)
                        {
                            if (i.OpCode.Code != Code.Call && i.OpCode.Code != Code.Callvirt && i.OpCode.Code != Code.Newobj) continue;
                            var r = (MethodReference)i.Operand;
                            if (!now.TryGetValue(r.FullName, out var w)) continue;
                            targets = targets ?? Targets(m.Body);
                            int n = r.Parameters.Count;
                            if (w.NameArg >= n) continue;
                            var via = $"{m.DeclaringType.FullName}::{m.Name}@IL_{i.Offset:x4}（経由 {r.DeclaringType.Name}.{r.Name}）";
                            var np = Producer(i, n - 1 - w.NameArg, m, targets);
                            var name = w.Ns == "zdo" ? KeyOf(np, m, targets) : StringOf(np, m, targets);
                            string[] types = w.InnerTypes;
                            int arr = -1;
                            if (w.Ns != "zdo" && !w.IsReg && w.ArrArg >= 0 && w.ArrArg < n)
                            {
                                var ap = Producer(i, n - 1 - w.ArrArg, m, targets);
                                arr = ArgIndex(ap, m);
                                types = arr >= 0 ? null : ArrayTypes(ap, i, m, targets);
                            }
                            if (name == null)
                            {
                                var pk = w.Ns == "zdo" ? PassedArg(np, m, targets) : ArgIndex(np, m);
                                if (pk >= 0 && !IsApiType(m.DeclaringType)) { AddWrapper(m, new Wrapper { Ns = w.Ns, IsReg = w.IsReg, NameArg = pk, ArrArg = arr, InnerTypes = types, Family = w.Family, Inner = w.Inner }); continue; }
                                Unresolved(self, $"{w.Ns} の名前（経由 {r.DeclaringType.Name}.{r.Name}） {via}");
                                continue;
                            }
                            var site = new Site { Asm = a.Name.Name, Where = via, Self = self, Origin = origin, Types = types, Family = w.Family };
                            var e = Get(w.Ns, name);
                            if (w.IsReg) e.Reg.Add(site); else e.Inv.Add(site);
                        }
                    }
        }
        foreach (var kv in pendingWrappers) Unresolved(true, $"{kv.Value.Ns} の中継が4段以上（{kv.Key}）");
    }

    static void Unresolved(bool self, string what) { if (self) unresolvedSelf.Add(what); else unresolvedOther++; }
    static readonly Dictionary<string, int> unresolvedReg = new Dictionary<string, int>();   // dll|名前空間 → 名前を引けない登録の数

    static bool Same(string[] sent, string[] recv)
    {
        if (sent == null || recv == null) return true;   // 引けないものは比べない
        if (sent.Length != recv.Length) return false;
        for (int k = 0; k < sent.Length; k++)
        {
            if (sent[k] == null) continue;                // object など静的な型が分からない
            if (sent[k] == "null") continue;              // null は参照型ならどれにでも入る
            if (sent[k] != recv[k]) return false;
        }
        return true;
    }

    static string Show(string[] ts) => ts == null ? "（引けない）" : "(" + string.Join(", ", ts.Select(x => x ?? "?")) + ")";

    static string Owner(IEnumerable<Site> sites)
    {
        var l = sites.ToList();
        if (l.Any(s => s.Self)) return "自分";
        if (l.Any(s => s.Origin == "他のmod")) return "他のmod";
        return "バニラ";
    }

    static List<Issue> Judge()
    {
        var issues = new List<Issue>();
        foreach (var e in entries.Values.OrderBy(x => x.Ns).ThenBy(x => x.Name, StringComparer.Ordinal))
        {
            if (e.Ns == "zdo")
            {
                var wfam = new HashSet<string>(e.Reg.Select(s => s.Family));
                foreach (var g in e.Inv.GroupBy(s => s.Family))
                {
                    if (wfam.Count == 0 || wfam.Contains(g.Key)) continue;
                    var involved = g.Concat(e.Reg).ToList();
                    var iss = new Issue { Kind = "入れ物が違う", Ns = "zdo", Name = e.Name, Owner = Owner(involved),
                        Detail = $"書く: {string.Join("/", wfam.OrderBy(x => x))}／読む: {g.Key}" };
                    iss.Where.AddRange(g.Where(s => s.Self).Select(s => "読む " + s.Where).Take(3));
                    iss.Where.AddRange(e.Reg.Where(s => s.Self).Select(s => "書く " + s.Where).Take(3));
                    if (iss.Where.Count == 0) iss.Where.AddRange(g.Select(s => "読む " + s.Where).Take(2));
                    issues.Add(iss);
                }
                if (e.Reg.Count == 0 && e.Inv.Any(s => s.Self))
                    issues.Add(new Issue { Kind = "書く所が無い", Ns = "zdo", Name = e.Name, Owner = "自分", Detail = "読む: " + string.Join("/", e.Inv.Select(s => s.Family).Distinct()),
                        Where = e.Inv.Where(s => s.Self).Select(s => s.Where).Take(2).ToList() });
                continue;
            }
            if (e.Reg.Count == 0 && e.Inv.Count > 0)
            {
                int uReg = e.Inv.Select(s => s.Asm).Distinct().Sum(a => unresolvedReg.TryGetValue(a + "|" + e.Ns, out var c1) ? c1 : 0);
                var iss = new Issue { Kind = "呼ぶ先なし", Ns = e.Ns, Name = e.Name, Owner = Owner(e.Inv),
                    Detail = "どこも登録していない" + (uReg > 0 ? $"（同じ dll に名前を引けない登録が {uReg} 件ある＝そこで登録しているかもしれない）" : "") };
                iss.Where.AddRange(e.Inv.Select(s => s.Where).Take(3));
                issues.Add(iss);
                continue;
            }
            // 送る型の並びごとに1件（同じ ServerSync が 25 の mod に埋め込まれていると、同じ行が 25 回出るため）
            foreach (var g in e.Inv.Where(s => s.Types != null && !e.Reg.Any(rg => Same(s.Types, rg.Types))).GroupBy(s => Show(s.Types)))
            {
                var regs = string.Join(" / ", e.Reg.Select(rg => Show(rg.Types)).Distinct());
                var sites = g.ToList();
                issues.Add(new Issue { Kind = "型が合わない", Ns = e.Ns, Name = e.Name, Owner = Owner(sites.Concat(e.Reg)),
                    Detail = $"送る {g.Key}／受ける {regs}" + (sites.Count > 1 ? $"（{sites.Count} か所・{sites.Select(s => s.Asm).Distinct().Count()} の dll）" : ""),
                    Where = sites.Where(s => s.Self).Concat(sites).Select(s => s.Asm + ": " + s.Where).Distinct().Take(3).ToList() });
            }
            if (e.Inv.Count == 0 && e.Reg.Any(s => s.Self))
                issues.Add(new Issue { Kind = "呼ばれない", Ns = e.Ns, Name = e.Name, Owner = "自分", Detail = "登録だけある（他の mod・試験の命令から呼ぶなら害は無い）",
                    Where = e.Reg.Where(s => s.Self).Select(s => s.Where).Take(2).ToList() });
        }
        return issues;
    }

    static bool IsInfo(Issue i) => i.Kind == "呼ばれない" || i.Kind == "書く所が無い";

    // ---- 弾と光線の当たる層（2026-11-27・V-743 の罠のタール: 写し元の無い環境の箱が Default の層のトリガーで、弾が出た瞬間に当たって消えた） ----
    // Unity の LayerMask.GetMask は起動しないと呼べない（icall）ので、IL に書かれた層の名前で突き合わせる。
    static readonly List<Issue> layerIssues = new List<Issue>();
    static int contractPass, contractFail;
    static readonly bool InvertContract = Environment.GetEnvironmentVariable("NETCHECK_INVERT") == "1";

    static void Contract(string what, bool holds, string detail)
    {
        bool ok = InvertContract ? !holds : holds;
        if (ok) contractPass++; else contractFail++;
        Console.WriteLine((ok ? "CONTRACT PASS " : "CONTRACT FAIL ") + what + "：" + detail + (InvertContract ? "（期待を逆にした回）" : ""));
    }

    // string[] に詰めた文字の並び（GetMask の引数）。引けなければ null
    static List<string> ArrayStrings(Instruction arr, Instruction call, MethodDefinition m, HashSet<Instruction> targets)
    {
        if (arr == null || arr.OpCode.Code != Code.Newarr) return null;
        var l = new List<string>();
        for (var i = arr.Next; i != null && i != call; i = i.Next)
        {
            if (i.OpCode.Code != Code.Stelem_Ref || Producer(i, 2, m, targets) != arr) continue;
            var s = StringOf(Producer(i, 0, m, targets), m, targets);
            if (s == null) return null;
            l.Add(s);
        }
        return l;
    }

    static IEnumerable<(MethodDefinition m, Instruction i, MethodReference r)> Calls(TypeDefinition t)
    {
        foreach (var m in t.Methods)
        {
            if (!m.HasBody) continue;
            foreach (var i in m.Body.Instructions)
                if ((i.OpCode.Code == Code.Call || i.OpCode.Code == Code.Callvirt) && i.Operand is MethodReference r) yield return (m, i, r);
        }
    }

    static void Layers(List<(AssemblyDefinition a, bool self, string origin)> loaded)
    {
        var van = loaded.FirstOrDefault(x => x.origin == "バニラ" && x.a.Name.Name == "assembly_valheim").a;
        if (van != null)
        {
            var proj = AllTypes(van.MainModule).FirstOrDefault(t => t.FullName == "Projectile");
            var masks = new List<string>(); int maskCalls = 0;
            bool triggerArg = false, readsIsTrigger = false; int casts = 0;
            if (proj != null)
                foreach (var (m, i, r) in Calls(proj))
                {
                    var tn = r.DeclaringType.FullName;
                    if (tn == "UnityEngine.LayerMask" && r.Name == "GetMask")
                    {
                        maskCalls++;
                        var s = ArrayStrings(Producer(i, 0, m, Targets(m.Body)), i, m, Targets(m.Body));
                        if (s != null) masks.AddRange(s);
                    }
                    if (tn == "UnityEngine.Physics" && (r.Name == "SphereCastAll" || r.Name == "RaycastAll"))
                    {
                        casts++;
                        if (r.Parameters.Any(p => p.ParameterType.FullName == "UnityEngine.QueryTriggerInteraction")) triggerArg = true;
                    }
                    if (tn == "UnityEngine.Collider" && r.Name == "get_isTrigger") readsIsTrigger = true;
                }
            Contract("バニラの弾（Projectile）の当たる層に Default が入る", proj != null && masks.Contains("Default"),
                proj == null ? "Projectile が無い" : $"GetMask {maskCalls} か所: {string.Join(", ", masks.Distinct())}");
            Contract("バニラの弾はトリガーにも当たる（光線にトリガーの指定が無く、isTrigger も見ない）", proj != null && casts > 0 && !triggerArg && !readsIsTrigger,
                $"SphereCastAll/RaycastAll {casts} か所・トリガーの指定 {(triggerArg ? "あり" : "無し")}・isTrigger を読む {(readsIsTrigger ? "あり" : "無し")}");
            // DungeonGrow が環境の箱を Ignore Raycast にした直し（V-743）は、バニラの当たりの表のどれにも Ignore Raycast が名前で入らないことに頼っている
            int all = 0, unresolved = 0; var withIgnore = new List<string>();
            foreach (var t in AllTypes(van.MainModule))
                foreach (var (m, i, r) in Calls(t))
                {
                    if (r.DeclaringType.FullName != "UnityEngine.LayerMask" || r.Name != "GetMask") continue;
                    all++;
                    var tg = Targets(m.Body);
                    var s = ArrayStrings(Producer(i, 0, m, tg), i, m, tg);
                    if (s == null) { unresolved++; continue; }
                    if (s.Contains("Ignore Raycast")) withIgnore.Add($"{t.FullName}::{m.Name}");
                }
            Contract("バニラの当たりの表（GetMask）に Ignore Raycast は名前で入らない", withIgnore.Count == 0 && all > 0,
                $"GetMask {all} か所（層の名前を引けない {unresolved}）" + (withIgnore.Count > 0 ? "・入っている: " + string.Join(", ", withIgnore.Take(3)) : ""));
        }
        // Everheim がトリガーを作るのに、同じ関数で層を決めていない所（Default のまま＝バニラの弾と光線が当たる）
        foreach (var x in loaded.Where(x => x.self))
            foreach (var t in AllTypes(x.a.MainModule))
                foreach (var m in t.Methods)
                {
                    if (!m.HasBody) continue;
                    var tg = Targets(m.Body);
                    bool trig = false, layer = false; Instruction at = null;
                    foreach (var i in m.Body.Instructions)
                    {
                        if ((i.OpCode.Code != Code.Call && i.OpCode.Code != Code.Callvirt) || !(i.Operand is MethodReference r)) continue;
                        if (r.Name == "set_isTrigger" && LdcValue(Producer(i, 0, m, tg)) == 1) { trig = true; at = at ?? i; }
                        if (r.Name == "set_layer" && r.DeclaringType.FullName == "UnityEngine.GameObject") layer = true;
                    }
                    if (trig && !layer)
                        layerIssues.Add(new Issue { Kind = "トリガーの層を決めていない", Ns = "layer", Name = $"{t.Name}::{m.Name}", Owner = "自分",
                            Detail = "isTrigger = true の関数で GameObject.layer を入れていない（Default のままなら、バニラの弾・光線が当たって止まる＝V-743 のタール）",
                            Where = new List<string> { Where(m, at) } });
                }
    }

    static Dictionary<string, string[]> LoadReviewed(string path)
    {
        var d = new Dictionary<string, string[]>();
        if (path == null || !File.Exists(path)) return d;
        foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
        {
            if (line.StartsWith("#") || line.Trim() == "") continue;
            var c = line.Split('\t');
            if (c.Length < 3 || c[0] == "種類") continue;
            d[c[0] + "|" + c[1] + "|" + c[2]] = c;
        }
        return d;
    }

    static string Esc(string s) => s == null ? "null" : "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        var targets = new List<string>(); var scans = new List<string>(); var plugins = new List<string>();
        string json = null, reviewed = null, newOut = null; var R = new Resolver();
        for (int k = 0; k < args.Length; k++)
        {
            switch (args[k])
            {
                case "--target": targets.Add(args[++k]); break;
                case "--scan": scans.Add(args[++k]); break;
                case "--plugins": plugins.Add(args[++k]); break;
                case "--search": R.AddDir(args[++k]); break;
                case "--json": json = args[++k]; break;
                case "--reviewed": reviewed = args[++k]; break;
                case "--new-out": newOut = args[++k]; break;
            }
        }
        var t0 = DateTime.Now;
        var loaded = new List<(AssemblyDefinition a, bool self, string origin)>();
        var selfNames = new HashSet<string>(targets.Select(Path.GetFileNameWithoutExtension), StringComparer.OrdinalIgnoreCase);
        foreach (var f in targets.Concat(scans)) R.AddFile(f);
        var pluginFiles = plugins.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.dll", SearchOption.AllDirectories))
            .Where(f => !selfNames.Contains(Path.GetFileNameWithoutExtension(f))).ToList();
        foreach (var f in pluginFiles) R.AddFile(f);
        int skipped = 0;
        foreach (var (f, self, origin) in targets.Select(f => (f, true, "自分")).Concat(scans.Select(f => (f, false, "バニラ"))).Concat(pluginFiles.Select(f => (f, false, "他のmod"))))
        {
            try { loaded.Add((AssemblyDefinition.ReadAssembly(f, new ReaderParameters { AssemblyResolver = R }), self, origin)); }
            catch (Exception ex) { skipped++; if (self) { selfBroken++; Console.WriteLine($"[netcheck] 自分の dll が読めない {f}: {ex.GetType().Name}"); } }
        }
        foreach (var x in loaded) { try { CollectHashFields(x.a); } catch (Exception ex) { if (x.self) selfBroken++; Console.WriteLine($"[netcheck] 欄の読み取りで落ちた {x.a.Name.Name}: {ex.GetType().Name}"); } }
        foreach (var x in loaded) { try { Scan(x.a, x.self, x.origin); } catch (Exception ex) { if (x.self) selfBroken++; Console.WriteLine($"[netcheck] 読み取りで落ちた {x.a.Name.Name}: {ex.GetType().Name} {ex.Message}"); } }
        try { ResolveWrappers(loaded); } catch (Exception ex) { selfBroken++; Console.WriteLine($"[netcheck] 中継をたどる所で落ちた: {ex.GetType().Name} {ex.Message}"); }

        try { Layers(loaded); } catch (Exception ex) { Console.WriteLine($"[netcheck] 層の突き合わせで落ちた: {ex.GetType().Name} {ex.Message}"); contractFail++; }
        var issues = Judge();
        issues.AddRange(layerIssues);
        var rv = LoadReviewed(reviewed);
        foreach (var i in issues)
            if (rv.TryGetValue(i.Kind + "|" + i.Ns + "|" + i.Name, out var c)) { i.Reviewed = true; i.Verdict = c.Length > 3 ? c[3] : ""; }

        int selfReg = entries.Values.Where(e => e.Ns != "zdo").Sum(e => e.Reg.Count(s => s.Self));
        int selfInv = entries.Values.Where(e => e.Ns != "zdo").Sum(e => e.Inv.Count(s => s.Self));
        int selfW = entries.Values.Where(e => e.Ns == "zdo").Sum(e => e.Reg.Count(s => s.Self));
        int selfR = entries.Values.Where(e => e.Ns == "zdo").Sum(e => e.Inv.Count(s => s.Self));
        Console.WriteLine($"netcheck: 読んだ dll {loaded.Count}（読めない {skipped}）・{(DateTime.Now - t0).TotalSeconds:0.0}秒・" +
            $"自分の RPC 登録 {selfReg}・呼ぶ {selfInv}・ZDO 書く {selfW}・読む {selfR}・鍵の欄 {hashFields.Count}・" +
            $"引けない 自分 {unresolvedSelf.Count}／ほか {unresolvedOther}・読み取りで落ちた関数 {failedMethods}");
        foreach (var w in failedWhere) Console.WriteLine("[netcheck] 読み取りで落ちた " + w);
        var groups = issues.Where(i => !IsInfo(i)).OrderBy(i => i.Owner != "自分").ThenBy(i => i.Reviewed).ThenBy(i => i.Kind).ThenBy(i => i.Ns).ThenBy(i => i.Name, StringComparer.Ordinal);
        foreach (var i in groups)
        {
            if (i.Owner != "自分" && Environment.GetEnvironmentVariable("NETCHECK_ALL") != "1" && i.Owner != "バニラ") continue;
            var mark = i.Owner == "自分" ? (i.Reviewed ? "NET-OK " : "NET ") : (i.Owner == "バニラ" ? "NET-VANILLA " : "NET-OTHER ");
            Console.WriteLine($"{mark}{i.Kind} {i.Ns} \"{i.Name}\": {i.Detail}" + (i.Reviewed ? $"（読み終え: {i.Verdict}）" : ""));
            foreach (var w in i.Where.Take(3)) Console.WriteLine("    " + w);
        }
        foreach (var i in issues.Where(i => IsInfo(i) && i.Owner == "自分" && !i.Reviewed))
            Console.WriteLine($"INFO {i.Kind} {i.Ns} \"{i.Name}\": {i.Detail}" + (i.Where.Count > 0 ? "  " + i.Where[0] : ""));
        if (Environment.GetEnvironmentVariable("NETCHECK_UNRESOLVED") == "1")
            foreach (var u in unresolvedSelf) Console.WriteLine("UNRESOLVED " + u);

        var selfNew = issues.Where(i => !IsInfo(i) && i.Owner == "自分" && !i.Reviewed).ToList();
        int selfOk = issues.Count(i => !IsInfo(i) && i.Owner == "自分" && i.Reviewed);
        int van = issues.Count(i => !IsInfo(i) && i.Owner == "バニラ");
        int oth = issues.Count(i => !IsInfo(i) && i.Owner == "他のmod");
        int info = issues.Count(i => IsInfo(i) && !i.Reviewed);
        Console.WriteLine($"netcheck: Everheim の食い違い 新しい={selfNew.Count} 読み終え={selfOk}・バニラ={van}・他のmod={oth}（NETCHECK_ALL=1 で出す）・知らせ={info}・バニラの前提 PASS={contractPass} FAIL={contractFail}");

        if (newOut != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(newOut)));
            var sb = new StringBuilder("種類\t名前空間\t名前\t判定\t理由\n");
            foreach (var i in selfNew) sb.Append($"{i.Kind}\t{i.Ns}\t{i.Name}\t\t{i.Detail}\n");
            File.WriteAllText(newOut, sb.ToString(), new UTF8Encoding(false));
        }
        if (json != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(json)));
            var sb = new StringBuilder("{\n  \"issues\": [\n");
            sb.Append(string.Join(",\n", issues.Select(i => $"    {{\"kind\": {Esc(i.Kind)}, \"ns\": {Esc(i.Ns)}, \"name\": {Esc(i.Name)}, \"owner\": {Esc(i.Owner)}, \"reviewed\": {(i.Reviewed ? "true" : "false")}, \"detail\": {Esc(i.Detail)}, \"where\": [{string.Join(", ", i.Where.Select(Esc))}]}}")));
            sb.Append("\n  ],\n  \"unresolved_self\": [");
            sb.Append(string.Join(", ", unresolvedSelf.Select(Esc)));
            sb.Append("]\n}\n");
            File.WriteAllText(json, sb.ToString(), new UTF8Encoding(false));
        }
        if (selfBroken > 0)
        {
            Console.WriteLine($"🔴 netcheck: Everheim の読み取りが {selfBroken} か所で欠けた（測り切れていない）。食い違いの数に関わらず終了コード 104");
            return 104;
        }
        return Math.Min(selfNew.Count + contractFail, 100);
    }
}
