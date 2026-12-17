using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 挑発の検査（検証専用・既定は無効・`107_Taunt` の Probe）。専用サーバー（複製）でだけ1回走る。
    ///   上空の床に、身代わり（飼いならした猪・AI を止める）・使用者役（同じく・身代わりから 9m）・骸骨 12 体（範囲の中 10・外 2）を出し、
    ///   骸骨の位置を毎フレーム止めたまま、狙いを身代わりへ揃える → 使用者役から Taunt.Fire（プレイヤーと同じ入口・RPC を通る）→
    ///   直後・途中・切れる直前・切れて狙いの更新を1回待った後に、骸骨が誰を狙っているかを数えて出す。最後に TAUNT_PROBE_END。
    ///   作りは CombatProbe（床・基準位置）に合わせた。プレイヤー側（キー・動き・移動の遅さ・受け止め）はここでは測れない。
    /// </summary>
    internal static class TauntProbe
    {
        private const string T = Taunt.Tag + " 検査 ";
        private static readonly Vector3 BasePos = new Vector3(240f, 400f, 240f);
        private enum Phase { Idle, Waiting, Running, Done }
        private static Phase _phase = Phase.Idle;
        private static float _readyAt, _t0, _fireAt;
        private static bool _refSaved;
        private static Vector3 _origRef;
        private static GameObject _floor;
        private static Character _decoy, _taunter;
        private static readonly List<Character> _foes = new List<Character>();
        private static readonly List<Vector3> _pins = new List<Vector3>();
        private static readonly List<bool> _inside = new List<bool>();
        private static int _step;

        internal static bool On => TauntConfig.Probe != null && TauntConfig.Probe.Value;

        public static void HoldReference()
        {
            if (_phase == Phase.Waiting || _phase == Phase.Running) ZNet.instance?.SetReferencePosition(BasePos);
        }

        public static void Tick()
        {
            if (_phase == Phase.Done) return;
            try
            {
                if (!On) { _phase = Phase.Done; return; }
                if (ZNet.instance == null) return;
                if (!ZNet.instance.IsDedicated()) { _phase = Phase.Done; return; }
                if (_phase == Phase.Idle)
                {
                    if (ZNetScene.instance == null || ObjectDB.instance == null || ZoneSystem.instance == null || Game.instance == null || ZRoutedRpc.instance == null) return;
                    _readyAt = Time.realtimeSinceStartup;
                    _phase = Phase.Waiting;
                    Plugin.Log.LogInfo(T + "有効。ゾーンが読み込まれたら出す");
                    return;
                }
                if (_phase == Phase.Waiting)
                {
                    if (Time.realtimeSinceStartup - _readyAt < 3f) return;
                    if (!_refSaved) { _refSaved = true; _origRef = ZNet.instance.GetReferencePosition(); }
                    ZNet.instance.SetReferencePosition(BasePos);
                    if (!ZoneSystem.instance.IsZoneLoaded(BasePos)) return;
                    _phase = Phase.Running;
                    Spawn();
                    _t0 = Time.time;
                    return;
                }
                Run();
            }
            catch (Exception e)
            {
                Plugin.Log.LogError(T + "中止: " + e);
                Finish("中止（例外）");
            }
        }

        private static Character Make(string prefab, Vector3 at, bool tame)
        {
            GameObject pf = ZNetScene.instance.GetPrefab(prefab);
            if (pf == null) throw new InvalidOperationException("無い: " + prefab);
            Character c = UnityEngine.Object.Instantiate(pf, at, Quaternion.identity).GetComponent<Character>();
            if (tame)
            {
                c.SetTamed(true);
                BaseAI ai = c.GetComponent<BaseAI>();
                if (ai != null) ai.enabled = false;
                c.SetMaxHealth(100000f);
                c.SetHealth(100000f);
            }
            return c;
        }

        private static void Spawn()
        {
            _floor = new GameObject("EverheimTauntProbeFloor");
            int layer = LayerMask.NameToLayer("static_solid");
            if (layer >= 0) _floor.layer = layer;
            _floor.transform.position = BasePos + new Vector3(0f, -0.5f, 0f);
            _floor.AddComponent<BoxCollider>().size = new Vector3(120f, 1f, 120f);
            Vector3 o = BasePos + new Vector3(0f, 0.1f, 0f);
            _decoy = Make("Boar", o, true);
            _taunter = Make("Boar", o + new Vector3(9f, 0f, 0f), true);
            // 範囲の中（使用者役から 3〜6m）に 10 体、外（約 12m）に 2 体
            for (int i = 0; i < 10; i++)
            {
                Vector3 at = o + new Vector3(3f + (i % 4), 0f, -3f + (i / 4) * 2.5f);
                AddFoe(at, true);
            }
            AddFoe(o + new Vector3(-3f, 0f, 2f), false);
            AddFoe(o + new Vector3(-3f, 0f, -2f), false);
            Plugin.Log.LogInfo(T + $"出した: 身代わり・使用者役（9m 離す）・骸骨 {_foes.Count} 体（範囲の中 {_inside.Count(x => x)}・外 {_inside.Count(x => !x)}）・範囲 {TauntConfig.Rad:0.#}m");
        }

        private static void AddFoe(Vector3 at, bool inside)
        {
            Character c = Make("Skeleton", at, false);
            _foes.Add(c);
            _pins.Add(at);
            _inside.Add(inside);
        }

        private static void Pin()
        {
            for (int i = 0; i < _foes.Count; i++)
            {
                Character c = _foes[i];
                if (c == null) continue;
                c.transform.position = _pins[i];
                Rigidbody rb = c.GetComponent<Rigidbody>();
                if (rb != null) { rb.position = _pins[i]; rb.velocity = Vector3.zero; }
            }
            foreach (Character c in new[] { _decoy, _taunter })
                if (c != null) c.SetHealth(c.GetMaxHealth());
        }

        private static void Run()
        {
            Pin();
            float t = Time.time - _t0;
            float hold = TauntConfig.Hold;
            if (_step == 0 && t >= 5f)
            {
                // 狙いを身代わりへ揃える（ふつうの戦いの「近くの相手を狙っている」状態）
                foreach (Character c in _foes) Taunt.ForceTarget(c?.GetComponent<MonsterAI>(), _decoy);
                Count("揃えた");
                _step = 1;
            }
            else if (_step == 1 && t >= 6f)
            {
                Count("前");
                Taunt.Fire(_taunter, _taunter.transform.position);
                _fireAt = Time.time;
                _step = 2;
            }
            else if (_step == 2 && Time.time - _fireAt >= 0.5f) { Count("直後(0.5秒)"); _step = 3; }
            else if (_step == 3 && Time.time - _fireAt >= hold * 0.5f) { Count($"途中({hold * 0.5f:0.#}秒)"); _step = 4; }
            else if (_step == 4 && Time.time - _fireAt >= hold - 0.5f) { Count($"切れる直前({hold - 0.5f:0.#}秒)"); _step = 5; }
            else if (_step == 5 && Time.time - _fireAt >= hold + 7f)
            {
                // 人のいないサーバーでは狙いの更新が6秒おき（MonsterAI.UpdateTarget）。切れてから1回は更新を待つ
                string r = Count($"切れた後({hold + 7f:0.#}秒)");
                Finish("終了 " + r);
            }
        }

        private static string _first = "";

        /// <summary>骸骨が誰を狙っているかを数えて1行出す。</summary>
        private static string Count(string when)
        {
            int inT = 0, inD = 0, inO = 0, outT = 0, outD = 0, outO = 0, held = 0;
            for (int i = 0; i < _foes.Count; i++)
            {
                MonsterAI ai = _foes[i]?.GetComponent<MonsterAI>();
                Character tg = Taunt.TargetOf(ai);
                if (Taunt.Remaining(ai) > 0f) held++;
                bool tt = tg == _taunter, dd = tg == _decoy;
                if (_inside[i]) { if (tt) inT++; else if (dd) inD++; else inO++; }
                else { if (tt) outT++; else if (dd) outD++; else outO++; }
            }
            string line = $"{when}: 範囲の中 {inT + inD + inO} 体→使用者役 {inT}・身代わり {inD}・ほか {inO}｜範囲の外 {outT + outD + outO} 体→使用者役 {outT}・身代わり {outD}・ほか {outO}｜効いている {held}";
            Plugin.Log.LogInfo(T + line);
            if (when.StartsWith("直後")) _first = line;
            return line;
        }

        private static void Finish(string why)
        {
            _phase = Phase.Done;
            try
            {
                foreach (Character c in _foes) if (c != null) ZNetScene.instance.Destroy(c.gameObject);
                if (_decoy != null) ZNetScene.instance.Destroy(_decoy.gameObject);
                if (_taunter != null) ZNetScene.instance.Destroy(_taunter.gameObject);
                if (_floor != null) UnityEngine.Object.Destroy(_floor);
                if (_refSaved && ZNet.instance != null) ZNet.instance.SetReferencePosition(_origRef);
            }
            catch { }
            Plugin.Log.LogInfo(T + why + " TAUNT_PROBE_END");
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    internal static class TauntProbe_ZNetScene_Update
    {
        private static void Postfix() => TauntProbe.Tick();
    }

    [HarmonyPatch(typeof(Game), "FixedUpdate")]
    internal static class TauntProbe_Game_FixedUpdate
    {
        private static void Postfix() { if (TauntProbe.On) TauntProbe.HoldReference(); }
    }
}
