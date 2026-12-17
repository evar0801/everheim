using System.Collections;
using System.Globalization;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 録画（94_SkillRecorder）の「魔法を溜めて撃つ」の回（2026-11-23・MagicCharge.cs）。
    /// 依頼の行は `take=Player|attack|mcs_<杖の prefab>[~<込める呪文の prefab>]`（横から）・`mcf_`（正面）・`mcb_`（後ろ＝ゲームのカメラの向き）。
    ///   python tools/skill_rec.py --only Player:mcf_StaffFireball,Player:mcs_StaffFireball
    /// 流れ: ①立ったまま溜め切って少し保ち、離して撃つ ②歩きながら溜めて、離して撃つ ③副次攻撃があれば撃つ。
    /// ログ（MCTEST）: 溜め切るまでの実測の秒・式からの見込み・構えのステートに居たか・杖の光・副次攻撃が始まったか。
    /// 🔴 検証専用。録画が有効（94_SkillRecorder Enabled）なときだけ動く。
    /// </summary>
    internal static class SkillRecorderMagicChargeState
    {
        internal static bool ForceAttackHold;
        /// <summary>次の1回だけ「押した瞬間」も足す（台本の attackhold on＝本物のマウスを押したのと同じ並び。2026-11-27）。</summary>
        internal static bool ForceAttackDown;
        internal static bool ForceBlockHold;
        internal static bool ForceMove;
        internal static Vector3 Move;
    }

    [HarmonyPatch(typeof(Player), nameof(Player.SetControls))]
    public static class Player_SetControls_SkillRecorderMagicCharge
    {
        private static void Prefix(Player __instance, ref Vector3 movedir, ref bool attack, ref bool attackHold, ref bool block, ref bool blockHold)
        {
            if (__instance != Player.m_localPlayer) return;
            if (SkillRecorderMagicChargeState.ForceAttackHold) { attack = false; attackHold = true; }
            // 台本の press Mouse0 はゲーム本体の攻撃の入力（ZInput の Attack）に届かない（TestInput は自前の画面だけが読む）。
            // 本物のマウスと同じく、押した最初のこまに attack（押した瞬間）、以後は attackHold を送る（2026-11-27 の E2E で bare_cast_motion が一度も撃てていなかった）
            if (SkillRecorderMagicChargeState.ForceAttackDown) { attack = true; attackHold = true; SkillRecorderMagicChargeState.ForceAttackDown = false; }
            if (SkillRecorderMagicChargeState.ForceBlockHold) { block = false; blockHold = true; }
            if (SkillRecorderMagicChargeState.ForceMove) movedir = SkillRecorderMagicChargeState.Move;
        }
    }

    internal sealed partial class SkillRecorderHost
    {
        private static readonly System.Reflection.MethodInfo _setMaxEitr = AccessTools.Method(typeof(Player), "SetMaxEitr");

        private static void FillEitr(Player p)
        {
            try
            {
                if (p.GetMaxEitr() < 150f && _setMaxEitr != null) _setMaxEitr.Invoke(p, new object[] { 200f, false });
                p.AddEitr(999f);
                p.AddStamina(9999f);
            }
            catch (System.Exception) { }
        }

        /// <summary>MagicRevamp の「魔法の防具を着ていないと杖を装備できない」（Equip Restriction）を、録画の回の間だけ外す（試験キャラは裸）。戻すための元の値を返す。</summary>
        private static System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<BepInEx.Configuration.ConfigEntryBase, object>> LiftEquipRestriction()
        {
            var saved = new System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<BepInEx.Configuration.ConfigEntryBase, object>>();
            try
            {
                foreach (var pi in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
                {
                    if (pi.Instance == null || pi.Metadata.GUID.IndexOf("MagicRevamp", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                    foreach (var def in pi.Instance.Config.Keys)
                    {
                        if (def.Key != "Equip Restriction") continue;
                        BepInEx.Configuration.ConfigEntryBase e = pi.Instance.Config[def];
                        saved.Add(new System.Collections.Generic.KeyValuePair<BepInEx.Configuration.ConfigEntryBase, object>(e, e.BoxedValue));
                        if (e.SettingType.IsEnum) e.BoxedValue = System.Enum.Parse(e.SettingType, "Off");
                        else if (e.SettingType == typeof(bool)) e.BoxedValue = false;
                    }
                }
            }
            catch (System.Exception ex) { Plugin.Log.LogInfo(T + "MCTEST 装備の決まりを外せなかった: " + ex.Message); }
            return saved;
        }

        private IEnumerator MagicChargeTake(Plan plan, TakeSpec s, int idx)
        {
            Player p = Player.m_localPlayer;
            string kind = s.Arg;
            char view = kind[2];
            string rest = kind.Substring(4);
            int tl = rest.IndexOf('~');
            string prefab = tl >= 0 ? rest.Substring(0, tl) : rest;
            string ammoName = tl >= 0 ? rest.Substring(tl + 1) : "";
            string label = (view == 'f' ? "正面_" : view == 'b' ? "後ろ_" : "横_") + "溜め_" + prefab + (ammoName.Length > 0 ? "_" + ammoName : "");
            string file = Path.Combine(plan.Out, $"{idx:00}_Player_{label}.mp4");
            Vector3 pPos = _origin + new Vector3(-1.2f, 0.2f, 0f);

            SkillRecorderPlayerState.ForceBlock = false;
            SkillRecorderMagicChargeState.ForceAttackHold = false;
            SkillRecorderMagicChargeState.ForceMove = false;
            TakeBackGear(p);
            yield return new WaitForSeconds(0.3f);
            PutAt(p, pPos);
            Face(p, Vector3.right);
            var restriction = LiftEquipRestriction();
            yield return null;
            ItemDrop.ItemData it = Give(p, prefab);
            if (it == null)
            {
                foreach (var kv in restriction) kv.Key.BoxedValue = kv.Value;
                _failCount++;
                Plugin.Log.LogInfo(T + $"SKILLREC_TAKE_END idx={idx} status=unknown name={label}");
                yield break;
            }
            p.EquipItem(it, false);
            if (ammoName.Length > 0)
            {
                ItemDrop.ItemData am = Give(p, ammoName);
                if (am != null) { am.m_stack = 20; p.EquipItem(am, false); }
            }
            yield return new WaitForSeconds(1.2f);
            PutAt(p, pPos);
            Face(p, Vector3.right);
            FillEitr(p);
            yield return new WaitForSeconds(0.2f);

            SkillRecorder.Cam = view == 'b' ? new SkillRecorder.CamPlan { Side = Vector3.left, Dist = 4.0f, Up = 1.2f, LookUp = 0.3f, A = p, B = p }
                : view == 'f' ? new SkillRecorder.CamPlan { Side = Vector3.right, Dist = 4.0f, Up = 0.5f, LookUp = 0.2f, A = p, B = p }
                : new SkillRecorder.CamPlan { Side = Vector3.forward, Dist = 4.0f, Up = 0.6f, LookUp = 0.2f, A = p, B = p };
            var rec = new Rec(plan.W, plan.H, plan.Fps, Mathf.Max(1, Mathf.RoundToInt(plan.Pre * plan.Fps)), plan.Ffmpeg, plan.Crf, file);
            SkillRecorder.Current = rec;
            Plugin.Log.LogInfo(T + $"SKILLREC_TAKE_BEGIN idx={idx} boss=Player kind=player name={label} label={label}");
            float tw = Time.time;
            while (Time.time - tw < plan.Pre) { Face(p, Vector3.right); yield return null; }
            rec.StartStreaming();

            Animator an = p.GetComponentInChildren<Animator>();
            int layer = an != null ? an.GetLayerIndex(MagicChargePose.Layer) : -1;
            int startHash = Animator.StringToHash(MagicChargePose.Layer + ".staff_charge_start");
            bool charged = MagicCharge.IsCharged(it);
            float skill = p.GetSkillFactor(it.m_shared.m_skillType);
            GameObject ammoPf = ammoName.Length > 0 && ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(ammoName) : null;
            float mult = ammoPf != null ? MagicCharge.SpellMultiplierOf(ammoPf.GetComponent<ItemDrop>().m_itemData.m_shared, ammoName) : 1f;
            float expect = Mathf.Lerp(it.m_shared.m_attack.m_drawDurationMin, it.m_shared.m_attack.m_drawDurationMin * 0.2f, skill) * mult;

            // ① 立ったまま溜め切って 1秒保ち、離す
            float full = -1f, inPose = 0f, total = 0f, eitr0 = p.GetEitr();
            bool glow = false;
            SkillRecorderMagicChargeState.ForceAttackHold = true;
            float t0 = Time.time;
            float holdFor = Mathf.Max(3f, expect + 1.2f);
            while (Time.time - t0 < holdFor)
            {
                Face(p, Vector3.right);
                if (p.GetMaxEitr() < 150f) FillEitr(p);
                float pct = p.GetAttackDrawPercentage();
                if (full < 0f && pct >= 1f) full = Time.time - t0;
                total += Time.deltaTime;
                if (layer >= 0 && an.GetCurrentAnimatorStateInfo(layer).fullPathHash == startHash) inPose += Time.deltaTime;
                if (!glow && p.GetComponentInChildren<Light>() != null)
                    foreach (Light l in p.GetComponentsInChildren<Light>()) if (l.gameObject.name == "ev_magiccharge_glow" && l.intensity > 0.5f) glow = true;
                yield return null;
            }
            float eitrDrain = eitr0 - p.GetEitr();
            SkillRecorderMagicChargeState.ForceAttackHold = false;
            yield return null;
            yield return null;
            Attack a1 = CustomAttack.Current(p);
            string fired1 = p.InAttack() || a1 != null ? (a1 != null ? a1.m_attackAnimation : "attack") : "-";
            float tq = Time.time;
            while (Time.time - tq < 1.8f) { Face(p, Vector3.right); yield return null; }

            // ② 歩きながら溜めて、離す
            FillEitr(p);
            SkillRecorderMagicChargeState.Move = Vector3.forward;
            SkillRecorderMagicChargeState.ForceMove = true;
            SkillRecorderMagicChargeState.ForceAttackHold = true;
            Vector3 w0 = p.transform.position;
            t0 = Time.time;
            while (Time.time - t0 < Mathf.Min(4f, expect + 0.8f)) { if (p.GetMaxEitr() < 150f) FillEitr(p); yield return null; }
            float walked = Vector3.Distance(w0, p.transform.position);
            float walkPct = p.GetAttackDrawPercentage();
            SkillRecorderMagicChargeState.ForceAttackHold = false;
            yield return new WaitForSeconds(0.5f);
            SkillRecorderMagicChargeState.ForceMove = false;
            yield return new WaitForSeconds(1.3f);

            // ③ 副次攻撃
            string sec = "無い";
            if (it.HaveSecondaryAttack())
            {
                FillEitr(p);
                bool ok = p.StartAttack(null, true);
                Attack a2 = CustomAttack.Current(p);
                sec = ok ? "始まった(" + (a2 != null ? a2.m_attackAnimation : "?") + ")" : "始まらない";
                yield return new WaitForSeconds(2.0f);
            }

            yield return new WaitForSeconds(plan.Tail);
            SkillRecorder.Current = null;
            rec.Close(true);
            foreach (var kv in restriction) kv.Key.BoxedValue = kv.Value;
            bool held = p.GetCurrentWeapon() == it;
            bool fileOk = rec.Error == null && File.Exists(file) && new FileInfo(file).Length > 0;
            if (fileOk) _okCount++; else _failCount++;
            Plugin.Log.LogInfo(T + string.Format(CultureInfo.InvariantCulture,
                "MCTEST 持てた=" + (held ? 1 : 0) + " 杖={0} 呪文={1} 溜めの品={2} スキル={3:0.00} 見込み={4:0.00}秒 実測={5:0.00}秒 構えに居た割合={6:0.00} 光={7} 溜め中のエイトル={8:0.0} 撃った動き={9} 歩いた距離={10:0.0}m 歩き中の溜め={11:0.00} 副次={12}",
                prefab, ammoName.Length > 0 ? ammoName : "-", charged ? 1 : 0, skill, expect, full, total > 0f ? inPose / total : 0f, glow ? 1 : 0, eitrDrain, fired1, walked, walkPct, sec));
            Plugin.Log.LogInfo(T + $"SKILLREC_TAKE_END idx={idx} status={(fileOk ? "ok" : "encodefail")} name={label} frames={rec.Written} approach=0.00 attack=0.00 " +
                               $"file={(fileOk ? file : "-")}{(rec.Error != null ? " error=" + rec.Error.Replace(' ', '_') : "")} label={label}");
        }
    }

    /// <summary>
    /// ガードと溜めの重なりを測る（2026-11-26・MagicCharge.cs の MagicGuardPriority）。devcommands のときだけ。
    ///   everheim_mcguard &lt;0|1&gt; [#名前]   1＝今の作り（MagicOverGuard=true）／0＝前の作り（false・比べる相手で INFO）
    /// 流れ: ①ガードだけ 1秒（ガードが立つか）②ガードと攻撃を同時に 2秒（ガードが立ったこま・溜めていたこまの割合・staff_charging と blocking の上下の回数）
    ///   ③攻撃だけ離す（撃って、攻撃が終わったらガードへ戻るか）。結果はログの1行「MCGUARD PASS|FAIL|INFO …」。
    /// 🔴 検証専用。設定は測る間だけ変えて元へ戻す。持っている杖は先に everheim_magicfix give で持たせる。
    /// </summary>
    internal static class MagicGuardProbe
    {
        internal const string Tag = "MCGUARD";
        private static bool _busy;
        private static readonly int ChargingHash = Animator.StringToHash(MagicChargePose.BoolName);
        private static readonly int BlockingHash = Animator.StringToHash("blocking");

        internal static void Install()
        {
            new Terminal.ConsoleCommand("everheim_mcguard", "<0|1> [#名前] 溜めの杖でガードと溜めを同時に押したときを測る（検証用）", args =>
            {
                if (!(Terminal.m_cheat || Player.m_debugMode)) { args.Context.AddString("devcommands のときだけ使える"); return; }
                Player p = Player.m_localPlayer;
                if (p == null || args.Length < 2) { args.Context.AddString("everheim_mcguard <0|1> [#名前]"); return; }
                string mark = "";
                for (int i = 2; i < args.Length; i++) if (args[i].StartsWith("#")) mark = "@" + args[i].Substring(1) + " ";
                if (_busy) { Plugin.Log.LogInfo(Tag + " " + mark + "INFO 測っている途中（断った）"); return; }
                p.StartCoroutine(Run(p, args[1] == "1", mark));
            });
        }

        private static void Fill(Player p)
        {
            try { p.AddEitr(999f); p.AddStamina(9999f); } catch (System.Exception) { }
        }

        private static IEnumerator Run(Player p, bool fix, string mark)
        {
            _busy = true;
            bool keep = MagicChargeConfig.MagicOverGuard.Value;
            MagicChargeConfig.MagicOverGuard.Value = fix;
            ItemDrop.ItemData w = p.GetCurrentWeapon();
            string wn = w?.m_dropPrefab != null ? w.m_dropPrefab.name : "?";
            Animator an = p.GetComponentInChildren<Animator>();
            int blockFrames = 0, drawFrames = 0, frames = 0, chargeFlips = 0, blockFlips = 0;
            bool guardOk = false, guardBack = false;
            try
            {
                if (!MagicCharge.IsCharged(w) || an == null)
                {
                    Plugin.Log.LogInfo($"{Tag} {mark}FAIL 溜めの杖を持っていない（{wn}）");
                    yield break;
                }
                // ① ガードだけ
                SkillRecorderMagicChargeState.ForceBlockHold = true;
                float t0 = Time.time;
                while (Time.time - t0 < 1.0f) { Fill(p); yield return null; }
                guardOk = p.IsBlocking();
                // ② ガードと攻撃を同時に
                SkillRecorderMagicChargeState.ForceAttackHold = true;
                t0 = Time.time;
                bool lastC = an.GetBool(ChargingHash), lastB = an.GetBool(BlockingHash);
                // 重いこま（3〜5 fps）でも数えるこまを 20 以上にする: 2 秒たち 20 こま数えるまで、長くて 8 秒まで押し続ける
                // （2026-11-27 の E2E 2回目は湿地の重い所で起動し、2 秒で 9 こましか数えられず、ほかの値は全部合っていたのに落ちた）
                while (Time.time - t0 < 2.0f || (frames < 20 && Time.time - t0 < 8.0f))
                {
                    Fill(p);
                    yield return null;
                    bool c = an.GetBool(ChargingHash), b = an.GetBool(BlockingHash);
                    if (c != lastC) chargeFlips++;
                    if (b != lastB) blockFlips++;
                    lastC = c; lastB = b;
                    if (Time.time - t0 < 0.3f) continue;   // 押した直後の移り（ガードを下ろす・構えに入る）は数えない
                    frames++;
                    if (p.IsBlocking()) blockFrames++;
                    if (MagicCharge.DrawTime(p) > 0f) drawFrames++;
                }
                // ③ 攻撃だけ離す（撃つ）→ 攻撃が終わったらガードへ戻るか
                SkillRecorderMagicChargeState.ForceAttackHold = false;
                t0 = Time.time;
                while (Time.time - t0 < 2.0f) { Fill(p); yield return null; }
                guardBack = p.IsBlocking();
            }
            finally
            {
                SkillRecorderMagicChargeState.ForceAttackHold = false;
                SkillRecorderMagicChargeState.ForceBlockHold = false;
                MagicChargeConfig.MagicOverGuard.Value = keep;
                _busy = false;
            }
            float drawFrac = frames > 0 ? drawFrames / (float)frames : 0f;
            bool ok = guardOk && frames >= 20 && blockFrames == 0 && drawFrac >= 0.9f && chargeFlips <= 1 && blockFlips <= 1 && guardBack;
            string verdict = !fix ? "INFO" : ok ? "PASS" : "FAIL";
            Plugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture,
                "{0} {1}{2} fix={3} {4} ガードだけで立った={5} 同時押しでガードが立ったこま={6}/{7} 溜めていた割合={8:0.00} staff_charging の上下={9} blocking の上下={10} 離した後ガードへ戻った={11}",
                Tag, mark, verdict, fix ? 1 : 0, wn, guardOk ? 1 : 0, blockFrames, frames, drawFrac, chargeFlips, blockFlips, guardBack ? 1 : 0));
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    public static class Terminal_InitTerminal_MagicGuardProbe
    {
        private static void Postfix()
        {
            try { MagicGuardProbe.Install(); }
            catch (System.Exception e) { FirstN.Log("mcguard_cmd", 3, $"{MagicGuardProbe.Tag} コマンドの登録で落ちた: {e.Message}"); }
        }
    }
}
