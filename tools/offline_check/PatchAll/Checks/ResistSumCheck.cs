// 値の試験 ResistSumCheck（耐性を % の足し算にする・2026-12-06。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// 作者「耐性系も、乗算なら全部%落としてほしい。50%っておかしいでしょ。」
  /// ロジックテスト: 段→%（15・25・40・−15・−25・−50）・足し算・上限 75%・下限 −100%・無効・説明の窓の書き換え・直に書き換えた段の拾い方を、手で書いた値と。
  /// APIテスト: 偽のプレイヤーに鎧（胴・脚・兜）と蜂蜜酒の状態（SE_Stats.m_mods）を着せ、本物の GetDamageModifiers と HitData.ApplyResistance を差し込みごと通す。
  static void ResistSumCheck(Assembly everheim){
    var rs = everheim.GetType("Everheim.ResistSum");
    var md = everheim.GetType("Everheim.MagicDefense");
    var tip = everheim.GetType("Everheim.ResistSum_Tooltip");
    var mPct = rs == null ? null : AccessTools.Method(rs, "PctOf"); var mTotal = rs == null ? null : AccessTools.Method(rs, "Total");
    var mMul = rs == null ? null : AccessTools.Method(rs, "Multiplier"); var mLab = rs == null ? null : AccessTools.Method(rs, "Label");
    var mCol = rs == null ? null : AccessTools.Method(rs, "Collect"); var mRw = tip == null ? null : AccessTools.Method(tip, "Rewrite");
    var armC = md == null ? null : AccessTools.Method(md, "TestArmChar"); var arm = md == null ? null : AccessTools.Method(md, "TestArm");
    var onE = rs?.GetField("Enabled")?.GetValue(null) as ConfigEntry<bool>;
    var testEl = rs == null ? null : AccessTools.Field(rs, "TestEl");
    if (mPct == null || mTotal == null || mMul == null || mLab == null || mCol == null || mRw == null || armC == null || arm == null || onE == null || testEl == null){
      fail++; System.Console.WriteLine("FAIL ResistSum: PctOf / Total / Multiplier / Label / Collect / Rewrite / TestArmChar / Enabled / TestEl が見つからない"); return; }
    float[] t = { 15f, 25f, 40f, 15f, 25f, 50f, 75f };
    int n = 0, bad = 0;
    bool Eq(float a, float b) => Math.Abs(a - b) < 0.001f;
    void Want(string what, float got, float want){ n++; if (!Eq(got, want)){ bad++; System.Console.WriteLine($"FAIL ResistSum {what}: got {got} want {want}"); } }
    void WantS(string what, string got, string want){ n++; if (got != want){ bad++; System.Console.WriteLine($"FAIL ResistSum {what}: got {got ?? "null"} want {want ?? "null"}"); } }
    void WantB(string what, bool got){ n++; if (!got){ bad++; System.Console.WriteLine($"FAIL ResistSum {what}"); } }
    var DM = typeof(HitData.DamageModifier);
    // ── ロジックテスト ──
    Want("少し耐性", (float)mPct.Invoke(null, new object[]{ HitData.DamageModifier.SlightlyResistant, t }), 0.15f);
    Want("耐性", (float)mPct.Invoke(null, new object[]{ HitData.DamageModifier.Resistant, t }), 0.25f);
    Want("強い耐性", (float)mPct.Invoke(null, new object[]{ HitData.DamageModifier.VeryResistant, t }), 0.40f);
    Want("少し弱い", (float)mPct.Invoke(null, new object[]{ HitData.DamageModifier.SlightlyWeak, t }), -0.15f);
    Want("弱い", (float)mPct.Invoke(null, new object[]{ HitData.DamageModifier.Weak, t }), -0.25f);
    Want("とても弱い", (float)mPct.Invoke(null, new object[]{ HitData.DamageModifier.VeryWeak, t }), -0.50f);
    Want("普通", (float)mPct.Invoke(null, new object[]{ HitData.DamageModifier.Normal, t }), 0f);
    float Tot(float extra, out bool imm, params HitData.DamageModifier[] m){ var a = new object[]{ new List<HitData.DamageModifier>(m), extra, t, false }; float r = (float)mTotal.Invoke(null, a); imm = (bool)a[3]; return r; }
    bool im;
    Want("耐性＋耐性＝50%", Tot(0f, out im, HitData.DamageModifier.Resistant, HitData.DamageModifier.Resistant), 0.5f);
    Want("強い＋耐性＋少し＝80%→上限75%", Tot(0f, out im, HitData.DamageModifier.VeryResistant, HitData.DamageModifier.Resistant, HitData.DamageModifier.SlightlyResistant), 0.75f);
    Want("耐性＋弱い＝0", Tot(0f, out im, HitData.DamageModifier.Resistant, HitData.DamageModifier.Weak), 0f);
    Want("弱い＝−25%", Tot(0f, out im, HitData.DamageModifier.Weak), -0.25f);
    Want("とても弱い×3＝−150%→下限−100%", Tot(0f, out im, HitData.DamageModifier.VeryWeak, HitData.DamageModifier.VeryWeak, HitData.DamageModifier.VeryWeak), -1f);
    Want("EpicLoot 20%＋耐性＝45%", Tot(0.2f, out im, HitData.DamageModifier.Resistant), 0.45f);
    Tot(0f, out im, HitData.DamageModifier.Immune, HitData.DamageModifier.Weak); WantB("無効は無効", im);
    Tot(0f, out im, HitData.DamageModifier.Resistant); WantB("耐性は無効でない", !im);
    Want("掛ける数 弱い", (float)mMul.Invoke(null, new object[]{ -0.25f, false }), 1.25f);
    Want("掛ける数 75%", (float)mMul.Invoke(null, new object[]{ 0.75f, false }), 0.25f);
    Want("掛ける数 無効", (float)mMul.Invoke(null, new object[]{ 0.3f, true }), 0f);
    WantS("説明の語 耐性", (string)mLab.Invoke(null, new object[]{ HitData.DamageModifier.Resistant, t }), "+25%");
    WantS("説明の語 とても弱い", (string)mLab.Invoke(null, new object[]{ HitData.DamageModifier.VeryWeak, t }), "−50%");
    WantS("説明の語 無効はバニラ", (string)mLab.Invoke(null, new object[]{ HitData.DamageModifier.Immune, t }), null);
    { string line = "\n$inventory_dmgmod: <color=orange>$inventory_resistant</color> VS <color=orange>$inventory_fire</color>\n$inventory_dmgmod: <color=orange>$inventory_immune</color> VS <color=orange>$inventory_spirit</color>";
      string got = (string)mRw.Invoke(null, new object[]{ line, t });
      WantS("説明の窓の行", got, "\n$inventory_dmgmod: <color=orange>+25%</color> VS <color=orange>$inventory_fire</color>\n$inventory_dmgmod: <color=orange>$inventory_immune</color> VS <color=orange>$inventory_spirit</color>"); }
    // Collect: 体の基本・Apply の並び2つ・直に書き換えた霊
    { var baseM = new HitData.DamageModifiers();
      var rec = new List<List<HitData.DamageModPair>>{
        new List<HitData.DamageModPair>{ new HitData.DamageModPair{ m_type = HitData.DamageType.Fire, m_modifier = HitData.DamageModifier.Resistant } },
        new List<HitData.DamageModPair>{ new HitData.DamageModPair{ m_type = HitData.DamageType.Fire, m_modifier = HitData.DamageModifier.SlightlyResistant }, new HitData.DamageModPair{ m_type = HitData.DamageType.Frost, m_modifier = HitData.DamageModifier.Weak } } };
      var fin = new HitData.DamageModifiers{ m_fire = HitData.DamageModifier.Resistant, m_frost = HitData.DamageModifier.Weak, m_spirit = HitData.DamageModifier.Resistant };
      var d = (Dictionary<HitData.DamageType, List<HitData.DamageModifier>>)mCol.Invoke(null, new object[]{ baseM, rec, fin });
      Want("並べた 炎＝耐性＋少し＝40%", Tot(0f, out im, d[HitData.DamageType.Fire].ToArray()), 0.40f);
      Want("並べた 氷＝弱い", Tot(0f, out im, d[HitData.DamageType.Frost].ToArray()), -0.25f);
      Want("並べた 直に書き換えた霊＝耐性", Tot(0f, out im, d[HitData.DamageType.Spirit].ToArray()), 0.25f);
      Want("並べた 斬り＝0", Tot(0f, out im, d[HitData.DamageType.Slash].ToArray()), 0f); }

    // ── APIテスト（本物の GetDamageModifiers と ApplyResistance）──
    var p = Fake<Player>("rs_player");
    List<HitData.DamageModPair> L(params (HitData.DamageType ty, HitData.DamageModifier m)[] a) => a.Select(x => new HitData.DamageModPair{ m_type = x.ty, m_modifier = x.m }).ToList();
    ItemDrop.ItemData It(string name, ItemDrop.ItemData.ItemType ty, List<HitData.DamageModPair> mods){
      var it = new ItemDrop.ItemData{ m_quality = 1, m_dropPrefab = Fake<UnityEngine.GameObject>(name) };
      it.m_shared = new ItemDrop.ItemData.SharedData{ m_itemType = ty, m_name = name, m_damageModifiers = mods }; return it; }
    AccessTools.Field(typeof(Character), "m_damageModifiers").SetValue(p, new HitData.DamageModifiers());
    AccessTools.Field(typeof(Humanoid), "m_chestItem").SetValue(p, It("rs_chest", ItemDrop.ItemData.ItemType.Chest, L((HitData.DamageType.Fire, HitData.DamageModifier.Resistant))));
    AccessTools.Field(typeof(Humanoid), "m_legItem").SetValue(p, It("rs_legs", ItemDrop.ItemData.ItemType.Legs, L((HitData.DamageType.Fire, HitData.DamageModifier.SlightlyResistant), (HitData.DamageType.Poison, HitData.DamageModifier.Resistant))));
    AccessTools.Field(typeof(Humanoid), "m_helmetItem").SetValue(p, It("rs_helm", ItemDrop.ItemData.ItemType.Helmet, L((HitData.DamageType.Frost, HitData.DamageModifier.Weak))));
    var se = (SEMan)FormatterServices.GetUninitializedObject(typeof(SEMan));
    var mead = Fake<SE_Stats>("rs_mead"); mead.m_mods = L((HitData.DamageType.Fire, HitData.DamageModifier.Resistant), (HitData.DamageType.Spirit, HitData.DamageModifier.Immune));
    AccessTools.Field(typeof(SEMan), "m_statusEffects").SetValue(se, new List<StatusEffect>{ mead });
    AccessTools.Field(typeof(Character), "m_seman").SetValue(p, se);
    bool keepOn = onE.Value;
    HitData Hit(){ var h = new HitData(); h.m_damage = new HitData.DamageTypes{ m_fire = 100, m_poison = 100, m_frost = 100, m_slash = 100, m_spirit = 100, m_chop = 50 }; return h; }
    try {
      onE.Value = true;
      // 炎＝耐性25＋少し15＋蜂蜜酒25＝65% → 35・毒＝25% → 75・氷＝弱い → 125・斬り 100・霊＝無効 → 0・伐採 50
      { armC.Invoke(null, new object[]{ 1, p }); var h = Hit(); h.ApplyResistance(p.GetDamageModifiers(), out var sig);
        Want("API 炎 65%", h.m_damage.m_fire, 35f); Want("API 毒 25%", h.m_damage.m_poison, 75f); Want("API 氷 弱い", h.m_damage.m_frost, 125f);
        Want("API 斬り", h.m_damage.m_slash, 100f); Want("API 霊 無効", h.m_damage.m_spirit, 0f); Want("API 伐採", h.m_damage.m_chop, 50f); }
      // EpicLoot の炎 20% を足すと 85% → 上限 75% → 25
      { testEl.SetValue(null, (Func<Player, HitData.DamageType, float>)((pl, ty) => ty == HitData.DamageType.Fire ? 0.2f : 0f));
        armC.Invoke(null, new object[]{ 1, p }); var h = Hit(); h.ApplyResistance(p.GetDamageModifiers(), out _); testEl.SetValue(null, null);
        Want("API EpicLoot を足して上限", h.m_damage.m_fire, 25f); Want("API EpicLoot は毒に足さない", h.m_damage.m_poison, 75f); }
      // 2回呼んでも同じ（出どころの数え直しが積み増ししない）
      { armC.Invoke(null, new object[]{ 1, p }); var h = Hit(); h.ApplyResistance(p.GetDamageModifiers(), out _); Want("API 2回目も炎 35", h.m_damage.m_fire, 35f); }
      // 切ったらバニラ（炎は一番良い段＝耐性 50・毒 50・氷 150）
      { onE.Value = false; armC.Invoke(null, new object[]{ 1, p }); var h = Hit(); h.ApplyResistance(p.GetDamageModifiers(), out _); onE.Value = true;
        Want("API 切るとバニラ 炎", h.m_damage.m_fire, 50f); Want("API 切るとバニラ 氷", h.m_damage.m_frost, 150f); }
      // 敵（文脈 2）と RPC_Damage の外（文脈 0）はバニラ
      { armC.Invoke(null, new object[]{ 2, p }); var h = Hit(); h.ApplyResistance(p.GetDamageModifiers(), out _); Want("API 敵の文脈はバニラ", h.m_damage.m_fire, 50f); }
      { arm.Invoke(null, new object[]{ 0, 0f }); var h = Hit(); h.ApplyResistance(p.GetDamageModifiers(), out _); Want("API 文脈の外はバニラ", h.m_damage.m_fire, 50f); }
      // EpicLoot の掛け算は止める（EpicLoot が読み込まれているときだけ・--others）
      var elT = AccessTools.TypeByName("EpicLoot.MagicItemEffects.ModifyResistance");
      var elIn = elT == null ? null : AccessTools.Method(elT, "ModifyIncoming");
      if (elIn != null){
        var keepLocal = Player.m_localPlayer;
        try { Player.m_localPlayer = p; var h = Hit(); elIn.Invoke(null, new object[]{ p, h }); Want("API EpicLoot の掛け算を止めた", h.m_damage.m_fire, 100f); }
        catch (Exception e){ n++; bad++; System.Console.WriteLine("FAIL ResistSum EpicLoot の ModifyIncoming で落ちた: " + (e.InnerException ?? e).Message); }
        finally { Player.m_localPlayer = keepLocal; }
      } else System.Console.WriteLine("  ResistSum: EpicLoot が読み込まれていないので、掛け算を止める所は --others で見る");
    } finally {
      onE.Value = keepOn; testEl.SetValue(null, null); arm.Invoke(null, new object[]{ 0, 0f });
    }
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"ResistSum 耐性の足し算（ロジック・本物の GetDamageModifiers と ApplyResistance を通す API）: {n} 通り・食い違い {bad}");
  }
}
