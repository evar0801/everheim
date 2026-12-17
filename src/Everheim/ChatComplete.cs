using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// チャット（/ で始めたとき）と F5 の窓の入力補完（2026-11-22）。Minecraft のチャットのコマンド補完を手本にした。
    ///
    /// 作者の言葉:「チャットで打ったとしても、そのアイテムのツールチップ、途中まで入力したら予測変換が出て切れる機能などが無いから、
    ///   分からないのでデバッグがはかどらずでminecraftにたどり着けていないです。」「デバッグ用。めっちゃ重要なので、そこら辺を時間かけて探し、整理して。」
    ///
    /// 動き:
    ///   途中まで打つと、入力欄のすぐ上（F5 の窓では下）に候補が出る。左が打ち込まれる名前（内部名）、右が日本語名。
    ///   内部名と日本語名のどちらで打っても当たる（「鉄の」でも「SwordIr」でもよい）。前方一致が上、含むだけのものが下。
    ///   ↑↓（または Shift+Tab）で選び、Tab で入力欄へ入れる（後ろに空白を足すので、続けて次の引数の候補が出る）。Enter はいつもどおり送る。
    ///   品の候補を選んでいる間は、横にその品のツールチップ（アイコン・名前・ゲームの説明と性能）を出す。生き物は体力、スキルは今の値。
    /// 候補の出どころ（コマンドと引数の位置ごと・Server_devcommands の AutoComplete と同じ考え方）:
    ///   1語目           出せるコマンド全部（その窓で使えるもの＝ConsoleCommand.ShowCommand）
    ///   /ev の2語目     give skill spawn … のサブコマンド
    ///   /ev give        品（ObjectDB）       /ev spawn  生き物（ZNetScene の Character）   /ev skill  スキル＋all
    ///   /ev tp          人の名前・spawn・bed  /ev summon ボス                              /ev locate 場所の名前
    ///   /gm             s c sp               everheim_setskill  スキル・レベル・人の名前
    ///   spawn（バニラ） 全部のプレハブ         raiseskill / resetskill  スキル
    ///   ほかのコマンド  バニラの候補（ConsoleCommand の m_tabOptionsFetcher）・無ければ説明の [..] を薄く出すだけ
    /// 🔴 画面に読み方の説明文を置かない（上位 CLAUDE.md §作る画面に説明の文を入れない）。出すのは名前・値・引数の名前だけ。
    /// 🔴 外の mod に頼らない（Server_devcommands が無くても動く。あっても F5 の窓の一行の候補を消して重ならないようにするだけ）。
    /// </summary>
    internal sealed class Cand
    {
        public string Insert;
        public string Label;
        public object Ref;     // ItemDrop / Character / Skills.SkillType
        public string Low;     // 探す用（小文字の Insert）
        public string LowLabel;

        public Cand(string insert, string label, object r = null)
        {
            Insert = insert ?? "";
            Label = label ?? "";
            Ref = r;
            Low = Insert.ToLowerInvariant();
            LowLabel = Label.ToLowerInvariant();
        }
    }

    internal static class ChatComplete
    {
        internal const string Tag = "[ChatComplete]";
        internal const int MaxRows = 8;

        private static readonly FieldInfo FCommands = AccessTools.Field(typeof(Terminal), "commands");
        private static readonly FieldInfo FFetcher = AccessTools.Field(typeof(Terminal.ConsoleCommand), "m_tabOptionsFetcher");

        [NoCarry] private static List<Cand> _items, _mobs, _prefabs, _locations;
        [NoCarry] private static ObjectDB _itemsDb;
        [NoCarry] private static ZNetScene _scene;
        [NoCarry] private static ZoneSystem _zones;

        internal static Dictionary<string, Terminal.ConsoleCommand> Commands()
        {
            try { return FCommands?.GetValue(null) as Dictionary<string, Terminal.ConsoleCommand>; }
            catch { return null; }
        }

        private static readonly FieldInfo FInput = AccessTools.Field(typeof(Terminal), "m_input");

        /// <summary>Terminal.m_input（GuiInputField＝TMP_InputField の子。gui_framework を参照しないので親の型で持つ）。</summary>
        internal static TMP_InputField In(Terminal t)
        {
            try { return t != null ? FInput?.GetValue(t) as TMP_InputField : null; }
            catch { return null; }
        }

        internal static string Loc(string token)
        {
            if (string.IsNullOrEmpty(token)) return "";
            try { return Localization.instance != null ? Localization.instance.Localize(token) : token; }
            catch { return token; }
        }

        private static string Clean(string label)
        {
            if (string.IsNullOrEmpty(label) || label.StartsWith("$", StringComparison.Ordinal)) return "";
            if (label.StartsWith("[", StringComparison.Ordinal) && label.EndsWith("]", StringComparison.Ordinal)) return "";   // 訳の無い語（Localize が [token] で返す）
            return label;
        }

        // ------------------------------------------------------------ 候補の元（一度だけ作って取っておく）

        internal static List<Cand> Items()
        {
            ObjectDB db = ObjectDB.instance;
            if (db == null) return new List<Cand>();
            if (_items != null && _itemsDb == db && _items.Count > 0) return _items;
            var list = new List<Cand>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (GameObject go in db.m_items)
            {
                ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                if (d == null || !seen.Add(go.name)) continue;
                list.Add(new Cand(go.name, Clean(Loc(d.m_itemData.m_shared.m_name)), d));
            }
            _items = list;
            _itemsDb = db;
            return list;
        }

        internal static List<Cand> Mobs()
        {
            ZNetScene sc = ZNetScene.instance;
            if (sc == null) return new List<Cand>();
            if (_mobs != null && _scene == sc && _mobs.Count > 0) return _mobs;
            var list = new List<Cand>();
            foreach (GameObject go in sc.m_prefabs)
            {
                Character c = go != null ? go.GetComponent<Character>() : null;
                if (c == null || c is Player) continue;
                list.Add(new Cand(go.name, Clean(Loc(c.m_name)), c));
            }
            _mobs = list;
            _scene = sc;
            _prefabs = null;
            return list;
        }

        /// <summary>バニラの spawn が受け付ける全部のプレハブ。品と生き物は日本語名とツールチップつき。</summary>
        internal static List<Cand> Prefabs()
        {
            ZNetScene sc = ZNetScene.instance;
            if (sc == null) return new List<Cand>();
            if (_prefabs != null && _scene == sc && _prefabs.Count > 0) return _prefabs;
            var byName = new Dictionary<string, Cand>(StringComparer.OrdinalIgnoreCase);
            foreach (Cand c in Mobs()) byName[c.Insert] = c;
            foreach (Cand c in Items()) if (!byName.ContainsKey(c.Insert)) byName[c.Insert] = c;
            var list = new List<Cand>();
            foreach (GameObject go in sc.m_prefabs)
            {
                if (go == null) continue;
                list.Add(byName.TryGetValue(go.name, out Cand c) ? c : new Cand(go.name, ""));
            }
            _prefabs = list;
            return list;
        }

        internal static List<Cand> Skills(bool withAll)
        {
            var list = new List<Cand>();
            if (withAll) list.Add(new Cand("all", ""));
            var seen = new HashSet<int>();
            foreach (Skills.SkillType t in Enum.GetValues(typeof(Skills.SkillType)))
            {
                if (t == global::Skills.SkillType.None || t == global::Skills.SkillType.All || !seen.Add((int)t)) continue;
                list.Add(new Cand(t.ToString(), Clean(Loc("$skill_" + t.ToString().ToLowerInvariant())), t));
            }
            // mod が足したスキル（enum に名前が無い）は番号で入れる（/ev skill・everheim_setskill は番号を受け付ける）
            Player p = Player.m_localPlayer;
            if (p != null)
                foreach (global::Skills.Skill s in p.GetSkills().GetSkillList())
                {
                    if (s?.m_info == null) continue;
                    global::Skills.SkillType t = s.m_info.m_skill;
                    if (!seen.Add((int)t)) continue;
                    string label = Clean(Loc("$skill_" + ((int)t).ToString(CultureInfo.InvariantCulture)));
                    list.Add(new Cand(((int)t).ToString(CultureInfo.InvariantCulture), label, t));
                }
            return list;
        }

        internal static List<Cand> Players(bool withSelf = true)
        {
            var list = new List<Cand>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (ZNet.instance != null)
                    foreach (ZNet.PlayerInfo i in ZNet.instance.GetPlayerList())
                        if (!string.IsNullOrEmpty(i.m_name) && seen.Add(i.m_name)) list.Add(new Cand(i.m_name, ""));
            }
            catch { }
            foreach (Player q in Player.GetAllPlayers())
            {
                string n = q != null ? q.GetPlayerName() : null;
                if (!string.IsNullOrEmpty(n) && seen.Add(n)) list.Add(new Cand(n, ""));
            }
            if (!withSelf && Player.m_localPlayer != null) list.RemoveAll(c => c.Insert == Player.m_localPlayer.GetPlayerName());
            return list;
        }

        internal static List<Cand> Locations()
        {
            ZoneSystem zs = ZoneSystem.instance;
            if (zs == null) return new List<Cand>();
            if (_locations != null && _zones == zs && _locations.Count > 0) return _locations;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<Cand>();
            foreach (ZoneSystem.ZoneLocation l in zs.m_locations)
                if (l != null && !string.IsNullOrEmpty(l.m_prefabName) && seen.Add(l.m_prefabName)) list.Add(new Cand(l.m_prefabName, ""));
            _locations = list;
            _zones = zs;
            return list;
        }

        private static readonly string[][] Bosses =
        {
            new[] { "eikthyr", "エイクスュル" }, new[] { "elder", "長老" }, new[] { "bonemass", "ボーンマス" }, new[] { "moder", "モーデル" },
            new[] { "yagluth", "ヤグルス" }, new[] { "queen", "クイーン" }, new[] { "fader", "フェーダー" },
        };

        private static readonly string[][] EvSubs =
        {
            new[] { "give", "品" }, new[] { "skill", "スキル" }, new[] { "spawn", "生き物" }, new[] { "heal", "回復" }, new[] { "find", "名前" },
            new[] { "pos", "位置" }, new[] { "tp", "移動" }, new[] { "fly", "飛行" }, new[] { "god", "無敵" }, new[] { "ghost", "霊体" },
            new[] { "nocost", "費用なし" }, new[] { "cam", "自由カメラ" }, new[] { "boss", "祭壇" }, new[] { "locate", "場所" },
            new[] { "summon", "ボス" }, new[] { "killboss", "ボスを倒す" }, new[] { "onehit", "一撃" }, new[] { "moveloc", "場所を動かす" },
        };

        private static List<Cand> Pairs(string[][] rows) => rows.Select(r => new Cand(r[0], r[1])).ToList();
        private static List<Cand> Words(params string[] w) => w.Select(x => new Cand(x, "")).ToList();

        // ------------------------------------------------------------ どの位置に何を出すか

        /// <summary>
        /// 入力（チャットは先頭の / を除いた形）を語に分け、最後の語に出す候補を返す。候補が無い位置では hint に引数の名前を入れる。
        /// </summary>
        internal static List<Cand> Options(Terminal t, string body, out string word, out string hint)
        {
            hint = null;
            string[] w = body.Split(' ');
            word = w[w.Length - 1];
            int idx = w.Length - 1;
            if (idx == 0) return CommandNames(t);
            string cmd = w[0].ToLowerInvariant();
            string sub = w.Length > 1 ? w[1].ToLowerInvariant() : "";
            switch (cmd)
            {
                case "ev":
                    if (idx == 1) return Pairs(EvSubs);
                    switch (sub)
                    {
                        case "give":
                            if (idx == 2) return Items();
                            hint = idx == 3 ? "<数>" : idx == 4 ? "<品質>" : null;
                            return null;
                        case "spawn":
                            if (idx == 2) return Mobs();
                            hint = idx == 3 ? "<数>" : idx == 4 ? "<星>" : null;
                            return null;
                        case "skill":
                            if (idx == 2) return Skills(true);
                            if (idx == 3) { hint = "<レベル>"; return Words("10", "25", "50", "75", "100"); }
                            return null;
                        case "tp":
                            if (idx == 2) { var l = Players(false); l.Add(new Cand("spawn", "")); l.Add(new Cand("bed", "")); return l; }
                            return null;
                        case "summon":
                            return idx == 2 ? Pairs(Bosses) : null;
                        case "locate":
                        case "loc":
                            return idx == 2 ? Locations() : null;
                        case "find":
                            hint = idx == 2 ? "<語>" : null;
                            return null;
                        case "moveloc":
                        case "locmove":
                            if (idx == 2) return Words("status", "candidates", "move", "guide", "generate", "zone", "save");
                            return idx == 3 ? Locations() : null;
                        default:
                            return null;
                    }
                case "gm":
                    return idx == 1 ? new List<Cand> { new Cand("s", "サバイバル"), new Cand("c", "クリエイティブ"), new Cand("sp", "スペクテイター") } : null;
                case "everheim_setskill":
                    if (idx == 1) return Skills(false);
                    if (idx == 2) { hint = "<レベル>"; return Words("10", "25", "50", "75", "100"); }
                    return idx == 3 ? Players() : null;
                case "spawn":
                    if (idx == 1) return Prefabs();
                    break;
                case "raiseskill":
                case "resetskill":
                    if (idx == 1) return Skills(false).Where(c => c.Ref is global::Skills.SkillType st && Enum.IsDefined(typeof(global::Skills.SkillType), st)).ToList();
                    break;
            }
            Dictionary<string, Terminal.ConsoleCommand> all = Commands();
            if (all == null || !all.TryGetValue(cmd, out Terminal.ConsoleCommand cc) || cc == null) return null;
            if (idx == 1)
            {
                List<string> opts = null;
                try { opts = (FFetcher?.GetValue(cc) as Terminal.ConsoleOptionsFetcher)?.Invoke(); }
                catch { }
                if (opts != null && opts.Count > 0) return opts.Where(o => o != null).Select(o => new Cand(o, "")).ToList();
            }
            hint = ArgName(cc.Description, idx - 1);
            return null;
        }

        private static string ArgName(string desc, int i)
        {
            if (string.IsNullOrEmpty(desc)) return null;
            MatchCollection m = Regex.Matches(desc, @"[\[<]([^\]>]+)[\]>]");
            return i < m.Count ? "<" + m[i].Groups[1].Value + ">" : null;
        }

        private static List<Cand> CommandNames(Terminal t)
        {
            var list = new List<Cand>();
            Dictionary<string, Terminal.ConsoleCommand> all = Commands();
            if (all == null) return list;
            foreach (KeyValuePair<string, Terminal.ConsoleCommand> kv in all)
            {
                Terminal.ConsoleCommand c = kv.Value;
                if (c == null) continue;
                bool show;
                try { show = c.ShowCommand(t); }
                catch { show = false; }
                if (!show) continue;
                string d = c.Description ?? "";
                if (d.Length > 40) d = d.Substring(0, 40) + "…";
                list.Add(new Cand(kv.Key, d, c));
            }
            return list;
        }

        // ------------------------------------------------------------ 絞り込み

        internal static List<Cand> Filter(List<Cand> src, string word, int limit)
        {
            if (src == null) return new List<Cand>();
            string q = (word ?? "").ToLowerInvariant();
            if (q.Length == 0) return src.OrderBy(c => c.Low, StringComparer.Ordinal).Take(limit).ToList();
            var hits = new List<KeyValuePair<int, Cand>>();
            foreach (Cand c in src)
            {
                int r;
                if (c.Low.StartsWith(q, StringComparison.Ordinal)) r = 0;
                else if (c.LowLabel.Length > 0 && c.LowLabel.StartsWith(q, StringComparison.Ordinal)) r = 1;
                else if (c.Low.Contains(q)) r = 2;
                else if (c.LowLabel.Length > 0 && c.LowLabel.Contains(q)) r = 3;
                else continue;
                hits.Add(new KeyValuePair<int, Cand>(r, c));
            }
            return hits.OrderBy(h => h.Key).ThenBy(h => h.Value.Insert.Length).ThenBy(h => h.Value.Low, StringComparer.Ordinal)
                .Take(limit).Select(h => h.Value).ToList();
        }

        /// <summary>送る直前に、日本語名で打たれた引数を内部名へ直す（候補を選ばずに Enter したとき用）。直せたら新しい文、直せなければ null。</summary>
        internal static string ResolveJapanese(Terminal t, string body)
        {
            string[] w = body.Split(new[] { ' ' }, StringSplitOptions.None);
            if (w.Length < 2) return null;
            string cmd = w[0].ToLowerInvariant();
            int argAt;
            List<Cand> src;
            if (cmd == "ev" && w.Length >= 3)
            {
                string sub = w[1].ToLowerInvariant();
                argAt = 2;
                src = sub == "give" ? Items() : sub == "spawn" ? Mobs() : sub == "skill" ? Skills(true) : null;
            }
            else if (cmd == "spawn") { argAt = 1; src = Prefabs(); }
            else if (cmd == "raiseskill" || cmd == "resetskill" || cmd == "everheim_setskill") { argAt = 1; src = Skills(false); }
            else return null;
            if (src == null || w[argAt].Length == 0) return null;
            string a = w[argAt];
            if (src.Any(c => string.Equals(c.Insert, a, StringComparison.OrdinalIgnoreCase))) return null;
            Cand hit = src.FirstOrDefault(c => c.Label.Length > 0 && string.Equals(c.Label, a, StringComparison.OrdinalIgnoreCase));
            if (hit == null)
            {
                List<Cand> part = src.Where(c => c.Label.Length > 0 && c.Label.IndexOf(a, StringComparison.OrdinalIgnoreCase) >= 0).Take(2).ToList();
                if (part.Count == 1) hit = part[0];
            }
            if (hit == null) return null;
            w[argAt] = hit.Insert;
            return string.Join(" ", w);
        }

        // ------------------------------------------------------------ ツールチップ

        internal static string Tooltip(Cand c, out Sprite icon)
        {
            icon = null;
            if (c == null) return null;
            try
            {
                if (c.Ref is ItemDrop d)
                {
                    ItemDrop.ItemData item = d.m_itemData;
                    try { icon = item.GetIcon(); } catch { }
                    string body = "";
                    try { body = Loc(item.GetTooltip(-1)); } catch { }
                    return "<b>" + Esc(c.Label.Length > 0 ? c.Label : c.Insert) + "</b>\n" + body.Trim();
                }
                if (c.Ref is Character ch)
                {
                    var sb = new StringBuilder();
                    sb.Append("<b>").Append(Esc(c.Label.Length > 0 ? c.Label : c.Insert)).Append("</b>");
                    sb.Append("\n体力 ").Append(ch.m_health.ToString("0", CultureInfo.InvariantCulture));
                    if (ch.IsBoss()) sb.Append("\nボス");
                    return sb.ToString();
                }
                if (c.Ref is global::Skills.SkillType st)
                {
                    Player p = Player.m_localPlayer;
                    var sb = new StringBuilder();
                    sb.Append("<b>").Append(Esc(c.Label.Length > 0 ? c.Label : c.Insert)).Append("</b>");
                    if (p != null)
                    {
                        global::Skills.Skill s = p.GetSkills().GetSkillList().FirstOrDefault(x => x?.m_info != null && x.m_info.m_skill == st);
                        if (s != null && !string.IsNullOrEmpty(s.m_info.m_description)) sb.Append('\n').Append(Esc(Loc(s.m_info.m_description)));
                        sb.Append("\nLv ").Append(p.GetSkills().GetSkillLevel(st).ToString("0.#", CultureInfo.InvariantCulture));
                    }
                    return sb.ToString();
                }
            }
            catch (Exception e) { FirstN.Log("cc_tip", 3, $"{Tag} ツールチップで落ちた: {e.Message}"); }
            return null;
        }

        internal static string Esc(string s) => (s ?? "").Replace("<", "<noparse><</noparse>");
    }

    /// <summary>1つの窓（チャット・F5）に付く候補の表示と操作。</summary>
    internal sealed class ChatCompleteView : MonoBehaviour
    {
        [NoCarry] private static readonly Dictionary<Terminal, ChatCompleteView> Views = new Dictionary<Terminal, ChatCompleteView>();

        internal Terminal Term;
        private bool _isChat;
        private GameObject _root, _tipRoot;
        private RectTransform _rootRt, _tipRt;
        private TextMeshProUGUI _list, _tip;
        private Image _tipIcon;
        private string _lastText;
        private List<Cand> _cands = new List<Cand>();
        private string _hint;
        private int _sel;
        private bool _navThisFrame;
        internal static Terminal ForceFor;   // 自分で確かめる試験（ChatCompleteTest）が入力欄の焦点に頼らずに表示させる窓

        internal IReadOnlyList<Cand> Candidates => _cands;
        internal int Selected => _sel;
        internal string Hint => _hint;
        internal bool Visible => _root != null && _root.activeSelf;
        internal string TipText => _tipRoot != null && _tipRoot.activeSelf && _tip != null ? _tip.text : null;

        internal static ChatCompleteView For(Terminal t) => t != null && Views.TryGetValue(t, out ChatCompleteView v) && v != null ? v : null;

        internal static void Ensure(Terminal t)
        {
            if (t == null || ChatComplete.In(t) == null || For(t) != null) return;
            ChatCompleteView v = t.gameObject.AddComponent<ChatCompleteView>();
            v.Term = t;
            v._isChat = t is Chat;
            Views[t] = v;
        }

        internal static void DestroyAll()
        {
            foreach (ChatCompleteView v in Views.Values.ToList())
            {
                if (v == null) continue;
                if (v._root != null) Destroy(v._root);
                Destroy(v);
            }
            Views.Clear();
        }

        private void OnDestroy()
        {
            if (_root != null) Destroy(_root);
            if (Term != null && Views.TryGetValue(Term, out ChatCompleteView v) && v == this) Views.Remove(Term);
        }

        private bool Focused()
        {
            if (Term == null || ChatComplete.In(Term) == null) return false;
            if (ForceFor != null && ForceFor == Term) return true;
            if (!ChatComplete.In(Term).gameObject.activeInHierarchy) return false;
            return ChatComplete.In(Term).isFocused || (!_isChat && Term.m_chatWindow != null && Term.m_chatWindow.gameObject.activeInHierarchy);
        }

        /// <summary>入力から語を取り出す。チャットは / で始めたときだけ。打っていなければ null。</summary>
        private string Body(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            if (_isChat)
            {
                if (text[0] != '/') return null;
                return text.Substring(1);
            }
            return text;
        }

        internal void Refresh(bool force = false)
        {
            string text = Term != null && ChatComplete.In(Term) != null ? ChatComplete.In(Term).text ?? "" : "";
            if (!force && text == _lastText) return;
            _lastText = text;
            _cands = new List<Cand>();
            _hint = null;
            _sel = 0;
            string body = Body(text);
            if (body == null) return;
            try
            {
                List<Cand> src = ChatComplete.Options(Term, body, out string word, out string hint);
                _hint = hint;
                _cands = ChatComplete.Filter(src, word, 200);
                // 打ち終えた語とちょうど同じ1件だけなら出さない（選び終えた後に残らない）
                if (_cands.Count == 1 && string.Equals(_cands[0].Insert, word, StringComparison.OrdinalIgnoreCase)) _cands.Clear();
            }
            catch (Exception e) { FirstN.Log("cc_opts", 3, $"{ChatComplete.Tag} 候補で落ちた: {e.Message}"); }
        }

        /// <summary>選んでいる候補で最後の語を置き換える。</summary>
        internal bool Accept()
        {
            if (_cands.Count == 0 || Term == null) return false;
            Cand c = _cands[Mathf.Clamp(_sel, 0, _cands.Count - 1)];
            string text = (ChatComplete.In(Term).text ?? "").Replace("\t", "");
            int cut = text.LastIndexOf(' ');
            string head = cut >= 0 ? text.Substring(0, cut + 1) : (_isChat ? "/" : "");
            string next = head + c.Insert + " ";
            ChatComplete.In(Term).text = next;
            ChatComplete.In(Term).caretPosition = next.Length;
            ChatComplete.In(Term).stringPosition = next.Length;
            Refresh(true);
            return true;
        }

        internal void Move(int d)
        {
            if (_cands.Count == 0) return;
            _sel = (_sel + d + _cands.Count) % _cands.Count;
        }

        /// <summary>Terminal.UpdateInput の前に呼ぶ。候補が出ている間の Tab・↑↓ を引き取ったら true（バニラの補完と履歴を走らせない）。</summary>
        internal bool HandleKeys()
        {
            _navThisFrame = false;
            if (!Visible || _cands.Count == 0) return false;
            bool shift = ZInput.GetKey(KeyCode.LeftShift) || ZInput.GetKey(KeyCode.RightShift);
            if (ZInput.GetKeyDown(KeyCode.Tab))
            {
                if (shift) Move(-1);
                else Accept();
                _navThisFrame = true;
                return true;
            }
            if (ZInput.GetButtonDown("ChatUp") || ZInput.GetKeyDown(KeyCode.UpArrow)) { Move(-1); _navThisFrame = true; return true; }
            if (ZInput.GetButtonDown("ChatDown") || ZInput.GetKeyDown(KeyCode.DownArrow)) { Move(1); _navThisFrame = true; return true; }
            return false;
        }

        private void LateUpdate()
        {
            try
            {
                if (!Focused()) { Hide(); _lastText = null; return; }
                Refresh();
                if (_navThisFrame && ChatComplete.In(Term) != null)
                {
                    string t = (ChatComplete.In(Term).text ?? "").Replace("\t", "");
                    if (t != ChatComplete.In(Term).text) ChatComplete.In(Term).text = t;
                    ChatComplete.In(Term).caretPosition = t.Length;
                    _navThisFrame = false;
                }
                if (_cands.Count == 0 && string.IsNullOrEmpty(_hint)) { Hide(); return; }
                Draw();
            }
            catch (Exception e) { FirstN.Log("cc_late", 3, $"{ChatComplete.Tag} 表示で落ちた: {e.Message}"); }
        }

        private void Hide()
        {
            if (_root != null && _root.activeSelf) _root.SetActive(false);
        }

        // ------------------------------------------------------------ 描く

        private void Build()
        {
            Canvas canvas = ChatComplete.In(Term).GetComponentInParent<Canvas>(true);   // 窓が隠れている間も親のキャンバスを取る
            if (canvas == null) { FirstN.Log("cc_canvas", 3, $"{ChatComplete.Tag} キャンバスが見つからない（{Term.GetType().Name}）"); return; }
            Transform parent = canvas.rootCanvas != null ? canvas.rootCanvas.transform : canvas.transform;
            TMP_Text src = ChatComplete.In(Term).textComponent;
            float size = src != null && src.fontSize > 1f ? src.fontSize * 0.9f : 18f;

            _root = new GameObject("EverheimComplete", typeof(RectTransform));
            _root.transform.SetParent(parent, false);
            _rootRt = _root.GetComponent<RectTransform>();
            _rootRt.anchorMin = _rootRt.anchorMax = new Vector2(0.5f, 0.5f);
            // チャットの文字は自分のキャンバスで上に描かれるので、候補も自分のキャンバスを持って最前に描く
            Canvas own = _root.AddComponent<Canvas>();
            own.overrideSorting = true;
            own.sortingOrder = 30000;
            Image bg = _root.AddComponent<Image>();
            bg.color = new Color(0f, 0f, 0f, 0.82f);
            bg.raycastTarget = false;
            _list = MakeText(_root.transform, src, size);

            _tipRoot = new GameObject("EverheimCompleteTip", typeof(RectTransform));
            _tipRoot.transform.SetParent(_root.transform, false);
            _tipRt = _tipRoot.GetComponent<RectTransform>();
            Image tbg = _tipRoot.AddComponent<Image>();
            tbg.color = new Color(0.05f, 0.04f, 0.03f, 0.92f);
            tbg.raycastTarget = false;
            _tip = MakeText(_tipRoot.transform, src, size * 0.9f);
            _tip.textWrappingMode = TextWrappingModes.Normal;
            GameObject ic = new GameObject("Icon", typeof(RectTransform));
            ic.transform.SetParent(_tipRoot.transform, false);
            _tipIcon = ic.AddComponent<Image>();
            _tipIcon.raycastTarget = false;
            _tipIcon.preserveAspect = true;
            _tipRoot.SetActive(false);
        }

        private static TextMeshProUGUI MakeText(Transform parent, TMP_Text like, float size)
        {
            GameObject go = new GameObject("Text", typeof(RectTransform));
            go.transform.SetParent(parent, false);
            TextMeshProUGUI t = go.AddComponent<TextMeshProUGUI>();
            if (like != null && like.font != null) t.font = like.font;
            t.fontSize = size;
            t.richText = true;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.alignment = TextAlignmentOptions.TopLeft;
            t.color = Color.white;
            t.raycastTarget = false;
            RectTransform rt = t.rectTransform;
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            return t;
        }

        private void Draw()
        {
            if (_root == null) Build();
            if (_root == null) return;
            if (!_root.activeSelf) _root.SetActive(true);
            _root.transform.SetAsLastSibling();
            Canvas oc = _root.GetComponent<Canvas>();
            if (oc != null && (!oc.overrideSorting || oc.sortingOrder != 30000)) { oc.overrideSorting = true; oc.sortingOrder = 30000; }

            var sb = new StringBuilder();
            if (_cands.Count == 0)
            {
                sb.Append("<color=#9A9A9A>").Append(ChatComplete.Esc(_hint)).Append("</color>");
            }
            else
            {
                int start = Mathf.Clamp(_sel - ChatComplete.MaxRows / 2, 0, Mathf.Max(0, _cands.Count - ChatComplete.MaxRows));
                int end = Mathf.Min(_cands.Count, start + ChatComplete.MaxRows);
                for (int i = start; i < end; i++)
                {
                    Cand c = _cands[i];
                    if (i > start) sb.Append('\n');
                    bool on = i == _sel;
                    if (on) sb.Append("<mark=#FFFFFF26>");
                    sb.Append(on ? "<color=#FFD24A>" : "<color=#FFFFFF>").Append(ChatComplete.Esc(c.Insert)).Append("</color>");
                    if (c.Label.Length > 0) sb.Append("  <color=#A8A8A8>").Append(ChatComplete.Esc(c.Label)).Append("</color>");
                    if (on) sb.Append("</mark>");
                }
                if (start > 0 || end < _cands.Count)
                    sb.Append("\n<color=#707070>").Append(_sel + 1).Append('/').Append(_cands.Count).Append("</color>");
            }
            _list.text = sb.ToString();
            const float pad = 8f;
            Vector2 pref = _list.GetPreferredValues(_list.text);
            // 高さが 0 で返ることがある（2026-11-22 の試験で背景の板が出なかった）ので、行数×行の高さを下限にする
            int lines = 1;
            foreach (char ch in _list.text) if (ch == '\n') lines++;
            pref.y = Mathf.Max(pref.y, lines * _list.fontSize * 1.3f);
            pref.x = Mathf.Max(pref.x, 40f);
            FirstN.Log("cc_size", 3, $"{ChatComplete.Tag} 一覧の大きさ {pref.x:0}x{pref.y:0}（{lines} 行）");
            _list.rectTransform.sizeDelta = pref;
            _list.rectTransform.anchoredPosition = new Vector2(pad, -pad);
            Vector2 boxSize = new Vector2(pref.x + pad * 2f, pref.y + pad * 2f);
            _rootRt.sizeDelta = boxSize;

            // 入力欄の上（画面の下半分にある窓＝チャット）か下（上半分＝F5 の窓）に置く
            RectTransform inRt = ChatComplete.In(Term).GetComponent<RectTransform>();
            var corners = new Vector3[4];
            inRt.GetWorldCorners(corners);   // 0 左下 1 左上 2 右上 3 右下
            Canvas canvas = _root.GetComponentInParent<Canvas>();
            Camera cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            Vector2 screenTop = RectTransformUtility.WorldToScreenPoint(cam, corners[1]);
            bool above = screenTop.y < Screen.height * 0.5f;
            _rootRt.pivot = above ? new Vector2(0f, 0f) : new Vector2(0f, 1f);
            _root.transform.position = above ? corners[1] : corners[0];

            DrawTip(boxSize, above);
        }

        private void DrawTip(Vector2 boxSize, bool above)
        {
            Cand c = _cands.Count > 0 ? _cands[Mathf.Clamp(_sel, 0, _cands.Count - 1)] : null;
            string text = ChatComplete.Tooltip(c, out Sprite icon);
            if (string.IsNullOrEmpty(text)) { if (_tipRoot.activeSelf) _tipRoot.SetActive(false); return; }
            if (!_tipRoot.activeSelf) _tipRoot.SetActive(true);
            const float pad = 8f, iconSize = 48f, maxW = 380f;
            bool hasIcon = icon != null;
            _tipIcon.gameObject.SetActive(hasIcon);
            if (hasIcon) _tipIcon.sprite = icon;
            float textX = pad + (hasIcon ? iconSize + pad : 0f);
            _tip.text = text;
            Vector2 pref = _tip.GetPreferredValues(text, maxW, 0f);
            float w = Mathf.Min(maxW, pref.x);
            pref = _tip.GetPreferredValues(text, w, 0f);
            _tip.rectTransform.sizeDelta = new Vector2(w, pref.y);
            _tip.rectTransform.anchoredPosition = new Vector2(textX, -pad);
            RectTransform irt = _tipIcon.rectTransform;
            irt.anchorMin = irt.anchorMax = new Vector2(0f, 1f);
            irt.pivot = new Vector2(0f, 1f);
            irt.sizeDelta = new Vector2(iconSize, iconSize);
            irt.anchoredPosition = new Vector2(pad, -pad);
            float h = Mathf.Max(pref.y, hasIcon ? iconSize : 0f) + pad * 2f;
            _tipRt.sizeDelta = new Vector2(textX + w + pad, h);
            _tipRt.anchorMin = _tipRt.anchorMax = above ? new Vector2(1f, 0f) : new Vector2(1f, 1f);
            _tipRt.pivot = above ? new Vector2(0f, 0f) : new Vector2(0f, 1f);
            _tipRt.anchoredPosition = new Vector2(6f, 0f);
        }
    }

    // ---------------------------------------------------------------- 当て先

    [HarmonyPatch(typeof(Terminal), "Update")]
    public static class ChatComplete_Terminal_Update
    {
        [NoCarry] private static bool _hooked;

        private static void Postfix(Terminal __instance)
        {
            try
            {
                if (!_hooked) { _hooked = true; HotSwap.Unloading += ChatCompleteView.DestroyAll; }
                ChatCompleteView.Ensure(__instance);
                ChatCompleteView v = ChatCompleteView.For(__instance);
                // Server_devcommands が F5 の窓に出す一行の候補と重ならないようにする
                if (v != null && v.Visible && __instance.m_search != null && __instance.m_search.text.Length > 0) __instance.m_search.text = "";
            }
            catch (Exception e) { FirstN.Log("cc_upd", 3, $"{ChatComplete.Tag} 付けられなかった: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Terminal), "UpdateInput")]
    public static class ChatComplete_Terminal_UpdateInput
    {
        private static bool Prefix(Terminal __instance)
        {
            try
            {
                ChatCompleteView v = ChatCompleteView.For(__instance);
                return v == null || !v.HandleKeys();
            }
            catch (Exception e)
            {
                FirstN.Log("cc_keys", 3, $"{ChatComplete.Tag} キーで落ちた: {e.Message}");
                return true;
            }
        }
    }
}
