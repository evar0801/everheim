using System;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ダンジョンの中（地上の約5000m上・深層の各層）で死んだら、自分の墓石をそのダンジョンの地上の入口の近くの陸へすぐ移す（2026-11-23 task6）。
    ///
    /// 作者の言葉:「task6.死んだら復活は地上だけど、墓がおいてかれている。墓も地上に動くようにしたい。」
    ///
    /// それまで: 生き返りは「最後に死んだ周辺」を選ぶとダンジョンの地上の入口になる（RespawnChoice.DungeonEntrance）が、
    ///   墓石は死んだ場所（ダンジョンの中）に残り、深層の層を作り直すとき（日が変わって誰もいないとき）だけ地上の入口へ移していた（DeepDungeon.Purge）。
    ///
    /// ここでやること（死んだ本人の端末だけ・Player.CreateTombStone の後置き）:
    ///   ① 死んだ場所が RespawnChoice.DungeonEntrance でダンジョンの中と分かったら、
    ///   ② 今できた自分の墓石（持ち主の ID が自分・死んだ体の中心から 8m 以内）を、入口の近くの陸（EntranceLand＝入口から 6〜20m の輪）へ移す。
    ///      陸が見つからなければ入口そのもの（扉の行き先＝入口の外に立つ位置）の 1m 上。
    ///   ③ 地図の「死んだ場所」の印も移した先にする（PlayerProfile.SetDeathPoint）。
    ///   中身は移すだけで触らない（Container の持ち物は ZDO に入っていて、位置を変えても変わらない）。
    ///   他の人の墓石には触らない（墓石を作った本人の端末が持ち主で、その端末だけがここを通る）。
    /// </summary>
    internal static class DungeonTombLift
    {
        internal const string Tag = "[Everheim/深層・墓]";
        internal static Vector3 LastFrom, LastTo;
        internal static int LastMoved;

        internal static bool On()
        {
            if (DeepDungeonConfig.TombToSurface == null) return false;
            return ServerConfig.GetInt("ddTomb", DeepDungeonConfig.TombToSurface.Value ? 1 : 0) == 1;
        }

        internal static void AfterTomb(Player p)
        {
            LastMoved = 0;
            if (p == null || p != Player.m_localPlayer || !On()) return;
            Vector3 center = p.GetCenterPoint();
            if (!RespawnChoice.DungeonEntrance(center, out Vector3 entrance)) return;

            Vector3 to;
            if (RespawnChoice.EntranceLand(entrance, out Vector3 land)) to = land + Vector3.up * 0.6f;
            else to = entrance + Vector3.up * 1f;

            long me = Game.instance != null ? Game.instance.GetPlayerProfile().GetPlayerID() : 0L;
            int moved = 0;
            foreach (TombStone t in UnityEngine.Object.FindObjectsOfType<TombStone>())
            {
                if (t == null) continue;
                ZNetView nv = t.GetComponent<ZNetView>();
                if (nv == null || !nv.IsValid() || !nv.IsOwner()) continue;
                if (nv.GetZDO().GetLong(ZDOVars.s_owner, 0L) != me) continue;
                if ((t.transform.position - center).sqrMagnitude > 8f * 8f) continue;
                Vector3 at = to + new Vector3(moved * 0.8f, 0f, 0f);
                LastFrom = t.transform.position;
                t.transform.position = at;
                Rigidbody rb = t.GetComponent<Rigidbody>();
                if (rb != null) { rb.position = at; rb.linearVelocity = Vector3.zero; }
                nv.GetZDO().SetPosition(at);
                nv.GetZDO().Set(ZDOVars.s_spawnPoint, at);   // バニラの TombStone.PositionCheck は2秒ごとに「生まれた位置から水平 4m 以上」なら元へ戻す（2026-11-24 の E2E で地下へ戻っていた）
                moved++;
                LastTo = at;
            }
            LastMoved = moved;
            if (moved > 0)
            {
                Game.instance.GetPlayerProfile().SetDeathPoint(LastTo);
                Plugin.Log.LogInfo($"{Tag} ダンジョンの中で死んだので墓石{moved}つを地上の入口の近くへ移した: ({LastFrom.x:F0},{LastFrom.y:F0},{LastFrom.z:F0}) → ({LastTo.x:F0},{LastTo.y:F0},{LastTo.z:F0})（入口 ({entrance.x:F0},{entrance.y:F0},{entrance.z:F0})・{RespawnChoice.LastEntranceNote}）");
            }
            else Plugin.Log.LogInfo($"{Tag} ダンジョンの中で死んだが、移す墓石が無かった（持ち物が空・墓石を作らない設定など）");
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.CreateTombStone))]
    public static class Player_CreateTombStone_DungeonTombLift
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Player __instance)
        {
            try { DungeonTombLift.AfterTomb(__instance); }
            catch (Exception e) { Plugin.Log.LogError($"{DungeonTombLift.Tag} 墓石を移す途中で例外（墓石は死んだ場所に残る）: {e}"); }
        }
    }
}
