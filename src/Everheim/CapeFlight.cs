using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// マントの飛行（節 `74_CapeFlight`・設計 docs/design/cape_effects.md §3-2）。
    ///
    /// 何をするか:
    ///   ・持ち主のマント（cfg `Holders`）を肩に着けた本人が、空中でジャンプをもう一度押すと飛ぶ。
    ///   ・もう一度押す・着地・ゲージ切れで終わる（ゲージ切れはそのまま落ちる）。
    ///   ・ゲージは満タンで `FlySeconds` 秒ぶん。回復は地上にいる間だけで、空から満タンまで `RegenSeconds` 秒。
    ///   ・速さは走る速さ（`Character.m_runSpeed` × `GetRunSpeedFactor()`＝起動中のプレイヤーから読む）。
    ///   ・飛行中は攻撃・ブロック・弓・魔法の入力を落とす。スタミナは使わない（歩きの処理を通さないので走りの消費も無い）。
    ///
    /// 逆コンパイルで確かめた土台（1.0 実機 dll・ilspycmd）:
    ///   ・`Character.UpdateMotion(float dt)`（private）が、`IsDebugFlying()` のとき `UpdateDebugFly(dt)` を呼んで return する。
    ///     ここでは `UpdateMotion` の前で同じ動かし方をして、元の処理を飛ばす。
    ///     🔴 `Player.IsDebugFlying` は true にしない（開発者用の飛行を見ているほかの分岐を巻き込まないため）。
    ///   ・`UpdateDebugFly` は `m_lastGroundTouch = 0` にする＝飛んでいる間ずっと `IsOnGround()` が true になる。
    ///     ここでは写さない。着地で終わらせるのと、空中で回復させないのに、本物の接地が要るため。
    ///     代わりに `UpdateMotion` の末尾と同じく毎回 `fixedDeltaTime` を足す（接地は `UpdateGroundContact` が 0 に戻す）。
    ///   ・`m_maxAirAltitude` を今の高さに保つ（`UpdateDebugFly` と同じ）。飛行をやめた高さから落下の高さを数え始める。
    ///   ・入力は `PlayerController` が `Player.SetControls(...)` に渡す。`jump` は押した瞬間だけ true。
    ///     攻撃・ブロック・弓・魔法はどれも `attack` / `attackHold` / `secondaryAttack` / `secondaryAttackHold` / `blockHold` から始まる。
    ///
    /// 上昇と下降は「見ている向きへ進む」（2026-10-08 作者決裁・`FlyDir`）: 前へ押して上を見れば上昇、下を見れば下降。
    /// ジャンプとしゃがみでは上下しない（ジャンプの押し直しは飛行の終了だけに使う）。
    /// 🔴 「もう一度押すと終わる」と重なるので、上昇できるのは飛び始めの押しっぱなしの間だけ（報告の判断事項）。
    ///
    /// 状態（ゲージ・飛行中か）は、この端末の本人ぶんだけを持つ。ほかの人の分は持たない。
    /// </summary>
    internal static class CapeFlightConfig
    {
        public const string Section = "74_CapeFlight";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Holders;
        public static ConfigEntry<float> FlySeconds;
        public static ConfigEntry<float> RegenSeconds;
        public static ConfigEntry<bool> ShowBar;
        public static ConfigEntry<float> BarOffsetY;
        public static ConfigEntry<bool> SelfCheck;
        public static ConfigEntry<bool> SelfCheckSabotage;

        internal static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "マントの飛行を有効にする。false なら何もしない。");
            Holders = config.Bind(Section, "Holders", "ShawesomeCape,jmcgoddess",
                "飛べるマントの prefab 名（カンマ区切り）。既定は ショーサムの外套 と 戦乙女の羽衣。");
            FlySeconds = config.Bind(Section, "FlySeconds", 10f,
                "ゲージが満タンのとき飛べる秒数。");
            RegenSeconds = config.Bind(Section, "RegenSeconds", 60f,
                "地上で、空のゲージが満タンに戻るまでの秒数。空中では回復しない。");
            ShowBar = config.Bind(Section, "ShowBar", true,
                "ゲージのバーを画面に描く（スタミナのバーを複製して使う）。専用サーバーでは描かない。");
            BarOffsetY = config.Bind(Section, "BarOffsetY", 40f,
                "ゲージのバーを、スタミナのバーからどれだけ上にずらすか（画面の単位）。");
            SelfCheck = config.Bind(Section, "SelfCheck", false,
                "検証専用。専用サーバー（複製）でだけ走る。ゲージと判定の関数を起動時に1回だけ数え、\n" +
                "`[CapeFlightCheck] PASS <条件名>: <実測>` の形でログに出す。実運用では false のままにする。");
            SelfCheckSabotage = config.Bind(Section, "SelfCheckSabotage", false,
                "検証専用。true の間、ゲージが空中でも回復する（わざと壊す）。自己検査が FAIL を出すことを確かめるためのもの。\n" +
                "🔴 実運用では false のままにする。");

            // マルチではサーバーの値に揃える（復活と同じ流儀・[P-034] の要件）。ゲージの描き方（ShowBar・BarOffsetY）は各自の画面のことなので揃えない。
            ServerConfig.Register("cfOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("cfHolders", () => Holders.Value);
            ServerConfig.Register("cfFly", () => FlySeconds.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("cfRegen", () => RegenSeconds.Value.ToString(CultureInfo.InvariantCulture));
        }

        public static bool On
        {
            get { return Enabled != null && ServerConfig.GetInt("cfOn", Enabled.Value ? 1 : 0) == 1; }
        }

        /// <summary>サーバーの値があればそれを、無ければ手元の cfg を使った、いま効いている数字。</summary>
        public static string HoldersNow { get { return ServerConfig.GetString("cfHolders", Holders.Value); } }
        public static float FlySecondsNow { get { return ServerConfig.GetFloat("cfFly", FlySeconds.Value); } }
        public static float RegenSecondsNow { get { return ServerConfig.GetFloat("cfRegen", RegenSeconds.Value); } }
        public static bool Sabotage { get { return SelfCheckSabotage != null && SelfCheckSabotage.Value; } }
    }

    internal static class CapeFlight
    {
        // ------------------------------------------------------------------
        // 核（純粋な関数。自己検査はここを数える）
        // ------------------------------------------------------------------

        /// <summary>飛行中のゲージ（0〜1）。flySeconds 秒で満タンから空になる。</summary>
        public static float Drain(float gauge, float dt, float flySeconds)
        {
            if (flySeconds <= 0f) return 0f;
            return Mathf.Max(0f, gauge - dt / flySeconds);
        }

        /// <summary>飛んでいないときのゲージ（0〜1）。地上にいる間だけ、regenSeconds 秒で空から満タンになる。</summary>
        public static float Regen(float gauge, float dt, float regenSeconds, bool onGround, bool sabotage)
        {
            // 🔴 sabotage は自己検査用のわざとの壊し方（空中でも回復する）。
            if (!onGround && !sabotage) return gauge;
            if (regenSeconds <= 0f) return 1f;
            return Mathf.Min(1f, gauge + dt / regenSeconds);
        }

        /// <summary>1回ぶん進める。飛行中は減らし、着地かゲージ切れで飛行を終える。飛んでいなければ回復する。</summary>
        public static void Step(ref float gauge, ref bool flying, bool onGround, float dt,
            float flySeconds, float regenSeconds, bool sabotage)
        {
            if (flying)
            {
                if (onGround) { flying = false; return; }
                gauge = Drain(gauge, dt, flySeconds);
                if (gauge <= 0f) flying = false;
                return;
            }
            gauge = Regen(gauge, dt, regenSeconds, onGround, sabotage);
        }

        /// <summary>prefab 名が持ち主（カンマ区切りの一覧）に入っているか。</summary>
        public static bool IsHolder(string prefabName, string holdersCsv)
        {
            if (string.IsNullOrEmpty(prefabName) || string.IsNullOrEmpty(holdersCsv)) return false;
            foreach (string raw in holdersCsv.Split(','))
                if (string.Equals(raw.Trim(), prefabName, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>飛び始められるか（空中でジャンプを押した時点の判定）。</summary>
        public static bool CanStart(bool enabled, string shoulderPrefab, string holdersCsv, bool onGround, bool flying, float gauge)
        {
            return enabled && !flying && !onGround && gauge > 0f && IsHolder(shoulderPrefab, holdersCsv);
        }

        /// <summary>飛行中は攻撃・ブロックの入力を落とす。飛んでいなければ触らない。</summary>
        public static void FilterControls(bool flying, ref bool attack, ref bool attackHold,
            ref bool secondaryAttack, ref bool secondaryAttackHold, ref bool block, ref bool blockHold)
        {
            if (!flying) return;
            attack = false;
            attackHold = false;
            secondaryAttack = false;
            secondaryAttackHold = false;
            block = false;
            blockHold = false;
        }

        // ------------------------------------------------------------------
        // 状態（この端末の本人ぶん）
        // ------------------------------------------------------------------

        private static float _gauge = 1f;
        private static bool _flying;
        private static Player _owner;
        private static bool _motionFailed;

        public static float Gauge { get { return _gauge; } }
        public static bool Flying { get { return _flying; } }

        private static readonly AccessTools.FieldRef<Character, Vector3> RMoveDir =
            AccessTools.FieldRefAccess<Character, Vector3>("m_moveDir");
        private static readonly AccessTools.FieldRef<Character, Vector3> RCurrentVel =
            AccessTools.FieldRefAccess<Character, Vector3>("m_currentVel");
        private static readonly AccessTools.FieldRef<Character, Rigidbody> RBody =
            AccessTools.FieldRefAccess<Character, Rigidbody>("m_body");
        private static readonly AccessTools.FieldRef<Character, Quaternion> RLookYaw =
            AccessTools.FieldRefAccess<Character, Quaternion>("m_lookYaw");
        private static readonly AccessTools.FieldRef<Character, float> RMaxAirAltitude =
            AccessTools.FieldRefAccess<Character, float>("m_maxAirAltitude");
        private static readonly AccessTools.FieldRef<Character, float> RLastGroundTouch =
            AccessTools.FieldRefAccess<Character, float>("m_lastGroundTouch");
        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> RShoulder =
            AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_shoulderItem");

        private static readonly Func<Character, float> DRunSpeedFactor =
            AccessTools.MethodDelegate<Func<Character, float>>(AccessTools.Method(typeof(Character), "GetRunSpeedFactor"));
        private static readonly Func<Character, bool> DTakeInput =
            AccessTools.MethodDelegate<Func<Character, bool>>(AccessTools.Method(typeof(Character), "TakeInput"));
        private static readonly Action<Character> DUpdateEyeRotation =
            AccessTools.MethodDelegate<Action<Character>>(AccessTools.Method(typeof(Character), "UpdateEyeRotation"));
        private static readonly Action<Character> DUpdateBodyFriction =
            AccessTools.MethodDelegate<Action<Character>>(AccessTools.Method(typeof(Character), "UpdateBodyFriction"));

        /// <summary>肩に着けているマントの prefab 名（無ければ null）。</summary>
        public static string ShoulderPrefab(Player p)
        {
            if (p == null) return null;
            ItemDrop.ItemData item = RShoulder(p);
            if (item == null || item.m_dropPrefab == null) return null;
            return item.m_dropPrefab.name;
        }

        public static bool WearsHolder(Player p)
        {
            return CapeFlightConfig.Holders != null && IsHolder(ShoulderPrefab(p), CapeFlightConfig.HoldersNow);
        }

        private static void Adopt(Player p)
        {
            if (_owner == p) return;
            _owner = p;
            _flying = false;
            _gauge = 1f;
        }

        private static void Stop(Player p)
        {
            if (!_flying) return;
            _flying = false;
            if (p == null) return;
            Rigidbody body = RBody(p);
            if (body != null) body.useGravity = true;
        }

        // ------------------------------------------------------------------
        // 入力（Player.SetControls の前）
        // ------------------------------------------------------------------

        public static void OnControls(Player p, ref bool attack, ref bool attackHold, ref bool secondaryAttack,
            ref bool secondaryAttackHold, ref bool block, ref bool blockHold, ref bool jump, ref bool crouch, ref bool dodge)
        {
            if (!CapeFlightConfig.On || _motionFailed || p == null || p != Player.m_localPlayer) return;
            Adopt(p);

            if (_flying)
            {
                if (jump) Stop(p);          // もう一度押すと終わる
                jump = false;               // 回避・立ち上がりに回さない
                dodge = false;
                if (_flying) crouch = false; // 飛行中はしゃがみの切り替えをさせない
                // 🔴 終わった回も攻撃・ブロックは落とす（同じ押下で武器を振らない）。
                FilterControls(true, ref attack, ref attackHold, ref secondaryAttack, ref secondaryAttackHold, ref block, ref blockHold);
                return;
            }

            if (!jump) return;
            if (p.IsDead() || p.IsAttached() || p.IsSwimming() || p.IsTeleporting() || p.InPlaceMode()) return;
            if (!CanStart(true, ShoulderPrefab(p), CapeFlightConfig.HoldersNow, p.IsOnGround(), false, _gauge)) return;

            _flying = true;
            jump = false;
            FilterControls(true, ref attack, ref attackHold, ref secondaryAttack, ref secondaryAttackHold, ref block, ref blockHold);
        }

        // ------------------------------------------------------------------
        // 動き（Character.UpdateMotion の前。true を返すと元の処理へ進む）
        // ------------------------------------------------------------------

        public static bool OnMotion(Character c, float dt)
        {
            if (!CapeFlightConfig.On || _motionFailed) return true;
            Player p = c as Player;
            if (p == null || p != Player.m_localPlayer) return true;
            try
            {
                Adopt(p);
                bool onGround = p.IsOnGround();
                if (_flying && (p.IsDead() || p.IsAttached() || p.IsSwimming() || p.IsTeleporting() || !WearsHolder(p)))
                    Stop(p);

                bool was = _flying;
                Step(ref _gauge, ref _flying, onGround, dt,
                    CapeFlightConfig.FlySecondsNow, CapeFlightConfig.RegenSecondsNow, CapeFlightConfig.Sabotage);
                if (was && !_flying) { _flying = true; Stop(p); }   // 着地・ゲージ切れ。重力を戻す
                if (!_flying) return true;

                Fly(p, dt);
                return false;
            }
            catch (Exception e)
            {
                // 動きが落ちたら、以後は何もしない（毎フレーム落ち続けない）。
                _motionFailed = true;
                _flying = false;
                try { Rigidbody body = RBody(p); if (body != null) body.useGravity = true; } catch { }
                Plugin.Log.LogWarning("[CapeFlight] 飛行の処理が落ちたので無効にした: " + e.GetType().Name + ": " + e.Message);
                return true;
            }
        }

        /// <summary>
        /// `Character.UpdateDebugFly` と同じ手順に沿って書いた（THIRD_PARTY_NOTICES.md）。違いは、速さ（走る速さ）・m_lastGroundTouch の扱い・上下の動かし方。
        /// 🔴 上下は「見ている向きへ進む」（2026-10-08 作者決裁）。前後の入力を、見ている向き（上下込み）に沿わせる。
        ///    元の手順のままでは「ジャンプを押している間は上昇・しゃがみで下降」だったが、ジャンプの押し直しは飛行の終了でもあるので、
        ///    上昇できるのが飛び始めの1回だけになっていた。ジャンプとしゃがみでは上下しない。
        /// </summary>
        private static void Fly(Player p, float dt)
        {
            DUpdateBodyFriction(p);     // UpdateMotion の先頭と同じ

            float speed = p.m_runSpeed * DRunSpeedFactor(p);
            Vector3 target = FlyDir(RMoveDir(p), p.GetLookDir()) * speed;

            Vector3 vel = Vector3.Lerp(RCurrentVel(p), target, 0.5f);
            RCurrentVel(p) = vel;
            Rigidbody body = RBody(p);
            body.linearVelocity = vel;
            body.useGravity = false;
            RLastGroundTouch(p) += Time.fixedDeltaTime;
            RMaxAirAltitude(p) = p.transform.position.y;
            body.rotation = Quaternion.RotateTowards(p.transform.rotation, RLookYaw(p), p.m_turnSpeed * dt);
            body.angularVelocity = Vector3.zero;
            DUpdateEyeRotation(p);
        }

        /// <summary>
        /// 飛ぶ向き。`move` は水平の入力の向き（`m_moveDir`＝見ている向きを寝かせた前後左右）、`look` は見ている向き（上下込み）。
        /// 前後の成分だけを `look` に沿わせ、左右の成分は水平のまま残す。前へ押して上を見れば上昇、下を見れば下降する。
        /// </summary>
        internal static Vector3 FlyDir(Vector3 move, Vector3 look)
        {
            Vector3 flat = new Vector3(look.x, 0f, look.z);
            if (flat.sqrMagnitude < 1e-6f || look.sqrMagnitude < 1e-6f)
            {
                return move;    // 真上・真下を見ている（寝かせた向きが決まらない）ときは、水平のまま
            }
            flat.Normalize();
            float forward = Vector3.Dot(move, flat);    // 前が正・後ろが負
            Vector3 side = move - flat * forward;
            return look.normalized * forward + side;
        }

        // ------------------------------------------------------------------
        // ゲージのバー（スタミナのバーを複製して使う。専用サーバーには Hud が無いので作らない）
        // ------------------------------------------------------------------

        private static GameObject _barRoot;
        private static GuiBar[] _bars;
        private static readonly List<Animator> _barAnims = new List<Animator>();
        private static bool _barFailed;
        private static readonly Color BarColor = new Color(0.55f, 0.85f, 1f, 1f);

        public static void OnHudUpdate(Hud hud)
        {
            if (_barFailed || hud == null) return;
            try
            {
                Player p = Player.m_localPlayer;
                bool show = CapeFlightConfig.On && CapeFlightConfig.ShowBar != null && CapeFlightConfig.ShowBar.Value &&
                            p != null && p == _owner && !p.IsDead() && WearsHolder(p) && (_flying || _gauge < 1f);
                if (!show)
                {
                    if (_barRoot != null && _barRoot.activeSelf) _barRoot.SetActive(false);
                    return;
                }
                if (_barRoot == null && !BuildBar(hud)) return;
                if (!_barRoot.activeSelf) _barRoot.SetActive(true);
                foreach (Animator a in _barAnims)
                    if (a != null) a.SetBool("Visible", true);
                foreach (GuiBar bar in _bars)
                {
                    if (bar == null) continue;
                    bar.SetMaxValue(1f);
                    bar.SetValue(_gauge);
                    bar.SetColor(BarColor);
                }
            }
            catch (Exception e)
            {
                _barFailed = true;
                Plugin.Log.LogWarning("[CapeFlight] ゲージのバーを描けなかったので、バーだけ止めた: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static bool BuildBar(Hud hud)
        {
            RectTransform src = hud.m_staminaBar2Root;
            if (src == null) { _barFailed = true; return false; }
            GameObject go = UnityEngine.Object.Instantiate(src.gameObject, src.parent);
            go.name = "Everheim_CapeFlightBar";
            RectTransform rt = go.transform as RectTransform;
            if (rt != null)
                rt.anchoredPosition = src.anchoredPosition + new Vector2(0f, CapeFlightConfig.BarOffsetY.Value);

            // スタミナの数字（TextMeshPro）は複製に残さない。型を参照していないので、名前で見分けて止める。
            foreach (Behaviour b in go.GetComponentsInChildren<Behaviour>(true))
                if (b != null && b.GetType().Name.IndexOf("TextMeshPro", StringComparison.Ordinal) >= 0) b.enabled = false;

            _barAnims.Clear();
            foreach (Animator a in go.GetComponentsInChildren<Animator>(true))
            {
                if (a == null) continue;
                foreach (AnimatorControllerParameter prm in a.parameters)
                    if (prm.name == "Visible") { _barAnims.Add(a); break; }
            }
            _bars = go.GetComponentsInChildren<GuiBar>(true);
            _barRoot = go;
            if (_bars.Length == 0)
            {
                _barFailed = true;
                go.SetActive(false);
                Plugin.Log.LogWarning("[CapeFlight] スタミナのバーの複製に GuiBar が無かったので、バーを描かない。");
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// 自己検査（検証専用・既定は無効）。専用サーバー（複製）の中で、起動後に1回だけ走る。
    /// プレイヤーが居ないので、核の関数（Step / CanStart / FilterControls）を数える。持ち主の品は ObjectDB から読み戻す。
    /// </summary>
    internal static class CapeFlightCheck
    {
        private const string Tag = "[CapeFlightCheck] ";
        private const float Dt = 0.02f;
        private const float WantFly = 10f;
        private const float WantRegen = 60f;

        private static bool _done;
        private static int _pass, _fail;

        public static void OnSceneUpdate()
        {
            if (_done) return;
            if (CapeFlightConfig.SelfCheck == null || !CapeFlightConfig.SelfCheck.Value) { _done = true; return; }
            if (ZNet.instance == null) return;
            if (!ZNet.instance.IsDedicated()) { _done = true; return; }
            if (ZNetScene.instance == null || ObjectDB.instance == null) return;
            _done = true;   // 🔴 走らせる前に進める（途中で落ちても2回目は走らない）
            try { RunAll(); }
            catch (Exception e)
            {
                _fail++;
                Plugin.Log.LogWarning(Tag + "FAIL 検査の枠組み: 期待=最後まで走る 実測=" + e.GetType().Name + ": " + e.Message);
            }
            string line = Tag + "done pass=" + _pass + " fail=" + _fail;
            if (_fail == 0) Plugin.Log.LogInfo(line); else Plugin.Log.LogWarning(line);
        }

        private static void RunAll()
        {
            float flySec = CapeFlightConfig.FlySeconds.Value;
            float regenSec = CapeFlightConfig.RegenSeconds.Value;
            bool sab = CapeFlightConfig.Sabotage;
            string holders = CapeFlightConfig.Holders.Value;

            // 1. 満タンから10秒飛ぶと空になる（空中で飛び続け、飛行が終わるまでの秒数を数える）
            {
                float g = 1f; bool flying = true; int n = 0;
                while (flying && n < 100000) { CapeFlight.Step(ref g, ref flying, false, Dt, flySec, regenSec, sab); n++; }
                float t = n * Dt;
                Judge("満タンから10秒飛ぶと空になる", Mathf.Abs(t - WantFly) <= 0.05f && g <= 0f && !flying,
                    "10秒（±0.05）で空・飛行が終わる", Num(t) + "秒・残り " + Num(g) + "・飛行中=" + flying);
            }

            // 2. 地上で60秒で満タンに戻る
            {
                float g = 0f; bool flying = false; int n = 0;
                while (g < 1f && n < 100000) { CapeFlight.Step(ref g, ref flying, true, Dt, flySec, regenSec, sab); n++; }
                float t = n * Dt;
                Judge("地上で60秒で満タンに戻る", Mathf.Abs(t - WantRegen) <= 0.1f && g >= 1f,
                    "60秒（±0.1）で満タン", Num(t) + "秒・残り " + Num(g));
            }

            // 3. 空中では回復しない（飛ばずに空中に60秒いる）
            {
                float g = 0.3f; bool flying = false;
                int n = Mathf.RoundToInt(WantRegen / Dt);
                for (int i = 0; i < n; i++) CapeFlight.Step(ref g, ref flying, false, Dt, flySec, regenSec, sab);
                Judge("空中では回復しない", Mathf.Approximately(g, 0.3f), "0.3 のまま", Num(g));
            }

            // 4. 飛行中は攻撃とブロックができない（入力の判定の関数）
            {
                bool a = true, ah = true, s = true, sh = true, b = true, bh = true;
                CapeFlight.FilterControls(true, ref a, ref ah, ref s, ref sh, ref b, ref bh);
                int left = Count(a, ah, s, sh, b, bh);
                bool a2 = true, ah2 = true, s2 = true, sh2 = true, b2 = true, bh2 = true;
                CapeFlight.FilterControls(false, ref a2, ref ah2, ref s2, ref sh2, ref b2, ref bh2);
                int kept = Count(a2, ah2, s2, sh2, b2, bh2);
                Judge("飛行中は攻撃とブロックができない", left == 0 && kept == 6,
                    "飛行中に通る入力 0/6・地上で通る入力 6/6", "飛行中 " + left + "/6・地上 " + kept + "/6");
            }

            // 5. 持ち主でないマントでは始まらない
            {
                bool other = CapeFlight.CanStart(true, "CapeFeather", holders, false, false, 1f);
                bool none = CapeFlight.CanStart(true, null, holders, false, false, 1f);
                bool ground = CapeFlight.CanStart(true, "ShawesomeCape", holders, true, false, 1f);
                bool empty = CapeFlight.CanStart(true, "ShawesomeCape", holders, false, false, 0f);
                bool h1 = CapeFlight.CanStart(true, "ShawesomeCape", holders, false, false, 1f);
                bool h2 = CapeFlight.CanStart(true, "jmcgoddess", holders, false, false, 1f);
                Judge("持ち主でないマントでは始まらない", !other && !none && !ground && !empty && h1 && h2,
                    "羽のケープ=False・無し=False・地上=False・空のゲージ=False・ShawesomeCape=True・jmcgoddess=True",
                    "羽のケープ=" + other + "・無し=" + none + "・地上=" + ground + "・空のゲージ=" + empty +
                    "・ShawesomeCape=" + h1 + "・jmcgoddess=" + h2);
            }

            // 6. 着地すると飛行が終わる（ゲージは残る）
            {
                float g = 0.5f; bool flying = true;
                CapeFlight.Step(ref g, ref flying, true, Dt, flySec, regenSec, sab);
                Judge("着地すると飛行が終わる", !flying && Mathf.Approximately(g, 0.5f), "飛行中=False・残り 0.5", "飛行中=" + flying + "・残り " + Num(g));
            }

            // 7. 持ち主の品が ObjectDB にあり、肩の装備である（実データの読み戻し）
            {
                List<string> seen = new List<string>();
                bool ok = true;
                int count = 0;
                foreach (string raw in holders.Split(','))
                {
                    string name = raw.Trim();
                    if (name.Length == 0) continue;
                    count++;
                    GameObject prefab = ObjectDB.instance.GetItemPrefab(name);
                    ItemDrop drop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
                    if (drop == null) { ok = false; seen.Add(name + "=無い"); continue; }
                    ItemDrop.ItemData.SharedData sd = drop.m_itemData.m_shared;
                    if (sd.m_itemType != ItemDrop.ItemData.ItemType.Shoulder) ok = false;
                    seen.Add(name + "=" + sd.m_itemType + "（防御 " + Num(sd.m_armor) + "・強化1段ごと " + Num(sd.m_armorPerLevel) +
                             "・最大品質 " + sd.m_maxQuality + "）");
                }
                if (count == 0) Skip("持ち主の品が ObjectDB にある", "Holders が空");
                else Judge("持ち主の品が ObjectDB にある", ok, "全部が Shoulder として在る", string.Join("・", seen));
            }
        }

        private static int Count(params bool[] v)
        {
            int n = 0;
            foreach (bool b in v) if (b) n++;
            return n;
        }

        private static void Judge(string name, bool ok, string expected, string actual)
        {
            if (ok)
            {
                _pass++;
                Plugin.Log.LogInfo(Tag + "PASS " + name + ": " + actual);
            }
            else
            {
                _fail++;
                Plugin.Log.LogWarning(Tag + "FAIL " + name + ": 期待=" + expected + " 実測=" + actual);
            }
        }

        private static void Skip(string name, string reason)
        {
            Plugin.Log.LogWarning(Tag + "SKIP " + name + ": " + reason);
        }

        private static string Num(float v)
        {
            return v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    [HarmonyPatch(typeof(Player), "SetControls")]
    public static class Player_SetControls_CapeFlight
    {
        private static void Prefix(Player __instance, ref bool attack, ref bool attackHold, ref bool secondaryAttack,
            ref bool secondaryAttackHold, ref bool block, ref bool blockHold, ref bool jump, ref bool crouch, ref bool dodge)
        {
            CapeFlight.OnControls(__instance, ref attack, ref attackHold, ref secondaryAttack, ref secondaryAttackHold,
                ref block, ref blockHold, ref jump, ref crouch, ref dodge);
        }
    }

    [HarmonyPatch(typeof(Character), "UpdateMotion")]
    public static class Character_UpdateMotion_CapeFlight
    {
        private static bool Prefix(Character __instance, float dt)
        {
            return CapeFlight.OnMotion(__instance, dt);
        }
    }

    [HarmonyPatch(typeof(Hud), "Update")]
    public static class Hud_Update_CapeFlight
    {
        private static void Postfix(Hud __instance)
        {
            CapeFlight.OnHudUpdate(__instance);
        }
    }

    /// <summary>ワールドの読み込みが済んだ後に1回だけ自己検査を走らせる。無効なら最初の1回で降りる。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_CapeFlightCheck
    {
        private static void Postfix()
        {
            CapeFlightCheck.OnSceneUpdate();
        }
    }
}
