using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// **グラップリングフックの調整**（霧の地④・節 82_Grapple）。
    ///  ① 待ち時間: **刺さったら**既定25秒は撃てない（プレイヤーごと）。外したときは待たない
    ///     （弾が飛んでいる間の既定1.5秒だけ次を撃てない）。数え始めは GrapplingPoint.Activate（[V-210] P13）。
    ///  ② 落下ダメージ無効を外す。
    ///
    /// 仕組み（ilspycmd で post1.0_build25185596 を逆コンパイルして確認）:
    ///   落下ダメージは Character の着地処理で
    ///     num = max(0, m_maxAirAltitude - y); if (IsPlayer() &amp;&amp; num &gt; 4)
    ///     damage = Clamp01((num-4)/16)*100; m_seman.ModifyFallDamage(damage, ref damage);
    ///   SE_Stats.ModifyFallDamage は `damage += baseDamage * m_fallDamageModifier; 下限0`。
    ///   GrapplingPoint.Activate が m_grappledSE（SE_Stats）を AddStatusEffect で付け（Clone された実体）、
    ///   その実体を private m_se に持つ。落下ダメージを消しているのはこの実体の m_fallDamageModifier。
    ///   GrapplingPoint.m_seFallDamage は読み取った値の控えで、どこからも使われていない。
    ///   m_maxMaxFallSpeed は落下速度の上限で、ダメージ（高度差で決まる）には効かない。
    ///   ⇒ Activate の直後に、その実体の m_fallDamageModifier を 0 にする。
    /// </summary>
    internal static class GrappleConfig
    {
        public const string Section = "82_Grapple";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> Cooldown;
        public static ConfigEntry<float> InFlightLock;
        public static ConfigEntry<bool> RemoveFallProtection;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "グラップリングフックの調整（待ち時間・落下ダメージ無効を外す）を有効にする。");
            Cooldown = config.Bind(Section, "Cooldown", 25f,
                new ConfigDescription("フックが刺さってから次に撃てるまでの秒数（プレイヤーごと）。外したときは数えない。0 で待ち時間なし。",
                    new AcceptableValueRange<float>(0f, 600f)));
            InFlightLock = config.Bind(Section, "InFlightLock", 1.5f,
                new ConfigDescription("撃ってから、刺さるか外れるかが決まるまで次を撃てない秒数（飛んでいる2本目で1本目を乗り継ぐのを防ぐ）。刺さったらその時点で Cooldown に切り替わる。0 で無し。",
                    new AcceptableValueRange<float>(0f, 10f)));
            RemoveFallProtection = config.Bind(Section, "RemoveFallProtection", true,
                "true: フックで移動中・移動後も落下ダメージを受ける（フックが付ける状態異常の落下ダメージ軽減を 0 にする）。");
        }
    }

    internal static class GrappleNerf
    {
        // 判定は撃った本人の端末（Attack.Start も、弾が刺さって GrapplingPoint.Activate を呼ぶ Projectile.SpawnOnHit も
        // 撃った人の端末で走る）。キーはプレイヤーID。値は Time.time（ゲームを終了するまで保持＝死亡・再ログでは消えない）。
        // _lastHit = 最後に刺さった時刻（待ち時間の起点）。_lastLaunch = 最後に撃った時刻（飛んでいる間だけ止める）。
        private static readonly Dictionary<long, float> _lastHit = new Dictionary<long, float>();
        private static readonly Dictionary<long, float> _lastLaunch = new Dictionary<long, float>();
        private static float _lastMsg = -10f;
        private static bool _loggedFall;

        internal static readonly AccessTools.FieldRef<GrapplingPoint, SE_Stats> SeRef =
            AccessTools.FieldRefAccess<GrapplingPoint, SE_Stats>("m_se");

        public static bool IsGrapple(Attack attack)
        {
            if (attack == null) return false;
            if (attack.m_spawnOnHit != null && attack.m_spawnOnHit.GetComponent<GrapplingPoint>() != null) return true;
            var proj = attack.m_attackProjectile != null ? attack.m_attackProjectile.GetComponent<Projectile>() : null;
            return proj != null && proj.m_spawnOnHit != null && proj.m_spawnOnHit.GetComponent<GrapplingPoint>() != null;
        }

        /// <summary>
        /// フックの武器か。🔴 副次攻撃の Attack は本体の GrapplingPoint を直接持たないことがあるので、撃った技ではなく武器で見る
        /// （主攻撃・副次攻撃のどちらかがフックなら、どちらで撃っても待ち時間を守る）。
        /// </summary>
        public static bool IsGrappleWeapon(ItemDrop.ItemData weapon)
        {
            if (weapon == null || weapon.m_shared == null) return false;
            return IsGrapple(weapon.m_shared.m_attack) || IsGrapple(weapon.m_shared.m_secondaryAttack);
        }

        /// <summary>主攻撃と副次攻撃の中身を起動ログへ1回書く（フックの経路を実物で確かめるため）。</summary>
        public static void LogAttacks(ObjectDB db)
        {
            if (db == null) return;
            GameObject go = db.GetItemPrefab("GrapplingHook");
            ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
            if (drop == null) return;
            Plugin.Log.LogInfo("[Everheim/グラップリングフック] 主攻撃 " + Describe(drop.m_itemData.m_shared.m_attack));
            Plugin.Log.LogInfo("[Everheim/グラップリングフック] 副次攻撃 " + Describe(drop.m_itemData.m_shared.m_secondaryAttack));
        }

        private static string Describe(Attack a)
        {
            if (a == null) return "無し";
            var proj = a.m_attackProjectile != null ? a.m_attackProjectile.GetComponent<Projectile>() : null;
            GameObject hit = proj != null ? proj.m_spawnOnHit : null;
            var gp = hit != null ? hit.GetComponent<GrapplingPoint>() : null;
            return $"type={a.m_attackType} anim={a.m_attackAnimation} 装填={a.m_requiresReload} 弾={(a.m_attackProjectile != null ? a.m_attackProjectile.name : "-")} " +
                $"attack.spawnOnHit={(a.m_spawnOnHit != null ? a.m_spawnOnHit.name : "-")} spawnOnTrigger={(a.m_spawnOnTrigger != null ? a.m_spawnOnTrigger.name : "-")} " +
                $"弾.spawnOnHit={(hit != null ? hit.name : "-")} GrapplingPoint={(gp != null ? (gp.m_secondary ? "副" : "主") : "-")} 判定={IsGrapple(a)}";
        }

        public static float Remaining(Player p)
        {
            if (p == null) return 0f;
            long id = p.GetPlayerID();
            float remain = 0f;
            if (_lastHit.TryGetValue(id, out float hit))
                remain = Mathf.Max(remain, hit + GrappleConfig.Cooldown.Value - Time.time);
            // 撃った後にまだ刺さっていない（刺さったら _lastLaunch は消える）＝飛んでいる間
            if (_lastLaunch.TryGetValue(id, out float launch))
                remain = Mathf.Max(remain, launch + GrappleConfig.InFlightLock.Value - Time.time);
            return remain;
        }

        public static void MarkLaunched(Player p) => _lastLaunch[p.GetPlayerID()] = Time.time;

        /// <summary>刺さった＝待ち時間の起点。飛んでいる間の止めはここで終わる。</summary>
        public static void MarkHit(Player p)
        {
            long id = p.GetPlayerID();
            _lastHit[id] = Time.time;
            _lastLaunch.Remove(id);
            if (!_loggedHit)
            {
                _loggedHit = true;
                Plugin.Log.LogInfo($"[Everheim/グラップリングフック] 刺さったので待ち時間 {GrappleConfig.Cooldown.Value:0.#} 秒を数え始めた（外したときは数えない）");
            }
        }

        private static bool _loggedHit;

        public static void Notify(Player p, float remain)
        {
            if (Time.time - _lastMsg < 1f) return;
            _lastMsg = Time.time;
            // 🔴 MessageHud.MessageType は TopLeft / Center の2種しかない（右上の種類は無い）。左上を使う。
            p.Message(MessageHud.MessageType.TopLeft, $"グラップリングフック: あと {Mathf.CeilToInt(remain)} 秒");
        }

        public static void RemoveFall(GrapplingPoint gp)
        {
            var se = SeRef(gp);
            if (se == null) return;
            float before = se.m_fallDamageModifier;
            se.m_fallDamageModifier = 0f;
            if (!_loggedFall)
            {
                _loggedFall = true;
                Plugin.Log.LogInfo($"[Everheim/グラップリングフック] 当てた 落下の状態異常 {se.name} m_fallDamageModifier {before:0.##}→{se.m_fallDamageModifier:0.##}");
            }
        }
    }

    // 🔴 SecondaryAttacks が ObjectDB へ当て終えた後の値を見るので、後置きの最後に読む
    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class GrappleNerf_ObjectDB_Awake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance) => GrappleNerf.LogAttacks(__instance);
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class GrappleNerf_ObjectDB_CopyOtherDB
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance) => GrappleNerf.LogAttacks(__instance);
    }

    [HarmonyPatch(typeof(Attack), nameof(Attack.Start))]
    public static class GrappleNerf_Attack_Start
    {
        // 🔴 GearTweaks_Attack_Start は Postfix だけ。こちらの Prefix が false を返すと本体は走らず、
        //    あちらの Postfix は __result=false で素通りする。
        private static bool Prefix(Attack __instance, Humanoid __0, ItemDrop.ItemData weapon, ref bool __result)
        {
            try
            {
                if (!GrappleConfig.Enabled.Value || GrappleConfig.Cooldown.Value <= 0f) return true;
                if (!(__0 is Player p) || p != Player.m_localPlayer) return true;
                if (!GrappleNerf.IsGrappleWeapon(weapon)) return true;
                float remain = GrappleNerf.Remaining(p);
                if (remain <= 0f) return true;
                GrappleNerf.Notify(p, remain);
                __result = false;
                return false;
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Everheim/グラップリングフック] Attack.Start Prefix: {e}");
                return true;
            }
        }

        private static void Postfix(Attack __instance, Humanoid __0, ItemDrop.ItemData weapon, bool __result)
        {
            try
            {
                if (!__result || !GrappleConfig.Enabled.Value) return;
                if (!(__0 is Player p) || p != Player.m_localPlayer) return;
                // 待ち時間はまだ数えない（刺さったときに GrappleNerf_GrapplingPoint_Activate が数え始める）。
                if (GrappleNerf.IsGrappleWeapon(weapon)) GrappleNerf.MarkLaunched(p);
            }
            catch (Exception e) { Plugin.Log.LogError($"[Everheim/グラップリングフック] Attack.Start Postfix: {e}"); }
        }
    }

    /// <summary>
    /// フックが刺さったとき（GrapplingPoint.Activate）。
    ///   呼ばれる経路は2つ（post1.0_build25185596 を ilspycmd で逆コンパイルして確認）:
    ///     ① Projectile.SpawnOnHit が刺さった点を Instantiate した直後に Activate(m_owner) ＝本当に刺さったとき
    ///     ② GrapplingPoint.Awake → FindCharacter が、ZDO の s_owner が入っている点（読み込み直し・他人の端末）で Activate
    ///   ①のときだけ s_owner がまだ 0（Activate の中で持ち主が書く）。待ち時間は①だけで数える
    ///   （②で数えると、区画の読み込み直しで待ち時間が伸びる）。
    /// </summary>
    [HarmonyPatch(typeof(GrapplingPoint), nameof(GrapplingPoint.Activate))]
    public static class GrappleNerf_GrapplingPoint_Activate
    {
        private static readonly AccessTools.FieldRef<GrapplingPoint, ZNetView> NviewRef =
            AccessTools.FieldRefAccess<GrapplingPoint, ZNetView>("m_nview");

        private static void Prefix(GrapplingPoint __instance, Character __0, out bool __state)
        {
            __state = false;
            try
            {
                if (!(__0 is Player p) || p != Player.m_localPlayer) return;
                var nv = NviewRef(__instance);
                if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
                __state = nv.GetZDO().GetLong(ZDOVars.s_owner, 0L) == 0L;   // ①の経路＝今刺さった
            }
            catch (Exception e) { Plugin.Log.LogError($"[Everheim/グラップリングフック] Activate Prefix: {e}"); }
        }

        private static void Postfix(GrapplingPoint __instance, Character __0, bool __state)
        {
            try
            {
                if (!GrappleConfig.Enabled.Value) return;
                if (__state && __0 is Player p) GrappleNerf.MarkHit(p);
                if (!GrappleConfig.RemoveFallProtection.Value) return;
                GrappleNerf.RemoveFall(__instance);
            }
            catch (Exception e) { Plugin.Log.LogError($"[Everheim/グラップリングフック] Activate: {e}"); }
        }
    }

    /// <summary>
    /// ロープにぶら下がっている間は、落下の頂点（Character.m_maxAirAltitude）を今の高さへ戻す（作者の決裁 2026-09-25）。
    ///   落下ダメージ = Clamp01((m_maxAirAltitude - y - 4)/16)*100（Character.UpdateGroundContact）。
    ///   m_maxAirAltitude は空中で Max(m_maxAirAltitude, y) に上がるだけ（Character.UpdateMotion）なので、
    ///   何もしないと、ロープでゆっくり降りても頂点からの落下と同じダメージになる。
    ///   ぶら下がり中の判定は GrapplingPoint.Update と同じ（m_lineRenderer.enabled・m_character・所有者）。
    ///   Break で m_lineRenderer.enabled=false になり以後は戻さないので、手を離した高さからの落下ダメージになる。
    /// </summary>
    [HarmonyPatch(typeof(GrapplingPoint), "Update")]
    public static class GrappleNerf_GrapplingPoint_Update
    {
        private static readonly AccessTools.FieldRef<GrapplingPoint, Character> CharRef =
            AccessTools.FieldRefAccess<GrapplingPoint, Character>("m_character");
        private static readonly AccessTools.FieldRef<GrapplingPoint, LineRenderer> LineRef =
            AccessTools.FieldRefAccess<GrapplingPoint, LineRenderer>("m_lineRenderer");
        private static readonly AccessTools.FieldRef<GrapplingPoint, ZNetView> NviewRef =
            AccessTools.FieldRefAccess<GrapplingPoint, ZNetView>("m_nview");
        private static readonly AccessTools.FieldRef<Character, float> MaxAirRef =
            AccessTools.FieldRefAccess<Character, float>("m_maxAirAltitude");
        private static bool _logged;

        private static void Postfix(GrapplingPoint __instance)
        {
            try
            {
                if (!GrappleConfig.Enabled.Value || !GrappleConfig.RemoveFallProtection.Value) return;
                var ch = CharRef(__instance);
                if (ch == null || ch != Player.m_localPlayer) return;
                var line = LineRef(__instance);
                if (line == null || !line.enabled) return;   // Break 済み＝手を離した
                var nv = NviewRef(__instance);
                if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
                float y = ch.transform.position.y;
                float before = MaxAirRef(ch);
                MaxAirRef(ch) = y;
                if (!_logged && before - y > 4f)
                {
                    _logged = true;
                    Plugin.Log.LogInfo($"[Everheim/フック] ぶら下がり中に落下の頂点を戻した m_maxAirAltitude {before:0.#}→{y:0.#}");
                }
            }
            catch (Exception e) { Plugin.Log.LogError($"[Everheim/フック] Update: {e}"); }
        }
    }
}
