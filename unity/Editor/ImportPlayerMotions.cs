// ImportPlayerMotions.cs — 既製の人型の動き（KayKit・Mixamo の FBX）を、プレイヤーの自作の動き（PlayerMotion）用の bundle にする。
// 2026-11-14・両手剣の4つの型（docs/design/greatsword_classes.md）から。
//
// 使い方（Claude が batchmode で回す。Unity を開かない）:
//   Unity.exe -quit -batchmode -nographics -projectPath <pipeline_copy> -executeMethod ImportPlayerMotions.Run -logFile <log>
//   入力: <pipeline_copy>/Assets/EverheimMotions/Player/import_spec.json（tools 側が書く）
//   出力: <pipeline_copy>/MotionOut/Player/<bundle> と <pipeline_copy>/MotionOut/Player/import_result.json
//
// やること（1本ごと）:
//   ① FBX を Humanoid にし、根の回転・高さ・水平位置をすべて姿勢へ焼き込む（その場で振る動きにする・ループしない）
//   ② 指定のクリップを .anim に写し、速さ（speed）で時間を縮め、最後の姿勢で長さ /0.7 まで伸ばす
//      （差し込み先 Shovel 1 は長さ×0.7 で抜け始めるので、元の動きが全部見えるようにする・PlayerMotion.cs の説明）
//   ③ 右手の速さが一番大きい時刻を測る（当たりの合図 OnAttackTrigger の目安）
//   ④ 全部を1つの bundle に書き出す

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class ImportPlayerMotions
{
    private const string Dir = "Assets/EverheimMotions/Player";
    private const float SlotExit = 0.7f;

    [Serializable] public class Item { public string name; public string fbx; public string clip; public float speed = 1f; public float trimStart = 0f; public float trimEnd = 0f; }
    [Serializable] public class Spec { public string bundle; public Item[] items; }
    [Serializable] public class Res { public string name; public string clip; public float srcLen; public float len; public float hit; public float peak; public string note; }
    [Serializable] public class ResList { public string bundle; public string bundlePath; public List<Res> items = new List<Res>(); }

    public static void Run()
    {
        var log = new StringBuilder();
        var outList = new ResList();
        try
        {
            string specPath = Path.Combine(Directory.GetCurrentDirectory(), Dir, "import_spec.json");
            var spec = JsonUtility.FromJson<Spec>(File.ReadAllText(specPath));
            outList.bundle = spec.bundle;
            var made = new List<string>();
            foreach (string fbx in spec.items.Select(i => i.fbx).Distinct()) PrepareFbx(fbx, log);

            foreach (Item it in spec.items)
            {
                var r = new Res { name = it.name, clip = it.clip };
                AnimationClip src = AssetDatabase.LoadAllAssetsAtPath(it.fbx).OfType<AnimationClip>()
                    .FirstOrDefault(c => c.name == it.clip && !c.name.StartsWith("__preview__"));
                if (src == null)
                {
                    r.note = "clip not found";
                    log.AppendLine($"NG {it.name}: {it.fbx} に {it.clip} が無い");
                    outList.items.Add(r);
                    continue;
                }
                r.srcLen = src.length;
                string animPath = $"{Dir}/everheim_pm_{it.name}.anim";
                AnimationClip dst = Retime(src, it, out float len);
                dst.name = "everheim_pm_" + it.name;
                AssetDatabase.DeleteAsset(animPath);
                AssetDatabase.CreateAsset(dst, animPath);
                r.len = len;
                MeasureHit(it.fbx, dst, r);
                made.Add(animPath);
                log.AppendLine($"OK {it.name}: {it.clip} {src.length:0.00}s → {len:0.00}s human={dst.humanMotion} hit={r.hit:0.00} peak={r.peak:0.00} {r.note}");
                outList.items.Add(r);
            }
            AssetDatabase.SaveAssets();

            string outDir = Path.Combine(Directory.GetCurrentDirectory(), "MotionOut", "Player");
            Directory.CreateDirectory(outDir);
            var b = new AssetBundleBuild { assetBundleName = spec.bundle, assetNames = made.ToArray() };
            var m = BuildPipeline.BuildAssetBundles(outDir, new[] { b }, BuildAssetBundleOptions.ChunkBasedCompression, BuildTarget.StandaloneWindows64);
            outList.bundlePath = m == null ? "" : Path.Combine(outDir, spec.bundle);
            log.AppendLine(m == null ? "NG bundle build failed" : $"bundle={outList.bundlePath} bytes={new FileInfo(outList.bundlePath).Length}");
            File.WriteAllText(Path.Combine(outDir, "import_result.json"), JsonUtility.ToJson(outList, true));
        }
        catch (Exception e)
        {
            log.AppendLine("EXC " + e);
        }
        Debug.Log("[ImportPlayerMotions]\n" + log);
    }

    /// <summary>
    /// 動きの形を数で測る（どの振りが「右肩上がりの切り上げ」か「左斜め下への薙ぎ」かを、見ずに選ぶため）。
    /// 入力: Dir/analyze_list.txt（1行1つの FBX のパス）。出力: MotionOut/Player/analyze_result.tsv
    /// 列: fbx・clip・長さ・腰の向きの回転（度・+は左回り）・右手が一番速い時刻・その前後0.15秒の右手の動き（右+/上+/前+・m）・始めと終わりの右手の高さ
    /// </summary>
    public static void Analyze()
    {
        var sb = new StringBuilder("fbx\tclip\tlen\tyaw\tpeakT\tdx\tdy\tdz\ty0\ty1\tpeakV\n");
        string root = Directory.GetCurrentDirectory();
        foreach (string raw in File.ReadAllLines(Path.Combine(root, Dir, "analyze_list.txt")))
        {
            string fbx = raw.Trim();
            if (fbx.Length == 0) continue;
            var log = new StringBuilder();
            PrepareFbx(fbx, log);
            foreach (AnimationClip c in AssetDatabase.LoadAllAssetsAtPath(fbx).OfType<AnimationClip>().Where(x => !x.name.StartsWith("__preview__")))
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(fbx);
                GameObject go = UnityEngine.Object.Instantiate(prefab);
                try
                {
                    Animator an = go.GetComponent<Animator>() ?? go.AddComponent<Animator>();
                    an.avatar = AssetDatabase.LoadAllAssetsAtPath(fbx).OfType<Avatar>().FirstOrDefault();
                    if (!an.isHuman) { sb.AppendLine($"{fbx}\t{c.name}\tnot human"); continue; }
                    Transform hand = an.GetBoneTransform(HumanBodyBones.RightHand), hips = an.GetBoneTransform(HumanBodyBones.Hips);
                    var ps = new List<Vector3>(); var yaws = new List<float>();
                    AnimationMode.StartAnimationMode();
                    for (float t = 0f; t <= c.length; t += 1f / 30f)
                    {
                        AnimationMode.BeginSampling(); AnimationMode.SampleAnimationClip(go, c, t); AnimationMode.EndSampling();
                        ps.Add(hand.position - new Vector3(hips.position.x, 0f, hips.position.z));
                        Vector3 f = hips.forward; yaws.Add(Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg);
                    }
                    AnimationMode.StopAnimationMode();
                    float yaw = 0f; for (int i = 1; i < yaws.Count; i++) yaw += Mathf.DeltaAngle(yaws[i - 1], yaws[i]);
                    int pk = 1; float best = 0f;
                    for (int i = 1; i < ps.Count; i++) { float v = (ps[i] - ps[i - 1]).magnitude * 30f; if (v > best) { best = v; pk = i; } }
                    int a = Mathf.Max(0, pk - 5), b = Mathf.Min(ps.Count - 1, pk + 5);
                    Vector3 d = ps[b] - ps[a];
                    sb.AppendLine($"{fbx}\t{c.name}\t{c.length:0.00}\t{-yaw:0}\t{pk / 30f:0.00}\t{d.x:0.00}\t{d.y:0.00}\t{d.z:0.00}\t{ps[0].y:0.00}\t{ps[ps.Count - 1].y:0.00}\t{best:0.0}");
                }
                finally { UnityEngine.Object.DestroyImmediate(go); }
            }
        }
        string outDir = Path.Combine(root, "MotionOut", "Player");
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "analyze_result.tsv"), sb.ToString());
        Debug.Log("[ImportPlayerMotions.Analyze] done");
    }

    /// <summary>import_spec.json の動き（焼いた .anim）を KayKit の人形で再生し、関節の位置を 30fps で書き出す（GIF 用）。出力: MotionOut/Player/joints.json</summary>
    public static void SampleJoints()
    {
        string root = Directory.GetCurrentDirectory();
        var spec = JsonUtility.FromJson<Spec>(File.ReadAllText(Path.Combine(root, Dir, "import_spec.json")));
        const string body = "Assets/EverheimMotions/Player/Rig_Medium_CombatMelee.fbx";
        HumanBodyBones[] bones = { HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest, HumanBodyBones.Neck, HumanBodyBones.Head,
            HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand, HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand,
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot };
        var sb = new StringBuilder("{\"names\":[");
        sb.Append(string.Join(",", bones.Select(b => "\"" + b + "\"").ToArray())).Append("],\"motions\":[");
        bool firstM = true;
        foreach (Item it in spec.items)
        {
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>($"{Dir}/everheim_pm_{it.name}.anim");
            if (clip == null) continue;
            GameObject go = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(body));
            try
            {
                Animator an = go.GetComponent<Animator>() ?? go.AddComponent<Animator>();
                an.avatar = AssetDatabase.LoadAllAssetsAtPath(body).OfType<Avatar>().FirstOrDefault();
                if (!firstM) sb.Append(","); firstM = false;
                sb.Append("{\"name\":\"").Append(it.name).Append("\",\"len\":").Append(clip.length.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)).Append(",\"frames\":[");
                AnimationMode.StartAnimationMode();
                bool firstF = true;
                for (float t = 0f; t <= clip.length + 1e-4f; t += 1f / 30f)
                {
                    AnimationMode.BeginSampling(); AnimationMode.SampleAnimationClip(go, clip, t); AnimationMode.EndSampling();
                    if (!firstF) sb.Append(","); firstF = false;
                    sb.Append("[");
                    for (int i = 0; i < bones.Length; i++)
                    {
                        Transform tr = an.GetBoneTransform(bones[i]);
                        Vector3 p = tr != null ? tr.position : Vector3.zero;
                        if (i > 0) sb.Append(",");
                        sb.Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[{0:0.000},{1:0.000},{2:0.000}]", p.x, p.y, p.z));
                    }
                    sb.Append("]");
                }
                AnimationMode.StopAnimationMode();
                sb.Append("]}");
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }
        sb.Append("]}");
        string outDir = Path.Combine(root, "MotionOut", "Player");
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "joints.json"), sb.ToString());
        Debug.Log("[ImportPlayerMotions.SampleJoints] done");
    }

    private static void PrepareFbx(string fbx, StringBuilder log)
    {
        var mi = AssetImporter.GetAtPath(fbx) as ModelImporter;
        if (mi == null) { log.AppendLine("NG no importer " + fbx); return; }
        mi.animationType = ModelImporterAnimationType.Human;
        mi.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
        mi.importAnimation = true;
        ModelImporterClipAnimation[] clips = mi.clipAnimations != null && mi.clipAnimations.Length > 0 ? mi.clipAnimations : mi.defaultClipAnimations;
        foreach (var c in clips)
        {
            c.loopTime = false;
            c.lockRootRotation = true; c.keepOriginalOrientation = true;
            c.lockRootHeightY = true; c.keepOriginalPositionY = true; c.heightFromFeet = true;
            c.lockRootPositionXZ = true; c.keepOriginalPositionXZ = true;
        }
        mi.clipAnimations = clips;
        mi.SaveAndReimport();
        var av = AssetDatabase.LoadAllAssetsAtPath(fbx).OfType<Avatar>().FirstOrDefault();
        log.AppendLine($"fbx {fbx}: clips={clips.Length} avatar valid={av != null && av.isValid} human={av != null && av.isHuman}");
    }

    private static AnimationClip Retime(AnimationClip src, Item it, out float len)
    {
        float s = it.speed > 0.01f ? it.speed : 1f;
        float t0 = Mathf.Clamp(it.trimStart, 0f, src.length);
        float t1 = it.trimEnd > 0f ? Mathf.Clamp(it.trimEnd, t0 + 0.05f, src.length) : src.length;
        float body = (t1 - t0) / s;
        len = body / SlotExit;
        var dst = new AnimationClip { frameRate = 60f };
        foreach (EditorCurveBinding bd in AnimationUtility.GetCurveBindings(src))
        {
            AnimationCurve c = AnimationUtility.GetEditorCurve(src, bd);
            // 体の水平の移動（走り込み・滑り）は消してその場の振りにする。回転と高さは残す
            if (bd.propertyName == "RootT.x" || bd.propertyName == "RootT.z")
            {
                // 🔴 切り出した始めの値で止めると、走り込んだ後の位置（約1.5m 前）に体が残る。体の中心を原点に置く
                AnimationUtility.SetEditorCurve(dst, bd, AnimationCurve.Constant(0f, len, 0f));
                continue;
            }
            var keys = new List<Keyframe>();
            // 等間隔で取り直す（切り出しと速さの変更で、元の接線をそのまま使えないため）
            int n = Mathf.Max(2, Mathf.CeilToInt(body * 60f) + 1);
            for (int i = 0; i < n; i++)
            {
                float tt = Mathf.Min(body, i / 60f);
                keys.Add(new Keyframe(tt, c.Evaluate(t0 + tt * s)));
            }
            keys.Add(new Keyframe(len, c.Evaluate(t1)));
            var nc = new AnimationCurve(keys.ToArray());
            for (int i = 0; i < nc.length; i++) AnimationUtility.SetKeyLeftTangentMode(nc, i, AnimationUtility.TangentMode.Linear);
            for (int i = 0; i < nc.length; i++) AnimationUtility.SetKeyRightTangentMode(nc, i, AnimationUtility.TangentMode.Linear);
            AnimationUtility.SetEditorCurve(dst, bd, nc);
        }
        var st = AnimationUtility.GetAnimationClipSettings(dst);
        st.loopTime = false;
        // 🔴 体の向きと高さは姿勢に焼き込む（Valheim は根の移動量の回転を捨てる・docs/knowledge/プレイヤーの動きの回転はゲームで捨てられる…）
        st.loopBlendOrientation = true; st.loopBlendPositionY = true;
        AnimationUtility.SetAnimationClipSettings(dst, st);
        return dst;
    }

    private static void MeasureHit(string fbx, AnimationClip clip, Res r)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(fbx);
        GameObject go = UnityEngine.Object.Instantiate(prefab);
        try
        {
            Animator an = go.GetComponent<Animator>();
            if (an == null) an = go.AddComponent<Animator>();
            an.avatar = AssetDatabase.LoadAllAssetsAtPath(fbx).OfType<Avatar>().FirstOrDefault();
            Transform hand = an.isHuman ? an.GetBoneTransform(HumanBodyBones.RightHand) : null;
            Transform hips = an.isHuman ? an.GetBoneTransform(HumanBodyBones.Hips) : null;
            if (hand == null) { r.note = "no hand"; r.hit = clip.length * 0.35f; return; }
            float body = clip.length * SlotExit;
            Vector3 prev = Vector3.zero; bool has = false;
            float best = -1f, bestT = body * 0.5f;
            AnimationMode.StartAnimationMode();
            for (float t = 0f; t <= body; t += 1f / 60f)
            {
                AnimationMode.BeginSampling();
                AnimationMode.SampleAnimationClip(go, clip, t);
                AnimationMode.EndSampling();
                Vector3 p = hand.position - (hips != null ? new Vector3(hips.position.x, 0f, hips.position.z) : Vector3.zero);
                if (has)
                {
                    float v = (p - prev).magnitude * 60f;
                    if (v > best) { best = v; bestT = t; }
                }
                prev = p; has = true;
            }
            AnimationMode.StopAnimationMode();
            r.hit = bestT; r.peak = best;
            if (best <= 0.01f) r.note = "hand did not move (sample failed?)";
        }
        finally { UnityEngine.Object.DestroyImmediate(go); }
    }
}
