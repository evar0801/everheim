using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 277_AntiCheese — トロルなどの大きなモブをはめられないようにする（2026-11-19）。
    ///
    /// 作者の言葉:「task8にかんして、そもそも攻撃すらできていない時があるから、投げを増やすだけじゃ足りない。
    ///   挟まりから強制的に押し出そう。⑤を強く設定して、→①④でいこう。」
    ///   （計画は docs/design/big_mob_anti_cheese.md。⑤抜ける・①投げ・④守る）
    ///
    /// 見分け方（モンスターを持つ端末で、0.5秒ごと）— 次の3つが揃ったら「はめられている」:
    ///   1. 狙っている相手がプレイヤーで、直近 WindowSec 秒にプレイヤーから傷を受けている
    ///   2. 直近 WindowSec 秒に自分の攻撃が1度も当たっていない（盾で受けられたのは当たりに数える）
    ///   3. 相手が水平 FarMeters より遠いのに StuckSec 秒のあいだ StuckMeters 未満しか動けていない、または相手が真上の高所にいる（高さの差 HighMeters 以上・水平 10m 以内）
    ///   ⇒ 追いかけて走っているとき（弓で引き撃ちされている）と、近くで止まって殴り合っているときは 3 が満たされないので拾わない。
    ///
    /// 反応: ① 投げだけ。はめられている間は、投げ物の技（トロルの投石など）を持っていればそれを優先して選ぶ。
    ///   ボス・飼いならしたものは対象外。木などに体が挟まったときは 272_StuckBreaker（迂回・木を倒す）が受け持つ。
    ///
    /// 2026-11-20 に ⑤ 押し出し（体を移すワープ）と ④ 守り（被ダメ 0.3 倍・毎秒 2% 回復）を外した。
    ///   作者の言葉:「トロルの再生」「トロルのはまったとき用のワープなくそう。挙動が不審。はまった時の挙動をちゃんと考えないとやばいかも」
    ///   近くで止まって腕を振っているだけでも「動けない」に数えていたので、普通の殴り合いで避けて殴ると、トロルが回復しワープしていた。
    /// </summary>
    internal static class AntiCheeseConfig
    {
        public const string Section = "277_AntiCheese";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Prefabs;
        public static ConfigEntry<float> WindowSec, StuckSec, StuckMeters, HighMeters, FarMeters;
        public static ConfigEntry<bool> PreferThrow;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "大きなモブのはめ対策を働かせる。");
            Prefabs = c.Bind(Section, "Prefabs", "Troll,Abomination,Lox,GoblinBrute,SeekerBrute,Morgen",
                "対象のモブ（prefab 名にこの語を含むもの・カンマ区切り）。Troll は mod のトロルにも当たる。");
            WindowSec = c.Bind(Section, "WindowSec", 6f, "「傷を受けている」「当たっていない」を見る秒数。");
            StuckSec = c.Bind(Section, "StuckSec", 3f, "この秒数のあいだ動けていなければ「挟まっている」。");
            StuckMeters = c.Bind(Section, "StuckMeters", 1.5f, "「動けていない」とみなす移動の幅（m）。");
            HighMeters = c.Bind(Section, "HighMeters", 3f, "相手がこれ以上高い所にいれば「高所」。");
            FarMeters = c.Bind(Section, "FarMeters", 6f, "相手がこれ（m・水平）より遠いのに動けていないときだけ「挟まっている」。近くで殴り合っているときは数えない。");
            PreferThrow = c.Bind(Section, "PreferThrow", true, "はめられている間、投げ物の技を優先する。");

            // モンスターを持つのは近くの友人の端末なので、値はサーバーから配る。
            ServerConfig.Register("amcOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("amcPrefabs", () => Prefabs.Value);
            ServerConfig.Register("amcWin", () => ServerConfig.Num(WindowSec.Value));
            ServerConfig.Register("amcStuck", () => ServerConfig.Num(StuckSec.Value));
            ServerConfig.Register("amcStuckM", () => ServerConfig.Num(StuckMeters.Value));
            ServerConfig.Register("amcHigh", () => ServerConfig.Num(HighMeters.Value));
            ServerConfig.Register("amcFar", () => ServerConfig.Num(FarMeters.Value));
            ServerConfig.Register("amcThrow", () => PreferThrow.Value ? "1" : "0");
            // 2026-11-21: 前の版（11-20 23:48 より前）のままの友人の端末を、入り直しを待たずに黙らせる。
            //   友人の端末は起動時に手元の版を読み、新しい版は入り直して初めて効く。前の版の ⑤押し出し・④守り・回復は
            //   この4つの値をサーバーから読むので、「効かない値」を配る（押し出し 0 回・守りに入るまで 99999 秒・被ダメ 1 倍・回復 0%）。
            //   作者「トロルのヒールがまだ消えていない」。新しい版はこの4つを読まない。全員が新しい版になったら消してよい。
            ServerConfig.Register("amcPush", () => "0");
            ServerConfig.Register("amcGuardAfter", () => "99999");
            ServerConfig.Register("amcGuardMul", () => "1");
            ServerConfig.Register("amcRegen", () => "0");
        }
    }

    internal static class AntiCheese
    {
        internal const string Tag = "[Everheim/はめ対策]";

        internal sealed class State
        {
            public bool Checked, Target;
            public ZNetView View;
            public float NextTick;
            public Vector3 Anchor;
            public float AnchorTime;
            public float LastHurt = -999f, LastLanded = -999f;
            public float CheeseSince = -1f, CalmSince = -1f;
        }

        private static readonly ConditionalWeakTable<Character, State> States = new ConditionalWeakTable<Character, State>();
        private static string[] _words;
        private static string _wordsRaw;
        internal static int Detected, Thrown;

        internal static bool On => ServerConfig.GetInt("amcOn", AntiCheeseConfig.Enabled.Value ? 1 : 0) == 1;

        internal static State Get(Character c) => States.GetOrCreateValue(c);

        internal static bool TryGet(Character c, out State st) => States.TryGetValue(c, out st) && st.Target;

        private static bool IsTarget(Character c)
        {
            if (c == null || c.IsPlayer() || c.IsBoss() || c.IsTamed()) return false;
            string raw = ServerConfig.GetString("amcPrefabs", AntiCheeseConfig.Prefabs.Value) ?? "";
            if (_words == null || raw != _wordsRaw)
            {
                _wordsRaw = raw;
                var list = new List<string>();
                foreach (string w in raw.Split(','))
                    if (!string.IsNullOrWhiteSpace(w)) list.Add(w.Trim());
                _words = list.ToArray();
            }
            string name = Utils.GetPrefabName(c.gameObject);
            foreach (string w in _words)
                if (name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>MonsterAI.UpdateAI の後（持ち主の端末だけ）。</summary>
        internal static void Tick(MonsterAI ai)
        {
            Character me = ai.GetComponent<Character>();
            if (me == null) return;
            State st = Get(me);
            if (!st.Checked)
            {
                st.Checked = true;
                st.Target = IsTarget(me);
                st.View = me.GetComponent<ZNetView>();
                st.Anchor = me.transform.position;
                st.AnchorTime = Time.time;
            }
            if (!st.Target || Time.time < st.NextTick) return;
            if (st.View == null || !st.View.IsValid() || !st.View.IsOwner()) return;   // UpdateAI は全員の端末で呼ばれる。持ち主だけが見る
            st.NextTick = Time.time + 0.5f;
            if (!On || me.IsDead()) { st.CheeseSince = -1f; return; }

            float now = Time.time;
            Vector3 pos = me.transform.position;
            if (Vector3.Distance(pos, st.Anchor) > ServerConfig.GetFloat("amcStuckM", AntiCheeseConfig.StuckMeters.Value))
            {
                st.Anchor = pos;
                st.AnchorTime = now;
            }

            Character target = ai.GetTargetCreature();
            float win = ServerConfig.GetFloat("amcWin", AntiCheeseConfig.WindowSec.Value);
            bool cheese = false, stuck = false;
            if (target != null && target.IsPlayer())
            {
                bool hurt = now - st.LastHurt < win;
                bool noHit = now - st.LastLanded > win;
                Vector3 tp = target.transform.position;
                float dy = tp.y - pos.y;
                float dxz = Utils.DistanceXZ(tp, pos);
                stuck = dxz > ServerConfig.GetFloat("amcFar", AntiCheeseConfig.FarMeters.Value)
                        && now - st.AnchorTime > ServerConfig.GetFloat("amcStuck", AntiCheeseConfig.StuckSec.Value);
                bool high = dy > ServerConfig.GetFloat("amcHigh", AntiCheeseConfig.HighMeters.Value) && dxz < 10f;
                cheese = hurt && noHit && (stuck || high);
            }

            if (!cheese)
            {
                if (st.CheeseSince >= 0f)
                {
                    if (st.CalmSince < 0f) st.CalmSince = now;
                    if (now - st.CalmSince > 4f)
                    {
                        st.CheeseSince = -1f;
                    }
                }
                return;
            }

            st.CalmSince = -1f;
            if (st.CheeseSince < 0f)
            {
                st.CheeseSince = now;
                Detected++;
                FirstN.Log("ac_detect", 8, $"{Tag} {Utils.GetPrefabName(me.gameObject)}: はめられていると判断（{(stuck ? "動けない" : "高所")}）");
            }
        }

        /// <summary>はめられている間、投げ物の技を選ぶ。持っていなければ null。</summary>
        internal static ItemDrop.ItemData PickThrow(MonsterAI ai, Humanoid hum)
        {
            if (hum == null || ServerConfig.GetInt("amcThrow", AntiCheeseConfig.PreferThrow.Value ? 1 : 0) != 1) return null;
            if (!TryGet(hum, out State st) || st.CheeseSince < 0f || hum.InAttack()) return null;
            Inventory inv = hum.GetInventory();
            if (inv == null) return null;
            foreach (ItemDrop.ItemData it in inv.GetAllItems())
            {
                Attack a = it?.m_shared?.m_attack;
                if (a == null || a.m_attackType != Attack.AttackType.Projectile) continue;
                if (!ai.CanUseAttack(it)) continue;
                if (hum.GetCurrentWeapon() == it) return it;
                hum.EquipItem(it, false);
                Thrown++;
                FirstN.Log("ac_throw", 6, $"{Tag} {Utils.GetPrefabName(hum.gameObject)}: 投げを選んだ（{it.m_shared.m_name}）");
                return it;
            }
            return null;
        }
    }

    [HarmonyPatch(typeof(MonsterAI), nameof(MonsterAI.UpdateAI))]
    internal static class AntiCheese_UpdateAI
    {
        private static void Postfix(MonsterAI __instance)
        {
            try { AntiCheese.Tick(__instance); }
            catch (Exception e) { FirstN.Log("ac_tick_err", 3, $"{AntiCheese.Tag} 落ちた: {e.Message}"); }
        }
    }

    /// <summary>自分の攻撃が相手に届いた（盾で受けられたのも含む）。攻撃する側の端末で走る。</summary>
    [HarmonyPatch(typeof(Character), nameof(Character.Damage))]
    internal static class AntiCheese_Landed
    {
        private static void Prefix(Character __instance, HitData hit)
        {
            try
            {
                if (hit == null || __instance == null || !__instance.IsPlayer()) return;
                Character attacker = hit.GetAttacker();
                if (attacker != null && AntiCheese.TryGet(attacker, out AntiCheese.State st)) st.LastLanded = Time.time;
            }
            catch (Exception e) { FirstN.Log("ac_land_err", 3, $"{AntiCheese.Tag} 当たりの記録で落ちた: {e.Message}"); }
        }
    }

    /// <summary>プレイヤーから傷を受けた（記録だけ）。受けた側（モンスターの持ち主）の端末で走る。</summary>
    [HarmonyPatch(typeof(Character), nameof(Character.ApplyDamage))]
    internal static class AntiCheese_Hurt
    {
        private static void Prefix(Character __instance, HitData hit)
        {
            try
            {
                if (hit == null || __instance == null || __instance.IsPlayer()) return;
                if (!AntiCheese.TryGet(__instance, out AntiCheese.State st)) return;
                Character attacker = hit.GetAttacker();
                if (attacker == null || !attacker.IsPlayer()) return;
                st.LastHurt = Time.time;
            }
            catch (Exception e) { FirstN.Log("ac_hurt_err", 3, $"{AntiCheese.Tag} 傷の記録で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(MonsterAI), "SelectBestAttack")]
    internal static class AntiCheese_SelectBestAttack
    {
        [HarmonyPriority(Priority.Low)]
        private static void Postfix(MonsterAI __instance, Humanoid humanoid, ref ItemDrop.ItemData __result)
        {
            try
            {
                if (!AntiCheese.On) return;
                ItemDrop.ItemData t = AntiCheese.PickThrow(__instance, humanoid);
                if (t != null) __result = t;
            }
            catch (Exception e) { FirstN.Log("ac_throw_err", 3, $"{AntiCheese.Tag} 投げの選択で落ちた: {e.Message}"); }
        }
    }
}
