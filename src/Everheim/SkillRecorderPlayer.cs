using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 録画（94_SkillRecorder）の「プレイヤーの技」の回（2026-11-14 作者「まとめて試験する」）。
    /// 兜割・シールドバッシュ・かみ合いのよろけ・ジャストパリィ・大盾の受けは、手元のプレイヤーが出す技なので、
    /// 画面の無い専用サーバー（combat_probe）では出せない。録画の使い捨てワールドの中で、手元のプレイヤーに出させて録り、
    /// 数字（自分と相手の動いた距離・相手の体力の減り・スタミナ）を `PLAYERTEST` の行に残す。
    /// 依頼の行は `take=Player|attack|<種類>`（`python tools/skill_rec.py --only Player:kabutowari,Player:bash,...`）。
    /// 種類: kabutowari（跳んで戦斧）・kabutowari_ground（地上で戦斧＝ふつうの攻撃になるはず）・bash・bashparry・
    ///       noblock（構えずに打たれる＝押される比べ）・parry（ふつうの盾のジャストパリィ）・block_late（ふつうの盾の遅い受け＝押される比べ）・tower（大盾の遅い受け）・twohand_parry（戦斧のパリィ）。
    /// 受けの回の打撃は、相手（動かない骸骨）を打ち手にした HitData を `Character.Damage` へ渡して作る（本物の振りの時刻は合わせない）。
    /// 🔴 検証専用。録画が有効（94_SkillRecorder Enabled）なときだけ動く。守りの押しっぱなしも、録画の回の間だけ。
    /// </summary>
    internal sealed partial class SkillRecorderHost
    {
        internal const string PlayerBoss = "Player";

        private static readonly AccessTools.FieldRef<Character, Quaternion> _lookYaw = AccessTools.FieldRefAccess<Character, Quaternion>("m_lookYaw");
        private static readonly AccessTools.FieldRef<Humanoid, float> _blockTimer = AccessTools.FieldRefAccess<Humanoid, float>("m_blockTimer");
        private static readonly System.Reflection.MethodInfo _jump = AccessTools.Method(typeof(Character), "Jump", new[] { typeof(bool) });

        private GameObject _foeGo;
        private Character _foe;
        private readonly List<ItemDrop.ItemData> _given = new List<ItemDrop.ItemData>();

        private IEnumerator PlayerGroup(Plan plan, List<TakeSpec> group, int idx0)
        {
            Player p = Player.m_localPlayer;
            if (p == null) { _failCount += group.Count; yield break; }
            ResetActors(false);
            if (_dummy != null) PutAt(_dummy, _origin + new Vector3(0f, 0.1f, -40f));   // 的（飼いならした骸骨）は画面の外へ
            p.SetGhostMode(false);
            p.SetGodMode(true);
            int idx = idx0;
            foreach (TakeSpec s in group)
            {
                idx++;
                yield return Drive(PlayerTake(plan, s, idx), "プレイヤーの技 " + s.Arg, null);
                SkillRecorderPlayerState.ForceBlock = false;
                if (SkillRecorder.Current != null)
                {
                    SkillRecorder.Current.Close(false);
                    SkillRecorder.Current = null;
                    _failCount++;
                    Plugin.Log.LogInfo(T + $"SKILLREC_TAKE_END idx={idx} status=error name={s.Arg}");
                }
                SkillRecorder.Cam = null;
                TakeBackGear(p);
            }
            SkillRecorderPlayerState.ForceBlock = false; SkillRecorderMagicChargeState.ForceAttackHold = false; SkillRecorderMagicChargeState.ForceMove = false;
            DespawnFoe();
            p = Player.m_localPlayer;   // 撮影の間に体が作り直されていることがある（2026-11-15 に古い参照で PutAt が落ちた）
            if (p == null) yield break;
            p.SetGhostMode(true);
            PutAt(p, _origin + new Vector3(4f, 0.2f, 60f));
        }

        private IEnumerator PlayerTake(Plan plan, TakeSpec s, int idx)
        {
            Player p = Player.m_localPlayer;
            string kind = s.Arg;
            // 武器の振り（wpn_ 横・wpnb_ 後ろ・wpnf_ 正面・wpnh_ 頭からの一人称 + <prefab>）は SkillRecorderWeapon.cs
            if (kind.StartsWith("wpn_") || kind.StartsWith("wpnb_") || kind.StartsWith("wpnf_") || kind.StartsWith("wpnh_")) { yield return WeaponComboTake(plan, s, idx); yield break; }
            // 自作の動きを名前で直に鳴らす（pmf_ 正面・pms_ 横・pmb_ 後ろ・pmh_ 一人称 + <武器 か none>~<動き>+<動き>…）。動画から移した動きの試験用（2026-11-15）
            if (kind.StartsWith("pmf_") || kind.StartsWith("pms_") || kind.StartsWith("pmb_") || kind.StartsWith("pmh_")) { yield return MotionPlayTake(plan, s, idx); yield break; }
            // 測る回（meas_step・meas_arts_<系統>）は SkillRecorderMeasure.cs。値ではなく、ゲームの中で何が何倍になったかを数で出す（2026-11-22）
            // 魔法を溜めて撃つ（mcs_ 横・mcf_ 正面・mcb_ 後ろ + <杖>[~<呪文>]）は SkillRecorderMagicCharge.cs
            if (kind.StartsWith("mcs_") || kind.StartsWith("mcf_") || kind.StartsWith("mcb_")) { yield return MagicChargeTake(plan, s, idx); yield break; }
            if (kind.StartsWith("meas_")) { yield return MeasureTake(plan, s, idx); yield break; }
            string file = Path.Combine(plan.Out, $"{idx:00}_Player_{kind}.mp4");
            Vector3 pPos = _origin + new Vector3(-1.2f, 0.2f, 0f);
            Vector3 fPos = _origin + new Vector3(1.0f, 0.1f, 0f);

            SkillRecorderPlayerState.ForceBlock = false;
            TakeBackGear(p);
            yield return new WaitForSeconds(0.3f);
            SpawnFoe(fPos);
            PutAt(p, pPos);
            Face(p, Vector3.right);

            string[] gear = GearFor(kind);
            if (gear == null)
            {
                _failCount++;
                Plugin.Log.LogInfo(T + $"SKILLREC_TAKE_END idx={idx} status=unknown name={kind}");
                yield break;
            }
            foreach (string g in gear)
            {
                ItemDrop.ItemData it = Give(p, g);
                if (it == null) { Plugin.Log.LogError(T + "SKILLREC_FAIL 持ち物を渡せない: " + g); continue; }
                p.EquipItem(it, false);
            }
            if (kind == "kabutowari" || kind == "kabutowari_ground")
            {
                float lv = p.GetSkillLevel(Skills.SkillType.Axes);
                if (lv < KabutoWari.UnlockLevel) p.GetSkills().CheatRaiseSkill("Axes", KabutoWari.UnlockLevel + 5 - lv, false);
            }
            yield return new WaitForSeconds(0.8f);
            PutAt(p, pPos);
            Face(p, Vector3.right);
            p.AddStamina(9999f);
            yield return new WaitForSeconds(0.2f);

            SkillRecorder.Cam = new SkillRecorder.CamPlan { Side = Vector3.forward, Dist = 5.5f, Up = 0.6f, LookUp = 0.2f, A = p, B = _foe };
            var rec = new Rec(plan.W, plan.H, plan.Fps, Mathf.Max(1, Mathf.RoundToInt(plan.Pre * plan.Fps)), plan.Ffmpeg, plan.Crf, file);
            SkillRecorder.Current = rec;
            Plugin.Log.LogInfo(T + $"SKILLREC_TAKE_BEGIN idx={idx} boss=Player kind=player name={kind} label={kind}");
            yield return new WaitForSeconds(plan.Pre);

            float stam0 = p.GetStamina(), stam1 = stam0;
            float foeHp0 = _foe != null ? _foe.GetHealth() : 0f;
            Vector3 p0 = p.transform.position, f0 = _foe != null ? _foe.transform.position : Vector3.zero;
            float pMax = 0f, fMax = 0f;
            string extra = "";
            string status = "ok";
            rec.StartStreaming();

            switch (kind)
            {
                case "kabutowari":
                {
                    float lv = p.GetSkillLevel(Skills.SkillType.Axes);
                    _jump?.Invoke(p, new object[] { false });
                    float t0 = Time.time;
                    while (p.IsOnGround() && Time.time - t0 < 0.6f) yield return null;
                    if (p.IsOnGround()) { _jump?.Invoke(p, new object[] { true }); t0 = Time.time; while (p.IsOnGround() && Time.time - t0 < 0.6f) yield return null; }
                    bool air = !p.IsOnGround();
                    yield return new WaitForSeconds(0.12f);
                    bool started = p.StartAttack(null, false);
                    stam1 = p.GetStamina();
                    Attack a = CustomAttack.Current(p);
                    extra = $" 斧のスキル={lv:0} 跳んだ={(air ? 1 : 0)} 始まった={(started ? 1 : 0)} 動き={(a != null ? a.m_attackAnimation : "-")}";
                    yield return WaitAttackAndLand(p, 4f, v => { pMax = Mathf.Max(pMax, v.Item1); fMax = Mathf.Max(fMax, v.Item2); }, p0, f0);
                    break;
                }
                case "kabutowari_ground":
                {
                    bool started = p.StartAttack(null, false);
                    stam1 = p.GetStamina();
                    Attack a = CustomAttack.Current(p);
                    extra = $" 始まった={(started ? 1 : 0)} 動き={(a != null ? a.m_attackAnimation : "-")}";
                    yield return WaitAttackAndLand(p, 4f, v => { pMax = Mathf.Max(pMax, v.Item1); fMax = Mathf.Max(fMax, v.Item2); }, p0, f0);
                    break;
                }
                case "bash":
                case "bashparry":
                {
                    SkillRecorderPlayerState.ForceBlock = true;
                    yield return new WaitForSeconds(kind == "bashparry" ? 1.3f : 0.5f);   // 待ち時間（1秒）を空ける
                    bool blocking = p.IsBlocking();
                    stam0 = p.GetStamina();
                    bool started = p.StartAttack(null, false);
                    stam1 = p.GetStamina();
                    Attack a = CustomAttack.Current(p);
                    extra = $" 守っていた={(blocking ? 1 : 0)} 始まった={(started ? 1 : 0)} 動き={(a != null ? a.m_attackAnimation : "-")}";
                    if (kind == "bashparry")
                    {
                        yield return new WaitForSeconds(0.05f);
                        float hp = p.GetHealth();
                        Hit(p, 30f, 60f);
                        yield return new WaitForSeconds(0.1f);
                        extra += $" 相手がよろめいた={(_foe != null && _foe.IsStaggering() ? 1 : 0)} 自分の体力の減り={hp - p.GetHealth():0.#}";
                    }
                    yield return Track(1.5f, p, p0, f0, v => { pMax = Mathf.Max(pMax, v.Item1); fMax = Mathf.Max(fMax, v.Item2); });
                    break;
                }
                case "noblock":
                {
                    // 比べるための回: 構えずに打たれると何m押されるか（測り方が効いているかの確かめ）
                    Hit(p, 20f, 100f);
                    extra = " 守っていた=0";
                    yield return Track(1.5f, p, p0, f0, v => { pMax = Mathf.Max(pMax, v.Item1); fMax = Mathf.Max(fMax, v.Item2); });
                    break;
                }
                case "parry":
                case "block_late":
                case "tower":
                case "twohand_parry":
                {
                    bool late = kind == "block_late" || kind == "tower";
                    SkillRecorderPlayerState.ForceBlock = true;
                    float t0 = Time.time;
                    while ((!p.IsBlocking() || _blockTimer(p) < 0f) && Time.time - t0 < 0.5f) yield return null;
                    yield return new WaitForSeconds(late ? 0.6f : 0.04f);
                    float timer = _blockTimer(p);
                    bool blocking = p.IsBlocking();
                    p0 = p.transform.position; f0 = _foe != null ? _foe.transform.position : Vector3.zero;
                    Hit(p, 200f, 100f);
                    extra = $" 守っていた={(blocking ? 1 : 0)} 守りの時間={timer:0.00}";
                    yield return Track(1.5f, p, p0, f0, v => { pMax = Mathf.Max(pMax, v.Item1); fMax = Mathf.Max(fMax, v.Item2); });
                    break;
                }
                case "backstep":
                case "backstep_foe":
                {
                    // 跳び退きの部品（Backstep.cs）: backstep＝プレイヤーが真後ろへ・backstep_foe＝相手（骸骨）がプレイヤーから離れる向きへ
                    float t0 = Time.time;
                    bool ok = kind == "backstep" ? Backstep.Back(p, -1f, -1f, null, "rec")
                                                 : _foe != null && Backstep.AwayFrom(_foe, p.transform.position, -1f, -1f, null, "rec");
                    Character who = kind == "backstep" ? (Character)p : _foe;
                    while (ok && Backstep.Active(who) && Time.time - t0 < 3f) yield return null;
                    extra = $" 始まった={(ok ? 1 : 0)} かかった秒={SkillRecorder.N(Time.time - t0)}";
                    yield return Track(1.0f, p, p0, f0, v => { pMax = Mathf.Max(pMax, v.Item1); fMax = Mathf.Max(fMax, v.Item2); });
                    break;
                }
                case "backstep_skill":
                {
                    // 回避の仲間「跳び退き」: 覚えて回避の枠に載せ、回避の入口（DodgeChoice.Fire → Player.Dodge の前置き）から出す。無敵の窓と、攻撃中に出ないことも見る
                    SkillState st = SkillSystem.Of(p);
                    if (st != null) { st.Rank[SkillCatalog.Backstep] = 1; ActiveBar.Set(p, st, ActiveBar.DodgeSlot, SkillCatalog.Backstep); }
                    stam0 = p.GetStamina();
                    float t0 = Time.time;
                    DodgeChoice.Fire(p, out string why);
                    bool ok = Backstep.Active(p);
                    stam1 = p.GetStamina();
                    yield return new WaitForSeconds(0.1f);
                    bool inv1 = p.IsDodgeInvincible();
                    while (ok && Backstep.Active(p) && Time.time - t0 < 3f) yield return null;
                    float took = Time.time - t0;
                    bool inv2 = p.IsDodgeInvincible();
                    yield return Track(0.6f, p, p0, f0, v => { pMax = Mathf.Max(pMax, v.Item1); fMax = Mathf.Max(fMax, v.Item2); });
                    // 攻撃の最中には出ない（技はキャンセルできない）
                    ItemDrop.ItemData club = Give(p, "Club");
                    if (club != null) p.EquipItem(club, false);
                    yield return new WaitForSeconds(0.5f);
                    bool atk = p.StartAttack(null, false);
                    yield return new WaitForSeconds(0.15f);
                    bool inAtk = p.InAttack();
                    DodgeChoice.Fire(p, out why);
                    bool duringAttack = Backstep.Active(p);
                    yield return new WaitForSeconds(1.2f);
                    if (st != null) { ActiveBar.Set(p, st, ActiveBar.DodgeSlot, DodgeChoice.Roll); st.Rank.Remove(SkillCatalog.Backstep); SkillSystem.Save(p, st); }
                    extra = $" 回避の入口から出た={(ok ? 1 : 0)} かかった秒={SkillRecorder.N(took)} 0.1秒の無敵={(inv1 ? 1 : 0)} 終わりの無敵={(inv2 ? 1 : 0)}" +
                            $" 攻撃中={(atk && inAtk ? 1 : 0)} 攻撃中に出た={(duringAttack ? 1 : 0)}";
                    break;
                }
            }

            SkillRecorderPlayerState.ForceBlock = false;
            yield return new WaitForSeconds(plan.Tail);
            float foeHp = _foe != null ? _foe.GetHealth() : 0f;
            SkillRecorder.Current = null;
            rec.Close(true);
            bool fileOk = rec.Error == null && File.Exists(file) && new FileInfo(file).Length > 0;
            if (!fileOk) status = "encodefail";
            if (status == "ok") _okCount++; else _failCount++;
            Plugin.Log.LogInfo(T + $"PLAYERTEST kind={kind}{extra} 自分の動き={SkillRecorder.N(pMax)} 相手の動き={SkillRecorder.N(fMax)} " +
                               $"相手の体力の減り={SkillRecorder.N(foeHp0 - foeHp)} スタミナ={SkillRecorder.N(stam0)}→{SkillRecorder.N(stam1)}");
            Plugin.Log.LogInfo(T + $"SKILLREC_TAKE_END idx={idx} status={status} name={kind} frames={rec.Written} approach=0.00 attack=0.00 " +
                               $"file={(fileOk ? file : "-")}{(rec.Error != null ? " error=" + rec.Error.Replace(' ', '_') : "")} label={kind}");
        }

        /// <summary>攻撃が終わって着地するまで（上限あり）、自分と相手が始めの位置から動いた水平の距離の最大を追う。</summary>
        private IEnumerator WaitAttackAndLand(Player p, float cap, Action<(float, float)> seen, Vector3 p0, Vector3 f0)
        {
            float t0 = Time.time, quiet = -1f;
            while (Time.time - t0 < cap)
            {
                seen((Flat(p.transform.position - p0), _foe != null ? Flat(_foe.transform.position - f0) : 0f));
                if (p.InAttack() || !p.IsOnGround()) quiet = -1f;
                else if (quiet < 0f) quiet = Time.time;
                else if (Time.time - quiet >= 0.4f) break;
                yield return null;
            }
        }

        private IEnumerator Track(float secs, Player p, Vector3 p0, Vector3 f0, Action<(float, float)> seen)
        {
            float t0 = Time.time;
            while (Time.time - t0 < secs)
            {
                seen((Flat(p.transform.position - p0), _foe != null ? Flat(_foe.transform.position - f0) : 0f));
                yield return null;
            }
        }

        private static float Flat(Vector3 d) { d.y = 0f; return d.magnitude; }

        private static string[] GearFor(string kind)
        {
            switch (kind)
            {
                case "kabutowari":
                case "kabutowari_ground":
                case "twohand_parry": return new[] { "Battleaxe" };
                case "bash":
                case "bashparry":
                case "parry":
                case "noblock":
                case "block_late": return new[] { "Club", "ShieldWood" };
                case "tower": return new[] { "Club", "ShieldWoodTower" };
                case "backstep":
                case "backstep_foe":
                case "backstep_skill": return new string[0];
                default: return null;
            }
        }

        private ItemDrop.ItemData Give(Player p, string prefab)
        {
            GameObject pf = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(prefab) : null;
            ItemDrop d = pf != null ? pf.GetComponent<ItemDrop>() : null;
            if (d == null) return null;
            ItemDrop.ItemData it = d.m_itemData.Clone();
            it.m_dropPrefab = pf;
            it.m_stack = 1;
            it.m_quality = 1;
            it.m_durability = it.GetMaxDurability();
            if (!p.GetInventory().AddItem(it)) return null;
            _given.Add(it);
            return it;
        }

        private void TakeBackGear(Player p)
        {
            if (p == null) return;
            p.UnequipAllItems();
            foreach (ItemDrop.ItemData it in _given) p.GetInventory().RemoveItem(it);
            _given.Clear();
        }

        private static void Face(Player p, Vector3 dir)
        {
            Quaternion q = Quaternion.LookRotation(dir);
            p.transform.rotation = q;
            _lookYaw(p) = q;
            p.SetLookDir(dir, 0f);
        }

        /// <summary>相手（動かない骸骨）を打ち手にして、プレイヤーへ正面から打撃を当てる。</summary>
        private void Hit(Player p, float blunt, float push)
        {
            if (_foe == null) return;
            var hit = new HitData();
            hit.m_damage.m_blunt = blunt;
            hit.m_pushForce = push;
            hit.m_point = p.GetCenterPoint();
            Vector3 dir = p.transform.position - _foe.transform.position;
            dir.y = 0f;
            hit.m_dir = dir.normalized;
            hit.m_blockable = true;
            hit.m_dodgeable = true;
            hit.m_hitType = HitData.HitType.EnemyHit;
            hit.SetAttacker(_foe);
            p.Damage(hit);
        }

        private void SpawnFoe(Vector3 pos)
        {
            DespawnFoe();
            GameObject pf = ZNetScene.instance.GetPrefab("Skeleton");
            if (pf == null) throw new InvalidOperationException("相手（Skeleton）が無い");
            _foeGo = UnityEngine.Object.Instantiate(pf, pos, Quaternion.LookRotation(Vector3.left));
            _foe = _foeGo.GetComponent<Character>();
            _foe.SetMaxHealth(100000f);
            _foe.SetHealth(100000f);
            BaseAI ai = _foeGo.GetComponent<BaseAI>();
            if (ai != null) ai.enabled = false;
        }

        private void DespawnFoe()
        {
            if (_foeGo != null) DestroyNet(_foeGo);
            _foeGo = null; _foe = null;
        }
    }

    internal static class SkillRecorderPlayerState
    {
        /// <summary>録画の「プレイヤーの技」の回の間だけ、守りのボタンを押しっぱなしにする。</summary>
        internal static bool ForceBlock;
    }

    [HarmonyPatch(typeof(Player), nameof(Player.SetControls))]
    public static class Player_SetControls_SkillRecorder
    {
        private static void Prefix(Player __instance, ref bool block, ref bool blockHold)
        {
            if (!SkillRecorderPlayerState.ForceBlock || __instance != Player.m_localPlayer) return;
            block = false;      // 切り替えの押下ではなく
            blockHold = true;   // 押しっぱなし
        }
    }
}
