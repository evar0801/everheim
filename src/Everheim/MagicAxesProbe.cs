using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 魔法の服の4軸（MagicAxes・HealerLine）をゲームの中で確かめる検証用の命令（2026-11-27）。devcommands のときだけ。
    ///   everheim_axes [#名前]
    /// 流れ: ①品とレシピ（写しの組・前の段の服）②防御の並び ③4軸×6段の3部位を着てセット効果の名前と段
    ///   ④万能: 魔法のエイトルの消費が ×0.85 ⑤血: エイトルが無くても体力で払える・体力が少ないと払えない。
    /// 結果はログの1行ずつ「AXES_&lt;何&gt;_OK|NG …」。最後に「AXES_DONE ok=N ng=M」。持ち物と装備は外してから終える。
    /// </summary>
    internal static class MagicAxesProbe
    {
        internal const string Tag = "AXES";
        private static bool _busy;

        internal static void Install()
        {
            new Terminal.ConsoleCommand("everheim_axes", "[#名前] 魔法の服の4軸（品・防御・セット効果・万能のエイトル・血の払い）を確かめる（検証用）", args =>
            {
                if (!(Terminal.m_cheat || Player.m_debugMode)) { args.Context.AddString("devcommands のときだけ使える"); return; }
                Player p = Player.m_localPlayer;
                if (p == null) return;
                string mark = "";
                for (int i = 1; i < args.Length; i++) if (args[i].StartsWith("#")) mark = "@" + args[i].Substring(1) + " ";
                if (_busy) { Plugin.Log.LogInfo(Tag + " " + mark + "INFO 測っている途中（断った）"); return; }
                p.StartCoroutine(Run(p, mark));
            });
        }

        private static int _ok, _ng;
        private static void Say(string mark, string what, bool ok, string detail)
        {
            if (ok) _ok++; else _ng++;
            Plugin.Log.LogInfo($"{Tag}_{what}_{(ok ? "OK" : "NG")} {mark}{detail}");
        }

        private static ItemDrop.ItemData Give(Player p, string prefab)
        {
            return p.GetInventory().AddItem(prefab, 1, 1, 0, p.GetPlayerID(), p.GetPlayerName(), false, false);
        }

        private static bool OnCooldown(Player p)
        {
            foreach (StatusEffect s in p.GetSEMan().GetStatusEffects()) if (s != null && s.name.StartsWith("SE_VMAGIC_CD")) return true;
            return false;
        }

        private static IEnumerator Run(Player p, string mark)
        {
            _busy = true; _ok = 0; _ng = 0;
            try
            {
                // ① 品とレシピ
                var miss = new List<string>();
                foreach (var a in MagicAxes.ArmorPieces()) if (ObjectDB.instance.GetItemPrefab(a.Prefab) == null) miss.Add(a.Prefab);
                Say(mark, "ITEMS", miss.Count == 0, "missing=" + string.Join(",", miss.ToArray()));
                var byItem = new Dictionary<string, Recipe>();
                foreach (Recipe r in ObjectDB.instance.m_recipes) if (r?.m_item != null && !byItem.ContainsKey(r.m_item.gameObject.name)) byItem[r.m_item.gameObject.name] = r;
                int chainBad = 0, chainN = 0;
                foreach (var (item, prev) in MagicAxes.Chain())
                {
                    chainN++;
                    bool has = false;
                    if (byItem.TryGetValue(item, out Recipe r) && r.m_resources != null)
                        foreach (Piece.Requirement q in r.m_resources) if (q?.m_resItem != null && q.m_resItem.gameObject.name == prev && q.m_amount == 1) has = true;
                    if (!has) chainBad++;
                }
                Say(mark, "RECIPE", chainBad == 0, $"chain={chainN} bad={chainBad}");

                // ② 防御
                int armorBad = 0;
                foreach (var a in MagicAxes.ArmorPieces())
                {
                    GameObject go = ObjectDB.instance.GetItemPrefab(a.Prefab);
                    var s = go?.GetComponent<ItemDrop>()?.m_itemData?.m_shared;
                    if (s == null || Mathf.Abs(s.m_armor - MagicAxes.Armor(a.Band)) > 0.01f || Mathf.Abs(s.m_armorPerLevel - MagicAxes.ArmorPerLevel) > 0.01f) armorBad++;
                }
                Say(mark, "ARMOR", armorBad == 0, $"bad={armorBad}");

                // ③ セット効果（4軸×6段）
                string[][][] axes = { MagicAxes.AllPieces, MagicAxes.FirePieces, MagicAxes.HealPieces, MagicAxes.BloodPieces };
                string[] names = { MagicAxes.NameAll, MagicAxes.NameFire, MagicAxes.NameHeal, MagicAxes.NameBlood };
                for (int a = 0; a < 4; a++)
                    for (int b = 0; b < 6; b++)
                    {
                        p.UnequipAllItems();
                        p.GetInventory().RemoveAll();
                        // Vikings Magic は回復の服を外した後しばらく、次の回復の服を着せない（装備のクールタイム）。切れるまで待つ（上限 150 秒）
                        if (a == 2) { yield return null; float cdWait = 0f; while (cdWait < 150f && OnCooldown(p)) { cdWait += Time.deltaTime; yield return null; } }
                        for (int i = 0; i < 3; i++) { ItemDrop.ItemData it = Give(p, axes[a][b][i]); if (it != null) p.EquipItem(it, false); }
                        yield return null;
                        bool found = false;
                        foreach (StatusEffect se in p.GetSEMan().GetStatusEffects()) if (se != null && se.m_name == names[a]) found = true;
                        Say(mark, "SET", found, $"axis={names[a]} band={MagicAxes.Bands[b]}");
                    }

                // ④ 万能: 魔法のエイトルの消費 ×0.85
                p.UnequipAllItems(); p.GetInventory().RemoveAll();
                ItemDrop.ItemData staff = Give(p, "StaffFireball");
                if (staff != null) p.EquipItem(staff, false);
                yield return null;
                float bare = staff != null ? staff.m_shared.m_attack.GetAttackEitr(p, staff) : 0f;
                float f0 = staff != null ? p.GetSkillFactor(staff.m_shared.m_skillType) : 0f;
                for (int i = 0; i < 3; i++) { ItemDrop.ItemData it = Give(p, MagicAxes.AllPieces[0][i]); if (it != null) p.EquipItem(it, false); }
                yield return null;
                float worn = staff != null ? staff.m_shared.m_attack.GetAttackEitr(p, staff) : 0f;
                // 服が魔法のスキルを足すと、スキルの分（本体の 1−0.33×スキル）も減る。その分を除いて比べる
                float f1 = staff != null ? p.GetSkillFactor(staff.m_shared.m_skillType) : 0f;
                float ratio = bare > 0f ? worn / bare * (1f - 0.33f * f0) / (1f - 0.33f * f1) : 0f;
                Say(mark, "ALLEITR", bare > 0f && Mathf.Abs(ratio - MagicAxes.AllEitr) < 0.015f, $"bare={bare:0.00} worn={worn:0.00} skill={f0:0.00}→{f1:0.00} ratio={ratio:0.000}");

                // ⑤ 血: エイトルが無くても体力で払える・体力が少ないと払えない
                p.UnequipAllItems(); p.GetInventory().RemoveAll();
                staff = Give(p, "StaffFireball");
                if (staff != null) p.EquipItem(staff, false);
                for (int i = 0; i < 3; i++) { ItemDrop.ItemData it = Give(p, MagicAxes.BloodPieces[0][i]); if (it != null) p.EquipItem(it, false); }
                yield return null;
                bool godWas = p.InGodMode();
                p.SetGodMode(false);              // 無敵の間は server_devcommands がエイトルを払わせない（No eitr usage with god mode）
                p.SetHealth(p.GetMaxHealth());
                p.UseEitr(p.GetEitr());
                bool outside = p.HaveEitr(5f);   // 攻撃の外（帽子の飛行など）では払わない
                bool payFull, payLow, draw; float paid;
                BloodCtx.Now = 1;                 // 攻撃がエイトルを使う所
                try
                {
                    payFull = p.HaveEitr(5f);
                    float hp0 = p.GetHealth();
                    p.UseEitr(5f);
                    paid = hp0 - p.GetHealth();
                    p.SetHealth(p.GetMaxHealth() * 0.15f);
                    payLow = p.HaveEitr(5f);
                    BloodCtx.Now = 2;             // 溜めの間: 止めない・払わない
                    float hp1 = p.GetHealth();
                    draw = p.HaveEitr();
                    p.UseEitr(1f);
                    draw &= Mathf.Abs(hp1 - p.GetHealth()) < 0.01f;
                }
                finally { BloodCtx.Now = 0; p.SetGodMode(godWas); }
                Say(mark, "BLOOD", payFull && !payLow && !outside && draw && paid > 9f && paid < 11f, $"full={payFull} low={payLow} outside={outside} draw={draw} paid={paid:0.0}");
                p.SetHealth(p.GetMaxHealth());
            }
            finally
            {
                p.UnequipAllItems();
                p.GetInventory().RemoveAll();
                Plugin.Log.LogInfo($"{Tag}_DONE {mark}ok={_ok} ng={_ng}");
                _busy = false;
            }
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    public static class Terminal_InitTerminal_MagicAxesProbe
    {
        private static void Postfix()
        {
            try { MagicAxesProbe.Install(); }
            catch (System.Exception e) { Plugin.Log.LogWarning("[Everheim/魔法の4軸] 検証の命令を足せなかった: " + e.Message); }
        }
    }
}
