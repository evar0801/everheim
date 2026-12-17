// 値の試験 DeepUnloadRule（2026-11-29）: 上下に離れた生き物を端末で抜く決まりと、砦の残骸を消してよいゾーンの決まり
using System; using System.Reflection; using HarmonyLib;
static partial class ValueCheck {
  static void DeepUnloadRule(Assembly everheim){
    var d = AccessTools.Method(everheim.GetType("Everheim.DeepUnload"), "Droppable");
    var r = AccessTools.Method(everheim.GetType("Everheim.ZonePurge"), "Refuse");
    if (d == null || r == null){ fail++; System.Console.WriteLine("FAIL DeepUnloadRule: Droppable か Refuse が見つからない"); return; }
    int n = 0, bad = 0;
    foreach (var c in new (bool tamed, string follow, bool want)[]{ (false, "", true), (false, null, true), (true, "", false), (false, "FriendB", false) }){
      n++; if ((bool)d.Invoke(null, new object[]{ c.tamed, c.follow }) != c.want){ bad++; System.Console.WriteLine($"FAIL Droppable {c}"); }
    }
    foreach (var c in new (bool gen, int gens, int targets, int kept, bool ok)[]{
      (false, 279, 244219, 0, true), (true, 279, 244219, 0, false), (false, 1, 1200, 0, false), (false, 0, 300, 0, false), (false, 279, 100, 100, false) }){
      n++; if (((string)r.Invoke(null, new object[]{ c.gen, c.gens, c.targets, c.kept }) == "") != c.ok){ bad++; System.Console.WriteLine($"FAIL Refuse {c}"); }
    }
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"DeepUnloadRule 頭上の物を読み込まない・残骸を消してよいゾーン: {n} 通り・食い違い {bad}");
  }
}
