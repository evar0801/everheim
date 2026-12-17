using System;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// MagicRevamp の魔法を、杖が無くてもスクロールだけで撃つ。MagicRevamp の杖を持ってスクロールで撃つと火力が上がる。
    ///
    /// 作者の言葉（2026-11-26）:
    ///   「task2.magicmavapみたいな名前のmodの魔法はスクロール単体で打てるようにしてほしい。」
    ///   「task3.magicmavapみたいな名前のmodの杖を装備に依存せずに魔法を撃てるようにしてほしい。このmodの杖でスクロールを介して魔法を撃ったら火力が上がるようにしてほしい。
    ///    ただし、ほかmodの魔法を撃っても火力が上がるようにはしないでほしい。」
    ///
    /// 相手（段B・MagicRevamp 1.5.1 を ilspycmd で読んだ）:
    ///   ・スクロールは「杖の弾」（itemType 9・m_ammoType = $ammo_spells）。杖（m_ammoType = $ammo_spells の武器）で主攻撃すると、
    ///     バニラの Attack.UseAmmo が装備中の弾（無ければ持ち物の最初の弾）を取り、弾の飛び道具・ダメージで撃つ。
    ///   ・エイトルは AttackPatch.GetAttackEitr が「今の武器が $ammo_spells なら弾の値」に置き換えるつもりの作りだが、1.0 では効いていない（理由と直しは MagicEitr.cs）。
    ///   ・バニラの1発のダメージは「武器の GetDamage ＋ 弾の GetDamage」（Attack.ProjectileAttackTriggered）。
    ///     MagicRevamp の杖も打撃のダメージを持つ（木の杖 12・灰の地の杖 84）が、Everheim の火力の天井（MagicCeiling・
    ///     杖＋巻物の合計を高い方の段階の天井で頭打ち）に当たると杖の分は消える。
    ///   ・装備の縛り（[2- General] Equip Restriction）は HumanoidPatch の EquipItem の前置き・UpdateEquipment の後置きが
    ///     `Plugin._restrictStaves.Value` を見る。ServerSync で配られ、本番の写しのプロファイルではまだ On（クエスト Q-55）。
    ///
    /// 作り:
    ///   ①素手で撃つ（BareHand）: 手に武器が無く（素手・盾だけも可）、装備中の弾が MagicRevamp のスクロールなら、
    ///     主攻撃の間だけ「素手の杖」（木の杖の写し・ダメージ 0・耐久を使わない）を今の武器に見せる。弾・エイトル・効果はスクロールのまま。
    ///     巻物が1枚減る・エイトルが巻物の値になる（MagicEitr）・習得点（MagicCast.AfterTrigger）も杖で撃つときと同じ道を通る。
    ///   ②杖の上乗せ（StaffBoost）: 本物の MagicRevamp の杖（仮の品でない）で MagicRevamp のスクロール（本物か習得した仮の巻物）を撃つと、
    ///     火力の天井の後に ×StaffBoost。ほかの mod の杖・ほかの mod の魔法・素手では掛けない。伐採・採掘の値は掛けない。
    ///   ③装備の縛りを外す（NoEquipRestriction）: V-690 の決裁（エイトルさえあれば誰でも持てる）を、cfg がずれていても効くようにする。
    ///     EquipItem と UpdateEquipment の前で、MagicRevamp の設定の値を Off にする（イベントも保存も起こさない＝cfg のファイルは書かない）。
    /// </summary>
    internal static class ScrollCastConfig
    {
        public const string Section = "305_ScrollCast";
        public const string Tag = "[Everheim/スクロール単体]";
        public static ConfigEntry<bool> BareHand;
        public static ConfigEntry<float> StaffBoost;
        public static ConfigEntry<bool> NoEquipRestriction;

        public static void Bind(ConfigFile config)
        {
            BareHand = config.Bind(Section, "BareHand", true,
                "MagicRevamp のスクロールを装備して、手に武器を持たずに主攻撃すると、スクロールの魔法を撃つ（杖が要らない）。");
            StaffBoost = config.Bind(Section, "StaffBoost", 1.25f,
                "MagicRevamp の杖で MagicRevamp のスクロールを撃ったときの火力の倍率（火力の天井の後に掛ける）。1 で上乗せなし。ほかの mod の杖・魔法には掛けない。");
            NoEquipRestriction = config.Bind(Section, "NoEquipRestriction", true,
                "MagicRevamp の杖とワンドの装備の縛り（魔法の防具が要る）を、MagicRevamp の cfg の値にかかわらず外す（V-690）。");
            ServerConfig.Register("scBh", () => BareHand.Value ? "1" : "0");
            ServerConfig.Register("scSb", () => StaffBoost.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ServerConfig.Register("scNr", () => NoEquipRestriction.Value ? "1" : "0");
        }

        public static bool BareHandNow => BareHand != null && ServerConfig.GetInt("scBh", BareHand.Value ? 1 : 0) == 1;
        public static float StaffBoostNow => StaffBoost == null ? 1f : Mathf.Max(0f, ServerConfig.GetFloat("scSb", StaffBoost.Value));
        public static bool NoEquipRestrictionNow => NoEquipRestriction != null && ServerConfig.GetInt("scNr", NoEquipRestriction.Value ? 1 : 0) == 1;
    }

    /// <summary>判断だけ（ゲームの物を触らない。tools/offline_check の値の試験から呼ぶ）。</summary>
    internal static class ScrollCastRule
    {
        public const string SpellAmmo = "$ammo_spells";
        public const string StaffToken = "$bmr_";
        public const string ScrollToken = "$bmr_scroll_";

        /// <summary>MagicRevamp の杖・ワンド（弾ではない・名前が $bmr_・弾の種類が $ammo_spells）。</summary>
        public static bool IsRevampStaff(string name, string ammoType, bool isAmmo)
        {
            return !isAmmo && name != null && name.StartsWith(StaffToken, StringComparison.Ordinal)
                   && name.IndexOf(ScrollToken, StringComparison.Ordinal) < 0 && ammoType == SpellAmmo;
        }

        /// <summary>MagicRevamp のスクロール（弾・名前に $bmr_scroll_・弾の種類が $ammo_spells）。</summary>
        public static bool IsRevampScroll(string name, string ammoType, bool isAmmo)
        {
            return isAmmo && name != null && name.IndexOf(ScrollToken, StringComparison.Ordinal) >= 0 && ammoType == SpellAmmo;
        }

        /// <summary>素手でスクロールの魔法を撃つか。</summary>
        public static bool BareHand(bool enabled, bool secondary, bool handsEmpty, bool ammoIsRevampScroll, bool ammoInInventory)
        {
            return enabled && !secondary && handsEmpty && ammoIsRevampScroll && ammoInInventory;
        }

        /// <summary>火力の倍率。本物の MagicRevamp の杖 × MagicRevamp のスクロールのときだけ boost。</summary>
        public static float Boost(float boost, bool weaponIsRevampStaff, bool weaponIsStandIn, bool ammoIsRevampScroll)
        {
            if (boost <= 0f) return 1f;
            return weaponIsRevampStaff && !weaponIsStandIn && ammoIsRevampScroll ? boost : 1f;
        }
    }

    internal static class ScrollCast
    {
        internal const string BasePrefab = "BMR_WoodenStaff";
        private static ItemDrop.ItemData _bare;
        private static ItemDrop.ItemData.SharedData _bareFrom;
        private static readonly MethodInfo CloneShared = AccessTools.Method(typeof(object), "MemberwiseClone");

        /// <summary>素手で撃った回数・杖の上乗せを掛けた回数（確かめる用）。</summary>
        internal static int BareCasts, Boosted;
        internal static float LastBoost = 1f;

        internal static bool IsBare(ItemDrop.ItemData item) => item != null && ReferenceEquals(item, _bare);

        internal static bool IsRevampStaff(ItemDrop.ItemData item)
        {
            ItemDrop.ItemData.SharedData s = item?.m_shared;
            return s != null && ScrollCastRule.IsRevampStaff(s.m_name, s.m_ammoType, s.m_itemType == ItemDrop.ItemData.ItemType.Ammo);
        }

        internal static bool IsRevampScroll(ItemDrop.ItemData item)
        {
            ItemDrop.ItemData.SharedData s = item?.m_shared;
            return s != null && ScrollCastRule.IsRevampScroll(s.m_name, s.m_ammoType, s.m_itemType == ItemDrop.ItemData.ItemType.Ammo);
        }

        /// <summary>素手の杖（木の杖の写し・ダメージ 0・耐久を使わない）。MagicRevamp が無ければ null。</summary>
        internal static ItemDrop.ItemData Bare()
        {
            ObjectDB db = ObjectDB.instance;
            GameObject go = db != null ? db.GetItemPrefab(BasePrefab) : null;
            ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
            if (drop == null || drop.m_itemData?.m_shared?.m_attack == null) return null;
            if (_bare != null && ReferenceEquals(_bareFrom, drop.m_itemData.m_shared))
            {
                // 撃つ瞬間の動き（手を突き出す・BareCastMotion）。設定の切り替えにも付いていくよう毎回合わせる
                _bare.m_shared.m_attack.m_attackAnimation = BareCastRule.ThrustAnim(drop.m_itemData.m_shared.m_attack.m_attackAnimation, BareCastConfig.MotionNow);
                return _bare;
            }
            var shared = (ItemDrop.ItemData.SharedData)CloneShared.Invoke(drop.m_itemData.m_shared, null);
            shared.m_damages = new HitData.DamageTypes();
            shared.m_damagesPerLevel = new HitData.DamageTypes();
            shared.m_useDurability = false;
            shared.m_attack = drop.m_itemData.m_shared.m_attack.Clone();
            shared.m_attack.m_attackAnimation = BareCastRule.ThrustAnim(drop.m_itemData.m_shared.m_attack.m_attackAnimation, BareCastConfig.MotionNow);
            var v = drop.m_itemData.Clone();
            v.m_shared = shared;
            v.m_dropPrefab = go;
            v.m_stack = 1;
            v.m_quality = 1;
            v.m_durability = v.GetMaxDurability();
            v.m_equipped = true;
            _bare = v; _bareFrom = drop.m_itemData.m_shared;
            return v;
        }

        /// <summary>手に武器が無いか（素手・盾だけ）。MagicCast の仮の品の差し替えを外して本物を見る。</summary>
        internal static bool HandsEmpty(Player p)
        {
            ItemDrop.ItemData save = MagicCast.ScopeWeapon;
            MagicCast.ScopeWeapon = null;
            try
            {
                ItemDrop.ItemData w = p.GetCurrentWeapon();
                return w == null || (p.m_unarmedWeapon != null && ReferenceEquals(w, p.m_unarmedWeapon.m_itemData));
            }
            finally { MagicCast.ScopeWeapon = save; }
        }

        /// <summary>素手で撃てる状態か（記録も数えもしない。素手の溜め＝BareCastMotion が毎こま読む）。</summary>
        internal static bool CanBare(Player p, bool secondary, out ItemDrop.ItemData ammo)
        {
            ammo = null;
            if (!ScrollCastConfig.BareHandNow || p == null) return false;
            ammo = p.GetAmmoItem();
            bool isScroll = IsRevampScroll(ammo);
            bool inInv = ammo != null && p.GetInventory() != null && p.GetInventory().ContainsItem(ammo);
            if (!ScrollCastRule.BareHand(true, secondary, HandsEmpty(p), isScroll, inInv)) return false;
            if (MagicConfig.On)
            {
                MagicSpell sp = MagicSpells.OfItem(ammo);
                if (sp != null && sp.IsSummon && !MagicSummon.CanCast(p, sp)) return false;
            }
            return true;
        }

        /// <summary>主攻撃を始める前: 素手で撃つなら素手の杖を返す。</summary>
        internal static ItemDrop.ItemData Plan(Player p, bool secondary)
        {
            if (!CanBare(p, secondary, out ItemDrop.ItemData ammo)) return null;
            ItemDrop.ItemData bare = Bare();
            if (bare != null)
            {
                BareCasts++;
                FirstN.Log("scroll_bare", 5, $"{ScrollCastConfig.Tag} 素手で撃つ: {(ammo.m_dropPrefab != null ? ammo.m_dropPrefab.name : ammo.m_shared.m_name)}（SCROLLCAST_BARE）");
            }
            return bare;
        }

        /// <summary>素手の杖の出どころの骨が体に無いと弾を出す所で落ちる。右手、無ければ体の位置から出す。</summary>
        internal static void FixOrigin(Attack attack, Humanoid character)
        {
            if (attack == null || character == null) return;
            GameObject visual = character.GetVisual();
            if (visual == null) { attack.m_attackOriginJoint = ""; return; }
            if (!string.IsNullOrEmpty(attack.m_attackOriginJoint) && Utils.FindChild(visual.transform, attack.m_attackOriginJoint) != null) return;
            if (Utils.FindChild(visual.transform, "RightHand") != null) { attack.m_attackOriginJoint = "RightHand"; return; }
            attack.m_attackOriginJoint = "";
            if (attack.m_attackHeight < 1f) attack.m_attackHeight = 1.5f;
        }

        /// <summary>この攻撃の火力の倍率。</summary>
        internal static float BoostOf(ItemDrop.ItemData weapon, ItemDrop.ItemData ammo)
        {
            bool standIn = MagicCast.IsVirtual(weapon) || IsBare(weapon);
            return ScrollCastRule.Boost(ScrollCastConfig.StaffBoostNow, IsRevampStaff(weapon), standIn, IsRevampScroll(ammo));
        }

        internal static HitData.DamageTypes Scale(HitData.DamageTypes d, float f)
        {
            d.m_damage *= f; d.m_blunt *= f; d.m_slash *= f; d.m_pierce *= f;
            d.m_fire *= f; d.m_frost *= f; d.m_lightning *= f; d.m_poison *= f; d.m_spirit *= f;
            return d;   // 伐採（m_chop）・採掘（m_pickaxe）は掛けない
        }

        // ---- 装備の縛りを外す ----------------------------------------------------------
        private static ConfigEntryBase _restrict;
        private static FieldInfo _restrictField;
        private static object _off;
        private static bool _looked, _told;

        internal static void LiftEquipRestriction()
        {
            if (!ScrollCastConfig.NoEquipRestrictionNow) return;
            if (!_looked)
            {
                _looked = true;
                Type t = AccessTools.TypeByName("MagicRevamp.Plugin");
                _restrict = t != null ? AccessTools.Field(t, "_restrictStaves")?.GetValue(null) as ConfigEntryBase : null;
                if (_restrict == null) return;
                _restrictField = AccessTools.Field(_restrict.GetType(), "_typedValue");
                try { _off = Enum.Parse(_restrict.SettingType, "Off"); } catch (Exception) { _off = null; }
                Plugin.Log.LogInfo($"{ScrollCastConfig.Tag} MagicRevamp の装備の縛り: {(_restrictField != null && _off != null ? "見つけた（EquipItem の前で Off にする）" : "値を書き換える所が見つからない")}");
            }
            if (_restrict == null || _restrictField == null || _off == null) return;
            object cur = _restrictField.GetValue(_restrict);
            if (Equals(cur, _off)) return;
            _restrictField.SetValue(_restrict, _off);   // Value の setter を通さない＝SettingChanged も cfg の保存も起こさない
            if (!_told) { _told = true; Plugin.Log.LogInfo($"{ScrollCastConfig.Tag} MagicRevamp の装備の縛りを {cur} → Off にした（SCROLLCAST_NORESTRICT）"); }
        }
    }

    /// <summary>主攻撃を始める間だけ、素手を「素手の杖」に見せる。Magic_Humanoid_StartAttack（Priority.Low）の後に走る。</summary>
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.StartAttack))]
    public static class ScrollCast_StartAttack
    {
        [HarmonyPriority(Priority.VeryLow)]
        private static void Prefix(Humanoid __instance, bool secondaryAttack, bool __runOriginal, out MagicCast.Scope __state)
        {
            __state = default;
            if (!__runOriginal || __instance != Player.m_localPlayer || MagicCast.ScopeWeapon != null) return;
            try
            {
                ItemDrop.ItemData bare = ScrollCast.Plan((Player)__instance, secondaryAttack);
                if (bare != null) __state = MagicCast.Push(bare);
            }
            catch (Exception e) { FirstN.Log("scroll_bare_err", 3, $"{ScrollCastConfig.Tag} 素手で撃つ所で落ちた（素手のまま）: {e}"); }
        }

        // 自分が立てたときだけ戻す（Magic_Humanoid_StartAttack の差し替えを「元の値」として置き直さない・MagicCast.Scope）
        [HarmonyPriority(Priority.VeryLow)]
        private static void Finalizer(MagicCast.Scope __state) { MagicCast.Pop(__state); }
    }

    [HarmonyPatch(typeof(Attack), nameof(Attack.Start))]
    public static class ScrollCast_AttackStart
    {
        private static void Prefix(Attack __instance, Humanoid character, ItemDrop.ItemData weapon)
        {
            if (!ScrollCast.IsBare(weapon) || character != Player.m_localPlayer) return;
            try { ScrollCast.FixOrigin(__instance, character); }
            catch (Exception e) { FirstN.Log("scroll_bare_origin", 3, $"{ScrollCastConfig.Tag} 出どころの直しで落ちた: {e.Message}"); }
        }
    }

    /// <summary>撃つ瞬間と、連射の Update の間も素手の杖に見せる（MagicRevamp のエイトルと効果の判定が今の武器を見る）。Magic の同じ差し込みより後に走る。</summary>
    [HarmonyPatch(typeof(Attack), nameof(Attack.OnAttackTrigger))]
    public static class ScrollCast_OnAttackTrigger
    {
        [HarmonyPriority(Priority.Low)]
        private static void Prefix(Attack __instance, out MagicCast.Scope __state) { __state = ScrollCast_Scope.Enter(__instance); }
        [HarmonyPriority(Priority.Low)]
        private static void Finalizer(MagicCast.Scope __state) { MagicCast.Pop(__state); }
    }

    [HarmonyPatch(typeof(Attack), nameof(Attack.Update))]
    public static class ScrollCast_AttackUpdate
    {
        [HarmonyPriority(Priority.Low)]
        private static void Prefix(Attack __instance, out MagicCast.Scope __state) { __state = ScrollCast_Scope.Enter(__instance); }
        [HarmonyPriority(Priority.Low)]
        private static void Finalizer(MagicCast.Scope __state) { MagicCast.Pop(__state); }
    }

    internal static class ScrollCast_Scope
    {
        /// <summary>空のときだけ素手の杖を立てる。Magic の同じ差し込み（先に走る）が立てた仮の品は覚えない＝戻さない（MagicCast.Scope）。</summary>
        internal static MagicCast.Scope Enter(Attack attack)
        {
            if (MagicCast.ScopeWeapon != null) return default;
            ItemDrop.ItemData weapon = MagicCast.AttackWeapon.GetValue(attack) as ItemDrop.ItemData;
            if (ScrollCast.IsBare(weapon) && ReferenceEquals(MagicCast.AttackCharacter.GetValue(attack), Player.m_localPlayer))
                return MagicCast.Push(weapon);
            return default;
        }
    }

    /// <summary>杖の上乗せ: 火力の天井（Magic_Attack_ModifyDamage・Normal）の後、スキルの倍率の前に掛ける。</summary>
    [HarmonyPatch(typeof(Attack), "ModifyDamage")]
    public static class ScrollCast_ModifyDamage
    {
        [HarmonyPriority(Priority.Low)]
        private static void Prefix(Attack __instance, HitData hitData)
        {
            try
            {
                if (hitData == null || !(MagicCast.AttackCharacter.GetValue(__instance) is Player p)) return;
                ItemDrop.ItemData weapon = MagicCast.AttackWeapon.GetValue(__instance) as ItemDrop.ItemData;
                ItemDrop.ItemData ammo = MagicCast.AttackAmmo.GetValue(__instance) as ItemDrop.ItemData;
                if (weapon == null || ammo == null) return;
                float f = ScrollCast.BoostOf(weapon, ammo);
                if (f == 1f) return;
                float before = MagicSpells.DmgSum(hitData.m_damage);
                hitData.m_damage = ScrollCast.Scale(hitData.m_damage, f);
                ScrollCast.Boosted++; ScrollCast.LastBoost = f;
                if (p == Player.m_localPlayer)
                    FirstN.Log("scroll_boost", 5, $"{ScrollCastConfig.Tag} 杖の上乗せ ×{f:0.##}: {(weapon.m_dropPrefab != null ? weapon.m_dropPrefab.name : "?")}＋{(ammo.m_dropPrefab != null ? ammo.m_dropPrefab.name : "?")}・{before:0.#} → {MagicSpells.DmgSum(hitData.m_damage):0.#}（SCROLLCAST_BOOST）");
            }
            catch (Exception e) { FirstN.Log("scroll_boost_err", 3, $"{ScrollCastConfig.Tag} 杖の上乗せで落ちた（元の値で撃つ）: {e.Message}"); }
        }
    }

    /// <summary>MagicRevamp の装備の縛りを、その判定（MagicRevamp の EquipItem の前置き・UpdateEquipment の後置き）より前に Off にする。</summary>
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.EquipItem))]
    public static class ScrollCast_EquipItem
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Humanoid __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            try { ScrollCast.LiftEquipRestriction(); } catch (Exception) { }
        }
    }

    [HarmonyPatch(typeof(Humanoid), "UpdateEquipment")]
    public static class ScrollCast_UpdateEquipment
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Humanoid __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            try { ScrollCast.LiftEquipRestriction(); } catch (Exception) { }
        }
    }
}
