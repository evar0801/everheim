using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 指示のファイル（節 `115_DevInbox`）。遊んでいる最中に Claude がファイルへ1行書くと、作者のゲームが数秒以内に実行する。
    ///
    /// 作者の言葉（2026-11-14）:「貴方に指示すればアイテムを出したりなどのデバッグもできる環境になった？」
    ///   →「Everheimに作っておいて。あまり外のmodに依存するとよくないからね」
    ///
    /// 🔴 外の mod（Server_devcommands・devcommands）を使わない。アイテム・スキル・生き物は Everheim がゲームの関数を直接呼ぶ。
    /// 🔴 動くのは「サーバーが許す（ServerConfig の diOn＝1＝サーバーの `115_DevInbox.Enabled`・既定 true）」かつ「自分の端末に印のファイル `BepInEx/EverheimDev/enabled` がある」ときだけ。
    ///   作者の言葉:「検証用だけじゃなくていい。そういうのがあったとき、いざというとき融通が利くでしょ？クリエイティブとスペクテイターがないマイクラサーバー運営みたいできついでしょ？」
    ///   → 本番のサーバーも許す。印のファイルは作者の端末にだけ置く。
    ///   🔴 印と指示のファイルを BepInEx/config に置かない: release.py は本番プロファイルの BepInEx/config を版に入れて全員へ配るので、置くと友人にも届く。
    ///
    /// ファイル（作者の端末だけ・BepInEx/EverheimDev/）:
    ///   enabled        印（中身は何でもよい）。これが無い端末では何もしない
    ///   inbox.txt      Claude が書く。1行＝1つ。読んだら空にする
    ///   inbox_log.txt  ゲームが書く。実行した結果（Claude が読む）
    ///
    /// 指示（# で始まる行は読まない）:
    ///   give  &lt;アイテムの内部名&gt; [数] [品質]     持ち物へ入れる（入らなければ足元に落とす）
    ///   skill &lt;スキル名|all&gt; &lt;レベル&gt;           スキルのレベルをその値にする（Swords・Knives… の英語名か番号）
    ///   spawn &lt;生き物の内部名&gt; [数] [星]       5m 前に出す（星 0〜）
    ///   heal                                   体力・スタミナ・エイトルを満タンにする
    ///   find  &lt;語&gt;                            アイテムと生き物の内部名を、日本語名つきで探す（最大30件）
    ///   pos                                    いまの位置と、持っている武器・そのスキルのレベルを書く
    /// 書き方は tools/inbox.py。
    /// </summary>
    internal static class DevInboxConfig
    {
        public const string Section = "115_DevInbox";

        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "サーバーが指示のファイル（BepInEx/EverheimDev/inbox.txt）を許すか。サーバーの値が全員に配られる。\n" +
                "実際に動くのは、端末に印のファイル BepInEx/EverheimDev/enabled がある人だけ（作者の端末）。");
            ServerConfig.Register("diOn", () => Enabled.Value ? "1" : "0");
        }

        public static bool IsOn() => File.Exists(DevInbox.MarkerPath) && ServerConfig.GetString("diOn", "0") == "1"   // 合図を配らない古いサーバーでは動かない
            && AdminStatus.LocalIsAdmin();   // 116_GameModes と同じ権限（adminlist.txt をサーバーに聞く）
    }

    internal static class DevInbox
    {
        internal const string Tag = "[DevInbox]";
        private static float _next;
        private static bool _readyLogged;
        private static readonly MethodInfo GetSkill = AccessTools.Method(typeof(Skills), "GetSkill");
        private static readonly MethodInfo SaveDrop = AccessTools.Method(typeof(ItemDrop), "Save");

        private static string Dir => Path.Combine(Paths.BepInExRootPath, "EverheimDev");
        internal static string MarkerPath => Path.Combine(Dir, "enabled");
        private static string InboxPath => Path.Combine(Dir, "inbox.txt");
        private static string LogPath => Path.Combine(Dir, "inbox_log.txt");

        internal static void Tick(Player p)
        {
            if (p != Player.m_localPlayer || Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 1f;
            if (!DevInboxConfig.IsOn()) return;
            if (!_readyLogged)
            {
                _readyLogged = true;
                Directory.CreateDirectory(Dir);
                if (!File.Exists(InboxPath)) File.WriteAllText(InboxPath, "", new UTF8Encoding(false));
                Write("ready（指示のファイルを読み始めた）");
            }
            if (!File.Exists(InboxPath) || new FileInfo(InboxPath).Length == 0) return;
            string[] lines;
            try
            {
                lines = File.ReadAllLines(InboxPath, Encoding.UTF8);
                File.WriteAllText(InboxPath, "", new UTF8Encoding(false));
            }
            catch (IOException) { return; }   // Claude が書いている最中。次の1秒で読む
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                string result;
                try { result = Run(p, line); }
                catch (Exception e) { result = "失敗: " + e.GetType().Name + ": " + e.Message; }
                Write(line + " → " + result);
            }
        }

        private static void Write(string s)
        {
            string row = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "\t" + s;
            try { File.AppendAllText(LogPath, row + "\n", new UTF8Encoding(false)); } catch (IOException) { }
            Plugin.Log.LogInfo($"{Tag} {s}");
        }

        private static int Int(string[] a, int i, int def) =>
            a.Length > i && int.TryParse(a[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : def;

        internal static string Run(Player p, string line)
        {
            string[] a = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            switch (a[0].ToLowerInvariant())
            {
                case "give": return Give(p, a);
                case "skill": return Skill(p, a);
                case "spawn": return Spawn(p, a);
                case "heal": return Heal(p);
                case "find": return Find(a);
                case "pos": return Pos(p);
                default: return "知らない指示（give・skill・spawn・heal・find・pos）";
            }
        }

        private static string Give(Player p, string[] a)
        {
            if (a.Length < 2) return "書き方: give <内部名> [数] [品質]";
            GameObject prefab = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(a[1]) : null;
            ItemDrop drop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
            if (drop == null) return "そのアイテムが無い（find で探す）";
            int count = Mathf.Max(1, Int(a, 2, 1));
            int quality = Mathf.Clamp(Int(a, 3, 1), 1, Mathf.Max(1, drop.m_itemData.m_shared.m_maxQuality));
            int max = Mathf.Max(1, drop.m_itemData.m_shared.m_maxStackSize);
            int left = count, dropped = 0;
            while (left > 0)
            {
                int n = Mathf.Min(left, max);
                ItemDrop.ItemData got = p.GetInventory().AddItem(prefab.name, n, quality, 0, 0L, "", false);
                if (got == null)
                {
                    Vector3 at = p.transform.position + p.transform.forward * 1.5f + Vector3.up;
                    ItemDrop d = UnityEngine.Object.Instantiate(prefab, at, Quaternion.identity).GetComponent<ItemDrop>();
                    d.m_itemData.m_stack = n;
                    d.m_itemData.m_quality = quality;
                    SaveDrop?.Invoke(d, null);   // ZDO へ数と品質を書く（Save は private）
                    dropped += n;
                }
                left -= n;
            }
            return $"{Name(drop.m_itemData.m_shared.m_name)} ×{count}（品質 {quality}）" + (dropped > 0 ? $"・持ちきれず {dropped} を足元に落とした" : "");
        }

        private static string Skill(Player p, string[] a)
        {
            if (a.Length < 3 || !float.TryParse(a[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float lv)) return "書き方: skill <名前|all> <レベル>";
            lv = Mathf.Clamp(lv, 0f, 100f);
            Skills s = p.GetSkills();
            var types = new List<Skills.SkillType>();
            if (a[1].Equals("all", StringComparison.OrdinalIgnoreCase))
                types.AddRange(s.GetSkillList().Select(x => x.m_info.m_skill));
            else if (Enum.TryParse(a[1], true, out Skills.SkillType st) || (int.TryParse(a[1], out int num) && (st = (Skills.SkillType)num) != 0))
                types.Add(st);
            else
            {
                var hit = s.GetSkillList().FirstOrDefault(x => string.Equals(x.m_info.m_skill.ToString(), a[1], StringComparison.OrdinalIgnoreCase));
                if (hit == null) return "そのスキルが無い（Swords・Knives・Clubs・Polearms・Spears・Axes・Bows・Crossbows・Unarmed・Pickaxes・ElementalMagic・BloodMagic…）";
                types.Add(hit.m_info.m_skill);
            }
            foreach (Skills.SkillType t in types)
            {
                if (GetSkill.Invoke(s, new object[] { t }) is Skills.Skill sk) { sk.m_level = lv; sk.m_accumulator = 0f; }
            }
            return $"{types.Count} 個のスキルを {lv:0.#} にした";
        }

        private static string Spawn(Player p, string[] a)
        {
            if (a.Length < 2) return "書き方: spawn <内部名> [数] [星]";
            GameObject prefab = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(a[1]) : null;
            if (prefab == null) return "その生き物が無い（find で探す）";
            int count = Mathf.Clamp(Int(a, 2, 1), 1, 20);
            int stars = Mathf.Clamp(Int(a, 3, 0), 0, 10);
            for (int i = 0; i < count; i++)
            {
                Vector3 at = p.transform.position + p.transform.forward * 5f + UnityEngine.Random.insideUnitSphere * 1.5f;
                at.y = p.transform.position.y + 0.5f;
                GameObject go = UnityEngine.Object.Instantiate(prefab, at, Quaternion.identity);
                Character c = go.GetComponent<Character>();
                if (c != null && stars > 0) c.SetLevel(stars + 1);
            }
            Character info = prefab.GetComponent<Character>();
            return $"{(info != null ? Name(info.m_name) : prefab.name)} ×{count}" + (stars > 0 ? $"（星 {stars}）" : "");
        }

        private static string Heal(Player p)
        {
            p.SetHealth(p.GetMaxHealth());
            p.AddStamina(p.GetMaxStamina());
            p.AddEitr(p.GetMaxEitr());
            return "満タンにした";
        }

        private static string Find(string[] a)
        {
            if (a.Length < 2) return "書き方: find <語>";
            string q = string.Join(" ", a.Skip(1));
            var rows = new List<string>();
            if (ObjectDB.instance != null)
                foreach (GameObject go in ObjectDB.instance.m_items)
                {
                    ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                    if (d == null) continue;
                    string jp = Name(d.m_itemData.m_shared.m_name);
                    if (go.name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || jp.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                        rows.Add($"item:{go.name}={jp}");
                }
            if (ZNetScene.instance != null)
                foreach (GameObject go in ZNetScene.instance.m_prefabs)
                {
                    Character c = go != null ? go.GetComponent<Character>() : null;
                    if (c == null) continue;
                    string jp = Name(c.m_name);
                    if (go.name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || jp.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                        rows.Add($"mob:{go.name}={jp}");
                }
            return rows.Count == 0 ? "見つからない" : $"{rows.Count} 件: " + string.Join(" / ", rows.Take(30));
        }

        private static string Pos(Player p)
        {
            Vector3 v = p.transform.position;
            ItemDrop.ItemData w = p.GetCurrentWeapon();
            string weapon = w == null ? "なし" : $"{Name(w.m_shared.m_name)}（{w.m_shared.m_skillType} {p.GetSkills().GetSkillLevel(w.m_shared.m_skillType):0.#}）";
            return $"位置 ({v.x:0},{v.y:0},{v.z:0})・武器 {weapon}";
        }

        private static string Name(string token)
        {
            try { return Localization.instance != null ? Localization.instance.Localize(token) : token; }
            catch { return token; }
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class DevInbox_Player_Update
    {
        private static void Postfix(Player __instance)
        {
            try { DevInbox.Tick(__instance); }
            catch (Exception e) { FirstN.Log("di_tick", 3, $"{DevInbox.Tag} 落ちた: {e.Message}"); }
        }
    }
}
