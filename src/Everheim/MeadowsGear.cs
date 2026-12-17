using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 草原の3つの防具（111_MeadowsGear・docs/帯/01_草原/決裁.md・[V-088]・[V-172]）。
    ///   2026-11-26 作者「鹿人装備は移動特化、狂猪装備は攻撃、ネック王は火と雷に耐性がある装備にしよう。どれもほぼ同じぐらいの防御力にしよう。
    ///   鹿人と狂猪を少し下、ネック王が一番固くてコストが高いのを目指す。」
    ///
    /// 防御（品質1＋1段ごと）: 鹿人 8+2・狂猪 8+2・ネック王 9+2（最大 14・14・15）。🔴 100_AutoCaps に丸めさせない（DecidesArmor）。
    ///   2026-11-26 作者「革の鎧から全部に派生するようにして。鹿人狂猪ネック王どれでも選べるように。皮の鎧は確か最大まで品質を上げられなかったはずだから、そこを意識して段を組んでね。」
    ///   → 3つとも革の鎧の同じ部位を1つ食って作る（LeatherBase）。革は 289_StationCap で作業台の段3のまま品質4（防御 8）まで上がるので、
    ///     作った時を革の最大 8 に揃えた（前の最大＝次の作った時・V-696 と同じ決まり）。ネック王はそこから +1。
    ///   狂猪の一式は StationCap の表（自動生成）に無く、品質4に作業台の段4（黒い森の素材）が要ったので、段3で届くようにする（StationReach）。
    /// 鹿人の装束（Therzie Armory の leatherarmorset_TW）＝移動: 速さ +5%・走るスタミナ −20%・跳ぶスタミナ −20%・走り +15。
    ///   🔴 元の「走るスタミナ −5%」は m_runStaminaUseModifier に入っていて、ゲーム本体は表示にしか使わない（SE_Stats を読んだ）。効く m_runStaminaDrainModifier へ移し、表示だけの欄は 0 にする。
    ///   素材はバニラのボロ布と革の一式の両方を使う（[V-088]）。胴＝ボロ布の上衣＋鹿のトロフィー3、脚＝ボロ布のズボン＋鹿のトロフィー2。
    /// 狂猪の一式（HugotheDwarf の Boarserker・SEBoarBerserkerSetHTD）＝攻撃: 与ダメ ×1.15（mod の元の値）・速さ 0・走る／跳ぶスタミナの軽減は外す。
    ///   スタミナ回復 ×1.6・体力回復 ×0.5 は mod のまま。説明文は数字の無い文に置き換える（mod の文は「20%」と古い）。
    /// ネックの王（SetEffect_Neck・バニラ）＝耐性: 毒（元から）に火と雷の耐性（Resistant＝半分）を足す。素材は元から3つで一番高い（琥珀の真珠・ルビー・ネックの尾）。
    /// 速さは 101_SpeedClamp に消させない（AllowsSpeed）。
    /// 🔴 身に着けている間のセット効果は複製なので、変えた値は着け直したとき（次の出現）から効く。
    /// </summary>
    internal static class MeadowsGearConfig
    {
        public const string Section = "111_MeadowsGear";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> DeerArmor, DeerArmorPerLevel, DeerSpeed, DeerRunStamina, DeerJumpStamina, DeerRunSkill;
        public static ConfigEntry<bool> DeerRecipe;
        public static ConfigEntry<float> BoarArmor, BoarArmorPerLevel, BoarDamage, BoarSpeed, BoarRunStamina, BoarJumpStamina;
        public static ConfigEntry<float> NeckArmor, NeckArmorPerLevel;
        public static ConfigEntry<bool> NeckResist;
        public static ConfigEntry<bool> LeatherBase;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "草原の3つの防具（鹿人＝移動・狂猪＝攻撃・ネック王＝耐性）。false なら mod とバニラの値のまま。");
            DeerArmor = config.Bind(Section, "DeerArmor", 8f, "鹿人の装束の各部位の防御（品質1）。元は 2。");
            DeerArmorPerLevel = config.Bind(Section, "DeerArmorPerLevel", 2f, "鹿人の装束の強化1段ごとの防御。8+2 で 8/10/12/14。");
            DeerRecipe = config.Bind(Section, "DeerRecipe", true,
                "鹿人の装束を作るとき、バニラのボロ布の上衣・ズボンと鹿のトロフィー（胴3・脚2）も使う（[V-088]）。");
            DeerSpeed = config.Bind(Section, "DeerSpeed", 0.05f, "鹿人の装束のセット効果の速さ（0.05 = +5%）。元は 0.03。");
            DeerRunStamina = config.Bind(Section, "DeerRunStamina", -0.2f, "鹿人の装束のセット効果の走るスタミナ（-0.2 = −20%）。元は表示だけの −5%。");
            DeerJumpStamina = config.Bind(Section, "DeerJumpStamina", -0.2f, "鹿人の装束のセット効果の跳ぶスタミナ（-0.2 = −20%）。元は −0.05。");
            DeerRunSkill = config.Bind(Section, "DeerRunSkill", 15f, "鹿人の装束のセット効果の走りのスキル +。元は 10。");
            BoarArmor = config.Bind(Section, "BoarArmor", 8f, "狂猪の一式の各部位の防御（品質1）。元は 1。");
            BoarArmorPerLevel = config.Bind(Section, "BoarArmorPerLevel", 2f, "狂猪の一式の強化1段ごとの防御。8+2 で 8/10/12/14。");
            BoarDamage = config.Bind(Section, "BoarDamage", 1.15f, "狂猪の一式のセット効果の与ダメ倍率。元は 1.15。");
            BoarSpeed = config.Bind(Section, "BoarSpeed", 0f, "狂猪の一式のセット効果の速さ（0.03 = +3%）。元は 0.1。");
            BoarRunStamina = config.Bind(Section, "BoarRunStamina", 0f, "狂猪の一式のセット効果の走るスタミナ。元は -0.2。");
            BoarJumpStamina = config.Bind(Section, "BoarJumpStamina", 0f, "狂猪の一式のセット効果の跳ぶスタミナ。元は -0.2。");
            NeckArmor = config.Bind(Section, "NeckArmor", 9f, "ネック王の一式の各部位の防御（品質1）。元は 4。");
            NeckArmorPerLevel = config.Bind(Section, "NeckArmorPerLevel", 2f, "ネック王の一式の強化1段ごとの防御。9+2 で 9/11/13/15。");
            NeckResist = config.Bind(Section, "NeckResist", true, "ネックの王のセット効果に火と雷の耐性（半分）を足す。毒は元から。");
            LeatherBase = config.Bind(Section, "LeatherBase", true, "狂猪の一式とネック王の一式を作るとき、革の鎧の同じ部位（革の兜・チュニック・ズボン）を1つ使う。鹿人は mod が元から使う。");

            ServerConfig.Register("mgearOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("mgDa", () => ServerConfig.Num(DeerArmor.Value));
            ServerConfig.Register("mgDp", () => ServerConfig.Num(DeerArmorPerLevel.Value));
            ServerConfig.Register("mgRc", () => DeerRecipe.Value ? "1" : "0");
            ServerConfig.Register("mgDs", () => ServerConfig.Num(DeerSpeed.Value));
            ServerConfig.Register("mgDr", () => ServerConfig.Num(DeerRunStamina.Value));
            ServerConfig.Register("mgDj", () => ServerConfig.Num(DeerJumpStamina.Value));
            ServerConfig.Register("mgDk", () => ServerConfig.Num(DeerRunSkill.Value));
            ServerConfig.Register("mgBa", () => ServerConfig.Num(BoarArmor.Value));
            ServerConfig.Register("mgBp", () => ServerConfig.Num(BoarArmorPerLevel.Value));
            ServerConfig.Register("mgBd", () => ServerConfig.Num(BoarDamage.Value));
            ServerConfig.Register("mgBs", () => ServerConfig.Num(BoarSpeed.Value));
            ServerConfig.Register("mgBr", () => ServerConfig.Num(BoarRunStamina.Value));
            ServerConfig.Register("mgBj", () => ServerConfig.Num(BoarJumpStamina.Value));
            ServerConfig.Register("mgNa", () => ServerConfig.Num(NeckArmor.Value));
            ServerConfig.Register("mgNp", () => ServerConfig.Num(NeckArmorPerLevel.Value));
            ServerConfig.Register("mgNr", () => NeckResist.Value ? "1" : "0");
            ServerConfig.Register("mgLb", () => LeatherBase.Value ? "1" : "0");
        }

        public static bool IsOn() => Enabled != null && ServerConfig.GetString("mgearOn", Enabled.Value ? "1" : "0") == "1";
        private static float F(string k, ConfigEntry<float> e) => ServerConfig.GetFloat(k, e.Value);
        public static float Da => F("mgDa", DeerArmor);
        public static float Dp => F("mgDp", DeerArmorPerLevel);
        public static bool Recipe => ServerConfig.GetString("mgRc", DeerRecipe.Value ? "1" : "0") == "1";
        public static float Ds => F("mgDs", DeerSpeed);
        public static float Dr => F("mgDr", DeerRunStamina);
        public static float Dj => F("mgDj", DeerJumpStamina);
        public static float Dk => F("mgDk", DeerRunSkill);
        public static float Ba => F("mgBa", BoarArmor);
        public static float Bp => F("mgBp", BoarArmorPerLevel);
        public static float Bd => F("mgBd", BoarDamage);
        public static float Bs => F("mgBs", BoarSpeed);
        public static float Br => F("mgBr", BoarRunStamina);
        public static float Bj => F("mgBj", BoarJumpStamina);
        public static float Na => F("mgNa", NeckArmor);
        public static float Np => F("mgNp", NeckArmorPerLevel);
        public static bool Nr => ServerConfig.GetString("mgNr", NeckResist.Value ? "1" : "0") == "1";
        public static bool Lb => ServerConfig.GetString("mgLb", LeatherBase.Value ? "1" : "0") == "1";
    }

    internal static class MeadowsGear
    {
        internal const string Tag = "[MeadowsGear] ";
        private static readonly string[] DeerPieces = { "HelmetLeather_TW", "ArmorLeatherChest_TW", "ArmorLeatherLegs_TW" };
        private static readonly string[] BoarPieces = { "ArmorHelmetBoarHTD", "ArmorChestBoarHTD", "ArmorLegsBoarHTD" };
        private static readonly string[] NeckPieces = { "neckhelm", "neckchest", "necklegs" };
        private const string DeerSet = "SetEffect_LeatherArmor";
        private const string BoarSet = "SEBoarBerserkerSetHTD";
        private const string NeckSet = "SetEffect_Neck";
        private const string BoarTooltip = "偉大なイノシシの怒りに満ちている。";

        // 足す素材（prefab → 足すもの）。鹿人の頭は元から鹿のトロフィー1を使っているので足さない（DeerRecipe）。
        private static readonly Dictionary<string, KeyValuePair<string, int>[]> Extra = new Dictionary<string, KeyValuePair<string, int>[]>
        {
            { "ArmorLeatherChest_TW", new[] { new KeyValuePair<string, int>("ArmorRagsChest", 1), new KeyValuePair<string, int>("TrophyDeer", 3) } },
            { "ArmorLeatherLegs_TW", new[] { new KeyValuePair<string, int>("ArmorRagsLegs", 1), new KeyValuePair<string, int>("TrophyDeer", 2) } },
        };

        // 革の鎧から派生させる（LeatherBase・2026-11-26）。鹿人は Therzie の元のレシピが革の同じ部位を使っている
        private static readonly Dictionary<string, string> FromLeather = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "ArmorHelmetBoarHTD", "HelmetLeather" }, { "ArmorChestBoarHTD", "ArmorLeatherChest" }, { "ArmorLegsBoarHTD", "ArmorLeatherLegs" },
            { "neckhelm", "HelmetLeather" }, { "neckchest", "ArmorLeatherChest" }, { "necklegs", "ArmorLeatherLegs" },
        };

        /// <summary>289_StationCap: 自動生成の表に無い草原の品の「届く作業台の段」（0 なら上限をかけない）。狂猪の一式は草原の作業台の段3で最大まで。</summary>
        public static int StationReach(string prefab)
        {
            return MeadowsGearConfig.Enabled != null && MeadowsGearConfig.IsOn() && Array.IndexOf(BoarPieces, prefab) >= 0 ? 3 : 0;
        }

        /// <summary>セット効果の元の値（切ったときに戻せるように）。</summary>
        private sealed class SeOrig
        {
            public float Damage, Speed, RunDrain, RunUse, Jump, SkillMod;
            public Skills.SkillType Skill;
            public string Tooltip;
            public List<HitData.DamageModPair> Mods;
        }

        [NoCarry] private static readonly Dictionary<string, Vector2> _origArmor = global::Everheim.Orig.Shared("MeadowsGear._origArmor", () => new Dictionary<string, Vector2>(StringComparer.Ordinal));
        [NoCarry] private static readonly Dictionary<Recipe, Piece.Requirement[]> _origRecipe = global::Everheim.Orig.Shared("MeadowsGear._origRecipe", () => new Dictionary<Recipe, Piece.Requirement[]>());
        [NoCarry] private static readonly Dictionary<StatusEffect, SeOrig> _origSe = global::Everheim.Orig.Shared("MeadowsGear._origSe2", () => new Dictionary<StatusEffect, SeOrig>());
        private static string _appliedSig;
        private static float _nextCheck;

        /// <summary>101_SpeedClamp: このセット効果の速さを残すか。</summary>
        public static bool AllowsSpeed(string seName)
        {
            return MeadowsGearConfig.IsOn() && (seName == DeerSet || seName == BoarSet);
        }

        /// <summary>100_AutoCaps: この防具の防御は Everheim が名前で決めた（丸めない）。</summary>
        public static bool DecidesArmor(string prefab)
        {
            return MeadowsGearConfig.IsOn() && (Array.IndexOf(DeerPieces, prefab) >= 0 || Array.IndexOf(BoarPieces, prefab) >= 0 || Array.IndexOf(NeckPieces, prefab) >= 0);
        }

        private static string Signature()
        {
            if (!MeadowsGearConfig.IsOn()) return "0";
            float[] v = { MeadowsGearConfig.Da, MeadowsGearConfig.Dp, MeadowsGearConfig.Ds, MeadowsGearConfig.Dr, MeadowsGearConfig.Dj, MeadowsGearConfig.Dk,
                          MeadowsGearConfig.Ba, MeadowsGearConfig.Bp, MeadowsGearConfig.Bd, MeadowsGearConfig.Bs, MeadowsGearConfig.Br, MeadowsGearConfig.Bj,
                          MeadowsGearConfig.Na, MeadowsGearConfig.Np };
            var sb = new System.Text.StringBuilder("1");
            foreach (float f in v) sb.Append('|').Append(ServerConfig.Num(f));
            return sb.Append('|').Append(MeadowsGearConfig.Recipe ? "1" : "0").Append('|').Append(MeadowsGearConfig.Nr ? "1" : "0").Append('|').Append(MeadowsGearConfig.Lb ? "1" : "0").ToString();
        }

        private static int SetArmor(ObjectDB db, string[] pieces, bool on, float q1, float per, List<string> missing)
        {
            int n = 0;
            foreach (string p in pieces)
            {
                GameObject go = db.GetItemPrefab(p);
                ItemDrop idp = go != null ? go.GetComponent<ItemDrop>() : null;
                if (idp == null) { missing.Add(p); continue; }
                ItemDrop.ItemData.SharedData s = idp.m_itemData.m_shared;
                if (!_origArmor.ContainsKey(p)) _origArmor[p] = new Vector2(s.m_armor, s.m_armorPerLevel);
                Vector2 o = _origArmor[p];
                s.m_armor = on ? q1 : o.x;
                s.m_armorPerLevel = on ? per : o.y;
                n++;
            }
            return n;
        }

        private static SE_Stats Se(ObjectDB db, string name, List<string> missing)
        {
            if (db.GetStatusEffect(name.GetStableHashCode()) is SE_Stats st)
            {
                if (!_origSe.ContainsKey(st))
                    _origSe[st] = new SeOrig
                    {
                        Damage = st.m_damageModifier, Speed = st.m_speedModifier, RunDrain = st.m_runStaminaDrainModifier, RunUse = st.m_runStaminaUseModifier,
                        Jump = st.m_jumpStaminaUseModifier, Skill = st.m_skillLevel, SkillMod = st.m_skillLevelModifier, Tooltip = st.m_tooltip,
                        Mods = st.m_mods != null ? new List<HitData.DamageModPair>(st.m_mods) : new List<HitData.DamageModPair>(),
                    };
                return st;
            }
            missing.Add(name);
            return null;
        }

        private static void Restore(SE_Stats st)
        {
            SeOrig o = _origSe[st];
            st.m_damageModifier = o.Damage; st.m_speedModifier = o.Speed; st.m_runStaminaDrainModifier = o.RunDrain; st.m_runStaminaUseModifier = o.RunUse;
            st.m_jumpStaminaUseModifier = o.Jump; st.m_skillLevel = o.Skill; st.m_skillLevelModifier = o.SkillMod; st.m_tooltip = o.Tooltip;
            st.m_mods = new List<HitData.DamageModPair>(o.Mods);
        }

        private static bool Weaker(HitData.DamageModifier m) =>
            m == HitData.DamageModifier.Normal || m == HitData.DamageModifier.Weak || m == HitData.DamageModifier.SlightlyWeak || m == HitData.DamageModifier.VeryWeak;

        internal static void Apply(ObjectDB db, string origin)
        {
            if (db == null || db.m_items == null || db.m_items.Count == 0 || MeadowsGearConfig.Enabled == null) return;
            bool on = MeadowsGearConfig.IsOn();
            var done = new List<string>();
            var missing = new List<string>();

            // ① 防御
            int dn = SetArmor(db, DeerPieces, on, MeadowsGearConfig.Da, MeadowsGearConfig.Dp, missing);
            int bn = SetArmor(db, BoarPieces, on, MeadowsGearConfig.Ba, MeadowsGearConfig.Bp, missing);
            int nn = SetArmor(db, NeckPieces, on, MeadowsGearConfig.Na, MeadowsGearConfig.Np, missing);
            if (on) done.Add($"防御 鹿人 {dn}部位 {ServerConfig.Num(MeadowsGearConfig.Da)}+{ServerConfig.Num(MeadowsGearConfig.Dp)}/段・狂猪 {bn}部位 {ServerConfig.Num(MeadowsGearConfig.Ba)}+{ServerConfig.Num(MeadowsGearConfig.Bp)}/段・ネック王 {nn}部位 {ServerConfig.Num(MeadowsGearConfig.Na)}+{ServerConfig.Num(MeadowsGearConfig.Np)}/段");

            // ② 鹿人の素材
            int recipeN = 0;
            if (db.m_recipes != null)
            {
                foreach (Recipe r in db.m_recipes)
                {
                    if (r == null || r.m_item == null) continue;
                    string iname = r.m_item.gameObject.name;
                    bool isDeer = Extra.TryGetValue(iname, out KeyValuePair<string, int>[] add);
                    bool leather = FromLeather.TryGetValue(iname, out string leatherPiece);
                    if (!isDeer && !leather) continue;
                    if (!_origRecipe.ContainsKey(r)) _origRecipe[r] = r.m_resources != null ? (Piece.Requirement[])r.m_resources.Clone() : new Piece.Requirement[0];
                    Piece.Requirement[] orig = _origRecipe[r];
                    if (!on) { r.m_resources = orig; continue; }
                    if (isDeer && !MeadowsGearConfig.Recipe) add = new KeyValuePair<string, int>[0];
                    if (leather) add = MeadowsGearConfig.Lb ? new[] { new KeyValuePair<string, int>(leatherPiece, 1) } : new KeyValuePair<string, int>[0];
                    if (add.Length == 0) { r.m_resources = orig; continue; }
                    var list = new List<Piece.Requirement>(orig);
                    foreach (KeyValuePair<string, int> kv in add)
                    {
                        GameObject ig = db.GetItemPrefab(kv.Key);
                        ItemDrop res = ig != null ? ig.GetComponent<ItemDrop>() : null;
                        if (res == null) { missing.Add(kv.Key); continue; }
                        int at = list.FindIndex(q => q != null && q.m_resItem != null && q.m_resItem.gameObject.name == kv.Key);
                        var req = new Piece.Requirement { m_resItem = res, m_amount = kv.Value, m_amountPerLevel = 0, m_recover = true };   // 強化では要らない（作るときだけ）
                        if (at >= 0)
                        {
                            req.m_amountPerLevel = list[at].m_amountPerLevel;
                            list[at] = req;
                        }
                        else list.Add(req);
                    }
                    r.m_resources = list.ToArray();
                    recipeN++;
                }
            }
            if (recipeN > 0) done.Add($"素材 {recipeN}件（鹿人＝ボロ布の一式＋鹿のトロフィー・狂猪とネック王＝革の鎧の同じ部位）");

            // ③ 鹿人のセット効果（移動）
            SE_Stats deer = Se(db, DeerSet, missing);
            if (deer != null)
            {
                Restore(deer);
                if (on)
                {
                    deer.m_speedModifier = MeadowsGearConfig.Ds;
                    deer.m_runStaminaDrainModifier = MeadowsGearConfig.Dr;
                    deer.m_runStaminaUseModifier = 0f;   // 表示だけの欄（本体は走りに使わない）。効く欄と二重に出さない
                    deer.m_jumpStaminaUseModifier = MeadowsGearConfig.Dj;
                    deer.m_skillLevel = Skills.SkillType.Run;
                    deer.m_skillLevelModifier = MeadowsGearConfig.Dk;
                }
                done.Add($"鹿人のセット効果 速さ{ServerConfig.Num(deer.m_speedModifier)}・走るスタミナ{ServerConfig.Num(deer.m_runStaminaDrainModifier)}・跳ぶスタミナ{ServerConfig.Num(deer.m_jumpStaminaUseModifier)}・走り+{ServerConfig.Num(deer.m_skillLevelModifier)}");
            }

            // ④ 狂猪のセット効果（攻撃）
            SE_Stats boar = Se(db, BoarSet, missing);
            if (boar != null)
            {
                Restore(boar);
                if (on)
                {
                    boar.m_damageModifier = MeadowsGearConfig.Bd;
                    boar.m_speedModifier = MeadowsGearConfig.Bs;
                    boar.m_runStaminaDrainModifier = MeadowsGearConfig.Br;
                    boar.m_jumpStaminaUseModifier = MeadowsGearConfig.Bj;
                    boar.m_tooltip = BoarTooltip;
                }
                done.Add($"狂猪のセット効果 与ダメ×{ServerConfig.Num(boar.m_damageModifier)}・速さ{ServerConfig.Num(boar.m_speedModifier)}・走るスタミナ{ServerConfig.Num(boar.m_runStaminaDrainModifier)}・跳ぶスタミナ{ServerConfig.Num(boar.m_jumpStaminaUseModifier)}");
            }

            // ⑤ ネックの王のセット効果（耐性）
            SE_Stats neck = Se(db, NeckSet, missing);
            if (neck != null)
            {
                Restore(neck);
                if (on && MeadowsGearConfig.Nr)
                {
                    foreach (HitData.DamageType t in new[] { HitData.DamageType.Fire, HitData.DamageType.Lightning })
                    {
                        int at = neck.m_mods.FindIndex(m => m.m_type == t);
                        var pair = new HitData.DamageModPair { m_type = t, m_modifier = HitData.DamageModifier.Resistant };
                        if (at < 0) neck.m_mods.Add(pair);
                        else if (Weaker(neck.m_mods[at].m_modifier)) neck.m_mods[at] = pair;
                    }
                }
                var names = new List<string>();
                foreach (HitData.DamageModPair m in neck.m_mods) names.Add(m.m_type + ":" + m.m_modifier);
                done.Add("ネックの王のセット効果 " + string.Join(",", names.ToArray()));
            }

            _appliedSig = Signature();
            Plugin.Log.LogInfo(Tag + $"{origin}: on={(on ? 1 : 0)} " + string.Join("／", done.ToArray())
                               + (missing.Count > 0 ? "（見つからない: " + string.Join(",", missing.ToArray()) + "）" : ""));
        }

        /// <summary>1秒おきに、サーバーの値が届いて組が変わっていたら当て直す（ZNetScene.Awake の時点ではまだ届いていない）。</summary>
        internal static void OnUpdate()
        {
            if (Time.time < _nextCheck || _appliedSig == null) return;
            _nextCheck = Time.time + 1f;
            if (Signature() != _appliedSig) Apply(ObjectDB.instance, "設定の受信");
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_MeadowsGear
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { MeadowsGear.Apply(__instance, "ObjectDB の準備"); }
            catch (Exception e) { Plugin.Log.LogWarning(MeadowsGear.Tag + "111_MeadowsGear の適用に失敗した: " + e); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ObjectDB_CopyOtherDB_MeadowsGear
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { MeadowsGear.Apply(__instance, "ObjectDB の写し"); }
            catch (Exception e) { Plugin.Log.LogWarning(MeadowsGear.Tag + "111_MeadowsGear の適用に失敗した: " + e); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_MeadowsGear
    {
        private static void Postfix()
        {
            try { MeadowsGear.OnUpdate(); }
            catch (Exception e) { FirstN.Log("mg_upd", 3, MeadowsGear.Tag + "当て直しで失敗: " + e.Message); }
        }
    }
}
