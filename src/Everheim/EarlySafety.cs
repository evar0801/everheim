using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 340_EarlySafety — エイクシュルを倒すまでは、その人の周りに敵対 mob を湧かせない（2026-11-24）。
    ///
    /// 作者の言葉:「最初のプレイヤーの付近にいる敵のグレイリング以外のmobの出現率を大きく下げてほしい。正直うっとうしい。」
    ///   「序盤の敵をシカやイノシシ、キツネに回したい。」「敵対mobはエイクシュルを倒してからでも十分成り立つ。ていうかエイクシュル倒してからにしよう。」
    ///   「序盤で星が出すぎている。星2の蠅取り2体や星1の海賊(草原)の弓は120ダメージぐらい入って正直勝てなくてつまらない」
    ///
    /// 決め方は「一番進んだ人」ではなく「その人」（同じ日の -setkey playerevents と同じ考え方）。
    ///
    /// 仕組み（逆コンパイルで確かめた・2026-11-24）:
    ///   ・ボスが倒れると、近くにいた全員の端末で `Player.m_addUniqueKeyQueue` に m_defeatSetGlobalKey（エイクシュルは defeated_eikthyr）が積まれ、
    ///     その人の個人の印（Player.m_uniques・キャラのセーブに残る）になる。新しいキャラはワールドの印があっても個人の印は無い。
    ///   ・個人の印は本人の端末にしか無い（サーバーへは襲撃用の possibleEvents しか送られない）。
    ///     湧きを決める SpawnSystem.UpdateSpawning は区画の持ち主の端末で走る（m_localPlayer が要る＝専用サーバーでは走らない）ので、
    ///     他の人の印は見えない → 本人の端末が自分の Player の ZDO に `everheim_early`（1=まだ・2=倒した）を書き、全員の端末が読む。
    ///   ・湧きの場所は FindBaseSpawnPoint が近くの誰か1人を選んでその 40〜80m 先に決める。そこの後で、
    ///     選ばれた人か、湧く場所の ProtectRadius 以内にいる人が「まだ」なら、許していない敵は湧かせない（false を返す＝その回は湧かない）。
    ///   ・湧き場（SpawnArea＝巣）と場所の湧き（CreatureSpawner）も、ProtectRadius 以内に「まだ」の人がいれば止める。ダンジョンの中（高さ 4000m より上）は止めない。
    ///   ・同じ区画に「まだ」の人がいる間は、動物（AnimalsVeg）の湧く確率と同時の数を上げる（敵の代わりに動物が出る）。
    ///   ・星は「まだ」の人の近くで湧いた敵だけ、EarlyStarTable で振る（CreatureLevels.RollLevel から呼ぶ）。
    /// 襲撃（eventSpawners）は触らない（-setkey playerevents が人ごとに決める）。
    /// </summary>
    internal static class EarlySafetyConfig
    {
        public const string Section = "340_EarlySafety";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> RequiredKey;
        public static ConfigEntry<float> ProtectRadius;
        public static ConfigEntry<string> AllowedFactions;
        public static ConfigEntry<string> AllowedNames;
        public static ConfigEntry<string> AnimalNames;
        public static ConfigEntry<float> HostileSpawnPercent;
        public static ConfigEntry<float> AnimalChanceMult;
        public static ConfigEntry<int> AnimalMaxAdd;
        public static ConfigEntry<bool> BlockLocalSpawners;
        public static ConfigEntry<string> EarlyStarTable;
        public static ConfigEntry<bool> SelfTest;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true,
                "true で、エイクシュルを倒していない人の周りに、許していない敵対 mob を湧かせない（その人ごとに決める）。");
            RequiredKey = c.Bind(Section, "RequiredKey", "defeated_eikthyr",
                "この個人の印（Player の unique key）を持つ人は守らない。バニラはボスが倒れたとき近くにいた全員に付ける。");
            ProtectRadius = c.Bind(Section, "ProtectRadius", 80f,
                new ConfigDescription("湧く場所からこの距離（m）以内に「まだ」の人がいれば止める。バニラの湧きは人から 40〜80m 先。",
                    new AcceptableValueRange<float>(0f, 300f)));
            AllowedFactions = c.Bind(Section, "AllowedFactions", "AnimalsVeg,Players,PlayerSpawned,TrainingDummy",
                "止めない陣営（Character.Faction の名前・カンマ区切り）。味方・召喚・案山子と、AnimalsVeg（ウサギなど）。" +
                "🔴 シカ・イノシシ・キツネ・羊はこの構成では ForestMonsters なので、陣営ではなく AnimalNames で残す（2026-11-24 に複製で確かめた）。");
            AnimalNames = c.Bind(Section, "AnimalNames", "Deer,Boar,Boar_piggy,Hare,Chicken,Hen,Fox_TW,FoxCub_TW,Sheep_TW,Lamb_TW",
                "動物として扱う生き物（prefab の名前・カンマ区切り）。止めず、「まだ」の人がいる区画では湧きを増やす。AnimalAI を持つ物（逃げる動物）も動物に数える。" +
                "作者「序盤の敵をシカやイノシシ、キツネに回したい」。");
            AllowedNames = c.Bind(Section, "AllowedNames", "Greyling,Neck",
                "陣営に関係なく止めない生き物（prefab の名前・カンマ区切り）。作者「グレイリング以外」。ネックは森の獣として残す。");
            HostileSpawnPercent = c.Bind(Section, "HostileSpawnPercent", 0f,
                new ConfigDescription("止める対象の敵が、それでも湧く確率（%）。0 で湧かない。",
                    new AcceptableValueRange<float>(0f, 100f)));
            AnimalChanceMult = c.Bind(Section, "AnimalChanceMult", 2f,
                new ConfigDescription("同じ区画に「まだ」の人がいる間、動物（AnimalsVeg）の湧く確率の倍率。1 で変えない。",
                    new AcceptableValueRange<float>(1f, 10f)));
            AnimalMaxAdd = c.Bind(Section, "AnimalMaxAdd", 1,
                new ConfigDescription("同じく、動物の同時に居られる数に足す数。",
                    new AcceptableValueRange<int>(0, 10)));
            BlockLocalSpawners = c.Bind(Section, "BlockLocalSpawners", true,
                "true で、巣（SpawnArea）と場所の湧き（CreatureSpawner）も、近くに「まだ」の人がいれば止める（ダンジョンの中は止めない）。");
            EarlyStarTable = c.Bind(Section, "EarlyStarTable", "5,1,0,0,0",
                "「まだ」の人の近くで湧いた生き物の星の確率（%・星1,星2,星3,星4,星5）。ふだんの表（40_CreatureLevels）の代わりに使う。");
            SelfTest = c.Bind(Section, "EarlySafetySelfTest", false,
                "🔴 検証用。起動の後、草原と黒い森の湧きの一覧を「止める／止めない」に分けてログへ出す。");

            ServerConfig.Register("esOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("esKey", () => RequiredKey.Value);
            ServerConfig.Register("esRad", () => ServerConfig.Num(ProtectRadius.Value));
            ServerConfig.Register("esFac", () => AllowedFactions.Value);
            ServerConfig.Register("esNames", () => AllowedNames.Value);
            ServerConfig.Register("esAnimals", () => AnimalNames.Value);
            ServerConfig.Register("esHostile", () => ServerConfig.Num(HostileSpawnPercent.Value));
            ServerConfig.Register("esAniMult", () => ServerConfig.Num(AnimalChanceMult.Value));
            ServerConfig.Register("esAniAdd", () => ServerConfig.Num(AnimalMaxAdd.Value));
            ServerConfig.Register("esLocal", () => BlockLocalSpawners.Value ? "1" : "0");
            ServerConfig.Register("esStars", () => EarlyStarTable.Value);
        }
    }

    internal static class EarlySafety
    {
        private const string Tag = "[Everheim/序盤]";
        /// <summary>プレイヤーの ZDO に載せる印。0＝分からない（古い dll）・1＝まだ・2＝倒した。</summary>
        internal static readonly int ZdoKey = "everheim_early".GetStableHashCode();

        internal static bool On => EarlySafetyConfig.Enabled != null
            && ServerConfig.GetString("esOn", EarlySafetyConfig.Enabled.Value ? "1" : "0") == "1";
        private static string Key => ServerConfig.GetString("esKey", EarlySafetyConfig.RequiredKey.Value);
        private static float Radius => ServerConfig.GetFloat("esRad", EarlySafetyConfig.ProtectRadius.Value);
        private static float HostilePct => ServerConfig.GetFloat("esHostile", EarlySafetyConfig.HostileSpawnPercent.Value);
        internal static float AnimalMult => ServerConfig.GetFloat("esAniMult", EarlySafetyConfig.AnimalChanceMult.Value);
        internal static int AnimalAdd => ServerConfig.GetInt("esAniAdd", EarlySafetyConfig.AnimalMaxAdd.Value);
        internal static bool LocalOn => ServerConfig.GetString("esLocal", EarlySafetyConfig.BlockLocalSpawners.Value ? "1" : "0") == "1";

        // ── 誰が「まだ」か ──

        /// <summary>この人がまだエイクシュルを倒していないか。自分は印を直接見る。他の人はその人の端末が ZDO に書いた値を読む。</summary>
        internal static bool IsEarly(Player p)
        {
            if (p == null) return false;
            if (p == Player.m_localPlayer) return !p.HaveUniqueKey(Key);
            ZNetView nv = p.GetComponent<ZNetView>();
            ZDO zdo = nv != null && nv.IsValid() ? nv.GetZDO() : null;
            return zdo != null && zdo.GetInt(ZdoKey, 0) == 1;
        }

        /// <summary>pos から ProtectRadius 以内に「まだ」の人がいるか（ダンジョンの中は守らない）。</summary>
        internal static bool NearEarly(Vector3 pos)
        {
            if (!On || pos.y > 4000f) return false;
            float r = Radius;
            float r2 = r * r;
            foreach (Player p in Player.GetAllPlayers())
            {
                if (p == null || p.IsDead()) continue;
                Vector3 d = p.transform.position - pos;
                d.y = 0f;
                if (d.sqrMagnitude <= r2 && IsEarly(p)) return true;
            }
            return false;
        }

        // ── 何を止めるか ──

        private static string _facSrc, _namesSrc, _aniSrc;
        private static HashSet<string> _facs = new HashSet<string>(), _names = new HashSet<string>(), _animals = new HashSet<string>();
        private static readonly Dictionary<string, bool> _animalCache = new Dictionary<string, bool>();
        private static readonly Dictionary<string, bool> _hostileCache = new Dictionary<string, bool>();

        private static void Refresh()
        {
            string f = ServerConfig.GetString("esFac", EarlySafetyConfig.AllowedFactions.Value) ?? "";
            string n = ServerConfig.GetString("esNames", EarlySafetyConfig.AllowedNames.Value) ?? "";
            string an = ServerConfig.GetString("esAnimals", EarlySafetyConfig.AnimalNames.Value) ?? "";
            if (f == _facSrc && n == _namesSrc && an == _aniSrc) return;
            _facSrc = f; _namesSrc = n; _aniSrc = an;
            _animals = new HashSet<string>(an.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0), StringComparer.OrdinalIgnoreCase);
            _animalCache.Clear();
            _facs = new HashSet<string>(f.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0), StringComparer.OrdinalIgnoreCase);
            _names = new HashSet<string>(n.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0), StringComparer.OrdinalIgnoreCase);
            _hostileCache.Clear();
        }

        /// <summary>この prefab を「まだ」の人の近くで止めるか。Character を持たない物（魚・鳥）は止めない。</summary>
        internal static bool IsBlocked(GameObject prefab)
        {
            if (prefab == null) return false;
            Refresh();
            string name = prefab.name;
            if (_hostileCache.TryGetValue(name, out bool b)) return b;
            Character c = prefab.GetComponent<Character>();
            b = c != null && !c.IsBoss() && !_names.Contains(name) && !_facs.Contains(c.m_faction.ToString()) && !IsAnimal(prefab);
            _hostileCache[name] = b;
            return b;
        }

        /// <summary>動物か: AnimalNames に載っている・AnimalAI を持つ（逃げる動物）・陣営が AnimalsVeg。</summary>
        internal static bool IsAnimal(GameObject prefab)
        {
            if (prefab == null) return false;
            Refresh();
            string name = prefab.name;
            if (_animalCache.TryGetValue(name, out bool a)) return a;
            Character c = prefab.GetComponent<Character>();
            a = c != null && (_animals.Contains(name) || prefab.GetComponent<AnimalAI>() != null || c.m_faction == Character.Faction.AnimalsVeg);
            _animalCache[name] = a;
            return a;
        }

        /// <summary>湧きの判定の芯: 近くに「まだ」の人がいて、許していない敵なら止める（HostileSpawnPercent の確率で通す）。</summary>
        internal static bool ShouldBlock(GameObject prefab, bool earlyNear)
        {
            return earlyNear && IsBlocked(prefab) && !RollThrough();
        }

        /// <summary>止める対象でも HostileSpawnPercent の確率で通す。</summary>
        internal static bool RollThrough()
        {
            float p = HostilePct;
            return p > 0f && UnityEngine.Random.Range(0f, 100f) < p;
        }

        // ── 数える（ログ用） ──
        internal static int Blocked, BlockedLocal, AnimalBoosts;
        private static int _sumBlocked, _sumLocal, _sumAni;
        private static float _sumNext, _sumLastLog = -9999f;

        /// <summary>
        /// 30秒ごとの集計（何度でも出る）。止めた行（FirstN）は最初の数回で出なくなり、印の行は変わったときだけなので、
        /// ゲームを残したまま回す E2E や長く遊んだ後のログでは見えなくなる（2026-11-24 の E2E で、前の場面で出し切って FAIL 4）。
        /// この30秒で増えた数があるとき、または5分たったときに1行出す。
        /// </summary>
        internal static void Summary(Player me, int mark)
        {
            if (Time.time < _sumNext) return;
            _sumNext = Time.time + 30f;
            int db = Blocked - _sumBlocked, dl = BlockedLocal - _sumLocal, da = AnimalBoosts - _sumAni;
            if (db == 0 && dl == 0 && da == 0 && Time.time - _sumLastLog < 300f) return;
            _sumBlocked = Blocked; _sumLocal = BlockedLocal; _sumAni = AnimalBoosts; _sumLastLog = Time.time;
            Plugin.Log.LogInfo($"{Tag} 集計: 印={(mark == 1 ? "エイクシュル前" : mark == 2 ? "倒した" : "切")} この30秒 止めた湧き={db} 止めた巣と場所={dl} 動物を増やした回={da}"
                + (db + dl > 0 ? " 止めた(新)" : "") + (da > 0 ? " 動物(新)" : "")
                + $"（累計 {Blocked}・{BlockedLocal}・{AnimalBoosts}）");
        }
        internal static void Count(string where, string prefab, Vector3 pos)
        {
            if (where == "local") BlockedLocal++; else Blocked++;
            FirstN.Log("es_block_" + where, 20,
                $"{Tag} 止めた（{where}）: {prefab} @ ({pos.x:F0},{pos.z:F0}) 近くにエイクシュル前の人がいる（累計 湧き {Blocked}・巣と場所 {BlockedLocal}）");
        }

        // ── 星 ──
        private static string _starSrc;
        private static float[] _stars;
        internal static float[] StarChances()
        {
            string raw = ServerConfig.GetString("esStars", EarlySafetyConfig.EarlyStarTable.Value) ?? "";
            if (raw == _starSrc && _stars != null) return _stars;
            var list = new List<float>();
            foreach (string s in raw.Split(','))
                if (float.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) list.Add(v);
            _starSrc = raw;
            _stars = list.Count > 0 ? list.ToArray() : new float[] { 5f, 1f };
            return _stars;
        }

        /// <summary>
        /// 検証用: 草原と黒い森の湧きの一覧を、バニラの UpdateSpawnList と同じ順の抽選（確率→同時の数の上限→場所の判定）に
        /// 「エイクシュル前の人（動物を増やし、敵を止める）」と「倒した人（ふつう）」の2通りで 1000 回ずつ通し、湧いた数を比べる。
        /// 専用サーバーはプレイヤーがいないと湧きが回らない（UpdateSpawning は m_localPlayer が要る）ので、判定の関数（ShouldBlock・IsAnimal と同じ倍率）を直に回す。
        /// 場所の判定・昼夜・区画の上限の数え方は省き、湧く回数そのものを比べる。
        /// </summary>
        internal static void SimulateSpawns()
        {
            var rows = new List<SpawnSystem.SpawnData>();
            var seen = new HashSet<string>();
            foreach (List<SpawnSystem.SpawnData> list in AllSpawnLists())
                foreach (SpawnSystem.SpawnData sd in list)
                {
                    if (sd == null || sd.m_prefab == null || !sd.m_enabled) continue;
                    if ((sd.m_biome & (Heightmap.Biome.Meadows | Heightmap.Biome.BlackForest)) == 0) continue;
                    if (seen.Add(sd.m_prefab.name + "|" + sd.m_name + "|" + sd.m_spawnChance)) rows.Add(sd);
                }
            foreach (bool early in new[] { false, true })
            {
                var byName = new SortedDictionary<string, int>();
                int hostile = 0, animal = 0, greyling = 0, other = 0;
                float mult = AnimalMult; int add = AnimalAdd;
                for (int round = 0; round < 1000; round++)
                    foreach (SpawnSystem.SpawnData sd in rows)
                    {
                        bool ani = IsAnimal(sd.m_prefab);
                        float chance = early && ani ? Mathf.Min(100f, sd.m_spawnChance * Mathf.Max(1f, mult)) : sd.m_spawnChance;
                        if (UnityEngine.Random.Range(0f, 100f) > chance) continue;
                        if (ShouldBlock(sd.m_prefab, early)) continue;
                        int group = Mathf.Max(1, (sd.m_groupSizeMin + sd.m_groupSizeMax) / 2);
                        if (early && ani && sd.m_maxSpawned > 0) group = Mathf.Min(group + add, sd.m_maxSpawned + add);
                        string n = sd.m_prefab.name;
                        byName[n] = (byName.TryGetValue(n, out int v) ? v : 0) + group;
                        if (ani) animal += group;
                        else if (n.StartsWith("Greyling")) greyling += group;
                        else if (IsBlocked(sd.m_prefab)) hostile += group;
                        else other += group;
                    }
                Plugin.Log.LogInfo($"{Tag} SELFTEST sim {(early ? "エイクシュル前" : "倒した人")} 草原と黒い森 rows={rows.Count} 敵対={hostile} グレイリング={greyling} 動物={animal} ほか={other} 内訳: "
                    + string.Join(", ", byName.Select(kv => kv.Key + "=" + kv.Value)));
            }

            // 星: ふだんの表（40_CreatureLevels の1行目）と序盤の表を 10000 回ずつ
            string normal = ServerConfig.GetString("lvlTable", CreatureLevelsConfig.StarChanceTable.Value).Split('|')[0];
            foreach (var t in new[] { ("ふだん", normal.Split(',').Select(x => float.TryParse(x.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : 0f).ToArray()), ("序盤", StarChances()) })
            {
                int[] hist = new int[6];
                for (int i = 0; i < 10000; i++)
                {
                    float roll = UnityEngine.Random.Range(0f, 100f), acc = 0f; int s = 0;
                    for (int k = 1; k <= t.Item2.Length && k <= 5; k++) { acc += t.Item2[k - 1]; if (roll < acc) { s = k; break; } }
                    hist[s]++;
                }
                Plugin.Log.LogInfo($"{Tag} SELFTEST stars {t.Item1} 星0={hist[0]} 星1={hist[1]} 星2={hist[2]} 星3以上={hist[3] + hist[4] + hist[5]} (/10000)");
            }
        }

        /// <summary>検証用: 湧きの一覧を全部集める（prefab・場面の SpawnSystemList と、mod が静的に持つ SpawnSystemList / List&lt;SpawnData&gt;）。</summary>
        internal static List<List<SpawnSystem.SpawnData>> AllSpawnLists()
        {
            var res = new List<List<SpawnSystem.SpawnData>>();
            var seenLists = new HashSet<object>();
            foreach (SpawnSystemList l in Resources.FindObjectsOfTypeAll<SpawnSystemList>())
                if (l != null && l.m_spawners != null && seenLists.Add(l.m_spawners)) res.Add(l.m_spawners);
            int fromMods = 0;
            foreach (System.Reflection.Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = asm.GetTypes(); } catch (System.Reflection.ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); } catch { continue; }
                foreach (Type t in types)
                {
                    if (t.ContainsGenericParameters) continue;
                    System.Reflection.FieldInfo[] fs;
                    try { fs = t.GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic); } catch { continue; }
                    foreach (var f in fs)
                    {
                        try
                        {
                            object v = null;
                            if (f.FieldType == typeof(SpawnSystemList)) { var l = f.GetValue(null) as SpawnSystemList; v = l != null ? l.m_spawners : null; }
                            else if (f.FieldType == typeof(List<SpawnSystem.SpawnData>)) v = f.GetValue(null);
                            if (v is List<SpawnSystem.SpawnData> list && seenLists.Add(list)) { res.Add(list); fromMods++; }
                        }
                        catch { }
                    }
                }
            }
            Plugin.Log.LogInfo($"[Everheim/序盤] SELFTEST 湧きの一覧 {res.Count} 本（mod の静的な一覧 {fromMods} 本）");
            return res;
        }

        // ── 検証用: 草原と黒い森の湧きの一覧を分けて出す ──
        internal static void RunSelfTest()
        {
            try
            {
                var seen = new HashSet<string>();
                int blocked = 0, allowed = 0, animals = 0;
                foreach (List<SpawnSystem.SpawnData> list in AllSpawnLists())
                {
                    foreach (SpawnSystem.SpawnData sd in list)
                    {
                        if (sd == null || sd.m_prefab == null || !sd.m_enabled) continue;
                        if ((sd.m_biome & (Heightmap.Biome.Meadows | Heightmap.Biome.BlackForest)) == 0) continue;
                        string id = sd.m_prefab.name + "|" + sd.m_biome;
                        if (!seen.Add(id)) continue;
                        Character c = sd.m_prefab.GetComponent<Character>();
                        bool bl = IsBlocked(sd.m_prefab);
                        if (bl) blocked++; else allowed++;
                        if (IsAnimal(sd.m_prefab)) animals++;
                        Plugin.Log.LogInfo($"{Tag} SELFTEST spawn {(bl ? "BLOCK" : "ALLOW")} {sd.m_prefab.name} biome={sd.m_biome} faction={(c != null ? c.m_faction.ToString() : "-")} chance={sd.m_spawnChance} max={sd.m_maxSpawned} night={(sd.m_spawnAtNight && !sd.m_spawnAtDay ? 1 : 0)}");
                    }
                }
                Plugin.Log.LogInfo($"{Tag} SELFTEST summary blocked={blocked} allowed={allowed} animals={animals}");
                SimulateSpawns();

                // mod の生き物は湧きの一覧を起動の後で足すことがあるので、ZNetScene の全生き物も陣営と判定で並べる
                if (ZNetScene.instance != null)
                {
                    var allow = new List<string>();
                    var block = new List<string>();
                    foreach (GameObject go in ZNetScene.instance.m_prefabs)
                    {
                        Character c = go != null ? go.GetComponent<Character>() : null;
                        if (c == null || c is Player) continue;
                        string row = go.name + "(" + c.m_faction + ")";
                        if (IsBlocked(go)) block.Add(row); else allow.Add(row);
                    }
                    Plugin.Log.LogInfo($"{Tag} SELFTEST prefabs ALLOW {allow.Count}: " + string.Join(", ", allow));
                    Plugin.Log.LogInfo($"{Tag} SELFTEST prefabs BLOCK {block.Count}: " + string.Join(", ", block));
                }

                Plugin.Log.LogInfo($"{Tag} SELFTEST_END");
            }
            catch (Exception e) { Plugin.Log.LogError($"{Tag} SELFTEST 落ちた: {e}"); }
        }
    }

    /// <summary>自分の印を自分の Player の ZDO へ書く（2秒ごと・変わったときだけ）。</summary>
    [HarmonyPatch(typeof(Player), "Update")]
    public static class EarlySafety_PublishMark
    {
        private static float _next;
        private static int _last = -1;

        private static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer || Time.time < _next) return;
            _next = Time.time + 2f;
            try
            {
                ZNetView nv = __instance.GetComponent<ZNetView>();
                if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
                int v = !EarlySafety.On ? 0 : (EarlySafety.IsEarly(__instance) ? 1 : 2);
                ZDO zdo = nv.GetZDO();
                EarlySafety.Summary(__instance, v);
                if (zdo.GetInt(EarlySafety.ZdoKey, -1) == v && v == _last) return;
                zdo.Set(EarlySafety.ZdoKey, v);
                if (v != _last)
                    Plugin.Log.LogInfo($"[Everheim/序盤] 自分の印: {(v == 1 ? "エイクシュル前（周りに敵対 mob を湧かせない）" : v == 2 ? "エイクシュルを倒した（ふつうに湧く）" : "切")}");
                _last = v;
            }
            catch (Exception e) { FirstN.Log("es_pub_err", 3, "[Everheim/序盤] 印を書く途中で落ちた: " + e.Message); }
        }
    }

    /// <summary>湧きの一覧を回す間だけ、襲撃かどうかを覚え、動物の湧きを増やす。</summary>
    [HarmonyPatch(typeof(SpawnSystem), "UpdateSpawnList")]
    public static class EarlySafety_UpdateSpawnList
    {
        [ThreadStatic] internal static bool EventList;
        private static readonly AccessTools.FieldRef<List<Player>> NearPlayers =
            AccessTools.StaticFieldRefAccess<List<Player>>(AccessTools.Field(typeof(SpawnSystem), "m_tempNearPlayers"));

        private struct Saved { public SpawnSystem.SpawnData sd; public float chance; public int max; }
        [ThreadStatic] private static List<Saved> _saved;

        private static void Prefix(List<SpawnSystem.SpawnData> spawners, bool eventSpawners)
        {
            EventList = eventSpawners;
            if (_saved == null) _saved = new List<Saved>();
            _saved.Clear();
            if (eventSpawners || !EarlySafety.On || spawners == null) return;
            try
            {
                bool early = false;
                foreach (Player p in NearPlayers())
                    if (EarlySafety.IsEarly(p)) { early = true; break; }
                if (!early) return;
                float mult = EarlySafety.AnimalMult;
                int add = EarlySafety.AnimalAdd;
                if (mult <= 1f && add <= 0) return;
                foreach (SpawnSystem.SpawnData sd in spawners)
                {
                    if (sd == null || !sd.m_enabled || !EarlySafety.IsAnimal(sd.m_prefab)) continue;
                    _saved.Add(new Saved { sd = sd, chance = sd.m_spawnChance, max = sd.m_maxSpawned });
                    sd.m_spawnChance = Mathf.Min(100f, sd.m_spawnChance * Mathf.Max(1f, mult));
                    if (sd.m_maxSpawned > 0) sd.m_maxSpawned += add;
                }
                if (_saved.Count > 0) EarlySafety.AnimalBoosts++;
                if (_saved.Count > 0)
                    FirstN.Log("es_animals", 3, $"[Everheim/序盤] エイクシュル前の人がいる区画なので動物の湧きを増やした（{_saved.Count} 種・確率 ×{mult}・数 +{add}）");
            }
            catch (Exception e) { FirstN.Log("es_ani_err", 3, "[Everheim/序盤] 動物を増やす途中で落ちた: " + e.Message); }
        }

        private static Exception Finalizer(Exception __exception)
        {
            if (_saved != null)
            {
                foreach (Saved s in _saved) { s.sd.m_spawnChance = s.chance; s.sd.m_maxSpawned = s.max; }
                _saved.Clear();
            }
            EventList = false;
            return __exception;
        }
    }

    /// <summary>湧く場所が決まった後で、選ばれた人か湧く場所の近くの人が「まだ」なら、許していない敵を湧かせない。</summary>
    [HarmonyPatch(typeof(SpawnSystem), "FindBaseSpawnPoint")]
    public static class EarlySafety_FindBaseSpawnPoint
    {
        private static void Postfix(SpawnSystem.SpawnData spawn, ref bool __result, Vector3 spawnCenter, Player targetPlayer)
        {
            if (!__result || EarlySafety_UpdateSpawnList.EventList || !EarlySafety.On) return;
            try
            {
                if (!EarlySafety.ShouldBlock(spawn.m_prefab, EarlySafety.IsEarly(targetPlayer) || EarlySafety.NearEarly(spawnCenter))) return;
                __result = false;
                EarlySafety.Count("spawn", spawn.m_prefab.name, spawnCenter);
            }
            catch (Exception e) { FirstN.Log("es_fbsp_err", 3, "[Everheim/序盤] 湧きを止める判定で落ちた: " + e.Message); }
        }
    }

    /// <summary>巣（SpawnArea）: 近くに「まだ」の人がいて、巣の湧かせる物に許していない敵が入っていれば、その回は湧かせない。</summary>
    [HarmonyPatch(typeof(SpawnArea), "SpawnOne")]
    public static class EarlySafety_SpawnArea
    {
        private static bool Prefix(SpawnArea __instance, ref bool __result)
        {
            try
            {
                if (!EarlySafety.On || !EarlySafety.LocalOn) return true;
                Vector3 pos = __instance.transform.position;
                if (!EarlySafety.NearEarly(pos)) return true;
                string hostile = null;
                foreach (SpawnArea.SpawnData sd in __instance.m_prefabs)
                    if (sd != null && EarlySafety.IsBlocked(sd.m_prefab)) { hostile = sd.m_prefab.name; break; }
                if (hostile == null || EarlySafety.RollThrough()) return true;
                __result = false;
                EarlySafety.Count("local", hostile, pos);
                return false;
            }
            catch (Exception e) { FirstN.Log("es_area_err", 3, "[Everheim/序盤] 巣の判定で落ちた: " + e.Message); return true; }
        }
    }

    /// <summary>場所の湧き（CreatureSpawner）: 近くに「まだ」の人がいて、許していない敵なら、その回は湧かせない（後でまた試す）。</summary>
    [HarmonyPatch(typeof(CreatureSpawner), "Spawn")]
    public static class EarlySafety_CreatureSpawner
    {
        private static bool Prefix(CreatureSpawner __instance, ref ZNetView __result)
        {
            try
            {
                if (!EarlySafety.On || !EarlySafety.LocalOn) return true;
                if (!EarlySafety.IsBlocked(__instance.m_creaturePrefab)) return true;
                Vector3 pos = __instance.transform.position;
                if (!EarlySafety.NearEarly(pos) || EarlySafety.RollThrough()) return true;
                __result = null;
                EarlySafety.Count("local", __instance.m_creaturePrefab.name, pos);
                return false;
            }
            catch (Exception e) { FirstN.Log("es_cs_err", 3, "[Everheim/序盤] 場所の湧きの判定で落ちた: " + e.Message); return true; }
        }
    }

    /// <summary>検証用: 世界ができてから一覧を出す。</summary>
    [HarmonyPatch(typeof(ZoneSystem), "Start")]
    public static class EarlySafety_SelfTestHook
    {
        private static void Postfix()
        {
            if (EarlySafetyConfig.SelfTest == null || !EarlySafetyConfig.SelfTest.Value || ZoneSystem.instance == null) return;
            // mod の湧き（CreatureManager など）は起動の後で一覧へ足されることがあるので、少し待ってから数える
            ZoneSystem.instance.StartCoroutine(Later());
        }

        private static System.Collections.IEnumerator Later()
        {
            yield return new WaitForSecondsRealtime(20f);
            EarlySafety.RunSelfTest();
        }
    }
}
