using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 210_YagluthMoves — ヤグルスの単発の技を3本足す（ボスの技の第2波・`docs/design/boss_motion_wave2.md` §3-2・2026-11-10）。
    ///
    /// 作者の言葉:「連携攻撃の案をいったん捨てて、単純にモーションの種類と完成度を挙げていくのはどう？」
    ///             「咆哮はバニラでボスが出現するときの音でいいよ。既存アセットの流用を目指そう。」
    ///
    /// 🔴 ヤグルスのクリップは攻撃4本だけ（LazerBreath・Let it Rain・MagicNova・Taunt）。`punch` などのトリガーはクリップの無い残骸。
    ///    そこで Unity で焼かず（R10）、この4本の動きを流用し、当たりの形・置き場所・再生の速さを変えて別の技にする。
    ///
    /// | 技 | 流用するもの | 役割（バニラの技との違い） |
    /// |---|---|---|
    /// | 星墜とし `Everheim_GoblinKing_StarFall` | 隕石の雨の動き（Let it Rain）と隕石 `projectile_meteor` | 隕石5発を相手の居た1点へ真上から 0.6 秒おきに落とす。バニラの隕石の雨は半径15mにばらまく＝面で削る。こちらは「止まるな」 |
    /// | 地走り `Everheim_GoblinKing_GroundBeam` | 光線の動き（LazerBreath）と光線の弾 `projectile_beam` | 光線を足元から先へ地面を這わせて伸ばす（5m→30m）。体はゆっくりしか回らない＝線を横へ避ける。バニラの光線は相手の体を追い続ける |
    /// | 焔の環 `Everheim_GoblinKing_FlameRing` | 炎の衝撃の動き（MagicNova）と見た目 `fx_goblinking_nova` | 自分を中心に半径8mを焼く（背中・横にも届く）。残り火は置かない。バニラの炎の衝撃は右手の前4.5mの球＋10秒残る火 |
    ///
    /// 作りの決まり（企画 §1）:
    ///   R1 遅め … 3本とも、技の間だけアニメの速さを落とす（溜めは 0.9 倍から当たりの直前で 0.55〜0.65 倍へ）。速さは Animator.speed を持ち主が変え、ZSyncAnimation が配る。
    ///   R2 後隙 … 当たりの後は 0.55〜0.7 倍のまま流す（焔の環で約4秒・バニラ約2.2秒）。
    ///   R3 余韻 … 当たりの後を遅く流すので、構えへゆっくり戻る。
    ///   R4 足 … 3本とも m_speedFactor = 0（技の間に滑らない）。
    ///   R5 溜め … 溜めは当たりの時刻へ向けて少しずつ遅くなる（読める）。
    ///   R6 向き … 星墜としは溜めの間に相手へ向き直る。地走りは体がゆっくり相手へ回る（線が追ってくる）。焔の環は向きを問わない（全周）。
    ///   R7 … 動きはバニラのクリップのまま足さない。
    ///   R8 … 3本とも地上の的に当たることを combat_probe で確かめる。
    ///   R9 … 連携は作らない。咆哮（YagluthRoar.cs）の連携のセットは読まないようにした（50%の合図は1回の単発の咆哮として残す）。
    ///   R10 … 上の表（新しいクリップ・音・エフェクトは無い）。
    ///
    /// 検証用（既定は無効）: DumpInventory（在庫の書き出し）・OnlyMove（その技だけ使わせる）。録画の道具（94_SkillRecorder）が有効なときだけ、バニラの技の表示名を和名にする。
    /// </summary>
    internal static class YagluthMovesConfig
    {
        public const string Section = "210_YagluthMoves";

        public static ConfigEntry<bool> Enabled, StarFall, GroundBeam, FlameRing;
        public static ConfigEntry<float> StarCount, StarRadius, StarDelay, StarInterval, StarWindup, StarRecover;
        public static ConfigEntry<float> BeamBursts, BeamStep, BeamStart, BeamEnd, BeamTurn, BeamInterval, BeamWindup, BeamRecover;
        public static ConfigEntry<float> RingRadius, RingInterval, RingWindup, RingRecover;
        public static ConfigEntry<bool> DumpInventory;
        public static ConfigEntry<string> OnlyMove;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true, "true でヤグルスに単発の技（星墜とし・地走り・焔の環）を足す。false で何も足さない（バニラの技と咆哮はそのまま）。起動し直しで効く。");

            StarFall = config.Bind(Section, "StarFall", true, "① 星墜とし（隕石を相手の居た1点へ順に落とす）を足す。");
            StarCount = config.Bind(Section, "StarCount", 5f, new ConfigDescription("星墜としの隕石の数（バニラの隕石の雨は10発を半径15mに）。1発は火120＋打40・爆風半径5m（バニラの隕石のまま）。", new AcceptableValueRange<float>(1f, 12f)));
            StarRadius = config.Bind(Section, "StarRadius", 2.5f, new ConfigDescription("星墜としのばらつきの半径（m）。小さいほど1点に集まる。", new AcceptableValueRange<float>(0f, 15f)));
            StarDelay = config.Bind(Section, "StarDelay", 0.6f, new ConfigDescription("隕石1発ごとの間（秒・バニラ 0.5）。", new AcceptableValueRange<float>(0.05f, 3f)));
            StarInterval = config.Bind(Section, "StarInterval", 22f, new ConfigDescription("星墜としを使う間隔（秒・バニラの隕石の雨は20）。", new AcceptableValueRange<float>(2f, 300f)));
            StarWindup = config.Bind(Section, "StarWindup", 0.6f, new ConfigDescription("星墜としの溜めの終わり（当たりの直前）のアニメの速さ。始まりは 0.9 で、少しずつここまで遅くなる。", new AcceptableValueRange<float>(0.1f, 2f)));
            StarRecover = config.Bind(Section, "StarRecover", 0.6f, new ConfigDescription("星墜としの当たりの後のアニメの速さ（小さいほど後隙が長い）。", new AcceptableValueRange<float>(0.1f, 2f)));

            GroundBeam = config.Bind(Section, "GroundBeam", true, "② 地走り（光線を足元から先へ地面を這わせる）を足す。");
            BeamBursts = config.Bind(Section, "BeamBursts", 24f, new ConfigDescription("地走りの光線の弾の数（0.1秒に1発・バニラの光線は20発）。弾1発は火40＋雷20（バニラの光線のまま）。", new AcceptableValueRange<float>(4f, 60f)));
            BeamStep = config.Bind(Section, "BeamStep", 0.02f, new ConfigDescription("地走りの弾と弾の間（秒・バニラの光線は 0.1）。🔴 動きが構えへ戻ると残りの弾は出ない（Attack.Update が止まる）ので、弾の数×この秒数は当たりの後の動きより短くする。", new AcceptableValueRange<float>(0.02f, 0.5f)));
            BeamStart = config.Bind(Section, "BeamStart", 5f, new ConfigDescription("地走りが地面に当たり始める距離（m）。", new AcceptableValueRange<float>(0f, 30f)));
            BeamEnd = config.Bind(Section, "BeamEnd", 30f, new ConfigDescription("地走りが伸びきる距離（m）。", new AcceptableValueRange<float>(5f, 45f)));
            BeamTurn = config.Bind(Section, "BeamTurn", 0f, new ConfigDescription("地走りの間に体が相手へ回る速さ（攻撃の回る速さの倍率・バニラの光線は 2）。0＝向いた方へまっすぐ縦に走らせる（2026-11-10 作者「地走りに関しては素早く縦に出して、後隙は今までと一緒で残す」）。", new AcceptableValueRange<float>(0f, 3f)));
            BeamInterval = config.Bind(Section, "BeamInterval", 18f, new ConfigDescription("地走りを使う間隔（秒・バニラの光線は12）。", new AcceptableValueRange<float>(2f, 300f)));
            BeamWindup = config.Bind(Section, "BeamWindup", 0.65f, new ConfigDescription("地走りの溜めの終わりのアニメの速さ。", new AcceptableValueRange<float>(0.1f, 2f)));
            BeamRecover = config.Bind(Section, "BeamRecover", 0.7f, new ConfigDescription("地走りの当たりの後のアニメの速さ。", new AcceptableValueRange<float>(0.1f, 2f)));

            FlameRing = config.Bind(Section, "FlameRing", true, "③ 焔の環（自分を中心に周りを焼く）を足す。");
            RingRadius = config.Bind(Section, "RingRadius", 8f, new ConfigDescription("焔の環の半径（m・バニラの炎の衝撃の球と同じ 8）。ダメージは炎の衝撃のまま（火65＋雷65）。", new AcceptableValueRange<float>(2f, 20f)));
            RingInterval = config.Bind(Section, "RingInterval", 20f, new ConfigDescription("焔の環を使う間隔（秒・バニラの炎の衝撃は16）。", new AcceptableValueRange<float>(2f, 300f)));
            RingWindup = config.Bind(Section, "RingWindup", 0.55f, new ConfigDescription("焔の環の溜めの終わりのアニメの速さ。", new AcceptableValueRange<float>(0.1f, 2f)));
            RingRecover = config.Bind(Section, "RingRecover", 0.55f, new ConfigDescription("焔の環の当たりの後のアニメの速さ（0.55 で後隙 約4秒・バニラ約2.2秒）。", new AcceptableValueRange<float>(0.1f, 2f)));

            DumpInventory = config.Bind(Section, "DumpInventory", false,
                "🔴 検証用。起動時にヤグルスの攻撃の数値・飛翔体の中身・クリップの長さと当たりの時刻をログへ書く。");
            OnlyMove = config.Bind(Section, "OnlyMove", "",
                "🔴 検証用。攻撃のアイテム名（例 Everheim_GoblinKing_StarFall）を書くと、ヤグルスはその技しか使わない。空ならふだんどおり。");
        }
    }

    internal static class YagluthMoves
    {
        public const string Tag = "[Everheim/ヤグルス] ";
        public const string Boss = "GoblinKing";
        public static readonly string[] Bosses = { "GoblinKing", "Aspect_Yagluth" };

        public const string NameStar = "星墜とし";
        public const string NameBeam = "地走り";
        public const string NameRing = "焔の環";

        /// <summary>技の間の速さ（表示名 → 速さの形）。</summary>
        internal sealed class SpeedProfile
        {
            public string Clip;
            public float Start = 0.9f, Windup, Recover;
            public float HitTime = -1f;
        }

        internal static readonly Dictionary<string, SpeedProfile> Speeds = new Dictionary<string, SpeedProfile>();

        private static bool _built;

        public static void Build(ZNetScene scene)
        {
            if (scene == null) return;
            if (YagluthMovesConfig.DumpInventory.Value) Dump(scene, "組み立て前");
            if (!YagluthMovesConfig.Enabled.Value || _built) return;
            _built = true;

            var made = new List<string>();
            foreach (string boss in Bosses)
            {
                GameObject go = scene.GetPrefab(boss);
                Humanoid hum = go != null ? go.GetComponent<Humanoid>() : null;
                if (hum == null) { if (boss == Boss) Plugin.Log.LogWarning(Tag + boss + " が見つからない。"); continue; }
                Animator an = go.GetComponentInChildren<Animator>(true);
                if (YagluthMovesConfig.StarFall.Value) { string r = MakeStar(scene, hum, boss, an); if (r != null) made.Add(r); }
                if (YagluthMovesConfig.GroundBeam.Value) { string r = MakeBeam(hum, boss, an); if (r != null) made.Add(r); }
                if (YagluthMovesConfig.FlameRing.Value) { string r = MakeRing(hum, boss, an); if (r != null) made.Add(r); }
            }

            if (SkillRecorderConfig.Enabled != null && SkillRecorderConfig.Enabled.Value) LabelVanilla(scene);
            Plugin.Log.LogInfo(Tag + "技を足した: " + (made.Count > 0 ? string.Join(" / ", made.ToArray()) : "なし") +
                               $"（速さの形 {Speeds.Count} 件・OnlyMove={(YagluthMovesConfig.OnlyMove.Value.Length > 0 ? YagluthMovesConfig.OnlyMove.Value : "-")}）");
            if (YagluthMovesConfig.DumpInventory.Value) Dump(scene, "組み立て後");
        }

        // ---------------------------------------------------------------- 技を作る

        /// <summary>バニラの攻撃（名前）を写して新しい技の札にする。SharedData と Attack も写してから書き換える（バニラの値を変えない）。</summary>
        private static GameObject CloneFrom(Humanoid hum, string boss, string anim, string suffix, string jaName)
        {
            string newName = "Everheim_" + boss + "_" + suffix;
            if (BossFights.FindItem(hum, newName) != null) return null;
            GameObject src = null;
            foreach (GameObject g in hum.m_defaultItems ?? new GameObject[0])
            {
                // 名前ではなく動きで探す（Aspect_Yagluth は技のアイテム名が違う）
                Attack a = BossFights.AttackOf(g);
                if (a != null && a.m_attackAnimation == anim && !g.name.StartsWith("Everheim_", StringComparison.Ordinal)) { src = g; break; }
            }
            if (src == null)
            {
                // Aspect_Yagluth（1.0 の別の個体）は隕石の雨を持っていない＝作らないのが正しい。本体に無いときだけ警告にする
                if (boss == Boss) Plugin.Log.LogWarning(Tag + boss + $" に動き {anim} の攻撃が無いので{jaName}を作れない。");
                else Plugin.Log.LogInfo(Tag + boss + $" は動き {anim} の攻撃を持たないので{jaName}は足さない。");
                return null;
            }
            GameObject clone = BossFights.Clone(src, newName);
            ItemDrop d = clone.GetComponent<ItemDrop>();
            ItemDrop.ItemData.SharedData sh = (ItemDrop.ItemData.SharedData)AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(d.m_itemData.m_shared, null);
            sh.m_attack = sh.m_attack.Clone();
            d.m_itemData.m_shared = sh;
            sh.m_name = jaName;   // `$` の無い名前は Localize がそのまま返す
            sh.m_aiMinHealthPercentage = 0f;
            sh.m_aiMaxHealthPercentage = 1f;
            sh.m_aiPrioritized = false;
            sh.m_attack.m_speedFactor = 0f;   // 技の間に滑らない（R4）
            return clone;
        }

        private static void Finish(Humanoid hum, GameObject clone)
        {
            BossFights.RegisterInObjectDB(clone);
            BossFights.Append(hum, clone);
        }

        private static float HitTimeOf(Animator an, string clipName)
        {
            if (an == null || an.runtimeAnimatorController == null) return -1f;
            foreach (AnimationClip c in an.runtimeAnimatorController.animationClips)
            {
                if (c == null || c.name != clipName) continue;
                float best = -1f;
                foreach (AnimationEvent e in c.events)
                    if (e.functionName == "Hit" && (best < 0f || e.time < best)) best = e.time;
                return best;
            }
            return -1f;
        }

        private static void AddSpeed(string jaName, Animator an, string clip, float windup, float recover)
        {
            Speeds[jaName] = new SpeedProfile { Clip = clip, Windup = windup, Recover = recover, HitTime = HitTimeOf(an, clip) };
        }

        /// <summary>① 星墜とし: 隕石の雨の生成物を写し、相手の居た1点の真上から順に落とす。</summary>
        private static string MakeStar(ZNetScene scene, Humanoid hum, string boss, Animator an)
        {
            GameObject clone = CloneFrom(hum, boss, "cast1", "StarFall", NameStar);
            if (clone == null) return null;
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(clone);
            Attack atk = sh.m_attack;
            if (atk.m_attackProjectile == null) { Plugin.Log.LogWarning(Tag + boss + $" の隕石の雨に生成物が無いので{NameStar}を作れない。"); return null; }
            GameObject proj = BossFights.Clone(atk.m_attackProjectile, "Everheim_" + boss + "_StarFall_Spawn");
            SpawnAbility sa = proj.GetComponent<SpawnAbility>();
            if (sa == null) { Plugin.Log.LogWarning(Tag + boss + $" の隕石の雨の生成物に SpawnAbility が無いので{NameStar}を作れない。"); return null; }
            RegisterPrefab(scene, proj);
            atk.m_attackProjectile = proj;
            // 🔴 バニラは生成物をヤグルスの30m後ろ（m_attackRange=-30）に出し、そこから相手を探す（m_maxTargetRange 40）。
            //    相手の真上へ落とすので、生成物は自分の足元に出し、相手を探す範囲も技の届く距離に合わせる。
            atk.m_attackRange = 0f;
            atk.m_attackHeight = 0f;
            atk.m_speedFactorRotation = 0.5f;   // 溜めの間は相手へ向き直る（R6）
            int n = Mathf.RoundToInt(YagluthMovesConfig.StarCount.Value);
            sa.m_spawnAtTarget = true;          // 相手の居た所を中心に
            sa.m_targetType = SpawnAbility.TargetType.ClosestEnemy;
            sa.m_minToSpawn = n;
            sa.m_maxToSpawn = n + 1;            // Random.Range(int, int) は上が入らない
            sa.m_spawnRadius = YagluthMovesConfig.StarRadius.Value;
            sa.m_spawnDelay = YagluthMovesConfig.StarDelay.Value;
            sa.m_maxTargetRange = 45f;
            sh.m_aiAttackInterval = YagluthMovesConfig.StarInterval.Value;
            sh.m_aiAttackRange = 35f;
            sh.m_aiAttackRangeMin = 6f;
            sh.m_aiAttackMaxAngle = 30f;
            AddSpeed(NameStar, an, "Let it Rain", YagluthMovesConfig.StarWindup.Value, YagluthMovesConfig.StarRecover.Value);
            Finish(hum, clone);
            return $"{boss}:{NameStar}（隕石 {n} 発・半径 {N(sa.m_spawnRadius)}m・{N(sa.m_spawnDelay)}s おき・射程 {N(sh.m_aiAttackRangeMin)}〜{N(sh.m_aiAttackRange)}m・間隔 {N(sh.m_aiAttackInterval)}s・当たりの時刻 {N(Speeds[NameStar].HitTime)}s）";
        }

        /// <summary>② 地走り: 光線の弾を、足元から先へ地面に当てていく（弾の向きは GetProjectileSpawnPoint の後で決め直す）。</summary>
        private static string MakeBeam(Humanoid hum, string boss, Animator an)
        {
            GameObject clone = CloneFrom(hum, boss, "beam", "GroundBeam", NameBeam);
            if (clone == null) return null;
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(clone);
            Attack atk = sh.m_attack;
            atk.m_projectileBursts = Mathf.RoundToInt(YagluthMovesConfig.BeamBursts.Value);
            atk.m_burstInterval = YagluthMovesConfig.BeamStep.Value;
            atk.m_speedFactorRotation = YagluthMovesConfig.BeamTurn.Value;
            sh.m_aiAttackInterval = YagluthMovesConfig.BeamInterval.Value;
            sh.m_aiAttackRange = YagluthMovesConfig.BeamEnd.Value;
            sh.m_aiAttackRangeMin = Mathf.Max(4f, YagluthMovesConfig.BeamStart.Value);
            sh.m_aiAttackMaxAngle = 25f;
            AddSpeed(NameBeam, an, "LazerBreath", YagluthMovesConfig.BeamWindup.Value, YagluthMovesConfig.BeamRecover.Value);
            Finish(hum, clone);
            return $"{boss}:{NameBeam}（弾 {atk.m_projectileBursts} 発 {N(atk.m_burstInterval)}s おき・{N(YagluthMovesConfig.BeamStart.Value)}→{N(YagluthMovesConfig.BeamEnd.Value)}m・回る {N(atk.m_speedFactorRotation)}・間隔 {N(sh.m_aiAttackInterval)}s・当たりの時刻 {N(Speeds[NameBeam].HitTime)}s）";
        }

        /// <summary>③ 焔の環: 炎の衝撃の当たりの球を自分の中心に置き、残り火（aoe_nova）は置かない。</summary>
        private static string MakeRing(Humanoid hum, string boss, Animator an)
        {
            GameObject clone = CloneFrom(hum, boss, "nova", "FlameRing", NameRing);
            if (clone == null) return null;
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(clone);
            Attack atk = sh.m_attack;
            // 球の中心 = 攻撃の原点 + 上×高さ + 前×m_attackRange + 右×m_attackOffset（Attack.DoAreaAttack の IL）。見た目（fx_goblinking_nova）も同じ所に出る
            atk.m_attackRange = 0f;
            atk.m_attackOffset = 0f;
            atk.m_attackRayWidth = YagluthMovesConfig.RingRadius.Value;
            atk.m_spawnOnTrigger = null;        // 10秒残る火（半径10m）は置かない＝後隙に叩ける（R2）
            atk.m_speedFactorRotation = 0f;
            sh.m_aiAttackInterval = YagluthMovesConfig.RingInterval.Value;
            // 🔴 撃ち始める距離は半径より内側に。+1m にしていたら、的が 9m に立ったまま 12 回空振りした（2026-11-10 の戦わせる検査）
            sh.m_aiAttackRange = Mathf.Max(1f, YagluthMovesConfig.RingRadius.Value - 1.5f);
            sh.m_aiAttackRangeMin = 0f;
            sh.m_aiAttackMaxAngle = 180f;       // 背中・横の相手にも出す（バニラの炎の衝撃は正面 90°）
            AddSpeed(NameRing, an, "MagicNova", YagluthMovesConfig.RingWindup.Value, YagluthMovesConfig.RingRecover.Value);
            Finish(hum, clone);
            return $"{boss}:{NameRing}（半径 {N(atk.m_attackRayWidth)}m・{Val(sh.m_damages)}・射程 {N(sh.m_aiAttackRange)}m・全周・間隔 {N(sh.m_aiAttackInterval)}s・当たりの時刻 {N(Speeds[NameRing].HitTime)}s）";
        }

        /// <summary>複製した prefab を ZNetScene の名前表へ入れる（ZNetView があるとき。無いと他の端末に見えない）。</summary>
        private static void RegisterPrefab(ZNetScene scene, GameObject go)
        {
            if (go.GetComponent<ZNetView>() == null) return;
            if (scene.m_prefabs != null && !scene.m_prefabs.Contains(go)) scene.m_prefabs.Add(go);
            try
            {
                Dictionary<int, GameObject> named = AccessTools.FieldRefAccess<ZNetScene, Dictionary<int, GameObject>>("m_namedPrefabs")(scene);
                if (named != null) named[go.name.GetStableHashCode()] = go;
            }
            catch (Exception e) { Plugin.Log.LogWarning(Tag + $"「{go.name}」を名前表へ入れられなかった: {e.Message}"); }
        }

        // ---------------------------------------------------------------- 技の間の速さ（持ち主）

        private static readonly AccessTools.FieldRef<CharacterAnimEvent, Character> _evChar = AccessTools.FieldRefAccess<CharacterAnimEvent, Character>("m_character");
        private static readonly AccessTools.FieldRef<CharacterAnimEvent, Animator> _evAnim = AccessTools.FieldRefAccess<CharacterAnimEvent, Animator>("m_animator");
        private static readonly AccessTools.FieldRef<CharacterAnimEvent, ZNetView> _evView = AccessTools.FieldRefAccess<CharacterAnimEvent, ZNetView>("m_nview");
        private static readonly AccessTools.FieldRef<Humanoid, Attack> _curAttack = AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");
        private static readonly AccessTools.FieldRef<Attack, ItemDrop.ItemData> _atkWeapon = AccessTools.FieldRefAccess<Attack, ItemDrop.ItemData>("m_weapon");
        private static readonly AccessTools.FieldRef<Attack, Humanoid> _atkChar = AccessTools.FieldRefAccess<Attack, Humanoid>("m_character");
        private static readonly AccessTools.FieldRef<Attack, int> _atkBursts = AccessTools.FieldRefAccess<Attack, int>("m_projectileBurstsFired");

        internal static void ApplySpeed(CharacterAnimEvent ev)
        {
            if (Speeds.Count == 0) return;
            Humanoid h = _evChar(ev) as Humanoid;
            if (h == null || !h.InAttack()) return;
            ZNetView nv = _evView(ev);
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            Attack a = _curAttack(h);
            ItemDrop.ItemData w = a != null ? _atkWeapon(a) : null;
            SpeedProfile p;
            if (w == null || w.m_shared == null || !Speeds.TryGetValue(w.m_shared.m_name, out p)) return;
            Animator an = _evAnim(ev);
            if (an == null || an.speed < 0.01f) return;   // 当たりの一瞬止め（FreezeFrame）の間は触らない

            float speed = p.Start;
            AnimatorClipInfo[] ci = an.GetCurrentAnimatorClipInfo(0);
            if (ci.Length > 0 && ci[0].clip != null && ci[0].clip.name == p.Clip)
            {
                float t = an.GetCurrentAnimatorStateInfo(0).normalizedTime * ci[0].clip.length;
                float hit = p.HitTime > 0f ? p.HitTime : ci[0].clip.length * 0.5f;
                speed = t < hit ? Mathf.Lerp(p.Start, p.Windup, Mathf.Clamp01(t / hit)) : p.Recover;
            }
            if (!Mathf.Approximately(an.speed, speed)) an.speed = speed;
        }

        private static readonly Dictionary<Attack, Vector3> _beamDir = new Dictionary<Attack, Vector3>();

        /// <summary>地走り: k 発目の弾を、足元から BeamStart→BeamEnd へ地面の1点に向けて撃つ。向きは毎発その時の体の正面（体はゆっくり相手へ回る）。</summary>
        internal static void AimBeam(Attack a, ref Vector3 spawnPoint, ref Vector3 aimDir)
        {
            ItemDrop.ItemData w = _atkWeapon(a);
            if (w == null || w.m_shared == null || w.m_shared.m_name != NameBeam) return;
            Humanoid h = _atkChar(a);
            if (h == null) return;
            int n = Mathf.Max(2, a.m_projectileBursts);
            int k = Mathf.Clamp(_atkBursts(a), 0, n - 1);
            float s0 = YagluthMovesConfig.BeamStart.Value, s1 = YagluthMovesConfig.BeamEnd.Value;
            float dist = Mathf.Lerp(s0, s1, k / (float)(n - 1));
            Vector3 fwd = h.transform.forward;
            fwd.y = 0f;
            fwd = fwd.sqrMagnitude > 0.01f ? fwd.normalized : Vector3.forward;
            Vector3 at = h.transform.position + fwd * dist;
            float feet = h.transform.position.y;
            at.y = feet;
            // 地面の高さ（坂）。ボスの足から大きく外れる面（屋根・崖の上下）は使わない
            if (ZoneSystem.instance != null && ZoneSystem.instance.GetSolidHeight(new Vector3(at.x, feet, at.z), out float gy, 8) && Mathf.Abs(gy - feet) < 8f) at.y = gy;
            at.y += 0.3f;
            Vector3 dir = at - spawnPoint;
            if (dir.sqrMagnitude > 0.01f) aimDir = dir.normalized;
            FirstN.Log("yag_beam_aim", 60, Tag + $"地走り {k + 1}/{n} 発目 → 足元から {N(dist)}m（地面の高さ {N(at.y - feet)}m）");
        }

        /// <summary>検証用: OnlyMove が書いてあれば、ヤグルスはその技しか使わない。</summary>
        internal static bool Allowed(Character ch, ItemDrop.ItemData item)
        {
            string only = YagluthMovesConfig.OnlyMove.Value;
            if (string.IsNullOrEmpty(only) || ch == null || item == null) return true;
            string p = Utils.GetPrefabName(ch.gameObject);
            if (Array.IndexOf(Bosses, p) < 0) return true;
            return string.Equals(BossFights.ItemNameOf(ch as Humanoid, item), only, StringComparison.OrdinalIgnoreCase);
        }

        // ---------------------------------------------------------------- 録画の札（94_SkillRecorder が有効なときだけ）

        private static readonly Dictionary<string, string> VanillaJa = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "GoblinKing_Beam", "光線" },
            { "GoblinKing_Meteors", "隕石の雨" },
            { "GoblinKing_Nova", "炎の衝撃" },
            { "GoblinKing_Taunt", "咆哮" },
        };

        private static void LabelVanilla(ZNetScene scene)
        {
            int n = 0;
            foreach (string boss in Bosses)
            {
                GameObject go = scene.GetPrefab(boss);
                Humanoid hum = go != null ? go.GetComponent<Humanoid>() : null;
                if (hum == null) continue;
                foreach (GameObject g in hum.m_defaultItems ?? new GameObject[0])
                {
                    ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(g);
                    string ja;
                    if (sh == null || g == null || !VanillaJa.TryGetValue(g.name, out ja)) continue;
                    sh.m_name = ja;
                    n++;
                }
            }
            Plugin.Log.LogInfo(Tag + $"録画の道具が有効なので、バニラの技 {n} 本の表示名を和名にした（遊びには出ない）。");
        }

        // ---------------------------------------------------------------- 在庫の書き出し（検証用）

        private static void Dump(ZNetScene scene, string when)
        {
            GameObject go = scene.GetPrefab(Boss);
            Humanoid hum = go != null ? go.GetComponent<Humanoid>() : null;
            if (hum == null) return;
            var sb = new StringBuilder();
            sb.Append(Tag).Append("在庫（").Append(when).Append("） ").Append(Boss)
              .Append($" 歩く{N(hum.m_speed)} 走る{N(hum.m_runSpeed)} 回る{N(hum.m_turnSpeed)} 走りの回り{N(hum.m_runTurnSpeed)}\n");
            var seen = new HashSet<string>();
            foreach (GameObject g in hum.m_defaultItems ?? new GameObject[0])
            {
                Attack a = BossFights.AttackOf(g);
                ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(g);
                if (a == null || sh == null) continue;
                sb.Append($"  {g.name} 名={sh.m_name} anim={a.m_attackAnimation} type={a.m_attackType} range={N(a.m_attackRange)} ray={N(a.m_attackRayWidth)} " +
                          $"angle={N(a.m_attackAngle)} height={N(a.m_attackHeight)} offset={N(a.m_attackOffset)} origin='{a.m_attackOriginJoint}' force={N(a.m_forceMultiplier)} " +
                          $"speedF={N(a.m_speedFactor)} rotF={N(a.m_speedFactorRotation)} proj={(a.m_attackProjectile != null ? a.m_attackProjectile.name : "-")} " +
                          $"n={a.m_projectiles} bursts={a.m_projectileBursts} bi={N(a.m_burstInterval)} vel={N(a.m_projectileVel)}/{N(a.m_projectileVelMin)} acc={N(a.m_projectileAccuracy)}/{N(a.m_projectileAccuracyMin)} " +
                          $"circ={a.m_circularProjectileLaunch} facing={a.m_useCharacterFacing} launch={N(a.m_launchAngle)} spawnTrig={(a.m_spawnOnTrigger != null ? a.m_spawnOnTrigger.name : "-")} " +
                          $"dmg={Val(sh.m_damages)} ai[int={N(sh.m_aiAttackInterval)} range={N(sh.m_aiAttackRange)} min={N(sh.m_aiAttackRangeMin)} maxAng={N(sh.m_aiAttackMaxAngle)} hp={N(sh.m_aiMinHealthPercentage)}-{N(sh.m_aiMaxHealthPercentage)} prio={sh.m_aiPrioritized} target={sh.m_aiTargetType}] " +
                          $"start={Fx(a.m_startEffect)} trig={Fx(a.m_triggerEffect)} sharedTrig={Fx(sh.m_triggerEffect)} sharedStart={Fx(sh.m_startEffect)}\n");
                if (a.m_attackProjectile != null && seen.Add(a.m_attackProjectile.name)) DumpPrefab(sb, a.m_attackProjectile, 0);
                if (a.m_spawnOnTrigger != null && seen.Add(a.m_spawnOnTrigger.name)) DumpPrefab(sb, a.m_spawnOnTrigger, 0);
            }
            Animator an = go.GetComponentInChildren<Animator>(true);
            if (an != null && an.runtimeAnimatorController != null)
            {
                foreach (AnimationClip c in an.runtimeAnimatorController.animationClips)
                {
                    if (c == null) continue;
                    var ev = new List<string>();
                    foreach (AnimationEvent e in c.events) ev.Add(e.functionName + "@" + N(e.time) + (string.IsNullOrEmpty(e.stringParameter) ? "" : "(" + e.stringParameter + ")"));
                    sb.Append($"  clip '{c.name}' len={N(c.length)} loop={c.isLooping} ev=[{string.Join(",", ev.ToArray())}]\n");
                }
            }
            // 体の子に付いている当たり（光線の Aoe など）
            foreach (Aoe aoe in go.GetComponentsInChildren<Aoe>(true))
                sb.Append($"  child Aoe '{aoe.name}' active={aoe.gameObject.activeSelf} dmg={Val(aoe.m_damage)} ttl={N(aoe.m_ttl)} hitInt={N(aoe.m_hitInterval)} triggers={aoe.m_useTriggers}\n");
            MonsterAI mai = go.GetComponent<MonsterAI>();
            if (mai != null)
                sb.Append($"  MonsterAI wakeup={Fx(mai.m_wakeupEffects)} alerted={Fx(mai.m_alertedEffects)} minAttackInterval={N(mai.m_minAttackInterval)}\n");
            Plugin.Log.LogInfo(sb.ToString());
        }

        private static void DumpPrefab(StringBuilder sb, GameObject go, int depth)
        {
            if (go == null || depth > 2) return;
            string pad = new string(' ', 4 + depth * 2);
            sb.Append(pad).Append("prefab ").Append(go.name).Append('\n');
            foreach (Component c in go.GetComponents<Component>())
            {
                if (c == null) continue;
                Type t = c.GetType();
                if (t.Namespace != null && t.Namespace.StartsWith("UnityEngine", StringComparison.Ordinal) && !(c is Collider)) { sb.Append(pad).Append("[").Append(t.Name).Append("]\n"); continue; }
                sb.Append(pad).Append("[").Append(t.Name).Append("] ");
                if (c is SphereCollider sc) sb.Append($"r={N(sc.radius)} trig={sc.isTrigger}");
                else if (c is BoxCollider bc) sb.Append($"size={bc.size} trig={bc.isTrigger}");
                else if (c is CapsuleCollider cc) sb.Append($"r={N(cc.radius)} h={N(cc.height)} trig={cc.isTrigger}");
                else
                {
                    foreach (FieldInfo f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
                    {
                        object v;
                        try { v = f.GetValue(c); } catch { continue; }
                        string s = Val(v);
                        if (s != null) sb.Append(f.Name).Append('=').Append(s).Append(' ');
                    }
                }
                sb.Append('\n');
                if (depth < 2)
                    foreach (FieldInfo f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
                    {
                        var subs = new List<GameObject>();
                        try
                        {
                            if (f.FieldType == typeof(GameObject)) { var g1 = f.GetValue(c) as GameObject; if (g1 != null) subs.Add(g1); }
                            else if (f.FieldType == typeof(GameObject[])) { var ga = f.GetValue(c) as GameObject[]; if (ga != null) foreach (var g2 in ga) if (g2 != null) subs.Add(g2); }
                        }
                        catch { }
                        foreach (GameObject sub in subs)
                            if (sub != go) { sb.Append(pad).Append("  -> ").Append(f.Name).Append(": ").Append(sub.name).Append('\n'); DumpPrefab(sb, sub, depth + 1); }
                    }
            }
            for (int i = 0; i < go.transform.childCount && i < 12; i++)
            {
                Transform ch = go.transform.GetChild(i);
                sb.Append(pad).Append("child ").Append(ch.name).Append($" pos={ch.localPosition} rot={ch.localEulerAngles} scale={ch.localScale}");
                foreach (Collider cc in ch.GetComponentsInChildren<Collider>(true))
                    sb.Append($" [{cc.GetType().Name} {cc.name} bounds={cc.bounds.size} trig={cc.isTrigger}]");
                foreach (Aoe aoe in ch.GetComponentsInChildren<Aoe>(true))
                    sb.Append($" [Aoe {aoe.name} dmg={Val(aoe.m_damage)} r?]");
                sb.Append('\n');
            }
        }

        private static string Val(object v)
        {
            switch (v)
            {
                case null: return null;
                case float f: return N(f);
                case int i: return i.ToString(CultureInfo.InvariantCulture);
                case bool b: return b ? "1" : "0";
                case string s: return s.Length > 0 ? "'" + s + "'" : null;
                case Vector3 p: return $"({N(p.x)},{N(p.y)},{N(p.z)})";
                case Enum e: return e.ToString();
                case GameObject g: return g.name;
                case EffectList el: return Fx(el);
                case HitData.DamageTypes d: return $"刺{N(d.m_pierce)}/火{N(d.m_fire)}/打{N(d.m_blunt)}/斬{N(d.m_slash)}/霊{N(d.m_spirit)}/雷{N(d.m_lightning)}/毒{N(d.m_poison)}/冷{N(d.m_frost)}/破{N(d.m_chop)}";
                default: return null;
            }
        }

        private static string Fx(EffectList el)
        {
            if (el == null || el.m_effectPrefabs == null || el.m_effectPrefabs.Length == 0) return "-";
            var n = new List<string>();
            foreach (var e in el.m_effectPrefabs) if (e != null && e.m_prefab != null) n.Add(e.m_prefab.name);
            return n.Count > 0 ? string.Join("+", n.ToArray()) : "-";
        }

        internal static string N(float f) => f.ToString("0.##", CultureInfo.InvariantCulture);
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_YagluthMoves
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ZNetScene __instance)
        {
            try { YagluthMoves.Build(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(YagluthMoves.Tag + "組み立てで例外: " + e); }
        }
    }

    [HarmonyPatch(typeof(CharacterAnimEvent), nameof(CharacterAnimEvent.CustomFixedUpdate))]
    public static class CharacterAnimEvent_CustomFixedUpdate_YagluthMoves
    {
        private static void Postfix(CharacterAnimEvent __instance)
        {
            try { YagluthMoves.ApplySpeed(__instance); }
            catch (Exception e) { FirstN.Log("yag.speed.err", 3, YagluthMoves.Tag + "速さで例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Attack), "GetProjectileSpawnPoint")]
    public static class Attack_GetProjectileSpawnPoint_YagluthMoves
    {
        private static void Postfix(Attack __instance, ref Vector3 spawnPoint, ref Vector3 aimDir)
        {
            try { YagluthMoves.AimBeam(__instance, ref spawnPoint, ref aimDir); }
            catch (Exception e) { FirstN.Log("yag.beam.err", 3, YagluthMoves.Tag + "地走りの向きで例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.CanUseAttack))]
    public static class BaseAI_CanUseAttack_YagluthMoves
    {
        private static void Postfix(Character ___m_character, ItemDrop.ItemData item, ref bool __result)
        {
            if (!__result) return;
            try { if (!YagluthMoves.Allowed(___m_character, item)) __result = false; }
            catch (Exception e) { FirstN.Log("yag.only.err", 3, YagluthMoves.Tag + "OnlyMove で例外: " + e.Message); }
        }
    }
}
