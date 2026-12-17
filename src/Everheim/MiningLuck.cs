using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 段のあるパッシブ「掘り当て」（2026-11-23 作者「task4.鉱石に関するパッシブスキル、」→ 選択式で「掘ると鉱石が増える」）。
    /// 鉱脈（MineRock5・MineRock）と壊すと物を落とす物（DropOnDestroyed＝鉱石の山・くず鉄の山など）から出た鉱石を拾うと、
    /// 1個ごとに 段×PctPerLevel%（初期 10%）で、同じ鉱石がもう1個手に入る。Lv1〜5・SP 1/1/2/2/3（軽量化-資材と鉱石と同じ）。
    ///
    /// 作りの理由: 鉱石を落とすのは岩の持ち主の端末で、掘った人の端末とは限らない（マルチ）。掘った人のスキルは掘った人の端末にしか無いので、
    /// 岩から出た鉱石の ZDO に印（everheim_mined）を付け、拾った人の端末で、その人の段で増やす（手腕の「採集でもう1つ」と同じく拾った人の手元に出す）。
    /// 印はその場で出た物にだけ付く。プレイヤーが落とした鉱石は新しい ZDO で印が無いので、落として拾い直しても増えない。
    /// </summary>
    internal static class MiningLuck
    {
        internal const string Id = "mineluck";
        internal const string Section = "109_MiningLuck";
        internal const string Tag = "[Everheim] 掘り当て: ";
        internal static readonly int MinedKey = "everheim_mined".GetStableHashCode();

        public static ConfigEntry<string> Sp, Items;
        public static ConfigEntry<float> Pct;

        public static void Bind(ConfigFile c)
        {
            Sp = c.Bind(Section, "Sp", "1,1,2,2,3", "掘り当ての Lv1〜5 に上げる SP（カンマ区切り）。");
            Pct = c.Bind(Section, "PctPerLevel", 10f, "掘り当ての、1段あたりの「拾った鉱石1個がもう1個になる」確率（%）。");
            Items = c.Bind(Section, "Items", "*Ore,*OreNew,*Scrap",
                "掘り当てで増える品（prefab 名・* は前後の一致）。鉱脈・鉱石の山から出たものだけが対象。");
            ServerConfig.Register("mlSp", () => Sp.Value);
            ServerConfig.Register("mlPct", () => Pct.Value.ToString(CultureInfo.InvariantCulture));
            ServerConfig.Register("mlItems", () => Items.Value);
        }

        internal static int SpAt(int lv)
        {
            string[] p = (ServerConfig.GetString("mlSp", Sp?.Value ?? "1,1,2,2,3") ?? "").Split(',');
            return lv >= 1 && lv <= p.Length && int.TryParse(p[lv - 1].Trim(), out int v) ? Math.Max(0, v) : 1;
        }

        internal static float Frac(int lv) => Mathf.Clamp01(lv * ServerConfig.GetFloat("mlPct", Pct?.Value ?? 10f) / 100f);

        internal static string TipAt(int lv, bool ja) => (ja ? "鉱石がもう1個 " : "Extra ore ") + Mathf.RoundToInt(Frac(lv) * 100f) + "%";

        /// <summary>効いている段（オフなら 0）。</summary>
        internal static int Level(Player p)
        {
            SkillState st = p != null ? SkillSystem.Of(p) : null;
            if (st == null || st.PassiveOff.Contains(Id)) return 0;
            return st.RankOf(Id);
        }

        private static string _patsRaw;
        private static readonly List<string> _pats = new List<string>();
        internal static bool IsOre(string prefab)
        {
            if (string.IsNullOrEmpty(prefab)) return false;
            string raw = ServerConfig.GetString("mlItems", Items?.Value ?? "*Ore,*OreNew,*Scrap");
            if (raw != _patsRaw)
            {
                _patsRaw = raw; _pats.Clear();
                foreach (string s in (raw ?? "").Split(',')) if (s.Trim().Length > 0) _pats.Add(s.Trim());
            }
            foreach (string pt in _pats)
            {
                bool head = pt.StartsWith("*"), tail = pt.EndsWith("*");
                string core = pt.Trim('*');
                if (head && tail ? prefab.IndexOf(core, StringComparison.OrdinalIgnoreCase) >= 0
                    : head ? prefab.EndsWith(core, StringComparison.OrdinalIgnoreCase)
                    : tail ? prefab.StartsWith(core, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(prefab, core, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        // ---------------- 岩から出た物に印を付ける（岩の持ち主の端末）
        private static int _scope;
        private static readonly List<ItemDrop> _spawned = new List<ItemDrop>();
        internal static void Enter() { _scope++; }
        internal static void OnItemAwake(ItemDrop d) { if (_scope > 0 && d != null) _spawned.Add(d); }
        internal static void Exit()
        {
            if (--_scope > 0) return;
            _scope = 0;
            foreach (ItemDrop d in _spawned)
            {
                if (d == null) continue;
                ZNetView nv = d.GetComponent<ZNetView>();
                ZDO zdo = nv != null && nv.IsValid() ? nv.GetZDO() : null;
                if (zdo != null && IsOre(Utils.GetPrefabName(d.gameObject))) zdo.Set(MinedKey, true);
            }
            _spawned.Clear();
        }

        /// <summary>拾った分の増え（1個ごとに確率）を計算する。試験からも呼ぶ。</summary>
        internal static int Roll(int count, int lv)
        {
            float f = Frac(lv);
            if (f <= 0f || count <= 0) return 0;
            int n = 0;
            for (int i = 0; i < count; i++) if (UnityEngine.Random.value < f) n++;
            return n;
        }

        /// <summary>試験用: 最後に増えた数（ログと expect で見る）。</summary>
        internal static int LastBonus;

        // ------------------------------------------------ 試験の命令（通し試験 tools/e2e/gacha_fix.txt から）
        //   everheim_mineluck rank <0-5>  自分の掘り当ての段を直に決める（SP は使わない・試験用）
        //   everheim_mineluck spawn        目の前に銅の鉱床（rock4_copper）を置く（次の命令の前に1〜2秒待つ）
        //   everheim_mineluck break        置いた鉱床の塊を全部割る（バニラの MineRock5.DamageArea を通す）→ 出た鉱石に印が付いたかを数える
        //   everheim_mineluck pick         近く（15m）の鉱石を全部拾い、拾った数と増えた数を数える
        //   everheim_mineluck plain [N]    印の無い銅鉱石を N 個（初期 30）置く（落とした物は増えないことの試し）
        private static GameObject _rock;
        private static int _pickPicked, _pickBonus;
        internal static void InstallCommand()
        {
            new Terminal.ConsoleCommand("everheim_mineluck", "rank N | spawn | break | pick | plain [N] = 掘り当ての試験（MINELUCK_*）",
                a => { try { Cmd(a); } catch (Exception e) { Plugin.Log.LogWarning(Tag + "試験で落ちた: " + e); } }, isCheat: true);
        }

        private static void Cmd(Terminal.ConsoleEventArgs a)
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            string sub = a.Length > 1 ? a[1].ToLowerInvariant() : "";
            Vector3 front = p.transform.position + p.transform.forward * 3f;
            if (ZoneSystem.instance != null) front.y = ZoneSystem.instance.GetGroundHeight(front);
            switch (sub)
            {
                case "rank":
                    {
                        SkillState st = SkillSystem.Of(p);
                        int lv = a.Length > 2 && int.TryParse(a[2], out int v) ? Mathf.Clamp(v, 0, 5) : 5;
                        st.Rank[Id] = lv; st.PassiveOff.Remove(Id);
                        SkillSystem.Save(p, st);
                        Plugin.Log.LogInfo(Tag + $"MINELUCK_RANK {Level(p)}");
                        break;
                    }
                case "spawn":
                    {
                        // 割れる前の岩（Destructible）と割れた後の鉱脈（MineRock5）が別の prefab の見込みなので、割れた後の方を先に試す
                        GameObject pf = ZNetScene.instance.GetPrefab("rock4_copper_frac") ?? ZNetScene.instance.GetPrefab("rock4_copper");
                        if (_rock != null) ZNetScene.instance.Destroy(_rock);
                        _rock = pf != null ? UnityEngine.Object.Instantiate(pf, front, Quaternion.identity) : null;
                        Plugin.Log.LogInfo(Tag + $"鉱床を置いた {(pf != null ? pf.name : "なし")}・MineRock5 {(_rock != null && _rock.GetComponentInChildren<MineRock5>(true) != null)}・Destructible {(_rock != null && _rock.GetComponentInChildren<Destructible>(true) != null)}");
                        break;
                    }
                case "break":
                    {
                        // 銅の鉱床の MineRock5 は prefab の根ではなく子に付いている（2026-11-24 の E2E で GetComponent が null だった）
                        MineRock5 mr = _rock != null ? _rock.GetComponentInChildren<MineRock5>(true) : null;
                        if (mr == null) { Plugin.Log.LogWarning(Tag + "鉱床が無い（先に spawn）"); break; }
                        var areas = Traverse.Create(mr).Field("m_hitAreas").GetValue() as System.Collections.IList;
                        int n = areas != null ? areas.Count : 0, broke = 0;
                        var dmg = AccessTools.Method(typeof(MineRock5), "DamageArea");
                        for (int i = 0; i < n; i++)
                        {
                            HitData hit = new HitData { m_point = front, m_toolTier = 100 };
                            hit.m_damage.m_pickaxe = 100000f;
                            if ((bool)dmg.Invoke(mr, new object[] { i, hit })) broke++;
                        }
                        int marked = 0, plain = 0;
                        foreach (ItemDrop d in UnityEngine.Object.FindObjectsOfType<ItemDrop>())
                        {
                            if (d == null || Vector3.Distance(d.transform.position, front) > 15f || !IsOre(Utils.GetPrefabName(d.gameObject))) continue;
                            ZNetView nv = d.GetComponent<ZNetView>();
                            // 地面の山へ足して消した物（DropStacking.MergeOnGround）は、このフレームの間は検索に残るが ZDO はもう無い。数えない（2026-11-24 の E2E で「印なし 94」と数えた）
                            if (nv == null || !nv.IsValid()) continue;
                            if (nv.GetZDO().GetBool(MinedKey)) marked += d.m_itemData.m_stack; else plain += d.m_itemData.m_stack;
                        }
                        Plugin.Log.LogInfo(Tag + $"塊 {n} のうち {broke} を割った・印つきの鉱石 {marked}・印なし {plain}");
                        if (marked > 0 && plain == 0) Plugin.Log.LogInfo(Tag + "MINELUCK_MARK_OK");
                        break;
                    }
                case "plain":
                    {
                        int n = a.Length > 2 && int.TryParse(a[2], out int v) ? v : 30;
                        GameObject pf = ObjectDB.instance.GetItemPrefab("CopperOre");
                        for (int i = 0; i < n; i++) UnityEngine.Object.Instantiate(pf, front + new Vector3(UnityEngine.Random.Range(-1f, 1f), 0.5f, UnityEngine.Random.Range(-1f, 1f)), Quaternion.identity);
                        Plugin.Log.LogInfo(Tag + $"印なしの銅鉱石を {n} 個置いた");
                        break;
                    }
                case "pick":
                    {
                        _pickPicked = 0; _pickBonus = 0;
                        int before = p.GetInventory().CountItems("$item_copperore");
                        int marked = 0, found = 0, failed = 0;
                        // 本体の Humanoid.Pickup は移動中（IsTeleporting）だと黙って false を返す（2026-11-24 の3回目の E2E で全部拾えなかった）。台本は拾う前に ready で待つ
                        if (p.IsTeleporting()) Plugin.Log.LogWarning(Tag + "移動中なので拾えない（台本は ready で待つ）");
                        foreach (ItemDrop d in UnityEngine.Object.FindObjectsOfType<ItemDrop>())
                        {
                            if (d == null || Vector3.Distance(d.transform.position, p.transform.position) > 15f || !IsOre(Utils.GetPrefabName(d.gameObject))) continue;
                            ZNetView nv = d.GetComponent<ZNetView>();
                            bool m = nv != null && nv.IsValid() && nv.GetZDO().GetBool(MinedKey);
                            int stack = d.m_itemData.m_stack;
                            LastBonus = 0;
                            found++;
                            if (p.Pickup(d.gameObject, false, false)) { _pickPicked += stack; _pickBonus += LastBonus; if (m) marked += stack; }
                            else failed++;
                        }
                        int after = p.GetInventory().CountItems("$item_copperore");
                        Plugin.Log.LogInfo(Tag + $"近くの鉱石 {found} 山・拾えなかった {failed} 山・移動中 {p.IsTeleporting()}");
                        Plugin.Log.LogInfo(Tag + $"拾った {_pickPicked}（うち印つき {marked}）・増えた {_pickBonus}・持ち物の銅鉱石 {before} → {after}（Lv{Level(p)}・{Mathf.RoundToInt(Frac(Level(p)) * 100f)}%）");
                        if (after - before == _pickPicked + _pickBonus)
                        {
                            if (marked > 0 && _pickBonus > 0) Plugin.Log.LogInfo(Tag + "MINELUCK_BONUS_OK");
                            if (marked == 0 && _pickPicked > 0 && _pickBonus == 0) Plugin.Log.LogInfo(Tag + "MINELUCK_PLAIN_OK");
                            if (marked > 0 && Level(p) == 0 && _pickBonus == 0) Plugin.Log.LogInfo(Tag + "MINELUCK_OFF_OK");
                        }
                        break;
                    }
            }
        }
    }

    [HarmonyPatch(typeof(MineRock5), "DamageArea")]
    public static class MiningLuck_MineRock5
    {
        private static void Prefix() => MiningLuck.Enter();
        private static void Finalizer() => MiningLuck.Exit();
    }

    [HarmonyPatch(typeof(MineRock), "RPC_Hit")]
    public static class MiningLuck_MineRock
    {
        private static void Prefix() => MiningLuck.Enter();
        private static void Finalizer() => MiningLuck.Exit();
    }

    [HarmonyPatch(typeof(DropOnDestroyed), "OnDestroyed")]
    public static class MiningLuck_DropOnDestroyed
    {
        private static void Prefix() => MiningLuck.Enter();
        private static void Finalizer() => MiningLuck.Exit();
    }

    [HarmonyPatch(typeof(ItemDrop), "Awake")]
    public static class MiningLuck_ItemAwake
    {
        private static void Postfix(ItemDrop __instance) => MiningLuck.OnItemAwake(__instance);
    }

    /// <summary>拾った人の端末で、印の付いた鉱石を拾えたら段に応じて増やす。</summary>
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.Pickup))]
    public static class MiningLuck_Pickup
    {
        private static void Prefix(Humanoid __instance, GameObject go, out ItemDrop.ItemData __state)
        {
            __state = null;
            try
            {
                Player p = __instance as Player;
                if (p == null || p != Player.m_localPlayer || go == null || MiningLuck.Level(p) <= 0) return;
                ItemDrop d = go.GetComponent<ItemDrop>();
                ZNetView nv = go.GetComponent<ZNetView>();
                ZDO zdo = nv != null && nv.IsValid() ? nv.GetZDO() : null;
                if (d == null || zdo == null || !zdo.GetBool(MiningLuck.MinedKey)) return;
                if (!MiningLuck.IsOre(Utils.GetPrefabName(go))) return;
                __state = d.m_itemData.Clone();
                if (__state.m_dropPrefab == null) __state.m_dropPrefab = ObjectDB.instance?.GetItemPrefab(Utils.GetPrefabName(go));
            }
            catch (Exception e) { FirstN.Log("ml_pre", 3, MiningLuck.Tag + "拾う前で落ちた: " + e.Message); __state = null; }
        }

        private static void Postfix(Humanoid __instance, bool __result, ItemDrop.ItemData __state)
        {
            if (!__result || __state == null) return;
            try
            {
                Player p = (Player)__instance;
                int lv = MiningLuck.Level(p);
                int bonus = MiningLuck.Roll(__state.m_stack, lv);
                MiningLuck.LastBonus = bonus;
                Plugin.Log.LogInfo(MiningLuck.Tag + $"{__state.m_shared.m_name} ×{__state.m_stack} を拾った（Lv{lv}）→ +{bonus}");
                if (bonus <= 0) return;
                ItemDrop.ItemData extra = __state.Clone();
                extra.m_stack = bonus;
                if (!p.GetInventory().AddItem(extra) && extra.m_dropPrefab != null)
                    ItemDrop.DropItem(extra, bonus, p.transform.position + p.transform.forward + Vector3.up, Quaternion.identity);
                bool ja = Localization.instance != null && Localization.instance.GetSelectedLanguage() == "Japanese";
                p.Message(MessageHud.MessageType.TopLeft, (ja ? "掘り当て " : "Lucky strike ") + Localization.instance.Localize(__state.m_shared.m_name) + " +" + bonus);
            }
            catch (Exception e) { FirstN.Log("ml_post", 3, MiningLuck.Tag + "拾った後で落ちた: " + e.Message); }
        }
    }
}
