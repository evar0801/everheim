using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ウィスプの光（prefab `Demister`）を強化できるようにする。
    ///
    /// 逆コンパイルで確かめた土台（1.0 実機 dll・ilspycmd）:
    ///   ・霧を押しのけるのは `Demister` が持つ `ParticleSystemForceField` の `endRange`。
    ///   ・装備すると `m_equipStatusEffect`（`SE_Demister`）が走り、`UpdateStatusEffect` で
    ///     `m_ballPrefab` を `Object.Instantiate` する。この玉は `ZNetView` を持つ＝ネットワーク物体
    ///     （`RemoveEffects` が `ZNetView.ClaimOwnership` → `Destroy` している）。
    ///   ・`VisEquipment.SetUtilityItem(int itemHash)` は `ZDOVars.s_utilityItem` にハッシュだけを書く。
    ///     右手・左手などと違い **品質（`s_*ItemQuality`）は載らない**。
    ///   ⇒ ほかの人の画面では、玉は prefab の既定の半径で生まれる。
    ///     そこで持ち主が玉の ZDO に倍率（<see cref="ZdoKey"/>）を書き、どの端末でも
    ///     玉に付けた <see cref="WispLightScale"/> がそれを読んで `endRange` に掛ける。
    /// </summary>
    internal static class WispLightConfig
    {
        private const string Section = "83_WispLight";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<int> MaxQuality;
        public static ConfigEntry<int> WispPerLevel;
        public static ConfigEntry<float> BaseRange;
        public static ConfigEntry<float> RangeQ2;
        public static ConfigEntry<float> RangeQ3;
        public static ConfigEntry<float> RangeQ4;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "ウィスプの光を強化できるようにする。false ならバニラどおり（強化できない・距離も固定）。");
            MaxQuality = config.Bind(Section, "MaxQuality", 4, "ウィスプの光の最大品質。");
            WispPerLevel = config.Bind(Section, "WispPerLevel", 100,
                "強化1回ごとのウィスプ（Wisp）の数 P（m_amountPerLevel）。バニラの係数で Q2/Q3/Q4 = P/2P/4P。作成時の数は触らない。");
            BaseRange = config.Bind(Section, "BaseRange", 20f,
                "Q1 の霧が晴れる距離（m）。Q2〜Q4 はこれに倍率を掛ける（既定で 20/25/30/40）。0 ならゲームの玉の距離（1.0 では 15）。\n" +
                "旧 DeezMistyBalls を吸収した（2026-10-30 作者決裁）。DeezMistyBalls が入っていても、着けた本人の画面でこちらが勝つ。");
            RangeQ2 = config.Bind(Section, "RangeQ2", 1.25f, "Q2 の霧が晴れる距離（作ったばかりの距離に対する倍率）。");
            RangeQ3 = config.Bind(Section, "RangeQ3", 1.5f, "Q3 の倍率。");
            RangeQ4 = config.Bind(Section, "RangeQ4", 2.0f, "Q4 の倍率。");
        }

        /// <summary>Q1 の距離。0 以下なら prefabRange（ゲームの玉の距離）。</summary>
        public static float Base(float prefabRange)
        {
            return BaseRange != null && BaseRange.Value > 0f ? BaseRange.Value : prefabRange;
        }

        public static float Multiplier(int quality)
        {
            if (quality >= 4) return RangeQ4.Value;
            if (quality == 3) return RangeQ3.Value;
            if (quality == 2) return RangeQ2.Value;
            return 1f;
        }
    }

    internal static class WispLight
    {
        public const string ItemName = "Demister";
        public const string WispName = "Wisp";
        /// <summary>玉の ZDO に載せる倍率。ほかの端末はこれを読む。</summary>
        public static readonly int ZdoKey = "evar_wisp_range_mult".GetStableHashCode();

        public static void Apply(string when)
        {
            if (WispLightConfig.Enabled == null || !WispLightConfig.Enabled.Value) return;
            ObjectDB db = ObjectDB.instance;
            if (db == null || db.m_items == null || db.m_items.Count == 0) return;

            GameObject prefab = db.GetItemPrefab(ItemName);
            ItemDrop drop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
            if (drop == null)
            {
                Plugin.Log.LogWarning($"[Everheim/ウィスプの光] {ItemName} が ObjectDB に無い（{when}）。何もしない");
                return;
            }
            var shared = drop.m_itemData.m_shared;
            int before = shared.m_maxQuality;
            shared.m_maxQuality = WispLightConfig.MaxQuality.Value;

            string costs = "?";
            GameObject wisp = db.GetItemPrefab(WispName);
            foreach (Recipe r in db.m_recipes)
            {
                if (r == null || r.m_item == null || r.m_item.gameObject.name != ItemName) continue;
                foreach (Piece.Requirement q in r.m_resources)
                {
                    if (q?.m_resItem != null && q.m_resItem.gameObject.name == WispName)
                    {
                        q.m_amountPerLevel = WispLightConfig.WispPerLevel.Value;   // 作成時の m_amount は触らない
                        // ログはバニラ自身の GetAmount の戻り値（GearTweaks.UpgradeCosts と同じやり方）
                        costs = $"{q.GetAmount(2)}/{q.GetAmount(3)}/{q.GetAmount(4)}";
                    }
                }
                if (costs == "?" && wisp != null)
                {
                    Plugin.Log.LogWarning($"[Everheim/ウィスプの光] レシピ {r.name} にウィスプの素材が無い。強化の素材は変えていない");
                }
            }

            // ゲームの中の基準の距離: 装備時の SE_Demister が生む玉の prefab の ParticleSystemForceField.endRange
            string ranges = "?";
            SE_Demister se = shared.m_equipStatusEffect as SE_Demister;
            ParticleSystemForceField ff = se != null && se.m_ballPrefab != null
                ? se.m_ballPrefab.GetComponentInChildren<ParticleSystemForceField>(true) : null;
            if (ff != null)
            {
                float b = WispLightConfig.Base(ff.endRange);
                ranges = $"{b:0.##}/{b * WispLightConfig.Multiplier(2):0.##}/{b * WispLightConfig.Multiplier(3):0.##}/{b * WispLightConfig.Multiplier(4):0.##}";
            }

            Plugin.Log.LogInfo($"[Everheim/ウィスプの光] 当てた（{when}）: 最大品質 {before}→{shared.m_maxQuality}"
                + $"・強化 ウィスプ {costs}・霧が晴れる距離 Q1〜Q4 {ranges}");
        }

        /// <summary>装備中の SE_Demister を出している品の品質（無ければ 1）。</summary>
        public static int EquippedQuality(Character c)
        {
            if (!(c is Humanoid h)) return 1;
            int best = 0;
            foreach (ItemDrop.ItemData it in h.GetInventory().GetEquippedItems())
            {
                if (it?.m_shared?.m_equipStatusEffect is SE_Demister && it.m_quality > best) best = it.m_quality;
            }
            return best > 0 ? best : 1;
        }
    }

    /// <summary>
    /// 玉に付ける。基準の endRange を覚え、ZDO の倍率を読んで掛ける（持ち主の端末でも、ほかの端末でも）。
    /// </summary>
    internal sealed class WispLightScale : MonoBehaviour
    {
        private ZNetView _nview;
        private ParticleSystemForceField _ff;
        private float _base;
        private float _applied = -1f;
        private float _next;

        private void Awake()
        {
            _ff = GetComponentInChildren<ParticleSystemForceField>(true);
            if (_ff != null) _base = WispLightConfig.Base(_ff.endRange);
        }

        private void Start() { _nview = GetComponentInParent<ZNetView>(); }

        private void Update()
        {
            if (Time.time < _next) return;
            _next = Time.time + 1f;
            if (_ff == null || _nview == null || !_nview.IsValid()) return;
            float mult = _nview.GetZDO().GetFloat(WispLight.ZdoKey, 1f);
            if (mult <= 0f) mult = 1f;
            if (Mathf.Approximately(mult, _applied)) return;
            _applied = mult;
            _ff.endRange = _base * mult;
        }

        /// <summary>着けた本人の端末で毎フレーム当て直す（DeezMistyBalls が UpdateStatusEffect の Postfix で毎フレーム上書きするため）。</summary>
        internal void Force(float mult)
        {
            if (_ff == null) return;
            _applied = mult;
            float r = _base * mult;
            if (!Mathf.Approximately(_ff.endRange, r)) _ff.endRange = r;
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class WispLight_ObjectDB_Awake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try { WispLight.Apply("ObjectDB.Awake"); }
            catch (Exception e) { Plugin.Log.LogError($"[Everheim/ウィスプの光] ObjectDB.Awake で失敗: {e}"); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class WispLight_ObjectDB_CopyOtherDB
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try { WispLight.Apply("ObjectDB.CopyOtherDB"); }
            catch (Exception e) { Plugin.Log.LogError($"[Everheim/ウィスプの光] ObjectDB.CopyOtherDB で失敗: {e}"); }
        }
    }

    /// <summary>どの端末でも、玉（ZNetView 付きの Demister）に倍率の読み手を付ける。拠点の霧払いなど ZNetView の無いものは対象外。</summary>
    [HarmonyPatch(typeof(Demister), "Awake")]
    public static class WispLight_Demister_Awake
    {
        private static void Postfix(Demister __instance)
        {
            try
            {
                if (WispLightConfig.Enabled == null || !WispLightConfig.Enabled.Value) return;
                if (__instance.GetComponentInParent<ZNetView>() == null) return;
                GameObject root = __instance.GetComponentInParent<ZNetView>().gameObject;
                if (root.GetComponent<WispLightScale>() == null) root.AddComponent<WispLightScale>();
            }
            catch (Exception e) { Plugin.Log.LogError($"[Everheim/ウィスプの光] Demister.Awake で失敗: {e}"); }
        }
    }

    /// <summary>持ち主の端末: 装備中の品質から倍率を出し、玉の ZDO に書く（ほかの端末へ同期される）。</summary>
    [HarmonyPatch(typeof(SE_Demister), nameof(SE_Demister.UpdateStatusEffect))]
    public static class WispLight_SE_Demister_Update
    {
        [HarmonyPriority(Priority.Last)]   // 🔴 DeezMistyBalls（同じ Postfix で距離を毎フレーム書く）より後に走って勝つ
        private static void Postfix(SE_Demister __instance, GameObject ___m_ballInstance)
        {
            try
            {
                if (WispLightConfig.Enabled == null || !WispLightConfig.Enabled.Value) return;
                if (___m_ballInstance == null) return;
                ZNetView nv = ___m_ballInstance.GetComponent<ZNetView>();
                if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
                float mult = WispLightConfig.Multiplier(WispLight.EquippedQuality(__instance.m_character));
                ZDO zdo = nv.GetZDO();
                if (!Mathf.Approximately(zdo.GetFloat(WispLight.ZdoKey, 1f), mult)) zdo.Set(WispLight.ZdoKey, mult);
                WispLightScale scale = ___m_ballInstance.GetComponent<WispLightScale>();
                if (scale != null) scale.Force(mult);
            }
            catch (Exception e) { Plugin.Log.LogError($"[Everheim/ウィスプの光] SE_Demister.UpdateStatusEffect で失敗: {e}"); }
        }
    }
}
