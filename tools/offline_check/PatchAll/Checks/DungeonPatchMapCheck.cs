// API の試験 DungeonPatchMapCheck（2026-12-06）: 生成の1回に当たっている割り込みの地図を、実物の属性から作って固定する。
//
// なぜ: ダンジョンの直しの大半が「同じ口に2本当たっていて、どちらが効くか読み込み順で決まる」所で起きている
//   （V-756「向きを4つで読んでいて重なり防ぎが1度も効いていなかった」が1か月気づかれなかった）。
//   どの口に何本当たっているかは、8つのファイルを開かないと分からなかった。ここで1行にする。
//
// 読む物: Everheim の dll の型に付いた [HarmonyPatch(typeof(DungeonGenerator), …)] と、その中の
//   Prefix / Postfix / Finalizer / Transpiler と [HarmonyPriority]。TargetMethod() で口を決めている型も呼んで解く。
//
// 🔴 手で書いた期待は次の2つだけ（柵）。顔ぶれの一覧は実物から読んだ物（段B）で、増減に気づくための控え。
//   ①柵1: 同じ口に、同じ種類（前置き同士・後置き同士）が2本以上当たっていて、1本も優先度を明示していない組は 2 組まで。
//      今の2組は GetOpenConnection（扇の広がりと入口優先の前置き）と IsInsideDungeon（隣の墓との重なりの後置き）。
//      🔴 ここを増やすと、誰かの直しが黙って効かなくなる。増えたらこの試験が止める。
//   ②柵2: 口の顔ぶれが控えと違えば止める（足した・外した・名前を変えた）。直したうえで控えを書き直す。
using System; using System.Collections.Generic; using System.Linq; using System.Reflection;
using HarmonyLib;
static partial class ValueCheck {
  static void DungeonPatchMapCheck(Assembly everheim){
    int bad = 0;
    void Bad(string what){ bad++; System.Console.WriteLine("  DungeonPatchMap " + what); }

    // 口（関数名/引数の数）→ 当てている型。引数の数で Generate の2つの口を分ける。
    var map = new SortedDictionary<string, List<(string cls, string kinds, string prio)>>();
    string[] Kinds = { "Prefix", "Postfix", "Finalizer", "Transpiler" };

    foreach (Type t in everheim.GetTypes()){
      object[] attrs;
      try { attrs = t.GetCustomAttributes(typeof(HarmonyPatch), false); } catch { continue; }
      if (attrs.Length == 0) continue;
      string name = null; int argc = -1; bool mine = false;
      foreach (HarmonyPatch a in attrs.Cast<HarmonyPatch>()){
        var info = a.info;
        if (info == null) continue;
        if (info.declaringType == typeof(DungeonGenerator)) mine = true;
        if (!string.IsNullOrEmpty(info.methodName)) name = info.methodName;
        if (info.argumentTypes != null) argc = info.argumentTypes.Length;
      }
      // TargetMethod() で口を決めている型（属性だけでは分からない）
      var tm = AccessTools.Method(t, "TargetMethod");
      if (tm != null){
        try {
          var mb = tm.Invoke(null, null) as MethodBase;
          if (mb != null && mb.DeclaringType == typeof(DungeonGenerator)){ mine = true; name = mb.Name; argc = mb.GetParameters().Length; }
        } catch { /* 解けない型は下の「口が分からない」で出る */ }
      }
      if (!mine) continue;
      if (string.IsNullOrEmpty(name)){ Bad($"{t.Name}: DungeonGenerator に当てているが口の名前が読めない"); continue; }

      var ks = new List<string>(); var ps = new List<string>();
      foreach (string k in Kinds){
        var m = AccessTools.Method(t, k);
        if (m == null) continue;
        ks.Add(k);
        var pa = m.GetCustomAttributes(typeof(HarmonyPriority), false).Cast<HarmonyPriority>().FirstOrDefault()
              ?? t.GetCustomAttributes(typeof(HarmonyPriority), false).Cast<HarmonyPriority>().FirstOrDefault();
        if (pa != null) ps.Add($"{k}={pa.info.priority}");
      }
      if (ks.Count == 0){ Bad($"{t.Name}: {name} に当てているが Prefix / Postfix / Finalizer / Transpiler が無い"); continue; }

      string key = argc >= 0 ? $"{name}/{argc}" : name;
      if (!map.TryGetValue(key, out var list)) map[key] = list = new List<(string, string, string)>();
      list.Add((t.Name, string.Join("+", ks), ps.Count > 0 ? string.Join(" ", ps) : "-"));
    }

    // ───────── 控え（実物から読んだ顔ぶれ・段B・2026-12-06）
    var want = new SortedDictionary<string, string[]>{
      { "Awake",                   new[]{ "DeepDungeon_Awake" } },
      { "CheckRequiredRooms",      new[]{ "DeepLayout_CheckRequiredRooms" } },
      { "Generate/1",              new[]{ "DungeonGenerator_Generate_Diagnostics", "DungeonGenerator_Generate_Scale", "KitRooms_Generate" } },
      { "Generate/2",              new[]{ "DeepDungeon_Generate", "DungeonGrow_EnvAfterGenerate" } },
      { "GenerateDungeon",         new[]{ "DungeonGrow_GenerateDungeon" } },
      { "GetOpenConnection",       new[]{ "DeepCircle_GetOpenConnection", "DungeonGrow_GetOpenConnection" } },
      { "GetRandomRoom/1",         new[]{ "DungeonPaths_GetRandomRoom" } },
      { "GetRandomWeightedRoom/1", new[]{ "DungeonPaths_GetRandomWeightedRoom" } },
      { "GetWeightedRoom",         new[]{ "DungeonEndCapGuard_GetWeightedRoom" } },
      { "IsInsideDungeon",         new[]{ "DeepLayout_IsInsideDungeon", "DungeonGrow_IsInsideDungeon" } },
      { "PlaceOneRoom",            new[]{ "DungeonPaths_PlaceOneRoom" } },
      { "PlaceRoom/3",             new[]{ "DungeonEndCapGuard_PlaceRoom", "DungeonGrow_PlaceRoom" } },
      { "PlaceRoom/5",             new[]{ "KitRooms_PlaceRoom" } },
      { "PlaceRooms",              new[]{ "DeepLayout_PlaceRooms", "DungeonGenerator_PlaceRooms_Count", "DungeonPaths_PlaceRooms" } },
      { "SetupAvailableRooms",     new[]{ "DeepLayout_SetupAvailableRooms", "DungeonGenerator_SetupAvailableRooms_Diagnostics", "DungeonGenerator_SetupAvailableRooms_OreWeight" } },
      { "Spawn",                   new[]{ "DungeonGrow_EnvAfterSpawn" } },
    };

    // 優先度を明示していない重なりのうち、「順序が結果を変えない」理由を1件ずつ読んで確かめた物（2026-12-06・段B）。
    // 🔴 ここに無い重なりが出たら止める。足すときは、必ず理由を読んで書く（「たぶん独立」では足さない）。
    var allowed = new Dictionary<string, string>{
      { "Generate/1 Prefix",       "Scale は部屋の数と箱（m_min/maxRooms・m_zoneSize）を書き、KitRooms は自分の控え RestThisGen を空にするだけ。読む物も書く物も重ならない" },
      { "Generate/1 Postfix",      "Diagnostics はログを出すだけで何も書かない" },
      { "Generate/2 Postfix",      "DeepDungeon は層の印を付け、DungeonGrow.GrowEnv は生成器の高さ（1000m）と部屋の箱だけを見る。層の印を読まないので印の前後どちらでも同じ" },
      { "IsInsideDungeon Postfix", "どちらも __result を false にするだけで true に戻さない（先に false なら相手は即戻る）。数える欄がずれるだけ" },
      { "PlaceRooms Postfix",      "Count は数えてログに出すだけ。DeepLayout が特別な部屋を置く前に数えると、ログの部屋数がその分だけ少なく出る（挙動は変わらない）" },
    };

    // 地図を1行ずつ出す（ここを読めば、どの口に何本当たっているかが分かる）
    foreach (var kv in map){
      string tag = kv.Value.Count >= 2 ? "★" : " ";
      System.Console.WriteLine($"  {tag} {kv.Key,-26} {kv.Value.Count} 本: " +
        string.Join(" / ", kv.Value.OrderBy(v => v.cls).Select(v => $"{v.cls}[{v.kinds}{(v.prio == "-" ? "" : " " + v.prio)}]")));
    }

    // ───────── 柵2: 顔ぶれが控えと合っているか
    foreach (var kv in want){
      if (!map.TryGetValue(kv.Key, out var got)){ Bad($"{kv.Key}: 控えにあるのに1本も当たっていない"); continue; }
      var names = got.Select(v => v.cls).OrderBy(s => s).ToArray();
      if (!names.SequenceEqual(kv.Value.OrderBy(s => s)))
        Bad($"{kv.Key} の顔ぶれ: got [{string.Join(",", names)}] want [{string.Join(",", kv.Value)}]");
    }
    foreach (var kv in map)
      if (!want.ContainsKey(kv.Key))
        Bad($"{kv.Key}: 控えに無い口へ {kv.Value.Count} 本当たっている（{string.Join(",", kv.Value.Select(v => v.cls))}）。順序を確かめて控えに足す");

    // ───────── 柵1: 優先度を明示していない重なりは、理由を読んで確かめた物だけ
    var unguarded = new List<string>();
    foreach (var kv in map){
      if (kv.Value.Count < 2) continue;
      foreach (string k in Kinds){
        var same = kv.Value.Where(v => v.kinds.Contains(k)).ToList();
        if (same.Count < 2) continue;
        if (same.Any(v => v.prio.Contains(k + "="))) continue;   // 1本でも明示していれば順序が読める
        unguarded.Add($"{kv.Key} {k}");
      }
    }
    foreach (string u in unguarded)
      System.Console.WriteLine($"  {(allowed.ContainsKey(u) ? "・" : "!")} 優先度なしの重なり {u}: "
        + (allowed.TryGetValue(u, out string why) ? why : "🔴 理由が控えに無い"));
    foreach (string u in unguarded.Where(u => !allowed.ContainsKey(u)))
      Bad($"{u}: 優先度を明示していない重なりが新しく増えた。[HarmonyPriority] を付けるか、順序が結果を変えない理由を読んで allowed に書く");
    foreach (string a in allowed.Keys.Where(a => !unguarded.Contains(a)))
      System.Console.WriteLine($"  INFO 重なり {a} は無くなった（優先度が付いたか、片方が消えた）。allowed から外してよい");

    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ")
      + $"DungeonPatchMap 生成への割り込みの地図: 口 {map.Count}・割り込み {map.Sum(kv => kv.Value.Count)} 本・2本以上の口 {map.Count(kv => kv.Value.Count >= 2)}"
      + $"・優先度なしの重なり {unguarded.Count} 組（理由を確かめた物 {unguarded.Count(allowed.ContainsKey)}）・食い違い {bad}");
  }
}
