using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 魔法の直し（2026-11-23）を数で確かめるコンソール命令 `everheim_magicfix`（devcommands のときだけ・通し試験 tools/e2e/magic_fix.txt が呼ぶ）。
    ///   everheim_magicfix give &lt;prefab|auto1h|auto2h&gt;   その杖を持ち物に足して持つ（auto は溜めの攻撃の杖を片手／両手から1本）
    ///   everheim_magicfix jitter &lt;0|1&gt; [秒]           いま持つ杖で溜め続け、杖の先の動きを測る（1＝前の作り＝構えを揺らす／0＝今の作り）
    ///   everheim_magicfix aim &lt;0|1&gt;                  いま持つ杖を溜め切って撃ち、弾が落ちた所と照準の指す所のずれ（カメラから見た角度）を測る（0＝前の作り／1＝今の作り）
    /// 結果はログの1行: 「MAGICFIX PASS|FAIL|INFO jitter|aim …」。前の作りの行は INFO（比べる相手）。
    /// 🔴 検証専用。設定（PoseSway・AimAtCrosshair）は測る間だけ変えて元へ戻す。
    /// </summary>
    internal static class MagicFixProbe
    {
        internal const string Tag = "MAGICFIX";
        private static readonly AccessTools.FieldRef<Player, float> LookPitch = AccessTools.FieldRefAccess<Player, float>("m_lookPitch");
        private static readonly AccessTools.FieldRef<Player, Quaternion> LookYaw = AccessTools.FieldRefAccess<Player, Quaternion>("m_lookYaw");
        private static int _clearMask = -1;
        private static int ClearMask => _clearMask != -1 ? _clearMask
            : (_clearMask = LayerMask.GetMask("Default", "static_solid", "Default_small", "piece", "terrain", "vehicle"));
        private static readonly System.Reflection.MethodInfo SetMaxEitr = AccessTools.Method(typeof(Player), "SetMaxEitr");
        private static bool _busy;
        private static string _mark = "";

        internal static void Install()
        {
            new Terminal.ConsoleCommand("everheim_magicfix", "[give <prefab|auto1h|auto2h>|jitter <0|1> [秒]|aim <0|1>] 魔法の直し（杖の揺れ・照準）を測る（検証用）", Command);
        }

        private static void Say(string s) => Plugin.Log.LogInfo(Tag + " " + _mark + s);

        private static void Command(Terminal.ConsoleEventArgs args)
        {
            if (!(Terminal.m_cheat || Player.m_debugMode)) { args.Context.AddString("devcommands のときだけ使える"); return; }
            Player p = Player.m_localPlayer;
            if (p == null || args.Length < 2) { args.Context.AddString("everheim_magicfix give|jitter|aim"); return; }
            string sub = args[1].ToLowerInvariant();
            // 「#名前」の引数は、結果の行の頭に「@名前」で付ける印（台本の waitlog が1語で待てるように）。
            // 🔴 コマンドの写しの行（「console に打った … #名前」）に waitlog が当たらないよう、結果の側は # でなく @ にする（2026-11-24 まとめての E2E で、waitlog がすぐ抜けて測りが重なった）
            string mark = "";
            for (int i = 2; i < args.Length; i++) if (args[i].StartsWith("#")) mark = "@" + args[i].Substring(1) + " ";
            if (_busy) { Plugin.Log.LogInfo(Tag + " " + mark + "INFO 測っている途中（断った）"); return; }
            _mark = mark;
            try
            {
                if (sub == "give") { p.StartCoroutine(Run(Give(p, args.Length > 2 ? args[2] : "auto2h"))); return; }
                bool flag = args.Length > 2 && args[2] == "1";
                if (sub == "jitter")
                {
                    float secs = args.Length > 3 && float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : 3f;
                    p.StartCoroutine(Run(Jitter(p, flag, secs)));
                }
                else if (sub == "aim") p.StartCoroutine(Run(Aim(p, flag)));
                else args.Context.AddString("everheim_magicfix give|jitter|aim");
            }
            catch (Exception e) { Say("FAIL " + sub + " 落ちた: " + e.Message); }
        }

        private static IEnumerator Run(IEnumerator inner)
        {
            _busy = true;
            try
            {
                while (true)
                {
                    bool more;
                    try { more = inner.MoveNext(); }
                    catch (Exception e) { Say("FAIL 途中で落ちた: " + e); break; }
                    if (!more) break;
                    yield return inner.Current;
                }
            }
            finally { _busy = false; SkillRecorderMagicChargeState.ForceAttackHold = false; }
        }

        // ------------------------------------------------ 杖を持つ

        /// <summary>
        /// 持ち替える。攻撃・溜めが抜けるのを待ち、いま持っている物を外してから持ち、持てたかを確かめる（3秒までやり直す）。
        /// 2026-11-24 E2E: 両手の杖で撃った直後に片手の杖を持たせると EquipItem が効かず（持てた=0）、片手の回を両手の杖のまま測っていた。
        /// </summary>
        private static IEnumerator Give(Player p, string name)
        {
            GameObject go;
            if (name == "auto1h" || name == "auto2h")
            {
                bool two = name == "auto2h";
                go = ObjectDB.instance.m_items.Where(x => x != null && x.GetComponent<ItemDrop>() != null)
                    .Where(x =>
                    {
                        var d = x.GetComponent<ItemDrop>().m_itemData;
                        var s = d.m_shared;
                        return MagicCharge.IsCharged(d) && MagicChargePose.IsTwoHanded(s) == two && s.m_attack != null && s.m_attack.m_attackProjectile != null
                               && s.m_damages.GetTotalDamage() > 0f && string.IsNullOrEmpty(s.m_ammoType);
                    })
                    .OrderBy(x => x.name, StringComparer.Ordinal).FirstOrDefault();
            }
            else go = ObjectDB.instance.GetItemPrefab(name);
            if (go == null) { Say("FAIL give 品が無い: " + name); yield break; }
            LiftRestriction();
            Inventory inv = p.GetInventory();
            ItemDrop.ItemData it = inv.GetAllItems().FirstOrDefault(i => i.m_dropPrefab != null && i.m_dropPrefab.name == go.name);
            if (it == null)
            {
                inv.AddItem(go, 1);
                it = inv.GetAllItems().FirstOrDefault(i => i.m_dropPrefab != null && i.m_dropPrefab.name == go.name);
            }
            if (it == null) { Say("FAIL give 持ち物に入らない: " + go.name); yield break; }
            float t0 = Time.time;
            while (Time.time - t0 < 3f && p.GetCurrentWeapon() != it)
            {
                SkillRecorderMagicChargeState.ForceAttackHold = false;
                if (p.InAttack() || MagicCharge.DrawTime(p) > 0f) { yield return null; continue; }
                ItemDrop.ItemData cur = p.GetCurrentWeapon();
                if (cur != null && cur != it && cur.m_dropPrefab != null) p.UnequipItem(cur, false);
                p.EquipItem(it, false);
                yield return new WaitForSeconds(0.25f);
            }
            yield return new WaitForSeconds(0.8f);   // 見た目（杖の形）が持ち替わるまで
            bool ok = p.GetCurrentWeapon() == it;
            Say($"{(ok ? "INFO" : "FAIL")} give {go.name}（{(MagicChargePose.IsTwoHanded(it.m_shared) ? "両手" : "片手")}・溜め={(MagicCharge.IsCharged(it) ? 1 : 0)}）持てた={(p.GetCurrentWeapon() == it ? 1 : 0)}");
        }

        private static void LiftRestriction()
        {
            try
            {
                foreach (var pi in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
                {
                    if (pi.Instance == null || pi.Metadata.GUID.IndexOf("MagicRevamp", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    foreach (var def in pi.Instance.Config.Keys)
                    {
                        if (def.Key != "Equip Restriction") continue;
                        BepInEx.Configuration.ConfigEntryBase e = pi.Instance.Config[def];
                        if (e.SettingType.IsEnum) e.BoxedValue = Enum.Parse(e.SettingType, "Off");
                        else if (e.SettingType == typeof(bool)) e.BoxedValue = false;
                    }
                }
            }
            catch (Exception) { }
        }

        private static string Hand(ItemDrop.ItemData w) => w != null && MagicChargePose.IsTwoHanded(w.m_shared) ? "両手" : "片手";

        private static void Fill(Player p)
        {
            try { if (p.GetMaxEitr() < 150f && SetMaxEitr != null) SetMaxEitr.Invoke(p, new object[] { 200f, false }); } catch (Exception) { }
            p.AddEitr(999f);
            p.AddStamina(9999f);
        }

        // ------------------------------------------------ 杖の揺れ（task2）

        /// <summary>杖の先（杖の形の箱の、手からいちばん遠い角）の位置を出す道具。</summary>
        private sealed class Tip
        {
            public Transform T;
            public Vector3 Local;
            public Vector3 World => T.TransformPoint(Local);

            public static Tip Of(GameObject item)
            {
                if (item == null) return null;
                Tip best = null;
                float far = -1f;
                foreach (MeshFilter mf in item.GetComponentsInChildren<MeshFilter>())
                {
                    if (mf.sharedMesh == null) continue;
                    Bounds b = mf.sharedMesh.bounds;
                    for (int i = 0; i < 8; i++)
                    {
                        Vector3 c = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                        float d = Vector3.Distance(mf.transform.TransformPoint(c), item.transform.position);
                        if (d > far) { far = d; best = new Tip { T = mf.transform, Local = c }; }
                    }
                }
                return best ?? new Tip { T = item.transform, Local = Vector3.zero };
            }
        }

        /// <summary>杖の先の動きの測り（1回ぶん）。</summary>
        private sealed class Motion
        {
            public float Range, Hf, Step;
            public int Frames, Swaps, States;
            public float InPose;
        }

        /// <summary>secs 秒、杖の先の位置（体から見た mm）を毎こま取り、動きの大きさ（平均からの最大）と小刻みな揺れ（前後4こまの平均からの外れ）を出す。</summary>
        private static IEnumerator Sample(Player p, GameObject item, Tip tip, Animator an, int layer, bool hold, float secs, Motion m)
        {
            var pts = new List<Vector3>();
            RuntimeAnimatorController rac = an != null ? an.runtimeAnimatorController : null;
            int lastState = 0;
            float inPose = 0f, total = 0f;
            int startHash = Animator.StringToHash(MagicChargePose.Layer + ".staff_charge_start");
            SkillRecorderMagicChargeState.ForceAttackHold = hold;
            float t0 = Time.time;
            while (Time.time - t0 < secs)
            {
                if (p.GetMaxEitr() < 150f || p.GetEitr() < 30f) Fill(p);
                LookPitch(p) = 0f;
                yield return null;
                if (Time.time - t0 < 0.6f) continue;   // 構えへ入るクロスフェード（0.28秒）が済むまで数えない
                if (item == null) break;
                pts.Add(p.transform.InverseTransformPoint(tip.World) * 1000f);
                if (an != null)
                {
                    if (an.runtimeAnimatorController != rac) { m.Swaps++; rac = an.runtimeAnimatorController; }
                    if (layer >= 0)
                    {
                        int h = an.GetCurrentAnimatorStateInfo(layer).fullPathHash;
                        if (lastState != 0 && h != lastState) m.States++;
                        lastState = h;
                        total += Time.deltaTime;
                        if (h == startHash) inPose += Time.deltaTime;
                    }
                }
            }
            SkillRecorderMagicChargeState.ForceAttackHold = false;
            m.Frames = pts.Count;
            m.InPose = total > 0f ? inPose / total : 0f;
            if (pts.Count < 20) yield break;
            Vector3 mean = pts.Aggregate(Vector3.zero, (a, b) => a + b) / pts.Count;
            m.Range = pts.Max(x => Vector3.Distance(x, mean));
            double sq = 0; int n = 0;
            for (int i = 4; i < pts.Count - 4; i++)
            {
                Vector3 avg = Vector3.zero;
                for (int k = -4; k <= 4; k++) avg += pts[i + k];
                avg /= 9f;
                sq += (pts[i] - avg).sqrMagnitude; n++;
            }
            m.Hf = n > 0 ? (float)Math.Sqrt(sq / n) : 0f;
            for (int i = 1; i < pts.Count; i++) m.Step = Mathf.Max(m.Step, Vector3.Distance(pts[i], pts[i - 1]));
        }

        /// <summary>
        /// 杖の揺れ。先に「溜めずに立っているとき」の杖の先の動きを基準として測り、次に溜め続けている間を測る。
        /// 今の作り（sway=0）の判定: 溜めている間の動きが、立っているときの動き＋8mm 以下で、小刻みな揺れが立っているとき＋0.5mm 以下。
        /// 2026-11-24 E2E: 構えを止めても息・立ち姿の分（両手 18.6mm・小刻み 0.77mm、片手 6.6mm・1.35mm）が残り、決め打ちの線（10mm・1.0mm）では落ちた。
        ///   揺れが構えから来ているかは、同じ杖で立っているときと比べないと分からないので、基準と比べる形にした。
        /// </summary>
        private static IEnumerator Jitter(Player p, bool sway, float secs)
        {
            ItemDrop.ItemData w = p.GetCurrentWeapon();
            string wn = w?.m_dropPrefab != null ? w.m_dropPrefab.name : "?";
            if (!MagicCharge.IsCharged(w)) { Say($"FAIL jitter 溜めの杖を持っていない（{wn}）"); yield break; }
            bool keep = MagicChargeConfig.PoseSway.Value;
            MagicChargeConfig.PoseSway.Value = sway;
            Animator an = p.GetComponentInChildren<Animator>();
            int layer = an != null ? an.GetLayerIndex(MagicChargePose.Layer) : -1;
            VisEquipment vis = MagicCharge.Vis(p);
            GameObject item = vis != null ? (MagicCharge.RightItem(vis) ?? MagicCharge.LeftItem(vis)) : null;
            Tip tip = Tip.Of(item);
            if (tip == null) { Say($"FAIL jitter 杖の見た目が無い（{wn}）"); MagicChargeConfig.PoseSway.Value = keep; yield break; }
            Fill(p);
            yield return new WaitForSeconds(0.3f);

            var idle = new Motion();
            yield return Sample(p, item, tip, an, layer, false, secs, idle);
            int pinned0 = MagicChargePose.PinnedOf(p);
            var hold = new Motion();
            yield return Sample(p, item, tip, an, layer, true, secs, hold);
            int pinned = MagicChargePose.PinnedOf(p) - pinned0;
            yield return new WaitForSeconds(1.5f);   // 離して撃つ
            MagicChargeConfig.PoseSway.Value = keep;

            if (hold.Frames < 20 || idle.Frames < 20) { Say($"FAIL jitter 測れたこまが少ない（立ち {idle.Frames}・溜め {hold.Frames}・{wn}）"); yield break; }
            bool pass = hold.Range <= idle.Range + 8f && hold.Hf <= idle.Hf + 0.5f && hold.Swaps == 0;
            string verdict = sway ? "INFO" : (pass ? "PASS" : "FAIL");
            Say(string.Format(CultureInfo.InvariantCulture,
                "{0} jitter {1} {2} sway={3} 溜め中の杖の先の動き={4:0.0}mm（立っているとき {5:0.0}mm） 小刻み={6:0.00}mm（立っているとき {7:0.00}mm） 1こまの最大={8:0.0}mm こま={9} 構えに居た割合={10:0.00} 動きの取り替え={11} ステートの変化={12} 頭に留めた={13}",
                verdict, Hand(w), wn, sway ? 1 : 0, hold.Range, idle.Range, hold.Hf, idle.Hf, hold.Step, hold.Frames, hold.InPose, hold.Swaps, hold.States, pinned));
        }


        // ------------------------------------------------ 照準（task4）

        private static IEnumerator Aim(Player p, bool fix)
        {
            ItemDrop.ItemData w = p.GetCurrentWeapon();
            string wn = w?.m_dropPrefab != null ? w.m_dropPrefab.name : "?";
            if (w == null || !MagicCharge.IsMagic(w.m_shared.m_skillType)) { Say($"FAIL aim 魔法の杖を持っていない（{wn}）"); yield break; }
            bool keep = MagicChargeConfig.AimAtCrosshair.Value;
            MagicChargeConfig.AimAtCrosshair.Value = fix;
            // 命中のぶれ（乱数）を測る間だけ 0 にして、向きの偏りだけを見る
            Attack at = w.m_shared.m_attack;
            float acc = at.m_projectileAccuracy, accMin = at.m_projectileAccuracyMin;
            at.m_projectileAccuracy = 0f; at.m_projectileAccuracyMin = 0f;
            // 照準の先が 15〜25m 先に当たる下向きの角度を探す（2026-11-24 E2E: 10° 下では 4.8m 先に当たり、近すぎて直しの差が出なかった）
            // 2026-11-24 3回目の E2E: 試験場ではすぐ前に箱（Cube）があり、どの向きでも弾が 5〜6m 先でそこに当たっていた。
            // → 左右の向きも回して、照準の先が 15〜25m 先に当たり、しかも体から狙う点までの間に何も無い向きを探す
            float pitch = 0f;
            bool found = false;
            Quaternion yaw0 = LookYaw(p);
            for (int yi = 0; yi < 12 && !found; yi++)
            {
                LookYaw(p) = yaw0 * Quaternion.Euler(0f, yi * 30f, 0f);
                for (float pt = 2f; pt <= 24f && !found; pt += 2f)
                {
                    LookPitch(p) = pt;
                    yield return null;
                    yield return null;
                    Vector3 tgt = MagicAim.CrosshairTarget(p, out Vector3 cp, out Vector3 cf);
                    float d = Vector3.Distance(tgt, cp);
                    if (!MagicAim.LastHit || d < 15f || d > 25f) continue;
                    Vector3 from = p.GetCenterPoint() + Vector3.up * 0.4f;
                    bool clear = true;
                    foreach (RaycastHit h in Physics.RaycastAll(from, (tgt - from).normalized, Vector3.Distance(from, tgt) - 1f, ClearMask, QueryTriggerInteraction.Ignore))
                        if (h.collider != null && !h.collider.transform.IsChildOf(p.transform)) { clear = false; break; }
                    if (clear) { pitch = pt; found = true; }
                }
            }
            if (!found) { LookYaw(p) = yaw0; pitch = 0f; }
            LookPitch(p) = pitch;
            yield return null;
            Vector3 aimAt = MagicAim.CrosshairTarget(p, out _, out _);
            Fill(p);
            yield return new WaitForSeconds(0.6f);

            int shots0 = MagicAim.Shots;
            bool full = false;
            string why = "";
            for (int tryN = 1; tryN <= 3 && MagicAim.Shots == shots0; tryN++)
            {
                // 前の攻撃・溜めが残っていれば抜けるまで待つ（2026-11-24: 弾が出なかった回の切り分け）
                float tq = Time.time;
                while ((p.InAttack() || MagicCharge.DrawTime(p) > 0f) && Time.time - tq < 3f) { LookPitch(p) = pitch; yield return null; }
                Fill(p);
                SkillRecorderMagicChargeState.ForceAttackHold = true;
                float t0 = Time.time;
                full = false;
                float pctMax = 0f;
                while (Time.time - t0 < 8f)
                {
                    LookPitch(p) = pitch;
                    if (p.GetEitr() < 30f) Fill(p);
                    yield return null;
                    pctMax = Mathf.Max(pctMax, p.GetAttackDrawPercentage());
                    if (!MagicCharge.IsCharged(w)) { full = true; break; }   // 溜めない杖は押した瞬間に撃つ
                    if (pctMax >= 1f && !full) { full = true; t0 = Time.time - 7.7f; }   // 溜め切ってから 0.3 秒保って離す
                }
                SkillRecorderMagicChargeState.ForceAttackHold = false;
                float tw = Time.time;
                while (MagicAim.Shots == shots0 && Time.time - tw < 2.5f) { LookPitch(p) = pitch; yield return null; }
                why += string.Format(CultureInfo.InvariantCulture, " [{0}回目 溜め={1:0.00} 攻撃中={2} エイトル={3:0} スタミナ={4:0} 手の杖={5}]",
                    tryN, pctMax, p.InAttack() ? 1 : 0, p.GetEitr(), p.GetStamina(), p.GetCurrentWeapon()?.m_dropPrefab?.name ?? "-");
            }
            at.m_projectileAccuracy = acc; at.m_projectileAccuracyMin = accMin;
            if (MagicAim.Shots == shots0) { MagicChargeConfig.AimAtCrosshair.Value = keep; Say($"FAIL aim 弾が出なかった（{wn}・溜め切った={(full ? 1 : 0)}）{why}"); yield break; }

            GameObject proj = MagicAim.LastProjectile;
            Vector3 camPos = MagicAim.LastCamPos, target = MagicAim.LastTarget, vel = MagicAim.LastVel, spawn = MagicAim.LastSpawn;
            // 狙う点（遠ければ 25m）まで届いた所か、弾が消えた所で測る
            float wantDist = Mathf.Min(Vector3.Distance(target, camPos), 25f);
            Vector3 last = proj != null ? proj.transform.position : spawn;
            float tf = Time.time;
            while (proj != null && proj.activeInHierarchy && Time.time - tf < 8f)
            {
                last = proj.transform.position;
                if (Vector3.Distance(last, camPos) >= wantDist) break;
                yield return null;
            }
            MagicChargeConfig.AimAtCrosshair.Value = keep;

            Vector3 want = target - camPos, got = last - camPos;
            float err = Vector3.Angle(want, got);
            float Elev(Vector3 v) => Mathf.Asin(Mathf.Clamp(v.normalized.y, -1f, 1f)) * Mathf.Rad2Deg;
            float startUp = Elev(vel) - Elev(target - spawn);
            // 開けた向きが見つからなかったら、照準の直しは測れない（前に物がある）ので FAIL にして理由を残す
            bool pass = found && err <= 1.5f;
            string verdict = !fix ? "INFO" : (pass ? "PASS" : "FAIL");
            Say(string.Format(CultureInfo.InvariantCulture,
                "{0} aim {10} {1} fix={2} 下向き={11:0}° 開けた向き={13} 当たった物={12} ずれ={3:0.00}° 上下={4:+0.00;-0.00;0.00}° 狙う点まで={5:0.0}m 落ちた所まで={6:0.0}m 撃ち出しの上向き(狙う線から)={7:+0.00;-0.00;0.00}° 打ち上げ(杖の値)={8:0.0}° 速さ={9:0.0}",
                verdict, wn, fix ? 1 : 0, err, Elev(got) - Elev(want), want.magnitude, got.magnitude, startUp, MagicAim.LastLaunch, vel.magnitude, Hand(w), pitch, MagicAim.LastHitName.Length > 0 ? MagicAim.LastHitName : "なし", found ? 1 : 0));
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    public static class Terminal_InitTerminal_MagicFixProbe
    {
        private static void Postfix()
        {
            try { MagicFixProbe.Install(); }
            catch (Exception e) { FirstN.Log("magicfix_cmd", 3, $"{MagicFixProbe.Tag} コマンドの登録で落ちた: {e.Message}"); }
        }
    }
}
