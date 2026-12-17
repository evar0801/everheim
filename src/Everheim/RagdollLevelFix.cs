using System;
using System.Reflection;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 星2以上の生き物が、体力 0% のまま死なない（2026-12-11 友人「★2以上のアザラシのHPが0％から減らずに死なない」）。
    ///
    /// 原因（友人の端末から届いた例外と、Jotunn・バニラの逆コンパイルで確かめた）:
    ///   Character.CheckDeath → OnDeath → Ragdoll.Setup（死体を作る）→ LevelEffects.SetupLevelVisualization
    ///   → Jotunn の後置き CreatureManager.Patches.EnableCumulativeLevelEffects → CreatureManager.EnableCumulativeLevelEffects:296 で NullReferenceException。
    ///   Jotunn は level &gt; 2（星2以上）のとき `self.m_character.m_nview.GetPrefabName()` を読むが、死体の LevelEffects は
    ///   生き物（Character）の下に無いので m_character が null（バニラは `(bool)m_character` で避けている）。
    ///   CheckDeath は m_isDead = true にしてから OnDeath を呼ぶので、OnDeath が途中で落ちると、消えずに残り、
    ///   RPC_Damage が「死んでいる」で以後のダメージを全部捨てる＝ 0% のまま減らず死なない。
    ///   アザラシに限らず、死体に LevelEffects を持つ生き物の星2以上で起きる。
    ///
    /// 直し: 死体の LevelEffects（m_character が null）では Jotunn の処理を飛ばす。念のため、そこで出た例外も飲み込む
    ///       （星の見た目を付け足すだけの処理なので、飛ばしても死体の見た目以外は変わらない。バニラの星の見た目はそのまま付く）。
    /// 0% で残っている生き物は、持ち主が入り直す・区域を読み直すと CheckDeath がもう一度走り、この直しで死ぬ。
    /// Jotunn が居なければ当てない。
    /// </summary>
    [HarmonyPatch]
    internal static class RagdollLevelFix
    {
        internal const string Tag = "[Everheim/星の死体]";
        private static MethodBase _target;
        private static readonly AccessTools.FieldRef<LevelEffects, Character> CharRef =
            AccessTools.FieldRefAccess<LevelEffects, Character>("m_character");

        private static bool Prepare()
        {
            Type cm = AccessTools.TypeByName("Jotunn.Managers.CreatureManager");
            Type patches = cm != null ? AccessTools.Inner(cm, "Patches") : null;
            _target = patches != null ? AccessTools.Method(patches, "EnableCumulativeLevelEffects") : null;
            if (cm != null && _target == null)
                Plugin.Log.LogWarning($"{Tag} Jotunn は居るが EnableCumulativeLevelEffects が見つからない（版が変わった？）。星2以上の死体で死ぬ処理が止まるかもしれない。");
            return _target != null;
        }

        private static MethodBase TargetMethod() => _target;

        /// <summary>生き物の下に無い LevelEffects（死体）なら Jotunn の処理を飛ばす。</summary>
        private static bool Prefix(LevelEffects __instance)
        {
            try
            {
                if (__instance == null) return false;
                Character c = CharRef(__instance);
                if (c == null || c.GetComponent<ZNetView>() == null) return false;
                return true;
            }
            catch (Exception e)
            {
                FirstN.Log("ragdoll_level_pre", 3, $"{Tag} 判定で落ちた: {e.Message}");
                return false;
            }
        }

        /// <summary>それでも Jotunn の中で落ちたら飲み込む（死ぬ処理を最後まで走らせる）。</summary>
        private static Exception Finalizer(Exception __exception)
        {
            if (__exception != null)
                FirstN.Log("ragdoll_level_ex", 3, $"{Tag} Jotunn の星の見た目で落ちたので飲み込んだ: {__exception.GetType().Name}: {__exception.Message}");
            return null;
        }
    }
}
