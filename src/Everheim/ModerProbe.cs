using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **モデルの企画の残りを、戦わせる検査（94_CombatProbe）に上乗せして測る**（検証専用・既定は無効・節 `94_ModerProbe`）。
    ///
    /// なぜ要るか（2026-10-22・作者「1〜4を単騎で順に」＝モデルの見どころを Claude だけで確かめる）:
    ///   [V-294]・[V-300] の「未検証」のうち、ログで決まるものが3つ残っていた。
    ///   ① 段1（襲撃の空）の空中のブレスが約4秒おきか — 自己検査には狙う相手がいなかった
    ///   ② パリィで次の技まで 4 秒空くか — 的の骸骨は盾を構えない
    ///   ③ 召喚のモデルでも、倒れた人の 10% 回復が効くか — 自己検査は襲撃の個体だけだった
    ///
    /// 何をするか（専用サーバーでだけ・CombatProbe のボスがモデルのときだけ）:
    ///   - 常に: モデルが技を始めるたびに `[Everheim/モデルの検査] 技 …` の行（時刻・技・飛んでいるか・段・同じ技の前回から・パリィから）。
    ///   - `MarkStage1`: ボスに段1の印を付け、飛ばし、去らないようにする（襲撃で出した個体と同じ扱い）。
    ///   - `ParryEverySeconds`: 地上にいる間、その秒ごとに「パリィされた」の知らせ（`ModerGround.OnParried`）を入れる。
    ///     🔴 パリィの成立の判定（盾のパリィ倍率・構えて 0.25 秒）は通らない。測るのは「知らせが来たら技が遅れるか」だけ。
    ///   - `HealTestAtSeconds`: その秒に、ボスの体力を半分にしてから「近くでプレイヤーが倒れた」（`ModerRaid.OnPlayerDied`）を1回呼ぶ。
    ///   - `TargetCircle`: 的をその半径の円の上で走らせる（段1の空中のブレスが、動く相手にも当たるか・2026-10-29 の敵対性評価）。
    /// </summary>
    internal static class ModerProbeConfig
    {
        public const string Section = "94_ModerProbe";

        public static ConfigEntry<bool> Run;
        public static ConfigEntry<bool> MarkStage1;
        public static ConfigEntry<float> ParryEverySeconds;
        public static ConfigEntry<float> HealTestAtSeconds;
        public static ConfigEntry<float> TraceSeconds;
        public static ConfigEntry<float> TargetCircle;
        public static ConfigEntry<bool> TargetRun;

        public static void Bind(ConfigFile config)
        {
            Run = config.Bind(Section, "Run", false,
                "検証専用。94_CombatProbe のボスがモデル（Dragon）のとき、技を始めた時刻の行と下の操作を足す。🔴 実運用では false のまま。");
            MarkStage1 = config.Bind(Section, "MarkStage1", false, "ボスに段1（襲撃の空）の印を付けて飛ばし、去らせない。");
            ParryEverySeconds = config.Bind(Section, "ParryEverySeconds", 0f, "0 より大きいと、地上にいる間この秒ごとに「パリィされた」の知らせを入れる。");
            HealTestAtSeconds = config.Bind(Section, "HealTestAtSeconds", 0f, "0 より大きいと、この秒に体力を半分にしてから回復 10% を1回試す。");
            TraceSeconds = config.Bind(Section, "TraceSeconds", 0f, "0 より大きいと、最初のこの秒数のあいだ 0.5 秒ごとに、空で撃てる技の待ち時間・構えている技・相手への角度を出す（撃たない理由を見る）。");
            TargetCircle = config.Bind(Section, "TargetCircle", 0f,
                "0 より大きいと、的をこの半径（m）の円の上で走らせる（動く相手に当たるかを見る）。🔴 速さは的の生き物の走り（プレイヤーとは違う）。技の行の「的の速さ」で見る。");
            TargetRun = config.Bind(Section, "TargetRun", true, "TargetCircle のとき走らせる（false で歩き）。");
        }
    }

    internal static class ModerProbe
    {
        public const string Tag = "[Everheim/モデルの検査] ";
        private const string ModerPrefab = "Dragon";

        private static Humanoid _boss;
        private static float _t0;
        private static bool _marked, _healed, _listed;
        private static float _nextParry = -1f, _lastParry = -999f, _nextTrace;
        private static readonly Dictionary<string, float> _last = new Dictionary<string, float>();
        private static Vector3 _center;
        private static bool _centerSet;

        private static string N(float v) => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

        private static bool On()
        {
            return ModerProbeConfig.Run != null && ModerProbeConfig.Run.Value && ZNet.instance != null && ZNet.instance.IsServer();
        }

        internal static void OnSceneUpdate()
        {
            if (!On()) return;
            Humanoid b = CombatProbe.Boss;
            if (b == null || b.IsDead() || Utils.GetPrefabName(b.gameObject) != ModerPrefab) return;
            if (b != _boss)
            {
                _boss = b; _t0 = Time.time; _marked = false; _healed = false; _listed = false; _centerSet = false; _last.Clear();
                _nextParry = ModerProbeConfig.ParryEverySeconds.Value > 0f ? Time.time + ModerProbeConfig.ParryEverySeconds.Value : -1f;
                Plugin.Log.LogInfo(Tag + $"ボスを見つけた HP {N(b.GetMaxHealth())} 段1の印={(ModerProbeConfig.MarkStage1.Value ? 1 : 0)} " +
                                   $"パリィ={N(ModerProbeConfig.ParryEverySeconds.Value)}s 回復の試し={N(ModerProbeConfig.HealTestAtSeconds.Value)}s " +
                                   $"的を回す半径={N(ModerProbeConfig.TargetCircle.Value)}m");
            }
            MoveTarget();
            ZNetView nv = b.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            float t = Time.time - _t0;

            if (ModerProbeConfig.MarkStage1.Value)
            {
                ModerRaid.HoldLeave = true;
                ZDO zdo = nv.GetZDO();
                if (!_marked)
                {
                    _marked = true;
                    zdo.Set(ModerRaid.KeyStage, ModerRaid.StageRaid);
                    Plugin.Log.LogInfo(Tag + $"段1の印を付けた t={N(t)} 飛行={(b.IsFlying() ? 1 : 0)}");
                }
                zdo.Set(ModerRaid.KeyUntil, ModerRaid.NowMs + 3600000L);   // 時間切れで去らせない
            }

            if (_nextParry > 0f && Time.time >= _nextParry)
            {
                _nextParry = Time.time + ModerProbeConfig.ParryEverySeconds.Value;
                if (!b.IsFlying())
                {
                    _lastParry = Time.time;
                    Plugin.Log.LogInfo(Tag + $"パリィの知らせを入れる t={N(t)} 技の最中={(b.InAttack() ? 1 : 0)}");
                    ModerGround.OnParried(b);
                }
            }

            if (t < ModerProbeConfig.TraceSeconds.Value && Time.time >= _nextTrace)
            {
                _nextTrace = Time.time + 0.5f;
                Character tg = CombatProbe.Target;
                string items = "";
                foreach (ItemDrop.ItemData it in b.GetInventory().GetAllItems())
                {
                    if (!it.IsWeapon() || !it.m_shared.m_aiWhenFlying) continue;
                    items += $" [{it.m_dropPrefab?.name ?? it.m_shared.m_name} 待ち={N(it.m_shared.m_aiAttackInterval - (Time.time - it.m_lastAttackTime))} 角度≦{N(it.m_shared.m_aiAttackMaxAngle)} 射程={N(it.m_shared.m_aiAttackRangeMin)}〜{N(it.m_shared.m_aiAttackRange)}]";
                }
                float ang = -1f, dist = -1f;
                if (tg != null)
                {
                    Vector3 d = tg.transform.position - b.transform.position; dist = d.magnitude;
                    ang = Vector3.Angle(b.transform.forward, d);
                    Vector3 df = d; df.y = 0f; Vector3 fw = b.transform.forward; fw.y = 0f;
                    items += $" 水平の角度={N(Vector3.Angle(fw, df))}";
                }
                ItemDrop.ItemData cur = b.GetCurrentWeapon();
                Plugin.Log.LogInfo(Tag + $"追跡 t={N(t)} 飛行={(b.IsFlying() ? 1 : 0)} 技の最中={(b.InAttack() ? 1 : 0)} 前の技から={N(b.GetTimeSinceLastAttack())} " +
                                   $"構え={(cur != null ? (cur.m_dropPrefab?.name ?? cur.m_shared.m_name) : "-")} 距離={N(dist)} 角度={N(ang)}{items}");
            }

            float healAt = ModerProbeConfig.HealTestAtSeconds.Value;
            if (healAt > 0f && !_healed && t >= healAt)
            {
                _healed = true;
                b.SetHealth(b.GetMaxHealth() * 0.5f);
                float before = b.GetHealth();
                int n = ModerRaid.OnPlayerDied(b.transform.position);
                Plugin.Log.LogInfo(Tag + $"回復の試し t={N(t)} 段={ModerRaid.StageOf(b)} 実効の段={ModerRaid.EffectiveStage(b)} " +
                                   $"回復した数={n} 前={N(before)} 後={N(b.GetHealth())} 最大={N(b.GetMaxHealth())} 割合={N((b.GetHealth() - before) / b.GetMaxHealth() * 100f)}%");
            }
        }

        /// <summary>
        /// 的（AI は CombatProbe が止めている）を、最初に居た所を中心に半径 TargetCircle の円の上で走らせる。
        /// 中心から始まるので、外向きと接線を足して円へ出てから回る。動かすのは的の体の動き（SetMoveDir）なので、押し出し・床は本物どおり。
        /// </summary>
        private static void MoveTarget()
        {
            float r = ModerProbeConfig.TargetCircle.Value;
            Character tg = CombatProbe.Target;
            if (r <= 0f || tg == null || tg.IsDead()) return;
            if (!_centerSet)
            {
                _centerSet = true;
                _center = tg.transform.position;
                Plugin.Log.LogInfo(Tag + $"的を回し始める 半径={N(r)}m 走る={(ModerProbeConfig.TargetRun.Value ? 1 : 0)} 歩き={N(tg.m_speed)} 走り={N(tg.m_runSpeed)}m/秒");
            }
            Vector3 off = tg.transform.position - _center;
            off.y = 0f;
            float dist = off.magnitude;
            Vector3 radial = dist > 0.1f ? off / dist : Vector3.right;
            Vector3 dir = Vector3.Cross(Vector3.up, radial) + radial * Mathf.Clamp((r - dist) / r * 2f, -1f, 1f);
            dir.Normalize();
            tg.SetMoveDir(dir);
            tg.SetLookDir(dir);
            tg.SetRun(ModerProbeConfig.TargetRun.Value);
        }

        /// <summary>技名の見分け（CombatProbe.ItemName・Q-18）の材料。EpicBossFights が攻撃一式を作り直した後（最初の技）に1回出す。</summary>
        private static void ListItems(Humanoid b)
        {
            // 持ち物の技ごとに、表示名の鍵・動き・攻撃一式と参照が一致するか
            foreach (ItemDrop.ItemData it in b.GetInventory().GetAllItems())
            {
                if (!it.IsWeapon()) continue;
                string same = "-";
                if (b.m_defaultItems != null)
                    foreach (GameObject go in b.m_defaultItems)
                    {
                        ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                        if (d != null && d.m_itemData.m_shared == it.m_shared) { same = go.name; break; }
                    }
                Plugin.Log.LogInfo(Tag + $"持ち物の技 鍵={it.m_shared.m_name} 動き={it.m_shared.m_attack?.m_attackAnimation ?? "-"} " +
                                   $"落とす元={(it.m_dropPrefab != null ? it.m_dropPrefab.name : "-")} 参照の一致={same}");
            }
        }

        internal static void OnAttackStarted(Humanoid h)
        {
            if (!On() || h == null || h != _boss) return;
            if (!_listed) { _listed = true; ListItems(h); }
            string name = CombatProbe.ItemName(h);
            float now = Time.time;
            string since = _last.TryGetValue(name, out float prev) ? N(now - prev) : "-";
            _last[name] = now;
            string sinceParry = _lastParry > 0f ? N(now - _lastParry) : "-";
            float ground = ZoneSystem.instance != null ? ZoneSystem.instance.GetGroundHeight(h.transform.position) : 0f;
            // 相手との位置（段1の空中のブレスが当たる位置から撃っているか）: 水平の距離・相手より何 m 上か
            Character tg = CombatProbe.Target;
            string rel = "";
            if (tg != null)
            {
                Vector3 d = tg.transform.position - h.transform.position;
                Vector3 v = tg.GetVelocity();
                rel = $" 相手まで水平={N(new Vector3(d.x, 0f, d.z).magnitude)} 相手より上={N(-d.y)} 的の速さ={N(new Vector3(v.x, 0f, v.z).magnitude)}";
            }
            Plugin.Log.LogInfo(Tag + $"技 t={N(now - _t0)} 技名={name} 飛行={(h.IsFlying() ? 1 : 0)} 段={ModerRaid.StageOf(h)} " +
                               $"同じ技の前回から={since} パリィから={sinceParry} 高さ={N(h.transform.position.y - ground)}{rel}");
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_ModerProbe
    {
        private static void Postfix()
        {
            try { ModerProbe.OnSceneUpdate(); }
            catch (Exception e) { FirstN.Log("moderprobe_err", 3, ModerProbe.Tag + "失敗: " + e); }
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.StartAttack))]
    public static class Humanoid_StartAttack_ModerProbe
    {
        private static void Postfix(Humanoid __instance, bool __result)
        {
            if (!__result) return;
            try { ModerProbe.OnAttackStarted(__instance); }
            catch (Exception e) { FirstN.Log("moderprobe_atk_err", 3, ModerProbe.Tag + "失敗: " + e); }
        }
    }
}
