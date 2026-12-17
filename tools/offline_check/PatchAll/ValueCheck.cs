// 値の試験: 差し込みを全部当てた後に、ゲームの本物の計算を呼んで値を測る。
// 例として ModeSwitch（境界銀のクレイモアの 斬特化／霊特化）が ItemData.GetDamage に足す値を、cfg の値と突き合わせる。
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  // Unity の名前（UnityEngine.Object.name）は icall なので、試験用の名前を前置きで返す
  static readonly ConditionalWeakTable<UnityEngine.Object, string> Names = new ConditionalWeakTable<UnityEngine.Object, string>();
  static bool NamePrefix(UnityEngine.Object __instance, ref string __result){
    if (__instance != null && Names.TryGetValue(__instance, out var n)){ __result = n; return false; }
    return true;
  }
  public static T Fake<T>(string name) where T : UnityEngine.Object {
    var o = (T)FormatterServices.GetUninitializedObject(typeof(T)); Names.Add(o, name);
    // Unity の == は内部ポインタが 0 なら null と見なす。0 でない値を入れて「生きている物」に見せる（中身は触らせない）
    AccessTools.Field(typeof(UnityEngine.Object), "m_CachedPtr").SetValue(o, (IntPtr)1);
    return o;
  }

  /// cfg を写しから読み、Plugin.Awake が呼ぶ static Bind(ConfigFile) を同じ順に呼ぶ（Awake の IL から拾う。全部呼ぶと親子で二重になる）。
  public static ConfigFile Cfg;
  public static void BindAll(Type[] types, string cfgCopy){
    // ConfigFile の静的初期化が BepInEx.cfg を Paths の下に作るので、Paths を写しの置き場へ向ける（本物の BepInEx に触らない）
    var root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(cfgCopy)), "bepinex_root");
    Directory.CreateDirectory(Path.Combine(root, "BepInEx", "config"));
    var set = typeof(BepInEx.Paths).GetMethods(BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic).First(m => m.Name == "SetExecutablePath");
    var ps = set.GetParameters(); var args = new object[ps.Length];
    for (int i = 0; i < ps.Length; i++) args[i] = ps[i].Name.ToLowerInvariant().Contains("root") ? Path.Combine(root, "BepInEx") : (i == 0 ? Path.Combine(root, "valheim.exe") : (ps[i].HasDefaultValue ? ps[i].DefaultValue : null));
    set.Invoke(null, args);
    var cf = Cfg = new ConfigFile(cfgCopy, false) { SaveOnConfigSet = false };  // Bind のたびに 7000 行を書き直すと 20 秒かかる
    int ok = 0, ng = 0;
    var plugin = types.First(t => t.FullName == "Everheim.Plugin");
    var binds = PatchProcessor.GetOriginalInstructions(AccessTools.Method(plugin, "Awake"))
      .Select(ci => ci.operand as MethodInfo)
      .Where(m => m != null && m.IsStatic && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(ConfigFile))
      .Distinct().ToList();
    foreach (var m in binds){
      try { m.Invoke(null, new object[]{ cf }); ok++; }
      catch (Exception e){ ng++; var x = e.InnerException ?? e; System.Console.WriteLine("BIND NG " + m.DeclaringType.FullName + "." + m.Name + ": " + x.GetType().Name + ": " + x.Message.Split('\n')[0]); }
    }
    System.Console.WriteLine($"config bind OK={ok} NG={ng}");
    // 読まれていない設定キー（2026-11-23・候補 E）: cfg にあるのに、Awake が呼ぶ Bind のどれも Bind しなかったキー。
    // Plugin.Awake の中で直に Config.Bind するもの・後から Bind するものもここに入る（tools/checks/check_cfg_orphans.py が dll の文字列で仕分ける）
    try {
      var t = typeof(ConfigFile);
      var pi = t.GetProperty("OrphanedEntries", BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);
      var fi = pi == null ? t.GetField("<OrphanedEntries>k__BackingField", BindingFlags.Instance|BindingFlags.NonPublic) : null;
      var orphans = (pi != null ? pi.GetValue(cf, null) : fi?.GetValue(cf)) as System.Collections.IDictionary;
      if (orphans == null) System.Console.WriteLine("config orphans: OrphanedEntries が読めない");
      else {
        System.Console.WriteLine($"config orphans={orphans.Count}");
        if (Environment.GetEnvironmentVariable("OFFLINE_ORPHANS") == "1")
          foreach (var k in orphans.Keys){ var d = (ConfigDefinition)k; System.Console.WriteLine("ORPHAN\t" + d.Section + "\t" + d.Key); }
      }
    } catch (Exception e){ System.Console.WriteLine("config orphans: " + e.GetType().Name + ": " + e.Message); }
  }

  static int pass, fail;
  static void Expect(string what, float got, float want){
    bool ok = Math.Abs(got - want) < 0.001f; if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + what + $": got {got} want {want}");
  }

  public static int Run(Harmony h, Assembly everheim){
    h.Patch(AccessTools.PropertyGetter(typeof(UnityEngine.Object), "name"), prefix: new HarmonyMethod(typeof(ValueCheck), nameof(NamePrefix)));
    var g = (Game)FormatterServices.GetUninitializedObject(typeof(Game));
    AccessTools.Field(typeof(Game), "<instance>k__BackingField").SetValue(null, g);

    var cfg = everheim.GetType("Everheim.ModeSwitchConfig");
    float Cfg(string field, int t, int mode){
      var arr = (Array)cfg.GetField(field, BindingFlags.Static|BindingFlags.Public).GetValue(null);
      return ((ConfigEntry<float>)arr.GetValue(t, mode)).Value;
    }
    var it = new ItemDrop.ItemData();
    it.m_shared = new ItemDrop.ItemData.SharedData { m_name = "BWA_Claymore" };
    it.m_shared.m_damages.m_slash = 150; it.m_shared.m_damages.m_spirit = 60;
    it.m_quality = 1;
    it.m_dropPrefab = Fake<UnityEngine.GameObject>("BWA_Claymore");
    it.m_customData = new Dictionary<string, string>();

    var d0 = it.GetDamage(1, 0f);
    Expect("ModeSwitch 通常 slash", d0.m_slash, 150); Expect("ModeSwitch 通常 spirit", d0.m_spirit, 60);
    it.m_customData["evar_mode"] = "1";
    var d1 = it.GetDamage(1, 0f);
    Expect("ModeSwitch 斬特化 slash", d1.m_slash, Math.Max(0, 150 + Cfg("Slash", 0, 1)));
    Expect("ModeSwitch 斬特化 spirit", d1.m_spirit, Math.Max(0, 60 + Cfg("Spirit", 0, 1)));
    it.m_customData["evar_mode"] = "2";
    var d2 = it.GetDamage(1, 0f);
    Expect("ModeSwitch 霊特化 slash", d2.m_slash, Math.Max(0, 150 + Cfg("Slash", 0, 2)));
    Expect("ModeSwitch 霊特化 spirit", d2.m_spirit, Math.Max(0, 60 + Cfg("Spirit", 0, 2)));
    // 対象外の武器には足さない
    it.m_dropPrefab = Fake<UnityEngine.GameObject>("SwordIron");
    var d3 = it.GetDamage(1, 0f);
    Expect("ModeSwitch 対象外 slash", d3.m_slash, 150);
    ExtraSlotsDrag(everheim);
    MappingTrail(everheim);
    MagicNamesCheck(everheim);
    ShaderFixCheck(everheim);
    GachaIdentify(everheim);
    MagicAxesCheck(everheim);
    CharGuardCheck(everheim);
    DeepLayoutCheck(everheim);
    DungeonNeighbor(everheim);
    DeepEdgePeer(everheim);
    DeepFreezeRule(everheim);
    DeepRestRule(everheim);
    DeepCullRule(everheim);
    UnstuckBackRule(everheim);
    DeepRefreshRule(everheim);
    DungeonObbRule(everheim);
    DungeonSpawnCapRule(everheim);
    DeepThrowCountRule(everheim);
    DeepUnloadRule(everheim);
    DungeonLogicCheck(everheim);
    DungeonPatchMapCheck(everheim);
    DungeonPerDungeonCheck(everheim);
    DungeonGaugeCheck(everheim);
    MagicGuardCheck(everheim);
    DualSpellCheck(everheim);
    ScopeOrderCheck(everheim);
    SkillCheckStepCheck(everheim);
    ChestTrapLureCheck(everheim);
    SpellCastCheck(everheim);
    MagicPowerCheck(everheim);
    ChargeRatioCheck(everheim);
    SecondarySpellCheck(everheim);
    ScrollCastCheck(everheim);
    BareCastCheck(everheim);
    MagicCastRuleCheck(h, everheim);
    FrenzyTempoCheck(everheim);
    ProfileGuardCheck(everheim);
    LoaderKickCheck(everheim);
    SpawnBoostCheck(everheim);
    BlackBearCheck(everheim);
    MagicWheelCheck(everheim);
    MagicDefenseCheck(everheim);
    ResistSumCheck(everheim);
    EquippedGuardCheck(everheim);
    MoveDescCheck(everheim);
    ChestKeepCheck(everheim);
    DungeonEndCapCheck(everheim);
    RestartPopupCheck(everheim);
    StallWatchCheck(everheim);
    SummonRuleCheck(everheim);
    MotionTraceCheck(everheim);
    StationFloorCheck(everheim);
    TombReachCheck(everheim);
    PoseFightCheck(everheim);
    LocKeyEndCheck(everheim);
    DungeonRoomDataCheck(everheim);
    DungeonMarkerCameraCheck(everheim);
    PatchNotesCheck(everheim);
    DvergrWantedCheck(everheim);
    BlinkStrikeCheck(everheim);
    BountyRulesCheck(everheim);
    MajesticCapCheck(everheim);
    CastsLeftCheck(everheim);
    BoxShareCheck(everheim);
    ModerRaidRuleCheck(everheim);
    DragonEggStockCheck(everheim);
    FarmCropCheck(everheim);
    BossMatchCheck(everheim);
    StagedNoticeCheck(everheim);
    AncientSeedCheck(everheim);
    MagicCastFlowCheck(h, everheim);   // 体の状態を固定する差し替えを当てるので最後に流す
    // バニラの振る舞いの前提の試験（2026-11-27）。知らせるだけ: 値の PASS・FAIL と終了コードには入れない（敵対性評価で指摘を片づけるまで・[V-766追記]）
    var vc = VanillaContract.Run();
    System.Console.WriteLine($"vanilla contract PASS={vc.pass} FAIL={vc.fail}（知らせるだけ・終了コードに入れない）");
    System.Console.WriteLine($"value PASS={pass} FAIL={fail}");
    return fail;
  }
}
