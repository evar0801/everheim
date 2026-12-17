// BonemassPuppet.cs — 🔴 **ボーンマスの人形**と、**Avatar と出力先を引数に取る焼き直し**（[V-269]〜[V-271] の続き）。
//
// 長老の道具（ElderPuppet・BakeElderClip・PoseKeys・NewClip）は長老に固定されている。
// ボーンマスでそれをそのまま呼ぶと、長老の Avatar で焼かれるか、長老の録画用コントローラが書き換わる（[V-270]）。
// ⇒ 長老のファイルは触らず、ここに別に持つ。
//
// 長老との違い:
//   長老は「起動して採った骨組み（動いている最中の姿勢）で立て、Avatar の T ポーズだけ定義から取る」（[V-244追記6]）。
//   ボーンマスは起動して採った骨組みが無いので、**定義（Bonemass.avatar.json）の T ポーズそのままで立て、同じ定義で Avatar を組む**。
//   立ち姿と T ポーズが一致するので、[V-244追記6] のずれは最初から起きない。
//   定義の先頭の行（`bonemass(Clone)`・親が空）は人形の根（BonemassPuppet）に当たる。どちらも無回転・原点。
//
// 呼び方（tools/motion.py と docs/research/motion_bonemass_*/ の姿勢の表から）:
//   BonemassPuppet.Build()                                       人形を出す（戻り値は報告の文）
//   DefPuppet.NewClip(puppet, path, BonemassPuppet.CtrlPath)     録るクリップを作り、人形の録画用コントローラにつなぐ
//   DefPuppet.Record(puppet, clip, 秒, hips)                     いまの姿勢をその時刻に記録する
//   BossBake.Bake(puppet, avatar, clip, 当たる秒, 出力先フォルダ)  筋肉のカーブへ焼き直す（戻り値は焼いた技のパス）

using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

public static class BonemassPuppet
{
    public const string RootName   = "BonemassPuppet";
    public const string DefPath    = "Assets/EverheimRigs/Bonemass.avatar.json";
    public const string AvatarPath = "Assets/EverheimRigs/BonemassPuppetAvatar.asset";
    public const string CtrlPath   = "Assets/EverheimRigs/BonemassPuppetController.controller";
    public const string ClipFolder = "Assets/EverheimClips/Bonemass";
    public const string OutFolder  = "Assets/EverheimMotions/Bonemass";
    // 🔴 焼くときに体を下げる高さ（m）。ゲームのバニラの待機では腰が Animator の原点の高さ（0.00m・足は −2.0m）にあるのに、
    //    この人形は足元を原点に立てるので立ち姿の腰が 2.35m にある。下げずに焼くと、ゲームでは技に入った瞬間に体が約2.3m 浮く
    //    （2026-10-15 の judge で実測・[V-282]）。2.35 = 遅いひっかきの立ち姿（t=0）の腰の高さ
    public const float BodyDrop    = 2.35f;
    // 🔴 焼くときに体の向きを真上の軸で回す角度（度）。ゲームの大骨は Animator のある `Visual/model` が本体に対して 180°回っていて、
    //    バニラの待機は Animator の根の −Z（＝本体の前）を向く。この人形は定義の T ポーズのまま +Z を向くので、回さずに焼くと、
    //    ゲームでは技の間だけ大骨が後ろを向き、技の入り（0.25秒）と戻り（0.20秒）で 180°くるりと回っていた。戻りの途中で左足が 0.2m 余り浮いたのもこの回転
    //    （2026-10-29 に判定役へ顔・胸・腰の向きを出す行を一時的に足して実測・[V-301追記]）。人形と GIF は +Z のまま組み、焼いた技だけを回す
    public const float FaceYaw     = 180f;

    public static string Build()
    {
        string report;
        DefPuppet.Build(DefPath, RootName, AvatarPath, CtrlPath, out report);
        return report;
    }
}

/// <summary>Avatar の定義（dump_boss_avatars.py が書く <プレハブ名>.avatar.json）の T ポーズで人形を立て、同じ定義で Avatar を組む。</summary>
public static class DefPuppet
{
    [System.Serializable] public class DefBone { public string name, parent; public float px, py, pz, rx, ry, rz, rw, sx, sy, sz; }
    [System.Serializable] public class DefHuman
    {
        public string humanName, boneName; public bool useDefaultValues;
        public float minx, miny, minz, maxx, maxy, maxz, cx, cy, cz, axisLength;
    }
    [System.Serializable] public class AvatarDef
    {
        public string name; public float humanScale;
        public float armStretch, legStretch, feetSpacing, upperArmTwist, lowerArmTwist, upperLegTwist, lowerLegTwist;
        public bool hasTranslationDoF;
        public DefBone[] skeleton; public DefHuman[] human;
    }

    public static GameObject Build(string defPath, string rootName, string avatarPath, string ctrlPath, out string report)
    {
        report = "";
        if (!File.Exists(defPath)) { report = "no def: " + defPath; Debug.LogError("[Everheim] " + report); return null; }
        AvatarDef def = JsonUtility.FromJson<AvatarDef>(File.ReadAllText(defPath));
        if (def == null || def.skeleton == null || def.skeleton.Length < 3 || def.human == null || def.human.Length == 0)
        { report = "def unreadable: " + defPath; Debug.LogError("[Everheim] " + report); return null; }

        var old = GameObject.Find(rootName);
        if (old != null) Object.DestroyImmediate(old);
        var root = new GameObject(rootName);

        // --- ① 定義の親の名前で階層を組む（並びの順に頼らない）---
        var made = new Dictionary<string, Transform>();
        var rest = new List<DefBone>();
        string rootDef = null;
        foreach (DefBone d in def.skeleton)
        {
            if (d == null || string.IsNullOrEmpty(d.name)) continue;
            if (string.IsNullOrEmpty(d.parent) && rootDef == null) { rootDef = d.name; made[d.name] = root.transform; }
            else rest.Add(d);
        }
        if (rootDef == null) { Object.DestroyImmediate(root); report = "def has no root"; Debug.LogError("[Everheim] " + report); return null; }
        bool progress = true;
        while (rest.Count > 0 && progress)
        {
            progress = false;
            for (int i = rest.Count - 1; i >= 0; i--)
            {
                DefBone d = rest[i];
                Transform parent;
                if (!made.TryGetValue(d.parent, out parent)) continue;
                var go = new GameObject(d.name);
                go.transform.SetParent(parent, false);
                go.transform.localPosition = new Vector3(d.px, d.py, d.pz);
                go.transform.localRotation = new Quaternion(d.rx, d.ry, d.rz, d.rw);
                go.transform.localScale    = new Vector3(d.sx, d.sy, d.sz);
                made[d.name] = go.transform;
                rest.RemoveAt(i);
                progress = true;
            }
        }
        if (rest.Count > 0)
        { Object.DestroyImmediate(root); report = "parents missing for " + rest.Count + " bones (e.g. " + rest[0].name + ")"; Debug.LogError("[Everheim] " + report); return null; }

        // --- ② Avatar（T ポーズ＝いま立っている姿勢。根だけは人形の名前で無回転・原点）---
        var skel = new List<SkeletonBone>();
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            var sb = new SkeletonBone();
            sb.name = t.name; sb.position = t.localPosition; sb.rotation = t.localRotation; sb.scale = t.localScale;
            skel.Add(sb);
        }
        var human = new List<HumanBone>();
        foreach (DefHuman h in def.human)
        {
            var hb = new HumanBone();
            hb.humanName = ElderPuppet.HumanName(h.humanName);
            hb.boneName  = h.boneName;
            hb.limit = new HumanLimit();
            hb.limit.useDefaultValues = h.useDefaultValues;
            if (!h.useDefaultValues)
            {
                hb.limit.min = new Vector3(h.minx, h.miny, h.minz);
                hb.limit.max = new Vector3(h.maxx, h.maxy, h.maxz);
                hb.limit.center = new Vector3(h.cx, h.cy, h.cz);
                hb.limit.axisLength = h.axisLength;
            }
            human.Add(hb);
        }
        var desc = new HumanDescription();
        desc.human = human.ToArray();
        desc.skeleton = skel.ToArray();
        desc.upperArmTwist = def.upperArmTwist; desc.lowerArmTwist = def.lowerArmTwist;
        desc.upperLegTwist = def.upperLegTwist; desc.lowerLegTwist = def.lowerLegTwist;
        desc.armStretch = def.armStretch;       desc.legStretch = def.legStretch;
        desc.feetSpacing = def.feetSpacing;     desc.hasTranslationDoF = def.hasTranslationDoF;

        Avatar avatar = AvatarBuilder.BuildHumanAvatar(root, desc);
        avatar.name = Path.GetFileNameWithoutExtension(avatarPath);
        EnsureFolder(Path.GetDirectoryName(avatarPath).Replace('\\', '/'));
        AssetDatabase.DeleteAsset(avatarPath);
        AssetDatabase.CreateAsset(avatar, avatarPath);

        // --- ③ Animator（Avatar は付けない＝骨のカーブを録れるように。体格の倍率を読む間だけ付ける）---
        var anim = root.AddComponent<Animator>();
        anim.applyRootMotion = false;
        float scale = -1f;
        if (avatar.isValid)
        {
            anim.avatar = avatar;
            anim.Rebind();
            scale = anim.humanScale;
        }
        anim.avatar = null;
        anim.Rebind();
        var ctrl = AssetDatabase.LoadAssetAtPath<AnimatorController>(ctrlPath);
        if (ctrl != null) anim.runtimeAnimatorController = ctrl;

        int drawn = Draw(made, human);
        AssetDatabase.SaveAssets();

        report = "puppet=" + rootName + " bones=" + (made.Count - 1) + " human=" + human.Count + " drawn=" + drawn
               + " valid=" + avatar.isValid + " isHuman=" + avatar.isHuman
               + " humanScale=" + scale.ToString("0.0000") + " def=" + def.humanScale.ToString("0.0000")
               + " height=" + Height(root.transform).ToString("0.00");
        Debug.Log("[Everheim] 人形を定義の T ポーズで立てた（" + defPath + "）: " + report);
        return root;
    }

    /// <summary>録るクリップを作り直し、人形の録画用コントローラ（人形ごとに別）の既定の状態にする。</summary>
    public static AnimationClip NewClip(GameObject puppet, string clipPath, string ctrlPath)
    {
        EnsureFolder(Path.GetDirectoryName(clipPath).Replace('\\', '/'));
        AssetDatabase.DeleteAsset(clipPath);
        var clip = new AnimationClip();
        clip.frameRate = 30f;
        clip.legacy = false;
        AssetDatabase.CreateAsset(clip, clipPath);

        var ctrl = AssetDatabase.LoadAssetAtPath<AnimatorController>(ctrlPath);
        if (ctrl == null)
        {
            EnsureFolder(Path.GetDirectoryName(ctrlPath).Replace('\\', '/'));
            ctrl = AnimatorController.CreateAnimatorControllerAtPath(ctrlPath);
        }
        var sm = ctrl.layers[0].stateMachine;
        AnimatorState state = null;
        foreach (ChildAnimatorState st in sm.states)
            if (st.state != null && st.state.name == clip.name) { state = st.state; break; }
        if (state == null) state = sm.AddState(clip.name);
        state.motion = clip;
        sm.defaultState = state;

        var anim = puppet.GetComponent<Animator>();
        if (anim == null) anim = puppet.AddComponent<Animator>();
        anim.runtimeAnimatorController = ctrl;
        anim.avatar = null;
        anim.applyRootMotion = false;
        AssetDatabase.SaveAssets();
        return AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
    }

    /// <summary>Avatar の Hips に当たる骨。</summary>
    public static Transform Hips(GameObject puppet, Avatar av)
    {
        foreach (HumanBone hb in av.humanDescription.human)
            if (hb.humanName == "Hips")
                foreach (Transform t in puppet.GetComponentsInChildren<Transform>(true))
                    if (t.name == hb.boneName) return t;
        return null;
    }

    /// <summary>いまの姿勢をその時刻に記録する（骨の回転全部と、根から腰までの位置）。PoseKeys.Record と同じ書き方。</summary>
    public static void Record(GameObject puppet, AnimationClip clip, float time, Transform hips)
    {
        foreach (Transform t in puppet.GetComponentsInChildren<Transform>(true))
        {
            if (t == puppet.transform || t.name.StartsWith("_bone")) continue;
            string path = Rel(puppet.transform, t);
            Quaternion q = t.localRotation;
            Key(clip, path, "m_LocalRotation.x", time, q.x);
            Key(clip, path, "m_LocalRotation.y", time, q.y);
            Key(clip, path, "m_LocalRotation.z", time, q.z);
            Key(clip, path, "m_LocalRotation.w", time, q.w);
        }
        for (Transform t = hips; t != null && t != puppet.transform; t = t.parent)
        {
            string path = Rel(puppet.transform, t);
            Vector3 p = t.localPosition;
            Key(clip, path, "m_LocalPosition.x", time, p.x);
            Key(clip, path, "m_LocalPosition.y", time, p.y);
            Key(clip, path, "m_LocalPosition.z", time, p.z);
        }
        Align(clip);
        EditorUtility.SetDirty(clip);
    }

    private static void Key(AnimationClip clip, string path, string prop, float time, float value)
    {
        var b = EditorCurveBinding.FloatCurve(path, typeof(Transform), prop);
        AnimationCurve cu = AnimationUtility.GetEditorCurve(clip, b) ?? new AnimationCurve();
        for (int i = 0; i < cu.length; i++)
            if (Mathf.Abs(cu[i].time - time) < 1e-4f) { cu.RemoveKey(i); break; }
        cu.AddKey(new Keyframe(time, value));
        AnimationUtility.SetEditorCurve(clip, b, cu);
    }

    /// <summary>隣り合うキーのクォータニオンの符号を揃える（q と −q が隣り合うと遠回りする）。PoseKeys.Align と同じ。</summary>
    private static void Align(AnimationClip clip)
    {
        string[] props = { "m_LocalRotation.x", "m_LocalRotation.y", "m_LocalRotation.z", "m_LocalRotation.w" };
        var byPath = new Dictionary<string, AnimationCurve[]>();
        foreach (EditorCurveBinding b in AnimationUtility.GetCurveBindings(clip))
        {
            if (b.type != typeof(Transform)) continue;
            int idx = System.Array.IndexOf(props, b.propertyName);
            if (idx < 0) continue;
            AnimationCurve[] set;
            if (!byPath.TryGetValue(b.path, out set)) { set = new AnimationCurve[4]; byPath[b.path] = set; }
            set[idx] = AnimationUtility.GetEditorCurve(clip, b);
        }
        foreach (var kv in byPath)
        {
            AnimationCurve[] c = kv.Value;
            if (c[0] == null || c[1] == null || c[2] == null || c[3] == null) continue;
            int len = c[0].length;
            if (len != c[1].length || len != c[2].length || len != c[3].length) continue;
            bool changed = false;
            for (int i = 1; i < len; i++)
            {
                float dot = c[0][i].value * c[0][i - 1].value + c[1][i].value * c[1][i - 1].value
                          + c[2][i].value * c[2][i - 1].value + c[3][i].value * c[3][i - 1].value;
                if (dot >= 0f) continue;
                for (int k = 0; k < 4; k++) { Keyframe kf = c[k][i]; kf.value = -kf.value; c[k].MoveKey(i, kf); }
                changed = true;
            }
            if (!changed) continue;
            for (int k = 0; k < 4; k++)
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(kv.Key, typeof(Transform), props[k]), c[k]);
        }
    }

    // 骨と骨の間に細い箱を置く（見た目だけ。名前は `_bone`）。人型の対応に無い葉（メッシュの入れ物など）へは引かない
    private static int Draw(Dictionary<string, Transform> made, List<HumanBone> human)
    {
        var mapped = new HashSet<string>();
        foreach (HumanBone hb in human) mapped.Add(hb.boneName);
        int drawn = 0;
        foreach (Transform t in made.Values)
        {
            var kids = new List<Transform>();
            for (int i = 0; i < t.childCount; i++) kids.Add(t.GetChild(i));
            foreach (Transform c in kids)
            {
                if (c.name.StartsWith("_bone")) continue;
                if (c.childCount == 0 && !mapped.Contains(c.name)) continue;
                float len = c.localPosition.magnitude;
                if (len < 1e-5f) continue;
                var bar = GameObject.CreatePrimitive(PrimitiveType.Cube);
                bar.name = "_bone";
                Object.DestroyImmediate(bar.GetComponent<Collider>());
                bar.transform.SetParent(t, false);
                bar.transform.localPosition = c.localPosition * 0.5f;
                bar.transform.localRotation = Quaternion.FromToRotation(Vector3.up, c.localPosition.normalized);
                float w = Mathf.Max(len * 0.18f, 1e-4f);
                bar.transform.localScale = new Vector3(w, len * 0.5f, w);
                drawn++;
            }
        }
        return drawn;
    }

    private static float Height(Transform root)
    {
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            if (t.name.StartsWith("_bone")) continue;
            if (t.position.y < lo) lo = t.position.y;
            if (t.position.y > hi) hi = t.position.y;
        }
        return hi > lo ? hi - lo : 0f;
    }

    public static string Rel(Transform root, Transform t)
    {
        var parts = new List<string>();
        while (t != null && t != root) { parts.Insert(0, t.name); t = t.parent; }
        return string.Join("/", parts.ToArray());
    }

    public static void EnsureFolder(string path)
    {
        if (string.IsNullOrEmpty(path) || AssetDatabase.IsValidFolder(path)) return;
        int i = path.LastIndexOf('/');
        string parent = path.Substring(0, i);
        EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, path.Substring(i + 1));
    }
}

/// <summary>BakeElderClip.BakeCore と同じ焼き直しを、人形・Avatar・出力先を引数にして行う（長老の固定を持たない）。</summary>
public static class BossBake
{
    private const float Fps = 30f;

    /// <summary>当たる時刻（秒）で焼く。元のクリップにも Hit を残す。戻り値は焼いた技のパス（失敗は null）。
    /// bodyDrop（m）だけ体を下げて焼く（RootT.y から bodyDrop ÷ 体格の倍率 を引く。1m で 0.2704 動くのを実測）。
    /// faceYaw（度）だけ体の向き（RootQ）と体の位置の前後左右（RootT.x・z）を真上の軸で回して焼く（大骨は BonemassPuppet.FaceYaw）。</summary>
    public static string Bake(GameObject puppet, Avatar av, AnimationClip src, float hitAt, string outFolder, float bodyDrop = 0f, float faceYaw = 0f)
    {
        if (puppet == null || av == null || !av.isValid || src == null)
        { Debug.LogError("[Everheim] 🔴 焼けない（人形・Avatar・クリップのどれかが無いか無効）"); return null; }
        var anim = puppet.GetComponent<Animator>();
        if (anim == null) { Debug.LogError("[Everheim] 🔴 人形に Animator が無い"); return null; }

        float hit = Mathf.Clamp(hitAt, 0f, Mathf.Max(0.01f, src.length - 0.01f));
        var srcEvs = new List<AnimationEvent>();
        foreach (var e in AnimationUtility.GetAnimationEvents(src)) if (e.functionName != "Hit") srcEvs.Add(e);
        srcEvs.Add(new AnimationEvent { functionName = "Hit", time = hit });
        AnimationUtility.SetAnimationEvents(src, srcEvs.ToArray());
        EditorUtility.SetDirty(src);

        string[] muscleNames = HumanTrait.MuscleName;
        int n = muscleNames.Length;
        int frames = Mathf.Max(2, Mathf.RoundToInt(src.length * Fps) + 1);
        var curves = new AnimationCurve[n];
        for (int i = 0; i < n; i++) curves[i] = new AnimationCurve();
        var rootT = new AnimationCurve[3]; for (int i = 0; i < 3; i++) rootT[i] = new AnimationCurve();
        var rootQ = new AnimationCurve[4]; for (int i = 0; i < 4; i++) rootQ[i] = new AnimationCurve();

        // 🔴 サンプリングの間は Animator に Avatar を付けない（骨のカーブがリターゲットに飲まれる）
        Avatar keep = anim.avatar;
        anim.avatar = null;
        var handler = new HumanPoseHandler(av, puppet.transform);
        var pose = new HumanPose();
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
                for (int i = 0; i < n && i < pose.muscles.Length; i++) curves[i].AddKey(new Keyframe(t, pose.muscles[i]));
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
        if (bodyDrop != 0f)
        {
            float hs = HumanScaleOf(av, puppet);
            var ks = rootT[1].keys;
            for (int i = 0; i < ks.Length; i++) ks[i].value -= bodyDrop / hs;
            rootT[1].keys = ks;
            Debug.Log("[Everheim] 体を " + bodyDrop.ToString("0.00") + "m 下げて焼く（RootT.y −" + (bodyDrop / hs).ToString("0.0000") + "・体格の倍率 " + hs.ToString("0.0000") + "）");
        }
        if (faceYaw != 0f)
        {
            // 全部のカーブは同じ時刻にキーを打ってあるので、番号でそろう
            var yq = Quaternion.Euler(0f, faceYaw, 0f);
            Keyframe[] tx = rootT[0].keys, tz = rootT[2].keys, qx = rootQ[0].keys, qy = rootQ[1].keys, qz = rootQ[2].keys, qw = rootQ[3].keys;
            for (int i = 0; i < tx.Length; i++)
            {
                Vector3 p = yq * new Vector3(tx[i].value, 0f, tz[i].value);
                tx[i].value = p.x; tz[i].value = p.z;
                Quaternion q = yq * new Quaternion(qx[i].value, qy[i].value, qz[i].value, qw[i].value);
                qx[i].value = q.x; qy[i].value = q.y; qz[i].value = q.z; qw[i].value = q.w;
            }
            rootT[0].keys = tx; rootT[2].keys = tz;
            rootQ[0].keys = qx; rootQ[1].keys = qy; rootQ[2].keys = qz; rootQ[3].keys = qw;
            Debug.Log("[Everheim] 体の向きを " + faceYaw.ToString("0") + "° 回して焼く（RootQ・RootT.x/z）");
        }

        var clip = new AnimationClip();
        clip.frameRate = Fps;
        clip.legacy = false;
        int moving = 0;
        // 動かなかった筋肉も書く（書かないと再生時に 0 になる・[V-230]）
        for (int i = 0; i < n; i++)
        {
            if (curves[i].length == 0) continue;
            bool flat = Flat(curves[i]);
            if (!flat) moving++;
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), BakeElderClip.CurveName(muscleNames[i])),
                flat ? Const(curves[i]) : curves[i]);
        }
        string[] tn = { "RootT.x", "RootT.y", "RootT.z" };
        string[] qn = { "RootQ.x", "RootQ.y", "RootQ.z", "RootQ.w" };
        for (int i = 0; i < 3; i++)
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), tn[i]), Flat(rootT[i]) ? Const(rootT[i]) : rootT[i]);
        for (int i = 0; i < 4; i++)
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), qn[i]), Flat(rootQ[i]) ? Const(rootQ[i]) : rootQ[i]);
        if (moving == 0) { Debug.LogError("[Everheim] 🔴 動いている筋肉が1本も無かった"); return null; }
        AnimationUtility.SetAnimationEvents(clip, new[] { new AnimationEvent { functionName = "Hit", time = hit } });
        // 🔴 体の中心（RootT・RootQ）の動きを全部「姿勢に焼く」。既定（焼かない）だと、Unity は体の中心の上下・前後・向きを
        //    根の動きとして抜き出し、ゲームは applyRootMotion=False なのでそれを捨てる。足を踏んだまま沈む踏み込みでは
        //    体の中心が下がるぶんが消え、体が約0.38m 浮いて足が上がった（[V-286]・エディタで同じ再生をして再現）。
        //    基準は「元のまま（Original）」＝焼いた RootT の高さ（bodyDrop 込み）をそのまま使う
        var cs = AnimationUtility.GetAnimationClipSettings(clip);
        cs.loopBlendPositionY = true;  cs.keepOriginalPositionY = true;
        cs.loopBlendPositionXZ = true; cs.keepOriginalPositionXZ = true;
        cs.loopBlendOrientation = true; cs.keepOriginalOrientation = true;
        AnimationUtility.SetAnimationClipSettings(clip, cs);

        DefPuppet.EnsureFolder(outFolder);
        string name = src.name.StartsWith("everheim_") ? src.name : "everheim_" + src.name;
        string path = outFolder + "/" + name + ".anim";
        AssetDatabase.DeleteAsset(path);
        AssetDatabase.CreateAsset(clip, path);
        AssetDatabase.SaveAssets();
        Debug.Log("[Everheim] 焼き直した: " + path + "（動いた筋肉 " + moving + " / " + n + " 本・当たる " + hit.ToString("0.00") + "秒・Avatar " + av.name + "）");
        return path;
    }

    /// <summary>Avatar の体格の倍率（Animator に一時的に付けて読む）。</summary>
    private static float HumanScaleOf(Avatar av, GameObject puppet)
    {
        var anim = puppet.GetComponent<Animator>();
        Avatar keep = anim.avatar;
        anim.avatar = av;
        float hs = anim.humanScale;
        anim.avatar = keep;
        return hs > 0f ? hs : 1f;
    }

    private static AnimationCurve Const(AnimationCurve c)
    {
        float v = c[0].value;
        return new AnimationCurve(new Keyframe(c[0].time, v), new Keyframe(c[c.length - 1].time, v));
    }

    private static bool Flat(AnimationCurve c)
    {
        if (c.length < 2) return true;
        float min = c[0].value, max = c[0].value;
        for (int i = 1; i < c.length; i++) { float v = c[i].value; if (v < min) min = v; if (v > max) max = v; }
        return (max - min) < 0.002f;
    }
}
