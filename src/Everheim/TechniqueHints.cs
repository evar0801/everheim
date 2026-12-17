using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 右下の操作の札（バニラの KeyHints の戦いの札）に、今の装備ですぐ出せる Everheim の技を2行まで足す（2026-11-24）。
    /// 何を出すかは技の一覧（TechniquePage.cs の MoveList・HintNow）だけを読む。盾を持てば「シールドバッシュ  マウス-2 + マウス-1」。
    /// 札の行は、戦いの札のキーの箱が1つの行（副次攻撃の行）を写して作る（DodgeShortcut の回避の札と同じく、写した行の「Key」の字を書き換える）。
    /// 写した行の「Key」の字にキー、もう1つの字に技の名前を入れる。読み方の説明は置かない。
    /// </summary>
    [HarmonyPatch(typeof(KeyHints), "UpdateHints")]
    internal static class TechniqueHints
    {
        public const int Max = 2;
        private const string RowName = "everheim_move_hint";
        private static readonly List<GameObject> _rows = new List<GameObject>();
        private static KeyHints _owner;
        private static float _next;
        /// <summary>直前に出した札の技（試験が見る）。</summary>
        internal static string LastShown = "";

        public static readonly string UiLabTitle = "右下の操作の札（盾を持ったときの技）";
        public static readonly string UiLabHost = "hud";

        private static void Postfix(KeyHints __instance)
        {
            try { Apply(__instance, Player.m_localPlayer, false); }
            catch (Exception e) { FirstN.Log("mh_upd", 3, $"{MoveList.Tag} 札を出せなかった: {e.Message}"); }
        }

        /// <summary>
        /// 札の行の写し元: 戦いの札のキーボードの並び（m_secondaryAttackKB の親）の直下の行のうち、字の「Key」を持つ行。名前に Dodge を含む行を先に選ぶ。
        /// 🔴 ui_lab で見た並び（2026-11-24）: KeyHints/CombatHints/Keyboard/{PrimaryAttack,…}。行の中の key_bkg は LayoutGroup を持つので、上へたどる形では行で止まらない。
        /// </summary>
        private static Transform Template(KeyHints kh)
        {
            if (kh?.m_combatHints == null) return null;
            Transform row = kh.m_secondaryAttackKB != null ? kh.m_secondaryAttackKB.transform.parent : null;
            if (row == null) return null;
            List<Transform> rows = row.Cast<Transform>()
                .Where(c => !c.name.StartsWith(RowName, StringComparison.Ordinal) && c.GetComponentsInChildren<TMP_Text>(true).Any(t => t.name == "Key"))
                .ToList();
            // キーの箱が1つの行を写す（回避の行は箱が2つで、1つ目の箱にだけ字が入り、もう1つが空の箱で残った・2026-11-24 ui_lab）
            Func<Transform, int> keys = c => c.GetComponentsInChildren<TMP_Text>(true).Count(t => t.name == "Key");
            return rows.FirstOrDefault(c => keys(c) == 1 && c.name.IndexOf("Secondary", StringComparison.OrdinalIgnoreCase) >= 0)
                   ?? rows.FirstOrDefault(c => keys(c) == 1) ?? rows.FirstOrDefault();
        }

        private static void Ensure(KeyHints kh)
        {
            if (_owner == kh && _rows.Count == Max && _rows.All(r => r != null)) return;
            foreach (GameObject r in _rows) if (r != null) UnityEngine.Object.Destroy(r);
            _rows.Clear();
            _owner = kh;
            Transform tpl = Template(kh);
            if (tpl == null) { FirstN.Log("mh_tpl", 2, $"{MoveList.Tag} 札の写し元（回避の行）が見つからない"); return; }
            for (int i = 0; i < Max; i++)
            {
                GameObject go = UnityEngine.Object.Instantiate(tpl.gameObject, tpl.parent);
                go.name = RowName + i;
                foreach (Component c in go.GetComponentsInChildren<Component>(true))
                    if (c != null && c.GetType().Name == "Localize") UnityEngine.Object.DestroyImmediate(c);
                go.transform.SetSiblingIndex(i);   // 並びの左の端（バニラの札の前）
                go.SetActive(false);
                _rows.Add(go);
            }
        }

        internal static void Apply(KeyHints kh, Player p, bool force)
        {
            if (kh == null) return;
            if (!force && Time.unscaledTime < _next && _owner == kh) return;
            _next = Time.unscaledTime + 0.25f;
            bool combat = kh.m_combatHints != null && kh.m_combatHints.activeInHierarchy;
            if (!combat && !force) { foreach (GameObject r in _rows) if (r != null) r.SetActive(false); return; }
            Ensure(kh);
            List<MoveInfo> now = p == null ? new List<MoveInfo>() : MoveList.HintsNow(p, Max);
            for (int i = 0; i < _rows.Count; i++)
            {
                GameObject row = _rows[i];
                if (row == null) continue;
                if (i >= now.Count) { row.SetActive(false); continue; }
                MoveInfo m = now[i];
                TMP_Text[] texts = row.GetComponentsInChildren<TMP_Text>(true);
                TMP_Text key = texts.FirstOrDefault(t => t.name == "Key") ?? texts.LastOrDefault();
                TMP_Text label = texts.FirstOrDefault(t => t != key);
                if (key != null) { key.text = MoveList.KeyText(p, m); key.gameObject.SetActive(true); }
                if (label != null) label.text = m.Name;
                row.SetActive(true);
            }
            string shown = string.Join(",", now.Select(m => m.Id));
            if (shown != LastShown)
            {
                LastShown = shown;
                Plugin.Log.LogInfo($"{MoveList.Tag} 札: {(shown.Length == 0 ? "-" : shown)}");
            }
        }

        private static string Path(Transform t)
        {
            if (t == null) return "-";
            string s = t.name;
            for (Transform u = t.parent; u != null; u = u.parent) s = u.name + "/" + s;
            return s;
        }

        /// <summary>ui_lab の入口: HUD の戦いの札を出し、盾を持った形で札を足す（見本の装備が無いときは全部の札の技を出す）。</summary>
        public static GameObject UiLabPreview(Hud hud)
        {
            KeyHints kh = hud != null ? hud.transform.root.GetComponentInChildren<KeyHints>(true) : null;
            if (kh == null) kh = Resources.FindObjectsOfTypeAll<KeyHints>().FirstOrDefault();
            if (kh == null) return null;
            kh.gameObject.SetActive(true);
            foreach (GameObject other in new[] { kh.m_buildHints, kh.m_inventoryHints, kh.m_inventoryWithContainerHints, kh.m_fishingHints, kh.m_barberHints, kh.m_radialHints })
                if (other != null) other.SetActive(false);
            if (kh.m_combatHints != null) kh.m_combatHints.SetActive(true);
            for (Transform t = kh.m_secondaryAttackKB != null ? kh.m_secondaryAttackKB.transform : null; t != null && t != kh.transform; t = t.parent) t.gameObject.SetActive(true);
            Transform tpl = Template(kh);
            Plugin.Log.LogInfo($"{MoveList.Tag} 札の写し元: {Path(tpl)}（並び {Path(tpl != null ? tpl.parent : null)}・子 {(tpl != null && tpl.parent != null ? string.Join(",", tpl.parent.Cast<Transform>().Select(c => c.name + (c.gameObject.activeSelf ? "" : "(隠)"))) : "-")}）");
            Ensure(kh);
            List<MoveInfo> all = MoveList.All().Where(m => m.HintNow != null).Take(Max).ToList();
            Player p = Player.m_localPlayer;
            for (int i = 0; i < _rows.Count; i++)
            {
                if (_rows[i] == null) continue;
                if (i >= all.Count) { _rows[i].SetActive(false); continue; }
                TMP_Text[] texts = _rows[i].GetComponentsInChildren<TMP_Text>(true);
                TMP_Text key = texts.FirstOrDefault(t => t.name == "Key") ?? texts.LastOrDefault();
                TMP_Text label = texts.FirstOrDefault(t => t != key);
                if (key != null) { key.text = MoveList.KeyText(p, all[i]); key.gameObject.SetActive(true); }
                if (label != null) label.text = all[i].Name;
                _rows[i].SetActive(true);
            }
            return kh.m_combatHints != null ? kh.m_combatHints : kh.gameObject;
        }
    }
}
