using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 🔴 **Therzie 以外の mod の表示名を日本語にする**（[V-157]）。
    ///
    /// なぜ要るか: Therzie 系は `config/TherzieTranslations/*.Japanese.yml` を外から読むので
    /// DataInstaller が yml を置けば済む。ところが southsil・BWA・BruteWeapons・Hugo・GoldenJude は
    /// そういう口を持たず、辞書に「騎士の鎧」を入れても**ゲームへ届く経路が無かった**（[V-155追記]）。
    /// Hugo と GoldenJude は日本語の単語そのものが無いので、鍵が `[htd_iron_fist]` のまま出ていた。
    ///
    /// 仕組み（assembly_guiutils の Localization を逆コンパイルして確認）:
    ///   ・`SetLanguage` は「`Clear()`（全消去）→ `SetupLanguage` → `OnLanguageChange`」。
    ///     言語を切り替えると足した単語は消えるので、**`SetupLanguage` の後に毎回入れ直す**。
    ///   ・`AddWord`（private）は辞書に入れるだけで、**翻訳結果のキャッシュ `m_cache` を消さない**。
    ///     入れた後に `EvictAll()` を呼ばないと、既に一度引いた英語名が残る。
    ///   ・他の mod（Jotunn 等）が後から英語を書き込むと上書きされるので、
    ///     `SetupLanguage` の後処理は**最後**に走らせ、メインメニュー表示時にももう一度入れる。
    ///
    /// 名前の正本は `tools/everheim_ja_tokens.tsv`（dll に埋め込み。ディスクには書き出さない）。
    ///
    /// 🔴 **翻訳の鍵を持たない mod（Shawesome のマント8件など）は別の道で直す**（[V-207]・[V-208]）。
    ///   ・`m_name` に `$` の語が無く英語名そのもの（`Valkyrie's Grace`）が入っているので、
    ///     `Localize` は何も訳さず素通しする（`FindNextWord` が `$` を探すだけ）。`AddWord` では届かない。
    ///   ・`m_name` を `$` の鍵へ書き換える手は採らない。覚えたレシピ（`Player.m_knownRecipes`）と
    ///     見つけた素材（`m_knownMaterial`）が `m_name` で保存されるので、既存のキャラが作り方を忘れる。
    ///   ・代わりに **`Localize` の戻り値の中の英語名を、日本語のときだけ日本語名へ置き換える**（表示だけを変える）。
    ///     拾ったときの通知や地面の名前のように、英語名が長い文の途中に入る場合も同じ置換で直る。
    ///   ・辞書のどの行がこれに当たるかは、**鍵に `$` の語の区切り文字（空白など）が入っているか**で決める。
    ///     区切り文字を含む語は `$` の鍵になりえないので、既存の鍵の行と取り違えない。
    ///   ・一語だけの英語名（空白なし）は、辞書の行の鍵の先頭に `=` を付けて印にする（`=Shroud<TAB>日本語`）。
    ///     印の行は `=` を外した英語名で置き換えに回し、`$` の鍵の辞書には入れない（[V-208追記]・2026-10-01）。
    ///     置き換えは文の途中でも行う（作者の回答: 英語名はすべて日本語にするのが望ましい）。
    ///   ・🔴 一語の英語名は、**語として出たときだけ**置き換える（前後が英数字なら置き換えない。`Shroud` で `Shrouded` を壊さない・
    ///     [V-221] 敵対レビュー② 指摘14）。空白などの区切りを含む英語名は、これまでどおり部分一致で置き換える。
    ///   ・印付きの行は辞書にまだ 0件（[V-221] 指摘15）。行の仕分け（<see cref="LocalizationInject.RawRules.TryParseLine"/>）と
    ///     置き換え（<see cref="LocalizationInject.RawRules.ReplaceNames"/>）は、GuaranteedEnchant.cs の自己検査が作り物の行で通している。
    /// </summary>
    internal static class LocalizationInjectConfig
    {
        private const string Section = "64_Localization";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> RawNames;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "Therzie 以外の mod（southsil・BWA・BruteWeapons・Hugo・GoldenJude）の装備名を、" +
                "言語が日本語のときだけ Everheim 同梱の訳で差し込む。名前の正本は tools/everheim_ja_tokens.tsv。");
            RawNames = config.Bind(
                Section, "RawNames", true,
                "翻訳の鍵（$付きの語）を持たず英語名そのものを名前にしている mod（Shawesome のマントなど）の名前を、" +
                "画面に出る直前に日本語へ置き換える（表示だけ。セーブや覚えたレシピには触らない）。" +
                "Enabled が false か、言語が日本語でないときは動かない。");
        }
    }

    internal static class LocalizationInject
    {
        // csproj の LogicalName と揃える。DataInstaller の接頭辞（epicloot./therzie.）とは別名なので書き出されない。
        private const string ResourceName = "Everheim.data.localization.Japanese.tsv";
        private const string TargetLanguage = "Japanese";

        private static readonly MethodInfo AddWordMethod = AccessTools.Method(typeof(Localization), "AddWord");
        private static readonly FieldInfo CacheField = AccessTools.Field(typeof(Localization), "m_cache");
        private static readonly FieldInfo InstanceField = AccessTools.Field(typeof(Localization), "m_instance");

        private static Dictionary<string, string> _words;

        // 状態効果の英文（空白をならしたもの）→ 日本語。辞書の `~` の行（2026-11-14）。
        private static readonly Dictionary<string, string> _seTexts = new Dictionary<string, string>(StringComparer.Ordinal);

        // 状態効果の英文のうち、数字だけが変わる文（`~Boost … +{N}.<TAB>エイトル +{N}`）。{N} は数（小数も）で、訳の {N} へ順に入る（2026-12-06）。
        private static readonly List<KeyValuePair<System.Text.RegularExpressions.Regex, string>> _sePatterns = new List<KeyValuePair<System.Text.RegularExpressions.Regex, string>>();

        /// <summary>状態効果の名前・説明の英文の訳（辞書の ~ 行。無ければ text をそのまま返す）。鍵（$…）で始まる文は触らない。ui_lab も同じ関数を呼ぶ。</summary>
        public static string SeTextFor(string text)
        {
            if (string.IsNullOrEmpty(text) || text.StartsWith("$", StringComparison.Ordinal)) return text;
            Load();
            string n = NormalizeSpace(text);
            if (_seTexts.TryGetValue(n, out string ja)) return ja;
            foreach (KeyValuePair<System.Text.RegularExpressions.Regex, string> kv in _sePatterns)
            {
                System.Text.RegularExpressions.Match m = kv.Key.Match(n);
                if (!m.Success) continue;
                string r = kv.Value;
                for (int g = 1; g < m.Groups.Count; g++)
                {
                    int i = r.IndexOf("{N}", StringComparison.Ordinal);
                    if (i < 0) break;
                    r = r.Substring(0, i) + m.Groups[g].Value + r.Substring(i + 3);
                }
                return r;
            }
            return text;
        }

        // 品の説明の英文 → 日本語。辞書の `@品の内部名<TAB>日本語` の行（2026-12-06）。説明に鍵を持たず英文そのものを入れている mod
        //（Shawesome の神器など）は Localize では訳せず、英文は改行を含むので部分一致の置き換えも当てにならない。内部名で引いて差し替える。
        private static readonly Dictionary<string, string> _descTexts = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Everheim が説明の後ろに足す印（OfftableEffects の固有効果）。差し替えるのはこれより前だけ。</summary>
        internal const string DescTailMark = "<color=#ffb75c>";

        /// <summary>
        /// 説明の差し替え後の文（ゲームの外で呼べる）。ja が無い・説明が鍵（$…）・もう差し替え済みなら current をそのまま返す。
        /// current の中に固有効果の印があれば、印から後ろは残す（どちらの後置きが先に走っても同じ結果になる）。
        /// </summary>
        public static string ComposeDescription(string current, string ja)
        {
            if (string.IsNullOrEmpty(ja) || current == null) return current;
            if (current.StartsWith("$", StringComparison.Ordinal) || current.StartsWith(ja, StringComparison.Ordinal)) return current;
            int i = current.IndexOf(DescTailMark, StringComparison.Ordinal);
            return i < 0 ? ja : ja + "  " + current.Substring(i);
        }

        /// <summary>内部名から、差し替え後の説明（辞書に無い・日本語でないときは current のまま）。ui_lab も同じ関数を呼ぶ。</summary>
        public static string DescriptionFor(string prefab, string current)
        {
            Load();
            if (!_rawActiveOrWords || string.IsNullOrEmpty(prefab) || !_descTexts.TryGetValue(prefab, out string ja)) return current;
            return ComposeDescription(current, ja);
        }

        /// <summary>辞書の @ 行で、品の説明の英文を日本語へ差し替える（日本語のときだけ・ObjectDB の上で）。</summary>
        public static void ApplyDescriptions(ObjectDB db, string when)
        {
            if (db == null || db.m_items == null || !_rawActiveOrWords || _descTexts.Count == 0) return;
            int n = 0;
            foreach (UnityEngine.GameObject go in db.m_items)
            {
                ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
                ItemDrop.ItemData.SharedData s = drop?.m_itemData?.m_shared;
                if (s == null || !_descTexts.ContainsKey(go.name)) continue;
                string d = DescriptionFor(go.name, s.m_description);
                if (!ReferenceEquals(d, s.m_description) && d != s.m_description) { s.m_description = d; n++; }
            }
            FirstN.Log("64_Localization.desc", 6, $"[Everheim] 64_Localization {when}: 品の説明の英文を日本語へ {n} 件（辞書の @ 行 {_descTexts.Count} 件）");
        }

        internal static string NormalizeSpace(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return "";
            }

            System.Text.StringBuilder sb = new System.Text.StringBuilder(s.Length);
            bool space = false;
            foreach (char c in s)
            {
                if (char.IsWhiteSpace(c))
                {
                    space = sb.Length > 0;
                    continue;
                }

                if (space)
                {
                    sb.Append(' ');
                    space = false;
                }

                sb.Append(c);
            }

            return sb.ToString();
        }

        /// <summary>
        /// 鍵を持たない mod の状態効果（Southsil のセット効果・Shawesome・Warfare など）の名前と説明を、
        /// 日本語のときだけ ObjectDB の上で日本語の文へ差し替える。品から参照される効果（セット・装備・食べ物・攻撃）も見る。
        /// </summary>
        public static void ApplyStatusEffects(ObjectDB db, string when)
        {
            if (db == null || !_rawActiveOrWords || _seTexts.Count == 0)
            {
                return;
            }

            HashSet<StatusEffect> seen = new HashSet<StatusEffect>();
            int names = 0;
            int tips = 0;

            void Fix(StatusEffect se)
            {
                if (se == null || !seen.Add(se))
                {
                    return;
                }

                string ja = SeTextFor(se.m_name);
                if (ja != se.m_name)
                {
                    se.m_name = ja;
                    names++;
                }

                ja = SeTextFor(se.m_tooltip);
                if (ja != se.m_tooltip)
                {
                    se.m_tooltip = ja;
                    tips++;
                }
            }

            if (db.m_StatusEffects != null)
            {
                foreach (StatusEffect se in db.m_StatusEffects)
                {
                    Fix(se);
                }
            }

            if (db.m_items != null)
            {
                foreach (UnityEngine.GameObject go in db.m_items)
                {
                    ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
                    ItemDrop.ItemData.SharedData s = drop?.m_itemData?.m_shared;
                    if (s == null)
                    {
                        continue;
                    }

                    Fix(s.m_setStatusEffect);
                    Fix(s.m_equipStatusEffect);
                    Fix(s.m_consumeStatusEffect);
                    Fix(s.m_attackStatusEffect);
                }
            }

            FirstN.Log("64_Localization.se", 6,
                $"[Everheim] 64_Localization {when}: 状態効果の英文を日本語へ 名前 {names} 件・説明 {tips} 件（辞書の ~ 行 {_seTexts.Count} 件）");
        }

        /// <summary>
        /// 自分の訳を後から英語で書き戻す mod（CartographySkill は設定の文を Minimap.Awake と言語切り替えのたびに AddWord する）のあとで、
        /// 指定の鍵だけ入れ直す。日本語のときだけ。
        /// </summary>
        public static void Reapply(string when, params string[] keys)
        {
            Localization loc = InstanceField?.GetValue(null) as Localization;
            if (loc == null || !_rawActiveOrWords || _words == null || AddWordMethod == null)
            {
                return;
            }

            int n = 0;
            foreach (string k in keys)
            {
                string v;
                if (_words.TryGetValue(k, out v))
                {
                    AddWordMethod.Invoke(loc, new object[] { k, v });
                    n++;
                }
            }

            if (n > 0)
            {
                object cache = CacheField?.GetValue(loc);
                cache?.GetType().GetMethod("EvictAll", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.Invoke(cache, null);
            }

            FirstN.Log("64_Localization.reapply", 4, $"[Everheim] 64_Localization {when}: {n} 語を入れ直した");
        }

        // 日本語で差し込みが済んでいる間だけ true（英語名の置き換えの有無と別に持つ）。
        private static volatile bool _rawActiveOrWords;

        // 英語名 → 日本語名。長い名前から先に置き換える（短い名前が長い名前の一部だったときに半端に訳さないため）。
        private static KeyValuePair<string, string>[] _rawNames = new KeyValuePair<string, string>[0];
        // _rawNames と同じ並び。true の名前（一語）は、語として出たときだけ置き換える。
        private static bool[] _rawWholeWord = new bool[0];
        private static int _rawMinLength = int.MaxValue;

        // 言語が日本語で、差し込みを済ませた間だけ true。SetupLanguage のたびに付け直す。
        private static volatile bool _rawActive;

        /// <summary>プラグイン読み込み時。Localization がまだ無ければ何もしない（初回の読み込みは SetupLanguage 側で拾う）。</summary>
        public static void ApplyIfReady(string when)
        {
            Localization loc = InstanceField?.GetValue(null) as Localization;
            if (loc == null)
            {
                Plugin.Log.LogInfo($"[Everheim] 64_Localization {when}: Localization が未初期化なので、言語の読み込み時に差し込む");
                return;
            }
            Apply(loc, loc.GetSelectedLanguage(), when);
        }

        public static void Apply(Localization loc, string language, string when)
        {
            if (LocalizationInjectConfig.Enabled == null || !LocalizationInjectConfig.Enabled.Value || loc == null)
            {
                _rawActive = false;
                _rawActiveOrWords = false;
                return;
            }

            if (language != TargetLanguage)
            {
                _rawActive = false;
                _rawActiveOrWords = false;
                FirstN.Log("64_Localization.skip", 3, $"[Everheim] 64_Localization {when}: 言語={language} なので差し込まない");
                return;
            }

            Dictionary<string, string> words = Load();
            if (words.Count == 0)
            {
                return;
            }

            if (AddWordMethod == null)
            {
                Plugin.Log.LogWarning("[Everheim] 64_Localization: Localization.AddWord が見つからない（ゲーム更新で名前が変わった可能性）");
                return;
            }

            foreach (KeyValuePair<string, string> kv in words)
            {
                AddWordMethod.Invoke(loc, new object[] { kv.Key, kv.Value });
            }

            object cache = CacheField?.GetValue(loc);
            MethodInfo evict = cache?.GetType().GetMethod("EvictAll", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            evict?.Invoke(cache, null);

            _rawActiveOrWords = true;
            _rawActive = LocalizationInjectConfig.RawNames != null && LocalizationInjectConfig.RawNames.Value && _rawNames.Length > 0;

            FirstN.Log("64_Localization.apply", 8,
                $"[Everheim] 64_Localization {when}: {words.Count} 語を差し込んだ（言語={language}・キャッシュ消去={(evict != null ? "済" : "🔴 不可")}" +
                $"・英語名の置き換え={(_rawActive ? _rawNames.Length + " 件（うち印付き " + RawRules.MarkedRows + " 件）" : "なし")}）");
        }

        /// <summary>
        /// `Localize` の戻り値の中にある英語名（鍵を持たない mod の名前）を日本語名へ置き換える。
        /// 日本語で差し込みが済んでいる間だけ動く。`Localize` は毎フレーム呼ばれるので、短い文は長さで先に弾く。
        /// </summary>
        public static string ReplaceRawNames(string text)
        {
            if (!_rawActive || text == null || text.Length < _rawMinLength)
            {
                return text;
            }

            return RawRules.ReplaceNames(text, _rawNames, _rawWholeWord);
        }

        /// <summary>
        /// 辞書の行の仕分けと英語名の置き換えの中身（状態を持たない計算）。
        /// 入れ子にしてあるのは、ゲームの型に触らずに呼べるようにするため（外側の静的フィールドは Harmony と Localization を引く）。
        /// </summary>
        internal static class RawRules
        {
            // Localization.m_endChars と同じ文字。`$` の語はここで切れるので、これを含む鍵は `$` の鍵になりえない。
            internal static readonly char[] WordEndChars = " (){}[]+-!?/\\&%,.:-=<>\n".ToCharArray();

            /// <summary>辞書にある印（先頭の `=`）付きの行の数。読み込み前は 0。</summary>
            internal static int MarkedRows;

            /// <summary>
            /// 置き換えの中身（状態を持たない）。`wholeWord[i]` が true の名前は、前後が英数字でないときだけ置き換える。
            /// </summary>
            internal static string ReplaceNames(string text, KeyValuePair<string, string>[] names, bool[] wholeWord)
            {
                for (int i = 0; i < names.Length; i++)
                {
                    if (text.IndexOf(names[i].Key, StringComparison.Ordinal) < 0)
                    {
                        continue;
                    }

                    text = wholeWord != null && i < wholeWord.Length && wholeWord[i]
                        ? ReplaceWholeWord(text, names[i].Key, names[i].Value)
                        : text.Replace(names[i].Key, names[i].Value);
                }

                return text;
            }

            /// <summary>区切り文字（空白など）を含まない＝一語の英語名か。</summary>
            internal static bool IsSingleWord(string key)
            {
                return key.IndexOfAny(WordEndChars) < 0;
            }

            private static bool IsWordChar(char c)
            {
                return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9');
            }

            private static string ReplaceWholeWord(string text, string key, string value)
            {
                System.Text.StringBuilder sb = null;
                int copied = 0;
                int at = text.IndexOf(key, StringComparison.Ordinal);
                while (at >= 0)
                {
                    int end = at + key.Length;
                    bool boundary = (at == 0 || !IsWordChar(text[at - 1])) && (end == text.Length || !IsWordChar(text[end]));
                    if (boundary)
                    {
                        if (sb == null)
                        {
                            sb = new System.Text.StringBuilder(text.Length + 16);
                        }

                        sb.Append(text, copied, at - copied).Append(value);
                        copied = end;
                    }

                    int from = boundary ? end : at + 1;
                    at = from < text.Length ? text.IndexOf(key, from, StringComparison.Ordinal) : -1;
                }

                if (sb == null)
                {
                    return text;
                }

                sb.Append(text, copied, text.Length - copied);
                return sb.ToString();
            }

            /// <summary>
            /// 辞書の1行を仕分ける。`raw` が true なら「英語名の置き換え」に回す行（印付き、または区切り文字を含む鍵）、
            /// false なら `$` の鍵として AddWord する行。空行・コメント・列が足りない行・中身の無い行は false を返す。
            /// </summary>
            internal static bool TryParseLine(string line, out string key, out string value, out bool raw)
            {
                key = null;
                value = null;
                raw = false;
                if (string.IsNullOrEmpty(line) || line.StartsWith("#", StringComparison.Ordinal))
                {
                    return false;
                }

                string[] parts = line.Split('\t');
                if (parts.Length < 2)
                {
                    return false;
                }

                key = parts[0].Trim();
                value = parts[1].Trim();

                // 先頭の `=` は「英語名の置き換えに回す」印（[V-208追記]）。一語の英語名もこれで対象にする。
                bool marked = key.StartsWith("=", StringComparison.Ordinal);
                key = marked ? key.Substring(1).Trim() : key.TrimStart('$');
                if (key.Length == 0 || value.Length == 0)
                {
                    return false;
                }

                // 印付き、または区切り文字を含む鍵＝英語名そのもの（[V-208]）。AddWord では届かないので置き換えの表へ。
                raw = marked || !IsSingleWord(key);
                return true;
            }
        }

        private static Dictionary<string, string> Load()
        {
            if (_words != null)
            {
                return _words;
            }

            _words = new Dictionary<string, string>(StringComparer.Ordinal);
            Dictionary<string, string> raw = new Dictionary<string, string>(StringComparer.Ordinal);
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName))
            {
                if (stream == null)
                {
                    Plugin.Log.LogWarning($"[Everheim] 64_Localization: 埋め込みリソース {ResourceName} が無い（csproj を確認）");
                    return _words;
                }

                using (StreamReader reader = new StreamReader(stream))
                {
                    string line;
                    int marked = 0;
                    while ((line = reader.ReadLine()) != null)
                    {
                        string key;
                        string value;
                        bool isRaw;
                        // `~` の行＝状態効果の英文（名前・説明）。毎フレームの置き換えには入れず、ObjectDB の読み込み後に
                        // 空白をならした完全一致で差し替える（説明は改行を含むので、部分一致では当たらないことがある）。
                        if (line.StartsWith("~", StringComparison.Ordinal))
                        {
                            string[] se = line.Substring(1).Split('\t');
                            if (se.Length >= 2 && se[0].Trim().Length > 0 && se[1].Trim().Length > 0)
                            {
                                string sk = NormalizeSpace(se[0]);
                                if (sk.Contains("{N}"))
                                {
                                    string rx = "^" + System.Text.RegularExpressions.Regex.Escape(sk).Replace("\\{N}", "([0-9]+(?:\\.[0-9]+)?)") + "$";
                                    _sePatterns.Add(new KeyValuePair<System.Text.RegularExpressions.Regex, string>(new System.Text.RegularExpressions.Regex(rx), se[1].Trim()));
                                }
                                else
                                {
                                    _seTexts[sk] = se[1].Trim();
                                }
                            }

                            continue;
                        }

                        // `@` の行＝品の説明（内部名で引く）。
                        if (line.StartsWith("@", StringComparison.Ordinal))
                        {
                            string[] de = line.Substring(1).Split('\t');
                            if (de.Length >= 2 && de[0].Trim().Length > 0 && de[1].Trim().Length > 0)
                            {
                                _descTexts[de[0].Trim()] = de[1].Trim();
                            }

                            continue;
                        }

                        if (!RawRules.TryParseLine(line, out key, out value, out isRaw))
                        {
                            continue;
                        }

                        if (isRaw)
                        {
                            raw[key] = value;
                            if (line.TrimStart().StartsWith("=", StringComparison.Ordinal))
                            {
                                marked++;
                            }
                        }
                        else
                        {
                            _words[key] = value;
                        }
                    }

                    RawRules.MarkedRows = marked;
                }
            }

            List<KeyValuePair<string, string>> sorted = new List<KeyValuePair<string, string>>(raw);
            sorted.Sort((a, b) => b.Key.Length.CompareTo(a.Key.Length));
            bool[] wholeWord = new bool[sorted.Count];
            for (int i = 0; i < sorted.Count; i++)
            {
                wholeWord[i] = RawRules.IsSingleWord(sorted[i].Key);
            }

            _rawWholeWord = wholeWord;
            _rawNames = sorted.ToArray();
            _rawMinLength = sorted.Count > 0 ? sorted[sorted.Count - 1].Key.Length : int.MaxValue;

            return _words;
        }
    }

    // 🔴 英語名そのものを名前にしている品の表示だけを日本語にする（[V-208]）。
    //    `Localize(string, params string[])` は内側で `Localize(string)` を呼んだ後に語を差し込むので、両方に掛ける。
    [HarmonyPatch(typeof(Localization), nameof(Localization.Localize), new Type[] { typeof(string) })]
    public static class Localization_Localize_RawNames
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ref string __result)
        {
            __result = LocalizationInject.ReplaceRawNames(__result);
        }
    }

    [HarmonyPatch(typeof(Localization), nameof(Localization.Localize), new Type[] { typeof(string), typeof(string[]) })]
    public static class Localization_LocalizeWords_RawNames
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ref string __result)
        {
            __result = LocalizationInject.ReplaceRawNames(__result);
        }
    }

    [HarmonyPatch(typeof(Localization), nameof(Localization.SetupLanguage))]
    public static class Localization_SetupLanguage_Inject
    {
        // 他の mod が同じ場所で英語を書き込んでも、その後に入れ直す。
        [HarmonyPriority(Priority.Last)]
        [HarmonyAfter("com.jotunn.jotunn")]
        private static void Postfix(Localization __instance, string language)
        {
            LocalizationInject.Apply(__instance, language, "言語の読み込み");
        }
    }

    [HarmonyPatch(typeof(FejdStartup), "Start")]
    public static class FejdStartup_Start_LocalizationInject
    {
        // 全 mod の初期化が済んだ後（メインメニュー）にもう一度。後から英語で上書きされた分を取り戻す。
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            Localization loc = Localization.instance;
            LocalizationInject.Apply(loc, loc?.GetSelectedLanguage(), "メインメニュー");
        }
    }

    // 状態効果の英文（辞書の ~ 行）。mod が ObjectDB.Awake の後処理で品を足すので、その後に走らせる。
    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_LocalizationInjectSE
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            // KeenCombat は ObjectDB.Awake の後処理で weaponskill_* を英語で AddWord する。その後に辞書をまるごと入れ直す。
            Localization loc = Localization.instance;
            if (loc != null && loc.GetSelectedLanguage() == "Japanese")
            {
                LocalizationInject.Apply(loc, "Japanese", "ObjectDB.Awake");
            }

            LocalizationInject.ApplyStatusEffects(__instance, "ObjectDB.Awake");
            LocalizationInject.ApplyDescriptions(__instance, "ObjectDB.Awake");
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ObjectDB_CopyOtherDB_LocalizationInjectSE
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            LocalizationInject.ApplyStatusEffects(__instance, "ObjectDB.CopyOtherDB");
            LocalizationInject.ApplyDescriptions(__instance, "ObjectDB.CopyOtherDB");
        }
    }

    // CartographySkill は skill_1337 と csSkillDescription を設定の英文で AddWord し直す（Minimap.Awake・言語切り替え・設定変更のたび）。
    // その後に日本語を入れ直す。mod が無ければ Prepare が false を返して何もしない。
    [HarmonyPatch]
    public static class CartographySkill_UpdateLocalization_Reapply
    {
        private static MethodBase _target;

        private static bool Prepare()
        {
            Type t = AccessTools.TypeByName("Advize_CartographySkill.CartographySkill");
            _target = t != null ? AccessTools.Method(t, "UpdateLocalization") : null;
            return _target != null;
        }

        private static MethodBase TargetMethod() => _target;

        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            LocalizationInject.Reapply("CartographySkill の書き戻しの後", "skill_1337", "csSkillDescription");
        }
    }
}
