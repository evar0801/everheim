using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// 画面（UI）を台本で撮る（`tools/ui_shot.py --scene …`・2026-11-23 作者「もしゲーム画面を実際に開いて撮らないといけない場合はデバッグの仕組みが悪いので、それを作成しよう」）。
    ///
    /// それまでは画面ごとに C# の撮り方と Python の起動役を1組ずつ書いていた（願望の画面・拾いの行）。
    /// ここは `uishot.txt` の1行目が "script|&lt;出力先&gt;" のとき、2行目から下を1行1命令で順に実行する。新しい画面は台本を書くだけで撮れる。
    ///
    /// 命令:
    ///   ground                      自分を地面へ下ろす（録画の待ち位置は宙のことがある）・神の状態にする
    ///   give &lt;prefab&gt; &lt;数&gt;          持ち物に足す（売る画面に並べたいとき）
    ///   spawn &lt;prefab&gt; [距離]        目の前に置き、こちらを向かせる（商人など）
    ///   talk                        spawn した物に話しかける（Interactable.Interact・本物の道を通す）
    ///   dump [絞り込み]              押せる部品（Selectable）を、道すじ・文字・押せるかつきでログに出す
    ///   click &lt;道すじか文字の一部&gt;   それを含む、表示中で押せる部品を1つ押す（Button.onClick／Toggle を入れる）
    ///   wait &lt;秒&gt;
    ///   shot &lt;名前&gt;                 画面を丸ごと撮る（&lt;名前&gt;.rgb。png への変換は ui_shot.py）
    ///   close                       店の画面を閉じる
    ///   cfg &lt;節&gt;.&lt;キー&gt;=&lt;値&gt;       Everheim の設定をその場で変える（例 cfg 298_ChestTrap.Enabled=true）。写しのプロファイルの中だけ
    ///   skillpress great|good|miss|none  スキルチェックで自動で Space を押す（大成功の帯に入った所・成功の帯の真ん中・範囲の手前・押さない）
    ///   waitskill [秒]              スキルチェックが終わるまで待つ（最長の秒・既定 20）
    ///   clear [半径]                自分の周りの、前の試験の残り（プレイヤー以外の生き物・商人・箱・落ちた品・弾）をワールドから消す（既定 40m）
    ///   mob <prefab> <距離> [向きの度]  敵を置く（spawn と違い、前の物を消さない・何体でも。向きは自分の正面から時計回り）
    ///   mobinfo                     mob で置いた敵の、自分までの距離と狙っている相手をログに出す
    ///   chestinfo                   箱の段ごとの prefab と蓋の部品をログに出す（300_ChestTier）
    ///   tierrow [距離] [rare]       段1〜5の箱を目の前に横一列に置き、中身を入れる（rare を付けるとレアな部屋）
    ///   tierlid open|close          tierrow の箱の蓋を開け閉めする
    ///   opentier <段>               tierrow の段の箱の中を開く（持ち物の画面）
    ///   lootstats <回数>            段1〜5 × 普通／レアで中身を回数ずつ引き、割合と量をログに出す（物は作らない）
    ///   look <度>                   自分の向きを右へ回す（撮る向きを変える）
    ///   noclutter                   草（ClutterSystem）を消して止める（小さい物を撮るとき）
    ///   viewtier <段>               tierrow の段の箱の斜め前へ移り、箱を向く（1つずつ近くから撮るとき）
    ///   noon                        昼にする（見た目を撮るとき）
    ///   ……操作（use・drag・press・mouse・attack など）と確かめ（expect）は SkillRecorderUiScriptMore.cs の冒頭
    ///   # で始まる行は飛ばす
    /// 🔴 押してよいのはタブ・一覧の行など「見るだけ」の部品。購入・売却のボタンは押さない（台本を書く側の約束。使い捨てのワールドなので壊れても困らない）。
    /// </summary>
    internal sealed partial class SkillRecorderHost
    {
        private GameObject _uiSpawned;

        private IEnumerator UiScript(string outDir, string[] lines)
        {
            Directory.CreateDirectory(outDir);
            Plugin.Log.LogInfo(T + "SKILLREC_UISHOT_BEGIN script " + outDir + " lines=" + lines.Length);
            int shots = 0, errors = 0;
            ScriptBegin();
            yield return Safe(LeaveDeep(lines));   // 前の場面の深層に残っていたら地上へ（2026-11-27 E2E のラグ）
            int lineNo = 0;
            foreach (string raw in lines)
            {
                lineNo++;
                string ln = raw.Trim();
                if (ln.Length == 0 || ln.StartsWith("#", StringComparison.Ordinal)) continue;
                if (Aborted()) { Expect("中止", false, $"止める依頼が来たので {lineNo} 行目から先を飛ばした（ゲームは残す）"); break; }
                // 前の命令の間に死んだら、その場で生き返らせて続ける（ゲームを落とさない・2026-11-23 作者「試験キャラが死んだからってゲーム落とさなくてもいいよね」）
                if (Player.m_localPlayer == null || Player.m_localPlayer.IsDead())
                {
                    Expect("死んだ", false, $"{lineNo} 行目の前でプレイヤーが死んでいた（前の命令の間）。生き返らせて続ける");
                    yield return Safe(Revive(90f));
                }
                string[] a = ln.Split(new[] { ' ' }, 2, StringSplitOptions.RemoveEmptyEntries);
                string cmd = a[0].ToLowerInvariant();
                string arg = a.Length > 1 ? a[1].Trim() : "";
                Plugin.Log.LogInfo(T + "uiscript> " + ln);
                IEnumerator step = null;
                try
                {
                    switch (cmd)
                    {
                        case "ground": Ground(); step = Ready(Player.m_localPlayer, 30f); break;
                        case "give": Give(arg); break;
                        case "spawn": Spawn(arg); break;
                        case "talk": Talk(); break;
                        case "dump": Dump(arg); break;
                        case "click": if (!Click(arg)) errors++; break;
                        case "fps": step = E2EFps.Measure(arg); break;   // fps <秒> <名前>（E2EFps.cs）
                        case "wait": step = WaitAbortable(ParseF(arg, 1f)); break;
                        case "shot":
                            string name = SafeName(arg.Length > 0 ? arg : "shot_" + shots);
                            step = GrabScreen(Path.Combine(outDir, name + ".rgb"));
                            Plugin.Log.LogInfo(T + "SKILLREC_UISHOT_FRAME " + name);
                            shots++;
                            break;
                        case "close": CloseUi(); step = WaitFrames(10); break;   // 持ち物の画面は閉じるのに数フレームかかる
                        case "cfg": if (!SetCfg(arg)) errors++; break;
                        case "skillpress": SkillCheck.AutoPress = arg.ToLowerInvariant(); Plugin.Log.LogInfo(T + "uiscript: スキルチェックを自動で押す=" + arg); break;
                        case "clear": Clear(ParseF(arg, 40f)); break;
                        case "mob": Mob(arg); break;
                        case "mobinfo": MobInfo(); break;
                        case "chestinfo": ChestTier.LogInfo(); break;
                        case "tierrow": TierRow(arg); break;
                        case "tierlid": foreach (Container tc in _tierChests) ChestTier.SetOpen(tc, arg.Trim().ToLowerInvariant() != "close"); Plugin.Log.LogInfo(T + "uiscript: 箱の蓋 " + arg); break;
                        case "opentier": OpenTier(arg); break;
                        case "look": { Player lp = Player.m_localPlayer; if (lp != null) { Vector3 d = Quaternion.Euler(0f, ParseF(arg, 0f), 0f) * lp.transform.forward; d.y = 0f; lp.transform.rotation = Quaternion.LookRotation(d); lp.SetLookDir(d.normalized); } } break;
                        case "noclutter": { var cs = Traverse.Create(typeof(ClutterSystem)).Field("m_instance").GetValue<ClutterSystem>(); if (cs != null) { cs.ClearAll(); cs.enabled = false; } Plugin.Log.LogInfo(T + "uiscript: 草を消した=" + (cs != null)); } break;
                        case "viewtier": ViewTier(arg); break;
                        case "lootstats": LootStats(arg); break;
                        case "noon": if (EnvMan.instance != null) { EnvMan.instance.m_debugTimeOfDay = true; EnvMan.instance.m_debugTime = 0.5f; } break;
                        case "waitskill": step = WaitSkill(ParseF(arg, 20f)); break;
                        default:
                            if (!More(cmd, arg, out step)) { Plugin.Log.LogWarning(T + "uiscript: 知らない命令 " + cmd); errors++; }
                            break;
                    }
                }
                catch (Exception e)
                {
                    errors++;
                    Plugin.Log.LogWarning(T + "uiscript: " + cmd + " で失敗: " + e.GetType().Name + " " + e.Message);
                }
                if (step != null) yield return Safe(step);
            }
            try { CloseUi(); } catch (Exception) { }
            ScriptEnd();
            Plugin.Log.LogInfo(T + "SKILLREC_UISHOT_DONE w=" + Screen.width + " h=" + Screen.height + " frames=" + shots + " errors=" + errors + " pass=" + _pass + " fail=" + _fail);
            _busy = false;
        }

        private static IEnumerator WaitReal(float s) { yield return new WaitForSecondsRealtime(s); }

        private static IEnumerator WaitSkill(float limit)
        {
            float t0 = Time.realtimeSinceStartup;
            yield return new WaitForSecondsRealtime(0.1f);
            while (SkillCheck.Active && Time.realtimeSinceStartup - t0 < limit) yield return null;
            Plugin.Log.LogInfo(T + $"uiscript: スキルチェックの終わりを待った {Time.realtimeSinceStartup - t0:0.00}s（まだ判定中={SkillCheck.Active}）");
        }

        /// <summary>cfg 節.キー=値。Everheim の設定（ConfigFile）の項目をその場で書き換える。</summary>
        private static bool SetCfg(string arg)
        {
            int eq = arg.IndexOf('='), dot = arg.IndexOf('.');
            if (eq < 0 || dot < 0 || dot > eq) { Plugin.Log.LogWarning(T + "uiscript: cfg の書き方は 節.キー=値"); return false; }
            string sec = arg.Substring(0, dot).Trim(), key = arg.Substring(dot + 1, eq - dot - 1).Trim(), val = arg.Substring(eq + 1).Trim();
            foreach (var info in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
            {
                if (!(info.Instance is Plugin pl)) continue;
                foreach (var kv in pl.Config)
                {
                    if (kv.Key.Section != sec || kv.Key.Key != key) continue;
                    kv.Value.SetSerializedValue(val);
                    // サーバーと揃える値（ServerConfig）は、配り直すまで古い値で動く。見張り（ServerConfigWatch）は2秒ごとに
                    // ファイルの保存を見て配り直すので、次の行の命令が古い値で走っていた（2026-11-27・dungeon の水の種類・scroll_cast の 1b）。ここで配り直す
                    if (ZNet.instance != null && ZNet.instance.IsServer()) ServerConfigPublisher.Run("台本の cfg");
                    Plugin.Log.LogInfo(T + $"uiscript: cfg [{sec}] {key} = {kv.Value.BoxedValue}");
                    return true;
                }
            }
            Plugin.Log.LogWarning(T + $"uiscript: cfg の項目が無い [{sec}] {key}");
            return false;
        }

        private static float ParseF(string s, float def)
            => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;

        private static string SafeName(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s) sb.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_');
            return sb.ToString();
        }

        private static void Ground()
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            p.SetGodMode(true);
            Vector3 pos = p.transform.position;
            float gy = ZoneSystem.instance != null ? ZoneSystem.instance.GetGroundHeight(pos) : pos.y;
            p.transform.position = new Vector3(pos.x, gy + 0.3f, pos.z);
            Rigidbody rb = p.GetComponent<Rigidbody>();
            if (rb != null) { rb.position = p.transform.position; rb.velocity = Vector3.zero; }
            p.SetGhostMode(false);
            Plugin.Log.LogInfo(T + $"uiscript: 地面へ下ろした {p.transform.position}");
        }

        private static void Give(string arg)
        {
            string[] a = arg.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            Player p = Player.m_localPlayer;
            if (p == null || a.Length == 0) return;
            int n = a.Length > 1 && int.TryParse(a[1], out int v) ? v : 1;
            GameObject pf = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(a[0]) : null;
            if (pf == null) { Plugin.Log.LogWarning(T + "uiscript: 品が無い " + a[0]); return; }
            int max = Math.Max(1, pf.GetComponent<ItemDrop>().m_itemData.m_shared.m_maxStackSize);
            int left = n;
            while (left > 0)
            {
                int s = Math.Min(left, max);
                if (p.GetInventory().AddItem(pf, s) == null) break;
                left -= s;
            }
            Plugin.Log.LogInfo(T + $"uiscript: 持ち物に足した {a[0]} ×{n - left}");
        }

        private void Spawn(string arg)
        {
            string[] a = arg.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            Player p = Player.m_localPlayer;
            if (p == null || a.Length == 0 || ZNetScene.instance == null) return;
            GameObject pf = ZNetScene.instance.GetPrefab(a[0]);
            if (pf == null) { Plugin.Log.LogWarning(T + "uiscript: prefab が無い " + a[0]); return; }
            float dist = a.Length > 1 ? ParseF(a[1], 2.5f) : 2.5f;
            Vector3 fwd = p.transform.forward; fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            fwd.Normalize();
            Vector3 pos = p.transform.position + fwd * dist;
            if (ZoneSystem.instance != null) pos.y = ZoneSystem.instance.GetGroundHeight(pos);
            if (_uiSpawned != null) DestroyNet(_uiSpawned);   // ワールドからも消す（Object.Destroy だと保存に残り、次の試験に出てくる）
            _uiSpawned = UnityEngine.Object.Instantiate(pf, pos, Quaternion.LookRotation(-fwd));
            Plugin.Log.LogInfo(T + $"uiscript: 置いた {a[0]} {pos}（自分から {dist}m）");
        }

        private readonly List<Character> _mobs = new List<Character>();

        private void Clear(float radius)
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            Vector3 c = p.transform.position;
            var names = new Dictionary<string, int>();
            int n = 0;
            foreach (ZNetView nv in UnityEngine.Object.FindObjectsOfType<ZNetView>())
            {
                if (nv == null || !nv.IsValid()) continue;
                GameObject go = nv.gameObject;
                if (go.GetComponent<Player>() != null) continue;
                bool target = go.GetComponent<Character>() != null || go.GetComponent<Trader>() != null
                    || go.GetComponent<Container>() != null || go.GetComponent<ItemDrop>() != null || go.GetComponent<Projectile>() != null;
                if (!target || go.GetComponent<Piece>() != null && go.GetComponent<Container>() == null) continue;
                if (Vector3.Distance(go.transform.position, c) > radius) continue;
                string k = Utils.GetPrefabName(go);
                names[k] = names.TryGetValue(k, out int v) ? v + 1 : 1;
                DestroyNet(go);
                n++;
            }
            _uiSpawned = null;
            _mobs.Clear();
            var parts = new List<string>();
            foreach (var kv in names) parts.Add(kv.Key + "×" + kv.Value);
            Plugin.Log.LogInfo(T + $"uiscript: 片づけた {n} 個（半径 {radius}m）: {string.Join(",", parts.ToArray())}");
        }

        private void Mob(string arg)
        {
            string[] a = arg.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            Player p = Player.m_localPlayer;
            if (p == null || a.Length == 0 || ZNetScene.instance == null) return;
            GameObject pf = ZNetScene.instance.GetPrefab(a[0]);
            if (pf == null) { Plugin.Log.LogWarning(T + "uiscript: prefab が無い " + a[0]); return; }
            float dist = a.Length > 1 ? ParseF(a[1], 20f) : 20f;
            float ang = a.Length > 2 ? ParseF(a[2], 0f) : 0f;
            Vector3 fwd = p.transform.forward; fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            Vector3 dir = Quaternion.Euler(0f, ang, 0f) * fwd.normalized;
            Vector3 pos = p.transform.position + dir * dist;
            if (ZoneSystem.instance != null) pos.y = ZoneSystem.instance.GetGroundHeight(pos);
            GameObject go = UnityEngine.Object.Instantiate(pf, pos, Quaternion.LookRotation(dir));   // 外を向かせる（自分に気づきにくく）
            Character ch = go.GetComponent<Character>();
            if (ch != null) _mobs.Add(ch);
            Plugin.Log.LogInfo(T + $"uiscript: 敵を置いた {a[0]} {pos}（自分から {dist}m・{ang}度）");
        }

        private void MobInfo()
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            int i = 0;
            foreach (Character ch in _mobs)
            {
                i++;
                if (ch == null) { Plugin.Log.LogInfo(T + $"uiscript: 敵{i} いない"); continue; }
                MonsterAI ai = ch.GetComponent<MonsterAI>();
                Character tgt = ai != null ? ai.GetTargetCreature() : null;
                Plugin.Log.LogInfo(T + $"uiscript: 敵{i} {ch.m_name} 自分まで {Vector3.Distance(ch.transform.position, p.transform.position):0.0}m 狙い={(tgt != null ? tgt.m_name : "なし")} 気づき={(ai != null && ai.IsAlerted())}");
            }
        }

        private readonly List<Container> _tierChests = new List<Container>();

        private void TierRow(string arg)
        {
            string[] a = arg.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            Player p = Player.m_localPlayer;
            if (p == null) return;
            float dist = a.Length > 0 ? ParseF(a[0], 4f) : 4f;
            bool rare = a.Length > 1 && a[1].ToLowerInvariant() == "rare";
            Camera cam = Camera.main;   // 撮る向き＝カメラの正面に並べる（プレイヤーの向きとカメラは揃っていないことがある）
            Vector3 fwd = cam != null ? cam.transform.forward : p.transform.forward; fwd.y = 0f; if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward; fwd.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, fwd);
            foreach (Container old in _tierChests) if (old != null) DestroyNet(old.gameObject);
            _tierChests.Clear();
            int n = a.Length > 2 ? (int)ParseF(a[2], 5f) : 5;
            for (int g = 1; g <= n; g++)
            {
                Vector3 pos = p.transform.position + fwd * dist + right * ((g - (n + 1) / 2f) * 1.9f);
                if (ZoneSystem.instance != null) pos.y = ZoneSystem.instance.GetGroundHeight(pos);
                Container c = ChestTier.Place(g, rare, pos, Quaternion.LookRotation(-fwd));
                _tierChests.Add(c);
                Plugin.Log.LogInfo(T + $"uiscript: 段{g} {ChestTier.PrefabFor(g)} を置いた {pos}");
            }
        }

        private void ViewTier(string arg)
        {
            int g = (int)ParseF(arg, 1f);
            Player p = Player.m_localPlayer;
            if (p == null || g < 1 || g > _tierChests.Count || _tierChests[g - 1] == null) return;
            Transform c = _tierChests[g - 1].transform;
            // 箱の正面 3m・右へ 1.3m に立ち、箱を向く（カメラは自分の後ろなので、箱がプレイヤーの陰にならないよう横へずらす）
            Vector3 pos = c.position + c.forward * 3f + c.right * 1.3f;
            if (ZoneSystem.instance != null) pos.y = ZoneSystem.instance.GetGroundHeight(pos) + 0.1f;
            p.transform.position = pos;
            Rigidbody rb = p.GetComponent<Rigidbody>(); if (rb != null) { rb.position = pos; rb.velocity = Vector3.zero; }
            Vector3 d = c.position - pos; d.y = 0f; d.Normalize();
            p.transform.rotation = Quaternion.LookRotation(d);
            p.SetLookDir(d);
            Plugin.Log.LogInfo(T + $"uiscript: 段{g} の箱の前へ移った");
        }

        private void OpenTier(string arg)
        {
            int g = (int)ParseF(arg, 5f);
            Player p = Player.m_localPlayer;
            if (p == null || g < 1 || g > _tierChests.Count || _tierChests[g - 1] == null) return;
            Container c = _tierChests[g - 1];
            // 持ち物の画面は箱から離れると閉じるので、箱の前へ移ってから本物の道（Interact）で開く
            Vector3 front = c.transform.position + c.transform.forward * 1.4f;
            p.transform.position = front + Vector3.up * 0.1f;
            Rigidbody rb = p.GetComponent<Rigidbody>(); if (rb != null) { rb.position = p.transform.position; rb.velocity = Vector3.zero; }
            p.SetLookDir(-c.transform.forward);
            c.Interact(p, false, false);
            var items = new List<string>();
            foreach (ItemDrop.ItemData it in c.GetInventory().GetAllItems()) items.Add(it.m_dropPrefab != null ? it.m_dropPrefab.name + "×" + it.m_stack : it.m_shared.m_name);
            Plugin.Log.LogInfo(T + $"uiscript: 段{g} の箱を開いた: {string.Join(",", items.ToArray())}");
        }

        private static void LootStats(string arg)
        {
            int n = Math.Max(1, (int)ParseF(arg, 50f));
            var rng = new System.Random(12345);
            foreach (bool rare in new[] { false, true })
                for (int g = 1; g <= 5; g++)
                {
                    int gacha = 0, ring = 0, none = 0, reached = 0; long coins = 0, gem = 0; int cmin = int.MaxValue, cmax = 0;
                    for (int i = 0; i < n; i++)
                    {
                        ChestRoll r = ChestTier.Roll(g, rare, "Meadows", "Plains", rng);
                        if (r.Extra == ChestExtra.Gacha) gacha++; else if (r.Extra == ChestExtra.Ring) ring++; else none++;
                        if (r.UsedReached) reached++;
                        coins += r.Coins; gem += r.GemValue; cmin = Math.Min(cmin, r.Coins); cmax = Math.Max(cmax, r.Coins);
                    }
                    Plugin.Log.LogInfo(T + $"lootstats {(rare ? "レア" : "普通")} 段{g} n={n}: ガチャ石 {100f * gacha / n:0}%（うち到達点 {(gacha > 0 ? 100f * reached / gacha : 0f):0}%）・指輪 {100f * ring / n:0}%・なし {100f * none / n:0}%・コイン 平均 {(float)coins / n:0}（{cmin}〜{cmax}）・宝石の売値 平均 {(float)gem / n:0}・合わせて {(float)(coins + gem) / n:0}");
                }
        }

        private void Talk()
        {
            Player p = Player.m_localPlayer;
            if (p == null || _uiSpawned == null) { Plugin.Log.LogWarning(T + "uiscript: 話しかける相手がいない（先に spawn）"); return; }
            Interactable it = _uiSpawned.GetComponentInChildren<Interactable>();
            if (it == null) { Plugin.Log.LogWarning(T + "uiscript: 話しかけられない物 " + _uiSpawned.name); return; }
            it.Interact(p, false, false);   // 🔴 バニラの Trader.Interact は店を開いても false を返す（IL で確かめた）。戻り値で成否を見ない
            Plugin.Log.LogInfo(T + $"uiscript: 話しかけた {_uiSpawned.name}（{it.GetType().Name}）。開いたかは次の shot で見る");
        }

        private static void CloseUi()
        {
            if (StoreGui.instance != null && StoreGui.IsVisible()) StoreGui.instance.Hide();
            // 前は店しか閉じず、呪文帳や持ち物の画面が次の台本まで残った（2026-11-23）
            try { MagicUI.SpellBookWindow.Close(); SkillLoadout.Close(); SkillUnlock.Close(); } catch (Exception) { }
            try { if (InventoryGui.instance != null && InventoryGui.IsVisible()) InventoryGui.instance.Hide(); } catch (Exception) { }
        }

        private static string PathOf(Transform t)
        {
            var parts = new List<string>();
            for (Transform c = t; c != null; c = c.parent) parts.Add(c.name);
            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }

        private static string LabelOf(Component c)
        {
            try
            {
                var tmp = c.GetComponentInChildren<TMPro.TMP_Text>(false);
                if (tmp != null && !string.IsNullOrEmpty(tmp.text)) return tmp.text.Replace("\n", " ");
                var ut = c.GetComponentInChildren<Text>(false);
                if (ut != null && !string.IsNullOrEmpty(ut.text)) return ut.text.Replace("\n", " ");
            }
            catch (Exception) { }
            return "";
        }

        private static void Dump(string filter)
        {
            int n = 0;
            foreach (Selectable s in UnityEngine.Object.FindObjectsOfType<Selectable>())
            {
                if (s == null || !s.gameObject.activeInHierarchy) continue;
                string path = PathOf(s.transform);
                if (filter.Length > 0 && path.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                string label = LabelOf(s);
                if (label.Length > 60) label = label.Substring(0, 60) + "…";
                Plugin.Log.LogInfo(T + $"SKILLREC_UIDUMP {s.GetType().Name}\t{(s.IsInteractable() ? "押せる" : "押せない")}\t{path}\t{label}");
                if (++n >= 400) { Plugin.Log.LogInfo(T + "SKILLREC_UIDUMP （400件で打ち切り）"); break; }
            }
            Plugin.Log.LogInfo(T + $"uiscript: dump {n} 件（絞り込み「{filter}」）");
        }

        private static bool Click(string needle)
        {
            // 道すじの末尾か字がそのまま一致する物を先に選ぶ（前は最初に含んだ物で、w_Swords が w_Swords2h を押していた・2026-11-23）
            Selectable hit = null, loose = null;
            foreach (Selectable s in UnityEngine.Object.FindObjectsOfType<Selectable>())
            {
                if (s == null || !s.gameObject.activeInHierarchy || !s.IsInteractable()) continue;
                string path = PathOf(s.transform), label = LabelOf(s) ?? "";
                if (path.EndsWith(needle, StringComparison.OrdinalIgnoreCase) || needle.Split('|').Any(x => label.Trim().Equals(x.Trim(), StringComparison.OrdinalIgnoreCase))) { hit = s; break; }   // 「Yes|はい」のように言語ごとの字を並べられる
                if (loose == null && (path + "\t" + label).IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) loose = s;
            }
            if (hit == null) hit = loose;
            if (hit == null) { Plugin.Log.LogWarning(T + "uiscript: 押す部品が見つからない「" + needle + "」"); return false; }
            if (hit is Button b) b.onClick.Invoke();
            else if (hit is Toggle tg) tg.isOn = true;
            else
            {
                UnityEngine.EventSystems.ExecuteEvents.Execute(hit.gameObject,
                    new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current),
                    UnityEngine.EventSystems.ExecuteEvents.pointerClickHandler);
            }
            Plugin.Log.LogInfo(T + "uiscript: 押した " + PathOf(hit.transform) + "「" + LabelOf(hit) + "」");
            return true;
        }
    }
}
