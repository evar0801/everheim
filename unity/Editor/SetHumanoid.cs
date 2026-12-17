// SetHumanoid.cs — Unity Editor 用。取り込んだ .fbx を **Humanoid リグ**に設定する。
//
// 🔴 なぜ要るか:
//   Valheim のボスは Humanoid（`gd_king` は isHuman=True / avatar `gd_kingAvatar`）。
//   Humanoid のクリップは**筋肉空間**で持たれるのでリグに依存せず、ボスの Avatar が勝手に
//   リターゲットしてくれる。generic のまま入れると**骨の名前が合わず何も動かない**。
//
// 🔴 これは GUI でやると「Inspector ▸ Rig ▸ Animation Type を Humanoid ▸ Apply」だが、
//    中身は `.meta` の `animationType` を書き換えているだけ。**batchmode で自動化できる**。
//
// 使い方:
//   メニュー  Everheim ▸ Rig を Humanoid にする
//   または:
//     Unity.exe -quit -batchmode -nographics -projectPath <ここ> -executeMethod SetHumanoid.Run
//
// 実行後、各ファイルについて次を出す:
//   - Avatar が作れたか（isValid / isHuman）
//   - 中に入っている AnimationClip の名前と長さ（KayKit は1ファイルに複数入っている）

using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class SetHumanoid
{
    private const string SourceFolder = "Assets/EverheimMotions";

    [MenuItem("Everheim/開発用/Rig を Humanoid にする")]
    public static void Run()
    {
        var log = new StringBuilder();
        log.AppendLine("=== Everheim: Rig を Humanoid にする ===");

        if (!AssetDatabase.IsValidFolder(SourceFolder))
        {
            Debug.LogError($"[Everheim] {SourceFolder} が無い。");
            return;
        }

        string[] guids = AssetDatabase.FindAssets("t:Model", new[] { SourceFolder });
        if (guids.Length == 0)
        {
            log.AppendLine($"🔴 {SourceFolder} にモデル(.fbx)が1つも無い。");
            Debug.Log(log.ToString());
            return;
        }

        int changed = 0, already = 0, failed = 0;

        foreach (string guid in guids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var mi = AssetImporter.GetAtPath(path) as ModelImporter;
            if (mi == null)
            {
                log.AppendLine($"🔴 ModelImporter が取れない: {path}");
                failed++;
                continue;
            }

            if (mi.animationType == ModelImporterAnimationType.Human)
            {
                log.AppendLine($"  既に Humanoid: {path}");
                already++;
            }
            else
            {
                log.AppendLine($"  {mi.animationType} → Humanoid にする: {path}");
                mi.animationType = ModelImporterAnimationType.Human;
                // 🔴 このモデル自身の骨から Avatar を作る。他所の Avatar を流用しない。
                mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
                mi.SaveAndReimport();
                changed++;
            }

            Report(path, log);
        }

        log.AppendLine($"--- 変更 {changed} / 元から Humanoid {already} / 失敗 {failed} ---");
        Debug.Log(log.ToString());
    }

    /// <summary>結果を実物で確かめる。設定した値ではなく、出来た Avatar とクリップを見る。</summary>
    private static void Report(string path, StringBuilder log)
    {
        Object[] all = AssetDatabase.LoadAllAssetsAtPath(path);

        Avatar avatar = null;
        var clips = new List<AnimationClip>();
        foreach (Object o in all)
        {
            if (o is Avatar a) avatar = a;
            // 🔴 `__preview__` で始まるものは Unity が内部で作る使い捨て。数えない。
            else if (o is AnimationClip c && !c.name.StartsWith("__preview__")) clips.Add(c);
        }

        if (avatar == null)
            log.AppendLine("     🔴 Avatar が作れなかった（骨が人型として解釈できない）");
        else
            log.AppendLine($"     Avatar: isValid={avatar.isValid} isHuman={avatar.isHuman}");

        log.AppendLine($"     クリップ {clips.Count} 本:");
        foreach (AnimationClip c in clips)
            log.AppendLine($"       {c.name,-40} {c.length:0.00}s  humanMotion={c.humanMotion}");
    }
}
