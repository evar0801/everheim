using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 106_ActiveBar — 武器の技（特技・秘技・奥義）を Z・X・C で出す（2026-11-18）。
    ///
    /// 作者の言葉:「zxcは順番に押したらとかじゃなくて、Zキーで技1Xキーで技2みたいな感じが良いって意味だよ？
    ///   それと、回避のキーを変更できないし、キー設定まだ少ないです。」
    ///   （前の形＝3つの枠にアクティブ（武器の技・挑発）を入れ替えて載せる、は取りやめた）
    ///
    ///   ・技の表 techniques.tsv の3段は、どの武器も 特技（id mm94＝MM94 SpecialAttack）・秘技（sa＝SecondaryAttacks の近接の技）・奥義（keen＝KeenCombat）。
    ///     それぞれの mod が自分のキーを読むので、Everheim は押下を横取りせず、Key1〜3 をその mod のキーへ書き込む（変わったときだけ）:
    ///       Key1 → MM94 の SpecialAttackKey（KeyCode・毎回 .Value を読む＝逆コンパイルで確認）
    ///       Key2 → 114_TechniqueGates の SecondaryAttacksKey（Everheim が読む）
    ///       Key3 → KeenCombat の SkillKeybind（KeyboardShortcut・押す／押し続ける／離すは KeenCombat のまま）
    ///   ・設定 → キーボードとマウス の「特技・秘技・奥義」の行で変える（3つの mod の行はそこに出さない＝KeyBindSettings.SkipNow）。
    ///   ・Alt を押している間は特技・秘技を出さない（Alt＋Z・X・C は ExtraSlots のクイックスロット）。奥義は KeyboardShortcut が他の修飾キーで反応しない。
    ///   ・挑発は自分のキー（107_Taunt の Key）に戻した。
    ///   ・Enabled=false なら何も書き込まない（3つの mod はそれぞれの設定のまま）。
    ///
    /// 枠にアクティブを載せる（2026-11-19 作者「ZXCにアクティブスキルを載せる仕組みを作ろう」）:
    ///   ・Z・X・C の各枠は「その段の武器の技」（既定）か「覚えたアクティブ（挑発など）」のどちらか。キャラの持ち物 SkillState.Zxc（`zxc:`）に残す。
    ///   ・アクティブを載せた枠のキーは Everheim が読んでアクティブを出す（SkillCatalog.Fire）。その段の武器の技は、どの武器でも
    ///     114_TechniqueGates の門（Open）の後置き（SkillLoadout_Gate）で閉じる＝同じキーで両方は出ない。3つの mod のキーの書き込みは今までどおり。
    ///   ・1つのアクティブは1つの枠だけ（別の枠へ載せると前の枠は武器の技に戻る）。入れ替えは休息中だけ（技の窓の「キー」の行を押すたびに 武器の技 → アクティブ… と回る）。
    ///   ・挑発の自分のキー（107_Taunt の Key・既定 N）も今までどおり効く。
    ///
    /// 4つ目の枠（2026-11-19 作者「4つにして、一つを初期設定altキーにして事実上の回避スキルの立ち位置にしよう」）:
    ///   ・キーはバニラの AltDodge（設定の「回避」の行・既定は左 Alt＝DodgeChoice.cs）。武器の技の段は無く、既定はローリング。"-" で空にできる。
    ///   ・回避の仲間（ローリング・ステップ・縮地）は4つの枠を通して1つだけ（載せると他の枠の回避の仲間は外れる）。Z・X・C に載せてもよい。
    /// </summary>
    internal static class ActiveBarConfig
    {
        public const string Section = "106_ActiveBar";
        public static ConfigEntry<bool> Enabled;
        public static readonly ConfigEntry<string>[] Keys = new ConfigEntry<string>[ActiveBar.Ids.Length];

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "武器の技（特技・秘技・奥義）を Key1〜3 で出す（3つの mod のキーへ書き込む）。false なら3つの mod はそれぞれの設定のまま。");
            string[] def = { "Z", "X", "C" };   // 2026-11-18 作者「Zキーで技1Xキーで技2みたいな感じが良い」
            string[] what = { "特技（MM94）", "秘技（SecondaryAttacks の近接の技）", "奥義（KeenCombat）" };
            for (int i = 0; i < Keys.Length; i++)
                Keys[i] = c.Bind(Section, "Key" + (i + 1), def[i], $"{what[i]}のキー（Unity の KeyCode の名前）。各自の端末の設定。");
        }

        public static bool On() => Enabled == null || Enabled.Value;
    }

    internal static class ActiveBar
    {
        public const int Count = 4;
        /// <summary>4つ目の枠（回避のキー）。</summary>
        public const int DodgeSlot = 3;
        /// <summary>4つ目の枠を空にした印（null はローリング）。</summary>
        public const string Empty = "-";
        /// <summary>技の表の id（段の順）。</summary>
        public static readonly string[] Ids = { "mm94", "sa", "keen" };
        private const string Tag = "[Everheim/技のキー]";

        private static readonly KeyCode[] _keys = new KeyCode[3];
        private static readonly string[] _keySrc = new string[3];

        /// <summary>Z・X・C のキー。4つ目はバニラの AltDodge なので None（DodgeChoice_SetControls が読む）。</summary>
        internal static KeyCode KeyOf(int i)
        {
            if (i < 0 || i >= Ids.Length) return KeyCode.None;
            string n = ActiveBarConfig.Keys[i] == null ? "" : ActiveBarConfig.Keys[i].Value.Trim();
            if (n != _keySrc[i])
            {
                _keySrc[i] = n;
                _keys[i] = KeyCode.None;
                if (n.Length > 0)
                {
                    try { _keys[i] = (KeyCode)Enum.Parse(typeof(KeyCode), n, true); }
                    catch { Plugin.Log.LogWarning($"{Tag} キー名 '{n}' を読めない"); }
                }
            }
            return _keys[i];
        }

        internal static string KeyLabel(int i) => i == DodgeSlot ? DodgeChoice.KeyLabel() : KeyOf(i) == KeyCode.None ? "-" : KeyOf(i).ToString();

        /// <summary>枠 i に今載っている物の id（4つ目の null はローリング・"-" は空＝null）。</summary>
        internal static string IdAt(SkillState st, int i)
        {
            if (st == null || i < 0 || i >= Count) return null;
            string z = st.Zxc[i];
            if (i == DodgeSlot) return z == null ? DodgeChoice.Roll : z == Empty ? null : z;
            return string.IsNullOrEmpty(z) ? null : z;
        }

        /// <summary>技の表の id から段（0〜2）。違えば -1。</summary>
        internal static int IndexOf(string id) => Array.FindIndex(Ids, x => string.Equals(x, id, StringComparison.OrdinalIgnoreCase));

        internal static bool AltHeld() => Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);

        private static float _next;

        internal static void Tick(Player p)
        {
            if (p == null || p != Player.m_localPlayer || !ActiveBarConfig.On()) return;
            FireKeys(p);
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 1f;
            TechniqueKeys.Sync();
        }

        // ---------------- 枠（武器の技かアクティブか）

        /// <summary>枠 i に載っているアクティブ（覚えていて、いまある物だけ）。null＝その段の武器の技。</summary>
        internal static SkillEntry ActiveOn(SkillState st, int i)
        {
            string id = IdAt(st, i);
            if (id == null) return null;
            SkillEntry e = SkillCatalog.All().FirstOrDefault(x => x.Kind == SkillKind.Active && string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
            return e != null && SkillCatalog.Have(st, e) ? e : null;
        }

        /// <summary>そのアクティブが載っている枠（無ければ -1）。</summary>
        internal static int SlotOf(SkillState st, string id)
        {
            for (int i = 0; i < Count; i++) if (ActiveOn(st, i) is SkillEntry e && string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        /// <summary>技の表の id（mm94・sa・keen）の段にアクティブが載っているか（載っていれば、その武器の技は出さない）。</summary>
        internal static bool TierTaken(Player p, string techId)
        {
            int i = IndexOf(techId);
            return i >= 0 && ActiveBarConfig.On() && ActiveOn(SkillSystem.Of(p), i) != null;
        }

        /// <summary>枠 i を 武器の技（4つ目は空）→ 覚えたアクティブ（並び順）→ … と1つ進める。休息中だけ。載せたアクティブは前の枠から外す。</summary>
        internal static void Cycle(Player p, int i)
        {
            SkillState st = SkillSystem.Of(p);
            if (st == null || i < 0 || i >= Count) return;
            List<SkillEntry> actives = SkillCatalog.All().Where(e => e.Kind == SkillKind.Active && SkillCatalog.Have(st, e)).ToList();
            if (actives.Count == 0 || !SkillLoadout.RestOk(p)) return;
            SkillEntry cur = ActiveOn(st, i);
            int at = cur == null ? -1 : actives.FindIndex(e => e.Id == cur.Id);
            SkillEntry next = at + 1 < actives.Count ? actives[at + 1] : null;
            Set(p, st, i, next?.Id);
        }

        /// <summary>枠 i に id を載せる（null＝Z・X・C は武器の技・4つ目は空）。同じ物と、回避の仲間どうしは他の枠から外す。</summary>
        internal static void Set(Player p, SkillState st, int i, string id)
        {
            if (st == null || i < 0 || i >= Count) return;
            // 🔴 2026-11-21: 回避の仲間は4つ目（回避のキー）だけ、4つ目には回避の仲間だけ（作者「ガード+spaceキーとaltキーで使う回避を分けられるのやめてほしい」）。
            //    ガード＋スペース・しゃがみジャンプ・回避のキーが、いつも同じ回避（4つ目の物）を出す。
            if (id != null && DodgeChoice.IsDodge(id)) i = DodgeSlot;
            else if (id != null && i == DodgeSlot) { Plugin.Log.LogInfo($"{Tag} 4つ目の枠には回避の仲間だけ載せられる（{id} は載せない）"); return; }
            if (id != null)
                for (int j = 0; j < Count; j++)
                {
                    if (j == i) continue;
                    string other = IdAt(st, j);
                    if (other == null) continue;
                    if (string.Equals(other, id, StringComparison.OrdinalIgnoreCase) || (DodgeChoice.IsDodge(id) && DodgeChoice.IsDodge(other)))
                        st.Zxc[j] = j == DodgeSlot ? Empty : null;
                }
            st.Zxc[i] = i == DodgeSlot ? (id == null ? Empty : string.Equals(id, DodgeChoice.Roll, StringComparison.OrdinalIgnoreCase) ? null : id) : id;
            SkillSystem.Save(p, st);
            Plugin.Log.LogInfo($"{Tag} 枠 {KeyLabel(i)} ← {id ?? (i == DodgeSlot ? "空" : "武器の技")}（{string.Join(",", st.Zxc.Select(z => z ?? "-"))}）");
        }

        /// <summary>アクティブを載せた枠のキーを押したら、そのアクティブを出す（Alt と画面を開いている間は出さない）。</summary>
        private static void FireKeys(Player p)
        {
            if (AltHeld() || Taunt.TextFocus() || p.IsDead()) return;
            SkillState st = null;
            for (int i = 0; i < Ids.Length; i++)
            {
                KeyCode k = KeyOf(i);
                if (k == KeyCode.None || !Input.GetKeyDown(k)) continue;
                st = st ?? SkillSystem.Of(p);
                SkillEntry e = ActiveOn(st, i);
                if (e == null) continue;
                string why;
                bool ok = DodgeChoice.IsDodge(e.Id) ? DodgeChoice.Fire(p, out why) : SkillCatalog.Fire(p, e, out why);
                if (!ok) FirstN.Log("ab_fire", 5, $"{Tag} 枠 {KeyLabel(i)} の {e.Id} が出なかった: {why}");
            }
        }
    }

    /// <summary>Key1〜3 を3つの mod のキーへ書き込む。</summary>
    internal static class TechniqueKeys
    {
        private const string Tag = "[Everheim/技のキー]";
        private static ConfigEntry<KeyCode> _mm;
        private static ConfigEntry<BepInEx.Configuration.KeyboardShortcut> _keen;
        private static bool _looked;

        private static void Look()
        {
            if (_looked) return;
            _looked = true;
            foreach (var info in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
            {
                if (info?.Instance == null) continue;
                string g = info.Metadata.GUID;
                bool mm = g == "com.specialattack.plugin", keen = g.IndexOf("KeenCombat", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!mm && !keen) continue;
                foreach (var kv in info.Instance.Config)
                {
                    if (mm && kv.Key.Key == "SpecialAttackKey" && kv.Value is ConfigEntry<KeyCode> a) _mm = a;
                    if (keen && kv.Key.Key == "SkillKeybind" && kv.Value is ConfigEntry<BepInEx.Configuration.KeyboardShortcut> b) _keen = b;
                }
            }
            Plugin.Log.LogInfo($"{Tag} 書き込み先: 特技 {(_mm != null ? "MM94" : "なし")}・秘技 Everheim・奥義 {(_keen != null ? "KeenCombat" : "なし")}");
        }

        internal static void Sync()
        {
            Look();
            KeyCode k1 = ActiveBar.KeyOf(0), k2 = ActiveBar.KeyOf(1), k3 = ActiveBar.KeyOf(2);
            if (_mm != null && _mm.Value != k1) { Plugin.Log.LogInfo($"{Tag} 特技 {_mm.Value} → {k1}"); _mm.Value = k1; }
            string s2 = k2.ToString();
            if (TechniqueGatesConfig.SaKey != null && TechniqueGatesConfig.SaKey.Value != s2) { Plugin.Log.LogInfo($"{Tag} 秘技 {TechniqueGatesConfig.SaKey.Value} → {s2}"); TechniqueGatesConfig.SaKey.Value = s2; }
            if (_keen != null)
            {
                var now = _keen.Value;
                bool hasMod = false;
                foreach (KeyCode _ in now.Modifiers) { hasMod = true; break; }
                if (now.MainKey != k3 || hasMod) { Plugin.Log.LogInfo($"{Tag} 奥義 {now} → {k3}"); _keen.Value = new BepInEx.Configuration.KeyboardShortcut(k3); }
            }
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    internal static class ActiveBarTickPatch
    {
        private static void Postfix(Player __instance)
        {
            try { ActiveBar.Tick(__instance); }
            catch (Exception e) { FirstN.Log("ab_tick", 3, $"[Everheim/技のキー] 書き込みで落ちた: {e.Message}"); }
        }
    }
}
