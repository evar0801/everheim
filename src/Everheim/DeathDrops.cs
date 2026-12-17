using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **死んだとき、装備中の物とホットバーの物は手元に残し、それ以外だけ墓標へ落とす**（[V-158]）。
    ///
    /// 作者の狙い: 「戻るときに丸腰で行かずに済む。探索で得た物は基本インベントリに入るので、
    /// 死んで拠点に戻る（死に戻り）も防げる。」
    ///
    /// 仕組み（assembly_valheim の Player.CreateTombStone / Inventory.MoveInventoryToGrave を逆コンパイルして確認）:
    ///   ・バニラが墓標へ移すのは「クエストアイテムでなく、装備中でない」物。装備は、その前に
    ///     `UnequipAllItems()` で外されるので結局全部落ちる。公式キー `DeathKeepEquip` が立っていると
    ///     外す処理を飛ばす＝装備が残る。🔴 **ホットバーを残す公式の手段は無い。**
    ///   ・`UnequipAllItems` を「止める」方式（Prefix で return false）は、他 mod の後処理が走り続けるので採らない。
    ///     ⇒ **CreateTombStone をバニラと同じ手順で書き直し、残すときは UnequipAllItems をそもそも呼ばない**
    ///     （`DeathKeepEquip` が立っているときと同じ振る舞い）。CreateTombStone に手を入れている mod は他に無い。
    ///   ・🔴 泳ぐ・寝る・作業台・R キーで「しまった」武器は `m_equipped == false` になり、
    ///     `Humanoid.m_hiddenRightItem` / `m_hiddenLeftItem` に控えられる（`HideHandItems`）。
    ///     これも装備中として残す（水死のたびに武器を失わないように。敵対レビュー A 指摘1）。
    ///
    /// 🔴 **ポータルを通れない物（鉱石・金属など）は、ホットバーでも装備中でも落とす**（既定）。
    ///    残すと「鉄をホットバーに入れて死ねば、ポータル無しで拠点へ持ち帰れる」抜け道になるため。
    ///    判定はバニラの `Inventory.IsTeleportable` と同じ（道具ランク1000以上は常に不可・`TeleportAll` なら他は可）。
    ///
    /// 🔴 ワールド修飾子 `NoPortals` の世界では、ポータルが無い＝全部がポータル不可と同じなので、
    ///    ホットバーを残すと死に戻りがそのまま無料の輸送手段になる。**その世界ではホットバーを残さない**。
    ///
    /// 設定は ServerConfig で配る。死亡処理は各プレイヤーの手元で走るので、サーバーの値が全員に効く
    /// （2026-09-18 に ServerConfig の配布の故障を直した・[V-158]）。
    /// </summary>
    internal static class DeathDropsConfig
    {
        private const string Section = "65_DeathDrops";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> KeepEquipped;
        public static ConfigEntry<bool> KeepHotbar;
        public static ConfigEntry<bool> DropNonTeleportable;
        public static ConfigEntry<bool> KeepExtraFoodAmmo;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "死亡時に落とす物を選ぶ。false ならバニラどおり（装備も含めて全部落とす）。");
            KeepEquipped = config.Bind(Section, "KeepEquipped", true,
                "装備中の物（防具・手に持った武器・装備した矢など。泳ぎ等でしまった武器も含む）を手元に残す。");
            KeepHotbar = config.Bind(Section, "KeepHotbar", true,
                "ホットバー（インベントリの一番上の段・1〜8）の物を手元に残す。");
            DropNonTeleportable = config.Bind(Section, "DropNonTeleportable", true,
                "ポータルを通れない物（鉱石・金属など）は、ホットバーでも装備中でも落とす。" +
                "false にすると『ホットバーに鉄を入れて死ねば拠点へ持ち帰れる』抜け道ができる。");

            KeepExtraFoodAmmo = config.Bind(Section, "KeepExtraFoodAmmo", true,
                "ExtraSlots の食べ物の枠と弾の枠の物を、死んでも手元に残す（起動時に ExtraSlots の設定を true にする）。" +
                "2026-11-18 作者「task6はEverheim環境では既定にしておいて」。");

            ServerConfig.Register("ddOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("ddEq", () => KeepEquipped.Value ? "1" : "0");
            ServerConfig.Register("ddHb", () => KeepHotbar.Value ? "1" : "0");
            ServerConfig.Register("ddNt", () => DropNonTeleportable.Value ? "1" : "0");
        }

        public static bool On() => ServerConfig.GetInt("ddOn", Enabled.Value ? 1 : 0) == 1;
        public static bool Equipped() => ServerConfig.GetInt("ddEq", KeepEquipped.Value ? 1 : 0) == 1;
        public static bool Hotbar() => ServerConfig.GetInt("ddHb", KeepHotbar.Value ? 1 : 0) == 1;
        public static bool NonTeleportableDrops() => ServerConfig.GetInt("ddNt", DropNonTeleportable.Value ? 1 : 0) == 1;
    }

    internal static class DeathDrops
    {
        private static readonly FieldInfo ItemsField = AccessTools.Field(typeof(Inventory), "m_inventory");
        private static readonly FieldInfo WidthField = AccessTools.Field(typeof(Inventory), "m_width");
        private static readonly FieldInfo HeightField = AccessTools.Field(typeof(Inventory), "m_height");
        private static readonly MethodInfo ChangedMethod =
            AccessTools.Method(typeof(Inventory), "Changed", new[] { typeof(bool), typeof(bool) });
        private static readonly FieldInfo HiddenRightField = AccessTools.Field(typeof(Humanoid), "m_hiddenRightItem");
        private static readonly FieldInfo HiddenLeftField = AccessTools.Field(typeof(Humanoid), "m_hiddenLeftItem");

        public static bool Ready =>
            ItemsField != null && WidthField != null && HeightField != null && ChangedMethod != null;

        public enum Fate { Drop, KeepQuest, KeepEquipped, KeepHotbar, DropNonTeleportable }

        public static bool IsDropped(Fate f) => f == Fate.Drop || f == Fate.DropNonTeleportable;

        /// <summary>バニラの Inventory.IsTeleportable と同じ判定。</summary>
        public static bool IsNonTeleportable(ItemDrop.ItemData item, bool teleportAll)
        {
            if (item.m_shared.m_toolTier >= 1000) return true;
            if (teleportAll) return false;
            return !item.m_shared.m_teleportable;
        }

        public static Fate Decide(ItemDrop.ItemData item, bool equippedOrHidden, bool keepEquipped, bool keepHotbar,
                                  bool dropNonTeleportable, bool teleportAll)
        {
            if (item.m_shared.m_questItem) return Fate.KeepQuest;   // バニラと同じ
            // 🔴 ポータル不可の判定を装備より先に置く。装備できるポータル不可の物で抜け道を作らせない。
            if (dropNonTeleportable && IsNonTeleportable(item, teleportAll)) return Fate.DropNonTeleportable;
            if (keepEquipped && equippedOrHidden) return Fate.KeepEquipped;
            if (keepHotbar && item.m_gridPos.y == 0) return Fate.KeepHotbar;
            return Fate.Drop;
        }

        public static HashSet<ItemDrop.ItemData> Hidden(Humanoid h)
        {
            var set = new HashSet<ItemDrop.ItemData>();
            if (HiddenRightField?.GetValue(h) is ItemDrop.ItemData r) set.Add(r);
            if (HiddenLeftField?.GetValue(h) is ItemDrop.ItemData l) set.Add(l);
            return set;
        }

        /// <summary>
        /// Inventory.MoveInventoryToGrave と同じ手順で、落とす物だけを墓標へ移す。
        /// 位置（m_gridPos）はそのまま＝墓標を開くと、落とした物が元の場所に並ぶ（バニラと同じ）。
        /// 🔴 墓標側の Changed（＝Container.Save で ZDO へ保存）を先に呼ぶ。プレイヤー側の購読者が例外を出しても、
        ///    墓標の中身は保存済みになる（逆順だと中身がメモリ上にしか無いまま消える恐れがある・敵対レビュー A 指摘3）。
        /// </summary>
        /// <summary>
        /// 墓標の中の同じ品の山を、山の上限までまとめる（2026-11-19 作者「死んだとき、墓の中がスタックしていないので木などがあふれて困ります。」）。
        /// 前は持ち物の並びのまま移していたので、木が何山にも分かれたまま墓に入り、拾い直すときに枠が足りずあふれた。
        /// まとめる決まりはバニラの Inventory.AddItem（FindFreeStackItem）と同じ＝名前・品質・世界の段が同じ物。残った山は元の位置のまま。
        /// 返り値はまとめて消えた山の数。
        /// </summary>
        public static int MergeStacks(List<ItemDrop.ItemData> items)
        {
            int merged = 0;
            for (int i = 0; i < items.Count; i++)
            {
                ItemDrop.ItemData a = items[i];
                if (a == null || a.m_shared == null || a.m_shared.m_maxStackSize <= 1) continue;
                for (int j = i + 1; j < items.Count && a.m_stack < a.m_shared.m_maxStackSize; j++)
                {
                    ItemDrop.ItemData b = items[j];
                    if (b == null || b.m_shared == null || b.m_shared.m_name != a.m_shared.m_name
                        || b.m_quality != a.m_quality || b.m_worldLevel != a.m_worldLevel) continue;
                    int move = Math.Min(b.m_stack, a.m_shared.m_maxStackSize - a.m_stack);
                    if (move <= 0) continue;
                    a.m_stack += move;
                    b.m_stack -= move;
                    if (b.m_stack <= 0)
                    {
                        items.RemoveAt(j);
                        j--;
                        merged++;
                    }
                }
            }
            return merged;
        }

        public static void MoveToGrave(Inventory grave, Inventory original, Dictionary<ItemDrop.ItemData, Fate> fates)
        {
            var graveItems = (List<ItemDrop.ItemData>)ItemsField.GetValue(grave);
            var originalItems = (List<ItemDrop.ItemData>)ItemsField.GetValue(original);

            graveItems.Clear();
            WidthField.SetValue(grave, WidthField.GetValue(original));
            HeightField.SetValue(grave, HeightField.GetValue(original));

            foreach (ItemDrop.ItemData item in originalItems)
            {
                if (IsDropped(fates[item])) graveItems.Add(item);
            }
            originalItems.RemoveAll(x => IsDropped(fates[x]));
            int merged = MergeStacks(graveItems);
            if (merged > 0) Plugin.Log.LogInfo($"[Everheim] 65_DeathDrops: 墓標の中の同じ品の山を {merged} 個まとめた");

            ChangedMethod.Invoke(grave, new object[] { false, false });
            try
            {
                ChangedMethod.Invoke(original, new object[] { false, false });
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Everheim] 65_DeathDrops: プレイヤー側の更新で例外（墓標は保存済み）: {e.InnerException ?? e}");
            }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.CreateTombStone))]
    public static class Player_CreateTombStone_DeathDrops
    {
        private static bool Prefix(Player __instance)
        {
            if (DeathDropsConfig.Enabled == null) return true;

            // 🔴 客として入ったサーバーに Everheim の設定が無い（＝Everheim の無いサーバー）なら、バニラどおり（敵対レビュー B-5）。
            //    手元の既定値（全部 true）でよそのサーバーの死亡ルールを変えない。
            if (ZNet.instance != null && !ZNet.instance.IsServer() && !ServerConfig.HasServerValues) return true;

            if (!DeathDropsConfig.On()) return true;

            // 🔴 死亡処理以外（開発コマンドの ItemSets 等）から呼ばれたときはバニラへ任せる。
            //    Player.IsDead は ZDO の s_dead を見ていて、OnDeath の冒頭（CreateTombStone より前）で true になる。
            if (!__instance.IsDead()) return true;

            ZoneSystem zs = ZoneSystem.instance;
            if (zs == null || !DeathDrops.Ready) return true;

            // 🔴 バニラの「持ち物を全部残す／消す」系のワールド修飾子が立っているなら、そちらの意図を優先する。
            if (zs.GetGlobalKey(GlobalKeys.DeathKeepInventory) ||
                zs.GetGlobalKey(GlobalKeys.DeathDeleteItems) ||
                zs.GetGlobalKey(GlobalKeys.DeathDeleteUnequipped))
            {
                FirstN.Log("65_DeathDrops.vanilla", 3, "[Everheim] 65_DeathDrops: バニラの死亡時の持ち物キーが立っているので触らない");
                return true;
            }

            Inventory inventory = __instance.GetInventory();
            if (inventory.NrOfItems() == 0) return false;   // バニラも何もしない

            bool keepEquipped = DeathDropsConfig.Equipped() || zs.GetGlobalKey(GlobalKeys.DeathKeepEquip);
            bool keepHotbar = DeathDropsConfig.Hotbar() && !zs.GetGlobalKey(GlobalKeys.NoPortals)
                              && !BlackForestScatter.DropHotbarHere(__instance);   // 121: 渡った島の上ではホットバーを残さない（死に戻りを近道にしない）
            bool dropNonTeleportable = DeathDropsConfig.NonTeleportableDrops();
            bool teleportAll = zs.GetGlobalKey(GlobalKeys.TeleportAll);

            // ---- ① 判定だけ（何も変えない）。ここで落ちたらバニラへ任せる ----
            var fates = new Dictionary<ItemDrop.ItemData, DeathDrops.Fate>();
            try
            {
                HashSet<ItemDrop.ItemData> hidden = DeathDrops.Hidden(__instance);
                foreach (ItemDrop.ItemData item in inventory.GetAllItems())
                {
                    fates[item] = DeathDrops.Decide(item, item.m_equipped || hidden.Contains(item),
                        keepEquipped, keepHotbar, dropNonTeleportable, teleportAll);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Everheim] 65_DeathDrops: 判定中に例外。バニラの処理へ任せる: {e}");
                return true;
            }

            int drop = 0, forced = 0, keptEquipped = 0, keptHotbar = 0;
            var dropped = new List<string>();
            foreach (KeyValuePair<ItemDrop.ItemData, DeathDrops.Fate> kv in fates)
            {
                switch (kv.Value)
                {
                    case DeathDrops.Fate.Drop: drop++; dropped.Add(Describe(kv.Key)); break;
                    case DeathDrops.Fate.DropNonTeleportable: drop++; forced++; dropped.Add(Describe(kv.Key) + "（ポータル不可）"); break;
                    case DeathDrops.Fate.KeepEquipped: keptEquipped++; break;
                    case DeathDrops.Fate.KeepHotbar: keptHotbar++; break;
                }
            }

            if (drop == 0)
            {
                // 落とす物が無いなら墓標を作らない（空の墓標は2秒後の UpdateDespawn で自分で消えるだけで、残す意味が無い）。
                Plugin.Log.LogInfo($"[Everheim] 65_DeathDrops: 落とす物が無いので墓標を作らない（装備 {keptEquipped}・ホットバー {keptHotbar} を残した）");
                return false;
            }

            // ---- ② ここから先は変更を伴う。例外が出ても OnDeath の残り（復活の要求）は必ず続けさせる ----
            try
            {
                if (!keepEquipped)
                {
                    __instance.UnequipAllItems();   // バニラと同じ（残さないなら全部外す）
                }
                else
                {
                    // 残す設定でも、落とすと決まった装備中の物（ポータル不可など）は外してから落とす。
                    // 装備枠が墓標の中の物を指したまま残るのを防ぐ。
                    foreach (KeyValuePair<ItemDrop.ItemData, DeathDrops.Fate> kv in fates)
                    {
                        if (DeathDrops.IsDropped(kv.Value) && kv.Key.m_equipped)
                        {
                            __instance.UnequipItem(kv.Key, false);
                        }
                    }
                }

                GameObject obj = UnityEngine.Object.Instantiate(__instance.m_tombstone, __instance.GetCenterPoint(), __instance.transform.rotation);
                TombStone tomb = obj.GetComponent<TombStone>();
                PlayerProfile profile = Game.instance.GetPlayerProfile();
                tomb.Setup(profile.GetName(), profile.GetPlayerID());
                DeathDrops.MoveToGrave(obj.GetComponent<Container>().GetInventory(), inventory, fates);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Everheim] 65_DeathDrops: 墓標を作る途中で例外（復活処理は続ける）: {e}");
                return false;
            }

            // 消えた・落ちたと言われたときに辿れるよう、落とした物は毎回すべて書く（件数の上限なし）。
            Plugin.Log.LogInfo(
                $"[Everheim] 65_DeathDrops: 墓標へ {drop} 個（うちポータル不可 {forced}）／手元に 装備 {keptEquipped}・ホットバー {keptHotbar}" +
                $"｜落とした物: {string.Join("、", dropped.ToArray())}");
            return false;
        }

        private static string Describe(ItemDrop.ItemData item)
        {
            string name = item.m_shared.m_name;
            try { name = Localization.instance.Localize(name); } catch { }
            return item.m_stack > 1 ? $"{name}×{item.m_stack}" : name;
        }
    }

    /// <summary>
    /// ExtraSlots の「死んだら食べ物の枠・弾の枠を残す」を、Everheim の既定にする（2026-11-18）。
    /// 作者の言葉:「task6.死んだときにご飯専用スロットと弾薬専用スロットを落としたらしいから、落とさないように調整しておいて。」
    ///   「task3.task6はEverheim環境では既定にしておいて。」
    /// ExtraSlots の既定は false（落とす）で、サーバーの値が全員に配られる。cfg を配り忘れても効くように、
    /// Everheim が起動したとき（ZNetScene.Awake・サーバーでもクライアントでも）に ExtraSlots の設定を探して true にする。
    /// 探し方は KeenCombatBridge と同じ（Chainloader の PluginInfos から GUID に ExtraSlots を含むもの）。
    /// </summary>
    internal static class ExtraSlotsDeathKeep
    {
        private static readonly string[] Keys = { "Keep items at food slots", "Keep items at ammo slots" };
        private static bool _done;

        internal static void Apply()
        {
            if (_done || DeathDropsConfig.KeepExtraFoodAmmo == null || !DeathDropsConfig.KeepExtraFoodAmmo.Value) return;
            _done = true;
            int set = 0, found = 0;
            foreach (var info in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
            {
                if (info?.Instance == null || info.Metadata.GUID.IndexOf("ExtraSlots", StringComparison.OrdinalIgnoreCase) < 0) continue;
                foreach (var kv in info.Instance.Config)
                {
                    if (System.Array.IndexOf(Keys, kv.Key.Key) < 0 || !(kv.Value is ConfigEntry<bool> e)) continue;
                    found++;
                    if (!e.Value) { e.Value = true; set++; }
                }
            }
            Plugin.Log.LogInfo($"[Everheim/死亡] ExtraSlots の食べ物・弾の枠を死んでも残す: 見つけた {found}・true にした {set}");
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    internal static class ExtraSlotsDeathKeepPatch
    {
        private static void Postfix()
        {
            try { ExtraSlotsDeathKeep.Apply(); }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim/死亡] ExtraSlots の設定を変えられなかった: " + e.Message); }
        }
    }
}
