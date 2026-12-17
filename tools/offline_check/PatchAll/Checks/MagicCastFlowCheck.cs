// 値の試験 MagicCastFlowCheck（2026-11-30 作者「足して」・魔法の改善①。MagicCastRuleCheck の残り）
//   R＝API: 偽の品の一覧（ObjectDB）に元20・10・5枚のレシピを入れて、本物の ScrollRecipes.Apply を2回以上呼ぶ。杖の説明は ScrollStaffNote.Mark
//   L＝ロジック: 点を足す本物の関数（MagicCast.AfterTrigger → MagicBook.AddPoints）を100回呼び、99発目は未習得・100発目で習得
//   F＝API: ゲーム本体の Player.PlayerAttackInput → UpdateAttackBowDraw → Humanoid.StartAttack を、押したまま・離すの順にこま送りで呼ぶ（差し込みは全部当たっている）
// 🔴 本物でない所: Unity の部品（時間・位置・動きの合図）は代役。Attack.Start の本体は呼ばず、渡された武器・割合を控えるだけ（前置きは本物）。
//    体の状態（攻撃中・よろけ・エイトルが足りるか等）は「撃てる」に固定。品の一覧に入る本物の品は、起動のログ（SCROLLRECIPES・SCROLLSTAFFNOTE）で見る。
// 🔴 --others では、ほかの mod の差し込みが代役の体で落ちるので F と L は飛ばす。
using System; using System.Collections.Generic; using System.Linq; using System.Reflection; using System.Reflection.Emit;
using System.Runtime.Serialization; using HarmonyLib;
static partial class ValueCheck {
  static bool FlowFalse(ref bool __result){ __result = false; return false; }
  static bool FlowTrue(ref bool __result){ __result = true; return false; }
  static bool FlowOne(ref float __result){ __result = 1f; return false; }
  static bool FlowZero(ref float __result){ __result = 0f; return false; }
  static bool FlowSkip(){ return false; }
  static bool FlowTransform(ref UnityEngine.Transform __result){ __result = _flowT; return false; }
  static bool FlowCreate(Type type, ref UnityEngine.ScriptableObject __result){
    if (type != typeof(Recipe)) return true;
    __result = Fake<Recipe>("new"); return false;   // コンストラクタを通らないので、欄は Apply が埋めた物だけになる
  }
  static bool FlowSetName(){ return false; }
  static bool FlowBare(ref ItemDrop.ItemData __result){ __result = _flowBare; return false; }
  static IEnumerable<CodeInstruction> FlowDt(IEnumerable<CodeInstruction> src){
    var dt = AccessTools.PropertyGetter(typeof(UnityEngine.Time), "fixedDeltaTime");
    foreach (var c in src){ if (Equals(c.operand, dt)) { var n = new CodeInstruction(OpCodes.Ldc_R4, 0.02f); n.labels.AddRange(c.labels); yield return n; } else yield return c; }
  }
  static UnityEngine.Transform _flowT; static ItemDrop.ItemData _flowBare; static int _flowReloads;
  static bool FlowReload(){ _flowReloads++; return false; }
  sealed class Shot { public ItemDrop.ItemData W; public Attack A; public float Pct; public bool Draw, Loop, Reload; }
  static readonly List<Shot> _flowShots = new List<Shot>();
  static bool FlowAttackStart(Attack __instance, ItemDrop.ItemData weapon, float attackDrawPercentage, ref bool __result){
    _flowShots.Add(new Shot { W = weapon, A = __instance, Pct = attackDrawPercentage, Draw = __instance.m_bowDraw, Loop = __instance.m_loopingAttack, Reload = __instance.m_requiresReload });
    __result = true; return false;
  }

  static void MagicCastFlowCheck(Harmony h, Assembly everheim){
    const BindingFlags SF = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    int cases = 0, bad = 0;
    void Eq(string what, object got, object want){ cases++; if (!Equals(got, want)){ bad++; System.Console.WriteLine($"  MagicCastFlow {what}: got {got} want {want}"); } }
    void Section(string title, Action body){
      int c0 = cases, b0 = bad;
      try { body(); } catch (Exception e){ bad++; var x = e; while (x.InnerException != null) x = x.InnerException; System.Console.WriteLine($"  MagicCastFlow {title} で例外: {x.GetType().Name}: {x.Message}"); System.Console.WriteLine(string.Join("\n", (x.StackTrace ?? "").Split('\n').Take(6))); }
      if (bad == b0) pass++; else fail++;
      System.Console.WriteLine((bad == b0 ? "PASS " : "FAIL ") + $"MagicCastFlow {title}: {cases - c0} 通り・食い違い {bad - b0}");
    }
    Type T(string n) => everheim.GetType("Everheim." + n);
    object G(Type t, string f) => t.GetField(f, SF).GetValue(null);
    MethodInfo Hp(string n) => typeof(ValueCheck).GetMethod(n, SF);
    void Pre(Type t, string name, string prefix, Type[] args = null){
      // 同じ名前の関数が複数あれば全部（いちばん近い、その名前を自分で持つ型）
      for (var ty = t; ty != null; ty = ty.BaseType){
        var ms0 = AccessTools.GetDeclaredMethods(ty).Where(m => m.Name == name && !m.IsAbstract && !m.IsGenericMethod && (args == null || m.GetParameters().Select(x => x.ParameterType).SequenceEqual(args))).ToList();
        foreach (var m in ms0) h.Patch(m, prefix: new HarmonyMethod(Hp(prefix)) { priority = Priority.First });
        if (ms0.Count > 0) return;
      }
      throw new Exception($"当てる先が無い {t.Name}.{name}");
    }

    // 代役で作った色の帯・曲線は、片づけ（GC の後始末）で中身が無いと落ちて全体が止まる。片づけを止める
    foreach (var n in new[]{ typeof(UnityEngine.Gradient), typeof(UnityEngine.AnimationCurve) }) foreach (var m in AccessTools.GetDeclaredMethods(n).Where(m => m.Name == "Cleanup" || m.Name == "Finalize").ToList()) h.Patch(m, prefix: new HarmonyMethod(Hp("FlowSkip")));

    Section("R レシピを本物の Apply で並べる・杖の説明", () => {
      h.Patch(AccessTools.Method(typeof(UnityEngine.ScriptableObject), "CreateInstance", new[]{ typeof(Type) }), prefix: new HarmonyMethod(Hp("FlowCreate")));
      h.Patch(AccessTools.PropertySetter(typeof(UnityEngine.Object), "name"), prefix: new HarmonyMethod(Hp("FlowSetName")));
      var sr = T("ScrollRecipes"); var apply = sr.GetMethod("Apply", SF);
      var db = Fake<ObjectDB>("db"); db.m_recipes = new List<Recipe>();
      ItemDrop Drop(string n, ItemDrop.ItemData.ItemType t, string ammo, string token){ var d = Fake<ItemDrop>(n); d.m_itemData = new ItemDrop.ItemData { m_shared = new ItemDrop.ItemData.SharedData { m_name = token, m_itemType = t, m_ammoType = ammo, m_description = token + "_description" } }; return d; }
      var paper = Drop("Paper", ItemDrop.ItemData.ItemType.Material, "", "$paper"); var trophy = Drop("Trophy", ItemDrop.ItemData.ItemType.Trophy, "", "$trophy");
      Recipe Rec(string n, int amount, bool scroll = true, params int[] cost){
        var r = Fake<Recipe>("Recipe_" + n); r.m_item = Drop(n, scroll ? ItemDrop.ItemData.ItemType.Ammo : ItemDrop.ItemData.ItemType.Material, scroll ? "$ammo_spells" : "", "$" + n);
        r.m_amount = amount; r.m_enabled = true; r.m_minStationLevel = 3; r.m_listSortWeight = 7;
        r.m_resources = cost.Select((c, i) => new Piece.Requirement { m_resItem = i == 0 ? paper : trophy, m_amount = c }).ToArray(); db.m_recipes.Add(r); return r;
      }
      var r20 = Rec("F20", 20, true, 20, 5); var r10 = Rec("F10", 10, true, 10, 3); var r5 = Rec("S5", 5, true, 5, 1); var wood = Rec("Wood", 5, false, 4); var blocked = Rec("B20", 20, true, 20); var off = Rec("Off20", 20, true, 20);
      blocked.m_enabled = false;   // 入手の変更（MagicAccess）が外した品
      off.m_enabled = false;       // MagicRevamp の設定で切ってある品
      var block = new HashSet<string>{ "B20" };
      void Run(bool on) => apply.Invoke(null, new object[]{ db, on, block });
      string Seen(string item) => string.Join(" ", db.m_recipes.Where(r => r.m_item.m_itemData.m_shared.m_name == "$" + item && r.m_enabled).OrderBy(r => r.m_amount).Select(r => r.m_amount + "枚=" + string.Join("+", r.m_resources.Select(q => q.m_amount))));
      Run(true);
      Eq("元20枚の品に並ぶ", Seen("F20"), "1枚=1+1 20枚=20+5"); Eq("元10枚の品に並ぶ", Seen("F10"), "1枚=1+1 20枚=20+6"); Eq("元5枚（召喚）の品に並ぶ", Seen("S5"), "1枚=1+1 20枚=20+4");
      Eq("巻物でない品は触らない", Seen("Wood"), "5枚=4"); Eq("外した品は並ばない", Seen("B20"), ""); Eq("切ってある品は並ばない", Seen("Off20"), "");
      var one = db.m_recipes.First(r => r.m_item == r20.m_item && r.m_amount == 1 && r.m_enabled);
      Eq("作業台の段を写す", one.m_minStationLevel, 3); Eq("並びの重さを写す", one.m_listSortWeight, 7);
      Eq("数えた件数", (int)G(sr, "Ones") + "/" + (int)G(sr, "Batches"), "3/3");
      int n0 = db.m_recipes.Count; Run(true); Run(true); Eq("何度呼んでも増えない", db.m_recipes.Count, n0); Eq("2回目も同じ（元10枚）", Seen("F10"), "1枚=1+1 20枚=20+6");
      r20.m_resources[1].m_amount = 41; Run(true); Eq("元の材料が変わったら付いていく", Seen("F20"), "1枚=1+3 20枚=20+41");
      r10.m_enabled = true; Run(true); Eq("MagicRevamp が元を並べ直しても、10枚は出ない", Seen("F10"), "1枚=1+1 20枚=20+6");
      db.m_recipes.RemoveAll(r => (bool)sr.GetMethod("IsAdded", SF).Invoke(null, new object[]{ r })); Run(true); Eq("品の一覧が作り直されても足し直す", db.m_recipes.Count + " " + Seen("S5"), n0 + " 1枚=1+1 20枚=20+4");
      Run(false); Eq("切ったら元に戻る", Seen("F20") + "|" + Seen("F10") + "|" + Seen("S5"), "20枚=20+41|10枚=10+3|5枚=5+1");
      Eq("切っても、外した品・切ってある品は出ない", Seen("B20") + Seen("Off20"), "");

      var mark = T("ScrollStaffNote").GetMethod("Mark", SF); string tok = (string)G(T("ScrollStaffNote"), "Token");
      var staff = Drop("BMR_WoodenStaff", ItemDrop.ItemData.ItemType.TwoHandedWeapon, "$ammo_spells", "$bmr_woodstaff").m_itemData; var scroll = Drop("x", ItemDrop.ItemData.ItemType.Ammo, "$ammo_spells", "$bmr_scroll_fire1").m_itemData; var other = Drop("y", ItemDrop.ItemData.ItemType.TwoHandedWeapon, "", "$item_stafffireball").m_itemData;
      Eq("杖に足した", mark.Invoke(null, new object[]{ staff }), true); mark.Invoke(null, new object[]{ staff }); Eq("2回呼んでも1つ", staff.m_shared.m_description, "$bmr_woodstaff_description\n" + tok);
      Eq("巻物には足さない", mark.Invoke(null, new object[]{ scroll }), false); Eq("ほかの杖には足さない", mark.Invoke(null, new object[]{ other }), false); Eq("ほかの杖の説明は変わらない", other.m_shared.m_description, "$item_stafffireball_description");
    });

    bool others = Harmony.GetAllPatchedMethods().Where(m => m.DeclaringType == typeof(Attack)).Any(m => Harmony.GetPatchInfo(m).Owners.Any(o => o.IndexOf("epicloot", StringComparison.OrdinalIgnoreCase) >= 0));
    if (others){ System.Console.WriteLine("  MagicCastFlow L・F は --others では飛ばした（素の点検で測る）"); return; }

    var mc = T("MagicCast"); var ms = T("MagicSpells"); var mb = T("MagicBook"); var charge = T("MagicCharge"); var dual = T("DualSpell");
    var p = Fake<Player>("me"); var was = Player.m_localPlayer; _flowT = Fake<UnityEngine.Transform>("t");
    p.m_customData = new Dictionary<string, string>();
    void SetP(Type t, string f, object v) => AccessTools.Field(t, f).SetValue(p, v);
    var inv = (Inventory)FormatterServices.GetUninitializedObject(typeof(Inventory)); var list = new List<ItemDrop.ItemData>();
    AccessTools.Field(typeof(Inventory), "m_inventory").SetValue(inv, list); SetP(typeof(Humanoid), "m_inventory", inv);
    ItemDrop.ItemData W(string token, Skills.SkillType skill, string ammo, Action<Attack> set, ItemDrop.ItemData.ItemType type = ItemDrop.ItemData.ItemType.TwoHandedWeapon){
      var a = new Attack { m_attackAnimation = "staff_fireball", m_attackEitr = 10 }; set?.Invoke(a);
      return new ItemDrop.ItemData { m_stack = 1, m_quality = 1, m_customData = new Dictionary<string, string>(), m_shared = new ItemDrop.ItemData.SharedData { m_name = token, m_skillType = skill, m_ammoType = ammo, m_itemType = type, m_attack = a, m_secondaryAttack = new Attack { m_attackAnimation = "" }, m_maxQuality = 4, m_holdStartEffect = new EffectList(), m_startEffect = new EffectList() } };
    }
    void Charge(ItemDrop.ItemData it) => charge.GetMethod("MakeCharged", SF).Invoke(null, new object[]{ it.m_shared, it.m_shared.m_attack });
    var byId = (System.Collections.IDictionary)G(ms, "ById"); var byShared = (System.Collections.IDictionary)G(ms, "ByShared");
    void Reg(string id, string kind, ItemDrop.ItemData it){
      it.m_dropPrefab = Fake<UnityEngine.GameObject>(id);
      var info = Activator.CreateInstance(T("MagicSpellInfo"), true); info.GetType().GetField("Id").SetValue(info, id); info.GetType().GetField("Name").SetValue(info, id); info.GetType().GetField("Kind").SetValue(info, Enum.Parse(T("MagicSpellKind"), kind));
      var sp = Activator.CreateInstance(T("MagicSpell"), true); sp.GetType().GetField("Info").SetValue(sp, info); sp.GetType().GetField("Shared").SetValue(sp, it.m_shared); sp.GetType().GetField("Prefab").SetValue(sp, it.m_dropPrefab);
      byId[id] = sp; byShared[it.m_shared] = sp;
      // 仮の品の控え（本物は prefab の部品から作る。ここでは写しを先に置く）
      var v = it.Clone(); v.m_stack = 1; v.m_dropPrefab = it.m_dropPrefab;
      ((System.Collections.IDictionary)G(mc, kind == "Scroll" ? "ScrollCache" : "StaffCache"))[id] = v;
      var virt = G(mc, "Virtual"); var mk = Activator.CreateInstance(mc.GetNestedType("Mark", BindingFlags.NonPublic), true); mk.GetType().GetField("Spell").SetValue(mk, sp); virt.GetType().GetMethod("Add").Invoke(virt, new[]{ v, mk });
    }
    var E = Skills.SkillType.ElementalMagic;
    var fire = W("$t_fire", E, "", null); Charge(fire); Reg("T_Fire", "Staff", fire);
    var ice = W("$t_ice", E, "", a => { a.m_loopingAttack = true; a.m_projectileBursts = 5; a.m_burstInterval = 0.1f; }); Reg("T_Ice", "Staff", ice);
    var bolt = W("$t_bolt", E, "", a => a.m_requiresReload = true); Reg("T_Bolt", "Staff", bolt);
    var scr = W("$bmr_scroll_fire6", E, "$ammo_spells", null, ItemDrop.ItemData.ItemType.Ammo); Reg("T_Scroll", "Scroll", scr);
    var wood = W("$bmr_woodstaff", E, "$ammo_spells", null); Charge(wood);                         // 溜めの杖（MagicRevamp の木の杖）
    var bare = W("$bmr_woodstaff", E, "$ammo_spells", null); Charge(bare); _flowBare = bare;         // 素手の杖
    var fist = W("$fist", Skills.SkillType.Unarmed, "", null, ItemDrop.ItemData.ItemType.OneHandedWeapon); var sword = W("$sword", Skills.SkillType.Swords, "", null, ItemDrop.ItemData.ItemType.OneHandedWeapon);
    var unarmed = Fake<ItemDrop>("unarmed"); unarmed.m_itemData = fist; SetP(typeof(Humanoid), "m_unarmedWeapon", unarmed);
    var zanim = Fake<ZSyncAnimation>("z"); SetP(typeof(Character), "m_zanim", zanim); SetP(typeof(Character), "m_seman", FormatterServices.GetUninitializedObject(typeof(SEMan)));
    var fBare = T("ScrollCast").GetField("_bare", SF); var bareWas = fBare.GetValue(null);
    var fDraw = AccessTools.Field(typeof(Humanoid), "m_attackDrawTime"); var fHold = AccessTools.Field(typeof(Player), "m_attackHold"); var fAtk = AccessTools.Field(typeof(Player), "m_attack");
    string[] ids = { "T_Fire", "T_Ice", "T_Bolt", "T_Scroll" };
    void Learn(string id, float pts) => mb.GetMethod("SetPoints", SF).Invoke(null, new object[]{ p, id, pts });
    float need = (float)T("MagicConfig").GetProperty("LearnPointsNow", SF).GetValue(null);

    Section("L 100発目で習得（本物の AfterTrigger → AddPoints）", () => {
      Player.m_localPlayer = p;
      try {
        _castSkill = 0f;
        foreach (var n in new[]{ "IsStaggering" }) Pre(typeof(Player), n, "FlowFalse");
        Pre(typeof(Player), "GetEitr", "FlowZero"); Pre(typeof(Player), "Message", "FlowSkip");
        Pre(mc, "GainMult", "FlowOne");
        var after = mc.GetMethod("AfterTrigger", SF); var learned = mb.GetMethod("IsLearned", SF); var points = mb.GetMethod("Points", SF);
        bool Is(string id) => (bool)learned.Invoke(null, new object[]{ p, id });
        void Cast(ItemDrop.ItemData w, ItemDrop.ItemData ammo){ var a = new Attack(); AccessTools.Field(typeof(Attack), "m_character").SetValue(a, p); AccessTools.Field(typeof(Attack), "m_weapon").SetValue(a, w); AccessTools.Field(typeof(Attack), "m_ammoItem").SetValue(a, ammo); after.Invoke(null, new object[]{ a, 0f }); }
        for (int i = 1; i <= 100; i++){ Cast(wood, scr); if (i == 1) Eq("巻物1発の点", points.Invoke(null, new object[]{ p, "T_Scroll" }), 2f); if (i == 99) Eq("巻物 99発目は未習得", Is("T_Scroll"), false); }
        Eq("巻物 100発目で習得", Is("T_Scroll"), true);
        for (int i = 1; i <= 100; i++){ Cast(fire, null); if (i == 99) Eq("杖 99発目は未習得", Is("T_Fire"), false); }
        Eq("杖 100発目で習得", Is("T_Fire"), true);
        Cast(wood, scr); Eq("習得の後は増えない", points.Invoke(null, new object[]{ p, "T_Scroll" }), need);
        Learn("T_Scroll", 0f); p.m_customData["everheim_magic_pts"] = "T_Scroll:180";
        for (int i = 1; i <= 10; i++){ if (i == 10) Eq("前の決まりで90発（180点）から 9発では未習得", Is("T_Scroll"), false); Cast(wood, scr); }
        Eq("前の決まりの90発を引き継いで、あと10発で習得", Is("T_Scroll"), true);
        Learn("T_Scroll", 0f); p.m_customData["everheim_magic_pts"] = "T_Scroll:460"; Eq("前の決まりで230発の人は、もう習得済み", Is("T_Scroll"), true);
        Learn("T_Scroll", 0f); Learn("T_Fire", 0f);
        var vs = ((System.Collections.IDictionary)G(mc, "ScrollCache"))["T_Scroll"]; Cast(wood, (ItemDrop.ItemData)vs); Eq("枠の仮の巻物では点が入らない", points.Invoke(null, new object[]{ p, "T_Scroll" }), 0f);
      } finally { Player.m_localPlayer = was; }
    });

    Section("F 押す・溜める・離す（本物の PlayerAttackInput → StartAttack）", () => {
      fBare.SetValue(null, bare); Player.m_localPlayer = p;
      try {
        foreach (var n in new[]{ "InPlaceMode", "InAttack", "InDodge", "IsKnockedBack", "InMinorAction", "IsAttached", "HaveQueuedChain", "IsReloadActionQueued" }) Pre(typeof(Player), n, "FlowFalse");
        foreach (var n in new[]{ "CanMove" }) Pre(typeof(Player), n, "FlowTrue");
        Pre(typeof(Player), "HaveStamina", "FlowTrue"); Pre(typeof(Player), "HaveEitr", "FlowTrue"); Pre(typeof(Player), "TryUseEitr", "FlowTrue");
        foreach (var n in new[]{ "UseStamina", "UseEitr", "ClearActionQueue", "SetWeaponLoaded" }) Pre(typeof(Player), n, "FlowSkip");
        Pre(typeof(Player), "QueueReloadAction", "FlowReload");
        Pre(typeof(Player), "GetEquipmentAttackStaminaModifier", "FlowZero"); Pre(typeof(SEMan), "ModifyAttackStaminaUsage", "FlowSkip");
        Pre(typeof(ZSyncAnimation), "SetBool", "FlowSkip", new[]{ typeof(string), typeof(bool) }); Pre(typeof(ZSyncAnimation), "SetFloat", "FlowSkip", new[]{ typeof(string), typeof(float) });
        h.Patch(AccessTools.PropertyGetter(typeof(UnityEngine.Component), "transform"), prefix: new HarmonyMethod(Hp("FlowTransform")));
        Pre(typeof(EffectList), "Create", "FlowSkip");
        Pre(T("MagicTuning"), "CastSpeed", "FlowOne"); Pre(T("ScrollCast"), "Bare", "FlowBare");
        h.Patch(AccessTools.Method(typeof(Player), "UpdateAttackBowDraw"), transpiler: new HarmonyMethod(Hp("FlowDt")));
        h.Patch(AccessTools.Method(typeof(Attack), "Start"), prefix: new HarmonyMethod(Hp("FlowAttackStart")) { priority = Priority.Last });
        var input = AccessTools.Method(typeof(Player), "PlayerAttackInput"); var inval = mc.GetMethod("InvalidateCurrent", SF); var fScope = mc.GetField("ScopeWeapon", SF); var setScope = dual.GetMethod("SetScope", SF);
        var ratioOf = T("ChargeRatio").GetMethod("Of", SF);
        bool leak = false;
        // こま送り: 押したまま hold こま → 離して3こま。戻り値は「押している間に撃った数」
        int Press(int hold){
          _flowShots.Clear(); _flowReloads = 0; leak = false; fDraw.SetValue(p, 0f); SetP(typeof(Humanoid), "m_currentAttack", null); SetP(typeof(Player), "m_queuedAttackTimer", 0f); SetP(typeof(Player), "m_queuedSecondAttackTimer", 0f);
          void Frame(bool down, bool first){ fAtk.SetValue(p, first); fHold.SetValue(p, down); inval.Invoke(null, null); input.Invoke(p, new object[]{ 0.02f }); if (fScope.GetValue(null) != null) leak = true; }
          for (int i = 0; i < hold; i++) Frame(true, i == 0);
          int during = _flowShots.Count;
          for (int i = 0; i < 3; i++) Frame(false, false);
          return during;
        }
        void Hand(ItemDrop.ItemData r) => SetP(typeof(Humanoid), "m_rightItem", r);
        string IdOf(Shot s){ var sp = mc.GetMethod("SpellOfVirtual", SF).Invoke(null, new object[]{ s.W }); if (sp == null) return null; var i = sp.GetType().GetField("Info").GetValue(sp); return (string)i.GetType().GetField("Id").GetValue(i); }
        foreach (var id in ids) Learn(id, need);
        foreach (var hand in new[]{ ("素手", (ItemDrop.ItemData)null), ("溜めの杖", wood), ("連射の杖", ice), ("装填の杖", bolt) })
        foreach (var right in new[]{ false, true })
        foreach (var id in ids){
          if ((hand.Item2 == ice && id == "T_Ice") || (hand.Item2 == bolt && id == "T_Bolt")) continue;   // 手の杖そのもの: 今までどおり普通に撃つ
          Hand(hand.Item2); p.m_customData["everheim_magic_active"] = right ? "" : id; p.m_customData["everheim_magic_active2"] = right ? id : "";
          setScope.Invoke(null, new object[]{ right });
          string w = $"{hand.Item1}・{(right ? "右" : "左")}の枠・{id}";
          int during = Press(60);                                              // 1.2秒押して離す
          Eq(w + " 押している間は撃たない", during, 0); Eq(w + " 離したら1発", _flowShots.Count, 1); Eq(w + " 仮の品が残らない", leak, false); Eq(w + " 装填を始めない", _flowReloads, 0);
          if (_flowShots.Count != 1) { setScope.Invoke(null, new object[]{ false }); continue; }
          var s = _flowShots[0];
          if (id != "T_Scroll") Eq(w + " 選んだ魔法が出る", IdOf(s), id);
          else Eq(w + " 巻物を込められる品で撃つ", s.W.m_shared.m_ammoType, "$ammo_spells");
          Eq(w + " 溜めの攻撃になる（②の割合が掛かる）", s.Draw && ratioOf.Invoke(null, new object[]{ s.A }) != null, true);
          Eq(w + " 1.2秒では溜め切らない", s.Pct > 0.05f && s.Pct < 1f, true);
          Eq(w + " 連射・装填の印を外す", s.Loop || s.Reload, false);
          float half = s.Pct; Press(500);                                      // 10秒
          Eq(w + " 10秒なら溜め切り", _flowShots.Count == 1 ? _flowShots[0].Pct : -1f, 1f);
          Press(30); Eq(w + " 半分の時間なら割合も半分", _flowShots.Count == 1 && Math.Abs(_flowShots[0].Pct - half / 2f) < 0.01f, true);
          setScope.Invoke(null, new object[]{ false });
        }
        p.m_customData["everheim_magic_active2"] = "";
        // 負の対照
        Hand(null); p.m_customData["everheim_magic_active"] = "";
        Eq("枠が空の素手は、押した瞬間に殴る", Press(1) >= 1 && ReferenceEquals(_flowShots[0].W, fist), true);
        p.m_customData["everheim_magic_active"] = "T_Ice"; Hand(sword);
        Eq("剣を持っていると、枠の魔法は出ない", Press(1) >= 1 && ReferenceEquals(_flowShots[0].W, sword), true);
        Hand(null); p.m_customData["everheim_magic_pts"] = ""; p.m_customData["everheim_magic_active"] = "T_Ice";
        Eq("未習得は、素手の枠から出ない（殴り）", Press(1) >= 1 && ReferenceEquals(_flowShots[0].W, fist), true);
      } finally { Player.m_localPlayer = was; fBare.SetValue(null, bareWas); foreach (var id in ids){ byId.Remove(id); } setNull(); }
      void setNull(){ foreach (var it in new[]{ fire, ice, bolt, scr }) byShared.Remove(it.m_shared); }
    });
  }
}
