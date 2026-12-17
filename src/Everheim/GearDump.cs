using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **装備の実数値（防御力・ダメージ・セット効果）を TSV に吐く**（検証専用・既定は無効）。
    ///
    /// なぜ要るか（2026-09-14・「黒い森の防具4系統の強さを決める」から）:
    ///   防具の防御力も武器のダメージも **cfg には一切露出していない**（Therzie 系は
    ///   `Crafting Costs` しか公開していない）。値はプレハブ側にあるので、
    ///   `refs/dumps/assembly_valheim_1.0.txt` のようなコードダンプを検索しても出てこない。
    ///   ⇒ **実行中の ObjectDB から読むのが唯一の一次ソース**。
    ///
    /// 🔴 ここで採れるのは「**実効値**」＝他 mod のパッチまで当たった後の値。
    ///   バニラも mod 装備も同じ土俵で並ぶので、比較表の材料としてはこれが正しい。
    ///   🔴 例外は防御の丸め（[V-212]）: `armor` / `armorPerLevel` は Everheim が上限へ丸める**前**、
    ///   丸めた後の実効値は末尾の `armorApplied` / `armorPerLevelApplied` に出す。
    ///
    /// 🔴 **ワールド生成は要らない。** ObjectDB は起動直後に揃うので、
    ///   専用サーバーを立てて止めるだけで済む（`tools/verify_boot.ps1`）。
    /// </summary>
    internal static class GearDumpConfig
    {
        public const string Section = "52_GearDump";

        public static ConfigEntry<bool> DumpGear;

        public static void Bind(ConfigFile config)
        {
            DumpGear = config.Bind(
                Section, "DumpGear", false,
                "起動時に、ObjectDB にある全アイテムの実数値を TSV へ書き出す（検証専用）。\n" +
                "出力先: `BepInEx/config/Everheim/gear/items.tsv` と `recipes.tsv`。\n" +
                "🔴 **実運用では false のままにする**（起動が数秒延びるだけで害は無いが、無駄）。");
        }
    }

    /// <summary>
    /// `ZoneSystem.Start` の後で吐く。
    ///
    /// 🔴 **`ZNetScene.Awake` では早すぎた**（2026-09-14 実測）。専用サーバーでは
    /// その時点で `ObjectDB.instance` がまだ null で、1件も吐けなかった。
    /// ObjectDB に item を足す mod（ItemManager 系・Therzie 系）は
    /// `ObjectDB.Awake` / `CopyOtherDB` の Postfix で足すので、
    /// **それより確実に後ろ**である ZoneSystem.Start まで待つ。
    /// 🔴 2026-11-22: ZoneSystem.Start の瞬間ではまだ早い。JudesEquipment はその後で自分の品（板金・戦士・蛮族）を作り直し、
    ///   黒い森の系統（毎秒の見張りが当て直す）と装備調整のレシピ（インベントリを開いたときに当て直す）が一度消える。
    ///   その瞬間を吐くと、表ではその品だけ元の mod の値に見えた。ZoneSystem.Start から DelaySec 待ち、レシピを当て直してから吐く。
    /// </summary>
    [HarmonyPatch(typeof(ZoneSystem), "Start")]
    public static class ZoneSystem_Start_GearDump
    {
        private const float DelaySec = 15f;
        private static bool _done;
        private static float _dueAt = -1f;

        private static void Postfix()
        {
            if (GearDumpConfig.DumpGear == null || !GearDumpConfig.DumpGear.Value) return;
            if (_done || _dueAt > 0f) return;
            _dueAt = Time.time + DelaySec;
        }

        /// <summary>ZNetScene.Update から毎フレーム呼ぶ。期限が来たら1回だけ吐く。</summary>
        internal static void Tick()
        {
            if (_dueAt < 0f || Time.time < _dueAt) return;
            _dueAt = -1f;
            try { GearTweaks.ApplyItemsIfChanged("GearDump の前"); }
            catch (Exception e) { Plugin.Log.LogWarning($"[GearDump] レシピの当て直しに失敗（そのまま吐く）: {e.Message}"); }
            Dump();
        }

        private static void Dump()
        {
            if (_done) return;

            ObjectDB db = ObjectDB.instance;
            if (db == null)
            {
                Plugin.Log.LogWarning("[GearDump] ObjectDB.instance が null。吐けなかった。");
                return;
            }
            _done = true;

            try
            {
                string dir = Path.Combine(BepInEx.Paths.ConfigPath, Path.Combine("Everheim", "gear"));
                Directory.CreateDirectory(dir);

                // 🔴 **日本語名も一緒に吐く**（2026-09-14 に追加）。
                // 英語の prefab 名だけの表は読めず、バランス判断ができなかった。
                // バニラの公式和名はゲームが持っているので、言語を切り替えて `Localize()` を通すだけでよい。
                // 日本語を持たない mod はここで英語のまま出る ＝ **翻訳が要る対象がそのまま可視化される**。
                string langBefore = null;
                try
                {
                    langBefore = Localization.instance.GetSelectedLanguage();
                    Localization.instance.SetLanguage("Japanese");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"[GearDump] 言語切替に失敗（英語のまま出す）: {e.Message}");
                }

                int items = DumpItems(db, Path.Combine(dir, "items.tsv"));
                int recipes = DumpRecipes(db, Path.Combine(dir, "recipes.tsv"));
                int ses = DumpStatusEffects(db, Path.Combine(dir, "statuseffects.tsv"));
                int exts = DumpStationExtensions(Path.Combine(dir, "station_extensions.tsv"));
                int srcs = 0;
                try { srcs = DumpSources(Path.Combine(dir, "sources.tsv")); }
                catch (Exception e) { Plugin.Log.LogWarning($"[GearDump] sources.tsv に失敗（他の表は吐いた）: {e.Message}"); }
                Plugin.Log.LogInfo($"[GearDump] sources={srcs}");
                // 2026-11-30: 項目を選ばず全部書き出す（items_full・recipes_full・attack_objects_full）
                try { Plugin.Log.LogInfo("[GearDump] full " + GearDumpFull.Write(db, dir)); }
                catch (Exception e) { Plugin.Log.LogWarning($"[GearDump] full に失敗（他の表は吐いた）: {e}"); }

                // 🔴 検証サーバーとはいえ、切り替えた言語は戻しておく（他モジュールが文言を見るため）。
                if (langBefore != null)
                {
                    try { Localization.instance.SetLanguage(langBefore); } catch { }
                }

                // 🔴 この行を `verify_boot.ps1` の目印にできるよう、件数を必ず出す。
                Plugin.Log.LogInfo($"[GearDump] wrote items={items} recipes={recipes} se={ses} ext={exts} -> {dir}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"[GearDump] 失敗: {e}");
            }
        }

        private static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        /// <summary>
        /// 改行・タブを空白へ。説明文や効果の文に改行がある品で TSV の行が割れ、道具がその行を飛ばしていた
        /// （[V-217] で見つけた 98 行。[V-220] の検査がエイトル回復を丸めた4件を見落とした）。
        /// </summary>
        private static string Clean(string s) =>
            string.IsNullOrEmpty(s) ? "" : s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

        /// <summary>トークン（`$item_...`）を今の言語へ。失敗したらトークンをそのまま返す。</summary>
        private static string Loc(string token)
        {
            if (string.IsNullOrEmpty(token)) return "";
            try
            {
                // 改行・タブが混じると TSV が壊れるので潰す。
                string s = Localization.instance.Localize(token);
                if (s == null) return token;
                return s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
            }
            catch { return token; }
        }

        private static int DumpItems(ObjectDB db, string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Join("\t", new[]
            {
                "prefab", "nameJa", "token", "itemType", "maxQuality",
                "armor", "armorPerLevel", "weight", "maxDurability", "durabilityPerLevel",
                "movementModifier", "eitrRegenModifier",
                "blockPower", "blockPowerPerLevel", "deflectionForce", "timedBlockBonus",
                "dmgTotal", "blunt", "slash", "pierce", "chop", "pickaxe",
                "fire", "frost", "lightning", "poison", "spirit",
                "dmgPerLvlTotal", "bluntPerLvl", "slashPerLvl", "piercePerLvl",
                "firePerLvl", "frostPerLvl", "lightningPerLvl", "poisonPerLvl", "spiritPerLvl",
                "attackForce", "backstabBonus", "skillType", "toolTier",
                "setName", "setSize", "setStatusEffect", "equipStatusEffect",
                "runStaminaMod", "jumpStaminaMod", "sneakStaminaMod",
                "attackStaminaMod", "blockStaminaMod", "dodgeStaminaMod", "swimStaminaMod",
                "description", "descJa",
                // 🔴 ここから下は 2026-09-25 に末尾へ足した列（霧の地④ S2・tools/checks/check_weapon_lines.py が読む）。
                //    既存の列の順は変えない（読み手は全部見出し名で読んでいるが、位置で読む道具が増えても壊れないように末尾だけに足す）。
                "deflectionForcePerLevel", "attackSpeed",
                // 🔴 [V-212] 防御の丸め（GearTweaks.ArmorCaps）の前後。丸めた部位だけ armor / armorPerLevel と値が違う。
                //    armor / armorPerLevel ＝ **Everheim が丸める前**の値（上限を超えているかの判定・gear_classify.max_armor が読む）。
                //    armorApplied / armorPerLevelApplied ＝ 丸めた後＝ゲームで実際に効く値（丸めが当たったかの確認はこちら）。
                //    GearDump は ApplyItems の後に動くので、分けないと丸めた後の値が「元の値」として表に残る（[V-195] 敵対性評価の中2）。
                "armorApplied", "armorPerLevelApplied",
                // 🔴 [V-220] Everheim が当てる前の値（当てて変わった品だけ。変わっていない品は空欄）。
                //    movementModifier / eitrRegenModifier は**当てた後**（ゲームで実際に効く値）なので、元の値はこの列で見る。
                //    armor 列は「防御の丸め（ArmorCaps）の前」で、名前で直接書き換えた品（マント2枚・里織りなど）は当てた後が出る。
                "armorBeforeTweaks", "armorPerLevelBeforeTweaks", "movementBefore", "eitrRegenBefore"
            }));

            int n = 0;
            foreach (GameObject go in db.m_items)
            {
                if (go == null) continue;
                ItemDrop drop = go.GetComponent<ItemDrop>();
                if (drop == null || drop.m_itemData == null || drop.m_itemData.m_shared == null) continue;

                ItemDrop.ItemData.SharedData s = drop.m_itemData.m_shared;
                HitData.DamageTypes d = s.m_damages;
                HitData.DamageTypes dl = s.m_damagesPerLevel;
                float armorBefore = s.m_armor, perBefore = s.m_armorPerLevel;
                string twArmor = "", twPer = "", twMove = "", twEitr = "";
                if (GearTweaks.TryBeforeTweaks(s, out float ba, out float bp, out float bm, out float be))
                {
                    twArmor = F(ba); twPer = F(bp); twMove = F(bm); twEitr = F(be);
                }
                if (GearTweaks.ArmorCapped.TryGetValue(go.name, out GearTweaks.ArmorCapRecord cap))
                {
                    armorBefore = cap.BeforeArmor;
                    perBefore = cap.BeforePerLevel;
                }

                sb.AppendLine(string.Join("\t", new[]
                {
                    go.name,
                    Loc(s.m_name),
                    Clean(s.m_name),
                    s.m_itemType.ToString(),
                    s.m_maxQuality.ToString(CultureInfo.InvariantCulture),
                    F(armorBefore), F(perBefore), F(s.m_weight),
                    F(s.m_maxDurability), F(s.m_durabilityPerLevel),
                    F(s.m_movementModifier), F(s.m_eitrRegenModifier),
                    F(s.m_blockPower), F(s.m_blockPowerPerLevel),
                    F(s.m_deflectionForce), F(s.m_timedBlockBonus),
                    F(d.m_damage), F(d.m_blunt), F(d.m_slash), F(d.m_pierce), F(d.m_chop), F(d.m_pickaxe),
                    F(d.m_fire), F(d.m_frost), F(d.m_lightning), F(d.m_poison), F(d.m_spirit),
                    F(dl.m_damage), F(dl.m_blunt), F(dl.m_slash), F(dl.m_pierce),
                    F(dl.m_fire), F(dl.m_frost), F(dl.m_lightning), F(dl.m_poison), F(dl.m_spirit),
                    F(s.m_attackForce), F(s.m_backstabBonus),
                    s.m_skillType.ToString(), s.m_toolTier.ToString(CultureInfo.InvariantCulture),
                    s.m_setName ?? "",
                    s.m_setSize.ToString(CultureInfo.InvariantCulture),
                    s.m_setStatusEffect != null ? s.m_setStatusEffect.name : "",
                    s.m_equipStatusEffect != null ? s.m_equipStatusEffect.name : "",
                    F(s.m_runStaminaModifier), F(s.m_jumpStaminaModifier), F(s.m_sneakStaminaModifier),
                    F(s.m_attackStaminaModifier), F(s.m_blockStaminaModifier),
                    F(s.m_dodgeStaminaModifier), F(s.m_swimStaminaModifier),
                    Clean(s.m_description),
                    Loc(s.m_description),
                    F(s.m_deflectionForcePerLevel),
                    // 攻撃速度は SharedData に無い（Everheim が攻撃中だけ Animator の速度を変える）。表に無ければ等倍。
                    F(GearTweaks.AttackSpeed.TryGetValue(go.name, out float spd) ? spd : 1f),
                    F(s.m_armor), F(s.m_armorPerLevel),
                    twArmor, twPer, twMove, twEitr
                }));
                n++;
            }

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            return n;
        }

        /// <summary>
        /// 作業台の拡張（StationExtension）と、その材料を吐く（2026-11-21）。
        /// 作者の言葉:「バニラ青銅装備の最大強化するのに鉄のアップグレード建築が必要なので、バニラ装備より先に進めません。」「ほかにもないか調べてほしい。」
        /// 段は 1＋範囲内の拡張の種類の数なので、どの段まで何の材料で届くかがこの表で決まる。
        /// </summary>
        private static int DumpStationExtensions(string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine("piecePrefab	name	station	stationName	maxDistance	requirements");
            int n = 0;
            if (ZNetScene.instance == null) { File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false)); return 0; }
            foreach (GameObject go in ZNetScene.instance.m_prefabs)
            {
                if (go == null) continue;
                StationExtension ext = go.GetComponent<StationExtension>();
                if (ext == null) continue;
                Piece pc = go.GetComponent<Piece>();
                var reqs = new List<string>();
                if (pc != null && pc.m_resources != null)
                    foreach (Piece.Requirement req in pc.m_resources)
                        if (req != null && req.m_resItem != null) reqs.Add($"{req.m_resItem.name}:{req.m_amount}");
                CraftingStation st = ext.m_craftingStation;
                sb.AppendLine(string.Join("	", new[]
                {
                    go.name,
                    pc != null ? Localization.instance.Localize(pc.m_name) : "",
                    st != null ? st.name : "",
                    st != null ? Localization.instance.Localize(st.m_name) : "",
                    ext.m_maxStationDistance.ToString(CultureInfo.InvariantCulture),
                    string.Join(";", reqs.ToArray())
                }));
                n++;
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            return n;
        }

        /// <summary>
        /// 品の入手元を吐く（2026-11-27・装備DB `tools/gear_db.py` が読む）。
        /// 作者の言葉:「全地域の装備の強さや性能、作成素材や入手ルートなどをあなたが機械的に得られるDBを作成しよう。」
        /// 1行＝1つの入手元。kind: drop（敵の落とし物）・spawn（敵がどの地域に湧くか）・mine（鉱脈）・destroy（壊すと出る）・
        /// tree（木）・pick（拾う）・chest（箱の中身）・smelt（精錬・紡ぎ・精製）・ferment・cook・trade（商人）・spawner（湧き場）。
        /// chance は表の確率（drop＝その品の確率、DropTable の品＝表の当たる確率）。note に重み・回数・ボスの印など。
        /// </summary>
        private static int DumpSources(string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine("kind\tsource\tsourceName\tbiome\titem\tmin\tmax\tchance\tnote");
            int n = 0;
            void Row(string kind, string src, string srcName, string biome, string item, int mn, int mx, float ch, string note)
            {
                sb.AppendLine(string.Join("\t", new[] { kind, src, Clean(srcName), biome, item, mn.ToString(CultureInfo.InvariantCulture),
                    mx.ToString(CultureInfo.InvariantCulture), F(ch), Clean(note) }));
                n++;
            }
            void Table(string kind, string src, string srcName, string biome, DropTable t, string extra)
            {
                if (t == null || t.m_drops == null) return;
                float total = 0f;
                foreach (DropTable.DropData d in t.m_drops) total += d.m_weight;
                foreach (DropTable.DropData d in t.m_drops)
                {
                    if (d.m_item == null) continue;
                    string w = total > 0f ? F(d.m_weight / total) : "";
                    Row(kind, src, srcName, biome, d.m_item.name, d.m_stackMin, d.m_stackMax, t.m_dropChance,
                        $"share={w};rolls={t.m_dropMin}-{t.m_dropMax}" + (t.m_oneOfEach ? ";oneOfEach" : "") + (extra != "" ? ";" + extra : ""));
                }
            }

            if (ZNetScene.instance != null)
            {
                foreach (GameObject go in ZNetScene.instance.m_prefabs)
                {
                    if (go == null) continue;
                    string src = go.name;
                    Character ch = go.GetComponent<Character>();
                    string cname = ch != null ? Loc(ch.m_name) : "";
                    CharacterDrop cd = go.GetComponent<CharacterDrop>();
                    if (cd != null && cd.m_drops != null)
                        foreach (CharacterDrop.Drop d in cd.m_drops)
                        {
                            if (d == null || d.m_prefab == null) continue;
                            Row("drop", src, cname, "", d.m_prefab.name, d.m_amountMin, d.m_amountMax, d.m_chance,
                                (ch != null && ch.m_boss ? "boss;" : "") + (d.m_onePerPlayer ? "onePerPlayer;" : "") + (d.m_levelMultiplier ? "levelMult" : ""));
                        }
                    DropOnDestroyed dod = go.GetComponent<DropOnDestroyed>();
                    if (dod != null) Table("destroy", src, "", "", dod.m_dropWhenDestroyed, "");
                    MineRock5 mr5 = go.GetComponent<MineRock5>();
                    if (mr5 != null) Table("mine", src, Loc(mr5.m_name), "", mr5.m_dropItems, "");
                    MineRock mr = go.GetComponent<MineRock>();
                    if (mr != null) Table("mine", src, Loc(mr.m_name), "", mr.m_dropItems, "");
                    TreeBase tb = go.GetComponent<TreeBase>();
                    if (tb != null) Table("tree", src, "", "", tb.m_dropWhenDestroyed, "");
                    TreeLog tl = go.GetComponent<TreeLog>();
                    if (tl != null) Table("tree", src, "", "", tl.m_dropWhenDestroyed, "");
                    Pickable pk = go.GetComponent<Pickable>();
                    if (pk != null)
                    {
                        if (pk.m_itemPrefab != null) Row("pick", src, "", "", pk.m_itemPrefab.name, pk.m_amount, pk.m_amount, 1f, "");
                        Table("pick", src, "", "", pk.m_extraDrops, "extra");
                    }
                    Container ct = go.GetComponent<Container>();
                    if (ct != null) Table("chest", src, Loc(ct.m_name), "", ct.m_defaultItems, "");
                    Smelter sm = go.GetComponent<Smelter>();
                    if (sm != null && sm.m_conversion != null)
                        foreach (Smelter.ItemConversion c in sm.m_conversion)
                            if (c != null && c.m_from != null && c.m_to != null)
                                Row("smelt", src, Loc(sm.m_name), "", c.m_to.gameObject.name, 1, 1, 1f, "from=" + c.m_from.gameObject.name);
                    Fermenter fm = go.GetComponent<Fermenter>();
                    if (fm != null && fm.m_conversion != null)
                        foreach (Fermenter.ItemConversion c in fm.m_conversion)
                            if (c != null && c.m_from != null && c.m_to != null)
                                Row("ferment", src, Loc(fm.m_name), "", c.m_to.gameObject.name, c.m_producedItems, c.m_producedItems, 1f, "from=" + c.m_from.gameObject.name);
                    CookingStation cs = go.GetComponent<CookingStation>();
                    if (cs != null && cs.m_conversion != null)
                        foreach (CookingStation.ItemConversion c in cs.m_conversion)
                            if (c != null && c.m_from != null && c.m_to != null)
                                Row("cook", src, Loc(cs.m_name), "", c.m_to.gameObject.name, 1, 1, 1f, "from=" + c.m_from.gameObject.name);
                    Trader tr = go.GetComponent<Trader>();
                    if (tr != null && tr.m_items != null)
                        foreach (Trader.TradeItem ti in tr.m_items)
                            if (ti != null && ti.m_prefab != null)
                                Row("trade", src, Loc(tr.m_name), "", ti.m_prefab.gameObject.name, ti.m_stack, ti.m_stack, 1f,
                                    $"price={ti.m_price}" + (string.IsNullOrEmpty(ti.m_requiredGlobalKey) ? "" : ";key=" + ti.m_requiredGlobalKey));
                    SpawnArea sa = go.GetComponent<SpawnArea>();
                    if (sa != null && sa.m_prefabs != null)
                        foreach (SpawnArea.SpawnData d in sa.m_prefabs)
                            if (d != null && d.m_prefab != null) Row("spawner", src, "", "", d.m_prefab.name, 1, 1, d.m_weight, "");
                }
            }

            // どの地域に湧くか（SpawnSystemList は _ZoneCtrl の部品。読み込まれた物を全部見る）
            var seenLists = new HashSet<SpawnSystemList>();
            foreach (SpawnSystemList sl in Resources.FindObjectsOfTypeAll<SpawnSystemList>())
            {
                if (sl == null || !seenLists.Add(sl) || sl.m_spawners == null) continue;
                foreach (SpawnSystem.SpawnData d in sl.m_spawners)
                {
                    if (d == null || d.m_prefab == null) continue;
                    Row("spawn", d.m_prefab.name, d.m_name, d.m_biome.ToString().Replace(", ", "|"), d.m_prefab.name, 1, 1, d.m_enabled ? 1f : 0f,
                        "list=" + sl.name + (string.IsNullOrEmpty(d.m_requiredGlobalKey) ? "" : ";key=" + d.m_requiredGlobalKey));
                }
            }

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            return n;
        }

        /// <summary>
        /// レシピ側も吐く。**要求素材がバイオーム帯の唯一の手掛かり**なので、
        /// 数値表と突き合わせないと「どの帯の装備か」が決まらない。
        /// </summary>
        private static int DumpRecipes(ObjectDB db, string path)
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Join("\t", new[]
            {
                "itemPrefab", "amount", "craftingStation", "minStationLevel", "repairStation",
                "enabled", "requirements",
                // 2026-09-25 に末尾へ足した列（作成タブから消すフラグ Recipe.m_noCraftOnlyUpgrade）
                "no_craft_only_upgrade"
            }));

            int n = 0;
            foreach (Recipe r in db.m_recipes)
            {
                if (r == null || r.m_item == null) continue;

                var reqs = new List<string>();
                if (r.m_resources != null)
                {
                    foreach (Piece.Requirement req in r.m_resources)
                    {
                        if (req == null || req.m_resItem == null) continue;
                        reqs.Add($"{req.m_resItem.name}:{req.m_amount}:{req.m_amountPerLevel}");
                    }
                }

                sb.AppendLine(string.Join("\t", new[]
                {
                    r.m_item.name,
                    r.m_amount.ToString(CultureInfo.InvariantCulture),
                    r.m_craftingStation != null ? r.m_craftingStation.name : "",
                    r.m_minStationLevel.ToString(CultureInfo.InvariantCulture),
                    r.m_repairStation != null ? r.m_repairStation.name : "",
                    r.m_enabled ? "1" : "0",
                    string.Join(";", reqs.ToArray()),
                    r.m_noCraftOnlyUpgrade ? "1" : "0"
                }));
                n++;
            }

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            return n;
        }

        /// <summary>
        /// 🔴 **セット効果の中身を吐く**（2026-09-14 に追加）。
        ///
        /// なぜ要るか: 翻訳 yml に説明文キーが無いセット効果がある（Therzie の Hunter / Razorback）。
        /// 「説明文が無い＝効果が無い」と誤読していたが、**プレハブには StatusEffect が実在した**。
        /// ⇒ 効果の中身はオブジェクトを直接見るしか無い。
        ///
        /// クラスが mod 独自（`SE_Stats` を継承した別物）でも読めるよう、**リフレクションで
        /// public フィールドを総なめ**して「既定値でないものだけ」を出す。
        /// </summary>
        private static int DumpStatusEffects(ObjectDB db, string path)
        {
            var sb = new StringBuilder();
            // 🔴 [V-220] 末尾の attachedTo ＝ ObjectDB の一覧には無いが、品が直接持っている効果（最初に見つけた品の名前）。
            //    Shawesome のマントの効果（InfinityEffect など）は一覧に登録されておらず、中身が表に出ていなかった（敵対性評価 3-2）。
            sb.AppendLine(string.Join("\t", new[] { "name", "class", "token", "nameJa", "tooltipToken", "tooltipJa", "nonDefaultFields", "attachedTo" }));

            var all = new List<StatusEffect>();
            var attached = new Dictionary<StatusEffect, string>();
            foreach (StatusEffect se0 in db.m_StatusEffects) if (se0 != null) all.Add(se0);
            var seen = new HashSet<StatusEffect>(all);
            foreach (GameObject go in db.m_items)
            {
                ItemDrop drop = go != null ? go.GetComponent<ItemDrop>() : null;
                if (drop == null || drop.m_itemData == null || drop.m_itemData.m_shared == null) continue;
                ItemDrop.ItemData.SharedData s = drop.m_itemData.m_shared;
                foreach (StatusEffect x in new[] { s.m_setStatusEffect, s.m_equipStatusEffect, s.m_attackStatusEffect, s.m_consumeStatusEffect })
                {
                    if (x != null && seen.Add(x)) { all.Add(x); attached[x] = go.name; }
                }
            }

            int n = 0;
            foreach (StatusEffect se in all)
            {
                if (se == null) continue;
                Type t = se.GetType();

                // 同じクラスの「まっさら」な個体を作り、差分だけを出す。
                StatusEffect baseline = null;
                try { baseline = (StatusEffect)ScriptableObject.CreateInstance(t); } catch { }

                var diffs = new List<string>();
                foreach (System.Reflection.FieldInfo f in t.GetFields(
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                {
                    object v;
                    try { v = f.GetValue(se); } catch { continue; }
                    if (v == null) continue;
                    // 2026-11-25 ダメージの耐性（m_mods）も出す（火力特化の「物理以外に耐性」を表で確かめるため）
                    if (v is List<HitData.DamageModPair> mods) { if (mods.Count > 0) diffs.Add(f.Name + "=" + string.Join(",", mods.ConvertAll(m => m.m_type + ":" + m.m_modifier).ToArray())); continue; }

                    // 効果の強さに関係しない参照型（エフェクト・スプライト等）は捨てる。
                    // 🔴 enum を落とすと `m_skillLevel`（どのスキルに効くか）が消えて、
                    //    「+2」だけ分かって「何に+2か」が分からなくなる（2026-09-14 に踏んだ）。
                    bool isEnum = v.GetType().IsEnum;
                    if (!(v is float || v is int || v is bool || v is string || isEnum)) continue;
                    if (isEnum)
                    {
                        string ev = v.ToString();
                        if (ev != "None" && ev != "0") diffs.Add($"{f.Name}={ev}");
                        continue;
                    }

                    object bv = null;
                    if (baseline != null) { try { bv = f.GetValue(baseline); } catch { } }
                    if (bv != null && bv.Equals(v)) continue;

                    if (v is bool && !(bool)v) continue;
                    if (v is float && Math.Abs((float)v) < 0.0001f) continue;
                    if (v is int && (int)v == 0) continue;
                    if (v is string && string.IsNullOrEmpty((string)v)) continue;

                    string sv = v is float ? F((float)v) : Clean(v.ToString());
                    diffs.Add($"{f.Name}={sv}");
                }

                if (baseline != null) UnityEngine.Object.DestroyImmediate(baseline);

                sb.AppendLine(string.Join("\t", new[]
                {
                    Clean(se.name), t.Name, Clean(se.m_name), Loc(se.m_name), Clean(se.m_tooltip), Loc(se.m_tooltip),
                    string.Join(" ", diffs.ToArray()),
                    attached.TryGetValue(se, out string at) ? at : ""
                }));
                n++;
            }

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            return n;
        }
    }

    /// <summary>ZoneSystem.Start から少し待って吐く（ZoneSystem_Start_GearDump.Tick）。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Update")]
    public static class ZNetScene_Update_GearDump
    {
        private static void Postfix() => ZoneSystem_Start_GearDump.Tick();
    }
}
