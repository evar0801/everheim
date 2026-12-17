// MakeHumanoidTest.cs — ターン2の導通テスト用アセットを作る（使い捨て・見せるモーションではない）。
//
// 🔴 狙い（[V-082] ターン2）:
//   ① Humanoid のクリップは「筋肉カーブ」で、リグに依存しない。
//      ⇒ ボスの Avatar を抽出しなくても、筋肉カーブを直接書けば gd_king の Avatar がリターゲットするはず。
//      ここではリグ無しで筋肉カーブだけのクリップを作る（humanMotion=true になるかをログで見る）。
//   ② AnimatorController を丸ごと差し替えれば新しいトリガーを足せる（Valheim-Modding Wiki の制約の外）。
//      ここでは最小のコントローラ（Idle + Test、トリガー everheim_test）を作る。
//
// batchmode:
//   Unity.exe -quit -batchmode -nographics -projectPath <ここ> -executeMethod MakeHumanoidTest.MakeAndBuild

using System.IO;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

public static class MakeHumanoidTest
{
    private const string Folder   = "Assets/EverheimMotions";
    private const string ClipName = "ElderHumanoidSwing";
    private const string CtrlName = "EverheimTestController";

    [MenuItem("Everheim/開発用/ターン2: 人型テストクリップとコントローラを作る")]
    public static void Make()
    {
        if (!AssetDatabase.IsValidFolder(Folder))
            AssetDatabase.CreateFolder("Assets", "EverheimMotions");

        // ---- 筋肉名を実物から引く（記憶で書かない）----
        string[] all = HumanTrait.MuscleName;
        string armDU  = Find(all, "Right Arm Down-Up");
        string armFB  = Find(all, "Right Arm Front-Back");
        string foreSt = Find(all, "Right Forearm Stretch");
        string spine  = Find(all, "Spine Front-Back");
        string chest  = Find(all, "Chest Left-Right");
        Debug.Log($"[Everheim] 筋肉 {all.Length} 本。使う: {armDU} / {armFB} / {foreSt} / {spine} / {chest}");

        var clip = new AnimationClip();
        clip.frameRate = 30f;
        clip.legacy = false;

        // 右腕を大きく振り上げて振り下ろす（-1〜1 の筋肉値）。1.2 秒。
        Set(clip, armDU,  K(0f, 0f), K(0.4f, 1f), K(0.8f, -0.6f), K(1.2f, 0f));
        Set(clip, armFB,  K(0f, 0f), K(0.4f, 0.6f), K(0.8f, -0.4f), K(1.2f, 0f));
        Set(clip, foreSt, K(0f, 0f), K(0.4f, 0.8f), K(0.8f, -0.2f), K(1.2f, 0f));
        Set(clip, spine,  K(0f, 0f), K(0.4f, -0.4f), K(0.8f, 0.5f), K(1.2f, 0f));
        Set(clip, chest,  K(0f, 0f), K(0.4f, 0.5f), K(0.8f, -0.3f), K(1.2f, 0f));

        var st = AnimationUtility.GetAnimationClipSettings(clip);
        st.loopTime = false;
        AnimationUtility.SetAnimationClipSettings(clip, st);

        AnimationUtility.SetAnimationEvents(clip, new[]
        {
            new AnimationEvent { functionName = "OnAttackTrigger", time = 0.6f },
        });

        string clipPath = $"{Folder}/{ClipName}.anim";
        AssetDatabase.CreateAsset(clip, clipPath);
        AssetDatabase.SaveAssets();
        var saved = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
        Debug.Log($"[Everheim] 人型テストクリップ: {clipPath} 長さ={saved.length:0.00}s humanMotion={saved.humanMotion} イベント={saved.events.Length}");

        // ---- 最小のコントローラ ----
        string ctrlPath = $"{Folder}/{CtrlName}.controller";
        var ctrl = AnimatorController.CreateAnimatorControllerAtPath(ctrlPath);
        ctrl.AddParameter("everheim_test", AnimatorControllerParameterType.Trigger);
        // Valheim の ZSyncAnimation が毎フレーム触る float。無いと警告が出るだけだが、静かにしておく。
        foreach (string f in new[] { "forward_speed", "sideway_speed", "turn_speed", "footstep", "random", "idle" })
            ctrl.AddParameter(f, AnimatorControllerParameterType.Float);
        foreach (string b in new[] { "inWater", "dead", "sleeping" })
            ctrl.AddParameter(b, AnimatorControllerParameterType.Bool);

        var sm = ctrl.layers[0].stateMachine;
        var idle = sm.AddState("Idle");
        var test = sm.AddState("Test");
        test.motion = saved;
        sm.defaultState = idle;

        var toTest = sm.AddAnyStateTransition(test);
        toTest.AddCondition(AnimatorConditionMode.If, 0f, "everheim_test");
        toTest.hasExitTime = false;
        toTest.duration = 0.05f;
        toTest.canTransitionToSelf = false;

        var back = test.AddTransition(idle);
        back.hasExitTime = true;
        back.exitTime = 0.95f;
        back.duration = 0.1f;

        AssetDatabase.SaveAssets();
        Debug.Log($"[Everheim] テストコントローラ: {ctrlPath} params={ctrl.parameters.Length} states={sm.states.Length}");
    }

    public static void MakeAndBuild()
    {
        Make();
        BuildMotionPack.Build();
        string outDir = Path.Combine(Directory.GetCurrentDirectory(), "MotionOut");
        foreach (string f in Directory.GetFiles(outDir, "*.bundle"))
            Debug.Log($"[Everheim] 出来た: {Path.GetFileName(f)} ({new FileInfo(f).Length} bytes)");
    }

    private static string Find(string[] names, string want)
    {
        foreach (string n in names) if (n == want) return n;
        foreach (string n in names) if (n.Contains(want)) return n;
        Debug.LogError($"[Everheim] 筋肉名が無い: {want}");
        return want;
    }

    private static Keyframe K(float t, float v) { return new Keyframe(t, v); }

    private static void Set(AnimationClip clip, string muscle, params Keyframe[] keys)
    {
        var curve = new AnimationCurve(keys);
        for (int i = 0; i < keys.Length; i++)
        {
            AnimationUtility.SetKeyLeftTangentMode(curve, i, AnimationUtility.TangentMode.ClampedAuto);
            AnimationUtility.SetKeyRightTangentMode(curve, i, AnimationUtility.TangentMode.ClampedAuto);
        }
        // 🔴 筋肉カーブは path="" / type=Animator / propertyName=筋肉名。これが Humanoid クリップの実体。
        AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), muscle), curve);
    }
}
