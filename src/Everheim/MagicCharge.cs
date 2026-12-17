using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// 魔法を「溜めて撃つ」にする（2026-11-23 作者
    /// 「私はEverheimのすべての魔法をこの貯めて撃つという仕組みにしたいです。」・DECISIONS を `溜めて撃つ` で Grep・設計は docs/design/magic_charge_poc.md）。
    ///
    /// やること: 属性魔法・血の魔法の武器の主攻撃に、バニラの弓の引き絞り（Attack.m_bowDraw）を付ける。
    ///   押し続けて溜め、離して撃つ。溜めの時間は Lerp(秒, 秒×0.2, スキル)（ゲーム本体の式）。攻撃の魔法の基本は 2秒
    ///   （作者「貯める時間は何もなしで基本が2秒」）。便利な魔法・逃げる呪文ほど長い（作者「便利になるものほど長くでもいい」）。
    ///   溜めの割合はダメージ（×割合）・命中のぶれ・弾の速さに効く（Attack の弾を撃つ処理）。
    ///   品の名前ではなくスキルの種類で拾うので、後から入れる魔法 mod の杖も従う。
    ///
    /// 見た目（MagicChargePose・MagicChargeGlow・下の Hud の後置き）:
    ///   ・構え: バニラの Animator に残っている上半身だけの溜めのステート（upperbody.staff_charge_start）へ、自作の構えのクリップを差し込む。
    ///     両手の杖＝両手で握りしめて前に構える（mc2h）／片手の杖＝少し内へ倒して指揮者のように構える（mc1h）。上半身だけなので脚はいつもの歩き。
    ///   ・杖が属性の色に光る（溜まるほど明るい）。照準の円はエイトルのゲージと同じ色。
    ///
    /// 手当て（引き絞りを付けると壊れるもの）:
    ///   ・副次攻撃: Player.PlayerAttackInput は m_bowDraw の武器だと副次攻撃の入力を読まない → 後置きで読む。
    ///   ・敵が同じ杖を持つとき: Humanoid.GetAttackDrawPercentage が 0 を返してダメージが 0 になる → 敵は常に 1。
    ///   ・押しっぱなしで撃ち続ける攻撃（m_loopingAttack）は、離した瞬間に止まるので溜めにしない。
    ///   ・込める呪文（MagicRevamp）ごとの長さ: ゲーム本体は杖の側の値でしか計らない → 溜めの割合の後置きで、込めた呪文の倍率で割り直す。
    /// </summary>
    internal static class MagicChargeConfig
    {
        public const string Section = "295_MagicCharge";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> DrawSeconds;
        public static ConfigEntry<float> EitrPerSecond;
        public static ConfigEntry<float> BowMinVelocity;
        public static ConfigEntry<float> BowMinAccuracy;
        public static ConfigEntry<bool> MidCharge;
        public static ConfigEntry<bool> HoldEffectFromCast;
        public static ConfigEntry<float> UtilityMultiplier;
        public static ConfigEntry<string> Overrides;
        public static ConfigEntry<string> Excluded;
        public static ConfigEntry<string> SpellRules;
        public static ConfigEntry<string> SpellSeconds;
        public static ConfigEntry<bool> Pose;
        public static ConfigEntry<float> PoseFadeIn;
        public static ConfigEntry<float> PoseFadeOut;
        public static ConfigEntry<bool> Glow;
        public static ConfigEntry<float> GlowStrength;
        public static ConfigEntry<bool> CrosshairEitrColor;
        public static ConfigEntry<bool> PoseSway;
        public static ConfigEntry<bool> AimAtCrosshair;
        public static ConfigEntry<bool> MagicOverGuard;
        public static ConfigEntry<bool> SpellCast;
        public static ConfigEntry<float> SpellBaseSeconds;
        public static ConfigEntry<float> SpellSpread;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "属性魔法・血の魔法の武器の主攻撃を「押し続けて溜め、離して撃つ」にする。false で元の撃ち方。");
            DrawSeconds = config.Bind(Section, "DrawSeconds", 2f,
                "攻撃の魔法を溜め切るまでの秒数（スキル0・補正なしのとき）。スキル100でこの5分の1（ゲーム本体の式）。");
            // 2026-11-30 作者「1に下げる」（溜めの分は最大 8→4）。既存の cfg の 2 が残らないよう、名前を替えた（元は EitrPerSecond）
            EitrPerSecond = config.Bind(Section, "DrawEitrPerSecond", 1f,
                "溜めている間に1秒ごとに減るエイトル（撃つときの消費は別に今までどおり払う）。");
            // 2026-11-30 作者「最大まで貯めないと、狙ったところに飛ばないようにしよう。弓と同じ仕組みを採用しよう。」
            // 既存の cfg の 0.4・15 が残らないよう、名前を替えた（元は MinVelocityRatio・MinAccuracyDegrees）。既定はバニラの弓の m_projectileVelMin・m_projectileAccuracyMin
            BowMinVelocity = config.Bind(Section, "BowMinVelocity", 2f,
                "溜めずに撃ったときの弾の速さ（m/秒）。バニラの弓は 2。溜めるほど元の速さへ近づく（弓と同じ式）。");
            BowMinAccuracy = config.Bind(Section, "BowMinAccuracy", 20f,
                "溜めずに撃ったときの散り（度）。バニラの弓は 20。溜めるほど元の散りへ近づく（弓と同じ式＝溜めの割合の平方根）。");
            MidCharge = config.Bind(Section, "MidCharge", true,
                "溜めの杖の中ボタンの副次の呪文（ダメージのある物）も、押して溜め・離して撃つ。false で押した瞬間に満額で撃つ。");
            HoldEffectFromCast = config.Bind(Section, "HoldEffectFromCast", true,
                "溜め始めの光と音に、その杖の撃つときの光と音を使う（杖に溜め始めの効果が無いときだけ）。");
            UtilityMultiplier = config.Bind(Section, "UtilityMultiplier", 2f,
                "便利な魔法（ダメージの無い品＝召喚の杖など）の溜めは攻撃の何倍か。");
            Overrides = config.Bind(Section, "Overrides", "StaffShield=5",
                "品ごとの溜めの秒数（スキル0）の上書き。「prefab名=秒」をカンマ区切り。上の2つより勝つ。");
            Excluded = config.Bind(Section, "Excluded", "StaffIceShards",
                "溜めにしない品（prefab 名・カンマ区切り）。押しっぱなしで撃ち続ける連射の杖など。");
            SpellRules = config.Bind(Section, "SpellRules",
                "portal=5,recall=5,comfort=3,repair=3,shield=2.5,cleanse=2,demist=2,sail=2,wind=2,summon=2,heal=1.5,dig=1.5,wood=1.5",
                "込める呪文（MagicRevamp の呪文＝矢と同じ「込める弾」）ごとの溜めの倍率。「呪文の prefab 名に含まれる語=倍」をカンマ区切り。先に書いた語が勝つ。どれにも当たらない呪文は、ダメージがあれば 1倍（攻撃の呪文）、無ければ UtilityMultiplier 倍（召喚など）。");
            Pose = config.Bind(Section, "Pose", true,
                "溜めている間、構えの動きを出す（両手の杖＝両手で握って前に構える／片手の杖＝少し内へ倒して指揮者のように構える）。上半身だけの動きなので、脚はいつもの歩きのまま。");
            PoseFadeIn = config.Bind(Section, "PoseFadeIn", 0.28f, "構えへ入るときの混ぜの秒数。");
            PoseFadeOut = config.Bind(Section, "PoseFadeOut", 0.14f, "離して撃つ動きへ抜けるときの混ぜの秒数。");
            Glow = config.Bind(Section, "Glow", true,
                "溜めている間、杖を属性の色に光らせる（火＝橙・氷＝水色・雷＝黄・毒＝緑・霊＝白・血の魔法＝赤・それ以外＝エイトルの色）。溜まるほど明るい。");
            GlowStrength = config.Bind(Section, "GlowStrength", 1f, "杖の光の強さの倍率。");
            CrosshairEitrColor = config.Bind(Section, "CrosshairEitrColor", true,
                "溜めの照準の円を、エイトルのゲージと同じ色にする（弓は黄色のまま）。");
            // 2026-11-23 作者「魔法を詠唱しているとき、なんか杖がぴくぴくしている。」→ 構えの動き（2.4秒の繰り返しで杖の先が揺れる）を止めた形にする
            PoseSway = config.Bind(Section, "PoseSway", false,
                "溜めの構えの間、杖の先を揺らす（構えの動きの繰り返しをそのまま流す）。false で構えた形のまま止める。");
            // 2026-11-23 作者「カーソル通りに飛ばない。最大詠唱でも少し上に向かって飛んでしまう。」→ 弾を照準の真ん中が指す所へ向け、弾の重さと空気の抵抗も見込む
            AimAtCrosshair = config.Bind(Section, "AimAtCrosshair", true,
                "魔法（元素魔法・血の魔法）の弾を、照準の真ん中が指している所へ飛ばす（弾が落ちる分も見込む）。false でゲーム本体のまま（目の向きと平行に、杖の打ち上げの角度を足して撃つ）。");
            // 2026-11-26 作者「ガードと溜めが重なるのが問題なので…まあ今のところは、ガードより魔法優先するっていう仕組みでいいよ。」
            MagicOverGuard = config.Bind(Section, "MagicOverGuard", true,
                "溜めの杖を持っている間は、ガードより魔法を先にする（攻撃のボタンを押している間と溜めている間はガードしない。ガード中に攻撃のボタンを押すと、離さずにそのまま溜めへ移る）。false でゲーム本体のまま（ガードが勝ち、溜めはガードの間 毎こま切られる）。");
            // 2026-11-27 作者「1.杖によって詠唱速度を変えるのではなく、詠唱速度は魔法によって変えて、固定で4秒とかにして、そこからDADみたいな知識ステータスや知恵スキル、武器や防具やアクセサリーの詠唱速度%などが関与して速くなっていくという方式にしたい。」
            SpellCast = config.Bind(Section, "SpellCast", true,
                "溜め（詠唱）の長さを、杖ではなく撃つ魔法で決める（右クリックの魔法も同じ式）。長さ＝魔法の基本の秒数 ÷（1＋詠唱速度の合計）。合計＝スキル・知識・装備・エンチャントの足し算（CastSpeed.cs）。false で今までの杖ごとの長さ。");
            SpellBaseSeconds = config.Bind(Section, "SpellBaseSeconds", 4f,
                "攻撃の魔法の基本の詠唱の秒数（スキル0・詠唱の速さの上乗せ無しのとき）。");
            // 2026-12-06 作者「コンフォートを大きくナーフすべきじゃない？…使用するためにも詠唱速度ないと時間めっちゃ必要にしよう。」
            SpellSeconds = config.Bind(Section, "SpellSeconds", "comfort=40",
                "込める呪文ごとの詠唱の基本の秒数（スキル0・詠唱の速さの上乗せ無し）。「呪文の prefab 名に含まれる語=秒」をカンマ区切り。SpellRules・火力の秒数より勝ち、詠唱の速さの合計で割られる。");
            SpellSpread = config.Bind(Section, "SpellSpread", 0.5f,
                "便利な魔法・呪文の倍率（UtilityMultiplier・SpellRules）を、基本の秒数へどれだけ効かせるか。1 で倍率のまま、0.5 で倍率の伸びを半分（×2 の魔法は 1.5倍＝6秒）。");
        }

        public static Dictionary<string, float> OverrideMap()
        {
            var d = new Dictionary<string, float>();
            foreach (string part in (Overrides?.Value ?? "").Split(','))
            {
                string[] kv = part.Split('=');
                if (kv.Length == 2 && float.TryParse(kv[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
                    d[kv[0].Trim()] = v;
            }
            return d;
        }

        private static string _rulesSrc;
        private static List<KeyValuePair<string, float>> _rules = new List<KeyValuePair<string, float>>();

        /// <summary>呪文の prefab 名 → 溜めの倍率（SpellRules）。</summary>
        public static float SpellMultiplier(string ammoPrefab) => SpellRule(ammoPrefab) ?? 1f;

        /// <summary>呪文の prefab 名に当たる語があればその倍率、無ければ null。</summary>
        public static float? SpellRule(string ammoPrefab)
        {
            string src = SpellRules?.Value ?? "";
            if (src != _rulesSrc)
            {
                _rulesSrc = src;
                _rules = new List<KeyValuePair<string, float>>();
                foreach (string part in src.Split(','))
                {
                    string[] kv = part.Split('=');
                    if (kv.Length == 2 && kv[0].Trim().Length > 0
                        && float.TryParse(kv[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && v > 0f)
                        _rules.Add(new KeyValuePair<string, float>(kv[0].Trim(), v));
                }
            }
            if (string.IsNullOrEmpty(ammoPrefab)) return null;
            foreach (KeyValuePair<string, float> r in _rules)
                if (ammoPrefab.IndexOf(r.Key, StringComparison.OrdinalIgnoreCase) >= 0) return r.Value;
            return null;
        }

        private static string _secsSrc;
        private static List<KeyValuePair<string, float>> _secs = new List<KeyValuePair<string, float>>();

        /// <summary>呪文の prefab 名に当たる語があれば、その詠唱の基本の秒数（SpellSeconds）。無ければ null。</summary>
        public static float? SpellSecondsRule(string ammoPrefab)
        {
            string src = SpellSeconds?.Value ?? "";
            if (src != _secsSrc)
            {
                _secsSrc = src;
                _secs = new List<KeyValuePair<string, float>>();
                foreach (string part in src.Split(','))
                {
                    string[] kv = part.Split('=');
                    if (kv.Length == 2 && kv[0].Trim().Length > 0
                        && float.TryParse(kv[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && v > 0f)
                        _secs.Add(new KeyValuePair<string, float>(kv[0].Trim(), v));
                }
            }
            if (string.IsNullOrEmpty(ammoPrefab)) return null;
            foreach (KeyValuePair<string, float> r in _secs)
                if (ammoPrefab.IndexOf(r.Key, StringComparison.OrdinalIgnoreCase) >= 0) return r.Value;
            return null;
        }

        public static HashSet<string> ExcludedSet() =>
            new HashSet<string>((Excluded?.Value ?? "").Split(',').Select(s => s.Trim()).Where(s => s.Length > 0));
    }

    internal static class MagicCharge
    {
        // 書き換えた共有データ（ItemData.m_shared は prefab と手持ちの品で同じ実体）。
        private static readonly HashSet<ItemDrop.ItemData.SharedData> Charged = new HashSet<ItemDrop.ItemData.SharedData>();
        private static string _lastReport;

        public static bool IsCharged(ItemDrop.ItemData item) =>
            item != null && item.m_shared != null && Charged.Contains(item.m_shared);

        internal static bool IsMagic(Skills.SkillType s) =>
            s == Skills.SkillType.ElementalMagic || s == Skills.SkillType.BloodMagic;

        /// <summary>
        /// 便利な魔法か（守る・呼ぶ・暮らし）。品のダメージが0でも、ダメージが弾や弾の当たった所の範囲（Aoe）にある杖は攻撃。
        /// 込める呪文で中身が決まる杖（m_ammoType あり）は、杖の側では攻撃として扱い、呪文ごとの倍率（SpellRules）で長くする。
        /// </summary>
        internal static bool IsUtility(ItemDrop.ItemData.SharedData s)
        {
            if (!string.IsNullOrEmpty(s.m_ammoType)) return false;
            if (s.m_damages.GetTotalDamage() > 0f) return false;
            GameObject proj = s.m_attack.m_attackProjectile;
            if (proj == null) return true;
            if (HasDamage(proj)) return false;
            Projectile pr = proj.GetComponent<Projectile>();
            if (pr != null && pr.m_spawnOnHit != null && HasDamage(pr.m_spawnOnHit)) return false;
            return true;
        }

        /// <summary>込めた呪文の溜めの倍率。語の決まり（SpellRules）＞ ダメージの無い呪文（召喚など）は便利の倍率 ＞ 1倍。</summary>
        internal static float SpellMultiplierOf(ItemDrop.ItemData.SharedData ammo, string prefab)
        {
            float? rule = MagicChargeConfig.SpellRule(prefab);
            if (rule.HasValue) return rule.Value;
            if (ammo == null) return 1f;
            if (ammo.m_damages.GetTotalDamage() > 0f) return 1f;
            GameObject proj = ammo.m_attack != null ? ammo.m_attack.m_attackProjectile : null;
            if (proj != null)
            {
                if (HasDamage(proj)) return 1f;
                Projectile pr = proj.GetComponent<Projectile>();
                if (pr != null && pr.m_spawnOnHit != null && HasDamage(pr.m_spawnOnHit)) return 1f;
            }
            return MagicChargeConfig.UtilityMultiplier.Value;
        }

        /// <summary>
        /// 副次の呪文の仮の杖（MagicCast.VirtualSecondary）の主攻撃を、溜めの攻撃にする（写しにだけ入れる。元の杖の副次攻撃は触らない）。
        /// 2026-11-30 作者「最大貯めまでしないと威力が弱くなるのが反映されていない魔法がある。」（漏れの A）
        /// </summary>
        internal static void MakeCharged(ItemDrop.ItemData.SharedData copy, Attack source)
        {
            copy.m_attack = source;
            if (MagicChargeConfig.Enabled == null || !MagicChargeConfig.Enabled.Value || source == null || !IsMagic(copy.m_skillType)) return;
            Attack a = source.Clone();
            a.m_bowDraw = true;
            a.m_drawDurationMin = MagicChargeConfig.DrawSeconds.Value;
            a.m_drawEitrDrain = MagicChargeConfig.EitrPerSecond.Value;
            a.m_drawStaminaDrain = 0f;
            a.m_drawAnimationState = MagicChargeConfig.Pose.Value ? MagicChargePose.BoolName : "";
            a.m_drawVelocityCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f);
            a.m_projectileVelMin = ChargeRatioRule.VelMin(a.m_projectileVel, 0f, MagicChargeConfig.BowMinVelocity.Value);
            a.m_projectileAccuracyMin = ChargeRatioRule.AccMin(a.m_projectileAccuracy, 0f, MagicChargeConfig.BowMinAccuracy.Value);
            copy.m_attack = a;
            Charged.Add(copy);
        }

        private static bool HasDamage(GameObject go)
        {
            foreach (Projectile p in go.GetComponentsInChildren<Projectile>(true))
                if (p.m_damage.GetTotalDamage() > 0f) return true;
            foreach (Aoe x in go.GetComponentsInChildren<Aoe>(true))
                if (x.m_damage.GetTotalDamage() > 0f) return true;
            return false;
        }

        public static void Apply(string origin)
        {
            if (MagicChargeConfig.Enabled == null || !MagicChargeConfig.Enabled.Value) return;
            if (ObjectDB.instance == null || ObjectDB.instance.m_items == null || ObjectDB.instance.m_items.Count == 0) return;

            HashSet<string> excluded = MagicChargeConfig.ExcludedSet();
            Dictionary<string, float> overrides = MagicChargeConfig.OverrideMap();
            var done = new List<string>();
            var skipped = new List<string>();
            var ammoTypes = new HashSet<string>();
            foreach (GameObject go in ObjectDB.instance.m_items)
            {
                ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
                ItemDrop.ItemData.SharedData s = drop?.m_itemData?.m_shared;
                if (s == null || s.m_attack == null || !IsMagic(s.m_skillType)) continue;
                if (s.m_itemType == ItemDrop.ItemData.ItemType.Ammo) continue;   // 呪文そのもの（込める弾）は武器ではない

                Attack a = s.m_attack;
                string why = null;
                if (excluded.Contains(go.name)) why = "一覧で除外";
                else if (a.m_loopingAttack) why = "押しっぱなしで撃ち続ける";
                else if (a.m_requiresReload) why = "装填式";
                else if (string.IsNullOrEmpty(a.m_attackAnimation)) why = "主攻撃が無い";
                else if (a.m_bowDraw && !Charged.Contains(s)) why = "元から溜め";
                if (why != null) { skipped.Add(go.name + "(" + why + ")"); continue; }

                a.m_bowDraw = true;
                // 溜めの長さ: 品ごとの上書き ＞ 便利な魔法（ダメージ無し）は倍 ＞ 攻撃の魔法の基準
                bool utility = IsUtility(s);
                float secs = overrides.TryGetValue(go.name, out float ov) ? ov
                    : MagicChargeConfig.DrawSeconds.Value * (utility ? MagicChargeConfig.UtilityMultiplier.Value : 1f);
                a.m_drawDurationMin = secs;
                a.m_drawEitrDrain = MagicChargeConfig.EitrPerSecond.Value;
                a.m_drawStaminaDrain = 0f;
                // 構え: バニラの上半身の溜めのステートの合図（Bool）。ゲーム本体が溜めの間これを立て、ZSyncAnimation が全員の画面へ配る。
                a.m_drawAnimationState = MagicChargeConfig.Pose.Value ? MagicChargePose.BoolName : "";
                a.m_drawVelocityCurve = AnimationCurve.Linear(0f, 0f, 1f, 1f);
                a.m_projectileVelMin = ChargeRatioRule.VelMin(a.m_projectileVel, 0f, MagicChargeConfig.BowMinVelocity.Value);   // 撃つときに込めた弾の分も合わせ直す（ChargeRatio.OnBurst）
                a.m_projectileAccuracyMin = ChargeRatioRule.AccMin(a.m_projectileAccuracy, 0f, MagicChargeConfig.BowMinAccuracy.Value);
                if (MagicChargeConfig.HoldEffectFromCast.Value
                    && (s.m_holdStartEffect == null || !s.m_holdStartEffect.HasEffects())
                    && a.m_startEffect != null && a.m_startEffect.HasEffects())
                {
                    s.m_holdStartEffect = a.m_startEffect;
                }
                Charged.Add(s);
                if (!string.IsNullOrEmpty(s.m_ammoType)) ammoTypes.Add(s.m_ammoType);
                bool two = MagicChargePose.IsTwoHanded(s);
                bool sec = s.m_secondaryAttack != null && !string.IsNullOrEmpty(s.m_secondaryAttack.m_attackAnimation);
                done.Add($"{go.name}({secs:0.##}秒・{(two ? "両手" : "片手")}・{MagicChargeGlow.ElementName(drop.m_itemData)}" +
                    $"{(sec ? "・副あり" : "")}{(string.IsNullOrEmpty(s.m_ammoType) ? "" : "・弾=" + s.m_ammoType)}{(utility ? "・便利" : "")}" +
                    $"{(a.m_attackType != Attack.AttackType.Projectile ? "・" + a.m_attackType : "")})");
            }

            // 込める呪文ごとの溜めの倍率（MagicRevamp の呪文）
            var spells = new List<string>();
            foreach (GameObject go in ObjectDB.instance.m_items)
            {
                ItemDrop.ItemData.SharedData s = go != null ? go.GetComponent<ItemDrop>()?.m_itemData?.m_shared : null;
                if (s == null || string.IsNullOrEmpty(s.m_ammoType) || !ammoTypes.Contains(s.m_ammoType)) continue;
                if (s.m_itemType != ItemDrop.ItemData.ItemType.Ammo && s.m_itemType != ItemDrop.ItemData.ItemType.AmmoNonEquipable) continue;
                spells.Add($"{go.name}×{SpellMultiplierOf(s, go.name).ToString("0.##", CultureInfo.InvariantCulture)}");
            }

            string body = $": 溜めにした {done.Count} 品: {string.Join(",", done)} / 溜めにしない {skipped.Count} 品: {string.Join(",", skipped)}" +
                          $" / 込める呪文 {spells.Count} 個: {string.Join(",", spells)}";
            if (body != _lastReport)
            {
                _lastReport = body;
                Plugin.Log.LogInfo("[MagicCharge] " + origin + body);
            }
        }

        /// <summary>
        /// 詠唱の秒数（ゲームの外で試験する）。baseSecs: 魔法の基本の秒数（上書きがあればその秒数）。mult: 便利・呪文の倍率（上書きのときは 1）。
        /// spread: 倍率の効かせ方。castSpeed: 1＋詠唱速度の合計（スキルの分もここに入っている）。
        /// 杖は引数に入らない（同じ魔法なら、どの杖で撃っても同じ長さ）。
        /// </summary>
        internal static float CastSeconds(float baseSecs, float mult, float spread, float castSpeed)
        {
            float m = 1f + (Mathf.Max(0f, mult) - 1f) * Mathf.Clamp01(spread);
            return Mathf.Max(0.05f, baseSecs) * Mathf.Max(0.1f, m) / Mathf.Max(0.5f, castSpeed);
        }

        /// <summary>魔法の基本の秒数と倍率（id＝魔法の ID＝元の杖か巻物の prefab 名）。上書き（Overrides）は秒数そのもので倍率 1。</summary>
        internal static void SpellBase(string id, ItemDrop.ItemData.SharedData shared, bool scroll, out float secs, out float mult)
        {
            secs = MagicChargeConfig.SpellBaseSeconds.Value;
            mult = 1f;
            if (!string.IsNullOrEmpty(id) && MagicChargeConfig.OverrideMap().TryGetValue(id, out float ov)) { secs = ov; return; }
            if (scroll && MagicChargeConfig.SpellSecondsRule(id) is float fixedSecs) { secs = fixedSecs; return; }   // 2026-12-06 コンフォート 40 秒
            // 攻撃の魔法は1発の火力で決める（2026-11-27 作者「詠唱速度は単発火力が高ければ高いほど長くなるようにして。基準は4秒ね。」・MagicPower.PowerSeconds）
            if (MagicPower.TryBaseSeconds(id, out float ps)) { secs = ps; return; }
            if (scroll) { mult = SpellMultiplierOf(shared, id); return; }
            float? rule = MagicChargeConfig.SpellRule(id);
            if (rule.HasValue) mult = rule.Value;
            else if (shared != null && shared.m_attack != null && IsUtility(shared)) mult = MagicChargeConfig.UtilityMultiplier.Value;
        }

        /// <summary>この人がいま溜めている魔法の詠唱の秒数。魔法が分からなければ手の品の魔法で。</summary>
        internal static float CastSecondsOf(Humanoid h, ItemDrop.ItemData w)
        {
            string id = null; ItemDrop.ItemData.SharedData shared = null; bool scroll = false;
            Player p = h as Player;
            MagicSpell spell = p != null && MagicConfig.On ? MagicCast.CurrentSpell(p) : null;
            if (spell != null) { id = spell.Info.Id; shared = spell.Shared; scroll = spell.Info.Kind == MagicSpellKind.Scroll; }
            else if (!string.IsNullOrEmpty(w.m_shared.m_ammoType))
            {
                ItemDrop.ItemData ammo = AmmoOf(h, w);
                if (ammo != null) { id = ammo.m_dropPrefab != null ? ammo.m_dropPrefab.name : null; shared = ammo.m_shared; scroll = true; }
            }
            if (shared == null)
            {
                ItemDrop.ItemData held = MagicCast.IsVirtual(w) ? (MagicCast.HeldOf(w) ?? w) : w;
                id = held.m_dropPrefab != null ? held.m_dropPrefab.name : null; shared = held.m_shared;
            }
            SpellBase(id, shared, scroll, out float secs, out float mult);
            return CastSeconds(secs, mult, MagicChargeConfig.SpellSpread.Value, MagicTuning.CastSpeed(h, w.m_shared.m_skillType));
        }

        private static readonly HashSet<string> Reported = new HashSet<string>();
        public static void Report(string where, Exception e)
        {
            if (Reported.Add(where)) Plugin.Log.LogError($"[MagicCharge] {where} で例外（以後この箇所は記録しない）: {e}");
        }

        internal static readonly AccessTools.FieldRef<Humanoid, float> DrawTime =
            AccessTools.FieldRefAccess<Humanoid, float>("m_attackDrawTime");
        internal static readonly AccessTools.FieldRef<Character, bool> SecondaryPressed =
            AccessTools.FieldRefAccess<Character, bool>("m_secondaryAttack");
        internal static readonly AccessTools.FieldRef<Character, bool> SecondaryHold =
            AccessTools.FieldRefAccess<Character, bool>("m_secondaryAttackHold");
        internal static readonly AccessTools.FieldRef<Character, ZSyncAnimation> ZAnim =
            AccessTools.FieldRefAccess<Character, ZSyncAnimation>("m_zanim");
        internal static readonly AccessTools.FieldRef<Humanoid, VisEquipment> Vis =
            AccessTools.FieldRefAccess<Humanoid, VisEquipment>("m_visEquipment");
        internal static readonly AccessTools.FieldRef<VisEquipment, GameObject> RightItem =
            AccessTools.FieldRefAccess<VisEquipment, GameObject>("m_rightItemInstance");
        internal static readonly AccessTools.FieldRef<VisEquipment, GameObject> LeftItem =
            AccessTools.FieldRefAccess<VisEquipment, GameObject>("m_leftItemInstance");

        /// <summary>この人が込めている呪文（無ければ null）。</summary>
        internal static ItemDrop.ItemData AmmoOf(Humanoid h, ItemDrop.ItemData w)
        {
            if (h == null || w == null || string.IsNullOrEmpty(w.m_shared.m_ammoType)) return null;
            ItemDrop.ItemData ammo = h.GetAmmoItem();
            if (ammo == null || ammo.m_shared.m_ammoType != w.m_shared.m_ammoType)
                ammo = h.GetInventory()?.GetAmmoItem(w.m_shared.m_ammoType, null);
            return ammo;
        }
    }

    /// <summary>
    /// 溜めの間の構え。バニラの Player_animator には、上半身の層（upperbody）に使われていない溜めのステートが残っている:
    ///   upperbody.None →（Bool staff_charging）→ upperbody.staff_charge_start（タグ idle・クリップ「Charge Staff Start Charge」）
    ///   （docs/research/prefabs/creatures_20261119/Player.anim.txt）。
    /// ここへ PlayerMotion の構えの差し替え（AnimatorOverrideController）で自作の構えのクリップ（mc2h / mc1h）を入れる。
    /// 上半身の層なので、脚は Base Layer の歩き・走りのまま（溜めながら歩いても足が滑らない）。
    ///
    /// 入り: バニラの遷移は混ぜ 0.05秒で急なので、Bool が立った瞬間にこちらで PoseFadeIn 秒のクロスフェードをかける。
    /// 抜け: バニラの遷移は「クリップの 0.83 まで待つ」ので、Bool が下りた瞬間にこちらで None へ PoseFadeOut 秒で抜く（撃つ動きは Base Layer で始まっている）。
    /// どちらも各自の画面で Bool の変わり目を見て行う（Bool は ZSyncAnimation が配る）。
    /// </summary>
    internal static class MagicChargePose
    {
        public const string BoolName = "staff_charging";
        public const string Layer = "upperbody";
        public const string TwoHandMotion = "mc2h";
        public const string OneHandMotion = "mc1h";
        /// <summary>差し替えるバニラのクリップ（.pmotion の replace と同じ）。</summary>
        public const string ReplaceClips = "Charge Staff Start Charge, Charge Staff Loop";

        private static readonly int BoolHash = Animator.StringToHash(BoolName);
        private static readonly int StartHash = Animator.StringToHash(Layer + ".staff_charge_start");
        private static readonly int NoneHash = Animator.StringToHash(Layer + ".None");

        public static bool IsTwoHanded(ItemDrop.ItemData.SharedData s) =>
            s.m_itemType == ItemDrop.ItemData.ItemType.TwoHandedWeapon || s.m_itemType == ItemDrop.ItemData.ItemType.TwoHandedWeaponLeft;

        /// <summary>この武器の溜めの構えの動きの名前（溜めの武器でなければ null）。PlayerMotion.GuardOf が読む。</summary>
        public static string MotionFor(ItemDrop.ItemData w)
        {
            if (MagicChargeConfig.Pose == null || !MagicChargeConfig.Pose.Value || !MagicCharge.IsCharged(w)) return null;
            return IsTwoHanded(w.m_shared) ? TwoHandMotion : OneHandMotion;
        }

        private sealed class State
        {
            public Player P;
            public Animator Anim;
            public int LayerIndex = -2;
            public bool Was;
            public float Since;
            public float LowSince = -1f;
            public int Pinned;
            public MagicChargeGlow.Instance Glow;
        }
        private static readonly Dictionary<int, State> States = new Dictionary<int, State>();

        /// <summary>構えの頭に留めた回数（試験の控え）。</summary>
        internal static int PinnedOf(Player p) => p != null && States.TryGetValue(p.GetInstanceID(), out State st) ? st.Pinned : 0;
        private static float _nextPurge;

        public static void Tick(Player p)
        {
            if (PlayerMotion.Headless || MagicChargeConfig.Enabled == null || !MagicChargeConfig.Enabled.Value) return;
            int id = p.GetInstanceID();
            if (!States.TryGetValue(id, out State st))
            {
                st = new State { P = p };
                States[id] = st;
            }
            if (st.Anim == null)
            {
                st.Anim = p.GetComponentInChildren<Animator>();
                st.LayerIndex = -2;
                if (st.Anim == null) return;
            }
            Animator anim = st.Anim;
            if (anim.runtimeAnimatorController == null) return;
            if (st.LayerIndex == -2) st.LayerIndex = anim.GetLayerIndex(Layer);

            bool now = anim.GetBool(BoolHash);
            ItemDrop.ItemData w = p.GetCurrentWeapon();
            bool local = p == Player.m_localPlayer;

            // 持ち主の画面: 溜めていないのに Bool が残ったら下ろす（溜めの途中で武器を替えた・気絶した等）
            if (local && now)
            {
                bool drawing = MagicCharge.IsCharged(w) && MagicCharge.DrawTime(p) > 0f;
                if (drawing) st.LowSince = -1f;
                else if (st.LowSince < 0f) st.LowSince = Time.time;
                else if (Time.time - st.LowSince > 0.25f)
                {
                    MagicCharge.ZAnim(p)?.SetBool(BoolName, false);
                    st.LowSince = -1f;
                    now = false;
                }
            }

            if (now && !st.Was)
            {
                st.Since = Time.time;
                if (st.LayerIndex >= 0 && anim.HasState(st.LayerIndex, StartHash))
                    anim.CrossFadeInFixedTime(StartHash, Mathf.Max(0.01f, MagicChargeConfig.PoseFadeIn.Value), st.LayerIndex, 0f);
                if (MagicChargeConfig.Glow.Value) st.Glow = MagicChargeGlow.Begin(p, w);
                FirstN.Log("mc_pose_in", 3, $"[MagicCharge] 構えに入った（{p.GetPlayerName()}・{(w?.m_dropPrefab != null ? w.m_dropPrefab.name : "?")}・動き {MotionFor(w) ?? "なし"}・層 {st.LayerIndex}・色 {MagicChargeGlow.ElementName(MagicCharge.AmmoOf(p, w) ?? w)}）");
            }
            else if (!now && st.Was)
            {
                if (st.LayerIndex >= 0)
                {
                    AnimatorStateInfo cur = anim.GetCurrentAnimatorStateInfo(st.LayerIndex);
                    bool inStart = cur.fullPathHash == StartHash
                        || (anim.IsInTransition(st.LayerIndex) && anim.GetNextAnimatorStateInfo(st.LayerIndex).fullPathHash == StartHash);
                    if (inStart && anim.HasState(st.LayerIndex, NoneHash))
                        anim.CrossFadeInFixedTime(NoneHash, Mathf.Max(0.01f, MagicChargeConfig.PoseFadeOut.Value), st.LayerIndex, 0f);
                }
                MagicChargeGlow.End(st.Glow);
                st.Glow = null;
                FirstN.Log("mc_pose_out", 3, $"[MagicCharge] 構えを抜けた（{p.GetPlayerName()}・{Time.time - st.Since:0.00}秒）");
            }
            st.Was = now;

            // 構えた形のまま止める（PoseSway=false）。クロスフェードが済んで構えのステートに居る間、クリップの頭（揺れの始まり＝構えた形）に留める。
            // 留めるので、バニラの「始め → 繰り返し」の切り替え（同じクリップの頭へ戻る）も起きない。
            if (now && !MagicChargeConfig.PoseSway.Value && st.LayerIndex >= 0 && !anim.IsInTransition(st.LayerIndex))
            {
                AnimatorStateInfo cur = anim.GetCurrentAnimatorStateInfo(st.LayerIndex);
                if (cur.fullPathHash != NoneHash && cur.normalizedTime > 0.0001f)
                {
                    anim.Play(cur.fullPathHash, st.LayerIndex, 0f);
                    st.Pinned++;
                }
            }

            if (now && st.Glow != null)
            {
                float pct = local ? p.GetAttackDrawPercentage() : Mathf.Clamp01((Time.time - st.Since) / Mathf.Max(0.1f, MagicChargeConfig.SpellCast.Value ? MagicChargeConfig.SpellBaseSeconds.Value : MagicChargeConfig.DrawSeconds.Value));
                MagicChargeGlow.Update(st.Glow, pct);
            }

            if (Time.time > _nextPurge)
            {
                _nextPurge = Time.time + 30f;
                foreach (int k in States.Where(x => x.Value.P == null).Select(x => x.Key).ToList())
                {
                    MagicChargeGlow.End(States[k].Glow);
                    States.Remove(k);
                }
            }
        }
    }

    /// <summary>溜めている間の杖の光（点の光＋杖の表面の発光）。色は属性から決める。</summary>
    internal static class MagicChargeGlow
    {
        internal sealed class Instance
        {
            public GameObject Go;
            public Light Light;
            public Color Color;
            public Renderer[] Renderers;
            public Color[] Base;   // 杖の元の発光（これより暗くしない）
            public MaterialPropertyBlock Block;
        }

        private static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");

        private static readonly Color Fire = new Color(1f, 0.45f, 0.1f);
        private static readonly Color Frost = new Color(0.45f, 0.85f, 1f);
        private static readonly Color Lightning = new Color(1f, 0.92f, 0.35f);
        private static readonly Color Poison = new Color(0.45f, 1f, 0.25f);
        private static readonly Color Spirit = new Color(0.9f, 0.95f, 1f);
        private static readonly Color Blood = new Color(1f, 0.12f, 0.12f);
        private static readonly Color EitrFallback = new Color(0.72f, 0.56f, 1f);

        private static readonly Dictionary<ItemDrop.ItemData.SharedData, string> ElementCache = new Dictionary<ItemDrop.ItemData.SharedData, string>();

        /// <summary>品の属性（火・氷・雷・毒・霊・血・無）。品・弾・弾の当たった所の範囲のダメージのうち一番大きい属性。</summary>
        public static string ElementName(ItemDrop.ItemData item)
        {
            ItemDrop.ItemData.SharedData s = item?.m_shared;
            if (s == null) return "無";
            if (ElementCache.TryGetValue(s, out string c)) return c;
            var d = new HitData.DamageTypes();
            d.Add(s.m_damages);
            GameObject proj = s.m_attack?.m_attackProjectile;
            if (proj != null)
            {
                foreach (Projectile p in proj.GetComponentsInChildren<Projectile>(true))
                {
                    d.Add(p.m_damage);
                    if (p.m_spawnOnHit != null)
                        foreach (Aoe x in p.m_spawnOnHit.GetComponentsInChildren<Aoe>(true)) d.Add(x.m_damage);
                }
                foreach (Aoe x in proj.GetComponentsInChildren<Aoe>(true)) d.Add(x.m_damage);
            }
            string best = "無";
            float max = 0f;
            void Try(float v, string n) { if (v > max) { max = v; best = n; } }
            Try(d.m_fire, "火"); Try(d.m_frost, "氷"); Try(d.m_lightning, "雷"); Try(d.m_poison, "毒"); Try(d.m_spirit, "霊");
            if (best == "無" && s.m_skillType == Skills.SkillType.BloodMagic) best = "血";
            ElementCache[s] = best;
            return best;
        }

        public static Color ColorOf(string element)
        {
            switch (element)
            {
                case "火": return Fire;
                case "氷": return Frost;
                case "雷": return Lightning;
                case "毒": return Poison;
                case "霊": return Spirit;
                case "血": return Blood;
                default: return EitrColor();
            }
        }

        private static Color? _eitr;
        /// <summary>エイトルのゲージの色（Hud の実物から読む。読めなければ薄い紫）。</summary>
        public static Color EitrColor()
        {
            if (_eitr.HasValue) return _eitr.Value;
            try
            {
                Hud hud = Hud.instance;
                if (hud == null || hud.m_eitrBarFast == null) return EitrFallback;
                Color c = EitrFallback;
                string from = "既定";
                RectTransform bar = Traverse.Create(hud.m_eitrBarFast).Field("m_bar").GetValue<RectTransform>();
                Image img = bar != null ? bar.GetComponent<Image>() : hud.m_eitrBarFast.GetComponentInChildren<Image>(true);
                if (img != null) { c = img.color; from = img.name; }
                c.a = 1f;
                _eitr = c;
                Plugin.Log.LogInfo($"[MagicCharge] エイトルのゲージの色 = #{ColorUtility.ToHtmlStringRGB(c)}（{from} から読んだ）");
                return c;
            }
            catch (Exception e) { MagicCharge.Report("EitrColor", e); _eitr = EitrFallback; return EitrFallback; }
        }

        public static Instance Begin(Player p, ItemDrop.ItemData weapon)
        {
            try
            {
                VisEquipment vis = MagicCharge.Vis(p);
                GameObject item = vis != null ? (MagicCharge.RightItem(vis) ?? MagicCharge.LeftItem(vis)) : null;
                if (item == null) return null;
                // 色: 込めた呪文に属性があればそれ、無ければ杖の属性
                string el = ElementName(MagicCharge.AmmoOf(p, weapon));
                if (el == "無") el = ElementName(weapon);
                var inst = new Instance { Color = ColorOf(el) };
                inst.Renderers = item.GetComponentsInChildren<Renderer>(false).Where(r => r is MeshRenderer || r is SkinnedMeshRenderer).ToArray();
                inst.Block = new MaterialPropertyBlock();
                inst.Base = new Color[inst.Renderers.Length];
                for (int i = 0; i < inst.Renderers.Length; i++)
                {
                    Material m = inst.Renderers[i].sharedMaterial;
                    inst.Base[i] = m != null && m.HasProperty(EmissionId) ? m.GetColor(EmissionId) : Color.black;
                }

                inst.Go = new GameObject("ev_magiccharge_glow");
                inst.Go.transform.SetParent(item.transform, false);
                inst.Go.transform.position = HeadOf(item, inst.Renderers);
                inst.Light = inst.Go.AddComponent<Light>();
                inst.Light.type = LightType.Point;
                inst.Light.color = inst.Color;
                inst.Light.shadows = LightShadows.None;
                inst.Light.range = 2f;
                inst.Light.intensity = 0f;
                return inst;
            }
            catch (Exception e) { MagicCharge.Report("Glow.Begin", e); return null; }
        }

        /// <summary>杖の頭（光らせる点）。杖が自前の光か粒を持っていればそこ、無ければ見た目の箱のうち手から一番遠い端。</summary>
        private static Vector3 HeadOf(GameObject item, Renderer[] rs)
        {
            Light l = item.GetComponentsInChildren<Light>(true).FirstOrDefault(x => x.gameObject.name != "ev_magiccharge_glow");
            if (l != null) return l.transform.position;
            ParticleSystem ps = item.GetComponentInChildren<ParticleSystem>(true);
            if (ps != null) return ps.transform.position;
            if (rs.Length == 0) return item.transform.position;
            Bounds b = rs[0].bounds;
            for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
            Vector3 hand = item.transform.position;
            Vector3 dir = b.center - hand;
            if (dir.sqrMagnitude < 0.0004f) return b.center;
            return b.center + dir.normalized * (b.extents.magnitude * 0.6f);
        }

        public static void Update(Instance g, float pct)
        {
            if (g == null || g.Go == null) return;
            float k = Mathf.Clamp01(pct) * Mathf.Max(0f, MagicChargeConfig.GlowStrength.Value);
            float pulse = pct >= 1f ? 1f + 0.18f * Mathf.Sin(Time.time * 16f) : 1f;   // 溜め切ったら脈打つ
            g.Light.intensity = (0.25f + 1.25f * k) * pulse;
            g.Light.range = 1.8f + 1.7f * k;
            Color add = g.Color * (0.15f + 2.2f * k) * pulse;
            for (int i = 0; i < g.Renderers.Length; i++)
            {
                Renderer r = g.Renderers[i];
                if (r == null) continue;
                r.GetPropertyBlock(g.Block);
                g.Block.SetColor(EmissionId, g.Base[i] + add);
                r.SetPropertyBlock(g.Block);
            }
        }

        public static void End(Instance g)
        {
            if (g == null) return;
            if (g.Renderers != null)
                foreach (Renderer r in g.Renderers)
                    if (r != null) r.SetPropertyBlock(null);
            if (g.Go != null) UnityEngine.Object.Destroy(g.Go);
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class MagicCharge_ObjectDB_Awake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try { MagicCharge.Apply("ObjectDB.Awake"); }
            catch (Exception e) { MagicCharge.Report("ObjectDB.Awake", e); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class MagicCharge_ObjectDB_CopyOtherDB
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try { MagicCharge.Apply("ObjectDB.CopyOtherDB"); }
            catch (Exception e) { MagicCharge.Report("ObjectDB.CopyOtherDB", e); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class MagicCharge_Player_OnSpawned
    {
        private static void Postfix()
        {
            try { MagicCharge.Apply("スポーン"); }
            catch (Exception e) { MagicCharge.Report("Player.OnSpawned", e); }
        }
    }

    /// <summary>構えと杖の光を、全員の体で毎フレーム合わせる（Bool の変わり目を見るだけ・軽い）。</summary>
    [HarmonyPatch(typeof(Player), "Update")]
    public static class MagicCharge_Player_Update
    {
        private static void Postfix(Player __instance)
        {
            try { MagicChargePose.Tick(__instance); }
            catch (Exception e) { MagicCharge.Report("Player.Update", e); }
        }
    }

    /// <summary>
    /// 溜めの杖でのガードと溜めの順番（2026-11-26）。
    /// 🔴 ぴくぴくの元（段B・逆コンパイルで読んだ）: 溜めの杖は m_bowDraw なので、毎こまの Player.UpdateAttackBowDraw の頭が
    ///   「m_blocking なら m_attackDrawTime=-1 にして staff_charging を下ろす」。ガード（右ボタン）と攻撃（左ボタン）を同時に押すと、
    ///   下半身の層は Staff Blocking、上半身の層は溜めの構えの入りと抜けを行き来し、さらに Humanoid.IsBlocking は「攻撃中でない」ことを見るので
    ///   ガードの合図（blocking）も上下する。V-627 は溜めの構えの中身（クリップの揺れ）だけを止めたので、この行き来には効かなかった。
    /// 直し: 溜めの杖を持っている間は、攻撃のボタンを押している間と溜めている間、ガードの入力を捨てる（m_blocking を下ろす）。
    ///   ガードから溜めへ移るときは m_attackDrawTime の -1（「離すまで溜めない」の印）を 0 に戻して、離さずに溜めへ移す。
    /// </summary>
    internal static class MagicGuardPriority
    {
        internal static readonly AccessTools.FieldRef<Character, bool> Blocking =
            AccessTools.FieldRefAccess<Character, bool>("m_blocking");

        /// <summary>
        /// 判断（ゲームの外で試験する）。戻り値: 0＝触らない／1＝ガードを下ろす／2＝ガードを下ろし、溜めの -1 を 0 に戻す。
        /// on: 設定 MagicOverGuard。charged: 溜めの杖を持っている。attackHold: 攻撃のボタンを押している。
        /// drawTime: m_attackDrawTime（-1＝離すまで溜めない・0＝溜めていない・正＝溜めている）。wasBlocking: このこまの入力の前にガードしていた。
        /// </summary>
        internal static int Decide(bool on, bool charged, bool attackHold, float drawTime, bool wasBlocking)
        {
            if (!on || !charged) return 0;
            if (!attackHold && drawTime <= 0f) return 0;                 // 魔法を使っていない間は、ガードはいつもどおり
            if (attackHold && drawTime < 0f && wasBlocking) return 2;   // ガード中に攻撃を押した → そのまま溜めへ
            return 1;
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.SetControls))]
    public static class MagicCharge_Player_SetControls
    {
        private static void Prefix(Player __instance, out bool __state)
        {
            __state = false;
            try { __state = MagicGuardPriority.Blocking(__instance); }
            catch (Exception e) { MagicCharge.Report("Player.SetControls.Prefix", e); }
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Player __instance, bool attackHold, bool __state)
        {
            try
            {
                if (__instance != Player.m_localPlayer || MagicChargeConfig.MagicOverGuard == null) return;
                int act = MagicGuardPriority.Decide(MagicChargeConfig.MagicOverGuard.Value, MagicCharge.IsCharged(__instance.GetCurrentWeapon()),
                    attackHold, MagicCharge.DrawTime(__instance), __state);
                if (act == 0) return;
                if (MagicGuardPriority.Blocking(__instance))
                {
                    MagicGuardPriority.Blocking(__instance) = false;
                    FirstN.Log("mc_guard_drop", 3, "[MagicCharge] MCGUARD_DROP ガードより魔法を先にした（溜めの杖・攻撃のボタンか溜めの最中）");
                }
                if (act == 2)
                {
                    MagicCharge.DrawTime(__instance) = 0f;
                    FirstN.Log("mc_guard_resume", 3, "[MagicCharge] MCGUARD_RESUME ガードから離さずに溜めへ移った");
                }
            }
            catch (Exception e) { MagicCharge.Report("Player.SetControls", e); }
        }
    }

    /// <summary>溜めの武器でも副次攻撃を撃てるようにする（バニラは m_bowDraw の武器だと副次の入力を読まない）。</summary>
    [HarmonyPatch(typeof(Player), "PlayerAttackInput")]
    public static class MagicCharge_Player_PlayerAttackInput
    {
        private static void Postfix(Player __instance)
        {
            try
            {
                ItemDrop.ItemData w = __instance.GetCurrentWeapon();
                if (!MagicCharge.IsCharged(w) || !w.HaveSecondaryAttack()) return;
                if (MagicCharge.DrawTime(__instance) > 0f) return;   // 溜めている途中は撃たない
                if (Everheim.MidCharge.Can(w)) return;               // 中ボタンも溜めて撃つ（ChargeRatio.cs の MidCharge）
                if (MagicCharge.SecondaryPressed(__instance) || MagicCharge.SecondaryHold(__instance))
                {
                    __instance.StartAttack(null, true);
                }
            }
            catch (Exception e) { MagicCharge.Report("Player.PlayerAttackInput", e); }
        }
    }

    /// <summary>
    /// 敵（ドヴェルグの魔術師など）が同じ杖を持つとき、溜めの割合 0＝ダメージ 0 にならないよう常に溜め切りにする。
    /// プレイヤーは、撃つ魔法で詠唱の長さを決め直す（SpellCast・2026-11-27）。切っていれば、込めた呪文の倍率（SpellRules）で割り直すだけ。
    /// </summary>
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.GetAttackDrawPercentage))]
    public static class MagicCharge_Humanoid_GetAttackDrawPercentage
    {
        private static void Postfix(Humanoid __instance, ref float __result)
        {
            try
            {
                ItemDrop.ItemData w = __instance.GetCurrentWeapon();
                if (!MagicCharge.IsCharged(w)) return;
                if (!__instance.IsPlayer()) { __result = 1f; return; }
                if (__result <= 0f) return;
                if (MagicChargeConfig.SpellCast != null && MagicChargeConfig.SpellCast.Value)
                {
                    float secs = MagicCharge.CastSecondsOf(__instance, w);
                    __result = Mathf.Clamp01(MagicCharge.DrawTime(__instance) / secs);
                    FirstN.Log("mc_spellcast", 3, $"[MagicCharge] MCCAST 詠唱の長さを魔法で決めた: {secs:0.00}秒（詠唱速度 {CastSpeed.Signed(MagicTuning.CastSpeed(__instance, w.m_shared.m_skillType))}）");
                    return;
                }
                if (string.IsNullOrEmpty(w.m_shared.m_ammoType)) return;
                ItemDrop.ItemData ammo = MagicCharge.AmmoOf(__instance, w);
                float mult = MagicCharge.SpellMultiplierOf(ammo?.m_shared, ammo?.m_dropPrefab != null ? ammo.m_dropPrefab.name : null);
                if (Mathf.Approximately(mult, 1f)) return;
                float skill = __instance.GetSkillFactor(w.m_shared.m_skillType);
                float full = Mathf.Lerp(w.m_shared.m_attack.m_drawDurationMin, w.m_shared.m_attack.m_drawDurationMin * 0.2f, skill) * mult;
                __result = full > 0f ? Mathf.Clamp01(MagicCharge.DrawTime(__instance) / full) : 1f;
            }
            catch (Exception e) { MagicCharge.Report("Humanoid.GetAttackDrawPercentage", e); }
        }
    }

    /// <summary>溜めの照準の円を、エイトルのゲージと同じ色にする（バニラは弓と同じ黄色）。</summary>
    [HarmonyPatch(typeof(Hud), "UpdateCrosshair")]
    public static class MagicCharge_Hud_UpdateCrosshair
    {
        private static void Postfix(Hud __instance, Player player, float bowDrawPercentage)
        {
            try
            {
                if (bowDrawPercentage <= 0f || MagicChargeConfig.CrosshairEitrColor == null || !MagicChargeConfig.CrosshairEitrColor.Value) return;
                if (player == null || __instance.m_crosshairBow == null || !MagicCharge.IsCharged(player.GetCurrentWeapon())) return;
                Color c = MagicChargeGlow.EitrColor();
                __instance.m_crosshairBow.color = Color.Lerp(new Color(c.r, c.g, c.b, 0f), c, bowDrawPercentage);
                FirstN.Log("mc_crosshair", 1, $"[MagicCharge] 照準の円をエイトルの色 #{ColorUtility.ToHtmlStringRGB(c)} にした");
            }
            catch (Exception e) { MagicCharge.Report("Hud.UpdateCrosshair", e); }
        }
    }

    /// <summary>
    /// 魔法の弾を照準の真ん中へ飛ばす（2026-11-23 作者「カーソル通りに飛ばない。最大詠唱でも少し上に向かって飛んでしまう。」）。
    ///
    /// ゲーム本体の弾の向き（Attack.GetProjectileSpawnPoint → FireProjectileBurst・逆コンパイルで読んだ）:
    ///   向き＝目の向き（GetAimDir＝GetLookDir）と平行。出どころは手の骨＋上へ m_attackHeight＋前へ m_attackRange。
    ///   その後で杖の m_launchAngle だけ打ち上げる（負なら上へ）。弾は重さ（m_gravity）と空気の抵抗（m_drag）で落ちる。
    ///   照準はカメラの真ん中なので、カメラ（肩の後ろ）と出どころ（手）の高さの差と打ち上げの角度の分、照準からずれる。
    /// ここでやること（自分の魔法の弾だけ・AimAtCrosshair）:
    ///   ①カメラの真ん中から光線を飛ばし、当たった所（無ければ 300m 先）を狙う点にする。
    ///   ②出どころからその点へまっすぐの向きにし、打ち上げの角度は 0 にする。
    ///   ③溜め切っていて（2026-11-30。溜め切る前は弓と同じで見込まない）弾の重さと空気の抵抗があれば、弾の速さで落ちる分を見込んで上へ向け直す（物理の式をこまごとに回して合わせる）。
    ///   命中のぶれ（溜めが足りないときの散り）は、向け直した後もそのまま残る。
    /// </summary>
    internal static class MagicAim
    {
        internal sealed class Ctx
        {
            public Attack A;
            public Vector3 Target, CamPos, CamFwd, Spawn, Straight;
            public bool HaveStraight, Fix, TooNear, Hit, Full;
            public float Launch;
        }

        /// <summary>FireProjectileBurst の間だけ立つ。</summary>
        internal static Ctx Cur;

        // ---- 試験の控え（MagicFixProbe が読む）
        internal static GameObject LastProjectile;
        internal static Vector3 LastTarget, LastCamPos, LastCamFwd, LastSpawn, LastVel;
        internal static float LastLaunch;
        internal static int Shots;

        private static int _mask = -1;
        private static int Mask
        {
            get
            {
                if (_mask == -1)
                    _mask = LayerMask.GetMask("Default", "static_solid", "Default_small", "piece", "piece_nonsolid", "terrain", "character", "character_net",
                                              "character_ghost", "hitbox", "character_noenv", "vehicle");
                return _mask;
            }
        }

        internal static bool Wants(Attack a, out Player p)
        {
            p = null;
            if (a == null || MagicChargeConfig.AimAtCrosshair == null) return false;
            p = MagicCast.AttackCharacter.GetValue(a) as Player;
            if (p == null || p != Player.m_localPlayer || a.m_useCharacterFacing) return false;
            ItemDrop.ItemData w = MagicCast.AttackWeapon.GetValue(a) as ItemDrop.ItemData;
            return w?.m_shared != null && MagicCharge.IsMagic(w.m_shared.m_skillType);
        }

        /// <summary>照準の真ん中が指している所（カメラから光線。自分の体と、カメラと自分の間の物は飛ばす）。</summary>
        /// <summary>最後に狙う点を取ったときに当たった物（試験とログの控え）。</summary>
        internal static string LastHitName = "";

        /// <summary>手より手前・体のすぐそばの点は狙わない（2026-11-24 E2E: 手の 1.4m 先を狙って弾が上へ飛んだ）。この距離より近ければ照準の線の先（遠く）を狙う。</summary>
        internal const float MinAhead = 3f;

        /// <summary>弾の重さを見込むのは、照準の先が実際に何かに当たっていて、この距離より近いときだけ。</summary>
        internal const float BallisticMax = 80f;
        /// <summary>重さを見込んで上へ向け直す角度の上限（度）。</summary>
        internal const float BallisticMaxDeg = 12f;
        /// <summary>最後の CrosshairTarget で何かに当たったか。</summary>
        internal static bool LastHit;

        internal static Vector3 CrosshairTarget(Player p, out Vector3 camPos, out Vector3 camFwd)
        {
            Transform cam = GameCamera.instance != null ? GameCamera.instance.transform : (Camera.main != null ? Camera.main.transform : null);
            if (cam == null) { camPos = p.m_eye.position; camFwd = p.GetLookDir(); }
            else { camPos = cam.position; camFwd = cam.forward; }
            // 体の中心より MinAhead 先までに当たった物は飛ばす（自分の体・持ち物・足もとの台。子でない当たりもあった）
            float skip = Mathf.Max(0f, Vector3.Dot(p.GetCenterPoint() - camPos, camFwd)) + MinAhead;
            LastHitName = "";
            LastHit = false;
            const float far = 300f;
            RaycastHit[] hits = Physics.RaycastAll(camPos, camFwd, far, Mask, QueryTriggerInteraction.Ignore);
            float best = far;
            foreach (RaycastHit h in hits)
            {
                if (h.distance < skip || h.distance >= best || h.collider == null) continue;
                if (h.collider.transform.IsChildOf(p.transform)) continue;
                if (h.collider.GetComponentInParent<Player>() == p) continue;
                best = h.distance;
                LastHit = true;
                LastHitName = h.collider.name + "(" + LayerMask.LayerToName(h.collider.gameObject.layer) + ")";
            }
            return camPos + camFwd * best;
        }

        /// <summary>
        /// from から speed で撃って to に届く向き（重さ g・空気の抵抗 drag を Projectile.FixedUpdate と同じ式でこまごとに回す）。
        /// 届かなければ、届くところまで上げた向き（最大 45°）。
        /// </summary>
        internal static Vector3 Solve(Vector3 from, Vector3 to, float speed, float g, float drag)
        {
            Vector3 straight = (to - from).normalized;
            if (speed < 0.5f || (g <= 0f && drag <= 0f)) return straight;
            Vector3 flat = to - from; flat.y = 0f;
            float dist = flat.magnitude;
            if (dist < 1f) return straight;
            Vector3 fdir = flat / dist;
            float dy = to.y - from.y;
            float pitch = Mathf.Atan2(dy, dist);
            float dt = Time.fixedDeltaTime > 0f ? Time.fixedDeltaTime : 0.02f;
            for (int it = 0; it < 12; it++)
            {
                Vector3 v = (fdir * Mathf.Cos(pitch) + Vector3.up * Mathf.Sin(pitch)) * speed;
                Vector3 pos = Vector3.zero;
                bool reached = false;
                float yAt = 0f;
                for (int s = 0; s < 2000; s++)
                {
                    v += Vector3.down * (g * dt);
                    float k = v.sqrMagnitude * drag * dt;
                    if (k > 0f) v += k * -v.normalized;
                    Vector3 np = pos + v * dt;
                    float d0 = Vector3.Dot(pos, fdir), d1 = Vector3.Dot(np, fdir);
                    if (d1 >= dist)
                    {
                        float t = d1 - d0 > 1e-5f ? (dist - d0) / (d1 - d0) : 1f;
                        yAt = Mathf.Lerp(pos.y, np.y, t);
                        reached = true;
                        break;
                    }
                    if (d1 <= d0 + 1e-5f) break;   // 前へ進まなくなった
                    pos = np;
                }
                if (!reached)
                {
                    if (pitch >= 0.785f) break;
                    pitch = Mathf.Min(pitch + 0.12f, 0.785f);
                    continue;
                }
                float miss = dy - yAt;
                if (Mathf.Abs(miss) < 0.01f) break;
                pitch = Mathf.Clamp(pitch + Mathf.Atan2(miss, dist), -1.4f, 1.4f);
            }
            return (fdir * Mathf.Cos(pitch) + Vector3.up * Mathf.Sin(pitch)).normalized;
        }
    }

    [HarmonyPatch(typeof(Attack), "FireProjectileBurst")]
    public static class MagicAim_Attack_FireProjectileBurst
    {
        private static void Prefix(Attack __instance, out MagicAim.Ctx __state)
        {
            __state = MagicAim.Cur;
            try
            {
                if (!MagicAim.Wants(__instance, out Player p)) return;
                var c = new MagicAim.Ctx { A = __instance, Fix = MagicChargeConfig.AimAtCrosshair.Value, Launch = __instance.m_launchAngle };
                c.Target = MagicAim.CrosshairTarget(p, out c.CamPos, out c.CamFwd);
                c.Hit = MagicAim.LastHit;
                ChargeRatio.Rec rec = ChargeRatio.Of(__instance);
                c.Full = ChargeRatioRule.Ballistic(rec != null, rec != null ? rec.Ratio : 1f);   // 溜め切る前は、落ちる分を見込まない（弓と同じ）
                if (c.Fix) __instance.m_launchAngle = 0f;
                MagicAim.Cur = c;
            }
            catch (Exception e) { MagicCharge.Report("Attack.FireProjectileBurst（照準）", e); }
        }

        private static void Finalizer(Attack __instance, MagicAim.Ctx __state)
        {
            MagicAim.Ctx c = MagicAim.Cur;
            if (c != null && c.A == __instance && c.Fix) __instance.m_launchAngle = c.Launch;
            MagicAim.Cur = __state;
        }
    }

    [HarmonyPatch(typeof(Attack), "GetProjectileSpawnPoint")]
    public static class MagicAim_Attack_GetProjectileSpawnPoint
    {
        private static void Postfix(Attack __instance, ref Vector3 spawnPoint, ref Vector3 aimDir)
        {
            MagicAim.Ctx c = MagicAim.Cur;
            if (c == null || c.A != __instance) return;
            c.Spawn = spawnPoint;
            // 狙う点が出どころより手前・近すぎる（照準の線の上で出どころから MinAhead 未満）なら、照準の線の上の遠い点に替える
            if (Vector3.Dot(c.Target - spawnPoint, c.CamFwd) < MagicAim.MinAhead)
            {
                float along = Vector3.Dot(spawnPoint - c.CamPos, c.CamFwd);
                c.Target = c.CamPos + c.CamFwd * (along + 300f);
                c.TooNear = true;
            }
            if (c.Fix)
            {
                Vector3 d = c.Target - spawnPoint;
                if (d.sqrMagnitude > 0.01f) aimDir = d.normalized;
            }
            c.Straight = aimDir;
            c.HaveStraight = true;
        }
    }

    [HarmonyPatch(typeof(Projectile), nameof(Projectile.Setup))]
    public static class MagicAim_Projectile_Setup
    {
        private static void Prefix(Projectile __instance, ref Vector3 velocity)
        {
            MagicAim.Ctx c = MagicAim.Cur;
            if (c == null || !c.HaveStraight) return;
            try
            {
                // 弾の重さを見込むのは、照準の先が実際に当たった近い所（BallisticMax まで）だけ。
                // 2026-11-24 E2E: 何にも当たらないとき（300m 先）にも見込んでいて、300m へ届かせるため 24〜35° 上へ打ち上げていた（作者「片手ワンドは魔法が上に飛んでったよ」）
                if (c.Fix && c.Full && c.Hit && !c.TooNear && Vector3.Distance(c.Spawn, c.Target) <= MagicAim.BallisticMax
                    && (__instance.m_gravity > 0f || __instance.m_drag > 0f))
                {
                    Vector3 solved = MagicAim.Solve(c.Spawn, c.Target, velocity.magnitude, __instance.m_gravity, __instance.m_drag);
                    solved = Vector3.RotateTowards(c.Straight, solved, MagicAim.BallisticMaxDeg * Mathf.Deg2Rad, 0f);
                    velocity = Quaternion.FromToRotation(c.Straight, solved) * velocity;   // 散りの分はそのまま
                }
                MagicAim.LastProjectile = __instance.gameObject;
                MagicAim.LastTarget = c.Target;
                MagicAim.LastCamPos = c.CamPos;
                MagicAim.LastCamFwd = c.CamFwd;
                MagicAim.LastSpawn = c.Spawn;
                MagicAim.LastVel = velocity;
                MagicAim.LastLaunch = c.Launch;
                MagicAim.Shots++;
                FirstN.Log("mc_aim", 20, string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "[MagicCharge] 弾の向き: 直し={0} 狙う点まで {1:0.0}m 打ち上げ(元) {2:0.0}° 重さ {3:0.00} 抵抗 {4:0.000} 速さ {5:0.0} 当たった物 {6}{7}",
                    c.Fix ? 1 : 0, Vector3.Distance(c.Spawn, c.Target), c.Launch, __instance.m_gravity, __instance.m_drag, velocity.magnitude,
                    MagicAim.LastHitName.Length > 0 ? MagicAim.LastHitName : "なし", c.TooNear ? "（近すぎたので遠くへ）" : ""));
            }
            catch (Exception e) { MagicCharge.Report("Projectile.Setup（照準）", e); }
        }
    }
}
