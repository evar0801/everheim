using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 倒した後・復活の後に、敵がその場を離れて回復する（節 `362_MobRetreat`・2026-11-26）。
    ///
    /// 作者の言葉:「task1.プレイヤーを切るした後、周囲にプレイヤーがいないことを確認したmobはその場から離れる処理を足そう。結構ポータル付近や墓近くで復活した後リスキルされるらしい。
    ///   task2.墓近くで復活したとき、プレイヤーが誰もいない場合はその場から離れつつ、自然回復する仕様を足そう。逃げれるけど最初から勝てないならゾンビ戦法しても勝てないようにしたい。」
    ///
    /// ── バニラ（assembly_valheim 1.0 を ilspycmd で読んだ・段B）──
    ///   MonsterAI は相手が死ぬと次の相手を FindEnemy で探すだけで、その場に居座る（墓・ポータルの前で待つ形になる）。
    ///   回復は BaseAI.UpdateRegeneration の「最大体力 ÷ m_regenAllHPTime（既定 3600 秒）」だけで、ほぼ戻らない＝死んで戻って削り続けられる。
    /// ── ここでやること ──
    ///   ①プレイヤーが死んだら、死んだ所から Radius 内の敵のうち、そのまわり NearRange に生きた他のプレイヤーがいないものを「離れる」にする。
    ///   ②自分が死んだ後に復活したら、復活した所で同じことをする（自分は数えない）。
    ///   「離れる」間（LeaveSeconds 秒）は、狙いを捨て、その所から LeaveDistance m 先へ走り、毎秒 HealPerSec % ずつ回復する。殴られたら止める。
    ///   ボスは動かさず、回復だけする（BossHeal）。飼いならした敵は対象外。敵の AI は持ち主の端末で動くので、知らせは全員へ送り、各自が自分の持つ敵だけ動かす。
    /// </summary>
    internal static class MobRetreatConfig
    {
        public const string Section = "362_MobRetreat";
        public static ConfigEntry<bool> Enabled, BossHeal;
        public static ConfigEntry<float> Radius, NearRange, LeaveSeconds, LeaveDistance, HealPerSec;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "プレイヤーが死んだ所・復活した所のまわりの敵が、他にプレイヤーがいなければ離れて回復する。");
            Radius = c.Bind(Section, "Radius", 30f, new ConfigDescription("死んだ所・復活した所からこの距離（m）の中の敵が対象。", new AcceptableValueRange<float>(5f, 100f)));
            NearRange = c.Bind(Section, "NearRange", 40f, new ConfigDescription("敵のまわりこの距離（m）に生きた他のプレイヤーがいれば離れない。", new AcceptableValueRange<float>(5f, 150f)));
            LeaveSeconds = c.Bind(Section, "LeaveSeconds", 25f, new ConfigDescription("離れて回復する時間（秒）。", new AcceptableValueRange<float>(1f, 120f)));
            LeaveDistance = c.Bind(Section, "LeaveDistance", 40f, new ConfigDescription("その所からこの距離（m）まで離れる。", new AcceptableValueRange<float>(5f, 150f)));
            HealPerSec = c.Bind(Section, "HealPerSec", 4f, new ConfigDescription("離れている間、毎秒最大体力のこの割合（%）を回復する。", new AcceptableValueRange<float>(0f, 100f)));
            BossHeal = c.Bind(Section, "BossHeal", true, "ボスは動かさず、回復だけする。false でボスは対象外。");
            // 名前は mret（2026-11-26 に mr から変えた。mrOn・mrR・mrHeal が ModerRaid と重なり、読み戻しで後に登録する ModerRaid の値が勝っていた）
            ServerConfig.Register("mretOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("mretR", () => ServerConfig.Num(Radius.Value));
            ServerConfig.Register("mretNear", () => ServerConfig.Num(NearRange.Value));
            ServerConfig.Register("mretSec", () => ServerConfig.Num(LeaveSeconds.Value));
            ServerConfig.Register("mretDist", () => ServerConfig.Num(LeaveDistance.Value));
            ServerConfig.Register("mretHeal", () => ServerConfig.Num(HealPerSec.Value));
            ServerConfig.Register("mretBoss", () => BossHeal.Value ? "1" : "0");
        }

        internal static bool On() => ServerConfig.GetString("mretOn", Enabled != null && Enabled.Value ? "1" : "0") == "1";
        internal static bool BossOn() => ServerConfig.GetString("mretBoss", BossHeal != null && BossHeal.Value ? "1" : "0") == "1";
        internal static float F(string key, ConfigEntry<float> e) => ServerConfig.GetFloat(key, e != null ? e.Value : 0f);
    }

    internal static class MobRetreat
    {
        internal const string Tag = "[Everheim/離れる]";
        internal const string Rpc = "evh_mob_retreat";
        private static readonly System.Reflection.MethodInfo SetAlertedM = AccessTools.Method(typeof(BaseAI), "SetAlerted");
        private static readonly System.Reflection.MethodInfo MoveToM = AccessTools.Method(typeof(BaseAI), "MoveTo", new[] { typeof(float), typeof(Vector3), typeof(float), typeof(bool) });

        internal class State { public Vector3 Spot; public Vector3 Dest; public float Until; public bool Boss; }
        private static readonly Dictionary<MonsterAI, State> Leaving = new Dictionary<MonsterAI, State>();
        private static readonly List<Player> Tmp = new List<Player>();
        private static bool _diedLocal;

        internal static void Register()
        {
            ZRoutedRpc.instance.Register<Vector3, long>(Rpc, RPC_Retreat);
        }

        /// <summary>死んだ・復活した所を全員へ知らせる（exclude は数えないプレイヤーの ID）。</summary>
        internal static void Announce(Vector3 at, long exclude, string why)
        {
            if (!MobRetreatConfig.On() || ZRoutedRpc.instance == null) return;
            FirstN.Log("mr_send", 10, Tag + $"{why} {at} のまわりの敵に離れるよう知らせる");
            ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, Rpc, at, exclude);
        }

        internal static void OnLocalDeath(Player p)
        {
            if (p == null || p != Player.m_localPlayer) return;
            _diedLocal = true;
            Announce(p.transform.position, p.GetPlayerID(), "死んだ");
        }

        internal static void OnLocalSpawned(Player p)
        {
            if (p == null || p != Player.m_localPlayer || !_diedLocal) return;
            _diedLocal = false;
            Announce(p.transform.position, p.GetPlayerID(), "復活した");
        }

        /// <summary>まわり range に、exclude 以外の生きたプレイヤーがいるか。</summary>
        internal static bool OtherPlayerNear(Vector3 pos, float range, long exclude)
        {
            Tmp.Clear();
            Player.GetPlayersInRange(pos, range, Tmp);
            foreach (Player p in Tmp)
                if (p != null && !p.IsDead() && p.GetPlayerID() != exclude) return true;
            return false;
        }

        /// <summary>離れる先: その所から敵へ向かう向きの LeaveDistance 先（重なっていれば適当な向き）。</summary>
        internal static Vector3 AwayPoint(Vector3 spot, Vector3 mob, float dist, float randomAngle)
        {
            Vector3 d = mob - spot; d.y = 0f;
            if (d.sqrMagnitude < 0.25f) d = Quaternion.Euler(0f, randomAngle, 0f) * Vector3.forward;
            return spot + d.normalized * dist;
        }

        private static void RPC_Retreat(long sender, Vector3 at, long exclude)
        {
            try
            {
                if (!MobRetreatConfig.On()) return;
                float r = MobRetreatConfig.F("mretR", MobRetreatConfig.Radius), near = MobRetreatConfig.F("mretNear", MobRetreatConfig.NearRange);
                float sec = MobRetreatConfig.F("mretSec", MobRetreatConfig.LeaveSeconds), dist = MobRetreatConfig.F("mretDist", MobRetreatConfig.LeaveDistance);
                bool bossOn = MobRetreatConfig.BossOn();
                int n = 0;
                foreach (BaseAI b in BaseAI.BaseAIInstances)
                {
                    MonsterAI ai = b as MonsterAI;
                    if (ai == null) continue;
                    Character me = ai.GetComponent<Character>();
                    if (me == null || me.IsPlayer() || me.IsTamed() || me.IsDead()) continue;
                    if (me.IsBoss() && !bossOn) continue;
                    ZNetView nv = ai.GetComponent<ZNetView>();
                    if (nv == null || !nv.IsValid() || !nv.IsOwner()) continue;
                    Vector3 pos = me.transform.position;
                    if ((pos - at).sqrMagnitude > r * r) continue;
                    if (OtherPlayerNear(pos, near, exclude)) continue;
                    Leaving[ai] = new State { Spot = at, Dest = AwayPoint(at, pos, dist, UnityEngine.Random.Range(0f, 360f)), Until = Time.time + sec, Boss = me.IsBoss() };
                    Drop(ai);
                    n++;
                }
                if (n > 0) Plugin.Log.LogInfo(Tag + $"{at} のまわりの {n} 体が離れて回復する（{sec:0.#}秒）");
                if (Leaving.Count > 256) Leaving.Clear();
            }
            catch (Exception e) { FirstN.Log("mr_rpc", 3, Tag + "知らせを受けて落ちた: " + e.Message); }
        }

        private static void Drop(MonsterAI ai)
        {
            StealthEscape.Target(ai) = null;
            try { SetAlertedM?.Invoke(ai, new object[] { false }); } catch { }
        }

        internal static void Cancel(MonsterAI ai) => Leaving.Remove(ai);

        /// <summary>UpdateAI の前。離れている間は true を返し、バニラの AI を止める。</summary>
        internal static bool Tick(MonsterAI ai, float dt)
        {
            if (Leaving.Count == 0 || !Leaving.TryGetValue(ai, out State st)) return false;
            Character me = ai.GetComponent<Character>();
            ZNetView nv = ai.GetComponent<ZNetView>();
            if (me == null || me.IsDead() || nv == null || !nv.IsValid() || !nv.IsOwner() || Time.time >= st.Until)
            {
                Leaving.Remove(ai);
                return false;
            }
            if (StealthEscape.Target(ai) != null) Drop(ai);
            float pct = MobRetreatConfig.F("mretHeal", MobRetreatConfig.HealPerSec);
            if (pct > 0f && me.GetHealth() < me.GetMaxHealth()) me.Heal(me.GetMaxHealth() * pct * 0.01f * dt, false);
            Vector3 flat = me.transform.position - st.Dest; flat.y = 0f;
            if (st.Boss || flat.sqrMagnitude < 4f) ai.StopMoving();
            else MoveToM?.Invoke(ai, new object[] { dt, st.Dest, 1f, true });
            return true;
        }
    }

    [HarmonyPatch(typeof(MonsterAI), nameof(MonsterAI.UpdateAI))]
    public static class MobRetreat_UpdateAI
    {
        private static bool Prefix(MonsterAI __instance, float dt, ref bool __result)
        {
            try
            {
                if (!MobRetreat.Tick(__instance, dt)) return true;
                __result = true;
                return false;
            }
            catch (Exception e)
            {
                FirstN.Log("mr_upd", 3, MobRetreat.Tag + "離れる動きで落ちた: " + e.Message);
                MobRetreat.Cancel(__instance);
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(MonsterAI), "OnDamaged")]
    public static class MobRetreat_OnDamaged
    {
        private static void Prefix(MonsterAI __instance) { try { MobRetreat.Cancel(__instance); } catch { } }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnDeath))]
    public static class MobRetreat_OnDeath
    {
        private static void Prefix(Player __instance)
        {
            try { MobRetreat.OnLocalDeath(__instance); }
            catch (Exception e) { FirstN.Log("mr_death", 3, MobRetreat.Tag + "死んだときに落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class MobRetreat_OnSpawned
    {
        private static void Postfix(Player __instance)
        {
            try { MobRetreat.OnLocalSpawned(__instance); }
            catch (Exception e) { FirstN.Log("mr_spawn", 3, MobRetreat.Tag + "復活したときに落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    public static class Game_Start_MobRetreat
    {
        private static void Postfix()
        {
            try { MobRetreat.Register(); }
            catch (Exception e) { Plugin.Log.LogWarning(MobRetreat.Tag + "RPC を登録できなかった: " + e); }
        }
    }
}
