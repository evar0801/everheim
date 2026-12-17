using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 炉・窯へ Shift＋E で一気に入れる（268_SmelterFill・2026-11-25 作者
    ///   「炭焼き窯や鉱石を焼くときの溶解炉、バニラの溶解炉系やmodの武具工房の焼くところをshift+Eで一気に入れられるようにしたいです。」）。
    ///
    /// 対象はバニラの Smelter 部品を持つ台すべて（prefab を読んで確かめた・2026-11-25）:
    ///   バニラ charcoal_kiln（素材25）・smelter（素材10/炭20）・blastfurnace（10/20）・eitrrefinery（20/樹液20）・windmill（50）・piece_spinningwheel（40）・piece_bathtub（薪10）
    ///   mod   Therzie-Armory の Armory_TW（$piece_smelter・素材20/燃料40・7種）・OdinsSteelworks の CWS_Stone_Kiln（20/30）・CWS_Slack_Tub（40）
    ///
    /// 押したとき（Switch.Interact の前処理。素材の口・燃料の口のどちらを押しても）:
    ///   ・燃料: 空き＝floor(最大−今)。持ち物から空きの分だけ。
    ///   ・素材: 空き＝最大−並んでいる数。変換元を m_conversion の順に、持ち物から空きの分だけ（複数の種類も全部）。
    ///   ・持ち物で足りず、箱から使う（125_Containers）が効いていれば、近くの箱から足りない分だけ手持ちへ移してから入れる（錠・OreDisallow・FuelDisallow を守る）。
    ///   ・入れるのは本物の OnAddOre・OnAddFuel を、品を名指しして空きの数まで呼ぶ（中でバニラの RPC が1個ずつ飛ぶ）。
    ///     他の mod の差し込み（OdinsSteelworks の窯の InAmount・Zen_ModLib の FixSmelters・ItemManager の装備外し）もそのまま通る。
    ///   ・入れる数は SmelterFillPlan（純粋な関数・ゲームの外で 14040 通りをバニラの1個ずつの規則と突き合わせた）で決める。
    /// 🔴 空きは押したときに1回だけ数える。持ち主でない端末では ZDO の数が戻ってくるまで古いので、
    ///    送った数を5秒覚えて「今の数」と「前に押した時の数＋送った数」の大きい方を今の数とみなす（続けて押しても超えない）。
    ///    それまでの 125_Containers の Shift（OnAddOre の後処理で100回まで繰り返す）は、持ち主でない端末だと数が増えて見えず、空きを超えて入れていた。
    ///    この前処理が先に受けるので、炉ではそちらの繰り返しは走らない（焚き火・料理台・バリスタは今までどおり）。
    /// 長押し（hold）では何もしない（1回押せば足りる）。キーは 125_Containers の FillAllKey（既定 LeftShift）を使う。
    /// </summary>
    internal static class SmelterFillAll
    {
        private const string Section = "268_SmelterFill";
        internal static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、炉・窯（Smelter の台すべて・mod の台も）を FillAllKey（既定 Shift）を押しながら使うと、燃料と素材を空きの分だけ一度に入れる。");
        }

        // 入れる操作は本物の OnAddOre / OnAddFuel を品を名指しして呼ぶ（2026-11-25 に RPC を直接送る形から替えた）。
        // そうすると他の mod の差し込みも通る: OdinsSteelworks の AddOrePatch（窯の変換で1並びに InAmount 個使う）・
        // Zen_ModLib の FixSmelters（RPC の先の ZNetView を差し替える）・ItemManager の Patch_OnAddSmelterInput（入れた品が装備中なら外す）。
        // 品を名指しするので、Everheim の BoxCraft_SmelterOre/Fuel の前処理（item==null のときだけ箱から1つ引く）は走らず、
        // 後処理の「入るだけ繰り返す」は BoxOutdoor.Repeating で止める。
        internal static readonly System.Reflection.MethodInfo OnAddOre = AccessTools.Method(typeof(Smelter), "OnAddOre");
        internal static readonly System.Reflection.MethodInfo OnAddFuel = AccessTools.Method(typeof(Smelter), "OnAddFuel");

        private static bool Call(System.Reflection.MethodInfo m, Smelter s, Switch sw, Humanoid user, ItemDrop.ItemData item)
            => (bool)m.Invoke(s, new object[] { sw, user, item });

        /// <summary>name の山のうち、装備していない最初のもの。</summary>
        private static ItemDrop.ItemData FirstFree(Inventory inv, string name)
        {
            foreach (ItemDrop.ItemData it in inv.GetAllItems())
                if (it.m_shared.m_name == name && it.m_stack > 0 && !it.m_equipped) return it;
            return null;
        }

        private const float PendingSeconds = 5f;

        private struct Pending { public int Queue; public float Fuel; public float Time; }
        private static readonly Dictionary<ZDOID, Pending> _pending = new Dictionary<ZDOID, Pending>();

        /// <summary>試験の命令（everheim_smelterfill）の間だけ、キーを押している扱いにする。</summary>
        internal static bool ForceKey;
        /// <summary>試験: 持ち主でない端末の「まだ戻ってきていない古い数」を再現する（null なら ZDO の値）。</summary>
        internal static int? StaleQueue;
        internal static float? StaleFuel;
        internal static bool ForceNotOwner;

        internal static bool KeyHeld(bool alt)
        {
            if (ForceKey) return true;
            Boxes.Ensure();   // 箱の設定は遅れて結ばれる。結べていなければ null のまま（V-492）→ バニラの alt（AltPlace＝既定 Shift）で代える
            if (Boxes.FillAllKey == null) return alt;
            return Boxes.Held(Boxes.FillAllKey.Value);
        }

        /// <summary>試験: 「この数まで送った」を覚えさせる。</summary>
        internal static void Remember(ZDOID id, int queue, float fuel)
            => _pending[id] = new Pending { Queue = queue, Fuel = fuel, Time = Time.time };

        /// <summary>入れた合計。何も入れられなかったら 0。</summary>
        /// <summary>一気に入れている間は true。バニラの1個ごとのログ（ZLog.Log「trying to add」「Added ore」）を止める。</summary>
        internal static bool Quiet;

        private static readonly EffectList NoEffects = new EffectList();

        internal static int Fill(Smelter s, Humanoid user)
        {
            bool was = BoxOutdoor.Repeating;
            BoxOutdoor.Repeating = true;   // 箱の機能の「入るだけ繰り返す」後処理を止める
            // 🔴 重さの対策（2026-11-26 作者「shift+Eで炭焼き窯に木を入れる瞬間めっちゃ重くなるらしい」）:
            //   1個ごとにバニラが ZLog を2行・入れた音と光（m_oreAddedEffects / m_fuelAddedEffects）を1つ作っていた（窯は25個で 50行・25個）。
            //   入れている間はログを止め、音と光は空にして、最後に1回だけ出す（持ち主の端末で RPC がその場で走るときに効く）。
            EffectList ore = s.m_oreAddedEffects, fuel = s.m_fuelAddedEffects;
            s.m_oreAddedEffects = NoEffects; s.m_fuelAddedEffects = NoEffects;
            Quiet = true;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int n = 0;
            try { n = FillInner(s, user); return n; }
            finally
            {
                Quiet = false;
                s.m_oreAddedEffects = ore; s.m_fuelAddedEffects = fuel;
                BoxOutdoor.Repeating = was;
                try
                {
                    if (n > 0 && BoxOutdoor.Nv(s) is ZNetView nv && nv.IsValid() && nv.IsOwner())
                        (ore != null && ore.HasEffects() ? ore : fuel)?.Create(s.transform.position, s.transform.rotation);
                }
                catch (Exception) { }
                if (n > 0) Plugin.Log.LogInfo("[Everheim/炉] 一気に入れた時間 " + sw.ElapsedMilliseconds + "ms (" + n + "個)");
            }
        }

        private static int FillInner(Smelter s, Humanoid user)
        {
            ZNetView nv = BoxOutdoor.Nv(s);
            if (nv == null || !nv.IsValid()) return 0;
            ZDO zdo = nv.GetZDO();
            bool owner = nv.IsOwner() && !ForceNotOwner;
            Inventory inv = user.GetInventory();
            bool boxes = BoxCraft.OutdoorActive;

            bool pendingValid = _pending.TryGetValue(zdo.m_uid, out Pending p) && Time.time - p.Time < PendingSeconds;
            SmelterFillPlan.Effective(owner, StaleQueue ?? zdo.GetInt(ZDOVars.s_queued), StaleFuel ?? zdo.GetFloat(ZDOVars.s_fuel),
                pendingValid, p.Queue, p.Fuel, out int queued, out float fuel);

            var parts = new List<string>();
            bool full = true;
            int sentFuel = 0, sentOre = 0;

            // 燃料
            if (s.m_fuelItem != null && s.m_maxFuel > 0)
            {
                string name = s.m_fuelItem.m_itemData.m_shared.m_name;
                int space = SmelterFillPlan.FuelSpace(s.m_maxFuel, fuel);
                if (space > 0)
                {
                    full = false;
                    int have = inv.CountItems(name);
                    if (have < space && boxes)
                        BoxCraft.PullToPlayer(s.transform.position, new[] { s.m_fuelItem }, space - have, Boxes.FuelDisallow?.Value ?? "");
                    Switch sw = s.m_addWoodSwitch != null ? s.m_addWoodSwitch : s.m_addOreSwitch;
                    for (int i = 0; i < space; i++)
                    {
                        ItemDrop.ItemData it = FirstFree(inv, name);
                        if (it == null || !Call(OnAddFuel, s, sw, user, it)) break;
                        sentFuel++;
                    }
                    if (sentFuel > 0) parts.Add(name + " ×" + sentFuel);
                }
            }

            // 素材（変換元。m_conversion の順に全部の種類）
            if (s.m_maxOre > 0)
            {
                int space = SmelterFillPlan.OreSpace(s.m_maxOre, queued);
                if (space > 0)
                {
                    full = false;
                    foreach (Smelter.ItemConversion cv in s.m_conversion)
                    {
                        if (space <= 0) break;
                        if (cv?.m_from == null) continue;
                        string name = cv.m_from.m_itemData.m_shared.m_name;
                        int have = inv.CountItems(name);
                        if (have < space && boxes)
                            BoxCraft.PullToPlayer(s.transform.position, new[] { cv.m_from }, space - have, Boxes.OreDisallow?.Value ?? "");
                        Switch sw = s.m_addOreSwitch != null ? s.m_addOreSwitch : s.m_addWoodSwitch;
                        int put = 0;
                        int want = SmelterFillPlan.Take(inv.CountItems(name), space);   // 1並び1個の台の上限（InAmount>1 の窯は呼ぶたびに数が減り、先に尽きる）
                        for (int i = 0; i < want; i++)
                        {
                            ItemDrop.ItemData it = FirstFree(inv, name);
                            if (it == null || !Call(OnAddOre, s, sw, user, it)) break;
                            put++;
                        }
                        space -= put;
                        if (put > 0) { sentOre += put; parts.Add(name + " ×" + put); }
                    }
                }
            }

            int total = sentFuel + sentOre;
            if (total > 0)
            {
                if (!owner)
                    _pending[zdo.m_uid] = new Pending { Queue = queued + sentOre, Fuel = fuel + sentFuel, Time = Time.time };
                else
                    _pending.Remove(zdo.m_uid);
                user.Message(MessageHud.MessageType.Center, "$msg_added " + string.Join("  ", parts));
                Plugin.Log.LogInfo("[Everheim/炉] 一気に入れた " + Utils.GetPrefabName(s.gameObject)
                    + " 燃料+" + sentFuel + " 素材+" + sentOre + " (前 素材" + queued + "/" + s.m_maxOre + " 燃料" + Mathf.FloorToInt(fuel) + "/" + s.m_maxFuel + (owner ? "" : " 持ち主でない") + ")");
            }
            else
            {
                user.Message(MessageHud.MessageType.Center, full ? "$msg_itsfull" : "$msg_noprocessableitems");
            }
            return total;
        }
    }

    /// <summary>
    /// Shift＋E の判断だけ（ゲームの物を触らない・static の欄も持たない）。ゲームの外の試験からそのまま呼べる。
    ///   バニラの規則（Smelter を逆コンパイルして読んだ）: 燃料は「今 > 最大−1」なら満杯（1個ずつ +1）、素材は「並び ≥ 最大」なら満杯。
    /// </summary>
    internal static class SmelterFillPlan
    {
        /// <summary>今の数。持ち主でない端末は、覚えている「前の数＋送った数」との大きい方（ZDO が戻る前に続けて押しても超えない）。</summary>
        internal static void Effective(bool owner, int zdoQueue, float zdoFuel, bool pendingValid, int pendQueue, float pendFuel,
            out int queue, out float fuel)
        {
            queue = zdoQueue; fuel = zdoFuel;
            if (owner || !pendingValid) return;
            queue = Math.Max(queue, pendQueue);
            fuel = Math.Max(fuel, pendFuel);
        }

        /// <summary>燃料の空き（バニラの1個ずつの規則で入る数と同じ）。</summary>
        internal static int FuelSpace(int maxFuel, float fuel)
            => maxFuel <= 0 ? 0 : Math.Max(0, (int)Math.Floor(maxFuel - fuel));

        /// <summary>素材の空き。</summary>
        internal static int OreSpace(int maxOre, int queue)
            => maxOre <= 0 ? 0 : Math.Max(0, maxOre - queue);

        /// <summary>山 stack から空き space のうちいくつ取るか。</summary>
        internal static int Take(int stack, int space)
            => Math.Max(0, Math.Min(stack, space));
    }

    /// <summary>一気に入れている間だけ、バニラの1個ごとのログを止める。</summary>
    [HarmonyPatch(typeof(ZLog), nameof(ZLog.Log), new[] { typeof(object) })]
    public static class SmelterFillAll_ZLog_Log
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix() => !SmelterFillAll.Quiet;
    }

    [HarmonyPatch(typeof(Switch), nameof(Switch.Interact))]
    public static class SmelterFillAll_Switch_Interact
    {
        [HarmonyPriority(Priority.High)]
        private static bool Prefix(Switch __instance, Humanoid character, bool hold, bool alt, ref bool __result)
        {
            try
            {
                if (SmelterFillAll.Enabled == null || !SmelterFillAll.Enabled.Value) return true;
                if (character == null || character != Player.m_localPlayer || !SmelterFillAll.KeyHeld(alt)) return true;
                Smelter s = __instance.GetComponentInParent<Smelter>();
                if (s == null || (__instance != s.m_addOreSwitch && __instance != s.m_addWoodSwitch)) return true;
                if (hold) { __result = false; return false; }
                __result = SmelterFillAll.Fill(s, character) > 0;
                return false;
            }
            catch (Exception e)
            {
                FirstN.Log("smelter.fill", 3, "[Everheim/炉] 一気に入れるところで落ちた: " + e.Message);
                return true;
            }
        }
    }

    /// <summary>
    /// 試験の命令 everheim_smelterfill（tools/e2e/smelter_fill_fix.txt が使う）。結果をログに1行で出す（SMFILL_*）。
    ///   place 〈prefab〉      … 目の前 3m に台を置く（自分が持ち主）
    ///   give 〈prefab:数〉…   … 持ち物へ入れる（例 give Coal:30 CopperOre:15 TinOre:5）
    ///   fill [ore|fuel]       … いちばん近い Smelter の素材の口（既定）か燃料の口を、本物の道（Switch.Interact）で Shift 付きで押す。
    ///                           「台に増えた数＝持ち物から減った数」かつ「最大を超えない」なら SMFILL_OK、違えば SMFILL_NG
    ///   stale                 … 持ち主でない端末で、ZDO の数が戻ってくる前にもう一度押したのを再現する（前の fill の前の数を渡す）。
    ///                           1個も入らなければ SMFILL_STALE_OK、入れば SMFILL_STALE_NG
    /// </summary>
    internal static class SmelterFillAllTest
    {
        private const string Tag = "[Everheim/炉] ";
        private static int _lastQueueBefore = -1;
        private static float _lastFuelBefore = -1f;

        internal static void Install()
        {
            new Terminal.ConsoleCommand("everheim_smelterfill",
                "place <prefab> / give <prefab:数>... / fill [ore|fuel] / stale = 炉へ Shift+E で一気に入れるのを確かめる（SMFILL_* の行）",
                a =>
                {
                    try
                    {
                        Player p = Player.m_localPlayer;
                        if (p == null) { Plugin.Log.LogWarning(Tag + "SMFILL_NG プレイヤーがいない"); return; }
                        string sub = a.Length > 1 ? a[1].ToLowerInvariant() : "fill";
                        if (sub == "place") Place(p, a.Length > 2 ? a[2] : "smelter");
                        else if (sub == "give") Give(p, a.Args);
                        else if (sub == "stale") Stale(p);
                        else Fill(p, a.Length > 2 && a[2].ToLowerInvariant() == "fuel");
                    }
                    catch (Exception e) { Plugin.Log.LogWarning(Tag + "SMFILL_NG 命令で落ちた: " + e); }
                    finally
                    {
                        SmelterFillAll.ForceKey = false; SmelterFillAll.ForceNotOwner = false;
                        SmelterFillAll.StaleQueue = null; SmelterFillAll.StaleFuel = null;
                    }
                });
        }

        /// <summary>最後に置いた台。fill と stale はこの台へ入れる（前は「いちばん近い炉」を選び、同じ場所に重ねて置いた前の溶解炉へ入れていた・2026-11-27 の E2E）。</summary>
        private static GameObject _placed;

        private static void Place(Player p, string prefab)
        {
            GameObject pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(prefab) : null;
            if (pf == null) { Plugin.Log.LogWarning(Tag + "SMFILL_NG 台が無い: " + prefab); return; }
            if (_placed != null)
            {
                // 前の台は同じ場所にあるので消す（捨てワールドのテスト用の台だけ。自分で置いた物なので持ち主は自分）
                try { ZNetScene.instance.Destroy(_placed); }
                catch (Exception e) { Plugin.Log.LogWarning(Tag + "前の台を消せなかった: " + e.Message); }
                _placed = null;
            }
            Vector3 pos = p.transform.position + p.transform.forward * 3f;
            _placed = UnityEngine.Object.Instantiate(pf, pos, Quaternion.LookRotation(-p.transform.forward));
            Plugin.Log.LogInfo(Tag + "SMFILL_PLACED " + prefab);
        }

        private static void Give(Player p, string[] a)
        {
            for (int i = 2; i < a.Length; i++)
            {
                string[] kv = a[i].Split(':');
                int n = kv.Length > 1 ? int.Parse(kv[1]) : 1;
                if (ObjectDB.instance.GetItemPrefab(kv[0]) == null) { Plugin.Log.LogWarning(Tag + "SMFILL_NG 品が無い: " + kv[0]); continue; }
                p.GetInventory().AddItem(kv[0], n, 1, 0, 0L, "", false);
            }
            Plugin.Log.LogInfo(Tag + "SMFILL_GIVEN");
        }

        private static Smelter Nearest(Player p)
        {
            Smelter own = _placed != null ? _placed.GetComponentInChildren<Smelter>() : null;
            if (own != null) return own;
            Smelter best = null; float bd = 8f * 8f;
            foreach (Smelter s in UnityEngine.Object.FindObjectsByType<Smelter>(FindObjectsSortMode.None))
            {
                float d = (s.transform.position - p.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; best = s; }
            }
            return best;
        }

        private static int CountAll(Player p, Smelter s)
        {
            int n = 0;
            if (s.m_fuelItem != null) n += p.GetInventory().CountItems(s.m_fuelItem.m_itemData.m_shared.m_name);
            foreach (Smelter.ItemConversion cv in s.m_conversion)
                if (cv?.m_from != null) n += p.GetInventory().CountItems(cv.m_from.m_itemData.m_shared.m_name);
            return n;
        }

        private static void Fill(Player p, bool fuelSwitch)
        {
            Smelter s = Nearest(p);
            if (s == null) { Plugin.Log.LogWarning(Tag + "SMFILL_NG 近くに炉が無い"); return; }
            ZDO z = BoxOutdoor.Nv(s).GetZDO();
            int q0 = z.GetInt(ZDOVars.s_queued); float f0 = z.GetFloat(ZDOVars.s_fuel); int inv0 = CountAll(p, s);
            _lastQueueBefore = q0; _lastFuelBefore = f0;
            Switch sw = fuelSwitch ? s.m_addWoodSwitch : s.m_addOreSwitch;
            if (sw == null) sw = fuelSwitch ? s.m_addOreSwitch : s.m_addWoodSwitch;
            SmelterFillAll.ForceKey = true;
            bool r = sw.Interact(p, false, true);
            int q1 = z.GetInt(ZDOVars.s_queued); float f1 = z.GetFloat(ZDOVars.s_fuel); int inv1 = CountAll(p, s);
            int added = (q1 - q0) + Mathf.RoundToInt(f1 - f0);
            bool ok = added == inv0 - inv1 && q1 <= s.m_maxOre && f1 <= s.m_maxFuel + 0.01f;
            Plugin.Log.LogInfo(Tag + (ok ? "SMFILL_OK " : "SMFILL_NG ") + Utils.GetPrefabName(s.gameObject) + " r=" + r
                + " 素材 " + q0 + "→" + q1 + "/" + s.m_maxOre + " 燃料 " + f0 + "→" + f1 + "/" + s.m_maxFuel + " 持ち物 " + inv0 + "→" + inv1);
        }

        private static void Stale(Player p)
        {
            Smelter s = Nearest(p);
            if (s == null || _lastQueueBefore < 0) { Plugin.Log.LogWarning(Tag + "SMFILL_STALE_NG 先に fill を1回"); return; }
            ZDO z = BoxOutdoor.Nv(s).GetZDO();
            int q0 = z.GetInt(ZDOVars.s_queued); float f0 = z.GetFloat(ZDOVars.s_fuel); int inv0 = CountAll(p, s);
            // 1回目を「持ち主でない」で送ったことにして覚えさせ、2回目は古い数（1回目の前の数）で押す
            SmelterFillAll.ForceNotOwner = true;
            SmelterFillAll.StaleQueue = _lastQueueBefore; SmelterFillAll.StaleFuel = _lastFuelBefore;
            SmelterFillAll.Remember(z.m_uid, q0, f0);
            SmelterFillAll.ForceKey = true;
            s.m_addOreSwitch.Interact(p, false, true);
            int q1 = z.GetInt(ZDOVars.s_queued); float f1 = z.GetFloat(ZDOVars.s_fuel); int inv1 = CountAll(p, s);
            bool ok = q1 == q0 && Mathf.Approximately(f1, f0) && inv1 == inv0;
            Plugin.Log.LogInfo(Tag + (ok ? "SMFILL_STALE_OK " : "SMFILL_STALE_NG ") + Utils.GetPrefabName(s.gameObject)
                + " 素材 " + q0 + "→" + q1 + " 燃料 " + f0 + "→" + f1 + " 持ち物 " + inv0 + "→" + inv1);
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    internal static class SmelterFillAllTest_InitTerminal
    {
        private static void Postfix()
        {
            try { SmelterFillAllTest.Install(); }
            catch (Exception e) { FirstN.Log("smelter.fill.cmd", 1, "[Everheim/炉] 試験の命令を足せなかった: " + e.Message); }
        }
    }
}
