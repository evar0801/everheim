using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 召喚の封印（設計の 8・12・20）。2026-11-30 に コスト・詠唱で決める封印・星 を足した（SummonRule.cs＝計算・SummonCast.cs＝詠唱）。
    ///
    /// ・召喚（弾が生き物を呼ぶ魔法）は、詠唱で決めた割合だけ本人の最大体力を封印する。封印1につき召喚の体力 5（血の魔法 100 で 10）。
    /// ・星は、かけた体力が 基準×2^星 に届いたら付く（最大3）。基準に届かなければ攻撃が割合で下がる。星と体力は Everheim が最後に決める
    ///   （Character.SetLevel・SetupMaxHealth の後置き。ゲーム本体は、読み直したとき体力が満タンなら元の体力×段に書き直す）。
    /// ・出しているコストの合計が、持てるコスト（血の魔法）まで。数の上限（バニラの同時3体など）は外す。
    /// ・召喚が倒れる・解く・見つからないまま SealMissingSeconds 秒たつと、コストはすぐ、封印は SummonReturnSeconds 秒かけて戻る。
    ///   記録に無いのに居る「自分の封印の召喚」（別の端末で消した・記録が戻った等）は解く。
    /// ・保存: 本人の Player.m_customData に「s番号:量:魔物[:x:z]」の一覧と、戻している途中の「量:残りの秒」。召喚の ZDO に 番号・量・持ち主・体力・段。
    ///   🔴 召喚を ZDOID で覚えない。サーバーがワールドを読み直すと ZDOID は振り直される（ZDO.Load の m_uid.SetID(++ZDOID.m_loadID)）。
    /// 差し込み: SpawnAbility.SetupAoe（private・呼んだ生き物を受け取る唯一の口。Spawn はコルーチンなので中へは差し込まない）。
    /// </summary>
    internal static class MagicSummon
    {
        public const string SealsKey = "everheim_magic_seals";   // "s番号:量:魔物[:x:z];…"（2026-11-30 より前の "userId:id:量[:x:z]" も読む）
        public const string BackKey = "everheim_magic_seal_back"; // "量:残りの秒;…"（倒れた召喚の封印。戻している途中）
        public const string ZdoSealId = "everheim_seal_id";
        public const string ZdoSealHp = "everheim_seal_hp";
        public const string ZdoSealLevel = "everheim_seal_lv";
        public const string ZdoSeal = "everheim_seal";
        public const string ZdoOwner = "everheim_seal_owner";

        internal static readonly FieldInfo FOwner = AccessTools.Field(typeof(SpawnAbility), "m_owner");
        private static readonly MethodInfo MFoodValue = AccessTools.Method(typeof(Player), "GetTotalFoodValue");
        private static readonly FieldInfo FNview = AccessTools.Field(typeof(Character), "m_nview");

        // 2026-11-23 作者「トーテムが私が決めた召喚の規則が反映されていない。半永久じゃないし、そのまま出てくるし、体力を封印して召喚できていない。すべての召喚系に反映させる。」
        //   ① 召喚の魔法（弾が生き物を呼ぶ）は、元の「体力を払う」（トーテムの 30% など）を払わない。代価は封印だけ。
        //   ② 封印の召喚は時間でも距離でも消えない（バニラの「150m 離れたら解く」「持ち主が見つからず 120 秒で解く」・CharacterTimedDestruction を外す）。
        //   ③ 封印を戻すのは、倒れた・解いた・世界から消えた（ZDO が壊された知らせ）か、最後に見た場所の近くに居るのに見つからない時だけ。
        //      前は「30 秒見えない」で戻し、戻ってきた時に「記録に無い自分の召喚」として解いていた（離れると消えた）。
        private struct Seal { public long Sid; public float Amount; public string Mob; public bool HasPos; public float X, Z; public ZDOID Old; }
        private struct Back { public float Amount, Remain; }
        private static Player _cachePlayer, _backPlayer;
        private static string _cacheRaw, _backRaw;
        private static readonly List<Seal> Cache = new List<Seal>();
        private static readonly List<Back> Backs = new List<Back>();
        private static readonly Dictionary<long, float> LastSeen = new Dictionary<long, float>();
        /// <summary>この接続の間に見た召喚の ZDOID（番号ごと）。ZDOID はワールドの読み直しで変わるので保存しない。</summary>
        private static readonly Dictionary<long, ZDOID> Bound = new Dictionary<long, ZDOID>();
        private static float _nextTick, _lastTick;
        private static bool _surveyed;
        /// <summary>最後に見た場所からこの距離（水平 m）の内に本人が居るのに見つからなければ、倒れたとみなす（実体が作られる範囲より十分内側）。</summary>
        private const float NearForMissing = 32f;

        private static string F(float v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);
        private static bool Num(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

        private static List<Seal> Load(Player p)
        {
            string raw = null;
            if (p.m_customData != null) p.m_customData.TryGetValue(SealsKey, out raw);
            raw = raw ?? "";
            if (ReferenceEquals(p, _cachePlayer) && raw == _cacheRaw) return Cache;
            if (!ReferenceEquals(p, _cachePlayer)) { Bound.Clear(); LastSeen.Clear(); }
            Cache.Clear();
            foreach (string part in raw.Split(';'))
            {
                string[] w = part.Split(':');
                var s = new Seal { Mob = "", Old = ZDOID.None };
                int at;
                if (w[0].StartsWith("s", StringComparison.Ordinal))
                {
                    if ((w.Length != 3 && w.Length != 5) || !long.TryParse(w[0].Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out s.Sid) || !Num(w[1], out s.Amount)) continue;
                    s.Mob = w[2]; at = 3;
                }
                else
                {
                    if ((w.Length != 3 && w.Length != 5) ||
                        !long.TryParse(w[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long u) ||
                        !uint.TryParse(w[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint id) || !Num(w[2], out s.Amount)) continue;
                    s.Old = new ZDOID(u, id);
                    s.Sid = OldSid(u, id); at = 3;
                }
                if (w.Length == at + 2 && Num(w[at], out s.X) && Num(w[at + 1], out s.Z)) s.HasPos = true;
                Cache.Add(s);
            }
            _cachePlayer = p; _cacheRaw = raw;
            return Cache;
        }

        /// <summary>前の形（ZDOID）の記録に当てる番号。新しい番号（正）とぶつからないよう負にする。</summary>
        private static long OldSid(long user, uint id) => -(((user & 0x3FFFFFFFL) << 32) | id) - 1L;

        private static void Save(Player p, List<Seal> list)
        {
            if (p.m_customData == null) return;
            var sb = new StringBuilder();
            foreach (Seal s in list)
            {
                if (sb.Length > 0) sb.Append(';');
                if (s.Sid < 0) sb.Append(s.Old.UserID.ToString(CultureInfo.InvariantCulture)).Append(':').Append(s.Old.ID.ToString(CultureInfo.InvariantCulture)).Append(':').Append(F(s.Amount, "0.##"));
                else sb.Append('s').Append(s.Sid.ToString(CultureInfo.InvariantCulture)).Append(':').Append(F(s.Amount, "0.##")).Append(':').Append(s.Mob);
                if (s.HasPos) sb.Append(':').Append(F(s.X, "0")).Append(':').Append(F(s.Z, "0"));
            }
            string raw = sb.ToString();
            if (raw.Length == 0) p.m_customData.Remove(SealsKey); else p.m_customData[SealsKey] = raw;
            _cachePlayer = p; _cacheRaw = raw;
        }

        private static List<Back> LoadBack(Player p)
        {
            string raw = null;
            if (p.m_customData != null) p.m_customData.TryGetValue(BackKey, out raw);
            raw = raw ?? "";
            if (ReferenceEquals(p, _backPlayer) && raw == _backRaw) return Backs;
            Backs.Clear();
            foreach (string part in raw.Split(';'))
            {
                string[] w = part.Split(':');
                if (w.Length == 2 && Num(w[0], out float a) && Num(w[1], out float r) && r > 0f) Backs.Add(new Back { Amount = a, Remain = r });
            }
            _backPlayer = p; _backRaw = raw;
            return Backs;
        }

        private static void SaveBack(Player p, List<Back> list)
        {
            if (p.m_customData == null) return;
            var sb = new StringBuilder();
            foreach (Back b in list) sb.Append(sb.Length > 0 ? ";" : "").Append(F(b.Amount, "0.##")).Append(':').Append(F(b.Remain, "0.##"));
            string raw = sb.ToString();
            if (raw.Length == 0) p.m_customData.Remove(BackKey); else p.m_customData[BackKey] = raw;
            _backPlayer = p; _backRaw = raw;
        }

        internal static bool HasAny(Player p) => p != null && p.m_customData != null && (p.m_customData.ContainsKey(SealsKey) || p.m_customData.ContainsKey(BackKey));

        /// <summary>封印している最大体力の合計（倒れた召喚の、まだ戻っていない分も）。</summary>
        public static float Sealed(Player p)
        {
            if (!HasAny(p)) return 0f;
            float sum = 0f;
            foreach (Seal s in Load(p)) sum += s.Amount;
            foreach (Back b in LoadBack(p)) sum += SummonRule.Held(b.Amount, b.Remain, SummonConfig.Return);
            return sum;
        }

        public static int Count(Player p) => p == null || p.m_customData == null || !p.m_customData.ContainsKey(SealsKey) ? 0 : Load(p).Count;

        /// <summary>本物の血の魔法のレベル（属性スキルへの読み替えを通さない）。</summary>
        internal static float BloodLevel(Player p)
        {
            Skills skills = p != null ? p.GetSkills() : null;
            Skills.Skill s = skills != null ? ResistSkill.Get(skills, Skills.SkillType.BloodMagic) : null;
            return s != null ? s.m_level : 0f;
        }

        /// <summary>封印1につき召喚の体力いくつか（いまの血の魔法で）。</summary>
        public static float Ratio(Player p)
        {
            return MagicConfig.SealRatioNow * (1f + Mathf.Clamp01(BloodLevel(p) / 100f) * MagicConfig.SealBloodBonusNow);
        }

        // ---------------------------------------------------------------- コスト（2026-11-30 作者「血魔法のスキルレベル次第で自身が持てる召喚コストが変動するのが良いと思う。」）

        private static readonly Dictionary<string, List<GameObject>> MobsBySpell = new Dictionary<string, List<GameObject>>(StringComparer.Ordinal);

        private static readonly AccessTools.FieldRef<Character, bool> FTamed = AccessTools.FieldRefAccess<Character, bool>("m_tamed");

        /// <summary>召喚の魔法が呼びうる魔物のうち、封印を掛ける物（飼いならし）。</summary>
        private static List<GameObject> MobsOf(MagicSpell spell)
        {
            if (spell?.Info == null || !spell.IsSummon) return null;
            if (MobsBySpell.TryGetValue(spell.Info.Id, out List<GameObject> hit)) return hit;
            var list = new List<GameObject>();
            Attack a = spell.Shared == null ? null : spell.Secondary ? spell.Shared.m_secondaryAttack : spell.Shared.m_attack;
            SpawnAbility sa = a?.m_attackProjectile != null ? a.m_attackProjectile.GetComponent<SpawnAbility>() : null;
            if (sa != null && sa.m_spawnPrefab != null)
                foreach (GameObject g in sa.m_spawnPrefab)
                {
                    Character c = g != null ? g.GetComponent<Character>() : null;
                    if (c != null && (g.GetComponent<Tameable>() != null || FTamed(c))) list.Add(g);
                }
            MobsBySpell[spell.Info.Id] = list;
            return list;
        }

        /// <summary>世界に入り直すと prefab の写しが作り直されるので、控えを捨てる。</summary>
        internal static void ForgetPrefabs() { MobsBySpell.Clear(); SummonProj.Clear(); }

        /// <summary>封印を掛けて呼ぶ魔法か。</summary>
        internal static bool Sealable(MagicSpell spell) { List<GameObject> l = MobsOf(spell); return l != null && l.Count > 0; }

        /// <summary>本来の体力（元の敵の prefab の体力。元が分からなければ呼ぶ物自身の体力）。</summary>
        internal static float OriginHp(string prefab)
        {
            if (ZNetScene.instance == null || string.IsNullOrEmpty(prefab)) return 0f;
            GameObject g = ZNetScene.instance.GetPrefab(SummonRule.Origin(prefab));
            if (g == null) g = ZNetScene.instance.GetPrefab(prefab);
            Character c = g != null ? g.GetComponent<Character>() : null;
            return c != null ? c.m_health : 0f;
        }

        internal static int CostOf(string prefab) => string.IsNullOrEmpty(prefab) ? 1 : SummonRule.Cost(prefab, OriginHp(prefab));

        /// <summary>魔法のコスト（何が出るか決まっていない魔法は、一番高い魔物で数える）。</summary>
        internal static int CostOf(MagicSpell spell)
        {
            int max = 0;
            List<GameObject> l = MobsOf(spell);
            if (l != null) foreach (GameObject g in l) max = Mathf.Max(max, CostOf(g.name));
            return max;
        }

        /// <summary>コストを画面に出す魔法か（封印で呼ぶ魔法で、コスト制が効いている）。</summary>
        internal static bool ShowsCost(MagicSpell spell) => MagicConfig.SealOn && Sealable(spell);

        /// <summary>呼ぶ魔物ごとの必要コスト（「熊 6・ヘラジカ 8」。1種だけなら数字だけ）。召喚でなければ null。</summary>
        internal static string CostRow(MagicSpell spell, bool ja)
        {
            if (!ShowsCost(spell)) return null;
            var names = new List<string>();
            var costs = new List<int>();
            foreach (GameObject g in MobsOf(spell))
            {
                Character c = g.GetComponent<Character>();
                names.Add(c == null ? g.name : Localization.instance != null ? Localization.instance.Localize(c.m_name) : c.m_name);
                costs.Add(CostOf(g.name));
            }
            return SummonRule.CostText(names, costs, ja);
        }

        /// <summary>いま出している召喚のコストの合計（記録から数えるので、離れていても、入り直した後も同じ）。</summary>
        internal static int CostUsed(Player p)
        {
            if (p == null || p.m_customData == null || !p.m_customData.ContainsKey(SealsKey)) return 0;
            return CostSum(Load(p));
        }

        private static int CostSum(List<Seal> list)
        {
            int sum = 0;
            foreach (Seal s in list) sum += CostOf(s.Mob);
            return sum;
        }

        internal static int Capacity(Player p) => SummonConfig.Capacity(BloodLevel(p));

        /// <summary>食事から決まる最大体力（封印を引く前）。</summary>
        internal static float RawMaxHealth(Player p) => p.GetMaxHealth() + Sealed(p);

        private static float _lastSay = -9f;
        private static void Say(Player p, string text)
        {
            if (Time.time - _lastSay < 2f) return;   // 素手の巻物は毎こま検査する
            _lastSay = Time.time;
            p.Message(MessageHud.MessageType.Center, text);
            FirstN.Log("magic_seal_short", 10, $"{MagicConfig.Tag} SUMMON_DENY {text}");
        }

        /// <summary>召喚の魔法を撃てるか（溜め始める前と、離したとき）。攻撃のボタンを押しているときだけ本人に知らせる。</summary>
        public static bool CanCast(Player p, MagicSpell spell)
        {
            if (!MagicConfig.SealOn || !Sealable(spell)) return true;
            int used = CostUsed(p), cost = CostOf(spell), cap = Capacity(p);
            string why = null;
            if (!SummonRule.Fits(used, cost, cap)) why = "コスト " + (used + cost) + "/" + cap;
            else if (SummonRule.Amount(RawMaxHealth(p), 0f, Sealed(p), SummonConfig.Cap) <= 0f) why = "封印できる体力が足りない";
            if (why == null) return true;
            if (BareCastMotion.AttackHold(p) || MagicCharge.DrawTime(p) > 0f) Say(p, why);
            return false;
        }

        internal static void RefreshMaxHealth(Player p)
        {
            if (p == null || MFoodValue == null) return;
            object[] args = { 0f, 0f, 0f };
            MFoodValue.Invoke(p, args);
            p.SetMaxHealth((float)args[0], false);
        }

        /// <summary>呼んだ生き物に封印を掛ける（SpawnAbility.SetupAoe の前置きから）。</summary>
        internal static void OnSpawned(Player p, Character c, SpawnAbility by)
        {
            if (p == null || c == null || !MagicConfig.SealOn) return;
            if (c.GetComponent<Tameable>() == null && !c.IsTamed()) return;
            ZNetView nview = FNview.GetValue(c) as ZNetView;
            ZDO zdo = nview != null && nview.IsValid() ? nview.GetZDO() : null;
            if (zdo == null) return;

            string mob = Utils.GetPrefabName(c.gameObject);
            int cost = CostOf(mob), used = CostUsed(p), capacity = Capacity(p);
            float raw = RawMaxHealth(p), sealedNow = Sealed(p);
            // 詠唱なしで呼んだ物（副次攻撃など）は1秒ぶん。検証の間だけ量を決められる（MagicBook.SealAmount）
            float share = SummonCast.Shares.TryGetValue(by, out SummonCast.Box box) ? box.Share : SummonConfig.PerSecond;
            float amount = SummonRule.Amount(raw, share, sealedNow, SummonConfig.Cap);
            float test = MagicBook.SealAmount(p);
            if (test > 0f) amount = Mathf.Min(test, amount <= 0f ? 0f : raw * SummonConfig.Cap - sealedNow);
            bool fits = SummonRule.Fits(used, cost, capacity);
            if (amount <= 0f || !fits)
            {
                Say(p, fits ? "封印できる体力が足りない" : "コスト " + (used + cost) + "/" + capacity);
                ZNetScene.instance.Destroy(c.gameObject);
                return;
            }
            float ratio = Ratio(p);
            float hp = Mathf.Max(1f, amount * ratio);
            float origin = OriginHp(mob), baseHp = SummonRule.BaseHp(origin, cost);
            int stars = SummonRule.Stars(hp, baseHp);
            float attack = SummonRule.Attack(hp, baseHp, SummonConfig.Floor);
            int level = c.GetLevel();
            float rsf = zdo.GetFloat(ZDOVars.s_randomSkillFactor, 1f);
            long sid = NewSid();
            zdo.Set(ZdoSeal, amount);
            zdo.Set(ZdoOwner, p.GetPlayerID());
            zdo.Set(ZdoSealId, sid);
            zdo.Set(ZdoSealHp, hp);
            zdo.Set(ZdoSealLevel, stars + 1);
            zdo.Set(ZDOVars.s_randomSkillFactor, attack);       // 攻撃の割合。Character.GetRandomSkillFactor が全部の攻撃に掛ける（血の魔法での上乗せの代わり）
            if (MagicConfig.UnlimitedOn) zdo.Set(ZDOVars.s_maxInstances, 0);
            c.SetLevel(stars + 1);                              // 星ごとの攻撃 +50% は CreatureLevels（バニラと同じ）。体力は SetupMaxHealth の後置きが hp に決める
            c.SetMaxHealth(hp);
            c.SetHealth(hp);
            string keep = MakePermanent(c);

            List<Seal> list = Load(p);
            Vector3 at = c.transform.position;
            list.Add(new Seal { Sid = sid, Amount = amount, Mob = mob, HasPos = true, X = at.x, Z = at.z });
            Save(p, list);
            Bound[sid] = zdo.m_uid;
            LastSeen[sid] = Time.time;
            float before = p.GetMaxHealth();
            RefreshMaxHealth(p);
            string name = Localization.instance != null ? Localization.instance.Localize(c.m_name) : c.m_name;
            p.Message(MessageHud.MessageType.TopLeft, "最大体力 " + MagicConfig.N(amount) + " を封印して " + name + "（体力 " + MagicConfig.N(hp) + "）を呼んだ");
            Plugin.Log.LogInfo($"{MagicConfig.Tag} 封印: {c.gameObject.name} を呼んだ・封印 {MagicConfig.N(amount)}（{MagicConfig.N(amount / raw * 100f)}%） × {MagicConfig.N(ratio)}（血の魔法 {MagicConfig.N(BloodLevel(p))}）＝召喚の体力 {MagicConfig.N(c.GetMaxHealth())}・" +
                               $"基準 {MagicConfig.N(baseHp)}（本来 {MagicConfig.N(origin)}・コスト {cost}）・星 {level - 1}→{c.GetLevel() - 1}・攻撃 ×{MagicConfig.N(attack)}（元の上乗せ {MagicConfig.N(rsf)}）・コスト {used + cost}/{capacity}・" +
                               $"本人の最大体力 {MagicConfig.N(before)} → {MagicConfig.N(p.GetMaxHealth())}・封印の合計 {MagicConfig.N(Sealed(p))}（{list.Count} 体）・寿命 {keep}");
        }

        private static readonly System.Random Rng = new System.Random();
        private static long NewSid() => ((long)Rng.Next(1, int.MaxValue) << 31) | (uint)Rng.Next(1, int.MaxValue);

        private static ZDO ZdoOf(Component c)
        {
            ZNetView nview = c != null ? c.GetComponent<ZNetView>() : null;
            return nview != null && nview.IsValid() ? nview.GetZDO() : null;
        }

        /// <summary>封印の召喚の体力と段（2026-11-30 より前の召喚・封印でない生き物は false）。</summary>
        internal static bool Fixed(Character c, out float hp, out int level)
        {
            hp = 0f; level = 0;
            ZDO zdo = ZdoOf(c);
            if (zdo == null) return false;
            hp = zdo.GetFloat(ZdoSealHp, 0f);
            level = zdo.GetInt(ZdoSealLevel, 0);
            return hp > 0f && level > 0;
        }

        private static readonly FieldInfo FTameChar = AccessTools.Field(typeof(Tameable), "m_character");

        /// <summary>封印の召喚を半永久にする（この端末の実体に対して。prefab からの読み直しのたびに Tameable.Awake の後置きから呼ばれる）。</summary>
        internal static string MakePermanent(Character c)
        {
            var parts = new List<string>();
            Tameable t = c != null ? c.GetComponent<Tameable>() : null;
            if (t != null)
            {
                if (t.m_unsummonDistance > 0f) { parts.Add($"離れて解ける {MagicConfig.N(t.m_unsummonDistance)}m→なし"); t.m_unsummonDistance = 0f; }
                if (t.m_unsummonOnOwnerLogoutSeconds > 0f) { parts.Add($"持ち主が居ないと {MagicConfig.N(t.m_unsummonOnOwnerLogoutSeconds)}秒で解ける→なし"); t.m_unsummonOnOwnerLogoutSeconds = 0f; }
            }
            if (c != null)
                foreach (CharacterTimedDestruction d in c.GetComponents<CharacterTimedDestruction>())
                {
                    d.CancelInvoke();
                    d.enabled = false;
                    parts.Add($"時間で倒れる {MagicConfig.N(d.m_timeoutMin)}〜{MagicConfig.N(d.m_timeoutMax)}秒→なし");
                }
            return parts.Count > 0 ? string.Join("・", parts.ToArray()) : "もとから無し";
        }

        /// <summary>この生き物の ZDO に封印の印があるか（どの端末でも）。</summary>
        internal static bool IsSealed(Component c)
        {
            // 🔴 Character.m_nview ではなく ZNetView を直に引く（Tameable.Awake が Character.Awake より先に走ると m_nview がまだ空）
            ZDO zdo = ZdoOf(c);
            return zdo != null && zdo.GetFloat(ZdoSeal, 0f) > 0f;
        }

        /// <summary>世界から ZDO が壊された知らせ（全部の端末へ届く）。自分の封印の召喚なら封印を戻す（遠くで倒れた分）。</summary>
        internal static void OnZdoDestroyed(ZDOID id)
        {
            Player p = Player.m_localPlayer;
            if (p == null || p.m_customData == null || !p.m_customData.ContainsKey(SealsKey)) return;
            Load(p);   // 人が替わっていれば Bound を空にする
            foreach (KeyValuePair<long, ZDOID> kv in Bound)
                if (kv.Value == id) { Release(p, kv.Key, "召喚が世界から消えた（倒れた・解いた）"); return; }
        }

        // ---------------------------------------------------------------- 召喚の魔法の「体力を払う」を外す

        private static readonly Dictionary<GameObject, bool> SummonProj = new Dictionary<GameObject, bool>();

        /// <summary>この弾が生き物を呼ぶか（SpawnAbility の出す物に Character がある）。</summary>
        internal static bool IsSummonProjectile(GameObject proj)
        {
            if (proj == null) return false;
            if (SummonProj.TryGetValue(proj, out bool v)) return v;
            v = false;
            SpawnAbility sa = proj.GetComponent<SpawnAbility>();
            if (sa != null && sa.m_spawnPrefab != null)
                foreach (GameObject g in sa.m_spawnPrefab)
                    if (g != null && g.GetComponent<Character>() != null) { v = true; break; }
            SummonProj[proj] = v;
            return v;
        }

        /// <summary>起動時: 召喚の魔法を全部ログへ並べる（体力の代価・寿命の元の値）。</summary>
        internal static void Survey()
        {
            if (ObjectDB.instance == null) return;
            SummonProj.Clear();
            var rows = new List<string>();
            foreach (GameObject item in ObjectDB.instance.m_items)
            {
                ItemDrop d = item != null ? item.GetComponent<ItemDrop>() : null;
                if (d == null) continue;
                ItemDrop.ItemData.SharedData sh = d.m_itemData.m_shared;
                foreach (Attack a in new[] { sh.m_attack, sh.m_secondaryAttack })
                {
                    if (a == null || !IsSummonProjectile(a.m_attackProjectile)) continue;
                    SpawnAbility sa = a.m_attackProjectile.GetComponent<SpawnAbility>();
                    var mobs = new List<string>();
                    foreach (GameObject g in sa.m_spawnPrefab)
                    {
                        if (g == null) continue;
                        Tameable t = g.GetComponent<Tameable>();
                        string life = t != null ? $"{MagicConfig.N(t.m_unsummonDistance)}m/{MagicConfig.N(t.m_unsummonOnOwnerLogoutSeconds)}s" : "飼い慣らし無し";
                        if (g.GetComponent<CharacterTimedDestruction>() != null) life += "/時間で倒れる";
                        mobs.Add(g.name + "(" + life + ")");
                    }
                    rows.Add($"{item.name}[{(a == sh.m_attack ? "主" : "副")}]→{string.Join("+", mobs.ToArray())}・体力の代価 {MagicConfig.N(a.m_attackHealth)}+{MagicConfig.N(a.m_attackHealthPercentage)}%");
                }
            }
            Plugin.Log.LogInfo($"{MagicConfig.Tag} 召喚の魔法 {rows.Count} 件（体力の代価は払わず封印だけ・寿命なし）: " + string.Join(" ", rows.ToArray()));
        }

        /// <summary>召喚の記録を外す（コストはすぐ戻る）。封印は SummonReturnSeconds 秒かけて戻る（now なら直ちに）。記録が無ければ何もしない。</summary>
        internal static bool Release(Player p, long sid, string why, bool now = false)
        {
            if (p == null || p.m_customData == null || !p.m_customData.ContainsKey(SealsKey)) return false;
            List<Seal> list = Load(p);
            int i = list.FindIndex(s => s.Sid == sid);
            if (i < 0) return false;
            float amount = list[i].Amount;
            list.RemoveAt(i);
            Save(p, list);
            LastSeen.Remove(sid);
            Bound.Remove(sid);
            float total = SummonConfig.Return;
            float before = p.GetMaxHealth();
            if (!now && total > 0f)
            {
                List<Back> back = LoadBack(p);
                back.Add(new Back { Amount = amount, Remain = total });
                SaveBack(p, back);
            }
            RefreshMaxHealth(p);
            Plugin.Log.LogInfo($"{MagicConfig.Tag} 封印が戻り始めた: {why}・{MagicConfig.N(amount)}（{MagicConfig.N(now ? 0f : total)} 秒かけて）・本人の最大体力 {MagicConfig.N(before)} → {MagicConfig.N(p.GetMaxHealth())}・残り {list.Count} 体・コスト {CostUsed(p)}/{Capacity(p)}");
            return true;
        }

        /// <summary>戻している途中の封印を進める。</summary>
        private static void TickBack(Player p, float dt)
        {
            if (p.m_customData == null || !p.m_customData.ContainsKey(BackKey)) return;
            List<Back> back = LoadBack(p);
            for (int i = back.Count - 1; i >= 0; i--)
            {
                Back b = back[i];
                b.Remain -= dt;
                if (b.Remain > 0f) { back[i] = b; continue; }
                back.RemoveAt(i);
                FirstN.Log("magic_seal_back", 10, $"{MagicConfig.Tag} 封印が戻り切った: +{MagicConfig.N(b.Amount)}・本人の最大体力 {MagicConfig.N(p.GetMaxHealth())}");
            }
            SaveBack(p, back);
        }

        /// <summary>全部の召喚を解く（コマンド用）。devcommands の間だけ、封印もその場で戻す。</summary>
        internal static int ReleaseAll(Player p, string why)
        {
            if (p == null) return 0;
            bool now = Terminal.m_cheat;
            var sids = new List<long>();
            foreach (Seal s in Load(p)) sids.Add(s.Sid);
            foreach (long sid in sids)
            {
                if (Bound.TryGetValue(sid, out ZDOID id) && ZNetScene.instance != null)
                {
                    GameObject go = ZNetScene.instance.FindInstance(id);
                    if (go != null && IsSealed(go.GetComponent<Character>())) Dismiss(go);
                }
                Release(p, sid, why, now);
            }
            if (now)
            {
                MagicBook.SetSealAmount(p, 0f);
                LoadBack(p).Clear();
                SaveBack(p, Backs);
                RefreshMaxHealth(p);
            }
            return sids.Count;
        }

        private static void Dismiss(GameObject go)
        {
            ZNetView nv = go.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid()) return;
            Tameable t = go.GetComponent<Tameable>();
            if (t != null) t.m_unSummonEffect.Create(go.transform.position, go.transform.rotation);
            nv.ClaimOwnership();
            ZNetScene.instance.Destroy(go);
        }

        /// <summary>この生き物が自分の封印の召喚なら、その番号。</summary>
        internal static bool MySeal(Character c, Player me, out long sid)
        {
            sid = 0L;
            if (c == null || me == null) return false;
            ZDO zdo = ZdoOf(c);
            if (zdo == null || zdo.GetLong(ZdoOwner, 0L) != me.GetPlayerID() || zdo.GetFloat(ZdoSeal, 0f) <= 0f) return false;
            sid = zdo.GetLong(ZdoSealId, 0L);
            if (sid == 0L) sid = OldSid(zdo.m_uid.UserID, zdo.m_uid.ID);   // 前の形の召喚
            return true;
        }

        /// <summary>本人の毎フレームから（2秒に1回）。見つからない召喚の封印を戻し、記録に無い自分の召喚を解く。</summary>
        internal static void Tick(Player p)
        {
            if (Time.time < _nextTick) return;
            _nextTick = Time.time + 2f;
            if (!_surveyed && ObjectDB.instance != null && ObjectDB.instance.m_items.Count > 0) { _surveyed = true; Survey(); }   // 一覧はキャラが入ってから1回（ZNetScene.Awake では ObjectDB がまだ空のことがある）
            if (p == null || ZNetScene.instance == null || p.IsTeleporting() || p.IsDead()) return;
            TickBack(p, Mathf.Clamp(Time.time - _lastTick, 0f, 10f));
            _lastTick = Time.time;
            bool has = p.m_customData != null && p.m_customData.ContainsKey(SealsKey);
            List<Seal> list = has ? Load(p) : null;
            if (!ReferenceEquals(p, _entered)) { _entered = p; _enteredAt = Time.time; }
            List<GameObject> orphans = null;
            var live = new Dictionary<long, Character>();
            foreach (Character c in Character.GetAllCharacters())
            {
                if (c == null || c.IsPlayer() || c.IsDead() || !MySeal(c, p, out long sid)) continue;
                if (sid < 0 && list != null && !list.Exists(s => s.Sid == sid)) sid = OldRecordOf(list, live, c, sid);
                if (list == null || !list.Exists(s => s.Sid == sid)) { if (MagicConfig.SealOn) (orphans ?? (orphans = new List<GameObject>())).Add(c.gameObject); continue; }
                live[sid] = c;
                ZDO zdo = ZdoOf(c);
                if (zdo != null) Bound[sid] = zdo.m_uid;
            }
            if (has)
            {
                List<long> gone = null;
                bool moved = false;
                Vector3 me0 = p.transform.position;
                for (int i = 0; i < list.Count; i++)
                {
                    Seal s = list[i];
                    if (live.TryGetValue(s.Sid, out Character c))
                    {
                        LastSeen[s.Sid] = Time.time;
                        if (s.Sid < 0 && Adopt(c, ref s)) { list[i] = s; moved = true; }
                        Vector3 at = c.transform.position;
                        if (!s.HasPos || (new Vector2(at.x - s.X, at.z - s.Z)).sqrMagnitude > 100f)
                        { s.HasPos = true; s.X = at.x; s.Z = at.z; list[i] = s; moved = true; }
                        continue;
                    }
                    // 半永久: 離れて見えないだけなら戻さない。最後に見た場所の近く（その辺りが読み込まれている）に居るのに見つからない時だけ、倒れたとみなす
                    if (SummonRule.DropOld(s.Sid < 0, false, Time.time - _enteredAt)) { (gone ?? (gone = new List<long>())).Add(s.Sid); continue; }
                    bool near = s.HasPos && (new Vector2(me0.x - s.X, me0.z - s.Z)).magnitude <= NearForMissing;
                    if (!near) { LastSeen.Remove(s.Sid); continue; }
                    if (!LastSeen.TryGetValue(s.Sid, out float seen)) { LastSeen[s.Sid] = Time.time; continue; }
                    if (Time.time - seen >= MagicConfig.SealMissingSeconds.Value) (gone ?? (gone = new List<long>())).Add(s.Sid);
                }
                if (moved) Save(p, list);
                if (gone != null)
                    foreach (long sid in gone) Release(p, sid, sid < 0 ? "前の形の記録の召喚が見つからない" : "最後に見た場所の近くで召喚が " + MagicConfig.N(MagicConfig.SealMissingSeconds.Value) + " 秒見つからない");
            }
            if (orphans != null)
                foreach (GameObject go in orphans)
                {
                    Plugin.Log.LogInfo($"{MagicConfig.Tag} 封印の記録に無い自分の召喚 {go.name} を解いた");
                    Dismiss(go);
                }
        }

        private static Player _entered;
        private static float _enteredAt;

        /// <summary>サーバーを立て直すと ZDOID が変わるので、前の形の召喚は封印の量で記録と合わせる。合わなければ元の番号のまま。</summary>
        private static long OldRecordOf(List<Seal> list, Dictionary<long, Character> live, Character c, long sid)
        {
            ZDO zdo = ZdoOf(c);
            if (zdo == null) return sid;
            var amounts = new List<float>();
            var free = new List<bool>();
            foreach (Seal s in list) { amounts.Add(s.Amount); free.Add(s.Sid < 0 && !live.ContainsKey(s.Sid)); }
            int i = SummonRule.MatchOld(amounts, free, zdo.GetFloat(ZdoSeal, 0f));
            return i >= 0 ? list[i].Sid : sid;
        }

        /// <summary>前の形（ZDOID）の記録の召喚に番号を付け、魔物の名前を記録へ書く（コストを数えるため）。</summary>
        private static bool Adopt(Character c, ref Seal s)
        {
            ZNetView nv = c.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid()) return false;
            nv.ClaimOwnership();
            long old = s.Sid;
            s.Sid = NewSid();
            s.Mob = Utils.GetPrefabName(c.gameObject);
            nv.GetZDO().Set(ZdoSealId, s.Sid);
            LastSeen.Remove(old); Bound.Remove(old);
            LastSeen[s.Sid] = Time.time; Bound[s.Sid] = nv.GetZDO().m_uid;
            return true;
        }

        /// <summary>MagicRevamp の「同時に N 体まで」の前置きを外す（封印が上限の代わり）。</summary>
        internal static void UnpatchLimits()
        {
            MethodInfo spawn = AccessTools.Method(typeof(SpawnAbility), "Spawn");
            if (spawn == null) return;
            Patches info = Harmony.GetPatchInfo(spawn);
            if (info == null) return;
            foreach (Patch patch in info.Prefixes)
            {
                Type t = patch.PatchMethod != null ? patch.PatchMethod.DeclaringType : null;
                if (t == null || t.FullName != "MagicRevamp.Patches.SpawnAbilityPatch") continue;
                if (!MagicConfig.UnlimitedOn) return;
                Plugin.HarmonyInstance.Unpatch(spawn, patch.PatchMethod);
                Plugin.Log.LogInfo($"{MagicConfig.Tag} MagicRevamp の召喚の数の上限（Max Summon）の差し込みを外した（封印が上限の代わり）");
            }
        }
    }

    /// <summary>
    /// 検証用: everheim_sealprobe away [m] [秒] … 自分だけ遠くへ移って待ち、戻って、封印の召喚が残っているか（半永久か）をログへ。
    /// 前の作りなら、30 秒見えないと封印が戻り、戻った時に「記録に無い自分の召喚」として解かれていた。
    /// </summary>
    internal sealed class MagicSealProbe : MonoBehaviour
    {
        private static MagicSealProbe _host;
        private static bool _cmd;

        internal static void Install()
        {
            if (_cmd) return;
            _cmd = true;
            new Terminal.ConsoleCommand("everheim_sealprobe", "away [m] [秒] | survey  遠くへ移って戻り封印の召喚が残っているか／召喚の魔法の一覧をログへ（検証用）", args =>
            {
                if (args.Length > 1 && args[1] == "survey") { MagicSummon.Survey(); return; }   // 召喚の魔法の一覧を出し直す（起動時の1回は、ゲームを残して回す台本の範囲の外になる）
                if (_host == null) { var go = new GameObject("Everheim_SealProbe"); DontDestroyOnLoad(go); _host = go.AddComponent<MagicSealProbe>(); }
                float m = args.Length > 2 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float a) ? a : 400f;
                float s = args.Length > 3 && float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float b) ? b : 45f;
                _host.StartCoroutine(_host.Away(m, s));
            });
        }

        private static string Count(Player p, out int live)
        {
            live = 0;
            foreach (Character c in Character.GetAllCharacters())
                if (c != null && !c.IsPlayer() && !c.IsDead() && MagicSummon.MySeal(c, p, out _)) live++;
            return $"封印 {MagicConfig.N(MagicSummon.Sealed(p))}（記録 {MagicSummon.Count(p)} 体）・近くに居る封印の召喚 {live} 体・最大体力 {MagicConfig.N(p.GetMaxHealth())}";
        }

        private System.Collections.IEnumerator Away(float dist, float sec)
        {
            Player p = Player.m_localPlayer;
            if (p == null) yield break;
            Vector3 home = p.transform.position;
            Quaternion rot = p.transform.rotation;
            Plugin.Log.LogInfo($"{MagicConfig.Tag} [検証] 離れる前: {Count(p, out int n0)}");
            Vector3 far = home + new Vector3(dist, 0f, 0f);
            p.TeleportTo(far, rot, true);
            float t0 = Time.time;
            while (p.IsTeleporting() && Time.time - t0 < 30f) yield return null;
            yield return new WaitForSeconds(sec);
            Plugin.Log.LogInfo($"{MagicConfig.Tag} [検証] {MagicConfig.N(dist)}m 離れて {MagicConfig.N(sec)} 秒: {Count(p, out _)}");
            p.TeleportTo(home, rot, true);
            t0 = Time.time;
            while (p.IsTeleporting() && Time.time - t0 < 30f) yield return null;
            int back = 0;
            t0 = Time.time;
            while (Time.time - t0 < 15f) { Count(p, out back); if (back >= n0) break; yield return new WaitForSeconds(0.5f); }
            yield return new WaitForSeconds(5f);   // 見張り（2 秒に1回）が「記録に無い召喚」を解かないかも見る
            string line = Count(p, out int after);
            Plugin.Log.LogInfo($"{MagicConfig.Tag} [検証] 戻った後: {line}・{(after >= n0 && n0 > 0 ? "召喚は残った（半永久）" : "召喚が消えた")}");
        }
    }

    [HarmonyPatch(typeof(SpawnAbility), "SetupAoe")]
    public static class Magic_SpawnAbility_SetupAoe
    {
        private static void Prefix(SpawnAbility __instance, Character owner)
        {
            try
            {
                Player p = MagicSummon.FOwner.GetValue(__instance) as Player;
                if (p == null || p != Player.m_localPlayer || owner == null) return;
                MagicSummon.OnSpawned(p, owner, __instance);
            }
            catch (Exception e) { FirstN.Log("magic_seal_spawn", 3, $"{MagicConfig.Tag} 封印を掛ける所で落ちた: {e}"); }
        }
    }

    /// <summary>召喚の魔法は元の「体力を払う」（MagicPlugin のトーテムの 30%・バニラの血の魔法の杖など）を払わない。代価は封印だけ。</summary>
    [HarmonyPatch(typeof(Attack), "GetAttackHealth")]
    public static class Magic_Attack_GetAttackHealth
    {
        private static readonly AccessTools.FieldRef<Attack, Humanoid> FChar = AccessTools.FieldRefAccess<Attack, Humanoid>("m_character");

        private static void Postfix(Attack __instance, ref float __result)
        {
            if (__result <= 0f || !MagicConfig.SealOn) return;
            try
            {
                Humanoid h = FChar(__instance);
                if (!(h is Player) || !MagicSummon.IsSummonProjectile(__instance.m_attackProjectile)) return;
                FirstN.Log("magic_seal_nohealth", 5, $"{MagicConfig.Tag} 封印: 召喚の魔法の体力の代価 {MagicConfig.N(__result)}（元 {MagicConfig.N(__instance.m_attackHealth)}+{MagicConfig.N(__instance.m_attackHealthPercentage)}%）を払わない（{__instance.m_attackProjectile.name}）");
                __result = 0f;
            }
            catch (Exception e) { FirstN.Log("magic_seal_nohealth_err", 3, $"{MagicConfig.Tag} 体力の代価を外す所で落ちた: {e.Message}"); }
        }
    }

    /// <summary>実体が作り直されるたびに（近づいた・持ち主が変わった）、封印の召喚を半永久に戻す。</summary>
    [HarmonyPatch(typeof(Tameable), "Awake")]
    public static class Magic_Tameable_Awake
    {
        private static void Postfix(Tameable __instance)
        {
            try
            {
                Character c = __instance != null ? __instance.GetComponent<Character>() : null;
                if (c != null && MagicSummon.IsSealed(__instance)) MagicSummon.MakePermanent(c);
            }
            catch (Exception e) { FirstN.Log("magic_seal_awake", 3, $"{MagicConfig.Tag} 召喚を半永久にする所で落ちた: {e.Message}"); }
        }
    }

    /// <summary>時間で倒れる仕組み（CharacterTimedDestruction）は、封印の召喚では止める（読み直しで Awake の順が前後しても効くよう、倒す所で止める）。</summary>
    [HarmonyPatch(typeof(CharacterTimedDestruction), "DestroyNow")]
    public static class Magic_CharacterTimedDestruction_DestroyNow
    {
        private static bool Prefix(CharacterTimedDestruction __instance)
        {
            try
            {
                if (!MagicSummon.IsSealed(__instance)) return true;
                __instance.CancelInvoke();
                FirstN.Log("magic_seal_timed", 5, $"{MagicConfig.Tag} 封印の召喚 {__instance.gameObject.name} の「時間で倒れる」を止めた");
                return false;
            }
            catch (Exception e) { FirstN.Log("magic_seal_timed_err", 3, $"{MagicConfig.Tag} 時間で倒れるのを止める所で落ちた: {e.Message}"); return true; }
        }
    }

    /// <summary>ZDO が壊された知らせは全部の端末に届く。遠くで倒れた自分の封印の召喚も、ここで封印を戻す。</summary>
    [HarmonyPatch(typeof(ZDOMan), "HandleDestroyedZDO")]
    public static class Magic_ZDOMan_HandleDestroyedZDO
    {
        private static void Prefix(ZDOID uid)
        {
            try { MagicSummon.OnZdoDestroyed(uid); }
            catch (Exception e) { FirstN.Log("magic_seal_zdo", 3, $"{MagicConfig.Tag} 封印を戻す所（ZDO が消えた）で落ちた: {e.Message}"); }
        }
    }

    /// <summary>召喚の数の上限（バニラは同じ生き物が3体まで）を外す。</summary>
    [HarmonyPatch(typeof(SpawnAbility), "Spawn")]
    public static class Magic_SpawnAbility_Spawn
    {
        private static void Prefix(SpawnAbility __instance)
        {
            try
            {
                if (!MagicConfig.UnlimitedOn || !MagicConfig.SealOn) return;
                if (!(MagicSummon.FOwner.GetValue(__instance) is Player)) return;
                __instance.m_maxSpawned = 0;
            }
            catch (Exception e) { FirstN.Log("magic_seal_limit", 3, $"{MagicConfig.Tag} 召喚の数の上限を外す所で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.OnDeath))]
    public static class Magic_Character_OnDeath
    {
        private static void Prefix(Character __instance)
        {
            try
            {
                Player me = Player.m_localPlayer;
                if (me == null || __instance.IsPlayer()) return;
                if (MagicSummon.MySeal(__instance, me, out long sid)) MagicSummon.Release(me, sid, __instance.gameObject.name + " が倒れた");
            }
            catch (Exception e) { FirstN.Log("magic_seal_death", 3, $"{MagicConfig.Tag} 封印を戻す所（倒れた）で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Tameable), "RPC_UnSummon")]
    public static class Magic_Tameable_RPC_UnSummon
    {
        private static void Prefix(Tameable __instance)
        {
            try
            {
                Player me = Player.m_localPlayer;
                Character c = __instance != null ? __instance.GetComponent<Character>() : null;
                if (me == null || c == null) return;
                if (MagicSummon.MySeal(c, me, out long sid)) MagicSummon.Release(me, sid, c.gameObject.name + " を解いた");
            }
            catch (Exception e) { FirstN.Log("magic_seal_unsummon", 3, $"{MagicConfig.Tag} 封印を戻す所（解いた）で落ちた: {e.Message}"); }
        }
    }

    /// <summary>食事の合計（最大体力）から、封印の合計を引く。EpicLoot などが足し終わった後。</summary>
    [HarmonyPatch(typeof(Player), "GetTotalFoodValue")]
    public static class Magic_Player_GetTotalFoodValue
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Player __instance, ref float hp)
        {
            if (__instance == null || !MagicSummon.HasAny(__instance)) return;
            try { hp = Mathf.Max(1f, hp - MagicSummon.Sealed(__instance)); }
            catch (Exception e) { FirstN.Log("magic_seal_food", 3, $"{MagicConfig.Tag} 最大体力から封印を引く所で落ちた: {e.Message}"); }
        }
    }

    /// <summary>封印の召喚の段（星）は Everheim が最後に決める。ほかの差し込みが書き換えようとしても、呼んだときの段にする。</summary>
    [HarmonyPatch(typeof(Character), nameof(Character.SetLevel))]
    public static class Magic_Character_SetLevel
    {
        [HarmonyPriority(-100)]
        private static void Prefix(Character __instance, ref int level)
        {
            try { if (__instance != null && !__instance.IsPlayer() && MagicSummon.Fixed(__instance, out _, out int lv)) level = lv; }
            catch (Exception e) { FirstN.Log("magic_seal_level", 3, $"{MagicConfig.Tag} 召喚の星を決める所で落ちた: {e.Message}"); }
        }
    }

    /// <summary>
    /// 封印の召喚の体力は、呼んだときの値のまま。ゲーム本体は、実体を作り直したとき体力が満タンなら 元の体力×段 に書き直す（Character.Awake → SetupMaxHealth）。
    /// CreatureLevels（既定）と PlayerHpScale（Last）の後置きの後に戻す。
    /// </summary>
    [HarmonyPatch(typeof(Character), "SetupMaxHealth")]
    public static class Magic_Character_SetupMaxHealth
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Character __instance, out float __state)
        {
            __state = -1f;
            try { if (__instance != null && !__instance.IsPlayer() && MagicSummon.Fixed(__instance, out _, out _)) __state = __instance.GetHealth(); }
            catch (Exception e) { FirstN.Log("magic_seal_hp", 3, $"{MagicConfig.Tag} 召喚の体力を覚える所で落ちた: {e.Message}"); }
        }

        [HarmonyPriority(-100)]
        private static void Postfix(Character __instance, float __state)
        {
            if (__state < 0f) return;
            try
            {
                if (!MagicSummon.Fixed(__instance, out float hp, out _)) return;
                __instance.SetMaxHealth(hp);
                __instance.SetHealth(Mathf.Min(hp, __state));
            }
            catch (Exception e) { FirstN.Log("magic_seal_hp", 3, $"{MagicConfig.Tag} 召喚の体力を戻す所で落ちた: {e.Message}"); }
        }
    }

    /// <summary>封印の召喚の体力は、人数で増やさない（かけた体力そのもの）。</summary>
    [HarmonyPatch(typeof(PlayerHpScaleConfig), nameof(PlayerHpScaleConfig.Factor))]
    public static class Magic_PlayerHpScale_Factor
    {
        private static void Postfix(Character ch, ref float __result)
        {
            try { if (__result != 1f && MagicSummon.IsSealed(ch)) __result = 1f; }
            catch (Exception e) { FirstN.Log("magic_seal_phs", 3, $"{MagicConfig.Tag} 召喚の体力を人数で増やさない所で落ちた: {e.Message}"); }
        }
    }

    /// <summary>バニラは新しい召喚が付いて来る時に、上限を超えた古い召喚を消す（Tameable.Command → UnsummonMaxInstances。封印を掛けるより前に走る）。何体でも出せるように止める。</summary>
    [HarmonyPatch(typeof(Tameable), "UnsummonMaxInstances")]
    public static class Magic_Tameable_UnsummonMaxInstances
    {
        private static bool Prefix()
        {
            if (!MagicConfig.UnlimitedOn) return true;
            FirstN.Log("magic_nolimit", 2, $"{MagicConfig.Tag} 召喚: バニラの「上限を超えた古い召喚を消す」を止めた（封印が上限の代わり）");
            return false;
        }
    }

    /// <summary>
    /// SecondaryAttacks も「召喚は杖の品質ごとに N 体まで・古い順に消す」を持つ（MagicSummonQualityPresetSystem.EnforceSummonGroupLimit。
    /// Tameable.RPC_Command の後置きと、SpawnAbility.Spawn の後から呼ばれる）。何体でも出せるように止める（封印が上限の代わり）。
    /// 相手の型は Everheim より後に読まれるので、LatePatchAll が当て直す。
    /// </summary>
    [HarmonyPatch]
    public static class Magic_SecondaryAttacks_SummonLimit
    {
        private static MethodBase Find()
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.GetName().Name != "SecondaryAttacks") continue;
                Type t = a.GetType("SecondaryAttacks.MagicSummonQualityPresetSystem", false);
                return t == null ? null : AccessTools.Method(t, "EnforceSummonGroupLimit", new[] { typeof(string), typeof(ZDOID), typeof(int), typeof(bool) });
            }
            return null;
        }

        private static bool Prepare() => Find() != null;
        private static MethodBase TargetMethod() => Find();

        private static bool Prefix()
        {
            if (!MagicConfig.UnlimitedOn) return true;
            FirstN.Log("magic_nolimit_sa", 2, $"{MagicConfig.Tag} 召喚: SecondaryAttacks の「上限を超えた古い召喚を消す」を止めた（封印が上限の代わり）");
            return false;
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class Magic_Player_Update
    {
        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            try
            {
                MagicSummon.Tick(__instance);
                MagicAccess.Tick();
                MagicProbe.Tick(__instance);
            }
            catch (Exception e) { FirstN.Log("magic_tick", 3, $"{MagicConfig.Tag} 毎フレームの処理で落ちた: {e}"); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class Magic_ZNetScene_Awake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try
            {
                MagicSummon.ForgetPrefabs();
                MagicSummon.UnpatchLimits();
                MagicSealProbe.Install();
                Plugin.Log.LogInfo($"{MagicConfig.Tag} ready on={(MagicConfig.On ? 1 : 0)} learn={MagicConfig.N(MagicConfig.LearnPointsNow)}/{MagicConfig.N(MagicConfig.PointsPerCastNow)} " +
                                   $"gain={MagicConfig.N(MagicConfig.GainHomeNow)}/{MagicConfig.N(MagicConfig.GainSameNow)}/{MagicConfig.N(MagicConfig.GainOtherNow)} " +
                                   $"recoil={MagicConfig.N(MagicConfig.RecoilNow)}@{MagicConfig.N(MagicConfig.RecoilLevelNow)} ceiling={(MagicConfig.CeilingOn ? 1 : 0)} seal={(MagicConfig.SealOn ? 1 : 0)}x{MagicConfig.N(MagicConfig.SealRatioNow)} access={(MagicConfig.AccessOn ? 1 : 0)}");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{MagicConfig.Tag} 準備で落ちた: {e}"); }
        }
    }
}
