// 値の試験 GachaIdentify（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  // 鑑定の3つの口（GachaLimited.Decide・OreFor と EpicLoot のパッチ・2026-11-25）。
  // 作者「…鉄の鑑定はその段より前の装備が80%、今の段の武器か防具が前組んだ限定が0.3%の確率で出てくるやつを20%で…一番弱い鑑定は消費が5コインで…アクセサリー…」
  // 乱数を格子の真ん中で全部流し、割合を数で突き合わせる（見本: 鉄＝前の段 80%・今の段 20%・今の段の中の限定 0.3%／財宝＝限定 10%／装飾品＝差し替え無し）。
  static string FindUp(string rel){
    foreach (var start in new[]{ AppDomain.CurrentDomain.BaseDirectory, Environment.CurrentDirectory })
      for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
        if (File.Exists(Path.Combine(d.FullName, rel))) return Path.Combine(d.FullName, rel);
    return null;
  }
  static void GachaIdentify(Assembly everheim){
    var g = everheim.GetType("Everheim.GachaLimited");
    var decide = g == null ? null : AccessTools.Method(g, "Decide");
    var modeT = everheim.GetType("Everheim.GachaLimited+IdMode");
    if (decide == null || modeT == null){ fail++; System.Console.WriteLine("FAIL Gacha: GachaLimited.Decide / IdMode が見つからない"); return; }
    object Acc = Enum.ToObject(modeT, 0), Iron = Enum.ToObject(modeT, 1), Gold = Enum.ToObject(modeT, 2);
    int D(object m, int tier, bool lim, float a, float b) => (int)decide.Invoke(null, new object[]{ m, tier, lim, a, b });
    // ① 2つの乱数の格子（前の段 200 × 限定 2000＝40 万通り）で、行き先の数を数える
    int[] Count(object m, int tier, bool lim){
      var c = new int[3]; const int NA = 200, NB = 2000;
      for (int i = 0; i < NA; i++){ float a = (i + 0.5f) / NA; for (int j = 0; j < NB; j++) c[D(m, tier, lim, a, (j + 0.5f) / NB)]++; }
      return c;
    }
    var iron = Count(Iron, 4, true);
    Expect("Gacha 鉄の鑑定 一つ前の段 80%（40万通りの数）", iron[1], 320000);
    Expect("Gacha 鉄の鑑定 今の段のまま 20%−限定", iron[0], 80000 - 240);
    Expect("Gacha 鉄の鑑定 限定＝今の段の 0.3%（全体 0.06%）", iron[2], 240);
    // 限定は今の段に残った品からだけ（前の段へ振った乱数の側では限定にならない）
    int prevLim = 0; for (int j = 0; j < 2000; j++) if (D(Iron, 4, true, 0.1f, (j + 0.5f) / 2000) == 2) prevLim++;
    Expect("Gacha 鉄の鑑定 前の段へ振った品は限定にならない", prevLim, 0);
    var ironNoLim = Count(Iron, 1, false);
    Expect("Gacha 鉄の鑑定 限定の無い段（草原）は限定 0", ironNoLim[2], 0);
    Expect("Gacha 鉄の鑑定 限定の無い段でも前の段 80%", ironNoLim[1], 320000);
    var iron0 = Count(Iron, 0, false);
    Expect("Gacha 鉄の鑑定 段0（前が無い）は前へ振らない", iron0[1], 0);
    var gold = Count(Gold, 4, true);
    Expect("Gacha 財宝掘り 限定 10%（今まで通り）", gold[2], 40000);
    Expect("Gacha 財宝掘り 前の段へは振らない", gold[1], 0);
    var acc = Count(Acc, 4, true);
    Expect("Gacha 装飾品の鑑定 差し替えない（限定・前の段 0）", acc[1] + acc[2], 0);

    // ② 鉄の鑑定の鉱石（ハルドールの素材の棚 [V-614] と同じ鉱石）と個数・装飾品のコイン
    var ore = AccessTools.Method(g, "OreFor");
    var want = new Dictionary<Heightmap.Biome, string>{
      { Heightmap.Biome.Meadows, "Flint" }, { Heightmap.Biome.BlackForest, "CopperOre" }, { Heightmap.Biome.Ocean, "CopperOre" },
      { Heightmap.Biome.Swamp, "IronScrap" }, { Heightmap.Biome.Mountain, "SilverOre" }, { Heightmap.Biome.Plains, "BlackMetalScrap" },
      { Heightmap.Biome.Mistlands, "Softtissue" }, { Heightmap.Biome.AshLands, "FlametalOreNew" }, { Heightmap.Biome.DeepNorth, "GoldOre" } };
    int oreBad = 0; foreach (var kv in want) if ((string)ore.Invoke(null, new object[]{ kv.Key }) != kv.Value){ oreBad++; System.Console.WriteLine("  鉱石の取り違え: " + kv.Key); }
    Expect("Gacha 鉄の鑑定 段ごとの鉱石 9 段の食い違い", oreBad, 0);
    int K(string f) => (int)g.GetField(f, BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public).GetValue(null);
    Expect("Gacha 鉄の鑑定 鉱石の個数", K("IronOreAmount"), 5);
    Expect("Gacha 装飾品の鑑定 コイン", K("AccessoryCoins"), 5);
    var tierOf = AccessTools.Method(g, "TierOf");
    int tierBad = 0; int ti = 1;
    foreach (var b in new[]{ Heightmap.Biome.Meadows, Heightmap.Biome.BlackForest, Heightmap.Biome.Swamp, Heightmap.Biome.Mountain, Heightmap.Biome.Plains, Heightmap.Biome.Mistlands, Heightmap.Biome.AshLands, Heightmap.Biome.DeepNorth })
      if ((int)tierOf.Invoke(null, new object[]{ b }) != ti++) tierBad++;
    Expect("Gacha 段の番号（EpicLoot の TierN）の食い違い", tierBad, 0);

    // ③ EpicLoot のパッチ（口の定義と一覧）がコードの値と揃っているか
    string costs = FindUp(Path.Combine("patches", "Everheim", "Everheim_EnchantCosts_TargetedGacha.json"));
    string tiers = FindUp(Path.Combine("patches", "Everheim", "Everheim_LootTables_IdentifyTiers.json"));
    if (costs == null || tiers == null){ fail++; System.Console.WriteLine("FAIL Gacha: patches/Everheim の鑑定のパッチが見つからない"); return; }
    string c = File.ReadAllText(costs), t = File.ReadAllText(tiers);
    string Block(string key){ var mm = System.Text.RegularExpressions.Regex.Match(c, "\"" + key + "\"\\s*:\\s*\\{(.*?)\"Costs\"\\s*:\\s*\\[(.*?)\\]", System.Text.RegularExpressions.RegexOptions.Singleline); return mm.Success ? mm.Groups[1].Value + "|COSTS|" + mm.Groups[2].Value : null; }
    string Costs(string block) => block == null ? "" : System.Text.RegularExpressions.Regex.Replace(block.Substring(block.IndexOf("|COSTS|") + 7), "\\s", "");
    string a = Block("Accessory"), ir = Block("Iron"), go = Block("Gold");
    int ia = c.IndexOf("\"Accessory\""), ii = c.IndexOf("\"Iron\""), ig = c.IndexOf("\"Gold\"");
    Expect("Gacha パッチ 口の並び 装飾品→鉄→財宝", ia > 0 && ia < ii && ii < ig ? 1 : 0, 1);
    Expect("Gacha パッチ 装飾品の鑑定はコイン5だけ", Costs(a) == "{\"Item\":\"Coins\",\"Amount\":5}" ? 1 : 0, 1);
    Expect("Gacha パッチ 鉄の鑑定は鉄の報奨印（鉱石はコードが足す）", Costs(ir) == "{\"Item\":\"IronBountyToken\",\"Amount\":1}" ? 1 : 0, 1);
    Expect("Gacha パッチ 財宝掘りは今まで通り（コイン100＋金の報奨印5）", Costs(go) == "{\"Item\":\"Coins\",\"Amount\":100},{\"Item\":\"GoldBountyToken\",\"Amount\":5}" ? 1 : 0, 1);
    string set = (string)g.GetField("AccessorySet", BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public).GetValue(null);
    int accLists = a == null ? 0 : System.Text.RegularExpressions.Regex.Matches(a, "\\[\"" + set + "\"\\]").Count;
    Expect("Gacha パッチ 装飾品の鑑定の一覧は10の段すべて装飾品だけ", accLists, 10);
    int ironLists = 0; for (int k = 0; k <= 8; k++) if (ir != null && ir.Contains("[\"Everheim_Gear_Tier" + k + "\"]")) ironLists++;
    Expect("Gacha パッチ 鉄の鑑定の一覧は段0〜8の装備", ironLists, 9);
    var accs = (string[])g.GetField("Accessories", BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public).GetValue(null);
    var sm = System.Text.RegularExpressions.Regex.Match(t, "\"Name\":\\s*\"" + set + "\",\\s*\"Loot\":(.*?)(?=\"Name\"|$)",System.Text.RegularExpressions.RegexOptions.Singleline);
    var items = new List<string>(); foreach (System.Text.RegularExpressions.Match im in System.Text.RegularExpressions.Regex.Matches(sm.Groups[1].Value, "\"Item\":\\s*\"([^\"]+)\"")) items.Add(im.Groups[1].Value);
    Expect("Gacha パッチ 装飾品の一覧＝EpicLoot の付呪の無い装飾品3つ（革のベルト・銀の指環・金とルビーの指環）", sm.Success && items.Count == accs.Length && items.All(accs.Contains) && accs.SequenceEqual(new[]{ "LeatherBelt", "SilverRing", "GoldRubyRing" }) ? 1 : 0, 1);
    int gearOk = 0;
    for (int k = 0; k <= 8; k++){
      var gm = System.Text.RegularExpressions.Regex.Match(t, "\"Name\":\\s*\"Everheim_Gear_Tier" + k + "\",\\s*\"Loot\":(.*?)(?=\"Name\"|$)",System.Text.RegularExpressions.RegexOptions.Singleline);
      if (gm.Success && gm.Groups[1].Value.Contains("\"Tier" + k + "Weapons\"") && gm.Groups[1].Value.Contains("\"Tier" + k + "Armor\"") && gm.Groups[1].Value.Contains("\"Tier" + k + "Shields\"")
          && !gm.Groups[1].Value.Contains("Tools") && !gm.Groups[1].Value.Contains("Trinkets")) gearOk++;
    }
    Expect("Gacha パッチ 段0〜8の装備の一覧（武器・防具・盾だけ）", gearOk, 9);

    // ④ 限定の組（2026-11-27 作者「火力が最上位の武器に関して理由がないものは一旦すべてガチャ限定に送ろう」で組が増えた）:
    //   コードの本数（Limited の setCount）と組の名前（TargetedSets）が JSON と揃っているか・表で gacha にした武器が全部どこかの組に入っているか
    string tg = FindUp(Path.Combine("patches", "Everheim", "Everheim_LootTables_TargetedGacha.json"));
    string wl = FindUp(Path.Combine("tools", "checks", "weapon_lines_expected.tsv"));
    if (tg == null || wl == null){ fail++; System.Console.WriteLine("FAIL Gacha: 限定の組の JSON か武器の表が見つからない"); return; }
    string tj = File.ReadAllText(tg);
    var jsets = new Dictionary<string, List<string>>(); var jorder = new List<string>();
    foreach (System.Text.RegularExpressions.Match sm2 in System.Text.RegularExpressions.Regex.Matches(tj, "\"Name\":\\s*\"(Everheim_Targeted_[^\"]+)\",\\s*\"Loot\":\\s*(.*?)(?=\"Name\"|$)", System.Text.RegularExpressions.RegexOptions.Singleline)){
      var its = new List<string>(); foreach (System.Text.RegularExpressions.Match im in System.Text.RegularExpressions.Regex.Matches(sm2.Groups[2].Value, "\"Item\":\\s*\"([^\"]+)\"")) its.Add(im.Groups[1].Value);
      jsets[sm2.Groups[1].Value] = its; jorder.Add(sm2.Groups[1].Value);
    }
    var limitedM = AccessTools.Method(g, "Limited");
    int cntBad = 0;
    foreach (var b in new[]{ Heightmap.Biome.Meadows, Heightmap.Biome.BlackForest, Heightmap.Biome.Swamp, Heightmap.Biome.Mountain, Heightmap.Biome.Plains, Heightmap.Biome.Mistlands, Heightmap.Biome.AshLands, Heightmap.Biome.DeepNorth }){
      var args = new object[]{ b, false, null, 0 };
      limitedM.Invoke(null, args);
      string sname = (string)args[2]; int scount = (int)args[3];
      int jc = sname != null && jsets.TryGetValue(sname, out var li) ? li.Count : 0;
      if (scount != jc){ cntBad++; System.Console.WriteLine($"  Gacha 限定の本数 {b}: コード {scount}（{sname}）JSON {jc}"); }
    }
    Expect("Gacha 限定の本数（Limited の setCount）と JSON の組の品数の食い違い", cntBad, 0);
    var tsets = (string[])g.GetField("TargetedSets", BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public).GetValue(null);
    Expect("Gacha 限定の組の名前の並び（TargetedSets）が JSON と同じ", string.Join(",", tsets) == string.Join(",", jorder) ? 1 : 0, 1);
    var inSets = new HashSet<string>(); foreach (var kv in jsets) foreach (var nm in kv.Value) inSets.Add(nm);
    int orphan = 0, gachaRows = 0;
    foreach (string line in File.ReadAllLines(wl).Skip(1)){
      var cols = line.Split('	');
      if (cols.Length < 4 || cols[3] != "gacha") continue;
      gachaRows++;
      if (!inSets.Contains(cols[0])){ orphan++; System.Console.WriteLine($"  Gacha 作れないのにどの限定の組にも無い: {cols[0]}（{cols[1]}）"); }
    }
    Expect("Gacha 表で gacha にした武器が、どの限定の組にも無い（作れず出ない）数", orphan, 0);
    Expect("Gacha 表で gacha にした武器が 1 本以上ある（表を読めている）", gachaRows > 0 ? 1 : 0, 1);
  }
}
