using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ステップ（Quickstep）を3回まで続けて出せる・スタミナを段ごとに・後ろ以外の飛距離を3倍に（節 `291_StepChain`・2026-11-21）。
    ///
    /// 作者の言葉:
    ///   「ステップは、3回までは連続で使えるようにしてほしい。」
    ///   「ステップの消費スタミナを最初は3。1秒以内に再度使ったら5、次10みたいにしてほしい。」
    ///   「前ステップが正しく動けていない。後ろへのステップ以外の飛距離を3倍にしよう。」
    ///
    /// ── Quickstep 1.0.15 の作り（逆コンパイルで読んだ）──
    ///   UpdateQuickstep: 回避の予約があり、地面にいて、攻撃中・回避中でなく、`isDashed` が下りていれば、
    ///     スタミナ＝GetDodgeStaminaUse()×Stamina usage multiplier を見て PerformQuickstep。
    ///   Dash（コルーチン）: `isDashed` を立て、Dash time（0.25 秒）の間 力（向き×Dash force 50）を入れ続け、
    ///     そのあと Quickstep cooldown（0.5 秒）待ってから `isDashed` を下ろす＝続けて出せない。
    /// ── ここでやること（ステップを覚えた本人だけ）──
    ///   ① 前のステップから Window 秒以内なら、ダッシュが終わって（m_inDodge が下りて）いれば `isDashed` を下ろして次を出せるようにする。MaxChain 回目の後は Window 秒空くまで出さない。
    ///   ② スタミナは続けた回数で StaminaCosts（3,5,10）。UpdateQuickstep の GetDodgeStaminaUse を差し替え、攻撃を止めてのステップ（StepCancel）も同じ値で判定する。
    ///   ③ 向きが後ろ（視線と反対・内積 −0.5 未満）でなければ、ダッシュの力を ForwardForceMul 倍にする。
    ///   跳び退き（280_Backstep）は Quickstep を通らないので、どれも効かない。
    /// </summary>
    internal static class StepChainConfig
    {
        public const string Section = "291_StepChain";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<int> MaxChain;
        public static ConfigEntry<float> Window;
        public static ConfigEntry<string> StaminaCosts;
        public static ConfigEntry<float> ForwardForceMul;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true, "true で、ステップを続けて出せる・スタミナを段ごとに・後ろ以外の飛距離を伸ばす。サーバーの値が全員に配られる。");
            MaxChain = config.Bind(Section, "MaxChain", 3, new ConfigDescription("続けて出せるステップの回数。", new AcceptableValueRange<int>(1, 10)));
            Window = config.Bind(Section, "Window", 1f, new ConfigDescription("前のステップから何秒以内なら「続けて」とみなすか。", new AcceptableValueRange<float>(0.2f, 5f)));
            StaminaCosts = config.Bind(Section, "StaminaCosts", "10,20,30", "続けた回数ごとのスタミナ（1回目,2回目,3回目…。足りない分は最後の値）。");
            ForwardForceMul = config.Bind(Section, "ForwardForceMul", 3f, new ConfigDescription("後ろ以外へのステップの力の倍率（飛距離）。", new AcceptableValueRange<float>(0.5f, 6f)));
            ServerConfig.Register("stchOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("stchMax", () => MaxChain.Value.ToString());
            ServerConfig.Register("stchWin", () => ServerConfig.Num(Window.Value));
            ServerConfig.Register("stchCost", () => StaminaCosts.Value);
            ServerConfig.Register("stchFwd", () => ServerConfig.Num(ForwardForceMul.Value));
        }

        public static bool On() => Enabled != null && ServerConfig.GetString("stchOn", Enabled.Value ? "1" : "0") == "1";
        public static int Max() => Mathf.Max(1, ServerConfig.GetInt("stchMax", MaxChain.Value));
        public static float Win() => ServerConfig.GetFloat("stchWin", Window.Value);
        public static float Fwd() => ServerConfig.GetFloat("stchFwd", ForwardForceMul.Value);

        public static float Cost(int idx)
        {
            string raw = ServerConfig.GetString("stchCost", StaminaCosts.Value);
            var list = new List<float>();
            foreach (string t in (raw ?? "").Split(','))
                if (float.TryParse(t.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float v)) list.Add(v);
            if (list.Count == 0) return 3f;
            return list[Mathf.Clamp(idx, 0, list.Count - 1)];
        }
    }

    internal static class StepChain
    {
        private static int _idx = -1;     // 今の続きで何回目まで出したか（0 始まり）
        private static float _last = -99f;
        private static FieldInfo _isDashed, _dashForce, _stamMult;
        private static readonly MethodInfo MStam = AccessTools.Method(typeof(Player), "GetDodgeStaminaUse");
        private static readonly AccessTools.FieldRef<Player, Vector3> QDir = AccessTools.FieldRefAccess<Player, Vector3>("m_queuedDodgeDir");
        private static readonly AccessTools.FieldRef<Character, Quaternion> LookYaw = AccessTools.FieldRefAccess<Character, Quaternion>("m_lookYaw");
        private static bool _wasDodging;
        private static float _endAt = -99f;   // 前のダッシュが終わった（m_inDodge が下りた）時刻

        private static float VanillaStam(Player p)
        {
            try { return MStam != null ? (float)MStam.Invoke(p, null) : 10f; } catch { return 10f; }
        }

        private static void Look()
        {
            if (_isDashed != null) return;
            Type qs = AccessTools.TypeByName("Quickstep.Quickstep");
            if (qs == null) return;
            _isDashed = AccessTools.Field(qs, "isDashed");
            _dashForce = AccessTools.Field(qs, "dashForce");
            _stamMult = AccessTools.Field(qs, "dashStaminaMultiplier");
        }

        internal static bool Active(Player p) => StepChainConfig.On() && p != null && p == Player.m_localPlayer && StepCancel.Learned(p);

        /// <summary>次のステップが続きの何回目か（0 始まり）。</summary>
        internal static int NextIndex() => Time.time - _last <= StepChainConfig.Win() ? _idx + 1 : 0;

        /// <summary>次のステップのスタミナ（倍率をかけた後の値）。</summary>
        internal static float NextCost() => StepChainConfig.Cost(NextIndex());

        private static float Entry(FieldInfo f, float dflt)
        {
            try
            {
                object e = f?.GetValue(null);
                if (e?.GetType().GetProperty("Value")?.GetValue(e) is float v) return v;
            }
            catch { }
            return dflt;
        }

        /// <summary>UpdateQuickstep の GetDodgeStaminaUse の代わり（後で倍率がかかるので割っておく）。</summary>
        internal static float BaseCostFor(Player p)
        {
            if (!Active(p)) return VanillaStam(p);
            Look();
            float mult = Entry(_stamMult, 0.6f);
            return NextCost() / (mult > 0.01f ? mult : 1f);
        }

        /// <summary>回避の予約を見る前に呼ぶ。続きの中ならダッシュの待ちを外す。上限を越えたら予約を消す。</summary>
        internal static void BeforeDodge(Player p, ref float queued)
        {
            if (!Active(p)) return;
            bool dodging = p.InDodge();
            if (_wasDodging && !dodging) _endAt = Time.time;
            _wasDodging = dodging;
            if (queued <= 0f) return;
            Look();
            int next = NextIndex();
            if (next >= StepChainConfig.Max())
            {
                queued = 0f;   // 続けられる回数を越えた。Window 秒空くまで出さない
                return;
            }
            // 🔴 前のダッシュは、m_inDodge を下ろした1コマ後に動きの速さを元へ戻す（Quickstep.Dash）。その前に次を始めると、
            //    次のダッシュが「1.5倍の速さ」を元の速さとして控え、終わっても1.5倍のまま残る。なので終わってから 0.06 秒空ける。
            if (next > 0 && !dodging && _endAt > _last && Time.time - _endAt >= 0.06f && _isDashed != null && _isDashed.GetValue(null) is bool d && d)
                _isDashed.SetValue(null, false);
        }

        /// <summary>PerformQuickstep の前に呼ぶ。続きを数え、向きで力を変える。</summary>
        internal static void OnPerform(Player p, ref float dashForceWeapon)
        {
            if (!Active(p)) return;
            Look();
            _idx = NextIndex();
            _last = Time.time;
            Vector3 dir = QDir(p);
            dir.y = 0f;
            // 🔴 2026-11-22: 体の向き（transform.forward）ではなく視線（カメラの向き）で見る。Valheim は移動キーの方へ体を向けるので、
            //   体の向きで見ると、後ろへのステップも「前」になり3倍が掛かり、前へのステップが「後ろ」になって外れることがあった
            //   （録画の測る回 meas_step で、前 0.66m・後ろ 2.35m と逆になった）。決めた形は「視線との内積 −0.5 未満なら後ろ」（V-523）。
            //   GetLookDir（目の向き）は頭の向きで体に遅れてつき、後ろへ走ると振り向き切れないので、カメラの向き（m_lookYaw）を使う。
            Vector3 fwd = LookYaw(p) * Vector3.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.01f) { fwd = p.transform.forward; fwd.y = 0f; }
            bool back = dir.sqrMagnitude > 0.01f && Vector3.Dot(dir.normalized, fwd.normalized) < -0.5f;
            if (!back)
            {
                float f = dashForceWeapon == 0f ? Entry(_dashForce, 50f) : dashForceWeapon;
                dashForceWeapon = f * StepChainConfig.Fwd();
            }
            FirstN.Log("step_chain", 6, $"[StepChain] {_idx + 1} 回目・{(back ? "後ろ" : "前・横")}・力 {dashForceWeapon:0}");
        }
    }

    [HarmonyPatch(typeof(Player), "UpdateDodge")]
    internal static class StepChain_UpdateDodge
    {
        private static readonly AccessTools.FieldRef<Player, float> Queued = AccessTools.FieldRefAccess<Player, float>("m_queuedDodgeTimer");

        [HarmonyPriority(Priority.First + 100)]
        private static void Prefix(Player __instance)
        {
            try
            {
                if (__instance != Player.m_localPlayer) return;
                float q = Queued(__instance);
                StepChain.BeforeDodge(__instance, ref q);
                Queued(__instance) = q;
            }
            catch (Exception e) { FirstN.Log("step_chain_dodge", 3, "[StepChain] 予約の判定で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch]
    internal static class StepChain_PerformQuickstep
    {
        private static bool Prepare() => AccessTools.TypeByName("Quickstep.Quickstep") != null;
        private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("Quickstep.Quickstep"), "PerformQuickstep");

        [HarmonyPriority(Priority.First)]
        private static void Prefix(Player player, ref float dashForceWeapon)
        {
            try { StepChain.OnPerform(player, ref dashForceWeapon); }
            catch (Exception e) { FirstN.Log("step_chain_perform", 3, "[StepChain] ステップの前で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch]
    internal static class StepChain_UpdateQuickstep
    {
        private static readonly MethodInfo Orig = AccessTools.Method(typeof(Player), "GetDodgeStaminaUse");
        private static readonly MethodInfo Repl = AccessTools.Method(typeof(StepChain), nameof(StepChain.BaseCostFor));

        private static bool Prepare() => AccessTools.TypeByName("Quickstep.Quickstep") != null;
        private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("Quickstep.Quickstep"), "UpdateQuickstep");

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            int n = 0;
            foreach (CodeInstruction ci in instructions)
            {
                if (Orig != null && ci.Calls(Orig))
                {
                    ci.opcode = System.Reflection.Emit.OpCodes.Call;
                    ci.operand = Repl;
                    n++;
                }
                yield return ci;
            }
            if (n == 0) Plugin.Log?.LogWarning("[StepChain] UpdateQuickstep に GetDodgeStaminaUse が見つからない（ステップのスタミナは Quickstep のまま）");
        }
    }
}
