using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 習得した魔法を、どの杖でも撃つ（設計の4・5）／習得点（4・7・19）／反動（26）。
    ///
    /// 撃ち方の決まり:
    ///   ・枠（左クリック・右クリック）で撃てるのは習得済みの魔法だけ。手は魔法の杖か素手（2026-11-30 作者「杖の魔法巻物の魔法どちらも素手で打てる左右両方ね」）。
    ///   ・魔法を選んでいない → 手の杖に元から付いている魔法（巻物を込める杖なら、込めた巻物）。各 mod の元の動きのまま。
    ///   ・習得した「杖の魔法」を選んでいる → 手の杖が何であれ、その魔法の元の杖の「仮の品」で攻撃を始める
    ///     （Humanoid.StartAttack の間だけ GetCurrentWeapon を仮の品へ差し替える。動き・弾・エイトル・ダメージは元の杖のもの。
    ///      品質は手の杖に合わせ、手の杖のエンチャント（m_customData）を仮の品へ渡す＝杖の強化はどの魔法にも乗る）。
    ///   ・習得した「巻物の魔法」を選んでいる → 巻物を持っていなくても「仮の巻物」を弾として渡す（減らない）。
    ///     巻物を込められない杖のときは、手の杖の写しに巻物の弾の種類を付けた仮の品で撃つ。
    ///   ・素手のときの「手の杖」は素手の杖（ScrollCast.Bare＝木の杖の写し・ダメージ 0・品質 1）。
    /// 習得点: 元の杖、または本物の巻物で撃つたび +2（200 で習得＝100回）。本物の巻物は1発1枚減る（ScrollConsume）。仮の巻物は減らない。
    /// 属性スキルの伸びの倍率: 元の杖 ×2・同じ属性の杖（巻物は、巻物を込める杖も）×1・別の杖 ×0.5。
    /// 反動: 習得していない魔法、または属性スキルが 20 未満の魔法を撃つと、石弓と同じ押し戻し 40。
    /// </summary>
    internal static class MagicCast
    {
        // ---- 仮の品 ------------------------------------------------------------------
        private sealed class Mark { public MagicSpell Spell; public ItemDrop.ItemData Held; }
        private static readonly ConditionalWeakTable<ItemDrop.ItemData, Mark> Virtual = new ConditionalWeakTable<ItemDrop.ItemData, Mark>();
        private static readonly Dictionary<string, ItemDrop.ItemData> StaffCache = new Dictionary<string, ItemDrop.ItemData>(StringComparer.Ordinal);
        private static readonly Dictionary<string, ItemDrop.ItemData> ScrollCache = new Dictionary<string, ItemDrop.ItemData>(StringComparer.Ordinal);
        private static readonly Dictionary<ItemDrop.ItemData.SharedData, ItemDrop.ItemData.SharedData> CarrierShared =
            new Dictionary<ItemDrop.ItemData.SharedData, ItemDrop.ItemData.SharedData>();
        private static readonly ConditionalWeakTable<ItemDrop.ItemData, ItemDrop.ItemData> CarrierOf = new ConditionalWeakTable<ItemDrop.ItemData, ItemDrop.ItemData>();

        /// <summary>差し替え中の仮の品（StartAttack・攻撃の処理の間だけ）。立てるのは Push、戻すのは Pop だけで行う。</summary>
        internal static ItemDrop.ItemData ScopeWeapon;

        /// <summary>
        /// 仮の品の差し替えの1回ぶん（Set＝自分が立てた・Prev＝立てる前の値）。
        /// HarmonyX は後始末（Finalizer）を前置きと同じ「優先度の高い順」に走らせ、入れ子の逆順にしない
        ///（BepInEx/core/0Harmony.dll の HarmonyManipulator.SortPatches と WriteFinalizerCalls を逆コンパイルして読んだ・2026-11-27）。
        /// 同じ関数に差し替えを持つ差し込みが2つあり、どちらも「前置きで覚えた値へ戻す」と、後の前置きが先の差し替えを元の値として覚え、
        /// 後の後始末がそれを置き直して、仮の品が手に残る（2026-11-27 の E2E: 右の枠で撃った後、左クリックも持ち替えた杖も右の魔法になった）。
        /// だから「自分が立てたときだけ、立てる前の値へ戻す」。1回の呼び出しで立てる差し込みは1つだけ（後に走る差し込みは、空のときだけ立てる）。
        /// </summary>
        internal struct Scope { internal bool Set; internal ItemDrop.ItemData Prev; }

        internal static Scope Push(ItemDrop.ItemData v)
        {
            Scope s = new Scope { Set = true, Prev = ScopeWeapon };
            ScopeWeapon = v;
            return s;
        }

        internal static void Pop(Scope s) { if (s.Set) ScopeWeapon = s.Prev; }

        /// <summary>こまの頭で仮の品が残っていた回数（確かめる用。0 が正しい）。</summary>
        internal static int Leaks;
        /// <summary>UseAmmo の間だけ true。本物の巻物を減らさない（ScrollConsume を切ったときだけ）。</summary>
        internal static bool KeepScrollScope;
        /// <summary>UseAmmo の間だけ: この攻撃の始まりに決めた本物の巻物（途中で弾を選び直しても、払ったエイトルの巻物で撃つ）。</summary>
        internal static ItemDrop.ItemData UseAmmoScroll;
        /// <summary>減らさずに残した巻物の回数（確かめる用）。</summary>
        internal static int KeptScrolls;
        private static bool _resolving;

        internal static readonly FieldInfo AttackWeapon = AccessTools.Field(typeof(Attack), "m_weapon");
        internal static readonly FieldInfo AttackCharacter = AccessTools.Field(typeof(Attack), "m_character");
        internal static readonly FieldInfo AttackAmmo = AccessTools.Field(typeof(Attack), "m_ammoItem");
        internal static readonly MethodInfo CloneShared = AccessTools.Method(typeof(object), "MemberwiseClone");

        internal static bool IsVirtual(ItemDrop.ItemData item) => item != null && Virtual.TryGetValue(item, out _);

        /// <summary>巻物を込められない杖に、巻物の弾の種類を付けた写しか。</summary>
        internal static bool IsCarrier(ItemDrop.ItemData item) => IsVirtual(item) && item.m_shared.m_ammoType == MagicSpells.SpellAmmo;

        internal static ItemDrop.ItemData HeldOf(ItemDrop.ItemData virt)
        {
            return virt != null && Virtual.TryGetValue(virt, out Mark m) ? m.Held : null;
        }

        /// <summary>仮の品が撃つ魔法（仮の品でなければ null）。火力の帯（MagicPower）が、仮の品のダメージをその魔法の割合で合わせるのに使う。</summary>
        internal static MagicSpell SpellOfVirtual(ItemDrop.ItemData virt)
        {
            return virt != null && Virtual.TryGetValue(virt, out Mark m) ? m.Spell : null;
        }

        private static readonly Dictionary<ItemDrop.ItemData.SharedData, ItemDrop.ItemData.SharedData> SecondaryShared =
            new Dictionary<ItemDrop.ItemData.SharedData, ItemDrop.ItemData.SharedData>();
        private static readonly Dictionary<string, ItemDrop.ItemData> SecondaryCache = new Dictionary<string, ItemDrop.ItemData>(StringComparer.Ordinal);

        /// <summary>副次攻撃の呪文を主攻撃として撃つ仮の杖（元の杖の写しで、主攻撃＝元の副次攻撃）。</summary>
        private static ItemDrop.ItemData VirtualSecondary(MagicSpell spell, ItemDrop.ItemData held)
        {
            if (!SecondaryShared.TryGetValue(spell.Shared, out ItemDrop.ItemData.SharedData sh))
            {
                sh = (ItemDrop.ItemData.SharedData)CloneShared.Invoke(spell.Shared, null);
                MagicCharge.MakeCharged(sh, spell.Shared.m_secondaryAttack);   // 溜めの攻撃にする（溜めの割合で弱くなる・ChargeRatio.cs）
                SecondaryShared[spell.Shared] = sh;
            }
            if (!SecondaryCache.TryGetValue(spell.Info.Id, out ItemDrop.ItemData v) || v.m_shared != sh)
            {
                v = spell.Prefab.GetComponent<ItemDrop>().m_itemData.Clone();
                v.m_shared = sh;
                v.m_dropPrefab = spell.Prefab;
                v.m_stack = 1;
                SecondaryCache[spell.Info.Id] = v;
                Virtual.Remove(v);
                Virtual.Add(v, new Mark { Spell = spell });
            }
            Virtual.TryGetValue(v, out Mark mark);
            mark.Held = held;
            v.m_quality = Mathf.Clamp(held.m_quality, 1, Mathf.Max(1, sh.m_maxQuality));
            v.m_worldLevel = held.m_worldLevel;
            v.m_durability = v.GetMaxDurability();
            v.m_customData = held.m_customData;
            v.m_equipped = true;
            return v;
        }

        /// <summary>
        /// 1発ぶんの習得点をどの呪文に付けるか（ゲームの外で試験する）。null＝付けない。
        /// 巻物は本物の巻物で撃ったときだけ。杖は元の杖で撃ったときだけで、副次攻撃なら副次攻撃の呪文へ（登録が無ければ付けない）。
        /// </summary>
        internal static string PointsTarget(bool scroll, string id, bool home, bool realScroll, bool secondary, bool secondaryKnown)
        {
            if (string.IsNullOrEmpty(id)) return null;
            if (scroll) return realScroll ? id : null;
            if (!home) return null;
            if (!secondary) return id;
            return secondaryKnown ? id + MagicNames.SecSuffix : null;
        }

        private static readonly AccessTools.FieldRef<Humanoid, bool> CurrentIsSecondary =
            AccessTools.FieldRefAccess<Humanoid, bool>("m_currentAttackIsSecondary");

        private static ItemDrop.ItemData VirtualStaff(MagicSpell spell, ItemDrop.ItemData held)
        {
            if (spell.Secondary) return VirtualSecondary(spell, held);
            if (!StaffCache.TryGetValue(spell.Info.Id, out ItemDrop.ItemData v) || v.m_shared != spell.Shared)
            {
                ItemDrop drop = spell.Prefab.GetComponent<ItemDrop>();
                v = drop.m_itemData.Clone();
                v.m_dropPrefab = spell.Prefab;
                v.m_stack = 1;
                StaffCache[spell.Info.Id] = v;
                Virtual.Remove(v);
                Virtual.Add(v, new Mark { Spell = spell });
            }
            Virtual.TryGetValue(v, out Mark mark);
            mark.Held = held;
            v.m_quality = Mathf.Clamp(held.m_quality, 1, Mathf.Max(1, spell.Shared.m_maxQuality));
            v.m_worldLevel = held.m_worldLevel;
            v.m_durability = v.GetMaxDurability();
            v.m_customData = held.m_customData;   // 手の杖のエンチャントを渡す（参照。書き換えない）
            v.m_equipped = true;
            return v;
        }

        /// <summary>巻物を込められない杖に、巻物の弾の種類を付けた写し。</summary>
        private static ItemDrop.ItemData VirtualCarrier(ItemDrop.ItemData held, MagicSpell scroll)
        {
            if (!CarrierShared.TryGetValue(held.m_shared, out ItemDrop.ItemData.SharedData shared))
            {
                shared = (ItemDrop.ItemData.SharedData)CloneShared.Invoke(held.m_shared, null);
                shared.m_ammoType = MagicSpells.SpellAmmo;
                CarrierShared[held.m_shared] = shared;
            }
            if (!CarrierOf.TryGetValue(held, out ItemDrop.ItemData v))
            {
                v = held.Clone();
                v.m_shared = shared;
                CarrierOf.Add(held, v);
                Virtual.Add(v, new Mark { Spell = null });
            }
            Virtual.TryGetValue(v, out Mark mark);
            mark.Held = held;
            mark.Spell = scroll;
            v.m_quality = held.m_quality;
            v.m_worldLevel = held.m_worldLevel;
            v.m_durability = Mathf.Max(1f, held.m_durability);
            v.m_customData = held.m_customData;
            v.m_equipped = true;
            return v;
        }

        internal static ItemDrop.ItemData VirtualScroll(MagicSpell spell)
        {
            if (!ScrollCache.TryGetValue(spell.Info.Id, out ItemDrop.ItemData v) || v.m_shared != spell.Shared)
            {
                ItemDrop drop = spell.Prefab.GetComponent<ItemDrop>();
                v = drop.m_itemData.Clone();
                v.m_dropPrefab = spell.Prefab;
                ScrollCache[spell.Info.Id] = v;
                Virtual.Remove(v);
                Virtual.Add(v, new Mark { Spell = spell });
            }
            v.m_stack = 1;
            return v;
        }

        // ---- いま撃つ魔法 ---------------------------------------------------------------
        private static int _curFrame = -1;
        private static Player _curPlayer;
        private static MagicSpell _cur, _curActive;
        private static ItemDrop.ItemData _curHeld;

        private static ItemDrop.ItemData RealWeapon(Player p)
        {
            ItemDrop.ItemData save = ScopeWeapon;
            ScopeWeapon = null;
            try { return p.GetCurrentWeapon(); }
            finally { ScopeWeapon = save; }
        }

        private static void Resolve(Player p)
        {
            if (_curFrame == Time.frameCount && ReferenceEquals(_curPlayer, p)) return;
            _curFrame = Time.frameCount; _curPlayer = p;
            _cur = null; _curActive = null; _curHeld = null;
            if (p == null || !MagicConfig.On || _resolving) { _curFrame = -1; return; }
            _resolving = true;
            try
            {
                ItemDrop.ItemData held = RealWeapon(p);
                bool staff = MagicSpells.IsStaff(held);
                bool bare = !staff && SlotBare(p);
                if (!staff && !bare) return;
                string active = MagicBook.GetActive(p);
                if (active.Length > 0)
                {
                    MagicSpell a = MagicSpells.Find(active);
                    if (a != null && MagicCastRule.SlotUsable(MagicBook.IsLearned(p, active), staff, bare))
                    {
                        ItemDrop.ItemData hand = staff ? held : ScrollCast.Bare();
                        if (hand != null) { _cur = a; _curActive = a; _curHeld = hand; return; }
                    }
                }
                if (!staff) return;   // 素手で枠が空: 装備した巻物（ScrollCast）か、殴り
                _curHeld = held;
                MagicSpell own = MagicSpells.OfItem(held);
                if (held.m_shared.m_ammoType == MagicSpells.SpellAmmo)
                {
                    ItemDrop.ItemData ammo = p.GetAmmoItem();
                    if (ammo == null || ammo.m_shared.m_ammoType != MagicSpells.SpellAmmo || !p.GetInventory().ContainsItem(ammo))
                        ammo = p.GetInventory().GetAmmoItem(MagicSpells.SpellAmmo);
                    MagicSpell sc = MagicSpells.OfItem(ammo);
                    _cur = sc ?? own;
                    return;
                }
                _cur = own;
            }
            finally { _resolving = false; }
        }

        /// <summary>枠の魔法を素手で撃てる手か（手の武器が無く、右手に何も持っていない）。</summary>
        internal static bool SlotBare(Player p) => p != null && MagicCastRule.SlotBare(ScrollCast.HandsEmpty(p), p.RightItem == null);

        /// <summary>枠の魔法を撃てる手か（魔法の杖か素手）。</summary>
        internal static bool SlotHands(Player p) => p != null && (MagicSpells.IsStaff(RealWeapon(p)) || SlotBare(p));

        /// <summary>いま主攻撃を押したら出る魔法。魔法の杖を持たず、素手で枠の魔法を撃てる状態でもなければ null。</summary>
        public static MagicSpellInfo Current(Player p)
        {
            Resolve(p);
            return _cur?.Info;
        }

        internal static MagicSpell CurrentSpell(Player p) { Resolve(p); return _cur; }

        /// <summary>選んでいる習得済みの魔法（杖を持っているか、素手のときだけ）。</summary>
        internal static MagicSpell ActiveSpell(Player p) { Resolve(p); return _curActive; }

        internal static ItemDrop.ItemData HeldStaff(Player p) { Resolve(p); return _curHeld; }

        /// <summary>選んでいる習得済みの巻物の魔法（本物の巻物の代わりに仮の巻物を渡す場面）。</summary>
        internal static MagicSpell ActiveScroll(Player p)
        {
            MagicSpell a = ActiveSpell(p);
            return a != null && a.Info.Kind == MagicSpellKind.Scroll ? a : null;
        }

        internal static void InvalidateCurrent() { _curFrame = -1; }

        // ---- 最後に撃った魔法（当たりのスキル上げを回す先） ------------------------------
        private static MagicSpellInfo _lastSpell;
        private static float _lastMult, _lastTime = -999f;

        /// <summary>撃った回数（検証用）。</summary>
        internal static int CastCount;
        /// <summary>直前に撃った瞬間、体に掛かっていた押し戻しの力（検証用。Character.m_pushForce の大きさ）。</summary>
        internal static float LastPush;
        /// <summary>直前に撃ったとき、体へ掛けた反動の値（検証用）。</summary>
        internal static float LastRecoil;
        /// <summary>この引き金で付ける反動（撃つ前に決め、撃った後に体へ掛ける）。</summary>
        private static float _recoil;
        private static readonly FieldInfo FPush = AccessTools.Field(typeof(Character), "m_pushForce");

        internal static bool LastCast(out MagicSpellInfo spell, out float mult)
        {
            spell = _lastSpell; mult = _lastMult;
            return spell != null && Time.time - _lastTime <= 30f;
        }

        // ---- StartAttack: 仮の品へ差し替える ------------------------------------------
        /// <summary>差し替える仮の品を決める。撃てないなら false（理由は本人に知らせる）。</summary>
        internal static bool Plan(Player p, out ItemDrop.ItemData swap)
        {
            swap = null;
            InvalidateCurrent();
            MagicSpell spell = CurrentSpell(p);
            if (HeldStaff(p) == null || spell == null) return true;
            if (spell.IsSummon && !MagicSummon.CanCast(p, spell)) return false;
            swap = SwapOf(p);
            return true;
        }

        /// <summary>枠の魔法を撃つための仮の品（差し替えが要らなければ null）。本人への知らせも数えもしない（入力の読み方を決めるのに毎こま読む）。</summary>
        internal static ItemDrop.ItemData SwapOf(Player p)
        {
            MagicSpell active = ActiveSpell(p);
            ItemDrop.ItemData held = HeldStaff(p);
            if (active == null || held == null) return null;
            if (active.Info.Kind == MagicSpellKind.Staff)
                return MagicSpells.OfItem(held) != active ? VirtualStaff(active, held) : null;   // 参照ではなく魔法で比べる（拾った杖は SharedData が別の実体）
            if (ScrollCast.IsBare(held)) return held;                                             // 素手の杖は巻物を込められる
            return held.m_shared.m_ammoType != MagicSpells.SpellAmmo ? VirtualCarrier(held, active) : null;
        }

        /// <summary>攻撃の入力の読み方（溜め・連射・装填・押した瞬間）。</summary>
        internal static int KindOf(ItemDrop.ItemData w)
        {
            Attack a = w?.m_shared?.m_attack;
            return a == null ? MagicCastRule.KindPlain : MagicCastRule.Kind(a.m_bowDraw, a.m_loopingAttack, a.m_requiresReload);
        }

        /// <summary>仮の杖の攻撃の出どころ（骨の名前）が手の杖の見た目に無いと、弾を出す所で落ちる。無ければ手の杖のものへ。</summary>
        internal static void FixOrigin(Attack attack, Humanoid character, ItemDrop.ItemData held)
        {
            if (attack == null || character == null || string.IsNullOrEmpty(attack.m_attackOriginJoint)) return;
            GameObject visual = character.GetVisual();
            if (visual != null && Utils.FindChild(visual.transform, attack.m_attackOriginJoint) != null) return;
            string own = held != null && held.m_shared.m_attack != null ? held.m_shared.m_attack.m_attackOriginJoint : "";
            if (!string.IsNullOrEmpty(own) && visual != null && Utils.FindChild(visual.transform, own) == null) own = "";
            attack.m_attackOriginJoint = own ?? "";
        }

        // ---- 撃った瞬間 ---------------------------------------------------------------
        /// <summary>この攻撃で撃つ魔法と、手に持っている本物の杖。</summary>
        internal static MagicSpell SpellOfAttack(Player p, ItemDrop.ItemData weapon, ItemDrop.ItemData ammo, out ItemDrop.ItemData held, out bool home, out bool realScroll)
        {
            held = IsVirtual(weapon) ? (HeldOf(weapon) ?? weapon) : weapon;
            home = false; realScroll = false;
            if (weapon != null && Virtual.TryGetValue(weapon, out Mark vm) && vm.Spell != null && vm.Spell.Secondary)
            {
                // 選んだ副次攻撃の呪文。その呪文の元の杖を手に持っていれば「元の杖で撃った」とみなす
                MagicSpell own = MagicSpells.OfItem(held);
                home = own != null && own.Info.Id + MagicNames.SecSuffix == vm.Spell.Info.Id;
                return vm.Spell;
            }
            if (ammo != null && MagicSpells.IsScrollShared(ammo.m_shared))
            {
                realScroll = !IsVirtual(ammo);
                return MagicSpells.OfItem(ammo);
            }
            MagicSpell s = MagicSpells.OfItem(weapon);
            home = s != null && !IsVirtual(weapon);
            return s;
        }

        internal static float GainMult(MagicSpell spell, ItemDrop.ItemData held, bool home)
        {
            if (home) return MagicConfig.GainHomeNow;
            MagicSpell own = MagicSpells.OfItem(held);
            if (spell.Info.Kind == MagicSpellKind.Scroll && held != null && held.m_shared.m_ammoType == MagicSpells.SpellAmmo) return MagicConfig.GainSameNow;
            if (own != null && (own.Info.Elements & spell.Info.Elements) != MagicElement.None) return MagicConfig.GainSameNow;
            return MagicConfig.GainOtherNow;
        }

        /// <summary>反動を付けるか（撃つ前）。</summary>
        internal static bool NeedsRecoil(Player p, MagicSpell spell, out string why)
        {
            why = null;
            if (spell == null || MagicConfig.RecoilNow <= 0f) return false;
            if (!MagicBook.IsLearned(p, spell.Info.Id)) { why = "未習得"; return true; }
            float min = MagicElements.MinLevel(p, spell.Info.Elements);
            if (min >= 0f && min < MagicConfig.RecoilLevelNow) { why = "属性スキル " + MagicConfig.N(min) + " < " + MagicConfig.N(MagicConfig.RecoilLevelNow); return true; }
            return false;
        }

        internal static void BeforeTrigger(Attack attack)
        {
            Player p = AttackCharacter.GetValue(attack) as Player;
            _recoil = 0f;
            if (p == null || p != Player.m_localPlayer || !MagicConfig.On) return;
            ItemDrop.ItemData weapon = AttackWeapon.GetValue(attack) as ItemDrop.ItemData;
            if (weapon == null || !MagicSpells.IsStaffShared(weapon.m_shared)) return;
            ItemDrop.ItemData ammo = null;
            if (weapon.m_shared.m_ammoType == MagicSpells.SpellAmmo)
            {
                ammo = MagicEitr.ScrollOf(attack, p);
            }
            MagicSpell spell = SpellOfAttack(p, weapon, ammo, out _, out _, out _);
            if (NeedsRecoil(p, spell, out string why))
            {
                attack.m_recoilPushback = Mathf.Max(attack.m_recoilPushback, MagicConfig.RecoilNow);
                _recoil = attack.m_recoilPushback;
                if (MagicConfig.Verbose) Plugin.Log.LogInfo($"{MagicConfig.Tag} 反動 {MagicConfig.N(attack.m_recoilPushback)}: {spell.Info.Id}（{why}）");
                else FirstN.Log("magic_recoil", 5, $"{MagicConfig.Tag} 反動 {MagicConfig.N(attack.m_recoilPushback)}: {spell.Info.Id}（{why}）");
            }
            else if (spell != null && MagicConfig.Verbose)
                Plugin.Log.LogInfo($"{MagicConfig.Tag} 反動なし: {spell.Info.Id}（習得済み・属性スキル {MagicConfig.N(MagicElements.MinLevel(p, spell.Info.Elements))}）");
        }

        internal static void AfterTrigger(Attack attack, float eitrBefore)
        {
            Player p = AttackCharacter.GetValue(attack) as Player;
            if (p == null || p != Player.m_localPlayer || !MagicConfig.On) return;
            ItemDrop.ItemData weapon = AttackWeapon.GetValue(attack) as ItemDrop.ItemData;
            if (weapon == null || !MagicSpells.IsStaffShared(weapon.m_shared)) return;
            ItemDrop.ItemData ammo = AttackAmmo.GetValue(attack) as ItemDrop.ItemData;
            if (weapon.m_shared.m_ammoType == MagicSpells.SpellAmmo && ammo == null) return;   // 弾が無くて撃てなかった
            if (p.IsStaggering()) return;
            MagicSpell spell = SpellOfAttack(p, weapon, ammo, out ItemDrop.ItemData held, out bool home, out bool realScroll);
            if (spell == null) return;

            // 2026-11-23 作者「紙も250回使ったらにしよう」: 巻物も杖と同じく1発ごとに習得点（2026-11-30 から 100回で習得）
            // 2026-11-27: 元の杖の副次攻撃（中ボタン）は、主攻撃ではなく副次攻撃の呪文に習得点を付ける（登録の無い杖は付けない）
            bool secondary = home && !spell.Secondary && CurrentIsSecondary(p);
            bool learnedNow = false;
            string pt;
            if (secondary)
            {
                MagicSpell sec = MagicSpells.Find(spell.Info.Id + MagicNames.SecSuffix);
                pt = PointsTarget(false, spell.Info.Id, true, false, true, sec != null);
                if (sec != null) spell = sec;
            }
            else pt = PointsTarget(spell.Info.Kind == MagicSpellKind.Scroll, spell.Info.Id, home, realScroll, false, false);
            string id = spell.Info.Id;
            if (pt != null) learnedNow = MagicBook.AddPoints(p, pt, MagicConfig.PointsPerCastNow);
            float mult = GainMult(spell, held, home);
            _lastSpell = spell.Info; _lastMult = mult; _lastTime = Time.time;
            CastCount++;
            // 反動は自分でも掛ける。Attack.OnAttackTrigger には、false を返して本体を飛ばしうる前置きを持つ mod がある
            //（SecondaryAttacks の AttackOnAttackTriggerPatch を読んだ）。本体が飛ばされても、末尾の m_recoilPushback の代わりにここで掛かる。
            // 本体も通ったときは同じ向き・同じ値で、大きい方が残るだけ（二重にはならない）。
            // 🔴 無敵（god）の間は押し戻しの力が 0 になる（2026-11-23 にゲームの中で測った。Server_devcommands の仕業と見ている・未確認）。測るときは無敵を切る。
            LastRecoil = _recoil;
            if (_recoil > 0f) p.ApplyPushback(-p.transform.forward, _recoil);
            _recoil = 0f;
            LastPush = FPush != null ? ((Vector3)FPush.GetValue(p)).magnitude : -1f;

            if ((spell.Info.Elements & MagicElement.Heal) != 0)
            {
                float m = 1f;
                p.GetSEMan().ModifyRaiseSkill(Skills.SkillType.BloodMagic, ref m);
                MagicElements.Raise(p, MagicElement.Heal, attack.m_raiseSkillAmount * m * mult);
            }

            // 仮の杖で撃ったぶんの耐久は、手の杖から減らす
            if (IsVirtual(weapon) && held != null && !ReferenceEquals(held, weapon) && held.m_shared.m_useDurability)
                held.m_durability = Mathf.Max(0f, held.m_durability - held.m_shared.m_useDurabilityDrain * Game.m_durabilityRate);

            if (learnedNow)
            {
                p.Message(MessageHud.MessageType.Center, "魔法を習得した: " + spell.Info.Name);
                Plugin.Log.LogInfo($"{MagicConfig.Tag} 習得: {id}（{spell.Info.Name}・{(spell.Info.Kind == MagicSpellKind.Scroll ? "巻物・" : "杖・") + "習得点 " + MagicConfig.N(MagicBook.Points(p, id))}）");
                MagicApi.RaiseChanged();
            }
            string line = $"{MagicConfig.Tag} 撃った: {id}・手の杖 {(held != null && held.m_dropPrefab != null ? held.m_dropPrefab.name : "?")}・" +
                          $"{(IsVirtual(weapon) ? "仮の品" : "元の杖")}{(ammo != null ? (realScroll ? "・本物の巻物" : "・仮の巻物") : "")}・" +
                          $"習得点 {MagicConfig.N(MagicBook.Points(p, id))}/{MagicConfig.N(MagicConfig.LearnPointsNow)}・属性「{MagicElements.Label(spell.Info.Elements)}」・伸びの倍率 ×{MagicConfig.N(mult)}・エイトル {MagicConfig.N(eitrBefore)}→{MagicConfig.N(p.GetEitr())}";
            if (MagicConfig.Verbose) Plugin.Log.LogInfo(line); else FirstN.Log("magic_cast", 5, line);
        }
    }

    /// <summary>主攻撃を始める間だけ、手の杖を仮の品に見せる。</summary>
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.StartAttack))]
    public static class Magic_Humanoid_StartAttack
    {
        [HarmonyPriority(Priority.Low)]
        private static bool Prefix(Humanoid __instance, bool secondaryAttack, ref bool __result, out MagicCast.Scope __state)
        {
            __state = default;
            if (secondaryAttack || __instance != Player.m_localPlayer || !MagicConfig.On) return true;
            try
            {
                if (!MagicCast.Plan((Player)__instance, out ItemDrop.ItemData swap))
                {
                    __result = false;
                    return false;
                }
                if (swap != null) __state = MagicCast.Push(swap);
            }
            catch (Exception e) { FirstN.Log("magic_start", 3, $"{MagicConfig.Tag} 攻撃の始まりで落ちた（手の杖のまま撃つ）: {e}"); }
            return true;
        }

        private static void Finalizer(MagicCast.Scope __state) { MagicCast.Pop(__state); }
    }

    /// <summary>
    /// 見張り: 仮の品の差し替えは、攻撃の処理の1回の呼び出しの中だけのもの。プレイヤーの Update の頭で残っていたら、
    /// どこかの差し込みが戻し損ねている（2026-11-27 に後始末の順で残った）。外して、最初の数回だけログに出す（E2E は nolog で見る）。
    /// </summary>
    [HarmonyPatch(typeof(Player), "Update")]
    public static class Magic_Player_Update_ScopeWatch
    {
        private static void Prefix(Player __instance)
        {
            ItemDrop.ItemData left = MagicCast.ScopeWeapon;
            if (left == null || __instance != Player.m_localPlayer) return;
            MagicCast.ScopeWeapon = null;
            MagicCast.Leaks++;
            FirstN.Log("magic_scope_leak", 3, $"{MagicConfig.Tag} 仮の品の差し替えが残っていたので外した（{(left.m_dropPrefab != null ? left.m_dropPrefab.name : left.m_shared.m_name)}・MAGIC_SCOPE_LEAK）");
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.GetCurrentWeapon))]
    public static class Magic_Humanoid_GetCurrentWeapon
    {
        private static void Postfix(Humanoid __instance, ref ItemDrop.ItemData __result)
        {
            if (MagicCast.ScopeWeapon != null && __instance == Player.m_localPlayer) __result = MagicCast.ScopeWeapon;
        }
    }

    /// <summary>選んだ巻物の魔法を、巻物を持っていなくても「込めている弾」として見せる（MagicRevamp のエイトル・効果の判定もこれを読む）。</summary>
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.GetAmmoItem))]
    public static class Magic_Humanoid_GetAmmoItem
    {
        private static void Postfix(Humanoid __instance, ref ItemDrop.ItemData __result)
        {
            if (__instance != Player.m_localPlayer || !MagicConfig.On) return;
            if (MagicCast.UseAmmoScroll != null) { __result = MagicCast.UseAmmoScroll; return; }
            try
            {
                MagicSpell sc = MagicCast.ActiveScroll((Player)__instance);
                if (sc != null) __result = MagicCast.VirtualScroll(sc);
            }
            catch (Exception e) { FirstN.Log("magic_ammo", 3, $"{MagicConfig.Tag} 仮の巻物を渡す所で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Attack), "HaveAmmo")]
    public static class Magic_Attack_HaveAmmo
    {
        private static bool Prefix(Humanoid character, ItemDrop.ItemData weapon, ref bool __result)
        {
            if (character != Player.m_localPlayer || weapon == null || weapon.m_shared.m_ammoType != MagicSpells.SpellAmmo || !MagicConfig.On) return true;
            if (MagicCast.ActiveScroll((Player)character) == null) return true;
            __result = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(Attack), "EquipAmmoItem")]
    public static class Magic_Attack_EquipAmmoItem
    {
        private static bool Prefix(Humanoid character, ItemDrop.ItemData weapon, ref bool __result)
        {
            if (character != Player.m_localPlayer || weapon == null || weapon.m_shared.m_ammoType != MagicSpells.SpellAmmo || !MagicConfig.On) return true;
            if (MagicCast.ActiveScroll((Player)character) == null) return true;
            __result = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(Attack), "UseAmmo")]
    public static class Magic_Attack_UseAmmo
    {
        private static bool Prefix(Attack __instance, ref ItemDrop.ItemData ammoItem, ref bool __result)
        {
            Player p = MagicCast.AttackCharacter.GetValue(__instance) as Player;
            if (p == null || p != Player.m_localPlayer || !MagicConfig.On) return true;
            ItemDrop.ItemData weapon = MagicCast.AttackWeapon.GetValue(__instance) as ItemDrop.ItemData;
            if (weapon == null || weapon.m_shared.m_ammoType != MagicSpells.SpellAmmo) return true;
            // 攻撃の始まりに決めた巻物（エイトルを払った巻物）で撃つ。決めていなければ今の枠
            MagicEitr.PinInfo pin = MagicEitr.PinOf(__instance);
            MagicSpell sc = pin == null ? MagicCast.ActiveScroll(p) : null;
            if (pin != null ? !pin.Virtual : sc == null)
            {
                // 本物の巻物で撃つ: 本体をそのまま走らせる＝巻物が1枚減る（減らない設定のときだけ、減らす所を止める）
                // 習得済みの魔法の巻物は減らさない（2026-11-30 作者決裁「減らさない」。友人F「習得してる魔法も消費するぞ」）
                MagicSpell real = MagicSpells.OfItem(pin != null ? pin.Scroll : MagicEitr.ScrollFor(p, out _));
                MagicCast.KeepScrollScope = MagicCastRule.ScrollCost(true, MagicCastRule.ScrollKept(MagicConfig.ScrollKeepNow, real != null && MagicBook.IsLearned(p, real.Info.Id))) == 0;
                if (pin != null && p.GetInventory() != null && p.GetInventory().ContainsItem(pin.Scroll)) MagicCast.UseAmmoScroll = pin.Scroll;
                return true;
            }
            ItemDrop.ItemData v = pin != null ? pin.Scroll : MagicCast.VirtualScroll(sc);
            MagicCast.AttackAmmo.SetValue(__instance, v);
            ammoItem = v;
            __result = true;
            return false;
        }

        private static void Finalizer() { MagicCast.KeepScrollScope = false; MagicCast.UseAmmoScroll = null; }
    }

    /// <summary>
    /// 巻物を減らさないとき（習得済み・ScrollConsume = false）: UseAmmo の間だけ、巻物を取り除く数を 0 にする。
    /// 本体を飛ばすと、後に走る MagicRevamp の RemoveItem_Postfix（呪文帳を装備中）が、残り1枚の巻物と呪文帳の中の巻物を自分で消す（段B）。数を 0 にすれば、どちらも減らさない。
    /// </summary>
    [HarmonyPatch(typeof(Inventory), nameof(Inventory.RemoveItem), new Type[] { typeof(ItemDrop.ItemData), typeof(int) })]
    public static class Magic_Inventory_RemoveItem_Scroll
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(ItemDrop.ItemData item, ref int amount)
        {
            if (!MagicCast.KeepScrollScope || item == null || !MagicSpells.IsScrollShared(item.m_shared)) return;
            amount = 0;
            MagicCast.KeptScrolls++;
            if (MagicConfig.Verbose) Plugin.Log.LogInfo($"{MagicConfig.Tag} 巻物は減らない: {(item.m_dropPrefab != null ? item.m_dropPrefab.name : item.m_shared.m_name)}（{item.m_stack} 枚のまま）");
            else FirstN.Log("magic_keep", 3, $"{MagicConfig.Tag} 巻物は減らない: {(item.m_dropPrefab != null ? item.m_dropPrefab.name : item.m_shared.m_name)}（{item.m_stack} 枚のまま）");
        }
    }

    /// <summary>攻撃を始める所: 使う巻物を1つに決め、仮の杖の出どころの骨を直す。素手なら、弾を撃つ動きを手の突き出しにする。</summary>
    [HarmonyPatch(typeof(Attack), nameof(Attack.Start))]
    public static class Magic_Attack_Start
    {
        private static void Prefix(Attack __instance, Humanoid character, ItemDrop.ItemData weapon)
        {
            if (character != Player.m_localPlayer) return;
            try
            {
                MagicEitr.PinAttack(__instance, (Player)character, weapon);
                if (!MagicCast.IsVirtual(weapon)) return;
                ItemDrop.ItemData held = MagicCast.HeldOf(weapon);
                bool bare = ScrollCast.IsBare(held);
                if (bare) ScrollCast.FixOrigin(__instance, character);
                else MagicCast.FixOrigin(__instance, character, held);
                if (MagicCastRule.Thrust(bare, __instance.m_attackType == Attack.AttackType.Projectile, weapon.m_shared.m_attack.m_loopingAttack, weapon.m_shared.m_attack.m_requiresReload,
                    __instance.m_attackChainLevels, __instance.m_attackRandomAnimations))
                    __instance.m_attackAnimation = BareCastRule.ThrustAnim(__instance.m_attackAnimation, BareCastConfig.MotionNow);
            }
            catch (Exception e) { FirstN.Log("magic_origin", 3, $"{MagicConfig.Tag} 出どころの直しで落ちた: {e.Message}"); }
        }
    }

    /// <summary>撃つ瞬間: 反動を付け、撃てたら習得点と伸びの倍率を数える。仮の品で始めた攻撃の間は、手の杖を仮の品に見せる。</summary>
    [HarmonyPatch(typeof(Attack), nameof(Attack.OnAttackTrigger))]
    public static class Magic_Attack_OnAttackTrigger
    {
        internal struct State { public MagicCast.Scope Scope; public float Eitr; public bool Mine; }

        private static void Prefix(Attack __instance, out State __state)
        {
            __state = new State();
            try
            {
                Player p = MagicCast.AttackCharacter.GetValue(__instance) as Player;
                if (p == null || p != Player.m_localPlayer) return;
                __state.Mine = true;
                __state.Eitr = p.GetEitr();
                ItemDrop.ItemData weapon = MagicCast.AttackWeapon.GetValue(__instance) as ItemDrop.ItemData;
                if (MagicCast.IsVirtual(weapon)) __state.Scope = MagicCast.Push(weapon);
                MagicCast.BeforeTrigger(__instance);
            }
            catch (Exception e) { FirstN.Log("magic_trigger_pre", 3, $"{MagicConfig.Tag} 撃つ前の処理で落ちた: {e}"); }
        }

        private static void Postfix(Attack __instance, State __state)
        {
            if (!__state.Mine) return;
            try { MagicCast.AfterTrigger(__instance, __state.Eitr); }
            catch (Exception e) { FirstN.Log("magic_trigger_post", 3, $"{MagicConfig.Tag} 撃った後の処理で落ちた: {e}"); }
        }

        private static void Finalizer(State __state) { MagicCast.Pop(__state.Scope); }
    }

    /// <summary>連射・複数回に分けて弾を出す攻撃は Update の中で撃つ。その間も仮の品に見せる。</summary>
    [HarmonyPatch(typeof(Attack), nameof(Attack.Update))]
    public static class Magic_Attack_Update
    {
        private static void Prefix(Attack __instance, out MagicCast.Scope __state)
        {
            __state = default;
            if (MagicCast.ScopeWeapon != null) return;
            ItemDrop.ItemData weapon = MagicCast.AttackWeapon.GetValue(__instance) as ItemDrop.ItemData;
            if (weapon != null && MagicCast.IsVirtual(weapon) && ReferenceEquals(MagicCast.AttackCharacter.GetValue(__instance), Player.m_localPlayer))
                __state = MagicCast.Push(weapon);
        }

        private static void Finalizer(MagicCast.Scope __state) { MagicCast.Pop(__state); }
    }
}
