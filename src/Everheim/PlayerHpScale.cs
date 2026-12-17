using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 人数で「敵が受けるダメージを減らす」のをやめ、その分を敵の最大体力に移す（節 `364_PlayerHpScale`・2026-11-27）。
    ///
    /// 作者の言葉:「長老体力10000で。その代わり、valheimが引き起こすプレイヤー側のダメージ低下をなくすようにEverheimの方で書き換えておいて。
    /// 数値が見やすくなって後ほどのステータス画面を作った時にぷれいやー側の正しく出ている感を抑制しないで済む。」
    /// →（人数で減るダメージも無くして、体力を人数で増やすかに）「それも無くして」
    ///
    /// ── バニラ（assembly_valheim を ilspycmd で読んだ）──
    ///   Character.ApplyDamage（プレイヤー以外）が hit.ApplyModifier(Game.GetDifficultyDamageScaleEnemy(pos)) を掛ける。
    ///   中身は 1 / (1 + m_healthScalePerPlayer(0.3) × (人数−1))、人数は GetPlayerDifficulty（100m 以内・5人まで）。呼ぶのはこの1か所だけ。
    ///   最大体力は ZDO の s_maxHealth（SetupMaxHealth＝出現・星が決まったとき base×星で書く）。残りの体力は s_health の絶対値（無い＝満タン）。
    /// ── ここでやること ──
    ///   ① GetDifficultyDamageScaleEnemy を 1 にする（武器の数字がそのまま入る）。BossHealth の人数の置き換え（ApplyDamage の前置き）も止める。
    ///   ② 敵の持ち主の端末で、殴られる直前（ApplyDamage の前）と出現のとき（SetupMaxHealth の後）に、今の人数の倍率 f を出し、ZDO `everheim_ppf`（いま掛かっている倍率）と違えば、
    ///      最大体力と残りの体力を f / 前の倍率 で掛け直す（割合は変わらない）。見張りは置かない（2026-11-27 作者「1秒おきに書き換えたらmobの数次第では死ぬほどラグくなるよね？」）。SetupMaxHealth の後は `everheim_ppf` を 1 に戻す。
    ///      f: 95_BossHealth の表のボスは 1 + HealthPerPlayer(0.7) × (人数−1)（MaxPlayers まで・BossHealth と同じ数え方）、
    ///         ほかの敵はバニラと同じ 1 + 0.3 × (人数−1)（5人まで）。＝ 倒すまでに要るダメージの合計は今までと同じ。
    /// </summary>
    internal static class PlayerHpScaleConfig
    {
        public const string Section = "364_PlayerHpScale";
        public const string ZdoKey = "everheim_ppf";
        public static ConfigEntry<bool> Enabled;
        internal static readonly AccessTools.FieldRef<Character, ZNetView> NView = AccessTools.FieldRefAccess<Character, ZNetView>("m_nview");

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、人数で敵の受けるダメージを減らす代わりに、敵の最大体力を人数で増やす（倒すまでの合計は同じ・ダメージの数字は武器のまま）。");
            ServerConfig.Register("phsOn", () => Enabled.Value ? "1" : "0");
        }

        internal static bool On() => ServerConfig.GetString("phsOn", Enabled != null && Enabled.Value ? "1" : "0") == "1";

        /// <summary>この敵に、いま掛けるべき人数の倍率。</summary>
        internal static float Factor(Character ch)
        {
            Game g = Game.instance;
            if (g == null) return 1f;
            Vector3 pos = ch.transform.position;
            if (BossHealthApply.IsScaled(ch))
            {
                BossHealthApply.ExtraScale(pos, out int n, out _);
                return BossHealthConfig.Factor(n, BossHealthConfig.PerPlayer());
            }
            int nv = g.GetPlayerDifficulty(pos);
            return 1f + (nv - 1) * g.m_healthScalePerPlayer;
        }

        internal static void Rescale(Character ch)
        {
            ZNetView nv = NView(ch);
            if (nv == null || !nv.IsValid() || !nv.IsOwner() || ch.IsDead()) return;
            ZDO zdo = nv.GetZDO();
            float want = On() ? Factor(ch) : 1f;
            float had = zdo.GetFloat(ZdoKey, 1f);
            if (Mathf.Abs(want - had) < 0.001f) return;
            float ratio = want / had;
            float hpStored = zdo.GetFloat(ZDOVars.s_health, -1f);   // 無い＝満タン（GetHealth が最大を返す）
            float maxBefore = ch.GetMaxHealth();
            ch.SetMaxHealth(maxBefore * ratio);
            if (hpStored >= 0f) ch.SetHealth(Mathf.Min(hpStored * ratio, ch.GetMaxHealth()));
            zdo.Set(ZdoKey, want);
            FirstN.Log("phs.rescale", 8, $"[Everheim/人数の体力] {Utils.GetPrefabName(ch.gameObject)} 最大 {maxBefore:0}→{ch.GetMaxHealth():0}（倍率 {had:0.##}→{want:0.##}）");
        }
    }

    /// <summary>① 人数で受けるダメージを減らさない。</summary>
    [HarmonyPatch(typeof(Game), nameof(Game.GetDifficultyDamageScaleEnemy))]
    internal static class PlayerHpScale_DamageScale
    {
        private static void Postfix(ref float __result)
        {
            try { if (PlayerHpScaleConfig.On()) __result = 1f; }
            catch (Exception e) { FirstN.Log("phs.dmg", 3, "[Everheim/人数の体力] ダメージの倍率で落ちた: " + e.Message); }
        }
    }

    /// <summary>出現・星で最大体力が書き直されたら、人数の倍率は掛かっていない状態に戻る。星の倍率（CreatureLevels）の後に走る。</summary>
    [HarmonyPatch(typeof(Character), "SetupMaxHealth")]
    [HarmonyPriority(Priority.Last)]
    internal static class PlayerHpScale_SetupMaxHealth
    {
        private static void Postfix(Character __instance)
        {
            try
            {
                if (__instance == null || __instance.IsPlayer()) return;
                ZNetView nv = PlayerHpScaleConfig.NView(__instance);
                if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
                nv.GetZDO().Set(PlayerHpScaleConfig.ZdoKey, 1f);
                PlayerHpScaleConfig.Rescale(__instance);
            }
            catch (Exception e) { FirstN.Log("phs.setup", 3, "[Everheim/人数の体力] 出現のときに落ちた: " + e.Message); }
        }
    }

    /// <summary>② 殴られる直前（敵の持ち主の端末・ApplyDamage の前）に、今の人数の倍率へ掛け直す。戦っていない敵には触らない。</summary>
    [HarmonyPatch(typeof(Character), nameof(Character.ApplyDamage))]
    [HarmonyPriority(Priority.First)]
    internal static class PlayerHpScale_BeforeHit
    {
        private static void Prefix(Character __instance)
        {
            try
            {
                if (__instance == null || __instance.IsPlayer()) return;
                PlayerHpScaleConfig.Rescale(__instance);
            }
            catch (Exception e) { FirstN.Log("phs.hit", 3, "[Everheim/人数の体力] 殴られる直前の掛け直しで落ちた: " + e.Message); }
        }
    }
}
