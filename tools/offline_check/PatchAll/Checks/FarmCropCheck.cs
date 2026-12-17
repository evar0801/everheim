// 値の試験 FarmCropCheck（ロジックテスト・2026-12-05）
// 友人「キノコ,クラウドベリー栽培できない」
// 呼ぶのは Everheim.FarmRules（More・BiomeFor・IsFarmPickable）だけ。期待は手で書いた:
//   ・足す苗は赤・黄・青のキノコとクラウドベリーの4つ。育った姿はバニラの摘める物（Pickable_Mushroom・Pickable_Mushroom_yellow・Pickable_Mushroom_blue・CloudberryBush）、
//     材料はその実（Mushroom・MushroomYellow・MushroomBlue・Cloudberry）。名前は sources.tsv（pick の行）で確かめた。
//   ・場所: キノコはニンジンの苗と同じ・クラウドベリーは大麦の苗と同じ・ベリーは草原＋黒い森（前から）・AnyBiome なら全部。
//   ・植えた物の実を早く戻すのは、ベリー2種と足した4種の育った姿だけ（野生の木や他の摘める物は入れない）。
using System; using System.Collections.Generic; using System.Linq; using System.Reflection; using HarmonyLib;
static partial class ValueCheck {
  static void FarmCropCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.FarmRules");
    var more = t == null ? null : AccessTools.Field(t, "More");
    var biome = t == null ? null : AccessTools.Method(t, "BiomeFor");
    var isFarm = t == null ? null : AccessTools.Method(t, "IsFarmPickable");
    if (more == null || biome == null || isFarm == null){ fail++; System.Console.WriteLine("FAIL FarmCrop: FarmRules が見つからない"); return; }

    // ① 表: 苗 → 育った姿・材料・どの苗に合わせるか
    var want = new Dictionary<string, (string grown, string item, int kind)>{
      { "Everheim_sapling_mushroom", ("Pickable_Mushroom", "Mushroom", 1) },
      { "Everheim_sapling_mushroom_yellow", ("Pickable_Mushroom_yellow", "MushroomYellow", 1) },
      { "Everheim_sapling_mushroom_blue", ("Pickable_Mushroom_blue", "MushroomBlue", 1) },
      { "Everheim_sapling_cloudberry", ("CloudberryBush", "Cloudberry", 2) },
      { "Everheim_sapling_lingonberry", ("LingonberryBush", "Lingonberry", 2) } };   // 2026-12-11 友人「リンゴンベリーが植えられない」
    var arr = (Array)more.GetValue(null);
    int bad = 0; var seen = new HashSet<string>();
    foreach (object c in arr){
      string sap = (string)AccessTools.Field(c.GetType(), "Sapling").GetValue(c);
      string grown = (string)AccessTools.Field(c.GetType(), "Grown").GetValue(c);
      string item = (string)AccessTools.Field(c.GetType(), "Item").GetValue(c);
      int kind = (int)AccessTools.Field(c.GetType(), "Kind").GetValue(c);
      if (!want.TryGetValue(sap, out var w) || w.grown != grown || w.item != item || w.kind != kind || !seen.Add(sap)){ bad++; System.Console.WriteLine($"  NG FarmCrop 苗 {sap}: {grown}/{item}/{kind}"); }
      if (!sap.StartsWith("Everheim_sapling_")) bad++;   // 切ったワールドで外す・育たない苗の見張りが、この頭で拾う
    }
    if (seen.Count != want.Count) bad++;
    bool ok1 = bad == 0; if (ok1) pass++; else fail++;
    System.Console.WriteLine((ok1 ? "PASS " : "FAIL ") + $"FarmCrop 足す苗の表: {arr.Length} 種・食い違い {bad}");

    // ② 場所: 種類 × AnyBiome × ニンジンと大麦の場所（いろいろな組み合わせ）
    var B = typeof(Heightmap.Biome);
    var M = Heightmap.Biome.Meadows; var F = Heightmap.Biome.BlackForest; var P = Heightmap.Biome.Plains; var S = Heightmap.Biome.Swamp;
    var carrots = new[]{ M | F, M | F | P, M };
    var barleys = new[]{ P, P | M };
    int cases = 0, b2 = 0;
    foreach (int kind in new[]{0,1,2}) foreach (bool any in new[]{false,true}) foreach (var cr in carrots) foreach (var ba in barleys){
      cases++;
      var exp = any ? (Heightmap.Biome)~0 : kind == 1 ? cr : kind == 2 ? ba : (M | F);
      var got = (Heightmap.Biome)biome.Invoke(null, new object[]{ kind, any, cr, ba });
      if (got != exp) b2++;
      if (!any && kind == 2 && (got & S) != 0) b2++;   // 大麦の場所に沼は入らない（見本の組み合わせにも無い）
    }
    bool ok2 = b2 == 0; if (ok2) pass++; else fail++;
    System.Console.WriteLine((ok2 ? "PASS " : "FAIL ") + $"FarmCrop 育つ場所: {cases} 通り・食い違い {b2}");

    // ③ 実を早く戻す摘める物
    var yes = new[]{ "RaspberryBush", "BlueberryBush", "Pickable_Mushroom", "Pickable_Mushroom_yellow", "Pickable_Mushroom_blue", "CloudberryBush", "LingonberryBush" };
    var no = new[]{ "Pickable_Flint", "Pickable_Branch", "Pickable_Mushroom_JotunPuffs", "Pickable_Mushroom_yellowVegvisirSvalt", "Pickable_Dandelion", "Beech1", "", null };
    int b3 = 0;
    foreach (var n in yes) if (!(bool)isFarm.Invoke(null, new object[]{ n })) b3++;
    foreach (var n in no) if ((bool)isFarm.Invoke(null, new object[]{ n })) b3++;
    bool ok3 = b3 == 0; if (ok3) pass++; else fail++;
    System.Console.WriteLine((ok3 ? "PASS " : "FAIL ") + $"FarmCrop 植えた物の実を早く戻す: {yes.Length + no.Length} 件・食い違い {b3}");
  }
}
