using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 二刀流（Balrond Dual Mastery で両手に片手武器を持つ形）の3つの直し（2026-11-14 作者）。
    ///
    /// 作者の逐語:
    ///   「二刀流のナイフの通常攻撃・福次攻撃の後隙が長すぎる！！これ、技の後隙をスタミナが続く限り回避や攻撃でキャンセルしつつ
    ///     技をつなげられるようにしたいね。ああ、二刀流系限定が良いな。そうじゃないとぶっ壊れだから。」
    ///   「二刀流で握れる武器を何でもよくしないでほしいな。例えば、ナイフ×ナイフと片手剣×片手剣だけみたいな。あと、二刀流の通常攻撃が
    ///     気軽に使うには重すぎるので、バニラの両手持ちのナイフを参考にして、技を書き換えてほしいな。スコルとハティとかを参考にして。」
    ///
    /// ① 組める組み合わせ: DualMastery の `PairedLoadout.IsSupportedWeapon`（片手武器で槍以外なら何でも）と
    ///    `CanPair`（`Allow Mixed Weapon Skills = true` なら種類が違っても組める）に後置きで条件を足す。
    ///    → 組めるのは〈片手剣×片手剣〉〈ナイフ×ナイフ〉だけ（`PairSkills`・`SameSkillOnly`）。槌などを選ぶとバニラの持ち替えになる。
    /// ② 攻撃の書き換え: DualMastery は元の武器の攻撃（ナイフなら knife_stab・剣なら swing_longsword）の動きを自前の重いクリップに差し替える。
    ///    ここでは攻撃が始まる瞬間（`Attack.Start` の前置き）に、写しの攻撃の動き・段数・動きながらの速さ・倍率を
    ///    スコルとハティ（`TemplateItem`）の攻撃に置き換える（`dual_knives0〜2`・副次は `dual_knives_secondary`）。
    ///    届く距離・高さ・角度は持っている武器のまま。片手剣の組は動きの速さ ×0.75・スタミナ ×1.5・攻撃中の移動 ×0.6（ダメージと届く距離は片手剣・速さとスタミナと移動はナイフが強い）で、
    ///    もう片方の上乗せ（DualMastery の `Primary/Secondary Extra Resource Ratio`）は `OffhandStaminaScale` 倍（既定 0）。
    ///    ダメージの当たりは DualMastery が出す（利き手＝その武器・もう片方＝DualMastery の左手の一撃）。倍率は DualWieldStats.cs が
    ///    「両手の足し算 ×0.75」に直す（2026-11-18。熟練の倍率は使わない）。
    ///    双短剣の動きは1振りに当たりが1回なので、DualMastery に「1回の当たりで両手ぶん出す」道（外部の動きの扱い）を通らせる。
    /// ④ 書き換える前の通常攻撃（DualMastery の両手の連撃）は `OriginalMoveKey`（既定 G）で出せる。違う動きなので、③の取り消しで
    ///    双短剣の通常・副次とつなげられる（同じ動きどうしは取り消せない・ふつうの連携は使える）。
    /// ③ 後隙の取り消し: 二刀流（①の組・②の攻撃）と、最初から2本1組の両手武器（スコルとハティ・`Dual…`・狂戦士の斧）の攻撃だけ、
    ///    当たりが出た後（`CancelAfterHit` 秒後から）は、攻撃中でも次の攻撃を受け付ける。
    ///    🔴 回避（前転）での取り消しは 2026-11-19 に外した（作者「キャンセルできるのはステップ統一にしましょう。そもそも、回避にはキャンセル経路を残さない。
    ///       ステップ側でキャンセル処理を出そう。」）。攻撃から抜けるのは、ステップを覚えた人のステップだけ（StepCancel.cs の①・全武器同じ）。
    ///    受け付けるのは「攻撃中か」の問い（`Player.InAttack`）に、その1回だけ false と答える形。動き出せるかとスタミナの判定は本体のまま
    ///    なので、スタミナが足りなければ取り消しも起きない。攻撃と回避のトリガーは AnyState からの遷移で、攻撃中からでも入れる
    ///    （プレイヤーの Animator を UnityPy で確かめた・2026-11-14）。
    /// </summary>
    internal static class DualWieldConfig
    {
        public const string Section = "150_DualWield";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> PairSkills;
        public static ConfigEntry<bool> SameSkillOnly;
        public static ConfigEntry<bool> RewriteAttacks;
        public static ConfigEntry<string> TemplateItem;
        public static ConfigEntry<float> OffhandStaminaScale;
        public static ConfigEntry<float> SwordAttackSpeed;
        public static ConfigEntry<float> SwordStaminaScale;
        public static ConfigEntry<float> SwordMoveScale;
        public static ConfigEntry<KeyboardShortcut> OriginalMoveKey;
        public static ConfigEntry<bool> CancelEnabled;
        public static ConfigEntry<float> CancelAfterHit;
        public static ConfigEntry<bool> CancelTwoHandedDual;
        public static ConfigEntry<string> TwoHandedDualNames;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "二刀流（Balrond Dual Mastery）の3つの直し: 組める組み合わせを絞る・攻撃をスコルとハティの動きにする・当たった後の後隙を攻撃と回避で取り消せる。");
            PairSkills = config.Bind(Section, "PairSkills", "Swords,Knives",
                "二刀流で組める武器の種類（スキルの名前をカンマ区切り）。これ以外の片手武器は左手に持てない（選ぶとバニラの持ち替え）。");
            SameSkillOnly = config.Bind(Section, "SameSkillOnly", true,
                "true なら同じ種類どうしだけ組める（片手剣×片手剣・ナイフ×ナイフ）。");
            RewriteAttacks = config.Bind(Section, "RewriteAttacks", true,
                "二刀流の通常攻撃と副次攻撃を TemplateItem の攻撃の動き・段数・速さ・倍率に置き換える。届く距離は持っている武器のまま。");
            TemplateItem = config.Bind(Section, "TemplateItem", "KnifeSkollAndHati",
                "二刀流の攻撃の手本にする武器（バニラの両手持ちのナイフ＝スコルとハティ）。");
            OffhandStaminaScale = config.Bind(Section, "OffhandStaminaScale", 0f,
                "二刀流の1振りに DualMastery が上乗せする、もう片方の武器ぶんのスタミナの倍率。0 で上乗せ無し（1振り＝ナイフはスコルとハティ・片手剣はその剣1本ぶん）。");
            SwordAttackSpeed = config.Bind(Section, "SwordAttackSpeed", 0.75f,
                "片手剣×片手剣の攻撃の動きの速さ（手本＝ナイフ×ナイフを 1）。ダメージと届く距離は片手剣、速さ・スタミナ・攻撃中の移動はナイフが強い（2026-11-14 作者）。");
            SwordStaminaScale = config.Bind(Section, "SwordStaminaScale", 1.5f,
                "片手剣×片手剣の1振りのスタミナ（手本の攻撃のスタミナに掛ける倍率。ナイフ×ナイフは 1）。");
            SwordMoveScale = config.Bind(Section, "SwordMoveScale", 0.6f,
                "片手剣×片手剣の攻撃中に動ける速さ（手本の攻撃の移動の速さに掛ける倍率。ナイフ×ナイフは 1）。");
            OriginalMoveKey = config.Bind(Section, "OriginalMoveKey", new KeyboardShortcut(KeyCode.G),
                "二刀流のとき、書き換える前の通常攻撃（DualMastery の両手の連撃）を出すキー（2026-11-14 作者「変更前の二刀流の通常攻撃を別のキーに割り当てて」）。" +
                "スタミナは DualMastery のまま（もう片方の上乗せあり）。None で無効。");
            CancelEnabled = config.Bind(Section, "CancelEnabled", true,
                "二刀流系の攻撃だけ、当たりが出た後の後隙を、次の攻撃で取り消せる（スタミナが足りる限り）。回避での取り消しは無い（攻撃から抜けるのはステップ＝StepCancel）。");
            CancelAfterHit = config.Bind(Section, "CancelAfterHit", 0f,
                "当たりが出てから取り消しを受け付けるまでの秒数。");
            CancelTwoHandedDual = config.Bind(Section, "CancelTwoHandedDual", true,
                "最初から2本1組の両手武器（TwoHandedDualNames に当たる名前か、攻撃の動きが dual で始まるもの）も後隙を取り消せる。拳（素手のスキル）は除く。");
            TwoHandedDualNames = config.Bind(Section, "TwoHandedDualNames", "Dual,KnifeSkollAndHati,AxeBerzerkr",
                "2本1組の両手武器とみなすプレハブ名の頭（カンマ区切り）。");
            DualWieldStatsConfig.Bind(config);   // 数値の足し算（DualWieldStats.cs・2026-11-18 作者）
        }

        public static bool On() => Enabled != null && Enabled.Value;
    }

    internal static class DualWield
    {
        internal const string Tag = "[DualWield]";
        internal const string DmGuid = "balrond.astafaraios.BalrondDualMastery";

        private static readonly AccessTools.FieldRef<Humanoid, Attack> FCurAttack = AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");
        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> FRight = AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_rightItem");
        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> FLeft = AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_leftItem");
        internal static readonly AccessTools.FieldRef<Player, float> FQueuedDodge = AccessTools.FieldRefAccess<Player, float>("m_queuedDodgeTimer");

        // ---- 状態（ローカルのプレイヤーだけ。攻撃を始めるのも当たりを出すのも持ち主の端末） ----
        internal static bool InStart;          // Humanoid.StartAttack の中
        internal static bool StartSecondary;   // その StartAttack が副次か
        internal static bool RewroteThisStart; // この StartAttack で Attack.Start を書き換えた
        internal static bool CancelThisStart;
        internal static bool ForceOriginal;    // この StartAttack は書き換える前の通常攻撃（OriginalMoveKey）
        private static float _origQueue;       // OriginalMoveKey の先行入力（バニラの攻撃と同じ 0.5 秒）
        internal static bool RewroteSword;     // この StartAttack で書き換えたのが片手剣の組
        internal static bool CurSword;         // 今の攻撃は片手剣の組の書き換え（動きを遅くする）
        internal static float EventSpeed = 1f; // クリップの Speed の合図の値（片手剣の倍率を掛ける前）  // この StartAttack は後隙の取り消し
        internal static bool Bypass;           // Player.InAttack に false と答える
        internal static bool InTrigger;        // 書き換えた攻撃の OnAttackTrigger の中
        internal static Attack Cur;            // 今の二刀流系の攻撃
        internal static bool CurRewritten;
        internal static bool CurCancelable;
        internal static float HitAt = -1f;
        private static float _nextLeftCheck;

        // ---- 設定の読みほぐし ----
        private static string _skillsRaw;
        private static readonly HashSet<Skills.SkillType> _skills = new HashSet<Skills.SkillType>();
        private static string _namesRaw;
        private static string[] _names = new string[0];

        internal static Player Local(object o)
        {
            Player p = o as Player;
            return p != null && p == Player.m_localPlayer ? p : null;
        }

        internal static bool SkillAllowed(ItemDrop.ItemData item)
        {
            if (item?.m_shared == null) return false;
            string raw = DualWieldConfig.PairSkills.Value ?? "";
            if (raw != _skillsRaw)
            {
                _skillsRaw = raw;
                _skills.Clear();
                foreach (string s in raw.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
                    if (Enum.TryParse(s.Trim(), true, out Skills.SkillType t)) _skills.Add(t);
            }
            return _skills.Contains(item.m_shared.m_skillType);
        }

        internal static bool PairAllowed(ItemDrop.ItemData main, ItemDrop.ItemData off)
        {
            if (main?.m_shared == null || off?.m_shared == null || main == off) return false;
            if (main.m_shared.m_itemType != ItemDrop.ItemData.ItemType.OneHandedWeapon || off.m_shared.m_itemType != ItemDrop.ItemData.ItemType.OneHandedWeapon) return false;
            if (!SkillAllowed(main) || !SkillAllowed(off)) return false;
            return !DualWieldConfig.SameSkillOnly.Value || main.m_shared.m_skillType == off.m_shared.m_skillType;
        }

        internal static bool IsPair(Humanoid h) => h != null && DmPatches.DmLoaded && PairAllowed(FRight(h), FLeft(h));

        internal static bool IsTwoHandedDual(ItemDrop.ItemData w)
        {
            if (w?.m_shared == null || !DualWieldConfig.CancelTwoHandedDual.Value) return false;
            if (w.m_shared.m_itemType != ItemDrop.ItemData.ItemType.TwoHandedWeapon) return false;
            if (w.m_shared.m_skillType == Skills.SkillType.Unarmed) return false;
            string anim = w.m_shared.m_attack?.m_attackAnimation ?? "";
            if (anim.StartsWith("dual", StringComparison.OrdinalIgnoreCase)) return true;
            string raw = DualWieldConfig.TwoHandedDualNames.Value ?? "";
            if (raw != _namesRaw)
            {
                _namesRaw = raw;
                _names = raw.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries);
            }
            string name = w.m_dropPrefab != null ? w.m_dropPrefab.name : "";
            foreach (string n in _names)
                if (name.StartsWith(n.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        internal static Attack Template(bool secondary)
        {
            if (ObjectDB.instance == null) return null;
            GameObject go = ObjectDB.instance.GetItemPrefab(DualWieldConfig.TemplateItem.Value ?? "");
            ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
            ItemDrop.ItemData.SharedData s = d?.m_itemData?.m_shared;
            if (s == null) return null;
            Attack a = secondary ? s.m_secondaryAttack : s.m_attack;
            return a != null && !string.IsNullOrEmpty(a.m_attackAnimation) ? a : null;
        }

        /// <summary>②: 写しの攻撃（Humanoid.StartAttack が Clone したもの）の動きを手本に置き換える。</summary>
        internal static void Rewrite(Attack a, ItemDrop.ItemData weapon, bool secondary)
        {
            Attack t = Template(secondary);
            if (t == null)
            {
                FirstN.Log("dw_tpl", 2, $"{Tag} 手本 {DualWieldConfig.TemplateItem.Value} の{(secondary ? "副次" : "通常")}攻撃が見つからない。二刀流の攻撃は DualMastery のまま");
                return;
            }
            string before = a.m_attackAnimation;
            float stamBefore = a.m_attackStamina;
            a.m_attackAnimation = t.m_attackAnimation;
            a.m_attackRandomAnimations = t.m_attackRandomAnimations;
            a.m_attackChainLevels = t.m_attackChainLevels;
            a.m_loopingAttack = false;
            a.m_attackType = t.m_attackType;
            a.m_speedFactor = t.m_speedFactor;
            a.m_speedFactorRotation = t.m_speedFactorRotation;
            a.m_damageMultiplier = t.m_damageMultiplier;
            a.m_forceMultiplier = t.m_forceMultiplier;
            a.m_staggerMultiplier = t.m_staggerMultiplier;
            a.m_lastChainDamageMultiplier = t.m_lastChainDamageMultiplier;
            a.m_attackStartNoise = t.m_attackStartNoise;
            a.m_attackStamina = t.m_attackStamina;
            bool sword = weapon.m_shared.m_skillType == Skills.SkillType.Swords;
            if (sword)
            {
                a.m_attackStamina *= Mathf.Max(0f, DualWieldConfig.SwordStaminaScale.Value);
                a.m_speedFactor *= Mathf.Max(0f, DualWieldConfig.SwordMoveScale.Value);
                a.m_speedFactorRotation *= Mathf.Max(0f, DualWieldConfig.SwordMoveScale.Value);
            }
            RewroteThisStart = true;
            RewroteSword = sword;
            FirstN.Log(secondary ? "dw_rw2" : "dw_rw1", 1,
                $"{Tag} 二刀流の{(secondary ? "副次" : "通常")}攻撃を書き換えた: {weapon.m_shared.m_name} {before}→{a.m_attackAnimation} 段 {a.m_attackChainLevels}・" +
                $"スタミナ {stamBefore:0.#}→{a.m_attackStamina:0.#}（手本 {t.m_attackStamina:0.#}）・移動 {a.m_speedFactor:0.##}・速さ ×{(sword ? DualWieldConfig.SwordAttackSpeed.Value : 1f):0.##}・倍率 ×{a.m_damageMultiplier:0.##}・最後の段 ×{a.m_lastChainDamageMultiplier:0.##}・届く {a.m_attackRange:0.##}m");
        }

        /// <summary>③: 今の攻撃の後隙を取り消してよいか。</summary>
        internal static bool CanCancel(Player p)
        {
            if (!DualWieldConfig.On() || !DualWieldConfig.CancelEnabled.Value) return false;
            Attack cur = FCurAttack(p);
            if (cur == null || cur != Cur || !CurCancelable || HitAt < 0f || cur.IsDone()) return false;
            return Time.time - HitAt >= Mathf.Max(0f, DualWieldConfig.CancelAfterHit.Value);
        }

        /// <summary>取り消しの先が今と同じ動きか（通常→通常・副次→副次は取り消せない。2026-11-14 作者「おなじモーションからおなじモーションにつなぐようにはできないようにしてほしい」）。
        /// 段のある通常攻撃は動きの名前（dual_knives）が同じなので、取り消しでは段を進めない。ふつうの連携（Chain の合図の後）は本体のまま。</summary>
        internal static bool SameMotion(Player p, bool secondary)
        {
            Attack cur = FCurAttack(p);
            ItemDrop.ItemData w = p.GetCurrentWeapon();
            if (cur == null || w?.m_shared == null) return false;
            Attack next = null;
            if (ForceOriginal) next = w.m_shared.m_attack;
            else if (DualWieldConfig.RewriteAttacks.Value && IsPair(p)) next = Template(secondary);
            if (next == null) next = secondary ? w.m_shared.m_secondaryAttack : w.m_shared.m_attack;
            return next != null && string.Equals(next.m_attackAnimation, cur.m_attackAnimation, StringComparison.Ordinal);
        }

        /// <summary>書き換える前の通常攻撃（DualMastery の動き）を OriginalMoveKey で出す。Player.Update から毎フレーム。</summary>
        internal static void TickOriginalMove(Player p)
        {
            if (!DualWieldConfig.On() || DualWieldConfig.OriginalMoveKey.Value.MainKey == KeyCode.None) return;
            if (DualWieldConfig.OriginalMoveKey.Value.IsDown() && !UiOpen(p)) _origQueue = 0.5f;
            if (_origQueue <= 0f) return;
            _origQueue -= Time.deltaTime;
            if (p.IsDead() || UiOpen(p) || !IsPair(p)) { _origQueue = 0f; return; }
            ForceOriginal = true;
            bool ok;
            try { ok = p.StartAttack(null, false); }
            finally { ForceOriginal = false; }
            if (ok)
            {
                _origQueue = 0f;
                FirstN.Log("dw_orig", 2, $"{Tag} 書き換える前の二刀流の通常攻撃を出した（{FCurAttack(p)?.m_attackAnimation}）");
            }
        }

        private static bool UiOpen(Player p) =>
            InventoryGui.IsVisible() || p.InPlaceMode() || Hud.IsPieceSelectionVisible() || Minimap.IsOpen() || Menu.IsVisible()
            || TextInput.IsVisible() || StoreGui.IsVisible() || Console.IsVisible() || (Chat.instance != null && Chat.instance.HasFocus());

        internal static void AfterStart(Player p, bool started)
        {
            if (!started) return;
            Attack cur = FCurAttack(p);
            Cur = cur;
            CurRewritten = RewroteThisStart;
            CurSword = RewroteThisStart && RewroteSword;
            EventSpeed = 1f;
            CurCancelable = RewroteThisStart || IsPair(p) || IsTwoHandedDual(p.GetCurrentWeapon());
            HitAt = -1f;
            if (CancelThisStart)
                FirstN.Log("dw_cancel_atk", 3, $"{Tag} 後隙を攻撃で取り消した（{cur?.m_attackAnimation}）");
        }

        /// <summary>片手剣の組の書き換えた攻撃の間だけ、アニメーターの速さに倍率を掛ける（バニラは攻撃中でないときに 1 へ戻す）。</summary>
        internal static void ApplySwordSpeed(Humanoid h, Animator an)
        {
            if (!CurSword || Cur == null || an == null || FCurAttack(h) != Cur || Cur.IsDone()) return;
            if (an.speed < 0.01f) return;   // 当たりの止め（FreezeFrame）の最中
            float want = EventSpeed * Mathf.Clamp(DualWieldConfig.SwordAttackSpeed.Value, 0.1f, 3f);
            if (!Mathf.Approximately(an.speed, want)) an.speed = want;
        }

        internal static bool OriginalChainReady(Player p)
        {
            Attack cur = FCurAttack(p);
            ItemDrop.ItemData w = p.GetCurrentWeapon();
            return cur != null && w?.m_shared?.m_attack != null && !cur.IsDone()
                && string.Equals(cur.m_attackAnimation, w.m_shared.m_attack.m_attackAnimation, StringComparison.Ordinal)
                && cur.CanStartChainAttack();
        }

        internal static bool CurIsRewritten(Humanoid h) => CurRewritten && Cur != null && FCurAttack(h) == Cur;

        internal static void OnHit(Humanoid h)
        {
            if (Cur != null && FCurAttack(h) == Cur && CurCancelable && HitAt < 0f) HitAt = Time.time;
        }

        /// <summary>①の取りこぼし: 前の組み合わせ（ナイフ×槌など）のまま左手に武器が残っていたら外す。</summary>
        internal static void CheckLeftHand(Player p)
        {
            if (Time.time < _nextLeftCheck) return;
            _nextLeftCheck = Time.time + 0.5f;
            if (!DmPatches.DmLoaded || p.InAttack() || p.IsDead()) return;
            ItemDrop.ItemData left = FLeft(p);
            if (left?.m_shared == null || left.m_shared.m_itemType != ItemDrop.ItemData.ItemType.OneHandedWeapon) return;
            if (FRight(p) == null || PairAllowed(FRight(p), left)) return;   // 右手が空なら DualMastery が左を右へ移す
            p.UnequipItem(left, false);
            FirstN.Log("dw_left", 3, $"{Tag} 二刀流で組めない左手の武器を外した: {left.m_shared.m_name}（右手 {FRight(p)?.m_shared?.m_name ?? "なし"}）");
        }
    }

    // =====================================================================
    // バニラへの当て先（PatchAll）
    // =====================================================================

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.StartAttack))]
    internal static class DualWield_StartAttack
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Humanoid __instance, bool secondaryAttack)
        {
            Player p = DualWield.Local(__instance);
            if (p == null || !DualWieldConfig.On()) return;
            DualWield.InStart = true;
            DualWield.StartSecondary = secondaryAttack;
            DualWield.RewroteThisStart = false;
            DualWield.CancelThisStart = false;
            if (DualWield.CanCancel(p) && p.InAttack() && !DualWield.SameMotion(p, secondaryAttack))
            {
                DualWield.CancelThisStart = true;
                DualWield.Bypass = true;
            }
            else if (DualWield.ForceOriginal && DualWield.OriginalChainReady(p))
            {
                DualWield.Bypass = true;   // 元の動きどうしのふつうの連携（Chain の合図の後）。キーはバニラの先行入力を通らないので、ここで通す
            }
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Humanoid __instance, bool __result)
        {
            Player p = DualWield.Local(__instance);
            if (p == null || !DualWield.InStart) return;
            try { DualWield.AfterStart(p, __result); }
            catch (Exception e) { FirstN.Log("dw_after", 3, $"{DualWield.Tag} 攻撃の後処理で落ちた: {e.Message}"); }
        }

        private static Exception Finalizer(Exception __exception)
        {
            DualWield.InStart = false;
            DualWield.Bypass = false;
            DualWield.RewroteThisStart = false;
            DualWield.CancelThisStart = false;
            DualWield.RewroteSword = false;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(Attack), nameof(Attack.Start))]
    internal static class DualWield_AttackStart
    {
        private static void Prefix(Attack __instance, Humanoid character, ItemDrop.ItemData weapon)
        {
            try
            {
                if (!DualWield.InStart || DualWield.ForceOriginal || !DualWieldConfig.On() || !DualWieldConfig.RewriteAttacks.Value) return;
                Player p = DualWield.Local(character);
                if (p == null || weapon == null || weapon != p.RightItem || !DualWield.IsPair(p)) return;
                DualWield.Rewrite(__instance, weapon, DualWield.StartSecondary);
            }
            catch (Exception e) { FirstN.Log("dw_rw_err", 3, $"{DualWield.Tag} 攻撃の書き換えで落ちた（DualMastery のまま）: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(CharacterAnimEvent))]
    internal static class DualWield_AnimSpeed
    {
        private static readonly AccessTools.FieldRef<CharacterAnimEvent, Character> FChar = AccessTools.FieldRefAccess<CharacterAnimEvent, Character>("m_character");
        private static readonly AccessTools.FieldRef<CharacterAnimEvent, Animator> FAnim = AccessTools.FieldRefAccess<CharacterAnimEvent, Animator>("m_animator");

        [HarmonyPatch(nameof(CharacterAnimEvent.Speed)), HarmonyPostfix]
        private static void SpeedPost(CharacterAnimEvent __instance, float speedScale)
        {
            Humanoid h = FChar(__instance) as Humanoid;
            if (DualWield.Local(h) == null || !DualWield.CurSword) return;
            DualWield.EventSpeed = speedScale;
            DualWield.ApplySwordSpeed(h, FAnim(__instance));
        }

        [HarmonyPatch(nameof(CharacterAnimEvent.CustomFixedUpdate)), HarmonyPostfix]
        private static void FixedPost(CharacterAnimEvent __instance)
        {
            if (!DualWield.CurSword) return;
            Humanoid h = FChar(__instance) as Humanoid;
            if (DualWield.Local(h) == null) return;
            DualWield.ApplySwordSpeed(h, FAnim(__instance));
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    internal static class DualWield_PlayerUpdate
    {
        private static void Postfix(Player __instance)
        {
            if (DualWield.Local(__instance) == null) return;
            try { DualWield.TickOriginalMove(__instance); }
            catch (Exception e) { FirstN.Log("dw_orig_err", 3, $"{DualWield.Tag} 元の通常攻撃のキーで落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.InAttack))]
    internal static class DualWield_InAttack
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Player __instance, ref bool __result)
        {
            if (!DualWield.Bypass || __instance != Player.m_localPlayer) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.OnAttackTrigger))]
    internal static class DualWield_OnAttackTrigger
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Humanoid __instance)
        {
            if (DualWield.Local(__instance) != null && DualWield.CurIsRewritten(__instance)) DualWield.InTrigger = true;
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Humanoid __instance)
        {
            if (DualWield.Local(__instance) != null) DualWield.OnHit(__instance);
        }

        private static Exception Finalizer(Exception __exception)
        {
            DualWield.InTrigger = false;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(Player), "UpdateDodge")]
    internal static class DualWield_UpdateDodge
    {
        // 2026-11-19: 回避（前転）で後隙を取り消す道は外した（作者「回避にはキャンセル経路を残さない」）。
        //   攻撃から抜けるのはステップだけ（StepCancel_UpdateDodge が Priority.First で先に見る）。ここは DualMastery の当て先の用意だけ残す。
        private static void Prefix(Player __instance, out bool __state)
        {
            __state = false;
            if (DualWield.Local(__instance) == null || !DualWieldConfig.On()) return;
            DmPatches.Ensure();
        }

        private static void Postfix(Player __instance, bool __state)
        {
            DualWield.Bypass = false;
            if (DualWield.Local(__instance) == null || !DualWieldConfig.On()) return;
            try
            {
                if (__state && DualWield.FQueuedDodge(__instance) == 0f)
                {
                    DualWield.HitAt = -1f;   // 1回の当たりで取り消せるのは1回
                    FirstN.Log("dw_cancel_dodge", 3, $"{DualWield.Tag} 後隙を回避で取り消した");
                }
                DualWield.CheckLeftHand(__instance);
            }
            catch (Exception e) { FirstN.Log("dw_dodge_err", 3, $"{DualWield.Tag} 回避の後処理で落ちた: {e.Message}"); }
        }

        private static Exception Finalizer(Exception __exception)
        {
            DualWield.Bypass = false;
            return __exception;
        }
    }

    // =====================================================================
    // DualMastery への当て先（その mod のアセンブリが読まれた後に手で当てる）
    // =====================================================================

    [HarmonyPatch(typeof(FejdStartup), "Awake")]
    internal static class DmPatches
    {
        [NoCarry] private static bool _tried;
        internal static bool DmLoaded;

        [HarmonyPriority(Priority.Last)]
        private static void Postfix() => Ensure();

        private static Type DmType(string fullName)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                if (a.GetName().Name == "BalrondDualMastery") return a.GetType(fullName, false);
            return null;
        }

        internal static void Ensure()
        {
            if (_tried) return;
            _tried = true;
            try
            {
                if (!DualWieldConfig.On()) { Plugin.Log.LogInfo($"{DualWield.Tag} 設定で無効（{DualWieldConfig.Section}.Enabled = false）"); return; }
                Type loadout = DmType("Balrond.DualMastery.Core.PairedLoadout");
                if (loadout == null) { Plugin.Log.LogInfo($"{DualWield.Tag} DualMastery が無いので何もしない"); return; }
                DmLoaded = true;
                Harmony h = Plugin.HarmonyInstance;
                int ok = 0, all = 0;
                ok += P(h, loadout, "IsSupportedWeapon", nameof(IsSupportedPost), ref all);
                ok += P(h, loadout, "CanPair", nameof(CanPairPost), ref all);
                ok += P(h, DmType("Balrond.DualMastery.Compatibility.ExternalAnimationCompatibility"), "PreserveExternalPrimaryAttackSemantics", nameof(PreservePost), ref all);
                ok += P(h, DmType("Balrond.DualMastery.Core.CombatPolicy"), "ExtraResourceFactor", nameof(ExtraResourcePost), ref all);
                Plugin.Log.LogInfo($"{DualWield.Tag} DualMastery に当てた {ok}/{all}: 組める={DualWieldConfig.PairSkills.Value}・同じ種類だけ={DualWieldConfig.SameSkillOnly.Value}・" +
                    $"攻撃の書き換え={DualWieldConfig.RewriteAttacks.Value}（手本 {DualWieldConfig.TemplateItem.Value}）・上乗せのスタミナ ×{DualWieldConfig.OffhandStaminaScale.Value:0.##}・" +
                    $"後隙の取り消し={DualWieldConfig.CancelEnabled.Value}（当たりから {DualWieldConfig.CancelAfterHit.Value:0.##}s・両手の二刀も={DualWieldConfig.CancelTwoHandedDual.Value}）");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{DualWield.Tag} DualMastery に当てられなかった: {e.GetType().Name}: {e.Message}"); }
        }

        private static int P(Harmony h, Type t, string method, string post, ref int all)
        {
            all++;
            MethodInfo target = t == null ? null : AccessTools.Method(t, method);
            if (target == null) { Plugin.Log.LogWarning($"{DualWield.Tag} 当て先が見つからない: {t?.Name ?? "?"}.{method}（DualMastery の版が変わった？）"); return 0; }
            h.Patch(target, postfix: new HarmonyMethod(typeof(DmPatches), post));
            return 1;
        }

        private static void IsSupportedPost(ItemDrop.ItemData item, ref bool __result)
        {
            if (__result && DualWieldConfig.On()) __result = DualWield.SkillAllowed(item);
        }

        private static void CanPairPost(ItemDrop.ItemData main, ItemDrop.ItemData off, ref bool __result)
        {
            if (__result && DualWieldConfig.On()) __result = DualWield.PairAllowed(main, off);
        }

        private static void PreservePost(Player player, ref bool __result)
        {
            if (!__result && DualWield.InTrigger && player != null && player == Player.m_localPlayer) __result = true;
        }

        private static void ExtraResourcePost(Player player, ref float __result)
        {
            if (DualWield.InStart && DualWield.ForceOriginal) return;   // 書き換える前の通常攻撃は DualMastery のスタミナのまま
            if (DualWieldConfig.On() && DualWieldConfig.RewriteAttacks.Value && DualWield.IsPair(player))
                __result *= Mathf.Max(0f, DualWieldConfig.OffhandStaminaScale.Value);
        }
    }
}
