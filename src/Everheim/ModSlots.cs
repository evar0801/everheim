using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 266_ModSlots — アクセサリーを全部「装飾」の5枠で着ける（2026-11-23 作者）。
    ///
    /// 作者の言葉:「task3.extraslotのやつ、全部装飾で完結できるようにしたい。だから、装飾は何でもはいる枠で、5個がいい。これ以上は性能的に壊れちゃう。」
    ///             「task8.アクセサリー系はどこに装着するかタグをつけた方が良い。そして、装身具の枠をつぶして装飾5枠だけにしたい。」
    ///
    /// それまで（同じ日の朝・V-578）: AzuEPI 頼みの mod の品（Backpacks の背負い袋・MagicRevamp の呪文の書・Vikings Magic の魔典・
    ///   MagicPlugin の魔導書とイヤリング）に、ExtraSlots の専用の枠を4つ足していた。バニラの「装身具」（Trinket）の枠も別にあった。
    /// いま:
    ///   ① 専用の枠は足さない。ExtraSlots の装飾の枠（Utility・ExtraUtility1〜4 の5つ）の判定を差し替え、
    ///      装飾品（Utility）・装身具（Trinket）・背負い袋・魔典・魔導書・イヤリングのどれでも入るようにする。
    ///   ② 装身具の枠は出さない（ExtraSlots の Trinket の枠を使えなくする）。そこにあった品は ExtraSlots の検査が装飾の枠か持ち物へ動かす。
    ///   ③ 着けているアクセサリーは合わせて5つまで。6つ目を着けたら外して「装飾の枠がいっぱい」と出す。
    ///      入り直したときに5つを超えていたら（専用の枠に着けていた人）、枠に入れなかった分を外す（品は持ち物に残る。満杯なら ExtraSlots が後で置き直す）。
    ///   ④ 品の説明に、入る枠の名前を1行出す（AccessoryTag）。
    /// 各 mod が覚える装備（Backpacks の背負う1つ・MagicPlugin の _magicSlots・魔典・バニラの m_trinketItem）は今までどおり各 mod が持つ。
    /// ExtraSlots は「装備中の品を合う枠へ動かす」作りなので、枠の判定を広げるだけで中身は揃う。
    /// MagicPlugin だけは、装備の処理が埋め込みの AzuEPI の IsLoaded() で止まっているので、その IsLoaded() を true にする（V-578 のまま）。
    /// 他人の mod の dll は書き換えない（リフレクションと Harmony だけ）。ExtraSlots が無いとき・AzuEPI があるときは何もしない。
    /// </summary>
    internal static class ModSlotsConfig
    {
        public const string Section = "266_ModSlots";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> MagicPlugin;
        public static ConfigEntry<int> MaxAccessories;
        public static ConfigEntry<bool> Tag;

        internal static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "true で、装飾の5枠に何でも（装飾品・装身具・背負い袋・魔典・魔導書・イヤリング）入るようにし、装身具の枠を出さない（ExtraSlots があり AzuEPI が無いときだけ）。変えたら再起動。");
            MagicPlugin = c.Bind(Section, "MagicPlugin", true, "MagicPlugin の魔導書・イヤリングの装備の処理を有効にする（埋め込みの AzuEPI の IsLoaded を true にする）。変えたら再起動。");
            MaxAccessories = c.Bind(Section, "MaxAccessories", 5, "同時に着けられるアクセサリーの数（装飾の枠の数と同じにする）。");
            Tag = c.Bind(Section, "Tag", true, "アクセサリーの説明に、入る枠の名前を1行出す。");
        }

        internal static bool On() => Enabled != null && Enabled.Value;
    }

    [HarmonyPatch(typeof(FejdStartup), "Awake")]
    internal static class ModSlots
    {
        internal const string Tag = "[Everheim/枠]";
        private const string ExtraSlotsGuid = "shudnal.ExtraSlots";
        private const string AzuEpiGuid = "Azumatt.AzuExtendedPlayerInventory";
        private static readonly string[] PoolIds = { "Utility", "ExtraUtility1", "ExtraUtility2", "ExtraUtility3", "ExtraUtility4" };

        private static bool _magicPatched;
        private static bool _rewired;
        internal static bool Active;   // 枠を差し替えた（以下の処理はこれが true のときだけ）

        private static readonly List<Func<ItemDrop.ItemData, bool>> _special = new List<Func<ItemDrop.ItemData, bool>>();
        private static readonly List<object> _poolSlots = new List<object>();
        private static FieldInfo _fSlots, _fId, _fValid, _fActive;
        private static PropertyInfo _pItem;

        private static bool Usable()
        {
            var infos = BepInEx.Bootstrap.Chainloader.PluginInfos;
            return ModSlotsConfig.On() && infos.ContainsKey(ExtraSlotsGuid) && !infos.ContainsKey(AzuEpiGuid);
        }

        // メニューの見本のキャラが装備する前に、MagicPlugin の IsLoaded() を true にしておく。
        [HarmonyPriority(Priority.First)]
        private static void Prefix()
        {
            try { if (Usable() && ModSlotsConfig.MagicPlugin.Value) PatchMagicPluginIsLoaded(); }
            catch (Exception e) { FirstN.Log("modslots_mp", 3, Tag + " MagicPlugin の差し込みで落ちた: " + e.Message); }
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try { if (Usable() && !_rewired) Rewire(); }
            catch (Exception e) { FirstN.Log("modslots", 3, Tag + " 落ちた: " + e.Message); }
        }

        private static void Rewire()
        {
            Type slotsT = AccessTools.TypeByName("ExtraSlots.Slots");
            Type slotT = AccessTools.TypeByName("ExtraSlots.Slots+Slot");
            _fSlots = AccessTools.Field(slotsT, "slots");
            _fId = AccessTools.Field(slotT, "_id");
            _fValid = AccessTools.Field(slotT, "_itemIsValid");
            _fActive = AccessTools.Field(slotT, "_isActive");
            _pItem = AccessTools.Property(slotT, "Item");
            if (_fSlots == null || _fId == null || _fValid == null || _fActive == null || _pItem == null)
            { FirstN.Log("modslots_es", 2, Tag + " ExtraSlots の作りが変わった（Slots.slots / Slot._id / _itemIsValid / _isActive / Item）。何もしない"); return; }
            if (!(_fSlots.GetValue(null) is Array arr) || arr.Length == 0 || arr.GetValue(0) == null)
            { FirstN.Log("modslots_es2", 2, Tag + " ExtraSlots の枠がまだ無い。何もしない"); return; }

            _special.Clear();
            AddPred("Backpacks.Backpacks", "validateBackpack");          // 背負い袋・MagicRevamp の呪文の書
            AddPred("Vikings_Magic.CodexSlot", "IsCodexItem");          // 魔典
            if (_magicPatched)
            {
                AddPred("MagicPlugin.Functions.MagicSlot", "IsTomeItem");    // 魔導書
                AddPred("MagicPlugin.Functions.MagicSlot", "IsEarringItem"); // イヤリング
            }

            var valid = new Func<ItemDrop.ItemData, bool>(IsAccessory);
            var off = new Func<bool>(() => false);
            var log = new List<string>();
            _poolSlots.Clear();
            foreach (object s in arr)
            {
                if (s == null) continue;
                string id = _fId.GetValue(s) as string;
                if (Array.IndexOf(PoolIds, id) >= 0) { _fValid.SetValue(s, valid); _poolSlots.Add(s); log.Add(id); }
                else if (id == "Trinket") { _fActive.SetValue(s, off); log.Add("Trinket=off"); }
            }
            if (_poolSlots.Count == 0) { FirstN.Log("modslots_none", 2, Tag + " 装飾の枠が見つからない。何もしない"); return; }

            PatchExtraSlotsEquipRouting();
            _rewired = true;
            Active = true;
            Plugin.Log.LogInfo(Tag + " 装飾の枠を何でも入る枠にした: " + string.Join(", ", log.ToArray()) + "・特別な品の判定 " + _special.Count + " 個・上限 " + ModSlotsConfig.MaxAccessories.Value);
        }

        private static void AddPred(string type, string method)
        {
            Type t = AccessTools.TypeByName(type);
            MethodInfo m = t == null ? null : AccessTools.Method(t, method, new[] { typeof(ItemDrop.ItemData) });
            if (m == null || m.ReturnType != typeof(bool)) return;
            var inner = (Func<ItemDrop.ItemData, bool>)Delegate.CreateDelegate(typeof(Func<ItemDrop.ItemData, bool>), m);
            _special.Add(item =>
            {
                if (item?.m_shared == null) return false;
                try { return inner(item); } catch { return false; }
            });
        }

        /// <summary>背負い袋・魔典・魔導書・イヤリング（各 mod が自分で装備を覚える品）。</summary>
        internal static bool IsSpecial(ItemDrop.ItemData item)
        {
            if (item?.m_shared == null) return false;
            for (int i = 0; i < _special.Count; i++) if (_special[i](item)) return true;
            return false;
        }

        /// <summary>装飾の枠に入る品＝アクセサリー。</summary>
        internal static bool IsAccessory(ItemDrop.ItemData item)
        {
            if (item?.m_shared == null) return false;
            var t = item.m_shared.m_itemType;
            return t == ItemDrop.ItemData.ItemType.Utility || t == ItemDrop.ItemData.ItemType.Trinket || IsSpecial(item);
        }

        private static bool InPool(ItemDrop.ItemData item)
        {
            for (int i = 0; i < _poolSlots.Count; i++)
                if (ReferenceEquals(_pItem.GetValue(_poolSlots[i], null), item)) return true;
            return false;
        }

        // ---- ③ 5つまで ----

        /// <summary>着けているアクセサリーが上限を超えていたら、装飾の枠に入っていない物から外す。外した数を返す。</summary>
        internal static int Enforce(Player p, ItemDrop.ItemData prefer)
        {
            if (!Active || p == null || p != Player.m_localPlayer || p.IsDead()) return 0;
            Inventory inv = p.GetInventory();
            if (inv == null) return 0;
            int max = Mathf.Max(1, ModSlotsConfig.MaxAccessories.Value);
            var on = new List<ItemDrop.ItemData>();
            foreach (ItemDrop.ItemData it in inv.GetAllItems())
                if (IsAccessory(it) && (it.m_equipped || p.IsItemEquiped(it))) on.Add(it);
            if (on.Count <= max) return 0;
            // 外す順: 今着けようとした品 → 枠に入っていない品
            var drop = new List<ItemDrop.ItemData>();
            if (prefer != null && on.Contains(prefer) && !InPool(prefer)) drop.Add(prefer);
            foreach (ItemDrop.ItemData it in on) if (!drop.Contains(it) && !InPool(it)) drop.Add(it);
            int removed = 0;
            foreach (ItemDrop.ItemData it in drop)
            {
                if (on.Count - removed <= max) break;
                p.UnequipItem(it, true);
                removed++;
            }
            if (removed > 0)
            {
                Plugin.Log.LogInfo($"{Tag} アクセサリーが {on.Count} 個で上限 {max} を超えたので {removed} 個外した");
                MessageHud.instance?.ShowMessage(MessageHud.MessageType.Center, Ja() ? "装飾の枠がいっぱい" : "Utility slots are full");
            }
            return removed;
        }

        internal static bool Ja()
        {
            try { return Localization.instance != null && Localization.instance.GetSelectedLanguage() == "Japanese"; } catch { return false; }
        }

        // ---- ExtraSlots の「装飾品を追加の装飾の変数へ振り分ける」処理に、特別な品を今までどおり乗せない ----
        [ThreadStatic] private static bool _inEsEquip;

        private static void PatchExtraSlotsEquipRouting()
        {
            Type t = AccessTools.TypeByName("ExtraSlots.ExtraUtilitySlots+ExtraUtilityPatches+Humanoid_EquipItem_ExtraUtility");
            MethodInfo pre = t == null ? null : AccessTools.Method(t, "Prefix");
            MethodInfo isCustom = AccessTools.Method(AccessTools.TypeByName("ExtraSlots.Slots"), "IsCustomSlotItem");
            if (pre == null || isCustom == null) { FirstN.Log("modslots_route", 1, Tag + " ExtraSlots の装飾の振り分けが見つからない（特別な品の扱いは ExtraSlots のまま）"); return; }
            Plugin.HarmonyInstance.Patch(pre,
                prefix: new HarmonyMethod(AccessTools.Method(typeof(ModSlots), nameof(RoutePre))),
                finalizer: new HarmonyMethod(AccessTools.Method(typeof(ModSlots), nameof(RouteFin))));
            Plugin.HarmonyInstance.Patch(isCustom, postfix: new HarmonyMethod(AccessTools.Method(typeof(ModSlots), nameof(IsCustomPost))));
        }

        private static void RoutePre() => _inEsEquip = true;
        private static Exception RouteFin(Exception __exception) { _inEsEquip = false; return __exception; }
        private static void IsCustomPost(ItemDrop.ItemData item, ref bool __result)
        {
            if (!__result && _inEsEquip && IsSpecial(item)) __result = true;
        }

        /// <summary>MagicPlugin の中に埋め込まれた AzuExtendedPlayerInventory.API.IsLoaded() を true にする（MagicPlugin の dll の型だけ）。</summary>
        private static void PatchMagicPluginIsLoaded()
        {
            if (_magicPatched) return;
            Type slot = AccessTools.TypeByName("MagicPlugin.Functions.MagicSlot");
            if (slot == null) return;
            Type stub = slot.Assembly.GetType("AzuExtendedPlayerInventory.API");
            MethodInfo isLoaded = stub == null ? null : AccessTools.Method(stub, "IsLoaded", Type.EmptyTypes);
            if (isLoaded == null) { FirstN.Log("modslots_mp_none", 1, Tag + " MagicPlugin の AzuEPI の API が見つからない"); return; }
            Plugin.HarmonyInstance.Patch(isLoaded, prefix: new HarmonyMethod(AccessTools.Method(typeof(ModSlots), nameof(IsLoadedTrue))));
            _magicPatched = true;
            Plugin.Log.LogInfo(Tag + " MagicPlugin の装備の処理（魔導書・イヤリング）を有効にした");
        }

        private static bool IsLoadedTrue(ref bool __result)
        {
            __result = true;
            return false;
        }
    }

    /// <summary>着けたら上限を見る（ほかの mod の後置きが装備を覚えた後）。</summary>
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.EquipItem))]
    internal static class ModSlots_EquipCap
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Humanoid __instance, ItemDrop.ItemData item, bool __result)
        {
            try { if (__result && ModSlots.Active && ModSlots.IsAccessory(item)) ModSlots.Enforce(__instance as Player, item); }
            catch (Exception e) { FirstN.Log("modslots_cap", 3, ModSlots.Tag + " 上限の確かめで落ちた: " + e.Message); }
        }
    }

    /// <summary>入り直した後など、装備の処理を通らずに上限を超えたときのため、1秒おきに見る。</summary>
    [HarmonyPatch(typeof(Player), "Update")]
    internal static class ModSlots_CapTick
    {
        private static float _next;

        private static void Postfix(Player __instance)
        {
            if (!ModSlots.Active || __instance != Player.m_localPlayer || Time.time < _next) return;
            _next = Time.time + 1f;
            try { if (!__instance.IsTeleporting()) ModSlots.Enforce(__instance, null); }
            catch (Exception e) { FirstN.Log("modslots_tick", 3, ModSlots.Tag + " 上限の見回りで落ちた: " + e.Message); }
        }
    }

    /// <summary>④ アクセサリーの説明に、入る枠の名前を1行出す。</summary>
    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetTooltip),
        new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool) })]
    internal static class ModSlots_Tooltip
    {
        [HarmonyPriority(-1000)]   // 同じ Priority.Last で説明を作り直す mod より後に足す（2026-11-24 の E2E で札が消えていた）
        private static void Postfix(ItemDrop.ItemData item, ref string __result)
        {
            try
            {
                if (!ModSlots.Active || ModSlotsConfig.Tag == null || !ModSlotsConfig.Tag.Value || __result == null || !ModSlots.IsAccessory(item)) return;
                string slot = Localization.instance.Localize("$exsl_slot_equipment_utility_label");
                if (string.IsNullOrEmpty(slot) || slot.StartsWith("[")) slot = ModSlots.Ja() ? "装飾" : "Utility";
                __result += "\n" + (ModSlots.Ja() ? "装着" : "Slot") + ": <color=orange>" + slot + "</color>";
            }
            catch (Exception e) { FirstN.Log("modslots_tip", 3, ModSlots.Tag + " 説明の札で落ちた: " + e.Message); }
        }
    }
}
