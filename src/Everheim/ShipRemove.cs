using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 船をハンマーで取り壊せるようにし、素材は落とさず手元に戻す（節 `292_ShipRemove`・2026-11-21）。
    ///
    /// 作者の言葉:「ハンマーで船系を使っていても壊せるようにしよう。そして、船系を壊したら素材はドロップせずに手元に戻るようにしよう。
    ///   インベントリがいっぱいだったら、プレイヤーの位置に落ちるようにしよう。」
    ///
    /// ── バニラ（assembly_valheim 1.0 を ilspycmd で読んだ）──
    ///   Player.RemovePiece: ①CheckCanRemovePiece＝その台（船は作業台）がそばに無いと「作業台が必要」②Piece.CanBeRemoved＝船は
    ///   Ship.CanBeRemoved（乗っている人が0人のときだけ。取り壊す本人が乗っていても不可）→「今は取り壊せない」。
    ///   取り壊すと WearNTear.Remove → 持ち主の端末で Destroy → Piece.DropResources（素材をその場に落とす。海なら海に）。
    ///   荷台（Container）の中身は、壊れたときに Container.OnDestroyed がその場に落とす。
    /// ── ここでやること（取り壊す本人の端末・Ship を持つ物だけ）──
    ///   ① 作業台がそばに無くても、乗っている人がいても取り壊せる。
    ///   ② WearNTear.Remove の前に、戻る素材（バニラの DropResources と同じ数）を持ち物へ入れ、入らない分は足元に落とす。
    ///      依頼は blockDrop＝true で送り、持ち主の端末では素材を落とさない。荷台の中身はバニラどおり船の場所に落ちる。
    /// </summary>
    internal static class ShipRemoveConfig
    {
        public const string Section = "292_ShipRemove";
        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、船（Ship を持つ物）をハンマーで取り壊すとき、作業台がそばに無くても・人が乗っていても取り壊せ、素材は持ち物へ戻る（入らない分は足元）。サーバーの値が全員に配られる。");
            ServerConfig.Register("shipRm", () => Enabled.Value ? "1" : "0");
        }

        public static bool IsOn() => ServerConfig.GetString("shipRm", Enabled != null && Enabled.Value ? "1" : "0") == "1";
    }

    internal static class ShipRemove
    {
        internal const string Tag = "[Everheim/船の取り壊し]";
        [ThreadStatic] internal static bool InRemove;   // 自分の Player.RemovePiece の中

        internal static bool IsShip(Component c) => c != null && c.GetComponentInChildren<Ship>() != null;

        /// <summary>戻る素材を持ち物へ。入らない分は足元に落とす。</summary>
        internal static void GiveResources(Player p, Piece piece)
        {
            if (ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey(piece.FreeBuildKey())) return;
            Inventory inv = p.GetInventory();
            int toHand = 0, dropped = 0;
            foreach (Piece.Requirement r in piece.m_resources)
            {
                if (r?.m_resItem == null || !r.m_recover) continue;
                GameObject prefab = ObjectDB.instance.GetItemPrefab(Utils.GetPrefabName(r.m_resItem.name));
                if (prefab == null) continue;
                int n = r.m_amount;
                if (!piece.IsPlacedByPlayer()) n = Mathf.Max(1, n / 3);
                while (n > 0)
                {
                    int k = n;
                    while (k > 0 && !inv.CanAddItem(prefab, k)) k /= 2;
                    if (k <= 0) break;
                    inv.AddItem(prefab, k);
                    n -= k;
                    toHand += k;
                }
                while (n > 0)
                {
                    ItemDrop.ItemData d = prefab.GetComponent<ItemDrop>().m_itemData.Clone();
                    d.m_dropPrefab = prefab;
                    int k = Mathf.Min(n, Mathf.Max(1, d.m_shared.m_maxStackSize));
                    d.m_stack = k;
                    ItemDrop.DropItem(d, k, p.transform.position + Vector3.up * 0.5f, Quaternion.identity);
                    n -= k;
                    dropped += k;
                }
            }
            Plugin.Log.LogInfo($"{Tag} {Utils.GetPrefabName(piece.gameObject)} を取り壊した: 持ち物へ {toHand} 個・足元へ {dropped} 個");
        }
    }

    [HarmonyPatch(typeof(Player), "RemovePiece")]
    internal static class ShipRemove_RemovePiece
    {
        private static void Prefix(Player __instance) => ShipRemove.InRemove = __instance == Player.m_localPlayer && ShipRemoveConfig.IsOn();

        private static Exception Finalizer(Exception __exception)
        {
            ShipRemove.InRemove = false;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(Player), "CheckCanRemovePiece")]
    internal static class ShipRemove_CheckStation
    {
        private static bool Prefix(Piece piece, ref bool __result)
        {
            if (!ShipRemove.InRemove || !ShipRemove.IsShip(piece)) return true;
            __result = true;   // 船は作業台がそばに無くても取り壊せる
            return false;
        }
    }

    [HarmonyPatch(typeof(Ship), nameof(Ship.CanBeRemoved))]
    internal static class ShipRemove_CanBeRemoved
    {
        private static void Postfix(ref bool __result)
        {
            if (ShipRemove.InRemove) __result = true;   // 乗っている人がいても取り壊せる
        }
    }

    [HarmonyPatch(typeof(WearNTear), nameof(WearNTear.Remove))]
    internal static class ShipRemove_Remove
    {
        private static void Prefix(WearNTear __instance, ref bool blockDrop)
        {
            try
            {
                if (!ShipRemove.InRemove || blockDrop || !ShipRemove.IsShip(__instance)) return;
                Piece piece = __instance.GetComponent<Piece>();
                Player p = Player.m_localPlayer;
                if (piece == null || p == null) return;
                ShipRemove.GiveResources(p, piece);
                blockDrop = true;   // 持ち主の端末では素材を落とさない（荷台の中身は落ちる）
            }
            catch (Exception e) { FirstN.Log("ship_rm", 3, $"{ShipRemove.Tag} 素材を戻す途中で落ちた（バニラのまま落とす）: {e.Message}"); }
        }
    }
}
