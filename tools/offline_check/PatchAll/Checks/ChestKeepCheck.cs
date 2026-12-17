// 値の試験 ChestKeepCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  // 段つきの箱にバニラの中身を残す（ChestTier.Fill・2026-11-27 友人「霊廟のチェストが娑婆すぎる（琥珀3個＆コイン３０枚とか）」）。
  // ① どの段・どの元の中身の数（0〜14 種＝沈んだ墓の箱の表の全種）・どの抽選でも、入れる山が全部入る高さになるか（負の対照は「高さを増やさない」見本）
  // ② 霊廟（沈んだ墓・深層の層1＝段1）の箱の前→後を、本物の Roll（cfg の写しの値）で 2000 回引いて数で出す
  static void ChestKeepCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.ChestTier");
    var rows = t == null ? null : AccessTools.Method(t, "RowsFor");
    var need = t == null ? null : AccessTools.Method(t, "StacksNeeded");
    var roll = t == null ? null : AccessTools.Method(t, "Roll");
    if (rows == null || need == null || roll == null){ fail++; System.Console.WriteLine("FAIL ChestKeep: RowsFor / StacksNeeded / Roll が見つからない"); return; }
    var slots = new Dictionary<int,int[]>{ {1,new[]{4,2}}, {2,new[]{5,2}}, {3,new[]{5,3}}, {4,new[]{6,3}}, {5,new[]{8,3}} };
    int cases = 0, bad = 0, negBad = 0;
    var rng = new Random(7);
    foreach (var g in slots.Keys) foreach (bool rare in new[]{false,true}) for (int keep = 0; keep <= 14; keep++) for (int k = 0; k < 20; k++){
      object r = roll.Invoke(null, new object[]{ g, rare, "Swamp", "Swamp", new Random(rng.Next()) });
      int n = (int)need.Invoke(null, new object[]{ keep, r });
      int w = slots[g][0], h = slots[g][1];
      int hh = (int)rows.Invoke(null, new object[]{ w, h, n });
      cases++;
      if (hh < h || w * hh < n) bad++;
      if (w * h < n) negBad++;   // 負の対照: 高さを増やさなければ入らない組み合わせがある
    }
    bool ok = bad == 0 && negBad > 0;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"ChestKeep 入れる山が全部入る高さ: {cases} 通り・食い違い {bad}（高さを増やさない見本なら入らない {negBad} 通り）");
    // ①' 読み込む端末（友人）で全部の品が画面の枠に入るか（反証役 4-a）。サーバーは Fill で段の幅 w・高さ RowsFor に左上から詰める。
    // 友人の端末の幅は ClientSide(prefab の幅, 段の幅)、高さはバニラの UpdateRows＝max(ClientSide(prefab の高さ, 段の高さ), 一番下の行+1)。
    // prefab の広さは 1〜8 x 1〜4 を全部試す（実物の沈んだ墓の箱の広さは見ていないので、全部の場合で通す）。負の対照は「幅を直さない」見本。
    var cs = AccessTools.Method(t, "ClientSide");
    if (cs == null){ fail++; System.Console.WriteLine("FAIL ChestKeep: ClientSide が見つからない"); }
    else {
      int ccases = 0, cbad = 0, cneg = 0;
      foreach (var g in slots.Keys) for (int n = 1; n <= 24; n++) for (int pw = 1; pw <= 8; pw++) for (int ph = 1; ph <= 4; ph++){
        int w = slots[g][0], h = (int)rows.Invoke(null, new object[]{ slots[g][0], slots[g][1], n });
        int maxX = Math.Min(n, w) - 1, maxY = (n - 1) / w;          // 左上から行ごとに詰めたときの一番右・一番下
        int cw = (int)cs.Invoke(null, new object[]{ pw, w });
        int ch = Math.Max((int)cs.Invoke(null, new object[]{ ph, slots[g][1] }), maxY + 1);
        ccases++;
        if (maxX >= cw || maxY >= ch) cbad++;
        if (maxX >= pw) cneg++;
      }
      bool cok = cbad == 0 && cneg > 0;
      if (cok) pass++; else fail++;
      System.Console.WriteLine((cok ? "PASS " : "FAIL ") + $"ChestKeep 友人の端末で全部の品が枠に入る: {ccases} 通り・食い違い {cbad}（幅を直さない見本なら見えない品がある {cneg} 通り）");
    }
    // ② 霊廟の段1（普通の部屋）の前→後
    int N = 2000; double coins = 0, amber = 0, gacha = 0;
    var rr = new Random(11);
    for (int i = 0; i < N; i++){
      object r = roll.Invoke(null, new object[]{ 1, false, "Swamp", "Swamp", new Random(rr.Next()) });
      coins += (int)AccessTools.Field(r.GetType(), "Coins").GetValue(r);
      foreach (KeyValuePair<string,int> kv in (System.Collections.Generic.List<KeyValuePair<string,int>>)AccessTools.Field(r.GetType(), "Gems").GetValue(r)) if (kv.Key == "Amber") amber += kv.Value;
      if (AccessTools.Field(r.GetType(), "Extra").GetValue(r).ToString() == "Gacha") gacha++;
    }
    System.Console.WriteLine($"INFO ChestKeep 霊廟の段1の箱（{N} 回の平均）: 前＝コイン {coins/N:F1}・琥珀 {amber/N:F2}・ガチャ石 {gacha*100/N:F0}% だけ ／ 後＝それに加えてバニラの沈んだ墓の箱の中身（14種から4〜5種: 鉄くず10〜20・古木の樹皮20〜30・鉄と毒の矢10〜15・コイン・宝石・しなびた骨・強化の巻物2/3）と宝の床の下限（鉄くず 3 以上）が残る");
    var keepCfg = AccessTools.Field(everheim.GetType("Everheim.ChestTierConfig"), "KeepDefault")?.GetValue(null) as BepInEx.Configuration.ConfigEntry<bool>;
    bool kOk = keepCfg != null && keepCfg.Value;
    if (kOk) pass++; else fail++;
    System.Console.WriteLine((kOk ? "PASS " : "FAIL ") + "ChestKeep 300_ChestTier.KeepDefault が true（cfg の写しで）" + (keepCfg == null ? "（設定が無い）" : ""));
  }
}
