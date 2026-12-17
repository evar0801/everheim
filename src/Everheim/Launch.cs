using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **踏みつけで浮かせる**（[V-093]）。
    ///
    /// 作者の逐語:「踏みつけに一定範囲のエンティティが浮き上がる効果を持たせたい。
    /// 上空に上がったプレイヤーを射撃で殺す。」
    ///
    /// ## 🔴 バニラの押し出しでは浮かない（IL で確認）
    ///
    /// `Character::ApplyPushback(Vector3, float)` の IL:
    /// <code>
    ///   003d: ldc.r4 0
    ///   0042: stfld Vector3::y        ← **方向ベクトルの y を 0 に潰してから正規化**
    /// </code>
    /// ⇒ `HitData.m_dir` を上向きにしても、押し出しは**水平にしかならない**。
    ///    `m_pushForce` をいくら上げても浮かない。
    ///
    /// ## 使った道
    ///
    /// **StatusEffect に載せて運ぶ。**
    ///
    /// 1. 自前の SE `everheim_launch` を `ObjectDB` へ登録する（`54_Roar` と同じやり方）
    /// 2. 踏みつけの `m_attackStatusEffect` に設定 ⇒ 当たった相手に付く
    /// 3. `SEMan::AddStatusEffect` の Postfix で検知し、**その SE が付いた本人のクライアントで**
    ///    Rigidbody へ上向きの速度を与える
    ///
    /// 🔴 **なぜこれで同期するのか**: `m_attackStatusEffect` は `Character::Damage` → `RPC_Damage` の
    /// 流れで**受け手のクライアント**に届く。プレイヤーの物理はそのプレイヤー自身が持っているので、
    /// **力を加えるべき場所とSEが届く場所が一致する**。
    /// ⇒ `IsOwner()` を確かめてから加える（他人のクライアントで加えても同期しない）。
    ///
    /// 🔴 **全員が Everheim を入れている必要がある。** 入れていない人は浮かない（SE は付くが何も起きない）。
    /// </summary>
    internal static class LaunchConfig
    {
        public const string Section = "58_Launch";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Attacks;
        public static ConfigEntry<float> Power;
        public static ConfigEntry<bool> PlayersOnly;
        public static ConfigEntry<bool> HoldFlat;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "🔴 踏みつけに「浮き上がる」効果を足す。バニラの押し出しは水平専用なので、\n" +
                "自前の StatusEffect 経由で上向きの速度を与える。");

            Attacks = config.Bind(
                Section, "Attacks", "gd_king_stomp",
                "浮かせる攻撃（アイテム名のカンマ区切り）。`49_BossProbe` の一覧に出る名前。");

            Power = config.Bind(
                Section, "Power", 12f,
                new ConfigDescription(
                    "上向きの初速（m/s）。12 でだいたい 7m 上がる（v^2/2g）。\n" +
                    "🔴 高すぎると落下ダメージで即死する。落下death は 8m 超から入るので、まずは 12 で様子を見る。",
                    new AcceptableValueRange<float>(2f, 40f)));

            PlayersOnly = config.Bind(
                Section, "PlayersOnly", false,
                "true にするとプレイヤーだけ浮く。false なら敵も浮く（味方撃ちが映える）。");

            HoldFlat = config.Bind(
                Section, "HoldFlat", true,
                "true なら、打ち上げてから着地まで（最長 3 秒）、横向きの速さを打ち上げた時の速さより上げない。\n" +
                "🔴 ボスの体に触れる距離（水平 1.95m）で打ち上げると、浮いた 0.14秒後にボスの体から横へ 16〜17m/秒 もらい、\n" +
                "空中では歩く入力が無いと速さが落ちないので 17〜50m 飛んで、空中用の掴みが空振りした（2026-10-22 複製の測定）。\n" +
                "本体の押し出しは原因ではなかった（0.06秒で 0 に戻り、その間の横の速さは 0）。");

            ServerConfig.Register("launchOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("launchPow", () => Power.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ServerConfig.Register("launchAtk", () => Attacks.Value);
            ServerConfig.Register("launchPO", () => PlayersOnly.Value ? "1" : "0");
            ServerConfig.Register("launchHold", () => HoldFlat.Value ? "1" : "0");
        }
    }

    internal static class Launch
    {
        /// <summary>🔴 SE のハッシュはこの name から取られる。変えると既存の付与が切れる。</summary>
        public const string SeName = "everheim_launch";

        /// <summary>🔴 ZNetScene.Awake の時点で SE が無かったので、後で結び直す必要がある。</summary>
        private static bool _pending;

        private static bool On =>
            LaunchConfig.Enabled != null &&
            ServerConfig.GetInt("launchOn", LaunchConfig.Enabled.Value ? 1 : 0) == 1;

        private static readonly AccessTools.FieldRef<SEMan, Character> _seChar =
            AccessTools.FieldRefAccess<SEMan, Character>("m_character");
        private static readonly AccessTools.FieldRef<Character, Rigidbody> _charBody =
            AccessTools.FieldRefAccess<Character, Rigidbody>("m_body");

        /// <summary>`ObjectDB` へ SE を足す。二重登録はしない。</summary>
        public static void Register(ObjectDB db)
        {
            if (!On || db == null || db.m_StatusEffects == null) return;
            foreach (StatusEffect e in db.m_StatusEffects)
                if (e != null && e.name == SeName) return;

            SE_Stats se = ScriptableObject.CreateInstance<SE_Stats>();
            se.name = SeName;
            se.m_name = "打ち上げ";
            se.m_tooltip = "踏みつけの衝撃で吹き上げられている。";
            // 🔴 効果そのものは持たせない。**「付いた」という合図を運ぶだけ**の SE。
            //    速度を与えるのは下の Postfix（SE は ttl の間だけ残って二重発火を防ぐ）。
            se.m_ttl = 0.5f;
            db.m_StatusEffects.Add(se);
            Plugin.Log.LogInfo($"[Everheim/launch] SE「{SeName}」を登録した（打ち上げの合図用）。");
        }

        /// <summary>
        /// 対象の攻撃に SE を結び付ける。
        ///
        /// 🔴 **専用サーバーでは `ZNetScene.Awake` の時点で `ObjectDB` にまだ SE が入っていない**
        ///    （[V-082] で咆哮が同じ穴に落ちた。2026-09-13 に打ち上げでも再現）。
        ///    ⇒ そのときは諦めて、`ObjectDB::CopyOtherDB` が走った後に**もう一度呼ぶ**。
        /// </summary>
        public static void Bind(ZNetScene scene)
        {
            if (!On) return;
            if (scene == null) scene = ZNetScene.instance;
            if (scene == null) return;

            StatusEffect se = FindSe();
            if (se == null)
            {
                _pending = true;
                Plugin.Log.LogInfo("[Everheim/launch] SE がまだ ObjectDB に無い。ObjectDB が揃ってから結び直す。");
                return;
            }
            _pending = false;

            string raw = ServerConfig.GetString("launchAtk", LaunchConfig.Attacks.Value);
            int done = 0;
            foreach (string name in raw.Split(','))
            {
                string n = name.Trim();
                if (n.Length == 0) continue;

                // 🔴 **攻撃アイテムは `ZNetScene.m_prefabs` に居ない**（実測 2026-09-13）。
                //    生き物の `m_defaultItems` の中にしか無いので、全生物を舐めて名前で探す。
                GameObject item = FindAttackPrefab(scene, n);
                if (item == null) { Plugin.Log.LogWarning($"[Everheim/launch] 「{n}」が見つからない。"); continue; }

                ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(item);
                if (sh == null) continue;

                // 🔴 既に別の SE が載っているなら上書きしない（咆哮のデバフなどを壊さないため）。
                if (sh.m_attackStatusEffect != null && sh.m_attackStatusEffect.name != SeName)
                {
                    Plugin.Log.LogWarning(
                        $"[Everheim/launch] 🔴 「{n}」には既に SE「{sh.m_attackStatusEffect.name}」が載っている。" +
                        "上書きしない（打ち上げは付かない）。");
                    continue;
                }

                sh.m_attackStatusEffect = se;
                sh.m_attackStatusEffectChance = 1f;
                done++;
            }

            float pow = ServerConfig.GetFloat("launchPow", LaunchConfig.Power.Value);
            Plugin.Log.LogInfo(
                $"[Everheim/launch] 打ち上げを {done} 件の攻撃に結び付けた（初速 {ServerConfig.Num(pow)}m/s ≒ " +
                $"{ServerConfig.Num(pow * pow / 19.62f)}m）。");
        }

        /// <summary>ObjectDB が揃った後に呼ばれる。見送っていた結び付けをやり直す。</summary>
        public static void LateBind()
        {
            if (!_pending) return;
            Bind(null);
        }

        /// <summary>
        /// 🔴 攻撃アイテムの prefab を、全生物の `m_defaultItems` から名前で探す。
        /// `ZNetScene.GetPrefab` では引けない（攻撃は独立した prefab として登録されていない）。
        /// </summary>
        private static GameObject FindAttackPrefab(ZNetScene scene, string name)
        {
            for (int i = 0; i < scene.m_prefabs.Count; i++)
            {
                GameObject go = scene.m_prefabs[i];
                if (go == null) continue;
                Humanoid hum = go.GetComponent<Humanoid>();
                if (hum == null) continue;

                GameObject hit = BossFights.FindItem(hum, name);
                if (hit != null) return hit;
            }
            return null;
        }

        private static StatusEffect FindSe()
        {
            ObjectDB db = ObjectDB.instance;
            if (db == null || db.m_StatusEffects == null) return null;
            foreach (StatusEffect e in db.m_StatusEffects)
                if (e != null && e.name == SeName) return e;
            return null;
        }

        private static readonly System.Reflection.MethodInfo _resetGround =
            HarmonyLib.AccessTools.Method(typeof(Character), "ResetGroundContact");
        private static readonly System.Reflection.FieldInfo _lastGroundTouch =
            HarmonyLib.AccessTools.Field(typeof(Character), "m_lastGroundTouch");
        private static readonly System.Reflection.FieldInfo _jumpTimer =
            HarmonyLib.AccessTools.Field(typeof(Character), "m_jumpTimer");

        private struct Held { public float At; public float Cap; }
        private static readonly System.Collections.Generic.Dictionary<Character, Held> _held =
            new System.Collections.Generic.Dictionary<Character, Held>();
        /// <summary>抑える最長の秒数（初速 12m/秒 の滞空 約2.4秒 より長く）。</summary>
        private const float HoldMax = 3f;
        /// <summary>打ち上げ直後は接地の判定が残るので、この秒数までは着地と数えない（本体の `OnCollisionStay` は跳びの 0.1秒 の間は接地を拾わない）。</summary>
        private const float HoldMin = 0.2f;

        /// <summary>`Character.CustomFixedUpdate` の後に呼ぶ。打ち上げた相手の横向きの速さを抑える。</summary>
        public static void Hold(Character c)
        {
            if (_held.Count == 0 || c == null) return;
            Held h;
            if (!_held.TryGetValue(c, out h)) return;
            float since = Time.time - h.At;
            if (c.IsDead() || since > HoldMax || (since > HoldMin && c.IsOnGround()))
            {
                _held.Remove(c);
                return;
            }
            Rigidbody body = _charBody != null ? _charBody(c) : null;
            if (body == null) { _held.Remove(c); return; }
            Vector3 v = body.velocity;
            Vector3 flat = v; flat.y = 0f;
            float speed = flat.magnitude;
            if (speed <= h.Cap + 0.5f) return;
            flat = flat * (h.Cap / speed);
            body.velocity = new Vector3(flat.x, v.y, flat.z);
            FirstN.Log("launch_hold", 5,
                $"[Everheim/launch] {c.name} の横向きの速さを {ServerConfig.Num(speed)}→{ServerConfig.Num(h.Cap)}m/s に抑えた" +
                $"（打ち上げから {ServerConfig.Num(since)}秒）。");
        }

        /// <summary>SE が付いた本人のクライアントで、上向きの速度を与える。</summary>
        public static void Kick(SEMan man, StatusEffect se)
        {
            if (!On || man == null || se == null || se.name != SeName) return;

            // 🔴 SEMan.m_character も Character.m_body も外から見えない（private / protected）。
            //    Harmony の AccessTools でアクセサを1回だけ作って使い回す。
            Character c = _seChar != null ? _seChar(man) : null;
            if (c == null || c.IsDead()) return;

            // 🔴 物理は所有者のクライアントが持つ。他人の分を動かしても同期しない。
            if (!c.IsOwner()) return;

            if (ServerConfig.GetInt("launchPO", LaunchConfig.PlayersOnly.Value ? 1 : 0) == 1
                && !(c is Player)) return;

            Rigidbody body = _charBody != null ? _charBody(c) : null;
            if (body == null) return;

            float pow = ServerConfig.GetFloat("launchPow", LaunchConfig.Power.Value);
            Vector3 v = body.velocity;
            // 🔴 足し算ではなく「下向きを消してから上向きを入れる」。
            //    落下中に当たったときに打ち消し合って浮かない、という事故を防ぐ。
            if (v.y < 0f) v.y = 0f;
            v.y += pow;
            body.velocity = v;
            // 🔴 接地を外す（本体の `Character.ForceJump` と同じ形・[V-254]）。外さないと、本体の `UpdateWalking` が
            //    接地中の上向きの速さを 3m/秒 で頭打ちにし、0.26m しか浮かない。
            if (_resetGround != null) _resetGround.Invoke(c, null);
            if (_lastGroundTouch != null) _lastGroundTouch.SetValue(c, 1f);
            if (_jumpTimer != null) _jumpTimer.SetValue(c, 0f);

            if (ServerConfig.GetInt("launchHold", LaunchConfig.HoldFlat.Value ? 1 : 0) == 1)
            {
                Vector3 flat = v; flat.y = 0f;
                if (_held.Count > 32)   // 着地の前に消えた個体を捨てる（辞書が育ち続けないように）
                    foreach (Character k in new System.Collections.Generic.List<Character>(_held.Keys))
                        if (k == null) _held.Remove(k);
                _held[c] = new Held { At = Time.time, Cap = flat.magnitude };
            }

            FirstN.Log("launch_kick", 5,
                $"[Everheim/launch] {c.name} を上へ弾いた（{ServerConfig.Num(pow)}m/s）。");
        }
    }

    /// <summary>
    /// 🔴 打ち上げた相手の横向きの速さを、着地まで打ち上げた時の速さに抑える（`58_Launch.HoldFlat`）。
    /// 本体の `UpdateWalking` は空中で歩く入力が無いと速さを1つも変えない（`vector5 = Vector3.zero`）ので、
    /// 一度横へ弾かれると、着地まで空気抵抗 0 のまま飛び続ける。
    /// 🔴 物理は持ち主の端末が持つ。`Kick` と同じく持ち主の端末でだけ働く（`_held` に入るのは持ち主だけ）。
    /// </summary>
    [HarmonyPatch(typeof(Character), nameof(Character.CustomFixedUpdate))]
    public static class Character_CustomFixedUpdate_Launch
    {
        private static void Postfix(Character __instance)
        {
            try { Launch.Hold(__instance); }
            catch (Exception e) { FirstN.Log("launch_hold_err", 3, $"[Everheim/launch] 落ちた: {e.Message}"); }
        }
    }

    /// <summary>
    /// 🔴 **当たり先は `Internal_AddStatusEffect(Int32, ...)`**（敵対レビューの指摘・IL で裏取り）。
    ///
    /// 最初は `AddStatusEffect(StatusEffect, ...)` にパッチしていたが、**一度も呼ばれない死にコード**だった。
    /// 攻撃由来の SE は次の経路で届く:
    /// <code>
    ///   Attack::DoMeleeAttack → HitData::m_statusEffectHash（**Int32**）
    ///     → Character::Damage → InvokeRPC → Character::RPC_Damage
    ///       → SEMan::AddStatusEffect(**Int32**, ...)        ← StatusEffect 版ではない
    ///         → IsOwner() なら SEMan::Internal_AddStatusEffect(Int32, ...)
    ///         → そうでなければ InvokeRPC("RPC_AddStatusEffect") して ldnull; ret
    /// </code>
    /// ⇒ `Internal_` に当てれば**所有者のクライアントでだけ**走る。`IsOwner()` の再確認は要らないが、
    ///    保険として残してある（他経路から呼ばれても壊れないように）。
    ///
    /// 🔴 `Internal_` は private。Harmony は名前で当てられる。
    /// </summary>
    [HarmonyPatch(typeof(SEMan), "Internal_AddStatusEffect",
        new Type[] { typeof(int), typeof(bool), typeof(int), typeof(float), typeof(short) })]
    public static class SEMan_InternalAdd_Launch
    {
        private static void Postfix(SEMan __instance, StatusEffect __result)
        {
            try { Launch.Kick(__instance, __result); }
            catch (Exception e) { FirstN.Log("launch_err", 3, $"[Everheim/launch] 落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_Launch
    {
        // 🔴 `Register` だけでは足りない。**結び直しもここで試す**（`54_Roar` と同じ形）。
        //    専用サーバーでは `CopyOtherDB` が走らないことがあり、`Awake` だけが頼りになる。
        private static void Postfix(ObjectDB __instance)
        {
            Launch.Register(__instance);
            Launch.LateBind();
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ObjectDB_CopyOtherDB_Launch
    {
        private static void Postfix(ObjectDB __instance)
        {
            Launch.Register(__instance);
            // 🔴 ここが遅延結合の本体。ZNetScene.Awake では ObjectDB が空だったので、揃った今つなぐ。
            Launch.LateBind();
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_Launch
    {
        private static void Postfix(ZNetScene __instance)
        {
            try { Launch.Bind(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/launch] 結び付けに失敗した: {e}"); }
        }
    }
}
