using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ドヴェルグとの取引（docs/design/dvergr_standing.md §2・§4）。**バニラの取引画面（StoreGui）をそのまま使う。**
    ///
    /// ## 画面の中身
    ///
    /// | 並ぶもの | 作り |
    /// |---|---|
    /// | 売り物 | `ShopItems` のうち、いまの信用の段階で買えるもの。🔴 **値段はコインではなく「その拠点が欲しがる素材×個数」**。持っていればその場で交換成立（[V-189]） |
    /// | サービス | 霧の地図・休む・魔術師を雇う・詫び金・仲間の詫び金の肩代わり |
    /// | 依頼 | その拠点の依頼（受ける／途中経過／納める／やめる）。値段 0 の行として並べる |
    /// | 売る（右下のボタン） | 🔴 **ドヴェルグの店では使わない**（素材→コイン→品物の回り道をやめた・[V-189]） |
    ///
    /// 🔴 1.0 の StoreGui は **prefab を持たない行**（`m_name`・`m_tooltip`・`m_icon` だけ）を描ける
    ///    （バニラのプレイヤーキー商品のため）。サービスと依頼はこれで出し、購入ボタンの処理だけ横取りする。
    ///
    /// ## ハルドール・ヒルディル
    ///
    /// ★が付いているとき、2人の店にも「ドヴェルグへの詫び金を託す」が並ぶ（★4 で全拠点が敵になっても詫びられる逃げ道）。
    /// </summary>
    internal static class DvergrTrade
    {
        public static readonly HashSet<Trader> Proxies = new HashSet<Trader>();

        private enum Service { None, Barter, Map, Rest, Hire, Atone, AtoneFor, ReqAccept, ReqProgress, ReqTurnIn, ReqAbandon }

        private sealed class Entry
        {
            public Service Kind;
            public long TargetPlayer;
            public DvergrAgent Agent;
            // 物々交換の行だけ使う
            public ItemDrop Item;
            public int Stack;
            public ItemDrop Material;
            public int MaterialAmount;
            public int Value;   // コイン換算の価値（信用の加算に使う）
            public string StockKey;   // 在庫を数える鍵（拠点/品）。空なら数えない
            public int StockLimit;    // 1人1日の上限（0 以下は無制限）
        }

        private static readonly Dictionary<Trader.TradeItem, Entry> _entries = new Dictionary<Trader.TradeItem, Entry>();
        private static DvergrAgent _current;
        private static string _currentKey = "";
        private static Trader.TradeItem _vendorRow;

        public static int Markup(int price, int stars)
        {
            if (price <= 0 || stars <= 0) return price;
            float m = ServerConfig.GetFloat("dvMarkup", DvergrConfig.WantedPriceMarkup.Value);
            return Mathf.CeilToInt(price * (1f + m * stars));
        }

        public static bool IsProxy(Trader t) => t != null && Proxies.Contains(t);

        // ── 画面を開く ──

        public static void Open(DvergrAgent agent, Player p)
        {
            if (StoreGui.instance == null) return;
            _current = agent;
            DvergrWard ward = DvergrWard.Nearest(agent.transform.position, 60f);
            _currentKey = ward != null ? ward.Key : "";
            Trader tr = agent.Proxy();
            Rebuild(tr, agent, p);
            StoreGui.instance.Show(tr);

            int tier = DvergrTier.Current;
            string greet;
            switch (tier)
            {
                case DvergrTier.Shunned: greet = "……おまえと取引する気は無い。頼みごとなら聞いてやる。"; break;
                case DvergrTier.Stranger: greet = "よそ者か。見るだけならタダだ。"; break;
                case DvergrTier.Acquaintance: greet = "おう、おまえか。地図なら分けてやれるぞ。"; break;
                case DvergrTier.Partner: greet = "取引相手だ、歓迎する。抽出機も出せる。"; break;
                default: greet = "盟友よ、何でも言え。"; break;
            }
            DvergrUtil.Say(agent.Character, greet);
            DvergrUtil.Msg("欲しがる品: " + WantsText(_currentKey), MessageHud.MessageType.TopLeft);
            string sp = SpecialtyText(_currentKey);
            if (sp.Length > 0) DvergrUtil.Msg("特産: " + sp, MessageHud.MessageType.TopLeft);
        }

        /// <summary>
        /// 🔴 自分の行の印（2026-12-05）。バニラの購入ボタンは「持ち物に空きマスがある」か
        /// 「m_incrementKey が空でなく m_prefab が無い行」でないと押せない（StoreGui.UpdateBuyButton を逆コンパイルで確認）。
        /// 印が無かった間は、持ち物が満杯だと物々交換・地図・詫び金・依頼のどれも押せなかった。
        /// 購入の処理は TryHandleBuy が全部横取りするので、バニラの「キーを増やす」処理には届かない。
        /// </summary>
        public const string RowKey = "evdv_row";

        public static bool IsOurRow(Trader.TradeItem item) => item != null && _entries.ContainsKey(item);

        private static Trader.TradeItem Row(string name, string tooltip, Sprite icon, int price)
        {
            return new Trader.TradeItem
            {
                m_prefab = null,
                m_name = name,
                m_tooltip = tooltip ?? "",
                m_icon = icon,
                m_price = Mathf.Max(0, price),
                m_stack = 1,
                m_requiredGlobalKey = "",
                m_buyKey = "",
                m_incrementKey = RowKey,
                m_buyPlayerEffects = new EffectList(),
            };
        }

        private static ItemDrop ItemOf(string prefab)
        {
            if (ObjectDB.instance == null || string.IsNullOrEmpty(prefab)) return null;
            GameObject go = ObjectDB.instance.GetItemPrefab(prefab);
            return go != null ? go.GetComponent<ItemDrop>() : null;
        }

        private static Sprite IconOf(string prefab)
        {
            if (ObjectDB.instance == null || string.IsNullOrEmpty(prefab)) return null;
            GameObject go = ObjectDB.instance.GetItemPrefab(prefab);
            ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
            Sprite[] icons = d != null ? d.m_itemData.m_shared.m_icons : null;
            return icons != null && icons.Length > 0 ? icons[0] : null;
        }

        private static void Rebuild(Trader tr, DvergrAgent agent, Player p)
        {
            _entries.Clear();
            tr.m_items.Clear();
            int tier = DvergrTier.Current;
            int stars = DvergrWanted.StarsOf(p);

            // ── 売り物（物々交換）──
            // 🔴 値段は「この拠点が欲しがる素材×個数」。ShopItems の値段はコイン換算の価値で、
            //    素材1個の値打ち（拠点ごとの相場）で割って個数にする。どの素材を求めるかは拠点と品目で決まる（全員同じ）。
            if (tier >= DvergrTier.Stranger && ObjectDB.instance != null)
            {
                var wants = new List<KeyValuePair<string, int>>(Wants(_currentKey));
                string raw = ServerConfig.GetString("dvShop", DvergrConfig.ShopItems.Value);
                foreach (string entry in raw.Split(','))
                {
                    string[] a = entry.Split(':');
                    if (a.Length < 4 || wants.Count == 0) continue;
                    int stack, value, need;
                    if (!int.TryParse(a[1], out stack) || !int.TryParse(a[2], out value) || !int.TryParse(a[3], out need)) continue;
                    if (need > tier) continue;
                    if (value < 0)
                    {
                        int[] ext = DvergrConfig.ExtPrices;
                        value = tier < ext.Length ? ext[tier] : 0;
                        if (value <= 0) continue;
                    }
                    string prefab = a[0].Trim();
                    ItemDrop d = ItemOf(prefab);
                    if (d == null)
                    {
                        FirstN.Log("Dvergr.shop." + prefab, 1, $"[Everheim][Dvergr] 売り物の prefab が無い: {prefab}");
                        continue;
                    }
                    // 高い品（価値 300 以上）は、欲しがる素材のうち一番値打ちの高いもので求める。
                    // 安い素材で求めると抽出機（2500）が黒大理石 800 個のような数になるため。
                    KeyValuePair<string, int> want = wants[(int)((uint)(_currentKey + "/" + prefab).GetStableHashCode() % (uint)wants.Count)];
                    if (value >= 300)
                        foreach (var w in wants)
                            if (w.Value > want.Value) want = w;
                    ItemDrop mat = ItemOf(want.Key);
                    if (mat == null) continue;
                    int amount = DvergrMarketRules.Amount(Markup(value, stars), want.Value);
                    int have = p.GetInventory().CountItems(mat.m_itemData.m_shared.m_name);
                    string itemName = Localization.instance.Localize(d.m_itemData.m_shared.m_name) + (stack > 1 ? " x" + stack : "");
                    string matName = Localization.instance.Localize(mat.m_itemData.m_shared.m_name);
                    string sk = DvergrMarketRules.StockKey(_currentKey, prefab);
                    int glimit = ServerConfig.GetInt("dvGdS", DvergrConfig.GoodsDailyStock.Value);
                    string label = $"{itemName}　⇄　{matName}×{amount}" + (have < amount ? $"（{have}/{amount}）" : "") + StockText(p, sk, glimit);
                    Trader.TradeItem row = Row(label,
                        $"{matName}を {amount} 個渡すと、{itemName} と交換してくれる。\n\n" + d.m_itemData.GetTooltip(stack),
                        IconOf(prefab), 0);
                    tr.m_items.Add(row);
                    _entries[row] = new Entry
                    {
                        Kind = Service.Barter, Agent = agent, Item = d, Stack = Mathf.Max(1, stack),
                        Material = mat, MaterialAmount = amount, Value = value, StockKey = sk, StockLimit = glimit,
                    };
                }

                // ── 特産（この拠点が欲しがらない素材を、安い束で出す）──
                AddSpecialtyRows(tr, p, agent, wants, stars);
            }

            // ── サービス ──
            if (tier >= DvergrTier.Acquaintance)
                Add(tr, Row("霧の地図", $"このあたり（半径 {ServerConfig.GetFloat("dvMapR", DvergrConfig.MapRadius.Value):0}m）の地図を見せてもらう。", IconOf("Demister"),
                    Markup(ServerConfig.GetInt("dvMap", DvergrConfig.MapPrice.Value), stars)), Service.Map, agent);
            if (tier >= DvergrTier.Partner)
                Add(tr, Row("拠点で休む", "ドヴェルグの寝床を借りる。休息の効果が付く。", IconOf("Bed") ?? IconOf("MeadTasty"),
                    Markup(ServerConfig.GetInt("dvRest", DvergrConfig.RestPrice.Value), stars)), Service.Rest, agent);
            if (tier >= DvergrTier.Ally)
                Add(tr, Row("魔術師を雇う", $"ドヴェルグの魔術師が {ServerConfig.GetFloat("dvHireM", DvergrConfig.HireMinutes.Value):0} 分付いてくる。", IconOf("TrophyDvergr"),
                    Markup(ServerConfig.GetInt("dvHire", DvergrConfig.HirePrice.Value), stars)), Service.Hire, agent);

            AddAtonement(tr, p, agent);
            AddRequestRows(tr, p, agent);
        }

        private static void Add(Trader tr, Trader.TradeItem row, Service kind, DvergrAgent agent, long target = 0L)
        {
            tr.m_items.Add(row);
            _entries[row] = new Entry { Kind = kind, Agent = agent, TargetPlayer = target };
        }

        private static void AddAtonement(Trader tr, Player p, DvergrAgent agent)
        {
            int own = DvergrWanted.PointsOf(p);
            if (own > 0)
                Add(tr, Row($"詫び金を払う {DvergrWanted.StarText(DvergrWanted.StarsOf(p))}",
                    "自分の手配を解いてもらう（信用は戻らない）。", IconOf("Coins"), DvergrWanted.AtonementCost(own)), Service.Atone, agent);
            foreach (Player other in Player.GetAllPlayers())
            {
                if (other == null || other == p || Vector3.Distance(other.transform.position, p.transform.position) > 15f) continue;
                int pts = DvergrWanted.PointsOf(other);
                if (pts <= 0) continue;
                Add(tr, Row($"{other.GetPlayerName()} の詫び金を肩代わり {DvergrWanted.StarText(DvergrWanted.StarsOf(other))}",
                    "仲間の手配を代わりに解いてもらう。", IconOf("Coins"), DvergrWanted.AtonementCost(pts)), Service.AtoneFor, agent, other.GetPlayerID());
            }
        }

        private static void AddRequestRows(Trader tr, Player p, DvergrAgent agent)
        {
            if (agent == null || string.IsNullOrEmpty(_currentKey)) return;
            DvergrRequests.Def here = DvergrRequests.For(_currentKey);
            DvergrRequests.Active act = DvergrRequests.Current;
            if (act == null)
            {
                if (here != null)
                    Add(tr, Row("依頼を受ける: " + here.Text, $"報酬 {here.Reward} コイン・信用が上がる。", here.Icon, 0), Service.ReqAccept, agent);
                else
                    Add(tr, Row("依頼を確かめている……", "拠点の依頼板をサーバーに問い合わせている。少し待ってから開き直す。", IconOf("DvergerCirclet"), 0), Service.None, agent);
                return;
            }
            if (act.Key != _currentKey)
            {
                Add(tr, Row("いまの依頼をやめる: " + act.Def.Text, "別の拠点で受けた依頼。やめるとこの拠点の依頼を受けられる。", act.Def.Icon, 0), Service.ReqAbandon, agent);
                return;
            }
            if (DvergrRequests.IsStale(act))
            {
                Add(tr, Row("依頼は他の者が済ませた（やめる）", "同じ依頼を先に誰かが納めた。", act.Def.Icon, 0), Service.ReqAbandon, agent);
                return;
            }
            if (DvergrRequests.IsComplete(act, p))
                Add(tr, Row("依頼を納める: " + act.Def.Text, $"報酬 {act.Def.Reward} コイン。", act.Def.Icon, 0), Service.ReqTurnIn, agent);
            else
            {
                Add(tr, Row($"依頼の途中: {act.Def.Text}（{DvergrRequests.Progress(act, p)}/{act.Def.Count}）", "", act.Def.Icon, 0), Service.ReqProgress, agent);
                Add(tr, Row("依頼をやめる", "", act.Def.Icon, 0), Service.ReqAbandon, agent);
            }
        }

        /// <summary>ハルドール・ヒルディルの店に「詫び金を託す」を並べる。</summary>
        public static void AppendToVanillaTrader(Trader tr, List<Trader.TradeItem> items)
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            int own = DvergrWanted.PointsOf(p);
            if (own <= 0) return;
            string name = $"ドヴェルグへの詫び金を託す {DvergrWanted.StarText(DvergrWanted.StarsOf(p))}";
            int cost = DvergrWanted.AtonementCost(own);
            // 🔴 GetAvailableItems は画面の更新のたびに呼ばれ、StoreGui は選んだ行を**参照の一致**で探す。
            //    毎回作り直すと「選んだ行」と「登録した行」がずれて、購入ボタンが素通りになる。内容が同じなら同じ行を返す。
            if (_vendorRow == null || _vendorRow.m_name != name || _vendorRow.m_price != cost)
            {
                if (_vendorRow != null) _entries.Remove(_vendorRow);
                _vendorRow = Row(name, "ドヴェルグに話を付けてもらう。手配が解ける（信用は戻らない）。", IconOf("Coins"), cost);
            }
            // ドヴェルグの店を開くと Rebuild が記録を消すので、使い回すときも毎回登録し直す。
            _entries[_vendorRow] = new Entry { Kind = Service.Atone };
            items.Add(_vendorRow);
        }

        // ── 購入ボタン（サービスと依頼の行だけ横取り）──

        public static bool TryHandleBuy(StoreGui gui, Trader.TradeItem item, Trader trader)
        {
            Entry e;
            if (item == null || !_entries.TryGetValue(item, out e)) return false;
            Player p = Player.m_localPlayer;
            if (p == null) return true;
            if (item.m_price > DvergrUtil.CountCoins(p)) return true;
            Character talker = e.Agent != null ? e.Agent.Character : null;

            bool ok = false;
            switch (e.Kind)
            {
                case Service.Barter:
                    DoBarter(p, talker, e);
                    Refresh(gui, trader, p);
                    return true;
                case Service.Map: ok = DoMap(p, talker); break;
                case Service.Rest: ok = DoRest(p, talker); break;
                case Service.Hire: ok = DoHire(p, talker); break;
                case Service.Atone:
                    // 🔴 詫び金は Atone の中でコインを払う（下で二重に引かない）
                    DvergrWanted.Atone(p, p, talker);
                    Refresh(gui, trader, p);
                    return true;
                case Service.AtoneFor:
                {
                    Player other = null;
                    foreach (Player q in Player.GetAllPlayers())
                        if (q != null && q.GetPlayerID() == e.TargetPlayer) other = q;
                    if (other != null) DvergrWanted.Atone(p, other, talker);
                    Refresh(gui, trader, p);
                    return true;
                }
                case Service.ReqAccept: DvergrRequests.Accept(_currentKey, p, talker); break;
                case Service.ReqTurnIn: DvergrRequests.TurnIn(p, talker); break;
                case Service.ReqAbandon: DvergrRequests.Abandon(p); break;
                case Service.ReqProgress:
                    if (DvergrRequests.Current != null)
                        DvergrUtil.Say(talker, DvergrRequests.Current.Def.Kind == "kill" ? "まだ片付いていないようだな。" : "数が揃ったら持ってこい。");
                    break;
            }
            if (ok && item.m_price > 0)
            {
                DvergrUtil.PayCoins(p, item.m_price);
                gui.m_buyEffects.Create(gui.transform.position, Quaternion.identity);
            }
            Refresh(gui, trader, p);
            return true;
        }

        private static readonly System.Reflection.MethodInfo FillList = AccessTools.Method(typeof(StoreGui), "FillList");

        private static void Refresh(StoreGui gui, Trader trader, Player p)
        {
            if (IsProxy(trader) && _current != null) Rebuild(trader, _current, p);
            try { FillList?.Invoke(gui, null); } catch { }
        }

        /// <summary>物々交換。求められた素材を持っていれば交渉成立（ハルドールの「持っていれば買える」と同じ手触り）。</summary>
        private static void DoBarter(Player p, Character talker, Entry e)
        {
            Inventory inv = p.GetInventory();
            if (e.StockLimit > 0 && DvergrMarketRules.Remaining(e.StockLimit, Bought(p, e.StockKey)) <= 0)
            {
                DvergrUtil.Say(talker, "今日の分はもう無い。明日また来い。");
                return;
            }
            string matName = e.Material.m_itemData.m_shared.m_name;
            int have = inv.CountItems(matName);
            if (have < e.MaterialAmount)
            {
                DvergrUtil.Say(talker, $"それじゃ足りん。{Localization.instance.Localize(matName)}が {e.MaterialAmount} 要る。");
                return;
            }
            // 先に品物を入れてみて、入らなければ素材を取らない（持ち物がいっぱいのとき）
            ItemDrop.ItemData added = inv.AddItem(e.Item.gameObject.name, e.Stack, e.Item.m_itemData.m_quality, e.Item.m_itemData.m_variant, 0L, "", false);
            if (added == null)
            {
                DvergrUtil.Msg("持ち物がいっぱいで受け取れない", MessageHud.MessageType.TopLeft);
                return;
            }
            inv.RemoveItem(matName, e.MaterialAmount);
            CountBought(p, e.StockKey);
            if (StoreGui.instance != null) StoreGui.instance.m_buyEffects.Create(p.transform.position, Quaternion.identity);
            p.ShowPickupMessage(e.Item.m_itemData, e.Stack);
            DvergrUtil.Say(talker, "交渉成立だ。");
            // 交換した品の価値ぶん信用が上がる（1人1日の上限あり＝SaleCreditDailyCap）
            ZRoutedRpc.instance?.InvokeRoutedRPC(DvergrRpc.SaleCredit, p.GetPlayerID(), e.Value);
        }

        private static bool DoMap(Player p, Character talker)
        {
            Minimap mm = Minimap.instance;
            System.Reflection.MethodInfo explore = AccessTools.Method(typeof(Minimap), "Explore", new[] { typeof(Vector3), typeof(float) });
            if (mm == null || explore == null) return false;
            float r = ServerConfig.GetFloat("dvMapR", DvergrConfig.MapRadius.Value);
            explore.Invoke(mm, new object[] { p.transform.position, r });
            DvergrUtil.Say(talker, "ほれ、この辺りの地図だ。霧に呑まれるなよ。");
            DvergrUtil.Msg("霧の地図を見せてもらった（地図が明かされた）", MessageHud.MessageType.TopLeft);
            return true;
        }

        private static bool DoRest(Player p, Character talker)
        {
            p.GetSEMan().AddStatusEffect(SEMan.s_statusEffectRested, true);
            DvergrUtil.Say(talker, "ゆっくりしていけ。ここは安全だ。");
            return true;
        }

        private static bool DoHire(Player p, Character talker)
        {
            string name = ServerConfig.GetString("dvHireP", DvergrConfig.HirePrefab.Value);
            GameObject prefab = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(name) : null;
            if (prefab == null)
            {
                Plugin.Log.LogWarning($"[Everheim][Dvergr] 雇う魔術師の prefab が無い: {name}");
                return false;
            }
            Vector3 pos = DvergrUtil.Ground(p.transform.position - p.transform.forward * 2f + p.transform.right * 1.5f);
            GameObject go = UnityEngine.Object.Instantiate(prefab, pos, p.transform.rotation);
            Character c = go.GetComponent<Character>();
            ZDO z = DvergrUtil.Zdo(c);
            if (z != null)
            {
                double now = ZNet.instance != null ? ZNet.instance.GetTimeSeconds() : 0d;
                z.Set(DvergrWanted.ZHiredBy, p.GetPlayerID());
                z.Set(DvergrAgent.ZHireExpire, (long)(now + ServerConfig.GetFloat("dvHireM", DvergrConfig.HireMinutes.Value) * 60f));
            }
            MonsterAI ai = go.GetComponent<MonsterAI>();
            if (ai != null) ai.SetFollowTarget(p.gameObject);
            DvergrUtil.Say(talker, "腕の立つのを付けてやる。");
            if (c != null) DvergrUtil.Say(c, "よろしく頼む、盟友。");
            return true;
        }

        // ── 売る（拠点ごとの買い取り）──

        private static string _wantsRaw;

        /// <summary>ゲーム内の今日（相場と在庫の日）。全員で同じ。</summary>
        public static int Today
        {
            get
            {
                if (EnvMan.instance != null && ZNet.instance != null) return EnvMan.instance.GetDay(ZNet.instance.GetTimeSeconds());
                return 0;
            }
        }

        private static readonly Dictionary<string, DvergrMarketRules.Market> _marketCache = new Dictionary<string, DvergrMarketRules.Market>();

        /// <summary>🔴 拠点の市場（欲しがる素材と今日の相場・特産）。拠点の鍵と日から決まる（全員で同じになる）。</summary>
        public static DvergrMarketRules.Market MarketOf(string key, int day)
        {
            string raw = ServerConfig.GetString("dvBuy", DvergrConfig.BuyPrices.Value) + "#" + ServerConfig.GetInt("dvWants", DvergrConfig.WantsPerSettlement.Value)
                         + "#" + ServerConfig.GetInt("dvSpN", DvergrConfig.SpecialtyCount.Value) + "#" + ServerConfig.GetString("dvSwing", DvergrConfig.DailySwing.Value);
            if (raw != _wantsRaw) { _wantsRaw = raw; _marketCache.Clear(); }
            string ck = (key ?? "") + "@" + day.ToString(CultureInfo.InvariantCulture);
            DvergrMarketRules.Market m;
            if (_marketCache.TryGetValue(ck, out m)) return m;
            if (_marketCache.Count > 256) _marketCache.Clear();
            float[] sw = DvergrConfig.Floats(ServerConfig.GetString("dvSwing", DvergrConfig.DailySwing.Value), new[] { 0.75f, 1.35f });
            m = DvergrMarketRules.Build(key ?? "", (key ?? "").GetStableHashCode(),
                DvergrMarketRules.ParsePrices(ServerConfig.GetString("dvBuy", DvergrConfig.BuyPrices.Value)),
                ServerConfig.GetInt("dvWants", DvergrConfig.WantsPerSettlement.Value),
                ServerConfig.GetInt("dvSpN", DvergrConfig.SpecialtyCount.Value),
                day, sw.Length > 0 ? sw[0] : 1f, sw.Length > 1 ? sw[1] : 1f);
            _marketCache[ck] = m;
            return m;
        }

        /// <summary>その拠点が欲しがる品（prefab → 今日の1個の値打ち）。</summary>
        public static Dictionary<string, int> Wants(string key)
        {
            var w = new Dictionary<string, int>();
            foreach (var mt in MarketOf(key, Today).Wants) w[mt.Prefab] = mt.Value;
            return w;
        }

        private static string NameOf(string prefab)
        {
            GameObject go = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(prefab) : null;
            ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
            return d != null ? Localization.instance.Localize(d.m_itemData.m_shared.m_name) : prefab;
        }

        /// <summary>欲しがる品と今日の値打ち（昨日より上がった↑・下がった↓）。</summary>
        public static string WantsText(string key)
        {
            int day = Today;
            var y = new Dictionary<string, int>();
            foreach (var mt in MarketOf(key, day - 1).Wants) y[mt.Prefab] = mt.Value;
            var parts = new List<string>();
            foreach (var mt in MarketOf(key, day).Wants)
            {
                int yv;
                parts.Add(NameOf(mt.Prefab) + " " + mt.Value + (y.TryGetValue(mt.Prefab, out yv) ? DvergrMarketRules.Trend(mt.Value, yv) : ""));
            }
            return string.Join("・", parts.ToArray());
        }

        public static string SpecialtyText(string key)
        {
            var parts = new List<string>();
            foreach (var mt in MarketOf(key, Today).Specialties) parts.Add(NameOf(mt.Prefab));
            return string.Join("・", parts.ToArray());
        }

        // ── 在庫（本人のキャラに 1日ぶん）──

        private const string StockSaveKey = "evar.everheim.dvergr.stock";

        private static Dictionary<string, int> LoadStock(Player p)
        {
            string raw = null;
            if (p != null && p.m_customData != null) p.m_customData.TryGetValue(StockSaveKey, out raw);
            return DvergrMarketRules.ParseStock(raw, Today);
        }

        private static int Bought(Player p, string sk)
        {
            int n;
            return LoadStock(p).TryGetValue(sk ?? "", out n) ? n : 0;
        }

        private static void CountBought(Player p, string sk)
        {
            if (p == null || p.m_customData == null || string.IsNullOrEmpty(sk)) return;
            Dictionary<string, int> d = LoadStock(p);
            int n;
            d.TryGetValue(sk, out n);
            d[sk] = n + 1;
            p.m_customData[StockSaveKey] = DvergrMarketRules.FormatStock(Today, d);
        }

        private static string StockText(Player p, string sk, int limit)
        {
            if (limit <= 0) return "";
            int left = DvergrMarketRules.Remaining(limit, Bought(p, sk));
            return left <= 0 ? "　売り切れ" : $"　残り{left}";
        }

        private static void AddSpecialtyRows(Trader tr, Player p, DvergrAgent agent, List<KeyValuePair<string, int>> wants, int stars)
        {
            if (wants.Count == 0 || string.IsNullOrEmpty(_currentKey)) return;
            int bundle = Mathf.Max(1, ServerConfig.GetInt("dvSpB", DvergrConfig.SpecialtyBundle.Value));
            float disc = ServerConfig.GetFloat("dvSpD", DvergrConfig.SpecialtyDiscount.Value);
            int limit = ServerConfig.GetInt("dvSpS", DvergrConfig.SpecialtyDailyStock.Value);
            foreach (var sp in MarketOf(_currentKey, Today).Specialties)
            {
                ItemDrop d = ItemOf(sp.Prefab);
                if (d == null) continue;
                int value = DvergrMarketRules.SpecialtyValue(bundle, sp.Value, disc);
                // 払う素材: 欲しがる素材のうち、拠点と特産で決まる1つ（全員同じ）
                KeyValuePair<string, int> want = wants[(int)((uint)(_currentKey + "/sp/" + sp.Prefab).GetStableHashCode() % (uint)wants.Count)];
                ItemDrop mat = ItemOf(want.Key);
                if (mat == null) continue;
                int amount = DvergrMarketRules.Amount(Markup(value, stars), want.Value);
                int have = p.GetInventory().CountItems(mat.m_itemData.m_shared.m_name);
                string itemName = Localization.instance.Localize(d.m_itemData.m_shared.m_name) + " x" + bundle;
                string matName = Localization.instance.Localize(mat.m_itemData.m_shared.m_name);
                string sk = DvergrMarketRules.StockKey(_currentKey, sp.Prefab);
                string label = $"特産 {itemName}　⇄　{matName}×{amount}" + (have < amount ? $"（{have}/{amount}）" : "") + StockText(p, sk, limit);
                Trader.TradeItem row = Row(label, d.m_itemData.GetTooltip(bundle), IconOf(sp.Prefab), 0);
                tr.m_items.Add(row);
                _entries[row] = new Entry
                {
                    Kind = Service.Barter, Agent = agent, Item = d, Stack = bundle,
                    Material = mat, MaterialAmount = amount, Value = value, StockKey = sk, StockLimit = limit,
                };
            }
        }
    }

    // ────────────────────────────── Harmony ──────────────────────────────

    [HarmonyPatch(typeof(StoreGui), "BuySelectedItem")]
    public static class StoreGui_BuySelectedItem_Dvergr
    {
        private static readonly AccessTools.FieldRef<StoreGui, Trader.TradeItem> Selected =
            AccessTools.FieldRefAccess<StoreGui, Trader.TradeItem>("m_selectedItem");
        private static readonly AccessTools.FieldRef<StoreGui, Trader> TraderRef =
            AccessTools.FieldRefAccess<StoreGui, Trader>("m_trader");

        private static bool Prefix(StoreGui __instance)
        {
            if (!DvergrConfig.On) return true;
            try
            {
                return !DvergrTrade.TryHandleBuy(__instance, Selected(__instance), TraderRef(__instance));
            }
            catch (Exception e)
            {
                FirstN.Log("Dvergr.buy", 3, $"[Everheim][Dvergr] 購入の処理で例外: {e}");
                // 自分の行はバニラへ渡さない（渡すと RowKey のキーを増やす処理が走る）
                return !DvergrTrade.IsOurRow(Selected(__instance));
            }
        }
    }

    [HarmonyPatch(typeof(StoreGui), "GetSellableItem")]
    public static class StoreGui_GetSellableItem_Dvergr
    {
        private static readonly AccessTools.FieldRef<StoreGui, Trader> TraderRef =
            AccessTools.FieldRefAccess<StoreGui, Trader>("m_trader");

        private static void Postfix(StoreGui __instance, ref ItemDrop.ItemData __result)
        {
            if (!DvergrConfig.On || !DvergrTrade.IsProxy(TraderRef(__instance))) return;
            __result = null;   // 🔴 ドヴェルグの店ではコインで売らない（[V-189]・物々交換だけ）
        }
    }

    [HarmonyPatch(typeof(StoreGui), "SellItem")]
    public static class StoreGui_SellItem_Dvergr
    {
        private static readonly AccessTools.FieldRef<StoreGui, Trader> TraderRef =
            AccessTools.FieldRefAccess<StoreGui, Trader>("m_trader");

        private static bool Prefix(StoreGui __instance)
        {
            Trader t = TraderRef(__instance);
            if (!DvergrConfig.On || !DvergrTrade.IsProxy(t)) return true;
            return false;   // 売却ボタンは GetSellableItem が null を返すので押せない。念のため素通りもさせない
        }
    }

    /// <summary>代理の Trader は Animator を持たないので、話す処理をドヴェルグ本体の吹き出しに差し替える。</summary>
    [HarmonyPatch(typeof(Trader), nameof(Trader.OnBought))]
    public static class Trader_OnBought_Dvergr
    {
        private static bool Prefix(Trader __instance)
        {
            if (!DvergrTrade.IsProxy(__instance)) return true;
            DvergrAgent a = __instance.GetComponentInParent<DvergrAgent>();
            if (a != null) DvergrUtil.Say(a.Character, "毎度あり。");
            return false;
        }
    }

    [HarmonyPatch(typeof(Trader), nameof(Trader.OnSold))]
    public static class Trader_OnSold_Dvergr
    {
        private static bool Prefix(Trader __instance) => !DvergrTrade.IsProxy(__instance);
    }

    /// <summary>ハルドール・ヒルディルの店に詫び金を並べる。</summary>
    [HarmonyPatch(typeof(Trader), nameof(Trader.GetAvailableItems))]
    public static class Trader_GetAvailableItems_Dvergr
    {
        private static void Postfix(Trader __instance, List<Trader.TradeItem> __result)
        {
            if (!DvergrConfig.On || __result == null || DvergrTrade.IsProxy(__instance)) return;
            try { DvergrTrade.AppendToVanillaTrader(__instance, __result); }
            catch (Exception e) { FirstN.Log("Dvergr.vendor", 3, $"[Everheim][Dvergr] 商人への詫び金の追加で例外: {e.Message}"); }
        }
    }
}
