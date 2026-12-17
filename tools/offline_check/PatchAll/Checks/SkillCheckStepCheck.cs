// 値の試験 SkillCheckStepCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  // スキルチェックの進み（SkillCheckRun・2026-11-27）。①重いこま（0.54 秒）でも針が範囲を飛び越えない（1こまの上限 MaxStep）
  // ②台本の skillpress が押した角度（pressAt）で判定すれば、こまの粗さ（10〜60fps）に依らず great は Great。
  // ③（2026-12-05・友人「ぴったり止められなくて（ラグがある）絶対食らう」）人が押したときは、画面に出ていた針で判定する（JudgeSpan）。
  //   画面の針が大成功の帯にあるこまで押せば、10〜60fps のどれでも Great。負の対照: 直す前の形（このこまで進めた後の針1点で判定）を
  //   見本の側で計算すると、10fps・20fps で外れる回がある。早すぎ・遅すぎは今までどおり失敗。
  static void SkillCheckStepCheck(Assembly everheim){
    var tSpec = everheim.GetType("Everheim.SkillCheckSpec");
    var tRun = everheim.GetType("Everheim.SkillCheckRun");
    var tLay = everheim.GetType("Everheim.SkillCheckLayout");
    var step = tRun == null ? null : tRun.GetMethod("Step", new[]{ typeof(float), typeof(bool), typeof(float) });
    var step4 = tRun == null ? null : tRun.GetMethod("Step", new[]{ typeof(float), typeof(bool), typeof(float), typeof(float) });
    var agoDeg = tRun == null ? null : tRun.GetMethod("AgoDeg");
    var span = tLay == null ? null : tLay.GetMethod("JudgeSpan");
    if (tSpec == null || tRun == null || step == null || step.GetParameters().Length != 3 || span == null || step4 == null || agoDeg == null){ fail++; System.Console.WriteLine("FAIL SkillCheckStep: SkillCheckSpec・SkillCheckRun・Step(dt, 押した, 角度)・JudgeSpan のどれかが無い"); return; }
    object NewRun(int seed, float grace = 0.03f){
      object s = Activator.CreateInstance(tSpec);
      tSpec.GetField("Seed").SetValue(s, (int?)seed);
      tSpec.GetField("RotationSeconds").SetValue(s, (float?)0.8f);
      tSpec.GetField("WarningSeconds").SetValue(s, (float?)0f);
      tSpec.GetField("MinReactSeconds").SetValue(s, (float?)0.3f);
      tSpec.GetField("GreatFraction").SetValue(s, (float?)0.03f);
      tSpec.GetField("GoodFraction").SetValue(s, (float?)0.13f);
      tSpec.GetField("PressGraceSeconds").SetValue(s, (float?)grace);
      return Activator.CreateInstance(tRun, s);
    }
    float Prog(object r) => (float)tRun.GetProperty("Progress").GetValue(r);
    bool IsDone(object r) => (bool)tRun.GetProperty("Done").GetValue(r);
    string Res(object r) => tRun.GetProperty("Result").GetValue(r).ToString();
    object Lay(object r) => tRun.GetProperty("Layout").GetValue(r);
    float LF(object l, string n){ var f = tLay.GetField(n); if (f != null) return (float)f.GetValue(l); return (float)tLay.GetProperty(n).GetValue(l); }
    string JudgeAt(object l, float deg) => tLay.GetMethod("Judge").Invoke(l, new object[]{ deg }).ToString();
    int cases = 0, bad = 0;
    void Eq(string what, string got, string want){ cases++; if (got != want){ bad++; if (bad <= 8) System.Console.WriteLine($"  SkillCheckStep {what}: got {got} want {want}"); } }

    { var r = NewRun(1); step.Invoke(r, new object[]{ 0.54f, false, -1f }); cases++;
      if (Prog(r) > 45.01f || IsDone(r)){ bad++; System.Console.WriteLine($"  SkillCheckStep 重いこま 0.54 秒: 進んだ {Prog(r):0.0} 度・終わった={IsDone(r)}（45 度まで・終わらないはず）"); } }

    // ── JudgeSpan の表（範囲 100〜110 が大成功・110〜157 が成功）──
    { object l = Activator.CreateInstance(tLay);
      tLay.GetField("StartDeg").SetValue(l, 100f); tLay.GetField("GreatDeg").SetValue(l, 10f); tLay.GetField("GoodDeg").SetValue(l, 47f);
      string S(float a, float b) => span.Invoke(l, new object[]{ a, b }).ToString();
      Eq("間 大成功の中", S(102, 105), "Great"); Eq("間 大成功へ入るこま", S(90, 101), "Great"); Eq("間 成功の中", S(120, 130), "Good");
      Eq("間 大成功と成功にまたがる", S(105, 120), "Great"); Eq("間 成功の終わりへ掛かる", S(150, 170), "Good");
      Eq("間 早すぎ", S(60, 99.9f), "Fail"); Eq("間 遅すぎ", S(157, 170), "Fail"); Eq("間 逆向きに渡しても同じ", S(105, 102), "Great"); }

    // ── ② 台本が角度を渡す（今までどおり）──
    foreach (float fps in new[]{ 10f, 20f, 30f, 60f })
    for (int seed = 1; seed <= 40; seed++){
      var r = NewRun(seed); float dt = 1f / fps; int guard = 0; bool pressed = false;
      while (!IsDone(r) && guard++ < 10000){
        float target = LF(Lay(r), "StartDeg") + 0.01f, p0 = Prog(r), next = p0 + 360f * Math.Min(dt, 0.1f) / 0.8f;
        bool cross = !pressed && p0 < target && next >= target;
        if (cross) pressed = true;
        step.Invoke(r, new object[]{ dt, cross, cross ? target : -1f });
      }
      Eq($"角度で押した fps={fps} 種={seed}", Res(r), "Great");
    }

    // ── ③ 人が押す: 画面に出ていた針（前のこまの角度）が大成功の帯の中に入ったこまで押す ──
    int oldMiss10 = 0, oldMiss20 = 0;
    foreach (float fps in new[]{ 10f, 20f, 30f, 60f })
    for (int seed = 1; seed <= 40; seed++){
      var r = NewRun(seed); float dt = 1f / fps; int guard = 0; bool pressed = false; string oldForm = null;
      while (!IsDone(r) && guard++ < 10000){
        object l = Lay(r); float p0 = Prog(r);
        // 画面の針が大成功の帯の中（帯が1こまより細いときは、帯を通り過ぎる直前のこま）
        float frame = 360f * Math.Min(dt, 0.1f) / 0.8f;
        bool see = !pressed && p0 >= LF(l, "StartDeg") - frame && p0 < LF(l, "StartDeg") + LF(l, "GreatDeg") && p0 + frame >= LF(l, "StartDeg");
        if (see){ pressed = true; oldForm = JudgeAt(l, Math.Min(p0 + frame, 360f)); }   // 直す前: 進めた後の針1点
        step.Invoke(r, new object[]{ dt, see, -1f });
      }
      Eq($"人が画面の大成功で押した fps={fps} 種={seed}", Res(r), "Great");
      if (fps == 10f && oldForm != "Great") oldMiss10++;
      if (fps == 20f && oldForm != "Great") oldMiss20++;
    }

    // ── 早すぎ（60 度前）・遅すぎ（帯の終わりから猶予 13.5 度を越えた 15 度）は失敗（何でも通すようにしていない）──
    foreach (float fps in new[]{ 30f, 60f })
    for (int seed = 1; seed <= 20; seed++){
      foreach (string when in new[]{ "早すぎ", "遅すぎ" }){
        var r = NewRun(seed); float dt = 1f / fps; int guard = 0; bool pressed = false;
        while (!IsDone(r) && guard++ < 10000){
          object l = Lay(r); float p0 = Prog(r);
          bool go = !pressed && (when == "早すぎ" ? p0 >= LF(l, "StartDeg") - 60f : p0 >= LF(l, "StartDeg") + LF(l, "GreatDeg") + LF(l, "GoodDeg") + 15f);   // 表示の遅れの猶予（0.03 秒＝13.5 度）より遅い
          if (go) pressed = true;
          step.Invoke(r, new object[]{ dt, go, -1f });
        }
        Eq($"{when} fps={fps} 種={seed}", Res(r), "Fail");
      }
    }

    // ── ④（2026-12-05 J-13・作者「入力の反応をしっかりさせよう」）押した瞬間の時刻（こまの終わりから何秒前か）で判定する ──
    { float A(float b, float pr, float ago, float dt) => (float)agoDeg.Invoke(null, new object[]{ b, pr, ago, 0.8f, dt });
      Eq("AgoDeg こまの中ほど", A(100f, 145f, 0.05f, 0.1f).ToString("0.0"), "122.5"); Eq("AgoDeg こまの終わり", A(100f, 145f, 0f, 0.1f).ToString("0.0"), "145.0");
      Eq("AgoDeg こまの初めより前は初めに収める", A(100f, 145f, 0.12f, 0.1f).ToString("0.0"), "100.0");
      Eq("AgoDeg 古すぎる時刻は使わない", A(100f, 145f, 0.2f, 0.1f).ToString("0.0"), "-1.0"); Eq("AgoDeg 負は使わない", A(100f, 145f, -0.01f, 0.1f).ToString("0.0"), "-1.0"); }
    int jitterLate = 0;
    foreach (float fps in new[]{ 10f, 20f, 30f, 60f })
    for (int seed = 1; seed <= 40; seed++){
      foreach (string when in new[]{ "大成功の真ん中", "成功の帯を越えた直後" }){
        var r = NewRun(seed); float dt = 1f / fps; int guard = 0; bool pressed = false; string spanForm = null;
        while (!IsDone(r) && guard++ < 10000){
          object l = Lay(r); float p0 = Prog(r); float frame = 360f * Math.Min(dt, 0.1f) / 0.8f;
          float target = when == "大成功の真ん中" ? LF(l, "StartDeg") + LF(l, "GreatDeg") * 0.5f : LF(l, "StartDeg") + LF(l, "GreatDeg") + LF(l, "GoodDeg") + 360f * 0.03f / 0.8f + 2f;
          bool go = !pressed && p0 < target && p0 + frame >= target;
          float ago = go ? (p0 + frame - target) * 0.8f / 360f : -1f;
          if (go){ pressed = true; spanForm = span.Invoke(l, new object[]{ Math.Max(0f, p0 - 360f * 0.03f / 0.8f), Math.Min(p0 + frame, 360f) }).ToString(); }
          step4.Invoke(r, new object[]{ dt, go, -1f, ago });
        }
        Eq($"押した瞬間の時刻 {when} fps={fps} 種={seed}", Res(r), when == "大成功の真ん中" ? "Great" : "Fail");
        if (when != "大成功の真ん中" && spanForm != "Fail") jitterLate++;   // 時刻を使わない形（J-3）だと、こまが粗いと遅すぎても通る
      }
    }

    bool ok = bad == 0 && oldMiss10 > 0 && oldMiss20 > 0 && jitterLate > 0;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"SkillCheckStep 重いこまで飛び越えない・押した角度で判定・画面の針で判定・押した瞬間の時刻で判定: {cases} 通り・食い違い {bad}・直す前の形だと外れる回 10fps {oldMiss10}/40・20fps {oldMiss20}/40・時刻を使わないと遅すぎても通る回 {jitterLate}（負の対照）");
  }
}
