using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 詠唱速度（％の足し算・1つの合計）。作者（2026-11-30）「スキルの効果で詠唱速度を早くする＋装備の効果で詠唱速度を早くする＋エンチャントの効果で詠唱速度を早くする
    /// =最終的なステータスは"詠唱速度+○○%みたいな感じの表記にしたい」「DBに乗せる項目に詠唱速度を入れよう。そして、すべての詠唱速度は、ここの値を参照して」。
    ///   値の正本は tools/cast_speed.tsv（dll に埋め込み。装備DB も同じ表を読む）。知識だけは能力値の曲線（SkillSystem）。
    ///   合計を読む所: 溜めの秒数（MagicCharge.CastSecondsOf＝÷(1＋合計)・攻撃も便利も召喚も）、溜めの無い魔法の武器の動き（GearTweaks.SpeedOf）、ステータスの画面。
    ///   召喚の封印を詠唱で溜める仕組み（docs/design/magic_rework_20261130.md）も MagicTuning.CastSpeed を掛ける。
    ///   エンチャント: Everheim_CastSpeed（兜・胴・脚・肩）と EpicLoot の ModifyMagicFireRate（杖）。後者の元の効き（連射の間隔と動き）は止め、詠唱速度へ換える（二重にしない）。
    /// </summary>
    internal static class CastSpeed
    {
        internal const string Tag = "[Everheim/詠唱速度]";
        internal const string EnchantId = "Everheim_CastSpeed";
        internal const string StaffEnchantId = "ModifyMagicFireRate";
        private const string ResourceName = "Everheim.data.cast_speed.tsv";

        private static Dictionary<string, float> _table;

        internal static Dictionary<string, float> Table
        {
            get
            {
                if (_table != null) return _table;
                string text = "";
                try
                {
                    using (Stream s = typeof(CastSpeed).Assembly.GetManifestResourceStream(ResourceName))
                    using (var r = new StreamReader(s, Encoding.UTF8)) text = r.ReadToEnd();
                }
                catch (Exception e) { Plugin.Log?.LogError($"{Tag} 表が読めない: {e.Message}"); }
                return _table = Parse(text);
            }
        }

        internal static Dictionary<string, float> Parse(string text)
        {
            var d = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (string line in (text ?? "").Replace("\r", "").Split('\n'))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                string[] c = line.Split('\t');
                if (c.Length >= 2 && float.TryParse(c[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) d[c[0]] = v;
            }
            return d;
        }

        /// <summary>表の値（%）。無ければ 0。</summary>
        internal static float Of(string key) => key != null && Table.TryGetValue(key, out float v) ? v : 0f;
        internal static float Frac(string key) => Of(key) / 100f;

        internal static float OfItem(ItemDrop.ItemData item)
            => item?.m_dropPrefab != null ? Of(item.m_dropPrefab.name) : 0f;

        /// <summary>合計（%）を 1＋合計（掛ける数）にする。上限は無い（2026-11-30 作者「上限なしでいいよ。どうせ後半につれ詠唱速度は効果量が落ちていく仕組みだから。」）。ゲームの外で試験する。</summary>
        internal static float Total(float wisdomLevel, float wisdomPer, float elementLevel, float elementPer, float knowledgePct, float gearPct, float enchantPct, float otherPct)
        {
            float sum = Mathf.Clamp(wisdomLevel, 0f, 100f) * wisdomPer + Mathf.Clamp(elementLevel, 0f, 100f) * elementPer + knowledgePct + gearPct + enchantPct + otherPct;
            return 1f + Mathf.Max(sum, -50f) / 100f;
        }

        // ---- 知恵（blacks7ar の mod「Wisdom」のスキル。番号は SkillManager と同じ名前のハッシュ） ----
        private const string WisdomGuid = "blacks7ar.Wisdom";
        private static readonly Skills.SkillType WisdomSkill = (Skills.SkillType)Math.Abs("Wisdom".GetStableHashCode());

        internal static float WisdomLevel(Player p)
            => p != null && Chainloader.PluginInfos.ContainsKey(WisdomGuid) ? p.GetSkillFactor(WisdomSkill) * 100f : 0f;

        // ---- 装備とエンチャント（本人の端末だけ。0.25秒に1回だけ数え直す） ----
        private static float _at = -1f, _gear, _enchant;
        private static Player _who;

        private static void Refresh(Player p)
        {
            if (_who == p && _at >= 0f && Time.time >= _at && Time.time - _at < 0.25f) return;
            _who = p; _at = Time.time; _gear = 0f; _enchant = 0f;
            Inventory inv = p.GetInventory();
            if (inv == null) return;
            float staff = 0f, staffEnchant = 0f;   // 両手に杖を持っても、大きい方の1本だけ
            foreach (ItemDrop.ItemData item in inv.GetEquippedItems())
            {
                if (item?.m_shared == null) continue;
                float main = OfItem(item);
                if (MagicTuning.IsMagic(item))
                {
                    staff = Mathf.Max(staff, main);
                    staffEnchant = Mathf.Max(staffEnchant, Enchant(item, StaffEnchantId) + Enchant(item, EnchantId));
                }
                else
                {
                    _gear += main;
                    _enchant += Enchant(item, EnchantId);
                }
            }
            _gear += staff;
            _enchant += staffEnchant;
        }

        internal static float GearPct(Player p) { if (p == null || p != Player.m_localPlayer) return 0f; Refresh(p); return _gear; }
        internal static float EnchantPct(Player p) { if (p == null || p != Player.m_localPlayer) return 0f; Refresh(p); return _enchant; }

        private static MethodInfo _getTotal;   // EpicLoot.API.GetTotalActiveMagicEffectValue(Player, ItemData, string, float)
        private static bool _resolved;

        private static float Enchant(ItemDrop.ItemData item, string id)
        {
            if (!_resolved)
            {
                _resolved = true;
                if (Chainloader.PluginInfos.TryGetValue(GuaranteedEnchant.EpicLootGuid, out BepInEx.PluginInfo info) && info?.Instance != null)
                    _getTotal = info.Instance.GetType().Assembly.GetType("EpicLoot.API", false)?.GetMethod("GetTotalActiveMagicEffectValue",
                        BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Player), typeof(ItemDrop.ItemData), typeof(string), typeof(float) }, null);
                if (_getTotal == null) Plugin.Log.LogInfo($"{Tag} EpicLoot の値が読めないので、エンチャントは数えない。");
            }
            if (_getTotal == null || item == null) return 0f;
            try { return (float)_getTotal.Invoke(null, new object[] { null, item, id, 1f }); }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{Tag} EpicLoot の値の読み取りで落ちた（以後数えない）: {(e.InnerException ?? e).Message}");
                _getTotal = null;
                return 0f;
            }
        }

        // ---- 画面 ----
        internal static string Label(bool ja) => ja ? "詠唱速度" : "Cast speed";
        internal static string Signed(float factor)
        {
            int n = Mathf.RoundToInt((factor - 1f) * 100f);
            return (n < 0 ? "-" : "+") + Mathf.Abs(n).ToString(CultureInfo.InvariantCulture) + "%";
        }

        internal static string TooltipLine(ItemDrop.ItemData item)
        {
            float v = OfItem(item);
            return v > 0f ? "\n$everheim_castspeed: <color=orange>+" + v.ToString("0.#", CultureInfo.InvariantCulture) + "%</color>" : "";
        }

        private static readonly MethodInfo AddWordMethod = AccessTools.Method(typeof(Localization), "AddWord");

        internal static void AddWords(Localization loc, string language)
        {
            if (loc == null || AddWordMethod == null) return;
            bool ja = language == "Japanese";
            AddWordMethod.Invoke(loc, new object[] { "everheim_castspeed", Label(ja) });
            AddWordMethod.Invoke(loc, new object[] { "everheim_me_castspeed", ja ? "詠唱速度 +{0:0}%" : "+{0:0}% Cast speed" });
            AddWordMethod.Invoke(loc, new object[] { "everheim_me_castspeed_desc", ja ? "魔法の詠唱を速くする。" : "Casts spells faster." });
        }

        /// <summary>EpicLoot の ModifyMagicFireRate の元の効き（連射の間隔と動き）を、魔法の武器では止める。</summary>
        internal static void PatchEpicLoot(Harmony h)
        {
            try
            {
                if (!Chainloader.PluginInfos.TryGetValue(GuaranteedEnchant.EpicLootGuid, out BepInEx.PluginInfo info) || info?.Instance == null) return;
                Type t = info.Instance.GetType().Assembly.GetType("EpicLoot.MagicItemEffects.ModifyMagicFireRate", false);
                MethodInfo m = t != null ? AccessTools.Method(t, "GetFireRateEffect") : null;
                if (m == null) { Plugin.Log.LogWarning($"{Tag} EpicLoot の GetFireRateEffect が無い（杖のエンチャントは連射と詠唱速度の両方に効く）。"); return; }
                h.Patch(m, postfix: new HarmonyMethod(AccessTools.Method(typeof(CastSpeed), nameof(NoFireRate))));
                Plugin.Log.LogInfo($"{Tag} CASTSPEED_READY 表 {Table.Count} 行・知恵のスキル {(int)WisdomSkill}（mod {(Chainloader.PluginInfos.ContainsKey(WisdomGuid) ? "あり" : "なし")}）・杖のエンチャント（{StaffEnchantId}）を詠唱速度へ換えた。");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag} EpicLoot への当て込みで落ちた: {e.Message}"); }
        }

        private static void NoFireRate(ref string __result) { if (__result == StaffEnchantId) __result = null; }
    }

    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetTooltip),
        new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool) })]
    public static class CastSpeed_ItemData_GetTooltip
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ItemDrop.ItemData __0, ref string __result)
        {
            try
            {
                if (__0 == null || __result == null) return;
                string line = CastSpeed.TooltipLine(__0);
                if (line.Length > 0) __result += Localization.instance != null ? Localization.instance.Localize(line) : line;
            }
            catch (Exception e) { FirstN.Log("castspeed_tip", 3, $"{CastSpeed.Tag} 説明欄で落ちた: {e.GetType().Name}: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(FejdStartup), "Awake")]
    public static class CastSpeed_FejdStartup_Awake
    {
        private static bool _done;
        private static void Postfix() { if (_done) return; _done = true; CastSpeed.PatchEpicLoot(Plugin.HarmonyInstance); }
    }

    [HarmonyPatch(typeof(Localization), nameof(Localization.SetupLanguage))]
    public static class CastSpeed_Localization_SetupLanguage
    {
        private static void Postfix(Localization __instance, string language)
        {
            try { CastSpeed.AddWords(__instance, language); }
            catch (Exception e) { FirstN.Log("castspeed_words", 3, $"{CastSpeed.Tag} 文言の差し込みで落ちた: {e.Message}"); }
        }
    }
}
