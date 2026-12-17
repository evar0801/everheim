using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 確かめる用のコマンド `everheim_magic`（F5 の窓）。画面（MagicUI）ができるまでの操作の口でもある。
    ///   list [語]            知っている魔法（語で絞る）。習得点・属性・段階・天井つき
    ///   status               選んでいる魔法・いま出る魔法・属性スキル・封印
    ///   set <id>|none        いま撃つ魔法を選ぶ（習得済みだけ）
    ///   seal <量>            1体につき封印する最大体力を決める
    ///   release              封印を全部戻し、近くの自分の召喚を解く
    ///   learn <id>|all       習得する（devcommands のときだけ）
    ///   forget <id>|all      習得を消す（devcommands のときだけ）
    ///   points <id> <点>     習得点を決める（devcommands のときだけ）
    ///   skill <属性> <Lv>    属性スキルを決める（炎 氷 雷 毒 霊 回復。devcommands のときだけ）
    ///   caps                 段階ごとの天井と、天井で縮む品の一覧（ログへ）
    ///   selftest             決まりごとの計算を、手元の品で確かめてログへ（撃たずに分かる範囲）
    /// </summary>
    internal static class MagicCommands
    {
        internal static void Install()
        {
            new Terminal.ConsoleCommand("everheim_magic",
                "[list|status|set <id>|seal <量>|release|learn|forget|points|skill|caps|selftest] 魔法の仕組み（習得・属性スキル・封印・天井）を見る・試す",
                Command);
        }

        private static bool Cheat(Terminal.ConsoleEventArgs args)
        {
            if (Terminal.m_cheat || (Player.m_localPlayer != null && Player.m_debugMode)) return true;
            args.Context.AddString("devcommands のときだけ使える");
            return false;
        }

        private static void Say(Terminal.ConsoleEventArgs args, string s)
        {
            args.Context.AddString(s);
            Plugin.Log.LogInfo(MagicConfig.Tag + " " + s);
        }

        private static void Command(Terminal.ConsoleEventArgs args)
        {
            Player p = Player.m_localPlayer;
            if (p == null) { args.Context.AddString("プレイヤーがいない"); return; }
            string sub = args.Length > 1 ? args[1].ToLowerInvariant() : "status";
            string a2 = args.Length > 2 ? args[2] : "";
            try
            {
                switch (sub)
                {
                    case "list":
                        foreach (MagicSpellInfo s in MagicSpells.All())
                        {
                            if (a2.Length > 0 && s.Id.IndexOf(a2, StringComparison.OrdinalIgnoreCase) < 0 && s.Name.IndexOf(a2, StringComparison.OrdinalIgnoreCase) < 0) continue;
                            Say(args, Row(p, s));
                        }
                        break;
                    case "status":
                        Status(p, args);
                        break;
                    case "set":
                        if (a2.Length == 0 || a2 == "none") { MagicApi.SetActive(p, ""); Say(args, "選んでいる魔法を外した"); break; }
                        Say(args, MagicApi.SetActive(p, a2) ? "選んだ: " + a2 : "選べない（知らない ID か、習得していない）: " + a2);
                        break;
                    case "seal":
                        if (float.TryParse(a2, NumberStyles.Float, CultureInfo.InvariantCulture, out float sv) && sv >= 1f)
                        {
                            MagicBook.SetSealAmount(p, sv);
                            Say(args, $"封印の量 {MagicConfig.N(MagicBook.SealAmount(p))}（召喚の体力 {MagicConfig.N(MagicBook.SealAmount(p) * MagicSummon.Ratio(p))}）");
                        }
                        else Say(args, $"封印の量 {MagicConfig.N(MagicBook.SealAmount(p))}（everheim_magic seal <1以上の数>）");
                        break;
                    case "release":
                        Say(args, "封印を戻した: " + MagicSummon.ReleaseAll(p, "コマンド") + " 体");
                        break;
                    case "learn":
                        if (!Cheat(args)) break;
                        foreach (MagicSpellInfo s in Pick(a2)) MagicBook.SetPoints(p, s.Id, MagicConfig.LearnPointsNow);
                        Say(args, "習得: " + a2 + "（" + Pick(a2).Count + " 件）");
                        break;
                    case "forget":
                        if (!Cheat(args)) break;
                        foreach (MagicSpellInfo s in Pick(a2)) MagicBook.SetPoints(p, s.Id, 0f);
                        Say(args, "習得を消した: " + a2 + "（" + Pick(a2).Count + " 件）");
                        break;
                    case "points":
                        if (!Cheat(args)) break;
                        if (MagicSpells.Get(a2) != null && args.Length > 3 && float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float pv))
                        {
                            MagicBook.SetPoints(p, a2, Mathf.Clamp(pv, 0f, MagicConfig.LearnPointsNow));
                            Say(args, Row(p, MagicSpells.Get(a2)));
                        }
                        else Say(args, "everheim_magic points <id> <点>");
                        break;
                    case "skill":
                        if (!Cheat(args)) break;
                        int i = MagicElements.IndexOfName(a2);
                        if (i >= 0 && args.Length > 3 && float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float lv))
                        {
                            MagicElements.SetLevel(p, MagicElements.Order[i], lv);
                            Say(args, $"属性スキル {MagicElements.Label(MagicElements.Order[i])} = {MagicConfig.N(MagicElements.Level(p, MagicElements.Order[i]))}");
                        }
                        else Say(args, "everheim_magic skill <炎|氷|雷|毒|霊|回復> <Lv>");
                        break;
                    case "caps":
                        Caps(args);
                        break;
                    case "selftest":
                        SelfTest(p, args);
                        break;
                    default:
                        args.Context.AddString("list / status / set <id> / seal <量> / release / learn / forget / points / skill / caps / selftest");
                        break;
                }
            }
            catch (Exception e) { Say(args, "落ちた: " + e); }
        }

        private static List<MagicSpellInfo> Pick(string idOrAll)
        {
            var list = new List<MagicSpellInfo>();
            if (string.Equals(idOrAll, "all", StringComparison.OrdinalIgnoreCase)) list.AddRange(MagicSpells.All());
            else { MagicSpellInfo s = MagicSpells.Get(idOrAll); if (s != null) list.Add(s); }
            return list;
        }

        private static string Row(Player p, MagicSpellInfo s)
        {
            MagicSpell sp = MagicSpells.Find(s.Id);
            float max = sp != null ? MagicCeiling.MaxTotal(sp.Shared) : 0f;
            float cap = MagicCeiling.CapOf(s.Tier);
            return $"{s.Id}｜{s.Name}｜{(s.Kind == MagicSpellKind.Staff ? "杖" : "巻物")}｜{s.Tier}｜属性「{MagicElements.Label(s.Elements)}」" +
                   $"｜{(sp != null && sp.IsSummon ? "召喚" : s.IsAttack ? "攻撃" : "その他")}｜最大強化の合計 {MagicConfig.N(max)}／天井 {MagicConfig.N(cap)}" +
                   $"｜習得点 {MagicConfig.N(MagicBook.Points(p, s.Id))}/{MagicConfig.N(MagicConfig.LearnPointsNow)}{(MagicBook.IsLearned(p, s.Id) ? "（習得済み）" : "")}";
        }

        private static void Status(Player p, Terminal.ConsoleEventArgs args)
        {
            MagicSpellInfo cur = MagicApi.Current(p);
            Say(args, $"選んでいる魔法「{MagicApi.GetActive(p)}」・いま出る魔法「{(cur != null ? cur.Id : "-")}」・習得 {MagicApi.Learned(p).Count}/{MagicSpells.All().Count}");
            var sb = new StringBuilder("属性スキル:");
            foreach (MagicElement e in MagicElements.Order) sb.Append(' ').Append(MagicElements.Label(e)).Append(' ').Append(MagicConfig.N(MagicElements.Level(p, e)));
            Say(args, sb.ToString());
            Say(args, $"封印: 合計 {MagicConfig.N(MagicSummon.Sealed(p))}（{MagicSummon.Count(p)} 体）・1体の量 {MagicConfig.N(MagicBook.SealAmount(p))}・変換 ×{MagicConfig.N(MagicSummon.Ratio(p))}（血の魔法 {MagicConfig.N(MagicSummon.BloodLevel(p))}）・最大体力 {MagicConfig.N(p.GetMaxHealth())}");
            if (cur != null)
                Say(args, $"元素魔法スキルの読み（いまの魔法で）: {MagicConfig.N(p.GetSkillLevel(Skills.SkillType.ElementalMagic))}・反動: {(MagicCast.NeedsRecoil(p, MagicSpells.Find(cur.Id), out string why) ? "あり（" + why + "）" : "なし")}");
        }

        private static void Caps(Terminal.ConsoleEventArgs args)
        {
            Say(args, "天井: " + MagicConfig.CapsNow);
            int n = 0, cut = 0;
            ObjectDB db = ObjectDB.instance;
            if (db == null) return;
            foreach (GameObject go in db.m_items)
            {
                ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                if (d == null || d.m_itemData == null || !MagicCeiling.IsMagicItem(d.m_itemData.m_shared)) continue;
                ItemDrop.ItemData.SharedData s = d.m_itemData.m_shared;
                float max = MagicCeiling.MaxTotal(s);
                if (max <= 0f) continue;
                n++;
                string tier = MagicCeiling.TierOfShared(s);
                float cap = MagicCeiling.CapOf(tier);
                ItemDrop.ItemData probe = d.m_itemData.Clone();
                probe.m_quality = Mathf.Max(1, s.m_maxQuality);
                float after = MagicSpells.DmgSum(probe.GetDamage());
                if (after + 0.01f < max) cut++;
                Plugin.Log.LogInfo($"{MagicConfig.Tag} caps\t{go.name}\t{tier ?? "不明"}\t天井 {MagicConfig.N(cap)}\t最大強化 {MagicConfig.N(max)} → {MagicConfig.N(after)}");
            }
            Say(args, $"ダメージを持つ魔法の品 {n} 件のうち、天井で縮む品 {cut} 件（1件ずつはログ）");
        }

        /// <summary>撃たずに確かめられる決まりごとを、手元の品で計算してログへ出す。</summary>
        private static void SelfTest(Player p, Terminal.ConsoleEventArgs args)
        {
            int ok = 0, ng = 0;
            void Check(string name, bool cond, string detail)
            {
                if (cond) ok++; else ng++;
                Plugin.Log.LogInfo($"{MagicConfig.Tag} selftest {(cond ? "PASS" : "FAIL")} {name}: {detail}");
            }
            IReadOnlyList<MagicSpellInfo> all = MagicSpells.All();
            Check("登録", all.Count > 0, $"魔法 {all.Count} 件");

            // 習得点: 2点ずつ 100 回で習得
            MagicSpellInfo staff = null;
            foreach (MagicSpellInfo s in all) if (s.Kind == MagicSpellKind.Staff && s.IsAttack) { staff = s; break; }
            if (staff != null)
            {
                float keep = MagicBook.Points(p, staff.Id);
                MagicBook.SetPoints(p, staff.Id, 0f);
                int casts = 0; bool learned = false;
                while (!learned && casts < 10000) { learned = MagicBook.AddPoints(p, staff.Id, MagicConfig.PointsPerCastNow); casts++; }
                Check("習得点", learned && casts == Mathf.CeilToInt(MagicConfig.LearnPointsNow / MagicConfig.PointsPerCastNow),
                    $"{staff.Id}: {casts} 回で習得（1発 {MagicConfig.N(MagicConfig.PointsPerCastNow)} 点・{MagicConfig.N(MagicConfig.LearnPointsNow)} 点）");
                Check("選ぶ", MagicApi.SetActive(p, staff.Id) && MagicApi.GetActive(p) == staff.Id, "習得した魔法を選べる");
                MagicApi.SetActive(p, "");
                MagicBook.SetPoints(p, staff.Id, keep);
                Check("未習得は選べない", keep + 0.01f >= MagicConfig.LearnPointsNow || !MagicApi.SetActive(p, staff.Id), "未習得の魔法は SetActive が false");
                MagicApi.SetActive(p, "");
            }

            // 属性スキル: 上げると、元素魔法スキルの読みがその属性の値になる
            float fireKeep = MagicElements.Level(p, MagicElement.Fire);
            MagicElements.SetLevel(p, MagicElement.Fire, 0f);
            MagicElements.Raise(p, MagicElement.Fire, 1f);
            Skills.Skill fs = ResistSkill.Get(p.GetSkills(), MagicElements.SkillOf(MagicElement.Fire).Id);
            Check("属性スキルが伸びる", fs != null && (fs.m_accumulator > 0f || fs.m_level > 0f), $"炎: Lv {MagicConfig.N(fs?.m_level ?? -1)}・溜まり {MagicConfig.N(fs?.m_accumulator ?? -1)}");
            MagicElements.SetLevel(p, MagicElement.Fire, fireKeep);

            // 天井: 縮む品が最大強化でちょうど天井になる
            ObjectDB db = ObjectDB.instance;
            int cutN = 0, cutOk = 0;
            foreach (GameObject go in db.m_items)
            {
                ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                if (d == null || d.m_itemData == null || !MagicCeiling.IsMagicItem(d.m_itemData.m_shared)) continue;
                ItemDrop.ItemData.SharedData s = d.m_itemData.m_shared;
                float max = MagicCeiling.MaxTotal(s), cap = MagicCeiling.CapOf(MagicCeiling.TierOfShared(s));
                if (cap <= 0f || max <= cap) continue;
                cutN++;
                ItemDrop.ItemData probe = d.m_itemData.Clone();
                probe.m_quality = Mathf.Max(1, s.m_maxQuality);
                if (Mathf.Abs(MagicSpells.DmgSum(probe.GetDamage()) - cap) < 0.05f) cutOk++;
            }
            Check("天井", !MagicConfig.CeilingOn || cutN == cutOk, $"天井を超える品 {cutN} 件のうち、最大強化でちょうど天井になる品 {cutOk} 件");

            // 封印: 量 × 変換
            float amount = MagicBook.SealAmount(p), ratio = MagicSummon.Ratio(p);
            Check("封印の式", Mathf.Abs(ratio - MagicConfig.SealRatioNow * (1f + Mathf.Clamp01(MagicSummon.BloodLevel(p) / 100f) * MagicConfig.SealBloodBonusNow)) < 0.001f,
                $"封印 {MagicConfig.N(amount)} × {MagicConfig.N(ratio)} ＝ 召喚の体力 {MagicConfig.N(amount * ratio)}（血の魔法 {MagicConfig.N(MagicSummon.BloodLevel(p))}）");

            Say(args, $"selftest: PASS {ok}・FAIL {ng}（1件ずつはログ）");
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    public static class Terminal_InitTerminal_Magic
    {
        private static void Postfix()
        {
            try { MagicCommands.Install(); }
            catch (Exception e) { FirstN.Log("magic_cmd", 3, $"{MagicConfig.Tag} コマンドの登録で落ちた: {e.Message}"); }
        }
    }
}
