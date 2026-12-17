using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// R2 炉・窯・焚き火・料理台へ近くの箱から自動で補給（新しく足す・2026-11-18）。
    ///   作者「足すし、箱ごとに入切にしたいし、最後の1つは残すようにしたい。あとで収納しやすい。…初期は"true"だね。」
    ///   ・燃料（炉の炭・焚き火と松明の薪や樹脂・料理台の燃料）と鉱石（炉・窯・紡ぎ車などの変換元）を、入るだけ入れる。
    ///   ・箱ごとの入切は箱の ZDO の印 ev_nofeed（箱の画面の「補給」ボタン）。印が無い箱は入。
    ///   ・各箱に各品を最後の1つ残す（BoxCraft.Take の keepOne）。
    ///   ・全体の入切は AutoFeed（サーバーと同期）。範囲は外に置く物と同じ（BaseRange × OutdoorRangeMult をその物から）。
    /// 🔴 二重に入れない: 走るのはその炉の ZDO の持ち主の端末だけ。入れるのはバニラの RPC（RPC_AddFuel・RPC_AddOre）を自分宛てに呼ぶ形。
    /// 🔴 箱から抜くのは自分が持ち主の箱だけ（Boxes.Usable）。
    ///
    /// R3 炉・窯から出た物をまとめる（ついで）。
    ///   作者「炉やかまどから出たアイテムは自動でスタックするようにしたい。ラグ軽減だね。…初期は"false"でいいよ。」
    ///   Smelter.Spawn の前に、出口の近く（2m）に同じ物の山があれば、そこへ足して出す数を減らす。
    ///   足す相手は自分が持ち主の山だけ（バニラの ItemDrop.AutoStackItems と同じ条件）。
    /// </summary>
    /// <summary>
    /// 箱の中の品の錠（2026-11-19・友人「炉に木が自動補充されるせいで、家にある木がすべて炭になってしまう →チェスト内アイテムロック機能みたいなのが欲しい」）。
    ///   持ち物の画面の錠のマークを押した状態（または Alt を押しながら）で、箱の中の品をクリックすると、その箱のその品に錠が付く／外れる（青の枠）。
    ///   錠の付いた品は、炉・窯・焚き火・料理台へ入れない（自動の補給も、それらを使うときに箱から引く分も）。製作・建築・補充・仕分けには効かない。
    ///   印は箱の ZDO の文字列 ev_feedlock（品の名前を | で区切る）。書けるのは箱の持ち主（開いている人）だけ。
    /// </summary>
    internal static class BoxLock
    {
        internal const string Key = "ev_feedlock";

        private static string Raw(Container c)
        {
            ZNetView nv = Boxes.Nv(c);
            return nv != null && nv.IsValid() ? nv.GetZDO().GetString(Key, "") : "";
        }

        internal static bool Locked(Container c, string name)
        {
            string raw = Raw(c);
            if (raw.Length == 0 || string.IsNullOrEmpty(name)) return false;
            foreach (string s in raw.Split('|')) if (s == name) return true;
            return false;
        }

        /// <summary>錠を付け外しする。書けなかったら false。</summary>
        internal static bool Toggle(Container c, string name)
        {
            ZNetView nv = Boxes.Nv(c);
            if (nv == null || !nv.IsValid() || !nv.IsOwner() || string.IsNullOrEmpty(name)) return false;
            var list = new List<string>();
            foreach (string s in nv.GetZDO().GetString(Key, "").Split('|')) if (s.Length > 0) list.Add(s);
            bool now = !list.Remove(name);
            if (now) list.Add(name);
            nv.GetZDO().Set(Key, string.Join("|", list));
            Plugin.Log.LogInfo("[Everheim/箱] 補給の錠 " + (now ? "付けた: " : "外した: ") + name);
            return true;
        }
    }

    internal static class BoxFeed
    {
        internal static readonly List<Smelter> Smelters = new List<Smelter>();
        internal static readonly List<Fireplace> Fires = new List<Fireplace>();
        internal static readonly List<CookingStation> Cooks = new List<CookingStation>();

        private static float _next;
        private const float NearPlayer = 64f;

        internal static void Tick(Player p)
        {
            if (Time.time < _next) return;
            _next = Time.time + Mathf.Max(0.5f, Boxes.FeedInterval.Value);
            if (!Boxes.FeedOn || p == null || p.IsDead()) return;
            Vector3 me = p.transform.position;
            try
            {
                for (int i = Smelters.Count - 1; i >= 0; i--)
                {
                    Smelter s = Smelters[i];
                    if (s == null) { Smelters.RemoveAt(i); continue; }
                    if ((s.transform.position - me).sqrMagnitude > NearPlayer * NearPlayer) continue;
                    FeedSmelter(s);
                }
                for (int i = Fires.Count - 1; i >= 0; i--)
                {
                    Fireplace f = Fires[i];
                    if (f == null) { Fires.RemoveAt(i); continue; }
                    if ((f.transform.position - me).sqrMagnitude > NearPlayer * NearPlayer) continue;
                    FeedFire(f);
                }
                for (int i = Cooks.Count - 1; i >= 0; i--)
                {
                    CookingStation c = Cooks[i];
                    if (c == null) { Cooks.RemoveAt(i); continue; }
                    if ((c.transform.position - me).sqrMagnitude > NearPlayer * NearPlayer) continue;
                    FeedCook(c);
                }
            }
            catch (Exception e) { FirstN.Log("box.feed", 3, "[Everheim/箱] 自動補給で落ちた: " + e.Message); }
        }

        private static List<Container> Sources(Component machine)
        {
            return Boxes.Usable(machine.transform.position, Boxes.OutdoorRange, true, Boxes.FeedEnabled, claimOnly: true);
        }

        /// <summary>boxes から name を最大 n 抜く（各箱に1つ残す）。</summary>
        private static int TakeKeepOne(List<Container> boxes, string name, int n)
        {
            int got = 0;
            foreach (Container b in boxes)
            {
                if (got >= n) break;
                if (!BoxCraft.StillMine(b) || BoxLock.Locked(b, name)) continue;
                got += BoxCraft.Take(b.GetInventory(), name, n - got, -1, false, keepOne: true);
            }
            return got;
        }

        private static void FeedSmelter(Smelter s)
        {
            if (Boxes.FeedSkips.Contains(Utils.GetPrefabName(s.gameObject))) return;   // 炭焼き窯など、自動で入れない台（2026-11-19）
            ZNetView nv = BoxOutdoor.Nv(s);
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            List<Container> boxes = null;
            if (s.m_fuelItem != null && s.m_maxFuel > 0)
            {
                int space = Mathf.FloorToInt(s.m_maxFuel - nv.GetZDO().GetFloat(ZDOVars.s_fuel));
                if (space > 0 && !Boxes.Split(Boxes.FuelDisallow.Value).Contains(s.m_fuelItem.gameObject.name))
                {
                    boxes = Sources(s);
                    int got = TakeKeepOne(boxes, s.m_fuelItem.m_itemData.m_shared.m_name, space);
                    for (int i = 0; i < got; i++) nv.InvokeRPC("RPC_AddFuel");
                }
            }
            if (s.m_maxOre > 0)
            {
                int space = s.m_maxOre - nv.GetZDO().GetInt(ZDOVars.s_queued);
                if (space <= 0) return;
                HashSet<string> no = Boxes.Split(Boxes.OreDisallow.Value);
                if (boxes == null) boxes = Sources(s);
                if (boxes.Count == 0) return;
                foreach (Smelter.ItemConversion cv in s.m_conversion)
                {
                    if (space <= 0) break;
                    if (cv.m_from == null || no.Contains(cv.m_from.gameObject.name)) continue;
                    int got = TakeKeepOne(boxes, cv.m_from.m_itemData.m_shared.m_name, space);
                    for (int i = 0; i < got; i++) nv.InvokeRPC("RPC_AddOre", cv.m_from.gameObject.name, false);
                    space -= got;
                }
            }
        }

        private static void FeedFire(Fireplace f)
        {
            if (!f.m_canRefill || f.m_infiniteFuel || f.m_fuelItem == null) return;
            ZNetView nv = BoxOutdoor.Nv(f);
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            int space = Mathf.FloorToInt(f.m_maxFuel - nv.GetZDO().GetFloat(ZDOVars.s_fuel));
            if (space <= 0 || Boxes.Split(Boxes.FuelDisallow.Value).Contains(f.m_fuelItem.gameObject.name)) return;
            int got = TakeKeepOne(Sources(f), f.m_fuelItem.m_itemData.m_shared.m_name, space);
            for (int i = 0; i < got; i++) nv.InvokeRPC("RPC_AddFuel");
        }

        private static void FeedCook(CookingStation c)
        {
            if (!c.m_useFuel || c.m_fuelItem == null || c.m_maxFuel <= 0) return;
            ZNetView nv = BoxOutdoor.Nv(c);
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            int space = Mathf.FloorToInt(c.m_maxFuel - nv.GetZDO().GetFloat(ZDOVars.s_fuel));
            if (space <= 0 || Boxes.Split(Boxes.FuelDisallow.Value).Contains(c.m_fuelItem.gameObject.name)) return;
            int got = TakeKeepOne(Sources(c), c.m_fuelItem.m_itemData.m_shared.m_name, space);
            for (int i = 0; i < got; i++) nv.InvokeRPC("RPC_AddFuel");
        }
    }

    [HarmonyPatch(typeof(Smelter), "Awake")]
    public static class BoxFeed_Smelter_Awake
    {
        private static void Postfix(Smelter __instance) { if (BoxOutdoor.Nv(__instance)?.GetZDO() != null) BoxFeed.Smelters.Add(__instance); }
    }

    [HarmonyPatch(typeof(Fireplace), "Awake")]
    public static class BoxFeed_Fireplace_Awake
    {
        private static void Postfix(Fireplace __instance) { if (BoxOutdoor.Nv(__instance)?.GetZDO() != null) BoxFeed.Fires.Add(__instance); }
    }

    [HarmonyPatch(typeof(CookingStation), "Awake")]
    public static class BoxFeed_CookingStation_Awake
    {
        private static void Postfix(CookingStation __instance) { if (BoxOutdoor.Nv(__instance)?.GetZDO() != null) BoxFeed.Cooks.Add(__instance); }
    }

    /// <summary>R3: 出口の近くの同じ物の山へ足す。</summary>
    [HarmonyPatch(typeof(Smelter), "Spawn")]
    public static class BoxFeed_Smelter_Spawn
    {
        private static int _mask;

        private static bool Prefix(Smelter __instance, string ore, ref int stack)
        {
            try
            {
                if (!Boxes.StackOutputOn || stack <= 0 || __instance.m_outputPoint == null) return true;
                ZNetView nv = BoxOutdoor.Nv(__instance);
                if (nv == null || !nv.IsValid() || nv.GetZDO().GetBool(ZDOVars.s_cheatedQueued) || nv.GetZDO().GetBool(ZDOVars.s_cheated)) return true;
                ItemDrop to = null;
                foreach (Smelter.ItemConversion cv in __instance.m_conversion)
                    if (cv.m_from == null || cv.m_from.gameObject.name == ore) { to = cv.m_to; break; }
                if (to == null) return true;
                string name = to.m_itemData.m_shared.m_name;
                if (_mask == 0) _mask = LayerMask.GetMask("item");
                foreach (Collider col in Physics.OverlapSphere(__instance.m_outputPoint.position, 2f, _mask))
                {
                    if (stack <= 0) break;
                    ItemDrop d = col.attachedRigidbody != null ? col.attachedRigidbody.GetComponent<ItemDrop>() : null;
                    if (d == null || d.m_itemData.m_shared.m_name != name || d.m_itemData.m_quality != to.m_itemData.m_quality) continue;
                    ZNetView dn = d.GetComponent<ZNetView>();
                    if (dn == null || !dn.IsValid() || !dn.IsOwner()) continue;
                    int room = d.m_itemData.m_shared.m_maxStackSize - d.m_itemData.m_stack;
                    if (room <= 0) continue;
                    int k = Mathf.Min(room, stack);
                    d.SetStack(d.m_itemData.m_stack + k);
                    stack -= k;
                }
                if (stack > 0) return true;
                __instance.m_produceEffects.Create(__instance.transform.position, __instance.transform.rotation);
                return false;
            }
            catch (Exception e) { FirstN.Log("box.spawn", 3, "[Everheim/箱] 炉の出物をまとめるところで落ちた: " + e.Message); return true; }
        }
    }
}
