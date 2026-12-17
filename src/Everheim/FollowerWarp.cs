using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ついてくる状態の仲間を、プレイヤーのワープで一緒に連れていく（節 `290_FollowerWarp`）。
    ///
    /// 作者の言葉（2026-11-21）:「並列task2.海賊を追加するmodあるじゃん。ていうかそれ以外もなんだけど、多分バニラのなつく機能を利用して仲間を作れるのだけど、
    /// 養殖用の動物や海賊を追加するmodで、プレイヤーを追従するモードにしているとき、プレイヤーといっしょにワープするようにしたい。」
    ///
    /// 対象: バニラの `Tameable`＋`MonsterAI` の「ついてくる」で動く仲間全部。Corsairs（檻から放した奴隷）・Monstrum（なつかせた動物）・
    /// バニラの狼・猪・ロックス・骸骨の召喚も同じ仕組みなので同じく効く（mod ごとの分岐は持たない）。
    ///
    /// 仕組み:
    ///   1. 自分の `Player.TeleportTo` が通った瞬間（ポータル・XPortal・Everheim の渡りの石など、行き先へ飛ぶものは全部ここを通る）に、
    ///      半径 Radius m 以内で「このプレイヤーについてきている」仲間の ZDOID と並び方を覚える。
    ///      判定は ZDO の `follow`（バニラがプレイヤー名を入れる・全員へ同期）か、`MonsterAI.GetFollowTarget()` が自分か。
    ///   2. 着地が終わり（`IsTeleporting` が false）、行き先の区画が読めてから、各仲間の ZDO の持ち主を自分にして位置を自分の周りへ移す。
    ///      元の場所の体（instance）がまだ残っていれば体ごと動かし、もう消えていれば ZDO だけ動かす（区画が読まれた所で作り直される）。
    ///   3. 作り直された仲間は、バニラの `Tameable.UpdateSavedFollowTarget` が ZDO の `follow` の名前から自動でまた追いかけ始める。
    ///   🔴 飛ぶ前に動かさない。行き先の区画が読めていないうちに体を置くと、地面が無くて落ちる・すぐ消される。
    /// ダンジョンの入口（距離の短いテレポート＝distantTeleport が false）は既定では連れていかない（大きな動物が通路に詰まるため）。DungeonDoors で変えられる。
    /// 各端末が自分の仲間だけを動かす（サーバーでは動かない）。
    /// </summary>
    internal static class FollowerWarpConfig
    {
        public const string Section = "290_FollowerWarp";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> Radius;
        public static ConfigEntry<bool> DungeonDoors;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "ついてくる状態の仲間（なつかせた動物・Corsairs の奴隷・召喚した骸骨など）を、ポータルなどのワープで一緒に連れていく。");
            Radius = config.Bind(Section, "Radius", 50f,
                "ワープした瞬間に、この距離（m）以内にいる自分の仲間だけを連れていく。");
            DungeonDoors = config.Bind(Section, "DungeonDoors", false,
                "ダンジョンの入口・出口（距離の短いテレポート）でも連れていく。既定は連れていかない（大きな動物が通路に詰まるため）。");
        }
    }

    internal static class FollowerWarp
    {
        private const string Tag = "[Everheim/仲間のワープ] ";

        private struct Pending
        {
            public ZDOID Id;
            public Vector3 Offset;   // 飛ぶ前のプレイヤーからの水平のずれ（並び方を保つ。近すぎ・遠すぎは丸める）
        }

        private static readonly List<Pending> _pending = new List<Pending>();
        private static bool _armed;        // 飛んでいる最中で、着いたら移す仲間がいる
        private static float _armedAt;
        private static float _settleUntil; // 着地してから、区画が読めるのを待つ締め切り

        /// <summary>自分の TeleportTo が通った直後に呼ぶ。ついてきている仲間を覚える。</summary>
        public static void OnTeleportStarted(Player player, bool distant)
        {
            if (FollowerWarpConfig.Enabled == null || !FollowerWarpConfig.Enabled.Value) return;
            if (player == null || player != Player.m_localPlayer) return;
            if (!distant && !FollowerWarpConfig.DungeonDoors.Value) return;

            string name = player.GetPlayerName();
            Vector3 from = player.transform.position;
            float r = Mathf.Max(1f, FollowerWarpConfig.Radius.Value);
            float r2 = r * r;

            _pending.Clear();
            foreach (Character c in Character.GetAllCharacters())
            {
                if (c == null || c == player || c.IsPlayer() || c.IsDead()) continue;
                Vector3 d = c.transform.position - from;
                if (d.sqrMagnitude > r2) continue;
                if (!IsFollowing(c, player, name)) continue;

                Vector3 flat = new Vector3(d.x, 0f, d.z);
                float len = flat.magnitude;
                if (len < 0.01f) flat = -player.transform.forward * 2f;
                else flat = flat / len * Mathf.Clamp(len, 1.5f, 4f);
                _pending.Add(new Pending { Id = c.GetZDOID(), Offset = flat });
            }

            if (_pending.Count == 0) { _armed = false; return; }
            _armed = true;
            _armedAt = Time.time;
            _settleUntil = 0f;
            Plugin.Log.LogInfo(Tag + "ワープに連れていく仲間 " + _pending.Count + " 体（半径 " + r.ToString("0") + " m）");
        }

        private static bool IsFollowing(Character c, Player player, string name)
        {
            ZNetView nv = c.GetComponent<ZNetView>();
            if (nv != null && nv.IsValid())
            {
                string f = nv.GetZDO().GetString(ZDOVars.s_follow, "");
                if (!string.IsNullOrEmpty(f)) return f == name;
            }
            MonsterAI ai = c.GetComponent<MonsterAI>();
            return ai != null && ai.GetFollowTarget() == player.gameObject;
        }

        /// <summary>毎フレーム（自分のプレイヤーの Update の後）呼ぶ。着地と区画の読み込みを待ってから仲間を移す。</summary>
        public static void Tick(Player player)
        {
            if (!_armed || player == null || player != Player.m_localPlayer) return;

            // 飛ぶのが取り消された・長すぎる（30 秒）なら諦める
            if (Time.time - _armedAt > 30f) { Plugin.Log.LogWarning(Tag + "着地を待ちきれず、仲間を移すのをやめた"); Reset(); return; }
            if (player.IsTeleporting()) return;

            Vector3 at = player.transform.position;
            if (_settleUntil <= 0f) _settleUntil = Time.time + 5f;
            if (ZNetScene.instance == null || ZDOMan.instance == null) return;
            if (!ZNetScene.instance.IsAreaReady(at) && Time.time < _settleUntil) return;

            int moved = 0, missing = 0;
            long me = ZDOMan.GetSessionID();
            foreach (Pending p in _pending)
            {
                ZDO zdo = ZDOMan.instance.GetZDO(p.Id);
                if (zdo == null) { missing++; continue; }

                Vector3 dest = Ground(at + p.Offset, at.y);
                ZNetView nv = ZNetScene.instance.FindInstance(zdo);
                if (nv != null && nv.IsValid())
                {
                    nv.ClaimOwnership();
                    nv.transform.position = dest;
                    Rigidbody body = nv.GetComponent<Rigidbody>();
                    if (body != null)
                    {
                        body.position = dest;
                        body.linearVelocity = Vector3.zero;
                    }
                    zdo.SetPosition(dest);
                }
                else
                {
                    // 体はもう元の場所で消えている。ZDO だけ持ち主を取って動かせば、ここで作り直される
                    if (zdo.GetOwner() != me) zdo.SetOwner(me);
                    zdo.SetPosition(dest);
                }
                moved++;
            }
            Plugin.Log.LogInfo(Tag + "仲間 " + moved + " 体を一緒にワープさせた" + (missing > 0 ? "（見つからなかった " + missing + " 体）" : ""));
            Reset();
        }

        /// <summary>行き先の水平位置の足場の高さを探す。見つからなければプレイヤーの高さ。</summary>
        private static Vector3 Ground(Vector3 p, float playerY)
        {
            p.y = playerY + 1.5f;
            if (ZoneSystem.instance != null && ZoneSystem.instance.FindFloor(p, out float h) && Mathf.Abs(h - playerY) < 4f)
                p.y = h + 0.1f;
            else
                p.y = playerY + 0.1f;
            return p;
        }

        private static void Reset()
        {
            _pending.Clear();
            _armed = false;
            _settleUntil = 0f;
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.TeleportTo))]
    public static class Player_TeleportTo_FollowerWarp
    {
        private static void Postfix(Player __instance, bool __result, bool distantTeleport)
        {
            if (!__result) return;
            try { FollowerWarp.OnTeleportStarted(__instance, distantTeleport); }
            catch (System.Exception e) { FirstN.Log("FollowerWarp.start", 3, "[Everheim/仲間のワープ] " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class Player_Update_FollowerWarp
    {
        private static void Postfix(Player __instance)
        {
            try { FollowerWarp.Tick(__instance); }
            catch (System.Exception e) { FirstN.Log("FollowerWarp.tick", 3, "[Everheim/仲間のワープ] " + e.Message); }
        }
    }
}
