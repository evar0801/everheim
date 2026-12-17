// 値の試験 MagicNamesCheck（ValueCheck.cs から機能ごとに分けた・2026-11-27。足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  // MagicNames（303_MagicNames・2026-11-25）: 杖の魔法の名前の表に空欄が無いか。見本の杖の一覧は docs/design/magic_charge_items.md
  // （起動ログから作った、自分の魔法を持つ杖の全部＝溜めにした品・しない品から、巻物を込める杖・主攻撃の無い品を除いた）。
  static readonly string[] MagicStaffs = {
    "StaffClusterbomb","StaffFireball","StaffFrostOrbs","StaffGreenRoots","StaffOrbofAhri","StaffRedTroll","StaffShield","StaffSkeleton",
    "StaffSpiritCaller","StaffThunderBlood","StaffIceShards","StaffLightning",
    "StaffBlackforest_TW","StaffSwamp_TW","StaffSurtling_TW","StaffGolem_TW","StaffMistlands_TW","StaffMountain_TW","StaffPlains_TW",
    "RDM_staff_begin","RDM_staff_meadows","RDM_staff_bforest","RDM_staff_swamp","RDM_staff_mountain","RDM_staff_plains","RDM_staff_mistlands",
    "RDM_staff_ashlands","RDM_wand_bforest","RDM_wand_swamp","RDM_wand_mountain","RDM_wand_plains","RDM_book_heal_01","RDM_book_heal_02","RDM_book_heal_03",
    "BMP_CrystalTotem","BMP_EikthyrsStaff","BMP_LightningStaff","BMP_HealStaff","BMP_ModersInheritence","BMP_NeckTotem","BMP_PoisonStaff",
    "BMP_SurtlingStaff","BMP_FlameWand","BMP_IceWand","BMP_LightningWand","BMP_PoisonWand","BMP_WolfTotem","BMP_YagluthsInheritence",
    "BMP_SkullTotem","BMP_FlameScepter","BMP_IceScepter","BMP_LightningScepter","BMP_AskvinTotem","BMP_CharredTotem","BMP_DrakeTotem",
    "BMP_SeekerBruteTotem","BMP_ValkyrieTotem","BMP_BeginnerStaff","BMP_BjornTotem","BMP_VileTotem","BMP_ArcticStaff","BMP_FlameStaff",
    "BMP_ThunderStaff","BMP_BlazeArm","BMP_FrostArm","BMP_VenomArm",
    "charred_magestaff_fire","charred_magestaff_summon","FW_StaffFireball","FW_StaffLightning","SP_StaffFireball","SP_StaffLightning",
    "Godogtoy4","NTSTAFF","ntrifle",
  };
  // 杖固有の副次攻撃（Vikings Magic の StaffSecondaryDamage.cs の7弾・Wizardry の副次の動き5本・MagicPlugin の王笏3本）
  static readonly string[] MagicSecondaries = {
    "RDM_staff_meadows","RDM_staff_bforest","RDM_staff_swamp","RDM_staff_mountain","RDM_staff_plains","RDM_staff_mistlands","RDM_staff_ashlands",
    "StaffBlackforest_TW","StaffSwamp_TW","StaffMountain_TW","StaffPlains_TW","StaffMistlands_TW",
    "BMP_FlameScepter","BMP_IceScepter","BMP_LightningScepter",
  };
  static void MagicNamesCheck(Assembly everheim){
    var mn = everheim.GetType("Everheim.MagicNames");
    var nameT = everheim.GetType("Everheim.MagicName");
    var build = mn.GetMethod("Build", BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public);
    string F(object n, string f) => n == null ? null : (string)nameT.GetField(f).GetValue(n);
    var map = (System.Collections.IDictionary)build.Invoke(null, new object[]{ "" });
    int miss = 0, missEn = 0;
    foreach (string s in MagicStaffs){
      object n = map.Contains(s) ? map[s] : null;
      if (string.IsNullOrEmpty(F(n, "Ja"))){ miss++; System.Console.WriteLine("  名前の無い杖: " + s); }
      else if (string.IsNullOrEmpty(F(n, "En"))) missEn++;
    }
    Expect($"MagicNames 魔法の名前が空の杖（{MagicStaffs.Length} 本のうち）", miss, 0);
    Expect("MagicNames 英語の名前が空の杖", missEn, 0);
    int secMiss = 0, secExtra = 0;
    foreach (string s in MagicSecondaries) if (string.IsNullOrEmpty(F(map.Contains(s) ? map[s] : null, "SecJa"))) secMiss++;
    foreach (System.Collections.DictionaryEntry kv in map)
      if (!string.IsNullOrEmpty(F(kv.Value, "SecJa")) && Array.IndexOf(MagicSecondaries, (string)kv.Key) < 0) secExtra++;
    Expect("MagicNames 副次攻撃の名前が空の杖", secMiss, 0);
    Expect("MagicNames 杖固有の副次が無いのに副次の名前がある杖", secExtra, 0);
    // 巻物（MagicRevamp）の呪文の名前とぶつからない: 召喚は「コール：」、巻物は「サモン：」
    int clash = 0;
    string[] scroll = { "ファイアボルト", "アイスボルト", "ライトニングボルト", "ポイズンボルト", "メテオ", "フロストスパイク", "ライトニングストーム", "ポイズンミスト", "ファイアウィスプ" };
    foreach (System.Collections.DictionaryEntry kv in map){
      string ja = F(kv.Value, "Ja");
      if (ja.StartsWith("サモン：") || Array.IndexOf(scroll, ja) >= 0){ clash++; System.Console.WriteLine("  巻物とぶつかる名前: " + kv.Key + "=" + ja); }
    }
    Expect("MagicNames 巻物の呪文とぶつかる名前", clash, 0);
    // 上書き: 欄が空なら表のまま・表に無い品も足せる・日本語の無い行は捨てる
    var ov = (System.Collections.IDictionary)build.Invoke(null, new object[]{ "StaffFireball=火球|Fire Orb; RDM_staff_meadows=|||Thunder Ring ;NewStaff=新しい魔法;Bad=|OnlyEn" });
    Expect("MagicNames 上書き 日本語", F(ov["StaffFireball"], "Ja") == "火球" ? 1 : 0, 1);
    Expect("MagicNames 上書き 英語", F(ov["StaffFireball"], "En") == "Fire Orb" ? 1 : 0, 1);
    Expect("MagicNames 上書き 空の欄は表のまま", F(ov["RDM_staff_meadows"], "Ja") == F(map["RDM_staff_meadows"], "Ja") && F(ov["RDM_staff_meadows"], "SecEn") == "Thunder Ring" ? 1 : 0, 1);
    Expect("MagicNames 上書き 表に無い品を足す", ov.Contains("NewStaff") && F(ov["NewStaff"], "Ja") == "新しい魔法" ? 1 : 0, 1);
    Expect("MagicNames 上書き 日本語の無い行は捨てる", ov.Contains("Bad") ? 1 : 0, 0);
    // MagicGuide.IsModItem（304_MagicGuide）: 頭の印と末尾の印（*_TW）。バニラの品は入れない
    var mg = everheim.GetType("Everheim.MagicGuide");
    var im = mg.GetMethod("IsModItem", BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public);
    bool M(string n) => (bool)im.Invoke(null, new object[]{ n, "BMR_,BMP_,RDM_,*_TW" });
    int wrong = 0;
    foreach (var c in new[]{ ("BMR_FireEssence", true), ("RDM_water_bootle_full", true), ("EnchantedWoodSwamp_TW", true), ("BMP_ArcticStaff", true),
                             ("Wood", false), ("SurtlingCore", false), ("TW_Thing", false), ("XBMR_x", false), ("", false) })
      if (M(c.Item1) != c.Item2){ wrong++; System.Console.WriteLine("  IsModItem の取り違え: " + c.Item1); }
    Expect("MagicGuide 魔法 mod の品の判定 9 通りの食い違い", wrong, 0);
  }
}
