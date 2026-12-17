using System.Collections.Generic;
using System;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **クリーチャーが「どんなモーションを持っているか」を実測する**（検証専用・既定は無効）。
    ///
    /// なぜ要るか（2026-09-12・作者の「長老に蹴り上げ／掴みモーションを足したい」から）:
    ///   攻撃のモーションは `Attack::m_attackAnimation`（**String**）で指定され、
    ///   当たり判定は `Attack::m_animEvent`（`CharacterAnimEvent`）＝**アニメーションイベントから発火**する。
    ///   ⇒ **Animator に無いステート名を書いても、何も再生されず当たり判定も出ない。**
    ///   だから「そのクリーチャーが実際に何を持っているか」を先に知らないと、設計が全部空振りする。
    ///
    /// 何を出すか:
    ///   1. `Humanoid::m_defaultItems`（`GameObject[]`・Public）＝そのクリーチャーの攻撃一式
    ///      各アイテムの `ItemDrop.m_itemData.m_shared.m_attack.m_attackAnimation` が**モーション名**
    ///   2. `Animator.runtimeAnimatorController.animationClips` ＝ **使えるアニメーションの全在庫**
    ///      🔴 ここに `m_defaultItems` で使われていないクリップがあれば、**眠っているモーション**。
    ///   3. `Character::m_health` / `m_faction` / `m_damageModifiers`
    ///
    /// 🔴 **ワールド生成が要らない。** `ZNetScene::m_prefabs` は起動直後に揃うので、
    ///   専用サーバーを起動してログを読むだけで済む（ダンジョンのベンチ 9 分とは別物）。
    /// </summary>
    internal static class BossProbeConfig
    {
        public const string Section = "49_BossProbe";

        public static ConfigEntry<string> ProbeCreatures;

        public static void Bind(ConfigFile config)
        {
            ProbeCreatures = config.Bind(
                Section, "ProbeCreatures", "",
                "モーションを調べたいクリーチャーの prefab 名（カンマ区切り・部分一致）。空なら何もしない。\n" +
                "\n" +
                "例: `gd_king, Eikthyr, Bonemass, Troll, Deathsquito`\n" +
                "🔴 **検証専用。** 実運用では空にしておく（起動ログが膨らむだけなので害はないが、無駄）。");
        }
    }

    /// <summary>
    /// 起動時（`ZNetScene.Awake` の後）に、名前が一致した prefab のモーション在庫を吐く。
    /// </summary>
    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_BossProbe
    {
        // 🔴 **この Postfix は MotionPack / BossFights より先に走ることがある**（[V-092]）。
        //    そのため在庫一覧が「Everheim 適用前」になることがある（長老が 6 種と出るが実際は 10 種）。
        //    `[HarmonyPriority(Priority.Last)]` で最後に回そうとしたが、**付けると走らなくなった**
        //    （原因未特定・2026-09-13）。順序は諦めて、数える道具の側で対処している
        //    （`tools/motion_slots.py` は `boss_slots_everheim.txt` を既定入力にしてある）。
        private static void Postfix(ZNetScene __instance)
        {
            string raw = BossProbeConfig.ProbeCreatures != null
                ? BossProbeConfig.ProbeCreatures.Value
                : "";
            if (string.IsNullOrEmpty(raw) || __instance == null || __instance.m_prefabs == null)
                return;

            string[] needles = raw.Split(',');
            int hits = 0;

            try
            {
                for (int i = 0; i < __instance.m_prefabs.Count; i++)
                {
                    GameObject go = __instance.m_prefabs[i];
                    if (go == null)
                        continue;

                    Character ch = go.GetComponent<Character>();
                    if (ch == null)
                        continue;   // クリーチャーだけを見る

                    bool match = false;
                    for (int n = 0; n < needles.Length; n++)
                    {
                        string needle = needles[n].Trim();
                        if (needle.Length == 0)
                            continue;
                        if (string.Equals(go.name, needle, StringComparison.OrdinalIgnoreCase))
                        {
                            match = true;   // 完全一致を優先（Troll で TrollArmor 等を拾わないため）
                            break;
                        }
                        if (go.name.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                            match = true;
                    }
                    if (!match)
                        continue;

                    hits++;
                    DumpCreature(go, ch);
                }

                Plugin.Log.LogInfo(
                    $"[Everheim/boss] クリーチャー調査: '{raw}' に一致したのは {hits} 件 / 全 {__instance.m_prefabs.Count} 件。");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim/boss] 調査に失敗した: {e.Message}");
            }
        }

        private static void DumpCreature(GameObject go, Character ch)
        {
            Plugin.Log.LogInfo("[Everheim/boss] ================ " + go.name + " ================");
            Plugin.Log.LogInfo(
                $"[Everheim/boss] {go.name}: HP={ServerConfig.Num(ch.m_health)} " +
                $"faction={ch.m_faction} boss={ch.IsBoss()}");

            // --- 1. 攻撃一式（= 実際に使われているモーション） ---
            Humanoid hum = go.GetComponent<Humanoid>();
            if (hum != null && hum.m_defaultItems != null)
            {
                Plugin.Log.LogInfo($"[Everheim/boss] {go.name}: 攻撃 {hum.m_defaultItems.Length} 種");
                for (int d = 0; d < hum.m_defaultItems.Length; d++)
                {
                    GameObject item = hum.m_defaultItems[d];
                    if (item == null)
                    {
                        Plugin.Log.LogInfo($"[Everheim/boss]   [{d}] (null)");
                        continue;
                    }
                    Plugin.Log.LogInfo("[Everheim/boss]   " + DescribeAttackItem(d, item));
                    DumpProjectile(item);
                }
            }
            else
            {
                Plugin.Log.LogInfo($"[Everheim/boss] {go.name}: Humanoid が無い（攻撃アイテム方式ではない）");
            }

            // 🔴 トロルのように `m_defaultItems` が空で、武器を**抽選**で持つクリーチャーがいる。
            //    ここを見ないと「攻撃 0 種」に見えてしまう（実測で踏んだ）。
            if (hum != null)
            {
                DumpArray(go.name, "randomWeapon", hum.m_randomWeapon);
                DumpArray(go.name, "randomShield", hum.m_randomShield);

                if (hum.m_randomSets != null)
                {
                    for (int s = 0; s < hum.m_randomSets.Length; s++)
                    {
                        Humanoid.ItemSet set = hum.m_randomSets[s];
                        if (set == null)
                            continue;
                        DumpArray(go.name, "randomSet[" + set.m_name + "]", set.m_items);
                    }
                }
            }

            // --- 2. アニメーションの全在庫 ---
            // 🔴 Animator は子オブジェクトに付いていることがある。非アクティブも拾う。
            Animator anim = go.GetComponentInChildren<Animator>(true);
            if (anim == null)
            {
                Plugin.Log.LogInfo($"[Everheim/boss] {go.name}: 🔴 Animator が見つからない");
                return;
            }

            RuntimeAnimatorController rac = anim.runtimeAnimatorController;
            if (rac == null)
            {
                Plugin.Log.LogInfo($"[Everheim/boss] {go.name}: 🔴 AnimatorController が null");
                return;
            }

            Plugin.Log.LogInfo($"[Everheim/boss] {go.name}: controller={rac.name}");

            try
            {
                AnimationClip[] clips = rac.animationClips;
                if (clips != null)
                {
                    var sb = new StringBuilder();
                    for (int c = 0; c < clips.Length; c++)
                    {
                        if (clips[c] == null)
                            continue;
                        if (sb.Length > 0) sb.Append(", ");
                        sb.Append(clips[c].name);

                        // 行が長くなりすぎるので、適当なところで折る。
                        if (sb.Length > 300)
                        {
                            Plugin.Log.LogInfo($"[Everheim/boss]   clips: {sb}");
                            sb.Length = 0;
                        }
                    }
                    if (sb.Length > 0)
                        Plugin.Log.LogInfo($"[Everheim/boss]   clips: {sb}");

                    Plugin.Log.LogInfo(
                        $"[Everheim/boss] {go.name}: アニメーション在庫 {clips.Length} 本");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogInfo($"[Everheim/boss] {go.name}: clips を読めなかった: {e.Message}");
            }

            // --- 2b. 🔴 クリップに刺さったアニメーションイベント ---
            // ダメージは `Attack::m_animEvent`（CharacterAnimEvent）＝**クリップのイベントから発火**する。
            // ⇒ **イベントが無いクリップは、再生されても当たり判定が出ない。**
            //
            // CharacterAnimEvent の public 無引数メソッド（IL で確認・`assembly_valheim_1.0.txt`）:
            //   Hit / OnAttackTrigger / Chain / ResetChain / GPower /
            //   Jump / Land / Die / DodgeMortal / TakeOff / TrailOn / TrailOff
            //
            // 🔴 **どれが当たり判定かは決め打ちしない。**
            //   全部出して、**現に効いている攻撃のクリップと見比べる**のが判定方法。
            //   同じイベント構成なら「使える」、空なら「鳴るだけ」。
            try
            {
                AnimationClip[] ec = rac.animationClips;
                int withEvents = 0;
                var noEv = new StringBuilder();
                if (ec != null)
                {
                    for (int c = 0; c < ec.Length; c++)
                    {
                        if (ec[c] == null)
                            continue;

                        AnimationEvent[] evs = ec[c].events;
                        if (evs == null || evs.Length == 0)
                        {
                            if (noEv.Length > 0) noEv.Append(", ");
                            noEv.Append(ec[c].name);
                            continue;
                        }

                        withEvents++;
                        var sbe = new StringBuilder();
                        for (int k = 0; k < evs.Length; k++)
                        {
                            if (sbe.Length > 0) sbe.Append(", ");
                            sbe.Append(evs[k].functionName);
                            sbe.Append("@");
                            sbe.Append(evs[k].time.ToString("0.00"));
                        }
                        Plugin.Log.LogInfo($"[Everheim/boss]   ev {ec[c].name}: {sbe}");
                    }

                    Plugin.Log.LogInfo(
                        $"[Everheim/boss] {go.name}: イベント付き {withEvents} 本 / 全 {ec.Length} 本");
                    if (noEv.Length > 0)
                        Plugin.Log.LogInfo($"[Everheim/boss]   ev無し(当たらない): {noEv}");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogInfo($"[Everheim/boss] {go.name}: events を読めなかった: {e.Message}");
            }

            // --- 3. Animator のパラメータ（トリガー名）---
            // 🔴 prefab の Animator は初期化されていないことがあり、空で返る場合がある。
            //    空でも失敗ではない（clips の方が確実な在庫）。
            try
            {
                AnimatorControllerParameter[] ps = anim.parameters;
                if (ps != null && ps.Length > 0)
                {
                    var sb = new StringBuilder();
                    for (int p = 0; p < ps.Length; p++)
                    {
                        if (sb.Length > 0) sb.Append(", ");
                        sb.Append(ps[p].name).Append('(').Append(ps[p].type).Append(')');
                        if (sb.Length > 300)
                        {
                            Plugin.Log.LogInfo($"[Everheim/boss]   params: {sb}");
                            sb.Length = 0;
                        }
                    }
                    if (sb.Length > 0)
                        Plugin.Log.LogInfo($"[Everheim/boss]   params: {sb}");
                }
                else
                {
                    // 🔴 prefab の Animator は初期化されていないので params が空で返る。
                    //    一時的に実体化して読む。
                    DumpParametersViaTempInstance(go);
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogInfo($"[Everheim/boss] {go.name}: params を読めなかった: {e.Message}");
            }
        }

        /// <summary>抽選で持つ武器の配列を1本ずつ吐く。</summary>
        private static void DumpArray(string owner, string label, GameObject[] arr)
        {
            if (arr == null || arr.Length == 0)
                return;

            Plugin.Log.LogInfo($"[Everheim/boss] {owner}: {label} {arr.Length} 件");
            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i] == null)
                    continue;
                Plugin.Log.LogInfo("[Everheim/boss]   " + DescribeAttackItem(i, arr[i]));
            }
        }

        /// <summary>
        /// 🔴 **prefab を一時的に実体化して、Animator の「トリガー名の一覧」を読む。**
        ///
        /// なぜ要るか:
        ///   `Attack::m_attackAnimation` は最終的に `ZSyncAnimation::SetTrigger(String)` へ渡り、
        ///   そこから `ZNetView::InvokeRPC(Everybody, "SetTrigger", name)` で全員の
        ///   `Animator.SetTrigger(name)` になる（IL で確認）。
        ///   ⇒ **トリガー名は「アニメーションのクリップ名」ではない。**
        ///      `clips` に `Mutant Swiping 2` があっても、それを呼ぶトリガーが無ければ再生できない。
        ///      「眠っているモーションを起こせるか」は**この一覧にしか答えが無い**。
        ///
        /// 🔴 **`ZNetView::m_forceDisableInit`（Public, Static）を立ててから実体化する。**
        ///   これを立てないと `ZNetView` が ZDO を作ってしまい、
        ///   **測るためだけの幽霊がワールドに残る**（セーブにも載る）。
        ///   立てておくと ZNetView は初期化を飛ばすので、純粋な見た目だけの複製になる。
        /// </summary>
        private static void DumpParametersViaTempInstance(GameObject prefab)
        {
            bool prev = ZNetView.m_forceDisableInit;
            GameObject temp = null;

            try
            {
                ZNetView.m_forceDisableInit = true;
                temp = UnityEngine.Object.Instantiate(prefab, new Vector3(0f, -5000f, 0f), Quaternion.identity);

                Animator anim = temp.GetComponentInChildren<Animator>(true);
                if (anim == null)
                {
                    Plugin.Log.LogInfo($"[Everheim/boss] {prefab.name}: 実体化しても Animator が無い");
                    return;
                }

                AnimatorControllerParameter[] ps = anim.parameters;
                if (ps == null || ps.Length == 0)
                {
                    Plugin.Log.LogInfo($"[Everheim/boss] {prefab.name}: 🔴 実体化しても params が空");
                    return;
                }

                // トリガーだけを別に出す。**攻撃に使えるのはトリガーだけ**なので、ここが本体。
                var trig = new StringBuilder();
                var other = new StringBuilder();
                for (int p = 0; p < ps.Length; p++)
                {
                    StringBuilder t = ps[p].type == AnimatorControllerParameterType.Trigger ? trig : other;
                    if (t.Length > 0) t.Append(", ");
                    t.Append(ps[p].name);
                    if (ps[p].type != AnimatorControllerParameterType.Trigger)
                        t.Append('(').Append(ps[p].type).Append(')');
                }

                Plugin.Log.LogInfo($"[Everheim/boss] {prefab.name}: 🔴 トリガー: {trig}");
                Plugin.Log.LogInfo($"[Everheim/boss] {prefab.name}:    その他: {other}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogInfo($"[Everheim/boss] {prefab.name}: 実体化して読めなかった: {e.Message}");
            }
            finally
            {
                if (temp != null)
                    UnityEngine.Object.DestroyImmediate(temp);
                ZNetView.m_forceDisableInit = prev;
            }
        }

        /// <summary>攻撃の飛び道具（Aoe・Projectile）と、それが付ける状態異常の中身を、値の入っている欄だけ書く（2026-11-11 シャーマンの回復が割合か固定かを見るため）。</summary>
        private static void DumpProjectile(GameObject item)
        {
            try
            {
                ItemDrop id = item.GetComponent<ItemDrop>();
                GameObject proj = id != null ? id.m_itemData.m_shared.m_attack.m_attackProjectile : null;
                if (proj == null) return;
                foreach (Component c in proj.GetComponentsInChildren<Component>(true))
                {
                    if (!(c is Aoe) && !(c is Projectile)) continue;
                    Plugin.Log.LogInfo($"[Everheim/boss]     {proj.name}/{c.GetType().Name}: {Fields(c)}");
                    string se = c is Aoe a ? a.m_statusEffect : (c as Projectile)?.m_statusEffect;
                    if (!string.IsNullOrEmpty(se)) { PendingSE.Add(se); DumpPendingSE(); }
                }
            }
            catch (Exception e) { Plugin.Log.LogInfo("[Everheim/boss]     飛び道具を読めなかった: " + e.Message); }
        }

        internal static readonly HashSet<string> PendingSE = new HashSet<string>();

        /// <summary>覚えておいた状態異常の中身を書く。ObjectDB が揃う前なら、揃った後（ObjectDB.Awake の後置き）にもう一度呼ばれる。</summary>
        internal static void DumpPendingSE()
        {
            if (PendingSE.Count == 0 || ObjectDB.instance == null || ObjectDB.instance.m_StatusEffects == null || ObjectDB.instance.m_StatusEffects.Count == 0) return;
            foreach (string se in new List<string>(PendingSE))
            {
                StatusEffect s = ObjectDB.instance.GetStatusEffect(se.GetStableHashCode());
                Plugin.Log.LogInfo($"[Everheim/boss]       SE {se}: {(s != null ? s.GetType().Name + " " + Fields(s) : "(ObjectDB に無い)")}");
                PendingSE.Remove(se);
            }
        }

        private static string Fields(object o)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var f in o.GetType().GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                object v = f.GetValue(o);
                if (v == null) continue;
                if (v is float fl && fl == 0f) continue;
                if (v is int it && it == 0) continue;
                if (v is bool bo && !bo) continue;
                if (v is string st && st.Length == 0) continue;
                if (v is HitData.DamageTypes dt) { string ds = dt.ToString(); sb.Append(f.Name).Append('=').Append(ds).Append(' '); continue; }
                if (!(v is float || v is int || v is bool || v is string || v is Enum)) continue;
                sb.Append(f.Name).Append('=').Append(v).Append(' ');
            }
            return sb.ToString();
        }

        /// <summary>攻撃アイテム1つを1行にする。**モーション名がここで出る。**</summary>
        private static string DescribeAttackItem(int index, GameObject item)
        {
            var sb = new StringBuilder();
            sb.Append('[').Append(index).Append("] ").Append(item.name);

            ItemDrop drop = item.GetComponent<ItemDrop>();
            if (drop == null || drop.m_itemData == null || drop.m_itemData.m_shared == null)
            {
                sb.Append(" (ItemDrop が無い)");
                return sb.ToString();
            }

            ItemDrop.ItemData.SharedData sh = drop.m_itemData.m_shared;
            Attack atk = sh.m_attack;

            if (atk == null)
            {
                sb.Append(" (Attack が無い)");
                return sb.ToString();
            }

            sb.Append("  anim='").Append(atk.m_attackAnimation).Append('\'');
            sb.Append(" type=").Append(atk.m_attackType);
            sb.Append(" range=").Append(ServerConfig.Num(atk.m_attackRange));
            sb.Append(" angle=").Append(ServerConfig.Num(atk.m_attackAngle));
            sb.Append(" height=").Append(ServerConfig.Num(atk.m_attackHeight));
            sb.Append(" chain=").Append(atk.m_attackChainLevels);
            sb.Append(" randAnims=").Append(atk.m_attackRandomAnimations);
            sb.Append(" force=").Append(ServerConfig.Num(atk.m_forceMultiplier));

            // 🔴 **AI が「どの技をいつ使うか」を決める値**（[V-092] で調べた）。
            //    `Humanoid::EquipBestWeapon` は候補を3つのリストに仕分けてから `Random.Range` で選ぶが、
            //    `prio`（m_aiPrioritized）が true のものは**候補を見る前に即決**される。
            //    ⇒ 技の順番が読めてしまう原因はここ。
            sb.Append(" 間隔=").Append(ServerConfig.Num(sh.m_aiAttackInterval)).Append('s');
            if (sh.m_aiPrioritized) sb.Append(" 🔴prio");
            if (sh.m_aiPrioritizedIfAngleCheckValid) sb.Append(" prioIfAngle");
            if (sh.m_aiMaxHealthPercentage < 1f)
                sb.Append(" 体力").Append(ServerConfig.Num(sh.m_aiMaxHealthPercentage * 100f)).Append("%以下");
            if (sh.m_aiMinHealthPercentage > 0f)
                sb.Append(" 体力").Append(ServerConfig.Num(sh.m_aiMinHealthPercentage * 100f)).Append("%以上");

            if (atk.m_attackProjectile != null)
                sb.Append(" proj=").Append(atk.m_attackProjectile.name)
                  .Append(" x").Append(atk.m_projectiles)
                  .Append(" bursts=").Append(atk.m_projectileBursts);

            HitData.DamageTypes dmg = sh.m_damages;
            sb.Append(" dmg=").Append(ServerConfig.Num(dmg.m_damage));
            if (dmg.m_blunt > 0) sb.Append("/打").Append(ServerConfig.Num(dmg.m_blunt));
            if (dmg.m_slash > 0) sb.Append("/斬").Append(ServerConfig.Num(dmg.m_slash));
            if (dmg.m_pierce > 0) sb.Append("/刺").Append(ServerConfig.Num(dmg.m_pierce));
            if (dmg.m_fire > 0) sb.Append("/火").Append(ServerConfig.Num(dmg.m_fire));
            if (dmg.m_poison > 0) sb.Append("/毒").Append(ServerConfig.Num(dmg.m_poison));
            if (dmg.m_spirit > 0) sb.Append("/霊").Append(ServerConfig.Num(dmg.m_spirit));

            return sb.ToString();
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_BossProbeSE
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix() { try { ZNetScene_Awake_BossProbe.DumpPendingSE(); } catch (System.Exception) { } }
    }
}
