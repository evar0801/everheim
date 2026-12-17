using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 103_ModKnobs — ラベル C2 の「蛇口を Everheim が持つ」の実体（[V-313追記5]・docs/research/c2_damage_knobs.md）。
    /// 他の mod の cfg の値を、Everheim が起動後に書き込む。サーバーの値が配られる（ServerConfig）ので、
    /// サーバーと同期しない mod（KeenCombat など）でも、全員の端末で同じ値になる。
    ///   書式: `GUID|セクション|キー=値` を `;` で区切る。値は cfg に書くときと同じ形（TomlTypeConverter で読む）。
    /// 🔴 効くのは、その mod が値を使うたびに `.Value` を読み直す作りのときだけ（起動時に覚える作りなら次の起動から）。
    ///   KeenCombat の暗殺は `Plugin.KnifeSkillDamage.Value` を打つたびに読む（2026-10-29 に逆コンパイルで確認）。
    /// 🔴 書き込むと BepInEx がその mod の cfg ファイルも書き直す（SaveOnConfigSet）。
    /// </summary>
    internal static class ModKnobsConfig
    {
        public const string Section = "103_ModKnobs";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Entries;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、Entries の値を他の mod の cfg へ書き込む（ラベル C2 の「蛇口を Everheim が持つ」・[V-313追記5]）。");
            Entries = config.Bind(Section, "Entries", "Bhimas.KeenCombat|Knife Assassination|DamageMultiplier=1.5",
                "`GUID|セクション|キー=値` を `;` で区切る。サーバーの値が配られる。2026-10-29 作者決裁: ナイフの暗殺 ×2 → ×1.5。");
            ServerConfig.Register("mkOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("mkE", () => Entries.Value);
        }

        public static bool IsOn() => Enabled != null && ServerConfig.GetInt("mkOn", Enabled.Value ? 1 : 0) == 1;
        public static string List() => Entries == null ? "" : ServerConfig.GetString("mkE", Entries.Value);
    }

    internal static class ModKnobs
    {
        private const string Log = "[ModKnobs]";
        private static string _sig;
        private static float _next;

        internal static void OnUpdate()
        {
            if (Time.time < _next || ModKnobsConfig.Entries == null) return;
            _next = Time.time + 2f;
            string list = ModKnobsConfig.List();
            string sig = (ModKnobsConfig.IsOn() ? "1|" : "0|") + list;
            if (sig == _sig) return;
            _sig = sig;
            if (!ModKnobsConfig.IsOn()) { Plugin.Log.LogInfo($"{Log} 切ってある（Enabled = false）。書き込まない"); return; }
            int ok = 0, miss = 0, same = 0;
            foreach (string raw in list.Split(';'))
            {
                string e = raw.Trim();
                if (e.Length == 0) continue;
                string[] parts = e.Split('|');
                int eq = parts.Length == 3 ? parts[2].IndexOf('=') : -1;
                if (eq <= 0) { miss++; FirstN.Log("modknobs_fmt", 5, $"{Log} 書式が違う: {e}（GUID|セクション|キー=値）"); continue; }
                string guid = parts[0].Trim(), section = parts[1].Trim(), key = parts[2].Substring(0, eq).Trim(), value = parts[2].Substring(eq + 1).Trim();
                if (!BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue(guid, out BepInEx.PluginInfo info) || info?.Instance == null)
                { miss++; Plugin.Log.LogInfo($"{Log} {guid} が入っていない。飛ばす（{section} / {key}）"); continue; }
                ConfigFile cfg = info.Instance.Config;
                var def = new ConfigDefinition(section, key);
                if (!cfg.ContainsKey(def)) { miss++; Plugin.Log.LogWarning($"{Log} {guid} [{section}] {key} が見つからない（mod の版が変わった？）"); continue; }
                ConfigEntryBase entry = cfg[def];
                string before = entry.GetSerializedValue();
                if (before == value) { same++; Plugin.Log.LogInfo($"{Log} {guid} [{section}] {key} = {value}（もう同じ）"); continue; }
                try
                {
                    entry.SetSerializedValue(value);
                    string after = entry.GetSerializedValue();
                    ok++;
                    Plugin.Log.LogInfo($"{Log} {guid} [{section}] {key}: {before} → {after}");
                }
                catch (Exception ex) { miss++; Plugin.Log.LogWarning($"{Log} {guid} [{section}] {key} に {value} を書けなかった: {ex.Message}"); }
            }
            Plugin.Log.LogInfo($"{Log} 書いた {ok} 件・もう同じ {same} 件・書けなかった {miss} 件");
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_ModKnobs
    {
        private static void Postfix()
        {
            try { ModKnobs.OnUpdate(); }
            catch (Exception e) { FirstN.Log("modknobs", 3, $"[ModKnobs] 落ちた: {e}"); }
        }
    }
}
