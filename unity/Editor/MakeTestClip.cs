// MakeTestClip.cs — パイプラインが通るかを確かめるための**使い捨てのテストクリップ**を作る。
//
// 🔴 これは「見せるモーション」ではない。**AssetBundle が Valheim 側で読めるか**だけを試す道具。
//    腕の骨を1本だけ回す、意味のない1秒のクリップ。
//
// 骨のパスは実機から採取した gd_king の骨組み（`52_MotionForge` の T7 出力）:
//   Armature/root/spine1/spine2/spine3/r_shoulder/r_arm1/r_arm2
//
// batchmode から:
//   Unity.exe -quit -batchmode -projectPath <ここ> -executeMethod MakeTestClip.MakeAndBuild

using System.IO;
using UnityEditor;
using UnityEngine;

public static class MakeTestClip
{
    private const string Folder   = "Assets/EverheimMotions";
    private const string ClipName = "ElderTestSwing";

    // 実機で採取した gd_king の骨（Animator のオブジェクトからの相対）
    private const string BonePath = "Armature/root/spine1/spine2/spine3/r_shoulder/r_arm1";

    [MenuItem("Everheim/開発用/テストクリップを作る")]
    public static void Make()
    {
        if (!AssetDatabase.IsValidFolder(Folder))
            AssetDatabase.CreateFolder("Assets", "EverheimMotions");

        var clip = new AnimationClip();
        clip.frameRate = 30f;
        clip.legacy = false;

        // 腕を 0 → 60度 → 0 に振る（localRotation を4成分とも書く）
        float[] t  = { 0f, 0.35f, 1.0f };
        float[] ax = { 0f, Mathf.Sin(60f * Mathf.Deg2Rad / 2f), 0f };
        float[] aw = { 1f, Mathf.Cos(60f * Mathf.Deg2Rad / 2f), 1f };

        clip.SetCurve(BonePath, typeof(Transform), "localRotation.x", Curve(t, ax));
        clip.SetCurve(BonePath, typeof(Transform), "localRotation.y", Curve(t, new[] { 0f, 0f, 0f }));
        clip.SetCurve(BonePath, typeof(Transform), "localRotation.z", Curve(t, new[] { 0f, 0f, 0f }));
        clip.SetCurve(BonePath, typeof(Transform), "localRotation.w", Curve(t, aw));
        clip.EnsureQuaternionContinuity();

        // 🔴 当たり判定。Everheim 側でも `.motion` の `events` で上書きできるが、
        //    ここで焼いておけば `.motion` に書かなくても当たる。
        AnimationUtility.SetAnimationEvents(clip, new[]
        {
            new AnimationEvent { functionName = "OnAttackTrigger", time = 0.35f },
        });

        string path = $"{Folder}/{ClipName}.anim";
        AssetDatabase.CreateAsset(clip, path);
        AssetDatabase.SaveAssets();

        Debug.Log($"[Everheim] テストクリップを作った: {path} 長さ={clip.length:0.00}s " +
                  $"humanMotion={clip.humanMotion} イベント={clip.events.Length}件");
    }

    /// <summary>batchmode 用。作って束ねるところまで一気にやる。</summary>
    public static void MakeAndBuild()
    {
        Make();
        BuildMotionPack.Build();

        string outDir = Path.Combine(Directory.GetCurrentDirectory(), "MotionOut");
        if (Directory.Exists(outDir))
            foreach (string f in Directory.GetFiles(outDir))
                Debug.Log($"[Everheim] 出来た: {Path.GetFileName(f)} ({new FileInfo(f).Length} bytes)");
        else
            Debug.LogError("[Everheim] MotionOut が出来ていない。");
    }

    private static AnimationCurve Curve(float[] times, float[] values)
    {
        var keys = new Keyframe[times.Length];
        for (int i = 0; i < times.Length; i++) keys[i] = new Keyframe(times[i], values[i]);
        var c = new AnimationCurve(keys);
        for (int i = 0; i < keys.Length; i++)
        {
            AnimationUtility.SetKeyLeftTangentMode(c, i, AnimationUtility.TangentMode.ClampedAuto);
            AnimationUtility.SetKeyRightTangentMode(c, i, AnimationUtility.TangentMode.ClampedAuto);
        }
        return c;
    }
}
