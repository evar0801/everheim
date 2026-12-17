using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Kit = Everheim.MagicUI.MagicUiKit;

namespace Everheim
{
    /// <summary>
    /// 序盤の道しるべ（PoC・2026-11-24・枝 claude/jolly-goldberg-c810de・本流へ入れない）。
    /// 作者「ポンポン色んな道が示せられるのが理想」「ガチで誰もフギンの言うこと聞かない。左側に…チュートリアルクエストを用意するのが理想かも」。
    ///
    /// 画面の左に、道（集める・作る・建てる・倒す と、まだ選んでいなければ願う）ごとに「今の目標」を1行ずつ出す。
    /// 目標を満たすと札にチェックが付き、少し置いてから同じ道の次の目標に替わる。全部の道が終われば一覧ごと消える。
    /// 並びは草原〜エイクシュル（V-549 の草原の導線＝革の鎧まで、V-028 の願望）。
    ///
    /// 🔴 達成は「いま持っている数」ではなく一度満たしたかで覚える（木材を使っても戻らない）。
    ///    記録は Player.m_customData に、ワールドの UID ごと（願望と同じ置き方・MeadowsWish.Key）。
    /// 🔴 倒した数は Game.RPC_RegisterKill（殴った人の端末に届く）で数える。エイクシュルはワールドの鍵 defeated_eikthyr でも満たす。
    /// 🔴 画面に読み方の説明は置かない。道の名・目標の名・数・チェックだけ。目標の名は Localization（バニラの言い回し）から引く。
    /// </summary>
    internal static class EarlyGuide
    {
        internal const string Tag = "[EarlyGuide]";
        /// <summary>PoC なので設定の節は作らない（Plugin.cs を触らない）。止めるなら false にしてビルドし直す。</summary>
        internal const bool Enabled = true;
        private const string KeyPrefix = "everheim_guide_";
        private const float HoldDone = 2.5f;     // チェックを見せておく秒
        private const float Tick = 0.5f;

        internal enum K { Item, Have, Kill, Station, StationLevel, Fire, Bed, Wish, BossKey }

        internal sealed class Goal
        {
            public string Id, Path, Ref, Fallback; public K Kind; public int Need;
            public Goal(string path, string id, K kind, string reference, int need, string fallback)
            { Path = path; Id = id; Kind = kind; Ref = reference; Need = need; Fallback = fallback; }
        }

        /// <summary>道の並び（上から）。各道の目標は左から順に1つずつ出る。</summary>
        internal static readonly string[] Paths = { "願う", "集める", "作る", "建てる", "倒す" };

        internal static readonly Goal[] Goals =
        {
            new Goal("願う",   "wish",      K.Wish,         "",                   1, "願望"),

            new Goal("集める", "wood",      K.Item,         "Wood",              10, "木材"),
            new Goal("集める", "stone",     K.Item,         "Stone",             10, "石"),
            new Goal("集める", "flint",     K.Item,         "Flint",              5, "火打ち石"),
            new Goal("集める", "deerhide",  K.Item,         "DeerHide",           5, "鹿の皮"),
            new Goal("集める", "scraps",    K.Item,         "LeatherScraps",     10, "革の切れ端"),
            new Goal("集める", "trophydeer",K.Item,         "TrophyDeer",         2, "鹿の頭"),

            new Goal("作る",   "club",      K.Have,         "Club",               1, "棍棒"),
            new Goal("作る",   "axestone",  K.Have,         "AxeStone",           1, "石の斧"),
            new Goal("作る",   "bow",       K.Have,         "Bow",                1, "粗末な弓"),
            new Goal("作る",   "axeflint",  K.Have,         "AxeFlint",           1, "火打ち石の斧"),
            new Goal("作る",   "leather",   K.Have,         "ArmorLeatherChest",  1, "革の上着"),

            new Goal("建てる", "workbench", K.Station,      "$piece_workbench",   1, "作業台"),
            new Goal("建てる", "fire",      K.Fire,         "",                   1, "焚き火"),
            new Goal("建てる", "bed",       K.Bed,          "",                   1, "ベッド"),
            new Goal("建てる", "bench2",    K.StationLevel, "$piece_workbench",   2, "作業台"),

            new Goal("倒す",   "boar",      K.Kill,         "$enemy_boar",        1, "猪"),
            new Goal("倒す",   "deer",      K.Kill,         "$enemy_deer",        3, "鹿"),
            new Goal("倒す",   "neck",      K.Kill,         "$enemy_neck",        2, "ネック"),
            new Goal("倒す",   "eikthyr",   K.BossKey,      "$enemy_eikthyr",     1, "エイクシュル"),
        };

        // ---------------------------------------------------------------- 事実の引き方（ui_lab では差し替える）

        internal static Func<Goal, int> Measure = MeasureLive;
        internal static Func<string, string> Name = NameLive;

        private static int MeasureLive(Goal g)
        {
            Player p = Player.m_localPlayer;
            if (p == null) return 0;
            Vector3 pos = p.transform.position;
            switch (g.Kind)
            {
                case K.Item:
                case K.Have:
                {
                    string n = ItemToken(g.Ref);
                    return n == null ? 0 : p.GetInventory().CountItems(n, -1, true);
                }
                case K.Kill: return Kills(p, g.Ref);
                case K.BossKey:
                    return (ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey("defeated_eikthyr")) ? 1 : Kills(p, g.Ref);
                case K.Station: return CraftingStation.HaveBuildStationInRange(g.Ref, pos) != null ? 1 : 0;
                case K.StationLevel:
                {
                    CraftingStation cs = CraftingStation.HaveBuildStationInRange(g.Ref, pos);
                    return cs != null ? cs.GetLevel(true) : 0;
                }
                case K.Fire: return EffectArea.IsPointInsideArea(pos, EffectArea.Type.Heat, 1f) != null ? 1 : 0;
                case K.Bed:
                {
                    PlayerProfile prof = Game.instance != null ? Game.instance.GetPlayerProfile() : null;
                    return prof != null && prof.HaveCustomSpawnPoint() ? 1 : 0;
                }
                case K.Wish:
                {
                    bool spent;
                    if (!MeadowsWishConfig.IsOn()) return 1;          // 願望を切っているワールドでは道ごと出さない
                    return MeadowsWish.Read(p, out spent) != MeadowsWishKind.None ? 1 : 0;
                }
            }
            return 0;
        }

        private static readonly Dictionary<string, string> _tokens = new Dictionary<string, string>(StringComparer.Ordinal);
        private static string ItemToken(string prefab)
        {
            if (_tokens.TryGetValue(prefab, out string t)) return t;
            GameObject go = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(prefab) : null;
            ItemDrop id = go != null ? go.GetComponent<ItemDrop>() : null;
            t = id != null ? id.m_itemData.m_shared.m_name : null;
            if (t != null) _tokens[prefab] = t;
            return t;
        }

        private static string NameLive(string fallback) => fallback;

        /// <summary>目標の名。Localization があれば、品・敵・建物はバニラの言い回しで出す。</summary>
        internal static string Title(Goal g)
        {
            string token = null;
            if (g.Kind == K.Item || g.Kind == K.Have) token = ItemTokenSafe(g.Ref);
            else if (g.Kind == K.Kill || g.Kind == K.BossKey || g.Kind == K.Station || g.Kind == K.StationLevel) token = g.Ref;
            string s = null;
            try { if (token != null && Localization.instance != null) s = Localization.instance.Localize(token); } catch { }
            if (string.IsNullOrEmpty(s) || s.StartsWith("[", StringComparison.Ordinal) || s.StartsWith("$", StringComparison.Ordinal)) s = Name(g.Fallback);
            if (g.Kind == K.StationLevel) s += " " + g.Need;    // 「作業台 2」＝段の数（バニラの作業台の段の表し方）
            return s;
        }

        private static string ItemTokenSafe(string prefab) { try { return ItemToken(prefab); } catch { return null; } }

        // ---------------------------------------------------------------- 記録（ワールドごと）

        private static readonly HashSet<string> _done = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, int> _kills = new Dictionary<string, int>(StringComparer.Ordinal);
        private static string _loadedFor;
        /// <summary>達成した目標の札をいつまで見せるか（道 → 消す時刻）。</summary>
        private static readonly Dictionary<string, KeyValuePair<Goal, float>> _showDone = new Dictionary<string, KeyValuePair<Goal, float>>();

        private static string StoreKey(string kind)
        {
            string k = MeadowsWish.Key();
            return k == null ? null : KeyPrefix + kind + "_" + k.Substring(MeadowsWish.KeyPrefix.Length);
        }

        private static void Load(Player p)
        {
            string key = StoreKey("done");
            if (key == null || key == _loadedFor) return;
            _loadedFor = key;
            _done.Clear(); _kills.Clear(); _showDone.Clear();
            if (p.m_customData.TryGetValue(key, out string v) && !string.IsNullOrEmpty(v))
                foreach (string id in v.Split(',')) if (id.Length > 0) _done.Add(id);
            string kk = StoreKey("kills");
            if (kk != null && p.m_customData.TryGetValue(kk, out string kv) && !string.IsNullOrEmpty(kv))
                foreach (string pair in kv.Split(';'))
                {
                    int c = pair.LastIndexOf(':');
                    if (c > 0 && int.TryParse(pair.Substring(c + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) _kills[pair.Substring(0, c)] = n;
                }
            Plugin.Log.LogInfo($"{Tag} 読んだ: 達成 {_done.Count}・倒した数 {_kills.Count} 種");
        }

        private static void Save(Player p)
        {
            if (p == null) return;
            string key = StoreKey("done"), kk = StoreKey("kills");
            if (key == null) return;
            p.m_customData[key] = string.Join(",", _done);
            if (kk != null) p.m_customData[kk] = string.Join(";", _kills.Select(e => e.Key + ":" + e.Value.ToString(CultureInfo.InvariantCulture)));
        }

        internal static void ResetForTest()
        {
            Player p = Player.m_localPlayer;
            _done.Clear(); _kills.Clear(); _showDone.Clear(); LastShown = "";
            Save(p);
        }

        private static int Kills(Player p, string enemy) => _kills.TryGetValue(enemy, out int n) ? n : 0;

        internal static void OnKill(string enemy)
        {
            if (!Enabled || string.IsNullOrEmpty(enemy)) return;
            Player p = Player.m_localPlayer;
            if (p == null) return;
            Load(p);
            _kills[enemy] = (_kills.TryGetValue(enemy, out int n) ? n : 0) + 1;
            Save(p);
            Plugin.Log.LogInfo($"{Tag} 倒した: {enemy}（{_kills[enemy]}）");
        }

        // ---------------------------------------------------------------- 進める

        /// <summary>道ごとに今の目標（null＝その道は終わり）。</summary>
        internal static Goal Current(string path) => Goals.FirstOrDefault(g => g.Path == path && !_done.Contains(g.Id));

        /// <summary>1回分の判定。満たした目標を記録し、チェックの札を HoldDone 秒見せる。戻り値＝今回達成した数。</summary>
        internal static int Step(float now)
        {
            int got = 0;
            foreach (string path in Paths)
            {
                if (_showDone.TryGetValue(path, out var shown) && now < shown.Value) continue;   // チェックを見せている間は次を判定しない
                _showDone.Remove(path);
                Goal g = Current(path);
                if (g == null) continue;
                int have;
                try { have = Measure(g); } catch { have = 0; }
                if (have < g.Need) continue;
                _done.Add(g.Id);
                _showDone[path] = new KeyValuePair<Goal, float>(g, now + HoldDone);
                got++;
                Goal next = Current(path);
                Plugin.Log.LogInfo($"{Tag} 達成: {path}・{g.Id}（{have}/{g.Need}）→ 次: {(next == null ? "-" : next.Id)}");
                try { MessageHud.instance?.ShowMessage(MessageHud.MessageType.TopLeft, Title(g) + "  ✓", 0, null, false, false); } catch { }
            }
            return got;
        }

        // ---------------------------------------------------------------- 画面

        private const float W = 270f, RowH = 34f;
        private static GameObject _root;
        private static readonly List<Row> _rows = new List<Row>();
        private static float _next;
        internal static string LastShown = "";

        private sealed class Row
        {
            public GameObject Go; public TextMeshProUGUI Path, Name, Count; public Image Box, Check;
        }

        private static void Build(Transform parent)
        {
            if (_root != null) UnityEngine.Object.Destroy(_root);
            _rows.Clear();
            _root = Kit.Node("everheim_early_guide", parent);
            RectTransform rt = _root.GetComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 0.5f);
            rt.pivot = new Vector2(0f, 0.5f);
            rt.anchoredPosition = new Vector2(16f, 120f);
            rt.sizeDelta = new Vector2(W, RowH * Paths.Length + 12f);
            Image bg = Kit.Img("bg", _root.transform, null, new Color(0f, 0f, 0f, 0.38f));
            Kit.Fill(bg.rectTransform);
            for (int i = 0; i < Paths.Length; i++)
            {
                var r = new Row();
                r.Go = Kit.Node("row" + i, _root.transform);
                Kit.Place(r.Go, _root.transform, 0f, 6f + RowH * i, W, RowH);
                r.Box = Kit.Img("box", r.Go.transform, Box(), new Color(0.86f, 0.70f, 0.38f, 0.9f));
                Kit.Place(r.Box.gameObject, r.Go.transform, 10f, 9f, 16f, 16f);
                r.Check = Kit.Img("check", r.Box.transform, Fill(), new Color(0.55f, 0.85f, 0.45f, 1f));
                Kit.Place(r.Check.gameObject, r.Box.transform, 3f, 3f, 10f, 10f);
                r.Path = Kit.Text("path", r.Go.transform, "", 13f, Kit.TextDim, TextAlignmentOptions.MidlineLeft);
                Kit.Place(r.Path.gameObject, r.Go.transform, 34f, 0f, 52f, RowH);
                r.Name = Kit.Text("name", r.Go.transform, "", 17f, Kit.TextMain, TextAlignmentOptions.MidlineLeft);
                Kit.Place(r.Name.gameObject, r.Go.transform, 90f, 0f, 120f, RowH);
                r.Count = Kit.Text("count", r.Go.transform, "", 15f, Kit.TextMain, TextAlignmentOptions.MidlineRight);
                Kit.Place(r.Count.gameObject, r.Go.transform, W - 62f, 0f, 52f, RowH);
                _rows.Add(r);
            }
        }

        private static Sprite _box, _fill;
        private static Sprite Box() => _box != null ? _box : (_box = MakeSprite(16, (x, y) => (x == 0 || y == 0 || x == 15 || y == 15 || x == 1 || y == 1 || x == 14 || y == 14) ? Color.white : Color.clear));
        private static Sprite Fill() => _fill != null ? _fill : (_fill = MakeSprite(8, (x, y) => Color.white));
        private static Sprite MakeSprite(int n, Func<int, int, Color> f)
        {
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) tex.SetPixel(x, y, f(x, y));
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f);
        }

        /// <summary>今の状態を画面に写す。見せる行だけを上から詰める。</summary>
        private static void Paint(float now)
        {
            if (_root == null) return;
            int shownRows = 0;
            var log = new List<string>();
            foreach (string path in Paths)
            {
                Goal g; bool done;
                if (_showDone.TryGetValue(path, out var sd) && now < sd.Value) { g = sd.Key; done = true; }
                else { g = Current(path); done = false; }
                if (g == null) continue;
                Row r = _rows[shownRows++];
                Kit.Place(r.Go, _root.transform, 0f, 6f + RowH * (shownRows - 1), W, RowH);
                r.Go.SetActive(true);
                r.Path.text = path;
                r.Name.text = Title(g);
                int have = done ? g.Need : SafeMeasure(g);
                bool showCount = g.Need > 1 && g.Kind != K.StationLevel;
                r.Count.text = showCount ? Mathf.Min(have, g.Need) + "/" + g.Need : "";
                r.Check.enabled = done;
                Color c = done ? new Color(0.55f, 0.85f, 0.45f) : Kit.TextMain;
                r.Name.color = c; r.Count.color = c;
                log.Add(path + ":" + g.Id + (done ? "✓" : showCount ? "(" + Mathf.Min(have, g.Need) + "/" + g.Need + ")" : ""));
            }
            for (int i = shownRows; i < _rows.Count; i++) _rows[i].Go.SetActive(false);
            RectTransform rt = _root.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(W, RowH * shownRows + 12f);
            _root.SetActive(shownRows > 0);
            string s = string.Join(" ", log);
            if (s != LastShown) { LastShown = s; Plugin.Log.LogInfo($"{Tag} 一覧: {(s.Length == 0 ? "-" : s)}"); }
        }

        private static int SafeMeasure(Goal g) { try { return Measure(g); } catch { return 0; } }

        internal static void Update(Hud hud)
        {
            if (!Enabled || hud == null) return;
            float now = Time.unscaledTime;
            if (now < _next) return;
            _next = now + Tick;
            Player p = Player.m_localPlayer;
            if (p == null || ZNet.instance == null || ZNet.instance.GetWorld() == null) { if (_root != null) _root.SetActive(false); return; }
            Load(p);
            if (_root == null || _root.transform.parent != hud.m_rootObject.transform) Build(hud.m_rootObject.transform);
            if (Step(now) > 0) Save(p);
            bool hide = InventoryGui.IsVisible() || Minimap.IsOpen() || Hud.IsUserHidden();
            if (hide) { _root.SetActive(false); return; }
            Paint(now);
        }

        // ---------------------------------------------------------------- ui_lab（起動せずに見る）

        public static readonly string UiLabTitle = "序盤の道しるべ（左の目標の一覧・PoC）";
        public static readonly string UiLabHost = "canvas";

        /// <summary>
        /// 見本: 新しいキャラクターで、木材を3本拾い→10本にして満たし→チェックの札→次（石）に替わる、までを時刻を進めて回す。
        /// 最後の絵は「集める」が石に替わり、「作る」が棍棒を満たした直後（チェック）の形。
        /// </summary>
        public static GameObject UiLabPreview(RectTransform host)
        {
            Kit.ForceJa = true;
            var fake = new Dictionary<string, int>(StringComparer.Ordinal) { { "wood", 3 } };
            Measure = g => fake.TryGetValue(g.Id, out int n) ? n : 0;
            _done.Clear(); _kills.Clear(); _showDone.Clear(); LastShown = "";
            Build(host);
            float t = 0f;
            Step(t); Paint(t);                                  // 1. 木材 3/10・作る=棍棒・建てる=作業台・倒す=猪・願う
            fake["wood"] = 10;
            t += 1f; Step(t); Paint(t);                         // 2. 木材を満たした → チェック
            t += HoldDone + 0.1f; Step(t); Paint(t);            // 3. 石 0/10 に替わる
            fake["stone"] = 4; fake["wish"] = 1; fake["club"] = 1;
            t += 1f; Step(t); Paint(t);                         // 4. 願う=満たして札だけ残る・作る=棍棒のチェック・石 4/10
            Measure = MeasureLive;
            return _root;
        }
    }

    /// <summary>試験の命令（tools/e2e/early_guide_fix.txt）: everheim_guide reset = このワールドの達成と倒した数を消す（GUIDE_RESET）／ state = 今の一覧をログへ（GUIDE_STATE ...）。</summary>
    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    internal static class EarlyGuide_Terminal
    {
        private static void Postfix()
        {
            try
            {
                new Terminal.ConsoleCommand("everheim_guide", "reset = 序盤の道しるべの記録を消す / state = 今の一覧をログへ", a =>
                {
                    string sub = a.Length > 1 ? a[1].ToLowerInvariant() : "state";
                    if (sub == "reset") EarlyGuide.ResetForTest();
                    Plugin.Log.LogInfo($"{EarlyGuide.Tag} GUIDE_{(sub == "reset" ? "RESET" : "STATE")} {EarlyGuide.LastShown}");
                });
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{EarlyGuide.Tag} 命令の追加で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Hud), "Update")]
    internal static class EarlyGuide_Hud_Update
    {
        private static void Postfix(Hud __instance)
        {
            try { EarlyGuide.Update(__instance); }
            catch (Exception e) { FirstN.Log("eg_upd", 3, $"{EarlyGuide.Tag} 落ちた: {e.Message}"); }
        }
    }

    /// <summary>RPC_RegisterKill(long sender, string enemyName, int bossNumber, int modifiers, int attackers, bool cheatsUsed)。殴った人の端末に届く。</summary>
    [HarmonyPatch(typeof(Game), nameof(Game.RPC_RegisterKill))]
    internal static class EarlyGuide_Game_RPC_RegisterKill
    {
        private static void Postfix(string __1)
        {
            try { EarlyGuide.OnKill(__1); }
            catch (Exception e) { FirstN.Log("eg_kill", 3, $"{EarlyGuide.Tag} 倒した数を数えられなかった: {e.Message}"); }
        }
    }
}
