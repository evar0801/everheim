using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// **沼のミニボス ヴリコラカス（Therzie-Monstrum の `BossVrykolathas_TW`）に技の型を足す**
    /// （2026-10-30 作者「ヴリコラカスを強くしたいな。モーションパターン増やす？」→ 増やすのを推奨で進めた）。
    ///
    /// 🔴 ヴリコラカスの Animator（`Lich_animator_TW`）に空きのトリガーは無い。トリガーは attackslap0・attackslap1・summon・cast の4つで
    ///    全部バニラの4技が使っていて、どれも AnyState から入る（2026-10-30 の在庫と Monstrum の埋め込みバンドル）。
    ///    新しい動きを焼くには人形とコントローラが要るので、ここでは**既にある4つの動きに新しい中身を載せる**（クリップは1本も足さない）。
    ///
    /// | 技 | 動き（トリガー・当たりの時刻） | 中身 | いつ |
    /// |---|---|---|---|
    /// | 急降下の刈り | 右の平手（attackslap1・0.76秒） | 3.5〜10m 先から、溜めの間に相手の目の前へ滑り込んで斬る | いつでも（単独の技） |
    /// | 冥府の手招き | 呼び寄せ（summon・1.2秒） | 前方の扇の相手を目の前へ引き寄せ、足を鈍らせる。ダメージは小さい | 連携の中だけ |
    /// | 氷の三連 | 詠唱（cast・1.17秒） | バニラの氷の槍を 0.25秒おきに3本、1本ごとに狙い直して撃つ | 第2段階の単独の技 |
    /// | 冥府の呼び声 | 呼び寄せ（summon） | バニラの召喚と同じ手下を出す。体力が5割を切った瞬間に1回だけ（第2段階の合図） | 連携の中だけ |
    ///
    /// 第2段階（体力 5割以下）では、連携（`Combo.cs` の仕組み。大骨と同じ）を3本の中から無作為に撃つ。
    /// 🔴 原則「バニラのボスは、その地域のサブボスを上回る」（大骨は攻撃 ×2.0・ひっかき 打160＋毒100・連携6本）。
    ///    ここで足す技のダメージは、バニラの平手（斬45＋氷25）の少し上までにする。
    /// </summary>
    internal static class VrykolathasConfig
    {
        public const string Section = "132_Vrykolathas";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> Phase2Health;
        public static ConfigEntry<float> ComboCooldown;
        public static readonly ConfigEntry<string>[] ComboSets = new ConfigEntry<string>[3];

        public static ConfigEntry<float> SwoopSlash, SwoopFrost, SwoopForce, SwoopRange, SwoopRangeMin, SwoopInterval, SwoopSpeed, SwoopStop, SwoopUntil;
        public static ConfigEntry<float> BeckonRange, BeckonHalfAngle, BeckonStop, BeckonSpirit, BeckonSlow, BeckonSlowDuration;
        public static ConfigEntry<int> VolleyCount;
        public static ConfigEntry<float> VolleyGap, VolleyFrost, VolleyRange, VolleyRangeMin, VolleyInterval;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "沼のミニボス ヴリコラカスに技の型を足す（急降下の刈り・冥府の手招き・氷の三連・第2段階の連携3本）。体力・攻撃の倍率・鎌は 70_GearTweaks、再召喚は 68_MiniBoss。");
            Phase2Health = config.Bind(Section, "Phase2Health", 0.5f,
                new ConfigDescription("体力がこの割合を切ったら第2段階（0.5 = 5割）。切った瞬間に冥府の呼び声（手下の召喚）を1回必ず撃ち、以後は連携と氷の三連を使う。",
                    new AcceptableValueRange<float>(0.05f, 1f)));
            ComboCooldown = config.Bind(Section, "ComboCooldown", 18f,
                new ConfigDescription("連携が終わってから次の連携までの秒数（大骨は 20）。", new AcceptableValueRange<float>(3f, 180f)));
            string[] sets =
            {
                "Everheim_vryk_beckon,TMMonsterItemBossVrykolathas_SlapAttack",             // ① 手招き → 平手
                "Everheim_vryk_beckon,Everheim_vryk_swoop,Everheim_vryk_volley",            // ② 手招き → 急降下の刈り → 氷の三連
                "Everheim_vryk_swoop,TMMonsterItemBossVrykolathas_SlapAttack",              // ③ 急降下の刈り → 平手
            };
            for (int i = 0; i < sets.Length; i++)
                ComboSets[i] = config.Bind(Section, $"ComboSet{i + 1}", sets[i],
                    $"第2段階の連携の第{i + 1}セット（技のゲーム内部の名前をカンマで区切る・空なら使わない）。");

            // 急降下の刈り（右の平手の溜め 0.76秒の間に、相手の目の前まで滑り込む）
            SwoopSlash = config.Bind(Section, "SwoopSlash", 55f,
                new ConfigDescription("急降下の刈りの斬撃（バニラの平手は 45）。", new AcceptableValueRange<float>(0f, 500f)));
            SwoopFrost = config.Bind(Section, "SwoopFrost", 25f,
                new ConfigDescription("急降下の刈りの冷気（バニラの平手と同じ 25）。", new AcceptableValueRange<float>(0f, 500f)));
            SwoopForce = config.Bind(Section, "SwoopForce", 1.3f,
                new ConfigDescription("急降下の刈りの押し出しの倍率（バニラの平手の押し出し 100 に掛かる）。🔴 振りが地面にもかかると、1発の押し出しもダメージも 2/3 になる（バニラの m_lowerDamagePerHit）。" +
                                      "2026-10-30 の戦わせる検査では、相手の縁の 0.8m 手前で当てて押し出し 114〜129・的が 5.5〜9.5m 飛んだ（1.3m 手前のときは地面にもかかって 76〜87・3.5〜6.7m）。", new AcceptableValueRange<float>(0f, 5f)));
            SwoopRange = config.Bind(Section, "SwoopRange", 10f,
                new ConfigDescription("急降下の刈りを選ぶ距離の上限 m（バニラの平手は 1.5）。", new AcceptableValueRange<float>(2f, 30f)));
            SwoopRangeMin = config.Bind(Section, "SwoopRangeMin", 3.5f,
                new ConfigDescription("これより近いときは急降下の刈りを選ばない（バニラの平手に任せる）。", new AcceptableValueRange<float>(0f, 10f)));
            SwoopInterval = config.Bind(Section, "SwoopInterval", 12f,
                new ConfigDescription("急降下の刈りの間隔（秒）。", new AcceptableValueRange<float>(1f, 120f)));
            SwoopSpeed = config.Bind(Section, "SwoopSpeed", 13f,
                new ConfigDescription("溜めの間に相手へ滑り込む速さ m/s（0.66秒で約 8.6m）。", new AcceptableValueRange<float>(0f, 40f)));
            SwoopStop = config.Bind(Section, "SwoopStop", 0.8f,
                new ConfigDescription("滑り込みを止める距離 m（ヴリコラカスの中心から相手の体の縁まで・水平）。🔴 平手の振り（高さ 1m・縦 60°・届く 2m）は、相手の縁が約 1m より遠いと地面にもかかり、1発が 2/3 になる。" +
                                      "1.3 では毎回そうなった（2026-10-30 の戦わせる検査）。これより近いときは下がらない。", new AcceptableValueRange<float>(0f, 5f)));
            SwoopUntil = config.Bind(Section, "SwoopGlideSeconds", 0.66f,
                new ConfigDescription("技を始めてから滑り込みを続ける秒数。右の平手の当たりは 0.76秒（クリップ 0.912秒・速さ 1.2）なので、その少し前で止める。", new AcceptableValueRange<float>(0.1f, 2f)));

            // 冥府の手招き（呼び寄せの動きの当たりの瞬間に、前方の扇の相手を目の前へ引き寄せる）
            BeckonRange = config.Bind(Section, "BeckonRange", 16f,
                new ConfigDescription("冥府の手招きが届く距離 m（前方の扇）。技を選ぶ距離はこの 85%。", new AcceptableValueRange<float>(3f, 40f)));
            BeckonHalfAngle = config.Bind(Section, "BeckonHalfAngle", 45f,
                new ConfigDescription("冥府の手招きの扇の広さ: 正面から左右へ何度まで（45 = 全体で 90°）。", new AcceptableValueRange<float>(5f, 180f)));
            BeckonStop = config.Bind(Section, "BeckonStop", 1.2f,
                new ConfigDescription("引き寄せた相手を止める所 m（ヴリコラカスの中心からの水平の距離）。🔴 1.8 だと寄せた相手が約 2m に止まり、続く平手が地面にもかかって 2/3 になった（2026-10-30 の戦わせる検査）。" +
                                      "引き寄せは狙いの 8〜9 割ほど進む（同じ検査で 77〜94%）。1.2 では続く平手が3回中2回満額だった。", new AcceptableValueRange<float>(0.5f, 10f)));
            BeckonSpirit = config.Bind(Section, "BeckonSpirit", 10f,
                new ConfigDescription("冥府の手招きの霊ダメージ（引き寄せが主で、ダメージは小さく）。", new AcceptableValueRange<float>(0f, 200f)));
            BeckonSlow = config.Bind(Section, "BeckonSlow", 0.30f,
                new ConfigDescription("冥府の鎖（手招きの弱体）: 移動速度の低下率（0.30 = −30%）。", new AcceptableValueRange<float>(0f, 0.9f)));
            BeckonSlowDuration = config.Bind(Section, "BeckonSlowDuration", 3f,
                new ConfigDescription("冥府の鎖の持続秒。", new AcceptableValueRange<float>(0.5f, 30f)));

            // 氷の三連（詠唱の動きで、氷の槍を間を置いて3本）
            VolleyCount = config.Bind(Section, "VolleyCount", 3,
                new ConfigDescription("氷の三連で撃つ槍の本数（1本ごとに狙い直す）。", new AcceptableValueRange<int>(1, 6)));
            VolleyGap = config.Bind(Section, "VolleyGap", 0.25f,
                new ConfigDescription("槍と槍の間の秒数。🔴 詠唱の動きは当たり 1.17秒・抜けるのが約 1.95秒で、動きが抜けると残りは撃たれない。3本なら 0.38 まで。", new AcceptableValueRange<float>(0.05f, 1f)));
            VolleyFrost = config.Bind(Section, "VolleyFrost", 30f,
                new ConfigDescription("氷の三連の槍1本の冷気（バニラの詠唱は1本 50）。", new AcceptableValueRange<float>(0f, 500f)));
            VolleyRange = config.Bind(Section, "VolleyRange", 18f,
                new ConfigDescription("氷の三連を選ぶ距離の上限 m（バニラの詠唱は 15）。", new AcceptableValueRange<float>(3f, 40f)));
            VolleyRangeMin = config.Bind(Section, "VolleyRangeMin", 4f,
                new ConfigDescription("これより近いときは氷の三連を選ばない（バニラの詠唱は 6）。", new AcceptableValueRange<float>(0f, 15f)));
            VolleyInterval = config.Bind(Section, "VolleyInterval", 16f,
                new ConfigDescription("氷の三連の間隔（秒・第2段階だけ）。", new AcceptableValueRange<float>(1f, 120f)));

            ServerConfig.Register("vkOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("vkHp", () => ServerConfig.Num(Phase2Health.Value));
            ServerConfig.Register("vkCd", () => ServerConfig.Num(ComboCooldown.Value));
            for (int i = 0; i < ComboSets.Length; i++) { int k = i; ServerConfig.Register($"vkSet{k + 1}", () => ComboSets[k].Value); }
            ServerConfig.Register("vkSwSp", () => ServerConfig.Num(SwoopSpeed.Value));
            ServerConfig.Register("vkSwStop", () => ServerConfig.Num(SwoopStop.Value));
            ServerConfig.Register("vkSwT", () => ServerConfig.Num(SwoopUntil.Value));
            ServerConfig.Register("vkBkR", () => ServerConfig.Num(BeckonRange.Value));
            ServerConfig.Register("vkBkA", () => ServerConfig.Num(BeckonHalfAngle.Value));
            ServerConfig.Register("vkBkStop", () => ServerConfig.Num(BeckonStop.Value));
        }

        public static bool On() { return Enabled != null && ServerConfig.GetInt("vkOn", Enabled.Value ? 1 : 0) == 1; }
        public static float Gate() { return ServerConfig.GetFloat("vkHp", Phase2Health.Value); }
    }

    internal static class VrykolathasFight
    {
        public const string Prefab = "BossVrykolathas_TW";
        // バニラ（Monstrum）の4技のうち、元にする3つ
        public const string Slap = "TMMonsterItemBossVrykolathas_SlapAttack";
        public const string Cast = "TMMonsterItemBossVrykolathas_CastSpell";
        public const string Summon = "TMMonsterItemBossVrykolathas_Summon";

        // ここで足す技（ゲーム内部の名前・表示名の鍵）
        public const string SwoopItem = "Everheim_vryk_swoop";
        public const string BeckonItem = "Everheim_vryk_beckon";
        public const string VolleyItem = "Everheim_vryk_volley";
        public const string CallItem = "Everheim_vryk_call";
        public const string SwoopLabel = "$everheim_vryk_swoop";
        public const string BeckonLabel = "$everheim_vryk_beckon";
        public const string VolleyLabel = "$everheim_vryk_volley";
        public const string CallLabel = "$everheim_vryk_call";

        public const string ChainSE = "Everheim_VrykChain";
        public static int ChainHash { get { return ChainSE.GetStableHashCode(); } }

        /// <summary>引き寄せる瞬間に鳴らす声（ヴリコラカス自身の気づいたときの声）。</summary>
        internal static EffectList CallFx;

        /// <summary>連携（`Combo.cs`）が読むヴリコラカスの設定。段階の合図（冥府の呼び声）と、第2段階の連携3本。</summary>
        public static readonly ComboProfile Profile = new ComboProfile
        {
            Name = "ヴリコラカス",
            Who = () => Prefab,
            Gate = () => VrykolathasConfig.Gate(),
            Cooldown = () => ServerConfig.GetFloat("vkCd", VrykolathasConfig.ComboCooldown.Value),
            Sets = new Func<string>[]
            {
                () => ServerConfig.GetString("vkSet1", VrykolathasConfig.ComboSets[0].Value),
                () => ServerConfig.GetString("vkSet2", VrykolathasConfig.ComboSets[1].Value),
                () => ServerConfig.GetString("vkSet3", VrykolathasConfig.ComboSets[2].Value),
            },
            Opener = () => CallItem,
            OpenedZdo = "everheim_vryk_phase2",
            StepsSkipInterval = true,   // 連携の手は技ごとの間隔を待たない（平手の 6秒・急降下の 12秒の中でも次の手を出す）
            StepTimeout = () => 5f,     // 飛ぶ速さ 3〜5m/s。押し出された相手（約 6.5m）へ寄ってから平手を出すのに足りる長さ
        };

        public static bool IsVryk(Character c)
        {
            return c != null && c.name.StartsWith(Prefab, StringComparison.Ordinal);
        }

        public static bool Phase2(Character c)
        {
            if (c == null) return false;
            float max = c.GetMaxHealth();
            return max > 0f && c.GetHealth() / max <= VrykolathasConfig.Gate();
        }

        // ---- 弱体（冥府の鎖）の登録 ----

        public static void Register(ObjectDB db)
        {
            if (db == null || db.m_StatusEffects == null || !VrykolathasConfig.On()) return;
            Sprite icon = null;
            foreach (StatusEffect s in db.m_StatusEffects)
            {
                if (s == null) continue;
                if (s.name == ChainSE) return;
                if (icon == null && (s.name == "Frost" || s.name == "Wet") && s.m_icon != null) icon = s.m_icon;
            }
            float slow = VrykolathasConfig.BeckonSlow.Value, dur = VrykolathasConfig.BeckonSlowDuration.Value;
            db.m_StatusEffects.Add(BossRoar.Make(ChainSE, "冥府の鎖", "ヘルの勇者に引き寄せられ、足が重い。", icon, dur, -slow, 1f));
            var upd = AccessTools.Method(typeof(ObjectDB), "UpdateRegisters");
            if (upd != null)
            {
                try { upd.Invoke(db, null); }
                catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/ヴリコラカス] ObjectDB.UpdateRegisters で例外: {e.Message}"); }
            }
            Plugin.Log.LogInfo($"[Everheim/ヴリコラカス] 弱体を登録した: 冥府の鎖（速度-{slow * 100f:0}% {dur:0.#}s）");
        }

        // ---- 組み立て（ZNetScene.Awake の最後） ----

        public static void Build(ZNetScene scene)
        {
            if (!VrykolathasConfig.On() || scene == null) return;
            GameObject boss = scene.GetPrefab(Prefab);
            Humanoid hum = boss != null ? boss.GetComponent<Humanoid>() : null;
            if (hum == null) { Plugin.Log.LogInfo($"[Everheim/ヴリコラカス] {Prefab} が無い（Monstrum が入っていない）ので何もしない。"); return; }

            MonsterAI mai = hum.GetComponent<MonsterAI>();
            if (mai != null && mai.m_alertedEffects != null && mai.m_alertedEffects.HasEffects()) CallFx = mai.m_alertedEffects;

            // 🔴 prefab は世界に入り直しても同じ物が使い回される。足し済みなら作り直さない（連携だけの門の名前は static に残っている）
            if (BossFights.FindItem(hum, SwoopItem) != null)
            {
                Plugin.Log.LogInfo("[Everheim/ヴリコラカス] 技は足し済み（世界に入り直した）。");
                return;
            }

            GameObject slap = BossFights.FindItem(hum, Slap);
            GameObject cast = BossFights.FindItem(hum, Cast);
            GameObject summon = BossFights.FindItem(hum, Summon);
            if (slap == null || cast == null || summon == null)
            {
                Plugin.Log.LogWarning($"[Everheim/ヴリコラカス] 🔴 元にするバニラの技が無い（平手 {(slap != null ? "○" : "×")}・詠唱 {(cast != null ? "○" : "×")}・召喚 {(summon != null ? "○" : "×")}）。Monstrum の版が変わった可能性。");
                return;
            }

            var made = new List<string>();
            made.Add(MakeSwoop(hum, slap));
            made.Add(MakeBeckon(hum, summon));
            made.Add(MakeVolley(hum, cast));
            made.Add(MakeCall(hum, summon));
            Plugin.Log.LogInfo($"[Everheim/ヴリコラカス] 組み立てた: {string.Join(" / ", made.ToArray())}・第2段階 体力{ServerConfig.Num(VrykolathasConfig.Gate() * 100f)}%以下・" +
                               $"攻撃の最短間隔 {ServerConfig.Num(mai != null ? mai.m_minAttackInterval : -1f)}s（連携の手の間は待たせない）");
        }

        private static GameObject Add(Humanoid hum, GameObject src, string name, string label)
        {
            GameObject item = BossFights.Clone(src, name);
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(item);
            Attack atk = BossFights.AttackOf(item);
            if (sh == null || atk == null) return null;
            sh.m_name = label;
            // 🔴 どちらも 0 にしないと `名前0` `名前1` という添字付きのトリガーを鳴らしにいく（MotionPack.MakeAttack と同じ）
            atk.m_attackRandomAnimations = 0;
            atk.m_attackChainLevels = 0;
            sh.m_aiPrioritized = false;
            sh.m_aiMaxHealthPercentage = 1f;
            sh.m_aiMinHealthPercentage = 0f;
            BossFights.RegisterInObjectDB(item);
            BossFights.Append(hum, item);
            return item;
        }

        /// <summary>急降下の刈り: 右の平手（attackslap1）を、離れた所から選べる技にする。滑り込みは `Glide`。</summary>
        private static string MakeSwoop(Humanoid hum, GameObject slap)
        {
            GameObject item = Add(hum, slap, SwoopItem, SwoopLabel);
            if (item == null) return "急降下の刈り（🔴 作れなかった）";
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(item);
            Attack atk = BossFights.AttackOf(item);
            atk.m_attackAnimation = "attackslap1";
            atk.m_forceMultiplier = VrykolathasConfig.SwoopForce.Value;
            var d = new HitData.DamageTypes();
            d.m_slash = VrykolathasConfig.SwoopSlash.Value;
            d.m_frost = VrykolathasConfig.SwoopFrost.Value;
            sh.m_damages = d;
            sh.m_aiAttackRange = VrykolathasConfig.SwoopRange.Value;
            sh.m_aiAttackRangeMin = VrykolathasConfig.SwoopRangeMin.Value;
            sh.m_aiAttackInterval = VrykolathasConfig.SwoopInterval.Value;
            // バニラの平手は 5°（真正面でないと振らない）。滑り込みで向きを合わせるので、選ぶときは甘くする
            sh.m_aiAttackMaxAngle = 30f;
            return $"急降下の刈り（右の平手・斬{ServerConfig.Num(d.m_slash)}＋氷{ServerConfig.Num(d.m_frost)}・押し出し {ServerConfig.Num(sh.m_attackForce)}x{ServerConfig.Num(atk.m_forceMultiplier)}・" +
                   $"{ServerConfig.Num(sh.m_aiAttackRangeMin)}〜{ServerConfig.Num(sh.m_aiAttackRange)}m・間隔{ServerConfig.Num(sh.m_aiAttackInterval)}s）";
        }

        /// <summary>
        /// 冥府の手招き: 呼び寄せの動き（summon）を、当たりの瞬間に前方の扇の相手を引き寄せる技にする。
        /// 当たりそのもの（Area の球）は何にも当てない大きさにし、扇の判定と引き寄せは `Beckon` がやる（大骨の咆哮と同じ作り）。
        /// </summary>
        private static string MakeBeckon(Humanoid hum, GameObject summon)
        {
            GameObject item = Add(hum, summon, BeckonItem, BeckonLabel);
            if (item == null) return "冥府の手招き（🔴 作れなかった）";
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(item);
            Attack atk = BossFights.AttackOf(item);
            // 🔴 Area の球の中心は「足元 + 前 × m_attackRange」、半径は m_attackRayWidth（Attack.DoAreaAttack）。球は体の真ん中の小さな点にして、何にも当てない
            atk.m_attackType = Attack.AttackType.Area;
            atk.m_attackRayWidth = 0.01f;
            atk.m_attackRange = 0f;
            atk.m_attackOffset = 0f;
            atk.m_attackHeight = 1f;
            atk.m_hitTerrain = false;
            atk.m_attackProjectile = null;
            atk.m_attackStamina = 0f;
            sh.m_damages = new HitData.DamageTypes();
            sh.m_attackForce = 0f;
            sh.m_attackStatusEffect = null;
            float reach = VrykolathasConfig.BeckonRange.Value;
            // 🔴 AI は届く距離を甘く見る（大骨の咆哮で、選ぶ距離ちょうどだと吼える瞬間の相手が扇の外へ出ていた）。選ぶ距離は扇の 85%
            sh.m_aiAttackRange = reach * 0.85f;
            sh.m_aiAttackRangeMin = 0f;
            sh.m_aiAttackInterval = 1f;      // 連携の中だけで出すので、間隔は連携の側が決める
            sh.m_aiAttackMaxAngle = 15f;     // 相手の方を向いてから招く（扇の正面に入れる）
            ComboOnlyGate.Names.Add(sh.m_name);
            return $"冥府の手招き（呼び寄せの動き・扇 {ServerConfig.Num(reach)}m 左右{ServerConfig.Num(VrykolathasConfig.BeckonHalfAngle.Value)}°・" +
                   $"中心から {ServerConfig.Num(VrykolathasConfig.BeckonStop.Value)}m まで引き寄せ・霊{ServerConfig.Num(VrykolathasConfig.BeckonSpirit.Value)}・連携の中だけ）";
        }

        /// <summary>氷の三連: 詠唱（cast）で、バニラの氷の槍を間を置いて数本撃つ（`Attack.FireProjectileBurst` は1本ごとに狙い直す）。</summary>
        private static string MakeVolley(Humanoid hum, GameObject cast)
        {
            GameObject item = Add(hum, cast, VolleyItem, VolleyLabel);
            if (item == null) return "氷の三連（🔴 作れなかった）";
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(item);
            Attack atk = BossFights.AttackOf(item);
            atk.m_projectileBursts = VrykolathasConfig.VolleyCount.Value;
            atk.m_burstInterval = VrykolathasConfig.VolleyGap.Value;
            var d = new HitData.DamageTypes();
            d.m_frost = VrykolathasConfig.VolleyFrost.Value;
            sh.m_damages = d;
            sh.m_aiAttackRange = VrykolathasConfig.VolleyRange.Value;
            sh.m_aiAttackRangeMin = VrykolathasConfig.VolleyRangeMin.Value;
            sh.m_aiAttackInterval = VrykolathasConfig.VolleyInterval.Value;
            // 第2段階の門は `BaseAI_CanUseAttack_Vrykolathas`（段の境はサーバーの値が後から届くので、prefab に焼かない）
            return $"氷の三連（詠唱・氷{ServerConfig.Num(d.m_frost)}×{atk.m_projectileBursts}本・{ServerConfig.Num(atk.m_burstInterval)}s おき・" +
                   $"{ServerConfig.Num(sh.m_aiAttackRangeMin)}〜{ServerConfig.Num(sh.m_aiAttackRange)}m・間隔{ServerConfig.Num(sh.m_aiAttackInterval)}s・第2段階だけ）";
        }

        /// <summary>冥府の呼び声: バニラの召喚の複製。第2段階の合図として連携の側から1回だけ撃たせる。</summary>
        private static string MakeCall(Humanoid hum, GameObject summon)
        {
            GameObject item = Add(hum, summon, CallItem, CallLabel);
            if (item == null) return "冥府の呼び声（🔴 作れなかった）";
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(item);
            Attack atk = BossFights.AttackOf(item);
            sh.m_aiAttackInterval = 1f;
            sh.m_aiAttackRangeMin = 0f;
            ComboOnlyGate.Names.Add(sh.m_name);
            return $"冥府の呼び声（バニラの召喚の複製・飛翔体 {(atk.m_attackProjectile != null ? atk.m_attackProjectile.name : "-")}・第2段階の合図・連携の中だけ）";
        }

        // ---- 急降下の刈り: 溜めの間に相手の目の前へ滑り込む ----

        private static readonly AccessTools.FieldRef<Humanoid, Attack> _curAttack = AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");
        private static readonly AccessTools.FieldRef<Attack, float> _attackTime = AccessTools.FieldRefAccess<Attack, float>("m_time");
        // 🔴 m_timeSinceLastAttack は Humanoid の private（Character で引くと型の初期化で落ちる）。Combo.cs と同じ型で引く
        private static readonly AccessTools.FieldRef<Humanoid, float> _sinceAttack = AccessTools.FieldRefAccess<Humanoid, float>("m_timeSinceLastAttack");

        private sealed class GlideState { public Attack Atk; public bool Done; }
        private static readonly Dictionary<int, GlideState> _glides = new Dictionary<int, GlideState>();

        /// <summary>
        /// MonsterAI は技の最中に自分から動かない（平手の歩く倍率は 0）。AI の更新の後で、体を相手の目の前の点へすべらせる（大骨の叩きつけの踏み込みと同じ作り）。
        /// ヴリコラカスは飛ぶ（重力なし）ので、上下も相手の足元の高さへ寄せる＝空中から降りてくる。止めるのは
        /// ①目の前の点に着いた ②技を始めてから `SwoopGlideSeconds`（当たりの少し前）を過ぎた。
        /// </summary>
        public static void Glide(MonsterAI ai, Humanoid h, float dt)
        {
            int id = h.GetInstanceID();
            ItemDrop.ItemData w = h.GetCurrentWeapon();
            Attack cur = _curAttack(h);
            if (!h.InAttack() || w == null || w.m_shared == null || w.m_shared.m_name != SwoopLabel || cur == null)
            {
                _glides.Remove(id);
                return;
            }
            if (!_glides.TryGetValue(id, out GlideState st) || st.Atk != cur)
            {
                st = new GlideState { Atk = cur };
                if (_glides.Count > 32) _glides.Clear();
                _glides[id] = st;
                Character t0 = ai.GetTargetCreature();
                FirstN.Log("vk_swoop_go", 30, $"[Everheim/ヴリコラカス] 急降下の刈り 始め: 相手まで 水平 {ServerConfig.Num(t0 != null ? Flat(t0.transform.position - h.transform.position) : -1f)}m・" +
                                               $"高さの差 {ServerConfig.Num(t0 != null ? h.transform.position.y - t0.transform.position.y : 0f)}m");
            }
            if (st.Done) return;

            Character tgt = ai.GetTargetCreature();
            float until = ServerConfig.GetFloat("vkSwT", VrykolathasConfig.SwoopUntil.Value);
            string why = tgt == null ? "相手がいない" : _attackTime(cur) >= until ? "当たりの手前" : null;
            Vector3 flat = tgt != null ? tgt.transform.position - h.transform.position : Vector3.zero;
            flat.y = 0f;
            float stop = ServerConfig.GetFloat("vkSwStop", VrykolathasConfig.SwoopStop.Value) + (tgt != null ? tgt.GetRadius() : 0f);
            // 🔴 もう目の前の点より近いときは下がらず、高さだけ寄せる（連携の手は近くでも急降下を出す。前は後ろへ 1m 滑って間合いを空けていた・2026-10-30 の検査）
            Vector3 aim = tgt == null ? h.transform.position
                : flat.magnitude > stop ? tgt.transform.position - flat.normalized * stop
                : new Vector3(h.transform.position.x, tgt.transform.position.y, h.transform.position.z);
            Vector3 gap = aim - h.transform.position;
            if (why == null && gap.magnitude < 0.05f) why = "着いた";
            if (why != null)
            {
                st.Done = true;
                FirstN.Log("vk_swoop_end", 30, $"[Everheim/ヴリコラカス] 急降下の刈り 止め（{why}・技の {ServerConfig.Num(_attackTime(cur))}s）: " +
                                                $"相手まで 水平 {ServerConfig.Num(flat.magnitude)}m・高さの差 {ServerConfig.Num(tgt != null ? h.transform.position.y - tgt.transform.position.y : 0f)}m");
                return;
            }
            Rigidbody body = h.GetComponent<Rigidbody>();
            if (body == null) return;
            float step = Mathf.Min(ServerConfig.GetFloat("vkSwSp", VrykolathasConfig.SwoopSpeed.Value) * dt, gap.magnitude);
            body.MovePosition(body.position + gap.normalized * step);
            // 技の最中は本体が向きを変えない（歩く向きが 0 のとき UpdateFlying は回さない）。斬る向きを相手へ合わせる
            if (flat.sqrMagnitude > 1e-4f)
                h.transform.rotation = Quaternion.RotateTowards(h.transform.rotation, Quaternion.LookRotation(flat.normalized), 720f * dt);
        }

        /// <summary>
        /// 連携の手と手の間で、攻撃の最短間隔（`MonsterAI.m_minAttackInterval`・ヴリコラカスは 3秒）を待たせない。
        /// 🔴 待たせると、手招きで引き寄せた相手が 3秒 のうちに離れて、平手が空を切る。
        /// </summary>
        public static void KeepComboFlowing(MonsterAI ai, Humanoid h)
        {
            if (h.InAttack() || !Combo.IsRunning(h)) return;
            if (_sinceAttack(h) < ai.m_minAttackInterval) _sinceAttack(h) = ai.m_minAttackInterval;
        }

        // ---- 冥府の手招き: 当たりの瞬間に、前方の扇の相手を目の前へ引き寄せる ----

        /// <summary>
        /// 引き寄せは押し出し（`Character.ApplyPushback`）を逆向きに当てて出す。押し出しの間、相手は押される向きへ秒速 20m 以上で動き、
        /// 押し出しは毎秒 100 ずつ減る（`AddPushbackForce`・`UpdatePushback`）。動く距離は 押し出し × 2.5 ÷ 体の重さ ÷ 5 なので、
        /// 動かしたい距離 d には 押し出し = 2 × d × 体の重さ を当てる（プレイヤーの体の重さは 10・鎧の補正で少し短くなる）。
        /// 押し出しは相手の端末（持ち主）で当たるので、マルチでも相手の画面で引き寄せられる。
        /// </summary>
        public static void Beckon(Humanoid boss)
        {
            Vector3 origin = boss.GetCenterPoint();
            Transform tr = boss.transform;
            if (CallFx != null) CallFx.Create(origin, tr.rotation);
            float reach = ServerConfig.GetFloat("vkBkR", VrykolathasConfig.BeckonRange.Value);
            float half = ServerConfig.GetFloat("vkBkA", VrykolathasConfig.BeckonHalfAngle.Value);
            float stop = ServerConfig.GetFloat("vkBkStop", VrykolathasConfig.BeckonStop.Value);
            Vector3 fwd = tr.forward; fwd.y = 0f; fwd.Normalize();

            // 当てる相手はプレイヤー。戦わせる検査（94_CombatProbe）の的は骸骨の身代わりなので、それも数える
            var targets = new List<Character>();
            foreach (Player p in Player.GetAllPlayers()) if (p != null) targets.Add(p);
            if (CombatProbe.Target != null && !targets.Contains(CombatProbe.Target)) targets.Add(CombatProbe.Target);
            int n = 0;
            var seen = new List<string>();
            foreach (Character c in targets)
            {
                if (c == null || c.IsDead()) continue;
                Vector3 to = c.transform.position - tr.position;
                float dy = to.y;
                to.y = 0f;
                float dist = to.magnitude;
                float ang = dist > 0.01f ? Vector3.Angle(fwd, to) : 0f;
                seen.Add($"{ServerConfig.Num(dist)}m/{ServerConfig.Num(ang)}°/高さ{ServerConfig.Num(dy)}");
                if (dist > reach || ang > half || Mathf.Abs(dy) > 10f) continue;
                Rigidbody rb = c.GetComponent<Rigidbody>();
                float mass = rb != null && rb.mass > 0f ? rb.mass : 10f;
                var hit = new HitData();
                hit.m_damage.m_spirit = VrykolathasConfig.BeckonSpirit.Value;
                hit.m_point = c.GetCenterPoint();
                hit.m_dir = dist > 0.01f ? -to.normalized : -fwd;   // 🔴 ヴリコラカスの方へ押す＝引き寄せ
                hit.m_pushForce = 2f * Mathf.Max(0f, dist - stop) * mass;
                hit.m_dodgeable = true;    // 招く瞬間に回避すれば外れる
                hit.m_blockable = false;   // 盾では受けられない（魔法の鎖）
                hit.m_ranged = true;
                hit.m_hitType = HitData.HitType.EnemyHit;
                hit.m_statusEffectHash = ChainHash;
                hit.m_itemLevel = 1;
                hit.SetAttacker(boss);
                c.Damage(hit);
                n++;
            }
            Plugin.Log.LogInfo($"[Everheim/ヴリコラカス] 冥府の手招き（招く瞬間）: 扇（{ServerConfig.Num(reach)}m・左右 {ServerConfig.Num(half)}°）の {n} 人を中心から {ServerConfig.Num(stop)}m まで引き寄せた" +
                               $"（相手の水平の距離/正面からの角度/高さ: {(seen.Count > 0 ? string.Join(", ", seen.ToArray()) : "-")}）");
        }

        /// <summary>冥府の呼び声（段階の合図）を撃った印を、撃った瞬間に残す（大骨の咆哮と同じ。連携の側の印に頼らない）。</summary>
        public static void MarkCalled(Humanoid boss)
        {
            ZNetView nv = boss.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid() || !nv.IsOwner() || nv.GetZDO().GetBool(Profile.OpenedZdo, false)) return;
            nv.GetZDO().Set(Profile.OpenedZdo, true);
            Plugin.Log.LogInfo($"[Everheim/ヴリコラカス] 段階の合図（冥府の呼び声）を撃った印を残した（体力 {ServerConfig.Num(boss.GetHealthPercentage() * 100f)}%・以後、合図としては撃たない）。");
        }

        private static float Flat(Vector3 v) { v.y = 0f; return v.magnitude; }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_Vrykolathas
    {
        // 🔴 Monstrum（CreatureManager）が技と落とし物を作り終えた後に走らせる
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ZNetScene __instance)
        {
            try { VrykolathasFight.Build(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/ヴリコラカス] 組み立てで例外: {e}"); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_Vrykolathas
    {
        private static void Postfix(ObjectDB __instance) { try { VrykolathasFight.Register(__instance); } catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/ヴリコラカス] 弱体の登録で例外: {e.Message}"); } }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ObjectDB_CopyOtherDB_Vrykolathas
    {
        private static void Postfix(ObjectDB __instance) { try { VrykolathasFight.Register(__instance); } catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/ヴリコラカス] 弱体の登録で例外: {e.Message}"); } }
    }

    /// <summary>氷の三連は第2段階だけ（段の境はサーバーの値で決まるので、prefab の体力の欄ではなくここで見る）。</summary>
    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.CanUseAttack))]
    public static class BaseAI_CanUseAttack_Vrykolathas
    {
        private static void Postfix(Character ___m_character, ItemDrop.ItemData item, ref bool __result)
        {
            try
            {
                if (!__result || item == null || item.m_shared == null || item.m_shared.m_name != VrykolathasFight.VolleyLabel) return;
                if (!VrykolathasConfig.On() || !VrykolathasFight.Phase2(___m_character)) __result = false;
            }
            catch (Exception e) { FirstN.Log("vk_gate_err", 3, "[Everheim/ヴリコラカス] 氷の三連の門で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(MonsterAI), "UpdateAI")]
    public static class MonsterAI_UpdateAI_Vrykolathas
    {
        private static void Postfix(MonsterAI __instance, float dt)
        {
            try
            {
                if (!NameCache.Starts(__instance, VrykolathasFight.Prefab) || !VrykolathasConfig.On()) return;
                Humanoid h = __instance.GetComponent<Humanoid>();
                if (h == null) return;
                VrykolathasFight.Glide(__instance, h, dt);
                VrykolathasFight.KeepComboFlowing(__instance, h);
            }
            catch (Exception e) { FirstN.Log("vk_ai_err", 3, "[Everheim/ヴリコラカス] 急降下の滑り込みで落ちた: " + e.Message); }
        }
    }

    /// <summary>冥府の手招きの引き寄せ（当たりの瞬間＝呼び寄せの動きの当たりの合図）。</summary>
    [HarmonyPatch(typeof(Attack), "DoAreaAttack")]
    public static class Attack_DoAreaAttack_VrykolathasBeckon
    {
        private static void Postfix(Humanoid ___m_character, ItemDrop.ItemData ___m_weapon)
        {
            try
            {
                if (___m_weapon == null || ___m_weapon.m_shared == null || ___m_weapon.m_shared.m_name != VrykolathasFight.BeckonLabel) return;
                if (!VrykolathasConfig.On() || !VrykolathasFight.IsVryk(___m_character)) return;
                VrykolathasFight.Beckon(___m_character);
            }
            catch (Exception e) { FirstN.Log("vk_beckon_err", 3, "[Everheim/ヴリコラカス] 冥府の手招きで落ちた: " + e.Message); }
        }
    }

    /// <summary>冥府の呼び声（段階の合図）を撃った瞬間に印を残す。</summary>
    [HarmonyPatch(typeof(Attack), "OnAttackTrigger")]
    public static class Attack_OnAttackTrigger_VrykolathasCall
    {
        private static void Postfix(Humanoid ___m_character, ItemDrop.ItemData ___m_weapon)
        {
            try
            {
                if (___m_weapon == null || ___m_weapon.m_shared == null || ___m_weapon.m_shared.m_name != VrykolathasFight.CallLabel) return;
                if (!VrykolathasFight.IsVryk(___m_character)) return;
                VrykolathasFight.MarkCalled(___m_character);
            }
            catch (Exception e) { FirstN.Log("vk_call_err", 3, "[Everheim/ヴリコラカス] 冥府の呼び声の印で落ちた: " + e.Message); }
        }
    }
}
