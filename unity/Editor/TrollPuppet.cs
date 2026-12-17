// TrollPuppet.cs — 🔴 **トロルの人形**（ボーンマスの BonemassPuppet と同じ作り。人形の組み立ては DefPuppet）。
//
// トロルの骨組みは `_troll_baseAvatar`（人型の対応 46件・体格の倍率 2.72）。定義は dump_boss_avatars.py が書く Troll.avatar.json。
// プレハブの Animator は `Troll/Visual` にあり、Visual は無回転。

public static class TrollPuppet
{
    public const string RootName   = "TrollPuppet";
    public const string DefPath    = "Assets/EverheimRigs/Troll.avatar.json";
    public const string AvatarPath = "Assets/EverheimRigs/TrollPuppetAvatar.asset";
    public const string CtrlPath   = "Assets/EverheimRigs/TrollPuppetController.controller";
    public const string ClipFolder = "Assets/EverheimClips/Troll";
    public const string OutFolder  = "Assets/EverheimMotions/Troll";

    public static string Build()
    {
        string report;
        DefPuppet.Build(DefPath, RootName, AvatarPath, CtrlPath, out report);
        return report;
    }
}
