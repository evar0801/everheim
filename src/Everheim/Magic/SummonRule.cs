using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 召喚のコスト・封印の割合・星の計算（2026-11-30・docs/design/magic_rework_20261130.md の 11〜15・V-779）。
    /// ゲームの物を触らない。tools/offline_check の SummonRuleCheck が表と突き合わせる。
    ///
    /// 作者の言葉:「血魔法のスキルレベル次第で自身が持てる召喚コストが変動するのが良いと思う。」
    ///   「1秒3%分で99%上限だときれいに30秒ぐらいになるね。不発は無し。」「封印の最大体力は60秒かけて戻るのは良い案。」
    ///   「魔物の品質は、かけたHPが本来その敵が星が付いたときのHP値に達したとき、星付きになるのはどう？」「本来HPかコスト×5の高い方を採用にしよう。」
    /// </summary>
    internal static class SummonRule
    {
        public const int MaxStars = 3;
        public const float BaseHpPerCost = 5f;

        /// <summary>魔物（元の敵の prefab 名）ごとのコスト。</summary>
        internal static readonly Dictionary<string, int> Costs = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            // 草原
            { "Boar", 1 }, { "Neck", 1 }, { "GreenSpider", 3 },
            // 黒い森
            { "Greydwarf", 1 }, { "Skeleton", 1 }, { "Greydwarf_Elite", 3 }, { "Troll", 6 },
            // 沼
            { "Blob", 2 }, { "Draugr", 2 }, { "Surtling", 3 }, { "Draugr_Ranged", 4 }, { "Wraith", 4 }, { "Abomination", 8 },
            // 山
            { "Bat", 1 }, { "Wolf", 3 }, { "Ulv", 3 }, { "Hatchling", 5 }, { "Fenring_Cultist", 5 }, { "Fenring", 6 }, { "StoneGolem", 8 },
            // 平地
            { "Goblin", 4 }, { "GoblinArcher", 5 }, { "BlobTar", 5 }, { "GoblinShaman", 7 }, { "Lox", 8 }, { "GoblinBrute", 9 }, { "Deathsquito", 16 },
            // 霧の地
            { "Seeker", 6 }, { "Tick", 10 }, { "SeekerBrute", 12 }, { "Gjall", 14 },
            // 灰の地
            { "BlobLava", 6 }, { "Charred_Archer", 8 }, { "Asksvin", 9 }, { "Charred_Melee", 12 }, { "FallenValkyrie", 16 }, { "Morgen", 18 },
            // 作者と決めた表に無いが、今の杖とトーテムで呼べる物（推奨で決めた・作者未決裁）
            { "Bjorn", 6 }, { "Unbjorn", 9 }, { "Moose", 8 },
            { "BMP_NeckFriendly", 3 }, { "BMP_ArmoredSkellies", 4 },
            { "BMP_ToxicSlime_Friendly", 4 }, { "BMP_FierySlime_Friendly", 4 }, { "BMP_IcycleSlime_Friendly", 4 }, { "BMP_LightningSlime_Friendly", 4 },
        };

        /// <summary>召喚の prefab 名 → 元の敵の prefab 名（BMR_Summon＋元の名前 は、頭を外すだけなので書かない）。</summary>
        internal static readonly Dictionary<string, string> Alias = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "BMR_SummonCharredMelee", "Charred_Melee" },
            { "Skeleton_Friendly", "Skeleton" }, { "Troll_Summoned", "Troll" },
            { "Bjorn_spiritcaller", "Bjorn" }, { "Moose_spiritcaller", "Moose" }, { "Wolf_spiritcaller", "Wolf" }, { "Boar_spiritcaller", "Boar" },
            { "BMP_CultistFriendly", "Fenring_Cultist" }, { "BMP_AsksvinFriendly", "Asksvin" }, { "BMP_CharredMeleeFriendly", "Charred_Melee" },
            { "BMP_CharredRangeFriendly", "Charred_Archer" }, { "BMP_HatchlingFriendly", "Hatchling" }, { "BMP_SeekerBruteFriendly", "SeekerBrute" },
            { "BMP_ValkyrieFriendly", "FallenValkyrie" }, { "BMP_BjornFriendly", "Bjorn" }, { "BMP_VileFriendly", "Unbjorn" },
            { "SummonedSurtling_TW", "Surtling" }, { "SummonedGolem_TW", "StoneGolem" },
        };

        private const string RevampHead = "BMR_Summon";

        /// <summary>召喚の prefab 名から、元の敵の prefab 名。分からなければそのまま。</summary>
        public static string Origin(string prefab)
        {
            if (string.IsNullOrEmpty(prefab)) return "";
            if (Alias.TryGetValue(prefab, out string a)) return a;
            if (prefab.StartsWith(RevampHead, StringComparison.Ordinal))
            {
                string rest = prefab.Substring(RevampHead.Length);
                if (Costs.ContainsKey(rest)) return rest;
            }
            return prefab;
        }

        /// <summary>コスト。表に無い魔物（後から入った mod など）は体力 100 ごとに 1（1〜18）。</summary>
        public static int Cost(string prefab, float originHp)
        {
            if (Costs.TryGetValue(Origin(prefab), out int c)) return c;
            return Math.Max(1, Math.Min(18, (int)Math.Ceiling(originHp / 100f)));
        }

        /// <summary>魔物ごとのコストの並び。1体だけ、または全部同じコストなら数字だけ。同じ名前・同じコストは1つにまとめる。</summary>
        public static string CostText(IList<string> names, IList<int> costs, bool ja)
        {
            if (names == null || costs == null || names.Count == 0 || names.Count != costs.Count) return null;
            bool same = true;
            for (int i = 1; i < costs.Count; i++) if (costs[i] != costs[0]) same = false;
            if (same) return costs[0].ToString();
            var parts = new List<string>();
            for (int i = 0; i < names.Count; i++)
            {
                string s = names[i] + " " + costs[i];
                if (!parts.Contains(s)) parts.Add(s);
            }
            return string.Join(ja ? "・" : " / ", parts.ToArray());
        }

        /// <summary>
        /// 前の形の記録（番号が ZDOID）のうち、この召喚の物を探す。-1＝無い。ZDOID はサーバーを立て直すと変わる（ZDO.Load が m_uid を振り直す・段B）ので、
        /// 番号ではなく、記録と召喚の両方に書いてある封印の量で合わせる（記録は小数2桁）。free[i]＝前の形で、まだどの召喚とも合わせていない記録。
        /// </summary>
        public static int MatchOld(IList<float> amounts, IList<bool> free, float seal)
        {
            for (int i = 0; i < amounts.Count; i++)
                if (free[i] && Math.Abs(amounts[i] - seal) < 0.006f) return i;
            return -1;
        }

        /// <summary>世界に入ってからこの秒数のうちに召喚と合わなかった前の形の記録は手放す（残すと、居ない召喚が最大体力とコストを占め続ける）。</summary>
        public const float OldGrace = 60f;

        public static bool DropOld(bool old, bool seen, float sinceEnter)
        {
            return old && !seen && sinceEnter >= OldGrace;
        }

        /// <summary>持てるコスト（血の魔法 per ごとに +1）。</summary>
        public static int Capacity(float bloodLevel, int baseCost, float per)
        {
            return baseCost + (int)Math.Floor(Math.Max(0f, bloodLevel) / Math.Max(0.1f, per) + 1e-4f);
        }

        /// <summary>もう1体出せるか。</summary>
        public static bool Fits(int used, int cost, int capacity)
        {
            return used + cost <= capacity;
        }

        /// <summary>詠唱の1こまで封印の割合を進める（perSecond＝1秒の割合・speed＝1＋詠唱速度の合計）。</summary>
        public static float Step(float share, float dt, float speed, float perSecond, float max)
        {
            return Math.Min(Math.Max(0f, max), share + Math.Max(0f, dt) * Math.Max(0f, speed) * perSecond);
        }

        /// <summary>この詠唱で届く割合の上限: 全部の封印の合計が 食事の最大体力 × cap を超えない。</summary>
        public static float MaxShare(float rawMax, float sealedNow, float cap)
        {
            return rawMax <= 0f ? 0f : Math.Max(0f, cap - sealedNow / rawMax);
        }

        /// <summary>封印する量。どんなに短い詠唱でも 1（不発なし）。1 も残っていなければ 0（出せない）。</summary>
        public static float Amount(float rawMax, float share, float sealedNow, float cap)
        {
            float room = rawMax * cap - sealedNow;
            if (room < 1f) return 0f;
            return Math.Min(room, Math.Max(1f, rawMax * share));
        }

        /// <summary>星の基準の体力＝本来の体力とコスト×5 の高い方。</summary>
        public static float BaseHp(float originHp, int cost)
        {
            return Math.Max(originHp, cost * BaseHpPerCost);
        }

        /// <summary>星の数: かけた体力が 基準×2^星 に届いた一番上（0〜3）。</summary>
        public static int Stars(float hp, float baseHp)
        {
            int s = 0;
            while (s < MaxStars && hp + 0.01f >= baseHp * (1 << (s + 1))) s++;
            return s;
        }

        /// <summary>基準に届かない召喚の攻撃の割合（下限 floor）。届いていれば 1。</summary>
        public static float Attack(float hp, float baseHp, float floor)
        {
            if (baseHp <= 0f || hp >= baseHp) return 1f;
            return Math.Max(floor, hp / baseHp);
        }

        /// <summary>倒れた召喚の封印のうち、まだ戻っていない分。</summary>
        public static float Held(float amount, float remain, float total)
        {
            if (total <= 0f || remain <= 0f) return 0f;
            return amount * Math.Min(1f, remain / total);
        }

        /// <summary>詠唱を切るか。</summary>
        public static bool Interrupts(bool casting, bool staggering)
        {
            return casting && staggering;
        }
    }

    internal static class SummonConfig
    {
        public static ConfigEntry<float> SharePerSecond, ShareCap, ReturnSeconds, CostPerBlood, AttackFloor;
        public static ConfigEntry<int> CostBase;

        public static void Bind(ConfigFile c)
        {
            const string sec = MagicConfig.Section;
            SharePerSecond = c.Bind(sec, "SummonSharePerSecond", 3f, "召喚の詠唱: 1秒ごとに封印する最大体力の割合（%）。詠唱速度の合計だけ速くなる。");
            ShareCap = c.Bind(sec, "SummonShareCap", 99f, "召喚で封印できる最大体力の割合の上限（%・今の封印との合計）。");
            ReturnSeconds = c.Bind(sec, "SummonReturnSeconds", 60f, "召喚が倒れた・解けたとき、封印した最大体力が戻り切るまでの秒数。");
            CostBase = c.Bind(sec, "SummonCostBase", 4, "血の魔法 0 で持てる召喚コスト。");
            CostPerBlood = c.Bind(sec, "SummonCostPerBlood", 5f, "血の魔法がこのレベル上がるごとに、持てる召喚コストが 1 増える。");
            AttackFloor = c.Bind(sec, "SummonAttackFloor", 0.3f, "かけた体力が基準に届かない召喚の攻撃の下限（割合）。");
            ServerConfig.Register("sumSp", () => ServerConfig.Num(SharePerSecond.Value));
            ServerConfig.Register("sumSc", () => ServerConfig.Num(ShareCap.Value));
            ServerConfig.Register("sumRs", () => ServerConfig.Num(ReturnSeconds.Value));
            ServerConfig.Register("sumCb", () => ServerConfig.Num(CostBase.Value));
            ServerConfig.Register("sumCp", () => ServerConfig.Num(CostPerBlood.Value));
            ServerConfig.Register("sumAf", () => ServerConfig.Num(AttackFloor.Value));
        }

        /// <summary>1秒に封印する割合（0〜1）。</summary>
        public static float PerSecond => Mathf.Max(0f, ServerConfig.GetFloat("sumSp", SharePerSecond.Value)) / 100f;
        public static float Cap => Mathf.Clamp(ServerConfig.GetFloat("sumSc", ShareCap.Value), 1f, 99f) / 100f;
        public static float Return => ServerConfig.GetFloat("sumRs", ReturnSeconds.Value);
        public static float Floor => Mathf.Clamp01(ServerConfig.GetFloat("sumAf", AttackFloor.Value));
        public static int Capacity(float blood) => SummonRule.Capacity(blood, Mathf.RoundToInt(ServerConfig.GetFloat("sumCb", CostBase.Value)), ServerConfig.GetFloat("sumCp", CostPerBlood.Value));
    }
}
