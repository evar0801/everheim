// 値の試験 MagicPowerCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// 魔法の火力の帯と、火力で決める詠唱の長さ（MagicPowerMath・2026-11-27 作者「全魔法が取得される段に合う火力になっているかも設定してね。」「詠唱速度は単発火力が高ければ高いほど長くなるようにして。基準は4秒ね。」）。
  /// 見本: 帯 [lo,hi]×aoe の外は帯の端へ（上げるのは maxRaise まで）・中は 1。秒数＝基本×割合^指数を [下限,上限] に。割合 1 で基本（4秒）・単調。
  /// あわせて MagicModGuard.AddBelt（置き換えではなく足す）。負の対照は、式の行を壊して落ちるのを見る（試験の外で行う）。
  static void MagicPowerCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.MagicPowerMath");
    var mb = t == null ? null : AccessTools.Method(t, "BandFactor");
    var ms = t == null ? null : AccessTools.Method(t, "PowerSeconds");
    var tg = everheim.GetType("Everheim.MagicModGuard");
    var mg = tg == null ? null : AccessTools.Method(tg, "AddBelt");
    if (mb == null || ms == null || mg == null){ fail++; System.Console.WriteLine("FAIL MagicPower: BandFactor／PowerSeconds／AddBelt が見つからない"); return; }
    Func<float,float,float,float,float,float,float> band = (pc, cap, lo, hi, a, mr) => Convert.ToSingle(mb.Invoke(null, new object[]{ pc, cap, lo, hi, a, mr }));
    Func<float,float,float,float,float,float> secs = (r, b, e, mn, mx) => Convert.ToSingle(ms.Invoke(null, new object[]{ r, b, e, mn, mx }));
    int cases = 0, bad = 0;
    foreach (float cap in new[]{43f,128f,255f}) foreach (float pc in new[]{0f,5f,30f,60f,100f,128f,200f,600f}) foreach (float a in new[]{1f,0.8f}) foreach (float mr in new[]{3f,20f}){
      cases++;
      float lo = 0.7f, hi = 1f;
      double top = hi*cap*a, bottom = lo*cap*a, want;
      if (pc <= 0) want = 1; else if (pc > top) want = top/pc; else if (pc < bottom) want = Math.Min(mr, bottom/pc); else want = 1;
      double got = band(pc, cap, lo, hi, a, mr);
      string why = null;
      if (Math.Abs(got - want) > 1e-4) why = $"割合が違う（見本 {want:0.0000}）";
      else if (pc > 0 && got * pc > top + 1e-3) why = "帯の上を超える";
      else if (pc > 0 && want == bottom/pc && got * pc < bottom - 1e-3) why = "帯の下に届かない";
      if (why != null){ bad++; if (bad <= 10) System.Console.WriteLine($"FAIL MagicPower 帯 火力={pc} 天井={cap} 範囲={a} 上げ上限={mr} → ×{got:0.0000}: {why}"); }
    }
    // 秒数: 割合が上がるほど長い（逆転 0）・割合1で基本・上下の限り
    float prev = -1f;
    foreach (float r in new[]{0.05f,0.1f,0.2f,0.35f,0.5f,0.7f,0.85f,1f,1.2f,1.5f,2f,3f}){
      cases++;
      float s = secs(r, 4f, 1f, 1.5f, 8f);
      double want = Math.Min(8, Math.Max(1.5, 4.0 * r));
      if (Math.Abs(s - want) > 1e-3 || s < prev - 1e-4){ bad++; System.Console.WriteLine($"FAIL MagicPower 秒 割合={r} → {s:0.000}（見本 {want:0.000}・前 {prev:0.000}）"); }
      prev = s;
    }
    var marks = new (string, double, double)[]{ ("天井と同じ1発", secs(1f,4f,1f,1.5f,8f), 4), ("天井の7割", secs(0.7f,4f,1f,1.5f,8f), 2.8), ("連射の1発(2割)", secs(0.2f,4f,1f,1.5f,8f), 1.5),
      ("天井の2倍", secs(2f,4f,1f,1.5f,8f), 8), ("ダメージ無し", secs(0f,4f,1f,1.5f,8f), 4), ("指数2", secs(0.5f,4f,2f,0.5f,8f), 1),
      ("帯の中", band(100,128,0.7f,1f,1f,20), 1), ("強すぎ", band(256,128,0.7f,1f,1f,20), 0.5), ("弱すぎ", band(10,100,0.7f,1f,1f,20), 7), ("上げの上限", band(1,100,0.7f,1f,1f,20), 20),
      ("範囲の上", band(128,128,0.7f,1f,0.8f,20), 0.8),
      ("帯 無し", Convert.ToSingle(mg.Invoke(null, new object[]{ 50f, false, 30f })), 50), ("帯 有り（足す）", Convert.ToSingle(mg.Invoke(null, new object[]{ 50f, true, 30f })), 80) };
    foreach (var mk in marks) if (Math.Abs(mk.Item2 - mk.Item3) > 1e-3){ bad++; System.Console.WriteLine($"FAIL MagicPower 目印 {mk.Item1}: {mk.Item2:0.000}（見本 {mk.Item3}）"); }
    // 杖＋巻物（2026-11-30）: 実物の値（段の天井は Caps・杖は装備DB の最大強化・巻物は火力の表）で、巻物のティアが上がるたびに必ず強くなり、杖の段でも強くなる。
    // 同じ段どうしは段の天井のまま。前の「高い方の段の天井」だと、杖の段 3 以上で等しい組が出る（下で数える）
    var mp = AccessTools.Method(t, "PairCap"); int oldFlat = 0;
    if (mp == null){ bad++; System.Console.WriteLine("FAIL MagicPower PairCap が無い"); }
    else {
      var caps = new float[]{ 43, 63, 88, 113, 128, 168, 198 }; var scr = new float[]{ 31f, 45.4f, 66f, 88f, 102.4f, 132f }; var staff = new float[]{ 21, 33, 48, 60, 75, 87, 102 };
      Func<int,int,double> shot = (i, j) => Math.Min(staff[i] + scr[j], Convert.ToSingle(mp.Invoke(null, new object[]{ caps[j], caps[i], scr[j], 0.7f })));
      Func<int,int,double> was = (i, j) => Math.Min(staff[i] + scr[j], Math.Max(caps[i], caps[j]));
      for (int i = 0; i < staff.Length; i++) for (int j = 0; j < scr.Length; j++){
        cases++;
        double v = shot(i, j); string why = null;
        if (j > 0 && v <= shot(i, j - 1) + 1) why = "1つ下のティアの巻物より強くない";
        else if (i > 0 && v < shot(i - 1, j) - 1e-3) why = "1つ下の段の杖より弱い";
        else if (v > was(i, j) + 1e-3) why = "前より強い（天井を超えうる）";
        else if (v < scr[j] - 1e-3) why = "巻物だけの火力を下回る";
        else if (i == j && Math.Abs(v - Math.Min(staff[i] + scr[j], caps[i])) > 1e-3) why = "同じ段どうしが段の天井でない";
        if (why != null){ bad++; System.Console.WriteLine($"FAIL MagicPower 杖の段{i + 1}＋巻物{j + 1} → {v:0.0}: {why}"); }
        if (j > 0 && was(i, j) <= was(i, j - 1) + 1) oldFlat++;
      }
      Func<float,float,float,float,double> pc2 = (a, b, d, s) => Convert.ToSingle(mp.Invoke(null, new object[]{ a, b, d, s }));
      if (Math.Abs(pc2(0, 128, 50, 0.7f) - 128) > 1e-3 || Math.Abs(pc2(113, 0, 50, 0.7f) - 113) > 1e-3 || Math.Abs(pc2(128, 43, 900, 0.7f) - 128) > 1e-3){ bad++; System.Console.WriteLine("FAIL MagicPower PairCap 段が分からない・巻物が天井を超える"); }
      if (Math.Abs(pc2(128, 88, 50, 0.7f) - 116) > 1e-2 || Math.Abs(pc2(88, 128, 50, 0.7f) - 100) > 1e-2){ bad++; System.Console.WriteLine("FAIL MagicPower PairCap 巻物7割・杖3割の値が違う"); }
      if (oldFlat == 0){ bad++; System.Console.WriteLine("FAIL MagicPower 前の作りで等しい組が 0（見本が前の不具合を映していない）"); }
      // 帯: 上の段の一番弱い魔法（既定の帯の下）が、下の段の一番強い魔法（帯の上）を超える。単発どうし・範囲どうし
      var allCaps = new float[]{ 43, 63, 88, 113, 128, 168, 198, 255 };
      for (int i = 1; i < allCaps.Length; i++){ cases++;
        double weak = band(1f, allCaps[i], 0.9f, 1f, 1f, 1000f), strong = band(9999f, allCaps[i - 1], 0.9f, 1f, 1f, 1000f) * 9999f;
        if (weak <= strong){ bad++; System.Console.WriteLine($"FAIL MagicPower 段 {i + 1} の一番弱い魔法 {weak:0.0} が 段 {i} の一番強い魔法 {strong:0.0} を超えない"); } }
      // 溜めの間のエイトル（2026-11-30 作者「1に下げる」）。名前は cfg に残る古い 2 を読まない DrawEitrPerSecond
      var drain = everheim.GetType("Everheim.MagicChargeConfig").GetField("EitrPerSecond", BindingFlags.Static | BindingFlags.Public).GetValue(null) as ConfigEntry<float>;
      if (drain == null || Math.Abs((float)drain.DefaultValue - 1f) > 1e-4 || drain.Definition.Key != "DrawEitrPerSecond"){ bad++; System.Console.WriteLine($"FAIL MagicCharge 溜めの間のエイトルの既定 {drain?.DefaultValue} 名前 {drain?.Definition.Key}（見本 1・DrawEitrPerSecond）"); }
      var lowDef = everheim.GetType("Everheim.MagicPowerConfig").GetField("BandLow", BindingFlags.Static | BindingFlags.Public).GetValue(null) as ConfigEntry<float>;
      if (lowDef == null || Math.Abs((float)lowDef.DefaultValue - 0.9f) > 1e-4){ bad++; System.Console.WriteLine($"FAIL MagicPower 帯の下の既定 {lowDef?.DefaultValue}（見本 0.9）"); }
    }
    bool ok = bad == 0;
    if (ok) pass++; else fail++;
    System.Console.WriteLine($"MagicPower 杖＋巻物: 前の作りで火力の変わらない組 {oldFlat}");
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"MagicPower 火力の帯と詠唱の長さ: {cases} 通り＋目印 {marks.Length}・食い違い {bad}");
  }
}
