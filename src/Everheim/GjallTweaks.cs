using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ギャル（`Gjall`）の調整（霧の地④・T3）。
    ///   - 見つける距離（`BaseAI.m_viewRange` / `m_hearRange`）を倍率で伸ばす
    ///   - HP（`Character.m_health`）を倍率で上げる
    ///   - 1回に生むティックの数を倍率で増やす
    ///   - 生むティックの星を抑える（既定: 星なし 90%・星1 10%・星2以上 0%）
    ///   - 攻撃が届く距離・弾・ダメージ・毒は触らない（攻撃は別担当 T6）
    ///
    /// ティックを生む仕組みは prefab を静的に読めないため、起動時に Gjall の攻撃から
    /// `Attack.m_attackProjectile` / `m_spawnOnTrigger` → `Projectile.m_spawnOnHit` / `m_randomSpawnOnHit`
    /// / `SpawnAbility.m_spawnPrefab` を辿って「Tick を直接生む物」を探し、その個数を書き換える。
    /// </summary>
    internal static class GjallTweaksConfig
    {
        public const string Section = "81_Gjall";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> DetectRangeMultiplier;
        public static ConfigEntry<float> HealthMultiplier;
        public static ConfigEntry<float> TickCountMultiplier;
        public static ConfigEntry<float> TickStar1Chance;
        public static ConfigEntry<float> TickStar2Chance;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "ギャルの見つける距離・HP・生むティックの数と星を調整する。攻撃（弾・ダメージ・毒）と攻撃の届く距離は触らない。");

            DetectRangeMultiplier = config.Bind(Section, "DetectRangeMultiplier", 2f,
                new ConfigDescription("見つける距離（視覚 m_viewRange・聴覚 m_hearRange）の倍率。1 でバニラのまま。",
                    new AcceptableValueRange<float>(0.5f, 5f)));

            HealthMultiplier = config.Bind(Section, "HealthMultiplier", 1.5f,
                new ConfigDescription("HP の倍率。1 でバニラのまま。",
                    new AcceptableValueRange<float>(0.5f, 5f)));

            TickCountMultiplier = config.Bind(Section, "TickCountMultiplier", 2f,
                new ConfigDescription("1回に生むティックの数の倍率。1 でバニラのまま。",
                    new AcceptableValueRange<float>(1f, 5f)));

            TickStar1Chance = config.Bind(Section, "TickStar1Chance", 0.1f,
                new ConfigDescription("ギャルが生んだティックが星1になる確率（0〜1）。",
                    new AcceptableValueRange<float>(0f, 1f)));

            TickStar2Chance = config.Bind(Section, "TickStar2Chance", 0f,
                new ConfigDescription("ギャルが生んだティックが星2になる確率（0〜1）。星3以上にはならない。",
                    new AcceptableValueRange<float>(0f, 1f)));

            ServerConfig.Register("gjEnabled", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("gjDetect", () => ServerConfig.Num(DetectRangeMultiplier.Value));
            ServerConfig.Register("gjHp", () => ServerConfig.Num(HealthMultiplier.Value));
            ServerConfig.Register("gjTicks", () => ServerConfig.Num(TickCountMultiplier.Value));
            ServerConfig.Register("gjStar1", () => ServerConfig.Num(TickStar1Chance.Value));
            ServerConfig.Register("gjStar2", () => ServerConfig.Num(TickStar2Chance.Value));
        }

        public static bool IsOn()
        {
            return Enabled != null && ServerConfig.GetInt("gjEnabled", Enabled.Value ? 1 : 0) == 1;
        }
    }

    internal static class GjallTweaks
    {
        public const string GjallPrefab = "Gjall";
        public const string TickPrefab = "Tick";

        /// <summary>ギャルの星抑えを付けたティックの印（ZDO）。値は決めた星（level）。</summary>
        public static readonly int ZdoKey = "EverheimGjallTickLevel".GetStableHashCode();

        /// <summary>Tick を直接生む物（Projectile / SpawnAbility を持つ prefab）の名前。</summary>
        public static readonly HashSet<string> TickSpawners = new HashSet<string>();

        /// <summary>いま「ギャル由来の Tick を生んでいる最中」か（入れ子の深さ）。</summary>
        public static int SpawnDepth;

        public static bool IsTick(Character c)
        {
            return c != null && Utils.GetPrefabName(c.gameObject) == TickPrefab;
        }

        public static int RollTickLevel()
        {
            float s1 = ServerConfig.GetFloat("gjStar1", GjallTweaksConfig.TickStar1Chance.Value);
            float s2 = ServerConfig.GetFloat("gjStar2", GjallTweaksConfig.TickStar2Chance.Value);
            float r = UnityEngine.Random.value;
            if (r < s2) return 3;          // level 3 = 星2
            if (r < s2 + s1) return 2;     // level 2 = 星1
            return 1;                      // level 1 = 星なし
        }
    }

    /// <summary>
    /// 🔴 prefab へ当てる処理（HP・見つける距離・ティックの数）。
    ///
    /// **バニラの値を控えて、そこから毎回計算し直す（冪等）。**
    /// ServerConfig.cs の注意どおり、`ZNetScene.Awake` の時点ではまだサーバーの値が届いていないことがある。
    /// そこで Awake で一度当て、`ZNetScene.Update`（1秒おき）で「当てた値の組」が変わっていたら当て直す。
    /// 旧版は `_done` で2回目以降を読まなかったため、手元の設定で固まっていた（敵対レビュー・高）。
    /// </summary>
    internal static class GjallApply
    {
        private static float _origHealth = -1f;
        private static float _origView = -1f, _origHear = -1f;
        [NoCarry] private static readonly Dictionary<Projectile, int> _origSpawnCount = global::Everheim.Orig.Shared("GjallTweaks._origSpawnCount", () => new Dictionary<Projectile, int>());
        [NoCarry] private static readonly Dictionary<Projectile, int> _origRandomCount = global::Everheim.Orig.Shared("GjallTweaks._origRandomCount", () => new Dictionary<Projectile, int>());
        [NoCarry] private static readonly Dictionary<SpawnAbility, int> _origMin = global::Everheim.Orig.Shared("GjallTweaks._origMin", () => new Dictionary<SpawnAbility, int>());
        [NoCarry] private static readonly Dictionary<SpawnAbility, int> _origMax = global::Everheim.Orig.Shared("GjallTweaks._origMax", () => new Dictionary<SpawnAbility, int>());

        /// <summary>最後に当てた値の組（null = まだ当てていない）。</summary>
        private static string _appliedSig;
        private static float _nextCheck;

        private static string Signature(out bool on, out float hpMul, out float rangeMul, out float tickMul)
        {
            on = GjallTweaksConfig.IsOn();
            hpMul = on ? ServerConfig.GetFloat("gjHp", GjallTweaksConfig.HealthMultiplier.Value) : 1f;
            rangeMul = on ? ServerConfig.GetFloat("gjDetect", GjallTweaksConfig.DetectRangeMultiplier.Value) : 1f;
            tickMul = on ? ServerConfig.GetFloat("gjTicks", GjallTweaksConfig.TickCountMultiplier.Value) : 1f;
            return (on ? "1" : "0") + "|" + ServerConfig.Num(hpMul) + "|" + ServerConfig.Num(rangeMul) + "|" + ServerConfig.Num(tickMul);
        }

        public static void OnAwake(ZNetScene scene)
        {
            _appliedSig = null;
            Ensure(scene, "ワールドに入った時点");
        }

        public static void OnUpdate(ZNetScene scene)
        {
            if (Time.time < _nextCheck) return;
            _nextCheck = Time.time + 1f;
            Ensure(scene, ServerConfig.HasServerValues ? "サーバーの値が届いたので当て直した" : "設定が変わったので当て直した");
        }

        private static void Ensure(ZNetScene scene, string why)
        {
            if (scene == null || GjallTweaksConfig.Enabled == null) return;
            bool on; float hpMul, rangeMul, tickMul;
            string sig = Signature(out on, out hpMul, out rangeMul, out tickMul);
            if (sig == _appliedSig) return;
            // 一度も当てておらず、無効なら何もしない（バニラのまま）。
            if (_appliedSig == null && !on) { _appliedSig = sig; return; }

            GameObject go = scene.GetPrefab(GjallTweaks.GjallPrefab);
            if (go == null)
            {
                FirstN.Log("gjall_noprefab", 1, "[Everheim/ギャル] prefab 'Gjall' が見つからないので何もしない。");
                _appliedSig = sig;
                return;
            }
            bool first = _appliedSig == null;
            Apply(go, hpMul, rangeMul, tickMul, on);
            _appliedSig = sig;
            if (!first)
                Plugin.Log.LogInfo("[Everheim/ギャル] " + why + "（" + (on ? "有効" : "無効＝バニラへ戻した") + "）。");
        }

        private static void Apply(GameObject go, float hpMul, float rangeMul, float tickMul, bool on)
        {
            // --- HP（控えたバニラ値 × 倍率） ---
            string hpText = "（Character が無い）";
            Character ch = go.GetComponent<Character>();
            if (ch != null)
            {
                _origHealth = global::Everheim.Orig.Get(global::Everheim.Orig.Key(ch, "m_health"), ch.m_health);
                float before = ch.m_health;
                ch.m_health = _origHealth * hpMul;
                hpText = $"{ServerConfig.Num(before)}→{ServerConfig.Num(ch.m_health)}（バニラ {ServerConfig.Num(_origHealth)}）";
            }

            // --- 見つける距離 ---
            string rangeText = "（BaseAI が無い）";
            BaseAI ai = go.GetComponent<BaseAI>();
            if (ai != null)
            {
                _origView = global::Everheim.Orig.Get(global::Everheim.Orig.Key(ai, "m_viewRange"), ai.m_viewRange); _origHear = global::Everheim.Orig.Get(global::Everheim.Orig.Key(ai, "m_hearRange"), ai.m_hearRange);
                float v0 = ai.m_viewRange, h0 = ai.m_hearRange;
                ai.m_viewRange = _origView * rangeMul;
                ai.m_hearRange = _origHear * rangeMul;
                rangeText = $"視覚 {ServerConfig.Num(v0)}→{ServerConfig.Num(ai.m_viewRange)}・聴覚 {ServerConfig.Num(h0)}→{ServerConfig.Num(ai.m_hearRange)}";
            }

            // --- 1回に生むティック ---
            var tickTexts = new List<string>();
            var seen = new HashSet<GameObject>();
            if (on) GjallTweaks.TickSpawners.Clear();
            Humanoid hum = go.GetComponent<Humanoid>();
            if (hum != null)
            {
                foreach (GameObject item in AttackItems(hum))
                {
                    ItemDrop drop = item != null ? item.GetComponent<ItemDrop>() : null;
                    if (drop == null) continue;
                    var shared = drop.m_itemData.m_shared;
                    foreach (Attack atk in new[] { shared.m_attack, shared.m_secondaryAttack })
                    {
                        if (atk == null) continue;
                        Walk(atk.m_attackProjectile, tickMul, seen, tickTexts, 0);
                        Walk(atk.m_spawnOnTrigger, tickMul, seen, tickTexts, 0);
                    }
                }
            }
            string tickText = tickTexts.Count > 0
                ? string.Join(" / ", tickTexts)
                : "（Tick を生む物が見つからない＝触っていない）";

            Plugin.Log.LogInfo($"[Everheim/ギャル] 当てた HP {hpText}・見つける距離 {rangeText}・1回に生むティック {tickText}");
            if (on && tickTexts.Count == 0)
                Plugin.Log.LogWarning("[Everheim/ギャル] ティックを生む仕組みが攻撃から辿れなかった。数と星の抑えは効いていない。");
        }

        private static IEnumerable<GameObject> AttackItems(Humanoid hum)
        {
            if (hum.m_defaultItems != null) foreach (var g in hum.m_defaultItems) yield return g;
            if (hum.m_randomWeapon != null) foreach (var g in hum.m_randomWeapon) yield return g;
            if (hum.m_randomSets != null)
                foreach (var set in hum.m_randomSets)
                    if (set?.m_items != null) foreach (var g in set.m_items) yield return g;
        }

        /// <summary>Tick を直接生む物を探して、その個数を「控えたバニラ値 × 倍率」にする（前→後は実値を読む）。</summary>
        private static void Walk(GameObject go, float mul, HashSet<GameObject> seen, List<string> texts, int depth)
        {
            if (go == null || depth > 4 || !seen.Add(go))
                return;
            string name = Utils.GetPrefabName(go);

            foreach (Projectile p in go.GetComponentsInChildren<Projectile>(true))
            {
                if (p.m_spawnOnHit != null)
                {
                    if (Utils.GetPrefabName(p.m_spawnOnHit) == GjallTweaks.TickPrefab)
                    {
                        int orig;
                        if (!_origSpawnCount.TryGetValue(p, out orig)) { orig = p.m_spawnCount; _origSpawnCount[p] = orig; }
                        int before = p.m_spawnCount;
                        p.m_spawnCount = Mathf.Max(1, Mathf.RoundToInt(orig * mul));
                        GjallTweaks.TickSpawners.Add(name);
                        texts.Add($"{name}.m_spawnCount {before}→{p.m_spawnCount}（バニラ {orig}）");
                    }
                    else
                    {
                        Walk(p.m_spawnOnHit, mul, seen, texts, depth + 1);
                    }
                }
                if (p.m_randomSpawnOnHit != null && p.m_randomSpawnOnHit.Count > 0)
                {
                    bool hasTick = false;
                    foreach (GameObject r in p.m_randomSpawnOnHit)
                    {
                        if (r == null) continue;
                        if (Utils.GetPrefabName(r) == GjallTweaks.TickPrefab) hasTick = true;
                        else Walk(r, mul, seen, texts, depth + 1);
                    }
                    if (hasTick)
                    {
                        int orig;
                        if (!_origRandomCount.TryGetValue(p, out orig)) { orig = p.m_randomSpawnOnHitCount; _origRandomCount[p] = orig; }
                        int before = p.m_randomSpawnOnHitCount;
                        p.m_randomSpawnOnHitCount = Mathf.Max(1, Mathf.RoundToInt(orig * mul));
                        GjallTweaks.TickSpawners.Add(name);
                        texts.Add($"{name}.m_randomSpawnOnHitCount {before}→{p.m_randomSpawnOnHitCount}（バニラ {orig}）");
                    }
                }
            }

            foreach (SpawnAbility sa in go.GetComponentsInChildren<SpawnAbility>(true))
            {
                if (sa.m_spawnPrefab == null) continue;
                bool hasTick = false;
                foreach (GameObject s in sa.m_spawnPrefab)
                {
                    if (s == null) continue;
                    if (Utils.GetPrefabName(s) == GjallTweaks.TickPrefab) hasTick = true;
                    else Walk(s, mul, seen, texts, depth + 1);
                }
                if (hasTick)
                {
                    // 🔴 `Random.Range(int min, int max)` は max を含まない（SpawnAbility.Spawn の実物）。
                    //    数の幅をそのまま倍にする。
                    int mn0, mx0;
                    if (!_origMin.TryGetValue(sa, out mn0)) { mn0 = sa.m_minToSpawn; _origMin[sa] = mn0; }
                    if (!_origMax.TryGetValue(sa, out mx0)) { mx0 = sa.m_maxToSpawn; _origMax[sa] = mx0; }
                    int mn = sa.m_minToSpawn, mx = sa.m_maxToSpawn;
                    sa.m_minToSpawn = Mathf.Max(1, Mathf.RoundToInt(mn0 * mul));
                    sa.m_maxToSpawn = Mathf.Max(sa.m_minToSpawn, Mathf.RoundToInt(mx0 * mul));
                    GjallTweaks.TickSpawners.Add(name);
                    texts.Add($"{name}.m_minToSpawn {mn}→{sa.m_minToSpawn}・m_maxToSpawn {mx}→{sa.m_maxToSpawn}（バニラ {mn0}〜{mx0}）");
                }
            }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_GjallTweaks
    {
        private static void Postfix(ZNetScene __instance)
        {
            try { GjallApply.OnAwake(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/ギャル] 81_Gjall の適用に失敗した: {e}"); }
        }
    }

    /// <summary>サーバーの値が後から届いたときに当て直す（1秒おきに値の組を比べるだけ）。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_GjallTweaks
    {
        private static void Postfix(ZNetScene __instance)
        {
            try { GjallApply.OnUpdate(__instance); }
            catch (Exception e) { FirstN.Log("gjall_upd", 3, $"[Everheim/ギャル] 当て直しに失敗した: {e.Message}"); }
        }
    }

    /// <summary>Projectile 経路: Tick を生む弾の SpawnOnHit の間だけ「ギャル由来」の印を立てる。</summary>
    [HarmonyPatch(typeof(Projectile), "SpawnOnHit")]
    public static class Projectile_SpawnOnHit_GjallTick
    {
        private static void Prefix(Projectile __instance, out bool __state)
        {
            __state = GjallTweaksConfig.IsOn() && __instance != null
                      && GjallTweaks.TickSpawners.Contains(Utils.GetPrefabName(__instance.gameObject));
            if (__state) GjallTweaks.SpawnDepth++;
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) GjallTweaks.SpawnDepth--;
            return __exception;
        }
    }

    /// <summary>SpawnAbility 経路: コルーチン Spawn の1歩ごとに印を立てる。</summary>
    [HarmonyPatch]
    public static class SpawnAbility_Spawn_GjallTick
    {
        private static MethodBase TargetMethod()
        {
            return AccessTools.EnumeratorMoveNext(AccessTools.Method(typeof(SpawnAbility), "Spawn"));
        }

        private static void Prefix(object __instance, out bool __state)
        {
            __state = false;
            if (!GjallTweaksConfig.IsOn() || GjallTweaks.TickSpawners.Count == 0)
                return;
            SpawnAbility sa = Traverse.Create(__instance).Field("<>4__this").GetValue<SpawnAbility>();
            if (sa != null && GjallTweaks.TickSpawners.Contains(Utils.GetPrefabName(sa.gameObject)))
            {
                __state = true;
                GjallTweaks.SpawnDepth++;
            }
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state) GjallTweaks.SpawnDepth--;
            return __exception;
        }
    }

    /// <summary>
    /// 生まれた Tick に星を決めて ZDO に印を付ける。
    /// 🔴 印を付けるのは所有者で、まだ星が決まっていない（ZDO の level が無い）個体だけ。
    /// </summary>
    [HarmonyPatch(typeof(Character), "Awake")]
    public static class Character_Awake_GjallTick
    {
        private static void Postfix(Character __instance, ZNetView ___m_nview)
        {
            if (GjallTweaks.SpawnDepth <= 0 || !GjallTweaks.IsTick(__instance))
                return;
            if (___m_nview == null || !___m_nview.IsValid() || !___m_nview.IsOwner())
                return;
            ZDO zdo = ___m_nview.GetZDO();
            if (zdo == null || zdo.GetInt(ZDOVars.s_level, -1) != -1)
                return;

            int level = GjallTweaks.RollTickLevel();
            zdo.Set(GjallTweaks.ZdoKey, level);
            __instance.SetLevel(level);
        }
    }

    /// <summary>
    /// 🔴 星の抑えを CreatureLevels の抽選の**後**に効かせる。
    /// `Character_SetLevel_RollStars.Prefix`（CreatureLevels.cs・Priority 既定 400）が level を振り直した後に、
    /// この Prefix（Priority.Last = 0）が走り、印の付いた Tick の level を決めた値へ戻す。
    /// </summary>
    [HarmonyPatch(typeof(Character), nameof(Character.SetLevel))]
    public static class Character_SetLevel_GjallTick
    {
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(Character __instance, ref int level, ZNetView ___m_nview)
        {
            if (!GjallTweaksConfig.IsOn() || !GjallTweaks.IsTick(__instance))
                return;
            if (___m_nview == null || !___m_nview.IsValid())
                return;
            ZDO zdo = ___m_nview.GetZDO();
            if (zdo == null)
                return;
            int fixedLevel = zdo.GetInt(GjallTweaks.ZdoKey, -1);
            if (fixedLevel >= 1)
                level = fixedLevel;
        }
    }
}
