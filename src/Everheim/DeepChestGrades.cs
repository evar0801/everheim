using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 深層ダンジョンの箱に段（300_ChestTier の 1〜5）を付ける（2026-11-24）。
    ///
    /// それまで段（ZDO の everheim_chest_grade）を付けるのは試験の ChestTier.Place だけで、本物のダンジョンの箱は全部 段0＝バニラの箱のままだった
    /// （まとめての E2E の ddchests「箱 22・段つき 0」で分かった）。
    /// 設計の推奨（要件 D-21・docs/design/dungeon_spec.md「普通の部屋は階層が深いほど1〜3段、レアな部屋は4〜5段」・作者未決裁）に合わせて、
    /// 生成（Full）の後に、その層の範囲の中の段の無い箱へ段を付け、見た目（Decorate）と中身（Fill）を段のものに入れ替える。
    /// レアな部屋＝ RareRooms の名前を持つ部屋（既定は KitRooms の層の主の部屋 LayerLord）の中の箱。
    /// </summary>
    internal static class DeepChestGrades
    {
        private const string Tag = "[Everheim/深層・箱の段]";
        public static ConfigEntry<string> LayerGrades, RareGrades, RareRooms;

        public static void Bind(ConfigFile c)
        {
            LayerGrades = c.Bind(ChestTierConfig.Section, "LayerGrades", "1:1,2:2,4:3", "深層の普通の部屋の箱の段（層:段。その層から上はその段）。");
            RareGrades = c.Bind(ChestTierConfig.Section, "RareGrades", "1:4,5:5", "深層のレアな部屋の箱の段（層:段）。");
            RareRooms = c.Bind(ChestTierConfig.Section, "RareRooms", "LayerLord", "レアな部屋の名前に含まれる語（カンマ区切り）。");
        }

        internal static int Pick(string table, int layer)
        {
            int best = 0, bestAt = int.MinValue;
            foreach (string kv in (table ?? "").Split(','))
            {
                int i = kv.IndexOf(':');
                if (i <= 0 || !int.TryParse(kv.Substring(0, i).Trim(), out int at) || !int.TryParse(kv.Substring(i + 1).Trim(), out int g)) continue;
                if (at <= layer && at > bestAt) { bestAt = at; best = g; }
            }
            return Mathf.Clamp(best, 1, 5);
        }

        private static bool InRoom(Room r, Vector3 p)
        {
            Vector3 l = Quaternion.Inverse(r.transform.rotation) * (p - r.transform.position);
            return Mathf.Abs(l.x) <= r.m_size.x / 2f + 0.5f && Mathf.Abs(l.z) <= r.m_size.z / 2f + 0.5f && Mathf.Abs(l.y) <= r.m_size.y / 2f + 2f;
        }

        private static bool IsRare(List<Room> rooms, Vector3 p)
        {
            foreach (Room r in rooms)
            {
                if (r == null || !InRoom(r, p)) continue;
                if (DeepLayout.IsRare(r)) return true;   // 下り口の無い道の奥・普通の部屋の 3〜6%（DeepLayout.MarkRare・要件 R2）
                string n = r.name ?? "";
                foreach (string w in (RareRooms.Value ?? "").Split(','))
                    if (w.Trim().Length > 0 && n.IndexOf(w.Trim(), StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        /// <summary>生成（Full）の後にサーバーで呼ぶ。</summary>
        internal static void Assign(DungeonGenerator dg, int layer, List<Room> rooms, int seed)
        {
            if (ChestTierConfig.Enabled == null || !ChestTierConfig.Enabled.Value || dg == null || rooms == null || rooms.Count == 0) return;
            Bounds b = DeepDungeon.BoundsOf(dg, rooms);
            int normal = 0, rare = 0;
            foreach (Container c in UnityEngine.Object.FindObjectsOfType<Container>())
            {
                if (c == null || !b.Contains(c.transform.position)) continue;
                ZNetView nv = c.GetComponent<ZNetView>();
                if (nv == null || !nv.IsValid() || !nv.IsOwner()) continue;
                ZDO z = nv.GetZDO();
                if (z.GetInt(ChestTier.GradeKey, 0) > 0) continue;
                if (Utils.GetPrefabName(c.gameObject).IndexOf("TreasureChest", StringComparison.OrdinalIgnoreCase) < 0) continue;   // 置いた箱・樽などは除く
                bool isRare = IsRare(rooms, c.transform.position);
                int g = isRare ? Pick(RareGrades.Value, layer) : Pick(LayerGrades.Value, layer);
                z.Set(ChestTier.GradeKey, g);
                z.Set(ChestTier.RareKey, isRare);
                Vector3 p = c.transform.position;
                var rng = new System.Random(seed ^ ((int)(p.x * 31f) * 73856093) ^ ((int)(p.z * 31f) * 19349663) ^ ((int)p.y * 83492791));
                ChestTier.Decorate(c, g);
                ChestTier.Fill(c, g, isRare, rng);
                if (isRare) rare++; else normal++;
            }
            Plugin.Log.LogInfo($"{Tag} 層{layer}: 箱に段を付けた 普通 {normal}（段 {Pick(LayerGrades.Value, layer)}）・レア {rare}（段 {Pick(RareGrades.Value, layer)}）");
        }
    }
}
