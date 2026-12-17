using System;

namespace Everheim
{
    /// <summary>
    /// 🔴 手配度の判断だけを切り出した純粋な関数（Unity に触らない・offline_check の DvergrWantedCheck で表と突き合わせる）。
    ///
    /// 2026-12-05 の直し（友人「ドヴェルグ少し殴っただけなのに手配度星5問題(星5になったら消えない？)」）:
    ///  ①1発ごとに4点を足していた → 同じドヴェルグへの暴行は <c>AssaultCooldown</c> 秒に1回だけ数える
    ///    （連撃・燃焼や毒の継続ダメージ・破片石の範囲攻撃が、1秒で何回も「暴行」になっていた）。
    ///  ②1つの騒ぎで上がる点に上限（<c>IncidentCap</c>）。殺し・強奪は上限の外。
    ///  ③もう敵になっているドヴェルグ（手配で襲ってくる）を殴るのは「抵抗」＝★は少しだけ・信用は下げない。
    ///    直す前は、襲われて殴り返すたびに4点ずつ上がり、★が上がる→もっと襲われる、の螺旋になっていた。
    ///  ④★3以上は時間で一切下がらなかった → どの★も時間で下がる（霧の外は速く・霧の中は遅く）。
    ///  ⑤詫び金は点数×120 で上限が無かった（98点で 11,760 コイン）→ 上限 <c>AtonementMax</c>。
    ///  ⑥すでに★が付いて困っている人は、版の恩赦の印（<c>Amnesty</c>）が変わったときに1回だけ解ける。
    /// </summary>
    internal static class DvergrWantedRules
    {
        /// <summary>同じ相手への暴行を、今回は点に数えるか。last が負＝まだ数えていない。</summary>
        public static bool CountHit(float now, float last, float cooldown)
        {
            if (last < 0f) return true;
            return now - last >= cooldown;
        }

        /// <summary>
        /// ドヴェルグ本体を殴った・倒したときの罪の種類。
        /// pursuer: 追っ手／hostile: このプレイヤーを今敵とみなしている（手配で襲ってくる）。
        /// </summary>
        public static string HitKind(bool pursuer, bool hostile, bool dead)
        {
            if (pursuer || hostile) return DvergrWanted.KindResist;
            return dead ? DvergrWanted.KindMurder : DvergrWanted.KindAssault;
        }

        /// <summary>DvergrConfig.Pts の添え字（殴る/壊す/強奪/暴行/殺害/追っ手を殴る/追っ手を倒す）。</summary>
        public static int HitPtsIndex(bool pursuer, bool hostile, bool dead)
        {
            if (pursuer || hostile) return dead ? 6 : 5;
            return dead ? 4 : 3;
        }

        /// <summary>
        /// 1つの騒ぎ（同じ場所の続けざまの罪）に、今回いくつ足すか。
        /// soFar: この騒ぎですでに足した点／add: 今回の点／cap: 上限（0 以下は上限なし）／uncapped: 殺し・強奪は上限の外。
        /// </summary>
        public static int CapIncident(int soFar, int add, int cap, bool uncapped)
        {
            if (add <= 0) return 0;
            if (uncapped || cap <= 0) return add;
            int room = cap - Math.Max(0, soFar);
            if (room <= 0) return 0;
            return Math.Min(add, room);
        }

        /// <summary>★の数（StarThresholds の何段目まで届いたか）。</summary>
        public static int Stars(float pts, int[] thresholds)
        {
            if (pts <= 0f || thresholds == null) return 0;
            int s = 0;
            for (int i = 0; i < thresholds.Length && i < 5; i++)
                if (pts >= thresholds[i]) s = i + 1;
            return s;
        }

        /// <summary>
        /// 時間で下がったあとの点数。通報待ちの間は下げない。
        /// permanentFromStar: この★以上は下げない（0 以下＝どの★も下がる。直す前の動き＝3）。
        /// </summary>
        public static float Decay(float pts, float dtSec, bool inMist, bool pending,
                                  float perMinOutside, float perMinInMist, int permanentFromStar, int[] thresholds)
        {
            if (pts <= 0f || pending || dtSec <= 0f) return Math.Max(0f, pts);
            if (permanentFromStar > 0 && Stars(pts, thresholds) >= permanentFromStar) return pts;
            float rate = inMist ? perMinInMist : perMinOutside;
            if (rate <= 0f) return pts;
            return Math.Max(0f, pts - rate * dtSec / 60f);
        }

        /// <summary>詫び金。max が 0 以下なら上限なし。</summary>
        public static int AtonementCost(int pts, int perPoint, int max)
        {
            if (pts <= 0 || perPoint <= 0) return 0;
            long c = (long)pts * perPoint;
            if (max > 0 && c > max) c = max;
            return (int)Math.Min(int.MaxValue, c);
        }

        /// <summary>恩赦を当てるか（サーバーの印が空でなく、この人がまだその印を受けていない）。</summary>
        public static bool AmnestyDue(string serverStamp, string applied)
        {
            if (string.IsNullOrEmpty(serverStamp) || serverStamp == "0") return false;
            return serverStamp != (applied ?? "");
        }

        /// <summary>信用の恩赦: マイナスだけを 0（よそ者）へ戻す。</summary>
        public static int CreditAfterAmnesty(int credit) => credit < 0 ? 0 : credit;

        /// <summary>
        /// 破片石などの「プレイヤーの意図しない範囲の効果」を当ててよいか。
        /// 当てないのは、プレイヤー・飼いならした物・どちら向きにも敵でない物（＝敵になっていないドヴェルグなどの中立）。
        /// </summary>
        public static bool BonusMayHit(bool isPlayer, bool tamed, bool enemyTargetToPlayer, bool enemyPlayerToTarget)
        {
            if (isPlayer || tamed) return false;
            return enemyTargetToPlayer || enemyPlayerToTarget;
        }
    }
}
