using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 106_Replace の残りのスキル8本 — Smoothbrain の採掘・木こり・採集・牧畜・航海・荷運び・粘り（不屈）・回避（見切り）の作り直し（2026-11-18）。
    ///
    /// 作者の言葉:「スキル系8本の作り直しも進めて」（同じ日に「コードと車輪の再発明で代用できるmodを外したい。…理想はEverheimと今でも開発が続いているmodだけ」）
    ///   8本とも Thunderstore で非推奨（2026-02 で止まっている）。中身は逆コンパイルを読んで同じ働きを書き直した（行は写していない）。数値は本番の cfg の値。
    ///
    /// 🔴 元の mod が入っている間は何もしない（Replace.On が GUID を見る）。スキルは同じ名前（SkillManager と同じ式）で登録し直すので値は残る。
    ///    ZDO の鍵と RPC の名前も元と同じにした（元の mod の端末と、こちらの端末が同じワールドに居ても噛み合う）。
    /// 入れなかったもの（元にはあった）:
    ///   ・木こり: 森での移動速度 ×1.1（作者のバランス観「移動速度を上げるものは消す」。101_SpeedClamp が既に消していた）。
    ///   ・航海: 舵を取る人のスキルで船が速くなる（191_OceanSpeed が既に打ち消していた）。スキルで舵や帆を縛る要件（本番はどれも 0＝無効）。
    /// </summary>
    internal static class ReplaceSkillsConfig
    {
        public static ConfigEntry<float> MiningDamage, MiningYield, MiningExplosionChance;
        public static ConfigEntry<int> MiningExplosionLevel;
        public static ConfigEntry<KeyboardShortcut> MiningExplosionToggle;
        public static ConfigEntry<float> LumberYield, LumberDamage, LumberFallDamage;
        public static ConfigEntry<float> ForagingYield, ForagingRespawn;
        public static ConfigEntry<int> ForagingRespawnShowLevel, ForagingMassRange;
        public static ConfigEntry<float> RanchingDrop, RanchingTaming;
        public static ConfigEntry<int> RanchingFoodLevel, RanchingCalmLevel, RanchingPregnancyLevel;
        public static ConfigEntry<float> SailingRadius, SailingHealth, SailingNudgeForce;
        public static ConfigEntry<bool> SailingNudge;
        public static ConfigEntry<KeyCode> SailingNudgeKey;

        public static void Bind(ConfigFile c)
        {
            const string M = "106_Replace.Mining", L = "106_Replace.Lumberjacking", F = "106_Replace.Foraging", R = "106_Replace.Ranching", S = "106_Replace.Sailing";
            MiningDamage = c.Bind(M, "DamageFactor", 3f, "採掘100で、つるはしのダメージの倍率（本番の値 3）。");
            MiningYield = c.Bind(M, "YieldFactor", 2f, "採掘100で、鉱床から出る量の倍率（本番の値 2）。");
            MiningExplosionLevel = c.Bind(M, "ExplosionLevel", 50, "鉱床がまとめて崩れ得る採掘のレベル。0 で無効（本番の値 50）。");
            MiningExplosionChance = c.Bind(M, "ExplosionChance", 1f, "採掘100で、まとめて崩れる確率（%・本番の値 1）。");
            MiningExplosionToggle = c.Bind(M, "ExplosionToggle", new KeyboardShortcut(KeyCode.T, KeyCode.LeftControl), "まとめて崩すのを切り替えるキー（本番の値 Ctrl+T）。");
            LumberYield = c.Bind(L, "YieldFactor", 2f, "木こり100で、木から出る量の倍率（本番の値 2）。");
            LumberDamage = c.Bind(L, "DamageFactor", 3f, "木こり100で、木へのダメージに足す倍率（1＋レベル×この値。本番の値 3）。");
            LumberFallDamage = c.Bind(L, "FallDamageFactor", 0.3f, "木こり100で、倒れる木から受けるダメージの倍率（本番の値 0.3）。");
            ForagingYield = c.Bind(F, "YieldFactor", 2f, "採集100で、採れる量の倍率（本番の値 2）。");
            ForagingRespawnShowLevel = c.Bind(F, "RespawnShowLevel", 30, "生え直すまでの時間を見られる採集のレベル。0 で無効（本番の値 30）。");
            ForagingMassRange = c.Bind(F, "MassRange", 10, "採集100で、まとめて採れる半径（m・本番の値 10）。0 で無効。");
            ForagingRespawn = c.Bind(F, "RespawnSpeed", 2f, "採集100で、生え直す速さの倍率（本番の値 2）。");
            RanchingDrop = c.Bind(R, "DropFactor", 2f, "牧畜100で、飼いならした動物が落とす量の倍率（本番の値 2）。");
            RanchingTaming = c.Bind(R, "TamingFactor", 2f, "牧畜100で、飼いならす速さの倍率（本番の値 2）。");
            RanchingFoodLevel = c.Bind(R, "FoodLevel", 10, "飼いならした動物がいつお腹をすかせるかを見られる牧畜のレベル。0 で無効（本番の値 10）。");
            RanchingCalmLevel = c.Bind(R, "CalmLevel", 20, "飼いならしている途中の動物を驚かせない牧畜のレベル。0 で無効（本番の値 20）。");
            RanchingPregnancyLevel = c.Bind(R, "PregnancyLevel", 40, "繁殖の進み具合を見られる牧畜のレベル。0 で無効（本番の値 40）。");
            SailingRadius = c.Bind(S, "ExplorationRadius", 5f, "航海100で、船に乗っている間の地図の開く半径に足す倍率（1＋レベル×この値。本番の値 5）。");
            SailingHealth = c.Bind(S, "ShipHealth", 2f, "航海100で、置いた船の耐久に足す倍率（1＋置いた人のレベル×この値。本番の値 2）。");
            SailingNudge = c.Bind(S, "Nudge", true, "はしごを押しキー＋使うで、船を押す（本番の値 On）。");
            SailingNudgeKey = c.Bind(S, "NudgeKey", KeyCode.LeftShift, "船を押すときに押しておくキー（本番の値 LeftShift）。");
            SailingNudgeForce = c.Bind(S, "NudgeForce", 10f, "船を押す強さ（本番の値 10）。");
        }
    }

    internal static class ReplaceSkills
    {
        internal const string MiningGuid = "org.bepinex.plugins.mining", LumberGuid = "org.bepinex.plugins.lumberjacking",
            ForagingGuid = "org.bepinex.plugins.foraging", RanchingGuid = "org.bepinex.plugins.ranching", SailingGuid = "org.bepinex.plugins.sailing",
            PackHorseGuid = "org.bepinex.plugins.packhorse", TenacityGuid = "org.bepinex.plugins.tenacity", EvasionGuid = "org.bepinex.plugins.evasion";

        internal static readonly ReplacedSkill Mining = new ReplacedSkill("Mining", "採掘", "Mining",
            "鉱床を掘るほど伸び、つるはしのダメージと鉱床から出る量が増える。高くなると鉱床がまとめて崩れることがある。",
            "Grows as you mine. Increases pickaxe damage and ore yield. At higher levels a deposit may crumble at once.",
            "PickaxeAntler", () => MiningOn);
        internal static readonly ReplacedSkill Lumber = new ReplacedSkill("Lumberjacking", "木こり", "Lumberjacking",
            "木を切るほど伸び、木へのダメージと木から出る量が増え、倒れる木から受けるダメージが減る。",
            "Grows as you chop trees. Increases damage to trees and wood yield, and reduces damage from falling trees.",
            "AxeFlint", () => LumberOn);
        internal static readonly ReplacedSkill Foraging = new ReplacedSkill("Foraging", "採集", "Foraging",
            "採集するほど伸び、採れる量が増え、キノコやベリーが早く生え直す。高くなると生え直すまでの時間が見え、近くの物をまとめて採れる。",
            "Grows as you forage. Increases yield and makes mushrooms and berries respawn faster. At higher levels shows respawn time and picks nearby items at once.",
            "Raspberry", () => ForagingOn);
        internal static readonly ReplacedSkill Ranching = new ReplacedSkill("Ranching", "牧畜", "Ranching",
            "動物を飼いならすほど伸び、飼いならす時間が短くなり、飼いならした動物から出る量が増える。高くなると空腹と繁殖の具合が見える。",
            "Grows as you tame animals. Tames faster and increases yield from tamed animals. At higher levels shows hunger and breeding progress.",
            "TrophyBoar", () => RanchingOn);
        internal static readonly ReplacedSkill Sailing = new ReplacedSkill("Sailing", "航海", "Sailing",
            "船を置いたり舵を取るほど伸び、置いた船の耐久と、船の上での地図の開く範囲が増える。",
            "Grows as you build and steer ships. Increases the health of ships you build and the map reveal radius while aboard.",
            "FineWood", () => SailingOn);
        internal static readonly ReplacedSkill PackHorse = new ReplacedSkill("PackHorse", "荷運び", "Pack horse",
            "重い荷を持って歩くほど伸び、持てる重さが増える。",
            "Grows as you walk while heavily loaded. Increases maximum carry weight.",
            "BeltStrength", () => PackHorseOn);
        internal static readonly ReplacedSkill Tenacity = new ReplacedSkill("Tenacity", "不屈", "Tenacity",
            "攻撃を受けるほど伸び、受けるダメージが少し減る。",
            "Grows as you take damage. Reduces damage taken slightly.",
            "ShieldWood", () => TenacityOn);
        internal static readonly ReplacedSkill Evasion = new ReplacedSkill("Evasion", "見切り", "Evasion",
            "回避するほど伸び、回避に使うスタミナが減る。",
            "Grows as you dodge. Reduces the stamina used by dodging.",
            "CapeDeerHide", () => EvasionOn);

        internal static bool MiningOn => Replace.On(Replace.Mining, MiningGuid);
        internal static bool LumberOn => Replace.On(Replace.Lumberjacking, LumberGuid);
        internal static bool ForagingOn => Replace.On(Replace.Foraging, ForagingGuid);
        internal static bool RanchingOn => Replace.On(Replace.Ranching, RanchingGuid);
        internal static bool SailingOn => Replace.On(Replace.Sailing, SailingGuid);
        internal static bool PackHorseOn => Replace.On(Replace.PackHorse, PackHorseGuid);
        internal static bool TenacityOn => Replace.On(Replace.Tenacity, TenacityGuid);
        internal static bool EvasionOn => Replace.On(Replace.Evasion, EvasionGuid);

        internal static void Touch() { }

        // ---- 共通
        internal static float Factor(Character c, ReplacedSkill s) => c == null ? 0f : c.GetSkillFactor(s.Id);

        internal static ZNetView View(Component c) => c != null ? c.GetComponent<ZNetView>() : null;

        internal static ZDO Zdo(Component c)
        {
            ZNetView v = View(c);
            return v != null && v.IsValid() ? v.GetZDO() : null;
        }

        /// <summary>そのプレイヤーの ZDO に載っているスキルの割合（他の人の端末から読む）。</summary>
        internal static float ZdoFactor(Character c, string key)
        {
            ZDO z = Zdo(c);
            return z != null ? z.GetFloat(key, 0f) : 0f;
        }

        internal static void InvokeRaise(Character c, string rpc, object amount)
        {
            ZNetView v = View(c);
            if (v != null && v.IsValid()) v.InvokeRPC(rpc, amount);
        }

        internal static Player PlayerBySender(long sender)
        {
            foreach (Player p in Player.GetAllPlayers())
            {
                ZDO z = Zdo(p);
                if (z != null && z.m_uid.UserID == sender) return p;
            }
            return null;
        }

        internal static T Get<T>(object o, string field) => Traverse.Create(o).Field(field).GetValue<T>();

        internal static bool ExplosiveMining = true;

        // ---- 採掘・木こりの「この1回の壊しの中」の印（DropTable.GetDropList の後置きが読む）
        internal static bool IsMining, IsLumber;
        internal static float MiningFactor, LumberFactor;

        internal static string Clock(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            return ((int)t.TotalHours).ToString(CultureInfo.InvariantCulture) + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00");
        }
    }

    // =====================================================================
    // 共通: RPC とスキルの割合の公開（元の mod と同じ名前）
    // =====================================================================

    [HarmonyPatch(typeof(Player), "Awake")]
    public static class ReplaceSkills_Player_Awake
    {
        private static void Postfix(Player __instance)
        {
            try
            {
                ZNetView v = ReplaceSkills.View(__instance);
                if (v == null) return;
                Player p = __instance;
                if (ReplaceSkills.MiningOn) v.Register<int>("Mining IncreaseSkill", (_, n) => p.RaiseSkill(ReplaceSkills.Mining.Id, n));
                if (ReplaceSkills.LumberOn) v.Register<int>("Lumberjacking IncreaseSkill", (_, n) => p.RaiseSkill(ReplaceSkills.Lumber.Id, n));
                if (ReplaceSkills.ForagingOn) v.Register<int>("Foraging IncreaseSkill", (_, n) => p.RaiseSkill(ReplaceSkills.Foraging.Id, n));
                if (ReplaceSkills.RanchingOn) v.Register<int>("Ranching IncreaseSkill", (_, n) => p.RaiseSkill(ReplaceSkills.Ranching.Id, n));
                if (ReplaceSkills.SailingOn) v.Register<float>("Sailing Skill Increase", (_, n) => p.RaiseSkill(ReplaceSkills.Sailing.Id, n));
            }
            catch (Exception e) { FirstN.Log("rs_awake", 3, "[Everheim/置き換え] スキルの RPC の登録で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class ReplaceSkills_Player_Update
    {
        private static readonly float[] _last = { -1f, -1f, -1f, -1f, -1f };

        private static void Set(ZDO z, int i, string key, ReplacedSkill s, bool on, Player p)
        {
            if (!on) return;
            float f = ReplaceSkills.Factor(p, s);
            if (Mathf.Approximately(_last[i], f)) return;
            _last[i] = f;
            z.Set(key, f);
        }

        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            try
            {
                ZDO z = ReplaceSkills.Zdo(__instance);
                if (z == null) return;
                Set(z, 0, "Mining Skill Factor", ReplaceSkills.Mining, ReplaceSkills.MiningOn, __instance);
                Set(z, 1, "Lumberjacking Skill Factor", ReplaceSkills.Lumber, ReplaceSkills.LumberOn, __instance);
                Set(z, 2, "Foraging Skill Factor", ReplaceSkills.Foraging, ReplaceSkills.ForagingOn, __instance);
                Set(z, 3, "Ranching Skill", ReplaceSkills.Ranching, ReplaceSkills.RanchingOn, __instance);
                Set(z, 4, "Sailing Skill", ReplaceSkills.Sailing, ReplaceSkills.SailingOn, __instance);
                if (ReplaceSkills.MiningOn && ReplaceSkillsConfig.MiningExplosionToggle.Value.IsDown())
                {
                    ReplaceSkills.ExplosiveMining = !ReplaceSkills.ExplosiveMining;
                    __instance.Message(MessageHud.MessageType.TopLeft, (ReplaceSkills.ExplosiveMining ? "採掘: まとめて崩す On" : "採掘: まとめて崩す Off"));
                }
            }
            catch (Exception e) { FirstN.Log("rs_update", 3, "[Everheim/置き換え] スキルの更新で落ちた: " + e.Message); }
        }
    }

    // =====================================================================
    // 採掘・木こり: ダメージと出る量
    // =====================================================================

    [HarmonyPatch(typeof(SEMan), nameof(SEMan.ModifyAttack))]
    public static class ReplaceSkills_ModifyAttack
    {
        private static readonly AccessTools.FieldRef<SEMan, Character> FChar = AccessTools.FieldRefAccess<SEMan, Character>("m_character");

        private static void Prefix(SEMan __instance, ref HitData hitData)
        {
            if (!(FChar(__instance) is Player p) || hitData == null) return;
            if (ReplaceSkills.MiningOn)
                hitData.m_damage.m_pickaxe *= 1f + ReplaceSkills.Factor(p, ReplaceSkills.Mining) * (ReplaceSkillsConfig.MiningDamage.Value - 1f);
            if (ReplaceSkills.LumberOn)
                hitData.m_damage.m_chop *= 1f + ReplaceSkills.Factor(p, ReplaceSkills.Lumber) * ReplaceSkillsConfig.LumberDamage.Value;
        }
    }

    [HarmonyPatch(typeof(DropTable), nameof(DropTable.GetDropList), new[] { typeof(int) })]
    public static class ReplaceSkills_GetDropList
    {
        [HarmonyPriority(100)]
        private static void Postfix(ref List<GameObject> __result)
        {
            float yield;
            float f;
            if (ReplaceSkills.IsMining && ReplaceSkills.MiningOn) { f = ReplaceSkills.MiningFactor; yield = ReplaceSkillsConfig.MiningYield.Value; }
            else if (ReplaceSkills.IsLumber && ReplaceSkills.LumberOn) { f = ReplaceSkills.LumberFactor; yield = ReplaceSkillsConfig.LumberYield.Value; }
            else return;
            if (__result == null) return;
            var list = new List<GameObject>();
            foreach (GameObject g in __result)
                for (int n = Mathf.FloorToInt(1f + f * (yield - 1f) + UnityEngine.Random.Range(0f, 1f)); n > 0; n--) list.Add(g);
            __result = list;
        }
    }

    internal static class MiningHandler
    {
        /// <summary>元の HandleMining と同じ。まとめて崩したら true（元の処理を飛ばす）。</summary>
        internal static bool Handle(HitData hit, Action explode, int minToolTier, ZNetView view)
        {
            if (!ReplaceSkills.MiningOn || !(hit?.GetAttacker() is Player p)) return false;
            ReplaceSkills.IsMining = true;
            ReplaceSkills.MiningFactor = ReplaceSkills.ZdoFactor(p, "Mining Skill Factor");
            if (hit.m_toolTier >= minToolTier && hit.m_damage.m_pickaxe > 0f && view != null && view.IsValid() && view.IsOwner())
            {
                ReplaceSkills.InvokeRaise(p, "Mining IncreaseSkill", 1);
                int lv = ReplaceSkillsConfig.MiningExplosionLevel.Value;
                float f = ReplaceSkills.MiningFactor;
                if (ReplaceSkills.ExplosiveMining && lv > 0 && f >= lv / 100f
                    && UnityEngine.Random.Range(0f, 1f) <= (f - (lv - 10) / 100f) / (1f - (lv - 10) / 100f) * ReplaceSkillsConfig.MiningExplosionChance.Value / 100f)
                {
                    explode();
                    return true;
                }
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(MineRock5), "RPC_Damage")]
    public static class ReplaceSkills_MineRock5
    {
        private static readonly MethodInfo DamageArea = AccessTools.Method(typeof(MineRock5), "DamageArea");

        private static bool Prefix(MineRock5 __instance, HitData hit)
        {
            try
            {
                return !MiningHandler.Handle(hit, () =>
                {
                    IList areas = ReplaceSkills.Get<IList>(__instance, "m_hitAreas");
                    if (areas == null) return;
                    for (int i = 0; i < areas.Count; i++)
                    {
                        object a = areas[i];
                        float hp = Traverse.Create(a).Field("m_health").GetValue<float>();
                        Collider col = Traverse.Create(a).Field("m_collider").GetValue<Collider>();
                        if (hp <= 0f || col == null) continue;
                        var h = new HitData { m_point = col.bounds.center, m_toolTier = 100, m_attacker = hit.m_attacker };
                        h.m_damage.m_damage = __instance.m_health;
                        DamageArea.Invoke(__instance, new object[] { i, h });
                    }
                }, __instance.m_minToolTier, ReplaceSkills.View(__instance));
            }
            catch (Exception e) { FirstN.Log("rs_mr5", 3, "[Everheim/置き換え] 採掘で落ちた: " + e.Message); return true; }
        }

        private static void Finalizer() => ReplaceSkills.IsMining = false;
    }

    [HarmonyPatch(typeof(MineRock), "RPC_Hit")]
    public static class ReplaceSkills_MineRock
    {
        private static readonly MethodInfo MineRockHit = AccessTools.Method(typeof(MineRock), "RPC_Hit");

        private static bool Prefix(MineRock __instance, HitData hit)
        {
            if (ReplaceSkills.IsMining) return true;
            try
            {
                return !MiningHandler.Handle(hit, () =>
                {
                    Collider[] areas = ReplaceSkills.Get<Collider[]>(__instance, "m_hitAreas");
                    ZDO z = ReplaceSkills.Zdo(__instance);
                    if (areas == null || z == null) return;
                    for (int i = 0; i < areas.Length; i++)
                    {
                        float hp = z.GetFloat("Health" + i.ToString(CultureInfo.InvariantCulture), __instance.m_health);
                        if (hp <= 0f || areas[i] == null) continue;
                        var h = new HitData { m_point = areas[i].bounds.center, m_toolTier = 100, m_attacker = hit.m_attacker };
                        h.m_damage.m_damage = hp;
                        MineRockHit.Invoke(__instance, new object[] { 0L, h, i });
                    }
                    Traverse.Create(__instance).Field("m_hitAreas").SetValue(Array.Empty<Collider>());
                }, __instance.m_minToolTier, ReplaceSkills.View(__instance));
            }
            catch (Exception e) { FirstN.Log("rs_mr", 3, "[Everheim/置き換え] 採掘で落ちた: " + e.Message); return true; }
        }

        private static void Finalizer() => ReplaceSkills.IsMining = false;
    }

    [HarmonyPatch(typeof(Destructible), "RPC_Damage")]
    public static class ReplaceSkills_Destructible
    {
        private static bool Prefix(Destructible __instance, HitData hit)
        {
            if (ReplaceSkills.IsMining) return true;
            // 元と同じ: つるはしが効き（免疫でない）、斧が効かない、木ではない物（岩・鉱石の塊）
            if (__instance.m_damages.m_pickaxe == HitData.DamageModifier.Immune || __instance.m_damages.m_chop != HitData.DamageModifier.Immune
                || __instance.m_destructibleType == DestructibleType.Tree) return true;
            try
            {
                return !MiningHandler.Handle(hit, () =>
                {
                    var h = new HitData { m_point = hit.m_point, m_toolTier = 100, m_attacker = hit.m_attacker };
                    h.m_damage.m_damage = __instance.m_health;
                    __instance.Damage(h);
                }, __instance.m_minToolTier, ReplaceSkills.View(__instance));
            }
            catch (Exception e) { FirstN.Log("rs_des", 3, "[Everheim/置き換え] 採掘で落ちた: " + e.Message); return true; }
        }

        private static void Finalizer() => ReplaceSkills.IsMining = false;
    }

    internal static class LumberHandler
    {
        internal static void Begin(HitData hit, int minToolTier, ZNetView view)
        {
            if (!ReplaceSkills.LumberOn) return;
            ReplaceSkills.IsLumber = true;
            Character a = hit?.GetAttacker();
            ReplaceSkills.LumberFactor = a != null ? ReplaceSkills.ZdoFactor(a, "Lumberjacking Skill Factor") : 0f;
            if (hit != null && hit.m_toolTier >= minToolTier && hit.m_damage.m_chop > 0f && view != null && view.IsValid() && view.IsOwner() && a is Player p)
                ReplaceSkills.InvokeRaise(p, "Lumberjacking IncreaseSkill", 1);
        }
    }

    [HarmonyPatch(typeof(TreeLog), "RPC_Damage")]
    public static class ReplaceSkills_TreeLog
    {
        private static void Prefix(TreeLog __instance, HitData hit) => LumberHandler.Begin(hit, __instance.m_minToolTier, ReplaceSkills.View(__instance));
        private static void Finalizer() => ReplaceSkills.IsLumber = false;
    }

    [HarmonyPatch(typeof(TreeBase), "RPC_Damage")]
    public static class ReplaceSkills_TreeBase
    {
        private static void Prefix(TreeBase __instance, HitData hit) => LumberHandler.Begin(hit, __instance.m_minToolTier, ReplaceSkills.View(__instance));
        private static void Finalizer() => ReplaceSkills.IsLumber = false;
    }

    // ---- 木こり: 倒れる木から受けるダメージ

    [HarmonyPatch(typeof(ImpactEffect), "OnCollisionEnter")]
    public static class ReplaceSkills_ImpactEffect
    {
        internal static bool HitByTree;
        private static void Prefix(ImpactEffect __instance) { if (ReplaceSkills.LumberOn && __instance.GetComponent<TreeLog>() != null) HitByTree = true; }
        private static void Finalizer() => HitByTree = false;
    }

    [HarmonyPatch(typeof(Character), nameof(Character.Damage))]
    public static class ReplaceSkills_TreeFallDamage
    {
        private static void Prefix(Character __instance, HitData hit)
        {
            if (!ReplaceSkills_ImpactEffect.HitByTree || !(__instance is Player p) || hit == null) return;
            hit.ApplyModifier(1f - ReplaceSkills.ZdoFactor(p, "Lumberjacking Skill Factor") * (1f - ReplaceSkillsConfig.LumberFallDamage.Value));
        }
    }

    // ---- 木こり: バニラの木こり（WoodCutting）を隠す。値は捨てずにセーブへ戻す（元の mod と同じ）

    internal static class WoodcuttingHide
    {
        internal const Skills.SkillType Wood = Skills.SkillType.WoodCutting;
        internal static bool Loading;
        internal static Skills.Skill Last, ToSave;
        internal static Skills.Skill Dummy() => new Skills.Skill(new Skills.SkillDef { m_skill = Skills.SkillType.None, m_increseStep = 0f });
    }

    [HarmonyPatch(typeof(Skills), nameof(Skills.Awake))]
    public static class ReplaceSkills_HideWood_Awake
    {
        private static void Prefix(Skills __instance)
        {
            if (!ReplaceSkills.LumberOn || __instance.m_skills == null) return;
            __instance.m_skills.RemoveAll(s =>
            {
                if (s == null || s.m_skill != WoodcuttingHide.Wood) return false;
                if (ReplaceSkills.Lumber.Def.m_icon == null) ReplaceSkills.Lumber.Def.m_icon = s.m_icon;
                return true;
            });
        }
    }

    [HarmonyPatch(typeof(Skills), "GetSkill")]
    public static class ReplaceSkills_HideWood_GetSkill
    {
        private static bool Prefix(Skills.SkillType skillType, ref Skills.Skill __result)
        {
            if (skillType != WoodcuttingHide.Wood || !ReplaceSkills.LumberOn) return true;
            __result = WoodcuttingHide.Last = WoodcuttingHide.Dummy();
            return false;
        }
    }

    [HarmonyPatch(typeof(Skills), "GetSkillDef")]
    public static class ReplaceSkills_HideWood_GetSkillDef
    {
        private static bool Prefix(Skills.SkillType type, ref Skills.SkillDef __result)
        {
            if (type != WoodcuttingHide.Wood || !ReplaceSkills.LumberOn) return true;
            __result = new Skills.SkillDef { m_skill = Skills.SkillType.None, m_increseStep = 0f };
            return false;
        }
    }

    [HarmonyPatch(typeof(Skills), "IsSkillValid")]
    public static class ReplaceSkills_HideWood_IsSkillValid
    {
        private static bool Prefix(Skills.SkillType type, ref bool __result)
        {
            if (type != WoodcuttingHide.Wood || WoodcuttingHide.Loading || !ReplaceSkills.LumberOn) return true;
            __result = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(Skills), nameof(Skills.Load))]
    public static class ReplaceSkills_HideWood_Load
    {
        private static void Prefix() { WoodcuttingHide.Loading = true; WoodcuttingHide.Last = null; }
        private static void Finalizer()
        {
            WoodcuttingHide.Loading = false;
            WoodcuttingHide.ToSave = WoodcuttingHide.Last;
        }
    }

    [HarmonyPatch(typeof(Skills), nameof(Skills.Save))]
    public static class ReplaceSkills_HideWood_Save
    {
        private static readonly AccessTools.FieldRef<Skills, Dictionary<Skills.SkillType, Skills.Skill>> FData =
            AccessTools.FieldRefAccess<Skills, Dictionary<Skills.SkillType, Skills.Skill>>("m_skillData");

        private static void Prefix(Skills __instance)
        {
            if (!ReplaceSkills.LumberOn || WoodcuttingHide.ToSave == null) return;
            WoodcuttingHide.ToSave.m_info.m_skill = WoodcuttingHide.Wood;
            FData(__instance)[WoodcuttingHide.Wood] = WoodcuttingHide.ToSave;
        }

        private static void Finalizer(Skills __instance)
        {
            if (ReplaceSkills.LumberOn) FData(__instance)?.Remove(WoodcuttingHide.Wood);
        }
    }

    [HarmonyPatch]
    public static class ReplaceSkills_HideWood_Cheat
    {
        private static IEnumerable<MethodBase> TargetMethods() => new[]
        {
            AccessTools.Method(typeof(Skills), nameof(Skills.CheatRaiseSkill)),
            AccessTools.Method(typeof(Skills), nameof(Skills.CheatResetSkill)),
        };

        [HarmonyPriority(Priority.First)]
        private static void Prefix(ref string name)
        {
            if (ReplaceSkills.LumberOn && string.Equals(name, "Woodcutting", StringComparison.OrdinalIgnoreCase)) name += " ";
        }
    }

    // =====================================================================
    // 採集
    // =====================================================================

    internal static class ForagingRule
    {
        /// <summary>元の「Foraging」の範囲: 生え直す物で、木（Wood）と竜の卵ではない。</summary>
        internal static bool Is(Pickable p) =>
            p != null && p.m_respawnTimeMinutes > 0f && p.m_itemPrefab != null && p.m_itemPrefab.name != "Wood" && p.m_itemPrefab.name != "DragonEgg";

        internal static bool Picked(Pickable p) => ReplaceSkills.Get<bool>(p, "m_picked");
    }

    [HarmonyPatch(typeof(Pickable), nameof(Pickable.Interact))]
    public static class ReplaceSkills_Pickable_Interact
    {
        private static bool _mass;

        private static void Prefix(Pickable __instance)
        {
            if (!ReplaceSkills.ForagingOn || Player.m_localPlayer == null) return;
            ZDO z = ReplaceSkills.Zdo(__instance);
            if (z != null && ForagingRule.Is(__instance)) z.Set("Foraging Skill Level", ReplaceSkills.Factor(Player.m_localPlayer, ReplaceSkills.Foraging));
        }

        [HarmonyPriority(300)]
        private static void Postfix(Pickable __instance)
        {
            if (_mass || !ReplaceSkills.ForagingOn || Player.m_localPlayer == null || ReplaceSkillsConfig.ForagingMassRange.Value <= 0 || !ForagingRule.Is(__instance)) return;
            _mass = true;
            try
            {
                float r = ReplaceSkills.Factor(Player.m_localPlayer, ReplaceSkills.Foraging) * ReplaceSkillsConfig.ForagingMassRange.Value;
                if (r <= 0f) return;
                int mask = LayerMask.GetMask("item", "Default_small", "piece_nonsolid");
                foreach (Collider c in Physics.OverlapSphere(__instance.transform.position, r, mask))
                {
                    Pickable o = c.GetComponentInParent<Pickable>();
                    if (o != null && o != __instance && ForagingRule.Is(o) && !ForagingRule.Picked(o)) o.Interact(Player.m_localPlayer, false, false);
                }
            }
            finally { _mass = false; }
        }
    }

    [HarmonyPatch(typeof(Pickable), "RPC_Pick")]
    public static class ReplaceSkills_Pickable_RPC_Pick
    {
        private static void Prefix(Pickable __instance, long sender, ref int __state)
        {
            __state = -2;   // -2＝採集ではない
            if (!ReplaceSkills.ForagingOn) return;
            ZNetView v = ReplaceSkills.View(__instance);
            if (v == null || !v.IsValid() || !v.IsOwner() || ForagingRule.Picked(__instance)) { __state = -1; return; }
            if (!ForagingRule.Is(__instance)) return;
            __state = -1;
            Player p = ReplaceSkills.PlayerBySender(sender);
            if (p == null) return;
            ReplaceSkills.InvokeRaise(p, "Foraging IncreaseSkill", 1);
            if (UnityEngine.Random.Range(0f, 1f) < ReplaceSkills.ZdoFactor(p, "Foraging Skill Factor"))
            {
                __state = __instance.m_amount;
                float y = ReplaceSkillsConfig.ForagingYield.Value;
                int n = Mathf.FloorToInt(y);
                __instance.m_amount *= n + (UnityEngine.Random.Range(0f, 1f) < y - n ? 1 : 0);
            }
        }

        private static void Postfix(Pickable __instance, long sender, int __state)
        {
            if (__state == -2 || !ReplaceSkills.ForagingOn) return;
            ZDO z = ReplaceSkills.Zdo(__instance);
            Player p = ReplaceSkills.PlayerBySender(sender);
            if (z == null || p == null) return;
            float mult = Mathf.Max(1f, ReplaceSkillsConfig.ForagingRespawn.Value);
            long picked = z.GetLong("picked_time", 0L);
            long cut = (long)((double)(__instance.m_respawnTimeMinutes * 600000000f * (1f - 1f / mult)) * ReplaceSkills.ZdoFactor(p, "Foraging Skill Factor"));
            z.Set("picked_time", Math.Max(DateTime.MinValue.Ticks, picked - cut));
        }

        private static void Finalizer(Pickable __instance, int __state)
        {
            if (__state >= 0) __instance.m_amount = __state;
        }
    }

    [HarmonyPatch(typeof(Pickable), nameof(Pickable.GetHoverText))]
    public static class ReplaceSkills_Pickable_Hover
    {
        private static void Postfix(Pickable __instance, ref string __result)
        {
            try
            {
                int lv = ReplaceSkillsConfig.ForagingRespawnShowLevel?.Value ?? 0;
                if (!ReplaceSkills.ForagingOn || lv <= 0 || Player.m_localPlayer == null || ZNet.instance == null) return;
                if (!ForagingRule.Picked(__instance) || __instance.m_respawnTimeMinutes <= 0f || __instance.GetComponentInChildren<Collider>() == null) return;
                if (ReplaceSkills.Factor(Player.m_localPlayer, ReplaceSkills.Foraging) < lv / 100f) return;
                ZDO z = ReplaceSkills.Zdo(__instance);
                if (z == null) return;
                TimeSpan left = TimeSpan.FromMinutes(__instance.m_respawnTimeMinutes) - (ZNet.instance.GetTime() - new DateTime(z.GetLong("picked_time", 0L)));
                __result += "\n再生 " + ReplaceSkills.Clock(left);
            }
            catch (Exception e) { FirstN.Log("rs_pick_hover", 3, "[Everheim/置き換え] 採集の表示で落ちた: " + e.Message); }
        }
    }

    // =====================================================================
    // 牧畜
    // =====================================================================

    [HarmonyPatch(typeof(CharacterDrop), nameof(CharacterDrop.GenerateDropList))]
    public static class ReplaceSkills_Ranching_Drop
    {
        private static readonly AccessTools.FieldRef<CharacterDrop, Character> FChar = AccessTools.FieldRefAccess<CharacterDrop, Character>("m_character");

        private static void Postfix(CharacterDrop __instance, List<KeyValuePair<GameObject, int>> __result)
        {
            if (!ReplaceSkills.RanchingOn || __result == null) return;
            Character c = FChar(__instance);
            if (c == null || !c.IsTamed()) return;
            Player p = Player.GetClosestPlayer(__instance.transform.position, 50f);
            if (p == null) return;
            float x = ReplaceSkills.ZdoFactor(p, "Ranching Skill") * (ReplaceSkillsConfig.RanchingDrop.Value - 1f);
            int add = (UnityEngine.Random.Range(0f, 1f) < x % 1f ? 1 : 0) + (int)x;
            for (int i = 0; i < __result.Count; i++) __result[i] = new KeyValuePair<GameObject, int>(__result[i].Key, __result[i].Value * (1 + add));
            ReplaceSkills.InvokeRaise(p, "Ranching IncreaseSkill", 50);
        }
    }

    [HarmonyPatch(typeof(Tameable), "DecreaseRemainingTime")]
    public static class ReplaceSkills_Ranching_Tame
    {
        private static void Prefix(Tameable __instance, ref float time)
        {
            if (!ReplaceSkills.RanchingOn) return;
            Player p = Player.GetClosestPlayer(__instance.transform.position, 10f);
            if (p == null) return;
            time *= 1f + ReplaceSkills.ZdoFactor(p, "Ranching Skill") * (ReplaceSkillsConfig.RanchingTaming.Value - 1f);
            if (UnityEngine.Random.Range(0, 10) == 0) ReplaceSkills.InvokeRaise(p, "Ranching IncreaseSkill", 7);
        }
    }

    [HarmonyPatch(typeof(MonsterAI), "UpdateAI")]
    public static class ReplaceSkills_Ranching_TamingFlag
    {
        internal static bool GettingTamed;
        private static readonly MethodInfo Tameness = AccessTools.Method(typeof(Tameable), "GetTameness");
        private static readonly AccessTools.FieldRef<BaseAI, Character> FChar = AccessTools.FieldRefAccess<BaseAI, Character>("m_character");

        private static void Prefix(MonsterAI __instance)
        {
            if (!ReplaceSkills.RanchingOn) return;
            Character c = FChar(__instance);
            Tameable t = c != null ? c.GetComponent<Tameable>() : null;
            if (t != null && (int)Tameness.Invoke(t, null) > 0) GettingTamed = true;
        }

        private static void Finalizer() => GettingTamed = false;
    }

    [HarmonyPatch(typeof(Player), "GetStealthFactor")]
    public static class ReplaceSkills_Ranching_Calm
    {
        private static bool Prefix(Player __instance, ref float __result)
        {
            int lv = ReplaceSkillsConfig.RanchingCalmLevel?.Value ?? 0;
            if (!ReplaceSkills_Ranching_TamingFlag.GettingTamed || lv <= 0 || !ReplaceSkills.RanchingOn) return true;
            if (ReplaceSkills.ZdoFactor(__instance, "Ranching Skill") < lv / 100f) return true;
            __result = 0f;
            return false;
        }
    }

    [HarmonyPatch(typeof(Tameable), nameof(Tameable.GetStatusString))]
    public static class ReplaceSkills_Ranching_Status
    {
        private static readonly AccessTools.FieldRef<Tameable, Character> FChar = AccessTools.FieldRefAccess<Tameable, Character>("m_character");

        private static readonly MethodInfo IsPregnant = AccessTools.Method(typeof(Procreation), "IsPregnant");

        private static long Ticks(double s) => (long)(s * 10000000.0);

        private static void Postfix(Tameable __instance, ref string __result)
        {
            try
            {
                if (!ReplaceSkills.RanchingOn || Player.m_localPlayer == null || ZNet.instance == null) return;
                Character c = FChar(__instance);
                if (c == null || !c.IsTamed()) return;
                ZDO z = ReplaceSkills.Zdo(__instance);
                if (z == null) return;
                float f = ReplaceSkills.Factor(Player.m_localPlayer, ReplaceSkills.Ranching);
                Procreation pr = __instance.GetComponent<Procreation>();
                int preg = ReplaceSkillsConfig.RanchingPregnancyLevel.Value;
                if (pr != null && preg > 0 && f >= preg / 100f)
                {
                    if ((bool)IsPregnant.Invoke(pr, null))
                    {
                        long end = z.GetLong("pregnant", 0L) + Ticks(pr.m_pregnancyDuration + 1f);
                        long step = Ticks(pr.m_updateInterval);
                        long at = end + (Ticks(ProcreationOffset.Of(pr)) - end) % step;
                        if (at < end) at += step;
                        __result += ", 妊娠 " + ReplaceSkills.Clock(new DateTime(at) - ZNet.instance.GetTime());
                    }
                    else
                    {
                        int pct = Mathf.RoundToInt(z.GetInt("lovePoints", 0) / (float)Mathf.Max(1, pr.m_requiredLovePoints) * 100f);
                        __result += ", 繁殖 " + pct + "%";
                    }
                }
                int food = ReplaceSkillsConfig.RanchingFoodLevel.Value;
                if (food > 0 && f >= food / 100f && !__instance.IsHungry())
                {
                    TimeSpan left = new DateTime(z.GetLong("TameLastFeeding", 0L)).AddSeconds(__instance.m_fedDuration) - ZNet.instance.GetTime();
                    __result += ", 空腹まで " + ReplaceSkills.Clock(left);
                }
            }
            catch (Exception e) { FirstN.Log("rs_tame_status", 3, "[Everheim/置き換え] 牧畜の表示で落ちた: " + e.Message); }
        }
    }

    internal static class ProcreationOffset
    {
        /// <summary>元の mod と同じ: ZDO の ID から決まる、繁殖の判定のずらし（秒）。</summary>
        internal static int Of(Procreation p)
        {
            ZDO z = ReplaceSkills.Zdo(p);
            if (z == null) return 0;
            UnityEngine.Random.State st = UnityEngine.Random.state;
            try
            {
                UnityEngine.Random.InitState(z.m_uid.GetHashCode());
                return (int)(UnityEngine.Random.value * p.m_updateInterval);
            }
            finally { UnityEngine.Random.state = st; }
        }
    }

    [HarmonyPatch(typeof(Procreation), "Awake")]
    public static class ReplaceSkills_Ranching_Procreation
    {
        private static void Postfix(Procreation __instance)
        {
            if (!ReplaceSkills.RanchingOn || ZNet.instance == null) return;
            try
            {
                __instance.CancelInvoke("Procreate");
                double now = ZNet.instance.GetTimeSeconds();
                float first = (float)((__instance.m_updateInterval - now % __instance.m_updateInterval + ProcreationOffset.Of(__instance)) % __instance.m_updateInterval);
                __instance.InvokeRepeating("Procreate", first, __instance.m_updateInterval);
            }
            catch (Exception e) { FirstN.Log("rs_proc", 3, "[Everheim/置き換え] 繁殖の時刻で落ちた: " + e.Message); }
        }
    }

    // =====================================================================
    // 航海（速さは入れない）
    // =====================================================================

    [HarmonyPatch(typeof(WearNTear), nameof(WearNTear.OnPlaced))]
    public static class ReplaceSkills_Sailing_Placed
    {
        private static void Postfix(WearNTear __instance)
        {
            if (!ReplaceSkills.SailingOn || Player.m_localPlayer == null || __instance.GetComponent<Ship>() == null) return;
            ZDO z = ReplaceSkills.Zdo(__instance);
            if (z == null) return;
            z.Set("Sailing Skill Level", ReplaceSkills.Factor(Player.m_localPlayer, ReplaceSkills.Sailing));
            __instance.m_health *= 1f + z.GetFloat("Sailing Skill Level", 0f) * ReplaceSkillsConfig.SailingHealth.Value;
            Player.m_localPlayer.RaiseSkill(ReplaceSkills.Sailing.Id, 35f);
        }
    }

    [HarmonyPatch(typeof(WearNTear), "Awake")]
    public static class ReplaceSkills_Sailing_Health
    {
        private static void Prefix(WearNTear __instance)
        {
            if (!ReplaceSkills.SailingOn || __instance.GetComponent<Ship>() == null) return;
            ZNetView v = __instance.GetComponent<ZNetView>();
            ZDO z = v != null ? v.GetZDO() : null;
            if (z == null) return;   // 置く前の見本（元の mod はここで ×3 にしていた）は触らない
            __instance.m_health *= 1f + z.GetFloat("Sailing Skill Level", 0f) * ReplaceSkillsConfig.SailingHealth.Value;
        }
    }

    [HarmonyPatch(typeof(Minimap), "Explore", new[] { typeof(Vector3), typeof(float) })]
    public static class ReplaceSkills_Sailing_Explore
    {
        private static readonly AccessTools.FieldRef<Player, bool> FAttached = AccessTools.FieldRefAccess<Player, bool>("m_attached");
        private static readonly AccessTools.FieldRef<Player, bool> FShip = AccessTools.FieldRefAccess<Player, bool>("m_attachedToShip");

        private static void Prefix(ref float radius)
        {
            Player p = Player.m_localPlayer;
            if (!ReplaceSkills.SailingOn || p == null || !FAttached(p) || !FShip(p)) return;
            radius *= 1f + ReplaceSkills.Factor(p, ReplaceSkills.Sailing) * ReplaceSkillsConfig.SailingRadius.Value;
        }
    }

    [HarmonyPatch(typeof(Ship), "GetSailForce")]
    public static class ReplaceSkills_Sailing_Gain
    {
        private sealed class Timer { public float Delta; public float Last = Time.fixedTime; }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Ship, Timer> Timers = new System.Runtime.CompilerServices.ConditionalWeakTable<Ship, Timer>();

        private static void Postfix(Ship __instance)
        {
            if (!ReplaceSkills.SailingOn || __instance.m_shipControlls == null) return;
            Timer t = Timers.GetOrCreateValue(__instance);
            long user = __instance.m_shipControlls.GetUser();
            Player p = Player.GetAllPlayers().FirstOrDefault(x => x.GetPlayerID() == user);
            if (p != null && ReplaceSkills.Get<object>(__instance, "m_speed")?.ToString() != "Stop")
            {
                t.Delta += Time.fixedTime - t.Last;
                if (t.Delta > 1f)
                {
                    ReplaceSkills.InvokeRaise(p, "Sailing Skill Increase", 0.5f);
                    t.Delta -= 1f;
                }
            }
            t.Last = Time.fixedTime;
        }
    }

    [HarmonyPatch(typeof(Ladder), nameof(Ladder.Interact))]
    public static class ReplaceSkills_Sailing_Nudge
    {
        private static DateTime _last = DateTime.UtcNow;

        private static bool Prefix(Ladder __instance)
        {
            Player me = Player.m_localPlayer;
            if (!ReplaceSkills.SailingOn || !ReplaceSkillsConfig.SailingNudge.Value || me == null || me.IsSwimming()) return true;
            if (!Input.GetKey(ReplaceSkillsConfig.SailingNudgeKey.Value)) return true;
            if ((DateTime.UtcNow - _last).TotalSeconds < 1.0) return false;
            _last = DateTime.UtcNow;
            Rigidbody body = __instance.GetComponentInParent<Rigidbody>();
            if (body == null) return true;
            if (Math.Abs(Vector3.SignedAngle(body.transform.position - me.transform.position, me.transform.forward, me.transform.up)) < 90f)
                body.AddForce(me.transform.forward * body.mass * ReplaceSkillsConfig.SailingNudgeForce.Value, ForceMode.Impulse);
            return false;
        }
    }

    [HarmonyPatch(typeof(Ladder), nameof(Ladder.GetHoverText))]
    public static class ReplaceSkills_Sailing_NudgeHover
    {
        private static void Postfix(ref string __result)
        {
            if (!ReplaceSkills.SailingOn || !ReplaceSkillsConfig.SailingNudge.Value || Player.m_localPlayer == null || Player.m_localPlayer.IsSwimming()) return;
            bool ja = Localization.instance != null && Localization.instance.GetSelectedLanguage() == "Japanese";
            __result += Localization.instance.Localize("\n[<b><color=yellow>" + ReplaceSkillsConfig.SailingNudgeKey.Value + "</color> + <color=yellow>$KEY_Use</color></b>] " + (ja ? "船を押す" : "Push ship"));
        }
    }

    // =====================================================================
    // 荷運び・不屈・見切り
    // =====================================================================

    [HarmonyPatch(typeof(Character), "UpdateWalking")]
    public static class ReplaceSkills_PackHorse_Gain
    {
        private static float _t;
        private static readonly AccessTools.FieldRef<Character, Vector3> FVel = AccessTools.FieldRefAccess<Character, Vector3>("m_currentVel");
        private static readonly AccessTools.FieldRef<Humanoid, Inventory> FInv = AccessTools.FieldRefAccess<Humanoid, Inventory>("m_inventory");

        private static void Postfix(Character __instance, float dt)
        {
            if (!(__instance is Player p) || p != Player.m_localPlayer || !ReplaceSkills.PackHorseOn) return;
            Inventory inv = FInv(p);
            if (inv == null || FVel(p).magnitude <= 0.1f || p.GetMaxCarryWeight() * 0.9f > inv.GetTotalWeight()) return;
            _t += dt;
            if (_t > 1f)
            {
                _t = 0f;
                p.RaiseSkill(ReplaceSkills.PackHorse.Id);
            }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.GetMaxCarryWeight))]
    public static class ReplaceSkills_PackHorse_Weight
    {
        private static void Postfix(Player __instance, ref float __result)
        {
            if (ReplaceSkills.PackHorseOn) __result *= 1f + ReplaceSkills.Factor(__instance, ReplaceSkills.PackHorse);
        }
    }

    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    public static class ReplaceSkills_Tenacity
    {
        private static void Prefix(Character __instance, HitData hit)
        {
            if (!(__instance is Player p) || hit == null || !ReplaceSkills.TenacityOn) return;
            p.RaiseSkill(ReplaceSkills.Tenacity.Id, (float)Math.Sqrt(Math.Max(0f, hit.GetTotalDamage())));
            hit.ApplyModifier(1f - ReplaceSkills.Factor(p, ReplaceSkills.Tenacity) * 0.2f);
        }
    }

    [HarmonyPatch(typeof(Player), "UpdateDodge")]
    public static class ReplaceSkills_Evasion
    {
        private static readonly AccessTools.FieldRef<Player, float> FQueued = AccessTools.FieldRefAccess<Player, float>("m_queuedDodgeTimer");

        private static void Prefix(Player __instance, out float __state)
        {
            __state = 1f;
            if (!ReplaceSkills.EvasionOn) return;
            __state = 1f - ReplaceSkills.Factor(__instance, ReplaceSkills.Evasion) * 0.5f;
            __instance.m_dodgeStaminaUsage *= __state;
        }

        private static void Postfix(Player __instance, float __state)
        {
            if (!ReplaceSkills.EvasionOn || __state <= 0f) return;
            __instance.m_dodgeStaminaUsage /= __state;
            if (__instance.InDodge() && FQueued(__instance) == 0f) __instance.RaiseSkill(ReplaceSkills.Evasion.Id);
        }
    }
}
