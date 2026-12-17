using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 死中に活を得る（パッシブ・106 の技の画面と 105_SkillSystem の SP で覚える・最大レベル 1）。
    ///
    /// 作者の言葉（2026-11-18）:
    ///   「task1.HP1で耐えるパッシブスキルを作りたい。以下に要件
    ///    ・HPが20%以上あった時、クールタイム5分でHP1で耐えるのと、状態異常全解除と10秒の無効化」
    ///
    /// 読み方（Claude が決めた・覆せる）: 死ぬはずの一撃を受ける直前の体力が最大の20%以上なら、体力1で残す。
    /// 同時に状態異常（下の一覧）を全部消し、10秒は一覧の状態異常を新しく受けない（ダメージは受ける）。発動したら5分は発動しない。
    ///
    /// 割り込み先（1.0 の assembly_valheim.dll を tools\dumpil.ps1 で読んだ・2026-11-18）:
    ///   Character::ApplyDamage(HitData, bool, bool, DamageModifier) … 体力を SetHealth で減らすだけで、OnDeath は呼ばない。
    ///     死ぬのは後の Character::CheckDeath（マントの復活 CapeRevive.cs が前置きを持つ）。
    ///     → ApplyDamage の前置きで減る前の体力を控え、後置きで「0以下・まだ死んでいない」なら体力1へ戻す。
    ///       CheckDeath より先に効くので、死中に活を得るが出たときマントの復活は使われない（死中に活を得るが待ちの間はマントが受ける）。
    ///   SEMan::AddStatusEffect(StatusEffect, …) と SEMan::Internal_AddStatusEffect(int, …)（持ち主の端末で付ける入口）
    ///     → 無効の間、一覧の状態異常なら付けずに null を返す。
    /// マルチ: プレイヤーの RPC_Damage・状態異常の付与は本人（持ち主）の端末で走るので、本人の端末だけで判定する。
    /// 待ち時間は Player.m_customData に残り秒で持つ（入り直しても残る・ゲームの外では減らない）。
    /// アイコンは専用の絵（ChatGPT でバニラの状態アイコンを見本に描いた・Resources/skill_icons/LastStand*.png・2026-11-18 作者「バニラのアイコンだと勘違い引き起こすから、専用のアイコン用意しよう」）。
    /// </summary>
    internal static class LastStandConfig
    {
        public const string Section = "108_LastStand";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<int> Cost;
        public static ConfigEntry<float> MinHealthPct, Cooldown, ImmuneSeconds;
        public static ConfigEntry<string> Ailments, ActiveIcon, CooldownIcon;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "死中に活を得る（体力が十分ある所から死ぬ一撃を受けたら体力1で残る）を覚えられるようにする。");
            Cost = c.Bind(Section, "Cost", 10, "死中に活を得るを覚える SP（推奨で決めた値・挑発と同じ 10）。");
            MinHealthPct = c.Bind(Section, "MinHealthPct", 0.2f, "一撃を受ける直前の体力が、最大のこの割合以上なら耐える（2026-11-18 作者「HPが20%以上あった時」）。");
            Cooldown = c.Bind(Section, "Cooldown", 300f, "発動してから次に発動できるまでの秒数（作者「クールタイム5分」）。");
            ImmuneSeconds = c.Bind(Section, "ImmuneSeconds", 10f, "発動の後、下の状態異常を受けない秒数（作者「10秒の無効化」）。");
            Ailments = c.Bind(Section, "Ailments",
                "Burning,Frost,Poison,Lightning,Spirit,Wet,Smoked,Tared,Slimed,Cold,Freezing,Immobilized,ImmobilizedAshlands,Harpooned,Staggering",
                "発動で消し、無効の間は受けない状態異常（StatusEffect の名前・カンマ区切り）。無い名前は何もしない。");
            ActiveIcon = c.Bind(Section, "ActiveIcon", "CorpseRun,Rested", "専用のアイコン（Resources/skill_icons/LastStand.png）が読めないときだけ、無効の間に借りる状態効果（左から探す）。");
            CooldownIcon = c.Bind(Section, "CooldownIcon", "SoftDeath,CorpseRun", "専用のアイコン（Resources/skill_icons/LastStand_Cd.png）が読めないときだけ、待ちの間に借りる状態効果（左から探す）。");

            ServerConfig.Register("lsOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("lsCost", () => Cost.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("lsMin", () => MinHealthPct.Value.ToString("R", CultureInfo.InvariantCulture));
            ServerConfig.Register("lsCd", () => Cooldown.Value.ToString("R", CultureInfo.InvariantCulture));
            ServerConfig.Register("lsImm", () => ImmuneSeconds.Value.ToString("R", CultureInfo.InvariantCulture));
            ServerConfig.Register("lsList", () => Ailments.Value);
        }

        public static bool On => Enabled != null && ServerConfig.GetInt("lsOn", Enabled.Value ? 1 : 0) == 1;
        public static int Sp => Math.Max(0, Cost == null ? 10 : ServerConfig.GetInt("lsCost", Cost.Value));
        public static float Min => Mathf.Clamp01(MinHealthPct == null ? 0.2f : ServerConfig.GetFloat("lsMin", MinHealthPct.Value));
        public static float Cd => Mathf.Max(0f, Cooldown == null ? 300f : ServerConfig.GetFloat("lsCd", Cooldown.Value));
        public static float Imm => Mathf.Max(0f, ImmuneSeconds == null ? 10f : ServerConfig.GetFloat("lsImm", ImmuneSeconds.Value));

        private static string _listSrc;
        private static HashSet<int> _hashes = new HashSet<int>();
        private static HashSet<string> _names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>状態異常の一覧（名前のハッシュ）。設定が変わったら作り直す。</summary>
        public static HashSet<int> AilmentHashes()
        {
            string src = Ailments == null ? "" : ServerConfig.GetString("lsList", Ailments.Value) ?? "";
            if (src != _listSrc)
            {
                _listSrc = src;
                _names = new HashSet<string>(src.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0),
                    StringComparer.OrdinalIgnoreCase);
                _hashes = new HashSet<int>(_names.Select(n => n.GetStableHashCode()));
            }
            return _hashes;
        }

        public static bool IsAilment(StatusEffect se)
        {
            if (se == null) return false;
            HashSet<int> h = AilmentHashes();
            return h.Contains(se.NameHash()) || _names.Contains(se.name);
        }
    }

    internal static class LastStand
    {
        public const string Tag = "[Everheim/死中に活]";
        public const string CdKey = "everheim.laststand.cd";   // 待ちの残り秒（m_customData）
        public const string SeActive = "Everheim_LastStand";
        public const string SeCooldown = "Everheim_LastStand_Cd";
        private static readonly int ActiveHash = SeActive.GetStableHashCode();
        private static readonly int CdHash = SeCooldown.GetStableHashCode();

        private static float _immuneUntil = -999f;
        private static Player _immunePlayer;
        private static float _tickAcc;

        // ApplyDamage の前置きで控えた、減る前の体力（本人だけ）。前置きが飛ばされたら後置きは何もしない
        private static float _pre = -1f;

        /// <summary>本人が覚えていて、待ちが明けているか。</summary>
        internal static bool Learned(Player p)
        {
            if (!LastStandConfig.On || p == null) return false;
            SkillState st = SkillSystem.Of(p);
            return st != null && st.LastStand;
        }

        internal static float CooldownLeft(Player p)
        {
            if (p?.m_customData == null) return 0f;
            return p.m_customData.TryGetValue(CdKey, out string s) && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? Mathf.Max(0f, v) : 0f;
        }

        private static void SetCooldown(Player p, float sec)
        {
            if (p?.m_customData == null) return;
            if (sec <= 0f) p.m_customData.Remove(CdKey);
            else p.m_customData[CdKey] = sec.ToString("0.#", CultureInfo.InvariantCulture);
        }

        internal static bool Immune(Character c) => c != null && ReferenceEquals(c, _immunePlayer) && Time.time < _immuneUntil;

        // ---------------- 割り込み ----------------

        internal static void BeforeApplyDamage(Character c)
        {
            Player p = c as Player;
            _pre = (object)p != null && p == Player.m_localPlayer ? p.GetHealth() : -1f;
        }

        internal static void AfterApplyDamage(Character c)
        {
            float before = _pre;
            _pre = -1f;
            if (before <= 0f) return;
            Player p = c as Player;
            if ((object)p == null || p != Player.m_localPlayer || !p.IsOwner()) return;
            if (p.IsDead() || p.GetHealth() > 0f) return;
            if (!Learned(p)) return;
            float max = p.GetMaxHealth();
            if (before < max * LastStandConfig.Min - 0.001f)
            {
                FirstN.Log("ls_low", 5, $"{Tag} 耐えない: 受ける前の体力 {before:0.#} / 最大 {max:0.#}（{LastStandConfig.Min * 100f:0}% 未満）");
                return;
            }
            float left = CooldownLeft(p);
            if (left > 0f)
            {
                FirstN.Log("ls_cd", 5, $"{Tag} 耐えない: 待ちの残り {left:0} 秒");
                return;
            }
            Fire(p, before, max);
        }

        /// <summary>体力1で残し、状態異常を消し、無効と待ちを始める。</summary>
        internal static void Fire(Player p, float before, float max)
        {
            p.SetHealth(1f);
            int cleared = ClearAilments(p);
            _immunePlayer = p;
            _immuneUntil = Time.time + LastStandConfig.Imm;
            SetCooldown(p, LastStandConfig.Cd);
            ShowIcon(p, ActiveHash, LastStandConfig.Imm);
            ShowIcon(p, CdHash, LastStandConfig.Cd);
            Plugin.Log.LogInfo($"{Tag} 発動: 受ける前の体力 {before:0.#} / 最大 {max:0.#} → 1・状態異常 {cleared} 件を消した・無効 {LastStandConfig.Imm:0.#} 秒・待ち {LastStandConfig.Cd:0} 秒");
        }

        internal static int ClearAilments(Player p)
        {
            SEMan sem = p.GetSEMan();
            if (sem == null) return 0;
            int n = 0;
            foreach (StatusEffect se in sem.GetStatusEffects().ToList())
            {
                if (!LastStandConfig.IsAilment(se)) continue;
                if (sem.RemoveStatusEffect(se, true)) n++;
            }
            return n;
        }

        /// <summary>SEMan に付けようとしたものを止めるか（無効の間の状態異常）。</summary>
        internal static bool Block(Character owner, StatusEffect se, int hash)
        {
            if (!Immune(owner)) return false;
            bool hit = se != null ? LastStandConfig.IsAilment(se) : LastStandConfig.AilmentHashes().Contains(hash);
            if (hit) FirstN.Log("ls_block", 10, $"{Tag} 無効の間なので付けない: {(se != null ? se.name : hash.ToString(CultureInfo.InvariantCulture))}");
            return hit;
        }

        private static void ShowIcon(Player p, int hash, float ttl)
        {
            SEMan sem = p.GetSEMan();
            if (sem == null || ttl <= 0f) return;
            StatusEffect se = sem.GetStatusEffect(hash) ?? sem.AddStatusEffect(hash, true);
            if (se == null) return;
            se.m_ttl = ttl;
            se.ResetTime();
        }

        /// <summary>本人の毎フレーム。待ちを1秒刻みで減らし、アイコンが落ちていれば付け直す（死んだ後・入り直した後）。</summary>
        internal static void LocalUpdate(Player p, float dt)
        {
            _tickAcc += dt;
            if (_tickAcc < 1f) return;
            float whole = Mathf.Floor(_tickAcc);
            _tickAcc -= whole;
            float left = CooldownLeft(p);
            if (left <= 0f) return;
            left = Mathf.Max(0f, left - whole);
            SetCooldown(p, left);
            SEMan sem = p.GetSEMan();
            if (left > 0f && sem != null && !p.IsDead() && sem.GetStatusEffect(CdHash) == null) ShowIcon(p, CdHash, left);
        }

        // ---------------- アイコンの状態効果 ----------------

        internal static void RegisterEffects(ObjectDB db)
        {
            if (db == null || db.m_StatusEffects == null) return;
            var have = new HashSet<string>(db.m_StatusEffects.Where(s => s != null).Select(s => s.name), StringComparer.Ordinal);
            int added = 0;
            if (!have.Contains(SeActive)) { db.m_StatusEffects.Add(Make(SeActive, "死中に活を得る", ReplaceSkillIcons.Get("LastStand") ?? Icon(db, LastStandConfig.ActiveIcon), 10f)); added++; }
            if (!have.Contains(SeCooldown)) { db.m_StatusEffects.Add(Make(SeCooldown, "死中の反動", ReplaceSkillIcons.Get("LastStand_Cd") ?? Icon(db, LastStandConfig.CooldownIcon), 300f)); added++; }
            if (added == 0) return;
            var upd = AccessTools.Method(typeof(ObjectDB), "UpdateRegisters");
            if (upd != null)
            {
                try { upd.Invoke(db, null); }
                catch (Exception e) { Plugin.Log.LogWarning(Tag + " ObjectDB.UpdateRegisters で例外: " + e.Message); }
            }
            Plugin.Log.LogInfo($"{Tag} 状態効果を {added} 件登録した。");
        }

        private static SE_Stats Make(string assetName, string shown, Sprite icon, float ttl)
        {
            SE_Stats se = ScriptableObject.CreateInstance<SE_Stats>();
            se.name = assetName;   // 🔴 ハッシュはこの name から取られる
            se.m_name = shown;
            se.m_tooltip = "";
            se.m_icon = icon;
            se.m_ttl = ttl;
            return se;
        }

        private static Sprite Icon(ObjectDB db, ConfigEntry<string> names)
        {
            foreach (string n in (names?.Value ?? "").Split(','))
            {
                string k = n.Trim();
                StatusEffect s = db.m_StatusEffects.FirstOrDefault(x => x != null && x.name == k && x.m_icon != null);
                if (s != null) return s.m_icon;
            }
            return db.m_StatusEffects.FirstOrDefault(x => x != null && x.m_icon != null)?.m_icon;
        }
    }

    // ------------------------------------------------------------------
    // 割り込み
    // ------------------------------------------------------------------

    [HarmonyPatch(typeof(Character), nameof(Character.ApplyDamage))]
    public static class Character_ApplyDamage_LastStand
    {
        [HarmonyPriority(Priority.Last)]
        private static void Prefix(Character __instance)
        {
            try { LastStand.BeforeApplyDamage(__instance); }
            catch (Exception e) { FirstN.Log("ls_pre", 3, LastStand.Tag + " 受ける前の体力の控えで落ちた: " + e); }
        }

        [HarmonyPriority(Priority.First)]
        private static void Postfix(Character __instance)
        {
            try { LastStand.AfterApplyDamage(__instance); }
            catch (Exception e) { FirstN.Log("ls_post", 3, LastStand.Tag + " 耐える判定で落ちた: " + e); }
        }
    }

    [HarmonyPatch(typeof(SEMan), nameof(SEMan.AddStatusEffect), new[] { typeof(StatusEffect), typeof(bool), typeof(int), typeof(float), typeof(short) })]
    public static class SEMan_AddStatusEffect_LastStand
    {
        private static bool Prefix(Character ___m_character, StatusEffect __0, ref StatusEffect __result)
        {
            try
            {
                if (!LastStand.Block(___m_character, __0, 0)) return true;
                __result = null;
                return false;
            }
            catch (Exception e) { FirstN.Log("ls_add", 3, LastStand.Tag + " 無効の判定で落ちた: " + e); return true; }
        }
    }

    [HarmonyPatch(typeof(SEMan), "Internal_AddStatusEffect", new[] { typeof(int), typeof(bool), typeof(int), typeof(float), typeof(short) })]
    public static class SEMan_InternalAdd_LastStand
    {
        private static bool Prefix(Character ___m_character, int __0, ref StatusEffect __result)
        {
            try
            {
                if (!LastStand.Block(___m_character, null, __0)) return true;
                __result = null;
                return false;
            }
            catch (Exception e) { FirstN.Log("ls_addh", 3, LastStand.Tag + " 無効の判定で落ちた: " + e); return true; }
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class Player_Update_LastStand
    {
        private static void Postfix(Player __instance)
        {
            try
            {
                if (__instance != Player.m_localPlayer) return;
                LastStand.LocalUpdate(__instance, Time.deltaTime);
            }
            catch (Exception e) { FirstN.Log("ls_upd", 3, LastStand.Tag + " 待ちの更新で落ちた: " + e); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class LastStand_ObjectDB_Awake
    {
        private static void Postfix(ObjectDB __instance)
        {
            try { LastStand.RegisterEffects(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(LastStand.Tag + " 状態効果の登録で例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class LastStand_ObjectDB_CopyOtherDB
    {
        private static void Postfix(ObjectDB __instance)
        {
            try { LastStand.RegisterEffects(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(LastStand.Tag + " 状態効果の登録で例外: " + e.Message); }
        }
    }
}
