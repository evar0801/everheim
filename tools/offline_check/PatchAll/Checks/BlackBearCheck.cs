// 値の試験 BlackBearCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  // BlackBear（2026-11-27）: 黒い森の黒熊（Monstrum が 1.6.0 で外した BlackBear_TW）を戻す。
  // 見本: 湧きは黒い森に1本（同時に1頭・30%・900 秒・5m〜・星2つまで）。落とし物は昔の cfg の割合で、毛皮の代わりにバニラの熊の毛皮。
  //       餌は昔の cfg の10種。湧きの一覧は1回だけ足す。既定は切る（本番へ出す許可が出るまで湧かせない）。
  static void BlackBearCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.BlackBear");
    var tc = everheim.GetType("Everheim.BlackBearConfig");
    const BindingFlags S = BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    var mFill = t?.GetMethod("FillSpawn", S);
    var mDrops = t?.GetMethod("MakeDrops", S);
    var mRes = t?.GetMethod("Resolve", S);
    var mAdd = t?.GetMethod("AddOnce", S);
    var fFoods = t?.GetField("Foods", S);
    var fEnabled = tc?.GetField("Enabled", S);
    if (mFill == null || mDrops == null || mRes == null || mAdd == null || fFoods == null || fEnabled == null){ fail++; System.Console.WriteLine("FAIL BlackBear: FillSpawn / MakeDrops / Resolve / AddOnce / Foods / Enabled が見つからない"); return; }
    int cases = 0, bad = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  BlackBear {what}: got {got} want {want}"); } }
    var inv = System.Globalization.CultureInfo.InvariantCulture;
    // 湧きの中身
    var bear = Fake<UnityEngine.GameObject>("BlackBear_TW");
    var sd = (SpawnSystem.SpawnData)FormatterServices.GetUninitializedObject(typeof(SpawnSystem.SpawnData));
    string V(SpawnSystem.SpawnData s) => string.Format(inv, "{0}/{1}/{2}/{3:0.##}/{4:0}/{5:0.##}/{6:0}/{7}-{8}/{9}{10}/{11}-{12}",
      s.m_enabled ? "on" : "off", s.m_biome, s.m_maxSpawned, s.m_spawnChance, s.m_spawnInterval, s.m_minAltitude, s.m_maxAltitude,
      s.m_minLevel, s.m_maxLevel, s.m_spawnAtDay ? "D" : "", s.m_spawnAtNight ? "N" : "", s.m_groupSizeMin, s.m_groupSizeMax);
    mFill.Invoke(null, new object[]{ sd, bear, true, 30f, 900, 5f });
    Eq("湧き 既定の値（黒い森・同時に1頭・30%・900 秒・5m〜・星2つまで・昼も夜も・1頭ずつ）", V(sd), "on/BlackForest/1/30/900/5/1000/1-3/DN/1-1");
    Eq("湧き 名前と体", sd.m_name + " " + ReferenceEquals(sd.m_prefab, bear), "BlackBear_TW True");
    mFill.Invoke(null, new object[]{ sd, bear, false, 150f, 10, -3f });
    Eq("負の対照 切ると湧かない・確率は 100 で止める・間隔は 30 秒より短くしない", V(sd), "off/BlackForest/1/100/30/-3/1000/1-3/DN/1-1");
    mFill.Invoke(null, new object[]{ sd, bear, true, -5f, 900, 5f });
    Eq("負の対照 確率は 0 より下げない", sd.m_spawnChance, 0f);
    // 落とし物（毛皮 BlackBearPelt_TW は束から消えたので、バニラの熊の毛皮）
    var all = new Dictionary<string, UnityEngine.GameObject>{
      { "BjornHide", Fake<UnityEngine.GameObject>("BjornHide") },
      { "BearSteak_TW", Fake<UnityEngine.GameObject>("BearSteak_TW") },
      { "TrophyBlackBear_TW", Fake<UnityEngine.GameObject>("TrophyBlackBear_TW") } };
    Func<string, UnityEngine.GameObject> findAll = n => { UnityEngine.GameObject g; return all.TryGetValue(n, out g) ? g : null; };
    string D(CharacterDrop.Drop d) => string.Format(inv, "{0}:{1}-{2}:{3:0.##}:{4}", d.m_prefab.name, d.m_amountMin, d.m_amountMax, d.m_chance, d.m_levelMultiplier ? "L" : "-");
    var drops = (List<CharacterDrop.Drop>)mDrops.Invoke(null, new object[]{ findAll });
    Eq("落とし物 3件（熊の毛皮 100%・熊の肉 70% は星で増える／トロフィー 22% は増えない）", string.Join(" ", drops.Select(D)),
      "BjornHide:1-1:1:L BearSteak_TW:1-1:0.7:L TrophyBlackBear_TW:1-1:0.22:-");
    Func<string, UnityEngine.GameObject> findNoHide = n => n == "BjornHide" ? null : findAll(n);
    Eq("負の対照 引けない品は飛ばす（毛皮が無ければ 2件）", ((List<CharacterDrop.Drop>)mDrops.Invoke(null, new object[]{ findNoHide })).Count, 2);
    // 餌の引き方
    var res = mRes.MakeGenericMethod(typeof(string));
    Func<string, string> known = n => n == "Nope" ? null : n.ToUpperInvariant();
    Eq("餌 空の欄・二度目の名前・引けない名前を飛ばす", string.Join(",", (List<string>)res.Invoke(null, new object[]{ " RawMeat, ,Honey,RawMeat,Nope", known })), "RAWMEAT,HONEY");
    Eq("餌 昔の cfg の10種", ((List<string>)res.Invoke(null, new object[]{ (string)fFoods.GetValue(null), (Func<string, string>)(n => n) })).Count, 10);
    Eq("負の対照 空の文字は 0 件", ((List<string>)res.Invoke(null, new object[]{ "", known })).Count, 0);
    // 湧きの一覧へ1回だけ足す
    var add = mAdd.MakeGenericMethod(typeof(object));
    var lists = new List<object>{ new object() };
    var ours = new object();
    Eq("一覧 1回目は足す", add.Invoke(null, new object[]{ lists, ours }), true);
    Eq("負の対照 2回目は足さない", add.Invoke(null, new object[]{ lists, ours }), false);
    Eq("一覧の長さは 2", lists.Count, 2);
    Eq("負の対照 一覧が null なら足さない", add.Invoke(null, new object[]{ null, ours }), false);
    // 順番: トロフィーは Monstrum のレシピ（ObjectDB.Awake の前処理で材料を名前で引く）より前に一覧へ足す。後からだと熊の鞍から黙って抜ける
    var tAwake = everheim.GetType("Everheim.BlackBear_ObjectDB_Awake");
    int PriOf(string m){ var mi = tAwake?.GetMethod(m, S); var at = mi?.GetCustomAttributes(typeof(HarmonyPriority), false).FirstOrDefault() as HarmonyPriority; return at == null ? -1 : at.info.priority; }
    Eq("順番 トロフィーを先に足す（Awake の前処理・優先度 First）", PriOf("Prefix"), Priority.First);
    Eq("順番 名前表と落とし物は後（Awake の後処理・優先度 Last）", PriOf("Postfix"), Priority.Last);
    // 既定は入れる（2026-11-27 作者「全て一緒に出しつつ」で本番へ出す許可が出た）
    var en = fEnabled.GetValue(null) as BepInEx.Configuration.ConfigEntry<bool>;
    Eq("既定は入れる（本番へ出す許可が出た）", en == null ? (object)"未登録" : en.DefaultValue, true);
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"BlackBear 黒熊を戻す（湧き・落とし物・餌・一覧・既定は入れる／負の対照つき）: {cases} 通り・食い違い {bad}");
  }
}
