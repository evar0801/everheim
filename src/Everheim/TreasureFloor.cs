using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 「そこにしか無いもの」の下限を保証する（[V-057]）。
    ///
    /// 狙い（作者の判断・2026-09-12）:
    ///   ダンジョンの当たり外れを消す。守るのは **そのダンジョンの目玉だけ**で、全部ではない。
    ///   鉄・フェンリルの毛皮・黒い金属のような「そこへ行く理由になっているもの」が
    ///   **少なすぎて萎える**という状態を潰す。
    ///
    /// 効かせる場所は実測で2箇所に特定した（`fieldrefs.ps1`）:
    ///   `Container::m_defaultItems` を読むのは  → **`Container::AddDefaultItems`** だけ（宝箱の初回生成）
    ///   `MineRock5::m_dropItems`   を読むのは  → **`MineRock5::DamageArea`** だけ（鉱脈・粘液塊を壊した瞬間）
    ///
    /// 🔴 **`DropTable` そのものにパッチを当てない**理由:
    ///   `DropTable` は木の伐採・草刈り・敵ドロップなど**あらゆる場所**で使われる。
    ///   そこで「鉄は必ず3個」をやると、ダンジョンと無関係な場所まで巻き込む。
    ///   **呼び出し元を2つに絞ることで、効く範囲を「宝箱と鉱脈」に閉じている。**
    ///
    /// やること（呼び出しの間だけ差し替え、Finalizer で必ず戻す）:
    ///   1. `m_dropChance` を下限まで引き上げる … **「開けたのに空だった」を消す**
    ///   2. 目玉アイテムの `m_stackMin` を下限まで引き上げる … **出たときの量の下限**
    ///   3. 目玉アイテムの `m_weight` を倍率で上げる … **そもそも選ばれやすくする**
    ///
    /// 🔴 **既定のアイテム名は未検証。**
    ///   prefab 名はアセンブリのダンプに出てこない（インスペクタ値）。
    ///   `DungeonDiagnostics.cs` が出す `[Everheim/diag] chest ...` / `minerock ...` の行で
    ///   **実名を確認してから直す**。合わない名前は単に無視されるので、間違っていても害は無い。
    /// </summary>
    internal static class TreasureFloorConfig
    {
        public const string Section = "42_TreasureFloor";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> TargetItems;
        public static ConfigEntry<float> MinDropChance;
        public static ConfigEntry<int> MinDropKinds;
        public static ConfigEntry<float> TargetWeightMultiplier;
        public static ConfigEntry<bool> ApplyToChests;
        public static ConfigEntry<bool> ApplyToMineRocks;

        /// <summary>
        /// 「ダンジョンの目玉」の暫定リスト。`prefab名:最低個数` を `,` で並べる。
        /// 🔴 **prefab 名は未検証**（実測ログで直す）。
        /// </summary>
        public const string DefaultTargets =
            "IronScrap:3,FenrisHair:2,BlackMetalScrap:3,SurtlingCore:2,WitheredBone:2,YggdrasilWood:3,BlackMarble:3,Sap:2";

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "ダンジョンの目玉資源に下限を設ける。");

            TargetItems = config.Bind(
                Section, "TargetItems", DefaultTargets,
                "守る対象と最低個数。`prefab名:最低個数` を `,` で区切って並べる。\n" +
                "🔴 **prefab 名は未検証の暫定値。** `BepInEx/LogOutput.log` の `[Everheim/diag] chest ...` と\n" +
                "`[Everheim/diag] minerock ...` の行に実名が出るので、それを見て直す。\n" +
                "存在しない名前は無視されるだけなので、間違っていても壊れない。");

            MinDropChance = config.Bind(
                Section, "MinDropChance", 1.0f,
                new ConfigDescription(
                    "宝箱・鉱脈の `m_dropChance` の下限。1.0 で「必ず何か出る」＝**空の宝箱が無くなる**。\n" +
                    "0 にするとこの補正を切る。",
                    new AcceptableValueRange<float>(0f, 1f)));

            MinDropKinds = config.Bind(
                Section, "MinDropKinds", 6,
                new ConfigDescription(
                    "宝箱から出る**種類数**の下限（`DropTable.m_dropMin`）。0 で触らない。\n" +
                    "🔴 **ここが当たり外れの本体だった**（実測）。沈んだ墓の宝箱は\n" +
                    "`drops=4-5` かつ `oneOfEach=True` で、**14種類の中から4〜5種類しか出ない**。\n" +
                    "目玉（鉄など）は量そのものは多い（`IronScrap x10-20`）ので、\n" +
                    "**個数の下限より「選ばれるかどうか」の方が効く。**\n" +
                    "種類数を増やすと、目玉が入る確率が上がる。",
                    new AcceptableValueRange<int>(0, 20)));

            TargetWeightMultiplier = config.Bind(
                Section, "TargetWeightMultiplier", 1.5f,
                new ConfigDescription(
                    "目玉アイテムの抽選重み（`m_weight`）の倍率。1.0 で触らない。\n" +
                    "個数の下限だけでは「そもそも選ばれない」が防げないので、選ばれやすさも少し上げる。",
                    new AcceptableValueRange<float>(1f, 10f)));

            ApplyToChests = config.Bind(
                Section, "ApplyToChests", true,
                "宝箱（`Container.AddDefaultItems`）に適用する。");

            ApplyToMineRocks = config.Bind(
                Section, "ApplyToMineRocks", true,
                "鉱脈・粘液塊（`MineRock5.DamageArea`）に適用する。" +
                "🔴 沈んだ墓の鉄は宝箱より粘液塊の方が主なので、ここを切ると狙いが半分になる。");

            ServerConfig.Register("tfItems", () => TargetItems.Value);
            ServerConfig.Register("tfChance", () => ServerConfig.Num(MinDropChance.Value));
            ServerConfig.Register("tfKinds", () => ServerConfig.Num(MinDropKinds.Value));
            ServerConfig.Register("tfWeight", () => ServerConfig.Num(TargetWeightMultiplier.Value));
        }
    }

    internal static class TreasureFloor
    {
        public static bool Enabled
        {
            get { return TreasureFloorConfig.Enabled != null && TreasureFloorConfig.Enabled.Value; }
        }

        private static string _targetsRaw;
        private static Dictionary<string, int> _targets = new Dictionary<string, int>();

        /// <summary>`prefab名:最低個数` の一覧。文字列が変わったときだけ作り直す。</summary>
        private static Dictionary<string, int> Targets()
        {
            string raw = ServerConfig.GetString("tfItems", TreasureFloorConfig.TargetItems.Value);
            if (raw == _targetsRaw)
                return _targets;

            var parsed = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(raw))
            {
                string[] parts = raw.Split(',');
                for (int i = 0; i < parts.Length; i++)
                {
                    string entry = parts[i].Trim();
                    if (entry.Length == 0)
                        continue;

                    int sep = entry.IndexOf(':');
                    string name = sep > 0 ? entry.Substring(0, sep).Trim() : entry;
                    int amount = 1;
                    if (sep > 0)
                        int.TryParse(entry.Substring(sep + 1).Trim(), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out amount);

                    if (name.Length > 0 && amount > 0)
                        parsed[name] = amount;
                }
            }

            _targetsRaw = raw;
            _targets = parsed;
            return _targets;
        }

        /// <summary>退避した元の値。戻すのに必要な分だけ持つ。</summary>
        internal class State
        {
            public DropTable Table;
            public float DropChance;
            public int DropMin;
            public int DropMax;
            public int[] StackMin;
            public int[] StackMax;
            public float[] Weight;
        }

        /// <summary>
        /// 鉱脈・粘液塊を壊した瞬間（MineRock.RPC_Hit・MineRock5.DamageArea の差し込み）が呼ぶ。
        /// 🔴 2026-11-22 作者「決めた倍率に合わせる」: `47_ItemAmounts` で場所と量を決めた品が表にあるなら、
        ///    宝の床（必ず落とす・種類の下限・目玉の下限・重み）はかけず、決めた量だけを当てる。
        ///    沈んだ墓の泥山の鉄くず「2倍」が目玉の下限3に飲まれてバニラの約11〜48倍、
        ///    巨人の脳の軟組織「4倍」が「必ず落とす」と重なって約8.8倍になっていた（総点検・V-540）。
        ///    宝箱（Container.AddDefaultItems）はこれまでどおり Raise（宝の床の上に決めた量）。
        /// </summary>
        public static State RaiseForMineRock(DropTable table, string scopeName)
        {
            if (!HasRule(table, scopeName)) return Raise(table, scopeName);
            if (!Enabled || table == null || table.m_drops == null || table.m_drops.Count == 0) return null;
            var state = new State
            {
                Table = table,
                DropChance = table.m_dropChance,
                DropMin = table.m_dropMin,
                DropMax = table.m_dropMax,
                StackMin = new int[table.m_drops.Count],
                StackMax = new int[table.m_drops.Count],
                Weight = new float[table.m_drops.Count],
            };
            bool touched = false;
            for (int i = 0; i < table.m_drops.Count; i++)
            {
                DropTable.DropData d = table.m_drops[i];
                state.StackMin[i] = d.m_stackMin;
                state.StackMax[i] = d.m_stackMax;
                state.Weight[i] = d.m_weight;
                if (d.m_item == null) continue;
                ItemAmounts.Rule rule = ItemAmounts.Find(scopeName, d.m_item.name);
                if (rule == null) continue;
                int mn = d.m_stackMin, mx = d.m_stackMax;
                ItemAmounts.Apply(rule, ref mn, ref mx);
                if (mn == d.m_stackMin && mx == d.m_stackMax) continue;
                d.m_stackMin = mn;
                d.m_stackMax = mx;
                table.m_drops[i] = d;   // DropData は値型。書き戻さないと何も変わらない
                touched = true;
            }
            return touched ? state : null;
        }

        private static bool HasRule(DropTable table, string scopeName)
        {
            if (table == null || table.m_drops == null || string.IsNullOrEmpty(scopeName)) return false;
            foreach (DropTable.DropData d in table.m_drops)
                if (d.m_item != null && ItemAmounts.Find(scopeName, d.m_item.name) != null) return true;
            return false;
        }

        /// <summary>
        /// DropTable を下限まで底上げする。触った場合だけ State を返す（null なら何もしていない）。
        /// </summary>
        public static State Raise(DropTable table)
        {
            return Raise(table, null);
        }

        /// <summary>
        /// <paramref name="scopeName"/> は「どこの DropTable か」（prefab 名）。
        /// 🔴 これが無いと `47_ItemAmounts` の場所指定が効かない
        /// （「塊の鉄だけ2倍」と「宝箱の鉄は据え置き」を区別できなくなる）。
        /// </summary>
        public static State Raise(DropTable table, string scopeName)
        {
            if (!Enabled || table == null || table.m_drops == null || table.m_drops.Count == 0)
                return null;

            Dictionary<string, int> targets = Targets();
            float minChance = ServerConfig.GetFloat("tfChance", TreasureFloorConfig.MinDropChance.Value);
            float weightMult = ServerConfig.GetFloat("tfWeight", TreasureFloorConfig.TargetWeightMultiplier.Value);

            int minKinds = ServerConfig.GetInt("tfKinds", TreasureFloorConfig.MinDropKinds.Value);

            var state = new State
            {
                Table = table,
                DropChance = table.m_dropChance,
                DropMin = table.m_dropMin,
                DropMax = table.m_dropMax,
                StackMin = new int[table.m_drops.Count],
                StackMax = new int[table.m_drops.Count],
                Weight = new float[table.m_drops.Count],
            };

            bool touched = false;

            if (minChance > 0f && table.m_dropChance < minChance)
            {
                table.m_dropChance = minChance;
                touched = true;
            }

            // 🔴 種類数の下限。`oneOfEach` の表では「何種類出るか」が当たり外れを決める。
            // 用意されている種類数は超えさせない（超えると抽選が詰まる）。
            if (minKinds > 0 && table.m_dropMin < minKinds)
            {
                table.m_dropMin = Mathf.Min(minKinds, table.m_drops.Count);
                if (table.m_dropMax < table.m_dropMin)
                    table.m_dropMax = table.m_dropMin;
                touched = true;
            }

            for (int i = 0; i < table.m_drops.Count; i++)
            {
                DropTable.DropData d = table.m_drops[i];
                state.StackMin[i] = d.m_stackMin;
                state.StackMax[i] = d.m_stackMax;
                state.Weight[i] = d.m_weight;

                if (d.m_item == null)
                    continue;

                // 🔴 `TargetItems`（目玉の下限）に無いアイテムでも、
                // `47_ItemAmounts` の指定があれば効かせる。だからここで continue しない。
                int floor;
                if (!targets.TryGetValue(CleanName(d.m_item.name), out floor))
                    floor = 0;

                bool changed = false;

                // 🔴 場所つきの量の上書き（47_ItemAmounts）を先に当てる。
                // 「沈んだ墓の塊の鉄だけ2倍」のような指定はここで効く。
                ItemAmounts.Rule rule = ItemAmounts.Find(scopeName, d.m_item.name);
                if (rule != null)
                {
                    int mn = d.m_stackMin, mx = d.m_stackMax;
                    ItemAmounts.Apply(rule, ref mn, ref mx);
                    if (mn != d.m_stackMin || mx != d.m_stackMax)
                    {
                        d.m_stackMin = mn;
                        d.m_stackMax = mx;
                        changed = true;
                    }
                }

                if (d.m_stackMin < floor)
                {
                    d.m_stackMin = floor;
                    // 上限が下限を下回ったままだと Random.Range が意図せず潰れるので、一緒に押し上げる。
                    if (d.m_stackMax < d.m_stackMin)
                        d.m_stackMax = d.m_stackMin;
                    changed = true;
                }

                if (weightMult > 1f)
                {
                    d.m_weight = d.m_weight * weightMult;
                    changed = true;
                }

                if (changed)
                {
                    // 🔴 `DropTable.DropData` は **struct（値型）**（Cecil で IsValueType=True を確認）。
                    // List から取り出した時点でコピーなので、**書き戻さないと何も変わらない**。
                    table.m_drops[i] = d;
                    touched = true;
                }
            }

            return touched ? state : null;
        }

        /// <summary>Raise で触った分を元に戻す。DropData は値型なので、ここでも書き戻しが要る。</summary>
        public static void Restore(State state)
        {
            if (state == null || state.Table == null || state.Table.m_drops == null)
                return;

            state.Table.m_dropChance = state.DropChance;
            state.Table.m_dropMin = state.DropMin;
            state.Table.m_dropMax = state.DropMax;

            int count = Mathf.Min(state.Table.m_drops.Count, state.StackMin.Length);
            for (int i = 0; i < count; i++)
            {
                DropTable.DropData d = state.Table.m_drops[i];
                d.m_stackMin = state.StackMin[i];
                d.m_stackMax = state.StackMax[i];
                d.m_weight = state.Weight[i];
                state.Table.m_drops[i] = d;
            }
        }

        private static string CleanName(string n)
        {
            if (string.IsNullOrEmpty(n))
                return string.Empty;
            int idx = n.IndexOf("(Clone)", StringComparison.Ordinal);
            return idx >= 0 ? n.Substring(0, idx) : n;
        }
    }

    /// <summary>宝箱の初回生成。`m_defaultItems` を読むのはここだけ（実測）。</summary>
    [HarmonyPatch(typeof(Container), "AddDefaultItems")]
    public static class Container_AddDefaultItems_Floor
    {
        private static void Prefix(Container __instance, out TreasureFloor.State __state)
        {
            __state = null;

            if (!TreasureFloor.Enabled || __instance == null)
                return;
            if (TreasureFloorConfig.ApplyToChests == null || !TreasureFloorConfig.ApplyToChests.Value)
                return;

            __state = TreasureFloor.Raise(__instance.m_defaultItems, __instance.gameObject.name);
            if (__state != null)
                FirstN.Log("42", 5, $"[Everheim] 42_TreasureFloor: 宝箱 {__instance.gameObject.name} の抽選を底上げした");
        }

        private static Exception Finalizer(TreasureFloor.State __state, Exception __exception)
        {
            TreasureFloor.Restore(__state);
            return __exception;
        }
    }

    /// <summary>
    /// 鉱脈（`MineRock`・5 でない方）を叩いた瞬間。
    /// 🔴 `MineRock::m_dropItems` を読むのは **`RPC_Hit` だけ**（実測）。
    /// 沈んだ墓の粘液塊など、5 系でない鉱脈はこちらを通る。
    /// </summary>
    [HarmonyPatch(typeof(MineRock), "RPC_Hit")]
    public static class MineRock_RPC_Hit_Floor
    {
        private static void Prefix(MineRock __instance, out TreasureFloor.State __state)
        {
            __state = null;

            if (!TreasureFloor.Enabled || __instance == null)
                return;
            if (TreasureFloorConfig.ApplyToMineRocks == null || !TreasureFloorConfig.ApplyToMineRocks.Value)
                return;

            __state = TreasureFloor.RaiseForMineRock(__instance.m_dropItems, LivePrefabName.Of(__instance));
        }

        private static Exception Finalizer(TreasureFloor.State __state, Exception __exception)
        {
            TreasureFloor.Restore(__state);
            return __exception;
        }
    }

    /// <summary>鉱脈・粘液塊を壊した瞬間。`m_dropItems` を読むのはここだけ（実測）。</summary>
    [HarmonyPatch(typeof(MineRock5), "DamageArea")]
    public static class MineRock5_DamageArea_Floor
    {
        private static void Prefix(MineRock5 __instance, out TreasureFloor.State __state)
        {
            __state = null;

            if (!TreasureFloor.Enabled || __instance == null)
                return;
            if (TreasureFloorConfig.ApplyToMineRocks == null || !TreasureFloorConfig.ApplyToMineRocks.Value)
                return;

            // 2026-11-22 総点検: MineRock5 は起きるときに名前を「___MineRock5 m_meshFilter」へ変えるので、gameObject.name では
            // 泥山（mudpile_frac・mudpile2_frac）・巨人の脳（giant_brain_frac）の決めた量（47_ItemAmounts）に当たらなかった。元の prefab の名前で引く
            __state = TreasureFloor.RaiseForMineRock(__instance.m_dropItems, LivePrefabName.Of(__instance));
        }

        private static Exception Finalizer(TreasureFloor.State __state, Exception __exception)
        {
            TreasureFloor.Restore(__state);
            return __exception;
        }
    }
}
