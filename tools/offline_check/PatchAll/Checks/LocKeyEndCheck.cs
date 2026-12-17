// 値の試験 LocKeyEndCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// 訳の鍵の終わり（LocKeyEnd.NextWord・2026-11-27 魔法の品の名前が「[mod_epicloot_me_…prefix1$…suffix1のルーンのマント]」）。
  /// 負の対照: 半角の区切り（空白・括弧・点）で終わる今までの鍵は、同じ所で終わる。
  static void LocKeyEndCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.LocKeyEnd");
    var m = t == null ? null : AccessTools.Method(t, "NextWord");
    if (m == null){ fail++; System.Console.WriteLine("FAIL LocKeyEnd: NextWord が見つからない"); return; }
    System.Collections.Generic.List<string> Words(string s){
      var ws = new System.Collections.Generic.List<string>(); int at = 0;
      for (int guard = 0; guard < 20; guard++){
        var a = new object[]{ s, at, null, 0, 0 };
        if (!(bool)m.Invoke(null, a)) break;
        ws.Add((string)a[2]); at = (int)a[4];
      }
      return ws;
    }
    int cases = 0, bad = 0;
    void Eq(string what, System.Collections.Generic.List<string> got, string want){ cases++; string g = string.Join("|", got); if (g != want){ bad++; System.Console.WriteLine($"  LocKeyEnd {what}: got 「{g}」 want 「{want}」"); } }
    Eq("前の語と後ろの語と日本語がすき間なく続く", Words("$mod_epicloot_me_addfrostresistance_prefix1$mod_epicloot_me_modifyarmor_suffix1のルーンのマント"), "mod_epicloot_me_addfrostresistance_prefix1|mod_epicloot_me_modifyarmor_suffix1");
    Eq("鍵の直後に日本語", Words("$item_sword_ironの改"), "item_sword_iron");
    Eq("負の対照 空白で終わる", Words("$item_a $item_b"), "item_a|item_b");
    Eq("負の対照 括弧と点で終わる", Words("($item_a).x"), "item_a");
    Eq("負の対照 鍵が無い", Words("ただの文"), "");
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"LocKeyEnd 訳の鍵の終わり: {cases} 通り・食い違い {bad}");
  }
}
