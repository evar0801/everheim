using System;
using System.Collections;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 左クリックと右クリックに別々の魔法を置く（Dark and Darker 式）。2026-11-26 に枝で PoC → 2026-11-27 に本流へ（作者「6.これもちゃんと分けたい。Everheimに乗せてほしい。」）。
    ///
    /// 作者の言葉（2026-11-26）:「ガードと溜めが重なるのが問題なので、杖を持っている間かつ、魔法の仕組みを変えるのが良いんじゃない？」
    ///   「DADみたいに左クリックにセットする魔法と右クリックにセットする魔法で二つ用意するのはどう？」
    ///
    /// 作り（最小の形・推奨で決めた）:
    ///   ・左クリック＝今までどおり（呪文帳で選んでいる魔法＝1枠目。選んでいなければ杖に元から付いている魔法）。
    ///   ・右クリック＝2枠目の魔法（Player.m_customData の everheim_magic_active2）。魔法の杖を持つか素手で（2026-11-30 作者
    ///     「杖の魔法巻物の魔法どちらも素手で打てる左右両方ね」）、2枠目に習得済みの魔法が入っている間だけ、右クリックはガードではなく「押して溜め・離して撃つ」になる。
    ///   ・中身: Player.SetControls の前で、右ボタン（Block）を攻撃の押し続け（attackHold）へ付け替え、撃ち終わるまで
    ///     MagicBook.GetActive が2枠目を返すようにする（MagicCast の「選んでいる習得済みの魔法を仮の杖で撃つ」道をそのまま使う）。
    ///   ・先に押した方が勝つ。溜めている方を離して撃ち、攻撃が終わるまで、もう片方のボタンは読まない。
    ///   ・2枠目が空・魔法の杖でも素手でもない（剣・弓・ハンマー等）・設定が off なら、右クリックは今までどおりガード（MagicOverGuard の直しもそのまま）。
    /// 2枠目の決め方（PoC）: コンソール `everheim_dualspell set <id>|clear|swap|status`、または SwapKey（既定は空）で1枠目と2枠目を入れ替える。
    ///   呪文帳の画面には、まだ右の枠が無い。
    /// </summary>
    internal static class DualSpellConfig
    {
        public const string Section = "306_DualSpell";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<KeyboardShortcut> SwapKey;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true,
                "魔法の杖を持つか素手で、右の枠に魔法を入れている間は、右クリックをガードではなく右の枠の魔法の溜めと発射にする。false で右クリックはガードのまま。各自の端末の設定。");
            SwapKey = c.Bind(Section, "SwapKey", KeyboardShortcut.Empty,
                "左の枠（呪文帳で選んでいる魔法）と右の枠の魔法を入れ替えるキー。空なら使わない。");
        }
    }

    internal static class DualSpell
    {
        public const string Tag = "[DualSpell]";
        public const string ActiveKey2 = "everheim_magic_active2";

        // 道（Decide の戻り値の十の位）
        internal const int RouteVanilla = 0;   // 触らない（右はガード）
        internal const int RouteLeft = 1;      // 左の入力をそのまま通し、ガードは捨てる
        internal const int RouteRight = 2;     // 右を攻撃の押し続けへ付け替え、右の枠の魔法にする
        internal const int RouteRightTail = 3; // 右を離した後、撃ち終わるまで右の枠のまま・入力は読まない
        internal const int RouteWait = 4;      // 押したままのボタンを離すまで待つ（入力は読まない・ガードもしない）

        // 押している方（Decide の戻り値の一の位）。3・4＝撃ち終わった後も押したままのボタン（離して押し直すまで溜めない）
        internal const int ModeNone = 0, ModeLeft = 1, ModeRight = 2, ModeHeldRight = 3, ModeHeldLeft = 4;

        /// <summary>
        /// 判断（ゲームの外で試験する）。戻り値＝道×10＋次の押している方。
        /// on: 設定。charged: 枠の魔法を撃てる手（魔法の杖か素手）。ready: 右の枠に習得済みの魔法がある。left/right: 攻撃・ガードのボタンを押している。
        /// mode: 前のこまの押している方。drawTime: m_attackDrawTime（-1＝離すまで溜めない・0＝溜めていない・正＝溜めている）。inAttack: 攻撃の最中。
        /// 2026-11-27 作者「6.これもちゃんと分けたい。」: 片方を撃ち終わった後、押し続けていたもう片方では溜めを始めない（押し直したときだけ始まる）。
        /// </summary>
        internal static int Decide(bool on, bool charged, bool ready, bool left, bool right, int mode, float drawTime, bool inAttack)
        {
            if (!on || !charged || !ready) return RouteVanilla * 10 + ModeNone;
            if (mode == ModeRight)
            {
                if (right) return RouteRight * 10 + ModeRight;
                if (drawTime > 0f || inAttack) return RouteRightTail * 10 + ModeRight;   // 離したこまで撃ち、撃ち終わるまで右の枠
                if (left) return RouteWait * 10 + ModeHeldLeft;                           // 右の間ずっと押していた左は、離すまで読まない
            }
            else if (mode == ModeLeft)
            {
                if (left || drawTime > 0f) return RouteLeft * 10 + ModeLeft;
                if (right) return RouteWait * 10 + ModeHeldRight;                         // 左の間ずっと押していた右は、離すまで読まない
            }
            else if (mode == ModeHeldRight)
            {
                if (left && !inAttack) return RouteLeft * 10 + ModeLeft;                  // 新しく押した左は使える
                if (right) return RouteWait * 10 + ModeHeldRight;
            }
            else if (mode == ModeHeldLeft)
            {
                if (right && !inAttack) return RouteRight * 10 + ModeRight;
                if (left) return RouteWait * 10 + ModeHeldLeft;
            }
            if (left) return RouteLeft * 10 + ModeLeft;                       // 同時に押し始めたら左
            if (right) return inAttack ? RouteWait * 10 + ModeHeldRight : RouteRight * 10 + ModeRight;
            return RouteLeft * 10 + ModeNone;
        }

        // ---- 状態（自分の端末の自分だけ） ----
        private static int _mode;
        private static bool _scope;
        /// <summary>撃った回数と、そのとき右の枠だったか（確かめる用）。</summary>
        internal static int RightFires;
        internal static string LastRoute = "";

        internal static bool Scope => _scope;

        internal static string Get2(Player p)
        {
            if (p == null || p.m_customData == null) return "";
            return p.m_customData.TryGetValue(ActiveKey2, out string v) && v != null ? v : "";
        }

        internal static void Set2(Player p, string id)
        {
            if (p == null || p.m_customData == null) return;
            if (string.IsNullOrEmpty(id)) p.m_customData.Remove(ActiveKey2);
            else p.m_customData[ActiveKey2] = id;
            MagicCast.InvalidateCurrent();
        }

        internal static bool Ready(Player p)
        {
            string id = Get2(p);
            return id.Length > 0 && MagicSpells.Find(id) != null && MagicBook.IsLearned(p, id);
        }

        private static void SetScope(bool on)
        {
            if (_scope == on) return;
            _scope = on;
            MagicCast.InvalidateCurrent();
        }

        internal static void Apply(Player p, ref bool attack, ref bool attackHold, ref bool block, ref bool blockHold)
        {
            bool on = DualSpellConfig.Enabled != null && DualSpellConfig.Enabled.Value && MagicConfig.On;
            bool charged = on && !p.InPlaceMode() && MagicCast.SlotHands(p);
            bool ready = charged && Ready(p);
            int code = Decide(on, charged, ready, attackHold, blockHold, _mode, MagicCharge.DrawTime(p), p.InAttack());
            int route = code / 10;
            int prev = _mode;
            _mode = code % 10;
            switch (route)
            {
                case RouteVanilla:
                    SetScope(false);
                    // 右の枠が空でも、素手で左の枠の魔法を溜めている間はガードより魔法を先にする（杖では MagicCharge の MagicOverGuard が同じことをする）
                    if (charged && (attackHold || MagicCharge.DrawTime(p) > 0f) && MagicCast.ActiveSpell(p) != null && ScrollCast.IsBare(MagicCast.HeldStaff(p)))
                    { block = false; blockHold = false; }
                    break;
                case RouteLeft:
                    SetScope(false);
                    block = false; blockHold = false;
                    break;
                case RouteRight:
                    SetScope(true);
                    attack = block; attackHold = true;
                    block = false; blockHold = false;
                    if (prev != ModeRight) FirstN.Log("dual_right", 5, $"{Tag} DUALSPELL_RIGHT 右クリックで右の枠の魔法を溜め始めた（{Get2(p)}）");
                    break;
                case RouteRightTail:
                    SetScope(true);
                    attack = false; attackHold = false;
                    block = false; blockHold = false;
                    break;
                case RouteWait:
                    SetScope(false);
                    attack = false; attackHold = false;
                    block = false; blockHold = false;
                    break;
            }
            LastRoute = route.ToString(CultureInfo.InvariantCulture);
        }

        internal static void Swap(Player p)
        {
            string a = MagicBook.GetActive(p), b = Get2(p);
            if (b.Length > 0 && !MagicBook.IsLearned(p, b)) b = "";
            MagicBook.SetActive(p, b);
            Set2(p, a);
            Plugin.Log.LogInfo($"{Tag} DUALSPELL_SWAP 左「{(b.Length > 0 ? b : "杖の魔法")}」・右「{(a.Length > 0 ? a : "空＝ガード")}」");
        }
    }

    /// <summary>右ボタンの付け替え。GuardInput（First）と録画の差し込み（Normal）の後に読む。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.SetControls))]
    public static class DualSpell_Player_SetControls
    {
        [HarmonyPriority(Priority.Low)]
        private static void Prefix(Player __instance, ref bool attack, ref bool attackHold, ref bool block, ref bool blockHold)
        {
            try
            {
                if (__instance != Player.m_localPlayer) return;
                DualSpell.Apply(__instance, ref attack, ref attackHold, ref block, ref blockHold);
            }
            catch (Exception e) { FirstN.Log("dual_ctrl", 3, $"{DualSpell.Tag} 入力の付け替えで落ちた: {e.Message}"); }
        }
    }

    /// <summary>右の枠で撃っている間だけ、「選んでいる魔法」を右の枠にする（MagicCast.Resolve がここを読む）。</summary>
    [HarmonyPatch(typeof(MagicBook), nameof(MagicBook.GetActive))]
    public static class DualSpell_MagicBook_GetActive
    {
        private static void Postfix(Player p, ref string __result)
        {
            if (!DualSpell.Scope || p == null || p != Player.m_localPlayer) return;
            string id = DualSpell.Get2(p);
            if (id.Length > 0) __result = id;
        }
    }

    /// <summary>撃った瞬間に、右の枠だったかを数える（確かめる用）。</summary>
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.StartAttack))]
    public static class DualSpell_Humanoid_StartAttack
    {
        private static void Postfix(Humanoid __instance, bool __result)
        {
            if (!__result || !DualSpell.Scope || __instance != Player.m_localPlayer) return;
            DualSpell.RightFires++;
            FirstN.Log("dual_fire", 5, $"{DualSpell.Tag} DUALSPELL_FIRE 右の枠の魔法を撃った（{DualSpell.Get2((Player)__instance)}）");
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class DualSpell_Player_Update
    {
        private static void Postfix(Player __instance)
        {
            try
            {
                if (__instance != Player.m_localPlayer || DualSpellConfig.SwapKey == null) return;
                KeyboardShortcut k = DualSpellConfig.SwapKey.Value;
                if (k.MainKey == KeyCode.None || !k.IsDown()) return;
                if (global::Console.IsVisible() || TextInput.IsVisible() || Menu.IsVisible() || InventoryGui.IsVisible()) return;
                DualSpell.Swap(__instance);
            }
            catch (Exception e) { FirstN.Log("dual_key", 3, $"{DualSpell.Tag} 入れ替えのキーで落ちた: {e.Message}"); }
        }
    }

    /// <summary>
    /// everheim_dualspell [status|set &lt;id&gt;|clear|swap|probe [&lt;右の id&gt;] [#名前]]
    /// probe（devcommands のときだけ・検証用）: ①右だけ押して離す（右の枠を撃つ・ガードが立たない）②左だけ（左の枠）③右を押したまま左も押す（右が勝つ）
    ///   ④設定 off で右（ガードが立つ・右の枠は撃たない＝比べる相手）。結果はログの1行「DUALSPELL @名前 PASS|FAIL …」。
    /// </summary>
    internal static class DualSpellCommands
    {
        private static bool _busy;

        internal static void Install()
        {
            new Terminal.ConsoleCommand("everheim_dualspell", "[status|set <id>|clear|swap|probe] 右クリックの魔法（2枠目）", args =>
            {
                Player p = Player.m_localPlayer;
                if (p == null) { args.Context.AddString("プレイヤーがいない"); return; }
                string sub = args.Length > 1 ? args[1].ToLowerInvariant() : "status";
                string a2 = args.Length > 2 && !args[2].StartsWith("#") ? args[2] : "";
                string mark = "";
                for (int i = 1; i < args.Length; i++) if (args[i].StartsWith("#")) mark = "@" + args[i].Substring(1) + " ";
                switch (sub)
                {
                    case "set":
                        if (a2.Length == 0 || MagicSpells.Find(a2) == null || !MagicBook.IsLearned(p, a2)) { Say(args, "選べない（知らない ID か、習得していない）: " + a2); return; }
                        DualSpell.Set2(p, a2); Say(args, "右の枠: " + a2); return;
                    case "clear":
                        DualSpell.Set2(p, ""); Say(args, "右の枠を空にした（右クリックはガード）"); return;
                    case "swap":
                        DualSpell.Swap(p); return;
                    case "probe":
                        if (!(Terminal.m_cheat || Player.m_debugMode)) { args.Context.AddString("devcommands のときだけ使える"); return; }
                        if (_busy) { Plugin.Log.LogInfo($"DUALSPELL {mark}INFO 測っている途中（断った）"); return; }
                        p.StartCoroutine(Probe(p, a2, mark));
                        return;
                    default:
                        Say(args, $"左「{MagicBook.GetActive(p)}」・右「{DualSpell.Get2(p)}」・右が使える={DualSpell.Ready(p)}・撃てる手={MagicCast.SlotHands(p)}・設定={DualSpellConfig.Enabled.Value}");
                        return;
                }
            });
        }

        private static void Say(Terminal.ConsoleEventArgs args, string s)
        {
            args.Context.AddString(s);
            Plugin.Log.LogInfo(DualSpell.Tag + " " + s);
        }

        private static string PickRight(Player p, ItemDrop.ItemData held)
        {
            MagicSpell own = MagicSpells.OfItem(held);
            foreach (MagicSpellInfo s in MagicSpells.All())
            {
                if (s.Kind != MagicSpellKind.Staff || (own != null && s.Id == own.Info.Id) || !MagicBook.IsLearned(p, s.Id)) continue;
                MagicSpell sp = MagicSpells.Find(s.Id);
                if (sp == null || sp.Secondary || sp.IsSummon || sp.Shared == null || sp.Shared.m_attack == null || sp.Shared.m_attack.m_loopingAttack) continue;
                return s.Id;
            }
            return "";
        }

        private static void Fill(Player p)
        {
            try { p.AddEitr(999f); p.AddStamina(9999f); } catch (Exception) { }
        }

        private static string FiredId()
        {
            return MagicCast.LastCast(out MagicSpellInfo s, out _) && s != null ? s.Id : "-";
        }

        /// <summary>1つの押し方を回す。戻り: 右の枠で撃った回数・ガードが立ったこま・最後に撃った魔法。</summary>
        private static IEnumerator Press(Player p, bool right, bool leftToo, float hold, int[] outCounts, string[] outFired)
        {
            int fires0 = DualSpell.RightFires, casts0 = MagicCast.CastCount, blockFrames = 0;
            SkillRecorderMagicChargeState.ForceBlockHold = right;
            SkillRecorderMagicChargeState.ForceAttackHold = !right;
            float t0 = Time.time;
            while (Time.time - t0 < hold)
            {
                Fill(p);
                yield return null;
                if (leftToo && Time.time - t0 > 0.3f) SkillRecorderMagicChargeState.ForceAttackHold = true;
                if (p.IsBlocking()) blockFrames++;
            }
            SkillRecorderMagicChargeState.ForceBlockHold = false;
            SkillRecorderMagicChargeState.ForceAttackHold = false;
            t0 = Time.time;
            while (Time.time - t0 < 2.0f) { Fill(p); yield return null; }
            outCounts[0] = DualSpell.RightFires - fires0;
            outCounts[1] = blockFrames;
            outCounts[2] = MagicCast.CastCount - casts0;
            outFired[0] = FiredId();
        }

        private static IEnumerator Probe(Player p, string right, string mark)
        {
            _busy = true;
            bool keepOn = DualSpellConfig.Enabled.Value;
            string keep2 = DualSpell.Get2(p), keep1 = MagicBook.GetActive(p);
            ItemDrop.ItemData held = p.GetCurrentWeapon();
            string wn = held?.m_dropPrefab != null ? held.m_dropPrefab.name : "?";
            var r = new int[4][]; var f = new string[4][];
            for (int i = 0; i < 4; i++) { r[i] = new int[3]; f[i] = new string[1]; }
            string own = "", why = "";
            try
            {
                if (!MagicCharge.IsCharged(held)) { why = "溜めの杖を持っていない（" + wn + "）"; yield break; }
                if (right.Length == 0) right = PickRight(p, held);
                if (right.Length == 0 || !MagicBook.IsLearned(p, right)) { why = "右の枠に置ける習得済みの杖の魔法が無い（先に everheim_magic learn all）"; yield break; }
                own = MagicSpells.OfItem(held)?.Info.Id ?? "";
                MagicBook.SetActive(p, "");
                DualSpell.Set2(p, right);
                DualSpellConfig.Enabled.Value = true;
                yield return Press(p, true, false, 2.5f, r[0], f[0]);    // ① 右だけ
                yield return Press(p, false, false, 2.5f, r[1], f[1]);   // ② 左だけ
                yield return Press(p, true, true, 2.5f, r[2], f[2]);     // ③ 右を押したまま左も
                DualSpellConfig.Enabled.Value = false;
                yield return Press(p, true, false, 1.5f, r[3], f[3]);    // ④ 設定 off で右（ガード）
            }
            finally
            {
                SkillRecorderMagicChargeState.ForceAttackHold = false;
                SkillRecorderMagicChargeState.ForceBlockHold = false;
                DualSpellConfig.Enabled.Value = keepOn;
                DualSpell.Set2(p, keep2);
                MagicBook.SetActive(p, keep1);
                _busy = false;
                if (why.Length > 0) Plugin.Log.LogInfo($"DUALSPELL {mark}FAIL {why}");
            }
            if (why.Length > 0) yield break;
            bool ok1 = r[0][0] == 1 && r[0][1] == 0 && f[0][0] == right;
            bool ok2 = r[1][0] == 0 && r[1][2] >= 1 && f[1][0] == own;
            bool ok3 = r[2][0] == 1 && r[2][1] == 0 && f[2][0] == right && r[2][2] == 1;
            bool ok4 = r[3][0] == 0 && r[3][1] > 0;
            bool ok = ok1 && ok2 && ok3 && ok4;
            Plugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture,
                "DUALSPELL {0}{1} {2} 左={3} 右={4} | ①右だけ: 右で撃った={5} ガードのこま={6} 撃った魔法={7} | ②左だけ: 右で撃った={8} 撃った数={9} 撃った魔法={10}" +
                " | ③右＋左: 右で撃った={11} ガードのこま={12} 撃った数={13} 撃った魔法={14} | ④off で右: 右で撃った={15} ガードのこま={16}",
                mark, ok ? "PASS" : "FAIL", wn, own, right,
                r[0][0], r[0][1], f[0][0], r[1][0], r[1][2], f[1][0], r[2][0], r[2][1], r[2][2], f[2][0], r[3][0], r[3][1]));
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    public static class Terminal_InitTerminal_DualSpell
    {
        private static void Postfix()
        {
            try { DualSpellCommands.Install(); }
            catch (Exception e) { FirstN.Log("dual_cmd", 3, $"{DualSpell.Tag} コマンドの登録で落ちた: {e.Message}"); }
        }
    }
}
