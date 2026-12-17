using System.Collections;
using System.IO;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 録画（94_SkillRecorder）の「武器の振り」の回（2026-11-14 作者「専用サーバーで録画とってきて。」・両手剣の4つの型 docs/design/greatsword_classes.md）。
    /// 依頼の行は `take=Player|attack|wpn_<武器の prefab>`（横から）か `wpnb_<prefab>`（後ろから・ゲームのカメラの向き）。
    ///   python tools/skill_rec.py --only Player:wpn_THSwordKrom,Player:wpnb_THSwordKrom
    /// 武器を持たせて、左クリックを押しっぱなしにした形で連撃を最後の段まで振らせ、続けて構え（ガード）を1.5秒見せる。
    /// 🔴 検証専用。録画が有効（94_SkillRecorder Enabled）なときだけ動く（SkillRecorderPlayer.cs の入口から呼ばれる）。
    /// </summary>
    internal sealed partial class SkillRecorderHost
    {
        private static readonly HarmonyLib.AccessTools.FieldRef<VisEquipment, GameObject> RightItem =
            HarmonyLib.AccessTools.FieldRefAccess<VisEquipment, GameObject>("m_rightItemInstance");

        /// <summary>刃の向き（体の向きに対する）と右手の位置を1フレーム1行で出す（手で付ける動きの、刃の軸を割り出すため・2026-11-15）。
        /// 刃の軸＝武器の見た目の境界箱で一番長い軸のうち、握り（付け根）から遠い側。</summary>
        private static void LogBlade(Player p, int level, string outDir)
        {
            try
            {
                GameObject w = RightItem(p.GetComponent<VisEquipment>());
                Animator an = p.GetComponentInChildren<Animator>();
                if (w == null || an == null) return;
                Transform hand = an.GetBoneTransform(HumanBodyBones.RightHand);
                Bounds lb = new Bounds(Vector3.zero, Vector3.zero);
                bool any = false;
                foreach (MeshFilter mf in w.GetComponentsInChildren<MeshFilter>())
                {
                    if (mf.sharedMesh == null) continue;
                    Bounds mb = mf.sharedMesh.bounds;
                    for (int i = 0; i < 8; i++)
                    {
                        Vector3 c = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                        Vector3 q = w.transform.InverseTransformPoint(mf.transform.TransformPoint(c));
                        if (!any) { lb = new Bounds(q, Vector3.zero); any = true; } else lb.Encapsulate(q);
                    }
                }
                if (!any) return;
                Vector3 sz = lb.size;
                Vector3 ax = sz.x >= sz.y && sz.x >= sz.z ? Vector3.right : (sz.y >= sz.z ? Vector3.up : Vector3.forward);
                float far = Vector3.Dot(lb.max, ax), near = Vector3.Dot(lb.min, ax);
                if (Mathf.Abs(near) > Mathf.Abs(far)) ax = -ax;
                SkillRecorderRigDump.Dump(p, w, ax, outDir);
                Vector3 dir = p.transform.InverseTransformDirection(w.transform.TransformDirection(ax)).normalized;
                Vector3 hp = p.transform.InverseTransformPoint(hand != null ? hand.position : w.transform.position);
                AnimatorStateInfo st = an.GetCurrentAnimatorStateInfo(0);
                Plugin.Log.LogInfo(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "BLADE lv={0} st={1} nt={2:0.000} dir={3:0.000},{4:0.000},{5:0.000} hand={6:0.000},{7:0.000},{8:0.000} axis={9}",
                    level, st.shortNameHash, st.normalizedTime, dir.x, dir.y, dir.z, hp.x, hp.y, hp.z, ax));
            }
            catch (System.Exception) { }
        }

        /// <summary>自作の動き（PlayerMotion の定義）を名前で順に鳴らして録る。`pmf_<武器>~<動き>+<動き>`（f 正面・s 横・b 後ろ・h 一人称・武器 none で素手）。
        /// 武器の設定（WAAM の yml）を書き換えずに、動画から移した動きを確かめるため（2026-11-15・tools/mocap）。</summary>
        private IEnumerator MotionPlayTake(Plan plan, TakeSpec s, int idx)
        {
            Player p = Player.m_localPlayer;
            string kind = s.Arg;
            char view = kind[2];
            string rest = kind.Substring(4);
            int tl = rest.IndexOf('~');
            string prefab = tl >= 0 ? rest.Substring(0, tl) : "none";
            string[] names = (tl >= 0 ? rest.Substring(tl + 1) : rest).Split(new[] { '+' }, System.StringSplitOptions.RemoveEmptyEntries);
            string label = (view == 'f' ? "正面_" : view == 'b' ? "後ろ_" : view == 'h' ? "一人称_" : "横_") + string.Join("+", names);
            string file = Path.Combine(plan.Out, $"{idx:00}_Player_{label}.mp4");
            Vector3 pPos = _origin + new Vector3(-1.2f, 0.2f, 0f);
            SkillRecorderPlayerState.ForceBlock = false;
            TakeBackGear(p);
            yield return new WaitForSeconds(0.3f);
            PutAt(p, pPos);
            Face(p, Vector3.right);
            if (prefab != "none")
            {
                ItemDrop.ItemData it = Give(p, prefab);
                if (it != null) p.EquipItem(it, false);
            }
            yield return new WaitForSeconds(0.8f);
            PutAt(p, pPos);
            Face(p, Vector3.right);
            yield return new WaitForSeconds(0.2f);
            SkillRecorder.Cam = view == 'b' ? new SkillRecorder.CamPlan { Side = Vector3.left, Dist = 4.0f, Up = 1.2f, LookUp = 0.3f, A = p, B = p }
                : view == 'f' ? new SkillRecorder.CamPlan { Side = Vector3.right, Dist = 4.5f, Up = 0.4f, LookUp = 0.1f, A = p, B = p }
                : view == 'h' ? new SkillRecorder.CamPlan { HeadOf = p, Fov = SkillRecorderConfig.HeadFov != null ? SkillRecorderConfig.HeadFov.Value : 70f, A = p, B = p }
                : new SkillRecorder.CamPlan { Side = Vector3.forward, Dist = 4.5f, Up = 0.6f, LookUp = 0.2f, A = p, B = p };
            var rec = new Rec(plan.W, plan.H, plan.Fps, Mathf.Max(1, Mathf.RoundToInt(plan.Pre * plan.Fps)), plan.Ffmpeg, plan.Crf, file);
            SkillRecorder.Current = rec;
            Plugin.Log.LogInfo(T + $"SKILLREC_TAKE_BEGIN idx={idx} boss=Player kind=player name={label} label={label}");
            // 🔴 攻撃をしていない間は、操作側（カメラの見る向き）が毎コマ体の向きを上書きする（2026-11-15 に横向きで録れた）→ 毎コマ +X へ向け直す
            float tw = Time.time;
            while (Time.time - tw < plan.Pre) { Face(p, Vector3.right); yield return null; }
            rec.StartStreaming();
            ZSyncAnimation z = p.GetComponent<ZSyncAnimation>();
            string played = "";
            foreach (string n in names)
            {
                float len = PlayerMotion.ClipLength(n);
                if (z == null || len <= 0f) { Plugin.Log.LogInfo(T + $"PMPLAY 無い動き={n}"); continue; }
                Face(p, Vector3.right);
                z.SetTrigger(PlayerMotion.TriggerPrefix + n);
                played += (played.Length > 0 ? "," : "") + n;
                float t1 = Time.time;
                while (Time.time - t1 < len * 0.7f + 0.05f) { Face(p, Vector3.right); yield return null; }
            }
            tw = Time.time;
            while (Time.time - tw < 0.6f + plan.Tail) { Face(p, Vector3.right); yield return null; }
            SkillRecorder.Current = null;
            rec.Close(true);
            bool fileOk = rec.Error == null && File.Exists(file) && new FileInfo(file).Length > 0;
            if (fileOk) _okCount++; else _failCount++;
            Plugin.Log.LogInfo(T + $"PMPLAY 鳴らした={played} 武器={prefab}");
            Plugin.Log.LogInfo(T + $"SKILLREC_TAKE_END idx={idx} status={(fileOk ? "ok" : "encodefail")} name={label} frames={rec.Written} approach=0.00 attack=0.00 " +
                               $"file={(fileOk ? file : "-")}{(rec.Error != null ? " error=" + rec.Error.Replace(' ', '_') : "")} label={label}");
        }

        private IEnumerator WeaponComboTake(Plan plan, TakeSpec s, int idx)
        {
            Player p = Player.m_localPlayer;
            string kind = s.Arg;
            bool back = kind.StartsWith("wpnb_"), front = kind.StartsWith("wpnf_"), head = kind.StartsWith("wpnh_");
            string prefab = kind.Substring(kind.IndexOf('_') + 1);
            string label = (back ? "後ろ_" : front ? "正面_" : head ? "一人称_" : "横_") + prefab;
            string file = Path.Combine(plan.Out, $"{idx:00}_Player_{label}.mp4");
            Vector3 pPos = _origin + new Vector3(-1.2f, 0.2f, 0f);

            SkillRecorderPlayerState.ForceBlock = false;
            TakeBackGear(p);
            yield return new WaitForSeconds(0.3f);
            PutAt(p, pPos);
            Face(p, Vector3.right);
            ItemDrop.ItemData it = Give(p, prefab);
            if (it == null)
            {
                _failCount++;
                Plugin.Log.LogInfo(T + $"SKILLREC_TAKE_END idx={idx} status=unknown name={label}");
                yield break;
            }
            p.EquipItem(it, false);
            yield return new WaitForSeconds(0.8f);
            PutAt(p, pPos);
            Face(p, Vector3.right);
            p.AddStamina(9999f);
            yield return new WaitForSeconds(0.2f);

            // 正面＝動画から読み取る試験（mocap の往復）用、一人称＝DaD の一人称の映像と刃の線を比べる用（2026-11-15）
            SkillRecorder.Cam = back
                ? new SkillRecorder.CamPlan { Side = Vector3.left, Dist = 4.0f, Up = 1.2f, LookUp = 0.3f, A = p, B = p }
                : front ? new SkillRecorder.CamPlan { Side = Vector3.right, Dist = 4.5f, Up = 0.4f, LookUp = 0.1f, A = p, B = p }
                : head ? new SkillRecorder.CamPlan { HeadOf = p, Fov = SkillRecorderConfig.HeadFov != null ? SkillRecorderConfig.HeadFov.Value : 70f, A = p, B = p }
                : new SkillRecorder.CamPlan { Side = Vector3.forward, Dist = 4.5f, Up = 0.6f, LookUp = 0.2f, A = p, B = p };
            var rec = new Rec(plan.W, plan.H, plan.Fps, Mathf.Max(1, Mathf.RoundToInt(plan.Pre * plan.Fps)), plan.Ffmpeg, plan.Crf, file);
            SkillRecorder.Current = rec;
            Plugin.Log.LogInfo(T + $"SKILLREC_TAKE_BEGIN idx={idx} boss=Player kind=player name={label} label={label}");
            yield return new WaitForSeconds(plan.Pre);
            rec.StartStreaming();

            // 左クリックを押しっぱなしにした形: 毎フレーム攻撃を頼む（つなげられる時だけ次の段が始まる）。段が始まった回数を数える
            int levels = it.m_shared.m_attack.m_attackChainLevels;
            int started = 0;
            string anims = "";
            float t0 = Time.time, quiet = -1f;
            Attack last = null;
            while (Time.time - t0 < 8f)
            {
                p.AddStamina(9999f);
                if (started < Mathf.Max(1, levels) && p.StartAttack(null, false))
                {
                    Attack a = CustomAttack.Current(p);
                    if (a != null && a != last) { started++; last = a; anims += (anims.Length > 0 ? "," : "") + a.m_attackAnimation; }
                }
                LogBlade(p, started, plan.Out);
                if (p.InAttack()) quiet = -1f;
                else if (started >= Mathf.Max(1, levels))
                {
                    if (quiet < 0f) quiet = Time.time;
                    else if (Time.time - quiet >= 0.3f) break;
                }
                yield return null;
            }
            // 構え（ガード）を見せる
            SkillRecorderPlayerState.ForceBlock = true;
            yield return new WaitForSeconds(1.5f);
            SkillRecorderPlayerState.ForceBlock = false;

            yield return new WaitForSeconds(plan.Tail);
            SkillRecorder.Current = null;
            rec.Close(true);
            bool fileOk = rec.Error == null && File.Exists(file) && new FileInfo(file).Length > 0;
            if (fileOk) _okCount++; else _failCount++;
            Plugin.Log.LogInfo(T + $"PLAYERTEST kind={label} 段の数={levels} 始まった段={started} 動き={anims}");
            Plugin.Log.LogInfo(T + $"SKILLREC_TAKE_END idx={idx} status={(fileOk ? "ok" : "encodefail")} name={label} frames={rec.Written} approach=0.00 attack=0.00 " +
                               $"file={(fileOk ? file : "-")}{(rec.Error != null ? " error=" + rec.Error.Replace(' ', '_') : "")} label={label}");
        }
    }
}
