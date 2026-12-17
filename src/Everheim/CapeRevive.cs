using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// マントの復活（節 `75_CapeRevive`・設計は docs/design/cape_effects.md §3-3・§3-4）。
    ///
    /// 強い版（持ち主: 不死鳥の炎羽 = FireGodSurturCape）
    ///   ・着けている間、全身の防御の合計 ×0.6。
    ///   ・体力が0になる一撃で、体力を最大まで戻し、エイトルの最大値を −50。そのときの最大値が50未満なら復活しない。
    ///   ・削った分は、食事を新しく食べたら全部戻る。本当に死んだときも戻る。
    /// 弱い版（持ち主: 戦乙女の羽衣 = jmcgoddess）
    ///   ・そのときのエイトルが100以上、かつクールタイム（20分）が明けているときだけ。体力を最大まで戻し、エイトルを全部使う。
    ///   ・防御の倍率は背負わない。
    /// どちらも、復活の直後は2秒だけダメージを受けない。
    ///
    /// 割り込み先（refs/post1.0_build25185596 を逆コンパイルして確認）:
    ///   Character::CheckDeath Void ()                         ← private。`!IsDead() &amp;&amp; GetHealth() &lt;= 0` なら OnDeath。この手前で体力を戻す
    ///   Character::RPC_Damage Void (Int64, HitData)           ← private。無敵の間は丸ごと飛ばす（よろめき・毒の付与も起きない）
    ///   Character::ApplyDamage Void (HitData, Boolean, Boolean, DamageModifier) ← 燃焼・毒の継続ダメージはここへ直接来る
    ///   Player::GetBodyArmor Single ()                        ← 胴・脚・頭・肩の GetArmor の合計に SEMan.ApplyArmorMods を掛けた値
    ///   Player::GetTotalFoodValue Void (Single&amp;, Single&amp;, Single&amp;) ← private。UpdateFood が毎秒これで最大値を決め直す
    ///   Player::EatFood Boolean (ItemData)                    ← 食べられたら true
    ///   Player::OnDeath Void ()                               ← 本当に死んだとき
    ///
    /// 🔴 死の割り込みはこのファイルの CheckDeath の Prefix 1つだけ（強い版と弱い版で別々に当てない）。
    /// 🔴 保存先は Player.m_customData（セーブに乗る。入り直しても削った量とクールタイムの残りは消えない）。
    ///    クールタイムは「残り秒数」で持ち、本人がゲームの中にいる間だけ1秒ずつ減らす（ログアウト中は減らない）。
    /// 🔴 EpicLoot との順番:
    ///    ・防御を足す効果（ModifyArmor）は ItemData.GetArmor の中で足される＝GetBodyArmor の合計に既に入っている。
    ///      こちらは GetBodyArmor の Postfix（Priority.Last）なので、EpicLoot の分も含めた合計に倍率が掛かる。
    ///    ・EpicLoot も GetTotalFoodValue に Postfix（Priority 0 のものを含む）を載せてエイトルを足す。
    ///      こちらは Priority.Last ＋ HarmonyAfter(EpicLoot) で、足し終わった合計から引く。
    /// </summary>
    internal static class CapeReviveConfig
    {
        public const string Section = "75_CapeRevive";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> StrongHolders;
        public static ConfigEntry<string> WeakHolders;
        public static ConfigEntry<float> StrongArmorMult;
        public static ConfigEntry<float> StrongEitrCost;
        public static ConfigEntry<float> WeakMinEitr;
        public static ConfigEntry<float> WeakCooldownMinutes;
        public static ConfigEntry<float> InvulnSeconds;
        public static ConfigEntry<bool> SelfCheck;
        public static ConfigEntry<bool> SelfCheckSabotage;

        internal static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true, "マントの復活（強い版・弱い版）と、強い版の防御の倍率。");
            StrongHolders = config.Bind(Section, "StrongHolders", "FireGodSurturCape",
                "強い版の持ち主（肩に着ける品の prefab 名・カンマ区切り）。既定は不死鳥の炎羽。");
            WeakHolders = config.Bind(Section, "WeakHolders", "jmcgoddess",
                "弱い版の持ち主（肩に着ける品の prefab 名・カンマ区切り）。既定は戦乙女の羽衣。");
            StrongArmorMult = config.Bind(Section, "StrongArmorMult", 0.6f,
                new ConfigDescription("強い版を着けている間、全身の防御の合計に掛ける倍率（0.6 = −40%）。",
                    new AcceptableValueRange<float>(0f, 1f)));
            StrongEitrCost = config.Bind(Section, "StrongEitrCost", 50f,
                new ConfigDescription("強い版が1回の復活で削るエイトルの最大値。そのときの最大値がこの値未満なら復活しない。",
                    new AcceptableValueRange<float>(1f, 1000f)));
            WeakMinEitr = config.Bind(Section, "WeakMinEitr", 100f,
                new ConfigDescription("弱い版が発動するのに要る、そのときのエイトル。発動したら全部使う。",
                    new AcceptableValueRange<float>(1f, 1000f)));
            WeakCooldownMinutes = config.Bind(Section, "WeakCooldownMinutes", 20f,
                new ConfigDescription("弱い版のクールタイム（分）。本人がゲームの中にいる間だけ減る。",
                    new AcceptableValueRange<float>(0f, 600f)));
            InvulnSeconds = config.Bind(Section, "InvulnSeconds", 2f,
                new ConfigDescription("復活の直後にダメージを受けない秒数（強い版・弱い版の両方）。",
                    new AcceptableValueRange<float>(0f, 30f)));
            SelfCheck = config.Bind(Section, "SelfCheck", false,
                "検証専用。専用サーバー（複製）でだけ走る。起動時に1回、復活の決まりを数えて `[CapeReviveCheck] PASS/FAIL/SKIP …` をログに出す。\n" +
                "🔴 実運用では false のままにする（クライアントでは true でも走らない）。");
            SelfCheckSabotage = config.Bind(Section, "SelfCheckSabotage", false,
                "検証専用。true のとき、自己検査の中でだけ「強い版が復活してもエイトルの最大値を削らない」ようにわざと壊す。\n" +
                "自己検査が FAIL を出せることを確かめるためのもの。実際のプレイの計算には効かない。");

            ServerConfig.Register("crOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("crStrong", () => StrongHolders.Value);
            ServerConfig.Register("crWeak", () => WeakHolders.Value);
            ServerConfig.Register("crArmor", () => Inv(StrongArmorMult.Value));
            ServerConfig.Register("crCost", () => Inv(StrongEitrCost.Value));
            ServerConfig.Register("crWeakMin", () => Inv(WeakMinEitr.Value));
            ServerConfig.Register("crWeakCd", () => Inv(WeakCooldownMinutes.Value));
            ServerConfig.Register("crInv", () => Inv(InvulnSeconds.Value));
        }

        public static bool On
        {
            get { return Enabled != null && ServerConfig.GetInt("crOn", Enabled.Value ? 1 : 0) == 1; }
        }

        public static string StrongRaw { get { return ServerConfig.GetString("crStrong", StrongHolders.Value); } }
        public static string WeakRaw { get { return ServerConfig.GetString("crWeak", WeakHolders.Value); } }

        /// <summary>サーバーの値があればそれを、無ければ手元の cfg を使った、いま効いている数字。</summary>
        public static CapeReviveRules Rules()
        {
            CapeReviveRules r;
            r.ArmorMult = ServerConfig.GetFloat("crArmor", StrongArmorMult.Value);
            r.StrongCost = ServerConfig.GetFloat("crCost", StrongEitrCost.Value);
            r.WeakMinEitr = ServerConfig.GetFloat("crWeakMin", WeakMinEitr.Value);
            r.WeakCooldown = ServerConfig.GetFloat("crWeakCd", WeakCooldownMinutes.Value) * 60f;
            r.InvulnSeconds = ServerConfig.GetFloat("crInv", InvulnSeconds.Value);
            return r;
        }

        private static string Inv(float v) { return v.ToString(CultureInfo.InvariantCulture); }
    }

    internal enum CapeReviveKind { None, Strong, Weak }

    internal struct CapeReviveRules
    {
        /// <summary>強い版: 防御の合計に掛ける倍率。</summary>
        public float ArmorMult;
        /// <summary>強い版: 1回で削るエイトルの最大値（＝発動に要る最大値）。</summary>
        public float StrongCost;
        /// <summary>弱い版: 発動に要る、そのときのエイトル。</summary>
        public float WeakMinEitr;
        /// <summary>弱い版: クールタイム（秒）。</summary>
        public float WeakCooldown;
        /// <summary>復活の直後にダメージを受けない秒数。</summary>
        public float InvulnSeconds;
    }

    internal struct CapeReviveResult
    {
        public CapeReviveKind Kind;
        /// <summary>復活の後の、そのときのエイトル（弱い版は 0。強い版は呼び出し側が新しい最大値で切り詰める）。</summary>
        public float Eitr;
        /// <summary>復活しなかった理由（復活したときは空）。</summary>
        public string Why;
    }

    /// <summary>
    /// 仕組みの核。Player にも Unity にも触らない（保存先の辞書と数字だけを受け取る）ので、
    /// 実際のプレイ（CapeRevive）と自己検査（CapeReviveCheck）が同じ関数を通る。
    /// </summary>
    internal static class CapeReviveCore
    {
        /// <summary>強い版が削ったエイトルの最大値の合計（Player.m_customData のキー）。</summary>
        public const string DebtKey = "evar.everheim.caperevive.debt";
        /// <summary>弱い版のクールタイムの残り秒数（Player.m_customData のキー）。</summary>
        public const string CooldownKey = "evar.everheim.caperevive.cd";

        public static float GetDebt(Dictionary<string, string> data) { return Read(data, DebtKey); }
        public static void SetDebt(Dictionary<string, string> data, float v) { Write(data, DebtKey, v); }
        public static float GetCooldown(Dictionary<string, string> data) { return Read(data, CooldownKey); }
        public static void SetCooldown(Dictionary<string, string> data, float v) { Write(data, CooldownKey, v); }

        /// <summary>クールタイムを sec 秒ぶん進める。明けたらキーごと消す。</summary>
        public static void TickCooldown(Dictionary<string, string> data, float sec)
        {
            if (data == null || sec <= 0f || !data.ContainsKey(CooldownKey)) return;
            SetCooldown(data, GetCooldown(data) - sec);
        }

        /// <summary>食事の合計から、削った量を引いたエイトルの最大値。</summary>
        public static float EffectiveMaxEitr(float foodTotal, float debt)
        {
            if (debt <= 0f) return foodTotal;
            return Mathf.Max(0f, foodTotal - debt);
        }

        /// <summary>全身の防御の合計。強い版を着けているときだけ倍率を掛ける。</summary>
        public static float Armor(float total, bool strongWorn, float mult)
        {
            return strongWorn ? total * mult : total;
        }

        /// <summary>復活の直後の無敵の間か。</summary>
        public static bool IsInvulnerable(float now, float until)
        {
            return until > 0f && now < until;
        }

        /// <summary>食事を新しく食べた。削った量を全部戻す。戻すものがあったら true。</summary>
        public static bool OnAte(Dictionary<string, string> data)
        {
            return data != null && data.Remove(DebtKey);
        }

        /// <summary>本当に死んだ。削った量を全部戻す（クールタイムは残す）。</summary>
        public static void OnDied(Dictionary<string, string> data)
        {
            if (data != null) data.Remove(DebtKey);
        }

        /// <summary>
        /// 体力が0になった瞬間の判定。復活するなら、払うもの（削った量・クールタイム）を data に書いてから結果を返す。
        /// maxEitr は「そのときのエイトルの最大値」（削った分を引いた後の値）、eitr は「そのときのエイトル」。
        /// sabotage は自己検査だけが true にする（強い版が最大値を削らなくなる＝形は復活するが代償が無い）。
        /// </summary>
        public static CapeReviveResult TryRevive(Dictionary<string, string> data, bool strong, bool weak,
            float maxEitr, float eitr, CapeReviveRules rules, bool sabotage)
        {
            CapeReviveResult res;
            res.Kind = CapeReviveKind.None;
            res.Eitr = eitr;
            res.Why = "";
            if (data == null) { res.Why = "保存先が無い"; return res; }

            if (strong)
            {
                if (maxEitr >= rules.StrongCost)
                {
                    if (!sabotage) SetDebt(data, GetDebt(data) + rules.StrongCost);
                    res.Kind = CapeReviveKind.Strong;
                    return res;
                }
                res.Why = "エイトルの最大値 " + Num(maxEitr) + " が " + Num(rules.StrongCost) + " 未満";
            }

            if (weak)
            {
                float left = GetCooldown(data);
                if (left > 0f)
                {
                    res.Why = "クールタイム中（残り " + Num(left) + " 秒）";
                    return res;
                }
                if (eitr < rules.WeakMinEitr)
                {
                    res.Why = "エイトル " + Num(eitr) + " が " + Num(rules.WeakMinEitr) + " 未満";
                    return res;
                }
                SetCooldown(data, rules.WeakCooldown);
                res.Kind = CapeReviveKind.Weak;
                res.Eitr = 0f;
                res.Why = "";
                return res;
            }
            return res;
        }

        private static float Read(Dictionary<string, string> data, string key)
        {
            string raw;
            float v;
            if (data == null || !data.TryGetValue(key, out raw)) return 0f;
            if (!float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return 0f;
            return v > 0f ? v : 0f;
        }

        private static void Write(Dictionary<string, string> data, string key, float v)
        {
            if (data == null) return;
            if (v <= 0f) data.Remove(key);
            else data[key] = v.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string Num(float v) { return v.ToString("0.##", CultureInfo.InvariantCulture); }
    }

    /// <summary>実際のプレイの側。Player から数字を集めて核へ渡し、結果を Player へ書き戻すだけ。</summary>
    internal static class CapeRevive
    {
        public const string Tag = "[Everheim/マントの復活] ";

        internal static readonly FieldInfo FShoulder = AccessTools.Field(typeof(Humanoid), "m_shoulderItem");
        internal static readonly FieldInfo FEitr = AccessTools.Field(typeof(Player), "m_eitr");
        internal static readonly MethodInfo MFoodValue = AccessTools.Method(typeof(Player), "GetTotalFoodValue");
        internal static readonly MethodInfo MSetMaxEitr = AccessTools.Method(typeof(Player), "SetMaxEitr");

        // 持ち主の表（cfg の文字列が変わったら作り直す。見に行くのは1秒に1回まで）
        private static string _strongRaw, _weakRaw;
        private static HashSet<string> _strong = new HashSet<string>();
        private static HashSet<string> _weak = new HashSet<string>();
        private static float _holdersCheckedAt = -100f;
        private static int _holdersVersion;

        // 着けている肩の品の判定の控え（Object.name は呼ぶたびに文字列を作るので、同じ品なら引き直さない）
        private static ItemDrop.ItemData _wornItem;
        private static CapeReviveKind _wornKind;
        private static int _wornVersion = -1;

        // 復活の直後の無敵（持ち主の端末でしか立たない＝1人ぶんで足りる）
        private static Player _invPlayer;
        private static float _invUntil;

        private static float _tickAcc;

        internal static HashSet<string> ParseHolders(string raw)
        {
            HashSet<string> set = new HashSet<string>();
            if (string.IsNullOrEmpty(raw)) return set;
            foreach (string part in raw.Split(','))
            {
                string n = part.Trim();
                if (n.Length > 0) set.Add(n);
            }
            return set;
        }

        private static void RefreshHolders()
        {
            float now = Time.realtimeSinceStartup;
            if (_strongRaw != null && now - _holdersCheckedAt < 1f) return;
            _holdersCheckedAt = now;
            string s = CapeReviveConfig.StrongRaw ?? "";
            string w = CapeReviveConfig.WeakRaw ?? "";
            if (s == _strongRaw && w == _weakRaw) return;
            _strongRaw = s;
            _weakRaw = w;
            _strong = ParseHolders(s);
            _weak = ParseHolders(w);
            _holdersVersion++;
        }

        /// <summary>いま肩に着けている品が、強い版・弱い版のどちらの持ち主か。</summary>
        internal static CapeReviveKind Worn(Player p)
        {
            if (p == null || FShoulder == null) return CapeReviveKind.None;
            ItemDrop.ItemData item = FShoulder.GetValue(p) as ItemDrop.ItemData;
            if (item == null) return CapeReviveKind.None;
            RefreshHolders();
            if (ReferenceEquals(item, _wornItem) && _wornVersion == _holdersVersion) return _wornKind;

            CapeReviveKind kind = CapeReviveKind.None;
            if (item.m_dropPrefab != null)
            {
                string n = item.m_dropPrefab.name;
                if (_strong.Contains(n)) kind = CapeReviveKind.Strong;
                else if (_weak.Contains(n)) kind = CapeReviveKind.Weak;
            }
            _wornItem = item;
            _wornKind = kind;
            _wornVersion = _holdersVersion;
            return kind;
        }

        /// <summary>Character.CheckDeath の手前。体力が0で、まだ死んでいないプレイヤーの持ち主の端末でだけ進む。</summary>
        internal static void BeforeCheckDeath(Character c)
        {
            Player p = c as Player;
            if ((object)p == null) return;
            if (p.GetHealth() > 0f || p.IsDead()) return;
            if (!CapeReviveConfig.On || !p.IsOwner() || p.m_customData == null) return;

            CapeReviveKind worn = Worn(p);
            if (worn == CapeReviveKind.None) return;

            CapeReviveRules rules = CapeReviveConfig.Rules();
            float maxEitr = p.GetMaxEitr();
            float eitr = p.GetEitr();
            CapeReviveResult res = CapeReviveCore.TryRevive(p.m_customData,
                worn == CapeReviveKind.Strong, worn == CapeReviveKind.Weak, maxEitr, eitr, rules, false);
            if (res.Kind == CapeReviveKind.None)
            {
                Plugin.Log.LogInfo(Tag + "復活しない（" + res.Why + "）。");
                return;
            }

            p.SetHealth(p.GetMaxHealth());
            if (res.Kind == CapeReviveKind.Strong)
            {
                RefreshMaxEitr(p);   // 食事の合計から引き直す（そのときのエイトルも新しい最大値で切り詰まる）
            }
            else if (FEitr != null)
            {
                FEitr.SetValue(p, res.Eitr);   // UseEitr はワールド修飾子の倍率が掛かるので使わない（全部使う、が崩れる）
            }
            _invPlayer = p;
            _invUntil = Time.time + rules.InvulnSeconds;

            if (res.Kind == CapeReviveKind.Strong)
            {
                p.Message(MessageHud.MessageType.Center,
                    "炎羽が燃え上がり、命をつないだ（エイトルの最大値 −" + ServerConfig.Num(rules.StrongCost) + "）");
                Plugin.Log.LogInfo(Tag + "強い版で復活: エイトルの最大値 " + ServerConfig.Num(maxEitr) + "→" + ServerConfig.Num(p.GetMaxEitr()) +
                                   "・削った合計 " + ServerConfig.Num(CapeReviveCore.GetDebt(p.m_customData)));
            }
            else
            {
                p.Message(MessageHud.MessageType.Center,
                    "羽衣が命をつないだ（次は " + ServerConfig.Num(rules.WeakCooldown / 60f) + " 分後）");
                Plugin.Log.LogInfo(Tag + "弱い版で復活: エイトル " + ServerConfig.Num(eitr) + "→" + ServerConfig.Num(p.GetEitr()) +
                                   "・クールタイム " + ServerConfig.Num(rules.WeakCooldown) + " 秒");
            }
        }

        /// <summary>復活の直後の無敵の間か（RPC_Damage と ApplyDamage の Prefix が見る）。</summary>
        internal static bool Shielded(Character c)
        {
            if ((object)_invPlayer == null) return false;
            if (!CapeReviveCore.IsInvulnerable(Time.time, _invUntil))
            {
                _invPlayer = null;
                return false;
            }
            return ReferenceEquals(c, _invPlayer);
        }

        /// <summary>Player.GetBodyArmor の結果に、強い版の倍率を掛ける。</summary>
        internal static float BodyArmor(Player p, float total)
        {
            if (!CapeReviveConfig.On) return total;
            if (Worn(p) != CapeReviveKind.Strong) return total;
            return CapeReviveCore.Armor(total, true, CapeReviveConfig.Rules().ArmorMult);
        }

        /// <summary>Player.GetTotalFoodValue の結果（食事の合計）から、削った量を引く。</summary>
        internal static float FoodEitr(Player p, float eitr)
        {
            if (p == null || p.m_customData == null || !p.m_customData.ContainsKey(CapeReviveCore.DebtKey)) return eitr;
            if (!CapeReviveConfig.On) return eitr;
            return CapeReviveCore.EffectiveMaxEitr(eitr, CapeReviveCore.GetDebt(p.m_customData));
        }

        internal static void AfterEat(Player p)
        {
            if (p == null || !CapeReviveCore.OnAte(p.m_customData)) return;
            RefreshMaxEitr(p);   // EatFood の中の UpdateFood は、削った量が残ったままの値で最大値を決めている
            Plugin.Log.LogInfo(Tag + "食事で、削ったエイトルの最大値が戻った（最大値 " + ServerConfig.Num(p.GetMaxEitr()) + "）。");
        }

        internal static void BeforeRealDeath(Player p)
        {
            if (p == null || !p.IsOwner()) return;
            CapeReviveCore.OnDied(p.m_customData);
            if (ReferenceEquals(p, _invPlayer)) _invPlayer = null;
        }

        /// <summary>本人のキャラクターの毎フレーム。クールタイムを1秒刻みで減らす。</summary>
        internal static void LocalUpdate(Player p, float dt)
        {
            _tickAcc += dt;
            if (_tickAcc < 1f) return;
            float whole = Mathf.Floor(_tickAcc);
            _tickAcc -= whole;
            CapeReviveCore.TickCooldown(p.m_customData, whole);
        }

        /// <summary>食事の合計（他 mod と、このファイルの引き算が載った後の値）でエイトルの最大値を決め直す。</summary>
        private static void RefreshMaxEitr(Player p)
        {
            if (MFoodValue == null || MSetMaxEitr == null) return;
            object[] args = { 0f, 0f, 0f };
            MFoodValue.Invoke(p, args);
            MSetMaxEitr.Invoke(p, new object[] { (float)args[2], false });
        }
    }

    // ------------------------------------------------------------------
    // 割り込み
    // ------------------------------------------------------------------

    [HarmonyPatch(typeof(Character), "CheckDeath")]
    public static class Character_CheckDeath_CapeRevive
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Character __instance)
        {
            try { CapeRevive.BeforeCheckDeath(__instance); }
            catch (Exception e) { FirstN.Log("caperevive_death", 3, CapeRevive.Tag + "死の割り込みで落ちた: " + e); }
        }
    }

    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    public static class Character_RpcDamage_CapeRevive
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Character __instance)
        {
            try { return !CapeRevive.Shielded(__instance); }
            catch (Exception e) { FirstN.Log("caperevive_rpc", 3, CapeRevive.Tag + "無敵の判定で落ちた（RPC_Damage）: " + e); }
            return true;
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.ApplyDamage))]
    public static class Character_ApplyDamage_CapeRevive
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(Character __instance)
        {
            try { return !CapeRevive.Shielded(__instance); }
            catch (Exception e) { FirstN.Log("caperevive_apply", 3, CapeRevive.Tag + "無敵の判定で落ちた（ApplyDamage）: " + e); }
            return true;
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.GetBodyArmor))]
    public static class Player_GetBodyArmor_CapeRevive
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Player __instance, ref float __result)
        {
            try { __result = CapeRevive.BodyArmor(__instance, __result); }
            catch (Exception e) { FirstN.Log("caperevive_armor", 3, CapeRevive.Tag + "防御の倍率で落ちた: " + e); }
        }
    }

    [HarmonyPatch(typeof(Player), "GetTotalFoodValue")]
    public static class Player_GetTotalFoodValue_CapeRevive
    {
        [HarmonyPriority(Priority.Last)]
        [HarmonyAfter("randyknapp.mods.epicloot")]
        private static void Postfix(Player __instance, ref float eitr)
        {
            try { eitr = CapeRevive.FoodEitr(__instance, eitr); }
            catch (Exception e) { FirstN.Log("caperevive_food", 3, CapeRevive.Tag + "エイトルの最大値の引き算で落ちた: " + e); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.EatFood))]
    public static class Player_EatFood_CapeRevive
    {
        private static void Postfix(Player __instance, bool __result)
        {
            if (!__result) return;
            try { CapeRevive.AfterEat(__instance); }
            catch (Exception e) { FirstN.Log("caperevive_eat", 3, CapeRevive.Tag + "食事の後の戻しで落ちた: " + e); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnDeath))]
    public static class Player_OnDeath_CapeRevive
    {
        private static void Prefix(Player __instance)
        {
            try { CapeRevive.BeforeRealDeath(__instance); }
            catch (Exception e) { FirstN.Log("caperevive_ondeath", 3, CapeRevive.Tag + "死んだときの戻しで落ちた: " + e); }
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class Player_Update_CapeRevive
    {
        private static void Postfix(Player __instance)
        {
            try
            {
                if (__instance != Player.m_localPlayer) return;
                CapeRevive.LocalUpdate(__instance, Time.deltaTime);
            }
            catch (Exception e) { FirstN.Log("caperevive_upd", 3, CapeRevive.Tag + "クールタイムの更新で落ちた: " + e); }
        }
    }

    // ------------------------------------------------------------------
    // 自己検査（検証専用・複製の専用サーバーの中で1回だけ走る）
    // ------------------------------------------------------------------

    /// <summary>
    /// 専用サーバーにプレイヤーは居ないので、核（CapeReviveCore）を「体力・食事のエイトル・保存先の辞書」を持つ作り物の1人に当てて数える。
    /// 実際のプレイと違うのは、数字を Player から集めて書き戻す部分（CapeRevive）だけ。
    /// ObjectDB にある持ち主の品と、割り込みが載っているかは、実物を読み戻して確かめる。
    /// </summary>
    internal static class CapeReviveCheck
    {
        public const string Tag = "[CapeReviveCheck] ";
        private const float StartDelay = 2f;

        private static bool _done;
        private static float _readyAt = -1f;
        private static int _pass, _fail;

        private sealed class Sim
        {
            public readonly Dictionary<string, string> Data = new Dictionary<string, string>();
            public float MaxHealth = 300f;
            public float Health = 300f;
            public float FoodEitr;
            public float Eitr;
            public bool Strong, Weak;
            public float InvUntil;
            public bool Dead;

            public float MaxEitr { get { return CapeReviveCore.EffectiveMaxEitr(FoodEitr, CapeReviveCore.GetDebt(Data)); } }

            /// <summary>体力を全部持っていく一撃。無敵の間は受けない。</summary>
            public void LethalHit(float now)
            {
                if (Dead || CapeReviveCore.IsInvulnerable(now, InvUntil)) return;
                Health = 0f;
            }

            /// <summary>CheckDeath の手前と同じ手順（判定 → 体力を最大へ → エイトル → 無敵）。復活しなければ死ぬ。</summary>
            public CapeReviveKind CheckDeath(float now, CapeReviveRules rules, bool sabotage)
            {
                if (Dead || Health > 0f) return CapeReviveKind.None;
                CapeReviveResult res = CapeReviveCore.TryRevive(Data, Strong, Weak, MaxEitr, Eitr, rules, sabotage);
                if (res.Kind == CapeReviveKind.None)
                {
                    Dead = true;
                    CapeReviveCore.OnDied(Data);
                    return CapeReviveKind.None;
                }
                Health = MaxHealth;
                Eitr = res.Kind == CapeReviveKind.Weak ? res.Eitr : Mathf.Min(Eitr, MaxEitr);
                InvUntil = now + rules.InvulnSeconds;
                return res.Kind;
            }

            public void Eat()
            {
                CapeReviveCore.OnAte(Data);
            }
        }

        /// <summary>1条件ぶんの期待と実測を集める。</summary>
        private sealed class Cond
        {
            private readonly List<string> _all = new List<string>();
            private readonly List<string> _badWant = new List<string>();
            private readonly List<string> _badGot = new List<string>();

            public void Eq(string what, float want, float got)
            {
                Add(what, Mathf.Abs(want - got) < 0.01f, N(want), N(got));
            }

            public void Is(string what, string want, string got)
            {
                Add(what, want == got, want, got);
            }

            public void True(string what, bool ok, string want, string got)
            {
                Add(what, ok, want, got);
            }

            private void Add(string what, bool ok, string want, string got)
            {
                _all.Add(what + "=" + got);
                if (ok) return;
                _badWant.Add(what + "=" + want);
                _badGot.Add(what + "=" + got);
            }

            public bool Ok { get { return _badWant.Count == 0; } }
            public string All { get { return string.Join("・", _all); } }
            public string Want { get { return string.Join("・", _badWant); } }
            public string Got { get { return string.Join("・", _badGot); } }
        }

        public static void OnSceneUpdate()
        {
            if (_done) return;
            try
            {
                if (CapeReviveConfig.SelfCheck == null || !CapeReviveConfig.SelfCheck.Value) { _done = true; return; }
                if (ZNet.instance == null) return;
                if (!ZNet.instance.IsDedicated()) { _done = true; return; }
                if (ObjectDB.instance == null || ZNetScene.instance == null) return;

                float real = Time.realtimeSinceStartup;
                if (_readyAt < 0f) { _readyAt = real; return; }
                if (real - _readyAt < StartDelay) return;

                _done = true;   // 走らせる前に進める（途中で落ちても2回目は走らない）
                RunAll();
            }
            catch (Exception e)
            {
                _done = true;
                _fail++;
                Plugin.Log.LogWarning(Tag + "FAIL 検査の枠組み: 期待=最後まで走る 実測=" + e.GetType().Name + " " + e.Message);
                Plugin.Log.LogWarning(Tag + "done pass=" + _pass + " fail=" + _fail);
            }
        }

        private static void RunAll()
        {
            CapeReviveRules r = CapeReviveConfig.Rules();
            bool sabotage = CapeReviveConfig.SelfCheckSabotage != null && CapeReviveConfig.SelfCheckSabotage.Value;
            if (sabotage) Plugin.Log.LogWarning(Tag + "SelfCheckSabotage = true（強い版が最大値を削らないように、検査の中でだけ壊している）");

            Run("設定の実効値", delegate { return Settings(r); });
            Run("強_致死の一撃で体力が最大になりエイトルの最大値を払う", delegate { return StrongRevive(r, sabotage); });
            Run("強_エイトルの最大値が足りなければ死ぬ", delegate { return StrongTooLow(r, sabotage); });
            Run("強_食事を食べ直すと削った量が0に戻る", delegate { return StrongEat(r, sabotage); });
            Run("強_着けている間は防御の合計に倍率", delegate { return StrongArmor(r); });
            Run("弱_復活してエイトルが0になりクールタイムが始まる", delegate { return WeakRevive(r, sabotage); });
            Run("弱_エイトルが足りなければ死ぬ", delegate { return WeakTooLow(r, sabotage); });
            Run("弱_クールタイム中は死ぬ", delegate { return WeakCooldown(r, sabotage); });
            Run("両方_復活の直後はダメージを受けない", delegate { return Invulnerable(r, sabotage); });
            Run("実データ_持ち主の品がObjectDBにある", delegate { return Holders(); });
            Run("実データ_割り込みが載っている", delegate { return Patches(); });

            string line = Tag + "done pass=" + _pass + " fail=" + _fail;
            if (_fail == 0) Plugin.Log.LogInfo(line);
            else Plugin.Log.LogWarning(line);
        }

        private static void Run(string name, Func<Cond> body)
        {
            Cond c;
            try { c = body(); }
            catch (Exception e)
            {
                _fail++;
                Plugin.Log.LogWarning(Tag + "FAIL " + name + ": 期待=最後まで走る 実測=" + e.GetType().Name + " " + e.Message);
                return;
            }
            if (c == null) return;   // SKIP は body の中で出している
            if (c.Ok)
            {
                _pass++;
                Plugin.Log.LogInfo(Tag + "PASS " + name + ": " + c.All);
            }
            else
            {
                _fail++;
                Plugin.Log.LogWarning(Tag + "FAIL " + name + ": 期待=" + c.Want + " 実測=" + c.Got);
            }
        }

        private static void Skip(string name, string why)
        {
            Plugin.Log.LogWarning(Tag + "SKIP " + name + ": " + why);
        }

        // ---- 条件 ----

        /// <summary>決まった数字（0.6・50・100・20分・2秒）と持ち主が、いま効いている設定と同じか。</summary>
        private static Cond Settings(CapeReviveRules r)
        {
            Cond c = new Cond();
            c.Eq("防御の倍率", 0.6f, r.ArmorMult);
            c.Eq("強の代償", 50f, r.StrongCost);
            c.Eq("弱に要るエイトル", 100f, r.WeakMinEitr);
            c.Eq("弱のクールタイム秒", 1200f, r.WeakCooldown);
            c.Eq("無敵の秒", 2f, r.InvulnSeconds);
            c.True("有効", CapeReviveConfig.On, "有効", CapeReviveConfig.On ? "有効" : "無効");
            HashSet<string> strong = CapeRevive.ParseHolders(CapeReviveConfig.StrongRaw);
            HashSet<string> weak = CapeRevive.ParseHolders(CapeReviveConfig.WeakRaw);
            c.True("強の持ち主", strong.Contains("FireGodSurturCape"), "FireGodSurturCape を含む", string.Join(",", strong));
            c.True("弱の持ち主", weak.Contains("jmcgoddess"), "jmcgoddess を含む", string.Join(",", weak));
            return c;
        }

        private static Sim NewStrong(CapeReviveRules r)
        {
            Sim s = new Sim();
            s.Strong = true;
            s.FoodEitr = r.StrongCost * 2f + 20f;   // 既定なら 120（2回は払えて、3回目は払えない）
            s.Eitr = s.FoodEitr;
            return s;
        }

        private static Sim NewWeak(CapeReviveRules r)
        {
            Sim s = new Sim();
            s.Weak = true;
            s.FoodEitr = r.WeakMinEitr + 50f;       // 既定なら 150
            s.Eitr = r.WeakMinEitr;
            return s;
        }

        private static Cond StrongRevive(CapeReviveRules r, bool sabotage)
        {
            Cond c = new Cond();
            Sim s = NewStrong(r);
            float before = s.MaxEitr;
            s.LethalHit(100f);
            c.Eq("一撃の後の体力", 0f, s.Health);
            CapeReviveKind k = s.CheckDeath(100f, r, sabotage);
            c.Is("復活", "Strong", k.ToString());
            c.Eq("体力", s.MaxHealth, s.Health);
            c.Eq("エイトルの最大値（" + N(before) + "→）", before - r.StrongCost, s.MaxEitr);
            c.Eq("削った量", r.StrongCost, CapeReviveCore.GetDebt(s.Data));
            c.True("そのときのエイトル", s.Eitr <= s.MaxEitr + 0.01f, "最大値以下", N(s.Eitr));
            c.Eq("クールタイム", 0f, CapeReviveCore.GetCooldown(s.Data));
            return c;
        }

        private static Cond StrongTooLow(CapeReviveRules r, bool sabotage)
        {
            Cond c = new Cond();
            // 続けて3回。食事のエイトルが 代償×2＋20 なので、3回目は最大値が代償に届かない
            Sim s = NewStrong(r);
            float t = 100f;
            string[] want = { "Strong", "Strong", "None" };
            for (int i = 0; i < 3; i++)
            {
                s.LethalHit(t);
                CapeReviveKind k = s.CheckDeath(t, r, sabotage);
                c.Is((i + 1) + "回目", want[i], k.ToString());
                t += r.InvulnSeconds + 1f;
            }
            c.True("3回目の後", s.Dead && s.Health <= 0f, "死んでいる・体力0", (s.Dead ? "死んでいる" : "生きている") + "・体力" + N(s.Health));
            c.Eq("本当に死んだ後の削った量", 0f, CapeReviveCore.GetDebt(s.Data));

            // 境目（最大値が代償ちょうどなら復活、少しでも足りなければ死ぬ）
            Sim lo = NewStrong(r);
            lo.FoodEitr = r.StrongCost - 0.5f;
            lo.LethalHit(100f);
            c.Is("最大値が代償−0.5", "None", lo.CheckDeath(100f, r, sabotage).ToString());
            Sim eq = NewStrong(r);
            eq.FoodEitr = r.StrongCost;
            eq.LethalHit(100f);
            c.Is("最大値が代償ちょうど", "Strong", eq.CheckDeath(100f, r, sabotage).ToString());
            return c;
        }

        private static Cond StrongEat(CapeReviveRules r, bool sabotage)
        {
            Cond c = new Cond();
            Sim s = NewStrong(r);
            float full = s.MaxEitr;
            float t = 100f;
            for (int i = 0; i < 2; i++)
            {
                s.LethalHit(t);
                s.CheckDeath(t, r, sabotage);
                t += r.InvulnSeconds + 1f;
            }
            c.Eq("食べる前の削った量", r.StrongCost * 2f, CapeReviveCore.GetDebt(s.Data));
            c.Eq("食べる前の最大値", full - r.StrongCost * 2f, s.MaxEitr);
            s.Eat();
            c.Eq("食べた後の削った量", 0f, CapeReviveCore.GetDebt(s.Data));
            c.Eq("食べた後の最大値", full, s.MaxEitr);
            c.True("保存先のキー", !s.Data.ContainsKey(CapeReviveCore.DebtKey), "消えている", s.Data.ContainsKey(CapeReviveCore.DebtKey) ? "残っている" : "消えている");
            return c;
        }

        private static Cond StrongArmor(CapeReviveRules r)
        {
            Cond c = new Cond();
            c.Eq("強を着けた防御100", 100f * r.ArmorMult, CapeReviveCore.Armor(100f, true, r.ArmorMult));
            c.Eq("強を着けた防御37", 37f * r.ArmorMult, CapeReviveCore.Armor(37f, true, r.ArmorMult));
            c.Eq("着けていない防御100", 100f, CapeReviveCore.Armor(100f, false, r.ArmorMult));
            return c;
        }

        private static Cond WeakRevive(CapeReviveRules r, bool sabotage)
        {
            Cond c = new Cond();
            Sim s = NewWeak(r);
            float maxBefore = s.MaxEitr;
            s.LethalHit(100f);
            CapeReviveKind k = s.CheckDeath(100f, r, sabotage);
            c.Is("復活", "Weak", k.ToString());
            c.Eq("体力", s.MaxHealth, s.Health);
            c.Eq("エイトル（" + N(r.WeakMinEitr) + "→）", 0f, s.Eitr);
            c.Eq("クールタイム秒", r.WeakCooldown, CapeReviveCore.GetCooldown(s.Data));
            c.Eq("エイトルの最大値", maxBefore, s.MaxEitr);
            c.Eq("削った量", 0f, CapeReviveCore.GetDebt(s.Data));
            c.Eq("弱を着けた防御100", 100f, CapeReviveCore.Armor(100f, s.Strong, r.ArmorMult));
            return c;
        }

        private static Cond WeakTooLow(CapeReviveRules r, bool sabotage)
        {
            Cond c = new Cond();
            Sim s = NewWeak(r);
            s.Eitr = r.WeakMinEitr - 0.5f;
            s.LethalHit(100f);
            c.Is("エイトルが必要量−0.5", "None", s.CheckDeath(100f, r, sabotage).ToString());
            c.True("その後", s.Dead, "死んでいる", s.Dead ? "死んでいる" : "生きている");
            c.Eq("クールタイム", 0f, CapeReviveCore.GetCooldown(s.Data));
            return c;
        }

        private static Cond WeakCooldown(CapeReviveRules r, bool sabotage)
        {
            Cond c = new Cond();
            if (r.WeakCooldown < 2f)
            {
                Skip("弱_クールタイム中は死ぬ", "クールタイムが " + N(r.WeakCooldown) + " 秒（2秒未満）で、途中の時点を作れない");
                return null;
            }
            // 1回目で復活 → エイトルを満たし直して、クールタイムの残り1秒で2回目 → 死ぬ
            Sim a = NewWeak(r);
            a.LethalHit(100f);
            a.CheckDeath(100f, r, sabotage);
            a.Eitr = a.FoodEitr;
            CapeReviveCore.TickCooldown(a.Data, r.WeakCooldown - 1f);
            c.Eq("残り秒", 1f, CapeReviveCore.GetCooldown(a.Data));
            a.LethalHit(100f + r.WeakCooldown - 1f);
            c.Is("残り1秒で2回目", "None", a.CheckDeath(100f + r.WeakCooldown - 1f, r, sabotage).ToString());
            c.True("その後", a.Dead, "死んでいる", a.Dead ? "死んでいる" : "生きている");
            c.Eq("死んだ後の残り秒（死では戻らない）", 1f, CapeReviveCore.GetCooldown(a.Data));

            // 明けたら、また復活する
            Sim b = NewWeak(r);
            b.LethalHit(100f);
            b.CheckDeath(100f, r, sabotage);
            b.Eitr = b.FoodEitr;
            CapeReviveCore.TickCooldown(b.Data, r.WeakCooldown);
            c.True("明けた後の保存先のキー", !b.Data.ContainsKey(CapeReviveCore.CooldownKey), "消えている",
                b.Data.ContainsKey(CapeReviveCore.CooldownKey) ? "残っている" : "消えている");
            b.LethalHit(100f + r.WeakCooldown);
            c.Is("明けてから2回目", "Weak", b.CheckDeath(100f + r.WeakCooldown, r, sabotage).ToString());
            return c;
        }

        private static Cond Invulnerable(CapeReviveRules r, bool sabotage)
        {
            Cond c = new Cond();
            if (r.InvulnSeconds <= 0.02f)
            {
                Skip("両方_復活の直後はダメージを受けない", "無敵の秒数が " + N(r.InvulnSeconds) + " で、途中の時点を作れない");
                return null;
            }
            Sim[] sims = { NewStrong(r), NewWeak(r) };
            string[] label = { "強", "弱" };
            for (int i = 0; i < sims.Length; i++)
            {
                Sim s = sims[i];
                s.LethalHit(100f);
                s.CheckDeath(100f, r, sabotage);
                s.LethalHit(100f + r.InvulnSeconds - 0.01f);
                c.Eq(label[i] + "・無敵が切れる直前の一撃の後の体力", s.MaxHealth, s.Health);
                s.LethalHit(100f + r.InvulnSeconds);
                c.Eq(label[i] + "・無敵が切れた時点の一撃の後の体力", 0f, s.Health);
            }
            return c;
        }

        /// <summary>持ち主の品が ObjectDB にあり、肩に着ける品か。いまの防御と、着けたときの効果も読み戻して書く（効果の値は判定しない）。</summary>
        private static Cond Holders()
        {
            Cond c = new Cond();
            HashSet<string> strong = CapeRevive.ParseHolders(CapeReviveConfig.StrongRaw);
            HashSet<string> weak = CapeRevive.ParseHolders(CapeReviveConfig.WeakRaw);
            c.True("強の持ち主の数", strong.Count > 0, "1以上", strong.Count.ToString());
            c.True("弱の持ち主の数", weak.Count > 0, "1以上", weak.Count.ToString());
            foreach (string n in strong) Holder(c, n, "強");
            foreach (string n in weak) Holder(c, n, "弱");
            return c;
        }

        private static void Holder(Cond c, string prefabName, string label)
        {
            string what = prefabName + "（" + label + "）";
            GameObject go = ObjectDB.instance.GetItemPrefab(prefabName);
            ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
            if (drop == null || drop.m_itemData == null || drop.m_itemData.m_shared == null)
            {
                c.True(what, false, "ObjectDB にある", "無い");
                return;
            }
            ItemDrop.ItemData.SharedData sh = drop.m_itemData.m_shared;
            string got = sh.m_itemType + " 防御" + N(sh.m_armor) + "+" + N(sh.m_armorPerLevel) + "/Lv";
            StatusEffect se = sh.m_equipStatusEffect;
            if (se != null)
            {
                got += " 効果 " + se.name;
                SE_Stats st = se as SE_Stats;
                if (st != null)
                    got += "[体力回復x" + N(st.m_healthRegenMultiplier) + " 落下" + N(st.m_fallDamageModifier) + "]";
            }
            c.True(what, sh.m_itemType == ItemDrop.ItemData.ItemType.Shoulder, "Shoulder", got);
        }

        /// <summary>割り込みが実際に載っているか（Harmony の記録を読む）。</summary>
        private static Cond Patches()
        {
            Cond c = new Cond();
            c.True("Humanoid.m_shoulderItem", CapeRevive.FShoulder != null, "見つかる", CapeRevive.FShoulder != null ? "見つかる" : "無い");
            c.True("Player.m_eitr", CapeRevive.FEitr != null, "見つかる", CapeRevive.FEitr != null ? "見つかる" : "無い");
            c.True("Player.SetMaxEitr", CapeRevive.MSetMaxEitr != null, "見つかる", CapeRevive.MSetMaxEitr != null ? "見つかる" : "無い");
            Patched(c, AccessTools.Method(typeof(Character), "CheckDeath"), typeof(Character_CheckDeath_CapeRevive), true, "Character.CheckDeath");
            Patched(c, AccessTools.Method(typeof(Character), "RPC_Damage"), typeof(Character_RpcDamage_CapeRevive), true, "Character.RPC_Damage");
            Patched(c, AccessTools.Method(typeof(Character), "ApplyDamage"), typeof(Character_ApplyDamage_CapeRevive), true, "Character.ApplyDamage");
            Patched(c, AccessTools.Method(typeof(Player), "GetBodyArmor"), typeof(Player_GetBodyArmor_CapeRevive), false, "Player.GetBodyArmor");
            Patched(c, CapeRevive.MFoodValue, typeof(Player_GetTotalFoodValue_CapeRevive), false, "Player.GetTotalFoodValue");
            Patched(c, AccessTools.Method(typeof(Player), "EatFood"), typeof(Player_EatFood_CapeRevive), false, "Player.EatFood");
            Patched(c, AccessTools.Method(typeof(Player), "OnDeath"), typeof(Player_OnDeath_CapeRevive), true, "Player.OnDeath");
            Patched(c, AccessTools.Method(typeof(Player), "Update"), typeof(Player_Update_CapeRevive), false, "Player.Update");
            return c;
        }

        private static void Patched(Cond c, MethodBase target, Type patchClass, bool prefix, string what)
        {
            if (target == null)
            {
                c.True(what, false, "載っている", "対象のメソッドが無い");
                return;
            }
            bool found = false;
            Patches info = Harmony.GetPatchInfo(target);
            if (info != null)
            {
                foreach (Patch p in prefix ? info.Prefixes : info.Postfixes)
                    if (p.PatchMethod != null && p.PatchMethod.DeclaringType == patchClass) { found = true; break; }
            }
            c.True(what, found, "載っている", found ? "載っている" : "載っていない");
        }

        private static string N(float v) { return v.ToString("0.##", CultureInfo.InvariantCulture); }
    }

    /// <summary>ワールドの読み込みが済んだ後に1回だけ走らせる。無効なら最初の1回で降りる。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_CapeReviveCheck
    {
        private static void Postfix()
        {
            CapeReviveCheck.OnSceneUpdate();
        }
    }
}
