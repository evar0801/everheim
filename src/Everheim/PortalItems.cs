using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ポータルで鉱石・金属などを運べるようにする（節 `274_PortalItems`）。
    ///
    /// 作者の言葉（2026-11-19）:「サーバーの設定で、鉱石などの重要なやつをテレポート通せるようにしておいて。ついでにそれをEverheimの初期設定にしてほしい」
    ///
    /// 中身はバニラのワールド修飾子「ポータル: 全アイテム」と同じ印 `GlobalKeys.TeleportAll` をサーバーが立てるだけ。
    /// 印はバニラがサーバーから全員へ配り、`Inventory.IsTeleportable` が見る（鉱石・金属・竜の卵などが通る）。
    /// 死んだときの持ち物（DeathDrops）もこの印を見て「ポータルを通れない物」を数えなくなる。
    /// サーバー（ホストを含む）だけで動く。5秒おきに見て、外れていたら立て直す（修飾子を変えたときに消えても戻す）。
    /// </summary>
    internal static class PortalItemsConfig
    {
        public const string Section = "274_PortalItems";

        public static ConfigEntry<bool> AllItems;

        public static void Bind(ConfigFile config)
        {
            AllItems = config.Bind(Section, "AllItems", true,
                "ポータルで鉱石・金属などを含む全アイテムを運べるようにする（バニラの修飾子「ポータル: 全アイテム」＝TeleportAll と同じ）。サーバーの値で決まる。\n" +
                "false にすると、サーバーが印を外してバニラの制限に戻す。");
        }
    }

    internal static class PortalItems
    {
        private const string Tag = "[Everheim/ポータルの荷物] ";
        private static float _next;
        private static int _lastState = -1;

        public static void ServerTick()
        {
            if (Time.time < _next) return;
            _next = Time.time + 5f;
            if (PortalItemsConfig.AllItems == null || ZNet.instance == null || !ZNet.instance.IsServer() || ZoneSystem.instance == null) return;
            bool want = PortalItemsConfig.AllItems.Value;
            bool has = ZoneSystem.instance.GetGlobalKey(GlobalKeys.TeleportAll);
            if (want && !has) ZoneSystem.instance.SetGlobalKey(GlobalKeys.TeleportAll);
            else if (!want && has) ZoneSystem.instance.RemoveGlobalKey(GlobalKeys.TeleportAll);
            int state = want ? 1 : 0;
            if (state != _lastState)
            {
                _lastState = state;
                Plugin.Log.LogInfo(Tag + (want ? "ポータルで全アイテムを運べる（TeleportAll を立てた）" : "ポータルの持ち込み制限はバニラどおり（TeleportAll を外した）"));
            }
        }
    }

    [HarmonyPatch(typeof(ZoneSystem), "Update")]
    public static class ZoneSystem_Update_PortalItems
    {
        private static void Postfix()
        {
            try { PortalItems.ServerTick(); }
            catch (System.Exception e) { FirstN.Log("PortalItems.tick", 3, "[Everheim/ポータルの荷物] " + e.Message); }
        }
    }
}
