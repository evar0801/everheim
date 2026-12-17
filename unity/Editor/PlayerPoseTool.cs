// PlayerPoseTool.cs — 足先から頭まで、つまんでプレイヤーの姿勢を作り、ボタン1つでゲームの中で見る（2026-11-15）。
// 作者「Unityで摘める道具…めっちゃいいです！個人的に足先から頭までこだわりがあったから」
//       「あなたが要所を打つ方式で行きたいけど、まず通常時の用意と構えから作れば入りやすいと思う」
//
// 開き方: tools/mocap/姿勢を作る.bat（この .cs を複製の Unity へ写してから、Unity を開いてこの窓を出す）。メニュー Everheim ▸ 姿勢を作る でも開く。
// 操作（窓には書かない・説明はスキル valheim-motion-capture）:
//   Scene の球をクリック → W で動かす / E で回す（Ctrl+Z で戻る）。腰を動かすと上半身と剣が付いてくる（足は地面に置いたまま）。
//   つまめる所: 腰・胴・頭・右肩・左肩・右手（＝剣）・左手・右肘・左肘・右足・左足・右膝・左膝・右つま先・左つま先
//   両手持ち: 左手は剣の柄（右手から「握りの間」だけ柄頭の側）へ自動で付く。左手を選ぶと手首の回りだけ回せる。
//   元: Assets/EverheimMotions/Player の .anim の始めの姿勢から始める（cg7＝KayKit の両手の構え など）
//   保存: 姿勢を2秒の繰り返すクリップに焼き（筋肉の曲線・体の向きと高さは姿勢に焼き込む）、everheim_pm_<名前>.bundle と <名前>.pmotion を
//         out/mocap/test_motions へ置く（友人への配布には入らない）。つまみの位置は out/mocap/poses/<名前>.json。
//   保存してゲームで見る: 上に加えて tools/skill_rec.py で Krom を持たせて正面と横から録り、動画（all.mp4）を開く。
//
// 骨組みは KeyPlayerMotions.BuildVanilla（vanilla_rig.json＝ゲームの player_male）。焼き込み（MocapRetarget・KeyPlayerMotions）と同じ骨組みなので、
// ここで見た姿勢がそのままゲームの姿勢になる。表示は筋肉の値へ直した後の姿勢（ゲームが鳴らす形）で、腕や脚が届かない所は届かないまま見える。
// 正本は 元のリポジトリ/docs/research/motion_greatsword/unity_editor/PlayerPoseTool.cs。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

public class PlayerPoseTool : EditorWindow
{
    const string MainRepo = "<REPO_ROOT>";
    const string AssetDir = "Assets/EverheimMotions/Player";
    const float ClipLen = 2f;
    static string PoseDir => MainRepo + "/out/mocap/poses";
    static string TestDest => MainRepo + "/out/mocap/test_motions";

    public enum C { Hips, Torso, Head, ClavR, ClavL, HandR, HandL, ElbowR, ElbowL, FootR, FootL, KneeR, KneeL, ToeR, ToeL }
    static readonly string[] CName = { "腰", "胴", "頭", "右肩", "左肩", "右手", "左手", "右肘", "左肘", "右足", "左足", "右膝", "左膝", "右つま先", "左つま先" };
    const int N = 15;
    static bool HasPos(C c) => c == C.Hips || c == C.Torso || c == C.Head || c == C.ClavR || c == C.ClavL || c == C.HandR || c == C.HandL || c == C.ElbowR || c == C.ElbowL || c == C.FootR || c == C.FootL || c == C.KneeR || c == C.KneeL;
    static bool HasRot(C c) => !(c == C.ElbowR || c == C.ElbowL || c == C.KneeR || c == C.KneeL);

    // 細かい骨（背骨・胸・胸の上・首・両手の指15本ずつ）。親から見た追加の回り。先をつまむと向き、E で回る
    static readonly HumanBodyBones[] FkBones = BuildFk();
    static HumanBodyBones[] BuildFk()
    {
        var l = new List<HumanBodyBones> { HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest, HumanBodyBones.Neck };
        for (int i = (int)HumanBodyBones.LeftThumbProximal; i <= (int)HumanBodyBones.RightLittleDistal; i++) l.Add((HumanBodyBones)i);
        return l.ToArray();
    }
    const int FkSpine = 4;
    static readonly string[] FingerJa = { "親指", "人差し指", "中指", "薬指", "小指" };
    static string FkName(int k)
    {
        if (k < FkSpine) return new[] { "背骨", "胸", "胸の上", "首" }[k];
        int f = k - FkSpine; string side = f < 15 ? "左" : "右"; f %= 15;
        return side + FingerJa[f / 3] + (f % 3 + 1);
    }

    // つまみ（世界の位置と向き）。EditorWindow に持たせるので Undo が効く
    [SerializeField] public Vector3[] pos = new Vector3[N];
    [SerializeField] public Quaternion[] rot = new Quaternion[N];
    [SerializeField] public bool twoHand = true;
    [SerializeField] public float gap = 0.11f;
    [SerializeField] public string poseName = "kamae";
    [SerializeField] int sel = (int)C.HandR, baseIdx, poseIdx;
    [SerializeField] public Quaternion[] fk;
    [SerializeField] bool showSpine = true, showFingers;
    [SerializeField] bool ready;

    // 骨組み（保存しない）
    GameObject go; Animator an; HumanPoseHandler hph; float[] neutral;
    Transform hips, spine, chest, uchest, neck, head, clavR, clavL, uaR, laR, hR, uaL, laL, hL, ulR, llR, fR, ulL, llL, fL, toeR, toeL, idxL, litL;
    Vector3 axisLocal = Vector3.forward;
    // かかと（骨が無いので、立ち姿で足首の真下・地面の高さ・少し後ろに置いた点を足の骨に固定する）
    Vector3 heelR, heelL; bool heelReady;
    Transform[] fkT = new Transform[0]; Quaternion[] fkNeutral = new Quaternion[0];
    HumanPose lastPose;
    string status = "";
    Process proc; readonly List<string> procOut = new List<string>();

    [MenuItem("Everheim/姿勢を作る", false, 20)]
    public static void Open()
    {
        var w = GetWindow<PlayerPoseTool>("姿勢");
        w.Init();
        w.Show();
        EditorApplication.delayCall += () =>
        {
            SceneView sv = SceneView.lastActiveSceneView ?? (SceneView.sceneViews.Count > 0 ? (SceneView)SceneView.sceneViews[0] : null);
            if (sv == null) sv = GetWindow<SceneView>();
            sv.LookAt(new Vector3(0f, 1.0f, 0f), Quaternion.Euler(10f, 150f, 0f), 2.6f);
            sv.Repaint();
        };
    }

    void OnEnable()
    {
        SceneView.duringSceneGui += OnScene;
        Undo.undoRedoPerformed += OnUndo;
        if (pos == null || pos.Length != N) pos = new Vector3[N];
        if (rot == null || rot.Length != N) rot = Enumerable.Repeat(Quaternion.identity, N).ToArray();
        if (fk == null || fk.Length != FkBones.Length) fk = Enumerable.Repeat(Quaternion.identity, FkBones.Length).ToArray();
        // スクリプトを直して読み直した後も、作りかけの姿勢のまま人形を立て直す
        EditorApplication.delayCall += () => { if (this != null && ready && go == null) { BuildRig(); Solve(); Repaint(); } };
    }

    void OnDisable()
    {
        SceneView.duringSceneGui -= OnScene;
        Undo.undoRedoPerformed -= OnUndo;
        EditorApplication.update -= Poll;
        if (go != null) DestroyImmediate(go);
    }

    void OnUndo() { Solve(); Repaint(); }

    void EnsureHeel()
    {
        if (heelReady || fR == null || toeR == null) return;
        var p0 = (Vector3[])pos.Clone(); var r0 = (Quaternion[])rot.Clone(); bool t0 = twoHand; bool had = ready;
        Stand();
        foreach (var (f, t, right) in new[] { (fR, toeR, true), (fL, toeL, false) })
        {
            if (t == null) continue;
            Vector3 fw = t.position - f.position; fw.y = 0f; fw.Normalize();
            Vector3 hw = new Vector3(f.position.x, t.position.y, f.position.z) - fw * 0.04f;
            if (right) heelR = f.InverseTransformPoint(hw); else heelL = f.InverseTransformPoint(hw);
        }
        heelReady = true;
        if (had) { pos = p0; rot = r0; twoHand = t0; Solve(); }
    }

    public void Init()
    {
        BuildRig();
        EnsureHeel();
        if (!ready)
        {
            string start = AssetDir + "/everheim_pm_cg7.anim";
            if (File.Exists(start)) { twoHand = true; LoadAnim(start); } else Stand();
            ready = true;
        }
        Solve();
    }

    // ---------- 骨組み ----------
    public bool BuildRig()
    {
        if (go != null) return true;
        var log = new StringBuilder();
        go = KeyPlayerMotions.BuildVanilla(log);
        if (go == null) { status = "vanilla_rig.json が無い"; Debug.LogError("[PlayerPoseTool] " + log); return false; }
        go.name = "PoseRig";
        foreach (Transform t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.hideFlags = HideFlags.DontSave | HideFlags.NotEditable;
        an = go.GetComponent<Animator>();
        hph = new HumanPoseHandler(an.avatar, go.transform);
        var hp0 = new HumanPose(); hph.GetHumanPose(ref hp0);
        neutral = new float[hp0.muscles.Length];
        axisLocal = KeyPlayerMotions.LoadAxis(log);
        Transform B(HumanBodyBones b) => an.GetBoneTransform(b);
        hips = B(HumanBodyBones.Hips); spine = B(HumanBodyBones.Spine); chest = B(HumanBodyBones.Chest); uchest = B(HumanBodyBones.UpperChest);
        neck = B(HumanBodyBones.Neck); head = B(HumanBodyBones.Head);
        clavR = B(HumanBodyBones.RightShoulder); clavL = B(HumanBodyBones.LeftShoulder);
        uaR = B(HumanBodyBones.RightUpperArm); laR = B(HumanBodyBones.RightLowerArm); hR = B(HumanBodyBones.RightHand);
        uaL = B(HumanBodyBones.LeftUpperArm); laL = B(HumanBodyBones.LeftLowerArm); hL = B(HumanBodyBones.LeftHand);
        ulR = B(HumanBodyBones.RightUpperLeg); llR = B(HumanBodyBones.RightLowerLeg); fR = B(HumanBodyBones.RightFoot); toeR = B(HumanBodyBones.RightToes);
        ulL = B(HumanBodyBones.LeftUpperLeg); llL = B(HumanBodyBones.LeftLowerLeg); fL = B(HumanBodyBones.LeftFoot); toeL = B(HumanBodyBones.LeftToes);
        idxL = B(HumanBodyBones.LeftIndexProximal); litL = B(HumanBodyBones.LeftLittleProximal);
        restLocal.Clear();
        foreach (Transform t in go.GetComponentsInChildren<Transform>(true)) restLocal[t] = (t.localPosition, t.localRotation);
        fkT = FkBones.Select(b => an.GetBoneTransform(b)).ToArray();
        SetNeutral(); headRest = head.rotation;
        fkNeutral = fkT.Select(t => t != null ? t.localRotation : Quaternion.identity).ToArray();
        return true;
    }

    Transform Top => uchest != null ? uchest : chest;
    readonly Dictionary<Transform, (Vector3, Quaternion)> restLocal = new Dictionary<Transform, (Vector3, Quaternion)>();

    /// <summary>骨組みの基準の姿勢（足は地面）から両腕を下ろした立ち姿</summary>
    public void Stand()
    {
        foreach (var kv in restLocal) { kv.Key.localPosition = kv.Value.Item1; kv.Key.localRotation = kv.Value.Item2; }
        go.transform.position = Vector3.zero; go.transform.rotation = Quaternion.identity;
        Capture();
        foreach (var (ua, la, h, ch, ce) in new[] { (uaR, laR, hR, C.HandR, C.ElbowR), (uaL, laL, hL, C.HandL, C.ElbowL) })
        {
            float len = (la.position - ua.position).magnitude + (h.position - la.position).magnitude;
            Quaternion q = Quaternion.FromToRotation(h.position - ua.position, Vector3.down);
            pos[(int)ch] = ua.position + Vector3.down * len * 0.96f + Vector3.forward * 0.03f;
            rot[(int)ch] = q * rot[(int)ch];
            pos[(int)ce] = ua.position + Vector3.down * len * 0.5f + Vector3.back * 0.35f;
        }
        twoHand = false;
        Solve();
    }

    void SetNeutral()
    {
        var hp = new HumanPose();
        hph.GetHumanPose(ref hp);
        hp.muscles = (float[])neutral.Clone();
        hp.bodyRotation = Quaternion.identity;
        hp.bodyPosition = new Vector3(0f, hp.bodyPosition.y, 0f);
        hph.SetHumanPose(ref hp);
        go.transform.position = Vector3.zero; go.transform.rotation = Quaternion.identity;
    }

    static Vector3 Ortho(Vector3 s, Vector3 p) { p = p.normalized; return s - p * Vector3.Dot(s, p); }

    static void TwoBone(Transform a, Transform b, Transform c, Vector3 target, Vector3 pole)
    {
        float la = (b.position - a.position).magnitude, lb = (c.position - b.position).magnitude;
        Vector3 at = target - a.position;
        float d = Mathf.Clamp(at.magnitude, Mathf.Abs(la - lb) + 1e-3f, la + lb - 1e-3f);
        Vector3 n = at.normalized;
        Vector3 m = Ortho(pole - a.position, n);
        if (m.sqrMagnitude < 1e-6f) m = Vector3.Cross(n, Vector3.right);
        m.Normalize();
        float cosA = Mathf.Clamp((la * la + d * d - lb * lb) / (2f * la * d), -1f, 1f);
        Vector3 elbow = a.position + n * (la * cosA) + m * (la * Mathf.Sqrt(1f - cosA * cosA));
        a.rotation = Quaternion.FromToRotation(b.position - a.position, elbow - a.position) * a.rotation;
        b.rotation = Quaternion.FromToRotation(c.position - b.position, a.position + n * d - b.position) * b.rotation;
    }

    static Vector3 Pole(Transform a, Transform b, Transform c, Vector3 fallback)
    {
        Vector3 mid = (a.position + c.position) * 0.5f;
        Vector3 d = b.position - mid;
        return b.position + (d.magnitude > 0.01f ? d.normalized : fallback) * 0.35f;
    }

    /// <summary>今の骨の形からつまみを取る</summary>
    void Capture()
    {
        pos[(int)C.Hips] = hips.position; rot[(int)C.Hips] = hips.rotation;
        rot[(int)C.Torso] = Top.rotation;
        rot[(int)C.Head] = head.rotation;
        rot[(int)C.ClavR] = clavR != null ? clavR.rotation : Quaternion.identity;
        rot[(int)C.ClavL] = clavL != null ? clavL.rotation : Quaternion.identity;
        pos[(int)C.HandR] = hR.position; rot[(int)C.HandR] = hR.rotation;
        pos[(int)C.HandL] = hL.position; rot[(int)C.HandL] = hL.rotation;
        pos[(int)C.ElbowR] = Pole(uaR, laR, hR, Vector3.back);
        pos[(int)C.ElbowL] = Pole(uaL, laL, hL, Vector3.back);
        pos[(int)C.FootR] = fR.position; rot[(int)C.FootR] = fR.rotation;
        pos[(int)C.FootL] = fL.position; rot[(int)C.FootL] = fL.rotation;
        pos[(int)C.KneeR] = Pole(ulR, llR, fR, Vector3.forward);
        pos[(int)C.KneeL] = Pole(ulL, llL, fL, Vector3.forward);
        rot[(int)C.ToeR] = toeR != null ? toeR.rotation : rot[(int)C.FootR];
        rot[(int)C.ToeL] = toeL != null ? toeL.rotation : rot[(int)C.FootL];
        if (fk == null || fk.Length != FkBones.Length) fk = new Quaternion[FkBones.Length];
        for (int k = 0; k < FkBones.Length; k++)
            fk[k] = k >= FkSpine && k < fkT.Length && fkT[k] != null ? Quaternion.Inverse(fkNeutral[k]) * fkT[k].localRotation : Quaternion.identity;
    }

    Vector3 Blade => hR != null ? (hR.rotation * axisLocal).normalized : Vector3.forward;

    /// <summary>つまみから骨を組み、筋肉の値へ直して（ゲームが鳴らす形）見せる</summary>
    public void Solve()
    {
        if (go == null && !BuildRig()) return;
        SetNeutral();
        hips.position = pos[(int)C.Hips]; hips.rotation = rot[(int)C.Hips];
        var chain = new[] { spine, chest, uchest }.Where(x => x != null).ToArray();
        Quaternion d = rot[(int)C.Torso] * Quaternion.Inverse(Top.rotation);
        Quaternion part = Quaternion.Slerp(Quaternion.identity, d, 1f / chain.Length);
        foreach (Transform b in chain) b.rotation = part * b.rotation;
        for (int k = 0; k < 3; k++) if (k < fkT.Length && fkT[k] != null) fkT[k].localRotation = fkT[k].localRotation * fk[k];
        if (clavR != null) clavR.rotation = rot[(int)C.ClavR];
        if (clavL != null) clavL.rotation = rot[(int)C.ClavL];
        if (neck != null)
        {
            Quaternion dh = rot[(int)C.Head] * Quaternion.Inverse(head.rotation);
            neck.rotation = Quaternion.Slerp(Quaternion.identity, dh, 0.4f) * neck.rotation;
            if (fkT.Length > 3 && fkT[3] != null) neck.localRotation = neck.localRotation * fk[3];
        }
        head.rotation = rot[(int)C.Head];

        for (int k = FkSpine; k < fkT.Length; k++) if (fkT[k] != null) fkT[k].localRotation = fkNeutral[k] * fk[k];
        TwoBone(uaR, laR, hR, pos[(int)C.HandR], pos[(int)C.ElbowR]);
        hR.rotation = rot[(int)C.HandR];
        if (twoHand)
        {
            Vector3 b = Blade;
            Vector3 lt = hR.position - b * gap;
            pos[(int)C.HandL] = lt;
            TwoBone(uaL, laL, hL, lt, pos[(int)C.ElbowL]);
            hL.rotation = rot[(int)C.HandL];
            if (idxL != null && litL != null)
                hL.rotation = Quaternion.FromToRotation(idxL.position - litL.position, b) * hL.rotation;
        }
        else
        {
            TwoBone(uaL, laL, hL, pos[(int)C.HandL], pos[(int)C.ElbowL]);
            hL.rotation = rot[(int)C.HandL];
        }

        TwoBone(ulR, llR, fR, pos[(int)C.FootR], pos[(int)C.KneeR]);
        fR.rotation = rot[(int)C.FootR];
        if (toeR != null) toeR.rotation = rot[(int)C.ToeR];
        TwoBone(ulL, llL, fL, pos[(int)C.FootL], pos[(int)C.KneeL]);
        fL.rotation = rot[(int)C.FootL];
        if (toeL != null) toeL.rotation = rot[(int)C.ToeL];

        var hp = new HumanPose();
        hph.GetHumanPose(ref hp);
        hph.SetHumanPose(ref hp);
        go.transform.position = Vector3.zero; go.transform.rotation = Quaternion.identity;
        lastPose = hp;
        SceneView.RepaintAll();
    }

    // ---------- つまみを動かしたときに付いてくるもの ----------
    static readonly C[] Upper = { C.HandR, C.HandL, C.ElbowR, C.ElbowL };

    public void ApplyPos(C c, Vector3 v)
    {
        int i = (int)c;
        if (c == C.ClavR || c == C.ClavL)
        {
            // 肩の付け根（上腕の始まり）を動かす: 鎖骨の長さはそのままで、鎖骨を回して付け根を寄せる
            Transform cl = c == C.ClavR ? clavR : clavL, ua = c == C.ClavR ? uaR : uaL;
            if (cl == null) return;
            Vector3 from = ua.position - cl.position, to = ua.position + v - cl.position;
            rot[i] = Quaternion.FromToRotation(from, to) * rot[i];
            return;
        }
        if (c == C.Torso || c == C.Head)
        {
            // 先をつまんで向ける（胴は腰から、頭は首の付け根から）
            Vector3 pivot = c == C.Torso ? hips.position : (neck != null ? neck.position : Top.position);
            Vector3 tip = c == C.Torso ? Top.position : head.position;
            if ((tip - pivot).sqrMagnitude < 1e-6f) return;
            ApplyRot(c, Quaternion.FromToRotation(tip - pivot, tip + v - pivot) * rot[i]);
            return;
        }
        pos[i] += v;
        if (c == C.Hips) foreach (C u in Upper) pos[(int)u] += v;
        if (c == C.FootR) pos[(int)C.KneeR] += v;
        if (c == C.FootL) pos[(int)C.KneeL] += v;
    }

    public void ApplyRot(C c, Quaternion nr)
    {
        int i = (int)c;
        Quaternion d = nr * Quaternion.Inverse(rot[i]);
        rot[i] = nr;
        void Turn(C u, Vector3 pivot)
        {
            int k = (int)u;
            pos[k] = pivot + d * (pos[k] - pivot);
            if (HasRot(u)) rot[k] = d * rot[k];
        }
        if (c == C.Hips || c == C.Torso)
        {
            Vector3 pivot = c == C.Hips ? hips.position : (spine != null ? spine.position : hips.position);
            foreach (C u in Upper) Turn(u, pivot);
            foreach (C u in new[] { C.Head, C.ClavR, C.ClavL }) rot[(int)u] = d * rot[(int)u];
            if (c == C.Hips) rot[(int)C.Torso] = d * rot[(int)C.Torso];
        }
        if (c == C.FootR) rot[(int)C.ToeR] = d * rot[(int)C.ToeR];
        if (c == C.FootL) rot[(int)C.ToeL] = d * rot[(int)C.ToeL];
    }

    Vector3 FkTip(int k)
    {
        Transform t = fkT[k];
        if (k < FkSpine)
        {
            Transform next = k == 0 ? (chest ?? uchest ?? neck) : k == 1 ? (uchest ?? neck) : k == 2 ? neck : head;
            if (next != null && next != t) return next.position;
        }
        if (t.childCount > 0) return t.GetChild(0).position;
        return t.position + (t.position - t.parent.position) * 0.7f;
    }

    Quaternion FkBaseLocal(int k) => fkT[k].localRotation * Quaternion.Inverse(fk[k]);

    void FkSetWorld(int k, Quaternion world)
    {
        Transform t = fkT[k];
        fk[k] = Quaternion.Inverse(FkBaseLocal(k)) * Quaternion.Inverse(t.parent.rotation) * world;
    }

    bool FkShown(int k) => k < fkT.Length && fkT[k] != null && (k < FkSpine ? showSpine : showFingers);

    Vector3 CtrlPos(C c)
    {
        switch (c)
        {
            case C.Hips: return hips.position;
            case C.Torso: return Top.position;
            case C.Head: return head.position;
            case C.ClavR: return uaR.position;
            case C.ClavL: return uaL.position;
            case C.HandL: return twoHand ? hL.position : pos[(int)c];
            case C.ToeR: return toeR != null ? toeR.position : fR.position;
            case C.ToeL: return toeL != null ? toeL.position : fL.position;
            default: return pos[(int)c];
        }
    }

    static Color ColorOf(C c)
    {
        string n = c.ToString();
        if (n.EndsWith("R")) return new Color(1f, 0.45f, 0.35f);
        if (n.EndsWith("L")) return new Color(0.35f, 0.7f, 1f);
        return new Color(0.4f, 1f, 0.5f);
    }

    // ---------- Scene ----------
    void OnScene(SceneView sv)
    {
        if (go == null) return;
        if (Tools.current != Tool.View) HandleUtility.AddDefaultControl(GUIUtility.GetControlID(FocusType.Passive));
        DrawBody();
        for (int i = 0; i < N; i++)
        {
            var c = (C)i;
            Vector3 p = CtrlPos(c);
            float s = HandleUtility.GetHandleSize(p) * (c == C.ElbowR || c == C.ElbowL || c == C.KneeR || c == C.KneeL ? 0.06f : 0.09f);
            Handles.color = sel == i ? Color.yellow : ColorOf(c);
            if (Handles.Button(p, Quaternion.identity, s, s * 1.3f, Handles.SphereHandleCap)) { sel = i; Repaint(); }
        }
        for (int k = 0; k < fkT.Length; k++)
        {
            if (!FkShown(k)) continue;
            Vector3 p = FkTip(k);
            float s = HandleUtility.GetHandleSize(p) * (k < FkSpine ? 0.06f : 0.035f);
            Handles.color = sel == N + k ? Color.yellow : new Color(0.95f, 0.8f, 1f);
            if (Handles.Button(p, Quaternion.identity, s, s * 1.3f, Handles.SphereHandleCap)) { sel = N + k; Repaint(); }
        }
        if (sel >= N)
        {
            int k = sel - N;
            if (k >= fkT.Length || fkT[k] == null) return;
            Transform t = fkT[k];
            if (Tools.current == Tool.Rotate)
            {
                EditorGUI.BeginChangeCheck();
                Quaternion nr = Handles.RotationHandle(t.rotation, t.position);
                if (EditorGUI.EndChangeCheck()) { Undo.RecordObject(this, "姿勢"); FkSetWorld(k, nr); Solve(); Repaint(); }
            }
            else
            {
                Vector3 tip = FkTip(k);
                EditorGUI.BeginChangeCheck();
                Vector3 np = Handles.PositionHandle(tip, Quaternion.identity);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(this, "姿勢");
                    FkSetWorld(k, Quaternion.FromToRotation(tip - t.position, np - t.position) * t.rotation);
                    Solve(); Repaint();
                }
            }
            return;
        }
        var sc = (C)sel;
        Vector3 sp = CtrlPos(sc);
        bool rotMode = (Tools.current == Tool.Rotate && HasRot(sc)) || !HasPos(sc) || (sc == C.HandL && twoHand);
        if (rotMode)
        {
            EditorGUI.BeginChangeCheck();
            Quaternion nr = Handles.RotationHandle(rot[sel], sp);
            if (EditorGUI.EndChangeCheck()) { Undo.RecordObject(this, "姿勢"); ApplyRot(sc, nr); Solve(); Repaint(); }
        }
        else
        {
            EditorGUI.BeginChangeCheck();
            Quaternion hr = Tools.pivotRotation == PivotRotation.Local && HasRot(sc) ? rot[sel] : Quaternion.identity;
            Vector3 np = Handles.PositionHandle(sp, hr);
            if (EditorGUI.EndChangeCheck()) { Undo.RecordObject(this, "姿勢"); ApplyPos(sc, np - sp); Solve(); Repaint(); }
        }
    }

    void Line(Transform a, Transform b, float w)
    {
        if (a == null || b == null) return;
        Handles.DrawAAPolyLine(w, a.position, b.position);
    }

    void DrawBody()
    {
        Handles.color = new Color(0.5f, 0.5f, 0.5f, 0.6f);
        Handles.DrawWireDisc(Vector3.zero, Vector3.up, 0.6f);
        Handles.DrawAAPolyLine(3f, Vector3.zero, Vector3.forward * 0.8f);
        Handles.color = new Color(0.92f, 0.9f, 0.85f);
        var spineLine = new List<Transform> { hips, spine, chest, uchest, neck, head }.Where(x => x != null).ToList();
        for (int i = 0; i + 1 < spineLine.Count; i++) Line(spineLine[i], spineLine[i + 1], 9f);
        Transform top = Top;
        foreach (var arm in new[] { new[] { top, clavR, uaR, laR, hR }, new[] { top, clavL, uaL, laL, hL } })
        {
            var a = arm.Where(x => x != null).ToArray();
            for (int i = 0; i + 1 < a.Length; i++) Line(a[i], a[i + 1], 7f);
        }
        foreach (var leg in new[] { new[] { hips, ulR, llR, fR, toeR }, new[] { hips, ulL, llL, fL, toeL } })
        {
            var a = leg.Where(x => x != null).ToArray();
            for (int i = 0; i + 1 < a.Length; i++) Line(a[i], a[i + 1], 8f);
        }
        Handles.color = new Color(0.92f, 0.9f, 0.85f, 0.9f);
        for (int k = FkSpine; k < fkT.Length; k++)
            if (fkT[k] != null && fkT[k].parent != null) Handles.DrawAAPolyLine(3f, fkT[k].parent.position, fkT[k].position);
        // 肘・膝から曲げる向きの目印へ
        foreach (var (j, c) in new[] { (laR, C.ElbowR), (laL, C.ElbowL), (llR, C.KneeR), (llL, C.KneeL) })
            if (j != null) { Handles.color = ColorOf(c); Handles.DrawDottedLine(j.position, CtrlPos(c), 4f); }
        Handles.color = new Color(0.92f, 0.9f, 0.85f, 0.9f);
        // かかとと足の裏
        foreach (var (f, t, hl) in new[] { (fR, toeR, heelR), (fL, toeL, heelL) })
            if (heelReady && f != null && t != null)
            {
                Vector3 hp = f.TransformPoint(hl);
                Handles.DrawAAPolyLine(6f, f.position, hp, t.position);
            }
        // つま先の先・顔の向き
        foreach (var (f, t) in new[] { (fR, toeR), (fL, toeL) })
            if (f != null && t != null) Handles.DrawAAPolyLine(6f, t.position, t.position + (t.position - f.position).normalized * 0.08f);
        Vector3 hc = head.position + head.up * 0.1f;
        Handles.DrawWireDisc(hc, (SceneView.currentDrawingSceneView != null ? SceneView.currentDrawingSceneView.camera.transform.forward : Vector3.forward), 0.11f);
        Handles.color = new Color(1f, 0.85f, 0.3f);
        Handles.DrawAAPolyLine(5f, hc, hc + (head.rotation * Quaternion.Inverse(headRest) * Vector3.forward).normalized * 0.2f);
        // 剣（柄 0.25m・刃 1.25m・鍔）
        Vector3 b = Blade, g0 = hR.position - b * 0.25f, g1 = hR.position + b * 0.06f, tip = hR.position + b * 1.3f;
        Handles.color = new Color(0.45f, 0.3f, 0.2f); Handles.DrawAAPolyLine(8f, g0, g1);
        Vector3 side = Vector3.Cross(b, hR.rotation * Vector3.up).normalized;
        Handles.color = new Color(0.6f, 0.6f, 0.65f); Handles.DrawAAPolyLine(7f, g1 - side * 0.12f, g1 + side * 0.12f);
        Handles.color = new Color(0.75f, 0.85f, 1f); Handles.DrawAAPolyLine(6f, g1, tip);
    }

    Quaternion headRest = Quaternion.identity;

    // ---------- 窓 ----------
    void OnGUI()
    {
        if (go == null) { if (GUILayout.Button("開く")) Init(); return; }
        poseName = EditorGUILayout.TextField("名前", poseName);
        string[] anims = ListAnims();
        EditorGUILayout.BeginHorizontal();
        baseIdx = EditorGUILayout.Popup("元", Mathf.Clamp(baseIdx, 0, Mathf.Max(0, anims.Length - 1)), anims.Select(Path.GetFileNameWithoutExtension).ToArray());
        if (GUILayout.Button("読み込む", GUILayout.Width(80)) && anims.Length > 0) { Undo.RecordObject(this, "読み込む"); LoadAnim(anims[baseIdx]); }
        EditorGUILayout.EndHorizontal();
        string[] poses = ListPoses();
        EditorGUILayout.BeginHorizontal();
        poseIdx = EditorGUILayout.Popup("姿勢", Mathf.Clamp(poseIdx, 0, Mathf.Max(0, poses.Length - 1)), poses.Select(Path.GetFileNameWithoutExtension).ToArray());
        if (GUILayout.Button("開く", GUILayout.Width(80)) && poses.Length > 0) { Undo.RecordObject(this, "開く"); LoadPose(poses[poseIdx]); }
        EditorGUILayout.EndHorizontal();
        EditorGUI.BeginChangeCheck();
        bool th = EditorGUILayout.Toggle("両手持ち", twoHand);
        float g = EditorGUILayout.Slider("握りの間", gap, 0.04f, 0.3f);
        if (EditorGUI.EndChangeCheck()) { Undo.RecordObject(this, "握り"); twoHand = th; gap = g; Solve(); }
        GUILayout.Space(6);
        for (int r = 0; r < 5; r++)
        {
            EditorGUILayout.BeginHorizontal();
            for (int k = 0; k < 3; k++)
            {
                int i = r * 3 + k;
                if (GUILayout.Toggle(sel == i, CName[i], "Button") && sel != i) { sel = i; SceneView.RepaintAll(); }
            }
            EditorGUILayout.EndHorizontal();
        }
        EditorGUILayout.BeginHorizontal();
        EditorGUI.BeginChangeCheck();
        showSpine = GUILayout.Toggle(showSpine, "背骨と首", "Button");
        showFingers = GUILayout.Toggle(showFingers, "指", "Button");
        if (EditorGUI.EndChangeCheck()) SceneView.RepaintAll();
        EditorGUILayout.EndHorizontal();
        if (showSpine)
        {
            EditorGUILayout.BeginHorizontal();
            for (int k = 0; k < FkSpine; k++)
                if (GUILayout.Toggle(sel == N + k, FkName(k), "Button") && sel != N + k) { sel = N + k; SceneView.RepaintAll(); }
            EditorGUILayout.EndHorizontal();
        }
        if (sel >= N) GUILayout.Label(FkName(sel - N));
        GUILayout.Space(6);
        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("立ち姿に戻す")) { Undo.RecordObject(this, "立ち姿"); Stand(); }
        if (GUILayout.Button("保存")) Save(false);
        GUI.enabled = proc == null;
        if (GUILayout.Button("保存してゲームで見る")) Save(true);
        GUI.enabled = true;
        EditorGUILayout.EndHorizontal();
        if (!string.IsNullOrEmpty(status)) GUILayout.Label(status);
    }

    static string[] ListAnims()
    {
        if (!Directory.Exists(AssetDir)) return new string[0];
        return Directory.GetFiles(AssetDir, "*.anim").Select(p => p.Replace('\\', '/')).OrderBy(p => p).ToArray();
    }

    static string[] ListPoses()
    {
        if (!Directory.Exists(PoseDir)) return new string[0];
        return Directory.GetFiles(PoseDir, "*.json").Select(p => p.Replace('\\', '/')).OrderBy(p => p).ToArray();
    }

    // ---------- 読み込み ----------
    public void LoadAnim(string path, float t = 0f)
    {
        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        if (clip == null) { status = "読めない: " + path; return; }
        var binds = new Dictionary<string, EditorCurveBinding>();
        foreach (var b in AnimationUtility.GetCurveBindings(clip)) binds[b.propertyName] = b;
        float Ev(string prop, float def) => binds.TryGetValue(prop, out var b) ? AnimationUtility.GetEditorCurve(clip, b).Evaluate(t) : def;
        var names = HumanTrait.MuscleName;
        var hp = new HumanPose();
        hph.GetHumanPose(ref hp);
        for (int i = 0; i < names.Length; i++) hp.muscles[i] = Ev(KeyPlayerMotions.CurveName(names[i]), 0f);
        var q = new Quaternion(Ev("RootQ.x", 0f), Ev("RootQ.y", 0f), Ev("RootQ.z", 0f), Ev("RootQ.w", 1f));
        hp.bodyRotation = q.w == 0f && q.x == 0f && q.y == 0f && q.z == 0f ? Quaternion.identity : q.normalized;
        hp.bodyPosition = new Vector3(0f, Ev("RootT.y", hp.bodyPosition.y), 0f);
        hph.SetHumanPose(ref hp);
        go.transform.position = Vector3.zero; go.transform.rotation = Quaternion.identity;
        Capture();
        Solve();
        status = "元: " + Path.GetFileNameWithoutExtension(path);
    }

    [Serializable] class PoseFile
    {
        public string name; public Vector3[] pos; public Quaternion[] rot; public bool twoHand; public float gap;
        public float[] muscles; public Vector3 bodyPosition; public Quaternion bodyRotation; public Quaternion[] fk;
    }

    void LoadPose(string path)
    {
        var f = JsonUtility.FromJson<PoseFile>(File.ReadAllText(path));
        if (f == null || f.pos == null || f.pos.Length != N) { status = "読めない: " + path; return; }
        pos = f.pos; rot = f.rot; twoHand = f.twoHand; gap = f.gap; poseName = f.name;
        fk = f.fk != null && f.fk.Length == FkBones.Length ? f.fk : Enumerable.Repeat(Quaternion.identity, FkBones.Length).ToArray();
        Solve();
        status = "開いた: " + f.name;
    }

    // ---------- 保存 ----------
    public bool Save(bool record)
    {
        string n = (poseName ?? "").Trim();
        if (!Regex.IsMatch(n, "^[a-z][a-z0-9]{0,15}$")) { status = "名前: 英小文字と数字"; return false; }
        Solve();
        HumanPose hp = lastPose;
        var names = HumanTrait.MuscleName;
        var ac = new AnimationClip { frameRate = 30f, name = "everheim_pm_" + n };
        for (int m = 0; m < names.Length; m++)
            AnimationUtility.SetEditorCurve(ac, EditorCurveBinding.FloatCurve("", typeof(Animator), KeyPlayerMotions.CurveName(names[m])),
                new AnimationCurve(new Keyframe(0f, hp.muscles[m]), new Keyframe(ClipLen, hp.muscles[m])));
        Vector3 bp = hp.bodyPosition; Quaternion bq = hp.bodyRotation;
        string[] rootNames = { "RootT.x", "RootT.y", "RootT.z", "RootQ.x", "RootQ.y", "RootQ.z", "RootQ.w" };
        float[] rootVals = { 0f, bp.y, 0f, bq.x, bq.y, bq.z, bq.w };
        for (int i = 0; i < 7; i++)
            AnimationUtility.SetEditorCurve(ac, EditorCurveBinding.FloatCurve("", typeof(Animator), rootNames[i]),
                new AnimationCurve(new Keyframe(0f, rootVals[i]), new Keyframe(ClipLen, rootVals[i])));
        var cs = AnimationUtility.GetAnimationClipSettings(ac);
        cs.loopTime = true; cs.keepOriginalOrientation = true; cs.keepOriginalPositionY = true; cs.keepOriginalPositionXZ = true;
        cs.loopBlendOrientation = true; cs.loopBlendPositionY = true;   // 体の向きと高さは姿勢に焼き込む（Valheim は根の回転を捨てる）
        AnimationUtility.SetAnimationClipSettings(ac, cs);
        string animPath = $"{AssetDir}/everheim_pm_{n}.anim";
        AssetDatabase.DeleteAsset(animPath);
        AssetDatabase.CreateAsset(ac, animPath);
        AssetDatabase.SaveAssets();
        string outDir = Path.Combine(Directory.GetCurrentDirectory(), "MotionOut", "Player");
        Directory.CreateDirectory(outDir);
        string bundle = $"everheim_pm_{n}.bundle";
        var mf = BuildPipeline.BuildAssetBundles(outDir, new[] { new AssetBundleBuild { assetBundleName = bundle, assetNames = new[] { animPath } } },
            BuildAssetBundleOptions.ChunkBasedCompression, BuildTarget.StandaloneWindows64);
        if (mf == null) { status = "bundle が作れない"; return false; }
        Directory.CreateDirectory(TestDest);
        File.Copy(Path.Combine(outDir, bundle), Path.Combine(TestDest, bundle), true);
        File.WriteAllText(Path.Combine(TestDest, n + ".pmotion"),
            $"# 姿勢の道具（PlayerPoseTool）で作った姿勢（{DateTime.Now:yyyy-MM-dd HH:mm}）\nname     = {n}\nbundle   = {bundle}\nclip     = everheim_pm_{n}\nfade     = 0.15\n",
            new UTF8Encoding(false));
        Directory.CreateDirectory(PoseDir);
        var pf = new PoseFile { name = n, pos = pos, rot = rot, twoHand = twoHand, gap = gap, muscles = hp.muscles, bodyPosition = bp, bodyRotation = bq, fk = fk };
        File.WriteAllText(Path.Combine(PoseDir, n + ".json"), JsonUtility.ToJson(pf, true), new UTF8Encoding(false));
        status = "保存: " + n;
        Debug.Log($"[PlayerPoseTool] saved {n}: {animPath} → {Path.Combine(TestDest, bundle)}");
        if (record) StartRecord(n);
        return true;
    }

    // ---------- ゲームで録る ----------
    void StartRecord(string n)
    {
        if (proc != null) return;
        procOut.Clear();
        string takes = $"Player:pmf_THSwordKrom~{n},Player:pms_THSwordKrom~{n}";
        string motions = $"{MainRepo}/dev/Everheim/PlayerMotions,{TestDest}";
        var psi = new ProcessStartInfo("python", $"tools/skill_rec.py --keep --only \"{takes}\" --motions \"{motions}\"")
        {
            WorkingDirectory = MainRepo, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
        try
        {
            proc = Process.Start(psi);
            proc.OutputDataReceived += (s, e) => { if (e.Data != null) lock (procOut) procOut.Add(e.Data); };
            proc.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (procOut) procOut.Add(e.Data); };
            proc.BeginOutputReadLine(); proc.BeginErrorReadLine();
            status = "録画中: " + n;
            EditorApplication.update += Poll;
        }
        catch (Exception e) { status = "録画を始められない"; Debug.LogError("[PlayerPoseTool] " + e); proc = null; }
    }

    void Poll()
    {
        if (proc == null) { EditorApplication.update -= Poll; return; }
        if (!proc.HasExited) return;
        EditorApplication.update -= Poll;
        string[] lines; lock (procOut) lines = procOut.ToArray();
        proc.Dispose(); proc = null;
        string seeLine = lines.LastOrDefault(l => l.Contains("見る:"));
        string video = null;
        if (seeLine != null)
        {
            int a = seeLine.IndexOf("見る:") + 3, b = seeLine.IndexOf("index.html");
            if (b > a) video = Path.Combine(seeLine.Substring(a, b - a).Trim(), "all.mp4");
        }
        if (video != null && File.Exists(video)) { status = "録画: " + Path.GetFileName(Path.GetDirectoryName(video)); EditorUtility.OpenWithDefaultApp(video); }
        else { status = "録画できない"; Debug.LogWarning("[PlayerPoseTool] skill_rec:\n" + string.Join("\n", lines.Skip(Math.Max(0, lines.Length - 30)))); }
        Repaint();
    }

    // ---------- Claude の試験（batchmode） ----------
    static string FootLine(PlayerPoseTool w, string tag)
    {
        var sb = new StringBuilder(tag + ":");
        foreach (var (n, f, t) in new[] { ("R", w.fR, w.toeR), ("L", w.fL, w.toeL) })
        {
            Vector3 d = t.position - f.position;
            float pitch = Mathf.Atan2(-d.y, new Vector2(d.x, d.z).magnitude) * Mathf.Rad2Deg;
            Vector3 hp = f.TransformPoint(n == "R" ? w.heelR : w.heelL);
            sb.Append($" {n} heelY={hp.y:0.000} ankleY={f.position.y:0.000} toeY={t.position.y:0.000} footLen={d.magnitude:0.000} pitchDown={pitch:0.0}deg");
        }
        return sb.ToString();
    }

    public static void FootProbe()
    {
        var log = new StringBuilder();
        var w = CreateInstance<PlayerPoseTool>();
        try
        {
            w.BuildRig(); w.EnsureHeel();
            log.AppendLine(FootLine(w, "rest"));
            w.Stand(); w.Solve(); log.AppendLine(FootLine(w, "stand"));
            var hp = new HumanPose(); var h = new HumanPoseHandler(w.go.GetComponent<Animator>().avatar, w.go.transform);
            h.GetHumanPose(ref hp); h.SetHumanPose(ref hp); log.AppendLine(FootLine(w, "stand->muscle"));
            string src = AssetDir + "/everheim_pm_cg7.anim";
            w.LoadAnim(src); w.twoHand = true; w.Solve(); log.AppendLine(FootLine(w, "cg7"));
            h.GetHumanPose(ref hp); h.SetHumanPose(ref hp); log.AppendLine(FootLine(w, "cg7->muscle"));
            for (int i = 0; i < hp.muscles.Length; i++) if (HumanTrait.MuscleName[i].Contains("Foot") || HumanTrait.MuscleName[i].Contains("Toes")) log.Append($"{HumanTrait.MuscleName[i]}={hp.muscles[i]:0.00} ");
            Debug.Log("[PlayerPoseTool] FOOTPROBE\n" + log);
        }
        catch (Exception e) { Debug.Log("[PlayerPoseTool] FOOTPROBE EXC " + e + "\n" + log); }
        finally { if (w.go != null) DestroyImmediate(w.go); DestroyImmediate(w); }
    }

    public static void SelfTest()
    {
        var log = new StringBuilder();
        var w = CreateInstance<PlayerPoseTool>();
        try
        {
            if (!w.BuildRig()) { Debug.Log("[PlayerPoseTool] SELFTEST NG rig"); return; }
            w.Stand();
            log.AppendLine($"stand: hips={w.hips.position} handR={w.hR.position} handL={w.hL.position} footR={w.fR.position} footL={w.fL.position} head={w.head.position}");
            string src = AssetDir + "/everheim_pm_cg7.anim";
            if (File.Exists(src)) w.LoadAnim(src);
            Vector3 hand0 = w.hR.position, foot0 = w.fR.position, footL0 = w.fL.position;
            w.twoHand = true; w.Solve();
            log.AppendLine($"cg7: hips={w.hips.position} handR={hand0} handL={w.hL.position} footR={foot0} footL={footL0} blade={w.Blade}");
            w.ApplyPos(C.Hips, new Vector3(0f, -0.10f, 0f));
            w.ApplyRot(C.Torso, Quaternion.AngleAxis(20f, Vector3.up) * w.rot[(int)C.Torso]);
            w.ApplyRot(C.HandR, Quaternion.AngleAxis(-30f, Vector3.right) * w.rot[(int)C.HandR]);
            w.Solve();
            int kc = 1; Vector3 tip0 = w.FkTip(kc); w.FkSetWorld(kc, Quaternion.AngleAxis(25f, Vector3.right) * w.fkT[kc].rotation); w.Solve();
            int kf = FkSpine + 15 + 3; Quaternion f0 = w.fkT[kf].localRotation; w.FkSetWorld(kf, Quaternion.AngleAxis(40f, w.fkT[kf].right) * w.fkT[kf].rotation); w.Solve();
            log.AppendLine($"fk: chest tip moved={(w.FkTip(kc) - tip0).magnitude:0.000} finger({FkName(kf)}) turned={Quaternion.Angle(f0, w.fkT[kf].localRotation):0.0}deg fk bones={w.fkT.Count(x => x != null)}/{FkBones.Length}");
            float footMove = (w.fR.position - foot0).magnitude, footLMove = (w.fL.position - footL0).magnitude;
            float handErr = (w.hR.position - w.pos[(int)C.HandR]).magnitude;
            log.AppendLine($"after: hipsY={w.hips.position.y:0.000} footMoveR={footMove:0.000} footMoveL={footLMove:0.000} handErr={handErr:0.000} handL-handR={(w.hL.position - w.hR.position).magnitude:0.000}");
            w.poseName = "pstest";
            bool ok = w.Save(false);
            log.AppendLine($"save={ok} status={w.status}");
            // 開き直して同じ姿勢になるか
            Vector3 before = w.hR.position;
            w.LoadPose(PoseDir + "/pstest.json");
            log.AppendLine($"reload handR diff={(w.hR.position - before).magnitude:0.0000}");
            Debug.Log("[PlayerPoseTool] SELFTEST\n" + log);
        }
        catch (Exception e) { Debug.Log("[PlayerPoseTool] SELFTEST EXC " + e + "\n" + log); }
        finally { if (w.go != null) DestroyImmediate(w.go); DestroyImmediate(w); }
    }
}
