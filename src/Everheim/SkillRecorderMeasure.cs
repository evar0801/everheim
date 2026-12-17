using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 録画（94_SkillRecorder）の「測る回」（2026-11-22 作者「例えばステップの移動距離が3倍に伸びるクラスを書いたとして、それをどうやって確認したの？」）。
    /// 「値を入れた・パッチが当たった」ではなく、ゲームの中で何が何倍になったかを数で出す。行は `MEASURE`。
    /// 依頼: `python tools/skill_rec.py --only Player:meas_step,Player:meas_arts_sword,Player:meas_arts_fist,Player:meas_arts_heavy`
    ///   meas_step       ステップ（StepChain）: 前・後ろ・横へ1回ずつの距離（3倍は後ろ以外だけ＝前÷後ろ・横÷後ろが約3）と、続けて4回のスタミナ（3→5→10・4回目は出ない）
    ///   meas_arts_<系統> 武器術（WeaponArts・BlackForestLines）: セットを着る前と後で、攻撃の秒数・攻撃のスタミナ・与えたダメージ・受けた瞬間の防ぐ力・パリィ（0.05秒／0.15秒で相手がよろめくか）
    /// 🔴 検証専用。録画が有効なときだけ動く（録画の使い捨てワールドとテスト用キャラの写しの中）。
    /// </summary>
    internal sealed partial class SkillRecorderHost
    {
        private static readonly System.Reflection.MethodInfo _dodge = AccessTools.Method(typeof(Player), "Dodge", new[] { typeof(Vector3) });
        private static readonly AccessTools.FieldRef<Character, ZSyncAnimation> _zanim = AccessTools.FieldRefAccess<Character, ZSyncAnimation>("m_zanim");
        private static readonly AccessTools.FieldRef<ZSyncAnimation, Animator> _zAnimator = AccessTools.FieldRefAccess<ZSyncAnimation, Animator>("m_animator");
        private static readonly AccessTools.FieldRef<Player, Vector3> _queuedDir = AccessTools.FieldRefAccess<Player, Vector3>("m_queuedDodgeDir");

        /// <summary>
        /// 実験: Quickstep の本体（PerformQuickstep）を、3倍の掛からない向き（後ろ）で、力と時間を振って直接呼ぶ。
        /// 「何を変えれば距離が伸びるか」を測る（2026-11-22・力を3倍にしても距離が伸びなかったため）。
        /// </summary>
        private IEnumerator MeasureStepSweep(Vector3 pPos, List<string> lines)
        {
            Type qs = AccessTools.TypeByName("Quickstep.Quickstep");
            System.Reflection.MethodInfo perform = qs != null ? AccessTools.Method(qs, "PerformQuickstep") : null;
            object dashTimeEntry = qs != null ? AccessTools.Field(qs, "dashTime")?.GetValue(null) : null;
            float dashTime = dashTimeEntry is BepInEx.Configuration.ConfigEntry<float> e ? e.Value : 0f;
            if (perform == null) { lines.Add("Quickstep.PerformQuickstep が無い"); yield break; }
            lines.Add($"既定 ステップの時間={SkillRecorder.N(dashTime)}秒 物理の1コマ={SkillRecorder.N(Time.fixedDeltaTime)}秒");
            var cases = new List<(float f, float t)> { (50f, 0f), (150f, 0f), (500f, 0f), (1500f, 0f), (50f, dashTime * 2f), (50f, dashTime * 3f) };
            foreach (var c in cases)
            {
                Player p = Player.m_localPlayer;
                PutAt(p, pPos);
                Face(p, Vector3.right);
                yield return new WaitForSeconds(1.6f);
                Vector3 a = p.transform.position;
                _queuedDir(p) = Vector3.left;   // 後ろ（StepChain の3倍は掛からない）
                perform.Invoke(null, new object[] { p, 0f, c.f, c.t });
                float mx = 0f, vMax = 0f, t0 = Time.time;
                Rigidbody body = p.GetComponent<Rigidbody>();
                while (Time.time - t0 < 1.2f)
                {
                    mx = Mathf.Max(mx, Flat(p.transform.position - a));
                    if (body != null) { Vector3 v = body.linearVelocity; v.y = 0f; vMax = Mathf.Max(vMax, v.magnitude); }
                    yield return null;
                }
                lines.Add($"力={SkillRecorder.N(c.f)} 時間={(c.t > 0f ? SkillRecorder.N(c.t) : "既定")} 動いた={SkillRecorder.N(mx)}m 速さの最大={SkillRecorder.N(vMax)}m/秒");
            }
        }

        private IEnumerator MeasureTake(Plan plan, TakeSpec s, int idx)
        {
            Player p = Player.m_localPlayer;
            string kind = s.Arg;
            string file = Path.Combine(plan.Out, $"{idx:00}_Player_{kind}.mp4");
            Vector3 pPos = _origin + new Vector3(-1.2f, 0.2f, 0f);

            SkillRecorderPlayerState.ForceBlock = false;
            TakeBackGear(p);
            DespawnFoe();
            yield return new WaitForSeconds(0.3f);
            PutAt(p, pPos);
            Face(p, Vector3.right);

            SkillRecorder.Cam = new SkillRecorder.CamPlan { Side = Vector3.forward, Dist = 8f, Up = 0.8f, LookUp = 0.2f, A = p, B = p };
            var rec = new Rec(plan.W, plan.H, plan.Fps, Mathf.Max(1, Mathf.RoundToInt(plan.Pre * plan.Fps)), plan.Ffmpeg, plan.Crf, file);
            SkillRecorder.Current = rec;
            Plugin.Log.LogInfo(T + $"SKILLREC_TAKE_BEGIN idx={idx} boss=Player kind=player name={kind} label={kind}");
            yield return new WaitForSeconds(plan.Pre);
            rec.StartStreaming();

            var lines = new List<string>();
            if (kind == "meas_step") yield return MeasureStep(pPos, lines);
            else if (kind == "meas_stepsweep") yield return MeasureStepSweep(pPos, lines);
            else if (kind.StartsWith("meas_arts_")) yield return MeasureArts(pPos, kind.Substring("meas_arts_".Length), lines);
            else if (kind == "meas_sets") yield return MeasureSets(pPos, lines);
            else if (kind == "meas_majestic") yield return MeasureMajestic(pPos, lines);
            else if (kind == "meas_misc") yield return MeasureMisc(pPos, lines);
            else if (kind == "meas_audit") yield return MeasureAudit(pPos, lines);
            else lines.Add("知らない測り方");

            SkillRecorderPlayerState.ForceBlock = false;
            MeasureBlockProbe.On = false;
            yield return new WaitForSeconds(plan.Tail);
            SkillRecorder.Current = null;
            rec.Close(true);
            bool fileOk = rec.Error == null && File.Exists(file) && new FileInfo(file).Length > 0;
            string status = fileOk ? "ok" : "encodefail";
            if (status == "ok") _okCount++; else _failCount++;
            foreach (string ln in lines) Plugin.Log.LogInfo(T + $"MEASURE kind={kind} {ln}");
            Plugin.Log.LogInfo(T + $"SKILLREC_TAKE_END idx={idx} status={status} name={kind} frames={rec.Written} approach=0.00 attack=0.00 " +
                               $"file={(fileOk ? file : "-")}{(rec.Error != null ? " error=" + rec.Error.Replace(' ', '_') : "")} label={kind}");
        }

        // ------------------------------------------------ ステップ

        private IEnumerator MeasureStep(Vector3 pPos, List<string> lines)
        {
            Player p = Player.m_localPlayer;
            SkillState st = SkillSystem.Of(p);
            bool hadStep = st != null && st.Step;
            string prevSlot = st != null ? st.Zxc[ActiveBar.DodgeSlot] : null;
            if (st != null) { st.Step = true; ActiveBar.Set(p, st, ActiveBar.DodgeSlot, PassiveIds.Step); }
            yield return new WaitForSeconds(0.5f);
            lines.Add($"設定 覚えた={(StepCancel.Learned(p) ? 1 : 0)} 連続={(StepChainConfig.On() ? 1 : 0)} 倍率={SkillRecorder.N(StepChainConfig.Fwd())} 窓={SkillRecorder.N(StepChainConfig.Win())}秒");

            // 4つ目は「走りながら後ろへ避けた」形: 体は動く向き（後ろ）へ回り、視線（カメラ）は前のまま。
            // 体の向きで判定していた頃はここが前扱いになり、後ろなのに3倍が掛かっていた（2026-11-22）
            string[] names = { "前", "後ろ", "横", "後ろ（体も後ろ向き）" };
            Vector3[] dirs = { Vector3.right, Vector3.left, Vector3.forward, Vector3.left };   // 向きは +x（右）
            Vector3[] bodyTo = { Vector3.right, Vector3.right, Vector3.right, Vector3.left };
            float[] dist = new float[4];
            for (int i = 0; i < 4; i++)
            {
                p = Player.m_localPlayer;
                PutAt(p, pPos);
                Face(p, Vector3.right);
                yield return new WaitForSeconds(1.5f);   // 続けての窓（1秒）を空けて、毎回「1回目」にする
                p.AddStamina(9999f);
                yield return new WaitForSeconds(0.1f);
                float s0 = p.GetStamina(), sMin = s0;
                Vector3 a = p.transform.position;
                Face(p, Vector3.right);   // 出す直前に視線と体を前へ合わせ直す（待っている間に向きが変わることがある）
                if (bodyTo[i] != Vector3.right) p.transform.rotation = Quaternion.LookRotation(bodyTo[i]);   // 体だけ回す（視線は前のまま）
                Vector3 look0 = _lookYaw(p) * Vector3.forward, body0 = p.transform.forward;
                bool oldBack = Vector3.Dot(body0, dirs[i]) < -0.5f, newBack = Vector3.Dot(look0, dirs[i]) < -0.5f;
                _dodge.Invoke(p, new object[] { dirs[i] });
                float mx = 0f, t0 = Time.time;
                while (Time.time - t0 < 1.2f)
                {
                    mx = Mathf.Max(mx, Flat(p.transform.position - a));
                    sMin = Mathf.Min(sMin, p.GetStamina());
                    yield return null;
                }
                dist[i] = mx;
                lines.Add($"1回 {names[i]} 動いた={SkillRecorder.N(mx)}m スタミナ={SkillRecorder.N(s0 - sMin)} 視線と向きの内積={SkillRecorder.N(Vector3.Dot(look0, dirs[i]))} 体と向きの内積={SkillRecorder.N(Vector3.Dot(body0, dirs[i]))} 旧の判定={(oldBack ? "後ろ" : "前")} 今の判定={(newBack ? "後ろ" : "前")}");
            }
            lines.Add($"比 前÷後ろ={SkillRecorder.N(dist[1] > 0.01f ? dist[0] / dist[1] : 0f)} 横÷後ろ={SkillRecorder.N(dist[1] > 0.01f ? dist[2] / dist[1] : 0f)} 体も後ろ向きの後ろ÷後ろ={SkillRecorder.N(dist[1] > 0.01f ? dist[3] / dist[1] : 0f)}（期待 1.00／前と横は {SkillRecorder.N(StepChainConfig.Fwd())}）");

            // 続けて4回（3回まで・スタミナ 3→5→10・4回目は出ない）。無敵の間はスタミナが減らないので、ここだけ外す
            p = Player.m_localPlayer;
            PutAt(p, pPos - Vector3.right * 6f);
            Face(p, Vector3.right);
            p.SetGodMode(false);
            yield return new WaitForSeconds(1.5f);
            p.AddStamina(9999f);
            yield return new WaitForSeconds(0.1f);
            var chain = new List<string>();
            for (int k = 0; k < 4; k++)
            {
                float s0 = p.GetStamina(), sMin = s0;
                Vector3 a = p.transform.position;
                Face(p, Vector3.right);
                _dodge.Invoke(p, new object[] { Vector3.right });
                float mx = 0f, t0 = Time.time;
                while (Time.time - t0 < 0.5f)
                {
                    mx = Mathf.Max(mx, Flat(p.transform.position - a));
                    sMin = Mathf.Min(sMin, p.GetStamina());
                    yield return null;
                }
                chain.Add($"{k + 1}回目 {SkillRecorder.N(mx)}m/スタミナ{SkillRecorder.N(s0 - sMin)}");
            }
            lines.Add("続けて " + string.Join(" ", chain.ToArray()));
            Player.m_localPlayer?.SetGodMode(true);

            if (st != null)
            {
                st.Step = hadStep;
                ActiveBar.Set(p, st, ActiveBar.DodgeSlot, prevSlot ?? DodgeChoice.Roll);
                SkillSystem.Save(p, st);
            }
        }

        // ------------------------------------------------ 武器術

        private static bool ArtsSpec(string line, out string[] armor, out string weapon, out Skills.SkillType skill)
        {
            switch (line)
            {
                case "sword": armor = new[] { "ArmorBarbarianBronzeHelmetJD", "ArmorBarbarianBronzeChestJD", "ArmorBarbarianBronzeLegsJD" }; weapon = "SwordBronze"; skill = Skills.SkillType.Swords; return true;
                case "fist": armor = new[] { "HelmetRazorback_TW", "ArmorRazorbackChest_TW", "ArmorRazorbackLegs_TW" }; weapon = null; skill = Skills.SkillType.Unarmed; return true;
                case "heavy": armor = new[] { "heavybronzehelm", "heavybronzechest", "heavybronzelegs" }; weapon = "Battleaxe"; skill = Skills.SkillType.Axes; return true;
                case "club": armor = new[] { "ArmorWarriorHelmet", "ArmorWarriorChest", "ArmorWarriorLegs" }; weapon = "MaceBronze"; skill = Skills.SkillType.Clubs; return true;
                default: armor = null; weapon = null; skill = Skills.SkillType.None; return false;
            }
        }

        private IEnumerator MeasureArts(Vector3 pPos, string line, List<string> lines)
        {
            if (!ArtsSpec(line, out string[] armor, out string weapon, out Skills.SkillType skill)) { lines.Add("知らない系統 " + line); yield break; }
            var r = new float[2, 4];   // [なし/あり, 攻撃の秒・スタミナ・ダメージ・防ぐ力]
            for (int phase = 0; phase < 2; phase++)
            {
                Player p = Player.m_localPlayer;
                TakeBackGear(p);
                DespawnFoe();
                yield return new WaitForSeconds(0.5f);
                if (weapon != null)
                {
                    ItemDrop.ItemData w = Give(p, weapon);
                    if (w == null) lines.Add("渡せない " + weapon); else p.EquipItem(w, false);
                }
                if (phase == 1)
                {
                    foreach (string a in armor)
                    {
                        ItemDrop.ItemData it = Give(p, a);
                        if (it == null) lines.Add("渡せない " + a); else p.EquipItem(it, false);
                    }
                }
                yield return new WaitForSeconds(1.5f);   // セット効果が付くのを待つ
                string ses = string.Join("+", p.GetSEMan().GetStatusEffects().Select(e => e.name.Replace("(Clone)", "")).Where(n => n.StartsWith("SE_Everheim_BFL") || n.StartsWith("SE_Everheim_Troll")).ToArray());
                WeaponArts.Kind k = WeaponArts.Active(p);
                float lv = p.GetSkillLevel(skill);

                // 攻撃 3回（毎回1段目から）
                SpawnFoe(pPos + Vector3.right * 1.6f);
                PutAt(p, pPos);
                Face(p, Vector3.right);
                yield return new WaitForSeconds(0.6f);
                float dur = 0f, stam = 0f, dmg = 0f, animSum = 0f, animMax = 0f; int n = 0, animN = 0;
                p.SetGodMode(false);   // 無敵の間はスタミナが減らない（攻撃は自分に当たらない）
                for (int j = 0; j < 3; j++)
                {
                    p = Player.m_localPlayer;
                    p.AddStamina(9999f);
                    yield return new WaitForSeconds(0.15f);
                    float s0 = p.GetStamina(), sMin = s0, h0 = _foe != null ? _foe.GetHealth() : 0f;
                    float t0 = Time.time;
                    if (j == 0) { MeasureSpeedTrace.Events.Clear(); MeasureSpeedTrace.T0 = t0; MeasureSpeedTrace.On = true; }
                    if (!p.StartAttack(null, false)) { MeasureSpeedTrace.On = false; yield return new WaitForSeconds(0.6f); continue; }
                    float lastSp = -1f;
                    while (Time.time - t0 < 4f && (p.InAttack() || Time.time - t0 < 0.1f))
                    {
                        sMin = Mathf.Min(sMin, p.GetStamina());
                        ZSyncAnimation za = _zanim(p);
                        float sp = za != null && _zAnimator(za) != null ? _zAnimator(za).speed : 0f;
                        animSum += sp; animN++; animMax = Mathf.Max(animMax, sp);
                        if (j == 0 && Mathf.Abs(sp - lastSp) > 0.01f) { MeasureSpeedTrace.Add($"{Time.time - t0:0.00}s 実の速さ {sp:0.00}"); lastSp = sp; }
                        yield return null;
                    }
                    if (j == 0) { MeasureSpeedTrace.Add($"{Time.time - t0:0.00}s 攻撃おわり"); MeasureSpeedTrace.On = false; }
                    float d = Time.time - t0;
                    yield return new WaitForSeconds(0.3f);
                    dur += d; stam += s0 - sMin; dmg += h0 - (_foe != null ? _foe.GetHealth() : 0f); n++;
                    yield return new WaitForSeconds(1.2f);   // 連携の窓を空ける
                }
                p.SetGodMode(true);
                if (n > 0) { r[phase, 0] = dur / n; r[phase, 1] = stam / n; r[phase, 2] = dmg / n; }
                string anim = animN > 0 ? $"アニメの速さ 平均{SkillRecorder.N(animSum / animN)}・最大{SkillRecorder.N(animMax)}" : "アニメの速さ -";

                // 遅い受け（パリィにならない時刻）で、受けた瞬間に使われた防ぐ力
                MeasureBlockProbe.Reset();
                MeasureBlockProbe.On = true;
                SkillRecorderPlayerState.ForceBlock = true;
                float tb = Time.time;
                while ((!p.IsBlocking() || _blockTimer(p) < 0f) && Time.time - tb < 0.6f) yield return null;
                yield return new WaitForSeconds(0.6f);
                p.AddStamina(9999f);
                Hit(p, 60f, 20f);
                yield return new WaitForSeconds(0.2f);
                SkillRecorderPlayerState.ForceBlock = false;
                MeasureBlockProbe.On = false;
                r[phase, 3] = MeasureBlockProbe.LastPower;
                float baseBp = MeasureBlockProbe.LastBase;
                float window = Shields.ParryWindow(p);

                // パリィ: 構えて 0.05秒後・0.15秒後に打たれる → 相手がよろめくか
                var parry = new List<string>();
                foreach (float delay in new[] { 0.05f, 0.15f })
                {
                    yield return new WaitForSeconds(1.0f);
                    p = Player.m_localPlayer;
                    p.AddStamina(9999f);
                    SkillRecorderPlayerState.ForceBlock = true;
                    float t1 = Time.time;
                    while ((!p.IsBlocking() || _blockTimer(p) < 0f) && Time.time - t1 < 0.6f) yield return null;
                    yield return new WaitForSeconds(delay);
                    float timer = _blockTimer(p);
                    Hit(p, 15f, 10f);
                    yield return new WaitForSeconds(0.12f);
                    bool stag = _foe != null && _foe.IsStaggering();
                    SkillRecorderPlayerState.ForceBlock = false;
                    parry.Add($"{SkillRecorder.N(delay)}秒(実 {SkillRecorder.N(timer)})={(stag ? "パリィ" : "受け")}");
                    yield return new WaitForSeconds(1.5f);   // 相手のよろめきが終わるのを待つ
                }

                lines.Add($"{(phase == 0 ? "なし" : "あり")} 速さの経過（1回目） " + string.Join(" / ", MeasureSpeedTrace.Events.ToArray()));
                lines.Add($"{(phase == 0 ? "なし" : "あり")} 術={k} 効果={(ses.Length > 0 ? ses : "-")} スキル={SkillRecorder.N(lv)} " +
                          $"攻撃の秒={SkillRecorder.N(r[phase, 0])}（{anim}） 攻撃のスタミナ={SkillRecorder.N(r[phase, 1])} ダメージ={SkillRecorder.N(r[phase, 2])} " +
                          $"防ぐ力={SkillRecorder.N(r[phase, 3])}（武器の元 {SkillRecorder.N(baseBp)}） 受付={SkillRecorder.N(window)}秒 パリィ {string.Join(" ", parry.ToArray())}");
                DespawnFoe();
            }
            string Ratio(int c) => r[0, c] > 0.001f ? SkillRecorder.N(r[1, c] / r[0, c]) : "-";
            lines.Add($"比 攻撃の秒={Ratio(0)} 攻撃のスタミナ={Ratio(1)} ダメージ={Ratio(2)} 防ぐ力={Ratio(3)}（差 {SkillRecorder.N(r[1, 3] - r[0, 3])}）");
            TakeBackGear(Player.m_localPlayer);
        }
    }

    /// <summary>測る回の間だけ、手元のプレイヤーのアニメの速さを「いつ・誰が・何に」書き換えたかを控える（攻撃の速さが一部の区間で掛かっていない件）。</summary>
    internal static class MeasureSpeedTrace
    {
        internal static bool On;
        internal static float T0;
        internal static readonly List<string> Events = new List<string>();
        private static readonly AccessTools.FieldRef<Character, ZSyncAnimation> Zanim = AccessTools.FieldRefAccess<Character, ZSyncAnimation>("m_zanim");
        internal static void Add(string s) { if (Events.Count < 40) Events.Add(s); }
        internal static bool Mine(ZSyncAnimation z) => On && Player.m_localPlayer != null && z != null && ReferenceEquals(Zanim(Player.m_localPlayer), z);
        internal static string Caller()
        {
            var parts = new List<string>();
            for (int i = 2; i <= 4; i++)
            {
                var m = new System.Diagnostics.StackFrame(i, false).GetMethod();
                if (m == null) break;
                parts.Add((m.DeclaringType != null ? m.DeclaringType.Name + "." : "") + m.Name);
            }
            return string.Join("<", parts.ToArray());
        }
    }

    [HarmonyPatch(typeof(ZSyncAnimation), nameof(ZSyncAnimation.SetSpeed))]
    internal static class MeasureSpeedTrace_SetSpeed
    {
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(ZSyncAnimation __instance, float speed)
        {
            if (!MeasureSpeedTrace.Mine(__instance)) return;
            MeasureSpeedTrace.Add($"{Time.time - MeasureSpeedTrace.T0:0.00}s SetSpeed {speed:0.00} ← {MeasureSpeedTrace.Caller()}");
        }
    }

    [HarmonyPatch(typeof(CharacterAnimEvent), nameof(CharacterAnimEvent.Speed))]
    internal static class MeasureSpeedTrace_Event
    {
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(Character ___m_character, float speedScale)
        {
            if (!MeasureSpeedTrace.On || ___m_character == null || ___m_character != Player.m_localPlayer) return;
            MeasureSpeedTrace.Add($"{Time.time - MeasureSpeedTrace.T0:0.00}s 合図Speed {speedScale:0.00}");
        }
    }

    /// <summary>測る回の間だけ、受けた瞬間（武器術の前置きが値を変えた後）の防ぐ力を控える。</summary>
    [HarmonyPatch(typeof(Humanoid), "BlockAttack")]
    internal static class MeasureBlockProbe
    {
        internal static bool On;
        internal static float LastPower = -1f, LastBase = -1f;
        private static readonly Func<Humanoid, ItemDrop.ItemData> Blocker =
            AccessTools.MethodDelegate<Func<Humanoid, ItemDrop.ItemData>>(AccessTools.Method(typeof(Humanoid), "GetCurrentBlocker"));

        internal static void Reset() { LastPower = -1f; LastBase = -1f; }

        [HarmonyPriority(Priority.Last)]
        private static void Prefix(Humanoid __instance)
        {
            if (!On || __instance == null || __instance != Player.m_localPlayer) return;
            try
            {
                ItemDrop.ItemData b = Blocker(__instance);
                if (b?.m_shared == null) return;
                LastBase = b.m_shared.m_blockPower;
                LastPower = b.GetBlockPower(__instance.GetSkillFactor(Skills.SkillType.Blocking));
            }
            catch (Exception e) { FirstN.Log("meas_block", 3, "[Everheim/録画] 防ぐ力を控えられない: " + e.Message); }
        }
    }
}
