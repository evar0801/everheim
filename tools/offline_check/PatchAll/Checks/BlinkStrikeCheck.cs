// 値の試験 BlinkStrikeCheck（375_BlinkStrikeFix・2026-12-05。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Reflection.Emit; using HarmonyLib;
static partial class ValueCheck {
  /// KeenCombat の剣の技 Blink Strike（瞬閃）の着地と、技のキー。
  /// ロジック: BlinkStrikeRules.AcceptKey（16 通り＋名指し）・LandingY（手で書いた表）・StopBeforeWall。
  ///   負の対照の見本: KeenCombat の元の着地（地形があれば地形）は、ダンジョンの中で y&lt;3000（外）・海で海底になる＝友人の症状。
  ///   BepInEx の元のキー判定（ほかのキーが1つでも押されていれば偽）は、W を押したままで偽＝友人の症状。
  /// API: KeenCombat.dll の本物の IL に Everheim の Transpiler を掛け、GetGroundHeight 1 か所・IsDown/IsPressed/IsUp 3 か所が差し替わるか。
  ///   前置きが名前で受ける引数（player・endPos）が ApplyBlinkHit にあるか。KeenCombat が見つからなければ名前を出して FAIL。
  static void BlinkStrikeCheck(Assembly everheim){
    var rules = everheim.GetType("Everheim.BlinkStrikeRules");
    var fix = everheim.GetType("Everheim.BlinkStrikeFix");
    const BindingFlags S = BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    var acc = rules?.GetMethod("AcceptKey", S); var land = rules?.GetMethod("LandingY", S); var wall = rules?.GetMethod("StopBeforeWall", S);
    if (acc == null || land == null || wall == null || fix == null){ fail++; System.Console.WriteLine("FAIL BlinkStrike: BlinkStrikeRules / BlinkStrikeFix が見つからない"); return; }
    int cases = 0, bad = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  BlinkStrike {what}: got {got} want {want}"); } }
    bool A(bool m, bool mods, bool alt, bool altIn) => (bool)acc.Invoke(null, new object[]{ m, mods, alt, altIn });
    (string kind, float y) L(float sy, bool gOk, float gy, bool fOk, float fy, float water = 30f){
      var a = new object[]{ sy, gOk, gy, fOk, fy, water, 0f };
      var k = land.Invoke(null, a); return (k.ToString(), (float)a[6]);
    }
    float W(float wanted, bool hit, float d) => (float)wall.Invoke(null, new object[]{ wanted, hit, d });

    // ── キー: 仕様＝主キーの出来事があり、組み合わせのキーが全部押され、Alt は組み合わせに入っていなければ押されていないこと
    var tf = new[]{ false, true };
    foreach (var m in tf) foreach (var mods in tf) foreach (var alt in tf) foreach (var altIn in tf)
      Eq($"AcceptKey({m},{mods},{alt},{altIn})", A(m, mods, alt, altIn), m && mods && (!alt || altIn));
    Eq("C だけ（W を押して歩いていても、W はこの判定に入らない）", A(true, true, false, false), true);
    Eq("Alt＋C（ExtraSlots のクイックスロット）は出ない", A(true, true, true, false), false);
    Eq("Ctrl＋C の組なのに Ctrl を離している", A(true, false, false, false), false);
    Eq("C を押していない", A(false, true, false, false), false);
    // 元の BepInEx（ModifierKeyTest）の見本: ほかのキーが1つでも押されていれば偽
    Func<bool,bool,bool,bool> orig = (m, mods, other) => m && mods && !other;
    int origRejectsWalking = orig(true, true, true) ? 0 : 1;

    // ── 着地の高さ（手で書いた表・水面 30・ダンジョンの線はバニラの y>3000）
    void LE(string what, (string kind, float y) got, string wk, float wy){ cases++; if (got.kind != wk || Math.Abs(got.y - wy) > 0.001f){ bad++; System.Console.WriteLine($"  BlinkStrike {what}: got {got.kind} {got.y} want {wk} {wy}"); } }
    LE("ダンジョン・床あり", L(5000f, false, 0f, true, 4999.5f), "Interior", 4999.5f);
    LE("ダンジョン・床なし（空中へ出ない）", L(5000f, false, 0f, false, 0f), "InteriorAbort", 5000f);
    LE("ダンジョン・地形が読めても使わない", L(5000f, true, 42f, true, 5001f), "Interior", 5001f);
    LE("陸・地形へ", L(45f, true, 47f, false, 0f), "Ground", 47f);
    LE("海を泳いでいる・海底 -20", L(28.5f, true, -20f, false, 0f), "Sea", 28.5f);
    LE("船の上から海へ", L(32f, true, -50f, false, 0f), "Sea", 32f);
    LE("浅い海・海底が打った高さより上", L(28f, true, 29.5f, false, 0f), "Sea", 29.5f);
    LE("海から岸へ", L(29f, true, 31f, false, 0f), "Ground", 31f);
    LE("地形が読めない", L(50f, false, 0f, false, 0f), "KeepHeight", 50f);
    LE("ちょうど 3000 はダンジョンではない（バニラと同じ）", L(3000f, true, 40f, false, 0f), "Ground", 40f);
    LE("3000.1 はダンジョン・床なし", L(3000.1f, true, 40f, false, 0f), "InteriorAbort", 3000.1f);
    // 元の KeenCombat の見本（地形があれば地形）: ダンジョンで外・海で海底になることを数える
    Func<float,bool,float,float> keen = (sy, gOk, gy) => gOk ? gy : sy;
    int origBug = 0;
    if (keen(5000f, true, 42f) < 3000f) origBug++;       // ダンジョンの外（地上）へ
    if (keen(28.5f, true, -20f) < 0f) origBug++;         // 海底へ

    // ── 壁の手前
    Eq("壁なし", W(10f, false, 0f), 10f);
    Eq("壁 4m → 3.5m", W(10f, true, 4f), 3.5f);
    Eq("壁 0.3m → 0（壁の中へ入らない）", W(10f, true, 0.3f), 0f);
    Eq("壁が遠い（12m）→ 10m を超えない", W(10f, true, 12f), 10f);

    // ── API: KeenCombat の本物の IL に差し替えを掛ける
    string apiNote;
    Assembly keenAsm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(x => x.GetName().Name == "KeenCombat");
    if (keenAsm == null){
      string appdata = Environment.GetEnvironmentVariable("APPDATA") ?? "";
      string p = Path.Combine(appdata, "r2modmanPlus-local", "Valheim", "profiles", "Everheim_1.0", "BepInEx", "plugins", "BhimaJenkins-KeenCombat", "KeenCombat.dll");
      if (File.Exists(p)) keenAsm = Assembly.LoadFrom(p);
    }
    if (keenAsm == null){ bad++; cases++; apiNote = "KeenCombat.dll が見つからない（本番プロファイル）"; System.Console.WriteLine("  BlinkStrike API: " + apiNote); }
    else {
      var sword = keenAsm.GetType("KeenCombat.Skills.SwordSkill"); var input = keenAsm.GetType("KeenCombat.Patches.AttackInputPatch");
      var routine = sword == null ? null : AccessTools.Method(sword, "BlinkRoutine");
      var mn = routine == null ? null : AccessTools.EnumeratorMoveNext(routine);
      var post = input == null ? null : AccessTools.Method(input, "Postfix");
      var hit = sword == null ? null : AccessTools.Method(sword, "ApplyBlinkHit");
      Eq("API BlinkRoutine の MoveNext が見つかる", mn != null, true);
      Eq("API AttackInputPatch.Postfix が見つかる", post != null, true);
      var names = hit?.GetParameters().Select(x => x.Name).ToArray() ?? new string[0];
      Eq("API ApplyBlinkHit に引数 player がある（前置きが名前で受ける）", names.Contains("player"), true);
      Eq("API ApplyBlinkHit に引数 endPos がある", names.Contains("endPos"), true);
      int Swaps(MethodBase m, string tr, string mineName){
        if (m == null) return -1;
        var src = PatchProcessor.GetOriginalInstructions(m);
        var outp = ((IEnumerable<CodeInstruction>)fix.GetMethod(tr, S).Invoke(null, new object[]{ src })).ToList();
        return outp.Count(ci => ci.operand is MethodInfo mi && mi.DeclaringType == fix && (mineName == null || mi.Name == mineName));
      }
      int g = Swaps(mn, "RoutineTranspiler", "GroundHeight");
      int k = Swaps(post, "InputTranspiler", null);
      Eq("API 着地の GetGroundHeight を差し替えた数", g, 1);
      Eq("API キーの IsDown/IsPressed/IsUp を差し替えた数", k, 3);
      // 差し替えた後に元の呼び出しが残っていない
      if (post != null){
        var outp = ((IEnumerable<CodeInstruction>)fix.GetMethod("InputTranspiler", S).Invoke(null, new object[]{ PatchProcessor.GetOriginalInstructions(post) })).ToList();
        Eq("API 元の KeyboardShortcut の判定が残っていない", outp.Count(ci => ci.operand is MethodInfo mi && mi.DeclaringType?.Name == "KeyboardShortcut" && mi.Name.StartsWith("Is")), 0);
      }
      apiNote = $"KeenCombat {keenAsm.GetName().Version} の IL で 着地 {g}・キー {k} か所";
    }
    bool ok = bad == 0 && origRejectsWalking == 1 && origBug == 2;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"BlinkStrike 瞬閃の着地とキー: {cases} 通り・食い違い {bad}（元の作りで症状が出る組: 着地 {origBug}/2・歩きながら {origRejectsWalking}/1）・{apiNote}");
  }
}
