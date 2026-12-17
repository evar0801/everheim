using System;
using System.IO;
using System.Threading;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// キャラのファイルを読めなかったとき、新品のキャラで遊ばせて本物のファイルを上書きさせない（2026-11-26）。
    ///
    /// 作者の言葉:「妙なバグがはっせいしている。原因の特定と改善をして」
    ///   （友人「きょう３回目」「翼も２回出てた」「ワールドはいるときこうなって再起動必須になる」）
    ///
    /// 土台（段B・1.0 の assembly_valheim を ilspycmd で読んだ）:
    ///   ・Game.Awake は `m_playerProfile = new PlayerProfile(file, src); m_playerProfile.Load();` で、Load の戻り値を見ない。
    ///     読めない（開けない・途中で切れている・版が合わない）と、同じファイル名の新品（m_firstSpawn = true・持ち物は空）のまま進み、
    ///     ワルキューレ（翼）で着地する。その後の保存（ログアウト・30分ごと・サーバーの保存の合図）で、本物のファイルを新品で上書きする。
    ///   ・m_firstSpawn はキャラのファイルに1つだけある印で、新しいキャラだけが true。ふだんのキャラでワルキューレが出たら、新品で読んだということ。
    ///   ・SaveSystem.SetSessionFlags(DontSaveCharacter) を立てると、Game.SavePlayerProfile はキャラを書かない。
    ///
    /// 作り:
    ///   ①PlayerProfile.LoadPlayerFromDisk の結果を覚える。
    ///   ②Game.Awake の後、ゲームのキャラが読めていなくて、ファイルはあるなら、0.3 秒おきに3回まで読み直す。読めたら差し替える（ワルキューレも出ない）。
    ///   ③それでも読めなければ、この起動ではキャラを保存しない印を立て、出現したら窓で知らせ、端末の例外としてサーバーへ送る。
    ///   ファイルが無いとき（専用サーバーの開発用のキャラなど）は、新品が正しいので何もしない。
    /// </summary>
    internal static class ProfileGuard
    {
        private const string Tag = "[Everheim/キャラの読み込み]";
        private const int Retries = 3;
        private const int RetryWaitMs = 300;

        private static readonly AccessTools.FieldRef<Game, PlayerProfile> FProfile =
            AccessTools.FieldRefAccess<Game, PlayerProfile>("m_playerProfile");

        private static PlayerProfile _failed;
        private static bool _blocked, _told;

        /// <summary>PlayerProfile.LoadPlayerFromDisk の結果を覚える（メニューのキャラ一覧の分も通る）。</summary>
        internal static void Note(PlayerProfile p, bool ok)
        {
            if (p == null) return;
            if (!ok) _failed = p;
            else if (ReferenceEquals(_failed, p)) _failed = null;
        }

        /// <summary>読み直すべきか（ゲームのキャラが読めていない・ファイルはある）。</summary>
        internal static bool ShouldRetry(bool gameProfileFailed, bool fileExists) => gameProfileFailed && fileExists;

        internal static void AfterGameAwake(Game g)
        {
            try
            {
                if (g == null) return;
                PlayerProfile p = FProfile(g);
                if (p == null) return;
                string path = p.GetPath();
                bool exists = !string.IsNullOrEmpty(path) && FileHelpers.Exists(path, p.m_fileSource);
                if (!ShouldRetry(ReferenceEquals(p, _failed), exists)) return;
                Plugin.Log.LogWarning(Tag + $" キャラのファイルを読めなかった（{p.GetFilename()}・{p.m_fileSource}）。読み直す");
                for (int i = 1; i <= Retries; i++)
                {
                    Thread.Sleep(RetryWaitMs);
                    var again = new PlayerProfile(p.GetFilename(), p.m_fileSource);
                    if (!again.Load()) continue;
                    FProfile(g) = again;
                    Plugin.Log.LogWarning(Tag + $" {i} 回目の読み直しで読めた。読めた方で続ける（{p.GetFilename()}）");
                    ClientErrors.Note(Tag + $" 1回目は読めず、{i} 回目の読み直しで読めた（{p.m_fileSource}）");
                    return;
                }
                SaveSystem.SetSessionFlags(SaveSystemSessionFlags.DontSaveCharacter);
                _blocked = true;
                Plugin.Log.LogError(Tag + $" {Retries} 回読み直しても読めない（{p.GetFilename()}・{p.m_fileSource}）。この起動ではキャラを保存しない（本物を新品で上書きしないため）");
                ClientErrors.Note(Tag + $" {Retries} 回読み直しても読めない（{p.m_fileSource}）。この起動ではキャラを保存しない");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning(Tag + " 確かめで落ちた: " + e.Message);
            }
        }

        internal static void OnLocalSpawned()
        {
            if (!_blocked || _told) return;
            _told = true;
            try
            {
                UnifiedPopup.Push(new WarningPopup("Everheim",
                    "キャラクターのファイルを読めなかった。データを守るため、この起動ではキャラクターを保存しない。ゲームを再起動してから入り直してください。",
                    UnifiedPopup.Pop, false));
            }
            catch (Exception e) { Plugin.Log.LogWarning(Tag + " 知らせの窓を出せなかった: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(PlayerProfile), "LoadPlayerFromDisk")]
    public static class PlayerProfile_LoadPlayerFromDisk_ProfileGuard
    {
        private static void Postfix(PlayerProfile __instance, bool __result)
        {
            ProfileGuard.Note(__instance, __result);
        }
    }

    [HarmonyPatch(typeof(Game), "Awake")]
    public static class Game_Awake_ProfileGuard
    {
        private static void Postfix(Game __instance)
        {
            ProfileGuard.AfterGameAwake(__instance);
        }
    }

    [HarmonyPatch(typeof(Player), "OnSpawned")]
    public static class Player_OnSpawned_ProfileGuard
    {
        private static void Postfix(Player __instance)
        {
            if (__instance != null && __instance == Player.m_localPlayer) ProfileGuard.OnLocalSpawned();
        }
    }
}
