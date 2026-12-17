using System;
using System.Reflection;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 二刀流を組む持ち替えで、盾を勝手に持たせない（2026-11-23 作者）。
    ///
    /// 作者の言葉:「task10.二刀流になるために剣を2本に握るのだけど、剣を片方持つと自動で盾を握ってしまい、それを解除できないので盾を捨てないと装備できないらしい。これを修正して。」
    ///
    /// 盾を持たせていたのは ZenCombat 1.x の AutoShield（cfg `[AutoShield] Autoequip Recent Shield = true`）。
    /// `Humanoid.EquipItem` の後置きで「片手武器を着けて左手が空なら、直前に使った盾を EquipItem する」（逆コンパイルで確認）。
    /// 2本目の剣を着けると、バニラは右手の1本目を外して左手を空ける → ZenCombat がそこへ盾を差し込む → DualMastery の組み替えと取り合う。
    ///
    /// 直し: ZenCombat の後置きの前置きで、いま着ける武器が、直前に持っていた武器と二刀流を組める（DualWield.PairAllowed）とき、
    /// または今もう二刀流の組になっているときは、盾を持たせない。
    /// 剣1本だけを持つとき（相手がいない）は今までどおり盾が付き、盾と片手剣を自分で持つのもそのまま。
    /// </summary>
    [HarmonyPatch(typeof(FejdStartup), "Awake")]
    internal static class DualWieldShield
    {
        private const string Tag = "[DualWield/盾]";
        [NoCarry] private static bool _tried;

        // 着ける前の手（EquipItem の一番先の前置きで控える）
        [ThreadStatic] internal static ItemDrop.ItemData PrevRight;
        [ThreadStatic] internal static ItemDrop.ItemData PrevLeft;

        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            if (_tried) return;
            _tried = true;
            try
            {
                if (!DualWieldConfig.On()) return;
                Type t = AccessTools.TypeByName("ZenCombat.Section.AutoShield");
                MethodInfo post = t == null ? null : AccessTools.Method(t, "Humanoid_EquipItem_Postfix");
                if (post == null) { Plugin.Log.LogInfo(Tag + " ZenCombat の AutoShield が無いので何もしない"); return; }
                Plugin.HarmonyInstance.Patch(post, prefix: new HarmonyMethod(AccessTools.Method(typeof(DualWieldShield), nameof(SkipPre))));
                Plugin.Log.LogInfo(Tag + " ZenCombat の「直前の盾を自動で持つ」を、二刀流を組む持ち替えのときだけ止めた");
            }
            catch (Exception e) { Plugin.Log.LogWarning(Tag + " 当てられなかった: " + e.Message); }
        }

        /// <summary>false で ZenCombat の後置き（盾を持たせる）を飛ばす。</summary>
        // ZenCombat の後置きは static で、引数の名前が「__instance」「item」。Harmony は static の当て先の __instance を null にするので、
        // 引数は __args から取る（2026-11-24 の E2E で、名前で受けて素通りしていた）。
        private static bool SkipPre(object[] __args)
        {
            try
            {
                Humanoid h = __args != null && __args.Length > 0 ? __args[0] as Humanoid : null;
                ItemDrop.ItemData item = __args != null && __args.Length > 1 ? __args[1] as ItemDrop.ItemData : null;
                if (!DualWieldConfig.On() || item == null || !(h is Player p) || p != Player.m_localPlayer) return true;
                if (item.m_shared.m_itemType != ItemDrop.ItemData.ItemType.OneHandedWeapon || !DualWield.SkillAllowed(item)) return true;
                bool pairing = DualWield.PairAllowed(PrevRight, item) || DualWield.PairAllowed(item, PrevRight)
                               || DualWield.PairAllowed(item, PrevLeft) || DualWield.IsPair(p);
                if (!pairing) return true;
                FirstN.Log("dw_shield", 10, $"{Tag} 二刀流の持ち替え（{item.m_shared.m_name}）なので盾を持たせなかった");
                return false;
            }
            catch (Exception e) { FirstN.Log("dw_shield_err", 3, Tag + " 判定で落ちた（ZenCombat のまま）: " + e.Message); return true; }
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.EquipItem))]
    internal static class DualWieldShield_Capture
    {
        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> FR = AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_rightItem");
        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> FL = AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_leftItem");
        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> FHR = AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_hiddenRightItem");
        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> FHL = AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_hiddenLeftItem");
        private static MethodInfo _dmRefresh;
        private static bool _dmLooked;

        [HarmonyPriority(Priority.First + 100)]
        private static void Prefix(Humanoid __instance, out ItemDrop.ItemData[] __state)
        {
            __state = null;
            if (!(__instance is Player p) || p != Player.m_localPlayer) return;
            DualWieldShield.PrevRight = FR(p) ?? FHR(p);
            DualWieldShield.PrevLeft = FL(p) ?? FHL(p);
            __state = new[] { DualWieldShield.PrevRight, DualWieldShield.PrevLeft };
        }

        /// <summary>
        /// 盾から二刀流へ（2026-11-24 作者「盾持っているとき二刀流にならないね。剣が変わるだけ。」）。
        /// 右に片手剣・左に盾のときに2本目の剣を着けても、DualMastery の組み替え（ConvertSuccessfulEquip）が起きず、
        /// バニラの持ち替えで右の剣が入れ替わるだけだった（E2E 2回目・20261124_010209 で R=SwordIron L=ShieldWood）。
        /// ここで、着ける前の右手と組める武器を着けたのに組になっていなければ、DualMastery と同じ形で組む
        /// （右＝今着けた武器・左＝前の右手・盾は外して持ち物に残す・DualMastery の動きの切り替えを呼ぶ）。
        /// </summary>
        [HarmonyPriority(-1000)]
        private static void Postfix(Humanoid __instance, ItemDrop.ItemData item, bool __result, ItemDrop.ItemData[] __state)
        {
            try
            {
                if (!__result || __state == null || !DualWieldConfig.On() || !DmPatches.DmLoaded) return;
                if (!(__instance is Player p) || p != Player.m_localPlayer || p.IsDead()) return;
                ItemDrop.ItemData prev = __state[0];
                if (prev == null || item == null || prev == item || FR(p) != item) return;
                if (!DualWield.PairAllowed(prev, item) && !DualWield.PairAllowed(item, prev)) return;
                if (FL(p) == prev) return;                                        // DualMastery が組んだ
                Inventory inv = p.GetInventory();
                if (inv == null || !inv.ContainsItem(prev)) return;
                ItemDrop.ItemData oldLeft = FL(p) ?? FHL(p);
                FHR(p) = null;
                FHL(p) = null;
                FR(p) = item;
                FL(p) = prev;
                item.m_equipped = true;
                prev.m_equipped = true;
                if (oldLeft != null && oldLeft != prev && oldLeft != item) oldLeft.m_equipped = false;
                if (!_dmLooked)
                {
                    _dmLooked = true;
                    foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                        if (a.GetName().Name == "BalrondDualMastery")
                            _dmRefresh = AccessTools.Method(a.GetType("Balrond.DualMastery.Assets.AnimationControllerService"), "Refresh", new[] { typeof(Player) });
                }
                try { _dmRefresh?.Invoke(null, new object[] { p }); } catch (Exception e) { FirstN.Log("dw_pair_anim", 3, "[DualWield/盾] DualMastery の動きの切り替えで落ちた: " + e.Message); }
                AccessTools.Method(typeof(Humanoid), "SetupEquipment")?.Invoke(p, null);
                FirstN.Log("dw_pair", 10, $"[DualWield/盾] 二刀流に組んだ（右 {item.m_shared.m_name}・左 {prev.m_shared.m_name}・外した {(oldLeft != null ? oldLeft.m_shared.m_name : "なし")}）");
            }
            catch (Exception e) { FirstN.Log("dw_pair_err", 3, "[DualWield/盾] 組めなかった: " + e.Message); }
        }
    }
}
