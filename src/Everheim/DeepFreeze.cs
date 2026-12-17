using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ダンジョンの高さにいて、どのプレイヤーからも上下に離れた生き物の物理と AI を止める（2026-11-27）。
    ///
    /// 作者の言葉:「E2Eの画面死ぬほどラグいから何かしら問題が起きているかもね。E2Eを一周もさせずにラグの原因になりうる根本を出来るだけたくさん見つけて修正し」
    ///
    /// 深層ダンジョンは層を同じ XZ に LayerGap（300m）ずつ積む。ゾーンの読み込みは XZ で決まるので、5層まで下りると5層ぶんの敵が全部いっしょに動いていた
    /// （E2E のダンジョンの試験の中で、動いている生き物 約9体 → 約90体・28fps → 6fps。LagWatch の Humanoid.CustomFixedUpdate の回数から数えた。
    /// 試験用のワールドの墓の真上の半径 160m には Draugr 118・Blob 48 がいた）。地上にいる間も、真上の墓の敵が全部動いていた。
    /// 止め方はバニラが眠っている敵にするのと同じ（m_disableWhileSleeping → isKinematic）。誰かが上下 Gap 以内へ来たら、次の物理の1回から元どおり動く。
    /// 地上（MinY より下）の生き物には触らない。止めるか決めるのは各自の端末（持ち主が物理を回す・持ち主でない端末は見た目の更新だけ止める）。
    /// </summary>
    internal static class DeepFreezeConfig
    {
        public const string Section = "298_DeepFreeze";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> Gap;
        public static ConfigEntry<float> MinY;
        public static ConfigEntry<float> Near;
        public static ConfigEntry<float> CullRadius;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true,
                "ダンジョンの高さにいて、どのプレイヤーからも上下に Gap m より離れた生き物の物理と AI を止める（深層の別の層の敵・地上にいる間の墓の中の敵）。各自の端末の設定。");
            Gap = c.Bind(Section, "Gap", 150f, new ConfigDescription(
                "止める上下の距離（m）。深層の層どうしの差（297_DeepDungeon の LayerGap・既定 300）より小さくする。", new AcceptableValueRange<float>(30f, 1000f)));
            MinY = c.Bind(Section, "MinY", 4000f, new ConfigDescription(
                "この高さより上（ダンジョン）の生き物だけ止める。バニラの墓は約5000m・深層は5000m＋層ごとに LayerGap。", new AcceptableValueRange<float>(1000f, 10000f)));
            Near = c.Bind(Section, "Near", 40f, new ConfigDescription(
                "ダンジョンの中で、どのプレイヤーからもこの距離（m・上下も含む）より離れていて、誰も追っていない生き物の物理と AI も止める（広げた鉱山・洞窟の重さ・2026-12-05）。0 で止めない（上下の Gap だけ）。各自の端末の設定。",
                new AcceptableValueRange<float>(0f, 500f)));
            CullRadius = c.Bind(Section, "CullRadius", 35f, new ConfigDescription(
                "ダンジョンの中で、自分からこの距離（m）より遠い部屋の光（LightLod の無い物）と粒子を、この端末では止める（DeepCull.cs・2026-12-05）。0 で止めない。見た目だけ。各自の端末の設定。",
                new AcceptableValueRange<float>(0f, 500f)));
        }
    }

    internal static class DeepFreeze
    {
        private const string Tag = "[DeepFreeze]";
        private static readonly AccessTools.FieldRef<Character, Rigidbody> Body = AccessTools.FieldRefAccess<Character, Rigidbody>("m_body");
        private static readonly AccessTools.FieldRef<Character, ZNetView> View = AccessTools.FieldRefAccess<Character, ZNetView>("m_nview");
        private static readonly AccessTools.FieldRef<BaseAI, Character> AiChar = AccessTools.FieldRefAccess<BaseAI, Character>("m_character");
        private static readonly HashSet<Character> Frozen = new HashSet<Character>();
        private static readonly List<float> Ys = new List<float>();
        private static readonly List<float> Ps = new List<float>();   // プレイヤーの位置（x,y,z を3つずつ並べる）
        private static int _ysFrame = -1;
        private static float _nextLog, _nextPurge;
        private static int _loggedCount = -1;

        /// <summary>今止めている生き物の数（E2EFps の1行に出す）。</summary>
        internal static int FrozenCount => Frozen.Count;

        /// <summary>止めるか（offline_check の ValueCheck が呼ぶ純粋な関数）。プレイヤーが1人も分からないときは止めない。</summary>
        internal static bool ShouldFreeze(float y, IList<float> playerYs, float gap, float minY)
        {
            if (y <= minY || playerYs == null || playerYs.Count == 0) return false;
            for (int i = 0; i < playerYs.Count; i++)
                if (Math.Abs(playerYs[i] - y) <= gap) return false;
            return true;
        }

        /// <summary>この端末が知っているプレイヤーの高さ（1フレームに1回だけ集める）。専用サーバーではつないでいる人の位置も足す。</summary>
        private static IList<float> PlayerYs()
        {
            if (_ysFrame == Time.frameCount) return Ys;
            _ysFrame = Time.frameCount;
            Ys.Clear();
            Ps.Clear();
            foreach (Player p in Player.GetAllPlayers())
                if (p != null) AddPos(p.transform.position);
            ZNet zn = ZNet.instance;
            if (zn != null && zn.IsServer())
                foreach (ZNetPeer peer in zn.GetPeers())
                    if (peer != null) AddPos(peer.m_refPos);
            return Ys;
        }

        private static void AddPos(Vector3 v)
        {
            Ys.Add(v.y);
            Ps.Add(v.x); Ps.Add(v.y); Ps.Add(v.z);
        }

        /// <summary>
        /// 距離でも止めるか（offline_check の ValueCheck が呼ぶ純粋な関数・2026-12-05）。
        /// ダンジョンの高さ（MinY より上）で、どのプレイヤーからも near m（上下も含む）より離れ、誰も追っていない（alerted でない）なら true。
        /// 広げた鉱山・洞窟は 128×512×128m の箱に部屋を詰めるので、上下 Gap だけでは読み込み中の生き物がほぼ全部動いていた
        /// （本番の友人の記録: 感染した鉱山 186〜233 体・平均 13〜19fps のうち、40m 以内は 52〜68 体）。
        /// near が 0 以下・プレイヤーが分からないときは止めない。pos3 はプレイヤーの位置を x,y,z の順に3つずつ並べた物。
        /// </summary>
        internal static bool ShouldRest(float x, float y, float z, IList<float> pos3, float near, float minY, bool alerted)
        {
            if (near <= 0f || alerted || y <= minY || pos3 == null || pos3.Count < 3) return false;
            float nn = near * near;
            for (int i = 0; i + 2 < pos3.Count; i += 3)
            {
                float dx = pos3[i] - x, dy = pos3[i + 1] - y, dz = pos3[i + 2] - z;
                if (dx * dx + dy * dy + dz * dz <= nn) return false;
            }
            return true;
        }

        /// <summary>この生き物が誰かを追っているか・飼いならした仲間か（どちらも距離では止めない＝逃げても後ろで固まらない・仲間が遅れて置いていかれない）。</summary>
        private static bool Chasing(Character c)
        {
            if (c.IsTamed()) return true;
            BaseAI ai = c.GetBaseAI();
            return ai != null && (ai.IsAlerted() || ai.HaveTarget());
        }

        /// <summary>物理（CustomFixedUpdate）の頭で呼ぶ。今止めるなら true。止め始め・動かし始めの切り替えもここでする。</summary>
        internal static bool Hold(Character c)
        {
            if (c == null || DeepFreezeConfig.Enabled == null || !DeepFreezeConfig.Enabled.Value) return false;
            float y = c.transform.position.y;
            if (y <= DeepFreezeConfig.MinY.Value)
            {
                if (Frozen.Count > 0 && Frozen.Contains(c)) Thaw(c);   // 止めたまま下へ移された（作り直しの移しなど）
                return false;   // 地上の生き物（大半）はここで抜ける
            }
            if (c.IsPlayer()) return false;
            bool far = ShouldFreeze(y, PlayerYs(), DeepFreezeConfig.Gap.Value, DeepFreezeConfig.MinY.Value);
            if (!far && DeepFreezeConfig.Near != null && DeepFreezeConfig.Near.Value > 0f)
            {
                Vector3 p = c.transform.position;
                far = ShouldRest(p.x, y, p.z, Ps, DeepFreezeConfig.Near.Value, DeepFreezeConfig.MinY.Value, Chasing(c));
            }
            bool was = Frozen.Contains(c);
            if (far && !was) Freeze(c);
            else if (!far && was) Thaw(c);
            Housekeep();
            return far;
        }

        /// <summary>AI（UpdateAI）の頭で呼ぶ。体を止めている生き物なら true。</summary>
        internal static bool IsHeld(BaseAI ai)
        {
            if (Frozen.Count == 0 || ai == null) return false;
            Character c = AiChar(ai);
            return c != null && Frozen.Contains(c);
        }

        private static void Freeze(Character c)
        {
            Frozen.Add(c);
            ZNetView nv = View(c);
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;   // 持ち主でない端末の体は ZSyncTransform が動かす
            Rigidbody b = Body(c);
            if (b == null) return;
            b.velocity = Vector3.zero;
            b.angularVelocity = Vector3.zero;
            b.isKinematic = true;
        }

        private static void Thaw(Character c)
        {
            Frozen.Remove(c);
            ZNetView nv = View(c);
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            Rigidbody b = Body(c);
            if (b != null) b.isKinematic = false;   // 眠っている敵（m_disableWhileSleeping）は、続く UpdateLayer がすぐ止め直す
        }

        private static void Housekeep()
        {
            float now = Time.unscaledTime;
            if (now >= _nextPurge)
            {
                _nextPurge = now + 10f;
                Frozen.RemoveWhere(x => x == null);   // 区域から外れて消えた生き物
            }
            if (now >= _nextLog)
            {
                _nextLog = now + 30f;
                if (Frozen.Count != _loggedCount)
                {
                    _loggedCount = Frozen.Count;
                    Plugin.Log.LogInfo($"{Tag} 離れて止めている生き物 {Frozen.Count} 体（上下 {DeepFreezeConfig.Gap.Value:0}m より離れ、または {DeepFreezeConfig.Near.Value:0}m より離れて誰も追っていない・高さ {DeepFreezeConfig.MinY.Value:0}m より上）");
                }
            }
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.CustomFixedUpdate))]
    internal static class DeepFreeze_Character_CustomFixedUpdate
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Character __instance) => !DeepFreeze.Hold(__instance);
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.CustomFixedUpdate))]
    internal static class DeepFreeze_Humanoid_CustomFixedUpdate
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Humanoid __instance) => !DeepFreeze.Hold(__instance);
    }

    [HarmonyPatch(typeof(MonsterAI), nameof(MonsterAI.UpdateAI))]
    internal static class DeepFreeze_MonsterAI_UpdateAI
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(MonsterAI __instance, ref bool __result)
        {
            if (!DeepFreeze.IsHeld(__instance)) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(AnimalAI), nameof(AnimalAI.UpdateAI))]
    internal static class DeepFreeze_AnimalAI_UpdateAI
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(AnimalAI __instance, ref bool __result)
        {
            if (!DeepFreeze.IsHeld(__instance)) return true;
            __result = false;
            return false;
        }
    }
    /// <summary>
    /// 生き物の名前を1体ごとに1回だけ読んで覚える（2026-12-06・GC の調べ）。
    /// Unity の .name は読むたびに新しい文字列を作り、Utils.GetPrefabName はさらに切り出しの文字列を作る。MonsterAI.UpdateAI はバニラが1体ごとに
    /// 0.05 秒おきに呼ぶ（MonoUpdaters.FixedUpdate.BaseAI）ので、そこで全部の敵の名前を読むと、洞窟の 130 体で毎秒 数千〜1万の文字列になる。
    /// GetInstanceID は割り当てない。覚える数が 4096 を超えたら捨てて覚え直す（消えた生き物の分を溜めない）。
    /// </summary>
    internal static class NameCache
    {
        private static readonly Dictionary<int, string> Raw = new Dictionary<int, string>();

        /// <summary>go.name を覚えた物で返す（名前が変わる物には使わない）。</summary>
        internal static string Of(GameObject go)
        {
            if (go == null) return "";
            int id = go.GetInstanceID();
            if (Raw.TryGetValue(id, out string n)) return n;
            if (Raw.Count > 4096) Raw.Clear();
            n = go.name ?? "";
            Raw[id] = n;
            return n;
        }

        /// <summary>名前が prefix で始まるか（覚えた名前で比べる）。</summary>
        internal static bool Starts(Component c, string prefix) =>
            c != null && prefix != null && Of(c.gameObject).StartsWith(prefix, System.StringComparison.Ordinal);
    }
}
