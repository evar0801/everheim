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
    /// 92_SmoothbrainFix — Smoothbrain の3本が Valheim 1.0 で当て先を見失ったパッチを、1.0 の当て先に付け直す（2026-11-14）。
    ///   起動ログの `Undefined target method for patch method …` 3件がこれ（DECISIONS を `UpdateDurabilityDisplay` で Grep）。
    ///   ・Exploration 1.0.4 `MultiplyTreasure`: `Container.RPC_OpenRespons` → 1.0 は `RPC_OpenResponse`（綴りが直った）。
    ///       宝箱（TreasureChest_*）を初めて開けた人の探検スキルが上がり、一定の確率で中身が倍になる。これが丸ごと止まっていた。
    ///       🔴 上流の条件は `設定の段階/100 >= スキル` で、説明（「この段階が要る」）と逆向き＝スキルが低いほど倍になる。
    ///       ここでは説明どおり「スキルが段階以上なら」に直す（段階 0 は上流どおり無効）。設定の値は Exploration の cfg のものを読む。
    ///   ・Cooking 1.2.2 `UpdateFoodDisplay` / Blacksmithing 1.3.3 `UpdateDurabilityDisplay`:
    ///       `ItemData.GetTooltip(ItemData,int,bool,float,int)` → 1.0 は末尾に bool が1つ増えた。説明欄の「(+N)」と
    ///       「完璧に調理された」の行だけが出ていなかった（料理・鍛冶の効果そのものは別のパッチで効いている）。
    ///       mod 自身の前置き・後置き・後始末・書き換えを、引数を位置で渡す包みから呼ぶ（引数名の違いに左右されない）。
    ///   🔴 退役条件: 上流が 1.0 向けに出直したら、元のパッチが当たる。そのときは同じ処理が二重に当たらないよう、
    ///     元のパッチが既に当たっていれば何もしない（起動ログに「上流のパッチが当たっているので付け直さない」と出る）。このファイルを消してよい。
    /// </summary>
    internal static class SmoothbrainFixConfig
    {
        private const string Section = "92_SmoothbrainFix";

        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、Smoothbrain の Exploration（宝箱の倍化）・Cooking（料理の説明欄）・Blacksmithing（耐久の説明欄）の"
                + "1.0 で当たらなくなったパッチを、1.0 の当て先に付け直す。false なら付け直さない（その機能は止まったまま）。");
        }
    }

    [HarmonyPatch(typeof(FejdStartup), "Awake")]
    internal static class SmoothbrainFix
    {
        private const string HarmonyId = "evar.everheim.smoothbrainfix";
        [NoCarry] private static bool _done;   // パッチを当てた印。差し替えで外れるので当て直す（当てないとキャラと箱の保存が落ちる）

        // Exploration
        private static ConfigEntry<int> _treasureLevel, _treasureChance;
        // Cooking
        private static MethodInfo _cookPost;
        // Blacksmithing
        private static MethodInfo _smithPre, _smithPost, _smithFin;

        [HarmonyPriority(Priority.First)]
        private static void Prefix()
        {
            if (_done) return;
            _done = true;
            var g = new Harmony(HarmonyId + ".idmguard");
            Try("ItemDataManager", () => GuardItemDataManager(g));   // 設定に関係なく当てる（保存が壊れるのを防ぐ）
            if (SmoothbrainFixConfig.Enabled == null || !SmoothbrainFixConfig.Enabled.Value)
            {
                Log("設定で無効（92_SmoothbrainFix.Enabled = false）なので付け直さない");
                return;
            }
            var h = new Harmony(HarmonyId);
            // 上流の PatchAll は1つのクラスで落ちると、残りのクラスを当てずに終わる（どれが残るかは型の並び次第）。
            //   作者「探検のスキルレベルが反映されていない。」→ 探検の上がり（Minimap.Explore）が当たっていない形だった。
            //   ここで当たっていないクラスを1つずつ当て直す（下で付け直すクラスと、1.0 に当て先が無いクラスは除く）。先に回すので、下の Fix* が外したものを戻さない。
            Try("Exploration の残り", () => PatchRest(h, "Exploration", "MultiplyTreasure"));
            // Cooking・Blacksmithing の残りは、1.0 で落ちる書き換えが混ざっているかを読んでから（食事の不具合と同じ形になりうる）
            Try("Exploration", () => FixExploration(h));
            Try("Cooking", () => FixCooking(h));
            Try("Blacksmithing", () => FixBlacksmithing(h));
            Try("Cooking の食事", () => FixCookingEat(h));
        }

        // Cooking — 完璧な料理を食べたときの Happy（2026-11-14）
        //   作者「尖り杭握っているときの食べるサウンドとモーションがない。」→ 武器と関係なく、食べるたびに落ちていた。
        //   1.0 で SEMan.AddStatusEffect(int,bool,int,float) の末尾に short が増え、上流の EatFood の後置き（ApplyStatusEffectToPlayer）が
        //   毎回 MissingMethodException になる。後置きなので EatFood が例外で終わり、ConsumeItem の残り（持ち物から1つ減らす）と、
        //   UseItem の音（m_consumeItemEffects）と食べる動き（eat）まで飛ぶ（作者のログに3回）。
        //   → 上流の後置きを外し、同じことを 1.0 の形で呼ぶ写しに替える（例外を外へ出さない）。上流が直って後置きが無くなれば何もしない。
        private static MethodInfo _cookData, _cookGet;
        private static FieldInfo _cookHappy;
        private static readonly int HappyHash = "Happy".GetStableHashCode();

        private static void FixCookingEat(Harmony h)
        {
            Type cls = ModType("Cooking", "Cooking.Cooking+ApplyStatusEffectToPlayer");
            if (cls == null) { Log("Cooking の食事: mod が無いので何もしない"); return; }
            MethodInfo target = AccessTools.Method(typeof(Player), "EatFood");
            MethodInfo up = AccessTools.Method(cls, "Postfix");
            Patches info = target == null ? null : Harmony.GetPatchInfo(target);
            if (up == null || info == null || !info.Postfixes.Any(p => p.PatchMethod == up)) { Log("Cooking の食事: 上流の後置きが当たっていない（何もしない）"); return; }
            Type ext = ModType("Cooking", "ItemDataManager.ItemExtensions");
            Type skill = ModType("Cooking", "Cooking.Cooking+CookingSkill");
            _cookData = ext?.GetMethod("Data", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(ItemDrop.ItemData) }, null);
            MethodInfo get = _cookData?.ReturnType.GetMethods(BindingFlags.Instance | BindingFlags.Public)
                .FirstOrDefault(m => m.Name == "Get" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1);
            _cookGet = get != null && skill != null ? get.MakeGenericMethod(skill) : null;
            _cookHappy = skill != null ? AccessTools.Field(skill, "happy") : null;
            h.Unpatch(target, up);
            h.Patch(target, postfix: new HarmonyMethod(typeof(SmoothbrainFix), nameof(CookEatPostfix)));
            Log("Cooking の食事: 上流の後置き（1.0 で落ちる）を外し、写しに替えた" + (_cookGet != null && _cookHappy != null ? "" : "（完璧な料理の印が読めないので Happy は付かない）"));
        }

        private static void CookEatPostfix(Player __instance, ItemDrop.ItemData item, bool __result)
        {
            try
            {
                if (!__result || item == null || __instance == null || _cookData == null || _cookGet == null || _cookHappy == null) return;
                object data = _cookData.Invoke(null, new object[] { item });
                object sk = data == null ? null : _cookGet.Invoke(data, new object[] { "" });
                if (sk != null && _cookHappy.GetValue(sk) is bool happy && happy)
                    __instance.GetSEMan().AddStatusEffect(HappyHash, false, 0, 0f);
            }
            catch (Exception e)
            {
                FirstN.Log("cook_eat", 3, "[Everheim] Smoothbrain の直し: 完璧な料理の判定で落ちた（食事は続く）: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>
        /// Cooking・Blacksmithing が同梱する ItemDataManager は、型の初期化（ItemInfo の静的コンストラクタ）で
        /// `Inventory.AddItem(ItemData,int,int,int)` にパッチを当てる。1.0 にはこの形が無く、Harmony.Patch が
        /// 「Null method for org.bepinex.helpers.ItemDataManager」で落ち、型の初期化が失敗する。以後その回のゲームでは
        /// Inventory.Save が毎回 TypeInitializationException になり、キャラクターと箱の保存・墓標づくりが失敗する（2026-11-14 実測）。
        /// → ItemDataManager の Harmony が当て先 null で Patch を呼んだときだけ、何もせずに戻す（その1件のパッチが無いだけになる）。
        /// </summary>
        private static void GuardItemDataManager(Harmony h)
        {
            MethodInfo target = AccessTools.Method(typeof(Harmony), nameof(Harmony.Patch),
                new[] { typeof(MethodBase), typeof(HarmonyMethod), typeof(HarmonyMethod), typeof(HarmonyMethod), typeof(HarmonyMethod), typeof(HarmonyMethod) });
            if (target == null) { Log("ItemDataManager: Harmony.Patch が見つからない（守りを付けない）"); return; }
            h.Patch(target, prefix: new HarmonyMethod(typeof(SmoothbrainFix), nameof(PatchGuardPrefix)) { priority = Priority.First });
            Log("ItemDataManager: 当て先の無いパッチで型の初期化が落ちないよう守りを付けた");
        }

        private static bool PatchGuardPrefix(Harmony __instance, MethodBase original, ref MethodInfo __result)
        {
            if (original != null || __instance == null || __instance.Id == null || !__instance.Id.StartsWith("org.bepinex.helpers.ItemDataManager")) return true;
            __result = null;
            FirstN.Log("idm_guard", 5, "[Everheim] Smoothbrain の直し: ItemDataManager の当て先の無いパッチを飛ばした（" + __instance.Id + "）");
            return false;
        }

        private static void Try(string name, Action a)
        {
            try { a(); }
            catch (Exception e) { Log(name + ": 付け直せなかった（例外）: " + e.GetType().Name + ": " + e.Message); }
        }

        /// <summary>mod の型を、その mod のアセンブリの中だけで探す。AccessTools.TypeByName は全アセンブリを読み、
        /// 壊れている MonsterLabZ の TypeLoadException をそのたびにログへ出す（2026-11-14 複製で 2 → 6 件に増えた）。</summary>
        private static Type ModType(string assembly, string fullName)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.GetName().Name == assembly) return a.GetType(fullName, false);
            }
            return null;
        }

        private static MethodInfo Tooltip1_0()
        {
            return AccessTools.Method(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetTooltip),
                new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool) });
        }

        /// <summary>当て先に、指定の型（mod の入れ子のクラス）のメソッドが既に当たっているか（上流が直ったか）。</summary>
        /// <summary>mod の中で HarmonyPatch の付いたクラスのうち、どのメソッドにも当たっていないものを1つずつ当てる。落ちたものは名前だけ残す。</summary>
        private static void PatchRest(Harmony h, string asmName, params string[] skip)
        {
            Assembly asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == asmName);
            if (asm == null) { Log(asmName + " の残り: mod が無いので何もしない"); return; }
            var applied = new HashSet<Type>();
            foreach (MethodBase m in Harmony.GetAllPatchedMethods())
            {
                Patches info = Harmony.GetPatchInfo(m);
                if (info == null) continue;
                foreach (Patch p in info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers))
                    if (p.PatchMethod != null && p.PatchMethod.DeclaringType != null && p.PatchMethod.DeclaringType.Assembly == asm)
                        applied.Add(p.PatchMethod.DeclaringType);
            }
            var done = new List<string>();
            var failed = new List<string>();
            foreach (Type t in AccessTools.GetTypesFromAssembly(asm))
            {
                if (applied.Contains(t) || skip.Contains(t.Name)) continue;
                if (!t.GetCustomAttributes(false).Any(a => a.GetType().Name == "HarmonyPatch")) continue;
                // 🔴 SkillManager の型は飛ばすが、セーブを読むときにスキルを有効と答える当て（Patch_Skills_IsSkillValid）だけは当てる。
                //    これが付かないと Skills.Load がそのスキルを読み飛ばし、ログインのたびにレベルが 0 に戻る
                //    （2026-11-18 作者「探検です。レベルが0に戻る」。Exploration 1.0.4 の PatchAll は RPC_OpenRespons で途中で落ち、どこまで当たるかは起動ごとに変わる）。
                bool skillValid = t.Name == "Patch_Skills_IsSkillValid" && t.Namespace != null && t.Namespace.StartsWith("SkillManager");
                if (!skillValid && t.Namespace != null && (t.Namespace.StartsWith("ServerSync") || t.Namespace.StartsWith("SkillManager") || t.Namespace.StartsWith("ItemDataManager") || t.Namespace.StartsWith("LocalizationManager"))) continue;
                try
                {
                    var r = h.CreateClassProcessor(t).Patch();
                    if (r != null && r.Count > 0) done.Add(t.Name);
                }
                catch (Exception e) { failed.Add(t.Name + "（" + (e.InnerException ?? e).Message + "）"); }
            }
            Log(asmName + " の残り: 当てた " + done.Count + " 件" + (done.Count > 0 ? "（" + string.Join("・", done) + "）" : "")
                + (failed.Count > 0 ? "・当てられない " + failed.Count + " 件（" + string.Join("・", failed) + "）" : ""));
        }

        private static bool AlreadyPatchedBy(MethodBase target, Type modClass)
        {
            Patches info = Harmony.GetPatchInfo(target);
            if (info == null) return false;
            return info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers)
                .Any(p => p.PatchMethod != null && p.PatchMethod.DeclaringType == modClass);
        }

        // ------------------------------------------------------------------
        // Exploration — 宝箱
        // ------------------------------------------------------------------

        private static void FixExploration(Harmony h)
        {
            Type mod = ModType("Exploration", "Exploration.Exploration");
            Type cls = ModType("Exploration", "Exploration.Exploration+MultiplyTreasure");
            if (mod == null || cls == null) { Log("Exploration: mod が無いので何もしない"); return; }
            MethodInfo target = AccessTools.Method(typeof(Container), "RPC_OpenResponse", new[] { typeof(long), typeof(bool) });
            if (target == null) { Log("Exploration: Container.RPC_OpenResponse が無い（Valheim の版が違う）"); return; }
            if (AlreadyPatchedBy(target, cls)) { Log("Exploration: 上流のパッチが当たっているので付け直さない"); return; }
            _treasureLevel = AccessTools.Field(mod, "treasureMultiplyLevel")?.GetValue(null) as ConfigEntry<int>;
            _treasureChance = AccessTools.Field(mod, "treasureMultiplyChance")?.GetValue(null) as ConfigEntry<int>;
            if (_treasureLevel == null || _treasureChance == null) { Log("Exploration: 設定（Treasure Multiplication …）が読めない"); return; }
            h.Patch(target, prefix: new HarmonyMethod(AccessTools.Method(typeof(SmoothbrainFix), nameof(TreasurePrefix))));
            Log("Exploration: 宝箱の倍化を RPC_OpenResponse に付け直した（段階 " + _treasureLevel.Value + "・確率 " + _treasureChance.Value + "%）");
        }

        /// <summary>探検（Smoothbrain Exploration）のスキル。SkillManager.Skill.fromName と同じ式。</summary>
        private static readonly Skills.SkillType ExplorationSkill = (Skills.SkillType)Math.Abs("Exploration".GetStableHashCode());

        internal const string LootedKey = "Exploration Treasure Looted";   // 上流と同じ鍵（上流が戻っても二重に倍にならない）

        private static void TreasurePrefix(Container __instance, object[] __args)
        {
            try
            {
                Player me = Player.m_localPlayer;
                if (me == null || __args.Length < 2 || !(__args[1] is bool granted) || !granted) return;
                if (__instance == null || !__instance.name.StartsWith("TreasureChest_", StringComparison.Ordinal)) return;
                ZNetView nv = __instance.GetComponent<ZNetView>();
                ZDO zdo = nv == null ? null : nv.GetZDO();
                if (zdo == null || zdo.GetBool(LootedKey, false)) return;
                zdo.Set(LootedKey, true);
                int level = _treasureLevel.Value;
                if (level > 0 && me.GetSkillFactor(ExplorationSkill) >= level / 100f
                    && UnityEngine.Random.value < _treasureChance.Value / 100f)
                {
                    Inventory inv = __instance.GetInventory();
                    foreach (ItemDrop.ItemData it in inv.GetAllItems().ToArray())
                    {
                        if (it.m_dropPrefab != null) inv.AddItem(it.m_dropPrefab, it.m_stack);
                    }
                    Log("Exploration: 宝箱の中身を倍にした（" + __instance.name + "）");
                }
                me.RaiseSkill(ExplorationSkill, 35f);
            }
            catch (Exception e) { FirstN.Log("sb.treasure", 3, "[Everheim] Smoothbrain の直し: 宝箱で落ちた: " + e); }
        }

        // ------------------------------------------------------------------
        // Cooking — 料理の説明欄
        // ------------------------------------------------------------------

        private static void FixCooking(Harmony h)
        {
            Type cls = ModType("Cooking", "Cooking.Cooking+UpdateFoodDisplay");
            if (cls == null) { Log("Cooking: mod が無いので何もしない"); return; }
            MethodInfo target = Tooltip1_0();
            if (target == null) { Log("Cooking: 1.0 の GetTooltip が無い"); return; }
            if (AlreadyPatchedBy(target, cls)) { Log("Cooking: 上流のパッチが当たっているので付け直さない"); return; }
            _cookPost = AccessTools.Method(cls, "Postfix");
            MethodInfo tr = AccessTools.Method(cls, "Transpiler");
            if (_cookPost == null) { Log("Cooking: Postfix が見つからない"); return; }
            h.Patch(target,
                postfix: new HarmonyMethod(AccessTools.Method(typeof(SmoothbrainFix), nameof(CookPostfix))),
                transpiler: tr == null ? null : new HarmonyMethod(tr));
            Log("Cooking: 料理の説明欄を 1.0 の GetTooltip に付け直した（書き換え " + (tr == null ? "なし" : "あり") + "）");
        }

        private static void CookPostfix(object[] __args, ref string __result)
        {
            try
            {
                if (Player.m_localPlayer == null) return;
                object[] a = { __args[0], __args[2], __result };   // (ItemData item, bool crafting, ref string __result)
                _cookPost.Invoke(null, a);
                __result = (string)a[2];
            }
            catch (Exception e) { FirstN.Log("sb.cook", 3, "[Everheim] Smoothbrain の直し: 料理の説明欄で落ちた: " + e); }
        }

        // ------------------------------------------------------------------
        // Blacksmithing — 耐久の説明欄
        // ------------------------------------------------------------------

        private static void FixBlacksmithing(Harmony h)
        {
            Type cls = ModType("Blacksmithing", "Blacksmithing.Blacksmithing+UpdateDurabilityDisplay");
            if (cls == null) { Log("Blacksmithing: mod が無いので何もしない"); return; }
            MethodInfo target = Tooltip1_0();
            if (target == null) { Log("Blacksmithing: 1.0 の GetTooltip が無い"); return; }
            if (AlreadyPatchedBy(target, cls)) { Log("Blacksmithing: 上流のパッチが当たっているので付け直さない"); return; }
            _smithPre = AccessTools.Method(cls, "Prefix");
            _smithPost = AccessTools.Method(cls, "Postfix");
            _smithFin = AccessTools.Method(cls, "Finalizer");
            if (_smithPre == null || _smithPost == null || _smithFin == null) { Log("Blacksmithing: 前置き・後置き・後始末のどれかが見つからない"); return; }
            h.Patch(target,
                prefix: new HarmonyMethod(AccessTools.Method(typeof(SmoothbrainFix), nameof(SmithPrefix))),
                postfix: new HarmonyMethod(AccessTools.Method(typeof(SmoothbrainFix), nameof(SmithPostfix))),
                finalizer: new HarmonyMethod(AccessTools.Method(typeof(SmoothbrainFix), nameof(SmithFinalizer))));
            Log("Blacksmithing: 耐久の説明欄を 1.0 の GetTooltip に付け直した");
        }

        private static void SmithPrefix(object[] __args)
        {
            try { _smithPre.Invoke(null, new[] { __args[2] }); }   // (bool crafting)
            catch (Exception e) { FirstN.Log("sb.smith1", 3, "[Everheim] Smoothbrain の直し: 鍛冶の前置きで落ちた: " + e); }
        }

        private static void SmithPostfix(object[] __args, ref string __result)
        {
            try
            {
                if (Player.m_localPlayer == null) return;
                object[] a = { __args[0], __args[2], __result, __args[1] };   // (ItemData item, bool crafting, ref string __result, int qualityLevel)
                _smithPost.Invoke(null, a);
                __result = (string)a[2];
            }
            catch (Exception e) { FirstN.Log("sb.smith2", 3, "[Everheim] Smoothbrain の直し: 鍛冶の説明欄で落ちた: " + e); }
        }

        private static Exception SmithFinalizer(Exception __exception)
        {
            try { _smithFin.Invoke(null, null); } catch { }
            return __exception;
        }

        internal static void Log(string s)
        {
            Debug.Log("[Everheim] Smoothbrain の直し: " + s);
        }
    }
}
