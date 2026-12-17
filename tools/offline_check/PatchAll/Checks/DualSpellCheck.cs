// 値の試験 DualSpellCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  static void DualSpellCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.DualSpell");
    var m = t == null ? null : AccessTools.Method(t, "Decide");
    if (m == null){ fail++; System.Console.WriteLine("FAIL DualSpell: Decide が見つからない"); return; }
    int cases = 0, bad = 0;
    foreach (bool on in new[]{false,true}) foreach (bool charged in new[]{false,true}) foreach (bool ready in new[]{false,true})
    foreach (bool l in new[]{false,true}) foreach (bool r in new[]{false,true}) foreach (int mode in new[]{0,1,2})
    foreach (float dt in new[]{-1f, 0f, 0.5f}) foreach (bool ia in new[]{false,true}){
      cases++;
      int code = Convert.ToInt32(m.Invoke(null, new object[]{ on, charged, ready, l, r, mode, dt, ia }));
      int route = code / 10, next = code % 10;
      bool active = on && charged && ready;
      string why = null;
      if (!active && code != 0) why = "使えない条件なのにガードに手を出した";
      else if (active && route == 0) why = "使える間にガードを通した";
      else if (active && mode == 2 && r && route != 2) why = "右を押し続けているのに右の溜めを続けない";
      else if (active && mode == 2 && !r && (dt > 0f || ia) && route != 3) why = "右を離した後、撃ち終わるまで右の枠を保たない";
      else if (active && mode == 1 && (l || dt > 0f) && route != 1) why = "左の溜めの途中で右に取られた";
      else if (active && mode == 0 && l && route != 1) why = "何もしていないこまで左を押したのに左にならない";
      else if (active && mode == 0 && !l && r && !ia && route != 2) why = "何もしていないこまで右を押したのに右の溜めにならない";
      else if (active && mode == 0 && !l && r && ia && code != 43) why = "攻撃の最中に右を押したのに、離すまで待たない";
      else if (active && mode == 1 && !l && dt <= 0f && r && code != 43) why = "左を撃ち終わった後、押し続けていた右で溜めを始めた（押し直しを待たない）";
      else if (active && mode == 2 && !r && dt <= 0f && !ia && l && code != 44) why = "右を撃ち終わった後、押し続けていた左で溜めを始めた（押し直しを待たない）";
      else if (active && mode == 3 && r && !(l && !ia) && code != 43) why = "押したままの右を離す前に読んだ";
      else if (active && mode == 4 && l && !(r && !ia) && code != 44) why = "押したままの左を離す前に読んだ";
      else if (active && mode == 3 && l && !ia && code != 11) why = "押したままの右があるとき、新しく押した左が使えない";
      else if (active && mode == 4 && r && !ia && code != 22) why = "押したままの左があるとき、新しく押した右が使えない";
      else if (active && route == 2 && next != 2) why = "右の溜めなのに右を覚えない";
      if (why != null){ bad++; if (bad <= 10) System.Console.WriteLine($"FAIL DualSpell on={on} 杖={charged} 右枠={ready} 左={l} 右={r} mode={mode} 溜め={dt} 攻撃中={ia} → {code}: {why}"); }
    }
    // こまの流れ（1こま 0.02秒）
    int N = 160, rf, lf, gf, simBad = 0;
    var none = new bool[N];
    DualSim(m, true, true, none, Hold(N, 10, 80), out rf, out lf, out gf);
    if (rf != 1 || lf != 0 || gf != 0){ simBad++; System.Console.WriteLine($"FAIL DualSpell 流れ①右だけ: 右で撃った={rf} 左で撃った={lf} ガードのこま={gf}"); }
    DualSim(m, true, true, Hold(N, 10, 80), none, out rf, out lf, out gf);
    if (rf != 0 || lf != 1 || gf != 0){ simBad++; System.Console.WriteLine($"FAIL DualSpell 流れ②左だけ: 右={rf} 左={lf} ガード={gf}"); }
    DualSim(m, true, true, Hold(N, 30, 90), Hold(N, 10, 80), out rf, out lf, out gf);
    if (rf != 1 || lf != 0 || gf != 0){ simBad++; System.Console.WriteLine($"FAIL DualSpell 流れ③右の後に左（右が勝つ）: 右={rf} 左={lf} ガード={gf}"); }
    DualSim(m, true, true, Hold(N, 10, 80), Hold(N, 30, 90), out rf, out lf, out gf);
    if (rf != 0 || lf != 1 || gf != 0){ simBad++; System.Console.WriteLine($"FAIL DualSpell 流れ④左の後に右（左が勝つ・ガードしない）: 右={rf} 左={lf} ガード={gf}"); }
    DualSim(m, true, true, none, Hold(N, 10, 13), out rf, out lf, out gf);   // すぐ離した（溜めは 0.06秒）でも撃つ（溜めの割合は小さい）
    if (rf != 1 || gf != 0){ simBad++; System.Console.WriteLine($"FAIL DualSpell 流れ⑤右を短く: 右={rf} ガード={gf}"); }
    DualSim(m, true, false, none, Hold(N, 10, 80), out rf, out lf, out gf);  // 右の枠が空ならガード
    if (rf != 0 || gf == 0){ simBad++; System.Console.WriteLine($"FAIL DualSpell 流れ⑥右の枠が空: 右={rf} ガード={gf}"); }
    // 6（2026-11-27）: 撃ち終わった後も押し続けていた反対のボタンでは溜めない・押し直せば溜める
    int N2 = 260;
    var none2 = new bool[N2];
    DualSim(m, true, true, Hold(N2, 10, 60), Hold(N2, 30, 200), out rf, out lf, out gf);
    if (rf != 0 || lf != 1 || gf != 0){ simBad++; System.Console.WriteLine($"FAIL DualSpell 流れ⑦左を撃った後も右を押し続ける（右は溜めない）: 右={rf} 左={lf} ガード={gf}"); }
    DualSim(m, true, true, Hold(N2, 30, 200), Hold(N2, 10, 60), out rf, out lf, out gf);
    if (rf != 1 || lf != 0 || gf != 0){ simBad++; System.Console.WriteLine($"FAIL DualSpell 流れ⑧右を撃った後も左を押し続ける（左は溜めない）: 右={rf} 左={lf} ガード={gf}"); }
    DualSim(m, true, true, Hold(N2, 10, 60), Or(Hold(N2, 30, 120), Hold(N2, 150, 220)), out rf, out lf, out gf);
    if (rf != 1 || lf != 1 || gf != 0){ simBad++; System.Console.WriteLine($"FAIL DualSpell 流れ⑨右を離して押し直す（右も撃てる）: 右={rf} 左={lf} ガード={gf}"); }
    // 比べる相手: 設定 off（ゲーム本体のまま）で右だけ
    DualSim(m, false, true, none, Hold(N, 10, 80), out rf, out lf, out gf);
    bool control = rf == 0 && gf > 0;
    if (!control) simBad++;
    bool ok = bad == 0 && simBad == 0;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"DualSpell 右クリックをガードか2つ目の魔法か: {cases} 通り・食い違い {bad}／こまの流れ 9 本・食い違い {simBad - (control ? 0 : 1)}（比べる相手 off: 右で撃った {rf}・ガードのこま {gf}）");
  }
}
