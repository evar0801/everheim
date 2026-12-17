using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// CLLC の「ドロップ」まわりを Everheim に取り込んだもの。
    ///
    /// 実機 CLLC の設定（既定と違う分だけ・実測）:
    ///   Loot system to be used                        = Linear     （既定 CalculateChance）
    ///   Chance for additional loot per star (creature) = 100        （既定 50）
    ///   Chance for additional loot per star (boss)     = 100        （既定 50）
    ///   Multiplier for dropped boss items              = 3          （既定 1）
    ///   Creatures can drop multiple trophies           = On         （既定 Off）
    ///   Bosses can drop multiple trophies              = On         （既定 Off）
    ///   Drop multiplier for passive creatures          = 3          （既定 1）
    ///
    /// CLLC の Linear の式（PatchDropChances::CalculateAmount の IL から読んだ）:
    ///   factor = (1 + perStar * (level - 1)) * multiplier
    ///   最終量 = (int)(量 * factor + Random.Range(0f, 1f))     ← 端数は確率で切り上がる
    ///
    /// 🔴 バニラの星ドロップを先に殺す必要がある:
    ///   `CharacterDrop::GenerateDropList` は
    ///   `levelMultiplier = Mathf.Max(1, (int)Mathf.Pow(2, level - 1))` を作り、
    ///   `Drop::m_levelMultiplier` が true の項目の **ドロップ確率**に掛けている（IL で確認）。
    ///   つまりバニラの星ドロップは「星ごとに2倍」の指数。Linear と二重に掛かると跳ね上がる。
    ///   CLLC は Transpiler で潰していたが、ここでは
    ///   **計算の間だけ Character の m_level を 1 に見せる**という局所的な手で潰す
    ///   （Transpiler を書かない ＝ 1.0 の IL 変更で壊れない）。
    ///
    /// トロフィー:
    ///   実機は `Creatures/Bosses can drop multiple trophies = On` なので、
    ///   トロフィーも倍率の対象に含める（＝特別扱いしない）。
    /// </summary>
    internal static class LootControlConfig
    {
        public const string Section = "41_Loot";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> AdditionalLootPerStarCreature;
        public static ConfigEntry<float> AdditionalLootPerStarBoss;
        public static ConfigEntry<float> CreatureLootMultiplier;
        public static ConfigEntry<float> BossLootMultiplier;
        public static ConfigEntry<float> PassiveCreatureLootMultiplier;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "ドロップ量の調整を Everheim が受け持つ。" +
                "🔴 CLLC を入れたまま true にすると二重に効く。CLLC を外してから使う。");

            AdditionalLootPerStarCreature = config.Bind(
                Section, "AdditionalLootPerStarCreature", 100f,
                new ConfigDescription(
                    "敵の星1つあたりのドロップ増加(%)。100 なら星の数だけ素直に増える（星2で3倍）。\n" +
                    "🔴 これが「星を増やす代わりにドロップを増やす」の実体。",
                    new AcceptableValueRange<float>(0f, 1000f)));

            AdditionalLootPerStarBoss = config.Bind(
                Section, "AdditionalLootPerStarBoss", 100f,
                new ConfigDescription(
                    "ボスの星1つあたりのドロップ増加(%)。ボスが星0の間は出番がない。",
                    new AcceptableValueRange<float>(0f, 1000f)));

            CreatureLootMultiplier = config.Bind(
                Section, "CreatureLootMultiplier", 1f,
                new ConfigDescription(
                    "敵のドロップ全体の倍率。星とは無関係に掛かる。",
                    new AcceptableValueRange<float>(0f, 100f)));

            BossLootMultiplier = config.Bind(
                Section, "BossLootMultiplier", 3f,
                new ConfigDescription(
                    "ボスのドロップ全体の倍率。🔴 [V-012]「ボスに報酬を集める」と同じ向き。",
                    new AcceptableValueRange<float>(0f, 100f)));

            PassiveCreatureLootMultiplier = config.Bind(
                Section, "PassiveCreatureLootMultiplier", 3f,
                new ConfigDescription(
                    "受動的な生物（カモメ・カラスなど、DropOnDestroyed で落とすもの）のドロップ倍率。",
                    new AcceptableValueRange<float>(0f, 100f)));

            ServerConfig.Register("lootStar", () => ServerConfig.Num(AdditionalLootPerStarCreature.Value));
            ServerConfig.Register("lootStarBoss", () => ServerConfig.Num(AdditionalLootPerStarBoss.Value));
            ServerConfig.Register("lootMult", () => ServerConfig.Num(CreatureLootMultiplier.Value));
            ServerConfig.Register("lootMultBoss", () => ServerConfig.Num(BossLootMultiplier.Value));
            ServerConfig.Register("lootMultPassive", () => ServerConfig.Num(PassiveCreatureLootMultiplier.Value));
        }
    }

    internal static class LootControl
    {
        public static bool Enabled
        {
            get
            {
                return !Plugin.CllcPresent
                    && LootControlConfig.Enabled != null
                    && LootControlConfig.Enabled.Value;
            }
        }

        public static float PassiveMultiplier
        {
            get { return ServerConfig.GetFloat("lootMultPassive", LootControlConfig.PassiveCreatureLootMultiplier.Value); }
        }

        /// <summary>CLLC の Linear と同じ式。level は星の数 + 1。</summary>
        public static float Factor(bool isBoss, int level)
        {
            float perStar = isBoss
                ? ServerConfig.GetFloat("lootStarBoss", LootControlConfig.AdditionalLootPerStarBoss.Value) / 100f
                : ServerConfig.GetFloat("lootStar", LootControlConfig.AdditionalLootPerStarCreature.Value) / 100f;

            float multiplier = isBoss
                ? ServerConfig.GetFloat("lootMultBoss", LootControlConfig.BossLootMultiplier.Value)
                : ServerConfig.GetFloat("lootMult", LootControlConfig.CreatureLootMultiplier.Value);

            return (1f + perStar * Mathf.Max(0, level - 1)) * multiplier;
        }

        /// <summary>端数を確率で切り上げる。CLLC の `(int)(x + Random.Range(0f, 1f))` と同じ。</summary>
        public static int Scale(int amount, float factor)
        {
            if (amount <= 0)
                return amount;
            return Mathf.Max(0, (int)(amount * factor + UnityEngine.Random.Range(0f, 1f)));
        }
    }

    /// <summary>
    /// 敵とボスのドロップ量。
    /// Prefix でバニラの指数的な星ボーナスを止め、Postfix で線形に掛け直す。
    /// </summary>
    [HarmonyPatch(typeof(CharacterDrop), nameof(CharacterDrop.GenerateDropList))]
    public static class CharacterDrop_GenerateDropList_Linear
    {
        // Character::m_level は Private。ここだけ触れれば足りるので FieldRef で直接持つ。
        private static readonly AccessTools.FieldRef<Character, int> LevelRef =
            AccessTools.FieldRefAccess<Character, int>("m_level");

        /// <summary>__state には「元のレベル」を入れる。0 なら何も触っていない。</summary>
        private static void Prefix(Character ___m_character, out int __state)
        {
            __state = 0;

            if (!LootControl.Enabled || ___m_character == null)
                return;

            int level = ___m_character.GetLevel();
            __state = level;

            // バニラの Mathf.Pow(2, level - 1) を 1 にする。
            if (level > 1)
                LevelRef(___m_character) = 1;
        }

        private static void Postfix(
            Character ___m_character,
            ref List<KeyValuePair<GameObject, int>> __result,
            int __state)
        {
            if (__state <= 0 || ___m_character == null || __result == null)
                return;

            float factor = LootControl.Factor(___m_character.IsBoss(), __state);
            if (Mathf.Approximately(factor, 1f))
                return;

            for (int i = 0; i < __result.Count; i++)
            {
                KeyValuePair<GameObject, int> entry = __result[i];
                __result[i] = new KeyValuePair<GameObject, int>(
                    entry.Key, LootControl.Scale(entry.Value, factor));
            }
            FirstN.Log("41", 5, $"[Everheim] 41_Loot: {___m_character.name} (星{__state - 1}) のドロップを x{factor:0.00}");
        }

        /// <summary>途中で例外が飛んでもレベルを必ず戻す（戻し損ねると敵が星0のまま残る）。</summary>
        private static Exception Finalizer(Character ___m_character, int __state, Exception __exception)
        {
            if (__state > 1 && ___m_character != null)
                LevelRef(___m_character) = __state;
            return __exception;
        }
    }

    /// <summary>
    /// 受動的な生物（カモメ・カラス）のドロップ。
    /// これらは CharacterDrop ではなく `DropOnDestroyed` で落とす。
    ///
    /// 🔴 2026-11-14 から、飛ぶ鳥（RandomFlyingBird）と Character を持つ物だけに効く（それまでは DropOnDestroyed を持つ物全部＝小さい木・茂み・岩も3倍だった）。
    /// 個数の器は `DropTable::m_dropMin` / `m_dropMax`（どちらも Public）。
    /// 呼び出しの間だけ増やし、Finalizer で必ず戻す。
    /// </summary>
    [HarmonyPatch(typeof(DropOnDestroyed), "OnDestroyed")]
    public static class DropOnDestroyed_PassiveMultiplier
    {
        private static void Prefix(DropOnDestroyed __instance, out int[] __state)
        {
            __state = null;

            if (!LootControl.Enabled || __instance == null || __instance.m_dropWhenDestroyed == null)
                return;
            // 🔴 2026-11-14: 生き物（飛ぶ鳥・Character）だけ。小さい木・茂み・岩なども DropOnDestroyed で落とすので、絞らないと木材が3倍になっていた
            //   （作者「小さい木から落ちる木材の量多くない？」）
            if (__instance.GetComponent<RandomFlyingBird>() == null && __instance.GetComponent<Character>() == null)
                return;

            float multiplier = LootControl.PassiveMultiplier;
            if (multiplier <= 1f)
                return;

            DropTable table = __instance.m_dropWhenDestroyed;
            __state = new int[] { table.m_dropMin, table.m_dropMax };

            table.m_dropMin = LootControl.Scale(table.m_dropMin, multiplier);
            table.m_dropMax = LootControl.Scale(table.m_dropMax, multiplier);
        }

        private static Exception Finalizer(DropOnDestroyed __instance, int[] __state, Exception __exception)
        {
            if (__state != null && __instance != null && __instance.m_dropWhenDestroyed != null)
            {
                __instance.m_dropWhenDestroyed.m_dropMin = __state[0];
                __instance.m_dropWhenDestroyed.m_dropMax = __state[1];
            }
            return __exception;
        }
    }
}
