using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ドヴェルグ本体に付ける部品。①取引の窓口（E キー） ②追っ手の追跡と退場 ③雇われ魔術師の同行と契約切れ。
    ///
    /// 🔴 E キーが届く理由: `Player.Interact` は見ている物体から `GetComponentInParent&lt;Interactable&gt;()` を引く。
    ///    `Character` は Interactable ではない（Hoverable だけ）ので、ここで足した部品に届く。
    ///    画面に出る案内は `Character.GetHoverText` の Postfix で足す（Hud は最初の Hoverable＝Character を読む）。
    /// </summary>
    public class DvergrAgent : MonoBehaviour, Interactable
    {
        private Character _char;
        private ZNetView _nview;
        private MonsterAI _ai;
        private float _timer;
        private float _lostTimer;

        public static readonly int ZHireExpire = "evdv_hexp".GetStableHashCode();

        private static readonly AccessTools.FieldRef<MonsterAI, Character> Target =
            AccessTools.FieldRefAccess<MonsterAI, Character>("m_targetCreature");
        private static readonly AccessTools.FieldRef<MonsterAI, Vector3> LastPos =
            AccessTools.FieldRefAccess<MonsterAI, Vector3>("m_lastKnownTargetPos");
        private static readonly AccessTools.FieldRef<MonsterAI, bool> BeenAtLast =
            AccessTools.FieldRefAccess<MonsterAI, bool>("m_beenAtLastPos");

        public Character Character => _char;

        private void Awake()
        {
            _char = GetComponent<Character>();
            _nview = GetComponent<ZNetView>();
            _ai = GetComponent<MonsterAI>();
            _timer = UnityEngine.Random.Range(0f, 1f);
        }

        private void Update()
        {
            _timer -= Time.deltaTime;
            if (_timer > 0f) return;
            _timer = 1f;
            if (!DvergrConfig.On || _nview == null || !_nview.IsValid() || !_nview.IsOwner() || _char == null || _char.IsDead()) return;
            try
            {
                ZDO z = _nview.GetZDO();
                long pursuing = z.GetLong(DvergrWanted.ZPursuerOf, 0L);
                if (pursuing != 0L) { TickPursuer(pursuing); return; }
                long hiredBy = z.GetLong(DvergrWanted.ZHiredBy, 0L);
                if (hiredBy != 0L) TickHired(z, hiredBy);
            }
            catch (Exception e)
            {
                FirstN.Log("Dvergr.agent", 3, $"[Everheim][Dvergr] ドヴェルグの見回りで例外: {e.Message}");
            }
        }

        private static Player FindPlayer(long pid)
        {
            foreach (Player p in Player.GetAllPlayers())
                if (p != null && p.GetPlayerID() == pid) return p;
            return null;
        }

        /// <summary>追っ手: 霧の中にいる限り、だいたいの位置を知っていて追ってくる。条件が外れたら退場。</summary>
        private void TickPursuer(long pid)
        {
            Player target = FindPlayer(pid);
            bool keep = target != null && !target.IsDead()
                        && DvergrWanted.StarsOf(target) > 0
                        && DvergrUtil.InMist(target.transform.position)
                        && Vector3.Distance(target.transform.position, transform.position) < 220f;
            if (keep)
            {
                ZDO tz = DvergrUtil.Zdo(target);
                keep = tz != null && tz.GetInt(DvergrWanted.ZRep, 0) == 1;
            }
            if (!keep)
            {
                _lostTimer += 1f;
                if (_lostTimer >= 8f) ZNetScene.instance?.Destroy(gameObject);
                return;
            }
            _lostTimer = 0f;
            if (_ai == null) return;
            _ai.Alert();
            Target(_ai) = target;
            // 🔴 霧の中では「だいたいの位置」が分かる。見えていない間は ±10m のずれを持たせる。
            Vector3 guess = target.transform.position;
            if (!_ai.CanSeeTarget(target))
                guess += new Vector3(UnityEngine.Random.Range(-10f, 10f), 0f, UnityEngine.Random.Range(-10f, 10f));
            LastPos(_ai) = guess;
            BeenAtLast(_ai) = false;
        }

        /// <summary>雇われ: 雇い主に付いていく。契約が切れたら去る。</summary>
        private void TickHired(ZDO z, long pid)
        {
            Player owner = FindPlayer(pid);
            double now = ZNet.instance != null ? ZNet.instance.GetTimeSeconds() : 0d;
            double expire = z.GetLong(ZHireExpire, 0L);
            if (owner == null || owner.IsDead() || now >= expire || Vector3.Distance(owner.transform.position, transform.position) > 120f)
            {
                DvergrUtil.Say(_char, "契約はここまでだ。達者でな。");
                ZNetScene.instance?.Destroy(gameObject);
                return;
            }
            if (_ai != null && _ai.GetFollowTarget() != owner.gameObject)
                _ai.SetFollowTarget(owner.gameObject);
        }

        public bool Interact(Humanoid user, bool hold, bool alt)
        {
            if (hold || !DvergrConfig.On || _char == null || _char.IsDead()) return false;
            Player p = user as Player;
            if (p == null || !DvergrUtil.InMist(_char)) return false;
            if (_nview != null && _nview.IsValid())
            {
                ZDO z = _nview.GetZDO();
                if (z.GetLong(DvergrWanted.ZPursuerOf, 0L) != 0L) return false;
                if (z.GetLong(DvergrWanted.ZHiredBy, 0L) != 0L)
                {
                    DvergrUtil.Say(_char, "任せておけ。");
                    return false;
                }
            }
            if (DvergrWanted.IsHostile(_char, p))
            {
                DvergrUtil.Say(_char, "近寄るな、盗人め！");
                return false;
            }
            DvergrTrade.Open(this, p);
            return false;
        }

        public bool UseItem(Humanoid user, ItemDrop.ItemData item) => false;

        /// <summary>取引画面に渡す代理の Trader（子オブジェクト・無効化済み）。</summary>
        public Trader Proxy()
        {
            Transform t = transform.Find("EvDvShop");
            Trader tr = t != null ? t.GetComponent<Trader>() : null;
            if (tr != null) return tr;
            var go = new GameObject("EvDvShop");
            go.transform.SetParent(transform, false);
            // 🔴 Trader の Start/Update は Animator と LookAt を前提にしている（無いと例外）。
            //    enabled=false で止め、StoreGui が読む「位置・品目」と、話す処理（Harmony で差し替え）だけ使う。
            tr = go.AddComponent<Trader>();
            tr.enabled = false;
            tr.m_name = "ドヴェルグ";
            DvergrTrade.Proxies.Add(tr);
            return tr;
        }

        private void OnDestroy()
        {
            Transform t = transform.Find("EvDvShop");
            if (t != null) DvergrTrade.Proxies.Remove(t.GetComponent<Trader>());
        }
    }

    /// <summary>ドヴェルグの案内文（E キーの説明と信用）。</summary>
    [HarmonyPatch(typeof(Character), nameof(Character.GetHoverText))]
    public static class Character_GetHoverText_Dvergr
    {
        private static void Postfix(Character __instance, ref string __result)
        {
            if (!DvergrConfig.On || !DvergrUtil.IsDvergr(__instance) || !DvergrUtil.InMist(__instance)) return;
            Player p = Player.m_localPlayer;
            if (p == null) return;
            long pursuing = DvergrWanted.PursuerTarget(__instance);
            if (pursuing != 0L)
            {
                __result += (pursuing == p.GetPlayerID() ? "<color=red>あなたを追っている</color>" : "追っ手");
                return;
            }
            ZDO z = DvergrUtil.Zdo(__instance);
            long hired = z != null ? z.GetLong(DvergrWanted.ZHiredBy, 0L) : 0L;
            if (hired != 0L)
            {
                double left = z.GetLong(DvergrAgent.ZHireExpire, 0L) - (ZNet.instance != null ? ZNet.instance.GetTimeSeconds() : 0d);
                __result += $"雇われの魔術師（残り {Mathf.Max(0, Mathf.CeilToInt((float)left / 60f))} 分）";
                return;
            }
            if (DvergrWanted.IsHostile(__instance, p))
            {
                __result += "<color=red>あなたを敵とみなしている</color>";
                return;
            }
            int credit = DvergrCredit.Value;
            string tier = DvergrTier.Name(DvergrTier.Of(credit));
            int next = DvergrTier.ToNext(credit);
            string line = Localization.instance.Localize("[<color=yellow><b>$KEY_Use</b></color>] 取引・依頼");
            __result += line + $"\n信用: {tier}（{credit}" + (next > 0 ? $"・次まで {next}" : "") + "）";
        }
    }

    // ────────────────────────────── 抽出機の木箱 ──────────────────────────────

    /// <summary>
    /// 抽出機の木箱を**買える**ようにする部品。BuyDvergrExtractorNeedle（shudnal・Unlicense）の構造を手本にした
    /// （木箱の ZDO に購入済みの印・2人目は返金・払ったお金は近くのドヴェルグが持ち、倒すと落とす）。
    ///
    /// 手本から変えたところ（設計メモ §4-1）:
    ///   ①売り手がいなければ**売らない**（手本はタダで消える＝手配度の抜け道になる）
    ///   ②値段と「買えるか」を**信用の段階**で決め、★の数だけ値上げする
    ///   ③お金が足りないときに拠点を怒らせない（怒りは目撃の判定にだけ通す）
    /// </summary>
    public class DvergrCrate : MonoBehaviour, Hoverable, Interactable
    {
        public const string CratePrefab = "dvergrprops_crate_long";
        private const string BuyRpc = "EvDv_BuyCrate";
        private static readonly int ZSold = "evdv_sold".GetStableHashCode();
        public static readonly int ZPaid = "evdv_paid".GetStableHashCode();

        public string m_text = "";
        private Destructible _destructible;
        private ZNetView _nview;

        public static bool IsExtractorCrate(GameObject go)
        {
            return go != null && Utils.GetPrefabName(go) == CratePrefab;
        }

        private void Awake()
        {
            _destructible = GetComponent<Destructible>();
            _nview = GetComponent<ZNetView>();
            if (_nview != null && _nview.GetZDO() != null)
                _nview.Register<string, int>(BuyRpc, RPC_Buy);
        }

        private static int Price(Player p)
        {
            int tier = DvergrTier.Current;
            int[] prices = DvergrConfig.ExtPrices;
            int basePrice = tier >= 0 && tier < prices.Length ? prices[tier] : 0;
            if (basePrice <= 0) return 0;
            return DvergrTrade.Markup(basePrice, DvergrWanted.StarsOf(p));
        }

        public static Character FindSeller(Vector3 pos, Player buyer)
        {
            var list = new List<Character>();
            Character.GetCharactersInRange(pos, 30f, list);
            Character best = null;
            float bestD = float.MaxValue;
            foreach (Character c in list)
            {
                if (!DvergrUtil.IsDvergr(c) || c.IsDead()) continue;
                if (DvergrWanted.PursuerTarget(c) != 0L || DvergrWanted.HiredBy(c) != 0L) continue;
                if (buyer != null && DvergrWanted.IsHostile(c, buyer)) continue;
                float d = Vector3.Distance(pos, c.transform.position);
                if (d < bestD) { bestD = d; best = c; }
            }
            return best;
        }

        public string GetHoverText()
        {
            string head = Localization.instance.Localize(m_text);
            if (!DvergrConfig.On) return head;
            Player p = Player.m_localPlayer;
            int price = p != null ? Price(p) : 0;
            if (price <= 0)
                return head + "\n（ドヴェルグと「取引相手」になれば、抽出機を売ってもらえる）";
            return head + Localization.instance.Localize($"\n[<color=yellow><b>$KEY_Use</b></color>] 抽出機を買う（{price} コイン）");
        }

        public string GetHoverName() => Localization.instance.Localize(m_text);

        public float GetHoverOffset() => 0f;

        public bool Interact(Humanoid user, bool hold, bool alt)
        {
            Player p = user as Player;
            if (hold || alt || p == null || _nview == null || !_nview.IsValid() || !DvergrConfig.On) return false;
            int price = Price(p);
            if (price <= 0)
            {
                DvergrUtil.Msg($"まだ売ってもらえない（いまの関係: {DvergrTier.Name(DvergrTier.Current)}。「取引相手」から）", MessageHud.MessageType.TopLeft);
                return true;
            }
            Character seller = FindSeller(transform.position, p);
            if (seller == null)
            {
                DvergrUtil.Msg("売り手がいない（そばにドヴェルグがいない）", MessageHud.MessageType.TopLeft);
                return true;
            }
            if (!DvergrUtil.PayCoins(p, price))
            {
                DvergrUtil.Say(seller, $"{price} コインだ。持ってから来い。");
                return true;
            }
            if (StoreGui.instance != null) StoreGui.instance.m_sellEffects.Create(transform.position, Quaternion.identity);
            DvergrUtil.Say(seller, "持っていけ。大事に使えよ。");
            _nview.InvokeRPC(BuyRpc, p.GetPlayerName(), price);
            return true;
        }

        public bool UseItem(Humanoid user, ItemDrop.ItemData item) => false;

        /// <summary>木箱の所有者のゲームで走る。</summary>
        private void RPC_Buy(long sender, string buyer, int coins)
        {
            if (_nview == null || !_nview.IsValid() || !_nview.IsOwner()) return;
            ZDO z = _nview.GetZDO();
            if (z.GetBool(ZSold))
            {
                DropCoins(transform.position + Vector3.up, coins);   // 2人目は返金
                Plugin.Log.LogWarning($"[Everheim][Dvergr] 抽出機の二重購入を返金した: {buyer} {coins}");
                return;
            }
            Character seller = FindSeller(transform.position, null);
            if (seller == null)
            {
                DropCoins(transform.position + Vector3.up, coins);
                Plugin.Log.LogWarning($"[Everheim][Dvergr] 売り手が見つからないので返金した: {buyer} {coins}");
                return;
            }
            z.Set(ZSold, true);
            ZDO sz = DvergrUtil.Zdo(seller);
            if (sz != null) sz.Set(ZPaid, sz.GetInt(ZPaid, 0) + coins);
            DvergrConfig.Verbose($"抽出機を売った: {buyer} {coins} コイン → {Utils.GetPrefabName(seller.gameObject)} が預かる");
            if (_destructible != null) _destructible.Destroy();
        }

        public static void DropCoins(Vector3 pos, int amount)
        {
            if (amount <= 0 || ObjectDB.instance == null) return;
            GameObject prefab = ObjectDB.instance.GetItemPrefab("Coins");
            ItemDrop d = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
            if (d == null) return;
            int max = Mathf.Max(1, d.m_itemData.m_shared.m_maxStackSize);
            while (amount > 0)
            {
                int n = Mathf.Min(max, amount);
                ItemDrop.ItemData data = d.m_itemData.Clone();
                data.m_dropPrefab = prefab;
                ItemDrop.DropItem(data, n, pos + UnityEngine.Random.insideUnitSphere * 0.5f, Quaternion.identity);
                amount -= n;
            }
        }
    }

    /// <summary>払ったお金を持っているドヴェルグが死んだら落とす（手本と同じ）。1枚ずつではなくスタックで落とす。</summary>
    [HarmonyPatch(typeof(Character), "RPC_Damage", new[] { typeof(long), typeof(HitData) })]
    public static class Character_RPC_Damage_DvergrPaid
    {
        private static void Postfix(Character __instance)
        {
            if (__instance == null || __instance.GetHealth() > 0f || !DvergrUtil.IsDvergr(__instance)) return;
            ZDO z = DvergrUtil.Zdo(__instance);
            if (z == null) return;
            int paid = z.GetInt(DvergrCrate.ZPaid, 0);
            if (paid <= 0) return;
            z.Set(DvergrCrate.ZPaid, 0);
            DvergrCrate.DropCoins(__instance.transform.position + Vector3.up, paid);
        }
    }

    // ────────────────────────────── 拠点（守り石）──────────────────────────────

    /// <summary>
    /// ドヴェルグの守り石に付ける部品。拠点の一覧・拠点の鍵（ZDOID）・灯りと霧払い・依頼の世代の先読み。
    /// 守り石の prefab 名は決め打ちせず、**`PrivateArea.m_ownerFaction == Dverger` の prefab を全部**拾う。
    /// </summary>
    public class DvergrWard : MonoBehaviour
    {
        public static readonly List<DvergrWard> All = new List<DvergrWard>();

        public PrivateArea Area;
        private ZNetView _nview;
        private float _timer;
        private GameObject _light;
        private GameObject _demister;
        private bool _asked;

        private void Awake()
        {
            Area = GetComponent<PrivateArea>();
            _nview = GetComponent<ZNetView>();
            _timer = UnityEngine.Random.Range(0f, 2f);
        }

        private void OnEnable() { All.Add(this); }
        private void OnDisable() { All.Remove(this); }

        public bool Enabled => _nview != null && _nview.IsValid() && _nview.GetZDO().GetBool(ZDOVars.s_enabled);

        public string Key => _nview != null && _nview.IsValid() ? DvergrUtil.Key(_nview.GetZDO().m_uid) : "";

        public float Radius => Area != null ? Area.m_radius : 10f;

        /// <summary>その点を守っている拠点（有効なものだけ）。</summary>
        public static DvergrWard Find(Vector3 point)
        {
            foreach (DvergrWard w in All)
                if (w != null && w.Area != null && w.Enabled && Utils.DistanceXZ(w.transform.position, point) < w.Area.m_radius)
                    return w;
            return null;
        }

        public static DvergrWard Nearest(Vector3 point, float maxDist)
        {
            DvergrWard best = null;
            float bestD = maxDist;
            foreach (DvergrWard w in All)
            {
                if (w == null || !w.Enabled) continue;
                float d = Utils.DistanceXZ(w.transform.position, point);
                if (d < bestD) { bestD = d; best = w; }
            }
            return best;
        }

        private void Update()
        {
            _timer -= Time.deltaTime;
            if (_timer > 0f) return;
            _timer = 2f;
            if (!DvergrConfig.On) { SetAmbience(false, false); return; }
            Player p = Player.m_localPlayer;
            if (p == null || !Enabled || !DvergrUtil.InMist(transform.position)) { SetAmbience(false, false); return; }
            float d = Vector3.Distance(p.transform.position, transform.position);
            if (d > 150f) { SetAmbience(false, false); return; }
            if (!_asked && d < 100f && ZRoutedRpc.instance != null)
            {
                _asked = true;
                ZRoutedRpc.instance.InvokeRoutedRPC(DvergrRpc.EpochReq, Key);
            }
            int tier = DvergrCredit.Received ? DvergrTier.Current : DvergrTier.Stranger;
            SetAmbience(DvergrConfig.AmbienceLights.Value && tier >= DvergrTier.Acquaintance,
                        DvergrConfig.AmbienceDemister.Value && tier >= DvergrTier.Ally);
        }

        public void ForceRefresh() { _timer = 0f; }

        private void SetAmbience(bool light, bool demist)
        {
            if (light && _light == null)
            {
                _light = new GameObject("EvDvLight");
                _light.transform.SetParent(transform, false);
                _light.transform.localPosition = new Vector3(0f, 6f, 0f);
                Light l = _light.AddComponent<Light>();
                l.type = LightType.Point;
                l.color = new Color(1f, 0.78f, 0.45f);
                l.range = Radius * 2.2f;
                l.intensity = 1.4f;
                l.shadows = LightShadows.None;
            }
            else if (!light && _light != null)
            {
                Destroy(_light);
                _light = null;
            }

            if (demist && _demister == null)
                _demister = DvergrAmbience.MakeDemister(transform, Radius * 1.6f);
            else if (!demist && _demister != null)
            {
                Destroy(_demister);
                _demister = null;
            }
        }

        private void OnDestroy()
        {
            if (_light != null) Destroy(_light);
            if (_demister != null) Destroy(_demister);
        }
    }

    internal static class DvergrAmbience
    {
        private static ParticleSystemForceField _template;
        private static bool _searched;

        public static void RefreshAll()
        {
            foreach (DvergrWard w in DvergrWard.All)
                if (w != null) w.ForceRefresh();
        }

        /// <summary>
        /// 霧払い。ウィスプライトと同じ `Demister`（`ParticleSystemForceField` を持つ）を拠点の上に置く。
        /// 🔴 ネットワークに載せない（見た目だけ・各自の画面で作る）。ZNetView は付けない。
        /// </summary>
        public static GameObject MakeDemister(Transform parent, float radius)
        {
            if (!_searched)
            {
                _searched = true;
                if (ZNetScene.instance != null)
                    foreach (GameObject prefab in ZNetScene.instance.m_prefabs)
                    {
                        if (prefab == null) continue;
                        Demister d = prefab.GetComponentInChildren<Demister>(true);
                        if (d == null) continue;
                        _template = d.GetComponent<ParticleSystemForceField>();
                        if (_template != null)
                        {
                            Plugin.Log.LogInfo($"[Everheim][Dvergr] 霧払いの手本: {prefab.name}（半径 {_template.endRange:0.#}）");
                            break;
                        }
                    }
                if (_template == null)
                    Plugin.Log.LogWarning("[Everheim][Dvergr] 霧払いの手本（Demister）が見つからない。拠点の霧は払わない");
            }
            if (_template == null) return null;

            var go = new GameObject("EvDvDemister");
            go.SetActive(false);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(0f, 2f, 0f);
            ParticleSystemForceField f = go.AddComponent<ParticleSystemForceField>();
            f.shape = _template.shape;
            f.startRange = _template.startRange;
            f.endRange = radius;
            f.length = _template.length;
            f.gravity = _template.gravity;
            f.gravityFocus = _template.gravityFocus;
            f.rotationSpeed = _template.rotationSpeed;
            f.rotationAttraction = _template.rotationAttraction;
            f.rotationRandomness = _template.rotationRandomness;
            f.directionX = _template.directionX;
            f.directionY = _template.directionY;
            f.directionZ = _template.directionZ;
            f.drag = _template.drag;
            f.multiplyDragByParticleSize = _template.multiplyDragByParticleSize;
            f.multiplyDragByParticleVelocity = _template.multiplyDragByParticleVelocity;
            f.vectorField = _template.vectorField;
            f.vectorFieldSpeed = _template.vectorFieldSpeed;
            f.vectorFieldAttraction = _template.vectorFieldAttraction;
            go.AddComponent<Demister>();
            go.SetActive(true);
            return go;
        }
    }

    /// <summary>prefab に部品を付ける（BuyDvergrExtractorNeedle と同じく ZNetScene.Awake で）。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_DvergrPrefabs
    {
        private static void Postfix(ZNetScene __instance)
        {
            if (DvergrConfig.Enabled == null || !DvergrConfig.Enabled.Value) return;
            try
            {
                int agents = 0, wards = 0, crates = 0;
                foreach (GameObject prefab in __instance.m_prefabs)
                {
                    if (prefab == null) continue;
                    if (DvergrUtil.DvergrPrefabs.Contains(prefab.name) && prefab.GetComponent<Character>() != null)
                    {
                        global::Everheim.Orig.Ensure<DvergrAgent>(prefab);   // 名前で見て1つだけ（差し替えの前の古い型の部品を見落とさない）
                        agents++;
                    }
                    PrivateArea area = prefab.GetComponent<PrivateArea>();
                    if (area != null && area.m_ownerFaction == Character.Faction.Dverger)
                    {
                        global::Everheim.Orig.Ensure<DvergrWard>(prefab);
                        wards++;
                    }
                    if (prefab.name == DvergrCrate.CratePrefab)
                    {
                        HoverText ht = prefab.GetComponent<HoverText>();
                        DvergrCrate crate = global::Everheim.Orig.Ensure<DvergrCrate>(prefab);
                        if (ht != null)
                        {
                            crate.m_text = ht.m_text;
                            UnityEngine.Object.DestroyImmediate(ht, true);
                        }
                        crates++;
                    }
                }
                Plugin.Log.LogInfo($"[Everheim][Dvergr] 部品を付けた: ドヴェルグ {agents} 種・守り石 {wards} 種・抽出機の木箱 {crates} 種");
                if (agents == 0 || wards == 0 || crates == 0)
                    Plugin.Log.LogWarning("[Everheim][Dvergr] 🔴 見つからない prefab がある（名前が変わった？）。該当する機能は動かない");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[Everheim][Dvergr] prefab への部品付けに失敗: {e}");
            }
        }
    }
}
