using System;
using BepInEx.Configuration;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 181_DeepNorthCompat — 他の mod と極北の噛み合わせ（DECISIONS を「極北の相性」で Grep）。
    ///   ・blacks7ar-Hunting の極北の欄（`[3- Hunters Instinct]` `Tier8 DeepNorth`）は既定のまま
    ///     `ArcticBear_TW,ArcticWolf_TW,ArcticDrake_TW,ArcticSerpent_TW`＝外した MonstrumDeepNorth の生き物だけを指していて、
    ///     極北の獲物の追跡が1匹も効かない（[V-087] で MonstrumDeepNorth を外した）。1.0 の極北の獲物（ヘラジカ `Moose`・アザラシ `Seal`）へ書き換える。
    ///     アザラシの生き物は `Seal`（`SealAdult` は見た目の部品だけ・`Seal_Pup` は仔。c4210710 の部品で確かめた・2026-10-30）。
    ///     書き方は 103_ModKnobs と同じ（起動後に BepInEx の ConfigEntry へ書く。cfg ファイルも書き直される）。Hunting の値はサーバーと同期するので、
    ///     サーバーの Everheim が書いた値が全員へ配られる。プレハブ名は c4210710 のバンドルから拾った（2026-10-30）。実在は自己検査で数える。
    ///   ・影の一式（southsil・極北）のセット効果 `SetEffect_lightwraith` は表示名が英語の「Wraith」で、翻訳の鍵を持たない。
    ///     言語が日本語のときだけ、名前と説明を鍵（`$se_everheim_lightwraith`・`…_tooltip`）に差し替え、日本語は辞書
    ///     `tools/everheim_ja_tokens.tsv` に置く（名前の本物は辞書・[V-182]）。一語の英語名の置き換え（`=Wraith`）は「Stamina Wraith」など
    ///     別の品の名前まで巻き込むので使わない。
    /// </summary>
    internal static class DeepNorthCompatConfig
    {
        public const string Section = "181_DeepNorthCompat";
        public const string DefaultHunting = "Moose,Seal";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> HuntingDeepNorth;
        public static ConfigEntry<bool> ShadowSetName;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、極北まわりの他の mod の設定と表示を下の値に合わせる。false で何も書かない（前に書いた cfg の値は残る）。");
            HuntingDeepNorth = config.Bind(Section, "HuntingDeepNorth", DefaultHunting,
                "blacks7ar-Hunting の極北の追跡対象（[3- Hunters Instinct] の Tier8 DeepNorth）に書く prefab 名（カンマ区切り）。" +
                "Hunting の既定は外した MonstrumDeepNorth の生き物だけで、1匹も追えない。空にすると書かない。");
            ShadowSetName = config.Bind(Section, "ShadowSetName", true,
                "true で、影の一式のセット効果（英語の「Wraith」）を辞書の日本語名にする（言語が日本語のときだけ）。");
            ServerConfig.Register("dncOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("dncHunt", () => HuntingDeepNorth.Value);
            ServerConfig.Register("dncSs", () => ShadowSetName.Value ? "1" : "0");
        }

        public static bool IsOn() { return Enabled != null && ServerConfig.GetInt("dncOn", Enabled.Value ? 1 : 0) == 1; }
        public static string Hunting() { return HuntingDeepNorth == null ? DefaultHunting : ServerConfig.GetString("dncHunt", HuntingDeepNorth.Value); }
        public static bool ShadowName() { return ShadowSetName != null && ServerConfig.GetInt("dncSs", ShadowSetName.Value ? 1 : 0) == 1; }
    }

    internal static class DeepNorthCompat
    {
        public const string Tag = "[Everheim/極北の相性] ";
        public const string HuntingGuid = "blacks7ar.Hunting";
        public const string HuntingSection = "3- Hunters Instinct";
        public const string HuntingKey = "Tier8 DeepNorth";
        public const string ShadowSe = "SetEffect_lightwraith";
        public const string ShadowNameKey = "$se_everheim_lightwraith";
        public const string ShadowTipKey = "$se_everheim_lightwraith_tooltip";
        private static readonly string[] ShadowPrefabs = { "ss_lightwraithhelm", "ss_lightwraith", "ss_lightwraith_legs", "ss_cape_lightwraith" };

        private static float _next;
        private static string _huntSig;
        private static int _named;
        /// <summary>差し替える前の英語の名前と説明（日本語以外へ戻したときに戻す）。</summary>
        private static string _origName, _origTip;

        internal static void OnUpdate()
        {
            if (Time.time < _next || DeepNorthCompatConfig.Enabled == null) return;
            _next = Time.time + 2f;
            if (!DeepNorthCompatConfig.IsOn()) return;
            WriteHunting();
            if (DeepNorthCompatConfig.ShadowName()) NameShadowSet("起動後");
            else RestoreShadowSet();
        }

        // ------------------------------------------------------------------
        // blacks7ar-Hunting
        // ------------------------------------------------------------------

        private static void WriteHunting()
        {
            string value = DeepNorthCompatConfig.Hunting().Trim();
            if (value.Length == 0 || string.Equals(value, _huntSig, StringComparison.Ordinal)) return;
            ConfigEntryBase entry = HuntingEntry();
            if (entry == null) return;   // 印は付けない（mod が後から読み込まれたら、次の回に書く）
            string before = entry.GetSerializedValue();
            if (before == value)
            {
                _huntSig = value;
                Plugin.Log.LogInfo(Tag + "Hunting の極北の追跡対象はもう " + value + "（書かない）");
                return;
            }
            try
            {
                entry.SetSerializedValue(value);
                if (entry.GetSerializedValue() == value) _huntSig = value;
                Plugin.Log.LogInfo(Tag + "Hunting の極北の追跡対象: " + before + " → " + entry.GetSerializedValue());
            }
            catch (Exception e) { FirstN.Log("dnc.huntfail", 3, Tag + "Hunting の極北の追跡対象に " + value + " を書けなかった: " + e.Message); }
        }

        /// <summary>Hunting が入っていなければ null（ログに1回だけ出す）。</summary>
        private static ConfigEntryBase HuntingEntry()
        {
            BepInEx.PluginInfo info;
            if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(HuntingGuid, out info) || info == null || info.Instance == null)
            {
                FirstN.Log("dnc.nohunt", 1, Tag + HuntingGuid + " が入っていない。極北の追跡対象は書かない");
                return null;
            }
            ConfigFile cfg = info.Instance.Config;
            var def = new ConfigDefinition(HuntingSection, HuntingKey);
            if (!cfg.ContainsKey(def))
            {
                FirstN.Log("dnc.nokey", 1, Tag + HuntingGuid + " [" + HuntingSection + "] " + HuntingKey + " が見つからない（mod の版が変わった？）");
                return null;
            }
            return cfg[def];
        }

        // ------------------------------------------------------------------
        // 影の一式のセット効果の名前
        // ------------------------------------------------------------------

        /// <summary>何度呼んでも同じ。日本語でないときは元の英語へ戻す。辞書に鍵が無いときは何もしない。</summary>
        internal static void NameShadowSet(string origin)
        {
            ObjectDB db = ObjectDB.instance;
            Localization loc = Localization.instance;
            if (db == null || loc == null) return;
            if (!string.Equals(loc.GetSelectedLanguage(), "Japanese", StringComparison.Ordinal))
            {
                RestoreShadowSet();
                return;
            }
            if (!Known(loc, ShadowNameKey)) return;
            bool tip = Known(loc, ShadowTipKey);
            int n = 0;
            foreach (StatusEffect s in ShadowEffects(db))
            {
                if (s.m_name == ShadowNameKey) continue;
                if (_origName == null)
                {
                    _origName = s.m_name;
                    _origTip = s.m_tooltip;
                }
                s.m_name = ShadowNameKey;
                if (tip) s.m_tooltip = ShadowTipKey;
                n++;
            }
            if (n > 0 && _named == 0)
                Plugin.Log.LogInfo(Tag + "影の一式のセット効果の名前を辞書の日本語へ（" + origin + "・" + n + "か所）: " + loc.Localize(ShadowNameKey));
            _named += n;
        }

        /// <summary>差し替えた名前を元の英語へ戻す（言語を日本語以外へ戻したとき・切ったとき）。鍵のまま「[se_…]」と出さないように。</summary>
        internal static void RestoreShadowSet()
        {
            ObjectDB db = ObjectDB.instance;
            if (db == null || _origName == null) return;
            foreach (StatusEffect s in ShadowEffects(db))
            {
                if (s.m_name != ShadowNameKey) continue;
                s.m_name = _origName;
                s.m_tooltip = _origTip;
            }
        }

        private static bool Known(Localization loc, string key)
        {
            string v = loc.Localize(key);
            return !string.IsNullOrEmpty(v) && v != key && !v.StartsWith("[", StringComparison.Ordinal);
        }

        /// <summary>ObjectDB の一覧・4つの品が持っているもの・本人に付いているもの（同じ実体のことも別の実体のこともある）。</summary>
        private static System.Collections.Generic.List<StatusEffect> ShadowEffects(ObjectDB db)
        {
            var list = new System.Collections.Generic.List<StatusEffect>();
            int hash = ShadowSe.GetStableHashCode();
            StatusEffect listed = db.GetStatusEffect(hash);
            if (listed != null) list.Add(listed);
            foreach (string prefab in ShadowPrefabs)
            {
                GameObject go = db.GetItemPrefab(prefab);
                ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
                StatusEffect s = drop != null && drop.m_itemData != null && drop.m_itemData.m_shared != null ? drop.m_itemData.m_shared.m_setStatusEffect : null;
                if (s != null && s.name == ShadowSe && !list.Contains(s)) list.Add(s);
            }
            Player me = Player.m_localPlayer;
            StatusEffect active = me != null && me.GetSEMan() != null ? me.GetSEMan().GetStatusEffect(hash) : null;
            if (active != null && !list.Contains(active)) list.Add(active);
            return list;
        }

        // ------------------------------------------------------------------
        // 自己検査（DeepNorthCheck から呼ぶ。複製の専用サーバーでだけ走る）
        // ------------------------------------------------------------------

        internal static void SelfCheck(Action<string, bool, string> ok)
        {
            string want = DeepNorthCompatConfig.Hunting().Trim();
            foreach (string raw in want.Split(','))
            {
                string n = raw.Trim();
                if (n.Length == 0) continue;
                GameObject go = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(n) : null;
                bool creature = go != null && go.GetComponent<Character>() != null;
                ok("極北の獲物 " + n + " が生き物の prefab として実在する", creature, go == null ? "prefab が無い" : creature ? "ある" : "prefab はあるが Character が無い");
            }
            ConfigEntryBase entry = HuntingEntry();
            if (entry == null) Plugin.Log.LogInfo(DeepNorthCheck.CheckTag + "SKIP Hunting の極北の追跡対象（Hunting が無いか、鍵が無い）");
            else ok("Hunting の極北の追跡対象が " + want, entry.GetSerializedValue() == want, entry.GetSerializedValue());

            ObjectDB db = ObjectDB.instance;
            Localization loc = Localization.instance;
            if (db == null || loc == null || !string.Equals(loc.GetSelectedLanguage(), "Japanese", StringComparison.Ordinal))
            {
                Plugin.Log.LogInfo(DeepNorthCheck.CheckTag + "SKIP 影の一式の名前（言語が日本語でない: " + (loc != null ? loc.GetSelectedLanguage() : "?") + "）");
                return;
            }
            NameShadowSet("自己検査");
            var effects = ShadowEffects(db);
            if (effects.Count == 0)
            {
                Plugin.Log.LogInfo(DeepNorthCheck.CheckTag + "SKIP 影の一式の名前（" + ShadowSe + " が無い）");
                return;
            }
            bool all = true;
            foreach (StatusEffect s in effects) if (s.m_name != ShadowNameKey) all = false;
            ok("影の一式のセット効果が辞書の名前（" + loc.Localize(ShadowNameKey) + "）", all, effects.Count + "か所・" + loc.Localize(effects[0].m_name));
        }
    }
}
