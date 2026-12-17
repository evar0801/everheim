using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 通し試験 slots_fix 用の確かめのコマンド（2026-11-23・task3/5/8/10）。結果はログの「[slotsfix]」の行に出し、台本の expect log で見る。
    ///   everheim_slotsfix pool                       装飾の枠の数・装身具の枠が使えるか
    ///   everheim_slotsfix wear &lt;種類&gt;              持ち物に足して装備する（util:&lt;prefab&gt; / trinket / backpack / codex / tome / earring）
    ///   everheim_slotsfix acc &lt;印&gt;                 着けているアクセサリーの数と、そのうち装飾の枠に入っている数
    ///   everheim_slotsfix tip &lt;種類&gt;               その品の説明に「装着: 装飾」の行があるか
    ///   everheim_slotsfix ground &lt;prefab&gt; &lt;数&gt;     1個ずつ地面に出し（バニラの木・岩・精錬炉と同じ OnCreateNew）、山の数と合計を出す
    ///   everheim_slotsfix hands &lt;印&gt;               右手・左手の品
    /// </summary>
    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    internal static class SlotsFixProbe
    {
        private const string T = "[slotsfix] ";
        [NoCarry] private static bool _done;

        private static void Postfix()
        {
            if (_done) return;
            _done = true;
            new Terminal.ConsoleCommand("everheim_slotsfix", "[pool|wear|acc|tip|ground|hands] 通し試験 slots_fix の確かめ", Run, isCheat: true);
        }

        private static void Log(Terminal.ConsoleEventArgs args, string s)
        {
            Plugin.Log.LogInfo(T + s);
            try { args.Context?.AddString(T + s); } catch { }
        }

        private static void Run(Terminal.ConsoleEventArgs args)
        {
            try
            {
                Player p = Player.m_localPlayer;
                string sub = args.Length > 1 ? args[1].ToLowerInvariant() : "pool";
                string a2 = args.Length > 2 ? args[2] : "";
                switch (sub)
                {
                    case "pool": Pool(args); return;
                    case "wear": Wear(args, p, a2); return;
                    case "acc": Acc(args, p, a2); return;
                    case "tip": Tip(args, a2); return;
                    case "ground": Ground(args, p, a2, args.Length > 3 && int.TryParse(args[3], out int n) ? n : 10); return;
                    case "hands": Hands(args, p, a2); return;
                    case "bag": Bag(args, p, a2); return;
                    case "item": Item(args, p, a2, args.Length > 3 ? args[3] : ""); return;
                }
                Log(args, "知らない命令 " + sub);
            }
            catch (Exception e) { Plugin.Log.LogWarning(T + "落ちた: " + e); }
        }

        private static void Pool(Terminal.ConsoleEventArgs args)
        {
            Type slotT = AccessTools.TypeByName("ExtraSlots.Slots+Slot");
            if (!(AccessTools.Field(AccessTools.TypeByName("ExtraSlots.Slots"), "slots")?.GetValue(null) is Array arr) || slotT == null) { Log(args, "pool ExtraSlots が無い"); return; }
            FieldInfo fid = AccessTools.Field(slotT, "_id");
            PropertyInfo act = AccessTools.Property(slotT, "IsActive");
            MethodInfo fits = AccessTools.Method(slotT, "ItemFits");
            int util = 0; bool trinket = false; var custom = new List<string>();
            foreach (object s in arr)
            {
                if (s == null) continue;
                string id = fid.GetValue(s) as string;
                bool on = (bool)act.GetValue(s, null);
                if (!on) continue;
                if (id == "Utility" || (id != null && id.StartsWith("ExtraUtility", StringComparison.Ordinal))) util++;
                else if (id == "Trinket") trinket = true;
                else if (id != null && id.StartsWith("Everheim", StringComparison.Ordinal)) custom.Add(id);
            }
            Log(args, $"pool util={util} trinket={(trinket ? "on" : "off")} custom={custom.Count}");
        }

        private static GameObject Find(string kind)
        {
            if (ObjectDB.instance == null) return null;
            if (kind.StartsWith("util:", StringComparison.Ordinal)) return ObjectDB.instance.GetItemPrefab(kind.Substring(5));
            if (kind == "backpack") return ObjectDB.instance.GetItemPrefab("bp_explorer");
            if (kind == "spellbook") return ObjectDB.instance.GetItemPrefab("BMR_SpellBook");
            foreach (GameObject go in ObjectDB.instance.m_items)
            {
                ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                if (d?.m_itemData?.m_shared == null) continue;
                var it = d.m_itemData;
                string n = it.m_shared.m_name ?? "";
                switch (kind)
                {
                    case "trinket": if (it.m_shared.m_itemType == ItemDrop.ItemData.ItemType.Trinket) return go; break;
                    case "tome": if (n.StartsWith("$bmp_") && (n.EndsWith("_magicbook") || n.EndsWith("tome"))) return go; break;
                    case "earring": if (n.StartsWith("$bmp_") && n.EndsWith("_earring")) return go; break;
                    case "codex": if (ModSlots.IsSpecial(it) && n.IndexOf("codex", StringComparison.OrdinalIgnoreCase) >= 0) return go; break;
                }
            }
            if (kind == "codex")   // 名前で見つからなければ、魔典の判定に合う品（背負い袋・魔導書・イヤリング以外）
                foreach (GameObject go in ObjectDB.instance.m_items)
                {
                    var it = go?.GetComponent<ItemDrop>()?.m_itemData;
                    if (it?.m_shared == null || !ModSlots.IsSpecial(it)) continue;
                    string n = it.m_shared.m_name ?? "";
                    if (go.name == "bp_explorer" || go.name == "BMR_SpellBook" || n.StartsWith("$bmp_")) continue;
                    return go;
                }
            return null;
        }

        private static void Wear(Terminal.ConsoleEventArgs args, Player p, string kind)
        {
            GameObject pf = Find(kind);
            if (p == null || pf == null) { Log(args, $"wear {kind} 品が無い"); return; }
            ItemDrop.ItemData it = null;
            if (p.GetInventory().AddItem(pf, 1))
                foreach (ItemDrop.ItemData x in p.GetInventory().GetAllItems())
                    if (x.m_dropPrefab == pf && !p.IsItemEquiped(x)) it = x;
            if (it == null) { Log(args, $"wear {kind} 持ち物に入らない"); return; }
            bool ok = p.EquipItem(it, true);
            Log(args, $"wear {kind} {pf.name} equip={ok} on={p.IsItemEquiped(it)} accessory={ModSlots.IsAccessory(it)}");
        }

        private static void Acc(Terminal.ConsoleEventArgs args, Player p, string label)
        {
            if (p == null) return;
            Type slotT = AccessTools.TypeByName("ExtraSlots.Slots+Slot");
            var arr = AccessTools.Field(AccessTools.TypeByName("ExtraSlots.Slots"), "slots")?.GetValue(null) as Array;
            FieldInfo fid = AccessTools.Field(slotT, "_id");
            PropertyInfo item = AccessTools.Property(slotT, "Item");
            var inPool = new HashSet<ItemDrop.ItemData>();
            if (arr != null)
                foreach (object s in arr)
                {
                    string id = s == null ? null : fid.GetValue(s) as string;
                    if (id == "Utility" || (id != null && id.StartsWith("ExtraUtility", StringComparison.Ordinal)))
                        if (item.GetValue(s, null) is ItemDrop.ItemData x) inPool.Add(x);
                }
            int on = 0, pooled = 0; var names = new List<string>();
            foreach (ItemDrop.ItemData it in p.GetInventory().GetAllItems())
            {
                if (!ModSlots.IsAccessory(it) || !p.IsItemEquiped(it)) continue;
                on++;
                if (inPool.Contains(it)) pooled++;
                names.Add((it.m_dropPrefab != null ? it.m_dropPrefab.name : it.m_shared.m_name) + (inPool.Contains(it) ? "" : "(枠の外)"));
            }
            Log(args, $"acc {label} on={on} inpool={pooled} [{string.Join(", ", names.ToArray())}]");
        }

        private static void Tip(Terminal.ConsoleEventArgs args, string kind)
        {
            GameObject pf = Find(kind);
            if (pf == null) { Log(args, $"tip {kind} 品が無い"); return; }
            var it = pf.GetComponent<ItemDrop>().m_itemData;
            string tip = ItemDrop.ItemData.GetTooltip(it, 1, false, Game.m_worldLevel, -1);
            string want = Localization.instance.Localize("$exsl_slot_equipment_utility_label");
            bool ok = tip != null && (tip.Contains("装着: <color=orange>") || tip.Contains("Slot: <color=orange>"));
            Log(args, $"tip {kind} tag={(ok ? "ok" : "none")} ({want})");
            if (!ok)
            {
                MethodInfo m = AccessTools.Method(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetTooltip),
                    new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool) });
                var info = m == null ? null : Harmony.GetPatchInfo(m);
                var who = new List<string>();
                if (info != null)
                {
                    foreach (var x in info.Prefixes) who.Add("pre:" + x.owner + "(" + x.priority + ")");
                    foreach (var x in info.Postfixes) who.Add("post:" + x.owner + "(" + x.priority + ")");
                    foreach (var x in info.Transpilers) who.Add("tr:" + x.owner);
                }
                Log(args, $"tip {kind} 当てている mod: {string.Join(", ", who.ToArray())} 末尾: {(tip ?? "").Replace('\n', '/').Substring(Math.Max(0, (tip ?? "").Length - 120))}");
            }
        }

        private static void Ground(Terminal.ConsoleEventArgs args, Player p, string prefab, int n)
        {
            GameObject pf = ObjectDB.instance?.GetItemPrefab(prefab);
            if (p == null || pf == null) { Log(args, $"ground {prefab} 品が無い"); return; }
            Vector3 c = p.transform.position + p.transform.forward * 2.5f + Vector3.up * 0.5f;
            foreach (ItemDrop d in UnityEngine.Object.FindObjectsOfType<ItemDrop>())   // 前の残りを片づける
                if (d != null && d.name.StartsWith(prefab + "(", StringComparison.Ordinal) && (d.transform.position - c).sqrMagnitude < 100f)
                    d.GetComponent<ZNetView>()?.Destroy();
            for (int i = 0; i < n; i++)
                ItemDrop.OnCreateNew(UnityEngine.Object.Instantiate(pf, c + UnityEngine.Random.insideUnitSphere * 0.3f, Quaternion.identity));
            int piles = 0, total = 0;
            foreach (ItemDrop d in UnityEngine.Object.FindObjectsOfType<ItemDrop>())
                if (d != null && d.name.StartsWith(prefab + "(", StringComparison.Ordinal) && (d.transform.position - c).sqrMagnitude < 100f && d.GetComponent<ZNetView>().IsValid())
                { piles++; total += d.m_itemData.m_stack; }
            Log(args, $"ground {prefab} piles={piles} total={total}");
        }

        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> FR = AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_rightItem");
        private static readonly AccessTools.FieldRef<Humanoid, ItemDrop.ItemData> FL = AccessTools.FieldRefAccess<Humanoid, ItemDrop.ItemData>("m_leftItem");

        /// <summary>Backpacks が覚えている背負う袋（＝開ける袋）と、背中の見た目の名前、2つの袋の装備と枠。</summary>
        private static void Bag(Terminal.ConsoleEventArgs args, Player p, string label)
        {
            if (p == null) return;
            Type vt = AccessTools.TypeByName("Backpacks.Visual");
            var dict = AccessTools.Field(vt, "visuals")?.GetValue(null) as System.Collections.IDictionary;
            VisEquipment ve = p.GetComponent<VisEquipment>();
            object v = dict != null && ve != null && dict.Contains(ve) ? dict[ve] : null;
            var worn = v == null ? null : AccessTools.Field(vt, "equippedBackpackItem")?.GetValue(v) as ItemDrop.ItemData;
            string vis = v == null ? "" : AccessTools.Field(vt, "backpackItem")?.GetValue(v) as string;
            string W(ItemDrop.ItemData it) => it == null ? "none" : (it.m_dropPrefab != null ? it.m_dropPrefab.name : it.m_shared.m_name);
            string st = "";
            foreach (string pf in new[] { "bp_explorer", "BMR_SpellBook" })
            {
                int n = 0, eq = 0;
                foreach (ItemDrop.ItemData it in p.GetInventory().GetAllItems())
                    if (it.m_dropPrefab != null && it.m_dropPrefab.name == pf) { n++; if (p.IsItemEquiped(it)) eq++; }
                st += $" {pf}={n}/{eq}";
            }
            Log(args, $"bag {label} worn={W(worn)} visual={(string.IsNullOrEmpty(vis) ? "none" : vis)} open={W(worn)}{st}");
        }

        private static void Item(Terminal.ConsoleEventArgs args, Player p, string prefab, string label)
        {
            if (p == null) return;
            int n = 0, eq = 0;
            foreach (ItemDrop.ItemData it in p.GetInventory().GetAllItems())
                if (it.m_dropPrefab != null && it.m_dropPrefab.name == prefab) { n++; if (it.m_equipped || p.IsItemEquiped(it)) eq++; }
            Log(args, $"item {label} {prefab} count={n} equipped={eq}");
        }

        private static void Hands(Terminal.ConsoleEventArgs args, Player p, string label)
        {
            if (p == null) return;
            string N(ItemDrop.ItemData it) => it == null ? "none" : (it.m_dropPrefab != null ? it.m_dropPrefab.name : it.m_shared.m_name);
            Log(args, $"hands {label} R={N(FR(p))} L={N(FL(p))}");
        }
    }
}
