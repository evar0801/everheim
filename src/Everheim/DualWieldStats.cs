using System;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 二刀流の数値を「両手を足し合わせる」形にする（2026-11-18 作者）。
    ///
    /// 作者の逐語:
    ///   「task4.二刀流は、両方の効果を丸々足して、攻撃力はその数値から-25%下げ、ブロック力も加算でパリィ倍率は数値の高い方を採用。エンチャントの効果も共有。
    ///     ただし、二刀流にするとぱりぃはんていがバックラー系統より狭くなるようにしたい。難しいけど強いを実現可能。ナイフの場合はもっと狭くしたい。」
    ///
    /// ① 攻撃力: 1振りの当たりは今までどおり2回（右手の当たり＋DualMastery の左手の当たり）。手触り（当たりの数・のけぞり・音）を変えないため1撃にはまとめない。
    ///    右手の当たり＝右手の武器のダメージ × その技の倍率 × DamageScale（既定 0.75）。
    ///    左手の当たり＝左手の武器のダメージ × 右手と同じ技の倍率（最後の段の上乗せも同じ）× DamageScale。
    ///    → 2回の合計が「両手のダメージを種類ごとに足して ×0.75」になる。DualMastery の熟練の係数（0.41〜0.65）は使わない。
    ///    左手の当たりの押す力・よろめきの倍率も右手の技と同じにする（DualMastery の熟練の係数を使わない）。
    /// ② エンチャントの共有: EpicLoot は武器の効果を数えるとき、もう片方の手の武器の効果を引いている（MagicEffectsHelper.GetIgnoreWeapon）。
    ///    二刀流の組のときはそれを止める → 右手の当たりにも左手の当たりにも、両手の武器の効果が全部乗る。
    ///    EpicLoot は「魔法の品でない武器」のダメージには効果を足さない（ModifyDamage.ApplyMagicDamageModifiers の `if (!item.IsMagic())`）ので、
    ///    片方だけ魔法の品のときは、魔法でない方の当たりの効果の数え先をもう片方の武器にする。
    ///    装備しているだけで効く効果（移動・スタミナなど）は、もともと両手とも数えている（PlayerExtensions.GetMagicEquipment＝装備中の全部）。
    /// ③ ブロック: 受けた瞬間（Humanoid.BlockAttack の間だけ）、パリィ倍率の高い方の武器を受けに使う（右手の方が高ければ両手を入れ替えて、終わったら戻す）。
    ///    受けの値は両手の足し算（ItemData.GetBaseBlockPower の後置き。EpicLoot の受けの上乗せより先に足すので、上乗せは合計に掛かる）。
    /// ④ パリィの受付時間: Shields.ParryWindow（BlockAttack の 0.25 を置き換えた関数）の後置きで、二刀流なら片手剣の組 SwordParryWindow・ナイフの組 KnifeParryWindow。
    ///    比べる相手: バニラは全部 0.25 秒、Everheim の小盾（パリィ ×2.5 の盾）は 0.15 秒、ふつうの盾は 0.25 秒。
    /// </summary>
    internal static class DualWieldStatsConfig
    {
        public static ConfigEntry<bool> SumStats;
        public static ConfigEntry<float> DamageScale;
        public static ConfigEntry<float> KnifeDamageScale;
        public static ConfigEntry<float> BuiltInBackstab;
        public static ConfigEntry<bool> SharedEnchants;
        public static ConfigEntry<bool> SumBlock;
        public static ConfigEntry<float> SwordParryWindow;
        public static ConfigEntry<float> KnifeParryWindow;

        public static void Bind(ConfigFile config)
        {
            string s = DualWieldConfig.Section;
            SumStats = config.Bind(s, "SumStats", true,
                "二刀流の数値を両手の足し算にする（攻撃力は合計に DamageScale を掛ける・受けは足し算・パリィ倍率は高い方・受付時間は下の値）。false なら DualMastery のまま（左手の一撃は熟練の係数 0.41〜0.65 倍）。");
            DamageScale = config.Bind(s, "DamageScale", 0.75f,
                new ConfigDescription("二刀流の攻撃力の倍率。両手の武器のダメージを足した合計に掛ける（0.75 で −25%）。", new AcceptableValueRange<float>(0f, 2f)));
            // 2026-11-21 作者「二刀流システムを使ってナイフを二本持つのと、最初から二本用意されている武器その二つの性能差を整えながら、特殊効果の差を持たせたい。」
            //   同じ段で比べると、ナイフ2本（足し算 ×0.75）は二本一組のナイフの約1.5倍（沼: 鉄のナイフ 44×2×0.75＝66 と 鉄の双短剣 44・gear_stats_1.0.md）。
            //   ナイフ2本は ×0.5 で二本一組と同じにし、持ち味を分ける: ナイフ2本＝エンチャント2本ぶん・1振りに当たり2回／二本一組＝背後の一撃が強い・パリィはバニラの広さ。
            KnifeDamageScale = config.Bind(s, "KnifeDamageScale", 0.5f,
                new ConfigDescription("ナイフ×ナイフの攻撃力の倍率（両手の合計に掛ける）。0.5 で同じ段の二本一組のナイフと同じ。片手剣の組は DamageScale。", new AcceptableValueRange<float>(0f, 2f)));
            BuiltInBackstab = config.Bind(s, "BuiltInDualBackstab", 1.5f,
                new ConfigDescription("最初から二本一組のナイフ（双短剣・スコルとハティ）の背後の一撃の倍率に掛ける値（バニラ ×6 → 1.5 で ×9）。", new AcceptableValueRange<float>(1f, 3f)));
            SharedEnchants = config.Bind(s, "SharedEnchants", true,
                "二刀流のとき、両手の武器のエンチャント（EpicLoot の魔法の効果）を両方の当たりに乗せる。false なら EpicLoot のまま（それぞれの手の当たりに、その手の武器の効果だけ）。");
            SumBlock = config.Bind(s, "SumBlock", true,
                "二刀流で受けたとき、受けの値を両手の足し算にし、パリィ倍率は高い方の武器を使う。");
            SwordParryWindow = config.Bind(s, "SwordParryWindow", 0.12f,
                new ConfigDescription("片手剣×片手剣のパリィの受付時間（秒）。バニラは 0.25、Everheim の小盾は 0.15。", new AcceptableValueRange<float>(0.02f, 0.5f)));
            KnifeParryWindow = config.Bind(s, "KnifeParryWindow", 0.09f,
                new ConfigDescription("ナイフ×ナイフのパリィの受付時間（秒）。片手剣の組より短く。", new AcceptableValueRange<float>(0.02f, 0.5f)));

            ServerConfig.Register("dwSum", () => SumStats.Value ? "1" : "0");
            ServerConfig.Register("dwDmg", () => ServerConfig.Num(DamageScale.Value));
            ServerConfig.Register("dwDmgK", () => ServerConfig.Num(KnifeDamageScale.Value));
            ServerConfig.Register("dwBsK", () => ServerConfig.Num(BuiltInBackstab.Value));
            ServerConfig.Register("dwEnc", () => SharedEnchants.Value ? "1" : "0");
            ServerConfig.Register("dwBlk", () => SumBlock.Value ? "1" : "0");
            ServerConfig.Register("dwPwS", () => ServerConfig.Num(SwordParryWindow.Value));
            ServerConfig.Register("dwPwK", () => ServerConfig.Num(KnifeParryWindow.Value));
        }
    }

    internal static class DualWieldStats
    {
        internal const string Tag = "[DualWield/足し算]";

        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> FRight = AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_rightItem");
        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> FLeft = AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_leftItem");
        internal static readonly AccessTools.FieldRef<Attack, int> FChainLevel = AccessTools.FieldRefAccess<Attack, int>("m_currentAttackCainLevel");

        // 実効値（サーバーの値があればそれ、無ければ手元の cfg）
        private static bool Sum => DualWieldConfig.On() && ServerConfig.GetString("dwSum", DualWieldStatsConfig.SumStats.Value ? "1" : "0") == "1";
        internal static float DamageScale => Mathf.Clamp(ServerConfig.GetFloat("dwDmg", DualWieldStatsConfig.DamageScale.Value), 0f, 2f);
        internal static float KnifeScale => Mathf.Clamp(ServerConfig.GetFloat("dwDmgK", DualWieldStatsConfig.KnifeDamageScale.Value), 0f, 2f);
        internal static float BuiltInBackstab => Mathf.Clamp(ServerConfig.GetFloat("dwBsK", DualWieldStatsConfig.BuiltInBackstab.Value), 1f, 3f);
        internal static float ScaleFor(ItemDrop.ItemData w) => w?.m_shared != null && w.m_shared.m_skillType == Skills.SkillType.Knives ? KnifeScale : DamageScale;
        private static bool Shared => Sum && ServerConfig.GetString("dwEnc", DualWieldStatsConfig.SharedEnchants.Value ? "1" : "0") == "1";
        private static bool Block => Sum && ServerConfig.GetString("dwBlk", DualWieldStatsConfig.SumBlock.Value ? "1" : "0") == "1";
        private static float SwordWin => Mathf.Clamp(ServerConfig.GetFloat("dwPwS", DualWieldStatsConfig.SwordParryWindow.Value), 0.02f, 0.5f);
        private static float KnifeWin => Mathf.Clamp(ServerConfig.GetFloat("dwPwK", DualWieldStatsConfig.KnifeParryWindow.Value), 0.02f, 0.5f);

        internal static bool PairOf(Humanoid h) => Sum && h is Player && DualWield.IsPair(h);
        private static bool LocalPair(Player p) => p != null && p == Player.m_localPlayer && PairOf(p);

        // ---- ① 攻撃力 ----

        /// <summary>DualMastery の左手の一撃（OffhandAttackEngine.Execute）の中だけ立つ。その一撃の元になった右手の攻撃。</summary>
        internal static Attack OffSource;

        internal static void ScaleMain(Attack a, ItemDrop.ItemData weapon)
        {
            float before = a.m_damageMultiplier;
            float k = ScaleFor(weapon);
            a.m_damageMultiplier *= k;
            FirstN.Log("dws_main", 2, $"{Tag} 右手の当たりの倍率 {before:0.##}→{a.m_damageMultiplier:0.##}（×{k:0.##}・{weapon.m_shared.m_name}・{a.m_attackAnimation}）");
        }

        /// <summary>左手の当たりの倍率を、右手の技と同じにする（右手の倍率には DamageScale が掛かり済み）。</summary>
        internal static void MatchOffhand(Attack off, Attack src, ItemDrop.ItemData weapon)
        {
            float before = off.m_damageMultiplier;
            float mult = src.m_damageMultiplier;
            int level = FChainLevel(src);
            if (src.m_attackChainLevels > 1 && level == src.m_attackChainLevels - 1 && src.m_lastChainDamageMultiplier > 1f)
                mult *= src.m_lastChainDamageMultiplier;   // 左手の当たりは段を持たない（StartWithoutAnimation）ので、最後の段の上乗せをここで掛ける
            off.m_damageMultiplier = mult;
            off.m_forceMultiplier = src.m_forceMultiplier;
            off.m_staggerMultiplier = src.m_staggerMultiplier;
            FirstN.Log("dws_off", 3, $"{Tag} 左手の当たりの倍率 {before:0.###}→{mult:0.###}（右手の技 {src.m_attackAnimation} 段 {level + 1}/{Mathf.Max(1, src.m_attackChainLevels)}・{weapon?.m_shared?.m_name}）");
        }

        // ---- ③ ブロック ----

        [ThreadStatic] internal static Humanoid BlockCtx;
        [ThreadStatic] internal static ItemDrop.ItemData BlockPartner;
        [ThreadStatic] internal static bool Swapped;
        [ThreadStatic] private static bool _adding;

        internal static void BeginBlock(Humanoid h)
        {
            BlockCtx = null; BlockPartner = null; Swapped = false;
            if (!Block || !PairOf(h)) return;
            ItemDrop.ItemData r = FRight(h), l = FLeft(h);
            if (r.m_shared.m_timedBlockBonus > l.m_shared.m_timedBlockBonus)
            {
                FRight(h) = l;
                FLeft(h) = r;   // バニラの受け（GetCurrentBlocker）は左手を見るので、パリィ倍率の高い右手を左へ
                Swapped = true;
            }
            BlockCtx = h;
            BlockPartner = FRight(h);
        }

        internal static void EndBlock()
        {
            Humanoid h = BlockCtx;
            if (h != null && Swapped)
            {
                ItemDrop.ItemData r = FRight(h), l = FLeft(h);
                FRight(h) = l;
                FLeft(h) = r;
            }
            BlockCtx = null; BlockPartner = null; Swapped = false;
        }

        internal static void AddPartnerBlock(ItemDrop.ItemData item, ref float result)
        {
            Humanoid h = BlockCtx;
            if (h == null || _adding || BlockPartner == null || item != FLeft(h)) return;
            _adding = true;
            try
            {
                float add = BlockPartner.GetBaseBlockPower(BlockPartner.m_quality);
                FirstN.Log("dws_block", 3, $"{Tag} 受けの値 {result:0.#}＋{add:0.#}＝{result + add:0.#}（受け {item.m_shared.m_name} パリィ ×{item.m_shared.m_timedBlockBonus:0.##}・もう片方 {BlockPartner.m_shared.m_name}）");
                result += add;
            }
            finally { _adding = false; }
        }

        // ---- ④ パリィの受付時間 ----

        internal static void ParryWindow(Humanoid h, ref float result)
        {
            if (!PairOf(h)) return;
            ItemDrop.ItemData r = FRight(h);
            result = r.m_shared.m_skillType == Skills.SkillType.Knives ? KnifeWin : SwordWin;
        }

        // ---- ② エンチャントの共有（EpicLoot） ----

        private static MethodInfo _isMagic;

        internal static bool IsMagic(ItemDrop.ItemData item)
        {
            try { return item != null && _isMagic != null && (bool)_isMagic.Invoke(null, new object[] { item }); }
            catch { return false; }
        }

        internal static ItemDrop.ItemData Partner(Player p, ItemDrop.ItemData item)
        {
            ItemDrop.ItemData r = FRight(p), l = FLeft(p);
            if (item == r) return l;
            if (item == l) return r;
            return null;
        }

        // ---- 後から読まれる mod への当て込み（DualMastery・EpicLoot） ----

        [NoCarry] private static bool _tried;

        internal static void Ensure()
        {
            if (_tried) return;
            _tried = true;
            try
            {
                if (!DualWieldConfig.On()) return;
                Harmony h = Plugin.HarmonyInstance;
                int ok = 0, all = 0;
                ok += P(h, "Balrond.DualMastery.Core.OffhandAttackEngine", "Execute", nameof(ExecutePre), null, nameof(ExecuteFin), ref all);
                Type el = AccessTools.TypeByName("EpicLoot.ItemDataExtensions");
                _isMagic = el == null ? null : AccessTools.Method(el, "IsMagic", new[] { typeof(ItemDrop.ItemData) });
                if (_isMagic != null)
                {
                    ok += P(h, "EpicLoot.src.Magic.MagicItemEffects.Helpers.MagicEffectsHelper", "GetIgnoreWeapon", null, nameof(IgnorePost), null, ref all);
                    ok += P(h, "EpicLoot.MagicItemEffects.ModifyDamage", "ApplyMagicDamageModifiers", nameof(ApplyMagicPre), null, null, ref all);
                }
                else Plugin.Log.LogInfo($"{Tag} EpicLoot が無いので、エンチャントの共有は当てない");
                Plugin.Log.LogInfo($"{Tag} 当てた {ok}/{all}: 足し算={Sum}・攻撃力 ×{DamageScale:0.##}（ナイフ ×{KnifeScale:0.##}）・エンチャントの共有={Shared}・受けの足し算={Block}・" +
                                   $"パリィの受付 片手剣 {SwordWin:0.00}s／ナイフ {KnifeWin:0.00}s（小盾 {Shields.BucklerWin:0.00}s・バニラ {Shields.VanillaWindow:0.00}s）");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag} 当て込みで失敗: {e.GetType().Name}: {e.Message}"); }
        }

        private static int P(Harmony h, string type, string method, string pre, string post, string fin, ref int all)
        {
            all++;
            Type t = AccessTools.TypeByName(type);
            MethodInfo target = t == null ? null : AccessTools.Method(t, method);
            if (target == null) { Plugin.Log.LogWarning($"{Tag} 当て先が見つからない: {type}.{method}（版が変わった？）"); return 0; }
            h.Patch(target,
                prefix: pre == null ? null : new HarmonyMethod(typeof(DualWieldStats), pre),
                postfix: post == null ? null : new HarmonyMethod(typeof(DualWieldStats), post),
                finalizer: fin == null ? null : new HarmonyMethod(typeof(DualWieldStats), fin));
            return 1;
        }

        private static void ExecutePre(Attack source)
        {
            OffSource = Sum ? source : null;
        }

        private static Exception ExecuteFin(Exception __exception)
        {
            OffSource = null;
            return __exception;
        }

        private static void IgnorePost(Player player, ref ItemDrop.ItemData __result)
        {
            if (__result != null && Shared && LocalPair(player)) __result = null;
        }

        private static void ApplyMagicPre(Player player, ref ItemDrop.ItemData item)
        {
            try
            {
                if (item == null || !Shared || !LocalPair(player) || IsMagic(item)) return;
                ItemDrop.ItemData partner = Partner(player, item);
                if (partner == null || !IsMagic(partner)) return;
                FirstN.Log("dws_enc", 2, $"{Tag} 魔法でない {item.m_shared.m_name} のダメージに、{partner.m_shared.m_name} のエンチャントを数える");
                item = partner;
            }
            catch (Exception e) { FirstN.Log("dws_enc_err", 2, $"{Tag} エンチャントの共有で失敗（EpicLoot のまま）: {e.Message}"); }
        }
    }

    // =====================================================================
    // バニラ（と Everheim 自身）への当て先（PatchAll）
    // =====================================================================

    [HarmonyPatch(typeof(Attack), nameof(Attack.Start))]
    internal static class DualWieldStats_AttackStart
    {
        /// <summary>DualWield の書き換え（倍率を手本に置き換える）の後に掛ける。</summary>
        [HarmonyPriority(Priority.Low)]
        private static void Prefix(Attack __instance, Humanoid character, ItemDrop.ItemData weapon)
        {
            try
            {
                if (!DualWield.InStart) return;
                Player p = DualWield.Local(character);
                if (p == null || weapon == null || weapon != p.RightItem || !DualWieldStats.PairOf(p)) return;
                DualWieldStats.ScaleMain(__instance, weapon);
            }
            catch (Exception e) { FirstN.Log("dws_main_err", 3, $"{DualWieldStats.Tag} 右手の倍率で失敗: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Attack), nameof(Attack.StartWithoutAnimation))]
    internal static class DualWieldStats_StartWithoutAnimation
    {
        private static void Prefix(Attack __instance, Humanoid character, ItemDrop.ItemData weapon)
        {
            try
            {
                Attack src = DualWieldStats.OffSource;
                if (src == null || __instance == src || DualWield.Local(character) == null) return;
                DualWieldStats.MatchOffhand(__instance, src, weapon);
            }
            catch (Exception e) { FirstN.Log("dws_off_err", 3, $"{DualWieldStats.Tag} 左手の倍率で失敗: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Humanoid), "BlockAttack")]
    internal static class DualWieldStats_BlockAttack
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Humanoid __instance)
        {
            try { DualWieldStats.BeginBlock(__instance); }
            catch (Exception e) { DualWieldStats.EndBlock(); FirstN.Log("dws_blk_err", 3, $"{DualWieldStats.Tag} 受けの入れ替えで失敗: {e.Message}"); }
        }

        private static Exception Finalizer(Exception __exception)
        {
            DualWieldStats.EndBlock();
            return __exception;
        }
    }

    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetBaseBlockPower), new[] { typeof(int) })]
    internal static class DualWieldStats_BaseBlockPower
    {
        /// <summary>EpicLoot の受けの上乗せ（ModifyBlockPower）より先に足す。</summary>
        [HarmonyPriority(Priority.First)]
        private static void Postfix(ItemDrop.ItemData __instance, ref float __result)
        {
            if (DualWieldStats.BlockCtx == null) return;
            try { DualWieldStats.AddPartnerBlock(__instance, ref __result); }
            catch (Exception e) { FirstN.Log("dws_bp_err", 3, $"{DualWieldStats.Tag} 受けの足し算で失敗: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Shields), nameof(Shields.ParryWindow))]
    internal static class DualWieldStats_ParryWindow
    {
        private static void Postfix(Humanoid h, ref float __result)
        {
            try { DualWieldStats.ParryWindow(h, ref __result); }
            catch (Exception e) { FirstN.Log("dws_pw_err", 3, $"{DualWieldStats.Tag} パリィの受付時間で失敗: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(FejdStartup), "Awake")]
    internal static class DualWieldStats_Ensure
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix() => DualWieldStats.Ensure();
    }

    /// <summary>最初から二本一組のナイフの持ち味: 背後の一撃を強く（2026-11-21）。当てた側の端末で、送る前の HitData に掛ける。</summary>
    [HarmonyPatch(typeof(Character), nameof(Character.Damage))]
    internal static class DualWieldStats_BuiltInBackstab
    {
        private static void Prefix(HitData hit)
        {
            try
            {
                if (hit == null || hit.m_backstabBonus <= 1f || !DualWieldConfig.On()) return;
                Player p = Player.m_localPlayer;
                if (p == null || hit.GetAttacker() != p) return;
                ItemDrop.ItemData w = p.GetCurrentWeapon();
                if (w?.m_shared == null || w.m_shared.m_skillType != Skills.SkillType.Knives || !DualWield.IsTwoHandedDual(w)) return;
                float k = DualWieldStats.BuiltInBackstab;
                if (k <= 1f) return;
                hit.m_backstabBonus *= k;
                FirstN.Log("dws_bs", 3, $"{DualWieldStats.Tag} 二本一組のナイフの背後の一撃 ×{hit.m_backstabBonus / k:0.#}→×{hit.m_backstabBonus:0.#}（{w.m_shared.m_name}）");
            }
            catch (System.Exception e) { FirstN.Log("dws_bs_err", 2, $"{DualWieldStats.Tag} 背後の一撃で落ちた: {e.Message}"); }
        }
    }
}
