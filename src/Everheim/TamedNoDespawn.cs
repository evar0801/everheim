using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// なついた生き物を、バニラの「離れて消える」（BaseAI.MoveAwayAndDespawn）で消さない（節 `290_FollowerWarp`・2026-11-21）。
    ///
    /// 作者の言葉:「ダンジョンから出たときになついたmobが消えてしまう問題。」
    ///
    /// ── バニラ（assembly_valheim 1.0 を ilspycmd で読んだ）──
    ///   MonsterAI.UpdateAI: 「昼に消える印」（夜に湧いた）が付いていて昼、または「出来事の敵の印」（襲撃で湧いた）が付いていて出来事が無いとき、
    ///   MoveAwayAndDespawn を呼ぶ。これは 40m 以内にプレイヤーがいなければ、その場で m_nview.Destroy() する。
    ///   印を外すのは Tameable.TamingUpdate（なつく途中）だけで、なつき終わり（Tame / MakeTame）は外さない。
    ///   なので、途中を通らずになついた生き物（mod が直接なつかせる海賊の奴隷など）は印が残りうる。
    ///   ダンジョンの扉はプレイヤーだけを高さ約5000m の中へ飛ばすので、入口の外に残った仲間からは「40m 以内にプレイヤーがいない」になり、消える。
    /// ── ここでやること ──
    ///   なついた生き物では MoveAwayAndDespawn を止め、持ち主なら印も外す。止めたら1体につき1回、ログとサーバーへ知らせる（原因が当たっているかを見る）。
    /// </summary>
    internal static class TamedNoDespawnConfig
    {
        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(FollowerWarpConfig.Section, "TamedNeverDespawn", true,
                "true で、なついた生き物を「昼に消える」「襲撃の敵が引き上げる」で消さない（主人がダンジョンの中にいる間に入口の外の仲間が消える、を防ぐ）。");
        }
    }

    [HarmonyPatch(typeof(BaseAI), "MoveAwayAndDespawn")]
    internal static class TamedNoDespawn_MoveAwayAndDespawn
    {
        private static readonly HashSet<ZDOID> _noted = new HashSet<ZDOID>();

        private static bool Prefix(BaseAI __instance, Character ___m_character, ZNetView ___m_nview)
        {
            try
            {
                if (TamedNoDespawnConfig.Enabled == null || !TamedNoDespawnConfig.Enabled.Value) return true;
                if (___m_character == null || !___m_character.IsTamed()) return true;
                if (___m_nview != null && ___m_nview.IsValid() && ___m_nview.IsOwner() && __instance is MonsterAI m)
                {
                    m.SetDespawnInDay(false);
                    m.SetEventCreature(false);
                }
                ZDOID id = ___m_nview != null && ___m_nview.IsValid() ? ___m_nview.GetZDO().m_uid : ZDOID.None;
                if (_noted.Count < 100 && _noted.Add(id))
                {
                    var p = ___m_character.transform.position;
                    string line = $"[Everheim/仲間] なついた {Utils.GetPrefabName(___m_character.gameObject)} が「離れて消える」で消されるところを止めた ({p.x:0},{p.z:0})";
                    Plugin.Log.LogInfo(line);
                    ClientErrors.Note(line);
                }
                return false;
            }
            catch (Exception e)
            {
                FirstN.Log("tamed_despawn", 3, "[Everheim/仲間] 消さない判定で落ちた（バニラのまま）: " + e.Message);
                return true;
            }
        }
    }
}
