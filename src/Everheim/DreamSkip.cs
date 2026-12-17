using System;
using BepInEx.Configuration;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// ボスを倒したあとの夢のムービーを、2回目から流さない（節 `360_DreamSkip`・2026-11-26）。
    ///
    /// 作者の言葉:「ボスの最初以降ムービースキップするようにしたい。」
    ///
    /// ── バニラ（1.0.30 を ilspycmd で読んだ）──
    ///   Character の死（ボスの m_dreamCinematic が空でないとき）→ CinematicsManager.SetDreamCinematic(名前) が全員へ RPC。
    ///   各端末は名前を覚え、眠ったとき（SleepText → CinematicsManager.OnSleep）に Play して名前を消す。
    ///   ＝ 同じボスを倒すたび、眠るたびに同じムービーが流れる。
    /// ── ここでやること ──
    ///   OnSleep の前に、覚えている名前をこのキャラクターがもう見たか（Player.m_customData の `everheim_dream_seen` に名前があるか）を見る。
    ///   見ていれば名前を消して流さない。見ていなければ流して、見た印を付ける。印はキャラクターごと（キャラクターのファイルに残る）。
    /// </summary>
    internal static class DreamSkipConfig
    {
        public const string Section = "360_DreamSkip";
        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、ボスを倒したあとに眠ると流れる夢のムービーを、そのキャラクターが一度見たものなら流さない。");
        }
    }

    [HarmonyPatch(typeof(CinematicsManager), nameof(CinematicsManager.OnSleep))]
    internal static class DreamSkip_OnSleep
    {
        internal const string SeenKey = "everheim_dream_seen";
        private static readonly System.Reflection.FieldInfo DreamField = AccessTools.Field(typeof(CinematicsManager), "m_dreamCinematic");
        private static string Dream() => DreamField?.GetValue(null) as string;

        private static bool Prefix()
        {
            try
            {
                if (DreamSkipConfig.Enabled == null || !DreamSkipConfig.Enabled.Value) return true;
                Player p = Player.m_localPlayer;
                string name = Dream();
                if (p == null || string.IsNullOrEmpty(name) || !p.IsSleeping() || p.m_customData == null) return true;
                p.m_customData.TryGetValue(SeenKey, out string seen);
                string token = "|" + name + "|";
                if (!string.IsNullOrEmpty(seen) && seen.Contains(token))
                {
                    DreamField.SetValue(null, "");
                    Plugin.Log.LogInfo("[Everheim/夢] 見たことのあるムービーなので流さない: " + name);
                    return false;
                }
                p.m_customData[SeenKey] = (string.IsNullOrEmpty(seen) ? "|" : seen) + name + "|";
                Plugin.Log.LogInfo("[Everheim/夢] 初めてのムービーを流す（次からは流さない）: " + name);
                return true;
            }
            catch (Exception e)
            {
                FirstN.Log("dream.skip", 3, "[Everheim/夢] ムービーを飛ばすところで落ちた（バニラのまま流す）: " + e.Message);
                return true;
            }
        }
    }
}
