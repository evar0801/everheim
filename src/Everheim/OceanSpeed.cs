using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 191_OceanSpeed — 海の速さ。ラベル C1「mod が上げた速さは出口で消す・残す例外なし」（[V-313追記2]・2026-10-29 作者決裁）を、
    /// 走り・歩きの外にある船と泳ぎへ広げる（設計 docs/design/ocean_design.md §5・推奨で進めた＝作者未決裁）。
    ///
    /// 船（Smoothbrain-Sailing 1.1.8 を逆コンパイルして確認・2026-10-30）:
    ///   `Ship.GetSailForce` の後置き `ChangeShipSpeed` が、帆の力に「1 ＋ 舵を取る人の ZDO の "Sailing Skill" × その船の Speed Factor」を掛ける。
    ///   Speed Factor は4隻とも 1.5（cfg の下限 1.0）。SkillsReworked 2.0.0 は属性に割り当てのない技能を持久力に従わせるので、
    ///   持久力100で帆の力 ×2.5（cfg の説明の「1.5倍」とは違う）。→ 同じ入力で割り戻す。掛け算なので後置きの順番に関係なく
    ///   航海の技能の分だけが消える。EpicLoot の石（航行速度）とバニラ（モデルの力の追い風）は残る。船の体力・探索半径も残る。
    /// 泳ぎ（blacks7ar-VikingsDoSwim 1.4.2）:
    ///   `Character.UpdateSwimming` を前置きで置き換え、速さ ＝ (m_swimSpeed ＋ (Max Swim Speed − 1) × 泳ぎの技能) × Lerp(1, 1.5, 泳ぎの技能)
    ///   × (全力キー `_SprintKeyHeld` で 2)。泳ぎの技能＝持久力。バニラは m_swimSpeed のまま（技能はスタミナの減りだけ）。
    ///   → VikingsDoSwim より先の前置きで m_swimSpeed を「この式に入れると元の値が出る値」へ一時的に置き換え、全力キーを false にする
    ///   （全力の ×2 とスタミナ ×3 がどちらも消える）。Finalizer で必ず元に戻す。潜ったとき ÷1.4・重量オーバー ×0.3 の遅くする分は残る。
    /// 🔴 式は版に結びついているので、Sailing 1.1.8・VikingsDoSwim 1.4.2 のときだけ効かせる。違う版なら何もせず、起動ログに1回出す。
    /// </summary>
    internal static class OceanSpeedConfig
    {
        public const string Section = "191_OceanSpeed";

        public static ConfigEntry<bool> ClampShip;
        public static ConfigEntry<bool> ClampSwim;
        public static ConfigEntry<bool> ClampSwimSprint;
        public static ConfigEntry<bool> SelfCheck;
        public static ConfigEntry<bool> SelfCheckSabotage;

        internal static void Bind(ConfigFile config)
        {
            ClampShip = config.Bind(Section, "ClampShip", true,
                "true で、航海 mod（Sailing）の技能が上げる船の速さ（帆の力 ×最大2.5）を消す。船の体力・探索半径・EpicLoot の石・モデルの力は残す。");
            ClampSwim = config.Bind(Section, "ClampSwim", true,
                "true で、泳ぎ mod（VikingsDoSwim）の技能（＝持久力）で上がる泳ぐ速さを消し、本体の泳ぐ速さに戻す。潜る・重量オーバーで遅くなる分は残す。");
            ClampSwimSprint = config.Bind(Section, "ClampSwimSprint", true,
                "true で、泳ぎ mod の全力キー（速さ ×2・スタミナ ×3）を止める。");
            SelfCheck = config.Bind(Section, "SelfCheck", false,
                "検証専用。専用サーバー（複製）でだけ走る。起動後に1回、版・倍率の表・逆算・当たる順を確かめて `[OceanSpeedCheck] PASS|FAIL …` を出す。");
            SelfCheckSabotage = config.Bind(Section, "SelfCheckSabotage", false,
                "検証専用。true の間、割り戻しと逆算をわざと外す（自己検査が FAIL を出せるか確かめるためだけ）。");
            ServerConfig.Register("osShip", () => ClampShip.Value ? "1" : "0");
            ServerConfig.Register("osSwim", () => ClampSwim.Value ? "1" : "0");
            ServerConfig.Register("osSprint", () => ClampSwimSprint.Value ? "1" : "0");
        }

        public static bool ShipOn => ClampShip != null && ServerConfig.GetInt("osShip", ClampShip.Value ? 1 : 0) == 1;
        public static bool SwimOn => ClampSwim != null && ServerConfig.GetInt("osSwim", ClampSwim.Value ? 1 : 0) == 1;
        public static bool SprintOn => ClampSwimSprint != null && ServerConfig.GetInt("osSprint", ClampSwimSprint.Value ? 1 : 0) == 1;
        public static bool Sabotage => SelfCheckSabotage != null && SelfCheckSabotage.Value;
    }

    internal static class OceanSpeed
    {
        internal const string Tag = "[OceanSpeed] ";
        internal const string SailingGuid = "org.bepinex.plugins.sailing", SailingVer = "1.1.8";
        internal const string SwimGuid = "blacks7ar.VikingsDoSwim", SwimVer = "1.4.2";

        private static bool _init;
        internal static Dictionary<string, ConfigEntry<float>> SailFactors;
        internal static ConfigEntry<float> SwimMax;
        internal static FieldInfo SwimSprint;
        internal static bool ShipReady, SwimReady;
        internal static string ShipWhy = "未初期化", SwimWhy = "未初期化";

        internal static string Version(string guid)
        {
            BepInEx.PluginInfo info;
            return BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(guid, out info) && info?.Metadata?.Version != null
                ? info.Metadata.Version.ToString() : null;
        }

        /// <summary>
        /// そのプラグインのアセンブリだけから型を引く。`AccessTools.TypeByName` は全アセンブリを走査し、
        /// 読めない型を持つ mod（MonsterLabZ）で HarmonyX の TypeLoadException の警告を1件増やす。
        /// </summary>
        internal static Type PluginType(string guid, string typeName)
        {
            BepInEx.PluginInfo info;
            if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(guid, out info) || info?.Instance == null) return null;
            return info.Instance.GetType().Assembly.GetType(typeName, false);
        }

        internal static void Init()
        {
            if (_init) return;
            _init = true;
            try
            {
                string v = Version(SailingGuid);
                if (v == null) ShipWhy = "Sailing が入っていない";
                else if (v != SailingVer) ShipWhy = "Sailing の版が " + v + "（式を確かめたのは " + SailingVer + "）。何もしない";
                else
                {
                    Type t = PluginType(SailingGuid, "Sailing.Sailing");
                    FieldInfo f = t != null ? AccessTools.Field(t, "shipSpeedIncrease") : null;
                    SailFactors = f != null ? f.GetValue(null) as Dictionary<string, ConfigEntry<float>> : null;
                    ShipReady = SailFactors != null;
                    ShipWhy = ShipReady ? "Sailing " + v + "・倍率の表 " + SailFactors.Count + " 隻" : "Sailing の倍率の表（shipSpeedIncrease）が見つからない";
                }
            }
            catch (Exception e) { ShipWhy = "船の準備で例外: " + e.Message; ShipReady = false; }
            try
            {
                string v = Version(SwimGuid);
                if (v == null) SwimWhy = "VikingsDoSwim が入っていない";
                else if (v != SwimVer) SwimWhy = "VikingsDoSwim の版が " + v + "（式を確かめたのは " + SwimVer + "）。何もしない";
                else
                {
                    Type t = PluginType(SwimGuid, "VikingsDoSwim.Plugin");
                    FieldInfo max = t != null ? AccessTools.Field(t, "_maxSwimSpeed") : null;
                    SwimSprint = t != null ? AccessTools.Field(t, "_SprintKeyHeld") : null;
                    SwimMax = max != null ? max.GetValue(null) as ConfigEntry<float> : null;
                    SwimReady = SwimMax != null && SwimSprint != null && SwimSprint.FieldType == typeof(bool);
                    SwimWhy = SwimReady ? "VikingsDoSwim " + v + "・Max Swim Speed " + SwimMax.Value.ToString("0.##", CultureInfo.InvariantCulture)
                                        : "VikingsDoSwim の _maxSwimSpeed / _SprintKeyHeld が見つからない";
                }
            }
            catch (Exception e) { SwimWhy = "泳ぎの準備で例外: " + e.Message; SwimReady = false; }
            Plugin.Log.LogInfo(Tag + "191_OceanSpeed 船=" + (ShipReady ? "効かせる" : "効かせない") + "（" + ShipWhy + "） 泳ぎ="
                + (SwimReady ? "効かせる" : "効かせない") + "（" + SwimWhy + "）");
        }

        // ---- 船 ----

        /// <summary>Sailing の後置きが掛けた倍率（1 ＋ 技能 × Speed Factor）。掛けていなければ 1。</summary>
        internal static float SailMultiplier(Ship ship)
        {
            if (!ShipReady || ship == null || ship.m_shipControlls == null) return 1f;
            long user = ship.m_shipControlls.GetUser();
            if (user == 0L) return 1f;
            Player driver = null;
            foreach (Player p in Player.GetAllPlayers())
                if (p != null && p.GetPlayerID() == user) { driver = p; break; }
            if (driver == null) return 1f;
            Piece piece = ship.GetComponent<Piece>();
            ZNetView nv = driver.GetComponent<ZNetView>();
            if (piece == null || nv == null || nv.GetZDO() == null) return 1f;
            return Multiplier(nv.GetZDO().GetFloat("Sailing Skill", 0f), piece.m_name);
        }

        internal static float Multiplier(float skill, string pieceName)
        {
            ConfigEntry<float> f;
            if (SailFactors == null || pieceName == null || !SailFactors.TryGetValue(pieceName, out f) || f == null) return 1f;
            return 1f + skill * (OceanSpeedConfig.Sabotage ? 1f : f.Value);
        }

        internal static void OnSailForce(Ship ship, ref Vector3 result)
        {
            if (!_init) Init();
            if (!ShipReady || !OceanSpeedConfig.ShipOn) return;
            float m = SailMultiplier(ship);
            if (m > 1.0001f) result /= m;
        }

        // ---- 泳ぎ ----

        internal sealed class SwimState { public bool Speed, Sprint, SprintHeld; public float SwimSpeed; }

        /// <summary>VikingsDoSwim 1.4.2 の式（技能の分だけ）。</summary>
        internal static float VdsSpeed(float s, float k, float max) { return (s + (max - 1f) * k) * Mathf.Lerp(1f, 1.5f, k); }

        /// <summary>VdsSpeed に入れると s0 が出る値。</summary>
        internal static float Compensate(float s0, float k, float max)
        {
            if (OceanSpeedConfig.Sabotage) return s0;
            k = Mathf.Clamp01(k);
            return s0 / Mathf.Lerp(1f, 1.5f, k) - (max - 1f) * k;
        }

        internal static SwimState BeforeSwim(Character c)
        {
            Player p = c as Player;
            if (p == null) return null;
            if (!_init) Init();
            if (!SwimReady) return null;
            bool speed = OceanSpeedConfig.SwimOn, sprint = OceanSpeedConfig.SprintOn;
            if (!speed && !sprint) return null;
            var st = new SwimState();
            if (sprint)
            {
                st.SprintHeld = (bool)SwimSprint.GetValue(null);
                if (st.SprintHeld) { SwimSprint.SetValue(null, false); st.Sprint = true; }
            }
            if (speed)
            {
                float k = p.GetSkills().GetSkillFactor(Skills.SkillType.Swim);
                st.SwimSpeed = p.m_swimSpeed;
                p.m_swimSpeed = Compensate(st.SwimSpeed, k, SwimMax.Value);
                st.Speed = true;
            }
            return st;
        }

        internal static void AfterSwim(Character c, SwimState st)
        {
            if (st == null) return;
            Player p = c as Player;
            if (st.Speed && p != null) p.m_swimSpeed = st.SwimSpeed;
            if (st.Sprint && SwimSprint != null) SwimSprint.SetValue(null, st.SprintHeld);
        }
    }

    /// <summary>自己検査（検証専用・専用サーバーだけ・1回の起動で1回）。</summary>
    internal static class OceanSpeedCheck
    {
        private const string Tag = "[OceanSpeedCheck] ";
        private static int _state;   // 0 待ち・1 準備できた・2 済み
        private static float _readyAt;
        private static int _pass, _fail;

        public static void OnSceneUpdate()
        {
            if (_state == 2) return;
            try
            {
                if (OceanSpeedConfig.SelfCheck == null || !OceanSpeedConfig.SelfCheck.Value || ZNet.instance == null) { if (OceanSpeedConfig.SelfCheck != null && !OceanSpeedConfig.SelfCheck.Value) _state = 2; return; }
                if (!ZNet.instance.IsDedicated()) { _state = 2; return; }
                if (ZNetScene.instance == null || ObjectDB.instance == null || ObjectDB.instance.m_items.Count == 0) return;
                if (_state == 0) { _state = 1; _readyAt = Time.realtimeSinceStartup; return; }
                if (Time.realtimeSinceStartup - _readyAt < 3f) return;
                _state = 2;
                RunAll();
            }
            catch (Exception e) { _state = 2; Fail("検査の枠組み", "最後まで走る", e.GetType().Name + ": " + e.Message); }
            Plugin.Log.LogInfo(Tag + "done pass=" + _pass + " fail=" + _fail);
        }

        private static void RunAll()
        {
            OceanSpeed.Init();
            Run("版と表", () => Judge("版と表", "船=効かせる・泳ぎ=効かせる",
                "船=" + (OceanSpeed.ShipReady ? "効かせる" : "効かせない（" + OceanSpeed.ShipWhy + "）")
                + "・泳ぎ=" + (OceanSpeed.SwimReady ? "効かせる" : "効かせない（" + OceanSpeed.SwimWhy + "）")));

            Run("バニラの4隻が表にある", () =>
            {
                var missing = new List<string>();
                foreach (string pf in new[] { "Raft", "Karve", "VikingShip", "VikingShip_Ashlands" })
                {
                    GameObject go = ZNetScene.instance.GetPrefab(pf);
                    Piece pc = go != null ? go.GetComponent<Piece>() : null;
                    if (pc == null || OceanSpeed.SailFactors == null || !OceanSpeed.SailFactors.ContainsKey(pc.m_name)) missing.Add(pf);
                }
                Judge("バニラの4隻が表にある", "無い船 0", "無い船 " + missing.Count + (missing.Count > 0 ? "（" + string.Join(",", missing.ToArray()) + "）" : ""));
            });

            Run("割り戻す倍率が Sailing の cfg と同じ", () =>
            {
                // Sailing 自身の cfg（ConfigFile）から読んだ値と、表から作った倍率を比べる（技能100＝1.0 のとき）。
                BepInEx.PluginInfo info;
                if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(OceanSpeed.SailingGuid, out info) || info.Instance == null) { Skip("割り戻す倍率が Sailing の cfg と同じ", "Sailing が無い"); return; }
                int n = 0, bad = 0;
                GameObject karve = ZNetScene.instance.GetPrefab("Karve");
                string karveName = karve != null && karve.GetComponent<Piece>() != null ? karve.GetComponent<Piece>().m_name : null;
                foreach (KeyValuePair<ConfigDefinition, ConfigEntryBase> kv in info.Instance.Config)
                {
                    if (kv.Key.Section != "2 - Ship Speed" || kv.Key.Key != "Karve Speed Factor") continue;
                    n++;
                    float want = 1f + 1f * Convert.ToSingle(kv.Value.BoxedValue, CultureInfo.InvariantCulture);
                    if (Mathf.Abs(OceanSpeed.Multiplier(1f, karveName) - want) > 0.0001f) bad++;
                }
                Judge("割り戻す倍率が Sailing の cfg と同じ", "Karve 1件・食い違い 0", "Karve " + n + "件・食い違い " + bad,
                    "（倍率 " + OceanSpeed.Multiplier(1f, karveName).ToString("0.###", CultureInfo.InvariantCulture) + "）");
            });

            Run("泳ぎの逆算", () =>
            {
                float max = OceanSpeed.SwimMax != null ? OceanSpeed.SwimMax.Value : 4f;
                int bad = 0;
                foreach (float s0 in new[] { 2f, 3f })
                    foreach (float k in new[] { 0f, 0.25f, 0.5f, 1f })
                        if (Mathf.Abs(OceanSpeed.VdsSpeed(OceanSpeed.Compensate(s0, k, max), k, max) - s0) > 0.0001f) bad++;
                Judge("泳ぎの逆算", "8通りで本体の速さに戻る（外れ 0）", "8通りで本体の速さに戻る（外れ " + bad + "）");
            });

            Run("当たる順", () =>
            {
                MethodBase swim = AccessTools.Method(typeof(Character), "UpdateSwimming");
                MethodBase sail = AccessTools.Method(typeof(Ship), "GetSailForce");
                Patches ps = swim != null ? Harmony.GetPatchInfo(swim) : null;
                Patches pf = sail != null ? Harmony.GetPatchInfo(sail) : null;
                int mine = -1, theirs = -1;
                if (ps != null)
                    foreach (Patch p in ps.Prefixes)
                    {
                        if (p.owner == Plugin.PluginGuid) mine = p.priority;
                        if (p.owner == OceanSpeed.SwimGuid) theirs = p.priority;
                    }
                bool sailMine = false;
                if (pf != null) foreach (Patch p in pf.Postfixes) if (p.owner == Plugin.PluginGuid) sailMine = true;
                Judge("当たる順", "泳ぎは Everheim が先・帆の力に Everheim の後置きあり",
                    "泳ぎは " + (mine > theirs && theirs >= 0 ? "Everheim が先" : "順が違う（Everheim " + mine + "・相手 " + theirs + "）")
                    + "・帆の力に Everheim の後置き" + (sailMine ? "あり" : "なし"));
            });
        }

        private static void Run(string name, Action body)
        {
            try { body(); }
            catch (Exception e) { Fail(name, "最後まで走る", e.GetType().Name + ": " + e.Message); }
        }

        /// <summary>expected と actual を字面で比べる。note は比べずにログへ添えるだけ（倍率など）。</summary>
        private static void Judge(string name, string expected, string actual, string note = "")
        {
            if (expected == actual) { _pass++; Plugin.Log.LogInfo(Tag + "PASS " + name + ": " + actual + note); }
            else Fail(name, expected, actual + note);
        }

        private static void Fail(string name, string expected, string actual)
        {
            _fail++;
            Plugin.Log.LogWarning(Tag + "FAIL " + name + ": 期待=" + expected + " 実測=" + actual);
        }

        private static void Skip(string name, string reason) { Plugin.Log.LogInfo(Tag + "SKIP " + name + ": " + reason); }
    }

    [HarmonyPatch(typeof(Ship), "GetSailForce")]
    public static class Ship_GetSailForce_OceanSpeed
    {
        private static void Postfix(Ship __instance, ref Vector3 __result)
        {
            try { OceanSpeed.OnSailForce(__instance, ref __result); }
            catch (Exception e) { FirstN.Log("oceanspeed_sail", 3, OceanSpeed.Tag + "帆の力の後で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Character), "UpdateSwimming")]
    public static class Character_UpdateSwimming_OceanSpeed
    {
        [HarmonyPriority(Priority.First)]
        [HarmonyBefore(OceanSpeed.SwimGuid)]
        private static void Prefix(Character __instance, ref OceanSpeed.SwimState __state)
        {
            __state = null;
            try { __state = OceanSpeed.BeforeSwim(__instance); }
            catch (Exception e) { FirstN.Log("oceanspeed_swim", 3, OceanSpeed.Tag + "泳ぎの前で落ちた: " + e.Message); }
        }

        private static Exception Finalizer(Character __instance, OceanSpeed.SwimState __state, Exception __exception)
        {
            try { OceanSpeed.AfterSwim(__instance, __state); }
            catch (Exception e) { FirstN.Log("oceanspeed_swim2", 3, OceanSpeed.Tag + "泳ぎの後で落ちた: " + e.Message); }
            return __exception;
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_OceanSpeed
    {
        private static void Postfix() { OceanSpeedCheck.OnSceneUpdate(); }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_OceanSpeed
    {
        private static void Postfix()
        {
            try { OceanSpeed.Init(); }
            catch (Exception e) { Plugin.Log.LogWarning(OceanSpeed.Tag + "準備で落ちた: " + e.Message); }
        }
    }
}
