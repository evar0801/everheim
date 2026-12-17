using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// 技の一覧（2026-11-24）。Everheim が足した・変えた動きを1か所にまとめ、能力値の窓の「技の一覧」のページと、
    /// 右下の操作の札（TechniqueHints.cs）の両方をここから作る。
    ///
    /// 作者の言葉（逐語）:
    ///   「画面の説明に回避とか書いてあるところにシールドバッシュを書いておくか、全構成で使えるモーションとスキルに関する情報をまとめたページをゲーム内UIに用意するのかどちらが良いと思う？
    ///     将来性とかも加味したい。それぞれのモーションを増やすってなったら下の方の説明だけじゃ足りない気がする。」
    ///   「技のページ、並列セッションで作って」
    ///
    /// 技を1つ足すとき: 下の Builtins に MoveInfo を1つ足す（または外から MoveList.Register）。techniques.tsv の武器の技と、
    /// SkillBar（登録の口）のアクティブは自動で載る。ページと札はどちらもこの一覧だけを読む。
    /// 画面に読み方の説明文は置かない（作者の決まり: 作る画面に説明の文を入れない）。名前・キー・条件のアイコン・数値だけ。
    /// </summary>
    internal sealed class MoveCond
    {
        public Sprite Icon;
        /// <summary>アイコンの右の短い字（"20"・"SP 3" など）。無ければ空。</summary>
        public string Text = "";
    }

    internal sealed class MoveGroup
    {
        public string Id, NameJa, NameEn;
        public Func<Player, Sprite> Icon;
        /// <summary>今の装備がこの組に当たるか（当たる組をページの先頭へ）。</summary>
        public Func<Player, bool> Holding;
        public int Order;
        public string Name => SkillSystemUi.Ja() ? NameJa : NameEn;
    }

    internal sealed class MoveInfo
    {
        public string Id, Group, NameJa, NameEn;
        public Func<Player, Sprite> Icon;
        /// <summary>出し方のキー（左から順に押す・同時に押す）。</summary>
        public Func<Player, string[]> Keys;
        public Func<Player, List<MoveCond>> Conds;
        /// <summary>スタミナ・待ち時間（数値の字。無ければ "-"）。</summary>
        public Func<Player, string> Stamina, Cooldown;
        /// <summary>この構成で技があるか（設定で切ってあれば一覧に出さない）。null なら常にある。</summary>
        public Func<bool> Exists;
        /// <summary>今の装備でこの技をすぐ出せるか（右下の札に出す）。null なら札には出さない。</summary>
        public Func<Player, bool> HintNow;
        /// <summary>技の効果の1行（2026-12-05 友人「このスキルはこーゆー攻撃をします的なことを書いて欲しい」）。空なら MoveDesc の表から埋める。</summary>
        public string DescJa, DescEn;
        public string Name => SkillSystemUi.Ja() ? NameJa : NameEn;
        public string Desc => SkillSystemUi.Ja() ? DescJa : (string.IsNullOrEmpty(DescEn) ? DescJa : DescEn);
    }

    /// <summary>
    /// 技の一覧に出す、各技の効果の1行（2026-12-05・キュー fb1205 J-8。友人「武器等のスキル画面で、『このスキルはこーゆー攻撃をします』的なことを書いて欲しい」）。
    /// 鍵は MoveInfo.Id（武器の技は "tech:" + スキル + ":" + mm94/sa/keen）。
    /// 出どころ: mm94＝MM94 SpecialAttack の README の表／sa＝SecondaryAttacks の README／keen＝KeenCombat を逆コンパイルした技の Description／
    /// それ以外＝Everheim の自前の技のコード（ShieldBash.cs・KabutoWari.cs・Taunt.cs・SkillRanks.cs の縮地・Backstep.cs・StepCancel）。
    /// 🔴 書くのは技の効果だけ（表示の読み方の説明は書かない＝上位規則）。短く、バニラの言い回しで。
    /// </summary>
    internal static class MoveDesc
    {
        public const int MaxLen = 40;

        private static readonly Dictionary<string, string[]> Table = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            // ── Everheim の自前の技 ──
            { "shieldbash", new[] { "盾を強く突き出し、敵を押し返す。", "Thrust your shield forward and push the enemy back." } },
            { "kabutowari", new[] { "跳んで振り下ろす一撃。スタミナは通常の攻撃の3分の1。", "A leaping overhead chop at a third of the stamina." } },
            { "dual_original", new[] { "左右の武器を続けて振る連撃。", "Strike with both weapons in a quick flurry." } },
            { "roll", new[] { "前へ転がって攻撃をかわす。", "Roll forward to evade attacks." } },
            { "step", new[] { "素早く踏み込んで攻撃をかわす。", "A quick step that evades attacks." } },
            { "stepcancel", new[] { "攻撃の途中でステップを出し、隙を消す。", "Step out of an attack to cancel its recovery." } },
            { "shukuchi", new[] { "わずかな間、走る速さが大きく上がる。", "Briefly run much faster." } },
            { "backstep", new[] { "後ろへ跳んで間合いを取る。", "Leap backward to make distance." } },
            { "taunt", new[] { "盾を打ち鳴らし、周りの敵の狙いを10秒間自分へ向ける。", "Bang your shield to draw nearby enemies to you for 10s." } },
            // ── 片手剣 ──
            { "tech:Swords:mm94", new[] { "最大3回まで続けて斬りつける。", "Chain up to three slashes." } },
            { "tech:Swords:sa", new[] { "振った跡に、触れた敵を傷つける裂け目が残る。", "Leaves a rift trail that harms enemies." } },
            { "tech:Swords:keen", new[] { "一瞬で間合いを詰め、そのまま斬りつける。", "Closes the gap in an instant and cuts on arrival." } },
            // ── ナイフ ──
            { "tech:Knives:mm94", new[] { "煙玉で姿をくらまし、敵の狙いを外す。", "A smoke bomb that makes enemies lose track of you." } },
            { "tech:Knives:sa", new[] { "忍び足から飛びかかり、背後からの一撃を狙う。", "Lunge from sneaking for a backstab." } },
            { "tech:Knives:keen", new[] { "姿を消し、気づかれる前に重い一撃を入れる。", "Turns you invisible; the first hit before you are spotted lands hard." } },
            // ── 棍棒 ──
            { "tech:Clubs:mm94", new[] { "必ずよろめかせ、少しの間動けなくする。", "Always staggers and briefly stuns." } },
            { "tech:Clubs:sa", new[] { "敵を打ち上げる。落ちた敵が周りの敵にも当たる。", "Launch an enemy; its landing hits others nearby." } },
            { "tech:Clubs:keen", new[] { "守りの構えを取り、被ダメージを抑えながら傷を癒やす。", "A guarded stance: incoming hits hurt less and your wounds heal." } },
            // ── 斧 ──
            { "tech:Axes:mm94", new[] { "斧を投げて刺し、動きを遅くする。抜くと出血させる。", "Throw the axe to slow the target; pulling it out bleeds." } },
            { "tech:Axes:sa", new[] { "斧が弧を描いて飛び、手元へ戻ってくる。", "The axe flies out in an arc and returns." } },
            { "tech:Axes:keen", new[] { "吠えて気合を入れ、振りと足を速くする。", "A war cry that makes you swing and run faster." } },
            // ── 長柄 ──
            { "tech:Polearms:mm94", new[] { "回りながら突き、続けて当てる。", "A spinning thrust with follow-up hits." } },
            { "tech:Polearms:sa", new[] { "スタミナが続く限り回って薙ぎ払う。", "Keep sweeping while your stamina lasts." } },
            { "tech:Polearms:keen", new[] { "目の前の一体に、6回の打撃を立て続けに浴びせる。", "Six blows land on one enemy, one right after another." } },
            // ── 槍 ──
            { "tech:Spears:mm94", new[] { "槍を投げて縫い止め、動きを遅くする。抜くと手元に戻る。", "Pin the target with a thrown spear; pull it out to recover it." } },
            { "tech:Spears:sa", new[] { "投げて印を付けた所へ、上から槍が降る。", "Mark a spot with a throw; spears rain down on it." } },
            // ── 素手 ──
            { "tech:Unarmed:mm94", new[] { "地面を打ち、前方で衝撃を炸裂させる。", "Strike the ground for a burst ahead of you." } },
            { "tech:Unarmed:sa", new[] { "強く蹴り飛ばす。飛んだ敵がほかの敵に当たる。", "A heavy kick; launched enemies hit others." } },
            { "tech:Unarmed:keen", new[] { "前へ跳び込んで殴り続け、最後に重い一発で締める。", "Jump in with a string of punches and end on one heavy blow." } },
            // ── つるはし ──
            { "tech:Pickaxes:sa", new[] { "前へ亀裂を走らせ、鉱石・岩・敵をまとめて打つ。", "A fracture line that hits ore, rocks and enemies." } },
            // ── 弓・クロスボウ ──
            { "tech:Bows:mm94", new[] { "次の一射で、矢を扇状に放つ。", "Your next shot fires a fan of arrows." } },
            { "tech:Bows:keen", new[] { "しばらくの間、獣を一頭呼び出して味方にする。", "Summons a beast that stays and helps you for a while." } },
            { "tech:Crossbows:mm94", new[] { "当てた敵を眠らせる。眠った敵への攻撃は不意打ちになる。", "Puts the target to sleep; hits on it count as sneak attacks." } },
            { "tech:Crossbows:keen", new[] { "狙った方へ、間を置かずに6本撃つ。", "Shoots six bolts back to back toward where you aim." } },
            // ── 魔法 ──
            { "tech:ElementalMagic:mm94", new[] { "持っている杖に応じた技を放つ。", "Unleash the power of the staff you hold." } },
            { "tech:ElementalMagic:keen", new[] { "杖に応じて、隕石や氷の爆発などの大魔法を放つ。", "Cast a great spell such as a meteor or ice nova." } },
            { "tech:BloodMagic:keen", new[] { "杖に応じて、回復や守りの場などの儀式を行う。", "Perform a rite such as healing or a sanctuary." } },
        };

        /// <summary>id の効果の1行（日本語・英語）。表に無ければ null。</summary>
        public static string[] Of(string id)
        {
            string[] d;
            return id != null && Table.TryGetValue(id, out d) ? d : null;
        }

        /// <summary>表にある id の全部（試験が見る）。</summary>
        public static IEnumerable<string> Ids => Table.Keys;

        /// <summary>説明が空なら表から埋める（自分で書いた説明は残す）。</summary>
        public static void Fill(MoveInfo m)
        {
            if (m == null || !string.IsNullOrEmpty(m.DescJa)) return;
            string[] d = Of(m.Id);
            if (d == null) return;
            m.DescJa = d[0];
            if (string.IsNullOrEmpty(m.DescEn)) m.DescEn = d[1];
        }
    }

    internal static class MoveList
    {
        public const string Tag = "[Everheim/技の一覧]";
        private static readonly List<MoveInfo> _extra = new List<MoveInfo>();

        /// <summary>外の部品から技を足す口（足した技はページと札に出る）。</summary>
        internal static void Register(MoveInfo m)
        {
            if (m == null || string.IsNullOrEmpty(m.Id)) return;
            _extra.RemoveAll(x => x.Id == m.Id);
            _extra.Add(m);
        }

        private static bool Ja() => SkillSystemUi.Ja();

        // ---------------- 部品 ----------------

        internal static Sprite SkillIcon(Player p, Skills.SkillType t) =>
            p?.GetSkills()?.m_skills?.FirstOrDefault(s => s.m_skill == t)?.m_icon;

        /// <summary>バニラのボタンに今結んであるキーの名前（設定 → キーボードとマウス）。読めなければ既定の名前。</summary>
        internal static string Bound(string button, string fallback)
        {
            try
            {
                string s = Localization.instance?.GetBoundKeyString(button, true);
                if (!string.IsNullOrEmpty(s) && !s.StartsWith("$", StringComparison.Ordinal)) return s;
            }
            catch (Exception) { }
            return fallback;
        }

        internal static string Attack() => Bound("Attack", "Mouse 1");
        internal static string Block() => Bound("Block", "Mouse 2");
        internal static string Jump() => Bound("Jump", "Space");
        internal static string Dodge() { string s = DodgeChoice.KeyLabel(); return string.IsNullOrEmpty(s) || s == "-" ? Bound("AltDodge", "Alt") : s; }

        private static string Num(float v) => v.ToString(v >= 10f || Mathf.Approximately(v, Mathf.Round(v)) ? "0" : "0.#", CultureInfo.InvariantCulture);
        private static string Sec(float v) => v <= 0f ? "-" : v.ToString("0.#", CultureInfo.InvariantCulture) + "s";

        private static MoveCond C(Sprite s, string text = "") => new MoveCond { Icon = s, Text = text ?? "" };

        private static ItemDrop.ItemData Weapon(Player p) => p?.GetCurrentWeapon();

        private static bool HoldingShield(Player p)
        {
            ItemDrop.ItemData s = p == null ? null : Shields.BlockerOf(p);
            return s?.m_shared != null && s.m_shared.m_itemType == ItemDrop.ItemData.ItemType.Shield;
        }

        private static bool HoldingDual(Player p)
        {
            try { return p != null && (DualWield.IsPair(p) || DualWield.IsTwoHandedDual(Weapon(p))); }
            catch (Exception) { return false; }
        }

        private static float DodgeStamina(Player p) => p != null ? p.m_dodgeStaminaUsage : 10f;

        // ---------------- 組（武器の種類） ----------------

        internal static List<MoveGroup> Groups()
        {
            var g = new List<MoveGroup>
            {
                new MoveGroup { Id = "shield", NameJa = "盾", NameEn = "Shield", Order = 10,
                    Icon = p => SkillIcon(p, Skills.SkillType.Blocking), Holding = HoldingShield },
                new MoveGroup { Id = "battleaxe", NameJa = "戦斧", NameEn = "Battleaxe", Order = 20,
                    Icon = p => SkillIcon(p, Skills.SkillType.Axes), Holding = p => KabutoWari.IsBattleaxe(Weapon(p)) },
                new MoveGroup { Id = "dual", NameJa = "二刀流", NameEn = "Dual wield", Order = 30,
                    Icon = p => SkillIcon(p, Skills.SkillType.Knives), Holding = HoldingDual },
                new MoveGroup { Id = "dodge", NameJa = "回避", NameEn = "Evasion", Order = 40,
                    Icon = p => SkillIcon(p, Skills.SkillType.Dodge), Holding = p => false },
                new MoveGroup { Id = "active", NameJa = "アクティブ", NameEn = "Active", Order = 50,
                    Icon = p => SkillIcon(p, Skills.SkillType.Run), Holding = p => false },
            };
            int i = 0;
            foreach (Skills.SkillType s in SafeTechniques().Select(t => t.Skill).Distinct())
            {
                Skills.SkillType ss = s;
                g.Add(new MoveGroup
                {
                    Id = "w:" + ss, NameJa = SkillCatalog.WeaponName(ss), NameEn = SkillCatalog.WeaponName(ss), Order = 100 + i++,
                    Icon = p => SkillIcon(p, ss),
                    Holding = p => Weapon(p)?.m_shared != null && Weapon(p).m_shared.m_skillType == ss && !(ss == Skills.SkillType.Swords && SkillLoadout.IsTwoHanded(Weapon(p))),
                });
            }
            return g;
        }

        private static List<Technique> SafeTechniques()
        {
            try { return Techniques.All(); }
            catch (Exception e) { FirstN.Log("ml_tech", 2, $"{Tag} 技の表を読めなかった: {e.Message}"); return new List<Technique>(); }
        }

        // ---------------- 技 ----------------

        private static List<MoveInfo> Builtins()
        {
            bool ja = Ja();
            var list = new List<MoveInfo>
            {
                new MoveInfo
                {
                    Id = "shieldbash", Group = "shield", NameJa = "シールドバッシュ", NameEn = "Shield Bash",
                    Icon = p => SkillIcon(p, Skills.SkillType.Blocking),
                    Keys = p => new[] { Block(), Attack() },
                    Conds = p => new List<MoveCond> { C(SkillIcon(p, Skills.SkillType.Blocking)) },
                    Stamina = p => Num(ServerConfig.GetFloat("shBSta", ShieldsConfig.BashStamina != null ? ShieldsConfig.BashStamina.Value : 15f)),
                    Cooldown = p => Sec(ServerConfig.GetFloat("shBCd", ShieldsConfig.BashCooldown != null ? ShieldsConfig.BashCooldown.Value : 1f)),
                    Exists = () => SafeBool(() => ShieldBash.On),
                    HintNow = HoldingShield,
                },
                new MoveInfo
                {
                    Id = KabutoWari.Id, Group = "battleaxe", NameJa = "兜割", NameEn = "Kabuto-wari",
                    Icon = p => SkillIcon(p, Skills.SkillType.Axes),
                    Keys = p => new[] { Jump(), Attack() },
                    Conds = p => new List<MoveCond>
                    {
                        C(SkillIcon(p, Skills.SkillType.Axes), KabutoWari.UnlockLevel > 0 ? KabutoWari.UnlockLevel.ToString(CultureInfo.InvariantCulture) : ""),
                        C(SkillIcon(p, Skills.SkillType.Jump)),
                    },
                    Stamina = p => "×" + ServerConfig.GetFloat("kwSta", KabutoWariConfig.StaminaRatio != null ? KabutoWariConfig.StaminaRatio.Value : 1f / 3f).ToString("0.##", CultureInfo.InvariantCulture),
                    Cooldown = p => "-",
                    Exists = () => SafeBool(() => KabutoWari.On),
                    HintNow = p => KabutoWari.IsBattleaxe(Weapon(p)) && p.GetSkills().GetSkillLevel(Skills.SkillType.Axes) >= KabutoWari.UnlockLevel,
                },
                new MoveInfo
                {
                    Id = "dual_original", Group = "dual", NameJa = "両手の連撃", NameEn = "Twin Flurry",
                    Icon = p => SkillIcon(p, Skills.SkillType.Knives),
                    Keys = p => new[] { DualKey() },
                    Conds = p => new List<MoveCond> { C(SkillIcon(p, Skills.SkillType.Knives), "×2"), C(SkillIcon(p, Skills.SkillType.Swords), "×2") },
                    Stamina = p => "-",
                    Cooldown = p => "-",
                    Exists = () => SafeBool(() => DualWieldConfig.On() && DualWieldConfig.RewriteAttacks != null && DualWieldConfig.RewriteAttacks.Value),
                    HintNow = p => SafeBool(() => DualWield.IsPair(p)),
                },
                new MoveInfo
                {
                    Id = DodgeChoice.Roll, Group = "dodge", NameJa = "ローリング", NameEn = "Roll",
                    Icon = p => SkillIcon(p, Skills.SkillType.Dodge),
                    Keys = p => new[] { Dodge() },
                    Conds = p => new List<MoveCond>(),
                    Stamina = p => Num(DodgeStamina(p)),
                    Cooldown = p => "-",
                },
                new MoveInfo
                {
                    Id = PassiveIds.Step, Group = "dodge", NameJa = "ステップ", NameEn = "Quickstep",
                    Icon = p => ReplaceSkillIcons.Get("Evasion") ?? SkillIcon(p, Skills.SkillType.Dodge),
                    Keys = p => new[] { Dodge() },
                    Conds = p => new List<MoveCond> { C(null, "SP " + SkillSystemConfig.StepSp()) },
                    Stamina = p => "-",
                    Cooldown = p => "-",
                },
                new MoveInfo
                {
                    Id = "stepcancel", Group = "dodge", NameJa = "ステップ取り消し", NameEn = "Step Cancel",
                    Icon = p => ReplaceSkillIcons.Get("Evasion") ?? SkillIcon(p, Skills.SkillType.Dodge),
                    Keys = p => new[] { Attack(), Dodge() },
                    Conds = p => new List<MoveCond> { C(null, "SP " + SkillSystemConfig.StepSp()) },
                    Stamina = p => "-",
                    Cooldown = p => "-",
                },
                new MoveInfo
                {
                    Id = SkillCatalog.Shukuchi, Group = "dodge", NameJa = "縮地", NameEn = "Shukuchi",
                    Icon = p => SkillIcon(p, Skills.SkillType.Run),
                    Keys = p => new[] { Dodge() },
                    Conds = p => new List<MoveCond> { C(null, "SP") },
                    Stamina = p => Num(DodgeStamina(p) * SkillRanksConfig.Stamina()),
                    Cooldown = p => "-",
                },
                new MoveInfo
                {
                    Id = SkillCatalog.Backstep, Group = "dodge", NameJa = "跳び退き", NameEn = "Backstep",
                    Icon = p => SkillIcon(p, Skills.SkillType.Jump),
                    Keys = p => new[] { Dodge() },
                    Conds = p => new List<MoveCond> { C(null, "SP " + BackstepSkill.Sp()) },
                    Stamina = p => Num(DodgeStamina(p) * BackstepSkill.StaminaMult()),
                    Cooldown = p => "-",
                },
                new MoveInfo
                {
                    Id = SkillCatalog.Taunt, Group = "active", NameJa = "挑発", NameEn = "Taunt",
                    Icon = p => SkillIcon(p, Skills.SkillType.Blocking),
                    Keys = p => new[] { TauntConfig.Key != null && !string.IsNullOrEmpty(TauntConfig.Key.Value) ? TauntConfig.Key.Value : "N" },
                    Conds = p => new List<MoveCond> { C(SkillIcon(p, Skills.SkillType.Blocking)), C(null, "SP") },
                    Stamina = p => TauntConfig.Stamina != null ? Num(TauntConfig.Stamina.Value) : "-",
                    Cooldown = p => TauntConfig.Cooldown != null ? Sec(TauntConfig.Cooldown.Value) : "-",
                    Exists = () => SafeBool(() => TauntConfig.On),
                },
            };
            return list;
        }

        private static string DualKey()
        {
            try
            {
                var k = DualWieldConfig.OriginalMoveKey?.Value;
                if (k.HasValue && k.Value.MainKey != KeyCode.None) return k.Value.ToString();
            }
            catch (Exception) { }
            return "G";
        }

        private static bool SafeBool(Func<bool> f)
        {
            try { return f(); }
            catch (Exception) { return false; }
        }

        /// <summary>techniques.tsv の武器の技（Lv20・40・60…）。キーは段の枠（Z・X・C）。</summary>
        private static IEnumerable<MoveInfo> FromTechniques()
        {
            foreach (Technique t in SafeTechniques())
            {
                Technique tt = t;
                yield return new MoveInfo
                {
                    Id = "tech:" + tt.Key, Group = "w:" + tt.Skill, NameJa = tt.Name, NameEn = tt.Name,
                    Icon = p => SkillIcon(p, tt.Skill),
                    Keys = p =>
                    {
                        int slot = ActiveBar.IndexOf(tt.Id);
                        return new[] { slot >= 0 && ActiveBarConfig.On() ? ActiveBar.KeyLabel(slot) : "-" };
                    },
                    Conds = p =>
                    {
                        var c = new List<MoveCond> { C(SkillIcon(p, tt.Skill), tt.Level.ToString(CultureInfo.InvariantCulture)) };
                        if (SkillLoadoutConfig.Require()) c.Add(C(null, "SP " + SkillLoadoutConfig.Cost()));
                        return c;
                    },
                    Stamina = p => tt.Stamina >= 0f ? Num(tt.Stamina) : "-",
                    Cooldown = p => Sec(tt.Cooldown),
                };
            }
        }

        /// <summary>SkillBar（登録の口）のアクティブ。回避の仲間は「回避」、他は「アクティブ」の組。</summary>
        private static IEnumerable<MoveInfo> FromSkillBar()
        {
            foreach (SkillBarEntry b in SkillBar.Entries)
            {
                SkillBarEntry bb = b;
                yield return new MoveInfo
                {
                    Id = "sb:" + bb.Id, Group = bb.Dodge ? "dodge" : "active", NameJa = bb.NameJa ?? bb.Id, NameEn = bb.NameEn ?? bb.Id,
                    Icon = p => SkillBar.IconOf(p, bb),
                    Keys = p =>
                    {
                        SkillState st = SkillSystem.Of(p);
                        int slot = st == null ? -1 : ActiveBar.SlotOf(st, bb.Id);
                        return new[] { slot >= 0 ? ActiveBar.KeyLabel(slot) : (bb.Dodge ? Dodge() : "-") };
                    },
                    Conds = p => new List<MoveCond> { C(null, "SP") },
                    Stamina = p => "-",
                    Cooldown = p => "-",
                };
            }
        }

        /// <summary>この構成で出せる技の全部（組の順）。</summary>
        internal static List<MoveInfo> All()
        {
            var r = new List<MoveInfo>();
            foreach (MoveInfo m in Builtins().Concat(_extra).Concat(FromSkillBar()).Concat(FromTechniques()))
            {
                bool ok;
                try { ok = m.Exists == null || m.Exists(); } catch (Exception) { ok = false; }
                if (ok && r.All(x => x.Id != m.Id)) { MoveDesc.Fill(m); r.Add(m); }
            }
            return r;
        }

        /// <summary>右下の札に出す技（今の装備ですぐ出せる物・最大 max 件）。</summary>
        internal static List<MoveInfo> HintsNow(Player p, int max)
        {
            var r = new List<MoveInfo>();
            if (p == null) return r;
            foreach (MoveInfo m in All())
            {
                if (m.HintNow == null) continue;
                bool ok;
                try { ok = m.HintNow(p); } catch (Exception) { ok = false; }
                if (ok) r.Add(m);
                if (r.Count >= max) break;
            }
            return r;
        }

        internal static string KeyText(Player p, MoveInfo m)
        {
            string[] k;
            try { k = m.Keys?.Invoke(p) ?? new string[0]; } catch (Exception) { k = new[] { "-" }; }
            return string.Join(" + ", k.Where(x => !string.IsNullOrEmpty(x)));
        }

        internal static string Safe(Func<Player, string> f, Player p)
        {
            try { string s = f?.Invoke(p); return string.IsNullOrEmpty(s) ? "-" : s; }
            catch (Exception) { return "-"; }
        }
    }

    /// <summary>
    /// 技の一覧のページ（能力値の窓の「技の一覧」）。組（盾・戦斧・二刀流・回避・アクティブ・武器ごとの技）ごとに見出し、今の装備の組を先頭へ。
    /// 1行: アイコン・名前・キー・条件のアイコン・スタミナ・待ち時間。
    /// </summary>
    internal static class TechniquePage
    {
        private const string Root = "everheim_movelist";
        private static GameObject _win;
        private static RectTransform _list;
        private static float _scroll;
        internal static string LastBuild = "";
        /// <summary>直前に並べた技の行の数（試験が見る）。</summary>
        internal static int LastRows;

        public static readonly string UiLabTitle = "技の一覧（全部の技のキー・条件・スタミナ）";
        public static readonly string UiLabHost = "skills";

        private static bool Ja() => SkillSystemUi.Ja();
        internal static bool IsOpen() => _win != null && _win.activeSelf;

        private static float W => SsLayout.Get("mlW", 980f);
        private static float H => SsLayout.Get("mlH", 620f);
        private const float Pad = 18f;

        internal static void Open()
        {
            Player p = Player.m_localPlayer;
            InventoryGui g = InventoryGui.instance;
            if (p == null || g == null || g.m_skillsDialog == null) return;
            if (!InventoryGui.IsVisible()) g.Show(null);
            if (g.IsSkillsPanelOpen) g.m_skillsDialog.OnClose();
            SkillLoadout.Close();
            SkillUnlock.Close();
            try { MagicUI.SpellBookWindow.Close(); } catch (Exception) { }
            try { Build(g.m_skillsDialog); }
            catch (Exception e) { Plugin.Log.LogWarning($"{MoveList.Tag} 画面を組めなかった: {e}"); return; }
            _win.SetActive(true);
            _win.transform.SetAsLastSibling();
            _scroll = 0f;
            try { Refresh(); }
            catch (Exception e) { Plugin.Log.LogWarning($"{MoveList.Tag} 画面を埋められなかった: {e}"); Close(); }
        }

        internal static void Close() { if (_win != null) _win.SetActive(false); }

        private static void Build(SkillsDialog dlg)
        {
            if (_win != null) return;
            _win = SkillUiKit.Window(dlg, Root, W, H);
            SkillUiKit.Text(_win.transform, "title", Ja() ? "技の一覧" : "Move List", W / 2f - 200f, -Pad, 400f, 34f, 26f, TextAlignmentOptions.Center);
            SkillUiKit.Btn(_win.transform, "to_tech", Ja() ? "技" : "Techniques", Pad, -Pad, 140f, 34f, SkillLoadout.Open);
            SkillUiKit.Btn(_win.transform, "close", "X", W - Pad - 36f, -Pad, 36f, 36f, Close);
            _list = SkillUiKit.Area(_win.transform, "list", Pad, -(Pad + 46f + 34f), W - Pad * 2f, H - Pad * 2f - 46f - 34f);
            LastBuild = "window ok";
            Plugin.Log.LogInfo($"{MoveList.Tag} 画面を組んだ");
        }

        // 列（左から）。幅は窓の中の幅に合わせて割る
        private struct Cols { public float Icon, Name, Keys, Cond, Sta, Cd, NameW, KeysW, CondW, StaW, CdW; }

        private static Cols Layout(float w)
        {
            var c = new Cols { Icon = 6f, Name = 46f };
            c.StaW = 96f; c.CdW = 96f; c.CondW = 190f;
            c.Cd = w - c.CdW;
            c.Sta = c.Cd - c.StaW;
            c.Cond = c.Sta - c.CondW - 8f;
            float rest = c.Cond - 8f - c.Name;
            c.NameW = rest * 0.48f;
            c.Keys = c.Name + c.NameW + 8f;
            c.KeysW = c.Cond - 8f - c.Keys;
            return c;
        }

        internal static void Refresh()
        {
            if (!IsOpen()) return;
            Player p = Player.m_localPlayer;
            if (p == null || _list == null) { Close(); return; }
            SkillUiKit.Clear(_list);
            foreach (Transform t in _win.transform.Cast<Transform>().Where(t => t.name.StartsWith("h_", StringComparison.Ordinal)).ToList())
            { t.gameObject.SetActive(false); UnityEngine.Object.Destroy(t.gameObject); }
            bool ja = Ja();

            List<MoveInfo> moves = MoveList.All();
            List<MoveGroup> groups = MoveList.Groups()
                .Where(g => moves.Any(m => m.Group == g.Id))
                .OrderBy(g => SafeHolding(g, p) ? 0 : 1).ThenBy(g => g.Order).ToList();

            float lw = _list.rect.width - 14f;
            Cols c = Layout(lw);
            // 列の名前（窓の上・一覧の外。送っても動かない）
            float hy = -(Pad + 46f);
            SkillUiKit.Text(_win.transform, "h_keys", ja ? "キー" : "Keys", Pad + c.Keys, hy, c.KeysW, 30f, 20f, TextAlignmentOptions.Left)?.SetColor(SkillUiKit.Dim);
            SkillUiKit.Text(_win.transform, "h_cond", ja ? "条件" : "Requires", Pad + c.Cond, hy, c.CondW, 30f, 20f, TextAlignmentOptions.Left)?.SetColor(SkillUiKit.Dim);
            SkillUiKit.Text(_win.transform, "h_sta", ja ? "スタミナ" : "Stamina", Pad + c.Sta, hy, c.StaW, 30f, 20f, TextAlignmentOptions.Center)?.SetColor(SkillUiKit.Dim);
            SkillUiKit.Text(_win.transform, "h_cd", ja ? "待ち時間" : "Cooldown", Pad + c.Cd, hy, c.CdW, 30f, 20f, TextAlignmentOptions.Center)?.SetColor(SkillUiKit.Dim);

            float rowH = 60f, gap = 4f, headH = 36f;   // 2026-12-05 J-8: 40→60（名前の下に効果の1行）
            int rowCount = moves.Count(m => groups.Any(g => g.Id == m.Group));
            float contentH = groups.Count * (headH + gap) + rowCount * (rowH + gap) + 8f;
            RectTransform sc = SkillUiKit.Scroll(_list, "scroll", 0f, 0f, _list.rect.width, _list.rect.height, contentH, _scroll, v => _scroll = v);
            Transform host = sc != null ? (Transform)sc : _list;

            float y = 0f;
            int rows = 0;
            foreach (MoveGroup g in groups)
            {
                bool hold = SafeHolding(g, p);
                SkillUiKit.Block(host, "g_" + g.Id, 0f, y, lw, headH, hold ? SkillUiKit.CellOn : SkillUiKit.Cell);
                SkillUiKit.Icon(host, "gi_" + g.Id, SafeSprite(g.Icon, p), c.Icon, y - 4f, 28f);
                TMP_Text gt = SkillUiKit.Text(host, "gn_" + g.Id, g.Name, c.Name, y - 2f, lw - c.Name - 8f, 32f, 22f, TextAlignmentOptions.Left);
                if (hold) gt.SetColor(SkillUiKit.Orange);
                y -= headH + gap;
                foreach (MoveInfo m in moves.Where(m => m.Group == g.Id))
                {
                    MoveRow(host, p, m, c, y, lw, rowH);
                    y -= rowH + gap;
                    rows++;
                }
            }
            LastRows = rows;
            LastBuild = $"rows={rows} groups={groups.Count}";
            Plugin.Log.LogInfo($"{MoveList.Tag} 並べた: {LastBuild}（{string.Join(",", moves.Select(m => m.Id))}）");
        }

        private static void MoveRow(Transform host, Player p, MoveInfo m, Cols c, float y, float lw, float h)
        {
            string id = m.Id.Replace(':', '_');
            SkillUiKit.Block(host, "r_" + id, 0f, y, lw, h, new Color(0f, 0f, 0f, 0.16f));
            SkillUiKit.Icon(host, "ri_" + id, SafeSprite(m.Icon, p), c.Icon, y - 4f, h - 8f);
            string desc = m.Desc;
            bool two = !string.IsNullOrEmpty(desc);
            float top = two ? 30f : h - 8f;   // 説明があるとき: 上の段に名前・キー・数値、下の段に説明
            SkillUiKit.Text(host, "rn_" + id, m.Name, c.Name, y - 4f, c.NameW, top, 22f, TextAlignmentOptions.Left);
            if (two) SkillUiKit.Text(host, "rx_" + id, desc, c.Name, y - 4f - top, c.Cond - 8f - c.Name, h - 8f - top, 16f, TextAlignmentOptions.Left)?.SetColor(SkillUiKit.Dim);
            SkillUiKit.Text(host, "rk_" + id, MoveList.KeyText(p, m), c.Keys, y - 4f, c.KeysW, top, 20f, TextAlignmentOptions.Left)?.SetColor(SkillUiKit.Orange);
            // 条件: アイコン（と短い字）を左から
            float x = c.Cond;
            List<MoveCond> conds;
            try { conds = m.Conds?.Invoke(p) ?? new List<MoveCond>(); } catch (Exception) { conds = new List<MoveCond>(); }
            int i = 0;
            foreach (MoveCond k in conds)
            {
                if (k.Icon != null) { SkillUiKit.Icon(host, "rc_" + id + "_" + i, k.Icon, x, y - 7f, h - 14f); x += h - 12f; }
                if (!string.IsNullOrEmpty(k.Text))
                {
                    TMP_Text t = SkillUiKit.Text(host, "rt_" + id + "_" + i, k.Text, x, y - 4f, 80f, h - 8f, 18f, TextAlignmentOptions.Left);
                    float tw = t != null ? Mathf.Min(80f, t.GetPreferredValues(k.Text).x + 2f) : 40f;
                    if (t != null) ((RectTransform)t.transform).sizeDelta = new Vector2(tw, ((RectTransform)t.transform).sizeDelta.y);
                    x += tw;
                }
                x += 8f;
                i++;
            }
            SkillUiKit.Text(host, "rs_" + id, MoveList.Safe(m.Stamina, p), c.Sta, y - 4f, c.StaW, h - 8f, 20f, TextAlignmentOptions.Center);
            SkillUiKit.Text(host, "rd_" + id, MoveList.Safe(m.Cooldown, p), c.Cd, y - 4f, c.CdW, h - 8f, 20f, TextAlignmentOptions.Center);
        }

        private static bool SafeHolding(MoveGroup g, Player p)
        {
            try { return p != null && g.Holding != null && g.Holding(p); } catch (Exception) { return false; }
        }

        private static Sprite SafeSprite(Func<Player, Sprite> f, Player p)
        {
            try { return f?.Invoke(p); } catch (Exception) { return null; }
        }

        internal static void Tick()
        {
            if (!IsOpen()) return;
            InventoryGui g = InventoryGui.instance;
            if (!InventoryGui.IsVisible() || (g != null && g.IsSkillsPanelOpen) || SkillLoadout.IsOpen() || SkillUnlock.IsOpen()) Close();
        }

        /// <summary>ui_lab（起動せずに画面を見る道具）の入口。</summary>
        public static GameObject UiLabPreview(SkillsDialog dlg)
        {
            Open();
            return _win;
        }
    }

    [HarmonyPatch(typeof(Hud), "Update")]
    internal static class TechniquePage_Tick
    {
        private static void Postfix() { try { TechniquePage.Tick(); } catch (Exception e) { FirstN.Log("ml_tick", 3, $"{MoveList.Tag} 画面で落ちた: {e.Message}"); } }
    }
}
