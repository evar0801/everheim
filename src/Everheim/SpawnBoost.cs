using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 341_SpawnBoost — 灰色熊（Monstrum の GrizzlyBear_TW）が山で湧くようにする（2026-11-27）。
    ///
    /// 作者の言葉:「task1.灰色熊がわくようにしたい。」
    ///
    /// ── 調べたこと（Monstrum と assembly_valheim 1.0 を逆コンパイルして確かめた・2026-11-27）──
    ///   ・Monstrum は灰色熊を山（Biome 4）に2本の湧きで足している。どちらも 900 秒（15 分）ごとに1回の抽選で、確率は 15%（星なし）と 19%（星あり）、
    ///     同時に1頭まで。高さは水面（30m）から 75〜1000m（Monstrum の cfg の Required altitude）。子熊（GrizzlyBearCub_TW）は湧きを持たない。
    ///   ・Monstrum の cfg で変えられるのは「湧くか（Spawn）」と「高さ（Required altitude）」だけ。Spawn = Custom は高さの欄を見せるだけで、
    ///     確率と間隔は CreatureManager の Spawner の定数。区画が読み込まれるたび（SpawnSystem.Awake の AddToSpawnSystem）と、
    ///     設定が変わるたび（updateAllSpawnConfigs）に SpawnData へ書き直される。
    ///   ・湧きの抽選（SpawnSystem.UpdateSpawnList）は区画の持ち主の端末で、その区画に人がいるときだけ回る（m_localPlayer が要る＝専用サーバーでは回らない）。
    ///     区画ごとに「前の抽選から間隔が過ぎたら1回」引き、当たったら、周りの区画に同じ生き物がいない（ZDO で数える・なついた熊も数える）ことと、
    ///     人から 40〜80m 先に高さと傾きの合う場所があることを見て湧かせる。
    /// ── ここでやること ──
    ///   一覧を回す間だけ、Names の生き物の確率を ChanceMult 倍（100% で止める）、間隔を IntervalSec 秒まで短く、最低の高さを MinAltitude まで下げ、
    ///   回し終えたら元へ戻す（Monstrum が書き直しても、抽選のたびに上から当てるので効き続ける）。下げる向きには変えない。
    ///   同時に何頭までか（1頭）と、山だけで湧くことは変えない。襲撃の一覧（e_）は触らない。
    ///   湧いたら1回につき1行、ログとサーバーへ知らせる（出した後に、本当に湧いているかを数えるため）。
    /// </summary>
    internal static class SpawnBoostConfig
    {
        public const string Section = "341_SpawnBoost";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Names;
        public static ConfigEntry<float> ChanceMult;
        public static ConfigEntry<int> IntervalSec;
        public static ConfigEntry<float> MinAltitude;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true,
                "true で、Names の生き物の湧きを上げる（確率・抽選の間隔・最低の高さ）。作者「灰色熊がわくようにしたい」。");
            Names = c.Bind(Section, "Names", "GrizzlyBear_TW",
                "湧きを上げる生き物（prefab の名前・カンマ区切り・完全一致）。既定は Monstrum の灰色熊。");
            ChanceMult = c.Bind(Section, "ChanceMult", 2f,
                new ConfigDescription("湧く確率の倍率（100% で止める・1 より小さくしても下げない）。灰色熊は 15% と 19% → 30% と 38%。",
                    new AcceptableValueRange<float>(1f, 10f)));
            IntervalSec = c.Bind(Section, "IntervalSec", 300,
                new ConfigDescription("抽選の間隔（秒）。元の方が短ければ元のまま。灰色熊は 900（15 分）→ 300（5 分）。",
                    new AcceptableValueRange<int>(30, 3600)));
            MinAltitude = c.Bind(Section, "MinAltitude", 50f,
                new ConfigDescription("湧ける最低の高さ（水面から m）。元の方が低ければ元のまま。灰色熊は 75 → 50（山の裾から湧ける。山は水面から約 50m より上）。",
                    new AcceptableValueRange<float>(-1000f, 1000f)));
            ServerConfig.Register("spbOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("spbNames", () => Names.Value);
            ServerConfig.Register("spbMult", () => ServerConfig.Num(ChanceMult.Value));
            ServerConfig.Register("spbInt", () => ServerConfig.Num(IntervalSec.Value));
            ServerConfig.Register("spbAlt", () => ServerConfig.Num(MinAltitude.Value));
        }
    }

    internal static class SpawnBoost
    {
        internal const string Tag = "[Everheim/湧き]";

        internal static bool On => SpawnBoostConfig.Enabled != null
            && ServerConfig.GetString("spbOn", SpawnBoostConfig.Enabled.Value ? "1" : "0") == "1";
        internal static float Mult => ServerConfig.GetFloat("spbMult", SpawnBoostConfig.ChanceMult.Value);
        internal static int Interval => ServerConfig.GetInt("spbInt", SpawnBoostConfig.IntervalSec.Value);
        internal static float MinAlt => ServerConfig.GetFloat("spbAlt", SpawnBoostConfig.MinAltitude.Value);

        private static string _namesRaw;
        private static HashSet<string> _names = new HashSet<string>(StringComparer.Ordinal);

        internal static HashSet<string> NameSet()
        {
            string raw = SpawnBoostConfig.Names == null ? "" : (ServerConfig.GetString("spbNames", SpawnBoostConfig.Names.Value) ?? "");
            if (raw != _namesRaw) { _names = ParseNames(raw); _namesRaw = raw; }
            return _names;
        }

        internal static HashSet<string> ParseNames(string raw)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (string s in (raw ?? "").Split(','))
            {
                string t = s.Trim();
                if (t.Length > 0) set.Add(t);
            }
            return set;
        }

        /// <summary>1本の湧きの値を上げる（下げる向きには変えない）。確率は倍にして 100 で止め、間隔は短い方、最低の高さは低い方。</summary>
        internal static void Boost(float chance, float interval, float minAlt, float mult, int intervalSec, float minAltCfg,
            out float newChance, out float newInterval, out float newMinAlt)
        {
            newChance = Math.Max(chance, Math.Min(100f, chance * Math.Max(1f, mult)));
            newInterval = intervalSec > 0 ? Math.Min(interval, intervalSec) : interval;
            newMinAlt = Math.Min(minAlt, minAltCfg);
        }

        internal struct Saved
        {
            public SpawnSystem.SpawnData sd;
            public float chance, interval, minAlt;
        }

        /// <summary>一覧のうち名前の合う湧きを上げ、元の値を saved に積む（戻すのは Restore）。同じ湧きは1回だけ上げる。上げた本数を返す。</summary>
        internal static int BoostList(List<SpawnSystem.SpawnData> spawners, HashSet<string> names, float mult, int intervalSec, float minAltCfg, List<Saved> saved)
        {
            if (spawners == null || names == null || names.Count == 0 || saved == null) return 0;
            int n = 0;
            foreach (SpawnSystem.SpawnData sd in spawners)
            {
                if (sd == null || sd.m_prefab == null || !names.Contains(sd.m_prefab.name)) continue;
                bool already = false;
                foreach (Saved s in saved) if (ReferenceEquals(s.sd, sd)) { already = true; break; }
                if (already) continue;
                saved.Add(new Saved { sd = sd, chance = sd.m_spawnChance, interval = sd.m_spawnInterval, minAlt = sd.m_minAltitude });
                Boost(sd.m_spawnChance, sd.m_spawnInterval, sd.m_minAltitude, mult, intervalSec, minAltCfg, out float c, out float i, out float a);
                sd.m_spawnChance = c;
                sd.m_spawnInterval = i;
                sd.m_minAltitude = a;
                n++;
            }
            return n;
        }

        /// <summary>
        /// 同じ抽選の中で Names の生き物が1頭湧いたら、積んである同じ名前の湧きの確率を 0 にする（戻すのは Restore）。
        /// バニラは周りの数（m_tempNearZDOs）を一覧の頭で1回だけ数えるので、Monstrum の2本の湧きが同じ抽選で2頭出せる（上げると約11%）。それを1頭に揃える。
        /// </summary>
        internal static int MuteSameName(List<Saved> saved, string name)
        {
            if (saved == null || string.IsNullOrEmpty(name)) return 0;
            int n = 0;
            foreach (Saved s in saved)
            {
                if (s.sd == null || s.sd.m_prefab == null || s.sd.m_prefab.name != name) continue;
                s.sd.m_spawnChance = 0f;
                n++;
            }
            return n;
        }

        /// <summary>積んだ逆順に元の値へ戻し、積んだものを空にする。</summary>
        internal static void Restore(List<Saved> saved)
        {
            if (saved == null) return;
            for (int k = saved.Count - 1; k >= 0; k--)
            {
                Saved s = saved[k];
                if (s.sd == null) continue;
                s.sd.m_spawnChance = s.chance;
                s.sd.m_spawnInterval = s.interval;
                s.sd.m_minAltitude = s.minAlt;
            }
            saved.Clear();
        }
    }

    /// <summary>
    /// 湧きの一覧を回す間だけ、Names の生き物の湧きを上げる。回し終えたら戻す。
    /// 同じ関数に EarlySafety も「上げて戻す」を差し込んでいるので、入れ子の順を固定する（上げるのは最後・戻すのは最初）。
    /// 順が逆だと、同じ湧きを両方が触ったとき、後に戻す側が相手の上げた値を元の値として書き戻し、抽選のたびに積み上がる。
    /// </summary>
    [HarmonyPatch(typeof(SpawnSystem), "UpdateSpawnList")]
    public static class SpawnBoost_UpdateSpawnList
    {
        [ThreadStatic] private static List<SpawnBoost.Saved> _saved;
        [ThreadStatic] internal static bool Boosting;

        internal static int MuteSameName(string name) => SpawnBoost.MuteSameName(_saved, name);

        [HarmonyPriority(Priority.Last)]
        private static void Prefix(List<SpawnSystem.SpawnData> spawners, bool eventSpawners)
        {
            if (_saved == null) _saved = new List<SpawnBoost.Saved>();
            SpawnBoost.Restore(_saved);
            Boosting = false;
            if (eventSpawners || spawners == null || !SpawnBoost.On) return;
            try
            {
                float mult = SpawnBoost.Mult;
                int itv = SpawnBoost.Interval;
                float alt = SpawnBoost.MinAlt;
                HashSet<string> names = SpawnBoost.NameSet();
                if (SpawnBoost.BoostList(spawners, names, mult, itv, alt, _saved) == 0) return;
                Boosting = true;
                FirstN.Log("spb_on", 1, SpawnBoost.Tag + $" {string.Join(",", names)} の湧きを上げた（確率 ×{ServerConfig.Num(mult)}・抽選 {itv} 秒ごと・高さ 水面から {ServerConfig.Num(alt)}m から）");
            }
            catch (Exception e)
            {
                SpawnBoost.Restore(_saved);
                Boosting = false;
                FirstN.Log("spb_err", 3, SpawnBoost.Tag + " 湧きを上げる途中で落ちた（元のまま）: " + e.Message);
            }
        }

        [HarmonyPriority(Priority.First)]
        private static Exception Finalizer(Exception __exception)
        {
            SpawnBoost.Restore(_saved);
            Boosting = false;
            return __exception;
        }
    }

    /// <summary>上げた生き物が湧いたら、同じ抽選の残りの同じ名前の湧きを止め、ログとサーバーへ1行知らせる（知らせは1回の起動で30回まで）。</summary>
    [HarmonyPatch(typeof(SpawnSystem), "Spawn")]
    public static class SpawnBoost_Spawn
    {
        private const int Max = 30;
        private static int _noted;

        private static void Postfix(SpawnSystem.SpawnData critter, Vector3 spawnPoint, bool eventSpawner)
        {
            // m_nospawn（湧かせない印）の間は、バニラの Spawn は何も作らずに戻る
            if (eventSpawner || SpawnSystem.m_nospawn || !SpawnBoost_UpdateSpawnList.Boosting || critter == null || critter.m_prefab == null) return;
            try
            {
                string name = critter.m_prefab.name;
                if (!SpawnBoost.NameSet().Contains(name)) return;
                SpawnBoost_UpdateSpawnList.MuteSameName(name);
                if (_noted >= Max) return;
                _noted++;
                string line = SpawnBoost.Tag + $" {name} が湧いた ({spawnPoint.x:0},{spawnPoint.z:0}) 高さ 水面から {spawnPoint.y - 30f:0}m・確率 {critter.m_spawnChance:0.#}%・抽選 {critter.m_spawnInterval:0} 秒ごと（{_noted}/{Max}）";
                Plugin.Log.LogInfo(line);
                ClientErrors.Note(line);
            }
            catch (Exception) { }
        }
    }
}
