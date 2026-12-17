using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 専用サーバーの起動のついでに、cfg に書いたコンソールのコマンドを1回だけ流す（2026-11-24）。
    ///
    /// 作者の言葉:「ワールドの資材などを再構築できる？」「時間で少しずつ戻るようにするけど、今はサーバー一度にコマンドで作りなおして」
    ///
    /// 何のため: Upgrade World の `vegetation_reset`（切った木・割った岩・掘った鉱床を、生成したときの位置へ作り直す）を、
    /// 誰もゲームに入らずに本番の専用サーバーで流す。Upgrade World は Root users が空なら専用サーバー自身（"-1"）に許すので、
    /// サーバーの Console.instance.TryRunCommand で流せる（Upgrade World の Helper.IsClient・Settings.IsRoot を読んで確かめた）。
    ///
    /// 作り:
    ///   ・cfg `[302_ServerCommandOnce] Token` が空なら何もしない。記録（BepInEx/config/Everheim/server_cmd_&lt;ワールド名&gt;.txt）と
    ///     同じ印なら走らせない。印を変えれば、次の起動でもう1回。
    ///   ・起動して StartDelaySec 秒たったら、植生の数（ZoneSystem.m_vegetation の名前）・人の置いた物（creator あり）・
    ///     空の上（y&gt;4000＝ダンジョンの中）の物 を数えて出し、`Commands`（; 区切り）を順に流す。
    ///   ・Upgrade World の実行キュー（UpgradeWorld.Executor.GetOperations）が空になったら、もう一度数えて差を出し、
    ///     ワールドを保存して記録を書き、英字の目印 `SERVER_CMD_END` を出す。
    ///   ・コマンドの出力（Terminal.AddString）は、走っている間だけログへも写す。
    /// </summary>
    internal static class ServerCommandOnce
    {
        internal const string Tag = "[Everheim/一度だけのコマンド]";
        private const string Section = "302_ServerCommandOnce";
        internal const string EndMark = "SERVER_CMD_END";   // 🔴 英字だけ（verify_boot.ps1 の目印）

        private static ConfigEntry<string> _commands, _token;
        private static ConfigEntry<int> _delay;
        private enum Phase { Unbound, Idle, Waiting, Running, Done }
        private static Phase _phase = Phase.Unbound;
        private static float _startAt, _nextPoll;
        private static int _emptyPolls;
        private static Dictionary<string, int> _before;
        internal static bool Echo;

        internal static void Bind()
        {
            if (_phase != Phase.Unbound) return;
            _phase = Phase.Idle;
            try
            {
                ConfigFile cfg = BepInEx.Bootstrap.Chainloader.PluginInfos[Plugin.PluginGuid].Instance.Config;
                _token = cfg.Bind(Section, "Token", "",
                    "専用サーバーの起動のついでに Commands を1回だけ流す印。空なら何もしない。前と違う印を書けば次の起動でもう1回流す（記録は BepInEx/config/Everheim/server_cmd_<ワールド名>.txt）。");
                _commands = cfg.Bind(Section, "Commands", "",
                    "流すコンソールのコマンド（; 区切り）。例: vegetation_reset ignore=Skull1 start（Upgrade World。ゲームで無効の植生の行は、この仕組みが無効のままにする）。");
                _delay = cfg.Bind(Section, "StartDelaySec", 30, "起動してから流すまでの秒数。");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag} cfg を読めなかった: {e.Message}"); }
        }

        internal static void Tick()
        {
            if (_phase == Phase.Unbound || _phase == Phase.Done) return;
            if (ZNet.instance == null || !ZNet.instance.IsServer() || !ZNet.instance.IsDedicated()) return;
            if (ZoneSystem.instance == null || ZDOMan.instance == null || ZNetScene.instance == null) return;

            if (_phase == Phase.Idle)
            {
                string token = (_token?.Value ?? "").Trim();
                if (token.Length == 0) { _phase = Phase.Done; return; }
                string done = "";
                try { if (File.Exists(RecordPath())) done = File.ReadAllText(RecordPath()).Trim(); } catch (Exception) { }
                if (done == token) { Plugin.Log.LogInfo($"{Tag} 印 {token} は済んでいる（{RecordPath()}）。今回は流さない"); _phase = Phase.Done; return; }
                _startAt = Time.time + Math.Max(5, _delay?.Value ?? 30);
                _phase = Phase.Waiting;
                Plugin.Log.LogInfo($"{Tag} 新しい印 {token}（前 {(done.Length > 0 ? done : "なし")}）。{Math.Max(5, _delay?.Value ?? 30)} 秒後に流す: {_commands?.Value}");
                return;
            }

            if (_phase == Phase.Waiting)
            {
                if (Time.time < _startAt) return;
                WriteVegetationIds();
                _before = Count("前");
                PatchUpgradeWorld();
                Terminal.m_cheat = true;   // Upgrade World の RPC_Do_Command と同じ（サーバーは既定でチートが切れている）
                Echo = true;
                foreach (string raw in (_commands?.Value ?? "").Split(';'))
                {
                    string c = raw.Trim();
                    if (c.Length == 0) continue;
                    Plugin.Log.LogInfo($"{Tag} 流す: {c}");
                    try { if (!WildCull.TryRun(c) && !ZonePurge.TryRun(c)) global::Console.instance.TryRunCommand(c); }
                    catch (Exception e) { Plugin.Log.LogError($"{Tag} 落ちた: {c}: {e}"); }
                }
                _phase = Phase.Running;
                _nextPoll = Time.time + 5f;
                return;
            }

            if (_phase == Phase.Running)
            {
                if (Time.time < _nextPoll) return;
                _nextPoll = Time.time + 2f;
                int left = QueuedOperations();
                if (left > 0) { _emptyPolls = 0; return; }
                if (++_emptyPolls < 3) return;   // 6秒続けて空なら終わり
                Echo = false;
                var after = Count("後");
                foreach (string k in _before.Keys.Union(after.Keys).OrderBy(k => k))
                {
                    _before.TryGetValue(k, out int b); after.TryGetValue(k, out int a);
                    Plugin.Log.LogInfo($"{Tag} 前→後 {k}: {b} → {a}（{(a - b >= 0 ? "+" : "")}{a - b}）");
                }
                try
                {
                    ZNet.instance.Save(false);
                    Directory.CreateDirectory(Path.GetDirectoryName(RecordPath()));
                    File.WriteAllText(RecordPath(), (_token?.Value ?? "").Trim());
                }
                catch (Exception e) { Plugin.Log.LogError($"{Tag} 保存か記録で落ちた: {e.Message}"); }
                Plugin.Log.LogInfo($"{Tag} 済んだ。保存を始め、記録を書いた（{RecordPath()}）。{EndMark}");
                _phase = Phase.Done;
            }
        }

        /// <summary>
        /// 🔴 Upgrade World の植生の作り直しは、OnStart で植生の表を写し、対象の名前の行を全部 m_enable=true にする
        /// （id を渡さないと全部の名前が対象＝VegetationIdParameters.Valid・VegetationOperation.OnStart を読んで確かめた）。
        /// そのままだと、ゲームで無効の行（拾える錫・海の雲など）まで置く（複製で Pickable_Tin が 0→19380）。
        /// 名前で選ぶと、有効と無効の行が混ざる名前（Pinetree_01・Rock_3 など12件）を作り直せない。
        /// そこで OnStart の後に、写しの各行の m_enable を「元の表の同じ行が有効か」とかけ合わせて戻す（行ごと・名前を見ない）。
        /// </summary>
        private static bool _uwPatched;
        private static void PatchUpgradeWorld()
        {
            if (_uwPatched) return;
            _uwPatched = true;
            Type t = AccessTools.TypeByName("UpgradeWorld.VegetationOperation");
            MethodInfo m = t == null ? null : AccessTools.Method(t, "OnStart");
            if (m == null) { Plugin.Log.LogWarning($"{Tag} Upgrade World の VegetationOperation.OnStart が見つからない。無効の植生まで置かれる"); return; }
            Plugin.HarmonyInstance.Patch(m, postfix: new HarmonyMethod(typeof(ServerCommandOnce), nameof(KeepDisabled)));
            Plugin.Log.LogInfo($"{Tag} Upgrade World の植生の作り直しが、無効の行を有効にしないようにした");
        }

        private static void KeepDisabled(object __instance)
        {
            Type t = __instance.GetType();
            var copy = AccessTools.Field(t, "Vegetation")?.GetValue(null) as IList;
            var orig = AccessTools.Field(t, "OriginalVegetation")?.GetValue(null) as IList;
            if (copy == null || orig == null || copy.Count != orig.Count) { Plugin.Log.LogWarning($"{Tag} 植生の表を読めなかった（無効の行も置かれる）"); return; }
            int off = 0;
            for (int i = 0; i < copy.Count; i++)
            {
                var c = copy[i] as ZoneSystem.ZoneVegetation; var o = orig[i] as ZoneSystem.ZoneVegetation;
                if (c == null || o == null || o.m_enable || !c.m_enable) continue;
                c.m_enable = false; off++;
            }
            Plugin.Log.LogInfo($"{Tag} 植生の表 {copy.Count} 行のうち、ゲームで無効の {off} 行を無効のままにした");
        }

        private static string RecordPath()
        {
            string world = ZNet.instance != null ? ZNet.instance.GetWorldName() : "world";
            foreach (char c in Path.GetInvalidFileNameChars()) world = world.Replace(c, '_');
            return Path.Combine(BepInEx.Paths.ConfigPath, "Everheim", "server_cmd_" + world + ".txt");
        }

        /// <summary>Upgrade World の実行キューの長さ（無ければ 0）。</summary>
        private static int QueuedOperations()
        {
            try
            {
                Type t = AccessTools.TypeByName("UpgradeWorld.Executor");
                if (t == null) return 0;
                var ops = AccessTools.Method(t, "GetOperations")?.Invoke(null, null) as ICollection;
                return ops?.Count ?? 0;
            }
            catch (Exception) { return 0; }
        }

        private static HashSet<int> VegetationHashes(out Dictionary<int, string> names)
        {
            names = new Dictionary<int, string>();
            foreach (var v in ZoneSystem.instance.m_vegetation)
            {
                if (v?.m_prefab == null) continue;
                foreach (string n in new[] { v.m_prefab.name, v.m_prefab.name + "_frac" })
                    names[n.GetStableHashCode()] = n;
            }
            return new HashSet<int>(names.Keys);
        }

        private static void WriteVegetationIds()
        {
            try
            {
                VegetationHashes(out var names);
                string path = Path.Combine(BepInEx.Paths.ConfigPath, "Everheim", "vegetation_ids.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllLines(path, names.Values.Distinct().OrderBy(s => s));
                Plugin.Log.LogInfo($"{Tag} 植生の名前 {names.Count} 件を書いた: {path}");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag} 植生の名前を書けなかった: {e.Message}"); }
        }

        /// <summary>数える: 植生（地上・空の上）・名前ごとの上位・人の置いた物・空の上の物の総数・生成器。</summary>
        private static Dictionary<string, int> Count(string label)
        {
            var veg = VegetationHashes(out var names);
            var r = new Dictionary<string, int>();
            void Add(string k, int n = 1) { r.TryGetValue(k, out int v); r[k] = v + n; }
            int creator = ZDOVars.s_creator;
            var all = Traverse.Create(ZDOMan.instance).Field("m_objectsByID").GetValue() as IDictionary;
            if (all == null) { Plugin.Log.LogWarning($"{Tag} m_objectsByID を読めなかった"); return r; }
            foreach (ZDO z in all.Values)
            {
                if (z == null) continue;
                bool sky = z.GetPosition().y > 4000f;
                if (sky) Add("空の上の物（全部）");
                if (z.GetLong(creator) != 0L) Add("人の置いた物（creator あり）");
                if (!veg.Contains(z.GetPrefab())) continue;
                string n = names[z.GetPrefab()];
                Add(sky ? "植生（空の上）" : "植生（地上）");
                Add((sky ? "空の上:" : "") + Kind(n));
                if (sky) Add("空の上の植生:" + n);
            }
            Plugin.Log.LogInfo($"{Tag} {label}: " + string.Join(" / ", r.Where(kv => !kv.Key.StartsWith("空の上の植生:")).Select(kv => $"{kv.Key}={kv.Value}")));
            return r;
        }

        private static string Kind(string n)
        {
            string s = n.ToLowerInvariant();
            if (s.Contains("minerock") || s.Contains("copper") || s.Contains("tin") || s.Contains("silver") || s.Contains("obsidian")
                || s.Contains("ore") || s.Contains("vein") || s.Contains("iron") || s.Contains("flametal") || s.Contains("blackmarble"))
                return "鉱床";
            if (s.Contains("rock") || s.Contains("boulder") || s.Contains("stone")) return "岩";
            if (s.Contains("tree") || s.Contains("beech") || s.Contains("birch") || s.Contains("oak") || s.Contains("pine")
                || s.Contains("fir") || s.Contains("ygga") || s.Contains("shoot") || s.Contains("ashwood") || s.Contains("log"))
                return "木";
            if (s.StartsWith("pickable") || s.Contains("bush") || s.Contains("mushroom")) return "拾う物";
            return "その他";
        }
    }

    [HarmonyPatch(typeof(ZoneSystem), "Start")]
    public static class ServerCommandOnce_ZoneSystem_Start
    {
        private static void Postfix() => ServerCommandOnce.Bind();
    }

    [HarmonyPatch(typeof(ZoneSystem), "Update")]
    public static class ServerCommandOnce_ZoneSystem_Update
    {
        private static void Postfix()
        {
            try { ServerCommandOnce.Tick(); }
            catch (Exception e) { FirstN.Log("server_cmd_once", 3, $"{ServerCommandOnce.Tag} 見回りで落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Terminal), nameof(Terminal.AddString), new[] { typeof(string) })]
    public static class ServerCommandOnce_Terminal_AddString
    {
        private static void Postfix(string text)
        {
            if (ServerCommandOnce.Echo) Plugin.Log.LogInfo($"{ServerCommandOnce.Tag} 出力: {text}");
        }
    }
}
