using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 検証専用: 魔法の仕組みを、ゲームの中で実際に撃って測る（録画用のゲームで使う。遊びの版では何もしない）。
    /// 置き場 BepInEx/config/Everheim/skill_rec/magic_probe.txt があるときだけ動く（見つけたら消して1回だけ走る）。
    /// 結果はログへ: 「[Magic] probe PASS|FAIL 名前: 測った値」と、最後に「MAGIC_PROBE_DONE pass=N fail=M」。
    /// 測るもの: 習得点（1発2点・500で習得）／選んだ魔法を別の杖で撃つ／伸びの倍率（×2・×0.5）と属性スキルへの回し／
    ///          反動（押し戻された距離）／天井（品の値）／封印（最大体力・召喚の体力・戻り）／入手（レシピ・商人）／
    ///          巻物は1発1枚減る（1枚と20枚のレシピ・100回で習得）。
    /// </summary>
    internal static class MagicProbe
    {
        private static bool _running;
        private static float _next;
        private static int _pass, _fail;
        private static readonly FieldInfo FDraw = AccessTools.Field(typeof(Humanoid), "m_attackDrawTime");
        private static readonly FieldInfo FRight = AccessTools.Field(typeof(Humanoid), "m_rightItem");

        private static string Req => Path.Combine(SkillRecorder.Dir, "magic_probe.txt");

        internal static void Tick(Player p)
        {
            if (_running || Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 1f;
            try
            {
                if (!File.Exists(Req)) return;
                File.Delete(Req);
            }
            catch { return; }
            _running = true;
            p.StartCoroutine(Run(p));
        }

        private static void Check(string name, bool ok, string detail)
        {
            if (ok) _pass++; else _fail++;
            Plugin.Log.LogInfo($"{MagicConfig.Tag} probe {(ok ? "PASS" : "FAIL")} {name}: {detail}");
        }

        private static void Note(string s) { Plugin.Log.LogInfo($"{MagicConfig.Tag} probe 参考 {s}"); }

        private static string N(float v) => MagicConfig.N(v);

        private static ItemDrop.ItemData Give(Player p, string prefab)
        {
            if (ObjectDB.instance.GetItemPrefab(prefab) == null) return null;
            return p.GetInventory().AddItem(prefab, 1, 1, 0, 0L, "", false, true);
        }

        private static bool Hold(Player p, ItemDrop.ItemData item)
        {
            if (item == null) return false;
            p.UnequipAllItems();
            bool ok = p.EquipItem(item, false);
            if (p.GetCurrentWeapon() != item)
            {
                // 他の mod の装備の制限で持てないときは、手に直接持たせる（測るのは撃った後の仕組み）
                FRight.SetValue(p, item);
                item.m_equipped = true;
                Note($"装備の関数では持てなかったので直接持たせた: {item.m_dropPrefab?.name}（EquipItem={ok}）");
            }
            return p.GetCurrentWeapon() == item;
        }

        private static Skills.Skill SkillOf(Player p, Skills.SkillType id)
        {
            foreach (Skills.Skill s in p.GetSkills().GetSkillList()) if (s.m_info != null && s.m_info.m_skill == id) return s;
            return null;
        }

        private static float Acc(Player p, MagicElement e)
        {
            ResistSkill rs = MagicElements.SkillOf(e);
            Skills.Skill s = rs != null ? ResistSkill.Get(p.GetSkills(), rs.Id) : null;
            return s == null ? -1f : s.m_level * 1000f + s.m_accumulator;   // 段と溜まりを1つの数に（比べるだけ）
        }

        private static MagicElement First(MagicElement e)
        {
            foreach (MagicElement one in MagicElements.Order) if ((e & one) != 0) return one;
            return MagicElement.None;
        }

        /// <summary>1発撃つ。撃てたか（撃った回数が増えたか）は Fired に入る。</summary>
        private static bool Fired;
        private static float MaxMove;
        private static IEnumerator Cast(Player p, float wait)
        {
            float t = 0f;
            while (p.InAttack() && t < 6f) { t += Time.deltaTime; yield return null; }
            yield return new WaitForSeconds(0.3f);
            p.AddEitr(999f);
            int before = MagicCast.CastCount;
            FDraw.SetValue(p, 10f);                 // 溜めて撃つ杖は、溜め切った扱いにする
            bool started = p.StartAttack(null, false);
            t = 0f;
            Vector3 from = p.transform.position; MaxMove = 0f;
            while (MagicCast.CastCount == before && t < wait) { t += Time.deltaTime; yield return null; }
            float t2 = 0f;
            while (t2 < 0.6f) { t2 += Time.deltaTime; MaxMove = Mathf.Max(MaxMove, Flat(p.transform.position - from).magnitude); yield return null; }
            Fired = MagicCast.CastCount > before;
            if (!Fired) Note($"撃てなかった（StartAttack={started}・手の品 {p.GetCurrentWeapon()?.m_dropPrefab?.name}・エイトル {N(p.GetEitr())}）");
            yield return new WaitForSeconds(1.2f);
        }

        private static Vector3 Flat(Vector3 v) { v.y = 0f; return v; }

        private static IEnumerator Run(Player p)
        {
            Plugin.Log.LogInfo($"{MagicConfig.Tag} probe 開始（魔法 {MagicSpells.All().Count} 件）");
            bool verboseWas = MagicConfig.LogCasts.Value;
            MagicConfig.LogCasts.Value = true;
            yield return new WaitForSeconds(2f);

            // ---- 支度: 食事（エイトルと体力）・習得と属性スキルを白紙に ----
            p.ClearFood();
            foreach (string food in new[] { "YggdrasilPorridge", "SeekerAspic", "MisthareSupreme" })
            {
                GameObject go = ObjectDB.instance.GetItemPrefab(food);
                if (go != null) p.EatFood(go.GetComponent<ItemDrop>().m_itemData.Clone());
            }
            yield return new WaitForSeconds(1.5f);
            Note($"食事の後: 最大体力 {N(p.GetMaxHealth())}・最大エイトル {N(p.GetMaxEitr())}");
            MagicSummon.ReleaseAll(p, "probe の支度");
            MagicApi.SetActive(p, "");
            foreach (MagicElement e in MagicElements.Order) MagicElements.SetLevel(p, e, 0f);

            if (p.GetInventory().GetEmptySlots() < 4)
            {
                // 持ち物がいっぱいだと杖を足せず、手の杖が替わらないまま測ってしまう（2026-11-23 の通し試験で踏んだ）
                Check("支度", false, $"持ち物の空きが {p.GetInventory().GetEmptySlots()} 枠（4 枠以上要る）。台本なら先に clearinv");
                Done(verboseWas); yield break;
            }
            const string fireId = "StaffFireball", iceId = "StaffIceShards", boneId = "StaffSkeleton";
            MagicSpell fire = MagicSpells.Find(fireId), ice = MagicSpells.Find(iceId), bone = MagicSpells.Find(boneId);
            Check("登録", fire != null && ice != null && bone != null && bone.IsSummon,
                $"炎の杖={(fire != null)}・氷の杖={(ice != null)}・骸骨の杖={(bone != null)}（召喚={(bone != null && bone.IsSummon)}）・属性 炎の杖「{(fire != null ? MagicElements.Label(fire.Info.Elements) : "?")}」氷の杖「{(ice != null ? MagicElements.Label(ice.Info.Elements) : "?")}」");
            if (fire == null || ice == null) { Done(verboseWas); yield break; }
            MagicBook.SetPoints(p, fireId, 0f);
            MagicBook.SetPoints(p, iceId, 0f);
            MagicElement fe = First(fire.Info.Elements);

            // ---- 1. 天井（品の値・撃たずに分かる） ----
            ItemDrop.ItemData fireStaff = Give(p, fireId);
            {
                ItemDrop.ItemData.SharedData s = fireStaff.m_shared;
                string tier = MagicCeiling.TierOfItem(fireStaff);
                float cap = MagicCeiling.CapOf(tier);
                float raw = MagicCeiling.MaxTotal(s);
                Note($"手の品の SharedData は prefab と同じ実体か: {ReferenceEquals(s, fire.Shared)}");
                float now = MagicSpells.DmgSum(fireStaff.GetDamage(s.m_maxQuality, 0f));
                Check("天井（品）", cap > 0f && now <= cap + 0.5f && (raw <= cap || now < raw - 0.5f),
                    $"{fireId}・段階 {tier}・天井 {N(cap)}・最大まで強化した元の合計 {N(raw)} → いまの値 {N(now)}");
                int over = 0, seen = 0; float worst = 0f; string worstId = "";
                foreach (MagicSpellInfo info in MagicSpells.All())
                {
                    MagicSpell sp = MagicSpells.Find(info.Id);
                    if (sp == null || sp.Prefab == null) continue;
                    ItemDrop d = sp.Prefab.GetComponent<ItemDrop>();
                    if (d == null) continue;
                    string t2 = MagicCeiling.TierOfShared(d.m_itemData.m_shared);
                    float c2 = MagicCeiling.CapOf(t2);
                    if (c2 <= 0f) continue;
                    seen++;
                    // 火力の帯（2026-11-27・MagicPower）が決めている魔法は、帯の後の1回の火力を見る。品の値を見ると、品のダメージが当たらない魔法（NTSTAFF＝当たるのは爆発だけ）を誤って落とす
                    float v = MagicPower.TryAfter(info.Id, out float bandAfter, out float bandCap) ? bandAfter : MagicSpells.DmgSum(d.m_itemData.GetDamage(d.m_itemData.m_shared.m_maxQuality, 0f));
                    if (bandCap > 0f) c2 = bandCap;
                    if (v > c2 + 0.5f) { over++; if (v - c2 > worst) { worst = v - c2; worstId = info.Id; } }
                }
                Check("天井（全部の魔法）", seen > 0 && over == 0, $"段階の分かる魔法 {seen} 件のうち、最大まで強化した値が天井を超えるもの {over} 件{(over > 0 ? "（最大 " + worstId + " +" + N(worst) + "）" : "")}");
            }

            // ---- 2. 習得点と反動（未習得・炎 0） ----
            {
                // 押し戻しの式の中身（力 × 装備の補正 ÷ 体の重さ × 2.5）を、直接呼んで見る
                Rigidbody rb = p.GetComponent<Rigidbody>();
                FieldInfo fp = AccessTools.Field(typeof(Character), "m_pushForce");
                Vector3 at = p.transform.position;
                p.ApplyPushback(-p.transform.forward, 40f);
                float fGod = ((Vector3)fp.GetValue(p)).magnitude;
                p.SetGodMode(false); p.SetGhostMode(true);   // 無敵を切る間は敵に気づかれないように（2026-11-23 の通し試験で、黒い森の敵に倒されて試験が止まった）   // 無敵の間は Server_devcommands が押し戻しを消す（1回目は力が 0 だった）
                p.ApplyPushback(-p.transform.forward, 40f);
                float f0 = ((Vector3)fp.GetValue(p)).magnitude;
                float moved = 0f, tt = 0f;
                while (tt < 0.6f) { tt += Time.deltaTime; moved = Mathf.Max(moved, Flat(p.transform.position - at).magnitude); yield return null; }
                p.SetGodMode(true); p.SetGhostMode(false);
                Note($"押し戻しを直接呼んだ（力 40）: 無敵のままだと力 {fGod.ToString("0.####")}／無敵を切ると 体の重さ {(rb != null ? rb.mass.ToString("0.###") : "?")}・装備の補正 {p.GetEquipmentMovementModifier().ToString("0.###")}・掛けた直後の力 {f0.ToString("0.####")}・0.6秒で動いた距離 {moved.ToString("0.###")} m");
            }
            Check("持つ", Hold(p, fireStaff), $"手の品 {p.GetCurrentWeapon()?.m_dropPrefab?.name}");
            yield return new WaitForSeconds(1f);
            p.SetGodMode(false); p.SetGhostMode(true);   // 無敵を切る間は敵に気づかれないように（2026-11-23 の通し試験で、黒い森の敵に倒されて試験が止まった）
            yield return Cast(p, 6f);
            p.SetGodMode(true); p.SetGhostMode(false);
            float push1 = MaxMove, force1 = MagicCast.LastPush, rec1 = MagicCast.LastRecoil;
            Check("習得点（1発目）", Fired && Mathf.Approximately(MagicApi.Points(p, fireId), 2f), $"習得点 {N(MagicApi.Points(p, fireId))}（決まり: 1発 2点）");
            yield return Cast(p, 6f);
            Check("習得点（2発目）", Fired && Mathf.Approximately(MagicApi.Points(p, fireId), 4f), $"習得点 {N(MagicApi.Points(p, fireId))}");
            Check("未習得は選べない", !MagicApi.SetActive(p, fireId) && string.IsNullOrEmpty(MagicApi.GetActive(p)), $"SetActive の返り false・選んでいる魔法「{MagicApi.GetActive(p)}」");

            // ---- 3. 習得（498点から1発） ----
            MagicBook.SetPoints(p, fireId, MagicConfig.LearnPointsNow - 2f);
            int changed = 0; Action onChanged = () => changed++;
            MagicApi.Changed += onChanged;
            yield return Cast(p, 6f);
            MagicApi.Changed -= onChanged;
            bool inList = false;
            foreach (MagicSpellInfo i in MagicApi.Learned(p)) if (i.Id == fireId) inList = true;
            Check("習得", Fired && MagicApi.IsLearned(p, fireId) && inList && changed > 0, $"習得点 {N(MagicApi.Points(p, fireId))}/{N(MagicConfig.LearnPointsNow)}・Learned に入った={inList}・Changed が {changed} 回");

            // ---- 4. 反動なし（習得済み・炎 20）と、押し戻しの距離の比べ ----
            foreach (MagicElement one in MagicElements.Order) if ((fire.Info.Elements & one) != 0) MagicElements.SetLevel(p, one, 20f);
            yield return new WaitForSeconds(1f);
            p.SetGodMode(false); p.SetGhostMode(true);   // 無敵を切る間は敵に気づかれないように（2026-11-23 の通し試験で、黒い森の敵に倒されて試験が止まった）
            yield return Cast(p, 6f);
            p.SetGodMode(true); p.SetGhostMode(false);
            float push0 = MaxMove, force0 = MagicCast.LastPush;
            Check("反動", Fired && force1 > 0.0001f && force0 < 0.0001f, $"撃った瞬間に体へ掛かった押し戻しの力: 未習得・炎 0 のとき {force1.ToString("0.####")}（掛けた反動 {N(rec1)}・{push1.ToString("0.###")} m 動いた）／習得済み・炎 20 のとき {force0.ToString("0.####")}（掛けた反動 {N(MagicCast.LastRecoil)}・{push0.ToString("0.###")} m）（決まり: 未習得か属性スキル 20 未満で反動 {N(MagicConfig.RecoilNow)}）");

            // ---- 5. 伸びの倍率（持ち主の杖 ×2）と、当たりのスキル上げを属性スキルへ回す ----
            float elemBefore = p.GetSkills().GetSkillLevel(Skills.SkillType.ElementalMagic);
            Skills.Skill em = SkillOf(p, Skills.SkillType.ElementalMagic);
            float emRaw0 = em != null ? em.m_level * 1000f + em.m_accumulator : -1f;
            float a0 = Acc(p, fe);
            p.RaiseSkill(Skills.SkillType.ElementalMagic, 1f);
            float gainHome = Acc(p, fe) - a0;
            MagicCast.LastCast(out MagicSpellInfo lastHome, out float multHome);

            // ---- 6. 習得した魔法を別の杖（氷の杖）で撃つ ----
            ItemDrop.ItemData iceStaff = Give(p, iceId);
            Hold(p, iceStaff);
            yield return new WaitForSeconds(1f);
            bool set = MagicApi.SetActive(p, fireId);
            MagicSpellInfo cur = MagicApi.Current(p);
            float icePts0 = MagicApi.Points(p, iceId);
            yield return Cast(p, 6f);
            MagicCast.LastCast(out MagicSpellInfo lastOther, out float multOther);
            Check("別の杖で撃つ", set && Fired && cur != null && cur.Id == fireId && lastOther != null && lastOther.Id == fireId && Mathf.Approximately(MagicApi.Points(p, iceId), icePts0),
                $"氷の杖を持って炎の魔法を選んだ: SetActive={set}・Current={cur?.Id}・撃った魔法={lastOther?.Id}・氷の杖の習得点は {N(icePts0)} → {N(MagicApi.Points(p, iceId))}（増えない）");
            a0 = Acc(p, fe);
            p.RaiseSkill(Skills.SkillType.ElementalMagic, 1f);
            float gainOther = Acc(p, fe) - a0;
            float emRaw1 = em != null ? em.m_level * 1000f + em.m_accumulator : -1f;
            Check("伸びの倍率", lastHome != null && Mathf.Approximately(multHome, MagicConfig.GainHomeNow) && Mathf.Approximately(multOther, MagicConfig.GainOtherNow) && gainHome > 0f && gainOther > 0f && Mathf.Abs(gainHome / gainOther - multHome / multOther) < 0.2f,
                $"持ち主の杖 ×{N(multHome)}（炎のスキルの溜まり +{N(gainHome)}）／違う属性の杖 ×{N(multOther)}（+{N(gainOther)}）・比 {N(gainOther > 0f ? gainHome / gainOther : 0f)}（決まり {N(MagicConfig.GainHomeNow / MagicConfig.GainOtherNow)}）");
            Check("元素魔法へは入らない", Mathf.Approximately(emRaw0, emRaw1), $"バニラの元素魔法の段と溜まり {N(emRaw0)} → {N(emRaw1)}（属性スキルへ回した）");
            Note($"杖を持っているときの元素魔法の読み（属性スキルへ読み替え）: {N(p.GetSkills().GetSkillLevel(Skills.SkillType.ElementalMagic))}・読み替える前 {N(elemBefore)}・炎 {N(MagicElements.Level(p, fe))}");

            // ---- 7. 選んだ魔法を外して氷の杖で撃つ（未習得の杖の魔法はその杖でだけ） ----
            MagicApi.SetActive(p, "");
            yield return Cast(p, 6f);
            MagicCast.LastCast(out MagicSpellInfo lastIce, out _);
            Check("杖そのものの魔法", Fired && lastIce != null && lastIce.Id == iceId && Mathf.Approximately(MagicApi.Points(p, iceId), icePts0 + 2f), $"撃った魔法={lastIce?.Id}・氷の杖の習得点 {N(MagicApi.Points(p, iceId))}");

            // ---- 8. 封印（召喚） ----
            if (bone != null)
            {
                ItemDrop.ItemData boneStaff = Give(p, boneId);
                Hold(p, boneStaff);
                MagicBook.SetSealAmount(p, 20f);
                yield return new WaitForSeconds(1f);
                float hp0 = p.GetMaxHealth();
                yield return Cast(p, 8f);
                float t = 0f;
                while (MagicSummon.Count(p) < 1 && t < 10f) { t += Time.deltaTime; yield return null; }
                yield return new WaitForSeconds(1f);
                float hp1 = p.GetMaxHealth();
                Character first = null; float sumHp = 0f; int lvl = 0;
                foreach (Character c in Character.GetAllCharacters())
                    if (c != null && MagicSummon.MySeal(c, p, out _)) { first = c; sumHp = c.GetMaxHealth(); lvl = c.GetLevel(); }
                Check("封印（1体目）", MagicSummon.Count(p) == 1 && Mathf.Abs(hp0 - hp1 - 20f) < 2f && first != null && Mathf.Abs(sumHp - 20f * MagicSummon.Ratio(p)) < 2f,
                    $"本人の最大体力 {N(hp0)} → {N(hp1)}（封印 20）・召喚 {(first != null ? first.gameObject.name : "見つからない")} の体力 {N(sumHp)}（封印1につき {N(MagicSummon.Ratio(p))}）・星 {lvl - 1}・数 {MagicSummon.Count(p)}");
                yield return Cast(p, 8f);
                t = 0f;
                while (MagicSummon.Count(p) < 2 && t < 10f) { t += Time.deltaTime; yield return null; }
                yield return new WaitForSeconds(1f);
                float hp2 = p.GetMaxHealth();
                Check("封印（2体目・何体でも）", MagicSummon.Count(p) == 2 && Mathf.Abs(hp0 - hp2 - 40f) < 2f, $"数 {MagicSummon.Count(p)}・本人の最大体力 {N(hp2)}（封印の合計 {N(MagicSummon.Sealed(p))}）");
                if (first != null)
                {
                    var hit = new HitData();
                    hit.m_damage.m_damage = 99999f;
                    hit.m_point = first.transform.position;
                    first.Damage(hit);
                }
                t = 0f;
                while (MagicSummon.Count(p) > 1 && t < 8f) { t += Time.deltaTime; yield return null; }
                yield return new WaitForSeconds(0.5f);
                float hp3 = p.GetMaxHealth();
                float sealed3 = MagicSummon.Sealed(p);
                // 倒れた分（20）は SummonReturnSeconds（60秒）かけて戻る（2026-11-30 作者「封印の最大体力は60秒かけて戻るのは良い案。」）。数秒後はまだ 20 より多い
                Check("封印（倒れてもすぐは戻らない）", MagicSummon.Count(p) == 1 && sealed3 > 35f && sealed3 < 40.01f && hp3 < hp0 - 33f, $"1体を倒した: 数 {MagicSummon.Count(p)}・封印の合計 {N(sealed3)}（40 から減り始め）・本人の最大体力 {N(hp3)}");
                // 検証の間（devcommands）の「解く」は待たずに戻す作りなので、2体目も倒して見る
                foreach (Character c in Character.GetAllCharacters())
                    if (c != null && MagicSummon.MySeal(c, p, out _)) { var hit2 = new HitData(); hit2.m_damage.m_damage = 99999f; hit2.m_point = c.transform.position; c.Damage(hit2); break; }
                t = 0f;
                while (MagicSummon.Count(p) > 0 && t < 8f) { t += Time.deltaTime; yield return null; }
                Check("封印（2体とも倒れた）", MagicSummon.Count(p) == 0 && MagicSummon.Sealed(p) > 30f, $"数 {MagicSummon.Count(p)}・封印の合計 {N(MagicSummon.Sealed(p))}");
                t = 0f;
                while (t < 30f) { t += Time.deltaTime; yield return null; }
                float sealedMid = MagicSummon.Sealed(p);
                while (MagicSummon.Sealed(p) > 0f && t < 75f) { t += Time.deltaTime; yield return null; }
                yield return new WaitForSeconds(1f);
                // 最大体力は食事の減りで少し下がるので 5% まで見る
                Check("封印（60秒かけて戻る）", t > 54f && t < 64f && sealedMid > 14f && sealedMid < 21f && MagicSummon.Sealed(p) <= 0f && p.GetMaxHealth() > hp0 * 0.95f,
                    $"倒れてから 30 秒で封印の合計 {N(sealedMid)}・0 になるまで {N(t)} 秒・本人の最大体力 {N(p.GetMaxHealth())}（元 {N(hp0)}）");
                MagicBook.SetSealAmount(p, 0f);   // 検証用の量を残さない（残すと、後の台本で詠唱の割合が効かない）
            }

            // ---- 9. 入手（レシピ・商人） ----
            {
                var names = new HashSet<string>(MagicAccess.Names(MagicConfig.RepairPrefabs.Value));
                names.UnionWith(MagicAccess.Names(MagicConfig.WoodcutPrefabs.Value));
                names.Remove("");
                MagicAccess.ApplyRecipes(true);
                int total = 0, on = 0, items = 0;
                foreach (string n in names) if (ObjectDB.instance.GetItemPrefab(n) != null) items++;
                foreach (Recipe r in ObjectDB.instance.m_recipes)
                    if (r != null && r.m_item != null && names.Contains(r.m_item.name)) { total++; if (r.m_enabled) on++; }
                Check("入手（レシピ）", items > 0 && on == 0, $"リペアとウッドカットの品 {items}/{names.Count} 種が居る・そのレシピ {total} 件のうち有効なもの {on} 件");
                GameObject haldor = ZNetScene.instance.GetPrefab("Haldor");
                Trader tr = haldor != null ? haldor.GetComponent<Trader>() : null;
                if (tr != null && items > 0)
                {
                    List<Trader.TradeItem> list = tr.GetAvailableItems();
                    string found = ""; int price = 0;
                    foreach (Trader.TradeItem it in list)
                        if (it != null && it.m_prefab != null && names.Contains(it.m_prefab.name)) { found += it.m_prefab.name + " "; price = it.m_price; }
                    Check("入手（商人）", found.Trim().IndexOf(' ') < 0 && found.Length > 0, $"ハルドールの売り物 {list.Count} 行のうちウッドカットは「{found.Trim()}」{price} コイン（段 {MagicAccess.WoodcutStage() + 1}）");
                }
                else Note($"商人は確かめていない（ハルドールの prefab={(tr != null)}・品 {items} 種）");
            }

            // ---- 10. 巻物は1発1枚減る（2026-11-30 作者「枚数が減らないのと、消費エイトルが少なすぎてマジで無法。」: 1枚と20枚のレシピ・エイトルは巻物の値・100回で習得） ----
            {
                const string scId = "BMR_FireScroll1";
                MagicSpell sc = MagicSpells.Find(scId);
                string carrierName = null;
                foreach (GameObject go in ObjectDB.instance.m_items)
                {
                    ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                    ItemDrop.ItemData.SharedData sh = d != null && d.m_itemData != null ? d.m_itemData.m_shared : null;
                    if (sh != null && MagicSpells.IsStaffShared(sh) && sh.m_ammoType == MagicSpells.SpellAmmo) { carrierName = go.name; break; }
                }
                Recipe rec = null;
                foreach (Recipe r in ObjectDB.instance.m_recipes) if (r != null && r.m_item != null && r.m_item.name == scId && !ScrollRecipes.IsAdded(r)) { rec = r; break; }
                if (sc == null || carrierName == null || rec == null)
                    Check("巻物（支度）", false, $"巻物 {scId}={(sc != null)}・巻物を込める杖={carrierName ?? "無し"}・レシピ={(rec != null)}");
                else
                {
                    MagicAccess.ApplyRecipes(true);
                    Recipe one = ScrollRecipes.OneOf(scId);
                    Check("巻物（20枚のレシピ）", rec.m_enabled && rec.m_amount == ScrollRecipeRule.Batch, $"{scId} の元のレシピの作る数 {rec.m_amount}・並ぶ={rec.m_enabled}");
                    Check("巻物（1枚のレシピ）", one != null && one.m_enabled && one.m_amount == 1 && one.m_resources.Length == rec.m_resources.Length && ScrollRecipes.Ones > 0 && ScrollRecipes.Ones == ScrollRecipes.Batches,
                        $"{scId} の1枚のレシピ={(one != null)}（1枚 {ScrollRecipes.Ones} 件・20枚 {ScrollRecipes.Batches} 件）");

                    Inventory inv = p.GetInventory();
                    inv.RemoveItem(sc.Shared.m_name, 9999);
                    // 本物の製作（InventoryGui.DoCrafting）と同じ形: レシピの数だけ持ち物に足す。20枚を1回
                    inv.AddItem(scId, rec.m_amount, 1, 0, 0L, "", false, true);
                    int slots = 0, count = 0;
                    foreach (ItemDrop.ItemData it in inv.GetAllItems())
                        if (it.m_shared.m_name == sc.Shared.m_name) { slots++; count += it.m_stack; }
                    Check("巻物（20枚作ると1枠に重なる）", slots == 1 && count == 20, $"作った後: {slots} 枠・合計 {count} 枚");

                    // MagicRevamp は魔法の防具（エイトルの回復を持つ兜・胴・脚・肩）を着ていないと、巻物を込める杖を持たせない（Equip Restriction）。
                    // 試験の間だけ切る（測るのは撃った後の仕組み）
                    object restrictWas = SetRevampRestrict("Off");
                    ItemDrop.ItemData carrier = Give(p, carrierName);
                    Hold(p, carrier);
                    yield return new WaitForSeconds(0.5f);
                    Check("巻物（込める杖を持つ）", p.GetCurrentWeapon() == carrier, $"手の品 {p.GetCurrentWeapon()?.m_dropPrefab?.name}（Equip Restriction を {restrictWas ?? "見つからない"} → Off）");
                    MagicApi.SetActive(p, "");
                    MagicBook.SetPoints(p, scId, 0f);
                    yield return new WaitForSeconds(0.5f);
                    yield return Cast(p, 6f);
                    MagicCast.LastCast(out MagicSpellInfo lastSc, out _);
                    int count1 = 0;
                    foreach (ItemDrop.ItemData it in inv.GetAllItems()) if (it.m_shared.m_name == sc.Shared.m_name) count1 += it.m_stack;
                    Check("巻物（1発で1枚減る）", Fired && lastSc != null && lastSc.Id == scId && count1 == 19,
                        $"杖 {carrierName} で {lastSc?.Id} を撃った: 巻物 20 → {count1} 枚");
                    Check("巻物（1発 2点）", Fired && Mathf.Approximately(MagicApi.Points(p, scId), 2f) && !MagicApi.IsLearned(p, scId),
                        $"習得点 {N(MagicApi.Points(p, scId))}・習得={MagicApi.IsLearned(p, scId)}（「1回で習得」なら 200）");
                    // 98 発ぶん（196 点）まで点を差し替えて、99 発目と 100 発目を本当に撃つ
                    MagicBook.SetPoints(p, scId, MagicConfig.LearnPointsNow - 2f * MagicConfig.PointsPerCastNow);
                    yield return Cast(p, 6f);
                    float pts249 = MagicApi.Points(p, scId);
                    bool l249 = MagicApi.IsLearned(p, scId);
                    Check("巻物（99回目は未習得）", Fired && !l249 && Mathf.Approximately(pts249, MagicConfig.LearnPointsNow - MagicConfig.PointsPerCastNow), $"習得点 {N(pts249)}/{N(MagicConfig.LearnPointsNow)}・習得={l249}");
                    yield return Cast(p, 6f);
                    float pts250 = MagicApi.Points(p, scId);
                    int count2 = 0;
                    foreach (ItemDrop.ItemData it in inv.GetAllItems()) if (it.m_shared.m_name == sc.Shared.m_name) count2 += it.m_stack;
                    if (restrictWas != null) SetRevampRestrict(restrictWas.ToString());
                    Check("巻物（100回目で習得）", Fired && MagicApi.IsLearned(p, scId) && count2 == 17, $"習得点 {N(pts250)}/{N(MagicConfig.LearnPointsNow)}・習得={MagicApi.IsLearned(p, scId)}・巻物 {count2} 枚（20 から3発）");
                }
            }

            // ---- 11. 溜めの割合どおりのダメージか（同じ動かない的へ、溜め切りと3割を交互に。P-329 の完了判定） ----
            {
                const string id = "BMP_EikthyrsStaff";
                GameObject pf = ZNetScene.instance.GetPrefab("Troll");
                ItemDrop.ItemData staff = ObjectDB.instance.GetItemPrefab(id) != null ? Give(p, id) : null;
                if (pf == null || staff == null) Check("溜めとダメージ", false, $"的 {(pf != null)}・杖 {(staff != null)}");
                else
                {
                    MagicApi.SetActive(p, "");
                    Hold(p, staff);
                    Vector3 fwd = p.transform.forward; fwd.y = 0f; fwd.Normalize();
                    GameObject go = UnityEngine.Object.Instantiate(pf, p.transform.position + fwd * 4.5f, Quaternion.LookRotation(-fwd));
                    Character c = go.GetComponent<Character>();
                    foreach (BaseAI ai in go.GetComponents<BaseAI>()) ai.enabled = false;
                    c.SetMaxHealth(999999f); c.SetHealth(999999f);
                    float sum = 0f;
                    c.m_onDamaged += (dmg, who) => sum += dmg;
                    yield return new WaitForSeconds(1.5f);
                    float full = 0f, part = 0f; int nFull = 0, nPart = 0;
                    float secs = MagicCharge.CastSecondsOf(p, staff);
                    for (int i = 0; i < 12; i++)
                    {
                        bool isFull = i % 2 == 0;
                        float w = 0f;
                        while (p.InAttack() && w < 6f) { w += Time.deltaTime; yield return null; }
                        yield return new WaitForSeconds(0.3f);
                        p.AddEitr(999f);
                        Vector3 dir = (c.GetCenterPoint() - p.GetEyePoint()).normalized;
                        p.SetLookDir(dir); p.transform.rotation = Quaternion.LookRotation(new Vector3(dir.x, 0f, dir.z));
                        yield return new WaitForSeconds(0.2f);
                        sum = 0f;
                        FDraw.SetValue(p, isFull ? 10f : secs * 0.3f);
                        p.StartAttack(null, false);
                        yield return new WaitForSeconds(3f);
                        if (sum <= 0.01f) continue;   // 散って外れた
                        if (isFull) { full += sum; nFull++; } else { part += sum; nPart++; }
                    }
                    float af = nFull > 0 ? full / nFull : 0f, ap = nPart > 0 ? part / nPart : 0f;
                    // 1発ごとの揺れ（スキルの上下の幅）があるので平均で見る
                    Check("溜めとダメージ", nFull >= 3 && nPart >= 1 && ap > 0f && ap / af > 0.15f && ap / af < 0.5f,
                        $"{id} → 動かない的: 溜め切り 平均 {N(af)}（{nFull}/6 発）・3割 平均 {N(ap)}（{nPart}/6 発）・比 {N(af > 0f ? ap / af : 0f)}（決まり 0.3）");
                    ZNetScene.instance.Destroy(go);
                }
            }

            Done(verboseWas);
        }

        /// <summary>MagicRevamp の「Equip Restriction」を変え、前の値を返す（見つからなければ null）。</summary>
        private static object SetRevampRestrict(string value)
        {
            try
            {
                foreach (BepInEx.PluginInfo pi in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
                {
                    if (pi?.Instance == null || pi.Instance.GetType().Assembly.GetName().Name != "MagicRevamp") continue;
                    foreach (BepInEx.Configuration.ConfigDefinition def in pi.Instance.Config.Keys)
                    {
                        if (def.Key != "Equip Restriction") continue;
                        BepInEx.Configuration.ConfigEntryBase e = pi.Instance.Config[def];
                        object was = e.BoxedValue;
                        e.BoxedValue = Enum.Parse(e.SettingType, value);
                        return was;
                    }
                }
            }
            catch (Exception ex) { Note("Equip Restriction を変えられなかった: " + ex.Message); }
            return null;
        }

        /// <summary>試験の途中でプレイヤーが死ぬと、プレイヤーの上で動いていた試験は消える。次の試験を受けられるように戻す。</summary>
        internal static void ResetAfterDeath()
        {
            if (!_running) return;
            _running = false;
            Plugin.Log.LogInfo($"{MagicConfig.Tag} probe 途中でプレイヤーが死んだので打ち切った");
        }

        private static void Done(bool verboseWas)
        {
            MagicConfig.LogCasts.Value = verboseWas;
            Plugin.Log.LogInfo($"MAGIC_PROBE_DONE pass={_pass} fail={_fail}");
            _running = false;
        }
    }
}
