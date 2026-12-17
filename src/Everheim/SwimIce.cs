using System;
using System.Globalization;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 192_SwimIce — 極北の割れた氷の間で潜って抜けられるようにする・潜水のスタミナを活力で緩やかにする
    /// （2026-11-18 作者「極北で割れた氷の間に挟まって死にそうになったらしい。水の中を泳げるようにしてほしいのと、
    ///   活力のステータスを上げるとわざわざ表記しなくていいけど、潜水時のスタミナ消費量を下げたい。緩やかにする感じ。」）。
    ///
    /// 挟まる筋（推定。ゲーム 1.0 と blacks7ar-VikingsDoSwim 1.4.2 を ilspycmd で読んだ・氷の海での再現はしていない）:
    ///   ・バニラの `Character.OnCollisionStay` は、足元から体の半径以内・体の中心より下で触れた面を、法線の上下を問わず
    ///     （`normal.y < 0` なら符号を返す）「地面」に数える。水に浮いている間（足が水面の 1.5m 下）に氷の塊の側面・底の角へ
    ///     触れると、そこが地面になり `IsOnGround()` が真になる。
    ///   ・VikingsDoSwim の潜水は `Character.CustomFixedUpdate` の前置きで「潜るキー かつ 水の中 かつ 地面に立っていない かつ 泳いでいる」
    ///     ときだけ潜る深さを足し、地面に立っていると潜る深さを 1.5 へ戻す。→ 氷に触れている間は Ctrl を押しても潜れない。
    ///   ・水から上がるには、泳いでいる間は深さが「潜る深さ − 0.4」を切るまで歩きに戻らず、ジャンプは浮力の式に吸われる。
    ///     氷の縁が水面より高いと上がれない。潜って氷の下をくぐることも、上がることもできず、泳ぐたびにスタミナが減り、
    ///     0 になると毎秒 最大体力の 1/20 の溺れのダメージ（極北では濡れで体温も速く下がる＝180_DeepNorth）。
    ///
    /// 直し方（VikingsDoSwim は置き換えず、上に乗せる）:
    ///   ① 極北で・泳いでいて・潜るキーを押している間だけ、最後に触れた「地面」が地形（Heightmap）でも船でも生き物でもないなら、
    ///     VikingsDoSwim より先の前置きで `m_lastGroundTouch` を 0.3 にする（VikingsDoSwim 自身が潜っている間にしている値と同じ）。
    ///     これで氷に触れていても潜水が始まり、氷の下をくぐって開いた水面へ泳いで出られる。キーを放せば何もしない
    ///     （氷に触れて休む・歩いて上がる、は今までどおり）。
    ///   ② 潜っている間（潜る深さ > 2.2＝VikingsDoSwim の潜水の線）に `Player.OnSwimming` の中で減るスタミナに
    ///     1 ÷ (1 ＋ 活力 × VigDivePct ÷ 100) を掛ける（既定 1%: 活力10で約 −9%・25で −20%・50で −33%・100で半分）。
    ///     減り方は下がり続けるが 0 にはならない。画面には何も出さない（作者「わざわざ表記しなくていい」）。
    ///   どちらもローカルのプレイヤーだけ（スタミナも接地もその人の端末が持つ）。
    /// </summary>
    internal static class SwimIceConfig
    {
        public const string Section = "192_SwimIce";
        public static ConfigEntry<bool> DiveNearIce;
        public static ConfigEntry<bool> DeepNorthOnly;
        public static ConfigEntry<float> VigDivePct;

        public static void Bind(ConfigFile config)
        {
            DiveNearIce = config.Bind(Section, "DiveNearIce", true,
                "true で、泳いでいて潜るキー（VikingsDoSwim の Dive Hotkey）を押している間は、氷などの塊に触れていても地面と見なさず、潜水を始められるようにする。");
            DeepNorthOnly = config.Bind(Section, "DeepNorthOnly", true,
                "true で、上の DiveNearIce を極北の中だけで効かせる。false で、どの海でも効かせる（岩に触れたまま潜れるようになる）。");
            VigDivePct = config.Bind(Section, "VigDivePct", 1f,
                "活力 1点あたり、潜水中のスタミナの減りの割る数に足す %（減り ×1÷(1＋活力×この値÷100)）。0 で効かせない。");
            ServerConfig.Register("siDive", () => DiveNearIce.Value ? "1" : "0");
            ServerConfig.Register("siDn", () => DeepNorthOnly.Value ? "1" : "0");
            ServerConfig.Register("siVig", () => VigDivePct.Value.ToString(CultureInfo.InvariantCulture));
        }

        public static bool DiveOn => DiveNearIce != null && ServerConfig.GetInt("siDive", DiveNearIce.Value ? 1 : 0) == 1;
        public static bool NorthOnly => DeepNorthOnly == null || ServerConfig.GetInt("siDn", DeepNorthOnly.Value ? 1 : 0) == 1;
        public static float VigPct
        {
            get
            {
                if (VigDivePct == null) return 0f;
                string s = ServerConfig.GetString("siVig", null);
                float v;
                return s != null && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : VigDivePct.Value;
            }
        }
    }

    internal static class SwimIce
    {
        internal const string Tag = "[SwimIce] ";
        /// <summary>VikingsDoSwim が「潜っている」とみなす潜る深さの線（CharacterPatch の 2.2f）。</summary>
        internal const float DiveLine = 2.2f;

        internal static readonly AccessTools.FieldRef<Character, float> LastGroundTouch =
            AccessTools.FieldRefAccess<Character, float>("m_lastGroundTouch");
        internal static readonly AccessTools.FieldRef<Character, Rigidbody> Body =
            AccessTools.FieldRefAccess<Character, Rigidbody>("m_body");

        /// <summary>いま Player.OnSwimming の中か（その中で減るスタミナだけを緩める）。</summary>
        internal static bool InSwim;

        private static bool _init;
        private static ConfigEntry<KeyCode> _diveKey;
        private static float _lastLog = -999f;

        private static void Init()
        {
            if (_init) return;
            _init = true;
            string why;
            try
            {
                Type t = OceanSpeed.PluginType(OceanSpeed.SwimGuid, "VikingsDoSwim.Plugin");
                FieldInfo f = t != null ? AccessTools.Field(t, "_diveHotkey") : null;
                _diveKey = f != null ? f.GetValue(null) as ConfigEntry<KeyCode> : null;
                why = _diveKey != null ? "VikingsDoSwim " + OceanSpeed.Version(OceanSpeed.SwimGuid) + " の潜るキー " + _diveKey.Value
                                       : "VikingsDoSwim の潜るキーが見つからない（左 Ctrl で代える）";
            }
            catch (Exception e) { why = "潜るキーの準備で例外: " + e.Message + "（左 Ctrl で代える）"; }
            Plugin.Log.LogInfo(Tag + "192_SwimIce " + why);
        }

        private static bool DiveHeld()
        {
            if (!_init) Init();
            return Input.GetKey(_diveKey != null ? _diveKey.Value : KeyCode.LeftControl);
        }

        /// <summary>
        /// ① CustomFixedUpdate の前（VikingsDoSwim の前置きより先）。氷に触れて「地面に立っている」になっているのを、
        /// 潜るキーを押している間だけ外す。
        /// </summary>
        internal static void BeforeFixed(Character c)
        {
            Player p = c as Player;
            if (p == null || p != Player.m_localPlayer || !SwimIceConfig.DiveOn) return;
            if (!p.InWater() || !p.IsSwimming()) return;
            if (SwimIceConfig.NorthOnly && p.GetCurrentBiome() != Heightmap.Biome.DeepNorth) return;
            if (LastGroundTouch(p) >= 0.2f) return;                       // 地面に触れていない（IsOnGround の線）
            float depth = p.GetLiquidLevel() - p.transform.position.y;
            if (depth <= Mathf.Max(0f, p.m_swimDepth - 0.4f)) return;     // 浮いていない（足が着く浅さ）
            Collider g = p.GetLastGroundCollider();
            if (g == null) return;
            if (g.GetComponent<Heightmap>() != null) return;              // 海底の地形は今までどおり地面
            Rigidbody rb = g.attachedRigidbody;
            if (rb != null && rb.GetComponent<Ship>() != null) return;    // 船
            if (g.GetComponentInParent<Character>() != null) return;      // 生き物
            if (!DiveHeld()) return;

            LastGroundTouch(p) = 0.3f;
            Rigidbody body = Body(p);
            if (body != null && body.IsSleeping()) body.WakeUp();         // 寝ている体も IsOnGround を真にする

            if (Time.time - _lastLog > 10f)
            {
                _lastLog = Time.time;
                Plugin.Log.LogInfo(Tag + "氷などに触れたまま潜る: 触れていた物 " + g.gameObject.name + "（層 "
                    + LayerMask.LayerToName(g.gameObject.layer) + "）・水深 " + depth.ToString("0.00", CultureInfo.InvariantCulture));
            }
        }

        /// <summary>② 潜水中のスタミナの減りに掛ける数（1 ÷ (1 ＋ 活力 × % ÷ 100)）。</summary>
        internal static float DiveMultiplier(Player p)
        {
            float pct = SwimIceConfig.VigPct;
            if (pct <= 0f) return 1f;
            SkillState st = SkillSystem.Of(p);
            int vig = st != null ? st.Attrs[(int)Attr.Vigor] : 0;
            return vig > 0 ? Multiplier(vig, pct) : 1f;
        }

        internal static float Multiplier(int vigor, float pctPerPoint) => 1f / (1f + Mathf.Max(0, vigor) * pctPerPoint * 0.01f);
    }

    [HarmonyPatch(typeof(Character), nameof(Character.CustomFixedUpdate))]
    internal static class SwimIce_CustomFixedUpdate
    {
        [HarmonyPriority(Priority.First)]   // VikingsDoSwim の前置き（Normal）より先
        private static void Prefix(Character __instance)
        {
            try { SwimIce.BeforeFixed(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(SwimIce.Tag + "潜りの手助けで例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Player), "OnSwimming")]
    internal static class SwimIce_OnSwimming
    {
        [HarmonyPriority(Priority.First)]   // VikingsDoSwim の前置き（元を飛ばす）より先に印を立てる
        private static void Prefix(Player __instance) { SwimIce.InSwim = __instance == Player.m_localPlayer; }

        private static Exception Finalizer(Exception __exception) { SwimIce.InSwim = false; return __exception; }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.UseStamina))]
    internal static class SwimIce_UseStamina
    {
        private static void Prefix(Player __instance, ref float __0)
        {
            if (!SwimIce.InSwim || __0 <= 0f || __instance != Player.m_localPlayer) return;
            if (__instance.m_swimDepth <= SwimIce.DiveLine) return;   // 水面を泳いでいるときは今までどおり
            __0 *= SwimIce.DiveMultiplier(__instance);
        }
    }
}
