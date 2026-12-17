// PlayerPuppet.cs — 🔴 **プレイヤーの人形**（2026-11-14・兜割から。ボーンマス・トロルと同じ作りで、組み立ては DefPuppet）。
// 正本は 元のリポジトリ/docs/research/motion_kabutowari/unity_editor/PlayerPuppet.cs。複製の Unity（EverheimMotionProject_pipeline_copy/Assets/Editor）へは
// `python tools/player_motion.py sync` が写す（複製は git が追っていない）。
//
// 骨組みは `player_maleAvatar`（人型の対応 53件・体格の倍率 1.1954）。定義は dump_boss_avatars.py がゲームの bundle c4210710 から書く Player.avatar.json。
// プレハブの Animator は `Player/Visual`（原点・無回転・倍率 0.95）にある。人形は定義の T ポーズで足元を原点に立ち、+Z を向く（ゲームの前と同じ）。
// ⇒ ボーンマスのような体の下げ（BodyDrop）・向きの回し（FaceYaw）は要らない（どちらも 0）。
//
// 見るための飾り（名前が `_bone` で始まるので、録画・焼き込み・数字の採取には入らない）:
//   _bone_attach  … 右手の取り付け点（ゲームの RightHand_Attach と同じ位置・向き。プレハブを UnityPy で読んだ値）。戦斧はここに付く
//   _bone_axe_*   … 戦斧の柄（取り付け点の +Z へ −0.30〜+1.40m）と刃（+X 側へ 0.34m の片刃）。バニラの Battleaxe のメッシュの広がりから
//   _bone_ground  … 地面（足元 y=0）
// 姿勢の表から使う値: AttachLocalRot（右手 → 取り付け点の回転）・GripToHead（柄の握りから刃の中心まで）。

using UnityEngine;

public static class PlayerPuppet
{
    public const string RootName   = "PlayerPuppet";
    public const string DefPath    = "Assets/EverheimRigs/Player.avatar.json";
    public const string AvatarPath = "Assets/EverheimRigs/PlayerPuppetAvatar.asset";
    public const string CtrlPath   = "Assets/EverheimRigs/PlayerPuppetController.controller";
    public const string ClipFolder = "Assets/EverheimClips/Player";
    public const string OutFolder  = "Assets/EverheimMotions/Player";

    // ゲームの RightHand_Attach（RightHand の子）。位置は cm 単位の骨の中なので小さい（倍率 0.01 で打ち消す）
    public static readonly Vector3    AttachLocalPos = new Vector3(0f, 0.00105f, 0.0003f);
    public static readonly Quaternion AttachLocalRot = new Quaternion(-0.5f, -0.5f, 0.5f, 0.5f);
    public static readonly Vector3    AttachLocalScale = new Vector3(0.01f, 0.01f, 0.01f);
    public const float HandleBack = 0.30f, HandleFront = 1.40f, BladeOut = 0.34f, GripToHead = 1.15f;

    public static string Build()
    {
        string report;
        GameObject root = DefPuppet.Build(DefPath, RootName, AvatarPath, CtrlPath, out report);
        if (root == null) return report;
        Transform hand = Find(root.transform, "RightHand");
        if (hand != null)
        {
            var at = new GameObject("_bone_attach").transform;
            at.SetParent(hand, false);
            at.localPosition = AttachLocalPos; at.localRotation = AttachLocalRot; at.localScale = AttachLocalScale;
            // 取り付け点の中は 1 単位 = 1m（右手の倍率 100 × 0.01）
            Piece(at, "_bone_axe_handle", PrimitiveType.Cylinder, new Vector3(0f, 0f, (HandleFront - HandleBack) * 0.5f),
                  Quaternion.Euler(90f, 0f, 0f), new Vector3(0.045f, (HandleFront + HandleBack) * 0.5f, 0.045f));
            Piece(at, "_bone_axe_blade", PrimitiveType.Cube, new Vector3(BladeOut * 0.5f, 0f, GripToHead),
                  Quaternion.identity, new Vector3(BladeOut, 0.03f, 0.40f));
            report += " axe=on";
        }
        else report += " axe=no RightHand";
        Piece(root.transform, "_bone_ground", PrimitiveType.Cube, new Vector3(0f, -0.01f, 0.4f), Quaternion.identity, new Vector3(2.4f, 0.02f, 3.2f));
        return report;
    }

    private static void Piece(Transform parent, string name, PrimitiveType type, Vector3 pos, Quaternion rot, Vector3 scale)
    {
        var go = GameObject.CreatePrimitive(type);
        go.name = name;
        Object.DestroyImmediate(go.GetComponent<Collider>());
        go.transform.SetParent(parent, false);
        go.transform.localPosition = pos; go.transform.localRotation = rot; go.transform.localScale = scale;
    }

    public static Transform Find(Transform t, string name)
    {
        if (t.name == name) return t;
        for (int i = 0; i < t.childCount; i++) { var r = Find(t.GetChild(i), name); if (r != null) return r; }
        return null;
    }
}
