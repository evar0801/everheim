// 値の試験 ScrollCastCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  static void ScrollCastCheck(Assembly everheim){
    var r = everheim.GetType("Everheim.ScrollCastRule");
    if (r == null){ fail++; System.Console.WriteLine("FAIL ScrollCast: Everheim.ScrollCastRule が無い"); return; }
    var mStaff = r.GetMethod("IsRevampStaff", BindingFlags.Static|BindingFlags.Public);
    var mScroll = r.GetMethod("IsRevampScroll", BindingFlags.Static|BindingFlags.Public);
    var mBare = r.GetMethod("BareHand", BindingFlags.Static|BindingFlags.Public);
    var mBoost = r.GetMethod("Boost", BindingFlags.Static|BindingFlags.Public);
    int cases = 0, bad = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  ScrollCast {what}: got {got} want {want}"); } }
    var names = new[]{ "$bmr_woodstaff", "$bmr_emberwand", "$bmr_scroll_fire1", "$bmr_scroll_heal3", "$item_stafffireball", "$vm_staff_fire", "$bmp_staff", "$vm_scroll_fire", "", null };
    var ammos = new[]{ "$ammo_spells", "", "$ammo_arrows", null };
    foreach (var n in names) foreach (var a in ammos) foreach (var isAmmo in new[]{ false, true }){
      bool spells = a == "$ammo_spells";
      bool wantStaff = !isAmmo && spells && n != null && n.StartsWith("$bmr_") && !n.Contains("$bmr_scroll_");
      bool wantScroll = isAmmo && spells && n != null && n.Contains("$bmr_scroll_");
      Eq($"杖 {n}/{a}/{isAmmo}", mStaff.Invoke(null, new object[]{ n, a, isAmmo }), wantStaff);
      Eq($"巻物 {n}/{a}/{isAmmo}", mScroll.Invoke(null, new object[]{ n, a, isAmmo }), wantScroll);
    }
    var tf = new[]{ false, true };
    foreach (var en in tf) foreach (var sec in tf) foreach (var empty in tf) foreach (var sc in tf) foreach (var inv in tf)
      Eq($"素手 en={en} sec={sec} empty={empty} scroll={sc} inv={inv}", mBare.Invoke(null, new object[]{ en, sec, empty, sc, inv }), en && !sec && empty && sc && inv);
    foreach (var boost in new[]{ 1.25f, 1f, 0f, -1f, 2f }) foreach (var staff in tf) foreach (var stand in tf) foreach (var sc in tf){
      float want = boost > 0f && staff && !stand && sc ? boost : 1f;
      Eq($"上乗せ b={boost} staff={staff} standIn={stand} scroll={sc}", mBoost.Invoke(null, new object[]{ boost, staff, stand, sc }), want);
    }
    // 負の対照（見本の側）: ほかの mod の杖・ほかの mod の巻物・仮の品は上乗せしない、を名指しで1つずつ
    Eq("負の対照 ほかの mod の杖で BMR の巻物", mBoost.Invoke(null, new object[]{ 1.25f, mStaff.Invoke(null, new object[]{ "$vm_staff_fire", "", false }), false, true }), 1f);
    Eq("負の対照 BMR の杖でほかの mod の巻物", mBoost.Invoke(null, new object[]{ 1.25f, true, false, mScroll.Invoke(null, new object[]{ "$vm_scroll_fire", "$ammo_spells", true }) }), 1f);
    Eq("負の対照 BMR の杖でほかの mod の杖の魔法（仮の品）", mBoost.Invoke(null, new object[]{ 1.25f, true, true, true }), 1f);
    Eq("正 BMR の杖で BMR の巻物", mBoost.Invoke(null, new object[]{ 1.25f, mStaff.Invoke(null, new object[]{ "$bmr_woodstaff", "$ammo_spells", false }), false, mScroll.Invoke(null, new object[]{ "$bmr_scroll_fire1", "$ammo_spells", true }) }), 1.25f);
    // 掛けるのは戦いのダメージだけ（伐採・採掘はそのまま）
    var sc2 = everheim.GetType("Everheim.ScrollCast");
    var mScale = sc2?.GetMethod("Scale", BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public);
    if (mScale != null){
      var d = new HitData.DamageTypes { m_fire = 40, m_blunt = 12, m_chop = 60, m_pickaxe = 30 };
      var o = (HitData.DamageTypes)mScale.Invoke(null, new object[]{ d, 1.25f });
      Eq("倍率 炎", o.m_fire, 50f); Eq("倍率 打撃", o.m_blunt, 15f); Eq("倍率 伐採はそのまま", o.m_chop, 60f); Eq("倍率 採掘はそのまま", o.m_pickaxe, 30f);
    } else { bad++; System.Console.WriteLine("  ScrollCast Scale が無い"); }
    if (bad == 0) pass++; else fail++;
    System.Console.WriteLine((bad == 0 ? "PASS " : "FAIL ") + $"ScrollCast 杖と巻物の判定・素手で撃つ・杖の上乗せ（負の対照つき）: {cases} 通り・食い違い {bad}");
  }
}
