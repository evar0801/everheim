using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 重いフレームの出どころを測る診断（2026-11-14・原因が分かったら切る）。
    ///
    /// 作者の言葉:「クリエイティブで一つ修理するだけでめっちゃラグくなった。ていうかめっちゃラグい。原因の特定の修正だね。」
    ///
    /// ワールドに入ったとき、どれかの mod が Harmony で書き換えている関数すべての前後に時計を付ける（Priority.First の前・Priority.Last の後なので、
    /// 他の mod の書き換えと元の処理をまとめて測る）。フレームが SpikeMs を超えたら、そのフレームで時間を食った関数の上位と GC の回数をログへ出す。
    /// 30秒ごとに、その間に時間を食った関数の上位も出す。入れ子の関数は親にも子にも数えるので、上位は「どの系統が重いか」の目安として読む。
    /// 既定は切。作者の端末の evar.everheim.cfg だけで点ける（サーバーは配らない）。
    /// </summary>
    internal static class LagWatchConfig
    {
        public const string Section = "199_LagWatch";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<int> SpikeMs;
        public static ConfigEntry<string> Scope;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", false,
                "重いフレームの出どころをログへ出す診断。各自の端末の設定。点けるとワールドに入ったときに1回だけ数秒止まる。");
            SpikeMs = config.Bind(Section, "SpikeMs", 80, "このミリ秒を超えたフレームを記録する。");
            Scope = config.Bind(Section, "Scope", "frame",
                "どこに時計を付けるか。frame＝遊んでいるときの全体（毎フレームの処理 Update / CustomUpdate / UpdateAI と、区域の生成・オブジェクトの出し入れ・同期、mod の MonoBehaviour の Update 系）。" +
                "inventory＝持ち物と製作の画面だけ（2026-11-14 の修理のラグの調べ）。" +
                "boss＝生き物・AI・攻撃・飛び道具の関数と、そこへ当たっている各 mod の書き換え（前置き・後置き）を1つずつ（2026-11-19 作者「ボスが出ているときが信じられないぐらい重い」）。" +
                "2026-11-18 作者「ラグが発生する瞬間から逆算して、何が複雑な処理になっているかを調べて」で frame を足した。");
        }
    }

    internal static class LagWatch
    {
        private const string Tag = "[LagWatch]";
        private sealed class Stat { public long Ticks, Max; public int Calls; }

        private static readonly Dictionary<MethodBase, Stat> Frame = new Dictionary<MethodBase, Stat>();
        private static readonly Dictionary<MethodBase, Stat> Window = new Dictionary<MethodBase, Stat>();
        private static bool _installed;
        private static int _spikes, _spikeLogs, _windowFrames, _windowSpikes;
        private static float _windowStart, _lastSpikeLog;
        private static int _gcAtFrame;
        private static float _worstMs;

        internal static void TryInstall()
        {
            if (_installed || LagWatchConfig.Enabled == null) return;
            // evar.everheim.cfg は配布で友人にも届くので、点ける印は作者の端末だけのファイル（BepInEx/EverheimDev/lagwatch.on）でもよい
            // 印は書いてから 48 時間だけ効く（DevMarker.cs・2026-11-27: 11/18〜19 の印が残って E2E とふだんのゲームに時計 1648 個が付いたままだった）
            bool bossMark = DevMarker.Fresh("lagwatch.boss");
            bool marker = DevMarker.Fresh("lagwatch.on") || bossMark;
            if (!LagWatchConfig.Enabled.Value && !marker) return;
            _installed = true;
            Stopwatch sw = Stopwatch.StartNew();
            var h = new Harmony("evar.everheim.lagwatch");
            var pre = new HarmonyMethod(typeof(LagWatch), nameof(Pre)) { priority = Priority.First };
            var post = new HarmonyMethod(typeof(LagWatch), nameof(Post)) { priority = Priority.Last };
            int ok = 0, bad = 0;
            // 2026-11-14: 書き換えられた関数すべて（約1300）に付けると、ワールドを抜けたときの差し替え（Loader）が約62秒固まった。
            // インベントリのカクつきを調べる分だけに絞る（製作の画面・持ち物の格子・説明文・ツールチップ）。
            string scope = (LagWatchConfig.Scope?.Value ?? "frame").Trim().ToLowerInvariant();
            // 作者の端末だけで boss の範囲にする印（cfg は配布で友人にも届くため）
            if (bossMark) scope = "boss";
            _boss = scope == "boss";
            var targets = scope == "inventory" ? InventoryTargets() : _boss ? BossTargets() : FrameTargets();
            foreach (MethodBase m in targets.Distinct().ToList())
            {
                try
                {
                    if (m == null || m.IsAbstract || m.ContainsGenericParameters || m.DeclaringType == null || m.DeclaringType.ContainsGenericParameters) continue;
                    if (m.DeclaringType == typeof(LagWatch) || m.DeclaringType == typeof(Harmony) || m.DeclaringType.Namespace == "HarmonyLib") continue;
                    h.Patch(m, prefix: pre, postfix: post);
                    ok++;
                }
                catch { bad++; }
            }
            AppDomain.CurrentDomain.FirstChanceException += OnFirstChance;   // 握りつぶされた例外も数える
            new GameObject("Everheim_LagWatch").AddComponent<LagWatchTicker>();
            UnityEngine.Object.DontDestroyOnLoad(GameObject.Find("Everheim_LagWatch"));
            _windowStart = Time.unscaledTime;
            _gcAtFrame = GC.CollectionCount(0);
            Plugin.Log.LogInfo($"{Tag} 測り始めた（{(IsServer() ? "サーバー" : "クライアント")}・範囲 {scope}）: 関数 {ok} 個に時計を付けた（付けられなかった {bad}・{sw.ElapsedMilliseconds}ms）。記録する重さ {LagWatchConfig.SpikeMs.Value}ms 超");
        }

        private static bool IsServer() => ZNet.instance != null && ZNet.instance.IsDedicated();

        private static bool _boss;
        private static readonly Dictionary<string, int> _exc = new Dictionary<string, int>();
        private static int _excTotal;

        /// <summary>例外が投げられた瞬間（catch される前）。投げた関数ごとに数える。例外は1回でも重いので、毎フレーム投げては握りつぶす mod を見つける。</summary>
        private static void OnFirstChance(object sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
        {
            try
            {
                Exception x = e.Exception;
                MethodBase site = x?.TargetSite;
                string key = (x?.GetType().Name ?? "?") + " @ " + (site != null ? $"{site.DeclaringType?.Assembly.GetName().Name}:{site.DeclaringType?.Name}.{site.Name}" : "?");
                _exc.TryGetValue(key, out int n);
                _exc[key] = n + 1;
                _excTotal++;
            }
            catch { }
        }

        private static string ExcTop()
        {
            if (_excTotal == 0) return " ｜ 例外 0";
            var sb = new StringBuilder($" ｜ 例外 {_excTotal}:");
            foreach (var kv in _exc.OrderByDescending(x => x.Value).Take(6)) sb.Append($" {kv.Key} ×{kv.Value};");
            return sb.ToString();
        }

        private static readonly Type[] BossTypes =
        {
            typeof(Character), typeof(Humanoid), typeof(MonsterAI), typeof(BaseAI), typeof(Attack), typeof(CharacterAnimEvent),
            typeof(Projectile), typeof(Aoe), typeof(ZSyncAnimation), typeof(SEMan), typeof(SpawnAbility), typeof(VisEquipment), typeof(FootStep),
        };

        /// <summary>
        /// boss の範囲: BossTypes の関数（本体）と、そこへ当たっている書き換えの関数（各 mod の前置き・後置き・後始末）を1つずつ測る。
        /// 書き換えの関数は「mod の名前:クラス.関数」で出るので、どの mod のどの処理が重いかがそのまま読める。
        /// </summary>
        private static List<MethodBase> BossTargets()
        {
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var set = new HashSet<Type>(BossTypes);
            var list = new List<MethodBase>();
            foreach (Type t in BossTypes)
                foreach (MethodInfo m in t.GetMethods(F))
                    if (!m.IsSpecialName && !m.Name.StartsWith("<") && m.GetMethodBody() != null) list.Add(m);
            foreach (MethodBase orig in Harmony.GetAllPatchedMethods().ToList())
            {
                if (orig?.DeclaringType == null || !set.Contains(orig.DeclaringType)) continue;
                Patches info = Harmony.GetPatchInfo(orig);
                if (info == null) continue;
                foreach (Patch p in info.Prefixes.Concat(info.Postfixes).Concat(info.Finalizers))
                    if (p?.PatchMethod != null && p.owner != "evar.everheim.lagwatch") { list.Add(p.PatchMethod); _patchOf[p.PatchMethod] = orig.Name; }
            }
            return list;
        }

        private static readonly Dictionary<MethodBase, string> _patchOf = new Dictionary<MethodBase, string>();

        private static readonly HashSet<string> LoopNames = new HashSet<string>
        {
            "Update", "FixedUpdate", "LateUpdate", "CustomUpdate", "CustomFixedUpdate", "CustomLateUpdate", "UpdateAI",
        };

        /// <summary>
        /// 遊んでいるときの全体: ゲーム本体の毎フレームの処理（名前が LoopNames のもの）と、重くなりやすい区域・オブジェクト・同期の関数、
        /// それに mod の MonoBehaviour の Update 系。時計は他の mod の書き換えの外側に付くので、mod の足した処理も込みで測る。
        /// 入れ子（MonoUpdaters.Update の中の Character.CustomUpdate など）は親にも子にも数える。
        /// </summary>
        private static List<MethodBase> FrameTargets()
        {
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var list = new List<MethodBase>();
            Assembly game = typeof(Player).Assembly;
            foreach (Type t in SafeTypes(game))
                foreach (MethodInfo m in t.GetMethods(F))
                    if (LoopNames.Contains(m.Name) && m.GetMethodBody() != null) list.Add(m);
            var heavy = new Dictionary<Type, string[]>
            {
                { typeof(ZoneSystem), new[] { "SpawnZone", "SpawnLocation", "CreateLocalZones", "CreateGhostZones", "PlaceZoneCtrl" } },
                { typeof(ZNetScene), new[] { "CreateDestroyObjects", "CreateObjects", "CreateObjectsSorted", "RemoveObjects" } },
                { typeof(ZDOMan), new[] { "SendZDOToPeers2", "SendZDOs", "CreateSyncList", "ReleaseNearbyZDOS" } },
                { typeof(ZNet), new[] { "SendPeriodicData", "UpdatePeers", "UpdateSave" } },
                { typeof(Player), new[] { "UpdateKnownRecipesList", "UpdateAvailablePiecesList" } },
                { typeof(Minimap), new[] { "UpdateExplore", "Explore" } },
            };
            foreach (var kv in heavy)
                foreach (MethodInfo m in kv.Key.GetMethods(F))
                    if (kv.Value.Contains(m.Name) && m.GetMethodBody() != null) list.Add(m);
            foreach (var info in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
            {
                Assembly a = info?.Instance?.GetType().Assembly;
                if (a == null || a == game || a == typeof(LagWatch).Assembly) continue;
                foreach (Type t in SafeTypes(a))
                {
                    if (!typeof(MonoBehaviour).IsAssignableFrom(t)) continue;
                    foreach (MethodInfo m in t.GetMethods(F))
                        if (LoopNames.Contains(m.Name) && m.GetMethodBody() != null) list.Add(m);
                }
            }
            return list;
        }

        private static IEnumerable<Type> SafeTypes(Assembly a)
        {
            try { return a.GetTypes(); }
            catch (ReflectionTypeLoadException e) { return e.Types.Where(x => x != null); }
            catch { return Enumerable.Empty<Type>(); }
        }

        /// <summary>持ち物と製作の画面だけ（2026-11-14）。</summary>
        private static List<MethodBase> InventoryTargets()
        {
            var targets = new List<MethodBase>();
            foreach (Type t in new[] { typeof(InventoryGui), typeof(InventoryGrid), typeof(UITooltip) })
                targets.AddRange(t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                    .Where(x => !x.IsAbstract && !x.ContainsGenericParameters && x.GetMethodBody() != null && !x.Name.StartsWith("<") && !x.IsSpecialName));
            targets.AddRange(typeof(ItemDrop.ItemData).GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly)
                .Where(x => x.Name == "GetTooltip" && !x.ContainsGenericParameters));
            foreach (string n in new[] { "GetAvailableRecipes", "HaveRequirements", "UpdateKnownRecipesList", "UpdateAvailablePiecesList" })
                targets.AddRange(typeof(Player).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(x => x.Name == n));
            return targets;
        }

        private static void Pre(out long __state) => __state = Stopwatch.GetTimestamp();

        private static void Post(long __state, MethodBase __originalMethod)
        {
            if (__originalMethod == null) return;
            long d = Stopwatch.GetTimestamp() - __state;
            Add(Frame, __originalMethod, d);
        }

        private static void Add(Dictionary<MethodBase, Stat> dict, MethodBase m, long d)
        {
            if (!dict.TryGetValue(m, out Stat s)) dict[m] = s = new Stat();
            s.Ticks += d;
            s.Calls++;
            if (d > s.Max) s.Max = d;
        }

        private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        private static string Name(MethodBase m)
        {
            if (_patchOf.TryGetValue(m, out string orig))
                return $"[{m.DeclaringType?.Assembly.GetName().Name}] {m.DeclaringType?.Name}.{m.Name}（→{orig}）";
            return $"{m.DeclaringType?.Name}.{m.Name}";
        }

        private static string Top(Dictionary<MethodBase, Stat> dict, int n, int frames)
        {
            var sb = new StringBuilder();
            foreach (var kv in dict.OrderByDescending(x => x.Value.Ticks).Take(n))
            {
                double per = frames > 0 ? Ms(kv.Value.Ticks) / frames : Ms(kv.Value.Ticks);
                sb.Append($" | {Name(kv.Key)} 計{Ms(kv.Value.Ticks):0.#}ms");
                if (frames > 0) sb.Append($"(1フレ{per:0.##})");
                sb.Append($" 最大{Ms(kv.Value.Max):0.#} ×{kv.Value.Calls}");
            }
            return sb.ToString();
        }

        /// <summary>毎フレーム1回。前のフレームの重さと、そのあいだに時間を食った関数を見る。</summary>
        // 2026-11-18: 「武器を持つ瞬間にラグい」の切り分け用。直前2フレーム以内に自分が装備した品を重いフレームの行に添える。
        internal static string LastEquip;
        internal static int LastEquipFrame = -100;
        private static string EquipNote()
        {
            return Time.frameCount - LastEquipFrame <= 2 && LastEquip != null ? $"・装備 {LastEquip}" : "";
        }

        internal static void Tick()
        {
            float ms = Time.unscaledDeltaTime * 1000f;
            int gc = GC.CollectionCount(0);
            int gcd = gc - _gcAtFrame;
            _gcAtFrame = gc;
            _windowFrames++;
            if (ms > _worstMs) _worstMs = ms;
            if (ms > LagWatchConfig.SpikeMs.Value)
            {
                _spikes++;
                _windowSpikes++;
                float now = Time.unscaledTime;
                if (_spikeLogs < 200 && now - _lastSpikeLog > 1f)
                {
                    _spikeLogs++;
                    _lastSpikeLog = now;
                    Plugin.Log.LogInfo($"{Tag} {DateTime.Now:HH:mm:ss} 重いフレーム {ms:0}ms・GC {gcd} 回{EquipNote()}{Top(Frame, 6, 0)}");
                }
            }
            foreach (var kv in Frame) { Stat w; if (!Window.TryGetValue(kv.Key, out w)) Window[kv.Key] = w = new Stat(); w.Ticks += kv.Value.Ticks; w.Calls += kv.Value.Calls; if (kv.Value.Max > w.Max) w.Max = kv.Value.Max; }
            Frame.Clear();

            if (Time.unscaledTime - _windowStart >= 30f)
            {
                float sec = Time.unscaledTime - _windowStart;
                Plugin.Log.LogInfo($"{Tag} {DateTime.Now:HH:mm:ss} 30秒: 平均 {_windowFrames / sec:0} fps・最悪 {_worstMs:0}ms・重いフレーム {_windowSpikes}（通算 {_spikes}）{Top(Window, _boss ? 30 : 10, _windowFrames)}{ExcTop()}");
                if (_boss)   // 書き換えの関数だけの上位（本体の入れ子に埋もれないように）
                    Plugin.Log.LogInfo($"{Tag} {DateTime.Now:HH:mm:ss} 30秒・書き換えだけ{Top(Window.Where(x => _patchOf.ContainsKey(x.Key)).ToDictionary(x => x.Key, x => x.Value), 25, _windowFrames)}");
                _exc.Clear();
                _excTotal = 0;
                Window.Clear();
                _windowFrames = 0;
                _windowSpikes = 0;
                _worstMs = 0f;
                _windowStart = Time.unscaledTime;
            }
        }
    }

    internal sealed class LagWatchTicker : MonoBehaviour
    {
        private void Update()
        {
            try { LagWatch.Tick(); }
            catch (Exception e) { FirstN.Log("lagwatch", 3, $"[LagWatch] 落ちた: {e.Message}"); }
        }
    }

    /// <summary>専用サーバーにはプレイヤーが出ないので、区域の仕組みが始まったところで付ける。</summary>
    [HarmonyPatch(typeof(ZoneSystem), "Start")]
    public static class LagWatch_ZoneSystem_Start
    {
        private static void Postfix()
        {
            if (ZNet.instance == null || !ZNet.instance.IsDedicated()) return;
            try { LagWatch.TryInstall(); }
            catch (Exception e) { Plugin.Log.LogWarning($"[LagWatch] 付けられなかった: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class LagWatch_Player_OnSpawned
    {
        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            try { LagWatch.TryInstall(); }
            catch (Exception e) { Plugin.Log.LogWarning($"[LagWatch] 付けられなかった: {e.Message}"); }
        }
    }
}

namespace Everheim
{
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.EquipItem))]
    internal static class LagWatchEquipMark
    {
        private static void Postfix(Humanoid __instance, ItemDrop.ItemData item, bool __result)
        {
            if (!__result || item == null || __instance != Player.m_localPlayer) return;
            LagWatch.LastEquip = item.m_dropPrefab ? item.m_dropPrefab.name : item.m_shared.m_name;
            LagWatch.LastEquipFrame = Time.frameCount;
        }
    }
}
