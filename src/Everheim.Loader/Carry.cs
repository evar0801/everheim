using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using UnityEngine;

namespace Everheim.Loader
{
    /// <summary>
    /// 差し替えのとき、古いアセンブリの静的な値を新しいアセンブリへ引き継ぐ（ContentHost の手順6）。
    ///
    /// 決まり（理由は ContentHost の頭の注記）:
    ///   ・名前が同じ型の、名前が同じ静的フィールドだけを対象にする
    ///   ・古いアセンブリの型（Everheim の列挙・自作のクラス・それを入れたコレクション）は、名前で新しい型へ写し替える
    ///     （例: フェーダーの技の速さの表 Dictionary&lt;string, SpeedProfile&gt;）。写し替えられない物（部品・ScriptableObject・デリゲート）が
    ///     中にあれば、そのフィールドは見送る
    ///   ・デリゲート・リフレクションの手がかり・BepInEx の設定とログ・Harmony は引き継がない
    ///   ・新しい方の値を Awake が書き換えていなければ入れる（Awake の前に控えた値と比べる。控えが無い物だけ「既定のままなら入れる」）
    ///   ・名前が「登録の印」（…Patched・…Resolved・Tried・Found・init 等）のものは見送る（外したパッチを当て直させる）
    ///   ・古い部品を持っていたゲームオブジェクトを指す値は見送る
    ///   ・Everheim 側の [NoCarry] は見送り、[Carry] は既定でなくても上書きする
    /// </summary>
    internal static class StaticCarry
    {
        private const BindingFlags StaticFields = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        private const BindingFlags InstFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        /// <summary>
        /// 新しいアセンブリの静的な値を、Awake の前（型の初期化だけ済んだ時点）で控えたもの。
        /// 「Awake の後も既定のままなら入れる」だと、-1 などの印で始まる値（元の値の控え）を引き継げなかった（2026-11-14 の試験）。
        /// そこで「Awake が触っていなければ入れる」に変えた。
        /// </summary>
        internal sealed class PreAwake
        {
            public readonly Dictionary<string, object> Value = new Dictionary<string, object>(StringComparer.Ordinal);
            public readonly Dictionary<string, int> Count = new Dictionary<string, int>(StringComparer.Ordinal);
        }

        public static PreAwake Snapshot(Assembly newAsm, StringBuilder report)
        {
            var p = new PreAwake();
            foreach (Type t in ContentHost.SafeTypes(newAsm))
            {
                if (t.FullName == null || t.IsGenericTypeDefinition || t.ContainsGenericParameters) continue;
                try { System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(t.TypeHandle); }
                catch (Exception e) { report.AppendLine("  型の初期化に失敗: " + t.FullName + " … " + (e.InnerException ?? e).Message); continue; }
                FieldInfo[] fs;
                try { fs = t.GetFields(StaticFields); } catch { continue; }
                foreach (FieldInfo f in fs)
                {
                    if (f.IsLiteral) continue;
                    object v;
                    try { v = f.GetValue(null); } catch { continue; }
                    string id = t.FullName + "." + f.Name;
                    p.Value[id] = v;
                    if (v is ICollection c && !(v is Array)) p.Count[id] = c.Count;
                }
            }
            return p;
        }

        /// <summary>
        /// プレハブに付いた古い型の部品を、同じ名前の新しい型の部品へ移す（フィールドは名前で写す）。新しい中身の Awake の前に呼ぶ。
        /// 部品どうしの参照は、移した先どうしへ付け替える。新しい版に型が無い部品は消す。
        /// </summary>
        public static int MigrateComponents(Assembly oldAsm, Assembly newAsm, List<Component> comps, StringBuilder report)
        {
            if (comps.Count == 0) return 0;
            var newTypes = new Dictionary<string, Type>(StringComparer.Ordinal);
            foreach (Type t in ContentHost.SafeTypes(newAsm)) if (t.FullName != null) newTypes[t.FullName] = t;
            var ctx = new Ctx { Old = oldAsm, New = newAsm, NewTypes = newTypes, Tainted = new HashSet<GameObject>() };
            var map = new Dictionary<object, object>(RefEq.I);
            var pairs = new List<KeyValuePair<Component, Component>>();
            foreach (Component oc in comps)
            {
                if (oc == null) continue;
                string where = oc.gameObject.name + "/" + oc.GetType().Name;
                if (!newTypes.TryGetValue(oc.GetType().FullName ?? "", out Type nt) || !typeof(Component).IsAssignableFrom(nt))
                {
                    report.AppendLine("  プレハブの部品を消した（新しい版に型が無い）: " + where);
                    UnityEngine.Object.DestroyImmediate(oc, true);
                    continue;
                }
                Component nc = null;
                try { nc = oc.gameObject.AddComponent(nt); }
                catch (Exception e) { report.AppendLine("  プレハブの部品を足せなかった: " + where + " … " + e.Message); }
                if (nc == null) continue;
                map[oc] = nc;
                pairs.Add(new KeyValuePair<Component, Component>(oc, nc));
            }
            int n = 0;
            foreach (var pair in pairs)
            {
                Component oc = pair.Key, nc = pair.Value;
                var seen = new Dictionary<object, object>(map, RefEq.I);
                for (Type ot = oc.GetType(), tt = nc.GetType(); ot != null && ot.Assembly == oldAsm && tt != null; ot = ot.BaseType, tt = tt.BaseType)
                {
                    foreach (FieldInfo f in ot.GetFields(InstFields))
                    {
                        FieldInfo nf = tt.GetField(f.Name, InstFields);
                        if (nf == null) continue;
                        object v = f.GetValue(oc);
                        if (v is UnityEngine.Object uo && uo != null && uo.GetType().Assembly == oldAsm)
                        {
                            nf.SetValue(nc, map.TryGetValue(v, out object to) ? to : null);
                            continue;
                        }
                        if (Translate(v, nf.FieldType, ctx, seen, out object tv)) nf.SetValue(nc, tv);
                        else report.AppendLine("  プレハブの部品のフィールドを写せなかった: " + oc.gameObject.name + "/" + ot.Name + "." + f.Name);
                    }
                }
                if (oc is Behaviour ob && nc is Behaviour nb) nb.enabled = ob.enabled;
                n++;
            }
            foreach (var pair in pairs) UnityEngine.Object.DestroyImmediate(pair.Key, true);
            return n;
        }

        /// <summary>Awake が値を書き換えたか。控えに無ければ known=false。</summary>
        private static bool TouchedByAwake(string id, Type t, object nv, PreAwake pre, out bool known)
        {
            known = false;
            if (pre == null || !pre.Value.TryGetValue(id, out object before)) return false;
            known = true;
            if (t.IsValueType || nv is string || before is string) { if (!Equals(before, nv)) return true; }
            else if (!ReferenceEquals(before, nv)) return true;
            if (pre.Count.TryGetValue(id, out int n) && nv is ICollection c && c.Count != n) return true;
            return false;
        }

        public static int Run(Assembly oldAsm, Assembly newAsm, HashSet<GameObject> tainted, PreAwake pre, StringBuilder report)
        {
            int carried = 0;
            var newTypes = new Dictionary<string, Type>(StringComparer.Ordinal);
            foreach (Type t in ContentHost.SafeTypes(newAsm)) if (t.FullName != null) newTypes[t.FullName] = t;
            var ctx = new Ctx { Old = oldAsm, New = newAsm, NewTypes = newTypes, Tainted = tainted, Pre = pre };
            foreach (Type ot in ContentHost.SafeTypes(oldAsm))
            {
                if (ot.FullName == null || ot.IsGenericTypeDefinition) continue;
                if (!newTypes.TryGetValue(ot.FullName, out Type nt)) continue;
                FieldInfo[] ofs;
                try { ofs = ot.GetFields(StaticFields); } catch { continue; }
                foreach (FieldInfo of in ofs)
                {
                    if (of.IsLiteral) continue;
                    FieldInfo nf = nt.GetField(of.Name, StaticFields);
                    if (nf == null) continue;
                    string id = ot.FullName + "." + of.Name;
                    try
                    {
                        string why = TryCarry(of, nf, id, ctx);
                        if (why == null) { carried++; report.AppendLine("  引き継いだ: " + id); }
                        else if (why != "") report.AppendLine("  見送った: " + id + " … " + why);
                    }
                    catch (Exception e)
                    {
                        report.AppendLine("  見送った: " + id + " … 例外 " + (e.InnerException ?? e).Message);
                    }
                }
            }
            return carried;
        }

        private sealed class Ctx
        {
            public Assembly Old, New;
            public Dictionary<string, Type> NewTypes;
            public HashSet<GameObject> Tainted;
            public PreAwake Pre;
        }

        /// <summary>引き継いだら null、見送ったら理由（"" は記録しない）。</summary>
        private static string TryCarry(FieldInfo of, FieldInfo nf, string id, Ctx c)
        {
            if (HasAttr(nf, "NoCarryAttribute")) return "[NoCarry]";
            bool force = HasAttr(nf, "CarryAttribute");
            Type t = nf.FieldType;
            if (!Allowed(t, c)) return "";
            if (!force && NameSaysRegistration(of.Name)) return "名前が登録の印";
            object ov = of.GetValue(null);
            if (ov == null) return "";
            if (RefersToTainted(ov, c.Tainted)) return "古い部品を持っていた物を指す";
            if (!Translate(ov, t, c, new Dictionary<object, object>(RefEq.I), out object tv)) return "新しい型へ写し替えられない";
            object nv = nf.GetValue(null);
            // 新旧が同じ入れ物を指している（元の値の控え＝Originals を Everheim の Orig.Shared で受け取った欄）。
            // 写すと Clear で控えごと空になるので触らない。
            if (ReferenceEquals(ov, nv)) return "";

            if (!force)
            {
                if (TouchedByAwake(id, t, nv, c.Pre, out bool known)) return "新しい方が Awake で書き換えた";
                if (known)
                {
                    if (nv is ICollection && !(nv is Array) && tv is ICollection)
                    {
                        Clear(nv);
                        CopyInto(tv, nv);
                        return null;
                    }
                    nf.SetValue(null, tv);
                    return null;
                }
                if (nv is ICollection nc && !(nv is Array))
                {
                    if (nc.Count > 0) return "新しい方が Awake で埋まっている";
                    if (!(tv is ICollection tc) || tc.Count == 0) return "";
                    CopyInto(tv, nv);
                    return null;
                }
                if (!IsDefault(nv, t)) return "新しい方が既定でない";
                if (IsDefault(tv, t)) return "";
            }
            else if (nv is ICollection && !(nv is Array) && tv is ICollection)
            {
                Clear(nv);
                CopyInto(tv, nv);
                return null;
            }
            nf.SetValue(null, tv);
            return null;
        }

        private static bool HasAttr(FieldInfo f, string name)
        {
            foreach (object a in f.GetCustomAttributes(false))
                if (a.GetType().Name == name) return true;
            return false;
        }

        private static bool NameSaysRegistration(string name)
        {
            string n = name.TrimStart('_').ToLowerInvariant();
            return n.EndsWith("patched") || n.EndsWith("resolved") || n == "tried" || n == "found" || n == "init" || n == "inited"
                   || n.EndsWith("registered") || n.EndsWith("hooked") || n.EndsWith("installed");
        }

        /// <summary>新しい側のフィールドの型が、引き継ぎの対象になれるか。</summary>
        private static bool Allowed(Type t, Ctx c)
        {
            if (typeof(Delegate).IsAssignableFrom(t)) return false;
            if (typeof(MemberInfo).IsAssignableFrom(t) || typeof(Assembly).IsAssignableFrom(t)) return false;
            if (t == typeof(object)) return false;
            if (t.Assembly == c.New && typeof(UnityEngine.Object).IsAssignableFrom(t)) return false;   // 新しい中身の部品・ScriptableObject
            string ns = t.Namespace ?? "";
            if (ns.StartsWith("BepInEx") || ns.StartsWith("HarmonyLib") || ns.StartsWith("MonoMod") || ns.StartsWith("Mono.Cecil")) return false;
            if (t.IsArray) return Allowed(t.GetElementType(), c);
            if (t.IsGenericType)
                foreach (Type a in t.GetGenericArguments())
                    if (!Allowed(a, c)) return false;
            return true;
        }

        private static bool FromOld(Type t, Assembly old)
        {
            if (t.Assembly == old) return true;
            if (t.IsArray) return FromOld(t.GetElementType(), old);
            if (t.IsGenericType)
                foreach (Type a in t.GetGenericArguments())
                    if (FromOld(a, old)) return true;
            return false;
        }

        /// <summary>古い値を、新しい型 target の値にする。古いアセンブリの型を含まない値はそのまま返す。</summary>
        private static bool Translate(object v, Type target, Ctx c, Dictionary<object, object> seen, out object result)
        {
            result = null;
            if (v == null) return true;
            Type vt = v.GetType();
            if (!FromOld(vt, c.Old))
            {
                if (!target.IsInstanceOfType(v)) return false;
                // 入れ物の型は新旧で同じでも、中に古い型の物が入っていることがある（List<object>・Dictionary<string, StatusEffect> に
                // 古い Everheim が作った状態異常＝古い型の ScriptableObject）。2026-11-14 の試験では黒い森の _se がこれで運ばれ、
                // 新しい Everheim の (T) の変換が落ちて説明文と里織りのセット効果が元に戻った。辞書は鍵と値の両方を見る。
                if (v is IDictionary dict)
                {
                    foreach (DictionaryEntry e in dict)
                        if ((e.Key != null && FromOld(e.Key.GetType(), c.Old)) || (e.Value != null && FromOld(e.Value.GetType(), c.Old))) return false;
                }
                else if (v is IEnumerable en && !(v is string))
                    foreach (object o in en)
                        if (o != null && FromOld(o.GetType(), c.Old)) return false;   // List<object> などに古い物が入っている
                result = v;
                return true;
            }
            if (seen.TryGetValue(v, out object done)) { result = done; return true; }
            if (typeof(Delegate).IsAssignableFrom(vt) || typeof(UnityEngine.Object).IsAssignableFrom(vt) || typeof(MemberInfo).IsAssignableFrom(vt)) return false;

            if (vt.IsEnum)
            {
                if (!target.IsEnum) return false;
                result = Enum.ToObject(target, Convert.ChangeType(v, Enum.GetUnderlyingType(vt)));
                return true;
            }
            if (vt.IsArray)
            {
                if (!target.IsArray) return false;
                var src = (Array)v;
                Type et = target.GetElementType();
                Array arr = Array.CreateInstance(et, src.Length);
                seen[v] = arr;
                for (int i = 0; i < src.Length; i++)
                {
                    if (!Translate(src.GetValue(i), et, c, seen, out object e)) return false;
                    arr.SetValue(e, i);
                }
                result = arr;
                return true;
            }
            if (vt.IsGenericType && v is IEnumerable)
            {
                if (!target.IsGenericType || target.IsAbstract || target.IsInterface) return false;
                object coll = Activator.CreateInstance(target);
                seen[v] = coll;
                Type[] ga = target.GetGenericArguments();
                if (v is IDictionary sd && coll is IDictionary td && ga.Length == 2)
                {
                    foreach (DictionaryEntry e in sd)
                    {
                        if (!Translate(e.Key, ga[0], c, seen, out object k) || !Translate(e.Value, ga[1], c, seen, out object val)) return false;
                        td[k] = val;
                    }
                }
                else if (coll is IList tl && ga.Length == 1)
                {
                    foreach (object o in (IEnumerable)v)
                    {
                        if (!Translate(o, ga[0], c, seen, out object e)) return false;
                        tl.Add(e);
                    }
                }
                else
                {
                    MethodInfo add = target.GetMethod("Add", ga);
                    if (add == null || ga.Length != 1) return false;
                    foreach (object o in (IEnumerable)v)
                    {
                        if (!Translate(o, ga[0], c, seen, out object e)) return false;
                        add.Invoke(coll, new[] { e });
                    }
                }
                result = coll;
                return true;
            }
            // Everheim のクラス・構造体: 名前が同じ新しい型を作り、フィールドを名前で写す
            if (vt.FullName == null || !c.NewTypes.TryGetValue(vt.FullName, out Type nt) || !target.IsAssignableFrom(nt)) return false;
            object obj = FormatterServices.GetUninitializedObject(nt);
            if (!vt.IsValueType) seen[v] = obj;
            for (Type ot = vt, tt = nt; ot != null && ot.Assembly == c.Old; ot = ot.BaseType, tt = tt?.BaseType)
            {
                if (tt == null) return false;
                foreach (FieldInfo f in ot.GetFields(InstFields))
                {
                    FieldInfo nf = tt.GetField(f.Name, InstFields);
                    if (nf == null) continue;   // 新しい版で消えたフィールド
                    if (!Translate(f.GetValue(v), nf.FieldType, c, seen, out object fv)) return false;
                    nf.SetValue(obj, fv);
                }
            }
            result = obj;
            return true;
        }

        private static bool IsDefault(object v, Type t)
        {
            if (v == null) return true;
            if (v is UnityEngine.Object uo) return uo == null;
            if (t.IsValueType) return v.Equals(Activator.CreateInstance(t));
            if (v is string s) return s.Length == 0;
            return false;
        }

        private static bool RefersToTainted(object v, HashSet<GameObject> tainted)
        {
            if (tainted.Count == 0 || v == null || v is string) return false;
            if (v is GameObject g) return tainted.Contains(g);
            if (v is Component cp) return cp != null && tainted.Contains(cp.gameObject);
            if (v is IDictionary d)
            {
                foreach (DictionaryEntry e in d)
                    if (RefersToTainted(e.Key, tainted) || RefersToTainted(e.Value, tainted)) return true;
                return false;
            }
            if (v is IEnumerable en)
                foreach (object o in en)
                {
                    if (o is GameObject og && tainted.Contains(og)) return true;
                    if (o is Component oc && oc != null && tainted.Contains(oc.gameObject)) return true;
                }
            return false;
        }

        private static void Clear(object coll)
        {
            if (coll is IDictionary d) { d.Clear(); return; }
            if (coll is IList l) { l.Clear(); return; }
            coll.GetType().GetMethod("Clear", Type.EmptyTypes)?.Invoke(coll, null);
        }

        /// <summary>中身を新しい入れ物へ写す（入れ物は新しい方のまま＝比べ方（StringComparer 等）を保つ）。</summary>
        private static void CopyInto(object from, object to)
        {
            if (from is IDictionary fd && to is IDictionary td)
            {
                foreach (DictionaryEntry e in fd) td[e.Key] = e.Value;
                return;
            }
            if (to is IList tl)
            {
                foreach (object o in (IEnumerable)from) tl.Add(o);
                return;
            }
            MethodInfo add = null;
            foreach (MethodInfo m in to.GetType().GetMethods())
                if (m.Name == "Add" && m.GetParameters().Length == 1) { add = m; break; }
            if (add == null) throw new InvalidOperationException("写し方が分からない入れ物: " + to.GetType().Name);
            foreach (object o in (IEnumerable)from) add.Invoke(to, new[] { o });
        }

        private sealed class RefEq : IEqualityComparer<object>
        {
            public static readonly RefEq I = new RefEq();
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }
    }
}
