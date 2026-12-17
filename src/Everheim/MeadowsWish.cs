using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;

namespace Everheim
{
    /// <summary>
    /// 草原の願望（110_MeadowsWish・docs/design/early_game_boon.md・meadows_design.md §1 施策1・[V-028]・[V-029]・[V-172]）。
    ///
    /// ワールドに入ると「自身の願望を問いかける」画面が出て、耐え／狩り／運び から1つ選ぶ。
    /// 選んだ効果は、その人が最初にボスを自分の手で倒すまで続き、倒した瞬間に消える。選び直しはできない。
    ///
    /// 🔴 「自分の手で倒した」は <c>Game.RPC_RegisterKill</c>（bossNumber &gt; 0）で拾う。バニラはボスを殴った人
    ///    （ボスの ZDO の attackers に名前が載った人）の端末にだけこれを送る（<c>Character.OnDeath</c>・逆コンパイルで確認）。
    ///    エイクシュルを倒さずに先へ進んだ人は、その人が次に倒したボスで消える（[V-172] 作者の追加）。
    /// 🔴 記録は <c>Player.m_customData</c>（キャラクターのセーブ）に、ワールドの UID ごとに持つ。新しいワールドではまた選べる。
    ///    UID はクライアントもサーバーから受け取っている（<c>ZNet.RPC_PeerInfo</c>）。
    /// 🔴 ワールドにもうボス撃破の印（defeated_*）があるなら、まだ選んでいない人には聞かない（OfferAfterFirstBoss = false の既定）。
    ///    Everheim より前から進んでいたワールドへ入れたとき、古参の全員に願望が配られ、もうボスを倒さない人には消えずに残るのを防ぐ。
    ///    個人の印（Player の uniques の defeated_*）は、ボスを受け持っていた端末の1人にしか付かない（<c>Character.OnDeath</c>）ので使わない。
    /// 🔴 3択の画面は UnifiedPopup の YesNo に真ん中のボタンを足して作る（3ボタンを出す公開 API は無い）。
    ///    ボタンと文字の型（UnityEngine.UI / TMPro）は参照に入れていないので反射で触る。
    ///    反射の当たり先が見つからないとき・UseThreeButtons = false のときは、1つずつ見せる形（2ボタン）に落とす。
    /// 🔴 走るときのスタミナは <c>m_runStaminaDrainModifier</c>。<c>m_runStaminaUseModifier</c> は説明文にしか使われない
    ///    （<c>SE_Stats.GetTooltipString</c> と <c>Player.CheckRun</c>・逆コンパイルで確認）。
    /// </summary>
    internal static class MeadowsWishConfig
    {
        public const string Section = "110_MeadowsWish";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> UseThreeButtons;
        public static ConfigEntry<bool> OfferAfterFirstBoss;
        public static ConfigEntry<float> AskDelaySeconds;
        public static ConfigEntry<float> EndureStaminaRegen;
        public static ConfigEntry<float> EndureHealthRegen;
        public static ConfigEntry<float> EndureRunStaminaCut;
        public static ConfigEntry<float> HuntNoiseCut;
        public static ConfigEntry<float> HuntStealthCut;
        public static ConfigEntry<float> HuntSneakStaminaCut;
        public static ConfigEntry<float> CarryWeight;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "草原の願望。ワールドに入ると 耐え／狩り／運び から1つ選び、その人が最初にボスを自分の手で倒すまで効く。false なら画面も効果も出さない（記録は消さない）。");
            UseThreeButtons = config.Bind(Section, "UseThreeButtons", true,
                "true なら1枚の画面に3つのボタンを並べる。false なら1つずつ見せて「これを願う／ほかを見る」で選ぶ（ボタンの並びが崩れるとき用）。");
            OfferAfterFirstBoss = config.Bind(Section, "OfferAfterFirstBoss", false,
                "ワールドでもうボスが倒されているとき（ワールドに defeated_ で始まる印があるとき）、まだ選んでいない人にも選択画面を出すか。\n" +
                "false（既定）なら出さない。🔴 Everheim より前から進んでいたワールドに入れると、古参が全員「まだ選んでいない」扱いになり、\n" +
                "  もうボスを倒さない人には願望が消えずに残る。それを防ぐ。新しいワールドで、遅れて来た友人にも出したいときだけ true にする。");
            AskDelaySeconds = config.Bind(Section, "AskDelaySeconds", 4f,
                "ワールドに出てから選択画面を出すまでの秒数（ヴァルキリーの到着・ロードの後）。");
            EndureStaminaRegen = config.Bind(Section, "EndureStaminaRegen", 1.5f,
                "耐え: スタミナの回復の倍率（1.5 = +50%。バニラの休息・蜂蜜酒と足し算で重なる）。");
            EndureHealthRegen = config.Bind(Section, "EndureHealthRegen", 1.5f,
                "耐え: 体力の回復の倍率（1.5 = +50%）。");
            EndureRunStaminaCut = config.Bind(Section, "EndureRunStaminaCut", 0.25f,
                "耐え: 走るときに減るスタミナを何割減らすか（0.25 = 4分の3になる）。");
            HuntNoiseCut = config.Bind(Section, "HuntNoiseCut", 0.5f,
                "狩り: 立てる音（足音・攻撃・被弾）の届く距離を何割減らすか（0.5 = 半分）。");
            HuntStealthCut = config.Bind(Section, "HuntStealthCut", 0.3f,
                "狩り: しゃがんでいるときの見つかりやすさを何割減らすか（0.3 = 7割になる）。");
            HuntSneakStaminaCut = config.Bind(Section, "HuntSneakStaminaCut", 0.5f,
                "狩り: しゃがみ歩きで減るスタミナを何割減らすか（0.5 = 半分）。");
            CarryWeight = config.Bind(Section, "CarryWeight", 100f,
                "運び: 重量の上限に足す量（バニラの素の上限は 300。メギンギョルズは +150）。");

            ServerConfig.Register("mdwOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("mdwLate", () => OfferAfterFirstBoss.Value ? "1" : "0");
            ServerConfig.Register("mdwEsr", () => ServerConfig.Num(EndureStaminaRegen.Value));
            ServerConfig.Register("mdwEhr", () => ServerConfig.Num(EndureHealthRegen.Value));
            ServerConfig.Register("mdwErs", () => ServerConfig.Num(EndureRunStaminaCut.Value));
            ServerConfig.Register("mdwHn", () => ServerConfig.Num(HuntNoiseCut.Value));
            ServerConfig.Register("mdwHs", () => ServerConfig.Num(HuntStealthCut.Value));
            ServerConfig.Register("mdwHss", () => ServerConfig.Num(HuntSneakStaminaCut.Value));
            ServerConfig.Register("mdwCw", () => ServerConfig.Num(CarryWeight.Value));
        }

        public static bool IsOn() => ServerConfig.GetString("mdwOn", Enabled.Value ? "1" : "0") == "1";
        public static bool OfferLate => ServerConfig.GetString("mdwLate", OfferAfterFirstBoss.Value ? "1" : "0") == "1";
        public static float EndureSr => ServerConfig.GetFloat("mdwEsr", EndureStaminaRegen.Value);
        public static float EndureHr => ServerConfig.GetFloat("mdwEhr", EndureHealthRegen.Value);
        public static float EndureRun => Mathf.Clamp01(ServerConfig.GetFloat("mdwErs", EndureRunStaminaCut.Value));
        public static float HuntNoise => Mathf.Clamp01(ServerConfig.GetFloat("mdwHn", HuntNoiseCut.Value));
        public static float HuntStealth => Mathf.Clamp01(ServerConfig.GetFloat("mdwHs", HuntStealthCut.Value));
        public static float HuntSneak => Mathf.Clamp01(ServerConfig.GetFloat("mdwHss", HuntSneakStaminaCut.Value));
        public static float Carry => ServerConfig.GetFloat("mdwCw", CarryWeight.Value);
    }

    internal enum MeadowsWishKind { None = 0, Endure = 1, Hunt = 2, Carry = 3 }

    /// <summary>YesNo に真ん中のボタンと文言の差し替えを足したもの。<c>CenterCallback</c> が null なら2択のまま文言だけ替える。</summary>
    internal sealed class MeadowsWishPopup : YesNoPopup
    {
        public readonly PopupButtonCallback CenterCallback;
        public readonly string LeftLabel;
        public readonly string CenterLabel;
        public readonly string RightLabel;
        /// <summary>3ボタンの選択画面のとき、見た目の左・真ん中・右のボタンが表す願い（カーソルを合わせたときの本文に使う）。</summary>
        public MeadowsWishKind[] Kinds;

        public MeadowsWishPopup(string header, string text,
            PopupButtonCallback left, PopupButtonCallback center, PopupButtonCallback right,
            string leftLabel, string centerLabel, string rightLabel)
            : base(header, text, right, left, false, true)
        {
            CenterCallback = center;
            LeftLabel = leftLabel;
            CenterLabel = centerLabel;
            RightLabel = rightLabel;
        }
    }

    internal static class MeadowsWish
    {
        internal const string Tag = "[MeadowsWish]";
        internal const string KeyPrefix = "everheim_meadows_wish_";
        private const string SpentPrefix = "spent_";
        internal const string Header = "自身の願望を問いかける";

        private static readonly string[] Ids = { "", "endure", "hunt", "carry" };
        internal static readonly string[] Labels = { "", "耐え", "狩り", "運び" };
        private static readonly string[] SeNames = { "", "EvMeadowsWish_Endure", "EvMeadowsWish_Hunt", "EvMeadowsWish_Carry" };
        private static readonly string[] IconItems = { "", "MeadStaminaMinor", "TrophyDeer", "BeltStrength" };
        private static readonly SE_Stats[] Templates = new SE_Stats[4];

        /// <summary>選択画面を出す待ち（Player.Update の後置きが見る）。</summary>
        internal static bool Pending;
        private static float _askAt;
        private static bool _choiceOpen;
        private static bool _confirmOpen;
        private static bool _readyLogged;

        // ---- 反射（UnifiedPopup の中のボタン） ----
        private static readonly FieldInfo FCenter = AccessTools.Field(typeof(UnifiedPopup), "buttonCenter");
        private static readonly FieldInfo FCenterText = AccessTools.Field(typeof(UnifiedPopup), "buttonCenterText");
        private static readonly FieldInfo FLeftText = AccessTools.Field(typeof(UnifiedPopup), "buttonLeftText");
        private static readonly FieldInfo FRightText = AccessTools.Field(typeof(UnifiedPopup), "buttonRightText");
        private static readonly FieldInfo FLeft = AccessTools.Field(typeof(UnifiedPopup), "buttonLeft");
        private static readonly FieldInfo FRight = AccessTools.Field(typeof(UnifiedPopup), "buttonRight");
        private static readonly FieldInfo FInstance = AccessTools.Field(typeof(UnifiedPopup), "instance");
        private static readonly FieldInfo FBody = AccessTools.Field(typeof(UnifiedPopup), "bodyText");
        private static bool _dressWarned;

        // ---- 3ボタンの並べ直し（バニラの画面は他の確認でも使い回すので、元の位置と幅を覚えて戻す） ----
        private static RectTransform[] _btnRects;      // 見た目の 左・真ん中・右
        private static Vector2[] _origPos;
        private static Vector2[] _origSize;
        private static bool _spread;
        private static MeadowsWishKind[] _hoverKinds;  // 見た目の 左・真ん中・右 が表す願い（null＝カーソルで本文を替えない）
        private static readonly HashSet<int> _hooked = new HashSet<int>();

        // ------------------------------------------------------------------
        // 記録（Player.m_customData・ワールドごと）
        // ------------------------------------------------------------------

        internal static string Key()
        {
            ZNet zn = ZNet.instance;
            if (zn == null || zn.GetWorld() == null) return null;
            return KeyPrefix + zn.GetWorldUID().ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>このワールドで選んだもの。spent = もう消えた。</summary>
        internal static MeadowsWishKind Read(Player p, out bool spent)
        {
            spent = false;
            string key = Key();
            string v;
            if (p == null || p.m_customData == null || key == null
                || !p.m_customData.TryGetValue(key, out v) || string.IsNullOrEmpty(v))
                return MeadowsWishKind.None;
            if (v.StartsWith(SpentPrefix, StringComparison.Ordinal))
            {
                spent = true;
                v = v.Substring(SpentPrefix.Length);
            }
            for (int i = 1; i < Ids.Length; i++)
                if (Ids[i] == v) return (MeadowsWishKind)i;
            return MeadowsWishKind.None;
        }

        /// <summary>今効いている願望（消えた・未選択・無効なら None）。</summary>
        internal static MeadowsWishKind Active(Player p)
        {
            if (!MeadowsWishConfig.IsOn()) return MeadowsWishKind.None;
            bool spent;
            MeadowsWishKind w = Read(p, out spent);
            return spent ? MeadowsWishKind.None : w;
        }

        private static bool Unchosen(Player p)
        {
            bool spent;
            return Read(p, out spent) == MeadowsWishKind.None && !spent;
        }

        /// <summary>このワールドでもうボスが倒されているなら、その印（defeated_*）を返す。まだなら null。</summary>
        internal static string WorldBossDefeated()
        {
            ZoneSystem zs = ZoneSystem.instance;
            List<string> keys = zs != null ? zs.GetGlobalKeys() : null;
            if (keys == null) return null;
            for (int i = 0; i < keys.Count; i++)
                if (keys[i] != null && keys[i].StartsWith("defeated_", StringComparison.OrdinalIgnoreCase)) return keys[i];
            return null;
        }

        /// <summary>まだ選んでいない人に、いま聞いてよいか。ワールドがもう進んでいるなら OfferAfterFirstBoss のときだけ聞く。</summary>
        private static bool MayAsk(out string defeatedKey)
        {
            defeatedKey = MeadowsWishConfig.OfferLate ? null : WorldBossDefeated();
            return defeatedKey == null;
        }

        private static void Write(Player p, MeadowsWishKind w, bool spent)
        {
            string key = Key();
            if (p == null || p.m_customData == null || key == null) return;
            p.m_customData[key] = (spent ? SpentPrefix : "") + Ids[(int)w];
        }

        // ------------------------------------------------------------------
        // 効果（SE_Stats を1つ付ける。セーブには乗らないので出現のたびに付け直す）
        // ------------------------------------------------------------------

        private static SE_Stats Template(MeadowsWishKind w)
        {
            int i = (int)w;
            if (i <= 0 || i >= Templates.Length) return null;
            if (Templates[i] == null)
            {
                SE_Stats se = ScriptableObject.CreateInstance<SE_Stats>();
                se.name = SeNames[i];            // 🔴 ハッシュはこの name から取られる
                se.m_name = "願望：" + Labels[i];
                Templates[i] = se;
            }
            SE_Stats t = Templates[i];
            if (t.m_icon == null) t.m_icon = Icon(IconItems[i]);
            Tune(w, t);
            return t;
        }

        /// <summary>今の設定（サーバーの値が来ていればそちら）を雛形へ書く。付ける直前に毎回呼ぶ。</summary>
        private static void Tune(MeadowsWishKind w, SE_Stats t)
        {
            t.m_ttl = 0f;
            t.m_staminaRegenMultiplier = 1f;
            t.m_healthRegenMultiplier = 1f;
            t.m_runStaminaDrainModifier = 0f;
            t.m_noiseModifier = 0f;
            t.m_stealthModifier = 0f;
            t.m_sneakStaminaUseModifier = 0f;
            t.m_addMaxCarryWeight = 0f;
            switch (w)
            {
                case MeadowsWishKind.Endure:
                    t.m_staminaRegenMultiplier = MeadowsWishConfig.EndureSr;
                    t.m_healthRegenMultiplier = MeadowsWishConfig.EndureHr;
                    t.m_runStaminaDrainModifier = -MeadowsWishConfig.EndureRun;
                    break;
                case MeadowsWishKind.Hunt:
                    t.m_noiseModifier = -MeadowsWishConfig.HuntNoise;
                    t.m_stealthModifier = -MeadowsWishConfig.HuntStealth;
                    t.m_sneakStaminaUseModifier = -MeadowsWishConfig.HuntSneak;
                    break;
                case MeadowsWishKind.Carry:
                    t.m_addMaxCarryWeight = MeadowsWishConfig.Carry;
                    break;
            }
            t.m_tooltip = Describe(w);
        }

        private static Sprite Icon(string prefab)
        {
            ObjectDB db = ObjectDB.instance;
            GameObject go = db != null ? db.GetItemPrefab(prefab) : null;
            ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
            Sprite[] icons = d != null ? d.m_itemData.m_shared.m_icons : null;
            return icons != null && icons.Length > 0 ? icons[0] : null;
        }

        /// <summary>今の願望の効果だけを付け、ほかの2つは外す。</summary>
        internal static void Apply(Player p)
        {
            if (p == null || p != Player.m_localPlayer) return;
            SEMan seman = p.GetSEMan();
            if (seman == null) return;
            MeadowsWishKind active = Active(p);
            for (int i = 1; i < Templates.Length; i++)
            {
                int hash = SeNames[i].GetStableHashCode();
                if (i == (int)active)
                {
                    SE_Stats t = Template(active);
                    if (seman.HaveStatusEffect(hash)) seman.RemoveStatusEffect(hash, true);   // 値が変わっていても付け直す
                    seman.AddStatusEffect(t, true);
                }
                else if (seman.HaveStatusEffect(hash))
                {
                    seman.RemoveStatusEffect(hash, true);
                }
            }
        }

        // ------------------------------------------------------------------
        // 文言
        // ------------------------------------------------------------------

        private static string Pct(float cut) => (cut * 100f).ToString("0", CultureInfo.InvariantCulture) + "%";
        private static string Mul(float m) => "×" + m.ToString("0.##", CultureInfo.InvariantCulture);

        internal static string Describe(MeadowsWishKind w)
        {
            switch (w)
            {
                case MeadowsWishKind.Endure:
                    return "息が長く続き、傷がよく癒える。\nスタミナの回復 " + Mul(MeadowsWishConfig.EndureSr)
                           + "・体力の回復 " + Mul(MeadowsWishConfig.EndureHr)
                           + "・走るときのスタミナ −" + Pct(MeadowsWishConfig.EndureRun);
                case MeadowsWishKind.Hunt:
                    return "足音が消え、獲物に気づかれにくい。\n立てる音 −" + Pct(MeadowsWishConfig.HuntNoise)
                           + "・しゃがみの見つかりやすさ −" + Pct(MeadowsWishConfig.HuntStealth)
                           + "・しゃがみ歩きのスタミナ −" + Pct(MeadowsWishConfig.HuntSneak);
                case MeadowsWishKind.Carry:
                    float c = MeadowsWishConfig.Carry;
                    return "背負える量が増える。\n重量の上限 +" + c.ToString("0", CultureInfo.InvariantCulture)
                           + "（素の 300 が " + (300f + c).ToString("0", CultureInfo.InvariantCulture) + " になる）";
            }
            return "";
        }

        /// <summary>選択画面の最初の本文。3つの効果を並べると文字が縮んで読めないので（2026-11-10 作者「文字が小さい」）、効果はカーソルを合わせたボタンのぶんだけ出す。</summary>
        private static string ChoiceBody()
        {
            return "";   // 2026-11-10 作者「ボタンにカーソルを合わせるとみたいな文言、最初のボスまでみたいな説明は一切要らない」
        }

        private static string HoverBody(MeadowsWishKind w)
        {
            return "〈" + Labels[(int)w] + "〉" + Describe(w);
        }

        // ------------------------------------------------------------------
        // 出現・選択画面
        // ------------------------------------------------------------------

        internal static void OnSpawned(Player p)
        {
            if (p == null || p != Player.m_localPlayer) return;
            if (!_readyLogged)
            {
                _readyLogged = true;
                Plugin.Log.LogInfo($"{Tag} ready on={MeadowsWishConfig.IsOn()} threeButtons={ThreeButtonsAvailable()} "
                                   + $"endure=({MeadowsWishConfig.EndureSr}/{MeadowsWishConfig.EndureHr}/-{MeadowsWishConfig.EndureRun}) "
                                   + $"hunt=(-{MeadowsWishConfig.HuntNoise}/-{MeadowsWishConfig.HuntStealth}/-{MeadowsWishConfig.HuntSneak}) "
                                   + $"carry=+{MeadowsWishConfig.Carry}");
            }
            // 🔴 画面が出ていないのに「開いている」印が残っていると二度と聞かれない（開いたままログアウトした等）。
            if (!UnifiedPopup.IsVisible())
            {
                _choiceOpen = false;
                _confirmOpen = false;
            }
            if (!MeadowsWishConfig.IsOn())
            {
                Apply(p);   // 無効にしたときに残っている効果を外す
                return;
            }
            bool spent;
            MeadowsWishKind w = Read(p, out spent);
            Plugin.Log.LogInfo($"{Tag} 出現: {(w == MeadowsWishKind.None ? "未選択" : Labels[(int)w])}{(spent ? "（消えた後）" : "")} key={Key()}");
            Apply(p);
            if (w == MeadowsWishKind.None && !spent && !_choiceOpen)
            {
                Pending = true;
                _askAt = Time.time + Mathf.Max(0f, MeadowsWishConfig.AskDelaySeconds.Value);
            }
        }

        /// <summary>Player.Update の後置きから（Pending の間だけ）。画面を出してよい状態になったら出す。</summary>
        internal static void Tick(Player p)
        {
            if (!MeadowsWishConfig.IsOn() || !Unchosen(p)) { Pending = false; return; }
            if (Time.time < _askAt || E2EFps.Ever) return;   // E2E の台本の間は自動では出さない（画面に重なって測定と写真をふさいだ・2026-11-29）。台本で見るときは everheim_wish を打つ
            string defeated;
            if (!MayAsk(out defeated))
            {
                // 🔴 ボスの印はワールド単位でしか確かめられない。個人の印（Player の uniques）はボスを受け持っていた端末の1人にしか付かない
                //    （Character.OnDeath・逆コンパイルで確認）ので、「この人がもう倒したか」には使えない。
                Pending = false;
                Plugin.Log.LogInfo($"{Tag} 聞かない: このワールドはもうボスが倒されている（{defeated}）。遅れて来た人にも出すなら OfferAfterFirstBoss = true");
                return;
            }
            if (!UnifiedPopup.IsAvailable() || UnifiedPopup.IsVisible()) return;
            if (p.IsDead() || p.InIntro() || p.InCutscene() || p.IsTeleporting() || p.IsSleeping()) return;
            if (InventoryGui.IsVisible() || Menu.IsVisible() || Minimap.IsOpen() || StoreGui.IsVisible()
                || TextInput.IsVisible() || Console.IsVisible() || (Chat.instance != null && Chat.instance.HasFocus()))
                return;
            Pending = false;
            ShowChoice(1);
        }

        private static float _recheckAt;
        private static bool _lastLate;

        /// <summary>入った後でサーバーの OfferAfterFirstBoss が true に変わったとき、まだ選んでいない人にその場で聞き直す（5秒に1回だけ見る）。
        /// 2026-11-24 作者「願いが今参加した新規プレイヤーに反映されないバグを修正して。」＝ボス撃破後のワールドに来た人は入った時点で「聞かない」と決まり、
        /// サーバーの設定を変えても入り直すまで聞かれなかった。</summary>
        internal static void Recheck(Player p)
        {
            if (Time.time < _recheckAt) return;
            _recheckAt = Time.time + 5f;
            bool late = MeadowsWishConfig.OfferLate;
            bool turnedOn = late && !_lastLate;
            _lastLate = late;
            if (!turnedOn || _choiceOpen || !MeadowsWishConfig.IsOn() || !Unchosen(p)) return;
            Pending = true;
            _askAt = Time.time + 2f;
            Plugin.Log.LogInfo($"{Tag} 遅れて来た人にも聞く設定になったので、いま聞き直す");
        }

        internal static bool ThreeButtonsAvailable()
        {
            if (FCenter == null || FCenterText == null || FLeftText == null || FRightText == null) return false;
            return FindProperty(FCenter.FieldType, "onClick") != null
                   && FindProperty(FCenterText.FieldType, "text") != null;
        }

        /// <summary>選択画面を出す。3ボタンが使えなければ page 番目の願望を1つ見せる形にする。</summary>
        internal static void ShowChoice(int page)
        {
            _confirmOpen = false;
            _choiceOpen = true;
            if (MeadowsWishConfig.UseThreeButtons.Value && ThreeButtonsAvailable())
            {
                // 🔴 SleepSkip が UnifiedPopup.Awake で左右のボタンの位置を入れ替える。見た目の並びを本文と同じ 耐え｜狩り｜運び にそろえる。
                bool mirrored = Mirrored();
                MeadowsWishKind left = mirrored ? MeadowsWishKind.Carry : MeadowsWishKind.Endure;
                MeadowsWishKind right = mirrored ? MeadowsWishKind.Endure : MeadowsWishKind.Carry;
                UnifiedPopup.Push(new MeadowsWishPopup(Header, ChoiceBody(),
                    () => Pick(left),
                    () => Pick(MeadowsWishKind.Hunt),
                    () => Pick(right),
                    Labels[(int)left], Labels[2], Labels[(int)right])
                { Kinds = new[] { MeadowsWishKind.Endure, MeadowsWishKind.Hunt, MeadowsWishKind.Carry } });
                Plugin.Log.LogInfo($"{Tag} 選択画面を出した（3ボタン・左右の入れ替え={mirrored}）");
                return;
            }
            MeadowsWishKind w = (MeadowsWishKind)Mathf.Clamp(page, 1, 3);
            int next = (int)w % 3 + 1;
            UnifiedPopup.Push(new MeadowsWishPopup($"{Header}（{(int)w}/3）",
                "〈" + Labels[(int)w] + "〉\n" + Describe(w),
                () => { UnifiedPopup.Pop(); ShowChoice(next); },
                null,
                () => Pick(w),
                "ほかを見る", null, "これを願う"));
            Plugin.Log.LogInfo($"{Tag} 選択画面を出した（1つずつ・{Labels[(int)w]}）");
        }

        private static void Pick(MeadowsWishKind w)
        {
            if (_confirmOpen) return;
            _confirmOpen = true;
            UnifiedPopup.Push(new MeadowsWishPopup("〈" + Labels[(int)w] + "〉を願う",
                Describe(w),
                () => { _confirmOpen = false; UnifiedPopup.Pop(); },
                null,
                () => Commit(w),
                "やめる", null, "願う"));
        }

        private static void Commit(MeadowsWishKind w)
        {
            if (!_confirmOpen) return;
            _confirmOpen = false;
            _choiceOpen = false;
            UnifiedPopup.Pop();   // 確かめる画面
            UnifiedPopup.Pop();   // 選ぶ画面
            Player p = Player.m_localPlayer;
            if (p == null || !Unchosen(p))
            {
                Plugin.Log.LogInfo($"{Tag} 選んだが記録しなかった（プレイヤーがいない・もう選んである）");
                return;
            }
            Write(p, w, false);
            Apply(p);
            p.Message(MessageHud.MessageType.Center, "〈" + Labels[(int)w] + "〉を願った");
            Plugin.Log.LogInfo($"{Tag} 選んだ: {Labels[(int)w]} key={Key()}");
        }

        // ------------------------------------------------------------------
        // 消える（自分の手でボスを倒した）
        // ------------------------------------------------------------------

        internal static void OnBossKill(string enemyName, int bossNumber)
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            MeadowsWishKind w = Active(p);
            if (w == MeadowsWishKind.None) return;
            Write(p, w, true);
            Apply(p);
            p.Message(MessageHud.MessageType.Center, "願いは果たされた——〈" + Labels[(int)w] + "〉の加護が消えた");
            Plugin.Log.LogInfo($"{Tag} 消えた: {Labels[(int)w]}（ボス #{bossNumber} {enemyName}）key={Key()}");
        }

        // ------------------------------------------------------------------
        // 3ボタンの画面（UnifiedPopup.ShowYesNo の後置き）
        // ------------------------------------------------------------------

        /// <summary>Everheim の3ボタンの画面ではないときに、並べ直したボタンを元の位置と幅へ戻す（全部の ShowYesNo の後置きから呼ぶ）。</summary>
        internal static void Restore()
        {
            _hoverKinds = null;
            if (!_spread || _btnRects == null) return;
            _spread = false;
            for (int i = 0; i < 3; i++)
            {
                if (_btnRects[i] == null) continue;
                _btnRects[i].anchoredPosition = _origPos[i];
                _btnRects[i].sizeDelta = _origSize[i];
            }
        }

        /// <summary>左・真ん中・右のボタンを重ならないように横一列へ並べる（2026-11-10 作者「ボタンがスタックしている」）。
        /// バニラの真ん中のボタンは左右の間に置かれていて、3つ同時に出すと左右と重なる。</summary>
        private static void Spread(UnifiedPopup ui)
        {
            RectTransform l = (FLeft?.GetValue(ui) as Component)?.GetComponent<RectTransform>();
            RectTransform c = (FCenter?.GetValue(ui) as Component)?.GetComponent<RectTransform>();
            RectTransform r = (FRight?.GetValue(ui) as Component)?.GetComponent<RectTransform>();
            if (l == null || c == null || r == null) { WarnOnce("ボタンの位置が取れなかった（並べ直しを飛ばした）"); return; }
            if (l.anchoredPosition.x > r.anchoredPosition.x) { RectTransform t = l; l = r; r = t; }   // SleepSkip の入れ替え
            if (!_spread)
            {
                _btnRects = new[] { l, c, r };
                _origPos = new[] { l.anchoredPosition, c.anchoredPosition, r.anchoredPosition };
                _origSize = new[] { l.sizeDelta, c.sizeDelta, r.sizeDelta };
            }
            const float gap = 12f;
            float w = Mathf.Max(_origSize[0].x, Mathf.Max(_origSize[1].x, _origSize[2].x));
            RectTransform parent = c.parent as RectTransform;
            if (parent != null && parent.rect.width > 0f)
                w = Mathf.Min(w, (parent.rect.width - 40f - 2f * gap) / 3f);
            float mid = (_origPos[0].x + _origPos[2].x) * 0.5f;
            float y = _origPos[0].y;
            l.anchoredPosition = new Vector2(mid - (w + gap), y);
            c.anchoredPosition = new Vector2(mid, y);
            r.anchoredPosition = new Vector2(mid + (w + gap), y);
            foreach (RectTransform rt in new[] { l, c, r }) rt.sizeDelta = new Vector2(w, rt.sizeDelta.y);
            _spread = true;
        }

        /// <summary>ボタンにカーソルが乗った・パッドで選ばれたとき、その願いの効果を本文に出す。</summary>
        private static void Hook(UnifiedPopup ui, RectTransform rt, int slot)
        {
            if (rt == null || !_hooked.Add(rt.GetInstanceID())) return;
            EventTrigger et = rt.gameObject.GetComponent<EventTrigger>() ?? rt.gameObject.AddComponent<EventTrigger>();
            foreach (EventTriggerType type in new[] { EventTriggerType.PointerEnter, EventTriggerType.Select })
            {
                EventTrigger.Entry e = new EventTrigger.Entry { eventID = type };
                e.callback.AddListener(_ => OnHover(slot));
                et.triggers.Add(e);
            }
        }

        /// <summary>撮影用（SkillRecorder の UiShot）: 見た目の 左0・真ん中1・右2 のボタン。</summary>
        internal static GameObject ShotButton(int slot) => _btnRects != null && slot >= 0 && slot < 3 && _btnRects[slot] != null ? _btnRects[slot].gameObject : null;

        internal static void OnHover(int slot)
        {
            try
            {
                MeadowsWishKind[] kinds = _hoverKinds;
                if (kinds == null || !_choiceOpen || _confirmOpen) return;
                object ui = FInstance?.GetValue(null);
                if (ui == null) return;
                SetText(FBody?.GetValue(ui), HoverBody(kinds[slot]));
            }
            catch (Exception e)
            {
                WarnOnce("効果の出し分けで落ちた: " + e.Message);
            }
        }

        internal static void Dress(UnifiedPopup ui, MeadowsWishPopup popup)
        {
            try
            {
                SetText(FLeftText?.GetValue(ui), popup.LeftLabel);
                SetText(FRightText?.GetValue(ui), popup.RightLabel);
                if (popup.CenterCallback == null) return;
                object button = FCenter?.GetValue(ui);
                Component c = button as Component;
                UnityEvent click = button != null ? FindProperty(button.GetType(), "onClick")?.GetValue(button, null) as UnityEvent : null;
                if (c == null || click == null)
                {
                    WarnOnce("真ん中のボタンが取れなかった（UseThreeButtons = false にすると1つずつ見せる形になる）");
                    return;
                }
                SetText(FCenterText?.GetValue(ui), popup.CenterLabel);
                c.gameObject.SetActive(true);
                PopupButtonCallback cb = popup.CenterCallback;
                click.AddListener(() => cb());
                Spread(ui);
                if (popup.Kinds != null && _btnRects != null)
                {
                    for (int i = 0; i < 3; i++) Hook(ui, _btnRects[i], i);
                    _hoverKinds = popup.Kinds;
                }
            }
            catch (Exception e)
            {
                WarnOnce("画面の差し替えで落ちた: " + e.Message);
            }
        }

        /// <summary>左のボタンが右に置かれているか（SleepSkip の SwapYesNoButonsUnifiedPopupAwakePatch が anchoredPosition を入れ替える）。</summary>
        internal static bool Mirrored()
        {
            try
            {
                object ui = FInstance?.GetValue(null);
                Component l = ui != null ? FLeft?.GetValue(ui) as Component : null;
                Component r = ui != null ? FRight?.GetValue(ui) as Component : null;
                RectTransform lt = l != null ? l.GetComponent<RectTransform>() : null;
                RectTransform rt = r != null ? r.GetComponent<RectTransform>() : null;
                return lt != null && rt != null && lt.anchoredPosition.x > rt.anchoredPosition.x;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void WarnOnce(string msg)
        {
            if (_dressWarned) return;
            _dressWarned = true;
            Plugin.Log.LogWarning($"{Tag} {msg}");
        }

        /// <summary>同名のプロパティを派生側から順に探す（TMP の text は派生で隠されることがあるので DeclaredOnly で1段ずつ）。</summary>
        private static PropertyInfo FindProperty(Type t, string name)
        {
            for (Type cur = t; cur != null; cur = cur.BaseType)
            {
                PropertyInfo pi = cur.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (pi != null) return pi;
            }
            return null;
        }

        private static void SetText(object tmp, string s)
        {
            if (tmp == null || s == null) return;
            PropertyInfo pi = FindProperty(tmp.GetType(), "text");
            if (pi != null && pi.CanWrite) pi.SetValue(tmp, s, null);
        }

        // ------------------------------------------------------------------
        // コマンド（検証用・選択画面が崩れたときの逃げ道）
        // ------------------------------------------------------------------

        internal static void InstallCommand()
        {
            new Terminal.ConsoleCommand("everheim_wish",
                "[status|ask|choose 耐え/狩り/運び|reset|expire] status=今の願望 / ask=選択画面をもう一度出す（未選択のとき）/ "
                + "choose=画面を使わずに選ぶ（未選択のとき）/ reset・expire は devcommands のときだけ（記録を消す・ボスを倒したことにする）",
                Command);
        }

        private static void Command(Terminal.ConsoleEventArgs args)
        {
            Player p = Player.m_localPlayer;
            if (p == null) { args.Context.AddString("プレイヤーがいない"); return; }
            string sub = args.Length > 1 ? args[1].ToLowerInvariant() : "status";
            bool spent;
            MeadowsWishKind w = Read(p, out spent);
            string defeated;
            switch (sub)
            {
                case "ask":
                    if (!Unchosen(p)) { args.Context.AddString("もう選んである（reset は devcommands のとき）"); return; }
                    if (!MayAsk(out defeated) && !Terminal.m_cheat) { args.Context.AddString($"このワールドはもうボスが倒されている（{defeated}）。願望は進む前のワールドでだけ選べる"); return; }
                    Pending = false;
                    ShowChoice(1);
                    return;
                case "choose":
                    if (!Unchosen(p)) { args.Context.AddString("もう選んである"); return; }
                    if (!MayAsk(out defeated) && !Terminal.m_cheat) { args.Context.AddString($"このワールドはもうボスが倒されている（{defeated}）。願望は進む前のワールドでだけ選べる"); return; }
                    MeadowsWishKind pick = args.Length > 2 ? Parse(args[2]) : MeadowsWishKind.None;
                    if (pick == MeadowsWishKind.None) { args.Context.AddString("耐え／狩り／運び（endure／hunt／carry）のどれか"); return; }
                    Pending = false;
                    Write(p, pick, false);
                    Apply(p);
                    args.Context.AddString("〈" + Labels[(int)pick] + "〉を願った");
                    Plugin.Log.LogInfo($"{Tag} 選んだ（コマンド）: {Labels[(int)pick]} key={Key()}");
                    return;
                case "reset":
                    if (!Terminal.m_cheat) { args.Context.AddString("devcommands のときだけ"); return; }
                    string key = Key();
                    if (key != null && p.m_customData != null) p.m_customData.Remove(key);
                    Apply(p);
                    args.Context.AddString("このワールドの願望の記録を消した（ask で選択画面を出せる）");
                    return;
                case "expire":
                    if (!Terminal.m_cheat) { args.Context.AddString("devcommands のときだけ"); return; }
                    OnBossKill("(コマンド)", 0);
                    args.Context.AddString("ボスを倒したことにした");
                    return;
            }
            string state = w == MeadowsWishKind.None ? (spent ? "消えた後" : "未選択") : Labels[(int)w] + (spent ? "（消えた）" : "（効いている）");
            args.Context.AddString($"願望: {state}・有効={MeadowsWishConfig.IsOn()}・3ボタン={ThreeButtonsAvailable()}・key={Key()}"
                                   + $"・ワールドのボスの印={WorldBossDefeated() ?? "まだ無い"}・遅れて来た人にも聞く={MeadowsWishConfig.OfferLate}");
            for (int i = 1; i < 4; i++)
                args.Context.AddString($"  〈{Labels[i]}〉{Describe((MeadowsWishKind)i).Replace("\n", " ")}");
        }

        private static MeadowsWishKind Parse(string s)
        {
            if (string.IsNullOrEmpty(s)) return MeadowsWishKind.None;
            s = s.Trim().ToLowerInvariant();
            for (int i = 1; i < Ids.Length; i++)
                if (s == Ids[i] || s == Labels[i]) return (MeadowsWishKind)i;
            return MeadowsWishKind.None;
        }
    }

    // ---------------------------------------------------------------------
    // Harmony
    // ---------------------------------------------------------------------

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class MeadowsWish_Player_OnSpawned
    {
        private static void Postfix(Player __instance)
        {
            try { MeadowsWish.OnSpawned(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"{MeadowsWish.Tag} 出現の後で落ちた: {e}"); }
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class MeadowsWish_Player_Update
    {
        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            if (!MeadowsWish.Pending) { MeadowsWish.Recheck(__instance); if (!MeadowsWish.Pending) return; }
            try { MeadowsWish.Tick(__instance); }
            catch (Exception e)
            {
                MeadowsWish.Pending = false;
                Plugin.Log.LogWarning($"{MeadowsWish.Tag} 選択画面を出す前に落ちた: {e}");
            }
        }
    }

    /// <summary>RPC_RegisterKill(long sender, string enemyName, int bossNumber, int modifiers, int attackers, bool cheatsUsed)。
    /// ボスを殴った人の端末でだけ走る。bossNumber &gt; 0 がボス。</summary>
    [HarmonyPatch(typeof(Game), nameof(Game.RPC_RegisterKill))]
    public static class MeadowsWish_Game_RPC_RegisterKill
    {
        private static void Postfix(string __1, int __2)
        {
            if (__2 <= 0) return;
            try { MeadowsWish.OnBossKill(__1, __2); }
            catch (Exception e) { Plugin.Log.LogWarning($"{MeadowsWish.Tag} ボスを倒した後で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(UnifiedPopup), "ShowYesNo")]
    public static class MeadowsWish_UnifiedPopup_ShowYesNo
    {
        private static void Postfix(UnifiedPopup __instance, YesNoPopup popup)
        {
            MeadowsWishPopup mine = popup as MeadowsWishPopup;
            if (mine == null || mine.CenterCallback == null) MeadowsWish.Restore();
            if (mine != null) MeadowsWish.Dress(__instance, mine);
        }
    }

    /// <summary>画面を閉じるときも並べ直しを戻す（次に出る画面が ShowYesNo 以外＝OK だけの知らせ等でも、ボタンが元の位置に出るように）。</summary>
    [HarmonyPatch(typeof(UnifiedPopup), nameof(UnifiedPopup.Pop))]
    public static class MeadowsWish_UnifiedPopup_Pop
    {
        private static void Prefix()
        {
            try { MeadowsWish.Restore(); }
            catch (Exception) { }
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    public static class Terminal_InitTerminal_MeadowsWish
    {
        private static void Postfix()
        {
            try { MeadowsWish.InstallCommand(); }
            catch (Exception e) { Plugin.Log.LogWarning($"{MeadowsWish.Tag} コマンドの追加で落ちた: {e.Message}"); }
        }
    }
}
