using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ダンジョンの高さにあって、どのプレイヤーからも上下に離れた物を、端末では読み込まない（2026-11-29）。
    ///
    /// 作者の言葉:「問題解決して」／友人「山くそ重い」「あと大骨もめちゃ重い」「重すぎて手上にあげた瞬間死んでる」「２０回以上死んだ」
    ///
    /// 読み込みは XZ のゾーンだけで決まるので、地上にいても真上の墓・洞窟の全部の層の物が作られ、毎回の更新で回されていた。
    /// 本番の保存を数えると（5×5 ゾーン）、山 (-2880,-448) は 6566 個のうち 4406 個、沼 (-4100,740) は 10660 個のうち 8575 個、
    /// 大骨の祭壇 (-560,-2030) は 5383 個のうち 1400 個が頭上の物。ゾーンをまたぐたびに作る数もこの分増える。
    ///
    /// 作り: バニラが「読み込む物の一覧」を作った直後に、上下に離れた物を一覧から抜く。作る・消す・ZDO を離すのはバニラのまま
    /// （ゾーンの外に出た物と同じ扱い）。ダンジョンに入るときは TeleportTo の行き先の高さを見て、暗転の間に作り始める。
    /// 着いたかの判定（IsAreaReady）はバニラのまま待つので、床や物ができる前に放り出されない。
    /// 抜かない物: 生成器（床・壁）・プレイヤー・墓石・場所の印・飼いならした物と付き従う物。
    /// 専用サーバー（とホスト）では何もしない。
    /// </summary>
    internal static class DeepUnload
    {
        internal static ConfigEntry<bool> Enabled, OnHost;

        internal static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(DeepFreezeConfig.Section, "Unload", true,
                "ダンジョンの高さにあって、どのプレイヤーからも上下に Gap m より離れた物を、この端末では読み込まない（地上にいる間の頭上の墓・洞窟、深層の別の層）。false で前の動き。");
            OnHost = c.Bind(DeepFreezeConfig.Section, "UnloadOnHost", false,
                "試験用。一人用のゲーム（ホスト）でも Unload を効かせる。専用サーバーでは効かない。");
        }

        internal static int Depth;      // 読み込みの一覧を作っている最中だけ 1 以上
        internal static int Skipped;    // 直近の一覧で抜いた数（FpsReport に出す）

        private static readonly AccessTools.FieldRef<Player, bool> Teleporting = AccessTools.FieldRefAccess<Player, bool>("m_teleporting");
        private static readonly AccessTools.FieldRef<Player, Vector3> TeleportTarget = AccessTools.FieldRefAccess<Player, Vector3>("m_teleportTargetPos");
        private static readonly List<float> Ys = new List<float>();
        private static readonly Dictionary<int, byte> Kinds = new Dictionary<int, byte>();   // 0=抜いてよい 1=抜かない 2=生き物
        private static readonly Predicate<ZDO> Drop = ShouldDrop;
        private static float _askedY, _askedUntil, _nextLog, _gap, _minY;

        internal static bool Active =>
            Enabled != null && Enabled.Value && DeepFreezeConfig.Gap != null && ZNet.instance != null && (!ZNet.instance.IsServer() || (OnHost != null && OnHost.Value && !ZNet.instance.IsDedicated())) && ZNetScene.instance != null;

        /// <summary>着けるかを聞かれた場所（復活・転移の行き先）。その高さの物は抜かない。</summary>
        internal static void Asked(float y)
        {
            _askedY = y;
            _askedUntil = Time.realtimeSinceStartup + 10f;
        }

        private static void CollectYs()
        {
            Ys.Clear();
            Ys.Add(ZNet.instance.GetReferencePosition().y);
            foreach (Player p in Player.GetAllPlayers())
                if (p != null) Ys.Add(p.transform.position.y);
            Player me = Player.m_localPlayer;
            if (me != null && Teleporting(me)) Ys.Add(TeleportTarget(me).y);
            if (Time.realtimeSinceStartup < _askedUntil) Ys.Add(_askedY);
        }

        internal static void Filter(List<ZDO> near, List<ZDO> distant)
        {
            if (!Active) { Skipped = 0; return; }
            CollectYs();
            _gap = DeepFreezeConfig.Gap.Value;
            _minY = DeepFreezeConfig.MinY.Value;
            int n = 0;
            if (near != null) n += near.RemoveAll(Drop);
            if (distant != null) n += distant.RemoveAll(Drop);
            Skipped = n;
            float now = Time.realtimeSinceStartup;
            if (now < _nextLog) return;
            _nextLog = now + 120f;
            Plugin.Log.LogInfo($"[DeepUnload] 上下に離れていて読み込まない物 {n} 個（残り {(near?.Count ?? 0) + (distant?.Count ?? 0)} 個）");
        }

        private static bool ShouldDrop(ZDO z)
        {
            if (z == null || !DeepFreeze.ShouldFreeze(z.GetPosition().y, Ys, _gap, _minY)) return false;
            byte kind = Kind(z.GetPrefab());
            if (kind == 1) return false;
            return kind != 2 || Droppable(z.GetBool(ZDOVars.s_tamed), z.GetString(ZDOVars.s_follow));
        }

        /// <summary>生き物を抜いてよいか（offline_check の ValueCheck が呼ぶ純粋な関数）。</summary>
        internal static bool Droppable(bool tamed, string follow) => !tamed && string.IsNullOrEmpty(follow);

        private static byte Kind(int hash)
        {
            if (Kinds.TryGetValue(hash, out byte k)) return k;
            GameObject go = ZNetScene.instance.GetPrefab(hash);
            if (go == null) return 1;   // まだ登録されていない物は触らない（覚えない）
            if (go.GetComponent<Player>() != null || go.GetComponent<DungeonGenerator>() != null
                || go.GetComponent<TombStone>() != null || go.GetComponent<LocationProxy>() != null) k = 1;
            else if (go.GetComponent<Character>() != null) k = 2;
            else k = 0;
            Kinds[hash] = k;
            return k;
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "CreateDestroyObjects")]
    internal static class DeepUnload_CreateDestroyObjects
    {
        private static void Prefix() => DeepUnload.Depth++;
        private static void Finalizer() => DeepUnload.Depth--;
    }

    [HarmonyPatch(typeof(ZNetScene), nameof(ZNetScene.IsAreaReady))]
    internal static class DeepUnload_IsAreaReady
    {
        private static void Prefix(Vector3 point)
        {
            DeepUnload.Asked(point.y);
            DeepUnload.Depth++;
        }
        private static void Finalizer() => DeepUnload.Depth--;
    }

    [HarmonyPatch(typeof(ZDOMan), nameof(ZDOMan.FindSectorObjects))]
    internal static class DeepUnload_FindSectorObjects
    {
        private static void Postfix(List<ZDO> sectorObjects, List<ZDO> distantSectorObjects)
        {
            if (DeepUnload.Depth <= 0) return;
            try { DeepUnload.Filter(sectorObjects, distantSectorObjects); }
            catch (Exception e) { FirstN.Log("deep_unload", 3, "[DeepUnload] 抜くところで落ちた（抜かずに続ける）: " + e.Message); }
        }
    }
}
