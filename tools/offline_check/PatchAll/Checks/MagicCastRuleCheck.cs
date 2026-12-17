// 値の試験 MagicCastRuleCheck（2026-11-30・魔法の改善①。設計 docs/design/magic_rework_20261130.md「決まったこと」1〜7）
// 期待値は設計とゲーム本体の定義（Attack.UseAmmo・GetAttackEitr）から手で書いた。実装の出力は写していない。
// A〜D＝判断の表（負の対照つき）。E＝本物の Attack.GetAttackEitr と Attack.UseAmmo を、差し込みを全部当てた状態で呼んで、エイトルと減る枚数を測る。
using System; using System.Collections.Generic; using System.Linq; using System.Reflection;
using System.Runtime.Serialization; using HarmonyLib;
static partial class ValueCheck {
  static float _castSkill;
  static bool CastSkillPrefix(ref float __result){ __result = _castSkill; return false; }

  static void MagicCastRuleCheck(Harmony h, Assembly everheim){
    const BindingFlags SF = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    const BindingFlags IF = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    var rule = everheim.GetType("Everheim.MagicCastRule"); var rec = everheim.GetType("Everheim.ScrollRecipeRule");
    var eit = everheim.GetType("Everheim.MagicEitr"); var note = everheim.GetType("Everheim.ScrollStaffNote");
    if (rule == null || rec == null || eit == null || note == null){ fail++; System.Console.WriteLine("FAIL MagicCastRule: 型が無い"); return; }
    int cases = 0, bad = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  MagicCastRule {what}: got {got} want {want}"); } }
    void Near(string what, float got, float want){ cases++; if (Math.Abs(got - want) > 0.001f){ bad++; System.Console.WriteLine($"  MagicCastRule {what}: got {got} want {want}"); } }
    object R(string m, params object[] a) => rule.GetMethod(m, SF).Invoke(null, a);
    object Q(string m, params object[] a) => rec.GetMethod(m, SF).Invoke(null, a);
    void Section(string title, Action body){
      int c0 = cases, b0 = bad;
      try { body(); } catch (Exception e){ bad++; var x = e.InnerException ?? e; System.Console.WriteLine($"  MagicCastRule {title} で例外: {x.GetType().Name}: {x.Message} {x.StackTrace?.Split('\n').FirstOrDefault()}"); }
      if (bad == b0) pass++; else fail++;
      System.Console.WriteLine((bad == b0 ? "PASS " : "FAIL ") + $"MagicCastRule {title}: {cases - c0} 通り・食い違い {bad - b0}");
    }
    var tf = new[]{ false, true };

    Section("A 枠は習得済みだけ・手は杖か素手", () => {
      foreach (var l in tf) foreach (var s in tf) foreach (var b in tf) Eq($"枠 習得={l} 杖={s} 素手={b}", R("SlotUsable", l, s, b), l && (s || b));
      Eq("負の対照 未習得は杖でも撃てない", R("SlotUsable", false, true, false), false);
      Eq("負の対照 未習得は素手でも撃てない", R("SlotUsable", false, false, true), false);
      Eq("負の対照 剣（杖でも素手でもない）では出ない", R("SlotUsable", true, false, false), false);
      Eq("習得済みは素手で撃てる", R("SlotUsable", true, false, true), true);
      foreach (var n in tf) foreach (var e in tf) Eq($"素手 武器なし={n} 右手が空={e}", R("SlotBare", n, e), n && e);
      Eq("負の対照 ハンマーを持っている", R("SlotBare", true, false), false);
      // 左右どちらも: DualSpell の振り分けは「枠を撃てる手」なら同じ（素手も charged の列に入る）。左だけ・右だけ押した最初のこま
      var ds = AccessTools.Method(everheim.GetType("Everheim.DualSpell"), "Decide");
      Eq("素手・左を押す＝左の枠", Convert.ToInt32(ds.Invoke(null, new object[]{ true, true, true, true, false, 0, 0f, false })) / 10, 1);
      Eq("素手・右を押す＝右の枠", Convert.ToInt32(ds.Invoke(null, new object[]{ true, true, true, false, true, 0, 0f, false })) / 10, 2);
      Eq("負の対照 右の枠が空なら右はガード", Convert.ToInt32(ds.Invoke(null, new object[]{ true, true, false, false, true, 0, 0f, false })) / 10, 0);
    });

    Section("B 入力の読み方（溜め・連射・装填）と素手の突き出し", () => {
      foreach (var d in tf) foreach (var l in tf) foreach (var r in tf) Eq($"種類 溜め={d} 連射={l} 装填={r}", R("Kind", d, l, r), r ? 3 : d ? 1 : l ? 2 : 0);
      // 行き先: 0＝手の品のまま 1＝魔法の仮の品 2＝溜めの写し。表は ②（ChargeRatio・全部の魔法に割合）の決まりから手で書いた
      foreach (var bare in tf) foreach (var ch in tf) for (int hk = 0; hk < 4; hk++) for (int sk = 0; sk < 4; sk++) foreach (var can in tf) foreach (var ns in tf){
        int got = (int)R("SlotShow", bare, ch, hk, sk, can, ns);
        int seen = got == 0 ? (bare ? 0 : hk) : got == 1 ? sk : 1;   // 入力の道（素手のままは「押した瞬間」）
        bool charge = !(bare && !ch);
        if (charge && (can || sk == 1)) Eq($"溜めて撃つ 素手={bare} 手={hk} 魔法={sk} 写し={can}", seen, 1);
        if (!charge) Eq($"素手で溜めない設定は溜めの道を通さない 手={hk} 魔法={sk} 写し={can}", seen == 1, false);
        if (!bare && hk == 1 && !ns) Eq($"溜めの杖は手の杖のまま 魔法={sk}", got, 0);
        if (!bare && hk == 1 && ns && (can || sk == 1)) Eq($"巻物の要る杖のままにしない 魔法={sk}", got == 0, false);
      }
      Eq("負の対照 素手で連射の枠を、押した瞬間の道にしない", R("SlotShow", true, true, 0, 2, true, false), 2);
      Eq("負の対照 連射の杖で装填の枠を、装填の道にしない", R("SlotShow", false, true, 2, 3, true, false), 2);
      Eq("溜めの仕組みを切ったら、撃つ魔法の読み方", R("SlotShow", false, true, 2, 3, false, false), 1);
      // 本物の溜めの写し（MagicCharge.MakeCharged）: 連射・装填の魔法が溜めの読み方になり、弾の種類は空・元の魔法は変わらない
      var proxy = everheim.GetType("Everheim.BareCastMotion").GetMethod("DrawProxy", SF);
      var ice = new ItemDrop.ItemData { m_customData = new Dictionary<string, string>(), m_shared = new ItemDrop.ItemData.SharedData { m_name = "$x", m_ammoType = "$ammo_spells", m_skillType = Skills.SkillType.ElementalMagic, m_attack = new Attack { m_loopingAttack = true, m_requiresReload = true } } };
      var pv = (ItemDrop.ItemData)proxy.Invoke(null, new object[]{ ice });
      Eq("写しは溜め", pv != null && pv.m_shared.m_attack.m_bowDraw && !pv.m_shared.m_attack.m_loopingAttack && !pv.m_shared.m_attack.m_requiresReload, true);
      Eq("写しは弾を要らない", pv?.m_shared.m_ammoType, "");
      Eq("元の魔法は変わらない", !ice.m_shared.m_attack.m_bowDraw && ice.m_shared.m_attack.m_loopingAttack && ice.m_shared.m_ammoType == "$ammo_spells", true);
      Eq("写しは溜めの品（詠唱の秒数を魔法で決める）", everheim.GetType("Everheim.MagicCharge").GetMethod("IsCharged", SF).Invoke(null, new object[]{ pv }), true);
      foreach (var b in tf) foreach (var p in tf) foreach (var l in tf) foreach (var rl in tf) foreach (int c in new[]{ 0, 1, 2, 3 }) foreach (int ra in new[]{ 0, 1, 2 })
        Eq($"突き出し {b}/{p}/{l}/{rl}/{c}/{ra}", R("Thrust", b, p, l, rl, c, ra), b && p && !l && !rl && c <= 1 && ra <= 1);
    });

    Section("C レシピ 1枚と20枚（材料の割合・切り上げ）", () => {
      Eq("まとめの枚数", (int)rec.GetField("Batch", SF).GetValue(null), 20);
      // {元の数, 元の枚数, 20枚の数, 1枚の数}（1枚＝20枚の20分の1を切り上げ）
      foreach (var t in new[]{ new[]{ 1, 20, 1, 1 }, new[]{ 20, 20, 20, 1 }, new[]{ 21, 20, 21, 2 }, new[]{ 40, 20, 40, 2 }, new[]{ 0, 20, 0, 0 },
                               new[]{ 1, 10, 2, 1 }, new[]{ 10, 10, 20, 1 }, new[]{ 11, 10, 22, 2 }, new[]{ 1, 5, 4, 1 }, new[]{ 5, 5, 20, 1 }, new[]{ 6, 5, 24, 2 }, new[]{ 3, 7, 9, 1 } }){
        Eq($"20枚の材料 元{t[1]}枚で{t[0]}個", Q("BatchCost", t[0], t[1]), t[2]);
        Eq($"1枚の材料 元{t[1]}枚で{t[0]}個", Q("OneCost", t[0], t[1]), t[3]);
      }
      foreach (int o in new[]{ 5, 10, 20 }) for (int n = 1; n <= 60; n++){
        int b = (int)Q("BatchCost", n, o), one = (int)Q("OneCost", n, o);
        Eq($"1枚は20枚の20分の1の切り上げ {n}/{o}", one, (int)Math.Ceiling(b / 20.0));
        Eq($"1枚ずつ20枚作るほうが安くならない {n}/{o}", one * 20 >= b, true);
      }
      Eq("元が20枚なら写しを作らない", Q("NeedsBatchClone", 20), false); Eq("元が10枚は作る", Q("NeedsBatchClone", 10), true); Eq("元が5枚は作る", Q("NeedsBatchClone", 5), true);
      var scale = everheim.GetType("Everheim.ScrollRecipes").GetMethod("Scale", SF);
      Piece.Requirement Req(int n) => new Piece.Requirement { m_amount = n, m_amountPerLevel = 3, m_recover = false };
      foreach (int o in new[]{ 20, 10, 5 }){
        var src = new[]{ Req(1), Req(o), Req(o * 2) };
        var one = (Piece.Requirement[])scale.Invoke(null, new object[]{ src, o, false }); var bat = (Piece.Requirement[])scale.Invoke(null, new object[]{ src, o, true });
        Eq($"元{o}枚 1枚の材料", string.Join(",", one.Select(x => x.m_amount)), "1,1,2"); Eq($"元{o}枚 20枚の材料", string.Join(",", bat.Select(x => x.m_amount)), $"{20 / o},20,40");
        Eq($"元{o}枚 元は書き換えない", src[1].m_amount, o); Eq("回収しない欄を写す", one[0].m_recover, false);
      }
    });

    Section("D 杖の説明（日英・14本）", () => {
      var append = note.GetMethod("Append", SF); var isStaff = everheim.GetType("Everheim.ScrollCastRule").GetMethod("IsRevampStaff", SF);
      string tok = (string)note.GetField("Token", SF).GetValue(null), ja = (string)note.GetField("Ja", SF).GetValue(null), en = (string)note.GetField("En", SF).GetValue(null);
      var staffs = "woodstaff,emberstaff,ancientstaff,crystalstaff,voodoostaff,elvenstaff,flametalstaff,wand_wooden,wand_ember,wand_root,wand_crystal,wand_cursed,wand_elven,wand_ancient".Split(',');
      Eq("対象の本数", staffs.Length, 14);
      foreach (var s in staffs){
        Eq("対象 " + s, isStaff.Invoke(null, new object[]{ "$bmr_" + s, "$ammo_spells", false }), true);
        string d = (string)append.Invoke(null, new object[]{ "$bmr_" + s + "_description" });
        Eq("説明 " + s, d, "$bmr_" + s + "_description\n" + tok); Eq("二重に足さない " + s, append.Invoke(null, new object[]{ d }), d);
      }
      Eq("説明が空の杖", append.Invoke(null, new object[]{ "" }), tok);
      Eq("負の対照 ほかの mod の杖", isStaff.Invoke(null, new object[]{ "$item_stafffireball", "", false }), false);
      Eq("日本語にスクロールの語", ja.Contains("スクロール"), true); Eq("英語に scrolls の語", en.Contains("scrolls"), true);
      Eq("画面に操作の説明を書かない", new[]{ "クリック", "押", "キー", "click", "press", "key" }.Any(x => (ja + en).ToLowerInvariant().Contains(x)), false);
    });

    Section("E 本物の GetAttackEitr と UseAmmo（エイトルと減る枚数）", () => {
      foreach (bool r in tf) foreach (bool k in tf) Eq($"減る枚数の判断 本物={r} 減らない設定={k}", R("ScrollCost", r, k), r && !k ? 1 : 0);
      foreach (bool k in tf) foreach (bool l in tf) Eq($"減らさない判断 減らない設定={k} 習得済み={l}", R("ScrollKept", k, l), k || l);
      {   // 減らさない間は、本体にも後に走る他の mod の後置きにも「0枚」と渡る（残り1枚でも消えない）。巻物でない物・減らす間は元の数のまま
        var rp = AccessTools.Method(everheim.GetType("Everheim.Magic_Inventory_RemoveItem_Scroll"), "Prefix");
        var scope = AccessTools.Field(everheim.GetType("Everheim.MagicCast"), "KeepScrollScope");
        Func<bool, string, int, int> run = (keep, ammo, n) => {
          var it = new ItemDrop.ItemData(); it.m_shared = new ItemDrop.ItemData.SharedData { m_name = "$x", m_ammoType = ammo, m_itemType = ItemDrop.ItemData.ItemType.Ammo, m_attack = new Attack() }; it.m_stack = 1;
          var a = new object[]{ it, n }; scope.SetValue(null, keep); try { rp.Invoke(null, a); } finally { scope.SetValue(null, false); } return (int)a[1]; };
        Eq("減らさない間の巻物は 0枚", run(true, "$ammo_spells", 1), 0); Eq("減らす間の巻物は 1枚", run(false, "$ammo_spells", 1), 1); Eq("減らさない間の矢は元の数", run(true, "$ammo_arrows", 1), 1);
      }
      var pins = eit.GetField("Pins", SF).GetValue(null); var info = eit.GetNestedType("PinInfo", BindingFlags.NonPublic | BindingFlags.Public);
      void Pin(Attack a, ItemDrop.ItemData sc, bool virt){ var o = Activator.CreateInstance(info, true); info.GetField("Scroll").SetValue(o, sc); info.GetField("Virtual").SetValue(o, virt); pins.GetType().GetMethod("Add").Invoke(pins, new[]{ a, o }); }
      ItemDrop.ItemData Item(string name, float eitr, ItemDrop.ItemData.ItemType type, int stack) => new ItemDrop.ItemData { m_stack = stack, m_customData = new Dictionary<string, string>(),
        m_shared = new ItemDrop.ItemData.SharedData { m_name = name, m_ammoType = "$ammo_spells", m_itemType = type, m_maxStackSize = 9999, m_skillType = Skills.SkillType.ElementalMagic, m_attack = new Attack { m_attackEitr = eitr } } };
      var p = Fake<Player>("me"); var was = Player.m_localPlayer;
      var inv = (Inventory)FormatterServices.GetUninitializedObject(typeof(Inventory)); var list = new List<ItemDrop.ItemData>();
      AccessTools.Field(typeof(Inventory), "m_inventory").SetValue(inv, list);
      AccessTools.Field(typeof(Humanoid), "m_inventory").SetValue(p, inv);
      var fChar = AccessTools.Field(typeof(Attack), "m_character"); var fWeapon = AccessTools.Field(typeof(Attack), "m_weapon");
      Attack Shot(float eitr, ItemDrop.ItemData w){ var a = new Attack { m_attackEitr = eitr }; fChar.SetValue(a, p); fWeapon.SetValue(a, w); return a; }
      h.Patch(AccessTools.DeclaredMethod(typeof(Player), "GetSkillFactor"), prefix: new HarmonyMethod(typeof(ValueCheck), nameof(CastSkillPrefix)));
      Player.m_localPlayer = p;
      // この節は巻物の値そのもの（倍率 1）で見る。倍率と決めた値は F の節
      var scaleE = (BepInEx.Configuration.ConfigEntry<float>)everheim.GetType("Everheim.MagicConfig").GetField("ScrollEitrScale", SF).GetValue(null);
      float scaleWas = scaleE.Value; scaleE.Value = 1f;
      try {
        var staff = Item("$bmr_woodstaff", 8, ItemDrop.ItemData.ItemType.TwoHandedWeapon, 1);
        var two = typeof(Attack).GetMethod("GetAttackEitr", IF, null, new[]{ typeof(Character), typeof(ItemDrop.ItemData) }, null);
        var zero = typeof(Attack).GetMethod("GetAttackEitr", IF, null, Type.EmptyTypes, null);
        bool others = false;
        // ほかの mod も当てた点検（--others）では、EpicLoot の割引の後置きだけ外す（本物のプレイヤーの装備を読むので、試験の体では落ちる）。MagicRevamp の差し込みは残す
        foreach (var m in new[]{ two, zero }.Where(x => x != null)) foreach (var ow in (Harmony.GetPatchInfo(m)?.Owners ?? Enumerable.Empty<string>()).Where(o => o.IndexOf("epicloot", StringComparison.OrdinalIgnoreCase) >= 0).ToList())
          { h.Unpatch(m, HarmonyPatchType.Postfix, ow); others = true; }
        // 巻物ごとの値（設計の「決まったこと」2）。スキル 0・50・100 で、バニラの式（100 で −33%）
        var want = new Dictionary<string, float>{ { "$bmr_scroll_fire1", 8 }, { "$bmr_scroll_fire2", 10 }, { "$bmr_scroll_fire6", 28 }, { "$bmr_scroll_heal6", 56 }, { "$bmr_scroll_summon1", 30 }, { "$bmr_scroll_summon6", 45 }, { "$bmr_scroll_recall", 40 } };
        foreach (var kv in want) foreach (var skill in new[]{ 0f, 0.5f, 1f }) foreach (var virt in tf){
          _castSkill = skill;
          var a = Shot(8, staff); Pin(a, Item(kv.Key, kv.Value, ItemDrop.ItemData.ItemType.Ammo, 1), virt);
          float judge = (float)zero.Invoke(a, null), pay = (float)two.Invoke(a, new object[]{ p, staff });
          Near($"判定 {kv.Key} スキル{skill} 枠={virt}", judge, kv.Value - kv.Value * 0.33f * skill); Eq($"判定と支払いが同じ {kv.Key}", judge, pay);
        }
        _castSkill = 0f;
        var fire = Item("$item_stafffireball", 35, ItemDrop.ItemData.ItemType.TwoHandedWeapon, 1); fire.m_shared.m_ammoType = "";
        var af = Shot(35, fire); Pin(af, Item("$bmr_scroll_fire1", 8, ItemDrop.ItemData.ItemType.Ammo, 1), false);
        Near("負の対照 杖の魔法は杖の値", (float)zero.Invoke(af, null), 35f);
        // 判定（Start の TryUseEitr）も支払い（Update・FireProjectileBurst の UseEitr）も、この関数から値を取る（写しの m_attackEitr を直に読まない）
        var fEitr = AccessTools.Field(typeof(Attack), "m_attackEitr");
        foreach (var mn in new[]{ "Start", "Update", "FireProjectileBurst" }){
          var il = PatchProcessor.GetOriginalInstructions(AccessTools.Method(typeof(Attack), mn));
          Eq($"Attack.{mn} は GetAttackEitr を呼ぶ", il.Any(c => Equals(c.operand, zero) || Equals(c.operand, two)), true);
          Eq($"Attack.{mn} は m_attackEitr を直に読まない", il.Any(c => Equals(c.operand, fEitr)), false);
        }
        // 巻物1発＝1枚（本物の Attack.UseAmmo）
        var use = AccessTools.Method(typeof(Attack), "UseAmmo");
        var mc = everheim.GetType("Everheim.MagicConfig");
        var cons = (BepInEx.Configuration.ConfigEntry<bool>)mc.GetField("ScrollConsume", SF).GetValue(null);
        bool consWas = cons.Value;
        int Shoot(bool virt, bool consume, bool decoy, out string ammo){
          cons.Value = consume; list.Clear();
          var other = Item("$bmr_scroll_ice1", 9, ItemDrop.ItemData.ItemType.Ammo, 20); var sc = Item("$bmr_scroll_fire6", 28, ItemDrop.ItemData.ItemType.Ammo, 20);
          if (decoy) list.Add(other);                // 先に見つかる別の巻物（溜めの途中で選び直した形）
          list.Add(sc);
          var a = Shot(8, staff); Pin(a, virt ? Item("$bmr_scroll_fire6", 28, ItemDrop.ItemData.ItemType.Ammo, 1) : sc, virt);
          var args = new object[]{ null }; bool ok = (bool)use.Invoke(a, args); ammo = (args[0] as ItemDrop.ItemData)?.m_shared.m_name; Eq("撃てた", ok, true);
          if (decoy) Eq("選び直した巻物は減らない", other.m_stack, 20);
          return 20 - sc.m_stack;
        }
        // --others では Belts・Server Devcommands が持ち物の変化に差し込み、試験の体では落ちる（素の点検で測る）
        if (others) System.Console.WriteLine("  MagicCastRule E: 巻物の減る枚数は --others では飛ばした（素の点検で測る）");
        else {
          Eq("本物の巻物は1発1枚", Shoot(false, true, false, out var am1), 1); Eq("撃つ弾", am1, "$bmr_scroll_fire6");
          Eq("途中で選び直しても、払った巻物で撃つ", Shoot(false, true, true, out var am2), 1); Eq("撃つ弾（選び直し）", am2, "$bmr_scroll_fire6");
          Eq("習得済みを枠から撃つと減らない", Shoot(true, true, false, out var am3), 0); Eq("枠の弾", am3, "$bmr_scroll_fire6");
          Eq("負の対照 減らない設定なら 0 枚", Shoot(false, false, false, out _), 0);
        }
        cons.Value = consWas;
        // 習得 100 回（必要点 200・1発2点）
        float need = (float)mc.GetProperty("LearnPointsNow", SF).GetValue(null), per = ((BepInEx.Configuration.ConfigEntry<float>)mc.GetField("PointsPerCast", SF).GetValue(null)).Value;
        Near("習得に要る発数", need / per, 100f); Eq("既定で巻物は減る", (bool)cons.DefaultValue, true);
        Eq("新しい鍵（古い cfg の 500 を読まない）", mc.GetField("LearnNeed", SF) != null && mc.GetField("LearnPoints", SF) == null, true);
      } finally { Player.m_localPlayer = was; scaleE.Value = scaleWas; }
    });

    // 2026-12-06 作者「エイトルの再生がいくらなんでもおかしい」→「全部のナーフ案採用」。期待値は設計 docs/design/eitr_and_magic_defense_review.md の式から手で書いた
    Section("F 巻物のエイトルの倍率・巻物ごとの値・回復の補正の上限", () => {
      // ScrollBase(巻物の値, 召喚か, 倍率, 決めた値)
      Near("火 VI ×2.5", (float)R("ScrollBase", 28f, false, 2.5f, 0f), 70f);
      Near("火 I ×2.5", (float)R("ScrollBase", 8f, false, 2.5f, 0f), 20f);
      Near("召喚には倍率を掛けない", (float)R("ScrollBase", 45f, true, 2.5f, 0f), 45f);
      Near("決めた値があればそれ（倍率は掛けない）", (float)R("ScrollBase", 40f, false, 2.5f, 150f), 150f);
      Near("決めた値は召喚にも効く", (float)R("ScrollBase", 30f, true, 2.5f, 60f), 60f);
      Near("倍率 1 なら巻物の値のまま", (float)R("ScrollBase", 28f, false, 1f, 0f), 28f);
      Near("負の対照 倍率 0 以下は巻物の値（0 にしない）", (float)R("ScrollBase", 28f, false, 0f, 0f), 28f);
      // CapBonus(補正の合計, 上限)。Wisdom スキル100 は +5、魔法の服は +0.08〜1.6
      Near("Wisdom 100 ＋ 服 1.3 は +1 で切る", (float)R("CapBonus", 6.3f, 1f), 1f);
      Near("上限より小さいならそのまま", (float)R("CapBonus", 0.45f, 1f), 0.45f);
      Near("ちょうど上限", (float)R("CapBonus", 1f, 1f), 1f);
      Near("負の対照 上限が負なら切らない", (float)R("CapBonus", 6.3f, -1f), 6.3f);
      Near("下げる補正（負）はそのまま", (float)R("CapBonus", -0.2f, 1f), -0.2f);
      // 本物の Player.GetEquipmentEitrRegenModifier を、差し込みを当てた状態で呼ぶ（装備なし＝0、上限は 0 を変えない）
      var me = Fake<Player>("cap");
      var gm = AccessTools.Method(typeof(Player), "GetEquipmentEitrRegenModifier");
      // --others: MagicPlugin・Wisdom の後置きは本物のプレイヤー（スキル・装備）を読むので試験の体で落ちる。Everheim の上限だけを見るため外す
      foreach (var ow in (Harmony.GetPatchInfo(gm)?.Owners ?? Enumerable.Empty<string>()).Where(o => o.IndexOf("everheim", StringComparison.OrdinalIgnoreCase) < 0 && o != h.Id).ToList())
        h.Unpatch(gm, HarmonyPatchType.Postfix, ow);
      Near("本物の関数: 装備なしは 0", (float)gm.Invoke(me, null), 0f);
      var capE = (BepInEx.Configuration.ConfigEntry<float>)everheim.GetType("Everheim.MagicConfig").GetField("EitrBonusCap", SF).GetValue(null);
      float capWas = capE.Value;
      // 胴に補正 +3 の品を着せて、上限 1 で 1・上限なしで 3
      var chest = new ItemDrop.ItemData { m_shared = new ItemDrop.ItemData.SharedData { m_name = "$robe", m_itemType = ItemDrop.ItemData.ItemType.Chest, m_eitrRegenModifier = 3f } };
      AccessTools.Field(typeof(Humanoid), "m_chestItem").SetValue(me, chest);
      try {
        capE.Value = 1f; Near("本物の関数: 胴 +3 は上限 1 で 1", (float)gm.Invoke(me, null), 1f);
        capE.Value = -1f; Near("負の対照 上限なしなら 3", (float)gm.Invoke(me, null), 3f);
        capE.Value = 2.5f; Near("上限 2.5 なら 2.5", (float)gm.Invoke(me, null), 2.5f);
      } finally { capE.Value = capWas; AccessTools.Field(typeof(Humanoid), "m_chestItem").SetValue(me, null); }
      Near("既定の上限は +100%", (float)capE.DefaultValue, 1f);
      var scale = (BepInEx.Configuration.ConfigEntry<float>)everheim.GetType("Everheim.MagicConfig").GetField("ScrollEitrScale", SF).GetValue(null);
      Near("既定の巻物の倍率は 2.5", (float)scale.DefaultValue, 2.5f);
      var fixedE = (BepInEx.Configuration.ConfigEntry<string>)everheim.GetType("Everheim.MagicConfig").GetField("ScrollEitrFixed", SF).GetValue(null);
      Eq("既定でリコールは 200", (string)fixedE.DefaultValue, "BMR_PortalScroll=200");
      var fo = everheim.GetType("Everheim.MagicConfig").GetMethod("ScrollEitrFixedOf", SF);
      string fixedWas = fixedE.Value;
      try {
        fixedE.Value = "BMR_PortalScroll=200";
        Near("リコールの決めた値", (float)fo.Invoke(null, new object[]{ "BMR_PortalScroll" }), 200f);
        Near("負の対照 書いていない巻物は 0", (float)fo.Invoke(null, new object[]{ "BMR_FireScroll6" }), 0f);
        Near("名前が無ければ 0", (float)fo.Invoke(null, new object[]{ null }), 0f);
      } finally { fixedE.Value = fixedWas; }
      // コンフォートの詠唱の基本の秒数（SpellSeconds「comfort=40」）と効果時間（ComfortSeconds 5）
      var mcc = everheim.GetType("Everheim.MagicChargeConfig");
      var secsE = (BepInEx.Configuration.ConfigEntry<string>)mcc.GetField("SpellSeconds", SF).GetValue(null);
      var sr = mcc.GetMethod("SpellSecondsRule", SF);
      string secsWas = secsE.Value;
      try {
        secsE.Value = "comfort=40";
        Eq("コンフォート VI の詠唱は 40 秒", sr.Invoke(null, new object[]{ "BMR_ComfortScroll6" }), (float?)40f);
        Eq("コンフォート I も 40 秒", sr.Invoke(null, new object[]{ "BMR_ComfortScroll1" }), (float?)40f);
        Eq("負の対照 ファイアボルトは決めない", sr.Invoke(null, new object[]{ "BMR_FireScroll6" }), null);
      } finally { secsE.Value = secsWas; }
      Eq("既定の SpellSeconds", (string)secsE.DefaultValue, "comfort=40");
      var cmf = (BepInEx.Configuration.ConfigEntry<float>)everheim.GetType("Everheim.MagicConfig").GetField("ComfortSeconds", SF).GetValue(null);
      Near("既定のコンフォートの効果時間は 5 秒", (float)cmf.DefaultValue, 5f);
      // 詠唱の秒数の式: 40 秒 ÷（1＋詠唱速度の合計）。合計 +100% で 20 秒
      var cs = everheim.GetType("Everheim.MagicCharge").GetMethod("CastSeconds", SF);
      Near("40 秒・詠唱速度 +0%", (float)cs.Invoke(null, new object[]{ 40f, 1f, 0.5f, 1f }), 40f);
      Near("40 秒・詠唱速度 +100%", (float)cs.Invoke(null, new object[]{ 40f, 1f, 0.5f, 2f }), 20f);
    });
  }
}
