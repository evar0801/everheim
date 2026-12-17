using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 自動で拾う品が体に寄ってきたのに拾えず、体の位置に浮いたまま残るのを直す（2026-11-23 task1）。
    ///
    /// 作者の言葉:「task1.ダンジョンの毒のエッセンスやサモンスクロールなどが落ちてもプレイヤーの位置に来るだけで回収が出来ないので修正して。変なドロップの挙動している。」
    ///
    /// 寄せているのは誰か（段B・ilspycmd で読んだ）:
    ///   ・MagicRevamp（blacks7ar）が、自分のエッセンスと巻物の ItemDrop.Awake で m_autoPickup を cfg「Pickup = On」の値にする。
    ///   ・寄せる処理そのものはバニラの Player.AutoPickup: Inventory.CanAddItem と重さが通れば品を胸（足元＋1m）へ動かし、0.3m に入ったら Humanoid.Pickup を呼ぶ。
    ///     Pickup が false を返すと、品は胸の位置に止まったまま毎こま呼ばれ続ける＝「プレイヤーの位置に来るだけ」。
    ///   ・CanAddItem と Pickup（中の AddItem・ContainsItem）の答えを、持ち物を広げる mod がそれぞれ書き換えている:
    ///     Backpacks（AutoPickup 中だけ、入れ物に入るなら CanAddItem を true にする）・ExtraSlots（AutoPickup 中だけ空きの数え方を変える）・
    ///     MagicRevamp（Inventory.ContainsItem の後置き・巻物の重なる数を ItemDrop.Awake で cfg の値へ戻す）・Everheim の巻物を1枚にする AddItem の前置き（V-621）。
    ///     どの組み合わせで食い違ったかは、遊んだときのログが残っておらず確かめられていない（未検証）。
    ///
    /// ここでやること（自分の端末・Player.AutoPickup の中から呼ばれた Humanoid.Pickup が false のときだけ）:
    ///   ① 拾う前後で、同じ品の数が持ち物で変わっていない（＝何も足されていない）なら、持ち物へ直接入れ直す（Inventory.AddItem）。入ったら地面の品を消し、拾った知らせを出す。
    ///      🔴 数が変わっていたら触らない（バニラの AddItem は重ねられる品を途中まで足してから失敗することがあり、入れ直すと増える）。
    ///      絵が無い品・テレポート中・持ち主でない品・一つしか持てないクエストの品は入れない（バニラが断る理由のうち、守るべきもの）。
    ///   ② それでも入らなければ、その品を StopSeconds 秒だけ自動で拾わない（体に寄せるのをやめて地面に落とす）。E キーで拾うのはそのまま。
    ///   ③ どちらも、理由をログに出す（最初の数回だけ）。次に遊んで起きたら、ログで食い違いの組み合わせが分かる。
    /// </summary>
    internal static class DungeonPickup
    {
        internal const string Tag = "[Everheim/拾い直し]";
        internal const float StopSeconds = 8f;
        internal static bool InAuto;
        internal static int Rescued, Stopped;
        private static readonly Dictionary<ItemDrop, float> Paused = new Dictionary<ItemDrop, float>();

        private static readonly Collider[] Hits = new Collider[64];
        // 🔴 Player.m_enableAutoPickup は Private, Static（refs/dumps/assembly_valheim_1.0.txt）。インスタンス用の FieldRefAccess で取ると
        //    型の初期化で落ち、この型の全部（拾い直し・止めた品の扱い）が毎フレーム例外になる（2026-11-24 のまとめての E2E で 1327 行）
        private static readonly System.Reflection.FieldInfo FEnable = AccessTools.Field(typeof(Player), "m_enableAutoPickup");
        private static bool AutoPickupOn(Player p)
        {
            if (FEnable == null) return true;
            try { return FEnable.GetValue(FEnable.IsStatic ? null : p) is bool b ? b : true; } catch (System.Exception) { return true; }
        }
        internal static int PickedUnder;

        internal static void PickUnder(Player p)
        {
            if (!AutoPickupOn(p)) return;
            Vector3 feet = p.transform.position, chest = feet + Vector3.up;
            int n = Physics.OverlapSphereNonAlloc(chest, p.m_autoPickupRange, Hits, LayerMask.GetMask("item"));
            Inventory inv = p.GetInventory();
            for (int i = 0; i < n; i++)
            {
                Rigidbody rb = Hits[i] != null ? Hits[i].attachedRigidbody : null;
                ItemDrop d = rb != null ? rb.GetComponent<ItemDrop>() : null;
                if (d == null || !d.m_autoPickup || d.IsPiece() || Paused.ContainsKey(d)) continue;
                ZNetView nv = d.GetComponent<ZNetView>();
                if (nv == null || !nv.IsValid() || !d.CanPickup() || d.InTar()) continue;
                if (p.HaveUniqueKey(d.m_itemData.m_shared.m_name)) continue;
                Vector3 pos = d.transform.position;
                float xz = new Vector2(pos.x - feet.x, pos.z - feet.z).magnitude;
                if (xz > 0.5f || pos.y > chest.y + 0.3f || pos.y < feet.y - 2f) continue;
                if (Vector3.Distance(pos, chest) < 0.3f) continue;   // バニラが拾う
                d.Load();
                if (!inv.CanAddItem(d.m_itemData) || d.m_itemData.GetWeight() + inv.GetTotalWeight() > p.GetMaxCarryWeight()) continue;
                string name = Utils.GetPrefabName(d.gameObject);
                bool ok = p.Pickup(d.gameObject, true, true);
                if (ok) PickedUnder++;
                FirstN.Log("pickUnder", 5, $"{Tag} 真下まで寄って止まった {name} を拾った={ok}（胸まで {Vector3.Distance(pos, chest):0.00}m・足より {pos.y - feet.y:0.00}m）");
            }
        }

        internal static int CountName(Inventory inv, string name)
        {
            int n = 0;
            foreach (ItemDrop.ItemData i in inv.GetAllItems()) if (i?.m_shared != null && i.m_shared.m_name == name) n += i.m_stack;
            return n;
        }

        /// <summary>止めていた品を、時間が来たら自動で拾う品に戻す。</summary>
        internal static void Resume()
        {
            if (Paused.Count == 0) return;
            float now = Time.time;
            foreach (var kv in Paused.ToList())
            {
                if (kv.Key == null) { Paused.Remove(kv.Key); continue; }
                if (now < kv.Value) continue;
                kv.Key.m_autoPickup = true;
                Paused.Remove(kv.Key);
            }
        }

        internal static void AfterPickup(Player p, GameObject go, int before, ref bool result)
        {
            ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
            if (d == null || d.m_itemData?.m_shared == null) return;
            ZNetView nv = d.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            if (Vector3.Distance(d.transform.position, p.transform.position + Vector3.up) > 0.5f) return;   // 寄せ切った品だけ
            ItemDrop.ItemData it = d.m_itemData;
            Inventory inv = p.GetInventory();
            int after = CountName(inv, it.m_shared.m_name);
            int icons = it.m_shared.m_icons != null ? it.m_shared.m_icons.Length : 0;
            string why = $"{Utils.GetPrefabName(go)}×{it.m_stack}・数 {before}→{after}・CanAddItem={inv.CanAddItem(it)}・ContainsItem={inv.ContainsItem(it)}・空き {inv.GetEmptySlots()}・重なる数 {it.m_shared.m_maxStackSize}・絵 {icons}/variant {it.m_variant}";

            bool safe = after == before && !p.IsTeleporting() && icons > 0 && it.m_variant < icons
                        && !(it.m_shared.m_questItem && p.HaveUniqueKey(it.m_shared.m_name));
            if (safe)
            {
                int stack = it.m_stack;
                bool ok = false;
                try { ok = inv.AddItem(it); } catch (Exception e) { why += "・入れ直しで例外 " + e.Message; }
                if (ok)
                {
                    ZNetScene.instance.Destroy(go);
                    p.m_pickupEffects.Create(p.transform.position, Quaternion.identity);
                    p.ShowPickupMessage(it, stack);
                    result = true;
                    Rescued++;
                    FirstN.Log("pickRescue", 10, $"{Tag} 拾えずに体の位置で止まった品を持ち物へ入れ直した: {why}");
                    return;
                }
                if (CountName(inv, it.m_shared.m_name) != before)
                {
                    // 途中まで入った（重なる分だけ）。残りは地面の品のまま持ち主の ZDO へ書いて、二重に増えないようにする
                    AccessTools.Method(typeof(ItemDrop), "Save")?.Invoke(d, null);
                    why += "・一部だけ入った";
                }
            }
            d.m_autoPickup = false;
            Paused[d] = Time.time + StopSeconds;
            Stopped++;
            FirstN.Log("pickStop", 10, $"{Tag} 拾えない品を {StopSeconds:0} 秒だけ体へ寄せないようにした（地面に落とす）: {why}");
        }
    }

    [HarmonyPatch(typeof(Player), "AutoPickup")]
    public static class DungeonPickup_AutoPickup
    {
        private static void Prefix(Player __instance)
        {
            DungeonPickup.InAuto = __instance == Player.m_localPlayer;
            if (DungeonPickup.InAuto) DungeonPickup.Resume();
        }

        /// <summary>
        /// 真下まで寄ってきて止まった品を拾う（2026-11-24 の E2E で分かった本当の形）。
        /// バニラは品を胸（足＋1m）へ動かし 0.3m 以内で拾うが、沈んだ墓では品が床の下の水面に浮く（Floating・重力なし）ので、
        /// 水平は体の真下まで来ても高さが胸へ届かず、Pickup が一度も呼ばれない（拾えた 0/3・胸まで 0.9〜1.9m・真下で止まる）。
        /// バニラと同じ条件（自動で拾う品・持てる・重さ）を通った品のうち、体の水平 0.5m 以内で胸より下にある品を、バニラと同じ Pickup で拾う。
        /// </summary>
        private static void Postfix(Player __instance, bool __runOriginal)
        {
            if (!__runOriginal || __instance != Player.m_localPlayer || __instance.IsTeleporting()) return;
            try { DungeonPickup.PickUnder(__instance); }
            catch (Exception e) { FirstN.Log("pickUnderEx", 3, $"{DungeonPickup.Tag} 真下の品で例外: {e.Message}"); }
        }

        private static void Finalizer() { DungeonPickup.InAuto = false; }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.Pickup))]
    public static class DungeonPickup_Pickup
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Humanoid __instance, GameObject go, out int __state)
        {
            __state = -1;
            if (!DungeonPickup.InAuto || __instance != Player.m_localPlayer || go == null) return;
            ItemDrop d = go.GetComponent<ItemDrop>();
            if (d?.m_itemData?.m_shared != null) __state = DungeonPickup.CountName(__instance.GetInventory(), d.m_itemData.m_shared.m_name);
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Humanoid __instance, GameObject go, int __state, ref bool __result)
        {
            if (__result || __state < 0 || !DungeonPickup.InAuto) return;
            try { DungeonPickup.AfterPickup((Player)__instance, go, __state, ref __result); }
            catch (Exception e) { FirstN.Log("pickRescueEx", 3, $"{DungeonPickup.Tag} 例外（バニラのまま）: {e.Message}"); }
        }
    }
}
