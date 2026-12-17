using System;
using System.Globalization;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 決まったキャラの全スキルを一度だけ上げる贈り物（節 `294_SkillGift`・2026-11-21）。
    ///
    /// 作者の言葉:「友人Bにすべてのスキルレベルを10増やしてほしい。」
    ///
    /// サーバーの cfg の Gifts に「キャラ名:上げる量:印」を書くと、そのキャラで入った本人の端末が、
    /// 持っているスキルも持っていないスキルも全部（Skills.m_skills の定義の全部）を量だけ上げる（上限 100）。
    /// 受け取ったら Player.m_customData に印を残すので、同じ印では二度と上がらない。新しく贈るときは印を変える。
    /// </summary>
    internal static class SkillGiftConfig
    {
        public const string Section = "294_SkillGift";
        public static ConfigEntry<string> Gifts;

        public static void Bind(ConfigFile c)
        {
            Gifts = c.Bind(Section, "Gifts", "",
                "キャラ名:上げる量:印 を ; 区切りで。そのキャラの全スキルを一度だけ上げる（上限 100）。同じ印では二度と上がらない。空なら何もしない。");
            ServerConfig.Register("skGift", () => Gifts.Value);
        }
    }

    internal static class SkillGift
    {
        private const string Tag = "[Everheim/スキルの贈り物]";
        private static readonly MethodInfo GetSkillM = AccessTools.Method(typeof(Skills), "GetSkill");
        private static float _next;

        internal static void Tick(Player p)
        {
            if (p == null || p != Player.m_localPlayer || Time.time < _next) return;
            _next = Time.time + 3f;
            string raw = ServerConfig.GetString("skGift", SkillGiftConfig.Gifts != null ? SkillGiftConfig.Gifts.Value : "") ?? "";
            if (raw.Length == 0) return;
            string me = p.GetPlayerName();
            foreach (string part in raw.Split(';'))
            {
                string[] f = part.Split(':');
                if (f.Length < 3) continue;
                if (f[0].Trim() != me) continue;
                if (!float.TryParse(f[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float add) || add == 0f) continue;
                string key = "everheim_skillgift_" + f[2].Trim();
                if (p.m_customData.ContainsKey(key)) continue;
                int n = Give(p, add);
                p.m_customData[key] = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                p.Message(MessageHud.MessageType.Center, $"スキル +{ServerConfig.Num(add)}");
                Plugin.Log.LogInfo(Tag + $"{me} の全スキル {n} 個を +{ServerConfig.Num(add)}（印 {f[2].Trim()}）");
            }
        }

        private static int Give(Player p, float add)
        {
            Skills sk = p.GetSkills();
            if (sk == null || GetSkillM == null) return 0;
            int n = 0;
            foreach (Skills.SkillDef def in sk.m_skills)
            {
                if (def == null || def.m_skill == Skills.SkillType.None || def.m_skill == Skills.SkillType.All) continue;
                if (!(GetSkillM.Invoke(sk, new object[] { def.m_skill }) is Skills.Skill s)) continue;
                s.m_level = Mathf.Clamp(s.m_level + add, 0f, 100f);
                s.m_accumulator = 0f;
                n++;
            }
            return n;
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class Player_Update_SkillGift
    {
        private static void Postfix(Player __instance)
        {
            try { SkillGift.Tick(__instance); }
            catch (Exception e) { FirstN.Log("skill_gift_err", 3, "[Everheim/スキルの贈り物] 例外: " + e.Message); }
        }
    }
}
