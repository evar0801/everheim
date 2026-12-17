using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// GearDump の全項目版（2026-11-30）。作者の言葉:「意味がないなんてことはない。すべての値を書き出すことに意味がある。」
    /// 項目を選ばず、public フィールドを総なめして書く。参照（エフェクト・弾・効果）は名前だけにする。
    ///   items_full.tsv          … 全アイテム × SharedData の全項目（主攻撃 m_attack.* ・副攻撃 m_secondaryAttack.* を含む）
    ///   recipes_full.tsv        … 全レシピ × Recipe の全項目
    ///   attack_objects_full.tsv … 攻撃・品が出す物（弾・爆発・召喚）の部品の全項目（prefab・部品・項目・値の縦持ち）
    /// </summary>
    internal static class GearDumpFull
    {
        private const BindingFlags Pub = BindingFlags.Public | BindingFlags.Instance;

        internal static string Write(ObjectDB db, string dir)
        {
            var ja = new Dictionary<string, string>();
            var en = new Dictionary<string, string>();
            foreach (KeyValuePair<string, ItemDrop.ItemData.SharedData> kv in Shared(db)) ja[kv.Key] = Loc(kv.Value.m_name);
            // 呼ぶ側が日本語にしている。英語名は言語を替えて引き、戻す。
            try
            {
                Localization.instance.SetLanguage("English");
                foreach (KeyValuePair<string, ItemDrop.ItemData.SharedData> kv in Shared(db)) en[kv.Key] = Loc(kv.Value.m_name);
            }
            finally { Localization.instance.SetLanguage("Japanese"); }

            var rows = new List<Dictionary<string, string>>();
            var cols = new List<string>();
            var seenCol = new HashSet<string>();
            var objs = new Queue<GameObject>();
            var seenObj = new HashSet<GameObject>();
            void Put(Dictionary<string, string> row, string k, string v) { if (seenCol.Add(k)) cols.Add(k); row[k] = v; }

            foreach (KeyValuePair<string, ItemDrop.ItemData.SharedData> kv in Shared(db))
            {
                var row = new Dictionary<string, string>();
                Put(row, "prefab", kv.Key);
                Put(row, "nameJa", ja[kv.Key]);
                Put(row, "nameEn", en.TryGetValue(kv.Key, out string e) ? e : "");
                Flatten("", kv.Value, 0, (k, v) => Put(row, k, v), go => { if (seenObj.Add(go)) objs.Enqueue(go); });
                rows.Add(row);
            }
            int nItems = rows.Count, nCols = cols.Count;
            WriteWide(Path.Combine(dir, "items_full.tsv"), cols, rows);

            rows.Clear(); cols.Clear(); seenCol.Clear();
            foreach (Recipe r in db.m_recipes)
            {
                if (r == null) continue;
                var row = new Dictionary<string, string>();
                Put(row, "recipe", Clean(r.name));
                Flatten("", r, 0, (k, v) => Put(row, k, v), null);
                rows.Add(row);
            }
            int nRec = rows.Count;
            WriteWide(Path.Combine(dir, "recipes_full.tsv"), cols, rows);

            var sb = new StringBuilder("prefab\tcomponent\tfield\tvalue\n");
            int nObj = 0;
            while (objs.Count > 0)
            {
                GameObject go = objs.Dequeue();
                bool any = false;
                foreach (MonoBehaviour c in go.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (!(c is Projectile || c is Aoe || c is SpawnAbility || c is IProjectile)) continue;
                    any = true;
                    string type = c.GetType().Name + (c.gameObject == go ? "" : "@" + c.gameObject.name);
                    Flatten("", c, 0, (k, v) => sb.Append(Clean(go.name)).Append('\t').Append(type).Append('\t').Append(k).Append('\t').Append(v).Append('\n'),
                        x => { if (seenObj.Add(x)) objs.Enqueue(x); });
                }
                if (any) nObj++;
            }
            File.WriteAllText(Path.Combine(dir, "attack_objects_full.tsv"), sb.ToString(), new UTF8Encoding(false));
            return $"items={nItems} cols={nCols} recipes={nRec} objects={nObj}";
        }

        private static IEnumerable<KeyValuePair<string, ItemDrop.ItemData.SharedData>> Shared(ObjectDB db)
        {
            foreach (GameObject go in db.m_items)
            {
                ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                if (d != null && d.m_itemData != null && d.m_itemData.m_shared != null)
                    yield return new KeyValuePair<string, ItemDrop.ItemData.SharedData>(go.name, d.m_itemData.m_shared);
            }
        }

        private static void Flatten(string prefix, object o, int depth, Action<string, string> put, Action<GameObject> seen)
        {
            foreach (FieldInfo f in o.GetType().GetFields(Pub))
            {
                object v;
                try { v = f.GetValue(o); } catch { continue; }
                string key = prefix + f.Name;
                Type t = f.FieldType;
                // 攻撃とダメージの入れ物は開いて1項目1列にする。ほかの入れ物は1つの欄に {項目=値,…} で書く。
                if (v != null && depth < 3 && (t == typeof(Attack) || t == typeof(HitData.DamageTypes)))
                {
                    Flatten(key + ".", v, depth + 1, put, seen);
                    continue;
                }
                put(key, Clean(Value(v, 0, seen)));
            }
        }

        private static string Value(object v, int depth, Action<GameObject> seen)
        {
            if (v == null) return "";
            if (v is UnityEngine.Object uo)
            {
                if (uo == null) return "";
                if (uo is GameObject g && seen != null) seen(g);
                return uo.name;
            }
            if (v is string s) return s;
            if (v is bool b) return b ? "1" : "0";
            if (v is float fl) return fl.ToString("0.######", CultureInfo.InvariantCulture);
            if (v is Enum || v.GetType().IsPrimitive) return Convert.ToString(v, CultureInfo.InvariantCulture);
            if (v is Delegate) return "";
            if (v is Vector2 || v is Vector3 || v is Quaternion || v is Color || v is LayerMask || v is Vector2Int) return v.ToString();
            if (v is AnimationCurve cv)
            {
                var ks = new List<string>();
                foreach (Keyframe k in cv.keys) ks.Add(k.time.ToString("0.###", CultureInfo.InvariantCulture) + ":" + k.value.ToString("0.###", CultureInfo.InvariantCulture));
                return string.Join(",", ks.ToArray());
            }
            if (v is EffectList ef)
            {
                var ns = new List<string>();
                if (ef.m_effectPrefabs != null)
                    foreach (EffectList.EffectData d in ef.m_effectPrefabs)
                        if (d != null && d.m_prefab != null) ns.Add(d.m_prefab.name);
                return string.Join(",", ns.ToArray());
            }
            if (v is ItemDrop.ItemData it) return it.m_dropPrefab != null ? it.m_dropPrefab.name : "";
            if (v is IEnumerable en)
            {
                var xs = new List<string>();
                foreach (object x in en) xs.Add(Value(x, depth + 1, seen));
                return string.Join(";", xs.ToArray());
            }
            if (depth > 3) return v.ToString();
            var ps = new List<string>();
            foreach (FieldInfo f in v.GetType().GetFields(Pub))
            {
                try { ps.Add(f.Name + "=" + Value(f.GetValue(v), depth + 1, seen)); } catch { }
            }
            return ps.Count > 0 ? "{" + string.Join(",", ps.ToArray()) + "}" : v.ToString();
        }

        private static void WriteWide(string path, List<string> cols, List<Dictionary<string, string>> rows)
        {
            var sb = new StringBuilder(string.Join("\t", cols.ToArray())).Append('\n');
            foreach (Dictionary<string, string> r in rows)
            {
                for (int i = 0; i < cols.Count; i++)
                {
                    if (i > 0) sb.Append('\t');
                    if (r.TryGetValue(cols[i], out string v)) sb.Append(v);
                }
                sb.Append('\n');
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        private static string Clean(string s) =>
            string.IsNullOrEmpty(s) ? "" : s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

        private static string Loc(string token)
        {
            if (string.IsNullOrEmpty(token)) return "";
            try { return Clean(Localization.instance.Localize(token)); } catch { return Clean(token); }
        }
    }
}
