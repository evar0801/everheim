using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 武器レベルで技が開く（節 `114_TechniqueGates`）。第三者の3つの mod の技を、Everheim の技の道筋（20 レベルごと）に並べる。
    ///
    /// 作者の言葉（2026-11-14）:「どのくらいカッコいいかによるね。どんな感じなの？バニラの移植みたいな感じ？そうじゃないなら、Everheimでキーを足すのは全然あり。
    ///   まだ、武器レベルが一定値に達したときの追加モーションにあたりが付いていないからね。そう、ついでにどの技をレベルが上がることによる追加モーションにします？」
    ///   → 案（Lv20＝MM94・Lv40＝SecondaryAttacks を別キー・Lv60＝KeenCombat・80/100 は自作のモーション）に「この案で進めて」。
    ///
    /// | レベル | 技 | キー | 止め方（逆コンパイルで読んだ入口） |
    /// |---|---|---|---|
    /// | 0  | バニラの副次攻撃 | マウスの真ん中 | SecondaryAttacks の効果は全部 `MeleePresetCooldownSystem.TryConsume`（投射の技は `IsReady`）を通るので、Everheim のキー以外では false を返す。投射の技は待ち時間中の扱い＝元の副次攻撃に落ちる |
    /// | 20 | MM94 SpecialAttack | 横ボタン（奥）＝MM94 の設定 | どの技も発動の前に `SkillLimitSystem.ShouldBlock(ch, 名前)` を呼ぶ。レベル未満なら true（止める）を返す |
    /// | 40 | SecondaryAttacks の近接の技 | Everheim のキー（既定 横ボタン・手前） | キーを押したときだけ StartAttack(副次) を出し、その攻撃の間は上の門を開ける |
    /// | 60 | KeenCombat の技 | Z＝KeenCombat の設定 | 入力を読む `KeenCombat.AttackInputPatch.Postfix(Player)` を、レベル未満なら走らせない |
    ///
    /// 🔴 レベルは技の表 `techniques.tsv`（サーバーが配る）の行から引く。id が mm94・sa・keen の行。行が無い武器はこの節の既定の値。
    /// 🔴 止めるのは自分のプレイヤーだけ（他人の攻撃の効果の判定には触らない）。弓・杖・爆弾・血の魔法の SecondaryAttacks（バニラに無い副次攻撃）は止めない。
    /// 🔴 画面に知らせは出さない（「気づいたら使えるようになっていた」・skill_system_requirements §8）。
    /// </summary>
    internal static class TechniqueGatesConfig
    {
        public const string Section = "114_TechniqueGates";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<int> MmLevel;
        public static ConfigEntry<int> SaLevel;
        public static ConfigEntry<int> KeenLevel;
        public static ConfigEntry<string> SaKey;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "武器レベルで MM94・SecondaryAttacks・KeenCombat の技を開く。false なら3つの mod はそれぞれの設定のまま（SecondaryAttacks は真ん中のボタンで出る）。");
            MmLevel = config.Bind(Section, "MM94Level", 20, "MM94 SpecialAttack の技が開く武器レベル（技の表に mm94 の行が無い武器に使う）。");
            SaLevel = config.Bind(Section, "SecondaryAttacksLevel", 40, "SecondaryAttacks の近接の技が開く武器レベル（技の表に sa の行が無い武器に使う）。");
            KeenLevel = config.Bind(Section, "KeenCombatLevel", 60, "KeenCombat の技が開く武器レベル（技の表に keen の行が無い武器に使う）。");
            SaKey = config.Bind(Section, "SecondaryAttacksKey", "Mouse3",
                "SecondaryAttacks の近接の技を出すキー（Unity の KeyCode の名前）。各自の端末の設定。真ん中のボタンはバニラの副次攻撃になる。");

            ServerConfig.Register("tgOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("tgMm", () => MmLevel.Value.ToString());
            ServerConfig.Register("tgSa", () => SaLevel.Value.ToString());
            ServerConfig.Register("tgKeen", () => KeenLevel.Value.ToString());
        }

        public static bool IsOn() => ServerConfig.GetString("tgOn", Enabled.Value ? "1" : "0") == "1";
    }

    internal static class TechniqueGates
    {
        internal const string Tag = "[TechniqueGates]";
        private const string HarmonyId = "evar.everheim.techniquegates";

        [NoCarry] private static bool _done;
        private static Attack _saAttack;     // Everheim のキーで出した副次攻撃
        private static float _saAt;
        private static bool _saPress;        // Everheim のキーで StartAttack を呼んでいる最中
        private static KeyCode _key = KeyCode.None;
        private static string _keySrc;

        private static readonly AccessTools.FieldRef<Humanoid, Attack> CurAttack = AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");

        /// <summary>SecondaryAttacks の近接の技の名前（SecondaryAttacks.Melee.yml の先頭の一覧）。これ以外（弓・杖・爆弾・血の魔法）は止めない。</summary>
        private static readonly HashSet<string> SaMelee = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "sneakAmbush", "cleavingThrust", "spearRain", "impactBurst", "boomerang", "spinningSweep",
            "launchSlam", "knockbackChain", "aftershock", "riftTrail", "fractureLine",   // harvestSweep（大鎌の回し刈り）は農作業の技なので門に掛けない（2026-11-14 作者「大鎌をふるうことが出来ない」）
        };

        // ------------------------------------------------------------ 当てる

        internal static void Install()
        {
            if (_done) return;
            _done = true;
            var h = new Harmony(HarmonyId);
            int n = 0;
            Type sa = ModType("SecondaryAttacks", "SecondaryAttacks.MeleePresetCooldownSystem");
            n += Patch(h, sa, "TryConsume", nameof(SaPrefix), "SecondaryAttacks");
            n += Patch(h, sa, "IsReady", nameof(SaPrefix), "SecondaryAttacks");
            Type mm = ModType("SpecialAttackPlugin", "SpecialAttackPlugin.SkillLimitSystem");
            n += Patch(h, mm, "ShouldBlock", nameof(MmPrefix), "MM94");
            Type keen = ModType("KeenCombat", "KeenCombat.Patches.AttackInputPatch");   // 名前空間は KeenCombat.Patches（2026-11-14 に直した。前は見つからず門が付いていなかった）
            n += Patch(h, keen, "Postfix", nameof(KeenPrefix), "KeenCombat");
            Plugin.Log.LogInfo($"{Tag} 門を {n} か所に付けた（SecondaryAttacks 2・MM94 1・KeenCombat 1 が揃えば 4）");
        }

        private static int Patch(Harmony h, Type t, string method, string prefix, string label)
        {
            if (t == null) { Plugin.Log.LogInfo($"{Tag} {label} が入っていない（門を付けない）"); return 0; }
            MethodInfo m = AccessTools.Method(t, method);
            if (m == null) { Plugin.Log.LogWarning($"{Tag} {label} の {t.Name}.{method} が見つからない（版が変わった）。この mod の技はレベルで止まらない"); return 0; }
            h.Patch(m, prefix: new HarmonyMethod(typeof(TechniqueGates), prefix) { priority = Priority.First });
            return 1;
        }

        private static Type ModType(string assembly, string fullName)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                if (a.GetName().Name == assembly) return a.GetType(fullName, false);
            return null;
        }

        // ------------------------------------------------------------ レベル

        private static int LevelFor(Skills.SkillType skill, string id, string serverKey, int local)
        {
            foreach (Technique t in Techniques.Of(skill))
                if (string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) return t.Level;
            return ServerConfig.GetInt(serverKey, local);
        }

        /// <summary>自分のプレイヤーが、いま持っている武器でその技を使えるか。</summary>
        private static bool Open(Player p, string id, string serverKey, int local)
        {
            ItemDrop.ItemData w = p.GetCurrentWeapon();
            if (w == null) return true;
            Skills.SkillType st = w.m_shared.m_skillType;
            return p.GetSkills().GetSkillLevel(st) >= LevelFor(st, id, serverKey, local);
        }

        // ------------------------------------------------------------ 門

        /// <summary>SecondaryAttacks: TryConsume(attacker, weapon, presetName, cooldown) と IsReady(attacker, presetName, cooldown)。</summary>
        private static bool SaPrefix(Character attacker, string presetName, ref bool __result)
        {
            try
            {
                if (!TechniqueGatesConfig.IsOn() || attacker == null || attacker != Player.m_localPlayer) return true;
                if (presetName == null || !SaMelee.Contains(presetName)) return true;
                Player p = (Player)attacker;
                Attack cur = CurAttack(p);
                bool mine = _saPress || (_saAttack != null && (cur == _saAttack || (cur == null && Time.time - _saAt < 3f)));
                if (mine) return true;
                __result = false;
                return false;
            }
            catch (Exception e) { FirstN.Log("tg_sa", 3, $"{Tag} SecondaryAttacks の門で落ちた: {e.Message}"); return true; }
        }

        /// <summary>MM94: SkillLimitSystem.ShouldBlock(Character ch, string techniqueLabel)。true を返すと技が出ない。</summary>
        private static bool MmPrefix(Character ch, ref bool __result)
        {
            try
            {
                if (ch == null || ch != Player.m_localPlayer) return true;
                if (ActiveBarConfig.On() && ActiveBar.AltHeld()) { __result = true; return false; }   // Alt＋Z は ExtraSlots のクイックスロット
                if (!TechniqueGatesConfig.IsOn()) return true;
                if (Open((Player)ch, "mm94", "tgMm", TechniqueGatesConfig.MmLevel.Value)) return true;
                __result = true;
                return false;
            }
            catch (Exception e) { FirstN.Log("tg_mm", 3, $"{Tag} MM94 の門で落ちた: {e.Message}"); return true; }
        }

        /// <summary>KeenCombat: AttackInputPatch.Postfix(Player __instance)。元の引数の名前が __instance なので位置（__0）で受ける。</summary>
        private static bool KeenPrefix(Player __0)
        {
            try
            {
                if (!TechniqueGatesConfig.IsOn() || __0 == null || __0 != Player.m_localPlayer) return true;
                return Open(__0, "keen", "tgKeen", TechniqueGatesConfig.KeenLevel.Value);
            }
            catch (Exception e) { FirstN.Log("tg_keen", 3, $"{Tag} KeenCombat の門で落ちた: {e.Message}"); return true; }
        }

        // ------------------------------------------------------------ Everheim のキー

        private static KeyCode Key()
        {
            string s = TechniqueGatesConfig.SaKey.Value ?? "";
            if (s == _keySrc) return _key;
            _keySrc = s;
            _key = Enum.TryParse(s.Trim(), true, out KeyCode k) ? k : KeyCode.None;
            if (_key == KeyCode.None && s.Trim().Length > 0) Plugin.Log.LogWarning($"{Tag} SecondaryAttacksKey「{s}」は KeyCode の名前ではない");
            return _key;
        }

        private static bool UiOpen(Player p) =>
            InventoryGui.IsVisible() || p.InPlaceMode() || Hud.IsPieceSelectionVisible() || Minimap.IsOpen() || Menu.IsVisible()
            || TextInput.IsVisible() || StoreGui.IsVisible() || Console.IsVisible() || (Chat.instance != null && Chat.instance.HasFocus());

        internal static void Tick(Player p)
        {
            if (p != Player.m_localPlayer) return;
            if (_saAttack != null && CurAttack(p) != _saAttack && Time.time - _saAt > 3f) _saAttack = null;
            KeyCode k = Key();
            if (k == KeyCode.None || !Input.GetKeyDown(k) || !TechniqueGatesConfig.IsOn()) return;
            if (p.IsDead() || UiOpen(p) || p.InAttack() || ActiveBar.AltHeld()) return;
            if (!Open(p, "sa", "tgSa", TechniqueGatesConfig.SaLevel.Value)) return;
            _saPress = true;
            bool ok;
            try { ok = p.StartAttack(null, true); }
            finally { _saPress = false; }
            if (ok) { _saAttack = CurAttack(p); _saAt = Time.time; }
        }
    }

    // ---------------------------------------------------------------------
    // Harmony
    // ---------------------------------------------------------------------

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class TechniqueGates_Player_OnSpawned
    {
        private static void Postfix()
        {
            try { TechniqueGates.Install(); }
            catch (Exception e) { Plugin.Log.LogWarning($"{TechniqueGates.Tag} 門を付けるときに落ちた: {e}"); }
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class TechniqueGates_Player_Update
    {
        private static void Postfix(Player __instance)
        {
            try { TechniqueGates.Tick(__instance); }
            catch (Exception e) { FirstN.Log("tg_tick", 3, $"{TechniqueGates.Tag} キーの処理で落ちた: {e.Message}"); }
        }
    }
}
