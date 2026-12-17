using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 挑発（盾役のための技・105_SkillSystem で SP 10 を払って覚える・最大レベル 1）。
    ///
    /// 作者の言葉（2026-11-18）:
    ///   「・盾に自分の武器を打ち付けるモーション。ネットに無料のやつがありそう。
    ///    ・モーションと全体時間は2秒、その間移動速度が-30%され、終わったら、周囲全ての敵が80%の確率で10秒間はヘイトが使用者に向く。効果が切れた後は普通の近くにいる敵のやつに戻る。
    ///    ・範囲は10m固定
    ///    ・使用方法はキー設定で自由に決められるようにしたい。
    ///    ・使用している最中は盾の普通に構えているときのブロック力が反映される。
    ///    ・獲得するためのSP消費は10。
    ///    ・最大スキルレベルは1。」
    ///
    /// 作り（逆コンパイルで確かめた土台・1.0 の assembly_valheim.dll・tools\dumpil.ps1・2026-11-18）:
    ///   ・技は盾を持ち物にした Attack を CustomAttack.Start で始める（シールドバッシュと同じ入口）。動きは PlayerMotion の `bundle:taunt`
    ///     （PlayerMotions/taunt.pmotion）。移動の遅さは Attack.m_speedFactor（攻撃中の移動の倍率）＝ 1 − 0.3。
    ///   ・受け止め: Character.RPC_Damage は `hit.m_blockable && IsBlocking()` のときだけ BlockAttack を呼ぶ。Humanoid.IsBlocking は攻撃中に false を返すので、
    ///     挑発の最中の RPC_Damage の間だけ IsBlocking を true にする（それ以外の場面には触らない＝構えの動きも変わらない）。
    ///     パリィは BlockAttack が `m_blockTimer != -1 && m_blockTimer < 受付` で判定するので、その間だけ m_blockTimer を -1 にする（ふつうの構えの受け値だけ）。
    ///   ・狙い: MonsterAI.UpdateTarget は数秒おきに BaseAI.FindEnemy の結果を m_targetCreature に入れる。挑発が効いた敵は、10秒の間だけ
    ///     FindEnemy の後置きで使用者を返す。効いた瞬間に m_targetCreature も使用者へ向ける。10秒を過ぎたら何もしない＝次の更新でバニラの狙い方に戻る。
    ///   ・マルチ: 敵の AI は持ち主の端末で動く。使用者の端末が10m 以内の敵を数えて 80% を引き、当たった敵の ZDOID を全員へ送る（ZRoutedRpc）。
    ///     受け取った端末のうち、その敵の持ち主だけが当てる。
    /// </summary>
    internal static class TauntConfig
    {
        public const string Section = "107_Taunt";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Key;
        public static ConfigEntry<int> Cost;
        public static ConfigEntry<float> Duration, SpeedFactor, Radius, Chance, HoldSeconds, Cooldown, Stamina;
        public static ConfigEntry<string> Animation;
        public static ConfigEntry<bool> Probe;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "挑発（盾で受けながら、近くの敵の狙いを自分へ向ける技）を使えるようにする。");
            Key = c.Bind(Section, "Key", "N", "挑発のキー（KeyCode の名前）。設定 → キーボードとマウス でも変えられる。各自の端末の設定。");
            Cost = c.Bind(Section, "Cost", 10, "挑発を覚える SP（2026-11-18 作者「獲得するためのSP消費は10」）。");
            Duration = c.Bind(Section, "Duration", 2f, "動きの長さ＝移動が遅くなる長さ（秒）。この時間を終えたら効く。");
            SpeedFactor = c.Bind(Section, "SpeedFactor", 0.7f, "動きの間の移動の倍率（0.7＝-30%）。");
            Radius = c.Bind(Section, "Radius", 10f, "効く範囲（m）。");
            Chance = c.Bind(Section, "Chance", 0.8f, "範囲の敵1体ごとに効く確率。");
            HoldSeconds = c.Bind(Section, "HoldSeconds", 10f, "効いた敵が使用者を狙い続ける秒数。過ぎたらバニラの狙い方に戻る。");
            Cooldown = c.Bind(Section, "Cooldown", 0f, "次に使えるまでの秒数（動きの長さを含めて数える）。0 なら動きが終われば次を出せる。");
            Stamina = c.Bind(Section, "Stamina", 0f, "1回に使うスタミナ。");
            Animation = c.Bind(Section, "Animation", "bundle:taunt", "動き（`bundle:<名前>` は PlayerMotions の .pmotion）。");
            Probe = c.Bind(Section, "Probe", false,
                "検証専用。専用サーバー（複製）でだけ走る。敵と身代わりと使用者役を出して挑発を当て、`[Everheim/挑発] 検査 …` の行と TAUNT_PROBE_END を出す。🔴 実運用では false のまま。");

            ServerConfig.Register("tnOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("tnCost", () => Cost.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("tnDur", () => Duration.Value.ToString("R", CultureInfo.InvariantCulture));
            ServerConfig.Register("tnSpd", () => SpeedFactor.Value.ToString("R", CultureInfo.InvariantCulture));
            ServerConfig.Register("tnRad", () => Radius.Value.ToString("R", CultureInfo.InvariantCulture));
            ServerConfig.Register("tnChc", () => Chance.Value.ToString("R", CultureInfo.InvariantCulture));
            ServerConfig.Register("tnHold", () => HoldSeconds.Value.ToString("R", CultureInfo.InvariantCulture));
            ServerConfig.Register("tnCd", () => Cooldown.Value.ToString("R", CultureInfo.InvariantCulture));
            ServerConfig.Register("tnSta", () => Stamina.Value.ToString("R", CultureInfo.InvariantCulture));
            ServerConfig.Register("tnAnim", () => Animation.Value);
        }

        public static bool On => Enabled != null && ServerConfig.GetInt("tnOn", Enabled.Value ? 1 : 0) == 1;
        public static int Sp => Math.Max(0, Cost == null ? 10 : ServerConfig.GetInt("tnCost", Cost.Value));
        public static float Dur => Mathf.Max(0.1f, ServerConfig.GetFloat("tnDur", Duration.Value));
        public static float Speed => Mathf.Clamp01(ServerConfig.GetFloat("tnSpd", SpeedFactor.Value));
        public static float Rad => Mathf.Max(0f, ServerConfig.GetFloat("tnRad", Radius.Value));
        public static float Chc => Mathf.Clamp01(ServerConfig.GetFloat("tnChc", Chance.Value));
        public static float Hold => Mathf.Max(0f, ServerConfig.GetFloat("tnHold", HoldSeconds.Value));
        public static float Cd => Mathf.Max(0f, ServerConfig.GetFloat("tnCd", Cooldown.Value));
        public static float Sta => Mathf.Max(0f, ServerConfig.GetFloat("tnSta", Stamina.Value));
        public static string Anim => ServerConfig.GetString("tnAnim", Animation.Value);
    }

    internal static class Taunt
    {
        public const string Tag = "[Everheim/挑発]";
        public const string Rpc = "Everheim_Taunt";

        // ---------------- 使う側（使用者の端末） ----------------

        private static Attack _active;
        private static float _t0 = -999f, _lastUse = -999f;
        private static KeyCode _key = KeyCode.None;
        private static string _keyName;

        internal static KeyCode KeyOf()
        {
            string n = TauntConfig.Key == null ? "" : TauntConfig.Key.Value.Trim();
            if (n != _keyName)
            {
                _keyName = n;
                _key = KeyCode.None;
                if (n.Length > 0)
                {
                    try { _key = (KeyCode)Enum.Parse(typeof(KeyCode), n, true); }
                    catch { Plugin.Log.LogWarning($"{Tag} キー名 '{n}' を読めない"); }
                }
            }
            return _key;
        }

        internal static string KeyLabel() => KeyOf() == KeyCode.None ? "-" : KeyOf().ToString();

        internal static bool TextFocus() =>
            InventoryGui.IsVisible() || Menu.IsVisible() || Minimap.IsOpen() || StoreGui.IsVisible()
            || TextInput.IsVisible() || Console.IsVisible() || (Chat.instance != null && Chat.instance.HasFocus());

        internal static bool Learned(Player p)
        {
            SkillState st = SkillSystem.Of(p);
            return st != null && st.Taunt;
        }

        /// <summary>毎フレーム（ローカルのプレイヤーの Update の後）: キーを見て始め、2秒たったら効かせる。</summary>
        internal static void OnUpdate(Player p)
        {
            if (p == null || p != Player.m_localPlayer || !TauntConfig.On) { _active = null; return; }
            if (_active != null) Track(p);
            // 出すのは Z・X・C の枠に載せたときだけ（ActiveBar.FireKeys → SkillCatalog.Fire → TryStart）。自分のキー（Key）は読まない
            //（2026-11-19 作者の選択式「枠に載せたときだけ出す」。Key の設定は残っているが使わない）
        }

        /// <summary>挑発を始める。始まらなければ理由を why に返す（画面には何も出さない）。</summary>
        internal static bool TryStart(Player p, out string why)
        {
            why = "";
            if (!Learned(p)) { why = "未習得"; return false; }
            if (_active != null) { why = "最中"; return false; }
            if (Time.time - _lastUse < TauntConfig.Cd) { why = "待ち時間"; return false; }
            if (p.IsRiding() || p.IsAttached() || p.IsSwimming() || !CustomAttack.CanStart(p)) { why = "動けない"; return false; }
            ItemDrop.ItemData shield = Shields.BlockerOf(p);
            if (shield?.m_shared == null || shield.m_shared.m_itemType != ItemDrop.ItemData.ItemType.Shield) { why = "盾なし"; return false; }

            Attack a = Build(shield);
            if (!CustomAttack.Start(p, a, shield)) { why = "始まらない"; FirstN.Log("taunt_nostart", 3, $"{Tag} 始められなかった（スタミナ不足など）"); return false; }
            _active = a;
            _t0 = _lastUse = Time.time;
            FirstN.Log("taunt_go", 10, $"{Tag} 始めた: 盾 {shield.m_shared.m_name}・動き {a.m_attackAnimation}・{TauntConfig.Dur:0.##}秒・移動 ×{a.m_speedFactor:0.##}");
            return true;
        }

        private static Attack Build(ItemDrop.ItemData shield)
        {
            Attack a = shield.m_shared.m_attack != null ? shield.m_shared.m_attack.Clone() : new Attack();
            string anim = PlayerMotion.ResolveAnim(TauntConfig.Anim);
            a.m_attackAnimation = string.IsNullOrEmpty(anim) ? "emote_challenge" : anim;
            a.m_attackType = Attack.AttackType.Horizontal;
            a.m_attackRandomAnimations = 0;
            a.m_attackChainLevels = 0;
            a.m_loopingAttack = false;
            a.m_attackStamina = TauntConfig.Sta;
            a.m_attackAdrenaline = 0f;
            a.m_speedFactor = TauntConfig.Speed;
            a.m_speedFactorRotation = 1f;
            a.m_damageMultiplier = 0f;
            a.m_forceMultiplier = 0f;
            a.m_staggerMultiplier = 0f;
            a.m_attackRange = 0f;
            a.m_hitTerrain = false;
            a.m_cantUseInDungeon = false;
            return a;
        }

        /// <summary>今が挑発の最中か（受け止めと移動の遅さが効いている間）。</summary>
        internal static bool Active(Player p) => _active != null && p != null && CustomAttack.Current(p) == _active;

        private static void Track(Player p)
        {
            float t = Time.time - _t0;
            bool running = CustomAttack.Current(p) == _active;
            if (running && t < TauntConfig.Dur) return;
            Attack done = _active;
            _active = null;
            if (!running && t < TauntConfig.Dur - 0.35f)
            {
                FirstN.Log("taunt_cut", 10, $"{Tag} 途中で切れた（{t:0.00}秒・よろめき・回避など）。効かせない");
                return;
            }
            if (running) done.Stop();   // 動きが長く残っても、決まった長さで終える
            Fire(p, p.transform.position);
            FirstN.Log("taunt_end", 10, $"{Tag} 終えた: {t:0.00}秒");
        }

        /// <summary>
        /// 範囲の敵を数え、1体ずつ確率を引いて、当たった敵の持ち主へ送る。taunter は狙わせる相手（ふつうは使用者のプレイヤー）。
        /// 検証（複製のサーバー）からも同じ入口を通す。
        /// </summary>
        internal static void Fire(Character taunter, Vector3 at)
        {
            if (taunter == null || ZRoutedRpc.instance == null) return;
            float r = TauntConfig.Rad, chance = TauntConfig.Chc, hold = TauntConfig.Hold;
            int inRange = 0;
            var hits = new List<ZDOID>();
            foreach (Character c in Character.GetAllCharacters())
            {
                if (c == null || c == taunter || c.IsDead() || c is Player || c.IsTamed()) continue;
                if (c.GetComponent<MonsterAI>() == null || !BaseAI.IsEnemy(c, taunter)) continue;
                if (Vector3.Distance(c.transform.position, at) > r) continue;
                inRange++;
                if (UnityEngine.Random.value < chance) hits.Add(c.GetZDOID());
            }
            var pkg = new ZPackage();
            pkg.Write(taunter.GetZDOID());
            pkg.Write(hold);
            pkg.Write(hits.Count);
            foreach (ZDOID z in hits) pkg.Write(z);
            if (hits.Count > 0) ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, Rpc, pkg);
            Plugin.Log.LogInfo($"{Tag} 効かせた: 範囲 {r:0.#}m の敵 {inRange} 体のうち {hits.Count} 体（確率 {chance:0.##}・{hold:0.#}秒）");
        }

        // ---------------- 受け止め（使用者の端末の RPC_Damage の間だけ） ----------------

        private static readonly AccessTools.FieldRef<Humanoid, float> BlockTimer = AccessTools.FieldRefAccess<Humanoid, float>("m_blockTimer");
        internal static Humanoid Guarding;
        private static float _savedTimer;

        internal static bool BeginGuard(Character c)
        {
            Player p = c as Player;
            if (p == null || p != Player.m_localPlayer || !Active(p)) return false;
            ItemDrop.ItemData shield = Shields.BlockerOf(p);
            if (shield?.m_shared == null || shield.m_shared.m_itemType != ItemDrop.ItemData.ItemType.Shield) return false;
            Guarding = p;
            _savedTimer = BlockTimer(p);
            BlockTimer(p) = -1f;   // パリィにしない（ふつうの構えの受け値だけ）
            return true;
        }

        internal static void EndGuard()
        {
            if (Guarding != null) BlockTimer(Guarding) = _savedTimer;
            Guarding = null;
        }

        // ---------------- 狙わせる側（敵の持ち主の端末） ----------------

        private sealed class Hold { public Character Target; public float Until; }
        private static readonly Dictionary<BaseAI, Hold> _holds = new Dictionary<BaseAI, Hold>();
        private static readonly AccessTools.FieldRef<MonsterAI, Character> TargetCreature = AccessTools.FieldRefAccess<MonsterAI, Character>("m_targetCreature");
        private static readonly AccessTools.FieldRef<MonsterAI, StaticTarget> TargetStatic = AccessTools.FieldRefAccess<MonsterAI, StaticTarget>("m_targetStatic");
        private static readonly AccessTools.FieldRef<MonsterAI, float> SinceSensed = AccessTools.FieldRefAccess<MonsterAI, float>("m_timeSinceSensedTargetCreature");
        private static readonly Action<BaseAI, bool> SetAlerted =
            AccessTools.MethodDelegate<Action<BaseAI, bool>>(AccessTools.Method(typeof(BaseAI), "SetAlerted", new[] { typeof(bool) }));

        internal static void RegisterRpc()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.Register<ZPackage>(Rpc, RPC_Taunt);
        }

        private static void RPC_Taunt(long sender, ZPackage pkg)
        {
            try
            {
                ZDOID who = pkg.ReadZDOID();
                float hold = pkg.ReadSingle();
                int n = pkg.ReadInt();
                GameObject tgo = ZNetScene.instance != null ? ZNetScene.instance.FindInstance(who) : null;
                Character taunter = tgo != null ? tgo.GetComponent<Character>() : null;
                int mine = 0;
                for (int i = 0; i < n; i++)
                {
                    ZDOID z = pkg.ReadZDOID();
                    GameObject go = ZNetScene.instance != null ? ZNetScene.instance.FindInstance(z) : null;
                    Character c = go != null ? go.GetComponent<Character>() : null;
                    ZNetView nv = c != null ? c.GetComponent<ZNetView>() : null;
                    if (c == null || nv == null || !nv.IsValid() || !nv.IsOwner()) continue;
                    if (taunter == null) { FirstN.Log("taunt_notaunter", 3, $"{Tag} 使用者が見つからない（{who}）"); return; }
                    if (Apply(c, taunter, hold)) mine++;
                }
                if (mine > 0) Plugin.Log.LogInfo($"{Tag} 狙いを向けた: {mine} 体（持ち主の端末・{hold:0.#}秒・使用者 {taunter?.m_name}）");
            }
            catch (Exception e) { FirstN.Log("taunt_rpc", 3, $"{Tag} 受け取りで落ちた: {e.Message}"); }
        }

        internal static bool Apply(Character c, Character taunter, float hold)
        {
            MonsterAI ai = c.GetComponent<MonsterAI>();
            if (ai == null || taunter == null || taunter.IsDead()) return false;
            _holds[ai] = new Hold { Target = taunter, Until = Time.time + hold };
            TargetCreature(ai) = taunter;
            TargetStatic(ai) = null;
            SinceSensed(ai) = 0f;
            SetAlerted?.Invoke(ai, true);
            return true;
        }

        /// <summary>FindEnemy の後置き: 効いている間は使用者を返す。切れたら外して、バニラの結果のまま。</summary>
        internal static Character Focus(BaseAI ai)
        {
            if (ai == null || _holds.Count == 0) return null;
            if (!_holds.TryGetValue(ai, out Hold h)) return null;
            if (Time.time >= h.Until || h.Target == null || h.Target.IsDead())
            {
                _holds.Remove(ai);
                FirstN.Log("taunt_release", 20, $"{Tag} 切れた: {ai.GetComponent<Character>()?.m_name}（バニラの狙い方へ）");
                return null;
            }
            return h.Target;
        }

        /// <summary>検証用: その敵に効いているか（残りの秒数・効いていなければ -1）。</summary>
        internal static float Remaining(BaseAI ai) => ai != null && _holds.TryGetValue(ai, out Hold h) ? h.Until - Time.time : -1f;
        internal static Character TargetOf(MonsterAI ai) => ai == null ? null : TargetCreature(ai);
        internal static void ForceTarget(MonsterAI ai, Character t) { if (ai != null) { TargetCreature(ai) = t; TargetStatic(ai) = null; } }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    internal static class Taunt_Player_Update
    {
        private static void Postfix(Player __instance)
        {
            try { Taunt.OnUpdate(__instance); }
            catch (Exception e) { FirstN.Log("taunt_upd", 3, $"{Taunt.Tag} 更新で落ちた: {e}"); }
        }
    }

    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    internal static class Taunt_Character_RPC_Damage
    {
        private static void Prefix(Character __instance, out bool __state)
        {
            __state = false;
            try { __state = Taunt.BeginGuard(__instance); }
            catch (Exception e) { FirstN.Log("taunt_guard", 3, $"{Taunt.Tag} 受け止めの準備で落ちた: {e.Message}"); }
        }

        // 2026-11-18: Postfix から Finalizer に。RPC_Damage が途中で例外を出しても、ガード扱いを必ず外す（外れないと、その人がずっとガード扱いになる）
        private static void Finalizer(bool __state)
        {
            if (__state) Taunt.EndGuard();
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.IsBlocking))]
    internal static class Taunt_Humanoid_IsBlocking
    {
        private static void Postfix(Humanoid __instance, ref bool __result)
        {
            if (!__result && Taunt.Guarding != null && __instance == Taunt.Guarding) __result = true;
        }
    }

    [HarmonyPatch(typeof(BaseAI), "FindEnemy")]
    internal static class Taunt_BaseAI_FindEnemy
    {
        [HarmonyPriority(Priority.Low)]   // 長老の脅威度の狙い（Threat）より後に走り、挑発を勝たせる
        private static void Postfix(BaseAI __instance, ref Character __result)
        {
            try
            {
                Character f = Taunt.Focus(__instance);
                if (f != null) __result = f;
            }
            catch (Exception e) { FirstN.Log("taunt_find", 3, $"{Taunt.Tag} 狙いの上書きで落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    internal static class Taunt_Game_Start
    {
        private static void Postfix()
        {
            try { Taunt.RegisterRpc(); }
            catch (Exception e) { Plugin.Log.LogWarning($"{Taunt.Tag} RPC を登録できなかった: {e}"); }
        }
    }
}
