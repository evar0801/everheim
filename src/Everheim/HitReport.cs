using System;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 大きな被弾を、受けた本人の端末からサーバーのログへ知らせる（2026-11-26）。
    ///
    /// 作者の言葉:「設定した値になっていないバグ説を推す。なぜなら、防御力が合計で70はバニラ山か平地並みじゃない？」
    ///   （長老に「防御70・体力110 がワンパン」と言われた件・V-723）
    ///
    /// プレイヤーへのダメージは受けた本人の端末で計算されるので、サーバーのログには「何で何ダメージ受けたか」が残らない。
    /// Character.ApplyDamage（防御・耐性を当てた後）で、体力の3割以上を一度に受けたら、
    /// 相手・技・受けた量・防御・体力の前後・敵のダメージ倍率を、ClientErrors.Note でサーバーへ送る。
    /// </summary>
    [HarmonyPatch(typeof(Character), nameof(Character.ApplyDamage))]
    public static class HitReport
    {
        private const float Share = 0.3f;

        [HarmonyPriority(Priority.Last)]
        private static void Prefix(Character __instance, HitData hit, out float __state)
        {
            __state = -1f;
            try
            {
                if (__instance == null || __instance != Player.m_localPlayer || hit == null) return;
                __state = __instance.GetHealth();
            }
            catch (Exception) { }
        }

        private static void Postfix(Character __instance, HitData hit, float __state)
        {
            if (__state < 0f) return;
            try
            {
                var p = __instance as Player;
                float max = __instance.GetMaxHealth();
                float total = hit.GetTotalDamage();
                if (p == null || max <= 0f || total < max * Share) return;
                Character atk = hit.GetAttacker();
                string who = atk != null ? Utils.GetPrefabName(atk.gameObject) : "-";
                string move = "-";
                if (atk is Humanoid h)
                {
                    var a = Traverse.Create(h).Field("m_currentAttack").GetValue<Attack>();
                    var w = a != null ? Traverse.Create(a).Field("m_weapon").GetValue<ItemDrop.ItemData>() : null;
                    string wn = w?.m_dropPrefab != null ? w.m_dropPrefab.name : w?.m_shared?.m_name;
                    move = (wn ?? "-") + (a != null && !string.IsNullOrEmpty(a.m_attackAnimation) ? "/" + a.m_attackAnimation : "");
                }
                float armor = p.GetBodyArmor();
                string line = $"[Everheim/被弾] {who} {move}: 受けた {total:0}（打{hit.m_damage.m_blunt:0} 斬{hit.m_damage.m_slash:0} 刺{hit.m_damage.m_pierce:0} 他{total - hit.m_damage.m_blunt - hit.m_damage.m_slash - hit.m_damage.m_pierce:0}）"
                              + $"・体力 {__state:0}→{__instance.GetHealth():0}/{max:0}・防御 {armor:0}・魔法防御 {MagicDefense.Of(p):0}・敵のダメージ倍率 {Game.m_enemyDamageRate:0.##}";
                Plugin.Log.LogInfo(line);
                ClientErrors.Note(line);
            }
            catch (Exception e) { FirstN.Log("hit_report_err", 3, "[Everheim/被弾] 記録で落ちた: " + e.Message); }
        }
    }
}
