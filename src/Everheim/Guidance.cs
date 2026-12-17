using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 聖花の導き（80_Guidance・docs/design/swamp_bog_witch.md §2・[V-030]）。
    ///
    /// EpicLoot の効果 <c>Everheim_SeikaGuidance</c>（patches/Everheim/Everheim_MagicEffects_SeikaGuidance.json）を
    /// 装備していると、その段までの商人の居場所を地図に教える。段はレア度ごとの値で表す
    /// （Magic=1 ハルドール / Rare=2 ＋ヒルディル / Epic=3 ＋沼の魔女）。上位は下位を兼ねる。
    ///
    /// 🔴 段は**アイテムごとの値の最大**で求める。<c>EpicLoot.API.GetTotalActiveMagicEffectValue</c> に player を渡すと
    ///    全装備の合計になり、Magic を2つ着ると「2」＝ヒルディルまで導いてしまう（MagicEffectsHelper 0.14.13）。player には null を渡す。
    /// 🔴 探すのはサーバー。<c>ZoneSystem.FindClosestLocation</c> の一覧はサーバーにしか無いので、バニラの道標石と同じ
    ///    <c>Game.DiscoverClosestLocation</c>（ルーティング RPC）で聞き、返ってきた <c>RPC_DiscoverLocationResponse</c> の後で
    ///    プレイヤー固有キーを付ける（送った時点で付けると、見つからなかったときに二度と導かれない）。
    /// 🔴 EpicLoot への参照は全部反射（GuaranteedEnchant.cs と同じ理由: Everheim は EpicLoot より先に読まれる）。
    ///
    /// 導いた後は、その段の聖花を出にくくする（2026-11-10・設計 §2-4・推奨で進めた＝作者未決裁）。
    /// 🔴 割り込み先は <c>MagicItemEffectDefinitions.GetAvailableEffects(item, magicItem, ...)</c> の後置き。EpicLoot 0.14.13 の抽選は
    ///    ランダム付与（LootRoller.RollMagicItem）・付け直し（RollAugmentEffects）・RollEffects・確定エンチャントの埋め直しの
    ///    どれも「候補を GetAvailableEffects で作る → 直後に SelectionWeight で重み付け」の順なので、候補を作った直後に
    ///    聖花の定義の重みを magicItem.Rarity の段に合わせて書き換えれば、全部の道で効く。重みは定義に1つしか無い
    ///    （レア度ごとに持てない）ので、毎回その場のレア度で書き直す。
    /// 🔴 「導き済み」は既定でワールドのグローバルキー（everheim_seika_&lt;prefab&gt;）。地図のピンは地図台で共有されるので、
    ///    1人が導かれたら全員ぶん下げる。グローバルキーはサーバーが持ち、全員に配られる（抽選はドロップの持ち主の端末でも走る）。
    /// </summary>
    internal static class GuidanceConfig
    {
        public const string Section = "80_Guidance";
        public const string EnchantId = "Everheim_SeikaGuidance";
        public const string KeyPrefix = "everheim_seika_";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> ShowMap;
        public static ConfigEntry<string> Targets;
        public static ConfigEntry<float> GuidedWeightFactor;
        public static ConfigEntry<string> GuidedScope;
        public static ConfigEntry<bool> SelfCheck;
        public static ConfigEntry<bool> SelfCheckSabotage;

        public static bool Sabotage => SelfCheckSabotage != null && SelfCheckSabotage.Value;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "聖花の導き。EpicLoot の効果 " + EnchantId + " を装備すると、その段までの商人の居場所を地図に教える。false なら何もしない。");
            ShowMap = config.Bind(Section, "ShowMap", false,
                "true なら導いたときに地図を開いてピンを見せる。false なら地図は開かず、その方向へ振り向く（バニラの道標石と同じ演出）。");
            Targets = config.Bind(Section, "Targets",
                "Vendor_BlackForest:ハルドール;Hildir_camp:ヒルディル;BogWitch_Camp:沼の魔女",
                "段の順に 'ロケーション prefab:地図のピン名' を ';' で区切る。1番目が Magic（値1）、2番目が Rare（値2）、3番目が Epic（値3）。");

            GuidedWeightFactor = config.Bind(Section, "GuidedWeightFactor", 0.5f,
                "導き済みの段の聖花の重みに掛ける倍率。0.5 なら半分（重み 5 → 2.5）。1 なら下げない。0 なら導き済みの段では出ない。" +
                "段はレア度で決まる（Magic=1 ハルドール / Rare=2 ヒルディル / Epic=3 沼の魔女）ので、下がるのは『そのレア度で聖花が選ばれる率』。");
            GuidedScope = config.Bind(Section, "GuidedScope", "World",
                "『導き済み』をどこで見るか。World = ワールド全体（誰か1人が導かれたら全員ぶん下がる。グローバルキー everheim_seika_<prefab>）／" +
                "Player = 抽選する端末のプレイヤー本人の導き／Off = 下げない。");
            SelfCheck = config.Bind(Section, "SelfCheck", false,
                "true なら専用サーバー（複製）の起動後に1回だけ自己検査を走らせ、`[GuidanceCheck] PASS|FAIL <条件>` をログに出す。実運用では false のまま。");
            SelfCheckSabotage = config.Bind(Section, "SelfCheckSabotage", false,
                "検証専用。true なら導き済みでも重みを下げない（わざと壊す）。自己検査が FAIL を出すこと＝検査が嘘の合格を出さないことの確認に使う。実運用では false のまま。");

            ServerConfig.Register("gdOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("gdMap", () => ShowMap.Value ? "1" : "0");
            ServerConfig.Register("gdWf", () => GuidedWeightFactor.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ServerConfig.Register("gdScope", () => GuidedScope.Value ?? "World");
        }

        public static bool IsOn() => ServerConfig.GetString("gdOn", Enabled.Value ? "1" : "0") == "1";
        public static bool Map() => ServerConfig.GetString("gdMap", ShowMap.Value ? "1" : "0") == "1";
        public static float Factor() => Mathf.Max(0f, ServerConfig.GetFloat("gdWf", GuidedWeightFactor != null ? GuidedWeightFactor.Value : 0.5f));
        public static string Scope()
        {
            string s = (ServerConfig.GetString("gdScope", GuidedScope != null ? GuidedScope.Value : "World") ?? "World").Trim().ToLowerInvariant();
            return s == "player" ? "player" : s == "off" ? "off" : "world";
        }
    }

    internal static class Guidance
    {
        internal const string Tag = "[Guidance]";

        internal struct Target
        {
            public string Prefab;
            public string PinName;
        }

        internal static readonly List<Target> Tiers = new List<Target>();
        private static bool _readyLogged;

        // ---- 反射 ----
        private static bool _resolved;
        private static MethodInfo _getTotal;              // EpicLoot.API.GetTotalActiveMagicEffectValue(Player, ItemData, string, float)
        internal static MethodInfo GetAvailable;          // MagicItemEffectDefinitions.GetAvailableEffects(ItemData, MagicItem, int, bool, bool, bool)
        internal static Type TMagicItem;                  // EpicLoot.MagicItem
        internal static Type TRarity;                     // EpicLoot.ItemRarity
        internal static FieldInfo FRarity;                // MagicItem.Rarity
        internal static FieldInfo FWeight;                // MagicItemEffectDefinition.SelectionWeight（float）
        internal static PropertyInfo PDefType;            // MagicItemEffectDefinition.Type
        internal static bool WeightPatched;               // GetAvailableEffects に後置きを当てたか

        // 重みの元の値（パッチの SelectionWeight）。定義の入れ物が作り直されたら読み直す。
        private static object _baseDef;
        internal static float BaseWeight = -1f;
        private static float _lastSet = float.NaN;

        /// <summary>自己検査だけが使う。null でなければ「導き済みの段」をこれで差し替える（ワールドを書き換えずに試すため）。</summary>
        internal static HashSet<int> TestGuided;
        private static readonly List<string> Missing = new List<string>();

        // 送ったが返事がまだのもの（prefab → 送った時刻）。返事が無ければ一定時間後にもう一度聞く。
        private static readonly Dictionary<string, float> Pending = new Dictionary<string, float>();
        private const float RetrySeconds = 60f;

        private static readonly MethodInfo AddWordMethod = AccessTools.Method(typeof(Localization), "AddWord");

        // ------------------------------------------------------------------
        // 準備
        // ------------------------------------------------------------------

        internal static void BuildTiers()
        {
            Tiers.Clear();
            string raw = GuidanceConfig.Targets != null ? GuidanceConfig.Targets.Value : "";
            foreach (string part in (raw ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string p = part.Trim();
                if (p.Length == 0) continue;
                int c = p.IndexOf(':');
                string prefab = (c >= 0 ? p.Substring(0, c) : p).Trim();
                string pin = (c >= 0 ? p.Substring(c + 1) : prefab).Trim();
                if (prefab.Length == 0) continue;
                Tiers.Add(new Target { Prefab = prefab, PinName = pin.Length > 0 ? pin : prefab });
            }
        }

        /// <summary>ObjectDB.Awake から。EpicLoot と Valheim の当たり先を確かめ、最初の1回だけ ready 行を出す。</summary>
        internal static void OnObjectDB()
        {
            BuildTiers();
            Resolve();
            if (_readyLogged) return;
            _readyLogged = true;
            if (!GuidanceConfig.IsOn())
            {
                Plugin.Log.LogInfo($"{Tag} off（80_Guidance.Enabled = false）");
                return;
            }
            string missing = Missing.Count == 0 ? "-" : string.Join(",", Missing);
            Plugin.Log.LogInfo($"{Tag} ready tiers={Tiers.Count} enchant={GuidanceConfig.EnchantId} weightPatch={(WeightPatched ? 1 : 0)} " +
                               $"factor={GuidanceConfig.Factor():0.##} scope={GuidanceConfig.Scope()} missing={missing}");
        }

        private static void Resolve()
        {
            if (_resolved) return;
            _resolved = true;
            Missing.Clear();

            if (AccessTools.Method(typeof(Game), "DiscoverClosestLocation",
                    new[] { typeof(string), typeof(Vector3), typeof(string), typeof(int), typeof(bool), typeof(bool) }) == null)
                Missing.Add("Game.DiscoverClosestLocation");
            if (AccessTools.Method(typeof(Game), "RPC_DiscoverLocationResponse") == null)
                Missing.Add("Game.RPC_DiscoverLocationResponse");
            if (AddWordMethod == null)
                Missing.Add("Localization.AddWord");

            BepInEx.PluginInfo info;
            if (!Chainloader.PluginInfos.TryGetValue(GuaranteedEnchant.EpicLootGuid, out info) || info == null || info.Instance == null)
            {
                Missing.Add("EpicLoot(" + GuaranteedEnchant.EpicLootGuid + ")");
                return;
            }
            Type api = info.Instance.GetType().Assembly.GetType("EpicLoot.API");
            if (api == null)
            {
                Missing.Add("EpicLoot.API");
                return;
            }
            _getTotal = api.GetMethod("GetTotalActiveMagicEffectValue",
                BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(Player), typeof(ItemDrop.ItemData), typeof(string), typeof(float) }, null);
            if (_getTotal == null)
                Missing.Add("EpicLoot.API.GetTotalActiveMagicEffectValue");

            ResolveWeight(info.Instance.GetType().Assembly);
        }

        /// <summary>出にくくする仕組みの当たり先。足りなければ導き自体は動かし、重みだけ触らない（missing に出す）。</summary>
        private static void ResolveWeight(Assembly asm)
        {
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            Type defs = asm.GetType("EpicLoot.MagicItemEffectDefinitions", false);
            Type def = asm.GetType("EpicLoot.MagicItemEffectDefinition", false);
            TMagicItem = asm.GetType("EpicLoot.MagicItem", false);
            TRarity = asm.GetType("EpicLoot.ItemRarity", false);
            if (defs == null || def == null || TMagicItem == null || TRarity == null)
            {
                Missing.Add("EpicLoot の型（MagicItemEffectDefinitions/MagicItemEffectDefinition/MagicItem/ItemRarity）");
                return;
            }
            GetAvailable = defs.GetMethod("GetAvailableEffects", all, null,
                new[] { typeof(ItemDrop.ItemData), TMagicItem, typeof(int), typeof(bool), typeof(bool), typeof(bool) }, null);
            FRarity = TMagicItem.GetField("Rarity", all);
            FWeight = def.GetField("SelectionWeight", all);
            PDefType = def.GetProperty("Type", all);
            bool weightOk = FWeight != null && FWeight.FieldType == typeof(float);
            if (GetAvailable == null) Missing.Add("MagicItemEffectDefinitions.GetAvailableEffects");
            if (FRarity == null) Missing.Add("MagicItem.Rarity");
            if (!weightOk) Missing.Add("MagicItemEffectDefinition.SelectionWeight(float)");
            if (PDefType == null) Missing.Add("MagicItemEffectDefinition.Type");
            if (GetAvailable == null || FRarity == null || !weightOk || PDefType == null)
                return;
            try
            {
                new Harmony(Plugin.PluginGuid + ".guidance").Patch(GetAvailable,
                    postfix: new HarmonyMethod(typeof(Guidance), nameof(GetAvailablePostfix)));
                WeightPatched = true;
            }
            catch (Exception e)
            {
                Missing.Add("GetAvailableEffects への後置き(" + (e.InnerException ?? e).Message + ")");
            }
        }

        // ------------------------------------------------------------------
        // 段を求めて導く
        // ------------------------------------------------------------------

        /// <summary>装備中の各アイテムの値の最大（＝段）。EpicLoot が居なければ 0。</summary>
        internal static int TierOf(Player p)
        {
            if (p == null || _getTotal == null) return 0;
            Inventory inv = p.GetInventory();
            if (inv == null) return 0;
            float best = 0f;
            foreach (ItemDrop.ItemData item in inv.GetEquippedItems())
            {
                if (item == null) continue;
                float v;
                try
                {
                    v = (float)_getTotal.Invoke(null, new object[] { null, item, GuidanceConfig.EnchantId, 1f });
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"{Tag} EpicLoot の値の読み取りで落ちた: {(e.InnerException ?? e).Message}");
                    _getTotal = null;
                    return 0;
                }
                if (v > best) best = v;
            }
            return Mathf.Clamp(Mathf.RoundToInt(best), 0, Tiers.Count);
        }

        internal static void Check(Player p, string why)
        {
            if (p == null || p != Player.m_localPlayer || !GuidanceConfig.IsOn()) return;
            if (Game.instance == null || ZRoutedRpc.instance == null) return;
            // 施設を移した（LocationMove.cs）なら、古い場所へ導かれた人のキーと地図の印を消して、導き直す。
            foreach (Target t in Tiers) ForgetIfMoved(p, t);
            // この仕組みより前に導かれた人のキーを、ワールドの印へ写す（2026-11-10 より前の導きを数え落とさない）。
            foreach (Target t in Tiers)
                if (p.HaveUniqueKey(GuidanceConfig.KeyPrefix + t.Prefab)) MarkWorld(t);
            int tier = TierOf(p);
            for (int i = 0; i < tier; i++)
                Guide(p, Tiers[i], why);
        }

        private static void Guide(Player p, Target t, string why)
        {
            if (p.HaveUniqueKey(GuidanceConfig.KeyPrefix + t.Prefab)) return;
            float sent;
            if (Pending.TryGetValue(t.Prefab, out sent) && Time.time - sent < RetrySeconds) return;
            Pending[t.Prefab] = Time.time;
            Game.instance.DiscoverClosestLocation(t.Prefab, p.transform.position, t.PinName,
                (int)Minimap.PinType.Icon3, GuidanceConfig.Map(), false);
            Plugin.Log.LogInfo($"{Tag} 聞いた: {t.Prefab}（{why}）");
        }

        /// <summary>サーバーから場所が返ってきた（ピンは打たれた後）。ピン名で相手を引き、固有キーを付ける。</summary>
        internal static void OnResponse(string pinName)
        {
            Player p = Player.m_localPlayer;
            if (p == null || string.IsNullOrEmpty(pinName)) return;
            foreach (Target t in Tiers)
            {
                if (t.PinName != pinName) continue;
                if (!Pending.Remove(t.Prefab)) return;   // 自分が聞いたものだけ（道標石など他の応答は触らない）
                p.AddUniqueKey(GuidanceConfig.KeyPrefix + t.Prefab);
                string stamp = MoveStamp(t);
                if (stamp != null) p.AddUniqueKey(GuidanceConfig.KeyPrefix + t.Prefab + "@" + stamp);
                MarkWorld(t);
                MessageHud.instance?.ShowMessage(MessageHud.MessageType.Center,
                    Localization.instance != null
                        ? Localization.instance.Localize("$everheim_seika_found", t.PinName)
                        : t.PinName);
                Plugin.Log.LogInfo($"{Tag} 導いた: {t.Prefab}");
                return;
            }
        }

        // ------------------------------------------------------------------
        // 導いた後は出にくくする（設計 §2-4）
        // ------------------------------------------------------------------

        internal static string KeyOf(Target t) => (GuidanceConfig.KeyPrefix + t.Prefab).ToLowerInvariant();

        private static readonly FieldInfo FPins = AccessTools.Field(typeof(Minimap), "m_pins");

        /// <summary>ワールドの「移した番号」（LocationMove が付ける）。移していなければ null。</summary>
        internal static string MoveStamp(Target t)
        {
            if (ZoneSystem.instance == null) return null;
            return ZoneSystem.instance.GetGlobalKey(LocationMove.MovedKey(t.Prefab), out string v) && !string.IsNullOrEmpty(v) ? v : null;
        }

        /// <summary>移した後なのに古い導きのキーを持っていたら、キーと地図の印（同じピン名）を消す。次の Check で新しい場所へ導かれる。</summary>
        private static void ForgetIfMoved(Player p, Target t)
        {
            string stamp = MoveStamp(t);
            string key = GuidanceConfig.KeyPrefix + t.Prefab;
            if (stamp == null || !p.HaveUniqueKey(key) || p.HaveUniqueKey(key + "@" + stamp)) return;
            p.RemoveUniqueKey(key);
            int removed = 0;
            if (Minimap.instance != null && FPins != null && FPins.GetValue(Minimap.instance) is List<Minimap.PinData> pins)
            {
                foreach (Minimap.PinData pin in pins.Where(x => x != null && x.m_name == t.PinName && x.m_type == Minimap.PinType.Icon3).ToList())
                {
                    Minimap.instance.RemovePin(pin);
                    removed++;
                }
            }
            Pending.Remove(t.Prefab);
            Plugin.Log.LogInfo($"{Tag} {t.Prefab} が移された（印 {stamp}）。古い導きを消した（地図の印 {removed} 個）");
        }

        /// <summary>段（1始まり）が導き済みか。範囲は cfg の GuidedScope（サーバーの値が勝つ）。</summary>
        internal static bool IsGuided(int tier)
        {
            if (tier < 1 || tier > Tiers.Count) return false;
            if (TestGuided != null) return TestGuided.Contains(tier);
            Target t = Tiers[tier - 1];
            switch (GuidanceConfig.Scope())
            {
                case "off":
                    return false;
                case "player":
                    return Player.m_localPlayer != null && Player.m_localPlayer.HaveUniqueKey(GuidanceConfig.KeyPrefix + t.Prefab);
                default:
                    return ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey(KeyOf(t));
            }
        }

        /// <summary>レア度の名前 → 段（Magic=1 / Rare=2 / Epic=3）。聖花が付かないレア度は 0。</summary>
        internal static int TierOfRarity(string rarity)
        {
            switch (rarity)
            {
                case "Magic": return 1;
                case "Rare": return 2;
                case "Epic": return 3;
                default: return 0;
            }
        }

        /// <summary>その段の今の重み（元の重み × 導き済みなら倍率）。元の重みがまだ分からなければ -1。</summary>
        internal static float WeightFor(int tier)
        {
            if (BaseWeight < 0f) return -1f;
            if (!GuidanceConfig.IsOn() || tier < 1 || GuidanceConfig.Sabotage) return BaseWeight;
            return IsGuided(tier) ? BaseWeight * GuidanceConfig.Factor() : BaseWeight;
        }

        /// <summary>GetAvailableEffects(ItemData itemData, MagicItem magicItem, ...) の後置き。候補の中の聖花の重みを、その場のレア度に合わせる。</summary>
        private static void GetAvailablePostfix(object __1, object __result)
        {
            try
            {
                var list = __result as System.Collections.IEnumerable;
                if (list == null || __1 == null) return;
                object seika = null;
                foreach (object d in list)
                {
                    if (d != null && PDefType.GetValue(d, null) as string == GuidanceConfig.EnchantId) { seika = d; break; }
                }
                if (seika == null) return;
                float now = (float)FWeight.GetValue(seika);
                if (!ReferenceEquals(seika, _baseDef) || float.IsNaN(_lastSet) || !Mathf.Approximately(now, _lastSet))
                {
                    _baseDef = seika;
                    BaseWeight = now;   // パッチの SelectionWeight（定義が作り直された・誰かが書き換えた）
                }
                int tier = TierOfRarity(FRarity.GetValue(__1)?.ToString());
                float w = WeightFor(tier);
                if (w < 0f) return;
                FWeight.SetValue(seika, w);
                _lastSet = w;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{Tag} 重みの書き換えで落ちた: {(e.InnerException ?? e).Message}");
            }
        }

        /// <summary>導いた印をワールドへ（サーバーへ送る。既にあれば何もしない）。</summary>
        private static void MarkWorld(Target t)
        {
            if (ZoneSystem.instance == null || ZRoutedRpc.instance == null) return;
            string key = KeyOf(t);
            if (ZoneSystem.instance.GetGlobalKey(key)) return;
            ZoneSystem.instance.SetGlobalKey(key);
            Plugin.Log.LogInfo($"{Tag} ワールドに印: {key}");
        }

        // ------------------------------------------------------------------
        // 管理者コマンド（検証用・設計 §3）
        // ------------------------------------------------------------------

        internal static void InstallCommand()
        {
            new Terminal.ConsoleCommand("everheim_seika",
                "[status|reset|resetworld] status=段・各相手のキー・今の重み / reset=自分の導きのキーを消して、もう一度導かれるようにする / resetworld=ワールドの導きの印を消す（重みが元に戻る）",
                Command, isCheat: true);
        }

        private static void Command(Terminal.ConsoleEventArgs args)
        {
            Player p = Player.m_localPlayer;
            if (p == null) { args.Context.AddString("プレイヤーがいない"); return; }
            string sub = args.Length > 1 ? args[1].ToLowerInvariant() : "status";
            if (sub == "reset")
            {
                int n = 0;
                foreach (Target t in Tiers)
                    if (p.RemoveUniqueKey(GuidanceConfig.KeyPrefix + t.Prefab)) n++;
                Pending.Clear();
                args.Context.AddString($"導きのキーを {n} 個消した");
                Check(p, "コマンド");
                return;
            }
            if (sub == "resetworld")
            {
                int n = 0;
                foreach (Target t in Tiers)
                {
                    if (ZoneSystem.instance == null || !ZoneSystem.instance.GetGlobalKey(KeyOf(t))) continue;
                    ZoneSystem.instance.RemoveGlobalKey(KeyOf(t));
                    n++;
                }
                args.Context.AddString($"ワールドの導きの印を {n} 個消した");
                return;
            }
            int tier = TierOf(p);
            args.Context.AddString($"聖花の導き: 段={tier}（有効={GuidanceConfig.IsOn()}・EpicLoot={(_getTotal != null ? "可" : "不可")}）");
            args.Context.AddString($"  出にくくする: 範囲={GuidanceConfig.Scope()}・倍率={GuidanceConfig.Factor():0.##}・元の重み=" +
                                   (BaseWeight < 0f ? "まだ読んでいない（抽選が1回走ると読む）" : BaseWeight.ToString("0.##")) +
                                   $"・当て先={(WeightPatched ? "可" : "不可")}");
            for (int i = 0; i < Tiers.Count; i++)
            {
                float w = WeightFor(i + 1);
                bool world = ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey(KeyOf(Tiers[i]));
                args.Context.AddString($"  {i + 1}. {Tiers[i].PinName}（{Tiers[i].Prefab}）: 自分=" +
                                       (p.HaveUniqueKey(GuidanceConfig.KeyPrefix + Tiers[i].Prefab) ? "導き済み" : "まだ") +
                                       $"・ワールド={(world ? "導き済み" : "まだ")}・{RarityName(i + 1)}の重み=" +
                                       (w < 0f ? "?" : w.ToString("0.##")));
            }
        }

        internal static string RarityName(int tier) => tier == 1 ? "Magic" : tier == 2 ? "Rare" : tier == 3 ? "Epic" : "?";

        // ------------------------------------------------------------------
        // 文言（EpicLoot の効果名・説明・知らせ）
        // ------------------------------------------------------------------

        internal static void AddWords(Localization loc, string language)
        {
            if (loc == null || AddWordMethod == null) return;
            bool ja = language == "Japanese";
            var words = new Dictionary<string, string>
            {
                { "everheim_me_seika", ja ? "聖花の導き：商人を {0:0} 人まで示す" : "Sacred Bloom's Guidance: reveals up to {0:0} traders" },
                { "everheim_me_seika_desc", ja
                    ? "装備すると、商人の居場所を地図に記す。1=ハルドール、2=＋ヒルディル、3=＋沼の魔女。"
                    : "While equipped, marks traders on your map. 1 = Haldor, 2 = + Hildir, 3 = + the Bog Witch." },
                { "everheim_seika_found", ja ? "聖花が {0} の居場所を示した" : "The sacred bloom points toward {0}" },
            };
            foreach (var kv in words)
                AddWordMethod.Invoke(loc, new object[] { kv.Key, kv.Value });
        }
    }

    /// <summary>
    /// 自己検査（検証専用・既定は無効・80_Guidance.SelfCheck）。専用サーバー（複製）の起動後に1回だけ走る。
    /// 本物の道（EpicLoot の GetAvailableEffects → Everheim の後置き）を通して、レア度ごとの聖花の重みを読む。
    /// 「導き済み」はワールドを書き換えずに Guidance.TestGuided で差し替える。
    /// </summary>
    internal static class GuidanceCheck
    {
        private const string Tag = "[GuidanceCheck] ";
        private const string ProbeItem = "Club";   // 聖花の AllowedItemNames に入っている草原の武器
        private static bool _done;
        private static int _pass, _fail;

        public static void OnSceneUpdate()
        {
            if (_done) return;
            if (GuidanceConfig.SelfCheck == null || !GuidanceConfig.SelfCheck.Value) { _done = true; return; }
            if (ZNet.instance == null) return;
            if (!ZNet.instance.IsDedicated()) { _done = true; return; }
            if (ZNetScene.instance == null || ObjectDB.instance == null || ZoneSystem.instance == null) return;
            _done = true;   // 走らせる前に進める（途中で落ちても2回目は走らない）
            try { RunAll(); }
            catch (Exception e)
            {
                _fail++;
                Plugin.Log.LogWarning(Tag + "FAIL 検査の枠組み: 期待=最後まで走る 実測=" + e.GetType().Name + ": " + (e.InnerException ?? e).Message);
            }
            finally { Guidance.TestGuided = null; }
            string line = Tag + "done pass=" + _pass + " fail=" + _fail;
            if (_fail == 0) Plugin.Log.LogInfo(line); else Plugin.Log.LogWarning(line);
        }

        private static void Expect(bool ok, string name, string detail)
        {
            if (ok) { _pass++; Plugin.Log.LogInfo(Tag + "PASS " + name + ": " + detail); }
            else { _fail++; Plugin.Log.LogWarning(Tag + "FAIL " + name + ": " + detail); }
        }

        private static void RunAll()
        {
            Expect(Guidance.WeightPatched, "当て先", "GetAvailableEffects への後置き=" + (Guidance.WeightPatched ? "当たった" : "当たっていない"));
            if (!Guidance.WeightPatched) return;
            Expect(Guidance.Tiers.Count == 3, "段の数", "期待=3 実測=" + Guidance.Tiers.Count);

            GameObject prefab = ObjectDB.instance.GetItemPrefab(ProbeItem);
            ItemDrop drop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
            if (drop == null) { Expect(false, "試す品", ProbeItem + " が ObjectDB に無い"); return; }
            ItemDrop.ItemData item = drop.m_itemData.Clone();
            item.m_dropPrefab = prefab;   // EpicLoot は AllowedItemNames を drop prefab 名でも照合する

            float factor = GuidanceConfig.Factor();
            float baseW = -1f;
            var cases = new[]
            {
                new { Name = "導きなし", Guided = new HashSet<int>() },
                new { Name = "ハルドールだけ導き済み", Guided = new HashSet<int> { 1 } },
                new { Name = "ヒルディルだけ導き済み", Guided = new HashSet<int> { 2 } },
                new { Name = "全部導き済み", Guided = new HashSet<int> { 1, 2, 3 } },
            };
            foreach (var c in cases)
            {
                Guidance.TestGuided = c.Guided;
                var parts = new List<string>();
                for (int tier = 1; tier <= 3; tier++)
                {
                    float w = WeightAt(item, Guidance.RarityName(tier));
                    if (baseW < 0f && w >= 0f) baseW = Guidance.BaseWeight;
                    float want = baseW < 0f ? -1f : (c.Guided.Contains(tier) ? baseW * factor : baseW);
                    bool ok = w >= 0f && Mathf.Abs(w - want) < 0.001f;
                    if (!ok) Expect(false, c.Name + "・" + Guidance.RarityName(tier), "期待=" + want.ToString("0.##") + " 実測=" + (w < 0f ? "候補に聖花が無い" : w.ToString("0.##")));
                    parts.Add(Guidance.RarityName(tier) + "=" + (w < 0f ? "-" : w.ToString("0.##")));
                }
                Expect(true, c.Name, string.Join(" ", parts) + "（元の重み " + baseW.ToString("0.##") + "・倍率 " + factor.ToString("0.##") + "）");
            }
            Expect(Mathf.Abs(baseW - 5f) < 0.001f, "元の重み", "期待=5（パッチの SelectionWeight） 実測=" + baseW.ToString("0.##"));

            // 今のワールドの状態（差し替えなし）。数えるだけで合否は付けない。
            Guidance.TestGuided = null;
            var now = new List<string>();
            for (int tier = 1; tier <= 3; tier++)
                now.Add(Guidance.RarityName(tier) + "=" + WeightAt(item, Guidance.RarityName(tier)).ToString("0.##") +
                        (Guidance.IsGuided(tier) ? "（導き済み）" : ""));
            Plugin.Log.LogInfo(Tag + "今のワールド（範囲 " + GuidanceConfig.Scope() + "）: " + string.Join(" ", now));
        }

        /// <summary>そのレア度の空の魔法品で候補を作らせ、候補の中の聖花の重みを読む。候補に無ければ -1。</summary>
        private static float WeightAt(ItemDrop.ItemData item, string rarity)
        {
            object magic = Activator.CreateInstance(Guidance.TMagicItem);
            Guidance.FRarity.SetValue(magic, Enum.Parse(Guidance.TRarity, rarity));
            var list = Guidance.GetAvailable.Invoke(null, new object[] { item, magic, -1, true, false, false }) as System.Collections.IEnumerable;
            if (list == null) return -1f;
            foreach (object d in list)
                if (d != null && Guidance.PDefType.GetValue(d, null) as string == GuidanceConfig.EnchantId)
                    return (float)Guidance.FWeight.GetValue(d);
            return -1f;
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_GuidanceCheck
    {
        private static void Postfix()
        {
            GuidanceCheck.OnSceneUpdate();
        }
    }

    // ---------------------------------------------------------------------
    // Harmony
    // ---------------------------------------------------------------------

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class Guidance_ObjectDB_Awake
    {
        private static void Postfix()
        {
            try { Guidance.OnObjectDB(); }
            catch (Exception e) { Plugin.Log.LogWarning($"{Guidance.Tag} 準備で落ちた: {e}"); }
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.EquipItem))]
    public static class Guidance_Humanoid_EquipItem
    {
        private static void Postfix(Humanoid __instance, bool __result)
        {
            if (!__result) return;
            try { Guidance.Check(__instance as Player, "装備"); }
            catch (Exception e) { Plugin.Log.LogWarning($"{Guidance.Tag} 装備の後で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.UnequipItem))]
    public static class Guidance_Humanoid_UnequipItem
    {
        private static void Postfix(Humanoid __instance)
        {
            try { Guidance.Check(__instance as Player, "外した"); }
            catch (Exception e) { Plugin.Log.LogWarning($"{Guidance.Tag} 外した後で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class Guidance_Player_OnSpawned
    {
        private static void Postfix(Player __instance)
        {
            try { Guidance.Check(__instance, "出現"); }
            catch (Exception e) { Plugin.Log.LogWarning($"{Guidance.Tag} 出現の後で落ちた: {e.Message}"); }
        }
    }

    /// <summary>RPC_DiscoverLocationResponse(long sender, string pinName, int pinType, Vector3 pos, bool showMap)。ピン名は2番目。</summary>
    [HarmonyPatch(typeof(Game), "RPC_DiscoverLocationResponse")]
    public static class Guidance_Game_RPC_DiscoverLocationResponse
    {
        private static void Postfix(string __1)
        {
            try { Guidance.OnResponse(__1); }
            catch (Exception e) { Plugin.Log.LogWarning($"{Guidance.Tag} 応答の後で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Localization), nameof(Localization.SetupLanguage))]
    public static class Guidance_Localization_SetupLanguage
    {
        private static void Postfix(Localization __instance, string language)
        {
            try { Guidance.AddWords(__instance, language); }
            catch (Exception e) { Plugin.Log.LogWarning($"{Guidance.Tag} 文言の差し込みで落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    public static class Terminal_InitTerminal_Guidance
    {
        private static void Postfix()
        {
            try { Guidance.InstallCommand(); }
            catch (Exception e) { Plugin.Log.LogWarning($"{Guidance.Tag} コマンドの追加で落ちた: {e.Message}"); }
        }
    }
}
