// 値の試験 DungeonPerDungeonCheck（2026-12-06）: 「ダンジョンごとの設定」の土台2つを覆う。
//   ①DungeonOverrides.For / Clean（45_PerDungeon・仕組み1）  ②ItemAmounts.Find / Apply / Clean（47_ItemAmounts・仕組み2）
//
// なぜ: 要件 D-31（鉄の塊2倍）・D-33（山の洞窟3倍）・D-36（灰の地2星と宝石）・D-37（軟組織4倍）は、
//   コードではなく**この2つの設定の1行**で効いている。どの試験も見ていなかったので、文字を1つ書き換えると黙って止まる。
//   しかも書式の優先の決まりが2つで違う（上書きは「長い一致が勝つ」・量は「後に書いた方が勝つ」）。
//
// 🔴 期待値の出どころは次の2つだけ（実装の出力は写していない）:
//   ①cfg の説明文（`prefab名: key=value` を `|` で区切る・名前は (Clone) を落とした部分一致で大文字小文字を無視・
//     長い一致を優先／量は `x2`＝倍率・`6-11`＝絶対・`8`＝min も max も 8・`*`＝どこでも・後に書いた方が勝つ）
//   ②本番の設定の実物（`…/profiles/Everheim_1.0/BepInEx/config/evar.everheim.cfg` の [45_PerDungeon]・[47_ItemAmounts]・2026-12-06 に読んだ）。
//     本番の1行がどう読まれるかを固定するので、**設定を書き換えたらここも直す**（直さずに通ったら、設定が意図と違う形で読まれている）。
using System; using System.Collections; using System.Collections.Generic; using System.Linq; using System.Reflection;
using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  static void DungeonPerDungeonCheck(Assembly everheim){
    int cases = 0, bad = 0, negatives = 0;
    void Bad(string what){ bad++; System.Console.WriteLine("  DungeonPerDungeon " + what); }
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)) Bad($"{what}: got {got ?? "null"} want {want ?? "null"}"); }

    // ───────── ① ダンジョンごとの上書き（仕組み1）
    var ovT = everheim.GetType("Everheim.DungeonOverrides");
    var entT = everheim.GetType("Everheim.DungeonOverrides+Entry");
    var forM = ovT == null ? null : AccessTools.Method(ovT, "For");
    var cleanM = ovT == null ? null : AccessTools.Method(ovT, "Clean");
    var ovCfgT = everheim.GetType("Everheim.DungeonOverridesConfig");
    var ovE = ovCfgT?.GetField("Overrides")?.GetValue(null) as ConfigEntry<string>;
    if (forM == null || cleanM == null || entT == null || ovE == null)
      Bad("DungeonOverrides.For / Clean / Entry / Overrides が見つからない");
    else {
      var fMatch = entT.GetField("Match"); var fRooms = entT.GetField("Rooms");
      var fZone = entT.GetField("Zone"); var fStars = entT.GetField("MinStars");
      var fRatio = entT.GetField("MinRatio"); var fOre = entT.GetField("OreWeight");
      string keep = ovE.Value;
      try {
        // 本番の実物（2026-12-06）
        ovE.Value = "DG_SunkenCrypt: rooms=3 zone=2 | DG_Cave: rooms=3 | CharredFortress: minStars=2 | Corsair: minStars=0";
        object F(string n) => forM.Invoke(null, new object[]{ n });
        void EqEnt(string name, string match, float? rooms, float? zone, int? stars){
          cases++;
          object e = F(name);
          if (e == null){ Bad($"For({name}): 当たらなかった（want {match}）"); return; }
          var got = ((string)fMatch.GetValue(e), (float?)fRooms.GetValue(e), (float?)fZone.GetValue(e), (int?)fStars.GetValue(e));
          if (got != (match, rooms, zone, stars))
            Bad($"For({name}): got {got} want ({match}, {rooms}, {zone}, {stars})");
        }
        EqEnt("DG_SunkenCrypt(Clone)", "DG_SunkenCrypt", 3f, 2f, null);   // D-31 の器（部屋3倍・箱2倍）
        EqEnt("DG_SunkenCrypt",        "DG_SunkenCrypt", 3f, 2f, null);
        EqEnt("dg_sunkencrypt",        "DG_SunkenCrypt", 3f, 2f, null);   // 大文字小文字を無視
        EqEnt("DG_Cave(Clone)",        "DG_Cave",        3f, null, null);  // D-33 の規模3倍
        EqEnt("CharredFortress",       "CharredFortress", null, null, 2);  // D-36 の2星
        EqEnt("Corsair_Camp",          "Corsair",        null, null, 0);   // 海賊の mod は星を上げない
        // 表に無いダンジョンは null（＝一律の設定で動く）
        Eq("For(DG_ForestCrypt)", F("DG_ForestCrypt"), null);
        Eq("For(DG_GoblinCamp)", F("DG_GoblinCamp"), null);
        Eq("For(空)", F(""), null);
        Eq("For(null)", F(null), null);
        // 指定していない鍵は null のまま（既定を使う）
        cases++;
        object sc = F("DG_SunkenCrypt");
        if ((float?)fRatio.GetValue(sc) != null || (float?)fOre.GetValue(sc) != null)
          Bad("For(DG_SunkenCrypt): 書いていない minRatio / oreWeight に値が入っている");

        // 🔴 長い一致を優先する（短い名前に先に当たっても、長い方が勝つ）
        ovE.Value = "DG_Cave: rooms=3 | DG_Hildir_Cave: rooms=9";
        cases++; negatives++;
        object h = F("DG_Hildir_Cave(Clone)");
        if (h == null || (float?)fRooms.GetValue(h) != 9f)
          Bad($"For(DG_Hildir_Cave): 長い一致が勝つはず（got rooms={(h == null ? "null" : "" + fRooms.GetValue(h))} want 9）");
        // 負の対照: 並び順で決めていたら、先に書いた DG_Cave の 3 が返る
        ovE.Value = "DG_Hildir_Cave: rooms=9 | DG_Cave: rooms=3";
        cases++;
        object h2 = F("DG_Hildir_Cave");
        if (h2 == null || (float?)fRooms.GetValue(h2) != 9f)
          Bad("For(DG_Hildir_Cave): 並びを入れ替えると答えが変わった（長さ優先が効いていない）");

        // 壊れた行は飛ばし、読める行だけ使う（「：」が無い行・名前だけの行・数でない値）
        ovE.Value = "こわれた | DG_Cave rooms=3 | DG_Cave: rooms=5";
        cases++;
        object c = F("DG_Cave");
        if (c == null || (float?)fRooms.GetValue(c) != 5f)
          Bad($"壊れた行つき: got rooms={(c == null ? "null" : "" + fRooms.GetValue(c))} want 5");
        // 数でない値の鍵だけが落ちる（行そのものは生きて、Match は残る）
        ovE.Value = "DG_Cave: rooms=xx zone=2";
        cases++;
        object cx = F("DG_Cave");
        if (cx == null || (float?)fRooms.GetValue(cx) != null || (float?)fZone.GetValue(cx) != 2f)
          Bad($"数でない値: got rooms={fRooms.GetValue(cx)} zone={fZone.GetValue(cx)} want rooms=null zone=2");
        // 🔴 書式の説明に無い決まり: 同じ名前が2行あると「**先に書いた方**」が勝つ（長さが同じなので長さ優先では決まらない）。
        //    隣の 47_ItemAmounts は逆に「後に書いた方」が勝つ。2つで逆なので、どちらも試験で固定しておく。
        ovE.Value = "DG_Cave: rooms=3 | DG_Cave: rooms=5";
        cases++; negatives++;
        object dup = F("DG_Cave");
        if (dup == null || (float?)fRooms.GetValue(dup) != 3f)
          Bad($"同じ名前が2行: got rooms={(dup == null ? "null" : "" + fRooms.GetValue(dup))} want 3（先に書いた方が勝つ）");
        ovE.Value = "DG_Cave: rooms=5 | DG_Cave: rooms=3";
        cases++;
        object dup2 = F("DG_Cave");
        if (dup2 == null || (float?)fRooms.GetValue(dup2) != 5f)
          Bad("同じ名前が2行: 並べ替えても答えが変わらない（先勝ちが効いていない）");
        // 空の表なら全部 null（一律の設定で動く＝cfg の説明どおり）
        ovE.Value = "";
        Eq("空の表 For(DG_Cave)", F("DG_Cave"), null);
      } finally { ovE.Value = keep; }
      // Clean: (Clone) を落とす
      Eq("Clean(DG_Cave(Clone))", cleanM.Invoke(null, new object[]{ "DG_Cave(Clone)" }), "DG_Cave");
      Eq("Clean((Clone))", cleanM.Invoke(null, new object[]{ "(Clone)" }), "");
      Eq("Clean(DG_Cave)", cleanM.Invoke(null, new object[]{ "DG_Cave" }), "DG_Cave");
      Eq("Clean(null)", cleanM.Invoke(null, new object[]{ null }), "");
    }

    // ───────── ② どこで何がいくつ出るか（仕組み2）
    var iaT = everheim.GetType("Everheim.ItemAmounts");
    var ruleT = everheim.GetType("Everheim.ItemAmounts+Rule");
    var findM = iaT == null ? null : AccessTools.Method(iaT, "Find");
    var applyM = iaT == null ? null : AccessTools.Method(iaT, "Apply");
    var iaCfgT = everheim.GetType("Everheim.ItemAmountsConfig");
    var iaE = iaCfgT?.GetField("Rules")?.GetValue(null) as ConfigEntry<string>;
    if (findM == null || applyM == null || ruleT == null || iaE == null)
      Bad("ItemAmounts.Find / Apply / Rule / Rules が見つからない");
    else {
      var fMul = ruleT.GetField("Multiplier"); var fMin = ruleT.GetField("Min"); var fMax = ruleT.GetField("Max");
      string keep = iaE.Value;
      try {
        // 本番の実物（2026-12-06）
        iaE.Value = "mudpile: IronScrap x2 | giant_brain: Softtissue x4 | AshlandChest: Ruby 6-7, AmberPearl 8-11";
        object Find(string scope, string item) => findM.Invoke(null, new object[]{ scope, item });
        (int, int) Apply(object rule, int min, int max){
          object[] a = { rule, min, max };
          applyM.Invoke(null, a);
          return ((int)a[1], (int)a[2]);
        }
        void EqMul(string what, string scope, string item, float mul){
          cases++;
          object r = Find(scope, item);
          if (r == null){ Bad($"{what}: 当たらなかった（want x{mul}）"); return; }
          if (Math.Abs((float)fMul.GetValue(r) - mul) > 0.001f) Bad($"{what}: got x{fMul.GetValue(r)} want x{mul}");
        }
        void EqAbs(string what, string scope, string item, int min, int max){
          cases++;
          object r = Find(scope, item);
          if (r == null){ Bad($"{what}: 当たらなかった（want {min}-{max}）"); return; }
          if ((int)fMin.GetValue(r) != min || (int)fMax.GetValue(r) != max)
            Bad($"{what}: got {fMin.GetValue(r)}-{fMax.GetValue(r)} want {min}-{max}");
        }
        EqMul("D-31 塊の鉄2倍", "mudpile_frac(Clone)", "IronScrap", 2f);
        EqMul("D-31 塊2（別の塊）", "mudpile2_frac", "IronScrap", 2f);
        EqMul("D-37 軟組織4倍", "giant_brain(Clone)", "Softtissue", 4f);
        EqAbs("D-36 ルビー", "AshlandChest_Cave", "Ruby", 6, 7);
        EqAbs("D-36 琥珀の真珠", "AshlandChest_Cave", "AmberPearl", 8, 11);
        // 🔴 場所を絞れていること（これが肝。「鉄を2倍」を無条件でやると宝箱の鉄まで2倍になる）
        cases++; negatives++;
        if (Find("TreasureChest_sunkencrypt", "IronScrap") != null)
          Bad("場所の絞りが効いていない: 沈んだ墓の宝箱の鉄に、塊の規則が当たった");
        cases++;
        if (Find("Pickable_Thistle", "IronScrap") != null) Bad("関係ない場所の鉄に規則が当たった");
        cases++;
        if (Find(null, "IronScrap") != null) Bad("場所が null でも、場所を指定した規則が当たった");
        // アイテム名は完全一致（部分一致にしない）・大文字小文字は無視
        EqMul("アイテム名の大文字小文字を無視", "mudpile", "ironscrap", 2f);
        cases++;
        if (Find("mudpile", "IronScrapX") != null) Bad("アイテム名が部分一致で当たった（完全一致のはず）");
        cases++;
        if (Find("mudpile", "Iron") != null) Bad("アイテム名が前方一致で当たった（完全一致のはず）");
        cases++;
        if (Find("mudpile", null) != null) Bad("アイテム名が null でも当たった");

        // `*` はどこでも効く
        iaE.Value = "*: Coins x2";
        EqMul("* はどこでも", "AnyThing(Clone)", "Coins", 2f);
        EqMul("* は場所が null でも", null, "Coins", 2f);

        // 🔴 一致が複数あれば後に書いた方が勝つ（cfg の下ほど優先）
        iaE.Value = "mudpile: IronScrap x2 | mudpile: IronScrap x5";
        cases++; negatives++;
        EqMul("後に書いた方が勝つ", "mudpile", "IronScrap", 5f);
        iaE.Value = "mudpile: IronScrap x5 | mudpile: IronScrap x2";
        EqMul("並べ替えると答えが変わる（後勝ちの証拠）", "mudpile", "IronScrap", 2f);

        // 3通りの指定（x2 倍率・6-11 絶対・8 は min も max も 8）
        iaE.Value = "A: X x2 | B: X 6-11 | C: X 8";
        EqMul("指定 x2", "A", "X", 2f);
        EqAbs("指定 6-11", "B", "X", 6, 11);
        EqAbs("指定 8（min も max も 8）", "C", "X", 8, 8);

        // Apply の当て方
        iaE.Value = "A: X x2 | B: X 6-11 | C: X 9-3";
        Eq("Apply 倍率 10-20 → x2", Apply(Find("A", "X"), 10, 20), (20, 40));
        Eq("Apply 倍率 1-1 → x2", Apply(Find("A", "X"), 1, 1), (2, 2));
        Eq("Apply 倍率 0-0 → 下限1", Apply(Find("A", "X"), 0, 0), (1, 1));
        Eq("Apply 絶対 5-6 → 6-11", Apply(Find("B", "X"), 5, 6), (6, 11));
        Eq("Apply 絶対の max が min より小さい → max=min", Apply(Find("C", "X"), 1, 1), (9, 9));
        cases++; negatives++;
        var same = Apply(null, 7, 9);
        if (same != (7, 9)) Bad($"Apply(null): got {same} want (7, 9)（規則が無ければ元のまま）");
        // 空の表なら何も当たらない（cfg の説明「空なら何もしない」）
        iaE.Value = "";
        cases++;
        if (Find("mudpile", "IronScrap") != null) Bad("空の表でも規則が当たった");
      } finally { iaE.Value = keep; }
    }

    if (bad == 0 && negatives >= 5) pass++; else fail++;
    // 負の対照5件: ①長い一致が勝つ ②同じ長さなら先勝ち ③場所の絞り ④後勝ち（量） ⑤規則が無ければ元のまま
    System.Console.WriteLine((bad == 0 && negatives >= 5 ? "PASS " : "FAIL ")
      + $"DungeonPerDungeon ダンジョンごとの上書きと、どこで何がいくつ出るか（本番の設定の1行がどう読まれるか）: {cases} 通り・食い違い {bad}（負の対照 {negatives} 件）");
  }
}
