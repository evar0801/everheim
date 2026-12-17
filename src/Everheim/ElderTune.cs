using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 長老の「勝てない要素」を減らす（節 `293_ElderTune`・2026-11-21）。
    ///
    /// 作者の言葉:「長老の調整です。
    ///   ・根を生やす回数が多い。
    ///   ・プレイヤーの真上からツタを発射しているから、1発も当たらない。
    ///   ・普通に攻撃スピードが速すぎ。もっとのっそりしてほしい。
    ///   ・体力ってもしかしてめっちゃ多くない？彼はソロだけど、99%より先に進めない。そして、リジェネがあるからか、削れない。」
    ///
    /// ── 調べて分かったこと ──
    ///   根: 体力99%の段で根を出すのは、バニラの根の技（gd_king_rootspawn → spawn_roots）と 60_HighGround（相手が4m上なら10〜11本）。
    ///       さらに 281_BossTempo が技の選び直しの待ちを半分にしていた。
    ///   ツタ: gd_king_shoot は高さ 7.63m から撃つ（バニラの射程は 8.24m）。Everheim が射程を 20m に伸ばしたので、遠くから
    ///       「向き＋打ち上げ角」で撃ち、相手の頭の上を越えていく（録画でも空から斜めに降っていた）。
    ///   回復: バニラの BaseAI.UpdateRegeneration は戦闘中も2秒ごとに「最大体力 ÷ m_regenAllHPTime」を回復する。
    ///       95_BossHealth が最大体力を ×80 にしたので、回復も ×80 になっていた。
    /// ── ここでやること ──
    ///   ① バニラの根の技の間隔を RootInterval 秒にし、1回の本数を RootsPerCast 本前後にする。
    ///   ② ツタを、撃つ所から相手の中心へ（重力があれば放物線で）向け直す。広がり（命中のぶれ）はバニラのまま。
    ///   ③ 攻撃中の動きの速さを AttackSpeed 倍にする（持ち主の Animator.speed。ZSyncAnimation が全員へ配る）。
    ///   ④ 表のボスは、最後に傷を受けてから RegenPauseSec 秒の間は回復しない。
    ///   ⑤ DisabledMoves の技は長老に使わせない（BaseAI.CanUseAttack で断る。2026-11-21 掴みと突き下ろしを止めた）。
    ///   速さは 2026-11-21 に作者「行動速度を元に戻し」で 1（バニラ）へ戻した。
    /// </summary>
    internal static class ElderTuneConfig
    {
        public const string Section = "293_ElderTune";
        public static ConfigEntry<bool> Enabled, ShootAim;
        public static ConfigEntry<float> RootInterval, AttackSpeed, RegenPauseSec;
        public static ConfigEntry<int> RootsPerCast;
        public static ConfigEntry<string> RegenBosses, DisabledMoves;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "true で長老の根・ツタ・速さを下の値にする。サーバーの値が全員に配られる。");
            RootInterval = c.Bind(Section, "RootInterval", 24f,
                new ConfigDescription("バニラの根の技（gd_king_rootspawn）の間隔（秒）。0 でバニラのまま。", new AcceptableValueRange<float>(0f, 120f)));
            RootsPerCast = c.Bind(Section, "RootsPerCast", 3,
                new ConfigDescription("バニラの根の技が1回に出す根の数（この数か1本少ない数）。0 でバニラのまま。", new AcceptableValueRange<int>(0, 20)));
            ShootAim = c.Bind(Section, "ShootAim", true, "true で、ツタ（gd_king_shoot）を撃つ所から相手の中心へ向け直す。");
            AttackSpeed = c.Bind(Section, "AttackSpeed", 1f,
                new ConfigDescription("長老の攻撃中の動きの速さの倍率。1 でバニラのまま。", new AcceptableValueRange<float>(0.3f, 1f)));
            RegenPauseSec = c.Bind(Section, "RegenPauseSec", 60f,
                new ConfigDescription("下のボスが最後に傷を受けてから、この秒数の間は自然回復しない。0 でバニラのまま（戦闘中も回復）。", new AcceptableValueRange<float>(0f, 600f)));
            RegenBosses = c.Bind(Section, "RegenBosses", "gd_king,Bonemass,Dragon,GoblinKing,SeekerQueen,Fader,FrozenKing,FrozenKing_p3",
                "戦闘中の回復を止めるボス（prefab 名のカンマ区切り）。95_BossHealth で体力を上げたボスは、回復も同じ倍率で増えている。");
            // 2026-11-21 作者「つかみ攻撃とぱっと見しゃがむだけの技をいったん全部オフにしよう。」
            DisabledMoves = c.Bind(Section, "DisabledMoves", "Everheim_elder_grab,Everheim_elder_airgrab,Everheim_elder_stab",
                "長老に使わせない技（アイテム名のカンマ区切り）。空にすると全部使う。動きのファイルは消さずに残る。");
            ServerConfig.Register("etOff", () => DisabledMoves.Value);
            ServerConfig.Register("etOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("etRootInt", () => ServerConfig.Num(RootInterval.Value));
            ServerConfig.Register("etRootN", () => RootsPerCast.Value.ToString());
            ServerConfig.Register("etAim", () => ShootAim.Value ? "1" : "0");
            ServerConfig.Register("etSpd", () => ServerConfig.Num(AttackSpeed.Value));
            ServerConfig.Register("etRegen", () => ServerConfig.Num(RegenPauseSec.Value));
            ServerConfig.Register("etRegenWho", () => RegenBosses.Value);
        }

        public static bool On() => Enabled != null && ServerConfig.GetString("etOn", Enabled.Value ? "1" : "0") == "1";
    }

    internal static class ElderTune
    {
        internal const string Tag = "[Everheim/長老の調整]";
        private static readonly AccessTools.FieldRef<Attack, Humanoid> _atkChar = AccessTools.FieldRefAccess<Attack, Humanoid>("m_character");
        private static readonly AccessTools.FieldRef<Character, Animator> _anim = AccessTools.FieldRefAccess<Character, Animator>("m_animator");
        private static readonly AccessTools.FieldRef<BaseAI, Character> _aiChar = AccessTools.FieldRefAccess<BaseAI, Character>("m_character");
        private static readonly AccessTools.FieldRef<BaseAI, float> _sinceHurt = AccessTools.FieldRefAccess<BaseAI, float>("m_timeSinceHurt");
        private static readonly AccessTools.FieldRef<BaseAI, ZNetView> _aiView = AccessTools.FieldRefAccess<BaseAI, ZNetView>("m_nview");
        private static readonly Dictionary<int, float> _touched = new Dictionary<int, float>();   // 速さを下げた長老 → 下げた値
        private static string _regenRaw;
        private static readonly HashSet<string> _regenSet = new HashSet<string>();

        internal static bool IsElder(Character c) => c != null && Utils.GetPrefabName(c.gameObject) == "gd_king";

        /// <summary>ZNetScene.Awake の後: 根の技の間隔と本数。</summary>
        internal static void Build(ZNetScene scene)
        {
            if (!ElderTuneConfig.On()) return;
            GameObject elder = scene.GetPrefab("gd_king");
            Humanoid hum = elder != null ? elder.GetComponent<Humanoid>() : null;
            if (hum == null) return;
            GameObject root = BossFights.FindItem(hum, "gd_king_rootspawn");
            Attack atk = root != null ? BossFights.AttackOf(root) : null;
            ItemDrop.ItemData.SharedData sh = root != null ? BossFights.SharedOf(root) : null;
            if (atk == null || sh == null)
            {
                Plugin.Log.LogWarning(Tag + "gd_king_rootspawn が無いので根を触れない。");
                return;
            }
            float interval = ServerConfig.GetFloat("etRootInt", ElderTuneConfig.RootInterval.Value);
            float before = sh.m_aiAttackInterval;
            if (interval > 0f) sh.m_aiAttackInterval = interval;

            int n = ServerConfig.GetInt("etRootN", ElderTuneConfig.RootsPerCast.Value);
            string count = "バニラのまま";
            SpawnAbility sa = atk.m_attackProjectile != null ? atk.m_attackProjectile.GetComponent<SpawnAbility>() : null;
            if (sa != null && n > 0)
            {
                count = $"{sa.m_minToSpawn}〜{sa.m_maxToSpawn - 1} → {Mathf.Max(1, n - 1)}〜{n}";
                sa.m_minToSpawn = Mathf.Max(1, n - 1);
                sa.m_maxToSpawn = n + 1;   // Random.Range(int, int) は上が入らない
            }
            Attack shoot = BossFights.AttackOf(BossFights.FindItem(hum, "gd_king_shoot"));
            string shootInfo = "";
            if (shoot != null)
            {
                Projectile p = shoot.m_attackProjectile != null ? shoot.m_attackProjectile.GetComponent<Projectile>() : null;
                shootInfo = $"・ツタ: 速さ {ServerConfig.Num(shoot.m_projectileVelMin)}〜{ServerConfig.Num(shoot.m_projectileVel)} 打ち上げ角 {ServerConfig.Num(shoot.m_launchAngle)} " +
                            $"ぶれ {ServerConfig.Num(shoot.m_projectileAccuracy)} 重力 {(p != null ? ServerConfig.Num(p.m_gravity) : "?")}";
            }
            Plugin.Log.LogInfo(Tag + $"根の技の間隔 {ServerConfig.Num(before)}s → {ServerConfig.Num(sh.m_aiAttackInterval)}s・1回の本数 {count}{shootInfo}");
        }

        /// <summary>GetProjectileSpawnPoint の後: ツタを相手の中心へ向け直す。</summary>
        internal static void Aim(Attack a, Vector3 spawnPoint, ref Vector3 aimDir)
        {
            if (a == null || a.m_attackAnimation != "shoot") return;
            Humanoid h = _atkChar(a);
            if (!IsElder(h) || !ElderTuneConfig.On() || ServerConfig.GetString("etAim", ElderTuneConfig.ShootAim.Value ? "1" : "0") != "1") return;
            BaseAI ai = h.GetComponent<BaseAI>();
            Character tgt = ai != null ? ai.GetTargetCreature() : null;
            if (tgt == null) return;
            Vector3 to = tgt.GetCenterPoint() - spawnPoint;
            Vector3 flat = new Vector3(to.x, 0f, to.z);
            float d = flat.magnitude;
            if (d < 0.1f) { aimDir = to.normalized; return; }
            Projectile p = a.m_attackProjectile != null ? a.m_attackProjectile.GetComponent<Projectile>() : null;
            float g = p != null ? p.m_gravity : 0f;
            float v = 0.5f * (Mathf.Max(0.1f, a.m_projectileVelMin) + Mathf.Max(0.1f, a.m_projectileVel));
            Vector3 before = aimDir;
            if (g <= 0.01f) aimDir = to.normalized;
            else
            {
                // 低い方の放物線: tanθ = (v² − √(v⁴ − g(g d² + 2 dy v²))) / (g d)
                float dy = to.y, v2 = v * v;
                float disc = v2 * v2 - g * (g * d * d + 2f * dy * v2);
                float ang = disc >= 0f ? Mathf.Atan((v2 - Mathf.Sqrt(disc)) / (g * d)) : Mathf.PI / 4f;
                Vector3 h0 = flat / d;
                aimDir = (h0 * Mathf.Cos(ang) + Vector3.up * Mathf.Sin(ang)).normalized;
            }
            FirstN.Log("elder_aim", 6, Tag + $"ツタを相手へ向け直した: 水平 {ServerConfig.Num(d)}m 高低 {ServerConfig.Num(to.y)}m・向きの差 {ServerConfig.Num(Vector3.Angle(before, aimDir))}°");
        }

        /// <summary>MonsterAI.UpdateAI の後（持ち主の端末）: 攻撃中の動きを遅くする。</summary>
        internal static void Tick(MonsterAI ai)
        {
            Character c = _aiChar(ai);
            if (!IsElder(c)) return;
            Animator an = _anim(c);
            if (an == null) return;
            int id = c.GetInstanceID();
            float slow = ElderTuneConfig.On() ? ServerConfig.GetFloat("etSpd", ElderTuneConfig.AttackSpeed.Value) : 1f;
            bool touched = _touched.TryGetValue(id, out float set);
            if (c is Humanoid h && h.InAttack() && slow < 0.999f)
            {
                // ほかの処理（猛攻の後隙・当たりの一瞬止め）が速さを変えている間は触らない
                if (Mathf.Abs(an.speed - 1f) < 0.001f) { an.speed = slow; _touched[id] = slow; }
                return;
            }
            if (touched)
            {
                if (Mathf.Abs(an.speed - set) < 0.001f) an.speed = 1f;
                _touched.Remove(id);
            }
        }

        private static string _offRaw;
        private static readonly HashSet<string> _offSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>CanUseAttack の後: 止めた技なら false。</summary>
        internal static bool Blocked(Character c, ItemDrop.ItemData item)
        {
            if (item == null || !IsElder(c) || !ElderTuneConfig.On()) return false;
            string raw = ServerConfig.GetString("etOff", ElderTuneConfig.DisabledMoves.Value) ?? "";
            if (raw != _offRaw)
            {
                _offRaw = raw;
                _offSet.Clear();
                foreach (string t in raw.Split(','))
                {
                    string n = t.Trim();
                    if (n.Length == 0) continue;
                    _offSet.Add(n);
                    _offSet.Add("$" + n);   // 技の表示名（$everheim_elder_grab）でも当たるように
                }
            }
            if (_offSet.Count == 0) return false;
            string drop = item.m_dropPrefab != null ? item.m_dropPrefab.name : "";
            string label = item.m_shared != null ? item.m_shared.m_name : "";
            if (!_offSet.Contains(drop) && !_offSet.Contains(label)) return false;
            FirstN.Log("elder_off", 4, Tag + $"止めた技なので使わせない: {(drop.Length > 0 ? drop : label)}");
            return true;
        }

        /// <summary>BaseAI.UpdateRegeneration の前: 傷を受けて間もない表のボスは回復しない。</summary>
        internal static bool AllowRegen(BaseAI ai)
        {
            float pause = ServerConfig.GetFloat("etRegen", ElderTuneConfig.RegenPauseSec.Value);
            if (pause <= 0f) return true;
            Character c = _aiChar(ai);
            if (c == null || !c.IsBoss()) return true;
            string raw = ServerConfig.GetString("etRegenWho", ElderTuneConfig.RegenBosses.Value) ?? "";
            if (raw != _regenRaw)
            {
                _regenRaw = raw;
                _regenSet.Clear();
                foreach (string s in raw.Split(',')) if (s.Trim().Length > 0) _regenSet.Add(s.Trim());
            }
            if (!_regenSet.Contains(Utils.GetPrefabName(c.gameObject))) return true;
            if (_sinceHurt(ai) >= pause) return true;
            // バニラは「前回の回復からの経過時間」で回復量を出すので、止めている間も時刻だけは進める（止めを解いた瞬間に、止めた分をまとめて回復させない）。
            ZNetView nv = _aiView(ai);
            if (nv != null && nv.IsValid() && nv.IsOwner() && ZNet.instance != null) { long now = ZNet.instance.GetTime().Ticks; if (now - nv.GetZDO().GetLong(ZDOVars.s_worldTimeHash, 0L) > TimeSpan.TicksPerSecond) nv.GetZDO().Set(ZDOVars.s_worldTimeHash, now); }
            FirstN.Log("boss_regen_pause", 4, Tag + $"{Utils.GetPrefabName(c.gameObject)} は傷を受けて {ServerConfig.Num(_sinceHurt(ai))}s なので回復しない（{ServerConfig.Num(pause)}s まで）");
            return false;
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_ElderTune
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ZNetScene __instance)
        {
            try { ElderTune.Build(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(ElderTune.Tag + "組み立てで例外: " + e); }
        }
    }

    [HarmonyPatch(typeof(Attack), "GetProjectileSpawnPoint")]
    public static class Attack_GetProjectileSpawnPoint_ElderTune
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Attack __instance, Vector3 spawnPoint, ref Vector3 aimDir)
        {
            try { ElderTune.Aim(__instance, spawnPoint, ref aimDir); }
            catch (Exception e) { FirstN.Log("elder_aim_err", 3, ElderTune.Tag + "ツタの狙いで例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(MonsterAI), "UpdateAI")]
    public static class MonsterAI_UpdateAI_ElderTune
    {
        private static void Postfix(MonsterAI __instance)
        {
            try { ElderTune.Tick(__instance); }
            catch (Exception e) { FirstN.Log("elder_spd_err", 3, ElderTune.Tag + "速さの処理で例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.CanUseAttack))]
    public static class BaseAI_CanUseAttack_ElderTune
    {
        private static void Postfix(Character ___m_character, ItemDrop.ItemData item, ref bool __result)
        {
            try { if (__result && ElderTune.Blocked(___m_character, item)) __result = false; }
            catch (Exception e) { FirstN.Log("elder_off_err", 3, ElderTune.Tag + "止めた技の門で例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(BaseAI), "UpdateRegeneration")]
    public static class BaseAI_UpdateRegeneration_ElderTune
    {
        private static bool Prefix(BaseAI __instance)
        {
            try { return ElderTune.AllowRegen(__instance); }
            catch (Exception e) { FirstN.Log("boss_regen_err", 3, ElderTune.Tag + "回復の判定で例外: " + e.Message); return true; }
        }
    }
}
