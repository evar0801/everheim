using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// KeenCombat の英語を日本語にする（2026-11-14）。
    ///
    /// 作者の言葉:「英語見つけた。日本語にして。」（尖り杭の説明の FALCON BLITZ・Per hit・Pierce・Cooldown）
    ///
    /// KeenCombat 1.1.2 は技の名前・説明・項目名をコードに英語で決め打ちしていて、設定でも翻訳ファイルでも変えられない。
    /// そこで表示の後から差し替える:
    ///   ①武器の説明（ItemData.GetTooltip の全部の重なり・KeenCombat の後置きより後）: 印 `&lt;link="kc_skill"&gt;&lt;/link&gt;` から後ろだけを置き換える
    ///   ②状態の名前（Skill Cooldown・Frenzy…）: Hud.UpdateStatusEffects の前で m_name を差し替える
    ///   ③知らせ（Not enough health）: Player.Message（Character.Message を上書きしている）の前で差し替える
    /// 属性（Pierce など）はバニラの翻訳（$inventory_pierce…）から引くので、バニラの表示と同じ言葉になる。
    /// 技の名前は推奨で決めた（作者未決裁）。武器の11技と忍びは `tools/everheim_ja_tokens.tsv` の weaponskill_*_hint・`=Stealth` と同じ訳に揃えてある
    /// （HUD の技の名前・解説画面 CompendiumJa.cs と同じ言葉になるように・2026-11-14）。直すなら両方を直す。
    /// </summary>
    internal static class KeenCombatJa
    {
        internal const string Marker = "<link=\"kc_skill\"></link>";

        // 技の名前（英語の名前 → 日本語）。武器の説明では大文字で出るので、大文字でも引く
        internal static readonly Dictionary<string, string> Names = new Dictionary<string, string>
        {
            // 公開版では、文になっている英文の項目をこの表から外した（残しているのは名前と短い項目名。README の「公開版で外したもの」の短い語の範囲）
            { "Frenzy", "狂乱" },
            { "Onslaught", "猛攻" },
            { "Whirlwind", "旋風" },
            { "Assassination", "暗殺" },
            { "Bulwark", "守りの構え" },
            { "Ragnarök", "ラグナロク" },
            { "Regeneration", "再生" },
            { "Sanctuary", "聖域" },
            { "Thunderstruck", "雷纏い" },
            { "Earthquake", "地揺れ" },
            { "Stealth", "忍び" },
        };

        private static readonly Dictionary<string, string> Descriptions = new Dictionary<string, string>
        {
            // 公開版では空（他の mod の英文を鍵に持つ訳の表のため外した。README の「公開版で外したもの」）
        };

        // 項目名（"Label: " の形と、太字の見出し）。長いものから当てる
        private static readonly (string en, string ja)[] Labels =
        {
            // 公開版では、文になっている英文の項目をこの表から外した（残しているのは名前と短い項目名。README の「公開版で外したもの」の短い語の範囲）
            ("<b>Finisher</b>", "<b>とどめ</b>"),
            ("Cooldown: ", "待ち時間: "),
            ("Duration: ", "効果時間: "),
            ("Summons: ", "呼ぶ数: "),
            ("Stealth: ", "忍び: "),
            ("Radius: ", "範囲: "),
            ("Freeze: ", "凍結: "),
            ("Regen: ", "回復: "),
            ("Shots: ", "射数: "),
            ("Heal: ", "回復: "),
            ("Slow: ", "減速: "),
        };

        // 値の中の英語
        private static readonly (string en, string ja)[] Values =
        {
            // 公開版では、文になっている英文の項目をこの表から外した（残しているのは名前と短い項目名。README の「公開版で外したもの」の短い語の範囲）
            ("% enemies & projectiles", "%（敵と飛び道具）"),
            (" HP/s", "/秒"),
            (" min", "分"),
        };

        private static readonly (string en, string key)[] DamageTypes =
        {
            ("Blunt", "$inventory_blunt"), ("Slash", "$inventory_slash"), ("Pierce", "$inventory_pierce"),
            ("Fire", "$inventory_fire"), ("Frost", "$inventory_frost"), ("Lightning", "$inventory_lightning"),
            ("Poison", "$inventory_poison"), ("Spirit", "$inventory_spirit"),
        };

        private static Dictionary<string, string> _upper;

        private static string L(string token)
        {
            try { return Localization.instance != null ? Localization.instance.Localize(token) : token; }
            catch { return token; }
        }

        internal static string Tooltip(string s)
        {
            int at = s.IndexOf(Marker, StringComparison.Ordinal);
            if (at < 0) return s;
            string head = s.Substring(0, at), tail = s.Substring(at);
            if (_upper == null) _upper = Names.ToDictionary(kv => kv.Key.ToUpperInvariant(), kv => kv.Value);
            foreach (var kv in _upper) tail = tail.Replace("<b>" + kv.Key + "</b>", "<b>" + kv.Value + "</b>");
            foreach (var kv in Descriptions) tail = tail.Replace(kv.Key, kv.Value);
            foreach (var (en, ja) in Labels) tail = tail.Replace(en, ja);
            foreach (var (en, key) in DamageTypes)
            {
                string ja = L(key);
                if (!string.IsNullOrEmpty(ja) && !ja.StartsWith("[")) tail = tail.Replace("\n" + en + ": ", "\n" + ja + ": ");
            }
            foreach (var (en, ja) in Values) tail = tail.Replace(en, ja);
            return head + tail;
        }

        internal static readonly Dictionary<string, string> Messages = new Dictionary<string, string>
        {
            // 公開版では空（他の mod の英文を鍵に持つ訳の表のため外した。README の「公開版で外したもの」）
        };
    }

    [HarmonyPatch]
    public static class KeenCombatJa_Tooltip
    {
        private static IEnumerable<MethodBase> TargetMethods() =>
            typeof(ItemDrop.ItemData).GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Where(IsItemTooltip).Cast<MethodBase>();

        /// <summary>品を最初の引数に取り、文字列を返す GetTooltip の重ね書き（版で引数の数が変わっても全部を拾う）。</summary>
        private static bool IsItemTooltip(MethodInfo method)
        {
            if (method.Name != "GetTooltip" || method.ReturnType != typeof(string)) return false;
            ParameterInfo[] args = method.GetParameters();
            return args.Length > 0 && args[0].ParameterType == typeof(ItemDrop.ItemData);
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ref string __result)
        {
            if (string.IsNullOrEmpty(__result) || __result.IndexOf(KeenCombatJa.Marker, StringComparison.Ordinal) < 0) return;
            try { __result = KeenCombatJa.Tooltip(__result); }
            catch (Exception e) { FirstN.Log("kcja_tip", 3, $"[KeenCombatJa] 説明の差し替えで落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Hud), "UpdateStatusEffects")]
    public static class KeenCombatJa_StatusEffects
    {
        private static void Prefix(List<StatusEffect> __0)
        {
            if (__0 == null) return;
            foreach (StatusEffect se in __0)
                if (se != null && se.m_name != null && KeenCombatJa.Names.TryGetValue(se.m_name, out string ja)) se.m_name = ja;
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.Message))]
    public static class KeenCombatJa_Message
    {
        private static void Prefix(ref string __1)
        {
            if (__1 != null && KeenCombatJa.Messages.TryGetValue(__1, out string ja)) __1 = ja;
        }
    }
}
