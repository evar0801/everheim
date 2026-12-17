using System;
using BepInEx.Configuration;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// ワールドの難易度が下げる「プレイヤーが与えるダメージ」を 100% に戻す（節 `363_PlayerDamageFull`・2026-11-27）。
    ///
    /// 作者の言葉:「長老体力10000で。その代わり、valheimが引き起こすプレイヤー側のダメージ低下をなくすようにEverheimの方で書き換えておいて。
    /// 数値が見やすくなって後ほどのステータス画面を作った時にぷれいやー側の正しく出ている感を抑制しないで済む。」
    ///
    /// ── バニラ（assembly_valheim を ilspycmd で読んだ）──
    ///   Game.UpdateWorldRates がグローバルキー PlayerDamage を Game.m_playerDamageRate（static）へ読む（ベリーハードで 0.7）。
    ///   使うのは Character.ApplyDamage の1か所だけで、プレイヤー以外が傷を受けるとき hit.ApplyModifier(m_playerDamageRate) を掛ける。
    /// ── ここでやること ──
    ///   UpdateWorldRates の後と、プレイヤー以外の ApplyDamage の直前で、m_playerDamageRate を 1 にする。
    ///   ワールドの他の値（敵のダメージ 200% など）は触らない。
    ///   人数で受けるダメージが減る分（GetDifficultyDamageScaleEnemy・BossHealth の人数の上乗せ）は別の仕組みなので、ここでは触らない。
    ///   ApplyDamage は敵の持ち主の端末で走るので、入り切りはサーバーから配る（ServerConfig `pdfOn`）。
    ///   false に戻したときは、次にワールドの値が読み直されたとき（入り直し）からバニラの倍率に戻る。
    /// </summary>
    internal static class PlayerDamageFullConfig
    {
        public const string Section = "363_PlayerDamageFull";
        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、ワールドの難易度（ベリーハードの 70% など）がプレイヤーの与えるダメージを下げないようにする。武器の数字がそのまま敵に入る。");
            ServerConfig.Register("pdfOn", () => Enabled.Value ? "1" : "0");
        }

        internal static bool On() => ServerConfig.GetString("pdfOn", Enabled != null && Enabled.Value ? "1" : "0") == "1";

        internal static void Force(string why)
        {
            if (Game.m_playerDamageRate == 1f || !On()) return;
            FirstN.Log("pdf.set", 5, $"[Everheim/与えるダメージ] ワールドの倍率 {Game.m_playerDamageRate:0.##} を 1 に戻した（{why}）");
            Game.m_playerDamageRate = 1f;
        }
    }

    [HarmonyPatch(typeof(Game), nameof(Game.UpdateWorldRates))]
    internal static class PlayerDamageFull_UpdateWorldRates
    {
        private static void Postfix()
        {
            try { PlayerDamageFullConfig.Force("ワールドの値を読んだ直後"); }
            catch (Exception e) { FirstN.Log("pdf.rates", 3, "[Everheim/与えるダメージ] 倍率を戻すところで落ちた: " + e.Message); }
        }
    }

    /// <summary>サーバーの値が後から届いた場合にも効かせる（プレイヤー以外が傷を受ける直前に見る）。</summary>
    [HarmonyPatch(typeof(Character), nameof(Character.ApplyDamage))]
    internal static class PlayerDamageFull_ApplyDamage
    {
        private static void Prefix(Character __instance)
        {
            try
            {
                if (__instance == null || __instance.IsPlayer()) return;
                PlayerDamageFullConfig.Force("傷を受ける直前");
            }
            catch (Exception e) { FirstN.Log("pdf.hit", 3, "[Everheim/与えるダメージ] 傷の直前で落ちた: " + e.Message); }
        }
    }
}
