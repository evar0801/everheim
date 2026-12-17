// 値の試験 MagicAxesCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  // 魔法の服の4軸（MagicAxes・HealerLine・2026-11-27）。段の値・防御の並び・鎧の表・前の段の鎖・血の払い・吸い・属性スキルへの足し分を、見本と突き合わせる。
  static void MagicAxesCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.MagicAxes");
    if (t == null){ fail++; System.Console.WriteLine("FAIL MagicAxes: 型が見つからない"); return; }
    const BindingFlags S = BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    Func<string, int, float> F = (n, b) => (float)t.GetMethod(n, S).Invoke(null, new object[]{ b });
    // 段の値: +N は魔導士の一式（BlackForestLines.MageBands）と同じ並び
    var mb = (System.Collections.Generic.Dictionary<string, float>)everheim.GetType("Everheim.BlackForestLines").GetField("MageBands", S).GetValue(null);
    string[] keys = { "BlackForest", "Swamp", "Mountain", "Plains", "Mistlands", "AshLands" };
    int skillBad = 0, allBad = 0, armorBad = 0;
    for (int b = 0; b < 6; b++){
      if (Math.Abs(F("Skill", b) - mb[keys[b]]) > 0.001f) skillBad++;
      if (Math.Abs(F("AllSkill", b) - (float)Math.Ceiling(mb[keys[b]] / 2f)) > 0.001f) allBad++;
      if (b > 0 && Math.Abs(F("Armor", b) - F("ArmorMax", b - 1)) > 0.001f) armorBad++;   // 前の段の最大＝次の段の作った時
    }
    Expect("MagicAxes +N が魔導士の一式の段の値と食い違う数", skillBad, 0);
    Expect("MagicAxes 万能の +N は半分（切り上げ）の食い違い", allBad, 0);
    Expect("MagicAxes 防御の並び 前の最大＝次の作った時 の食い違い", armorBad, 0);
    // U1（2026-12-06 作者「U1 品に最大エイトル (推奨)」）: 霧の地の万能のセット効果だけ +10。他の段は半分（切り上げ）のまま
    Expect("MagicAxes U1 霧の地の万能のセット効果 +10", F("AllSetSkill", 4), 10);
    int setBad = 0; foreach (int b in new[]{ 0, 1, 2, 3, 5 }) if (Math.Abs(F("AllSetSkill", b) - F("AllSkill", b)) > 0.001f) setBad++;
    Expect("MagicAxes U1 負の対照 霧の地以外は元の +N のままでない数", setBad, 0);
    Expect("MagicAxes U1 エイトル織りの最大エイトル 兜／胴／脚", string.Join("/", (float[])t.GetField("U1Eitr", S).GetValue(null)) == "30/40/40" ? 1 : 0, 1);
    Expect("MagicAxes U1 エイトル織りの回復", (float)t.GetField("U1Regen", S).GetValue(null), 0.15f);
    Expect("MagicAxes U1 エイトル織りの品", string.Join(",", (string[])t.GetField("WeavePieces", S).GetValue(null)) == "HelmetMage,ArmorMageChest,ArmorMageLegs" ? 1 : 0, 1);
    Expect("MagicAxes 防御 黒い森の作った時", F("Armor", 0), 2);
    Expect("MagicAxes 防御 灰の地の最大", F("ArmorMax", 5), 38);
    Expect("MagicAxes 回復の再生 山（聖別の元の値）", F("HealRegen", 2), 1.4f);
    Expect("MagicAxes 回復の再生 霧の地（大司祭の元の値）", F("HealRegen", 4), 1.5f);
    // 鎧の表: 4軸×6段×3部位＋分かれ道9、重なりなし。どの軸も段ごとに3部位
    var pieces = ((System.Collections.IEnumerable)t.GetMethod("ArmorPieces", S).Invoke(null, null)).Cast<object>()
      .Select(o => { var ft = o.GetType(); return ((string)ft.GetField("Item1").GetValue(o), (int)ft.GetField("Item2").GetValue(o)); }).ToList();
    Expect("MagicAxes 防御を決める品の数（72＋分かれ道9）", pieces.Count, 81);
    Expect("MagicAxes 防御を決める品の重なり", pieces.Count - pieces.Select(p => p.Item1).Distinct().Count(), 0);
    Expect("MagicAxes 防御を決める品の空の名前", pieces.Count(p => string.IsNullOrEmpty(p.Item1)), 0);
    var bandOf = new System.Collections.Generic.Dictionary<string, int>(); var partOf = new System.Collections.Generic.Dictionary<string, (int axis, int part)>();
    string[] axes = { "AllPieces", "FirePieces", "HealPieces", "BloodPieces" };
    for (int a = 0; a < 4; a++){
      var tab = (string[][])t.GetField(axes[a], S).GetValue(null);
      Expect($"MagicAxes {axes[a]} の段の数", tab.Length, 6);
      for (int b = 0; b < tab.Length; b++) for (int p = 0; p < 4; p++) if (tab[b][p] != null){ bandOf[tab[b][p]] = b; partOf[tab[b][p]] = (a, p); }
    }
    var heal = (string[][])t.GetField("HealPieces", S).GetValue(null);
    int copies = 0; foreach (int b in new[]{ 0, 1, 3, 5 }) copies += heal[b].Count(n => n != null && n.StartsWith("EH_Healer_"));
    Expect("MagicAxes 回復の写し（黒い森・沼・平地・灰の地 ×4部位）が EH_Healer_ で始まる数", copies, 16);
    // 前の段の鎖: 万能・回復・血 ×5段×4部位。どれも同じ軸・同じ部位の一つ前の段を食う
    var chain = ((System.Collections.IEnumerable)t.GetMethod("Chain", S).Invoke(null, null)).Cast<object>()
      .Select(o => { var ft = o.GetType(); return ((string)ft.GetField("Item1").GetValue(o), (string)ft.GetField("Item2").GetValue(o)); }).ToList();
    Expect("MagicAxes 前の段を食う組の数（3軸×5段×4部位）", chain.Count, 60);
    int chainBad = chain.Count(c => !bandOf.ContainsKey(c.Item1) || !bandOf.ContainsKey(c.Item2) || bandOf[c.Item2] != bandOf[c.Item1] - 1 || partOf[c.Item1] != partOf[c.Item2]);
    Expect("MagicAxes 鎖が同じ軸・同じ部位の一つ前の段でない数", chainBad, 0);
    Expect("MagicAxes 鎖に火力が混ざる数（火力は GearRoutes ⑥）", chain.Count(c => partOf.ContainsKey(c.Item1) && partOf[c.Item1].axis == 1), 0);
    // 血の払い: 見本（足りていれば払わない／足りない分×2 を払い、払った後に最大体力の 20% 以上残るときだけ）と格子で突き合わせる
    var pay = t.GetMethod("BloodPay", S); int payBad = 0, payOk = 0, payNo = 0;
    for (int e = 0; e <= 20; e += 2) for (int n = 0; n <= 30; n += 3) for (int h = 1; h <= 100; h += 3){
      var args = new object[]{ (float)e, (float)n, (float)h, 100f, 0f };
      bool ok = (bool)pay.Invoke(null, args); float cost = (float)args[4];
      float wantCost = n > e ? (n - e) * 2f : 0f; bool want = n <= e || h - wantCost >= 20f;
      if (ok != want || Math.Abs(cost - wantCost) > 0.001f) payBad++;
      if (want && wantCost > 0) payOk++; if (!want) payNo++;
    }
    Expect("MagicAxes 血の払い 見本との食い違い", payBad, 0);
    Expect("MagicAxes 血の払い 体力で払える組がある", payOk > 0 ? 1 : 0, 1);
    Expect("MagicAxes 血の払い 体力が少なくて払えない組がある", payNo > 0 ? 1 : 0, 1);
    var steal = t.GetMethod("Steal", S);
    Expect("MagicAxes 血の吸い 100 のダメージで 5", (float)steal.Invoke(null, new object[]{ 100f }), 5f);
    Expect("MagicAxes 血の吸い 0 以下は吸わない", (float)steal.Invoke(null, new object[]{ -3f }), 0f);
    // 属性スキルへの足し分: 回復の軸は回復の魔法のとき、血の軸は血の魔法の武器のときだけ
    var extra = t.GetMethod("ExtraLevels", S); int exBad = 0;
    for (int hb = -1; hb < 6; hb++) for (int bb = -1; bb < 6; bb++) foreach (bool hs in new[]{ false, true }) foreach (bool bw in new[]{ false, true }){
      float want = (hb >= 0 && hs ? 15 + 5 * hb : 0) + (bb >= 0 && bw ? 15 + 5 * bb : 0);
      if (Math.Abs((float)extra.Invoke(null, new object[]{ hb, bb, hs, bw }) - want) > 0.001f) exBad++;
    }
    Expect("MagicAxes 属性スキルへの足し分 見本との食い違い（7×7×2×2 通り）", exBad, 0);
  }
}
