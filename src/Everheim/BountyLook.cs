using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 279_Bounty — ハルドールのクエスト（EpicLoot のバウンティ）の対象を、行ったことのある場所だけに湧かせ、見分けやすくする（2026-11-21）。
    ///
    /// 作者の言葉:「task1.ハルドールのクエストは、行ったことのある場所、マップ的に見えている範囲だけにクエスト対象がわくようにしてほしい。
    /// task2.クエスト対象が分かりにくい。対象モブは体力バーを長くし、名前も固有のやつにしたい。なんか変な名前付くじゃんあいつら。それにしよう」
    /// 「違います。ボスとして、上に表示されてしまうから、逆にわかりにくいのです。名前も表示されないし。」
    ///
    /// 湧き場所（task1）: EpicLoot は受けた人の端末で WorldBiomeIndex.TryFindPoint を呼び、地域ごとの 128m のマスから点を探す。
    ///   受けた直後（BountiesAdventureFeature.AcceptBounty から 40 秒）だけ、探すマスを「地図で探索済み」のものに絞り、
    ///   マスの中で動かした点（TryCandidate）も探索済みでなければ落とす。帯（距離の範囲）の中に無ければ、EpicLoot が帯の外で探し直し、
    ///   それも無ければ EpicLoot の「適した場所が見つからない」が出る。宝の地図は同じ関数を使うが、受けた直後の窓の外なので変えない。
    /// 見た目（task2）: EpicLoot は本命の対象をボス扱い（m_boss）にするので、画面の上のボスのバーに出て、頭の上には何も出ない。
    ///   ボス扱いを外して頭の上の普通のバーにし、横に BarScale 倍・近く（ShowDistance m 以内）にいる間は出しっぱなしにする。
    ///   名前は EpicLoot が付けた固有の名前（ZDO の BountyTargetName）をそのまま出す。
    /// </summary>
    internal static class BountyLookConfig
    {
        public const string Section = "279_Bounty";
        public static ConfigEntry<bool> ExploredOnly;
        public static ConfigEntry<bool> HeadBar;
        public static ConfigEntry<float> BarScale;
        public static ConfigEntry<float> ShowDistance;
        public static ConfigEntry<bool> LineOfSight;
        public static ConfigEntry<float> LiftMax;
        public static ConfigEntry<bool> NoRetreat;

        public static void Bind(ConfigFile config)
        {
            ExploredOnly = config.Bind(Section, "ExploredOnly", true,
                "true で、ハルドールのクエストの対象を、地図で探索済みの場所だけに湧かせる。探索済みの所に適した場所が無ければ「適した場所が見つからない」になる。");
            HeadBar = config.Bind(Section, "HeadBar", true,
                "true で、クエストの対象をボス扱い（画面の上のバー）から外し、頭の上の長いバーと固有の名前で出す。");
            BarScale = config.Bind(Section, "BarScale", 2f,
                new ConfigDescription("頭の上のバーの横の長さ（普通の敵の何倍か）。", new AcceptableValueRange<float>(1f, 4f)));
            ShowDistance = config.Bind(Section, "ShowDistance", 40f,
                new ConfigDescription("この距離（m）以内にいる間は、頭の上のバーを出しっぱなしにする。", new AcceptableValueRange<float>(5f, 100f)));
            LineOfSight = config.Bind(Section, "LineOfSight", true,
                "true で、出しっぱなしのバーを、カメラから対象の体が見通せるときだけ出す（岩・丘・地面の向こうでバーだけが浮いて「透明な敵」に見えるのを防ぐ・2026-12-05）。各自の端末の設定。");
            LiftMax = config.Bind(Section, "LiftMax", 4f,
                new ConfigDescription("湧いたクエストの対象・宝の地図の箱が岩などに埋まっていたら、この高さ（m）までなら上の面へ出す。0 で出さない（2026-12-05）。", new AcceptableValueRange<float>(0f, 20f)));
            NoRetreat = config.Bind(Section, "NoRetreat", true,
                "true で、クエストの対象（本命と手下）を 362_MobRetreat の「プレイヤーを倒した後に離れる」から外す（円の中から走り去って見つからなくなるのを防ぐ・2026-12-05）。");
            ServerConfig.Register("bnExplored", () => ExploredOnly.Value ? "1" : "0");
        }

        public static bool Explored => ExploredOnly != null && ServerConfig.GetString("bnExplored", ExploredOnly.Value ? "1" : "0") == "1";
    }

    /// <summary>判断だけ（Unity の物を触らない）。offline_check の BountyRules で表と負の対照を当てる（2026-12-05）。</summary>
    public static class BountyRules
    {
        /// <summary>出しっぱなしにするか。印のあるバーで、ShowDistance 以内で、見通しの確かめが切ってあるか見通せるとき。</summary>
        public static bool ForceShow(bool marked, float sqrDist, float showDist, bool losOn, bool losClear)
            => marked && sqrDist < showDist * showDist && (!losOn || losClear);

        /// <summary>埋まっていたら上の面へ出すか。上の床（FindFloor）が今の高さより 0.5m を超えて上で、max 以内なら newY＝床。</summary>
        public static bool Lift(float y, bool floorOk, float floorY, float max, out float newY)
        {
            newY = y;
            if (!floorOk) return false;   // max が 0 以下なら下の d > max で必ず false
            float d = floorY - y;
            if (d <= 0.5f || d > max) return false;
            newY = floorY;
            return true;
        }

        /// <summary>MobRetreat の「離れる」を走らせてよいか。</summary>
        public static bool RetreatAllowed(bool isBountyCreature, bool noRetreatOn) => !(isBountyCreature && noRetreatOn);
    }

    internal static class BountyLook
    {
        internal const string Tag = "[Everheim/クエスト]";

        /// <summary>バウンティを受けてから、湧き場所を探し終えるまでの窓（EpicLoot は索引を最大30秒待つ）。</summary>
        internal static float AcceptUntil = -1f;
        internal static bool InAcceptWindow => Time.unscaledTime < AcceptUntil;

        private static MethodInfo _isExplored;

        internal static bool IsExplored(Vector3 p)
        {
            Minimap m = Minimap.instance;
            if (m == null) return true;
            if (_isExplored == null) _isExplored = AccessTools.Method(typeof(Minimap), "IsExplored", new[] { typeof(Vector3) });
            if (_isExplored == null) return true;
            try { return (bool)_isExplored.Invoke(m, new object[] { p }); }
            catch (Exception) { return true; }
        }

        private static ZDO ZdoOf(Character c)
        {
            if (c == null) return null;
            ZNetView nv = c.GetComponent<ZNetView>();
            ZDO z = nv != null && nv.IsValid() ? nv.GetZDO() : null;
            return z != null && z.IsValid() ? z : null;
        }

        /// <summary>クエストで湧いた生き物か（本命も手下も）。</summary>
        internal static bool IsBountyCreature(Character c)
        {
            ZDO z = ZdoOf(c);
            return z != null && !string.IsNullOrEmpty(z.GetString("BountyID", ""));
        }

        private static readonly AccessTools.FieldRef<Character, Rigidbody> Body = AccessTools.FieldRefAccess<Character, Rigidbody>("m_body");

        /// <summary>湧いた物（持ち主の端末で、湧いた直後）が岩などに埋まっていたら上の面へ出す。what はログの名前。</summary>
        internal static void LiftIfBuried(GameObject go, Character c, string what)
        {
            if (go == null || BountyLookConfig.LiftMax == null || ZoneSystem.instance == null) return;
            ZNetView nv = go.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            Vector3 p = go.transform.position;
            bool ok = ZoneSystem.instance.FindFloor(new Vector3(p.x, p.y + 100f, p.z), out float floor);
            if (!BountyRules.Lift(p.y, ok, floor, BountyLookConfig.LiftMax.Value, out float ny)) return;
            Vector3 to = new Vector3(p.x, ny, p.z);
            go.transform.position = to;
            if (c != null) { Rigidbody b = Body(c); if (b != null) { b.position = to; b.linearVelocity = Vector3.zero; } }
            nv.GetZDO().SetPosition(to);
            Plugin.Log.LogInfo($"BOUNTYFIX_LIFT {Tag} {what} が埋まっていたので {ny - p.y:0.0}m 上の面へ出した（{p.x:0},{p.z:0}）");
        }

        /// <summary>本命のクエスト対象か（手下は除く）。</summary>
        internal static bool IsMainTarget(Character c)
        {
            ZDO z = ZdoOf(c);
            if (z == null) return false;
            return !string.IsNullOrEmpty(z.GetString("BountyID", "")) && !z.GetBool("IsAdd", false);
        }

        internal static void ApplyLook(Character c)
        {
            if (BountyLookConfig.HeadBar == null || !BountyLookConfig.HeadBar.Value || !IsMainTarget(c)) return;
            c.m_boss = false;
            string name = ZdoOf(c).GetString("BountyTargetName", "");
            if (!string.IsNullOrEmpty(name)) c.m_name = name;
        }
    }

    /// <summary>
    /// EpicLoot の型に当てる4つを、全 mod の読み込みが済んだ後（メニュー画面）にもう一度当てる。
    /// 本番では Everheim が EpicLoot より先に読み込まれ、PatchAll の時点では型が無く Prepare が false になる（DodgeChoice_LatePatch と同じ・2026-11-21 の複製で確かめた）。
    /// </summary>
    [HarmonyPatch(typeof(FejdStartup), "Awake")]
    internal static class Bounty_LatePatch
    {
        private static bool _done;

        private static void Postfix()
        {
            if (_done) return;
            _done = true;
            int n = 0;
            foreach (Type t in new[] { typeof(Bounty_AcceptWindow), typeof(Bounty_FindPoint), typeof(Bounty_Candidate), typeof(Bounty_Reinitialize), typeof(Bounty_Spawned), typeof(Bounty_ChestSpawned) })
            {
                try
                {
                    var proc = Plugin.HarmonyInstance.CreateClassProcessor(t);
                    bool already = false;
                    foreach (MethodBase m in Harmony.GetAllPatchedMethods())
                    {
                        if (m.DeclaringType == null || !m.DeclaringType.FullName.StartsWith("EpicLoot.Adventure", StringComparison.Ordinal)) continue;
                        Patches info = Harmony.GetPatchInfo(m);
                        if (info == null) continue;
                        foreach (Patch q in info.Prefixes) if (q.PatchMethod.DeclaringType == t) already = true;
                        foreach (Patch q in info.Postfixes) if (q.PatchMethod.DeclaringType == t) already = true;
                    }
                    if (already) { n++; continue; }
                    var r = proc.Patch();
                    if (r != null && r.Count > 0) n++;
                }
                catch (Exception e) { Plugin.Log.LogWarning($"{BountyLook.Tag} {t.Name} を当てられなかった: {e.Message}"); }
            }
            Plugin.Log.LogInfo($"{BountyLook.Tag} EpicLoot のクエストへ当てた: {n}/6");
        }
    }

    // ---------------- task1: 湧き場所 ----------------

    [HarmonyPatch]
    public static class Bounty_AcceptWindow
    {
        private static bool Prepare() => AccessTools.TypeByName("EpicLoot.Adventure.Feature.BountiesAdventureFeature") != null;
        private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("EpicLoot.Adventure.Feature.BountiesAdventureFeature"), "AcceptBounty");
        private static void Prefix() { BountyLook.AcceptUntil = Time.unscaledTime + 40f; }
    }

    [HarmonyPatch]
    public static class Bounty_FindPoint
    {
        private static Type _index;
        private static FieldInfo _buckets, _radius, _x, _z;
        private static MethodInfo _refine;

        private static bool Prepare()
        {
            _index = AccessTools.TypeByName("EpicLoot.Adventure.WorldBiomeIndex");
            return _index != null;
        }

        private static MethodBase TargetMethod() => AccessTools.Method(_index, "TryFindPoint");

        private static bool Prefix(Heightmap.Biome biome, float minRadius, float maxRadius, bool requireBand,
            ref Vector3 point, ref int candidatesTried, ref bool __result)
        {
            if (!BountyLook.InAcceptWindow || !BountyLookConfig.Explored) return true;
            try
            {
                if (_buckets == null)
                {
                    _buckets = AccessTools.Field(_index, "Buckets");
                    _refine = AccessTools.Method(_index, "TryRefineInCell");
                }
                if (_buckets == null || _refine == null) return true;
                var dict = _buckets.GetValue(null) as IDictionary;
                if (dict == null || !dict.Contains(biome)) { point = Vector3.zero; candidatesTried = 0; __result = false; return false; }
                object bucket = dict[biome];
                if (_radius == null)
                {
                    Type bt = bucket.GetType();
                    _radius = AccessTools.Field(bt, "Radius"); _x = AccessTools.Field(bt, "X"); _z = AccessTools.Field(bt, "Z");
                }
                var rad = (float[])_radius.GetValue(bucket);
                var xs = (float[])_x.GetValue(bucket);
                var zs = (float[])_z.GetValue(bucket);

                var cells = new List<int>();
                for (int i = 0; i < rad.Length; i++)
                {
                    if (requireBand && (rad[i] < minRadius || rad[i] > maxRadius)) continue;
                    if (BountyLook.IsExplored(new Vector3(xs[i], 0f, zs[i]))) cells.Add(i);
                }
                for (int i = cells.Count - 1; i > 0; i--)
                {
                    int j = UnityEngine.Random.Range(0, i + 1);
                    int t = cells[i]; cells[i] = cells[j]; cells[j] = t;
                }

                int tried = 0;
                int limit = Mathf.Min(cells.Count, 96);
                for (int pass = 0; pass < 2; pass++)
                {
                    for (int k = 0; k < limit; k++)
                    {
                        int i = cells[k];
                        object[] args = { biome, new Vector2(xs[i], zs[i]), minRadius, maxRadius, requireBand, pass == 0, tried, Vector3.zero };
                        bool ok = (bool)_refine.Invoke(null, args);
                        tried = (int)args[6];
                        if (!ok) continue;
                        Vector3 p = (Vector3)args[7];
                        if (!BountyLook.IsExplored(p)) continue;
                        point = p; candidatesTried = tried; __result = true;
                        Plugin.Log.LogInfo($"{BountyLook.Tag} 探索済みの所に湧かせた: {biome} ({p.x:0},{p.z:0}) 探索済みのマス {cells.Count}・帯={(requireBand ? "内" : "外も")}");
                        return false;
                    }
                }
                point = Vector3.zero; candidatesTried = tried; __result = false;
                Plugin.Log.LogInfo($"{BountyLook.Tag} 探索済みの所に {biome} の適した場所が無かった（探索済みのマス {cells.Count}・帯={(requireBand ? "内" : "外も")}）");
                return false;
            }
            catch (Exception e)
            {
                FirstN.Log("bounty_find", 3, $"{BountyLook.Tag} 湧き場所の絞り込みで落ちたので EpicLoot のままにした: {e.GetType().Name}: {e.Message}");
                return true;
            }
        }
    }

    /// <summary>マスの中で動かした点も探索済みに限る（受けた直後の窓だけ）。</summary>
    [HarmonyPatch]
    public static class Bounty_Candidate
    {
        private static bool Prepare() => AccessTools.TypeByName("EpicLoot.Adventure.WorldBiomeIndex") != null;
        private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("EpicLoot.Adventure.WorldBiomeIndex"), "TryCandidate");

        private static void Postfix(ref bool __result, ref Vector3 point)
        {
            if (!__result || !BountyLook.InAcceptWindow || !BountyLookConfig.Explored) return;
            if (!BountyLook.IsExplored(point)) { __result = false; point = Vector3.zero; }
        }
    }

    // ---------------- task2: 見た目 ----------------

    [HarmonyPatch]
    public static class Bounty_Reinitialize
    {
        private static bool Prepare() => AccessTools.TypeByName("EpicLoot.Adventure.BountyTarget") != null;
        private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("EpicLoot.Adventure.BountyTarget"), "Reinitialize");

        private static void Postfix(Component __instance)
        {
            try { BountyLook.ApplyLook(__instance != null ? __instance.GetComponent<Character>() : null); }
            catch (Exception e) { FirstN.Log("bounty_look", 3, $"{BountyLook.Tag} 見た目の付け直しで落ちた: {e.Message}"); }
        }
    }

    /// <summary>湧いた直後（BountyTarget.Initialize・湧かせた人の端末）: 本命・手下が岩などに埋まっていたら上の面へ出す。</summary>
    [HarmonyPatch]
    public static class Bounty_Spawned
    {
        private static bool Prepare() => AccessTools.TypeByName("EpicLoot.Adventure.BountyTarget") != null;
        private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("EpicLoot.Adventure.BountyTarget"), "Initialize");

        private static void Postfix(Component __instance)
        {
            try { BountyLook.LiftIfBuried(__instance != null ? __instance.gameObject : null, __instance != null ? __instance.GetComponent<Character>() : null, "クエストの対象"); }
            catch (Exception e) { FirstN.Log("bounty_lift", 3, $"{BountyLook.Tag} 埋まりの直しで落ちた: {e.Message}"); }
        }
    }

    /// <summary>宝の地図の箱を置いた直後（TreasureMapChest.Setup）: 箱は地形の高さに置かれる（GetGroundData）ので、岩の中なら上の面へ出す。</summary>
    [HarmonyPatch]
    public static class Bounty_ChestSpawned
    {
        private static bool Prepare() => AccessTools.TypeByName("EpicLoot.Adventure.TreasureMapChest") != null;
        private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("EpicLoot.Adventure.TreasureMapChest"), "Setup");

        private static void Postfix(Component __instance)
        {
            try { BountyLook.LiftIfBuried(__instance != null ? __instance.gameObject : null, null, "宝の地図の箱"); }
            catch (Exception e) { FirstN.Log("bounty_lift_chest", 3, $"{BountyLook.Tag} 箱の埋まりの直しで落ちた: {e.Message}"); }
        }
    }

    /// <summary>クエストの対象は MobRetreat の「離れる」に入れない（V-505 でボス扱いを外したので、ボスの除外から漏れていた）。</summary>
    [HarmonyPatch(typeof(MobRetreat), nameof(MobRetreat.Tick))]
    public static class Bounty_NoRetreat
    {
        private static bool Prefix(MonsterAI ai, ref bool __result)
        {
            try
            {
                bool on = BountyLookConfig.NoRetreat != null && BountyLookConfig.NoRetreat.Value;
                if (!on || ai == null) return true;
                if (BountyRules.RetreatAllowed(BountyLook.IsBountyCreature(ai.GetComponent<Character>()), on)) return true;
                MobRetreat.Cancel(ai);
                __result = false;
                return false;
            }
            catch (Exception) { return true; }
        }
    }

    [HarmonyPatch(typeof(EnemyHud), "TestShow")]
    public static class Bounty_TestShow
    {
        private static void Postfix(Character c, ref bool __result)
        {
            if (__result || BountyLookConfig.HeadBar == null || !BountyLookConfig.HeadBar.Value || c == null) return;
            if (!BountyLook.IsMainTarget(c) || Player.m_localPlayer == null) return;
            float d = BountyLookConfig.ShowDistance.Value;
            if ((c.transform.position - Player.m_localPlayer.transform.position).sqrMagnitude < d * d) __result = true;
        }
    }

    [HarmonyPatch(typeof(EnemyHud), "ShowHud")]
    public static class Bounty_ShowHud
    {
        private static FieldInfo _huds;

        private static void Postfix(EnemyHud __instance, Character c)
        {
            if (BountyLookConfig.HeadBar == null || !BountyLookConfig.HeadBar.Value || c == null || !BountyLook.IsMainTarget(c)) return;
            try
            {
                BountyLook.ApplyLook(c);
                if (_huds == null) _huds = AccessTools.Field(typeof(EnemyHud), "m_huds");
                var dict = _huds?.GetValue(__instance) as IDictionary;
                if (dict == null || !dict.Contains(c)) return;
                object hud = dict[c];
                var gui = AccessTools.Field(hud.GetType(), "m_gui").GetValue(hud) as GameObject;
                if (gui == null) return;
                // 先にボスの形で作られていたら、作り直させる（次のフレームで普通の形で作られる）
                if (__instance.m_baseHudBoss != null && gui.name.StartsWith(__instance.m_baseHudBoss.name, StringComparison.Ordinal))
                {
                    UnityEngine.Object.Destroy(gui);
                    dict.Remove(c);
                    return;
                }
                if (gui.GetComponent<BountyHudMark>() != null) return;
                gui.AddComponent<BountyHudMark>();
                Transform health = gui.transform.Find("Health");
                if (health != null)
                {
                    Vector3 s = health.localScale;
                    health.localScale = new Vector3(s.x * BountyLookConfig.BarScale.Value, s.y, s.z);
                }
                if (BountyHudMark.Hover == null) BountyHudMark.Hover = AccessTools.Field(hud.GetType(), "m_hoverTimer");
            }
            catch (Exception e) { FirstN.Log("bounty_hud", 3, $"{BountyLook.Tag} 体力バーの付け直しで落ちた: {e.Message}"); }
        }
    }

    /// <summary>クエスト対象の体力バーに付ける印。付いたバーは出しっぱなしにする。</summary>
    internal class BountyHudMark : MonoBehaviour
    {
        internal static FieldInfo Hover;
    }

    /// <summary>普通の敵のバーは狙った直後の数秒だけ出る。印の付いたバーは、その時計を毎フレーム 0 に戻して出しっぱなしにする。</summary>
    [HarmonyPatch(typeof(EnemyHud), "UpdateHuds")]
    public static class Bounty_KeepShown
    {
        private static FieldInfo _huds, _gui;
        private static int _mask;

        /// <summary>カメラから体の中心までに岩・地面・建物が無いか。体そのもの（character の層）は光線の層に入れていない。</summary>
        private static bool Clear(Vector3 from, Vector3 to)
        {
            Vector3 d = to - from;
            float len = d.magnitude;
            if (len < 0.1f) return true;
            return !Physics.Raycast(from, d / len, len - 0.3f, _mask);
        }

        private static void Prefix(EnemyHud __instance)
        {
            if (BountyHudMark.Hover == null) return;
            try
            {
                if (_huds == null) _huds = AccessTools.Field(typeof(EnemyHud), "m_huds");
                var dict = _huds?.GetValue(__instance) as IDictionary;
                if (dict == null) return;
                Player me = Player.m_localPlayer;
                Camera cam = Utils.GetMainCamera();
                if (me == null || cam == null) return;
                bool losOn = BountyLookConfig.LineOfSight == null || BountyLookConfig.LineOfSight.Value;
                float show = BountyLookConfig.ShowDistance != null ? BountyLookConfig.ShowDistance.Value : 40f;
                if (_mask == 0) _mask = LayerMask.GetMask("Default", "static_solid", "terrain", "piece", "Default_small", "vehicle");
                foreach (DictionaryEntry e in dict)
                {
                    object hud = e.Value;
                    if (hud == null) continue;
                    if (_gui == null) _gui = AccessTools.Field(hud.GetType(), "m_gui");
                    var gui = _gui.GetValue(hud) as GameObject;
                    bool marked = gui != null && gui.GetComponent<BountyHudMark>() != null;
                    Character c = e.Key as Character;
                    if (!marked || c == null) continue;
                    float sq = (c.transform.position - me.transform.position).sqrMagnitude;
                    bool clear = !losOn || Clear(cam.transform.position, c.GetCenterPoint());
                    if (BountyRules.ForceShow(marked, sq, show, losOn, clear)) BountyHudMark.Hover.SetValue(hud, 0f);
                }
            }
            catch (Exception) { }
        }
    }
}
