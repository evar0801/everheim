using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **掴みの右腕を「狙っている相手のその時の位置」へ向け直す**（[V-249]・節 `66_GrabAim`・既定は有効）。
    ///
    /// 何をするか（3つ）:
    ///   ① 腕: 掴みのステートの間だけ、動きが当たった後（`CharacterAnimEvent.CustomLateUpdate` の後）に
    ///      右の上腕・前腕を相手の位置へ解き直す。腰と上半身は触らない。効かせる強さは時刻で 0 → 1 → 0。
    ///   ② 手の速さ一定: 手を伸ばす区間（`ReachStart`〜`HitTime`）の再生の速さを、相手までの距離で変える。
    ///      当たる合図（`Hit@秒`）は動きの中にあるので、再生の速さを変えると合図ごとずれる。
    ///      速さは動きの後に決め、本体が物理の刻みで 1 へ戻した直後に入れ直す（`FixedTick`）。
    ///   ③ 当たり: 当たりは手の骨では決まらない（`Attack.DoMeleeAttack` が、足元＋`m_attackHeight` の高さを水平に払う）。
    ///      届く範囲の内なら、払う高さを相手の高さへ合わせ、射程が足りなければ伸ばす。
    ///
    /// 届く範囲の外（腕の長さ × `MaxReach` より遠い・近すぎる・正面から `MaxSideAngle` より横）なら何もしない
    /// ＝動きに焼いてある固定の位置へ打つ（速さも当たりも元のまま）。
    ///
    /// 誰の画面で動くか:
    ///   ②③は長老を受け持つ画面だけ（再生の速さは本体の `ZSyncAnimation` が ZDO で他の画面へ配る）。
    ///   ①は全部の画面。受け持ちが狙いの相手（`MonsterAI.GetTargetCreature`）を長老の ZDO に書き、他の画面はそれを読む。
    ///   🔴 他の画面で腕が向くか（ZDO の読み）は、複製のサーバー1台では確かめられていない。
    ///
    /// 🔴 時刻の既定値は、地上用の掴み（`everheim_grab`・当たる 0.45）に合わせてある（複製で測った値）。
    ///    時刻は全部のステートで1組なので、空中用の掴み（`air_grab`・引く 0.15・当たる 0.30・握る 0.38）には合っていない。
    /// </summary>
    internal static class GrabAimConfig
    {
        public const string Section = "66_GrabAim";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Creature;
        public static ConfigEntry<string> Attacks;
        public static ConfigEntry<string> States;
        public static ConfigEntry<float> ReachStart;
        public static ConfigEntry<float> HitTime;
        public static ConfigEntry<float> GrabTime;
        public static ConfigEntry<float> ReleaseEnd;
        public static ConfigEntry<float> HandSpeed;
        public static ConfigEntry<float> MinAnimSpeed;
        public static ConfigEntry<float> MaxAnimSpeed;
        public static ConfigEntry<float> MaxReach;
        public static ConfigEntry<float> MaxSideAngle;
        public static ConfigEntry<bool> HitFollows;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "掴みの右腕を、狙っている相手のその時の位置へ向け直す。false にすると、浮いた相手に掴みが当たらない（固定の位置へ打つ）。");
            Creature = config.Bind(Section, "Creature", "gd_king", "効かせる生き物（prefab 名）。");
            Attacks = config.Bind(Section, "Attacks", "Everheim_elder_grab",
                "当たりを相手の高さへ合わせる攻撃（アイテム名のカンマ区切り）。");
            States = config.Bind(Section, "States", "everheim_grab,everheim_airgrab",
                "腕を向け直すステート（Animator のステート名のカンマ区切り）。");
            // 🔴 以前の既定は `everheim_air_grab` だったが、そういう名前のステートは無い（実際は `everheim_airgrab`・[V-257]）。
            //    cfg に残った古い既定を直す（手で変えた値には触らない）。
            if (States.Value == "everheim_grab,everheim_air_grab") States.Value = "everheim_grab,everheim_airgrab";
            // 🔴 2026-11-10 に掴みの動きを遅くした（当たる 0.45 → 0.85秒・全体 1.23 → 2.20秒。作者「しゃがむまでのスピードを遅くして」）。
            //    時刻の既定もそれに合わせた（前は 0.25 / 0.45 / 0.55 / 0.75）。cfg に前の既定が残っていれば直す（手で変えた値には触らない）
            ReachStart = config.Bind(Section, "ReachStart", 0.50f,"手を伸ばし始める時刻（動きの中の秒）。ここから腕が相手へ向き始める。");
            HitTime = config.Bind(Section, "HitTime", 0.85f,"当たる時刻（動きの中の秒。`Hit@秒` と同じ値）。ここで腕が相手の位置に着く。");
            GrabTime = config.Bind(Section, "GrabTime", 0.97f,"握る時刻（動きの中の秒）。ここまでは相手の位置に手を置いたまま。");
            ReleaseEnd = config.Bind(Section, "ReleaseEnd", 1.30f,"腕を動きへ戻し終える時刻（動きの中の秒）。握った後の振りはここから動きのまま。");
            if (Mathf.Approximately(ReachStart.Value, 0.25f) && Mathf.Approximately(HitTime.Value, 0.45f) &&
                Mathf.Approximately(GrabTime.Value, 0.55f) && Mathf.Approximately(ReleaseEnd.Value, 0.75f))
            {
                ReachStart.Value = 0.50f; HitTime.Value = 0.85f; GrabTime.Value = 0.97f; ReleaseEnd.Value = 1.30f;
            }
            HandSpeed = config.Bind(Section, "HandSpeed", 20f,
                new ConfigDescription("手の速さ（m/秒）。手を伸ばし始めた時の手から相手までの距離をこの速さで進む、として再生の速さを決める。",
                    new AcceptableValueRange<float>(2f, 80f)));
            MinAnimSpeed = config.Bind(Section, "MinAnimSpeed", 0.4f,
                new ConfigDescription("手を伸ばす区間の再生の速さの下限（遠い相手ほど遅くなる。その下限）。", new AcceptableValueRange<float>(0.1f, 1f)));
            MaxAnimSpeed = config.Bind(Section, "MaxAnimSpeed", 2f,
                new ConfigDescription("手を伸ばす区間の再生の速さの上限（近い相手ほど速くなる。その上限）。", new AcceptableValueRange<float>(1f, 5f)));
            MaxReach = config.Bind(Section, "MaxReach", 1.0f,
                new ConfigDescription("届く範囲の上限（肩から相手までの距離 ÷ 腕の長さ）。これより遠いと向け直さず、固定の位置へ打つ。",
                    new AcceptableValueRange<float>(0.5f, 1.5f)));
            MaxSideAngle = config.Bind(Section, "MaxSideAngle", 70f,
                new ConfigDescription("届く範囲の横の上限（正面からの角度）。これより横だと向け直さない。", new AcceptableValueRange<float>(10f, 180f)));
            HitFollows = config.Bind(Section, "HitFollows", true,
                "届く範囲の内なら、当たりの高さを相手の高さへ合わせる（false なら当たりは `.motion` の設定のまま）。");

            ServerConfig.Register("gaOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("gaWho", () => Creature.Value);
            ServerConfig.Register("gaAtk", () => Attacks.Value);
            ServerConfig.Register("gaSt", () => States.Value);
            ServerConfig.Register("gaT0", () => Inv(ReachStart.Value));
            ServerConfig.Register("gaT1", () => Inv(HitTime.Value));
            ServerConfig.Register("gaT2", () => Inv(GrabTime.Value));
            ServerConfig.Register("gaT3", () => Inv(ReleaseEnd.Value));
            ServerConfig.Register("gaSpd", () => Inv(HandSpeed.Value));
            ServerConfig.Register("gaMin", () => Inv(MinAnimSpeed.Value));
            ServerConfig.Register("gaMax", () => Inv(MaxAnimSpeed.Value));
            ServerConfig.Register("gaReach", () => Inv(MaxReach.Value));
            ServerConfig.Register("gaSide", () => Inv(MaxSideAngle.Value));
            ServerConfig.Register("gaHit", () => HitFollows.Value ? "1" : "0");
        }

        private static string Inv(float v)
        {
            return v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    internal static class GrabAim
    {
        /// <summary>1コマぶんの測定（検証専用。`GrabProbe` が受け取る）。</summary>
        internal struct Sample
        {
            public Character Who;
            public float Clip;        // 動きの中の秒
            public float Weight;      // 効かせた強さ 0〜1
            public float SpeedSet;    // このコマで設定した再生の速さ（設定していなければ 0）
            public bool HasTarget;
            public bool Reachable;
            public float Reach;       // 肩から相手までの距離
            public float ArmLen;      // 腕の長さ（肩〜肘＋肘〜手先）
            public Vector3 Shoulder;
            public Vector3 Before;    // 向け直す前の手先
            public Vector3 After;     // 向け直した後の手先
            public Vector3 Target;
            public bool Applied;      // 実際に骨を動かしたか
        }

        /// <summary>🔴 検証専用。null でなければ、無効のときも測るだけ測って渡す。</summary>
        internal static Action<Sample> Probe;
        /// <summary>🔴 検証専用。狙いの相手の上書き（AI を止めて測るとき）。</summary>
        internal static Character ProbeTarget;
        /// <summary>🔴 検証専用。-1 = cfg のまま／0 = 測るだけ／1 = 効かせる。</summary>
        internal static int ProbeOverride = -1;

        private const string KeyUser = "everheim_grab_tgt_u";
        private const string KeyId = "everheim_grab_tgt_i";

        private sealed class St
        {
            public bool Skip;
            public Character Ch;
            public Animator Anim;
            public ZNetView Nview;
            public BaseAI Ai;
            public bool BonesTried, BonesOk;
            public Transform Upper, Lower, Tip;
            public bool InGrab;
            public float LastClip;
            public bool FrozenSet;
            public Vector3 Frozen;
            public float Gate;
            public bool SpeedDecided, SpeedSet;
            public float ReachSpeed = 1f;
            public long WUser; public uint WId; public bool Wrote;
            public long RUser; public uint RId; public Character RTgt;
        }

        private static readonly Dictionary<CharacterAnimEvent, St> _byEvent = new Dictionary<CharacterAnimEvent, St>();
        private static readonly Dictionary<Character, St> _byChar = new Dictionary<Character, St>();

        private static readonly AccessTools.FieldRef<CharacterAnimEvent, Character> _evChar =
            AccessTools.FieldRefAccess<CharacterAnimEvent, Character>("m_character");
        private static readonly AccessTools.FieldRef<CharacterAnimEvent, Animator> _evAnim =
            AccessTools.FieldRefAccess<CharacterAnimEvent, Animator>("m_animator");
        private static readonly AccessTools.FieldRef<CharacterAnimEvent, ZNetView> _evView =
            AccessTools.FieldRefAccess<CharacterAnimEvent, ZNetView>("m_nview");
        private static readonly FieldInfo _atkChar = AccessTools.Field(typeof(Attack), "m_character");
        private static readonly FieldInfo _atkWeapon = AccessTools.Field(typeof(Attack), "m_weapon");

        private static string _statesRaw;
        private static int[] _stateHashes = new int[0];

        private static bool On
        {
            get
            {
                if (ProbeOverride >= 0) return ProbeOverride == 1;
                return GrabAimConfig.Enabled != null &&
                       ServerConfig.GetInt("gaOn", GrabAimConfig.Enabled.Value ? 1 : 0) == 1;
            }
        }

        private static float T(string key, ConfigEntry<float> e) { return ServerConfig.GetFloat(key, e.Value); }

        // ------------------------------------------------------------------
        // 動きの後（全部の画面）
        // ------------------------------------------------------------------

        public static void LateTick(CharacterAnimEvent ev, float dt)
        {
            if (GrabAimConfig.Enabled == null || ev == null) return;
            bool apply = On;
            if (!apply && Probe == null) return;

            St s = Get(ev);
            if (s == null || s.Skip) return;

            float clip;
            if (!TryClipTime(s.Anim, out clip)) { if (s.InGrab) End(s); return; }
            if (!s.InGrab || clip < s.LastClip - 0.05f) Begin(s);
            s.LastClip = clip;

            if (s.Nview == null || !s.Nview.IsValid()) return;
            bool owner = s.Nview.IsOwner();
            // 受け持ちが移ったら、速さを入れ直すのをやめる（移った先は本体が ZDO の値を入れる）。
            if (!owner) s.SpeedSet = false;

            float t0 = T("gaT0", GrabAimConfig.ReachStart), t1 = T("gaT1", GrabAimConfig.HitTime);
            float t2 = T("gaT2", GrabAimConfig.GrabTime), t3 = T("gaT3", GrabAimConfig.ReleaseEnd);
            if (t1 < t0 + 0.01f) t1 = t0 + 0.01f;
            if (t2 < t1) t2 = t1;
            if (t3 < t2 + 0.01f) t3 = t2 + 0.01f;

            Character tgt = ResolveTarget(s, owner, apply);
            Vector3 point = Vector3.zero;
            bool has = false;
            if (s.FrozenSet) { point = s.Frozen; has = true; }
            else if (tgt != null && !tgt.IsDead()) { point = tgt.GetCenterPoint(); has = true; }
            // 当たった後は、押されて動く相手を追わない（当たった時の位置に手を置いたままにする）。
            if (has && !s.FrozenSet && clip >= t1) { s.Frozen = point; s.FrozenSet = true; }

            if (!EnsureBones(s)) return;
            Vector3 a = s.Upper.position, b = s.Lower.position, c = s.Tip.position;
            float arm = Vector3.Distance(a, b) + Vector3.Distance(b, c);
            float reach = 0f;
            bool reachable = has && Reachable(s.Ch, a, point, arm, out reach);

            float gateTo = reachable ? 1f : 0f;
            s.Gate = clip < t0 ? gateTo : Mathf.MoveTowards(s.Gate, gateTo, dt / 0.08f);
            float w = Envelope(clip, t0, t1, t2, t3) * s.Gate;

            float speedSet = 0f;
            if (apply && owner) speedSet = UpdateSpeed(s, clip, t0, t1, reachable, c, point);

            Vector3 after = c;
            bool applied = false;
            if (apply && w > 0.001f)
            {
                Solve(s, a, b, c, Vector3.Lerp(c, point, w));
                after = s.Tip.position;
                applied = true;
            }

            if (Probe != null)
                Probe(new Sample
                {
                    Who = s.Ch, Clip = clip, Weight = w, SpeedSet = speedSet, HasTarget = has, Reachable = reachable,
                    Reach = reach, ArmLen = arm, Shoulder = a, Before = c, After = after, Target = point, Applied = applied
                });
        }

        /// <summary>掴みのステートに居るなら、動きの中の秒を返す（つなぎの途中は、つなぎ先を見る）。</summary>
        internal static bool TryClipTime(Animator an, out float clip)
        {
            clip = 0f;
            if (an == null) return false;
            string raw = ServerConfig.GetString("gaSt", GrabAimConfig.States.Value);
            if (raw != _statesRaw)
            {
                var list = new List<int>();
                foreach (string p in raw.Split(','))
                    if (p.Trim().Length > 0) list.Add(Animator.StringToHash(p.Trim()));
                _stateHashes = list.ToArray();
                _statesRaw = raw;
            }
            AnimatorStateInfo cur = an.GetCurrentAnimatorStateInfo(0);
            if (IsGrab(cur.shortNameHash)) { clip = cur.normalizedTime * ClipLength(an, false, cur); return true; }
            if (an.IsInTransition(0))
            {
                AnimatorStateInfo nx = an.GetNextAnimatorStateInfo(0);
                if (IsGrab(nx.shortNameHash)) { clip = nx.normalizedTime * ClipLength(an, true, nx); return true; }
            }
            return false;
        }

        private static readonly List<AnimatorClipInfo> _clipBuf = new List<AnimatorClipInfo>();

        /// <summary>
        /// 動きそのものの長さ（秒）。🔴 `AnimatorStateInfo.length` は「今の再生の速さでの長さ」で、
        /// 速さを 0.549 にすると 1.23秒 が 2.24秒 と読める（実測）。これで時刻を出すと、速さを変えた次のコマで
        /// 時刻が先へ飛び、伸ばす区間を出たと誤って判定する。クリップの長さは速さで変わらない。
        /// </summary>
        private static float ClipLength(Animator an, bool next, AnimatorStateInfo si)
        {
            _clipBuf.Clear();
            if (next) an.GetNextAnimatorClipInfo(0, _clipBuf);
            else an.GetCurrentAnimatorClipInfo(0, _clipBuf);
            if (_clipBuf.Count > 0 && _clipBuf[0].clip != null) return _clipBuf[0].clip.length;
            return si.length * Mathf.Max(0.0001f, an.speed);
        }

        private static bool IsGrab(int hash)
        {
            for (int i = 0; i < _stateHashes.Length; i++) if (_stateHashes[i] == hash) return true;
            return false;
        }

        private static St Get(CharacterAnimEvent ev)
        {
            St s;
            if (_byEvent.TryGetValue(ev, out s)) return s;

            s = new St();
            s.Ch = _evChar(ev);
            s.Anim = _evAnim(ev);
            s.Nview = _evView(ev);
            string who = s.Ch != null ? s.Ch.name.Replace("(Clone)", "") : "";
            if (s.Ch == null || s.Anim == null || who != ServerConfig.GetString("gaWho", GrabAimConfig.Creature.Value))
                s.Skip = true;
            else
            {
                s.Ai = s.Ch.GetComponent<BaseAI>();
                _byChar[s.Ch] = s;
            }

            if (_byEvent.Count > 256) Prune();
            _byEvent[ev] = s;
            return s;
        }

        private static void Prune()
        {
            var dead = new List<CharacterAnimEvent>();
            foreach (var kv in _byEvent) if (kv.Key == null) dead.Add(kv.Key);
            foreach (CharacterAnimEvent d in dead) _byEvent.Remove(d);
            var deadC = new List<Character>();
            foreach (var kv in _byChar) if (kv.Key == null) deadC.Add(kv.Key);
            foreach (Character d in deadC) _byChar.Remove(d);
        }

        private static void Begin(St s)
        {
            s.InGrab = true;
            s.FrozenSet = false;
            s.Gate = 0f;
            s.SpeedDecided = false;
            s.ReachSpeed = 1f;
        }

        private static void End(St s)
        {
            s.InGrab = false;
            s.FrozenSet = false;
            // 🔴 伸ばす区間の途中で技が切れたとき、再生の速さを残さない。
            ClearSpeed(s);
        }

        /// <summary>
        /// 自分が入れた速さのままなら 1 に戻す。ほかの処理が変えた後（当たった時の一瞬の止め、など）なら触らない。
        /// </summary>
        private static void ClearSpeed(St s)
        {
            if (s.SpeedSet && s.Anim != null && Mathf.Approximately(s.Anim.speed, s.ReachSpeed)) s.Anim.speed = 1f;
            s.SpeedSet = false;
        }

        /// <summary>
        /// 🔴 本体の `CharacterAnimEvent.CustomFixedUpdate` の後（受け持ちの画面）。
        /// 本体は「攻撃中でない・動ける」とき、物理の刻みごとに再生の速さを 1 へ戻す。攻撃中かどうかは
        /// ステートの tag（`attack`）で決まる（`Humanoid.InAttack`）。掴みのステートではこれが false と読める。
        /// そのため、動きの後（`LateTick`）で入れた速さは次のコマの動きが進む前に消えていた。
        /// ここで入れ直すと、次のコマの動きは入れた速さで進む。
        /// </summary>
        public static void FixedTick(CharacterAnimEvent ev)
        {
            if (GrabAimConfig.Enabled == null || ev == null) return;
            St s;
            if (!_byEvent.TryGetValue(ev, out s) || s.Skip || !s.SpeedSet || s.Anim == null) return;
            // 1 以外（一瞬の止めなど、本体やほかの処理が入れた値）は上書きしない。
            if (Mathf.Approximately(s.Anim.speed, 1f)) s.Anim.speed = s.ReachSpeed;
        }

        private static bool EnsureBones(St s)
        {
            if (s.BonesTried) return s.BonesOk;
            s.BonesTried = true;
            try
            {
                // 🔴 人型でない Animator では GetBoneTransform が落ちる。先に isHuman を見る。
                if (s.Anim.isHuman && s.Anim.avatar != null)
                {
                    s.Upper = s.Anim.GetBoneTransform(HumanBodyBones.RightUpperArm);
                    s.Lower = s.Anim.GetBoneTransform(HumanBodyBones.RightLowerArm);
                    Transform hand = s.Anim.GetBoneTransform(HumanBodyBones.RightHand);
                    // 手先は中指の付け根（手のひらのあたり）。無ければ手首。
                    Transform mid = s.Anim.GetBoneTransform(HumanBodyBones.RightMiddleProximal);
                    s.Tip = mid != null ? mid : hand;
                }
            }
            catch (Exception) { }
            s.BonesOk = s.Upper != null && s.Lower != null && s.Tip != null;
            if (!s.BonesOk)
                FirstN.Log("grabaim_bones", 2, "[Everheim/grabaim] 右腕の骨が取れない（人型でない）。向け直さない。");
            return s.BonesOk;
        }

        /// <summary>狙いの相手。受け持ちは AI の標的を ZDO に書き、他の画面は ZDO から読む。</summary>
        private static Character ResolveTarget(St s, bool owner, bool apply)
        {
            if (ProbeTarget != null) return ProbeTarget;
            ZDO zdo = s.Nview.GetZDO();
            if (owner)
            {
                Character t = s.Ai != null ? s.Ai.GetTargetCreature() : null;
                if (apply && zdo != null && !s.FrozenSet)
                {
                    ZDOID id = t != null ? t.GetZDOID() : ZDOID.None;
                    if (!s.Wrote || id.UserID != s.WUser || id.ID != s.WId)
                    {
                        zdo.Set(KeyUser, id.UserID);
                        zdo.Set(KeyId, (int)id.ID);
                        s.WUser = id.UserID; s.WId = id.ID; s.Wrote = true;
                    }
                }
                return t;
            }

            if (zdo == null) return null;
            long u = zdo.GetLong(KeyUser, 0L);
            uint i = (uint)zdo.GetInt(KeyId, 0);
            if (u == 0L && i == 0u) return null;
            if (s.RTgt == null || s.RUser != u || s.RId != i)
            {
                s.RTgt = null; s.RUser = u; s.RId = i;
                List<Character> all = Character.GetAllCharacters();
                for (int k = 0; k < all.Count; k++)
                {
                    if (all[k] == null) continue;
                    ZDOID id = all[k].GetZDOID();
                    if (id.UserID == u && id.ID == i) { s.RTgt = all[k]; break; }
                }
            }
            return s.RTgt;
        }

        /// <summary>届く範囲の内か（遠すぎ・近すぎ・横すぎを外す）。</summary>
        private static bool Reachable(Character boss, Vector3 shoulder, Vector3 point, float arm, out float reach)
        {
            reach = Vector3.Distance(shoulder, point);
            if (arm <= 0.01f) return false;
            if (reach > arm * T("gaReach", GrabAimConfig.MaxReach)) return false;
            if (reach < arm * 0.2f) return false;
            Vector3 d = point - boss.transform.position;
            d.y = 0f;
            if (d.sqrMagnitude > 0.01f &&
                Vector3.Angle(boss.transform.forward, d) > T("gaSide", GrabAimConfig.MaxSideAngle)) return false;
            return true;
        }

        private static float Envelope(float clip, float t0, float t1, float t2, float t3)
        {
            if (clip <= t0 || clip >= t3) return 0f;
            if (clip < t1) return Mathf.SmoothStep(0f, 1f, (clip - t0) / (t1 - t0));
            if (clip <= t2) return 1f;
            return 1f - Mathf.SmoothStep(0f, 1f, (clip - t2) / (t3 - t2));
        }

        /// <summary>
        /// 手の速さ一定。伸ばし始めた時の「手から相手までの距離」を `HandSpeed` で進む、として
        /// 伸ばす区間の再生の速さを1回だけ決める。区間を出たら 1 に戻す。
        /// </summary>
        private static float UpdateSpeed(St s, float clip, float t0, float t1, bool reachable, Vector3 hand, Vector3 point)
        {
            if (clip >= t0 && clip < t1)
            {
                if (!s.SpeedDecided)
                {
                    s.SpeedDecided = true;
                    s.ReachSpeed = 1f;
                    if (reachable)
                    {
                        float dist = Vector3.Distance(hand, point);
                        float secs = dist / Mathf.Max(0.1f, T("gaSpd", GrabAimConfig.HandSpeed));
                        float want = (t1 - t0) / Mathf.Max(0.01f, secs);
                        s.ReachSpeed = Mathf.Clamp(want, T("gaMin", GrabAimConfig.MinAnimSpeed), T("gaMax", GrabAimConfig.MaxAnimSpeed));
                    }
                }
                s.Anim.speed = s.ReachSpeed;
                s.SpeedSet = true;
                return s.ReachSpeed;
            }
            ClearSpeed(s);
            return 0f;
        }

        /// <summary>
        /// 肩 a・肘 b・手先 c の2本の骨を、手先が goal に来るように解く。肘の曲がる向きは今の向きを引き継ぐ。
        /// 手首から先は前腕に付いて回るだけ（手首の曲げは動きのまま）。
        /// </summary>
        private static void Solve(St s, Vector3 a, Vector3 b, Vector3 c, Vector3 goal)
        {
            float lab = Vector3.Distance(a, b), lcb = Vector3.Distance(b, c);
            Vector3 at = goal - a;
            float lat = at.magnitude;
            if (lat < 0.001f || lab < 0.001f || lcb < 0.001f) return;
            Vector3 dir = at / lat;
            lat = Mathf.Clamp(lat, Mathf.Abs(lab - lcb) + 0.01f, lab + lcb - 0.01f);

            Vector3 acn = (c - a).normalized;
            Vector3 h = (b - a) - acn * Vector3.Dot(b - a, acn);
            if (h.sqrMagnitude < 0.0001f) h = -s.Ch.transform.up;
            h = Quaternion.FromToRotation(acn, dir) * h;
            Vector3 hp = h - dir * Vector3.Dot(h, dir);
            if (hp.sqrMagnitude < 0.0001f) hp = Vector3.Cross(dir, s.Ch.transform.right);
            hp.Normalize();

            float x = (lab * lab - lcb * lcb + lat * lat) / (2f * lat);
            float y = Mathf.Sqrt(Mathf.Max(0f, lab * lab - x * x));
            Vector3 b2 = a + dir * x + hp * y;
            Vector3 c2 = a + dir * lat;

            s.Upper.rotation = Quaternion.FromToRotation(b - a, b2 - a) * s.Upper.rotation;
            Vector3 bn = s.Lower.position, cn = s.Tip.position;
            s.Lower.rotation = Quaternion.FromToRotation(cn - bn, c2 - bn) * s.Lower.rotation;
        }

        // ------------------------------------------------------------------
        // 当たり（受け持ちの画面だけ。`DoMeleeAttack` は受け持ちでしか走らない）
        // ------------------------------------------------------------------

        public static void BeforeMelee(Attack atk)
        {
            if (GrabAimConfig.Enabled == null || atk == null || !On) return;
            if (ServerConfig.GetInt("gaHit", GrabAimConfig.HitFollows.Value ? 1 : 0) != 1) return;

            Humanoid h = _atkChar != null ? _atkChar.GetValue(atk) as Humanoid : null;
            ItemDrop.ItemData w = _atkWeapon != null ? _atkWeapon.GetValue(atk) as ItemDrop.ItemData : null;
            if (h == null || w == null) return;
            // 🔴 `w.m_dropPrefab` は空のことがある（`BossFights.SameItem` の説明）。品と動きの名前で見分ける。
            if (!NameIn(BossFights.ItemNameOf(h, w), ServerConfig.GetString("gaAtk", GrabAimConfig.Attacks.Value))) return;
            // 🔴 当たりの起点が骨になっている攻撃は扱わない（足元からの高さ、という前提が崩れる）。
            if (!string.IsNullOrEmpty(atk.m_attackOriginJoint)) return;

            St s;
            if (!_byChar.TryGetValue(h, out s) || s.Skip || !EnsureBones(s)) return;

            Character tgt = ProbeTarget != null ? ProbeTarget : (s.Ai != null ? s.Ai.GetTargetCreature() : null);
            Vector3 point;
            if (s.FrozenSet) point = s.Frozen;
            else if (tgt != null && !tgt.IsDead()) point = tgt.GetCenterPoint();
            else return;

            Vector3 a = s.Upper.position;
            float arm = Vector3.Distance(a, s.Lower.position) + Vector3.Distance(s.Lower.position, s.Tip.position);
            float reach;
            if (!Reachable(h, a, point, arm, out reach)) return;   // 外＝`.motion` の設定のまま（固定の位置へ打つ）

            Vector3 d = point - h.transform.position;
            float height = d.y;
            d.y = 0f;
            float need = d.magnitude + 0.5f;
            float beforeH = atk.m_attackHeight, beforeR = atk.m_attackRange;
            atk.m_attackHeight = height;
            if (need > atk.m_attackRange) atk.m_attackRange = need;

            FirstN.Log("grabaim_hit", 12,
                $"[Everheim/grabaim] 当たりを相手の高さへ合わせた: 高さ {ServerConfig.Num(beforeH)} → {ServerConfig.Num(atk.m_attackHeight)}・" +
                $"射程 {ServerConfig.Num(beforeR)} → {ServerConfig.Num(atk.m_attackRange)}（肩から {ServerConfig.Num(reach)}m／腕 {ServerConfig.Num(arm)}m）。");
        }

        private static bool NameIn(string name, string list)
        {
            foreach (string p in list.Split(','))
                if (p.Trim() == name) return true;
            return false;
        }
    }

    [HarmonyPatch(typeof(CharacterAnimEvent), "CustomLateUpdate", new Type[] { typeof(float) })]
    public static class CharacterAnimEvent_CustomLateUpdate_GrabAim
    {
        private static void Postfix(CharacterAnimEvent __instance, float __0)
        {
            try { GrabAim.LateTick(__instance, __0); }
            catch (Exception e) { FirstN.Log("grabaim_err", 3, $"[Everheim/grabaim] 落ちた: {e}"); }
        }
    }

    [HarmonyPatch(typeof(CharacterAnimEvent), "CustomFixedUpdate", new Type[] { typeof(float) })]
    public static class CharacterAnimEvent_CustomFixedUpdate_GrabAim
    {
        private static void Postfix(CharacterAnimEvent __instance)
        {
            try { GrabAim.FixedTick(__instance); }
            catch (Exception e) { FirstN.Log("grabaim_err3", 3, $"[Everheim/grabaim] 速さの入れ直しで落ちた: {e}"); }
        }
    }

    [HarmonyPatch(typeof(Attack), "DoMeleeAttack", new Type[0])]
    public static class Attack_DoMeleeAttack_GrabAim
    {
        private static void Prefix(Attack __instance)
        {
            try { GrabAim.BeforeMelee(__instance); }
            catch (Exception e) { FirstN.Log("grabaim_err2", 3, $"[Everheim/grabaim] 当たりの合わせで落ちた: {e}"); }
        }
    }
}
