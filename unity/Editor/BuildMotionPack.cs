// BuildMotionPack.cs — Unity Editor 用。モーションを AssetBundle に書き出す。
//
// 🔴 これは **Unity プロジェクトの中に置くファイル**であって、Everheim（mod 本体）には入らない。
//    置き場所: <あなたの Unity プロジェクト>/Assets/Editor/BuildMotionPack.cs
//
// 使い方:
//   1. Unity のメニュー  Everheim ▸ モーションを書き出す
//   2. `Assets/EverheimMotions/` の中にある AnimationClip と AnimatorController が
//      1ファイル1バンドルで `<プロジェクト>/MotionOut/` に出る
//   3. 出来た `.bundle` と、自分で書いた `.motion` を
//      `BepInEx/config/Everheim/motions/` に置く
//
// 🔴 Unity の版はゲームと合わせる（Valheim 1.0 は **Unity 6000.0.75f1**）。
//    版が違う AssetBundle は `AssetBundle.LoadFromFile` が null を返して読めない。
//
// 🔴 書き出し先は StandaloneWindows64。サーバーもクライアントも Windows 前提。

using System.IO;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

public static class BuildMotionPack
{
    private const string SourceFolder = "Assets/EverheimMotions";
    private const string OutFolder    = "MotionOut";

    [MenuItem("Everheim/開発用/モーションを書き出す")]
    public static void Build()
    {
        if (!AssetDatabase.IsValidFolder(SourceFolder))
        {
            EditorUtility.DisplayDialog(
                "Everheim",
                $"{SourceFolder} が無い。\n\nそこにクリップ（.anim）や AnimatorController を置いてから実行する。",
                "OK");
            return;
        }

        string outDir = Path.Combine(Directory.GetCurrentDirectory(), OutFolder);
        Directory.CreateDirectory(outDir);

        // 1ファイル = 1バンドル にする。
        // 🔴 まとめると、1本直すたびに全部を配り直すことになる。
        string[] guids = AssetDatabase.FindAssets(
            "t:AnimationClip t:AnimatorController", new[] { SourceFolder });

        var builds = new List<AssetBundleBuild>();
        foreach (string guid in guids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            string name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();

            builds.Add(new AssetBundleBuild
            {
                assetBundleName = name + ".bundle",
                assetNames      = new[] { path },
            });

            Debug.Log($"[Everheim] 束ねる: {path} → {name}.bundle");
        }

        if (builds.Count == 0)
        {
            EditorUtility.DisplayDialog(
                "Everheim", $"{SourceFolder} に AnimationClip も AnimatorController も無い。", "OK");
            return;
        }

        BuildPipeline.BuildAssetBundles(
            outDir,
            builds.ToArray(),
            BuildAssetBundleOptions.ChunkBasedCompression,
            BuildTarget.StandaloneWindows64);

        AssetDatabase.Refresh();

        Debug.Log($"[Everheim] {builds.Count} 本を書き出した → {outDir}");
        EditorUtility.RevealInFinder(outDir);
    }

    /// <summary>
    /// 🔴 クリップが Humanoid になっているかを確かめる。
    ///   ボス（例 gd_king）は `isHuman=True` なので、**generic のクリップを渡しても骨が動かない**。
    ///   書き出す前にこれで見ておく。
    /// </summary>
    [MenuItem("Everheim/開発用/選択中のクリップを調べる")]
    public static void Inspect()
    {
        foreach (Object o in Selection.objects)
        {
            var clip = o as AnimationClip;
            if (clip == null) continue;

            Debug.Log(
                $"[Everheim] 「{clip.name}」 長さ={clip.length:0.00}s " +
                $"humanMotion={clip.humanMotion} legacy={clip.legacy} " +
                $"イベント={clip.events.Length}件 frameRate={clip.frameRate}");

            if (!clip.humanMotion)
                Debug.LogWarning(
                    $"[Everheim] 🔴 「{clip.name}」は humanMotion=false。" +
                    "ボスは Humanoid なので、このままだと骨が動かない可能性が高い。" +
                    "インポート設定の Rig を Humanoid にして、Avatar をボスのものに合わせる。");
        }
    }
}
