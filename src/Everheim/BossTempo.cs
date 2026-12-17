using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 281_BossTempo — トロルで直した「技の後の隙と連撃」をボスにも効かせる（2026-11-21）。
    ///
    /// 作者の言葉:「今トロルで出た問題ほとんど長老にも出そうだから、今のうちに直したい。トロルの調整で使えそうなのをこれからのボスに反映させよう。」
    ///
    /// トロルの形（TrollTempo.cs・[V-485]）をボス向けに一般化した:
    ///   ① 選び直しの待ちを縮める: 技を振り終えた後、MonsterAI.SelectBestAttack は m_updateWeaponTimer（最大1秒）が切れるまで
    ///      次の技を選ばない。この待ちを ReselectScale 倍にする（トロルの素手と同じ 0.5）。
    ///   ② 連撃: 近接の技を振り終えた瞬間に ChainChance で、今の距離で届く近接の技を1つ構え直し、間隔を明けた状態にして保つ。
    ///      届く距離なら次のフレームで振る。連撃の後は連撃しない（トロルの丸太の連撃と同じ）。
    ///      選ぶ技から外すもの: 飛び道具・咆哮（動きだけの技）・連携の除外の技（召喚・長いブレス・瞬間移動＝60_Frenzy の FrenzyExclude）・
    ///      連携の中だけの技（CanUseAttack が断る）・そのボスのアニメーションに無い動きの技。
    ///   ③ 後隙を速く流す（BossRecover・2026-11-21 作者「平時も当たった後の動きを速くして」）: 最後の当たりの後の動きを RecoverSpeed（2）倍。
    ///   連携（60_Frenzy・57_Combo）が走っている間は何もしない（連携は自分で後隙を切る）。
    ///
    /// トロルの残り2つの直しは、ボスには入れていない（理由は DECISIONS の同じ日の項目）:
    ///   ・はめ対策のワープ・回復: ボスは 277_AntiCheese の対象外で、ボスを移す・回復させる処理は BossGate（プレイヤーが死んだとき）と
    ///     EpicBossFights の自己回復の技だけ（どちらも見える仕掛け）。
    ///   ・距離で技を選ぶ: 長老は近い間合い（6.7m 以内）で近接の技を選んでいた（combat_probe gd_king_scream_20261111_*）。
    ///
    /// 走るのはボスの持ち主の端末。値はサーバーから配る。
    /// </summary>
    internal static class BossTempoConfig
    {
        public const string Section = "281_BossTempo";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Bosses;
        public static ConfigEntry<float> ReselectScale, ChainChance, HoldSec, RecoverSpeed;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "ボスの技の後の隙を詰め、たまに近接の技を続けて出す（トロルの直しをボスへ）。");
            Bosses = c.Bind(Section, "Bosses", "Bonemass,GoblinKing,SeekerQueen,Fader",
                "対象のボス（prefab 名のカンマ区切り）。モデル（Dragon）は飛ぶ間の技があるので既定では入れない。");
            ReselectScale = c.Bind(Section, "ReselectScale", 0.5f,
                new ConfigDescription("技を振り終えた後、次の技を選び直すまでの待ち（バニラは最大1秒）の倍率。1 でバニラのまま。",
                    new AcceptableValueRange<float>(0f, 1f)));
            ChainChance = c.Bind(Section, "ChainChance", 0.3f,
                new ConfigDescription("近接の技を振り終えた瞬間に、届く近接の技を続けて出す確率。0 で連撃なし（トロルの丸太は 0.5）。",
                    new AcceptableValueRange<float>(0f, 1f)));
            HoldSec = c.Bind(Section, "HoldSec", 2f,
                new ConfigDescription("連撃で構え直した技を、振るまで保つ最長の秒。", new AcceptableValueRange<float>(0.5f, 6f)));

            // 2026-11-21 作者「平時も当たった後の動きを速くして」
            RecoverSpeed = c.Bind(Section, "RecoverSpeed", 2f,
                new ConfigDescription("平時に、技の最後の当たりの後の動き（後隙）を流す速さの倍率。1 でバニラのまま。連携（60_Frenzy）の間は FrenzyFastRecover（6）が効く。",
                    new AcceptableValueRange<float>(1f, 6f)));
            ServerConfig.Register("btmRec", () => ServerConfig.Num(RecoverSpeed.Value));
            ServerConfig.Register("btmOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("btmWho", () => Bosses.Value);
            ServerConfig.Register("btmResel", () => ServerConfig.Num(ReselectScale.Value));
            ServerConfig.Register("btmChain", () => ServerConfig.Num(ChainChance.Value));
            ServerConfig.Register("btmHold", () => ServerConfig.Num(HoldSec.Value));
        }
    }

    internal static class BossTempo
    {
        internal const string Tag = "[Everheim/ボスの間合い]";

        private sealed class State
        {
            public bool Checked, Target;
            public ZNetView View;
            public bool WasInAttack;
            public ItemDrop.ItemData Item;
            public float StartAt;
            public bool Chained, ChainNext;
            public ItemDrop.ItemData ChainItem;
        }

        private static readonly ConditionalWeakTable<MonsterAI, State> States = new ConditionalWeakTable<MonsterAI, State>();
        private static readonly AccessTools.FieldRef<MonsterAI, float> WeaponTimer = AccessTools.FieldRefAccess<MonsterAI, float>("m_updateWeaponTimer");
        private static readonly List<ItemDrop.ItemData> Pick = new List<ItemDrop.ItemData>();
        internal static int Chains, Ends;

        private static bool On => BossTempoConfig.Enabled != null && ServerConfig.GetInt("btmOn", BossTempoConfig.Enabled.Value ? 1 : 0) == 1;

        private static bool Listed(string prefab)
        {
            foreach (string s in ServerConfig.GetString("btmWho", BossTempoConfig.Bosses.Value).Split(','))
                if (s.Trim() == prefab) return true;
            return false;
        }

        public static void AfterUpdateAI(MonsterAI ai)
        {
            State s = States.GetOrCreateValue(ai);
            if (!s.Checked)
            {
                s.Checked = true;
                Character c = ai.GetComponent<Character>();
                s.Target = c != null && c.IsBoss() && ai.GetComponent<Humanoid>() != null && Listed(Utils.GetPrefabName(ai.gameObject));
                s.View = ai.GetComponent<ZNetView>();
            }
            if (!s.Target || s.View == null || !s.View.IsValid() || !s.View.IsOwner()) return;
            Humanoid h = ai.GetComponent<Humanoid>();
            if (h == null || h.IsDead()) return;

            bool inAtk = h.InAttack();
            if (inAtk && !s.WasInAttack)
            {
                s.Item = h.GetCurrentWeapon();
                s.StartAt = Time.time;
                s.Chained = s.ChainNext && s.Item != null && s.Item == s.ChainItem;
                s.ChainNext = false;
                s.ChainItem = null;
            }
            else if (!inAtk && s.WasInAttack)
            {
                OnAttackEnd(ai, h, s);
            }
            s.WasInAttack = inAtk;
        }

        private static bool IsMelee(ItemDrop.ItemData it)
        {
            Attack a = it?.m_shared?.m_attack;
            if (a == null || string.IsNullOrEmpty(a.m_attackAnimation)) return false;
            return a.m_attackType != Attack.AttackType.Projectile && a.m_attackType != Attack.AttackType.None && a.m_attackProjectile == null;
        }

        private static HashSet<string> Excluded(string who)
        {
            var ex = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string x in ServerConfig.GetString("frzEx", FrenzyConfig.Exclude.Value).Split(','))
                if (x.Trim().Length > 0) ex.Add(x.Trim());
            string roar = Frenzy.RoarFor(who);
            if (roar.Length > 0) ex.Add(roar);
            return ex;
        }

        private static string NameOf(ItemDrop.ItemData it) => it?.m_dropPrefab != null ? it.m_dropPrefab.name : (it?.m_shared?.m_name ?? "-");

        private static void OnAttackEnd(MonsterAI ai, Humanoid h, State s)
        {
            if (!On) return;
            Ends++;
            string who = Utils.GetPrefabName(h.gameObject);
            string done = NameOf(s.Item);
            bool combo = Combo.IsRunning(h);

            // ① 選び直しの待ちを縮める（連携の最中は連携が自分で切るので触らない）
            if (!combo)
            {
                float k = ServerConfig.GetFloat("btmResel", BossTempoConfig.ReselectScale.Value);
                ref float t = ref WeaponTimer(ai);
                if (k < 1f && t > 0f) t *= Mathf.Max(0f, k);
            }

            FirstN.Log("btm_end_" + who, 40,
                $"{Tag} {who}: 技の終わり {done}（始めから {ServerConfig.Num(Time.time - s.StartAt)} 秒）" + (s.Chained ? "・連撃" : "") + (combo ? "・連携の中" : ""));

            // ② 連撃
            if (combo || s.Chained || !IsMelee(s.Item)) return;
            float p = ServerConfig.GetFloat("btmChain", BossTempoConfig.ChainChance.Value);
            if (p <= 0f || UnityEngine.Random.value >= p) return;
            Character tgt = ai.GetTargetCreature();
            if (tgt == null || tgt.IsDead()) return;

            Vector3 d = tgt.transform.position - h.transform.position;
            d.y = 0f;
            float dist = Mathf.Max(0f, d.magnitude - tgt.GetRadius());
            HashSet<string> ex = Excluded(who);
            Inventory inv = h.GetInventory();
            if (inv == null) return;

            Pick.Clear();
            ItemDrop.ItemData same = null;
            foreach (ItemDrop.ItemData it in inv.GetAllItems())
            {
                if (it == null || !it.IsWeapon() || !IsMelee(it) || ex.Contains(NameOf(it))) continue;
                ItemDrop.ItemData.SharedData sh = it.m_shared;
                if (dist > sh.m_aiAttackRange || dist < sh.m_aiAttackRangeMin) continue;
                if (!Frenzy.HasAnim(h, sh.m_attack.m_attackAnimation)) continue;
                if (!ai.CanUseAttack(it)) continue;   // 体力の門・連携の中だけの技はここで落ちる（間隔は見ない）
                if (it == s.Item) { same = it; continue; }
                Pick.Add(it);
            }
            if (Pick.Count == 0 && same != null) Pick.Add(same);   // 届く近接が今の技しか無ければ、同じ技を続ける
            if (Pick.Count == 0) return;

            ItemDrop.ItemData use = Pick[UnityEngine.Random.Range(0, Pick.Count)];
            use.m_lastAttackTime = Time.time - use.m_shared.m_aiAttackInterval - 0.1f;
            h.EquipItem(use, true);
            float hold = ServerConfig.GetFloat("btmHold", BossTempoConfig.HoldSec.Value);
            Humanoid_EquipBestWeapon_TrollUnarmed.SetHold(h, use, hold);   // 振るまでバニラの選び直しを飛ばす（トロルと同じ保ち方）
            s.ChainNext = true;
            s.ChainItem = use;
            Chains++;
            FirstN.Log("btm_chain_" + who, 30, $"{Tag} {who}: 連撃 {done} → {NameOf(use)}（距離 {ServerConfig.Num(dist)}m・候補 {Pick.Count}）");
        }
    }

    /// <summary>
    /// 平時の後隙を速く流す（2026-11-21 作者「平時も当たった後の動きを速くして」）。連携（Frenzy.OnTrigger / Tick）と同じ形:
    /// 当たりの合図の後、今の動きにこの後の当たりの合図が無ければ後隙に入ったと印を付け、攻撃が終わるまで Animator の速さを RecoverSpeed 倍にする。
    /// ほかの技の速さの処理（女王・モデルの技）を上書きしないよう、今の速さに掛ける。連携の最中は連携に任せる。
    /// </summary>
    internal static class BossRecover
    {
        private sealed class R
        {
            public bool Checked, Target;
            public ZNetView View;
            public bool On;
            public float From, SpeedSet = -1f, SpeedBase = 1f, Factor = 1f;
            public string Clip = "";
        }

        private static readonly ConditionalWeakTable<Humanoid, R> States = new ConditionalWeakTable<Humanoid, R>();
        private static readonly AccessTools.FieldRef<Character, Animator> Anim = AccessTools.FieldRefAccess<Character, Animator>("m_animator");
        private static readonly AccessTools.FieldRef<Humanoid, Attack> CurAttack = AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");
        private static readonly AccessTools.FieldRef<Attack, int> BurstsFired = AccessTools.FieldRefAccess<Attack, int>("m_projectileBurstsFired");

        private static R Get(Humanoid h)
        {
            R r = States.GetOrCreateValue(h);
            if (!r.Checked)
            {
                r.Checked = true;
                r.Target = h.IsBoss() && BossTempoListed(Utils.GetPrefabName(h.gameObject));
                r.View = h.GetComponent<ZNetView>();
            }
            return r;
        }

        private static bool BossTempoListed(string prefab)
        {
            foreach (string s in ServerConfig.GetString("btmWho", BossTempoConfig.Bosses.Value).Split(','))
                if (s.Trim() == prefab) return true;
            return false;
        }

        private static bool Owner(R r) => r.View != null && r.View.IsValid() && r.View.IsOwner();

        private static bool Enabled => BossTempoConfig.Enabled != null && ServerConfig.GetInt("btmOn", BossTempoConfig.Enabled.Value ? 1 : 0) == 1;

        public static void OnTrigger(Humanoid h)
        {
            if (h == null || !Enabled) return;
            R r = Get(h);
            if (!r.Target || !Owner(r) || r.On || Combo.IsRunning(h)) return;
            Animator an = Anim(h);
            if (an == null) return;
            AnimatorClipInfo[] ci = an.GetCurrentAnimatorClipInfo(0);
            if (ci.Length == 0 || ci[0].clip == null) return;
            AnimationClip clip = ci[0].clip;
            if (("|" + FrenzyConfig.ChainClips.Value + "|").Contains("|" + clip.name + "|")) return;
            float t = (an.GetCurrentAnimatorStateInfo(0).normalizedTime % 1f) * clip.length;
            foreach (AnimationEvent e in clip.events)
                if ((e.functionName == "OnAttackTrigger" || e.functionName == "Hit") && e.time > t + 0.02f) return;   // まだ当たりの合図が残っている
            r.On = true;
            r.From = Time.time;
            r.SpeedSet = -1f;
            r.Clip = clip.name;
            r.Factor = Mathf.Clamp(ServerConfig.GetFloat("btmRec", BossTempoConfig.RecoverSpeed.Value), 1f, 6f);
        }

        public static void Tick(Humanoid h)
        {
            if (!States.TryGetValue(h, out R r) || !r.On) return;
            Animator an = Anim(h);
            bool live = h.InAttack() && !Combo.IsRunning(h) && !h.IsDead();
            if (!live || an == null)
            {
                if (an != null && r.SpeedSet >= 0f && an.speed >= 0.01f && Mathf.Abs(an.speed - r.SpeedSet) < 0.001f) an.speed = r.SpeedBase;
                FirstN.Log("btm_rec_" + Utils.GetPrefabName(h.gameObject), 40,
                    $"{BossTempo.Tag} {Utils.GetPrefabName(h.gameObject)}: 後隙 {ServerConfig.Num(Time.time - r.From)} 秒（動き {r.Clip}・速さ ×{ServerConfig.Num(r.Factor)}）");
                r.On = false;
                r.SpeedSet = -1f;
                return;
            }
            if (r.Factor <= 1.001f) return;   // 1 なら測るだけ
            Attack a = CurAttack(h);
            if (a != null && a.m_projectileBursts > 1 && BurstsFired(a) < a.m_projectileBursts) return;   // 飛び道具を撃ち切るまで待つ
            if (an.speed < 0.01f) return;   // 当たりの一瞬止め
            float cur = an.speed;
            if (r.SpeedSet < 0f || Mathf.Abs(cur - r.SpeedSet) > 0.001f) r.SpeedBase = cur;
            float want = r.SpeedBase * r.Factor;
            an.speed = want;
            r.SpeedSet = want;
        }
    }

    [HarmonyPatch(typeof(Attack), "OnAttackTrigger")]
    internal static class Attack_OnAttackTrigger_BossRecover
    {
        private static readonly AccessTools.FieldRef<Attack, Humanoid> Who = AccessTools.FieldRefAccess<Attack, Humanoid>("m_character");

        private static void Postfix(Attack __instance)
        {
            try { BossRecover.OnTrigger(Who(__instance)); }
            catch (Exception e) { FirstN.Log("btm_rec_trig_err", 3, $"{BossTempo.Tag} 当たりの合図の処理で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.CustomFixedUpdate))]
    internal static class Character_CustomFixedUpdate_BossRecover
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Character __instance)
        {
            try { if (__instance is Humanoid h) BossRecover.Tick(h); }
            catch (Exception e) { FirstN.Log("btm_rec_tick_err", 3, $"{BossTempo.Tag} 後隙の処理で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(MonsterAI), nameof(MonsterAI.UpdateAI))]
    internal static class MonsterAI_UpdateAI_BossTempo
    {
        private static void Postfix(MonsterAI __instance)
        {
            try { BossTempo.AfterUpdateAI(__instance); }
            catch (Exception e) { FirstN.Log("btm_err", 3, $"{BossTempo.Tag} 落ちた: {e.Message}"); }
        }
    }
}
