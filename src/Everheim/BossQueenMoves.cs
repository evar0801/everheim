using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 220_QueenMoves — 女王（SeekerQueen）の単発の技を足す（ボスの技の第2波・`docs/design/boss_motion_wave2.md` §3-3・2026-11-10）。
    ///
    /// 作者の言葉:「連携攻撃の案をいったん捨てて、単純にモーションの種類と完成度を挙げていくのはどう？」
    ///             「咆哮はバニラでボスが出現するときの音でいいよ。既存アセットの流用を目指そう。」
    ///
    /// 眠っている物（ゲームのバンドル c4210710 の `SeekerQueen_animator` を UnityPy で読んだ・2026-11-10）:
    ///   - ステート `Attack Slash Combo 1/2/3` は Base Layer に**在る**。ただし、そこへ入る遷移（AnyState・トリガー）が1本も無い。
    ///   - `Combo 1 → Combo 2`（終了 0.80）・`Combo 2 → Combo 3`（終了 0.75）は条件なしの遷移＝Combo 1 に入れば 1→2→3 と流れる。
    ///     Combo 3 は終了 0.85 で 0.5 秒かけて構え（`Movement_Ground`）へ戻る。
    ///   - クリップ: Combo 1 = 1.83秒（当たり 0.85・1.03）／Combo 2 = 1.77秒（0.78・0.96）／Combo 3 = 2.90秒（0.94・1.12）。どれも2回当たる。
    ///   - 🔴 3つのステートにはタグ `attack` が無い。そのままだと `Humanoid.InAttack()` が false になり、AI が技の途中で次の攻撃を始める。
    ///
    /// 作り方（企画 §1 の R1〜R10）:
    ///   - 新しいクリップは焼かない（R10）。バニラのステートを、偽のトリガー名 → `ZSyncAnimation.RPC_SetTrigger` の横取り → `Animator.CrossFade` で鳴らす。
    ///     RPC は全員の画面で走るので、複数人でも同じ動きが見える。ダメージは持ち主の画面のクリップの `Hit` から出る（バニラと同じ道）。
    ///   - Combo のステートにいる間だけ `InAttack()` を true にする（鳴らした Animator だけを見る＝他の生き物には手間をかけない）。
    ///   - 技の間だけアニメの速さを変える（R1・R2・R3・R5）。溜めは当たりへ向けて少しずつ遅く、最後の当たりの後は遅いまま＝長い後隙と余韻。
    ///     速さは持ち主の `Animator.speed` を変えるだけで ZDO が全員へ配り、攻撃が終わると `CharacterAnimEvent.CustomFixedUpdate` が 1 に戻す（フェーダーと同じ型）。
    ///   - 連携は作らない（R9）。乱れ斬りの 1→2→3 は Iron Gate がアニメの中に組んだ流れで、1回の攻撃・1つのトリガーで始まる＝単発の技（企画 §1 の 🔵）。
    ///   - バニラの技と、`BossFights.cs` の4本の斬り（`Everheim_SeekerQueen_Slash1〜4`）には触らない。
    ///
    /// 足す技（和名・役割）:
    ///   ① 乱れ斬り（Ranbu）… Combo 1→2→3 の6回斬り（約5.7秒）。前へ詰めながら斬り続ける＝「1回避けたら終わり」ではなく、最後まで見て避ける技。
    ///      1回は軽い（斬60）・押し出しは薙ぎ払いの 0.06 倍・使い始めは相手まで 6m（薙ぎ払いは 9m）＝懐で使う技。押し出しが強いと1回目で届く距離の外へ出て、残りが空振りになる。溜めは Combo 1 の最初の当たりへ向けて遅くなり、最後の当たりの後は遅く戻る（長い後隙）。
    ///   ② 返し斬り（Kaeshi）… Combo 3 だけ。大きく伸び上がってから前へ倒れ込む重い一撃（斬160。当たりの合図は2回だが、1回目で相手が約11m 飛ぶ）。溜めが一番深く、終わりの余韻が長い＝叩ける隙が一番大きい。
    ///   選ばなかった候補: 「4つ目の斬り」（`attack_slash4`）は `BossFights.cs` の QueenIncludeSlash4（既定 true）で既に単発として出ている。
    ///   「潜って現れる」（`Burrow`）は、バニラの瞬間移動（ステート `Teleport`）と同じ動きなので外した。
    ///
    /// 検証用（既定は無効）:
    ///   - `DumpInventory` … 起動時に、女王の攻撃の数値・ステートの有無・クリップの長さと当たりの時刻をログへ書く。
    ///   - `OnlyMove`      … 名前を書くと、女王はその技しか使わない（`combat_probe.py --cfg 220_QueenMoves.OnlyMove=…`）。
    ///   - 録画の道具（94_SkillRecorder）が有効なときだけ、バニラの技の表示名を和名にし、体力の条件を外す（遊びには出ない）。
    /// </summary>
    internal static class QueenMovesConfig
    {
        public const string Section = "220_QueenMoves";

        public static ConfigEntry<bool> Enabled, Ranbu, Kaeshi, DumpInventory;
        public static ConfigEntry<float> RanbuDamage, RanbuInterval, RanbuWindup, RanbuRecover, RanbuPush, RanbuRange;
        public static ConfigEntry<float> KaeshiDamage, KaeshiInterval, KaeshiWindup, KaeshiRecover;
        public static ConfigEntry<string> OnlyMove;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true, "true で女王に単発の技（乱れ斬り・返し斬り）を足す。false で何も足さない（バニラの技と4本の斬りはそのまま）。");

            Ranbu = config.Bind(Section, "Ranbu", true, "① 乱れ斬り（眠っていた Combo 1→2→3 の6回斬り）を足す。");
            RanbuDamage = config.Bind(Section, "RanbuDamage", 60f,
                new ConfigDescription("乱れ斬り1回の斬撃ダメージ（6回当たる。バニラの薙ぎ払い 130）。", new AcceptableValueRange<float>(0f, 600f)));
            RanbuInterval = config.Bind(Section, "RanbuInterval", 18f,
                new ConfigDescription("乱れ斬りを使う間隔（秒）。", new AcceptableValueRange<float>(1f, 300f)));
            RanbuPush = config.Bind(Section, "RanbuPush", 0.06f,
                new ConfigDescription("乱れ斬りの押し出し（土台の薙ぎ払いの何倍か）。薙ぎ払いのままだと1回目で約11m 飛ばされ、残りの5回が当たらない。0.15 でも 1.6m 下がって届く距離（10m）の外へ出た（2026-11-10 combat_probe）。", new AcceptableValueRange<float>(0f, 2f)));
            RanbuRange = config.Bind(Section, "RanbuRange", 6f,
                new ConfigDescription("乱れ斬りを使い始める相手までの距離（m・AI の判断。薙ぎ払いは 9m・斬りが届くのは 10m）。懐で使う技にして、6回が届く余裕を残す。", new AcceptableValueRange<float>(2f, 10f)));
            RanbuWindup = config.Bind(Section, "RanbuWindup", 0.65f,
                new ConfigDescription("乱れ斬りの溜めの終わり（最初の当たりの直前）のアニメの速さ。始まりは 0.9 で、当たりへ向けて少しずつここまで遅くなる。", new AcceptableValueRange<float>(0.1f, 2f)));
            RanbuRecover = config.Bind(Section, "RanbuRecover", 0.6f,
                new ConfigDescription("乱れ斬りの最後の当たりの後のアニメの速さ（小さいほど後隙が長い）。", new AcceptableValueRange<float>(0.1f, 2f)));

            Kaeshi = config.Bind(Section, "Kaeshi", true, "② 返し斬り（眠っていた Combo 3 だけ）を足す。");
            KaeshiDamage = config.Bind(Section, "KaeshiDamage", 160f,
                new ConfigDescription("返し斬りの斬撃ダメージ（当たりの合図は2回あるが、1回目で相手が約11m 飛ぶので、当たるのはふつう1回＝重い一撃。バニラの薙ぎ払い 130）。", new AcceptableValueRange<float>(0f, 600f)));
            KaeshiInterval = config.Bind(Section, "KaeshiInterval", 12f,
                new ConfigDescription("返し斬りを使う間隔（秒）。", new AcceptableValueRange<float>(1f, 300f)));
            KaeshiWindup = config.Bind(Section, "KaeshiWindup", 0.55f,
                new ConfigDescription("返し斬りの溜めの終わりのアニメの速さ。始まりは 0.9。", new AcceptableValueRange<float>(0.1f, 2f)));
            KaeshiRecover = config.Bind(Section, "KaeshiRecover", 0.55f,
                new ConfigDescription("返し斬りの最後の当たりの後のアニメの速さ。", new AcceptableValueRange<float>(0.1f, 2f)));

            DumpInventory = config.Bind(Section, "DumpInventory", false,
                "🔴 検証用。起動時に女王の攻撃の数値・ステートの有無・クリップの長さと当たりの時刻をログへ書く。");
            OnlyMove = config.Bind(Section, "OnlyMove", "",
                "🔴 検証用。攻撃のアイテム名（例 Everheim_SeekerQueen_Ranbu）を書くと、女王はその技しか使わない。空ならふだんどおり。");
        }
    }

    internal static class QueenMoves
    {
        public const string Tag = "[Everheim/女王] ";
        public static readonly string[] Bosses = { "SeekerQueen", "Aspect_SeekerQueen" };

        public const string NameRanbu = "乱れ斬り";
        public const string NameKaeshi = "返し斬り";

        /// <summary>偽のトリガー名（Animator には無い）。`RPC_SetTrigger` で横取りして、このステートへ CrossFade する。</summary>
        public const string TrigPrefix = "everheim_queen_";
        private static readonly Dictionary<string, string> TrigToState = new Dictionary<string, string>
        {
            { TrigPrefix + "ranbu", "Attack Slash Combo 1" },
            { TrigPrefix + "kaeshi", "Attack Slash Combo 3" },
        };

        private static readonly string[] ComboStates = { "Attack Slash Combo 1", "Attack Slash Combo 2", "Attack Slash Combo 3" };
        private static readonly HashSet<int> ComboHashes = new HashSet<int>();
        private static readonly int H1 = Animator.StringToHash("Attack Slash Combo 1");
        private static readonly int H2 = Animator.StringToHash("Attack Slash Combo 2");
        private static readonly int H3 = Animator.StringToHash("Attack Slash Combo 3");

        static QueenMoves()
        {
            foreach (string s in ComboStates)
            {
                ComboHashes.Add(Animator.StringToHash(s));
                ComboHashes.Add(Animator.StringToHash("Base Layer." + s));
            }
        }

        private static bool _built;

        public static void Build(ZNetScene scene)
        {
            if (scene == null) return;
            if (QueenMovesConfig.DumpInventory.Value) Dump(scene, "組み立て前");
            if (!QueenMovesConfig.Enabled.Value || _built) return;
            _built = true;

            var made = new List<string>();
            foreach (string boss in Bosses)
            {
                GameObject go = scene.GetPrefab(boss);
                Humanoid hum = go != null ? go.GetComponent<Humanoid>() : null;
                if (hum == null) { Plugin.Log.LogWarning(Tag + boss + " が見つからない。"); continue; }

                if (QueenMovesConfig.Ranbu.Value && Make(hum, boss, "Ranbu", NameRanbu, TrigPrefix + "ranbu",
                        QueenMovesConfig.RanbuDamage.Value, QueenMovesConfig.RanbuInterval.Value, 6, QueenMovesConfig.RanbuPush.Value, QueenMovesConfig.RanbuRange.Value)) made.Add(boss + ":" + NameRanbu);
                if (QueenMovesConfig.Kaeshi.Value && Make(hum, boss, "Kaeshi", NameKaeshi, TrigPrefix + "kaeshi",
                        QueenMovesConfig.KaeshiDamage.Value, QueenMovesConfig.KaeshiInterval.Value, 1, 1f, 0f)) made.Add(boss + ":" + NameKaeshi);
            }

            if (SkillRecorderConfig.Enabled != null && SkillRecorderConfig.Enabled.Value) LabelVanilla(scene);

            Plugin.Log.LogInfo(Tag + "組み立てた: " + (made.Count > 0 ? string.Join(" / ", made.ToArray()) : "なし") +
                               $"（OnlyMove={(QueenMovesConfig.OnlyMove.Value.Length > 0 ? QueenMovesConfig.OnlyMove.Value : "-")}）");
            if (QueenMovesConfig.DumpInventory.Value) Dump(scene, "組み立て後");
        }

        /// <summary>土台は女王の薙ぎ払い（`attack_slash` か、BossFights が名指しにした `attack_slash1`）。届く距離・当たりの形をそのまま使う。</summary>
        private static GameObject FindSlash(Humanoid hum)
        {
            GameObject fallback = null;
            foreach (GameObject g in hum.m_defaultItems ?? new GameObject[0])
            {
                Attack a = BossFights.AttackOf(g);
                if (a == null || a.m_attackAnimation == null) continue;
                if (a.m_attackAnimation == "attack_slash" && !g.name.StartsWith("Everheim_", StringComparison.Ordinal)) return g;
                if (a.m_attackAnimation == "attack_slash1" && fallback == null) fallback = g;
            }
            return fallback;
        }

        private static bool Make(Humanoid hum, string boss, string suffix, string jaName, string trigger, float damage, float interval, int hits, float pushMul, float aiRange)
        {
            string newName = "Everheim_" + boss + "_" + suffix;
            if (BossFights.FindItem(hum, newName) != null) return false;
            GameObject src = FindSlash(hum);
            if (src == null) { Plugin.Log.LogWarning(Tag + boss + $" に薙ぎ払い（attack_slash）が無いので {jaName} を作れない。"); return false; }

            GameObject clone = BossFights.Clone(src, newName);
            Attack atk = BossFights.AttackOf(clone);
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(clone);
            if (atk == null || sh == null) return false;

            atk.m_attackAnimation = trigger;
            atk.m_attackRandomAnimations = 0;   // 🔴 添字を付けさせない（付くと偽の名前が変わって横取りできない）
            atk.m_attackChainLevels = 0;
            atk.m_forceMultiplier *= pushMul;
            sh.m_name = jaName;                  // `$` の無い名前は Localize がそのまま返す
            sh.m_damages = new HitData.DamageTypes { m_slash = damage };
            sh.m_aiAttackInterval = interval;
            if (aiRange > 0f) sh.m_aiAttackRange = aiRange;
            sh.m_aiPrioritized = false;
            sh.m_aiMinHealthPercentage = 0f;
            sh.m_aiMaxHealthPercentage = 1f;

            BossFights.RegisterInObjectDB(clone);
            BossFights.Append(hum, clone);
            Plugin.Log.LogInfo(Tag + $"{boss} に{jaName}を足した（土台 {src.name}）: 斬{ServerConfig.Num(damage)}×{hits}回 " +
                               $"射程(AI) {ServerConfig.Num(sh.m_aiAttackRange)}m 間隔 {ServerConfig.Num(interval)}s 押し出し x{ServerConfig.Num(atk.m_forceMultiplier)} 動き '{TrigToState[trigger]}'");
            return true;
        }

        // ---------------------------------------------------------------- 鳴らす（全員の画面）

        private static readonly AccessTools.FieldRef<ZSyncAnimation, Animator> _zAnim = AccessTools.FieldRefAccess<ZSyncAnimation, Animator>("m_animator");
        private static readonly AccessTools.FieldRef<Character, Animator> _chAnim = AccessTools.FieldRefAccess<Character, Animator>("m_animator");

        /// <summary>鳴らしたことのある Animator（女王だけ）。`InAttack` の後処理はここに在るものだけ見る。</summary>
        private static readonly HashSet<Animator> _played = new HashSet<Animator>();

        /// <summary>true を返したら、元の `Animator.SetTrigger` を走らせない。</summary>
        internal static bool HandleTrigger(ZSyncAnimation z, string name)
        {
            string state;
            if (name == null || !name.StartsWith(TrigPrefix, StringComparison.Ordinal) || !TrigToState.TryGetValue(name, out state)) return false;
            Animator an = _zAnim(z);
            if (an == null) return true;
            int hash = Animator.StringToHash("Base Layer." + state);
            if (!an.HasState(0, hash))
            {
                // 無いなら（バニラが作り替えた）、ふつうの薙ぎ払いを鳴らして固まらないようにする
                FirstN.Log("queen.nostate", 3, Tag + $"ステート '{state}' が無い。ふつうの薙ぎ払いで代える。");
                an.SetTrigger("attack_slash1");
                return true;
            }
            if (_played.Count > 32) _played.RemoveWhere(a => a == null);
            _played.Add(an);
            an.CrossFade(hash, 0.15f, 0, 0f);
            return true;
        }

        /// <summary>Combo のステート（タグ `attack` が無い）の間も「攻撃中」にする。</summary>
        internal static void FixInAttack(Humanoid h, ref bool result)
        {
            if (result || _played.Count == 0) return;
            Animator an = _chAnim(h);
            if (an == null || !_played.Contains(an)) return;
            if (ComboHashes.Contains(an.GetCurrentAnimatorStateInfo(0).fullPathHash) ||
                (an.IsInTransition(0) && ComboHashes.Contains(an.GetNextAnimatorStateInfo(0).fullPathHash)))
                result = true;
        }

        // ---------------------------------------------------------------- 技の間の速さ（持ち主だけ）

        private static readonly AccessTools.FieldRef<CharacterAnimEvent, Character> _evChar = AccessTools.FieldRefAccess<CharacterAnimEvent, Character>("m_character");
        private static readonly AccessTools.FieldRef<CharacterAnimEvent, Animator> _evAnim = AccessTools.FieldRefAccess<CharacterAnimEvent, Animator>("m_animator");
        private static readonly AccessTools.FieldRef<CharacterAnimEvent, ZNetView> _evView = AccessTools.FieldRefAccess<CharacterAnimEvent, ZNetView>("m_nview");
        private static readonly AccessTools.FieldRef<Humanoid, Attack> _curAttack = AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");
        private static readonly AccessTools.FieldRef<Attack, ItemDrop.ItemData> _atkWeapon = AccessTools.FieldRefAccess<Attack, ItemDrop.ItemData>("m_weapon");

        // クリップの当たりの時刻（秒・バンドルから読んだ値）。最初と最後の当たり。
        private const float C1First = 0.85f, C3First = 0.94f, C3Last = 1.12f;

        internal static void ApplySpeed(CharacterAnimEvent ev)
        {
            if (_played.Count == 0) return;
            Animator an = _evAnim(ev);
            if (an == null || !_played.Contains(an) || an.speed < 0.01f) return;   // 当たりの一瞬止め（FreezeFrame）の間は触らない
            Humanoid h = _evChar(ev) as Humanoid;
            if (h == null || !h.InAttack()) return;
            ZNetView nv = _evView(ev);
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            Attack a = _curAttack(h);
            ItemDrop.ItemData w = a != null ? _atkWeapon(a) : null;
            string move = w != null && w.m_shared != null ? w.m_shared.m_name : null;
            if (move != NameRanbu && move != NameKaeshi) return;

            AnimatorStateInfo st = an.GetCurrentAnimatorStateInfo(0);
            AnimatorClipInfo[] ci = an.GetCurrentAnimatorClipInfo(0);
            float len = ci.Length > 0 && ci[0].clip != null ? ci[0].clip.length : 0f;
            float t = st.normalizedTime * len;
            float speed = 1f;
            bool ranbu = move == NameRanbu;
            float windup = ranbu ? QueenMovesConfig.RanbuWindup.Value : QueenMovesConfig.KaeshiWindup.Value;
            float recover = ranbu ? QueenMovesConfig.RanbuRecover.Value : QueenMovesConfig.KaeshiRecover.Value;

            if (st.shortNameHash == H1 && ranbu)
                speed = t < C1First ? Mathf.Lerp(0.9f, windup, Mathf.Clamp01(t / C1First)) : 1f;
            else if (st.shortNameHash == H2)
                speed = 1f;
            else if (st.shortNameHash == H3)
            {
                if (!ranbu && t < C3First) speed = Mathf.Lerp(0.9f, windup, Mathf.Clamp01(t / C3First));
                else if (t < C3Last) speed = 1f;
                else speed = recover;
            }
            else
                speed = 0.9f;   // CrossFade に入る直前（まだ構えのステート）

            if (!Mathf.Approximately(an.speed, speed)) an.speed = speed;
        }

        /// <summary>検証用（OnlyMove のときだけ）: 当たりの合図ごとに、ステートと相手までの距離・角度を1行書く。</summary>
        internal static void TraceHit(Attack a)
        {
            if (string.IsNullOrEmpty(QueenMovesConfig.OnlyMove.Value) || a == null) return;
            ItemDrop.ItemData w = _atkWeapon(a);
            string move = w != null && w.m_shared != null ? w.m_shared.m_name : null;
            if (move != NameRanbu && move != NameKaeshi) return;
            Humanoid h = AttackOwner(a);
            Animator an = h != null ? _chAnim(h) : null;
            if (an == null) return;
            AnimatorStateInfo st = an.GetCurrentAnimatorStateInfo(0);
            string state = st.shortNameHash == H1 ? "Combo1" : st.shortNameHash == H2 ? "Combo2" : st.shortNameHash == H3 ? "Combo3" : "other";
            BaseAI ai = h.GetBaseAI();
            Character t = ai != null ? ai.GetTargetCreature() : null;
            string where = "相手なし";
            if (t != null)
            {
                Vector3 d = t.transform.position - h.transform.position; d.y = 0f;
                where = $"距離 {N(d.magnitude)}m 角度 {N(Vector3.SignedAngle(h.transform.forward, d, Vector3.up))}°";
            }
            FirstN.Log("queen.trace", 80, Tag + $"当たりの合図 {move} {state} t={N(st.normalizedTime)} {where}");
        }

        private static readonly AccessTools.FieldRef<Attack, Humanoid> AttackOwner = AccessTools.FieldRefAccess<Attack, Humanoid>("m_character");

        /// <summary>検証用: OnlyMove が書いてあれば、女王はその技しか使わない。</summary>
        internal static bool Allowed(Character ch, ItemDrop.ItemData item)
        {
            string only = QueenMovesConfig.OnlyMove.Value;
            if (string.IsNullOrEmpty(only) || ch == null || item == null) return true;
            string p = Utils.GetPrefabName(ch.gameObject);
            if (p != "SeekerQueen" && p != "Aspect_SeekerQueen") return true;
            return string.Equals(BossFights.ItemNameOf(ch as Humanoid, item), only, StringComparison.OrdinalIgnoreCase);
        }

        // ---------------------------------------------------------------- 録画の札（94_SkillRecorder が有効なときだけ）

        private static readonly Dictionary<string, string> VanillaJa = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "SeekerQueen_Bite", "噛みつき" },
            { "SeekerQueen_Spit", "酸の吐きかけ" },
            { "SeekerQueen_Rush", "突進" },
            { "SeekerQueen_PierceAOE", "突き刺し" },
            { "SeekerQueen_Teleport", "瞬間移動" },
            { "SeekerQueen_Call", "呼び寄せ" },
            { "Everheim_SeekerQueen_Slash1", "薙ぎ払い1" },
            { "Everheim_SeekerQueen_Slash2", "薙ぎ払い2" },
            { "Everheim_SeekerQueen_Slash3", "薙ぎ払い3" },
            { "Everheim_SeekerQueen_Slash4", "薙ぎ払い4" },
        };

        private static void LabelVanilla(ZNetScene scene)
        {
            GameObject go = scene.GetPrefab("SeekerQueen");
            Humanoid hum = go != null ? go.GetComponent<Humanoid>() : null;
            if (hum == null) return;
            int n = 0;
            foreach (GameObject g in hum.m_defaultItems ?? new GameObject[0])
            {
                string ja;
                ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(g);
                if (sh == null || g == null || !VanillaJa.TryGetValue(g.name, out ja)) continue;
                sh.m_name = ja;
                sh.m_aiMinHealthPercentage = 0f;
                sh.m_aiMaxHealthPercentage = 1f;
                n++;
            }
            Plugin.Log.LogInfo(Tag + $"録画の道具が有効なので、女王の技 {n} 本の表示名を和名にし、体力の条件を外した（遊びには出ない）。");
        }

        // ---------------------------------------------------------------- 在庫の書き出し（検証用）

        private static void Dump(ZNetScene scene, string when)
        {
            var sb = new StringBuilder();
            sb.AppendLine(Tag + "在庫（" + when + "）");
            foreach (string boss in Bosses)
            {
                GameObject go = scene.GetPrefab(boss);
                Humanoid hum = go != null ? go.GetComponent<Humanoid>() : null;
                if (hum == null) continue;
                sb.AppendLine("  " + boss + ":");
                foreach (GameObject g in hum.m_defaultItems ?? new GameObject[0])
                {
                    Attack a = BossFights.AttackOf(g);
                    ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(g);
                    if (a == null || sh == null) continue;
                    HitData.DamageTypes d = sh.m_damages;
                    sb.AppendLine($"    {g.name}  名='{sh.m_name}' 動き='{a.m_attackAnimation}' rand={a.m_attackRandomAnimations} chain={a.m_attackChainLevels} " +
                                  $"型={a.m_attackType} 射程(AI)={N(sh.m_aiAttackRange)} 間隔={N(sh.m_aiAttackInterval)} 体力={N(sh.m_aiMinHealthPercentage)}〜{N(sh.m_aiMaxHealthPercentage)} " +
                                  $"斬{N(d.m_slash)} 刺{N(d.m_pierce)} 打{N(d.m_blunt)} 毒{N(d.m_poison)} 幅={N(a.m_attackRayWidth)} 距離={N(a.m_attackRange)} 角={N(a.m_attackAngle)}");
                }
                Animator an = go.GetComponentInChildren<Animator>(true);
                if (an != null && an.runtimeAnimatorController != null)
                    foreach (AnimationClip c in an.runtimeAnimatorController.animationClips)
                    {
                        if (c == null || !c.name.StartsWith("Attack", StringComparison.Ordinal) && c.name != "Burrow") continue;
                        var evs = new List<string>();
                        foreach (AnimationEvent e in c.events) evs.Add(e.functionName + "@" + N(e.time));
                        sb.AppendLine($"    クリップ {c.name} {N(c.length)}s [{string.Join(", ", evs.ToArray())}]");
                    }
            }
            Plugin.Log.LogInfo(sb.ToString());
        }

        private static string N(float f) => f.ToString("0.##", CultureInfo.InvariantCulture);
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_QueenMoves
    {
        // BossFights（4本の斬り）より後に走らせる
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ZNetScene __instance)
        {
            try { QueenMoves.Build(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(QueenMoves.Tag + "組み立てで例外: " + e); }
        }
    }

    [HarmonyPatch(typeof(ZSyncAnimation), "RPC_SetTrigger")]
    public static class ZSyncAnimation_RPC_SetTrigger_QueenMoves
    {
        private static bool Prefix(ZSyncAnimation __instance, string name)
        {
            try { return !QueenMoves.HandleTrigger(__instance, name); }
            catch (Exception e) { FirstN.Log("queen.trig.err", 3, QueenMoves.Tag + "トリガーで例外: " + e.Message); return true; }
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.InAttack))]
    public static class Humanoid_InAttack_QueenMoves
    {
        private static void Postfix(Humanoid __instance, ref bool __result)
        {
            try { QueenMoves.FixInAttack(__instance, ref __result); }
            catch (Exception e) { FirstN.Log("queen.inattack.err", 3, QueenMoves.Tag + "InAttack で例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(CharacterAnimEvent), nameof(CharacterAnimEvent.CustomFixedUpdate))]
    public static class CharacterAnimEvent_CustomFixedUpdate_QueenMoves
    {
        private static void Postfix(CharacterAnimEvent __instance)
        {
            try { QueenMoves.ApplySpeed(__instance); }
            catch (Exception e) { FirstN.Log("queen.speed.err", 3, QueenMoves.Tag + "速さで例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Attack), nameof(Attack.OnAttackTrigger))]
    public static class Attack_OnAttackTrigger_QueenMoves
    {
        private static void Prefix(Attack __instance)
        {
            try { QueenMoves.TraceHit(__instance); }
            catch (Exception e) { FirstN.Log("queen.trace.err", 3, QueenMoves.Tag + "検証の行で例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.CanUseAttack))]
    public static class BaseAI_CanUseAttack_QueenMoves
    {
        private static void Postfix(Character ___m_character, ItemDrop.ItemData item, ref bool __result)
        {
            if (!__result) return;
            try { if (!QueenMoves.Allowed(___m_character, item)) __result = false; }
            catch (Exception e) { FirstN.Log("queen.only.err", 3, QueenMoves.Tag + "OnlyMove で例外: " + e.Message); }
        }
    }
}
