using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **ティックの寄生・宿主とタンク狙い**（霧の地 ③-2 の 5・6・節 `84_TickHost`）。
    ///
    /// ```
    /// ①ティック・ギャルの攻撃に毒を足す          ZNetScene.Awake＋Update（1秒おきに値の組を比べて当て直す）
    /// ②毒の当たりで HP ≤ 40% → 「寄生」          Character.RPC_Damage の Postfix（🔴 被害者本人の端末だけ）
    /// ③5秒後にティック1匹（星は最大HP）→「宿主」 Player.Update の Postfix（🔴 本人の端末だけ）
    /// ④宿主の10秒: 移動 −40%                      SE_Stats ＋ ZDO の旗
    ///   湧いた1匹だけが、湧いてから10秒、湧かせた本人を狙わない
    ///                                              湧いたティックの ZDO（誰を・いつまで）→ そのティックの FindEnemy / UpdateAI が読む
    /// ⑤宿主の後の免疫は既定 0秒（[V-220]）        本人の端末の時計
    /// ⑥ティックはタンクを狙う・取り付くとスタミナ減 BaseAI.FindEnemy / Attack.UpdateAttach の Postfix
    /// ```
    ///
    /// ## 🔴 誰の端末で走るか（二重に湧かない理由）
    /// `Character.RPC_Damage` は被害者の ZDO の持ち主の端末で走る。プレイヤーの持ち主は本人。
    /// ⇒ 寄生の判定と湧かせる処理は**本人の端末で1回だけ**。ほかの端末は旗を読むだけ。
    ///
    /// ## 🔴 連鎖は止めない（[V-220]・作者「寄生はもっと厳しくしていい。クールタイムとかなくす」）
    /// 寄生の引き金は「ティック／ギャルの毒の当たり」だけ。寄生中（5秒）と宿主中（10秒）は重ねて寄生しないので、
    /// 1人が湧かせるのは **最短15秒に1匹**。免疫・連鎖の星の上限・同時にいる数の上限は、既定ではどれも掛けない。
    /// 残す制限は「湧いた1匹だけが、湧いてから宿主の秒数（10秒）のあいだ、湧かせた本人を狙わない」だけ。
    ///   ほかのティックは宿主も狙う。10秒たてば湧いた1匹も本人を狙う。
    /// 🔴 設定の口は残してある（[V-210] P4・B5 の仕組み）: 宿主から湧いたティックには ZDO の印 `ev_hosttick` を付け、
    ///   ・`ChainMaxStars`（既定5＝掛けない）を下げると、連鎖の2段目以降で湧く子の星を抑える
    ///   ・`MaxHostTicks`（既定0＝上限なし）を入れると、印の付いたティックがその数以上いる間は寄生しない
    ///   ・`Immunity`（既定0）を入れると、宿主の後その秒数は寄生されない
    ///   星は最大HPの表のまま（作者決裁「きつめ・星5まで」）。
    /// 🔴 ほかの敵（ドヴェルグ・シーカー・ギャル等）の狙いはバニラのまま（作者決裁 2026-09-25）。
    /// </summary>
    internal static class TickHostConfig
    {
        public const string Section = "84_TickHost";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> TickPrefab;
        public static ConfigEntry<string> GjallPrefab;
        public static ConfigEntry<float> TickPoison;
        public static ConfigEntry<float> GjallPoison;
        public static ConfigEntry<float> HpThreshold;
        public static ConfigEntry<float> ParasiteDelay;
        public static ConfigEntry<float> HostDuration;
        public static ConfigEntry<float> HostSpeed;
        public static ConfigEntry<float> Immunity;
        public static ConfigEntry<string> StarHp;
        public static ConfigEntry<int> MaxStars;
        public static ConfigEntry<int> ChainMaxStars;
        public static ConfigEntry<int> MaxHostTicks;
        public static ConfigEntry<float> StaminaPerSec;
        public static ConfigEntry<bool> TankTarget;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true, "🔴 ティックの寄生・宿主とタンク狙い。");
            TickPrefab = config.Bind(Section, "TickPrefab", "Tick", "ティックの prefab 名。");
            GjallPrefab = config.Bind(Section, "GjallPrefab", "Gjall", "ギャルの prefab 名。");
            TickPoison = config.Bind(Section, "TickPoison", 20f,
                new ConfigDescription("ティックの攻撃に足す毒（星なしの値。星の倍率はバニラの攻撃の扱いに任せる）。",
                    new AcceptableValueRange<float>(0f, 1000f)));
            GjallPoison = config.Bind(Section, "GjallPoison", 50f,
                new ConfigDescription("ギャルの攻撃に足す毒（星なしの値）。",
                    new AcceptableValueRange<float>(0f, 1000f)));
            HpThreshold = config.Bind(Section, "HpThreshold", 0.4f,
                new ConfigDescription("毒を受けた時点の HP がこの割合以下なら「寄生」。",
                    new AcceptableValueRange<float>(0f, 1f)));
            ParasiteDelay = config.Bind(Section, "ParasiteDelay", 5f,
                new ConfigDescription("寄生からティックが湧くまでの秒数。", new AcceptableValueRange<float>(0f, 120f)));
            HostDuration = config.Bind(Section, "HostDuration", 10f,
                new ConfigDescription("「宿主」の秒数。", new AcceptableValueRange<float>(0f, 300f)));
            HostSpeed = config.Bind(Section, "HostSpeed", -0.4f,
                new ConfigDescription("宿主の間の移動速度（-0.4 = −40%）。", new AcceptableValueRange<float>(-1f, 0f)));
            Immunity = config.Bind(Section, "Immunity", 0f,
                new ConfigDescription("宿主を終えてから寄生されない秒数。0 = 免疫なし（[V-220]。それまでの既定は 60）。", new AcceptableValueRange<float>(0f, 3600f)));
            StarHp = config.Bind(Section, "StarHp", "100,150,200,250,300",
                "星1〜5になる最大HPの下限（カンマ区切り・昇順）。〜99＝星0、300〜＝星5。");
            MaxStars = config.Bind(Section, "MaxStars", 5,
                new ConfigDescription("宿主から湧くティックの星の上限（連鎖の1段目＝ふつうのティック・ギャルの毒で寄生したとき）。5 = 最大HPの表のまま。",
                    new AcceptableValueRange<int>(0, 5)));
            ChainMaxStars = config.Bind(Section, "ChainMaxStars", 5,
                new ConfigDescription("連鎖の2段目以降（宿主から湧いたティックの毒で寄生したとき）に湧くティックの星の上限。5 = 最大HPの表のまま（[V-220]。それまでの既定は 0）。",
                    new AcceptableValueRange<int>(0, 5)));
            MaxHostTicks = config.Bind(Section, "MaxHostTicks", 0,
                new ConfigDescription("宿主から湧いたティックが、この端末に読み込まれている範囲で同時に生きていてよい数。これ以上いる間は寄生しない。0 = 上限なし（[V-220]。それまでの既定は 3）。",
                    new AcceptableValueRange<int>(0, 50)));
            StaminaPerSec = config.Bind(Section, "StaminaPerSec", 10f,
                new ConfigDescription("ティックが取り付いている間、毎秒減らすスタミナ。HP を吸う噛みつきはバニラのまま。",
                    new AcceptableValueRange<float>(0f, 200f)));
            TankTarget = config.Bind(Section, "TankTarget", true,
                "ティックが「タンク」（防御力の合計と最大HP）を優先して狙う。");

            ServerConfig.Register("thOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("thTickP", () => Inv(TickPoison.Value));
            ServerConfig.Register("thGjallP", () => Inv(GjallPoison.Value));
            ServerConfig.Register("thHp", () => Inv(HpThreshold.Value));
            ServerConfig.Register("thDelay", () => Inv(ParasiteDelay.Value));
            ServerConfig.Register("thHost", () => Inv(HostDuration.Value));
            ServerConfig.Register("thSpd", () => Inv(HostSpeed.Value));
            ServerConfig.Register("thImm", () => Inv(Immunity.Value));
            ServerConfig.Register("thStar", () => StarHp.Value);
            ServerConfig.Register("thStarMax", () => MaxStars.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("thChainStar", () => ChainMaxStars.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("thCap", () => MaxHostTicks.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("thSta", () => Inv(StaminaPerSec.Value));
            ServerConfig.Register("thTank", () => TankTarget.Value ? "1" : "0");
        }

        public static bool On
        {
            get { return Enabled != null && ServerConfig.GetInt("thOn", Enabled.Value ? 1 : 0) == 1; }
        }

        private static string Inv(float v) { return v.ToString(CultureInfo.InvariantCulture); }
    }

    internal static class TickHost
    {
        /// <summary>宿主の旗（プレイヤーの ZDO。本人の端末が書き、全端末が読む）。</summary>
        public const string ZHost = "ev_tickhost";
        /// <summary>宿主から湧いたティックの印（ティックの ZDO。湧かせた端末が書き、全端末が読む）。</summary>
        public const string ZHostTick = "ev_hosttick";
        /// <summary>このティックを湧かせた人の PlayerID（ティックの ZDO。湧かせた端末が書き、全端末が読む）。</summary>
        public const string ZHostOf = "ev_hostof";
        /// <summary>湧かせた本人を狙わない期限（ZNet の時刻・ミリ秒。ティックの ZDO）。</summary>
        public const string ZAvoidUntil = "ev_hostavoid";
        public const string ParasiteSeName = "EvTickParasite";
        public const string HostSeName = "EvTickHost";

        private static StatusEffect _parasiteSe;
        private static SE_Stats _hostSe;

        /// <summary>いま処理中の当たり（`Character.RPC_Damage` の間だけ。`AddPoisonDamage` が攻撃者を読む）。</summary>
        [ThreadStatic] internal static HitData CurrentHit;

        // 本人の端末の時計（Time.time）。0 = 無し。
        private static float _spawnAt;
        private static float _hostUntil;
        private static float _immuneUntil;
        /// <summary>今の寄生が、宿主から湧いたティックの毒によるもの（＝連鎖の2段目以降）か。</summary>
        private static bool _chained;

        /// <summary>毒を足す前の値（ZNetScene.Awake はワールドに入るたびに走るので、足し算を重ねない）。</summary>
        [NoCarry] private static readonly Dictionary<ItemDrop.ItemData.SharedData, float> _origPoison =
            global::Everheim.Orig.Shared("TickHost._origPoison", () => new Dictionary<ItemDrop.ItemData.SharedData, float>());

        public static string Bare(string goName)
        {
            if (string.IsNullOrEmpty(goName)) return "";
            int i = goName.IndexOf("(Clone)", StringComparison.Ordinal);
            return i >= 0 ? goName.Substring(0, i) : goName;
        }

        public static bool IsTick(Component c)
        {
            return c != null && Bare(c.name) == TickHostConfig.TickPrefab.Value;
        }

        public static bool IsTickOrGjall(Component c)
        {
            if (c == null) return false;
            string n = Bare(c.name);
            return n == TickHostConfig.TickPrefab.Value || n == TickHostConfig.GjallPrefab.Value;
        }

        public static bool IsHostTick(Character c)
        {
            if (c == null) return false;
            ZNetView v = c.GetComponent<ZNetView>();
            return v != null && v.IsValid() && v.GetZDO() != null && v.GetZDO().GetBool(ZHostTick, false);
        }

        /// <summary>この端末に読み込まれている、宿主から湧いて生きているティックの数。</summary>
        public static int CountHostTicks()
        {
            int n = 0;
            foreach (Character c in Character.GetAllCharacters())
                if (c != null && !c.IsDead() && IsTick(c) && IsHostTick(c)) n++;
            return n;
        }

        /// <summary>同時に生きていてよい数に達しているか（0 = 上限なし）。</summary>
        private static bool AtCap(out int count, out int cap)
        {
            cap = ServerConfig.GetInt("thCap", TickHostConfig.MaxHostTicks.Value);
            count = cap > 0 ? CountHostTicks() : 0;
            return cap > 0 && count >= cap;
        }

        public static bool IsHost(Character c)
        {
            if (c == null) return false;
            ZNetView v = c.GetComponent<ZNetView>();
            return v != null && v.IsValid() && v.GetZDO() != null && v.GetZDO().GetBool(ZHost, false);
        }

        /// <summary>ZNet の時刻（ミリ秒）。ティックの持ち主の端末が変わっても同じ時計で比べられる。</summary>
        private static long NowMs()
        {
            return ZNet.instance != null ? (long)(ZNet.instance.GetTimeSeconds() * 1000.0) : 0L;
        }

        /// <summary>
        /// [V-220] そのティックが、今その相手を狙わないか。
        ///   湧いた1匹だけが、湧いてから宿主の秒数のあいだ、湧かせた本人を狙わない（ほかのティック・ほかの人には効かない）。
        ///   🔴 ティックの AI は ZDO の持ち主の端末で走るので、誰を・いつまでかは ZDO から読む（本人の端末の時計は使わない）。
        /// </summary>
        public static bool Avoids(Character tick, Character target)
        {
            Player p = target as Player;
            if (p == null || tick == null) return false;
            ZNetView v = tick.GetComponent<ZNetView>();
            ZDO z = v != null && v.IsValid() ? v.GetZDO() : null;
            if (z == null) return false;
            long host = z.GetLong(ZHostOf, 0L);
            if (host == 0L || host != p.GetPlayerID()) return false;
            return NowMs() < z.GetLong(ZAvoidUntil, 0L);
        }

        // ------------------------------------------------------------------
        // ① 毒を足す（全端末。攻撃のダメージは攻撃側の持ち主の端末で決まるので、全員に当てる）
        // ------------------------------------------------------------------

        public static void ApplyPoison(ZNetScene scene)
        {
            if (!TickHostConfig.On || scene == null) return;
            PoisonSig(out _poisonSig);
            Apply(scene, TickHostConfig.TickPrefab.Value, ServerConfig.GetFloat("thTickP", TickHostConfig.TickPoison.Value), "ティック");
            Apply(scene, TickHostConfig.GjallPrefab.Value, ServerConfig.GetFloat("thGjallP", TickHostConfig.GjallPoison.Value), "ギャル");
        }

        /// <summary>最後に当てた毒の組（null = まだ当てていない）。</summary>
        private static string _poisonSig;
        private static float _nextPoisonCheck;

        private static bool PoisonSig(out string sig)
        {
            bool on = TickHostConfig.On;
            float t = on ? ServerConfig.GetFloat("thTickP", TickHostConfig.TickPoison.Value) : 0f;
            float g = on ? ServerConfig.GetFloat("thGjallP", TickHostConfig.GjallPoison.Value) : 0f;
            sig = (on ? "1" : "0") + "|" + ServerConfig.Num(t) + "|" + ServerConfig.Num(g);
            return on;
        }

        /// <summary>
        /// 🔴 サーバーの値が後から届いたときの当て直し（ServerConfig.cs 36〜37 行の注意）。
        /// ZNetScene.Awake の時点ではキーが届いていないことがあるので、1秒おきに値の組を比べ、変わっていたら当て直す。
        /// 足し算はバニラの控え（_origPoison）からなので、何度当てても重ならない。無効になったら ＋0 でバニラへ戻す。
        /// </summary>
        public static void RecheckPoison(ZNetScene scene)
        {
            if (scene == null || TickHostConfig.Enabled == null) return;
            if (Time.time < _nextPoisonCheck) return;
            _nextPoisonCheck = Time.time + 1f;
            string sig;
            bool on = PoisonSig(out sig);
            if (sig == _poisonSig) return;
            if (_poisonSig == null && !on) { _poisonSig = sig; return; }
            _poisonSig = sig;
            Plugin.Log.LogInfo("[Everheim/宿主] " + (ServerConfig.HasServerValues ? "サーバーの値が届いたので" : "設定が変わったので") +
                               "毒を当て直す（" + (on ? "有効" : "無効＝バニラへ戻す") + "）。");
            Apply(scene, TickHostConfig.TickPrefab.Value, on ? ServerConfig.GetFloat("thTickP", TickHostConfig.TickPoison.Value) : 0f, "ティック");
            Apply(scene, TickHostConfig.GjallPrefab.Value, on ? ServerConfig.GetFloat("thGjallP", TickHostConfig.GjallPoison.Value) : 0f, "ギャル");
        }

        public static void ResetPoisonSig() { _poisonSig = null; }

        private static void Apply(ZNetScene scene, string prefabName, float add, string label)
        {
            GameObject prefab = scene.GetPrefab(prefabName);
            Humanoid h = prefab != null ? prefab.GetComponent<Humanoid>() : null;
            if (h == null)
            {
                Plugin.Log.LogWarning("[Everheim/宿主] " + label + "（" + prefabName + "）の Humanoid が見つからない。毒を足せなかった。");
                return;
            }
            int n = 0;
            n += ApplyItems(h.m_defaultItems, add, label);
            n += ApplyItems(h.m_randomWeapon, add, label);
            if (n == 0)
                Plugin.Log.LogWarning("[Everheim/宿主] " + label + "（" + prefabName + "）に攻撃の道具が無い。毒を足せなかった。");
        }

        private static int ApplyItems(GameObject[] items, float add, string label)
        {
            if (items == null) return 0;
            int n = 0;
            foreach (GameObject go in items)
            {
                ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                if (d == null) continue;
                ItemDrop.ItemData.SharedData s = d.m_itemData.m_shared;
                if (s.m_itemType == ItemDrop.ItemData.ItemType.Trophy) continue;
                float orig;
                if (!_origPoison.TryGetValue(s, out orig)) { orig = s.m_damages.m_poison; _origPoison[s] = orig; }
                float before = s.m_damages.m_poison;
                s.m_damages.m_poison = orig + add;
                Plugin.Log.LogInfo("[Everheim/宿主] 当てた " + label + "の攻撃 " + go.name +
                                   " 毒 " + ServerConfig.Num(before) + "→" + ServerConfig.Num(s.m_damages.m_poison) +
                                   "（バニラ " + ServerConfig.Num(orig) + " ＋" + ServerConfig.Num(add) + "）");
                n++;
            }
            return n;
        }

        // ------------------------------------------------------------------
        // 状態異常の登録
        // ------------------------------------------------------------------

        public static void Register(ObjectDB db)
        {
            if (db == null) return;
            if (_parasiteSe == null)
            {
                _parasiteSe = ScriptableObject.CreateInstance<StatusEffect>();
                _parasiteSe.name = ParasiteSeName;
                _parasiteSe.m_name = "寄生";
                _parasiteSe.m_tooltip = "ティックの卵を抱えている。まもなくティックが湧き出す。";
                _hostSe = ScriptableObject.CreateInstance<SE_Stats>();
                _hostSe.name = HostSeName;
                _hostSe.m_name = "宿主";
                _hostSe.m_tooltip = "ティックが湧き出した。動きが鈍る。湧いたティックは、しばらく自分を狙わない。";
            }
            _parasiteSe.m_ttl = ServerConfig.GetFloat("thDelay", TickHostConfig.ParasiteDelay.Value);
            _hostSe.m_ttl = ServerConfig.GetFloat("thHost", TickHostConfig.HostDuration.Value);
            _hostSe.m_speedModifier = ServerConfig.GetFloat("thSpd", TickHostConfig.HostSpeed.Value);
            Sprite icon = Icon(db, "TrophyTick");
            if (icon != null) { _parasiteSe.m_icon = icon; _hostSe.m_icon = icon; }
            if (!db.m_StatusEffects.Contains(_parasiteSe)) db.m_StatusEffects.Add(_parasiteSe);
            if (!db.m_StatusEffects.Contains(_hostSe)) db.m_StatusEffects.Add(_hostSe);
        }

        private static Sprite Icon(ObjectDB db, string prefab)
        {
            GameObject go = db.GetItemPrefab(prefab);
            ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
            Sprite[] icons = d != null ? d.m_itemData.m_shared.m_icons : null;
            return icons != null && icons.Length > 0 ? icons[0] : null;
        }

        // ------------------------------------------------------------------
        // ② 寄生（🔴 被害者本人の端末だけ）
        // ------------------------------------------------------------------

        /// <summary>
        /// 実戦の入口は <see cref="OnPoisoned"/>（毒が実際に入った時点）。これは毒の量を当たりから読む入口で、
        /// 自己検査 TickProbe が作り物の当たりで呼ぶ。
        /// </summary>
        public static void OnDamaged(Character victim, HitData hit)
        {
            if (hit == null || hit.m_damage.m_poison <= 0f) return;
            OnPoisoned(victim, hit);
        }

        /// <summary>
        /// 🔴 毒が実際に入った（`Character.AddPoisonDamage` の直前・被害者の持ち主の端末）。
        /// バニラの `RPC_Damage` は本体の終わりで `hit.m_damage.m_poison` を 0 にしてから毒を入れるので、
        /// `RPC_Damage` の Postfix で毒の量を見ると常に 0 だった（2026-10-30 の敵対性評価・1.0.17 を ilspycmd で確認）。
        /// ＝寄生は実戦で一度も起きず、毒の当たりを回避で避けたとき（本体が途中で return して毒が残る）だけ起きていた。
        /// </summary>
        public static void OnPoisoned(Character victim, HitData hit)
        {
            if (!TickHostConfig.On || victim == null || hit == null) return;
            Player me = Player.m_localPlayer;
            if (me == null || victim != me || me.IsDead()) return;          // 🔴 本人の端末だけ
            if (!IsTickOrGjall(hit.GetAttacker())) return;                    // 🔴 連鎖の引き金を限る
            float now = Time.time;
            if (_spawnAt > 0f || _hostUntil > 0f || now < _immuneUntil) return; // 寄生中・宿主中・免疫中
            float max = me.GetMaxHealth();
            if (max <= 0f) return;
            float thr = ServerConfig.GetFloat("thHp", TickHostConfig.HpThreshold.Value);
            if (me.GetHealth() / max > thr) return;
            int count, cap;
            if (AtCap(out count, out cap))
            {
                FirstN.Log("tickhost_cap", 3, "[Everheim/宿主] 宿主から湧いたティックが " + count + " 匹（上限 " + cap + "）いるので寄生しない。");
                return;
            }

            _chained = IsHostTick(hit.GetAttacker());
            _spawnAt = now + ServerConfig.GetFloat("thDelay", TickHostConfig.ParasiteDelay.Value);
            if (_parasiteSe != null)
            {
                _parasiteSe.m_ttl = ServerConfig.GetFloat("thDelay", TickHostConfig.ParasiteDelay.Value);
                me.GetSEMan().AddStatusEffect(_parasiteSe, true);
            }
            Plugin.Log.LogInfo("[Everheim/宿主] 寄生した（HP " + ServerConfig.Num(me.GetHealth()) + "/" + ServerConfig.Num(max) +
                               (_chained ? "・宿主から湧いたティックの毒＝連鎖の2段目以降" : "") + "）。");
        }

        // ------------------------------------------------------------------
        // ③④⑤ 湧かせる・宿主・免疫（🔴 本人の端末だけ）＋ 旗の反映（全端末）
        // ------------------------------------------------------------------

        public static void LocalUpdate(Player me)
        {
            if (me == null) return;
            float now = Time.time;
            ZNetView v = me.GetComponent<ZNetView>();
            ZDO z = v != null && v.IsValid() ? v.GetZDO() : null;

            if (me.IsDead())
            {
                _spawnAt = 0f;
                if (_hostUntil > 0f) { _hostUntil = 0f; if (z != null) z.Set(ZHost, false); }
                return;
            }

            if (_spawnAt > 0f && now >= _spawnAt)
            {
                _spawnAt = 0f;
                if (TickHostConfig.On && SpawnTick(me))
                {
                    float host = ServerConfig.GetFloat("thHost", TickHostConfig.HostDuration.Value);
                    _hostUntil = now + host;
                    _immuneUntil = _hostUntil + ServerConfig.GetFloat("thImm", TickHostConfig.Immunity.Value);
                    if (z != null) z.Set(ZHost, true);
                    if (_hostSe != null)
                    {
                        _hostSe.m_ttl = host;
                        _hostSe.m_speedModifier = ServerConfig.GetFloat("thSpd", TickHostConfig.HostSpeed.Value);
                        me.GetSEMan().AddStatusEffect(_hostSe, true);
                    }
                }
            }

            if (_hostUntil > 0f && now >= _hostUntil)
            {
                _hostUntil = 0f;
                if (z != null) z.Set(ZHost, false);
                float imm = ServerConfig.GetFloat("thImm", TickHostConfig.Immunity.Value);
                Plugin.Log.LogInfo("[Everheim/宿主] 宿主が終わった。" +
                                   (imm > 0f ? ServerConfig.Num(imm) + "秒は寄生されない。" : "免疫なし（すぐにまた寄生されうる）。"));
            }
        }

        public static int StarsFor(float maxHp)
        {
            string raw = ServerConfig.GetString("thStar", TickHostConfig.StarHp.Value);
            int stars = 0;
            foreach (string s in raw.Split(','))
            {
                float t;
                if (float.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out t) && maxHp >= t) stars++;
            }
            return Mathf.Clamp(stars, 0, 5);
        }

        /// <summary>星の上限を当てた後の星（連鎖の2段目以降は ChainMaxStars、1段目は MaxStars）。</summary>
        public static int CappedStars(float maxHp, bool chained)
        {
            int cap = chained
                ? ServerConfig.GetInt("thChainStar", TickHostConfig.ChainMaxStars.Value)
                : ServerConfig.GetInt("thStarMax", TickHostConfig.MaxStars.Value);
            return Mathf.Min(StarsFor(maxHp), Mathf.Clamp(cap, 0, 5));
        }

        private static bool SpawnTick(Player me)
        {
            if (ZNetScene.instance == null) return false;
            GameObject prefab = ZNetScene.instance.GetPrefab(TickHostConfig.TickPrefab.Value);
            if (prefab == null)
            {
                FirstN.Log("tickhost_noprefab", 1, "[Everheim/宿主] ティックの prefab が無い: " + TickHostConfig.TickPrefab.Value);
                return false;
            }
            // 寄生してから湧くまでの間に、ほかの人の宿主のティックで上限に達したとき（寄生は空振り・宿主にならない）
            int count, cap;
            if (AtCap(out count, out cap))
            {
                Plugin.Log.LogInfo("[Everheim/宿主] 湧く直前に宿主から湧いたティックが " + count + " 匹（上限 " + cap + "）になったので湧かせない。");
                _chained = false;
                return false;
            }
            Vector3 dir = Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f) * Vector3.forward;
            Vector3 pos = me.transform.position + dir * 1.5f + Vector3.up * 0.5f;
            GameObject go = UnityEngine.Object.Instantiate(prefab, pos, Quaternion.LookRotation(dir));
            Character c = go.GetComponent<Character>();
            ZNetView nv = go.GetComponent<ZNetView>();
            float avoid = ServerConfig.GetFloat("thHost", TickHostConfig.HostDuration.Value);
            if (nv != null && nv.IsValid() && nv.GetZDO() != null)
            {
                ZDO tz = nv.GetZDO();
                tz.Set(ZHostTick, true);
                // [V-220] この1匹だけが、湧いてから宿主の秒数のあいだ、湧かせた本人を狙わない
                tz.Set(ZHostOf, me.GetPlayerID());
                tz.Set(ZAvoidUntil, NowMs() + (long)(avoid * 1000f));
            }
            bool chained = _chained;
            _chained = false;
            int stars = CappedStars(me.GetMaxHealth(), chained);
            // 🔴 Instantiate 直後は ZDO の s_level が -1 なので、そのまま SetLevel すると
            //    CreatureLevels の Character_SetLevel_RollStars.Prefix（持ち主・-1・テイムでない）が RollLevel で振り直す。
            //    CreatureLevels が繁殖用に持つ抑止の旗（SuppressRoll）を、この1回の SetLevel の間だけ立てる。
            if (c != null)
            {
                bool prev = CreatureLevels.SuppressRoll;
                CreatureLevels.SuppressRoll = true;
                try { c.SetLevel(stars + 1); }   // Valheim の level は「星＋1」
                finally { CreatureLevels.SuppressRoll = prev; }
                Plugin.Log.LogInfo("[Everheim/宿主] 湧いたティックの level は " + c.GetLevel() + "（決めた値 " + (stars + 1) + "）。");
            }
            Plugin.Log.LogInfo("[Everheim/宿主] ティックが湧いた（星" + stars + "（表では星" + StarsFor(me.GetMaxHealth()) + "）・最大HP " +
                               ServerConfig.Num(me.GetMaxHealth()) + (chained ? "・連鎖の2段目以降" : "・連鎖の1段目") + "）。宿主になった。" +
                               "この1匹は " + ServerConfig.Num(avoid) + " 秒、湧かせた本人を狙わない。");
            return true;
        }

        // ------------------------------------------------------------------
        // ⑥ ティックの狙い（タンク）と、湧いた1匹が湧かせた本人を狙わない（[V-220]）
        // ------------------------------------------------------------------

        public static Character Retarget(BaseAI ai, Character result)
        {
            if (!TickHostConfig.On || ai == null) return result;
            Character self = ai.GetComponent<Character>();
            if (self == null) return result;

            if (IsTick(ai) && ServerConfig.GetInt("thTank", TickHostConfig.TankTarget.Value ? 1 : 0) == 1)
            {
                List<Character> cands = new List<Character>();
                foreach (Player p in Player.GetAllPlayers())
                {
                    if (p == null || p.IsDead() || p.m_aiSkipTarget || Avoids(self, p)) continue;
                    if (!BaseAI.IsEnemy(self, p)) continue;
                    if (!ai.CanSenseTarget(p)) continue;
                    cands.Add(p);
                }
                Character tank = Threat.PickTank(cands, self.transform.position);   // 同点なら近い人（[V-210] P9）
                if (tank != null) return tank;
            }

            // 🔴 避けるのは「湧いた1匹が、湧かせた本人を」だけ（[V-220]）。ほかのティック・ほかの敵の狙いはそのまま。
            // HuntPlayer の抜け道（最寄りのプレイヤーを直接返す）で湧かせた本人が返ることがある。
            if (IsTick(ai) && result != null && Avoids(self, result)) return null;
            return result;
        }

        // ------------------------------------------------------------------
        // ⑥ 取り付いている間のスタミナ（🔴 ティックの持ち主の端末で走る）
        // ------------------------------------------------------------------

        private static readonly AccessTools.FieldRef<Attack, Humanoid> _atkChar =
            AccessTools.FieldRefAccess<Attack, Humanoid>("m_character");
        private static readonly AccessTools.FieldRef<Attack, Transform> _atkTarget =
            AccessTools.FieldRefAccess<Attack, Transform>("m_attachTarget");
        private static readonly AccessTools.FieldRef<Attack, bool> _atkAttached =
            AccessTools.FieldRefAccess<Attack, bool>("m_isAttached");

        private static readonly Dictionary<Attack, float> _staminaDebt = new Dictionary<Attack, float>();

        public static void OnAttach(Attack atk, float dt)
        {
            if (!TickHostConfig.On || atk == null) return;
            if (!_atkAttached(atk)) { _staminaDebt.Remove(atk); return; }
            Humanoid owner = _atkChar(atk);
            if (!IsTick(owner)) return;
            Transform t = _atkTarget(atk);
            Player p = t != null ? t.GetComponent<Player>() : null;
            if (p == null || p.IsDead()) return;

            float rate = ServerConfig.GetFloat("thSta", TickHostConfig.StaminaPerSec.Value);
            if (rate <= 0f) return;
            float debt;
            _staminaDebt.TryGetValue(atk, out debt);
            debt += rate * dt;
            // 🔴 毎フレーム RPC を投げないよう、1秒ぶん溜まってから送る。
            if (debt >= rate)
            {
                p.UseStamina(debt);
                debt = 0f;
            }
            _staminaDebt[atk] = debt;
            if (_staminaDebt.Count > 64) _staminaDebt.Clear();
        }

        public static void ResetSession()
        {
            _spawnAt = 0f; _hostUntil = 0f; _immuneUntil = 0f; _chained = false;
        }
    }

    // ======================================================================
    // Harmony
    // ======================================================================

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_TickHost
    {
        private static void Postfix(ZNetScene __instance)
        {
            try { TickHost.ResetPoisonSig(); TickHost.ApplyPoison(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim/宿主] 毒の付与で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_TickHost
    {
        private static void Postfix(ZNetScene __instance)
        {
            try { TickHost.RecheckPoison(__instance); }
            catch (Exception e) { FirstN.Log("tickhost_poison_upd", 3, "[Everheim/宿主] 毒の当て直しで落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_TickHost
    {
        private static void Postfix(ObjectDB __instance)
        {
            try { TickHost.Register(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim/宿主] 状態異常の登録で落ちた: " + e.Message); }
        }
    }

    /// <summary>
    /// 当たりを預けるだけ（毒が入る `AddPoisonDamage` は当たりを受け取らないので、攻撃者をここから渡す）。
    /// 🔴 判定を Postfix に置かない: 本体の終わりで `hit.m_damage.m_poison` が 0 にされるので、毒の量が読めない。
    /// </summary>
    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    public static class Character_RPC_Damage_TickHost
    {
        private static void Prefix(HitData hit, out HitData __state)
        {
            __state = TickHost.CurrentHit;   // 入れ子の RPC_Damage（自分あての当たりは同じ呼び出しの中で処理される）から戻ったら外側の当たりへ戻す
            TickHost.CurrentHit = hit;
        }

        private static void Postfix(HitData __state)
        {
            TickHost.CurrentHit = __state;
        }
    }

    /// <summary>毒が実際に入った時点で寄生を判定する（回避・死亡・耐性で毒が 0 なら呼ばれない）。</summary>
    [HarmonyPatch(typeof(Character), "AddPoisonDamage")]
    public static class Character_AddPoisonDamage_TickHost
    {
        private static void Prefix(Character __instance, float damage)
        {
            try
            {
                HitData hit = TickHost.CurrentHit;
                if (damage > 0f && hit != null) TickHost.OnPoisoned(__instance, hit);
            }
            catch (Exception e) { FirstN.Log("tickhost_dmg", 3, "[Everheim/宿主] 寄生の判定で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class Player_Update_TickHost
    {
        private static void Postfix(Player __instance)
        {
            try
            {
                if (__instance != Player.m_localPlayer) return;
                TickHost.LocalUpdate(__instance);
                Threat.PublishArmor(__instance);   // タンクの点数用に、自分の防御力の合計を ZDO へ
            }
            catch (Exception e) { FirstN.Log("tickhost_upd", 3, "[Everheim/宿主] 更新で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class Player_OnSpawned_TickHost
    {
        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            TickHost.ResetSession();
            ZNetView v = __instance.GetComponent<ZNetView>();
            if (v != null && v.IsValid() && v.GetZDO() != null) v.GetZDO().Set(TickHost.ZHost, false);
        }
    }

    [HarmonyPatch(typeof(BaseAI), "FindEnemy")]
    public static class BaseAI_FindEnemy_TickHost
    {
        private static void Postfix(BaseAI __instance, ref Character __result)
        {
            try { __result = TickHost.Retarget(__instance, __result); }
            catch (Exception e) { FirstN.Log("tickhost_find", 3, "[Everheim/宿主] 狙いの選び直しで落ちた: " + e.Message); }
        }
    }

    /// <summary>
    /// 湧いた1匹が、既に湧かせた本人を狙っていたら狙いを外す（FindEnemy は狙いが無いときしか置き換えない）。
    ///   🔴 毎フレーム全部のティックで走るので、プレイヤーを狙っていなければ何も読まず、
    ///     湧かせた人の印（ev_hostof）の無いティックは ZDO を1回読むだけで抜ける。
    /// </summary>
    [HarmonyPatch(typeof(MonsterAI), "UpdateAI")]
    public static class MonsterAI_UpdateAI_TickHost
    {
        private static readonly AccessTools.FieldRef<MonsterAI, Character> _target =
            AccessTools.FieldRefAccess<MonsterAI, Character>("m_targetCreature");

        private static void Prefix(MonsterAI __instance)
        {
            try
            {
                if (!TickHostConfig.On || !TickHost.IsTick(__instance)) return;
                Character t = _target(__instance);
                if (t == null || !(t is Player)) return;
                Character self = __instance.GetComponent<Character>();
                if (self != null && TickHost.Avoids(self, t)) _target(__instance) = null;
            }
            catch (Exception e) { FirstN.Log("tickhost_ai", 3, "[Everheim/宿主] 狙いの解除で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Attack), "UpdateAttach")]
    public static class Attack_UpdateAttach_TickHost
    {
        private static void Postfix(Attack __instance, float dt)
        {
            try { TickHost.OnAttach(__instance, dt); }
            catch (Exception e) { FirstN.Log("tickhost_att", 3, "[Everheim/宿主] スタミナ減で落ちた: " + e.Message); }
        }
    }
}
