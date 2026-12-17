using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Networking;

namespace Everheim
{
    /// <summary>
    /// 99_ModerMusic — モデル戦の BGM を、Everheim と一緒に置いた音声ファイルへ差し替える（`docs/research/moder_bgm.md`）。
    /// 既定（MusicFile が空）はバニラのモデル戦の曲のまま。
    ///
    /// 仕組み（assembly_valheim 1.0 の IL で確かめた・moder_bgm.md §1）:
    ///   MusicMan.UpdateCurrentMusic → HandleEventMusic → RandEventSystem.GetMusicOverride（＝今のイベントの m_forceMusic）
    ///   → StartMusic(名前) → FindMusic が m_musicHashes（Awake で m_music から作る辞書）を引く。
    ///   だから曲を足すときは m_music と m_musicHashes の両方に入れる。
    ///   ボスの体力表示が出ている間は強制イベント（Dragon の m_bossEvent = boss_moder）が襲撃の器より優先されるので、
    ///   段2と祭壇の戦いまで替えるには boss_moder の器の m_forceMusic も書き換える（CoverBossFight）。
    /// 音は各自の PC で鳴るので、cfg と曲のファイルは各自の手元のものを使う（サーバーからは同期しない）。
    /// </summary>
    internal static class ModerMusic
    {
        public const string Section = "99_ModerMusic";
        public const string Tag = "[ModerMusic] ";
        /// <summary>MusicMan に登録する曲の名前（m_forceMusic に入れる名前）。</summary>
        public const string MusicName = "everheim_moder";

        public static ConfigEntry<string> MusicFile;
        public static ConfigEntry<bool> CoverBossFight;
        public static ConfigEntry<float> Volume;

        private static AudioClip _clip;
        private static MusicMan _registeredOn;

        /// <summary>曲を置くフォルダ（Everheim.dll の隣の music）。</summary>
        // 🔴 ローダーがバイト列から読んだときは Assembly.Location が空（2026-11-14）。そのときは plugins\Everheim\music を見る
        public static string MusicDir => Path.Combine(string.IsNullOrEmpty(typeof(ModerMusic).Assembly.Location)
            ? Path.Combine(BepInEx.Paths.PluginPath, "Everheim") : Path.GetDirectoryName(typeof(ModerMusic).Assembly.Location), "music");

        public static void Bind(ConfigFile config)
        {
            MusicFile = config.Bind(Section, "MusicFile", "",
                "モデル戦の BGM にする音声ファイルの名前（Everheim.dll の隣の music フォルダの中。.ogg / .wav / .mp3）。" +
                "空ならバニラのモデル戦の曲のまま。ファイルが無い・読めないときもバニラに戻る。");
            CoverBossFight = config.Bind(Section, "CoverBossFight", true,
                "true で、ボス戦（体力の表示が出ている間＝襲撃の段2と祭壇で召喚した戦い）の曲も差し替える。false なら襲撃の段1だけ。");
            Volume = config.Bind(Section, "Volume", -1f,
                new ConfigDescription("曲の音量（0〜1）。負の値ならバニラのモデル戦の曲と同じ音量にする。",
                    new AcceptableValueRange<float>(-1f, 1f)));
            Load();
        }

        /// <summary>起動時に1回だけ読む（専用サーバーでも読んで、読めたかをログに出す＝複製での確かめ用）。</summary>
        private static void Load()
        {
            string file = (MusicFile.Value ?? "").Trim();
            if (file.Length == 0)
            {
                Plugin.Log.LogInfo(Tag + "MusicFile が空なので、モデル戦はバニラの曲のまま（置き場: " + MusicDir + "）");
                return;
            }
            string path = Path.Combine(MusicDir, file);
            if (!File.Exists(path))
            {
                Plugin.Log.LogWarning(Tag + "曲のファイルが無いので、バニラの曲のまま: " + path);
                return;
            }
            AudioType type;
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".ogg": type = AudioType.OGGVORBIS; break;
                case ".wav": type = AudioType.WAV; break;
                case ".mp3": type = AudioType.MPEG; break;
                default:
                    Plugin.Log.LogWarning(Tag + "読めない形式なので、バニラの曲のまま（.ogg / .wav / .mp3 だけ）: " + file);
                    return;
            }
            try
            {
                Stopwatch sw = Stopwatch.StartNew();
                using (UnityWebRequest req = UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, type))
                {
                    // 手元のファイルなので待ってよい（上限 20 秒）
                    req.SendWebRequest();
                    while (!req.isDone && sw.ElapsedMilliseconds < 20000) Thread.Sleep(5);
                    if (!req.isDone || req.result != UnityWebRequest.Result.Success)
                    {
                        Plugin.Log.LogWarning(Tag + $"曲を読めなかったので、バニラの曲のまま: {file}（{(req.isDone ? req.error : "20 秒で終わらない")}）");
                        return;
                    }
                    _clip = DownloadHandlerAudioClip.GetContent(req);
                }
                if (_clip != null && _clip.length <= 0f) _clip.LoadAudioData();
                if (_clip == null || _clip.length <= 0f)
                {
                    // 専用サーバー（音を持たない）かどうかの見分け: その場で作った1秒の音まで長さ 0 なら、読み方ではなく機械の側
                    AudioClip probe = AudioClip.Create("everheim_probe", 44100, 1, 44100, false);
                    Plugin.Log.LogWarning(Tag + $"曲を読んだが中身が空（length={(_clip != null ? _clip.length : 0f)}・state={(_clip != null ? _clip.loadState.ToString() : "-")}" +
                                          $"・作った1秒の音の長さ={probe.length}・出力 {AudioSettings.outputSampleRate} Hz）。バニラの曲のまま: {file}");
                    UnityEngine.Object.Destroy(probe);
                    _clip = null;
                    return;
                }
                _clip.name = MusicName;
                UnityEngine.Object.DontDestroyOnLoad(_clip);
                Plugin.Log.LogInfo(Tag + $"曲を読み込んだ: {file}（{_clip.length:0.0} 秒・{_clip.frequency} Hz・{_clip.channels} ch・{sw.ElapsedMilliseconds} ms）");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning(Tag + $"曲の読み込みで例外。バニラの曲のまま: {file}（{e.GetType().Name}: {e.Message}）");
                _clip = null;
            }
        }

        /// <summary>
        /// モデル戦の器（boss_moder）を受け取り、襲撃の器に入れる曲の名前を返す（ModerRaid.UpdateTemplate から）。
        /// 差し替えないとき（cfg が空・読めない・専用サーバー）はバニラの名前をそのまま返す。
        /// </summary>
        public static string Apply(RandomEvent bossEvent)
        {
            string vanilla = bossEvent.m_forceMusic;
            if (_clip == null) return vanilla;
            MusicMan mm = MusicMan.instance;
            if (mm == null)
            {
                Plugin.Log.LogInfo(Tag + "MusicMan が無い（専用サーバー）ので、曲の差し替えはしない");
                return vanilla;
            }
            if (!Register(mm, vanilla)) return vanilla;
            if (CoverBossFight.Value) bossEvent.m_forceMusic = MusicName;
            Plugin.Log.LogInfo(Tag + $"モデル戦の曲を差し替えた: '{vanilla}' → '{MusicName}'（ボス戦まで={(CoverBossFight.Value ? 1 : 0)}）");
            return MusicName;
        }

        private static bool Register(MusicMan mm, string vanilla)
        {
            if (_registeredOn == mm) return true;
            var hashes = AccessTools.Field(typeof(MusicMan), "m_musicHashes").GetValue(mm) as Dictionary<int, MusicMan.NamedMusic>;
            if (hashes == null || mm.m_music == null)
            {
                Plugin.Log.LogWarning(Tag + "MusicMan の曲の一覧が取れないので、バニラの曲のまま");
                return false;
            }
            MusicMan.NamedMusic baseline = mm.m_music.Find(m => m != null && m.m_name == vanilla);
            var nm = new MusicMan.NamedMusic
            {
                m_name = MusicName,
                m_clips = new[] { _clip },
                m_volume = Volume.Value >= 0f ? Volume.Value : (baseline != null ? baseline.m_volume : 1f),
                m_fadeInTime = baseline != null ? baseline.m_fadeInTime : 3f,
                m_alwaysFadeout = baseline != null && baseline.m_alwaysFadeout,
                m_loop = true,
                m_resume = false,
                m_enabled = true,
                m_ambientMusic = false,
            };
            mm.m_music.RemoveAll(m => m != null && m.m_name == MusicName);
            mm.m_music.Add(nm);
            hashes[MusicName.GetStableHashCode()] = nm;
            _registeredOn = mm;
            Plugin.Log.LogInfo(Tag + $"MusicMan に '{MusicName}' を登録した（音量 {nm.m_volume:0.00}・フェードイン {nm.m_fadeInTime:0.0} 秒・手本 '{vanilla}'={(baseline != null ? 1 : 0)}）");
            return true;
        }
    }
}
