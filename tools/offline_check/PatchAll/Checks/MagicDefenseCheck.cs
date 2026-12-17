// 値の試験 MagicDefenseCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// 防御を物理と魔法防御に分ける（MagicDefense・366_MagicDefense・2026-11-27）。
  /// 2026-12-06 から割合型（K ÷ (K＋防御)）。K=0 のときの見本はゲーム本体の HitData.DamageTypes.ApplyArmor(float, float)（静的・本物）を山ごとに当てたもの。
  /// 本物の HitData.ApplyArmor を差し込みごと通して突き合わせる。
  static void MagicDefenseCheck(Assembly everheim){
    var md = everheim.GetType("Everheim.MagicDefense");
    var arm = md == null ? null : AccessTools.Method(md, "TestArm");
    var isName = md == null ? null : AccessTools.Method(md, "IsMagicName");
    var ofP = md == null ? null : AccessTools.Method(md, "Of", new[]{ typeof(Player) });
    if (arm == null || isName == null || ofP == null){ fail++; System.Console.WriteLine("FAIL MagicDefense: TestArm / IsMagicName / Of が見つからない"); return; }
    float Van(float dmg, float ac) => ac <= 0f || dmg <= 0f ? dmg : HitData.DamageTypes.ApplyArmor(dmg, ac);
    // 2026-12-06 割合型の式（docs/design/defense_ratio_formula.md）: 受ける割合 ＝ K ÷ (K ＋ 防御)。氷・雷は魔法防御を全部、炎・毒・霊は魔法防御 × DotShare。
    // 見本は2つ: ①手で決めた数（K=50 で防御50→0.5・100→1/3・150→0.25、炎・毒・霊は魔法防御100で 50/(50+50)=0.5）②下の式。K=0 で前の式（Van を山ごと）に戻るかも見る。
    var cfgT = everheim.GetType("Everheim.MagicDefenseConfig");
    var kE = cfgT?.GetField("K")?.GetValue(null) as ConfigEntry<float>;
    var dotE = cfgT?.GetField("DotShare")?.GetValue(null) as ConfigEntry<float>;
    if (kE == null || dotE == null){ fail++; System.Console.WriteLine("FAIL MagicDefense K / DotShare が bind されていない"); return; }
    float keepK = kE.Value, keepDot = dotE.Value;
    kE.Value = 50f; dotE.Value = 0.5f;
    var hits = new List<(string n, HitData.DamageTypes d)>{
      ("物理だけ", new HitData.DamageTypes{ m_slash = 60 }),
      ("大技の物理", new HitData.DamageTypes{ m_blunt = 400 }),
      ("叩き刺し", new HitData.DamageTypes{ m_blunt = 40, m_pierce = 25 }),
      ("属性だけ", new HitData.DamageTypes{ m_fire = 50 }),
      ("属性5つ", new HitData.DamageTypes{ m_fire = 10, m_frost = 20, m_lightning = 30, m_poison = 15, m_spirit = 5 }),
      ("混ざった", new HitData.DamageTypes{ m_slash = 50, m_fire = 50, m_chop = 30, m_pickaxe = 20, m_damage = 7 }),
      ("混ざった2", new HitData.DamageTypes{ m_blunt = 120, m_frost = 35, m_spirit = 12, m_nonPlayer = 8 }),
    };
    int cases = 0, bad = 0;
    bool Eq(float a, float b) => Math.Abs(a - b) < 0.001f;
    float R(float def, float k) => def <= 0f ? 1f : k / (k + def);
    float[] acs = { 0f, 10f, 45f, 200f };
    foreach (float k in new[]{ 50f, 0f }) foreach (var (n, d0) in hits) foreach (float ac in acs) foreach (float mdef in acs){
      cases++;
      kE.Value = k;
      var hit = new HitData(); hit.m_damage = d0;
      arm.Invoke(null, new object[]{ 1, mdef });
      hit.ApplyArmor(ac);                                  // 本物の道（差し込みの前置きが分ける）
      var g = hit.m_damage;
      float pt = d0.m_blunt + d0.m_slash + d0.m_pierce + d0.m_nonPlayer, mt = d0.m_fire + d0.m_frost + d0.m_lightning + d0.m_poison + d0.m_spirit;
      float pr, mr, dr;
      if (k > 0f){ pr = R(ac, k); mr = R(mdef, k); dr = R(mdef * 0.5f, k); }
      else { pr = pt > 0f ? Van(pt, ac) / pt : 1f; mr = dr = mt > 0f ? Van(mt, mdef) / mt : 1f; }
      string why = null;
      if (!Eq(g.m_blunt, d0.m_blunt * pr) || !Eq(g.m_slash, d0.m_slash * pr) || !Eq(g.m_pierce, d0.m_pierce * pr) || !Eq(g.m_nonPlayer, d0.m_nonPlayer * pr)) why = "物理が防御だけで減っていない";
      else if (!Eq(g.m_frost, d0.m_frost * mr) || !Eq(g.m_lightning, d0.m_lightning * mr)) why = "氷・雷が魔法防御だけで減っていない";
      else if (!Eq(g.m_fire, d0.m_fire * dr) || !Eq(g.m_poison, d0.m_poison * dr) || !Eq(g.m_spirit, d0.m_spirit * dr)) why = "炎・毒・霊が魔法防御の半分で減っていない";
      else if (!Eq(g.m_chop, d0.m_chop) || !Eq(g.m_pickaxe, d0.m_pickaxe) || !Eq(g.m_damage, d0.m_damage)) why = "防御の外の種類に手を出した";
      else if (mdef == 0f && !Eq(g.m_fire + g.m_frost + g.m_lightning + g.m_poison + g.m_spirit, mt)) why = "魔法防御 0 で属性が減った";
      if (why != null){ bad++; if (bad <= 10) System.Console.WriteLine($"FAIL MagicDefense K={k} {n} 防御={ac} 魔法防御={mdef}: {why}"); }
    }
    kE.Value = 50f;
    // 手で決めた数（式の写し違いでも落ちる見本）: 大技 400 の叩きは 防御50→200・100→133.33・150→100。炎 100 は魔法防御100で 50、氷 100 は 33.33
    foreach (var (ac, want) in new[]{ (50f, 200f), (100f, 400f / 3f), (150f, 100f), (0f, 400f) }){
      cases++; var hit = new HitData(); hit.m_damage = new HitData.DamageTypes{ m_blunt = 400 };
      arm.Invoke(null, new object[]{ 1, 0f }); hit.ApplyArmor(ac);
      if (!Eq(hit.m_damage.m_blunt, want)){ bad++; System.Console.WriteLine($"FAIL MagicDefense 大技 400 防御={ac}: got {hit.m_damage.m_blunt} want {want}"); }
    }
    { cases++; var hit = new HitData(); hit.m_damage = new HitData.DamageTypes{ m_fire = 100, m_frost = 100 };
      arm.Invoke(null, new object[]{ 1, 100f }); hit.ApplyArmor(0f);
      if (!Eq(hit.m_damage.m_fire, 50f) || !Eq(hit.m_damage.m_frost, 100f / 3f)){ bad++; System.Console.WriteLine($"FAIL MagicDefense 魔法防御100: 炎 {hit.m_damage.m_fire} want 50・氷 {hit.m_damage.m_frost} want 33.33"); } }
    // DotShare 1 なら炎も氷と同じだけ減る
    { cases++; dotE.Value = 1f; var hit = new HitData(); hit.m_damage = new HitData.DamageTypes{ m_poison = 90 };
      arm.Invoke(null, new object[]{ 1, 100f }); hit.ApplyArmor(0f); dotE.Value = 0.5f;
      if (!Eq(hit.m_damage.m_poison, 30f)){ bad++; System.Console.WriteLine($"FAIL MagicDefense DotShare 1 の毒: got {hit.m_damage.m_poison} want 30"); } }
    // プレイヤー以外（文脈 2）はバニラのまま（全部を1つの山で減らす）
    { var hit = new HitData(); hit.m_damage = new HitData.DamageTypes{ m_slash = 50, m_fire = 50 };
      arm.Invoke(null, new object[]{ 2, 99f }); hit.ApplyArmor(30f); cases++;
      float r = Van(100f, 30f) / 100f;
      if (Math.Abs(hit.m_damage.m_slash - 50f * r) > 0.001f || Math.Abs(hit.m_damage.m_fire - 50f * r) > 0.001f){ bad++; System.Console.WriteLine("FAIL MagicDefense プレイヤー以外がバニラでない"); } }
    arm.Invoke(null, new object[]{ 0, 0f });
    kE.Value = keepK; dotE.Value = keepDot;
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"MagicDefense 本物の ApplyArmor と割合型の式（K=50・炎毒霊は魔法防御の半分・K=0 で前の式）: {cases} 通り・食い違い {bad}");

    GuardLayerCheck(everheim, cfgT, kE, dotE, arm);

    // 魔法の服の見分け: 図の群の名前・頭の一致・追加の名前。ふつうの鎧は 0
    int nb = 0;
    void Name(string prefab, string extra, bool want){ bool got = (bool)isName.Invoke(null, new object[]{ prefab, "BMR_,RDM_,EH_Healer_", extra }); if (got != want){ nb++; System.Console.WriteLine($"FAIL MagicDefense 見分け {prefab}: got {got} want {want}"); } }
    // 図に載らない魔法の品（肩・額冠・極北の外套・ドルイド）は入り、魔術台で作るだけの外套・格闘の一式・レイスの軽装は入らない（2026-11-27）
    Name("CapeSpellslinger_Swamp_TW", "", true); Name("HelmetCircletIron_Elemental_TW", "", true); Name("HelmetCircletBM_TW", "", true); Name("CapeDeepNorthMage", "", true); Name("druidchest", "", true);
    Name("CapeFeather", "", false); Name("CapeAsksvin", "", false); Name("shawfirechest", "", false); Name("ss_lightwraith", "", false);
    Name("HelmetMage", "", true); Name("ArmorMageChest_Ashlands", "", true); Name("ArmorDeepNorthMagelegs", "", true);
    Name("ArmorSpellSlingerChest_Mistlands_TW", "", true); Name("frostmagechest", "", true); Name("ss_wraithhelm", "", true);
    Name("BMR_CrimsonCape", "", true); Name("RDM_bforest_healer_chest", "", true); Name("EH_Healer_Chest_SW", "", true);
    Name("ArmorBronzeChest", "", false); Name("HelmetPadded", "", false); Name("ArmorWarriorChest", "", false); Name("", "", false);
    Name("MyRobe", "Foo, MyRobe", true); Name("MyRobe2", "Foo, MyRobe", false);
    // 着ている物の合計（品質込みの防御。ふつうの鎧は数えない）
    var p = Fake<Player>("mdf_player");
    ItemDrop.ItemData Item(string prefab, ItemDrop.ItemData.ItemType t, float a, float per, int q){
      var it = new ItemDrop.ItemData{ m_quality = q, m_dropPrefab = Fake<UnityEngine.GameObject>(prefab) };
      it.m_shared = new ItemDrop.ItemData.SharedData{ m_itemType = t, m_armor = a, m_armorPerLevel = per, m_name = prefab }; return it; }
    AccessTools.Field(typeof(Humanoid), "m_chestItem").SetValue(p, Item("ArmorMageChest", ItemDrop.ItemData.ItemType.Chest, 20f, 2f, 3));    // 24
    AccessTools.Field(typeof(Humanoid), "m_legItem").SetValue(p, Item("ArmorBronzeLegs", ItemDrop.ItemData.ItemType.Legs, 8f, 2f, 4));      // 0（ふつうの鎧）
    AccessTools.Field(typeof(Humanoid), "m_helmetItem").SetValue(p, Item("HelmetMage", ItemDrop.ItemData.ItemType.Helmet, 20f, 2f, 1));   // 20
    AccessTools.Field(typeof(Humanoid), "m_shoulderItem").SetValue(p, Item("RDM_swamp_cape", ItemDrop.ItemData.ItemType.Shoulder, 4f, 1f, 2)); // 5
    // ふつうの鎧の防御の何割を魔法防御にも数えるか（ArmorShare・2026-11-27 友人の「タンクが魔法で全裸」）: 0.5 なら青銅の脚 品質4＝14 の半分 7 を足して 56、0 に戻すと 49
    // 本番の cfg は 0.25（V-759 作者決裁）なので、魔法の服だけの合計を見る間は 0 に固定する
    var shareE = everheim.GetType("Everheim.MagicDefenseConfig")?.GetField("ArmorShare")?.GetValue(null) as ConfigEntry<float>;
    float keep0 = shareE != null ? shareE.Value : 0f;
    if (shareE != null) shareE.Value = 0f;
    // 魔法の服の兜・胴・脚の上乗せ（MagicBonus・既定 6・2026-11-27 作者）も、素の合計を見る間は 0 に固定する
    var bonusE = everheim.GetType("Everheim.MagicDefenseConfig")?.GetField("MagicBonus")?.GetValue(null) as ConfigEntry<float>;
    float keepB = bonusE != null ? bonusE.Value : 0f;
    if (bonusE != null) bonusE.Value = 0f;
    float got = (float)ofP.Invoke(null, new object[]{ p });
    if (bonusE == null){ nb++; System.Console.WriteLine("FAIL MagicDefense MagicBonus が bind されていない"); }
    else {
      // 6 なら 胴24＋6・兜20＋6（魔法の服）＝ +12、肩（マント）と普通の鎧には足さない → 49＋12＝61
      bonusE.Value = 6f; float gb = (float)ofP.Invoke(null, new object[]{ p }); bonusE.Value = 0f;
      if (Math.Abs(gb - 61f) > 0.001f){ nb++; System.Console.WriteLine($"FAIL MagicDefense MagicBonus 6 の合計: got {gb} want 61"); }
    }
    if (shareE != null) shareE.Value = keep0;
    if (Math.Abs(got - 49f) > 0.001f){ nb++; System.Console.WriteLine($"FAIL MagicDefense 着ている魔法の服の合計: got {got} want 49"); }
    if (shareE == null){ nb++; System.Console.WriteLine("FAIL MagicDefense ArmorShare が bind されていない"); }
    else {
      float keep = shareE.Value;
      shareE.Value = 0.5f; float g5 = (float)ofP.Invoke(null, new object[]{ p });
      shareE.Value = 0f;   float g0 = (float)ofP.Invoke(null, new object[]{ p });
      shareE.Value = keep;
      if (bonusE != null) bonusE.Value = keepB;
      if (Math.Abs(g5 - 56f) > 0.001f){ nb++; System.Console.WriteLine($"FAIL MagicDefense ArmorShare 0.5 の合計: got {g5} want 56"); }
      if (Math.Abs(g0 - 49f) > 0.001f){ nb++; System.Console.WriteLine($"FAIL MagicDefense ArmorShare 0 の合計: got {g0} want 49"); }
    }
    if (nb == 0) pass++; else fail++;
    System.Console.WriteLine((nb == 0 ? "PASS " : "FAIL ") + "MagicDefense 魔法の服の見分けと着ている物の合計" + (nb == 0 ? "" : $": 食い違い {nb}"));
    // 表示: 防御の字は何度足しても1つ・説明の窓は防御の行のすぐ下
    var ui = everheim.GetType("Everheim.MagicDefenseUi");
    var at = ui == null ? null : AccessTools.Method(ui, "ArmorText"); var tl = ui == null ? null : AccessTools.Method(ui, "InsertTooltipLine");
    int nu = 0;
    if (at == null || tl == null) nu++;
    else {
      string s1 = (string)at.Invoke(null, new object[]{ "26", 12f, "B48FFF" }), s2 = (string)at.Invoke(null, new object[]{ s1, 12f, "B48FFF" });
      if (s1 != "26/<color=#B48FFF>12</color>" || s2 != s1){ nu++; System.Console.WriteLine($"FAIL MagicDefense 防御の字: {s1} / {s2}"); }
      string tip = "名前\n$item_armor: <color=orange>24</color>\n$item_durability: 100";
      string t1 = (string)tl.Invoke(null, new object[]{ tip, 24f, "B48FFF" });
      int ia = t1.IndexOf("$item_armor"), im = t1.IndexOf(": <color=#B48FFF>24</color>"), idu = t1.IndexOf("$item_durability");
      if (!(ia >= 0 && im > ia && idu > im) || (string)tl.Invoke(null, new object[]{ t1, 24f, "B48FFF" }) != t1){ nu++; System.Console.WriteLine("FAIL MagicDefense 説明の窓の行: " + t1.Replace("\n", "\\n")); }
    }
    if (nu == 0) pass++; else fail++;
    System.Console.WriteLine((nu == 0 ? "PASS " : "FAIL ") + "MagicDefense 防御の字と説明の窓の行");
    // ステータスの窓の「受けるダメージ」: 段ごとの割合を、本物の HitData.ApplyResistance に 100 を通した結果と突き合わせる
    var ss = everheim.GetType("Everheim.StatusScreen");
    var rp = ss == null ? null : AccessTools.Method(ss, "ReceivedPct");
    int nr = 0, nc = 0;
    if (rp == null) nr++;
    else foreach (HitData.DamageModifier m in Enum.GetValues(typeof(HitData.DamageModifier))){
      nc++;
      var hit = new HitData(); hit.m_damage.m_fire = 100f;
      var mods = new HitData.DamageModifiers{ m_fire = m };
      hit.ApplyResistance(mods, out _);
      float want = hit.m_damage.m_fire, gotPct = (float)rp.Invoke(null, new object[]{ m });
      if (Math.Abs(gotPct - want) > 0.001f){ nr++; System.Console.WriteLine($"FAIL StatusScreen 受けるダメージ {m}: got {gotPct} want {want}"); }
    }
    var guiBar = AccessTools.TypeByName("GuiBar");
    if (guiBar == null || AccessTools.Field(guiBar, "m_bar") == null){ nr++; System.Console.WriteLine("FAIL MagicDefenseUi が文字で引く GuiBar.m_bar が無い"); }
    if (nr == 0) pass++; else fail++;
    System.Console.WriteLine((nr == 0 ? "PASS " : "FAIL ") + $"StatusScreen 受けるダメージの段と本物の ApplyResistance: {nc} 段・食い違い {nr}");
    // ステータスの窓の「攻撃」（2026-12-06）: スキルの平均・上乗せ・攻撃のスタミナの判断の関数を、手で書いた値と（ロジックテスト）
    var mSa = ss == null ? null : AccessTools.Method(ss, "SkillAvg");
    var mAb2 = ss == null ? null : AccessTools.Method(ss, "AttackBonus");
    var mSf = ss == null ? null : AccessTools.Method(ss, "StaminaFactor");
    int na = 0, nca = 0;
    if (mSa == null || mAb2 == null || mSf == null) na++;
    else {
      // { 関数, 引数, 期待 }。スキル 50 は本体の Lerp(0.4,1,0.5)=0.7 → 範囲 0.55〜0.85 の中央 0.7。魔法 110 は 1.0 ＋ 10 × 0.006
      var atkCases = new (System.Reflection.MethodInfo m, object[] a, float want)[]{
        (mSa, new object[]{ 0.55f, 0.85f, 0f }, 0.7f),
        (mSa, new object[]{ 0.85f, 1f, 0.06f }, 0.985f),
        (mAb2, new object[]{ 84f, 100f, 0.7f }, 0.2f),
        (mAb2, new object[]{ 70f, 100f, 0.7f }, 0f),
        (mAb2, new object[]{ 50f, 0f, 0.7f }, 0f),
        (mSf, new object[]{ 0f, 1f, 0f }, 1f),
        (mSf, new object[]{ -0.2f, 0.9f, 1f }, 0.8f * 0.9f * 0.67f),
        (mSf, new object[]{ 0.1f, 1f, 0.5f }, 1.1f * 0.835f),
      };
      foreach (var c in atkCases){
        nca++;
        float gotA = (float)c.m.Invoke(null, c.a);
        if (Math.Abs(gotA - c.want) > 0.0005f){ na++; System.Console.WriteLine($"FAIL StatusScreen 攻撃 {c.m.Name}: got {gotA} want {c.want}"); }
      }
    }
    if (na == 0) pass++; else fail++;
    System.Console.WriteLine((na == 0 ? "PASS " : "FAIL ") + $"StatusScreen 攻撃（スキルの平均・上乗せ・攻撃のスタミナ）: {nca} 通り・食い違い {na}");
  }
  /// 守りの層（GuardLayer・2026-12-06 作者「推奨①の防御力の一部をHPみたいにするの面白い案だと思う。採用で。」）。
  /// ロジックテスト: 切り出した関数（Max・SpeedFactor・Absorb・Regen）を手で書いた値と。
  /// APIテスト: 本物の HitData.ApplyArmor を差し込みごと通し、割合の後に物理の山だけ吸う・魔法と状態異常は吸わない・手元でない受け手と割合0では吸わない、を見る。
  static void GuardLayerCheck(Assembly everheim, Type cfgT, ConfigEntry<float> kE, ConfigEntry<float> dotE, MethodInfo arm){
    var gl = everheim.GetType("Everheim.GuardLayer");
    var md = everheim.GetType("Everheim.MagicDefense");
    var mMax = gl == null ? null : AccessTools.Method(gl, "Max"); var mSp = gl == null ? null : AccessTools.Method(gl, "SpeedFactor");
    var mAb = gl == null ? null : AccessTools.Method(gl, "Absorb"); var mRg = gl == null ? null : AccessTools.Method(gl, "Regen");
    var armG = md == null ? null : AccessTools.Method(md, "TestArmGuard"); var getG = md == null ? null : AccessTools.Method(md, "TestGuard");
    var gsE = cfgT?.GetField("GuardShare")?.GetValue(null) as ConfigEntry<float>;
    if (mMax == null || mSp == null || mAb == null || mRg == null || armG == null || getG == null || gsE == null){ fail++; System.Console.WriteLine("FAIL GuardLayer: Max / SpeedFactor / Absorb / Regen / TestArmGuard / TestGuard / GuardShare が見つからない"); return; }
    int n = 0, bad = 0;
    bool Eq(float a, float b) => Math.Abs(a - b) < 0.001f;
    void Want(string what, float got, float want){ n++; if (!Eq(got, want)){ bad++; System.Console.WriteLine($"FAIL GuardLayer {what}: got {got} want {want}"); } }
    // ── ロジックテスト ──
    Want("最大 防御42×0.5", (float)mMax.Invoke(null, new object[]{ 42f, 0.5f }), 21f);
    Want("最大 割合0", (float)mMax.Invoke(null, new object[]{ 42f, 0f }), 0f);
    Want("最大 防御0", (float)mMax.Invoke(null, new object[]{ 0f, 0.5f }), 0f);
    Want("戻りの係数 −24%", (float)mSp.Invoke(null, new object[]{ -0.24f }), 0.76f);
    Want("戻りの係数 +9%", (float)mSp.Invoke(null, new object[]{ 0.09f }), 1.09f);
    Want("戻りの係数 下限", (float)mSp.Invoke(null, new object[]{ -0.8f }), 0.5f);
    { object[] a = { 30f, 20f }; float got = (float)mAb.Invoke(null, a); Want("あふれる 吸った量", got, 20f); Want("あふれる 残りの守り", (float)a[1], 0f); }
    { object[] a = { 10f, 20f }; float got = (float)mAb.Invoke(null, a); Want("吸い切る 吸った量", got, 10f); Want("吸い切る 残りの守り", (float)a[1], 10f); }
    { object[] a = { 10f, 0f }; float got = (float)mAb.Invoke(null, a); Want("守り0 吸った量", got, 0f); }
    { object[] a = { 0f, 20f }; mAb.Invoke(null, a); Want("物理0 守りは減らない", (float)a[1], 20f); }
    // Regen(guard, max, sinceHit, dt, delay, rate, speed)
    Want("戻り 待ちの中", (float)mRg.Invoke(null, new object[]{ 10f, 40f, 2.9f, 1f, 3f, 0.2f, 1f }), 10f);
    Want("戻り 待ちの後 1秒 重い鎧", (float)mRg.Invoke(null, new object[]{ 10f, 40f, 3f, 1f, 3f, 0.2f, 0.76f }), 16.08f);
    Want("戻り 待ちの後 1秒 軽い鎧", (float)mRg.Invoke(null, new object[]{ 10f, 40f, 5f, 1f, 3f, 0.2f, 1.09f }), 18.72f);
    Want("戻り 最大で止まる", (float)mRg.Invoke(null, new object[]{ 38f, 40f, 9f, 1f, 3f, 0.2f, 1f }), 40f);
    Want("戻り 最大が下がった", (float)mRg.Invoke(null, new object[]{ 30f, 20f, 0f, 1f, 3f, 0.2f, 1f }), 20f);
    Want("戻り 最大0", (float)mRg.Invoke(null, new object[]{ 30f, 0f, 9f, 1f, 3f, 0.2f, 1f }), 0f);
    // ── APIテスト（本物の HitData.ApplyArmor）──
    float keepK = kE.Value, keepDot = dotE.Value, keepGs = gsE.Value;
    kE.Value = 50f; dotE.Value = 0.5f; gsE.Value = 0.5f;
    try {
      // 斬り60＋炎40、防御50（守りへ半分＝割合に効くのは25）・魔法防御0・守り20: 斬りは割合 50/75 で40、守りが20吸って20。炎は吸わず40。守りは0
      { var h = new HitData(); h.m_damage = new HitData.DamageTypes{ m_slash = 60, m_fire = 40 };
        armG.Invoke(null, new object[]{ 1, 0f, 20f }); h.ApplyArmor(50f);
        Want("API 物理だけ吸う 斬り", h.m_damage.m_slash, 20f); Want("API 炎は吸わない", h.m_damage.m_fire, 40f); Want("API 守りが減る", (float)getG.Invoke(null, null), 0f); }
      // 続けてもう1発（守り0）: 割合だけで 40（割合に効く防御は 25 のまま）
      { var h = new HitData(); h.m_damage = new HitData.DamageTypes{ m_slash = 60 };
        armG.Invoke(null, new object[]{ 1, 0f, (float)getG.Invoke(null, null) }); h.ApplyArmor(50f);
        Want("API 守り0の2発目", h.m_damage.m_slash, 40f); }
      // 叩き40＋刺し20、防御0・守り100: 割合なし、守りが60吸って0、残りの守り40
      { var h = new HitData(); h.m_damage = new HitData.DamageTypes{ m_blunt = 40, m_pierce = 20 };
        armG.Invoke(null, new object[]{ 1, 0f, 100f }); h.ApplyArmor(0f);
        Want("API 吸い切る 叩き", h.m_damage.m_blunt, 0f); Want("API 吸い切る 刺し", h.m_damage.m_pierce, 0f); Want("API 吸い切る 残り", (float)getG.Invoke(null, null), 40f); }
      // 氷・雷・毒・霊だけ: 守りは減らない
      { var h = new HitData(); h.m_damage = new HitData.DamageTypes{ m_frost = 30, m_lightning = 30, m_poison = 30, m_spirit = 30 };
        armG.Invoke(null, new object[]{ 1, 0f, 25f }); h.ApplyArmor(50f);
        Want("API 魔法だけ 守りそのまま", (float)getG.Invoke(null, null), 25f); Want("API 魔法だけ 毒は通る", h.m_damage.m_poison, 30f); }
      // 伐採・採掘は防御の外のまま、守りも吸わない
      { var h = new HitData(); h.m_damage = new HitData.DamageTypes{ m_chop = 50, m_pickaxe = 50 };
        armG.Invoke(null, new object[]{ 1, 0f, 25f }); h.ApplyArmor(50f);
        Want("API 伐採は外", h.m_damage.m_chop, 50f); Want("API 伐採で守りそのまま", (float)getG.Invoke(null, null), 25f); }
      // 手元でない受け手（TestArm＝守りなしの文脈）: 防御は全部割合へ（30）、守りは触らない
      { armG.Invoke(null, new object[]{ 1, 0f, 25f }); arm.Invoke(null, new object[]{ 1, 0f });
        var h = new HitData(); h.m_damage = new HitData.DamageTypes{ m_slash = 60 }; h.ApplyArmor(50f);
        Want("API 手元でない 斬り", h.m_damage.m_slash, 30f); Want("API 手元でない 守りそのまま", (float)getG.Invoke(null, null), 25f); }
      // 割合0（守りの層を切る）: 吸わない・防御は全部割合へ（30）
      { gsE.Value = 0f; var h = new HitData(); h.m_damage = new HitData.DamageTypes{ m_slash = 60 };
        armG.Invoke(null, new object[]{ 1, 0f, 25f }); h.ApplyArmor(50f); gsE.Value = 0.5f;
        Want("API 割合0 斬り", h.m_damage.m_slash, 30f); Want("API 割合0 守りそのまま", (float)getG.Invoke(null, null), 25f); }
      // プレイヤー以外（文脈2）: バニラのまま・守りは触らない
      { var h = new HitData(); h.m_damage = new HitData.DamageTypes{ m_slash = 60 };
        armG.Invoke(null, new object[]{ 2, 0f, 25f }); h.ApplyArmor(30f);
        Want("API プレイヤー以外 斬り", h.m_damage.m_slash, HitData.DamageTypes.ApplyArmor(60f, 30f)); Want("API プレイヤー以外 守りそのまま", (float)getG.Invoke(null, null), 25f); }
    } finally {
      kE.Value = keepK; dotE.Value = keepDot; gsE.Value = keepGs;
      armG.Invoke(null, new object[]{ 0, 0f, 0f }); arm.Invoke(null, new object[]{ 0, 0f });
    }
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"GuardLayer 守りの層（ロジック・本物の ApplyArmor を通す API）: {n} 通り・食い違い {bad}");
  }
}
