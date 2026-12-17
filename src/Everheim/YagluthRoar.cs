using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// **ヤグルスの咆哮**（[V-291]・2026-10-15）。HP 5割を切った瞬間に1回必ず吐く（第2段階の合図）、
    /// 第2段階の連携の1手目、恐怖で弱らせる。作者:「今ので一旦実装して動く形にしたい」＝仮の値。
    ///
    /// 器はバニラの挑発 `GoblinKing_Taunt`（クリップ `Taunt` が `Hit@1.73` を持つ）。
    /// 長老の咆哮（`BossRoar.cs`）と同じく、攻撃種別を Area に変えるだけで新しい動きを焼かずに当たりが出る。
    ///
    /// | 場面 | 挙動 |
    /// |---|---|
    /// | 第1段階（HP が `Phase2Health` より上） | 咆哮は出ない（バニラの無害な挑発も出なくなる） |
    /// | HP が初めて `Phase2Health` を切った | 次の技選びで咆哮を1回必ず撃つ（段階の合図）。吐いたら ZDO に印を残す |
    /// | 第2段階（合図の後） | 咆哮は**単発の技**としてふつうに出る（間隔はバニラの挑発の 48 秒） |
    ///
    /// 🔴 2026-11-10（ボスの技の第2波・企画 R9「連携は作らない。今あるものは消さずに出ないようにする」）:
    ///    第2段階の連携（`Set1`〜`Set3`）は読まないようにした（cfg の欄は残すが、何を書いても連携は動かない）。
    ///    その代わり、第2段階では咆哮を連携の外でも出す（それまでは連携の中だけ＝合図の1回しか出なかった）。
    ///
    /// 弱らせ方は長老の咆哮の流用: 内側の球＝打撃＋強い弱体（足とスタミナ回復）、外側の輪＝弱い弱体。
    /// </summary>
    internal static class YagluthConfig
    {
        public const string Section = "97_Yagluth";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> Phase2Health;
        public static ConfigEntry<float> InnerRadius;
        public static ConfigEntry<float> OuterRadius;
        public static ConfigEntry<float> InnerDamage;
        public static ConfigEntry<float> OuterDamage;
        public static ConfigEntry<float> StrongSlow;
        public static ConfigEntry<float> StrongStaminaRegen;
        public static ConfigEntry<float> StrongDuration;
        public static ConfigEntry<float> WeakSlow;
        public static ConfigEntry<float> WeakDuration;
        public static ConfigEntry<bool> GuardBlocksSlow;
        public static ConfigEntry<float> ComboCooldown;
        public static ConfigEntry<string> Set1;
        public static ConfigEntry<string> Set2;
        public static ConfigEntry<string> Set3;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "ヤグルスの咆哮と第2段階（[V-291]）。器はバニラの挑発 `GoblinKing_Taunt`（新しい動きは使わない）。");

            Phase2Health = config.Bind(
                Section, "Phase2Health", 0.5f,
                new ConfigDescription("体力がこの割合を切ったら第2段階（0.5 = 5割）。切った瞬間に咆哮を1回必ず吐き、連携が解禁される。",
                    new AcceptableValueRange<float>(0.05f, 1f)));

            // 半径は長老（内 6 / 外 14）を体格の比 約1.5倍（倍率 9.3008 / 長老 約6.2）で伸ばした仮の値。
            InnerRadius = config.Bind(
                Section, "InnerRadius", 9f,
                new ConfigDescription("内側の球（強い弱体）の半径 m。", new AcceptableValueRange<float>(1f, 40f)));

            OuterRadius = config.Bind(
                Section, "OuterRadius", 21f,
                new ConfigDescription("外側の輪（弱い弱体）の半径 m。🔴 咆哮を撃ち始める距離もこれ（遠くの相手にも合図が届くように）。",
                    new AcceptableValueRange<float>(1f, 80f)));

            InnerDamage = config.Bind(
                Section, "InnerDamage", 10f,
                new ConfigDescription("内側で受ける打撃ダメージ。", new AcceptableValueRange<float>(0f, 300f)));

            OuterDamage = config.Bind(
                Section, "OuterDamage", 2f,
                new ConfigDescription("外側で受ける打撃ダメージ。🔴 0 だと hit として処理されず弱体が付かない恐れがあるので 1 以上。",
                    new AcceptableValueRange<float>(0f, 50f)));

            StrongSlow = config.Bind(
                Section, "StrongSlow", 0.35f,
                new ConfigDescription("強い弱体: 移動速度の低下率（0.35 = 35% 遅くなる）。", new AcceptableValueRange<float>(0f, 0.9f)));

            StrongStaminaRegen = config.Bind(
                Section, "StrongStaminaRegen", 0.5f,
                new ConfigDescription("強い弱体: スタミナ回復の倍率（0.5 = 半分）。", new AcceptableValueRange<float>(0.1f, 1f)));

            StrongDuration = config.Bind(
                Section, "StrongDuration", 8f,
                new ConfigDescription("強い弱体の持続秒。", new AcceptableValueRange<float>(1f, 60f)));

            WeakSlow = config.Bind(
                Section, "WeakSlow", 0.15f,
                new ConfigDescription("弱い弱体: 移動速度の低下率。", new AcceptableValueRange<float>(0f, 0.9f)));

            WeakDuration = config.Bind(
                Section, "WeakDuration", 4f,
                new ConfigDescription("弱い弱体の持続秒。", new AcceptableValueRange<float>(1f, 60f)));

            GuardBlocksSlow = config.Bind(
                Section, "GuardBlocksSlow", true,
                "true＝咆哮の当たりの瞬間にガードしているプレイヤーには、足が遅くなる弱体（内側・外側とも）を付けない。" +
                "ガードしていない人だけが遅くなる（2026-11-10 作者「咆哮しているときにガードしていないプレイヤーに対して、移動速度デバフを付与する」）。");

            ComboCooldown = config.Bind(
                Section, "ComboCooldown", 20f,
                new ConfigDescription("第2段階の連携が終わってから次の連携までの間隔（秒）。段階の合図の後もこの秒数は連携を始めない。",
                    new AcceptableValueRange<float>(3f, 180f)));

            const string setHelp =
                "🔴 使わない（2026-11-10・ボスの技の第2波 R9「連携は作らない」）。何を書いてもヤグルスの連携は動かない。\n" +
                "欄は戻せるように残してある（YagluthRoar.Profile.Sets）。";
            Set1 = config.Bind(Section, "Set1", "", setHelp);
            Set2 = config.Bind(Section, "Set2", "", setHelp);
            Set3 = config.Bind(Section, "Set3", "", setHelp);

            ServerConfig.Register("yagOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("yagHp", () => ServerConfig.Num(Phase2Health.Value));
            ServerConfig.Register("yagIn", () => ServerConfig.Num(InnerRadius.Value));
            ServerConfig.Register("yagOut", () => ServerConfig.Num(OuterRadius.Value));
            ServerConfig.Register("yagDmgIn", () => ServerConfig.Num(InnerDamage.Value));
            ServerConfig.Register("yagDmgOut", () => ServerConfig.Num(OuterDamage.Value));
            ServerConfig.Register("yagSSlow", () => ServerConfig.Num(StrongSlow.Value));
            ServerConfig.Register("yagSReg", () => ServerConfig.Num(StrongStaminaRegen.Value));
            ServerConfig.Register("yagSDur", () => ServerConfig.Num(StrongDuration.Value));
            ServerConfig.Register("yagWSlow", () => ServerConfig.Num(WeakSlow.Value));
            ServerConfig.Register("yagWDur", () => ServerConfig.Num(WeakDuration.Value));
            ServerConfig.Register("yagCd", () => ServerConfig.Num(ComboCooldown.Value));
            ServerConfig.Register("yagS1", () => Set1.Value);
            ServerConfig.Register("yagS2", () => Set2.Value);
            ServerConfig.Register("yagS3", () => Set3.Value);
        }

        public static bool On() { return Enabled != null && ServerConfig.GetInt("yagOn", Enabled.Value ? 1 : 0) == 1; }
        public static float In() { return ServerConfig.GetFloat("yagIn", InnerRadius.Value); }
        public static float Out() { return ServerConfig.GetFloat("yagOut", OuterRadius.Value); }
    }

    internal static class YagluthRoar
    {
        public const string Prefab = "GoblinKing";
        public const string RoarItem = "GoblinKing_Taunt";
        public const string RoarAnim = "taunt";
        public const string StrongName = "Everheim_YagRoarStrong";
        public const string WeakName = "Everheim_YagRoarWeak";

        public static int WeakHash { get { return WeakName.GetStableHashCode(); } }
        public static int StrongHash { get { return StrongName.GetStableHashCode(); } }

        /// <summary>連携（`Combo.cs`）が読むヤグルスの設定。</summary>
        public static readonly ComboProfile Profile = new ComboProfile
        {
            Name = "ヤグルス",
            Who = () => Prefab,
            Gate = () => ServerConfig.GetFloat("yagHp", YagluthConfig.Phase2Health.Value),
            Cooldown = () => ServerConfig.GetFloat("yagCd", YagluthConfig.ComboCooldown.Value),
            // 🔴 R9（2026-11-10）: 連携は出さない。cfg の Set1〜3 は読まない（戻すときは ServerConfig.GetString("yagS1", …) に戻す）
            Sets = new Func<string>[] { () => "", () => "", () => "" },
            Opener = () => RoarItem,
            OpenedZdo = "everheim_yag_phase2",
        };

        private static ItemDrop.ItemData.SharedData _pendingShared;

        /// <summary>自前の SE_Stats を ObjectDB に足す。二重登録はしない。</summary>
        public static void Register(ObjectDB db)
        {
            if (db == null || db.m_StatusEffects == null) return;
            if (!YagluthConfig.On()) return;

            bool haveStrong = false, haveWeak = false;
            Sprite icon = null;
            for (int i = 0; i < db.m_StatusEffects.Count; i++)
            {
                StatusEffect s = db.m_StatusEffects[i];
                if (s == null) continue;
                if (s.name == StrongName) haveStrong = true;
                if (s.name == WeakName) haveWeak = true;
                if (icon == null && s.name == "Wet" && s.m_icon != null) icon = s.m_icon;
            }
            if (haveStrong && haveWeak) return;

            float sSlow = ServerConfig.GetFloat("yagSSlow", YagluthConfig.StrongSlow.Value);
            float sReg = ServerConfig.GetFloat("yagSReg", YagluthConfig.StrongStaminaRegen.Value);
            float sDur = ServerConfig.GetFloat("yagSDur", YagluthConfig.StrongDuration.Value);
            float wSlow = ServerConfig.GetFloat("yagWSlow", YagluthConfig.WeakSlow.Value);
            float wDur = ServerConfig.GetFloat("yagWDur", YagluthConfig.WeakDuration.Value);

            if (!haveStrong)
                db.m_StatusEffects.Add(BossRoar.Make(StrongName, "ヤグルスの咆哮", "恐怖で足がすくみ、息が上がる。", icon, sDur, -sSlow, sReg));
            if (!haveWeak)
                db.m_StatusEffects.Add(BossRoar.Make(WeakName, "ヤグルスの咆哮（遠）", "恐怖で足が重い。", icon, wDur, -wSlow, 1f));

            var upd = AccessTools.Method(typeof(ObjectDB), "UpdateRegisters");
            if (upd != null)
            {
                try { upd.Invoke(db, null); }
                catch (Exception e) { Plugin.Log.LogWarning($"[Everheim] ObjectDB.UpdateRegisters で例外: {e.Message}"); }
            }

            Plugin.Log.LogInfo(
                $"[Everheim] ヤグルスの咆哮の弱体を登録した: 強（速度-{sSlow * 100f:0}% スタミナ回復x{sReg:0.00} {sDur:0}s）/ " +
                $"弱（速度-{wSlow * 100f:0}% {wDur:0}s）");
        }

        /// <summary>ZNetScene.Awake の時点で SE が無かったとき、ObjectDB が揃った後に結び直す。</summary>
        public static void LateBind()
        {
            if (_pendingShared == null) return;
            StatusEffect strong = BossRoar.FindSE(StrongName);
            if (strong == null) return;
            _pendingShared.m_attackStatusEffect = strong;
            _pendingShared.m_attackStatusEffectChance = 1f;
            _pendingShared = null;
            Plugin.Log.LogInfo("[Everheim] ヤグルスの咆哮に強い弱体を結び直した（ObjectDB が揃った後）。");
        }

        /// <summary>挑発を Area 攻撃にして、当たった相手に強い弱体を付ける。連携の中だけの技にする。</summary>
        public static void Arm(ZNetScene scene)
        {
            if (!YagluthConfig.On() || scene == null) return;

            GameObject boss = null;
            for (int i = 0; i < scene.m_prefabs.Count; i++)
            {
                GameObject go = scene.m_prefabs[i];
                if (go != null && go.name == Prefab) { boss = go; break; }
            }
            if (boss == null) { Plugin.Log.LogWarning("[Everheim] 97_Yagluth: GoblinKing が見つからない。"); return; }

            Humanoid hum = boss.GetComponent<Humanoid>();
            GameObject item = hum != null ? BossFights.FindItem(hum, RoarItem) : null;
            if (item == null) { Plugin.Log.LogWarning($"[Everheim] 97_Yagluth: ヤグルスに {RoarItem} が無い。"); return; }

            Attack atk = BossFights.AttackOf(item);
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(item);
            if (atk == null || sh == null) { Plugin.Log.LogWarning("[Everheim] 97_Yagluth: 挑発の中身が取れない。"); return; }
            if (atk.m_attackAnimation != RoarAnim)
                Plugin.Log.LogWarning($"[Everheim] 97_Yagluth: {RoarItem} の動きが「{atk.m_attackAnimation}」（想定は {RoarAnim}）。");

            StatusEffect strong = BossRoar.FindSE(StrongName);
            float inner = YagluthConfig.In();
            float outer = YagluthConfig.Out();
            float dmgIn = ServerConfig.GetFloat("yagDmgIn", YagluthConfig.InnerDamage.Value);

            // 🔴 Area 攻撃の球の半径は m_attackRayWidth。m_aiAttackRange は「撃ち始める距離」。
            atk.m_attackType = Attack.AttackType.Area;
            atk.m_attackRayWidth = inner;
            atk.m_attackRange = inner;
            atk.m_attackOffset = 0f;
            atk.m_hitTerrain = false;
            atk.m_attackProjectile = null;

            var d = new HitData.DamageTypes();
            d.m_blunt = dmgIn;
            sh.m_damages = d;
            // 合図は外側の輪に誰か居れば届くように、撃ち始める距離は外側の半径にする。
            sh.m_aiAttackRange = outer;
            sh.m_aiAttackRangeMin = 0f;

            if (strong != null)
            {
                sh.m_attackStatusEffect = strong;
                sh.m_attackStatusEffectChance = 1f;
            }
            else
            {
                _pendingShared = sh;    // 専用サーバーでは ObjectDB がまだ空（長老の咆哮と同じ）
            }

            // 第1段階では出さない。合図の後（第2段階）は単発の技として出す。門は下の `BaseAI_CanUseAttack_YagRoar`。
            // 🔴 `ComboOnlyGate`（品名で引く）は使わない。挑発の品名は `scream` で、長老の咆哮も同じ名前の見込み
            //    （2026-10-15 の検査のログ）。品名で門を掛けると長老の単独の咆哮まで止まる。

            Plugin.Log.LogInfo(
                $"[Everheim] ヤグルスの咆哮を作った（器 {RoarItem}・{atk.m_attackAnimation}）: 内側 r={ServerConfig.Num(inner)} 打{ServerConfig.Num(dmgIn)}+強い弱体" +
                $"{(strong != null ? "" : "（🔴 SE 未登録）")} / 外側 r={ServerConfig.Num(outer)} 弱い弱体。" +
                $"第2段階 体力{ServerConfig.Num(Profile.Gate() * 100f)}%以下・合図の1回の後は単発の技・連携は無し（品名 {sh.m_name}）。");
        }
    }

    /// <summary>
    /// 咆哮の門: 第1段階では出さない。段階の合図（連携の仕組みで撃つ1回）と、合図を吐いた後（ZDO の印）は開く。
    /// 🔴 ヤグルスの体 × 動き `taunt` で見分ける（品名 `scream` は長老の咆哮と重なる）。
    /// </summary>
    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.CanUseAttack))]
    public static class BaseAI_CanUseAttack_YagRoar
    {
        private static void Postfix(Character ___m_character, ItemDrop.ItemData item, ref bool __result)
        {
            try
            {
                if (!__result || !YagluthConfig.On()) return;
                if (item == null || item.m_shared == null || item.m_shared.m_attack == null) return;
                if (item.m_shared.m_attack.m_attackAnimation != YagluthRoar.RoarAnim) return;
                if (___m_character == null || !___m_character.name.StartsWith(YagluthRoar.Prefab, StringComparison.Ordinal)) return;
                if (Combo.IsRunning(___m_character)) return;          // 段階の合図
                ZNetView nv = ___m_character.GetComponent<ZNetView>();
                bool opened = nv != null && nv.IsValid() && nv.GetZDO().GetBool(YagluthRoar.Profile.OpenedZdo, false);
                if (!opened) __result = false;                        // 第1段階（合図の前）
            }
            catch (Exception e)
            {
                FirstN.Log("yag_gate_err", 3, "[Everheim] 97_Yagluth の門で落ちた: " + e.Message);
            }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_YagRoar
    {
        private static void Postfix(ObjectDB __instance) { try { YagluthRoar.Register(__instance); YagluthRoar.LateBind(); } catch (Exception e) { Plugin.Log.LogWarning($"[Everheim] 97_Yagluth 登録で例外: {e.Message}"); } }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ObjectDB_CopyOtherDB_YagRoar
    {
        private static void Postfix(ObjectDB __instance) { try { YagluthRoar.Register(__instance); YagluthRoar.LateBind(); } catch (Exception e) { Plugin.Log.LogWarning($"[Everheim] 97_Yagluth 登録で例外: {e.Message}"); } }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_YagRoar
    {
        private static void Postfix(ZNetScene __instance)
        {
            try { YagluthRoar.Arm(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim] 97_Yagluth の適用で例外: {e.Message}"); }
        }
    }

    /// <summary>
    /// 内側の球の**外**にいるプレイヤーへ弱い弱体を撒く（長老の咆哮の外側の輪と同じ作り）。
    /// 🔴 直接 AddStatusEffect しない。HitData に乗せて `Character.Damage` へ渡す ⇒ 相手の ZDO 所有者が付ける。
    /// </summary>
    [HarmonyPatch(typeof(Attack), "DoAreaAttack")]
    public static class Attack_DoAreaAttack_YagRoarOuter
    {
        private static void Postfix(Attack __instance, Humanoid ___m_character)
        {
            if (!YagluthConfig.On()) return;
            if (__instance == null || ___m_character == null) return;
            if (__instance.m_attackAnimation != YagluthRoar.RoarAnim) return;
            if (!___m_character.name.StartsWith(YagluthRoar.Prefab, StringComparison.Ordinal)) return;

            float inner = YagluthConfig.In();
            float outer = YagluthConfig.Out();
            if (outer <= inner) return;

            float dmgOut = ServerConfig.GetFloat("yagDmgOut", YagluthConfig.OuterDamage.Value);
            Vector3 origin = ___m_character.GetCenterPoint();
            List<Player> players = Player.GetAllPlayers();
            int n = 0;

            for (int i = 0; i < players.Count; i++)
            {
                Player p = players[i];
                if (p == null) continue;
                float dist = Vector3.Distance(origin, p.GetCenterPoint());
                if (dist <= inner || dist > outer) continue;

                var hit = new HitData();
                hit.m_damage.m_blunt = dmgOut;
                hit.m_point = p.GetCenterPoint();
                hit.m_dir = (p.GetCenterPoint() - origin).normalized;
                hit.m_dodgeable = false;
                hit.m_blockable = false;
                hit.m_ranged = true;
                hit.m_hitType = HitData.HitType.EnemyHit;
                hit.m_statusEffectHash = YagluthRoar.WeakHash;
                hit.m_itemLevel = 1;
                hit.SetAttacker(___m_character);
                p.Damage(hit);
                n++;
            }

            Plugin.Log.LogInfo($"[Everheim] ヤグルスの咆哮が出た（当たりの時刻）: 外側の輪 {n} 人に弱い弱体（r {ServerConfig.Num(inner)}〜{ServerConfig.Num(outer)}）");
        }
    }

    /// <summary>
    /// 咆哮の弱体（強い・弱い）を、ガードしているプレイヤーには付けない。受ける側（相手の ZDO の持ち主）の RPC_Damage で見る。
    /// 当たりの瞬間に IsBlocking() なら、HitData から弱体だけを外す（打撃はバニラのガードの処理に任せる）。
    /// </summary>
    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    public static class Character_RPC_Damage_YagRoarGuard
    {
        private static void Prefix(Character __instance, HitData hit)
        {
            try
            {
                if (hit == null || hit.m_statusEffectHash == 0) return;
                if (hit.m_statusEffectHash != YagluthRoar.StrongHash && hit.m_statusEffectHash != YagluthRoar.WeakHash) return;
                if (!YagluthConfig.GuardBlocksSlow.Value) return;
                Player p = __instance as Player;
                if (p == null || !p.IsBlocking()) return;
                hit.m_statusEffectHash = 0;
                Plugin.Log.LogInfo($"[Everheim] ヤグルスの咆哮: {p.GetPlayerName()} はガードしていたので足の弱体を付けなかった");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim] ヤグルスの咆哮のガード判定で例外: {e.Message}");
            }
        }
    }
}
