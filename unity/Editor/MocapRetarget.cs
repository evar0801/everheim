// MocapRetarget — 動画から読み取った人の体（MediaPipe の33点）を、Valheim のバニラの体へ移して .anim に焼く（2026-11-15）。
//   作者「作りたい・創造するモーションをほぼ完ぺきに再現できる環境を整える作業を完遂契約でお願いしたい。
//          ゴールは、DADの実践映像のモーションを完璧レベルでvalheim内に落とし込むことね。」
//   Unity.exe -quit -batchmode -nographics -projectPath <pipeline_copy> -executeMethod MocapRetarget.Run -logFile <log>
//   入力: Assets/EverheimMotions/Player/mocap_spec.json（tools/mocap/mocap_clean.py が書く clip の json を指す）
//   出力: MotionOut/Player/<bundle>・mocap_result.json（各コマで手・足が点からどれだけ外れたか）
//   座標: 体の向き +Z・右 +X・上 +Y・腰の真ん中が原点（m）。MediaPipe の world を mocap_clean.py が直してある。
//   骨の回し方: 骨ごとに「向き（主の軸）」と「ねじれ（従の軸）」の2本を点から作り、基準の姿勢（筋肉0）の同じ2本と合わせる。
//     肘・膝の曲がる向き（上腕・腿のねじれの基準）は、骨組みを筋肉で実際に曲げて測る（骨の向きの決め打ちをしない）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class MocapRetarget
{
    private const float Fps = 60f;

    [Serializable] public class Item
    {
        public string name;
        public string file;          // mocap_clean.py の出力（絶対パス）
        public bool loop;            // 構えのような繰り返す動き（長さを伸ばさない）
        public string grip = "none"; // "r_top"＝両手持ちで右手が上（刃は左手→右手の向き）・"l_top"・"none"
        public float gripGap = -1f;  // 両手の間（m・人の背丈1.8m換算）。0以下＝コマごとに測った両手首の間（0.06〜0.45m）
        public float speed = 1f;     // 再生の速さ（2＝倍速で焼く）
    }
    [Serializable] public class Spec { public string bundle; public Item[] items; }
    [Serializable] public class Clip { public float fps; public Frame[] frames; }
    [Serializable] public class Frame { public float[] j; public float[] blade; }   // j = 33×3、blade = 3（無ければ空）
    [Serializable] public class Res { public string name; public float len; public float handErr; public float footErr; public string note; }
    [Serializable] public class ResList { public string bundle; public string bundlePath; public List<Res> items = new List<Res>(); }

    // MediaPipe の点の番号
    const int NOSE = 0, LEAR = 7, REAR = 8, LSH = 11, RSH = 12, LEL = 13, REL = 14, LWR = 15, RWR = 16, LPI = 17, RPI = 18, LIN = 19, RIN = 20,
              LHIP = 23, RHIP = 24, LKN = 25, RKN = 26, LAN = 27, RAN = 28, LHE = 29, RHE = 30, LFI = 31, RFI = 32;

    class Bone { public Transform t; public Quaternion rest; public Vector3 p0, s0; public Vector3 lastS; public bool hasLast; }

    class R
    {
        public GameObject go; public Animator an; public HumanPoseHandler hph; public float[] neutral;
        public Transform hips; public Vector3 hips0; public Quaternion hipsRot0; public float ground, scale, armLen;
        public Bone Hips, Spine, Chest, UChest, Neck, Head, UAR, LAR, HR, UAL, LAL, HL, ULR, LLR, FR, ULL, LLL, FL;
        public Transform toesR, toesL, idxR, litR, idxL, litL, clavR, clavL;
        public Vector3 axisLocal;
    }

    static float[] BoneErr, BoneErrPre; static int BoneN; static bool CountBones;
    static readonly string[] BoneNames = { "胴", "右上腕", "右前腕", "左上腕", "左前腕", "右腿", "右脛", "左腿", "左脛", "肩の線", "腰の線" };
    static Vector3 J(Frame f, int i) => new Vector3(f.j[i * 3], f.j[i * 3 + 1], f.j[i * 3 + 2]);
    static Vector3 Mid(Vector3 a, Vector3 b) => (a + b) * 0.5f;
    static Vector3 Ortho(Vector3 s, Vector3 p) { p = p.normalized; return s - p * Vector3.Dot(s, p); }

    static Quaternion Basis(Vector3 p, Vector3 s)
    {
        p = p.normalized;
        Vector3 u = Ortho(s, p);
        if (u.sqrMagnitude < 1e-8f) u = Ortho(Vector3.up, p);
        if (u.sqrMagnitude < 1e-8f) u = Ortho(Vector3.forward, p);
        return Quaternion.LookRotation(p, u.normalized);
    }

    static void SetMuscles(R r, Dictionary<string, float> m)
    {
        var hp = new HumanPose();
        r.hph.GetHumanPose(ref hp);
        hp.muscles = (float[])r.neutral.Clone();
        var names = HumanTrait.MuscleName;
        if (m != null) for (int i = 0; i < names.Length; i++) if (m.TryGetValue(names[i], out float v)) hp.muscles[i] = v;
        hp.bodyRotation = Quaternion.identity;
        hp.bodyPosition = new Vector3(0f, hp.bodyPosition.y, 0f);
        r.hph.SetHumanPose(ref hp);
        r.go.transform.position = Vector3.zero; r.go.transform.rotation = Quaternion.identity;
    }

    static Bone MakeBone(R r, HumanBodyBones b) { var t = r.an.GetBoneTransform(b); return t == null ? null : new Bone { t = t }; }

    /// <summary>筋肉 name を ±1 にして、先の骨 tip が付け根 root から見てどちらへ動くか（大きく動いた方の、主の軸に直交する向き）。</summary>
    static Vector3 FlexDir(R r, string muscle, Transform root, Transform mid, Transform tip)
    {
        Vector3 best = Vector3.zero; float bestMag = 0f;
        foreach (float v in new[] { -1f, 1f })
        {
            SetMuscles(r, new Dictionary<string, float> { { muscle, v } });
            Vector3 d = Ortho(tip.position - mid.position, mid.position - root.position);
            if (d.magnitude > bestMag) { bestMag = d.magnitude; best = d.normalized; }
        }
        SetMuscles(r, null);
        // 基準の姿勢の主の軸に直交させ直す
        return Ortho(best, mid.position - root.position).normalized;
    }

    static R Make(StringBuilder log)
    {
        var r = new R();
        r.go = KeyPlayerMotions.BuildVanilla(log);
        if (r.go == null) throw new Exception("vanilla_rig.json から体を組めない");
        r.an = r.go.GetComponent<Animator>();
        r.hph = new HumanPoseHandler(r.an.avatar, r.go.transform);
        var hp0 = new HumanPose(); r.hph.GetHumanPose(ref hp0);
        r.neutral = new float[hp0.muscles.Length];
        r.axisLocal = KeyPlayerMotions.LoadAxis(log);
        Transform T(HumanBodyBones b) => r.an.GetBoneTransform(b);
        r.Hips = MakeBone(r, HumanBodyBones.Hips); r.Spine = MakeBone(r, HumanBodyBones.Spine);
        r.Chest = MakeBone(r, HumanBodyBones.Chest); r.UChest = MakeBone(r, HumanBodyBones.UpperChest);
        r.Neck = MakeBone(r, HumanBodyBones.Neck); r.Head = MakeBone(r, HumanBodyBones.Head);
        r.UAR = MakeBone(r, HumanBodyBones.RightUpperArm); r.LAR = MakeBone(r, HumanBodyBones.RightLowerArm); r.HR = MakeBone(r, HumanBodyBones.RightHand);
        r.UAL = MakeBone(r, HumanBodyBones.LeftUpperArm); r.LAL = MakeBone(r, HumanBodyBones.LeftLowerArm); r.HL = MakeBone(r, HumanBodyBones.LeftHand);
        r.ULR = MakeBone(r, HumanBodyBones.RightUpperLeg); r.LLR = MakeBone(r, HumanBodyBones.RightLowerLeg); r.FR = MakeBone(r, HumanBodyBones.RightFoot);
        r.ULL = MakeBone(r, HumanBodyBones.LeftUpperLeg); r.LLL = MakeBone(r, HumanBodyBones.LeftLowerLeg); r.FL = MakeBone(r, HumanBodyBones.LeftFoot);
        r.toesR = T(HumanBodyBones.RightToes); r.toesL = T(HumanBodyBones.LeftToes);
        r.idxR = T(HumanBodyBones.RightIndexProximal); r.litR = T(HumanBodyBones.RightLittleProximal) ?? T(HumanBodyBones.RightRingProximal);
        r.idxL = T(HumanBodyBones.LeftIndexProximal); r.litL = T(HumanBodyBones.LeftLittleProximal) ?? T(HumanBodyBones.LeftRingProximal);
        r.clavR = T(HumanBodyBones.RightShoulder); r.clavL = T(HumanBodyBones.LeftShoulder);

        // 曲がる向きを測ってから、基準の姿勢（筋肉0）に戻して残りを測る
        Vector3 flexAR = FlexDir(r, "Right Forearm Stretch", r.UAR.t, r.LAR.t, r.HR.t);
        Vector3 flexAL = FlexDir(r, "Left Forearm Stretch", r.UAL.t, r.LAL.t, r.HL.t);
        Vector3 flexLR = FlexDir(r, "Right Lower Leg Stretch", r.ULR.t, r.LLR.t, r.FR.t);
        Vector3 flexLL = FlexDir(r, "Left Lower Leg Stretch", r.ULL.t, r.LLL.t, r.FL.t);
        SetMuscles(r, null);
        r.hips = r.Hips.t; r.hips0 = r.hips.position; r.hipsRot0 = r.hips.rotation;
        foreach (Bone b in new[] { r.Hips, r.Spine, r.Chest, r.UChest, r.Neck, r.Head, r.UAR, r.LAR, r.HR, r.UAL, r.LAL, r.HL, r.ULR, r.LLR, r.FR, r.ULL, r.LLL, r.FL })
            if (b != null) b.rest = b.t.rotation;

        Vector3 shMid = Mid(r.UAL.t.position, r.UAR.t.position);
        Vector3 up0 = shMid - r.hips0;
        Vector3 latHip0 = r.ULR.t.position - r.ULL.t.position, latSh0 = r.UAR.t.position - r.UAL.t.position;
        r.Hips.p0 = latHip0; r.Hips.s0 = up0;   // 腰は腰の線を主にする（上向きは背骨の骨が合わせる）
        foreach (Bone b in new[] { r.Spine, r.Chest, r.UChest }) if (b != null) { b.p0 = up0; b.s0 = latSh0; }
        if (r.Head != null) { r.Head.p0 = r.Head.t.position - shMid; r.Head.s0 = latSh0; }
        if (r.Neck != null) { r.Neck.p0 = r.Head != null ? r.Head.t.position - shMid : up0; r.Neck.s0 = latSh0; }
        void Arm(Bone ua, Bone la, Bone h, Transform idx, Transform lit, Vector3 flex)
        {
            ua.p0 = la.t.position - ua.t.position; ua.s0 = flex;
            la.p0 = h.t.position - la.t.position;
            Vector3 hl = (idx != null && lit != null) ? idx.position - lit.position : Vector3.forward;
            la.s0 = Ortho(hl, la.p0);
            h.p0 = (idx != null && lit != null) ? Mid(idx.position, lit.position) - h.t.position : la.p0;
            h.s0 = hl;
        }
        Arm(r.UAR, r.LAR, r.HR, r.idxR, r.litR, flexAR);
        Arm(r.UAL, r.LAL, r.HL, r.idxL, r.litL, flexAL);
        void Leg(Bone ul, Bone ll, Bone f, Transform toes, Vector3 flex)
        {
            ul.p0 = ll.t.position - ul.t.position; ul.s0 = flex;
            ll.p0 = f.t.position - ll.t.position;
            Vector3 fwd = toes != null ? toes.position - f.t.position : Vector3.forward;
            ll.s0 = Ortho(fwd, ll.p0);
            f.p0 = fwd; f.s0 = ll.t.position - f.t.position;
        }
        Leg(r.ULR, r.LLR, r.FR, r.toesR, flexLR);
        Leg(r.ULL, r.LLL, r.FL, r.toesL, flexLL);
        r.ground = Mathf.Min(Low(r, r.FR.t, r.toesR), Low(r, r.FL.t, r.toesL));
        r.armLen = (r.LAR.t.position - r.UAR.t.position).magnitude + (r.HR.t.position - r.LAR.t.position).magnitude;
        r.scale = r.armLen / 0.56f;
        log.AppendLine($"rig: hips0={r.hips0} ground={r.ground:0.000} armLen={r.armLen:0.000} scale={r.scale:0.000} toes={(r.toesR != null)} fingers={(r.idxR != null && r.litR != null)} clav={(r.clavR != null && r.clavL != null)}");
        log.AppendLine($"flex: armR={flexAR} armL={flexAL} legR={flexLR} legL={flexLL}");
        return r;
    }

    static float Low(R r, Transform foot, Transform toes) => Mathf.Min(foot.position.y, toes != null ? toes.position.y : foot.position.y);

    static void Align(Bone b, Vector3 p, Vector3 s)
    {
        if (b == null) return;
        if (Ortho(s, p).magnitude < 0.25f * s.magnitude || s.sqrMagnitude < 1e-8f)
        {
            if (b.hasLast) s = b.lastS;   // 腕・脚が伸び切っていて、ねじれが決まらない → 前のコマのねじれを使う
        }
        else { b.lastS = s; b.hasLast = true; }
        b.t.rotation = Basis(p, s) * Quaternion.Inverse(Basis(b.p0, b.s0)) * b.rest;
    }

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

    /// <summary>1コマの姿勢を組む。handErr / footErr は、点の手首・足首の位置（腰から・体の大きさで掛け直し）との差（m）。</summary>
    static HumanPose Pose(R r, Item it, Frame f, out float handErr, out float footErr)
    {
        SetMuscles(r, null);
        r.hips.position = r.hips0; r.hips.rotation = r.hipsRot0;
        Vector3 lh = J(f, LHIP), rh = J(f, RHIP), ls = J(f, LSH), rs = J(f, RSH);
        Vector3 hipMid = Mid(lh, rh), shMid = Mid(ls, rs);
        Vector3 up = shMid - hipMid, latHip = rh - lh, latSh = rs - ls;
        Align(r.Hips, latHip, up);
        Align(r.Spine, up, Vector3.Slerp(latHip, latSh, 0.4f));
        Align(r.Chest, up, Vector3.Slerp(latHip, latSh, 0.75f));
        Align(r.UChest, up, latSh);
        // 鎖骨: 測った肩の点（肩の中点から・骨組みの肩幅に掛け直し）へ上腕の付け根を寄せる。
        //   胸は「背骨の上向き」に直交した肩の線にしか合わせられないので、片方の肩が上がる・腕を振り上げて肩がすくむ、はここで拾う。鎖骨の動く範囲は狭いので 25° まで
        if (r.clavR != null && r.clavL != null && (rs - ls).sqrMagnitude > 1e-6f)
        {
            Vector3 rigMid = Mid(r.UAL.t.position, r.UAR.t.position);
            float k = (r.UAR.t.position - r.UAL.t.position).magnitude / (rs - ls).magnitude;
            foreach (var (clav, ua, S) in new[] { (r.clavR, r.UAR.t, RSH), (r.clavL, r.UAL.t, LSH) })
            {
                Vector3 target = rigMid + (J(f, S) - shMid) * k;
                Quaternion q = Quaternion.FromToRotation(ua.position - clav.position, target - clav.position);
                q.ToAngleAxis(out float ang, out Vector3 ax);
                if (ang > 180f) ang -= 360f;
                if (Mathf.Abs(ang) > 25f) q = Quaternion.AngleAxis(Mathf.Sign(ang) * 25f, ax);
                clav.rotation = q * clav.rotation;
            }
        }
        Vector3 headP = Mid(J(f, LEAR), J(f, REAR)) - shMid, headS = J(f, REAR) - J(f, LEAR);
        Align(r.Neck, Vector3.Slerp(up, headP, 0.5f), Vector3.Slerp(latSh, headS, 0.5f));
        Align(r.Head, headP, headS);
        void Arm(Bone ua, Bone la, Bone h, int S, int E, int W, int P, int I)
        {
            Vector3 sh = J(f, S), el = J(f, E), wr = J(f, W), pi = J(f, P), ix = J(f, I);
            Align(ua, el - sh, Ortho(wr - el, el - sh));
            Align(la, wr - el, Ortho(ix - pi, wr - el));
            Align(h, Mid(ix, pi) - wr, ix - pi);
        }
        Arm(r.UAR, r.LAR, r.HR, RSH, REL, RWR, RPI, RIN);
        Arm(r.UAL, r.LAL, r.HL, LSH, LEL, LWR, LPI, LIN);
        void Leg(Bone ul, Bone ll, Bone ft, int H, int K, int A, int HE, int FI)
        {
            Vector3 hp = J(f, H), kn = J(f, K), an = J(f, A), he = J(f, HE), fi = J(f, FI);
            Align(ul, kn - hp, Ortho(an - kn, kn - hp));
            Align(ll, an - kn, Ortho(fi - he, an - kn));
            Align(ft, fi - an, kn - an);
        }
        Leg(r.ULR, r.LLR, r.FR, RHIP, RKN, RAN, RHE, RFI);
        Leg(r.ULL, r.LLL, r.FL, LHIP, LKN, LAN, LHE, LFI);

        // 両手持ち: 腕は測った骨の向きどおりに置いたまま、その両手を結ぶ線を柄の向きにして、右手（武器を持つ手）の軸を合わせる。
        //   骨組みの腕の長さはお手本と違うので、左手を「右手から柄の間隔ぶん下」へ引き寄せると左腕の向きが崩れる（往復で左上腕が 49° ずれた）。
        //   gripGap > 0 を指定したときだけ、前の作り方（刃の推定の向き＋左手を引き寄せる）
        if (it.grip == "r_top" || it.grip == "l_top")
        {
            bool rTop = it.grip == "r_top";
            Transform top = rTop ? r.HR.t : r.HL.t, low = rTop ? r.HL.t : r.HR.t;
            Vector3 b = top.position - low.position;
            bool line = it.gripGap <= 0f && b.magnitude > 0.04f * r.scale;
            if (!line)
            {
                b = (f.blade != null && f.blade.Length == 3) ? new Vector3(f.blade[0], f.blade[1], f.blade[2]) : Vector3.zero;
                if (b.sqrMagnitude < 1e-6f) b = rTop ? J(f, RWR) - J(f, LWR) : J(f, LWR) - J(f, RWR);
            }
            b.Normalize();
            r.HR.t.rotation = Quaternion.FromToRotation(r.HR.t.rotation * r.axisLocal, b) * r.HR.t.rotation;
            // 刃の軸まわりのひねり: 骨組みの指の向きを、測った指の向き（手首→人差し指と小指の中点）へ合わせる
            if (r.idxR != null && r.litR != null)
            {
                Vector3 a1 = Ortho(Mid(r.idxR.position, r.litR.position) - r.HR.t.position, b);
                Vector3 a2 = Ortho(Mid(J(f, RIN), J(f, RPI)) - J(f, RWR), b);
                if (a1.sqrMagnitude > 1e-6f && a2.sqrMagnitude > 1e-6f)
                    r.HR.t.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(a1, a2, b), b) * r.HR.t.rotation;
            }
            if (!line && rTop)
            {
                float gap = it.gripGap > 0f ? it.gripGap : 0.11f;
                TwoBone(r.UAL.t, r.LAL.t, r.HL.t, r.HR.t.position - b * (gap * r.scale), r.LAL.t.position);
            }
            if (r.idxL != null && r.litL != null)   // 左手は柄を握る向きに（人差し指→刃の側）
                r.HL.t.rotation = Quaternion.FromToRotation(r.idxL.position - r.litL.position, b) * r.HL.t.rotation;
        }

        // 足を床へ: 一番低い足（かかと・つま先）が基準の姿勢の床に来るように腰を上下させる
        float lowY = Mathf.Min(Low(r, r.FR.t, r.toesR), Low(r, r.FL.t, r.toesL));
        r.hips.position += Vector3.up * (r.ground - lowY);

        // 点との差（体の大きさで掛け直して、腰から測る）
        Vector3 W(int i) => r.hips.position + (J(f, i) - hipMid) * r.scale;
        handErr = ((r.HR.t.position - W(RWR)).magnitude + (r.HL.t.position - W(LWR)).magnitude) * 0.5f / r.scale;
        footErr = ((r.FR.t.position - W(RAN)).magnitude + (r.FL.t.position - W(LAN)).magnitude) * 0.5f / r.scale;

        // 骨の向きの差（度）: 骨組みの骨と、点から作った同じ骨（mocap_compare.py の並び）。
        //   pre＝骨を回した直後、post＝人型の筋肉の値に直して組み直した後（ゲームで鳴るのはこちら。関節の動く範囲で丸められる）
        void Measure(float[] acc)
        {
            Vector3 rHip = Mid(r.ULL.t.position, r.ULR.t.position), rSh = Mid(r.UAL.t.position, r.UAR.t.position);
            var pairs = new (Vector3, Vector3)[]
            {
                (rSh - rHip, shMid - hipMid),
                (r.LAR.t.position - r.UAR.t.position, J(f, REL) - J(f, RSH)), (r.HR.t.position - r.LAR.t.position, J(f, RWR) - J(f, REL)),
                (r.LAL.t.position - r.UAL.t.position, J(f, LEL) - J(f, LSH)), (r.HL.t.position - r.LAL.t.position, J(f, LWR) - J(f, LEL)),
                (r.LLR.t.position - r.ULR.t.position, J(f, RKN) - J(f, RHIP)), (r.FR.t.position - r.LLR.t.position, J(f, RAN) - J(f, RKN)),
                (r.LLL.t.position - r.ULL.t.position, J(f, LKN) - J(f, LHIP)), (r.FL.t.position - r.LLL.t.position, J(f, LAN) - J(f, LKN)),
                (r.UAR.t.position - r.UAL.t.position, rs - ls), (r.ULR.t.position - r.ULL.t.position, rh - lh),
            };
            for (int i = 0; i < pairs.Length; i++) acc[i] += Vector3.Angle(pairs[i].Item1, pairs[i].Item2);
        }
        bool count = CountBones && BoneErr != null;
        if (count) Measure(BoneErrPre);
        var hpOut = new HumanPose();
        r.hph.GetHumanPose(ref hpOut);
        if (count)
        {
            var hpBack = hpOut;
            r.hph.SetHumanPose(ref hpBack);
            Measure(BoneErr);
            BoneN++;
        }
        return hpOut;
    }

    static Frame Lerp(Frame a, Frame b, float u)
    {
        var o = new Frame { j = new float[a.j.Length] };
        for (int i = 0; i < a.j.Length; i++) o.j[i] = Mathf.Lerp(a.j[i], b.j[i], u);
        if (a.blade != null && a.blade.Length == 3 && b.blade != null && b.blade.Length == 3)
        {
            Vector3 v = Vector3.Slerp(new Vector3(a.blade[0], a.blade[1], a.blade[2]), new Vector3(b.blade[0], b.blade[1], b.blade[2]), u);
            o.blade = new[] { v.x, v.y, v.z };
        }
        return o;
    }

    public static void Run()
    {
        var log = new StringBuilder();
        var outList = new ResList();
        R r = null;
        try
        {
            string root = Directory.GetCurrentDirectory();
            string dir = KeyPlayerMotions.Dir;
            var spec = JsonUtility.FromJson<Spec>(File.ReadAllText(Path.Combine(root, dir, "mocap_spec.json")));
            outList.bundle = spec.bundle;
            r = Make(log);
            var names = HumanTrait.MuscleName;
            var made = new List<string>();
            foreach (Item it in spec.items)
            {
                var clip = JsonUtility.FromJson<Clip>(File.ReadAllText(it.file));
                if (clip.frames == null || clip.frames.Length < 2) { log.AppendLine($"NG {it.name}: コマが無い"); continue; }
                float srcLen = (clip.frames.Length - 1) / clip.fps;
                float len = srcLen / Mathf.Max(0.05f, it.speed);
                float total = it.loop ? len : len / KeyPlayerMotions.SlotExit;
                int n = Mathf.CeilToInt(total * Fps) + 1;
                var curves = new AnimationCurve[names.Length + 7];
                for (int i = 0; i < curves.Length; i++) curves[i] = new AnimationCurve();
                foreach (Bone b in new[] { r.UAR, r.LAR, r.HR, r.UAL, r.LAL, r.HL, r.ULR, r.LLR, r.FR, r.ULL, r.LLL, r.FL }) b.hasLast = false;
                float he = 0f, fe = 0f, heMax = 0f; int cnt = 0;
                BoneErr = new float[BoneNames.Length]; BoneErrPre = new float[BoneNames.Length]; BoneN = 0;
                for (int k = 0; k < n; k++)
                {
                    float t = Mathf.Min(total, k / Fps);
                    float st = Mathf.Min(t, len) * it.speed * clip.fps;   // 元の動画のコマ番号（小数）
                    int i0 = Mathf.Clamp(Mathf.FloorToInt(st), 0, clip.frames.Length - 1), i1 = Mathf.Min(i0 + 1, clip.frames.Length - 1);
                    Frame fr = Lerp(clip.frames[i0], clip.frames[i1], st - i0);
                    CountBones = t <= len;   // 伸ばした後半（最後の姿勢のまま）は数えない
                    HumanPose hp = Pose(r, it, fr, out float h, out float ft);
                    if (t <= len) { he += h; fe += ft; heMax = Mathf.Max(heMax, h); cnt++; }
                    for (int m = 0; m < names.Length; m++) curves[m].AddKey(t, hp.muscles[m]);
                    Vector3 bp = hp.bodyPosition; Quaternion bq = hp.bodyRotation;
                    curves[names.Length + 0].AddKey(t, 0f);
                    curves[names.Length + 1].AddKey(t, bp.y);
                    curves[names.Length + 2].AddKey(t, 0f);
                    curves[names.Length + 3].AddKey(t, bq.x); curves[names.Length + 4].AddKey(t, bq.y);
                    curves[names.Length + 5].AddKey(t, bq.z); curves[names.Length + 6].AddKey(t, bq.w);
                }
                var errs = new StringBuilder();
                float allErr = 0f;
                if (BoneN > 0)
                    for (int i = 0; i < BoneNames.Length; i++) { errs.Append($" {BoneNames[i]}={BoneErr[i] / BoneN:0.0}"); allErr += BoneErr[i] / BoneN / BoneNames.Length; }
                errs.Append($" 平均={allErr:0.0}");
                if (BoneN > 0) errs.Append($"（骨を回した直後の平均={BoneErrPre.Sum() / BoneN / BoneNames.Length:0.0}）");
                log.AppendLine($"BONES {it.name}: 骨の向きの差（度・点と骨組み）{errs}");
                var ac = new AnimationClip { frameRate = Fps, name = "everheim_pm_" + it.name };
                for (int m = 0; m < names.Length; m++)
                    AnimationUtility.SetEditorCurve(ac, EditorCurveBinding.FloatCurve("", typeof(Animator), KeyPlayerMotions.CurveName(names[m])), curves[m]);
                string[] rootNames = { "RootT.x", "RootT.y", "RootT.z", "RootQ.x", "RootQ.y", "RootQ.z", "RootQ.w" };
                for (int i = 0; i < 7; i++)
                    AnimationUtility.SetEditorCurve(ac, EditorCurveBinding.FloatCurve("", typeof(Animator), rootNames[i]), curves[names.Length + i]);
                var cs = AnimationUtility.GetAnimationClipSettings(ac);
                cs.loopTime = it.loop; cs.keepOriginalOrientation = true; cs.keepOriginalPositionY = true; cs.keepOriginalPositionXZ = true;
                // 体の向きと高さは姿勢に焼き込む（Bake Into Pose）。Valheim は抜き出した移動量のうち位置しか使わず（CharacterAnimEvent.OnAnimatorMove → AddRootMotion(deltaPosition)）、
                // 回転は捨て、上下は攻撃中の速度に混ぜる。焼き込まないと、振りの途中で体ごと向きを変える動きが正面向きのまま鳴る（2026-11-15 の往復で肩の線が48°ずれた）
                cs.loopBlendOrientation = true; cs.loopBlendPositionY = true;
                AnimationUtility.SetAnimationClipSettings(ac, cs);
                string animPath = $"{dir}/everheim_pm_{it.name}.anim";
                AssetDatabase.DeleteAsset(animPath);
                AssetDatabase.CreateAsset(ac, animPath);
                made.Add(animPath);
                var res = new Res { name = it.name, len = total, handErr = cnt > 0 ? he / cnt : 0, footErr = cnt > 0 ? fe / cnt : 0, note = $"human={ac.humanMotion} handMax={heMax:0.000}" };
                outList.items.Add(res);
                log.AppendLine($"OK {it.name}: src={srcLen:0.00}s speed={it.speed} → {total:0.00}s handErr={res.handErr:0.000}m footErr={res.footErr:0.000}m {res.note}");
            }
            AssetDatabase.SaveAssets();
            string outDir = Path.Combine(root, "MotionOut", "Player");
            Directory.CreateDirectory(outDir);
            var bb = new AssetBundleBuild { assetBundleName = spec.bundle, assetNames = made.ToArray() };
            var mf = BuildPipeline.BuildAssetBundles(outDir, new[] { bb }, BuildAssetBundleOptions.ChunkBasedCompression, BuildTarget.StandaloneWindows64);
            outList.bundlePath = mf == null ? "" : Path.Combine(outDir, spec.bundle);
            log.AppendLine(mf == null ? "NG bundle build failed" : $"bundle={outList.bundlePath} bytes={new FileInfo(outList.bundlePath).Length}");
            File.WriteAllText(Path.Combine(outDir, "mocap_result.json"), JsonUtility.ToJson(outList, true));
        }
        catch (Exception e) { log.AppendLine("EXC " + e); }
        finally { if (r != null && r.go != null) UnityEngine.Object.DestroyImmediate(r.go); }
        Debug.Log("[MocapRetarget]\n" + log);
    }
}
