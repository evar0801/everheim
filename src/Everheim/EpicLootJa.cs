using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// EpicLoot の設定画面（Quick Configure・「EPIC LOOT - バランス」など）の英語を日本語にする（2026-11-14）。
    ///
    /// 作者の言葉:「task1.epiclootの設定ページ英語になってる。」
    ///
    /// EpicLoot 0.12 系の設定画面は、ページ名とボタンだけが翻訳の鍵（$mod_epicloot_cfg_*）を通り、
    /// 項目名・見出し・読み出し（Current template: …）はコードとアセットに英語で決め打ちされている。
    /// 翻訳ファイルでは届かないので、表示の後から差し替える:
    ///   ①QuickConfigureTool.L の後置き: 項目名と選択肢（BossKillUnlocks… などの切り替え）が L を通るので、ここで英語→日本語
    ///   ②BuildPanel の後置き: 画面の根に EpicLootJaScanner を付け、文字が変わったものだけ辞書と型で置き換える（アセットの見出し・読み出し・題）
    ///   ③QuickConfigTooltip.Show の前置き: ツールチップの黄色い見出しを置き換える（説明の本文は英語のまま）
    /// 入力欄（TMP_InputField）の中の文字は値なので触らない。値は全部クロージャで持たれていて、表示の文字を読み返す所は無い
    /// （RowBinder.WireFlags・WireCycle を逆コンパイルで確認）。
    /// 言葉は jp-EpicLoot_Japanese の訳（付呪・魔力強化・供物・解呪・破片石・付呪机・精錬・討伐）に揃えた。
    /// </summary>
    public static class EpicLootJaConfig
    {
        public const string Section = "250_EpicLootJa";
        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "EpicLoot の設定画面（Mod設定 → Epic Loot）の英語を日本語にする。クライアントだけで効く。");
        }

        internal static bool On => Enabled == null || Enabled.Value;
    }

    internal static class EpicLootJa
    {
        internal const string ToolType = "EpicLoot.QuickConfig.QuickConfigureTool";
        internal const string TooltipType = "EpicLoot.QuickConfig.QuickConfigTooltip";

        // 英語 → 日本語（そのまま一致したものだけ置き換える）
        internal static readonly Dictionary<string, string> Dict = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // ── 見出し（アセット）
            // 公開版では、文になっている英文の項目をこの表から外した（残しているのは名前と短い項目名。README の「公開版で外したもの」の短い語の範囲）
            { "Drops", "ドロップ" },
            { "Enchantments (count, chance)", "付呪（数・確率）" },
            { "Sockets (count, chance)", "破片石の枠（数・確率）" },
            { "Enchantments", "付呪" },
            { "Tempering", "精錬" },
            { "Gambling", "ギャンブル" },
            { "Bounties", "討伐" },
            { "Target / iron / gold / coins", "対象 / 鉄 / 金 / コイン" },
            { "Interface", "インターフェース" },
            { "Inventory", "インベントリ" },
            { "Abilities", "能力" },
            { "Diagnostics", "診断" },
            { "Merchant", "商人" },
            { "History", "履歴" },
            { "Trophies", "トロフィー" },
            { "Requirements", "条件" },
            { "Rarity (chance)", "希少度（確率）" },

            // ── 表の列・小さな見出し
            { "Biome", "バイオーム" },
            { "Category", "分類" },
            { "Effect", "効果" },
            { "Feature", "機能" },
            { "Default", "既定" },
            { "Max", "最大" },
            { "Range (m)", "範囲 (m)" },
            { "Mode", "方式" },
            { "Coins", "コイン" },
            { "Rarity", "希少度" },
            { "Colour", "色" },
            { "Icon", "アイコン" },
            { "Add", "追加" },
            { "Cancel", "キャンセル" },
            { "Reset", "リセット" },
            { "Unlock", "解放" },

            // ── 希少度
            { "Magic", "魔法" },
            { "Rare", "レア" },
            { "Epic", "エピック" },
            { "Legendary", "伝説級" },
            { "Mythic", "神話級" },
            { "Ancient", "古代級" },

            // ── 付呪机の機能（EnchantingFeature・EnchantingTabs）
            { "Sacrifice", "供物" },
            { "ConvertMaterials", "素材の変換" },
            { "Convert", "素材の変換" },
            { "Enchant", "付呪" },
            { "Augment", "魔力強化" },
            { "Disenchant", "解呪" },
            { "Upgrade", "アップグレード" },
            { "Rune", "ルーン" },
            { "Storage", "収納" },
            { "Temper", "精錬" },

            // ── ボス
            { "Moder", "モデル" },
            { "Yagluth", "ヤグルス" },
            { "Queen", "クイーン" },
            { "Fader", "フェーダー" },
            { "Wishbone", "ウィッシュボーン" },

            // ── バランスのページ

            // ── 選択肢（列挙型の名前）
            { "Unlimited", "制限なし" },
            { "BossKillUnlocksCurrentBiomeItems", "ボスを倒すとそのバイオームの品が出る" },
            { "BossKillUnlocksNextBiomeItems", "ボスを倒すと次のバイオームの品が出る" },
            { "PlayerMustKnowRecipe", "レシピを知っている品だけ" },
            { "PlayerMustHaveCraftedItem", "作ったことのある品だけ" },
            { "BossKillUnlocksCurrentBiomePieces", "ボスを倒すとそのバイオームの建材" },
            { "BossKillUnlocksNextBiomePieces", "ボスを倒すと次のバイオームの建材" },
            { "BossKillUnlocksCurrentBiomeBounties", "ボスを倒すとそのバイオームの討伐" },
            { "BossKillUnlocksNextBiomeBounties", "ボスを倒すと次のバイオームの討伐" },
            { "OnePerPlayerOnServer", "サーバーの全員に1つずつ" },
            { "OnePerPlayerNearBoss", "ボスの近くの人に1つずつ" },
            { "OneExtraPerNearbyPlayer", "近くの人ごとに1つ追加" },
            { "MultiplyByNearbyPlayers", "近くの人数を掛ける" },
            { "KeepItem", "アイテムを残す" },
            { "ReduceEnchants", "付呪を減らす" },
            { "ReduceEnchantsAndRarity", "付呪と希少度を下げる" },
            { "DestroyItem", "アイテムを壊す" },
            { "StripSet", "セットを外す" },
            { "Free", "自由に外せる" },
            { "Break", "外すと壊れる" },
            { "BreakValueless", "価値のないものだけ壊れる" },
            { "BreakAll", "外すと全部壊れる" },
            { "Permanent", "外せない" },
            { "Blocked", "重ねられない" },
            { "Diminishing", "重ねるほど弱まる" },
            { "Full", "そのまま重なる" },

            // ── ドロップ・アドベンチャー（詳細のページ）
            { "ShowEquippedAndHotbarItemsInSacrificeTab", "装備中とホットバーの品を供物に並べる" },
            { "AudioVolumeAdjustment", "画面の効果音の音量" },

            // ── 能力のキー（ELConfig の鍵の名前＝ツールチップの見出し）
            { "EnableDebugMode", "デバッグモード" },
            { "OutputPatchedConfigFiles", "差し替えたファイルを書き出す" },
        };

        // 日本語のページ名を、EpicLoot の訳の言葉に揃える（バンドルの訳は「欠片石」「エンチャントテーブル」で、アイテムの訳と食い違う）
        private static readonly Dictionary<string, string> JaFix = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "欠片石とルーン", "破片石とルーン石" },
            { "エンチャントテーブル", "付呪机" },
        };

        private static readonly Dictionary<string, string> Presets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "balanced", "バランス型" },
            { "minimal", "最小限" },
            { "legendary", "伝説的" },
        };

        private static readonly (Regex re, Func<Match, string> to)[] Patterns =
        {
            (new Regex(@"^Epic Loot - (.+?)\s+\(Page (\d+) of (\d+)\)$"), m => $"Epic Loot - {T(m.Groups[1].Value)}（{m.Groups[2].Value}/{m.Groups[3].Value}）"),
            (new Regex(@"^Current template: (\S+)$"), m => "今のテンプレート: " + (Presets.TryGetValue(m.Groups[1].Value, out var p) ? p : m.Groups[1].Value)),
            (new Regex(@"^Balance preset: (.+)$"), m => "バランスのプリセット: " + T(m.Groups[1].Value)),
            (new Regex(@"^Of each drop: (\S+) items, (\S+) shard stones, (\S+) unidentified, (\S+) materials$"),
                m => $"アイテム {m.Groups[1].Value}・破片石 {m.Groups[2].Value}・未鑑定 {m.Groups[3].Value}・素材 {m.Groups[4].Value}"),
            (new Regex(@"^(\w+) default level$"), m => T(m.Groups[1].Value) + "の初期レベル"),
            (new Regex(@"^(\w+) max level$"), m => T(m.Groups[1].Value) + "の最大レベル"),
            (new Regex(@"^(\w+) Level (\d+) cost$"), m => $"{T(m.Groups[1].Value)} レベル{m.Groups[2].Value}の費用"),
            (new Regex(@"^(\w+) Unlock cost$"), m => $"{T(m.Groups[1].Value)} 解放の費用"),
            (new Regex(@"^Level (\d+)$"), m => "レベル" + m.Groups[1].Value),
            (new Regex(@"^(.+) Drop Mode$"), m => T(m.Groups[1].Value) + "の追加ドロップの出方"),
            (new Regex(@"^(.+)DropMode$"), m => T(m.Groups[1].Value) + "の追加ドロップの出方"),
            (new Regex(@"^(.+) Drop Player Range$"), m => T(m.Groups[1].Value) + "の追加ドロップを数える範囲"),
            (new Regex(@"^(.+)DropPlayerRange$"), m => T(m.Groups[1].Value) + "の追加ドロップを数える範囲"),
            (new Regex(@"^Ability Hotkey (\d+)$"), m => "能力のキー " + m.Groups[1].Value),
            (new Regex(@"^(\w+) Hotkey$"), m => m.Groups[1].Value + " のキー"),
            (new Regex(@"^(\w+) Gamepad Button$"), m => m.Groups[1].Value + " のゲームパッドのボタン"),
            (new Regex(@"^(\w+) Rarity Color$"), m => T(m.Groups[1].Value) + "の色"),
            (new Regex(@"^(\w+) Crafting Material Icon( Index)?$"), m => T(m.Groups[1].Value) + "の付呪素材のアイコン"),
            (new Regex(@"^(Iron|Gold|Adds) Min Level$"), m => Tier(m.Groups[1].Value) + "の最低レベル"),
            (new Regex(@"^(Iron|Gold|Adds) Max Level$"), m => Tier(m.Groups[1].Value) + "の最高レベル"),
            (new Regex(@"^(Iron|Gold|Adds) Health Multiplier$"), m => Tier(m.Groups[1].Value) + "の体力の倍率"),
            (new Regex(@"^Total (.+)% \(should be 100%\)$"), m => $"合計 {m.Groups[1].Value}%（100% にする）"),
            (new Regex(@"^(.+) \(mixed\)$"), m => T(m.Groups[1].Value) + "（混在）"),
            (new Regex(@"^(.+) \(read-only\)$"), m => T(m.Groups[1].Value) + "（変えられない）"),
        };

        private static string Tier(string t)
        {
            switch (t)
            {
                case "Iron": return "鉄の討伐";
                case "Gold": return "金の討伐";
                default: return "討伐の手下";
            }
        }

        /// <summary>辞書と型で置き換える。当たらなければ元のまま返す。</summary>
        internal static string T(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            if (Dict.TryGetValue(s, out var ja)) return ja;
            if (JaFix.TryGetValue(s, out ja)) return ja;
            // ASCII で始まらないものは訳さない（日本語・数字だけのもの）
            char c = s[0];
            if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'))) return s;
            foreach (var (re, to) in Patterns)
            {
                var m = re.Match(s);
                if (m.Success) return to(m);
            }
            return s;
        }

        /// <summary>ツールチップ「&lt;color=#FFCB6B&gt;見出し&lt;/color&gt;\n本文」の見出しと本文を、それぞれ辞書で置き換える。</summary>
        internal static string Tooltip(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            const string open = "<color=#FFCB6B>";
            const string close = "</color>\n";
            if (s.StartsWith(open, StringComparison.Ordinal))
            {
                int end = s.IndexOf(close, StringComparison.Ordinal);
                if (end > 0)
                {
                    string key = s.Substring(open.Length, end - open.Length);
                    string body = s.Substring(end + close.Length);
                    return open + T(key) + close + TipBody(body);
                }
            }
            string t = T(s);
            return ReferenceEquals(t, s) ? TipBody(s) : t;
        }

        private static readonly Regex SyncTag = new Regex(@"\s*\[(Not )?Synced with Server\]\s*$");
        private const string SaveSuffix = " Takes effect on Save.";

        // 変数の入るツールチップの本文
        private static readonly (Regex re, Func<Match, string> to)[] TipPatterns =
        {
            // 公開版では空（他の mod の英文を鍵に持つ訳の表のため外した。README の「公開版で外したもの」）
        };

        private static string TierName(string t) => t == "Iron" ? "鉄の討伐" : t == "Gold" ? "金の討伐" : "討伐の手下";

        /// <summary>ツールチップの本文を日本語にする。末尾の [Synced with Server] と「Takes effect on Save.」は外して訳し、付け直す。当たらなければ元のまま。</summary>
        internal static string TipBody(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            string core = s, tag = "", suffix = "";
            Match sm = SyncTag.Match(core);
            if (sm.Success)
            {
                core = core.Substring(0, sm.Index);
                tag = sm.Groups[1].Success ? "［同期しない］" : "［サーバーと同期］";
            }
            core = core.Trim();
            if (core.EndsWith(SaveSuffix.Trim(), StringComparison.Ordinal) && core.Length > SaveSuffix.Length)
            {
                core = core.Substring(0, core.Length - SaveSuffix.Trim().Length).Trim();
                suffix = " 保存で反映。";
            }
            string ja = null;
            if (EpicLootJaTips.Dict.TryGetValue(core, out var hit)) ja = hit;
            else
            {
                foreach (var (re, to) in TipPatterns)
                {
                    Match m = re.Match(core);
                    if (m.Success) { ja = to(m); break; }
                }
            }
            if (ja == null) return s;
            return ja + suffix + (tag.Length > 0 ? "\n" + tag : "");
        }
    }

    /// <summary>設定画面の根に付けて、文字が変わったものだけを置き換える。入力欄の中の文字（値）は触らない。</summary>
    internal sealed class EpicLootJaScanner : MonoBehaviour
    {
        private TMP_Text[] _texts;
        private readonly HashSet<int> _skip = new HashSet<int>();
        private readonly Dictionary<int, string> _last = new Dictionary<int, string>();
        private int _frame;

        private void Refresh()
        {
            _texts = GetComponentsInChildren<TMP_Text>(true);
            _skip.Clear();
            foreach (var f in GetComponentsInChildren<TMP_InputField>(true))
            {
                if (f.textComponent != null) _skip.Add(f.textComponent.GetInstanceID());
            }
        }

        private void LateUpdate()
        {
            if (!EpicLootJaConfig.On) return;
            if (_texts == null || (++_frame % 20) == 0) Refresh();
            foreach (var t in _texts)
            {
                if (t == null) continue;
                int id = t.GetInstanceID();
                if (_skip.Contains(id)) continue;
                string s = t.text;
                if (s == null) continue;
                if (_last.TryGetValue(id, out var prev) && ReferenceEquals(prev, s)) continue;
                string ja = EpicLootJa.T(s);
                if (!ReferenceEquals(ja, s) && ja != s)
                {
                    t.text = ja;
                    s = t.text;
                }
                _last[id] = s;
            }
        }
    }

    [HarmonyPatch]
    internal static class EpicLootJa_L_Patch
    {
        private static bool Prepare() => AccessTools.TypeByName(EpicLootJa.ToolType) != null;
        private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName(EpicLootJa.ToolType), "L", new[] { typeof(string) });

        private static void Postfix(ref string __result)
        {
            if (!EpicLootJaConfig.On) return;
            __result = EpicLootJa.T(__result);
        }
    }

    [HarmonyPatch]
    internal static class EpicLootJa_BuildPanel_Patch
    {
        private static FieldInfo _panelRoot;

        private static bool Prepare() => AccessTools.TypeByName(EpicLootJa.ToolType) != null;
        private static MethodBase TargetMethod()
        {
            var t = AccessTools.TypeByName(EpicLootJa.ToolType);
            _panelRoot = AccessTools.Field(t, "panelRoot");
            return AccessTools.Method(t, "BuildPanel");
        }

        private static void Postfix(bool __result)
        {
            if (!__result || _panelRoot == null) return;
            if (_panelRoot.GetValue(null) is GameObject root && root.GetComponent<EpicLootJaScanner>() == null)
            {
                root.AddComponent<EpicLootJaScanner>();
            }
        }
    }

    [HarmonyPatch]
    internal static class EpicLootJa_Tooltip_Patch
    {
        private static FieldInfo _text;

        private static bool Prepare() => AccessTools.TypeByName(EpicLootJa.TooltipType) != null;
        private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName(EpicLootJa.TooltipType), "Show");

        private static void Prefix(object target)
        {
            if (!EpicLootJaConfig.On || target == null) return;
            if (_text == null) _text = AccessTools.Field(target.GetType(), "Text");
            if (_text == null) return;
            if (_text.GetValue(target) is string s)
            {
                string ja = EpicLootJa.Tooltip(s);
                if (!ReferenceEquals(ja, s)) _text.SetValue(target, ja);
            }
        }
    }
}
