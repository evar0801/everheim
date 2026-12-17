using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using Valheim.SettingsGui;

namespace Everheim
{
    /// <summary>
    /// 122_Dodge — 回避のキーを設定画面で変えられるようにし、回避かステップかを枠で選ぶ（2026-11-18）。
    ///
    /// 作者の言葉:「altキーの回避の場所を変えたいのに変えられないのつらい。それと、回避系という専用のアクティブスキルと同じ感じで
    ///   変えられるようにしない？回避かステップどちらにするか選ばせたい。」
    ///
    /// ① 回避のキー
    ///   Alt の回避は DodgeShortcut（Searica）の自前のキー（ConfigEntry&lt;KeyCode&gt;）で、ZInput の外にあった。
    ///   Valheim 1.0 には同じ働きのバニラのボタン AltDodge（設定の「サブ回避」・既定は空）がある
    ///   （PlayerController が GetButtonDown("AltDodge") を SetControls の dodge へ渡し、移動の向き＝止まっていれば視線の向きへ Dodge）。
    ///   なので回避のキーはバニラの AltDodge 1つにまとめる:
    ///     ・AltDodge の既定を DefaultKey（左Alt）にする（ZInput.AddButton の前置き。初期設定に戻すでも左Alt）。
    ///     ・空のまま保存している人は、最初の1回だけ DodgeShortcut のキー（無ければ既定）を AltDodge へ移す（PlayerPrefs の印）。
    ///     ・DodgeShortcut のキーはいつも None に保つ。🔴 2つのキーから同じ回避が入ると、Quickstep は回避の予約（m_queuedDodgeTimer）が
    ///       残っているのを「2回押し」と見て前転に化ける（Quickstep 1.0.15 の SkipToDodge を逆コンパイルで確認）。
    ///     ・設定画面の「サブ回避」の行の名前を「回避」にし、DodgeShortcut の画面の案内（Dodge のキーの表示）は AltDodge のキーを出す。
    /// ② 回避の仲間（2026-11-19 作り直し）
    ///   作者の言葉:「ステップを回避枠としてアクティブスキルに含めるのはあっているけど、ローリングとステップはどちらかしか使えないようにしたい。
    ///     要は、ローリングという名前のアクティブスキルを作る。中身はバニラの回避で。…専用スロット3つって感じだけど、4つにして、
    ///     一つを初期設定altキーにして事実上の回避スキルの立ち位置にしよう。そして、この仕組みにしたら人によっては回避を付けずにスキルを付けるかもしれないじゃん？」
    ///   ・回避の仲間＝ローリング（バニラの回避・誰でも持っている）・ステップ（Quickstep・SP で覚える）・縮地（SkillRanks.cs）。アクティブとして枠に載せる。
    ///   ・枠は4つ（Z・X・C と、回避のキー＝AltDodge）。4つ目の既定はローリング。回避の仲間は4つの枠を通して1つだけ載る（ActiveBar.Set）。
    ///   ・回避の入り口（回避のキー・盾を構えてジャンプ・しゃがんでジャンプ）は Player.Dodge に集まる。前置きで、載っている回避の仲間を見る:
    ///       無い → 回避しない／縮地 → 縮地を出してバニラの回避はしない／ローリング・ステップ → そのまま（ステップかは QuickstepGate が UseStep を見る）。
    ///   ・回避のキーは4つ目の枠のキー。4つ目に回避の仲間でないアクティブ（挑発など）を載せたら、回避のキーでそれを出す（Player.SetControls の前置き）。
    ///   ・Quickstep の「2回押しで前転」は、ステップとローリングを両方使えてしまうので cfg で切る（shudnal.Quickstep.cfg の Dodge on double click = false）。
    ///   ・前の「回避 ⇄ ステップ」の選び（Player.m_customData の everheim.dodge）は、出てきたときに1回だけ4つ目の枠へ写す。
    /// </summary>
    internal static class DodgeConfig
    {
        public const string Section = "122_Dodge";
        public static ConfigEntry<bool> Unify;
        public static ConfigEntry<string> DefaultKey;
        public static ConfigEntry<bool> NoStepWhenSlowed;

        public static void Bind(ConfigFile c)
        {
            Unify = c.Bind(Section, "UseVanillaDodgeKey", true,
                "true で、回避のキーをバニラの AltDodge（設定 → キーボードとマウス の「回避」の行）にまとめる。DodgeShortcut のキーは None に保つ（2つから入ると Quickstep が前転に化けるため）。各自の端末の設定。");
            DefaultKey = c.Bind(Section, "DefaultKey", "leftAlt",
                "回避（AltDodge）の既定のキー（Input System のキーの名前。例 leftAlt・v）。空ならバニラのまま（キーなし）。新しく始める人と「初期設定に戻す」に効く。");
            NoStepWhenSlowed = c.Bind(Section, "NoStepWhenSlowed", true,
                "true で、装備の移動速度がマイナスの間はステップを出さない（回避はバニラの前転になる）。跳び退きは止めない（2026-11-25 作者「ステップを移動速度が-%に切っていると使用できなくなるように制限をかけたい。バッグステップは大丈夫。」）。サーバーの値が全員に配られる。");
            ServerConfig.Register("dcNoStepSlow", () => NoStepWhenSlowed.Value ? "1" : "0");
        }

        public static bool On() => Unify != null && Unify.Value;
    }

    internal static class DodgeChoice
    {
        internal const string Tag = "[Everheim/回避]";
        internal const string DataKey = "everheim.dodge";
        internal const string Button = "AltDodge";
        private const string MovedMarker = "Everheim.AltDodgeMoved1";

        // ------------------------------------------------ 回避の仲間

        internal const string Roll = "roll";
        private const string MovedSlotMarker = "everheim.dodge4";

        /// <summary>回避の仲間か（ローリング・ステップ・縮地）。</summary>
        internal static bool IsDodge(string id) =>
            string.Equals(id, Roll, StringComparison.OrdinalIgnoreCase) || string.Equals(id, PassiveIds.Step, StringComparison.OrdinalIgnoreCase)
            || string.Equals(id, SkillCatalog.Shukuchi, StringComparison.OrdinalIgnoreCase)
            || string.Equals(id, SkillCatalog.Backstep, StringComparison.OrdinalIgnoreCase)   // 跳び退き（Backstep.cs・2026-11-21）
            || (SkillBar.Find(id)?.Dodge ?? false);   // 登録の口で回避の仲間として載せた技（SkillBar.cs・2026-11-21）

        /// <summary>枠に載っている回避の仲間（無ければ null）。仕組みが切ってあればローリング。</summary>
        internal static string Equipped(SkillState st)
        {
            if (st == null) return Roll;
            // 2026-11-21: 4つ目（回避のキー）だけを見る。前は4つの枠のどれでもよく、Z に回避・4つ目に挑発を載せると、Alt は挑発・ガード＋スペースは回避と分かれていた。
            SkillEntry e = ActiveBar.ActiveOn(st, ActiveBar.DodgeSlot);
            return e != null && IsDodge(e.Id) ? e.Id : null;
        }

        /// <summary>Z・X・C に載っている回避の仲間を4つ目へ移し、4つ目に載っている回避でない物は Z・X・C の空きへ移す（2026-11-21 の決まりの前の保存）。</summary>
        internal static void FixSlots(Player p)
        {
            SkillState st = SkillSystem.Of(p);
            if (st == null) return;
            bool changed = false;
            string four = ActiveBar.IdAt(st, ActiveBar.DodgeSlot);
            if (four != null && !IsDodge(four))
            {
                st.Zxc[ActiveBar.DodgeSlot] = ActiveBar.Empty;
                for (int i = 0; i < ActiveBar.DodgeSlot; i++) if (ActiveBar.IdAt(st, i) == null) { st.Zxc[i] = four; break; }
                four = null;
                changed = true;
            }
            for (int i = 0; i < ActiveBar.DodgeSlot; i++)
            {
                string z = ActiveBar.IdAt(st, i);
                if (z == null || !IsDodge(z)) continue;
                st.Zxc[i] = null;
                if (four == null || (string.Equals(four, Roll, StringComparison.OrdinalIgnoreCase) && !string.Equals(z, Roll, StringComparison.OrdinalIgnoreCase))) { st.Zxc[ActiveBar.DodgeSlot] = string.Equals(z, Roll, StringComparison.OrdinalIgnoreCase) ? null : z; four = z; }
                changed = true;
            }
            if (!changed) return;
            SkillSystem.Save(p, st);
            Plugin.Log.LogInfo($"{Tag} 回避の仲間を4つ目の枠へまとめた（{string.Join(",", st.Zxc.Select(z => z ?? "-"))}）");
        }

        /// <summary>このプレイヤーの回避をステップにするか（ステップを覚えていて、枠に載せている）。</summary>
        internal static bool UseStep(Player p, SkillState st) =>
            p != null && st != null && st.Step && string.Equals(Equipped(st), PassiveIds.Step, StringComparison.OrdinalIgnoreCase);

        /// <summary>前の「回避 ⇄ ステップ」の選び（everheim.dodge）を、1回だけ4つ目の枠へ写す。</summary>
        internal static void MoveOldChoice(Player p)
        {
            SkillState st = SkillSystem.Of(p);
            if (st == null || p.m_customData == null || p.m_customData.ContainsKey(MovedSlotMarker)) return;
            p.m_customData[MovedSlotMarker] = "1";
            bool roll = p.m_customData.TryGetValue(DataKey, out string v) && v == "roll";
            if (st.Step && !roll && st.Zxc[ActiveBar.DodgeSlot] == null && ActiveBar.SlotOf(st, PassiveIds.Step) < 0)
            {
                st.Zxc[ActiveBar.DodgeSlot] = PassiveIds.Step;
                SkillSystem.Save(p, st);
                Plugin.Log.LogInfo($"{Tag} 前の選び（ステップ）を4つ目の枠へ写した");
            }
        }

        private static readonly System.Reflection.MethodInfo DodgeM = AccessTools.Method(typeof(Player), "Dodge");
        private static readonly AccessTools.FieldRef<Character, Vector3> MoveDir = AccessTools.FieldRefAccess<Character, Vector3>("m_moveDir");
        private static readonly AccessTools.FieldRef<Character, Vector3> LookDir = AccessTools.FieldRefAccess<Character, Vector3>("m_lookDir");

        /// <summary>Z・X・C に載せた回避の仲間を出す（バニラのしゃがみジャンプと同じ向き＝動いている向き、止まっていれば見ている向き）。</summary>
        internal static bool Fire(Player p, out string why)
        {
            why = "";
            if (p.IsAttached() || p.InEmote()) { why = "busy"; return false; }
            Vector3 dir = MoveDir(p);
            if (dir.magnitude < 0.1f) { dir = LookDir(p); dir.y = 0f; dir.Normalize(); }
            DodgeM.Invoke(p, new object[] { dir });
            return true;
        }

        // ------------------------------------------------ 回避のキー

        internal static string DefaultPath()
        {
            string k = DodgeConfig.DefaultKey?.Value?.Trim();
            return string.IsNullOrEmpty(k) ? null : "<Keyboard>/" + k;
        }

        /// <summary>枠と画面の案内に出す、今の回避のキー。</summary>
        internal static string KeyLabel()
        {
            try
            {
                if (DodgeConfig.On())
                {
                    string s = Localization.instance?.GetBoundKeyString(Button, true);
                    return string.IsNullOrEmpty(s) ? "-" : s;
                }
                ConfigEntry<KeyCode> e = ShortcutEntry();
                return e == null ? "-" : KeyBindText.Show(KeyValueKind.KeyCode, e.Value);
            }
            catch { return "-"; }
        }

        private static ConfigEntry<KeyCode> _ds;
        private static bool _dsLooked;

        /// <summary>DodgeShortcut の回避のキー（入っていなければ null）。</summary>
        internal static ConfigEntry<KeyCode> ShortcutEntry()
        {
            if (_dsLooked) return _ds;
            if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("Searica.Valheim.DodgeShortcut", out var info) || info?.Instance?.Config == null) return null;
            _dsLooked = true;
            foreach (var kv in info.Instance.Config)
                if (kv.Key.Key == "DodgeShortcut" && kv.Value is ConfigEntry<KeyCode> e) { _ds = e; break; }
            return _ds;
        }

        /// <summary>空のまま保存している人の AltDodge を、最初の1回だけ埋める。DodgeShortcut のキーは毎回 None へ。</summary>
        /// <param name="late">全 mod の読み込みが済んだ後（出てきたとき）。それより前は DodgeShortcut が見つかったときだけ移す（自分で変えたキーを既定で潰さない）。</param>
        internal static void Settle(ZInput zi, bool late)
        {
            if (!DodgeConfig.On() || zi == null) return;
            ConfigEntry<KeyCode> ds = ShortcutEntry();
            if (PlayerPrefs.GetInt(MovedMarker, 0) == 0 && (ds != null || late))
            {
                ZInput.ButtonDef def = zi.GetButtonDef(Button);
                if (def != null)
                {
                    string now = def.GetActionPath(true) ?? "";
                    string to = ds != null && ds.Value != KeyCode.None ? PathOf(ds.Value) : null;
                    if (to == null) to = DefaultPath();
                    PlayerPrefs.SetInt(MovedMarker, 1);
                    if (to != null && (now.Length == 0 || now.EndsWith("/none", StringComparison.OrdinalIgnoreCase)))
                    {
                        def.Rebind(to);
                        zi.Save();
                        Plugin.Log.LogInfo($"{Tag} 回避のキーをバニラの AltDodge へ移した: {to}（最初の1回だけ）");
                    }
                }
            }
            if (ds != null && ds.Value != KeyCode.None)
            {
                KeyCode before = ds.Value;
                ds.Value = KeyCode.None;   // DodgeShortcut は SaveOnConfigSet＝true。画面の案内は SettingChanged で書き直され、下の後置きが AltDodge のキーにする
                Plugin.Log.LogInfo($"{Tag} DodgeShortcut のキーを {before} → None（回避は AltDodge の1つだけにする）");
            }
            DodgeHint.Refresh();
        }

        /// <summary>Unity の KeyCode → Input System のパス。読めないものは null。</summary>
        internal static string PathOf(KeyCode k)
        {
            if (k >= KeyCode.A && k <= KeyCode.Z) return "<Keyboard>/" + k.ToString().ToLowerInvariant();
            if (k >= KeyCode.Alpha0 && k <= KeyCode.Alpha9) return "<Keyboard>/" + (int)(k - KeyCode.Alpha0);
            if (k >= KeyCode.Keypad0 && k <= KeyCode.Keypad9) return "<Keyboard>/numpad" + (int)(k - KeyCode.Keypad0);
            if (k >= KeyCode.F1 && k <= KeyCode.F12) return "<Keyboard>/f" + (int)(k - KeyCode.F1 + 1);
            switch (k)
            {
                case KeyCode.LeftAlt: return "<Keyboard>/leftAlt";
                case KeyCode.RightAlt: return "<Keyboard>/rightAlt";
                case KeyCode.LeftShift: return "<Keyboard>/leftShift";
                case KeyCode.RightShift: return "<Keyboard>/rightShift";
                case KeyCode.LeftControl: return "<Keyboard>/leftCtrl";
                case KeyCode.RightControl: return "<Keyboard>/rightCtrl";
                case KeyCode.Space: return "<Keyboard>/space";
                case KeyCode.Tab: return "<Keyboard>/tab";
                case KeyCode.CapsLock: return "<Keyboard>/capsLock";
                case KeyCode.BackQuote: return "<Keyboard>/backquote";
                case KeyCode.Mouse2: return "<Mouse>/middleButton";
                case KeyCode.Mouse3: return "<Mouse>/backButton";
                case KeyCode.Mouse4: return "<Mouse>/forwardButton";
            }
            return null;
        }
    }

    /// <summary>AltDodge の既定（空）を DefaultKey にする。保存したキーは ZInput.Load がこの後に上書きする。</summary>
    [HarmonyPatch]
    internal static class DodgeChoice_DefaultKey
    {
        private static IEnumerable<MethodBase> TargetMethods() =>
            AccessTools.GetDeclaredMethods(typeof(ZInput)).Where(m => m.Name == "AddButton" && m.GetParameters().Length >= 2
                && m.GetParameters()[0].ParameterType == typeof(string) && m.GetParameters()[1].ParameterType == typeof(string));

        private static void Prefix(string __0, ref string __1)
        {
            if (__0 != DodgeChoice.Button || !string.IsNullOrEmpty(__1) || !DodgeConfig.On()) return;
            string p = DodgeChoice.DefaultPath();
            if (p != null) __1 = p;
        }
    }

    [HarmonyPatch(typeof(ZInput), nameof(ZInput.Load))]
    internal static class DodgeChoice_Load
    {
        private static void Postfix(ZInput __instance)
        {
            try { DodgeChoice.Settle(__instance, false); }
            catch (Exception e) { Plugin.Log.LogWarning($"{DodgeChoice.Tag} 回避のキーをまとめられなかった: {e.Message}"); }
        }
    }

    /// <summary>設定の「決定」の後（ZInput.Save）に、画面の案内を新しいキーへ。</summary>
    [HarmonyPatch(typeof(ZInput), nameof(ZInput.Save))]
    internal static class DodgeChoice_Save
    {
        private static void Postfix()
        {
            try { DodgeHint.Refresh(); } catch { }
        }
    }

    /// <summary>ZInput.Load が DodgeShortcut の読み込みより先に走ったときの取りこぼしを、出てきたときに拾う。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    internal static class DodgeChoice_Spawned
    {
        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            try { DodgeChoice.Settle(ZInput.instance, true); } catch { }
        }
    }

    /// <summary>設定画面の「サブ回避」の行の名前を「回避」にする。</summary>
    [HarmonyPatch(typeof(KeyboardMouseSettings), nameof(KeyboardMouseSettings.Initialize))]
    internal static class DodgeChoice_RowName
    {
        private static readonly FieldInfo FKeys = AccessTools.Field(typeof(KeyboardMouseSettings), "m_keys");

        private static void Postfix(KeyboardMouseSettings __instance)
        {
            if (!DodgeConfig.On()) return;
            try
            {
                var keys = FKeys?.GetValue(__instance) as List<KeySetting>;
                KeySetting row = keys?.FirstOrDefault(k => k.m_keyName == DodgeChoice.Button);
                if (row?.m_keyTransform == null) return;
                UnityEngine.UI.Button btn = row.m_keyTransform.GetComponentInChildren<UnityEngine.UI.Button>(true);
                TMP_Text label = row.m_keyTransform.GetComponentsInChildren<TMP_Text>(true)
                    .FirstOrDefault(t => btn == null || !t.transform.IsChildOf(btn.transform));
                if (label == null) return;
                foreach (Component c in label.GetComponents<Component>())
                    if (c != null && c.GetType().Name == "Localize") UnityEngine.Object.DestroyImmediate(c);
                label.text = SkillSystemUi.Ja() ? "回避" : "Dodge";
            }
            catch (Exception e) { FirstN.Log("dodge_row", 2, $"{DodgeChoice.Tag} 設定の行の名前を変えられなかった: {e.Message}"); }
        }
    }

    /// <summary>
    /// 他の mod の型に当てるパッチを、全 mod の読み込みが済んだ後（メニュー画面）にもう一度当てる。
    /// 🔴 本番では Everheim は Everheim.Loader 経由で、DodgeShortcut・Quickstep より先に読み込まれる（LogOutput.log の Loading の順・2026-11-18）。
    ///    PatchAll の時点では相手の型が無く Prepare が false になり、QuickstepGate（ステップを SP で覚える）は本番で一度も当たっていなかった
    ///    （Harmony の一覧に Quickstep.AllowQuickstep が無い）。当たっていれば何もしない。
    /// </summary>
    [HarmonyPatch(typeof(FejdStartup), "Awake")]
    internal static class DodgeChoice_LatePatch
    {
        private static bool _done;

        private static void Postfix()
        {
            if (_done) return;
            _done = true;
            Apply(typeof(QuickstepGate), "Quickstep.Quickstep", "AllowQuickstep");
            Apply(typeof(StepCancel_PerformQuickstep), "Quickstep.Quickstep", "PerformQuickstep");   // ステップの無敵（StepCancel.cs）。2026-11-21 まで本番で当たっていなかった
            Apply(typeof(StepChain_PerformQuickstep), "Quickstep.Quickstep", "PerformQuickstep");   // ステップを続けて出す（StepChain.cs・2026-11-21）
            Apply(typeof(StepChain_UpdateQuickstep), "Quickstep.Quickstep", "UpdateQuickstep");
            Apply(typeof(PortalEnterFix_Update), "XPortal.XPortal", "Update");   // XPortal の名前を Enter で反映（PortalEnterFix.cs・2026-11-21）
            Apply(typeof(PortalEnterFix_Ok), "XPortal.UI.PortalConfigurationPanel", "OnOkayButtonClicked");
            Apply(typeof(PortalEnterFix_Cancel), "XPortal.UI.PortalConfigurationPanel", "OnCancelButtonClicked");
            Apply(typeof(DodgeHint), "DodgeShortcut.KeyHintPatches", "UpdateDodgeKeyHint");
        }

        private static void Apply(Type patchClass, string typeName, string method)
        {
            try
            {
                Type t = AccessTools.TypeByName(typeName);
                MethodBase m = t == null ? null : AccessTools.Method(t, method);
                if (m == null) return;
                Patches info = Harmony.GetPatchInfo(m);
                // 同じメソッドに Everheim の別のクラスが当てていることがある（PerformQuickstep に StepCancel と StepChain）。クラスで見る。
                if (info != null && info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers)
                        .Any(x => x.owner == Plugin.HarmonyInstance.Id && x.PatchMethod.DeclaringType == patchClass)) return;
                Plugin.HarmonyInstance.CreateClassProcessor(patchClass).Patch();
                Plugin.Log.LogInfo($"{DodgeChoice.Tag} 後から当てた: {typeName}.{method}");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{DodgeChoice.Tag} {typeName}.{method} に当てられなかった: {e.Message}"); }
        }
    }

    /// <summary>DodgeShortcut が出す回避のキーの案内（KeyHints の Dodge）に、AltDodge のキーを出す。</summary>
    [HarmonyPatch]
    internal static class DodgeHint
    {
        private static MethodInfo _update;
        private static FieldInfo _hint;

        private static bool Prepare() => Target() != null;

        private static MethodBase Target()
        {
            Type t = AccessTools.TypeByName("DodgeShortcut.KeyHintPatches");
            if (t == null) return null;
            _hint = AccessTools.Field(t, "DodgeKeyHint");
            _update = AccessTools.Method(t, "UpdateDodgeKeyHint");
            return _update;
        }

        private static MethodBase TargetMethod() => Target();

        private static void Postfix()
        {
            if (!DodgeConfig.On()) return;
            try
            {
                var go = _hint?.GetValue(null) as GameObject;
                if (go == null) return;
                TMP_Text t = go.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(x => x.name == "Key");
                if (t != null) t.text = DodgeChoice.KeyLabel();
            }
            catch { }
        }

        /// <summary>DodgeShortcut の案内を書き直させる（入っていなければ何もしない）。</summary>
        internal static void Refresh()
        {
            if (_update == null) Target();
            try { _update?.Invoke(null, null); } catch { }
        }
    }

    /// <summary>
    /// 回避の入り口（回避のキー・盾を構えてジャンプ・しゃがんでジャンプ・Z・X・C）は全部ここに来る。載っている回避の仲間で分ける。
    /// </summary>
    [HarmonyPatch(typeof(Player), "Dodge")]
    internal static class DodgeChoice_Dodge
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Player __instance)
        {
            try
            {
                if (__instance != Player.m_localPlayer) return true;
                SkillState st = SkillSystem.Of(__instance);
                if (st == null) return true;   // 仕組みが切ってある＝バニラのまま
                string kind = DodgeChoice.Equipped(st);
                if (kind == null) return false;   // 回避の仲間を載せていない＝回避しない
                if (string.Equals(kind, SkillCatalog.Shukuchi, StringComparison.OrdinalIgnoreCase))
                {
                    if (!Shukuchi.TryStart(__instance, out string why)) FirstN.Log("shukuchi_no", 5, $"{DodgeChoice.Tag} 縮地が出なかった: {why}");
                    return false;
                }
                if (string.Equals(kind, SkillCatalog.Backstep, StringComparison.OrdinalIgnoreCase))
                {
                    if (!BackstepSkill.TryStart(__instance, out string why)) FirstN.Log("backstep_no", 5, $"{DodgeChoice.Tag} 跳び退きが出なかった: {why}");
                    return false;
                }
                SkillBarEntry reg = SkillBar.Find(kind);
                if (reg != null)
                {
                    if (!SkillBar.FireOf(__instance, reg, out string why)) FirstN.Log("sb_dodge_no", 5, $"{DodgeChoice.Tag} {kind} が出なかった: {why}");
                    return false;
                }
                return true;   // ローリング・ステップ（ステップかは QuickstepGate）
            }
            catch (Exception e) { FirstN.Log("dodge_pre", 3, $"{DodgeChoice.Tag} 回避の前置きで落ちた: {e.Message}"); return true; }
        }
    }

    /// <summary>回避のキー（4つ目の枠）に回避の仲間でないアクティブを載せたら、回避の代わりにそれを出す。空なら何もしない。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.SetControls))]
    internal static class DodgeChoice_SetControls
    {
        private static void Prefix(Player __instance, ref bool dodge)
        {
            if (!dodge || __instance != Player.m_localPlayer) return;
            try
            {
                SkillState st = SkillSystem.Of(__instance);
                if (st == null) return;
                SkillEntry e = ActiveBar.ActiveOn(st, ActiveBar.DodgeSlot);
                if (e != null && DodgeChoice.IsDodge(e.Id)) return;
                dodge = false;
                if (e != null && !SkillCatalog.Fire(__instance, e, out string why)) FirstN.Log("ab_fire4", 5, $"{DodgeChoice.Tag} 4つ目の枠の {e.Id} が出なかった: {why}");
            }
            catch (Exception ex) { FirstN.Log("dodge_ctl", 3, $"{DodgeChoice.Tag} 回避のキーで落ちた: {ex.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    internal static class DodgeChoice_MoveOld
    {
        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            try { DodgeChoice.MoveOldChoice(__instance); DodgeChoice.FixSlots(__instance); } catch (Exception e) { FirstN.Log("dodge_move", 2, $"{DodgeChoice.Tag} 前の選びを写せなかった: {e.Message}"); }
        }
    }
}
