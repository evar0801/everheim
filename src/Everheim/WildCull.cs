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
    /// 石盤の近くの野生の生き物を、専用サーバーで1回だけ消す（2026-11-27）。
    ///
    /// 作者の言葉:「全て一緒に出しつつ、現在誰もプレイヤーがいないし、初期リス近くの蠅取り星2がわいていたのを排除したいので、養殖している奴ら以外を正しく消して。」
    ///
    /// Upgrade World の objects_list / objects_remove は今のゲームの版と合わず落ちた
    /// （MissingMethodException: SoftReference`1.get_Name）。そこで ServerCommandOnce の Commands に書ける内蔵の命令として作る。
    ///
    ///   everheim_cull &lt;prefab&gt; radius=&lt;m&gt; [keepnear=&lt;m&gt;] [remove]
    ///     石盤（StartTemple）から radius m 以内の &lt;prefab&gt; のうち、飼いならしていない（tamed が立っていない）物を消す。
    ///     keepnear m 以内に人の置いた物（creator あり）がある個体は消さない（囲いに入れた野生を守る）。
    ///     remove が無ければ数えて並べるだけ。ワールド全体の数と、radius の2倍以内の1匹ずつ（位置・距離・星・飼いならし・建物の横か・どうしたか）をログへ出す。
    /// </summary>
    internal static class WildCull
    {
        private const string Tag = "[Everheim/野生を消す]";

        /// <summary>内蔵の命令なら処理して true。</summary>
        internal static bool TryRun(string command)
        {
            string[] a = command.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (a.Length == 0 || a[0] != "everheim_cull") return false;
            try { Run(a); }
            catch (Exception e) { Plugin.Log.LogError($"{Tag} 落ちた: {e}"); }
            return true;
        }

        internal static float Arg(string[] a, string key, float def)
        {
            foreach (string s in a)
                if (s.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase)
                    && float.TryParse(s.Substring(key.Length + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) return v;
            return def;
        }

        /// <summary>消すかどうか（ValueCheck から呼ぶ）。</summary>
        internal static bool ShouldRemove(bool tamed, float dist, float radius, bool nearBuild) => !tamed && dist <= radius && !nearBuild;

        private static float Xz(Vector3 p, Vector3 q) { float dx = p.x - q.x, dz = p.z - q.z; return Mathf.Sqrt(dx * dx + dz * dz); }

        private static void Run(string[] a)
        {
            if (a.Length < 2) { Plugin.Log.LogWarning($"{Tag} 名前がない"); return; }
            string prefab = a[1];
            float radius = Arg(a, "radius", 300f), keep = Arg(a, "keepnear", 20f);
            bool remove = a.Any(s => s.Equals("remove", StringComparison.OrdinalIgnoreCase));
            if (!ZoneSystem.instance.FindClosestLocation("StartTemple", Vector3.zero, out ZoneSystem.LocationInstance li))
            { Plugin.Log.LogWarning($"{Tag} 石盤が表に無い"); return; }
            Vector3 temple = li.m_position;
            var all = Traverse.Create(ZDOMan.instance).Field("m_objectsByID").GetValue() as IDictionary;
            if (all == null) { Plugin.Log.LogWarning($"{Tag} m_objectsByID を読めなかった"); return; }

            int hash = prefab.GetStableHashCode(), creator = ZDOVars.s_creator;
            var builds = new List<Vector3>();
            var targets = new List<ZDO>();
            foreach (ZDO z in all.Values)
            {
                if (z == null) continue;
                Vector3 p = z.GetPosition();
                if (p.y > 4000f) continue;
                if (z.GetPrefab() == hash) targets.Add(z);
                else if (z.GetLong(creator) != 0L && Xz(p, temple) <= radius * 2f + keep) builds.Add(p);
            }
            int world = targets.Count, tamedAll = targets.Count(z => z.GetBool(ZDOVars.s_tamed)), removed = 0, keptTamed = 0, keptBuild = 0;
            Plugin.Log.LogInfo($"{Tag} {prefab}: ワールド全体 {world} 匹（飼いならし {tamedAll}）・石盤 ({temple.x:F0},{temple.y:F0},{temple.z:F0})・半径 {radius:F0}m・建物から {keep:F0}m は残す・{(remove ? "消す" : "数えるだけ")}");
            foreach (ZDO z in targets.OrderBy(z => Xz(z.GetPosition(), temple)))
            {
                Vector3 p = z.GetPosition();
                float d = Xz(p, temple);
                if (d > radius * 2f) continue;
                bool tamed = z.GetBool(ZDOVars.s_tamed);
                int level = z.GetInt(ZDOVars.s_level, 1);
                bool near = builds.Any(b => Xz(b, p) <= keep);
                bool kill = ShouldRemove(tamed, d, radius, near);
                string act = kill ? (remove ? "消した" : "消す対象") : tamed ? "残す（飼いならし）" : near ? "残す（建物の横）" : "残す（半径の外）";
                if (tamed && d <= radius) keptTamed++;
                else if (!tamed && near && d <= radius) keptBuild++;
                if (kill && remove)
                {
                    z.SetOwner(ZDOMan.GetSessionID());
                    ZDOMan.instance.DestroyZDO(z);
                    removed++;
                }
                Plugin.Log.LogInfo($"{Tag}   ({p.x:F0},{p.y:F0},{p.z:F0}) 石盤から {d:F0}m 星{level - 1} {(tamed ? "飼いならし" : "野生")} → {act}");
            }
            Plugin.Log.LogInfo($"{Tag} {prefab}: 消した {removed}・残した飼いならし {keptTamed}・残した建物の横の野生 {keptBuild}（半径 {radius:F0}m 以内）");
        }
    }
}
