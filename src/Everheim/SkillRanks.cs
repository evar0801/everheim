using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 108_SkillRanks — 段のあるスキル（2026-11-19）。
    ///
    /// 作者の言葉:「木材、石、鉱石の重量を10%/20%/30%/40%/50%下げる最大Lv5で消費SP1/1/2/2/3のパッシブスキル"軽量化-資材と鉱石"・
    ///   0.5秒スピードが20%/40%/60%/80%/100%速くなる、移動速度が-20%以下だと使用できないという盾役や、防御力を積みすぎて足が遅いプレイヤーは使えない。
    ///   ただし、Lv5まで上げるとその重量制限が-50%になる、想定は回避枠のアクティブスキル"縮地"を追加したい。」
    ///
    ///   ・軽量化-資材と鉱石（パッシブ・Lighten）: 自分の持ち物の重さの合計から、木材・石・鉱石の重さを段×10% 引く（Inventory.UpdateTotalWeight の後置き）。
    ///     品ごとの重さの表示はそのまま（合計だけが軽くなる）。パッシブの欄でオフにできる（休息中だけ）。
    ///   ・縮地（アクティブ・回避の仲間・Shukuchi）: 押すと 0.5秒 走る速さ＋段×20%。装備の移動の補正が -20% 以下（Lv5 は -50% 以下）なら出ない。
    ///     スタミナはバニラの回避と同じ量を使う（推奨で決めた＝作者未決裁）。ローリング・ステップと同じく、枠に載せられるのは回避の仲間のうち1つだけ（ActiveBar.cs）。
    ///   ・SP は2つとも 1/1/2/2/3（縮地の値段は作者が言っていないので、軽量化と同じにした＝推奨で決めた）。
    /// </summary>
    internal static class SkillRanksConfig
    {
        public const string Section = "108_SkillRanks";
        public const int Max = 5;
        public static ConfigEntry<string> LightenSp, ShukuchiSp, LightenItems;
        public static ConfigEntry<float> LightenPct, ShukuchiSpeed, ShukuchiSec, ShukuchiLimit, ShukuchiLimitMax, ShukuchiStamina;

        public static void Bind(ConfigFile c)
        {
            LightenSp = c.Bind(Section, "LightenSp", "1,1,2,2,3", "軽量化-資材と鉱石の Lv1〜5 に上げる SP（カンマ区切り）。");
            LightenPct = c.Bind(Section, "LightenPctPerLevel", 10f, "軽量化-資材と鉱石の、1段あたりに減らす重さ（%）。");
            LightenItems = c.Bind(Section, "LightenItems",
                "Wood,FineWood,RoundLog,ElderBark,YggdrasilWood,Blackwood,Stone,Grausten,BlackMarble,Flint,Obsidian,*Ore,*OreNew,*Scrap",
                "軽量化-資材と鉱石で軽くする品（prefab 名・* は前後の一致）。木材・石・鉱石。");
            ShukuchiSp = c.Bind(Section, "ShukuchiSp", "1,1,2,2,3", "縮地の Lv1〜5 に上げる SP（カンマ区切り）。");
            ShukuchiSpeed = c.Bind(Section, "ShukuchiSpeedPerLevel", 0.2f, "縮地の、1段あたりに速くする分（0.2＝＋20%）。");
            ShukuchiSec = c.Bind(Section, "ShukuchiSeconds", 0.5f, "縮地が続く秒数。");
            ShukuchiLimit = c.Bind(Section, "ShukuchiSlowLimit", -0.2f, "装備の移動の補正がこれ以下なら縮地は出ない（-0.2＝-20%）。");
            ShukuchiLimitMax = c.Bind(Section, "ShukuchiSlowLimitLv5", -0.5f, "Lv5 のときの、上の線。");
            ShukuchiStamina = c.Bind(Section, "ShukuchiStaminaMult", 1f, "縮地のスタミナ（バニラの回避と同じ量 × この倍率）。");
            ServerConfig.Register("rkLiSp", () => LightenSp.Value);
            ServerConfig.Register("rkLiPct", () => N(LightenPct.Value));
            ServerConfig.Register("rkLiItems", () => LightenItems.Value);
            ServerConfig.Register("rkShSp", () => ShukuchiSp.Value);
            ServerConfig.Register("rkShSpd", () => N(ShukuchiSpeed.Value));
            ServerConfig.Register("rkShSec", () => N(ShukuchiSec.Value));
            ServerConfig.Register("rkShLim", () => N(ShukuchiLimit.Value));
            ServerConfig.Register("rkShLim5", () => N(ShukuchiLimitMax.Value));
            ServerConfig.Register("rkShSta", () => N(ShukuchiStamina.Value));
        }

        private static string N(float v) => v.ToString(CultureInfo.InvariantCulture);

        /// <summary>段 lv（1〜5）に上げる SP。</summary>
        public static int Sp(string id, int lv)
        {
            if (id == DungeonMapping.Id) return DungeonMappingConfig.Sp(lv);   // マッピング（DungeonMapping.cs・PoC）
            if (id == MiningLuck.Id) return MiningLuck.SpAt(lv);   // 掘り当て（MiningLuck.cs）
            string raw = id == SkillCatalog.Shukuchi ? ServerConfig.GetString("rkShSp", ShukuchiSp?.Value ?? "1,1,2,2,3")
                                                     : ServerConfig.GetString("rkLiSp", LightenSp?.Value ?? "1,1,2,2,3");
            string[] p = (raw ?? "").Split(',');
            int v;
            if (lv >= 1 && lv <= p.Length && int.TryParse(p[lv - 1].Trim(), out v)) return Math.Max(0, v);
            return 1;
        }

        public static float LightenFrac(int lv) => Mathf.Clamp01(lv * ServerConfig.GetFloat("rkLiPct", LightenPct?.Value ?? 10f) / 100f);
        public static string Items() => ServerConfig.GetString("rkLiItems", LightenItems?.Value ?? "");
        public static float Speed(int lv) => lv * ServerConfig.GetFloat("rkShSpd", ShukuchiSpeed?.Value ?? 0.2f);
        public static float Seconds() => Mathf.Max(0.05f, ServerConfig.GetFloat("rkShSec", ShukuchiSec?.Value ?? 0.5f));
        public static float Limit(int lv) => lv >= Max ? ServerConfig.GetFloat("rkShLim5", ShukuchiLimitMax?.Value ?? -0.5f)
                                                       : ServerConfig.GetFloat("rkShLim", ShukuchiLimit?.Value ?? -0.2f);
        public static float Stamina() => Mathf.Max(0f, ServerConfig.GetFloat("rkShSta", ShukuchiStamina?.Value ?? 1f));
    }

    internal static class SkillRanks
    {
        internal static bool IsRanked(string id) => id == SkillCatalog.Shukuchi || id == PassiveIds.Lighten || id == SkillCatalog.Backstep || id == DungeonMapping.Id || id == MiningLuck.Id;

        /// <summary>その段のあるスキルの上限（跳び退きは覚えるだけ＝1）。</summary>
        internal static int MaxOf(string id) => id == SkillCatalog.Backstep ? 1 : SkillRanksConfig.Max;

        /// <summary>次の段へ上げる SP（もう上げられないなら -1）。</summary>
        internal static int Cost(SkillState st, string id)
        {
            int now = st.RankOf(id);
            if (now >= MaxOf(id)) return -1;
            return id == SkillCatalog.Backstep ? BackstepSkill.Sp() : SkillRanksConfig.Sp(id, now + 1);
        }

        internal static bool Up(Player p, string id, out string why)
        {
            why = "";
            SkillState st = SkillSystem.Of(p);
            if (st == null) { why = "off"; return false; }
            int cost = Cost(st, id);
            if (cost < 0) { why = "max"; return false; }
            if (cost > st.Available) { why = "SP"; return false; }
            int lv = st.RankOf(id) + 1;
            st.Rank[id] = lv;
            st.SpentOnRank += cost;
            SkillSystem.Save(p, st);
            if (id == PassiveIds.Lighten) Lighten.Refresh(p);
            Plugin.Log.LogInfo($"{SkillSystem.Tag} {id} を Lv{lv} にした（SP {cost}・残り {st.Available}）");
            return true;
        }
    }

    // ------------------------------------------------ 軽量化-資材と鉱石

    internal static class Lighten
    {
        private static string _src;
        private static readonly List<string> _pats = new List<string>();

        internal static int Level(Player p)
        {
            SkillState st = SkillSystem.Of(p);
            return st == null || st.PassiveOff.Contains(PassiveIds.Lighten) ? 0 : st.RankOf(PassiveIds.Lighten);
        }

        internal static bool Match(string name)
        {
            string raw = SkillRanksConfig.Items() ?? "";
            if (raw != _src)
            {
                _src = raw;
                _pats.Clear();
                foreach (string s in raw.Split(',')) if (s.Trim().Length > 0) _pats.Add(s.Trim());
            }
            foreach (string pt in _pats)
            {
                bool head = pt.StartsWith("*"), tail = pt.EndsWith("*");
                string core = pt.Trim('*');
                if (head && tail ? name.IndexOf(core, StringComparison.OrdinalIgnoreCase) >= 0
                    : head ? name.EndsWith(core, StringComparison.OrdinalIgnoreCase)
                    : tail ? name.StartsWith(core, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(name, core, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>段やオン・オフが変わったら、合計の重さを数え直させる。</summary>
        internal static void Refresh(Player p)
        {
            try { Traverse.Create(p?.GetInventory()).Method("UpdateTotalWeight").GetValue(); } catch { }
        }
    }

    [HarmonyPatch(typeof(Inventory), "UpdateTotalWeight")]
    internal static class Lighten_TotalWeight
    {
        private static readonly AccessTools.FieldRef<Inventory, float> Total = AccessTools.FieldRefAccess<Inventory, float>("m_totalWeight");

        private static void Postfix(Inventory __instance)
        {
            try
            {
                Player p = Player.m_localPlayer;
                if (p == null || __instance == null || !ReferenceEquals(__instance, p.GetInventory())) return;
                int lv = Lighten.Level(p);
                if (lv <= 0) return;
                float frac = SkillRanksConfig.LightenFrac(lv), cut = 0f;
                foreach (ItemDrop.ItemData it in __instance.GetAllItems())
                {
                    string n = it?.m_dropPrefab != null ? it.m_dropPrefab.name : null;
                    if (n != null && Lighten.Match(n)) cut += it.GetWeight() * frac;
                }
                if (cut > 0f) Total(__instance) = Mathf.Max(0f, Total(__instance) - cut);
            }
            catch (Exception e) { FirstN.Log("lighten", 3, $"{SkillSystem.Tag} 軽量化で落ちた: {e.Message}"); }
        }
    }

    // ------------------------------------------------ 縮地

    internal static class Shukuchi
    {
        internal const string SeName = "Everheim_Shukuchi";
        private static float _until;

        internal static bool AllowsSpeed(string seName) => seName == SeName;

        internal static int Level(Player p) => SkillSystem.Of(p)?.RankOf(SkillCatalog.Shukuchi) ?? 0;

        /// <summary>縮地を出す。足が遅すぎる・スタミナが足りない・走っている最中なら出ない。</summary>
        internal static bool TryStart(Player p, out string why)
        {
            why = "";
            int lv = Level(p);
            if (p == null || lv <= 0) { why = "not learned"; return false; }
            if (Time.time < _until) { why = "active"; return false; }
            if (p.IsDead() || p.IsEncumbered() || p.InAttack() || p.IsStaggering() || !p.IsOnGround()) { why = "state"; return false; }
            float move = p.GetEquipmentMovementModifier(), lim = SkillRanksConfig.Limit(lv);
            if (move <= lim + 1e-4f)
            {
                p.Message(MessageHud.MessageType.Center, SkillSystemUi.Ja() ? "移動速度 " + Mathf.RoundToInt(move * 100f) + "%" : "Movement " + Mathf.RoundToInt(move * 100f) + "%");
                why = "slow " + move;
                return false;
            }
            float sta = p.m_dodgeStaminaUsage * SkillRanksConfig.Stamina();
            if (!p.HaveStamina(sta)) { Hud.instance?.StaminaBarEmptyFlash(); why = "stamina"; return false; }
            p.UseStamina(sta);
            float sec = SkillRanksConfig.Seconds();
            SE_Stats se = ScriptableObject.CreateInstance<SE_Stats>();
            se.name = SeName;
            se.m_name = SkillSystemUi.Ja() ? "縮地" : "Shukuchi";
            se.m_icon = SkillCatalog.Icon(p, new SkillEntry { Id = SkillCatalog.Shukuchi, Kind = SkillKind.Active });
            se.m_ttl = sec;
            se.m_speedModifier = SkillRanksConfig.Speed(lv);
            p.GetSEMan().AddStatusEffect(se, true);
            _until = Time.time + sec;
            p.RaiseSkill(Skills.SkillType.Dodge, 0.1f);
            Plugin.Log.LogInfo($"{SkillSystem.Tag} 縮地 Lv{lv}: +{se.m_speedModifier * 100f:0}% {sec:0.##}秒（装備の移動 {move * 100f:0}%）");
            return true;
        }
    }
}
