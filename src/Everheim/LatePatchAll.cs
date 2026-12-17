using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 他の mod の型に当てる差し込み（Prepare で相手の型を探す物）を、全 mod の読み込みが済んだ後（メニュー画面）に、まだ当たっていなければ当てる（2026-11-22）。
    /// 🔴 Everheim は Bifrost（evar.everheim.loader）から読み込まれ、EpicLoot・Quickstep・ExtraSlots などより先に PatchAll が走る。
    ///    その時点では相手の型が無く Prepare が false になり、差し込みが黙って飛ばされる。
    ///    これまでは DodgeChoice_LatePatch・Bounty_LatePatch に1つずつ名前を足していたが、11-22 に足したガチャ石（MajesticGacha_*）は一覧に入らず、
    ///    本番で一度も当たっていなかった（skill_rec の meas_misc で「Everheim の差し込み 0 個」）。EpicLootJa（EpicLoot の設定画面の日本語）と
    ///    ExtraSlotsLabels（ExtraSlots の枠の名前）も同じだった。名前の一覧をやめ、Prepare を持つ差し込みを全部見直す。
    /// 当たっていればクラス単位で飛ばす。Prepare をもう一度呼ぶので、Prepare に副作用のある物は Skip に入れる。
    /// </summary>
    [HarmonyPatch(typeof(FejdStartup), "Awake")]
    internal static class Everheim_LatePatchAll
    {
        private static bool _done;

        /// <summary>Prepare の中で仕事をして、わざと false を返す物（もう一度呼ぶと仕事が2回走る）。</summary>
        private static readonly HashSet<string> Skip = new HashSet<string>(StringComparer.Ordinal)
        {
            "ReplaceEpicLootBalanced_Guard",   // EpicLoot_Balanced の退避を PatchAll の中で1回だけ行う
        };

        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            if (_done) return;
            _done = true;
            Harmony h = Plugin.HarmonyInstance;
            if (h == null) return;
            try
            {
                var patched = new HashSet<Type>();
                foreach (MethodBase m in Harmony.GetAllPatchedMethods())
                {
                    Patches info = Harmony.GetPatchInfo(m);
                    if (info == null) continue;
                    foreach (Patch p in info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers))
                        if (p.owner == h.Id && p.PatchMethod != null && p.PatchMethod.DeclaringType != null) patched.Add(p.PatchMethod.DeclaringType);
                }
                var applied = new List<string>();
                int tried = 0;
                foreach (Type t in AccessTools.GetTypesFromAssembly(typeof(Plugin).Assembly))
                {
                    if (t == null || patched.Contains(t) || Skip.Contains(t.Name)) continue;
                    if (t.GetCustomAttributes(typeof(HarmonyPatch), true).Length == 0) continue;
                    if (AccessTools.DeclaredMethod(t, "Prepare") == null) continue;
                    tried++;
                    try
                    {
                        List<MethodInfo> r = h.CreateClassProcessor(t).Patch();
                        if (r != null && r.Count > 0)
                            applied.Add(t.Name + "→" + string.Join("/", r.Select(x => (x.DeclaringType != null ? x.DeclaringType.Name + "." : "") + x.Name).ToArray()));
                    }
                    catch (Exception e) { Plugin.Log.LogWarning($"[Everheim] {t.Name} を後から当てられなかった: {e.Message}"); }
                }
                Plugin.Log.LogInfo($"[Everheim] 読み込みの後から当てた差し込み {applied.Count} 件（Prepare を持つ未適用 {tried} 件を見直した）: {(applied.Count == 0 ? "-" : string.Join(", ", applied.ToArray()))}");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim] 後から当てる見直しで失敗: " + e.Message); }
            // GachaLimited_KeepOutOfLists（LootRoller.Initialize の後置き）もここで当たるので、EpicLoot の起動時の1回目の読み込みは逃している。ここで1回抜く（2026-11-27）
            try { GachaLimited.KeepOutOfLists(); } catch (Exception e) { Plugin.Log.LogWarning("[Everheim] ガチャ: 限定品を一覧から抜けなかった: " + e.Message); }
        }
    }
}
