// 値の試験 BountyRulesCheck（279_Bounty の追い直し・2026-12-05。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection; using HarmonyLib;
static partial class ValueCheck {
  /// 友人「クエストの討伐対象が透明になったりそもそもいなかったりする(ハルドールの宝箱も同じく)」。
  /// ロジック: BountyRules.ForceShow（16 通り＋名指し）・Lift（手で書いた表）・RetreatAllowed（4 通り）。
  ///   負の対照の見本: 直す前の出しっぱなし（見通しを見ない）は、岩の向こうの本命でバーを出す＝「透明な敵」。
  /// API: EpicLoot.dll の当て先（BountyTarget.Initialize・TreasureMapChest.Setup）が名前で引けるか。MobRetreat.Tick に Bounty_NoRetreat の前置きが当たっているか。
  static void BountyRulesCheck(Assembly everheim){
    var r = everheim.GetType("Everheim.BountyRules");
    const BindingFlags S = BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    var fs = r?.GetMethod("ForceShow", S); var lift = r?.GetMethod("Lift", S); var ret = r?.GetMethod("RetreatAllowed", S);
    if (fs == null || lift == null || ret == null){ fail++; System.Console.WriteLine("FAIL BountyRules: BountyRules が見つからない"); return; }
    int cases = 0, bad = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  BountyRules {what}: got {got} want {want}"); } }
    bool F(bool m, float sq, float d, bool losOn, bool clear) => (bool)fs.Invoke(null, new object[]{ m, sq, d, losOn, clear });
    (bool ok, float y) L(float y, bool fOk, float fy, float max){ var a = new object[]{ y, fOk, fy, max, 0f }; bool ok = (bool)lift.Invoke(null, a); return (ok, (float)a[4]); }
    bool R(bool bounty, bool on) => (bool)ret.Invoke(null, new object[]{ bounty, on });

    // ── 出しっぱなし: 仕様＝印があり・ShowDistance(40) 以内・見通しの確かめが切ってあるか見通せる
    var tf = new[]{ false, true };
    foreach (var m in tf) foreach (var near in tf) foreach (var losOn in tf) foreach (var clear in tf){
      float sq = near ? 30f*30f : 50f*50f;
      Eq($"ForceShow(印{m},近{near},見通し確認{losOn},見通せる{clear})", F(m, sq, 40f, losOn, clear), m && near && (!losOn || clear));
    }
    Eq("岩の向こう 20m の本命（見通せない）は出しっぱなしにしない", F(true, 400f, 40f, true, false), false);
    Eq("見えている 20m の本命は出しっぱなし", F(true, 400f, 40f, true, true), true);
    Eq("ちょうど 40m は出さない（未満だけ）", F(true, 1600f, 40f, true, true), false);
    Func<bool,float,float,bool> before = (m, sq, d) => m && sq < d * d;   // 直す前（見通しを見ない）
    int beforeBug = before(true, 400f, 40f) ? 1 : 0;                    // 岩の向こうでも出していた

    // ── 埋まり: 上の床が 0.5m を超えて上・max(4) 以内なら床へ
    void LE(string what, (bool ok, float y) got, bool wok, float wy){ cases++; if (got.ok != wok || Math.Abs(got.y - wy) > 0.001f){ bad++; System.Console.WriteLine($"  BountyRules {what}: got {got.ok} {got.y} want {wok} {wy}"); } }
    LE("地面の上（床＝今の高さ）", L(40f, true, 40f, 4f), false, 40f);
    LE("床が 0.3m 上（草・小石）は動かさない", L(40f, true, 40.3f, 4f), false, 40f);
    LE("岩に 2m 埋まっている → 岩の上へ", L(40f, true, 42f, 4f), true, 42f);
    LE("ちょうど 4m は出す", L(40f, true, 44f, 4f), true, 44f);
    LE("10m 上の床（木・崖の上）は動かさない", L(40f, true, 50f, 4f), false, 40f);
    LE("床が見つからない", L(40f, false, 0f, 4f), false, 40f);
    LE("LiftMax 0 は出さない", L(40f, true, 42f, 0f), false, 40f);
    LE("床が下（宙に浮いている）は動かさない", L(40f, true, 38f, 4f), false, 40f);

    // ── 離れる
    Eq("クエストの生き物・直しあり → 離れない", R(true, true), false);
    Eq("クエストの生き物・直しなし → 離れる（前の動き）", R(true, false), true);
    Eq("普通の敵・直しあり → 離れる", R(false, true), true);
    Eq("普通の敵・直しなし → 離れる", R(false, false), true);

    // ── API
    string note;
    Assembly el = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(x => x.GetName().Name == "EpicLoot");
    if (el == null){
      string p = Path.Combine(Environment.GetEnvironmentVariable("APPDATA") ?? "", "r2modmanPlus-local", "Valheim", "profiles", "Everheim_1.0", "BepInEx", "plugins", "RandyKnapp-EpicLoot", "EpicLoot.dll");
      try { if (File.Exists(p)) el = Assembly.LoadFrom(p); } catch (Exception ex){ System.Console.WriteLine("  BountyRules EpicLoot.dll が読めない: " + ex.GetType().Name); }
    }
    if (el == null){ cases++; bad++; note = "EpicLoot.dll が見つからない"; System.Console.WriteLine("  BountyRules API: " + note); }
    else {
      var bt = el.GetType("EpicLoot.Adventure.BountyTarget"); var tc = el.GetType("EpicLoot.Adventure.TreasureMapChest");
      Eq("API BountyTarget.Initialize が引ける", bt != null && AccessTools.Method(bt, "Initialize") != null, true);
      Eq("API BountyTarget.Reinitialize が引ける", bt != null && AccessTools.Method(bt, "Reinitialize") != null, true);
      Eq("API TreasureMapChest.Setup が引ける", tc != null && AccessTools.Method(tc, "Setup") != null, true);
      note = $"EpicLoot {el.GetName().Version}";
    }
    var mr = everheim.GetType("Everheim.MobRetreat");
    var tick = mr == null ? null : AccessTools.Method(mr, "Tick");
    var info = tick == null ? null : Harmony.GetPatchInfo(tick);
    Eq("API MobRetreat.Tick に Bounty_NoRetreat の前置きが当たっている", info != null && info.Prefixes.Any(q => q.PatchMethod.DeclaringType?.Name == "Bounty_NoRetreat"), true);
    Eq("API MobRetreat.Tick の前置きの引数名 ai が元にある", tick != null && tick.GetParameters().Any(x => x.Name == "ai"), true);

    bool ok = bad == 0 && beforeBug == 1;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"BountyRules クエストの対象と宝箱の見え方: {cases} 通り・食い違い {bad}（直す前の作りで岩の向こうにバーが出る組 {beforeBug}/1）・{note}");
  }
}
