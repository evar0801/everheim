// 値の試験 ModerRaidRuleCheck（ロジックテスト・2026-12-05）
// 友人「ボス戦中にモデルが襲来する」「モデルの襲来頻度が多すぎる」
// 呼ぶのは Everheim.ModerRaidRules.BossFightNear と DefaultChance、ModerRaidConfig.Chance（cfg の写しで Bind された物）。
// 期待値は手で書いた: 半径 100m の球の中に、襲撃の印の無い（stage 0）ボスが1体でもいれば「ボス戦の最中」。高さも距離に入れる。
using System; using System.Collections.Generic; using System.Reflection; using BepInEx.Configuration; using HarmonyLib; using UnityEngine;
static partial class ValueCheck {
  static void ModerRaidRuleCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.ModerRaidRules");
    var near = t == null ? null : AccessTools.Method(t, "BossFightNear");
    if (near == null){ fail++; System.Console.WriteLine("FAIL ModerRaidRule: BossFightNear が見つからない"); return; }
    Func<Vector3, List<Vector3>, List<int>, float, bool> Near = (p, b, s, r) => (bool)near.Invoke(null, new object[]{ p, b, s, r });

    // ① ボスの位置 × 襲撃の印 × 半径。人は (1000, 200, -500)
    var player = new Vector3(1000f, 200f, -500f);
    var offs = new (Vector3 d, bool inside)[]{
      (new Vector3(0,0,0), true), (new Vector3(99.9f,0,0), true), (new Vector3(100f,0,0), true), (new Vector3(100.1f,0,0), false),
      (new Vector3(60,0,80), true), (new Vector3(60,0,80.2f), false), (new Vector3(0,99,0), true), (new Vector3(0,4800,0), false),
      (new Vector3(-70,-70,0), true), (new Vector3(-71,-71,0), false), (new Vector3(500,0,500), false) };
    int cases = 0, bad = 0;
    foreach (var o in offs) foreach (int stage in new[]{0,1,2,3}){
      cases++;
      bool want = o.inside && stage == 0;
      bool got = Near(player, new List<Vector3>{ player + o.d }, new List<int>{ stage }, 100f);
      if (got != want){ bad++; if (bad <= 5) System.Console.WriteLine($"  NG ModerRaidRule ずれ {o.d} 印 {stage}: got {got} want {want}"); }
    }
    // 複数: 遠いボス＋襲撃のモデル（近い）＋近いボス → 近いボスで true。近いボスを外すと false
    cases++; if (!Near(player, new List<Vector3>{ player + new Vector3(500,0,0), player + new Vector3(10,0,0), player + new Vector3(30,0,0) }, new List<int>{ 0, 1, 0 }, 100f)) bad++;
    cases++; if (Near(player, new List<Vector3>{ player + new Vector3(500,0,0), player + new Vector3(10,0,0) }, new List<int>{ 0, 1 }, 100f)) bad++;
    cases++; if (Near(player, new List<Vector3>(), new List<int>(), 100f)) bad++;
    bool ok1 = bad == 0; if (ok1) pass++; else fail++;
    System.Console.WriteLine((ok1 ? "PASS " : "FAIL ") + $"ModerRaidRule ボス戦の最中の判定: {cases} 通り・食い違い {bad}");

    // ② 頻度: 既定の確率が前（0.3）の半分。1時間に起きる見込み（抽選 20 分ごと・重み 1）が 0.9 → 0.45 回
    float def = (float)AccessTools.Field(t, "DefaultChance").GetValue(null);
    var cfgT = everheim.GetType("Everheim.ModerRaidConfig");
    var entry = AccessTools.Field(cfgT, "Chance")?.GetValue(null) as ConfigEntry<float>;
    bool keyNew = entry != null && entry.Definition.Key != "Chance";   // 前のキーは友人とサーバーの cfg に 0.3 で残っていて、既定を変えても効かない
    bool ok2 = Math.Abs(def - 0.15f) < 1e-6 && entry != null && Math.Abs((float)entry.DefaultValue - def) < 1e-6 && keyNew;
    if (ok2) pass++; else fail++;
    System.Console.WriteLine((ok2 ? "PASS " : "FAIL ") + $"ModerRaidRule 頻度は前の半分: 既定 {def}（前 0.3）・キー {(entry == null ? "無し" : entry.Definition.Key)}・cfg の写しの値 {(entry == null ? -1 : entry.Value)}・1時間の見込み {3 * 0.3:F2} → {3 * def:F2} 回");
  }
}
