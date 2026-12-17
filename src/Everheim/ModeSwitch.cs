using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 境界銀のクレイモア（BWA_Claymore）と境界銀のフィスト（SilverFistsHTD）を、
    /// 1本の個体のままキーで 通常 → 斬特化 → 霊特化 → 通常… と切り替える。
    ///
    /// 🔴 モードはその個体の <c>ItemData.m_customData</c> にだけ記録する。SharedData は一切書き換えない
    ///    （一時的に書いて戻すこともしない）。値は「読み取り箇所」の戻り値に差分を足して変える。
    ///
    /// 逆コンパイルで確かめた土台（1.0 実機 assembly_valheim.dll・ilspycmd）:
    ///   ・ダメージ: <c>ItemData.GetDamage(int quality, float worldLevel)</c> が m_shared.m_damages ＋ PerLevel を返す。
    ///     攻撃（Attack.cs の <c>m_weapon.GetDamage()</c>）もツールチップ（GetTooltip の <c>item.GetDamage(qualityLevel, worldLevel)</c>）も
    ///     ここを通る。引数なしの GetDamage() はこれを呼ぶだけ。
    ///   ・ブロック: <c>ItemData.GetBaseBlockPower(int quality)</c>。GetBlockPower（防御の計算）も
    ///     AddBlockTooltip（ツールチップ）もここを通る。
    ///   ・パリィ: <c>m_shared.m_timedBlockBonus</c> を読むのは Humanoid.BlockAttack（掛け算）と
    ///     ItemData.AddBlockTooltip（表示）だけ。BlockAttack は掛けた直後に
    ///     <c>GetSEMan().ModifyTimedBlockBonus(ref timedBlockBonus)</c> を呼ぶ（呼び出し元はここ1か所）ので、
    ///     その Postfix で「モードのパリィ ÷ SharedData のパリィ」を掛けて置き換える。表示は GetTooltip の文字列を直す。
    ///   ・保存: ItemData.Save/Load（ZPackage）と Inventory の保存が m_customData を書く。
    ///     ItemDrop.SaveToZDO は itemData.Save(pkg) を ZDO に入れるので、地面に落として他人が拾っても残る。
    /// </summary>
    internal static class ModeSwitchConfig
    {
        private const string Section = "86_ModeSwitch";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Key;
        public static ConfigEntry<bool> LogOnStart;

        // [対象][モード 1=斬特化 2=霊特化]
        public static readonly ConfigEntry<float>[,] Slash = new ConfigEntry<float>[2, 3];
        public static readonly ConfigEntry<float>[,] Spirit = new ConfigEntry<float>[2, 3];
        public static readonly ConfigEntry<float>[,] Block = new ConfigEntry<float>[2, 3];
        public static readonly ConfigEntry<float>[,] Parry = new ConfigEntry<float>[2, 3];

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "境界銀のクレイモア・境界銀のフィストのモード切替（通常→斬特化→霊特化）。false なら常に通常（SharedData のまま）。");
            Key = config.Bind(Section, "Key", "B",
                "モードを切り替えるキー（UnityEngine.KeyCode の名前）。対象の武器を装備しているときだけ効く。" +
                "既定の B はバニラの既定の割り当てに無い。");
            LogOnStart = config.Bind(Section, "LogOnStart", true, "起動時に各モードの実効値をログへ出す。");

            // 既定値は決裁（霧の地④ #10〜#12）。通常は SharedData のまま、斬特化・霊特化は通常からの差分。パリィだけは置き換え。
            BindTarget(config, 0, "Claymore", 80f, 20f, 1.5f, 2.5f);
            BindTarget(config, 1, "Fists", 50f, 6f, 4.5f, 7.5f);
        }

        private static void BindTarget(ConfigFile config, int t, string key, float dmg, float block, float parrySlash, float parrySpirit)
        {
            Slash[t, 1] = config.Bind(Section, key + "SlashMode_SlashDelta", dmg, "斬特化: 斬ダメージに足す値（通常からの差分）。");
            Spirit[t, 1] = config.Bind(Section, key + "SlashMode_SpiritDelta", -dmg, "斬特化: 霊ダメージに足す値。");
            Block[t, 1] = config.Bind(Section, key + "SlashMode_BlockDelta", block, "斬特化: ブロック力に足す値。");
            Parry[t, 1] = config.Bind(Section, key + "SlashMode_Parry", parrySlash, "斬特化: パリィ倍率（置き換え）。");
            Slash[t, 2] = config.Bind(Section, key + "SpiritMode_SlashDelta", -dmg, "霊特化: 斬ダメージに足す値。");
            Spirit[t, 2] = config.Bind(Section, key + "SpiritMode_SpiritDelta", dmg, "霊特化: 霊ダメージに足す値。");
            Block[t, 2] = config.Bind(Section, key + "SpiritMode_BlockDelta", -block, "霊特化: ブロック力に足す値。");
            Parry[t, 2] = config.Bind(Section, key + "SpiritMode_Parry", parrySpirit, "霊特化: パリィ倍率（置き換え）。");
        }
    }

    internal static class ModeSwitch
    {
        public const string Tag = "[Everheim/モード切替]";
        public const string CustomKey = "evar_mode";
        public static readonly string[] Targets = { "BWA_Claymore", "SilverFistsHTD" };
        public static readonly string[] TargetJa = { "境界銀のクレイモア", "境界銀のフィスト" };
        public static readonly string[] ModeJa = { "通常", "斬特化", "霊特化" };

        /// <summary>対象の番号（0=クレイモア 1=フィスト）。対象外は -1。</summary>
        public static int TargetIndex(ItemDrop.ItemData item)
        {
            if (item == null || item.m_dropPrefab == null) return -1;
            string n = item.m_dropPrefab.name;
            for (int i = 0; i < Targets.Length; i++)
                if (n == Targets[i]) return i;
            return -1;
        }

        /// <summary>その個体のモード（0=通常 1=斬特化 2=霊特化）。記録が無ければ通常。</summary>
        public static int GetMode(ItemDrop.ItemData item)
        {
            if (item?.m_customData == null) return 0;
            if (item.m_customData.TryGetValue(CustomKey, out string s) && int.TryParse(s, out int m) && m >= 0 && m <= 2) return m;
            return 0;
        }

        public static void SetMode(ItemDrop.ItemData item, int mode)
        {
            if (mode == 0) item.m_customData.Remove(CustomKey);
            else item.m_customData[CustomKey] = mode.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>効いているなら (対象, モード≠0) を返す。</summary>
        public static bool Active(ItemDrop.ItemData item, out int t, out int mode)
        {
            t = -1; mode = 0;
            if (ModeSwitchConfig.Enabled == null || !ModeSwitchConfig.Enabled.Value) return false;
            t = TargetIndex(item);
            if (t < 0) return false;
            mode = GetMode(item);
            return mode != 0;
        }

        /// <summary>パリィ倍率（モード込み）。BlockAttack への差し込みと起動時ログの両方がこれを使う。</summary>
        public static float ParryMultiplier(ItemDrop.ItemData item)
        {
            float shared = item.m_shared.m_timedBlockBonus;
            if (!Active(item, out int t, out int mode)) return shared;
            return ModeSwitchConfig.Parry[t, mode].Value;
        }

        // ---------------- 起動時ログ ----------------

        public static void LogValues(string when)
        {
            if (ModeSwitchConfig.LogOnStart == null || !ModeSwitchConfig.LogOnStart.Value) return;
            ObjectDB db = ObjectDB.instance;
            if (db == null) return;
            for (int t = 0; t < Targets.Length; t++)
            {
                GameObject prefab = db.GetItemPrefab(Targets[t]);
                ItemDrop drop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
                if (drop == null)
                {
                    Plugin.Log.LogWarning($"{Tag} {Targets[t]} が ObjectDB に無い（{when}）。何もしない");
                    continue;
                }
                foreach (int q in new[] { 1, 4 })
                {
                    var parts = new List<string>();
                    for (int mode = 0; mode < 3; mode++)
                    {
                        ItemDrop.ItemData tmp = drop.m_itemData.Clone();   // 一時的な個体。prefab の個体には触らない
                        tmp.m_dropPrefab = prefab;
                        tmp.m_quality = q;
                        tmp.m_worldLevel = 0;
                        SetMode(tmp, mode);
                        // 🔴 差し込んだ関数そのもの（Harmony の Postfix が当たった GetDamage / GetBaseBlockPower）を呼ぶ
                        HitData.DamageTypes d = tmp.GetDamage(q, 0f);
                        float block = tmp.GetBaseBlockPower(q);
                        float parry = ParryMultiplier(tmp);
                        parts.Add($"{ModeJa[mode]} 斬{d.m_slash:0.#}/霊{d.m_spirit:0.#} ブロック{block:0.#} パリィ×{parry:0.0#}");
                    }
                    Plugin.Log.LogInfo($"{Tag} 当てた {TargetJa[t]} 品質{q} {string.Join(" → ", parts.ToArray())}（{when}）");
                }
            }
        }

        // ---------------- キー入力 ----------------

        public static void Tick(Player player)
        {
            if (ModeSwitchConfig.Enabled == null || !ModeSwitchConfig.Enabled.Value) return;
            if (player == null || player != Player.m_localPlayer) return;
            if (!TryParseKey(ModeSwitchConfig.Key.Value, out KeyCode code) || !Input.GetKeyDown(code)) return;
            if (Chat.instance != null && Chat.instance.HasFocus()) return;
            if (Console.IsVisible() || TextInput.IsVisible()) return;
            if (InventoryGui.IsVisible() || StoreGui.IsVisible() || Menu.IsVisible()) return;
            if (Minimap.IsOpen()) return;

            ItemDrop.ItemData weapon = player.GetCurrentWeapon();
            int t = TargetIndex(weapon);
            if (t < 0) return;

            int next = (GetMode(weapon) + 1) % 3;
            SetMode(weapon, next);
            player.Message(MessageHud.MessageType.Center, $"{TargetJa[t]}：{ModeJa[next]}");
        }

        private static string _lastKeyName;
        private static KeyCode _lastKey;
        private static bool _lastOk;

        private static bool TryParseKey(string name, out KeyCode code)
        {
            if (name != _lastKeyName)
            {
                _lastKeyName = name;
                try { _lastKey = (KeyCode)Enum.Parse(typeof(KeyCode), name, true); _lastOk = _lastKey != KeyCode.None; }
                catch { _lastOk = false; Plugin.Log.LogWarning($"{Tag} キー名 '{name}' を読めない。切り替えは効かない"); }
            }
            code = _lastKey;
            return _lastOk;
        }
    }

    // ---------------- 差し込み ----------------

    /// <summary>ダメージ。Priority.First で EpicLoot の Postfix（既定 400・％上昇など）より先に差分を足す。</summary>
    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetDamage), new[] { typeof(int), typeof(float) })]
    public static class ModeSwitch_ItemData_GetDamage
    {
        [HarmonyPriority(Priority.First)]
        private static void Postfix(ItemDrop.ItemData __instance, ref HitData.DamageTypes __result)
        {
            try
            {
                if (!ModeSwitch.Active(__instance, out int t, out int mode)) return;
                __result.m_slash = Mathf.Max(0f, __result.m_slash + ModeSwitchConfig.Slash[t, mode].Value);
                __result.m_spirit = Mathf.Max(0f, __result.m_spirit + ModeSwitchConfig.Spirit[t, mode].Value);
            }
            catch (Exception e) { Plugin.Log.LogError($"{ModeSwitch.Tag} GetDamage で失敗: {e}"); }
        }
    }

    /// <summary>ブロック力。GetBlockPower（防御）もツールチップもここを通る。</summary>
    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetBaseBlockPower), new[] { typeof(int) })]
    public static class ModeSwitch_ItemData_GetBaseBlockPower
    {
        [HarmonyPriority(Priority.First)]
        private static void Postfix(ItemDrop.ItemData __instance, ref float __result)
        {
            try
            {
                if (!ModeSwitch.Active(__instance, out int t, out int mode)) return;
                __result = Mathf.Max(0f, __result + ModeSwitchConfig.Block[t, mode].Value);
            }
            catch (Exception e) { Plugin.Log.LogError($"{ModeSwitch.Tag} GetBaseBlockPower で失敗: {e}"); }
        }
    }

    /// <summary>
    /// パリィ。Humanoid.BlockAttack はパリィ成立時だけ `timedBlockBonus *= m_shared.m_timedBlockBonus` の直後に
    /// この関数を呼ぶ。ここで「モードの倍率 ÷ SharedData の倍率」を掛けて、SharedData の倍率をモードの倍率に置き換える。
    /// </summary>
    [HarmonyPatch(typeof(SEMan), nameof(SEMan.ModifyTimedBlockBonus))]
    public static class ModeSwitch_SEMan_ModifyTimedBlockBonus
    {
        private static readonly Func<Humanoid, ItemDrop.ItemData> GetCurrentBlocker =
            AccessTools.MethodDelegate<Func<Humanoid, ItemDrop.ItemData>>(AccessTools.Method(typeof(Humanoid), "GetCurrentBlocker"));

        private static void Postfix(Character ___m_character, ref float timedBlockBonus)
        {
            try
            {
                if (!(___m_character is Humanoid h)) return;
                ItemDrop.ItemData blocker = GetCurrentBlocker(h);   // protected なので反射で呼ぶ
                if (blocker == null || !ModeSwitch.Active(blocker, out _, out _)) return;
                float shared = blocker.m_shared.m_timedBlockBonus;
                if (shared <= 0f) return;
                timedBlockBonus *= ModeSwitch.ParryMultiplier(blocker) / shared;
            }
            catch (Exception e) { Plugin.Log.LogError($"{ModeSwitch.Tag} ModifyTimedBlockBonus で失敗: {e}"); }
        }
    }

    /// <summary>
    /// ツールチップのパリィ倍率。バニラ（AddBlockTooltip）も EpicLoot（MagicTooltip）も
    /// `$item_parrybonus: <color=…>N x</color>` の形で SharedData 由来の数を出すので、その数に同じ比を掛けて書き直す。
    /// </summary>
    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetTooltip),
        new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool) })]
    public static class ModeSwitch_ItemData_GetTooltip
    {
        private static readonly Regex Parry = new Regex(@"(\$item_parrybonus: <color=[^>]*>)([0-9]+(?:[.,][0-9]+)?)(x</color>)");

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ItemDrop.ItemData item, ref string __result)
        {
            try
            {
                if (string.IsNullOrEmpty(__result) || item == null) return;
                if (ModeSwitchConfig.Enabled == null || !ModeSwitchConfig.Enabled.Value) return;
                if (ModeSwitch.TargetIndex(item) < 0) return;
                // 通常モード（mode=0）でも行を出す。差分（パリィの書き直し）は Active（mode≠0）のときだけ。
                if (ModeSwitch.Active(item, out _, out int mode))
                {
                    float shared = item.m_shared.m_timedBlockBonus;
                    if (shared > 0f)
                    {
                        float ratio = ModeSwitch.ParryMultiplier(item) / shared;
                        __result = Parry.Replace(__result, m =>
                        {
                            if (!float.TryParse(m.Groups[2].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) return m.Value;
                            return m.Groups[1].Value + (v * ratio).ToString("0.#", CultureInfo.InvariantCulture) + m.Groups[3].Value;
                        });
                    }
                }
                else mode = 0;
                string key = ModeSwitchConfig.Key != null ? ModeSwitchConfig.Key.Value : "";
                __result += $"\n<color=orange>モード: {ModeSwitch.ModeJa[mode]}（{key} で切替）</color>";
            }
            catch (Exception e) { Plugin.Log.LogError($"{ModeSwitch.Tag} GetTooltip で失敗: {e}"); }
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class ModeSwitch_Player_Update
    {
        private static void Postfix(Player __instance)
        {
            try { ModeSwitch.Tick(__instance); }
            catch (Exception e) { Plugin.Log.LogError($"{ModeSwitch.Tag} 入力処理で失敗: {e}"); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ModeSwitch_ObjectDB_Awake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try { ModeSwitch.LogValues("ObjectDB.Awake"); }
            catch (Exception e) { Plugin.Log.LogError($"{ModeSwitch.Tag} 起動時ログで失敗: {e}"); }
        }
    }
}
