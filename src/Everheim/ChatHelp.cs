using System;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// チャットを開いたときのコマンドの一覧（バニラの Chat.Awake が /w・/s・/die・/resetspawn・/[emote] を出す所）に、
    /// Everheim のチャットのコマンドを同じ書式で足す（2026-11-18）。
    ///
    /// 作者の言葉:「コマンドの打ち方は？それと案内がないからどんなコマンドを使えるのかわからない」
    ///
    /// 足すのは / で打てるものだけ（GameModes の /gm・/ev。使えるのは管理者とホスト）。F5 の窓だけのもの（everheim_*）は出さない。
    /// </summary>
    [HarmonyPatch(typeof(Chat), "Awake")]
    internal static class ChatHelpPatch
    {
        private static void Postfix(Chat __instance)
        {
            try
            {
                bool ja = SkillSystemUi.Ja();
                __instance.AddString(ja ? "/gm [s|c|sp] - サバイバル／クリエイティブ／スペクテイター（管理者）" : "/gm [s|c|sp] - survival / creative / spectator (admin)");
                __instance.AddString(ja ? "/ev [give|skill|spawn|heal|find|pos|tp|fly|god|ghost|nocost|cam|boss|locate|summon|killboss|onehit] - 管理の道具（管理者）"
                                        : "/ev [give|skill|spawn|heal|find|pos|tp|fly|god|ghost|nocost|cam|boss|locate|summon|killboss|onehit] - admin tools (admin)");
                __instance.AddString("");
            }
            catch (Exception e) { FirstN.Log("chat_help", 3, "[Everheim/チャット] 一覧に足せなかった: " + e.Message); }
        }
    }
}
