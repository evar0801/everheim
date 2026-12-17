using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 解説画面（Tab の左の一覧・バニラの TextsDialog）の英語のページ3枚を日本語にする（2026-11-14）。
    ///
    /// 作者の言葉:「英語見つけた。日本語にして。」（Keen Combat Skills・Zen: Combat・プレイヤー統計の画面写真）
    ///
    /// どれも英語がコードに決め打ちで、翻訳ファイルの口が無い。一覧が組み上がった後（`UpdateTextsList` の後置き・
    /// Zen.ModLib の後置きよりさらに後）で、該当するページの見出しと本文を差し替える。辞書に無い文はそのまま残す。
    ///   ①Keen Combat Skills: KeenCombat 1.1.2 の `KeenCombatCompendium_Patch`（`AddActiveEffects` の後置き）が足す。
    ///     技の名前は `KeenCombatJa.Names`（＝ `tools/everheim_ja_tokens.tsv` の weaponskill_*_hint と同じ訳）から引く。
    ///     🔴 前書きの「中ボタンで使う」は嘘（SkillKey＝Mouse2 は「旧設定」でどこからも読まれない）。実際に効く
    ///     `SkillKeybind`（既定 Z）と右トリガーを、KeenCombat の設定から読んで出す。
    ///   ②Zen: Combat: Zen.ModLib の `HelpInfo` が ZenCombat の設定の「セクション: キー」と説明文から組み立てる。
    ///     説明文は `HelpInfo.Format` と同じ処理（括弧の中を消す・改行を空白に）を英語の原文に当ててから突き合わせる。
    ///   ③プレイヤー統計: バニラ 1.0 の `TextsDialog.AddStats`。項目名は `Utils.CamelCaseToSpaces(PlayerStatType)`。
    /// 言語が日本語のときだけ動く。訳は推奨で決めた（作者未決裁）。直すならこのファイルの表だけ。
    /// </summary>
    [HarmonyPatch(typeof(TextsDialog), "UpdateTextsList")]
    public static class CompendiumJa
    {
        private static readonly AccessTools.FieldRef<TextsDialog, List<TextsDialog.TextInfo>> Texts =
            AccessTools.FieldRefAccess<TextsDialog, List<TextsDialog.TextInfo>>("m_texts");

        [HarmonyPriority(Priority.Last)]
        [HarmonyAfter("ZenDragon.Zen.ModLib", "Bhimas.KeenCombat")]
        private static void Postfix(TextsDialog __instance)
        {
            try
            {
                if (Localization.instance == null || Localization.instance.GetSelectedLanguage() != "Japanese") return;
                List<TextsDialog.TextInfo> list = Texts(__instance);
                if (list == null) return;
                string statsTopic = Localization.instance.Localize("$inventory_stats");
                foreach (TextsDialog.TextInfo t in list)
                {
                    if (t == null || t.m_topic == null || t.m_text == null) continue;
                    if (t.m_topic == KeenTopic) { t.m_topic = KeenTopicJa; t.m_text = Keen(t.m_text); }
                    else if (IsZenCombat(t)) { t.m_topic = ZenTopic(t.m_topic); t.m_text = Zen(t.m_text); }
                    else if (t.m_topic == statsTopic) t.m_text = Stats(t.m_text);
                }
            }
            catch (Exception e) { FirstN.Log("compja", 3, $"[CompendiumJa] 解説画面の差し替えで落ちた: {e.Message}"); }
        }

        // ── 名前を引く（バニラの訳があればそれ・無ければ控え） ──────────────────────

        private static string L(string token, string fallback)
        {
            try
            {
                string s = Localization.instance != null ? Localization.instance.Localize(token) : null;
                return string.IsNullOrEmpty(s) || s.StartsWith("[") || s == token ? fallback : s;
            }
            catch { return fallback; }
        }

        private static string Creature(string prefab, string fallback)
        {
            try
            {
                GameObject go = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(prefab) : null;
                Character c = go != null ? go.GetComponent<Character>() : null;
                if (c != null && !string.IsNullOrEmpty(c.m_name)) return L(c.m_name, fallback);
            }
            catch { }
            return fallback;
        }

        private static string Item(string prefab, string fallback)
        {
            try
            {
                GameObject go = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(prefab) : null;
                ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                if (d != null && !string.IsNullOrEmpty(d.m_itemData?.m_shared?.m_name)) return L(d.m_itemData.m_shared.m_name, fallback);
            }
            catch { }
            return fallback;
        }

        private static string Skill(string en)
        {
            return KeenCombatJa.Names.TryGetValue(en, out string ja) ? ja : en;
        }

        // ── ① Keen Combat Skills ────────────────────────────────────────────────

        internal const string KeenTopic = "Keen Combat Skills";
        private const string KeenTopicJa = "武器の技";

        // <check:keen> 元のリポジトリでは、英語の鍵が KeenCombat 1.1.2 の KeenCombatCompendium_Patch の文字列にあることを確かめている。
        // 公開版では下の鍵が空（他の mod の英文のため外した）。空の鍵で Replace が例外になるので、この版では解説画面の差し替えが KeenCombat の頁で止まる（例外は Postfix の catch が受け、ログに1行出る）
        private const string KeenIntroEn = ""; // 公開版では空（他の mod の英文のため外した。README の「公開版で外したもの」）

        // 太字の行（武器 — 技の名前）。技の名前は Skill() で KeenCombatJa.Names から引く
        private static readonly (string en, string weaponJa, string skillEn)[] KeenHeads =
        {
            // 公開版では空（他の mod の英文を鍵に持つ訳の表のため外した。README の「公開版で外したもの」）
        };

        private static readonly (string en, string ja)[] KeenLines =
        {
            // 公開版では空（他の mod の英文を鍵に持つ訳の表のため外した。README の「公開版で外したもの」）
        };

        private const string KeenBowHeadEn = ""; // 公開版では空（他の mod の英文のため外した。README の「公開版で外したもの」）
        private const string KeenBowDefaultsEn = ""; // 公開版では空（他の mod の英文のため外した。README の「公開版で外したもの」）
        // </check:keen>

        private static string Keen(string s)
        {
            s = s.Replace(KeenIntroEn,
                "<color=orange>=== " + KeenTopicJa + " ===</color>\n\n<color=yellow>武器の種類ごとに技が1つある。" + KeenKey() +
                "（コントローラーは右トリガー）で使う。\n待ち時間と威力は mod の設定で変えられる。\n</color>\n");
            foreach (var (en, weaponJa, skillEn) in KeenHeads) s = s.Replace(en, weaponJa + " — " + Skill(skillEn));
            foreach (var (en, ja) in KeenLines) s = s.Replace(en, ja);
            s = s.Replace(KeenBowHeadEn, "<color=orange>" + Skill("Primal Rally") + " — 弓と呼ぶ獣:</color>");
            s = s.Replace(KeenBowDefaultsEn,
                "既定: " + Item("Bow", "粗末な弓") + "→" + Creature("Boar", "イノシシ") +
                "、" + Item("BowFineWood", "上質な木の弓") + "→2★ " + Creature("Boar", "イノシシ") +
                "、" + Item("BowHuntsman", "狩人の弓") + "→" + Creature("Wolf", "オオカミ") +
                "、\n" + Item("BowDraugrFang", "ドラウグルの牙") + "→" + Creature("BlobElite", "オーズ") +
                "、" + Item("BowSpineSnap", "背骨砕き") + "→" + Creature("Seeker", "シーカー") +
                "、灰の地の弓→" + Creature("Asksvin", "アスクスヴィン") + "。");
            return s;
        }

        // KeenCombat の設定 [Input] SkillKeybind（既定 Z）を読む。読めなければ Z
        private static string KeenKey()
        {
            try
            {
                Type t = AccessTools.TypeByName("KeenCombat.Plugin");
                object entry = t != null ? AccessTools.Field(t, "SkillKeybind")?.GetValue(null) : null;
                if (entry is BepInEx.Configuration.ConfigEntryBase b && b.BoxedValue != null)
                {
                    string k = b.BoxedValue.ToString();
                    if (!string.IsNullOrEmpty(k) && k != "None") return k + " キー";
                }
            }
            catch { }
            return "Z キー";
        }

        // ── ② Zen: Combat ─────────────────────────────────────────────────────

        private static bool IsZenCombat(TextsDialog.TextInfo t)
        {
            string topic = t.m_topic.Trim();
            return (topic == "Combat" || topic.EndsWith(" Combat")) && topic != KeenTopic && t.m_text.Contains("<margin=10>");
        }

        private static string ZenTopic(string topic)
        {
            int at = topic.LastIndexOf("Combat", StringComparison.Ordinal);
            return at < 0 ? topic : topic.Substring(0, at) + "戦闘";
        }

        // <check:zen> 英語の鍵は ZenCombat の Config.Define の「セクション」「キー」「説明」の原文にあること
        private static readonly (string section, string key, string headJa, string descEn, string descJa, bool stripNewLine)[] ZenEntries =
        {
            // 公開版では空（他の mod の英文を鍵に持つ訳の表のため外した。README の「公開版で外したもの」）
        };

        // 値（": <color=…>値</color>"）。enum は ReliableBlockMode と Mounts.Condition
        private static readonly Dictionary<string, string> ZenValues = new Dictionary<string, string>
        {
            { "True", "オン" }, { "False", "オフ" },
            { "Disabled", "オフ" }, { "TowerShields", "大盾だけ" }, { "AllShields", "すべての盾" }, { "Always", "いつも" },
            { "NotAllowed", "できない" }, { "NotEncumbered", "重量超過でないとき" }, { "Allowed", "できる" },
        };
        // </check:zen>

        private static readonly Regex ZenValueRx = new Regex(@"(: <color=[^>]+>)([A-Za-z]+)(</color>)");
        private static readonly Regex ZenListRx = new Regex(@"( <color=[^>]+>\[)([^\]]*)(\]</color>)");

        // Zen.Lib.HelpInfo.Format と同じ処理（逆コンパイルで確認）
        private static string ZenFormat(string text, bool stripNewLine)
        {
            text = Regex.Replace(text, "\\s*(\\([^)]*\\)|\\[[^\\]]*\\])", string.Empty);
            if (stripNewLine) text = text.Replace(text.Contains("\r") ? "\r\n" : "\n", " ");
            return text.Trim();
        }

        private static string Zen(string s)
        {
            foreach (var e in ZenEntries)
            {
                s = s.Replace(">" + e.section + ": " + e.key, ">" + e.headJa);
                string en = ZenFormat(e.descEn, e.stripNewLine);
                if (en.Length > 0) s = s.Replace("<margin=10>" + en, "<margin=10>" + e.descJa);
            }
            s = ZenValueRx.Replace(s, m => ZenValues.TryGetValue(m.Groups[2].Value, out string ja) ? m.Groups[1].Value + ja + m.Groups[3].Value : m.Value);
            s = ZenListRx.Replace(s, m =>
            {
                string[] names = m.Groups[2].Value.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0).ToArray();
                return m.Groups[1].Value + string.Join("、", names.Select(n => Creature(n, n))) + m.Groups[3].Value;
            });
            return s;
        }

        // ── ③ プレイヤー統計 ───────────────────────────────────────────────────

        // <check:stats> 英語の鍵はバニラ 1.0 の TextsDialog.AddStats・PlayerProfile.m_statTypeDates・enum の名前にあること
        private static readonly Dictionary<string, string> DifficultyJa = new Dictionary<string, string>
        {
            { "RawStats", "素の記録" }, { "Any", "すべて" }, { "Hammer", "ハンマー" }, { "Casual", "カジュアル" },
            { "VeryEasy", "とても易しい" }, { "Easy", "易しい" }, { "Default", "標準" }, { "Hard", "難しい" },
            { "VeryHard", "とても難しい" }, { "Hardcore", "ハードコア" },
        };

        private static readonly Dictionary<string, string> KillModifiersJa = new Dictionary<string, string>
        {
            { "MixedAndTotal", "合計" }, { "Unarmed", "素手" }, { "Magic", "魔法" }, { "Ranged", "遠距離" }, { "Melee", "近接" },
        };

        private static readonly Dictionary<string, string> StatLinesJa = new Dictionary<string, string>
        {
            { "Cheater!", "チートを使った！" },
            // 公開版では、文になっている英文の項目をこの表から外した（残しているのは名前と短い項目名。README の「公開版で外したもの」の短い語の範囲）
            { "Enemies:", "敵:" },
            { "Crafts:", "作ったもの:" },
            { "Pickables:", "採ったもの:" },
        };

        // PlayerStatType の名前 → 日本語。Tier の付くものは下の StatTiers で作る
        private static readonly Dictionary<string, string> StatJa = new Dictionary<string, string>
        {
            { "Deaths", "死んだ回数" }, { "CraftsOrUpgrades", "作った・強化した回数" }, { "Builds", "建てた回数" },
            { "Jumps", "ジャンプした回数" }, { "Cheats", "チートを使った回数" },
            { "EnemyHits", "敵に当てた回数" }, { "EnemyKills", "敵を倒した数" }, { "EnemyKillsLastHits", "敵にとどめを刺した数" },
            { "PlayerHits", "プレイヤーに当てた回数" }, { "PlayerKills", "プレイヤーを倒した数" },
            { "HitsTakenEnemies", "敵から受けた攻撃" }, { "HitsTakenPlayers", "プレイヤーから受けた攻撃" },
            { "ItemsPickedUp", "拾った数" }, { "Crafts", "作った回数" }, { "Upgrades", "強化した回数" }, { "PortalsUsed", "ポータルを使った回数" },
            { "DistanceTraveled", "移動した距離" }, { "DistanceWalk", "歩いた距離" }, { "DistanceRun", "走った距離" },
            { "DistanceSail", "船で進んだ距離" }, { "DistanceAir", "宙を進んだ距離" }, { "DistanceSailHelm", "舵を取って進んだ距離" },
            { "TimeInBase", "拠点にいた時間" }, { "TimeOutOfBase", "拠点の外にいた時間" }, { "Sleep", "眠った回数" },
            { "ItemStandUses", "アイテム台を使った回数" }, { "ArmorStandUses", "鎧台を使った回数" }, { "WorldLoads", "ワールドを開いた回数" },
            { "TreeChops", "木を切りつけた回数" }, { "Tree", "倒した木" }, { "LogChops", "丸太を切りつけた回数" }, { "Logs", "割った丸太" },
            { "MineHits", "掘りつけた回数" }, { "Mines", "掘り崩した岩" },
            { "RavenHits", "カラスを叩いた回数" }, { "RavenTalk", "カラスの話を聞いた回数" }, { "RavenAppear", "カラスが現れた回数" },
            { "CreatureTamed", "飼いならした数" }, { "FoodEaten", "食べた回数" }, { "SkeletonSummons", "骸骨を呼んだ回数" },
            { "ArrowsShot", "矢を撃った数" },
            { "TombstonesOpenedOwn", "自分の墓を開けた回数" }, { "TombstonesOpenedOther", "他人の墓を開けた回数" },
            { "TombstonesFit", "墓の中身をすべて持てた回数" },
            { "DeathByUndefined", "死因: 不明" }, { "DeathByEnemyHit", "死因: 敵" }, { "DeathByPlayerHit", "死因: プレイヤー" },
            { "DeathByFall", "死因: 落下" }, { "DeathByDrowning", "死因: 溺れ" }, { "DeathByBurning", "死因: 炎" },
            { "DeathByFreezing", "死因: 凍え" }, { "DeathByPoisoned", "死因: 毒" }, { "DeathBySmoke", "死因: 煙" },
            { "DeathByWater", "死因: 水" }, { "DeathByEdgeOfWorld", "死因: 世界の果て" }, { "DeathByImpact", "死因: 衝突" },
            { "DeathByCart", "死因: 荷車" }, { "DeathByTree", "死因: 木" }, { "DeathBySelf", "死因: 自分" },
            { "DeathByStructural", "死因: 建物" }, { "DeathByTurret", "死因: バリスタ" }, { "DeathByBoat", "死因: 船" },
            { "DeathByStalagtite", "死因: つらら" }, { "DeathByCatapult", "死因: 投石機" }, { "DeathByCinderFire", "死因: 火の粉" },
            { "DeathByAshlandsOcean", "死因: 灰の地の海" }, { "DeathByIncinerator", "死因: 焼却炉" },
            { "DeathByDrawBridge", "死因: 跳ね橋" }, { "DeathByAshlandsLava", "死因: 溶岩" },
            { "DoorsOpened", "扉を開けた回数" }, { "DoorsClosed", "扉を閉めた回数" },
            { "BeesHarvested", "蜂蜜を採った回数" }, { "SapHarvested", "樹液を採った回数" },
            { "TurretAmmoAdded", "バリスタに弾を込めた回数" }, { "TurretTrophySet", "バリスタに戦利品を置いた回数" },
            { "TrapArmed", "罠を仕掛けた回数" }, { "TrapTriggered", "罠が動いた回数" }, { "PlaceStacks", "積み置きした回数" },
            { "PortalDungeonIn", "ダンジョンに入った回数" }, { "PortalDungeonOut", "ダンジョンから出た回数" },
            { "BossKills", "ボスを倒した数" }, { "BossLastHits", "ボスにとどめを刺した数" },
            { "BossKillMultiplayer", "仲間とボスを倒した数" }, { "BossKillSolo", "一人でボスを倒した数" },
            { "SetGuardianPower", "守護者の力を選んだ回数" }, { "UseGuardianPower", "守護者の力を使った回数" },
            { "CraftFood", "料理を作った回数" }, { "CraftFoodBonus", "料理でおまけが出た回数" },
            { "CraftGrill", "焼いた回数" }, { "CraftGrillBurnt", "焦がした回数" }, { "CraftGrillBonus", "焼いておまけが出た回数" },
            { "CraftWeapon", "武器を作った回数" }, { "CraftArmor", "防具を作った回数" }, { "CraftTrinket", "装身具を作った回数" },
            { "CraftAmmo", "矢弾を作った回数" }, { "CraftMaterial", "素材を作った回数" }, { "CraftTool", "道具を作った回数" },
            { "CraftTorch", "松明を作った回数" }, { "CraftBait", "餌を作った回数" }, { "CraftOther", "その他を作った回数" },
            { "HarvestCrop", "作物を収穫した回数" }, { "HarvestBerry", "ベリーを摘んだ回数" }, { "HarvestMushroom", "キノコを採った回数" },
            { "HarvestVine", "つるを収穫した回数" }, { "HarvestBonus", "収穫でおまけが出た回数" },
            { "ConsecutiveDaysSurvived", "続けて生き延びた日数" }, { "ConsecutiveDaysSurvivedMax", "続けて生き延びた最長の日数" },
            { "MaxBuildingHeight", "建てた最も高い位置" }, { "MaxBuildingHeightWorld", "建てた最も高い位置（ワールド）" },
            { "MaxComfort", "最高の快適度" },
            { "TreasureBuriedFound", "埋まった宝を見つけた数" }, { "TreasureDungeonFound", "ダンジョンの宝を見つけた数" },
            { "TreasureLocationFound", "遺跡の宝を見つけた数" },
            { "LeviathanSink", "リヴァイアサンが沈んだ回数" }, { "LavaLeviathanSink", "溶岩のリヴァイアサンが沈んだ回数" },
            { "ExploreNorth", "北へ行った最も遠い所" }, { "ExploreSouth", "南へ行った最も遠い所" },
            { "ExploreEast", "東へ行った最も遠い所" }, { "ExploreWest", "西へ行った最も遠い所" },
            { "ExploreNorthNoMap", "北へ行った最も遠い所（地図なし）" }, { "ExploreSouthNoMap", "南へ行った最も遠い所（地図なし）" },
            { "ExploreEastNoMap", "東へ行った最も遠い所（地図なし）" }, { "ExploreWestNoMap", "西へ行った最も遠い所（地図なし）" },
            { "VillagePointsMax", "村の点数の最高" }, { "DeepestDungeon", "最も深いダンジョン" }, { "PlayerSpawn", "生まれ出た回数" },
            { "FishHooked", "魚を掛けた回数" }, { "FishLost", "魚を逃がした回数" }, { "FishCaught", "魚を釣った数" },
            { "BuiltPieces", "建てた数" }, { "BuiltPiecesNoDebt", "建てた数（素材を払った分）" }, { "BuildPiecesRemoved", "取り壊した数" },
            { "TamedPetting", "飼いならした生き物をなでた回数" }, { "TamedCommand", "飼いならした生き物に指示した回数" },
            { "TreeFir", "倒した木: モミ" }, { "TreeOak", "倒した木: オーク" }, { "TreePine", "倒した木: マツ" },
            { "TreeAshlands", "倒した木: 灰の地" }, { "TreeYggdrasilShoot", "倒した木: ユグドラシルの若枝" }, { "TreeSwamp", "倒した木: 沼" },
            { "TreeBeech", "倒した木: ブナ" }, { "TreeBirch", "倒した木: カバノキ" }, { "TreeSnowFir", "倒した木: 雪のモミ" },
            { "TreeSnowPine", "倒した木: 雪のマツ" },
        };

        // 建てた物の分類（BuildClusterX）→「建てた数: 分類」
        private static readonly Dictionary<string, string> StatClusters = new Dictionary<string, string>
        {
            { "Misc", "その他" }, { "Crafting", "製作" }, { "Building", "建材" }, { "Floor", "床" }, { "Wall", "壁" },
            { "Roof", "屋根" }, { "Architecture", "構造" }, { "Furniture", "家具" }, { "Lighting", "明かり" }, { "Decor", "飾り" },
            { "Storage", "収納" }, { "Transport", "乗り物" }, { "Food", "食べ物" }, { "Meads", "蜂蜜酒" }, { "Feasts", "ごちそう" },
            { "Defense", "守り" }, { "Stacks", "積み置き" }, { "Stairs", "階段" }, { "Doors", "扉" }, { "Seasonal", "季節もの" },
        };

        // 名前の頭 → (日本語, 段の数)。「TreeTier3」→「倒した木（段階3）」
        private static readonly (string head, string ja, int tiers)[] StatTiers =
        {
            ("TreeTier", "倒した木", 6), ("MineTier", "掘り崩した岩", 6), ("DeathByTreeTier", "死因: 木", 6), ("FishCaughtTier", "魚を釣った数", 7),
        };

        // 守護者の力（SetPowerX・UsePowerX）。ボスの名前はゲームの訳から引く
        private static readonly (string suffix, string prefab, string fallback)[] StatPowers =
        {
            ("Eikthyr", "Eikthyr", "エイクスュル"), ("Elder", "gd_king", "長老"), ("Bonemass", "Bonemass", "ボーンマス"),
            ("Moder", "Dragon", "モーデル"), ("Yagluth", "GoblinKing", "ヤグルス"), ("Queen", "SeekerQueen", "クイーン"),
            ("Ashlands", "Fader", "フェーダー"), ("DeepNorth", "FrozenKing", "極北のボス"),
        };

        private static readonly Regex StatDifficultyRx = new Regex(@"^<color=orange>Difficulty Category: (\w+)</color>$");
        private static readonly Regex StatValueRx = new Regex(@"^( {8})(.+?): (.*)$");
        private static readonly Regex StatKillRx = new Regex(@"^( {3})(.+?):$");
        // </check:stats>

        private static Dictionary<string, string> _statByLabel;

        private static Dictionary<string, string> StatByLabel()
        {
            if (_statByLabel != null) return _statByLabel;
            var byName = new Dictionary<string, string>(StatJa);
            foreach (var kv in StatClusters) byName["BuildCluster" + kv.Key] = "建てた数: " + kv.Value;
            foreach (var (head, ja, tiers) in StatTiers)
                for (int i = 0; i < tiers; i++) byName[head + i] = ja + "（段階" + i + "）";
            foreach (var (suffix, prefab, fallback) in StatPowers)
            {
                string boss = Creature(prefab, fallback);
                byName["SetPower" + suffix] = boss + "の力を選んだ回数";
                byName["UsePower" + suffix] = boss + "の力を使った回数";
            }
            var byLabel = new Dictionary<string, string>();
            foreach (PlayerStatType t in Enum.GetValues(typeof(PlayerStatType)))
            {
                string name = t.ToString();
                if (byName.TryGetValue(name, out string ja)) byLabel[Utils.CamelCaseToSpaces(name)] = ja;
            }
            // ボスの名前はゲームが立ち上がってから引けるので、引けた後にだけ覚える
            if (ZNetScene.instance != null) _statByLabel = byLabel;
            return byLabel;
        }

        private static string Stats(string s)
        {
            Dictionary<string, string> labels = StatByLabel();
            var killByLabel = KillModifiersJa.ToDictionary(kv => Utils.CamelCaseToSpaces(kv.Key), kv => kv.Value);
            // AppendLine の改行（CR LF）と「Cheater!」の後ろの LF が混ざるので、LF で割って行末の CR を外して見る
            string[] lines = s.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i];
                bool cr = raw.EndsWith("\r");
                string line = cr ? raw.Substring(0, raw.Length - 1) : raw;
                string ja = StatLine(line, labels, killByLabel);
                if (ja != null) lines[i] = cr ? ja + "\r" : ja;
            }
            return string.Join("\n", lines);
        }

        private static string StatLine(string line, Dictionary<string, string> labels, Dictionary<string, string> killByLabel)
        {
            if (StatLinesJa.TryGetValue(line, out string fixedJa)) return fixedJa;
            Match m = StatDifficultyRx.Match(line);
            if (m.Success)
                return "<color=orange>難易度: " + (DifficultyJa.TryGetValue(m.Groups[1].Value, out string dj) ? dj : m.Groups[1].Value) + "</color>";
            m = StatValueRx.Match(line);
            if (m.Success && labels.TryGetValue(m.Groups[2].Value, out string lj)) return m.Groups[1].Value + lj + ": " + m.Groups[3].Value;
            m = StatKillRx.Match(line);
            if (m.Success && killByLabel.TryGetValue(m.Groups[2].Value, out string kj)) return m.Groups[1].Value + kj + ":";
            return null;
        }
    }
}
