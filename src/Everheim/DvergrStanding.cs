using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **ドヴェルグとの信用と手配度**（霧の地の勢力化）。設計は `docs/design/dvergr_standing.md`。
    ///
    /// このファイルは土台だけを持つ:
    ///   ・設定（節 `72_Dvergr`。値は ServerConfig でサーバーから配る）
    ///   ・**信用の帳簿**（サーバーが正本。ワールドの隣に txt で保存し、変わったら全員へ配る）
    ///   ・RPC の窓口と、毎フレームの見回り役（<see cref="DvergrRunner"/>）
    ///
    /// ## 🔴 なぜ信用を GlobalKeys に置かないか
    ///
    /// `ZoneSystem.GlobalKeyAdd` は、キーを足すたびに
    /// `PlayerProfile.m_playerStats[*].m_knownWorldKeys.IncrementOrSet("名前 値")` を呼ぶ。
    /// 値の違う文字列は**別の項目**として増えるので、信用が 1 動くたびにプレイヤーの統計へ
    /// 1 行ずつ溜まっていく（逆コンパイルで確認）。設定の配布（ServerConfig）は1本を書き換えるだけなので問題にならないが、
    /// 頻繁に動く数値には向かない。⇒ **自前の RPC ＋ サーバー側のファイル**にした。
    ///
    /// ## 🔴 なぜゲーム内の処理をクライアントでやるか
    ///
    /// 専用サーバーは、プレイヤーの周りの物体を**インスタンス化しない**（ZDO は持つが、
    /// PrivateArea や Character の MonoBehaviour は近くのクライアントにしか居ない）。
    /// ⇒ サーバーは**帳簿と許可だけ**。敵を出す・目撃を判定する・追っ手を動かすのは、
    ///   その場にいるクライアント（＝その物体の所有者）がやる。
    /// </summary>
    internal static class DvergrConfig
    {
        public const string Section = "72_Dvergr";

        public static ConfigEntry<bool> Enabled;

        // ── 信用 ──
        public static ConfigEntry<string> CreditTiers;
        public static ConfigEntry<int> DefenseCredit;
        public static ConfigEntry<int> RequestCredit;
        public static ConfigEntry<int> SaleCoinsPerCredit;
        public static ConfigEntry<int> SaleCreditDailyCap;
        public static ConfigEntry<float> CreditPenaltyPerPoint;
        public static ConfigEntry<float> DiscoveryPenaltyPerPoint;

        // ── 手配度 ──
        public static ConfigEntry<string> StarThresholds;
        public static ConfigEntry<int> PointsHit;
        public static ConfigEntry<int> PointsDestroy;
        public static ConfigEntry<int> PointsTheft;
        public static ConfigEntry<int> PointsAssault;
        public static ConfigEntry<int> PointsMurder;
        public static ConfigEntry<int> PointsPursuerHit;
        public static ConfigEntry<int> PointsPursuerKill;
        public static ConfigEntry<float> WitnessRange;
        public static ConfigEntry<float> ReportDelay;
        public static ConfigEntry<string> ScopeRadius;
        public static ConfigEntry<float> DecayPerMinute;
        public static ConfigEntry<string> PursuerCounts;
        public static ConfigEntry<string> PursuerPrefabs;
        public static ConfigEntry<float> PursuerInterval;
        public static ConfigEntry<int> AtonementCoinsPerPoint;
        public static ConfigEntry<float> WantedPriceMarkup;
        // 2026-12-05（友人「少し殴っただけなのに手配度星5」）。仕組みは DvergrWantedRules.cs の冒頭
        public static ConfigEntry<float> AssaultCooldown;
        public static ConfigEntry<int> IncidentCap;
        public static ConfigEntry<int> PermanentFromStar;
        public static ConfigEntry<float> DecayInMistPerMinute;
        public static ConfigEntry<int> AtonementMax;
        public static ConfigEntry<string> Amnesty;
        public static ConfigEntry<bool> ShardSparesNeutral;
        // 拠点ごとの特産と相場（2026-12-05・DvergrMarketRules.cs の冒頭）
        public static ConfigEntry<int> SpecialtyCount;
        public static ConfigEntry<int> SpecialtyBundle;
        public static ConfigEntry<float> SpecialtyDiscount;
        public static ConfigEntry<int> SpecialtyDailyStock;
        public static ConfigEntry<int> GoodsDailyStock;
        public static ConfigEntry<string> DailySwing;

        // ── 取引 ──
        public static ConfigEntry<string> ExtractorPrices;
        public static ConfigEntry<string> ShopItems;
        public static ConfigEntry<string> BuyPrices;
        public static ConfigEntry<int> WantsPerSettlement;
        public static ConfigEntry<int> MapPrice;
        public static ConfigEntry<float> MapRadius;
        public static ConfigEntry<int> RestPrice;
        public static ConfigEntry<int> HirePrice;
        public static ConfigEntry<float> HireMinutes;
        public static ConfigEntry<string> HirePrefab;

        // ── 防衛・依頼 ──
        public static ConfigEntry<float> DefenseChance;
        public static ConfigEntry<float> DefenseCooldownMin;
        public static ConfigEntry<int> DefenseWaves;
        public static ConfigEntry<string> DefensePrefabs;
        public static ConfigEntry<float> DefenseTimeoutMin;
        public static ConfigEntry<int> DefenseCoinReward;
        public static ConfigEntry<string> Requests;

        // ── 見た目 ──
        public static ConfigEntry<bool> AmbienceLights;
        public static ConfigEntry<bool> AmbienceDemister;

        public static ConfigEntry<bool> VerboseLog;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "ドヴェルグとの信用と手配度（docs/design/dvergr_standing.md）。false にするとドヴェルグの敵対はバニラに戻る。");

            CreditTiers = config.Bind(Section, "CreditTiers", "20,60,150",
                "信用の段階の境目（顔見知り,取引相手,盟友）。0 未満は「疎まれ者」、境目未満は「よそ者」。信用はサーバー全体で1つ。");
            DefenseCredit = config.Bind(Section, "DefenseCredit", 10, "拠点防衛に成功したときに上がる信用。");
            RequestCredit = config.Bind(Section, "RequestCredit", 8, "依頼を1件こなしたときに上がる信用。");
            SaleCoinsPerCredit = config.Bind(Section, "SaleCoinsPerCredit", 150,
                "物々交換で何コインぶんの品を受け取ると信用が 1 上がるか（品の価値は ShopItems の値）。");
            SaleCreditDailyCap = config.Bind(Section, "SaleCreditDailyCap", 5,
                "物々交換で上がる信用の、1人1日（ゲーム内）あたりの上限。周回だけで稼げないようにする。");
            CreditPenaltyPerPoint = config.Bind(Section, "CreditPenaltyPerPoint", 0.6f,
                "通報された罪1点あたりに下がる信用（全員ぶん）。抽出機の強奪(25点)で約15。");
            DiscoveryPenaltyPerPoint = config.Bind(Section, "DiscoveryPenaltyPerPoint", 0.2f,
                "見られなかった罪・口を封じた罪が、翌朝に気づかれたときに下がる信用（1点あたり）。");

            StarThresholds = config.Bind(Section, "StarThresholds", "1,8,25,50,90",
                "★1〜★5 になる罪の点数。どの★も時間で下がる（PermanentFromStar で止められる）。");
            PointsHit = config.Bind(Section, "PointsHit", 1, "拠点の物を1回殴った（見られた）ときの点数。");
            PointsDestroy = config.Bind(Section, "PointsDestroy", 3, "拠点の物を壊しきったときの点数。");
            PointsTheft = config.Bind(Section, "PointsTheft", 25, "抽出機の木箱を壊して奪ったときの点数（見られていれば★3）。");
            PointsAssault = config.Bind(Section, "PointsAssault", 4, "ドヴェルグを殴ったときの点数（同じドヴェルグには AssaultCooldown 秒に1回だけ数える）。");
            PointsMurder = config.Bind(Section, "PointsMurder", 10, "ドヴェルグを倒したときの点数。");
            PointsPursuerHit = config.Bind(Section, "PointsPursuerHit", 1, "追っ手を殴ったときの点数。");
            PointsPursuerKill = config.Bind(Section, "PointsPursuerKill", 5, "追っ手を倒したときの点数。");
            WitnessRange = config.Bind(Section, "WitnessRange", 40f,
                "目撃者を探す半径(m)。この中で視線が通る（霧・隠密・遮蔽はバニラの CanSeeTarget が判定）ドヴェルグが目撃者。");
            ReportDelay = config.Bind(Section, "ReportDelay", 25f,
                "目撃から通報までの秒数。この間に目撃者を全員倒すと、★は付いたまま広まらない（口封じ）。");
            ScopeRadius = config.Bind(Section, "ScopeRadius", "45,400,1200,0,0",
                "★1〜★5 で敵になるドヴェルグの範囲(m)。罪を犯した場所から数える。0 は霧の地の全域。通報前は★に関係なく1つ目の値。");
            DecayPerMinute = config.Bind(Section, "DecayPerMinute", 4f,
                "霧の地の外にいる間、1分に減る点数。通報待ちの間は減らない。");
            PursuerCounts = config.Bind(Section, "PursuerCounts", "0,2,3,4,5",
                "★1〜★5 で同時に追ってくる数。");
            PursuerPrefabs = config.Bind(Section, "PursuerPrefabs",
                "Dverger|Dverger,DvergerMage|Dverger,DvergerMageFire,DvergerMageIce|DvergerMageFire,DvergerMageIce,DvergerMageSupport,Dverger|DvergerMageFire,DvergerMageIce,DvergerMageSupport",
                "★1〜★5 の追っ手の顔ぶれ（| で★ごと、, で候補）。星は手配度の★と同じ数を付ける。");
            PursuerInterval = config.Bind(Section, "PursuerInterval", 20f, "追っ手を補充する間隔(秒)。");
            AtonementCoinsPerPoint = config.Bind(Section, "AtonementCoinsPerPoint", 120,
                "詫び金（罪1点あたりのコイン）。★3(25点)で 3000。ドヴェルグかハルドール・ヒルディルに払う。");
            WantedPriceMarkup = config.Bind(Section, "WantedPriceMarkup", 0.25f,
                "★1つあたりの値上げ率（敵になっていないドヴェルグでの買い物）。");
            AssaultCooldown = config.Bind(Section, "AssaultCooldown", 20f,
                "同じドヴェルグへの暴行・抵抗を、この秒数に1回だけ点に数える（連撃・燃焼や毒の継続ダメージで点が積もらないように）。");
            IncidentCap = config.Bind(Section, "IncidentCap", 24,
                "1つの騒ぎ（同じ場所の続けざまの罪）で上がる点の上限。殺し・強奪は上限の外。0 で上限なし。既定 24 は★2まで。");
            PermanentFromStar = config.Bind(Section, "PermanentFromStar", 0,
                "この★以上は時間で下がらない。0 はどの★も下がる（2026-12-05 より前の動きは 3）。");
            DecayInMistPerMinute = config.Bind(Section, "DecayInMistPerMinute", 1f,
                "霧の地の中にいる間、1分に減る点数（霧の外は DecayPerMinute）。");
            AtonementMax = config.Bind(Section, "AtonementMax", 1500,
                "詫び金の上限（コイン）。0 で上限なし。");
            Amnesty = config.Bind(Section, "Amnesty", "20261205",
                "恩赦の印。この値が変わると、入っている人の手配が1回だけ解ける（空か 0 で恩赦なし）。");
            SpecialtyCount = config.Bind(Section, "SpecialtyCount", 2, "1つの拠点が安く出す特産の素材の数（その拠点が欲しがらない素材から選ぶ）。0 で特産なし。");
            SpecialtyBundle = config.Bind(Section, "SpecialtyBundle", 5, "特産を1回で受け取る個数。");
            SpecialtyDiscount = config.Bind(Section, "SpecialtyDiscount", 0.5f, "特産の値打ち（BuyPrices の値に掛ける）。低いほど安く出す。");
            SpecialtyDailyStock = config.Bind(Section, "SpecialtyDailyStock", 4, "特産の束を1人1日（ゲーム内）に受け取れる回数（拠点・素材ごと）。0 で無制限。");
            GoodsDailyStock = config.Bind(Section, "GoodsDailyStock", 5, "売り物を1人1日（ゲーム内）に交換できる回数（拠点・品ごと）。0 で無制限。");
            DailySwing = config.Bind(Section, "DailySwing", "0.75,1.35", "欲しがる素材の値打ちが、ゲーム内の日ごとに動く幅（最小,最大の倍率）。1,1 で動かない。");
            ShardSparesNeutral = config.Bind(Section, "ShardSparesNeutral", true,
                "破片石（EpicLoot）の範囲の効果（火渡り・長老・モーデル・ボーンマス・嵐呼び・ヤグルス・霜の波）を、敵になっていないドヴェルグなどの中立に当てない。");

            ExtractorPrices = config.Bind(Section, "ExtractorPrices", "0,0,2500,1500",
                "抽出機の値段（よそ者,顔見知り,取引相手,盟友）。0 は売らない。木箱ではこのコインで買え、取引画面では同じ価値の素材との物々交換になる。");
            ShopItems = config.Bind(Section, "ShopItems",
                "MeadStaminaMedium:1:40:0,MeadHealthMedium:1:40:0,MeadEitrMinor:1:60:0,MisthareSupreme:1:30:0,MeadHealthMajor:1:120:1,Lantern:1:400:1,BlackCore:1:800:2,DvergrNeedle:1:-1:2",
                "ドヴェルグと物々交換できる品（prefab:個数:価値:必要な段階 0よそ者〜3盟友）。価値はコイン換算で、拠点が欲しがる素材の個数に直して求められる。価値 -1 は ExtractorPrices を使う。");
            BuyPrices = config.Bind(Section, "BuyPrices",
                "Carapace:6,Mandible:10,Softtissue:4,RoyalJelly:5,Sap:5,BlackMarble:3,GiantBloodSack:5,Bilebag:8,Wisp:15,MushroomJotunPuffs:2,MushroomMagecap:3,TrophySeeker:25,TrophySeekerBrute:60,TrophyTick:30,TrophyGjall:120",
                "ドヴェルグが物々交換で欲しがる霧の地の素材と、1個の値打ち（コイン換算）。拠点ごとに欲しがる品と倍率(0.6〜1.6)が違う。");
            WantsPerSettlement = config.Bind(Section, "WantsPerSettlement", 5, "1つの拠点が欲しがる素材の数。");
            MapPrice = config.Bind(Section, "MapPrice", 250, "霧の地図（顔見知りから）。");
            MapRadius = config.Bind(Section, "MapRadius", 600f, "霧の地図で明かす半径(m)。");
            RestPrice = config.Bind(Section, "RestPrice", 0, "拠点で休む（取引相手から。休息の効果が付く）。");
            HirePrice = config.Bind(Section, "HirePrice", 800, "魔術師を雇う（盟友から）。");
            HireMinutes = config.Bind(Section, "HireMinutes", 10f, "雇った魔術師が付いてくる時間(分)。");
            HirePrefab = config.Bind(Section, "HirePrefab", "DvergerMageFire", "雇える魔術師の prefab。");

            DefenseChance = config.Bind(Section, "DefenseChance", 0.2f,
                "拠点の近く(40m)にいるとき、20秒ごとに防衛戦が始まる確率。");
            DefenseCooldownMin = config.Bind(Section, "DefenseCooldownMin", 40f, "同じ拠点で次の防衛戦が起きるまでの分数（実時間）。");
            DefenseWaves = config.Bind(Section, "DefenseWaves", 3, "防衛戦の波の数。");
            DefensePrefabs = config.Bind(Section, "DefensePrefabs", "Seeker,Seeker,SeekerBrute",
                "1つの波で出る敵（, 区切り）。");
            DefenseTimeoutMin = config.Bind(Section, "DefenseTimeoutMin", 6f, "防衛戦の制限時間(分)。");
            DefenseCoinReward = config.Bind(Section, "DefenseCoinReward", 150, "防衛に成功したとき、近く(80m)にいた人がもらうコイン。");
            Requests = config.Bind(Section, "Requests",
                "kill:Seeker:10:300,kill:SeekerBrute:3:400,kill:Tick:8:250,kill:Gjall:1:500,give:Softtissue:10:250,give:BlackMarble:20:200,give:Carapace:10:300,give:Sap:10:250,give:Wisp:5:300",
                "依頼板の候補（kill|give:prefab:数:報酬コイン）。拠点ごとに1件、こなすと次の依頼に替わる。");

            AmbienceLights = config.Bind(Section, "AmbienceLights", true, "信用が顔見知り以上なら、拠点の灯りを増やす（見た目だけ・各自の画面）。");
            AmbienceDemister = config.Bind(Section, "AmbienceDemister", true, "信用が盟友なら、拠点の周りの霧を払う（見た目だけ・各自の画面）。");

            VerboseLog = config.Bind(Section, "VerboseLog", false, "罪・目撃・通報・信用の出入りを1件ずつログへ出す（検証用）。");

            ServerConfig.Register("dvOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("dvTiers", () => CreditTiers.Value);
            ServerConfig.Register("dvDefCr", () => ServerConfig.Num(DefenseCredit.Value));
            ServerConfig.Register("dvReqCr", () => ServerConfig.Num(RequestCredit.Value));
            ServerConfig.Register("dvSaleCr", () => ServerConfig.Num(SaleCoinsPerCredit.Value));
            ServerConfig.Register("dvSaleCap", () => ServerConfig.Num(SaleCreditDailyCap.Value));
            ServerConfig.Register("dvPen", () => ServerConfig.Num(CreditPenaltyPerPoint.Value));
            ServerConfig.Register("dvDisc", () => ServerConfig.Num(DiscoveryPenaltyPerPoint.Value));
            ServerConfig.Register("dvStars", () => StarThresholds.Value);
            ServerConfig.Register("dvPts", LocalPts);
            ServerConfig.Register("dvWit", () => ServerConfig.Num(WitnessRange.Value));
            ServerConfig.Register("dvDelay", () => ServerConfig.Num(ReportDelay.Value));
            ServerConfig.Register("dvScope", () => ScopeRadius.Value);
            ServerConfig.Register("dvDecay", () => ServerConfig.Num(DecayPerMinute.Value));
            ServerConfig.Register("dvPurN", () => PursuerCounts.Value);
            ServerConfig.Register("dvPurP", () => PursuerPrefabs.Value);
            ServerConfig.Register("dvPurI", () => ServerConfig.Num(PursuerInterval.Value));
            ServerConfig.Register("dvAtone", () => ServerConfig.Num(AtonementCoinsPerPoint.Value));
            ServerConfig.Register("dvMarkup", () => ServerConfig.Num(WantedPriceMarkup.Value));
            ServerConfig.Register("dvHitCd", () => ServerConfig.Num(AssaultCooldown.Value));
            ServerConfig.Register("dvCap", () => ServerConfig.Num(IncidentCap.Value));
            ServerConfig.Register("dvPerm", () => ServerConfig.Num(PermanentFromStar.Value));
            ServerConfig.Register("dvDecayM", () => ServerConfig.Num(DecayInMistPerMinute.Value));
            ServerConfig.Register("dvAtoneMax", () => ServerConfig.Num(AtonementMax.Value));
            ServerConfig.Register("dvAmn", () => Amnesty.Value);
            ServerConfig.Register("dvShardN", () => ShardSparesNeutral.Value ? "1" : "0");
            ServerConfig.Register("dvSpN", () => ServerConfig.Num(SpecialtyCount.Value));
            ServerConfig.Register("dvSpB", () => ServerConfig.Num(SpecialtyBundle.Value));
            ServerConfig.Register("dvSpD", () => ServerConfig.Num(SpecialtyDiscount.Value));
            ServerConfig.Register("dvSpS", () => ServerConfig.Num(SpecialtyDailyStock.Value));
            ServerConfig.Register("dvGdS", () => ServerConfig.Num(GoodsDailyStock.Value));
            ServerConfig.Register("dvSwing", () => DailySwing.Value);
            ServerConfig.Register("dvExt", () => ExtractorPrices.Value);
            ServerConfig.Register("dvShop", () => ShopItems.Value);
            ServerConfig.Register("dvBuy", () => BuyPrices.Value);
            ServerConfig.Register("dvWants", () => ServerConfig.Num(WantsPerSettlement.Value));
            ServerConfig.Register("dvMap", () => ServerConfig.Num(MapPrice.Value));
            ServerConfig.Register("dvMapR", () => ServerConfig.Num(MapRadius.Value));
            ServerConfig.Register("dvRest", () => ServerConfig.Num(RestPrice.Value));
            ServerConfig.Register("dvHire", () => ServerConfig.Num(HirePrice.Value));
            ServerConfig.Register("dvHireM", () => ServerConfig.Num(HireMinutes.Value));
            ServerConfig.Register("dvHireP", () => HirePrefab.Value);
            ServerConfig.Register("dvDefP", () => ServerConfig.Num(DefenseChance.Value));
            ServerConfig.Register("dvDefCd", () => ServerConfig.Num(DefenseCooldownMin.Value));
            ServerConfig.Register("dvDefW", () => ServerConfig.Num(DefenseWaves.Value));
            ServerConfig.Register("dvDefE", () => DefensePrefabs.Value);
            ServerConfig.Register("dvDefT", () => ServerConfig.Num(DefenseTimeoutMin.Value));
            ServerConfig.Register("dvDefC", () => ServerConfig.Num(DefenseCoinReward.Value));
            ServerConfig.Register("dvReq", () => Requests.Value);
        }

        // ── サーバー値を優先して読む窓口（各モジュールはここだけを見る）──

        public static bool On => Enabled != null && ServerConfig.GetString("dvOn", Enabled.Value ? "1" : "0") == "1";

        public static int[] Tiers => Ints(ServerConfig.GetString("dvTiers", CreditTiers.Value), new[] { 20, 60, 150 });
        public static int[] Stars => Ints(ServerConfig.GetString("dvStars", StarThresholds.Value), new[] { 1, 8, 25, 50, 90 });
        public static int[] PursuerN => Ints(ServerConfig.GetString("dvPurN", PursuerCounts.Value), new[] { 0, 2, 3, 4, 5 });
        public static float[] Scopes => Floats(ServerConfig.GetString("dvScope", ScopeRadius.Value), new[] { 45f, 400f, 1200f, 0f, 0f });
        public static int[] ExtPrices => Ints(ServerConfig.GetString("dvExt", ExtractorPrices.Value), new[] { 0, 0, 2500, 1500 });

        private static int[] _pts;
        private static string _ptsRaw;

        /// <summary>罪の点数。順に 殴る/壊す/強奪/暴行/殺害/追っ手を殴る/追っ手を倒す。</summary>
        public static int Pts(int index)
        {
            string raw = ServerConfig.GetString("dvPts", LocalPts());
            if (raw != _ptsRaw)
            {
                _ptsRaw = raw;
                _pts = Ints(raw.Replace('/', ','), new[] { 1, 3, 25, 4, 10, 1, 5 });
            }
            return index >= 0 && index < _pts.Length ? _pts[index] : 0;
        }

        private static string LocalPts()
        {
            int[] v =
            {
                PointsHit.Value, PointsDestroy.Value, PointsTheft.Value, PointsAssault.Value,
                PointsMurder.Value, PointsPursuerHit.Value, PointsPursuerKill.Value,
            };
            var sb = new StringBuilder();
            for (int i = 0; i < v.Length; i++)
            {
                if (i > 0) sb.Append('/');
                sb.Append(ServerConfig.Num(v[i]));
            }
            return sb.ToString();
        }

        public static int[] Ints(string raw, int[] fallback)
        {
            if (string.IsNullOrEmpty(raw)) return fallback;
            var list = new List<int>();
            foreach (string p in raw.Split(','))
            {
                int v;
                if (int.TryParse(p.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) list.Add(v);
            }
            return list.Count > 0 ? list.ToArray() : fallback;
        }

        public static float[] Floats(string raw, float[] fallback)
        {
            if (string.IsNullOrEmpty(raw)) return fallback;
            var list = new List<float>();
            foreach (string p in raw.Split(','))
            {
                float v;
                if (float.TryParse(p.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) list.Add(v);
            }
            return list.Count > 0 ? list.ToArray() : fallback;
        }

        public static void Verbose(string message)
        {
            if (VerboseLog != null && VerboseLog.Value)
                Plugin.Log.LogInfo("[Everheim][Dvergr] " + message);
        }
    }

    /// <summary>信用の段階。-1 疎まれ者 / 0 よそ者 / 1 顔見知り / 2 取引相手 / 3 盟友。</summary>
    internal static class DvergrTier
    {
        public const int Shunned = -1, Stranger = 0, Acquaintance = 1, Partner = 2, Ally = 3;

        public static int Of(int credit)
        {
            if (credit < 0) return Shunned;
            int[] t = DvergrConfig.Tiers;
            int tier = Stranger;
            for (int i = 0; i < t.Length && i < 3; i++)
                if (credit >= t[i]) tier = i + 1;
            return tier;
        }

        public static string Name(int tier)
        {
            switch (tier)
            {
                case Shunned: return "疎まれ者";
                case Acquaintance: return "顔見知り";
                case Partner: return "取引相手";
                case Ally: return "盟友";
                default: return "よそ者";
            }
        }

        /// <summary>次の段階まであといくつか。盟友なら -1。</summary>
        public static int ToNext(int credit)
        {
            int[] t = DvergrConfig.Tiers;
            if (credit < 0) return -credit;
            for (int i = 0; i < t.Length && i < 3; i++)
                if (credit < t[i]) return t[i] - credit;
            return -1;
        }

        public static int Current => Of(DvergrCredit.Value);
    }

    /// <summary>
    /// 手元に配られた信用の写し。**書くのはサーバーだけ**（RPC `EvDv_Credit` で届く）。
    /// </summary>
    internal static class DvergrCredit
    {
        public static int Value;
        public static bool Received;

        public static void Add(int delta, string reason)
        {
            if (delta == 0 || ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.InvokeRoutedRPC(DvergrRpc.CreditAdd, delta, reason ?? "");
        }
    }

    /// <summary>
    /// 🔴 サーバーの帳簿。信用・売却の日次上限・拠点ごとの状態・翌朝に気づかれる罪。
    /// ワールドの `.db` の隣に `.everheim_dvergr.txt` として保存する（専用サーバーなら -savedir の中）。
    /// </summary>
    internal static class DvergrLedger
    {
        private sealed class Settlement
        {
            public double DefenseCooldownUntil;
            public double DefenseActiveUntil;
            public int RequestEpoch;
        }

        private static bool _loaded;
        private static string _path;
        private static int _credit;
        private static int _pendingDiscovery;
        private static int _lastDay = -1;
        private static string _amnesty = "";
        private static readonly Dictionary<long, KeyValuePair<int, int>> _saleCredit = new Dictionary<long, KeyValuePair<int, int>>();
        private static readonly Dictionary<string, Settlement> _settlements = new Dictionary<string, Settlement>();

        public static void Reset()
        {
            _loaded = false;
            _path = null;
            _credit = 0;
            _pendingDiscovery = 0;
            _lastDay = -1;
            _amnesty = "";
            _saleCredit.Clear();
            _settlements.Clear();
        }

        private static bool IsServer => ZNet.instance != null && ZNet.instance.IsServer();

        private static void Ensure()
        {
            if (_loaded || !IsServer) return;
            _loaded = true;
            try
            {
                World world = ZNet.World;
                if (world == null) return;
                _path = world.GetDBPath() + ".everheim_dvergr.txt";
                if (!File.Exists(_path))
                {
                    Plugin.Log.LogInfo($"[Everheim][Dvergr] 帳簿はまだ無い（新規）: {_path}");
                    return;
                }
                foreach (string line in File.ReadAllLines(_path, Encoding.UTF8))
                {
                    string[] p = line.Split('\t');
                    if (p.Length < 2) continue;
                    switch (p[0])
                    {
                        case "credit": int.TryParse(p[1], out _credit); break;
                        case "pending": int.TryParse(p[1], out _pendingDiscovery); break;
                        case "lastday": int.TryParse(p[1], out _lastDay); break;
                        case "amnesty": _amnesty = p[1].Trim(); break;
                        case "sale":
                            if (p.Length >= 4 && long.TryParse(p[1], out long pid) && int.TryParse(p[2], out int d) && int.TryParse(p[3], out int a))
                                _saleCredit[pid] = new KeyValuePair<int, int>(d, a);
                            break;
                        case "town":
                            if (p.Length >= 5)
                            {
                                var s = new Settlement();
                                double.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out s.DefenseCooldownUntil);
                                double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out s.DefenseActiveUntil);
                                int.TryParse(p[4], out s.RequestEpoch);
                                _settlements[p[1]] = s;
                            }
                            break;
                    }
                }
                Plugin.Log.LogInfo($"[Everheim][Dvergr] 帳簿を読んだ: 信用 {_credit}（{DvergrTier.Name(DvergrTier.Of(_credit))}）・拠点 {_settlements.Count} 件・翌朝待ち {_pendingDiscovery} 点");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim][Dvergr] 帳簿を読めなかった（0 から始める）: {e.Message}");
            }
            // 🔴 信用の恩赦（2026-12-05）。本番の帳簿が -100（疎まれ者）に張り付き、売り物とサービスが全員から消えていた。
            //    恩赦の印が変わったら、マイナスの信用だけを 0（よそ者）まで戻す。プラスは触らない。
            try
            {
                string stamp = DvergrConfig.Amnesty != null ? DvergrConfig.Amnesty.Value : "";
                if (!string.IsNullOrEmpty(_path) && DvergrWantedRules.AmnestyDue(stamp, _amnesty))
                {
                    int before = _credit;
                    _credit = DvergrWantedRules.CreditAfterAmnesty(_credit);
                    _amnesty = stamp;
                    _pendingDiscovery = 0;
                    Save();
                    Plugin.Log.LogInfo($"[Everheim][Dvergr] DVCREDITAMNESTY 信用 {before} → {_credit}（恩赦 {stamp}）");
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim][Dvergr] 信用の恩赦で例外: {e.Message}");
            }
        }

        private static void Save()
        {
            if (string.IsNullOrEmpty(_path)) return;
            try
            {
                var sb = new StringBuilder();
                sb.Append("# Everheim ドヴェルグの帳簿（サーバーが書く。手で直すならサーバー停止中に）\n");
                sb.Append("credit\t").Append(_credit).Append('\n');
                sb.Append("pending\t").Append(_pendingDiscovery).Append('\n');
                sb.Append("lastday\t").Append(_lastDay).Append('\n');
                if (!string.IsNullOrEmpty(_amnesty)) sb.Append("amnesty\t").Append(_amnesty).Append('\n');
                foreach (var kv in _saleCredit)
                    sb.Append("sale\t").Append(kv.Key).Append('\t').Append(kv.Value.Key).Append('\t').Append(kv.Value.Value).Append('\n');
                foreach (var kv in _settlements)
                    sb.Append("town\t").Append(kv.Key).Append('\t')
                      .Append(kv.Value.DefenseCooldownUntil.ToString("0.#", CultureInfo.InvariantCulture)).Append('\t')
                      .Append(kv.Value.DefenseActiveUntil.ToString("0.#", CultureInfo.InvariantCulture)).Append('\t')
                      .Append(kv.Value.RequestEpoch).Append('\n');
                string tmp = _path + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(_path)) File.Delete(_path);
                File.Move(tmp, _path);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim][Dvergr] 帳簿を書けなかった: {e.Message}");
            }
        }

        private static double Now => ZNet.instance != null ? ZNet.instance.GetTimeSeconds() : 0d;

        private static int Day
        {
            get
            {
                if (EnvMan.instance != null) return EnvMan.instance.GetDay(Now);
                return (int)(Now / 1800d);
            }
        }

        private static Settlement Town(string key)
        {
            Settlement s;
            if (!_settlements.TryGetValue(key, out s))
            {
                s = new Settlement();
                _settlements[key] = s;
            }
            return s;
        }

        /// <summary>信用を動かして全員へ配る。message は全員の画面に出す一言（空なら出さない）。</summary>
        public static void ApplyCredit(int delta, string message)
        {
            Ensure();
            int before = _credit;
            _credit = Mathf.Clamp(_credit + delta, -100, 100000);
            Save();
            int tb = DvergrTier.Of(before), ta = DvergrTier.Of(_credit);
            string msg = message ?? "";
            if (tb != ta)
                msg = (msg.Length > 0 ? msg + "\n" : "") + $"ドヴェルグとの関係が「{DvergrTier.Name(ta)}」になった";
            DvergrConfig.Verbose($"信用 {before} → {_credit}（{delta:+#;-#;0}）{message}");
            Broadcast(msg);
        }

        public static void Broadcast(string message)
        {
            Ensure();
            ZRoutedRpc.instance?.InvokeRoutedRPC(ZRoutedRpc.Everybody, DvergrRpc.Credit, _credit, message ?? "");
        }

        // ── RPC（サーバー側）──

        public static void RPC_CreditAdd(long sender, int delta, string reason)
        {
            if (!IsServer) return;
            ApplyCredit(delta, reason);
        }

        public static void RPC_CreditReq(long sender)
        {
            if (!IsServer) return;
            Ensure();
            ZRoutedRpc.instance.InvokeRoutedRPC(sender, DvergrRpc.Credit, _credit, "");
        }

        public static void RPC_SaleCredit(long sender, long playerId, int coins)
        {
            if (!IsServer) return;
            Ensure();
            int per = Mathf.Max(1, ServerConfig.GetInt("dvSaleCr", DvergrConfig.SaleCoinsPerCredit.Value));
            int cap = ServerConfig.GetInt("dvSaleCap", DvergrConfig.SaleCreditDailyCap.Value);
            int day = Day;
            KeyValuePair<int, int> rec;
            _saleCredit.TryGetValue(playerId, out rec);
            // 端数は捨てない: 150 コインで 1 なら、100+100 の2回で 1 になるよう「その日のコインの累計」で数える。
            int coinsSoFar = rec.Key == day ? rec.Value : 0;
            int creditBefore = Mathf.Min(cap, coinsSoFar / per);
            coinsSoFar += Mathf.Max(0, coins);
            int creditAfter = Mathf.Min(cap, coinsSoFar / per);
            _saleCredit[playerId] = new KeyValuePair<int, int>(day, coinsSoFar);
            int gain = creditAfter - creditBefore;
            if (gain > 0) ApplyCredit(gain, "");
            else Save();
        }

        public static void RPC_Discovery(long sender, int points)
        {
            if (!IsServer || points <= 0) return;
            Ensure();
            _pendingDiscovery += points;
            DvergrConfig.Verbose($"翌朝に気づかれる罪 +{points}（計 {_pendingDiscovery}）");
            Save();
        }

        public static void RPC_DefReq(long sender, string key, Vector3 pos)
        {
            if (!IsServer) return;
            Ensure();
            Settlement s = Town(key);
            double now = Now;
            if (now < s.DefenseCooldownUntil || now < s.DefenseActiveUntil) return;
            float chance = ServerConfig.GetFloat("dvDefP", DvergrConfig.DefenseChance.Value);
            if (UnityEngine.Random.value > chance) return;
            float cd = ServerConfig.GetFloat("dvDefCd", DvergrConfig.DefenseCooldownMin.Value) * 60f;
            float timeout = ServerConfig.GetFloat("dvDefT", DvergrConfig.DefenseTimeoutMin.Value) * 60f;
            s.DefenseCooldownUntil = now + cd;
            s.DefenseActiveUntil = now + timeout + 120d;
            Save();
            DvergrConfig.Verbose($"防衛戦を許可: {key} → peer {sender}");
            ZRoutedRpc.instance.InvokeRoutedRPC(sender, DvergrRpc.DefStart, key, pos);
        }

        public static void RPC_DefEnd(long sender, string key, bool success, Vector3 pos)
        {
            if (!IsServer) return;
            Ensure();
            Settlement s = Town(key);
            s.DefenseActiveUntil = 0d;
            if (success)
                ApplyCredit(ServerConfig.GetInt("dvDefCr", DvergrConfig.DefenseCredit.Value), "ドヴェルグの拠点を守り抜いた");
            else
                Save();
            ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, DvergrRpc.DefResult, key, success, pos);
        }

        public static void RPC_EpochReq(long sender, string key)
        {
            if (!IsServer) return;
            Ensure();
            ZRoutedRpc.instance.InvokeRoutedRPC(sender, DvergrRpc.Epoch, key, Town(key).RequestEpoch);
        }

        public static void RPC_ReqDone(long sender, string key, int epoch, string who)
        {
            if (!IsServer) return;
            Ensure();
            Settlement s = Town(key);
            if (s.RequestEpoch != epoch) return;   // 🔴 2人が同時に納めても1回しか数えない
            s.RequestEpoch++;
            ApplyCredit(ServerConfig.GetInt("dvReqCr", DvergrConfig.RequestCredit.Value), $"{who} がドヴェルグの依頼をこなした");
            ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, DvergrRpc.Epoch, key, s.RequestEpoch);
        }

        /// <summary>サーバーの見回り（5秒ごと）。朝になったら、見られなかった罪に気づく。</summary>
        public static void ServerTick()
        {
            if (!IsServer) return;
            Ensure();
            int day = Day;
            if (_lastDay < 0) { _lastDay = day; Save(); return; }
            if (day == _lastDay) return;
            _lastDay = day;
            if (_pendingDiscovery > 0)
            {
                float per = ServerConfig.GetFloat("dvDisc", DvergrConfig.DiscoveryPenaltyPerPoint.Value);
                int loss = Mathf.CeilToInt(_pendingDiscovery * per);
                _pendingDiscovery = 0;
                ApplyCredit(-loss, "夜が明けて、ドヴェルグたちが何者かの仕業に気づいた");
            }
            else
            {
                Save();
            }
        }
    }

    /// <summary>RPC の名前と登録。`Game.Start` で毎回登録し直す（ZRoutedRpc はワールドに入るたびに作り直される）。</summary>
    internal static class DvergrRpc
    {
        public const string CreditAdd = "EvDv_CreditAdd";
        public const string CreditReq = "EvDv_CreditReq";
        public const string Credit = "EvDv_Credit";
        public const string SaleCredit = "EvDv_SaleCredit";
        public const string Discovery = "EvDv_Discovery";
        public const string Crime = "EvDv_Crime";
        public const string Kill = "EvDv_Kill";
        public const string DefReq = "EvDv_DefReq";
        public const string DefStart = "EvDv_DefStart";
        public const string DefEnd = "EvDv_DefEnd";
        public const string DefResult = "EvDv_DefResult";
        public const string EpochReq = "EvDv_EpochReq";
        public const string Epoch = "EvDv_Epoch";
        public const string ReqDone = "EvDv_ReqDone";
        public const string Clear = "EvDv_Clear";

        public static void Register()
        {
            ZRoutedRpc r = ZRoutedRpc.instance;
            if (r == null) return;
            r.Register<int, string>(CreditAdd, DvergrLedger.RPC_CreditAdd);
            r.Register(CreditReq, DvergrLedger.RPC_CreditReq);
            r.Register<int, string>(Credit, RPC_Credit);
            r.Register<long, int>(SaleCredit, DvergrLedger.RPC_SaleCredit);
            r.Register<int>(Discovery, DvergrLedger.RPC_Discovery);
            r.Register<ZPackage>(Crime, DvergrWanted.RPC_Crime);
            r.Register<string, bool>(Kill, DvergrRequests.RPC_Kill);
            r.Register<string, Vector3>(DefReq, DvergrLedger.RPC_DefReq);
            r.Register<string, Vector3>(DefStart, DvergrDefense.RPC_DefStart);
            r.Register<string, bool, Vector3>(DefEnd, DvergrLedger.RPC_DefEnd);
            r.Register<string, bool, Vector3>(DefResult, DvergrDefense.RPC_DefResult);
            r.Register<string>(EpochReq, DvergrLedger.RPC_EpochReq);
            r.Register<string, int>(Epoch, DvergrRequests.RPC_Epoch);
            r.Register<string, int, string>(ReqDone, DvergrLedger.RPC_ReqDone);
            r.Register<long>(Clear, DvergrWanted.RPC_Clear);
        }

        private static void RPC_Credit(long sender, int credit, string message)
        {
            int beforeTier = DvergrCredit.Received ? DvergrTier.Of(DvergrCredit.Value) : int.MinValue;
            DvergrCredit.Value = credit;
            DvergrCredit.Received = true;
            if (!string.IsNullOrEmpty(message) && Player.m_localPlayer != null && MessageHud.instance != null)
                MessageHud.instance.ShowMessage(MessageHud.MessageType.Center, message);
            if (beforeTier != DvergrTier.Of(credit))
                DvergrAmbience.RefreshAll();
        }
    }

    /// <summary>毎フレームの見回り役。`Game` のオブジェクトに付く（サーバーにもクライアントにも居る）。</summary>
    internal sealed class DvergrRunner : MonoBehaviour
    {
        private float _server;
        private float _local;

        private void Update()
        {
            if (!DvergrConfig.On) return;
            float dt = Time.deltaTime;
            try
            {
                _server += dt;
                if (_server >= 5f)
                {
                    _server = 0f;
                    DvergrLedger.ServerTick();
                }

                Player p = Player.m_localPlayer;
                if (p == null) return;
                DvergrWanted.LocalUpdate(p, dt);
                _local += dt;
                if (_local >= 1f)
                {
                    float step = _local;
                    _local = 0f;
                    DvergrWanted.LocalTick(p, step);
                    DvergrDefense.LocalTick(p, step);
                    DvergrRequests.LocalTick(p);
                }
            }
            catch (Exception e)
            {
                FirstN.Log("Dvergr.tick", 5, $"[Everheim][Dvergr] 見回りで例外: {e}");
            }
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    public static class Game_Start_DvergrInit
    {
        private static void Postfix(Game __instance)
        {
            try
            {
                DvergrLedger.Reset();
                DvergrCredit.Received = false;
                DvergrCredit.Value = 0;
                DvergrWanted.ResetSession();
                DvergrRequests.ResetSession();
                DvergrDefense.ResetSession();
                DvergrRpc.Register();
                if (__instance.GetComponent<DvergrRunner>() == null)
                    __instance.gameObject.AddComponent<DvergrRunner>();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Everheim][Dvergr] 初期化に失敗: {e}");
            }
        }
    }

    /// <summary>ドヴェルグ関連の判定で共通に使う小道具。</summary>
    internal static class DvergrUtil
    {
        public static readonly HashSet<string> DvergrPrefabs = new HashSet<string>(StringComparer.Ordinal)
        {
            "Dverger", "DvergerMage", "DvergerMageFire", "DvergerMageIce", "DvergerMageSupport",
        };

        public static bool IsDvergr(Character c)
        {
            return c != null && c.GetFaction() == Character.Faction.Dverger && !c.IsPlayer() && !c.IsTamed();
        }

        private static readonly Dictionary<int, KeyValuePair<float, bool>> _mistCache = new Dictionary<int, KeyValuePair<float, bool>>();

        /// <summary>その地点が霧の地か（キャラ単位で5秒キャッシュ）。灰の地のドヴェルグはバニラのままにするため。</summary>
        public static bool InMist(Character c)
        {
            if (c == null) return false;
            int id = c.GetInstanceID();
            KeyValuePair<float, bool> v;
            if (_mistCache.TryGetValue(id, out v) && Time.time - v.Key < 5f) return v.Value;
            bool mist = InMist(c.transform.position);
            _mistCache[id] = new KeyValuePair<float, bool>(Time.time, mist);
            if (_mistCache.Count > 2048) _mistCache.Clear();
            return mist;
        }

        public static bool InMist(Vector3 pos)
        {
            return Heightmap.FindBiome(pos) == Heightmap.Biome.Mistlands;
        }

        public static ZNetView View(Component c)
        {
            return c != null ? c.GetComponent<ZNetView>() : null;
        }

        public static ZDO Zdo(Component c)
        {
            ZNetView v = View(c);
            return v != null && v.IsValid() ? v.GetZDO() : null;
        }

        public static long OwnerPeer(Character c)
        {
            ZDO z = Zdo(c);
            return z != null ? z.GetOwner() : 0L;
        }

        public static string Key(ZDOID id) => id.UserID.ToString(CultureInfo.InvariantCulture) + ":" + id.ID.ToString(CultureInfo.InvariantCulture);

        public static void Say(Character talker, string text)
        {
            if (talker == null || Chat.instance == null || string.IsNullOrEmpty(text)) return;
            Chat.instance.SetNpcText(talker.gameObject, Vector3.up * 2.2f, 20f, 5f, "", text, false);
        }

        public static int CountCoins(Player p)
        {
            return p.GetInventory().CountItems("$item_coins");
        }

        public static bool PayCoins(Player p, int amount)
        {
            if (amount <= 0) return true;
            if (CountCoins(p) < amount) return false;
            p.GetInventory().RemoveItem("$item_coins", amount);
            return true;
        }

        public static void GiveCoins(Player p, int amount)
        {
            if (amount <= 0) return;
            p.GetInventory().AddItem("Coins", amount, 1, 0, 0L, "", false);
        }

        public static void Msg(string text, MessageHud.MessageType type = MessageHud.MessageType.Center)
        {
            if (MessageHud.instance != null) MessageHud.instance.ShowMessage(type, text);
        }

        /// <summary>地面の高さに合わせた出現位置。取れなければ元の高さ。</summary>
        public static Vector3 Ground(Vector3 p)
        {
            if (ZoneSystem.instance != null)
            {
                float h = ZoneSystem.instance.GetGroundHeight(p);
                if (h > -1000f) p.y = h + 0.5f;
            }
            return p;
        }
    }
}
