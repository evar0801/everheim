// PlayPreview.cs — 🔴 **作った技を、その場で動かして見る**（2026-09-15）。
//
// なぜ要るか（作者の逐語・2026-09-15）:
//   「問題の本質は作られたというモーションが期待通りのものではない可能性が高いのに、
//     それを確認しにくいことです。」
//
// 🔴 **これまで、作ったものを動きとして見る手段が1つも無かった。**
//   ・Unity 側のメニューに再生系が0件（2026-09-15 に全メニューを grep して確認）
//   ・ゲーム側の `MotionPlayTest` は「骨が動くかを数値で測る」もので、目で見るものではない
//   ・確かめるには Valheim を起動して `everheim_cast` を打つしかなく、**1回2〜3分かかる**
//   ⇒ 「作る → 見る → 直す」のループが回らない。**4姿勢を置いた後、合っているのか分からないまま進む。**
//
// ⇒ ここが埋めるのは**その1点だけ**: Scene ビューで人形を実際に動かす。
//   ゲームを起動しない。ビルドもしない。押した瞬間に動く。
//
// 🔴 **姿勢（静止画4枚）と動き（その間の補間）は別物**。
//   [V-096追記4] の敵対レビュー（観点C）が「キーの間をどう補間するかが確かめられず、
//   中間フレームで足が 3〜4m 別の道を通りうる」と指摘していた。
//   **その指摘に対する答えがこれ** — 中間フレームを実際に見る。
//
// 使い方（メニュー）:
//   Everheim ▸ 5. いまの技を再生して見る     … ループ再生。もう一度押すと止まる
//   Everheim ▸ 5-2. ゆっくり再生（1/4の速さ） … 当たる瞬間を見たいとき
//   Everheim ▸ 5-3. 当たる瞬間で止める        … 0.6秒の姿勢だけを見る
//
// 🔴 batchmode では動かない（`AnimationMode` はエディタ UI 前提）。
//   だから `WalkthroughTest` では「メニューが在ること」だけを確かめている。

using System;
using UnityEditor;
using UnityEngine;

public static class PlayPreview
{
    private const float HitTime = 0.6f;   // ③当たる の時刻（PoseKeys と揃える）

    private static AnimationClip _clip;
    private static GameObject    _target;
    private static double        _startedAt;
    private static float         _speed = 1f;
    private static bool          _running;

    [MenuItem("Everheim/5. いまの技を再生して見る", false, 35)]
    public static void Play() { Toggle(1f); }

    [MenuItem("Everheim/5-2. ゆっくり再生（1/4の速さ）", false, 36)]
    public static void PlaySlow() { Toggle(0.25f); }

    [MenuItem("Everheim/5-3. 当たる瞬間で止める", false, 37)]
    public static void ShowHit()
    {
        if (!Prepare()) return;
        Stop();
        AnimationMode.StartAnimationMode();
        AnimationMode.BeginSampling();
        AnimationMode.SampleAnimationClip(_target, _clip, HitTime);
        AnimationMode.EndSampling();
        SceneView.RepaintAll();
        Debug.Log("=== Everheim: 当たる瞬間（" + HitTime.ToString("0.0") + "秒）で止めた ===\n" +
                  "  " + Measure() + "\n" +
                  "  🔴 動かしたいときは「5. いまの技を再生して見る」を押してください。");
    }

    private static void Toggle(float speed)
    {
        if (_running) { Stop(); Debug.Log("=== Everheim: 再生を止めた ==="); return; }
        if (!Prepare()) return;

        _speed     = speed;
        _startedAt = EditorApplication.timeSinceStartup;
        _running   = true;
        AnimationMode.StartAnimationMode();
        EditorApplication.update += Tick;

        Debug.Log("=== Everheim: 再生中（" + _clip.name + " / 長さ " + _clip.length.ToString("0.00") + "秒" +
                  (speed < 1f ? " / " + speed.ToString("0.00") + "倍速" : "") + "） ===\n" +
                  "  🔴 **Scene ビューを見てください。** 止めるには同じメニューをもう一度押します。\n" +
                  "  ここで見るのは4つの姿勢そのものではなく、**その間の動き**です。\n" +
                  "  4枚が正しくても、間の通り道が変なことがあります（[V-096追記4] 観点C）。");
    }

    private static bool Prepare()
    {
        _target = GameObject.Find(ElderPuppet.RootName);
        if (_target == null)
        {
            EditorUtility.DisplayDialog("Everheim",
                "シーンに長老の人形が居ません。\n「Everheim ▸ 1. 長老の人形を出す」を押してください。", "はい");
            return false;
        }
        _clip = Selection.activeObject as AnimationClip;   // Project で選んでいればそれを優先
        if (_clip == null) _clip = PoseKeys.Current(_target);
        if (_clip == null)
        {
            EditorUtility.DisplayDialog("Everheim",
                "再生する技がありません。\n" +
                "「Everheim ▸ 2. 新しい技のクリップを作る」で作るか、\n" +
                "Project ウィンドウで .anim を1つ選んでから押してください。", "はい");
            return false;
        }
        return true;
    }

    private static void Tick()
    {
        if (!_running || _clip == null || _target == null) { Stop(); return; }
        try
        {
            float len = Mathf.Max(0.01f, _clip.length);
            float t = (float)((EditorApplication.timeSinceStartup - _startedAt) * _speed % len);
            AnimationMode.BeginSampling();
            AnimationMode.SampleAnimationClip(_target, _clip, t);
            AnimationMode.EndSampling();
            SceneView.RepaintAll();
        }
        catch (Exception e)
        {
            Debug.LogError("[Everheim] 再生で例外: " + e.Message);
            Stop();
        }
    }

    private static void Stop()
    {
        _running = false;
        EditorApplication.update -= Tick;
        if (AnimationMode.InAnimationMode()) AnimationMode.StopAnimationMode();
        SceneView.RepaintAll();
    }

    /// <summary>
    /// 🔴 目で見るだけでなく、**数字でも言う**。
    /// 「なんか変」を「右足が 8.2m のはずが 3.1m しかない」に変えるため。
    /// 手順書 `elder_kick_up.md` の「打ち間違いの見つけ方」と同じ見方を、再生側にも持たせる。
    /// </summary>
    private static string Measure()
    {
        Transform foot = Find(_target.transform, "r_foot");
        Transform head = Find(_target.transform, "head");
        if (foot == null) return "（r_foot が見つからないので高さを測れない）";
        Vector3 p = foot.position - _target.transform.position;
        string s = "右足: 高さ " + p.y.ToString("0.0") + "m / 前へ " + p.z.ToString("0.0") + "m";
        if (head != null) s += " / 頭の高さ " + (head.position.y - _target.transform.position.y).ToString("0.0") + "m";
        return s;
    }

    private static Transform Find(Transform root, string name)
    {
        if (root.name == name) return root;
        for (int i = 0; i < root.childCount; i++)
        {
            Transform r = Find(root.GetChild(i), name);
            if (r != null) return r;
        }
        return null;
    }
}
