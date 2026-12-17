using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 魔法の火力の帯（2026-11-27 作者「全魔法が取得される段に合う火力になっているかも設定してね。」）。
    ///
    /// ・全部の魔法（杖の主攻撃・杖の副次の呪文 #2・巻物）について、取得の段（MagicSpells の段階）と「1回の詠唱ぶんの火力」を、
    ///   品のダメージ（最大まで強化）× 攻撃の倍率 × 弾の数 ＋ 弾の側が持つダメージ（当たって出る子の弾・爆発・呼び出す弾）から数える。
    /// ・段の天井（MagicCeiling.CapOf＝同じ段の近接の最大）に対して、帯 [BandLow, BandHigh]（範囲の魔法は AoeCut を掛けた帯）に入るよう、
    ///   魔法ごとに1つの割合を決める。超えたら縮め、弱すぎたら上げる（MaxRaise 倍まで）。
    /// ・割合は、品の側（ItemData.GetDamage の後置き＝MagicCeiling）と、弾の側（Projectile・Aoe の Setup の後置き）の両方に掛ける。
    ///   弾の側は「起動のときに読んだ元の値 × 割合」を入れ直すので、MagicPlugin が cfg とスキルから毎回 prefab に書き込む値（遺産の杖）は残らない。
    /// ・杖の副次攻撃（#2）と仮の品（別の杖で撃つ・副次の呪文）は、Attack.ModifyDamage の前置きで「その呪文の割合 ÷ 品に掛けた割合」を掛け直す。
    ///
    /// 統合（Everheim が最後に決める・docs/knowledge/仕組み/ の統合の表）:
    ///   ・MagicPlugin の Attack.Start の後置きは、13本の杖の攻撃の倍率を 1＋元素魔法のスキル（最大 ×2）に書き換える（品の SharedData に残る）。
    ///     ゲーム本体のスキルの倍率と二重になるので、Attack.Start の後置き（Last）で prefab の倍率へ戻す。
    ///   ・MagicPlugin の Skills.GetSkillLevel の後置き・ItemData.GetDamage の後置きは MagicModGuard.cs で止める。
    /// </summary>
    internal static class MagicPowerConfig
    {
        public const string Section = "307_MagicPower";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> BandLow;
        public static ConfigEntry<float> BandHigh;
        public static ConfigEntry<float> ScrollShare;
        public static ConfigEntry<float> AoeCut;
        public static ConfigEntry<float> MaxRaise;
        public static ConfigEntry<bool> GuardMods;
        public static ConfigEntry<bool> CastByPower;
        public static ConfigEntry<float> CastExponent;
        public static ConfigEntry<float> CastFloorSeconds;
        public static ConfigEntry<float> CastMaxSeconds;
        public static ConfigEntry<bool> WriteTable;
        public static ConfigEntry<string> Exclude;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "全部の魔法の1回の詠唱ぶんの火力を、取得の段の天井（296_Magic の Caps＝同じ段の近接の最大）に対して BandLow〜BandHigh の帯に合わせる。弾の側が持つダメージにも掛ける。false で 296_Magic の天井だけ（超えた物を縮めるだけ）。");
            // 2026-11-30 作者「技のレベル・ティアで火力をちゃんと変えよう」→ 帯の下 0.7→0.9（上の段の一番弱い魔法が、下の段の一番強い魔法を必ず超える）。
            // 友人とサーバーの cfg に 0.7 が残るので名前を替えた（元は BandLow）
            BandLow = config.Bind(Section, "BandFloor", 0.9f, "帯の下（段の天井の何割）。これより弱い魔法は上げる。");
            ScrollShare = config.Bind(Section, "ScrollShare", 0.7f, "杖に巻物を込めて撃つとき、合計の天井を巻物の段の天井で決める割合（残りは杖の段の天井）。1 で巻物だけ・0 で杖だけ。");
            BandHigh = config.Bind(Section, "BandHigh", 1.0f, "帯の上（段の天井の何割）。これより強い魔法は縮める。");
            AoeCut = config.Bind(Section, "AoeCut", 0.8f, "範囲の魔法（爆発・範囲の弾）の帯に掛ける割合（0.8＝2割引き）。");
            MaxRaise = config.Bind(Section, "MaxRaise", 20f, "弱すぎる魔法を上げる倍率の上限。");
            GuardMods = config.Bind(Section, "GuardMods", true,
                "魔法 mod が Everheim の値を上書き・二重掛けする所を止める（MagicPlugin のスキルの読みの書き換え・スキルによる攻撃の倍率・ホグワーツのベルトの倍率）。");
            CastByPower = config.Bind(Section, "CastByPower", true,
                "攻撃の魔法の詠唱の基本の秒数を、1発の火力で決める（段の天井と同じ1発＝295_MagicCharge の SpellBaseSeconds、強いほど長く・弱いほど短く）。ダメージの無い魔法は今までどおり。");
            CastExponent = config.Bind(Section, "CastExponent", 1f, "1発の火力の割合（段の天井に対して）を何乗して秒数に掛けるか。");
            // 2026-11-30 作者「ための時間が思ったより短い。」→ 下限 1.5→4秒。友人とサーバーの cfg に 1.5 が残るので名前を替えた（元は CastMinSeconds）
            CastFloorSeconds = config.Bind(Section, "CastFloorSeconds", 4f, "攻撃の魔法の詠唱の基本の秒数の下限（スキル0・詠唱の速さの上乗せ無し）。");
            CastMaxSeconds = config.Bind(Section, "CastMaxSeconds", 8f, "火力で決める詠唱の基本の秒数の上限。");
            WriteTable = config.Bind(Section, "WriteTable", true,
                "全部の魔法の表（段・直す前と後の火力・詠唱の秒）を BepInEx/config/Everheim/magic/magic_power.tsv に書く（tools/magic_power_table.py が読む）。");

            Exclude = config.Bind(Section, "Exclude", "Godogtoy4",
                "帯に合わせない品（prefab 名・カンマ区切り）。攻撃の魔法ではない品（投げると何かを呼ぶおもちゃなど）。副次の呪文（#2）も同じ扱い。");

            ServerConfig.Register("mpwOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("mpwLf", () => ServerConfig.Num(BandLow.Value));
            ServerConfig.Register("mpwSs", () => ServerConfig.Num(ScrollShare.Value));
            ServerConfig.Register("mpwHi", () => ServerConfig.Num(BandHigh.Value));
            ServerConfig.Register("mpwAoe", () => ServerConfig.Num(AoeCut.Value));
            ServerConfig.Register("mpwMr", () => ServerConfig.Num(MaxRaise.Value));
            ServerConfig.Register("mpwGd", () => GuardMods.Value ? "1" : "0");
            ServerConfig.Register("mpwCp", () => CastByPower.Value ? "1" : "0");
            ServerConfig.Register("mpwCe", () => ServerConfig.Num(CastExponent.Value));
            ServerConfig.Register("mpwCfl", () => ServerConfig.Num(CastFloorSeconds.Value));   // 前の鍵 mpwCmin は使わない（古いサーバーの 1.5 を受けない）
            ServerConfig.Register("mpwCmax", () => ServerConfig.Num(CastMaxSeconds.Value));
        }

        public static bool On => Enabled != null && MagicConfig.CeilingOn && ServerConfig.GetInt("mpwOn", Enabled.Value ? 1 : 0) == 1;
        public static float LoNow => Mathf.Max(0f, ServerConfig.GetFloat("mpwLf", BandLow.Value));
        public static float ScrollShareNow => Mathf.Clamp01(ServerConfig.GetFloat("mpwSs", ScrollShare != null ? ScrollShare.Value : 0.7f));
        public static float HiNow => Mathf.Max(LoNow, ServerConfig.GetFloat("mpwHi", BandHigh.Value));
        public static float AoeNow => Mathf.Clamp(ServerConfig.GetFloat("mpwAoe", AoeCut.Value), 0.05f, 1f);
        public static float RaiseNow => Mathf.Max(1f, ServerConfig.GetFloat("mpwMr", MaxRaise.Value));
        public static bool GuardOn => GuardMods != null && ServerConfig.GetInt("mpwGd", GuardMods.Value ? 1 : 0) == 1;
        public static bool CastOn => CastByPower != null && ServerConfig.GetInt("mpwCp", CastByPower.Value ? 1 : 0) == 1;
        public static float CastExpNow => Mathf.Clamp(ServerConfig.GetFloat("mpwCe", CastExponent.Value), 0f, 4f);
        public static float CastMinNow => Mathf.Max(0.1f, ServerConfig.GetFloat("mpwCfl", CastFloorSeconds.Value));
        public static float CastMaxNow => Mathf.Max(CastMinNow, ServerConfig.GetFloat("mpwCmax", CastMaxSeconds.Value));
    }

    /// <summary>判断（ゲームの外で試験する。ValueCheck の MagicPowerCheck）。</summary>
    internal static class MagicPowerMath
    {
        /// <summary>
        /// 1回の詠唱ぶんの火力 perCast を、段の天井 cap の帯 [lo, hi]×aoe に入れる割合。帯の中なら 1。上げるのは maxRaise 倍まで。
        /// 火力か天井が 0 以下（ダメージの無い魔法・段階が分からない魔法）は 1。
        /// </summary>
        internal static float BandFactor(float perCast, float cap, float lo, float hi, float aoe, float maxRaise)
        {
            if (perCast <= 0f || cap <= 0f) return 1f;
            float a = Mathf.Clamp(aoe, 0.05f, 1f);
            float top = Mathf.Max(lo, hi) * cap * a, bottom = Mathf.Min(lo, hi) * cap * a;
            if (perCast > top) return top / perCast;
            if (perCast < bottom) return Mathf.Min(Mathf.Max(1f, maxRaise), bottom / perCast);
            return 1f;
        }

        /// <summary>
        /// 杖＋巻物の合計の天井。巻物の段の天井 share 割 ＋ 杖の段の天井の残り。巻物だけの火力（帯の中）は下回らない。どちらかの段が分からなければ分かる方。
        /// 2026-11-30 作者「技のレベル・ティアで火力をちゃんと変えよう」。前は「高い方の段の天井」で、自分の段の杖なら 1つ下の段の巻物でも同じ火力だった（平地の杖で III・IV・V が全部 128）。
        /// </summary>
        internal static float PairCap(float scrollCap, float staffCap, float scrollDamage, float share)
        {
            if (scrollCap <= 0f) return Mathf.Max(0f, staffCap);
            if (staffCap <= 0f) return scrollCap;
            float s = Mathf.Clamp01(share);
            return Mathf.Max(scrollCap * s + staffCap * (1f - s), Mathf.Min(scrollDamage, scrollCap));
        }

        /// <summary>
        /// 詠唱の基本の秒数（スキル0・詠唱の速さの上乗せ無し）。ratio＝帯に合わせた後の1発の火力 ÷ 段の天井。
        /// ratio 1 で baseSecs（4秒）、高いほど長く・低いほど短く（単調）。[min, max] に収める。ratio が 0 以下なら baseSecs。
        /// </summary>
        internal static float PowerSeconds(float ratio, float baseSecs, float exponent, float min, float max)
        {
            float b = Mathf.Max(0.05f, baseSecs);
            if (ratio <= 0f) return b;
            float lo = Mathf.Max(0.05f, Mathf.Min(min, max)), hi = Mathf.Max(min, max);
            return Mathf.Clamp(b * Mathf.Pow(ratio, Mathf.Max(0f, exponent)), lo, hi);
        }
    }

    /// <summary>魔法1つの火力の見積もり（表の1行）。</summary>
    internal sealed class MagicPowerRow
    {
        public string Id, Tier, Kind, Mod, Note = "";
        public float Cap, ItemHit, ChildHit, SingleBefore, PerCastBefore, Factor = 1f, Seconds;
        public int Shots = 1;
        public bool Aoe, Attack;
    }

    internal static class MagicPower
    {
        private struct ChildOrig { public HitData.DamageTypes Damage, PerLevel; public bool IsAoe; }

        // 弾の側の元の値（起動して最初に読んだ値。MagicPlugin が後から prefab に書いても上書きしない）
        private static readonly Dictionary<string, ChildOrig> ChildOrigs = new Dictionary<string, ChildOrig>(StringComparer.Ordinal);
        // 弾の側の prefab 名 → 掛ける割合（2つの魔法が同じ子を使うときは小さい方）
        private static readonly Dictionary<string, float> ChildFactor = new Dictionary<string, float>(StringComparer.Ordinal);
        // 魔法の ID → 割合・表の行
        private static readonly Dictionary<string, MagicPowerRow> Rows = new Dictionary<string, MagicPowerRow>(StringComparer.Ordinal);
        // 杖の prefab 名 → 主攻撃の攻撃の倍率（prefab の元の値。MagicPlugin が品の SharedData に書いても戻す先）
        private static readonly Dictionary<string, float> PrimaryMult = new Dictionary<string, float>(StringComparer.Ordinal);
        private static string _sig;
        private static float _next;
        private static string _lastTable;

        internal static IEnumerable<MagicPowerRow> AllRows() { Ensure(); return Rows.Values; }

        internal static void Ensure()
        {
            if (MagicConfig.Enabled == null || MagicPowerConfig.Enabled == null || ObjectDB.instance == null) return;
            if (Time.realtimeSinceStartup < _next && _sig != null) return;
            _next = Time.realtimeSinceStartup + 2f;
            IReadOnlyList<MagicSpellInfo> all = MagicSpells.All();
            // 段階（AutoCaps が ZNetScene.Update で後から決める）と品のダメージ（AutoCaps・サーバーの cfg の受信で変わる）が変わったら作り直す
            int known = 0; float dsum = 0f;
            foreach (MagicSpellInfo i in all)
            {
                if (MagicSpells.TierIndex(i.Tier) >= 0) known++;
                MagicSpell ms = MagicSpells.Find(i.Id);
                if (ms?.Shared != null) dsum += MagicCeiling.MaxTotal(ms.Shared);
            }
            string sig = all.Count + "|" + known + "|" + dsum.ToString("0.#", CultureInfo.InvariantCulture) + "|" + MagicConfig.CapsNow + "|" + MagicConfig.TiersNow + "|" + MagicPowerConfig.LoNow + "|" + MagicPowerConfig.HiNow + "|" +
                         MagicPowerConfig.AoeNow + "|" + MagicPowerConfig.RaiseNow + "|" + (MagicPowerConfig.On ? 1 : 0);
            if (sig == _sig)
            {
                if (!_settled && _builtAt > 0f && Time.realtimeSinceStartup - _builtAt > 15f)
                {
                    _settled = true;
                    Plugin.Log.LogInfo($"[Everheim/魔法の火力] MAGICPOWER_SETTLED rows={Rows.Count} unknown={_unknown}（表が15秒変わらなかった）");
                }
                return;
            }
            _sig = sig;
            _builtAt = Time.realtimeSinceStartup;
            _settled = false;
            Build(all);
        }

        private static float _builtAt;
        private static bool _settled;
        private static int _unknown;

        private static void Build(IReadOnlyList<MagicSpellInfo> all)
        {
            Rows.Clear();
            ChildFactor.Clear();
            bool on = MagicPowerConfig.On;
            foreach (MagicSpellInfo info in all)
            {
                MagicSpell s = MagicSpells.Find(info.Id);
                if (s == null || s.Shared == null) continue;
                try
                {
                    MagicPowerRow row = Measure(s, out List<string> children);
                    if (row.Attack && on)
                    {
                        float aoe = row.Aoe ? MagicPowerConfig.AoeNow : 1f;
                        row.Factor = MagicPowerMath.BandFactor(row.PerCastBefore, row.Cap, MagicPowerConfig.LoNow, MagicPowerConfig.HiNow, aoe, MagicPowerConfig.RaiseNow);
                    }
                    Rows[info.Id] = row;
                    foreach (string c in children)
                        ChildFactor[c] = ChildFactor.TryGetValue(c, out float old) ? Mathf.Min(old, row.Factor) : row.Factor;
                }
                catch (Exception e) { FirstN.Log("mpw_measure", 5, $"[Everheim/魔法の火力] {info.Id} の見積もりで落ちた（この魔法は元のまま）: {e.Message}"); }
            }
            foreach (MagicPowerRow r in Rows.Values) r.Seconds = BaseSecondsOfRow(r);
            int raised = 0, cut = 0, unknown = 0;
            foreach (MagicPowerRow r in Rows.Values)
            {
                if (!r.Attack) continue;
                if (r.Cap <= 0f) unknown++;
                else if (r.Factor > 1.0001f) raised++;
                else if (r.Factor < 0.9999f) cut++;
            }
            _unknown = unknown;
            Plugin.Log.LogInfo($"[Everheim/魔法の火力] MAGICPOWER_BUILT 魔法 {Rows.Count}・攻撃 {CountAttack()}・上げた {raised}・縮めた {cut}・段階不明 {unknown}・弾の側 {ChildFactor.Count}・帯 {MagicPowerConfig.LoNow:0.##}〜{MagicPowerConfig.HiNow:0.##}（範囲 ×{MagicPowerConfig.AoeNow:0.##}）{(on ? "" : "・帯は切ってある")}");
            WriteTable();
        }

        private static int CountAttack() { int n = 0; foreach (MagicPowerRow r in Rows.Values) if (r.Attack) n++; return n; }

        private static string ModOf(string id)
        {
            if (id.StartsWith("BMP_", StringComparison.Ordinal)) return "MagicPlugin";
            if (id.StartsWith("BMR_", StringComparison.Ordinal)) return "MagicRevamp";
            if (id.StartsWith("RDM_", StringComparison.Ordinal)) return "Vikings Magic";
            if (id.Contains("_TW")) return "Wizardry";
            if (id.StartsWith("Staff", StringComparison.Ordinal)) return "バニラ";
            return "その他";
        }

        /// <summary>魔法1つの火力を見積もる（最大まで強化・スキル0の倍率の前）。children＝弾の側のダメージを持つ prefab 名。</summary>
        private static MagicPowerRow Measure(MagicSpell s, out List<string> children)
        {
            children = new List<string>();
            ItemDrop.ItemData.SharedData sh = s.Shared;
            Attack atk = s.Secondary ? sh.m_secondaryAttack : sh.m_attack;
            string baseId = s.Secondary ? s.Prefab.name : s.Info.Id;
            var row = new MagicPowerRow { Id = s.Info.Id, Tier = MagicSpells.TierIndex(s.Info.Tier) >= 0 ? s.Info.Tier : "不明", Mod = ModOf(baseId) };
            row.Cap = MagicCeiling.CapOf(MagicSpells.TierIndex(s.Info.Tier) >= 0 ? s.Info.Tier : null);
            if (!s.Secondary && atk != null && !PrimaryMult.ContainsKey(baseId)) PrimaryMult[baseId] = atk.m_damageMultiplier;
            float mult = atk == null ? 1f : (s.Secondary ? atk.m_damageMultiplier : PrimaryMult.TryGetValue(baseId, out float pm) ? pm : atk.m_damageMultiplier);
            int q = Math.Max(1, sh.m_maxQuality);
            float item = MagicCeiling.MaxTotal(sh) * Mathf.Max(0f, mult);
            row.Shots = 1;
            float childPerShot = 0f, childOne = 0f;
            bool aoe = false, loop = false;
            if (atk != null)
            {
                loop = atk.m_loopingAttack;
                if (atk.m_attackType == Attack.AttackType.Projectile)
                {
                    // 押しっぱなしで撃ち続ける攻撃（m_loopingAttack・弾の回数 999 など）は「1秒ぶん」で数える（近接の1振り≒1秒と比べる）
                    int bursts = loop ? Mathf.Max(1, Mathf.RoundToInt(atk.m_burstInterval > 0.01f ? 1f / atk.m_burstInterval : 1f)) : Math.Max(1, atk.m_projectileBursts);
                    row.Shots = Math.Max(1, atk.m_projectiles) * bursts;
                }
                GameObject proj = atk.m_attackProjectile;
                if (proj != null)
                {
                    Projectile p = proj.GetComponentInChildren<Projectile>(true);
                    Aoe a0 = proj.GetComponentInChildren<Aoe>(true);
                    if (p != null && p.m_aoe > 0f) aoe = true;
                    if (p != null && p.m_spawnOnHit != null && p.m_onlySpawnedProjectilesDealDamage)
                    {
                        // 当たった弾は 0 にされ、出した子が攻撃のダメージを受け継ぐ（分けるなら等分・分けないなら子の数だけ）
                        item = p.m_projectilesInheritHitData ? item * (p.m_divideDamageBetweenProjectiles ? 1f : Math.Max(1, p.m_spawnCount)) : 0f;
                    }
                    if (p == null && a0 != null && !a0.m_useAttackSettings)
                    {
                        // 攻撃の弾そのものが自分のダメージで当たる範囲（Vikings Magic の副次のノヴァなど）
                        item = 0f;
                        float d = Record(proj, a0, null, q, children);
                        childPerShot += d; childOne += d; aoe = true;
                    }
                    var seen = new HashSet<GameObject>();
                    Walk(proj, 0, 1f, q, false, children, seen, ref childPerShot, ref childOne, ref aoe);
                }
            }
            row.ItemHit = item;
            row.ChildHit = childOne;
            row.Aoe = aoe;
            row.SingleBefore = item + childOne;
            row.PerCastBefore = (item + childPerShot) * row.Shots;
            row.Attack = row.PerCastBefore > 0f && !s.IsSummon && !Excluded(baseId);
            row.Kind = !row.Attack ? (s.IsSummon ? "召喚" : Excluded(baseId) ? "対象外" : "ダメージ無し") : loop ? $"持続（1秒ぶん×{row.Shots}）" : row.Shots > 1 ? $"連射×{row.Shots}" : "単発";
            if (aoe && row.Attack) row.Kind += "・範囲";
            return row;
        }

        private static bool Excluded(string id)
        {
            string raw = MagicPowerConfig.Exclude != null ? MagicPowerConfig.Exclude.Value : "";
            foreach (string part in raw.Split(','))
                if (part.Trim() == id) return true;
            return false;
        }

        private static float Record(GameObject go, Aoe a, Projectile p, int q, List<string> children)
        {
            string name = go.name;
            if (!ChildOrigs.TryGetValue(name, out ChildOrig o))
            {
                o = a != null ? new ChildOrig { Damage = a.m_damage, PerLevel = a.m_damagePerLevel, IsAoe = true }
                              : new ChildOrig { Damage = p.m_damage, IsAoe = false };
                ChildOrigs[name] = o;
            }
            float d = MagicSpells.DmgSum(o.Damage) + (o.IsAoe ? MagicSpells.DmgSum(o.PerLevel) * Math.Max(0, q - 1) : 0f);
            if (d > 0f && !children.Contains(name)) children.Add(name);
            return d;
        }

        /// <summary>当たって出る子（Projectile.m_spawnOnHit・m_randomSpawnOnHit・SpawnAbility の m_spawnPrefab）をたどる（深さ3まで）。</summary>
        private static void Walk(GameObject go, int depth, float count, int q, bool inherits, List<string> children, HashSet<GameObject> seen,
                                 ref float perShot, ref float one, ref bool aoe)
        {
            if (go == null || depth > 3 || !seen.Add(go)) return;
            Projectile p = go.GetComponentInChildren<Projectile>(true);
            Aoe a = go.GetComponentInChildren<Aoe>(true);
            if (depth > 0 && !inherits)
            {
                float d = 0f;
                if (a != null) { d = Record(go, a, null, q, children); if (d > 0f) aoe = true; }
                else if (p != null && !(p.m_spawnOnHit != null && p.m_onlySpawnedProjectilesDealDamage)) { d = Record(go, null, p, 1, children); if (p.m_aoe > 0f && d > 0f) aoe = true; }
                perShot += d * count;
                one += d;
            }
            if (p != null)
            {
                if (p.m_spawnOnHit != null)
                    Walk(p.m_spawnOnHit, depth + 1, count * Math.Max(1, p.m_spawnCount), q, p.m_projectilesInheritHitData, children, seen, ref perShot, ref one, ref aoe);
                if (p.m_randomSpawnOnHit != null && p.m_randomSpawnOnHit.Count > 0)
                {
                    float each = p.m_oneOfEachRandomSpawn ? 1f : Math.Max(1, p.m_randomSpawnOnHitCount) / (float)p.m_randomSpawnOnHit.Count;
                    foreach (GameObject r in p.m_randomSpawnOnHit) Walk(r, depth + 1, count * each, 1, false, children, seen, ref perShot, ref one, ref aoe);
                }
            }
            SpawnAbility sa = go.GetComponentInChildren<SpawnAbility>(true);
            if (sa != null && sa.m_spawnPrefab != null && sa.m_spawnPrefab.Length > 0)
            {
                float n = (Math.Max(1, sa.m_minToSpawn) + Math.Max(1, sa.m_maxToSpawn)) * 0.5f / sa.m_spawnPrefab.Length;
                foreach (GameObject sp in sa.m_spawnPrefab)
                {
                    if (sp == null || sp.GetComponent<Character>() != null) continue;   // 生き物を呼ぶのは召喚（攻撃は元のまま・V-591追記）
                    Walk(sp, depth + 1, count * n, 1, false, children, seen, ref perShot, ref one, ref aoe);
                }
            }
        }

        // ======================= 使う所 =======================

        /// <summary>品のダメージに掛ける割合（その品が撃つ魔法の割合）。分からなければ false（MagicCeiling の天井に任せる）。</summary>
        internal static bool TryItemFactor(ItemDrop.ItemData item, out float f)
        {
            f = 1f;
            if (!MagicPowerConfig.On || item == null) return false;
            Ensure();
            MagicSpell s = MagicCast.SpellOfVirtual(item) ?? MagicSpells.OfItem(item);
            if (s == null || !Rows.TryGetValue(s.Info.Id, out MagicPowerRow r) || !r.Attack || r.Cap <= 0f) return false;
            f = r.Factor;
            return true;
        }

        /// <summary>検証用: 帯に合わせた後の1回の火力と、段の天井（帯に合わせない魔法は false）。</summary>
        internal static bool TryAfter(string id, out float after, out float cap)
        {
            after = cap = 0f;
            if (!MagicPowerConfig.On || string.IsNullOrEmpty(id)) return false;
            Ensure();
            if (!Rows.TryGetValue(id, out MagicPowerRow r) || !r.Attack || r.Cap <= 0f) return false;
            after = r.PerCastBefore * r.Factor; cap = r.Cap;
            return true;
        }

        internal static float FactorOfId(string id)
        {
            if (string.IsNullOrEmpty(id)) return 1f;
            Ensure();
            return Rows.TryGetValue(id, out MagicPowerRow r) ? r.Factor : 1f;
        }

        /// <summary>火力で決めた詠唱の基本の秒数（スキル0・詠唱の速さ1）。ダメージの無い魔法・段階が分からない魔法は false。</summary>
        internal static bool TryBaseSeconds(string id, out float secs)
        {
            secs = 0f;
            // 主スイッチ（Enabled）を切ったら、詠唱の秒も前の決め方に戻す（切ったのに生の火力で最長8秒に延びていた・2026-11-27 検証役の指摘）
            if (!MagicPowerConfig.On || !MagicPowerConfig.CastOn || string.IsNullOrEmpty(id) || MagicChargeConfig.SpellBaseSeconds == null) return false;
            Ensure();
            if (!Rows.TryGetValue(id, out MagicPowerRow r) || !r.Attack || r.Cap <= 0f) return false;
            secs = BaseSecondsOfRow(r);
            return true;
        }

        /// <summary>この魔法は威力の数値を持つか（帯に合わせない品・段階が分からない品も含む。召喚は含まない）。</summary>
        internal static bool HasDamage(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            Ensure();
            return Rows.TryGetValue(id, out MagicPowerRow r) && r.PerCastBefore > 0f && r.Kind != "召喚";
        }

        private static float BaseSecondsOfRow(MagicPowerRow r)
        {
            float b = MagicChargeConfig.SpellBaseSeconds != null ? MagicChargeConfig.SpellBaseSeconds.Value : 4f;
            if (!r.Attack || r.Cap <= 0f) return b;
            return MagicPowerMath.PowerSeconds(r.SingleBefore * r.Factor / r.Cap, b, MagicPowerConfig.CastExpNow, MagicPowerConfig.CastMinNow, MagicPowerConfig.CastMaxNow);
        }

        /// <summary>弾の Setup に渡された武器が魔法の物か（武器が分からないときは今までどおり通す）。</summary>
        internal static bool MagicWeapon(ItemDrop.ItemData item)
            => item == null || item.m_shared == null || MagicTuning.IsMagic(item) || MagicSpells.IsStaffShared(item.m_shared);

        /// <summary>弾の側の prefab を Setup したとき: 元の値 × 割合を入れ直す（プレイヤーの弾で、攻撃のダメージを受け継がない物だけ）。</summary>
        internal static bool ChildDamage(GameObject go, out HitData.DamageTypes dmg, out HitData.DamageTypes perLevel, out bool isAoe)
        {
            dmg = default; perLevel = default; isAoe = false;
            if (!MagicPowerConfig.On || go == null || ChildFactor.Count == 0) return false;
            // 記録は prefab の根の名前。部品（Projectile・Aoe）が子の GameObject に付いている prefab もあるので、親へたどって引く（2026-11-27 検証役の指摘）
            float f = 1f; ChildOrig o = default; bool found = false;
            for (Transform t = go.transform; t != null && !found; t = t.parent)
            {
                string name = Utils.GetPrefabName(t.gameObject);
                found = ChildFactor.TryGetValue(name, out f) && ChildOrigs.TryGetValue(name, out o);
            }
            if (!found) return false;
            dmg = MagicCeiling.Scale(o.Damage, f);
            perLevel = MagicCeiling.Scale(o.PerLevel, f);
            isAoe = o.IsAoe;
            return true;
        }

        internal static bool PrimaryMultOf(ItemDrop.ItemData item, out float mult)
        {
            mult = 1f;
            if (item == null || item.m_dropPrefab == null) return false;
            return PrimaryMult.TryGetValue(item.m_dropPrefab.name, out mult);
        }

        // ======================= 表 =======================

        private static void WriteTable()
        {
            if (MagicPowerConfig.WriteTable == null || !MagicPowerConfig.WriteTable.Value) return;
            try
            {
                var sb = new StringBuilder();
                sb.Append("id\tname\tmod\ttier\tcap\tkind\tshots\taoe\titem_hit\tchild_hit\tsingle_before\tpercast_before\tfactor\tsingle_after\tpercast_after\tratio_after\tbase_seconds\n");
                var list = new List<MagicPowerRow>(Rows.Values);
                list.Sort((a, b) => MagicSpells.TierIndex(a.Tier) != MagicSpells.TierIndex(b.Tier) ? MagicSpells.TierIndex(a.Tier).CompareTo(MagicSpells.TierIndex(b.Tier)) : string.CompareOrdinal(a.Id, b.Id));
                foreach (MagicPowerRow r in list)
                {
                    string name = MagicSpells.Get(r.Id)?.Name ?? r.Id;
                    float after = r.PerCastBefore * r.Factor;
                    sb.Append(r.Id).Append('\t').Append(name.Replace('\t', ' ')).Append('\t').Append(r.Mod).Append('\t').Append(r.Tier).Append('\t')
                      .Append(F(r.Cap)).Append('\t').Append(r.Kind).Append('\t').Append(r.Shots).Append('\t').Append(r.Aoe ? 1 : 0).Append('\t')
                      .Append(F(r.ItemHit)).Append('\t').Append(F(r.ChildHit)).Append('\t').Append(F(r.SingleBefore)).Append('\t').Append(F(r.PerCastBefore)).Append('\t')
                      .Append(r.Factor.ToString("0.####", CultureInfo.InvariantCulture)).Append('\t').Append(F(r.SingleBefore * r.Factor)).Append('\t').Append(F(after)).Append('\t')
                      .Append(r.Cap > 0f ? (after / r.Cap).ToString("0.###", CultureInfo.InvariantCulture) : "").Append('\t').Append(r.Seconds.ToString("0.##", CultureInfo.InvariantCulture)).Append('\n');
                }
                string text = sb.ToString();
                if (text == _lastTable) return;
                _lastTable = text;
                string dir = Path.Combine(Paths.ConfigPath, "Everheim", "magic");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "magic_power.tsv"), text, new UTF8Encoding(false));
                Plugin.Log.LogInfo($"[Everheim/魔法の火力] MAGICPOWER_TABLE {list.Count} 行を {Path.Combine(dir, "magic_power.tsv")} に書いた");
            }
            catch (Exception e) { FirstN.Log("mpw_table", 3, $"[Everheim/魔法の火力] 表を書けなかった: {e.Message}"); }
        }

        private static string F(float v) => v.ToString("0.#", CultureInfo.InvariantCulture);
    }

    /// <summary>世界が読み込まれたら1回見積もる（専用サーバーでも表を書く。弾の側の元の値を、MagicPlugin が書き込む前に読む）。</summary>
    [HarmonyPatch(typeof(ZoneSystem), "Start")]
    public static class MagicPower_ZoneSystem_Start
    {
        private static void Postfix()
        {
            try { MagicPower.Ensure(); }
            catch (Exception e) { FirstN.Log("mpw_start", 3, $"[Everheim/魔法の火力] 見積もりで落ちた: {e.Message}"); }
        }
    }

    /// <summary>段階と品のダメージは AutoCaps が ZNetScene.Update で後から決める。2秒おきに見直す（変わらなければ合図を比べるだけ）。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class MagicPower_ZNetScene_Update
    {
        private static void Postfix()
        {
            try { MagicPower.Ensure(); }
            catch (Exception e) { FirstN.Log("mpw_upd", 3, $"[Everheim/魔法の火力] 見直しで落ちた: {e.Message}"); }
        }
    }

    /// <summary>弾の側のダメージ（当たって出る子の弾・爆発）を、起動のときの元の値 × 魔法の割合にする。Vikings Magic の状態の効果の上乗せ（Normal）より先。</summary>
    [HarmonyPatch(typeof(Projectile), nameof(Projectile.Setup))]
    public static class MagicPower_Projectile_Setup
    {
        [HarmonyPriority(Priority.First)]
        private static void Postfix(Projectile __instance, Character owner, HitData hitData, ItemDrop.ItemData item)
        {
            try
            {
                if (hitData != null || owner == null || !owner.IsPlayer()) return;
                if (!MagicPower.MagicWeapon(item)) return;   // 魔法でない武器（爆弾など）が同じ弾を使っても触らない
                if (!MagicPower.ChildDamage(__instance.gameObject, out HitData.DamageTypes d, out _, out bool isAoe) || isAoe) return;
                if (__instance.m_spawnOnHit != null && __instance.m_onlySpawnedProjectilesDealDamage) return;
                __instance.m_damage = d;
                FirstN.Log("mpw_child_p", 3, $"[Everheim/魔法の火力] MAGICPOWER_CHILD 弾 {Utils.GetPrefabName(__instance.gameObject)} → {MagicConfig.N(MagicSpells.DmgSum(d))}");
            }
            catch (Exception e) { FirstN.Log("mpw_child_p_err", 3, $"[Everheim/魔法の火力] 弾の側で落ちた（元の値のまま）: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Aoe), nameof(Aoe.Setup))]
    public static class MagicPower_Aoe_Setup
    {
        [HarmonyPriority(Priority.First)]
        private static void Postfix(Aoe __instance, Character owner, HitData hitData, ItemDrop.ItemData item)
        {
            try
            {
                if (owner == null || !owner.IsPlayer()) return;
                if (!MagicPower.MagicWeapon(item)) return;   // 魔法でない武器（爆弾など）が同じ範囲を使っても触らない
                if (hitData != null && __instance.m_useAttackSettings) return;   // 攻撃のダメージを受け継いだ（品の側で合わせてある）
                if (!MagicPower.ChildDamage(__instance.gameObject, out HitData.DamageTypes d, out HitData.DamageTypes pl, out bool isAoe) || !isAoe) return;
                __instance.m_damage = d;
                __instance.m_damagePerLevel = pl;
                FirstN.Log("mpw_child_a", 3, $"[Everheim/魔法の火力] MAGICPOWER_CHILD 範囲 {Utils.GetPrefabName(__instance.gameObject)} → {MagicConfig.N(MagicSpells.DmgSum(d))}");
            }
            catch (Exception e) { FirstN.Log("mpw_child_a_err", 3, $"[Everheim/魔法の火力] 範囲の側で落ちた（元の値のまま）: {e.Message}"); }
        }
    }

    /// <summary>
    /// 杖の副次攻撃（#2）と仮の品: 品に掛けた割合（主攻撃の割合）を、いま撃つ呪文の割合へ掛け直す。
    /// 巻物を込めて撃つとき（杖＋巻物）は品と巻物にそれぞれ掛けてあるので触らない。
    /// </summary>
    [HarmonyPatch(typeof(Attack), "ModifyDamage")]
    public static class MagicPower_Attack_ModifyDamage
    {
        private static readonly AccessTools.FieldRef<Humanoid, bool> IsSecondary = AccessTools.FieldRefAccess<Humanoid, bool>("m_currentAttackIsSecondary");

        private static void Prefix(Attack __instance, HitData hitData)
        {
            try
            {
                if (hitData == null || !MagicPowerConfig.On) return;
                if (!(MagicCast.AttackCharacter.GetValue(__instance) is Player p)) return;
                ItemDrop.ItemData weapon = MagicCast.AttackWeapon.GetValue(__instance) as ItemDrop.ItemData;
                if (weapon == null || !MagicSpells.IsStaffShared(weapon.m_shared)) return;
                ItemDrop.ItemData ammo = MagicCast.AttackAmmo.GetValue(__instance) as ItemDrop.ItemData;
                if (ammo != null && MagicSpells.IsScrollShared(ammo.m_shared)) return;
                if (MagicCast.IsVirtual(weapon) || !IsSecondary(p)) return;   // 仮の品はその呪文の割合で GetDamage が掛けてある
                if (!MagicPower.TryItemFactor(weapon, out float applied) || applied <= 0f) return;
                MagicSpell main = MagicSpells.OfItem(weapon);
                if (main == null) return;
                MagicSpell sec = MagicSpells.Find(main.Info.Id + MagicNames.SecSuffix);
                if (sec == null) return;
                float want = MagicPower.FactorOfId(sec.Info.Id);
                float r = want / applied;
                if (Mathf.Abs(r - 1f) > 1e-4f) hitData.m_damage = MagicCeiling.Scale(hitData.m_damage, r);
            }
            catch (Exception e) { FirstN.Log("mpw_sec_err", 3, $"[Everheim/魔法の火力] 副次攻撃の掛け直しで落ちた（そのまま撃つ）: {e.Message}"); }
        }
    }

    /// <summary>
    /// MagicPlugin の Attack.Start の後置きが書き換えた攻撃の倍率（1＋元素魔法のスキル）を、prefab の値へ戻す。
    /// 品の SharedData に残るので、次の攻撃の写しにも効いていた（ゲーム本体のスキルの倍率と二重）。
    /// </summary>
    [HarmonyPatch(typeof(Attack), nameof(Attack.Start))]
    public static class MagicPower_Attack_Start
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Attack __instance)
        {
            try
            {
                if (!MagicPowerConfig.GuardOn) return;
                if (!(MagicCast.AttackCharacter.GetValue(__instance) is Player)) return;
                ItemDrop.ItemData weapon = MagicCast.AttackWeapon.GetValue(__instance) as ItemDrop.ItemData;
                if (weapon == null || weapon.m_shared == null || weapon.m_shared.m_attack == null || !MagicSpells.IsStaffShared(weapon.m_shared)) return;
                MagicPower.Ensure();
                if (!MagicPower.PrimaryMultOf(weapon, out float orig)) return;
                Attack prim = weapon.m_shared.m_attack;
                bool isPrimary = __instance.m_attackAnimation == prim.m_attackAnimation && __instance.m_attackProjectile == prim.m_attackProjectile;
                float was = prim.m_damageMultiplier;
                bool tampered = Mathf.Abs(was - orig) > 1e-4f;
                if (Mathf.Abs(prim.m_damageMultiplier - orig) > 1e-4f)
                {
                    FirstN.Log("mpw_mult", 3, $"[Everheim/魔法の火力] MAGICPOWER_MULT_RESET {(weapon.m_dropPrefab != null ? weapon.m_dropPrefab.name : "?")} の攻撃の倍率 ×{prim.m_damageMultiplier:0.###} を ×{orig:0.###} に戻した（MagicPlugin のスキルの上乗せ）");
                    prim.m_damageMultiplier = orig;
                }
                // 今の攻撃の写しは、書き換えられた倍率から写されていたときだけ戻す（技が写しに掛けた倍率は消さない・2026-11-27 検証役の指摘）
                if (isPrimary && !MagicCast.IsVirtual(weapon) && tampered && Mathf.Abs(__instance.m_damageMultiplier - was) <= 1e-4f) __instance.m_damageMultiplier = orig;
            }
            catch (Exception e) { FirstN.Log("mpw_mult_err", 3, $"[Everheim/魔法の火力] 攻撃の倍率を戻す所で落ちた: {e.Message}"); }
        }
    }
}
