using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **最大品質縛り**（[V-174] §2① の「Q4縛り」を [V-176追記4] で読み替えたもの）。
    ///
    /// 狙い（作者）:「やっぱり下位装備の品質を上げる人いなくなるから。結局目的は過程を長くすることだし」。
    /// ⇒ **装備を素材に使うレシピでは、その装備が最大品質（Q4 など）でないと数えないし消さない。**
    ///
    /// 🔵 **なぜ「Q4 固定」ではなく `m_maxQuality` を読む形なのか**（[V-176追記4]）:
    ///   普通の素材（鉄・木など）は `m_maxQuality == 1` なので、この縛りは**何の影響も与えない**。
    ///   Q4 固定で縛ったときに詰んでいた 169 件（`CWS_Hot_Steel_Finished` ほか）は**構造的に消える**。
    ///   ⇒ 「装備だけを狙い撃ちする条件分岐」を書く必要すらない。
    ///
    /// 逆コンパイルで確認した土台（`ilspycmd -t Player` / `-t Inventory` / `-t InventoryGui`・1.0 実機 dll）:
    ///   ・`Player.HaveRequirementItems(Recipe, bool discover, int qualityLevel, int amount)` は
    ///     `for (int j = 1; j < m_maxQuality + 1; j++)` で**品質1〜最大を全部数えて一番多いものを採る**。
    ///     ＝ どれか1つの品質で足りれば作れてしまう。ここを締める。
    ///   ・`Player.ConsumeResources(Piece.Requirement[], int qualityLevel, int itemQuality = -1, int multiplier = 1)`
    ///     は `itemQuality` を**レシピ全体で1つ**しか取れない。素材ごとに最大品質が違うので引数では足りない。
    ///     ⇒ ここは**自分で先に消してから、その要求だけ配列から抜く**（バニラの処理は残りを見る）。
    ///
    /// 🔴 **`CraftFromContainers`（`aedenthorn.CraftFromContainers`・本番で enabled）が同じ2メソッドを触る。**
    ///   あちらは `HaveRequirementItems` の Postfix で**品質を問わず**（`CountItems(name, -1)`）
    ///   プレイヤー＋近くの箱を数えて `__result = true` にし、`ConsumeResources` は Prefix で
    ///   **丸ごと差し替えて**箱から `m_stack` を直接削る（`Inventory.RemoveItem` を通さない経路がある）。
    ///   ⇒ **箱を見ないで実装すると、縛りは箱経由で素通りする。** だからこのモジュールは
    ///   ①判定を CFC の**後**に締め直し（`Priority.Last`）②消費は CFC の**前**に横取りする（`Priority.First`）。
    ///
    /// 🔴 **fail-open の方針**: CFC が居るのに箱の一覧が取れなかったときは、
    ///   締めずに**警告を出して黙る**（締めると「箱に入れてあるのに作れない」になり、遊びが止まるため）。
    ///   黙ったことはログに必ず出す（「全部緑なのに壊れている」を作らないため・ModuleStatus.cs 参照）。
    /// </summary>
    internal static class MaxQualityLockConfig
    {
        private const string Section = "71_MaxQualityLock";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<int> MinMaxQuality;
        public static ConfigEntry<string> ExemptNames;
        public static ConfigEntry<bool> MarkInGui;

        public static void Bind(ConfigFile config)
        {
            // 2026-11-26 既定を false に（作者「沼に行く際、例えば剣術の戦猪装備はQ1でも次の騎士装備につなげられるようにしよう。これを、全部の装備軸と全段で適用。」）
            Enabled = config.Bind(Section, "Enabled", false,
                "最大品質縛り。素材に使う品が「品質を持つ品（装備）」のとき、" +
                "**最大品質のものだけ**を数え、最大品質のものだけを消す。" +
                "false ならバニラどおり（どの品質でも素材にできる）。");

            MinMaxQuality = config.Bind(Section, "MinMaxQuality", 2,
                new ConfigDescription(
                    "縛りの対象にする下限。素材の `m_maxQuality` がこの値以上のときだけ縛る。\n" +
                    "🔴 2 が既定。鉄・木などの普通の素材は `m_maxQuality == 1` なので対象外になり、" +
                    "「Q4 固定で縛ると 169 件が詰む」問題が起きない（[V-176追記4]）。",
                    new AcceptableValueRange<int>(2, 10)));

            ExemptNames = config.Bind(Section, "ExemptNames", "",
                "縛りから外す素材の名前トークン（`m_shared.m_name`。例 `$item_bronze`）。" +
                "`,` 区切り。導線が詰んだ素材を緊急避難させるための逃げ道。");

            MarkInGui = config.Bind(Section, "MarkInGui", true,
                "作業台の要求素材欄で、最大品質の在庫が足りないときに数字を赤く点滅させ、" +
                "説明に「最大品質のみ」を足す。🔴 これが無いと、" +
                "CraftFromContainers が『足りている』と白で出したまま作れない状態になる。");

            ServerConfig.Register("mqlOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("mqlMin", () => MinMaxQuality.Value.ToString());
            ServerConfig.Register("mqlEx", () => ExemptNames.Value ?? "");
        }

        public static bool On() => Enabled != null && ServerConfig.GetInt("mqlOn", Enabled.Value ? 1 : 0) == 1;

        public static int Min() => MinMaxQuality == null ? 2 : ServerConfig.GetInt("mqlMin", MinMaxQuality.Value);
    }

    /// <summary>`CraftFromContainers` への橋渡し。居なければ何もしない。</summary>
    internal static class ContainerBridge
    {
        public const string Guid = "aedenthorn.CraftFromContainers";

        private static bool _resolved;
        private static MethodInfo _getNearby;
        private static MethodInfo _containerSave;
        private static bool _warned;

        /// <summary>CFC が読み込まれているか。</summary>
        public static bool Present =>
            BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(Guid);

        /// <summary>箱の一覧が取れる状態か。取れないなら縛り自体を黙らせる（fail-open）。</summary>
        public static bool Usable
        {
            get
            {
                if (!Present) return true;      // 居ないなら箱を見る必要がない＝使える
                Resolve();
                return _getNearby != null;
            }
        }

        private static void Resolve()
        {
            if (_resolved) return;
            _resolved = true;
            try
            {
                // CraftFromContainers.CraftFromContainers.GetNearbyContainers(Vector3) : List<Container>
                Type t = AccessTools.TypeByName("CraftFromContainers.CraftFromContainers");
                if (t != null)
                    _getNearby = AccessTools.Method(t, "GetNearbyContainers", new[] { typeof(Vector3) });
                _containerSave = AccessTools.Method(typeof(Container), "Save");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim/最大品質縛り] CraftFromContainers の橋渡しに失敗: {e.Message}");
            }
            if (Present && _getNearby == null && !_warned)
            {
                _warned = true;
                Plugin.Log.LogError(
                    "[Everheim/最大品質縛り] 🔴 CraftFromContainers は入っているのに " +
                    "GetNearbyContainers が見つからない。**縛りを止める**（締めると箱の中身が使えなくなり遊びが止まるため）。" +
                    "CFC の版が変わった可能性がある。");
            }
        }

        /// <summary>近くの箱。CFC が居ないか取れなければ空。</summary>
        public static List<Container> Nearby(Vector3 center)
        {
            if (!Present) return null;
            Resolve();
            if (_getNearby == null) return null;
            try
            {
                return _getNearby.Invoke(null, new object[] { center }) as List<Container>;
            }
            catch (Exception e)
            {
                MaxQualityLockGuard.Report("GetNearbyContainers", e);
                return null;
            }
        }

        /// <summary>箱の中身を書き換えた後の保存（`Container.Save` は private）。</summary>
        public static void Save(Container c)
        {
            if (c == null) return;
            Resolve();
            try { _containerSave?.Invoke(c, new object[0]); }
            catch (Exception e) { MaxQualityLockGuard.Report("Container.Save", e); }
        }
    }

    internal static class MaxQualityLockGuard
    {
        private static readonly HashSet<string> Reported = new HashSet<string>();

        public static void Report(string where, Exception e)
        {
            if (Reported.Add(where))
                Plugin.Log.LogError($"[Everheim/最大品質縛り] {where} で例外（以後この箇所は記録しない）: {e}");
        }
    }

    internal static class MaxQualityLock
    {
        private static string _exemptRaw;
        private static HashSet<string> _exempt = new HashSet<string>();

        /// <summary>縛りが実際に働ける状態か。🔴 CFC が居るのに箱が取れないときは働かない。</summary>
        public static bool Active => (MaxQualityLockConfig.On() || ForceMax.Count > 0) && ContainerBridge.Usable;

        /// <summary>
        /// 全体の縛りが切れていても、最大品質だけを数える素材（要求の1つ1つ。参照で数える）。
        /// 2026-11-27 作者「ダークソードは鉄の剣の最高品質が必要にして。」「ほかの素材武器も同様。」
        /// 85_WeaponLines が表の requirements_contains の「M:a:p:max」で足す（V-707 で全体の縛りは切ったまま）。
        /// </summary>
        public static readonly HashSet<Piece.Requirement> ForceMax = new HashSet<Piece.Requirement>();

        private static HashSet<string> Exempt()
        {
            string raw = ServerConfig.GetString("mqlEx",
                MaxQualityLockConfig.ExemptNames != null ? MaxQualityLockConfig.ExemptNames.Value : "") ?? "";
            if (raw != _exemptRaw)
            {
                _exemptRaw = raw;
                _exempt = new HashSet<string>(
                    raw.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0));
            }
            return _exempt;
        }

        /// <summary>
        /// 品質を問わない素材（要求の1つ1つ。参照で数える）。2026-11-22 作者「青銅装備(Q1でもいい)とトロル装備(Q1でもいい)を融合して、トロル狩りの鎧を作れるようにする。」
        /// 125_BlackForestLines がトロル狩りの鎧の要求に足す。
        /// </summary>
        public static readonly HashSet<Piece.Requirement> AnyQuality = new HashSet<Piece.Requirement>();

        /// <summary>この要求は縛りの対象か。</summary>
        public static bool IsLocked(Piece.Requirement req)
        {
            if (req == null || req.m_resItem == null) return false;
            if (ForceMax.Contains(req)) return req.m_resItem.m_itemData.m_shared.m_maxQuality >= 2;
            if (!MaxQualityLockConfig.On()) return false;
            return !AnyQuality.Contains(req) && IsLocked(req.m_resItem.m_itemData.m_shared);
        }

        /// <summary>この素材は縛りの対象か（＝品質を持つ品か）。</summary>
        public static bool IsLocked(ItemDrop.ItemData.SharedData shared)
        {
            if (shared == null) return false;
            if (shared.m_maxQuality < MaxQualityLockConfig.Min()) return false;
            return !Exempt().Contains(shared.m_name);
        }

        /// <summary>
        /// バニラが「その要求を見ない」条件（`HaveRequirementItems` / `ConsumeResources` と同じ）。
        /// 強化台（upgrader）かどうかで要求が切り替わるため、ここを真似ないと数が合わない。
        /// </summary>
        public static bool Skipped(CraftingStation station, Piece.Requirement req)
        {
            if (req == null || !req.m_resItem) return true;
            if (station != null && station.m_upgrader != req.m_upgraderResource) return true;
            if (station == null && req.m_upgraderResource) return true;
            return false;
        }

        /// <summary>プレイヤーの持ち物＋（CFC が居れば）近くの箱の合計。`quality` が負なら品質を問わない。</summary>
        public static int CountEverywhere(Player player, string name, int quality)
        {
            if (player == null) return 0;
            int n = player.GetInventory().CountItems(name, quality);
            List<Container> nearby = ContainerBridge.Nearby(player.transform.position);
            if (nearby != null)
            {
                foreach (Container c in nearby)
                {
                    Inventory inv = c != null ? c.GetInventory() : null;
                    if (inv != null) n += inv.CountItems(name, quality);
                }
            }
            return n;
        }

        /// <summary>
        /// 締め直した判定。バニラ（＋CFC）が true と言った後にだけ呼ぶ。
        /// 縛り対象の素材は**最大品質のものだけ**を数え、それ以外は品質を問わず数える。
        /// </summary>
        public static bool StrictOk(Player player, Recipe recipe, int qualityLevel, int amount)
        {
            CraftingStation station = player.GetCurrentCraftingStation();
            bool onlyOne = recipe.m_requireOnlyOneIngredient;

            foreach (Piece.Requirement req in recipe.m_resources)
            {
                if (Skipped(station, req)) continue;

                ItemDrop.ItemData.SharedData shared = req.m_resItem.m_itemData.m_shared;
                int need = req.GetAmount(qualityLevel) * amount;
                if (need <= 0) continue;

                int q = IsLocked(req) ? shared.m_maxQuality : -1;
                int have = CountEverywhere(player, shared.m_name, q);

                if (onlyOne)
                {
                    if (have >= need) return true;
                }
                else if (have < need)
                {
                    FirstN.Log("mql_block", 5,
                        $"[Everheim/最大品質縛り] {recipe.name}: {shared.m_name} は最大品質(Q{shared.m_maxQuality}) " +
                        $"{have}/{need} で足りないので作らせない");
                    return false;
                }
            }
            return !onlyOne;
        }

        // ── 画面用の小さなキャッシュ（`SetupRequirement` は毎フレーム呼ばれる） ──
        private static readonly Dictionary<string, KeyValuePair<float, int>> _countCache =
            new Dictionary<string, KeyValuePair<float, int>>();

        /// <summary>0.25 秒だけ数を持ち回す版の <see cref="CountEverywhere"/>。画面表示専用。</summary>
        public static int CountCached(Player player, string name, int quality)
        {
            string key = name + "#" + quality;
            KeyValuePair<float, int> hit;
            if (_countCache.TryGetValue(key, out hit) && Time.time - hit.Key < 0.25f)
                return hit.Value;
            int n = CountEverywhere(player, name, quality);
            _countCache[key] = new KeyValuePair<float, int>(Time.time, n);
            return n;
        }

        /// <summary>
        /// 縛り対象の素材を**自分で先に消す**。消しきれた要求だけを返す（呼び側が配列から抜く）。
        /// 🔴 消しきれないものには**手を出さない**（部分的に消えると二重消費になる）。
        /// </summary>
        public static HashSet<Piece.Requirement> ConsumeLocked(
            Player player, Piece.Requirement[] requirements, int qualityLevel, int multiplier)
        {
            CraftingStation station = player.GetCurrentCraftingStation();
            var handled = new HashSet<Piece.Requirement>();

            foreach (Piece.Requirement req in requirements)
            {
                if (Skipped(station, req)) continue;

                ItemDrop.ItemData.SharedData shared = req.m_resItem.m_itemData.m_shared;
                if (!IsLocked(req)) continue;

                int need = req.GetAmount(qualityLevel) * multiplier;
                if (need <= 0) continue;

                int q = shared.m_maxQuality;
                // 先に「足りるか」を確かめてから消す（途中で足りなくなる消し方をしない）。
                if (CountEverywhere(player, shared.m_name, q) < need) continue;

                int left = need;

                Inventory own = player.GetInventory();
                int fromOwn = Mathf.Min(own.CountItems(shared.m_name, q), left);
                if (fromOwn > 0)
                {
                    // 🔴 GearTweaks の `RemoveGearGently`（装備していない→付呪なし→★の低い順）が
                    //    この呼び出しに乗る。品質の条件はあちらも尊重する（[V-164]）。
                    own.RemoveItem(shared.m_name, fromOwn, q);
                    left -= fromOwn;
                }

                if (left > 0)
                {
                    List<Container> nearby = ContainerBridge.Nearby(player.transform.position);
                    if (nearby != null)
                    {
                        foreach (Container c in nearby)
                        {
                            if (left <= 0) break;
                            Inventory inv = c != null ? c.GetInventory() : null;
                            if (inv == null) continue;
                            int take = Mathf.Min(inv.CountItems(shared.m_name, q), left);
                            if (take <= 0) continue;
                            inv.RemoveItem(shared.m_name, take, q);
                            ContainerBridge.Save(c);
                            left -= take;
                        }
                    }
                }

                // 🔴 消しきれなくても「自分が担当した」ことにする。
                //    ここで handled から外すと、**既に消した分に加えてバニラがもう一度満額を消す**
                //    ＝二重消費になる。直前に CountEverywhere >= need を確かめているので普通は起きないが、
                //    起きたときに損をするのはプレイヤーなので、取りこぼす側へ倒す。
                handled.Add(req);
                if (left > 0)
                {
                    Plugin.Log.LogWarning(
                        $"[Everheim/最大品質縛り] 🔴 {shared.m_name} を {need - left}/{need} しか消せなかった" +
                        "（数えた直後に在庫が変わった）。残りは請求しない（二重消費を避けるため）。");
                }
                else
                {
                    FirstN.Log("mql_consume", 5,
                        $"[Everheim/最大品質縛り] {shared.m_name} を最大品質(Q{q}) で {need} 消費した");
                }
            }
            return handled;
        }
    }

    // ── 判定を締め直す。🔴 CraftFromContainers の Postfix より**後**に走らせる ──
    [HarmonyPatch(typeof(Player), "HaveRequirementItems",
        new[] { typeof(Recipe), typeof(bool), typeof(int), typeof(int) })]
    public static class MaxQualityLock_Player_HaveRequirementItems
    {
        [HarmonyPriority(Priority.Last)]
        [HarmonyAfter(ContainerBridge.Guid)]
        private static void Postfix(Player __instance, ref bool __result,
            Recipe piece, bool discover, int qualityLevel, int amount)
        {
            try
            {
                // discover は「素材を知っているか」の判定でレシピ一覧の表示に使われる。
                // ここを締めるとレシピが隠れてしまうので触らない（在庫の話ではない）。
                if (!__result || discover || piece == null || piece.m_resources == null) return;
                if (!MaxQualityLock.Active) return;

                if (!MaxQualityLock.StrictOk(__instance, piece, qualityLevel, amount))
                    __result = false;
            }
            catch (Exception e)
            {
                MaxQualityLockGuard.Report("Player.HaveRequirementItems", e);
            }
        }
    }

    // ── 消費を横取りする。🔴 CraftFromContainers の Prefix（差し替え）より**先**に走らせる ──
    // 🔴 Everheim の箱（BoxCraft_ConsumeResources・優先度 Normal）の前置きより**後**に走らせる（2026-11-19）。
    //    箱の文脈の中なら、手持ちの数え方と RemoveItem が品質つきで近くの箱まで届く。先に走ると、箱にある最大品質を
    //    判定では数えたのに消費では見えず、手持ちの低い品質をバニラに抜かれていた。
    [HarmonyPatch(typeof(Player), nameof(Player.ConsumeResources))]
    public static class MaxQualityLock_Player_ConsumeResources
    {
        [HarmonyPriority(Priority.Low)]
        [HarmonyBefore(ContainerBridge.Guid)]
        private static void Prefix(Player __instance, ref Piece.Requirement[] requirements,
            int qualityLevel, int itemQuality, int multiplier)
        {
            try
            {
                if (requirements == null || requirements.Length == 0) return;
                if (!MaxQualityLock.Active) return;
                // 呼び側が品質を指定しているなら、その意図を上書きしない。
                if (itemQuality >= 0) return;

                HashSet<Piece.Requirement> handled =
                    MaxQualityLock.ConsumeLocked(__instance, requirements, qualityLevel, multiplier);
                if (handled.Count == 0) return;

                // 🔴 レシピが持っている配列そのものを書き換えない（レシピが壊れる）。差し替える。
                requirements = requirements.Where(r => !handled.Contains(r)).ToArray();
            }
            catch (Exception e)
            {
                MaxQualityLockGuard.Report("Player.ConsumeResources", e);
            }
        }
    }

    // ── 作業台の要求素材欄。「足りているのに作れない」を画面で分かるようにする ──
    [HarmonyPatch(typeof(InventoryGui), nameof(InventoryGui.SetupRequirement))]
    public static class MaxQualityLock_InventoryGui_SetupRequirement
    {
        private static readonly Dictionary<Type, PropertyInfo> _colorProps = new Dictionary<Type, PropertyInfo>();

        private static PropertyInfo ColorSetter(Type t)
        {
            PropertyInfo pi;
            if (_colorProps.TryGetValue(t, out pi)) return pi;
            pi = t.GetProperty("color", typeof(Color));
            if (pi != null && !pi.CanWrite) pi = null;
            _colorProps[t] = pi;
            return pi;
        }

        [HarmonyPriority(Priority.Last)]
        [HarmonyAfter(ContainerBridge.Guid)]
        private static void Postfix(Transform elementRoot, Piece.Requirement req, Player player,
            bool craft, int quality, int craftMultiplier)
        {
            try
            {
                if (!MaxQualityLock.Active) return;
                if (MaxQualityLockConfig.MarkInGui == null || !MaxQualityLockConfig.MarkInGui.Value) return;
                if (player == null || req == null || !req.m_resItem) return;

                ItemDrop.ItemData.SharedData shared = req.m_resItem.m_itemData.m_shared;
                if (!MaxQualityLock.IsLocked(req)) return;

                int need = req.GetAmount(quality) * craftMultiplier;
                if (need <= 0) return;

                // 🔴 ここは作業台を開いている間**毎フレーム**呼ばれる（CFC も同じ場所で箱を数えている）。
                //    箱の走査を毎フレームやらせないため、0.25 秒だけ数を持ち回す。
                int have = MaxQualityLock.CountCached(player, shared.m_name, shared.m_maxQuality);

                var tip = elementRoot.GetComponent<UITooltip>();
                if (tip != null && !tip.m_text.Contains("★"))
                    tip.m_text = tip.m_text + $"\n★ 最大品質（Q{shared.m_maxQuality}）のものだけ使える：{have}/{need}";

                if (have >= need) return;

                Transform amount = elementRoot.Find("res_amount");
                if (amount == null) return;
                // 🔴 TextMeshPro を参照に足さない（ビルドの表面を増やさない）。`color` を持つ部品を反射で探す。
                Color blink = (Mathf.Sin(Time.time * 10f) > 0f) ? Color.red : Color.white;
                foreach (Component c in amount.GetComponents<Component>())
                {
                    if (c == null) continue;
                    PropertyInfo pi = ColorSetter(c.GetType());
                    if (pi == null) continue;
                    pi.SetValue(c, blink, null);
                    break;
                }
            }
            catch (Exception e)
            {
                MaxQualityLockGuard.Report("InventoryGui.SetupRequirement", e);
            }
        }
    }

    // ── 起動時の1行（「ログに出ていない＝検査できない」を作らない） ──
    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class MaxQualityLock_ObjectDB_Awake
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ObjectDB __instance)
        {
            try
            {
                if (MaxQualityLockConfig.Enabled == null) return;
                int n = 0;
                if (__instance != null && __instance.m_items != null)
                {
                    foreach (GameObject go in __instance.m_items)
                    {
                        if (go == null) continue;
                        ItemDrop drop = go.GetComponent<ItemDrop>();
                        if (drop == null || drop.m_itemData == null || drop.m_itemData.m_shared == null) continue;
                        if (drop.m_itemData.m_shared.m_maxQuality >= MaxQualityLockConfig.Min()) n++;
                    }
                }
                Plugin.Log.LogInfo(
                    $"[Everheim] 71_MaxQualityLock 有効={MaxQualityLock.Active} " +
                    $"下限 m_maxQuality>={MaxQualityLockConfig.Min()} 対象になりうる品 {n} 件 " +
                    $"CraftFromContainers={(ContainerBridge.Present ? (ContainerBridge.Usable ? "同居（箱も縛る）" : "🔴 同居だが箱を取れず縛りを停止") : "無し")}");
            }
            catch (Exception e)
            {
                MaxQualityLockGuard.Report("ObjectDB.Awake", e);
            }
        }
    }
}
