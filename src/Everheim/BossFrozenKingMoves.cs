using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔵 **氷の王（極北のボス）に単発の技を足す**（ボスの技の第2波・2026-11-10・企画 `docs/design/boss_motion_wave2.md` §3-5）。
    ///
    /// 在庫（`docs/research/frozenking_motion_inventory.md`・2026-11-10 に `49_BossProbe` で実測）:
    ///   氷の王は3つの prefab に分かれている。第1形態 `FrozenKing`（攻撃7種）・第2形態 `FrozenKing_p2`（攻撃0種・化身7体の段）・
    ///   第3形態 `FrozenKing_p3`（攻撃8種）。第1と第3は同じ骨組み・同じクリップ29本を持つ。
    ///   🔴 どちらの形態も使っていないのに当たりの合図（Hit）を持つクリップが2本ある:
    ///      `Attack Sweep L`（トリガー `attack_chain_sweepL`・Hit@2.01）と `Attack Sweep R`（`attack_chain_sweepR`・Hit@2.01）。
    ///   第1形態は遠くの相手に届く技を1つも持たない（全部 10m 以内の近接と、足元の回転）。
    ///
    /// 足す技（推奨で決めた・作者未決裁）:
    ///   1. 鎖の大薙ぎ（左）・（右） … 眠っていた片手の薙ぎを起こす。第1形態と第3形態の両方。
    ///      溜めが長く（当たりまで約2秒）、振り切った後に約1秒の余韻がある＝読めて、振り終わりを叩ける大振り。
    ///      今の「二度薙ぎ」（当たり 0.89秒と 2.03秒の速い2連）とは、速さと片側だけに来る点で役割が違う。
    ///   2. 霜の衝撃 … 第1形態だけ。「氷柱の雨」の構え（両腕を掲げて光をため、当たり 3.35秒で地面を殴る）を使い、
    ///      殴った瞬間に周りの円（半径10m）へ霜と打撃。溜めが長い＝円の外へ逃げる技。第3形態では同じ構えが大技「氷柱の雨」なので、
    ///      第1形態で「この構え＝離れろ」を覚えさせる前ぶれにもなる。第3形態には足さない（同じ構えから2つの技が出ると読めない）。
    ///      （初めは同じ構えで氷の弾を投げる「氷礫の投げ」にしたが、地面を殴る動きと合わず、当たりもしなかったので作り替えた）
    ///
    /// 🔴 第2形態（化身の段）の仕組みには触らない。連携（Combo.cs）にも入れない（R9）。
    /// 🔴 動きの速さはバニラのまま（R1: 速さの基準はバニラのその動き）。新しいアニメーションは作らない（R10）。
    /// </summary>
    internal static class FrozenKingMovesConfig
    {
        public const string Section = "240_FrozenKingMoves";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> Sweep;
        public static ConfigEntry<float> SweepBlunt;
        public static ConfigEntry<float> SweepBluntP3;
        public static ConfigEntry<float> SweepFireP3;
        public static ConfigEntry<float> SweepRange;
        public static ConfigEntry<float> SweepAngle;
        public static ConfigEntry<float> SweepInterval;
        public static ConfigEntry<bool> Burst;
        public static ConfigEntry<float> BurstRadius;
        public static ConfigEntry<float> BurstBlunt;
        public static ConfigEntry<float> BurstFrost;
        public static ConfigEntry<float> BurstInterval;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "氷の王に単発の技を足す（鎖の大薙ぎ・霜の衝撃）。false でバニラのまま。");
            Sweep = config.Bind(Section, "Sweep", true,
                "鎖の大薙ぎ（左）・（右）を第1形態と第3形態に足す。どちらの形態も使っていなかった片手の薙ぎ（Attack Sweep L/R）を起こす。");
            SweepBlunt = config.Bind(Section, "SweepBlunt", 180f,
                new ConfigDescription("第1形態の鎖の大薙ぎの打撃。参考: 二度薙ぎ 打150・鎖の叩きつけ 打160（バニラ）。溜めが長い分、少し重くした。",
                    new AcceptableValueRange<float>(0f, 600f)));
            SweepBluntP3 = config.Bind(Section, "SweepBluntP3", 150f,
                new ConfigDescription("第3形態の鎖の大薙ぎの打撃。参考: 第3形態の二度叩きつけ 打120＋火50（バニラ）。",
                    new AcceptableValueRange<float>(0f, 600f)));
            SweepFireP3 = config.Bind(Section, "SweepFireP3", 50f,
                new ConfigDescription("第3形態の鎖の大薙ぎの火（第3形態のバニラの技は火を足している）。",
                    new AcceptableValueRange<float>(0f, 600f)));
            SweepRange = config.Bind(Section, "SweepRange", 9f,
                new ConfigDescription("鎖の大薙ぎの届く距離（m）。参考: 二度薙ぎ 10m。", new AcceptableValueRange<float>(2f, 20f)));
            SweepAngle = config.Bind(Section, "SweepAngle", 120f,
                new ConfigDescription("鎖の大薙ぎの扇の角度。参考: 二度薙ぎ 90°。片側から大きく回すので広め。", new AcceptableValueRange<float>(10f, 180f)));
            SweepInterval = config.Bind(Section, "SweepInterval", 10f,
                new ConfigDescription("鎖の大薙ぎの間隔（秒・左右それぞれ）。", new AcceptableValueRange<float>(1f, 120f)));

            Burst = config.Bind(Section, "Burst", true,
                "霜の衝撃を第1形態に足す（氷柱の雨の構え＝両腕を掲げて光をため、地面を殴る。殴った瞬間に周りの円へ霜と打撃）。");
            BurstRadius = config.Bind(Section, "BurstRadius", 10f,
                new ConfigDescription("霜の衝撃の円の半径（m）。参考: 二度薙ぎの届く距離 10m。溜めが約3秒あるので、走って円の外へ出られる大きさ。",
                    new AcceptableValueRange<float>(2f, 20f)));
            BurstBlunt = config.Bind(Section, "BurstBlunt", 80f,
                new ConfigDescription("霜の衝撃の打撃。参考: 鎖の旋回 打150（バニラ）。", new AcceptableValueRange<float>(0f, 600f)));
            BurstFrost = config.Bind(Section, "BurstFrost", 120f,
                new ConfigDescription("霜の衝撃の氷（凍えが付く）。氷の王の大半の相手は氷の耐性を用意してくる前提。", new AcceptableValueRange<float>(0f, 600f)));
            BurstInterval = config.Bind(Section, "BurstInterval", 18f,
                new ConfigDescription("霜の衝撃の間隔（秒）。", new AcceptableValueRange<float>(1f, 120f)));

            ServerConfig.Register("fkmOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("fkmSweep", () => Sweep.Value ? "1" : "0");
            ServerConfig.Register("fkmSwB", () => ServerConfig.Num(SweepBlunt.Value));
            ServerConfig.Register("fkmSwB3", () => ServerConfig.Num(SweepBluntP3.Value));
            ServerConfig.Register("fkmSwF3", () => ServerConfig.Num(SweepFireP3.Value));
            ServerConfig.Register("fkmSwR", () => ServerConfig.Num(SweepRange.Value));
            ServerConfig.Register("fkmSwA", () => ServerConfig.Num(SweepAngle.Value));
            ServerConfig.Register("fkmSwI", () => ServerConfig.Num(SweepInterval.Value));
            ServerConfig.Register("fkmBurst", () => Burst.Value ? "1" : "0");
            ServerConfig.Register("fkmBuR", () => ServerConfig.Num(BurstRadius.Value));
            ServerConfig.Register("fkmBuB", () => ServerConfig.Num(BurstBlunt.Value));
            ServerConfig.Register("fkmBuF", () => ServerConfig.Num(BurstFrost.Value));
            ServerConfig.Register("fkmBuI", () => ServerConfig.Num(BurstInterval.Value));
        }
    }

    internal static class FrozenKingMoves
    {
        public const string Tag = "[Everheim/氷の王] ";

        public const string SweepL = "Everheim_FrozenKing_sweepL";
        public const string SweepR = "Everheim_FrozenKing_sweepR";
        public const string SweepL3 = "Everheim_FrozenKing_p3_sweepL";
        public const string SweepR3 = "Everheim_FrozenKing_p3_sweepR";
        public const string FrostBurst = "Everheim_FrozenKing_frostburst";

        /// <summary>技の和名（翻訳の鍵 → 日本語）。録画の題名にも出る。
        /// バニラの技は鍵が無い（`m_name` が空か英語）ので、録画では prefab 名が出る。和名は在庫の表に書いてある。</summary>
        public static readonly Dictionary<string, string> Words = new Dictionary<string, string>
        {
            { "everheim_fk_sweep_l", "鎖の大薙ぎ（左）" },
            { "everheim_fk_sweep_r", "鎖の大薙ぎ（右）" },
            { "everheim_fk_frostburst", "霜の衝撃" },
        };

        /// <summary>バニラの氷の王の技名（`m_name` に英語がそのまま入っていて、翻訳の鍵が無い）→ 和名。
        /// 録画（skill_rec）の題名に出すためだけの表示の置き換え。文字列が丸ごと一致したときだけ置き換える（技名はゲームの画面には出ない）。
        /// 🔴 `FrozenKing_SpikeRain` と `FrozenKing_tendrilspawn` は名前がどちらも `spawn` なので置き換えない（他の物の名前を壊さない）。</summary>
        public static readonly Dictionary<string, string> VanillaNames = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "FrozenKing ChainSlam L", "鎖の叩きつけ（左）" },
            { "FrozenKing ChainSlam R", "鎖の叩きつけ（右）" },
            { "FrozenKing ChainSlam L double", "鎖の二度叩き（左）" },
            { "FrozenKing ChainSlam R double", "鎖の二度叩き（右）" },
            { "FrozenKing ChainWhirl", "鎖の旋回" },
            { "FrozenKing ChainRush", "鎖の突進" },
            { "FrozenKing DoubleSweep", "二度薙ぎ" },
            { "FrozenKing Punch AOE", "氷の拳の地鳴り" },
            { "FrozenKing ChainFlurry", "鎖の乱打" },
        };

        private static readonly MethodInfo AddWordMethod = AccessTools.Method(typeof(Localization), "AddWord");

        public static void AddWords(Localization loc)
        {
            if (loc == null || AddWordMethod == null) return;
            foreach (var kv in Words) AddWordMethod.Invoke(loc, new object[] { kv.Key, kv.Value });
            MethodInfo evict = AccessTools.Method(typeof(Localization), "EvictAll");
            try { evict?.Invoke(loc, null); } catch (Exception) { }
        }

        public static void Build(ZNetScene scene)
        {
            if (ServerConfig.GetInt("fkmOn", FrozenKingMovesConfig.Enabled.Value ? 1 : 0) != 1) return;

            Humanoid p1 = HumOf(scene, "FrozenKing");
            Humanoid p3 = HumOf(scene, "FrozenKing_p3");
            var done = new List<string>();

            if (ServerConfig.GetInt("fkmSweep", FrozenKingMovesConfig.Sweep.Value ? 1 : 0) == 1)
            {
                float rng = ServerConfig.GetFloat("fkmSwR", FrozenKingMovesConfig.SweepRange.Value);
                float ang = ServerConfig.GetFloat("fkmSwA", FrozenKingMovesConfig.SweepAngle.Value);
                float itv = ServerConfig.GetFloat("fkmSwI", FrozenKingMovesConfig.SweepInterval.Value);
                if (p1 != null)
                {
                    var d = new HitData.DamageTypes { m_blunt = ServerConfig.GetFloat("fkmSwB", FrozenKingMovesConfig.SweepBlunt.Value) };
                    done.Add(MakeSweep(p1, "FrozenKing_DoubleSweep", SweepL, "attack_chain_sweepL", "$everheim_fk_sweep_l", d, rng, ang, itv));
                    done.Add(MakeSweep(p1, "FrozenKing_DoubleSweep", SweepR, "attack_chain_sweepR", "$everheim_fk_sweep_r", d, rng, ang, itv));
                }
                if (p3 != null)
                {
                    var d = new HitData.DamageTypes
                    {
                        m_blunt = ServerConfig.GetFloat("fkmSwB3", FrozenKingMovesConfig.SweepBluntP3.Value),
                        m_fire = ServerConfig.GetFloat("fkmSwF3", FrozenKingMovesConfig.SweepFireP3.Value),
                    };
                    done.Add(MakeSweep(p3, "FrozenKing_DoubleSweep", SweepL3, "attack_chain_sweepL", "$everheim_fk_sweep_l", d, rng, ang, itv));
                    done.Add(MakeSweep(p3, "FrozenKing_DoubleSweep", SweepR3, "attack_chain_sweepR", "$everheim_fk_sweep_r", d, rng, ang, itv));
                }
            }

            if (p1 != null && ServerConfig.GetInt("fkmBurst", FrozenKingMovesConfig.Burst.Value ? 1 : 0) == 1)
                done.Add(MakeBurst(p1));

            // 🔴 録画専用: 技の録画（94_SkillRecorder・録画用の写しの中だけ有効）では、出したボスの体力の割合が
            //    バニラの条件（体力50%以上など）を満たさず、鎖の叩きつけ（左右）と第3形態の鎖の旋回が始まらなかった（2026-11-10 実測）。
            //    録画のときだけ、氷の王の技の体力の条件を外す。実運用（録画が無効）では何もしない。
            if (SkillRecorderConfig.Enabled != null && SkillRecorderConfig.Enabled.Value)
            {
                int n = OpenHpGates(p1) + OpenHpGates(p3);
                Plugin.Log.LogInfo(Tag + $"録画のために体力の条件を外した: {n} 件");
            }

            Plugin.Log.LogInfo(Tag + $"技を足した {done.Count} 件: " + string.Join(" / ", done));
            LogItems("FrozenKing", p1);
            LogItems("FrozenKing_p3", p3);
        }

        private static Humanoid HumOf(ZNetScene scene, string prefab)
        {
            GameObject go = scene.GetPrefab(prefab);
            Humanoid h = go != null ? go.GetComponent<Humanoid>() : null;
            if (h == null) Plugin.Log.LogWarning(Tag + prefab + " が見つからない（Humanoid が無い）。");
            return h;
        }

        /// <summary>二度薙ぎを土台に、片手の薙ぎ（眠っていたトリガー）を1つ作る。土台の当たりの出どころ（骨）と効果音をそのまま使う。</summary>
        private static string MakeSweep(Humanoid hum, string baseName, string name, string anim, string token,
                                        HitData.DamageTypes dmg, float range, float angle, float interval)
        {
            if (BossFights.FindItem(hum, name) != null) return name + "（作成済み）";
            GameObject src = BossFights.FindItem(hum, baseName);
            if (src == null) return name + "（🔴 土台 " + baseName + " が無い）";
            GameObject item = BossFights.Clone(src, name);
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(item);
            Attack atk = BossFights.AttackOf(item);
            if (sh == null || atk == null) return name + "（🔴 複製に Attack が無い）";

            sh.m_name = token;
            atk.m_attackAnimation = anim;
            atk.m_attackRandomAnimations = 0;
            atk.m_attackChainLevels = 0;
            atk.m_attackType = Attack.AttackType.Horizontal;
            atk.m_attackRange = range;
            atk.m_attackAngle = angle;
            atk.m_attackProjectile = null;
            sh.m_damages = dmg;
            // AI: 相手を正面に捉えてから振り始める（R6）。届く距離は少し手前で見る（AI は届く距離を甘く見る・ヴリコラカスの手招きで実測）
            sh.m_aiAttackRange = range * 0.85f;
            sh.m_aiAttackRangeMin = 0f;
            sh.m_aiAttackMaxAngle = 25f;
            sh.m_aiAttackInterval = interval;
            sh.m_aiPrioritized = false;
            sh.m_aiPrioritizedIfAngleCheckValid = false;
            sh.m_aiMaxHealthPercentage = 1f;   // 🔴 「制限なし」は 1（BuildPunch と同じ）
            sh.m_aiMinHealthPercentage = 0f;

            BossFights.RegisterInObjectDB(item);
            BossFights.Append(hum, item);
            return $"{name}（anim={anim}・打{ServerConfig.Num(dmg.m_blunt)}{(dmg.m_fire > 0f ? "・火" + ServerConfig.Num(dmg.m_fire) : "")}・" +
                   $"{ServerConfig.Num(range)}m {ServerConfig.Num(angle)}°・間隔{ServerConfig.Num(interval)}s）";
        }

        /// <summary>
        /// 霜の衝撃: 第1形態の鎖の旋回（足元の範囲・霜の見た目と音）を土台に、動きを「氷柱の雨」の構え
        /// （両腕を掲げて光をため、地面を殴る・当たり 3.35秒）へ替える。殴った瞬間に周りの円へ霜と打撃。
        /// 🔵 初めは同じ構えでモデルの氷の弾を投げる「氷礫の投げ」にしたが、構えが地面を殴る動きで投げに見えず（R7）、
        ///    戦わせても26〜29m先へ13回投げて1度も当たらなかったので作り替えた（2026-11-10）。
        /// </summary>
        private static string MakeBurst(Humanoid p1)
        {
            if (BossFights.FindItem(p1, FrostBurst) != null) return FrostBurst + "（作成済み）";
            GameObject src = BossFights.FindItem(p1, "FrozenKing_ChainWhirl");
            if (src == null) return FrostBurst + "（🔴 土台 FrozenKing_ChainWhirl が無い）";
            GameObject item = BossFights.Clone(src, FrostBurst);
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(item);
            Attack atk = BossFights.AttackOf(item);
            if (sh == null || atk == null) return FrostBurst + "（🔴 複製に Attack が無い）";

            float radius = ServerConfig.GetFloat("fkmBuR", FrozenKingMovesConfig.BurstRadius.Value);
            sh.m_name = "$everheim_fk_frostburst";
            atk.m_attackAnimation = "attack_spike_rain";
            atk.m_attackRandomAnimations = 0;
            atk.m_attackChainLevels = 0;
            atk.m_attackType = Attack.AttackType.Area;
            atk.m_attackProjectile = null;
            // 🔴 Area の球の中心は「足元 + 前 × m_attackRange」、半径は m_attackRayWidth（Attack.DoAreaAttack・ヴリコラカスの手招きで確認）。体の真ん中を中心に円で当てる
            atk.m_attackRange = 0f;
            atk.m_attackOffset = 0f;
            atk.m_attackRayWidth = radius;
            var d = new HitData.DamageTypes
            {
                m_blunt = ServerConfig.GetFloat("fkmBuB", FrozenKingMovesConfig.BurstBlunt.Value),
                m_frost = ServerConfig.GetFloat("fkmBuF", FrozenKingMovesConfig.BurstFrost.Value),
            };
            sh.m_damages = d;
            // AI: 選ぶ距離は円の半径より 1.5m 手前。🔴 AI は「その時点で届く技」からしか選ばない（Humanoid.EquipBestWeapon・逆コンパイル）。
            //    ボスはほかの技の届く距離（約10m）で立ち止まるので、初めの「円の7割＝6.3m」では180秒で1度も選ばれなかった（2026-11-10 実測）
            sh.m_aiAttackRange = Mathf.Max(1f, radius - 1.5f);
            sh.m_aiAttackRangeMin = 0f;
            sh.m_aiAttackMaxAngle = 180f;   // 円なので向きは問わない
            sh.m_aiAttackInterval = ServerConfig.GetFloat("fkmBuI", FrozenKingMovesConfig.BurstInterval.Value);
            sh.m_aiPrioritized = false;
            sh.m_aiPrioritizedIfAngleCheckValid = false;
            sh.m_aiMaxHealthPercentage = 1f;
            sh.m_aiMinHealthPercentage = 0f;

            BossFights.RegisterInObjectDB(item);
            BossFights.Append(p1, item);
            return $"{FrostBurst}（anim=attack_spike_rain・円 半径{ServerConfig.Num(radius)}m・打{ServerConfig.Num(d.m_blunt)}・氷{ServerConfig.Num(d.m_frost)}・" +
                   $"間隔{ServerConfig.Num(sh.m_aiAttackInterval)}s）";
        }

        private static int OpenHpGates(Humanoid h)
        {
            if (h == null || h.m_defaultItems == null) return 0;
            int n = 0;
            foreach (GameObject g in h.m_defaultItems)
            {
                ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(g);
                if (sh == null || (sh.m_aiMaxHealthPercentage >= 1f && sh.m_aiMinHealthPercentage <= 0f)) continue;
                sh.m_aiMaxHealthPercentage = 1f;
                sh.m_aiMinHealthPercentage = 0f;
                n++;
            }
            return n;
        }

        private static void LogItems(string label, Humanoid h)
        {
            if (h == null || h.m_defaultItems == null) return;
            var parts = new List<string>();
            foreach (GameObject g in h.m_defaultItems)
            {
                ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(g);
                Attack a = BossFights.AttackOf(g);
                if (g == null || sh == null) continue;
                parts.Add($"{g.name}[name='{sh.m_name}' anim={(a != null ? a.m_attackAnimation : "-")}]");
            }
            Plugin.Log.LogInfo(Tag + $"{label} の攻撃一式 {parts.Count} 件: " + string.Join(", ", parts));
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_FrozenKingMoves
    {
        private static void Postfix(ZNetScene __instance)
        {
            if (__instance == null || FrozenKingMovesConfig.Enabled == null) return;
            try { FrozenKingMoves.Build(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(FrozenKingMoves.Tag + "技の組み立てで落ちた: " + e); }
        }
    }

    /// <summary>
    /// 🔴 検証専用: 戦わせる検査（`94_CombatProbe.Run`・複製の専用サーバーだけ）の間、氷の王を眠り（鎖に繋がれた待機）から起こす。
    /// バニラの眠りはプレイヤーが近づくか物音でしか解けないので、的（飼いならした骸骨）だけでは180秒間1度も動かなかった（2026-11-10 実測）。
    /// 検査が無効のとき（実運用・クライアント）は何もしない。
    /// </summary>
    [HarmonyPatch(typeof(MonsterAI), "UpdateAI")]
    public static class MonsterAI_UpdateAI_FrozenKingProbeWake
    {
        private static readonly MethodInfo Wakeup = AccessTools.Method(typeof(MonsterAI), "Wakeup");

        private static void Prefix(MonsterAI __instance)
        {
            if (CombatProbeConfig.Run == null || !CombatProbeConfig.Run.Value || Wakeup == null) return;
            if (ZNet.instance == null || !ZNet.instance.IsServer()) return;
            if (!__instance.name.StartsWith("FrozenKing", StringComparison.Ordinal) || !__instance.IsSleeping()) return;
            Wakeup.Invoke(__instance, null);
            Plugin.Log.LogInfo(FrozenKingMoves.Tag + "検査のために " + __instance.name + " を眠りから起こした。");
        }
    }

    [HarmonyPatch(typeof(Localization), nameof(Localization.Localize), new Type[] { typeof(string) })]
    public static class Localization_Localize_FrozenKingNames
    {
        private static void Postfix(ref string __result)
        {
            if (__result != null && __result.StartsWith("FrozenKing ", StringComparison.Ordinal) &&
                FrozenKingMoves.VanillaNames.TryGetValue(__result, out string ja))
                __result = ja;
        }
    }

    [HarmonyPatch(typeof(Localization), nameof(Localization.SetupLanguage))]
    public static class Localization_SetupLanguage_FrozenKingMoves
    {
        private static void Postfix(Localization __instance)
        {
            try { FrozenKingMoves.AddWords(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(FrozenKingMoves.Tag + "和名の差し込みで落ちた: " + e.Message); }
        }
    }
}
