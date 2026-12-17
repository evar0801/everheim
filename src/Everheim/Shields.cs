using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 盾の2つの調整（設計 docs/design/shield_tower_cut_and_parry_window.md §2・§3）。
    ///   ①大盾（パリィできない盾）: 前から受けたとき、受けの式で減った後の残りを さらに TowerCut だけ減らす。
    ///     受けが破れても（スタミナ切れ・よろめき）残る。
    ///   ②パリィの受付時間: バニラは全部の盾で 0.25 秒固定。小盾は短くし、ふつうの盾はバニラのまま（作者決裁・2026-10-15）。
    ///
    /// 逆コンパイルで確かめた土台（1.0 実機 assembly_valheim.dll・tools\dumpil.ps1）:
    ///   ・Humanoid.BlockAttack(HitData, Character) は、前から来た攻撃で盾（GetCurrentBlocker）があれば、
    ///     受けが破れたときも含めて true を返す。受けの軽減（hit.BlockDamage）は破れていないときだけ。
    ///     → 後置きで hit.ApplyModifier を掛ければ、破れたときも残りが減る。
    ///   ・パリィの条件は `m_shared.m_timedBlockBonus > 1 && m_blockTimer != -1 && m_blockTimer < 0.25`。
    ///     `ldc.r4 0.25` はこの1か所だけ → 盾の種類で値を返す関数の呼び出しに置き換える。
    ///   ・呼び出し元は Character.RPC_Damage（受ける側の持ち主の PC）。値はサーバーから配る（ServerConfig）。
    ///
    /// 他 mod との重なり（Everheim_1.0 の plugins を逆コンパイルして確認・2026-10-15）:
    ///   ・EpicLoot ModifyParryWindow: 前置きで m_blockTimer を一時的に縮める（受付が effect/1000 秒のびる）。
    ///     こちらの置き換えとは足し算で共存する。ただし EpicLoot の IsParry() は 0.25 を直に持っているので、
    ///     下の ShieldsEpicLootIsParry で同じ受付時間に揃える。
    ///   ・ZenCombat MeleeReliableBlock / Melee / DamageUI: よろめき判定・パリィ時のよろめき・数字表示の差し替えで、0.25 には触らない。
    /// </summary>
    internal static class ShieldsConfig
    {
        public const string Section = "93_Shields";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> TowerCut;
        public static ConfigEntry<float> BucklerParryMin;
        public static ConfigEntry<float> BucklerWindow;
        public static ConfigEntry<float> ShieldWindow;
        public static ConfigEntry<bool> ShowTooltip;
        public static ConfigEntry<bool> ParryNoPush;
        public static ConfigEntry<bool> TowerNoPush;
        public static ConfigEntry<bool> DeflectOnBlock;
        public static ConfigEntry<bool> Bash;
        public static ConfigEntry<string> BashAnimation;
        public static ConfigEntry<float> BashStamina;
        public static ConfigEntry<float> BashForce;
        public static ConfigEntry<float> BashCooldown;
        public static ConfigEntry<float> BashRange;
        public static ConfigEntry<float> BashAngle;
        public static ConfigEntry<float> BashDamage;
        public static ConfigEntry<bool> BashParry;

        public static void Bind(ConfigFile config)
        {
            // ---- 吹っ飛びの組み直し（2026-11-14 作者「ジャストパリィしたら全く吹っ飛ばない。その代わり、ガード中に攻撃キーを押したらシールドバッシュ…子のモーションに吹っ飛びのステータスを反映させようぜ」） ----
            ParryNoPush = config.Bind(Section, "ParryNoPush", true,
                "ジャストパリィが決まって受けが持ちこたえたら、受けた本人は全く吹っ飛ばない。\n" +
                "バニラは「敵の押す力 × 受け値を超えた分の割合」だけ押される（パリィは受け値が上がるので小さいが 0 ではない）。");
            TowerNoPush = config.Bind(Section, "TowerNoPush", true,
                "大盾（パリィできない盾）で受けて持ちこたえたら、受けた本人は吹っ飛ばない（大盾にはジャストパリィが無いので、受け自体を「動かない壁」にする）。");
            DeflectOnBlock = config.Bind(Section, "DeflectOnBlock", false,
                "受けたとき、攻めてきた敵を盾（両手武器ならその武器）の「はじく力」で押し返すか。false なら押し返さない（はじく力はシールドバッシュに乗せる）。\n" +
                "🔴 バニラは、パリィでなくても受けるたびに押し返していた（両手武器でパリィすると敵が吹っ飛んでいくのはこれ）。");
            Bash = config.Bind(Section, "Bash", true,
                "盾でガードしている間に攻撃キーを押すと、盾を前へ押し出すシールドバッシュを出す。当たった敵を盾の「はじく力」で押し返し、少しの打撃を与える（BashDamage）。\n" +
                "盾を持っていないとき（両手武器のガード）はバニラどおり、ガードを解いてふつうの攻撃になる。");
            BashAnimation = config.Bind(Section, "BashAnimation", "unarmed_attack0",
                "シールドバッシュで鳴らす体の動き（プレイヤーの Animator のトリガー名）。当たりの合図を持つ攻撃の動きでないと当たらない。\n" +
                "候補: unarmed_attack0（素手の1発目）・staff_thrust・knife_stab0・spear_poke（一覧は SecondaryAttacks_AnimationReferences.txt）。");
            BashStamina = config.Bind(Section, "BashStamina", 15f,
                new ConfigDescription("シールドバッシュ1回のスタミナ。", new AcceptableValueRange<float>(0f, 100f)));
            BashForce = config.Bind(Section, "BashForce", 1f,
                new ConfigDescription("シールドバッシュの押す力の倍率。1 で、盾の「はじく力」（品質込み）そのまま。", new AcceptableValueRange<float>(0f, 5f)));
            BashCooldown = config.Bind(Section, "BashCooldown", 1f,
                new ConfigDescription("シールドバッシュを出してから、次に出せるまでの秒数。", new AcceptableValueRange<float>(0f, 10f)));
            BashRange = config.Bind(Section, "BashRange", 2.2f,
                new ConfigDescription("シールドバッシュが届く距離（m）。片手剣はおよそ 1.9。", new AcceptableValueRange<float>(1f, 5f)));
            BashAngle = config.Bind(Section, "BashAngle", 90f,
                new ConfigDescription("シールドバッシュが当たる前方の扇の角度（度）。", new AcceptableValueRange<float>(10f, 180f)));
            BashDamage = config.Bind(Section, "BashDamage", 0.15f,
                new ConfigDescription(
                    "シールドバッシュの打撃ダメージ（盾の受け値に対する割合。品質込み）。0.15 なら受け値 60 の盾で打 9。0 でダメージ無し（押すだけ）。\n" +
                    "2026-11-14 作者「バッシュは少量のダメージと…」。打撃なので、よろめきの値も少し溜まる。",
                    new AcceptableValueRange<float>(0f, 2f)));
            BashParry = config.Bind(Section, "BashParry", true,
                "シールドバッシュを出してからパリィの受付時間（盾の種類で決まる。小盾 0.15・ふつうの盾 0.25 秒など）の間に、前から近接の攻撃を受けたら、\n" +
                "パリィのようにダメージを受けず、相手をよろめかせる（相手がパリィでよろめく敵のときだけ。ボスはバニラのパリィと同じくよろめかない）。\n" +
                "2026-11-14 作者「敵の攻撃とかみ合えばパリィみたいなよろけも追加したい。…判定の時間はそのぶきに依存するでいいよね？」");
            ServerConfig.Register("shBDmg", () => ServerConfig.Num(BashDamage.Value));
            ServerConfig.Register("shBPar", () => BashParry.Value ? "1" : "0");
            ServerConfig.Register("shPNo", () => ParryNoPush.Value ? "1" : "0");
            ServerConfig.Register("shTNo", () => TowerNoPush.Value ? "1" : "0");
            ServerConfig.Register("shDefl", () => DeflectOnBlock.Value ? "1" : "0");
            ServerConfig.Register("shBash", () => Bash.Value ? "1" : "0");
            ServerConfig.Register("shBAnim", () => BashAnimation.Value);
            ServerConfig.Register("shBSta", () => ServerConfig.Num(BashStamina.Value));
            ServerConfig.Register("shBFor", () => ServerConfig.Num(BashForce.Value));
            ServerConfig.Register("shBCd", () => ServerConfig.Num(BashCooldown.Value));
            ServerConfig.Register("shBRng", () => ServerConfig.Num(BashRange.Value));
            ServerConfig.Register("shBAng", () => ServerConfig.Num(BashAngle.Value));

            Enabled = config.Bind(Section, "Enabled", true,
                "盾の調整（大盾の固定軽減・パリィの受付時間）。false ならバニラのまま。");
            TowerCut = config.Bind(Section, "TowerCut", 0.20f,
                new ConfigDescription(
                    "大盾（パリィ倍率 1 以下の盾）で前から受けたとき、受けた後の残りをさらに減らす割合。0.20 なら 2 割減。\n" +
                    "受けが破れたとき（スタミナ切れ・よろめき）も効く。0 で無効。",
                    new AcceptableValueRange<float>(0f, 0.9f)));
            BucklerParryMin = config.Bind(Section, "BucklerParryMin", 2.0f,
                "パリィ倍率がこれ以上の盾を「小盾」とみなす。1 より大きくこれ未満は「ふつうの盾」。");
            BucklerWindow = config.Bind(Section, "BucklerWindow", 0.15f,
                new ConfigDescription("小盾のパリィの受付時間（秒）。バニラは全部の盾で 0.25。",
                    new AcceptableValueRange<float>(0.05f, 1f)));
            ShieldWindow = config.Bind(Section, "ShieldWindow", 0.25f,
                new ConfigDescription("ふつうの盾のパリィの受付時間（秒）。バニラは 0.25。",
                    new AcceptableValueRange<float>(0.05f, 1f)));
            ShowTooltip = config.Bind(Section, "ShowTooltip", true,
                "盾の説明に、大盾の軽減とパリィの受付時間を1行足す。");

            ServerConfig.Register("shOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("shCut", () => ServerConfig.Num(TowerCut.Value));
            ServerConfig.Register("shBmin", () => ServerConfig.Num(BucklerParryMin.Value));
            ServerConfig.Register("shBwin", () => ServerConfig.Num(BucklerWindow.Value));
            ServerConfig.Register("shSwin", () => ServerConfig.Num(ShieldWindow.Value));
        }
    }

    internal static class Shields
    {
        public const string Tag = "[Everheim/盾]";
        public const float VanillaWindow = 0.25f;

        private static readonly Func<Humanoid, ItemDrop.ItemData> GetCurrentBlocker =
            AccessTools.MethodDelegate<Func<Humanoid, ItemDrop.ItemData>>(AccessTools.Method(typeof(Humanoid), "GetCurrentBlocker"));

        // 実効値（サーバーの値があればそれ、無ければ手元の cfg）
        public static bool On => ServerConfig.GetString("shOn", ShieldsConfig.Enabled.Value ? "1" : "0") == "1";
        public static float Cut => Mathf.Clamp(ServerConfig.GetFloat("shCut", ShieldsConfig.TowerCut.Value), 0f, 0.9f);
        public static float BucklerMin => ServerConfig.GetFloat("shBmin", ShieldsConfig.BucklerParryMin.Value);
        public static float BucklerWin => Mathf.Clamp(ServerConfig.GetFloat("shBwin", ShieldsConfig.BucklerWindow.Value), 0.05f, 1f);
        public static float ShieldWin => Mathf.Clamp(ServerConfig.GetFloat("shSwin", ShieldsConfig.ShieldWindow.Value), 0.05f, 1f);

        public enum Kind { NotShield, Tower, Shield, Buckler }

        /// <summary>盾の種類。パリィ倍率は ModeSwitch のモード込みの値で見る（設計 §4）。</summary>
        public static Kind KindOf(ItemDrop.ItemData item)
        {
            if (item?.m_shared == null || item.m_shared.m_itemType != ItemDrop.ItemData.ItemType.Shield) return Kind.NotShield;
            float parry = ModeSwitch.ParryMultiplier(item);
            if (parry <= 1f) return Kind.Tower;
            return parry >= BucklerMin ? Kind.Buckler : Kind.Shield;
        }

        /// <summary>パリィの受付時間（秒）。盾以外（両手武器などの受け）と無効時はバニラの 0.25。</summary>
        public static float WindowFor(ItemDrop.ItemData item)
        {
            if (!On) return VanillaWindow;
            switch (KindOf(item))
            {
                case Kind.Buckler: return BucklerWin;
                case Kind.Shield: return ShieldWin;
                default: return VanillaWindow;
            }
        }

        /// <summary>BlockAttack の `ldc.r4 0.25` の代わりに呼ばれる。</summary>
        public static float ParryWindow(Humanoid h)
        {
            try
            {
                if (h == null) return VanillaWindow;
                ItemDrop.ItemData b = GetCurrentBlocker(h);
                float w = WindowFor(b);
                // 拳術（素手のセット効果）: 受付を 0.06 秒に縮める（2026-11-23 作者・WeaponArts.FistParryWindow）
                if (b?.m_shared != null && b.m_shared.m_skillType == Skills.SkillType.Unarmed && BlackForestLinesConfig.IsOn() && WeaponArts.Active(h) == WeaponArts.Kind.Fist)
                    w = Mathf.Min(w, WeaponArts.FistParryWindow);
                return w;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"{Tag} 受付時間の計算で失敗（0.25 で続ける）: {e}");
                return VanillaWindow;
            }
        }

        public static ItemDrop.ItemData BlockerOf(Humanoid h) => h == null ? null : GetCurrentBlocker(h);

        public static bool ParryNoPush => On && ServerConfig.GetString("shPNo", ShieldsConfig.ParryNoPush.Value ? "1" : "0") == "1";
        public static bool TowerNoPush => On && ServerConfig.GetString("shTNo", ShieldsConfig.TowerNoPush.Value ? "1" : "0") == "1";
        public static bool DeflectOnBlock => !On || ServerConfig.GetString("shDefl", ShieldsConfig.DeflectOnBlock.Value ? "1" : "0") == "1";

        private static readonly AccessTools.FieldRef<Humanoid, float> BlockTimerRef = AccessTools.FieldRefAccess<Humanoid, float>("m_blockTimer");

        /// <summary>今の受けがジャストパリィか（バニラの BlockAttack と同じ条件。受付時間は種類ごと）。</summary>
        public static bool IsParryNow(Humanoid h)
        {
            ItemDrop.ItemData b = BlockerOf(h);
            if (b?.m_shared == null || b.m_shared.m_timedBlockBonus <= 1f) return false;
            float t = BlockTimerRef(h);
            return t != -1f && t < ParryWindow(h);
        }

        /// <summary>
        /// BlockAttack の中で、攻めてきた敵を押し返す力（`GetDeflectionForce()`）の代わりに呼ばれる。
        /// DeflectOnBlock が false なら 0（押し返さない。はじく力はシールドバッシュに乗せる）。
        /// </summary>
        public static float DeflectionOnBlock(ItemDrop.ItemData item)
        {
            if (item == null) return 0f;
            return DeflectOnBlock ? item.GetDeflectionForce() : 0f;
        }

        public static void LogValues(string when)
        {
            Plugin.Log.LogInfo($"{Tag} 設定 有効={On} 大盾の軽減={Cut:0.##} 小盾（パリィ×{BucklerMin:0.##}以上）の受付={BucklerWin:0.##}秒 " +
                               $"ふつうの盾の受付={ShieldWin:0.##}秒（{when}）");
        }
    }

    // ---------------- 差し込み ----------------

    [HarmonyPatch(typeof(Humanoid), "BlockAttack")]
    public static class Shields_Humanoid_BlockAttack
    {
        /// <summary>何か所置き換えたか（起動ログと検査に使う。1 でなければ置き換えない）。</summary>
        public static int Replaced = -1;

        /// <summary>敵を押し返す力（GetDeflectionForce）を何か所置き換えたか。1 でなければ置き換えない（バニラどおり押し返す）。</summary>
        public static int DeflectReplaced = -1;

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var codes = new List<CodeInstruction>(instructions);

            // ① パリィの受付時間
            var hits = new List<int>();
            for (int i = 0; i < codes.Count; i++)
                if (codes[i].opcode == OpCodes.Ldc_R4 && codes[i].operand is float f && Mathf.Approximately(f, 0.25f))
                    hits.Add(i);

            if (hits.Count != 1)
            {
                Replaced = 0;
                Plugin.Log.LogWarning($"{Shields.Tag} BlockAttack の ldc.r4 0.25 が {hits.Count} か所（1 を想定）。受付時間は置き換えない（バニラのまま）");
            }
            else
            {
                int at = hits[0];
                // ldc.r4 0.25 → ldarg.0; call Shields.ParryWindow(Humanoid)。命令をその場で書き換えるので、付いているラベルはそのまま残る
                codes[at].opcode = OpCodes.Ldarg_0;
                codes[at].operand = null;
                codes.Insert(at + 1, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Shields), nameof(Shields.ParryWindow))));
                Replaced = 1;
                Plugin.Log.LogInfo($"{Shields.Tag} BlockAttack の受付時間 0.25 を置き換えた（1 か所）");
            }

            // ② 攻めてきた敵を押し返す力: callvirt ItemData.GetDeflectionForce() → call Shields.DeflectionOnBlock(ItemData)
            //    （逆コンパイル 2026-11-14: 受けが持ちこたえて相手が近接なら、new HitData { m_pushForce = GetDeflectionForce() × (1 − 押し負けの割合 × 0.5) } を相手へ Damage する。この呼び出しは1か所）
            MethodInfo deflect = AccessTools.Method(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetDeflectionForce), Type.EmptyTypes);
            var dh = new List<int>();
            for (int i = 0; i < codes.Count; i++)
                if ((codes[i].opcode == OpCodes.Callvirt || codes[i].opcode == OpCodes.Call) && codes[i].operand is MethodInfo m && m == deflect)
                    dh.Add(i);
            if (dh.Count != 1)
            {
                DeflectReplaced = 0;
                Plugin.Log.LogWarning($"{Shields.Tag} BlockAttack の GetDeflectionForce が {dh.Count} か所（1 を想定）。敵の押し返しはバニラのまま");
            }
            else
            {
                codes[dh[0]].opcode = OpCodes.Call;
                codes[dh[0]].operand = AccessTools.Method(typeof(Shields), nameof(Shields.DeflectionOnBlock));
                DeflectReplaced = 1;
                Plugin.Log.LogInfo($"{Shields.Tag} BlockAttack の敵の押し返し（GetDeflectionForce）を置き換えた（1 か所）");
            }
            return codes;
        }

        /// <summary>受ける前にジャストパリィかを憶える（EpicLoot が受付を延ばす前置きの後に読むため、最後に走らせる）。</summary>
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(Humanoid __instance, out bool __state)
        {
            __state = false;
            try { __state = Shields.On && Shields.IsParryNow(__instance); }
            catch (Exception e) { Plugin.Log.LogError($"{Shields.Tag} パリィの判定で失敗: {e}"); }
        }

        private static void Postfix(Humanoid __instance, HitData hit, bool __result, bool __state)
        {
            try
            {
                if (!__result || hit == null || !Shields.On) return;
                ItemDrop.ItemData blocker = Shields.BlockerOf(__instance);
                Shields.Kind kind = Shields.KindOf(blocker);

                // 受けた本人の吹っ飛び: 受けが持ちこたえたとき（スタミナが残り・よろめいていない）だけ 0 にする
                bool held = __instance.HaveStamina() && !__instance.IsStaggering();
                if (held && hit.m_pushForce > 0f &&
                    ((__state && Shields.ParryNoPush) || (kind == Shields.Kind.Tower && Shields.TowerNoPush)))
                {
                    FirstN.Log("sh_nopush", 6, $"{Shields.Tag} 吹っ飛ばない: {(__state ? "ジャストパリィ" : "大盾の受け")}（押す力 {hit.m_pushForce:0.#} → 0）");
                    hit.m_pushForce = 0f;
                }

                if (kind != Shields.Kind.Tower) return;
                float cut = Shields.Cut;
                if (cut <= 0f) return;
                hit.ApplyModifier(1f - cut);
            }
            catch (Exception e) { Plugin.Log.LogError($"{Shields.Tag} 大盾の軽減で失敗: {e}"); }
        }
    }

    /// <summary>
    /// EpicLoot の ModifyParryWindow.IsParry() は 0.25 を直に持っている（パリィ中かどうかで受け値・はじく力の上乗せを変える）。
    /// こちらで受付時間を変えると、0.25 秒とずれた分だけ EpicLoot とバニラの判定が食い違うので、同じ受付時間に揃える。
    /// 🔴 Everheim が EpicLoot より先に読まれると PatchAll の時点では型が引けないので、ObjectDB.Awake で1回だけ手で当てる。
    /// EpicLoot が無ければ当てない。
    /// </summary>
    public static class Shields_EpicLoot_IsParry
    {
        private const string HarmonyId = "evar.everheim.shields.epicloot";
        private static bool _tried;

        public static void TryPatch()
        {
            if (_tried) return;
            _tried = true;
            Type t = AccessTools.TypeByName("EpicLoot.MagicItemEffects.ModifyParryWindow");
            MethodInfo target = t == null ? null : AccessTools.Method(t, "IsParry", Type.EmptyTypes);
            if (target == null)
            {
                Plugin.Log.LogInfo($"{Shields.Tag} EpicLoot の IsParry が無い。揃える当て込みはしない");
                return;
            }
            new Harmony(HarmonyId).Patch(target,
                prefix: new HarmonyMethod(AccessTools.Method(typeof(Shields_EpicLoot_IsParry), nameof(Prefix))));
            Patches info = Harmony.GetPatchInfo(target);
            int ours = 0;
            if (info != null) foreach (Patch x in info.Prefixes) if (x.owner == HarmonyId) ours++;
            Plugin.Log.LogInfo($"{Shields.Tag} EpicLoot の IsParry を受付時間に揃えた（前置き {ours} 件）");
        }

        private static readonly AccessTools.FieldRef<Humanoid, float> BlockTimer =
            AccessTools.FieldRefAccess<Humanoid, float>("m_blockTimer");

        private static bool Prefix(ref bool __result)
        {
            try
            {
                Player p = Player.m_localPlayer;
                if (p == null) { __result = false; return false; }
                float timer = BlockTimer(p);   // protected なので FieldRef で読む
                __result = timer != -1f && timer < Shields.ParryWindow(p);
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"{Shields.Tag} EpicLoot の IsParry の置き換えで失敗（元の処理へ）: {e}");
                return true;
            }
        }
    }

    /// <summary>盾の説明に1行足す（設計 §4「説明文に 軽減と受付時間が出るか」）。</summary>
    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetTooltip),
        new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool) })]
    public static class Shields_ItemData_GetTooltip
    {
        private static void Postfix(ItemDrop.ItemData item, ref string __result)
        {
            try
            {
                if (string.IsNullOrEmpty(__result) || item == null) return;
                if (ShieldsConfig.ShowTooltip == null || !ShieldsConfig.ShowTooltip.Value || !Shields.On) return;
                switch (Shields.KindOf(item))
                {
                    case Shields.Kind.Tower:
                        if (Shields.Cut > 0f)
                            __result += $"\n<color=orange>大盾: 受けた後のダメージをさらに {Pct(Shields.Cut)} 減らす（受けが破れても残る）</color>";
                        break;
                    case Shields.Kind.Buckler:
                        __result += $"\n<color=orange>小盾: パリィの受付 {Sec(Shields.BucklerWin)}（ふつうの盾は {Sec(Shields.ShieldWin)}）</color>";
                        break;
                    case Shields.Kind.Shield:
                        __result += $"\n<color=orange>パリィの受付 {Sec(Shields.ShieldWin)}（小盾は {Sec(Shields.BucklerWin)}）</color>";
                        break;
                }
            }
            catch (Exception e) { Plugin.Log.LogError($"{Shields.Tag} GetTooltip で失敗: {e}"); }
        }

        private static string Pct(float v) => (v * 100f).ToString("0.#", CultureInfo.InvariantCulture) + "%";
        private static string Sec(float v) => v.ToString("0.00", CultureInfo.InvariantCulture) + " 秒";
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class Shields_ObjectDB_Awake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try
            {
                Shields.LogValues("ObjectDB.Awake");
                Shields_EpicLoot_IsParry.TryPatch();
                Plugin.Log.LogInfo($"{Shields.Tag} 受付時間の置き換え {Shields_Humanoid_BlockAttack.Replaced} か所");
                Plugin.Log.LogInfo($"{Shields.Tag} 吹っ飛び: パリィで吹っ飛ばない={Shields.ParryNoPush} 大盾で吹っ飛ばない={Shields.TowerNoPush} " +
                                   $"受けで敵を押し返す={Shields.DeflectOnBlock}（置き換え {Shields_Humanoid_BlockAttack.DeflectReplaced} か所）" +
                                   $" シールドバッシュ={ShieldBash.On}（動き {ShieldBash.Anim}）");
            }
            catch (Exception e) { Plugin.Log.LogError($"{Shields.Tag} 起動時ログで失敗: {e}"); }
        }
    }
}
