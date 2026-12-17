// 値の試験 BareCastCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  // ScrollCastRule（305_ScrollCast・2026-11-26）を、MagicRevamp 1.5.1 とバニラ 1.0 を読んで書いた見本と全部の組み合わせで突き合わせる。
  // 見本: 杖＝弾でない・名前が $bmr_（$bmr_scroll_ でない）・弾の種類 $ammo_spells（CycleSpells が杖を $bmr_ で見る）。
  //       スクロール＝弾・名前に $bmr_scroll_・弾の種類 $ammo_spells（ScrollStack と同じ印）。
  //       上乗せ＝本物の MagicRevamp の杖（MagicCast の仮の品・素手の杖でない）× MagicRevamp のスクロールのときだけ。
  //       素手＝有効・主攻撃・手が空・装備中の弾が MagicRevamp のスクロール・持ち物の中、の全部。
  // BareCastRule（305_ScrollCast の BareCharge/BareMotion・2026-11-27）を、ゲーム本体 1.0 の PlayerAttackInput・UpdateAttackBowDraw を読んで書いた見本と突き合わせる。
  // 見本: 入力のこまで素手の杖に見せる＝溜め on・素手で撃てる・素手の杖が溜め（m_bowDraw）・まだ誰も見せていない、の全部。
  //       溜めの時間を戻す＝前のこまは素手の溜め・今は違う・溜めの途中（正）。見張りの代わり＝持ち主・素手で溜め中・まだ誰も見せていない。
  //       構え＝決まっている構え（杖・剣）が勝つ。無ければ 動き on・手が空・定義あり で bcpose。撃つ動き＝動き on で元が空でなく evpm: でなければ evpm:bcthrust|元。
  static void BareCastCheck(Assembly everheim){
    var r = everheim.GetType("Everheim.BareCastRule");
    if (r == null){ fail++; System.Console.WriteLine("FAIL BareCast: Everheim.BareCastRule が無い"); return; }
    var mScope = r.GetMethod("ScopeInput", BindingFlags.Static|BindingFlags.Public);
    var mReset = r.GetMethod("ResetDraw", BindingFlags.Static|BindingFlags.Public);
    var mTick = r.GetMethod("TickProxy", BindingFlags.Static|BindingFlags.Public);
    var mPose = r.GetMethod("Pose", BindingFlags.Static|BindingFlags.Public);
    var mThrust = r.GetMethod("ThrustAnim", BindingFlags.Static|BindingFlags.Public);
    int cases = 0, bad = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  BareCast {what}: got {got} want {want}"); } }
    var tf = new[]{ false, true };
    foreach (var on in tf) foreach (var can in tf) foreach (var draw in tf) foreach (var sc in tf)
      Eq($"見せる on={on} can={can} draw={draw} scoped={sc}", mScope.Invoke(null, new object[]{ on, can, draw, sc }), on && can && draw && !sc);
    foreach (var was in tf) foreach (var now in tf) foreach (var dt in new[]{ -1f, 0f, 0.5f })
      Eq($"戻す was={was} now={now} dt={dt}", mReset.Invoke(null, new object[]{ was, now, dt }), was && !now && dt > 0f);
    foreach (var lo in tf) foreach (var dr in tf) foreach (var sc in tf)
      Eq($"見張り local={lo} drawing={dr} scoped={sc}", mTick.Invoke(null, new object[]{ lo, dr, sc }), lo && dr && !sc);
    foreach (var cur in new string[]{ null, "mc2h", "mc1h", "lsg" }) foreach (var on in tf) foreach (var empty in tf) foreach (var have in tf)
      Eq($"構え cur={cur ?? "なし"} on={on} empty={empty} have={have}", mPose.Invoke(null, new object[]{ cur, on, empty, have }), cur ?? (on && empty && have ? "bcpose" : null));
    foreach (var orig in new string[]{ "staff_fireball", "staff_lightningshot", "evpm:ls|greatsword", "", null }) foreach (var on in tf){
      string want = !on || string.IsNullOrEmpty(orig) || orig.StartsWith("evpm:") ? orig : "evpm:bcthrust|" + orig;
      Eq($"撃つ動き {orig ?? "null"} on={on}", mThrust.Invoke(null, new object[]{ orig, on }), want);
    }
    // 場面ごと（どの場面でどの動きを出すか）。負の対照は「出してはいけない」場面
    Eq("場面 素手で巻物を溜める→素手の構え", mPose.Invoke(null, new object[]{ null, true, true, true }), "bcpose");
    Eq("場面 素手で巻物を撃つ→突き出し", mThrust.Invoke(null, new object[]{ "staff_fireball", true }), "evpm:bcthrust|staff_fireball");
    Eq("負の対照 両手の杖で溜める→杖の構えのまま", mPose.Invoke(null, new object[]{ "mc2h", true, false, true }), "mc2h");
    Eq("負の対照 片手の杖で溜める→杖の構えのまま（手が空と見えても上書きしない）", mPose.Invoke(null, new object[]{ "mc1h", true, true, true }), "mc1h");
    Eq("負の対照 剣を持っている→素手の構えを付けない", mPose.Invoke(null, new object[]{ null, true, false, true }), null);
    Eq("負の対照 動き off→木の杖の動き", mThrust.Invoke(null, new object[]{ "staff_fireball", false }), "staff_fireball");
    Eq("負の対照 動き off→構えも付けない", mPose.Invoke(null, new object[]{ null, false, true, true }), null);
    Eq("負の対照 素手の杖が溜めでない（MagicCharge off）→素手の杖に見せない", mScope.Invoke(null, new object[]{ true, true, false, false }), false);
    Eq("負の対照 仮の杖をもう見せている（杖の魔法）→重ねない", mScope.Invoke(null, new object[]{ true, true, true, true }), false);
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"BareCast 素手の溜め・構え・突き出しの場面（負の対照つき）: {cases} 通り・食い違い {bad}");
  }
}
