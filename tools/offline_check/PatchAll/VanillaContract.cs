// バニラの振る舞いの特性の試験（2026-11-27・DECISIONS を「バニラの振る舞いの特性の試験」で Grep）。
// Everheim と試験の道具が「相手はこう振る舞う」と前提にしている所を、ゲーム同梱の Mono の上で本物を呼んで1件ずつ固定する。
// 期待値は一次の実物（assembly_valheim・0Harmony を ilspycmd で読んだ）から書く。実装の出力を写さない。
// 版が上がって前提が崩れたら FAIL になる（そのとき直すのは、前提に頼っている Everheim と試験の道具の側）。
// 負の対照: OFFLINE_CONTRACT_INVERT=1 で各試験の期待を逆にすると、全部 FAIL になる（試験が飾りでないことの確かめ）。
using System; using System.Collections.Generic; using System.Linq; using System.Reflection; using System.Runtime.CompilerServices; using HarmonyLib;

public static class ContractTarget {
  public static readonly List<string> Log = new List<string>();
  [MethodImpl(MethodImplOptions.NoInlining)] public static int Run(){ Log.Add("body"); return 1; }
}

static class VanillaContract {
  static int pass, fail;
  static readonly bool Invert = Environment.GetEnvironmentVariable("OFFLINE_CONTRACT_INVERT") == "1";

  static void Check(string what, bool holds, string detail){
    bool ok = Invert ? !holds : holds;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + "VanillaContract " + what + "：" + detail + (Invert ? "（期待を逆にした回）" : ""));
  }

  // 他人の mod（run.py --others が "offline.other.<mod>" の id で当てる）が差し込んだメソッドは、偽の環境で他人の差し込みが動くので
  // バニラの振る舞いとして数えない。誰が当てているかを SKIP に出す（バニラの前提は --others なしの回で見る・2026-11-27 に関所で NullReferenceException を見て足した）。
  static bool PatchedByOthers(MethodBase m, string what){
    var info = m == null ? null : Harmony.GetPatchInfo(m);
    var owners = info == null ? new List<string>() : info.Owners.Where(o => o.StartsWith("offline.other.")).Select(o => o.Substring("offline.other.".Length)).Distinct().ToList();
    if (owners.Count == 0) return false;
    System.Console.WriteLine("SKIP VanillaContract " + what + "：他人の mod が当てている（" + string.Join("・", owners) + "）。バニラの前提は run.py（--others なし）で見る");
    return true;
  }

  // Everheim 自身（PatchAll が "everheim.offline" の id で当てる）の差し込みが当たった状態で呼ぶので、純粋なバニラではない。
  // 何本当たっているかを出る行に書き足す（例: AddItem は MagicAccess・ReplaceBlacksmithing・ReplaceCooking が当てる・2026-11-27）
  static string EverheimNote(MethodBase m){
    var info = m == null ? null : Harmony.GetPatchInfo(m);
    if (info == null) return "（差し込み無しの状態）";
    int n(IEnumerable<Patch> ps) => ps.Count(p => p.owner == "everheim.offline");
    int pre = n(info.Prefixes), post = n(info.Postfixes), tr = n(info.Transpilers), fin = n(info.Finalizers);
    return pre + post + tr + fin == 0 ? "（Everheim の差し込み無しの状態）" : $"（Everheim の差し込みが当たった状態: 前置き {pre}・後置き {post}・Transpiler {tr}・後始末 {fin}）";
  }

  static ItemDrop.ItemData NewItem(string name, int stack){
    var it = new ItemDrop.ItemData();
    it.m_shared = new ItemDrop.ItemData.SharedData { m_name = name, m_maxStackSize = 20 };
    it.m_stack = stack; it.m_quality = 1;
    if (it.m_customData == null) it.m_customData = new Dictionary<string, string>();
    return it;
  }

  // ① Inventory の AddItem: x,y を取る形（非公開・MoveItemToThis が使う）は写し（Clone）を置いて元の個数を減らす。
  //   公開の AddItem(item, Vector2i) は同じ物をそのまま置く。
  //   V-743: ExtraSlots の probe が「置いた品＝渡した品」と思い込み、写しを見ずに判定して 12/4 で落ちた。
  static void AddItemCopies(){
    try {
      var inv = new Inventory("evh_contract", null, 4, 2);
      var it = NewItem("evh_contract_item", 5);
      var add5 = AccessTools.Method(typeof(Inventory), "AddItem", new[]{ typeof(ItemDrop.ItemData), typeof(int), typeof(int), typeof(int), typeof(bool) });
      if (add5 == null){ Check("AddItem(item,n,x,y) は写しを置く", false, "AddItem(ItemData,int,int,int,bool) が無い（版で形が変わった）"); }
      else if (!PatchedByOthers(add5, "AddItem(item,n,x,y) は写しを置く")){
        bool ok = (bool)add5.Invoke(inv, new object[]{ it, 3, 1, 0, false });
        var placed = inv.GetItemAt(1, 0);
        bool copy = ok && placed != null && !ReferenceEquals(placed, it) && placed.m_stack == 3 && it.m_stack == 2;
        Check("AddItem(item,n,x,y) は写しを置く", copy,
          $"置けた={ok} 置いた物は渡した物と{(placed == null ? "（無い）" : ReferenceEquals(placed, it) ? "同じ" : "別")}・置いた個数={placed?.m_stack}・元の残り={it.m_stack}" + EverheimNote(add5));
      }
    } catch (Exception e){ var x = e.InnerException ?? e; Check("AddItem(item,n,x,y) の試験", false, "例外 " + x.GetType().Name + ": " + x.Message); }
    try {
      var inv = new Inventory("evh_contract2", null, 4, 2);
      var addPos = typeof(Inventory).GetMethods().FirstOrDefault(m => m.Name == "AddItem" && m.GetParameters().Length == 2 && m.GetParameters()[1].ParameterType.Name == "Vector2i");
      if (addPos == null){ Check("AddItem(item, Vector2i) は同じ物を置く", false, "AddItem(ItemData, Vector2i) が無い（版で形が変わった）"); return; }
      if (PatchedByOthers(addPos, "AddItem(item, Vector2i) は同じ物を置く")) return;
      var it2 = NewItem("evh_contract_other", 1);
      var pos = Activator.CreateInstance(addPos.GetParameters()[1].ParameterType, 2, 0);
      addPos.Invoke(inv, new object[]{ it2, pos });
      bool same = ReferenceEquals(inv.GetItemAt(2, 0), it2);
      Check("AddItem(item, Vector2i) は同じ物を置く", same, "置いた物は渡した物と" + (same ? "同じ" : "別") + EverheimNote(addPos));
    } catch (Exception e){ var x = e.InnerException ?? e; Check("AddItem(item, Vector2i) の試験", false, "例外 " + x.GetType().Name + ": " + x.Message); }
  }

  // ② HarmonyX の後始末（Finalizer）は、前置き（Prefix）と同じ順＝優先度の高い順に走る（try/finally のような逆順ではない）。
  //   V-743: 魔法の仮の杖（MagicCast.ScopeWeapon）を後始末で戻す順を逆と思い込み、撃った後に仮の杖が手に残った（scroll_cast 20/8・dual_spell 10/7）。
  //   一次: BepInEx/core/0Harmony.dll の HarmonyManipulator.SortPatches・WriteFinalizerCalls（V-743 で逆コンパイルして読んだ）。
  static void PreHigh(){ ContractTarget.Log.Add("前A"); }
  static void PreLow(){ ContractTarget.Log.Add("前B"); }
  static void PostHigh(){ ContractTarget.Log.Add("後A"); }
  static void PostLow(){ ContractTarget.Log.Add("後B"); }
  static Exception FinHigh(Exception __exception){ ContractTarget.Log.Add("始末A"); return __exception; }
  static Exception FinLow(Exception __exception){ ContractTarget.Log.Add("始末B"); return __exception; }
  static void HarmonyOrder(){
    var h = new Harmony("evh.offline.contract");
    try {
      var run = AccessTools.Method(typeof(ContractTarget), nameof(ContractTarget.Run));
      HarmonyMethod M(string n, int pr) => new HarmonyMethod(AccessTools.Method(typeof(VanillaContract), n)) { priority = pr };
      // 当てる順を優先度と逆にする（低い方を先に当てる）: 順が「当てた順」ではなく「優先度」で決まることも同時に見る
      h.Patch(run, prefix: M(nameof(PreLow), Priority.Low), postfix: M(nameof(PostLow), Priority.Low), finalizer: M(nameof(FinLow), Priority.Low));
      h.Patch(run, prefix: M(nameof(PreHigh), Priority.High), postfix: M(nameof(PostHigh), Priority.High), finalizer: M(nameof(FinHigh), Priority.High));
      ContractTarget.Log.Clear();
      ContractTarget.Run();
      var seq = ContractTarget.Log.ToList();
      int Ix(string s) => seq.IndexOf(s);
      bool pre = Ix("前A") >= 0 && Ix("前A") < Ix("前B");
      bool fin = Ix("始末A") >= 0 && Ix("始末A") < Ix("始末B");
      bool post = Ix("後A") >= 0 && Ix("後A") < Ix("後B");
      Check("前置きは優先度の高い順（当てた順ではない）", pre, string.Join("→", seq));
      Check("後始末も前置きと同じ順（高い方が先・逆順ではない）", fin, string.Join("→", seq));
      Check("後置きも優先度の高い順", post, string.Join("→", seq));
    } catch (Exception e){ var x = e.InnerException ?? e; Check("Harmony の順の試験", false, "例外 " + x.GetType().Name + ": " + x.Message); }
    finally { try { h.UnpatchSelf(); } catch {} }
  }

  // ③ ZRpc.Serialize は知らない型を黙って書かない（例外も警告も出さない）。列挙型は int として書かれない（box した列挙は `is int` が偽）。
  //   なので「列挙を int の受け口へ送る」は、受け手が何も無い所から int を読む不具合になる（netcheck の「型が合わない」がこれを拾う根拠）。
  //   一次: assembly_valheim の ZRpc.Serialize（is int / is uint / … / is ISerializableParameter の並び・最後に else が無い）。
  static void SerializeEnum(){
    try {
      var p1 = new ZPackage(); ZRpc.Serialize(new object[]{ 7 }, ref p1);
      var p2 = new ZPackage(); ZRpc.Serialize(new object[]{ ZNet.ConnectionStatus.ErrorVersion }, ref p2);
      int intBytes = p1.Size(), enumBytes = p2.Size();
      Check("ZRpc.Serialize は int を4バイトで書く", intBytes == 4, $"int={intBytes} バイト");
      Check("ZRpc.Serialize は列挙を書かない（int の口へ送ると壊れる）", enumBytes == 0, $"ZNet.ConnectionStatus={enumBytes} バイト・(object)列挙 is int={(object)ZNet.ConnectionStatus.ErrorVersion is int}");
    } catch (Exception e){ var x = e.InnerException ?? e; Check("ZRpc.Serialize の試験", false, "例外 " + x.GetType().Name + ": " + x.Message); }
  }

  public static (int pass, int fail) Run(){
    AddItemCopies();
    HarmonyOrder();
    SerializeEnum();
    return (pass, fail);
  }
}
