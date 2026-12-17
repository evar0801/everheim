using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// **長老の咆哮に当たり判定を付ける**（作者の決裁・2026-09-13・[V-082]）。
    ///
    /// > 「咆哮は当たり判定を付けるべき。その判定内のプレイヤーには強めのデバフ、
    /// >  範囲外は弱めのデバフ」
    ///
    /// なぜ新しいモーション無しで出来るのか（[V-079][V-080]）:
    ///   `gd_king_scream` は `type=None` `dmg=0` の無害な攻撃だが、
    ///   クリップ `Yelling Out` は **`OnAttackTrigger@0.59` を持っている**。
    ///   ⇒ `Attack::OnAttackTrigger` は攻撃種別で分岐するので、**種別を Area に変えるだけで
    ///     既存のモーションのその時刻に当たり判定が出る**。
    ///
    /// 当て先（IL で確認・`refs/dumps/assembly_valheim_1.0.txt`）:
    ///   Attack::m_attackRayWidth   ← 🔴 Area 攻撃の**球の半径**はこれ（m_attackRange ではない）
    ///   SharedData::m_attackStatusEffect / m_attackStatusEffectChance  ← 当たった相手に付く SE
    ///   HitData::m_statusEffectHash ← 外側の弱デバフはこれで運ぶ（ZDO 所有者が付ける・バニラと同じ経路）
    ///   ObjectDB::m_StatusEffects   ← 自前の SE_Stats を登録する場所
    ///   Attack::DoAreaAttack()      ← 外側の輪を撒く Postfix の当て先
    ///
    /// 🔴 マルチプレイ: デバフを付けるのは**そのプレイヤーの ZDO 所有者（＝本人のクライアント）**。
    ///   SE は名前ハッシュで引かれるので、**全員が同じ Everheim を入れている必要がある**。
    ///   これは Everheim 全体の前提（GlobalKeys 同期）と同じ。
    ///
    /// 🔴 未検証: 外側の弱デバフが実際に付くか（`RPC_Damage` が少ダメージの hit をどう扱うか）。
    ///   headless では当たりを起こせない。実機で確認する。
    /// </summary>
    internal static class BossRoarConfig
    {
        public const string Section = "54_Roar";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> InnerRadius;
        public static ConfigEntry<float> OuterRadius;
        public static ConfigEntry<float> InnerDamage;
        public static ConfigEntry<float> OuterDamage;
        public static ConfigEntry<float> StrongSlow;
        public static ConfigEntry<float> StrongStaminaRegen;
        public static ConfigEntry<float> StrongDuration;
        public static ConfigEntry<float> WeakSlow;
        public static ConfigEntry<float> WeakDuration;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "長老の咆哮に当たり判定を付ける。\n" +
                "🔴 新しいモーションは使わない。元から `OnAttackTrigger` を持つ `Yelling Out` に、\n" +
                "   攻撃種別を Area にして判定を乗せるだけ。");

            InnerRadius = config.Bind(
                Section, "InnerRadius", 6f,
                new ConfigDescription("内側の輪（強いデバフ）の半径 m。", new AcceptableValueRange<float>(1f, 30f)));

            OuterRadius = config.Bind(
                Section, "OuterRadius", 14f,
                new ConfigDescription("外側の輪（弱いデバフ）の半径 m。内側より大きくする。", new AcceptableValueRange<float>(1f, 60f)));

            InnerDamage = config.Bind(
                Section, "InnerDamage", 10f,
                new ConfigDescription("内側で受ける打撃ダメージ。0 でも判定は出るが、当たった手応えが無いので少し入れる。", new AcceptableValueRange<float>(0f, 200f)));

            OuterDamage = config.Bind(
                Section, "OuterDamage", 2f,
                new ConfigDescription("外側で受ける打撃ダメージ。🔴 0 だと hit として処理されずデバフが付かない恐れがあるので 1 以上。", new AcceptableValueRange<float>(0f, 50f)));

            StrongSlow = config.Bind(
                Section, "StrongSlow", 0.35f,
                new ConfigDescription("強いデバフ: 移動速度の低下率（0.35 = 35% 遅くなる）。", new AcceptableValueRange<float>(0f, 0.9f)));

            StrongStaminaRegen = config.Bind(
                Section, "StrongStaminaRegen", 0.5f,
                new ConfigDescription("強いデバフ: スタミナ回復の倍率（0.5 = 半分）。", new AcceptableValueRange<float>(0.1f, 1f)));

            StrongDuration = config.Bind(
                Section, "StrongDuration", 8f,
                new ConfigDescription("強いデバフの持続秒。", new AcceptableValueRange<float>(1f, 60f)));

            WeakSlow = config.Bind(
                Section, "WeakSlow", 0.15f,
                new ConfigDescription("弱いデバフ: 移動速度の低下率。", new AcceptableValueRange<float>(0f, 0.9f)));

            WeakDuration = config.Bind(
                Section, "WeakDuration", 4f,
                new ConfigDescription("弱いデバフの持続秒。", new AcceptableValueRange<float>(1f, 60f)));

            ServerConfig.Register("roarOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("roarIn", () => ServerConfig.Num(InnerRadius.Value));
            ServerConfig.Register("roarOut", () => ServerConfig.Num(OuterRadius.Value));
            ServerConfig.Register("roarDmgIn", () => ServerConfig.Num(InnerDamage.Value));
            ServerConfig.Register("roarDmgOut", () => ServerConfig.Num(OuterDamage.Value));
            ServerConfig.Register("roarSSlow", () => ServerConfig.Num(StrongSlow.Value));
            ServerConfig.Register("roarSReg", () => ServerConfig.Num(StrongStaminaRegen.Value));
            ServerConfig.Register("roarSDur", () => ServerConfig.Num(StrongDuration.Value));
            ServerConfig.Register("roarWSlow", () => ServerConfig.Num(WeakSlow.Value));
            ServerConfig.Register("roarWDur", () => ServerConfig.Num(WeakDuration.Value));
        }

        public static bool On() { return Enabled != null && ServerConfig.GetInt("roarOn", Enabled.Value ? 1 : 0) == 1; }
        public static float In() { return ServerConfig.GetFloat("roarIn", InnerRadius.Value); }
        public static float Out() { return ServerConfig.GetFloat("roarOut", OuterRadius.Value); }
    }

    internal static class BossRoar
    {
        public const string StrongName = "Everheim_RoarStrong";
        public const string WeakName = "Everheim_RoarWeak";

        public static int StrongHash { get { return StrongName.GetStableHashCode(); } }
        public static int WeakHash { get { return WeakName.GetStableHashCode(); } }

        /// <summary>自前の SE_Stats を ObjectDB に足す。二重登録はしない。</summary>
        public static void Register(ObjectDB db)
        {
            if (db == null || db.m_StatusEffects == null) return;
            if (!BossRoarConfig.On()) return;

            bool haveStrong = false, haveWeak = false;
            for (int i = 0; i < db.m_StatusEffects.Count; i++)
            {
                StatusEffect s = db.m_StatusEffects[i];
                if (s == null) continue;
                if (s.name == StrongName) haveStrong = true;
                if (s.name == WeakName) haveWeak = true;
            }

            // アイコンは既存の SE から借りる（無いと表示が空欄になる）。
            Sprite icon = null;
            for (int i = 0; i < db.m_StatusEffects.Count; i++)
            {
                StatusEffect s = db.m_StatusEffects[i];
                if (s != null && s.name == "Wet" && s.m_icon != null) { icon = s.m_icon; break; }
            }

            float sSlow = ServerConfig.GetFloat("roarSSlow", BossRoarConfig.StrongSlow.Value);
            float sReg = ServerConfig.GetFloat("roarSReg", BossRoarConfig.StrongStaminaRegen.Value);
            float sDur = ServerConfig.GetFloat("roarSDur", BossRoarConfig.StrongDuration.Value);
            float wSlow = ServerConfig.GetFloat("roarWSlow", BossRoarConfig.WeakSlow.Value);
            float wDur = ServerConfig.GetFloat("roarWDur", BossRoarConfig.WeakDuration.Value);

            if (!haveStrong)
                db.m_StatusEffects.Add(Make(StrongName, "長老の咆哮", "足がすくみ、息が上がる。", icon, sDur, -sSlow, sReg));
            if (!haveWeak)
                db.m_StatusEffects.Add(Make(WeakName, "長老の咆哮（遠）", "足が重い。", icon, wDur, -wSlow, 1f));

            // 🔴 ObjectDB がハッシュ表を持っている版では、足した後に作り直しが要る。
            //    存在すれば呼ぶ、無ければ何もしない（版差で落ちないように反射で引く）。
            var upd = AccessTools.Method(typeof(ObjectDB), "UpdateRegisters");
            if (upd != null)
            {
                try { upd.Invoke(db, null); }
                catch (Exception e) { Plugin.Log.LogWarning($"[Everheim] ObjectDB.UpdateRegisters で例外: {e.Message}"); }
            }

            if (!haveStrong || !haveWeak)
                Plugin.Log.LogInfo(
                    $"[Everheim] 咆哮のデバフを登録した: 強（速度-{sSlow * 100f:0}% スタミナ回復x{sReg:0.00} {sDur:0}s）/ " +
                    $"弱（速度-{wSlow * 100f:0}% {wDur:0}s）");
        }

        /// <summary>ヤグルスの咆哮（`YagluthRoar.cs`）も使う。</summary>
        public static SE_Stats Make(string assetName, string shown, string tip, Sprite icon,
                                     float ttl, float speedMod, float staminaRegen)
        {
            SE_Stats se = ScriptableObject.CreateInstance<SE_Stats>();
            se.name = assetName;            // 🔴 ハッシュはこの name から取られる
            se.m_name = shown;              // `$` で始めなければそのまま表示される
            se.m_tooltip = tip;
            se.m_icon = icon;
            se.m_ttl = ttl;
            se.m_speedModifier = speedMod;
            se.m_staminaRegenMultiplier = staminaRegen;
            return se;
        }

        private static ItemDrop.ItemData.SharedData _pendingShared;

        /// <summary>ObjectDB の一覧を名前で引く（ハッシュ表に頼らない）。</summary>
        public static StatusEffect FindSE(string assetName)
        {
            ObjectDB db = ObjectDB.instance;
            if (db == null || db.m_StatusEffects == null) return null;
            for (int i = 0; i < db.m_StatusEffects.Count; i++)
            {
                StatusEffect s = db.m_StatusEffects[i];
                if (s != null && s.name == assetName) return s;
            }
            return null;
        }

        /// <summary>ZNetScene.Awake の時点で SE が無かったとき、ObjectDB が揃った後に結び直す。</summary>
        public static void LateBind()
        {
            if (_pendingShared == null) return;
            StatusEffect strong = FindSE(StrongName);
            if (strong == null) return;
            _pendingShared.m_attackStatusEffect = strong;
            _pendingShared.m_attackStatusEffectChance = 1f;
            _pendingShared = null;
            Plugin.Log.LogInfo("[Everheim] 長老の咆哮に強デバフを結び直した（ObjectDB が揃った後）。");
        }

        /// <summary>長老の `scream` を Area 攻撃にして、当たった相手に強デバフを付ける。</summary>
        public static void ArmScream(ZNetScene scene)
        {
            if (!BossRoarConfig.On() || scene == null) return;

            GameObject king = null;
            for (int i = 0; i < scene.m_prefabs.Count; i++)
            {
                GameObject go = scene.m_prefabs[i];
                if (go != null && go.name == "gd_king") { king = go; break; }
            }
            if (king == null) { Plugin.Log.LogWarning("[Everheim] 54_Roar: gd_king が見つからない。"); return; }

            Humanoid hum = king.GetComponent<Humanoid>();
            GameObject item = hum != null ? TrollCombat.FindByAnim(hum, "scream") : null;
            if (item == null) { Plugin.Log.LogWarning("[Everheim] 54_Roar: 長老に anim=scream の攻撃が無い。"); return; }

            Attack atk = BossFights.AttackOf(item);
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(item);
            if (atk == null || sh == null) { Plugin.Log.LogWarning("[Everheim] 54_Roar: 咆哮の中身が取れない。"); return; }

            StatusEffect strong = FindSE(StrongName);

            float inner = BossRoarConfig.In();
            float outer = BossRoarConfig.Out();
            float dmgIn = ServerConfig.GetFloat("roarDmgIn", BossRoarConfig.InnerDamage.Value);

            // 🔴 Area 攻撃の球の半径は m_attackRayWidth。球の中心は「足元 + 上 × m_attackHeight + 前 × m_attackRange」
            //    （Attack.DoAreaAttack の IL・Bonemass.cs と同じ）。AI の間合いは m_shared.m_aiAttackRange（下）。
            //    m_attackRange を inner にしていたため球が inner m 前へずれ、背後の内側が空き、前の inner〜2×inner で外の輪と二重に当たっていた（2026-10-30）
            atk.m_attackType = Attack.AttackType.Area;
            atk.m_attackRayWidth = inner;
            atk.m_attackRange = 0f;
            atk.m_attackOffset = 0f;
            atk.m_attackHeight = 1f;
            atk.m_hitTerrain = false;
            atk.m_attackProjectile = null;

            var d = new HitData.DamageTypes();
            d.m_blunt = dmgIn;
            sh.m_damages = d;
            sh.m_aiAttackRange = inner;
            sh.m_aiAttackRangeMin = 0f;

            if (strong != null)
            {
                sh.m_attackStatusEffect = strong;
                sh.m_attackStatusEffectChance = 1f;
            }
            else
            {
                // 🔴 実測（2026-09-13）: 専用サーバーでは ZNetScene.Awake の時点で ObjectDB に
                //    まだ SE が入っていない（CopyOtherDB がその後に走る）。⇒ 後で結び直す。
                _pendingShared = sh;
            }

            Plugin.Log.LogInfo(
                $"[Everheim] 長老の咆哮に当たり判定を付けた: 内側 r={ServerConfig.Num(inner)} 打{ServerConfig.Num(dmgIn)}+強デバフ" +
                $"{(strong != null ? "" : "（🔴 SE 未登録）")} / 外側 r={ServerConfig.Num(outer)} 弱デバフ。");
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_Roar
    {
        private static void Postfix(ObjectDB __instance) { try { BossRoar.Register(__instance); BossRoar.LateBind(); } catch (Exception e) { Plugin.Log.LogWarning($"[Everheim] 54_Roar 登録で例外: {e.Message}"); } }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ObjectDB_CopyOtherDB_Roar
    {
        private static void Postfix(ObjectDB __instance)
        {
            try { BossRoar.Register(__instance); BossRoar.LateBind(); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim] 54_Roar 登録で例外: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_Roar
    {
        // 🔴 Harmony の Postfix は登録順が保証されないので、BossFights より後に走る前提を置かない。
        //    scream はバニラの攻撃なので、どの順でも見つかる。
        private static void Postfix(ZNetScene __instance)
        {
            try { BossRoar.ArmScream(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim] 54_Roar の適用で例外: {e.Message}"); }
        }
    }

    /// <summary>
    /// 内側の球の**外**にいるプレイヤーへ弱いデバフを撒く。
    /// 🔴 直接 AddStatusEffect しない（相手の ZDO 所有者でないと同期しない）。
    ///   バニラと同じく HitData に乗せて `Character.Damage` へ渡す ⇒ 所有者が付ける。
    /// </summary>
    [HarmonyPatch(typeof(Attack), "DoAreaAttack")]
    public static class Attack_DoAreaAttack_RoarOuter
    {
        private static void Postfix(Attack __instance, Humanoid ___m_character)
        {
            if (!BossRoarConfig.On()) return;
            if (__instance == null || ___m_character == null) return;
            if (__instance.m_attackAnimation != "scream") return;
            if (!___m_character.name.StartsWith("gd_king", StringComparison.Ordinal)) return;

            float inner = BossRoarConfig.In();
            float outer = BossRoarConfig.Out();
            if (outer <= inner) return;

            float dmgOut = ServerConfig.GetFloat("roarDmgOut", BossRoarConfig.OuterDamage.Value);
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
                hit.m_statusEffectHash = BossRoar.WeakHash;
                hit.m_itemLevel = 1;
                hit.SetAttacker(___m_character);
                p.Damage(hit);
                n++;
            }

            if (n > 0)
                Plugin.Log.LogInfo($"[Everheim] 咆哮の外側の輪: {n} 人に弱デバフ（r {ServerConfig.Num(inner)}〜{ServerConfig.Num(outer)}）");
        }
    }
}
