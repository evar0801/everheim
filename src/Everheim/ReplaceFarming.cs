using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using Splatform;
using UnityEngine;
using UnityEngine.Rendering;

namespace Everheim
{
    /// <summary>
    /// 106_Replace の農業 — Smoothbrain-Farming 2.2.2 と Grizzzly-MassFarming 1.12 を1つにした作り直し（2026-11-14）。スキルはバニラの農業（106）のまま。
    ///   元の挙動（逆コンパイルを読んで書き直した）:
    ///   ・植えた人の農業のレベルを作物の ZDO に記録する（"Farming Skill Level"・上流と同じ鍵＝今植わっている作物もそのまま効く）。
    ///     育つ時間 ÷(1 ＋ 記録 × (倍率−1))（本番 3＝農業100で3倍速）。記録が 0.5 以上なら、どの土地でも育つ。
    ///   ・育ち切ったとき、記録の確率で収穫が「倍率」倍（本番 2）。倍になった作物は、バニラの「高レベルでもう1つ」を止める（上流と同じ）。
    ///   ・農業30以上で、作物を見ると育ち具合（%）が出る。
    ///   ・収穫の伸びは止め、植えるときだけ伸びる（植えた1本ごとに +1。上流の配分と同じ）。
    ///   ・自分で植えた作物を収穫すると、農業のレベル÷20×1.5 m の中の同じく植えた作物もまとめて収穫（Farming の一括収穫）。
    ///   ・Shift を押しながら：植えると前後左右 5×5 にまとめて植わる（見本つき）／拾うと 5 m の中の同じ物をまとめて拾う・巣箱からまとめて取る（MassFarming）。
    ///     まとめて植えた分も1本ごとにスタミナと種を使い、鍬が傷む。スタミナは農業のレベル1ごとに 1% 減る（Farming の値）。
    /// 入れなかったもの（元にはあった）:
    ///   ・Farming 自身の一括植え付け（Shift で切り替え・レベルで列が増える）。MassFarming と同じ Shift を取り合っていたので、MassFarming の「押している間 5×5」1つにした。
    ///   ・作物を1本ずつ回す（本番 Off）・吸着の切り替え（Ctrl）。
    /// </summary>
    internal static class ReplaceFarmingConfig
    {
        private const string Section = "106_Replace.Farming";

        public static ConfigEntry<float> GrowSpeed, CropYield, MassRange;
        public static ConfigEntry<int> ShowProgressLevel, IgnoreBiomeLevel, HarvestInterval, StaminaPerLevel, GridWidth, GridLength;
        public static ConfigEntry<KeyCode> MassKey, PadKey;

        public static void Bind(ConfigFile c)
        {
            GrowSpeed = c.Bind(Section, "GrowSpeedFactor", 3f, "農業100で植えた作物の育つ速さの倍率（本番の値 3）。");
            CropYield = c.Bind(Section, "CropYieldFactor", 2f, "農業100で植えた作物の収穫の倍率（本番の値 2）。");
            ShowProgressLevel = c.Bind(Section, "ShowProgressLevel", 30, "作物の育ち具合が見える農業のレベル。0 で出さない（本番の値 30）。");
            IgnoreBiomeLevel = c.Bind(Section, "IgnoreBiomeLevel", 50, "どの土地でも育つ農業のレベル。0 で無効（本番の値 50）。");
            HarvestInterval = c.Bind(Section, "HarvestInterval", 20, "一括収穫の範囲が 1.5 m 広がる農業のレベルの刻み。0 で一括収穫しない（本番の値 20）。");
            StaminaPerLevel = c.Bind(Section, "StaminaReductionPerLevel", 1, "まとめて植えるときのスタミナを、農業1ごとに何%減らすか（本番の値 1）。");
            MassKey = c.Bind(Section, "MassKey", KeyCode.LeftShift, "押している間、まとめて植える・拾うキー（MassFarming の本番の値）。");
            PadKey = c.Bind(Section, "MassPadKey", KeyCode.JoystickButton4, "コントローラーで同じことをするボタン（MassFarming の本番の値）。");
            MassRange = c.Bind(Section, "MassPickupRange", 5f, "まとめて拾う範囲（m・本番の値 5）。");
            GridWidth = c.Bind(Section, "GridWidth", 5, "まとめて植える横の数（本番の値 5）。");
            GridLength = c.Bind(Section, "GridLength", 5, "まとめて植える縦の数（本番の値 5）。");
        }
    }

    internal static class ReplaceFarming
    {
        internal const string FarmingGuid = "org.bepinex.plugins.farming";
        internal const string MassGuid = "xeio.MassFarming";
        internal const string ZdoLevel = "Farming Skill Level";          // 上流と同じ
        internal const string ZdoYield = "Farming Yield Multiplier";     // 上流と同じ

        internal static bool Active => Replace.On(Replace.Farming, FarmingGuid, MassGuid);

        internal static bool MassHeld
        {
            get
            {
                try { return Input.GetKey(ReplaceFarmingConfig.MassKey.Value) || Input.GetKey(ReplaceFarmingConfig.PadKey.Value); }
                catch { return false; }
            }
        }

        internal static bool Planting;      // 自分が植えている最中（PlacePiece・まとめて植える）
        internal static float GrowFactor;   // Plant.Grow の中（育ち切った作物の記録）
        internal static bool InPick;        // Pickable.Interact の中（収穫の伸びを止める）

        internal static readonly AccessTools.FieldRef<Character, ZNetView> FNview = AccessTools.FieldRefAccess<Character, ZNetView>("m_nview");
        internal static readonly AccessTools.FieldRef<Plant, ZNetView> FPlantNview = AccessTools.FieldRefAccess<Plant, ZNetView>("m_nview");
        internal static readonly AccessTools.FieldRef<Pickable, ZNetView> FPickNview = AccessTools.FieldRefAccess<Pickable, ZNetView>("m_nview");
        internal static readonly AccessTools.FieldRef<Player, GameObject> FGhost = AccessTools.FieldRefAccess<Player, GameObject>("m_placementGhost");
        internal static readonly AccessTools.FieldRef<Player, PieceTable> FBuildPieces = AccessTools.FieldRefAccess<Player, PieceTable>("m_buildPieces");
        internal static readonly AccessTools.FieldRef<Player, bool> FNoCost = AccessTools.FieldRefAccess<Player, bool>("m_noPlacementCost");
        internal static readonly AccessTools.FieldRef<Player, int> FRotation = AccessTools.FieldRefAccess<Player, int>("m_placeRotation");
        internal static readonly AccessTools.FieldRef<Player, int> FInteractMask = AccessTools.FieldRefAccess<Player, int>("m_interactMask");
        internal static readonly System.Reflection.MethodInfo GetRightItem = AccessTools.Method(typeof(Humanoid), "GetRightItem");
        internal static readonly System.Reflection.MethodInfo BeehiveExtract = AccessTools.Method(typeof(Beehive), "Extract");

        internal static float ZdoFloat(ZNetView nv, string key)
        {
            ZDO z = nv != null && nv.IsValid() ? nv.GetZDO() : null;
            return z == null ? 0f : z.GetFloat(key, 0f);
        }

        internal static ItemDrop.ItemData RightItem(Player p)
        {
            return GetRightItem == null ? null : GetRightItem.Invoke(p, Array.Empty<object>()) as ItemDrop.ItemData;
        }
    }

    // ------------------------------------------------------------------
    // 植えた人の腕前を作物に記録・育つ速さ・土地
    // ------------------------------------------------------------------

    [HarmonyPatch(typeof(Player), nameof(Player.PlacePiece))]
    public static class ReplaceFarming_Player_PlacePiece
    {
        private static void Prefix() { ReplaceFarming.Planting = ReplaceFarming.Active; }
        private static void Finalizer() { ReplaceFarming.Planting = false; }
    }

    [HarmonyPatch(typeof(Plant), "Awake")]
    public static class ReplaceFarming_Plant_Awake
    {
        private static void Postfix(Plant __instance)
        {
            try
            {
                if (!ReplaceFarming.Active) return;
                ZNetView nv = ReplaceFarming.FPlantNview(__instance);
                if (nv == null || !nv.IsValid()) return;
                if (ReplaceFarming.Planting && Player.m_localPlayer != null)
                    nv.GetZDO().Set(ReplaceFarming.ZdoLevel, Player.m_localPlayer.GetSkillFactor(Skills.SkillType.Farming) + 1E-14f);
                int ignore = ReplaceFarmingConfig.IgnoreBiomeLevel.Value;
                if (ignore > 0 && nv.GetZDO().GetFloat(ReplaceFarming.ZdoLevel, 0f) >= ignore / 100f)
                    __instance.m_biome = (Heightmap.Biome)(-1);
            }
            catch (Exception e) { FirstN.Log("replace.farm.plant", 3, "[Everheim/置き換え] 農業: 作物の記録で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Plant), "GetGrowTime")]
    public static class ReplaceFarming_Plant_GetGrowTime
    {
        private static void Postfix(Plant __instance, ref float __result)
        {
            if (!ReplaceFarming.Active) return;
            float lv = ReplaceFarming.ZdoFloat(ReplaceFarming.FPlantNview(__instance), ReplaceFarming.ZdoLevel);
            __result /= 1f + lv * (ReplaceFarmingConfig.GrowSpeed.Value - 1f);
        }
    }

    [HarmonyPatch(typeof(Plant), nameof(Plant.Grow))]
    public static class ReplaceFarming_Plant_Grow
    {
        private static void Prefix(Plant __instance)
        {
            ReplaceFarming.GrowFactor = ReplaceFarming.Active ? ReplaceFarming.ZdoFloat(ReplaceFarming.FPlantNview(__instance), ReplaceFarming.ZdoLevel) : 0f;
        }

        private static void Finalizer() { ReplaceFarming.GrowFactor = 0f; }
    }

    /// <summary>育ち切ってできた収穫物に、収穫の倍率を決めて記録する（上流と同じ鍵）。記録のある収穫物は量を掛ける。</summary>
    [HarmonyPatch(typeof(Pickable), "Awake")]
    public static class ReplaceFarming_Pickable_Awake
    {
        private static void Postfix(Pickable __instance)
        {
            try
            {
                if (!ReplaceFarming.Active) return;
                ZNetView nv = ReplaceFarming.FPickNview(__instance);
                ZDO zdo = nv != null && nv.IsValid() ? nv.GetZDO() : null;
                if (zdo == null) return;
                int mult = zdo.GetInt(ReplaceFarming.ZdoYield, 1);
                float f = ReplaceFarming.GrowFactor;
                if (f > 0f)
                {
                    if (UnityEngine.Random.value < f)
                    {
                        float y = ReplaceFarmingConfig.CropYield.Value;
                        int whole = Mathf.FloorToInt(y);
                        mult = whole + (UnityEngine.Random.value < y - whole ? 1 : 0);
                    }
                    zdo.Set(ReplaceFarming.ZdoYield, mult);
                    if (mult > 0) __instance.m_maxLevelBonusChance = 0f;
                }
                __instance.m_amount *= mult;
            }
            catch (Exception e) { FirstN.Log("replace.farm.yield", 3, "[Everheim/置き換え] 農業: 収穫の量で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Plant), nameof(Plant.GetHoverText))]
    public static class ReplaceFarming_Plant_GetHoverText
    {
        private static readonly System.Reflection.MethodInfo TimeSincePlanted = AccessTools.Method(typeof(Plant), "TimeSincePlanted");
        private static readonly System.Reflection.MethodInfo GrowTime = AccessTools.Method(typeof(Plant), "GetGrowTime");

        private static void Postfix(Plant __instance, ref string __result)
        {
            try
            {
                int lv = ReplaceFarmingConfig.ShowProgressLevel.Value;
                if (!ReplaceFarming.Active || lv <= 0 || Player.m_localPlayer == null || TimeSincePlanted == null || GrowTime == null) return;
                if (Player.m_localPlayer.GetSkillFactor(Skills.SkillType.Farming) < lv / 100f) return;
                double since = Convert.ToDouble(TimeSincePlanted.Invoke(__instance, null));
                double grow = Convert.ToDouble(GrowTime.Invoke(__instance, null));
                if (grow <= 0) return;
                __result += "\n" + Math.Min(100.0, Math.Round(since / grow * 100.0)).ToString("0") + "%";
            }
            catch (Exception e) { FirstN.Log("replace.farm.hover", 3, "[Everheim/置き換え] 農業: 育ち具合で落ちた: " + e.Message); }
        }
    }

    // ------------------------------------------------------------------
    // 伸び（収穫では伸びない・植えるときだけ）／収穫
    // ------------------------------------------------------------------

    [HarmonyPatch(typeof(Pickable), nameof(Pickable.Interact))]
    public static class ReplaceFarming_Pickable_Interact
    {
        private static bool _inMass;
        private static readonly int PlantMask = LayerMask.GetMask("piece_nonsolid", "item");

        private static bool IsFarmed(Pickable p)
        {
            ZNetView nv = ReplaceFarming.FPickNview(p);
            ZDO z = nv != null && nv.IsValid() ? nv.GetZDO() : null;
            return z != null && z.GetInt(ReplaceFarming.ZdoYield, 0) > 0;
        }

        private static void Prefix(Pickable __instance, out bool __state)
        {
            bool on = ReplaceFarming.Active;
            ReplaceFarming.InPick = on;
            __state = !on || _inMass || ReplaceFarmingConfig.HarvestInterval.Value <= 0 || !IsFarmed(__instance);
        }

        [HarmonyPriority(300)]
        private static void Postfix(Pickable __instance, bool __state)
        {
            if (__state || Player.m_localPlayer == null) return;
            _inMass = true;
            try
            {
                float r = (int)(Player.m_localPlayer.GetSkillFactor(Skills.SkillType.Farming) * 100f / ReplaceFarmingConfig.HarvestInterval.Value) * 1.5f;
                if (r <= 0f) return;
                foreach (Collider col in Physics.OverlapSphere(__instance.transform.position, r, PlantMask))
                {
                    Pickable other = col.GetComponent<Pickable>() ?? (col.transform.parent != null ? col.transform.parent.GetComponent<Pickable>() : null);
                    if (other != null && other != __instance && IsFarmed(other)) other.Interact(Player.m_localPlayer, false, false);
                }
            }
            catch (Exception e) { FirstN.Log("replace.farm.harvest", 3, "[Everheim/置き換え] 農業: 一括収穫で落ちた: " + e.Message); }
            finally { _inMass = false; }
        }

        private static void Finalizer() { if (!_inMass) ReplaceFarming.InPick = false; }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.RaiseSkill))]
    public static class ReplaceFarming_Player_RaiseSkill
    {
        private static bool Prefix(Skills.SkillType skill)
        {
            return !(skill == Skills.SkillType.Farming && ReplaceFarming.InPick && ReplaceFarming.Active);
        }
    }

    /// <summary>Shift を押しながら拾う：5 m の中の同じ物をまとめて拾う／巣箱からまとめて取る（MassFarming と同じ）。</summary>
    [HarmonyPatch(typeof(Player), "Interact")]
    public static class ReplaceFarming_Player_Interact
    {
        private static void Prefix(Player __instance, GameObject go, bool hold, bool alt)
        {
            try
            {
                if (!ReplaceFarming.Active || go == null || hold || __instance.InAttack() || __instance.InDodge() || !ReplaceFarming.MassHeld) return;
                Interactable target = go.GetComponentInParent<Interactable>();
                int mask = ReplaceFarming.FInteractMask(__instance);
                float range = ReplaceFarmingConfig.MassRange.Value;
                if (target is Pickable pick)
                {
                    foreach (Collider col in Physics.OverlapSphere(go.transform.position, range, mask))
                    {
                        Pickable other = col != null ? col.gameObject.GetComponentInParent<Pickable>() : null;
                        if (other != null && other != pick && other.m_itemPrefab != null && pick.m_itemPrefab != null && other.m_itemPrefab.name == pick.m_itemPrefab.name)
                            other.Interact(__instance, false, alt);
                    }
                }
                else if (target is Beehive hive && ReplaceFarming.BeehiveExtract != null)
                {
                    foreach (Collider col in Physics.OverlapSphere(go.transform.position, range, mask))
                    {
                        Beehive other = col != null ? col.gameObject.GetComponentInParent<Beehive>() : null;
                        if (other != null && other != hive && PrivateArea.CheckAccess(other.transform.position, 0f, true, false))
                            ReplaceFarming.BeehiveExtract.Invoke(other, null);
                    }
                }
            }
            catch (Exception e) { FirstN.Log("replace.farm.pickup", 3, "[Everheim/置き換え] 農業: まとめて拾うで落ちた: " + e.Message); }
        }
    }

    // ------------------------------------------------------------------
    // Shift を押しながら植える：5×5（MassFarming と同じ考え。1.0 の呼び出しの形で書き直した）
    // ------------------------------------------------------------------

    [HarmonyPatch]
    public static class ReplaceFarming_MassPlant
    {
        private static Vector3 _placedPos;
        private static Quaternion _placedRot;
        private static Piece _placedPiece;
        private static bool _placed;
        private static int? _rotation;
        private static readonly int SpaceMask = LayerMask.GetMask("Default", "static_solid", "Default_small", "piece", "piece_nonsolid");
        private static GameObject[] _ghosts = new GameObject[0];
        private static Piece _fakeCost;

        [HarmonyPrefix, HarmonyPatch(typeof(Player), nameof(Player.TryPlacePiece))]
        private static void TryPlacePrefix(Player __instance)
        {
            if (ReplaceFarming.Active && ReplaceFarming.MassHeld && !_rotation.HasValue) _rotation = ReplaceFarming.FRotation(__instance);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Player), nameof(Player.TryPlacePiece))]
        private static void TryPlacePostfix(Player __instance, bool __result, Piece piece)
        {
            if (!ReplaceFarming.Active) return;
            _placed = __result;
            if (__result)
            {
                GameObject g = ReplaceFarming.FGhost(__instance);
                if (g != null) { _placedPos = g.transform.position; _placedRot = g.transform.rotation; }
                _placedPiece = piece;
            }
            if (ReplaceFarming.MassHeld && _rotation.HasValue) ReplaceFarming.FRotation(__instance) = _rotation.Value;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Player), "UpdatePlacement")]
        private static void UpdatePlacementPrefix(Player __instance)
        {
            _placed = false;
            if (ReplaceFarming.Active && ReplaceFarming.MassHeld && _rotation.HasValue) ReplaceFarming.FRotation(__instance) = _rotation.Value;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Player), "UpdatePlacement")]
        private static void UpdatePlacementPostfix(Player __instance)
        {
            try
            {
                if (!ReplaceFarming.Active) return;
                if (ReplaceFarming.MassHeld) _rotation = ReplaceFarming.FRotation(__instance);
                else _rotation = null;
                if (!_placed || _placedPiece == null || !ReplaceFarming.MassHeld) return;
                _placed = false;
                Plant plant = _placedPiece.GetComponent<Plant>();
                if (plant == null) return;
                Heightmap hm = Heightmap.FindHeightmap(_placedPos);
                if (hm == null) return;
                PieceTable table = ReplaceFarming.FBuildPieces(__instance);
                float staminaScale = Mathf.Max(0f, 1f - __instance.GetSkillFactor(Skills.SkillType.Farming) * 100f * ReplaceFarmingConfig.StaminaPerLevel.Value / 100f);
                foreach (Vector3 pos in Grid(_placedPos, plant, _placedRot))
                {
                    if (pos == _placedPos || (_placedPiece.m_cultivatedGroundOnly && !hm.IsCultivated(pos))) continue;
                    ItemDrop.ItemData tool = ReplaceFarming.RightItem(__instance);
                    if (tool == null) break;
                    float stamina = tool.m_shared.m_attack.m_attackStamina * staminaScale;
                    if (!__instance.HaveStamina(stamina)) { Hud.instance.StaminaBarUppgradeFlash(); break; }
                    if (!ReplaceFarming.FNoCost(__instance) && !__instance.HaveRequirements(_placedPiece, Player.RequirementMode.CanBuild)) break;
                    if (!HasGrowSpace(pos, _placedPiece.gameObject)) continue;
                    GameObject go;
                    ReplaceFarming.Planting = true;
                    try { go = UnityEngine.Object.Instantiate(_placedPiece.gameObject, pos, _placedRot); }
                    finally { ReplaceFarming.Planting = false; }
                    Piece p = go.GetComponent<Piece>();
                    if (p != null) p.SetCreator(__instance.GetPlayerID(), PlatformManager.DistributionPlatform.LocalUser.PlatformUserID);
                    _placedPiece.m_placeEffect.Create(pos, _placedRot, go.transform, 1f, -1, ZDOID.None);
                    Game.instance.IncrementPlayerStat(PlayerStatType.Builds, 1f, false);
                    __instance.ConsumeResources(_placedPiece.m_resources, 0, -1, 1);
                    __instance.UseStamina(stamina);
                    if (table != null) __instance.RaiseSkill(table.m_skill, 1f);
                    if (tool.m_shared.m_useDurability)
                    {
                        tool.m_durability -= tool.m_shared.m_useDurabilityDrain;
                        if (tool.m_durability <= 0f) break;
                    }
                }
            }
            catch (Exception e) { FirstN.Log("replace.farm.plant5", 3, "[Everheim/置き換え] 農業: まとめて植えるで落ちた: " + e.Message); }
        }

        private static List<Vector3> Grid(Vector3 origin, Plant plant, Quaternion rot)
        {
            int w = Mathf.Max(1, ReplaceFarmingConfig.GridWidth.Value), l = Mathf.Max(1, ReplaceFarmingConfig.GridLength.Value);
            float d = plant.m_growRadius * 2f;
            Vector3 left = rot * Vector3.left * d, fwd = rot * Vector3.forward * d;
            Vector3 row = origin - fwd * (l / 2) - left * (w / 2);
            var list = new List<Vector3>(w * l);
            for (int i = 0; i < l; i++)
            {
                Vector3 p = row;
                for (int j = 0; j < w; j++)
                {
                    p.y = ZoneSystem.instance.GetGroundHeight(p);
                    list.Add(p);
                    p += left;
                }
                row += fwd;
            }
            return list;
        }

        private static bool HasGrowSpace(Vector3 pos, GameObject go)
        {
            Plant plant = go.GetComponent<Plant>();
            return plant == null || Physics.OverlapSphere(pos, plant.m_growRadius, SpaceMask).Length == 0;
        }

        // ---- 見本（半透明の作物）----

        [HarmonyPrefix, HarmonyPatch(typeof(Player), "SetupPlacementGhost")]
        private static void SetupGhostPrefix(Player __instance)
        {
            if (ReplaceFarming.Active && ReplaceFarming.MassHeld && !_rotation.HasValue) _rotation = ReplaceFarming.FRotation(__instance);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Player), "SetupPlacementGhost")]
        private static void SetupGhostPostfix(Player __instance)
        {
            if (!ReplaceFarming.Active) return;
            if (ReplaceFarming.MassHeld && _rotation.HasValue) ReplaceFarming.FRotation(__instance) = _rotation.Value;
            DestroyGhosts();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Player), "UpdatePlacementGhost")]
        private static void UpdateGhostPostfix(Player __instance)
        {
            try
            {
                if (!ReplaceFarming.Active) { SetGhosts(false); return; }
                GameObject ghost = ReplaceFarming.FGhost(__instance);
                Plant plant = ghost != null && ghost.activeSelf && ReplaceFarming.MassHeld ? ghost.GetComponent<Plant>() : null;
                if (plant == null || !EnsureGhosts(__instance)) { SetGhosts(false); return; }
                Piece.Requirement req = ghost.GetComponent<Piece>().m_resources.FirstOrDefault(r => r.m_resItem != null && r.m_amount > 0);
                ItemDrop.ItemData tool = ReplaceFarming.RightItem(__instance);
                if (tool == null) { SetGhosts(false); return; }
                if (req != null) { _fakeCost.m_resources[0].m_resItem = req.m_resItem; _fakeCost.m_resources[0].m_amount = req.m_amount; }
                float stamina = __instance.GetStamina();
                float use = tool.m_shared.m_attack.m_attackStamina * Mathf.Max(0f, 1f - __instance.GetSkillFactor(Skills.SkillType.Farming) * 100f * ReplaceFarmingConfig.StaminaPerLevel.Value / 100f);
                Heightmap hm = Heightmap.FindHeightmap(ghost.transform.position);
                List<Vector3> grid = Grid(ghost.transform.position, plant, ghost.transform.rotation);
                bool cultivatedOnly = ghost.GetComponent<Piece>().m_cultivatedGroundOnly;
                for (int i = 0; i < _ghosts.Length && i < grid.Count; i++)
                {
                    Vector3 pos = grid[i];
                    if (ghost.transform.position == pos) { _ghosts[i].SetActive(false); continue; }
                    if (req != null) _fakeCost.m_resources[0].m_amount += req.m_amount;
                    _ghosts[i].transform.position = pos;
                    _ghosts[i].transform.rotation = ghost.transform.rotation;
                    _ghosts[i].SetActive(true);
                    bool bad = (cultivatedOnly && (hm == null || !hm.IsCultivated(pos)))
                        || !HasGrowSpace(pos, ghost)
                        || stamina < use
                        || (!ReplaceFarming.FNoCost(__instance) && req != null && !__instance.HaveRequirements(_fakeCost, Player.RequirementMode.CanBuild));
                    stamina -= use;
                    Piece gp = _ghosts[i].GetComponent<Piece>();
                    if (gp != null) gp.SetInvalidPlacementHeightlight(bad);
                }
            }
            catch (Exception e) { FirstN.Log("replace.farm.ghost", 3, "[Everheim/置き換え] 農業: 見本で落ちた: " + e.Message); SetGhosts(false); }
        }

        private static bool EnsureGhosts(Player player)
        {
            int n = Mathf.Max(1, ReplaceFarmingConfig.GridWidth.Value) * Mathf.Max(1, ReplaceFarmingConfig.GridLength.Value);
            if (_ghosts.Length != n || _ghosts.Length == 0 || _ghosts[0] == null)
            {
                DestroyGhosts();
                PieceTable table = ReplaceFarming.FBuildPieces(player);
                GameObject prefab = table != null ? table.GetSelectedPrefab() : null;
                if (prefab == null || prefab.GetComponent<Piece>() == null || prefab.GetComponent<Piece>().m_repairPiece) return false;
                _ghosts = new GameObject[n];
                for (int i = 0; i < n; i++) _ghosts[i] = MakeGhost(prefab);
            }
            if (_fakeCost == null)
            {
                _fakeCost = _ghosts[0].GetComponent<Piece>();
                _fakeCost.m_dlc = string.Empty;
                _fakeCost.m_resources = new[] { new Piece.Requirement() };
            }
            return true;
        }

        private static void DestroyGhosts()
        {
            foreach (GameObject g in _ghosts) if (g != null) UnityEngine.Object.Destroy(g);
            _ghosts = new GameObject[0];
            _fakeCost = null;
        }

        private static void SetGhosts(bool on)
        {
            foreach (GameObject g in _ghosts) if (g != null && g.activeSelf != on) g.SetActive(on);
        }

        private static GameObject MakeGhost(GameObject prefab)
        {
            ZNetView.m_forceDisableInit = true;
            GameObject g;
            try { g = UnityEngine.Object.Instantiate(prefab); }
            finally { ZNetView.m_forceDisableInit = false; }
            g.name = prefab.name;
            foreach (Joint j in g.GetComponentsInChildren<Joint>()) UnityEngine.Object.Destroy(j);
            foreach (Rigidbody rb in g.GetComponentsInChildren<Rigidbody>()) UnityEngine.Object.Destroy(rb);
            int layer = LayerMask.NameToLayer("ghost");
            foreach (Transform t in g.GetComponentsInChildren<Transform>()) t.gameObject.layer = layer;
            foreach (TerrainModifier tm in g.GetComponentsInChildren<TerrainModifier>()) UnityEngine.Object.Destroy(tm);
            foreach (GuidePoint gp in g.GetComponentsInChildren<GuidePoint>()) UnityEngine.Object.Destroy(gp);
            foreach (Light l in g.GetComponentsInChildren<Light>()) UnityEngine.Object.Destroy(l);
            Transform only = g.transform.Find("_GhostOnly");
            if (only != null) only.gameObject.SetActive(true);
            foreach (MeshRenderer mr in g.GetComponentsInChildren<MeshRenderer>())
            {
                if (mr.sharedMaterial == null) continue;
                Material[] mats = mr.sharedMaterials;
                for (int k = 0; k < mats.Length; k++)
                {
                    if (mats[k] == null) continue;
                    var m = new Material(mats[k]);
                    m.SetFloat("_RippleDistance", 0f);
                    m.SetFloat("_ValueNoise", 0f);
                    mats[k] = m;
                }
                mr.sharedMaterials = mats;
                mr.shadowCastingMode = ShadowCastingMode.Off;
            }
            return g;
        }
    }
}
