// 値の試験 DvergrWantedCheck（2026-12-05・友人「ドヴェルグ少し殴っただけなのに手配度星5問題(星5になったら消えない？)」）
// ロジックテスト: DvergrWantedRules（手配度の判断の関数）を仕様の表と突き合わせる。期待値は仕様から手で書いた（実装の出力を写していない）。
// APIテスト: 破片石の差し込みが当てる EpicLoot の名前を、読み込まれていれば本物の型で引く（無ければ名前を出して飛ばす）。
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  static void DvergrWantedCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.DvergrWantedRules");
    if (t == null){ fail++; System.Console.WriteLine("FAIL DvergrWanted: DvergrWantedRules が見つからない"); return; }
    MethodInfo M(string n){ var m = AccessTools.Method(t, n); if (m == null) throw new Exception("無い: " + n); return m; }
    var mCount = M("CountHit"); var mKind = M("HitKind"); var mIdx = M("HitPtsIndex"); var mCap = M("CapIncident");
    var mStars = M("Stars"); var mDecay = M("Decay"); var mAtone = M("AtonementCost"); var mAmn = M("AmnestyDue"); var mMay = M("BonusMayHit");
    int[] TH = { 1, 8, 25, 50, 90 };                       // 本番の StarThresholds（段B: 専用サーバーの evar.everheim.cfg）
    const int ASSAULT = 4, MURDER = 10, RESIST = 1, CAP = 24; const float CD = 20f;
    bool Count(float now, float last) => (bool)mCount.Invoke(null, new object[]{ now, last, CD });
    string Kind(bool pu, bool ho, bool de) => (string)mKind.Invoke(null, new object[]{ pu, ho, de });
    int Idx(bool pu, bool ho, bool de) => (int)mIdx.Invoke(null, new object[]{ pu, ho, de });
    int Cap(int so, int add, int cap, bool un) => (int)mCap.Invoke(null, new object[]{ so, add, cap, un });
    int Stars(float p) => (int)mStars.Invoke(null, new object[]{ p, TH });
    float Decay(float p, float dt, bool mist, bool pend, int perm) => (float)mDecay.Invoke(null, new object[]{ p, dt, mist, pend, 4f, 1f, perm, TH });
    int Atone(int p, int per, int max) => (int)mAtone.Invoke(null, new object[]{ p, per, max });
    bool Amn(string s, string a) => (bool)mAmn.Invoke(null, new object[]{ s, a });
    bool May(bool pl, bool ta, bool e1, bool e2) => (bool)mMay.Invoke(null, new object[]{ pl, ta, e1, e2 });

    int cases = 0, bad = 0;
    void Eq<T>(string what, T got, T want){ cases++; if (!EqualityComparer<T>.Default.Equals(got, want)){ bad++; System.Console.WriteLine($"  DvergrWanted {what}: got {got} want {want}"); } }
    void Near(string what, float got, float want){ cases++; if (Math.Abs(got - want) > 0.01f){ bad++; System.Console.WriteLine($"  DvergrWanted {what}: got {got} want {want}"); } }

    // ── ★の段 ──
    Eq("★ 0点", Stars(0), 0); Eq("★ 1点", Stars(1), 1); Eq("★ 7.9点", Stars(7.9f), 1); Eq("★ 8点", Stars(8), 2);
    Eq("★ 24点", Stars(24), 2); Eq("★ 25点", Stars(25), 3); Eq("★ 89点", Stars(89), 4); Eq("★ 90点", Stars(90), 5); Eq("★ 98点(友人B)", Stars(98), 5);

    // ── 同じ相手の間隔 ──
    Eq("間隔 初めて", Count(0f, -1f), true); Eq("間隔 19.9秒後", Count(19.9f, 0f), false); Eq("間隔 20秒後", Count(20f, 0f), true);

    // ── 罪の種類と点の添え字（殴る/壊す/強奪/暴行/殺害/追っ手を殴る/追っ手を倒す＝0..6）──
    Eq("種類 敵でない相手を殴る", Kind(false, false, false), "assault"); Eq("添え字 同", Idx(false, false, false), 3);
    Eq("種類 敵でない相手を倒す", Kind(false, false, true), "murder"); Eq("添え字 同", Idx(false, false, true), 4);
    Eq("種類 襲ってくる相手を殴り返す", Kind(false, true, false), "resist"); Eq("添え字 同", Idx(false, true, false), 5);
    Eq("種類 襲ってくる相手を倒す", Kind(false, true, true), "resist"); Eq("添え字 同", Idx(false, true, true), 6);
    Eq("種類 追っ手を倒す", Kind(true, false, true), "resist"); Eq("添え字 同", Idx(true, false, true), 6);

    // ── 騒ぎの上限 ──
    Eq("上限 空きあり", Cap(0, 4, CAP, false), 4); Eq("上限 端数", Cap(22, 4, CAP, false), 2); Eq("上限 満杯", Cap(24, 4, CAP, false), 0);
    Eq("上限 殺しは外", Cap(24, 10, CAP, true), 10); Eq("上限 0は無し", Cap(100, 4, 0, false), 4); Eq("上限 0点", Cap(0, 0, CAP, false), 0);

    // ── 流れ: 少し殴っただけ（1体に10秒で30発＝連撃・燃焼の継続ダメージ・破片石の範囲）──
    float Brawl(int victims, float seconds, float every, bool fixedRules){
      var last = new Dictionary<int, float>(); float pts = 0; int incident = 0;
      for (float now = 0; now < seconds; now += every)
        for (int v = 0; v < victims; v++){
          if (fixedRules){
            float l; if (!last.TryGetValue(v, out l)) l = -1f;
            if (!Count(now, l)) continue; last[v] = now;
            int add = Cap(incident, ASSAULT, CAP, false); incident += add; pts += add;
          } else pts += ASSAULT;      // 直す前: 1発ごとに4点・上限なし
        }
      return pts;
    }
    float oneFixed = Brawl(1, 10f, 1f/3f, true), oneOld = Brawl(1, 10f, 1f/3f, false);
    Eq("少し殴った 直した後の★", Stars(oneFixed), 1);
    Eq("負の対照 直す前の形は★5（友人の症状）", Stars(oneOld), 5);
    float threeFixed = Brawl(3, 60f, 0.5f, true);
    Eq("3体と1分殴り合い 直した後の点（上限24）", threeFixed, 24f); Eq("同 ★2", Stars(threeFixed), 2);
    // 抵抗: 手配で襲ってくる相手を殴り返しても、間隔ごとに1点（20秒に1回×1分×3体＝9点）
    { var last = new Dictionary<int, float>(); int pts = 0;
      for (float now = 0; now < 60f; now += 0.5f) for (int v = 0; v < 3; v++){
        float l; if (!last.TryGetValue(v, out l)) l = -1f; if (!Count(now, l)) continue; last[v] = now;
        pts += Idx(false, true, false) == 5 ? RESIST : ASSAULT; }
      Eq("襲われて1分殴り返す 点", pts, 9); }

    // ── 時間で下がる ──
    Near("霧の外 98点を10分", Decay(98, 600, false, false, 0), 58f);
    Near("霧の外 98点を25分で0", Decay(98, 1500, false, false, 0), 0f);
    Near("霧の中 98点を10分", Decay(98, 600, true, false, 0), 88f);
    Near("通報待ちの間は下げない", Decay(98, 600, false, true, 0), 98f);
    Near("負の対照 直す前の形（★3以上は永久）だと98点のまま", Decay(98, 6000, false, false, 3), 98f);
    Near("負の対照 直す前の形でも★2は下がる", Decay(20, 60, false, false, 3), 16f);

    // ── 詫び金 ──
    Eq("詫び金 98点 上限1500", Atone(98, 120, 1500), 1500); Eq("詫び金 5点", Atone(5, 120, 1500), 600);
    Eq("負の対照 上限なしだと 11760", Atone(98, 120, 0), 11760); Eq("詫び金 0点", Atone(0, 120, 1500), 0);

    // ── 恩赦 ──
    Eq("恩赦 まだ受けていない", Amn("20261205", null), true); Eq("恩赦 受けた", Amn("20261205", "20261205"), false);
    Eq("恩赦 次の印", Amn("20261206", "20261205"), true); Eq("恩赦 空", Amn("", null), false); Eq("恩赦 0", Amn("0", null), false);

    // ── 破片石を当てるか（IsEnemy の両向き）──
    Eq("破片石 敵でないドヴェルグ", May(false, false, false, false), false);
    Eq("破片石 手配で襲ってくるドヴェルグ", May(false, false, true, true), true);
    Eq("破片石 シカ（プレイヤーから見て敵）", May(false, false, false, true), true);
    Eq("破片石 プレイヤー", May(true, false, true, true), false);
    Eq("破片石 飼いならした物", May(false, true, true, true), false);

    // ── APIテスト: 破片石の差し込みが引く名前（EpicLoot が読み込まれているときだけ）──
    var hs = AccessTools.TypeByName("EpicLoot.src.Magic.MagicItemEffects.Helpers.HitSource");
    if (hs == null) System.Console.WriteLine("  DvergrWanted SKIP EpicLoot が読み込まれていない（--others で回すと名前を引く）");
    else {
      Eq("API HitSource.IsBonusHit", AccessTools.PropertyGetter(hs, "IsBonusHit") != null, true);
      Eq("API ElderForestsAid.Immobilize(Player,float)", AccessTools.Method("EpicLoot.MagicItemEffects.Shards.ElderForestsAid:Immobilize", new[]{ typeof(Player), typeof(float) }) != null, true);
      Eq("API AdrenalineFrostWave.OnAdrenalineActivated(Player)", AccessTools.Method("EpicLoot.MagicItemEffects.Shards.AdrenalineFrostWave:OnAdrenalineActivated", new[]{ typeof(Player) }) != null, true);
    }
    Eq("API Character.Damage(HitData) がある", AccessTools.Method(typeof(Character), "Damage", new[]{ typeof(HitData) }) != null, true);
    Eq("API SEMan.m_character がある", AccessTools.Field(typeof(SEMan), "m_character") != null, true);

    // ── ② 取引: 信用の恩赦（本番の帳簿は -100＝疎まれ者で、売り物とサービスが全員から消えていた）──
    var mCr = M("CreditAfterAmnesty");
    int Cr(int c) => (int)mCr.Invoke(null, new object[]{ c });
    Eq("信用の恩赦 -100（本番）", Cr(-100), 0); Eq("信用の恩赦 -1", Cr(-1), 0); Eq("信用の恩赦 0", Cr(0), 0); Eq("信用の恩赦 プラスは触らない", Cr(37), 37);

    // ── ② 取引: 行の印（APIテスト: 本物の DvergrTrade.Row を呼ぶ）と、バニラの購入ボタンがその印を読むこと（IL）──
    var tt = everheim.GetType("Everheim.DvergrTrade");
    var row = tt == null ? null : AccessTools.Method(tt, "Row");
    if (row == null){ cases++; bad++; System.Console.WriteLine("  DvergrWanted DvergrTrade.Row が見つからない"); }
    else {
      var it = (Trader.TradeItem)row.Invoke(null, new object[]{ "霧の地図", "", null, 250 });
      Eq("API 行は prefab を持たない", it.m_prefab == null, true);
      Eq("API 行に m_incrementKey の印がある（持ち物が満杯でも押せる）", !string.IsNullOrEmpty(it.m_incrementKey), true);
      Eq("API 印は DvergrTrade.RowKey", it.m_incrementKey, (string)tt.GetField("RowKey").GetRawConstantValue());
    }
    var ubb = AccessTools.Method(typeof(StoreGui), "UpdateBuyButton");
    var il = ubb == null ? new List<CodeInstruction>() : PatchProcessor.GetOriginalInstructions(ubb);
    Eq("API バニラの UpdateBuyButton は m_incrementKey を読む", il.Any(c => c.operand is FieldInfo f && f.Name == "m_incrementKey"), true);
    Eq("API バニラの UpdateBuyButton は空きマスを見る", il.Any(c => c.operand is MethodInfo mi && mi.Name == "HaveEmptySlot"), true);
    var bsi = AccessTools.Method(typeof(StoreGui), "BuySelectedItem");
    var il2 = bsi == null ? new List<CodeInstruction>() : PatchProcessor.GetOriginalInstructions(bsi);
    Eq("API バニラの BuySelectedItem は m_incrementKey でキーを増やす（だから自分の行は横取りで止める）", il2.Any(c => c.operand is MethodInfo mi && mi.Name == "AddUniqueKeyValue"), true);

    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"DvergrWanted 手配度の判断・破片石の的・取引の信用と行の印: {cases} 通り・食い違い {bad}");
  }
}
