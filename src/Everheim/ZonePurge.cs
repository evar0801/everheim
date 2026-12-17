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
    /// 生成に失敗し続けたゾーンに積み重なった残骸を、専用サーバーで1回だけ消す（2026-11-29）。
    ///
    /// 11/27 16:35〜16:50 にヒルディルの砦（DG_Hildir_PlainsFortress）の生成が 279 回落ち、落ちるたびに置きかけた物が保存に残った
    /// （ゾーン -56,-8 に 244,219 個。ほかのゾーンは多くて約 900 個）。そばの家 (-3520,-640) に居ると端末が全部を受け取る。
    /// DungeonEndCapGuard は新しく落ちるのを止めただけで、残骸は残っていた。
    ///
    ///   everheim_zone_purge &lt;zx,zz&gt; guard=&lt;生成器の prefab&gt; [remove]
    ///     そのゾーンの物を消す。🔴 次のどれかなら1つも消さない:
    ///       ゾーンが生成済み（植生まで置けている＝残骸だけではない）／生成器が 2 個未満／残す物のほうが多い／人がつないでいる。
    ///     人の置いた物（creator あり）・飼いならした物・墓石・プレイヤー・持続しない物は残す。
    ///     remove が無ければ数えるだけ。ゾーンは未生成のままなので、次に人が近づくと砦が1つだけ作られる。
    /// </summary>
    internal static class ZonePurge
    {
        private const string Tag = "[Everheim/残骸を消す]";

        internal static bool TryRun(string command)
        {
            string[] a = command.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (a.Length == 0 || a[0] != "everheim_zone_purge") return false;
            try { Run(a); }
            catch (Exception e) { Plugin.Log.LogError($"{Tag} 落ちた: {e}"); }
            return true;
        }

        /// <summary>消してよいゾーンか（ValueCheck から呼ぶ純粋な関数）。空文字なら可、そうでなければ止める理由。</summary>
        internal static string Refuse(bool generated, int generators, int targets, int kept)
        {
            if (generated) return "ゾーンが生成済み";
            if (generators < 2) return "生成器が2個未満（作り直しの残骸ではない）";
            if (kept >= targets) return "残す物のほうが多い";
            return "";
        }

        private static void Run(string[] a)
        {
            string[] xz = a.Length > 1 ? a[1].Split(',') : new string[0];
            string guard = a.Where(s => s.StartsWith("guard=")).Select(s => s.Substring(6)).FirstOrDefault();
            if (xz.Length != 2 || string.IsNullOrEmpty(guard)
                || !short.TryParse(xz[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out short zx)
                || !short.TryParse(xz[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out short zz))
            {
                Plugin.Log.LogWarning($"{Tag} 使い方: everheim_zone_purge <zx,zz> guard=<prefab> [remove]");
                return;
            }
            bool remove = a.Contains("remove");
            var all = Traverse.Create(ZDOMan.instance).Field("m_objectsByID").GetValue() as IDictionary;
            if (all == null) { Plugin.Log.LogWarning($"{Tag} m_objectsByID を読めなかった"); return; }
            if (ZNet.instance.GetPeers().Count > 0) { Plugin.Log.LogWarning($"{Tag} 人がつないでいるので消さない"); return; }

            int gh = guard.GetStableHashCode(), player = "Player".GetStableHashCode(), tomb = "Player_tombstone".GetStableHashCode();
            int gens = 0, kept = 0;
            var targets = new List<ZDO>();
            foreach (ZDO z in all.Values)
            {
                if (z == null) continue;
                Vector2s s = ZoneSystem.GetZone(z.GetPosition());
                if (s.x != zx || s.y != zz) continue;
                if (!z.Persistent || z.GetPrefab() == player || z.GetPrefab() == tomb
                    || z.GetLong(ZDOVars.s_creator) != 0L || z.GetBool(ZDOVars.s_tamed)) { kept++; continue; }
                if (z.GetPrefab() == gh) gens++;
                targets.Add(z);
            }
            bool generated = (bool)AccessTools.Method(typeof(ZoneSystem), "IsZoneGenerated").Invoke(ZoneSystem.instance, new object[] { new Vector2s(zx, zz) });
            string no = Refuse(generated, gens, targets.Count, kept);
            Plugin.Log.LogInfo($"{Tag} ゾーン {zx},{zz}: 消す対象 {targets.Count}・残す {kept}・{guard} {gens} 個・生成済み={generated}・ワールド全体 {all.Count}");
            if (no.Length > 0) { Plugin.Log.LogWarning($"{Tag} 消さない: {no}"); return; }
            if (!remove) return;
            long me = ZDOMan.GetSessionID();
            foreach (ZDO z in targets)
            {
                z.SetOwner(me);
                ZDOMan.instance.DestroyZDO(z);
            }
            Plugin.Log.LogInfo($"{Tag} {targets.Count} 個を消すよう頼んだ");
        }
    }
}
