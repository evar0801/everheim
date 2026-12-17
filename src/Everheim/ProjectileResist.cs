using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 発射物耐性（節 `118_ProjectileResist`・2026-11-18 作者「発射物耐性というステータスを新しく追加しよう」）。
    /// 飛んできた物（矢・弾・投げ物・魔法の弾と、その爆発・範囲）から受けるダメージを割合で減らす。
    ///
    /// 値の出どころは2つで、足してから上限で切る:
    ///   ① メインステータス＝品ごとに決まった値（<see cref="ProjectileResistConfig.MainStats"/>・強化段階ごと）。最初の品は矢除けの指輪（AccessoryRing.cs）。
    ///   ② サブステータス＝EpicLoot の魔法の効果 <c>Everheim_ProjectileResist</c>（patches/Everheim/Everheim_MagicEffects_ProjectileResist.json）。
    ///      便利枠の品にランダムで付く（DaD 式・2026-11-18 作者「ランダムにつくサブステータスみたいな」）。
    ///
    /// 「発射物」の判定はバニラの印 <c>HitData.m_ranged</c>（逆コンパイルで確認: Projectile.OnHit の2か所と Aoe.OnHit が true にする）。
    ///   🔴 Aoe も立てるので、弾の爆発・地面に残る範囲・ボスの範囲攻撃も減る。受けた側からは矢と範囲を見分けられない
    ///      （HitData に出どころは載らず、m_ranged だけがネットワークを越えて届く＝HitData.Serialize の bit 4）。
    /// 減らす場所は受けた本人の端末の <c>Character.RPC_Damage</c> の前置き（ダメージの持ち主の端末で走る）。
    ///   難易度の倍率・ブロック・耐性・鎧より前で掛けるので、バニラの「耐性」と同じ並び（割合で減らしてから鎧で引く）。
    /// </summary>
    internal static class ProjectileResistConfig
    {
        public const string Section = "118_ProjectileResist";
        public const string EnchantId = "Everheim_ProjectileResist";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> MainStats;
        public static ConfigEntry<float> Cap;
        public static ConfigEntry<bool> LogEachHit;

        internal static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "発射物耐性。false なら減らさず、説明欄にも出さない（品と効果の定義は残る）。");
            MainStats = config.Bind(Section, "MainStats", AccessoryRing.PrefabName + ":10,15,20,25",
                "メインステータス。'prefab名:強化1,強化2,…' を ';' で区切る（単位は %）。強化段階が並びより多ければ最後の値。");
            Cap = config.Bind(Section, "Cap", 50f,
                "メインとサブを足した上限（%）。比べる相手: バニラの「耐性あり」は −50%。");
            LogEachHit = config.Bind(Section, "LogEachHit", true,
                "飛んできた物に当たるたびに「元のダメージ・耐性・減らした後」を1行ログに出す（最初の20回だけ）。");
            MainStats.SettingChanged += (s, e) => ProjectileResist.ResetTable();
        }

        public static bool IsOn() => Enabled != null && Enabled.Value;
    }

    internal static class ProjectileResist
    {
        internal const string Tag = "[Everheim/発射物耐性]";

        private static Dictionary<string, float[]> _table;
        private static MethodInfo _getTotal;   // EpicLoot.API.GetTotalActiveMagicEffectValue(Player, ItemData, string, float)
        private static bool _resolved;
        private static readonly MethodInfo AddWordMethod = AccessTools.Method(typeof(Localization), "AddWord");

        internal static void ResetTable() => _table = null;

        /// <summary>'名前:10,15;名前:…' を読む。読めない値は飛ばす。</summary>
        internal static Dictionary<string, float[]> Parse(string s)
        {
            var map = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(s)) return map;
            foreach (string part in s.Split(';'))
            {
                int at = part.IndexOf(':');
                if (at <= 0) continue;
                string name = part.Substring(0, at).Trim();
                var vals = new List<float>();
                foreach (string v in part.Substring(at + 1).Split(','))
                {
                    float f;
                    if (float.TryParse(v.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out f)) vals.Add(f);
                }
                if (name.Length > 0 && vals.Count > 0) map[name] = vals.ToArray();
            }
            return map;
        }

        /// <summary>強化段階 quality（1 始まり）での値。並びが足りなければ最後の値。</summary>
        internal static float ValueAt(float[] vals, int quality)
        {
            if (vals == null || vals.Length == 0) return 0f;
            int i = Mathf.Clamp(quality - 1, 0, vals.Length - 1);
            return vals[i];
        }

        /// <summary>足した耐性（%）を上限で切って、掛ける倍率（0〜1）にする。</summary>
        internal static float Multiplier(float percent, float cap)
        {
            float p = Mathf.Clamp(percent, 0f, Mathf.Max(0f, cap));
            return 1f - p / 100f;
        }

        private static string PrefabNameOf(ItemDrop.ItemData item)
        {
            if (item == null) return "";
            if (item.m_dropPrefab != null) return item.m_dropPrefab.name;
            return "";
        }

        /// <summary>品のメインステータス（%）。品の名前（$鍵）でも引く（m_dropPrefab が空の個体のため）。</summary>
        internal static float MainOf(ItemDrop.ItemData item, int quality)
        {
            if (item == null || item.m_shared == null) return 0f;
            if (_table == null) _table = Parse(ProjectileResistConfig.MainStats != null ? ProjectileResistConfig.MainStats.Value : "");
            float[] vals;
            string pf = PrefabNameOf(item);
            if (pf.Length > 0 && _table.TryGetValue(pf, out vals)) return ValueAt(vals, quality);
            if (item.m_shared.m_name == AccessoryRing.NameToken && _table.TryGetValue(AccessoryRing.PrefabName, out vals))
                return ValueAt(vals, quality);
            return 0f;
        }

        private static void Resolve()
        {
            if (_resolved) return;
            _resolved = true;
            BepInEx.PluginInfo info;
            if (!Chainloader.PluginInfos.TryGetValue(GuaranteedEnchant.EpicLootGuid, out info) || info == null || info.Instance == null)
            {
                Plugin.Log.LogInfo($"{Tag} EpicLoot が無いので、サブステータスは数えない（メインだけ）。");
                return;
            }
            Type api = info.Instance.GetType().Assembly.GetType("EpicLoot.API", false);
            if (api != null)
                _getTotal = api.GetMethod("GetTotalActiveMagicEffectValue", BindingFlags.Public | BindingFlags.Static, null,
                    new[] { typeof(Player), typeof(ItemDrop.ItemData), typeof(string), typeof(float) }, null);
            if (_getTotal == null) Plugin.Log.LogWarning($"{Tag} EpicLoot.API.GetTotalActiveMagicEffectValue が見つからない（サブステータスは数えない）。");
        }

        /// <summary>1つの品のサブステータス（%）。EpicLoot が無ければ 0。</summary>
        internal static float SubOf(ItemDrop.ItemData item)
        {
            Resolve();
            if (_getTotal == null || item == null) return 0f;
            try { return (float)_getTotal.Invoke(null, new object[] { null, item, ProjectileResistConfig.EnchantId, 1f }); }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{Tag} EpicLoot の値の読み取りで落ちた（以後数えない）: {(e.InnerException ?? e).Message}");
                _getTotal = null;
                return 0f;
            }
        }

        /// <summary>装備中の全部の品のメイン＋サブの合計（%・上限で切る前）。</summary>
        internal static float TotalOf(Humanoid h)
        {
            if (h == null) return 0f;
            Inventory inv = h.GetInventory();
            if (inv == null) return 0f;
            float sum = 0f;
            foreach (ItemDrop.ItemData item in inv.GetEquippedItems())
            {
                if (item == null) continue;
                sum += MainOf(item, item.m_quality) + SubOf(item);
            }
            return sum;
        }

        internal static void BeforeDamage(Character c, HitData hit)
        {
            if (!ProjectileResistConfig.IsOn() || hit == null || !hit.m_ranged) return;
            Player p = c as Player;
            if (p == null || p != Player.m_localPlayer) return;
            float total = TotalOf(p);
            if (total <= 0f) return;
            float cap = ProjectileResistConfig.Cap != null ? ProjectileResistConfig.Cap.Value : 50f;
            float mul = Multiplier(total, cap);
            float before = hit.m_damage.GetTotalDamage();
            hit.m_damage.Modify(mul);
            if (ProjectileResistConfig.LogEachHit != null && ProjectileResistConfig.LogEachHit.Value)
                FirstN.Log("projresist_hit", 20,
                    $"{Tag} hit before={before:0.#} resist={Mathf.Min(total, cap):0.#}% after={hit.m_damage.GetTotalDamage():0.#} " +
                    $"attacker={(hit.GetAttacker() != null ? hit.GetAttacker().name : "-")}");
        }

        /// <summary>説明欄に足す1行。値が無ければ空。</summary>
        internal static string TooltipLine(ItemDrop.ItemData item, int quality)
        {
            float v = MainOf(item, quality);
            if (v <= 0f) return "";
            return "\n$everheim_projresist: <color=orange>" + v.ToString("0.#", CultureInfo.InvariantCulture) + "%</color>";
        }

        internal static void AddWords(Localization loc, string language)
        {
            if (loc == null || AddWordMethod == null) return;
            bool ja = language == "Japanese";
            var words = new Dictionary<string, string>
            {
                { "everheim_projresist", ja ? "発射物耐性" : "Projectile resistance" },
                { "everheim_me_projresist", ja ? "発射物耐性 +{0:0}%" : "+{0:0}% Projectile resistance" },
                { "everheim_me_projresist_desc", ja
                    ? "矢・弾・投げ物・魔法の弾と、その爆発から受けるダメージを減らす。"
                    : "Reduces damage taken from arrows, bolts, thrown weapons, magic projectiles and their blasts." },
            };
            foreach (var kv in words)
                AddWordMethod.Invoke(loc, new object[] { kv.Key, kv.Value });
        }
    }

    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    public static class ProjectileResist_Character_RPC_Damage
    {
        private static void Prefix(Character __instance, HitData hit)
        {
            try { ProjectileResist.BeforeDamage(__instance, hit); }
            catch (Exception e) { FirstN.Log("projresist_err", 3, $"{ProjectileResist.Tag} 被弾の処理で落ちた（減らさない）: {e.GetType().Name}: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetTooltip),
        new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool) })]
    public static class ProjectileResist_ItemData_GetTooltip
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ItemDrop.ItemData __0, int __1, ref string __result)
        {
            try
            {
                if (!ProjectileResistConfig.IsOn() || __0 == null || __result == null) return;
                string line = ProjectileResist.TooltipLine(__0, __1);
                if (line.Length == 0) return;
                __result += Localization.instance != null ? Localization.instance.Localize(line) : line;
            }
            catch (Exception e) { FirstN.Log("projresist_tip", 3, $"{ProjectileResist.Tag} 説明欄で落ちた: {e.GetType().Name}: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Localization), nameof(Localization.SetupLanguage))]
    public static class ProjectileResist_Localization_SetupLanguage
    {
        private static void Postfix(Localization __instance, string language)
        {
            try { ProjectileResist.AddWords(__instance, language); AccessoryRing.AddWords(__instance, language); }
            catch (Exception e) { FirstN.Log("projresist_words", 3, $"{ProjectileResist.Tag} 文言の差し込みで落ちた: {e.Message}"); }
        }
    }
}
