using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **差し替えたコントローラーには攻撃の印（ステートの tag `attack`）が無い。**
    ///
    /// 本体の `Humanoid.InAttack()` は、今のステート（つなぎの途中は次のステートも）の tag が `attack` かどうか
    /// だけで決まる。長老のコントローラーは `MotionPack` が自作のものへ丸ごと差し替えていて、
    /// そのステートには tag が付いていないので、`InAttack()` がいつも false になる（[V-256]）。
    /// すると本体の次の守りが全部外れる:
    ///   - `MonsterAI.SelectBestAttack` … 攻撃中でなければ1秒ごとに武器を選び直す
    ///   - `Humanoid.EquipItem` … 攻撃中は持ち替えを断る
    ///   - `Humanoid.UnequipItem` … 外した武器が攻撃の実体の武器なら、実体を止めて捨てる
    ///   - `Humanoid.StartAttack` … 攻撃中は次の攻撃を始めない
    /// ⇒ 攻撃の途中で持ち替えが通り、当たる合図が届いた時には攻撃の実体が無い（当たりが出ない）。
    ///
    /// ここでは tag の代わりに**ステートの名前**で攻撃中かどうかを答える。
    /// 自作のコントローラーは、攻撃のステートの名前をトリガーの名前（`stomp0`・`scream`・`everheim_grab`…）と
    /// 同じにしてあるので、持っている武器の `m_attackAnimation`（と、その後ろに 0〜9 を付けたもの）を
    /// 攻撃のステートの名前として扱う。名前が違うステートは `ExtraStates` に書く。
    /// 本体が true と答えたときは何もしない（tag が付いているコントローラーではこれまでどおり）。
    /// </summary>
    internal static class AttackStateConfig
    {
        public const string Section = "67_AttackState";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Creatures;
        public static ConfigEntry<string> ExtraStates;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "攻撃のステートに居る間、本体の「攻撃中か」の問いに true と答える。" +
                "差し替えたコントローラーに攻撃の印（tag）が無く、攻撃の途中で武器を持ち替えて当たりが消えるのを防ぐ。");
            Creatures = config.Bind(Section, "Creatures", "gd_king",
                "効かせる生き物（prefab 名。カンマ区切り）。コントローラーを差し替えた生き物だけを書く。");
            ExtraStates = config.Bind(Section, "ExtraStates", "everheim_airgrab",
                "攻撃として扱うステートの名前（カンマ区切り）。" +
                "持っている武器のトリガー名（と、その後ろに 0〜9 を付けた名前）は自動で入るので、それと名前が違うものだけを書く。");
        }
    }

    internal static class AttackState
    {
        private sealed class Entry
        {
            public Animator Anim;
            public HashSet<int> States;
            public int Items = -2;
            public string Raw;
            public int Frame = -1;
            public bool In;
            public bool Pending;        // 攻撃を始めたが、アニメーターがまだ攻撃のステートへ移っていない
            public float PendingSince;
            public bool HasReleased;    // 当たる合図が済んだので「攻撃中」から外したステートがある
            public int Released;
        }

        /// <summary>
        /// 攻撃を始めてから、アニメーターが攻撃のステートへ移り始めるまで待つ上限（秒）。
        /// 🔴 コマ数（始めたコマと次のコマ）で切ってはいけない。別のつなぎ（歩き ⇔ 待機・約0.2秒）の途中で
        ///    トリガーを引くと、攻撃のステートへ移り始めるのはそのつなぎが終わった後になる。
        ///    先に「攻撃中」をやめると、本体の `Attack.Update` が「入った後に出た」と見て攻撃を止める
        ///    （`(!InAttack && m_wasInAttack) || m_abortAttack` → `Stop()`）。
        /// </summary>
        private const float PendingMax = 0.5f;

        // 🔴 対象でない個体は null を入れて覚える（プレイヤーを含む全 Humanoid が毎コマ何度も聞いてくるため）。
        private static readonly Dictionary<Humanoid, Entry> _entries = new Dictionary<Humanoid, Entry>();

        private static readonly AccessTools.FieldRef<Character, Animator> _charAnim =
            AccessTools.FieldRefAccess<Character, Animator>("m_animator");

        /// <summary>検証用: 0 = 効かせない／1 = 効かせる／-1 = 設定に従う。</summary>
        public static int ProbeOverride = -1;

        public static bool On =>
            ProbeOverride >= 0 ? ProbeOverride == 1
                               : AttackStateConfig.Enabled != null && AttackStateConfig.Enabled.Value;

        public static bool Check(Humanoid h)
        {
            Entry e = Get(h);
            if (e == null || e.Anim == null) return false;

            // アニメーターが進むのは1コマに1回なので、答えも1コマに1回だけ出す。
            int f = Time.frameCount;
            if (e.Frame == f) return e.In;
            e.Frame = f;

            Refresh(h, e);
            Animator a = e.Anim;
            int cur = a.GetCurrentAnimatorStateInfo(0).shortNameHash;
            bool trans = a.IsInTransition(0);
            int next = trans ? a.GetNextAnimatorStateInfo(0).shortNameHash : 0;

            // 外したステートを出たら、外した印を消す（次にそのステートへ入ったときは攻撃中と答える）。
            if (e.HasReleased && cur != e.Released && !(trans && next == e.Released)) e.HasReleased = false;

            // 本体と同じ形: 今のステートか、つなぎの途中なら次のステートが攻撃なら「攻撃中」。
            bool real = IsIn(e, cur) || (trans && IsIn(e, next));
            if (real) e.Pending = false;
            else if (e.Pending && Time.time - e.PendingSince > PendingMax) e.Pending = false;

            e.In = real || e.Pending;
            return e.In;
        }

        private static bool IsIn(Entry e, int state)
        {
            return e.States.Contains(state) && !(e.HasReleased && state == e.Released);
        }

        /// <summary>
        /// 攻撃を始めた（`Humanoid.StartAttack` が通った）。アニメーターが攻撃のステートへ移り始めるまでの間も
        /// 「攻撃中」と答える。この間に持ち替えが通ると、始めたばかりの攻撃の実体が捨てられる（[V-257]）。
        /// </summary>
        public static void OnStarted(Humanoid h)
        {
            if (!On) return;
            Entry e = Get(h);
            if (e == null || e.Anim == null) return;
            e.Pending = true;
            e.PendingSince = Time.time;
            e.Frame = -1;
        }

        /// <summary>
        /// 今の攻撃のステートを「攻撃中」から外す（当たる合図が済んだ手から、次の手へ早く進めるため）。
        /// 外すのはそのステートだけで、ステートを出たら元に戻る。外せたら true。
        /// </summary>
        public static bool Release(Humanoid h)
        {
            if (!On) return false;
            Entry e = Get(h);
            if (e == null || e.Anim == null) return false;

            Refresh(h, e);
            Animator a = e.Anim;
            int cur = a.GetCurrentAnimatorStateInfo(0).shortNameHash;
            if (a.IsInTransition(0))
            {
                int next = a.GetNextAnimatorStateInfo(0).shortNameHash;
                if (e.States.Contains(next)) cur = next;
            }
            if (!e.States.Contains(cur)) return false;

            e.HasReleased = true;
            e.Released = cur;
            e.Pending = false;
            e.Frame = -1;
            return true;
        }

        /// <summary>そのステートを攻撃として扱うか（検証の記録用）。</summary>
        public static bool IsAttackState(Humanoid h, int shortNameHash)
        {
            Entry e = Get(h);
            if (e == null) return false;
            Refresh(h, e);
            return e.States.Contains(shortNameHash);
        }

        private static Entry Get(Humanoid h)
        {
            if (h == null) return null;
            Entry e;
            if (_entries.TryGetValue(h, out e)) return e;

            if (_entries.Count >= 64) Prune();
            string who = Utils.GetPrefabName(h.gameObject);
            foreach (string c in AttackStateConfig.Creatures.Value.Split(','))
            {
                if (c.Trim() != who) continue;
                e = new Entry();
                e.Anim = _charAnim(h);
                break;
            }
            _entries[h] = e;
            return e;
        }

        /// <summary>持ち物か設定が変わったときだけ、攻撃のステートの一覧を作り直す。</summary>
        private static void Refresh(Humanoid h, Entry e)
        {
            Inventory inv = h.GetInventory();
            int n = inv != null ? inv.NrOfItems() : -1;
            string raw = AttackStateConfig.ExtraStates.Value;
            if (e.States != null && n == e.Items && raw == e.Raw) return;

            var set = new HashSet<int>();
            AddPrefabs(set, h.m_defaultItems);
            AddPrefabs(set, h.m_randomWeapon);
            if (inv != null)
                foreach (ItemDrop.ItemData it in inv.GetAllItems())
                    if (it != null) AddShared(set, it.m_shared);
            foreach (string s in raw.Split(','))
                if (s.Trim().Length > 0) set.Add(Animator.StringToHash(s.Trim()));

            e.States = set;
            e.Items = n;
            e.Raw = raw;
        }

        private static void AddPrefabs(HashSet<int> set, GameObject[] prefabs)
        {
            if (prefabs == null) return;
            foreach (GameObject go in prefabs)
            {
                ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                if (d != null && d.m_itemData != null) AddShared(set, d.m_itemData.m_shared);
            }
        }

        private static void AddShared(HashSet<int> set, ItemDrop.ItemData.SharedData sd)
        {
            if (sd == null) return;
            AddAnim(set, sd.m_attack);
            AddAnim(set, sd.m_secondaryAttack);
        }

        private static void AddAnim(HashSet<int> set, Attack a)
        {
            if (a == null || string.IsNullOrEmpty(a.m_attackAnimation)) return;
            // 本体はトリガー名の後ろに、連撃の段か、動きの候補の番号を付けて引く（`stomp0`・`stomp1`）。
            set.Add(Animator.StringToHash(a.m_attackAnimation));
            for (int i = 0; i < 10; i++) set.Add(Animator.StringToHash(a.m_attackAnimation + i));
        }

        private static void Prune()
        {
            // 🔴 消えた個体は Unity の == では null だが、辞書の鍵としては残っている。1つでも居たら全部捨てて作り直す。
            foreach (var kv in _entries)
                if (kv.Key == null) { _entries.Clear(); return; }
        }
    }

    [HarmonyPatch(typeof(Humanoid), "InAttack")]
    public static class Humanoid_InAttack_AttackState
    {
        private static void Postfix(Humanoid __instance, ref bool __result)
        {
            if (__result) return;
            if (!AttackState.On) return;
            try { if (AttackState.Check(__instance)) __result = true; }
            catch (Exception) { }
        }
    }

    [HarmonyPatch(typeof(Humanoid), "StartAttack")]
    public static class Humanoid_StartAttack_AttackState
    {
        private static void Postfix(Humanoid __instance, bool __result)
        {
            if (!__result) return;
            try { AttackState.OnStarted(__instance); }
            catch (Exception) { }
        }
    }
}
