using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **高所への回答**（E案・[V-095]）。長老が、**自分より上に居る相手の足場の上に根を生やす**。
    ///
    /// ## 何が問題だったか
    ///
    /// 崖の上・塔の屋根・段差に登ると、長老の技がほとんど届かない。
    /// 近接は論外、根の射撃は当たるが、**根の召喚がほぼ足元に来ない**。
    /// ⇒ 高所が安全地帯になり、一方的に撃てる（`docs/design/elder_deck.md` の穴E）。
    ///
    /// ## 🔴 私の最初の読みは外れた（実測で棄却した・2026-09-13）
    ///
    /// IL では `SpawnAbility` に `TargetType.RandomPathfindablePosition`（=4）という枝があり、
    /// そこだけが `Pathfinding::GetPath` を通す（歩いて行けない場所を候補から落とす）:
    ///
    /// <code>
    ///   tries = (m_targetType == RandomPathfindablePosition) ? 5 : 1
    ///   for k in 0..tries:
    ///       if (FindTarget(ref targetPosition, ...)) break
    ///       if (m_targetType == RandomPathfindablePosition)
    ///           最後の試行なら → "failed to pathfindable target after {0} tries,
    ///                             defaulting to transform position."
    /// </code>
    ///
    /// 「長老の根はこれだから屋根に出ないのだ」と読んだ。**外れていた。**
    /// 触る前にバニラの値を吐かせたら、こうだった:
    ///
    /// <code>
    ///   targetType=ClosestEnemy  spawnAtTarget=True  snapToTerrain=True
    ///   margin=1000  radius=15  circle=False  groundOffset=0.2
    ///   spawn=15〜15（同時上限 30）  maxTargetRange=40
    /// </code>
    ///
    /// ⇒ **バニラは最初からプレイヤーを基準点にしている。** 経路判定はそもそも通っていない。
    /// 🔴 **「IL に在る枝」と「その prefab が使っている枝」は別。** 触る前に値を吐かせたから拾えた。
    ///
    /// ## 🔴 本当の理由は `m_spawnRadius = 15`
    ///
    /// 基準点（プレイヤー）が決まった後、1本ずつの位置はこう決まる:
    ///
    /// <code>
    ///   spawnPoint = 基準点 + 円内のランダム点 * m_spawnRadius   ← **水平にだけずらす**
    ///   if (m_snapToTerrain):
    ///       p.y += m_getSolidHeightMargin
    ///       Physics.Raycast(p, down, out hit, 2000, m_solidRayMask)   ← **真下へ撃つ**
    ///       if (当たらない or hit.collider.attachedRigidbody) → h = 0   ← 🔴 **海面に落ちる**
    ///       spawnPoint.y = h + m_spawnGroundOffset
    ///   if (Mathf.Abs(spawnPoint.y - 基準点.y) &gt; 100) → この1本は捨てる
    /// </code>
    ///
    /// **水平に 15m ばらまいてから真下を見る。**
    /// 塔の屋根（6m 四方くらい）に居ると、15本のうち屋根に乗るのは**面積比でせいぜい数%**。
    /// 残りは屋根から外れて**真下の地面**に生える。
    /// ⇒ 高所そのものは狙われているのに、**根が足元に来ない**。これが穴Eの正体だった。
    ///
    /// ## 使った道 — 半径を絞って円形に並べる
    ///
    /// | 値 | バニラ | ここ | なぜ |
    /// |---|---|---|---|
    /// | `m_spawnRadius` | 15 | **3.5** | 🔴 **本命。** 足場から外れないところまで絞る |
    /// | `m_circleSpawn` | false | **true** | ランダムではなく等間隔の円 ＝ **取り囲む** |
    /// | `m_getSolidHeightMargin` | 1000 | **8** | 下記 |
    /// | `m_targetType` / `m_spawnAtTarget` | ClosestEnemy / true | 同じ | **変えていない**（明示するだけ） |
    ///
    /// 🔴 **margin（光線を撃ち始める高さ）はどちらへ振っても副作用がある。**
    ///
    /// - **大きすぎる**（バニラの 1000）… 建物の**中**に居ると、1000m 上から撃った光線が
    ///   先に**屋根**に当たる。根が2階の上に生えて、本人には当たらない
    /// - **小さすぎる**… 半径のぶんずれた先が本人より高いと、光線が地面の**中**から始まって
    ///   何にも当たらない。バニラはその戻り値を捨てるので、**根が y=0（海面）に出る**
    ///
    /// 半径 3.5m なら、その中で 8m 以上せり上がる地形はほぼ無い。**8 はその折衷。**
    ///
    /// 🔴 **本数は「円周 ÷ 本数」で決める。** `m_circleSpawn=true` なので根は円**周**に並ぶ。
    /// 半径3.5の円周は 22.0m。**10本で隙間2.2m**（抜けにくい）、6本だと3.7m で**走り抜けられる**。
    /// ⇒ 10〜12本にして、抽選で「囲めた／素通り」が入れ替わらないようにしてある。
    ///
    /// 🔴 **船の上には出ない。** `GetSolidHeight` は `attachedRigidbody` を持つ物に当たると false を返す。
    /// 🔴 **高さ100m を超える塔の上にも出ない**（上の安全弁）。
    ///
    /// ## 出すタイミング — 🔴 **門と引き金の2段構え**
    ///
    /// | | どこ | 役割 |
    /// |---|---|---|
    /// | **門** | `BaseAI::CanUseAttack` の Postfix | 条件を満たさない間は**候補から外す** |
    /// | **引き金** | `MonsterAI::SelectBestAttack` の Postfix | 条件を満たしたら**その場で撃たせる** |
    ///
    /// 🔴 **門が要る理由**（敵対レビューの指摘）。`BossFights.Append` が入れるのは
    /// `Humanoid.m_defaultItems` ＝ **バニラの `EquipBestWeapon` が舐める配列そのもの**。
    /// 引き金だけ作っても、**バニラ側の抽選には素通りで入ってしまう**。
    /// 射程30・角度180・体力制限なしの技が抽選に入ると、長老の他の技は近接5〜7／射撃20 なので、
    /// **20〜30m 帯ではこれが唯一の候補になり、平地でも体力100%でも10秒おきに飛ぶ**。
    /// それは作者の「**遠距離ががら空きなのは想定内**」と正面から食い違う。
    ///
    /// `EquipBestWeapon` の IL では、`CanUseAttack` が false を返した時点で
    /// `optimalWeapons` / `outofRangeWeapons` / `allWeapons` の**3つ全部から外れる**
    /// （`00d3: callvirt BaseAI::CanUseAttack` → `00d8: brfalse` で次の要素へ）。
    /// ⇒ ここが正しい門の位置。バニラ自身も `m_aiMinHealthPercentage` をここで見ている。
    ///
    /// ## 🔴 「上に居る」だけでは足りない — 自分の打ち上げで誤爆する
    ///
    /// `58_Launch` の踏みつけは相手を **7.3m** 浮かせる（初速12m/s）。
    /// 高さ差だけで判定すると、**平地で踏みつけた直後に必ず条件を満たす**。
    /// 踏みつけの実効間隔は 2.6〜5.4秒、滞空は約2.4秒 ⇒ 近接戦が続く限り**12秒ごとに必ず誤爆**し、
    /// **本当に崖に登られたときには常にクールダウン中**になる（＝作った目的が果たせない）。
    ///
    /// ⇒ **`Character::IsOnGround()` が真のときだけ**条件を認める。
    /// ジャンプ中の誤爆も同時に消える。
    ///
    /// 🔴 連携攻撃（`57_Combo`）が走っている間は**割り込まない**。連携が優先。
    /// 🔴 クールダウンには `56_Unpredictable` と同じゆらぎを掛ける。
    /// 固定値の12秒だと「浮かされて12秒後にまた根」が毎回同じになり、
    /// **`56_Unpredictable` が消した読みやすさを自分で持ち込む**ことになる。
    /// </summary>
    internal static class HighGroundConfig
    {
        public const string Section = "60_HighGround";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Creature;
        public static ConfigEntry<float> HeightGap;
        public static ConfigEntry<float> Cooldown;
        public static ConfigEntry<float> Range;
        public static ConfigEntry<float> SpawnRadius;
        public static ConfigEntry<int> Margin;
        public static ConfigEntry<int> MinToSpawn;
        public static ConfigEntry<int> MaxToSpawn;
        public static ConfigEntry<int> MaxSpawned;
        public static ConfigEntry<float> Interval;
        public static ConfigEntry<float> HoldTimeout;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "🔴 高所への回答。自分より上に居る相手の**足場の上**に根を生やす。\n" +
                "バニラの根の召喚は半径15mにばらまくので、屋根や崖の上に居ると\n" +
                "ほとんどが足場から外れて真下の地面に生える（＝高所が安全地帯になる）。");

            Creature = config.Bind(
                Section, "Creature", "gd_king",
                "この技を持たせる生き物。");

            HeightGap = config.Bind(
                Section, "HeightGap", 4f,
                new ConfigDescription(
                    "対象がこれ以上の高さに居たら使う（m）。小さくすると坂でも出る。",
                    new AcceptableValueRange<float>(1f, 40f)));

            Cooldown = config.Bind(
                Section, "Cooldown", 24f,
                new ConfigDescription(
                    "次に使えるまでの間隔（秒）。",
                    new AcceptableValueRange<float>(3f, 120f)));

            Range = config.Bind(
                Section, "Range", 30f,
                new ConfigDescription(
                    "届く距離（m）。🔴 AI が見る距離は `Vector3.Distance` ＝ **3次元**なので、\n" +
                    "高さのぶんも消費する。短いと真上の相手に届かない。",
                    new AcceptableValueRange<float>(5f, 120f)));

            SpawnRadius = config.Bind(
                Section, "SpawnRadius", 3.5f,
                new ConfigDescription(
                    "対象の周りのどれだけ広がって出るか（m）。バニラの根の召喚は **15**。\n" +
                    "🔴 **ここが穴Eの本体。** 広いと屋根や崖から外れて、根が真下の地面に生える。",
                    new AcceptableValueRange<float>(0.5f, 20f)));

            Margin = config.Bind(
                Section, "Margin", 8,
                new ConfigDescription(
                    "足場を探す光線を、対象の足元から何メートル上から撃つか。バニラは **1000**。\n" +
                    "🔴 大きいと建物の中に居るとき屋根に当たる。小さいと坂で光線が地中から始まり、\n" +
                    "何にも当たらず根が海面（y=0）に出る。SpawnRadius より少し大きめが安全。",
                    new AcceptableValueRange<int>(0, 20)));

            MinToSpawn = config.Bind(
                Section, "MinToSpawn", 5,
                new ConfigDescription(
                    "1回に出す根の最小数。\n" +
                    "🔴 **円周を本数で割った隙間が抜け道になる。** 半径3.5なら円周22.0m なので、\n" +
                    "10本で隙間2.2m、6本なら3.7m ＝ 走り抜けられる。Max と近い値にして抽選の幅を狭くする。",
                    new AcceptableValueRange<int>(1, 20)));

            MaxToSpawn = config.Bind(
                Section, "MaxToSpawn", 6,
                new ConfigDescription("1回に出す根の最大数。", new AcceptableValueRange<int>(1, 30)));

            MaxSpawned = config.Bind(
                Section, "MaxSpawned", 30,
                new ConfigDescription(
                    "同時に存在できる上限。\n" +
                    "🔴 MaxToSpawn の2〜3回分を入れる。少ないと2回目以降が上限に張り付いて\n" +
                    "「モーションは振ったのに何も出ない」になる（根が消える前に次を撃つため）。",
                    new AcceptableValueRange<int>(1, 60)));

            Interval = config.Bind(
                Section, "Interval", 20f,
                new ConfigDescription(
                    "攻撃そのものの間隔（秒）。AI 側の Cooldown と二重に効く。",
                    new AcceptableValueRange<float>(2f, 120f)));

            HoldTimeout = config.Bind(
                Section, "HoldTimeout", 3f,
                new ConfigDescription(
                    "技を持たせてから、振らないまま諦めるまでの秒数。\n" +
                    "🔴 これとは別に「攻撃中かどうかに依らない絶対の上限」も内部に持っている\n" +
                    "（InAttack が解けない場合に永久に固まらないため）。",
                    new AcceptableValueRange<float>(1f, 30f)));

            ServerConfig.Register("highOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("highWho", () => Creature.Value);
            ServerConfig.Register("highGap", () => Inv(HeightGap.Value));
            ServerConfig.Register("highCd", () => Inv(Cooldown.Value));
            ServerConfig.Register("highRng", () => Inv(Range.Value));
            ServerConfig.Register("highRad", () => Inv(SpawnRadius.Value));
            ServerConfig.Register("highMar", () => Margin.Value.ToString());
            ServerConfig.Register("highMin", () => MinToSpawn.Value.ToString());
            ServerConfig.Register("highMax", () => MaxToSpawn.Value.ToString());
            ServerConfig.Register("highCap", () => MaxSpawned.Value.ToString());
            ServerConfig.Register("highInt", () => Inv(Interval.Value));
            ServerConfig.Register("highHold", () => Inv(HoldTimeout.Value));
        }

        private static string Inv(float v)
        {
            return v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>1体ぶんの「追い上げの根」の進み具合。</summary>
    internal class HighState
    {
        public bool Holding;        // いまこの技を持たせている最中か
        public bool Swung;          // 実際に攻撃モーションへ入ったか
        public float Started;       // 持たせ始めた時刻
        public float NextAllowed;   // 次に使える時刻
    }

    internal static class HighGround
    {
        /// <summary>作る攻撃の名前。`everheim_list` に出る。</summary>
        public const string ItemName = "Everheim_gd_king_highroot";

        /// <summary>🔴 門（`CanUseAttack`）が「これが追い上げの根か」を見分ける印。`ItemData` に印を置く場所が無いので名前で見る。</summary>
        public const string ItemToken = "$everheim_gd_king_highroot";

        /// <summary>🔴 ZDO に載せるクールダウンの鍵。所有権が移っても引き継がれる。</summary>
        private const string ZdoKey = "everheim_high_until";

        private static readonly Dictionary<Character, HighState> _states =
            new Dictionary<Character, HighState>();

        /// <summary>名前の一致判定の覚え書き（毎フレームの文字列確保を避ける）。</summary>
        private static readonly Dictionary<Character, bool> _match =
            new Dictionary<Character, bool>();

        private static bool On
        {
            get
            {
                return HighGroundConfig.Enabled != null &&
                       ServerConfig.GetInt("highOn", HighGroundConfig.Enabled.Value ? 1 : 0) == 1;
            }
        }

        private static string Who
        {
            get { return ServerConfig.GetString("highWho", HighGroundConfig.Creature.Value); }
        }

        // ------------------------------------------------------------------
        // 攻撃を作る
        // ------------------------------------------------------------------

        /// <summary>
        /// バニラの `gd_king_rootspawn` を複製して、「足場に出る」版を作る。
        ///
        /// 🔴 **飛翔体も複製する。** `SpawnAbility` は飛翔体側に付いているので、
        /// 複製せずに書き換えると**バニラの根の召喚まで巻き添えで変わる**。
        /// </summary>
        public static void Build(ZNetScene scene, Humanoid hum)
        {
            if (!On || scene == null || hum == null) return;
            GameObject built = BossFights.FindItem(hum, ItemName);
            if (built != null)   // 二度作らない
            {
                // 🔴 ワールドに入り直したとき: 技は長老の prefab（アセット）に残っているが、ZNetScene は作り直されて
                //    飛翔体の名前表への登録だけが消えている。登録だけし直す（しないと他のクライアントに見えない・2026-10-30）
                Attack ba = BossFights.AttackOf(built);
                if (ba != null && ba.m_attackProjectile != null) RegisterProjectile(scene, ba.m_attackProjectile);
                return;
            }

            GameObject src = BossFights.FindItem(hum, "gd_king_rootspawn");
            if (src == null)
            {
                Plugin.Log.LogWarning("[Everheim/high] gd_king_rootspawn が無いので追い上げの根を作れない。");
                return;
            }

            GameObject item = BossFights.Clone(src, ItemName);
            Attack atk = BossFights.AttackOf(item);
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(item);
            if (atk == null || sh == null || atk.m_attackProjectile == null)
            {
                Plugin.Log.LogWarning("[Everheim/high] 複製した根の召喚に飛翔体が無い。");
                return;
            }

            GameObject proj = BossFights.Clone(atk.m_attackProjectile, ItemName + "_proj");
            SpawnAbility ab = proj.GetComponent<SpawnAbility>();
            if (ab == null)
            {
                Plugin.Log.LogWarning("[Everheim/high] 飛翔体に SpawnAbility が無い。");
                return;
            }

            // 🔴 **触る前にバニラの値を記録する。** E案の読み（「経路判定のせいで高所に出ない」）が
            //    正しいかは、この1行で確かめる。targetType=4 なら読みどおり。
            Plugin.Log.LogInfo(
                "[Everheim/high] バニラの spawn_roots: " +
                "targetType=" + ab.m_targetType +
                " spawnAtTarget=" + ab.m_spawnAtTarget +
                " snapToTerrain=" + ab.m_snapToTerrain +
                " margin=" + ab.m_getSolidHeightMargin +
                " radius=" + ServerConfig.Num(ab.m_spawnRadius) +
                " circle=" + ab.m_circleSpawn +
                " groundOffset=" + ServerConfig.Num(ab.m_spawnGroundOffset) +
                " spawn=" + ab.m_minToSpawn + "〜" + ab.m_maxToSpawn +
                "（同時上限 " + ab.m_maxSpawned + "）" +
                " maxTargetRange=" + ServerConfig.Num(ab.m_maxTargetRange));

            float range = ServerConfig.GetFloat("highRng", HighGroundConfig.Range.Value);
            float radius = ServerConfig.GetFloat("highRad", HighGroundConfig.SpawnRadius.Value);
            int margin = ServerConfig.GetInt("highMar", HighGroundConfig.Margin.Value);
            int min = ServerConfig.GetInt("highMin", HighGroundConfig.MinToSpawn.Value);
            int max = ServerConfig.GetInt("highMax", HighGroundConfig.MaxToSpawn.Value);
            int cap = ServerConfig.GetInt("highCap", HighGroundConfig.MaxSpawned.Value);
            float interval = ServerConfig.GetFloat("highInt", HighGroundConfig.Interval.Value);

            // 🔴 この3つは**バニラと同じ値**。変えていないが、前提として効いているので明示しておく
            //    （ここが崩れると「相手の足元に出す」が成立しない）。
            ab.m_targetType = SpawnAbility.TargetType.ClosestEnemy;
            ab.m_spawnAtTarget = true;      // 基準点を「撃った本人」ではなく「相手」にする
            ab.m_snapToTerrain = true;      // 真下へ光線 ＝ 相手の足場に乗る

            // 🔴 ここが本体。**15m のばらまきを絞って、足場から外れないようにする。**
            // 🔴 **margin は半径以上にする**（敵対レビューの指摘）。
            //    半径のぶんずれた先が本人より高いと、光線が地面の中から始まって何にも当たらず、
            //    `GetSolidHeight` が h=0 を返す ⇒ **根が海面に生える**（バニラは戻り値を捨てる）。
            ab.m_getSolidHeightMargin = Mathf.Max(margin, Mathf.CeilToInt(radius));
            ab.m_spawnRadius = Mathf.Max(0.5f, radius);
            ab.m_circleSpawn = true;        // 等間隔の円で取り囲む（追い詰める絵）
            ab.m_minToSpawn = Mathf.Max(1, min);
            ab.m_maxToSpawn = Mathf.Max(ab.m_minToSpawn, max);
            ab.m_maxSpawned = Mathf.Max(ab.m_maxToSpawn, cap);
            ab.m_maxTargetRange = range;
            ab.m_alertSpawnedCreature = true;

            atk.m_attackProjectile = proj;
            atk.m_attackRange = range;
            atk.m_attackAnimation = "spawn";           // モーションはバニラの召喚のまま

            sh.m_name = ItemToken;
            sh.m_aiAttackRange = range;
            sh.m_aiAttackRangeMin = 0f;
            sh.m_aiAttackMaxAngle = 180f;              // 真上に居ても角度で落とさない
            sh.m_aiAttackInterval = interval;
            // 🔴 「制限なし」は 0 ではなく **1**（0 にすると「体力0%以下」＝永久に使えない）。
            sh.m_aiMaxHealthPercentage = 1f;
            sh.m_aiMinHealthPercentage = 0f;
            // 🔴 優先フラグは**立てない**。出す条件（相手が上に居る）はこちらで判定する。
            sh.m_aiPrioritized = false;

            BossFights.RegisterInObjectDB(item);
            RegisterProjectile(scene, proj);
            BossFights.Append(hum, item);

            Plugin.Log.LogInfo(
                "[Everheim/high] 長老に「追い上げの根」を足した: " +
                min + "〜" + max + "本（同時上限" + cap + "）を相手の足場へ " +
                "半径" + ServerConfig.Num(radius) +
                " 射程" + ServerConfig.Num(range) +
                " 間隔" + ServerConfig.Num(interval) + "s / " +
                "高さ差 " + ServerConfig.Num(ServerConfig.GetFloat("highGap", HighGroundConfig.HeightGap.Value)) +
                "m 以上で使う。");
        }

        /// <summary>
        /// 🔴 複製した飛翔体を `ZNetScene` にも登録する。
        ///
        /// `Attack::FireProjectileBurst` は `Object.Instantiate` で素朴に生やすが、
        /// 中身に `ZNetView` が居ると **ZDO が prefab 名のハッシュで引かれる**。
        /// 登録していないと、他のクライアントが「そんな prefab は無い」となって何も見えない。
        /// </summary>
        private static void RegisterProjectile(ZNetScene scene, GameObject proj)
        {
            // 🔴 **どちらの枝でもログを出す**（敵対レビューの指摘）。
            //    「登録が要るのか要らないのか」は prefab のコンポーネント構成次第で、
            //    IL からは読めない。黙って return すると、死にコードなのか効いているのか永久に分からない。
            if (proj.GetComponent<ZNetView>() == null)
            {
                Plugin.Log.LogInfo(
                    "[Everheim/high] 飛翔体「" + proj.name + "」に ZNetView が無いので名前表への登録は不要。");
                return;
            }

            if (scene.m_prefabs != null && !scene.m_prefabs.Contains(proj))
                scene.m_prefabs.Add(proj);
            try
            {
                Dictionary<int, GameObject> named =
                    AccessTools.FieldRefAccess<ZNetScene, Dictionary<int, GameObject>>("m_namedPrefabs")(scene);
                int hash = proj.name.GetStableHashCode();
                if (named != null && !named.ContainsKey(hash)) named[hash] = proj;
                Plugin.Log.LogInfo(
                    "[Everheim/high] 飛翔体「" + proj.name + "」を ZNetScene の名前表へ登録した（ZNetView あり）。");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Everheim/high] 飛翔体を名前表へ登録できなかった: " + e.Message);
            }
        }

        // ------------------------------------------------------------------
        // 出すタイミングを決める
        // ------------------------------------------------------------------

        /// <summary>`SelectBestAttack` の Postfix から呼ぶ。使わせたいなら技を返す。</summary>
        public static ItemDrop.ItemData Pick(MonsterAI ai, Humanoid hum)
        {
            if (!On || ai == null || hum == null) return null;
            // 🔴 `Object.name` は extern 呼び出しで**毎回 string を確保する**。
            //    ここは `SelectBestAttack` の Postfix ＝ **毎フレーム**走るので、結果を覚えておく。
            if (!IsMine(hum)) return null;

            HighState st;
            if (!_states.TryGetValue(hum, out st)) { st = new HighState(); _states[hum] = st; }

            float cd = ServerConfig.GetFloat("highCd", HighGroundConfig.Cooldown.Value);

            // 🔴 連携攻撃が走っている間は割り込まない（連携が優先）。
            //    **ただし持ち状態を畳んでから抜ける。** `SelectBestAttack` の Postfix は2枚あり
            //    （`57_Combo` とここ）、順序は保証されていない。こちらが先に走る順序だと、
            //    Holding を立てた直後に連携が `__result` を上書きし、**持ち状態が立ちっぱなしで
            //    クールダウンも書かれないまま**になる（敵対レビューの指摘）。
            if (Combo.IsRunning(hum))
            {
                if (st.Holding)
                {
                    st.Holding = false;
                    st.NextAllowed = Time.time + Jittered(cd);
                }
                return null;
            }

            // ---- いま持たせている最中 ----
            if (st.Holding)
            {
                bool inAttack = hum.InAttack();
                if (inAttack) st.Swung = true;

                // 🔴 攻撃モーションの最中に武器を差し替えない（イベントが参照する武器とずれる）。
                // 🔴 **`!inAttack` に依らない絶対の上限も要る**（敵対レビューの指摘）。
                //    下2つの条件はどちらも `!inAttack` を要求しているので、
                //    何かの理由で `InAttack()` が解けないと**永久に畳めず、クールダウンも書かれない**。
                float held = Time.time - st.Started;
                bool done = (st.Swung && !inAttack)
                         || (!inAttack && held > ServerConfig.GetFloat("highHold", HighGroundConfig.HoldTimeout.Value))
                         || held > Mathf.Max(6f, cd * 0.5f);
                if (!done)
                {
                    ItemDrop.ItemData hold = Combo.Equip(hum, ItemName);
                    if (hold != null) return hold;
                }

                st.Holding = false;
                st.NextAllowed = Time.time + Jittered(cd);
                WriteCooldown(hum, cd);
                return null;
            }

            // ---- 始めるか ----
            if (Time.time < st.NextAllowed) return null;
            if (ZdoCooldownActive(hum)) return null;

            // 🔴 **攻撃モーションの最中に始めない**（敵対レビューの指摘）。
            //    `Humanoid::EquipItem` は `InAttack()` なら false を返して**何もしない**ので、
            //    ここで始めると「持ち状態を立てて、撃たずに、クールダウンだけ焼く」ことになる。
            //    `SelectBestAttack` は攻撃中も毎フレーム走る（IL: 003b で `InAttack` を見て
            //    `EquipBestWeapon` を飛ばすだけ。末尾の `GetCurrentWeapon()` は必ず通る）。
            if (hum.InAttack()) return null;

            float gap;
            if (!Above(ai, hum, out gap)) return null;

            ItemDrop.ItemData it = Combo.Equip(hum, ItemName);
            if (it == null)
            {
                // 🔴 技が存在しない／持てなかった。**必ずクールダウンを書く**（書かないと毎tick探し続ける）。
                st.NextAllowed = Time.time + Jittered(cd);
                WriteCooldown(hum, cd);   // 🔴 ZDO 側にも書く。所有権が移るたびに再試行しないため
                FirstN.Log("high_miss", 3,
                    "[Everheim/high] 「" + ItemName + "」を " + hum.name + " に持たせられない。高所への回答は出せない。");
                return null;
            }

            st.Holding = true;
            st.Swung = false;
            st.Started = Time.time;
            Plugin.Log.LogInfo(
                "[Everheim/high] " + hum.name + ": 相手が " + ServerConfig.Num(gap) +
                "m 上に居るので追い上げの根を撃つ。");
            return it;
        }

        /// <summary>
        /// 🔴 **この技を使ってよい条件。門（`CanUseAttack`）と引き金（`SelectBestAttack`）で同じものを使う。**
        /// 2箇所に別々の条件を書くと、片方だけ通って「候補には居るのに撃たない」になる。
        /// </summary>
        public static bool Above(BaseAI ai, Character self, out float gap)
        {
            gap = 0f;
            if (ai == null || self == null) return false;

            Character target = ai.GetTargetCreature();
            if (target == null || target.IsDead()) return false;

            // 🔴 **浮いている相手は数えない。** `58_Launch` の踏みつけが 7.3m 浮かせるので、
            //    高さ差だけで見ると平地の近接戦で誤爆し、本当の高所でクールダウン中になる。
            if (!target.IsOnGround()) return false;

            gap = target.transform.position.y - self.transform.position.y;
            return gap >= ServerConfig.GetFloat("highGap", HighGroundConfig.HeightGap.Value);
        }

        /// <summary>
        /// 🔴 クールダウンにゆらぎを掛ける。固定値だと `56_Unpredictable` が消した
        /// 「明けるタイミングが毎回同じ」を自分で持ち込むことになる（[V-092] の真因そのもの）。
        /// </summary>
        private static float Jittered(float cd)
        {
            float j = Mathf.Clamp(ServerConfig.GetFloat("unpJitter", 0.35f), 0f, 0.9f);
            return cd * (1f + UnityEngine.Random.Range(-j, j));
        }

        private static ZDO ZdoOf(Character c)
        {
            ZNetView v = c != null ? c.GetComponent<ZNetView>() : null;
            return (v != null && v.IsValid()) ? v.GetZDO() : null;
        }

        private static bool ZdoCooldownActive(Character c)
        {
            ZDO zdo = ZdoOf(c);
            if (zdo == null || ZNet.instance == null) return false;
            float until = zdo.GetFloat(ZdoKey, 0f);
            return until > 0f && ZNet.instance.GetTimeSeconds() < until;
        }

        /// <summary>
        /// 🔴 **`ZDO::Set` は所有権を見ないし、例外も投げない**（IL で確認・敵対レビューの指摘）:
        /// <code>
        ///   0008: call ZDOExtraData::Set(ZDOID,Int32,Single)
        ///   0010: call ZDO::IncreaseDataRevision()
        ///   0015: ret        ← 所有権チェックも throw も無い
        /// </code>
        /// ⇒ 「書けないから catch する」は誤り。**非所有者が書くとリビジョンだけ進んで競合する。**
        /// 明示的に所有者だけが書く。
        /// </summary>
        private static void WriteCooldown(Character c, float seconds)
        {
            ZNetView v = c != null ? c.GetComponent<ZNetView>() : null;
            if (v == null || !v.IsValid() || !v.IsOwner()) return;
            ZDO zdo = v.GetZDO();
            if (zdo == null || ZNet.instance == null) return;
            zdo.Set(ZdoKey, (float)(ZNet.instance.GetTimeSeconds() + seconds));
        }

        /// <summary>
        /// 🔴 **この生き物が対象か**。結果を覚えておく。
        ///
        /// `UnityEngine.Object.get_name()` は extern 呼び出しで**毎回 string を確保する**。
        /// `Pick` は `SelectBestAttack` の Postfix ＝ **毎フレーム**走るので、
        /// `hum.name.Replace(...)` をそのまま置くと 1体あたり 120 alloc/秒になる（敵対レビューの指摘）。
        /// </summary>
        private static bool IsMine(Character c)
        {
            bool hit;
            if (_match.TryGetValue(c, out hit)) return hit;

            string n = c.name;
            int i = n.IndexOf("(Clone)", StringComparison.Ordinal);
            hit = (i >= 0 ? n.Substring(0, i) : n) == Who;

            _match[c] = hit;
            Prune();
            return hit;
        }

        /// <summary>
        /// 死んだ個体の記録を捨てる。
        /// 🔴 **件数のしきい値を置かない**（敵対レビューの指摘）。
        /// ここへ入るのは長老だけなので、32件などというしきい値には**永久に届かず掃除が走らない**。
        /// 高々数件なので毎回舐めても費用はゼロに近い。
        /// </summary>
        private static void Prune()
        {
            List<Character> dead = null;
            foreach (var kv in _match)
                if (kv.Key == null || kv.Key.IsDead())
                { if (dead == null) dead = new List<Character>(); dead.Add(kv.Key); }
            if (dead == null) return;
            foreach (Character d in dead) { _match.Remove(d); _states.Remove(d); }
        }
    }

    /// <summary>起動時に「追い上げの根」を組み立てる。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_HighGround
    {
        /// <summary>
        /// 🔴 **`bool` で持たない**（敵対レビューの指摘）。`ZNetScene::Awake` は
        /// 毎回 `m_namedPrefabs` を作り直すので、世界に入り直すと前回の登録は消える。
        /// `static bool` だと2回目以降の `Awake` で即 return してしまい、**技が作られない**。
        /// ⇒ 「どの `ZNetScene` に対して作ったか」で覚える。
        /// </summary>
        private static ZNetScene _built;

        private static void Postfix(ZNetScene __instance)
        {
            if (__instance == null || _built == __instance) return;
            if (HighGroundConfig.Enabled == null) return;
            try
            {
                GameObject go = __instance.GetPrefab(
                    ServerConfig.GetString("highWho", HighGroundConfig.Creature.Value));
                Humanoid hum = go != null ? go.GetComponent<Humanoid>() : null;
                if (hum == null) return;

                HighGround.Build(__instance, hum);
                _built = __instance;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Everheim/high] 組み立てに失敗した: " + e);
            }
        }
    }

    /// <summary>
    /// 🔴 **門。** 相手が足場の上に立って見上げる高さに居ないときは、この技を**候補から外す**。
    ///
    /// `Humanoid::EquipBestWeapon` の IL:
    /// <code>
    ///   00c1: callvirt ItemData::IsWeapon()
    ///   00d3: callvirt BaseAI::CanUseAttack(ItemData)
    ///   00d8: brfalse   → 次の要素へ（3つのリストのどれにも入らない）
    ///   00f6: m_aiAttackRangeMin  /  0143: m_aiAttackRange   ← 仕分けはこの後
    /// </code>
    /// ⇒ **`CanUseAttack` が false を返した時点で、距離の仕分けより前に落ちる。** ここが正しい門の位置。
    ///
    /// 🔴 これが無いと、射程30・角度180・体力制限なしのこの技が**バニラの抽選に素通りで入り**、
    /// 20〜30m 帯で唯一の候補になって平地でも飛ぶ（＝遠距離の穴を勝手に埋めてしまう）。
    /// `TrollCombat` の畳みかけの門と同じ作り。
    /// </summary>
    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.CanUseAttack))]
    public static class BaseAI_CanUseAttack_HighGate
    {
        private static void Postfix(BaseAI __instance, Character ___m_character,
                                    ItemDrop.ItemData item, ref bool __result)
        {
            try
            {
                if (!__result) return;                 // バニラが既に断っているなら触らない
                if (item == null || item.m_shared == null) return;
                if (item.m_shared.m_name != HighGround.ItemToken) return;

                float gap;
                if (!HighGround.Above(__instance, ___m_character, out gap))
                    __result = false;
            }
            catch (Exception e)
            {
                FirstN.Log("high_gate_err", 3, "[Everheim/high] 門で落ちた: " + e.Message);
            }
        }
    }

    [HarmonyPatch(typeof(MonsterAI), "SelectBestAttack")]
    public static class MonsterAI_SelectBestAttack_HighGround
    {
        private static void Postfix(MonsterAI __instance, Humanoid humanoid, ref ItemDrop.ItemData __result)
        {
            try
            {
                ItemDrop.ItemData forced = HighGround.Pick(__instance, humanoid);
                if (forced != null) __result = forced;
            }
            catch (Exception e)
            {
                FirstN.Log("high_err", 3, "[Everheim/high] 落ちた: " + e.Message);
            }
        }
    }
}
