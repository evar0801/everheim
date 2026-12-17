using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 78_Plains — 平地の P5 のうち「敵」と「ドラゴンの涙」の分（[V-171] 未着手 5・6）。
    ///   - 敵の HP ×2.0（平地の敵ぜんぶ・[V-170] P2）。当てるのは prefab の `Character.m_health`（控えた元の値 × 倍率。BossHealth と同じ型）。
    ///   - 敵の攻撃 ×1.5（デスキートとゴブリン。シャーマンを含む・ブルートとロックスは含めない・[V-170] P1／P1補）。
    ///     `Character.Damage(HitData)` の前置きで、当てた側（`HitData.GetAttacker()`）の prefab 名が表にあれば `m_damage` を倍にする。
    ///     矢・火球も攻撃者が入るので同じ口を通る。建物（WearNTear）への攻撃は対象外。
    ///   - mod の平地の敵も対象（[V-171] C5）。Monstrum は `Prowler_TW`（spawner の Biome=16＝平地。ilspycmd で確認）、
    ///     MonsterLabZ は cfg の `Biome = Plains` の Fuling Dwarf 系（prefab 名は dll の文字列から拾った候補。実在は起動時に数える）。
    ///   - ドレイク（`Hatchling`）が 10% でドラゴンの涙を1個落とす・職人テーブルの涙 2→10（[V-171] C6）。
    ///     ドロップは 46_CreatureDrops と同じく生成結果へ足すだけ（バニラの表を汚さない・星の影響を受けない）。
    ///   - 値の組はサーバーから届いたものを優先し、届いたら当て直す。無効にすると元へ戻す。
    /// </summary>
    internal static class PlainsConfig
    {
        public const string Section = "78_Plains";

        /// <summary>HP の倍率（prefab 名=倍率）。バニラ → Monstrum → MonsterLabZ の順。</summary>
        public const string DefaultHealth =
            "Deathsquito=2,Goblin=2,GoblinArcher=2,GoblinShaman=2,GoblinBrute=2," +
            "GoblinBruteBros=2,GoblinBruteBros_nochest=2,GoblinShaman_Hildir=2,GoblinShaman_Hildir_nochest=2," +
            "Lox=2,BlobTar=2,Unbjorn=2," +
            "Prowler_TW=2,GoblinMage_TW=2," +
            "DwarfGoblin=2,DwarfGoblinShaman=2,DwarfGoblinLoot=2,DwarfGoblin_Boat=2,DwarfGoblinShaman_Boat=2";
        // 🔴 GoblinLoxRider・ML_GoblinLox は dll の文字列にはあるが prefab としては無い（複製の起動で missing・2026-10-21）。
        // 🔴 GoblinMage_TW（Wizardry 1.2.2・平地＝Biome 16 の昼と夜に1体ずつ湧く）は 2026-10-21 の表から漏れていた（2026-10-30 に足した）。
        //    既に cfg に書かれた環境では既定が効かない（[V-221] の罠）。サーバーの cfg の Health・Attack の行にも足す。

        /// <summary>攻撃の倍率（prefab 名=倍率）。ブルート・ロックス・プラウラーは入れない（[V-170] P1）。</summary>
        public const string DefaultAttack =
            "Deathsquito=1.5,Goblin=1.5,GoblinArcher=1.5,GoblinShaman=1.5," +
            "GoblinShaman_Hildir=1.5,GoblinShaman_Hildir_nochest=1.5,GoblinMage_TW=1.5," +
            "DwarfGoblin=1.5,DwarfGoblinShaman=1.5,DwarfGoblinLoot=1.5,DwarfGoblin_Boat=1.5,DwarfGoblinShaman_Boat=1.5";

        public const string DrakePrefab = "Hatchling";
        public const string TearPrefab = "DragonTear";
        public const string ArtisanPrefab = "piece_artisanstation";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Health;
        public static ConfigEntry<string> Attack;
        public static ConfigEntry<float> DrakeTearPercent;
        public static ConfigEntry<int> ArtisanTears;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で平地の敵の HP と攻撃・ドレイクの涙・職人テーブルの涙を下の値にする（[V-170]・[V-171]）。false で元に戻す。");
            Health = config.Bind(Section, "Health", DefaultHealth,
                "prefab 名=倍率 をカンマ区切りで。倍率は prefab の m_health（元の値）に掛ける。既定は平地の敵ぜんぶ ×2（[V-170] P2）。");
            Attack = config.Bind(Section, "Attack", DefaultAttack,
                "prefab 名=倍率 をカンマ区切りで。その敵が当てた攻撃（矢・火球を含む）のダメージに掛ける。" +
                "既定はデスキートとゴブリン（シャーマン含む）だけ ×1.5（[V-170] P1）。");
            DrakeTearPercent = config.Bind(Section, "DrakeTearPercent", 10f,
                "ドレイク（Hatchling）がドラゴンの涙を1個落とす確率（%）。0 で落とさない（[V-171] C6）。");
            ArtisanTears = config.Bind(Section, "ArtisanTears", 10,
                "職人テーブル（piece_artisanstation）に要るドラゴンの涙の数（バニラ 2・[V-171] C6）。");

            ServerConfig.Register("plEnabled", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("plHealth", () => Health.Value);
            ServerConfig.Register("plAttack", () => Attack.Value);
            ServerConfig.Register("plTear", () => ServerConfig.Num(DrakeTearPercent.Value));
            ServerConfig.Register("plArtisan", () => ArtisanTears.Value.ToString(CultureInfo.InvariantCulture));
        }

        public static bool IsOn()
        {
            return Enabled != null && ServerConfig.GetInt("plEnabled", Enabled.Value ? 1 : 0) == 1;
        }

        public static string HealthTable() { return Health == null ? DefaultHealth : ServerConfig.GetString("plHealth", Health.Value); }
        public static string AttackTable() { return Attack == null ? DefaultAttack : ServerConfig.GetString("plAttack", Attack.Value); }
        public static float TearPercent() { return DrakeTearPercent == null ? 10f : ServerConfig.GetFloat("plTear", DrakeTearPercent.Value); }
        public static int Artisan() { return ArtisanTears == null ? 10 : ServerConfig.GetInt("plArtisan", ArtisanTears.Value); }
    }

    internal static class PlainsApply
    {
        /// <summary>prefab 名 → 控えた元の m_health（当て直しで倍率が重ならないように）。</summary>
        [NoCarry] private static readonly Dictionary<string, float> _origHp = global::Everheim.Orig.Shared("Plains._origHp", () => new Dictionary<string, float>(StringComparer.Ordinal));
        private static int _origArtisan = -1;
        private static string _appliedSig;
        private static float _nextCheck;

        /// <summary>いま効いている攻撃の倍率（Damage の前置きが読む）。無効なら空。</summary>
        internal static Dictionary<string, float> AttackNow = new Dictionary<string, float>(StringComparer.Ordinal);
        internal static float TearNow;

        /// <summary>控えた職人テーブルの涙の元の数（まだ控えていなければ -1）。壊したときの返し方（PlainsArtisanRefund.cs）が読む。</summary>
        internal static int OriginalArtisan => _origArtisan;

        public static void OnAwake(ZNetScene scene)
        {
            _appliedSig = null;
            Ensure(scene, "ワールドに入った時点");
        }

        public static void OnUpdate(ZNetScene scene)
        {
            if (Time.time < _nextCheck) return;
            _nextCheck = Time.time + 1f;
            Ensure(scene, ServerConfig.HasServerValues ? "サーバーの値が届いたので当て直した" : "設定が変わったので当て直した");
        }

        private static void Ensure(ZNetScene scene, string why)
        {
            if (scene == null || PlainsConfig.Enabled == null) return;
            bool on = PlainsConfig.IsOn();
            string hpTable = PlainsConfig.HealthTable(), atkTable = PlainsConfig.AttackTable();
            float tear = PlainsConfig.TearPercent();
            int artisan = PlainsConfig.Artisan();
            string sig = (on ? "1|" : "0|") + hpTable + "|" + atkTable + "|" + ServerConfig.Num(tear) + "|" + artisan;
            if (sig == _appliedSig) return;
            if (_appliedSig == null && !on && _origHp.Count == 0 && _origArtisan < 0)
            {
                _appliedSig = sig; AttackNow = new Dictionary<string, float>(StringComparer.Ordinal); TearNow = 0f; return;
            }

            var bad = new List<string>();
            Dictionary<string, float> hp = BossHealthConfig.Parse(hpTable, bad);
            Dictionary<string, float> atk = BossHealthConfig.Parse(atkTable, bad);
            var missing = new List<string>();

            // HP: 前に当てたが表から消えたものは元へ戻す。
            var names = new HashSet<string>(hp.Keys, StringComparer.Ordinal);
            foreach (string n in _origHp.Keys) names.Add(n);
            int hpN = 0;
            foreach (string name in names)
            {
                GameObject go = scene.GetPrefab(name);
                Character ch = go != null ? go.GetComponent<Character>() : null;
                if (ch == null) { if (hp.ContainsKey(name)) missing.Add(name); continue; }
                if (!_origHp.TryGetValue(name, out float orig)) { orig = ch.m_health; _origHp[name] = orig; }
                float mul = on && hp.TryGetValue(name, out float m) ? m : 1f;
                ch.m_health = orig * mul;
                if (mul != 1f) hpN++;
            }

            // 攻撃: 実在する敵だけを効かせる（missing は HP と重ねて出さない）。
            var atkNow = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var kv in atk)
            {
                GameObject go = scene.GetPrefab(kv.Key);
                if (go == null || go.GetComponent<Character>() == null)
                {
                    if (!missing.Contains(kv.Key)) missing.Add(kv.Key);
                    continue;
                }
                if (on && kv.Value != 1f) atkNow[kv.Key] = kv.Value;
            }
            AttackNow = atkNow;

            // ドレイクの涙: ドレイクと涙の両方が実在するときだけ。
            bool drakeOk = scene.GetPrefab(PlainsConfig.DrakePrefab) != null;
            bool tearOk = scene.GetPrefab(PlainsConfig.TearPrefab) != null;
            if (!drakeOk) missing.Add(PlainsConfig.DrakePrefab);
            if (!tearOk) missing.Add(PlainsConfig.TearPrefab);
            TearNow = on && drakeOk && tearOk ? Mathf.Clamp(tear, 0f, 100f) : 0f;

            // 職人テーブルの涙の数。
            bool artisanDone = false;
            GameObject piece = scene.GetPrefab(PlainsConfig.ArtisanPrefab);
            Piece p = piece != null ? piece.GetComponent<Piece>() : null;
            if (p == null || p.m_resources == null) missing.Add(PlainsConfig.ArtisanPrefab);
            else
            {
                Piece.Requirement req = null;
                foreach (Piece.Requirement r in p.m_resources)
                    if (r != null && r.m_resItem != null && r.m_resItem.name == PlainsConfig.TearPrefab) { req = r; break; }
                if (req == null) missing.Add(PlainsConfig.ArtisanPrefab + "/" + PlainsConfig.TearPrefab);
                else
                {
                    _origArtisan = global::Everheim.Orig.Get("Plains._origArtisan", req.m_amount);
                    req.m_amount = on && artisan > 0 ? artisan : _origArtisan;
                    artisanDone = on && artisan > 0 && artisan != _origArtisan;
                }
            }
            _appliedSig = sig;

            int tearFlag = TearNow > 0f && artisanDone ? 1 : 0;
            Plugin.Log.LogInfo($"[Plains] ready hp={hpN} atk={atkNow.Count} tear={tearFlag}" +
                               $" missing={(missing.Count == 0 ? "-" : string.Join(",", missing))}" +
                               $" bad={(bad.Count == 0 ? "-" : string.Join(",", bad))} on={(on ? 1 : 0)}" +
                               $"（{why}・ドレイクの涙 {ServerConfig.Num(TearNow)}%・職人テーブルの涙 {(_origArtisan < 0 ? "?" : _origArtisan.ToString(CultureInfo.InvariantCulture))}→{(p != null && artisanDone ? artisan.ToString(CultureInfo.InvariantCulture) : "そのまま")}）");
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_Plains
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ZNetScene __instance)
        {
            try { PlainsApply.OnAwake(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/平地] 78_Plains の適用に失敗した: {e}"); }
        }
    }

    /// <summary>サーバーの値が後から届いたときに当て直す（1秒おきに値の組を比べるだけ）。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_Plains
    {
        private static void Postfix(ZNetScene __instance)
        {
            try { PlainsApply.OnUpdate(__instance); }
            catch (Exception e) { FirstN.Log("plains_upd", 3, $"[Everheim/平地] 当て直しに失敗した: {e.Message}"); }
        }
    }

    /// <summary>平地の敵（表にある種族）が当てた攻撃のダメージを倍にする。</summary>
    [HarmonyPatch(typeof(Character), nameof(Character.Damage))]
    public static class Character_Damage_PlainsAttack
    {
        private static void Prefix(HitData hit)
        {
            if (hit == null || PlainsApply.AttackNow.Count == 0) return;
            try
            {
                Character attacker = hit.GetAttacker();
                if (attacker == null || attacker.IsPlayer()) return;
                if (PlainsApply.AttackNow.TryGetValue(CreatureDrops.Clean(attacker.gameObject.name), out float mul))
                    hit.m_damage.Modify(mul);
            }
            catch (Exception e) { FirstN.Log("plains_atk", 3, $"[Everheim/平地] 攻撃の倍率に失敗した: {e.Message}"); }
        }
    }

    /// <summary>ドレイクのドロップにドラゴンの涙を足す（46_CreatureDrops と同じく生成結果へ足すだけ）。</summary>
    [HarmonyPatch(typeof(CharacterDrop), nameof(CharacterDrop.GenerateDropList))]
    public static class CharacterDrop_GenerateDropList_PlainsTear
    {
        // 🔴 41_Loot（星の数だけ全部の落とし物を増やす後置き・既定の優先度）より後に走らせる。
        //    同じ優先度だと順は dll の型の並び（ファイルの順）で決まり、涙が星で増えないのは偶然だった（2026-10-30 の敵対性評価）。
        [HarmonyPriority(Priority.Low)]
        private static void Postfix(Character ___m_character, ref List<KeyValuePair<GameObject, int>> __result)
        {
            if (___m_character == null || __result == null || PlainsApply.TearNow <= 0f) return;
            if (CreatureDrops.IsKeenSummon(___m_character)) return;   // Primal Rally で呼んだドレイクに涙を足し戻さない（CreatureDrops.IsKeenSummon）
            try
            {
                if (CreatureDrops.Clean(___m_character.gameObject.name) != PlainsConfig.DrakePrefab) return;
                if (UnityEngine.Random.Range(0f, 100f) > PlainsApply.TearNow) return;
                GameObject tear = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(PlainsConfig.TearPrefab) : null;
                if (tear != null) __result.Add(new KeyValuePair<GameObject, int>(tear, 1));
            }
            catch (Exception e) { FirstN.Log("plains_tear", 3, $"[Everheim/平地] ドレイクの涙の追加に失敗した: {e.Message}"); }
        }
    }
}
