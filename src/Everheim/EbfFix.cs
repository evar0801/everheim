using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// EpicBossFights（coemt 1.0.6）の不具合を Everheim の側から止める（2026-11-19）。
    ///
    /// 作者の言葉:「エイクシュル戦めっちゃラグいから原因特定し、関連して直せそうなところがあれば対策して。」
    /// 「コードを見て対策する方法はないの？最悪epicbossfight捨てていいけど。」
    ///
    /// 逆コンパイルして見つけたもの:
    ///  ① ZNetScene.Awake の後書き（Eikthyr / Elder / Bonemass / Moder）が prefab の速さ・体力に 1.25 を「掛ける」。
    ///     prefab はゲームを閉じるまで残るので、ワールドに入り直すたびに 1.25 倍ずつ積み上がる（3回で約2倍）。
    ///     → 1つのゲームの起動で1回だけ通す。
    ///  ② Humanoid.GiveDefaultItems の前書き（StarLevelPatch）の技の控え（cachedAttackPrefabs）が全ボスで1つ。
    ///     最初に出たボスの技が、後から出た別のボスにも付く（エイクシュルの後の長老にエイクシュルの技）。
    ///     → 毎回、控えを空にしてから通す。
    ///  ③ エイクシュルに足す4つの技（coe_eik1〜4・隕石・手下を呼ぶ・火の玉）を付けない。
    ///     エイクシュル戦の重さで、エイクシュルにだけ入る他人の変更がこれだけだったため（作者「最悪捨てていい」）。
    ///     長老・ボーンマス・モーダーの技はそのまま。
    /// </summary>
    internal static class EbfFix
    {
        internal const string Tag = "[EbfFix]";
        private static bool _done;
        private static FieldInfo _cache;
        private static readonly HashSet<MethodBase> _ranOnce = new HashSet<MethodBase>();

        private static readonly string[] AwakePatches =
        {
            "EpicBossFights.Eikthyr_Attacks+Eikthyr_Attacks_Patch",
            "EpicBossFights.gd_king_Attacks+Elder_Attacks_Patch",
            "EpicBossFights.bonemass_attacks_coe+Bonemass_Attacks_Patch",
            "EpicBossFights.Moder_Attacks+Moder_Attacks_Patch",
        };

        internal static void Apply()
        {
            if (_done) return;
            _done = true;
            try
            {
                Type star = AccessTools.TypeByName("EpicBossFights.StarLevelTrigger+StarLevelPatch");
                if (star == null) return;   // EpicBossFights が入っていない
                var h = Plugin.HarmonyInstance;
                int n = 0;
                foreach (string name in AwakePatches)
                {
                    MethodBase m = AccessTools.Method(AccessTools.TypeByName(name), "Postfix");
                    if (m == null) continue;
                    h.Patch(m, prefix: new HarmonyMethod(typeof(EbfFix), nameof(OncePrefix)));
                    n++;
                }
                MethodBase pre = AccessTools.Method(star, "Prefix");
                _cache = AccessTools.Field(star, "cachedAttackPrefabs");
                if (pre != null)
                {
                    h.Patch(pre, prefix: new HarmonyMethod(typeof(EbfFix), nameof(StarPrefix)));
                    n++;
                }
                Plugin.Log.LogInfo($"{Tag} EpicBossFights に当てた: {n} 個（入り直しの掛け算を1回に・技の控えの混ざり・エイクシュルの4技を外す）");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag} 当てられなかった: {e.Message}"); }
        }

        /// <summary>ZNetScene.Awake の後書きを、ゲームの起動ごとに1回だけ通す。</summary>
        private static bool OncePrefix(MethodBase __originalMethod)
        {
            if (_ranOnce.Contains(__originalMethod)) return false;
            _ranOnce.Add(__originalMethod);
            return true;
        }

        /// <summary>StarLevelPatch.Prefix の前。エイクシュルなら通さず（GiveDefaultItems は動かす）、他は控えを空にしてから通す。</summary>
        private static bool StarPrefix(Humanoid __instance, ref bool __result)
        {
            try { _cache?.SetValue(null, null); } catch { }
            if (__instance != null && __instance.m_name != null && __instance.m_name.Contains("eikthyr"))
            {
                __result = true;    // バニラの GiveDefaultItems はそのまま動かす
                FirstN.Log("ebf_eik", 3, $"{Tag} エイクシュルに EpicBossFights の4技を付けなかった（バニラの3技だけ）");
                return false;
            }
            return true;
        }
    }

    /// <summary>全 mod の読み込みが済んだ後（メニュー画面）に当てる。専用サーバーも FejdStartup を通る。</summary>
    [HarmonyPatch(typeof(FejdStartup), "Awake")]
    internal static class EbfFix_Late
    {
        private static void Postfix() => EbfFix.Apply();
    }
}
