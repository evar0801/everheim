// 値の試験 MajesticCapCheck（荘厳な兜の上限を 12→16・2026-12-05。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.Linq; using System.Reflection; using HarmonyLib;
static partial class ValueCheck {
  /// 作者の選択式「平地まで伸ばす」: 品質13〜16 は平地の素材・防御は1段ごとに +2（品質16で 42）。
  /// ロジック（期待は手で書いた）: 最大品質 16・品質5〜16 のどれも足す素材の合計が 0 でない（0 だとタダで上がる）・品質13〜16 は BlackMetal/LinenThread/Needle だけ・
  ///   品質5〜12 は前の表のまま・防御 12/34/42。
  /// 負の対照の見本: 前の配列（長さ13）のまま上限だけ 16 にすると、GetAmount は配列の外を 0 にするので品質13〜16 がタダになる。
  static void MajesticCapCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.BlackForestLines");
    const BindingFlags S = BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    var cost = t?.GetMethod("MajesticCost", S); var total = t?.GetMethod("MajesticTotal", S); var armor = t?.GetMethod("MajesticArmor", S);
    var maxF = t?.GetField("MajMaxQuality", S);
    if (cost == null || total == null || armor == null || maxF == null){ fail++; System.Console.WriteLine("FAIL MajesticCap: BlackForestLines の MajesticCost/Total/Armor/MajMaxQuality が見つからない"); return; }
    int cases = 0, bad = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  MajesticCap {what}: got {got} want {want}"); } }
    int C(string m, int q) => (int)cost.Invoke(null, new object[]{ m, q });
    int T(int q) => (int)total.Invoke(null, new object[]{ q });
    float A(int q) => (float)armor.Invoke(null, new object[]{ q });
    int max = (int)maxF.GetValue(null);

    Eq("最大品質", max, 16);
    for (int q = 5; q <= max; q++) Eq($"品質{q} の足す素材が 0 でない（タダで上がらない）", T(q) > 0, true);
    Eq("最大より上（品質17）は 0", T(17), 0);
    // 品質13〜16（平地）: 手で書いた期待
    var plains = new Dictionary<string,int[]>{ { "BlackMetal", new[]{100,200,300,400} }, { "LinenThread", new[]{20,40,60,80} }, { "Needle", new[]{10,20,30,40} } };
    foreach (var kv in plains) for (int i = 0; i < 4; i++) Eq($"品質{13+i} の {kv.Key}", C(kv.Key, 13+i), kv.Value[i]);
    foreach (var m in new[]{ "Iron", "ElderBark", "WitheredBone", "Silver", "WolfPelt", "Obsidian" }) for (int q = 13; q <= 16; q++) Eq($"品質{q} に前の段の {m} は要らない", C(m, q), 0);
    // 前の表のまま（黒い森〜山）
    Eq("品質5 の鉄", C("Iron", 5), 100); Eq("品質8 の鉄", C("Iron", 8), 400);
    Eq("品質9 の銀", C("Silver", 9), 100); Eq("品質12 の黒曜石", C("Obsidian", 12), 100);
    foreach (var m in plains.Keys) for (int q = 5; q <= 12; q++) Eq($"品質{q} に平地の {m} は要らない", C(m, q), 0);
    Eq("表に無い素材は 0", C("Wood", 13), 0);
    // 防御
    Eq("品質1 の防御", A(1), 12f); Eq("品質12 の防御", A(12), 34f); Eq("品質16 の防御", A(16), 42f);

    // 負の対照: 前の配列（長さ13）＋上限 16
    Func<int[], int, int> getAmount = (a, q) => q >= 0 && q < a.Length ? a[q] : 0;   // BlackForestLines_GetAmount と同じ
    var oldIron = new[]{ 0,0,0,0,0,100,200,300,400,0,0,0,0 }; var oldSilver = new[]{ 0,0,0,0,0,0,0,0,0,100,200,300,400 };
    int freeBefore = 0; for (int q = 13; q <= 16; q++) if (getAmount(oldIron, q) + getAmount(oldSilver, q) == 0) freeBefore++;

    bool ok = bad == 0 && freeBefore == 4;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"MajesticCap 荘厳な兜を品質16まで: {cases} 通り・食い違い {bad}（前の配列のまま上限だけ上げるとタダになる品質 {freeBefore}/4）");
  }
}
