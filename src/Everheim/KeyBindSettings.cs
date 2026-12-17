using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Valheim.SettingsGui;

namespace Everheim
{
    // ============================================================================
    //  mod のキーをバニラのキー設定画面（設定 → キーボードとマウス）で変えられるようにする（2026-11-14 作者）
    //
    //  作者の言葉:「キー設定をもっとクライアント側で変えられるようにしてほしい。」
    //
    //  作り:
    //   ・KeyboardMouseSettings.Initialize の後で、バニラの行を複製して下に足す（m_keys には足さない）。
    //     バニラの行は ZInput のボタン名で動き、戻ると ZInput.Load で巻き戻る。mod のキーは各 mod の
    //     BepInEx の ConfigEntry にあるので、ZInput には登録せず、自前でキーを受け取って ConfigEntry へ書く。
    //   ・押したキーはその場では書かず、画面の「決定」（OnOkAsync）で書く。「戻る」なら捨てる。
    //     「初期設定に戻す」（ResetBindings）で各キーも既定値に戻す（決定で書かれる）。
    //   ・キーを受け取る間はバニラの「キーを押してください」の画面（m_bindDialog）を出す。Esc で取りやめ。
    //     Shift / Ctrl / Alt は押しながら別のキーを押すと同時押し（KeyboardShortcut の項目だけ）、
    //     それだけを押して離すとそのキー1つ。
    //   ・対象: 読み込まれた全 mod の ConfigEntry<KeyCode> / ConfigEntry<KeyboardShortcut>
    //     ＋ Everheim の文字列のキー（ModeKey など。KeyCode の名前で持っている）。
    //     外すもの: コントローラーのボタン・サーバーが上書きする項目（説明に [Synced with Server]）・検証用と旧設定（下の Skip）。
    //   ・画面に説明の文は置かない（上位 CLAUDE.md §作る画面に説明の文を入れない）。行の名前とキーだけ。
    // ============================================================================
    internal static class KeyBindConfig
    {
        public const string Section = "117_KeyBind";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> LogLayout;
        public static ConfigEntry<string> AutoRunDefault;
        public static ConfigEntry<string> SitDefault;
        public static ConfigEntry<string> ToggleWalkDefault;
        public static ConfigEntry<bool> WideLayout;

        public static ConfigFile File;

        public static void Bind(ConfigFile config)
        {
            File = config;
            Enabled = config.Bind(Section, "Enabled", true,
                "設定 → キーボードとマウス に mod のキーの行を足し、そこで変えられるようにする。各自の端末の設定。");
            LogLayout = config.Bind(Section, "LogLayout", true,
                "足した行の置き場所（親・位置・スクロールの中身の高さ）を設定画面を開いたときにログへ出す。並びが崩れたときの手がかり。");
            AutoRunDefault = config.Bind(Section, "AutoRunDefault", "capsLock",
                "バニラの「自動で走る」（AutoRun）の既定のキー（Input System のキーの名前。例 capsLock）。空ならバニラのまま（1.0 のバニラは Q）。" +
                "新しく始める人の既定と「操作方法をリセット」に効く。Q のまま保存している人は、最初の1回だけこのキーへ移す（自分で変えたキーは触らない）" +
                "（2026-11-18 作者「自動で走るは規定でQキーにしてほしい」→ 2026-11-23 Q は魔法のホイールへ（作者「初期キーはQキーで、もともとeverheimとバニラで入ってあるキーをどかしてほしい」））。");
            if (string.Equals(AutoRunDefault.Value?.Trim(), "q", StringComparison.OrdinalIgnoreCase))
            {
                AutoRunDefault.Value = "capsLock";   // 前の既定（q）が書かれた設定ファイルも移す（Q は 297_MagicUI の WheelKey）
                Plugin.Log.LogInfo("[Everheim] 自動で走るの既定のキー q → capsLock（Q は魔法のホイールへ）");
            }
            SitDefault = config.Bind(Section, "SitDefault", "u",
                "バニラの「座る」（Sit）の既定のキー。X のまま保存している人は最初の1回だけ移す（2026-11-18 作者「座るをYキーとかに移してZXC」。Y は EpicLoot と AdventureBackpacks が使うので U）。空ならバニラのまま。");
            ToggleWalkDefault = config.Bind(Section, "ToggleWalkDefault", "None",
                "バニラの「歩きの切り替え」（ToggleWalk）の既定のキー。None でキーなし。C のまま保存している人は最初の1回だけ外す（2026-11-18 作者「バニラの歩く切り替えキーはいらないからEverheim初期設定はなしでいいよ」）。空ならバニラのまま。");
            WideLayout = config.Bind(Section, "WideLayout", true,
                "キーボードとマウスの一覧を、どの行も「名前 → キーの枠」に揃え、キーの枠を字が収まる幅にし、画面の左右の余白の範囲で一覧を広げる" +
                "（2026-11-19 作者「これなんか配置が統一性ない。…横が収まっていなくて見えずらい。まだ左右にスペースあるのだから広げて。」）。崩れたら false でバニラの並びに戻る。");
        }
    }

    /// <summary>
    /// 「自動で走る」の既定のキーを差し替える。ZInput.ResetKBMButtons が AddButton("AutoRun", "&lt;Keyboard&gt;/capsLock", …) で
    /// 既定を登録するので、その2つ目の引数を書き換える。保存したキーは ZInput.Load がこの後に上書きする。
    /// </summary>
    [HarmonyPatch]
    internal static class AutoRunDefaultKey
    {
        internal static string Path()
        {
            string k = KeyBindConfig.AutoRunDefault?.Value?.Trim();
            return string.IsNullOrEmpty(k) ? null : "<Keyboard>/" + k;
        }

        private static IEnumerable<MethodBase> TargetMethods() =>
            AccessTools.GetDeclaredMethods(typeof(ZInput)).Where(m => m.Name == "AddButton" && m.GetParameters().Length >= 2
                && m.GetParameters()[0].ParameterType == typeof(string) && m.GetParameters()[1].ParameterType == typeof(string));

        /// <summary>バニラの名前 → Everheim の既定のキー（Input System のパス）。null ならバニラのまま。</summary>
        internal static string PathOf(string button)
        {
            ConfigEntry<string> e = button == "AutoRun" ? KeyBindConfig.AutoRunDefault
                : button == "Sit" ? KeyBindConfig.SitDefault
                : button == "ToggleWalk" ? KeyBindConfig.ToggleWalkDefault : null;
            string k = e?.Value?.Trim();
            if (string.IsNullOrEmpty(k)) return null;
            return k.Equals("None", StringComparison.OrdinalIgnoreCase) ? "" : "<Keyboard>/" + k;   // None＝キーなし（バニラの AltDodge の既定と同じ空のパス）
        }

        private static void Prefix(string __0, ref string __1)
        {
            if (__0 == null || __1 == null || !__1.StartsWith("<Keyboard>", StringComparison.OrdinalIgnoreCase)) return;
            string p = PathOf(__0);
            if (p != null) __1 = p;
        }
    }

    /// <summary>
    /// バニラのキーを Everheim の既定へ、最初の1回だけ移す（自分で選んだ別のキーは触らない）。
    ///   ・座る X → U、歩きの切り替え C → なし（Z・X・C を特技・秘技・奥義に空ける・2026-11-18）
    ///   ・Zen.ModLib の「代わりの調べる」キー Q → None（自動で走るの Q とぶつかり、Zen が保存のたびに自動で走るを CapsLock へ付け替えるため）
    ///   ・自動で走る CapsLock → Q（2026-11-18 作者「自動で走るは規定でQキーにしてほしい」）
    ///   → 2026-11-23 に Q を魔法のホイールへ空けた: 自動で走る Q → CapsLock、Zen の代わりの調べるキーはホイールのキーと同じなら None。
    ///     バニラの TabLeft（Q）は画面の頁送りで、ホイールは画面が開いている間は開かないので残す。
    /// 🔴 2026-11-19 に分けた: 前は3つを1つの印（AutoRunDefaultMoved3）で済ませていた。
    ///    Everheim はローダー経由で Zen より先に読まれ、最初の ZInput.Load の時点では Zen がまだ居ない。
    ///    Zen を空けられないまま印だけ付き、座る・歩きの切り替えの移し（後から足した）は印の後ろにあって一度も走らなかった
    ///    （作者の保存値: AutoRun=CapsLock・ToggleWalk=C・印 SitWalkMoved1 なし・Zen のキー Q のまま）。
    ///    いまは印を3つに分け、Zen の分は Zen が読み込まれてから（全 mod の後＝FejdStartup.Start）だけ済ませる。
    /// </summary>
    internal static class KeyMigration
    {
        // 2026-11-23: Q を魔法のホイール（297_MagicUI の WheelKey）に空ける。前の印（ZenAltFreed1・AutoRunDefaultMoved4＝CapsLock → Q）は
        // 自動で走るの Q とぶつかるかを見ていたので、ホイールのキーとぶつかるかで見直すため印を替えた。
        private const string ZenMarker = "Everheim.ZenAltFreed2";
        private const string AutoRunMarker = "Everheim.AutoRunQFreed1";
        private const string SitWalkMarker = "Everheim.SitWalkMoved1";

        /// <summary>魔法のホイールのキー（Input System のパス）。無ければ null。</summary>
        private static string WheelPath()
        {
            KeyCode k = MagicUI.MagicUiConfig.WheelKey?.Value ?? KeyCode.None;
            return k == KeyCode.None ? null : "<Keyboard>/" + k.ToString().ToLowerInvariant();
        }

        /// <param name="late">全 mod の読み込みが済んだ後（FejdStartup.Start）。</param>
        internal static void Run(ZInput zi, bool late)
        {
            if (zi == null) return;
            try { MoveSitAndWalk(zi); }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim] 座る・歩きの切り替えのキーを移せなかった: " + e.Message); }
            try
            {
                string wheel = WheelPath();
                if (wheel != null) FreeZenInteractAlt(wheel, late);
                string p = AutoRunDefaultKey.Path();
                if (p == null || wheel == null || PlayerPrefs.GetInt(AutoRunMarker, 0) == 1) return;
                ZInput.ButtonDef def = zi.GetButtonDef("AutoRun");
                if (def == null) return;
                string now = def.GetActionPath(true) ?? "";
                PlayerPrefs.SetInt(AutoRunMarker, 1);
                if (!now.Equals(wheel, StringComparison.OrdinalIgnoreCase)) return;   // ホイールのキーと同じときだけ（自分で選んだ別のキーは触らない）
                def.Rebind(p);
                zi.Save();
                Plugin.Log.LogInfo("[Everheim] 自動で走るのキーを " + now + " → " + p + " へ移した（Q は魔法のホイール・最初の1回だけ）");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Everheim] 自動で走るのキーを移せなかった: " + e.Message);
            }
        }

        private static void MoveSitAndWalk(ZInput zi)
        {
            if (PlayerPrefs.GetInt(SitWalkMarker, 0) == 1) return;
            bool changed = false, any = false;
            foreach (var (name, vanilla) in new[] { ("Sit", "<Keyboard>/x"), ("ToggleWalk", "<Keyboard>/c") })
            {
                string to = AutoRunDefaultKey.PathOf(name);
                ZInput.ButtonDef def = zi.GetButtonDef(name);
                if (def == null) continue;
                any = true;
                if (to == null) continue;
                string now = def.GetActionPath(true) ?? "";
                if (!now.Equals(vanilla, StringComparison.OrdinalIgnoreCase)) continue;
                def.Rebind(to);
                changed = true;
                Plugin.Log.LogInfo("[Everheim] " + name + " のキーを " + now + " → " + (to.Length == 0 ? "なし" : to) + " へ移した（最初の1回だけ）");
            }
            if (!any) return;   // ボタンがまだ無い（読み込みの途中）なら印を付けない
            PlayerPrefs.SetInt(SitWalkMarker, 1);
            if (changed) zi.Save();
        }

        /// <summary>済んだ（Zen が居ない・ぶつかっていない・空けた）なら true。Zen がまだ読み込まれていなければ false（印を付けない）。</summary>
        private static bool FreeZenInteractAlt(string autoRunPath, bool late)
        {
            if (PlayerPrefs.GetInt(ZenMarker, 0) == 1) return true;
            try
            {
                if (!Chainloader.PluginInfos.TryGetValue("ZenDragon.Zen.ModLib", out var info) || info?.Instance?.Config == null)
                {
                    if (!late) return false;
                    PlayerPrefs.SetInt(ZenMarker, 1);   // 全 mod の後でも居ない＝入っていない
                    return true;
                }
                foreach (var kv in info.Instance.Config)
                {
                    if (kv.Key.Section != "Input" || kv.Key.Key != "Alternate Interact Key" || !(kv.Value is ConfigEntry<KeyCode> e)) continue;
                    string zenPath = "<Keyboard>/" + e.Value.ToString().ToLowerInvariant();
                    if (e.Value != KeyCode.None && zenPath.Equals(autoRunPath, StringComparison.OrdinalIgnoreCase))
                    {
                        KeyCode before = e.Value;
                        e.Value = KeyCode.None;
                        info.Instance.Config.Save();
                        Plugin.Log.LogInfo("[Everheim] Zen の代わりの調べるキーを " + before + " → None（Shift+E）にした（魔法のホイールと同じキーだったため・最初の1回だけ）");
                    }
                    break;
                }
                PlayerPrefs.SetInt(ZenMarker, 1);
                return true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Everheim] Zen の代わりの調べるキーを空けられなかった: " + e.Message);
                return false;
            }
        }
    }

    [HarmonyPatch(typeof(ZInput), nameof(ZInput.Load))]
    internal static class AutoRunDefaultKey_Move
    {
        private static void Postfix(ZInput __instance) => KeyMigration.Run(__instance, false);
    }

    /// <summary>全 mod の読み込みの後（ローダーの差し替えでも当て直される）: キーの移しの残りと、各自のキーの当て直し。</summary>
    [HarmonyPatch(typeof(FejdStartup), "Start")]
    internal static class KeyBind_MenuStart
    {
        private static void Postfix()
        {
            KeyMigration.Run(ZInput.instance, true);
            KeyBindStore.Reapply("メニュー");
        }
    }

    /// <summary>入ったときにも当て直す（遊んでいる間に配った設定が届き、ファイルを見張る mod が読み直した分）。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    internal static class KeyBind_Spawned
    {
        private static void Postfix(Player __instance)
        {
            if (__instance == Player.m_localPlayer) KeyBindStore.Reapply("入った");
        }
    }

    /// <summary>
    /// 設定の画面で各自が変えたキーの控え（2026-11-19）。
    /// 🔴 ローダーは版の設定ファイルの中身が前と違えば、手元の設定ファイルを丸ごと上書きする（Everheim.Loader の ApplyConfigs）。
    ///    版は 作者の本番プロファイルの BepInEx\config を丸ごと配るので、evar.everheim.cfg（特技・秘技・奥義・挑発…）も
    ///    他人の mod の cfg（MM94・KeenCombat・箱まわり…）も、版が出るたびに配った値へ戻っていた。
    ///    控えは BepInEx\config に置くと版に入って友人へ配られるので、バニラのキーと同じゲームの保存値（端末ごと・配られない）に置く。
    ///    全 mod の読み込みの後（FejdStartup.Start）と入ったとき（Player.OnSpawned）に当て直す。
    /// </summary>
    internal static class KeyBindStore
    {
        private const string Pref = "Everheim.KeyBindUser1";
        private const string Everheim = "evar.everheim";

        internal static string Id(KeyBindItem it) => it.Guid + "|" + it.Entry.Definition.Section + "|" + it.Entry.Definition.Key;

        private static Dictionary<string, string> Load()
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            string all = PlayerPrefs.GetString(Pref, "");
            foreach (string line in all.Split('\n'))
            {
                int tab = line.IndexOf('\t');
                if (tab > 0) d[line.Substring(0, tab)] = line.Substring(tab + 1);
            }
            return d;
        }

        internal static void Remember(IEnumerable<KeyBindItem> items)
        {
            var d = Load();
            foreach (KeyBindItem it in items) d[Id(it)] = it.Entry.GetSerializedValue();
            PlayerPrefs.SetString(Pref, string.Join("\n", d.Select(kv => kv.Key + "\t" + kv.Value).ToArray()));
            PlayerPrefs.Save();
        }

        internal static void Reapply(string when)
        {
            try
            {
                var d = Load();
                if (d.Count == 0) return;
                int n = 0;
                var changed = new List<string>();
                foreach (var kv in d)
                {
                    string[] parts = kv.Key.Split(new[] { '|' }, 3);
                    if (parts.Length != 3) continue;
                    ConfigFile cfg = parts[0] == Everheim ? KeyBindConfig.File
                        : Chainloader.PluginInfos.TryGetValue(parts[0], out var info) ? info?.Instance?.Config : null;
                    if (cfg == null) continue;
                    ConfigEntryBase e = null;
                    foreach (var c in cfg) if (c.Key.Section == parts[1] && c.Key.Key == parts[2]) { e = c.Value; break; }
                    if (e == null || e.GetSerializedValue() == kv.Value) continue;
                    e.SetSerializedValue(kv.Value);
                    n++;
                    changed.Add(parts[2]);
                }
                if (n > 0) Plugin.Log.LogInfo($"[KeyBind] 各自のキーを {n} 件当て直した（{when}・配った設定で戻っていた）: {string.Join(", ", changed.ToArray())}");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[KeyBind] 各自のキーを当て直せなかった: " + e.Message); }
        }
    }

    internal enum KeyValueKind { KeyCode, Shortcut, Name }

    /// <summary>画面に出す1行ぶん。</summary>
    internal sealed class KeyBindItem
    {
        public string Label;
        public ConfigEntryBase Entry;
        public KeyValueKind Kind;
        public int Order;
        public string Guid;    // 持ち主の mod（控え KeyBindStore の鍵）
        public bool Own;       // Everheim の行（画面の一番上にまとめる）
    }

    internal static class KeyBindCatalog
    {
        private const string Everheim = "evar.everheim";

        // 行の名前（日本語）と並び順。ここに無い項目は設定の名前のまま末尾に並ぶ。
        // キーは "GUID|節|設定の名前"。節を問わないときは "GUID||設定の名前"。
        private static readonly string[][] Names =
        {
            // Everheim（ここから下の Everheim の行は、全部ひとまとめに上へ並べる・2026-11-18 作者「Everheimが追加したキー設定をまとめよう」）
            new[] { Everheim + "|106_ActiveBar|Key1", "特技" },
            new[] { Everheim + "|106_ActiveBar|Key2", "秘技" },
            new[] { Everheim + "|106_ActiveBar|Key3", "奥義" },
            new[] { Everheim + "|106_SkillLoadout|OpenKey", "技の画面" },
            new[] { Everheim + "|107_Taunt|Key", "挑発" },
            new[] { Everheim + "|114_TechniqueGates|SecondaryAttacksKey", "近接の技" },
            new[] { Everheim + "|86_ModeSwitch|Key", "武器のモード切り替え" },
            new[] { Everheim + "||OriginalMoveKey", "二刀流の元の連撃" },
            new[] { Everheim + "|170_AshlandsHeat|ReleaseKey", "熱の解放" },
            new[] { Everheim + "|116_GameModes|ModeKey", "ゲームモードの切り替え" },
            new[] { Everheim + "||QuickStackKey", "近くの箱へ積む" },        // 2026-11-18 箱まわりの作り直し（ContainersCore.cs）
            new[] { Everheim + "||RestockKey", "箱から補充" },
            new[] { Everheim + "||SortKey", "並べ替え" },
            new[] { Everheim + "||BulkSortKey", "近くの箱を仕分け" },
            new[] { Everheim + "||TrashKey", "捨てる" },
            new[] { Everheim + "||FavoriteKey", "お気に入り" },
            new[] { Everheim + "||PullKey", "箱から取り出す" },
            new[] { Everheim + "||FillAllKey", "入るだけ入れる" },
            new[] { Everheim + "||PreventKey", "箱を使わない" },
            new[] { Everheim + "||MassKey", "まとめて植える・拾う" },
            new[] { Everheim + "||ExplosionToggle", "爆発採掘" },
            new[] { Everheim + "||NudgeKey", "船を少し動かす" },
            new[] { Everheim + "||ClockKey", "時計" },                       // 2026-11-18 AzuClock の作り直し（ReplaceClock.cs）
            new[] { Everheim + "|EquipmentSets|SaveModifierKey", "装備セットの保存" },
            new[] { Everheim + "|EquipmentSets|SetKey1", "装備セット 1" },
            new[] { Everheim + "|EquipmentSets|SetKey2", "装備セット 2" },
            new[] { Everheim + "|EquipmentSets|SetKey3", "装備セット 3" },
            new[] { Everheim + "|EquipmentSets|SetKey4", "装備セット 4" },
            new[] { Everheim + "|EquipmentSets|SetKey5", "装備セット 5" },
            new[] { Everheim + "|EquipmentSets|SetKey6", "装備セット 6" },
            new[] { Everheim + "|EquipmentSets|SetKey7", "装備セット 7" },
            new[] { Everheim + "|EquipmentSets|SetKey8", "装備セット 8" },
            new[] { Everheim + "|EquipmentSets|SetKey9", "装備セット 9" },
            // 戦い
            new[] { "Bhimas.KeenCombat||SkillKeybind", "武器のスキル" },
            new[] { "com.specialattack.plugin||SpecialAttackKey", "特殊攻撃" },
            new[] { "Searica.Valheim.DodgeShortcut||DodgeShortcut", "回避" },
            new[] { "RustyMods.DualWielder||Switch weapons hands", "左右の武器の持ち替え" },
            new[] { "balrond.astafaraios.BalrondDualMastery||Replace Offhand Modifier", "左手だけ持ち替え" },
            new[] { "ZenDragon.ZenCombat||Dismount Key", "降りる" },
            new[] { "randyknapp.mods.epicloot||Overwhelming Launch Hotkey", "圧倒の投げ" },
            new[] { "randyknapp.mods.epicloot||Earthshaker Hotkey", "大地揺らし" },
            new[] { "randyknapp.mods.epicloot||Eitr Infusion Hotkey", "エイトルの注入" },
            new[] { "randyknapp.mods.epicloot||Shield Throw Hotkey", "盾投げ" },
            new[] { "randyknapp.mods.epicloot||Spirit Animal Hotkey", "守護獣" },
            // 動き
            new[] { "blacks7ar.VikingsDoSwim||Sprint Hotkey", "速く泳ぐ" },
            new[] { "blacks7ar.VikingsDoSwim||Dive Hotkey", "潜る" },
            new[] { "blacks7ar.VikingsDoSwim||Ascend Hotkey", "浮かぶ" },
            new[] { "org.bepinex.plugins.sailing||Ship Nudge Modifier Key", "船を少し動かす" },
            new[] { "ZenDragon.Zen.ModLib||Alternate Interact Key", "代わりの操作" },
            // 持ち物
            // ExtraSlots（2026-11-19 作者「キー設定反映されたけど英語がある。日本語に直して」。節は cfg の [Hotkeys] ほか）
            new[] { "shudnal.ExtraSlots|Hotkeys|Quickslot 1", "クイックスロット 1" },
            new[] { "shudnal.ExtraSlots|Hotkeys|Quickslot 2", "クイックスロット 2" },
            new[] { "shudnal.ExtraSlots|Hotkeys|Quickslot 3", "クイックスロット 3" },
            new[] { "shudnal.ExtraSlots|Hotkeys|Quickslot 4", "クイックスロット 4" },
            new[] { "shudnal.ExtraSlots|Hotkeys|Quickslot 5", "クイックスロット 5" },
            new[] { "shudnal.ExtraSlots|Hotkeys|Quickslot 6", "クイックスロット 6" },
            new[] { "shudnal.ExtraSlots|Hotkeys|Ammo 1", "矢弾 1" },
            new[] { "shudnal.ExtraSlots|Hotkeys|Ammo 2", "矢弾 2" },
            new[] { "shudnal.ExtraSlots|Hotkeys|Ammo 3", "矢弾 3" },
            new[] { "shudnal.ExtraSlots|Hotkeys|Food 1", "食べ物 1" },
            new[] { "shudnal.ExtraSlots|Hotkeys|Food 2", "食べ物 2" },
            new[] { "shudnal.ExtraSlots|Hotkeys|Food 3", "食べ物 3" },
            new[] { "shudnal.ExtraSlots|Panels - Vanilla hotbar|Modifier shortcut", "ホットバーの別の段" },     // 押している間、もう1つの段を出す
            new[] { "shudnal.ExtraSlots|Panels - Vanilla hotbar|Previous row shortcut", "ホットバーの前の段" },
            new[] { "shudnal.ExtraSlots|Panels - Vanilla hotbar|Next row shortcut", "ホットバーの次の段" },
            new[] { "shudnal.ExtraSlots|Panels - Equipment slots|Drag key", "装備の枠を動かす" },          // 押しながら装備の枠をつかんで動かす
            new[] { "shudnal.ExtraSlots|Mods compatibility|Rebind Connect Panel", "接続の窓" },             // バニラの接続の情報の窓（既定 F2）を開くキー
            new[] { "Azumatt.AzuExtendedPlayerInventory||HotKey (Quickslot 1)", "クイックスロット 1" },
            new[] { "Azumatt.AzuExtendedPlayerInventory||HotKey (Quickslot 2)", "クイックスロット 2" },
            new[] { "Azumatt.AzuExtendedPlayerInventory||HotKey (Quickslot 3)", "クイックスロット 3" },
            new[] { "Azumatt.AzuExtendedPlayerInventory||Drag Keys (Quickslot Drag)", "クイックスロットを動かす" },
            new[] { "Azumatt.AzuExtendedPlayerInventory||Drag Keys (Chest Drag)", "箱の画面を動かす" },
            new[] { "vapok.mods.adventurebackpacks||Open Backpack", "バックパックを開く" },
            new[] { "vapok.mods.adventurebackpacks||Quickdrop Backpack", "バックパックを落とす" },
            new[] { "vapok.mods.adventurebackpacks||Wisplight Effect Key Toggle", "ウィスプの光" },
            new[] { "goldenrevolver.quick_stack_store||QuickStackKeybind", "近くの箱へ積む" },
            new[] { "goldenrevolver.quick_stack_store||RestockKeybind", "箱から補充" },
            new[] { "goldenrevolver.quick_stack_store||StoreAllKeybind", "全部しまう" },
            new[] { "goldenrevolver.quick_stack_store||TakeAllKeybind", "全部取る" },
            new[] { "goldenrevolver.quick_stack_store||SortKeybind", "並べ替え" },
            new[] { "goldenrevolver.quick_stack_store||TrashKeybind", "捨てる" },
            new[] { "goldenrevolver.quick_stack_store||QuickTrashKeybind", "まとめて捨てる" },
            new[] { "goldenrevolver.quick_stack_store||FavoritingModifierKeybind1", "お気に入り 1" },
            new[] { "goldenrevolver.quick_stack_store||FavoritingModifierKeybind2", "お気に入り 2" },
            new[] { "flueno.SmartContainers||hkeyModifier", "箱へ送る" },
            new[] { "flueno.SmartContainers||groupingKeyModifier", "箱のまとめ" },
            new[] { "flueno.SmartContainers||addToItemsFilterKeyModifier", "取り出しに加える" },
            new[] { "flueno.SmartContainers||addToSkipItemsFilterKeyModifier", "取り出しから外す" },
            new[] { "shudnal.ItemStacksItemWeights||Show full stack size", "元の重ね数" },
            new[] { "randyknapp.mods.epicloot||Socket Overlay Shortcut", "シャードの枠" },
            // 作業
            new[] { "com.wisehorror.Veinmine||Veinmine", "まとめて掘る" },
            new[] { "org.bepinex.plugins.mining||Toggle Explosive Mining Hotkey", "爆発採掘" },
            new[] { "org.bepinex.plugins.farming||Toggle Mass Plant Hotkey", "まとめて植える" },
            new[] { "org.bepinex.plugins.farming||Toggle Snapping Hotkey", "植える位置の吸着" },
            new[] { "xeio.MassFarming||MassActionHotkey", "まとめて収穫" },
            // 画面
            new[] { "evar.vnei.everheim||Open UI Hotkey", "レシピ図鑑" },
            new[] { "evar.vnei.everheim||View Recipe Hotkey", "レシピを見る" },
            new[] { "evar.vnei.everheim||Go Back Hotkey", "図鑑で戻る" },
            new[] { "evar.vnei.everheim||Go Forward Hotkey", "図鑑で進む" },
            new[] { "Azumatt.AzuClock||Show Clock Key", "時計" },
            new[] { "blacks7ar.Hunting||Hide Pin Hotkey", "狩りのピンを隠す" },
            new[] { "randyknapp.mods.epicloot||Trader Panel Drag Key", "商人の画面を動かす" },
            new[] { "shudnal.TradersExtended||Drag key", "店の画面を動かす" },
            new[] { "shudnal.TradersExtended||Configuration editor shortcut", "店の設定" },
            new[] { "server_devcommands||Map teleport bind key", "地図で移動" },
            new[] { "com.bepis.bepinex.configurationmanager||Show config manager", "設定マネージャー" },
        };

        // 出さない項目（検証用・旧設定・同じ働きの重複）。
        private static readonly HashSet<string> Skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Bhimas.KeenCombat||SkillKey",                         // 旧設定（SkillKeybind に置き換わった）
            "com.specialattack.plugin||ToggleKey",                 // 動きの検査の表示（検証用）
            "com.specialattack.plugin||DumpKey",
            "com.specialattack.plugin||PreviewKey",
            "com.specialattack.plugin||DashKey",                   // 機能そのものが切ってある（Enable = false）
            "ZenDragon.Zen.ModLib||Map Teleport Key",              // server_devcommands が入っていると無効になる重複
        };

        // Everheim の文字列のキー（KeyCode の名前で持っている）。
        private static readonly string[][] EverheimStringKeys =
        {
            new[] { "116_GameModes", "ModeKey" },
            new[] { "114_TechniqueGates", "SecondaryAttacksKey" },
            new[] { "170_AshlandsHeat", "ReleaseKey" },
            new[] { "107_Taunt", "Key" },
            new[] { "106_ActiveBar", "Key1" },
            new[] { "106_ActiveBar", "Key2" },
            new[] { "106_ActiveBar", "Key3" },
            new[] { "106_SkillLoadout", "OpenKey" },
            new[] { "86_ModeSwitch", "Key" },
        };

        // 条件つきで出さない項目（その時は他の仕組みがキーを持っていて、ここで変えても効かない・2026-11-18）。
        private static bool SkipNow(string k1, string k2)
        {
            bool bar = ActiveBarConfig.On();
            if (bar && (k2 == "Bhimas.KeenCombat||SkillKeybind" || k2 == "com.specialattack.plugin||SpecialAttackKey"
                        || k1 == Everheim + "|114_TechniqueGates|SecondaryAttacksKey")) return true;   // 特技・秘技・奥義の行（ActiveBar.cs）が書き込む
            if (DodgeConfig.On() && k2 == "Searica.Valheim.DodgeShortcut||DodgeShortcut") return true;            // 回避はバニラの行（DodgeChoice.cs）
            return false;
        }

        public static readonly List<string> SkippedSynced = new List<string>();

        public static List<KeyBindItem> Collect()
        {
            var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var label = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Names.Length; i++) { order[Names[i][0]] = i; label[Names[i][0]] = Names[i][1]; }

            var items = new List<KeyBindItem>();
            SkippedSynced.Clear();

            // Everheim の文字列のキー
            ConfigFile own = KeyBindConfig.File;
            if (own != null)
            {
                foreach (var sk in EverheimStringKeys) AddEverheim(items, own, sk[0], sk[1], order, label);
                if (TryEntry(own, "EquipmentSets", "Enabled", out ConfigEntryBase setsOn) && setsOn.BoxedValue is bool on && on)
                {
                    int n = TryEntry(own, "EquipmentSets", "SetCount", out ConfigEntryBase cnt) && cnt.BoxedValue is int c ? c : 3;
                    AddEverheim(items, own, "EquipmentSets", "SaveModifierKey", order, label);
                    for (int i = 1; i <= n; i++) AddEverheim(items, own, "EquipmentSets", "SetKey" + i, order, label);
                }
            }

            // 全 mod の KeyCode / KeyboardShortcut
            foreach (var kv in Chainloader.PluginInfos)
            {
                BaseUnityPlugin inst = kv.Value?.Instance;
                if (inst == null || inst.Config == null) continue;
                string guid = kv.Key;
                ConfigEntryBase[] entries;
                try { entries = inst.Config.Select(p => p.Value).ToArray(); }
                catch { continue; }
                foreach (ConfigEntryBase e in entries)
                {
                    KeyValueKind kind;
                    if (e.SettingType == typeof(KeyCode)) kind = KeyValueKind.KeyCode;
                    else if (e.SettingType == typeof(KeyboardShortcut)) kind = KeyValueKind.Shortcut;
                    else continue;

                    string k1 = guid + "|" + e.Definition.Section + "|" + e.Definition.Key;
                    string k2 = guid + "||" + e.Definition.Key;
                    if (Skip.Contains(k1) || Skip.Contains(k2) || SkipNow(k1, k2)) continue;
                    if (IsGamepad(e)) continue;
                    string desc = e.Description?.Description ?? "";
                    if (desc.Contains("[Synced with Server]") && !desc.Contains("[Not Synced with Server]"))
                    {
                        SkippedSynced.Add(guid + " / " + e.Definition.Key);
                        continue;
                    }
                    string key = order.ContainsKey(k1) ? k1 : k2;
                    items.Add(new KeyBindItem
                    {
                        Entry = e,
                        Kind = kind,
                        Label = label.TryGetValue(key, out string l) ? l : e.Definition.Key,
                        Order = order.TryGetValue(key, out int o) ? o : 10000 + items.Count,
                        Guid = guid,
                        Own = guid == Everheim,
                    });
                }
            }
            return items.OrderBy(i => i.Order).ToList();
        }

        private static void AddEverheim(List<KeyBindItem> items, ConfigFile cfg, string section, string key,
            Dictionary<string, int> order, Dictionary<string, string> label)
        {
            if (!TryEntry(cfg, section, key, out ConfigEntryBase e) || e.SettingType != typeof(string)) return;
            string k = Everheim + "|" + section + "|" + key;
            if (SkipNow(k, Everheim + "||" + key)) return;
            items.Add(new KeyBindItem
            {
                Entry = e,
                Kind = KeyValueKind.Name,
                Label = label.TryGetValue(k, out string l) ? l : key,
                Order = order.TryGetValue(k, out int o) ? o : 9000 + items.Count,
                Guid = Everheim,
                Own = true,
            });
        }

        private static bool TryEntry(ConfigFile cfg, string section, string key, out ConfigEntryBase entry)
        {
            entry = null;
            foreach (var kv in cfg)
            {
                if (kv.Key.Section == section && kv.Key.Key == key) { entry = kv.Value; return true; }
            }
            return false;
        }

        private static bool IsGamepad(ConfigEntryBase e)
        {
            string name = e.Definition.Key;
            if (name.IndexOf("Gamepad", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Controller", StringComparison.OrdinalIgnoreCase) >= 0
                || name.IndexOf("Joystick", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return IsJoy(e.DefaultValue) || IsJoy(e.BoxedValue);
        }

        private static bool IsJoy(object v)
        {
            if (v is KeyCode k) return (int)k >= (int)KeyCode.JoystickButton0;
            if (v is KeyboardShortcut s) return (int)s.MainKey >= (int)KeyCode.JoystickButton0;
            return false;
        }
    }

    /// <summary>キーの値の作り方と、画面に出す文字。</summary>
    internal static class KeyBindText
    {
        public static readonly KeyCode[] Modifiers =
        {
            KeyCode.LeftShift, KeyCode.RightShift, KeyCode.LeftControl, KeyCode.RightControl,
            KeyCode.LeftAlt, KeyCode.RightAlt, KeyCode.AltGr, KeyCode.LeftCommand, KeyCode.RightCommand,
        };

        public static bool IsModifier(KeyCode k) => Array.IndexOf(Modifiers, k) >= 0;

        public static object MakeValue(KeyValueKind kind, KeyCode main, KeyCode[] mods)
        {
            switch (kind)
            {
                case KeyValueKind.Shortcut: return new KeyboardShortcut(main, mods);
                case KeyValueKind.KeyCode: return main;
                default: return main.ToString();
            }
        }

        public static string Show(KeyValueKind kind, object v)
        {
            if (v is KeyboardShortcut s)
            {
                if (s.MainKey == KeyCode.None) return "-";
                var sb = new StringBuilder();
                foreach (KeyCode m in s.Modifiers) sb.Append(Name(m)).Append(" + ");
                return sb.Append(Name(s.MainKey)).ToString();
            }
            if (v is KeyCode k) return k == KeyCode.None ? "-" : Name(k);
            if (v is string str)
            {
                str = str.Trim();
                if (str.Length == 0) return "-";
                return Enum.TryParse(str, true, out KeyCode kk) ? Name(kk) : str;
            }
            return "-";
        }

        public static string Name(KeyCode k)
        {
            switch (k)
            {
                case KeyCode.Mouse0: return "左クリック";
                case KeyCode.Mouse1: return "右クリック";
                case KeyCode.Mouse2: return "中クリック";
                case KeyCode.Mouse3: return "マウス4";
                case KeyCode.Mouse4: return "マウス5";
                case KeyCode.Mouse5: return "マウス6";
                case KeyCode.Mouse6: return "マウス7";
                case KeyCode.LeftShift: return "左Shift";
                case KeyCode.RightShift: return "右Shift";
                case KeyCode.LeftControl: return "左Ctrl";
                case KeyCode.RightControl: return "右Ctrl";
                case KeyCode.LeftAlt: return "左Alt";
                case KeyCode.RightAlt: return "右Alt";
                case KeyCode.Space: return "Space";
                case KeyCode.Return: return "Enter";
                case KeyCode.LeftArrow: return "←";
                case KeyCode.RightArrow: return "→";
                case KeyCode.UpArrow: return "↑";
                case KeyCode.DownArrow: return "↓";
                case KeyCode.BackQuote: return "`";
            }
            if (k >= KeyCode.Alpha0 && k <= KeyCode.Alpha9) return ((int)(k - KeyCode.Alpha0)).ToString();
            if (k >= KeyCode.Keypad0 && k <= KeyCode.Keypad9) return "テンキー" + (int)(k - KeyCode.Keypad0);
            return k.ToString();
        }
    }

    /// <summary>キー設定の画面に付いて、足した行とキーの受け取りを持つ。</summary>
    internal sealed class KeyBindRows : MonoBehaviour
    {
        private const string Tag = "[KeyBind]";

        private sealed class Row
        {
            public KeyBindItem Item;
            public Button Button;
            public TMP_Text KeyText;
            public object Staged;      // 決定で書く値（null＝変えていない）
        }

        private static readonly FieldInfo FKeys = AccessTools.Field(typeof(KeyboardMouseSettings), "m_keys");
        private static readonly FieldInfo FRows = AccessTools.Field(typeof(KeyboardMouseSettings), "m_keyRows");
        private static readonly FieldInfo FBindDialog = AccessTools.Field(typeof(KeyboardMouseSettings), "m_bindDialog");
        private static readonly FieldInfo FBlockDelay = AccessTools.Field(typeof(KeyboardMouseSettings), "m_blockInputDelay");
        private static readonly MethodInfo MEnableKeys = AccessTools.Method(typeof(KeyboardMouseSettings), "EnableKeys");

        private static KeyCode[] _codes;

        private KeyboardMouseSettings _kms;
        private readonly List<Row> _rows = new List<Row>();
        private Row _capturing;
        private float _captureStart;
        private KeyCode _pendingMod = KeyCode.None;

        // ------------------------------------------------------------ 行を足す

        public void Build(KeyboardMouseSettings kms)
        {
            _kms = kms;
            var keys = FKeys?.GetValue(kms) as List<KeySetting>;
            if (keys == null || keys.Count == 0 || keys[0].m_keyTransform == null)
            {
                Plugin.Log.LogWarning($"{Tag} バニラのキーの行が見つからない。足さない");
                return;
            }
            int rows = FRows != null ? (int)FRows.GetValue(kms) : 13;
            if (rows < 1) rows = 13;

            List<KeyBindItem> items = KeyBindCatalog.Collect();
            if (items.Count == 0) return;

            RectTransform first = keys[0].m_keyTransform;
            RectTransform parent = first.parent as RectTransform;
            RectTransform template = first;
            bool layoutDriven = parent != null && parent.GetComponent<LayoutGroup>() != null;

            // 行の間隔と列の間隔（バニラの並びは列ごと＝ index = 列 * rows + 行）
            Vector2 p0 = first.anchoredPosition;
            Vector2 rowStep = keys.Count > 1 && keys[1].m_keyTransform.parent == parent
                ? keys[1].m_keyTransform.anchoredPosition - p0
                : new Vector2(0f, -first.rect.height);
            Vector2 colStep = keys.Count > rows && keys[rows].m_keyTransform.parent == parent
                ? keys[rows].m_keyTransform.anchoredPosition - p0
                : new Vector2(first.rect.width, 0f);
            int cols = keys.Count > rows ? 2 : 1;
            int startRow = Math.Min(rows, (keys.Count + cols - 1) / cols);

            // 並べ役に並べられているバニラの行（足す前・兄弟の順）
            var vanillaKids = new List<RectTransform>();
            if (layoutDriven)
                foreach (Transform c in parent)
                    if (c is RectTransform crt && InLayout(crt)) vanillaKids.Add(crt);
            var ownRts = new List<RectTransform>();
            var otherRts = new List<RectTransform>();

            for (int i = 0; i < items.Count; i++)
            {
                GameObject go = Instantiate(template.gameObject, parent, false);
                go.name = "Everheim_Key_" + i;
                StripLocalize(go);
                var rt = (RectTransform)go.transform;
                if (!layoutDriven)
                {
                    int col = i % cols;
                    int row = startRow + i / cols;
                    rt.anchoredPosition = p0 + rowStep * row + colStep * col;
                }
                else
                {
                    rt.SetAsLastSibling();
                }

                Button btn = go.GetComponentInChildren<Button>(true);
                if (btn == null) { Destroy(go); continue; }
                btn.onClick.RemoveAllListeners();
                TMP_Text keyText = btn.GetComponentInChildren<TMP_Text>(true);
                TMP_Text labelText = go.GetComponentsInChildren<TMP_Text>(true)
                    .FirstOrDefault(t => !t.transform.IsChildOf(btn.transform));
                if (labelText != null) labelText.text = items[i].Label;

                var r = new Row { Item = items[i], Button = btn, KeyText = keyText };
                btn.onClick.AddListener(() => BeginCapture(r));
                btn.navigation = new Navigation { mode = Navigation.Mode.Automatic };   // 写し元の明示の行き先（バニラの隣の行）を持ち越さない
                _rows.Add(r);
                (items[i].Own ? ownRts : otherRts).Add(rt);
                Refresh(r);
            }

            string arranged = "-";
            GridLayoutGroup grid = layoutDriven ? parent.GetComponent<GridLayoutGroup>() : null;
            if (grid != null) arranged = ArrangeGrid(grid, parent, vanillaKids, ownRts, otherRts, cols);
            else if (!layoutDriven) GrowScrollContent(parent);
            if (grid != null && KeyBindConfig.WideLayout != null && KeyBindConfig.WideLayout.Value)
            {
                try { arranged += " 幅=" + FitRows(grid, parent); }
                catch (Exception e) { arranged += " 幅=失敗 " + e.Message; Plugin.Log.LogWarning($"{Tag} 一覧を広げられない: {e}"); }
            }
            LogLayout(parent, layoutDriven, rowStep, colStep, rows, keys.Count, arranged);
            _built = true;
            if (isActiveAndEnabled) Widen(true);
        }

        // ------------------------------------------------------------ 行の中の並びと幅（2026-11-19）
        //  作者「これなんか配置が統一性ない。それと、縦にはスクロールできるのに横が収まっていなくて見えずらい。まだ左右にスペースあるのだから広げて。」
        //  ・バニラは左の列が「名前 → キーの枠」、右の列が「キーの枠 → 名前」の鏡写し。足した行は左の列の写しなので、右の列で向きが混ざっていた。
        //    → どの行も「名前 → キーの枠」に揃える（左の列の行の余白・間・名前の寄せ方を写す）。
        //  ・キーの枠はいちばん長いキーの字が収まる幅に、名前もいちばん長い名前が収まる幅にして、セルを広げる。
        //    広げた分はパネル（Settings の Panel）の幅に足す。上限は画面（Panel の親）の幅の 94%。
        //    パネルは全部のタブで共通なので、このタブを開いている間だけ広げる（OnEnable／OnDisable）。

        private bool _built;
        private float _widen;
        private RectTransform _panel;
        private readonly List<RectTransform> _widenNodes = new List<RectTransform>();
        private readonly Dictionary<RectTransform, float> _origW = new Dictionary<RectTransform, float>();
        private bool _widened;

        private void OnEnable() { if (_built) Widen(true); }
        private void OnDisable() { Widen(false); }

        private void Widen(bool on)
        {
            if (_widen <= 0.5f || on == _widened) return;
            try
            {
                var targets = new List<RectTransform>();
                if (_panel != null) targets.Add(_panel);
                targets.AddRange(_widenNodes);
                foreach (RectTransform rt in targets)
                {
                    if (rt == null) continue;
                    if (on)
                    {
                        _origW[rt] = rt.rect.width;
                        rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, rt.rect.width + _widen);
                    }
                    else if (_origW.TryGetValue(rt, out float w))
                    {
                        rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, w);
                    }
                }
                _widened = on;
            }
            catch (Exception e) { FirstN.Log("kb_widen", 2, $"{Tag} パネルの幅を変えられない: {e.Message}"); }
        }

        private sealed class RowParts
        {
            public RectTransform Box;      // キーの枠の側（ボタンを含む、入れ物の直下の子）
            public RectTransform Name;     // 名前の側
            public RectTransform Holder;   // 2つの入れ物（行の中で一番下の共通の親）
            public TMP_Text Label, KeyText;
            public bool KeyOnRight;
            public float PadL, PadR, Gap, KeyW, KeyTextW;

            private static float X0(RectTransform t) => t.localPosition.x + t.rect.xMin;
            private static float X1(RectTransform t) => t.localPosition.x + t.rect.xMax;

            public static RowParts Of(RectTransform row)
            {
                Button btn = row.GetComponentInChildren<Button>(true);
                if (btn == null) return null;
                TMP_Text key = btn.GetComponentInChildren<TMP_Text>(true);
                TMP_Text lbl = row.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(t => !t.transform.IsChildOf(btn.transform));
                if (key == null || lbl == null) return null;
                Transform holder = btn.transform;
                while (holder != null && !lbl.transform.IsChildOf(holder)) holder = holder.parent;
                if (holder == null || !holder.IsChildOf(row)) return null;
                RectTransform box = Under(holder, btn.transform), name = Under(holder, lbl.transform);
                if (box == null || name == null || box == name) return null;
                var p = new RowParts { Box = box, Name = name, Holder = (RectTransform)holder, Label = lbl, KeyText = key };
                Rect h = p.Holder.rect;
                float a0 = X0(box), a1 = X1(box), b0 = X0(name), b1 = X1(name);
                p.KeyOnRight = (a0 + a1) > (b0 + b1);
                p.KeyW = a1 - a0;
                p.KeyTextW = ((RectTransform)key.transform).rect.width;
                if (p.KeyOnRight) { p.PadL = b0 - h.xMin; p.Gap = a0 - b1; p.PadR = h.xMax - a1; }
                else { p.PadL = a0 - h.xMin; p.Gap = b0 - a1; p.PadR = h.xMax - b1; }
                return p;
            }

            private static RectTransform Under(Transform holder, Transform t)
            {
                while (t != null && t.parent != holder) t = t.parent;
                return t as RectTransform;
            }

            /// <summary>入れ物の幅に追従する「名前 → キーの枠」に置き直す（行の幅が変わっても崩れない）。</summary>
            public void Layout(float keyW, float padL, float padR, float gap, TextAlignmentOptions align)
            {
                Box.anchorMin = new Vector2(1f, Box.anchorMin.y);
                Box.anchorMax = new Vector2(1f, Box.anchorMax.y);
                Box.pivot = new Vector2(1f, Box.pivot.y);
                Box.sizeDelta = new Vector2(keyW, Box.sizeDelta.y);
                Box.anchoredPosition = new Vector2(-padR, Box.anchoredPosition.y);
                Name.anchorMin = new Vector2(0f, Name.anchorMin.y);
                Name.anchorMax = new Vector2(1f, Name.anchorMax.y);
                Name.offsetMin = new Vector2(padL, Name.offsetMin.y);
                Name.offsetMax = new Vector2(-(padR + keyW + gap), Name.offsetMax.y);
                Label.alignment = align;
            }
        }

        /// <summary>行の入れ物から行まで、横に伸びない物を「今の余白のまま横に伸びる」へ替える（セルを広げたとき一緒に伸びるように）。</summary>
        private static void StretchX(RectTransform from, RectTransform row)
        {
            for (RectTransform n = from; n != null && n != row; n = n.parent as RectTransform)
            {
                var parentRt = n.parent as RectTransform;
                if (parentRt == null || !Mathf.Approximately(n.anchorMin.x, n.anchorMax.x)) continue;
                Rect pr = parentRt.rect;
                float left = n.localPosition.x + n.rect.xMin - pr.xMin;
                float right = pr.xMax - (n.localPosition.x + n.rect.xMax);
                n.anchorMin = new Vector2(0f, n.anchorMin.y);
                n.anchorMax = new Vector2(1f, n.anchorMax.y);
                n.offsetMin = new Vector2(left, n.offsetMin.y);
                n.offsetMax = new Vector2(-right, n.offsetMax.y);
            }
        }

        private string FitRows(GridLayoutGroup g, RectTransform grid)
        {
            int C = Math.Max(1, g.constraintCount);
            var parts = new List<RowParts>();
            foreach (Transform t in grid)
            {
                if (!(t is RectTransform rt) || !InLayout(rt) || rt.name.StartsWith("Everheim_KeySpacer")) continue;
                RowParts p = RowParts.Of(rt);
                if (p != null) parts.Add(p);
            }
            if (parts.Count == 0) return "行の部品が見つからない";
            RowParts refRow = parts.FirstOrDefault(p => p.KeyOnRight) ?? parts[0];
            float padL = Math.Max(0f, refRow.PadL), padR = Math.Max(0f, refRow.PadR), gap = Math.Max(4f, refRow.Gap);
            float keyW0 = refRow.KeyW;
            float textPad = Math.Max(10f, keyW0 - refRow.KeyTextW);
            float needKey = keyW0, needName = 0f;
            foreach (RowParts p in parts)
            {
                needKey = Math.Max(needKey, p.KeyText.GetPreferredValues(p.KeyText.text ?? "").x + textPad);
                needName = Math.Max(needName, p.Label.GetPreferredValues(p.Label.text ?? "").x + 4f);
            }

            float cell0 = g.cellSize.x;
            float want = padL + needName + gap + needKey + padR;
            _panel = null;
            for (Transform t = grid; t != null; t = t.parent)
                if (t.parent != null && t.parent.name.StartsWith("Settings")) { _panel = t as RectTransform; break; }
            float maxDelta = 0f;
            Canvas cv = _panel != null ? _panel.GetComponentInParent<Canvas>(true) : null;
            if (cv != null) cv = cv.rootCanvas;
            if (_panel != null && cv != null && Math.Abs(_panel.lossyScale.x) > 1e-5f)
            {
                float screenW = ((RectTransform)cv.transform).rect.width * cv.transform.lossyScale.x / _panel.lossyScale.x;   // パネルの単位にそろえた画面の幅
                maxDelta = Math.Max(0f, screenW * 0.94f - _panel.rect.width);
            }
            float cell = Mathf.Clamp(want, cell0, cell0 + maxDelta / C);
            float keyW = Mathf.Clamp(needKey, keyW0, Math.Max(keyW0, cell - padL - padR - gap - 80f));

            foreach (RowParts p in parts)
            {
                StretchX(p.Holder, (RectTransform)FindRowRoot(p.Holder, grid));
                StretchX((RectTransform)p.KeyText.transform, p.Box);    // 枠を広げたらキーの字も一緒に広がる
                StretchX((RectTransform)p.Label.transform, p.Name);
                p.Layout(keyW, padL, padR, gap, refRow.Label.alignment);
            }
            g.cellSize = new Vector2(cell, g.cellSize.y);
            _widen = (cell - cell0) * C;

            _widenNodes.Clear();
            if (_panel != null && _widen > 0.5f)
                for (RectTransform n = grid; n != null && n != _panel; n = n.parent as RectTransform)
                    if (Mathf.Approximately(n.anchorMin.x, n.anchorMax.x)) _widenNodes.Add(n);
            LayoutRebuilder.MarkLayoutForRebuild(grid);

            return $"行 {parts.Count}（右にキーの行 {parts.Count(p => p.KeyOnRight)}）・セル {cell0:0}→{cell:0}・キーの枠 {keyW0:0}→{keyW:0}（要る {needKey:0}）・名前 {needName:0}"
                + $"・余白 左{padL:0}/間{gap:0}/右{padR:0}・パネル {(_panel != null ? _panel.name + " " + _panel.rect.width.ToString("0") : "-")} を +{_widen:0}（上限 {maxDelta:0}）・幅を足す入れ物 {_widenNodes.Count}";
        }

        private static bool InLayout(RectTransform t)
        {
            if (!t.gameObject.activeSelf) return false;
            var ig = t.GetComponent<ILayoutIgnorer>();
            return ig == null || !ig.ignoreLayout;
        }

        private static int Ceil(int a, int b) => b <= 0 ? 0 : (a + b - 1) / b;

        /// <summary>
        /// 並べ役（GridLayoutGroup）を「列の数を固定して横から詰める」に替え、
        /// Everheim の行 → バニラの行（今までの見た目の位置のまま）→ ほかの mod の行 の順に並べ直し、高さを伸ばす。
        /// 🔴 2026-11-19: バニラの Grid は行の数を固定して列を右へ増やす並べ方と見られ（作者の写真: 縦のスクロールが一番下でも
        ///    バニラの行しか無い）、足した行（11/18 のログで 72 行）は見えない右の列へ流れていた。並べ方の設定に頼らず、ここで決める。
        /// </summary>
        private string ArrangeGrid(GridLayoutGroup g, RectTransform parent, List<RectTransform> vanilla,
            List<RectTransform> own, List<RectTransform> other, int maxCols)
        {
            string was = $"{g.startAxis}/{g.constraint}/{g.constraintCount} cell={g.cellSize} sp={g.spacing} h={parent.rect.height:0}";
            int n = vanilla.Count;
            int cnt = Math.Max(1, g.constraintCount);
            bool colMajor = g.startAxis == GridLayoutGroup.Axis.Vertical;
            int C, R;
            if (g.constraint == GridLayoutGroup.Constraint.FixedColumnCount) { C = cnt; R = Ceil(n, C); }
            else if (g.constraint == GridLayoutGroup.Constraint.FixedRowCount) { R = cnt; C = Ceil(n, R); }
            else { C = Math.Max(1, maxCols); R = Ceil(n, C); }
            if (C > Math.Max(1, maxCols)) { C = Math.Max(1, maxCols); R = Ceil(n, C); }
            if (C < 1) C = 1;

            var cells = new RectTransform[R * C];
            for (int k = 0; k < n; k++)
            {
                int r = colMajor ? k % R : k / C;
                int c = colMajor ? k / R : k % C;
                if (r < R && c < C) cells[r * C + c] = vanilla[k];
            }

            var order = new List<RectTransform>(own);
            while (order.Count % C != 0) order.Add(Spacer(parent));            // バニラの行を新しい段から始める
            foreach (RectTransform t in cells) order.Add(t != null ? t : Spacer(parent));
            order.AddRange(other);
            foreach (RectTransform t in order) t.SetAsLastSibling();

            g.startAxis = GridLayoutGroup.Axis.Horizontal;
            g.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            g.constraintCount = C;

            int lines = Ceil(order.Count, C);
            float need = g.padding.vertical + lines * g.cellSize.y + Math.Max(0, lines - 1) * g.spacing.y;
            float before = parent.rect.height;
            var fit = parent.GetComponent<ContentSizeFitter>();
            bool fitted = fit != null && fit.verticalFit != ContentSizeFitter.FitMode.Unconstrained;
            if (!fitted && need > before) parent.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, need);
            ScrollRect sr = parent.GetComponentInParent<ScrollRect>(true);
            RectTransform content = sr != null ? sr.content : null;
            if (content != null && content != parent && parent.IsChildOf(content) && need > before
                && content.GetComponent<ContentSizeFitter>() == null)
                content.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, content.rect.height + (need - before));
            LayoutRebuilder.MarkLayoutForRebuild(parent);

            return $"前 {was} → 横{C}列・{lines}段（Everheim {own.Count}・バニラ {n}（{R}段）・ほか {other.Count}）need={need:0} fitter={fitted}";
        }

        private static RectTransform Spacer(RectTransform parent)
        {
            var go = new GameObject("Everheim_KeySpacer", typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        private static void StripLocalize(GameObject go)
        {
            foreach (Component c in go.GetComponentsInChildren<Component>(true))
            {
                if (c != null && c.GetType().Name == "Localize") DestroyImmediate(c);
            }
        }

        private void GrowScrollContent(RectTransform parent)
        {
            ScrollRect sr = parent.GetComponentInParent<ScrollRect>(true);
            RectTransform content = sr != null ? sr.content : null;
            if (content == null || content.GetComponent<ContentSizeFitter>() != null || _rows.Count == 0) return;

            float minY = float.MaxValue;
            var corners = new Vector3[4];
            foreach (Row r in _rows)
            {
                ((RectTransform)FindRowRoot(r.Button.transform, parent)).GetWorldCorners(corners);
                foreach (Vector3 c in corners) minY = Math.Min(minY, content.InverseTransformPoint(c).y);
            }
            float needed = content.rect.yMax - minY + 8f;
            if (needed > content.rect.height)
            {
                content.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, needed);
            }
        }

        private static Transform FindRowRoot(Transform t, Transform parent)
        {
            while (t.parent != null && t.parent != parent) t = t.parent;
            return t;
        }

        private void LogLayout(RectTransform parent, bool layoutDriven, Vector2 rowStep, Vector2 colStep, int rows, int vanilla, string arranged)
        {
            if (KeyBindConfig.LogLayout == null || !KeyBindConfig.LogLayout.Value) return;
            ScrollRect sr = parent != null ? parent.GetComponentInParent<ScrollRect>(true) : null;
            string path = "";
            for (Transform t = parent; t != null; t = t.parent) path = t.name + "/" + path;
            Plugin.Log.LogInfo($"{Tag} 足した行 {_rows.Count}（バニラ {vanilla}・{rows} 行ずつ）。親={path} layout={layoutDriven} "
                + $"行の間隔={rowStep} 列の間隔={colStep} scroll={(sr != null)} content="
                + (sr != null && sr.content != null ? $"{sr.content.name} h={sr.content.rect.height:0} pivot={sr.content.pivot}" : "-")
                + $" 並べ直し={arranged}");
            if (KeyBindCatalog.SkippedSynced.Count > 0)
                Plugin.Log.LogInfo($"{Tag} サーバーが上書きするので出さない: {string.Join(", ", KeyBindCatalog.SkippedSynced)}");
        }

        private void Refresh(Row r)
        {
            if (r.KeyText == null) return;
            object v = r.Staged ?? r.Item.Entry.BoxedValue;
            r.KeyText.text = KeyBindText.Show(r.Item.Kind, v);
        }

        // ------------------------------------------------------------ キーを受け取る

        private void BeginCapture(Row r)
        {
            if (_capturing != null) return;
            _capturing = r;
            _captureStart = Time.unscaledTime;
            _pendingMod = KeyCode.None;
            global::Settings.instance?.BlockNavigation(true);
            SetInteractable(false);
            (FBindDialog?.GetValue(_kms) as GameObject)?.SetActive(true);
            HoldVanillaDialog();
        }

        // バニラの Update は「ZInput の割り当て中でなければ画面を閉じる」ので、待ち時間を伸ばして閉じさせない。
        private void HoldVanillaDialog() => FBlockDelay?.SetValue(_kms, 1e9f);

        private void Update()
        {
            if (_capturing == null) return;
            HoldVanillaDialog();
            if (Time.unscaledTime - _captureStart < 0.2f) return;

            if (Input.GetKeyDown(KeyCode.Escape)) { EndCapture(); return; }

            if (_codes == null)
            {
                _codes = ((KeyCode[])Enum.GetValues(typeof(KeyCode)))
                    .Where(k => k != KeyCode.None && k != KeyCode.Escape && (int)k < (int)KeyCode.JoystickButton0)
                    .Distinct().ToArray();
            }

            foreach (KeyCode k in _codes)
            {
                if (KeyBindText.IsModifier(k))
                {
                    if (Input.GetKeyDown(k)) _pendingMod = k;
                    else if (Input.GetKeyUp(k) && k == _pendingMod) { Commit(k, new KeyCode[0]); return; }
                    continue;
                }
                if (!Input.GetKeyDown(k)) continue;
                KeyCode[] mods = _capturing.Item.Kind == KeyValueKind.Shortcut
                    ? KeyBindText.Modifiers.Where(Input.GetKey).ToArray()
                    : new KeyCode[0];
                Commit(k, mods);
                return;
            }
        }

        private void Commit(KeyCode main, KeyCode[] mods)
        {
            Row r = _capturing;
            r.Staged = KeyBindText.MakeValue(r.Item.Kind, main, mods);
            Refresh(r);
            EndCapture();
        }

        private void EndCapture()
        {
            _capturing = null;
            (FBindDialog?.GetValue(_kms) as GameObject)?.SetActive(false);
            FBlockDelay?.SetValue(_kms, 0f);
            StartCoroutine(Release());
        }

        // 同じフレームの Esc で設定画面ごと閉じないよう、1フレーム待ってから戻す（バニラの DelayedKeyEnable と同じ）。
        private IEnumerator Release()
        {
            yield return null;
            SetInteractable(true);
            global::Settings.instance?.BlockNavigation(false);
        }

        private void SetInteractable(bool on)
        {
            try { MEnableKeys?.Invoke(_kms, new object[] { on }); } catch { }
            foreach (Row r in _rows) if (r.Button != null) r.Button.interactable = on;
        }

        // ------------------------------------------------------------ 決定・初期設定に戻す

        public void Apply()
        {
            int n = 0;
            var touched = new List<KeyBindItem>();
            foreach (Row r in _rows)
            {
                if (r.Staged == null) continue;
                try
                {
                    if (!Equals(r.Item.Entry.BoxedValue, r.Staged))
                    {
                        r.Item.Entry.BoxedValue = r.Staged;
                        n++;
                    }
                    touched.Add(r.Item);   // 同じ値でも控える（配った設定が後で別の値にしても、この画面で選んだ値に戻す）
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"{Tag} {r.Item.Entry.Definition} に書けない: {e.Message}");
                }
                r.Staged = null;
            }
            if (touched.Count > 0)
            {
                try { KeyBindStore.Remember(touched); }
                catch (Exception e) { Plugin.Log.LogWarning($"{Tag} 控えを書けない: {e.Message}"); }
            }
            if (n > 0) Plugin.Log.LogInfo($"{Tag} キーを {n} 件変えた: " + string.Join(", ", touched.Select(t => t.Label + "=" + t.Entry.GetSerializedValue()).ToArray()));
        }

        public void ResetToDefaults()
        {
            foreach (Row r in _rows)
            {
                r.Staged = r.Item.Entry.DefaultValue;
                Refresh(r);
            }
        }
    }

    [HarmonyPatch(typeof(KeyboardMouseSettings), nameof(KeyboardMouseSettings.Initialize))]
    internal static class KeyBind_Initialize
    {
        private static void Postfix(KeyboardMouseSettings __instance)
        {
            if (KeyBindConfig.Enabled == null || !KeyBindConfig.Enabled.Value) return;
            if (__instance.GetComponent<KeyBindRows>() != null) return;
            try { __instance.gameObject.AddComponent<KeyBindRows>().Build(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning("[KeyBind] 行を足せない: " + e); }
        }
    }

    [HarmonyPatch(typeof(KeyboardMouseSettings), nameof(KeyboardMouseSettings.OnOkAsync))]
    internal static class KeyBind_Ok
    {
        private static void Prefix(KeyboardMouseSettings __instance)
        {
            __instance.GetComponent<KeyBindRows>()?.Apply();
        }
    }

    [HarmonyPatch(typeof(KeyboardMouseSettings), nameof(KeyboardMouseSettings.ResetBindings))]
    internal static class KeyBind_Reset
    {
        private static void Postfix(KeyboardMouseSettings __instance)
        {
            __instance.GetComponent<KeyBindRows>()?.ResetToDefaults();
        }
    }
}
