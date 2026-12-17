// 値の試験 SummonRuleCheck（召喚のコスト・封印・星・2026-11-30・V-779 の 11〜15）
using System; using System.Collections.Generic; using System.Reflection; using System.Runtime.Serialization; using HarmonyLib;
static partial class ValueCheck {
  /// 期待値は docs/design/magic_rework_20261130.md の「召喚コスト」の表と「決まったこと」12〜15 から手で書いた（実装の出力を写していない）。
  /// 召喚の prefab 名は、MagicRevamp 1.5.1 と MagicPlugin の Create、ゲームのログの「召喚の魔法」から（段B）。
  /// 表を出す: SUMMON_TABLE=1。
  static void SummonRuleCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.SummonRule");
    if (t == null){ fail++; System.Console.WriteLine("FAIL SummonRule: 型が見つからない"); return; }
    Func<string, object[], object> call = (n, a) => AccessTools.Method(t, n).Invoke(null, a);
    int cases = 0, bad = 0;
    Action<string, bool> want = (what, ok) => { cases++; if (!ok){ bad++; if (bad <= 20) System.Console.WriteLine("FAIL SummonRule " + what); } };
    Func<double, double, bool> near = (a, b) => Math.Abs(a - b) < 1e-3;
    Func<string, float, int> cost = (p, hp) => (int)call("Cost", new object[]{ p, hp });

    // 1. コスト表（設計の表の全部）と、呼ぶ物の名前 → 元の敵
    string table = "Boar=1,Neck=1,GreenSpider=3,Greydwarf=1,Skeleton=1,Greydwarf_Elite=3,Troll=6,Blob=2,Draugr=2,Surtling=3,Draugr_Ranged=4,Wraith=4,Abomination=8," +
      "Bat=1,Wolf=3,Ulv=3,Hatchling=5,Fenring_Cultist=5,Fenring=6,StoneGolem=8,Goblin=4,GoblinArcher=5,BlobTar=5,GoblinShaman=7,Lox=8,GoblinBrute=9,Deathsquito=16," +
      "Seeker=6,Tick=10,SeekerBrute=12,Gjall=14,BlobLava=6,Charred_Archer=8,Asksvin=9,Charred_Melee=12,FallenValkyrie=16,Morgen=18";
    foreach (string kv in table.Split(',')){ var w = kv.Split('='); want("コスト " + w[0], cost(w[0], 9999f) == int.Parse(w[1])); }
    string summons = "BMR_SummonBoar=1,BMR_SummonNeck=1,BMR_SummonGreydwarf=1,BMR_SummonGreydwarf_Elite=3,BMR_SummonSkeleton=1,BMR_SummonTroll=6,BMR_SummonDraugr=2,BMR_SummonDraugr_Ranged=4," +
      "BMR_SummonAbomination=8,BMR_SummonWolf=3,BMR_SummonHatchling=5,BMR_SummonUlv=3,BMR_SummonStoneGolem=8,BMR_SummonFenring_Cultist=5,BMR_SummonBat=1,BMR_SummonLox=8,BMR_SummonGoblin=4," +
      "BMR_SummonGoblinArcher=5,BMR_SummonGoblinBrute=9,BMR_SummonDeathsquito=16,BMR_SummonSeeker=6,BMR_SummonSeekerBrute=12,BMR_SummonAsksvin=9,BMR_SummonCharredMelee=12,BMR_SummonBlob=2," +
      "BMR_SummonBlobLava=6,BMR_SummonBlobTar=5,BMR_SummonFallenValkyrie=16,BMR_SummonSurtling=3,BMR_SummonWraith=4,Skeleton_Friendly=1,Troll_Summoned=6,BMP_CultistFriendly=5,BMP_AsksvinFriendly=9," +
      "BMP_CharredMeleeFriendly=12,BMP_CharredRangeFriendly=8,BMP_HatchlingFriendly=5,BMP_SeekerBruteFriendly=12,BMP_ValkyrieFriendly=16,Wolf_spiritcaller=3,Boar_spiritcaller=1,SummonedSurtling_TW=3,SummonedGolem_TW=8," +
      // 設計の表に無く、推奨で決めた物
      "BMP_BjornFriendly=6,BMP_VileFriendly=9,Bjorn_spiritcaller=6,Moose_spiritcaller=8,BMP_NeckFriendly=3,BMP_ArmoredSkellies=4,BMP_ToxicSlime_Friendly=4,BMP_FierySlime_Friendly=4,BMP_IcycleSlime_Friendly=4,BMP_LightningSlime_Friendly=4";
    foreach (string kv in summons.Split(',')){ var w = kv.Split('='); want("召喚の名前 " + w[0], cost(w[0], 9999f) == int.Parse(w[1])); }
    want("表に無い 体力250", cost("X_Unknown", 250f) == 3); want("表に無い 体力1", cost("X_Unknown", 1f) == 1); want("表に無い 体力9999", cost("X_Unknown", 9999f) == 18);

    // 2. 持てるコスト（4＋血の魔法5ごとに1）と、超えると出せない
    foreach (var m in new (float, int)[]{ (0, 4), (4.9f, 4), (5, 5), (50, 14), (99, 23), (100, 24) }) want("持てるコスト 血" + m.Item1, (int)call("Capacity", new object[]{ m.Item1, 4, 5f }) == m.Item2);
    for (int used = 0; used <= 24; used++) foreach (int c in new[]{ 1, 4, 16 }) foreach (int cap in new[]{ 4, 5, 14, 24 })
      want("出せるか 出している" + used + " 次" + c + " 持てる" + cap, (bool)call("Fits", new object[]{ used, c, cap }) == !(used + c > cap));

    // 3. 封印の割合: 1秒3% × (1＋合計)・99% で止まる。0.02秒のこまで回す
    foreach (float speed in new[]{ 1f, 1.5f, 2f, 3f }) foreach (float sec in new[]{ 1f, 10f, 15f, 20f, 33f, 60f }){
      float share = 0f; int n = (int)Math.Round(sec / 0.02f);
      for (int i = 0; i < n; i++) share = (float)call("Step", new object[]{ share, 0.02f, speed, 0.03f, 0.99f });
      double w = Math.Min(0.99, 0.03 * speed * sec);
      want("封印 " + sec + "秒 速さ" + speed + " → " + share + "（見本 " + w + "）", Math.Abs(share - w) < 2e-3);
    }
    want("封印の上限 何も無い", near((float)call("MaxShare", new object[]{ 300f, 0f, 0.99f }), 0.99));
    want("封印の上限 半分済み", near((float)call("MaxShare", new object[]{ 300f, 150f, 0.99f }), 0.49));
    want("封印の上限 一杯", near((float)call("MaxShare", new object[]{ 300f, 298f, 0.99f }), 0));
    want("封印の量 99%", near((float)call("Amount", new object[]{ 300f, 0.99f, 0f, 0.99f }), 297));
    want("封印の量 一瞬でも 1（不発なし）", near((float)call("Amount", new object[]{ 300f, 0.0006f, 0f, 0.99f }), 1));
    want("封印の量 残りまで", near((float)call("Amount", new object[]{ 300f, 0.9f, 200f, 0.99f }), 97));
    want("封印の量 残り無し＝出せない", near((float)call("Amount", new object[]{ 300f, 0.5f, 296.5f, 0.99f }), 0));

    // 4. よろけ・60秒で戻る
    want("よろけ 詠唱中", (bool)call("Interrupts", new object[]{ true, true }));
    want("よろけ 詠唱していない", !(bool)call("Interrupts", new object[]{ false, true }));
    want("よろけていない", !(bool)call("Interrupts", new object[]{ true, false }));
    foreach (var m in new (float, float)[]{ (60, 100), (45, 75), (30, 50), (6, 10), (0, 0), (-1, 0) }) want("戻り 残り" + m.Item1 + "秒", near((float)call("Held", new object[]{ 100f, m.Item1, 60f }), m.Item2));

    // 5. 星（かけたHP ≥ 基準×2^星・最大3）と攻撃。デスキート＝本来10・コスト16 → 基準80／トロル＝本来600・コスト6 → 基準600
    Func<float, int, float> baseHp = (hp, c) => (float)call("BaseHp", new object[]{ hp, c });
    want("基準 デスキート", near(baseHp(10, 16), 80)); want("基準 トロル", near(baseHp(600, 6), 600)); want("基準 猪", near(baseHp(10, 1), 10));
    var marks = new (string, float, float, int, double)[]{
      ("デスキート", 80, 5, 0, 0.3), ("デスキート", 80, 40, 0, 0.5), ("デスキート", 80, 79, 0, 0.9875), ("デスキート", 80, 80, 0, 1), ("デスキート", 80, 159, 0, 1), ("デスキート", 80, 160, 1, 1),
      ("デスキート", 80, 319, 1, 1), ("デスキート", 80, 320, 2, 1), ("デスキート", 80, 640, 3, 1), ("デスキート", 80, 5000, 3, 1),
      ("トロル", 600, 100, 0, 0.3), ("トロル", 600, 300, 0, 0.5), ("トロル", 600, 600, 0, 1), ("トロル", 600, 1199, 0, 1), ("トロル", 600, 1200, 1, 1), ("トロル", 600, 2400, 2, 1), ("トロル", 600, 4800, 3, 1) };
    foreach (var m in marks){
      want("星 " + m.Item1 + " かけたHP" + m.Item3, (int)call("Stars", new object[]{ m.Item3, m.Item2 }) == m.Item4);
      want("攻撃 " + m.Item1 + " かけたHP" + m.Item3, near((float)call("Attack", new object[]{ m.Item3, m.Item2, 0.3f }), m.Item5));
    }
    if (Environment.GetEnvironmentVariable("SUMMON_TABLE") == "1")
      foreach (var mob in new (string, float, int)[]{ ("デスキート", 10, 16), ("トロル", 600, 6) })
      foreach (float blood in new[]{ 10f, 60f, 100f })
      foreach (float sec in new[]{ 1f, 5f, 10f, 20f, 33f }){
        float share = (float)call("Step", new object[]{ 0f, sec, 1f, 0.03f, 0.99f }), amt = (float)call("Amount", new object[]{ 300f, share, 0f, 0.99f });
        float hp = amt * 5f * (1 + blood / 100f), b = baseHp(mob.Item2, mob.Item3); int st = (int)call("Stars", new object[]{ hp, b });
        double atk = (float)call("Attack", new object[]{ hp, b, 0.3f }) * (1 + 0.5 * st);
        System.Console.WriteLine("TABLE " + mob.Item1 + "|血" + blood + "|持てる" + call("Capacity", new object[]{ blood, 4, 5f }) + "/要る" + mob.Item3 + "|" + sec + "秒|封印" + (share * 100).ToString("0") + "%=" + amt.ToString("0") + "|HP" + hp.ToString("0") + "|星" + st + "|攻撃x" + atk.ToString("0.00"));
      }

    // 6. 記録の保存と読み: 本物の Load／Save を、空の Player の m_customData で往復させる（今の形・前の形・戻している途中）
    var ms = everheim.GetType("Everheim.MagicSummon");
    try {
      var load = AccessTools.Method(ms, "Load"); var save = AccessTools.Method(ms, "Save"); var count = AccessTools.Method(ms, "CostSum");
      var old = AccessTools.Method(ms, "OldSid");
      var seen = new HashSet<long>();
      foreach (long u in new long[]{ 0, 1, 5, -3, 1234567890123L }) foreach (uint id in new uint[]{ 0, 1, 77, uint.MaxValue }){
        long s = (long)old.Invoke(null, new object[]{ u, id }); want("前の番号は負 " + u + ":" + id, s < 0); want("前の番号は重ならない " + u + ":" + id, seen.Add(s)); }
      foreach (string raw in new[]{ "s123456789012345:148.5:BMR_SummonDeathsquito:-120:88", "s7:1:Skeleton_Friendly", "1234567:99:20:10:-5", "s7:1:Skeleton_Friendly;s8:30:BMR_SummonTroll:1:2;42:6:20" }){
        var p = (Player)FormatterServices.GetUninitializedObject(typeof(Player));
        p.m_customData = new Dictionary<string, string>{ { "everheim_magic_seals", raw } };
        var list = load.Invoke(null, new object[]{ p });
        p.m_customData["everheim_magic_seals"] = "";
        save.Invoke(null, new object[]{ p, list });
        p.m_customData.TryGetValue("everheim_magic_seals", out string back);
        want("記録の往復 " + raw + " → " + back, back == raw);
        want("記録の数 " + raw, ((System.Collections.ICollection)load.Invoke(null, new object[]{ p })).Count == raw.Split(';').Length);
      }
      var q = (Player)FormatterServices.GetUninitializedObject(typeof(Player));
      q.m_customData = new Dictionary<string, string>{ { "everheim_magic_seals", "s7:1:Skeleton_Friendly;s8:30:BMR_SummonDeathsquito:1:2" } };
      want("記録から数えたコスト 1＋16（入り直した後）", (int)count.Invoke(null, new object[]{ load.Invoke(null, new object[]{ q }) }) == 17);
    } catch (Exception e) { want("記録の試験で落ちた " + (e.InnerException ?? e).Message, false); }
    // 7. 画面に出す必要コストの並び（2026-11-30）
    Func<string[], int[], bool, string> text = (n, c, ja) => (string)call("CostText", new object[]{ n, c, ja });
    want("コストの字 1体", text(new[]{ "トロル" }, new[]{ 6 }, true) == "6");
    want("コストの字 同じコスト", text(new[]{ "毒", "炎" }, new[]{ 4, 4 }, true) == "4");
    want("コストの字 違うコスト", text(new[]{ "熊", "ヘラジカ", "狼", "猪" }, new[]{ 6, 8, 3, 1 }, true) == "熊 6・ヘラジカ 8・狼 3・猪 1");
    want("コストの字 英語", text(new[]{ "Bear", "Wolf" }, new[]{ 6, 3 }, false) == "Bear 6 / Wolf 3");
    want("コストの字 重なりは1つ", text(new[]{ "熊", "熊", "狼" }, new[]{ 6, 6, 3 }, true) == "熊 6・狼 3");
    want("コストの字 空", text(new string[0], new int[0], true) == null);

    // 8. 前の形の記録: サーバーの立て直しで ZDOID が変わった召喚を封印の量で合わせ、60秒合わなければ手放す
    Func<float[], bool[], float, int> match = (a, f, s) => (int)call("MatchOld", new object[]{ a, f, s });
    want("合わせる 2つ目", match(new[]{ 20f, 33.33f }, new[]{ true, true }, 33.3333f) == 1);
    want("合わせる 合わせ済みは飛ばす", match(new[]{ 20f, 20f }, new[]{ false, true }, 20f) == 1);
    want("合わせる 今の形には合わせない", match(new[]{ 20f }, new[]{ false }, 20f) == -1);
    want("合わせる 量が違う", match(new[]{ 20f }, new[]{ true }, 20.02f) == -1);
    foreach (bool o in new[]{ true, false }) foreach (bool s in new[]{ true, false }) foreach (float t0 in new[]{ 0f, 59.9f, 60f, 600f })
      want("手放す 前の形=" + o + " 居る=" + s + " " + t0 + "秒", (bool)call("DropOld", new object[]{ o, s, t0 }) == (o && !s && t0 > 59.95f));

    bool good = bad == 0;
    if (good) pass++; else fail++;
    System.Console.WriteLine((good ? "PASS " : "FAIL ") + "SummonRule 召喚のコスト・封印・星: " + cases + " 通り・食い違い " + bad);
  }
}
