// BakeElderClip.cs — 🔴 **人形に付けたポーズを、長老が再生できる形へ焼き直す**（[V-096]）。
//
// なぜ変換が要るか:
//   Animation ウィンドウが作るのは「**骨の回転のカーブ**」（generic）。
//   ところが長老は Humanoid（isHuman=True）で、再生時に Avatar が**筋肉空間へ変換して上書きする**。
//   ⇒ 骨に直接書いたカーブは**無視される**（[V-080追記] の指摘3）。
//
//   本来これを解決するのが「Blender で作って FBX にして Rig=Humanoid で読み込む」道で、
//   Unity が中で筋肉カーブへ変換してくれる。ここではそれを**Unity の中だけで**やる:
//
//     1フレームずつ人形にポーズを当てる
//       → HumanPoseHandler.GetHumanPose() で**その姿勢の筋肉値95本**を読む
//       → 筋肉名をキーにしたカーブとして書き直す
//
//   出来るのは `humanMotion=true` のクリップ。体格に依存しないので長老がそのまま再生できる。
//
// 使い方:
//   ① シーンに「長老の人形を出す」で人形が居ること
//   ② Project で焼きたい AnimationClip を1つ選ぶ
//   ③ メニュー  Everheim ▸ いまのクリップを技にする

using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

public static class BakeElderClip
{
    private const string OutFolder  = "Assets/EverheimMotions";
    private const string AvatarPath = "Assets/EverheimRigs/ElderPuppetAvatar.asset";
    private const float  Fps = 30f;

    [MenuItem("Everheim/4. いまのクリップを技にする", false, 40)]
    public static void Bake()
    {
        // 🔴 Project で選んでいなくても、**人形にいまつながっているクリップ**を焼く。
        //    「選んでから押す」という前提が1つ減る（観点B 指摘6）。
        var src = Selection.activeObject as AnimationClip;
        if (src == null)
        {
            var pup = GameObject.Find(ElderPuppet.RootName);
            if (pup != null) src = PoseKeys.Current(pup);
        }
        if (src == null)
        {
            EditorUtility.DisplayDialog("Everheim",
                "焼く技が見つかりません。\n" +
                "「Everheim ▸ 2. 新しい技のクリップを作る」からやり直すか、\n" +
                "Project ウィンドウで .anim を1つ選んでから押してください。", "はい");
            return;
        }
        BakeCore(src);
    }

    /// <summary>
    /// 🔴 **配線の実証専用**（batchmode から呼ぶ）。人形を出し、合成のポーズを付けたクリップを作って、
    /// それが筋肉カーブへ焼けるかを確かめる。見せるモーションではない。
    /// </summary>
    public static void SelfTest()
    {
        ElderPuppet.Build();
        var puppet = GameObject.Find(ElderPuppet.RootName);
        if (puppet == null) { Debug.LogError("[Everheim/selftest] 人形が出ていない。"); return; }

        // 人形の骨を直接回すカーブ（Animation ウィンドウが作るのと同じ形＝generic）
        // 🔴 パスは決め打ちしない。人型の対応表から「左の上腕」を引いて、そこからの相対パスを組む。
        Transform arm = FindDeep(puppet.transform, "l_arm1");
        Transform fore = arm != null ? FindDeep(arm, "l_arm2") : null;
        if (arm == null || fore == null)
        { Debug.LogError("[Everheim/selftest] 腕の骨が見つからない（l_arm1 / l_arm2）。"); return; }
        string Arm  = Rel(puppet.transform, arm);
        string Fore = Rel(puppet.transform, fore);
        Debug.Log("[Everheim/selftest] 使う骨: " + Arm + " / " + Fore);

        var test = new AnimationClip();
        test.frameRate = 30f;
        SetEuler(test, Arm,  0f, 0f, 0f, 0f,   0.4f, 0f, 0f, -70f,   0.9f, 0f, 0f, 25f);
        SetEuler(test, Fore, 0f, 0f, 0f, 0f,   0.4f, 0f, 0f, -40f,   0.9f, 0f, 0f, 10f);

        if (!AssetDatabase.IsValidFolder("Assets/EverheimClips"))
            AssetDatabase.CreateFolder("Assets", "EverheimClips");
        AssetDatabase.DeleteAsset("Assets/EverheimClips/_selftest.anim");
        AssetDatabase.CreateAsset(test, "Assets/EverheimClips/_selftest.anim");
        AssetDatabase.SaveAssets();

        BakeCore(AssetDatabase.LoadAssetAtPath<AnimationClip>("Assets/EverheimClips/_selftest.anim"));
    }

    private static Transform FindDeep(Transform root, string name)
    {
        if (root.name == name) return root;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform r = FindDeep(root.GetChild(i), name);
            if (r != null) return r;
        }
        return null;
    }
    private static string Rel(Transform root, Transform t)
    {
        var parts = new List<string>();
        while (t != null && t != root) { parts.Insert(0, t.name); t = t.parent; }
        return string.Join("/", parts.ToArray());
    }

    private static void SetEuler(AnimationClip c, string path,
        float t0, float x0, float y0, float z0,
        float t1, float x1, float y1, float z1,
        float t2, float x2, float y2, float z2)
    {
        // 骨の回転は Quaternion 4本のカーブで持つ（Euler だと Animation ウィンドウの見え方と揃わない）
        Quaternion q0 = Quaternion.Euler(x0, y0, z0);
        Quaternion q1 = Quaternion.Euler(x1, y1, z1);
        Quaternion q2 = Quaternion.Euler(x2, y2, z2);
        Comp(c, path, "m_LocalRotation.x", t0, q0.x, t1, q1.x, t2, q2.x);
        Comp(c, path, "m_LocalRotation.y", t0, q0.y, t1, q1.y, t2, q2.y);
        Comp(c, path, "m_LocalRotation.z", t0, q0.z, t1, q1.z, t2, q2.z);
        Comp(c, path, "m_LocalRotation.w", t0, q0.w, t1, q1.w, t2, q2.w);
    }
    private static void Comp(AnimationClip c, string path, string prop,
                             float t0, float v0, float t1, float v1, float t2, float v2)
    {
        var cu = new AnimationCurve(new Keyframe(t0, v0), new Keyframe(t1, v1), new Keyframe(t2, v2));
        AnimationUtility.SetEditorCurve(c, EditorCurveBinding.FloatCurve(path, typeof(Transform), prop), cu);
    }

    /// <summary>
    /// 🔴 **当たる時刻を秒で指定して焼く**（[V-230]。`eval_file` や他のスクリプトから呼ぶ）。
    /// 指定した時刻は元のクリップにも `Hit` イベントとして残すので、
    /// あとで「4. いまのクリップを技にする」を押し直しても同じ時刻で焼ける。
    /// </summary>
    public static void BakeWithHit(AnimationClip src, float hitAt)
    {
        if (src == null) { Debug.LogError("[Everheim] 🔴 焼くクリップが null。"); return; }
        float t = Mathf.Clamp(hitAt, 0f, Mathf.Max(0.01f, src.length - 0.01f));
        var evs = new List<AnimationEvent>();
        foreach (var e in AnimationUtility.GetAnimationEvents(src))
            if (e.functionName != "Hit") evs.Add(e);
        evs.Add(new AnimationEvent { functionName = "Hit", time = t });
        AnimationUtility.SetAnimationEvents(src, evs.ToArray());
        EditorUtility.SetDirty(src);
        BakeCore(src, t);
    }

    /// <summary>元のクリップに刺してある `Hit` イベントの時刻。無ければ -1。</summary>
    private static float SrcHit(AnimationClip src)
    {
        foreach (var e in AnimationUtility.GetAnimationEvents(src))
            if (e.functionName == "Hit") return e.time;
        return -1f;
    }

    /// <summary>動かなかったカーブを、両端2キーの定数カーブへ畳む（クリップを小さく保つ）。</summary>
    private static AnimationCurve Const(AnimationCurve c)
    {
        float v = c[0].value;
        return new AnimationCurve(new Keyframe(c[0].time, v), new Keyframe(c[c.length - 1].time, v));
    }

    private static void BakeCore(AnimationClip src, float hitAt = -1f)
    {
        var puppet = GameObject.Find(ElderPuppet.RootName);
        if (puppet == null)
        {
            EditorUtility.DisplayDialog("Everheim",
                "シーンに長老の人形が居ません。先に「Everheim ▸ 1. 長老の人形を出す」を押してください。", "はい");
            return;
        }

        var anim = puppet.GetComponent<Animator>();
        // 🔴 Avatar は Animator には付いていない（付けると Animation ウィンドウが骨を触れない）。
        //   ディスクのアセットから読む。
        Avatar av = anim != null ? anim.avatar : null;
        if (av == null) av = AssetDatabase.LoadAssetAtPath<Avatar>(AvatarPath);
        if (anim == null || av == null || !av.isValid)
        {
            Debug.LogError("[Everheim] 🔴 人形の Avatar が見つからない/無効（" + AvatarPath + "）。\n" +
                           "「Everheim ▸ 1. 長老の人形を出す」をもう一度押してください。");
            return;
        }

        string[] muscleNames = HumanTrait.MuscleName;
        int n = muscleNames.Length;
        int frames = Mathf.Max(2, Mathf.RoundToInt(src.length * Fps) + 1);

        var curves = new AnimationCurve[n];
        for (int i = 0; i < n; i++) curves[i] = new AnimationCurve();

        // 🔴 **サンプリングの間は Animator に Avatar を付けない。**
        //    人型 Avatar が付いたままだと、骨に直接書いたカーブ（generic）は
        //    Avatar のリターゲットに飲まれて transform に届かない。
        //    `HumanPoseHandler` は Avatar を引数で受け取るので、付けなくても筋肉値は読める。
        Avatar keep = anim.avatar;
        anim.avatar = null;

        var rootT = new AnimationCurve[3];
        for (int i = 0; i < 3; i++) rootT[i] = new AnimationCurve();
        var rootQ = new AnimationCurve[4];
        for (int i = 0; i < 4; i++) rootQ[i] = new AnimationCurve();

        var handler = new HumanPoseHandler(av, puppet.transform);
        var pose = new HumanPose();
        float[] prev = null;
        float bestSpeed = 0f, bestTime = 0f;
        // 🔴 診断に使う骨は決め打ちにしない（観点A 指摘4）。
        //    「いちばん大きく回った骨」を後から選ぶので、蹴り技なら脚の骨が出る。
        var bones = new List<Transform>();
        var rest = new List<Quaternion>();
        foreach (Transform bt in puppet.GetComponentsInChildren<Transform>(true))
        {
            if (bt == puppet.transform || bt.name.StartsWith("_bone")) continue;
            bones.Add(bt); rest.Add(bt.localRotation);
        }
        var moved = new float[bones.Count];

        AnimationMode.StartAnimationMode();
        try
        {
            for (int f = 0; f < frames; f++)
            {
                float t = Mathf.Min(f / Fps, src.length);
                AnimationMode.BeginSampling();
                AnimationMode.SampleAnimationClip(puppet, src, t);
                AnimationMode.EndSampling();

                handler.GetHumanPose(ref pose);
                for (int i = 0; i < n && i < pose.muscles.Length; i++)
                    curves[i].AddKey(new Keyframe(t, pose.muscles[i]));

                // 🔴 当たる時刻の見当をつける: **筋肉値がいちばん速く動いた瞬間** ＝ 振りの一番速いところ。
                if (prev != null)
                {
                    float d = 0f;
                    for (int i = 0; i < n && i < pose.muscles.Length; i++)
                        d += Mathf.Abs(pose.muscles[i] - prev[i]);
                    if (d > bestSpeed) { bestSpeed = d; bestTime = t; }
                }
                prev = (float[])pose.muscles.Clone();
                for (int i = 0; i < bones.Count; i++)
                    moved[i] = Mathf.Max(moved[i], Quaternion.Angle(rest[i], bones[i].localRotation));

                // 🔴 **腰（Hips）の向きと位置も持っていく**（観点A 指摘3）。
                //    筋肉95本には腰の全体回転が入らないので、これを書かないと
                //    「腰を回すポーズ」が焼き直しで丸ごと消える。
                rootT[0].AddKey(new Keyframe(t, pose.bodyPosition.x));
                rootT[1].AddKey(new Keyframe(t, pose.bodyPosition.y));
                rootT[2].AddKey(new Keyframe(t, pose.bodyPosition.z));
                rootQ[0].AddKey(new Keyframe(t, pose.bodyRotation.x));
                rootQ[1].AddKey(new Keyframe(t, pose.bodyRotation.y));
                rootQ[2].AddKey(new Keyframe(t, pose.bodyRotation.z));
                rootQ[3].AddKey(new Keyframe(t, pose.bodyRotation.w));
            }
        }
        finally { AnimationMode.StopAnimationMode(); handler.Dispose(); anim.avatar = keep; }

        var clip = new AnimationClip();
        clip.frameRate = Fps;
        clip.legacy = false;

        // 🔴 **動かなかった筋肉も書く**（[V-230]）。書かなかった筋肉は再生時に 0（人型の既定の姿勢）になる。
        //    脚を動かさない技で脚の筋肉を省くと、構えの脚の形が失われて足が約2m浮いた。
        //    動かない分は両端2キーの定数カーブにして、クリップを小さく保つ。
        int written = 0, moving = 0;
        for (int i = 0; i < n; i++)
        {
            if (curves[i].length == 0) continue;
            bool flat = Flat(curves[i]);
            if (!flat) moving++;
            AnimationUtility.SetEditorCurve(
                clip, EditorCurveBinding.FloatCurve("", typeof(Animator), CurveName(muscleNames[i])),
                flat ? Const(curves[i]) : curves[i]);
            written++;
        }

        // 腰のチャンネル（動いていなくても書く。理由は上と同じ）
        string[] tn = { "RootT.x", "RootT.y", "RootT.z" };
        string[] qn = { "RootQ.x", "RootQ.y", "RootQ.z", "RootQ.w" };
        int rootWritten = 0, rootMoving = 0;
        for (int i = 0; i < 3; i++)
        {
            bool flat = Flat(rootT[i]);
            if (!flat) rootMoving++;
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), tn[i]),
                flat ? Const(rootT[i]) : rootT[i]);
            rootWritten++;
        }
        for (int i = 0; i < 4; i++)
        {
            bool flat = Flat(rootQ[i]);
            if (!flat) rootMoving++;
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), qn[i]),
                flat ? Const(rootQ[i]) : rootQ[i]);
            rootWritten++;
        }

        // いちばん大きく回った骨（診断用）
        string topBone = "（無し）"; float topDeg = 0f;
        for (int i = 0; i < bones.Count; i++)
            if (moved[i] > topDeg) { topDeg = moved[i]; topBone = bones[i].name; }

        if (moving == 0 && rootMoving == 0)
        {
            Debug.LogError(
                "[Everheim] 🔴 動いている筋肉が1本も無かった" +
                "（いちばん動いた骨: " + topBone + " が " + topDeg.ToString("0.0") + " 度）。\n" +
                "人形の**骨**（spine1 / r_leg1 / l_arm1 …）を回して姿勢を記録したか確認してください。\n" +
                "『_bone』という名前の箱は見た目だけなので、動かしても意味がありません。");
            return;
        }

        // 🔴 当たり判定のイベントを刺す。時刻は ①指定（BakeWithHit）②元のクリップの Hit イベント
        //    ③上で見つけた「いちばん速い瞬間」の順で決める。
        //    ③だけだと、叩きつけで腕を振り上げている途中（0.27s）を拾った（手が着くのは 0.60s・[V-230]）。
        float srcHit = SrcHit(src);
        string hitHow = hitAt >= 0f ? "指定した時刻"
                      : srcHit >= 0f ? "元のクリップの Hit イベントの時刻"
                      : "いちばん速く振れている瞬間を自動で拾った";
        float hit = Mathf.Clamp(hitAt >= 0f ? hitAt : srcHit >= 0f ? srcHit : bestTime,
                                0f, Mathf.Max(0.01f, src.length - 0.01f));
        AnimationUtility.SetAnimationEvents(clip, new[]
        {
            new AnimationEvent { functionName = "Hit", time = hit }
        });

        if (!AssetDatabase.IsValidFolder(OutFolder))
            AssetDatabase.CreateFolder("Assets", "EverheimMotions");
        string name = src.name.StartsWith("everheim_") ? src.name : "everheim_" + src.name;
        string path = OutFolder + "/" + name + ".anim";
        AssetDatabase.DeleteAsset(path);
        AssetDatabase.CreateAsset(clip, path);
        AssetDatabase.SaveAssets();

        Debug.Log(
            "=== Everheim: 技に焼き直した ===\n" +
            "  元: " + src.name + "（" + src.length.ToString("0.00") + "s / " + frames + " フレーム）\n" +
            "  出来たもの: " + path + "\n" +
            "  動いた筋肉: " + moving + " / " + n + " 本 ＋ 腰のチャンネル " + rootMoving + " / 7 本" +
            "（いちばん動いた骨: " + topBone + " が " + topDeg.ToString("0.0") + " 度）\n" +
            "  書いたカーブ: " + (written + rootWritten) + " 本（動かなかった分も定数で書く）\n" +
            "  🔴 当たる時刻: " + hit.ToString("0.00") + "s（" + hitHow + "）\n" +
            "  → この数字が気に入らなければ、秒数を言えば刺し直します（BakeElderClip.BakeWithHit）。\n" +
            "  次: この名前（" + name + "）を Claude に伝えてください。" +
            "コントローラ・バンドル・攻撃の数値・配備は Everheim 側でやります。");
    }

    // 🔴 指の筋肉だけ、クリップのカーブの名前が HumanTrait.MuscleName と違う。
    //    "Right Index 1 Stretched" → "RightHand.Index.1 Stretched"。前の名前のままだと Animator が読まない。
    public static string CurveName(string muscle)
    {
        string[] fingers = { "Thumb", "Index", "Middle", "Ring", "Little" };
        foreach (string side in new[] { "Left", "Right" })
            foreach (string f in fingers)
            {
                string head = side + " " + f + " ";
                if (muscle.StartsWith(head)) return side + "Hand." + f + "." + muscle.Substring(head.Length);
            }
        return muscle;
    }

    private static bool Flat(AnimationCurve c)
    {
        if (c.length < 2) return true;
        float min = c[0].value, max = c[0].value;
        for (int i = 1; i < c.length; i++)
        {
            float v = c[i].value;
            if (v < min) min = v;
            if (v > max) max = v;
        }
        return (max - min) < 0.002f;
    }
}
