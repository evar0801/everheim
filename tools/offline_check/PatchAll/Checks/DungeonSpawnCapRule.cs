// 値の試験 DungeonSpawnCapRule（2026-12-06）: ダンジョンの中の湧き場の数の上限（DungeonSpawnCap.Skip）
// 期待値は仕様（高さ 4000m より上・この湧き場の敵が居ない・近くに生きている敵が上限以上 → 湧かせない。上限 0 は無効）から手で書いた。
using System; using System.Reflection; using HarmonyLib;
static partial class ValueCheck {
  static void DungeonSpawnCapRule(Assembly everheim){
    var t = everheim.GetType("Everheim.DungeonSpawnCap");
    var m = t == null ? null : AccessTools.Method(t, "Skip");
    var up = everheim.GetType("Everheim.DungeonSpawnCap_UpdateSpawner");
    if (m == null || up == null){ fail++; System.Console.WriteLine("FAIL DungeonSpawnCapRule: DungeonSpawnCap.Skip / DungeonSpawnCap_UpdateSpawner が見つからない"); return; }
    var cases = new (float y, int near, int cap, bool living, bool want, string what)[]{
      (5100f, 12, 12, false, true,  "ダンジョンの中・近くに 12 体（上限 12）→ 湧かせない"),
      (5100f, 40, 12, false, true,  "ダンジョンの中・近くに 40 体 → 湧かせない"),
      (5100f, 11, 12, false, false, "近くに 11 体 → 湧く"),
      (5100f, 40, 12, true,  false, "この湧き場の敵がまだ生きている → バニラのまま"),
      (120f,  40, 12, false, false, "地上 → バニラのまま"),
      (4000f, 40, 12, false, false, "高さ 4000m ちょうど → 地上扱い"),
      (4000.5f, 12, 12, false, true, "高さ 4000.5m → ダンジョンの中"),
      (5100f, 40, 0,  false, false, "上限 0 → 無効"),
    };
    int n = 0, bad = 0, oldDiff = 0;
    foreach (var c in cases){
      n++;
      bool got = (bool)m.Invoke(null, new object[]{ c.y, c.near, c.cap, c.living });
      if (got != c.want){ bad++; System.Console.WriteLine($"FAIL DungeonSpawnCapRule {c.what}: got {got} want {c.want}"); }
      if (c.want) oldDiff++;   // 負の対照: 前の作り（いつも湧かせる）と食い違う組
    }
    // 当たり先: バニラの CreatureSpawner に UpdateSpawner と m_nview があるか（文字で引く名前の照合）
    var cs = typeof(CreatureSpawner);
    n++; if (AccessTools.Method(cs, "UpdateSpawner") == null || AccessTools.Field(cs, "m_nview") == null){ bad++; System.Console.WriteLine("FAIL DungeonSpawnCapRule: CreatureSpawner.UpdateSpawner / m_nview が無い"); }
    var eg = everheim.GetType("Everheim.DungeonSpawnCap_EggHatch");
    n++; if (eg == null || AccessTools.Method(typeof(EggHatch), "CheckSpawn") == null || AccessTools.Field(typeof(EggHatch), "m_nview") == null){ bad++; System.Console.WriteLine("FAIL DungeonSpawnCapRule: 卵の差し込み / EggHatch.CheckSpawn / m_nview が無い"); }
    bool ok = bad == 0 && oldDiff >= 2;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"DungeonSpawnCapRule ダンジョンの湧き場は近くの敵が上限以上なら湧かせない: {n} 通り・食い違い {bad}（前の作りと違う組 {oldDiff}＝負の対照）");
  }
}
