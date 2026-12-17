// 値の試験 ScopeOrderCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// 🧪 右クリックをガードにするか2つ目の魔法にするか（DualSpell.Decide・2026-11-26 PoC）。
  /// ①表: 全部の組み合わせで「使えない条件ならガードは触らない／使える間はガードが立たない／押した方の枠で溜める」を見る。
  /// ②こまの流れ: ゲーム本体の SetControls（m_blocking＝blockHold）と UpdateAttackBowDraw（ガードなら溜め -1・-1 は離すまで溜めない・
  ///   押していれば溜める・溜めていて離したら撃つ）を写した見本で、押し方の台本を回し、撃った回数と「撃った瞬間が右の枠か」を数える。
  ///   比べる相手（設定 off＝ゲーム本体のまま）では、右だけ押すとガードが立ち、右の枠では1発も撃てない。
  static int DualSim(MethodInfo m, bool on, bool ready, bool[] left, bool[] right, out int rightFires, out int leftFires, out int guardFrames){
    int mode = 0, inAttack = 0; float dt = 0f; rightFires = 0; leftFires = 0; guardFrames = 0;
    for (int f = 0; f < left.Length; f++){
      bool a = left[f], b = right[f];
      int code = Convert.ToInt32(m.Invoke(null, new object[]{ on, true, ready, a, b, mode, dt, inAttack > 0 }));
      int route = code / 10; mode = code % 10;
      bool attackHold = a, blockHold = b, scope = false;
      if (route == 1){ blockHold = false; }
      else if (route == 2){ attackHold = true; blockHold = false; scope = true; }
      else if (route == 3){ attackHold = false; blockHold = false; scope = true; }
      else if (route == 4){ attackHold = false; blockHold = false; }
      bool blocking = blockHold && inAttack == 0;   // Humanoid.IsBlocking は攻撃中でないことも見る
      if (blocking) guardFrames++;
      if (blockHold){ dt = -1f; }
      else if (dt < 0f){ if (!attackHold) dt = 0f; }
      else if (attackHold && inAttack == 0){ dt += 0.02f; }
      else if (dt > 0f){ if (scope) rightFires++; else leftFires++; dt = 0f; inAttack = 15; }
      if (inAttack > 0) inAttack--;
    }
    return 0;
  }

  static bool[] Or(bool[] a, bool[] b){ var r = new bool[a.Length]; for (int i = 0; i < a.Length; i++) r[i] = a[i] || b[i]; return r; }

  static bool[] Hold(int total, int from, int to){ var r = new bool[total]; for (int i = from; i < to && i < total; i++) r[i] = true; return r; }

  // 仮の品の差し替え（MagicCast.ScopeWeapon・2026-11-27）。HarmonyX は後始末（Finalizer）を前置きと同じ「優先度の高い順」に走らせる
  //（0Harmony.dll の HarmonyManipulator.WriteFinalizerCalls を逆コンパイルして読んだ）。前置きで覚えた値へ戻す形が同じ関数に2つあると、仮の品が手に残る。
  // ①後始末で ScopeWeapon に直接書く差し込みが無いか（BareCast_PlayerAttackInput だけは InputScoped の旗で戻すので除く）を IL で数える
  // ②StartAttack の2つの差し込み（Magic → ScrollCast）の流れを、後始末の順を両方（HarmonyX の順・入れ子の逆順）で回し、残らないか。負の対照に、古い形が残ることを見る
  static IEnumerable<int> IlTokens(MethodInfo m, byte op){
    byte[] il = m.GetMethodBody()?.GetILAsByteArray();
    if (il == null) yield break;
    for (int i = 0; i + 4 < il.Length; i++) if (il[i] == op) yield return BitConverter.ToInt32(il, i + 1);
  }

  static void ScopeOrderCheck(Assembly everheim){
    var mc = everheim.GetType("Everheim.MagicCast");
    var fScope = mc == null ? null : AccessTools.Field(mc, "ScopeWeapon");
    var tScope = mc == null ? null : mc.GetNestedType("Scope", BindingFlags.NonPublic | BindingFlags.Public);
    var push = mc == null ? null : AccessTools.Method(mc, "Push");
    var pop = mc == null ? null : AccessTools.Method(mc, "Pop");
    if (fScope == null || tScope == null || push == null || pop == null){ fail++; System.Console.WriteLine("FAIL ScopeOrder: MagicCast の ScopeWeapon・Scope・Push・Pop のどれかが無い"); return; }
    Type[] types; try { types = everheim.GetTypes(); } catch (ReflectionTypeLoadException e){ types = e.Types.Where(x => x != null).ToArray(); }
    var direct = new List<string>(); int pops = 0;
    foreach (var t in types){
      var fin = t.GetMethod("Finalizer", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
      if (fin == null) continue;
      bool writes = false, popUse = false;
      foreach (int tok in IlTokens(fin, 0x80)){ try { if (fin.Module.ResolveField(tok) == fScope) writes = true; } catch { } }
      foreach (int tok in IlTokens(fin, 0x28)){ try { if (fin.Module.ResolveMethod(tok) == pop) popUse = true; } catch { } }
      if (popUse) pops++;
      if (writes && t.FullName != "Everheim.BareCast_PlayerAttackInput") direct.Add(t.Name);
    }
    foreach (var n in direct) System.Console.WriteLine($"  ScopeOrder 後始末で ScopeWeapon に直接書いている: {n}（MagicCast.Push / Pop にする）");

    object Get() => fScope.GetValue(null);
    void Set(object v) => fScope.SetValue(null, v);
    object None() => Activator.CreateInstance(tScope);
    var x = new ItemDrop.ItemData(); var y = new ItemDrop.ItemData(); var outer = new ItemDrop.ItemData();
    int cases = 0, bad = 0;
    foreach (bool fifo in new[]{ true, false })                 // true＝HarmonyX の順（Magic の後始末が先）
    foreach (object start in new object[]{ null, outer })       // 外の差し込みが立てていたか（素手の溜めの入力の間など）
    foreach (bool magicSwaps in new[]{ false, true })           // Magic_Humanoid_StartAttack が仮の品を立てる
    foreach (bool scrollWants in new[]{ false, true }){         // ScrollCast_StartAttack が素手の杖を立てたい（空のときだけ立てる）
      cases++;
      Set(start);
      object a = magicSwaps ? push.Invoke(null, new object[]{ x }) : None();
      object b = Get() == null && scrollWants ? push.Invoke(null, new object[]{ y }) : None();
      object during = Get();
      if (fifo){ pop.Invoke(null, new[]{ a }); pop.Invoke(null, new[]{ b }); } else { pop.Invoke(null, new[]{ b }); pop.Invoke(null, new[]{ a }); }
      object after = Get();
      object wantDuring = magicSwaps ? x : (start == null && scrollWants ? y : start);
      string why = !ReferenceEquals(after, start) ? "攻撃の後に差し替えが残った" : !ReferenceEquals(during, wantDuring) ? "攻撃の間に見せる品が違う" : null;
      if (why != null){ bad++; if (bad <= 6) System.Console.WriteLine($"  ScopeOrder 順={(fifo ? "HarmonyX" : "逆")} 外={(start != null)} Magic={magicSwaps} 素手={scrollWants}: {why}"); }
    }
    // 負の対照: 前置きで覚えた値へ戻す古い形は、HarmonyX の順で仮の品が残る（この試験が残りを見つけられること）
    Set(null);
    object sa = Get(); Set(x);   // Magic の前置き: 覚えて立てる
    object sb = Get();           // ScrollCast の前置き: 空でないので立てず、覚えるだけ
    Set(sa); Set(sb);            // 後始末を前置きと同じ順で
    bool negLeak = ReferenceEquals(Get(), x);
    Set(null);
    bool ok = bad == 0 && negLeak && direct.Count == 0 && pops >= 7;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"ScopeOrder 仮の品の差し替えが後始末の順で残らない: {cases} 通り・食い違い {bad}・古い形は残る={negLeak}（負の対照）・後始末の直書き {direct.Count}・Pop で戻す後始末 {pops}");
  }
}
