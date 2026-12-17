using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 録画の「測る回」その2（2026-11-22 作者「例えで上げたやつがドンピシャで引っ掛かるぐらいだからもっとあるでしょ」）。
    /// 装備の効果を、ゲームが戦いの計算で実際に呼ぶ関数（SEMan の Modify 系・Character.AddStaggerDamage・Attack.GetAttackEitr・Player.HaveRequirementItems）で、
    /// 着る前と後で呼び比べる。値を書いたかではなく、計算の結果が何倍になったかを出す。
    ///   meas_sets      Everheim が触ったセット効果の付く全セット（黒い森の8系統・沼から先の武器術・魔導士・里織り…）を1つずつ最大品質で着て測る
    ///   meas_majestic  荘厳な兜: 作る一覧に出ないか・品質ごとの防御と強化の素材・品質ごとの両手の与ダメ・攻撃中の被ダメ・よろけ
    ///   meas_misc      トロル狩りの鎧が品質1の部品で作れるか・ガチャ石の差し替えの率・Quickstep の設定と塔の盾でのステップ
    /// 🔴 検証専用。録画の使い捨てワールドとテスト用キャラの写しの中だけで動く。
    /// </summary>
    internal sealed partial class SkillRecorderHost
    {
        private static readonly AccessTools.FieldRef<Character, float> _staggerDmg = AccessTools.FieldRefAccess<Character, float>("m_staggerDamage");
        private static readonly MethodInfo _addStagger = AccessTools.Method(typeof(Character), "AddStaggerDamage", new[] { typeof(float), typeof(Vector3), typeof(HitData) });
        private static readonly MethodInfo _haveReqItems = AccessTools.Method(typeof(Player), "HaveRequirementItems", new[] { typeof(Recipe), typeof(bool), typeof(int), typeof(int) });

        private sealed class Probe
        {
            public float Armor, AtkStam, BlockStam, Stagger, StaggerFull, Regen, Speed, Eitr, ArtSpeed;
            public WeaponArts.Kind Kind;
            public Dictionary<Skills.SkillType, float> Skill = new Dictionary<Skills.SkillType, float>();
            public Dictionary<Skills.SkillType, float> Atk = new Dictionary<Skills.SkillType, float>();
            public string Ses = "";
        }

        private static List<Skills.SkillType> MeasSkills()
        {
            var l = Enum.GetValues(typeof(Skills.SkillType)).Cast<Skills.SkillType>()
                .Where(s => s != Skills.SkillType.None && s != Skills.SkillType.All).Distinct().ToList();
            if (!l.Contains(BlackForest.SmithSkill)) l.Add(BlackForest.SmithSkill);
            return l;
        }

        private static string SkName(Skills.SkillType s)
        {
            if (s == BlackForest.SmithSkill) return "鍛冶";
            switch (s)
            {
                case Skills.SkillType.Swords: return "剣"; case Skills.SkillType.Knives: return "短剣"; case Skills.SkillType.Clubs: return "棍棒";
                case Skills.SkillType.Polearms: return "長柄"; case Skills.SkillType.Spears: return "槍"; case Skills.SkillType.Blocking: return "防御";
                case Skills.SkillType.Axes: return "斧"; case Skills.SkillType.Bows: return "弓"; case Skills.SkillType.ElementalMagic: return "属性魔法";
                case Skills.SkillType.BloodMagic: return "血の魔法"; case Skills.SkillType.Unarmed: return "素手"; case Skills.SkillType.Pickaxes: return "つるはし";
                case Skills.SkillType.WoodCutting: return "木こり"; case Skills.SkillType.Crossbows: return "クロスボウ"; case Skills.SkillType.Jump: return "跳躍";
                case Skills.SkillType.Sneak: return "隠密"; case Skills.SkillType.Run: return "走り"; case Skills.SkillType.Swim: return "泳ぎ";
                case Skills.SkillType.Fishing: return "釣り"; case Skills.SkillType.Cooking: return "料理"; case Skills.SkillType.Farming: return "農業";
                case Skills.SkillType.Crafting: return "製作"; case Skills.SkillType.Ride: return "騎乗";
                default: return s.ToString();
            }
        }

        private static float AttackMul(Player p, Skills.SkillType s)
        {
            var h = new HitData();
            h.m_damage.m_slash = 100f; h.m_damage.m_blunt = 100f; h.m_damage.m_pierce = 100f;
            h.m_skill = s;
            p.GetSEMan().ModifyAttack(s, ref h);
            return h.m_damage.GetTotalDamage() / 300f;
        }

        private static ItemDrop.ItemData _staffForEitr;

        private static Probe TakeProbe(Player p, List<Skills.SkillType> skills)
        {
            var r = new Probe();
            SEMan m = p.GetSEMan();
            r.Armor = p.GetBodyArmor();
            foreach (Skills.SkillType s in skills)
            {
                float v = 0f; m.ModifySkillLevel(s, ref v); r.Skill[s] = v;
                r.Atk[s] = AttackMul(p, s);
            }
            float u = 100f; m.ModifyAttackStaminaUsage(100f, ref u, true); r.AtkStam = u / 100f;
            u = 100f; m.ModifyBlockStaminaUsage(100f, ref u, true); r.BlockStam = u / 100f;
            u = 100f; m.ModifyStagger(100f, ref u); r.Stagger = u / 100f;
            float rg = 1f; m.ModifyHealthRegen(ref rg); r.Regen = rg;
            float sp = 1f; m.ApplyStatusEffectSpeedMods(ref sp, Vector3.forward); r.Speed = sp;
            bool god = p.InGodMode();
            try
            {
                p.SetGodMode(false);   // 無敵の間はよろけが溜まらない（1回目の測りで全部 0 だった）
                _staggerDmg(p) = 0f;
                _addStagger.Invoke(p, new object[] { 1f, Vector3.forward, null });
                r.StaggerFull = _staggerDmg(p);
                _staggerDmg(p) = 0f;
            }
            catch (Exception e) { r.StaggerFull = -1f; FirstN.Log("meas_stagger", 2, T + "よろけの測りで失敗: " + e.Message); }
            finally { p.SetGodMode(god); }
            if (_staffForEitr != null && _staffForEitr.m_shared.m_attack != null)
                r.Eitr = _staffForEitr.m_shared.m_attack.GetAttackEitr(p, _staffForEitr);
            r.Kind = WeaponArts.Active(p);
            r.ArtSpeed = WeaponArts.AttackSpeed(p);
            r.Ses = string.Join("+", m.GetStatusEffects().Select(e => e.name.Replace("(Clone)", "")).ToArray());
            return r;
        }

        private static string Diff(Probe a, Probe b, List<Skills.SkillType> skills)
        {
            var parts = new List<string>();
            parts.Add($"防御 {SkillRecorder.N(a.Armor)}→{SkillRecorder.N(b.Armor)}");
            var sk = skills.Where(s => Mathf.Abs(b.Skill[s] - a.Skill[s]) > 0.01f).Select(s => $"{SkName(s)}{(b.Skill[s] - a.Skill[s] >= 0 ? "+" : "")}{SkillRecorder.N(b.Skill[s] - a.Skill[s])}").ToArray();
            parts.Add("スキル " + (sk.Length > 0 ? string.Join("・", sk) : "変化なし"));
            var atk = skills.Where(s => a.Atk[s] > 0f && Mathf.Abs(b.Atk[s] / a.Atk[s] - 1f) > 0.004f).Select(s => $"{SkName(s)}×{SkillRecorder.N(b.Atk[s] / a.Atk[s])}").ToArray();
            parts.Add("与ダメ " + (atk.Length > 0 ? string.Join("・", atk) : "変化なし"));
            parts.Add($"攻撃スタミナ×{SkillRecorder.N(a.AtkStam > 0f ? b.AtkStam / a.AtkStam : 0f)}");
            parts.Add($"防ぐスタミナ×{SkillRecorder.N(a.BlockStam > 0f ? b.BlockStam / a.BlockStam : 0f)}");
            parts.Add($"よろけ×{SkillRecorder.N(a.Stagger > 0f ? b.Stagger / a.Stagger : 0f)}（実際に溜まる量×{SkillRecorder.N(a.StaggerFull > 0f ? b.StaggerFull / a.StaggerFull : 0f)}）");
            parts.Add($"体力の再生×{SkillRecorder.N(a.Regen > 0f ? b.Regen / a.Regen : 0f)}");
            parts.Add($"移動×{SkillRecorder.N(a.Speed > 0f ? b.Speed / a.Speed : 0f)}");
            if (a.Eitr > 0f) parts.Add($"エイトル×{SkillRecorder.N(b.Eitr / a.Eitr)}");
            parts.Add($"術={b.Kind} 攻撃の速さ×{SkillRecorder.N(b.ArtSpeed)}");
            return string.Join(" ", parts);
        }

        private static HashSet<string> OurSetEffects()
        {
            var h = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                if (AccessTools.Field(typeof(GearTweaks), "ExtraBySe")?.GetValue(null) is IDictionary d1) foreach (object k in d1.Keys) h.Add(k as string);
                if (AccessTools.Field(typeof(WeaponArts), "_arts")?.GetValue(null) is IDictionary d2) foreach (object k in d2.Keys) h.Add(k as string);
            }
            catch (Exception e) { Plugin.Log.LogWarning(T + "セット効果の一覧を引けない: " + e.Message); }
            return h;
        }

        private static ItemDrop.ItemData.SharedData SharedOf(string prefab)
        {
            GameObject go = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(prefab) : null;
            return go != null ? go.GetComponent<ItemDrop>()?.m_itemData?.m_shared : null;
        }

        private ItemDrop.ItemData GiveQ(Player p, string prefab, int quality, int stack = 1)
        {
            ItemDrop.ItemData it = Give(p, prefab);
            if (it == null) return null;
            it.m_quality = Mathf.Clamp(quality, 1, Mathf.Max(1, it.m_shared.m_maxQuality));
            it.m_stack = Mathf.Clamp(stack, 1, Mathf.Max(1, it.m_shared.m_maxStackSize));
            it.m_durability = it.GetMaxDurability();
            return it;
        }

        private static string FirstStaff()
        {
            foreach (GameObject go in ObjectDB.instance.m_items)
            {
                ItemDrop.ItemData.SharedData sh = go != null ? go.GetComponent<ItemDrop>()?.m_itemData?.m_shared : null;
                if (sh != null && sh.m_skillType == Skills.SkillType.ElementalMagic && sh.m_attack != null && sh.m_attack.m_attackEitr > 0f) return go.name;
            }
            return null;
        }

        // ------------------------------------------------ 全セット
        private IEnumerator MeasureSets(Vector3 pPos, List<string> lines)
        {
            Player p = Player.m_localPlayer;
            List<Skills.SkillType> skills = MeasSkills();
            HashSet<string> ours = OurSetEffects();
            var sets = new SortedDictionary<string, List<GameObject>>(StringComparer.Ordinal);
            foreach (GameObject go in ObjectDB.instance.m_items)
            {
                ItemDrop.ItemData.SharedData sh = go != null ? go.GetComponent<ItemDrop>()?.m_itemData?.m_shared : null;
                if (sh == null || string.IsNullOrEmpty(sh.m_setName) || sh.m_setStatusEffect == null || sh.m_setSize <= 0) continue;
                if (!sets.TryGetValue(sh.m_setName, out List<GameObject> l)) sets[sh.m_setName] = l = new List<GameObject>();
                l.Add(go);
            }
            // Everheim が触ったセット効果か、魔導士の一式（元の mod のセット効果を書き換えている・名前は「魔術」）だけ残す
            foreach (string key in sets.Keys.ToList())
            {
                List<GameObject> l = sets[key];
                string se = l[0].GetComponent<ItemDrop>().m_itemData.m_shared.m_setStatusEffect.name.Replace("(Clone)", "");
                bool mage = l.Any(g => g.name.StartsWith("HelmetSpellslinger_", StringComparison.Ordinal));
                if (!se.StartsWith("SE_Everheim", StringComparison.Ordinal) && !ours.Contains(se) && !mage) sets.Remove(key);
            }
            lines.Add($"対象のセット {sets.Count} 組（Everheim のセット効果・武器術の登録 {ours.Count} 件）");
            string staff = FirstStaff();
            p.SetGodMode(true);
            foreach (var kv in sets)
            {
                p = Player.m_localPlayer;
                TakeBackGear(p);
                yield return new WaitForSeconds(0.2f);
                ItemDrop.ItemData axe = Give(p, "Battleaxe");   // 両手の近接だけに効く物（両手術・トロルの一撃）も測れるように、いつも両手斧を持つ
                if (axe != null) p.EquipItem(axe, false);
                _staffForEitr = staff != null ? Give(p, staff) : null;
                yield return new WaitForSeconds(0.3f);
                Probe a = TakeProbe(p, skills);

                ItemDrop.ItemData.SharedData first = kv.Value[0].GetComponent<ItemDrop>().m_itemData.m_shared;
                int need = first.m_setSize, worn = 0, q = 1;
                var usedTypes = new HashSet<ItemDrop.ItemData.ItemType>();
                var names = new List<string>();
                foreach (GameObject go in kv.Value)
                {
                    if (worn >= need) break;
                    ItemDrop.ItemData.SharedData sh = go.GetComponent<ItemDrop>().m_itemData.m_shared;
                    if (!usedTypes.Add(sh.m_itemType)) continue;
                    ItemDrop.ItemData it = GiveQ(p, go.name, sh.m_maxQuality);
                    if (it == null) { names.Add(go.name + "(渡せない)"); continue; }
                    bool eq = p.EquipItem(it, false);
                    names.Add($"{go.name}Q{it.m_quality}{(eq && p.IsItemEquiped(it) ? "" : "(着られない)")}");
                    q = Mathf.Max(q, it.m_quality);
                    worn++;
                }
                yield return new WaitForSeconds(0.4f);
                Probe b = TakeProbe(p, skills);
                StatusEffect se = first.m_setStatusEffect;
                string seName = se.name.Replace("(Clone)", "");
                bool on = p.GetSEMan().HaveStatusEffect(seName.GetStableHashCode());
                string label = Localization.instance != null ? Localization.instance.Localize(se.m_name ?? "") : se.m_name;
                string tip = Localization.instance != null ? Localization.instance.Localize(se.m_tooltip ?? "") : se.m_tooltip;
                tip = (tip ?? "").Replace("\n", " ");
                if (tip.Length > 90) tip = tip.Substring(0, 90) + "…";
                lines.Add($"セット {kv.Key}「{label}」 効果={seName} 付いた={(on ? 1 : 0)} 着た={worn}/{need} [{string.Join(",", names.ToArray())}] {Diff(a, b, skills)} ／説明: {tip}");
                // 診断: 同じ名前の実体がいくつあり、品はどれを指すか・セットの数え・装備の効果の一覧・説明に出ない % 上乗せ
                var same = ObjectDB.instance.m_StatusEffects.Where(x => x != null && x.name == seName).ToList();
                int idx2 = same.FindIndex(x => ReferenceEquals(x, se));
                int setCount = -1;
                try { setCount = (int)AccessTools.Method(typeof(Humanoid), "GetSetCount").Invoke(p, new object[] { kv.Key }); } catch { }
                string eqSes = "";
                try { eqSes = string.Join("+", ((HashSet<StatusEffect>)AccessTools.Field(typeof(Humanoid), "m_equipmentStatusEffects").GetValue(p)).Select(x => x.name).ToArray()); } catch { }
                string pct = "";
                if (se is SE_Stats ss)
                {
                    HitData.DamageTypes d = ss.m_percentigeDamageModifiers;
                    float sum = d.m_damage + d.m_blunt + d.m_slash + d.m_pierce + d.m_chop + d.m_pickaxe + d.m_fire + d.m_frost + d.m_lightning + d.m_poison + d.m_spirit;
                    if (Mathf.Abs(sum) > 1e-4f) pct = $" %上乗せ 斬{SkillRecorder.N(d.m_slash)}・打{SkillRecorder.N(d.m_blunt)}・突{SkillRecorder.N(d.m_pierce)}・火{SkillRecorder.N(d.m_fire)}…";
                }
                if (!on || same.Count != 1 || idx2 != 0 || pct.Length > 0)
                    lines.Add($"診断 {kv.Key}: ObjectDB に同名の実体 {same.Count} 個・品が指すのは {(idx2 < 0 ? "一覧に無い実体" : "#" + idx2)}・セットの数え={setCount}/{need}・装備の効果=[{eqSes}]{pct}");
            }
            _staffForEitr = null;
            TakeBackGear(Player.m_localPlayer);
        }

        // ------------------------------------------------ 荘厳な兜
        private IEnumerator MeasureMajestic(Vector3 pPos, List<string> lines)
        {
            Player p = Player.m_localPlayer;
            const string helm = "trollhelm";
            ItemDrop.ItemData.SharedData sh = SharedOf(helm);
            if (sh == null) { lines.Add("荘厳な兜が無い"); yield break; }
            var recipes = ObjectDB.instance.m_recipes.Where(r => r != null && r.m_item != null && r.m_item.name == helm).ToList();
            lines.Add($"レシピ {recipes.Count} 件: " + string.Join(" / ", recipes.Select(r => $"{r.name} 作る一覧に出さない={(r.m_noCraftOnlyUpgrade ? 1 : 0)} 有効={(r.m_enabled ? 1 : 0)}").ToArray()) + $" 最大品質={sh.m_maxQuality}");
            ItemDrop.ItemData probeItem = ObjectDB.instance.GetItemPrefab(helm).GetComponent<ItemDrop>().m_itemData;
            Recipe rc = recipes.FirstOrDefault(r => r.m_enabled) ?? recipes.FirstOrDefault();
            for (int q = 1; q <= Mathf.Max(1, sh.m_maxQuality); q++)
            {
                string mats = rc == null ? "-" : string.Join("・", rc.m_resources.Where(x => x != null && x.m_resItem != null && x.GetAmount(q) > 0)
                    .Select(x => $"{x.m_resItem.name}×{x.GetAmount(q)}").ToArray());
                lines.Add($"品質{q} 防御={SkillRecorder.N(probeItem.GetArmor(q, 0f))} {(q == 1 ? "作る" : "強化する")}素材={mats}");
            }

            List<Skills.SkillType> axes = new List<Skills.SkillType> { Skills.SkillType.Axes, Skills.SkillType.Swords };
            p.SetGodMode(true);
            TakeBackGear(p);
            yield return new WaitForSeconds(0.2f);
            ItemDrop.ItemData axe = Give(p, "Battleaxe"); if (axe != null) p.EquipItem(axe, false);
            yield return new WaitForSeconds(0.3f);
            Probe none = TakeProbe(p, axes);
            foreach (int q in new[] { 1, 4, 7, 8, 11, 12 })
            {
                if (q > sh.m_maxQuality) continue;
                ItemDrop.ItemData h = GiveQ(p, helm, q);
                if (h == null) { lines.Add("渡せない " + helm); break; }
                p.EquipItem(h, false);
                yield return new WaitForSeconds(0.3f);
                Probe b = TakeProbe(p, axes);
                lines.Add($"両手斧＋兜 品質{q}: 効果={b.Ses} 与ダメ(斧)×{SkillRecorder.N(b.Atk[Skills.SkillType.Axes] / none.Atk[Skills.SkillType.Axes])} よろけ×{SkillRecorder.N(b.Stagger / none.Stagger)}（実際に溜まる量×{SkillRecorder.N(none.StaggerFull > 0f ? b.StaggerFull / none.StaggerFull : 0f)}） 防御 {SkillRecorder.N(none.Armor)}→{SkillRecorder.N(b.Armor)}");
                p.UnequipItem(h, false);
                p.GetInventory().RemoveItem(h);
            }
            // 片手（剣）では倍にならない
            TakeBackGear(p);
            yield return new WaitForSeconds(0.2f);
            ItemDrop.ItemData sw = Give(p, "SwordBronze"); if (sw != null) p.EquipItem(sw, false);
            yield return new WaitForSeconds(0.2f);
            Probe swNone = TakeProbe(p, axes);
            ItemDrop.ItemData h12 = GiveQ(p, helm, sh.m_maxQuality); if (h12 != null) p.EquipItem(h12, false);
            yield return new WaitForSeconds(0.3f);
            Probe swHelm = TakeProbe(p, axes);
            lines.Add($"片手剣＋兜 品質{sh.m_maxQuality}: 与ダメ(剣)×{SkillRecorder.N(swHelm.Atk[Skills.SkillType.Swords] / swNone.Atk[Skills.SkillType.Swords])}（期待 1.00）");

            // 攻撃の最中の被ダメージ（SEMan.OnDamaged はダメージを当てる前に呼ばれる）
            TakeBackGear(p);
            yield return new WaitForSeconds(0.2f);
            axe = Give(p, "Battleaxe"); if (axe != null) p.EquipItem(axe, false);
            ItemDrop.ItemData h1 = GiveQ(p, helm, 1); if (h1 != null) p.EquipItem(h1, false);
            yield return new WaitForSeconds(0.4f);
            float idle = HurtNow(p);
            p.SetGodMode(false);
            p.AddStamina(9999f);
            bool started = p.StartAttack(null, false);
            float inAtk = -1f; bool wasIn = false;
            for (int i = 0; i < 30 && !wasIn; i++) { yield return null; if (p.InAttack()) { wasIn = true; inAtk = HurtNow(p); } }
            p.SetGodMode(true);
            yield return new WaitForSeconds(2f);
            p.UnequipItem(h1, false);
            yield return new WaitForSeconds(0.3f);
            p.SetGodMode(false); p.AddStamina(9999f);
            bool started2 = p.StartAttack(null, false);
            float inAtkNoHelm = -1f; wasIn = false;
            for (int i = 0; i < 30 && !wasIn; i++) { yield return null; if (p.InAttack()) { wasIn = true; inAtkNoHelm = HurtNow(p); } }
            p.SetGodMode(true);
            lines.Add($"被ダメ(100を受けたとき) 兜あり・構えているだけ={SkillRecorder.N(idle)} 兜あり・攻撃の最中={SkillRecorder.N(inAtk)}（始まった={(started ? 1 : 0)}） 兜なし・攻撃の最中={SkillRecorder.N(inAtkNoHelm)}（始まった={(started2 ? 1 : 0)}）（期待 100・70・100）");
            yield return new WaitForSeconds(1.5f);
            TakeBackGear(Player.m_localPlayer);
        }

        private static float HurtNow(Player p)
        {
            var h = new HitData();
            h.m_damage.m_slash = 100f;
            p.GetSEMan().OnDamaged(h, null);
            return h.m_damage.GetTotalDamage();
        }

        // ------------------------------------------------ その他
        private IEnumerator MeasureMisc(Vector3 pPos, List<string> lines)
        {
            Player p = Player.m_localPlayer;
            p.SetGodMode(true);
            // ① トロル狩りの鎧（青銅とトロル革の同じ部位・どちらも品質1でよい）
            foreach (string prod in new[] { "bronzetrollhelm", "trollchest", "trolllegs" })
            {
                TakeBackGear(p);
                yield return new WaitForSeconds(0.2f);
                var rs = ObjectDB.instance.m_recipes.Where(r => r != null && r.m_item != null && r.m_item.name == prod).ToList();
                foreach (Recipe r in rs)
                {
                    var given = new List<string>();
                    foreach (Piece.Requirement req in r.m_resources)
                    {
                        if (req == null || req.m_resItem == null) continue;
                        int n = req.GetAmount(1);
                        if (n <= 0) continue;
                        ItemDrop.ItemData.SharedData rs2 = req.m_resItem.m_itemData.m_shared;
                        bool gear = rs2.m_maxQuality > 1 && rs2.m_maxStackSize <= 1;
                        for (int k = 0; k < (gear ? n : 1); k++) GiveQ(p, req.m_resItem.name, 1, gear ? 1 : n);
                        given.Add($"{req.m_resItem.name}×{n}{(gear ? "(品質1・最大" + rs2.m_maxQuality + ")" : "")}{(MaxQualityLock.AnyQuality.Contains(req) ? "[不問]" : MaxQualityLock.IsLocked(req) ? "[最大品質が要る]" : "")}");
                    }
                    yield return new WaitForSeconds(0.1f);
                    bool items = false;
                    try { items = (bool)_haveReqItems.Invoke(p, new object[] { r, false, 1, 1 }); } catch (Exception e) { given.Add("判定で失敗:" + e.Message); }
                    lines.Add($"レシピ {r.name}（{prod}）有効={(r.m_enabled ? 1 : 0)} 作る一覧に出さない={(r.m_noCraftOnlyUpgrade ? 1 : 0)} 材料=[{string.Join("・", given.ToArray())}] 品質1の部品で作れる={(items ? 1 : 0)}");
                    TakeBackGear(p);
                    yield return new WaitForSeconds(0.1f);
                }
                if (rs.Count == 0) lines.Add($"レシピ無し {prod}");
            }

            // ② ガチャ石: 当たり先が付いているか・差し替えの率（鑑定の最中の印を立て、Postfix に 5000 品ずつ通す）
            foreach (string m in new[] { "EpicLoot.CraftingV2.EnchantingUIController:LootRollSelectedItems", "EpicLoot.CraftingV2.EnchantingUIController:GetLootTablesForIdentifyStyle", "EpicLoot.LootRoller:RollLootNoTableWithSpecifics" })
            {
                string[] tm = m.Split(':');
                Type t = MajesticGacha.ElType(tm[0]);
                MethodBase mb = t != null ? AccessTools.Method(t, tm[1]) : null;
                HarmonyLib.Patches pi = mb != null ? Harmony.GetPatchInfo(mb) : null;
                int ours = pi == null ? 0 : pi.Prefixes.Concat(pi.Postfixes).Concat(pi.Finalizers).Count(x => x.PatchMethod.DeclaringType != null && x.PatchMethod.DeclaringType.Namespace == "Everheim");
                lines.Add($"ガチャ石の当たり先 {m}: {(mb == null ? "無い" : "Everheim の差し込み " + ours + " 個")}");
            }
            MethodInfo post = AccessTools.Method(typeof(MajesticGacha_Roll), "Postfix");
            ItemDrop.ItemData wood = ObjectDB.instance.GetItemPrefab("Wood").GetComponent<ItemDrop>().m_itemData;
            string helmName = SharedOf("trollhelm")?.m_name;
            foreach (Heightmap.Biome b in new[] { Heightmap.Biome.Meadows, Heightmap.Biome.BlackForest, Heightmap.Biome.Swamp, Heightmap.Biome.Mountain, Heightmap.Biome.Plains })
            {
                const int N = 5000;
                var list = new List<ItemDrop.ItemData>(N);
                for (int i = 0; i < N; i++) list.Add(wood);
                bool keepI = MajesticGacha.Identifying; Heightmap.Biome keepB = MajesticGacha.Biome;
                MajesticGacha.Identifying = true; MajesticGacha.Biome = b;
                try { post.Invoke(null, new object[] { list }); }
                finally { MajesticGacha.Identifying = keepI; MajesticGacha.Biome = keepB; }
                int hit = list.Count(x => x != null && x.m_shared != null && x.m_shared.m_name == helmName);
                int q1 = list.Count(x => x != null && x.m_shared != null && x.m_shared.m_name == helmName && x.m_quality == 1);
                lines.Add($"ガチャ石 {b}: {N} 品中 {hit} 品が荘厳な兜（{SkillRecorder.N(100f * hit / N)}%・品質1 {q1}）期待 黒い森・沼・山 0.3%前後・他 0%");
                yield return null;
            }
            // 鑑定の最中でないときは差し替えない
            {
                var list = new List<ItemDrop.ItemData>(); for (int i = 0; i < 5000; i++) list.Add(wood);
                bool keepI = MajesticGacha.Identifying; MajesticGacha.Identifying = false; MajesticGacha.Biome = Heightmap.Biome.BlackForest;
                try { post.Invoke(null, new object[] { list }); } finally { MajesticGacha.Identifying = keepI; MajesticGacha.Biome = Heightmap.Biome.None; }
                lines.Add($"ガチャ石 鑑定の外（敵の落とし物など）: 5000 品中 {list.Count(x => x.m_shared.m_name == helmName)} 品（期待 0）");
            }

            // ③ Quickstep の設定（この端末の値。本番では専用サーバーの値が配られる）と、塔の盾を持ったときのステップ
            try
            {
                if (BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("shudnal.Quickstep", out BepInEx.PluginInfo qi) && qi.Instance != null)
                {
                    foreach (var e in qi.Instance.Config)
                        if (e.Key.Key.IndexOf("double", StringComparison.OrdinalIgnoreCase) >= 0 || e.Key.Key.IndexOf("tower", StringComparison.OrdinalIgnoreCase) >= 0)
                            lines.Add($"Quickstep の設定 [{e.Key.Section}] {e.Key.Key} = {e.Value.BoxedValue}");
                }
                else lines.Add("Quickstep が無い");
            }
            catch (Exception e) { lines.Add("Quickstep の設定を読めない: " + e.Message); }
            SkillState st = SkillSystem.Of(p);
            bool hadStep = st != null && st.Step;
            string prevSlot = st != null ? st.Zxc[ActiveBar.DodgeSlot] : null;
            if (st != null) { st.Step = true; ActiveBar.Set(p, st, ActiveBar.DodgeSlot, PassiveIds.Step); }
            foreach (string shield in new[] { "", "ShieldWoodTower", "ShieldIronTower" })
            {
                p = Player.m_localPlayer;
                TakeBackGear(p);
                ItemDrop.ItemData s = shield.Length > 0 ? Give(p, shield) : null;
                if (s != null) p.EquipItem(s, false);
                PutAt(p, pPos);
                Face(p, Vector3.right);
                yield return new WaitForSeconds(1.6f);
                p.AddStamina(9999f);
                Vector3 a = p.transform.position;
                _dodge.Invoke(p, new object[] { Vector3.right });
                float mx = 0f, t0 = Time.time;
                while (Time.time - t0 < 1.2f) { mx = Mathf.Max(mx, Flat(p.transform.position - a)); yield return null; }
                lines.Add($"ステップ（前）盾={(shield.Length > 0 ? shield + (s == null ? "(渡せない)" : "") : "なし")} 動いた={SkillRecorder.N(mx)}m");
            }
            if (st != null) { st.Step = hadStep; ActiveBar.Set(p, st, ActiveBar.DodgeSlot, prevSlot); }
            TakeBackGear(Player.m_localPlayer);

            // ④ オーディンの一式: 1周目で「着られない」だった。DLC の品か・持っているか・DLC の印を外したら Everheim のセット効果が付くか（使い捨てワールドの中だけ・終わったら戻す）
            ItemDrop.ItemData.SharedData hs = SharedOf("HelmetOdin"), cs = SharedOf("CapeOdin");
            foreach (var pair in new[] { ("HelmetOdin", hs), ("CapeOdin", cs) })
            {
                ItemDrop.ItemData.SharedData x = pair.Item2;
                bool own = x != null && (string.IsNullOrEmpty(x.m_dlc) || (DLCMan.instance != null && DLCMan.instance.IsDLCInstalled(x.m_dlc)));
                lines.Add($"{pair.Item1}: DLC={(x == null ? "品が無い" : string.IsNullOrEmpty(x.m_dlc) ? "なし" : x.m_dlc)} この端末で持っている={(own ? 1 : 0)} セット={x?.m_setName}/{x?.m_setSize}");
            }
            if (hs != null && cs != null)
            {
                string hd = hs.m_dlc, cd = cs.m_dlc;
                try
                {
                    hs.m_dlc = ""; cs.m_dlc = "";
                    p = Player.m_localPlayer;
                    TakeBackGear(p);
                    yield return new WaitForSeconds(0.2f);
                    ItemDrop.ItemData axe = Give(p, "Battleaxe"); if (axe != null) p.EquipItem(axe, false);
                    yield return new WaitForSeconds(0.3f);
                    var sk = new List<Skills.SkillType> { Skills.SkillType.Axes };
                    Probe a = TakeProbe(p, sk);
                    ItemDrop.ItemData h = Give(p, "HelmetOdin"), c = Give(p, "CapeOdin");
                    bool e1 = h != null && p.EquipItem(h, false), e2 = c != null && p.EquipItem(c, false);
                    yield return new WaitForSeconds(0.4f);
                    Probe b = TakeProbe(p, sk);
                    lines.Add($"オーディン（DLC の印を外して）: 着た={(e1 ? 1 : 0)}{(e2 ? 1 : 0)} 効果={b.Ses} 与ダメ(斧)×{SkillRecorder.N(b.Atk[Skills.SkillType.Axes] / a.Atk[Skills.SkillType.Axes])} 攻撃スタミナ×{SkillRecorder.N(b.AtkStam / a.AtkStam)}（期待 ×2・×3）");
                }
                finally { hs.m_dlc = hd; cs.m_dlc = cd; }
                TakeBackGear(Player.m_localPlayer);
            }

            // ⑤ 盾の防ぐ力（[V-5xx] 青銅のタワーシールド 46→50・上限の表）
            foreach (string sname in new[] { "ShieldBronzeTower_TW", "ShieldWoodTower", "ShieldBronzeBuckler" })
            {
                ItemDrop.ItemData.SharedData x = SharedOf(sname);
                if (x == null) { lines.Add($"盾 {sname}: 品が無い"); continue; }
                ItemDrop.ItemData it = ObjectDB.instance.GetItemPrefab(sname).GetComponent<ItemDrop>().m_itemData;
                var q = new List<string>();
                for (int k = 1; k <= x.m_maxQuality; k++) q.Add($"品質{k}={SkillRecorder.N(it.GetBaseBlockPower(k))}");
                lines.Add($"盾 {sname}: 防ぐ力 {string.Join("・", q.ToArray())} 移動の修正={SkillRecorder.N(x.m_movementModifier * 100f)}%");
            }
        }
    }
}
