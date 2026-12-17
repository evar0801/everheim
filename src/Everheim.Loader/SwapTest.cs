using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim.Loader
{
    /// <summary>
    /// 差し替えの試験（既定は無効・検証用）。見逃した「一度だけの印」を機械で見つけるためにある。
    ///   SwapCycles = N : ワールドに入って落ち着いたら状態を書き出し（A）→ ログアウト → 同じ中身で差し替え → 同じサーバーへ入り直し
    ///                    → 落ち着いたら書き出し（B）→ A と B を比べる、を N 回。
    ///   AutoRejoin     : 新しい版を取ってきたら、自動でログアウト → 差し替え → 入り直す（受け入れ条件2の確かめ）。
    /// 比べるもの:
    ///   ・Everheim の静的な値（型.フィールド ごとの要約）… 引き継ぎ漏れ（技の表が空になった等）が出る
    ///   ・プレハブの数値（ZNetScene の全プレハブとその子の、assembly_valheim の部品のフィールド）と ObjectDB のレシピ … 二重掛け・部品の付け忘れが出る
    ///   ・Everheim のアセンブリのメソッドを当て先にしたパッチの数 … 当て直し漏れが出る
    /// 結果: ログに `[EverheimLoader/test] 比べた …` の1行、細目は BepInEx/cache/Everheim/swaptest_&lt;n&gt;.txt。
    /// </summary>
    internal sealed class SwapTest
    {
        private readonly LoaderPlugin _p;
        private readonly ConfigEntry<int> _cycles;
        private readonly ConfigEntry<bool> _autoRejoin;
        private readonly ConfigEntry<float> _settle;
        private int _left, _round;
        private float _inWorldSince = -1f, _menuSince = -1f;
        private bool _loggingOut, _wantRejoin;
        private Snapshot _a;
        internal static object JoinData;   // 最初に入ったときの FejdStartup.m_joinServer

        public SwapTest(LoaderPlugin p, ConfigFile cfg)
        {
            _p = p;
            _cycles = cfg.Bind("Test", "SwapCycles", 0, "検証用。ワールドに入ったら、同じ中身での差し替えと入り直しを N 回して、前後の状態を比べる。0 で無効");
            _autoRejoin = cfg.Bind("Test", "AutoRejoin", false, "検証用。新しい版を取ってきたら、自動でログアウト → 差し替え → 入り直す");
            _settle = cfg.Bind("Test", "SettleSeconds", 30f, "検証用。ワールドに入ってから状態を書き出すまでの秒数");
            _baseline = cfg.Bind("Test", "BaselineFirst", false, "検証用。SwapCycles の前に、差し替えずに入り直すだけの回を1回入れる（入り直しだけで変わる物＝差し替えのせいではない物を分ける）");
            _left = _cycles.Value + (_cycles.Value > 0 && _baseline.Value ? 1 : 0);
            _baselineLeft = _cycles.Value > 0 && _baseline.Value;
        }

        private readonly ConfigEntry<bool> _baseline;
        private bool _baselineLeft;

        public bool Active => _left > 0 || _autoRejoin.Value;
        public bool ForceSame => _left > 0;

        [HarmonyPatch(typeof(FejdStartup), nameof(FejdStartup.JoinServer))]
        private static class FejdStartup_JoinServer_Capture
        {
            private static void Prefix(FejdStartup __instance)
            {
                try { JoinData = Traverse.Create(__instance).Field("m_joinServer").GetValue(); } catch { }
            }
        }

        public void Tick(bool pendingSwap)
        {
            if (!Active) return;
            bool inWorld = ZNet.instance != null && Player.m_localPlayer != null;
            bool atMenu = FejdStartup.instance != null && ZNet.instance == null;
            if (inWorld)
            {
                _menuSince = -1f;
                if (_inWorldSince < 0f) _inWorldSince = Time.realtimeSinceStartup;
                if (_loggingOut || Time.realtimeSinceStartup - _inWorldSince < _settle.Value) return;
                if (_a != null)
                {
                    Snapshot b = Snapshot.Take(_p.Content.EverheimAsm);
                    Compare(_a, b, _round);
                    _a = null;
                    _left--;
                    if (_left <= 0 && !_autoRejoin.Value) return;
                }
                if (_left > 0)
                {
                    _round++;
                    _a = Snapshot.Take(_p.Content.EverheimAsm);
                    bool swap = !_baselineLeft;
                    _baselineLeft = false;
                    _p.ForceSwapRequested = swap;
                    LoaderPlugin.Log.LogInfo($"[EverheimLoader/test] {_round} 回目: 状態を書き出した（静的 {_a.Statics.Count}・プレハブ {_a.Prefabs.Count}・パッチ {_a.Patches}）。" +
                                             (swap ? "ログアウトして同じ中身で差し替える" : "ログアウトして差し替えずに入り直す（比べる基準）"));
                    Logout();
                }
                else if (_autoRejoin.Value && pendingSwap)
                {
                    LoaderPlugin.Log.LogInfo("[EverheimLoader/test] 新しい版が入り直し待ち。ログアウトする");
                    Logout();
                }
                return;
            }
            _inWorldSince = -1f;
            if (!atMenu) return;
            if (_loggingOut) { _loggingOut = false; _wantRejoin = true; _menuSince = Time.realtimeSinceStartup; }
            if (_wantRejoin && Time.realtimeSinceStartup - _menuSince > 4f)
            {
                _wantRejoin = false;
                Rejoin();
            }
        }

        private void Logout()
        {
            _loggingOut = true;
            if (Game.instance != null) Game.instance.Logout(true, true);
        }

        private static void Rejoin()
        {
            FejdStartup fs = FejdStartup.instance;
            if (fs == null || JoinData == null) { LoaderPlugin.Log.LogWarning("[EverheimLoader/test] 入り直す先が分からない"); return; }
            try
            {
                Traverse.Create(fs).Field("m_joinServer").SetValue(JoinData);
                LoaderPlugin.Log.LogInfo("[EverheimLoader/test] 同じサーバーへ入り直す");
                fs.JoinServer();
            }
            catch (Exception e) { LoaderPlugin.Log.LogError("[EverheimLoader/test] 入り直せなかった: " + e); }
        }

        private void Compare(Snapshot a, Snapshot b, int round)
        {
            var sb = new StringBuilder();
            int sd = Diff("静的", a.Statics, b.Statics, sb);
            int pd = Diff("プレハブ", a.Prefabs, b.Prefabs, sb);
            string line = $"[EverheimLoader/test] 比べた（{round} 回目）: 静的 差 {sd}/{a.Statics.Count}・プレハブ 差 {pd}/{a.Prefabs.Count}・パッチ {a.Patches} → {b.Patches}" +
                          (sd == 0 && pd == 0 && a.Patches == b.Patches ? "・一致" : "・食い違いあり");
            LoaderPlugin.Log.LogInfo(line);
            try { File.WriteAllText(Path.Combine(_p.CacheRoot, $"swaptest_{round}.txt"), line + "\n" + sb); } catch { }
        }

        private static int Diff(string what, Dictionary<string, string> a, Dictionary<string, string> b, StringBuilder sb)
        {
            int n = 0;
            foreach (string k in a.Keys.Union(b.Keys).OrderBy(x => x, StringComparer.Ordinal))
            {
                a.TryGetValue(k, out string va);
                b.TryGetValue(k, out string vb);
                if (va == vb) continue;
                n++;
                sb.AppendLine($"[{what}] {k}");
                sb.AppendLine("   前: " + FirstDiff(va, vb, out string after));
                sb.AppendLine("   後: " + after);
            }
            return n;
        }

        private static string FirstDiff(string a, string b, out string bPart)
        {
            a = a ?? "(無い)";
            b = b ?? "(無い)";
            int i = 0;
            while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
            int s = Math.Max(0, i - 60);
            bPart = b.Substring(s, Math.Min(240, b.Length - s));
            return a.Substring(s, Math.Min(240, a.Length - s));
        }

        // ------------------------------------------------------------------ 書き出し

        internal sealed class Snapshot
        {
            public readonly Dictionary<string, string> Statics = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> Prefabs = new Dictionary<string, string>(StringComparer.Ordinal);
            public int Patches;

            public static Snapshot Take(Assembly eh)
            {
                var s = new Snapshot();
                s.Patches = ContentHost.CountPatches(eh);
                if (eh != null)
                    foreach (Type t in ContentHost.SafeTypes(eh))
                    {
                        if (t.IsGenericTypeDefinition) continue;
                        FieldInfo[] fs;
                        try { fs = t.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly); } catch { continue; }
                        foreach (FieldInfo f in fs)
                        {
                            if (f.IsLiteral) continue;
                            try { s.Statics[t.FullName + "." + f.Name] = Sum(f.GetValue(null), 3, eh); }
                            catch (Exception e) { s.Statics[t.FullName + "." + f.Name] = "!" + (e.InnerException ?? e).GetType().Name; }
                        }
                    }
                if (ZNetScene.instance != null)
                    foreach (GameObject go in ZNetScene.instance.m_prefabs)
                        if (go != null) s.Prefabs["prefab/" + go.name] = PrefabText(go, eh);
                if (ObjectDB.instance != null)
                    foreach (Recipe r in ObjectDB.instance.m_recipes)
                        if (r != null) s.Prefabs["recipe/" + r.name] = Fields(r, 3, eh);
                return s;
            }

            private static string PrefabText(GameObject go, Assembly eh)
            {
                var sb = new StringBuilder();
                foreach (Component c in go.GetComponentsInChildren<Component>(true))
                {
                    if (c == null) { sb.Append("<missing>;"); continue; }
                    Type t = c.GetType();
                    bool ours = t.Assembly == eh || t.Assembly.GetName().Name.StartsWith("Everheim-");
                    sb.Append(c.transform == go.transform ? "" : c.gameObject.name + "/").Append(ours ? "EH:" + t.FullName : t.Name).Append('{');
                    if (t.Assembly.GetName().Name == "assembly_valheim") sb.Append(Fields(c, 3, eh));
                    sb.Append("};");
                }
                return sb.ToString();
            }

            private static readonly Dictionary<Type, FieldInfo[]> _fields = new Dictionary<Type, FieldInfo[]>();

            private static FieldInfo[] SerializedFields(Type t)
            {
                if (_fields.TryGetValue(t, out FieldInfo[] fs)) return fs;
                var list = new List<FieldInfo>();
                for (Type x = t; x != null && x != typeof(MonoBehaviour) && x != typeof(ScriptableObject) && x != typeof(object); x = x.BaseType)
                    foreach (FieldInfo f in x.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                        if (!f.IsNotSerialized && (f.IsPublic || f.IsDefined(typeof(SerializeField), false))) list.Add(f);
                fs = list.OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
                _fields[t] = fs;
                return fs;
            }

            private static string Fields(object o, int depth, Assembly eh)
            {
                var sb = new StringBuilder();
                foreach (FieldInfo f in SerializedFields(o.GetType()))
                {
                    object v;
                    try { v = f.GetValue(o); } catch { continue; }
                    sb.Append(f.Name).Append('=').Append(Sum(v, depth, eh, serializedOnly: true)).Append(',');
                }
                return sb.ToString();
            }

            /// <summary>値の要約。UnityEngine.Object は名前だけ（中身は別のプレハブとして比べる）。</summary>
            internal static string Sum(object v, int depth, Assembly eh, bool serializedOnly = false)
            {
                if (v == null) return "null";
                switch (v)
                {
                    case string s: return "\"" + (s.Length > 80 ? s.Substring(0, 80) + "…" : s) + "\"";
                    case float f: return f.ToString("R", CultureInfo.InvariantCulture);
                    case double d: return d.ToString("R", CultureInfo.InvariantCulture);
                    case bool b: return b ? "T" : "F";
                    case UnityEngine.Object uo: return uo == null ? "dead" : "@" + uo.name;
                    case Delegate dl: return "del:" + dl.Method.Name;
                    case MemberInfo mi: return "mi:" + mi.Name;
                }
                Type t = v.GetType();
                if (t.IsPrimitive || t.IsEnum) return Convert.ToString(v, CultureInfo.InvariantCulture);
                string ns = t.Namespace ?? "";
                if (ns.StartsWith("BepInEx") || ns.StartsWith("HarmonyLib") || ns.StartsWith("MonoMod")) return "~" + t.Name;
                if (t == typeof(Vector3) || t == typeof(Quaternion) || t == typeof(Color) || t == typeof(Vector2)) return v.ToString();
                if (depth <= 0) return "…";
                if (v is IDictionary dict)
                {
                    var items = new List<string>();
                    foreach (DictionaryEntry e in dict) items.Add(Sum(e.Key, 1, eh) + ":" + Sum(e.Value, depth - 1, eh, serializedOnly));
                    items.Sort(StringComparer.Ordinal);
                    return "dict" + dict.Count + "{" + string.Join("|", items.Take(200).ToArray()) + "}";
                }
                if (v is IEnumerable en)
                {
                    var items = new List<string>();
                    int n = 0;
                    foreach (object o in en) { if (n++ < 200) items.Add(Sum(o, depth - 1, eh, serializedOnly)); }
                    if (!(v is IList) ) items.Sort(StringComparer.Ordinal);   // HashSet 等は順番に意味が無い
                    return "list" + n + "[" + string.Join("|", items.ToArray()) + "]";
                }
                var sb = new StringBuilder("{");
                IEnumerable<FieldInfo> fs = serializedOnly ? SerializedFields(t)
                    : t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).OrderBy(f => f.Name, StringComparer.Ordinal);
                foreach (FieldInfo f in fs)
                {
                    object fv;
                    try { fv = f.GetValue(v); } catch { continue; }
                    sb.Append(f.Name).Append('=').Append(Sum(fv, depth - 1, eh, serializedOnly)).Append(',');
                }
                return sb.Append('}').ToString();
            }
        }
    }
}
