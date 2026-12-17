using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// 守りの層（節 `366_MagicDefense` の Guard*・2026-12-06）。防御の一部を、当たるとまず削れ、少し当たらなければ戻るゲージにする。
    ///
    /// 作者の言葉:「推奨①の防御力の一部をHPみたいにするの面白い案だと思う。採用で。」
    ///
    /// 順番（受けた本人の端末・RPC_Damage の中の ApplyArmor）: 耐性の段 → 割合型の式（MagicDefense.Ratio）→ 守りが物理の山だけ吸う → 残りが体力へ。
    /// 魔法の山（炎・氷・雷・毒・霊）と状態異常は吸わない。
    /// 防御を分ける: 守りの最大 ＝ 物理の防御 × GuardShare（既定 0.3）、割合の式に効く防御 ＝ 防御 × (1 − GuardShare)。最後に物理の当たりを受けてから GuardDelay 秒たつと、毎秒「最大 × GuardRegen × 歩く速さの係数」ずつ戻る。
    /// 歩く速さの係数 ＝ 1 ＋ 兜・胴・脚・肩の m_movementModifier の合計（下限 0.5）＝重い鎧ほど遅く、軽い鎧ほど速く戻る。
    /// 入り直し・死んだ後は満タンから（最初の当たりまでは最大に追従する）。プレイヤー以外には付けない。
    /// </summary>
    internal static class GuardLayer
    {
        public const string Tag = "[GuardLayer]";

        // ── 判断（ゲームの外で呼べる。tools/offline_check/PatchAll/Checks/MagicDefenseCheck.cs が試す）──

        /// <summary>守りの最大。</summary>
        public static float Max(float armor, float share) => armor > 0f && share > 0f ? armor * share : 0f;

        /// <summary>戻りの速さの係数（歩く速さの補正の合計から。下限 0.5）。</summary>
        public static float SpeedFactor(float movementSum) => Mathf.Max(0.5f, 1f + movementSum);

        /// <summary>物理 phys のうち守りが吸う量。guard を減らして、吸った量を返す（あふれた分は体力へ）。</summary>
        public static float Absorb(float phys, ref float guard)
        {
            if (phys <= 0f || guard <= 0f) return 0f;
            float a = Mathf.Min(phys, guard);
            guard -= a;
            return a;
        }

        /// <summary>dt 秒ぶんの戻り。最後の当たりから delay 秒たつまでは戻らない。最大を超えない。</summary>
        public static float Regen(float guard, float max, float sinceHit, float dt, float delay, float rate, float speed)
        {
            if (max <= 0f) return 0f;
            float g = Mathf.Clamp(guard, 0f, max);
            if (sinceHit < delay || dt <= 0f || rate <= 0f) return g;
            return Mathf.Min(max, g + max * rate * speed * dt);
        }

        // ── 状態（手元のプレイヤーだけ）──
        internal static float Guard;
        internal static float GuardMax;
        internal static float LastHit = -999f;
        internal static float Now;
        internal static bool Fresh = true;
        private static Player _owner;

        /// <summary>割合を当てた後の当たりから、物理の山だけを守りで吸う（MagicDefense.TryApply が呼ぶ。手元のプレイヤーが受けた当たりだけ）。</summary>
        internal static void AbsorbHit(ref HitData.DamageTypes d)
        {
            float phys = d.m_blunt + d.m_slash + d.m_pierce + d.m_nonPlayer;
            if (phys <= 0f) return;
            LastHit = Now;
            Fresh = false;
            float a = Absorb(phys, ref Guard);
            if (a <= 0f) return;
            float r = (phys - a) / phys;
            d.m_blunt *= r; d.m_slash *= r; d.m_pierce *= r; d.m_nonPlayer *= r;
        }

        internal static float MovementSum(Player p)
        {
            float s = 0f;
            foreach (ItemDrop.ItemData it in new[] { MagicDefense.ChestOf(p), MagicDefense.LegsOf(p), MagicDefense.HelmetOf(p), MagicDefense.ShoulderOf(p) })
                if (it?.m_shared != null) s += it.m_shared.m_movementModifier;
            return s;
        }

        internal static void Tick(Player p, float now, float dt)
        {
            Now = now;
            if (p == null || !MagicDefenseConfig.On()) { GuardMax = 0f; Guard = 0f; return; }
            if (!ReferenceEquals(p, _owner)) { _owner = p; Fresh = true; LastHit = -999f; }
            GuardMax = Max(p.GetBodyArmor(), MagicDefenseConfig.GetGuardShare());
            if (p.IsDead()) Fresh = true;
            if (Fresh) { Guard = GuardMax; return; }
            Guard = Regen(Guard, GuardMax, now - LastHit, dt, MagicDefenseConfig.GetGuardDelay(), MagicDefenseConfig.GetGuardRegen(), SpeedFactor(MovementSum(p)));
        }
    }

    /// <summary>体力のバーのすぐ上の細いバー（数字・説明の文は置かない）。長さは体力のバーと同じ尺度（守り1点＝体力1点）。</summary>
    internal static class GuardBar
    {
        private static RectTransform _root, _fill;
        private static readonly Color Back = new Color(0f, 0f, 0f, 0.55f);
        private static readonly Color Fill = new Color(0.78f, 0.84f, 0.92f, 0.95f);
        private const float Height = 5f, Gap = 2f;

        private static Image Img(Transform parent, string name, Color c)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.color = c;
            img.raycastTarget = false;
            return img;
        }

        internal static void Update(Hud hud)
        {
            if (hud == null || hud.m_healthBarRoot == null) return;
            RectTransform hb = hud.m_healthBarRoot;
            if (_root == null)
            {
                Transform parent = hb.parent != null ? hb.parent : hb;
                _root = Img(parent, "everheim_guardbar", Back).rectTransform;
                _root.anchorMin = _root.anchorMax = new Vector2(0.5f, 0.5f);
                _root.pivot = Vector2.zero;
                _fill = Img(_root, "fill", Fill).rectTransform;
                _fill.anchorMin = Vector2.zero; _fill.anchorMax = new Vector2(0f, 1f);
                _fill.pivot = Vector2.zero; _fill.anchoredPosition = Vector2.zero;
            }
            float max = GuardLayer.GuardMax;
            bool show = max > 0.01f && Player.m_localPlayer != null;
            if (_root.gameObject.activeSelf != show) _root.gameObject.SetActive(show);
            if (!show) return;
            float w = Mathf.Ceil(max / 25f * 32f);   // Hud.UpdateHealth と同じ尺度（最大体力 ÷ 25 × 32）
            _root.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, w);
            _root.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, Height);
            _fill.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, w * Mathf.Clamp01(GuardLayer.Guard / max));
            var c = new Vector3[4];
            hb.GetWorldCorners(c);                    // 1 = 左上
            _root.position = c[1] + hb.up * (Gap * hb.lossyScale.y);
        }
    }

    [HarmonyPatch(typeof(Hud), "Update")]
    internal static class GuardLayer_Tick
    {
        private static void Postfix(Hud __instance)
        {
            try
            {
                GuardLayer.Tick(Player.m_localPlayer, Time.time, Time.deltaTime);
                GuardBar.Update(__instance);
            }
            catch (Exception e) { FirstN.Log("guard_tick", 3, $"{GuardLayer.Tag} 守りの層で落ちた: {e.Message}"); }
        }
    }
}
