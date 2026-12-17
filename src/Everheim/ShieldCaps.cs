using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 96_ShieldCaps — 段階ごとの盾の上限（[V-279]・`docs/design/offtable_gear.md` §3-1）を超えている盾9枚を、
    /// 最大まで強化したときの受け値（`m_blockPower + m_blockPowerPerLevel × (最大品質 − 1)`）が上限ちょうどになるよう、
    /// 素の受け値 `m_blockPower` だけを下げる（強化1段ぶんの伸びは変えない）。
    ///   - 上限の値は各 `docs/帯/0*/装備一覧.md` §2-2 の「大盾／ふつうの盾／小盾の上限」（パリィ倍率で種類を分けたもの）。
    ///   - ショーサムのスヴァリン（`SunBlock4000`）と灰の地のイージス（`shawfireproof`）も数字はその段階の小盾の上限へならす。
    ///     固有効果を付けるのは別の仕事（§3-1 の推奨「A の神器と同じ扱い」のうち、数字の側だけを入れた）。
    ///   - 控えた元の値から計算し直すので、当て直しで重ならない。無効にすると元へ戻す。
    /// </summary>
    internal static class ShieldCapsConfig
    {
        public const string Section = "96_ShieldCaps";

        /// <summary>prefab=最大まで強化したときの受け値の上限（段階・種類は §2-2 の表）。</summary>
        public const string DefaultTable =
            "BWA_BronzeChainBuckler=28," +                            // 黒い森: 小盾 28（青銅のタワーシールドは下の Sets で決める）
            "BWA_ChainBuckler=40," +                                  // 沼: 小盾 40
            "BWA_ObsidianBuckler=72," +                               // 山: ふつうの盾 72（パリィ ×1.5）
            "ShieldBlackmetalBuckler_TW=68," +                        // 平地: 小盾 68
            "ShieldCarapaceTower_TW=130,BWA_ElvenShield=108,SunBlock4000=90," + // 霧の地: 大盾 130・ふつう 108・小盾 90
            "shawfireproof=94";                                       // 灰の地: 小盾 94

        /// <summary>
        /// prefab=最大まで強化したときの受け値[:移動の補正]。上限と違い、上げることもある（2026-11-21）。
        /// 青銅のタワーシールド: 上限 44 で骨のタワーシールドと同じ数字になっていたのに、青銅14個と炉が要り、移動も -20% と重かった
        /// （友人の報告「骨のタワーシールドと青銅のタワーシールドの性能が同じ」・作者「青銅の方を性能上げてほしい」）。
        /// 骨（32/38/44・移動 -10%）より強化1段ぶん上の 38/44/50 にし、移動は骨と同じ -10% にする。鉄のタワーシールド（52/58/64）より下。
        /// </summary>
        public const string DefaultSets = "ShieldBronzeTower_TW=50:-0.1";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Caps;
        public static ConfigEntry<string> Sets;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、上限を超えている盾の受け値を上限まで下げる（[V-279]）。false で元の値に戻す。");
            Caps = config.Bind(Section, "Caps", DefaultTable,
                "prefab 名=最大まで強化したときの受け値の上限 をカンマ区切りで。素の受け値だけを下げ、強化1段ぶんの伸びは変えない。");

            Sets = config.Bind(Section, "Sets", DefaultSets,
                "prefab 名=最大まで強化したときの受け値[:移動の補正] をカンマ区切りで。上限（Caps）と違い、上げることもある。" +
                "移動の補正は -0.1 で -10%。省けば元のまま。素の受け値だけを動かし、強化1段ぶんの伸びは変えない。");

            ServerConfig.Register("scSets", () => Sets.Value);
            ServerConfig.Register("scEnabled", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("scTable", () => Caps.Value);
        }

        public static bool IsOn()
        {
            return Enabled != null && ServerConfig.GetInt("scEnabled", Enabled.Value ? 1 : 0) == 1;
        }

        public static string Table()
        {
            return Caps == null ? DefaultTable : ServerConfig.GetString("scTable", Caps.Value);
        }

        public static string SetTable()
        {
            return Sets == null ? DefaultSets : ServerConfig.GetString("scSets", Sets.Value);
        }
    }

    internal static class ShieldCapsApply
    {
        /// <summary>prefab 名 → 控えた元の素の受け値。</summary>
        [NoCarry] private static readonly Dictionary<string, float> _orig = global::Everheim.Orig.Shared("ShieldCaps._orig", () => new Dictionary<string, float>(StringComparer.Ordinal));
        /// <summary>prefab 名 → 控えた元の強化1段ぶんの受け値（伸びだけで上限を超える盾のときだけ下げる）。</summary>
        [NoCarry] private static readonly Dictionary<string, float> _origPer = global::Everheim.Orig.Shared("ShieldCaps._origPer", () => new Dictionary<string, float>(StringComparer.Ordinal));
        /// <summary>prefab 名 → 控えた元の移動の補正。</summary>
        [NoCarry] private static readonly Dictionary<string, float> _origMove = global::Everheim.Orig.Shared("ShieldCaps._origMove", () => new Dictionary<string, float>(StringComparer.Ordinal));
        private static string _appliedSig;
        private static float _nextCheck;

        public static void Apply(ObjectDB db, string why, bool force)
        {
            if (db == null || db.m_items == null || db.m_items.Count == 0 || ShieldCapsConfig.Enabled == null) return;
            bool on = ShieldCapsConfig.IsOn();
            string table = ShieldCapsConfig.Table();
            string setTable = ShieldCapsConfig.SetTable();
            string sig = (on ? "1|" : "0|") + table + "|" + setTable;
            if (!force && sig == _appliedSig) return;
            if (_appliedSig == null && !on && _orig.Count == 0) { _appliedSig = sig; return; }

            var caps = new Dictionary<string, float>(StringComparer.Ordinal);
            var bad = new List<string>();
            foreach (string raw in table.Split(','))
            {
                string part = raw.Trim();
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                if (eq <= 0 || !float.TryParse(part.Substring(eq + 1).Trim(), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out float cap) || cap <= 0f)
                { bad.Add(part); continue; }
                caps[part.Substring(0, eq).Trim()] = cap;
            }

            var sets = new Dictionary<string, float>(StringComparer.Ordinal);
            var moves = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (string raw in setTable.Split(','))
            {
                string part = raw.Trim();
                if (part.Length == 0) continue;
                int eq = part.IndexOf('=');
                if (eq <= 0) { bad.Add(part); continue; }
                string[] vals = part.Substring(eq + 1).Split(':');
                if (!float.TryParse(vals[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float want) || want <= 0f)
                { bad.Add(part); continue; }
                string key = part.Substring(0, eq).Trim();
                sets[key] = want;
                if (vals.Length > 1 && float.TryParse(vals[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float mv))
                    moves[key] = mv;
            }

            var names = new HashSet<string>(caps.Keys, StringComparer.Ordinal);
            foreach (string n in sets.Keys) names.Add(n);
            foreach (string n in _orig.Keys) names.Add(n);

            int capped = 0;
            var missing = new List<string>();
            var texts = new List<string>();
            foreach (string name in names)
            {
                var go = db.GetItemPrefab(name);
                ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
                if (drop == null || drop.m_itemData == null || drop.m_itemData.m_shared == null)
                {
                    if (caps.ContainsKey(name)) missing.Add(name);
                    continue;
                }
                ItemDrop.ItemData.SharedData s = drop.m_itemData.m_shared;
                if (!_orig.TryGetValue(name, out float baseOrig)) { baseOrig = s.m_blockPower; _orig[name] = baseOrig; }
                if (!_origPer.TryGetValue(name, out float perOrig)) { perOrig = s.m_blockPowerPerLevel; _origPer[name] = perOrig; }

                int maxQ = Math.Max(1, s.m_maxQuality);
                float perTotal = perOrig * (maxQ - 1);
                float atMaxOrig = baseOrig + perTotal;
                if (!_origMove.TryGetValue(name, out float moveOrig)) { moveOrig = s.m_movementModifier; _origMove[name] = moveOrig; }
                float target = baseOrig, per = perOrig;
                if (on && sets.TryGetValue(name, out float want))
                {
                    if (want >= perTotal) target = want - perTotal;
                    else { float f = want / atMaxOrig; target = baseOrig * f; per = perOrig * f; }
                }
                else if (on && caps.TryGetValue(name, out float c) && atMaxOrig > c)
                {
                    if (c >= perTotal) target = c - perTotal;   // ふつうは素の受け値だけ下げる
                    else { float f = c / atMaxOrig; target = baseOrig * f; per = perOrig * f; }   // 伸びだけで超える盾（スヴァリン・イージス）は比で縮める
                }
                s.m_blockPower = target;
                s.m_blockPowerPerLevel = per;
                float move = on && moves.TryGetValue(name, out float mv2) ? mv2 : moveOrig;
                s.m_movementModifier = move;
                if (target != baseOrig || per != perOrig || move != moveOrig) capped++;
                texts.Add($"{name} {ServerConfig.Num(atMaxOrig)}→{ServerConfig.Num(target + per * (maxQ - 1))}" +
                          (move != moveOrig ? $"・移動 {ServerConfig.Num(moveOrig * 100f)}%→{ServerConfig.Num(move * 100f)}%" : ""));
            }
            _appliedSig = sig;

            Plugin.Log.LogInfo($"[ShieldCaps] capped={capped} missing={(missing.Count == 0 ? "-" : string.Join(",", missing))}" +
                               $" bad={(bad.Count == 0 ? "-" : string.Join(",", bad))} on={(on ? 1 : 0)}（{why}・最大まで強化したときの受け値）: " +
                               string.Join(" / ", texts));
        }

        public static void OnUpdate()
        {
            if (UnityEngine.Time.time < _nextCheck) return;
            _nextCheck = UnityEngine.Time.time + 1f;
            Apply(ObjectDB.instance, ServerConfig.HasServerValues ? "サーバーの値が届いたので当て直した" : "設定が変わったので当て直した", false);
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_ShieldCaps
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { ShieldCapsApply.Apply(__instance, "ObjectDB の準備", true); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/盾の上限] 96_ShieldCaps の適用に失敗した: {e}"); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "CopyOtherDB")]
    public static class ObjectDB_CopyOtherDB_ShieldCaps
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { ShieldCapsApply.Apply(__instance, "ObjectDB の写し", true); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/盾の上限] 96_ShieldCaps の適用に失敗した: {e}"); }
        }
    }

    /// <summary>サーバーの値が後から届いたときに当て直す（1秒おきに値の組を比べるだけ）。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_ShieldCaps
    {
        private static void Postfix()
        {
            try { ShieldCapsApply.OnUpdate(); }
            catch (Exception e) { FirstN.Log("shieldcaps_upd", 3, $"[Everheim/盾の上限] 当て直しに失敗した: {e.Message}"); }
        }
    }
}
