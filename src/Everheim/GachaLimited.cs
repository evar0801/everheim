using System;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 鑑定（ガチャ石）を3つの口にし、限定と「一つ前の段」を1品ごとの差し替えで出す（2026-11-25 作者
    /// 「鑑定方法を3種類に分け、一番弱い鑑定は消費が5コインで装飾品に付与できる何もないあのepiclootが用意しているアクセサリーにその等級のランダムなエンチャントを付与したのを輩出する、
    ///  次の鉄の褒賞印とその段の鉱石を5個使用する鉄の鑑定はその段より前の装備が80%、今の段の武器か防具が前組んだ限定が0.3%の確率で出てくるやつを20%で出てくるようにしよう。金の鑑定は今まで通り。」）。
    ///   ・装飾品の鑑定（口 Accessory・コイン5）: EpicLoot の付呪の無い装飾品3つに、ガチャ石の等級の付呪が付いて出る（一覧だけで決まる。ここでは差し替えない）。
    ///   ・鉄の鑑定（口 Iron・鉄の報奨印1＋その段の鉱石5）: 一覧は今の段の武器・防具・盾。1品ごとに IronPrevChance（80%）で一つ前の段の装備へ、
    ///     今の段に残った品だけ IronLimitedChance（0.3%）で限定へ差し替える（限定は全体で 20%×0.3%＝0.06%）。鉱石は GachaLimited_IronOre が足す。
    ///   ・財宝掘り（口 Gold・金の報奨印5＋コイン100）: GoldChance（10%）で限定へ差し替える（[V-553追記]・2026-11-23 のまま）。
    ///   口の定義は patches/Everheim/Everheim_EnchantCosts_TargetedGacha.json、一覧は Everheim_LootTables_IdentifyTiers.json。
    /// 限定（段階ごと）: 黒い森＝荘厳な兜＋ブロンズナックル・熾火の杖／沼＝荘厳な兜＋鉄の双刃斧（[V-165追記] #17-7・2026-11-27 に入れた）／山＝荘厳な兜＋ドラゴニック4本・苦悶／
    ///   平地＝ドラゴンころし＋ブラックメタル・クロー・天灰の杖／霧の地＝8本（残り火の杖を足した）／灰の地＝炎心の大剣・月の双刃・魂炎の杖。
    ///   2026-11-27 作者「火力が最上位の武器に関して理由がないものは一旦すべてガチャ限定に送ろう」: 前の段を多く食う・ボスの素材が要る・もう限定、のどれでもない最上位の8本を足した。
    /// 🔴 限定は財宝掘りと鉄の鑑定の差し替えからだけ出す。EpicLoot の「装備を一覧へ自動で足す」が限定品も TierN* へ足すので、
    ///    LootRoller.Initialize の後に KeepOutOfLists が Everheim_Targeted_* 以外の ItemSet から抜く（2026-11-27・装備DB の漏れ F02）。
    /// 武器は EpicLoot の ItemSet（Everheim_Targeted_*・Everheim_LootTables_TargetedGacha.json）から EpicLoot に引かせるので魔法の品になる。荘厳な兜は前と同じ品質1の素の品。
    /// 鑑定の中身（未鑑定品の段階）は MajesticGacha（BlackForestLines.cs）が印を立てる。
    /// </summary>
    internal static class GachaLimited
    {
        internal enum IdMode { Accessory = 0, Iron = 1, Gold = 2 }

        internal const string AccessoryKey = "Accessory", IronKey = "Iron", GoldKey = "Gold";
        internal const string AccessoryToken = "$everheim_identify_trinket";
        internal const string JunkToken = "$everheim_identify_junk";   // 鉄の鑑定（2026-11-23 の「ガラクタ掘り」の名前の鍵を引き継ぐ）
        internal const string GoldToken = "$everheim_identify_gold";
        internal const float IronPrevChance = 0.80f;
        internal const float IronLimitedChance = 0.003f;
        internal const float GoldChance = 0.10f;
        internal const int AccessoryCoins = 5;
        internal const int IronOreAmount = 5;
        internal const string AccessorySet = "Everheim_IdentifyAccessories";
        internal static readonly string[] Accessories = { "LeatherBelt", "SilverRing", "GoldRubyRing" };
        internal const string Tag = "[Everheim] ガチャ: ";
        internal const string TargetedPrefix = "Everheim_Targeted_";
        /// <summary>限定武器の ItemSet（Everheim_LootTables_TargetedGacha.json と揃える）。</summary>

        /// <summary>今の鑑定の口（LootRollSelectedItems の filter＝選ぶ欄の字から決める。合わなければ EpicLoot と同じく先頭＝装飾品の鑑定）。</summary>
        internal static IdMode Mode = IdMode.Accessory;
        /// <summary>試験（everheim_gacha test）の間は1品ごとのログを出さない（2万行を超えてログが埋まった）。</summary>
        internal static bool Quiet;
        private static bool _rolling;
        private static readonly MethodInfo AddWordMethod = AccessTools.Method(typeof(Localization), "AddWord");

        internal static string Label(IdMode m) => m == IdMode.Accessory ? "装飾品の鑑定" : m == IdMode.Iron ? "鉄の鑑定" : "財宝掘り";
        internal static IdMode ModeOfKey(string key) => key == GoldKey ? IdMode.Gold : key == IronKey ? IdMode.Iron : IdMode.Accessory;

        /// <summary>段階ごとの限定: 荘厳な兜が入るか・武器の ItemSet の名前と本数（本数は Everheim_LootTables_TargetedGacha.json と揃える）。</summary>
        internal static bool Limited(Heightmap.Biome b, out bool helm, out string set, out int setCount)
        {
            helm = b == Heightmap.Biome.BlackForest || b == Heightmap.Biome.Swamp || b == Heightmap.Biome.Mountain;
            set = null; setCount = 0;
            switch (b)
            {
                case Heightmap.Biome.BlackForest: set = "Everheim_Targeted_BlackForest"; setCount = 2; break;
                case Heightmap.Biome.Swamp: set = "Everheim_Targeted_Swamp"; setCount = 1; break;
                case Heightmap.Biome.Mountain: set = "Everheim_Targeted_Mountain"; setCount = 5; break;
                case Heightmap.Biome.Plains: set = "Everheim_Targeted_Plains"; setCount = 3; break;
                case Heightmap.Biome.Mistlands: set = "Everheim_Targeted_Mistlands"; setCount = 8; break;
                case Heightmap.Biome.AshLands: set = "Everheim_Targeted_AshLands"; setCount = 3; break;
            }
            return helm || setCount > 0;
        }

        /// <summary>限定へ差し替える率（今の段に残った品1つあたり）。装飾品の鑑定は 0。</summary>
        internal static float Chance(IdMode m) => m == IdMode.Gold ? GoldChance : m == IdMode.Iron ? IronLimitedChance : 0f;

        /// <summary>EpicLoot の段（TierN）。鑑定の BiomeLootLists と同じ対応（海は黒い森と同じ）。</summary>
        internal static int TierOf(Heightmap.Biome b)
        {
            switch (b)
            {
                case Heightmap.Biome.Meadows: return 1;
                case Heightmap.Biome.BlackForest: case Heightmap.Biome.Ocean: return 2;
                case Heightmap.Biome.Swamp: return 3;
                case Heightmap.Biome.Mountain: return 4;
                case Heightmap.Biome.Plains: return 5;
                case Heightmap.Biome.Mistlands: return 6;
                case Heightmap.Biome.AshLands: return 7;
                case Heightmap.Biome.DeepNorth: return 8;
                default: return 0;
            }
        }

        internal static string GearSet(int tier) => "Everheim_Gear_Tier" + tier;

        /// <summary>鉄の鑑定で払う「その段の鉱石」（ハルドールの素材の棚 [V-614] と同じ鉱石。霧の地は鉱石が無いので巨人の骨から掘る軟組織、草原は火打石、極北は GoldOre）。</summary>
        internal static string OreFor(Heightmap.Biome b)
        {
            switch (b)
            {
                case Heightmap.Biome.BlackForest: case Heightmap.Biome.Ocean: return "CopperOre";
                case Heightmap.Biome.Swamp: return "IronScrap";
                case Heightmap.Biome.Mountain: return "SilverOre";
                case Heightmap.Biome.Plains: return "BlackMetalScrap";
                case Heightmap.Biome.Mistlands: return "Softtissue";
                case Heightmap.Biome.AshLands: return "FlametalOreNew";
                case Heightmap.Biome.DeepNorth: return "GoldOre";
                default: return "Flint";
            }
        }

        /// <summary>
        /// 1品の行き先（ゲームの外で呼べる判断・offline_check の値の試験が全部の組み合わせで突き合わせる）。
        /// 0＝今の段のまま／1＝一つ前の段の装備へ／2＝限定へ。rPrev・rLimited は [0,1) の乱数。
        /// 限定は今の段に残った品だけから（鉄の鑑定の「今の段の武器か防具が…限定が0.3%」）。一つ前の段が無い（段0）なら前へは振らない。
        /// </summary>
        internal static int Decide(IdMode mode, int tier, bool hasLimited, float rPrev, float rLimited)
        {
            if (mode == IdMode.Accessory) return 0;
            if (mode == IdMode.Iron && tier > 0 && rPrev < IronPrevChance) return 1;
            if (hasLimited && rLimited < Chance(mode)) return 2;
            return 0;
        }

        /// <summary>鑑定で出た品を、確率で一つ前の段・限定へ差し替える（RollLootNoTableWithSpecifics の後置きから。args はその引数）。</summary>
        internal static void Apply(List<ItemDrop.ItemData> result, object[] args)
        {
            if (_rolling || !MajesticGacha.Identifying || result == null || !BlackForestLinesConfig.IsOn()) return;
            IdMode mode = Mode;
            if (mode == IdMode.Accessory) return;
            Heightmap.Biome b = MajesticGacha.Biome;
            bool lim = Limited(b, out bool helm, out string set, out int setCount);
            int tier = TierOf(b);
            for (int i = 0; i < result.Count; i++)
            {
                int to = Decide(mode, tier, lim, UnityEngine.Random.value, UnityEngine.Random.value);
                if (to == 0) continue;
                ItemDrop.ItemData it;
                if (to == 1) it = RollSet(GearSet(tier - 1), args);
                else
                {
                    int pick = UnityEngine.Random.Range(0, (helm ? 1 : 0) + setCount);
                    it = helm && pick == 0 ? MajesticGacha.MakeHelm() : RollSet(set, args);
                }
                if (it == null) continue;
                if (!Quiet) Plugin.Log.LogInfo(Tag + $"{Label(mode)}（{b}）から{(to == 1 ? "一つ前の段の " : "限定 ")}{it.m_shared?.m_name} が出た（{(result[i]?.m_shared?.m_name ?? "?")} の代わり）");
                result[i] = it;
            }
        }

        /// <summary>武器の ItemSet から1品を EpicLoot に引かせる（同じ口を呼び直す。自分の後置きは _rolling で素通り）。</summary>
        private static ItemDrop.ItemData RollSet(string set, object[] args)
        {
            if (set == null || args == null || args.Length < 7) return null;
            Type roller = MajesticGacha.ElType("EpicLoot.LootRoller");
            MethodInfo resolve = roller != null ? AccessTools.Method(roller, "GetFullyResolvedLootTable", new[] { typeof(string) }) : null;
            MethodInfo roll = roller != null ? AccessTools.Method(roller, "RollLootNoTableWithSpecifics") : null;
            if (resolve == null || roll == null) return null;
            object tables = resolve.Invoke(null, new object[] { set });
            if (tables == null) return null;
            _rolling = true;
            MajesticGacha.Identifying = false;   // 引き直しの1品を、他の差し替え（MagicAccess のリペアの巻物）にかけない
            try
            {
                var got = roll.Invoke(null, new[] { args[0], tables, (object)1, args[3], args[4], args[5], args[6] }) as List<ItemDrop.ItemData>;
                return got != null && got.Count > 0 ? got[0] : null;
            }
            finally { _rolling = false; MajesticGacha.Identifying = true; }
        }

        /// <summary>
        /// 限定品（Everheim_Targeted_* の中身と荘厳な兜）を、それ以外の ItemSet（TierNWeapons・TierNArmor など）から抜く。
        /// EpicLoot の「Auto Add Equipment」はレシピのある mod の装備を全部 TierN* へ足すので、限定品も敵のドロップ・鉄の鑑定の一覧・
        /// 財宝掘りのふつうの引きに載っていた（本番サーバーの loottables.json で Tier3Weapons にドラゴンころし、Tier4Weapons にドラゴニック4本、
        /// Tier4Armor に荘厳な兜、Tier6Weapons に霧の地の7本と苦悶）。ファイルは EpicLoot が起動のたびに書き直すので、読み込んだ後のメモリで抜く。
        /// </summary>
        internal static int KeepOutOfLists()
        {
            if (!BlackForestLinesConfig.IsOn()) return 0;
            Type roller = MajesticGacha.ElType("EpicLoot.LootRoller");
            if (roller == null || !(AccessTools.Field(roller, "ItemSets")?.GetValue(null) is System.Collections.IDictionary sets)) return 0;
            var lim = new HashSet<string>(StringComparer.Ordinal) { BlackForestLines.Majestic };
            foreach (System.Collections.DictionaryEntry e in sets)
                if (e.Key is string k && k.StartsWith(TargetedPrefix, StringComparison.Ordinal) && Traverse.Create(e.Value).Field("Loot").GetValue() is Array tl)
                    foreach (object d in tl) { string nm = d != null ? Traverse.Create(d).Field("Item").GetValue<string>() : null; if (!string.IsNullOrEmpty(nm)) lim.Add(nm); }
            int removed = 0;
            var touched = new List<string>();
            foreach (System.Collections.DictionaryEntry e in sets)
            {
                if (!(e.Key is string k) || k.StartsWith(TargetedPrefix, StringComparison.Ordinal)) continue;
                Traverse f = Traverse.Create(e.Value).Field("Loot");
                if (!(f.GetValue() is Array loot) || loot.Length == 0) continue;
                var keep = new List<object>(loot.Length);
                foreach (object d in loot) { string nm = d != null ? Traverse.Create(d).Field("Item").GetValue<string>() : null; if (nm == null || !lim.Contains(nm)) keep.Add(d); }
                if (keep.Count == loot.Length) continue;
                if (keep.Count == 0) { Plugin.Log.LogWarning(Tag + $"{k} は限定品しか無いので抜かなかった（空の一覧は EpicLoot が引けない）"); continue; }
                Array arr = Array.CreateInstance(loot.GetType().GetElementType(), keep.Count);
                for (int i = 0; i < keep.Count; i++) arr.SetValue(keep[i], i);
                f.SetValue(arr);
                removed += loot.Length - keep.Count;
                touched.Add($"{k}-{loot.Length - keep.Count}");
            }
            // 抜けたかを、もう一度メモリの一覧から数え直す（「抜いた」と書いたのに残っている、を作らない）
            int left = 0;
            foreach (System.Collections.DictionaryEntry e in sets)
                if (e.Key is string k && !k.StartsWith(TargetedPrefix, StringComparison.Ordinal) && Traverse.Create(e.Value).Field("Loot").GetValue() is Array loot)
                    foreach (object d in loot) { string nm = d != null ? Traverse.Create(d).Field("Item").GetValue<string>() : null; if (nm != null && lim.Contains(nm)) left++; }
            Plugin.Log.LogInfo(Tag + $"LIMITED_KEPT_OUT removed={removed} left={left} sets={touched.Count} limited={lim.Count} itemsets={sets.Count}" + (touched.Count > 0 ? " (" + string.Join(", ", touched) + ")" : ""));
            return removed;
        }

        // ------------------------------------------------ 試験の命令（通し試験 tools/e2e/gacha_fix.txt から）
        internal static void InstallCommand()
        {
            new Terminal.ConsoleCommand("everheim_gacha",
                "test [N] = 口の数と名前・一つ前の段と限定の率・鉄の鑑定の鉱石（GACHA_TYPES_OK / GACHA_RATE_OK / GACHA_ORE_OK） / acc = 装飾品の鑑定で付呪のある装飾品が出るか（GACHA_ACC_OK） / open = 開いている付呪台の窓で鑑定に切り替える / check = 種類の欄の字が見えるか（GACHA_DD_OK） / list = 欄を開く / listcheck = 開いた一覧に3つの名前が描けているか（GACHA_DDLIST_OK・開いた同じフレームでは字が組まれないので次のフレーム以降に打つ）",
                a =>
                {
                    try
                    {
                        string sub = a.Length > 1 ? a[1].ToLowerInvariant() : "test";
                        if (sub == "open") OpenIdentify();
                        else if (sub == "close") { Type ut = MajesticGacha.ElType("EpicLoot_UnityLib.EnchantingTableUI"); AccessTools.Method(ut, "Hide")?.Invoke(null, null); Plugin.Log.LogInfo(Tag + "付呪台の窓を閉じた"); }
                        else if (sub == "check") CheckDropdown(0);
                        else if (sub == "list") CheckDropdown(1);
                        else if (sub == "listcheck") CheckDropdown(2);
                        else if (sub == "acc") TestAccessory(a.Length > 2 && int.TryParse(a[2], out int na) ? na : 30);
                        else Test(a.Length > 2 && int.TryParse(a[2], out int n) ? n : 20000);
                    }
                    catch (Exception e) { Plugin.Log.LogWarning(Tag + "試験で落ちた: " + e); }
                }, isCheat: true);
        }

        /// <summary>EpicLoot の鑑定の窓（SacrificeUI）。部品の名前に頼らず型で探す（2026-11-24 の E2E で、名前の推測 IdentifyToggle が外れた）。</summary>
        private static Component SacrificeUi()
        {
            Type t = MajesticGacha.ElType("EpicLoot_UnityLib.SacrificeUI");
            if (t == null) return null;
            foreach (UnityEngine.Object o in Resources.FindObjectsOfTypeAll(t))
            {
                Component c = o as Component;
                if (c != null && c.gameObject.scene.IsValid()) return c;
            }
            return null;
        }

        private static string PathOf(Transform t)
        {
            var parts = new List<string>();
            for (Transform c = t; c != null; c = c.parent) parts.Add(c.name);
            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }

        private static void OpenIdentify()
        {
            Type ut = MajesticGacha.ElType("EpicLoot_UnityLib.EnchantingTableUI");
            object ui = ut != null ? AccessTools.Property(ut, "instance")?.GetValue(null, null) : null;
            Component sac = SacrificeUi();
            if (ut != null && !(bool)AccessTools.Method(ut, "IsVisible").Invoke(null, null))
            {
                // talk が届かないことがある（入った直後で移動中など＝2026-11-24 の3回目の E2E）。近くの付呪台で窓を直に開く
                Type tt = MajesticGacha.ElType("EpicLoot_UnityLib.EnchantingTable");
                Component table = null;
                Player lp = Player.m_localPlayer;
                if (tt != null && lp != null)
                    foreach (UnityEngine.Object o in UnityEngine.Object.FindObjectsOfType(tt))
                    {
                        Component c = o as Component;
                        if (c != null && (table == null || Vector3.Distance(c.transform.position, lp.transform.position) < Vector3.Distance(table.transform.position, lp.transform.position))) table = c;
                    }
                if (table != null) AccessTools.Method(ut, "Show")?.Invoke(null, new object[] { table });
                ui = AccessTools.Property(ut, "instance")?.GetValue(null, null);
                Plugin.Log.LogWarning(Tag + $"付呪台の窓が開いていなかったので直に開いた（付呪台 {(table != null ? "あり" : "なし")}・開いた {(bool)AccessTools.Method(ut, "IsVisible").Invoke(null, null)}）");
                sac = SacrificeUi();
            }
            Plugin.Log.LogInfo(Tag + $"付呪台の窓 {(ui != null ? "あり" : "なし")}・鑑定の窓 {(sac != null ? PathOf(sac.transform) : "なし")}");
            if (ui == null || sac == null) return;
            TabHandler th = AccessTools.Field(ut, "TabHandler")?.GetValue(ui) as TabHandler;
            if (th != null)
                for (int i = 0; i < th.m_tabs.Count; i++)
                    if (th.m_tabs[i].m_page != null && sac.transform.IsChildOf(th.m_tabs[i].m_page)) { th.SetActiveTab(i, false, true); Plugin.Log.LogInfo(Tag + $"タブ {i} へ切り替えた"); break; }
            UnityEngine.UI.Toggle tg = Traverse.Create(sac).Field("IdentifyToggle").GetValue() as UnityEngine.UI.Toggle;
            try { if (tg != null) { tg.isOn = true; Plugin.Log.LogInfo(Tag + "鑑定に切り替えた " + PathOf(tg.transform)); } }
            catch (Exception e) { Plugin.Log.LogWarning(Tag + "鑑定へ切り替えるところで落ちた（窓が開いていないと EpicLoot の側で落ちる）: " + e.Message); }
        }

        private static void CheckDropdown(int mode)
        {
            Component sac = SacrificeUi();
            TMPro.TMP_Dropdown dd = sac != null ? Traverse.Create(sac).Field("IdentifyStyle").GetValue() as TMPro.TMP_Dropdown : null;
            if (dd == null) { Plugin.Log.LogWarning(Tag + "種類の欄が無い"); return; }
            var opts = new List<string>();
            foreach (var o in dd.options) opts.Add(o.text);
            string acc = Localization.instance.Localize(AccessoryToken), junk = Localization.instance.Localize(JunkToken), gold = Localization.instance.Localize(GoldToken);
            Plugin.Log.LogInfo(Tag + $"種類の欄 {PathOf(dd.transform)}・見えている {dd.gameObject.activeInHierarchy}・選択肢 {opts.Count}: {string.Join(" / ", opts.ToArray())}");
            if (mode == 0)
            {
                bool ok = dd.gameObject.activeInHierarchy && opts.Count == 3 && opts[0] == acc && opts[1] == junk && opts[2] == gold && TextOk(dd.captionText, opts[dd.value]);
                if (ok) Plugin.Log.LogInfo(Tag + "GACHA_DD_OK");
                return;
            }
            if (mode == 1) { dd.Show(); Plugin.Log.LogInfo(Tag + "欄を開いた"); return; }
            Canvas.ForceUpdateCanvases();
            Transform list = dd.transform.Find("Dropdown List");
            bool listOk = list != null;
            int seen = 0;
            if (list != null)
                foreach (TMPro.TMP_Text t in list.GetComponentsInChildren<TMPro.TMP_Text>(true))
                {
                    if (!t.gameObject.activeInHierarchy) continue;
                    if (t.text == acc || t.text == junk || t.text == gold) { seen++; listOk &= TextOk(t, t.text); }
                }
            Plugin.Log.LogInfo(Tag + $"欄の一覧 {(list != null ? "開いた" : "開かない")}・名前の行 {seen}");
            if (listOk && seen == 3) Plugin.Log.LogInfo(Tag + "GACHA_DDLIST_OK");
        }

        /// <summary>字が want で、描け（字体か予備に全部の字がある）、行が消えていない（枠の高さが字の 1.5 倍以上・1行・はみ出さない）か。</summary>
        private static bool TextOk(TMPro.TMP_Text t, string want)
        {
            if (t == null) return false;
            t.ForceMeshUpdate();
            float h = t.rectTransform.rect.height;
            bool glyphs = t.font != null && t.font.HasCharacters(t.text, out uint[] missing, true, true);
            bool ok = t.text == want && t.gameObject.activeInHierarchy && glyphs && h >= t.fontSize * 1.5f - 0.01f
                && t.textInfo.lineCount == 1 && t.textInfo.characterCount == want.Length && !t.isTextOverflowing;
            Plugin.Log.LogInfo(Tag + $"字「{t.text}」字体 {t.font?.name}・大きさ {t.fontSize:0.#}・枠の高さ {h:0.#}・行 {t.textInfo.lineCount}・描けた字 {t.textInfo.characterCount}/{want.Length}・はみ出し {t.isTextOverflowing}・字体にある {glyphs} → {(ok ? "OK" : "NG")}");
            return ok;
        }

        private static void Test(int n)
        {
            // ① 口の数と名前（EpicLoot の EnchantCostsHelper.GetIdentificationCategories＝選ぶ欄に並ぶもの）。並びは 装飾品・鉄・財宝
            var cats = Categories();
            var names = new List<string>();
            if (cats != null) foreach (var kv in cats) names.Add(kv.Key + "=" + Localization.instance.Localize(kv.Value));
            var keys = cats != null ? new List<string>(cats.Keys) : new List<string>();
            bool typesOk = cats != null && cats.Count == 3 && keys[0] == AccessoryKey && keys[1] == IronKey && keys[2] == GoldKey
                && cats[AccessoryKey] == AccessoryToken && cats[IronKey] == JunkToken && cats[GoldKey] == GoldToken;
            Plugin.Log.LogInfo(Tag + $"口 {names.Count}: {string.Join(" / ", names.ToArray())}");
            if (typesOk) Plugin.Log.LogInfo(Tag + "GACHA_TYPES_OK");

            // ② 鉄の鑑定の値段に、その段の鉱石が5つ足されるか（EnchantCostsHelper.GetIdentifyCosts＝窓の値段と払う物の元）
            Type h = MajesticGacha.ElType("EpicLoot.Crafting.EnchantCostsHelper");
            Type rt = MajesticGacha.ElType("EpicLoot.ItemRarity");
            MethodInfo costs = h != null ? AccessTools.Method(h, "GetIdentifyCosts") : null;
            bool oreOk = costs != null && rt != null;
            if (oreOk)
                foreach (Heightmap.Biome b in new[] { Heightmap.Biome.Meadows, Heightmap.Biome.BlackForest, Heightmap.Biome.Swamp, Heightmap.Biome.Mountain, Heightmap.Biome.Plains, Heightmap.Biome.Mistlands, Heightmap.Biome.AshLands })
                    foreach (string key in new[] { AccessoryKey, IronKey, GoldKey })
                    {
                        var list = costs.Invoke(null, new object[] { key, Enum.ToObject(rt, 0), b }) as System.Collections.IList;
                        var got = new Dictionary<string, int>();
                        if (list != null) foreach (object c in list) { string it = Traverse.Create(c).Field("Item").GetValue<string>(); got[it] = (got.TryGetValue(it, out int v) ? v : 0) + Traverse.Create(c).Field("Amount").GetValue<int>(); }
                        string ore = OreFor(b);
                        bool ok = key == IronKey ? got.TryGetValue(ore, out int a) && a >= IronOreAmount && got.ContainsKey("IronBountyToken")
                                : key == AccessoryKey ? got.TryGetValue("Coins", out int co) && co == AccessoryCoins && !got.ContainsKey("IronBountyToken") && !got.ContainsKey("GoldBountyToken")
                                : got.ContainsKey("GoldBountyToken");
                        oreOk &= ok;
                        var gs = new List<string>(); foreach (var kv in got) gs.Add(kv.Key + "×" + kv.Value);
                        Plugin.Log.LogInfo(Tag + $"値段 {b} {key}: {string.Join(", ", gs.ToArray())} {(ok ? "OK" : "NG")}");
                    }
            if (oreOk) Plugin.Log.LogInfo(Tag + "GACHA_ORE_OK");

            // ③ 段階ごとの率。素の木材を n 品流して、一つ前の段・限定に差し替わった数を数える
            Player p = Player.m_localPlayer;
            object[] args = { p != null ? p.transform.position : Vector3.zero, null, 1, rt != null ? Enum.ToObject(rt, 0) : null, true, 2, 1f };
            ItemDrop.ItemData wood = ObjectDB.instance.GetItemPrefab("Wood").GetComponent<ItemDrop>().m_itemData;
            string helmName = MajesticGacha.MakeHelm()?.m_shared?.m_name;
            bool rateOk = true;
            bool keepI = MajesticGacha.Identifying; Heightmap.Biome keepB = MajesticGacha.Biome; IdMode keepM = Mode;
            Quiet = true;
            try
            {
                foreach (Heightmap.Biome b in new[] { Heightmap.Biome.Meadows, Heightmap.Biome.BlackForest, Heightmap.Biome.Swamp, Heightmap.Biome.Mountain, Heightmap.Biome.Plains, Heightmap.Biome.Mistlands, Heightmap.Biome.AshLands })
                    foreach (IdMode m in new[] { IdMode.Accessory, IdMode.Iron, IdMode.Gold })
                    {
                        int count = m == IdMode.Gold ? n / 10 : m == IdMode.Iron ? n / 4 : n / 10;
                        var list = new List<ItemDrop.ItemData>(count);
                        for (int i = 0; i < count; i++) list.Add(wood);
                        MajesticGacha.Identifying = true; MajesticGacha.Biome = b; Mode = m;
                        Apply(list, args);
                        MajesticGacha.Identifying = true;
                        int prev = 0, limited = 0, nul = 0;
                        var kinds = new Dictionary<string, int>();
                        foreach (ItemDrop.ItemData it in list)
                        {
                            if (it == wood) continue;
                            string k = it?.m_shared?.m_name ?? "null";
                            if (it == null) nul++;
                            else if (k == helmName || it.m_customData != null && IsLimitedName(it)) limited++;
                            else prev++;
                            kinds[k] = kinds.TryGetValue(k, out int c) ? c + 1 : 1;
                        }
                        bool lim = Limited(b, out _, out _, out _);
                        float wantPrev = m == IdMode.Iron ? IronPrevChance * 100f : 0f;
                        float wantLim = lim ? (m == IdMode.Iron ? (1f - IronPrevChance) * IronLimitedChance : Chance(m)) * 100f : 0f;
                        float pPrev = 100f * prev / Mathf.Max(1, count), pLim = 100f * limited / Mathf.Max(1, count);
                        bool ok = nul == 0
                            && (wantPrev == 0 ? prev == 0 : pPrev > wantPrev - 3f && pPrev < wantPrev + 3f)
                            && (wantLim == 0 ? limited == 0 : m == IdMode.Iron ? limited <= Mathf.Max(5, count * wantLim / 100f * 4f) : pLim > wantLim * 0.5f && pLim < wantLim * 1.6f);
                        rateOk &= ok;
                        var ks = new List<string>(); foreach (var kv in kinds) ks.Add(kv.Key + "×" + kv.Value);
                        Plugin.Log.LogInfo(Tag + $"{b} {Label(m)}: {count} 品中 前の段 {prev}（{pPrev:0.00}%・期待 {wantPrev:0.0}%）限定 {limited}（{pLim:0.000}%・期待 {wantLim:0.000}%）{(ok ? "OK" : "NG")} 種類 {kinds.Count}: {string.Join(", ", ks.Count > 12 ? ks.GetRange(0, 12).ToArray() : ks.ToArray())}");
                    }
            }
            finally { MajesticGacha.Identifying = keepI; MajesticGacha.Biome = keepB; Mode = keepM; Quiet = false; }
            if (rateOk) Plugin.Log.LogInfo(Tag + "GACHA_RATE_OK");
        }

        /// <summary>限定武器の ItemSet の名前（Everheim_LootTables_TargetedGacha.json と揃える）。</summary>
        internal static readonly string[] TargetedSets = { "Everheim_Targeted_BlackForest", "Everheim_Targeted_Swamp", "Everheim_Targeted_Mountain", "Everheim_Targeted_Plains", "Everheim_Targeted_Mistlands", "Everheim_Targeted_AshLands" };

        private static HashSet<string> _limitedPrefabs;
        private static readonly Dictionary<string, List<string>> _setItems = new Dictionary<string, List<string>>();

        /// <summary>限定武器の ItemSet の中身（prefab の名前）。EpicLoot の LootRoller.GetFullyResolvedLootTable で引く（一度引いたら覚える）。</summary>
        internal static List<string> SetItems(string set)
        {
            if (string.IsNullOrEmpty(set)) return new List<string>();
            if (_setItems.TryGetValue(set, out List<string> got)) return got;
            var names = new List<string>();
            Type roller = MajesticGacha.ElType("EpicLoot.LootRoller");
            MethodInfo resolve = roller != null ? AccessTools.Method(roller, "GetFullyResolvedLootTable", new[] { typeof(string) }) : null;
            if (resolve?.Invoke(null, new object[] { set }) is System.Collections.IEnumerable tables)
                foreach (object t in tables)
                {
                    // LootTable.Simple は品を LeveledLoot[0].Loot に入れる（古い形の Loot は空）。両方を見る
                    var drops = new List<object>();
                    if (Traverse.Create(t).Field("Loot").GetValue() is System.Collections.IEnumerable flat) foreach (object d in flat) drops.Add(d);
                    if (Traverse.Create(t).Field("LeveledLoot").GetValue() is System.Collections.IEnumerable lv)
                        foreach (object l in lv)
                            if (Traverse.Create(l).Field("Loot").GetValue() is System.Collections.IEnumerable loot) foreach (object d in loot) drops.Add(d);
                    foreach (object d in drops) { string nm = d != null ? Traverse.Create(d).Field("Item").GetValue<string>() : null; if (!string.IsNullOrEmpty(nm) && !names.Contains(nm)) names.Add(nm); }
                }
            if (names.Count > 0) _setItems[set] = names;   // EpicLoot の表がまだ読めていないときは覚えない（次にまた引く）
            return names;
        }

        /// <summary>その段階の限定の prefab（荘厳な兜＝trollhelm と、限定の武器）。鑑定の窓の一覧に並べる。</summary>
        internal static List<string> LimitedPrefabs(Heightmap.Biome b)
        {
            var list = new List<string>();
            if (!Limited(b, out bool helm, out string set, out _)) return list;
            if (helm) list.Add("trollhelm");
            list.AddRange(SetItems(set));
            return list;
        }

        /// <summary>限定武器の prefab か（Everheim_Targeted_* の ItemSet の中身）。前の段の品と限定を数え分けるため。</summary>
        private static bool IsLimitedName(ItemDrop.ItemData it)
        {
            if (_limitedPrefabs == null || _limitedPrefabs.Count == 0)
            {
                var names = new HashSet<string>();
                foreach (string set in TargetedSets) foreach (string nm in SetItems(set)) names.Add(nm);
                _limitedPrefabs = names;   // EpicLoot の表がまだ読めず空なら、次の呼び出しでまた引く
            }
            return it.m_dropPrefab != null && _limitedPrefabs.Contains(it.m_dropPrefab.name);
        }

        /// <summary>装飾品の鑑定で、付呪のある装飾品が出るか（EpicLoot に本物の一覧で n 品引かせる）。</summary>
        private static void TestAccessory(int n)
        {
            Type roller = MajesticGacha.ElType("EpicLoot.LootRoller");
            Type rt = MajesticGacha.ElType("EpicLoot.ItemRarity");
            Type ext = MajesticGacha.ElType("EpicLoot.ItemDataExtensions");
            MethodInfo resolve = roller != null ? AccessTools.Method(roller, "GetFullyResolvedLootTable", new[] { typeof(string) }) : null;
            MethodInfo roll = roller != null ? AccessTools.Method(roller, "RollLootNoTableWithSpecifics") : null;
            MethodInfo isMagic = ext != null ? AccessTools.Method(ext, "IsMagic", new[] { typeof(ItemDrop.ItemData) }) : null;
            if (resolve == null || roll == null || rt == null || isMagic == null) { Plugin.Log.LogWarning(Tag + "装飾品の試験: EpicLoot の名前が引けない"); return; }
            Player p = Player.m_localPlayer;
            object tables = resolve.Invoke(null, new object[] { AccessorySet });
            bool ok = true; int magic = 0, total = 0;
            var kinds = new Dictionary<string, int>();
            foreach (int r in new[] { 0, 2, 4 })
            {
                var got = roll.Invoke(null, new[] { (object)(p != null ? p.transform.position : Vector3.zero), tables, n, Enum.ToObject(rt, r), (object)false, (object)2, (object)1f }) as List<ItemDrop.ItemData>;
                if (got == null || got.Count != n) { ok = false; continue; }
                foreach (ItemDrop.ItemData it in got)
                {
                    total++;
                    string pf = it?.m_dropPrefab != null ? it.m_dropPrefab.name : "null";
                    kinds[pf] = kinds.TryGetValue(pf, out int c) ? c + 1 : 1;
                    bool m = it != null && (bool)isMagic.Invoke(null, new object[] { it });
                    if (m) magic++;
                    ok &= m && Array.IndexOf(Accessories, pf) >= 0;
                }
            }
            var ks = new List<string>(); foreach (var kv in kinds) ks.Add(kv.Key + "×" + kv.Value);
            Plugin.Log.LogInfo(Tag + $"装飾品の鑑定: {total} 品・付呪あり {magic}・品 {string.Join(", ", ks.ToArray())} {(ok ? "OK" : "NG")}");
            if (ok && total > 0) Plugin.Log.LogInfo(Tag + "GACHA_ACC_OK");
        }

        /// <summary>EpicLoot の鑑定の口（設定の並び順・値は名前の鍵）。</summary>
        internal static Dictionary<string, string> Categories()
        {
            Type h = MajesticGacha.ElType("EpicLoot.Crafting.EnchantCostsHelper");
            return h != null ? AccessTools.Method(h, "GetIdentificationCategories")?.Invoke(null, null) as Dictionary<string, string> : null;
        }

        /// <summary>選ぶ欄の字から口を決める（EpicLoot の SelectLootIdentifyDetails と同じく、合わなければ先頭）。</summary>
        internal static IdMode ModeOfFilter(string filter)
        {
            Dictionary<string, string> cats = Categories();
            if (cats == null || cats.Count == 0 || Localization.instance == null) return IdMode.Accessory;
            string first = null;
            foreach (var kv in cats)
            {
                if (first == null) first = kv.Key;
                if (Localization.instance.Localize(kv.Value) == filter) return ModeOfKey(kv.Key);
            }
            return ModeOfKey(first);
        }

        /// <summary>訳語がまだ入っていなければ、今の言語で足す（窓が SetupLanguage より前に作られる・別の mod が Localization を作り直す場合に備える）。</summary>
        internal static void EnsureWords()
        {
            Localization loc = Localization.instance;
            if (loc == null) return;
            string w = loc.Localize(AccessoryToken);
            if (w == AccessoryToken.Substring(1) || w.StartsWith("["))
            {
                AddWords(loc, loc.GetSelectedLanguage());
                Plugin.Log.LogInfo(Tag + "鑑定の口の訳語が無かったので足した（" + loc.GetSelectedLanguage() + "）");
            }
        }

        internal static void AddWords(Localization loc, string language)
        {
            if (loc == null || AddWordMethod == null) return;
            bool ja = language == "Japanese";
            AddWordMethod.Invoke(loc, new object[] { AccessoryToken.Substring(1), ja ? "光り物掘り" : "Trinket Dig" });
            AddWordMethod.Invoke(loc, new object[] { JunkToken.Substring(1), ja ? "ガラクタ掘り" : "Junk Dig" });
            AddWordMethod.Invoke(loc, new object[] { GoldToken.Substring(1), ja ? "財宝掘り" : "Treasure Dig" });
        }
    }

    /// <summary>EpicLoot が loottables を読み込んだ直後（起動・設定の同期のたび）に、限定品をふつうの一覧から抜く。</summary>
    [HarmonyPatch]
    public static class GachaLimited_KeepOutOfLists
    {
        private static bool Prepare() => MajesticGacha.ElType("EpicLoot.LootRoller") != null;
        private static MethodBase TargetMethod() => AccessTools.Method(MajesticGacha.ElType("EpicLoot.LootRoller"), "Initialize");
        private static void Postfix()
        {
            try { GachaLimited.KeepOutOfLists(); }
            catch (Exception e) { Plugin.Log.LogWarning(GachaLimited.Tag + "限定品を一覧から抜けなかった: " + e.Message); }
        }
    }

    [HarmonyPatch]
    public static class GachaLimited_Identify
    {
        private static bool Prepare() => MajesticGacha.ElType("EpicLoot.CraftingV2.EnchantingUIController") != null;
        private static MethodBase TargetMethod() => AccessTools.Method(MajesticGacha.ElType("EpicLoot.CraftingV2.EnchantingUIController"), "LootRollSelectedItems");
        private static void Prefix(string filter)
        {
            try { GachaLimited.EnsureWords(); GachaLimited.Mode = GachaLimited.ModeOfFilter(filter); }
            catch { GachaLimited.Mode = GachaLimited.IdMode.Accessory; }
        }
        private static void Finalizer() { GachaLimited.Mode = GachaLimited.IdMode.Accessory; }
    }

    /// <summary>
    /// 鉄の鑑定の値段に「その段の鉱石5」を足す（2026-11-25 作者「鉄の褒賞印とその段の鉱石を5個使用する鉄の鑑定」）。
    /// EpicLoot の口の値段（IdentifyTypes の Costs）は段で変わらないので、EnchantCostsHelper.GetIdentifyCosts（窓の値段・払う物・払えるかの元）の後で足す。
    /// 段はガチャ石の段（EnchantHelper.GetBiomeFromUnidentifiedItem）で、ガチャ石1つごとに足される（EpicLoot が個数を掛ける）。
    /// </summary>
    [HarmonyPatch]
    public static class GachaLimited_IronOre
    {
        private static Type _amount;
        private static bool Prepare() => MajesticGacha.ElType("EpicLoot.Crafting.EnchantCostsHelper") != null && (_amount = MajesticGacha.ElType("EpicLoot.Crafting.ItemAmountConfig")) != null;
        private static MethodBase TargetMethod() => AccessTools.Method(MajesticGacha.ElType("EpicLoot.Crafting.EnchantCostsHelper"), "GetIdentifyCosts");
        private static void Postfix(string category, Heightmap.Biome biome, object __result)
        {
            try
            {
                if (category != GachaLimited.IronKey || !(__result is System.Collections.IList list)) return;
                object c = Activator.CreateInstance(_amount);
                Traverse.Create(c).Field("Item").SetValue(GachaLimited.OreFor(biome));
                Traverse.Create(c).Field("Amount").SetValue(GachaLimited.IronOreAmount);
                list.Add(c);
            }
            catch (Exception e) { FirstN.Log("gacha_ore", 3, GachaLimited.Tag + "鉄の鑑定の鉱石を足すところで落ちた: " + e.Message); }
        }
    }

    /// <summary>
    /// 鑑定の窓の「種類を鑑定する」の選ぶ欄の字が見えない（2026-11-23 作者の写真: 1字だけ見えてチェックの印だけが出ていた）を直す。
    /// EpicLoot の SacrificeUI.Awake は ClearOptions の後に options.Add で項目を足すだけで RefreshShownValue を呼ばない（ilspycmd で確認）ので、
    /// 見出しの字が空か古いままになる。足したあとで表示を更新し、日本語の予備の字体（背が高い）でも行が消えないよう、
    /// 字の大きさを枠の高さの 1/1.5 以下にし、折り返さず … で切る。供物の種類の欄（同じ窓の複製）も同じに揃える。
    /// </summary>
    [HarmonyPatch]
    public static class GachaLimited_IdentifyDropdown
    {
        private static bool Prepare() => MajesticGacha.ElType("EpicLoot_UnityLib.SacrificeUI") != null;
        private static IEnumerable<MethodBase> TargetMethods()
        {
            Type t = MajesticGacha.ElType("EpicLoot_UnityLib.SacrificeUI");
            foreach (string m in new[] { "Awake", "OnEnable" })
            {
                MethodInfo mi = AccessTools.Method(t, m);
                if (mi != null) yield return mi;
            }
        }

        private static void Postfix(Component __instance)
        {
            try
            {
                // 2026-11-24 の E2E: 窓が作られた時点で訳語が入っておらず、選択肢が「[everheim_identify_junk]」のまま並んだ。
                // そのままだと、財宝掘りを選んでも EpicLoot が字で口を引き当てられず、先頭（ガラクタ掘り）として扱う（SelectLootIdentifyDetails）。
                // 訳語を確かめて足し、種類の欄の選択肢を設定の並び順で作り直す。
                GachaLimited.EnsureWords();
                TMPro.TMP_Dropdown style = Traverse.Create(__instance).Field("IdentifyStyle").GetValue() as TMPro.TMP_Dropdown;
                Dictionary<string, string> cats = GachaLimited.Categories();
                if (style != null && cats != null && cats.Count == style.options.Count)
                {
                    int i = 0;
                    foreach (var kv in cats) style.options[i++].text = Localization.instance.Localize(kv.Value);
                }
                foreach (TMPro.TMP_Dropdown dd in __instance.GetComponentsInChildren<TMPro.TMP_Dropdown>(true))
                {
                    if (dd.options.Count > 0 && dd.value >= dd.options.Count) dd.SetValueWithoutNotify(0);
                    dd.RefreshShownValue();
                    Fit(dd.captionText);
                    Fit(dd.itemText);
                }
            }
            catch (Exception e) { FirstN.Log("gacha_dd", 3, GachaLimited.Tag + "選ぶ欄の直しで落ちた: " + e.Message); }
        }

        internal static void Fit(TMPro.TMP_Text t)
        {
            if (t == null) return;
            t.enableWordWrapping = false;
            t.overflowMode = TMPro.TextOverflowModes.Ellipsis;
            float h = t.rectTransform.rect.height;
            if (h > 1f && t.fontSize * 1.5f > h)
            {
                t.enableAutoSizing = false;
                t.fontSize = Mathf.Max(8f, Mathf.Floor(h / 1.5f));
            }
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    public static class GachaLimited_Terminal
    {
        private static void Postfix()
        {
            try { GachaLimited.InstallCommand(); MiningLuck.InstallCommand(); }
            catch (Exception e) { Plugin.Log.LogWarning(GachaLimited.Tag + "命令の追加で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Localization), nameof(Localization.SetupLanguage))]
    public static class GachaLimited_Localization
    {
        private static void Postfix(Localization __instance, string language)
        {
            try { GachaLimited.AddWords(__instance, language); }
            catch (Exception e) { Plugin.Log.LogWarning(GachaLimited.Tag + "文言の差し込みで落ちた: " + e.Message); }
        }
    }
    /// <summary>
    /// 鑑定の窓の「出る品の一覧」に、その段の限定（荘厳な兜・限定の武器）も並べる（2026-11-27 作者「鑑定の窓に限定の品も見えるようにして」）。
    /// 友人C「あと荘厳ガチャにないと思う」: 限定は一覧の品を引いた後に1品ごとに差し替える作り（GachaLimited.Apply）なので、EpicLoot の一覧
    /// （EnchantingUIController.GetPotentialItemRollsByCategory＝選んだガチャ石の段の表から作る）に出ず、「無い」と見えた。
    /// 限定へ差し替える口（鉄の鑑定・財宝掘り）のときだけ、選んだガチャ石の段ごとに足す。装飾品の鑑定は限定が出ないので足さない。
    /// 限定は EpicLoot の段の解放（gating）を通さずに出るので、一覧でも解放を見ない。
    /// 「出る品あり」（hasLoot）は立てない: 元の表が空の段で鑑定のボタンが押せても、EpicLoot は「0 品」で取りやめるだけなので（出す前の反証・2026-11-27）。
    /// </summary>
    [HarmonyPatch]
    public static class GachaLimited_ShowInList
    {
        private static Type _el;
        private static MethodInfo _biomeOf;
        private static bool Prepare()
        {
            Type ui = MajesticGacha.ElType("EpicLoot.CraftingV2.EnchantingUIController");
            Type h = MajesticGacha.ElType("EpicLoot.Crafting.EnchantHelper");
            _el = MajesticGacha.ElType("EpicLoot_UnityLib.InventoryItemListElement");
            _biomeOf = h != null ? AccessTools.Method(h, "GetBiomeFromUnidentifiedItem") : null;
            return ui != null && _el != null && _biomeOf != null && AccessTools.Method(ui, "GetPotentialItemRollsByCategory") != null;
        }
        private static MethodBase TargetMethod() => AccessTools.Method(MajesticGacha.ElType("EpicLoot.CraftingV2.EnchantingUIController"), "GetPotentialItemRollsByCategory");

        private static bool _reported;

        /// <summary>品を選んで窓の一覧を作ったときの判定を、この起動で1回だけサーバーへ送る（見えないと言われたとき、ログだけで決着をつけるため）。</summary>
        private static void Report(string filter, GachaLimited.IdMode mode, int selected, int added, string biomes = "-")
        {
            if (_reported || selected <= 0) return;
            _reported = true;
            string line = $"{GachaLimited.Tag}鑑定の窓の一覧: 欄「{filter}」→ {GachaLimited.Label(mode)}・段 {biomes}・選んだ品 {selected}・先頭に足した限定 {added}";
            Plugin.Log.LogInfo(line);
            if (Player.m_localPlayer != null) ClientErrors.Note(line);
        }
        private static void Postfix(string filter, List<ItemDrop.ItemData> itemsSelected, object __result)
        {
            try
            {
                if (!BlackForestLinesConfig.IsOn() || !(__result is System.Collections.IList list) || itemsSelected == null || ObjectDB.instance == null) return;
                GachaLimited.EnsureWords();
                GachaLimited.IdMode mode = GachaLimited.ModeOfFilter(filter);
                if (GachaLimited.Chance(mode) <= 0f) { Report(filter, mode, itemsSelected.Count, 0); return; }
                var seen = new HashSet<string>();
                foreach (object e in list)
                {
                    ItemDrop.ItemData it = e != null ? Traverse.Create(e).Field("Item").GetValue<ItemDrop.ItemData>() : null;
                    if (it?.m_dropPrefab != null) seen.Add(it.m_dropPrefab.name);
                }
                var biomes = new List<Heightmap.Biome>();
                foreach (ItemDrop.ItemData sel in itemsSelected)
                {
                    if (sel?.m_dropPrefab == null) continue;
                    var b = (Heightmap.Biome)_biomeOf.Invoke(null, new object[] { sel });
                    if (!biomes.Contains(b)) biomes.Add(b);
                }
                // 2026-11-28 友人C「沼の希少な未鑑定品の財宝掘りの欄に荘厳な兜ないんだけど」: 末尾に足すと、長い一覧では下まで送らないと見えない。先頭に並べる。
                int at = 0;
                foreach (Heightmap.Biome b in biomes)
                    foreach (string pf in GachaLimited.LimitedPrefabs(b))
                    {
                        if (!seen.Add(pf)) continue;
                        ItemDrop d = ObjectDB.instance.GetItemPrefab(pf)?.GetComponent<ItemDrop>();
                        if (d == null) continue;
                        object el = Activator.CreateInstance(_el);
                        Traverse.Create(el).Field("Item").SetValue(d.m_itemData);
                        list.Insert(at++, el);
                    }
                if (itemsSelected.Count > 0) Report(filter, mode, itemsSelected.Count, at, string.Join("・", biomes.Select(x => x.ToString()).ToArray()));
            }
            catch (Exception e) { FirstN.Log("gacha_showlist", 3, GachaLimited.Tag + "鑑定の窓の一覧に限定を足せなかった: " + e.Message); }
        }
    }
}
