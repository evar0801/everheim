// 値の試験 ChestTrapLureCheck（2026-12-05・キュー fb1205 J-13。作者「そのダンジョンの階層の敵のヘイトを買うタール罠が全然敵が集まってこない上になんかただその部屋に沸くようになってる」）
// ロジックテスト: タールの引き寄せの判断（ChestTrapLure）を仕様の表と突き合わせる。期待値は 1.0 の MonsterAI を逆コンパイルして読んだ決まりから手で書いた。
//   ① 知らせを受けた敵: 持ち主でなければ何もしない／眠っていれば「起こす＋狙う」／起きていれば「狙う」／向かう人が見つからなければ何もしない
//   ② 引き寄せる相手: 同じ階層の、飼いならしていない生きた敵だけ（全 2^6×高さ の組み合わせ）
//   ③ 送り直し: 罠から hold 秒の間・interval 秒おき。hold 0 なら送らない
//   負の対照: 直す前の形（眠っていても狙うだけ・1回だけ送る）を見本の側で同じ表に掛け、眠っている敵が動かない回と、20 秒の間に送る回数の違いを数える。
using System; using System.Collections.Generic; using System.Linq; using System.Reflection;
static partial class ValueCheck {
  static void ChestTrapLureCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.ChestTrapLure");
    if (t == null){ fail++; System.Console.WriteLine("FAIL ChestTrapLure: ChestTrapLure が見つからない"); return; }
    var mOn = t.GetMethod("OnLure"); var mEl = t.GetMethod("Eligible"); var mRs = t.GetMethod("ShouldResend");
    var tStep = t.GetNestedType("Step");
    if (mOn == null || mEl == null || mRs == null || tStep == null){ fail++; System.Console.WriteLine("FAIL ChestTrapLure: OnLure・Eligible・ShouldResend・Step のどれかが無い"); return; }
    int Wake = (int)Enum.Parse(tStep, "Wake"), Target = (int)Enum.Parse(tStep, "Target");
    int On(bool owner, bool sleeping, bool found) => Convert.ToInt32(mOn.Invoke(null, new object[]{ owner, sleeping, found }));
    int cases = 0, bad = 0;
    void Eq<T>(string what, T got, T want){ cases++; if (!EqualityComparer<T>.Default.Equals(got, want)){ bad++; if (bad <= 10) System.Console.WriteLine($"  ChestTrapLure {what}: got {got} want {want}"); } }

    // ① 知らせを受けた敵
    int oldStuck = 0;
    foreach (bool owner in new[]{ false, true }) foreach (bool sleeping in new[]{ false, true }) foreach (bool found in new[]{ false, true }){
      int want = !owner || !found ? 0 : sleeping ? (Wake | Target) : Target;
      Eq($"OnLure 持ち主={owner} 眠り={sleeping} 相手={found}", On(owner, sleeping, found), want);
      // 直す前: 持ち主で相手が見つかれば狙うだけ（起こさない）→ 眠っている敵は UpdateAI が戻って動かない
      int old = owner && found ? Target : 0;
      if (owner && found && sleeping && (old & Wake) == 0) oldStuck++;
    }
    Eq("起こしてから狙う（眠りのとき Wake と Target の両方）", (On(true, true, true) & Wake) != 0 && (On(true, true, true) & Target) != 0, true);

    // ② 引き寄せる相手
    foreach (bool pl in new[]{ false, true }) foreach (bool tm in new[]{ false, true }) foreach (bool dd in new[]{ false, true })
    foreach (bool ma in new[]{ false, true }) foreach (bool en in new[]{ false, true }) foreach (float dy in new[]{ -20f, -12f, 0f, 11.9f, 12f, 12.1f, 30f }){
      bool want = !pl && !tm && !dd && ma && en && Math.Abs(dy) <= 12f;
      Eq($"Eligible 人={pl} 飼={tm} 死={dd} MonsterAI={ma} 敵={en} 高さ={dy}", (bool)mEl.Invoke(null, new object[]{ pl, tm, dd, dy, 12f, ma, en }), want);
    }

    // ③ 送り直し（罠 0 秒・hold 20・interval 2 を 0.25 秒ずつ回す）
    int Sends(float hold, float interval){
      int n = 0; float last = 0f;
      for (float now = 0f; now <= 40f; now += 0.25f)
        if ((bool)mRs.Invoke(null, new object[]{ now, 0f, hold, last, interval })){ n++; last = now; }
      return n;
    }
    Eq("送り直し 20秒・2秒おき = 10回", Sends(20f, 2f), 10);
    Eq("送り直し hold 0 は送らない", Sends(0f, 2f), 0);
    Eq("送り直し hold を過ぎたら送らない", (bool)mRs.Invoke(null, new object[]{ 20.5f, 0f, 20f, 0f, 2f }), false);
    Eq("送り直し 間が短いと送らない", (bool)mRs.Invoke(null, new object[]{ 5f, 0f, 20f, 4f, 2f }), false);
    Eq("送り直し interval 0 でも毎こまは送らない（下限 0.1 秒）", Sends(1f, 0f) <= 11, true);
    int oldSends = 0;   // 直す前: 当たったときに1回送るだけ

    bool ok = bad == 0 && oldStuck > 0 && oldSends < Sends(20f, 2f);
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"ChestTrapLure 起こしてから狙う・同じ階層の敵だけ・送り直し: {cases} 通り・食い違い {bad}・直す前の形だと眠っている敵が動かない組 {oldStuck}・送り直し 前 {oldSends} 回 → 今 {Sends(20f, 2f)} 回（負の対照）");
  }
}
