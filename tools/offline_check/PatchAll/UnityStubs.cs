// Unity の内部呼び出し（icall）を「何もせず 0 を返す」代役でまとめて登録する。
// Unity の外の Mono では icall が登録されておらず、それを呼ぶメソッドを JIT した時点で MissingMethodException になるため。
// 🔴 代役は 0／null／false を返すだけ。Unity の挙動（物理・Transform・Time 等）を真似しない。値の試験ではこれを前提に読む。
using System; using System.IO; using System.Reflection; using System.Runtime.InteropServices;
static class UnityStubs {
  [DllImport("kernel32")] static extern IntPtr VirtualAlloc(IntPtr a, UIntPtr size, uint type, uint protect);
  [DllImport("mono-2.0-bdwgc", CallingConvention = CallingConvention.Cdecl)] static extern void mono_add_internal_call(string name, IntPtr fn);
  public static int Register(string managedDir){
    // xor eax,eax ; xorps xmm0,xmm0 ; ret  （整数も浮動小数も 0 を返す）
    var code = new byte[]{ 0x31,0xC0, 0x0F,0x57,0xC0, 0xC3 };
    var p = VirtualAlloc(IntPtr.Zero, (UIntPtr)4096, 0x3000, 0x40);
    Marshal.Copy(code, 0, p, code.Length);
    int n = 0;
    foreach (var f in Directory.GetFiles(managedDir, "UnityEngine*.dll")){
      Type[] ts; try { ts = Assembly.LoadFrom(f).GetTypes(); } catch (ReflectionTypeLoadException e){ ts = e.Types; } catch { continue; }
      foreach (var t in ts){
        if (t == null) continue;
        MethodBase[] ms; try { ms = t.GetMethods(BindingFlags.DeclaredOnly|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance); } catch { continue; }
        foreach (var m in ms){
          if ((m.GetMethodImplementationFlags() & MethodImplAttributes.InternalCall) == 0) continue;
          mono_add_internal_call(t.FullName.Replace('+','/') + "::" + m.Name, p); n++;
        }
        foreach (var c in t.GetConstructors(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance)){
          if ((c.GetMethodImplementationFlags() & MethodImplAttributes.InternalCall) == 0) continue;
          mono_add_internal_call(t.FullName.Replace('+','/') + "::.ctor", p); n++;
        }
      }
    }
    return n;
  }
}
