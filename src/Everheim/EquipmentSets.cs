using System;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 装備セットの保存・呼び出し（Terraria / Core Keeper 風）。
    ///
    /// 狙い（作者の要望 2026-09-09）:
    ///   「terraria や corekeeper みたいな装備セットが3つぐらいあるあの機能を実装したい。まずは MVP から」
    ///
    /// できること:
    ///   ・今の装備一式を「セット」として記録する（既定3枠）
    ///   ・キー1つでその装備一式に切り替える
    ///   ・セットはプレイヤーごとに保存され、ログアウトしても残る
    ///
    /// 保存先は Player.m_customData（Dictionary&lt;string,string&gt;）。
    /// AsmDump で確認したところ Player の m_customData には NotSerialized が付いておらず、
    /// ItemData 側の m_customData には付いている。つまり **Player 側はセーブに乗る**。
    /// 🔴 ただし実機での永続化は未検証。効いていなければログに残るようにしてある。
    ///
    /// 参照した API はすべて assembly_valheim.dll を AsmDump で読んで実在を確認済み:
    ///   Humanoid::EquipItem Boolean (ItemData, Boolean)         ← Public
    ///   Humanoid::UnequipItem Void (ItemData, Boolean)          ← Public
    ///   Humanoid::IsItemEquiped Boolean (ItemData)              ← Public
    ///   Inventory::GetEquippedItems List&lt;ItemData&gt;        ← Public
    ///   Inventory::GetAllItems List&lt;ItemData&gt;             ← Public
    ///   ItemData::m_shared.m_name / m_quality / m_variant / m_gridPos / m_equipped
    ///   Player::m_customData Dictionary&lt;String,String&gt;    ← Public（NotSerialized 無し）
    ///
    /// 外部ライブラリを使わない（[V-016] dll 1枚方針）。保存形式は自前の軽量テキスト。
    /// </summary>
    internal static class EquipmentSetsConfig
    {
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<int> SetCount;
        public static ConfigEntry<string> SaveModifierKey;
        public static ConfigEntry<string>[] SetKeys;

        public const int MaxSets = 9;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                "EquipmentSets", "Enabled", true,
                "装備セットの保存・呼び出し機能のON/OFF。");

            SetCount = config.Bind(
                "EquipmentSets", "SetCount", 3,
                new ConfigDescription(
                    "装備セットをいくつ持てるか。既定3。",
                    new AcceptableValueRange<int>(1, MaxSets)));

            SaveModifierKey = config.Bind(
                "EquipmentSets", "SaveModifierKey", "LeftShift",
                "セットを『保存』するときに一緒に押すキー。" +
                "このキーを押しながらセットキーを押すと、今の装備がそのセットに記録される。" +
                "押さずにセットキーだけなら、記録済みの装備に切り替える。" +
                "UnityEngine.KeyCode の名前で指定する（例: LeftShift, LeftControl, LeftAlt）。");

            SetKeys = new ConfigEntry<string>[MaxSets];
            // 2026-11-18: F1 は ConfigurationManager の「設定画面を開く」と重なっていた（[V-169] ⑮ で F2〜F4 に決めたまま入っていなかった）。
            // バニラは Ctrl+F1・Ctrl+F3 と F5（コンソール）、Everheim は F10（ゲームモード）を使うので避ける。
            // 2026-11-19 作者「ショートカットキーは設定できるようにはして、初期はなしでいいよ。」→ 既定は全部なし（キー設定の画面の「装備セット N」で決める）。
            //   F2 は別の mod（Rebind Connect Panel）とも重なっていた。
            string[] defaults = { "None", "None", "None", "None", "None", "None", "None", "None", "None" };
            string[] old = { "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9" };
            string[] old2 = { "F2", "F3", "F4", "F6", "F7", "F8", "F9", "F11", "F12" };
            for (int i = 0; i < MaxSets; i++)
            {
                SetKeys[i] = config.Bind(
                    "EquipmentSets", $"SetKey{i + 1}", defaults[i],
                    $"装備セット {i + 1} を呼び出すキー。UnityEngine.KeyCode の名前で指定する。");
            }
            // 前の既定のまま（F1〜F9 が1つも変えられていない）なら、一度だけ新しい既定へ移す。自分で変えた人の値は触らない。
            foreach (string[] prev in new[] { old, old2 })
            {
                bool untouched = true;
                for (int i = 0; i < MaxSets; i++) if (!string.Equals(SetKeys[i].Value, prev[i], System.StringComparison.OrdinalIgnoreCase)) untouched = false;
                if (!untouched) continue;
                for (int i = 0; i < MaxSets; i++) SetKeys[i].Value = defaults[i];
                Plugin.Log.LogInfo($"[EquipmentSets] キーを前の既定 {prev[0]}〜 から なし へ移した（キー設定の画面で決める）");
                break;
            }
        }
    }

    /// <summary>装備1点の記録。名前と品質で照合し、グリッド位置は当てが外れたときの手掛かりに使う。</summary>
    internal sealed class EquipmentSetEntry
    {
        public string Name;      // ItemData.m_shared.m_name（$item_... のトークン）
        public int Quality;
        public int Variant;
        public int GridX;
        public int GridY;

        public string Serialize()
        {
            // 区切り文字はアイテム名に出てこないものを選ぶ。外部 JSON ライブラリを足さないため。
            return string.Join("", new[]
            {
                Name ?? string.Empty,
                Quality.ToString(),
                Variant.ToString(),
                GridX.ToString(),
                GridY.ToString(),
            });
        }

        public static EquipmentSetEntry Deserialize(string text)
        {
            string[] parts = text.Split('');
            if (parts.Length < 5)
            {
                return null;
            }

            var entry = new EquipmentSetEntry { Name = parts[0] };
            int.TryParse(parts[1], out entry.Quality);
            int.TryParse(parts[2], out entry.Variant);
            int.TryParse(parts[3], out entry.GridX);
            int.TryParse(parts[4], out entry.GridY);
            return entry;
        }
    }

    /// <summary>
    /// 装備セット＝セットごとに防具そのものを持つ（2026-11-19 作り直し）。
    ///
    /// 作者の言葉:「装備セットが思っている奴じゃない。セットの保存じゃなくて、1→2に変えたら中身が変わるし、戻したらインベントリに物がなくても付けられる。
    ///   terrariaとcorekeeperの構造を参考にして。」
    ///
    /// ・セットの中身は防具（兜・胴・脚・肩掛け・装身具・指輪など＝ArmorTypes）。武器・盾・道具・矢は入れない（Terraria の装備の組・Core Keeper の装備欄と同じく、手に持つ物は別）。
    /// ・1→2 に変えると、今着ている防具を持ち物から抜いてセット1へしまい、セット2にしまってある防具を出して着る。
    ///   しまってある防具は持ち物に無い（重さにも数えない）ので、戻せば持ち物に何も無くても着られる。
    /// ・しまう形はバニラの持ち物の保存（Inventory.Save）をそのまま使い、Player.m_customData に Base64 で置く（品質・耐久・作った人・EpicLoot の魔法の中身も残る）。
    /// ・出す先の持ち物に空きが足りなければ、何も変えずに戻す。
    /// ・前の形（名前だけ覚えて持ち物から探す・Shift で保存）は取りやめた。前の記録（everheim.equipset.N）は読まない。
    /// 推奨で決めた（作者未決裁）: 武器はセットに入れない。しまってある防具は死んでも墓に落ちない（持ち物に無いため）。
    /// </summary>
    internal static class EquipmentSets
    {
        private const string StoreKeyPrefix = "everheim.eqset.items.";
        internal const string CurrentKey = "everheim.equipset.cur";   // 今のセット（画面のボタンを光らせる）
        private const string Tag = "[Everheim/装備セット]";

        internal static readonly HashSet<ItemDrop.ItemData.ItemType> ArmorTypes = new HashSet<ItemDrop.ItemData.ItemType>
        {
            ItemDrop.ItemData.ItemType.Helmet, ItemDrop.ItemData.ItemType.Chest, ItemDrop.ItemData.ItemType.Legs,
            ItemDrop.ItemData.ItemType.Customization, ItemDrop.ItemData.ItemType.Hands, ItemDrop.ItemData.ItemType.Shoulder,
            ItemDrop.ItemData.ItemType.Utility, ItemDrop.ItemData.ItemType.Trinket,
        };

        internal static bool IsArmor(ItemDrop.ItemData it) => it?.m_shared != null && ArmorTypes.Contains(it.m_shared.m_itemType);

        /// <summary>そのセットに防具がしまってあるか（今のセットは、今着ている防具があるか）。</summary>
        internal static bool Has(Player player, int slot)
        {
            if (player == null) return false;
            if (slot == Current(player)) return player.GetInventory().GetEquippedItems().Exists(IsArmor);
            return player.m_customData.TryGetValue(StoreKeyPrefix + slot, out string raw) && !string.IsNullOrEmpty(raw);
        }

        internal static int Current(Player player) =>
            player != null && player.m_customData.TryGetValue(CurrentKey, out string s) && int.TryParse(s, out int n) ? n : 0;

        private static Inventory Box() => new Inventory("everheim_eqset", null, 8, 4);

        private static string Pack(List<ItemDrop.ItemData> items)
        {
            if (items.Count == 0) return "";
            Inventory box = Box();
            foreach (ItemDrop.ItemData it in items) box.AddItem(it);
            var pkg = new ZPackage();
            box.Save(pkg);
            return Convert.ToBase64String(pkg.GetArray());
        }

        private static List<ItemDrop.ItemData> Unpack(string raw)
        {
            var list = new List<ItemDrop.ItemData>();
            if (string.IsNullOrEmpty(raw)) return list;
            Inventory box = Box();
            box.Load(new ZPackage(Convert.FromBase64String(raw)));
            list.AddRange(box.GetAllItems());
            return list;
        }

        /// <summary>セットを slot に切り替える。今の防具をしまい、slot の防具を出して着る。</summary>
        public static void Switch(Player player, int slot, bool confirmed = false)
        {
            if (player == null) return;
            int cur = Current(player);
            if (slot == cur) { EquipmentSetButtons.Refresh(); return; }
            // 2026-11-26 作者「task4.友人Aというプレイヤーが装備がリセットされているらしいので調査と改善して。」
            //   空のセットへ切り替えると、着ている防具が全部しまわれて裸になり「装備が消えた」に見える（防具は元のセットに残っている）。
            //   空のセットへは、確かめてから切り替える。
            if (!confirmed && !Has(player, slot) && Has(player, cur))
            {
                int s = slot;
                UnifiedPopup.Push(new YesNoPopup($"装備セット {slot + 1}", SkillSystemUi.Ja() ? "防具をしまう" : "Store armor",
                    () => { UnifiedPopup.Pop(); Switch(Player.m_localPlayer, s, true); },
                    () => UnifiedPopup.Pop(), false, false));
                return;
            }
            Inventory inv = player.GetInventory();

            List<ItemDrop.ItemData> wear;
            try { wear = Unpack(player.m_customData.TryGetValue(StoreKeyPrefix + slot, out string raw) ? raw : null); }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{Tag} セット {slot + 1} の中身を読めなかった: {e.Message}");
                ShowMessage($"装備セット {slot + 1} ×");
                return;
            }

            // 今着ている防具を外して抜く
            var off = inv.GetEquippedItems().FindAll(IsArmor);
            foreach (ItemDrop.ItemData it in off) player.UnequipItem(it, false);
            foreach (ItemDrop.ItemData it in off) inv.RemoveItem(it);

            // 行き先の防具を入れる。入らなければ全部戻す
            var added = new List<ItemDrop.ItemData>();
            foreach (ItemDrop.ItemData it in wear)
            {
                it.m_equipped = false;
                if (inv.AddItem(it)) { added.Add(it); continue; }
                foreach (ItemDrop.ItemData a in added) inv.RemoveItem(a);
                foreach (ItemDrop.ItemData o in off) { inv.AddItem(o); player.EquipItem(o, false); }
                Plugin.Log.LogInfo($"{Tag} セット {slot + 1} の防具が持ち物に入らない（空き {inv.GetEmptySlots()}）。戻した");
                ShowMessage(SkillSystemUi.Ja() ? "持ち物がいっぱい" : "Inventory full");
                return;
            }
            foreach (ItemDrop.ItemData it in added) player.EquipItem(it, false);

            player.m_customData[StoreKeyPrefix + cur] = Pack(off);
            player.m_customData.Remove(StoreKeyPrefix + slot);
            player.m_customData[CurrentKey] = slot.ToString();
            EquipmentSetButtons.Refresh();
            Plugin.Log.LogInfo($"{Tag} セット {cur + 1} → {slot + 1}: しまった {off.Count} 点・着た {added.Count} 点");
            // 友人の端末で起きたことをサーバーのログにも残す（「装備が消えた」と言われたときに辿れるように）
            try { if (ZNet.instance != null && !ZNet.instance.IsServer()) ClientErrors.Note($"{Tag} セット {cur + 1} → {slot + 1}: しまった {off.Count} 点・着た {added.Count} 点"); } catch { }
            ShowMessage($"装備セット {slot + 1}");
        }

        private static void ShowMessage(string text)
        {
            if (MessageHud.instance != null)
            {
                MessageHud.instance.ShowMessage(MessageHud.MessageType.Center, text);
            }
        }
    }

    /// <summary>キー入力を拾う。Player.Update に相乗りする（自前の MonoBehaviour を足さない）。</summary>
    [HarmonyPatch(typeof(Player), "Update")]
    public static class Player_Update_EquipmentSets
    {
        private static void Postfix(Player __instance)
        {
            if (!EquipmentSetsConfig.Enabled.Value || __instance == null)
            {
                return;
            }

            // 自分が操作しているプレイヤーだけ。他人のキャラで走らせない。
            if (Player.m_localPlayer != __instance)
            {
                return;
            }

            // テキスト入力中は反応しない（チャットに F1 と打ちたいだけかもしれない）。
            if (Chat.instance != null && Chat.instance.HasFocus())
            {
                return;
            }
            if (Console.IsVisible() || TextInput.IsVisible())
            {
                return;
            }
            if (StoreGui.IsVisible() || Menu.IsVisible())
            {
                return;
            }

            int count = Mathf.Min(EquipmentSetsConfig.SetCount.Value, EquipmentSetsConfig.MaxSets);

            for (int i = 0; i < count; i++)
            {
                if (!IsKeyDown(EquipmentSetsConfig.SetKeys[i].Value))
                {
                    continue;
                }

                EquipmentSets.Switch(__instance, i);
                break;      // 同じフレームで複数のセットを処理しない
            }
        }

        private static bool IsKeyDown(string keyName)
        {
            return TryParse(keyName, out KeyCode code) && Input.GetKeyDown(code);
        }

        private static bool IsKeyHeld(string keyName)
        {
            return TryParse(keyName, out KeyCode code) && Input.GetKey(code);
        }

        private static bool TryParse(string keyName, out KeyCode code)
        {
            code = KeyCode.None;
            if (string.IsNullOrEmpty(keyName))
            {
                return false;
            }

            try
            {
                code = (KeyCode)Enum.Parse(typeof(KeyCode), keyName, true);
                return true;
            }
            catch (Exception)
            {
                // 綴り間違いで例外を投げ続けないよう、静かに無効扱いにする。
                return false;
            }
        }
    }
}
