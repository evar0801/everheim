using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Everheim.Loader
{
    /// <summary>
    /// 中身（Everheim・VNEI）をバイト列から読み込み、Everheim は入り直しで差し替える。
    ///
    /// 差し替えの手順（メインメニューへ戻ったとき・ゲームの場面が捨てられた後）:
    ///   1. 古い中身の HotSwap.BeforeUnload を呼ぶ
    ///   2. 古いアセンブリのメソッドを当て先にした Harmony のパッチを全部外す（持ち主の ID は問わない。
    ///      ただし古い中身の HotSwap.KeepPatchOwners にある持ち主は残す＝他人の mod の後置きを外して写しに差し替えたもの）
    ///   3. Unity の静的なイベント（ログ・場面の読み込み）から古いアセンブリの受け手を外す
    ///   4. 古いアセンブリの型の部品（MonoBehaviour）を、場面の物もプレハブの物も全部消す
    ///   5. 新しいアセンブリを読み、プラグインの部品を足す（Awake が走る＝起動したときと同じ）
    ///   6. 古いアセンブリの静的な値を新しい方へ引き継ぐ（下の Carry）
    ///   7. Chainloader.PluginInfos の evar.everheim の Instance を新しい方へ向ける
    /// Mono はアセンブリを外せないので、古いアセンブリは眠ったまま残る（パッチも部品も無いので何も走らない）。
    ///
    /// 🔴 引き継ぎ（Carry）がいちばん大事。Everheim はバニラのプレハブ（メニューへ戻っても元に戻らない）の数値を
    ///    「元の値の控え」「済みの印」つきで書き換えている。新しいアセンブリの静的な値はまっさらなので、
    ///    引き継がないと同じ倍率が二重に掛かる。逆に、パッチや部品を当てた印まで引き継ぐと、外したパッチが当たり直らない。
    ///    決まり:
    ///      ・型が同じ（古いアセンブリの型を含まない）静的フィールドだけを対象にする
    ///      ・デリゲート・リフレクションの手がかり（MethodInfo 等）・BepInEx の設定とログ・Harmony は引き継がない
    ///      ・新しい方の値が Awake の後も既定のまま（null・0・false・空のコレクション）のときだけ、古い値を入れる
    ///        （Awake で設定から作った値は新しい版のものを残す）
    ///      ・古い部品を持っていたゲームオブジェクトを指す値は引き継がない（新しい中身が作り直す）
    ///      ・Everheim 側でフィールドに [NoCarry] を付けたものは引き継がない、[Carry] は既定でなくても上書きする
    ///    引き継いだ・見送った全件は BepInEx/cache/Everheim/carry_&lt;版&gt;.txt に書く。
    /// </summary>
    internal sealed class ContentHost
    {
        public const string EverheimGuid = "evar.everheim";
        public const string VneiGuid = "evar.vnei.everheim";

        public Assembly EverheimAsm;
        public BaseUnityPlugin EverheimPlugin;
        public string EverheimVersion;   // 版の名前（目録の version）
        public string EverheimSha;       // 読み込んだ dll の sha256
        public string VneiSha;
        public bool External;            // plugins に素の Everheim.dll があり、Chainloader が読んだ（ローダーは差し替えない）

        private GameObject _host;

        private GameObject Host()
        {
            if (_host == null)
            {
                _host = new GameObject("Everheim (content)");
                UnityEngine.Object.DontDestroyOnLoad(_host);
                _host.hideFlags = HideFlags.HideAndDontSave;
            }
            return _host;
        }

        /// <summary>起動時に1回。版のフォルダから Everheim と VNEI を読む。</summary>
        public void LoadAtStartup(string dir, Manifest m)
        {
            // 2026-11-19: VNEI を Everheim より先に置く。ローダーは VNEI より先に読まれる（VNEI の宣言でローダーに頼る形にした）ので、
            //   起動直後の取得で受け取った VNEI はこの起動で効く。作者「VNEIっている？…まあ、everheimのコンセプトが適応だから直してほしいけど。」
            StartupVnei(dir, m);
            if (Chainloader.PluginInfos.TryGetValue(EverheimGuid, out PluginInfo pre) && pre != null && pre.Instance != null)
            {
                External = true;
                EverheimPlugin = pre.Instance;
                EverheimAsm = pre.Instance.GetType().Assembly;
                LoaderPlugin.Log.LogWarning("[EverheimLoader] plugins に素の Everheim.dll がある（Chainloader が読んだ）。ローダーは Everheim を読まず、差し替えもしない。ローダーで回すなら plugins\\Everheim を外す");
            }
            else
            {
                ReleaseFile f = m.Find("everheim");
                if (f == null) LoaderPlugin.Log.LogError("[EverheimLoader] 目録に Everheim が無い");
                else
                {
                    byte[] bytes = File.ReadAllBytes(Store.FilePath(dir, f));
                    if (Instantiate(bytes, EverheimGuid, out EverheimAsm, out EverheimPlugin))
                    {
                        EverheimVersion = m.Version;
                        EverheimSha = f.Sha256;
                        LoaderPlugin.Log.LogInfo($"[EverheimLoader] Everheim を読んだ（版 {m.Version}・sha256 {Short(f.Sha256)}）");
                    }
                }
            }

        }

        private void StartupVnei(string dir, Manifest m)
        {
            ReleaseFile v = m.Find("vnei");
            if (v == null || LoaderPlugin.Instance.IsDedicated) return;   // VNEI は画面の mod。サーバーでは読まない
            // 🔴 VNEI はバイト列から読まない（2026-11-14）。名前を付け替えて読むと、VNEI の画面の部品（AssetBundle）が型を引けず
            //    「The referenced script (VNEI.UI.BaseUI) on this Behaviour is missing!」で空の画面が残った。
            //    素の dll として plugins/VNEI.Everheim に置き、BepInEx に読ませる。まだ読まれていなければこの起動で効く。
            VneiSha = Signature.Sha256Hex(File.Exists(PlainVnei) ? File.ReadAllBytes(PlainVnei) : new byte[0]);
            if (!File.Exists(PlainVnei)) VneiSha = null;
            if (VneiSha == v.Sha256) return;
            if (PlaceVnei(dir, v))
            {
                if (LastPlacedNow) VneiSha = v.Sha256;
                else LoaderPlugin.Instance.Notice("Everheim 更新 ― VNEI はゲームの再起動で反映");
            }
        }

        /// <summary>VNEI の dll がもう読まれているか（読まれていなければ、置き換えた物がこの起動で読まれる）。</summary>
        internal static bool VneiLoaded()
        {
            try
            {
                if (Chainloader.PluginInfos.TryGetValue("evar.vnei.everheim", out PluginInfo pi) && pi != null && pi.Instance != null) return true;
                string full = Path.GetFullPath(PlainVnei);
                foreach (System.Reflection.Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        if (!string.IsNullOrEmpty(a.Location) && string.Equals(Path.GetFullPath(a.Location), full, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    catch (Exception) { }
                }
                return false;
            }
            catch (Exception) { return true; }   // 分からなければ「読まれている」扱い（再起動を案内する側）
        }

        /// <summary>直前の PlaceVnei で置いた物が、この起動で効くか（まだ VNEI が読まれていなかったか）。</summary>
        internal static bool LastPlacedNow;

        internal static string PlainVnei => Path.Combine(Path.Combine(Paths.PluginPath, "VNEI.Everheim"), "VNEI.dll");

        /// <summary>
        /// 受け取った VNEI を plugins/VNEI.Everheim/VNEI.dll へ置く。使用中で上書きできなければ VNEI.dll.pending に置き、
        /// 次の起動で前処理（Everheim.Preloader の Initialize）がプラグインを読む前に入れ替える。置いたら true。
        /// </summary>
        internal static bool PlaceVnei(string dir, ReleaseFile v)
        {
            if (v == null || LoaderPlugin.Instance.IsDedicated) return false;
            try
            {
                if (File.Exists(PlainVnei) && Signature.Sha256Hex(File.ReadAllBytes(PlainVnei)) == v.Sha256) return false;
                Directory.CreateDirectory(Path.GetDirectoryName(PlainVnei));
                string src = Store.FilePath(dir, v);
                try
                {
                    bool loaded = VneiLoaded();
                    File.Copy(src, PlainVnei, true);
                    LastPlacedNow = !loaded;
                    LoaderPlugin.Log.LogInfo($"[EverheimLoader] VNEI を plugins へ置いた（sha256 {Short(v.Sha256)}・{(loaded ? "次の起動で効く" : "この起動で効く")}）");
                }
                catch (IOException)
                {
                    LastPlacedNow = false;
                    File.Copy(src, PlainVnei + ".pending", true);
                    LoaderPlugin.Log.LogInfo($"[EverheimLoader] VNEI が使用中なので VNEI.dll.pending に置いた（sha256 {Short(v.Sha256)}・次の起動の前処理で入れ替わる）");
                }
                catch (UnauthorizedAccessException)
                {
                    LastPlacedNow = false;
                    File.Copy(src, PlainVnei + ".pending", true);
                    LoaderPlugin.Log.LogInfo($"[EverheimLoader] VNEI が使用中なので VNEI.dll.pending に置いた（sha256 {Short(v.Sha256)}・次の起動の前処理で入れ替わる）");
                }
                return true;
            }
            catch (Exception e)
            {
                LoaderPlugin.Log.LogWarning("[EverheimLoader] VNEI を置けなかった（前の VNEI のまま）: " + e.Message);
                return false;
            }
        }

        /// <summary>アセンブリを読み、BepInPlugin の型を部品として足し、PluginInfos に載せる。</summary>
        private bool Instantiate(byte[] bytes, string guid, out Assembly asm, out BaseUnityPlugin plugin, Action<Assembly> beforeAwake = null)
        {
            asm = null;
            plugin = null;
            try
            {
                asm = Assembly.Load(FreshMvid(bytes));
                beforeAwake?.Invoke(asm);
                Type type = null;
                foreach (Type t in SafeTypes(asm))
                {
                    if (!typeof(BaseUnityPlugin).IsAssignableFrom(t) || t.IsAbstract) continue;
                    var attr = (BepInPlugin)Attribute.GetCustomAttribute(t, typeof(BepInPlugin));
                    if (attr != null && attr.GUID == guid) { type = t; break; }
                }
                if (type == null) { LoaderPlugin.Log.LogError($"[EverheimLoader] {guid} のプラグインの型が無い"); return false; }
                plugin = (BaseUnityPlugin)Host().AddComponent(type);
                PluginInfo info = plugin.Info;
                if (info != null)
                {
                    SetInstance(info, plugin);
                    // 🔴 Jotunn は全部の PluginInfo の TypeName（内部の欄）を読む。空だと Jotunn の MinimapManager の初期化が落ちる（2026-11-14 の試験）
                    SetProp(info, "TypeName", type.FullName);
                    if (string.IsNullOrEmpty(info.Location))
                        SetProp(info, "Location", Path.Combine(Path.GetDirectoryName(LoaderPlugin.Instance.Info.Location) ?? Paths.PluginPath, guid + ".dll"));
                    Chainloader.PluginInfos[guid] = info;
                }
                return true;
            }
            catch (Exception e)
            {
                LoaderPlugin.Log.LogError($"[EverheimLoader] {guid} を読めなかった: {e}");
                return false;
            }
        }

        private static void SetProp(PluginInfo info, string name, object value)
        {
            try { AccessTools.PropertySetter(typeof(PluginInfo), name)?.Invoke(info, new[] { value }); }
            catch (Exception e) { LoaderPlugin.Log.LogWarning($"[EverheimLoader] PluginInfo.{name} を書けなかった: {e.Message}"); }
        }

        /// <summary>
        /// 読み込むたびにアセンブリの名前と MVID（モジュールの識別子）を付け替える。
        /// 🔴 HarmonyX はパッチの当て先のメソッドを「MVID＋メタデータのトークン」で引き直すので、同じ MVID の dll を2つ読むと
        ///    新しい中身のパッチが古いアセンブリのメソッドに結び付く（2026-11-14 の試験で、差し替え後のパッチの数え直しが 524 → 0 になった）。
        ///    同じ版の読み直し・前の版へ戻すときに起きる。
        /// </summary>
        private static byte[] FreshMvid(byte[] bytes)
        {
            try
            {
                using (var input = new MemoryStream(bytes))
                using (Mono.Cecil.AssemblyDefinition ad = Mono.Cecil.AssemblyDefinition.ReadAssembly(input))
                {
                    ad.MainModule.Mvid = Guid.NewGuid();
                    // 🔴 名前も一意にする。Mono は同じ名前のアセンブリをバイト列から読み直すと、新しく作らずに前のものを返す
                    //    （2026-11-14 の試験: 差し替えたつもりが古い Everheim の Awake をもう一度走らせ、設定の名前の重複が出た）。
                    //    型の名前（名前空間）は変わらないので、引き継ぎと VNEI の型の引き方には効かない。
                    ad.Name.Name = ad.Name.Name + "-" + DateTime.UtcNow.Ticks.ToString();
                    var output = new MemoryStream();
                    ad.Write(output);
                    return output.ToArray();
                }
            }
            catch (Exception e)
            {
                LoaderPlugin.Log.LogWarning("[EverheimLoader] MVID を付け替えられなかった（そのまま読む）: " + e.Message);
                return bytes;
            }
        }

        private static void SetInstance(PluginInfo info, BaseUnityPlugin plugin)
        {
            MethodInfo set = AccessTools.PropertySetter(typeof(PluginInfo), nameof(PluginInfo.Instance));
            set?.Invoke(info, new object[] { plugin });
        }

        internal static IEnumerable<Type> SafeTypes(Assembly a)
        {
            try { return a.GetTypes(); }
            catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t != null); }
        }

        // ------------------------------------------------------------------ 差し替え

        /// <summary>入り直しのときに呼ぶ。新しい版の Everheim へ差し替える。</summary>
        public bool SwapEverheim(string dir, Manifest m, string cacheRoot, bool force = false)
        {
            if (External) { LoaderPlugin.Log.LogWarning("[EverheimLoader] 素の Everheim.dll で動いているので差し替えない"); return false; }
            ReleaseFile f = m.Find("everheim");
            if (f == null) return false;
            if (f.Sha256 == EverheimSha && !force)
            {
                EverheimVersion = m.Version;
                return true;   // 中身が同じ（設定だけの版）
            }
            byte[] bytes = File.ReadAllBytes(Store.FilePath(dir, f));
            Assembly oldAsm = EverheimAsm;
            BaseUnityPlugin oldPlugin = EverheimPlugin;
            var report = new StringBuilder();
            report.AppendLine($"差し替え {EverheimVersion} ({Short(EverheimSha)}) → {m.Version} ({Short(f.Sha256)})  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

            var swTotal = System.Diagnostics.Stopwatch.StartNew();
            int before = CountPatches(oldAsm);
            CallStatic(oldAsm, "Everheim.HotSwap", "BeforeUnload");
            HashSet<string> keep = new HashSet<string>(ReadStaticStrings(oldAsm, "Everheim.HotSwap", "KeepPatchOwners"));
            long unStart = swTotal.ElapsedMilliseconds;
            BatchRebuild.Begin();   // 外す・付けるの間は関数を作り直さず、最後に1関数1回だけ作り直す
            int unpatched;
            try { unpatched = Unpatch(oldAsm, keep, report); }
            catch { BatchRebuild.End(report); throw; }
            long unMs = swTotal.ElapsedMilliseconds - unStart;
            int events = CleanUnityEvents(oldAsm);
            var tainted = new HashSet<GameObject>();
            var assetComps = new List<Component>();
            int destroyed = DestroyComponents(oldAsm, tainted, assetComps);
            DestroyLogSource(oldPlugin);

            Assembly newAsm;
            BaseUnityPlugin newPlugin;
            StaticCarry.PreAwake pre = null;
            int migrated = 0;
            Action<Assembly> beforeAwake = a =>
            {
                pre = StaticCarry.Snapshot(a, report);
                migrated = StaticCarry.MigrateComponents(oldAsm, a, assetComps, report);
            };
            bool ok;
            long rbMs;
            int rebuilt;
            try { ok = Instantiate(bytes, EverheimGuid, out newAsm, out newPlugin, beforeAwake); }
            finally
            {
                var rb = System.Diagnostics.Stopwatch.StartNew();
                rebuilt = BatchRebuild.End(report);
                rbMs = rb.ElapsedMilliseconds;
            }
            if (!ok)
            {
                LoaderPlugin.Log.LogError("[EverheimLoader] 🔴 新しい Everheim を起こせなかった。古い中身はもう外したので、ゲームを再起動すると今の版（キャッシュ）で起動する");
                return false;
            }
            int carried = StaticCarry.Run(oldAsm, newAsm, tainted, pre, report);
            int replayed = ReplayMenuHooks(newAsm, report);
            EverheimAsm = newAsm;
            EverheimPlugin = newPlugin;
            EverheimVersion = m.Version;
            EverheimSha = f.Sha256;
            int after = CountPatches(newAsm);
            string line = $"[EverheimLoader] 差し替えた（{swTotal.ElapsedMilliseconds}ms・外す {unMs}ms・作り直し {rebuilt} 関数 {rbMs}ms・版 {m.Version}・sha256 {Short(f.Sha256)}・パッチ 外した {unpatched}/{before} → 新 {after}・" +
                          $"残した持ち主 {keep.Count}・部品を消した {destroyed}・プレハブの部品を移した {migrated}/{assetComps.Count}・イベント {events}・引き継いだ {carried}・メニューの当て直し {replayed}・元の値の控え {Originals.Count}）";
            LoaderPlugin.Log.LogInfo(line);
            report.AppendLine(line);
            try { File.WriteAllText(Path.Combine(cacheRoot, "carry_" + m.Version + ".txt"), report.ToString()); } catch { }
            return true;
        }

        /// <summary>
        /// 差し替えはメインメニューに戻った後なので、FejdStartup.Awake・Start はもう走り終わっている。
        /// 新しい中身がそこへ当てた前置き・後置きは一度も走らないので、ここで1回だけ呼ぶ（2026-11-14 の試験で
        /// SmoothbrainFix・SpeedClamp・LocalizationInject などが差し替え後に効いていなかった）。
        /// </summary>
        private static int ReplayMenuHooks(Assembly newAsm, StringBuilder report)
        {
            FejdStartup fs = FejdStartup.instance;
            if (fs == null) return 0;
            int n = 0;
            foreach (string name in new[] { "Awake", "Start" })
            {
                MethodBase target = AccessTools.Method(typeof(FejdStartup), name);
                Patches info = target == null ? null : Harmony.GetPatchInfo(target);
                if (info == null) continue;
                foreach (Patch p in info.Prefixes.Concat(info.Postfixes).ToList())
                {
                    MethodInfo pm = p?.PatchMethod;
                    if (pm == null || pm.DeclaringType?.Assembly != newAsm || !pm.IsStatic) continue;
                    ParameterInfo[] ps = pm.GetParameters();
                    var args = new object[ps.Length];
                    for (int i = 0; i < ps.Length; i++)
                    {
                        Type pt = ps[i].ParameterType.IsByRef ? ps[i].ParameterType.GetElementType() : ps[i].ParameterType;
                        if (ps[i].Name == "__instance" && pt.IsInstanceOfType(fs)) args[i] = fs;
                        else if (pt.IsValueType) args[i] = Activator.CreateInstance(pt);
                    }
                    try
                    {
                        pm.Invoke(null, args);
                        n++;
                        report.AppendLine($"  メニューの当て直し: FejdStartup.{name} ← {pm.DeclaringType?.Name}.{pm.Name}");
                    }
                    catch (Exception e)
                    {
                        report.AppendLine($"  メニューの当て直しで例外: {pm.DeclaringType?.Name}.{pm.Name} … {(e.InnerException ?? e).Message}");
                        LoaderPlugin.Log.LogWarning($"[EverheimLoader] メニューの当て直しで例外: {pm.DeclaringType?.Name}.{pm.Name} ({(e.InnerException ?? e).Message})");
                    }
                }
            }
            return n;
        }

        public static int CountPatches(Assembly asm)
        {
            if (asm == null) return 0;
            int n = 0;
            foreach (MethodBase mb in Harmony.GetAllPatchedMethods().ToList())
            {
                Patches info = Harmony.GetPatchInfo(mb);
                if (info == null) continue;
                foreach (Patch p in AllPatches(info))
                    if (p?.PatchMethod?.DeclaringType?.Assembly == asm) n++;
            }
            return n;
        }

        private static IEnumerable<Patch> AllPatches(Patches info)
        {
            return info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers).Concat(info.ILManipulators);
        }

        private static int Unpatch(Assembly oldAsm, HashSet<string> keep, StringBuilder report)
        {
            int n = 0;
            foreach (MethodBase mb in Harmony.GetAllPatchedMethods().ToList())
            {
                Patches info = Harmony.GetPatchInfo(mb);
                if (info == null) continue;
                List<Patch> all = AllPatches(info).Where(p => p != null).ToList();
                // 2026-11-14: Harmony は1件外すたびに関数を作り直す（3151 件で約62秒固まった）。
                // 持ち主の書き換えが全部古い Everheim のものなら、その持ち主の分を1回で外す（作り直しは持ち主ごとに1回）。
                foreach (var g in all.Where(p => p.PatchMethod?.DeclaringType?.Assembly == oldAsm).GroupBy(p => p.owner).ToList())
                {
                    if (keep.Contains(g.Key)) { report.AppendLine($"  残した: {mb.DeclaringType?.Name}.{mb.Name} ← {g.Key}"); continue; }
                    bool allOld = all.Where(p => p.owner == g.Key).All(p => p.PatchMethod?.DeclaringType?.Assembly == oldAsm);
                    try
                    {
                        if (allOld) { new Harmony(g.Key).Unpatch(mb, HarmonyPatchType.All, g.Key); n += g.Count(); }
                        else foreach (Patch p in g) { new Harmony(p.owner).Unpatch(mb, p.PatchMethod); n++; }
                    }
                    catch (Exception e) { LoaderPlugin.Log.LogWarning($"[EverheimLoader] パッチを外せなかった: {mb.DeclaringType?.Name}.{mb.Name} ({e.Message})"); }
                }
            }
            return n;
        }

        /// <summary>Unity の静的なイベントの受け手のうち、古いアセンブリのものを外す。</summary>
        private static int CleanUnityEvents(Assembly oldAsm)
        {
            int n = 0;
            var targets = new[]
            {
                (typeof(Application), "s_LogCallbackHandler"), (typeof(Application), "s_LogCallbackHandlerThreaded"),
                (typeof(SceneManager), "sceneLoaded"), (typeof(SceneManager), "sceneUnloaded"), (typeof(SceneManager), "activeSceneChanged"),
            };
            foreach (var (type, name) in targets)
            {
                FieldInfo fi = AccessTools.Field(type, name);
                if (fi == null || !typeof(Delegate).IsAssignableFrom(fi.FieldType)) continue;
                var d = fi.GetValue(null) as Delegate;
                if (d == null) continue;
                Delegate kept = null;
                foreach (Delegate one in d.GetInvocationList())
                {
                    if (one.Method?.DeclaringType?.Assembly == oldAsm) { n++; continue; }
                    kept = Delegate.Combine(kept, one);
                }
                fi.SetValue(null, kept);
            }
            return n;
        }

        /// <summary>
        /// 場面と常駐の物（Everheim 自身が作った物）の古い部品は消す（新しい中身の Awake が作り直す）。
        /// プレハブ（場面に無い物）の古い部品は消さずに assetComps へ集め、新しい型へ移し替える（StaticCarry.MigrateComponents）。
        /// 🔴 消すと「済み」の控え（TrollCombat.Tuned など）が指す物が「古い部品を持っていた物」になって引き継げず、
        ///    新しい中身がプレハブの数値をもう一度いじる（2026-11-14 の試験: トロルの技が 11 → 12・ボスの加速が ×1.25 もう一度）。
        /// </summary>
        private static int DestroyComponents(Assembly oldAsm, HashSet<GameObject> tainted, List<Component> assetComps)
        {
            int n = 0;
            foreach (Component c in Resources.FindObjectsOfTypeAll<Component>())
            {
                if (c == null || c.GetType().Assembly != oldAsm) continue;
                GameObject go = c.gameObject;
                bool asset = !go.scene.IsValid() && (go.hideFlags & HideFlags.DontSave) == 0;
                if (asset) { assetComps.Add(c); continue; }
                tainted.Add(go);
                try
                {
                    UnityEngine.Object.DestroyImmediate(c, asset);
                    n++;
                }
                catch (Exception e) { LoaderPlugin.Log.LogWarning($"[EverheimLoader] 部品を消せなかった: {go.name}/{c.GetType().Name} ({e.Message})"); }
            }
            return n;
        }

        private static void DestroyLogSource(BaseUnityPlugin p)
        {
            try
            {
                var src = AccessTools.Property(typeof(BaseUnityPlugin), "Logger")?.GetValue(p) as BepInEx.Logging.ILogSource;
                if (src != null) BepInEx.Logging.Logger.Sources.Remove(src);
            }
            catch { }
        }

        private static void CallStatic(Assembly asm, string typeName, string method)
        {
            try { asm.GetType(typeName)?.GetMethod(method, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(null, null); }
            catch (Exception e) { LoaderPlugin.Log.LogWarning($"[EverheimLoader] {typeName}.{method} が落ちた: {(e.InnerException ?? e).Message}"); }
        }

        private static IEnumerable<string> ReadStaticStrings(Assembly asm, string typeName, string field)
        {
            try
            {
                var v = asm.GetType(typeName)?.GetField(field, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null) as string[];
                return v ?? new string[0];
            }
            catch { return new string[0]; }
        }

        public static string Short(string sha) => string.IsNullOrEmpty(sha) ? "?" : sha.Substring(0, Math.Min(8, sha.Length));
    }
    /// <summary>
    /// 入れ替えの間だけ、Harmony が関数を作り直すのを後回しにする（2026-11-14）。
    ///
    /// 作者の言葉:「問題は繁栄のさせ方でしょ？1件ずつやらなければいいじゃん」
    ///
    /// Harmony は Patch・Unpatch を1回呼ぶたびに PatchFunctions.UpdateWrapper で関数を作り直す。
    /// 古い Everheim を外して新しい Everheim を当てると、同じ関数を何度も作り直すことになる（3151 件で約62秒固まった）。
    /// 入れ替えの間は UpdateWrapper を止めて触った関数だけ控え、最後に1関数1回だけ作り直す。
    /// 書き換えの中身（PatchInfo）は Harmony が控えに直接書くので、最後に作り直せば同じ結果になる。
    /// </summary>
    internal static class BatchRebuild
    {
        private static bool _installed, _active;
        private static readonly List<MethodBase> Pending = new List<MethodBase>();
        private static readonly HashSet<MethodBase> Seen = new HashSet<MethodBase>();
        private static MethodInfo _update, _addReplacement;

        internal static void Begin()
        {
            try
            {
                if (!_installed)
                {
                    _installed = true;
                    _update = AccessTools.Method("HarmonyLib.PatchFunctions:UpdateWrapper");
                    _addReplacement = AccessTools.Method("HarmonyLib.Public.Patching.PatchManager:AddReplacementOriginal");
                    if (_update == null || _addReplacement == null) { LoaderPlugin.Log.LogWarning("[EverheimLoader] まとめて作り直す仕組みを付けられなかった（Harmony の中が違う）。1件ずつ作り直す"); return; }
                    new Harmony("evar.everheim.loader.batch").Patch(_update, prefix: new HarmonyMethod(typeof(BatchRebuild), nameof(Prefix)));
                }
                if (_update == null || _addReplacement == null) return;
                Pending.Clear(); Seen.Clear();
                _active = true;
            }
            catch (Exception e) { _active = false; LoaderPlugin.Log.LogWarning($"[EverheimLoader] まとめて作り直す仕組みを付けられなかった: {e.Message}。1件ずつ作り直す"); }
        }

        private static bool Prefix(MethodBase original, ref MethodInfo __result)
        {
            if (!_active || original == null) return true;
            if (Seen.Add(original)) Pending.Add(original);
            __result = null;   // PatchManager.AddReplacementOriginal は null を無視する
            return false;
        }

        /// <summary>止めていた作り直しを、触った関数ごとに1回だけ行う。作り直した数を返す。</summary>
        internal static int End(StringBuilder report)
        {
            if (!_active) return 0;
            _active = false;
            int n = 0;
            foreach (MethodBase mb in Pending)
            {
                try
                {
                    object info = typeof(Harmony).Assembly.GetType("HarmonyLib.Public.Patching.PatchManager")
                        .GetMethod("ToPatchInfo", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { mb });
                    var replacement = _update.Invoke(null, new[] { mb, info }) as MethodInfo;
                    _addReplacement.Invoke(null, new object[] { mb, replacement });
                    n++;
                }
                catch (Exception e)
                {
                    Exception x = e.InnerException ?? e;
                    report?.AppendLine($"  作り直せなかった: {mb.DeclaringType?.Name}.{mb.Name} … {x.Message}");
                    LoaderPlugin.Log.LogWarning($"[EverheimLoader] 作り直せなかった: {mb.DeclaringType?.Name}.{mb.Name} ({x.Message})");
                }
            }
            Pending.Clear(); Seen.Clear();
            return n;
        }
    }
}
