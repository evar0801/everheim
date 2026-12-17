using System;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **脅威度ターゲティング**（[V-095]）。連携の第三セットの間だけ、
    /// **いちばん厄介なプレイヤーを名指しで狙う**。
    ///
    /// 作者の逐語:「第三セット : 根で**一番厄介なプレイヤー**を集中的に狙う、
    /// よく見るあの大量のツタで敵を追い詰めるみたいな構図を作りたい」
    ///
    /// ## 「厄介」をどう数えるか
    ///
    /// <code>
    ///   脅威度 = 与えたダメージ（時間で半減） × (1 + 距離の重み)
    /// </code>
    ///
    /// | 項 | なぜ入れるか | 既定 |
    /// |---|---|---|
    /// | **与えたダメージ** | 「厄介」の本体。回復役や壁役ではなく、**削っている人**を狙う | — |
    /// | **半減期** | 序盤に殴っただけの人が終盤まで狙われ続けないように。役割の交代に追従する | 20秒 |
    /// | 🔴 **距離** | 遠距離役を厄介と見なす重み | 🔴 **0（切ってある）** |
    ///
    /// ## 🔴 距離の重みを既定で切った理由（敵対レビューの指摘を容れた）
    ///
    /// 最初は 0.6 を入れていた。根拠にしたのは作者の逐語
    /// 「遠距離ががら空きなのは想定内。チーム戦では遠距離のやつらが火力を出す想定」。
    /// **これは引用の向きが逆だった。** あれは「遠距離の穴は直さなくていい」という**許容**の表明であって、
    /// 「だから遠距離を狙え」ではない。作者が言ったのは「**一番厄介なプレイヤー**を狙う」だけ。
    ///
    /// 数字でも壊れていた。重み0.6・`MinLead` 1.15 のとき:
    ///
    /// <code>
    ///   近接(4m)   の倍率 = 1 + 0.6 * (4/20)  = 1.12
    ///   遠距離(20m)の倍率 = 1 + 0.6 * 1       = 1.60
    ///   近接が狙いを奪う条件: D近 * 1.12 > 1.15 * D遠 * 1.60  ⇒  D近 > 1.64 * D遠
    /// </code>
    ///
    /// ⇒ **近接役が射手の1.64倍のダメージを出さない限り、狙いは射手に張り付いたまま。**
    /// 黒い森帯で火矢の射手を近接が1.64倍で上回ることはまず無い ＝ **タンクという役割が消える**。
    /// 作者が成立させたがったチーム戦の分担そのものを潰す。
    ///
    /// ⇒ **既定は 0（純粋に与ダメージ順）。** 重みは残してあるので、上げたければ config で上げられる。
    /// 上げるときは `DistanceRef` が**根の射撃の射程(20m)より内側**であること
    /// （さもないと連携第三セットの2手目が届かない相手を選ぶ）。既定の 12 はそのため。
    ///
    /// ## 仕組み
    ///
    /// ```
    /// Character::RPC_Damage の Postfix
    ///   → 誰がどれだけ長老を削ったかを溜める（所有者のクライアントだけ）
    ///
    /// BaseAI::FindEnemy の Postfix        → 長老の**狙い**を固定する（根の射撃の向き）
    /// BaseAI::FindClosestEnemy の Postfix → **根の出る場所**を固定する
    /// ```
    ///
    /// 🔴 **2箇所ある理由**: `SpawnAbility`（根を生やす側）は `m_targetCreature` を見ていない。
    /// `TargetType.ClosestEnemy` のとき `BaseAI::FindClosestEnemy` を**自分で呼び直す**ので、
    /// 狙いだけ固定しても根は別の人に出る。**両方を押さえないと「集中的に狙う」にならない。**
    ///
    /// ## 🔴 どこで走るか
    ///
    /// `BaseAI::UpdateAI` は `IsOwner()` が偽なら即 return する（[V-092]）。
    /// `RPC_Damage` も所有者のクライアントで走る。
    /// ⇒ **溜める場所と使う場所が同じ**なので、集計をネットワークで配る必要がない。
    ///
    /// 🔴 ただし**所有権が移ると集計はゼロから**になる（移った先には記録が無い）。
    /// 連携のクールダウンと違い、ここは ZDO に載せていない（人数ぶんの表になるので載らない）。
    /// </summary>
    internal static class ThreatConfig
    {
        public const string Section = "61_Threat";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Creature;
        public static ConfigEntry<string> Sets;
        public static ConfigEntry<float> HalfLife;
        public static ConfigEntry<float> DistanceWeight;
        public static ConfigEntry<float> DistanceRef;
        public static ConfigEntry<float> HoldAfter;
        public static ConfigEntry<float> MinLead;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "🔴 脅威度ターゲティング。いちばん削っている相手を名指しで狙う（連携の第三セットの間だけ）。");

            Creature = config.Bind(
                Section, "Creature", "gd_king",
                "脅威度を数える生き物。");

            Sets = config.Bind(
                Section, "Sets", "3",
                "どの連携セットの間だけ狙いを固定するか（カンマ区切り）。\n" +
                "既定は第三セット（エリアデナイアル）の間だけ。\n" +
                "🔴 **`0` を入れると常時。これは検証用で、バランスを壊す。**\n" +
                "常時にすると狙いが1人に固定され続け、他の全員が事実上無視される。");

            HalfLife = config.Bind(
                Section, "HalfLife", 20f,
                new ConfigDescription(
                    "脅威度が半分になるまでの秒数。短くすると「直近で殴った人」に強く反応する。",
                    new AcceptableValueRange<float>(3f, 300f)));

            DistanceWeight = config.Bind(
                Section, "DistanceWeight", 0f,
                new ConfigDescription(
                    "遠い相手をどれだけ厄介と見なすか。0 で距離を無視、0.6 なら最大 1.6 倍。\n" +
                    "🔴 **既定は 0。** 0.6 にすると近接役は射手の 1.64 倍のダメージを出さないと\n" +
                    "狙いを奪えなくなり、タンクという役割が成立しなくなる（MinLead 1.15 との積）。",
                    new AcceptableValueRange<float>(0f, 3f)));

            DistanceRef = config.Bind(
                Section, "DistanceRef", 12f,
                new ConfigDescription(
                    "距離の重みが最大になる距離（m）。これより遠くても重みは増えない。\n" +
                    "🔴 **根の射撃の射程(20m)より内側にする。** 外側にすると、連携第三セットの\n" +
                    "2手目（射撃）が届かない相手を狙ってしまい、連携が「咆哮→棒立ち→根」に退化する。",
                    new AcceptableValueRange<float>(5f, 100f)));

            HoldAfter = config.Bind(
                Section, "HoldAfter", 2f,
                new ConfigDescription(
                    "連携が終わってからも狙いを保つ秒数。0 だと最後の技の途中で狙いが戻る。\n" +
                    "🔴 長くすると、その間ずっと長老がその相手へ**歩いて行く**（狙いは移動先も決める）。\n" +
                    "近接組の攻撃機会がまるごと消えるので、短く保つ。",
                    new AcceptableValueRange<float>(0f, 60f)));

            MinLead = config.Bind(
                Section, "MinLead", 1.15f,
                new ConfigDescription(
                    "1位が2位をこの倍率で上回っていないと乗り換えない。\n" +
                    "🔴 これが無いと、拮抗しているとき毎秒狙いが入れ替わって何も当たらない。",
                    new AcceptableValueRange<float>(1f, 3f)));

            ServerConfig.Register("thrOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("thrWho", () => Creature.Value);
            ServerConfig.Register("thrSets", () => Sets.Value);
            ServerConfig.Register("thrHalf", () => Inv(HalfLife.Value));
            ServerConfig.Register("thrDw", () => Inv(DistanceWeight.Value));
            ServerConfig.Register("thrDref", () => Inv(DistanceRef.Value));
            ServerConfig.Register("thrHold", () => Inv(HoldAfter.Value));
            ServerConfig.Register("thrLead", () => Inv(MinLead.Value));
        }

        private static string Inv(float v)
        {
            return v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    /// <summary>1人ぶんの脅威度。読むときに時間で減衰させる（毎フレーム更新しない）。</summary>
    internal class ThreatEntry
    {
        public float Raw;       // 減衰させる前の値
        public float Stamp;     // Raw を最後に書いた時刻
    }

    /// <summary>1体ぶんの脅威度の帳簿。</summary>
    internal class ThreatBook
    {
        public readonly Dictionary<Character, ThreatEntry> Rows =
            new Dictionary<Character, ThreatEntry>();
        public float ActiveUntil;   // この時刻までは狙いを固定する
        public Character Locked;    // いま固定している相手
    }

    internal static class Threat
    {
        private static readonly Dictionary<Character, ThreatBook> _books =
            new Dictionary<Character, ThreatBook>();

        private static bool On
        {
            get
            {
                return ThreatConfig.Enabled != null &&
                       ServerConfig.GetInt("thrOn", ThreatConfig.Enabled.Value ? 1 : 0) == 1;
            }
        }

        private static string Who
        {
            get { return ServerConfig.GetString("thrWho", ThreatConfig.Creature.Value); }
        }

        /// <summary>GameObject 名から "(Clone)" を落とす。`Character` を取らずに済むので安い。</summary>
        private static bool NameMatches(string goName)
        {
            if (string.IsNullOrEmpty(goName)) return false;
            int i = goName.IndexOf("(Clone)", StringComparison.Ordinal);
            string bare = i >= 0 ? goName.Substring(0, i) : goName;
            return bare == Who;
        }

        // ------------------------------------------------------------------
        // 溜める
        // ------------------------------------------------------------------

        /// <summary>
        /// `Character::RPC_Damage` の Postfix から呼ぶ。
        /// `dealt` は**実際に削れた体力**（生のダメージ値ではない）。
        /// </summary>
        public static void Note(Character victim, HitData hit, float dealt)
        {
            if (!On || victim == null || hit == null) return;
            if (!NameMatches(victim.name)) return;

            // 🔴 所有者のクライアントだけが数える（他所で数えても使われない）。
            ZNetView v = victim.GetComponent<ZNetView>();
            if (v == null || !v.IsValid() || !v.IsOwner()) return;

            Character attacker = hit.GetAttacker();
            if (attacker == null || !attacker.IsPlayer() || attacker.IsDead()) return;

            if (dealt <= 0f) return;   // 軽減しきった／早期 return で通らなかった

            ThreatBook book;
            if (!_books.TryGetValue(victim, out book)) { book = new ThreatBook(); _books[victim] = book; PruneBooks(); }

            ThreatEntry e;
            if (!book.Rows.TryGetValue(attacker, out e)) { e = new ThreatEntry(); book.Rows[attacker] = e; }

            // 🔴 足す前に「いままでのぶん」を今の時刻まで減衰させる。
            //    こうしておけば毎フレーム舐めなくても正しい値になる。
            e.Raw = Decay(e) + dealt;
            e.Stamp = Time.time;

            // 🔴 **ここで死んだ行も落とす**（敵対レビューの指摘）。
            //    掃除が `Focus` の中にしか無いと、既定（第三セットだけ）では戦闘時間の大半で
            //    `Focus` が早期 return するため、ログアウト・死亡した行が残り続ける。
            SweepRows(book);
        }

        private static float Decay(ThreatEntry e)
        {
            if (e.Raw <= 0f) return 0f;
            float half = ServerConfig.GetFloat("thrHalf", ThreatConfig.HalfLife.Value);
            if (half <= 0f) return e.Raw;
            float dt = Time.time - e.Stamp;
            if (dt <= 0f) return e.Raw;
            return e.Raw * Mathf.Pow(0.5f, dt / half);
        }

        // ------------------------------------------------------------------
        // 使う
        // ------------------------------------------------------------------

        /// <summary>
        /// いま狙いを固定すべき相手。固定しないなら null。
        ///
        /// 🔴 **貸し出した相手が「見えない／敵でない」なら固定しない。**
        /// バニラの `CanSenseTarget` を通してから返すので、壁の裏の人を透視することはない。
        /// </summary>
        public static Character Focus(BaseAI ai)
        {
            if (!On || ai == null) return null;
            if (!NameMatches(ai.name)) return null;

            Character boss = ai.GetComponent<Character>();
            if (boss == null || boss.IsDead()) return null;

            ThreatBook book;
            if (!_books.TryGetValue(boss, out book)) return null;

            if (!IsActive(boss, book)) { book.Locked = null; return null; }

            Character best = null, second = null;
            float bestScore = 0f, secondScore = 0f;
            float w = ServerConfig.GetFloat("thrDw", ThreatConfig.DistanceWeight.Value);
            float dref = Mathf.Max(1f, ServerConfig.GetFloat("thrDref", ThreatConfig.DistanceRef.Value));
            Vector3 here = boss.transform.position;

            List<Character> gone = null;
            foreach (KeyValuePair<Character, ThreatEntry> kv in book.Rows)
            {
                Character p = kv.Key;
                if (p == null || p.IsDead())
                {
                    if (gone == null) gone = new List<Character>();
                    gone.Add(p);
                    continue;
                }
                if (!ai.IsEnemy(p)) continue;
                if (!ai.CanSenseTarget(p)) continue;

                float d = Vector3.Distance(here, p.transform.position);
                float score = Decay(kv.Value) * (1f + w * Mathf.Clamp01(d / dref));
                if (score <= 0f) continue;

                if (score > bestScore) { second = best; secondScore = bestScore; best = p; bestScore = score; }
                else if (score > secondScore) { second = p; secondScore = score; }
            }
            if (gone != null) foreach (Character g in gone) book.Rows.Remove(g);

            if (best == null) { book.Locked = null; return null; }

            // 🔴 拮抗しているときに毎秒入れ替わらないように、乗り換えには差を要求する。
            float lead = ServerConfig.GetFloat("thrLead", ThreatConfig.MinLead.Value);
            if (book.Locked != null && book.Locked != best && !book.Locked.IsDead())
            {
                ThreatEntry cur;
                if (book.Rows.TryGetValue(book.Locked, out cur) && ai.CanSenseTarget(book.Locked))
                {
                    float dCur = Vector3.Distance(here, book.Locked.transform.position);
                    float curScore = Decay(cur) * (1f + w * Mathf.Clamp01(dCur / dref));
                    if (curScore > 0f && bestScore < curScore * lead) return book.Locked;
                }
            }
            // 🔴 **ここに「2位と拮抗していたら Locked を返す」という枝を置いていたが、外した**
            //    （敵対レビューの指摘）。あの枝に到達するのは
            //    「Locked が best と違うのに、上のブロックを**通り抜けた**」場合 ＝
            //    ①Locked の行が無い ②`CanSenseTarget` が **false** ③スコア0、のいずれか。
            //    ②のとき、**たった今「見えない」と判定した相手をそのまま返していた**。
            //    `FindEnemy` 経由だと `m_targetCreature` に焼き付いて2秒残る ⇒ 壁の裏を透視する。
            //    条件式も壊れていた（`bestScore >= secondScore` は常に真なので「上位2人が拮抗」しか
            //    意味せず、`Locked` がその2人のどちらかである保証が無い）。
            //    ⇒ 乗り換えの抑制は上の「Locked 自身のスコアと比べる」ブロックだけで足りる。
            _ = second; _ = secondScore;   // 一覧の読み取りやすさのために残している

            if (book.Locked != best)
            {
                book.Locked = best;
                Player pl = best as Player;
                Plugin.Log.LogInfo(
                    "[Everheim/threat] " + boss.name + ": 狙いを「" +
                    (pl != null ? pl.GetPlayerName() : best.GetHoverName()) + "」に固定した（脅威度 " +
                    ServerConfig.Num(bestScore) + "）。");
            }
            return best;
        }

        /// <summary>いま「狙いを固定する時間帯」か。連携のセット番号で決める。</summary>
        private static bool IsActive(Character boss, ThreatBook book)
        {
            string raw = ServerConfig.GetString("thrSets", ThreatConfig.Sets.Value);
            int now = Combo.ActiveSetNo(boss);

            foreach (string s in raw.Split(','))
            {
                string t = s.Trim();
                if (t.Length == 0) continue;
                if (t == "0") return true;                       // 🔴 常時
                int n;
                if (int.TryParse(t, out n) && n == now)
                {
                    float hold = ServerConfig.GetFloat("thrHold", ThreatConfig.HoldAfter.Value);
                    book.ActiveUntil = Time.time + hold;
                    return true;
                }
            }
            // セットが終わった直後は、しばらく狙いを保つ。
            return Time.time < book.ActiveUntil;
        }

        // ------------------------------------------------------------------
        // タンクの点数（84_TickHost・ティックの狙い先）
        // ------------------------------------------------------------------

        /// <summary>
        /// 🔴 **タンクの点数**（[84_TickHost]・作者決裁 2026-09-25）。長老の脅威度とは別の物差し。
        /// <code>
        ///   点数 = 防御力の合計 ÷ 候補の中の最大の防御力 ＋ 最大HP ÷ 候補の中の最大の最大HP
        /// </code>
        /// 2項目は等しい重み。最大が0の項は0として扱う（0で割らない）。
        /// いちばん点数の高い候補を返す。候補が空なら null。
        /// 🔴 **同点**（点数の差が <see cref="TankTie"/> 以内）なら、狙う側（<paramref name="from"/>）に**いちばん近い人**を選ぶ
        ///   （[V-210] P9。以前は名簿の先頭に固定され、同じ装備・同じ料理の4人だと毎回同じ1人に寄っていた）。
        ///   <paramref name="from"/> が無いときは名簿の順（以前と同じ）。
        /// </summary>
        public const float TankTie = 0.02f;   // 点数は 0〜2。0.02 ＝ 防御力か最大HPが最大の人より約2%低いまでを同点に数える

        public static Character PickTank(List<Character> candidates, Vector3? from = null)
        {
            if (candidates == null || candidates.Count == 0) return null;
            float maxArmor = 0f, maxHp = 0f;
            foreach (Character c in candidates)
            {
                if (c == null) continue;
                maxArmor = Mathf.Max(maxArmor, ArmorOf(c));
                maxHp = Mathf.Max(maxHp, c.GetMaxHealth());
            }
            float bestScore = -1f;
            foreach (Character c in candidates)
            {
                if (c == null) continue;
                bestScore = Mathf.Max(bestScore, TankScore(c, maxArmor, maxHp));
            }
            Character best = null;
            float bestDist = float.MaxValue;
            foreach (Character c in candidates)
            {
                if (c == null) continue;
                if (TankScore(c, maxArmor, maxHp) < bestScore - TankTie) continue;   // 同点の組に入らない
                if (!from.HasValue) return c;                                         // 位置が無ければ名簿の順
                float d = (c.transform.position - from.Value).sqrMagnitude;
                if (d < bestDist) { bestDist = d; best = c; }
            }
            return best;
        }

        /// <summary>タンクの点数1人ぶん（防御力の合計・最大HP の2項目）。</summary>
        public static float TankScore(Character c, float maxArmor, float maxHp)
        {
            if (c == null) return 0f;
            float armorTerm = maxArmor > 0f ? ArmorOf(c) / maxArmor : 0f;
            float hpTerm = maxHp > 0f ? c.GetMaxHealth() / maxHp : 0f;
            return armorTerm + hpTerm;
        }

        /// <summary>
        /// 🔴 防御力の合計を ZDO に置くキー（プレイヤーの ZDO。本人の端末が書き、全端末が読む）。
        /// 他人の Player は手元で装備の枠（Humanoid.m_chestItem ほか）が空のまま＝`GetBodyArmor()` が 0 になる。
        /// 装備の枠を埋める `Player.Load` は `Game.SpawnPlayer → PlayerProfile.LoadPlayerData` の経路、
        /// つまり自分のプレイヤーでしか走らない（assembly_valheim 1.0 を逆コンパイルして確認）。
        /// </summary>
        public const string ZArmor = "ev_bodyarmor";

        private static float _nextArmorPublish;

        /// <summary>防御力の合計。自分なら手元の値、他人のプレイヤーなら本人が ZDO に書いた値。</summary>
        public static float ArmorOf(Character c)
        {
            if (c == null) return 0f;
            Player p = c as Player;
            if (p == null || p == Player.m_localPlayer) return c.GetBodyArmor();
            ZNetView v = p.GetComponent<ZNetView>();
            ZDO z = v != null && v.IsValid() ? v.GetZDO() : null;
            return z != null ? z.GetFloat(ZArmor, 0f) : 0f;
        }

        /// <summary>本人の端末で、自分の防御力の合計を ZDO へ書く（1秒おき・値が変わったときだけ）。</summary>
        public static void PublishArmor(Player me)
        {
            if (me == null || me != Player.m_localPlayer) return;
            if (Time.time < _nextArmorPublish) return;
            _nextArmorPublish = Time.time + 1f;
            ZNetView v = me.GetComponent<ZNetView>();
            ZDO z = v != null && v.IsValid() && v.IsOwner() ? v.GetZDO() : null;
            if (z == null) return;
            float a = me.GetBodyArmor();
            if (Mathf.Abs(z.GetFloat(ZArmor, -1f) - a) > 0.01f) z.Set(ZArmor, a);
        }

        /// <summary>リモコン（`59_Remote`）が読む一覧。</summary>
        public static string Describe(Character boss)
        {
            if (boss == null) return "対象が居ない。";
            ThreatBook book;
            if (!_books.TryGetValue(boss, out book) || book.Rows.Count == 0)
                return "脅威度の記録がまだ無い（誰も殴っていない／所有者が別のクライアント）。";

            float w = ServerConfig.GetFloat("thrDw", ThreatConfig.DistanceWeight.Value);
            float dref = Mathf.Max(1f, ServerConfig.GetFloat("thrDref", ThreatConfig.DistanceRef.Value));
            Vector3 here = boss.transform.position;

            var sb = new StringBuilder();
            sb.AppendLine("脅威度（連携セット=" + Combo.ActiveSetNo(boss) +
                          " / 固定中=" + (book.Locked != null ? book.Locked.GetHoverName() : "なし") + "）:");
            foreach (KeyValuePair<Character, ThreatEntry> kv in book.Rows)
            {
                Character p = kv.Key;
                if (p == null) continue;
                float dmg = Decay(kv.Value);
                float d = Vector3.Distance(here, p.transform.position);
                float score = dmg * (1f + w * Mathf.Clamp01(d / dref));
                Player pl = p as Player;
                sb.AppendLine("  " + (pl != null ? pl.GetPlayerName() : p.GetHoverName()) +
                              "  与ダメ(減衰後)=" + ServerConfig.Num(dmg) +
                              " 距離=" + ServerConfig.Num(d) + "m" +
                              " 脅威度=" + ServerConfig.Num(score));
            }
            return sb.ToString();
        }

        /// <summary>帳簿から死んだ相手の行を落とす。</summary>
        private static void SweepRows(ThreatBook book)
        {
            List<Character> gone = null;
            foreach (KeyValuePair<Character, ThreatEntry> kv in book.Rows)
                if (kv.Key == null || kv.Key.IsDead())
                { if (gone == null) gone = new List<Character>(); gone.Add(kv.Key); }
            if (gone == null) return;
            foreach (Character g in gone) book.Rows.Remove(g);
            if (book.Locked != null && (book.Locked == null || book.Locked.IsDead())) book.Locked = null;
        }

        /// <summary>
        /// 死んだ個体の帳簿を捨てる。
        /// 🔴 **件数のしきい値を置かない**（敵対レビューの指摘）。ここへ入るのは長老だけなので、
        /// 16件などというしきい値には**永久に届かず掃除が走らない**。高々数件なので毎回で足りる。
        /// </summary>
        private static void PruneBooks()
        {
            List<Character> dead = null;
            foreach (KeyValuePair<Character, ThreatBook> kv in _books)
                if (kv.Key == null || kv.Key.IsDead())
                { if (dead == null) dead = new List<Character>(); dead.Add(kv.Key); }
            if (dead == null) return;
            foreach (Character d in dead) _books.Remove(d);
        }
    }

    /// <summary>
    /// 誰がどれだけ削ったかを数える。
    /// 🔴 `Character::Damage` ではなく **`RPC_Damage`** を見る。前者は RPC を投げるだけで、
    /// 実際に体力が減るのは後者（[V-094] で打ち上げが同じ穴に落ちた）。
    /// </summary>
    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    public static class Character_RPC_Damage_Threat
    {
        /// <summary>
        /// 🔴 **`hit.GetTotalDamage()` は使わない**（敵対レビューの指摘）。理由が2つある。
        ///
        /// 1. `RPC_Damage` は `IsDebugFlying` / `IsDead` / `IsTeleporting` / `InCutscene` /
        ///    `GetHealth() &lt;= 0` / 回避無敵 で**軽減より前に抜ける**。Postfix はそれを知らずに生値を足す。
        /// 2. 最後まで通ったときは `ApplyResistance` / `ApplyArmor` が `hit` を**その場で書き換える**。
        ///
        /// ⇒ 同じ指標に「軽減前」と「軽減後」が混ざる。**体力の差分で数えれば全経路で揃う。**
        /// </summary>
        private static void Prefix(Character __instance, out float __state)
        {
            __state = __instance != null ? __instance.GetHealth() : 0f;
        }

        private static void Postfix(Character __instance, HitData hit, float __state)
        {
            try { Threat.Note(__instance, hit, __state - (__instance != null ? __instance.GetHealth() : 0f)); }
            catch (Exception e) { FirstN.Log("threat_note", 3, "[Everheim/threat] 集計で落ちた: " + e.Message); }
        }
    }

    /// <summary>長老の**狙い**を脅威度で決める（根の射撃の向きがこれに従う）。</summary>
    [HarmonyPatch(typeof(BaseAI), "FindEnemy")]
    public static class BaseAI_FindEnemy_Threat
    {
        private static void Postfix(BaseAI __instance, ref Character __result)
        {
            try
            {
                Character f = Threat.Focus(__instance);
                if (f != null) __result = f;
            }
            catch (Exception e) { FirstN.Log("threat_find", 3, "[Everheim/threat] 狙いの固定で落ちた: " + e.Message); }
        }
    }

    /// <summary>
    /// 🔴 **根の出る場所**を脅威度で決める。
    /// `SpawnAbility` は `TargetType.ClosestEnemy` のときここを自分で呼ぶので、
    /// `FindEnemy` を押さえるだけでは根が別の人に出る。
    /// </summary>
    [HarmonyPatch(typeof(BaseAI), "FindClosestEnemy")]
    public static class BaseAI_FindClosestEnemy_Threat
    {
        /// <summary>
        /// 🔴 引数は**位置で束縛する**（`__0` = me / `__1` = point / `__2` = maxDistance）。
        /// 名前で束縛すると Iron Gate が引数名を変えただけでパッチ生成が落ちる。
        ///
        /// 🔴 **`maxDistance` を尊重する**（敵対レビューの指摘）。`SpawnAbility::FindTarget` は
        /// `FindClosestEnemy(m_owner, 飛翔体の位置, m_maxTargetRange)` の**戻り値の位置をそのまま基準点**にする。
        /// 距離を見ずに差し替えると、射程の外に居る相手の足元に根が生える。
        /// `CanSenseTarget` は AI の視界・聴覚の話で、`m_maxTargetRange` とは別物。
        /// </summary>
        private static void Postfix(Character __0, Vector3 __1, float __2, ref Character __result)
        {
            try
            {
                if (__0 == null) return;
                BaseAI ai = __0.GetComponent<BaseAI>();
                if (ai == null) return;
                Character f = Threat.Focus(ai);
                if (f == null) return;
                if (Vector3.Distance(__1, f.transform.position) > __2) return;
                __result = f;
            }
            catch (Exception e) { FirstN.Log("threat_close", 3, "[Everheim/threat] 出す場所の固定で落ちた: " + e.Message); }
        }
    }
}
