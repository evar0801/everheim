// 値の試験 FrenzyTempoCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  // FrenzyRule（57_Combo の連携・2026-11-27 長老の連撃の間と溜め）を、ゲーム本体 1.0 の MonsterAI.UpdateAI（GetTimeSinceLastAttack() >= m_minAttackInterval で次を始める）
  // と Humanoid.UpdateAttack（攻撃中は 0・それ以外は dt ずつ増える）を読んで書いた見本と突き合わせる。
  // 見本: 間 0＝100（すぐ）。間 g＞0＝min(今, 最小間隔−g)＝本体の数え方で「あと g 秒」。溜め＝倍率＜1・2手目から・動き始めた後・攻撃中・最初の当たりの前・後隙の前、の全部。
  static void FrenzyTempoCheck(Assembly everheim){
    var r = everheim.GetType("Everheim.FrenzyRule");
    if (r == null){ fail++; System.Console.WriteLine("FAIL FrenzyTempo: Everheim.FrenzyRule が無い"); return; }
    var mPer = r.GetMethod("TryPer", BindingFlags.Static|BindingFlags.Public);
    var mSince = r.GetMethod("SinceAttackAfterStep", BindingFlags.Static|BindingFlags.Public);
    var mWind = r.GetMethod("WindupLive", BindingFlags.Static|BindingFlags.Public);
    int cases = 0, bad = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  FrenzyTempo {what}: got {got} want {want}"); } }
    object[] Per(string raw, string who){ var a = new object[]{ raw, who, 0f }; bool ok = (bool)mPer.Invoke(null, a); return new object[]{ ok, a[2] }; }
    var p1 = Per("gd_king=1", "gd_king"); Eq("引く 1", p1[0], true); Eq("引く 1 の値", p1[1], 1f);
    var p2 = Per("Bonemass=3, gd_king = 0.7", "gd_king"); Eq("引く 空白つき", p2[0], true); Eq("引く 空白つきの値", p2[1], 0.7f);
    Eq("負の対照 書いていないボス", Per("gd_king=1", "Bonemass")[0], false);
    Eq("負の対照 名前の頭だけ一致", Per("gd_king=1", "gd_kin")[0], false);
    Eq("負の対照 空", Per("", "gd_king")[0], false);
    Eq("負の対照 値が数でない", Per("gd_king=abc", "gd_king")[0], false);
    // 間: 本体の数え方で次が始まるまでの秒を、こまを進めて数える（dt=0.02）
    foreach (var gap in new[]{ 0f, 0.5f, 1f, 2f }) foreach (var minI in new[]{ 0f, 0.5f, 3f }) foreach (var cur in new[]{ 0f, 0.02f, 0.4f }){
      float v = (float)mSince.Invoke(null, new object[]{ gap, minI, cur });
      float want = gap <= 0f ? 100f : System.Math.Min(cur, minI - gap);
      Eq($"間 gap={gap} min={minI} cur={cur}", v, want);
      int frames = 0; float t = v; while (t < minI && frames < 100000){ t += 0.02f; frames++; }
      float wait = frames * 0.02f;
      // 間があれば、待ちは少なくとも gap−1こま（今の値 cur が大きいときは本体の待ちのまま）
      bool ok = gap <= 0f ? wait == 0f : wait >= System.Math.Min(gap, minI - cur) - 0.021f;
      if (!ok){ bad++; System.Console.WriteLine($"  FrenzyTempo 待ちの秒 gap={gap} min={minI} cur={cur}: {wait}"); } cases++;
    }
    var tf = new[]{ false, true };
    foreach (var wf in new[]{ 1f, 0.7f }) foreach (var idx in new[]{ 0, 1, 2 }) foreach (var sw in tf) foreach (var att in tf) foreach (var hit in new[]{ -1, 1, 2 }) foreach (var rec in new[]{ -1, 1, 2 })
      Eq($"溜め wf={wf} idx={idx} swung={sw} attack={att} hit={hit} rec={rec}", mWind.Invoke(null, new object[]{ wf, idx, sw, att, hit, rec }),
         wf < 0.999f && idx >= 1 && sw && att && hit != idx && rec != idx);
    Eq("場面 長老の2手目の出だし→溜める", mWind.Invoke(null, new object[]{ 0.7f, 1, true, true, -1, -1 }), true);
    Eq("負の対照 咆哮（1手目）→溜めない", mWind.Invoke(null, new object[]{ 0.7f, 0, true, true, -1, -1 }), false);
    Eq("負の対照 当たりの後→溜めない", mWind.Invoke(null, new object[]{ 0.7f, 1, true, true, 1, -1 }), false);
    Eq("負の対照 ほかのボス（倍率1）→溜めない", mWind.Invoke(null, new object[]{ 1f, 1, true, true, -1, -1 }), false);
    Eq("負の対照 間 0 のボス→今までどおり 100", mSince.Invoke(null, new object[]{ 0f, 0f, 0f }), 100f);
    // 溜めを外すとき（出す前の反証 7-a）: 本体の FreezeFrame は止める前の速さを覚えて speed=0.0001 にし、明けたら覚えた速さへ戻す（1.0 を読んだ）。
    // 見本の流れ: 溜め 0.7 → 当たりで 0.0001（待つ）→ 明けて 0.7（戻す）。ほかの処理が 1 を書いた → 見張りだけ捨てる。
    var mRel = r.GetMethod("WindupRelease", BindingFlags.Static|BindingFlags.Public);
    var mTo = r.GetMethod("StepTimeoutWithGap", BindingFlags.Static|BindingFlags.Public);
    foreach (var ws in new[]{ 0.7f, 0.49f }) foreach (var sp in new[]{ 0f, 0.0001f, 0.0099f, 0.01f, 0.49f, 0.7f, 1f }){
      int want = sp < 0.01f ? 0 : (System.Math.Abs(sp - ws) < 0.001f ? 1 : 2);
      Eq($"外す ws={ws} speed={sp}", mRel.Invoke(null, new object[]{ ws, sp }), want);
    }
    {
      // こまの流れ: 溜め中 → 当たりの止め → 明け。止めの間に捨てない・明けたら元へ戻す
      float baseSp = 1f, windSet = 0.7f, speed = 0.0001f; bool watching = true; int frames = 0;
      while (watching && frames < 10){ frames++; int a = (int)mRel.Invoke(null, new object[]{ windSet, speed }); if (a == 0){ if (frames == 3) speed = windSet; continue; } if (a == 1) speed = baseSp; watching = false; }
      Eq("場面 当たりの止めが明けたら元の速さ", speed, 1f);
      Eq("負の対照 止めの間に見張りを捨てない（3こま目まで待った）", frames, 4);
    }
    foreach (var to in new[]{ 3f, 4f }) foreach (var gap in new[]{ 0f, 1f, 2f })
      Eq($"打ち切り to={to} gap={gap}", mTo.Invoke(null, new object[]{ to, gap }), gap > 0f ? to + gap : to);
    Eq("場面 長老の2手目の打ち切りは 4＋1", mTo.Invoke(null, new object[]{ 4f, 1f }), 5f);
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"FrenzyTempo 連携の間・溜め・ボスごとの値（負の対照つき）: {cases} 通り・食い違い {bad}");
  }
}
