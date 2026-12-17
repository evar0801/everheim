// 値の試験 SpawnBoostCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  // 灰色熊の湧き（SpawnBoost・2026-11-27）: Names の生き物だけ、確率を倍（100% で止める）・抽選の間隔を短い方・最低の高さを低い方にし、
  // 一覧を回し終えたら元へ戻す。見本: 灰色熊 15%/19%・900 秒・水面から 75m → 30%/38%・300 秒・50m。子熊・狼・襲撃の一覧は触らない。
  static void SpawnBoostCheck(Assembly everheim){
    var t = everheim.GetType("Everheim.SpawnBoost");
    var tp = everheim.GetType("Everheim.SpawnBoost_UpdateSpawnList");
    const BindingFlags S = BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    var mList = t?.GetMethod("BoostList", S);
    var mRestore = t?.GetMethod("Restore", S);
    var mParse = t?.GetMethod("ParseNames", S);
    var tSaved = t?.GetNestedType("Saved", S);
    var mPre = tp?.GetMethod("Prefix", S);
    var mFin = tp?.GetMethod("Finalizer", S);
    if (mList == null || mRestore == null || mParse == null || tSaved == null || mPre == null || mFin == null){ fail++; System.Console.WriteLine("FAIL SpawnBoost: BoostList / Restore / ParseNames / Saved / Prefix / Finalizer が見つからない"); return; }
    int cases = 0, bad = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  SpawnBoost {what}: got {got} want {want}"); } }
    var names = (HashSet<string>)mParse.Invoke(null, new object[]{ " GrizzlyBear_TW , ,Foo" });
    Eq("名前 空白と空の欄を飛ばす", names.Count, 2);
    Eq("名前 灰色熊が入る", names.Contains("GrizzlyBear_TW"), true);
    Eq("負の対照 子熊は名前が違うので入らない", names.Contains("GrizzlyBearCub_TW"), false);
    SpawnSystem.SpawnData Sd(string prefab, float chance, float interval, float minAlt){
      var sd = (SpawnSystem.SpawnData)FormatterServices.GetUninitializedObject(typeof(SpawnSystem.SpawnData));
      sd.m_prefab = Fake<UnityEngine.GameObject>(prefab); sd.m_spawnChance = chance; sd.m_spawnInterval = interval; sd.m_minAltitude = minAlt;
      return sd;
    }
    string V(SpawnSystem.SpawnData sd) => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0.##}/{1:0.##}/{2:0.##}", sd.m_spawnChance, sd.m_spawnInterval, sd.m_minAltitude);
    var bear1 = Sd("GrizzlyBear_TW", 15f, 900f, 75f);
    var bear2 = Sd("GrizzlyBear_TW", 19f, 900f, 75f);
    var hi = Sd("GrizzlyBear_TW", 70f, 120f, 10f);
    var cub = Sd("GrizzlyBearCub_TW", 15f, 900f, 5f);
    var wolf = Sd("Wolf", 60f, 120f, 0f);
    var list = new List<SpawnSystem.SpawnData>{ bear1, wolf, cub, bear2, hi, bear1, null };
    var saved = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(tSaved));
    int n = (int)mList.Invoke(null, new object[]{ list, names, 2f, 300, 50f, saved });
    Eq("上げた本数（同じ湧きは1回だけ・null は飛ばす）", n, 3);
    Eq("灰色熊 星なし 15%・900 秒・75m → 30%・300 秒・50m", V(bear1), "30/300/50");
    Eq("灰色熊 星あり 19% → 38%", V(bear2), "38/300/50");
    Eq("負の対照 元から高い確率は 100 で止め、短い間隔・低い高さは元のまま", V(hi), "100/120/10");
    Eq("負の対照 子熊は触らない", V(cub), "15/900/5");
    Eq("負の対照 狼は触らない", V(wolf), "60/120/0");
    mRestore.Invoke(null, new object[]{ saved });
    Eq("戻す 星なし", V(bear1), "15/900/75"); Eq("戻す 星あり", V(bear2), "19/900/75"); Eq("戻す 元から高い", V(hi), "70/120/10");
    Eq("戻した後は積んだものが空", saved.Count, 0);
    int n2 = (int)mList.Invoke(null, new object[]{ list, names, 0.5f, 300, 50f, saved });
    Eq("倍率 0.5 でも上げる本数は同じ", n2, 3);
    Eq("負の対照 倍率が 1 より小さくても確率は下げない", V(bear1), "15/300/50");
    mRestore.Invoke(null, new object[]{ saved });
    // 同じ抽選で1頭湧いたら、残りの同じ名前の湧きを止める（戻すと元の確率）
    var mMute = t.GetMethod("MuteSameName", S);
    if (mMute != null){
      mList.Invoke(null, new object[]{ list, names, 2f, 300, 50f, saved });
      Eq("1頭湧いたら 同じ名前の湧きを止めた本数", (int)mMute.Invoke(null, new object[]{ saved, "GrizzlyBear_TW" }), 3);
      Eq("1頭湧いたら 2本目の確率は 0", V(bear2), "0/300/50");
      Eq("負の対照 狼の名前では熊を止めない", (int)mMute.Invoke(null, new object[]{ saved, "Wolf" }), 0);
      Eq("負の対照 止めても子熊と狼は触らない", V(cub) + " " + V(wolf), "15/900/5 60/120/0");
      mRestore.Invoke(null, new object[]{ saved });
      Eq("止めた後も戻すと元の確率", V(bear1) + " " + V(bear2), "15/900/75 19/900/75");
      Eq("負の対照 積んだものが空なら止めない", (int)mMute.Invoke(null, new object[]{ saved, "GrizzlyBear_TW" }), 0);
    } else { bad++; System.Console.WriteLine("  SpawnBoost MuteSameName が無い"); }
    // 入れ子の順: EarlySafety も同じ関数で「上げて戻す」ので、上げるのは最後・戻すのは最初に固定する
    int Pri(MethodInfo m){ var a = m.GetCustomAttributes(typeof(HarmonyPriority), false).FirstOrDefault() as HarmonyPriority; return a == null ? -1 : a.info.priority; }
    Eq("入れ子の順 上げるのは最後（Prefix の優先度 Last）", Pri(mPre), Priority.Last);
    Eq("入れ子の順 戻すのは最初（Finalizer の優先度 First）", Pri(mFin), Priority.First);
    // 本物の差し込み（Prefix / Finalizer）を既定の cfg で通す: 襲撃の一覧は触らない・ふだんの一覧は上げて、Finalizer で戻す
    var one = new List<SpawnSystem.SpawnData>{ bear1, cub };
    mPre.Invoke(null, new object[]{ one, true });
    Eq("負の対照 襲撃の一覧（e_）は触らない", V(bear1), "15/900/75");
    mFin.Invoke(null, new object[]{ null });
    mPre.Invoke(null, new object[]{ one, false });
    Eq("差し込み 既定の cfg で 15%・900 秒・75m → 30%・300 秒・50m", V(bear1), "30/300/50");
    Eq("差し込み 負の対照 子熊は触らない", V(cub), "15/900/5");
    mFin.Invoke(null, new object[]{ null });
    Eq("差し込み 回し終えたら戻す", V(bear1), "15/900/75");
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"SpawnBoost 灰色熊の湧きを上げる・戻す（負の対照つき）: {cases} 通り・食い違い {bad}");
  }
}
