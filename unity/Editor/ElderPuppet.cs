// ElderPuppet.cs — 🔴 **長老の体格をした人形をシーンに出す**（[V-096]）。
//
// なぜ要るか:
//   長老は Humanoid（isHuman=True / gd_kingAvatar / 骨51本のうち49本が人型に対応）。
//   Humanoid のアニメーションは「筋肉空間」を通るので、**体格は再生側が合わせる**。
//   ⇒ どんなリグで作っても長老は動く。**変わるのは「作っている間に自分が何を見るか」だけ。**
//
//   人間の体型のリグで作ると、長老の体格でどう見えるかが分からない。
//   だから**長老と同じ骨の長さの人形**を出して、それを動かす。
//
// 🔴 ゲームのメッシュもテクスチャも使っていない。
//   使うのは Everheim が実機から書き出した**骨の名前・親子関係・初期姿勢だけ**
//   （`Assets/EverheimRigs/gd_king_rig.json`）。見た目は箱で代用する。
//   ⇒ 配布物には何も入らない。
//
// 🔴 [V-096追記] **寝ていた件。**
//   最初の書き出しは「骨」だけを拾っていて、その親の `Visual/Armature` が入っていなかった。
//   あの節に Blender 由来の Z-up → Y-up の回転（約93度）と大きさが載っているので、
//   無回転で繋ぐと**背骨が水平**になる＝仰向けに寝る。実際に寝た。
//   - 書き出し側（`62_RigDump`）を直して `nodes` を吐くようにした。**次の書き出しからは実測値で立つ。**
//   - 古い書き出し（`nodes` が無い）のときは、**骨の並びから体の軸を割り出して立て直す**（`Stand`）。
//     上＝腰→頭、右＝右上腕−左上腕、前＝その外積。
//     向きの裏取り: 膝は前へ、肘は後ろへ張り出す。実測で両方とも同じ「前」を指した。
//
// 使い方:
//   メニュー  Everheim ▸ 長老の人形を出す

using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

public static class ElderPuppet
{
    private const string RigPath  = "Assets/EverheimRigs/gd_king_rig.json";
    private const string OutFolder = "Assets/EverheimRigs";
    public  const string RootName = "ElderPuppet";

    /// <summary>
    /// 🔴 `nodes` を持たない古い書き出しのときに、人形を何単位の背丈で立てるか。
    /// 本当の大きさは `Visual/Armature` の scale に入っているので、それが無い間は**この値は仮**。
    /// 筋肉空間は体格に依存しないので、**技の中身はこの値に左右されない**。
    /// </summary>
    private const float FallbackHeight = 5f;

    // 🔴 骨の名前は Unity の人型の呼び名（HumanTrait.BoneName）へ直してから渡す。
    //    骨組みの書き出しは指を "RightIndexProximal"（空白なし）と書くが、Unity が受け取るのは
    //    "Right Index Proximal"（空白あり）。そのまま渡すと指の対応だけ黙って捨てられ、Avatar に指が入らない
    //    （指の筋肉が常に 0 になり、握りが焼いた技に出ない）。
    private static Dictionary<string, string> _humanNames;
    public static string HumanName(string raw)
    {
        if (_humanNames == null)
        {
            _humanNames = new Dictionary<string, string>();
            foreach (string n in HumanTrait.BoneName) _humanNames[n.Replace(" ", "")] = n;
        }
        string v;
        return raw != null && _humanNames.TryGetValue(raw.Replace(" ", ""), out v) ? v : raw;
    }

    [System.Serializable] public class Bone
    {
        public string path, parent;
        public float px, py, pz, rx, ry, rz, rw, sx, sy, sz;
    }
    [System.Serializable] public class HumanMap { public string human, bone; }

    // 🔴 ゲームの Avatar の定義（Everheim の [62_RigDump] が実機から書き出した <名前>.avatar.json）。
    //    骨組みの書き出し（gd_king_rig.json）は「動いている最中の姿勢」で、T ポーズではない
    //    （背骨3本と頭で 5〜10度、上腕で 80度以上ずれている）。それを T ポーズとして Avatar を組むと、
    //    筋肉の 0 の位置がゲームとずれ、同じ技がゲームでは違う曲がり方になる（掴みの頭が 0.52m 高い）。
    //    ⇒ このファイルがあれば、T ポーズ・人型の対応・伸びの欄をここから取る。
    private const string AvatarDefPath = "Assets/EverheimRigs/gd_king.avatar.json";

    [System.Serializable] public class DefBone { public string name; public float px, py, pz, rx, ry, rz, rw, sx, sy, sz; }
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

    /// <summary>
    /// 定義のファイルがあれば desc を書き換えて true。無い・読めない・階層が合わないときは何も変えずに false。
    /// 🔴 名前の対応: 定義の先頭（`gd_king(Clone)`＝ゲームでは Animator の居る `Visual`）は、人形の
    ///    `ElderPuppet/Visual`（どちらも無回転）に当たる。定義に `Visual` という行は無い。
    /// 🔴 `Armature` の合わせ方: 人形の `Armature` は書き出しどおり（ゲームの定義とは向きも位置も違う）で、
    ///    組んだクリップが `Visual/Armature/root` の回転をこの向きを前提に持っているので動かさない。
    ///    代わりに腰の骨（`root`）の T ポーズを「人形の Armature から見た値」に直して、
    ///    Avatar の根から見た T ポーズがゲームの定義と同じになるようにする。腰より先は定義の値をそのまま使う。
    /// </summary>
    private static bool UseGameAvatarDef(ref HumanDescription desc, Transform root)
    {
        if (!System.IO.File.Exists(AvatarDefPath)) return false;
        AvatarDef def = JsonUtility.FromJson<AvatarDef>(System.IO.File.ReadAllText(AvatarDefPath));
        if (def == null || def.skeleton == null || def.skeleton.Length < 3 || def.human == null || def.human.Length == 0)
        { Debug.LogError("[Everheim] Avatar の定義を読めなかった: " + AvatarDefPath); return false; }

        var byName = new Dictionary<string, DefBone>();
        foreach (DefBone d in def.skeleton)
            if (d != null && !string.IsNullOrEmpty(d.name) && !byName.ContainsKey(d.name)) byName[d.name] = d;

        string hipsName = null;
        foreach (DefHuman h in def.human) if (h != null && h.humanName == "Hips") hipsName = h.boneName;
        Transform[] all = root.GetComponentsInChildren<Transform>(true);
        Transform hips = null;
        foreach (Transform t in all) if (t.name == hipsName) hips = t;
        if (hips == null || hips.parent == null || hips.parent == root
            || !byName.ContainsKey(hips.name) || !byName.ContainsKey(hips.parent.name))
        { Debug.LogError("[Everheim] Avatar の定義と人形の階層が合わない（腰の骨かその親が見つからない）。今までの組み方で続ける。"); return false; }

        Transform arm = hips.parent;
        DefBone dRoot = def.skeleton[0], dArm = byName[arm.name], dHips = byName[hips.name];
        // 定義では Armature の親が先頭の行（無回転・原点）。人形では Armature の親（Visual）が無回転・原点。両方確かめる
        bool flatDef = Quaternion.Angle(DefRot(dRoot), Quaternion.identity) < 0.01f && DefPos(dRoot).magnitude < 1e-5f;
        bool flatPup = Quaternion.Angle(Quaternion.Inverse(root.rotation) * arm.parent.rotation, Quaternion.identity) < 0.01f
                    && root.InverseTransformPoint(arm.parent.position).magnitude < 1e-5f;
        if (!flatDef || !flatPup)
        { Debug.LogError("[Everheim] Avatar の定義か人形で、Armature の親が無回転・原点ではない。今までの組み方で続ける。"); return false; }

        // Avatar の根から見た、腰の T ポーズ（ゲームの定義）
        Vector3 wantPos = DefPos(dArm) + DefRot(dArm) * Vector3.Scale(DefScale(dArm), DefPos(dHips));
        Quaternion wantRot = DefRot(dArm) * DefRot(dHips);
        // それを人形の Armature から見た値へ直す
        Quaternion armRot = Quaternion.Inverse(root.rotation) * arm.rotation;
        Vector3 hipsPos = arm.InverseTransformPoint(root.TransformPoint(wantPos));
        Quaternion hipsRot = Quaternion.Inverse(armRot) * wantRot;

        var skel = new List<SkeletonBone>();
        int fromDef = 0;
        foreach (Transform t in all)
        {
            var sb = new SkeletonBone();
            sb.name = t.name;
            DefBone d;
            if (t == hips)
            { sb.position = hipsPos; sb.rotation = hipsRot; sb.scale = DefScale(dHips); fromDef++; }
            else if (!hips.IsChildOf(t) && byName.TryGetValue(t.name, out d))
            { sb.position = DefPos(d); sb.rotation = DefRot(d); sb.scale = DefScale(d); fromDef++; }
            else
            { sb.position = t.localPosition; sb.rotation = t.localRotation; sb.scale = t.localScale; }
            skel.Add(sb);
        }

        var human = new List<HumanBone>();
        foreach (DefHuman h in def.human)
        {
            var hb = new HumanBone();
            hb.humanName = HumanName(h.humanName);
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

        desc.human = human.ToArray();
        desc.skeleton = skel.ToArray();
        desc.upperArmTwist = def.upperArmTwist; desc.lowerArmTwist = def.lowerArmTwist;
        desc.upperLegTwist = def.upperLegTwist; desc.lowerLegTwist = def.lowerLegTwist;
        desc.armStretch = def.armStretch;       desc.legStretch = def.legStretch;
        desc.feetSpacing = def.feetSpacing;     desc.hasTranslationDoF = def.hasTranslationDoF;

        Debug.Log("[Everheim] Avatar はゲームの定義の T ポーズで組む（" + AvatarDefPath + "）: 骨 " + skel.Count + " 本のうち "
            + fromDef + " 本が定義の値 / 人型の対応 " + human.Count + " 件 / ゲームの体格の倍率 " + def.humanScale.ToString("0.0000")
            + " / Armature の縮尺 人形 " + arm.localScale.x.ToString("0.##") + "・定義 " + dArm.sx.ToString("0.##"));
        return true;
    }
    private static Vector3 DefPos(DefBone d)      { return new Vector3(d.px, d.py, d.pz); }
    private static Quaternion DefRot(DefBone d)   { return new Quaternion(d.rx, d.ry, d.rz, d.rw); }
    private static Vector3 DefScale(DefBone d)    { return new Vector3(d.sx, d.sy, d.sz); }
    [System.Serializable] public class RigFile
    {
        public string name; public bool isHuman;
        public Bone[] bones;
        public Bone[] nodes;          // 骨の祖先（`Visual` / `Armature` など）。古い書き出しには無い
        public HumanMap[] human;
    }

    [MenuItem("Everheim/1. 長老の人形を出す", false, 10)]
    public static void Build()
    {
        var ta = AssetDatabase.LoadAssetAtPath<TextAsset>(RigPath);
        if (ta == null) { Debug.LogError("[Everheim] 骨組みが無い: " + RigPath); return; }
        RigFile rig = JsonUtility.FromJson<RigFile>(ta.text);
        if (rig == null || rig.bones == null || rig.bones.Length == 0)
        { Debug.LogError("[Everheim] 骨組みを読めなかった。"); return; }

        // 既に出ているものは片付ける
        var old = GameObject.Find(RootName);
        if (old != null) Object.DestroyImmediate(old);

        var root = new GameObject(RootName);
        var made = new Dictionary<string, Transform>();
        made[""] = root.transform;

        // 骨の祖先（`Visual` / `Armature`）の実測値。あれば使う
        var nodeTrs = new Dictionary<string, Bone>();
        if (rig.nodes != null)
            foreach (Bone nb in rig.nodes)
                if (nb != null && !string.IsNullOrEmpty(nb.path)) nodeTrs[nb.path] = nb;

        // --- ① 骨を並べる（親が先に出来ている保証がないので、深さ順に並べ替える）---
        var sorted = new List<Bone>(rig.bones);
        sorted.Sort((a, b) => Depth(a.path).CompareTo(Depth(b.path)));
        foreach (Bone b in sorted)
        {
            var go = new GameObject(Leaf(b.path));
            // 🔴 **親が居ないことがある。** 書き出しは「SkinnedMeshRenderer が骨として使っているもの」
            //    だけを拾うので、途中の入れ物（`Visual` / `Armature` など）は含まれていない。
            //    黙って root へ付けると階層が平らになり、ゲーム側とパスが食い違う。
            //    ⇒ 足りない途中のノードを作って繋ぐ（実測値があればそれを入れる）。
            Transform parent = Ensure(made, nodeTrs, root.transform, b.parent ?? "");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(b.px, b.py, b.pz);
            go.transform.localRotation = new Quaternion(b.rx, b.ry, b.rz, b.rw);
            go.transform.localScale    = new Vector3(b.sx, b.sy, b.sz);
            made[b.path] = go.transform;
        }

        // --- ①' 🔴 立たせる（実測の入れ物が無いときだけ）---
        bool derived = false;
        if (nodeTrs.Count == 0) derived = Stand(root.transform, made, rig);

        // --- ③ 人型として使えるようにする（筋肉値を読むのに Avatar が要る）---
        var human = new List<HumanBone>();
        foreach (HumanMap m in rig.human)
        {
            var hb = new HumanBone();
            hb.humanName = HumanName(m.human);
            hb.boneName  = m.bone;
            hb.limit = new HumanLimit(); hb.limit.useDefaultValues = true;
            human.Add(hb);
        }

        // 🔴 **skeleton は「実際に組んだ階層」から作る。**
        //    書き出した骨の一覧だけで作ると、途中に足した入れ物（`Visual` / `Armature`）が欠けて
        //    「Hips bone parent 'Armature' must be included in the HumanDescription Skeleton」で落ちる。
        //    ⇒ root を含む全 Transform をそのまま並べる（見た目の棒はまだ足していない）。
        var skel = new List<SkeletonBone>();
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            var sb = new SkeletonBone();
            sb.name     = t.name;
            sb.position = t.localPosition;
            sb.rotation = t.localRotation;
            sb.scale    = t.localScale;
            skel.Add(sb);
        }

        var desc = new HumanDescription();
        desc.human = human.ToArray();
        desc.skeleton = skel.ToArray();
        desc.upperArmTwist = 0.5f; desc.lowerArmTwist = 0.5f;
        desc.upperLegTwist = 0.5f; desc.lowerLegTwist = 0.5f;
        desc.armStretch = 0.05f;   desc.legStretch = 0.05f;
        desc.feetSpacing = 0f;     desc.hasTranslationDoF = false;
        // 🔴 ゲームの Avatar の定義があれば、そちらの T ポーズ・対応・伸びの欄で上書きする（人形の階層と姿勢は変えない）
        UseGameAvatarDef(ref desc, root.transform);

        Avatar avatar = AvatarBuilder.BuildHumanAvatar(root, desc);
        avatar.name = "ElderPuppetAvatar";

        if (!avatar.isValid)
        {
            Debug.LogError(
                "[Everheim] 🔴 人型として組めなかった（Avatar が無効）。\n" +
                "骨の初期姿勢が Unity の想定する T/A ポーズから外れている可能性がある。\n" +
                "人形は出してあるので見た目の確認には使えるが、『技にする』は通らない。");
        }

        if (!AssetDatabase.IsValidFolder(OutFolder))
            AssetDatabase.CreateFolder("Assets", "EverheimRigs");
        string ap = OutFolder + "/ElderPuppetAvatar.asset";
        AssetDatabase.DeleteAsset(ap);
        AssetDatabase.CreateAsset(avatar, ap);

        var anim = root.AddComponent<Animator>();
        // 🔴 **Avatar は Animator に付けない。**
        //   人型 Avatar が付いていると、Animation ウィンドウが作る「骨の回転のカーブ」は
        //   リターゲットに飲まれて **transform に届かない**（= 録っても人形が動かない／
        //   クリップの作成すら選べない）。Avatar が要るのは**焼き直すときだけ**で、
        //   `BakeElderClip` はディスクのアセットから読むので、ここで付ける必要がない。
        anim.avatar = null;
        anim.applyRootMotion = false;

        // 🔴 **作り直しても録画の配線を失わない**（[V-096追記4]・観点A 指摘2）。
        //    手順書は「困ったら人形を作り直せ」と案内しているので、
        //    作り直しが破壊的だと、そこから先に進めなくなる。
        var ctrl = AssetDatabase.LoadAssetAtPath<UnityEditor.Animations.AnimatorController>(NewClip.CtrlPath);
        if (ctrl != null) anim.runtimeAnimatorController = ctrl;

        // --- ② 見えるようにする（骨と骨の間に細い箱を置く）---
        int drawn = Draw(made);

        AssetDatabase.SaveAssets();
        Selection.activeGameObject = root;
        Frame(root.transform);

        string note;
        if (nodeTrs.Count > 0)
            note = "  入れ物 " + nodeTrs.Count + " 個を実測値で繋いだ（本物と同じ向き・同じ大きさ）\n";
        else if (derived)
            note = "  🔴 この骨組みには入れ物（Visual/Armature）が入っていないので、**骨の並びから立て直した**。\n"
                 + "     向きは正しい。**大きさだけは仮（背丈 " + FallbackHeight + " 単位に揃えた）**。\n"
                 + "     技の中身は体格に依存しないので、このまま作って問題ない。\n";
        else
            note = "  🔴 立て直しに失敗した。寝たままなら骨組みを書き出し直してください。\n";

        Debug.Log(
            "=== Everheim: 長老の人形を出した ===\n" +
            "  骨 " + rig.bones.Length + " 本 / 人型の対応 " + rig.human.Length + " 件 / 描いた棒 " + drawn + " 本\n" +
            "  Avatar: " + (avatar.isValid ? "✅ 有効" : "🔴 無効") + " / isHuman=" + avatar.isHuman + "（" + ap + "）\n" +
            "  背丈 " + Height(root.transform).ToString("0.00") + " 単位 / 正面は +Z\n" +
            note +
            (anim.runtimeAnimatorController != null
                ? "  録画の配線は戻しました（つないだもの: " + anim.runtimeAnimatorController.name + "）\n"
                : "") +
            "  次: 「Everheim ▸ 2. 新しい技のクリップを作る」");
    }

    /// <summary>
    /// 🔴 骨の並びから体の軸を割り出して、人形を立たせる。
    /// 上＝腰→頭、右＝右上腕−左上腕、前＝Cross(右, 上)。
    /// （向きの裏取り: 膝は前へ、肘は後ろへ張り出す。実測で両方ともこの「前」と一致した）
    /// </summary>
    private static bool Stand(Transform root, Dictionary<string, Transform> made, RigFile rig)
    {
        Transform hips = ByHuman(made, rig, "Hips");
        Transform head = ByHuman(made, rig, "Head");
        Transform lua  = ByHuman(made, rig, "LeftUpperArm");
        Transform rua  = ByHuman(made, rig, "RightUpperArm");
        if (hips == null || head == null || lua == null || rua == null)
        {
            Debug.LogWarning("[Everheim] 体の軸を割り出せない（Hips/Head/上腕 が揃っていない）。寝たままになる。");
            return false;
        }

        Vector3 up = head.position - hips.position;
        if (up.sqrMagnitude < 1e-12f) return false;
        up.Normalize();

        Vector3 right = rua.position - lua.position;     // 🔴 キャラから見た右
        right -= up * Vector3.Dot(right, up);
        if (right.sqrMagnitude < 1e-12f) return false;
        right.Normalize();

        Vector3 fwd = Vector3.Cross(right, up).normalized;
        Quaternion fix = Quaternion.Inverse(Quaternion.LookRotation(fwd, up));

        // 背丈（この時点ではまだ棒を足していないので、骨だけを測る）
        float lo = float.MaxValue, hi = float.MinValue;
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
        {
            float v = Vector3.Dot(t.position, up);
            if (v < lo) lo = v;
            if (v > hi) hi = v;
        }
        float h = hi - lo;
        float s = h > 1e-6f ? FallbackHeight / h : 1f;

        foreach (Transform c in Kids(root))
        {
            c.localPosition = fix * (c.localPosition * s);
            c.localRotation = fix * c.localRotation;
            c.localScale    = c.localScale * s;
        }

        // 足を地面（y=0）へ
        float minY = float.MaxValue;
        foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
            if (t.position.y < minY) minY = t.position.y;
        if (minY < float.MaxValue)
            foreach (Transform c in Kids(root))
                c.localPosition = new Vector3(c.localPosition.x, c.localPosition.y - minY, c.localPosition.z);

        return true;
    }

    private static int Draw(Dictionary<string, Transform> made)
    {
        int drawn = 0;
        foreach (var kv in made)
        {
            if (kv.Key.Length == 0) continue;
            Transform t = kv.Value;
            foreach (Transform c in Kids(t))
            {
                if (c.name.StartsWith("_bone")) continue;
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

    /// <summary>Scene ビューを人形に寄せる（出したのに画面外、を防ぐ）。</summary>
    private static void Frame(Transform root)
    {
        SceneView sv = SceneView.lastActiveSceneView;
        if (sv == null) return;
        float h = Mathf.Max(Height(root), 0.01f);
        sv.LookAt(root.position + Vector3.up * h * 0.5f, Quaternion.Euler(10f, 180f, 0f), h * 1.4f);
    }

    private static List<Transform> Kids(Transform t)
    {
        var l = new List<Transform>(t.childCount);
        for (int i = 0; i < t.childCount; i++) l.Add(t.GetChild(i));
        return l;
    }

    private static Transform ByHuman(Dictionary<string, Transform> made, RigFile rig, string human)
    {
        if (rig.human == null) return null;
        foreach (HumanMap m in rig.human)
        {
            if (m == null || m.human != human) continue;
            foreach (var kv in made)
                if (kv.Key.Length > 0 && Leaf(kv.Key) == m.bone) return kv.Value;
        }
        return null;
    }

    /// <summary>途中の入れ物が欠けていたら作って繋ぐ（実測値があればそれを入れる）。</summary>
    private static Transform Ensure(Dictionary<string, Transform> made, Dictionary<string, Bone> nodeTrs,
                                    Transform root, string path)
    {
        Transform t;
        if (made.TryGetValue(path, out t)) return t;
        if (string.IsNullOrEmpty(path)) return root;

        int i = path.LastIndexOf('/');
        string up = i < 0 ? "" : path.Substring(0, i);
        Transform parent = Ensure(made, nodeTrs, root, up);

        var go = new GameObject(Leaf(path));
        go.transform.SetParent(parent, false);
        Bone nb;
        if (nodeTrs.TryGetValue(path, out nb))
        {
            go.transform.localPosition = new Vector3(nb.px, nb.py, nb.pz);
            go.transform.localRotation = new Quaternion(nb.rx, nb.ry, nb.rz, nb.rw);
            go.transform.localScale    = new Vector3(nb.sx, nb.sy, nb.sz);
        }
        else
        {
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
        }
        made[path] = go.transform;
        return go.transform;
    }

    private static int Depth(string p)
    {
        if (string.IsNullOrEmpty(p)) return 0;
        int n = 1; for (int i = 0; i < p.Length; i++) if (p[i] == '/') n++;
        return n;
    }
    private static string Leaf(string p)
    {
        int i = p.LastIndexOf('/');
        return i < 0 ? p : p.Substring(i + 1);
    }
}
