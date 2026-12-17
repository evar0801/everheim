using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// **湧き場（巣・山・穴）を壊しにくくする**（作者の要望・2026-09-12）。
    ///
    /// きっかけ:
    ///   「スポナーに全属性耐性を付けて壊しにくくする」
    ///
    /// なぜ効くのか:
    ///   グレイドワーフの巣・ドラウグルの山・ブロブの穴などは `SpawnArea` と `Destructible` を
    ///   同じ GameObject に持っている。壊すと湧きが止まるので、**見つけたら殴って潰す**のが定石になり、
    ///   バイオームの緊張が early game で消える。耐性を上げると「潰すのに手間がかかる」＝**判断が生まれる**。
    ///
    /// 当て先（IL で確認した実物・`refs/dumps/assembly_valheim_1.0.txt`）:
    /// <code>
    ///   Destructible::m_damages     DamageModifiers : Public
    ///   Destructible::m_health      Single          : Public
    ///   Destructible::m_minToolTier Int32           : Public
    ///
    ///   DamageModifiers の中身（全部 Public）:
    ///     m_blunt m_slash m_pierce m_chop m_pickaxe
    ///     m_fire  m_frost m_lightning m_poison m_spirit
    ///     m_nonPlayer   ← 🔴 これは「他のクリーチャーからのダメージ」。触らない
    ///
    ///   DamageModifier（列挙）:
    ///     Normal / Resistant / VeryResistant / Immune /
    ///     Weak / VeryWeak / SlightlyResistant / SlightlyWeak / Ignore
    /// </code>
    ///
    /// 🔴 **prefab に当てるので、既存ワールドの湧き場にも効く。**
    ///   ロケーション生成時に焼かれる設定（`44_DungeonEnemies` の最低星数など）と違い、
    ///   `Destructible` の値はインスタンス生成のたびに prefab から写されるため。
    ///
    /// 🔴 **`m_nonPlayer` を触らないのは意図的。**
    ///   ここを固めると、トロルが巣を壊す・炎上で燃え落ちるといった**バニラの連鎖が死ぬ**。
    /// </summary>
    internal static class SpawnerArmorConfig
    {
        public const string Section = "48_Spawners";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Resistance;
        public static ConfigEntry<string> KeepNormal;
        public static ConfigEntry<float> HealthMultiplier;
        public static ConfigEntry<int> MinToolTier;
        public static ConfigEntry<string> ExcludeNames;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "湧き場（グレイドワーフの巣・ドラウグルの山・ブロブの穴など）を壊しにくくする。\n" +
                "対象は `SpawnArea` と `Destructible` を両方持つ prefab。\n" +
                "🔴 prefab に当てるので**既存ワールドにも効く**。");

            Resistance = config.Bind(
                Section, "Resistance", "VeryResistant",
                new ConfigDescription(
                    "湧き場に当てる耐性。全属性に一律で当てる。\n" +
                    "Normal（既定のまま）/ SlightlyResistant / Resistant / VeryResistant / Immune",
                    new AcceptableValueList<string>(
                        "Normal", "SlightlyResistant", "Resistant", "VeryResistant", "Immune")));

            KeepNormal = config.Bind(
                Section, "KeepNormal", "fire",
                "🔴 **ここに書いた属性だけはバニラのまま**にする（カンマ区切り）。\n" +
                "既定が `fire` なのは、**焼き討ちという戦術を残すため**。\n" +
                "全部固めると「近づけないので諦める」になり、選択肢ではなく壁になる。\n" +
                "\n" +
                "使える名前: blunt, slash, pierce, chop, pickaxe, fire, frost, lightning, poison, spirit\n" +
                "空にすると全属性を固める。");

            HealthMultiplier = config.Bind(
                Section, "HealthMultiplier", 1f,
                new ConfigDescription(
                    "湧き場の体力の倍率。1 で触らない。\n" +
                    "🔴 耐性と両方上げると効果が掛け算になる。まず耐性だけで様子を見る。",
                    new AcceptableValueRange<float>(0.25f, 10f)));

            ExcludeNames = config.Bind(
                Section, "ExcludeNames", "",
                "🔴 **ここに書いた名前を含む湧き場は固めない**（カンマ区切り・部分一致・大文字小文字は無視）。\n" +
                "\n" +
                "なぜ要るか: この設定は**名前ではなくコンポーネントで対象を選ぶ**ので、\n" +
                "**他の mod が足した湧き場まで巻き込む**。それは大抵は狙いどおりだが、\n" +
                "「拠点を制圧する」ことが遊びの中身になっている mod では**逆効果**になる。\n" +
                "\n" +
                "例: `Corsairs` の海賊拠点を除外する → `ExcludeNames = Corsair`\n" +
                "🔴 まず `48_Spawners` のログに出る**適用件数**を見て、増えていたら中身を疑う。");

            MinToolTier = config.Bind(
                Section, "MinToolTier", -1,
                new ConfigDescription(
                    "湧き場を壊すのに要る道具の格。-1 で触らない。\n" +
                    "🔴 上げると**その格の道具を持つまで一切壊せなくなる**（耐性と違い、殴っても0ダメージ）。" +
                    "進行を止める力が強いので、意図がある時だけ使う。",
                    new AcceptableValueRange<int>(-1, 4)));

            ServerConfig.Register("spOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("spArmor", () => Enabled.Value ? Resistance.Value : "Normal");
            ServerConfig.Register("spKeep", () => KeepNormal.Value);
            ServerConfig.Register("spHp", () => ServerConfig.Num(HealthMultiplier.Value));
            ServerConfig.Register("spTier", () => ServerConfig.Num(MinToolTier.Value));
            ServerConfig.Register("spExclude", () => ExcludeNames.Value);
        }
    }

    internal static class SpawnerArmor
    {
        /// <summary>文字列から `DamageModifier` を引く。読めなければ Normal。</summary>
        public static HitData.DamageModifier Parse(string s)
        {
            if (string.IsNullOrEmpty(s))
                return HitData.DamageModifier.Normal;

            switch (s.Trim().ToLowerInvariant())
            {
                case "immune": return HitData.DamageModifier.Immune;
                case "veryresistant": return HitData.DamageModifier.VeryResistant;
                case "resistant": return HitData.DamageModifier.Resistant;
                case "slightlyresistant": return HitData.DamageModifier.SlightlyResistant;
                case "normal": return HitData.DamageModifier.Normal;
                default:
                    Plugin.Log.LogWarning($"[Everheim] 48_Spawners: 耐性 '{s}' が読めないので Normal にする。");
                    return HitData.DamageModifier.Normal;
            }
        }

        /// <summary>`ExcludeNames` に当たる湧き場かどうか（部分一致・大文字小文字は無視）。</summary>
        public static bool Excluded(string excludeList, string prefabName)
        {
            if (string.IsNullOrEmpty(excludeList) || string.IsNullOrEmpty(prefabName))
                return false;

            string[] parts = excludeList.Split(',');
            for (int i = 0; i < parts.Length; i++)
            {
                string n = parts[i].Trim();
                if (n.Length == 0)
                    continue;
                if (prefabName.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        /// <summary>`KeepNormal` に書いてある属性かどうか。</summary>
        public static bool Keeps(string keepList, string damageType)
        {
            if (string.IsNullOrEmpty(keepList))
                return false;

            string[] parts = keepList.Split(',');
            for (int i = 0; i < parts.Length; i++)
                if (string.Equals(parts[i].Trim(), damageType, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
    }

    /// <summary>
    /// 起動時に、`SpawnArea` を持つ prefab の `Destructible` を固める。
    /// 🔴 **prefab 側に当てるので一度で済み、既存ワールドのインスタンスにも効く**
    ///   （インスタンスは生成のたびに prefab から値を写すため）。
    /// </summary>
    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_SpawnerArmor
    {
        /// <summary>
        /// 当てる前の値（prefab 名ごと）。🔴 `ZNetScene.Awake` はワールドに入り直すたびに走り、prefab への書き換えは残る
        /// （Unpredictable.cs の注記と同じ）。元を控えずに掛けていた頃は、入り直すたびに体力が掛け算で増え、cfg を戻しても元に戻らなかった
        /// （2026-10-30 黒い森の敵対性評価 #5）。いまは毎回「元へ戻してから当てる」。
        /// </summary>
        private sealed class Orig
        {
            public HitData.DamageModifiers Damages;
            public float Health;
            public int MinToolTier;
        }

        private static readonly Dictionary<string, Orig> _orig = new Dictionary<string, Orig>(StringComparer.Ordinal);

        private static void Postfix(ZNetScene __instance)
        {
            if (SpawnerArmorConfig.Enabled == null)
                return;
            if (__instance == null || __instance.m_prefabs == null)
                return;

            // 🔴 有効かどうかもサーバーの値に揃える（手元の Enabled だけで決めると、持ち主の端末ごとに固さが変わった・評価 #7）。
            bool on = ServerConfig.GetInt("spOn", SpawnerArmorConfig.Enabled.Value ? 1 : 0) == 1;
            string resName = ServerConfig.GetString("spArmor", SpawnerArmorConfig.Resistance.Value);
            string keep = ServerConfig.GetString("spKeep", SpawnerArmorConfig.KeepNormal.Value);
            float hpMul = ServerConfig.GetFloat("spHp", SpawnerArmorConfig.HealthMultiplier.Value);
            int tier = ServerConfig.GetInt("spTier", SpawnerArmorConfig.MinToolTier.Value);
            string exclude = ServerConfig.GetString("spExclude", SpawnerArmorConfig.ExcludeNames.Value);

            HitData.DamageModifier res = SpawnerArmor.Parse(resName);
            // 🔴 Normal は説明どおり「既定のまま」＝耐性は触らない。体力や道具の格だけ変える設定で、
            //    バニラの弱点・耐性（巣の火の弱点など）を Normal で上書きして消していた（評価 #6）。
            bool touchRes = res != HitData.DamageModifier.Normal;
            if (!on || (!touchRes && hpMul == 1f && tier < 0))
                on = false;   // 何もしない設定。前に当てた分は下で元へ戻す

            int touched = 0;
            int skipped = 0;

            try
            {
                for (int i = 0; i < __instance.m_prefabs.Count; i++)
                {
                    GameObject go = __instance.m_prefabs[i];
                    if (go == null)
                        continue;

                    // 🔴 湧き場の判定は**名前ではなくコンポーネント**で行う。
                    //    名前で判別すると mod が足した湧き場を取りこぼす。
                    if (go.GetComponent<SpawnArea>() == null)
                        continue;

                    Destructible des = go.GetComponent<Destructible>();
                    if (des == null)
                        continue;

                    if (!_orig.TryGetValue(go.name, out Orig o))
                    {
                        o = new Orig
                        {
                            Damages = global::Everheim.Orig.Get(global::Everheim.Orig.Key(des, "m_damages"), des.m_damages),
                            Health = global::Everheim.Orig.Get(global::Everheim.Orig.Key(des, "m_health"), des.m_health),
                            MinToolTier = global::Everheim.Orig.Get(global::Everheim.Orig.Key(des, "m_minToolTier"), des.m_minToolTier),
                        };
                        _orig[go.name] = o;
                    }
                    des.m_damages = o.Damages;
                    des.m_health = o.Health;
                    des.m_minToolTier = o.MinToolTier;
                    if (!on)
                        continue;

                    // 🔴 他の mod の湧き場を除外できるようにする
                    //    （「拠点を制圧する」が遊びの中身の mod では逆効果になる）。
                    if (SpawnerArmor.Excluded(exclude, go.name))
                    {
                        skipped++;
                        continue;
                    }

                    if (touchRes)
                    {
                        HitData.DamageModifiers m = des.m_damages;

                        if (!SpawnerArmor.Keeps(keep, "blunt")) m.m_blunt = res;
                        if (!SpawnerArmor.Keeps(keep, "slash")) m.m_slash = res;
                        if (!SpawnerArmor.Keeps(keep, "pierce")) m.m_pierce = res;
                        if (!SpawnerArmor.Keeps(keep, "chop")) m.m_chop = res;
                        if (!SpawnerArmor.Keeps(keep, "pickaxe")) m.m_pickaxe = res;
                        if (!SpawnerArmor.Keeps(keep, "fire")) m.m_fire = res;
                        if (!SpawnerArmor.Keeps(keep, "frost")) m.m_frost = res;
                        if (!SpawnerArmor.Keeps(keep, "lightning")) m.m_lightning = res;
                        if (!SpawnerArmor.Keeps(keep, "poison")) m.m_poison = res;
                        if (!SpawnerArmor.Keeps(keep, "spirit")) m.m_spirit = res;
                        // 🔴 m_nonPlayer は触らない（トロルが巣を壊す等のバニラの連鎖を守る）。

                        des.m_damages = m;
                    }

                    if (hpMul != 1f)
                        des.m_health = Mathf.Max(1f, o.Health * hpMul);

                    if (tier >= 0)
                        des.m_minToolTier = tier;

                    touched++;
                }
                if (!on)
                    return;

                Plugin.Log.LogInfo(
                    $"[Everheim] 湧き場を {touched} 種類ぶん固めた（{resName}" +
                    (string.IsNullOrEmpty(keep) ? "" : $"、{keep} は据え置き") +
                    (hpMul != 1f ? $"、体力 x{ServerConfig.Num(hpMul)}" : "") +
                    (tier >= 0 ? $"、道具の格 {tier}" : "") +
                    (skipped > 0 ? $"、除外 {skipped} 種" : "") + "）。");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim] 48_Spawners の適用に失敗した: {e.Message}");
            }
        }
    }
}
