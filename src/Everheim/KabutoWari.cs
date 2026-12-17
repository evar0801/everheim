using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 兜割（2026-11-14 作者「案2は、つくろう。…武器スキルが20レベルごとにモーションを追加する経路を作ったから、そこで使えるのが兜割じゃない？」。
    /// 元の案「ジャンプ中の攻撃消費スタミナを3/1にして特殊な攻撃モーションを追加する」）。
    ///
    /// 戦斧（両手の斧）を持って空中で攻撃キーを押すと、スタミナが元の攻撃の 1/3 の振り下ろしを出す。1回跳ぶごとに1回まで。
    /// 斧のスキルが UnlockLevel（既定 20）以上で開く。開いたときに知らせは出さない（スキルの設計 §8「気づいたら使えるようになっていた」）。
    /// 動きは自作の叩きつけ `bundle:kabutowari`（PlayerMotion.cs の仕組みで鳴らす・dev/Everheim/PlayerMotions/kabutowari.pmotion）。
    /// 読めない画面・読めなかったときは戦斧の1撃目（battleaxe_attack0）。手本は作者が選んだ Quaternius の Sword_GroundPound（有料版なので、骨の動きは一から組んだ）。
    /// 🔴 武器の技の道筋（docs/design/skill_system_requirements.md §8・techniques.tsv）はまだコードが無い。道筋ができたら、
    ///    開く判定（斧のスキル ≧ 20）をそちらの「表示のレベル」に、技の数字を表の1行に移す。始める手順は CustomAttack を共通で使う。
    /// バニラの StartAttack は空中で攻撃を始めるのを止めていない（逆コンパイル 1.0。StartAttackGroundCheck は足元の床の層を憶えるだけ）。
    /// </summary>
    internal static class KabutoWariConfig
    {
        public const string Section = "105_KabutoWari";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<int> UnlockLevel;
        public static ConfigEntry<float> StaminaRatio;
        public static ConfigEntry<float> DamageMultiplier;
        public static ConfigEntry<string> Animation;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "戦斧を持って空中で攻撃キーを押すと、兜割（スタミナの軽い振り下ろし）を出す。false ならバニラどおり（空中でもふつうの攻撃）。");
            UnlockLevel = config.Bind(Section, "UnlockLevel", 20,
                new ConfigDescription("斧のスキルがこのレベル以上で兜割が開く（武器の技は 20 レベルごとに1つ・スキルの設計 §8）。0 で最初から使える。",
                    new AcceptableValueRange<int>(0, 100)));
            StaminaRatio = config.Bind(Section, "StaminaRatio", 1f / 3f,
                new ConfigDescription("兜割のスタミナ＝戦斧のふつうの攻撃（1段目）のスタミナ × この値。2026-11-14 作者「ジャンプ中の攻撃消費スタミナを3/1に」＝ 1/3。",
                    new AcceptableValueRange<float>(0f, 2f)));
            DamageMultiplier = config.Bind(Section, "DamageMultiplier", 1f,
                new ConfigDescription("兜割のダメージ＝戦斧のふつうの攻撃 × この値。", new AcceptableValueRange<float>(0.1f, 5f)));
            Animation = config.Bind(Section, "Motion", "bundle:kabutowari",   // 🔴 2026-11-14 に "Animation" から改名: 前の版が本番の cfg に `Animation =`（空）を残し、既定を変えても空のまま読まれた（録画の試験）
                "兜割で鳴らす体の動き。`bundle:<名前>` なら自作の動き（106_PlayerMotions・PlayerMotion.cs）、それ以外はプレイヤーの Animator のトリガー名（例 swing_sledge）。\n" +
                "空、または自作の動きが読めないときは戦斧の1撃目（バニラの battleaxe_attack0）。");

            ServerConfig.Register("kwOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("kwLv", () => ServerConfig.Num(UnlockLevel.Value));
            ServerConfig.Register("kwSta", () => ServerConfig.Num(StaminaRatio.Value));
            ServerConfig.Register("kwDmg", () => ServerConfig.Num(DamageMultiplier.Value));
            ServerConfig.Register("kwMot", () => Animation.Value);
        }
    }

    internal static class KabutoWari
    {
        public const string Tag = "[Everheim/兜割]";
        /// <summary>技の ID（後で techniques.tsv に載せるときの名前）。</summary>
        public const string Id = "kabutowari";

        public static bool On => ServerConfig.GetString("kwOn", KabutoWariConfig.Enabled.Value ? "1" : "0") == "1";
        public static int UnlockLevel => ServerConfig.GetInt("kwLv", KabutoWariConfig.UnlockLevel.Value);
        private static float StaminaRatio => ServerConfig.GetFloat("kwSta", KabutoWariConfig.StaminaRatio.Value);
        private static float DamageMul => ServerConfig.GetFloat("kwDmg", KabutoWariConfig.DamageMultiplier.Value);
        public static string Anim => ServerConfig.GetString("kwMot", KabutoWariConfig.Animation.Value);

        /// <summary>今の跳躍でもう出したか（着地で戻す）。</summary>
        private static bool _usedThisJump;

        public static bool IsBattleaxe(ItemDrop.ItemData w) =>
            w?.m_shared != null && w.m_shared.m_itemType == ItemDrop.ItemData.ItemType.TwoHandedWeapon && w.m_shared.m_skillType == Skills.SkillType.Axes;

        public static bool Unlocked(Player p) => p.GetSkillLevel(Skills.SkillType.Axes) >= UnlockLevel;

        /// <summary>空中の戦斧の攻撃キーなら兜割を始めて true（バニラの攻撃は飛ばす）。当てはまらなければ false（バニラに任せる）。</summary>
        public static bool TryStart(Humanoid h, bool secondary, out bool started)
        {
            started = false;
            Player p = h as Player;
            if (p == null || p != Player.m_localPlayer) return false;
            if (p.IsOnGround()) { _usedThisJump = false; return false; }
            if (secondary || !On || _usedThisJump) return false;
            if (p.IsRiding() || p.IsAttached() || p.IsSwimming() || !CustomAttack.CanStart(p)) return false;

            ItemDrop.ItemData w = p.GetCurrentWeapon();
            if (!IsBattleaxe(w) || w.m_shared.m_attack == null || !Unlocked(p)) return false;

            Attack a = w.m_shared.m_attack.Clone();
            float baseStamina = a.m_attackStamina;
            // 動きの指定が無ければ戦斧の1撃目のまま（動き・当たりの向き・ダメージとも1撃目。3撃目の強い振り下ろしにはしない＝2026-11-14 作者）。
            // 指定があるときだけ、振り下ろし用に縦の当たりにする。
            // `bundle:kabutowari` は PlayerMotion が `evpm:kabutowari|battleaxe_attack0` に直す（読めていなければ空＝1撃目）
            string anim = PlayerMotion.ResolveAnim(Anim);
            if (!string.IsNullOrEmpty(anim))
            {
                a.m_attackAnimation = anim;
                a.m_attackType = Attack.AttackType.Vertical;
            }
            else if (a.m_attackChainLevels > 1)
            {
                // 🔴 連携のある攻撃は、Animator のトリガーが「名前＋段の番号」（battleaxe_attack0〜2・プレイヤーの Animator の一覧）。
                //    下で連携を切るので、番号の無い名前のままだと鳴らす動きが無く空振りする。1撃目の名前にする。
                a.m_attackAnimation += "0";
            }
            a.m_attackRandomAnimations = 0;
            a.m_attackChainLevels = 0;
            a.m_loopingAttack = false;
            a.m_attackStamina = baseStamina * StaminaRatio;
            a.m_damageMultiplier *= DamageMul;

            if (!CustomAttack.Start(p, a, w))
            {
                FirstN.Log("kw_nostart", 3, $"{Tag} 始められなかった（スタミナ不足など）");
                return true;   // スタミナが足りないときに、代わりに重いふつうの振りを出さない
            }
            _usedThisJump = true;
            started = true;
            FirstN.Log("kw_go", 6, $"{Tag} 出した: {w.m_shared.m_name}・動き {a.m_attackAnimation}・スタミナ {baseStamina:0.#} → {a.m_attackStamina:0.#}・ダメージ x{a.m_damageMultiplier:0.##}");
            return true;
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.StartAttack))]
    public static class KabutoWari_Humanoid_StartAttack
    {
        private static bool Prefix(Humanoid __instance, bool secondaryAttack, ref bool __result)
        {
            try
            {
                bool started;
                if (!KabutoWari.TryStart(__instance, secondaryAttack, out started)) return true;
                __result = started;
                return false;
            }
            catch (Exception e)
            {
                FirstN.Log("kw_err", 3, $"{KabutoWari.Tag} 始める所で失敗（バニラの攻撃へ）: {e.Message}");
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class KabutoWari_ObjectDB_Awake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try
            {
                string a = PlayerMotion.ResolveAnim(KabutoWari.Anim);
                Plugin.Log.LogInfo($"{KabutoWari.Tag} 設定 有効={KabutoWari.On} 開くレベル={KabutoWari.UnlockLevel} 動き={(string.IsNullOrEmpty(KabutoWari.Anim) ? "（空）" : KabutoWari.Anim)} → {(string.IsNullOrEmpty(a) ? "戦斧の1撃目" : a)}");
            }
            catch (Exception e) { Plugin.Log.LogError($"{KabutoWari.Tag} 起動時ログで失敗: {e}"); }
        }
    }
}
