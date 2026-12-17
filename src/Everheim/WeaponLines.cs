using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx.Configuration;
using UnityEngine;

namespace Everheim
{
    internal static class WeaponLinesConfig
    {
        private const string Section = "85_WeaponLines";

        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "霧の地④ W1〜W3・W6・W7: 武器のダメージ・ブロック・最大品質・レシピ・作業台・作成タブから消す・レシピの有効/無効を、"
                + "期待値の表（tools/checks/weapon_lines_expected.tsv を dll に埋め込んだもの）どおりに当てる。");
        }

        public static bool On => Enabled != null && Enabled.Value;
    }

    /// <summary>
    /// 🔴 期待値の表 tools/checks/weapon_lines_expected.tsv を**そのまま下の Table に埋め込んで**、prefab → 値を回して当てる。
    ///   表を直したら Table を丸ごと貼り替える（1本ずつ直書きしない）。配布先に tools/ は無いので実行時にファイルは読まない。
    ///
    /// 列の意味（表と同じ）: 空欄＝触らない・0＝0にする。
    ///   requirements          = 素材の完全な並び（M:a:p。a/p が空ならその数は今のまま。Upgrader* は今のまま残す）
    ///   requirements_contains = この素材を含める（ほかは今のまま）。「M:a:p:max」の max は、その素材を最大品質の物だけで数える（MaxQualityLock.ForceMax）
    ///   attackSpeed は GearTweaks.AttackSpeed が持つ（GearDump がその辞書を読む）。ここでは当てない。
    ///   境界銀2本（BWA_Claymore・SilverFistsHTD）は「通常」の値だけを SharedData に入れる（特化は ModeSwitch が個体ごと）。
    ///   前段の最大品質の縛りは MaxQualityLock が担う。
    /// 同じ品のレシピが複数あれば全部に当てる（判定は「最初の有効な1件」を見るので、有効が2件以上なら警告を出す）。
    /// </summary>
    internal static class WeaponLines
    {
        private const string Log = "[Everheim/武器の導線]";

        private static readonly string[] Dmg = { "blunt", "slash", "pierce", "fire", "frost", "lightning", "poison", "spirit" };
        private static readonly string[] DmgJa = { "打", "斬", "突", "炎", "氷", "雷", "毒", "霊" };

        internal sealed class Row
        {
            public string Prefab;
            public string NameJa;
            public int Line;   // この .cs での行番号（報告用）
            public Dictionary<string, string> V = new Dictionary<string, string>();

            public string Get(string col) => V.TryGetValue(col, out string s) ? s.Trim() : "";
        }

        private static List<Row> _rows;
        private static readonly HashSet<string> WarnedMissing = new HashSet<string>();
        private static readonly HashSet<string> WarnedDup = new HashSet<string>();

        internal static List<Row> Rows
        {
            get
            {
                if (_rows == null) _rows = Parse();
                return _rows;
            }
        }

        /// <summary>レシピを触る品（GearTweaks.WatchedRecipes に足す）。</summary>
        internal static IEnumerable<string> RecipePrefabs =>
            Rows.Where(r => r.Get("requirements") != "" || r.Get("requirements_contains") != ""
                            || r.Get("craftingStation") != "" || r.Get("minStationLevel") != ""
                            || r.Get("enabled") != "" || r.Get("no_craft_only_upgrade") != "")
                .Select(r => r.Prefab);

        private static List<Row> Parse()
        {
            var list = new List<Row>();
            string[] lines = Table.Replace("\r\n", "\n").Split('\n');
            string[] head = null;
            for (int i = 0; i < lines.Length; i++)
            {
                string ln = lines[i];
                if (ln.Trim() == "") continue;
                string[] c = ln.Split('\t');
                if (head == null)
                {
                    head = c;
                    continue;
                }
                var row = new Row { Line = TableFirstLine + i };
                for (int k = 0; k < head.Length && k < c.Length; k++) row.V[head[k]] = c[k];
                row.Prefab = row.Get("prefab");
                row.NameJa = row.Get("name_ja");
                if (row.Prefab != "") list.Add(row);
            }
            return list;
        }

        private static bool TryF(string s, out float f) =>
            float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out f);

        private static string N(float f) => f.ToString("0.##", CultureInfo.InvariantCulture);

        // ---- 品（SharedData）--------------------------------------------------------------

        public static void ApplyItems(List<string> done, List<string> missing)
        {
            if (!WeaponLinesConfig.On || ObjectDB.instance == null) return;
            int changedN = 0;
            foreach (Row row in Rows)
            {
                GameObject go = ObjectDB.instance.GetItemPrefab(row.Prefab);
                ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
                if (drop == null)
                {
                    missing.Add(row.Prefab);
                    if (WarnedMissing.Add(row.Prefab))
                        Plugin.Log.LogWarning($"{Log} 表の prefab が ObjectDB に無い: {row.Prefab}（{row.NameJa}）");
                    continue;
                }
                ItemDrop.ItemData.SharedData s = drop.m_itemData.m_shared;
                var ch = new List<string>();

                if (TryF(row.Get("maxQuality"), out float mq))
                {
                    int v = (int)mq;
                    if (s.m_maxQuality != v) { ch.Add($"最大品質 {s.m_maxQuality}→{v}"); s.m_maxQuality = v; }
                }
                for (int k = 0; k < Dmg.Length; k++)
                {
                    if (TryF(row.Get(Dmg[k]), out float d))
                    {
                        float before = GetDmg(s.m_damages, k);
                        if (!Mathf.Approximately(before, d))
                        {
                            ch.Add($"{DmgJa[k]} {N(before)}→{N(d)}");
                            SetDmg(ref s.m_damages, k, d);
                        }
                    }
                    if (TryF(row.Get(Dmg[k] + "PerLvl"), out float p))
                    {
                        float before = GetDmg(s.m_damagesPerLevel, k);
                        if (!Mathf.Approximately(before, p))
                        {
                            ch.Add($"{DmgJa[k]}/段 {N(before)}→{N(p)}");
                            SetDmg(ref s.m_damagesPerLevel, k, p);
                        }
                    }
                }
                SetF(row, "blockPower", "ブロック", ref s.m_blockPower, ch);
                SetF(row, "blockPowerPerLevel", "ブロック/段", ref s.m_blockPowerPerLevel, ch);
                SetF(row, "deflectionForce", "弾き", ref s.m_deflectionForce, ch);
                SetF(row, "deflectionForcePerLevel", "弾き/段", ref s.m_deflectionForcePerLevel, ch);
                SetF(row, "timedBlockBonus", "パリィ", ref s.m_timedBlockBonus, ch);

                if (ch.Count > 0)
                {
                    changedN++;
                    Plugin.Log.LogInfo($"{Log} 当てた {row.NameJa}: {string.Join(" ", ch.ToArray())}");
                }
            }
            if (changedN > 0) done.Add($"武器の導線 数値 {changedN}本");
        }

        private static void SetF(Row row, string col, string ja, ref float field, List<string> ch)
        {
            if (!TryF(row.Get(col), out float v)) return;
            if (Mathf.Approximately(field, v)) return;
            ch.Add($"{ja} {N(field)}→{N(v)}");
            field = v;
        }

        private static float GetDmg(HitData.DamageTypes d, int k)
        {
            switch (k)
            {
                case 0: return d.m_blunt;
                case 1: return d.m_slash;
                case 2: return d.m_pierce;
                case 3: return d.m_fire;
                case 4: return d.m_frost;
                case 5: return d.m_lightning;
                case 6: return d.m_poison;
                default: return d.m_spirit;
            }
        }

        private static void SetDmg(ref HitData.DamageTypes d, int k, float v)
        {
            switch (k)
            {
                case 0: d.m_blunt = v; break;
                case 1: d.m_slash = v; break;
                case 2: d.m_pierce = v; break;
                case 3: d.m_fire = v; break;
                case 4: d.m_frost = v; break;
                case 5: d.m_lightning = v; break;
                case 6: d.m_poison = v; break;
                default: d.m_spirit = v; break;
            }
        }

        // ---- レシピ ------------------------------------------------------------------------

        /// <summary>GearTweaks.ApplyRecipes の全レシピの回しの後で1回呼ぶ。当てたレシピを返す（見張りに登録するため）。</summary>
        public static List<Recipe> ApplyRecipes(List<Recipe> recipes, List<string> done, List<string> missing)
        {
            var touched = new List<Recipe>();
            if (!WeaponLinesConfig.On || recipes == null) return touched;

            var byItem = new Dictionary<string, List<Recipe>>();
            var stations = new Dictionary<string, CraftingStation>();
            foreach (Recipe r in recipes)
            {
                if (r == null) continue;
                if (r.m_craftingStation != null) stations[r.m_craftingStation.name] = r.m_craftingStation;
                if (r.m_repairStation != null) stations[r.m_repairStation.name] = r.m_repairStation;
                if (r.m_item == null) continue;
                string n = r.m_item.gameObject.name;
                if (!byItem.TryGetValue(n, out List<Recipe> l)) byItem[n] = l = new List<Recipe>();
                l.Add(r);
            }

            int changedN = 0;
            foreach (Row row in Rows)
            {
                if (!RecipePrefabs.Contains(row.Prefab)) continue;
                if (!byItem.TryGetValue(row.Prefab, out List<Recipe> rs))
                {
                    missing.Add("recipe:" + row.Prefab);
                    if (WarnedMissing.Add("recipe:" + row.Prefab))
                        Plugin.Log.LogWarning($"{Log} 表の prefab のレシピが ObjectDB に無い: {row.Prefab}（{row.NameJa}）");
                    continue;
                }
                var ch = new List<string>();
                foreach (Recipe r in rs)
                {
                    ApplyRecipe(row, r, stations, ch, missing);
                    touched.Add(r);
                }
                if (ch.Count > 0)
                {
                    changedN++;
                    Plugin.Log.LogInfo($"{Log} 当てた {row.NameJa}: {string.Join(" ", ch.Distinct().ToArray())}"
                        + (rs.Count > 1 ? $"（同じ品のレシピ {rs.Count} 件すべてに）" : ""));
                }
                int enabledN = rs.Count(x => x.m_enabled);
                if (enabledN > 1 && WarnedDup.Add(row.Prefab))
                    Plugin.Log.LogWarning($"{Log} {row.NameJa}（{row.Prefab}）の有効なレシピが {enabledN} 件ある（どれも同じ値を当ててある）");
            }
            if (changedN > 0) done.Add($"武器の導線 レシピ {changedN}本");
            return touched;
        }

        private static void ApplyRecipe(Row row, Recipe r, Dictionary<string, CraftingStation> stations,
            List<string> ch, List<string> missing)
        {
            string st = row.Get("craftingStation");
            if (st != "")
            {
                string before = r.m_craftingStation != null ? r.m_craftingStation.name : "";
                if (before != st)
                {
                    CraftingStation cs = null;
                    if (!stations.TryGetValue(st, out cs) && ZNetScene.instance != null)
                    {
                        GameObject g = ZNetScene.instance.GetPrefab(st);
                        cs = g != null ? g.GetComponent<CraftingStation>() : null;
                    }
                    if (cs == null)
                    {
                        missing.Add("station:" + st);
                    }
                    else
                    {
                        ch.Add($"作業台 {(before == "" ? "なし" : before)}→{st}");
                        r.m_craftingStation = cs;
                    }
                }
            }
            if (TryF(row.Get("minStationLevel"), out float msl) && r.m_minStationLevel != (int)msl)
            {
                ch.Add($"作業台Lv {r.m_minStationLevel}→{(int)msl}");
                r.m_minStationLevel = (int)msl;
            }
            if (TryF(row.Get("enabled"), out float en) && r.m_enabled != (en != 0f))
            {
                ch.Add($"レシピ有効 {(r.m_enabled ? 1 : 0)}→{(en != 0f ? 1 : 0)}");
                r.m_enabled = en != 0f;
            }
            if (TryF(row.Get("no_craft_only_upgrade"), out float nc) && r.m_noCraftOnlyUpgrade != (nc != 0f))
            {
                ch.Add($"作成タブから消す {(r.m_noCraftOnlyUpgrade ? 1 : 0)}→{(nc != 0f ? 1 : 0)}");
                r.m_noCraftOnlyUpgrade = nc != 0f;
            }

            string full = row.Get("requirements");
            string cont = row.Get("requirements_contains");
            if (full != "" || cont != "")
            {
                string before = ReqString(r);
                ApplyReqs(r, full != "" ? full : cont, full != "", missing);
                string after = ReqString(r);
                if (before != after) ch.Add($"素材 {before}→{after}");
            }
        }

        private static void ApplyReqs(Recipe r, string spec, bool exact, List<string> missing)
        {
            var cur = new List<Piece.Requirement>(r.m_resources ?? new Piece.Requirement[0]);
            var result = new List<Piece.Requirement>();
            var named = new HashSet<string>();
            foreach (string part in spec.Split(';'))
            {
                string p = part.Trim();
                if (p == "") continue;
                string[] a = (p + "::").Split(':');
                string m = a[0];
                bool hasA = int.TryParse(a[1].Trim(), out int amt);
                bool hasP = int.TryParse(a[2].Trim(), out int per);
                bool forceMax = a.Length > 3 && a[3].Trim() == "max";   // 「M:a:p:max」＝前の段の品は最大品質だけ（MaxQualityLock.ForceMax・2026-11-27）
                named.Add(m);
                Piece.Requirement q = cur.FirstOrDefault(x => x?.m_resItem != null && x.m_resItem.gameObject.name == m);
                if (q == null)
                {
                    GameObject go = ObjectDB.instance.GetItemPrefab(m);
                    ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
                    if (drop == null)
                    {
                        missing.Add(m);
                        if (WarnedMissing.Add("mat:" + m))
                            Plugin.Log.LogWarning($"{Log} 素材の prefab が ObjectDB に無い: {m}（{r.m_item.gameObject.name} のレシピ）");
                        continue;
                    }
                    q = new Piece.Requirement { m_resItem = drop, m_amount = 0, m_amountPerLevel = 0, m_recover = true };
                }
                if (hasA) q.m_amount = amt;
                if (hasP) q.m_amountPerLevel = per;
                if (forceMax) MaxQualityLock.ForceMax.Add(q);
                result.Add(q);
            }
            // exact: 表に無い素材は外す（Upgrader* は残す）。contains: 表に無い素材はそのまま残す。
            foreach (Piece.Requirement q in cur)
            {
                string n = q?.m_resItem != null ? q.m_resItem.gameObject.name : null;
                if (n == null || named.Contains(n)) continue;
                if (!exact || n.StartsWith("Upgrader", StringComparison.Ordinal)) result.Add(q);
            }
            if (!exact)
            {
                // contains は今の並びを保つ（足した素材は末尾）
                var ordered = cur.Where(q => q != null && result.Contains(q)).ToList();
                ordered.AddRange(result.Where(q => !ordered.Contains(q)));
                result = ordered;
            }
            r.m_resources = result.ToArray();
        }

        private static string ReqString(Recipe r)
        {
            if (r.m_resources == null) return "";
            return string.Join(";", r.m_resources.Where(q => q?.m_resItem != null)
                .Select(q => $"{q.m_resItem.gameObject.name}:{q.m_amount}:{q.m_amountPerLevel}").ToArray());
        }

        // ---- 表（tools/checks/weapon_lines_expected.tsv を丸ごと。見出し＋117行）--------------
        //   🔴 TableFirstLine は下の Table の「見出し行」の行番号。行を足し引きしたら合わせる。
        private const int TableFirstLine = 368;
        private const string Table =
@"prefab	name_ja	tier	role	source	maxQuality	blunt	slash	pierce	fire	frost	lightning	poison	spirit	bluntPerLvl	slashPerLvl	piercePerLvl	firePerLvl	frostPerLvl	lightningPerLvl	poisonPerLvl	spiritPerLvl	dmgMaxTotal	blockPower	blockPowerPerLevel	deflectionForce	deflectionForcePerLevel	timedBlockBonus	attackSpeed	requirements	requirements_contains	craftingStation	minStationLevel	enabled	no_craft_only_upgrade	note
ClaymoreDvergr_TW	ドヴェルグのクレイモア	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:45;docs/research/mistlands_weapon_numbers/plan.json;DECISIONS.md:9797;DECISIONS.md:13512	4	0	212	0	0	0	20	0	0	0	6	0	0	0	0	0	0	250						1.2	ClaymoreBlackmetal_TW:1:0;Carapace:60:20;Eitr:45:10;DarkCrystal_TW:24:8;TrophySeekerBrute:1:0		blackforge	1	1	0	中段
rh_brutality	フルゴール	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:46;docs/research/mistlands_weapon_numbers/plan.json;DECISIONS.md:13894;docs/帯/06_霧の地/作り方.md:266	4	0	180	0	0	0	80	0	0	0	6	0	0	0	6	0	0	296						1.1	ClaymoreDvergr_TW:1:0;Silver:90:30;Iron:60:20;BlackMetal:30:10		blackforge	1	1	0	頂点（数字は作者指定）。攻撃速度 +10%（作者指定・W5）
rh_oathkeeper	誓約の剣	霧の地	gacha	docs/research/mistlands_weapon_numbers/plan.py:47;docs/research/mistlands_weapon_numbers/plan.json	4	0	270	0	0	0	0	0	0	0	10	0	0	0	0	0	0	300							Iron:0:30;BlackMetal:0:15;Eitr:0:10		blackforge	1	1	1	ガチャ石（最上位）
BastardDvergr_TW	ドヴェルグのバスタードソード	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:49;docs/research/mistlands_weapon_numbers/plan.json;DECISIONS.md:9882	4	0	190	0	0	0	17	0	0	0	6	0	0	0	0	0	0	225						1.3	BastardBlackmetal_TW:1:0;Carapace:75:20;Eitr:45:10;VenomousFang_TW:30:10;TrophyGjall:1:0		blackforge	1	1	0	頂点（頂点280の0.8倍。攻撃速度×1.30 込みで293）
BWA_ElvenSword	エルフの剣	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:51;docs/research/mistlands_weapon_numbers/plan.json;DECISIONS.md:素材の総量と性能の釣り合い(2026-11-30)	4	0	130	0	0	0	92	0	0	0	6	0	0	0	0	0	0	240							SwordBlackmetal:1:0;Thunderstone:30:0;Eitr:110:36;Iron:92:30;Mandible:46:15		blackforge	1	1	0	頂点。2026-11-30 素材の総量と性能の釣り合い（V-NEW・未決裁）
BattleaxeDvergr_TW	ドヴェルグの双刃斧	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:53;docs/research/mistlands_weapon_numbers/plan.json	4	0	227	0	0	0	20	0	0	0	6	0	0	0	0	0	0	265							BattleaxeBlackmetal_TW:1:0;Softtissue:75:24;Eitr:45:16;DarkCrystal_TW:24:8;TrophyGjall:1:0		blackforge	1	1	0	①の頂点
BWA_ElvenAxe	エルフの大斧	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:54;docs/research/mistlands_weapon_numbers/plan.json	4	0	164	0	0	0	98	0	0	0	6	0	0	0	0	0	0	280							BWA_GiantAxe:1:0;Thunderstone:30:0;Eitr:156:52;Iron:132:44;Mandible:66:22		blackforge	1	1	0	②の頂点（戦斧で一番強い）
BattleaxeCrystalAmethyst_TW	アメジストクリスタルの戦斧	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:55;docs/research/mistlands_weapon_numbers/plan.json	4	0	157	0	0	0	0	0	90	0	6	0	0	0	0	0	0	265							BattleaxeCrystalEmerald_TW:1:0;YggdrasilWood:75:24;Eitr:45:10;DarkCrystal_TW:24:8;Amethyst_TW:9:0		forge	4	1	0	③の頂点（ドヴェルグと同じくらい・霊が乗る）
rh_KnightsEdge	斬首刑	霧の地	entry	docs/research/mistlands_weapon_numbers/plan.py:56;docs/research/mistlands_weapon_numbers/plan.json	4	0	210	0	0	0	0	0	0	0	10	0	0	0	0	0	0	240							BlackMetal:30:15;Iron:20:10;Ruby:1:0;YggdrasilWood:10:5		blackforge	1	1	0	入口
rh_doomblade	破滅の刃	霧の地	entry	docs/research/mistlands_weapon_numbers/plan.py:57;docs/research/mistlands_weapon_numbers/plan.json	4	0	205	0	0	0	0	0	0	0	10	0	0	0	0	0	0	235							RoundLog:15:10;Iron:15:5;BlackMetal:30:15;YggdrasilWood:10:5		blackforge	1	1	0	入口
rh_edge_of_agony	エッジ・オブ・アゴニー	霧の地	gacha	docs/research/mistlands_weapon_numbers/plan.py:58;docs/research/mistlands_weapon_numbers/plan.json	4	0	265	0	0	0	0	0	0	0	10	0	0	0	0	0	0	295							RoundLog:0:20;BlackMetal:0:15;Iron:0:15;Eitr:0:10		blackforge	1	1	1	ガチャ石
rh_earthquake	アースクエイク	霧の地	gacha	docs/research/mistlands_weapon_numbers/plan.py:59;docs/research/mistlands_weapon_numbers/plan.json	4	270	0	0	0	0	0	0	0	10	0	0	0	0	0	0	0	300							YggdrasilWood:0:40;BlackMetal:0:20;Eitr:0:5		blackforge	1	1	1	ガチャ石
rh_grim	グリム	霧の地	entry	docs/research/mistlands_weapon_numbers/plan.py:61;docs/research/mistlands_weapon_numbers/plan.json	4	0	210	0	0	0	0	0	0	0	10	0	0	0	0	0	0	240							Iron:25:15;Eitr:3:1;BlackMetal:30:10;YggdrasilWood:10:5		blackforge	1	1	0	入口（導線の1段目）
rh_betrayer	ファルクス	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:62;docs/research/mistlands_weapon_numbers/plan.json	4	0	250	0	0	0	0	0	0	0	10	0	0	0	0	0	0	280							rh_grim:1:0;BlackMetal:75:20;Iron:60:20;BoneFragments:30:10;Carapace:30:10		blackforge	1	1	0	頂点
rh_hellfire	ヘルファイア	霧の地	gacha	docs/research/mistlands_weapon_numbers/plan.py:63;docs/research/mistlands_weapon_numbers/plan.json	4	0	270	0	0	0	0	0	0	0	10	0	0	0	0	0	0	300							BlackMetal:0:30;Iron:0:20;Eitr:0:10		blackforge	1	1	1	ガチャ石
BattlehammerDvergr_TW	ドヴェルグの戦槌	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:65;docs/research/mistlands_weapon_numbers/plan.json;DECISIONS.md:13961	4	169	0	0	0	0	72	0	0	7	0	0	0	0	6	0	0	280						1.1	BattlehammerBlackmetal_TW:1:0;Carapace:75:24;Eitr:45:10;DarkCrystal_TW:24:8;TrophySeekerBrute:1:0		blackforge	1	1	0	頂点（雷＋振り×1.10＝振りの速さ込みで308）
BWA_ElvenHammer	エルフの槌	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:66;docs/research/mistlands_weapon_numbers/plan.json	4	167	0	0	0	0	80	0	0	6	0	0	0	0	0	0	0	265							SledgeBlackmetal_TW:1:0;Thunderstone:30:0;Eitr:156:52;Iron:132:44;Mandible:66:22		blackforge	1	1	0	2本目の頂点
rh_ironwarmace	鉄の戦棍	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:67;docs/research/mistlands_weapon_numbers/plan.json	4	115	0	0	0	0	0	0	0	10	0	0	0	0	0	0	0	145							RoundLog:60:40;Stone:60:20;Iron:30:10		blackforge	1	1	0	入口（弱める・素材は今の3倍）
rh_warhammer	マリウスヴェリ	霧の地	gacha	docs/research/mistlands_weapon_numbers/plan.py:68;docs/research/mistlands_weapon_numbers/plan.json	4	270	0	0	0	0	0	0	0	10	0	0	0	0	0	0	0	300							YggdrasilWood:0:30;BlackMetal:0:10;Iron:0:10		blackforge	1	1	1	ガチャ石（単純な火力で槌の最上位）
LanceDvergr_TW	ドヴェルグのランス	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:70;docs/research/mistlands_weapon_numbers/plan.json	4	0	0	213	0	0	19	0	0	0	0	6	0	0	0	0	0	250							LanceBlackmetal_TW:1:0;YggdrasilWood:120:40;Eitr:45:10;DarkCrystal_TW:24:8;TrophyGjall:1:0		blackforge	1	1	0	中段
rh_obsidianspike	黒曜石の穂先	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:71;docs/research/mistlands_weapon_numbers/plan.json	4	0	0	250	0	0	0	0	0	0	0	10	0	0	0	0	0	280							LanceDvergr_TW:1:0;YggdrasilWood:120:40;BlackMetal:60:20;Obsidian:30:10		blackforge	1	1	0	頂点
rh_mithrilimpaler	ミスリルの貫き槍	霧の地	gacha	docs/research/mistlands_weapon_numbers/plan.py:72;docs/research/mistlands_weapon_numbers/plan.json	4	0	0	265	0	0	0	0	0	0	0	10	0	0	0	0	0	295							Iron:0:20;BlackMetal:0:20;Bronze:0:5;Eitr:0:10		blackforge	1	1	1	ガチャ石（最上位）
rh_willbreaker	ウィルブレイカー	霧の地	gacha	docs/research/mistlands_weapon_numbers/plan.py:73;docs/research/mistlands_weapon_numbers/plan.json	4	0	0	270	0	0	0	0	0	0	0	10	0	0	0	0	0	300							RoundLog:0:20;BlackMetal:0:15;Iron:0:10;Eitr:0:10		blackforge	1	1	1	ガチャ石（最上位）
BWA_ElvenSpear	エルフの槍	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:75;docs/research/mistlands_weapon_numbers/plan.json;DECISIONS.md:素材の総量と性能の釣り合い(2026-11-30)	4	0	0	146	0	0	76	0	0	0	0	6	0	0	0	0	0	240							rh_diamondspear:1:0;Thunderstone:30:0;Eitr:110:36;Iron:92:30;Mandible:46:15		blackforge	1	1	0	頂点。2026-11-30 素材の総量と性能の釣り合い（V-NEW・未決裁）
rh_nightmaresgrasp	悪夢の爪	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:76;docs/research/mistlands_weapon_numbers/plan.json	4	0	0	201	0	0	0	0	0	0	0	8	0	0	0	0	0	225							BWA_BlackMetalSpear:1:0;YggdrasilWood:75:30;BlackMetal:15:6;WolfClaw:12:2		blackforge	1	1	0	2本目の頂点
WarpikeDvergr_TW	ドヴェルグの戦槍	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:78;docs/research/mistlands_weapon_numbers/plan.json	4	0	0	194	0	0	28	0	0	0	0	6	0	0	0	0	0	240							WarpikeBlackmetal_TW:1:0;YggdrasilWood:90:30;Eitr:36:8;VenomousFang_TW:30:10;TrophyTick:1:0		blackforge	1	1	0	頂点（系列が1本だけ）
MaceDvergr_TW	ドヴェルグの小槌	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:80;docs/research/mistlands_weapon_numbers/plan.json	4	199	0	0	0	0	23	0	0	6	0	0	0	0	0	0	0	240							MaceNeedle:1:0;YggdrasilWood:75:24;Carapace:45:16;Eitr:36:8;TrophyDvergr:2:0		blackforge	1	1	0	頂点
AxeDvergr_TW	ドヴェルグの斧	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:82;docs/research/mistlands_weapon_numbers/plan.json	4	0	202	0	0	0	23	0	0	0	5	0	0	0	0	0	0	240							AxeBlackMetal:1:0;YggdrasilWood:60:20;Eitr:36:8;VenomousFang_TW:30:10;TrophyTick:1:0		blackforge	1	1	0	頂点
BWA_SeekerBow	シーカーの弓	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:84;docs/research/mistlands_weapon_numbers/plan.json	4	0	0	146	122	0	0	0	0	0	0	4	0	0	0	0	0	280							GreatbowModer_TW:1:0;TrophySeeker:2:0;BlackMetal:84:28;Mandible:66:22;Eitr:66:22		blackforge	1	1	0	頂点（前段は蒼天穿ち）
GreatbowDvergr_TW	ドヴェルグの強弓	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:85;docs/research/mistlands_weapon_numbers/plan.json	4	0	0	215	0	0	26	0	0	0	0	4	0	0	4	0	0	265							GreatbowBlackmetal_TW:1:0;YggdrasilWood:120:40;Eitr:45:10;VenomousFang_TW:30:10;TrophyGjall:1:0		blackforge	1	1	0	2本目の頂点
CrossbowArbalest	石弓	霧の地	keepline	docs/research/mistlands_weapon_numbers/plan.py:87;docs/research/mistlands_weapon_numbers/plan.json	4	0	0	200	0	0	0	0	0	0	0	3	0	0	0	0	0	209							CrossbowBlackmetal_TW:1:0;Wood:30:10;Iron:24:8;Root:12:2;BlackMetal:20:10;YggdrasilWood:20:10		blackforge	1	1	0	頂点（数字は今のまま・前段だけ足す）
FistQueen_TW	女王の飢え	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:89;docs/research/mistlands_weapon_numbers/plan.json;DECISIONS.md:素材の総量と性能の釣り合い(2026-11-30)	4	0	197	0	0	0	0	22	0	0	6	0	0	0	0	1	0	240							SilverFistsHTD:1:0;Carapace:130:42;DarkCrystal_TW:54:18;VenomousFang_TW:44:14;TrophySeekerQueen:1:0		blackforge	1	1	0	頂点（前段は境界銀のフィスト）。2026-11-30 素材の総量と性能の釣り合い（V-NEW・未決裁）
FistDvergr_TW	ドヴェルグの拳	霧の地	line	docs/research/mistlands_weapon_numbers/plan.py:90;docs/research/mistlands_weapon_numbers/plan.json	4	189	0	0	0	0	18	0	0	4	0	0	0	0	2	0	0	225							FistBlackmetal_TW:1:0;Softtissue:75:24;Eitr:36:8;VenomousFang_TW:30:10;TrophySeeker:1:0		blackforge	1	1	0	2本目の頂点
BattleaxeCrystalEmerald_TW	エメラルドクリスタルの戦斧	平地	line	DECISIONS.md:13992;DECISIONS.md:13974;DECISIONS.md:11647;DECISIONS.md:11763	4	0	110	0	0	0	0	0	30	0	20	0	0	0	0	0	20	260							BattleaxeCrystal:1:0;FineWood:90:30;BlackMetal:90:30;LoxBone_TW:24:8;Emerald_TW:9:0		forge	4	1	0	素材は今（FineWood30:15・BlackMetal30:15・LoxBone_TW8:4・Emerald_TW3:0）の作成3倍・強化2倍＋前段1本
BattleaxeBlackmetal_TW	黒金属の双刃斧	平地	line	DECISIONS.md:13993;DECISIONS.md:11718;DECISIONS.md:11647;DECISIONS.md:11763;DECISIONS.md:14002	4	0	182	0	0	0	0	0	0	0	6	0	0	0	0	0	0	200							BattleaxeBlackmetal:1:0;FineWood:90:24;BlackMetal:90:30;LinenThread:42:14;TrophyLox:1:0		forge	4	1	0	ダメージは plan.py の propose(目標200) と同じ計算（今 斬110+6/段 → 斬182+6/段）。トロフィーは3倍の対象外
BlackMetalBattleaxeHTD	黒金属の重斧	平地	entry	DECISIONS.md:11764;DECISIONS.md:11719;DECISIONS.md:素材の総量と性能の釣り合い(2026-11-30)																									BlackMetal:40:20;LinenThread:20:4		forge	4	1	0	導線の始点。素材は今のまま・作業台だけ鍛冶場Lv4（司令塔の契約C）。2026-11-30 素材の総量と性能の釣り合い（V-NEW・未決裁）
BWA_GiantAxe	巨人断ち	平地	line	DECISIONS.md:11719;DECISIONS.md:11763;DECISIONS.md:11647;DECISIONS.md:14020	4	0	196	0	0	0	0	0	0	0	6	0	0	0	0	0	0	214							BlackMetalBattleaxeHTD:1:0;BlackMetal:180:60;FineWood:60:0;LinenThread:15:10;Iron:60:20		forge	1	1	0	最大214・斬のみ。内訳は黒金属の双刃斧と同じ計算（今 斬120+6/段 → 斬196+6/段・Claude の既定）。作業台は今のまま
DragonSlayerSwordHTD	ドラゴンころし	平地	gacha	DECISIONS.md:11766;DECISIONS.md:11646;DECISIONS.md:9990;DECISIONS.md:14013																									TrophyDragonQueen:0:1;TrophyDraugrElite:0:1;Iron:0:20		forge	4	1	1	強化の作業台は鍛冶場 Lv4（作者 09-25）。LinenThread は決定の強化素材に無いので外す読み
BWA_Claymore	境界銀のクレイモア	山	line	DECISIONS.md:13998;DECISIONS.md:13995;docs/design/spec_signature_weapons.md:189-195;docs/design/spec_signature_weapons.md:207-211;docs/design/spec_buster_swords.md:105;DECISIONS.md:9797	4	0	102	0	0	0	0	0	102	0	6	0	0	0	0	0	6	240	82	6			2	1.2		rh_sapphire_claymore:1:0;TrophyDragonQueen:1:			1	0	通常モードの値（斬特化・霊特化は T7 が個体ごとに当てるので入れない）。素材は「追加する素材」なので他は判定しない
rh_sapphire_claymore	サファイアのクレイモア	山	line	docs/design/spec_buster_swords.md:104;DECISIONS.md:9797;DECISIONS.md:13994																								1.2	ClaymoreSilver_TW:1:0;Silver:25:10;Iron:15:5;FreezeGland:3:0;Bronze:5:1		forge	3	1	0	今の素材＋銀のクレイモア×1。作業台は鍛冶場 Lv3（黒の炉＝霧の地が要っていた・装備DB F18・ダイヤモンドの槍と同じ＝2026-12-06 推奨で進めた）
BWA_ObsidianGreatsword	黒曜のバスターソード	山	line	docs/design/spec_buster_swords.md:119-127;DECISIONS.md:9797	4	70	70	0	0	0	0	0	0	6	6	0	0	0	0	0	0	176	44	0	60		1.5	0.9	Obsidian:100:50;Iron:32:16;Silver:10:5		forge		1	0	
ObsidianGreatSwordHTD	フロスト・バスター	山	line	docs/design/spec_buster_swords.md:141-148;DECISIONS.md:10365;DECISIONS.md:9797	4	0	92	0	0	72	0	0	0	0	6	0	0	6	0	0	0	200	56	0	50		1.5	0.9	BWA_ObsidianGreatsword:1:0;Obsidian:20:10;FreezeGland:40:20;Crystal:20:10;DragonTear:1:				1	0	素材は仕様の4つ＋黒曜石20（強化+10）。黒曜石は mod の元の数のまま戻す（作者 2026-10-02）。ドラゴンの涙の強化数は未記載で空欄
BWA_DraconicGreatSword	ドラゴニック・バスターソード	山	gacha	docs/design/spec_buster_swords.md:167-172;DECISIONS.md:9920;DECISIONS.md:10005;DECISIONS.md:9797	4	70	70	30	0	0	0	0	30	6	6	6	0	0	0	0	6	272	50	0	50		1.5	0.9					1	1	強化の素材・作業台は未記載で空欄。今の氷40 は4分散の仕様で0
BWA_DraconicScythe	ドラゴニック・サイス	山	gacha	docs/design/spec_mountain_weapon_lines.md:117;docs/design/spec_mountain_weapon_lines.md:121-123;DECISIONS.md:9921;DECISIONS.md:10005	4	60	60	24	0	0	0	0	24	6	6	6	0	0	0	0	6	240	50	0	50		1.5	1					1	1	
BWA_DraconicSword	ドラゴニック・ソード	山	gacha	docs/design/spec_mountain_weapon_lines.md:118;docs/design/spec_mountain_weapon_lines.md:121-123;DECISIONS.md:9922;DECISIONS.md:10005	4	48	48	18	0	0	0	0	18	6	6	6	0	0	0	0	6	204	50	0	50		1.5	1					1	1	
BWA_DraconicDagger	ドラゴニック・ダガー	山	gacha	docs/design/spec_mountain_weapon_lines.md:119;docs/design/spec_mountain_weapon_lines.md:121-123;DECISIONS.md:9923;DECISIONS.md:10005	4	26	26	6	0	0	0	0	6	6	6	6	0	0	0	0	6	136						1					1	1	ブロック等はナイフの相場のまま（数字の指定なし＝空欄）
rh_anguish	苦悶	山	gacha	docs/design/spec_mountain_weapon_lines.md:255-258;DECISIONS.md:10053;DECISIONS.md:10058;DECISIONS.md:13994;DECISIONS.md:14023	4	0	0	160	0	0	0	0	0	0	0	18	0	0	0	0	0	214								Obsidian::60;Crystal::8;TrophyObsidianGolem:0:1	forge	3	1	1	トロフィーは TrophyObsidianGolem を作成0・強化1/段（作成0＝レシピを覚える判定に掛からない。_TW は T8 の別名で数える）。強化の作業台は鍛冶場 Lv3（黒の炉は二段上・装備DB F18・2026-12-06 推奨で進めた）
rh_diamondspear	ダイヤモンドの槍	山	line	docs/design/spec_mountain_weapon_lines.md:232;DECISIONS.md:10052;DECISIONS.md:13994																									WarpikeObsidian_TW:1:0;TrophySGolem:1:;Silver:15:;Iron:15:;Crystal:15:		forge	3	1	0	作業台は前段の黒曜の戦槍と同じ（司令塔の契約C）。強化の数は仕様に無く空欄
WarpikeObsidian_TW	黒曜の戦槍	山	line	docs/design/spec_mountain_weapon_lines.md:231;DECISIONS.md:10051																									ElderBark:25:12;Obsidian:20:10;Silver:12:6				1	0	ストーンゴーレムのトロフィーを外す
BWA_DragonBoneGreatsword	竜骨の大剣	山	line	docs/design/spec_mountain_weapon_lines.md:230;DECISIONS.md:10050																									TrophyHatchling:1:;Silver:32:16;Iron:24:12;WolfFang:8:4				1	0	モデルのトロフィー → ドレイクのトロフィー ×1
BWA_DragonBlade	ドラゴンブレイド	山	line	docs/design/spec_signature_weapons.md:24-31	4	0	70	0	0	50	0	0	0										72	6	50		2								ダメージの増分は仕様に無い（今 斬+6）ので増分の列は空欄にする
GreatbowModer_TW	蒼天穿ち	山	line	docs/design/spec_signature_weapons.md:269-271;DECISIONS.md:9964;DECISIONS.md:10366;DECISIONS.md:平地の段飛ばし(2026-11-28)	4	0	0	120	0	60	0	0	0	0	0	10	0	10	0	0	0	240								BowDraugrFang:1:0		2			2026-11-28: ドラウグルの牙を1本食う・矢師の台 Lv1→2（段飛ばしを止める）。名前は蒼天穿ち（2026-11-30 辞書を直した）
AxeSilver_TW	銀の斧	山	line	docs/design/spec_mountain_weapon_lines.md:135;DECISIONS.md:9940	4	0	80	0	0	0	0	0	0	0	5	0	0	0	0	0	0	95													霊30 を外す（フェンリルの斧と性能を入れ替え）
BWA_SilverAxe	フェンリルの斧	山	line	docs/design/spec_mountain_weapon_lines.md:136-139;DECISIONS.md:9941-9943	4	0	80	0	0	0	0	0	30	0	5	0	0	0	0	0	0	125							AxeSilver_TW:1:0;Silver:60:30;WolfClaw:10:5;FineWood:15:0;Iron:10:5				1	0	今の銀の斧の数字（斬80 霊30・斬+5/段）を受け継ぐ。素材は今のまま＋銀の斧×1
FistSilver_TW	銀の鉤爪	山	line	docs/design/spec_mountain_weapon_lines.md:152																									FistFenrirClaw:1:0;WolfHairBundle:10:6;WolfClaw:10:6;Silver:25:12;TrophyUlv:1:0				1	0	今の素材＋肉裂き×1
SilverFistsHTD	境界銀のフィスト	山	line	DECISIONS.md:13999;docs/design/spec_signature_weapons.md:315-321;docs/design/spec_mountain_weapon_lines.md:153-156	4	0	72	0	0	0	0	0	72	0	6	0	0	0	0	0	6	180	15	1			6			FistSilver_TW:1:0;TrophyDragonQueen:1:;Silver:40:;Crystal:20:	forge	3	1	0	通常モードの値。ブロックは 15+1/段（最大18・作者 2026-10-02。斬特化 +6・霊特化 −6 は ModeSwitch）。素材は「追加する素材」なので他は判定しない
BattleaxeCrystal	クリスタルの戦斧	山	watch	docs/design/spec_mountain_weapon_lines.md:50-54;DECISIONS.md:13511;DECISIONS.md:8697;DECISIONS.md:9702	4	0	90	0	0	0	0	0	30	0	20	0	0	0	0	0	20	240								Silver:30:25;Crystal:10:100			1		GearTweaks で入っている（S1 表）。バニラ側を作れるようにする（実測で enabled=0。平地のエメラルドクリスタルの戦斧が食う＝③の入口。[V-117] の「Therzie の写しを消す」と同じ形。2026-11-27 装備DB の F01）
BattleaxeCrystal_TW	クリスタルの戦斧（Therzie の写し）	山	watch	DECISIONS.md:8697;DECISIONS.md:9702																													0		バニラの写し（アイコンも素材も同じ）なので作れなくする（[V-117]・デモリッシャーと同じ形＝m_enabled=false）
FistFenrirClaw	肉裂き	山	watch	docs/design/spec_mountain_weapon_lines.md:151																													1		バニラのまま作れるようにする（実測で enabled=0・入手元も無く、銀の鉤爪→境界銀のフィスト→女王の飢えの作る道が山の入口で切れていた。2026-11-27 装備DB の F01）
BastardFlint_TW	火打石のバスタードソード	見張り	watch	DECISIONS.md:9882																								1.3							攻撃速度だけの見張り
BastardBone_TW	骨のバスタードソード	見張り	watch	DECISIONS.md:9882																								1.3							攻撃速度だけの見張り
BastardChitin_TW	奈落のバスタードソード	見張り	watch	DECISIONS.md:9882																								1.3							攻撃速度だけの見張り
BastardSilver_TW	銀のバスタードソード	見張り	watch	DECISIONS.md:9882																								1.3							攻撃速度だけの見張り
BastardBlackmetal_TW	Blackmetal Bastard Sword	見張り	watch	DECISIONS.md:9882																								1.3							攻撃速度だけの見張り
BastardFlametal_TW	Flametal Bastard Sword	見張り	watch	DECISIONS.md:9882																								1.3							攻撃速度だけの見張り
ClaymoreBone_TW	骨のクレイモア	見張り	watch	DECISIONS.md:9797;DECISIONS.md:13512																								1.2							攻撃速度だけの見張り
ClaymoreBronze_TW	青銅のクレイモア	見張り	watch	DECISIONS.md:9797;DECISIONS.md:13512																								1.2							攻撃速度だけの見張り
ClaymoreIron_TW	鉄のクレイモア	見張り	watch	DECISIONS.md:9797;DECISIONS.md:13512																								1.2							攻撃速度だけの見張り
ClaymoreChitin_TW	奈落のクレイモア	見張り	watch	DECISIONS.md:9797;DECISIONS.md:13512																								1.2							攻撃速度だけの見張り
ClaymoreSilver_TW	銀のクレイモア	見張り	watch	DECISIONS.md:9797;DECISIONS.md:13512																								1.2							攻撃速度だけの見張り
ClaymoreBlackmetal_TW	Blackmetal Claymore	見張り	watch	DECISIONS.md:9797;DECISIONS.md:13512																								1.2							攻撃速度だけの見張り
SledgeDemolisher_TW	デモリッシャー（Therzie の写し）	霧の地	watch	DECISIONS.md:13922;docs/帯/06_霧の地/作り方.md:267																													0		バニラの写しなので作れなくする（W6・GearTweaks の SledgeIron_TW と同じ形＝m_enabled=false）
SledgeDemolisher	デモリッシャー	霧の地	watch	DECISIONS.md:13922;docs/帯/06_霧の地/作り方.md:267																													1		バニラ側を作れるようにする（W6。実測で enabled=0 になっていた）
BattleaxeBronze_TW	青銅の双刃斧	黒い森	line	DECISIONS.md:11913;DECISIONS.md:22351																										BattleaxeFlint_TW:1:0					前段（草原の火打石の双刃斧）を1本足すだけ。ダメージと素材の量は未決（決裁.md B4-1〜2）
BronzeBattleaxeHTD	青銅の重斧	黒い森	entry	DECISIONS.md:11913;DECISIONS.md:22351																											forge	1			導線の始点。素材は今のまま・作業台が空だったので鍛冶場Lv1（平地の黒金属の重斧と同じ扱い）
BWA_BronzeBattleAxe	青銅のバトルアックス	黒い森	line	DECISIONS.md:11913;DECISIONS.md:22351																										BronzeBattleaxeHTD:1:0					前段（青銅の重斧）を1本足すだけ。ダメージと素材の量は未決（決裁.md B4-1〜2）
BWA_DarkSword	ダークソード	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27);DECISIONS.md:沼の素材武器と単体武器(2026-11-27)																										SwordIron:1:0:max;TrophyWraith:1:0;Upgrader2Weapon:1:0	forge	3			沼の最上位（137）。鉄の剣を1本食う・鍛冶場Lv3（元は Lv1・前段なしで鉄の剣より安く作れた）。鉄の戦い偶像を足した（バニラ・Therzie の鉄の武器と同じ）。鉄の剣は最大品質だけ・死霊のトロフィー（作者 11/27）（11/27）
IronHeavyGreatSwordHTD	鉄のヘヴィグレートソード	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27);DECISIONS.md:沼の素材武器と単体武器(2026-11-27)																										IronGreatSwordHTD:1:0:max;TrophyDraugrElite:1:0;Upgrader2Weapon:1:0	forge	3			ツヴァイヘンダーを1本食う・鍛冶場Lv3。鉄の戦い偶像を足した（バニラ・Therzie の鉄の武器と同じ）。ツヴァイヘンダーは最大品質だけ・ドラウグルエリートのトロフィー（11/27）
BWA_PoisonousSpikedMace	毒のトゲメイス	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27);DECISIONS.md:沼の素材武器と単体武器(2026-11-27)																										BWA_IronSpikedMace:1:0:max;TrophyBlob:1:0;Upgrader2Weapon:1:0	forge	3			鉄のトゲメイスを食うのは元から。鍛冶場 Lv1→3。鉄の戦い偶像を足した（バニラ・Therzie の鉄の武器と同じ）。鉄のトゲメイスは最大品質だけ・ブロブのトロフィー（11/27）
BMP_PoisonStaff	毒の杖	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27);DECISIONS.md:沼の素材武器と単体武器(2026-11-27)																										BMR_AncientStaff:1:0:max;TrophyLeech:1:0;Upgrader2Weapon:1:0	forge	3			古木の杖を1本食う・鍛冶場Lv3。鉄の戦い偶像を足した（バニラ・Therzie の鉄の武器と同じ）。古木の杖は最大品質だけ・蛭のトロフィー（11/27）
IronGreatSwordHTD	ツヴァイヘンダー	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27);DECISIONS.md:沼の素材武器と単体武器(2026-11-27)																										BronzeGreatSwordHTD:1:0:max;TrophyDraugr:1:0;Upgrader2Weapon:1:0	forge	2			黒い森の青銅のグレートソードを1本食う・鍛冶場Lv2（鉄の武器の入口と同じ）。鉄の戦い偶像を足した（バニラ・Therzie の鉄の武器と同じ）。青銅のグレートソードは最大品質だけ・ドラウグルのトロフィー（11/27）
BWA_Greatsword	大剣	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27);DECISIONS.md:沼の素材武器と単体武器(2026-11-27)																										Iron:150:50;Tin:45:16;Chitin:30:10;Upgrader2Weapon:1:0	forge	2			鍛冶場 Lv1→2（鉄の武器の入口と同じ）。鉄の戦い偶像を足した（バニラ・Therzie の鉄の武器と同じ）。単体で作れる: 素材 作成3倍・強化2倍（11/27）
BWA_BattleHammer	戦鎚	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27);DECISIONS.md:沼の素材武器と単体武器(2026-11-27);DECISIONS.md:素材の総量と性能の釣り合い(2026-11-30)																										Iron:56:18;Bronze:16:6;ElderBark:12:4;Upgrader2Weapon:1:0	forge	2			鍛冶場 Lv1→2。鉄の戦い偶像を足した（バニラ・Therzie の鉄の武器と同じ）。単体で作れる: 素材 作成3倍・強化2倍（11/27）。2026-11-30 素材の総量と性能の釣り合い（V-NEW・未決裁）
BWA_IronSpikedMace	鉄のトゲメイス	沼	entry	DECISIONS.md:沼の武器の段飛ばし(2026-11-27);DECISIONS.md:沼の素材武器と単体武器(2026-11-27)																										Iron:90:30;ElderBark:24:8;RoundLog:12:0;Upgrader2Weapon:1:0	forge	2			鍛冶場 Lv1→2。鉄の戦い偶像を足した（バニラ・Therzie の鉄の武器と同じ）。単体で作れる: 素材 作成3倍・強化2倍（11/27）
IronFistsHTD	鉄のフィスト	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27);DECISIONS.md:沼の素材武器と単体武器(2026-11-27)																										Iron:60:20;LeatherScraps:15:6;Upgrader2Weapon:1:0	forge	2			鉄5→20（鉄のナックルと同じ）・鍛冶場 Lv1→2。鉄の戦い偶像を足した（バニラ・Therzie の鉄の武器と同じ）。単体で作れる: 鉄 20→60・強化2倍（11/27）
BWA_Dagger	短剣	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27);DECISIONS.md:11470;DECISIONS.md:11387;DECISIONS.md:沼の素材武器と単体武器(2026-11-27)	4	0	27	27	0	0	0	0	0	0	2.5	2.5	0	0	0	0	0	69								Iron:54:18;LeatherScraps:36:12;ElderBark:18:0;Upgrader2Weapon:1:0	forge	2			沼の片手ナイフの入口 54→69（+5/段・[V-165追記] ⑪）。鍛冶場 Lv1→2。鉄の戦い偶像を足した（バニラ・Therzie の鉄の武器と同じ）。単体で作れる: 素材 作成3倍・強化2倍（11/27）
KnifeIron_TW	鉄のナイフ	沼	line	DECISIONS.md:11470;DECISIONS.md:11387	4	0	31	31	0	0	0	0	0	0	2.5	2.5	0	0	0	0	0	77								BWA_Dagger:1:0					片手ナイフの2本目 62→77（+5/段）。短剣を1本食う（片手は 短剣→鉄のナイフ→ナイフレンチ＝[V-165追記] 決裁#8。食わせる形は推奨で進めた）
KnifeWrench_TW	ナイフレンチ	沼	line	DECISIONS.md:11470;DECISIONS.md:11387	4	35	0	35	0	0	0	0	0	2.5	0	2.5	0	0	0	0	0	85								KnifeIron_TW:1:0					片手ナイフの頂点 70→85（+5/段）。鉄のナイフを1本食う。鍛冶場 Lv3 は今のまま
DualKnifeIron_TW	鉄の双牙	沼	line	DECISIONS.md:11470;DECISIONS.md:11387;DECISIONS.md:素材の総量と性能の釣り合い(2026-11-30)	4	0	28	28	0	0	0	0	0	0	2.2	2.2	0	0	0	0	0	69.2							KnifeIron_TW:2:0;Root:0:2;Iron:0:3						鉄のナイフの0.9倍 56→69（増えは 2.2/2.2 で 69.2。13÷3 が割り切れず、書き出しの丸めで判定が落ちたため）。鉄のナイフ2本から作る（決裁#8）。強化の素材（木の根4・鉄10/段）は今のまま、作る分は2本に置き換えた。2026-11-30 素材の総量と性能の釣り合い（V-NEW・未決裁）
BMR_AncientStaff	古木の杖	沼	entry	DECISIONS.md:沼の武器の段飛ばし(2026-11-27);DECISIONS.md:沼の素材武器と単体武器(2026-11-27)																										AncientSeed:36:0;Iron:108:36;Root:12:4;ElderBark:24:8;Upgrader2Weapon:1:0	forge	2			鍛冶場 Lv1→2。鉄の戦い偶像を足した（バニラ・Therzie の鉄の武器と同じ）。単体で作れる: 素材 作成3倍・強化2倍（11/27）
BlackMetalGreatSwordHTD	黒金属のグレートソード	平地	line	DECISIONS.md:平地の段飛ばし(2026-11-28)																										BastardBlackmetal_TW:1:0	forge	4			平地の両手剣（139）。黒金属のバスタードソードを1本食う・鍛冶場Lv4（元は Lv1・前段なし。沼の段飛ばしと同じ直し方＝作者「沼と同じ形で直す」）
BWA_Tulwar	巨人の鉈	平地	line	DECISIONS.md:平地の段飛ばし(2026-11-28)																										ClaymoreBlackmetal_TW:1:0	forge	4			平地の両手剣（138）。黒金属のクレイモアを1本食う・鍛冶場Lv4（元は Lv1・前段なし）
knighthelm	騎士の兜	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27)																										HelmetIron:1:0;Upgrader2Armor:1:0					騎士（沼の最上位・盾の分かれ道）。鉄の鎧の同じ部位を食う＋鉄の加護偶像（元は前段なし）
knightchest	騎士の鎧	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27)																										ArmorIronChest:1:0;Upgrader2Armor:1:0					騎士（沼の最上位・盾の分かれ道）。鉄の鎧の同じ部位を食う＋鉄の加護偶像（元は前段なし）
knightlegs	騎士の脚当て	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27)																										ArmorIronLegs:1:0;Upgrader2Armor:1:0					騎士（沼の最上位・盾の分かれ道）。鉄の鎧の同じ部位を食う＋鉄の加護偶像（元は前段なし）
swamphelm	憎悪の兜	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27)																										HelmetIron:1:0;Upgrader2Armor:1:0					ドラウグル（沼の最上位・毒術）。鉄の鎧の同じ部位を食う＋鉄の加護偶像（元は前段なし）
swampchest	ドラウグルの巻き布	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27)																										ArmorIronChest:1:0;Upgrader2Armor:1:0					ドラウグル（沼の最上位・毒術）。鉄の鎧の同じ部位を食う＋鉄の加護偶像（元は前段なし）
swamplegs	ドラウグルの髑髏帯	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27)																										ArmorIronLegs:1:0;Upgrader2Armor:1:0					ドラウグル（沼の最上位・毒術）。鉄の鎧の同じ部位を食う＋鉄の加護偶像（元は前段なし）
bonetitanhelm	ボーンタイタンの兜	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27)																										heavybronzehelm:1:0;Upgrader2Armor:1:0					ボーンタイタン（両手術）。黒い森の戦猪の同じ部位を食う（V-542 の設計）＋鉄の加護偶像
bonetitanchest	ボーンタイタンの肋鎧	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27)																										heavybronzechest:1:0;Upgrader2Armor:1:0					ボーンタイタン（両手術）。黒い森の戦猪の同じ部位を食う（V-542 の設計）＋鉄の加護偶像
bonetitanlegs	ボーンタイタンのぼろ布	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27)																										heavybronzelegs:1:0;Upgrader2Armor:1:0					ボーンタイタン（両手術）。黒い森の戦猪の同じ部位を食う（V-542 の設計）＋鉄の加護偶像
ArmorPlateIronHelmetJD	板金の兜	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27)																										Upgrader2Armor:1:0	forge	2			鉄の鎧を食うのは元から。鍛冶場 Lv1→2（鉄の鎧と同じ）＋鉄の加護偶像
ArmorPlateIronChestJD	板金の胴当て	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27)																										Upgrader2Armor:1:0	forge	2			鉄の鎧を食うのは元から。鍛冶場 Lv1→2（鉄の鎧と同じ）＋鉄の加護偶像
ArmorPlateIronLegsJD	板金の脚当て	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27)																										Upgrader2Armor:1:0	forge	2			鉄の鎧を食うのは元から。鍛冶場 Lv1→2（鉄の鎧と同じ）＋鉄の加護偶像
BWA_ChainBuckler	鎖のバックラー	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27)																										Upgrader2Armor:1:0	forge	2			鍛冶場 Lv1→2＋鉄の加護偶像（鉄の盾と同じ）
ArmorPlateCape	板金のケープ	沼	line	DECISIONS.md:沼の武器の段飛ばし(2026-11-27)																										Upgrader2Armor:1:0	forge	2			作業台Lv1→鍛冶場Lv2＋鉄の加護偶像（沼で一番硬いマント）
BattleaxeIron_TW	鉄の双刃斧	沼	gacha	DECISIONS.md:11411;DECISIONS.md:11466	4	0	115	0	0	0	0	0	0	0	10	0	0	0	0	0	0	145								ElderBark:0:8;Iron:0:12;TrophyDraugrElite:0:0	forge	2	1	1	沼の最上位級 115→145（+10/段・[V-165追記] ⑦）。財宝掘り・鉄の鑑定の限定（Everheim_Targeted_Swamp）だけから出す。作成タブから外して強化だけ（強化の素材と偶像は今のまま＝足し書きの欄で作成だけ0）
RDM_staff_swamp	毒沼の杖	沼	line	DECISIONS.md:沼の素材武器と単体武器(2026-11-27)																										Guck:200:50;Iron:60:20;ElderBark:42:16					単体で作れる。作者「毒沼の杖は汚泥を死ぬほど使用させるようにしよう。」汚泥 16→200（強化 8→50/段）・鉄と古代の樹皮は作成3倍・強化2倍
BronzeFistsHTD	青銅のフィスト	黒い森	gacha	DECISIONS.md:最上位の火力をガチャへ(2026-11-27)																										Bronze:0:3;LeatherScraps:0:3				1	段階の最上位の火力で、前の段を多く食う・ボスの素材・もう限定のどれでもないのでガチャ限定（作者 2026-11-27）。作成の素材を0（足し書きの欄＝ほかの素材と強化の偶像は元のまま）・作成タブから消す。強化1段あたりの素材と数値は元のまま
RDM_staff_bforest	熾火の杖	黒い森	gacha	DECISIONS.md:最上位の火力をガチャへ(2026-11-27)																										RoundLog:0:10;SurtlingCore:0:3;Bronze:0:2				1	段階の最上位の火力で、前の段を多く食う・ボスの素材・もう限定のどれでもないのでガチャ限定（作者 2026-11-27）。作成の素材を0（足し書きの欄＝ほかの素材と強化の偶像は元のまま）・作成タブから消す。強化1段あたりの素材と数値は元のまま
BlackMetalFistsHTD	黒金属のフィスト	平地	gacha	DECISIONS.md:最上位の火力をガチャへ(2026-11-27)																										LeatherScraps:0:4;BlackMetal:0:5				1	段階の最上位の火力で、前の段を多く食う・ボスの素材・もう限定のどれでもないのでガチャ限定（作者 2026-11-27）。作成の素材を0（足し書きの欄＝ほかの素材と強化の偶像は元のまま）・作成タブから消す。強化1段あたりの素材と数値は元のまま
RDM_staff_plains	天灰の杖	平地	gacha	DECISIONS.md:最上位の火力をガチャへ(2026-11-27)																										GoblinTotem:0:1;LoxPelt:0:11;BlackMetal:0:8				1	段階の最上位の火力で、前の段を多く食う・ボスの素材・もう限定のどれでもないのでガチャ限定（作者 2026-11-27）。作成の素材を0（足し書きの欄＝ほかの素材と強化の偶像は元のまま）・作成タブから消す。強化1段あたりの素材と数値は元のまま
CrossbowSilver_TW	銀のクロスボウ	山	line	DECISIONS.md:平地の段飛ばし(2026-11-28)																										CrossbowIron_TW:1:0		2			山のクロスボウ（124）。沼の鉄のクロスボウを1本食う・矢師の台 Lv1→2（矢師の台は Lv5 まで＝Lv3 にすると最大まで強化できない）
StaffFireball	残り火の杖	霧の地	gacha	DECISIONS.md:最上位の火力をガチャへ(2026-11-27)																										YggdrasilWood:0:10;SurtlingCore:0:2;Eitr:0:8				1	段階の最上位の火力で、前の段を多く食う・ボスの素材・もう限定のどれでもないのでガチャ限定（作者 2026-11-27）。作成の素材を0（足し書きの欄＝ほかの素材と強化の偶像は元のまま）・作成タブから消す。強化1段あたりの素材と数値は元のまま
swordochili	炎心の大剣	灰の地	gacha	DECISIONS.md:最上位の火力をガチャへ(2026-11-27)																										FlametalNew:0:4				1	段階の最上位の火力で、前の段を多く食う・ボスの素材・もう限定のどれでもないのでガチャ限定（作者 2026-11-27）。作成の素材を0（足し書きの欄＝ほかの素材と強化の偶像は元のまま）・作成タブから消す。強化1段あたりの素材と数値は元のまま
swordodweller	月の双刃	灰の地	gacha	DECISIONS.md:最上位の火力をガチャへ(2026-11-27)																										FlametalNew:0:4				1	段階の最上位の火力で、前の段を多く食う・ボスの素材・もう限定のどれでもないのでガチャ限定（作者 2026-11-27）。作成の素材を0（足し書きの欄＝ほかの素材と強化の偶像は元のまま）・作成タブから消す。強化1段あたりの素材と数値は元のまま
RDM_staff_ashlands	魂炎の杖	灰の地	gacha	DECISIONS.md:最上位の火力をガチャへ(2026-11-27)																										ShieldCore:0:1;YggdrasilWood:0:11;FlametalNew:0:6				1	段階の最上位の火力で、前の段を多く食う・ボスの素材・もう限定のどれでもないのでガチャ限定（作者 2026-11-27）。作成の素材を0（足し書きの欄＝ほかの素材と強化の偶像は元のまま）・作成タブから消す。強化1段あたりの素材と数値は元のまま
LeatherFistsHTD	革のフィスト	草原	line	DECISIONS.md:素材の総量と性能の釣り合い(2026-11-30)																									LeatherScraps:8:6						2026-11-30 素材の総量と性能の釣り合い（V-NEW・未決裁）
SilverGreatSwordHTD	銀のグレートソード	山	line	DECISIONS.md:素材の総量と性能の釣り合い(2026-11-30)																									FineWood:8:0;Silver:30:16;LeatherScraps:9:0;Iron:7:5						2026-11-30 素材の総量と性能の釣り合い（V-NEW・未決裁）
SilverGreatMaceHTD	銀のグレートメイス	山	line	DECISIONS.md:素材の総量と性能の釣り合い(2026-11-30)																									ElderBark:20:4;Silver:40:24;YmirRemains:10:0;FreezeGland:10:4						2026-11-30 素材の総量と性能の釣り合い（V-NEW・未決裁）
SilverBattleaxeHTD	銀のバトルアックス	山	line	DECISIONS.md:素材の総量と性能の釣り合い(2026-11-30)																									ElderBark:20:0;Silver:40:20;LeatherScraps:9:0;Iron:10:8						2026-11-30 素材の総量と性能の釣り合い（V-NEW・未決裁）
KnifeViper_TW	ヴァイパー	黒い森	line	DECISIONS.md:素材の総量と性能の釣り合い(2026-11-30)																									Bronze:12:5;HardAntler:4:2;SurtlingCore:2:1;TrophyGreydwarfShaman:1:1						2026-11-30 素材の総量と性能の釣り合い（V-NEW・未決裁）
FlametalMaceHTD	炎金のフランジメイス	灰の地	watch	docs/帯/DB/漏れ一覧.md（F14・2026-12-06）																									FlametalNew:10:5;SurtlingCore:15:5;Iron:10:5;LeatherScraps:6:0		blackforge	4			HTD は 1.0 で入手元の消えた旧素材 Flametal（古代の金属）を使っていて作れなかった。素材を FlametalNew に替え、作業台を同じ段のバニラの一番強い武器と同じ黒の炉 Lv4 に（装備DB F14・F06・2026-12-06 推奨で進めた）
FlametalGreatMaceHTD	炎金のグレートメイス	灰の地	watch	docs/帯/DB/漏れ一覧.md（F14・2026-12-06）																									FlametalNew:15:7;SurtlingCore:20:7;Iron:15:7;LeatherScraps:12:0		blackforge	4			HTD は 1.0 で入手元の消えた旧素材 Flametal（古代の金属）を使っていて作れなかった。素材を FlametalNew に替え、作業台を同じ段のバニラの一番強い武器と同じ黒の炉 Lv4 に（装備DB F14・F06・2026-12-06 推奨で進めた）
FlametalAxeHTD	炎金の手斧	灰の地	watch	docs/帯/DB/漏れ一覧.md（F14・2026-12-06）																									FlametalNew:10:5;SurtlingCore:15:5;Iron:10:5;LeatherScraps:6:0		blackforge	4			HTD は 1.0 で入手元の消えた旧素材 Flametal（古代の金属）を使っていて作れなかった。素材を FlametalNew に替え、作業台を同じ段のバニラの一番強い武器と同じ黒の炉 Lv4 に（装備DB F14・F06・2026-12-06 推奨で進めた）
FlametalGreatAxeHTD	炎金の重斧	灰の地	watch	docs/帯/DB/漏れ一覧.md（F14・2026-12-06）																									FlametalNew:15:7;SurtlingCore:20:7;Iron:15:7;LeatherScraps:12:0		blackforge	4			HTD は 1.0 で入手元の消えた旧素材 Flametal（古代の金属）を使っていて作れなかった。素材を FlametalNew に替え、作業台を同じ段のバニラの一番強い武器と同じ黒の炉 Lv4 に（装備DB F14・F06・2026-12-06 推奨で進めた）
FlametalGreatSwordHTD	炎金のグレートソード	灰の地	watch	docs/帯/DB/漏れ一覧.md（F14・2026-12-06）																									FlametalNew:20:7;Iron:15:5;LeatherScraps:10:0;SurtlingCore:20:7		blackforge	4			HTD は 1.0 で入手元の消えた旧素材 Flametal（古代の金属）を使っていて作れなかった。素材を FlametalNew に替え、作業台を同じ段のバニラの一番強い武器と同じ黒の炉 Lv4 に（装備DB F14・F06・2026-12-06 推奨で進めた）
Battleaxe	戦斧	沼	watch	docs/帯/DB/漏れ一覧.md（F15・2026-12-06）																													0		誰かが作れなくした（Everheim でも cfg でもない・未検証）。食う品が無く、沼の両手斧は鉄の双刃斧がある＝置き換えとして作れないまま（装備DB F15・2026-12-06 推奨で進めた）
ShieldIronSquare	鉄の盾	沼	watch	docs/帯/DB/漏れ一覧.md（F15・2026-12-06）																													0		バニラでも作れない品（装備DB F15・2026-12-06 記録だけ）
SledgeIron_TW	鉄の大ハンマー	沼	watch	docs/帯/DB/漏れ一覧.md（F15・2026-12-06）																													0		Warfare の写し。作れなくしたのは意図どおり（A5・GearTweaks。装備DB F15・2026-12-06 記録だけ）
CrossbowChitin_TW	奈落の弩	沼	watch	docs/帯/DB/漏れ一覧.md（F06・2026-12-06）																										BowFineWood:1:0					最大 74 で狩人の弓（51）より強いのに素材が半分・前の段を食わなかった。上質な弓を1本食わせる（装備DB F06・2026-12-06 推奨で進めた）
BattlehammerTrollbone_TW	トロルの骨槌	黒い森	watch	docs/帯/DB/漏れ一覧.md（F06・2026-12-06）																										Bronze:14:5					最大 66 で青銅のアトゲイル（63）より強いのに素材 17個＜20個だった。青銅 10→14（装備DB F06・2026-12-06 推奨で進めた）";
    }
}
