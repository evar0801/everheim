using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 106_Replace — 1.0 で壊れていた第三者のスキル mod を Everheim で作り直したものの共通部分（2026-11-14）。
    ///
    /// 作者の言葉（逐語）:「1を実行、2は車輪の再発明をしてmodを外すようにしよう。…4も車輪の再発明して外そう。」
    ///   1＝探検＋地図作成（Smoothbrain-Exploration・Advize-CartographySkill）
    ///   2＝料理＋鍛冶（Smoothbrain-Cooking・Smoothbrain-Blacksmithing）
    ///   4＝農業＋一括植え付け（Smoothbrain-Farming・Grizzzly-MassFarming）
    ///   表と推奨は docs/research/起動時間とスキル系modの置き換え候補_20261114.md。
    ///
    /// 🔴 **元の mod が入っている間は何もしない**（BepInEx の読み込み一覧に GUID があれば黙る）。
    ///   だから dll を先に配ってよい。元の mod を外した端末から、こちらが働き始める。二重には掛からない。
    /// 🔴 スキルの値: 料理（105）と農業（106）はバニラのスキルなので、外しても消えない。
    ///   探検と鍛冶は mod のスキルで、セーブには「名前のハッシュ → レベル」で入っている。
    ///   ここで同じ名前（SkillManager と同じ式 `Math.Abs(name.GetStableHashCode())`）で登録し直すので、値はそのまま読める。
    /// 🔴 品ごとの記録（料理の上乗せ・鍛冶の耐久）は、元の mod と同じ customData のキーと値の形で読み書きする。
    ///   今ある料理と装備の上乗せは、mod を外した後もそのまま効く。
    /// </summary>
    internal static class Replace
    {
        internal const string Section = "106_Replace";

        public static ConfigEntry<bool> Exploration, Cooking, Blacksmithing, Farming;
        public static ConfigEntry<bool> Mining, Lumberjacking, Foraging, Ranching, Sailing, PackHorse, Tenacity, Evasion;
        public static ConfigEntry<bool> EpicLootBalanced, AttackAnimations, Clock, SleepVote;   // 2026-11-18 非推奨4本の作り直し

        // 2026-11-21: ローダーの差し替え（Carry）で古い版の「済み」が引き継がれ、設定の値（引き継がない）が空のまま動いた。印は引き継がない。
        [NoCarry] private static bool _bound;

        /// <summary>設定を1回だけ結ぶ（Plugin.cs を触らずに済むよう、最初に使われたときかタイトル画面で）。</summary>
        [NoCarry] private static int _tries;

        /// <summary>
        /// 2026-11-21: 友人の端末でここが途中で落ち、先に _bound を立てていたので残りの設定が null のままになった
        /// （箱の働きが全部切れ、右クリック・並べるボタン・作成の一覧が壊れた）。設定ファイルへの書き込みで落ちるのを疑い、
        /// 落ちたらファイルに書かずに結び直す。済みの印は結び終えてから立てる。それでも落ちたら3回で諦め、使う側は既定値で動く。
        /// </summary>
        internal static void Ensure()
        {
            if (_bound && Exploration == null) { _bound = false; _tries = 0; }
            if (_bound || Plugin.Cfg == null || _tries >= 3) return;
            _tries++;
            ConfigFile c = Plugin.Cfg;
            try { BindAll(c); _bound = true; return; }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Everheim/置き換え] 設定を結ぶところで落ちた（ファイルに書かずに結び直す）: " + e);
                ClientErrors.Report("[Everheim/置き換え] 設定を結ぶところで落ちた", e);
            }
            bool save = c.SaveOnConfigSet;
            try { c.SaveOnConfigSet = false; BindAll(c); _bound = true; }
            catch (Exception e2) { ClientErrors.Report("[Everheim/置き換え] 書かずに結び直しても落ちた", e2); }
            finally { c.SaveOnConfigSet = save; }
        }

        private static void BindAll(ConfigFile c)
        {
            Exploration = c.Bind(Section, "Exploration", true,
                "true で、Smoothbrain-Exploration が入っていないとき、探検スキル（地図の開く半径・ウィッシュボーンの半径・宝箱の倍化）を Everheim が受け持つ。"
                + "Advize-CartographySkill も入っていなければ、地図作成のレベルを探検へまとめる（高い方を取る）。");
            Cooking = c.Bind(Section, "Cooking", true,
                "true で、Smoothbrain-Cooking が入っていないとき、料理の上乗せ（作った人の料理スキルで体力・スタミナ・回復・エイトルが増える）を Everheim が受け持つ。");
            Blacksmithing = c.Bind(Section, "Blacksmithing", true,
                "true で、Smoothbrain-Blacksmithing が入っていないとき、鍛冶スキル（作った装備の耐久・作業台の段階の底上げ・持ち物での修理・強化 +1 段）を Everheim が受け持つ。");
            Farming = c.Bind(Section, "Farming", true,
                "true で、Smoothbrain-Farming と Grizzzly-MassFarming がどちらも入っていないとき、農業（育つ速さ・収穫の量・育ち具合の表示・土地を選ばない・Shift で一括植え付けと一括収穫）を Everheim が受け持つ。");
            // 2026-11-18 作者「スキル系8本の作り直しも進めて」（ReplaceSkills.cs）
            Mining = c.Bind(Section, "Mining", true, "true で、Smoothbrain-Mining が入っていないとき、採掘（つるはしのダメージ・鉱床の量・まとめて崩す）を Everheim が受け持つ。");
            Lumberjacking = c.Bind(Section, "Lumberjacking", true, "true で、Smoothbrain-Lumberjacking が入っていないとき、木こり（木へのダメージ・木の量・倒木のダメージ。バニラの木こりは隠す）を Everheim が受け持つ。森での移動速度は入れない。");
            Foraging = c.Bind(Section, "Foraging", true, "true で、Smoothbrain-Foraging が入っていないとき、採集（量・生え直しの速さと時間の表示・まとめて採る）を Everheim が受け持つ。");
            Ranching = c.Bind(Section, "Ranching", true, "true で、Smoothbrain-Ranching が入っていないとき、牧畜（飼いならす速さ・落とす量・空腹と繁殖の表示）を Everheim が受け持つ。");
            Sailing = c.Bind(Section, "Sailing", true, "true で、Smoothbrain-Sailing が入っていないとき、航海（置いた船の耐久・船上の地図の範囲・船を押す）を Everheim が受け持つ。船の速さは入れない。");
            PackHorse = c.Bind(Section, "PackHorse", true, "true で、Smoothbrain-PackHorse が入っていないとき、荷運び（持てる重さ）を Everheim が受け持つ。");
            Tenacity = c.Bind(Section, "Tenacity", true, "true で、Smoothbrain-Tenacity が入っていないとき、不屈（受けるダメージを最大2割減らす）を Everheim が受け持つ。");
            Evasion = c.Bind(Section, "Evasion", true, "true で、Smoothbrain-Evasion が入っていないとき、見切り（回避のスタミナを最大半分に）を Everheim が受け持つ。");
            // 2026-11-18 作者「…上四本はへいれつせっしょんにまわし、実装が出来たら元mod排除しよう。」
            EpicLootBalanced = c.Bind(Section, "EpicLootBalanced", true, "true で、EpicLoot の調整を Everheim のパッチだけにする（JewelHeim-EpicLoot_Balanced の patches/MajesticBalances_2.0 が残っていれば、起動時に config/Everheim/installer_backup/ へ移す）。");
            AttackAnimations = c.Bind(Section, "AttackAnimations", true, "true で、blacks7ar-WeaponsAttackAnimationManager が入っていないとき、武器の通常攻撃・特殊攻撃の動きの差し替え（本番の yml と同じ表）を Everheim が受け持つ。");
            Clock = c.Bind(Section, "Clock", true, "true で、Azumatt-AzuClock が入っていないとき、画面上の時計を Everheim が出す。");
            SleepVote = c.Bind(Section, "SleepVote", true, "true で、Azumatt-SleepSkip が入っていないとき、寝て夜を飛ばす投票を Everheim が受け持つ。");
            ReplaceSkillsConfig.Bind(c);
            ReplaceExplorationConfig.Bind(c);
            ReplaceCookingConfig.Bind(c);
            ReplaceBlacksmithingConfig.Bind(c);
            ReplaceFarmingConfig.Bind(c);
            Plugin.Log.LogInfo("[Everheim/置き換え] 設定を読んだ（探検 " + Exploration.Value + "・料理 " + Cooking.Value
                + "・鍛冶 " + Blacksmithing.Value + "・農業 " + Farming.Value + "）");
        }

        /// <summary>その GUID の mod が今の読み込みに居るか。</summary>
        internal static bool Has(string guid)
        {
            return guid != null && Chainloader.PluginInfos != null && Chainloader.PluginInfos.ContainsKey(guid);
        }

        /// <summary>スイッチが入っていて、元の mod がどれも居ないときだけ true。</summary>
        internal static bool On(ConfigEntry<bool> sw, params string[] originals)
        {
            Ensure();
            // 2026-11-21: 設定を結べずに空のままなら、既定（どのスイッチも true）として扱う。空のせいで箱の機能が黙って止まった。
            if (sw != null && !sw.Value) return false;
            foreach (string g in originals)
                if (Has(g)) return false;
            return true;
        }

        /// <summary>スキルのレベル（0〜100）。</summary>
        internal static float Level(Character c, Skills.SkillType t)
        {
            return c == null ? 0f : c.GetSkillFactor(t) * 100f;
        }

        /// <summary>object.MemberwiseClone（SharedData の写しを作る。料理の上乗せは品ごとに別の SharedData を持たせる＝元の mod と同じ）。</summary>
        internal static readonly MethodInfo CloneMethod = AccessTools.Method(typeof(object), "MemberwiseClone");

        internal static T Clone<T>(T o) where T : class
        {
            return o == null ? null : (T)CloneMethod.Invoke(o, Array.Empty<object>());
        }

        /// <summary>タイトル画面で設定を結び、どれが働くかを1行出す。</summary>
        [HarmonyPatch(typeof(FejdStartup), "Awake")]
        public static class Replace_FejdStartup_Awake
        {
            private static bool _logged;

            private static void Prefix()
            {
                try
                {
                    Ensure();
                    if (_logged) return;
                    _logged = true;
                    Plugin.Log.LogInfo("[Everheim/置き換え] 働くもの: 探検=" + ReplaceExploration.Active
                        + "（地図作成をまとめる=" + ReplaceExploration.MergeCartography + "）・料理=" + ReplaceCooking.Active
                        + "・鍛冶=" + ReplaceBlacksmithing.Active + "・農業=" + ReplaceFarming.Active
                        + "・採掘=" + ReplaceSkills.MiningOn + "・木こり=" + ReplaceSkills.LumberOn + "・採集=" + ReplaceSkills.ForagingOn
                        + "・牧畜=" + ReplaceSkills.RanchingOn + "・航海=" + ReplaceSkills.SailingOn + "・荷運び=" + ReplaceSkills.PackHorseOn
                        + "・不屈=" + ReplaceSkills.TenacityOn + "・見切り=" + ReplaceSkills.EvasionOn
                        + "（元の mod が入っているものは false＝元の mod に任せている）");
                }
                catch (Exception e) { Plugin.Log.LogWarning("[Everheim/置き換え] 設定で落ちた: " + e.Message); }
            }
        }
    }

    /// <summary>
    /// Everheim が作り直した mod のスキル（バニラの enum に無いもの）。毒耐性（Resistances.cs）と同じ型で登録する。
    /// </summary>
    internal sealed class ReplacedSkill
    {
        private static readonly List<ReplacedSkill> _all = new List<ReplacedSkill>();

        /// <summary>全部（各クラスの静的な初期化を先に走らせてから返す。言語の読み込みは mod の読み込み中にも来るため）。</summary>
        internal static List<ReplacedSkill> All
        {
            get
            {
                if (!_touched)
                {
                    _touched = true;
                    ReplacedSkill a = ReplaceExploration.Skill, b = ReplaceBlacksmithing.Skill, c = ReplaceSkills.Mining;
                }
                return _all;
            }
        }

        private static bool _touched;

        public readonly string Name;        // セーブに残る ID の元。元の mod と同じ名前にする（変えない）
        public readonly Skills.SkillType Id;
        public readonly Skills.SkillDef Def;
        public readonly string Ja, En, JaDesc, EnDesc, IconItem;
        private readonly Func<bool> _active;

        public ReplacedSkill(string name, string ja, string en, string jaDesc, string enDesc, string iconItem, Func<bool> active)
        {
            Name = name;
            Id = (Skills.SkillType)Math.Abs(name.GetStableHashCode());
            Ja = ja; En = en; JaDesc = jaDesc; EnDesc = enDesc; IconItem = iconItem;
            _active = active;
            Def = new Skills.SkillDef
            {
                m_skill = Id,
                m_description = "$skill_" + ((int)Id).ToString(CultureInfo.InvariantCulture) + "_description",
                m_increseStep = 1f,
            };
            SkillsReworkedBridge.Unmanaged.Add(Id);
            _all.Add(this);
        }

        public bool Active
        {
            get { try { return _active(); } catch { return false; } }
        }

        internal static ReplacedSkill Find(Skills.SkillType t)
        {
            foreach (ReplacedSkill s in All) if (s.Id == t) return s;
            return null;
        }

        internal static ReplacedSkill Find(string name)
        {
            foreach (ReplacedSkill s in All)
                if (string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(s.En, name, StringComparison.OrdinalIgnoreCase)) return s;
            return null;
        }
    }

    /// <summary>働いているスキルの定義を足す（スキル画面・GetSkillDef がそのまま拾う）。</summary>
    [HarmonyPatch(typeof(Skills), nameof(Skills.Awake))]
    public static class ReplacedSkill_Skills_Awake
    {
        private static void Postfix(Skills __instance)
        {
            try
            {
                foreach (ReplacedSkill s in ReplacedSkill.All)
                {
                    if (!s.Active) continue;
                    Sprite own = ReplaceSkillIcons.Get(s.Name);   // 専用の絵が最優先（木こりは Prefix でバニラの絵が先に入るので上書きする）。無ければ下のアイテムのアイコン
                    if (own != null) s.Def.m_icon = own;
                    if (s.Def.m_icon == null && ObjectDB.instance != null)
                    {
                        GameObject pf = ObjectDB.instance.GetItemPrefab(s.IconItem);
                        ItemDrop drop = pf != null ? pf.GetComponent<ItemDrop>() : null;
                        if (drop != null) s.Def.m_icon = drop.m_itemData.GetIcon();
                    }
                    if (__instance.m_skills != null && !__instance.m_skills.Contains(s.Def)) __instance.m_skills.Add(s.Def);
                }
            }
            catch (Exception e) { FirstN.Log("replace.skills", 3, "[Everheim/置き換え] スキルの定義で落ちた: " + e.Message); }
        }
    }

    /// <summary>Skills.Load は IsSkillValid が false の ID を読み飛ばす（＝外したら消える）。働いている自分の ID だけ true。</summary>
    [HarmonyPatch(typeof(Skills), "IsSkillValid")]
    public static class ReplacedSkill_Skills_IsSkillValid
    {
        private static void Postfix(Skills.SkillType type, ref bool __result)
        {
            if (__result) return;
            ReplacedSkill s = ReplacedSkill.Find(type);
            if (s != null && s.Active) __result = true;
        }
    }

    /// <summary>`raiseskill Exploration 10` などを通す（バニラは名前を enum で探すので見つからない）。</summary>
    [HarmonyPatch(typeof(Skills), nameof(Skills.CheatRaiseSkill))]
    public static class ReplacedSkill_Skills_CheatRaiseSkill
    {
        private static bool Prefix(Skills __instance, string name, float value)
        {
            ReplacedSkill s = ReplacedSkill.Find(name);
            if (s == null || !s.Active) return true;
            Skills.Skill skill = ResistSkill.Get(__instance, s.Id);
            if (skill == null) return true;
            skill.m_level = Mathf.Clamp(skill.m_level + value, 0f, 100f);
            skill.m_accumulator = 0f;
            Plugin.Log.LogInfo("[Everheim/置き換え] raiseskill: " + s.Ja + " Lv " + skill.m_level.ToString("0", CultureInfo.InvariantCulture));
            return false;
        }
    }

    /// <summary>スキルの名前と説明（日本語と英語）。働いているかに関わらず足す（言語の読み込みは mod の読み込みより先に来ることがあるため）。</summary>
    [HarmonyPatch(typeof(Localization), nameof(Localization.SetupLanguage))]
    public static class ReplacedSkill_Localization_SetupLanguage
    {
        private static readonly MethodInfo AddWord = AccessTools.Method(typeof(Localization), "AddWord");

        private static void Postfix(Localization __instance, string language)
        {
            try
            {
                if (AddWord == null) return;
                bool ja = language == "Japanese";
                foreach (ReplacedSkill s in ReplacedSkill.All)
                {
                    string id = ((int)s.Id).ToString(CultureInfo.InvariantCulture);
                    AddWord.Invoke(__instance, new object[] { "skill_" + id, ja ? s.Ja : s.En });
                    AddWord.Invoke(__instance, new object[] { "skill_" + id + "_description", ja ? s.JaDesc : s.EnDesc });
                }
            }
            catch (Exception e) { FirstN.Log("replace.loc", 3, "[Everheim/置き換え] 言葉の登録で落ちた: " + e.Message); }
        }
    }
}
