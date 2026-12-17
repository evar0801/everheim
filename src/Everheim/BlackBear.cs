using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 342_BlackBear — 黒い森の黒熊（Monstrum の BlackBear_TW）を戻して湧かせる（2026-11-27）。
    ///
    /// 作者の言葉:「task1.灰色熊がわくようにしたい。」「何だ山か。黒い森にも熊いたよね？そのクマの話してた。」「黒い森のmod熊のことです。」
    ///
    /// ── 調べたこと（2026-11-27）──
    ///   ・Monstrum の変更履歴 1.6.0「Removed Black Bear because of conflict with Bjorn, replaced Black Bear recipes with Bjorn」。
    ///     今の Monstrum.dll（1.6.1）のコードに BlackBear の文字は 0 件で、登録も湧きも無い。本番のワールドにも 0 頭。
    ///   ・ただし資材の束（名前 "monsters"。Monstrum が起動時に読み込み、外さない＝Unload を呼ばない）には、黒熊の体が部品ごと残っている（UnityPy で読んだ）:
    ///     BlackBear_TW（Humanoid・MonsterAI・CharacterDrop・Tameable・Procreation）・BlackBearCub_TW（AnimalAI・Growup→BlackBear_TW）・
    ///     TrophyBlackBear_TW・TMMonsterItemBlackBear_attack1〜5（ZNetView なし）・TMMonsterItemBlackBearRagdoll_TW（ZNetView あり）。
    ///     黒熊の毛皮（BlackBearPelt_TW）は束から消えた。名前の訳（$blackbear_TW など）も Monstrum から消えた。
    ///   ・同じ束の灰色熊は色の付け替え（MaterialReplacer）を使っていない（使うのは DamnedOne_TW だけ）。黒熊もそのまま描ける見込み（起動して見ていない）。
    ///   ・本番の Therzie.Monstrum.cfg に昔の節 [Black Bear] が残っていた: 手なずけ可・餌10種・高さ 5〜1000m・
    ///     落とし物（毛皮 100%・熊の肉 70%・トロフィー 22%）。
    /// ── ここでやること ──
    ///   ・束から体を引き、ZNetScene と ObjectDB に登録する。同じ名前が既にあれば足さない（Monstrum が戻したら、そちらに任せて湧きも足さない）。
    ///     登録は Enabled に関わらず行う（切っても、いる熊と持っているトロフィーが消えない）。
    ///   ・落とし物は昔の cfg の割合で、毛皮の代わりにバニラの熊の毛皮（BjornHide）。Monstrum 1.6.0 も黒熊の毛皮のレシピを Bjorn の素材へ置き換えた。
    ///   ・手なずけの餌は昔の cfg の10種。
    ///   ・湧き: 黒い森に1本（同時に1頭・星は2つまで）。2本にすると、同じ抽選で2頭湧くことがある
    ///     （何頭いるかを数えるのは一覧を回す初めの1回だけ＝SpawnSystem.UpdateSpawnList）ので1本にした。
    ///   ・湧いたら1回につき1行、ログとサーバーへ知らせる（出した後に本当に湧いているかを数えるため。1回の起動で30回まで）。
    /// </summary>
    internal static class BlackBearConfig
    {
        public const string Section = "342_BlackBear";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> Chance;
        public static ConfigEntry<int> IntervalSec;
        public static ConfigEntry<float> MinAltitude;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true,
                "true で、黒い森に黒熊（Monstrum が 1.6.0 で外した BlackBear_TW）が湧く。体とトロフィーの登録は false でも行う" +
                "（切っても、いる熊と持っているトロフィーは消えない）。2026-11-27 に作者の許可（「全て一緒に出しつつ」）で既定を true にした。");
            Chance = c.Bind(Section, "Chance", 30f,
                new ConfigDescription("1回の抽選で湧く確率（%）。比べる相手: 灰色熊は 15% と 19% の2本（合わせて約31%）、バニラの熊（Bjorn）は 15%（昼）と 20%（夜）。",
                    new AcceptableValueRange<float>(0f, 100f)));
            IntervalSec = c.Bind(Section, "IntervalSec", 900,
                new ConfigDescription("抽選の間隔（秒）。比べる相手: 灰色熊は 900（15 分）、バニラの熊は 2000。",
                    new AcceptableValueRange<int>(30, 7200)));
            MinAltitude = c.Bind(Section, "MinAltitude", 5f,
                new ConfigDescription("湧ける最低の高さ（水面から m）。昔の Monstrum の cfg（Required altitude = 5 - 1000）。",
                    new AcceptableValueRange<float>(-1000f, 1000f)));
            ServerConfig.Register("bkOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("bkCh", () => ServerConfig.Num(Chance.Value));
            ServerConfig.Register("bkInt", () => ServerConfig.Num(IntervalSec.Value));
            ServerConfig.Register("bkAlt", () => ServerConfig.Num(MinAltitude.Value));
        }
    }

    internal static class BlackBear
    {
        internal const string Tag = "[Everheim/黒熊]";
        internal const string BundleName = "monsters";
        internal const string Bear = "BlackBear_TW";
        internal const string Cub = "BlackBearCub_TW";
        internal const string Trophy = "TrophyBlackBear_TW";
        internal const string Ragdoll = "TMMonsterItemBlackBearRagdoll_TW";
        internal static readonly string[] Attacks =
        {
            "TMMonsterItemBlackBear_attack1", "TMMonsterItemBlackBear_attack2", "TMMonsterItemBlackBear_attack3",
            "TMMonsterItemBlackBear_attack4", "TMMonsterItemBlackBear_attack5",
        };

        /// <summary>手なずけの餌（昔の Monstrum の cfg の [Black Bear] Food items）。</summary>
        internal const string Foods = "RawMeat,Raspberry,MushroomYellow,DeerMeat,Blueberries,Mushroom,Entrails,Honey,FoxMeat_TW,FishRaw";

        internal struct DropRow
        {
            public string Name;
            public int Min, Max;
            public float Chance;
            public bool ByLevel;
        }

        /// <summary>落とし物（昔の cfg の Drop config。毛皮 BlackBearPelt_TW は束から消えたので、バニラの熊の毛皮へ）。</summary>
        internal static readonly DropRow[] DropRows =
        {
            new DropRow { Name = "BjornHide", Min = 1, Max = 1, Chance = 1f, ByLevel = true },
            new DropRow { Name = "BearSteak_TW", Min = 1, Max = 1, Chance = 0.7f, ByLevel = true },
            new DropRow { Name = Trophy, Min = 1, Max = 1, Chance = 0.22f, ByLevel = false },
        };

        internal static bool On => BlackBearConfig.Enabled != null
            && ServerConfig.GetString("bkOn", BlackBearConfig.Enabled.Value ? "1" : "0") == "1";
        internal static float Chance => ServerConfig.GetFloat("bkCh", BlackBearConfig.Chance.Value);
        internal static int Interval => ServerConfig.GetInt("bkInt", BlackBearConfig.IntervalSec.Value);
        internal static float MinAlt => ServerConfig.GetFloat("bkAlt", BlackBearConfig.MinAltitude.Value);

        private static readonly Dictionary<string, GameObject> _prefabs = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private static readonly HashSet<int> _ourItemAdds = new HashSet<int>();
        private static int _tries;
        private static bool _foreign;
        private static bool _setupDone;
        private static GameObject _listHolder;
        private static SpawnSystemList _list;
        private static SpawnSystem.SpawnData _sd;
        private static float _nextRefresh;

        private static readonly MethodInfo AddWordMethod = AccessTools.Method(typeof(Localization), "AddWord");
        private static readonly AccessTools.FieldRef<ObjectDB, Dictionary<int, GameObject>> ItemByHash =
            AccessTools.FieldRefAccess<ObjectDB, Dictionary<int, GameObject>>("m_itemByHash");
        private static readonly AccessTools.FieldRef<ZNetScene, Dictionary<int, GameObject>> NamedPrefabs =
            AccessTools.FieldRefAccess<ZNetScene, Dictionary<int, GameObject>>("m_namedPrefabs");

        /// <summary>この mod が足した湧き（湧いたときの知らせで、どの湧きかを見分ける）。</summary>
        internal static SpawnSystem.SpawnData SpawnEntry => _sd;

        internal static IEnumerable<string> AllNames()
        {
            yield return Bear;
            yield return Cub;
            yield return Trophy;
            yield return Ragdoll;
            foreach (string a in Attacks) yield return a;
        }

        /// <summary>ObjectDB に入れる品（トロフィーと攻撃の品。Monstrum も灰色熊の攻撃の品を ObjectDB へ入れている）。</summary>
        internal static IEnumerable<string> ItemNames()
        {
            yield return Trophy;
            foreach (string a in Attacks) yield return a;
        }

        /// <summary>束から体を引く。束がまだ無ければ5回まで試し直す。</summary>
        internal static bool Load()
        {
            if (_prefabs.ContainsKey(Bear)) return true;
            if (_tries >= 5) return false;
            _tries++;
            AssetBundle bundle = null;
            foreach (AssetBundle b in Resources.FindObjectsOfTypeAll<AssetBundle>())
                if (b != null && b.name == BundleName) { bundle = b; break; }
            if (bundle == null)
            {
                Plugin.Log.LogWarning($"{Tag} Monstrum の束（{BundleName}）が読み込まれていない（{_tries} 回目）。黒熊は戻さない。");
                return false;
            }
            var missing = new List<string>();
            foreach (string n in AllNames())
            {
                GameObject go = null;
                try { go = bundle.LoadAsset<GameObject>(n); }
                catch (Exception) { }
                if (go != null) _prefabs[n] = go;
                else missing.Add(n);
            }
            if (!_prefabs.ContainsKey(Bear))
            {
                Plugin.Log.LogWarning($"{Tag} 束に {Bear} が無い（Monstrum が体も消した）。黒熊は戻さない。");
                _prefabs.Clear();
                _tries = 5;
                return false;
            }
            Plugin.Log.LogInfo($"{Tag} 束から {_prefabs.Count} 件を引いた" + (missing.Count > 0 ? "・無い: " + string.Join(",", missing.ToArray()) : ""));
            return true;
        }

        private static void MarkForeign(string where)
        {
            if (_foreign) return;
            _foreign = true;
            Plugin.Log.LogInfo($"{Tag} {Bear} は他の mod が登録済み（{where}）。そちらに任せ、登録・落とし物・湧きは足さない。");
        }

        internal static void RegisterZNetScene(ZNetScene scene)
        {
            if (scene == null || !Load()) return;
            Dictionary<int, GameObject> named = NamedPrefabs(scene);
            if (named != null && named.ContainsKey(Bear.GetStableHashCode())) MarkForeign("ZNetScene");
            if (_foreign) return;
            int added = 0, had = 0;
            foreach (KeyValuePair<string, GameObject> kv in _prefabs)
            {
                int hash = kv.Key.GetStableHashCode();
                if (named != null && named.ContainsKey(hash)) { had++; continue; }
                if (scene.m_prefabs != null && !scene.m_prefabs.Contains(kv.Value)) scene.m_prefabs.Add(kv.Value);
                if (named != null) named[hash] = kv.Value;
                added++;
            }
            Plugin.Log.LogInfo($"{Tag} ZNetScene に登録 足した={added} 既に有={had}");
        }

        /// <summary>
        /// ObjectDB.Awake の一番初めに、トロフィーと攻撃の品を m_items へ足す（名前表は Awake と Monstrum の前処理の UpdateRegisters が作る）。
        /// Monstrum のレシピ（Item.Patch_ObjectDBInit）は Awake の前処理で材料を名前で引くので、後から足すと熊の鞍の
        /// 「黒熊のトロフィー」が引けずに黙って抜ける（2026-11-27 作者「黒熊の素材で作る」）。
        /// </summary>
        internal static void AddItemsEarly(ObjectDB db)
        {
            if (db == null || db.m_items == null || db.m_items.Count == 0 || _foreign || !Load()) return;
            int added = 0;
            foreach (string n in ItemNames())
            {
                GameObject go;
                if (!_prefabs.TryGetValue(n, out go)) continue;
                int hash = n.GetStableHashCode();
                bool listed = false;
                foreach (GameObject g in db.m_items)
                    if (g != null && g.name == n) { listed = true; break; }
                if (listed)
                {
                    if (n == Trophy && !_ourItemAdds.Contains(hash)) { MarkForeign("ObjectDB"); return; }
                    continue;
                }
                ItemDrop d = go.GetComponent<ItemDrop>();
                if (d == null) continue;
                if (d.m_itemData.m_dropPrefab == null) d.m_itemData.m_dropPrefab = go;
                db.m_items.Add(go);
                _ourItemAdds.Add(hash);
                added++;
            }
            if (added > 0) Plugin.Log.LogInfo($"{Tag} ObjectDB の一覧へ先に足した {added} 件（Monstrum のレシピより前）");
        }

        internal static void RegisterObjectDB(ObjectDB db, string when)
        {
            if (db == null || db.m_items == null || db.m_items.Count == 0 || !Load()) return;
            Dictionary<int, GameObject> byHash = ItemByHash(db);
            int trophyHash = Trophy.GetStableHashCode();
            if (byHash != null && byHash.ContainsKey(trophyHash) && !_ourItemAdds.Contains(trophyHash)) MarkForeign("ObjectDB");
            if (_foreign) return;
            int added = 0;
            foreach (string n in ItemNames())
            {
                GameObject go;
                if (!_prefabs.TryGetValue(n, out go)) continue;
                ItemDrop d = go.GetComponent<ItemDrop>();
                if (d == null) continue;
                if (d.m_itemData.m_dropPrefab == null) d.m_itemData.m_dropPrefab = go;
                int hash = n.GetStableHashCode();
                if (byHash != null && byHash.ContainsKey(hash)) continue;
                bool listed = false;
                foreach (GameObject g in db.m_items)
                    if (g != null && g.name == n) { listed = true; break; }
                if (!listed) db.m_items.Add(go);
                if (byHash != null) byHash[hash] = go;
                _ourItemAdds.Add(hash);
                added++;
            }
            SetupPrefab(db);
            Plugin.Log.LogInfo($"{Tag} ObjectDB に登録（{when}）足した={added}");
        }

        /// <summary>体に落とし物と餌を入れる（ObjectDB に品が揃うまで、呼ばれるたびに入れ直す）。</summary>
        private static void SetupPrefab(ObjectDB db)
        {
            if (_setupDone || _foreign) return;
            GameObject bear;
            if (!_prefabs.TryGetValue(Bear, out bear)) return;
            Func<string, GameObject> find = n =>
            {
                GameObject g;
                return _prefabs.TryGetValue(n, out g) ? g : db.GetItemPrefab(n);
            };
            int drops = 0, foods = 0;
            var cd = bear.GetComponent<CharacterDrop>();
            if (cd != null)
            {
                List<CharacterDrop.Drop> list = MakeDrops(find);
                drops = list.Count;
                if (list.Count > 0) cd.m_drops = list;
            }
            var ai = bear.GetComponent<MonsterAI>();
            if (ai != null)
            {
                List<ItemDrop> eat = Resolve(Foods, n =>
                {
                    GameObject g = db.GetItemPrefab(n);
                    return g != null ? g.GetComponent<ItemDrop>() : null;
                });
                foods = eat.Count;
                if (eat.Count > 0) ai.m_consumeItems = eat;
            }
            int wantFoods = Resolve(Foods, n => n).Count;
            _setupDone = drops == DropRows.Length && foods == wantFoods;
            Plugin.Log.LogInfo($"{Tag} 落とし物 {drops}/{DropRows.Length}・餌 {foods}/{wantFoods} を入れた");
        }

        internal static List<CharacterDrop.Drop> MakeDrops(Func<string, GameObject> find)
        {
            var list = new List<CharacterDrop.Drop>();
            foreach (DropRow r in DropRows)
            {
                GameObject g = find(r.Name);
                if (ReferenceEquals(g, null)) continue;
                list.Add(new CharacterDrop.Drop
                {
                    m_prefab = g,
                    m_amountMin = r.Min,
                    m_amountMax = r.Max,
                    m_chance = r.Chance,
                    m_onePerPlayer = false,
                    m_levelMultiplier = r.ByLevel,
                });
            }
            return list;
        }

        /// <summary>'名前,名前' を引いて並べる（空の欄・二度目の名前・引けない名前は飛ばす）。</summary>
        internal static List<T> Resolve<T>(string csv, Func<string, T> find) where T : class
        {
            var list = new List<T>();
            if (string.IsNullOrEmpty(csv)) return list;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string part in csv.Split(','))
            {
                string n = part.Trim();
                if (n.Length == 0 || !seen.Add(n)) continue;
                T v = find(n);
                if (!ReferenceEquals(v, null)) list.Add(v);
            }
            return list;
        }

        /// <summary>湧きの中身を書く（黒い森・同時に1頭・星は2つまで・昼も夜も）。</summary>
        internal static void FillSpawn(SpawnSystem.SpawnData sd, GameObject prefab, bool on, float chance, int interval, float minAlt)
        {
            sd.m_name = Bear;
            sd.m_prefab = prefab;
            sd.m_enabled = on;
            sd.m_biome = Heightmap.Biome.BlackForest;
            sd.m_biomeArea = Heightmap.BiomeArea.Everything;
            sd.m_maxSpawned = 1;
            sd.m_spawnInterval = Math.Max(30, interval);
            sd.m_spawnChance = Math.Max(0f, Math.Min(100f, chance));
            sd.m_groupSizeMin = 1;
            sd.m_groupSizeMax = 1;
            sd.m_spawnAtDay = true;
            sd.m_spawnAtNight = true;
            sd.m_minAltitude = minAlt;
            sd.m_maxAltitude = 1000f;
            sd.m_inForest = true;
            sd.m_outsideForest = true;
            sd.m_huntPlayer = false;
            sd.m_groundOffset = 0.5f;
            sd.m_minLevel = 1;
            sd.m_maxLevel = 3;
        }

        /// <summary>一覧に1回だけ足す（足したら true）。</summary>
        internal static bool AddOnce<T>(List<T> lists, T ours) where T : class
        {
            if (lists == null || ReferenceEquals(ours, null)) return false;
            foreach (T l in lists)
                if (ReferenceEquals(l, ours)) return false;
            lists.Add(ours);
            return true;
        }

        internal static void Attach(SpawnSystem ss)
        {
            if (ss == null || _foreign || !Load()) return;
            if (_list == null)
            {
                _listHolder = new GameObject("_SpawnList_Everheim_BlackBear");
                UnityEngine.Object.DontDestroyOnLoad(_listHolder);
                _list = _listHolder.AddComponent<SpawnSystemList>();
                _sd = new SpawnSystem.SpawnData();
                _list.m_spawners.Add(_sd);
                Refresh(true);
                Plugin.Log.LogInfo($"{Tag} 湧きを作った on={_sd.m_enabled} 確率={_sd.m_spawnChance:0.#}% 抽選={_sd.m_spawnInterval:0}秒 高さ={_sd.m_minAltitude:0}m〜");
            }
            AddOnce(ss.m_spawnLists, _list);
        }

        /// <summary>サーバーの値を湧きへ写す（一覧を回す前・2秒に1回まで）。</summary>
        internal static void Refresh(bool force)
        {
            if (_sd == null) return;
            float now = Time.time;
            if (!force && now < _nextRefresh) return;
            _nextRefresh = now + 2f;
            GameObject bear;
            if (!_prefabs.TryGetValue(Bear, out bear)) return;
            bool was = _sd.m_enabled;
            FillSpawn(_sd, bear, On, Chance, Interval, MinAlt);
            if (!force && was != _sd.m_enabled)
                Plugin.Log.LogInfo($"{Tag} 湧きを{(_sd.m_enabled ? "入れた" : "止めた")}（サーバーの値）");
        }

        internal static void AddWords(Localization loc, string language)
        {
            if (loc == null || AddWordMethod == null) return;
            bool ja = language == "Japanese";
            AddWordMethod.Invoke(loc, new object[] { "blackbear_TW", ja ? "黒熊" : "Black bear" });
            AddWordMethod.Invoke(loc, new object[] { "blackbearcub_TW", ja ? "黒熊の子" : "Black bear cub" });
            AddWordMethod.Invoke(loc, new object[] { "trophy_blackbear_TW", ja ? "黒熊のトロフィー" : "Black bear trophy" });
            AddWordMethod.Invoke(loc, new object[] { "trophy_blackbear_description_TW", ja
                ? "黒い森の奥で出くわす大きな熊。動きは鈍そうに見えて、間合いを詰めるのが速い。"
                : "A big bear from deep in the Black Forest. It looks slow, but it closes the distance fast." });
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class BlackBear_ZNetScene_Awake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ZNetScene __instance)
        {
            try { BlackBear.RegisterZNetScene(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"{BlackBear.Tag} 登録で落ちた（ZNetScene）: {e}"); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class BlackBear_ObjectDB_Awake
    {
        /// <summary>Monstrum の前処理（品の登録→UpdateRegisters→レシピ）より前に、トロフィーを一覧へ足す。</summary>
        [HarmonyPriority(Priority.First)]
        private static void Prefix(ObjectDB __instance)
        {
            try { BlackBear.AddItemsEarly(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"{BlackBear.Tag} 先に足すところで落ちた（Awake）: {e}"); }
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { BlackBear.RegisterObjectDB(__instance, "Awake"); }
            catch (Exception e) { Plugin.Log.LogWarning($"{BlackBear.Tag} 登録で落ちた（Awake）: {e}"); }
        }
    }

    [HarmonyPatch(typeof(ObjectDB), nameof(ObjectDB.CopyOtherDB))]
    public static class BlackBear_ObjectDB_CopyOtherDB
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try { BlackBear.RegisterObjectDB(__instance, "CopyOtherDB"); }
            catch (Exception e) { Plugin.Log.LogWarning($"{BlackBear.Tag} 登録で落ちた（CopyOtherDB）: {e}"); }
        }
    }

    [HarmonyPatch(typeof(SpawnSystem), "Awake")]
    public static class BlackBear_SpawnSystem_Awake
    {
        private static void Postfix(SpawnSystem __instance)
        {
            try { BlackBear.Attach(__instance); }
            catch (Exception e) { FirstN.Log("blackbear_attach", 3, $"{BlackBear.Tag} 湧きの一覧へ足すところで落ちた: {e.Message}"); }
        }
    }

    /// <summary>一覧を回す前にサーバーの値を写す（UpdateSpawnList の中で他の仕組みが一時的に書き換える値に、途中で触らないため）。</summary>
    [HarmonyPatch(typeof(SpawnSystem), "UpdateSpawning")]
    public static class BlackBear_SpawnSystem_UpdateSpawning
    {
        private static void Prefix()
        {
            try { BlackBear.Refresh(false); }
            catch (Exception e) { FirstN.Log("blackbear_refresh", 3, $"{BlackBear.Tag} 値を写すところで落ちた: {e.Message}"); }
        }
    }

    /// <summary>黒熊が湧いたら、ログとサーバーへ1行知らせる（1回の起動で30回まで）。</summary>
    [HarmonyPatch(typeof(SpawnSystem), "Spawn")]
    public static class BlackBear_Spawn
    {
        private const int Max = 30;
        private static int _noted;

        private static void Postfix(SpawnSystem.SpawnData critter, Vector3 spawnPoint, bool eventSpawner)
        {
            // m_nospawn（湧かせない印）の間は、バニラの Spawn は何も作らずに戻る
            if (eventSpawner || SpawnSystem.m_nospawn || critter == null || !ReferenceEquals(critter, BlackBear.SpawnEntry)) return;
            if (_noted >= Max) return;
            try
            {
                _noted++;
                string line = BlackBear.Tag + $" 黒熊が湧いた ({spawnPoint.x:0},{spawnPoint.z:0}) 高さ 水面から {spawnPoint.y - 30f:0}m・確率 {critter.m_spawnChance:0.#}%・抽選 {critter.m_spawnInterval:0}秒ごと（{_noted}/{Max}）";
                Plugin.Log.LogInfo(line);
                ClientErrors.Note(line);
            }
            catch (Exception) { }
        }
    }

    [HarmonyPatch(typeof(Localization), nameof(Localization.SetupLanguage))]
    public static class BlackBear_Localization_SetupLanguage
    {
        private static void Postfix(Localization __instance, string language)
        {
            try { BlackBear.AddWords(__instance, language); }
            catch (Exception e) { FirstN.Log("blackbear_words", 3, $"{BlackBear.Tag} 名前の差し込みで落ちた: {e.Message}"); }
        }
    }
}
