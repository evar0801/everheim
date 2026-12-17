using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// スキル開放のページと、全部の技の台帳（2026-11-19）。
    ///
    /// 作者の言葉:「技の右、取り消しの下に空きスペースがあるから、そこをスキル開放ページにしよう。ここにアクティブスキルとDAD参考にしたやつ以外の
    ///   ラバみたいなやつらを個々の新設ページにまとめよう。一旦アクティブスキルとかパッシブスキルとか全部ごっちゃの1マイページを作ろう。
    ///   名前で検索できるようにと、タグで検索できるようにしよう。最初のタグの数はは対応武器種ごと・パッシブ・アクティブだけでいいよ。」
    ///   （「1マイページ」は「1枚のページ」と読んだ＝推奨で決めた）
    ///
    ///   ・台帳 SkillCatalog: 武器の技（techniques.tsv の行）・パッシブ（ステップ・死中に活を得る・ラバ）・アクティブ（挑発）を1つの並びで持つ。
    ///   ・ページ: 名前の検索（入力欄）とタグ（すべて・パッシブ・アクティブ・武器の種類）。まだ覚えていないものを上に並べる。
    ///   ・覚える: 右のボタン「SP n」→ バニラの YesNoPopup で確かめる。覚えた後の右は、武器の技＝発動のキー、パッシブ＝オン／オフ、アクティブ＝設定済み／使用可能。
    ///   ・検索欄に打っている間は、持ち物の画面のキー（E で閉じる・Tab など）を止める（InventoryGui.Update を飛ばす。バニラもチャット・本の画面の間は同じく飛ばす）。
    /// </summary>
    internal enum SkillKind { Motion, Passive, Active }

    internal sealed class SkillEntry
    {
        public string Id;
        public SkillKind Kind;
        public Technique Tech;   // Motion のときだけ
    }

    internal static class SkillCatalog
    {
        public const string Taunt = "taunt";
        /// <summary>縮地（回避の仲間・段あり・SkillRanks.cs）。</summary>
        public const string Shukuchi = "shukuchi";
        /// <summary>跳び退き（回避の仲間・覚えるだけ・Backstep.cs）。</summary>
        public const string Backstep = "backstep";
        private static bool Ja() => SkillSystemUi.Ja();

        internal static List<SkillEntry> All()
        {
            var list = new List<SkillEntry>();
            // 回避の仲間（2026-11-19 作者「ローリングという名前のアクティブスキルを作る。中身はバニラの回避で」）
            list.Add(new SkillEntry { Id = DodgeChoice.Roll, Kind = SkillKind.Active });
            list.Add(new SkillEntry { Id = PassiveIds.Step, Kind = SkillKind.Active });
            list.Add(new SkillEntry { Id = Shukuchi, Kind = SkillKind.Active });
            list.Add(new SkillEntry { Id = Backstep, Kind = SkillKind.Active });
            if (TauntConfig.On) list.Add(new SkillEntry { Id = Taunt, Kind = SkillKind.Active });
            foreach (SkillBarEntry b in SkillBar.Entries) list.Add(new SkillEntry { Id = b.Id, Kind = SkillKind.Active });   // 登録の口（SkillBar.cs・2026-11-21）
            list.Add(new SkillEntry { Id = PassiveIds.Lighten, Kind = SkillKind.Passive });
            list.Add(new SkillEntry { Id = MiningLuck.Id, Kind = SkillKind.Passive });   // 掘り当て（MiningLuck.cs・2026-11-23）
            if (DungeonMappingConfig.On()) list.Add(new SkillEntry { Id = DungeonMapping.Id, Kind = SkillKind.Passive });   // マッピング（DungeonMapping.cs・PoC）
            if (LastStandConfig.On) list.Add(new SkillEntry { Id = PassiveIds.LastStand, Kind = SkillKind.Passive });
            if (SkillMule.Available()) list.Add(new SkillEntry { Id = PassiveIds.Mule, Kind = SkillKind.Passive });
            foreach (Technique t in Techniques.All()) list.Add(new SkillEntry { Id = t.Key, Kind = SkillKind.Motion, Tech = t });
            return list;
        }

        internal static string Name(SkillEntry e)
        {
            bool ja = Ja();
            switch (e.Id)
            {
                case Taunt: return ja ? "挑発" : "Taunt";
                case DodgeChoice.Roll: return ja ? "ローリング" : "Roll";
                case Shukuchi: return ja ? "縮地" : "Shukuchi";
                case Backstep: return ja ? "跳び退き" : "Backstep";
                case PassiveIds.Lighten: return ja ? "軽量化-資材と鉱石" : "Lightweight: Materials & Ore";
                case DungeonMapping.Id: return ja ? "マッピング" : "Mapping";
                case MiningLuck.Id: return ja ? "掘り当て" : "Lucky Strike";
                case PassiveIds.Step: return ja ? "ステップ" : "Quickstep";
                case PassiveIds.LastStand: return ja ? "死中に活を得る" : "Last Stand";
                case PassiveIds.Mule: return ja ? "ラバ" : "Pack Mule";
            }
            SkillBarEntry b = SkillBar.Find(e.Id);
            if (b != null) return SkillBar.NameOf(b);
            return e.Tech != null ? e.Tech.Name : e.Id;
        }

        internal static string SkillName(Skills.SkillType t) => Localization.instance.Localize("$skill_" + t.ToString().ToLowerInvariant());

        /// <summary>武器の種類の名前。剣は片手剣と両手剣に分ける（2026-11-19 作者「両手剣と片手剣は分けましょう」）。技の表の Swords の行は片手剣。</summary>
        internal static string WeaponName(Skills.SkillType t, bool twoHanded = false)
        {
            if (t != Skills.SkillType.Swords) return SkillName(t);
            bool ja = Ja();
            return twoHanded ? (ja ? "両手剣" : "Two-handed sword") : (ja ? "片手剣" : "One-handed sword");
        }

        private static Sprite SkillIcon(Player p, Skills.SkillType t) => p?.GetSkills().m_skills.FirstOrDefault(s => s.m_skill == t)?.m_icon;

        internal static Sprite Icon(Player p, SkillEntry e)
        {
            switch (e.Id)
            {
                case Taunt: return SkillIcon(p, Skills.SkillType.Blocking);
                case DodgeChoice.Roll: return SkillIcon(p, Skills.SkillType.Dodge);
                case Shukuchi: return SkillIcon(p, Skills.SkillType.Run);
                case Backstep: return SkillIcon(p, Skills.SkillType.Jump);
                case PassiveIds.Lighten: return SkillIcon(p, Skills.SkillType.Pickaxes);
                case DungeonMapping.Id: return ReplaceSkillIcons.Get("Exploration") ?? SkillIcon(p, Skills.SkillType.Run);
                case MiningLuck.Id: return SkillIcon(p, Skills.SkillType.Pickaxes);
                case PassiveIds.Step: return ReplaceSkillIcons.Get("Evasion") ?? SkillIcon(p, Skills.SkillType.Dodge);
                case PassiveIds.LastStand: return ReplaceSkillIcons.Get("LastStand") ?? SkillIcon(p, Skills.SkillType.Blocking);
                case PassiveIds.Mule: return ReplaceSkillIcons.Get("PackHorse") ?? SkillIcon(p, Skills.SkillType.Swim);
            }
            SkillBarEntry b = SkillBar.Find(e.Id);
            if (b != null) return SkillBar.IconOf(p, b);
            return e.Tech != null ? SkillIcon(p, e.Tech.Skill) : null;
        }

        internal static bool Have(SkillState st, SkillEntry e)
        {
            if (st == null) return false;
            switch (e.Id)
            {
                case Taunt: return st.Taunt;
                case DodgeChoice.Roll: return true;   // 誰でも持っている（バニラの回避）
                case Shukuchi:
                case Backstep:
                case DungeonMapping.Id:
                case MiningLuck.Id:
                case PassiveIds.Lighten: return st.RankOf(e.Id) > 0;
                case PassiveIds.Step: return st.Step;
                case PassiveIds.LastStand: return st.LastStandHave;
                case PassiveIds.Mule: return st.Mule > 0;
            }
            SkillBarEntry b = SkillBar.Find(e.Id);
            if (b != null) return SkillBar.Has(Player.m_localPlayer, b);
            return e.Tech != null && st.Learned.Contains(e.Tech.Key);
        }

        /// <summary>ラバを次のランクへ上げるのに足りない力（SP 1 で1点・一緒に振る）。</summary>
        internal static int MuleStrLack(SkillState st) =>
            st.Mule >= SkillSystemConfig.MuleMax ? 0 : Math.Max(0, SkillSystemConfig.MuleStr(st.Mule + 1) - st.Attrs[(int)Attr.Strength]);

        /// <summary>次に覚える（上げる）値段。もう覚えられないなら -1。</summary>
        internal static int Cost(SkillState st, SkillEntry e)
        {
            if (st == null) return -1;
            switch (e.Id)
            {
                case Taunt: return st.Taunt ? -1 : TauntConfig.Sp;
                case DodgeChoice.Roll: return -1;
                case Shukuchi:
                case Backstep:
                case DungeonMapping.Id:
                case MiningLuck.Id:
                case PassiveIds.Lighten: return SkillRanks.Cost(st, e.Id);
                case PassiveIds.Step: return st.Step ? -1 : SkillSystemConfig.StepSp();
                case PassiveIds.LastStand: return st.LastStandHave ? -1 : LastStandConfig.Sp;
                case PassiveIds.Mule: return st.Mule >= SkillSystemConfig.MuleMax ? -1 : SkillSystemConfig.MuleSp(st.Mule + 1) + MuleStrLack(st);
            }
            return e.Tech == null || Have(st, e) ? -1 : SkillLoadout.Cost(e.Tech);
        }

        internal static bool LevelOk(Player p, SkillEntry e) => e.Tech == null || SkillLoadout.LevelOk(p, e.Tech);

        internal static bool Learn(Player p, SkillEntry e, out string why)
        {
            var none = new Dictionary<Skills.SkillType, int>();
            switch (e.Id)
            {
                case Taunt: return SkillSystem.Commit(p, new int[7], none, false, 0, true, out why);
                case Shukuchi:
                case Backstep:
                case DungeonMapping.Id:
                case MiningLuck.Id:
                case PassiveIds.Lighten: return SkillRanks.Up(p, e.Id, out why);
                case PassiveIds.Step: return SkillSystem.Commit(p, new int[7], none, true, out why);
                case PassiveIds.LastStand: return SkillSystem.Commit(p, new int[7], none, false, 0, false, true, out why);
                case PassiveIds.Mule:
                    {
                        SkillState st = SkillSystem.Of(p);
                        int[] a = new int[7];
                        if (st != null) a[(int)Attr.Strength] = MuleStrLack(st);
                        return SkillSystem.Commit(p, a, none, false, 1, out why);
                    }
            }
            if (e.Tech == null) { why = "none"; return false; }
            return SkillLoadout.Learn(p, e.Tech, out why);
        }

        internal static void ConfirmLearn(Player p, SkillEntry e, Action after)
        {
            SkillState st = SkillSystem.Of(p);
            int cost = Cost(st, e);
            if (st == null || cost < 0) return;
            string body;
            if (e.Tech != null) body = WeaponName(e.Tech.Skill) + "  Lv" + e.Tech.Level + "\nSP " + cost;
            else if (e.Id == PassiveIds.Mule)
            {
                int lack = MuleStrLack(st);
                body = st.Mule + " → " + (st.Mule + 1) + (lack > 0 ? "\n" + SkillSystemUi.AttrName(Attr.Strength) + " +" + lack : "") + "\nSP " + cost;
            }
            else if (SkillRanks.IsRanked(e.Id) && SkillRanks.MaxOf(e.Id) > 1) body = "Lv" + st.RankOf(e.Id) + " → " + (st.RankOf(e.Id) + 1) + "\nSP " + cost;
            else body = "SP " + cost;
            UnifiedPopup.Push(new YesNoPopup(Name(e), body, () =>
            {
                UnifiedPopup.Pop();
                if (!Learn(p, e, out string why)) FirstN.Log("su_learn", 3, $"{SkillSystem.Tag} 覚えられなかった: {e.Id} {why}");
                after?.Invoke();
            }, () => UnifiedPopup.Pop(), false));
        }

        // ---------------- パッシブ（オン・オフ） ----------------

        internal static bool On(Player p, SkillState st, SkillEntry e)
        {
            if (!Have(st, e)) return false;
            return !st.PassiveOff.Contains(e.Id);
        }

        /// <summary>パッシブを入れる／切る。休息中だけ（技の付け外しと同じ・SkillLoadout.RestOk）。ステップは回避の枠（DodgeChoice）と同じ物。</summary>
        internal static void Toggle(Player p, SkillEntry e)
        {
            SkillState st = SkillSystem.Of(p);
            if (st == null || !Have(st, e)) return;
            if (!SkillLoadout.RestOk(p)) return;
            bool turnOff = !st.PassiveOff.Contains(e.Id);
            if (turnOff && e.Id == PassiveIds.Mule && SkillMule.HasItemsInMuleRows(p, st))
            {
                // 段が消えると中の物が落ちるので、先に空けてもらう（振り直しと同じ）
                p.Message(MessageHud.MessageType.Center, Ja() ? "ラバの段を空ける" : "Empty the Pack Mule rows");
                return;
            }
            if (turnOff) st.PassiveOff.Add(e.Id); else st.PassiveOff.Remove(e.Id);
            SkillSystem.Save(p, st);
            if (e.Id == PassiveIds.Mule) SkillMule.Sync(p, st);
            if (e.Id == PassiveIds.Lighten) Lighten.Refresh(p);
            Plugin.Log.LogInfo($"{SkillSystem.Tag} パッシブ {e.Id} を{(turnOff ? "オフ" : "オン")}にした");
        }

        // ---------------- アクティブ ----------------

        /// <summary>Z・X・C のどれかの枠に載っているか（2026-11-19「アクティブスキルならzxcのどれかを取るから"使用可能"と書くか"設定済み"とかくかの二択」）。</summary>
        internal static bool Bound(SkillEntry e) => ActiveBar.SlotOf(SkillSystem.Of(Player.m_localPlayer), e.Id) >= 0;

        /// <summary>アクティブを出す（枠のキー＝ActiveBar.FireKeys から）。アクティブが増えたらここに足す。</summary>
        internal static bool Fire(Player p, SkillEntry e, out string why)
        {
            why = "";
            switch (e.Id)
            {
                case Taunt: return Everheim.Taunt.TryStart(p, out why);
            }
            if (DodgeChoice.IsDodge(e.Id)) return DodgeChoice.Fire(p, out why);
            SkillBarEntry b = SkillBar.Find(e.Id);
            if (b != null) return SkillBar.FireOf(p, b, out why);
            why = "unknown";
            return false;
        }

        // ---------------- 表示 ----------------

        /// <summary>覚えた後の右の字: 武器の技＝発動のキー、パッシブ＝オン／オフ、アクティブ＝設定済み／使用可能。</summary>
        internal static string StateText(Player p, SkillState st, SkillEntry e)
        {
            bool ja = Ja();
            switch (e.Kind)
            {
                case SkillKind.Motion:
                    {
                        int i = ActiveBar.IndexOf(e.Tech.Id);
                        // その段の枠にアクティブが載っている間は、武器の技は出ない
                        return i >= 0 && ActiveBarConfig.On() && !ActiveBar.TierTaken(p, e.Tech.Id) ? ActiveBar.KeyLabel(i) : "---";
                    }
                case SkillKind.Passive: return On(p, st, e) ? (ja ? "オン" : "On") : (ja ? "オフ" : "Off");
                default: return Bound(e) ? (ja ? "設定済み" : "Set") : (ja ? "使用可能" : "Available");
            }
        }

        /// <summary>段のあるスキルの説明: 今の段と次の段の数値・SP。</summary>
        private static string RankTip(SkillState st, string id, Func<int, string> at)
        {
            int lv = st != null ? st.RankOf(id) : 0;
            var parts = new List<string>();
            if (lv > 0) parts.Add("Lv" + lv + "  " + at(lv));
            if (lv < SkillRanksConfig.Max) parts.Add("Lv" + (lv + 1) + "  " + at(lv + 1) + "\nSP " + SkillRanksConfig.Sp(id, lv + 1));
            return string.Join("\n", parts);
        }

        internal static string TagText(SkillEntry e)
        {
            bool ja = Ja();
            switch (e.Kind)
            {
                case SkillKind.Motion: return WeaponName(e.Tech.Skill);
                case SkillKind.Passive: return ja ? "パッシブ" : "Passive";
                default: return ja ? "アクティブ" : "Active";
            }
        }

        /// <summary>タグ: "all"・"locked"（未解放）・"unlocked"（解放済み）・"passive"・"active"・"w:武器のスキル名"。</summary>
        internal static bool Match(SkillEntry e, string tag, SkillState st)
        {
            if (string.IsNullOrEmpty(tag) || tag == "all") return true;
            // 未解放と解放済みを分ける（2026-11-19 作者「解放と解放されていないので分ける理由として、スキルレベルをSP使ってあげるという選択肢も考えられるからだね」）
            if (tag == "locked") return !Have(st, e);
            if (tag == "unlocked") return Have(st, e);
            if (tag == "passive") return e.Kind == SkillKind.Passive;
            if (tag == "active") return e.Kind == SkillKind.Active;
            return e.Tech != null && tag == "w:" + e.Tech.Skill;
        }

        /// <summary>説明の窓（数値だけ）。</summary>
        internal static string Tip(Player p, SkillState st, SkillEntry e)
        {
            bool ja = Ja();
            switch (e.Id)
            {
                case Taunt: return SkillSystemUi.TauntTip();
                case PassiveIds.Step: return SkillSystemUi.StepTip();
                case DodgeChoice.Roll: return ja ? "スタミナ " + ServerConfig.Num(p != null ? p.m_dodgeStaminaUsage : 10f) : "Stamina " + ServerConfig.Num(p != null ? p.m_dodgeStaminaUsage : 10f);
                case Shukuchi: return RankTip(st, e.Id, lv => (ja ? "速さ +" : "Speed +") + Mathf.RoundToInt(SkillRanksConfig.Speed(lv) * 100f) + "%  " + ServerConfig.Num(SkillRanksConfig.Seconds()) + (ja ? "秒" : "s")
                    + "\n" + (ja ? "移動速度 " : "Movement ") + Mathf.RoundToInt(SkillRanksConfig.Limit(lv) * 100f) + (ja ? "% 以下は不可" : "% or less: no"));
                case Backstep:
                    {
                        string sta = ServerConfig.Num((p != null ? p.m_dodgeStaminaUsage : 10f) * BackstepSkill.StaminaMult());
                        string d = ServerConfig.Num(global::Everheim.Backstep.DefaultDistance), t = ServerConfig.Num(global::Everheim.Backstep.DefaultDuration);
                        string inv = ServerConfig.Num(BackstepSkill.InvincibleSeconds());
                        return ja ? $"後ろへ {d}m・{t}秒\n無敵 {inv}秒\nスタミナ {sta}\nSP {BackstepSkill.Sp()}"
                                  : $"Back {d}m / {t}s\nInvincible {inv}s\nStamina {sta}\nSP {BackstepSkill.Sp()}";
                    }
                case PassiveIds.Lighten: return RankTip(st, e.Id, lv => (ja ? "木材・石・鉱石の重さ -" : "Wood, stone, ore weight -") + Mathf.RoundToInt(SkillRanksConfig.LightenFrac(lv) * 100f) + "%");
                case PassiveIds.Mule: return SkillSystemUi.MuleTip(st);
                case DungeonMapping.Id: return RankTip(st, e.Id, lv => DungeonMapping.TipAt(lv, ja));
                case MiningLuck.Id: return RankTip(st, e.Id, lv => MiningLuck.TipAt(lv, ja));
                case PassiveIds.LastStand:
                    return ja
                        ? $"体力 {Mathf.RoundToInt(LastStandConfig.Min * 100f)}% 以上 → 体力 1\n待ち {ServerConfig.Num(LastStandConfig.Cd)}秒・状態異常を受けない {ServerConfig.Num(LastStandConfig.Imm)}秒\nSP {LastStandConfig.Sp}"
                        : $"Health {Mathf.RoundToInt(LastStandConfig.Min * 100f)}%+ → 1 HP\nCooldown {ServerConfig.Num(LastStandConfig.Cd)}s / ailment immunity {ServerConfig.Num(LastStandConfig.Imm)}s\nSP {LastStandConfig.Sp}";
            }
            SkillBarEntry sb = SkillBar.Find(e.Id);
            if (sb != null) return SkillBar.TipOf(p, sb);
            if (e.Tech == null) return "";
            int i = ActiveBar.IndexOf(e.Tech.Id);
            string key = i >= 0 ? ActiveBar.KeyLabel(i) : "-";
            return $"{WeaponName(e.Tech.Skill)}  Lv{e.Tech.Level}\n{(ja ? "キー" : "Key")} {key}\nSP {SkillLoadout.Cost(e.Tech)}";
        }

        /// <summary>
        /// 技の画面でカーソルを合わせたときの説明（持ち物の品の説明と同じ窓・2026-11-21）。
        /// 作者の言葉:「アクティブスキルの効果をカーソル合わせたらアイテムのツールチップみたいに出すようにして。それも結構詳細に。」
        /// 1段目に何が起きるか・どう出すか、空行の後に数値（Tip）。
        /// </summary>
        internal static string DetailTip(Player p, SkillState st, SkillEntry e)
        {
            bool ja = Ja();
            string what = "";
            switch (e.Id)
            {
                case DodgeChoice.Roll:
                    what = ja ? "回避の枠（4つ目）に載せると、回避のキー・盾を構えてジャンプ・しゃがんでジャンプのどれでも、動いている方へ転がる（バニラの回避）。転がっている間は攻撃を受けない。誰でも最初から持っている。"
                              : "In the dodge slot (4th): dodge key, block+jump or crouch+jump rolls the way you move (vanilla dodge). No damage while rolling. Everyone has it.";
                    break;
                case PassiveIds.Step:
                    what = ja ? "回避の枠（4つ目）に載せると、回避のキー・盾を構えてジャンプ・しゃがんでジャンプのどれでも、動いている方へ素早く踏み込む。どの武器・盾でも出せる。攻撃の途中でも振りを止めて出せる。間を空けずに続けて出せるが、続けるほどスタミナが増える。前と横は大きく、後ろは短く動く。"
                              : "In the dodge slot (4th): dodge key, block+jump or crouch+jump dashes the way you move. Any weapon or shield. Cancels your attack. Can chain; each chained step costs more stamina. Long to the front/sides, short to the back.";
                    break;
                case Shukuchi:
                    what = ja ? "回避の枠（4つ目）に載せると、回避のキー・盾を構えてジャンプ・しゃがんでジャンプのどれでも、一瞬だけ走る速さが上がる。転がらずに間合いを詰める・離す。装備で足が重いと出ない（段を上げると重さの制限がゆるむ）。"
                              : "In the dodge slot (4th): dodge key, block+jump or crouch+jump gives a short burst of run speed. Blocked when gear slows you too much (eased at higher ranks).";
                    break;
                case Backstep:
                    what = ja ? "回避の枠（4つ目）に載せると、回避のキー・盾を構えてジャンプ・しゃがんでジャンプのどれでも、後ろへ大きく跳び退く。跳んでいる間は攻撃を受けない。攻撃の最中は出ない（攻撃を止めて出すのはステップだけ）。"
                              : "In the dodge slot (4th): dodge key, block+jump or crouch+jump leaps far backward. Invincible during the leap. Not during attacks (only the quickstep cancels attacks).";
                    break;
                case DungeonMapping.Id:
                    what = ja ? "ダンジョンの中で、通った道を地図に記録する。段を上げると、入った部屋の形・隣の部屋・箱・出口・近くの部屋も描く。"
                              : "Inside dungeons, records the path you walked on the map. Higher ranks add room shapes, next rooms, chests, exits and nearby rooms.";
                    break;
                case Taunt:
                    what = ja ? "盾を打ち鳴らして、周りの敵の狙いを自分へ向ける。打ち鳴らす間は足が遅くなるが、盾の構えで攻撃を受け止める。盾を持っているときだけ出せる。"
                              : "Bang your shield to draw nearby enemies' aggro. You move slower but block with your shield. Needs a shield.";
                    break;
                default:
                    if (e.Tech != null)
                    {
                        Technique t = e.Tech;
                        string stam = t.Stamina >= 0f ? ServerConfig.Num(t.Stamina) : (ja ? "武器どおり" : "as weapon");
                        what = ja ? $"{WeaponName(t.Skill)}を持っているときに、載せた枠のキーで出す技。\n威力 ×{ServerConfig.Num(t.Damage)}・スタミナ {stam}・待ち {ServerConfig.Num(t.Cooldown)}秒"
                                  : $"Weapon technique for {WeaponName(t.Skill)}, fired with its slot key.\nDamage x{ServerConfig.Num(t.Damage)} / stamina {stam} / cooldown {ServerConfig.Num(t.Cooldown)}s";
                    }
                    break;
            }
            string state = StateText(p, st, e);
            string nums = Tip(p, st, e);
            string head = string.IsNullOrEmpty(what) ? "" : what;
            if (!string.IsNullOrEmpty(state)) head += (head.Length > 0 ? "\n\n" : "") + "<color=#FFA31A>" + state + "</color>";
            if (!string.IsNullOrEmpty(nums)) head += (head.Length > 0 ? "\n\n" : "") + nums;
            return head;
        }
    }

    internal static class SkillUnlock
    {
        private const string Root = "everheim_unlock";
        private static GameObject _win;
        private static RectTransform _tags, _list, _foot;
        private static TMP_InputField _search;
        private static string _tag = "all", _query = "";
        private static float _listScroll;   // 一覧を送った量（作り直しても保つ）
        private static float _tagsBottom;
        internal static string LastBuild = "";

        private static bool Ja() => SkillSystemUi.Ja();

        internal static bool IsOpen() => _win != null && _win.activeSelf;

        /// <summary>検索欄に打っている最中か（その間は持ち物の画面のキーを止める）。</summary>
        internal static bool Typing() => IsOpen() && _search != null && _search.isFocused;

        internal static void Open()
        {
            Player p = Player.m_localPlayer;
            InventoryGui g = InventoryGui.instance;
            if (p == null || g == null || g.m_skillsDialog == null || SkillSystem.Of(p) == null) return;
            if (!InventoryGui.IsVisible()) g.Show(null);
            if (g.IsSkillsPanelOpen) g.m_skillsDialog.OnClose();
            SkillLoadout.Close();
            MagicUI.SpellBookWindow.Close();
            try { Build(g.m_skillsDialog); }
            catch (Exception e) { Plugin.Log.LogWarning($"{SkillSystem.Tag} スキル開放の画面を組めなかった: {e}"); return; }
            _win.SetActive(true);
            _win.transform.SetAsLastSibling();
            _listScroll = 0f;   // 開いたときは一覧の頭から（前に送った位置のまま途中から出ていた・2026-11-23 通し試験の写真）
            try { Refresh(); }
            catch (Exception e) { Plugin.Log.LogWarning($"{SkillSystem.Tag} スキル開放の画面を埋められなかった: {e}"); Close(); }
        }

        internal static void Close()
        {
            if (_win == null) return;
            if (_search != null) _search.DeactivateInputField();
            _win.SetActive(false);
        }

        private static float W => SsLayout.Get("suW", 980f);
        private static float H => SsLayout.Get("suH", 620f);
        private const float Pad = 18f;

        private static void Build(SkillsDialog dlg)
        {
            if (_win != null) return;
            _win = SkillUiKit.Window(dlg, Root, W, H);
            SkillUiKit.Text(_win.transform, "title", Ja() ? "スキル開放" : "Skills", W / 2f - 150f, -Pad, 300f, 34f, 26f, TextAlignmentOptions.Center);
            SkillUiKit.Btn(_win.transform, "to_tech", Ja() ? "技" : "Techniques", Pad, -Pad, 110f, 34f, SkillLoadout.Open);
            SkillUiKit.Btn(_win.transform, "close", "X", W - Pad - 36f, -Pad, 36f, 36f, Close);
            _search = SkillUiKit.Input(_win.transform, "search", Pad, -64f, 260f, 34f, Ja() ? "検索" : "Search", 20f);
            if (_search != null)
                _search.onValueChanged.AddListener(s => { _query = (s ?? "").Trim(); _listScroll = 0f; RefreshList(); });
            _tags = SkillUiKit.Area(_win.transform, "tags", Pad + 272f, -64f, W - Pad * 2f - 272f, 120f);
            _list = SkillUiKit.Area(_win.transform, "list", Pad, -170f, W - Pad * 2f, H - 170f - 60f);
            _foot = SkillUiKit.Area(_win.transform, "foot", Pad, -(H - 52f), W - Pad * 2f, 40f);
            LastBuild = "window ok";
            Plugin.Log.LogInfo($"{SkillSystem.Tag} スキル開放の画面を組んだ");
        }

        /// <summary>タグの並び（すべて・パッシブ・アクティブ・武器の種類）。</summary>
        private static List<KeyValuePair<string, string>> Tags()
        {
            bool ja = Ja();
            var r = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("all", ja ? "すべて" : "All"),
                new KeyValuePair<string, string>("locked", ja ? "未解放" : "Locked"),
                new KeyValuePair<string, string>("unlocked", ja ? "解放済み" : "Unlocked"),
                new KeyValuePair<string, string>("passive", ja ? "パッシブ" : "Passive"),
                new KeyValuePair<string, string>("active", ja ? "アクティブ" : "Active"),
            };
            foreach (Skills.SkillType s in Techniques.All().Select(t => t.Skill).Distinct())
                r.Add(new KeyValuePair<string, string>("w:" + s, SkillCatalog.WeaponName(s)));
            return r;
        }

        internal static void Refresh()
        {
            if (!IsOpen()) return;
            SkillUiKit.Clear(_tags);
            // タグの幅は字に合わせる。前は 100 の決め打ちで「One-handed sword」「Elemental Magic」が隣のタグに重なった（2026-11-23 通し試験）
            float x = 0f, y = 0f, th = 30f, gap = 6f, areaW = _tags.rect.width;
            foreach (var kv in Tags())
            {
                string id = kv.Key;
                Button b = SkillUiKit.Btn(_tags, "tag_" + id, kv.Value, 0f, 0f, 100f, th, () => { _tag = id; _listScroll = 0f; Refresh(); });
                if (b == null) continue;
                TMP_Text bt = b.GetComponentInChildren<TMP_Text>(true);
                float tw = Mathf.Max(72f, (bt != null ? bt.GetPreferredValues(kv.Value).x : 80f) + 22f);
                if (x > 0f && x + tw > areaW + 0.5f) { x = 0f; y -= th + gap; }
                SkillSystemUi.SetRect(b.gameObject, x, y, 0f, 0f);
                ((RectTransform)b.transform).sizeDelta = new Vector2(tw, th);
                if (id == _tag) SkillUiKit.Label(b, "<color=#FFA31A>" + kv.Value + "</color>");
                x += tw + gap;
            }
            _tagsBottom = y - th;
            // 一覧はタグの下から（タグの行数で上下する）
            float top = -64f + _tagsBottom - 12f;
            top = Mathf.Min(top, -64f - 34f - 12f);
            SkillSystemUi.SetRect(_list.gameObject, Pad, top, W - Pad * 2f, H + top - 60f);
            RefreshList();
        }

        private static void RefreshList()
        {
            if (!IsOpen()) return;
            Player p = Player.m_localPlayer;
            SkillState st = SkillSystem.Of(p);
            SkillsDialog dlg = InventoryGui.instance?.m_skillsDialog;
            if (p == null || st == null || dlg == null) { Close(); return; }
            SkillUiKit.Clear(_list);
            SkillUiKit.Clear(_foot);

            List<SkillEntry> all = SkillCatalog.All()
                .Where(e => SkillCatalog.Match(e, _tag, st))
                .Where(e => _query.Length == 0 || SkillCatalog.Name(e).IndexOf(_query, StringComparison.OrdinalIgnoreCase) >= 0
                            || (e.Tech != null && e.Tech.Id.IndexOf(_query, StringComparison.OrdinalIgnoreCase) >= 0))
                .Select((e, i) => new { e, i })
                .OrderBy(x => SkillCatalog.Cost(st, x.e) >= 0 ? 0 : 1)   // まだ覚えていない（上げられる）ものを上に
                .ThenBy(x => x.i)
                .Select(x => x.e).ToList();

            // 一覧は縦に送る（前は「< 1/5 >」のページ送りで、ページの字が「1 …」に切れていた・2026-11-23 通し試験）
            float rowH = 40f, gap = 4f, btnW = 130f;
            float contentH = Math.Max(1, all.Count) * (rowH + gap);
            RectTransform sc = SkillUiKit.Scroll(_list, "scroll", 0f, 0f, _list.rect.width, _list.rect.height, contentH, _listScroll, v => _listScroll = v);
            Transform host = sc != null ? (Transform)sc : _list;
            float lw = _list.rect.width - (sc != null ? 14f : 0f);
            float y = 0f;
            foreach (SkillEntry e in all)
            {
                SkillEntry ee = e;
                string name = SkillCatalog.Name(e);
                if (e.Id == PassiveIds.Mule) name += "  " + st.Mule + "/" + SkillSystemConfig.MuleMax;
                if (SkillRanks.IsRanked(e.Id) && SkillRanks.MaxOf(e.Id) > 1) name += "  " + st.RankOf(e.Id) + "/" + SkillRanks.MaxOf(e.Id);
                bool have = SkillCatalog.Have(st, e);
                SkillUiKit.Row(dlg, host, "r_" + e.Id, 0f, y, lw - btnW - 10f, rowH, SkillCatalog.Icon(p, e),
                    have ? "<color=#FFA31A>" + name + "</color>" : name, SkillCatalog.TagText(e), SkillCatalog.Name(e), SkillCatalog.Tip(p, st, e), _win.transform);
                int cost = SkillCatalog.Cost(st, e);
                if (cost >= 0)
                {
                    bool lvOk = SkillCatalog.LevelOk(p, e);
                    string label = lvOk ? "SP " + cost : "Lv" + e.Tech.Level;
                    SkillUiKit.Btn(host, "b_" + e.Id, label, lw - btnW, y - 2f, btnW, rowH - 4f,
                        () => SkillCatalog.ConfirmLearn(p, ee, RefreshList), lvOk && cost <= st.Available);
                }
                else
                {
                    SkillUiKit.Text(host, "s_" + e.Id, SkillCatalog.StateText(p, st, e), lw - btnW, y - 2f, btnW, rowH - 4f, 22f, TextAlignmentOptions.Center)
                        ?.SetColor(SkillUiKit.Orange);
                }
                y -= rowH + gap;
            }
            if (all.Count == 0)
                SkillUiKit.Text(host, "none", "---", 0f, 0f, lw, rowH, 22f, TextAlignmentOptions.Center)?.SetColor(SkillUiKit.Dim);

            // 下: SP とページ
            float fw = _foot.rect.width;
            SkillUiKit.Text(_foot, "sp", "SP " + st.Available, 0f, 0f, 200f, 36f, 24f, TextAlignmentOptions.Left);
        }

        internal static void Tick()
        {
            if (!IsOpen()) return;
            if (!InventoryGui.IsVisible()) Close();
            else if (InventoryGui.instance != null && InventoryGui.instance.IsSkillsPanelOpen) Close();
        }
    }

    internal static class TmpTextExt
    {
        internal static void SetColor(this TMP_Text t, Color c) { if (t != null) t.color = c; }
    }

    [HarmonyPatch(typeof(Hud), "Update")]
    internal static class SkillUnlock_Tick
    {
        private static void Postfix() { try { SkillUnlock.Tick(); } catch (Exception e) { FirstN.Log("su_tick", 3, $"{SkillSystem.Tag} スキル開放の画面で落ちた: {e.Message}"); } }
    }

    /// <summary>検索欄に打っている間は、持ち物の画面のキー（E・Tab・数字など）を止める。</summary>
    [HarmonyPatch(typeof(InventoryGui), "Update")]
    internal static class SkillUnlock_TypingGuard
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix()
        {
            try { return !SkillUnlock.Typing(); }
            catch (Exception) { return true; }   // 2026-11-21: ここで落ちると持ち物の画面の更新が毎フレーム止まる
        }
    }
}
