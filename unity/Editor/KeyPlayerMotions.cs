// KeyPlayerMotions — プレイヤーの武器の動きを「剣の通り道」から手で付ける（2026-11-15）。
//   作者「私が理想の動画を見つけてくるから、その通りに作るっていうのは、あなたが座標をIKで手打ちするのとどちらが良い？」
//   → 見本の動画の要所（構え・溜め・当たり・振り抜き・戻り）を、右手の位置・刃の向き・腰の回り・沈みとして key_spec.json に書き、
//     KayKit の人型の人形で腕と脚を IK で合わせ、人型の筋肉の曲線（HumanPose）として .anim に焼いて bundle にする。
//   Unity.exe -quit -batchmode -nographics -projectPath <pipeline_copy> -executeMethod KeyPlayerMotions.Run -logFile <log>
//   Unity.exe ... -executeMethod KeyPlayerMotions.Calibrate   （blade_log.tsv と ls0 の動きから、手の中の刃の軸を割り出す）
//   入力: Assets/EverheimMotions/Player/key_spec.json・calib.json   出力: MotionOut/Player/<bundle>・key_result.json
//   座標: 体の向き +Z・右 +X・上 +Y、単位は人の背丈1.8m 換算（人形の腰の高さで掛け直す）。
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class KeyPlayerMotions
{
    internal const string Dir = "Assets/EverheimMotions/Player";
    private const string Body = Dir + "/Rig_Medium_CombatMelee.fbx";
    internal const float SlotExit = 0.7f;
    private const float Fps = 60f;
    private const float HumanHips = 0.98f;   // 背丈1.8m の人の腰の高さ

    [Serializable] public class Key
    {
        public float t;
        public float yaw;          // 腰の回り（度・右回り＋）
        public float chest;        // 胸の上乗せの回り（度）
        public float pitch;        // 胸の前傾（度）
        public float crouch;       // 腰の沈み（m）
        public float[] hand;       // 右手の位置
        public float[] blade;      // 刃の向き
        public float[] lhand;      // 左手の位置（spec.shield のときだけ。盾を持つ手。無ければ両手持ち）
        public float[] lfoot;      // 左足の、構えの位置からのずれ（m・y は持ち上げ）。無ければ構えの位置のまま（2026-11-21 跳び退き）
        public float[] rfoot;      // 右足の、同じ
    }
    [Serializable] public class Item { public string name; public float len; public bool loop; public Key[] keys; }   // loop＝構えのような繰り返す動き（長さを伸ばさない）
    [Serializable] public class Spec { public string bundle; public float[] stanceL; public float[] stanceR; public Item[] items; public bool shield; public float shieldFront; public float lgrip; public bool freeLeft; }   // shield＝左手は盾（2026-11-18 挑発）。shieldFront＝盾の正面を手の取り付け点の +X（1・既定）か −X（-1）

    /// <summary>読む spec のファイル名（環境変数 EVERHEIM_KEY_SPEC で差し替え・既定 key_spec.json）。両手剣の spec を上書きせずに別の動きを焼くため。</summary>
    internal static string SpecFile() { string e = Environment.GetEnvironmentVariable("EVERHEIM_KEY_SPEC"); return string.IsNullOrEmpty(e) ? "key_spec.json" : e; }
    [Serializable] public class Calib { public float[] axis; public float spread; public int n; }
    [Serializable] public class Res { public string name; public float len; public string note; }
    [Serializable] public class ResList { public string bundle; public string bundlePath; public List<Res> items = new List<Res>(); }

    private static Vector3 V(float[] a) => a == null || a.Length < 3 ? Vector3.zero : new Vector3(a[0], a[1], a[2]);

    // ── 人形 ──
    private class Rig
    {
        public GameObject go; public Animator an; public HumanPoseHandler hph; public float k, kArm, height; public Vector3 shoulder0;
        public Transform hips, spine, chest, head;
        public Transform[] armR, armL, legR, legL;   // 付け根・中・先
        public Transform fingerR;
        public Transform attachL;   // 左手の取り付け点（バニラの骨組みの LeftHand_Attach）
        public Vector3 hips0, footL0, footR0; public Quaternion hipsRot0, footLRot0, footRRot0;
        public float[] neutral;
    }

    // ── バニラの骨組み（ゲームの中から書き出した vanilla_rig.json。SkillRecorderRigDump.cs）──
    [Serializable] public class VBone { public string name; public string parent; public Vector3 pos; public Quaternion rot; public Vector3 scale; }
    [Serializable] public class VHuman { public string human; public string bone; }
    [Serializable] public class VRig
    {
        public string root; public VBone[] skeleton; public VBone[] tree; public VHuman[] human;
        public float armStretch, legStretch, upperArmTwist, lowerArmTwist, upperLegTwist, lowerLegTwist, feetSpacing; public bool hasTranslationDoF;
        public string weaponParent; public Vector3 weaponPos; public Quaternion weaponRot; public Vector3 weaponAxis;
    }
    public static VRig Vanilla;   // 読めたら、刃の軸は calib.json ではなくこれ（手に対する武器の回り × 武器の中の刃の向き）

    internal static GameObject BuildVanilla(StringBuilder log)
    {
        string p = Path.Combine(Directory.GetCurrentDirectory(), Dir, "vanilla_rig.json");
        if (!File.Exists(p)) return null;
        VRig v = JsonUtility.FromJson<VRig>(File.ReadAllText(p));
        var map = new Dictionary<string, Transform>();
        GameObject root = null;
        foreach (VBone b in v.tree)
        {
            var go = new GameObject(b.name);
            if (string.IsNullOrEmpty(b.parent)) root = go;
            if (!map.ContainsKey(b.name)) map[b.name] = go.transform;
        }
        foreach (VBone b in v.tree)
        {
            Transform t = map[b.name];
            if (!string.IsNullOrEmpty(b.parent) && map.TryGetValue(b.parent, out Transform pt) && t.parent == null) t.SetParent(pt, false);
            t.localPosition = b.pos; t.localRotation = b.rot; t.localScale = b.scale;
        }
        // 基準姿勢（Avatar の skeleton）へ
        foreach (VBone b in v.skeleton)
            if (map.TryGetValue(b.name, out Transform t) && t != root.transform) { t.localPosition = b.pos; t.localRotation = b.rot; t.localScale = b.scale; }
        root.transform.position = Vector3.zero; root.transform.rotation = Quaternion.identity;
        var hd = new HumanDescription
        {
            human = v.human.Select(h => new HumanBone { humanName = h.human, boneName = h.bone, limit = new HumanLimit { useDefaultValues = true } }).ToArray(),
            skeleton = v.skeleton.Select(b => new SkeletonBone { name = b.name, position = b.pos, rotation = b.rot, scale = b.scale }).ToArray(),
            armStretch = v.armStretch, legStretch = v.legStretch, upperArmTwist = v.upperArmTwist, lowerArmTwist = v.lowerArmTwist,
            upperLegTwist = v.upperLegTwist, lowerLegTwist = v.lowerLegTwist, feetSpacing = v.feetSpacing, hasTranslationDoF = v.hasTranslationDoF,
        };
        Avatar av = AvatarBuilder.BuildHumanAvatar(root, hd);
        log.AppendLine($"vanilla rig: tree={v.tree.Length} skeleton={v.skeleton.Length} human={v.human.Length} avatar valid={av.isValid} human={av.isHuman} weaponParent={v.weaponParent}");
        if (!av.isValid || !av.isHuman) { UnityEngine.Object.DestroyImmediate(root); return null; }
        var an = root.AddComponent<Animator>();
        an.avatar = av;
        Vanilla = v;
        return root;
    }

    private static Rig MakeRig(StringBuilder log = null)
    {
        var r = new Rig();
        r.go = BuildVanilla(log ?? new StringBuilder());
        if (r.go != null)
        {
            r.an = r.go.GetComponent<Animator>();
        }
        else
        {
        r.go = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(Body));
        r.go.transform.position = Vector3.zero; r.go.transform.rotation = Quaternion.identity;
        r.an = r.go.GetComponent<Animator>() ?? r.go.AddComponent<Animator>();
        r.an.avatar = AssetDatabase.LoadAllAssetsAtPath(Body).OfType<Avatar>().First();
        }
        r.hph = new HumanPoseHandler(r.an.avatar, r.go.transform);
        Transform B(HumanBodyBones b) => r.an.GetBoneTransform(b);
        r.hips = B(HumanBodyBones.Hips); r.spine = B(HumanBodyBones.Spine); r.chest = B(HumanBodyBones.Chest) ?? r.spine; r.head = B(HumanBodyBones.Head);
        r.armR = new[] { B(HumanBodyBones.RightUpperArm), B(HumanBodyBones.RightLowerArm), B(HumanBodyBones.RightHand) };
        r.armL = new[] { B(HumanBodyBones.LeftUpperArm), B(HumanBodyBones.LeftLowerArm), B(HumanBodyBones.LeftHand) };
        r.legR = new[] { B(HumanBodyBones.RightUpperLeg), B(HumanBodyBones.RightLowerLeg), B(HumanBodyBones.RightFoot) };
        r.legL = new[] { B(HumanBodyBones.LeftUpperLeg), B(HumanBodyBones.LeftLowerLeg), B(HumanBodyBones.LeftFoot) };
        r.fingerR = B(HumanBodyBones.RightMiddleProximal) ?? B(HumanBodyBones.RightIndexProximal);
        foreach (Transform t in r.go.GetComponentsInChildren<Transform>(true)) if (t.name == "LeftHand_Attach") { r.attachL = t; break; }
        // 筋肉を全部0（人型の中立）にした姿勢を基準にする
        var hp = new HumanPose();
        r.hph.GetHumanPose(ref hp);
        r.neutral = new float[hp.muscles.Length];
        hp.muscles = (float[])r.neutral.Clone();
        hp.bodyRotation = Quaternion.identity;
        r.hph.SetHumanPose(ref hp);
        r.hips0 = r.hips.position; r.hipsRot0 = r.hips.rotation;
        r.footL0 = r.legL[2].position; r.footR0 = r.legR[2].position; r.footLRot0 = r.legL[2].rotation; r.footRRot0 = r.legR[2].rotation;
        // 背丈の換算: 脚は足首から腰まで、腕は肩から手首まで（KayKit は頭が大きく腕が短いので、腕は腕の長さで掛け直す）
        float footY = Mathf.Min(r.footL0.y, r.footR0.y);
        r.k = (r.hips0.y - footY) / (HumanHips - 0.08f);
        r.kArm = ((r.armR[1].position - r.armR[0].position).magnitude + (r.armR[2].position - r.armR[1].position).magnitude) / 0.56f;
        r.shoulder0 = r.armR[0].position;
        r.height = (r.head != null ? r.head.position.y : r.hips0.y * 1.8f) - footY;
        return r;
    }

    private static void Neutral(Rig r)
    {
        var hp = new HumanPose();
        r.hph.GetHumanPose(ref hp);
        hp.muscles = (float[])r.neutral.Clone();
        hp.bodyRotation = Quaternion.identity;
        r.hph.SetHumanPose(ref hp);
        r.hips.position = r.hips0; r.hips.rotation = r.hipsRot0;
    }

    /// <summary>2本の骨の IK（付け根 a・中 b・先 c を、先が target に来るように。pole の側へ中を曲げる）。</summary>
    private static void TwoBone(Transform a, Transform b, Transform c, Vector3 target, Vector3 pole)
    {
        float la = (b.position - a.position).magnitude, lb = (c.position - b.position).magnitude;
        Vector3 at = target - a.position;
        float d = Mathf.Clamp(at.magnitude, Mathf.Abs(la - lb) + 1e-3f, la + lb - 1e-3f);
        Vector3 n = at.normalized;
        Vector3 p = pole - a.position;
        Vector3 m = (p - n * Vector3.Dot(p, n));
        if (m.sqrMagnitude < 1e-6f) m = Vector3.Cross(n, Vector3.right);
        m.Normalize();
        float cosA = Mathf.Clamp((la * la + d * d - lb * lb) / (2f * la * d), -1f, 1f);
        Vector3 elbow = a.position + n * (la * cosA) + m * (la * Mathf.Sqrt(1f - cosA * cosA));
        a.rotation = Quaternion.FromToRotation(b.position - a.position, elbow - a.position) * a.rotation;
        Vector3 tgt = a.position + n * d;
        b.rotation = Quaternion.FromToRotation(c.position - b.position, tgt - b.position) * b.rotation;
    }

    private static readonly Vector3 HumanShoulder = new Vector3(0.18f, 1.45f, 0f);
    /// <summary>人の背丈の座標の右手の位置 → 人形の座標（肩を起点に、腕の長さの比で掛け直す）。</summary>
    private static string Hm(Rig r, Vector3 w) { Vector3 q = HumanShoulder + (w - r.shoulder0) / r.kArm; return $"{q.x:0.00},{q.y:0.00},{q.z:0.00}"; }   // 世界の座標を spec の人の座標へ戻す
    private static Vector3 HandAt(Rig r, float[] h) => r.shoulder0 + (V(h) - HumanShoulder) * r.kArm;

    /// <summary>1つの姿勢を組む。返り値は人型の姿勢。</summary>
    private static HumanPose Pose(Rig r, Spec spec, Key k, Vector3 axisLocal)
    {
        Neutral(r);
        float s = r.k;
        Quaternion yaw = Quaternion.Euler(0f, k.yaw, 0f);
        // 腰: 回して沈める
        r.hips.position = r.hips0 + Vector3.down * (k.crouch * s);
        r.hips.rotation = yaw * r.hipsRot0;
        // 脚: 足は構えの位置に置いたまま（腰の回りに足はついてこない）
        Vector3 fl = r.footL0 + (V(spec.stanceL) + V(k.lfoot)) * s, fr = r.footR0 + (V(spec.stanceR) + V(k.rfoot)) * s;
        TwoBone(r.legL[0], r.legL[1], r.legL[2], fl, r.legL[1].position + yaw * Vector3.forward * s);
        TwoBone(r.legR[0], r.legR[1], r.legR[2], fr, r.legR[1].position + yaw * Vector3.forward * s);
        r.legL[2].rotation = r.footLRot0; r.legR[2].rotation = r.footRRot0;
        // 胸: 上乗せの回りと前傾（体の右の軸まわり）
        Vector3 right = yaw * Vector3.right;
        Quaternion up = Quaternion.AngleAxis(k.chest * 0.5f, Vector3.up) * Quaternion.AngleAxis(k.pitch * 0.5f, right);
        r.spine.rotation = up * r.spine.rotation;
        if (r.chest != r.spine) r.chest.rotation = up * r.chest.rotation;
        Quaternion body = Quaternion.Euler(0f, k.yaw + k.chest, 0f);
        // 右腕: 手を剣の握りの位置へ。肘は下・外・後ろへ
        Vector3 H = HandAt(r, k.hand);
        Vector3 Bd = V(k.blade).normalized;
        TwoBone(r.armR[0], r.armR[1], r.armR[2], H, r.armR[1].position + body * new Vector3(0.4f, -0.7f, -0.3f) * s);
        // 右手の向き: 手の中の刃の軸 axisLocal が Bd を向き、指の向きは前腕にできるだけ沿う
        Transform hand = r.armR[2];
        Vector3 fLocal = r.fingerR != null ? hand.InverseTransformPoint(r.fingerR.position).normalized : Vector3.right;
        Vector3 cL = axisLocal.normalized;
        Vector3 fore = (hand.position - r.armR[1].position).normalized;
        float ang = Vector3.Angle(cL, fLocal);
        Vector3 perp = (fore - Bd * Vector3.Dot(fore, Bd));
        if (perp.sqrMagnitude < 1e-6f) perp = Vector3.Cross(Bd, Vector3.up);
        perp.Normalize();
        Vector3 fWorld = Quaternion.AngleAxis(ang, Vector3.Cross(Bd, perp)) * Bd;   // Bd から ang だけ前腕の側へ傾けた向き
        Quaternion from = Quaternion.LookRotation(cL, Vector3.Cross(cL, fLocal));
        Quaternion to = Quaternion.LookRotation(Bd, Vector3.Cross(Bd, fWorld));
        hand.rotation = to * Quaternion.Inverse(from);
        if ((spec.shield || spec.freeLeft) && k.lhand != null && k.lhand.Length >= 3)   // freeLeft＝左手は空けて lhand へ（片手の杖の構え・2026-11-23）
        {
            // 左手: 盾を構える。手を lhand へ、肘は下・外へ。取り付け点の +Z（持ち物の縦）を上、正面（+X か −X）を体の前へ向ける
            Vector3 LS = r.armL[0].position + (V(k.lhand) - new Vector3(-HumanShoulder.x, HumanShoulder.y, HumanShoulder.z)) * r.kArm;
            TwoBone(r.armL[0], r.armL[1], r.armL[2], LS, r.armL[1].position + body * new Vector3(-0.6f, -0.6f, 0f) * s);
            Transform hl = r.armL[2];
            if (!spec.shield) hl.rotation = r.armL[1].rotation;
            else if (r.attachL != null)
            {
                Vector3 fwd = body * Vector3.forward * (spec.shieldFront < 0f ? -1f : 1f);
                Quaternion want = Quaternion.LookRotation(Vector3.up, Vector3.Cross(Vector3.up, fwd));   // z＝上・x＝前
                Quaternion attachInHand = Quaternion.Inverse(hl.rotation) * r.attachL.rotation;
                hl.rotation = want * Quaternion.Inverse(attachInHand);
            }
        }
        else
        {
        // 左手: 握りの下（柄頭の側）
        Vector3 L = H - Bd * ((spec.lgrip > 0f ? spec.lgrip : 0.11f) * r.kArm);   // lgrip＝両手の間（杖は広く握る・既定は剣の 0.11m）
        TwoBone(r.armL[0], r.armL[1], r.armL[2], L, r.armL[1].position + body * new Vector3(-0.4f, -0.7f, -0.3f) * s);
        r.armL[2].rotation = r.armL[1].rotation;
        }
        var hpOut = new HumanPose();
        r.hph.GetHumanPose(ref hpOut);
        return hpOut;
    }

    // ── 補間（Catmull-Rom） ──
    private static float CR(float p0, float p1, float p2, float p3, float u)
    {
        float u2 = u * u, u3 = u2 * u;
        return 0.5f * ((2f * p1) + (-p0 + p2) * u + (2f * p0 - 5f * p1 + 4f * p2 - p3) * u2 + (-p0 + 3f * p1 - 3f * p2 + p3) * u3);
    }
    private static Vector3 CR(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float u) => new Vector3(CR(a.x, b.x, c.x, d.x, u), CR(a.y, b.y, c.y, d.y, u), CR(a.z, b.z, c.z, d.z, u));

    private static Key At(Key[] ks, float t)
    {
        if (t <= ks[0].t) return ks[0];
        if (t >= ks[ks.Length - 1].t) return ks[ks.Length - 1];
        int i = 0;
        while (i < ks.Length - 2 && ks[i + 1].t < t) i++;
        Key k0 = ks[Mathf.Max(0, i - 1)], k1 = ks[i], k2 = ks[i + 1], k3 = ks[Mathf.Min(ks.Length - 1, i + 2)];
        float u = (t - k1.t) / Mathf.Max(1e-4f, k2.t - k1.t);
        var o = new Key { t = t };
        o.yaw = CR(k0.yaw, k1.yaw, k2.yaw, k3.yaw, u);
        o.chest = CR(k0.chest, k1.chest, k2.chest, k3.chest, u);
        o.pitch = CR(k0.pitch, k1.pitch, k2.pitch, k3.pitch, u);
        o.crouch = CR(k0.crouch, k1.crouch, k2.crouch, k3.crouch, u);
        Vector3 h = CR(V(k0.hand), V(k1.hand), V(k2.hand), V(k3.hand), u);
        Vector3 b = CR(V(k0.blade).normalized, V(k1.blade).normalized, V(k2.blade).normalized, V(k3.blade).normalized, u).normalized;
        o.hand = new[] { h.x, h.y, h.z }; o.blade = new[] { b.x, b.y, b.z };
        if (k1.lfoot != null || k2.lfoot != null)
        {
            Vector3 l = CR(V(k0.lfoot), V(k1.lfoot), V(k2.lfoot), V(k3.lfoot), u);
            o.lfoot = new[] { l.x, l.y, l.z };
        }
        if (k1.rfoot != null || k2.rfoot != null)
        {
            Vector3 rr = CR(V(k0.rfoot), V(k1.rfoot), V(k2.rfoot), V(k3.rfoot), u);
            o.rfoot = new[] { rr.x, rr.y, rr.z };
        }
        if (k1.lhand != null && k2.lhand != null)
        {
            Vector3 l = CR(V(k0.lhand ?? k1.lhand), V(k1.lhand), V(k2.lhand), V(k3.lhand ?? k2.lhand), u);
            o.lhand = new[] { l.x, l.y, l.z };
        }
        return o;
    }

    // HumanTrait の筋肉の名前 → クリップの曲線の名前（指だけ書き方が違う）
    internal static string CurveName(string muscle)
    {
        foreach (string side in new[] { "Left", "Right" })
            foreach (string f in new[] { "Thumb", "Index", "Middle", "Ring", "Little" })
            {
                string pre = side + " " + f + " ";
                if (muscle.StartsWith(pre)) return side + "Hand." + f + "." + muscle.Substring(pre.Length);   // "Left Thumb 1 Stretched" → "LeftHand.Thumb.1 Stretched"
            }
        return muscle;
    }

    internal static Vector3 LoadAxis(StringBuilder log)
    {
        if (Vanilla != null && Vanilla.weaponAxis.sqrMagnitude > 0.5f)
        {
            Vector3 a = (Vanilla.weaponRot * Vanilla.weaponAxis).normalized;
            log.AppendLine($"blade axis from vanilla rig (hand space) = {a}");
            return a;
        }
        string p = Path.Combine(Directory.GetCurrentDirectory(), Dir, "calib.json");
        if (File.Exists(p))
        {
            var c = JsonUtility.FromJson<Calib>(File.ReadAllText(p));
            log.AppendLine($"calib axis={V(c.axis)} spread={c.spread:0.0}deg n={c.n}");
            return V(c.axis);
        }
        log.AppendLine("calib.json が無いので刃の軸を手の +Z と仮定");
        return Vector3.forward;
    }

    public static void Run()
    {
        var log = new StringBuilder();
        var outList = new ResList();
        Rig r = null;
        try
        {
            string root = Directory.GetCurrentDirectory();
            var spec = JsonUtility.FromJson<Spec>(File.ReadAllText(Path.Combine(root, Dir, SpecFile())));
            outList.bundle = spec.bundle;
            r = MakeRig(log);
            Vector3 axis = LoadAxis(log);
            log.AppendLine($"rig k={r.k:0.000} kArm={r.kArm:0.000} height={r.height:0.000} hips0={r.hips0}");
            var names = HumanTrait.MuscleName;
            var made = new List<string>();
            // 曲線の名前が既製の人型クリップと合っているかを確かめる（合わない名前はゲームで効かない）
            var refClip = AssetDatabase.LoadAssetAtPath<AnimationClip>($"{Dir}/everheim_pm_ls0.anim");
            if (refClip != null)
            {
                var have = new HashSet<string>(AnimationUtility.GetCurveBindings(refClip).Select(x => x.propertyName));
                var miss = names.Select(CurveName).Where(x => !have.Contains(x)).ToList();
                log.AppendLine($"curve names: {names.Length - miss.Count}/{names.Length} match" + (miss.Count > 0 ? " missing=" + string.Join(",", miss.Take(8).ToArray()) : ""));
            }
            foreach (Item it in spec.items)
            {
                float total = it.loop ? it.len : it.len / SlotExit;
                int n = Mathf.CeilToInt(total * Fps) + 1;
                var curves = new AnimationCurve[names.Length + 7];
                for (int i = 0; i < curves.Length; i++) curves[i] = new AnimationCurve();
                for (int f = 0; f < n; f++)
                {
                    float t = Mathf.Min(total, f / Fps);
                    HumanPose hp = Pose(r, spec, At(it.keys, Mathf.Min(t, it.len)), axis);
                    for (int m = 0; m < names.Length; m++) curves[m].AddKey(t, hp.muscles[m]);
                    Vector3 bp = hp.bodyPosition; Quaternion bq = hp.bodyRotation;
                    curves[names.Length + 0].AddKey(t, 0f);
                    curves[names.Length + 1].AddKey(t, bp.y);
                    curves[names.Length + 2].AddKey(t, 0f);
                    curves[names.Length + 3].AddKey(t, bq.x); curves[names.Length + 4].AddKey(t, bq.y);
                    curves[names.Length + 5].AddKey(t, bq.z); curves[names.Length + 6].AddKey(t, bq.w);
                }
                var clip = new AnimationClip { frameRate = Fps, name = "everheim_pm_" + it.name };
                for (int m = 0; m < names.Length; m++)
                    AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), CurveName(names[m])), curves[m]);
                string[] rootNames = { "RootT.x", "RootT.y", "RootT.z", "RootQ.x", "RootQ.y", "RootQ.z", "RootQ.w" };
                for (int i = 0; i < 7; i++)
                    AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), rootNames[i]), curves[names.Length + i]);
                var st = AnimationUtility.GetAnimationClipSettings(clip);
                st.loopTime = it.loop; st.keepOriginalOrientation = true; st.keepOriginalPositionY = true; st.keepOriginalPositionXZ = true;
                // 体の向きと高さは姿勢に焼き込む（Bake Into Pose）。Valheim は抜き出した移動量のうち位置しか使わず（CharacterAnimEvent.OnAnimatorMove → AddRootMotion(deltaPosition)）、
                // 回転は捨て、上下は攻撃中の速度に混ぜる。焼き込まないと、振りの途中で体ごと向きを変える動きが正面向きのまま鳴る（2026-11-15 の往復で肩の線が48°ずれた）
                st.loopBlendOrientation = true; st.loopBlendPositionY = true;
                AnimationUtility.SetAnimationClipSettings(clip, st);
                string animPath = $"{Dir}/everheim_pm_{it.name}.anim";
                AssetDatabase.DeleteAsset(animPath);
                AssetDatabase.CreateAsset(clip, animPath);
                made.Add(animPath);
                outList.items.Add(new Res { name = it.name, len = total, note = $"human={clip.humanMotion}" });
                log.AppendLine($"OK {it.name}: {it.len:0.00}s → {total:0.00}s human={clip.humanMotion}");
            }
            AssetDatabase.SaveAssets();
            string outDir = Path.Combine(root, "MotionOut", "Player");
            Directory.CreateDirectory(outDir);
            var b = new AssetBundleBuild { assetBundleName = spec.bundle, assetNames = made.ToArray() };
            var mf = BuildPipeline.BuildAssetBundles(outDir, new[] { b }, BuildAssetBundleOptions.ChunkBasedCompression, BuildTarget.StandaloneWindows64);
            outList.bundlePath = mf == null ? "" : Path.Combine(outDir, spec.bundle);
            log.AppendLine(mf == null ? "NG bundle build failed" : $"bundle={outList.bundlePath} bytes={new FileInfo(outList.bundlePath).Length}");
            File.WriteAllText(Path.Combine(outDir, "key_result.json"), JsonUtility.ToJson(outList, true));
        }
        catch (Exception e) { log.AppendLine("EXC " + e); }
        finally { if (r != null && r.go != null) UnityEngine.Object.DestroyImmediate(r.go); }
        Debug.Log("[KeyPlayerMotions]\n" + log);
    }

    /// <summary>手付けの形を絵にする（ゲームを回す前の確かめ・-nographics を付けずに回す）。
    /// 各動きを0.1秒ごとに組み、人形・刃（灰の棒）・右手の狙い（赤い箱）を、斜め前と横から描いて MotionOut/Player/key_<name>.png に並べる。
    /// 合わせて、右手・両足が狙いからどれだけ外れたか（人の背丈換算の m）をログに出す。</summary>
    public static void Render()
    {
        var log = new StringBuilder();
        Rig r = null;
        var temp = new List<UnityEngine.Object>();
        try
        {
            string root = Directory.GetCurrentDirectory();
            var spec = JsonUtility.FromJson<Spec>(File.ReadAllText(Path.Combine(root, Dir, SpecFile())));
            r = MakeRig(log);
            Vector3 axis = LoadAxis(log);
            float s = r.k;
            var blade = GameObject.CreatePrimitive(PrimitiveType.Cube); temp.Add(blade);
            var mark = GameObject.CreatePrimitive(PrimitiveType.Cube); temp.Add(mark);
            mark.transform.localScale = Vector3.one * 0.05f * r.height;
            var red = new Material(Shader.Find("Unlit/Color")) { color = Color.red }; temp.Add(red);
            var gray = new Material(Shader.Find("Unlit/Color")) { color = new Color(0.15f, 0.15f, 0.2f) }; temp.Add(gray);
            mark.GetComponent<Renderer>().sharedMaterial = red; blade.GetComponent<Renderer>().sharedMaterial = gray;
            // 体の骨を棒で描く（バニラの骨組みは見た目の無い骨だけなので）
            var pairs = new List<KeyValuePair<Transform, Transform>>();
            void P(HumanBodyBones a, HumanBodyBones b) { var ta = r.an.GetBoneTransform(a); var tb = r.an.GetBoneTransform(b); if (ta != null && tb != null) pairs.Add(new KeyValuePair<Transform, Transform>(ta, tb)); }
            P(HumanBodyBones.Hips, HumanBodyBones.Spine); P(HumanBodyBones.Spine, HumanBodyBones.Chest); P(HumanBodyBones.Chest, HumanBodyBones.Neck); P(HumanBodyBones.Neck, HumanBodyBones.Head);
            P(HumanBodyBones.Chest, HumanBodyBones.RightUpperArm); P(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm); P(HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand);
            P(HumanBodyBones.Chest, HumanBodyBones.LeftUpperArm); P(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm); P(HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand);
            P(HumanBodyBones.Hips, HumanBodyBones.RightUpperLeg); P(HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg); P(HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot);
            P(HumanBodyBones.Hips, HumanBodyBones.LeftUpperLeg); P(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg); P(HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot);
            var skin = new Material(Shader.Find("Unlit/Color")) { color = new Color(0.75f, 0.55f, 0.4f) }; temp.Add(skin);
            var skinR = new Material(Shader.Find("Unlit/Color")) { color = new Color(0.2f, 0.45f, 0.85f) }; temp.Add(skinR);   // 右半身は青
            var sticks = new List<GameObject>();
            foreach (var pr in pairs)
            {
                var g = GameObject.CreatePrimitive(PrimitiveType.Cube); temp.Add(g);
                string nm = pr.Value.name.ToLowerInvariant();
                bool right = nm.Contains("right") || nm.Contains("_r") || nm.EndsWith(".r");
                g.GetComponent<Renderer>().sharedMaterial = right ? skinR : skin;
                sticks.Add(g);
            }
            GameObject disc = null;
            if (spec.shield)
            {
                disc = GameObject.CreatePrimitive(PrimitiveType.Cylinder); temp.Add(disc);
                var wood = new Material(Shader.Find("Unlit/Color")) { color = new Color(0.45f, 0.3f, 0.15f) }; temp.Add(wood);
                disc.GetComponent<Renderer>().sharedMaterial = wood;
                disc.transform.localScale = new Vector3(0.34f * r.height, 0.01f * r.height, 0.34f * r.height);
            }
            float shieldR = 0.17f * r.height;
            var headBall = GameObject.CreatePrimitive(PrimitiveType.Sphere); temp.Add(headBall);
            headBall.GetComponent<Renderer>().sharedMaterial = skin;
            headBall.transform.localScale = Vector3.one * 0.13f * r.height;
            var light = new GameObject("l").AddComponent<Light>(); temp.Add(light.gameObject);
            light.type = LightType.Directional; light.transform.rotation = Quaternion.Euler(40, 30, 0);
            var cam = new GameObject("c").AddComponent<Camera>(); temp.Add(cam.gameObject);
            cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = new Color(0.92f, 0.92f, 0.88f);
            cam.orthographic = true; cam.orthographicSize = 0.85f * r.height;
            const int W = 240, Hh = 260;
            var rt = new RenderTexture(W, Hh, 24); temp.Add(rt);
            cam.targetTexture = rt;
            Vector3 center = new Vector3(r.hips0.x, r.hips0.y + 0.15f * r.height, r.hips0.z);
            log.AppendLine($"k={r.k:0.000} kArm={r.kArm:0.000} height={r.height:0.000} hips0={r.hips0}");
            Vector3[] views = { new Vector3(0.6f, 0.25f, 1f), new Vector3(1f, 0.1f, 0f), new Vector3(-0.3f, 0.5f, -1f) };   // 斜め前・右横・後ろ上
            foreach (Item it in spec.items)
            {
                int cols = Mathf.CeilToInt(it.len / 0.1f) + 1;
                var sheet = new Texture2D(W * cols, Hh * views.Length, TextureFormat.RGB24, false); temp.Add(sheet);
                float worstH = 0f, worstF = 0f;
                for (int c = 0; c < cols; c++)
                {
                    float t = Mathf.Min(it.len, c * 0.1f);
                    Key k = At(it.keys, t);
                    Pose(r, spec, k, axis);
                    Vector3 H = HandAt(r, k.hand), Bd = V(k.blade).normalized;
                    worstH = Mathf.Max(worstH, (r.armR[2].position - H).magnitude / r.kArm);
                    worstF = Mathf.Max(worstF, (r.legL[2].position - (r.footL0 + V(spec.stanceL) * s)).magnitude / s, (r.legR[2].position - (r.footR0 + V(spec.stanceR) * s)).magnitude / s);
                    Vector3 realB = r.armR[2].TransformDirection(axis.normalized);
                    float len = 0.7f * r.height;
                    blade.transform.position = r.armR[2].position + realB * (len * 0.5f);
                    blade.transform.rotation = Quaternion.LookRotation(realB);
                    blade.transform.localScale = new Vector3(0.02f * r.height, 0.02f * r.height, len);
                    mark.transform.position = H;
                    if (disc != null)
                    {
                        Transform at = r.attachL != null ? r.attachL : r.armL[2];
                        Vector3 face = at.right * (spec.shieldFront < 0f ? -1f : 1f);
                        disc.transform.position = at.position;
                        disc.transform.rotation = Quaternion.FromToRotation(Vector3.up, face);
                        Vector3 top = at.position + at.forward * shieldR;   // 盾の上の縁
                        float best = 99f, bestU = 0f;
                        for (float u = 0.3f; u <= 1.001f; u += 0.05f)
                        {
                            float dd = (r.armR[2].position + realB * (len * u) - top).magnitude / r.height * 1.8f;
                            if (dd < best) { best = dd; bestU = u; }
                        }
                        log.AppendLine($"  {it.name} t={t:0.0} 刃と盾の縁 {best:0.00}m（刃の根元から {bestU:0.00}）盾の中心の高さ {(at.position.y - r.footL0.y) / r.height * 1.8f:0.00}m 正面の前向き {Vector3.Dot(face, Vector3.forward):0.00} 縁 {Hm(r, top)} 中心 {Hm(r, at.position)} 刃の0.7 {Hm(r, r.armR[2].position + realB * (len * 0.7f))} 手 {Hm(r, r.armR[2].position)} 刃の向き {realB.x:0.00},{realB.y:0.00},{realB.z:0.00}");
                    }
                    for (int i = 0; i < pairs.Count; i++)
                    {
                        Vector3 a0 = pairs[i].Key.position, b0 = pairs[i].Value.position;
                        Vector3 d = b0 - a0;
                        if (d.sqrMagnitude < 1e-6f) { sticks[i].SetActive(false); continue; }
                        sticks[i].SetActive(true);
                        sticks[i].transform.position = (a0 + b0) * 0.5f;
                        sticks[i].transform.rotation = Quaternion.LookRotation(d);
                        sticks[i].transform.localScale = new Vector3(0.045f * r.height, 0.045f * r.height, d.magnitude);
                    }
                    Transform hd = r.an.GetBoneTransform(HumanBodyBones.Head);
                    if (hd != null) headBall.transform.position = hd.position + Vector3.up * 0.06f * r.height;
                    for (int v = 0; v < views.Length; v++)
                    {
                        cam.transform.position = center + views[v].normalized * 3f * r.height;
                        cam.transform.LookAt(center);
                        cam.Render();
                        RenderTexture.active = rt;
                        var tex = new Texture2D(W, Hh, TextureFormat.RGB24, false);
                        tex.ReadPixels(new Rect(0, 0, W, Hh), 0, 0);
                        tex.Apply();
                        sheet.SetPixels(c * W, (views.Length - 1 - v) * Hh, W, Hh, tex.GetPixels());
                        UnityEngine.Object.DestroyImmediate(tex);
                    }
                }
                sheet.Apply();
                string png = Path.Combine(root, "MotionOut", "Player", $"key_{it.name}.png");
                File.WriteAllBytes(png, sheet.EncodeToPNG());
                log.AppendLine($"{it.name}: {png} 右手の外れ最大 {worstH:0.000}m・足の外れ最大 {worstF:0.000}m");
            }
        }
        catch (Exception e) { log.AppendLine("EXC " + e); }
        finally
        {
            RenderTexture.active = null;
            foreach (var o in temp) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            if (r != null && r.go != null) UnityEngine.Object.DestroyImmediate(r.go);
        }
        Debug.Log("[KeyPlayerMotions.Render]\n" + log);
    }

    /// <summary>ゲームの中で ls0 を振ったときの刃の向き（blade_log.tsv: nt dx dy dz）と、同じ時刻の人形の右手の回転から、
    /// 手の中の刃の軸（右手の骨の座標）を割り出して calib.json に書く。ばらつき（度）が小さければ、人型の写しで手の向きが保たれている。</summary>
    public static void Calibrate()
    {
        var log = new StringBuilder();
        GameObject go = null;
        try
        {
            string root = Directory.GetCurrentDirectory();
            string[] lines = File.ReadAllLines(Path.Combine(root, Dir, "blade_log.tsv"));
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>($"{Dir}/everheim_pm_ls0.anim");
            go = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(Body));
            go.transform.position = Vector3.zero; go.transform.rotation = Quaternion.identity;
            Animator an = go.GetComponent<Animator>() ?? go.AddComponent<Animator>();
            an.avatar = AssetDatabase.LoadAllAssetsAtPath(Body).OfType<Avatar>().First();
            Transform hand = an.GetBoneTransform(HumanBodyBones.RightHand);
            var locals = new List<Vector3>();
            AnimationMode.StartAnimationMode();
            foreach (string ln in lines)
            {
                string[] c = ln.Split('\t');
                if (c.Length < 4) continue;
                float nt = float.Parse(c[0], System.Globalization.CultureInfo.InvariantCulture);
                Vector3 d = new Vector3(float.Parse(c[1], System.Globalization.CultureInfo.InvariantCulture),
                                        float.Parse(c[2], System.Globalization.CultureInfo.InvariantCulture),
                                        float.Parse(c[3], System.Globalization.CultureInfo.InvariantCulture));
                AnimationMode.BeginSampling(); AnimationMode.SampleAnimationClip(go, clip, nt * clip.length); AnimationMode.EndSampling();
                locals.Add(hand.InverseTransformDirection(d).normalized);
            }
            AnimationMode.StopAnimationMode();
            Vector3 avg = Vector3.zero;
            foreach (var v in locals) avg += v;
            avg.Normalize();
            float spread = locals.Count == 0 ? 0f : locals.Average(v => Vector3.Angle(v, avg));
            var cal = new Calib { axis = new[] { avg.x, avg.y, avg.z }, spread = spread, n = locals.Count };
            File.WriteAllText(Path.Combine(root, Dir, "calib.json"), JsonUtility.ToJson(cal, true));
            log.AppendLine($"axis={avg} spread={spread:0.0}deg n={locals.Count}");
        }
        catch (Exception e) { log.AppendLine("EXC " + e); }
        finally { if (go != null) UnityEngine.Object.DestroyImmediate(go); }
        Debug.Log("[KeyPlayerMotions.Calibrate]\n" + log);
    }
}
