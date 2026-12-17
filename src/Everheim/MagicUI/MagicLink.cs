using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace Everheim.MagicUI
{
    /// <summary>
    /// 魔法の画面が見る魔法1つ（2026-11-23）。中身（習得・属性スキル）は Everheim.Magic（基本の実装のセッション）が持ち、
    /// 画面はそれを MagicLink 越しに読むだけ。
    /// </summary>
    public sealed class MagicEntry
    {
        public string Id;
        public string NameJa;
        public string NameEn;
        /// <summary>属性（ElementLook の鍵: fire・frost・lightning・poison・spirit・heal・summon・utility）。分からなければ "other"。</summary>
        public string Element = ElementLook.Other;
        /// <summary>段（草原=1 … 極北=8）。分からなければ 0。</summary>
        public int Tier;
        /// <summary>段の名前（窓口が「草原」などで返したとき）。</summary>
        public string TierName;
        /// <summary>2属性の杖なら両方（「炎・雷」）。null なら Element だけ。</summary>
        public string[] Elements;
        public Sprite Icon;
        /// <summary>元の品の prefab 名（杖か巻物）。導線の頁がレシピを引く。</summary>
        public string SourcePrefab;
        /// <summary>"Staff" か "Scroll"（窓口の MagicSpellKind）。</summary>
        public string Kind = "Staff";
        /// <summary>攻撃の魔法か（ダメージを持つ）。</summary>
        public bool IsAttack;

        /// <summary>この魔法が付いている品（杖・巻物）の名前（今の言語）。魔法の名前と別に出す。</summary>
        public string StaffName;

        /// <summary>見本のデータの召喚コスト（本物は MagicSummon から引く）。</summary>
        public int SampleCost;

        public string Name(bool ja) => (ja ? NameJa : NameEn) ?? NameJa ?? NameEn ?? Id;
    }

    /// <summary>属性の並びと色（設計 15・18: 炎・氷・雷・毒・霊・回復。召喚と暮らしは巻物の側＝16）。</summary>
    public static class ElementLook
    {
        public const string Fire = "fire", Frost = "frost", Lightning = "lightning", Poison = "poison", Spirit = "spirit",
            Heal = "heal", Summon = "summon", Utility = "utility", Other = "other";

        public static readonly string[] Order = { Fire, Frost, Lightning, Poison, Spirit, Heal, Summon, Utility, Other };

        public static string NameOf(string e, bool ja)
        {
            switch (e)
            {
                case Fire: return ja ? "炎" : "Fire";
                case Frost: return ja ? "氷" : "Frost";
                case Lightning: return ja ? "雷" : "Lightning";
                case Poison: return ja ? "毒" : "Poison";
                case Spirit: return ja ? "霊" : "Spirit";
                case Heal: return ja ? "回復" : "Healing";
                case Summon: return ja ? "召喚" : "Summoning";
                case Utility: return ja ? "暮らし" : "Utility";
                default: return ja ? "その他" : "Other";
            }
        }

        public static Color ColorOf(string e)
        {
            switch (e)
            {
                case Fire: return new Color(0.93f, 0.42f, 0.18f);
                case Frost: return new Color(0.45f, 0.78f, 0.98f);
                case Lightning: return new Color(0.98f, 0.88f, 0.35f);
                case Poison: return new Color(0.55f, 0.82f, 0.30f);
                case Spirit: return new Color(0.80f, 0.62f, 0.98f);
                case Heal: return new Color(0.98f, 0.62f, 0.70f);
                case Summon: return new Color(0.80f, 0.25f, 0.25f);
                case Utility: return new Color(0.82f, 0.74f, 0.55f);
                default: return new Color(0.70f, 0.70f, 0.70f);
            }
        }

        /// <summary>品の名前・ダメージの種類から属性を当てる（窓口が属性を返さないときの控え）。</summary>
        public static string Guess(string text)
        {
            string s = (text ?? "").ToLowerInvariant();
            if (s.Contains("fire") || s.Contains("flame") || s.Contains("炎") || s.Contains("火")) return Fire;
            if (s.Contains("frost") || s.Contains("ice") || s.Contains("氷") || s.Contains("霜")) return Frost;
            if (s.Contains("lightning") || s.Contains("thunder") || s.Contains("storm") || s.Contains("雷")) return Lightning;
            if (s.Contains("poison") || s.Contains("毒")) return Poison;
            if (s.Contains("spirit") || s.Contains("霊")) return Spirit;
            if (s.Contains("heal") || s.Contains("回復") || s.Contains("癒")) return Heal;
            if (s.Contains("summon") || s.Contains("召喚")) return Summon;
            return Other;
        }
    }

    /// <summary>
    /// 中身との窓口（2026-11-23）。本物は Everheim.Magic.MagicApi（基本の実装のセッションが作る）。
    /// 名前が変わっても合わせやすいよう、型と関数は反射で探す。見つからなければ見本のデータ（MagicSample）で動く。
    ///   読む: Learned(Player) → 魔法の id の並び（string か、Id を持つ物）／GetActive(Player)／SetActive(Player, id)／event Changed
    ///   あれば使う: Info(id) か Get(id)（名前・属性・段・アイコン）。無ければ id を品の prefab 名として ObjectDB から引く。
    /// </summary>
    public static class MagicLink
    {
        internal const string Tag = "[Everheim/魔法の画面]";
        private static bool _probed;
        private static Type _api;
        private static MethodInfo _learned, _getActive, _setActive, _info, _all, _points, _toLearn;

        /// <summary>見本のデータを使うか（試し・起動せずに描くとき・本物が無いとき）。</summary>
        public static bool UseSample;

        /// <summary>いま撃つ魔法が変わったとき（本物の Changed も、見本のときの SetActive も、ここへ集める）。</summary>
        public static event Action Changed;

        /// <summary>最後に SetActive へ渡した id（試験とログの控え）。</summary>
        public static string LastSet { get; private set; }

        /// <summary>見本のときに右の枠を選び直したなど、窓口を通らない変化を画面へ知らせる。</summary>
        internal static void RaiseChanged() => Changed?.Invoke();

        public static bool Real { get { Probe(); return _api != null && !UseSample; } }

        private static void Probe()
        {
            if (_probed) return;
            _probed = true;
            try
            {
                _api = typeof(MagicLink).Assembly.GetType("Everheim.Magic.MagicApi") ?? typeof(MagicLink).Assembly.GetType("Everheim.MagicApi");
                if (_api == null) { Plugin.Log?.LogInfo($"{Tag} 窓口 MagicApi が無い。見本のデータで動く"); return; }
                const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
                MethodInfo M(string n, int args) => _api.GetMethods(F).FirstOrDefault(m => m.Name == n && m.GetParameters().Length == args);
                _learned = M("Learned", 1);
                _getActive = M("GetActive", 1);
                _setActive = M("SetActive", 2);
                _info = M("Info", 1) ?? M("Get", 1);
                _all = M("All", 0);
                _points = M("Points", 2);
                PropertyInfo ptl = _api.GetProperty("PointsToLearn", F);
                _toLearn = ptl?.GetGetMethod(true);
                EventInfo ev = _api.GetEvent("Changed", F);
                if (ev != null)
                {
                    Type ht = ev.EventHandlerType;
                    Delegate d = null;
                    if (ht == typeof(Action)) d = (Action)(() => Changed?.Invoke());
                    else if (ht == typeof(Action<Player>)) d = (Action<Player>)(_ => Changed?.Invoke());
                    else if (ht == typeof(Action<Player, string>)) d = (Action<Player, string>)((_, __) => Changed?.Invoke());
                    if (d != null) ev.AddEventHandler(null, d);
                }
                Plugin.Log?.LogInfo($"{Tag} 窓口につないだ: Learned={_learned != null} GetActive={_getActive != null} SetActive={_setActive != null} Info={_info != null} Changed={ev != null}");
                if (_learned == null || _setActive == null) { Plugin.Log?.LogWarning($"{Tag} 窓口に Learned か SetActive が無い。見本のデータで動く"); _api = null; }
            }
            catch (Exception e) { Plugin.Log?.LogWarning($"{Tag} 窓口を探せなかった: {e.Message}"); _api = null; }
        }

        /// <summary>習得した魔法（属性・段の順）。</summary>
        public static List<MagicEntry> Learned(Player p)
        {
            List<MagicEntry> r;
            if (!Real) r = MagicSample.Learned();
            else
            {
                r = new List<MagicEntry>();
                try
                {
                    if (_learned.Invoke(null, new object[] { p }) is IEnumerable en)
                        foreach (object o in en) { MagicEntry e = Entry(o); if (e != null) r.Add(e); }
                }
                catch (Exception e) { FirstN.Log("mui_learned", 3, $"{Tag} Learned で落ちた: {e.InnerException?.Message ?? e.Message}"); }
            }
            return r.OrderBy(e => Array.IndexOf(ElementLook.Order, e.Element)).ThenBy(e => e.Tier).ThenBy(e => e.Id, StringComparer.Ordinal).ToList();
        }

        /// <summary>知っている魔法の全部（未習得も含む・導線の頁）。</summary>
        public static List<MagicEntry> All()
        {
            if (!Real) return MagicSample.All().ToList();
            var r = new List<MagicEntry>();
            try
            {
                if (_all?.Invoke(null, null) is IEnumerable en)
                    foreach (object o in en) { MagicEntry e = Entry(o); if (e != null) r.Add(e); }
            }
            catch (Exception e) { FirstN.Log("mui_all", 3, $"{Tag} All で落ちた: {e.InnerException?.Message ?? e.Message}"); }
            return r;
        }

        /// <summary>習得点（0〜PointsToLearn）。</summary>
        public static float Points(Player p, string id)
        {
            if (!Real) return MagicSample.Points(id);
            try { object r = _points?.Invoke(null, new object[] { p, id }); return r is float f ? f : 0f; }
            catch (Exception) { return 0f; }
        }

        /// <summary>習得に要る点（既定 200）。</summary>
        public static float PointsToLearn()
        {
            if (!Real) return 200f;
            try { object r = _toLearn?.Invoke(null, null); return r is float f && f > 0f ? f : 200f; }
            catch (Exception) { return 200f; }
        }

        public static string GetActive(Player p)
        {
            if (!Real) return MagicSample.Active;
            try { string id = IdOf(_getActive?.Invoke(null, new object[] { p })); return string.IsNullOrEmpty(id) ? null : id; }
            catch (Exception e) { FirstN.Log("mui_get", 3, $"{Tag} GetActive で落ちた: {e.InnerException?.Message ?? e.Message}"); return null; }
        }

        /// <summary>いま撃つ魔法にする（ホイールで離したとき）。</summary>
        public static bool SetActive(Player p, string id)
        {
            LastSet = id;
            bool ok;
            if (!Real) { MagicSample.Active = id; ok = true; Changed?.Invoke(); }
            else
            {
                try
                {
                    object r = _setActive.Invoke(null, new object[] { p, id });
                    ok = !(r is bool b) || b;
                }
                catch (Exception e) { FirstN.Log("mui_set", 3, $"{Tag} SetActive で落ちた: {e.InnerException?.Message ?? e.Message}"); ok = false; }
            }
            Plugin.Log?.LogInfo($"{Tag} いま撃つ魔法 → {id}（{(Real ? "窓口" : "見本")}・{(ok ? "通った" : "断られた")}）");
            return ok;
        }

        /// <summary>id から1つ（習得していなくても名前とアイコンを引く）。</summary>
        public static MagicEntry Find(Player p, string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            if (!Real) return MagicSample.All().FirstOrDefault(e => e.Id == id);
            return Learned(p).FirstOrDefault(e => e.Id == id) ?? Entry(id);
        }

        private static string IdOf(object o)
        {
            if (o == null) return null;
            if (o is string s) return s;
            return Prop(o, "Id", "ID", "id", "Name") as string;
        }

        private static object Prop(object o, params string[] names)
        {
            Type t = o.GetType();
            const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            foreach (string n in names)
            {
                PropertyInfo pi = t.GetProperty(n, F);
                if (pi != null) return pi.GetValue(o);
                FieldInfo fi = t.GetField(n, F);
                if (fi != null) return fi.GetValue(o);
            }
            return null;
        }

        private static MagicEntry Entry(object o)
        {
            string id = IdOf(o);
            if (string.IsNullOrEmpty(id)) return null;
            object info = o is string ? null : o;
            if (info == null && _info != null)
            {
                try { info = _info.Invoke(null, new object[] { id }); } catch { info = null; }
            }
            var e = new MagicEntry { Id = id };
            if (info != null)
            {
                e.NameJa = Prop(info, "NameJa", "Ja", "DisplayName", "Name") as string;
                e.NameEn = Prop(info, "NameEn", "En") as string;
                object el = Prop(info, "Element", "Elements", "Attr");
                // 窓口の MagicElement は [Flags]（2属性の杖は「Fire, Lightning」）。None は属性なし（召喚・暮らし）
                string[] parts = el == null ? new string[0]
                    : el is IEnumerable ee && !(el is string) ? ee.Cast<object>().Select(x => x?.ToString()).ToArray()
                    : el.ToString().Split(',');
                parts = parts.Select(x => (x ?? "").Trim()).Where(x => x.Length > 0 && !x.Equals("None", StringComparison.OrdinalIgnoreCase)).Select(Norm).Distinct().ToArray();
                if (parts.Length > 0) e.Element = parts[0];
                if (parts.Length > 1) e.Elements = parts;
                object t = Prop(info, "Tier", "Stage", "Biome");
                if (t is int ti) e.Tier = ti;
                else if (t is string ts) { e.TierName = ts; e.Tier = TierOf(ts); }
                e.Icon = Prop(info, "Icon", "Sprite") as Sprite;
                e.SourcePrefab = Prop(info, "SourcePrefab") as string;
                e.Kind = Prop(info, "Kind")?.ToString() ?? "Staff";
                e.IsAttack = Prop(info, "IsAttack") is bool atk && atk;
                if (e.Element == ElementLook.Other)
                {
                    e.Element = ElementLook.Guess((Prop(info, "SourcePrefab") as string) + " " + id + " " + e.NameJa);
                    if (e.Element == ElementLook.Other && (Prop(info, "Kind")?.ToString() ?? "") == "Scroll") e.Element = ElementLook.Utility;
                }
            }
            // 足りない分は品の prefab から（杖・巻物の名前とアイコン）
            if (e.Icon == null || e.NameJa == null)
            {
                try
                {
                    GameObject go = ObjectDB.instance?.GetItemPrefab(id);
                    ItemDrop.ItemData.SharedData sh = go?.GetComponent<ItemDrop>()?.m_itemData?.m_shared;
                    if (sh != null)
                    {
                        if (e.Icon == null && sh.m_icons != null && sh.m_icons.Length > 0) e.Icon = sh.m_icons[0];
                        string n = Localization.instance != null ? Localization.instance.Localize(sh.m_name) : sh.m_name;
                        if (e.NameJa == null) e.NameJa = n;
                        if (e.Element == ElementLook.Other) e.Element = ElementLook.Guess(sh.m_name + " " + id);
                    }
                }
                catch { }
            }
            if (e.Element == ElementLook.Other) e.Element = ElementLook.Guess(id);
            // 杖の魔法の名前（MagicNames.cs・2026-11-25 作者「杖に付属している魔法に名前を付けよう。」）。杖の名前は StaffName に残す
            e.StaffName = e.NameJa;
            MagicName mn = MagicNames.Get(e.SourcePrefab ?? id);
            if (mn != null) { e.NameJa = mn.Ja; e.NameEn = mn.En; }
            return e;
        }

        private static readonly string[][] Biomes =
        {
            new[] { "草原", "meadows" }, new[] { "黒い森", "blackforest", "black forest" }, new[] { "沼", "swamp" }, new[] { "山", "mountain" },
            new[] { "平地", "plains" }, new[] { "霧の地", "ミストランズ", "mistlands" }, new[] { "灰の地", "ashlands" }, new[] { "極北", "deepnorth", "deep north" },
        };

        private static readonly string[] TierJa = { "草原", "黒い森", "沼", "山", "平地", "霧の地", "灰の地", "極北" };
        private static readonly string[] TierEn = { "Meadows", "Black Forest", "Swamp", "Mountain", "Plains", "Mistlands", "Ashlands", "Deep North" };

        /// <summary>召喚の魔法の必要コスト（何が出るか決まっていない魔法は一番高い魔物）。召喚でなければ 0。</summary>
        internal static int SummonCostMax(MagicEntry e)
        {
            if (e == null) return 0;
            if (UseSample) return e.SampleCost;
            MagicSpell s = MagicSpells.Find(e.Id);
            return MagicSummon.ShowsCost(s) ? MagicSummon.CostOf(s) : 0;
        }

        /// <summary>召喚の魔法の「コスト 6  3/17」（必要・出している合計/持てる）。召喚でなければ null。</summary>
        internal static string SummonCost(MagicEntry e, Player p, bool ja)
        {
            int cost = SummonCostMax(e);
            if (cost <= 0) return null;
            string use = SummonUse(p);
            return (ja ? "コスト " : "Cost ") + cost + (use != null ? "  " + use : "");
        }

        /// <summary>出している召喚のコストの合計／持てるコスト（「3/17」）。</summary>
        internal static string SummonUse(Player p)
        {
            if (UseSample) return "3/17";
            return p == null ? null : MagicSummon.CostUsed(p) + "/" + MagicSummon.Capacity(p);
        }

        /// <summary>召喚の魔法が呼ぶ魔物ごとの必要コスト（「熊 6・狼 3」）。1種だけなら数字だけ。召喚でなければ null。</summary>
        internal static string SummonCostRow(MagicEntry e, bool ja)
        {
            if (e == null) return null;
            if (UseSample) return e.SampleCost > 0 ? e.SampleCost.ToString() : null;
            return MagicSummon.CostRow(MagicSpells.Find(e.Id), ja);
        }

        /// <summary>段の表示名（ゲームの言語に合わせる）。分からなければ元の文字。</summary>
        internal static string TierLabel(int tier, string raw, bool ja)
        {
            if (tier >= 1 && tier <= TierJa.Length) return ja ? TierJa[tier - 1] : TierEn[tier - 1];
            return string.IsNullOrEmpty(raw) ? null : raw;
        }

        private static int TierOf(string s)
        {
            string l = (s ?? "").Trim().ToLowerInvariant();
            for (int i = 0; i < Biomes.Length; i++) if (Biomes[i].Any(b => l == b || l.StartsWith(b))) return i + 1;
            return 0;
        }

        private static string Norm(string s)
        {
            string l = (s ?? "").Trim().ToLowerInvariant();
            if (ElementLook.Order.Contains(l)) return l;
            if (l == "healing") return ElementLook.Heal;
            if (l == "ice" || l == "cold") return ElementLook.Frost;
            return ElementLook.Guess(l);
        }
    }

    /// <summary>窓口が無い間の見本のデータ（名前は 4本の魔法 mod の呪文に似せた仮の物）。</summary>
    internal static class MagicSample
    {
        internal static string Active = "s_fire_bolt";
        /// <summary>見本の右の枠（右クリックの魔法）。</summary>
        internal static string Active2 = "s_heal_ring";

        private static List<MagicEntry> _all;

        internal static List<MagicEntry> All()
        {
            if (_all != null) return _all;
            MagicEntry M(string id, string ja, string en, string el, int tier) => new MagicEntry { Id = id, NameJa = ja, NameEn = en, Element = el, Tier = tier, Icon = MagicUiKit.Glyph(el, tier),
                IsAttack = el != ElementLook.Heal && el != ElementLook.Summon && el != ElementLook.Utility, Kind = el == ElementLook.Summon || el == ElementLook.Utility ? "Scroll" : "Staff" };
            _all = new List<MagicEntry>
            {
                M("s_fire_bolt", "炎の矢", "Fire Bolt", ElementLook.Fire, 1),
                M("s_fire_ball", "火球", "Fireball", ElementLook.Fire, 3),
                M("s_fire_meteor", "流星", "Meteor", ElementLook.Fire, 6),
                M("s_frost_shard", "氷の礫", "Frost Shard", ElementLook.Frost, 2),
                M("s_frost_lance", "氷の槍", "Ice Lance", ElementLook.Frost, 4),
                M("s_light_spark", "火花", "Spark", ElementLook.Lightning, 1),
                M("s_light_chain", "連なる雷", "Chain Lightning", ElementLook.Lightning, 5),
                M("s_poison_cloud", "毒の霧", "Poison Cloud", ElementLook.Poison, 1),
                M("s_poison_spit", "毒の飛沫", "Venom Spit", ElementLook.Poison, 3),
                M("s_spirit_bolt", "霊の矢", "Spirit Bolt", ElementLook.Spirit, 4),
                M("s_heal", "癒し", "Heal", ElementLook.Heal, 1),
                M("s_heal_ring", "癒しの輪", "Healing Circle", ElementLook.Heal, 4),
                M("s_sum_skel", "骸骨の兵", "Skeleton", ElementLook.Summon, 2),
                M("s_sum_troll", "トロルの影", "Troll", ElementLook.Summon, 3),
                M("s_util_light", "灯り", "Light", ElementLook.Utility, 1),
                M("s_util_recall", "帰還", "Recall", ElementLook.Utility, 5),
            };
            foreach (MagicEntry e in _all) e.SampleCost = e.Id == "s_sum_skel" ? 1 : e.Id == "s_sum_troll" ? 16 : 0;
            return _all;
        }

        internal static List<MagicEntry> Learned() => All();

        /// <summary>見本の習得点（導線の頁: 草原と黒い森は習得済み・沼は途中・その先は 0）。</summary>
        internal static float Points(string id)
        {
            MagicEntry e = All().FirstOrDefault(x => x.Id == id);
            if (e == null) return 0f;
            return e.Tier <= 2 ? 200f : e.Tier == 3 ? 72f : 0f;
        }
    }
}
