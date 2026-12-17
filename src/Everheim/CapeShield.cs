using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// マントの盾（節 `73_CapeShield`・設計 docs/design/cape_effects.md §3-1）。
    ///
    /// 何をするか:
    ///   持ち主のマント（翠竜のケープ・戦乙女の羽衣）を着けている間、ダメージを決まった量（既定 100）ぶんだけ引く盾を張る。
    ///   超えた分はそのまま通す（バニラの SE_Shield は壊れる一撃を丸ごと消すが、そうしない）。
    ///   壊れてから決まった秒数（既定 10）で張り直す。その間に殴られても延びない。着けた直後も同じ秒数だけ待つ。
    ///
    /// どこで引くか:
    ///   専用の効果 `SE_CapeShield.OnDamaged`＝`Character.RPC_Damage` の `m_seman.OnDamaged` の段（ブロック・鎧・耐性より前。守護の杖の盾と同じ位置）。
    ///
    /// 🔴 守護の杖の効果 `Staff_shield` は書き換えない。`SE_Shield` を継がない。エフェクトの参照だけを写す。
    /// 🔴 マントの `m_equipStatusEffect` には載せない。張る・外すは、本人の端末が肩の装備を毎フレーム見て行う。
    /// 🔴 残量と「いつ張り直せるか」は、マントでも効果でもなく、この端末のプレイヤーの側（`CapeShield.Local`）に持つ。
    ///   着け直しても、効果が外れても、10秒は飛ばせない。
    /// 🔴 壊れたときに SEMan の一覧から自分で外さない（`SEMan.OnDamaged` は一覧を foreach で回している最中）。
    ///   `IsDone()` を true にして、次の `SEMan.Update` に外させる。
    /// </summary>
    internal static class CapeShieldConfig
    {
        public const string Section = "73_CapeShield";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Holders;
        public static ConfigEntry<float> Absorb;
        public static ConfigEntry<float> Recharge;
        public static ConfigEntry<bool> SelfCheck;
        public static ConfigEntry<bool> SelfCheckSabotage;

        private static string _holdersRaw;
        private static readonly HashSet<string> _holders = new HashSet<string>(StringComparer.Ordinal);

        internal static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "マントの盾を有効にする。false にすると張らない（張ってある盾は次のフレームで外れる）。");
            Holders = config.Bind(Section, "Holders", "shawesomeslayercape,jmcgoddess",
                "盾を持つマントの prefab 名（カンマ区切り）。既定は 翠竜のケープ と 戦乙女の羽衣。");
            Absorb = config.Bind(Section, "Absorb", 100f,
                "盾が引く量。鎧・耐性・ブロックで減らす前の値から引く。超えた分はそのまま通る。強化では変わらない。\n" +
                "比べる相手: 守護の杖の盾は 200 ＋ 血の魔法スキル ×5。");
            Recharge = config.Bind(Section, "Recharge", 10f,
                "壊れてから張り直すまでの秒数。その間に殴られても延びない。マントを着けた直後も同じ秒数だけ待つ。");
            SelfCheck = config.Bind(Section, "SelfCheck", false,
                "検証専用。専用サーバー（複製）でだけ走る。起動時に1回だけ盾の計算を確かめ、`[CapeShieldCheck] PASS …` の形でログに出す。\n" +
                "🔴 実運用では false のままにする。");
            SelfCheckSabotage = config.Bind(Section, "SelfCheckSabotage", false,
                "検証専用。true にすると、盾の計算をわざと壊す（壊れる一撃を丸ごと消す＝バニラの盾と同じ動き）。\n" +
                "自己検査が FAIL を出せることを確かめるためだけに使う。🔴 実運用では false のままにする。");

            // マルチではサーバーの値に揃える（復活と同じ流儀・[P-034] の要件）。
            ServerConfig.Register("csOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("csHolders", () => Holders.Value);
            ServerConfig.Register("csAbsorb", () => Absorb.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("csRecharge", () => Recharge.Value.ToString(CultureInfo.InvariantCulture));
        }

        public static bool On
        {
            get { return Enabled != null && ServerConfig.GetInt("csOn", Enabled.Value ? 1 : 0) == 1; }
        }

        /// <summary>サーバーの値があればそれを、無ければ手元の cfg を使った、いま効いている数字。</summary>
        public static float AbsorbNow { get { return ServerConfig.GetFloat("csAbsorb", Absorb.Value); } }
        public static float RechargeNow { get { return ServerConfig.GetFloat("csRecharge", Recharge.Value); } }
        public static bool Sabotage { get { return SelfCheckSabotage != null && SelfCheckSabotage.Value; } }

        public static bool IsHolder(string prefab)
        {
            if (string.IsNullOrEmpty(prefab) || Holders == null) return false;
            string raw = ServerConfig.GetString("csHolders", Holders.Value) ?? "";
            if (!ReferenceEquals(raw, _holdersRaw) && raw != _holdersRaw)
            {
                _holders.Clear();
                foreach (string s in raw.Split(','))
                {
                    string t = s.Trim();
                    if (t.Length > 0) _holders.Add(t);
                }
            }
            _holdersRaw = raw;
            return _holders.Contains(prefab);
        }

        public static List<string> HolderList()
        {
            IsHolder("-");
            return new List<string>(_holders);
        }
    }

    /// <summary>盾の状態（プレイヤーの側に持つ）。計算は Unity に触らない純粋な関数だけで進む。</summary>
    internal sealed class CapeShieldState
    {
        /// <summary>持ち主のマントを着けているか（前回見たとき）。</summary>
        public bool Worn;
        /// <summary>盾が張られているか。</summary>
        public bool Up;
        /// <summary>盾の残り。</summary>
        public float Remaining;
        /// <summary>この時刻になるまで張らない。</summary>
        public float ReadyAt;

        /// <summary>
        /// 装備の様子と時刻を入れて、状態を進める。
        /// 着けた瞬間: 「今＋待ち」まで張らない（壊れてからの待ちが先に残っていれば、遅いほうに合わせる）。
        /// 外した瞬間: 盾を外す（ReadyAt は残す）。
        /// </summary>
        public void Tick(bool wornNow, float now, float amount, float delay)
        {
            if (wornNow && !Worn)
            {
                Worn = true;
                Up = false;
                Remaining = 0f;
                ReadyAt = Mathf.Max(ReadyAt, now + delay);
            }
            else if (!wornNow && Worn)
            {
                Worn = false;
                Up = false;
                Remaining = 0f;
            }
            if (Worn && !Up && now >= ReadyAt && amount > 0f)
            {
                Up = true;
                Remaining = amount;
            }
        }

        /// <summary>
        /// total のダメージを受けたとき、通す量を返す。壊れたら broke = true。
        /// 🔴 張られていない間は ReadyAt に触らない（待ちの間に殴られても延びない）。
        /// sabotage = true は自己検査用の壊し方（壊れる一撃を丸ごと消す＝バニラの SE_Shield と同じ）。
        /// </summary>
        public float Absorb(float total, float now, float delay, bool sabotage, out bool broke)
        {
            broke = false;
            if (!Up || total <= 0f) return total;

            float passed;
            if (sabotage)
            {
                Remaining -= total;
                passed = 0f;
                if (Remaining < 0f) broke = true;
            }
            else
            {
                float absorbed = Mathf.Min(total, Remaining);
                Remaining -= absorbed;
                passed = total - absorbed;
                if (Remaining <= 0f) broke = true;
            }
            if (broke)
            {
                Up = false;
                Remaining = 0f;
                ReadyAt = now + delay;
            }
            return passed;
        }
    }

    /// <summary>専用の効果。`SE_Shield` を継がない。残量は持たず、プレイヤーの側の状態（CapeShield.Local）に聞く。</summary>
    public class SE_CapeShield : StatusEffect
    {
        public EffectList m_hitEffects = new EffectList();
        public EffectList m_breakEffects = new EffectList();

        public override bool IsDone()
        {
            return !CapeShield.IsUpFor(m_character);
        }

        public override void OnDamaged(HitData hit, Character attacker)
        {
            try
            {
                if (hit == null || !CapeShield.IsUpFor(m_character)) return;
                bool broke;
                bool took = CapeShield.AbsorbHit(CapeShield.Local, hit, Time.time,
                    CapeShieldConfig.RechargeNow, CapeShieldConfig.Sabotage, out broke);
                if (took && m_hitEffects != null)
                {
                    Quaternion rot = hit.m_dir.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(-hit.m_dir) : m_character.transform.rotation;
                    m_hitEffects.Create(hit.m_point, rot, m_character.transform);
                }
                if (broke && m_breakEffects != null)
                    m_breakEffects.Create(m_character.GetCenterPoint(), m_character.transform.rotation, m_character.transform, m_character.GetRadius() * 2f);
            }
            catch (Exception e) { Plugin.Log.LogError(CapeShield.Tag + "OnDamaged で失敗: " + e); }
        }
    }

    internal static class CapeShield
    {
        public const string Tag = "[Everheim/マントの盾] ";
        public const string SeName = "SE_Everheim_CapeShield";
        public const string StaffShieldName = "Staff_shield";
        public static readonly int SeHash = SeName.GetStableHashCode();

        /// <summary>この端末の本人の盾の状態。マントにも効果にも持たせない。</summary>
        public static readonly CapeShieldState Local = new CapeShieldState();

        private static Player _lastPlayer;
        private static SE_CapeShield _template;
        private static bool _warnedNoStaff;

        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> ShoulderRef =
            AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_shoulderItem");

        public static SE_CapeShield Template { get { return _template; } }

        public static bool IsUpFor(Character c)
        {
            return c != null && c == Player.m_localPlayer && Local.Up;
        }

        /// <summary>
        /// 当たり1発ぶん。盾が引いた割合だけ、当たりの各ダメージを同じ割合で減らす。引いたら true。
        /// 自己検査もこの関数を通す（本番と同じ計算を数える）。
        /// </summary>
        public static bool AbsorbHit(CapeShieldState st, HitData hit, float now, float delay, bool sabotage, out bool broke)
        {
            broke = false;
            float total = hit.GetTotalDamage();
            if (total <= 0f) return false;
            float passed = st.Absorb(total, now, delay, sabotage, out broke);
            if (passed >= total) return false;
            hit.ApplyModifier(Mathf.Clamp01(passed / total));
            return true;
        }

        public static string ShoulderPrefab(Humanoid h)
        {
            ItemDrop.ItemData item = h != null ? ShoulderRef(h) : null;
            return item != null && item.m_dropPrefab != null ? item.m_dropPrefab.name : null;
        }

        /// <summary>本人の端末で毎フレーム。肩の装備を見て状態を進め、効果を付ける（外すのは効果の IsDone）。</summary>
        public static void LocalUpdate(Player p)
        {
            if (p == null || p != Player.m_localPlayer) return;
            if (CapeShieldConfig.Enabled == null) return;

            if (p != _lastPlayer)
            {
                // 別のプレイヤーの実体（入り直し・復活）。着けていない所から数え直す。ReadyAt は残すので、待ちは短くならない。
                _lastPlayer = p;
                Local.Worn = false;
                Local.Up = false;
                Local.Remaining = 0f;
            }

            bool worn = CapeShieldConfig.On && !p.IsDead() && CapeShieldConfig.IsHolder(ShoulderPrefab(p));
            Local.Tick(worn, Time.time, CapeShieldConfig.AbsorbNow, CapeShieldConfig.RechargeNow);

            if (!Local.Up) return;
            SEMan seman = p.GetSEMan();
            if (seman != null && !seman.HaveStatusEffect(SeHash))
                seman.AddStatusEffect(SeHash);
        }

        /// <summary>ObjectDB に専用の効果を登録し、Staff_shield のエフェクトの参照を写す（Staff_shield には書かない）。</summary>
        public static void Register(ObjectDB db, string when)
        {
            if (db == null || db.m_StatusEffects == null) return;
            if (_template == null)
            {
                _template = ScriptableObject.CreateInstance<SE_CapeShield>();
                _template.name = SeName;
                _template.m_name = "マントの盾";
                _template.m_tooltip = "マントがダメージを肩代わりする。壊れても、しばらくすると張り直される。";
                _template.m_startMessage = "";
                _template.m_stopMessage = "";
                _template.m_ttl = 0f;
            }

            SE_Shield staff = null;
            foreach (StatusEffect se in db.m_StatusEffects)
                if (se != null && se.name == StaffShieldName) { staff = se as SE_Shield; break; }
            if (staff != null)
            {
                _template.m_startEffects = staff.m_startEffects;
                _template.m_hitEffects = staff.m_hitEffects;
                _template.m_breakEffects = staff.m_breakEffects;
            }
            else if (!_warnedNoStaff && db.m_StatusEffects.Count > 0 && db.m_items != null && db.m_items.Count > 0)
            {
                _warnedNoStaff = true;
                Plugin.Log.LogWarning(Tag + StaffShieldName + " が ObjectDB に無い（" + when + "）。盾は働くが、見た目のエフェクトは出ない");
            }

            if (!db.m_StatusEffects.Contains(_template)) db.m_StatusEffects.Add(_template);
        }
    }

    /// <summary>自己検査（検証専用・専用サーバーだけ・1回の起動で1回）。ログの形は凍結。</summary>
    internal static class CapeShieldCheck
    {
        private const string Tag = "[CapeShieldCheck] ";
        private const float StartDelay = 2f;
        /// <summary>検査が前提にする数字（設計の値）。cfg の実効値がこれと同じかは「cfg の実効値」の条件で見る。</summary>
        private const float Amount = 100f;
        private const float Delay = 10f;

        private enum Phase { Idle, Waiting, Done }
        private static Phase _phase = Phase.Idle;
        private static float _readyAt;
        private static int _pass, _fail;

        public static void OnSceneUpdate()
        {
            if (_phase == Phase.Done) return;
            try
            {
                if (CapeShieldConfig.SelfCheck == null || !CapeShieldConfig.SelfCheck.Value) { _phase = Phase.Done; return; }
                if (ZNet.instance == null) return;
                if (!ZNet.instance.IsDedicated()) { _phase = Phase.Done; return; }

                bool ready = ZNetScene.instance != null && ObjectDB.instance != null && ObjectDB.instance.m_items.Count > 0;
                float real = Time.realtimeSinceStartup;
                if (_phase == Phase.Idle)
                {
                    if (!ready) return;
                    _readyAt = real;
                    _phase = Phase.Waiting;
                    return;
                }
                if (real - _readyAt < StartDelay || !ready) return;
                _phase = Phase.Done;                 // 走らせる前に進める（途中で落ちても2回目は走らない）
                RunAll();
            }
            catch (Exception e)
            {
                _phase = Phase.Done;
                Fail("検査の枠組み", "最後まで走る", e.GetType().Name + ": " + e.Message);
                Plugin.Log.LogInfo(Tag + "done pass=" + _pass + " fail=" + _fail);
            }
        }

        private static void RunAll()
        {
            bool sab = CapeShieldConfig.Sabotage;
            Run("cfg の実効値", delegate
            {
                string got = N(CapeShieldConfig.Absorb.Value) + "/" + N(CapeShieldConfig.Recharge.Value) + "秒";
                Judge("cfg の実効値", N(Amount) + "/" + N(Delay) + "秒", got);
            });
            Run("3発 60・60・300", delegate
            {
                CapeShieldState st = Worn(0f);
                float a = Hit(st, 60f, Delay, sab);
                float b = Hit(st, 60f, Delay + 1f, sab);
                float c = Hit(st, 300f, Delay + 2f, sab);
                Judge("3発 60・60・300", "0/20/300", N(a) + "/" + N(b) + "/" + N(c));
            });
            Run("壊れて10秒後の 300", delegate
            {
                CapeShieldState st = Broken(sab, out float brokeAt);
                st.Tick(true, brokeAt + Delay, Amount, Delay);
                float d = Hit(st, 300f, brokeAt + Delay, sab);
                Judge("壊れて10秒後の 300", "200", N(d));
            });
            Run("壊れて10秒たつ前は張り直されない", delegate
            {
                CapeShieldState st = Broken(sab, out float brokeAt);
                st.Tick(true, brokeAt + 5f, Amount, Delay);
                float mid = Hit(st, 300f, brokeAt + 5f, sab);          // 待ちの間に殴られる
                st.Tick(true, brokeAt + Delay - 0.1f, Amount, Delay);
                bool upBefore = st.Up;
                st.Tick(true, brokeAt + Delay, Amount, Delay);          // 殴られても延びていなければ、ここで張られる
                bool upAt = st.Up;
                Judge("壊れて10秒たつ前は張り直されない", "5秒後の300→300・9.9秒後 張られていない・10秒後 張られている",
                    "5秒後の300→" + N(mid) + "・9.9秒後 " + UpJa(upBefore) + "・10秒後 " + UpJa(upAt));
            });
            Run("着けた直後の10秒", delegate
            {
                CapeShieldState st = new CapeShieldState();
                st.Tick(true, 50f, Amount, Delay);
                st.Tick(true, 50f + Delay - 0.1f, Amount, Delay);
                bool upBefore = st.Up;
                float early = Hit(st, 50f, 50f + Delay - 0.1f, sab);
                st.Tick(true, 50f + Delay, Amount, Delay);
                Judge("着けた直後の10秒", "9.9秒後 張られていない（50→50）・10秒後 張られている",
                    "9.9秒後 " + UpJa(upBefore) + "（50→" + N(early) + "）・10秒後 " + UpJa(st.Up));
            });
            Run("着け直しで10秒を飛ばせない", delegate
            {
                CapeShieldState st = Broken(sab, out float brokeAt);
                st.Tick(false, brokeAt + 1f, Amount, Delay);
                st.Tick(true, brokeAt + 2f, Amount, Delay);
                st.Tick(true, brokeAt + Delay + 0.5f, Amount, Delay);
                bool upEarly = st.Up;
                st.Tick(true, brokeAt + 2f + Delay, Amount, Delay);
                Judge("着け直しで10秒を飛ばせない", "壊れて10.5秒後 張られていない・着け直して10秒後 張られている",
                    "壊れて10.5秒後 " + UpJa(upEarly) + "・着け直して10秒後 " + UpJa(st.Up));
            });
            Run("持ち主でないマント", delegate
            {
                const string other = "CapeLinen";
                bool holder = CapeShieldConfig.IsHolder(other);
                CapeShieldState st = new CapeShieldState();
                st.Tick(holder, 0f, Amount, Delay);
                st.Tick(holder, 60f, Amount, Delay);
                float p = Hit(st, 50f, 60f, sab);
                List<string> hs = CapeShieldConfig.HolderList();
                bool allHold = hs.Count > 0;
                foreach (string h in hs) allHold &= CapeShieldConfig.IsHolder(h);
                Judge("持ち主でないマント", other + " 張られていない（50→50）・Holders " + hs.Count + "件は持ち主",
                    other + " " + UpJa(st.Up) + "（50→" + N(p) + "）・Holders " + hs.Count + "件は" + (allHold ? "持ち主" : "持ち主でないものがある"));
            });
            Run("専用の効果の登録", delegate
            {
                StatusEffect se = ObjectDB.instance.GetStatusEffect(CapeShield.SeHash);
                string got = se == null ? "無い" : se.GetType().Name + (se is SE_Shield ? "（SE_Shield を継いでいる）" : "") + " ttl=" + N(se.m_ttl);
                Judge("専用の効果の登録", "SE_CapeShield ttl=0", got);
            });
            Run("Staff_shield のエフェクトを写した", delegate
            {
                SE_Shield staff = ObjectDB.instance.GetStatusEffect(CapeShield.StaffShieldName.GetStableHashCode()) as SE_Shield;
                SE_CapeShield mine = ObjectDB.instance.GetStatusEffect(CapeShield.SeHash) as SE_CapeShield;
                if (staff == null) { Skip("Staff_shield のエフェクトを写した", "ObjectDB に Staff_shield（SE_Shield）が無い"); return; }
                if (mine == null) { Fail("Staff_shield のエフェクトを写した", "開始・被弾・破壊が同じ参照", "専用の効果が無い"); return; }
                bool s = ReferenceEquals(mine.m_startEffects, staff.m_startEffects);
                bool h = ReferenceEquals(mine.m_hitEffects, staff.m_hitEffects);
                bool b = ReferenceEquals(mine.m_breakEffects, staff.m_breakEffects);
                Judge("Staff_shield のエフェクトを写した", "開始=同じ 被弾=同じ 破壊=同じ",
                    "開始=" + Same(s) + " 被弾=" + Same(h) + " 破壊=" + Same(b));
                // Staff_shield 自体の値（読み戻し。statuseffects.tsv の値と同じか）
                Judge("Staff_shield を変えていない", "SE_Shield absorb=200 perSkill=5 ttl=60",
                    staff.GetType().Name + " absorb=" + N(staff.m_absorbDamage) + " perSkill=" + N(staff.m_absorbDamagePerSkillLevel) + " ttl=" + N(staff.m_ttl));
            });
            Run("持ち主の品", delegate
            {
                foreach (string h in CapeShieldConfig.HolderList())
                {
                    string cond = "持ち主の品 " + h;
                    GameObject go = ObjectDB.instance.GetItemPrefab(h);
                    ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                    if (d == null) { Skip(cond, "ObjectDB に無い（その mod が入っていない）"); continue; }
                    ItemDrop.ItemData.SharedData sh = d.m_itemData.m_shared;
                    StatusEffect eq = sh.m_equipStatusEffect;
                    bool onItem = eq != null && (eq is SE_CapeShield || eq.name == CapeShield.SeName);
                    Judge(cond, "Shoulder・装備の効果に盾を載せていない",
                        sh.m_itemType + "・装備の効果に盾を" + (onItem ? "載せている" : "載せていない"));
                }
            });
            Plugin.Log.LogInfo(Tag + "done pass=" + _pass + " fail=" + _fail);
        }

        // ---- 部品 ----

        /// <summary>時刻 at に着けて、待ちが済んで張られた所まで進めた状態。</summary>
        private static CapeShieldState Worn(float at)
        {
            CapeShieldState st = new CapeShieldState();
            st.Tick(true, at, Amount, Delay);
            st.Tick(true, at + Delay, Amount, Delay);
            return st;
        }

        /// <summary>60・60 を当てて壊した状態。</summary>
        private static CapeShieldState Broken(bool sab, out float brokeAt)
        {
            CapeShieldState st = Worn(0f);
            Hit(st, 60f, Delay, sab);
            brokeAt = Delay + 1f;
            Hit(st, 60f, brokeAt, sab);
            if (st.Up) throw new InvalidOperationException("60・60 で壊れなかった（残り " + N(st.Remaining) + "）");
            return st;
        }

        /// <summary>本物の HitData を本番と同じ関数（CapeShield.AbsorbHit）に通し、通った量を返す。</summary>
        private static float Hit(CapeShieldState st, float dmg, float now, bool sab)
        {
            HitData hit = new HitData();
            hit.m_damage.m_blunt = dmg;
            bool broke;
            CapeShield.AbsorbHit(st, hit, now, Delay, sab, out broke);
            return hit.m_damage.GetTotalDamage();
        }

        private static void Run(string name, Action body)
        {
            try { body(); }
            catch (Exception e) { Fail(name, "最後まで走る", e.GetType().Name + ": " + e.Message); }
        }

        private static void Judge(string name, string expected, string actual)
        {
            if (expected == actual) { _pass++; Plugin.Log.LogInfo(Tag + "PASS " + name + ": " + actual); }
            else Fail(name, expected, actual);
        }

        private static void Fail(string name, string expected, string actual)
        {
            _fail++;
            Plugin.Log.LogWarning(Tag + "FAIL " + name + ": 期待=" + expected + " 実測=" + actual);
        }

        private static void Skip(string name, string reason)
        {
            Plugin.Log.LogInfo(Tag + "SKIP " + name + ": " + reason);
        }

        private static string UpJa(bool up) { return up ? "張られている" : "張られていない"; }
        private static string Same(bool same) { return same ? "同じ" : "違う"; }

        /// <summary>小数2桁まで（60 × 20/60 のような割り算の端数を丸める）。</summary>
        private static string N(float v)
        {
            return ((float)Math.Round(v, 2)).ToString("0.##", CultureInfo.InvariantCulture);
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_CapeShield
    {
        private static void Postfix(ObjectDB __instance)
        {
            try { CapeShield.Register(__instance, "ObjectDB.Awake"); }
            catch (Exception e) { Plugin.Log.LogError(CapeShield.Tag + "ObjectDB.Awake で失敗: " + e); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ObjectDB_CopyOtherDB_CapeShield
    {
        private static void Postfix(ObjectDB __instance)
        {
            try { CapeShield.Register(__instance, "ObjectDB.CopyOtherDB"); }
            catch (Exception e) { Plugin.Log.LogError(CapeShield.Tag + "ObjectDB.CopyOtherDB で失敗: " + e); }
        }
    }

    /// <summary>本人の端末で、肩の装備の変化を見て盾を張る。</summary>
    [HarmonyPatch(typeof(Player), "Update")]
    public static class Player_Update_CapeShield
    {
        private static void Postfix(Player __instance)
        {
            try { CapeShield.LocalUpdate(__instance); }
            catch (Exception e) { Plugin.Log.LogError(CapeShield.Tag + "Player.Update で失敗: " + e); }
        }
    }

    /// <summary>自己検査を、ワールドの読み込みが済んだ後に1回だけ走らせる。無効なら最初の1回で降りる。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_CapeShieldCheck
    {
        private static void Postfix()
        {
            CapeShieldCheck.OnSceneUpdate();
        }
    }
}
