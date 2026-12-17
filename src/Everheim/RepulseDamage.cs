using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// MM94 SpecialAttack の技の発動レベルを、Everheim の門（114_TechniqueGates・技の表 techniques.tsv）に揃える（節 `365_RepulseDamage`・2026-11-27）。
    ///
    /// 知らせ（友人 友人F さん・Discord 11:20）:「属性ダメージLv20の「杖の解放」ダメージない」（作者「これの対応もworktreeでやっておいて」）
    ///
    /// ── 原因（MM94 SpecialAttack.dll を ilspycmd で読んだ）──
    ///   技の表は杖の解放（ElementalMagic の mm94）を Lv20 で開ける。Everheim の門（SkillLimitSystem.ShouldBlock の前置き）は Lv20 で通す。
    ///   ところが MM94 は技ごとに自分の発動レベル（[Repulse] MinLevel = 30 など）を持ち、未満だと「キーを受け取るだけで何もしない」
    ///   （RepulseSystem: `if (level &lt; RpMinLevel) return true;`・エイトルも待ち時間も使わない）。Lv20〜29 では技の画面で開いているのに何も起きない。
    ///   ほかの技も同じ形（SpinningSweep 40・ImpactBurst 40・Aftershock 30・SpearPin 30・StormField 30・GlacialBreath 30・NatureMend 30・SummonBurst 30 など）。
    /// ── 前の見立て（V-744）は外れ ──
    ///   「杖という品のダメージが0」は、火の杖（打120・火120）でもクラスター爆弾（打12・火12）でも当たらなかった。
    ///   弾の prefab の m_damage はプレイヤーの攻撃では Projectile.Setup に上書きされて使われない（PoC の枝 claude/poc-magic-damage-source-09ea87 が読んだ）ので、
    ///   それを足す直しは間違いだった。外した。
    /// ── ここでやること ──
    ///   Everheim の門が入っている間、MM94 の技の発動レベル（MinLevel・MinSkillLevel。受け身の TwinCast は除く）を手元で 0 にする。門は Everheim の1か所になる。
    ///   cfg のファイルには書かない（SaveOnConfigSet を止めて値だけ変える）。門を切ったら、元の値に戻す。
    /// </summary>
    internal static class RepulseDamageConfig
    {
        public const string Section = "365_RepulseDamage";
        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、Everheim の門（114_TechniqueGates）が入っている間、MM94 SpecialAttack の技ごとの発動レベルを 0 にして、技を開くレベルを Everheim の技の表に揃える。");
        }
    }

    internal static class RepulseDamage
    {
        internal const string Tag = "[Everheim/MM94 の発動レベル]";
        private static bool _found;
        private static ConfigFile _file;
        private static readonly List<KeyValuePair<ConfigEntry<float>, float>> Entries = new List<KeyValuePair<ConfigEntry<float>, float>>();
        private static bool _zeroed;

        /// <summary>技の発動レベルの設定（受け身の TwinCast を除く）を集める。プレイヤーが出たときに1回。</summary>
        internal static void Install()
        {
            if (_found) { Sync(); return; }
            _found = true;
            Type plugin = null;
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                if (a.GetName().Name == "SpecialAttackPlugin") plugin = a.GetType("SpecialAttackPlugin.Plugin", false);
            if (plugin == null) { Plugin.Log.LogInfo($"{Tag} MM94 SpecialAttack が入っていない（何もしない）"); return; }
            foreach (FieldInfo f in plugin.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (!(f.GetValue(null) is ConfigEntry<float> e)) continue;
                string key = e.Definition.Key, sec = e.Definition.Section;
                if ((key != "MinLevel" && key != "MinSkillLevel") || sec == "TwinCast") continue;
                Entries.Add(new KeyValuePair<ConfigEntry<float>, float>(e, e.Value));
                _file = e.ConfigFile;
            }
            Plugin.Log.LogInfo($"{Tag} 技の発動レベルを {Entries.Count} 個見つけた");
            Sync();
        }

        /// <summary>門が入っていれば 0、切れていれば元の値にする（ファイルには書かない）。</summary>
        internal static void Sync()
        {
            if (Entries.Count == 0) return;
            bool want = RepulseDamageConfig.Enabled != null && RepulseDamageConfig.Enabled.Value && TechniqueGatesConfig.IsOn();
            if (want == _zeroed) return;
            bool save = _file != null && _file.SaveOnConfigSet;
            try
            {
                if (_file != null) _file.SaveOnConfigSet = false;
                var names = new List<string>();
                foreach (var kv in Entries)
                {
                    kv.Key.Value = want ? 0f : kv.Value;
                    names.Add($"{kv.Key.Definition.Section} {kv.Value:0}");
                }
                _zeroed = want;
                Plugin.Log.LogInfo(want
                    ? $"{Tag} Everheim の門に揃えるため 0 にした（元: {string.Join("・", names)}）"
                    : $"{Tag} 門が切れているので元の値に戻した");
            }
            finally { if (_file != null) _file.SaveOnConfigSet = save; }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class RepulseDamage_Player_OnSpawned
    {
        private static void Postfix()
        {
            try { RepulseDamage.Install(); }
            catch (Exception e) { Plugin.Log.LogWarning($"{RepulseDamage.Tag} 揃えるときに落ちた: {e}"); }
        }
    }
}
