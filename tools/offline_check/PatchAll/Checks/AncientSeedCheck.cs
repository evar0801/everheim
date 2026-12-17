// 値の試験 AncientSeedCheck（古代の種子の確定ドロップと火のシャーマンの湧き・2026-12-05。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.Linq; using System.Reflection;
using System.Runtime.Serialization; using HarmonyLib;
static partial class ValueCheck {
  // 仕様（作者「古代の種子は毒のシャーマンと火のドワーフシャーマンは確定で1つドロップさせたい。星付き倍率も適用で。火のドワーフシャーマンの遭遇率を…今の1/5」）:
  //  毒のシャーマン Greydwarf_Shaman・火のシャーマン GreydwarfMage_TW は古代の種子を必ず 1 × 星の倍率（41_Loot 既定 星1つごと +100%）＝ 星0/1/2 で 1/2/3。
  //  元の落とし物の古代の種子（Wizardry の 20%）は抜いて置き換える（二重にしない）。ほかの敵・ほかの品は変えない。
  //  火のシャーマンの湧く確率は一覧を回す間だけ ×0.2（昼 16→3.2・夜 22→4.4）、回し終えたら元へ。
  static void AncientSeedCheck(Assembly everheim){
    const BindingFlags S = BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public;
    var tG = everheim.GetType("Everheim.GuaranteedDrops");
    var tE = tG?.GetNestedType("Entry", S);
    var tLC = everheim.GetType("Everheim.LootControl");
    var tP = everheim.GetType("Everheim.CharacterDrop_GenerateDropList_Guaranteed");
    var tLin = everheim.GetType("Everheim.CharacterDrop_GenerateDropList_Linear");
    var tSp = everheim.GetType("Everheim.FireShamanSpawn");
    var tSpP = everheim.GetType("Everheim.FireShamanSpawn_UpdateSpawnList");
    var tSaved = tSp?.GetNestedType("Saved", S);
    var mParse = tG?.GetMethod("Parse", S); var mFor = tG?.GetMethod("For", S); var mAmount = tG?.GetMethod("Amount", S);
    var mReplace = tG?.GetMethod("Replace", S)?.MakeGenericMethod(typeof(string));
    var mFactor = tLC?.GetMethod("Factor", S);
    var mScale = tSp?.GetMethod("Scale", S); var mRestore = tSp?.GetMethod("Restore", S);
    var mSpPre = tSpP?.GetMethod("Prefix", S); var mSpFin = tSpP?.GetMethod("Finalizer", S);
    if (new object[]{ tE, mParse, mFor, mAmount, mReplace, mFactor, tP, tLin, tSaved, mScale, mRestore, mSpPre, mSpFin }.Any(x => x == null)){
      fail++; System.Console.WriteLine("FAIL AncientSeed: GuaranteedDrops / LootControl.Factor / 差し込み / FireShamanSpawn のどれかが見つからない"); return; }
    int cases = 0, bad = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  AncientSeed {what}: got {got} want {want}"); } }
    string Ents(object list){ if (list == null) return "null"; var o = new List<string>(); foreach (var e in (System.Collections.IList)list) o.Add(tE.GetField("Item").GetValue(e) + "x" + tE.GetField("Amount").GetValue(e)); return string.Join(",", o); }

    // ── 既定の表（cfg の既定値・本番の cfg にはまだキーが無いので既定が効く）
    Eq("既定 毒のシャーマン", Ents(mFor.Invoke(null, new object[]{ "Greydwarf_Shaman" })), "AncientSeedx1");
    Eq("既定 火のシャーマン（Clone 付きの名前でも）", Ents(mFor.Invoke(null, new object[]{ "GreydwarfMage_TW(Clone)" })), "AncientSeedx1");
    foreach (var other in new[]{ "Greydwarf", "Greydwarf_Elite", "GoblinShaman", "Troll", "Greydwarf_Shaman_TW", "" })
      Eq($"負の対照 ほかの敵 {other} には足さない", Ents(mFor.Invoke(null, new object[]{ other })), "null");
    Eq("書式 空白・壊れた欄を飛ばす", Ents(((System.Collections.IDictionary)mParse.Invoke(null, new object[]{ " A: X 2 , Y , Z 0 , W -1 | :Q 1 | B X 1" }))["A"]), "Xx2");

    // ── 個数: 本物の LootControl.Factor（41_Loot の既定 星1つごと +100%・敵の倍率 1）を通す。level は星+1。
    foreach (int stars in new[]{ 0, 1, 2, 3 }) foreach (float roll in new[]{ 0f, 0.5f, 0.9999f }){
      float f = (float)mFactor.Invoke(null, new object[]{ false, stars + 1 });
      Eq($"星{stars} roll {roll} の個数", (int)mAmount.Invoke(null, new object[]{ 1, f, roll }), stars + 1);
    }
    Eq("負の対照 倍率が端数なら確率で切り上げ（1.5 で roll 0 → 1）", (int)mAmount.Invoke(null, new object[]{ 1, 1.5f, 0f }), 1);
    Eq("負の対照 倍率が端数なら確率で切り上げ（1.5 で roll 0.6 → 2）", (int)mAmount.Invoke(null, new object[]{ 1, 1.5f, 0.6f }), 2);
    Eq("倍率 0 以下でも1つは落とす（確定）", (int)mAmount.Invoke(null, new object[]{ 1, 0f, 0f }), 1);

    // ── 置き換え: 元の古代の種子は全部抜いて1件にする。ほかの品は残す。
    var drops = new List<KeyValuePair<string,int>>{ new KeyValuePair<string,int>("ShardElder_TW", 2), new KeyValuePair<string,int>("AncientSeed", 2), new KeyValuePair<string,int>("SurtlingCore", 1), new KeyValuePair<string,int>("AncientSeed(Clone)", 1) };
    int removed = (int)mReplace.Invoke(null, new object[]{ drops, (Func<string,string>)(s => s), "AncientSeed", "AncientSeed", 3 });
    Eq("元の古代の種子を抜いた件数", removed, 2);
    Eq("置き換えた後の一覧（二重にしない・ほかは残る）", string.Join(",", drops.Select(d => d.Key + "x" + d.Value)), "ShardElder_TWx2,SurtlingCorex1,AncientSeedx3");
    var plain = new List<KeyValuePair<string,int>>{ new KeyValuePair<string,int>("Resin", 2), new KeyValuePair<string,int>("GreydwarfEye", 1) };
    mReplace.Invoke(null, new object[]{ plain, (Func<string,string>)(s => s), "AncientSeed", "AncientSeed", 1 });
    Eq("元に無い（バニラの毒のシャーマン）なら1件足す", string.Join(",", plain.Select(d => d.Key + "x" + d.Value)), "Resinx2,GreydwarfEyex1,AncientSeedx1");

    // ── 差し込みの順: 星は LootControl が星1に見せる前に控え（前置き First）、足すのは倍率の後（後置き Last）
    int Pri(MethodInfo m){ var a = m?.GetCustomAttributes(typeof(HarmonyPriority), false).FirstOrDefault() as HarmonyPriority; return a == null ? Priority.Normal : a.info.priority; }
    Eq("星を控える前置きは LootControl の前置きより先", Pri(tP.GetMethod("Prefix", S)) > Pri(tLin.GetMethod("Prefix", S)), true);
    Eq("足す後置きは LootControl の後置き（倍率）より後", Pri(tP.GetMethod("Postfix", S)) < Pri(tLin.GetMethod("Postfix", S)), true);

    // ── 火のシャーマンの湧き
    SpawnSystem.SpawnData Sd(string prefab, float chance){
      var sd = (SpawnSystem.SpawnData)FormatterServices.GetUninitializedObject(typeof(SpawnSystem.SpawnData));
      sd.m_prefab = Fake<UnityEngine.GameObject>(prefab); sd.m_spawnChance = chance; return sd; }
    string C(SpawnSystem.SpawnData sd) => sd.m_spawnChance.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
    var day = Sd("GreydwarfMage_TW", 16f); var night = Sd("GreydwarfMage_TW", 22f); var grey = Sd("Greydwarf", 50f); var sham = Sd("Greydwarf_Shaman", 20f);
    var sl = new List<SpawnSystem.SpawnData>{ day, grey, night, sham, day, null };
    var saved = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(tSaved));
    Eq("掛けた本数（同じ湧きは1回・null は飛ばす）", (int)mScale.Invoke(null, new object[]{ sl, "GreydwarfMage_TW", 0.2f, saved }), 2);
    Eq("昼 16% → 3.2%・夜 22% → 4.4%", C(day) + "/" + C(night), "3.2/4.4");
    Eq("負の対照 灰色ドワーフと毒のシャーマンは触らない", C(grey) + "/" + C(sham), "50/20");
    mRestore.Invoke(null, new object[]{ saved });
    Eq("回し終えたら元へ", C(day) + "/" + C(night), "16/22");
    for (int k = 0; k < 3; k++){ mScale.Invoke(null, new object[]{ sl, "GreydwarfMage_TW", 0.2f, saved }); mRestore.Invoke(null, new object[]{ saved }); }
    Eq("負の対照 3回回しても積み上がらない", C(day) + "/" + C(night), "16/22");
    Eq("倍率 1 なら触らない", (int)mScale.Invoke(null, new object[]{ sl, "GreydwarfMage_TW", 1f, saved }), 0);
    // 本物の差し込み（既定の cfg 0.2）: 襲撃の一覧は触らない・ふだんの一覧は下げて Finalizer で戻す
    var one = new List<SpawnSystem.SpawnData>{ day, grey };
    mSpPre.Invoke(null, new object[]{ one, true });
    Eq("負の対照 襲撃の一覧は触らない", C(day), "16");
    mSpFin.Invoke(null, new object[]{ null });
    mSpPre.Invoke(null, new object[]{ one, false });
    Eq("差し込み 既定の cfg で 16% → 3.2%", C(day), "3.2");
    Eq("差し込み 負の対照 灰色ドワーフは触らない", C(grey), "50");
    mSpFin.Invoke(null, new object[]{ null });
    Eq("差し込み 回し終えたら戻す", C(day), "16");

    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"AncientSeed 古代の種子の確定ドロップと火のシャーマンの湧き（負の対照つき）: {cases} 通り・食い違い {bad}");
  }
}
