// 値の試験 ChargeRatioCheck（足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection;
using System.Runtime.CompilerServices; using System.Runtime.Serialization; using BepInEx.Configuration; using HarmonyLib;
static partial class ValueCheck {
  /// 溜めの割合（dev/Everheim/Magic/ChargeRatio.cs・2026-11-30 作者「最大貯めまでしないと威力が弱くなるのが反映されていない魔法がある。全件洗い出して。」
  /// 「最大まで貯めないと、狙ったところに飛ばないようにしよう。弓と同じ仕組みを採用しよう。」「ための時間が思ったより短い。」）。
  /// ①攻撃の魔法の全件 × 割合 0.1・0.5・1.0: 主の弾も、弾の側（爆発・子・孫・Setup の来ない範囲）も、満額 × 割合にちょうど1回なる。
  ///   品と攻撃はゲームの本物の型（Attack・HitData・Projectile・Aoe の器）で、Everheim の本物の関数（Engage・OnModifyDamage・Born・BeforeSetup・AfterSetup）を通す。
  ///   ゲーム本体が掛ける所（m_bowDraw のとき num6 *= 割合）だけ、Attack.FireProjectileBurst を逆コンパイルして写した。
  /// ②散りと速さ: 弓の式（Lerp(20, 元, √割合)・Lerp(2, 元, 割合)）と同じ。MagicPlugin が散りの Min を 0 にした後でも。
  /// ③落ちる分の見込み: 溜め切ったときだけ（溜めの無い撃ち方は今までどおり）。
  /// ④攻撃の魔法の基本の詠唱が全件 4秒以上。⑤中ボタンの溜めの状態。負の対照は、判断の行を壊して落ちるのを見る（試験の外で行う）。
  /// OFFLINE_CHARGE_TABLE=<パス> で件ごとの表を書く。
  static void ChargeRatioCheck(Assembly ev){
    var cr = ev.GetType("Everheim.ChargeRatio"); var ru = ev.GetType("Everheim.ChargeRatioRule");
    if (cr == null || ru == null){ fail++; System.Console.WriteLine("FAIL ChargeRatio: 型が見つからない"); return; }
    MethodInfo M(Type t, string n){ var m = AccessTools.Method(t, n); if (m == null) throw new Exception(t.Name + "." + n + " が見つからない"); return m; }
    int bad = 0, cases = 0;
    void Bad(string s){ bad++; if (bad <= 12) System.Console.WriteLine("FAIL ChargeRatio " + s); }
    var fCtx = AccessTools.Field(cr, "Ctx");
    object R(string n, params object[] a) => M(ru, n).Invoke(null, a);
    object C(string n, params object[] a) => M(cr, n).Invoke(null, a);
    Attack NewAttack() => (Attack)FormatterServices.GetUninitializedObject(typeof(Attack));
    HitData.DamageTypes D(float v) => new HitData.DamageTypes { m_fire = v };
    var fDmgP = AccessTools.Field(typeof(Projectile), "m_damage"); var fDmgA = AccessTools.Field(typeof(Aoe), "m_damage");
    float Dmg(object c) => ((HitData.DamageTypes)(c is Aoe ? fDmgA : fDmgP).GetValue(c)).m_fire;
    void SetDmg(object c, float v) => (c is Aoe ? fDmgA : fDmgP).SetValue(c, D(v));
    void Ctx(float v) => fCtx.SetValue(null, v);
    float TagOf(object c) => (float)C("TagOf", c);

    // 主の弾・範囲の攻撃: 満額 full を割合 p で撃ったときの HitData
    HitData Shoot(float full, float p, bool loop, bool reload, bool slot, Attack.AttackType type, out Attack a){
      a = NewAttack(); a.m_attackType = type; a.m_loopingAttack = loop; a.m_requiresReload = reload; a.m_burstInterval = 0.2f; a.m_projectileBursts = loop ? 999 : 1;
      C("Engage", a, p, slot);
      var h = new HitData(); h.m_damage = D(full);
      if (type == Attack.AttackType.Projectile && a.m_bowDraw) h.m_damage.Modify(p);   // 本体: num6 *= m_attackDrawPercentage → ModifyDamage(hitData, num6)
      C("OnModifyDamage", a, h);
      return h;
    }
    // 子: 生まれて（Awake）→ Setup。own＝prefab の値・band＝MagicPower が入れ直す割合（0 なら入れ直さない）
    object Child(Type t, float own, float band, HitData hit, bool inherits, bool setup, float ctx){
      var c = FormatterServices.GetUninitializedObject(t);
      SetDmg(c, own);
      Ctx(ctx); C("Born", c);
      if (setup){
        C("BeforeSetup", c, hit);
        if (inherits) SetDmg(c, hit.m_damage.m_fire);       // 本体の Setup: m_damage = hitData.m_damage
        else if (band > 0f) SetDmg(c, own * band);           // MagicPower: 元の値 × 帯の割合を入れ直す
        C("AfterSetup", c, inherits);
      }
      Ctx(-1f);
      return c;
    }

    var table = new List<string>{ "ID\t漏れ\t主の満額\t主0.1\t主0.5\t主1.0\t弾の側の満額\t側0.1\t側0.5\t側1.0" };
    int leaks = 0; float minSec = 999f; string minId = ""; int attackRows = 0;
    try {
      var tPow = ev.GetType("Everheim.MagicPowerMath"); var tCfg = ev.GetType("Everheim.MagicPowerConfig");
      float floor = (float)AccessTools.Property(tCfg, "CastMinNow").GetValue(null), ceil = (float)AccessTools.Property(tCfg, "CastMaxNow").GetValue(null), exp = (float)AccessTools.Property(tCfg, "CastExpNow").GetValue(null);
      var ps = M(tPow, "PowerSeconds");
      foreach (var line in ChargeRatioRows.Split(new[]{'\n','\r'}, StringSplitOptions.RemoveEmptyEntries)){
        var k = line.Split('|'); var ci = System.Globalization.CultureInfo.InvariantCulture;
        string id = k[0], leak = k[1]; float item = float.Parse(k[2], ci), child = float.Parse(k[3], ci), single = float.Parse(k[4], ci), cap = float.Parse(k[5], ci); bool loop = k[6] == "1";
        if (leak != "-") leaks++;
        bool slot = leak.Contains("A") || leak.Contains("B");
        var mains = new List<float>(); var sides = new List<float>();
        foreach (float p in new[]{0.1f, 0.5f, 1f}){
          cases++;
          var h = Shoot(item, p, loop, leak.Contains("B") && !loop, slot, Attack.AttackType.Projectile, out Attack a);
          mains.Add(h.m_damage.m_fire);
          if (Math.Abs(h.m_damage.m_fire - item * p) > 1e-3) Bad($"{id} 主の弾 割合 {p}: {h.m_damage.m_fire}（見本 {item * p}）");
          if (!a.m_bowDraw || (slot && (a.m_loopingAttack || a.m_requiresReload))) Bad($"{id} 枠から撃つ写しが溜めの攻撃になっていない");
          // 振り・範囲の攻撃（本体は m_bowDraw でも割合を掛けない）
          foreach (var ty in new[]{ Attack.AttackType.Horizontal, Attack.AttackType.Area }){
            var h2 = Shoot(item, p, false, false, slot, ty, out _);
            if (Math.Abs(h2.m_damage.m_fire - item * p) > 1e-3) Bad($"{id} {ty} 割合 {p}: {h2.m_damage.m_fire}（見本 {item * p}）");
          }
          float own = child > 0f ? child : 37f;
          foreach (var t in new[]{ typeof(Aoe), typeof(Projectile) }) foreach (float band in new[]{ 0f, 0.6f, 1.7f }){
            cases++;
            float full = band > 0f ? own * band : own;
            void Want(string what, object c, float want){ if (Math.Abs(Dmg(c) - want) > 1e-3) Bad($"{id} {t.Name} {what} 割合 {p} 帯 {band}: {Dmg(c)}（見本 {want}）"); }
            var c1 = Child(t, own, band, null, false, true, p);                                        // 当たって出る子・爆発（受け継がない）
            Want("子", c1, full * p);
            var c2 = Child(t, own, band, h, false, true, -1f);                                          // 離れて Setup（SecondaryAttacks のセンチネル）: 印は HitData から
            Want("HitData の印", c2, full * p);
            var clone = h.Clone();                                                                       // HitData の写し（SecondaryAttacks の貼り付け爆弾）
            Want("写した HitData", Child(t, own, band, clone, false, true, -1f), full * p);
            Want("受け継ぐ子", Child(t, own, band, h, true, true, p), item * p);                         // 二重に掛からない
            if (band == 0f) Want("Setup の来ない子", Child(t, own, 0f, null, false, false, p), own * p);
            float tag = TagOf(c1);                                                                       // 孫: 親の印の割合で生まれる
            Want("孫", Child(t, own, band, null, false, true, tag), full * p);
            C("BeforeSetup", c1, null); if (band > 0f) SetDmg(c1, full); C("AfterSetup", c1, false);     // Setup が2回来ても1回ぶん
            Want("2回目の Setup", c1, full * p);
            Want("溜めの無い攻撃の子", Child(t, own, band, null, false, true, -1f), full);
            if (t == typeof(Aoe) && band == 0f) sides.Add(child > 0f ? Dmg(Child(t, child, 0f, null, false, true, p)) : 0f);
          }
        }
        table.Add(string.Join("\t", new[]{ id, leak, item.ToString("0.#"), mains[0].ToString("0.##"), mains[1].ToString("0.##"), mains[2].ToString("0.##"), child.ToString("0.#"), sides[0].ToString("0.##"), sides[1].ToString("0.##"), sides[2].ToString("0.##") }));
        if (cap > 0f){
          attackRows++; cases++;
          float s = Convert.ToSingle(ps.Invoke(null, new object[]{ single / cap, 4f, exp, floor, ceil }));
          if (s < minSec){ minSec = s; minId = id; }
          if (s < 4f - 1e-4 || s > 8f + 1e-4) Bad($"{id} 詠唱の基本 {s:0.00}秒（4〜8秒のはず）");
        }
      }
      if (leaks != 73) Bad($"漏れの件数 {leaks}（設計の表は 73）");

      // ② 散りと速さ（弓の式を手で写した見本）
      var fa = AccessTools.Field(ev.GetType("Everheim.MagicCast"), "AttackAmmo").GetValue(null);
      foreach (float vel in new[]{ 0f, 1f, 10f, 20f, 35f, 60f }) foreach (float acc in new[]{ 0f, 1f, 5f, 30f }) foreach (float p in new[]{ 0.1f, 0.5f, 0.9f, 1f }){
        cases++;
        var a = NewAttack(); a.m_projectileVel = vel; a.m_projectileAccuracy = acc; a.m_projectileVelMin = 999f; a.m_projectileAccuracyMin = 0f;   // MagicPlugin が散りの Min を ×0 にした形
        C("Engage", a, p, false); C("OnBurst", a);
        double wantV = Lerp(Math.Min(2, vel), vel, p), wantA = Lerp(Math.Max(20, acc), acc, Math.Sqrt(p));
        double gotV = Lerp(a.m_projectileVelMin, a.m_projectileVel, p), gotA = Lerp(a.m_projectileAccuracyMin, a.m_projectileAccuracy, Math.Sqrt(p));
        if (Math.Abs(gotV - wantV) > 1e-3 || Math.Abs(gotA - wantA) > 1e-3) Bad($"弓の式 速さ {vel} 散り {acc} 割合 {p}: 速さ {gotV:0.00}（見本 {wantV:0.00}）散り {gotA:0.00}（見本 {wantA:0.00}）");
        // 込めた弾がある杖（本体は Min どうしを足す）
        float av = 6f, avMin = 2f, ac = 3f, acMin = 20f;
        double gv = Lerp(Convert.ToSingle(R("VelMin", vel + av, avMin, 2f)) + avMin, vel + av, p), ga = Lerp(Convert.ToSingle(R("AccMin", acc + ac, acMin, 20f)) + acMin, acc + ac, Math.Sqrt(p));
        if (Math.Abs(gv - Lerp(Math.Min(2, vel + av), vel + av, p)) > 1e-3 || Math.Abs(ga - Lerp(Math.Max(20, acc + ac), acc + ac, Math.Sqrt(p))) > 1e-3) Bad($"弓の式（弾あり） 速さ {vel} 散り {acc} 割合 {p}: {gv:0.00} / {ga:0.00}");
      }
      // 溜めの無い攻撃の Min は触らない
      { var a = NewAttack(); a.m_projectileVelMin = 7f; a.m_projectileAccuracyMin = 9f; C("OnBurst", a); if (a.m_projectileVelMin != 7f || a.m_projectileAccuracyMin != 9f) Bad("溜めの無い攻撃の Min を触った"); }
      // ③ 落ちる分の見込み
      foreach (var x in new (bool, float, bool)[]{ (true, 0.1f, false), (true, 0.5f, false), (true, 0.999f, false), (true, 1f, true), (false, 0f, true) }){
        cases++; if ((bool)R("Ballistic", x.Item1, x.Item2) != x.Item3) Bad($"見込み 溜め={x.Item1} 割合={x.Item2}（見本 {x.Item3}）");
      }
      // 始まりの判断
      foreach (bool on in new[]{false,true}) foreach (bool lo in new[]{false,true}) foreach (bool mg in new[]{false,true}) foreach (float dt in new[]{-1f,0f,0.02f,3f}){
        cases++; bool want = on && lo && mg && dt > 0f; if ((bool)R("IsChargedStart", on, lo, mg, dt) != want) Bad($"溜めて始まったか {on} {lo} {mg} {dt}");
      }
      // 連射を枠から: 1秒ぶん
      foreach (var x in new (float, int)[]{ (0.2f, 5), (0.25f, 4), (1f, 1), (0f, 1), (2f, 1) }){ cases++; if ((int)R("LoopBursts", x.Item1) != x.Item2) Bad($"連射の1秒ぶん 間隔 {x.Item1} → {R("LoopBursts", x.Item1)}（見本 {x.Item2}）"); }
      // ⑤ 中ボタン: (設定, 溜められる, 中, 左, 前, 溜めの時間, 攻撃の最中) → 次（0 なし・1 溜め・2 離した）
      foreach (var x in new (bool,bool,bool,bool,int,float,bool,int,string)[]{
        (true,true,true,false,0,0f,false,1,"押した"), (true,true,true,false,1,0f,false,1,"押し続け（溜め始め）"), (true,true,true,false,1,1.2f,false,1,"押し続け"), (true,true,false,false,1,1.2f,false,2,"離した"),
        (true,true,false,false,2,1.2f,false,2,"撃つまで"), (true,true,true,false,2,1.2f,false,2,"離した後の押し直しは待つ"), (true,true,false,false,2,0f,true,0,"撃った"), (true,true,true,false,1,-1f,false,0,"ガードで切れた"),
        (true,true,false,false,1,0f,false,0,"溜める前に離した"), (true,true,true,true,0,0f,false,0,"左も押している"), (true,true,true,false,0,-1f,false,0,"離すまで溜めない"), (true,true,true,false,0,0f,true,0,"攻撃の最中"),
        (true,false,true,false,0,0f,false,0,"溜められない副次"), (true,false,true,false,1,1f,false,0,"途中で持ち替えた"), (false,true,true,false,0,0f,false,0,"切ってある") }){
        cases++; int got = (int)R("Mid", x.Item1, x.Item2, x.Item3, x.Item4, x.Item5, x.Item6, x.Item7);
        if (got != x.Item8) Bad($"中ボタン {x.Item9}: {got}（見本 {x.Item8}）");
      }
      // 文字で引く名前
      foreach (var n in new (Type, string)[]{ (typeof(Projectile), "SpawnOnHit"), (typeof(Projectile), "Awake"), (typeof(Aoe), "Awake"), (typeof(Aoe), "OnHit"), (typeof(Attack), "FireProjectileBurst"), (typeof(Attack), "ModifyDamage"), (typeof(SpawnAbility), "Spawn") }){
        cases++; if (AccessTools.Method(n.Item1, n.Item2) == null) Bad($"名前 {n.Item1.Name}.{n.Item2} が無い");
      }
      { cases++; var mn = AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(SpawnAbility), "Spawn")); if (mn == null || AccessTools.Field(mn.DeclaringType, "<>4__this") == null) Bad("SpawnAbility.Spawn の <>4__this が引けない"); }
    } catch (Exception e){ var x = e.InnerException ?? e; Bad("落ちた: " + x.GetType().Name + ": " + x.Message + " " + x.StackTrace); }
    finally { Ctx(-1f); }
    string path = Environment.GetEnvironmentVariable("OFFLINE_CHARGE_TABLE");
    if (!string.IsNullOrEmpty(path)) File.WriteAllText(path, string.Join("\n", table) + "\n");
    bool ok = bad == 0;
    if (ok) pass++; else fail++;
    System.Console.WriteLine((ok ? "PASS " : "FAIL ") + $"ChargeRatio 溜めの割合: 攻撃の魔法 {table.Count - 1} 件（漏れ {leaks}）・{cases} 通り・食い違い {bad}・詠唱の最小 {minSec:0.00}秒（{minId}・{attackRows} 件）");
  }
  static double Lerp(double a, double b, double t) => a + (b - a) * Math.Max(0, Math.Min(1, t));
}
