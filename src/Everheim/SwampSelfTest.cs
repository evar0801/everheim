using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 沼1（130_SwampRevenant）・沼7（131_SwampMire）の自己検査（検証専用・専用サーバー＝複製だけ・1回の起動で1回）。
    /// `130_SwampRevenant` の `SwampSelfTest = true` で走る。ログの形: `[SwampCheck] PASS|FAIL|SKIP <条件>: …` と最後に `done pass=<n> fail=<m>`。
    /// 墓標と成れの果ては空（y=900）に出して重力を止め、終わったら消す。身代わりのプレイヤーは 101_SpeedClamp の自己検査と同じ作り方。
    /// 🔴 Character.OnDeath は直接呼ばない（専用サーバーではプロファイルの統計に触る）。倒された知らせは OnSlain を呼んで流し、
    ///    当て先が当たっていることは Harmony の当たり表で別に確かめる。
    /// 🔴 確かめられないもの: プレイヤーが本当に沼で死んだときの流れ（死亡処理の順番・墓標の控え）と、泥の足元の判定（地形の当たり判定）。
    ///    これは遊んだ日のログ（`[SwampRevenant] 立てた` / `[SwampMire] 沈んだ`）で拾う。
    /// </summary>
    internal static class SwampSelfTest
    {
        private const string Tag = "[SwampCheck] ";
        private const long ProbeId = 224L;
        private const string ProbeName = "EvSwampProbe";

        private static int _step;          // -1 = 終わり・走らない
        private static float _readyAt = -1f;
        private static float _waitUntil;
        private static int _pass, _fail;

        private static readonly Vector3 Origin = new Vector3(0f, 900f, 0f);
        private static bool _holding;      // 検査の間、ZNet の基準位置を墓標の上に押さえる
        private static GameObject _probe, _tomb;
        private static ZDO _tombZdo;
        private static ZDOID _rv2;
        private static string _key1, _key2;

        private static void Out(string kind, string what, string detail)
        {
            if (kind == "PASS") _pass++;
            if (kind == "FAIL") _fail++;
            Plugin.Log.LogInfo($"{Tag}{kind} {what}: {detail}");
        }

        private static void Check(bool ok, string what, string detail) => Out(ok ? "PASS" : "FAIL", what, detail);

        internal static void OnSceneUpdate()
        {
            if (_step < 0) return;
            if (SwampRevenantConfig.SelfTest == null || !SwampRevenantConfig.SelfTest.Value) { _step = -1; return; }
            if (ZNet.instance == null || ZNetScene.instance == null || ObjectDB.instance == null || ObjectDB.instance.m_items.Count == 0) return;
            if (!ZNet.instance.IsDedicated()) { _step = -1; return; }
            float now = Time.realtimeSinceStartup;
            if (_readyAt < 0f) { _readyAt = now; return; }
            if (now - _readyAt < 8f || now < _waitUntil) return;
            try
            {
                switch (_step)
                {
                    case 0: Patches(); try { Mire(); } finally { DropProbe(); } _holding = true; HoldReference(); Guard(); _step = 1; _waitUntil = now + 1.5f; break;
                    case 1: AfterSlain(); Expire(); _step = 2; _waitUntil = now + 6f; break;
                    case 2: AfterCrumble(); AfterAsk(); _step = 3; _waitUntil = now + 1.5f; break;
                    case 3: AfterAck(); Finish(); _step = -1; break;
                }
            }
            catch (Exception e)
            {
                Out("FAIL", "例外", e.ToString());
                Finish();
                _step = -1;
            }
        }

        // ---- 当て先が当たっているか -------------------------------------------------
        private static void Patches()
        {
            var want = new List<KeyValuePair<MethodBase, string>>
            {
                new KeyValuePair<MethodBase, string>(AccessTools.Method(typeof(TombStone), "Interact"), nameof(TombStone_Interact_SwampRevenant)),
                new KeyValuePair<MethodBase, string>(AccessTools.Method(typeof(TombStone), "GetHoverText"), nameof(TombStone_GetHoverText_SwampRevenant)),
                new KeyValuePair<MethodBase, string>(AccessTools.Method(typeof(TombStone), "Setup"), nameof(TombStone_Setup_SwampRevenant)),
                new KeyValuePair<MethodBase, string>(AccessTools.Method(typeof(Container), "CheckAccess", new[] { typeof(long) }), nameof(Container_CheckAccess_SwampRevenant)),
                new KeyValuePair<MethodBase, string>(AccessTools.Method(typeof(Character), "Awake"), nameof(Character_Awake_SwampRevenant)),
                new KeyValuePair<MethodBase, string>(AccessTools.Method(typeof(Character), "OnDeath"), nameof(Character_OnDeath_SwampRevenant)),
                new KeyValuePair<MethodBase, string>(AccessTools.Method(typeof(Skills), "OnDeath"), nameof(Skills_OnDeath_SwampRevenant)),
                new KeyValuePair<MethodBase, string>(AccessTools.Method(typeof(Player), "OnDeath"), nameof(Player_OnDeath_SwampRevenant)),
                new KeyValuePair<MethodBase, string>(AccessTools.Method(typeof(Player), "OnSpawned"), nameof(Player_OnSpawned_SwampRevenant)),
                new KeyValuePair<MethodBase, string>(AccessTools.Method(typeof(Player), "Update"), nameof(Player_Update_SwampMire)),
                new KeyValuePair<MethodBase, string>(AccessTools.Method(typeof(ObjectDB), "Awake"), nameof(ObjectDB_Awake_SwampMire)),
            };
            int ok = 0;
            var miss = new List<string>();
            foreach (KeyValuePair<MethodBase, string> w in want)
            {
                bool hit = false;
                Patches info = w.Key != null ? Harmony.GetPatchInfo(w.Key) : null;
                if (info != null)
                {
                    foreach (Patch p in info.Prefixes) if (p.PatchMethod.DeclaringType != null && p.PatchMethod.DeclaringType.Name == w.Value) hit = true;
                    foreach (Patch p in info.Postfixes) if (p.PatchMethod.DeclaringType != null && p.PatchMethod.DeclaringType.Name == w.Value) hit = true;
                    foreach (Patch p in info.Finalizers) if (p.PatchMethod.DeclaringType != null && p.PatchMethod.DeclaringType.Name == w.Value) hit = true;
                }
                if (hit) ok++; else miss.Add(w.Value);
            }
            Check(miss.Count == 0, "当て先が当たっている", $"{ok}/{want.Count}" + (miss.Count == 0 ? "" : "（外れ: " + string.Join(", ", miss.ToArray()) + "）"));
        }

        // ---- 沼7 泥の遅さ ----------------------------------------------------------
        private static void Mire()
        {
            // 計算（既定の線: 軽い 12・重い 33・浅瀬 25%・泥 10%）
            float a = SwampMire.SlowFor(11f, MireGround.Water, 12f, 33f, 0.25f, 0.10f);
            float b = SwampMire.SlowFor(23f, MireGround.Water, 12f, 33f, 0.25f, 0.10f);
            float c = SwampMire.SlowFor(33f, MireGround.Water, 12f, 33f, 0.25f, 0.10f);
            float d = SwampMire.SlowFor(40f, MireGround.Mud, 12f, 33f, 0.25f, 0.10f);
            float e = SwampMire.SlowFor(33f, MireGround.None, 12f, 33f, 0.25f, 0.10f);
            Check(Mathf.Abs(a) < 1e-4f && Mathf.Abs(b - 0.25f * 11f / 21f) < 1e-4f && Mathf.Abs(c - 0.25f) < 1e-4f
                  && Mathf.Abs(d - 0.10f) < 1e-4f && Mathf.Abs(e) < 1e-4f,
                  "泥の遅さの計算", $"皮11 浅瀬 {a:0.###}／青銅23 浅瀬 {b:0.###}（期待 {0.25f * 11f / 21f:0.###}）／鉄33 浅瀬 {c:0.###}／40 泥 {d:0.###}／固い地面 {e:0.###}");

            StatusEffect reg = ObjectDB.instance.GetStatusEffect(SwampMire.SeHash);
            Check(reg != null && reg is SE_SwampMire, "状態異常が ObjectDB にある", reg != null ? reg.name + "・アイコン " + (reg.m_icon != null ? "あり" : "なし") : "無い");

            GameObject prefab = Game.instance != null && Game.instance.m_playerPrefab != null ? Game.instance.m_playerPrefab : ZNetScene.instance.GetPrefab("Player");
            if (prefab == null) { Out("SKIP", "身代わりのプレイヤー", "Player の prefab が無い"); return; }
            _probe = SpeedClampSelfTest.MakePlayer(prefab, new Vector3(0f, 940f, 0f), ProbeId, ProbeName);
            Player p = _probe.GetComponent<Player>();
            float expectW = 0f;
            int equipped = 0;
            foreach (string name in new[] { "HelmetIron", "ArmorIronChest", "ArmorIronLegs" })
            {
                ItemDrop.ItemData it = p.GetInventory().AddItem(name, 1, 1, 0, 0L, "", false, false);
                if (it == null) continue;
                expectW -= it.m_shared.m_movementModifier * 100f;
                if (p.EquipItem(it, false)) equipped++;
            }
            float w = SwampMire.ArmorPenalty(p);
            Check(equipped == 3 && Mathf.Abs(w - expectW) < 1e-3f, "着ている防具の移動のペナルティ", $"鉄の一式 {w:0.#}（期待 {expectW:0.#}・着られた {equipped}/3）");

            if (SwampMire.Template == null) { Out("FAIL", "速さの出口を通る", "ひな形が無い"); return; }
            SE_SwampMire se = p.GetSEMan().AddStatusEffect(SwampMire.Template, true) as SE_SwampMire;
            if (se == null) { Out("FAIL", "速さの出口を通る", "状態異常が付かない"); return; }
            se.m_slow = SwampMire.SlowFor(w, MireGround.Water);
            float speed = 1f;
            p.GetSEMan().ApplyStatusEffectSpeedMods(ref speed, Vector3.forward);
            Check(Mathf.Abs(speed - (1f - se.m_slow)) < 1e-3f, "遅さが 101_SpeedClamp の出口で消されない",
                  $"速さ 1 → {speed:0.###}（期待 {1f - se.m_slow:0.###}・SpeedClamp {(SpeedClampConfig.IsOn() ? "有効" : "無効")}）");
            p.GetSEMan().RemoveStatusEffect(SwampMire.SeHash, true);
        }

        /// <summary>
        /// 身代わりを同じフレームのうちに片づける。
        /// 🔴 残すと2つ壊れる（複製の1回目・2026-10-30）: ①鉄の一式を持たせた時点で Player.AddKnownItem が
        ///    MessageHud.QueueUnlockMsg に「新しい品」を積み、専用サーバーには出す画面が無いので MessageHud.UpdateUnlockMsg が
        ///    毎フレーム NullReferenceException を出す（396回）。②サーバーが持ち主で m_localPlayer でない Player は
        ///    次の Player.FixedUpdate が「Destroying old local player」で消す（死んで復活したのではない）。
        /// </summary>
        private static void DropProbe()
        {
            try { if (MessageHud.instance != null) MessageHud.instance.ClearUnlockQueue(); } catch { }
            try { if (_probe != null) ZNetScene.instance.Destroy(_probe); } catch { }
            _probe = null;
        }

        // ---- 沼1 墓標の封印 -------------------------------------------------------
        private static void Guard()
        {
            GameObject tombPrefab = null;
            if (Game.instance != null && Game.instance.m_playerPrefab != null)
            {
                Player pp = Game.instance.m_playerPrefab.GetComponent<Player>();
                if (pp != null) tombPrefab = pp.m_tombstone;
            }
            if (tombPrefab == null) tombPrefab = ZNetScene.instance.GetPrefab("Player_tombstone");
            if (tombPrefab == null) { Out("SKIP", "墓標の封印", "墓標の prefab が無い"); return; }

            Vector3 at = new Vector3(0f, 900f, 0f);
            _tomb = UnityEngine.Object.Instantiate(tombPrefab, at, Quaternion.identity);
            Rigidbody body = _tomb.GetComponent<Rigidbody>();
            if (body != null) body.isKinematic = true;
            Container box = _tomb.GetComponent<Container>();
            // 空だと2秒ごとの TombStone.UpdateDespawn が消す。バニラの死亡と同じ MoveInventoryToGrave で入れる
            // （墓標の箱の大きさは死んだ人の持ち物から写る。prefab のままの箱に AddItem すると入らないことがある）。
            Inventory loot = new Inventory("EvSwampLoot", null, 8, 4);
            loot.AddItem("Wood", 1, 1, 0, 0L, "", false, false);
            box.GetInventory().MoveInventoryToGrave(loot);
            Check(box.GetInventory().NrOfItems() > 0, "墓標の箱に中身が入る（空だと自分から消える）", $"{box.GetInventory().NrOfItems()} 個");
            TombStone tomb = _tomb.GetComponent<TombStone>();
            tomb.Setup(ProbeName, ProbeId);
            _tombZdo = _tomb.GetComponent<ZNetView>().GetZDO();

            Character rv = SwampRevenant.Spawn(at + Vector3.right * 3f, Quaternion.identity, 2, out string why);
            if (rv == null) { Out("FAIL", "成れの果てを出す", why); return; }
            Rigidbody rb = rv.GetComponent<Rigidbody>();
            if (rb != null) rb.isKinematic = true;
            Check(rv.GetLevel() == 2, "レベルが星の抽選で振り直されない", $"レベル {rv.GetLevel()}（頼んだのは 2）");
            _key1 = SwampRevenant.Bind(rv, ProbeId, ProbeName, _tombZdo, SwampRevenant.Now + 10L * TimeSpan.TicksPerMinute, "1=1");
            Check(rv.GetHoverName() == SwampRevenant.Label(ProbeName), "名前が全員に見える（ZDO の上書き）", rv.GetHoverName());
            Check(_key1 != null && _key1.StartsWith("rv") && _tombZdo.GetString(SwampRevenant.KGuard, "") == _key1
                  && rv.GetComponent<ZNetView>().GetZDO().GetString(SwampRevenant.KKey, "") == _key1,
                  "墓標と成れの果てを ZDO の番号ではなく鍵で結ぶ（再起動で番号が変わっても切れない）", $"鍵 {_key1}");
            MonsterAI ai = rv.GetComponent<MonsterAI>();
            Check(ai != null && Mathf.Abs(ai.m_maxChaseDistance - SwampRevenantConfig.Chase) < 0.01f, "墓標から離れすぎたら戻る",
                  ai != null ? $"m_maxChaseDistance {ai.m_maxChaseDistance:0.#}" : "MonsterAI が無い");

            Check(SwampRevenant.IsGuarded(_tombZdo, out string owner, out float left), "立っている間は墓標が守られる", $"守り手 {owner}・残り {left:0} 秒");
            MethodInfo access = AccessTools.Method(typeof(Container), "CheckAccess", new[] { typeof(long) });
            bool canOpen = (bool)access.Invoke(box, new object[] { ProbeId });
            Check(!canOpen, "守られている墓標の箱は開かない（Container.CheckAccess）", canOpen ? "開けた" : "開けない");
            bool opened = tomb.Interact(null, false, false);
            Check(!opened, "守られている墓標は Interact で開かない", opened ? "開いた" : "開かない");
            string hover = tomb.GetHoverText();
            Check(hover != null && hover.Contains("守っている"), "墓標の説明に守り手が出る", (hover ?? "").Replace("\n", " / "));

            // 倒された知らせ（Character.OnDeath の前置きと同じ関数）→ 自分宛ての知らせも受け取る → 体を消す
            ZDO rvZdo = rv.GetComponent<ZNetView>().GetZDO();
            SwampRevenant.OnSlain(rv, rvZdo);
            ZNetScene.instance.Destroy(rv.gameObject);
        }

        private static void AfterSlain()
        {
            if (_tombZdo == null) return;
            Check(SwampRevenant.SeenGone.TryGetValue(_key1 ?? "", out bool slain) && slain, "倒された知らせが届く", $"鍵 {_key1}");
            Check(!SwampRevenant.IsGuarded(_tombZdo, out _, out _), "倒すと墓標が開く", "守り手が消えた");
            if (_tomb == null)   // Unity の null（消された）も含む
            {
                Out("FAIL", "倒した後は箱も開く", "墓標が検査の途中で消えた（ZDO " + (ZDOMan.instance.GetZDO(_tombZdo.m_uid) != null ? "あり" : "なし") + "）");
            }
            else
            {
                MethodInfo access = AccessTools.Method(typeof(Container), "CheckAccess", new[] { typeof(long) });
                bool canOpen = (bool)access.Invoke(_tomb.GetComponent<Container>(), new object[] { ProbeId });
                Check(canOpen, "倒した後は箱も開く", canOpen ? "開ける" : "開けない");
            }

            // 留守の間に倒された分の預かり（倒したのはサーバー＝持ち主ではないので預かる）
            bool held = SwampRevenant.ServerLookup(_key1 ?? "", ProbeId, out string heldLost);
            Check(held && heldLost == "1=1", "倒されたら、サーバーが持ち主の分を預かる", held ? "預かり " + heldLost : "預かっていない");
            SwampRevenant.ReloadHeld();
            Check(SwampRevenant.ServerLookup(_key1 ?? "", ProbeId, out _), "預かりはファイルに残る（再起動しても渡せる）", SwampRevenant.HeldPath() ?? "パス無し");
            Check(!SwampRevenant.ServerLookup(_key1 ?? "", ProbeId + 1, out _), "ほかの人には渡さない", "持ち主違いで尋ねた");
            SwampRevenant.SendToServer(SwampRevenant.RpcAsk, _key1 ?? "", ProbeId, "");
        }

        private static void AfterAsk()
        {
            if (_key1 == null) return;
            Check(SwampRevenant.SeenPaid.TryGetValue(_key1, out string paid) && paid == "1=1", "尋ねると預かりが返ってくる（RPC）",
                  SwampRevenant.SeenPaid.ContainsKey(_key1) ? "返事 " + paid : "返事が無い");
            SwampRevenant.SendToServer(SwampRevenant.RpcAck, _key1, ProbeId, "");
        }

        private static void AfterAck()
        {
            if (_key1 == null) return;
            SwampRevenant.ReloadHeld();
            bool left = SwampRevenant.ServerLookup(_key1, ProbeId, out _);
            Check(!left, "受け取りの返事で預かりが消える（ファイルからも）", left ? "残った" : "消えた");
        }

        // ---- 沼1 時間切れ ----------------------------------------------------------
        private static void Expire()
        {
            if (_tombZdo == null) return;
            Character rv = SwampRevenant.Spawn(new Vector3(0f, 900f, 0f) + Vector3.left * 3f, Quaternion.identity, 1, out string why);
            if (rv == null) { Out("FAIL", "時間切れ用の成れの果てを出す", why); return; }
            Rigidbody rb = rv.GetComponent<Rigidbody>();
            if (rb != null) rb.isKinematic = true;
            _key2 = SwampRevenant.Bind(rv, ProbeId, ProbeName, _tombZdo, SwampRevenant.Now - TimeSpan.TicksPerSecond, "");
            _rv2 = rv.GetComponent<ZNetView>().GetZDO().m_uid;
            Check(!SwampRevenant.IsGuarded(_tombZdo, out _, out _), "崩れる時刻を過ぎた墓標は開く（体が残っていても）", $"鍵 {_key2}");
        }

        private static void AfterCrumble()
        {
            if (_tombZdo == null || _key2 == null) return;
            bool gone = ZDOMan.instance.GetZDO(_rv2) == null;
            Check(gone, "時間切れの成れの果ては崩れて消える（持ち主の端末）", gone ? "消えた" : "まだ居る");
            Check(SwampRevenant.SeenGone.TryGetValue(_key2, out bool slain) && !slain, "崩れた知らせは「倒された」にならない（スキルは戻らない）",
                  SwampRevenant.SeenGone.ContainsKey(_key2) ? (slain ? "倒された扱い" : "崩れた扱い") : "届いていない");
        }

        /// <summary>
        /// 🔴 人のいない専用サーバーでは Game.FixedUpdate → UpdateRespawn → FindSpawnPoint が毎回、基準位置を開始地点へ戻す。
        ///    空（0,900,0）の墓標と成れの果ては読み込む範囲の外になり、ZNetScene.RemoveObjects が GameObject だけを外す（ZDO は残る）。
        ///    複製の2回目（2026-10-30）で「墓標が検査の途中で消えた（ZDO あり）」「時間切れの成れの果てがまだ居る」になった。
        ///    山の自己検査（MountainWhiteoutSelfTest.HoldReference）と同じく、FixedUpdate の後で押さえ直す。
        /// </summary>
        internal static void HoldReference()
        {
            if (_holding && ZNet.instance != null) ZNet.instance.SetReferencePosition(Origin);
        }

        private static void Finish()
        {
            try { if (_tomb != null) ZNetScene.instance.Destroy(_tomb); } catch { }
            // 体が外れて ZDO だけ残ったものも、複製のワールドに残さない
            try
            {
                if (_tombZdo != null && ZDOMan.instance.GetZDO(_tombZdo.m_uid) != null && _tombZdo.IsOwner()) ZDOMan.instance.DestroyZDO(_tombZdo);
                ZDO rv2 = _rv2.IsNone() ? null : ZDOMan.instance.GetZDO(_rv2);
                if (rv2 != null && rv2.IsOwner()) ZDOMan.instance.DestroyZDO(rv2);
            }
            catch { }
            _holding = false;
            DropProbe();
            _tomb = null;
            Plugin.Log.LogInfo($"{Tag}done pass={_pass} fail={_fail}");
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_SwampSelfTest
    {
        private static void Postfix()
        {
            try { SwampSelfTest.OnSceneUpdate(); }
            catch (Exception e) { FirstN.Log("swamp_selftest", 1, "[SwampCheck] FAIL 例外: " + e); }
        }
    }

    [HarmonyPatch(typeof(Game), "FixedUpdate")]
    public static class Game_FixedUpdate_SwampSelfTest
    {
        private static void Postfix() => SwampSelfTest.HoldReference();
    }
}
