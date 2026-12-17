using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 録画（94_SkillRecorder）の「測る回」の総点検（2026-11-22 作者「まずやるべきは今までのアプデ内容が実際に何件中何件が正しく動いていなかったかをデータとして出し、記録することです。」）。
    /// 依頼: `python tools/skill_rec.py --force --cfg 52_GearDump.DumpGear=true --only Player:meas_audit`
    /// 行は `MEASURE kind=meas_audit CHECK <P> <判定> <名前> | <中身>`。判定は
    ///   PASS＝ゲームの処理を通して結果が狙いどおり／FAIL＝狙いと違う／PART＝部品（関数）に本物の品を通しただけ／INFO＝数を出すだけ（判定は台帳で）。
    /// 🔴 検証専用。録画の使い捨てワールドとテスト用キャラの写しの中でだけ動く。キャラを殺しうる「死中に活」は最後に回す。
    /// </summary>
    internal sealed partial class SkillRecorderHost
    {
        private static void AuCk(List<string> lines, string p, string verdict, string name, string detail)
        {
            lines.Add($"CHECK {p} {verdict} {name} | {detail}");
            // 2回目（11-22 午後）: 途中で落ちても何が済んだか分かるよう、その場でも1行出す（SKILLREC_ を含むので skill_rec の打ち切りの時計も戻る）
            // 3回目: 中身も同じ行に出す（2回目は打ち切りで最後にまとめて出す CHECK の中身を失った）
            Plugin.Log.LogInfo(SkillRecorder.Tag + $"SKILLREC_AUDIT_NOW {p} {verdict} {name} | {(detail ?? "").Replace('\n', ' ')}");
        }

        private static GameObject AuSpawn(string prefab, Vector3 pos)
        {
            GameObject pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(prefab) : null;
            return pf != null ? UnityEngine.Object.Instantiate(pf, pos, Quaternion.identity) : null;
        }

        private static void AuKill(GameObject go)
        {
            if (go == null) return;
            try
            {
                ZNetView nv = go.GetComponent<ZNetView>();
                if (nv != null && nv.IsValid() && ZNetScene.instance != null) ZNetScene.instance.Destroy(go);
                else UnityEngine.Object.Destroy(go);
            }
            catch { UnityEngine.Object.Destroy(go); }
        }

        /// <summary>出来事（襲撃）を止め、近くのなついていない生き物を消す。捨てワールドは回をまたいで残るので、前の回の残りや襲撃に試しを邪魔させない。</summary>
        private static string AuClearHostiles(Vector3 at, float r = 60f)
        {
            string ev = "";
            try
            {
                if (RandEventSystem.instance != null)
                {
                    var cur = RandEventSystem.instance.GetCurrentRandomEvent();
                    ev = cur != null ? cur.m_name : "なし";
                    RandEventSystem.instance.ResetRandomEvent();
                }
            }
            catch (Exception e) { ev = "止められない: " + e.Message; }
            var gone = new Dictionary<string, int>();
            foreach (Character c in Character.GetAllCharacters().ToList())
            {
                if (c == null || c.IsPlayer() || c.IsTamed() || (c.transform.position - at).sqrMagnitude > r * r) continue;
                string n = Utils.GetPrefabName(c.gameObject);
                gone[n] = (gone.TryGetValue(n, out int k) ? k : 0) + 1;
                AuKill(c.gameObject);
            }
            return $"出来事 {ev}・{r:0}m 内の生き物を消した {gone.Values.Sum()} 体 " + string.Join(",", gone.Select(kv => kv.Key + "×" + kv.Value).ToArray());
        }

        private static ItemDrop.ItemData AuItem(string prefab, int stack, int quality = 1)
        {
            GameObject pf = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(prefab) : null;
            ItemDrop d = pf != null ? pf.GetComponent<ItemDrop>() : null;
            if (d == null) return null;
            ItemDrop.ItemData it = d.m_itemData.Clone();
            it.m_dropPrefab = pf;
            it.m_stack = Mathf.Clamp(stack, 1, Mathf.Max(1, it.m_shared.m_maxStackSize));
            it.m_quality = Mathf.Clamp(quality, 1, Mathf.Max(1, it.m_shared.m_maxQuality));
            it.m_durability = it.GetMaxDurability();
            return it;
        }

        /// <summary>ExtraSlots.API.GetAmmoSlots() の弾の枠を、メンバーを名前で探して読む（型を参照しない）。開いている枠のマスを返す。</summary>
        private static List<string> AuAmmoSlots(out List<Vector2i> open)
        {
            open = new List<Vector2i>();
            var info = new List<string>();
            Type api = AccessTools.TypeByName("ExtraSlots.API");
            MethodInfo m = api?.GetMethod("GetAmmoSlots", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
            if (m == null) { info.Add("GetAmmoSlots が無い"); return info; }
            object res;
            try { res = m.Invoke(null, null); } catch (Exception e) { info.Add("GetAmmoSlots で落ちた: " + (e.InnerException ?? e).Message); return info; }
            if (!(res is IEnumerable list)) { info.Add("GetAmmoSlots の戻り " + (res?.GetType().Name ?? "null")); return info; }
            bool named = false;
            foreach (object s in list)
            {
                if (s == null) continue;
                Type t = s.GetType();
                var members = new List<string>();
                Vector2i? pos = null; bool? active = null;
                foreach (MemberInfo mi in t.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    Type mt = (mi as FieldInfo)?.FieldType ?? ((mi as PropertyInfo)?.CanRead == true && (mi as PropertyInfo).GetIndexParameters().Length == 0 ? (mi as PropertyInfo).PropertyType : null);
                    if (mt == null || mi.Name.Contains("k__BackingField")) continue;
                    object v;
                    try { v = mi is FieldInfo fi ? fi.GetValue(s) : ((PropertyInfo)mi).GetValue(s); } catch { continue; }
                    if (mt == typeof(Vector2i) && pos == null) pos = (Vector2i)v;
                    if (mt == typeof(bool) && mi.Name.IndexOf("activ", StringComparison.OrdinalIgnoreCase) >= 0 && active == null) active = (bool)v;
                    if (mt == typeof(bool) || mt == typeof(Vector2i) || mt == typeof(string) || mt == typeof(int)) members.Add(mi.Name + "=" + v);
                }
                if (!named) { info.Add(t.Name + "{" + string.Join(",", members.Take(14).ToArray()) + "}"); named = true; }
                else info.Add((pos.HasValue ? $"({pos.Value.x},{pos.Value.y})" : "位置?") + " 開=" + (active?.ToString() ?? "?"));
                if (pos.HasValue && active != false) open.Add(pos.Value);
            }
            info.Insert(0, "弾の枠 開 " + open.Count);
            return info;
        }

        private static object AuInvoke(MethodInfo m, object self, params object[] want)
        {
            ParameterInfo[] ps = m.GetParameters();
            var args = new object[ps.Length];
            for (int i = 0; i < ps.Length; i++)
                args[i] = i < want.Length ? want[i] : (ps[i].HasDefaultValue ? ps[i].DefaultValue : (ps[i].ParameterType.IsValueType ? Activator.CreateInstance(ps[i].ParameterType) : null));
            return m.Invoke(self, args);
        }

        private IEnumerator MeasureAudit(Vector3 pPos, List<string> lines)
        {
            Player p = Player.m_localPlayer;
            // 2026-11-22 5回目: 捨てワールドに残った敵に、入った直後（不死身にする前）に倒されていた。10 秒後の生き返りが総点検の途中に割り込み、
            // 体が消えて後ろの検査が全部落ちた（P-143・P-160 の FAIL と MessageHud の例外）。死んでいたら生き返らせてから始める
            if (p == null || p.IsDead() || RespawnChoice.Active)
            {
                string why = p == null ? "体が無い" : (p.IsDead() ? "死んでいた" : "生き返りの待ち");
                try { AccessTools.Method(typeof(RespawnChoice), "Choose").Invoke(null, new object[] { RespawnPick.Grave }); } catch { }
                float t0 = Time.realtimeSinceStartup;
                Player np = null;
                while (Time.realtimeSinceStartup - t0 < 60f)
                {
                    np = Player.m_localPlayer;
                    if (np != null && np != p && !np.IsDead()) break;
                    np = null;
                    yield return new WaitForSecondsRealtime(0.5f);
                }
                AuCk(lines, "ALL", np != null ? "INFO" : "FAIL", "始めたときの体", why + (np != null ? "・生き返らせてから始めた" : "・60 秒待っても生き返らない"));
                if (np == null) yield break;
                p = np;
                yield return new WaitForSecondsRealtime(2f);
                pPos = p.transform.position;
            }
            p.SetGodMode(true);
            AuCk(lines, "ALL", "INFO", "始める前の片付け", AuClearHostiles(p.transform.position));
            TakeBackGear(p);
            yield return new WaitForSeconds(0.3f);

            // ---------------- 0. 差し込みが当たっているか（全 P 共通） ----------------
            try { AuditPatches(lines); } catch (Exception e) { AuCk(lines, "ALL", "INFO", "差し込みの点検", "失敗: " + e.Message); }

            // ---------------- 1. 品の名前（P-021/022/024/029/031/053） ----------------
            // 名前は GearDump の表（日本語名）で見る。ここで Localize すると録画の画面の言語で英語を拾った（2026-11-22 の1回目）

            // ---------------- 2. ポータルで鉱石を運べる（P-124） ----------------
            try
            {
                bool key = ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey(GlobalKeys.TeleportAll);
                ItemDrop.ItemData ore = AuItem("CopperOre", 5);
                bool vanillaTp = ore != null && ore.m_shared.m_teleportable;
                if (ore != null) p.GetInventory().AddItem(ore);
                bool tp = p.IsTeleportable(key), tpNoKey = p.GetInventory().IsTeleportable(false);
                AuCk(lines, "P-124", tp && key ? "PASS" : "FAIL", "銅鉱石を持ってポータルに入れる", $"ポータルの判定（世界の鍵を渡す） {tp}・鍵なしの判定 {tpNoKey}・世界の鍵 TeleportAll={key}・品そのもののポータル可={vanillaTp}");
                if (ore != null) p.GetInventory().RemoveItem(ore);
            }
            catch (Exception e) { AuCk(lines, "P-124", "INFO", "ポータル", "失敗: " + e.Message); }

            // ---------------- 3. 最大強化に要る作業台の段（P-171） ----------------
            try
            {
                Recipe hb = ObjectDB.instance.m_recipes.FirstOrDefault(r => r != null && r.m_item != null && r.m_item.name == "HelmetBronze");
                int lv = hb != null ? hb.GetRequiredStationLevel(4) : -1;
                int over = 0, seen = 0; var bad = new List<string>();
                foreach (Recipe r in ObjectDB.instance.m_recipes)
                {
                    if (r == null || r.m_item == null || !StationCapTable.Reach.TryGetValue(r.m_item.name, out int reach)) continue;
                    seen++;
                    int need = r.GetRequiredStationLevel(Mathf.Max(1, r.m_item.m_itemData.m_shared.m_maxQuality));
                    int cap = Mathf.Max(reach, Mathf.Max(1, r.m_minStationLevel));
                    if (need > cap) { over++; if (bad.Count < 8) bad.Add($"{r.m_item.name}:{need}>{cap}"); }
                }
                AuCk(lines, "P-171", lv == 3 && over == 0 ? "PASS" : "FAIL", "青銅の兜を品質4へ上げる作業台の段", $"要る段={lv}（狙い 3）・表の品 {seen} 件のうち上限を超える {over} 件 {string.Join(",", bad.ToArray())}");
            }
            catch (Exception e) { AuCk(lines, "P-171", "INFO", "作業台の段", "失敗: " + e.Message); }
            try
            {
                MethodInfo grs = AccessTools.Method(typeof(Recipe), nameof(Recipe.GetRequiredStationLevel));
                Patches pi = Harmony.GetPatchInfo(grs);
                string owners = pi == null ? "差し込み無し" : string.Join(",", pi.Postfixes.Concat(pi.Prefixes).Concat(pi.Transpilers).Select(x => x.owner + ":" + x.PatchMethod.DeclaringType?.Name + ":" + x.priority).ToArray());
                foreach (string nm in new[] { "HelmetBronze", "StaffBlackforest_TW", "neckhelm", "neckchest", "StaffSurtling_TW" })
                    foreach (Recipe r in ObjectDB.instance.m_recipes.Where(x => x != null && x.m_item != null && x.m_item.name == nm))
                    {
                        int q = r.m_item.m_itemData.m_shared.m_maxQuality;
                        object viaReflect = grs.Invoke(r, new object[] { q });
                        StationCapTable.Reach.TryGetValue(r.m_item.name, out int reach);
                        AuCk(lines, "P-171", "INFO", "作業台の段の中身", $"{r.name} 品={r.m_item.name} 台={(r.m_craftingStation != null ? r.m_craftingStation.name : "-")} 最小の段={r.m_minStationLevel} 最大品質={q} 直接={r.GetRequiredStationLevel(q)} 反射={viaReflect} 表の上限={reach} 有効={StationCapConfig.IsOn()} 有効化={r.m_enabled}");
                    }
                AuCk(lines, "P-171", "INFO", "GetRequiredStationLevel の差し込み", owners);
            }
            catch (Exception e) { AuCk(lines, "P-171", "INFO", "作業台の段の中身", "失敗: " + e.Message); }
            try
            {
                float run = SpeedClampVanilla.Run(p), jog = SpeedClampVanilla.Jog(p);
                AuCk(lines, "ALL", "PASS", "逆パッチ SpeedClampVanilla を呼べる", $"走り {SkillRecorder.N(run)}・小走り {SkillRecorder.N(jog)}");
            }
            catch (Exception e) { AuCk(lines, "ALL", "FAIL", "逆パッチ SpeedClampVanilla を呼べる", (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message); }

            // ---------------- 4. 最大品質縛り（P-025） ----------------
            yield return AuditMaxQuality(p, lines);

            // ---------------- 5. 装備セットの付け替え（P-126・P-083・P-085） ----------------
            yield return AuditEquipSets(p, lines);

            // ---------------- 6. 箱: 探す・錠・全部入れる／まとめて入れるで追加の枠を動かさない（P-157・P-125・P-170・P-134・P-176） ----------------
            yield return AuditBoxes(p, pPos, lines);

            // ---------------- 7. 星の抽選（P-159・P-176） ----------------
            yield return AuditStars(pPos, lines);

            // ---------------- 8. なついた仲間を「離れて消える」で消さない（P-173） ----------------
            yield return AuditTamed(pPos, lines);

            // ---------------- 9. 宝箱の中身（P-089） ----------------
            yield return AuditChestLoot(pPos, lines);

            // ---------------- 10. mod の効果音をゲームの音量へ（P-120） ----------------
            yield return AuditSfx(pPos, lines);

            // ---------------- 11. 平地の敵の体力（P-042・P-053） ----------------
            try { AuditPlains(lines); } catch (Exception e) { AuCk(lines, "P-042", "INFO", "平地の敵", "失敗: " + e.Message); }

            // ---------------- 12. 沈んだ墓の泥山の鉄くず（P-018） ----------------
            try { AuditMudpile(lines); } catch (Exception e) { AuCk(lines, "P-018", "INFO", "泥山", "失敗: " + e.Message); }
            yield return AuditCreatureDrops(pPos, lines);

            // ---------------- 13. 自作の動き・矢除けの指輪・船の取り壊し・墓標のまとめ（P-073・P-077・P-175・P-117） ----------------
            try { AuditParts(p, lines); } catch (Exception e) { AuCk(lines, "P-073", "INFO", "部品", "失敗: " + e.Message); }

            // ---------------- 14. キーの割り当て（P-083・P-086・P-092・P-098・P-104・P-113） ----------------
            try { AuditKeys(lines); } catch (Exception e) { AuCk(lines, "P-086", "INFO", "キー", "失敗: " + e.Message); }

            // ---------------- 15. 持ち物の画面と作成の一覧（P-143・P-144・P-145・P-111・P-112・P-106） ----------------
            yield return AuditInventoryUi(p, lines);

            // ---------------- 16. 跳び退き（P-160） ----------------
            yield return AuditBackstep(p, pPos, lines);

            // ---------------- 16b. その地域の素材1つでレシピを出す（P-096）・矢とボルトの仲間（P-172） ----------------
            try { AuditRecipeReveal(p, lines); } catch (Exception e) { AuCk(lines, "P-096", "FAIL", "レシピの開示", "失敗: " + (e.InnerException ?? e).Message); }
            try
            {
                string ga = Boxes.GroupOf(AuItem("ArrowWood", 1)), gb = Boxes.GroupOf(AuItem("BoltBone", 1));
                AuCk(lines, "P-172", ga != gb ? "PART" : "FAIL", "矢とボルトを別の仲間に（関数に通した）", $"木の矢={ga} 骨のボルト={gb}");
            }
            catch (Exception e) { AuCk(lines, "P-172", "FAIL", "矢とボルト", "失敗: " + e.Message); }

            // ================ 2回目（11-22 午後）: 残り 46 件 ================
            yield return AuditRound2(p, pPos, lines);

            // ---------------- 17. 死中に活（P-079・P-081）— キャラを殺しうるので最後 ----------------
            yield return AuditLastStand(p, pPos, lines);

            // ---------------- 18. 死亡時ドロップ（P-023・P-117）— 待ちの間にもう一度死ぬ一撃を受けて、本当に死ぬ ----------------
            if (Player.m_localPlayer != null && !Player.m_localPlayer.IsDead()) yield return AuditDeathDrops(Player.m_localPlayer, pPos, lines);

            p = Player.m_localPlayer;
            if (p != null && !p.IsDead()) { p.SetGodMode(true); TakeBackGear(p); }
        }

        // ================================================================

        private static readonly HashSet<string> AuPrepareSkip = new HashSet<string>(StringComparer.Ordinal) { "ReplaceEpicLootBalanced_Guard" };

        private static void AuditPatches(List<string> lines)
        {
            Harmony h = Plugin.HarmonyInstance;
            var patched = new HashSet<Type>();
            foreach (MethodBase m in Harmony.GetAllPatchedMethods())
            {
                Patches info = Harmony.GetPatchInfo(m);
                if (info == null) continue;
                foreach (Patch pt in info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers))
                    if (pt.owner == h.Id && pt.PatchMethod != null && pt.PatchMethod.DeclaringType != null) patched.Add(pt.PatchMethod.DeclaringType);
            }
            int total = 0, ok = 0, prepFalse = 0, noPrep = 0;
            var listNo = new List<string>();
            var listOff = new List<string>();
            foreach (Type t in AccessTools.GetTypesFromAssembly(typeof(Plugin).Assembly))
            {
                if (t == null) continue;
                bool cls = t.GetCustomAttributes(typeof(HarmonyPatch), true).Length > 0;
                if (!cls) continue;
                total++;
                if (patched.Contains(t)) { ok++; continue; }
                MethodInfo prep = AccessTools.DeclaredMethod(t, "Prepare");
                if (prep == null) { noPrep++; listNo.Add(t.Name); continue; }
                if (AuPrepareSkip.Contains(t.Name)) { listOff.Add(t.Name + "=skip"); prepFalse++; continue; }
                string r;
                try { r = Convert.ToString(AuInvoke(prep, null)); }
                catch (Exception e) { r = "例外:" + (e.InnerException ?? e).GetType().Name; }
                prepFalse++;
                listOff.Add(t.Name + "=" + r);
            }
            AuCk(lines, "ALL", "INFO", "差し込みの数", $"クラス {total}・当たっている {ok}・Prepare が当てなかった {prepFalse}・Prepare が無いのに当たっていない {noPrep}");
            for (int i = 0; i < listNo.Count; i += 12)
                AuCk(lines, "ALL", "INFO", "当たっていない（Prepare 無し）", string.Join(" ", listNo.Skip(i).Take(12).ToArray()));
            for (int i = 0; i < listOff.Count; i += 12)
                AuCk(lines, "ALL", "INFO", "当たっていない（Prepare）", string.Join(" ", listOff.Skip(i).Take(12).ToArray()));
        }

        private static void AuditNames(List<string> lines)
        {
            int n = 0, raw = 0, ascii = 0, paren = 0;
            var exRaw = new List<string>(); var exAscii = new List<string>(); var exParen = new List<string>();
            foreach (GameObject go in ObjectDB.instance.m_items)
            {
                ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                if (d == null || d.m_itemData?.m_shared == null) continue;
                var sh = d.m_itemData.m_shared;
                bool gear = sh.m_itemType != ItemDrop.ItemData.ItemType.None && sh.m_itemType != ItemDrop.ItemData.ItemType.Misc && sh.m_itemType != ItemDrop.ItemData.ItemType.Trophy;
                if (!gear) continue;
                if (ObjectDB.instance.m_recipes.All(r => r == null || r.m_item == null || r.m_item.name != go.name)) continue;   // 作れる物だけ
                n++;
                string ja = Localization.instance.Localize(sh.m_name) ?? "";
                if (ja.Contains("$") || ja.StartsWith("[")) { raw++; if (exRaw.Count < 12) exRaw.Add(go.name + "→" + ja); continue; }
                if (ja.Length > 0 && ja.All(c => c < 0x80)) { ascii++; if (exAscii.Count < 12) exAscii.Add(go.name + "→" + ja); }
                if (ja.Contains("（") || ja.Contains("(")) { paren++; if (exParen.Count < 12) exParen.Add(go.name + "→" + ja); }
            }
            AuCk(lines, "P-022", raw == 0 ? "PASS" : "FAIL", "作れる装備に鍵のままの名前が無い", $"作れる装備 {n} 品・鍵のまま {raw} {string.Join(" ", exRaw.ToArray())}");
            AuCk(lines, "P-021", paren == 0 ? "PASS" : "FAIL", "作れる装備の名前に括弧書きが無い", $"括弧つき {paren} {string.Join(" ", exParen.ToArray())}");
            AuCk(lines, "P-053", "INFO", "作れる装備のうち英語のままの名前", $"{ascii} 品 {string.Join(" ", exAscii.ToArray())}");
        }

        private IEnumerator AuditMaxQuality(Player p, List<string> lines)
        {
            Recipe target = null; Piece.Requirement locked = null;
            foreach (Recipe r in ObjectDB.instance.m_recipes)
            {
                if (r == null || r.m_item == null || !r.m_enabled || r.m_resources == null) continue;
                var gears = r.m_resources.Where(q => q != null && q.m_resItem != null && q.m_resItem.m_itemData.m_shared.m_maxQuality > 1 && q.m_resItem.m_itemData.m_shared.m_maxStackSize <= 1).ToList();
                if (gears.Count != 1 || !MaxQualityLock.IsLocked(gears[0]) || MaxQualityLock.AnyQuality.Contains(gears[0])) continue;
                target = r; locked = gears[0]; break;
            }
            if (target == null) { AuCk(lines, "P-025", "FAIL", "最大品質縛り", "縛りの掛かったレシピが1つも無い（MaxQualityLock.Active=" + MaxQualityLock.Active + "）"); yield break; }
            string gearName = locked.m_resItem.name;
            int maxQ = locked.m_resItem.m_itemData.m_shared.m_maxQuality;
            bool r1 = false, r2 = false; int leftQ = -1; string err = "";
            for (int pass = 0; pass < 3; pass++)
            {
                TakeBackGear(p);
                yield return new WaitForSeconds(0.2f);
                foreach (Piece.Requirement q in target.m_resources)
                {
                    if (q == null || q.m_resItem == null || q == locked) continue;
                    int amt = q.GetAmount(1); if (amt > 0) GiveQ(p, q.m_resItem.name, 1, amt);
                }
                if (pass == 0) GiveQ(p, gearName, 1);
                if (pass == 1) GiveQ(p, gearName, maxQ);
                if (pass == 2) { GiveQ(p, gearName, 1); GiveQ(p, gearName, maxQ); }
                yield return new WaitForSeconds(0.2f);
                try
                {
                    bool have = (bool)_haveReqItems.Invoke(p, new object[] { target, false, 1, 1 });
                    if (pass == 0) r1 = have;
                    if (pass == 1) r2 = have;
                    if (pass == 2)
                    {
                        MethodInfo cons = AccessTools.Method(typeof(Player), nameof(Player.ConsumeResources));
                        AuInvoke(cons, p, target.m_resources, 1, -1, 1);
                        var rest = p.GetInventory().GetAllItems().Where(i => i.m_dropPrefab != null && i.m_dropPrefab.name == gearName).ToList();
                        leftQ = rest.Count == 1 ? rest[0].m_quality : -rest.Count;
                    }
                }
                catch (Exception e) { err += " " + (e.InnerException ?? e).Message; }
            }
            TakeBackGear(p);
            bool ok = !r1 && r2 && leftQ == 1;
            AuCk(lines, "P-025", ok ? "PASS" : "FAIL", "最大品質縛り（品質1では作れず・最大なら作れ・両方あれば最大が消える）",
                 $"レシピ {target.name}（{target.m_item.name}）素材 {gearName}（最大 {maxQ}）品質1で作れる={r1}（狙い False）最大で作れる={r2}（狙い True）両方あって作った後に残った品質={leftQ}（狙い 1）{err}");
        }

        private IEnumerator AuditEquipSets(Player p, List<string> lines)
        {
            TakeBackGear(p);
            yield return new WaitForSeconds(0.2f);
            ItemDrop.ItemData h = Give(p, "HelmetBronze"), c = Give(p, "ArmorBronzeChest");
            if (h == null || c == null) { AuCk(lines, "P-126", "FAIL", "装備セット", "青銅の防具を渡せない"); yield break; }
            p.EquipItem(h, false); p.EquipItem(c, false);
            yield return new WaitForSeconds(0.2f);
            int cur0 = EquipmentSets.Current(p);
            Func<int> worn = () => p.GetInventory().GetEquippedItems().Count(EquipmentSets.IsArmor);
            int a = worn(), b = -1, d = -1; string names = "";
            string err = "";
            int other = cur0 == 0 ? 1 : 0;
            try { EquipmentSets.Switch(p, other, true); } catch (Exception e) { err += " " + e.Message; }
            yield return new WaitForSeconds(0.3f);
            b = worn();
            try { EquipmentSets.Switch(p, cur0, true); } catch (Exception e) { err += " " + e.Message; }
            yield return new WaitForSeconds(0.3f);
            d = worn();
            names = string.Join(",", p.GetInventory().GetEquippedItems().Where(EquipmentSets.IsArmor).Select(i => i.m_dropPrefab != null ? i.m_dropPrefab.name : "?").ToArray());
            bool ok = a == 2 && b == 0 && d == 2 && names.Contains("HelmetBronze") && names.Contains("ArmorBronzeChest");
            AuCk(lines, "P-126", ok ? "PASS" : "FAIL", "装備セットの付け替え（1→2→1）", $"着ている防具 {a}→{b}→{d}（狙い 2→0→2）戻った物 {names}{err}");
            TakeBackGear(p);
        }

        private IEnumerator AuditBoxes(Player p, Vector3 pPos, List<string> lines)
        {
            TakeBackGear(p);
            GameObject chest = AuSpawn("piece_chest_wood", pPos + new Vector3(0f, 0f, 2.2f));
            if (chest == null) { AuCk(lines, "P-157", "FAIL", "箱", "piece_chest_wood を出せない"); yield break; }
            yield return new WaitForSeconds(1.0f);
            Container box = chest.GetComponent<Container>();
            Inventory bi = box.GetInventory();
            ItemDrop.ItemData resin = AuItem("Resin", 5);
            bi.AddItem(resin);
            yield return new WaitForSeconds(0.3f);

            // 探す
            try
            {
                MethodInfo search = AccessTools.Method(typeof(ChestFinder), "Search");
                var marks = AccessTools.Field(typeof(ChestFinder), "_marks").GetValue(null) as IList;
                int before = marks != null ? marks.Count : -1;
                AuInvoke(search, null, resin.m_shared.m_name, true);
                int after = marks != null ? marks.Count : -1;
                AuCk(lines, "P-157", after >= 1 ? "PASS" : "FAIL", "近くの箱から樹脂を探して光らせる", $"光らせた箱 {before}→{after}（狙い 1 以上）");
            }
            catch (Exception e) { AuCk(lines, "P-157", "FAIL", "箱探し", "失敗: " + (e.InnerException ?? e).Message); }

            // 錠
            try
            {
                bool t1 = BoxLock.Toggle(box, resin.m_shared.m_name), l1 = BoxLock.Locked(box, resin.m_shared.m_name);
                bool t2 = BoxLock.Toggle(box, resin.m_shared.m_name), l2 = BoxLock.Locked(box, resin.m_shared.m_name);
                AuCk(lines, "P-125", l1 && !l2 ? "PART" : "FAIL", "箱の品の錠（付ける→外す）", $"付けた={t1}/{l1} 外した={t2}/{!l2}（炉へ入れない処理そのものは通していない）");
            }
            catch (Exception e) { AuCk(lines, "P-125", "FAIL", "錠", "失敗: " + e.Message); }

            // 追加の枠の矢: 全部入れる・まとめて入れる
            Inventory inv = p.GetInventory();
            Vector2i slot = new Vector2i(-1, -1);
            ItemDrop.ItemData arrows = null;
            var tried = new List<string>();
            // 2026-11-22 3回目: 前は「ExtraSlots のマス」ならどこでも矢を置いていた。食べ物・装備の枠に置くと ExtraSlots が矢を別のマスへ逃がし、
            //   「枠の品でない」が並ぶだけで何も測れていなかった。いまは ExtraSlots.API.GetAmmoSlots() の弾の枠だけを使う。
            List<string> ammoInfo = AuAmmoSlots(out List<Vector2i> ammoPos);
            // 4回目: 3回目は (0,5) が埋まっていて、(1,5)・(2,5) へ置いた矢は ExtraSlots が別のマスへ動かした（置いた所に無い）。
            //   埋まっている弾の枠に矢があれば、それをそのまま使う。置いた矢がどこへ行ったかも出す。
            foreach (Vector2i v in ammoPos)
            {
                ItemDrop.ItemData at0 = inv.GetItemAt(v.x, v.y);
                if (at0 != null)
                {
                    bool ammo = at0.m_shared.m_itemType == ItemDrop.ItemData.ItemType.Ammo;
                    tried.Add($"({v.x},{v.y})に{(at0.m_dropPrefab != null ? at0.m_dropPrefab.name : at0.m_shared.m_name)}×{at0.m_stack}・枠の品={ExtraSlotsGuard.InSlot(at0)}・装備={at0.m_equipped}");
                    if (ammo && !at0.m_equipped && ExtraSlotsGuard.InSlot(at0)) { slot = v; arrows = at0; break; }
                    continue;
                }
                if (!inv.AddItem(AuItem("ArrowWood", 20), v)) { tried.Add($"({v.x},{v.y})置けない"); continue; }
                ItemDrop.ItemData at = inv.GetItemAt(v.x, v.y);
                if (at != null && ExtraSlotsGuard.InSlot(at)) { slot = v; arrows = at; break; }
                string went = string.Join(",", inv.GetAllItems().Where(i => i.m_dropPrefab != null && i.m_dropPrefab.name == "ArrowWood").Select(i => $"({i.m_gridPos.x},{i.m_gridPos.y})×{i.m_stack}").ToArray());
                tried.Add($"({v.x},{v.y}){(at == null ? "置いた所に無い（矢の在りか " + went + "）" : "枠の品でない")}");
                if (at != null) inv.RemoveItem(at);
            }
            AuCk(lines, "P-170", "INFO", "ExtraSlots の弾の枠", string.Join(" / ", ammoInfo.ToArray()) + " 試した: " + string.Join(" ", tried.ToArray()));
            if (slot.x < 0) { AuCk(lines, "P-170", ammoPos.Count == 0 ? "INFO" : "FAIL", "追加の枠", ammoPos.Count == 0 ? "弾の枠が開いていない（この世界では矢を置けないので測れない）" : "弾の枠に矢を置けない: " + string.Join(" ", tried.ToArray())); }
            else
            {
                bool placed = true;
                int start = arrows.m_stack;
                bi.AddItem(AuItem("ArrowWood", 10));
                yield return new WaitForSeconds(0.3f);
                bool inSlot = ExtraSlotsGuard.InSlot(inv.GetItemAt(slot.x, slot.y));
                string err = "";
                // まとめて入れる（バニラの StackAll）
                try { bi.StackAll(inv, false); } catch (Exception e) { err += " StackAll:" + e.Message; }
                yield return new WaitForSeconds(0.3f);
                ItemDrop.ItemData afterStack = inv.GetItemAt(slot.x, slot.y);
                int left1 = afterStack != null ? afterStack.m_stack : 0;
                // 全部入れる（箱を開いて）
                int left2 = -1;
                try
                {
                    InventoryGui.instance.Show(box, 1);
                }
                catch (Exception e) { err += " Show:" + e.Message; }
                yield return new WaitForSeconds(0.6f);
                try { BoxStack.StoreAll(p); } catch (Exception e) { err += " StoreAll:" + e.Message; }
                yield return new WaitForSeconds(0.4f);
                ItemDrop.ItemData afterStore = inv.GetItemAt(slot.x, slot.y);
                left2 = afterStore != null ? afterStore.m_stack : 0;
                try { InventoryGui.instance.Hide(); } catch { }
                AuCk(lines, "P-176", placed && left1 == start ? "PASS" : "FAIL", "まとめて入れるで追加の枠の矢を動かさない", $"枠 ({slot.x},{slot.y}) 置けた={placed} 枠の判定={inSlot} 残った矢 {left1}（狙い {start}）{err}");
                AuCk(lines, "P-170", placed && left2 == start ? "PASS" : "FAIL", "全部入れるで追加の枠の矢を動かさない", $"残った矢 {left2}（狙い {start}）{err}");
                AuCk(lines, "P-134", placed && left1 == start && left2 == start ? "PASS" : "FAIL", "送る・並べるで追加の枠を外す（全部入れる・まとめて入れるで代わりに見た）", $"{left1}/{left2}");
            }
            AuKill(chest);
            TakeBackGear(p);
        }

        private IEnumerator AuditStars(Vector3 pPos, List<string> lines)
        {
            var made = new List<Character>();
            string err = "";
            try
            {
                SpawnRoll.Begin();
                for (int i = 0; i < 40; i++)
                {
                    float a = i * Mathf.PI * 2f / 40f;
                    GameObject go = AuSpawn("Boar", pPos + new Vector3(Mathf.Cos(a) * 18f, 0.5f, Mathf.Sin(a) * 18f));
                    Character ch = go != null ? go.GetComponent<Character>() : null;
                    if (ch != null) made.Add(ch);
                }
            }
            catch (Exception e) { err = e.Message; }
            finally { SpawnRoll.End(); }
            yield return new WaitForSeconds(0.5f);
            var hist = new int[8];
            foreach (Character c in made) if (c != null) hist[Mathf.Clamp(c.GetLevel(), 0, 7)]++;
            int starred = hist.Skip(2).Sum();
            // 表そのもの（部品）
            var tab = new int[8];
            if (made.Count > 0 && made[0] != null)
                for (int i = 0; i < 3000; i++) tab[Mathf.Clamp(CreatureLevels.RollLevel(made[0]), 0, 7)]++;
            foreach (Character c in made) if (c != null) AuKill(c.gameObject);
            AuCk(lines, "P-159", starred > 0 ? "PASS" : "FAIL", "バニラで星0の敵（イノシシ）にも星の抽選が回る",
                 $"湧かせた {made.Count} 体の段（1=星0）: {string.Join(" ", Enumerable.Range(1, 6).Select(i => i + ":" + hist[i]).ToArray())}・表を3000回: {string.Join(" ", Enumerable.Range(1, 6).Select(i => i + ":" + tab[i]).ToArray())}・世界の段 {CreatureLevels.GetWorldLevel()} {err}");
        }

        private IEnumerator AuditTamed(Vector3 pPos, List<string> lines)
        {
            GameObject go = AuSpawn("Wolf", pPos + new Vector3(-12f, 0.5f, 6f));
            if (go == null) { AuCk(lines, "P-173", "FAIL", "仲間", "Wolf を出せない"); yield break; }
            yield return new WaitForSeconds(0.5f);
            Character ch = go.GetComponent<Character>();
            MonsterAI ai = go.GetComponent<MonsterAI>();
            string err = ""; bool before = false, after = true;
            try
            {
                ch.SetTamed(true);
                ai.SetDespawnInDay(true);
                before = ai.DespawnInDay();
                MethodInfo m = AccessTools.Method(typeof(BaseAI), "MoveAwayAndDespawn");
                AuInvoke(m, ai, 0.1f, true);
                after = ai.DespawnInDay();
            }
            catch (Exception e) { err = (e.InnerException ?? e).Message; }
            yield return new WaitForSeconds(1.0f);
            bool alive = go != null && ch != null && !ch.IsDead();
            AuCk(lines, "P-173", before && !after && alive ? "PASS" : "FAIL", "なついた狼を「離れて消える」で消さない", $"昼に消える印 {before}→{after}（狙い True→False）残っている={alive} {err}");
            AuKill(go);
        }

        private IEnumerator AuditChestLoot(Vector3 pPos, List<string> lines)
        {
            string[] removed = { "Feathers", "ArrowFlint", "SpearWood" };
            int chests = 0, withCoins = 0, withRemoved = 0; var seen = new HashSet<string>();
            for (int i = 0; i < 5; i++)
            {
                GameObject go = AuSpawn("TreasureChest_blackforest", pPos + new Vector3(4f + i * 1.5f, 0f, -4f));
                if (go == null) break;
                yield return new WaitForSeconds(0.6f);
                Container c = go.GetComponent<Container>();
                var items = c != null ? c.GetInventory().GetAllItems() : new List<ItemDrop.ItemData>();
                chests++;
                bool coins = false, bad = false;
                foreach (var it in items)
                {
                    string n = it.m_dropPrefab != null ? it.m_dropPrefab.name : it.m_shared.m_name;
                    seen.Add(n);
                    if (n == "Coins") coins = true;
                    if (removed.Contains(n)) bad = true;
                }
                if (coins) withCoins++;
                if (bad) withRemoved++;
                AuKill(go);
            }
            bool ok = chests == 5 && withCoins == 5 && withRemoved == 0;
            AuCk(lines, "P-089", ok ? "PASS" : "FAIL", "黒い森の宝箱の中身（お金が入り、外した品が無い）", $"開けた {chests} 箱・お金あり {withCoins}・外したはずの品あり {withRemoved}・出た品 {string.Join(",", seen.ToArray())}");
        }

        private IEnumerator AuditSfx(Vector3 pPos, List<string> lines)
        {
            var cands = new List<GameObject>();
            foreach (GameObject pf in ZNetScene.instance.m_prefabs)
            {
                if (pf == null || pf.GetComponent<ZSFX>() == null) continue;
                AudioSource src = pf.GetComponent<AudioSource>();
                if (src == null || src.outputAudioMixerGroup != null) continue;
                cands.Add(pf);
                if (cands.Count >= 12) break;
            }
            int routed = 0; var names = new List<string>(); var miss = new List<string>();
            foreach (GameObject pf in cands)
            {
                GameObject go = UnityEngine.Object.Instantiate(pf, pPos + Vector3.up * 3f, Quaternion.identity);
                yield return null; yield return null;
                AudioSource src = go != null ? go.GetComponent<AudioSource>() : null;
                if (src != null && src.outputAudioMixerGroup != null) routed++; else miss.Add(pf.name);
                names.Add(pf.name);
                if (go != null) UnityEngine.Object.Destroy(go);
            }
            AuCk(lines, "P-120", "INFO", "ミキサーの無い mod の効果音（上の prefab だけ）を起こすとミキサーが付く",
                 $"候補 {cands.Count}・付いた {routed}・付かない {string.Join(",", miss.ToArray())}");

            // 4回目: P-120 の対象は「mod 自前のミキサー（MasterMixer/SFX_LARGE など）に繋がった ZSFX」。prefab の子にあるので、その音の部品だけを写して起こす
            UnityEngine.Audio.AudioMixer game = AudioMan.instance != null ? AudioMan.instance.m_masterMixer : null;
            var modSfx = new List<ZSFX>();
            var seenN = new HashSet<string>();
            foreach (GameObject pf in ZNetScene.instance.m_prefabs)
            {
                if (pf == null || modSfx.Count >= 8) continue;
                foreach (ZSFX z in pf.GetComponentsInChildren<ZSFX>(true))
                {
                    AudioSource a = z != null ? z.GetComponent<AudioSource>() : null;
                    var g = a != null ? a.outputAudioMixerGroup : null;
                    if (g == null || g.audioMixer == null || g.audioMixer == game || g.name.IndexOf("music", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    if (!seenN.Add(z.gameObject.name)) continue;
                    modSfx.Add(z);
                    if (modSfx.Count >= 8) break;
                }
            }
            int ok2 = 0; var rows = new List<string>();
            foreach (ZSFX z in modSfx)
            {
                AudioSource a0 = z.GetComponent<AudioSource>();
                string from = $"{a0.outputAudioMixerGroup.audioMixer.name}/{a0.outputAudioMixerGroup.name}";
                GameObject go = UnityEngine.Object.Instantiate(z.gameObject, pPos + Vector3.up * 3f, Quaternion.identity);
                yield return null;
                AudioSource a1 = go != null ? go.GetComponent<AudioSource>() : null;
                var g1 = a1 != null ? a1.outputAudioMixerGroup : null;
                bool toGame = g1 != null && g1.audioMixer == game;
                if (toGame) ok2++;
                rows.Add($"{z.gameObject.name}: {from} → {(g1 != null ? (g1.audioMixer != null ? g1.audioMixer.name : "?") + "/" + g1.name : "なし")}");
                if (go != null) UnityEngine.Object.Destroy(go);
            }
            AuCk(lines, "P-120", modSfx.Count > 0 && ok2 == modSfx.Count ? "PASS" : (modSfx.Count == 0 ? "INFO" : "FAIL"), "mod 自前のミキサーに繋がった効果音を起こすと、ゲームの効果音（Sfx）へ繋ぎ直る（音量の設定が効く）",
                 $"ゲームのミキサー {(game != null ? game.name : "なし")}・試した {modSfx.Count}・繋ぎ直った {ok2}・{string.Join(" / ", rows.ToArray())}");
        }

        private static void AuditPlains(List<string> lines)
        {
            var orig = AccessTools.Field(AccessTools.TypeByName("Everheim.PlainsApply"), "_origHp")?.GetValue(null) as Dictionary<string, float>;
            var bad = new List<string>();
            Dictionary<string, float> hp = BossHealthConfig.Parse(PlainsConfig.HealthTable(), bad);
            int n = 0, ok = 0; var fails = new List<string>(); var shown = new List<string>();
            foreach (var kv in hp)
            {
                GameObject go = ZNetScene.instance.GetPrefab(kv.Key);
                Character ch = go != null ? go.GetComponent<Character>() : null;
                if (ch == null || orig == null || !orig.TryGetValue(kv.Key, out float o)) continue;
                n++;
                float want = o * kv.Value;
                if (Mathf.Abs(ch.m_health - want) < 0.5f) ok++; else if (fails.Count < 8) fails.Add($"{kv.Key}:{ch.m_health}≠{want}");
                if (shown.Count < 4) shown.Add($"{kv.Key} {o}→{ch.m_health}");
            }
            AuCk(lines, "P-042", n > 0 && ok == n ? "PASS" : "FAIL", "平地の敵の体力（表の倍率どおり）", $"表 {hp.Count} 体・元の値の控えあり {n}・合う {ok} 例 {string.Join(" / ", shown.ToArray())} {string.Join(",", fails.ToArray())}（元の値の控え={(orig != null ? orig.Count.ToString() : "無い")}）");
        }

        private static void AuditMudpile(List<string> lines)
        {
            var parts = new List<string>();
            foreach (GameObject go in ZNetScene.instance.m_prefabs.Where(x => x != null && x.name.IndexOf("mudpile", StringComparison.OrdinalIgnoreCase) >= 0))
            foreach (Component comp in go.GetComponentsInChildren<Component>(true))
            {
                if (comp == null) continue;
                foreach (FieldInfo f in comp.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (f.FieldType != typeof(DropTable)) continue;
                    DropTable dt = f.GetValue(comp) as DropTable;
                    if (dt == null || dt.m_drops == null) continue;
                    foreach (DropTable.DropData dd in dt.m_drops)
                        if (dd.m_item != null) parts.Add($"{go.name}/{comp.GetType().Name}.{f.Name}:{dd.m_item.name} {dd.m_stackMin}-{dd.m_stackMax}（表 {dt.m_dropMin}-{dt.m_dropMax}・確率 {dt.m_dropChance}）");
                }
            }
            AuCk(lines, "P-018", "INFO", "沈んだ墓の泥山の落とし物の表（狙い: 鉄くずが元の2倍）", string.Join(" / ", parts.ToArray()));

            // 2026-11-22 4回目: 表（prefab）は 1-1 のまま。2倍は「壊した瞬間」（MineRock.RPC_Hit・MineRock5.DamageArea の差し込み）に
            //   TreasureFloor.Raise が表を一時的に書き換えて効く。同じ関数を本物の表で回し、落とす数を前（そのまま）→後（Raise の中）で比べる。
            foreach (var t in new[] { ("mudpile_old", "IronScrap", 2f), ("mudpile_frac", "IronScrap", 2f), ("mudpile2_frac", "IronScrap", 2f), ("giant_brain_frac", "Softtissue", 4f) })
            {
                try
                {
                    GameObject go = ZNetScene.instance.GetPrefab(t.Item1);
                    DropTable dt = go?.GetComponent<MineRock>()?.m_dropItems ?? go?.GetComponent<MineRock5>()?.m_dropItems;
                    if (dt == null) { AuCk(lines, "P-018", "INFO", t.Item1, "prefab か落とし物の表が無い"); continue; }
                    // 11-22 夕: 300 回だと mudpile_frac（確率 0.3）の比が約12%揺れ、±15% の判定が揺れで FAIL を出した（×1.69）。3000 回で揺れ約4%
                    const int N = 3000;
                    // 揺れに左右されない判定: 壊す瞬間の表（Raise の中）で、対象の品の山の数が狙いの倍・表の確率は同じ
                    string Snap()
                    {
                        DropTable.DropData d = dt.m_drops.FirstOrDefault(x => x.m_item != null && x.m_item.name == t.Item2);
                        return d.m_item == null ? "無" : $"{d.m_stackMin}-{d.m_stackMax}・確率 {dt.m_dropChance:0.###}・表 {dt.m_dropMin}-{dt.m_dropMax}";
                    }
                    DropTable.DropData d0 = dt.m_drops.FirstOrDefault(x => x.m_item != null && x.m_item.name == t.Item2);
                    string s0 = Snap(); float c0 = dt.m_dropChance;
                    TreasureFloor.State rs = TreasureFloor.RaiseForMineRock(dt, t.Item1 + "(Clone)");
                    string s1; bool tblOk;
                    try
                    {
                        DropTable.DropData d1 = dt.m_drops.FirstOrDefault(x => x.m_item != null && x.m_item.name == t.Item2);
                        s1 = Snap();
                        tblOk = d0.m_item != null && d1.m_item != null
                                && d1.m_stackMin == Mathf.RoundToInt(d0.m_stackMin * t.Item3) && d1.m_stackMax == Mathf.RoundToInt(d0.m_stackMax * t.Item3)
                                && Mathf.Abs(dt.m_dropChance - c0) < 0.0001f;
                    }
                    finally { TreasureFloor.Restore(rs); }
                    string s2 = Snap();
                    AuCk(lines, "P-018", tblOk && s2 == s0 ? "PASS" : "FAIL", $"{t.Item1} を壊す瞬間の表の {t.Item2}（狙い 山の数 ×{t.Item3}・確率は同じ）",
                         $"前 {s0} → 壊す瞬間 {s1} → 戻した後 {s2}");
                    float Count(bool raise)
                    {
                        int n = 0;
                        TreasureFloor.State st = raise ? TreasureFloor.RaiseForMineRock(dt, t.Item1 + "(Clone)") : null;   // 壊す処理の差し込みと同じ入口
                        try { for (int i = 0; i < N; i++) n += dt.GetDropList().Count(g => g != null && g.name == t.Item2); }
                        finally { TreasureFloor.Restore(st); }
                        return n / (float)N;
                    }
                    float before = Count(false), after = Count(true), again = Count(false);
                    float ratio = before > 0f ? after / before : 0f;
                    bool ok = before > 0f && Mathf.Abs(ratio - t.Item3) <= t.Item3 * 0.15f && Mathf.Abs(again - before) <= before * 0.15f;
                    AuCk(lines, "P-018", ok ? "PASS" : "FAIL", $"{t.Item1} を壊したときの {t.Item2}（狙い ×{t.Item3}）",
                         $"1回あたり {before:0.00} → {after:0.00}（×{ratio:0.00}）・戻した後 {again:0.00}（{N} 回ずつ・壊す処理の差し込みと同じ TreasureFloor.RaiseForMineRock）");
                }
                catch (Exception e) { AuCk(lines, "P-018", "FAIL", t.Item1, "失敗: " + (e.InnerException ?? e).Message); }
            }
        }

        /// <summary>P-018 の 46_CreatureDrops（ゴブリンのシャーマンがトーテムを 50%）。本物を湧かせて、死んだときの落とし物の抽選を回す。</summary>
        private IEnumerator AuditCreatureDrops(Vector3 pPos, List<string> lines)
        {
            GameObject go = AuSpawn("GoblinShaman", pPos + new Vector3(8f, 0f, 0f));
            yield return new WaitForSeconds(0.5f);
            Character c = go != null ? go.GetComponent<Character>() : null;
            CharacterDrop cd = go != null ? go.GetComponent<CharacterDrop>() : null;
            if (cd == null || c == null) { AuCk(lines, "P-018", "INFO", "シャーマンのトーテム", "湧かせられない・落とし物の部品が無い"); AuKill(go); yield break; }
            const int N = 400;
            int hit = 0;
            string err = "";
            try
            {
                for (int i = 0; i < N; i++)
                    if (cd.GenerateDropList().Any(kv => kv.Key != null && kv.Key.name == "GoblinTotem")) hit++;
            }
            catch (Exception e) { err = " 失敗: " + (e.InnerException ?? e).Message; }
            float rate = hit / (float)N;
            AuCk(lines, "P-018", rate >= 0.42f && rate <= 0.58f ? "PASS" : "FAIL", "ゴブリンのシャーマンが死んだときトーテムを落とす割合（狙い 50%）",
                 $"{hit}/{N}（{rate * 100f:0}%）・星 {c.GetLevel() - 1}{err}");
            AuKill(go);
        }

        private void AuditParts(Player p, List<string> lines)
        {
            // 自作の動き
            try
            {
                PlayerMotion.EnsureLoaded();
                string[] want = { "kabutowari", "backstep", "taunt" };
                var has = want.Select(w => w + "=" + PlayerMotion.Has(w)).ToArray();
                AuCk(lines, "P-073", want.All(PlayerMotion.Has) ? "PART" : "FAIL", "自作の動きを読めている", string.Join(" ", has));
            }
            catch (Exception e) { AuCk(lines, "P-073", "FAIL", "自作の動き", e.Message); }
            // 矢除けの指輪
            try
            {
                GameObject ring = ObjectDB.instance.GetItemPrefab(AccessoryRing.PrefabName);
                bool recipe = ObjectDB.instance.m_recipes.Any(r => r != null && r.m_item != null && r.m_item.name == AccessoryRing.PrefabName && r.m_enabled);
                string ja = Localization.instance.Localize(AccessoryRing.NameToken);
                AuCk(lines, "P-077", ring != null && recipe && !ja.StartsWith("[") ? "PART" : "FAIL", "矢除けの指輪が作れる品として在る", $"品={ring != null} レシピ={recipe} 名前={ja}");
            }
            catch (Exception e) { AuCk(lines, "P-077", "FAIL", "矢除けの指輪", e.Message); }
            // 墓標の中の山をまとめる
            try
            {
                ItemDrop.ItemData w0 = AuItem("Wood", 1);
                int max = w0.m_shared.m_maxStackSize;
                int each = Mathf.Max(1, max * 6 / 10);
                var list = new List<ItemDrop.ItemData> { AuItem("Wood", each), AuItem("Wood", each), AuItem("Wood", each) };
                int merged = DeathDrops.MergeStacks(list);
                int total = list.Sum(i => i.m_stack);
                bool ok = total == each * 3 && list.Count == (each * 3 + max - 1) / max;
                AuCk(lines, "P-117", ok ? "PART" : "FAIL", "墓標の中の同じ品の山をまとめる（関数に木を通した）", $"木 {each}×3（上限 {max}）→ 山 {list.Count} 個 [{string.Join(",", list.Select(i => i.m_stack.ToString()).ToArray())}]・まとめた {merged}");
            }
            catch (Exception e) { AuCk(lines, "P-117", "FAIL", "墓標のまとめ", e.Message); }
            // 船の取り壊しで素材が持ち物へ
            try
            {
                GameObject pf = ZNetScene.instance.GetPrefab("Raft");
                Piece piece = pf != null ? pf.GetComponent<Piece>() : null;
                int before = p.GetInventory().CountItems("$item_wood");
                if (piece != null) ShipRemove.GiveResources(p, piece);
                int after = p.GetInventory().CountItems("$item_wood");
                AuCk(lines, "P-175", after > before ? "PART" : "FAIL", "船の取り壊しの素材を持ち物へ（関数に筏を通した）", $"木 {before}→{after}・設定={ShipRemoveConfig.IsOn()}");
                TakeBackGear(p);
            }
            catch (Exception e) { AuCk(lines, "P-175", "FAIL", "船", e.Message); }
        }

        private static void AuditKeys(List<string> lines)
        {
            var bar = Enumerable.Range(0, 3).Select(i => ActiveBar.KeyOf(i).ToString()).ToArray();
            AuCk(lines, "P-086", "INFO", "アクティブの枠のキー（狙い Z X C）", string.Join(" ", bar) + "・回避の枠 " + ActiveBar.KeyLabel(ActiveBar.DodgeSlot));
            MethodInfo bound = AccessTools.Method(typeof(ZInput), "GetBoundKeyString");
            if (bound != null && ZInput.instance != null)
            {
                var names = new[] { "Sit", "AutoRun", "Dodge", "ToggleWalk", "SecondaryAttack" };
                var got = names.Select(n => { try { return n + "=" + AuInvoke(bound, ZInput.instance, n); } catch { return n + "=?"; } }).ToArray();
                // 2026-11-22 3回目: GetBoundKeyString は保存値（PlayerPrefs の kbmBinding_*）と違う値を返した（AutoRun=Caps Lock・保存値は q）。
                //   キーの割り当ての実物（ButtonDef の今のパス）も並べ、判定はそちらで見る。
                var path = new[] { "Sit", "AutoRun", "ToggleWalk", "AltDodge" }.Select(n => { try { var d = ZInput.instance.GetButtonDef(n); return n + "=" + (d == null ? "無い" : (d.GetActionPath(true) ?? "")); } catch (Exception e) { return n + "=?" + e.Message; } }).ToArray();
                AuCk(lines, "P-086", "INFO", "バニラのキー（狙い 座る=U・保存値が先）", "表示: " + string.Join(" ", got) + " ／ 割り当て: " + string.Join(" ", path));
            }
            var cfg = Plugin.Cfg;
            if (cfg != null)
            {
                var es = cfg.Keys.Where(k => k.Section == "120_EquipmentSets" || k.Section.EndsWith("_EquipmentSets") || k.Section.EndsWith("_KeyBind")).Select(k => k.Section + "." + k.Key + "=" + cfg[k].BoxedValue).Take(20).ToArray();
                AuCk(lines, "P-083", "INFO", "装備セットとキー設定の値", string.Join(" ", es));
            }
        }

        private IEnumerator AuditInventoryUi(Player p, List<string> lines)
        {
            string err = "";
            try { InventoryGui.instance.Show(null, 1); } catch (Exception e) { err += " Show:" + e.Message; }
            yield return new WaitForSeconds(1.2f);
            int recipes = -1, ours = 0; var oursNames = new List<string>();
            try
            {
                var list = AccessTools.Field(typeof(InventoryGui), "m_availableRecipes")?.GetValue(InventoryGui.instance) as IList;
                recipes = list != null ? list.Count : -2;
                foreach (Transform t in InventoryGui.instance.GetComponentsInChildren<Transform>(true))
                    if (t.name.IndexOf("everheim", StringComparison.OrdinalIgnoreCase) >= 0 || t.name.StartsWith("Ev", StringComparison.Ordinal) || t.name.StartsWith("ev_", StringComparison.Ordinal))
                    { ours++; if (oursNames.Count < 16) oursNames.Add(t.name); }
            }
            catch (Exception e) { err += " " + e.Message; }
            bool vis = InventoryGui.IsVisible();
            try { InventoryGui.instance.Hide(); } catch { }
            yield return new WaitForSeconds(0.3f);
            AuCk(lines, "P-143", vis && recipes > 0 ? "PASS" : "FAIL", "持ち物の画面を開くと作成の一覧が出る", $"開いた={vis} 作成の一覧 {recipes} 件{err}");
            AuCk(lines, "P-112", "INFO", "持ち物の画面の Everheim の部品", $"{ours} 個 {string.Join(",", oursNames.ToArray())}");
        }

        private IEnumerator AuditBackstep(Player p, Vector3 pPos, List<string> lines)
        {
            SkillState st = SkillSystem.Of(p);
            if (st == null) { AuCk(lines, "P-160", "FAIL", "跳び退き", "スキルの状態が無い"); yield break; }
            string prev = st.Zxc[ActiveBar.DodgeSlot];
            int prevRank = st.RankOf(SkillCatalog.Backstep);
            st.Rank[SkillCatalog.Backstep] = 1;
            ActiveBar.Set(p, st, ActiveBar.DodgeSlot, SkillCatalog.Backstep);
            TakeBackGear(p);
            PutAt(p, pPos);
            Face(p, Vector3.right);
            yield return new WaitForSeconds(1.5f);
            p.AddStamina(9999f);
            Vector3 a = p.transform.position;
            float mx = 0f; string err = "";
            try { _dodge.Invoke(p, new object[] { Vector3.right }); } catch (Exception e) { err = (e.InnerException ?? e).Message; }
            float t0 = Time.time; Vector3 last = a;
            while (Time.time - t0 < 1.6f) { mx = Mathf.Max(mx, Flat(p.transform.position - a)); last = p.transform.position; yield return null; }
            float back = Vector3.Dot(last - a, Vector3.left);
            AuCk(lines, "P-160", mx > 2.5f && back > 2f ? "PASS" : "FAIL", "回避の枠に跳び退きを載せて回避を出すと真後ろへ跳ぶ", $"動いた最大 {SkillRecorder.N(mx)}m・後ろへ {SkillRecorder.N(back)}m（狙い 約3.4m）{err}");
            if (prevRank > 0) st.Rank[SkillCatalog.Backstep] = prevRank; else st.Rank.Remove(SkillCatalog.Backstep);
            ActiveBar.Set(p, st, ActiveBar.DodgeSlot, prev);
            yield return new WaitForSeconds(0.5f);
        }

        private void AuditRecipeReveal(Player p, List<string> lines)
        {
            AccessTools.Method(typeof(RecipeReveal), "Build").Invoke(null, null);
            var keys = AccessTools.Field(typeof(RecipeReveal), "_keys").GetValue(null) as Dictionary<Recipe, List<string>>;
            var mats = AccessTools.FieldRefAccess<Player, HashSet<string>>("m_knownMaterial")(p);
            var known = AccessTools.FieldRefAccess<Player, HashSet<string>>("m_knownRecipes")(p);
            // 2026-11-22 3回目: 前は「その台を知っている」レシピだけを選び、捨てワールドでは台を1つも知らないので候補が0だった。
            //   いまは作業台（段1）のレシピを1つ選び、作業台を知っている状態にして、鍵の材料と「鍵でない材料」を忘れさせてから
            //   ①そのまま一覧を作り直す（覚えない＝バニラも Everheim も出さない）②鍵の材料を1つだけ知る（覚える＝Everheim が出した）を比べる。
            var stations = AccessTools.FieldRefAccess<Player, Dictionary<string, int>>("m_knownStations")(p);
            Recipe pick = null; List<string> pkeys = null; string other = null;
            foreach (var kv in keys)
            {
                Recipe r = kv.Key;
                if (r == null || !r.m_enabled || r.m_item == null || kv.Value.Count == 0 || r.m_resources == null) continue;
                if (r.m_craftingStation == null || r.m_craftingStation.m_name != "$piece_workbench" || r.m_minStationLevel > 1) continue;
                if (!string.IsNullOrEmpty(r.m_item.m_itemData.m_shared.m_dlc)) continue;
                string o = r.m_resources.Where(q => q != null && q.m_resItem != null && q.m_amount > 0)
                    .Select(q => q.m_resItem.m_itemData.m_shared.m_name).FirstOrDefault(n => !kv.Value.Contains(n));
                if (o == null) continue;   // 鍵でない材料が無いと、バニラ（全部の材料を知ったら覚える）と見分けられない
                pick = r; pkeys = kv.Value; other = o; break;
            }
            if (pick == null) { AuCk(lines, "P-096", "INFO", "その地域の素材1つでレシピを出す", $"試せるレシピが無い（鍵の表 {keys?.Count}）"); return; }
            string name = pick.m_item.m_itemData.m_shared.m_name;
            MethodInfo upd = AccessTools.Method(typeof(Player), "UpdateKnownRecipesList");
            stations["$piece_workbench"] = Mathf.Max(1, stations.TryGetValue("$piece_workbench", out int lv) ? lv : 0);
            foreach (string k in pkeys) mats.Remove(k);
            mats.Remove(other);
            known.Remove(name);
            upd.Invoke(p, null);
            bool before = known.Contains(name);
            mats.Add(pkeys[0]);
            upd.Invoke(p, null);
            bool after = known.Contains(name);
            AuCk(lines, "P-096", !before && after ? "PASS" : "FAIL", "その地域の素材を1つ知るとレシピが出る",
                 $"{pick.m_item.name}（{Localization.instance.Localize(name)}）鍵の材料 {Localization.instance.Localize(pkeys[0])}・知らないままの材料 {Localization.instance.Localize(other)}: 覚えた {before}→{after}（狙い False→True）");
        }

        private IEnumerator AuditDeathDrops(Player p, Vector3 pPos, List<string> lines)
        {
            TakeBackGear(p);
            yield return new WaitForSeconds(0.3f);
            Inventory inv = p.GetInventory();
            // 2026-11-22 3回目: 前は ①AddItem が品を複製して入れるのに、手元の元の品へ EquipItem していた（兜を着ていなかった）
            //   ②前の試しの残り（木・青銅の防具2組）が混ざっていた。いまは持ち物を空にし、入った実物を拾い直して着せ、死ぬ前の中身も出す。
            inv.RemoveAll();
            yield return new WaitForSeconds(0.2f);
            // ホットバー（y=0）に木 10 と鉄 5・奥（y=2,3）に樹脂を3つの山・兜を着る
            inv.AddItem(AuItem("Wood", 10), new Vector2i(0, 0));
            inv.AddItem(AuItem("Iron", 5), new Vector2i(1, 0));
            int rs = Mathf.Max(1, AuItem("Resin", 1).m_shared.m_maxStackSize * 6 / 10);
            inv.AddItem(AuItem("Resin", rs), new Vector2i(1, 2));
            inv.AddItem(AuItem("Resin", rs), new Vector2i(2, 2));
            inv.AddItem(AuItem("Resin", rs), new Vector2i(3, 3));
            inv.AddItem(AuItem("HelmetBronze", 1), new Vector2i(4, 3));
            ItemDrop.ItemData helm = inv.GetAllItems().FirstOrDefault(i => i.m_dropPrefab != null && i.m_dropPrefab.name == "HelmetBronze");
            if (helm != null) p.EquipItem(helm, false);
            // 2回目（P-093）: ExtraSlots の弾の枠に矢 20 を置いて死ぬ。「死んでも弾の枠を残す」が効いていれば墓標に矢は入らない
            Vector2i ammoAt = new Vector2i(-1, -1);
            try
            {
                AuAmmoSlots(out List<Vector2i> ammoOpen);
                foreach (Vector2i v in ammoOpen)
                {
                    if (inv.GetItemAt(v.x, v.y) != null) continue;
                    if (!inv.AddItem(AuItem("ArrowWood", 20), v)) continue;
                    ItemDrop.ItemData at = inv.GetItemAt(v.x, v.y);
                    if (at != null && ExtraSlotsGuard.InSlot(at)) { ammoAt = v; break; }
                    if (at != null) inv.RemoveItem(at);
                }
            }
            catch (Exception e) { AuCk(lines, "P-093", "INFO", "弾の枠に矢を置く", "失敗: " + e.Message); }
            yield return new WaitForSeconds(0.3f);
            bool teleAll = ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey(GlobalKeys.TeleportAll);
            bool helmOn = helm != null && helm.m_equipped;
            AuCk(lines, "P-023", "INFO", "死ぬ前の持ち物", string.Join(" ", inv.GetAllItems().Select(i => $"{(i.m_dropPrefab != null ? i.m_dropPrefab.name : i.m_shared.m_name)}×{i.m_stack}@({i.m_gridPos.x},{i.m_gridPos.y}){(i.m_equipped ? "着" : "")}").ToArray()) + $"・世界の鍵 TeleportAll={teleAll}");
            _auSpBeforeDeath = AuSpKey(SkillSystem.Of(p));   // P-097: 生き返った後と比べる
            // 待ちが残っているので「死中に活」は出ない。死ぬ一撃
            p.SetGodMode(false);
            string err = "";
            try
            {
                HitData hit = new HitData();
                hit.m_damage.m_damage = p.GetMaxHealth() * 10f;
                hit.m_point = p.transform.position + Vector3.up;
                p.Damage(hit);
            }
            catch (Exception e) { err = e.Message; }
            yield return new WaitForSeconds(2.0f);
            TombStone ts = UnityEngine.Object.FindObjectsByType<TombStone>(FindObjectsSortMode.None).OrderBy(t => (t.transform.position - pPos).sqrMagnitude).FirstOrDefault();
            if (ts == null) { AuCk(lines, "P-023", "FAIL", "死亡時ドロップ", "墓標が見つからない（死んでいない？）" + err); yield break; }
            Container c = ts.GetComponent<Container>();
            var items = c != null ? c.GetInventory().GetAllItems() : new List<ItemDrop.ItemData>();
            int wood = items.Where(i => i.m_dropPrefab != null && i.m_dropPrefab.name == "Wood").Sum(i => i.m_stack);
            int iron = items.Where(i => i.m_dropPrefab != null && i.m_dropPrefab.name == "Iron").Sum(i => i.m_stack);
            var resin = items.Where(i => i.m_dropPrefab != null && i.m_dropPrefab.name == "Resin").ToList();
            bool helmIn = items.Any(i => i.m_dropPrefab != null && i.m_dropPrefab.name == "HelmetBronze");
            int resinMax = resin.Count > 0 ? resin[0].m_shared.m_maxStackSize : 0;
            int wantStacks = resinMax > 0 ? (rs * 3 + resinMax - 1) / resinMax : -1;
            int wantIron = teleAll ? 0 : 5;   // ポータル不可の物はホットバーでも落とす（世界の鍵 TeleportAll があればポータルを通れるので手元）
            AuCk(lines, "P-023", wood == 0 && iron == wantIron && !helmIn && resin.Sum(i => i.m_stack) == rs * 3 ? "PASS" : "FAIL", "死んだとき、墓標には奥の物だけ（ホットバーと着ている物は手元）",
                 $"兜を着ていた={helmOn}・墓標の中: 木 {wood}（狙い 0）鉄 {iron}（狙い {wantIron}）兜 {helmIn}（狙い False）樹脂 {resin.Sum(i => i.m_stack)}（狙い {rs * 3}）・品 {items.Count} 件 " +
                 string.Join(",", items.Select(i => (i.m_dropPrefab != null ? i.m_dropPrefab.name : "?") + "×" + i.m_stack).ToArray()) + err);
            AuCk(lines, "P-117", resin.Count == wantStacks ? "PASS" : "FAIL", "墓標の中の同じ品の山をまとめる（実際に死んだ）",
                 $"樹脂 {rs}×3（上限 {resinMax}）→ 墓標の山 {resin.Count} 個 [{string.Join(",", resin.Select(i => i.m_stack.ToString()).ToArray())}]（狙い {wantStacks} 個）");
            int arrowsInTomb = items.Where(i => i.m_dropPrefab != null && i.m_dropPrefab.name == "ArrowWood").Sum(i => i.m_stack);
            string esCfg = AuExtraSlotsKeep();
            if (ammoAt.x < 0) AuCk(lines, "P-093", "INFO", "死んでも弾の枠を残す", "弾の枠に矢を置けなかった・ExtraSlots の設定 " + esCfg);
            else AuCk(lines, "P-093", arrowsInTomb == 0 ? "PASS" : "FAIL", "死んでも ExtraSlots の弾の枠の矢は墓標へ行かない（実際に死んだ）",
                      $"弾の枠 ({ammoAt.x},{ammoAt.y}) に木の矢 20・墓標の中の矢 {arrowsInTomb}（狙い 0）・ExtraSlots の設定 {esCfg}");
            // 生き返る場所の画面（P-093・P-106 の死んだときの画面）。選ぶ画面は死んでから ShowDelay 秒（既定 10）後に出る。3回目は 4 秒で撮った
            AuStep(lines, "死んだ後の画面");
            float delay = RespawnChoiceConfig.ShowDelay != null ? RespawnChoiceConfig.ShowDelay.Value : 10f;
            yield return new WaitForSecondsRealtime(delay + 2f);
            yield return AuShot(lines, "P-093", "respawn_screen");
            AuCk(lines, "P-093", "INFO", "生き返る場所の画面", $"選ぶ途中 {RespawnChoice.Active}・選んだ {RespawnChoice.Pick}・窓 {UnifiedPopup.IsVisible()}・待ち {delay:0.#}秒");

            // P-097: 本当に生き返らせて、振った SP（能力値・技のランク・枠・覚えた技）が死ぬ前と同じかを見る（3回目は読み込み済みの体へ Load をかけて落ちた）
            string err2 = "";
            try { AccessTools.Method(typeof(RespawnChoice), "Choose").Invoke(null, new object[] { RespawnPick.Grave }); }
            catch (Exception e) { err2 = " 選べない: " + (e.InnerException ?? e).Message; }
            float t0 = Time.realtimeSinceStartup;
            Player np = null;
            while (Time.realtimeSinceStartup - t0 < 45f)
            {
                np = Player.m_localPlayer;
                if (np != null && np != p && !np.IsDead()) break;
                np = null;
                yield return new WaitForSecondsRealtime(0.5f);
            }
            if (np == null) { AuCk(lines, "P-097", "FAIL", "生き返った後の振った SP", "45 秒待っても生き返らない" + err2); yield break; }
            yield return new WaitForSecondsRealtime(2f);
            string spAfter = AuSpKey(SkillSystem.Of(np));
            float far = Flat(np.transform.position - RespawnChoice.DeathPos);
            AuCk(lines, "P-097", spAfter == _auSpBeforeDeath && !string.IsNullOrEmpty(_auSpBeforeDeath) ? "PASS" : "FAIL", "振った SP が、本当に死んで生き返った後も死ぬ前と同じ（Player.Load を通る生き返り）",
                 $"死ぬ前 {_auSpBeforeDeath} → 生き返った後 {spAfter}{err2}");
            AuCk(lines, "P-093", far >= 5f && far <= 80f ? "PASS" : "FAIL", "「最後に死んだ周辺」を選ぶと、死んだ場所の近くの陸で生き返る",
                 $"死んだ場所から {far:0.#}m（設定 {RespawnChoiceConfig.NearMin?.Value:0}〜{RespawnChoiceConfig.NearMax?.Value:0}m・探す上限 {RespawnChoiceConfig.SearchMax?.Value:0}m）");
        }

        private static string _auSpBeforeDeath;

        /// <summary>振った SP の指紋（死中に活の待ちなど、使うと動く値は入れない）。</summary>
        private static string AuSpKey(SkillState s)
        {
            if (s == null) return "状態なし";
            return $"能力 {string.Join(",", s.Attrs.Select(a => a.ToString()).ToArray())}・買った {string.Join(",", s.Bought.OrderBy(k => (int)k.Key).Select(k => (int)k.Key + "=" + k.Value).ToArray())}・レベルに {s.SpentOnLevels}"
                 + $"・ステップ {s.Step}/{s.SpentOnStep}・ラバ {s.Mule}/{s.SpentOnMule}・技 {string.Join(",", s.Learned.OrderBy(x => x).ToArray())}/{s.SpentOnTech}"
                 + $"・挑発 {s.Taunt}/{s.SpentOnTaunt}・死中に活 {s.LastStandHave}/{s.SpentOnLastStand}・ランク {string.Join(",", s.Rank.OrderBy(k => k.Key).Select(k => k.Key + "=" + k.Value).ToArray())}/{s.SpentOnRank}"
                 + $"・枠 {string.Join(",", s.Zxc.Select(z => z ?? "").ToArray())}・切ったパッシブ {string.Join(",", s.PassiveOff.OrderBy(x => x).ToArray())}";
        }

        private IEnumerator AuditLastStand(Player p, Vector3 pPos, List<string> lines)
        {
            SkillState st = SkillSystem.Of(p);
            if (st == null) { AuCk(lines, "P-081", "FAIL", "死中に活", "スキルの状態が無い"); yield break; }
            bool had = st.LastStandHave;
            st.LastStandHave = true;
            st.PassiveOff.Remove(PassiveIds.LastStand);
            p.m_customData.Remove(LastStand.CdKey);
            TakeBackGear(p);
            PutAt(p, pPos);
            yield return new WaitForSeconds(0.5f);
            p.SetGodMode(false);
            p.SetHealth(p.GetMaxHealth());
            yield return new WaitForSeconds(0.2f);
            float max = p.GetMaxHealth();
            string err = "";
            try
            {
                HitData hit = new HitData();
                hit.m_damage.m_damage = max * 10f;
                hit.m_point = p.transform.position + Vector3.up;
                hit.m_dir = Vector3.forward;
                p.Damage(hit);
            }
            catch (Exception e) { err = e.Message; }
            yield return new WaitForSeconds(1.0f);
            p = Player.m_localPlayer;
            bool dead = p == null || p.IsDead();
            float hp = p != null ? p.GetHealth() : -1f;
            bool se = p != null && p.GetSEMan().HaveStatusEffect(LastStand.SeActive.GetStableHashCode());
            AuCk(lines, "P-081", !dead && hp > 0f && hp <= 2f && se ? "PASS" : "FAIL", "体力満タンから死ぬ一撃を受けて体力1で耐える",
                 $"最大 {SkillRecorder.N(max)}・受けた後 {SkillRecorder.N(hp)}・死んだ={dead}・無敵の状態={se}（狙い 1・False・True）{err}");
            if (p != null && !dead)
            {
                p.SetGodMode(true);
                p.SetHealth(p.GetMaxHealth());
                st.LastStandHave = had;
            }
        }

        // ================================================================
        // 2回目（2026-11-22 午後）: 台帳 §4 の残り 46 件（段C・D・無）を段A・B へ上げる
        // ================================================================

        private static int _auInjLeft;
        private static bool _auNreOn;

        /// <summary>わざと落とす差し込み（1回目だけ投げる）。設定の結び直しの守り（P-145・P-147）を確かめる。</summary>
        private static void AuInjThrow()
        {
            if (_auInjLeft > 0) { _auInjLeft--; throw new InvalidOperationException("総点検でわざと落とした（1回目の結び）"); }
        }

        /// <summary>わざと落とす差し込み（CountItems）。作成の守り（P-144）を確かめる。</summary>
        private static void AuInjNre()
        {
            if (_auNreOn) throw new NullReferenceException("総点検でわざと落とした（CountItems）");
        }

        private static void AuStep(List<string> lines, string name)
            => Plugin.Log.LogInfo(SkillRecorder.Tag + "SKILLREC_AUDIT_STEP " + name + "（ここまでの行 " + lines.Count + "）");

        private static string AuShort(string s) => s == null ? "null" : (s.Length <= 70 ? s : s.Substring(0, 70) + "…");

        private static string AuN0(string s) => string.IsNullOrEmpty(s) ? "空" : s;

        /// <summary>描き終わった画面を png に撮る（UI も写る）。見たら文章にして消す。</summary>
        private static IEnumerator AuShot(List<string> lines, string p, string name)
        {
            yield return new WaitForEndOfFrame();
            string path = null;
            try
            {
                string dir = Path.Combine(SkillRecorder.Dir, "audit_shots");
                Directory.CreateDirectory(dir);
                path = Path.Combine(dir, name + ".png");
                if (File.Exists(path)) File.Delete(path);
                ScreenCapture.CaptureScreenshot(path);
            }
            catch (Exception e) { AuCk(lines, p, "INFO", "画面写真 " + name, "撮れない: " + e.Message); yield break; }
            yield return null;
            yield return null;
            yield return new WaitForSecondsRealtime(0.5f);
            AuCk(lines, p, "INFO", "画面写真 " + name, path + (File.Exists(path) ? "" : "（まだ書かれていない）"));
        }

        private static string AuExtraSlotsKeep()
        {
            var got = new List<string>();
            foreach (var info in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
            {
                if (info?.Instance == null || info.Metadata.GUID.IndexOf("ExtraSlots", StringComparison.OrdinalIgnoreCase) < 0) continue;
                foreach (var kv in info.Instance.Config)
                    if (kv.Key.Key.StartsWith("Keep items at", StringComparison.OrdinalIgnoreCase)) got.Add(kv.Key.Key + "=" + kv.Value.BoxedValue);
            }
            return got.Count == 0 ? "（見つからない）" : string.Join("・", got.ToArray());
        }

        private IEnumerator AuditRound2(Player p, Vector3 pPos, List<string> lines)
        {
            AuCk(lines, "ALL", "INFO", "2回目の前の片付け", AuClearHostiles(p.transform.position));
            AuStep(lines, "表外の固有効果");
            try { AuditOfftableWiring(lines); } catch (Exception e) { AuCk(lines, "P-039", "INFO", "表外の固有効果", "失敗: " + e.Message); }
            yield return AuditOfftableEquip(p, lines);

            AuStep(lines, "毒耐性");
            yield return AuditPoison(p, lines);

            AuStep(lines, "聖花の重み");
            try { AuditGuidanceWeight(lines); }
            catch (Exception e) { AuCk(lines, "P-059", "INFO", "聖花の重み", "失敗: " + (e.InnerException ?? e).Message); }
            finally { Guidance.TestGuided = null; }

            AuStep(lines, "キー");
            try { AuditKeys2(lines); } catch (Exception e) { AuCk(lines, "P-087", "INFO", "キー", "失敗: " + (e.InnerException ?? e).Message); }

            AuStep(lines, "静かな生き物");
            yield return AuditQuiet(pPos, lines);

            AuStep(lines, "二刀流の受け");
            try { AuditDualBlock(p, lines); } catch (Exception e) { AuCk(lines, "P-095", "INFO", "二刀流の受け", "失敗: " + (e.InnerException ?? e).Message); }

            AuStep(lines, "休息中だけ・ステップ");
            yield return AuditRestAndStep(p, pPos, lines);

            AuStep(lines, "箱の錠と補給");
            yield return AuditFeedLock(pPos, lines);

            AuStep(lines, "採掘");
            yield return AuditMining(p, pPos, lines);

            AuStep(lines, "泥山を本物の道で壊す");
            yield return AuditMudpileLive(p, pPos, lines);

            AuStep(lines, "作成の守り");
            yield return AuditCraftGuard(p, lines);

            AuStep(lines, "設定の結び直し");
            try { AuditBindRetry(lines); } catch (Exception e) { AuCk(lines, "P-145", "INFO", "設定の結び直し", "失敗: " + (e.InnerException ?? e).Message); }

            AuStep(lines, "画面");
            yield return AuditScreens(p, pPos, lines);

            AuStep(lines, "SP の読み込み");
            yield return AuditSkillLoad(p, lines);

            AuStep(lines, "仲間のワープ");
            yield return AuditFollowerWarp(p, pPos, lines);

            AuStep(lines, "キー設定の画面");
            yield return AuditKeySettings(lines);
            AuStep(lines, "2回目の終わり");
        }

        // ---------------- P-039 表外の13品 ----------------
        private static void AuditOfftableWiring(List<string> lines)
        {
            var want = new (string prefab, string atk, string eq)[]
            {
                ("CWS_Sword_7", "SE_Everheim_PaxRegisFrost", null),
                ("CWS_Sword_1", "SE_Everheim_MunifexMark", null),
                ("CWS_Dagger_4", "SE_Everheim_TiffanyMark", null),
                ("CWS_Axe_8", null, null),
                ("CWS_Mace_8", null, null),
                ("CWS_Bow_7", "SE_Everheim_HouyiMark", null),
                ("CWS_Atgeir_1", "SE_Everheim_YukiFrost", "SE_Everheim_YukiChill"),
                ("CWS_Sledge_11", null, null),
                ("CWS_TH_Axe_10", null, null),
                ("CWS_TH_Axe_7", null, null),
                ("CWS_Tower_Shield_4", null, null),
                ("SunBlock4000", null, "SE_Everheim_SvalinnCool"),
                ("shawfireproof", null, "SE_Everheim_AegisWeight"),
            };
            int n = 0, ok = 0; var bad = new List<string>(); var shown = new List<string>();
            foreach (var w in want)
            {
                GameObject go = ObjectDB.instance.GetItemPrefab(w.prefab);
                ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                if (d == null) { bad.Add(w.prefab + ":品が無い"); continue; }
                n++;
                var s = d.m_itemData.m_shared;
                string atk = s.m_attackStatusEffect != null ? s.m_attackStatusEffect.name : "-";
                string eq = s.m_equipStatusEffect != null ? s.m_equipStatusEffect.name : "-";
                bool mark = s.m_description != null && s.m_description.Contains("固有効果");
                bool good = mark && (w.atk == null || (atk == w.atk && s.m_attackStatusEffectChance >= 0.999f)) && (w.eq == null || eq == w.eq);
                if (good) ok++; else bad.Add($"{w.prefab}:当て={atk}({s.m_attackStatusEffectChance:0.##})・装備={eq}・説明={mark}");
                shown.Add($"{w.prefab}={Localization.instance.Localize(s.m_name)}");
            }
            AuCk(lines, "P-039", n == 13 && ok == 13 ? "PASS" : "FAIL", "表外の13品に固有効果（当てたとき・装備で付く効果と説明）が付いている（実物の品を読んだ）",
                 $"品 {n}/13・付いている {ok}・違う {string.Join(" / ", bad.ToArray())}・{string.Join(" ", shown.ToArray())}");
        }

        private IEnumerator AuditOfftableEquip(Player p, List<string> lines)
        {
            TakeBackGear(p);
            yield return new WaitForSeconds(0.2f);
            var parts = new List<string>(); int ok = 0, n = 0;
            foreach (var w in new (string prefab, string se)[] { ("SunBlock4000", "SE_Everheim_SvalinnCool"), ("shawfireproof", "SE_Everheim_AegisWeight"), ("CWS_Atgeir_1", "SE_Everheim_YukiChill") })
            {
                int hash = w.se.GetStableHashCode();
                HitData.DamageModifier fire0 = p.GetDamageModifiers(null).GetModifier(HitData.DamageType.Fire);
                bool se0 = p.GetSEMan().HaveStatusEffect(hash);
                ItemDrop.ItemData it = Give(p, w.prefab);
                if (it == null) { parts.Add(w.prefab + ":渡せない"); continue; }
                n++;
                p.EquipItem(it, false);
                yield return new WaitForSeconds(0.5f);
                bool se1 = p.GetSEMan().HaveStatusEffect(hash);
                HitData.DamageModifier fire1 = p.GetDamageModifiers(null).GetModifier(HitData.DamageType.Fire);
                float regen = -1f;
                if (p.GetSEMan().GetStatusEffect(hash) is SE_Stats sst) regen = sst.m_staminaRegenMultiplier;
                bool good = !se0 && se1 && (w.prefab != "SunBlock4000" || fire1 == HitData.DamageModifier.Resistant);
                if (good) ok++;
                parts.Add($"{w.prefab}: 効果 {se0}→{se1}・火 {fire0}→{fire1}・スタミナの戻り ×{regen:0.##}");
                p.UnequipItem(it, false);
                yield return new WaitForSeconds(0.3f);
            }
            TakeBackGear(p);
            AuCk(lines, "P-039", n > 0 && ok == n ? "PASS" : "FAIL", "装備で効く3品（スヴァリン・イージス・雪女の槍）を実際に持つと効果が付く（狙い 効果 False→True・スヴァリンは火 Normal→Resistant）",
                 string.Join(" / ", parts.ToArray()));
        }

        // ---------------- P-047 毒耐性 ----------------
        private IEnumerator AuditPoison(Player p, List<string> lines)
        {
            Skills.Skill sk = null; string err = "";
            try { sk = ResistSkill.Get(p.GetSkills(), PoisonResist.Skill.Id); } catch (Exception e) { err = e.Message; }
            if (sk == null) { AuCk(lines, "P-047", "INFO", "毒耐性", "スキルが無い " + err); yield break; }
            MethodInfo add = AccessTools.Method(typeof(Character), "AddPoisonDamage");
            FieldInfo left = AccessTools.Field(typeof(SE_Poison), "m_damageLeft");
            float keep = sk.m_level;
            var res = new List<string>(); var got = new Dictionary<float, float>();
            foreach (float lv in new[] { 0f, 50f, 100f })
            {
                p.GetSEMan().RemoveStatusEffect(SEMan.s_statusEffectPoison, true);
                yield return null;
                sk.m_level = lv;
                float g = -1f;
                try
                {
                    AuInvoke(add, p, 100f);
                    SE_Poison se = p.GetSEMan().GetStatusEffect(SEMan.s_statusEffectPoison) as SE_Poison;
                    g = se != null ? (float)left.GetValue(se) : -2f;
                }
                catch (Exception e) { err += " " + (e.InnerException ?? e).Message; }
                got[lv] = g;
                res.Add($"Lv{lv:0} → 残り {g:0.#}");
                p.GetSEMan().RemoveStatusEffect(SEMan.s_statusEffectPoison, true);
            }
            sk.m_level = keep;
            float epic = PoisonResist.EpicLootPoison(p);
            Func<float, float> want = lv => 100f * (1f - Mathf.Min(PoisonResist.Reduction(lv, ResistancesConfig.MaxNow, ResistancesConfig.LinearNow), Mathf.Max(0f, ResistancesConfig.CombinedNow - epic)));
            bool ok = got.All(kv => Mathf.Abs(kv.Value - want(kv.Key)) < 0.5f) && Mathf.Abs(got[100f] - 70f) < 0.5f;
            AuCk(lines, "P-047", ok ? "PASS" : "FAIL", "毒 100 を受けたときの毒の残り（毒耐性 Lv0・50・100。決裁は Lv100 で −30%・√）",
                 $"{string.Join("・", res.ToArray())}（狙い {want(0f):0.#}・{want(50f):0.#}・{want(100f):0.#}）・最大 {ResistancesConfig.MaxNow:0.##}・合計の上限 {ResistancesConfig.CombinedNow:0.##}・EpicLoot {epic:0.##}{err}");
        }

        // ---------------- P-059 聖花の重み ----------------
        private static void AuditGuidanceWeight(List<string> lines)
        {
            if (!Guidance.WeightPatched) { AuCk(lines, "P-059", "FAIL", "聖花の重み", "GetAvailableEffects への後置きが当たっていない"); return; }
            MethodInfo at = AccessTools.Method(typeof(GuidanceCheck), "WeightAt");
            GameObject pf = ObjectDB.instance.GetItemPrefab("Club");
            ItemDrop.ItemData item = pf.GetComponent<ItemDrop>().m_itemData.Clone();
            item.m_dropPrefab = pf;
            Func<string, float> w = r => (float)at.Invoke(null, new object[] { item, r });
            Guidance.TestGuided = new HashSet<int>();
            float m0 = w("Magic"), r0 = w("Rare"), e0 = w("Epic");
            Guidance.TestGuided = new HashSet<int> { 1 };
            float m1 = w("Magic"), r1 = w("Rare"), e1 = w("Epic");
            Guidance.TestGuided = null;
            float f = GuidanceConfig.Factor();
            bool ok = m0 > 0f && f < 1f && Mathf.Abs(m1 - m0 * f) < 0.01f && Mathf.Abs(r1 - r0) < 0.01f && Mathf.Abs(e1 - e0) < 0.01f;
            AuCk(lines, "P-059", ok ? "PASS" : "FAIL", "聖花の導き: ハルドールを導いた後は Magic の聖花だけ出にくい（EpicLoot の効果の候補づくりを通した）",
                 $"導く前 Magic {m0:0.##}・Rare {r0:0.##}・Epic {e0:0.##} → ハルドールを導いた後 Magic {m1:0.##}・Rare {r1:0.##}・Epic {e1:0.##}（狙い Magic ×{f:0.##}・ほかは同じ）・範囲 {GuidanceConfig.Scope()}");
        }

        // ---------------- P-083 装備セットのキー・P-087 奥義のキー ----------------
        private static void AuditKeys2(List<string> lines)
        {
            var sets = EquipmentSetsConfig.SetKeys;
            string vals = sets == null ? "無い" : string.Join(",", sets.Select(e => e == null ? "?" : e.Value).ToArray());
            bool none = sets != null && sets.All(e => e != null && string.Equals(e.Value, "None", StringComparison.OrdinalIgnoreCase));
            bool oldF = sets != null && sets.Any(e => e != null && (e.Value == "F1" || e.Value == "F2"));
            AuCk(lines, "P-083", none ? "PASS" : "FAIL", "装備セットのキー（F2〜F4 の決裁は 11-19 に作者「初期はなしでいいよ」へ置き換わった）",
                 $"SetKey1〜9 = {vals}（狙い 全部 None）・F1/F2 が残っている={oldF}");
            TechniqueKeys.Sync();
            object mm = AccessTools.Field(typeof(TechniqueKeys), "_mm").GetValue(null);
            object keen = AccessTools.Field(typeof(TechniqueKeys), "_keen").GetValue(null);
            string k0 = ActiveBar.KeyOf(0).ToString(), k1 = ActiveBar.KeyOf(1).ToString(), k2 = ActiveBar.KeyOf(2).ToString();
            string mmV = mm is BepInEx.Configuration.ConfigEntryBase a ? Convert.ToString(a.BoxedValue) : "無い";
            string keenV = keen is BepInEx.Configuration.ConfigEntryBase b ? Convert.ToString(b.BoxedValue) : "無い";
            string saV = TechniqueGatesConfig.SaKey != null ? TechniqueGatesConfig.SaKey.Value : "無い";
            bool ok = keen != null && keenV == k2 && mmV == k0 && saV == k1;
            AuCk(lines, "P-087", ok ? "PASS" : "FAIL", "Z・X・C の3つ目（奥義）のキーが KeenCombat の技のキーに書かれている（他の mod の設定の実物を読んだ）",
                 $"枠 {k0}/{k1}/{k2}・MM94 の特技 {mmV}・秘技 {saV}・KeenCombat の奥義 {keenV}");
        }

        // ---------------- P-084 木クモと蠅取りの音 ----------------
        private IEnumerator AuditQuiet(Vector3 pPos, List<string> lines)
        {
            var parts = new List<string>(); int n = 0, ok = 0;
            float im = QuietCreaturesConfig.IdleIntervalMult.Value, cm = QuietCreaturesConfig.IdleChanceMult.Value;
            foreach (string nm in new[] { "$enemy_treespider", "$enemy_jumpingspider" })
            {
                GameObject pf = ZNetScene.instance.m_prefabs.FirstOrDefault(x => x != null && x.GetComponent<Character>() != null && x.GetComponent<Character>().m_name == nm && x.GetComponent<BaseAI>() != null);
                if (pf == null) { parts.Add(nm + ": prefab が無い"); continue; }
                BaseAI pai = pf.GetComponent<BaseAI>();
                GameObject go = AuSpawn(pf.name, pPos + new Vector3(-8f, 0.5f, -6f - parts.Count * 3f));
                yield return new WaitForSeconds(0.6f);
                BaseAI ai = go != null ? go.GetComponent<BaseAI>() : null;
                if (ai == null) { parts.Add(pf.name + ": 湧かせない"); AuKill(go); continue; }
                n++;
                float ri = pai.m_idleSoundInterval > 0f ? ai.m_idleSoundInterval / pai.m_idleSoundInterval : -1f;
                float rc = pai.m_idleSoundChance > 0f ? ai.m_idleSoundChance / pai.m_idleSoundChance : -1f;
                // 5回目: 湧かせた本体の鳴き声・見つけたときの音が「音量を下げた写し」を指し、元の音の ×Volume になっているか（3回目は prefab の元の音を読んでいた）
                var vols = new List<string>();
                int volOk = 0, volN = 0;
                float vw = QuietCreaturesConfig.Volume.Value;
                Character cg = go.GetComponent<Character>();
                // 6回目: 被弾・死の音も（木クモの主な音 4 つは ZNetView を持ち、5回目の作りでは写されていなかった）
                foreach (EffectList el in new[] { ai.m_idleSound, ai.m_alertedEffects, cg != null ? cg.m_hitEffects : null, cg != null ? cg.m_deathEffects : null })
                {
                    if (el?.m_effectPrefabs == null) continue;
                    foreach (var ep in el.m_effectPrefabs)
                    {
                        if (ep == null || ep.m_prefab == null) continue;
                        ZSFX z = ep.m_prefab.GetComponentInChildren<ZSFX>(true);
                        if (z == null) continue;
                        GameObject orig = QuietCreatures.OriginalOf(ep.m_prefab);
                        ZSFX zo = orig != null ? orig.GetComponentInChildren<ZSFX>(true) : null;
                        float r = zo != null && zo.m_maxVol > 0f ? z.m_maxVol / zo.m_maxVol : -1f;
                        bool isNet = ep.m_prefab.GetComponentInChildren<ZNetView>(true) != null;
                        bool reg = !isNet || ZNetScene.instance.GetPrefab(ep.m_prefab.name) == ep.m_prefab;
                        volN++;
                        if (Mathf.Abs(r - vw) < 0.01f && reg) volOk++;
                        vols.Add($"{ep.m_prefab.name} 音量 {(zo != null ? zo.m_maxVol.ToString("0.##") : "写しでない")}→{z.m_maxVol:0.##}（×{r:0.##}）{(isNet ? (reg ? "・ネットの写しを登録済み" : "・ネットの写しが未登録") : "")}");
                    }
                }
                bool good = Mathf.Abs(ri - im) < 0.01f && Mathf.Abs(rc - cm) < 0.01f && volN > 0 && volOk == volN;
                if (good) ok++;
                parts.Add($"{pf.name}: 鳴き声の間隔 {pai.m_idleSoundInterval:0.#}→{ai.m_idleSoundInterval:0.#}（×{ri:0.##}）・確率 {pai.m_idleSoundChance:0.###}→{ai.m_idleSoundChance:0.###}（×{rc:0.##}）・{string.Join(",", vols.ToArray())}");
                AuKill(go);
            }
            AuCk(lines, "P-084", n == 2 && ok == 2 ? "PASS" : "FAIL", $"木クモと蠅取りを湧かせると鳴き声が減る（狙い 間隔 ×{im:0.##}・確率 ×{cm:0.##}・音量 ×{QuietCreaturesConfig.Volume.Value:0.##}）",
                 string.Join(" / ", parts.ToArray()));
        }

        // ---------------- P-095 二刀流の受け ----------------
        private void AuditDualBlock(Player p, List<string> lines)
        {
            var fr = AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_rightItem");
            var fl = AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_leftItem");
            ItemDrop.ItemData a = AuItem("KnifeCopper", 1), b = AuItem("KnifeFlint", 1);
            if (a == null || b == null) { AuCk(lines, "P-095", "INFO", "二刀流の受け", "ナイフが無い"); return; }
            float ba = a.GetBaseBlockPower(), bb = b.GetBaseBlockPower();
            ItemDrop.ItemData r0 = fr(p), l0 = fl(p);
            float pair = -1f, outside = -1f; bool isPair = false, ctx = false;
            try
            {
                fr(p) = a; fl(p) = b;
                isPair = DualWield.IsPair(p);
                outside = fl(p).GetBaseBlockPower(fl(p).m_quality);
                // 足し算は受けている間（BlockAttack の前置きが BeginBlock で文脈を立てた間）だけ効く。2回目はその外で読んでいた
                DualWieldStats.BeginBlock(p);
                ctx = DualWieldStats.BlockCtx != null;
                ItemDrop.ItemData blocker = fl(p);
                pair = blocker.GetBaseBlockPower(blocker.m_quality);
            }
            finally { DualWieldStats.EndBlock(); fr(p) = r0; fl(p) = l0; }
            bool ok = isPair && ctx && Mathf.Abs(pair - (ba + bb)) < 0.01f;
            AuCk(lines, "P-095", ok ? "PART" : "FAIL", "二刀流（ナイフ×ナイフ）の受けの値が両手の足し算（受けの文脈を立てて本物のナイフ2本を通した）",
                 $"銅のナイフ {ba:0.#}・火打石のナイフ {bb:0.#} → 受けの最中 {pair:0.#}（狙い {ba + bb:0.#}）・受けの外 {outside:0.#}・組の判定 {isPair}・受けの文脈 {ctx}・DualMastery={DmPatches.DmLoaded}");
        }

        // ---------------- P-078 休息中だけ・P-161 技の枠とステップ ----------------
        private IEnumerator AuditRestAndStep(Player p, Vector3 pPos, List<string> lines)
        {
            SkillState st = SkillSystem.Of(p);
            if (st == null) { AuCk(lines, "P-078", "INFO", "休息中だけ", "スキルの状態が無い"); yield break; }
            int slot = ActiveBar.DodgeSlot;
            string prev = st.Zxc[slot];
            int prevRank = st.RankOf(SkillCatalog.Backstep);
            bool prevStep = st.Step;
            st.Rank[SkillCatalog.Backstep] = 1;
            int rested = SEMan.s_statusEffectRested;
            p.GetSEMan().RemoveStatusEffect(rested, true);
            ActiveBar.Set(p, st, slot, null);
            yield return null;
            string s0 = st.Zxc[slot];
            SkillDropSlot.Apply(slot, SkillCatalog.Backstep, -1);
            string s1 = st.Zxc[slot];
            p.GetSEMan().AddStatusEffect(rested, true);
            yield return null;
            bool hasRest = p.GetSEMan().HaveStatusEffect(rested);
            SkillDropSlot.Apply(slot, SkillCatalog.Backstep, -1);
            string s2 = st.Zxc[slot];
            SkillDropSlot.Apply(slot, null, -1);
            string s3 = st.Zxc[slot];
            bool ok = s1 == s0 && s2 == SkillCatalog.Backstep && s3 != SkillCatalog.Backstep && hasRest;
            AuCk(lines, "P-078", ok ? "PASS" : "FAIL", "技の枠の付け外しは休息中だけ（休息なし→載らない・休息中→載る）",
                 $"休息の設定 {SkillLoadoutConfig.Rested()}・休息なしで載せる {AuN0(s0)}→{AuN0(s1)}（狙い 変わらない）・休息中に載せる→{AuN0(s2)}（狙い backstep）・外す→{AuN0(s3)}・休息のバフ {hasRest}");
            AuCk(lines, "P-161", s2 == SkillCatalog.Backstep && s3 != SkillCatalog.Backstep ? "PART" : "FAIL", "技の画面の枠へ落とす・右クリックで外す（ドラッグの後に呼ぶ SkillBar.Apply を通した）",
                 $"載せる→{AuN0(s2)}・外す→{AuN0(s3)}");

            // ステップ（P-161 ①）: ステップを覚えて回避の枠に載せ、斧を持つと Quickstep の判定がステップになる
            MethodInfo allow = AccessTools.Method(AccessTools.TypeByName("Quickstep.Quickstep"), "AllowQuickstep");
            TakeBackGear(p);
            ItemDrop.ItemData axe = Give(p, "AxeBronze");
            if (axe != null) p.EquipItem(axe, false);
            yield return new WaitForSeconds(0.3f);
            string r = "";
            bool learned = false, notLearned = true;
            if (allow == null) r = " Quickstep.AllowQuickstep が無い";
            else
            {
                try
                {
                    ParameterInfo[] ps = allow.GetParameters();
                    Func<bool> call = () =>
                    {
                        var args = new object[ps.Length];
                        for (int i = 0; i < ps.Length; i++)
                        {
                            Type t = ps[i].ParameterType.IsByRef ? ps[i].ParameterType.GetElementType() : ps[i].ParameterType;
                            args[i] = typeof(Player).IsAssignableFrom(t) ? p : (t.IsValueType ? Activator.CreateInstance(t) : null);
                        }
                        return (bool)allow.Invoke(allow.IsStatic ? null : null, args);
                    };
                    st.Step = true; ActiveBar.Set(p, st, slot, PassiveIds.Step);
                    learned = call();
                    st.Step = false; ActiveBar.Set(p, st, slot, null);
                    notLearned = call();
                }
                catch (Exception e) { r = " " + (e.InnerException ?? e).Message; }
            }
            // 実際に回避を押す（斧・ステップを覚えて回避の枠に載せた）
            st.Step = true; ActiveBar.Set(p, st, slot, PassiveIds.Step);
            PutAt(p, pPos);
            Face(p, Vector3.right);
            yield return new WaitForSeconds(1.0f);
            p.AddStamina(9999f);
            Vector3 a0 = p.transform.position; bool rolled = false; float mx = 0f; string err = "";
            MethodInfo inDodge = AccessTools.Method(typeof(Player), "InDodge");
            try { _dodge.Invoke(p, new object[] { Vector3.right }); } catch (Exception e) { err = " " + (e.InnerException ?? e).Message; }
            float t0 = Time.time;
            while (Time.time - t0 < 1.2f)
            {
                mx = Mathf.Max(mx, Flat(p.transform.position - a0));
                try { if (inDodge != null && (bool)inDodge.Invoke(p, null)) rolled = true; } catch { }
                yield return null;
            }
            AuCk(lines, "P-161", learned && !notLearned ? "PASS" : "FAIL", "ステップを覚えて回避の枠に載せ、斧を持つと回避がステップになる（Quickstep の判定に今の状態を通した）",
                 $"Quickstep の判定: 覚えた {learned}（狙い True）・覚えていない {notLearned}（狙い False）・回避を押した: バニラの回避の状態 {rolled}・動いた {mx:0.##}m{r}{err}");

            st.Step = prevStep;
            if (prevRank > 0) st.Rank[SkillCatalog.Backstep] = prevRank; else st.Rank.Remove(SkillCatalog.Backstep);
            ActiveBar.Set(p, st, slot, prev);
            TakeBackGear(p);
            yield return new WaitForSeconds(0.5f);
        }

        // ---------------- P-125 箱の錠と補給 ----------------
        private IEnumerator AuditFeedLock(Vector3 pPos, List<string> lines)
        {
            GameObject chest = AuSpawn("piece_chest_wood", pPos + new Vector3(3f, 0f, -3f));
            GameObject fire = AuSpawn("fire_pit", pPos + new Vector3(5f, 0f, -3f));
            yield return new WaitForSeconds(1.0f);
            Container box = chest != null ? chest.GetComponent<Container>() : null;
            Fireplace fp = fire != null ? fire.GetComponent<Fireplace>() : null;
            ZNetView fnv = fire != null ? fire.GetComponent<ZNetView>() : null;
            if (box == null || fp == null || fnv == null || !fnv.IsValid()) { AuCk(lines, "P-125", "INFO", "箱の錠", "箱か焚き火を出せない"); AuKill(chest); AuKill(fire); yield break; }
            ItemDrop.ItemData wood = AuItem("Wood", 10);
            box.GetInventory().AddItem(wood);
            fnv.GetZDO().Set(ZDOVars.s_fuel, 0f);
            string woodName = wood.m_shared.m_name;
            BoxLock.Toggle(box, woodName);
            bool locked = BoxLock.Locked(box, woodName);
            float wait = Mathf.Max(0.5f, Boxes.FeedInterval.Value) * 2f + 1.5f;
            yield return new WaitForSeconds(wait);
            int w1 = box.GetInventory().CountItems(woodName); float f1 = fnv.GetZDO().GetFloat(ZDOVars.s_fuel);
            BoxLock.Toggle(box, woodName);
            bool unlocked = !BoxLock.Locked(box, woodName);
            yield return new WaitForSeconds(wait);
            int w2 = box.GetInventory().CountItems(woodName); float f2 = fnv.GetZDO().GetFloat(ZDOVars.s_fuel);
            bool ok = locked && unlocked && w1 == 10 && f1 < 0.01f && w2 < 10 && f2 > 0.01f;
            AuCk(lines, "P-125", ok ? "PASS" : "FAIL", "箱の木に錠を付けると焚き火へ自動で入らない・外すと入る（実際に補給の時計を待った）",
                 $"錠あり {wait:0.#}秒: 箱の木 10→{w1}・焚き火の燃料 0→{f1:0.#}（狙い 10・0）／錠を外して {wait:0.#}秒: 箱の木 {w2}・燃料 {f2:0.#}（狙い 減る・増える）・錠 {locked}/{unlocked}・自動補給 {Boxes.FeedOn}・範囲 {Boxes.OutdoorRange:0.#}m");
            AuKill(chest); AuKill(fire);
        }

        // ---------------- P-132 採掘 ----------------
        private static string AuPatchOwners(MethodBase m)
        {
            if (m == null) return "関数が無い";
            Patches info = Harmony.GetPatchInfo(m);
            if (info == null) return "差し込みなし";
            string F(IEnumerable<Patch> ps) => string.Join(",", ps.Select(x => $"{x.owner}:{x.PatchMethod?.DeclaringType?.Name}:{x.priority}").ToArray());
            return $"前置き[{F(info.Prefixes)}] 後置き[{F(info.Postfixes)}] 書き換え[{F(info.Transpilers)}] 最後[{F(info.Finalizers)}]";
        }

        private static float AuAreaHp(MineRock5 rock, int idx) { MiningFun.AreaCollider(rock, idx, out float h); return h; }

        private static readonly List<string> _auDa = new List<string>();

        // ---------------- P-018 泥山を本物の壊す道で（5回目） ----------------
        private static string _auTblItem, _auTblSnap;

        private static string AuTblSnap(DropTable dt, string item)
        {
            if (dt == null || dt.m_drops == null) return "表なし";
            DropTable.DropData d = dt.m_drops.FirstOrDefault(x => x.m_item != null && x.m_item.name == item);
            return d.m_item == null ? "品なし" : $"{d.m_stackMin}-{d.m_stackMax}・確率 {dt.m_dropChance:0.###}・表 {dt.m_dropMin}-{dt.m_dropMax}";
        }

        /// <summary>DamageArea の前置きの最後（宝の床・決めた量の差し込みの後）で、壊す最中の表を読む。</summary>
        private static void AuDaTbl(MineRock5 __instance)
        {
            if (_auTblItem != null && _auTblSnap == null) _auTblSnap = AuTblSnap(__instance.m_dropItems, _auTblItem);
        }

        private IEnumerator AuditMudpileLive(Player p, Vector3 pPos, List<string> lines)
        {
            MethodInfo daM = AccessTools.Method(typeof(MineRock5), "DamageArea");
            var hm = new HarmonyMethod(AccessTools.Method(typeof(SkillRecorderHost), nameof(AuDaTbl))) { priority = Priority.Last };
            foreach (var t in new[] { ("mudpile_frac", "IronScrap", 2f), ("mudpile2_frac", "IronScrap", 2f), ("giant_brain_frac", "Softtissue", 4f) })
            {
                Vector3 spot = pPos + new Vector3(6f, 0f, 6f);
                GameObject go = AuSpawn(t.Item1, spot);
                yield return new WaitForSeconds(0.6f);
                MineRock5 r = go != null ? go.GetComponent<MineRock5>() : null;
                if (r == null) { AuCk(lines, "P-018", "INFO", t.Item1, "出せない"); AuKill(go); continue; }
                string live = r.gameObject.name, pf = LivePrefabName.Of(r);
                DropTable dt = r.m_dropItems;
                string s0 = AuTblSnap(dt, t.Item2);
                // 前: 直す前の差し込みが渡していた名前（生きている物の gameObject.name）で、同じ関数を呼んだときの表
                TreasureFloor.State old = TreasureFloor.RaiseForMineRock(dt, live);
                string sOld = AuTblSnap(dt, t.Item2);
                TreasureFloor.Restore(old);
                // 後: 本物の壊す道（RPC → DamageArea）で、差し込みが当てた最中の表
                var inj = new Harmony("evar.everheim.audit.inject.tbl");
                _auTblItem = t.Item2; _auTblSnap = null;
                string err = "";
                try { inj.Patch(daM, prefix: hm); } catch (Exception e) { err = " 当てられない " + e.Message; }
                AuHitArea(r, p, 0, 99999f);
                yield return null; yield return null; yield return null;
                try { inj.UnpatchSelf(); } catch { }
                string sLive = _auTblSnap ?? "壊す道を通らなかった";
                _auTblItem = null;
                string s2 = AuTblSnap(dt, t.Item2);
                DropTable.DropData d0 = default;
                foreach (DropTable.DropData x in dt.m_drops) if (x.m_item != null && x.m_item.name == t.Item2) { d0 = x; break; }
                string want = d0.m_item != null ? $"{Mathf.RoundToInt(d0.m_stackMin * t.Item3)}-{Mathf.RoundToInt(d0.m_stackMax * t.Item3)}・確率 {dt.m_dropChance:0.###}・表 {dt.m_dropMin}-{dt.m_dropMax}" : "?";
                AuCk(lines, "P-018", sLive == want && s2 == s0 ? "PASS" : "FAIL", $"本物の壊す道（DamageArea）で、{t.Item1} の表の {t.Item2} が狙いの ×{t.Item3}（確率は同じ）",
                     $"ゲームの中の名前 {live} → 元の prefab {pf}・前 {s0}・直す前の名前で引いた表 {sOld}・壊す最中 {sLive}（狙い {want}）・戻った後 {s2}{err}");
                // 6回目: 割り切ると本体が自分で消える（巨人の脳）。消えた本体の位置を読んで落ちたので、湧かせた場所で片付ける
                Vector3 at = go != null ? go.transform.position : spot;
                foreach (ItemDrop d in UnityEngine.Object.FindObjectsByType<ItemDrop>(FindObjectsSortMode.None))
                    if (d != null && (d.transform.position - at).sqrMagnitude < 900f) AuKill(d.gameObject);
                if (go != null) AuKill(go);
                yield return new WaitForSeconds(0.3f);
            }
        }

        private static void AuDaPost(MineRock5 __instance, int __0, bool __result)
        {
            try
            {
                ZNetView nv = MiningFun.NView(__instance);
                MiningFun.AreaCollider(__instance, __0, out float hp);
                _auDa.Add($"塊 {__0}・結果 {__result}・後の体力 {hp:0.#}・持ち主 {(nv != null && nv.IsValid() && nv.IsOwner())}・種類 {MiningFun.KindOf(__instance)}・くじの確率 {MiningFunConfig.LootChance.Value:0.##}");
            }
            catch (Exception e) { _auDa.Add("落ちた " + e.Message); }
        }

        private static void AuHitArea(MineRock5 rock, Player p, int idx, float pick)
        {
            Collider col = MiningFun.AreaCollider(rock, idx, out float _);
            if (col == null) return;
            var hit = new HitData();
            hit.m_damage.m_pickaxe = pick;
            hit.m_toolTier = 10;
            hit.m_point = col.bounds.center;
            hit.m_dir = (col.bounds.center - p.transform.position).normalized;
            hit.m_hitCollider = col;
            hit.m_attacker = p.GetZDOID();
            rock.Damage(hit);
        }

        private IEnumerator AuditMining(Player p, Vector3 pPos, List<string> lines)
        {
            GameObject pf = ZNetScene.instance.m_prefabs.FirstOrDefault(x => x != null && x.GetComponent<MineRock5>() != null && MiningFun.KindOf(x.GetComponent<MineRock5>()) == MiningFun.Kind.Copper);
            if (pf == null) { AuCk(lines, "P-132", "INFO", "採掘", "銅の鉱脈の prefab が無い"); yield break; }
            // 光の時計（MiningFunGlow.Update）はプレイヤーが鉱脈の中心から 12m より離れると毎フレーム消す。2回目は 16m 先に出して光らなかった
            GameObject go = AuSpawn(pf.name, pPos + new Vector3(0f, 0f, 8f));
            yield return new WaitForSeconds(1.5f);
            MineRock5 rock = go != null ? go.GetComponent<MineRock5>() : null;
            IList areas = rock != null ? MiningFun.HitAreas.GetValue(rock) as IList : null;
            if (rock == null || areas == null || areas.Count < 4) { AuCk(lines, "P-132", "INFO", "採掘", $"{pf.name} の塊が足りない（{(areas != null ? areas.Count : -1)}）"); AuKill(go); yield break; }
            float mult = MiningFunConfig.WeakMultiplier.Value;
            // 11-22 夕（4回目）: 3回目は 8.9m でも光らず、くじも 0。差し込みの持ち主と、光・くじの入口の条件を1つずつ出す
            try
            {
                AuCk(lines, "P-132", "INFO", "採掘の差し込み（持ち主:型:優先度）",
                     "Damage " + AuPatchOwners(AccessTools.Method(typeof(MineRock5), "Damage")) + " ／ DamageArea " + AuPatchOwners(AccessTools.Method(typeof(MineRock5), "DamageArea"))
                     + " ／ RPC_Damage " + AuPatchOwners(AccessTools.Method(typeof(MineRock5), "RPC_Damage")));
                Collider col0 = MiningFun.AreaCollider(rock, 0, out float hp0);
                int idx0 = -9; string ie = "";
                try { idx0 = (int)MiningFun.GetAreaIndex.Invoke(rock, new object[] { col0 }); } catch (Exception e) { ie = " 番号で落ちた " + (e.InnerException ?? e).Message; }
                ZNetView nv0 = MiningFun.NView(rock);
                AuCk(lines, "P-132", "INFO", "採掘の入口の条件",
                     $"入 {MiningFunConfig.On()}・弱点 {MiningFunConfig.WeakSpotEnabled.Value}・くじ {MiningFunConfig.LootEnabled.Value}・手元のプレイヤー {Player.m_localPlayer == p}・種類 {MiningFun.KindOf(rock)}（{rock.gameObject.name}）"
                     + $"・塊0 当たり判定 {col0 != null} 体力 {hp0:0.#}・塊の番号 {idx0}{ie}・持ち主 {(nv0 != null && nv0.IsValid() && nv0.IsOwner())}・光の時計 {(UnityEngine.Object.FindObjectsByType<MiningFunGlow>(FindObjectsSortMode.None).Length)}");
            }
            catch (Exception e) { AuCk(lines, "P-132", "INFO", "採掘の入口の条件", "失敗: " + (e.InnerException ?? e).Message); }
            AuHitArea(rock, p, 0, 0.5f);
            bool remembered0 = MiningFun.Rock == rock;
            yield return null;
            bool remembered1 = MiningFun.Rock == rock;
            yield return null;
            AuCk(lines, "P-132", "INFO", "叩いた直後に鉱脈を覚えたか", $"同じフレーム {remembered0}・1フレーム後 {remembered1}・次の光まで {MiningFun.NextGlowAt - Time.time:0.##}秒・最後に叩いた {Time.time - MiningFun.LastHitAt:0.##}秒前");
            float t0 = Time.time;
            while (MiningFun.GlowIdx < 0 && Time.time - t0 < 8f) yield return null;
            int g = MiningFun.GlowIdx;
            float dO = -1f, dG = -1f; string weak;
            int o = -1;
            if (g >= 0) for (int i = 0; i < areas.Count; i++) if (i != g && AuAreaHp(rock, i) > 10f) { o = i; break; }
            if (g < 0) weak = $"光が灯らない（8秒待った・鉱脈まで {Vector3.Distance(p.transform.position, rock.transform.position):0.#}m・叩いた鉱脈を覚えた {MiningFun.Rock == rock}・弱点の入 {MiningFunConfig.WeakSpotEnabled.Value}）";
            else if (o < 0) weak = "比べる塊が無い";
            else
            {
                float h0 = AuAreaHp(rock, o);
                AuHitArea(rock, p, o, 2f);
                yield return null; yield return null;
                dO = h0 - AuAreaHp(rock, o);
                g = MiningFun.GlowIdx;   // 外しても光は残る
                float h1 = g >= 0 ? AuAreaHp(rock, g) : -1f;
                if (g >= 0) AuHitArea(rock, p, g, 2f);
                yield return null; yield return null;
                dG = g >= 0 ? h1 - AuAreaHp(rock, g) : -1f;
                weak = $"光った塊 {g}（体力 {h1:0.#}）・比べた塊 {o}（体力 {h0:0.#}）: つるはし 2 で 光っていない塊 −{dO:0.##}・光った塊 −{dG:0.##}（×{(dO > 0f ? dG / dO : 0f):0.##}）";
            }
            bool weakOk = dO > 0f && dG > 0f && Mathf.Abs(dG / dO - mult) <= mult * 0.15f;
            AuCk(lines, "P-132", weakOk ? "PASS" : "FAIL", $"銅の鉱脈を叩くと塊に光が灯り、そこへ当てると傷が ×{mult:0.##}（叩いて測った）", weak + $"・塊 {areas.Count}");

            // くじ: 確率を 1 にして塊を割り、表の品が割った数だけ出るかを見る（道が通っているかの確かめ。本当の確率は設定の値）
            float keepChance = MiningFunConfig.LootChance.Value;
            var names = new HashSet<string>(MiningFun.Table(MiningFunConfig.CopperLoot.Value).Select(kv => kv.Key));
            Vector3 c0 = go.transform.position;
            Func<int> countLoot = () => UnityEngine.Object.FindObjectsByType<ItemDrop>(FindObjectsSortMode.None).Count(d => d != null && names.Contains(Utils.GetPrefabName(d.gameObject)) && (d.transform.position - c0).sqrMagnitude < 900f);
            Func<int> deadAreas = () => { int n = 0; if (rock == null) return -1; for (int i = 0; i < areas.Count; i++) if (AuAreaHp(rock, i) <= 0f) n++; return n; };
            int before = countLoot(), broke = 0, dead0 = deadAreas();
            // DamageArea が本当に呼ばれているかを数える一時の差し込み（4回目の診断）
            MethodInfo daM = AccessTools.Method(typeof(MineRock5), "DamageArea");
            MethodInfo daPost = AccessTools.Method(typeof(SkillRecorderHost), nameof(AuDaPost));
            var daInj = new Harmony("evar.everheim.audit.inject.da");
            _auDa.Clear();
            try { daInj.Patch(daM, postfix: new HarmonyMethod(daPost)); } catch (Exception e) { _auDa.Add("当てられない " + e.Message); }
            MiningFunConfig.LootChance.Value = 1f;
            for (int i = 0; i < areas.Count && broke < 5; i++)
            {
                if (rock == null || AuAreaHp(rock, i) <= 0f) continue;
                AuHitArea(rock, p, i, 99999f);
                yield return null; yield return null;
                if (rock != null && AuAreaHp(rock, i) <= 0f) broke++;
            }
            int dead1 = deadAreas();
            try { daInj.UnpatchSelf(); } catch { }
            AuCk(lines, "P-132", "INFO", "割ったときに DamageArea が呼ばれたか", $"呼ばれた {_auDa.Count} 回: {string.Join(" / ", _auDa.Take(6).ToArray())}");
            MiningFunConfig.LootChance.Value = keepChance;
            yield return new WaitForSeconds(0.6f);
            int after = countLoot();
            // まとめて崩す（置き換えの採掘）で隣の塊も割れることがあるので、割れた塊は鉱脈の全体で数える
            int brokeAll = dead1 >= 0 && dead0 >= 0 ? dead1 - dead0 : broke;
            int got = after - before;
            AuCk(lines, "P-132", broke > 0 && got > 0 && got >= broke && got <= Mathf.Max(broke, brokeAll) ? "PASS" : "FAIL", "塊が割れるとくじを引き、表の品が出る（確率を 1 にして割った）",
                 $"叩いて割った塊 {broke}・鉱脈の全体で割れた塊 {brokeAll}・出た表の品 {got}（狙い {broke}〜{Mathf.Max(broke, brokeAll)}）・表 {MiningFunConfig.CopperLoot.Value}・本当の確率 {keepChance:0.###}・くじの入 {MiningFunConfig.LootEnabled.Value}");
            foreach (ItemDrop d in UnityEngine.Object.FindObjectsByType<ItemDrop>(FindObjectsSortMode.None))
                if (d != null && (d.transform.position - c0).sqrMagnitude < 900f) AuKill(d.gameObject);
            AuKill(go);
        }

        // ---------------- P-144 作成の守り ----------------
        private IEnumerator AuditCraftGuard(Player p, List<string> lines)
        {
            Recipe club = ObjectDB.instance.m_recipes.FirstOrDefault(r => r != null && r.m_item != null && r.m_item.name == "Club" && r.m_enabled);
            if (club == null) { AuCk(lines, "P-144", "INFO", "作成の守り", "棍棒のレシピが無い"); yield break; }
            TakeBackGear(p);
            foreach (Piece.Requirement q in club.m_resources)
                if (q != null && q.m_resItem != null && q.GetAmount(1) > 0) GiveQ(p, q.m_resItem.name, 1, q.GetAmount(1));
            yield return new WaitForSeconds(0.2f);
            bool before = (bool)_haveReqItems.Invoke(p, new object[] { club, false, 1, 1 });
            MethodInfo ci = AccessTools.Method(typeof(Inventory), nameof(Inventory.CountItems), new[] { typeof(string), typeof(int), typeof(bool) });
            MethodInfo pre = AccessTools.Method(typeof(SkillRecorderHost), nameof(AuInjNre));
            var inj = new Harmony("evar.everheim.audit.inject");
            bool during = false, vis = false; string err = ""; int recipes = -1;
            try { inj.Patch(ci, prefix: new HarmonyMethod(pre)); } catch (Exception e) { err = " 当てられない: " + e.Message; }
            _auNreOn = true;
            try { during = (bool)_haveReqItems.Invoke(p, new object[] { club, false, 1, 1 }); }
            catch (Exception e) { err += " 守りを抜けた: " + (e.InnerException ?? e).GetType().Name; }
            try { InventoryGui.instance.Show(null, 1); } catch (Exception e) { err += " Show:" + e.Message; }
            yield return new WaitForSeconds(1.0f);
            try
            {
                var list = AccessTools.Field(typeof(InventoryGui), "m_availableRecipes")?.GetValue(InventoryGui.instance) as IList;
                recipes = list != null ? list.Count : -2;
                vis = InventoryGui.IsVisible();
            }
            catch (Exception e) { err += " " + e.Message; }
            _auNreOn = false;
            try { InventoryGui.instance.Hide(); } catch { }
            try { inj.Unpatch(ci, pre); } catch (Exception e) { err += " 外せない: " + e.Message; }
            yield return new WaitForSeconds(0.3f);
            bool ok = before && during && vis && recipes > 0;
            AuCk(lines, "P-144", ok ? "PASS" : "FAIL", "他の mod の差し込みが CountItems の中で落ちても、材料の判定と作成の一覧が生きている（わざと落として確かめた）",
                 $"落とす前 材料あり={before}・落としている間 材料あり={during}（狙い True）・持ち物の画面 {vis}・作成の一覧 {recipes} 件（名指しの行は [Everheim/作成の守り]）{err}");
            TakeBackGear(p);
        }

        // ---------------- P-145・P-147 設定の結び直し・P-149 箱の働き ----------------
        private static void AuditBindRetry(List<string> lines)
        {
            var inj = new Harmony("evar.everheim.audit.inject");
            MethodInfo pre = AccessTools.Method(typeof(SkillRecorderHost), nameof(AuInjThrow));
            // 結び直すと、起動時に登録済みのサーバー設定の名前（exGain など）をもう1回登録してエラー行が出る（2回目はそれで打ち切られた）。
            // 結び直しの間だけ登録簿を空にし、終わったら元へ戻す（ゲームの状態は起動時のまま）
            var provF = AccessTools.Field(typeof(ServerConfig), "Providers");
            var prov = provF != null ? provF.GetValue(null) as IList : null;
            foreach (var t in new (string p, Type type)[] { ("P-145", typeof(Boxes)), ("P-145", typeof(Replace)), ("P-147", typeof(ReplaceClockConfig)), ("P-147", typeof(ReplaceSleepVoteConfig)) })
            {
                FieldInfo fb = AccessTools.Field(t.type, "_bound"), ft = AccessTools.Field(t.type, "_tries");
                MethodInfo ens = AccessTools.Method(t.type, "Ensure"), bind = AccessTools.Method(t.type, "BindAll");
                if (fb == null || ft == null || ens == null || bind == null) { AuCk(lines, t.p, "INFO", t.type.Name + " の結び直し", "部品が無い"); continue; }
                bool b0 = (bool)fb.GetValue(null); int tr0 = (int)ft.GetValue(null);
                string r; bool ok = false;
                var keep = new List<object>();
                if (prov != null) { foreach (object o in prov) keep.Add(o); prov.Clear(); }
                try
                {
                    inj.Patch(bind, prefix: new HarmonyMethod(pre));
                    _auInjLeft = 1;
                    fb.SetValue(null, false); ft.SetValue(null, 0);
                    ens.Invoke(null, null);
                    bool b1 = (bool)fb.GetValue(null); int tr1 = (int)ft.GetValue(null);
                    ok = _auInjLeft == 0 && b1 && tr1 == 1;
                    r = $"1回目の結びでわざと落とした={_auInjLeft == 0}・その後 結べた={b1}（狙い True）・試した回数 {tr1}（狙い 1）・前の状態 {b0}/{tr0}";
                }
                catch (Exception e) { r = "落ちた: " + (e.InnerException ?? e).Message; fb.SetValue(null, b0); ft.SetValue(null, tr0); }
                finally
                {
                    _auInjLeft = 0; try { inj.Unpatch(bind, pre); } catch { }
                    if (prov != null) { prov.Clear(); foreach (object o in keep) prov.Add(o); }
                }
                AuCk(lines, t.p, ok ? "PASS" : "FAIL", t.type.Name + ": 設定を結ぶ途中で落ちても、書かずに結び直して働く（わざと落として確かめた）", r);
            }
            string status = "";
            try { status = Boxes.Status(); } catch (Exception e) { status = "失敗: " + e.Message; }
            bool on = status.Contains("箱から使う=True") && status.Contains("並べる=True") && status.Contains("設定=結べた");
            AuCk(lines, "P-149", on ? "PASS" : "FAIL", "箱の働き（入るたびにサーバーへ送る1行を手元で作った）", status);
            string sw = "";
            bool swOk = false;
            try
            {
                MethodInfo onM = AccessTools.GetDeclaredMethods(typeof(Replace)).FirstOrDefault(m => m.Name == "On" && m.GetParameters().Length == 2);
                // 2つ目は params string[]。2回目は文字列をそのまま渡して呼び出しの型で落ちた
                object v = onM != null ? onM.Invoke(null, new object[] { null, new[] { "evar.audit.not.installed" } }) : null;
                swOk = v is bool vb && vb;
                sw = onM == null ? "Replace.On が無い" : "スイッチが空・元の mod なし → " + v;
            }
            catch (Exception e) { sw = "失敗: " + (e.InnerException ?? e).Message; }
            AuCk(lines, "P-149", swOk ? "PART" : "FAIL", "置き換えのスイッチが空なら既定（入）で動かす（関数に空のスイッチを通した）", sw);
        }

        // ---------------- 画面（P-112・P-106・P-088・P-169・P-111・P-140〜142・P-155・P-107・P-109・P-114・P-167） ----------------
        private static void AuUiDump(List<string> lines, string p)
        {
            var parts = new List<string>();
            foreach (Transform t in InventoryGui.instance.GetComponentsInChildren<Transform>(false))
            {
                if (!(t.name.IndexOf("everheim", StringComparison.OrdinalIgnoreCase) >= 0 || t.name.StartsWith("ev_", StringComparison.Ordinal))) continue;
                RectTransform rt = t as RectTransform;
                if (rt == null) continue;
                var c = new Vector3[4];
                rt.GetWorldCorners(c);
                parts.Add($"{t.name}@({c[0].x:0},{c[0].y:0})-({c[2].x:0},{c[2].y:0})");
                if (parts.Count >= 40) break;
            }
            AuCk(lines, p, "INFO", "画面の Everheim の部品（見えているもの・画面の座標 左下-右上）", string.Join(" ", parts.ToArray()));
        }

        private IEnumerator AuditScreens(Player p, Vector3 pPos, List<string> lines)
        {
            TakeBackGear(p);
            try { InventoryGui.instance.Show(null, 1); } catch (Exception e) { AuCk(lines, "P-112", "INFO", "持ち物の画面", "開けない: " + e.Message); }
            yield return new WaitForSecondsRealtime(1.2f);
            yield return AuShot(lines, "P-112", "inventory");
            try { AuUiDump(lines, "P-112"); } catch (Exception e) { AuCk(lines, "P-112", "INFO", "部品", "失敗: " + e.Message); }
            // 3回目の写真: 持ち物だけを開いたのに、箱の画面（木の板・ボタンの列・重さ）が 52px ずつずれて4枚重なって見えた。誰が何枚持っているかを出す
            try
            {
                RectTransform ct = InventoryGui.instance.m_container;
                string nm = ct != null ? ct.name : "?";
                var same = Resources.FindObjectsOfTypeAll<RectTransform>().Where(r => r != null && r.name == nm && r.gameObject.scene.IsValid()).ToList();
                string Path(Transform t) { var s = new List<string>(); for (Transform x = t; x != null && s.Count < 6; x = x.parent) s.Add(x.name); s.Reverse(); return string.Join("/", s.ToArray()); }
                AuCk(lines, "P-106", "INFO", "箱の画面と同じ名前の部品", $"本物 {nm}（表示 {(ct != null && ct.gameObject.activeInHierarchy)}）・同じ名前 {same.Count} 個: "
                     + string.Join(" / ", same.Take(8).Select(r => $"{Path(r)}（表示 {r.gameObject.activeInHierarchy}・本物 {r == ct}・位置 {r.anchoredPosition.x:0},{r.anchoredPosition.y:0}）").ToArray()));
            }
            catch (Exception e) { AuCk(lines, "P-106", "INFO", "箱の画面と同じ名前の部品", "失敗: " + e.Message); }
            try { InventoryGui.instance.Hide(); } catch { }
            yield return new WaitForSecondsRealtime(0.4f);

            GameObject chest = AuSpawn("piece_chest_wood", pPos + new Vector3(0f, 0f, 2.2f));
            yield return new WaitForSeconds(0.8f);
            Container box = chest != null ? chest.GetComponent<Container>() : null;
            if (box != null)
            {
                box.GetInventory().AddItem(AuItem("Resin", 5));
                try { InventoryGui.instance.Show(box, 1); } catch (Exception e) { AuCk(lines, "P-106", "INFO", "箱の画面", "開けない: " + e.Message); }
            }
            yield return new WaitForSecondsRealtime(1.2f);
            yield return AuShot(lines, "P-106", "chest");
            try { AuUiDump(lines, "P-106"); } catch (Exception e) { AuCk(lines, "P-106", "INFO", "部品", "失敗: " + e.Message); }

            yield return AuditVnei(lines);
            try { InventoryGui.instance.Hide(); } catch { }
            AuKill(chest);
            yield return new WaitForSecondsRealtime(0.4f);

            try { InventoryGui.instance.Show(null, 1); } catch { }
            yield return new WaitForSecondsRealtime(0.6f);
            try { SkillLoadout.Open(); } catch (Exception e) { AuCk(lines, "P-107", "INFO", "技の窓", "開けない: " + e.Message); }
            yield return new WaitForSecondsRealtime(1.0f);
            yield return AuShot(lines, "P-107", "skill_window");
            try { SkillLoadout.Close(); } catch { }
            try { SkillUnlock.Open(); } catch (Exception e) { AuCk(lines, "P-109", "INFO", "スキル開放", "開けない: " + e.Message); }
            yield return new WaitForSecondsRealtime(1.0f);
            yield return AuShot(lines, "P-109", "skill_unlock");
            try { SkillUnlock.Close(); } catch { }
            try { InventoryGui.instance.m_skillsDialog.Setup(p); } catch (Exception e) { AuCk(lines, "P-109", "INFO", "スキルの画面", "開けない: " + e.Message); }
            yield return new WaitForSecondsRealtime(1.0f);
            yield return AuShot(lines, "P-109", "skills_dialog");
            try { InventoryGui.instance.m_skillsDialog.OnClose(); } catch { }
            try { InventoryGui.instance.Hide(); } catch { }
            yield return new WaitForSecondsRealtime(0.4f);
        }

        private IEnumerator AuditVnei(List<string> lines)
        {
            Type dc = AccessTools.TypeByName("VNEI.Patches.DoubleClickPatch");
            MethodInfo open = dc != null ? AccessTools.Method(dc, "Open") : null;
            if (open == null) { AuCk(lines, "P-140", "INFO", "VNEI", "VNEI の DoubleClickPatch.Open が無い"); yield break; }
            string sword = Localization.instance.Localize("$item_sword_bronze"), forest = Localization.instance.Localize("$biome_blackforest");
            // 3回目は「印章」（日本語）で探したが、捨てワールドのゲームは英語で動いていて 0 件だった。森の印章の名前を今の言葉で引く
            string sealName = "ForestToken";
            try { GameObject tok = ObjectDB.instance.GetItemPrefab("ForestToken"); if (tok != null) sealName = Localization.instance.Localize(tok.GetComponent<ItemDrop>().m_itemData.m_shared.m_name); } catch { }
            var shots = new (string key, string p, string name)[] { ("", "P-140", "vnei_empty"), (sword, "P-140", "vnei_search_sword"), (forest, "P-141", "vnei_search_forest"), (sealName, "P-155", "vnei_search_seal") };
            foreach (var s in shots)
            {
                try { open.Invoke(null, new object[] { s.key }); }
                catch (Exception e) { AuCk(lines, s.p, "INFO", "VNEI の検索 " + s.key, "失敗: " + (e.InnerException ?? e).Message); continue; }
                yield return new WaitForSecondsRealtime(1.2f);
                yield return AuShot(lines, s.p, s.name);
            }
            try
            {
                object item = AccessTools.TypeByName("VNEI.Logic.Indexing")?.GetMethod("GetItem", new[] { typeof(string) })?.Invoke(null, new object[] { "SwordBronze" });
                Type mh = AccessTools.TypeByName("VNEI.UI.MainVneiHandler");
                object h = mh?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null);
                object ui = h != null ? AccessTools.Method(mh, "GetBaseUI").Invoke(h, null) : null;
                if (item == null || ui == null) AuCk(lines, "P-142", "INFO", "VNEI の頁", $"品={item != null} 画面={ui != null}");
                else AccessTools.Method(ui.GetType(), "ShowRecipe").Invoke(ui, new object[] { item, true });
            }
            catch (Exception e) { AuCk(lines, "P-142", "INFO", "VNEI の頁", "失敗: " + (e.InnerException ?? e).Message); }
            yield return new WaitForSecondsRealtime(1.2f);
            yield return AuShot(lines, "P-142", "vnei_sword_page");
            // P-155: 森の印章の頁（入手先に「宝の地図の宝箱（ハルドール）」が地域ごとに出るか）
            try
            {
                object item = AccessTools.TypeByName("VNEI.Logic.Indexing")?.GetMethod("GetItem", new[] { typeof(string) })?.Invoke(null, new object[] { "ForestToken" });
                Type mh = AccessTools.TypeByName("VNEI.UI.MainVneiHandler");
                object h = mh?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null, null);
                object ui = h != null ? AccessTools.Method(mh, "GetBaseUI").Invoke(h, null) : null;
                if (item == null || ui == null) AuCk(lines, "P-155", "INFO", "VNEI の森の印章の頁", $"品={item != null} 画面={ui != null}・名前 {sealName}");
                else AccessTools.Method(ui.GetType(), "ShowRecipe").Invoke(ui, new object[] { item, true });
            }
            catch (Exception e) { AuCk(lines, "P-155", "INFO", "VNEI の森の印章の頁", "失敗: " + (e.InnerException ?? e).Message); }
            yield return new WaitForSecondsRealtime(1.2f);
            yield return AuShot(lines, "P-155", "vnei_seal_page");
        }

        // ---------------- P-097 振った SP が読み込みで消えない ----------------
        private IEnumerator AuditSkillLoad(Player p, List<string> lines)
        {
            SkillState st = SkillSystem.Of(p);
            if (st == null) { AuCk(lines, "P-097", "INFO", "SP の読み込み", "スキルの状態が無い"); yield break; }
            if (st.RankOf(SkillCatalog.Taunt) < 1) st.Rank[SkillCatalog.Taunt] = 1;
            SkillSystem.Save(p, st);
            p.m_customData.TryGetValue(SkillState.Key, out string raw0);
            // 3回目は読み込み済みの体へ Player.Load をかけ、バニラの作業台の表が重複して落ちた（測り方の穴）。比べるのは最後の「死んで生き返る」段
            yield return null;
            AuCk(lines, "P-097", "INFO", "振った SP の控え（死んで生き返った後と比べる）", $"{AuShort(raw0)}・{AuSpKey(st)}");
        }

        // ---------------- P-158 ついてくる仲間をワープで連れていく ----------------
        private static float AuNearestTamedWolf(Vector3 at)
        {
            float best = -1f;
            foreach (Character c in Character.GetAllCharacters())
            {
                if (c == null || c.IsPlayer() || c.IsDead() || !c.IsTamed() || Utils.GetPrefabName(c.gameObject) != "Wolf") continue;
                float d = Flat(c.transform.position - at);
                if (best < 0f || d < best) best = d;
            }
            return best;
        }

        private IEnumerator AuditFollowerWarp(Player p, Vector3 pPos, List<string> lines)
        {
            GameObject go = AuSpawn("Wolf", pPos + new Vector3(-2f, 0.5f, -2f));
            yield return new WaitForSeconds(0.6f);
            Character ch = go != null ? go.GetComponent<Character>() : null;
            MonsterAI ai = go != null ? go.GetComponent<MonsterAI>() : null;
            if (ch == null || ai == null) { AuCk(lines, "P-158", "INFO", "仲間のワープ", "狼を出せない"); AuKill(go); yield break; }
            ch.SetTamed(true);
            ai.SetFollowTarget(p.gameObject);
            yield return new WaitForSeconds(0.5f);
            float near0 = AuNearestTamedWolf(p.transform.position);
            Vector3 dest = pPos + new Vector3(140f, 0f, 60f);
            bool started = p.TeleportTo(dest, p.transform.rotation, true);
            float t0 = Time.time;
            yield return new WaitForSeconds(1f);
            while (p.IsTeleporting() && Time.time - t0 < 30f) yield return null;
            yield return new WaitForSeconds(7f);
            Vector3 at = p.transform.position;
            float flew = Flat(at - pPos);
            float near1 = AuNearestTamedWolf(at);
            AuCk(lines, "P-158", started && flew > 80f && near1 >= 0f && near1 < 8f ? "PASS" : "FAIL", "ついてくる狼が、遠くへのワープ（ポータルと同じ TeleportTo の遠く）で一緒に来る",
                 $"飛ぶ前の狼との距離 {near0:0.#}m・飛べた={started}・飛んだ距離 {flew:0}m・着いた後のいちばん近いなついた狼 {near1:0.#}m（狙い 8m 未満・-1 は居ない）");
            p.TeleportTo(pPos, p.transform.rotation, true);
            yield return new WaitForSeconds(1f);
            t0 = Time.time;
            while (p.IsTeleporting() && Time.time - t0 < 30f) yield return null;
            yield return new WaitForSeconds(3f);
            foreach (Character c in Character.GetAllCharacters().ToList())
                if (c != null && !c.IsPlayer() && c.IsTamed() && Utils.GetPrefabName(c.gameObject) == "Wolf") AuKill(c.gameObject);
            PutAt(p, pPos);
        }

        // ---------------- P-104・P-113 キー設定の画面（開けたら撮る） ----------------
        private IEnumerator AuditKeySettings(List<string> lines)
        {
            string err = "";
            try
            {
                MethodInfo os = AccessTools.Method(typeof(Menu), "OnSettings");
                if (Menu.instance == null) err = "Menu が無い";
                else if (os == null) err = "Menu.OnSettings が無い";
                else os.Invoke(Menu.instance, null);
            }
            catch (Exception e) { err = "開けない: " + (e.InnerException ?? e).Message; }
            yield return new WaitForSecondsRealtime(1.5f);
            var tabs = new List<string>();
            try
            {
                Type th = AccessTools.TypeByName("TabHandler");
                if (th != null)
                    foreach (UnityEngine.Object o in UnityEngine.Object.FindObjectsByType(th, FindObjectsSortMode.None))
                    {
                        var list = Traverse.Create(o).Field("m_tabs").GetValue() as IList;
                        if (list == null) continue;
                        for (int i = 0; i < list.Count; i++)
                        {
                            object btn = Traverse.Create(list[i]).Field("m_button").GetValue();
                            string nm = btn is Component cb ? cb.name : "?";
                            tabs.Add(nm);
                            if (nm.IndexOf("Keyboard", StringComparison.OrdinalIgnoreCase) >= 0 || nm.IndexOf("Control", StringComparison.OrdinalIgnoreCase) >= 0 || nm.IndexOf("Input", StringComparison.OrdinalIgnoreCase) >= 0)
                                AccessTools.Method(th, "SetActiveTab", new[] { typeof(int), typeof(bool), typeof(bool) })?.Invoke(o, new object[] { i, false, true });
                        }
                    }
            }
            catch (Exception e) { err += " タブ: " + (e.InnerException ?? e).Message; }
            yield return new WaitForSecondsRealtime(1.5f);
            int rows = UnityEngine.Object.FindObjectsByType<KeyBindRows>(FindObjectsSortMode.None).Length;
            yield return AuShot(lines, "P-104", "key_settings");
            AuCk(lines, "P-104", "INFO", "キー設定の画面", $"タブ {string.Join(",", tabs.ToArray())}・Everheim の行の部品 {rows}{(err.Length > 0 ? "・" + err : "")}");
            // 3回目は型の名前を取り違えて（Valheim.SettingsGui.Settings → 本当は global の Settings）閉じられず、死んだ後の写真が設定の画面で覆われた。
            // 戻る（保存しない）で閉じ、残っていれば Menu の持つ設定の画面を壊す
            string closed = "";
            try
            {
                Type stt = AccessTools.TypeByName("Settings");
                MethodInfo back = stt != null ? AccessTools.Method(stt, "OnBack") : null;
                int n = 0;
                if (stt != null)
                    foreach (UnityEngine.Object o in UnityEngine.Object.FindObjectsByType(stt, FindObjectsSortMode.None))
                    { try { back?.Invoke(o, null); n++; } catch (Exception e) { closed += " 戻るで落ちた " + (e.InnerException ?? e).Message; } }
                closed = $"戻るを押した {n} 個" + closed;
            }
            catch (Exception e) { closed += " " + e.Message; }
            yield return new WaitForSecondsRealtime(0.8f);
            try
            {
                GameObject si = Menu.instance != null ? Traverse.Create(Menu.instance).Field("m_settingsInstance").GetValue<GameObject>() : null;
                if (si != null) { UnityEngine.Object.Destroy(si); closed += "・残っていた設定の画面を壊した"; }
            }
            catch { }
            yield return new WaitForSecondsRealtime(0.5f);
            // シングルのワールドではメニューで時間が止まる。止まったままだと後ろの段（死亡など・時間で待つ）が進まない
            string pz = $"閉じる前: 止まっている {Game.IsPaused()}・時間の速さ {Time.timeScale:0.##}・メニュー {Menu.IsVisible()}";
            try { if (Menu.instance != null && Menu.IsVisible()) Menu.instance.Hide(); } catch { }
            yield return new WaitForSecondsRealtime(0.3f);
            try { if (Game.IsPaused()) Game.PauseToggle(); } catch { }
            if (Time.timeScale < 0.99f) Time.timeScale = 1f;
            yield return new WaitForSecondsRealtime(0.3f);
            int left = 0;
            try { Type stt = AccessTools.TypeByName("Settings"); if (stt != null) left = UnityEngine.Object.FindObjectsByType(stt, FindObjectsSortMode.None).Length; } catch { }
            AuCk(lines, "P-104", "INFO", "設定の画面を閉じた", pz + $" → 止まっている {Game.IsPaused()}・時間の速さ {Time.timeScale:0.##}・{closed}・残った設定の画面 {left}");
        }
    }
}
