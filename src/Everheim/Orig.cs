using System;
using System.Collections.Generic;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 元の値の控え（2026-11-14・差し替えの2段目）。
    ///
    /// プレハブ・アイテム（メニューへ戻っても元に戻らない物）を書き換えるときは、書き換える前の値をここへ1回だけ控え、
    /// 以後は控えから計算して代入する（「今の値に掛ける・足す」をしない）。控えは差し替えで消えない場所＝AppDomain にあり、
    /// ローダー（Everheim.Loader の Originals.cs）が起動時に作る。素の Everheim.dll のとき（ローダーが居ない）は、ここで作る。
    ///
    /// 使い方は2つ:
    ///   ・1つの値: Orig.Get(Orig.Key(部品, "m_health"), 今の値) が「最初に見た値」を返す。
    ///   ・モジュールが持っている控えの入れ物: `static readonly Dictionary&lt;…&gt; _orig = Orig.Shared("型._orig", () =&gt; new …);`
    ///     差し替えた後の新しい Everheim も、同じ入れ物を受け取る。🔴 入れ物の型引数に Everheim の型を入れない
    ///     （mscorlib・assembly_valheim・UnityEngine の型だけ。Everheim の型は差し替えると別の型になり、受け取れない）。
    ///
    /// 🔴 控えは「最初に見た値」なので、他の mod が後から元の値を変えると、それは拾わない（拾うときはモジュールが Set で控え直す。例: 黒い森の説明文）。
    /// </summary>
    internal static class Orig
    {
        private const string Slot = "Everheim.Originals";   // Everheim.Loader の Originals.Slot と同じ

        [NoCarry] private static Dictionary<string, object> _store;

        private static Dictionary<string, object> Store
        {
            get
            {
                if (_store != null) return _store;
                var d = AppDomain.CurrentDomain.GetData(Slot) as Dictionary<string, object>;
                if (d == null)
                {
                    d = new Dictionary<string, object>(StringComparer.Ordinal);
                    AppDomain.CurrentDomain.SetData(Slot, d);
                }
                return _store = d;
            }
        }

        /// <summary>key の控えを返す。無ければ now を控えて返す。</summary>
        public static T Get<T>(string key, T now)
        {
            Dictionary<string, object> d = Store;
            lock (d)
            {
                if (d.TryGetValue(key, out object v) && (v == null ? !typeof(T).IsValueType : v is T)) return (T)v;
                d[key] = now;
                return now;
            }
        }

        /// <summary>控え直す（他の mod が元の値を書き直したのを拾ったとき）。</summary>
        public static void Set<T>(string key, T value)
        {
            Dictionary<string, object> d = Store;
            lock (d) d[key] = value;
        }

        /// <summary>控えがあれば返す（無ければ default。控えない）。</summary>
        public static T Peek<T>(string key)
        {
            Dictionary<string, object> d = Store;
            lock (d) return d.TryGetValue(key, out object v) && v is T t ? t : default(T);
        }

        public static bool Has(string key)
        {
            Dictionary<string, object> d = Store;
            lock (d) return d.ContainsKey(key);
        }

        /// <summary>
        /// モジュールの控えの入れ物を、差し替えをまたいで同じ物にする。
        /// 🔴 受け取った static の欄は、ローダーの引き継ぎ（Carry.cs）が同じ入れ物だと見て触らない。
        /// </summary>
        public static T Shared<T>(string key, Func<T> make) where T : class
        {
            Dictionary<string, object> d = Store;
            lock (d)
            {
                if (d.TryGetValue("shared:" + key, out object v) && v is T t) return t;
                T made = make();
                d["shared:" + key] = made;
                return made;
            }
        }

        /// <summary>プレハブの部品の値の鍵: 「プレハブ名/子の道/部品の型.欄」。</summary>
        public static string Key(Component c, string field)
        {
            if (c == null) return "null." + field;
            return PathOf(c.transform) + "/" + c.GetType().Name + "." + field;
        }

        /// <summary>プレハブ（アイテム）の値の鍵: 「プレハブ名/欄」。</summary>
        public static string Key(GameObject go, string field)
        {
            return (go != null ? PathOf(go.transform) : "null") + "/" + field;
        }

        private static string PathOf(Transform t)
        {
            string p = t.name;
            for (Transform u = t.parent; u != null; u = u.parent) p = u.name + "/" + p;
            return p;
        }

        /// <summary>
        /// プレハブに部品 T を1つだけ付ける（何回呼んでも1つ）。
        /// 型の同一性だけで見ると、差し替えの前の古い型の部品（名前は同じ）を見落として2つ目を付ける（2026-11-14 の試験でドヴェルグに2つ付いた）。
        /// 名前（FullName）で見て、同じ名前の別の型の部品は外してから付ける。
        /// </summary>
        public static T Ensure<T>(GameObject go) where T : Component
        {
            T mine = null;
            var stale = new List<Component>();
            string full = typeof(T).FullName;
            foreach (Component c in go.GetComponents<Component>())
            {
                if (c == null || c.GetType().FullName != full) continue;
                if (c is T t && mine == null) mine = t;
                else stale.Add(c);   // 古い型の写し・2つ目
            }
            if (mine == null)
            {
                mine = go.AddComponent<T>();
                if (stale.Count > 0) CopyFields(stale[0], mine);   // 古い方が持っていた値（木箱の文言など）を引き継ぐ
            }
            foreach (Component c in stale) UnityEngine.Object.DestroyImmediate(c, true);
            return mine;
        }

        private static void CopyFields(Component from, Component to)
        {
            const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
            for (Type ft = from.GetType(), tt = to.GetType(); ft != null && tt != null && ft.FullName == tt.FullName; ft = ft.BaseType, tt = tt.BaseType)
            {
                if (ft.Assembly == typeof(Component).Assembly) break;
                foreach (System.Reflection.FieldInfo f in ft.GetFields(F))
                {
                    System.Reflection.FieldInfo nf = tt.GetField(f.Name, F);
                    if (nf == null) continue;
                    try
                    {
                        object v = f.GetValue(from);
                        if (v == null || nf.FieldType.IsInstanceOfType(v)) nf.SetValue(to, v);
                    }
                    catch { }
                }
            }
        }
    }
}
