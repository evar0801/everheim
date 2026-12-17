// NewClip.cs — 🔴 **技のクリップを作るところまでを1手で済ませる**（[V-096追記3]）。
//
// なぜ要るか（作者の逐語）:
//   「ドロップダウン押せないので詰まった。」
//
//   Animation ウィンドウの `[No Clip]` は、条件が揃わないと灰色で押せず、
//   **何が足りないのかも画面に出ない**。ここで足りないものを全部作ってしまう:
//     ① `Assets/EverheimClips/<名前>.anim`（30fps。目盛り 0/9/18/30 = 0.0/0.3/0.6/1.0 秒）
//     ② それを持つ AnimatorController（これが無いと Animation ウィンドウは録音できない）
//     ③ 人形を選択して Animation ウィンドウを前に出す
//
// 🔴 [V-096追記4] **敵対レビューで見つかった致命傷を2つ潰した。**
//   ① **同名でもう一度作ると、置いたポーズが警告なしで全部消えていた。**
//      `AssetDatabase.DeleteAsset` → 空の clip を `CreateAsset` していたため。
//      ⇒ **既にあるクリップは消さずにそのまま使う**（録り足しになる）。
//   ② 人形を作り直すと Animator の配線が切れて録音できなくなるのに、手順書は
//      「困ったら人形を作り直せ」と案内していた。
//      ⇒ `ElderPuppet.Build()` 側で配線を戻す＋ここに **「録画をつなぎ直す」** を用意した。

using System.IO;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

public static class NewClip
{
    private const string ClipFolder = "Assets/EverheimClips";
    public  const string CtrlPath   = "Assets/EverheimRigs/ElderPuppetController.controller";
    private const float  Fps        = 30f;

    [MenuItem("Everheim/2. 新しい技のクリップを作る", false, 20)]
    public static void Create()
    {
        var puppet = GameObject.Find(ElderPuppet.RootName);
        if (puppet == null)
        {
            EditorUtility.DisplayDialog("Everheim",
                "先に「Everheim ▸ 1. 長老の人形を出す」を押してください。", "はい");
            return;
        }

        if (!AssetDatabase.IsValidFolder(ClipFolder))
            AssetDatabase.CreateFolder("Assets", "EverheimClips");

        string path = EditorUtility.SaveFilePanelInProject(
            "新しい技のクリップ", "kick_up", "anim",
            "技の名前を英数字で。例: kick_up / slam / sweep", ClipFolder);
        if (string.IsNullOrEmpty(path)) return;

        Make(puppet, path);
    }

    /// <summary>
    /// 🔴 **録画をつなぎ直す。** 人形を作り直したあとや、Unity を開き直したあとに、
    /// クリップを壊さずに「録れる状態」へ戻すためのもの。
    /// </summary>
    [MenuItem("Everheim/録画をつなぎ直す", false, 21)]
    public static void Relink()
    {
        var puppet = GameObject.Find(ElderPuppet.RootName);
        if (puppet == null)
        {
            EditorUtility.DisplayDialog("Everheim",
                "先に「Everheim ▸ 1. 長老の人形を出す」を押してください。", "はい");
            return;
        }
        AnimatorController ctrl = AssetDatabase.LoadAssetAtPath<AnimatorController>(CtrlPath);
        if (ctrl == null)
        {
            EditorUtility.DisplayDialog("Everheim",
                "まだ技のクリップを1本も作っていません。\n" +
                "「Everheim ▸ 2. 新しい技のクリップを作る」を押してください。", "はい");
            return;
        }
        Attach(puppet, ctrl);
        Debug.Log("=== Everheim: 録画をつなぎ直した ===\n" +
                  "  今つながっているクリップ: " + StateList(ctrl) + "\n" +
                  "  🔴 クリップの中身は触っていません。置いたポーズはそのままです。");
    }

    /// <summary>実処理。batchmode の検証からも呼ぶ。</summary>
    public static AnimationClip Make(GameObject puppet, string path)
    {
        // 🔴 **既にあるクリップは絶対に消さない。**
        //    消していたせいで、同じ名前で作り直すたびに置いたポーズが失われていた。
        AnimationClip clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        bool existed = clip != null;
        if (existed)
        {
            clip.frameRate = Fps;
            EditorUtility.SetDirty(clip);
        }
        else
        {
            clip = new AnimationClip();
            clip.frameRate = Fps;
            clip.legacy = false;
            AssetDatabase.CreateAsset(clip, path);
        }

        // 🔴 録るには AnimatorController が要る（クリップ単体では Animation ウィンドウが録音できない）
        AnimatorController ctrl = AssetDatabase.LoadAssetAtPath<AnimatorController>(CtrlPath);
        if (ctrl == null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CtrlPath));
            ctrl = AnimatorController.CreateAnimatorControllerAtPath(CtrlPath);
        }

        // 同じクリップを指す state が既にあれば作らない（押すたびに増やさない）
        var sm = ctrl.layers[0].stateMachine;
        AnimatorState state = null;
        foreach (ChildAnimatorState st in sm.states)
            if (st.state != null && st.state.motion == clip) { state = st.state; break; }
        if (state == null)
        {
            state = sm.AddState(clip.name);
            state.motion = clip;
        }
        sm.defaultState = state;

        Attach(puppet, ctrl);
        AssetDatabase.SaveAssets();

        Debug.Log(
            "=== Everheim: 技のクリップを" + (existed ? "つないだ" : "作った") + " ===\n" +
            "  " + path + "（30fps）\n" +
            (existed
                ? "  🔴 このクリップは**すでにありました**。中身は消していません（置いたポーズはそのまま）。\n" +
                  "     まっさらから作り直したいときは、Project ウィンドウでこの .anim を消してから押してください。\n"
                : "") +
            "  目盛りの数字はフレーム。0 / 9 / 18 / 30 が 0.0 / 0.3 / 0.6 / 1.0 秒。\n" +
            "  人形を選んで Animation ウィンドウを開きました。あとは ●（録画）を押してポーズを置くだけ。\n" +
            "  🔴 骨は Hierarchy の検索窓から選ぶ（Scene ビューの箱は見た目だけの `_bone`）。");
        return AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
    }

    /// <summary>人形を「録れる状態」にする。Avatar は付けない。</summary>
    private static void Attach(GameObject puppet, AnimatorController ctrl)
    {
        var anim = puppet.GetComponent<Animator>();
        if (anim == null) anim = puppet.AddComponent<Animator>();
        anim.runtimeAnimatorController = ctrl;
        // 🔴 Avatar は付けない（付けると骨のカーブがリターゲットに飲まれて録れない・[V-096追記3]）
        anim.avatar = null;
        anim.applyRootMotion = false;
        Selection.activeGameObject = puppet;
        if (!Application.isBatchMode) EditorApplication.ExecuteMenuItem("Window/Animation/Animation");
    }

    private static string StateList(AnimatorController ctrl)
    {
        var sb = new System.Text.StringBuilder();
        foreach (ChildAnimatorState st in ctrl.layers[0].stateMachine.states)
        {
            if (st.state == null) continue;
            if (sb.Length > 0) sb.Append(" / ");
            sb.Append(st.state.name);
        }
        return sb.Length > 0 ? sb.ToString() : "（まだ無い）";
    }
}
