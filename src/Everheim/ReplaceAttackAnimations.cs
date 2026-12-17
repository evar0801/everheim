using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Everheim
{
    /// <summary>
    /// 106_Replace の攻撃の動き — blacks7ar-WeaponsAttackAnimationManager 1.0.3（Thunderstore で非推奨）の作り直し（2026-11-18）。
    ///
    /// 元の働き（逆コンパイルで確認）: ゲームの場面（main）の ObjectDB.Awake の後で、yml の表
    ///   （武器の prefab 名 → Primary / Secondary）を m_attack / m_secondaryAttack の m_attackAnimation にそのまま入れ、
    ///   ObjectDB.UpdateRegisters を呼ぶ。空の欄は空のまま入れる。同じ名前が2回あれば後勝ち。
    /// こちら: 同じ表を dll に持つ（ReplaceAttackAnimationsData.cs・正本は tools/attack_animations.tsv）。
    ///   値の並びは本番の yml と同じ（`python tools/attack_animations.py check` で差0）。
    /// 🔴 書く時機: 元の mod の後置きが他の mod の後置きより前に走ったか後に走ったかは、読み込みの順で変わる。
    ///   どちらでも同じ結果になるよう、後置きの最初と最後の2回書く（同じ値なので2回目は何も変えない＝最後に足された武器も拾う）。
    /// 🔴 動きの名前（`evpm:ls|greatsword` など PlayerMotion の合図）は攻撃のときに読まれるので、起動時に入っていればよい。
    /// 🔴 連携の段が無い武器に、連携のある動き（battleaxe_attack など）を入れると、Attack.Start が番号の無い名前の合図を鳴らす。
    ///    プレイヤーの Animator には battleaxe_attack0〜2 しか無いので動きが出ず、振れない（2026-11-19 作者「鹿砕きをふるえない。エイクシュルから落ちる特注品のやつ」。
    ///    Therzie の大槌 SledgeStagbreaker_TW・Sledge*_TW・GreatClub_TW が battleaxe_attack）。KabutoWari.cs と同じ直し方で、1撃目の名前（…0）を入れる。
    /// </summary>
    internal static class ReplaceAttackAnimations
    {
        internal const string OriginalGuid = "blacks7ar.WeaponsAttackAnimationManager";

        internal static bool Active => Replace.On(Replace.AttackAnimations, OriginalGuid);

        private static bool _logged;
        private static readonly System.Reflection.MethodInfo UpdateRegisters = AccessTools.Method(typeof(ObjectDB), "UpdateRegisters");

        internal static int Apply(ObjectDB db)
        {
            Dictionary<string, List<ItemDrop.ItemData.SharedData>> byName = new Dictionary<string, List<ItemDrop.ItemData.SharedData>>(StringComparer.Ordinal);
            foreach (GameObject go in db.m_items)
            {
                if (go == null) continue;
                ItemDrop d = go.GetComponent<ItemDrop>();
                if (d == null || d.m_itemData == null || d.m_itemData.m_shared == null) continue;
                if (!byName.TryGetValue(go.name, out List<ItemDrop.ItemData.SharedData> list)) byName[go.name] = list = new List<ItemDrop.ItemData.SharedData>();
                list.Add(d.m_itemData.m_shared);
            }
            int hit = 0, changed = 0;
            foreach (string[] r in ReplaceAttackAnimationsData.Rows)
            {
                if (!byName.TryGetValue(r[0], out List<ItemDrop.ItemData.SharedData> shareds)) continue;
                hit++;
                foreach (ItemDrop.ItemData.SharedData s in shareds)
                {
                    if (Set(s.m_attack, r[1], r[0])) changed++;
                    if (Set(s.m_secondaryAttack, r[2], r[0])) changed++;
                }
            }
            return hit * 100000 + changed;
        }

        /// <summary>連携の段が無い攻撃に、番号つきでしか鳴らない動きを入れるときは1撃目の名前にする。変えたら true。</summary>
        private static bool Set(Attack a, string anim, string weapon)
        {
            if (a == null) return false;
            string want = anim;
            if (a.m_attackChainLevels <= 1 && NeedsNumber(anim))
            {
                want = anim + "0";
                if (_fixed.Add(weapon)) Plugin.Log.LogInfo($"[Everheim/置き換え] {weapon}: 連携の段が無いので「{anim}」を1撃目の「{want}」にした（番号の無い合図は Animator に無く、振れない）");
            }
            if (a.m_attackAnimation == want) return false;
            a.m_attackAnimation = want;
            return true;
        }

        private static readonly HashSet<string> _fixed = new HashSet<string>(StringComparer.Ordinal);
        private static HashSet<string> _triggers;
        /// <summary>Animator の一覧が読めないときに使う、番号つきでしか鳴らない動き（バニラのプレイヤーの連携の攻撃）。</summary>
        private static readonly string[] Chained = { "battleaxe_attack", "swing_longsword", "swing_axe", "knife_stab", "greatsword", "dual_knives", "atgeir_attack", "unarmed_attack", "mace_attack" };

        /// <summary>その名前では鳴らず、名前＋0 なら鳴るか（プレイヤーの Animator の合図の一覧で見る）。</summary>
        private static bool NeedsNumber(string anim)
        {
            if (string.IsNullOrEmpty(anim) || anim.StartsWith(PlayerMotion.TriggerPrefix, StringComparison.Ordinal) || char.IsDigit(anim[anim.Length - 1])) return false;
            if (_triggers == null)
            {
                try
                {
                    GameObject pl = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab("Player") : null;
                    Animator an = pl != null ? pl.GetComponentInChildren<Animator>(true) : null;
                    if (an != null && an.parameters != null && an.parameters.Length > 0)
                    {
                        _triggers = new HashSet<string>(StringComparer.Ordinal);
                        foreach (AnimatorControllerParameter prm in an.parameters) _triggers.Add(prm.name);
                    }
                }
                catch { }
            }
            if (_triggers != null) return !_triggers.Contains(anim) && _triggers.Contains(anim + "0");
            return Array.IndexOf(Chained, anim) >= 0;
        }

        private static void Run(ObjectDB db, string when)
        {
            if (db == null || db.m_items == null || db.m_items.Count <= 0) return;
            if (SceneManager.GetActiveScene().name != "main") return;
            if (!Active) return;
            int r = Apply(db);
            UpdateRegisters?.Invoke(db, null);
            if (!_logged || r % 100000 > 0)
                Plugin.Log.LogInfo("[Everheim/置き換え] 攻撃の動き（" + when + "）: 表 " + ReplaceAttackAnimationsData.Rows.Length + " 件のうち "
                    + (r / 100000) + " 件の武器が見つかり、" + (r % 100000) + " 箇所を書き換えた。");
            _logged = true;
        }

        [HarmonyPatch(typeof(ObjectDB), "Awake")]
        public static class ReplaceAttackAnimations_ObjectDB_Awake_First
        {
            [HarmonyPriority(Priority.First)]
            private static void Postfix(ObjectDB __instance)
            {
                try { Run(__instance, "最初"); }
                catch (Exception e) { FirstN.Log("replace.anims1", 3, "[Everheim/置き換え] 攻撃の動きで落ちた: " + e.Message); }
            }
        }

        [HarmonyPatch(typeof(ObjectDB), "Awake")]
        public static class ReplaceAttackAnimations_ObjectDB_Awake_Last
        {
            [HarmonyPriority(Priority.Last)]
            private static void Postfix(ObjectDB __instance)
            {
                try { Run(__instance, "最後"); }
                catch (Exception e) { FirstN.Log("replace.anims2", 3, "[Everheim/置き換え] 攻撃の動きで落ちた: " + e.Message); }
            }
        }
    }
}
