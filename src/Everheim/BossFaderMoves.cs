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
    /// 230_FaderMoves — フェーダーの単発の技を足す（ボスの技の第2波・`docs/design/boss_motion_wave2.md` §3-4・2026-11-10）。
    ///
    /// 作者の言葉:「連携攻撃の案をいったん捨てて、単純にモーションの種類と完成度を挙げていくのはどう？」
    ///             「咆哮はバニラでボスが出現するときの音でいいよ。既存アセットの流用を目指そう。」
    ///
    /// 作り方（企画 §1 の R1〜R10）:
    ///   - 新しいクリップは焼かない（R10）。バニラの `Fader_animator` が持つクリップと、バニラの飛翔体（裂け目・炎の壁の生成物）を写して使う。
    ///   - 技の間だけアニメの速さを変える（R1・R2・R3・R5）。溜めは当たりの時刻に向けて少しずつ遅く、当たりの後は遅いまま＝長い後隙と余韻。
    ///     速さは持ち主の `Animator.speed` を変えるだけで、`ZSyncAnimation` が ZDO で全員の画面へ配る（逆コンパイルで確かめた）。
    ///     攻撃が終わると `CharacterAnimEvent.CustomFixedUpdate` が 1 に戻すので、後始末は要らない。当たりの一瞬止め（FreezeFrame）の間は触らない。
    ///   - バニラの技（攻撃12種）と、`BossFights.cs` の横っ飛び（`Everheim_Fader_Pounce_*`）には触らない。
    ///   - 連携は作らない（R9）。
    ///
    /// 足す技（和名・役割）:
    ///   ① 大旋回（BigSpin）     … バニラの旋回（`attack_Spin`）を、溜めを深く・回りを重く・半径を広くした近距離の大技。張り付いた相手を払う。後隙が長い。
    ///   ② 走り地割れ（FissureLine）… バニラの地割れ（`attack_Fissure`）の生成物を写し、フェーダーの前から相手の方へ、地割れを0.3秒おきに4本並べる。
    ///      地割れ1本は半径11m・4秒後に噴く（`Fader_Fissure_AOE`）ので、16m 先から7m おきに置くと、ボスに重ならない長い帯になる。
    ///      向きは1本目で決まる＝帯から横へ逃げる技（バニラの地割れは1本ずつ相手の今いる所へ噴き出す＝点で追う技）。
    ///   ③ 炎の檻（FireCage）    … バニラの炎の輪（`attack_WallOfFire`・相手を中心に半径8mの輪）の生成物を写し、輪の中心を自分にする。
    ///      炎1枚は半径4m（`Fader_WallOfFire_AOE`・20秒残る）。半径9m の輪に14枚で、ボスから5〜13m の帯が燃える。
    ///      中途半端な距離にいる相手を焼き、「懐へ入るか、外へ抜けるか」を選ばせる技。
    ///   🔴 ②③のダメージは生成される側の prefab が持っている（`SpawnAbility.Setup` は渡されたダメージを捨てる＝逆コンパイル）。数・置き方・速さだけを変える。
    ///
    /// 検証用（既定は無効）:
    ///   - `DumpInventory` … 起動時に、フェーダーの攻撃の数値・飛翔体の中身・クリップの長さと当たりの時刻をログへ書く（在庫の取り直し）。
    ///   - `OnlyMove`      … 名前を書くと、フェーダーはその技しか使わない（`combat_probe.py --cfg 230_FaderMoves.OnlyMove=…` で当たりを測る）。
    ///   - 録画の道具（94_SkillRecorder）が有効なときだけ、バニラの技の表示名を和名にする（動画の札のため・遊びには出ない）。
    /// </summary>
    internal static class FaderMovesConfig
    {
        public const string Section = "230_FaderMoves";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> BigSpin, FissureLine, FireCage;
        public static ConfigEntry<float> BigSpinDamage, BigSpinRadiusMul, BigSpinInterval, BigSpinWindup, BigSpinRecover;
        public static ConfigEntry<float> LineCount, LineStart, LineStep, LineInterval, LineCooldown, LineWindup, LineRecover;
        public static ConfigEntry<float> CageCount, CageRadius, CageDelay, CageCooldown, CageWindup, CageRecover;
        public static ConfigEntry<float> PounceWindup, PounceRecover;
        public static ConfigEntry<bool> DumpInventory;
        public static ConfigEntry<string> OnlyMove;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true, "true でフェーダーに単発の技（大旋回・走り地割れ・炎の檻）を足す。false で何も足さない（バニラの技と横っ飛びはそのまま）。");

            BigSpin = config.Bind(Section, "BigSpin", true, "① 大旋回を足す。");
            BigSpinDamage = config.Bind(Section, "BigSpinDamage", 180f,
                new ConfigDescription("大旋回の刺突ダメージ（バニラの旋回 140・爪 200）。", new AcceptableValueRange<float>(0f, 600f)));
            BigSpinRadiusMul = config.Bind(Section, "BigSpinRadiusMul", 1.3f,
                new ConfigDescription("大旋回の半径（バニラの旋回の何倍か）。", new AcceptableValueRange<float>(0.5f, 4f)));
            BigSpinInterval = config.Bind(Section, "BigSpinInterval", 20f,
                new ConfigDescription("大旋回を使う間隔（秒）。", new AcceptableValueRange<float>(1f, 300f)));
            BigSpinWindup = config.Bind(Section, "BigSpinWindup", 0.55f,
                new ConfigDescription("大旋回の溜めの終わり（当たりの直前）のアニメの速さ。始まりは 0.9 で、当たりへ向けて少しずつここまで遅くなる。", new AcceptableValueRange<float>(0.1f, 2f)));
            BigSpinRecover = config.Bind(Section, "BigSpinRecover", 0.6f,
                new ConfigDescription("大旋回の当たりの後のアニメの速さ（小さいほど後隙が長い）。", new AcceptableValueRange<float>(0.1f, 2f)));

            FissureLine = config.Bind(Section, "FissureLine", true, "② 走り地割れを足す。");
            LineCount = config.Bind(Section, "LineCount", 4f,
                new ConfigDescription("走り地割れの本数（バニラの地割れは1回で12〜16本）。", new AcceptableValueRange<float>(2f, 20f)));
            LineStart = config.Bind(Section, "LineStart", 16f,
                new ConfigDescription("1本目を出す、フェーダーからの距離（m）。", new AcceptableValueRange<float>(0f, 20f)));
            LineStep = config.Bind(Section, "LineStep", 7f,
                new ConfigDescription("1本ごとに先へ進む距離（m）。届く距離＝LineStart＋LineStep×(本数−1)。", new AcceptableValueRange<float>(0.5f, 10f)));
            LineInterval = config.Bind(Section, "LineInterval", 0.3f,
                new ConfigDescription("1本と1本の間（秒）。小さいほど速く走る。", new AcceptableValueRange<float>(0.02f, 1f)));
            LineCooldown = config.Bind(Section, "LineCooldown", 22f,
                new ConfigDescription("走り地割れを使う間隔（秒）。", new AcceptableValueRange<float>(1f, 300f)));
            LineWindup = config.Bind(Section, "LineWindup", 0.75f,
                new ConfigDescription("走り地割れの溜めの終わりのアニメの速さ。", new AcceptableValueRange<float>(0.1f, 2f)));
            LineRecover = config.Bind(Section, "LineRecover", 0.65f,
                new ConfigDescription("走り地割れの当たりの後のアニメの速さ。", new AcceptableValueRange<float>(0.1f, 2f)));

            FireCage = config.Bind(Section, "FireCage", true, "③ 炎の檻を足す。");
            CageCount = config.Bind(Section, "CageCount", 14f,
                new ConfigDescription("炎の檻の炎の数（バニラの炎の輪は12）。", new AcceptableValueRange<float>(4f, 30f)));
            CageRadius = config.Bind(Section, "CageRadius", 9f,
                new ConfigDescription("炎の檻の半径（m・バニラの炎の輪は相手を中心に8）。", new AcceptableValueRange<float>(3f, 25f)));
            CageDelay = config.Bind(Section, "CageDelay", 0.08f,
                new ConfigDescription("炎を1つずつ置く間（秒・バニラ 0.25）。小さいほど早く閉じる。", new AcceptableValueRange<float>(0f, 1f)));
            CageCooldown = config.Bind(Section, "CageCooldown", 30f,
                new ConfigDescription("炎の檻を使う間隔（秒）。", new AcceptableValueRange<float>(1f, 300f)));
            CageWindup = config.Bind(Section, "CageWindup", 0.6f,
                new ConfigDescription("炎の檻の溜めの終わりのアニメの速さ。", new AcceptableValueRange<float>(0.1f, 2f)));
            CageRecover = config.Bind(Section, "CageRecover", 0.7f,
                new ConfigDescription("炎の檻の当たりの後のアニメの速さ。", new AcceptableValueRange<float>(0.1f, 2f)));

            PounceWindup = config.Bind(Section, "PounceWindup", 0.9f,
                new ConfigDescription("横っ飛び（50_Bosses の FaderPounce）の跳ぶまでのアニメの速さ。", new AcceptableValueRange<float>(0.1f, 2f)));
            PounceRecover = config.Bind(Section, "PounceRecover", 0.6f,
                new ConfigDescription("横っ飛びの当たりの後のアニメの速さ（バニラのクリップのままだと 1＝すぐ構え直す）。0 で触らない。", new AcceptableValueRange<float>(0f, 2f)));

            DumpInventory = config.Bind(Section, "DumpInventory", false,
                "🔴 検証用。起動時にフェーダーの攻撃の数値・飛翔体の中身・クリップの長さと当たりの時刻をログへ書く。");
            OnlyMove = config.Bind(Section, "OnlyMove", "",
                "🔴 検証用。攻撃のアイテム名（例 Everheim_Fader_BigSpin）を書くと、フェーダーはその技しか使わない。空ならふだんどおり。");
        }
    }

    internal static class FaderMoves
    {
        public const string Tag = "[Everheim/フェーダー] ";
        public static readonly string[] Bosses = { "Fader", "Aspect_Fader" };

        public const string NameBigSpin = "大旋回";
        public const string NameLine = "走り地割れ";
        public const string NameCage = "炎の檻";
        public const string NamePounce = "$everheim_fader_pounce";   // BossFights.cs の横っ飛びの表示名の鍵

        /// <summary>技の間の速さ（表示名 → 速さの形）。</summary>
        internal sealed class SpeedProfile
        {
            public string Clip;       // このクリップが流れている間だけ、時刻で速さを決める
            public float Start = 0.9f, Windup, Recover;
            public float HitTime = -1f; // クリップの中の最初の当たりの時刻（秒）。起動時にクリップのイベントから取る
        }

        internal static readonly Dictionary<string, SpeedProfile> Speeds = new Dictionary<string, SpeedProfile>();

        private static bool _built;

        public static void Build(ZNetScene scene)
        {
            if (scene == null) return;
            if (FaderMovesConfig.DumpInventory.Value) Dump(scene, "組み立て前");
            if (!FaderMovesConfig.Enabled.Value || _built) return;
            _built = true;

            var made = new List<string>();
            foreach (string boss in Bosses)
            {
                GameObject go = scene.GetPrefab(boss);
                Humanoid hum = go != null ? go.GetComponent<Humanoid>() : null;
                if (hum == null) { Plugin.Log.LogWarning(Tag + boss + " が見つからない。"); continue; }
                Animator an = go.GetComponentInChildren<Animator>(true);

                if (FaderMovesConfig.BigSpin.Value && MakeBigSpin(hum, boss, an)) made.Add(boss + ":" + NameBigSpin);
                if (FaderMovesConfig.FissureLine.Value && MakeLine(hum, boss, an)) made.Add(boss + ":" + NameLine);
                if (FaderMovesConfig.FireCage.Value && MakeCage(hum, boss, an)) made.Add(boss + ":" + NameCage);
            }

            // ④ 横っ飛び（BossFights.cs が足した技・中身は触らない）: 当たりの後をゆっくりにして後隙を取る（R2・R3）
            if (FaderMovesConfig.PounceRecover.Value > 0f)
            {
                GameObject fader = scene.GetPrefab("Fader");
                Animator fan = fader != null ? fader.GetComponentInChildren<Animator>(true) : null;
                AddSpeed(NamePounce, fan, "Jump Left|Jump Right", FaderMovesConfig.PounceWindup.Value, FaderMovesConfig.PounceRecover.Value);
                Speeds[NamePounce].Start = FaderMovesConfig.PounceWindup.Value;
                made.Add("横っ飛びの後隙");
            }

            if (SkillRecorderConfig.Enabled != null && SkillRecorderConfig.Enabled.Value) LabelVanilla(scene);

            Plugin.Log.LogInfo(Tag + "組み立てた: " + (made.Count > 0 ? string.Join(" / ", made.ToArray()) : "なし") +
                               $"（速さの形 {Speeds.Count} 件・OnlyMove={(FaderMovesConfig.OnlyMove.Value.Length > 0 ? FaderMovesConfig.OnlyMove.Value : "-")}）");
            if (FaderMovesConfig.DumpInventory.Value) Dump(scene, "組み立て後");
        }

        // ---------------------------------------------------------------- 技を作る

        /// <summary>攻撃一式から、動きの名前で土台を1つ探す（Aspect_ 版はアイテム名が違うため名前では探さない）。</summary>
        private static GameObject FindByAnim(Humanoid hum, string anim, string nameHint = null)
        {
            GameObject first = null;
            foreach (GameObject g in hum.m_defaultItems ?? new GameObject[0])
            {
                Attack a = BossFights.AttackOf(g);
                if (a == null || a.m_attackAnimation != anim || g.name.StartsWith("Everheim_", StringComparison.Ordinal)) continue;
                if (nameHint != null && g.name.IndexOf(nameHint, StringComparison.OrdinalIgnoreCase) >= 0) return g;
                if (first == null) first = g;
            }
            return first;
        }

        private static GameObject CloneFrom(Humanoid hum, string boss, string anim, string suffix, string jaName, string avoidHint = null)
        {
            string newName = "Everheim_" + boss + "_" + suffix;
            if (BossFights.FindItem(hum, newName) != null) return null;
            GameObject src = null;
            foreach (GameObject g in hum.m_defaultItems ?? new GameObject[0])
            {
                Attack a = BossFights.AttackOf(g);
                if (a == null || a.m_attackAnimation != anim || g.name.StartsWith("Everheim_", StringComparison.Ordinal)) continue;
                // 「激化（Intense）」の版ではなく、ふだんの版を土台にする
                if (avoidHint != null && g.name.IndexOf(avoidHint, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                src = g; break;
            }
            if (src == null) { Plugin.Log.LogWarning(Tag + boss + $" に anim='{anim}' の攻撃が無いので {jaName} を作れない。"); return null; }
            GameObject clone = BossFights.Clone(src, newName);
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(clone);
            if (sh == null) return null;
            sh.m_name = jaName;   // 🔴 `$` の無い名前は Localize がそのまま返す＝訳語の表に足さなくても日本語で出る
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
            Speeds[jaName] = new SpeedProfile { Clip = clip, Windup = windup, Recover = recover, HitTime = HitTimeOf(an, clip.Split('|')[0]) };
        }

        private static bool MakeBigSpin(Humanoid hum, string boss, Animator an)
        {
            GameObject clone = CloneFrom(hum, boss, "attack_Spin", "BigSpin", NameBigSpin);
            if (clone == null) return false;
            Attack atk = BossFights.AttackOf(clone);
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(clone);
            float baseR = atk.m_attackRayWidth;
            atk.m_attackRayWidth = baseR * FaderMovesConfig.BigSpinRadiusMul.Value;
            atk.m_forceMultiplier = 1.5f;   // 2 だと的が約12m 飛んだ（2026-11-10 combat_probe）
            atk.m_speedFactor = 0f;          // 回っている間は滑らない（R4）
            var d = new HitData.DamageTypes { m_pierce = FaderMovesConfig.BigSpinDamage.Value };
            sh.m_damages = d;
            sh.m_aiAttackInterval = FaderMovesConfig.BigSpinInterval.Value;
            sh.m_aiPrioritized = false;
            sh.m_aiMaxHealthPercentage = 1f;
            sh.m_aiMinHealthPercentage = 0f;
            AddSpeed(NameBigSpin, an, "Attack Spin", FaderMovesConfig.BigSpinWindup.Value, FaderMovesConfig.BigSpinRecover.Value);
            Finish(hum, clone);
            Plugin.Log.LogInfo(Tag + $"{boss} に{NameBigSpin}を足した: 刺{ServerConfig.Num(d.m_pierce)} 半径 {ServerConfig.Num(baseR)}→{ServerConfig.Num(atk.m_attackRayWidth)}m " +
                               $"射程(AI) {ServerConfig.Num(sh.m_aiAttackRange)}m 間隔 {ServerConfig.Num(sh.m_aiAttackInterval)}s 当たりの時刻 {ServerConfig.Num(Speeds[NameBigSpin].HitTime)}s");
            return true;
        }

        /// <summary>生成物（SpawnAbility を持つ飛翔体）を写して、写しの SpawnAbility を返す。🔴 共有の prefab は書き換えない。</summary>
        private static SpawnAbility CloneSpawner(Attack atk, string newName)
        {
            if (atk.m_attackProjectile == null) return null;
            GameObject proj = BossFights.Clone(atk.m_attackProjectile, newName);
            SpawnAbility sa = proj.GetComponent<SpawnAbility>();
            if (sa == null) return null;
            atk.m_attackProjectile = proj;
            return sa;
        }

        private static bool MakeLine(Humanoid hum, string boss, Animator an)
        {
            GameObject clone = CloneFrom(hum, boss, "attack_Fissure", "FissureLine", NameLine, "Intense");
            if (clone == null) return false;
            Attack atk = BossFights.AttackOf(clone);
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(clone);
            SpawnAbility sa = CloneSpawner(atk, "Everheim_" + boss + "_FissureLine_Spawn");
            if (sa == null) { Plugin.Log.LogWarning(Tag + boss + $" の地割れの生成物に SpawnAbility が無いので{NameLine}を作れない。"); return false; }
            int n = Mathf.RoundToInt(FaderMovesConfig.LineCount.Value);
            // 1回の発射で、置いた所に1本だけ出す（相手の位置は見ない）
            sa.m_targetType = SpawnAbility.TargetType.Position;
            sa.m_spawnAtTarget = false;
            sa.m_minToSpawn = 1;
            sa.m_maxToSpawn = 2;          // Random.Range(int, int) は上が入らない＝1本
            sa.m_spawnRadius = 0f;
            sa.m_spawnDelay = 0f;
            sa.m_initialSpawnDelay = 0f;
            atk.m_projectileBursts = n;
            atk.m_burstInterval = FaderMovesConfig.LineInterval.Value;
            atk.m_speedFactor = 0f;
            atk.m_speedFactorRotation = 0.5f;   // 溜めの間は相手へ向き直る。向きは1本目で決まる（LineAim）
            sh.m_aiAttackInterval = FaderMovesConfig.LineCooldown.Value;
            sh.m_aiAttackRange = FaderMovesConfig.LineStart.Value + FaderMovesConfig.LineStep.Value * (n - 1);
            sh.m_aiAttackRangeMin = 8f;   // 地割れ1本は半径11m・4秒後に噴く（Fader_Fissure_AOE）。近すぎる相手には使わない
            sh.m_aiAttackMaxAngle = 30f;
            sh.m_aiPrioritized = false;
            sh.m_aiMaxHealthPercentage = 1f;
            sh.m_aiMinHealthPercentage = 0f;
            AddSpeed(NameLine, an, "Attack Fissure", FaderMovesConfig.LineWindup.Value, FaderMovesConfig.LineRecover.Value);
            Finish(hum, clone);
            Plugin.Log.LogInfo(Tag + $"{boss} に{NameLine}を足した: {n}本を {ServerConfig.Num(FaderMovesConfig.LineStart.Value)}m から {ServerConfig.Num(FaderMovesConfig.LineStep.Value)}m おきに " +
                               $"{ServerConfig.Num(atk.m_burstInterval)}s ごと（ダメージは生成物 {Spawned(sa)} の持ち値）射程(AI) {ServerConfig.Num(sh.m_aiAttackRangeMin)}〜{ServerConfig.Num(sh.m_aiAttackRange)}m 間隔 {ServerConfig.Num(sh.m_aiAttackInterval)}s");
            return true;
        }

        private static bool MakeCage(Humanoid hum, string boss, Animator an)
        {
            GameObject clone = CloneFrom(hum, boss, "attack_WallOfFire", "FireCage", NameCage);
            if (clone == null) return false;
            Attack atk = BossFights.AttackOf(clone);
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(clone);
            SpawnAbility sa = CloneSpawner(atk, "Everheim_" + boss + "_FireCage_Spawn");
            if (sa == null) { Plugin.Log.LogWarning(Tag + boss + $" の炎の輪の生成物に SpawnAbility が無いので{NameCage}を作れない。"); return false; }
            int n = Mathf.RoundToInt(FaderMovesConfig.CageCount.Value);
            atk.m_attackRange = 0f;            // 生成物を自分の足元に置く
            atk.m_speedFactor = 0f;
            sa.m_spawnAtTarget = false;        // 🔴 輪の中心を相手ではなく自分にする（相手探しは残す＝40m 以内に敵がいないと出ない）
            sa.m_circleSpawn = true;
            sa.m_spawnRadius = FaderMovesConfig.CageRadius.Value;
            sa.m_minToSpawn = n;
            sa.m_maxToSpawn = n + 1;
            sa.m_spawnDelay = FaderMovesConfig.CageDelay.Value;
            sh.m_aiAttackInterval = FaderMovesConfig.CageCooldown.Value;
            sh.m_aiAttackRange = FaderMovesConfig.CageRadius.Value + 3f;   // 炎1枚は半径4m（Fader_WallOfFire_AOE）。半径±4m の帯が燃える。帯の中に相手がいるときだけ使う
            sh.m_aiAttackRangeMin = Mathf.Max(0f, FaderMovesConfig.CageRadius.Value - 4f);   // 懐（燃えない内側）にいる相手には使わない
            sh.m_aiAttackMaxAngle = 180f;
            sh.m_aiPrioritized = false;
            sh.m_aiMaxHealthPercentage = 1f;
            sh.m_aiMinHealthPercentage = 0f;
            AddSpeed(NameCage, an, "Attack Wall of Fire", FaderMovesConfig.CageWindup.Value, FaderMovesConfig.CageRecover.Value);
            Finish(hum, clone);
            Plugin.Log.LogInfo(Tag + $"{boss} に{NameCage}を足した: 自分を中心に半径 {ServerConfig.Num(sa.m_spawnRadius)}m の輪に {n} 枚（{ServerConfig.Num(sa.m_spawnDelay)}s ごと・ダメージは生成物 {Spawned(sa)} の持ち値）" +
                               $" 射程(AI) {ServerConfig.Num(sh.m_aiAttackRange)}m 間隔 {ServerConfig.Num(sh.m_aiAttackInterval)}s");
            return true;
        }

        private static string Spawned(SpawnAbility sa)
        {
            if (sa == null || sa.m_spawnPrefab == null) return "-";
            var n = new List<string>();
            foreach (GameObject g in sa.m_spawnPrefab) if (g != null) n.Add(g.name);
            return string.Join("+", n.ToArray());
        }

        // ---------------------------------------------------------------- 録画の札（94_SkillRecorder が有効なときだけ）

        private static readonly Dictionary<string, string> VanillaJa = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Fader_Fissure", "地割れ" },
            { "Fader_Fissure_Intense", "地割れ（激化）" },
            { "Fader_Bite", "噛みつき" },
            { "Fader_Claw_Left", "左の爪" },
            { "Fader_Claw_Right", "右の爪" },
            { "Fader_Spin", "旋回" },
            { "Fader_Flamebreath", "炎の息" },
            { "Fader_Meteors", "隕石の雨" },
            { "Fader_Meteors_Intense", "隕石の雨（激化）" },
            { "Fader_Roar", "呼び火の咆哮" },
            { "Fader_Roar_Intense", "呼び火の咆哮（激化）" },
            { "Fader_WallOfFire", "炎の輪" },
            { "Everheim_Fader_Pounce_jump_left", "横っ飛び（左）" },
            { "Everheim_Fader_Pounce_jump_right", "横っ飛び（右）" },
        };

        private static void LabelVanilla(ZNetScene scene)
        {
            GameObject go = scene.GetPrefab("Fader");
            Humanoid hum = go != null ? go.GetComponent<Humanoid>() : null;
            if (hum == null) return;
            int n = 0;
            foreach (GameObject g in hum.m_defaultItems ?? new GameObject[0])
            {
                string ja;
                ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(g);
                if (sh == null || !VanillaJa.TryGetValue(g.name, out ja)) continue;
                SpeedProfile sp;
                if (Speeds.TryGetValue(sh.m_name, out sp)) Speeds[ja] = sp;   // 横っ飛びは名前を変えても速さの形を引き継ぐ
                sh.m_name = ja;
                // 地割れ（体力85%以下）・呼び火の咆哮（55%以下）などは、満タンのボスでは始まらない。録画のときだけ体力の条件を外す
                sh.m_aiMinHealthPercentage = 0f;
                sh.m_aiMaxHealthPercentage = 1f;
                n++;
            }
            Plugin.Log.LogInfo(Tag + $"録画の道具が有効なので、バニラの技 {n} 本の表示名を和名にし、体力の条件を外した（遊びには出ない）。");
        }

        // ---------------------------------------------------------------- 在庫の書き出し（検証用）

        private static void Dump(ZNetScene scene, string when)
        {
            foreach (string boss in Bosses)
            {
                GameObject go = scene.GetPrefab(boss);
                Humanoid hum = go != null ? go.GetComponent<Humanoid>() : null;
                if (hum == null) continue;
                var sb = new StringBuilder();
                sb.Append(Tag).Append("在庫（").Append(when).Append("） ").Append(boss)
                  .Append($" 歩く{ServerConfig.Num(hum.m_speed)} 走る{ServerConfig.Num(hum.m_runSpeed)} 回る{ServerConfig.Num(hum.m_turnSpeed)}\n");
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
                              $"ai[int={N(sh.m_aiAttackInterval)} range={N(sh.m_aiAttackRange)} min={N(sh.m_aiAttackRangeMin)} maxAng={N(sh.m_aiAttackMaxAngle)} hp={N(sh.m_aiMinHealthPercentage)}-{N(sh.m_aiMaxHealthPercentage)} prio={sh.m_aiPrioritized} target={sh.m_aiTargetType}] " +
                              $"start={Fx(a.m_startEffect)} trig={Fx(a.m_triggerEffect)} sharedTrig={Fx(sh.m_triggerEffect)} sharedStart={Fx(sh.m_startEffect)}\n");
                    if (a.m_attackProjectile != null && seen.Add(a.m_attackProjectile.name)) DumpPrefab(sb, a.m_attackProjectile, 0);
                }
                Animator an = go.GetComponentInChildren<Animator>(true);
                if (an != null && an.runtimeAnimatorController != null)
                {
                    foreach (AnimationClip c in an.runtimeAnimatorController.animationClips)
                    {
                        if (c == null) continue;
                        var ev = new List<string>();
                        foreach (AnimationEvent e in c.events) ev.Add(e.functionName + "@" + N(e.time));
                        sb.Append($"  clip '{c.name}' len={N(c.length)} loop={c.isLooping} ev=[{string.Join(",", ev.ToArray())}]\n");
                    }
                }
                MonsterAI mai = go.GetComponent<MonsterAI>();
                if (mai != null)
                    sb.Append($"  MonsterAI wakeup={Fx(mai.m_wakeupEffects)} alerted={Fx(mai.m_alertedEffects)} minAttackInterval={N(mai.m_minAttackInterval)}\n");
                Plugin.Log.LogInfo(sb.ToString());
            }
        }

        private static void DumpPrefab(StringBuilder sb, GameObject go, int depth)
        {
            if (go == null || depth > 2) return;
            string pad = new string(' ', 4 + depth * 2);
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
                // 生成物が生成する先の prefab も1段だけたどる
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
                case HitData.DamageTypes d: return $"刺{N(d.m_pierce)}/火{N(d.m_fire)}/打{N(d.m_blunt)}/斬{N(d.m_slash)}/霊{N(d.m_spirit)}";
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

        private static string N(float f) => f.ToString("0.##", CultureInfo.InvariantCulture);

        // ---------------------------------------------------------------- 技の間の速さ

        private static readonly AccessTools.FieldRef<CharacterAnimEvent, Character> _evChar = AccessTools.FieldRefAccess<CharacterAnimEvent, Character>("m_character");
        private static readonly AccessTools.FieldRef<CharacterAnimEvent, Animator> _evAnim = AccessTools.FieldRefAccess<CharacterAnimEvent, Animator>("m_animator");
        private static readonly AccessTools.FieldRef<CharacterAnimEvent, ZNetView> _evView = AccessTools.FieldRefAccess<CharacterAnimEvent, ZNetView>("m_nview");
        private static readonly AccessTools.FieldRef<Humanoid, Attack> _curAttack = AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");
        internal static readonly AccessTools.FieldRef<Attack, ItemDrop.ItemData> AttackWeapon = AccessTools.FieldRefAccess<Attack, ItemDrop.ItemData>("m_weapon");
        internal static readonly AccessTools.FieldRef<Attack, Humanoid> AttackChar = AccessTools.FieldRefAccess<Attack, Humanoid>("m_character");
        internal static readonly AccessTools.FieldRef<Attack, int> AttackBurstsFired = AccessTools.FieldRefAccess<Attack, int>("m_projectileBurstsFired");

        internal static void ApplySpeed(CharacterAnimEvent ev)
        {
            if (Speeds.Count == 0) return;
            Humanoid h = _evChar(ev) as Humanoid;
            if (h == null || !h.InAttack()) return;
            ZNetView nv = _evView(ev);
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            Attack a = _curAttack(h);
            ItemDrop.ItemData w = a != null ? AttackWeapon(a) : null;
            SpeedProfile p;
            if (w == null || w.m_shared == null || !Speeds.TryGetValue(w.m_shared.m_name, out p)) return;
            Animator an = _evAnim(ev);
            if (an == null || an.speed < 0.01f) return;   // 当たりの一瞬止め（FreezeFrame）の間は触らない

            float speed = p.Start;
            AnimatorClipInfo[] ci = an.GetCurrentAnimatorClipInfo(0);
            if (ci.Length > 0 && ci[0].clip != null && ("|" + p.Clip + "|").Contains("|" + ci[0].clip.name + "|"))
            {
                float t = an.GetCurrentAnimatorStateInfo(0).normalizedTime * ci[0].clip.length;
                float hit = p.HitTime > 0f ? p.HitTime : ci[0].clip.length * 0.5f;
                speed = t < hit ? Mathf.Lerp(p.Start, p.Windup, Mathf.Clamp01(t / hit)) : p.Recover;
            }
            if (!Mathf.Approximately(an.speed, speed)) an.speed = speed;
        }

        private static readonly Dictionary<Attack, Vector3> _lineDir = new Dictionary<Attack, Vector3>();

        /// <summary>走り地割れ: k 本目の生成物を、1本目で決めた向きに LineStart＋LineStep×k の所へ置く。</summary>
        internal static void AimLine(Attack a, ref Vector3 spawnPoint, ref Vector3 aimDir)
        {
            ItemDrop.ItemData w = AttackWeapon(a);
            if (w == null || w.m_shared == null || w.m_shared.m_name != NameLine) return;
            Humanoid h = AttackChar(a);
            if (h == null) return;
            int k = AttackBurstsFired(a);
            Vector3 dir;
            if (k == 0 || !_lineDir.TryGetValue(a, out dir))
            {
                dir = h.transform.forward;
                BaseAI ai = h.GetBaseAI();
                Character t = ai != null ? ai.GetTargetCreature() : null;
                if (t != null) dir = t.transform.position - h.transform.position;
                dir.y = 0f;
                dir = dir.sqrMagnitude > 0.01f ? dir.normalized : h.transform.forward;
                if (_lineDir.Count > 32) _lineDir.Clear();
                _lineDir[a] = dir;
            }
            spawnPoint = h.transform.position + Vector3.up * 2f + dir * (FaderMovesConfig.LineStart.Value + FaderMovesConfig.LineStep.Value * k);
            aimDir = dir;
            if (k >= a.m_projectileBursts - 1) _lineDir.Remove(a);
        }

        /// <summary>検証用: OnlyMove が書いてあれば、フェーダーはその技しか使わない。</summary>
        internal static bool Allowed(Character ch, ItemDrop.ItemData item)
        {
            string only = FaderMovesConfig.OnlyMove.Value;
            if (string.IsNullOrEmpty(only) || ch == null || item == null) return true;
            string p = Utils.GetPrefabName(ch.gameObject);
            if (p != "Fader" && p != "Aspect_Fader") return true;
            return string.Equals(BossFights.ItemNameOf(ch as Humanoid, item), only, StringComparison.OrdinalIgnoreCase);
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_FaderMoves
    {
        // BossFights（横っ飛び）より後に走らせる
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ZNetScene __instance)
        {
            try { FaderMoves.Build(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(FaderMoves.Tag + "組み立てで例外: " + e); }
        }
    }

    [HarmonyPatch(typeof(CharacterAnimEvent), nameof(CharacterAnimEvent.CustomFixedUpdate))]
    public static class CharacterAnimEvent_CustomFixedUpdate_FaderMoves
    {
        private static void Postfix(CharacterAnimEvent __instance)
        {
            try { FaderMoves.ApplySpeed(__instance); }
            catch (Exception e) { FirstN.Log("fader.speed.err", 3, FaderMoves.Tag + "速さで例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Attack), "GetProjectileSpawnPoint")]
    public static class Attack_GetProjectileSpawnPoint_FaderMoves
    {
        private static void Postfix(Attack __instance, ref Vector3 spawnPoint, ref Vector3 aimDir)
        {
            try { FaderMoves.AimLine(__instance, ref spawnPoint, ref aimDir); }
            catch (Exception e) { FirstN.Log("fader.line.err", 3, FaderMoves.Tag + "走り地割れの置き場所で例外: " + e.Message); }
        }
    }

    /// <summary>🔴 検証用（OnlyMove か録画の道具が有効なときだけ）: フェーダーの生成物（地割れ・炎の輪の Aoe）が誰に当たったかを書く。
    /// 生成物は持ち主を持たない（SpawnAbility は Aoe の Setup を呼ばない）ので、94_CombatProbe の当たりの記録（攻撃者がボスのときだけ）には載らない。</summary>
    [HarmonyPatch(typeof(Aoe), "OnHit")]
    public static class Aoe_OnHit_FaderMoves
    {
        private static void Postfix(Aoe __instance, Collider collider, bool __result)
        {
            try
            {
                bool rec = SkillRecorderConfig.Enabled != null && SkillRecorderConfig.Enabled.Value;
                if (!__result || (string.IsNullOrEmpty(FaderMovesConfig.OnlyMove.Value) && !rec) || __instance == null) return;
                string n = __instance.name;
                if (n.IndexOf("Fader_", StringComparison.OrdinalIgnoreCase) < 0) return;
                GameObject go = Projectile.FindHitObject(collider);
                Character c = go != null ? go.GetComponent<Character>() : null;
                if (c == null) return;
                float ground;
                ZoneSystem.instance.GetSolidHeight(c.transform.position, out ground, 2);
                FirstN.Log("fader.aoehit." + n + "." + Utils.GetPrefabName(c.gameObject), 12, FaderMoves.Tag + $"生成物の当たり 技={(rec ? "録画" : FaderMovesConfig.OnlyMove.Value)} 生成物={n} 当たりの数え方={(__instance.m_useTriggers ? "触れた側の持ち主" : "生成物の持ち主")} 相手={Utils.GetPrefabName(c.gameObject)} " +
                    $"相手の高さ={(c.transform.position.y - ground).ToString("0.00", CultureInfo.InvariantCulture)} 相手の体力={c.GetHealth().ToString("0", CultureInfo.InvariantCulture)} " +
                    $"生成物からの水平={Vector3.ProjectOnPlane(c.transform.position - __instance.transform.position, Vector3.up).magnitude.ToString("0.00", CultureInfo.InvariantCulture)}");
            }
            catch (Exception e) { FirstN.Log("fader.aoehit.err", 3, FaderMoves.Tag + "生成物の当たりの記録で例外: " + e.Message); }
        }
    }

    /// <summary>🔴 検証用（OnlyMove のときだけ）: 持ち主の無い当たり（生成物）で、フェーダーと的が実際に受けたダメージを書く。</summary>
    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    public static class Character_RPC_Damage_FaderMoves
    {
        private static void Postfix(Character __instance, HitData hit)
        {
            try
            {
                if (string.IsNullOrEmpty(FaderMovesConfig.OnlyMove.Value) || __instance == null || hit == null || hit.GetAttacker() != null) return;
                string p = Utils.GetPrefabName(__instance.gameObject);
                if (p != "Fader" && p != "Skeleton") return;
                FirstN.Log("fader.dmg." + p, 30, FaderMoves.Tag + $"持ち主の無い当たりのダメージ 技={FaderMovesConfig.OnlyMove.Value} 受けた={p} ダメージ={hit.GetTotalDamage().ToString("0.0", CultureInfo.InvariantCulture)} 押し出し={hit.m_pushForce.ToString("0.0", CultureInfo.InvariantCulture)}");
            }
            catch (Exception e) { FirstN.Log("fader.dmg.err", 3, FaderMoves.Tag + "ダメージの記録で例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.CanUseAttack))]
    public static class BaseAI_CanUseAttack_FaderMoves
    {
        private static void Postfix(Character ___m_character, ItemDrop.ItemData item, ref bool __result)
        {
            if (!__result) return;
            try { if (!FaderMoves.Allowed(___m_character, item)) __result = false; }
            catch (Exception e) { FirstN.Log("fader.only.err", 3, FaderMoves.Tag + "OnlyMove で例外: " + e.Message); }
        }
    }
}
