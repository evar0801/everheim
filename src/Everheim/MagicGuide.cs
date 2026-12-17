using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 304_MagicGuide — 魔法の素材の入手先を、ゲームの中の実物から引く索引（2026-11-25）。
    ///
    /// 作者の言葉:「魔法modの導線がカス過ぎる。水入り瓶の作成方法とか知らないとわからないでしょ。」
    ///
    /// 呪文帳の「導線」の頁で素材のアイコンを押すと、その素材をどこから得るかを並べる（MagicUI/SpellBookGuide.cs）。
    /// 引き方（どれも起動後の実物。mod が後から足した落とし物・レシピもそのまま拾う）:
    ///   作る   ObjectDB.m_recipes（台・段・材料。材料も押せば辿れる）
    ///   落とす 魔物の CharacterDrop（確率）／壊すと出る DropOnDestroyed
    ///   掘る・伐る MineRock・MineRock5 ／ TreeBase・TreeLog の落とし物
    ///   採る   Pickable
    ///   精錬・焼く・醸す Smelter・CookingStation・Fermenter の変換
    ///   買う   Trader の品
    ///   汲む   実物に無い仕組み（Vikings Magic の水入りの小瓶＝空の小瓶を持って草原・黒い森・平地の水に入って使う）は設定 Special に書く
    /// </summary>
    internal static class MagicGuideConfig
    {
        public const string Section = "304_MagicGuide";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Special;
        public static ConfigEntry<string> ModPrefixes;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "呪文帳の導線の頁で、素材を押すと入手先を出す。各自の端末で動く。");
            Special = c.Bind(Section, "Special",
                "RDM_water_bootle_full=fill:RDM_water_bootle_empty:Meadows+BlackForest+Plains",
                "索引で拾えない入手の仕方（品=fill:持って使う品:バイオーム+バイオーム を ; で区切る）。" +
                "水入りの小瓶は Vikings Magic の WaterBottle.cs（空の小瓶を、草原・黒い森・平地の水に入った状態で使うと満ちる）。");
            ModPrefixes = c.Bind(Section, "ModPrefixes", "BMR_,BMP_,RDM_,*_TW",
                "魔法 mod の品の prefab 名の印（頭か、* で始めれば末尾）。このうちレシピの無い素材を、導線の頁の下に並べる（押すと入手先）。");
        }

        internal static bool On => Enabled == null || Enabled.Value;
    }

    internal enum GuideKind { Craft, Fill, Smelt, Cook, Ferment, Buy, Pick, Mine, Chop, Drop, Break }

    internal sealed class GuideSource
    {
        public GuideKind Kind;
        public string Where;          // 台・魔物・岩などの名前（今の言語）
        public Sprite Icon;           // 台のアイコン・魔物のトロフィーなど
        public int Level;             // 作る台の段
        public float Chance = -1f;    // 落とす確率（0〜1）。-1 は出さない
        public int Price = -1;        // 買う値段
        public string Biomes;         // 汲む場所（今の言語）
        public readonly List<KeyValuePair<GameObject, int>> Inputs = new List<KeyValuePair<GameObject, int>>();
    }

    internal static class MagicGuide
    {
        public const string Tag = "[MagicGuide]";
        private static Dictionary<string, List<GuideSource>> _idx;
        private static int _sig = -1;
        private static bool _logged;

        internal static string Verb(GuideKind k, bool ja)
        {
            switch (k)
            {
                case GuideKind.Craft: return ja ? "作る" : "Craft";
                case GuideKind.Fill: return ja ? "汲む" : "Fill";
                case GuideKind.Smelt: return ja ? "精錬" : "Smelt";
                case GuideKind.Cook: return ja ? "焼く" : "Cook";
                case GuideKind.Ferment: return ja ? "醸す" : "Ferment";
                case GuideKind.Buy: return ja ? "買う" : "Buy";
                case GuideKind.Pick: return ja ? "採る" : "Pick";
                case GuideKind.Mine: return ja ? "掘る" : "Mine";
                case GuideKind.Chop: return ja ? "伐る" : "Chop";
                case GuideKind.Drop: return ja ? "落とす" : "Drop";
                default: return ja ? "壊す" : "Break";
            }
        }

        private static string L(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            try { return Localization.instance != null ? Localization.instance.Localize(s) : s; } catch (Exception) { return s; }
        }

        private static Sprite IconOf(GameObject item)
        {
            ItemDrop.ItemData.SharedData sh = item != null ? item.GetComponent<ItemDrop>()?.m_itemData?.m_shared : null;
            return sh?.m_icons != null && sh.m_icons.Length > 0 ? sh.m_icons[0] : null;
        }

        internal static string ItemName(GameObject item)
        {
            ItemDrop.ItemData.SharedData sh = item != null ? item.GetComponent<ItemDrop>()?.m_itemData?.m_shared : null;
            return sh != null ? L(sh.m_name) : item?.name;
        }

        internal static Sprite ItemIcon(GameObject item) => IconOf(item);

        /// <summary>品（prefab 名）の入手先。並びは 作る → 汲む → 変換 → 買う → 採る・掘る・伐る → 落とす（確率の高い順）。</summary>
        internal static List<GuideSource> SourcesOf(string prefab)
        {
            if (string.IsNullOrEmpty(prefab)) return new List<GuideSource>();
            Ensure();
            return _idx != null && _idx.TryGetValue(prefab, out List<GuideSource> l) ? l : new List<GuideSource>();
        }

        private static void Ensure()
        {
            ObjectDB db = ObjectDB.instance;
            ZNetScene zs = ZNetScene.instance;
            if (db == null || db.m_recipes == null) return;
            int sig = db.m_recipes.Count * 31 + (zs != null ? zs.m_prefabs.Count : 0) + (MagicGuideConfig.Special?.Value ?? "").GetHashCode() * 7
                      + (Localization.instance != null ? Localization.instance.GetSelectedLanguage().GetHashCode() : 0);
            if (_idx != null && sig == _sig) return;
            _sig = sig;
            _idx = Build(db, zs);
        }

        private static void Add(Dictionary<string, List<GuideSource>> idx, GameObject item, GuideSource s)
        {
            if (item == null) return;
            if (!idx.TryGetValue(item.name, out List<GuideSource> l)) idx[item.name] = l = new List<GuideSource>();
            // 同じ所から同じ仕方で出るものは1行にまとめる（確率は高い方）
            GuideSource same = l.FirstOrDefault(x => x.Kind == s.Kind && x.Where == s.Where && x.Kind != GuideKind.Craft);
            if (same != null) { if (s.Chance > same.Chance) same.Chance = s.Chance; return; }
            l.Add(s);
        }

        private static void AddTable(Dictionary<string, List<GuideSource>> idx, DropTable t, GuideKind k, string where, Sprite icon)
        {
            if (t?.m_drops == null || string.IsNullOrEmpty(where)) return;
            foreach (DropTable.DropData d in t.m_drops)
                if (d.m_item != null) Add(idx, d.m_item, new GuideSource { Kind = k, Where = where, Icon = icon });
        }

        private static Dictionary<string, List<GuideSource>> Build(ObjectDB db, ZNetScene zs)
        {
            var idx = new Dictionary<string, List<GuideSource>>(StringComparer.Ordinal);
            // 作る
            foreach (Recipe r in db.m_recipes)
            {
                if (r == null || r.m_item == null || !r.m_enabled) continue;
                var s = new GuideSource
                {
                    Kind = GuideKind.Craft,
                    Where = r.m_craftingStation != null ? L(r.m_craftingStation.m_name) : (L("$hud_crafting") ?? "Inventory"),
                    Icon = r.m_craftingStation != null ? r.m_craftingStation.m_icon : null,
                    Level = r.m_craftingStation != null ? Math.Max(1, r.m_minStationLevel) : 0,
                };
                foreach (Piece.Requirement q in r.m_resources ?? new Piece.Requirement[0])
                    if (q?.m_resItem != null && q.m_amount > 0) s.Inputs.Add(new KeyValuePair<GameObject, int>(q.m_resItem.gameObject, q.m_amount));
                Add(idx, r.m_item.gameObject, s);
            }
            // 汲む（設定）
            foreach (string part in (MagicGuideConfig.Special?.Value ?? "").Split(';'))
            {
                int i = part.IndexOf('=');
                if (i <= 0) continue;
                string[] f = part.Substring(i + 1).Split(':');
                if (f.Length < 2 || f[0].Trim() != "fill") continue;
                GameObject target = db.GetItemPrefab(part.Substring(0, i).Trim());
                GameObject tool = db.GetItemPrefab(f[1].Trim());
                if (target == null) continue;
                var s = new GuideSource { Kind = GuideKind.Fill, Where = tool != null ? ItemName(tool) : f[1].Trim(), Icon = IconOf(tool) };
                if (tool != null) s.Inputs.Add(new KeyValuePair<GameObject, int>(tool, 1));
                if (f.Length > 2) s.Biomes = string.Join(SkillSystemUi.Ja() ? "・" : ", ", f[2].Split('+').Select(b => BiomeName(b.Trim())).ToArray());
                Add(idx, target, s);
            }
            if (zs != null)
            {
                foreach (GameObject go in zs.m_prefabs)
                {
                    if (go == null) continue;
                    try { Scan(idx, go); }
                    catch (Exception e) { FirstN.Log("guide-scan", 3, Tag + " " + go.name + " を読めなかった: " + e.GetType().Name); }
                }
            }
            foreach (List<GuideSource> l in idx.Values)
                l.Sort((a, b) => a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : b.Chance.CompareTo(a.Chance));
            FindUnusual(db, idx);
            if (!_logged) { _logged = true; LogMissing(db, idx); }
            return idx;
        }

        private static void Scan(Dictionary<string, List<GuideSource>> idx, GameObject go)
        {
            CharacterDrop cd = go.GetComponent<CharacterDrop>();
            if (cd?.m_drops != null)
            {
                Character ch = go.GetComponent<Character>();
                string who = ch != null ? L(ch.m_name) : go.name;
                CharacterDrop.Drop trophy = cd.m_drops.FirstOrDefault(d => d?.m_prefab != null && d.m_prefab.name.StartsWith("Trophy", StringComparison.Ordinal));
                Sprite icon = trophy != null ? IconOf(trophy.m_prefab) : null;
                foreach (CharacterDrop.Drop d in cd.m_drops)
                    if (d?.m_prefab != null) Add(idx, d.m_prefab, new GuideSource { Kind = GuideKind.Drop, Where = who, Icon = icon, Chance = Mathf.Clamp01(d.m_chance) });
            }
            Pickable pk = go.GetComponent<Pickable>();
            if (pk?.m_itemPrefab != null)
                Add(idx, pk.m_itemPrefab, new GuideSource { Kind = GuideKind.Pick, Where = !string.IsNullOrEmpty(pk.m_overrideName) ? L(pk.m_overrideName) : ItemName(pk.m_itemPrefab), Icon = IconOf(pk.m_itemPrefab) });
            MineRock5 m5 = go.GetComponent<MineRock5>();
            if (m5 != null) AddTable(idx, m5.m_dropItems, GuideKind.Mine, L(m5.m_name), null);
            MineRock m = go.GetComponent<MineRock>();
            if (m != null) AddTable(idx, m.m_dropItems, GuideKind.Mine, L(m.m_name), null);
            TreeBase tb = go.GetComponent<TreeBase>();
            if (tb != null) AddTable(idx, tb.m_dropWhenDestroyed, GuideKind.Chop, HoverName(go), null);
            TreeLog tl = go.GetComponent<TreeLog>();
            if (tl != null) AddTable(idx, tl.m_dropWhenDestroyed, GuideKind.Chop, HoverName(go), null);
            DropOnDestroyed dd = go.GetComponent<DropOnDestroyed>();
            if (dd != null && go.GetComponent<Character>() == null) AddTable(idx, dd.m_dropWhenDestroyed, GuideKind.Break, HoverName(go), null);
            Smelter sm = go.GetComponent<Smelter>();
            if (sm?.m_conversion != null)
                foreach (Smelter.ItemConversion c in sm.m_conversion) Conv(idx, c?.m_from, c?.m_to, GuideKind.Smelt, L(sm.m_name), go);
            CookingStation cs = go.GetComponent<CookingStation>();
            if (cs?.m_conversion != null)
                foreach (CookingStation.ItemConversion c in cs.m_conversion) Conv(idx, c?.m_from, c?.m_to, GuideKind.Cook, L(cs.m_name), go);
            Fermenter fm = go.GetComponent<Fermenter>();
            if (fm?.m_conversion != null)
                foreach (Fermenter.ItemConversion c in fm.m_conversion) Conv(idx, c?.m_from, c?.m_to, GuideKind.Ferment, L(fm.m_name), go);
            Trader tr = go.GetComponent<Trader>();
            if (tr?.m_items != null)
                foreach (Trader.TradeItem t in tr.m_items)
                    if (t?.m_prefab != null) Add(idx, t.m_prefab.gameObject, new GuideSource { Kind = GuideKind.Buy, Where = L(tr.m_name), Price = t.m_price });
        }

        private static void Conv(Dictionary<string, List<GuideSource>> idx, ItemDrop from, ItemDrop to, GuideKind k, string where, GameObject station)
        {
            if (from == null || to == null) return;
            var s = new GuideSource { Kind = k, Where = where, Icon = station.GetComponent<Piece>()?.m_icon };
            s.Inputs.Add(new KeyValuePair<GameObject, int>(from.gameObject, 1));
            Add(idx, to.gameObject, s);
        }

        private static string HoverName(GameObject go)
        {
            HoverText ht = go.GetComponent<HoverText>();
            if (ht != null && !string.IsNullOrEmpty(ht.m_text)) return L(ht.m_text);
            return null;   // 名前の無い木・樽は行にしない（prefab 名を画面に出さない）
        }

        internal static string BiomeName(string b)
        {
            bool ja = SkillSystemUi.Ja();
            switch (b)
            {
                case "Meadows": return ja ? "草原" : "Meadows";
                case "BlackForest": return ja ? "黒い森" : "Black Forest";
                case "Swamp": return ja ? "沼" : "Swamp";
                case "Mountain": return ja ? "山" : "Mountain";
                case "Plains": return ja ? "平地" : "Plains";
                case "Mistlands": return ja ? "霧の地" : "Mistlands";
                case "AshLands": case "Ashlands": return ja ? "灰の地" : "Ashlands";
                case "DeepNorth": return ja ? "極北" : "Deep North";
                case "Ocean": return ja ? "海" : "Ocean";
                default: return b;
            }
        }

        /// <summary>魔法の品（杖・巻物）の素材のうち、索引に入手先が1つも無いものをログへ（点検用・最初の1回）。</summary>
        private static void LogMissing(ObjectDB db, Dictionary<string, List<GuideSource>> idx)
        {
            var mats = new SortedSet<string>(StringComparer.Ordinal);
            int magic = 0;
            foreach (Recipe r in db.m_recipes)
            {
                ItemDrop.ItemData.SharedData sh = r?.m_item?.m_itemData?.m_shared;
                if (sh == null || !r.m_enabled) continue;
                if (sh.m_skillType != Skills.SkillType.ElementalMagic && sh.m_skillType != Skills.SkillType.BloodMagic && !MagicSpells.IsScrollShared(sh)) continue;
                magic++;
                foreach (Piece.Requirement q in r.m_resources ?? new Piece.Requirement[0])
                    if (q?.m_resItem != null) mats.Add(q.m_resItem.gameObject.name);
            }
            List<string> missing = mats.Where(n => !idx.ContainsKey(n)).ToList();
            Plugin.Log.LogInfo($"{Tag} 入手先の索引: 品 {idx.Count}・魔法の品のレシピ {magic}・その素材 {mats.Count}・入手先が見つからない素材 {missing.Count}" +
                               (missing.Count > 0 ? ": " + string.Join(" ", missing.ToArray()) : ""));
            Plugin.Log.LogInfo($"{Tag} 作れない魔法の素材 {_unusual.Count}: " + string.Join(" ", _unusual.Select(g => g.name).ToArray()));
        }

        private static readonly List<GameObject> _unusual = new List<GameObject>();

        /// <summary>魔法 mod の品で、どこかのレシピの素材なのに自分のレシピが無いもの（エッセンス・水入りの小瓶など＝知らないと得られない）。導線の頁の下に並べる。</summary>
        internal static List<GameObject> Unusual()
        {
            Ensure();
            return _unusual;
        }

        /// <summary>prefab 名が魔法 mod の品か（ModPrefixes: 「BMR_」は頭・「*_TW」は末尾）。ゲームの外でも呼べる。</summary>
        internal static bool IsModItem(string name, string prefixes)
        {
            if (string.IsNullOrEmpty(name)) return false;
            foreach (string raw in (prefixes ?? "").Split(','))
            {
                string p = raw.Trim();
                if (p.Length == 0) continue;
                if (p.StartsWith("*", StringComparison.Ordinal) ? name.EndsWith(p.Substring(1), StringComparison.Ordinal) : name.StartsWith(p, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static void FindUnusual(ObjectDB db, Dictionary<string, List<GuideSource>> idx)
        {
            _unusual.Clear();
            string pre = MagicGuideConfig.ModPrefixes?.Value ?? "BMR_,BMP_,RDM_,*_TW";
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Recipe r in db.m_recipes)
            {
                if (r == null || !r.m_enabled) continue;
                foreach (Piece.Requirement q in r.m_resources ?? new Piece.Requirement[0])
                {
                    GameObject g = q?.m_resItem != null ? q.m_resItem.gameObject : null;
                    if (g == null || !seen.Add(g.name) || !IsModItem(g.name, pre)) continue;
                    bool craftable = idx.TryGetValue(g.name, out List<GuideSource> l) && l.Any(s => s.Kind == GuideKind.Craft);
                    if (!craftable) _unusual.Add(g);
                }
            }
            // 並び: Special に書いた品（水入りの小瓶）→ 魔法 mod の品 → 末尾の印（*_TW＝Therzie）の品。表示は先頭24個までなので、導線の要を先に置く
            string special = MagicGuideConfig.Special?.Value ?? "";
            int Rank(GameObject g) => special.IndexOf(g.name + "=", StringComparison.Ordinal) >= 0 ? 0 : g.name.EndsWith("_TW", StringComparison.Ordinal) ? 2 : 1;
            _unusual.Sort((a, b) => { int c = Rank(a).CompareTo(Rank(b)); return c != 0 ? c : string.Compare(a.name, b.name, StringComparison.Ordinal); });
        }
    }
}
