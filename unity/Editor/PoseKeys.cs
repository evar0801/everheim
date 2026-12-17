// PoseKeys.cs — 🔴 **「姿勢を作って、ボタンを押す」だけで技を組む**（[V-096追記4]）。
//
// なぜ作ったか（敵対レビュー3観点の結論）:
//   Animation ウィンドウの録画に頼る手順は、**確かめようのない前提**の上に立っていた:
//     - 録画中に Inspector へ同じ値を打ち直すとキーが入るのか（観点B 指摘8 / 観点A 指摘9）
//     - 目盛りの数字はフレームなのか秒なのか（観点A 指摘9）
//     - 🔴 **キーとキーの間をどう補間するのか**（観点C 指摘4）
//       オイラー角の生値を線形補間されると、0/360 をまたぐ区間で**逆回り**し、
//       中間フレーム(0.45s)で足の位置が **3〜4m** ずれる。実際に食い違う3通りを計算して確認した。
//
//   ⇒ **カーブをこちらで書けば、その全部が消える。**
//      - 姿勢は人形をその場で回して作る（録画ボタンは押さない）
//      - 時刻はボタンが持っている（0.0 / 0.3 / 0.6 / 1.0 秒）
//      - 🔴 **クォータニオン4本のカーブとして書き、隣のキーと符号を揃える**（＝必ず最短経路で回る）
//      - 押すたびに `SaveAssets()` するので、**置いた姿勢はその場でディスクに入る**
//        （観点A 指摘7 / 観点B 指摘7 の「保存されない」も同時に消える）
//      - 🔴 **腰の位置も書く**（[V-229] の躓き）。回転だけだと腰を落とせず、
//        膝を曲げる姿勢（しゃがむ・踏み込む）で足が浮く（腰を 1.5m 落とす姿勢で足が 1.6m 浮いた）。
//        書くのは腰の骨と、人形の根から腰までの途中の骨の `m_LocalPosition` だけ。
//
// 使い方:
//   Everheim ▸ 3-1. ①構えを記録 … 3-4. ④戻りを記録

using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

public static class PoseKeys
{
    public const float TReady = 0.0f;   // 構え
    public const float TWind  = 0.3f;   // 溜め
    public const float THit   = 0.6f;   // 当たる
    public const float TBack  = 1.0f;   // 戻り

    [MenuItem("Everheim/3-1. ①構えを記録 (0.0秒)", false, 30)]
    public static void Ready() { Record(TReady, "①構え"); }

    [MenuItem("Everheim/3-2. ②溜めを記録 (0.3秒)", false, 31)]
    public static void Wind() { Record(TWind, "②溜め"); }

    [MenuItem("Everheim/3-3. ③当たるを記録 (0.6秒)", false, 32)]
    public static void Hit() { Record(THit, "③当たる"); }

    [MenuItem("Everheim/3-4. ④戻りを記録 (1.0秒・①と同じ姿勢)", false, 33)]
    public static void Back()
    {
        AnimationClip clip; GameObject puppet;
        if (!Ctx(out puppet, out clip)) return;

        // 🔴 ①のキーをそのまま 1.0 秒へ複製する（人形を戻す手間を無くす）
        int copied = 0;
        foreach (EditorCurveBinding b in AnimationUtility.GetCurveBindings(clip))
        {
            AnimationCurve cu = AnimationUtility.GetEditorCurve(clip, b);
            if (cu == null || cu.length == 0) continue;
            float v = cu.Evaluate(TReady);
            Put(cu, TBack, v);
            AnimationUtility.SetEditorCurve(clip, b, cu);
            copied++;
        }
        if (copied == 0)
        {
            EditorUtility.DisplayDialog("Everheim",
                "先に「3-1. ①構えを記録」を押してください。\n" +
                "④は①と同じ姿勢を入れるので、①が無いと作れません。", "はい");
            return;
        }
        Align(clip);
        Save(clip);
        Debug.Log("=== Everheim: ④戻り を入れた（1.0秒） ===\n" +
                  "  ①構えと同じ姿勢を入れました。人形を戻す必要はありません。\n" +
                  Status(clip));
    }

    [MenuItem("Everheim/姿勢を構えに戻す", false, 34)]
    public static void Reset()
    {
        ElderPuppet.Build();
        Debug.Log("=== Everheim: 人形を構えの姿勢に戻した ===\n" +
                  "  🔴 クリップに記録した姿勢は消えていません（人形だけを戻しました）。");
    }

    // ------------------------------------------------------------------

    private static void Record(float time, string label)
    {
        AnimationClip clip; GameObject puppet;
        if (!Ctx(out puppet, out clip)) return;

        int n = 0;
        foreach (Transform t in puppet.GetComponentsInChildren<Transform>(true))
        {
            if (t == puppet.transform) continue;
            if (t.name.StartsWith("_bone")) continue;          // 見た目の棒は記録しない
            string path = Rel(puppet.transform, t);
            Quaternion q = t.localRotation;
            Key(clip, path, "m_LocalRotation.x", time, q.x);
            Key(clip, path, "m_LocalRotation.y", time, q.y);
            Key(clip, path, "m_LocalRotation.z", time, q.z);
            Key(clip, path, "m_LocalRotation.w", time, q.w);
            n++;
        }

        // 🔴 腰の位置（腰の骨と、人形の根から腰までの途中の骨）。ほかの骨の位置は動かさないので書かない。
        Transform hips = Hips(puppet);
        for (Transform t = hips; t != null && t != puppet.transform; t = t.parent)
        {
            string path = Rel(puppet.transform, t);
            Vector3 p = t.localPosition;
            Key(clip, path, "m_LocalPosition.x", time, p.x);
            Key(clip, path, "m_LocalPosition.y", time, p.y);
            Key(clip, path, "m_LocalPosition.z", time, p.z);
        }
        Align(clip);
        Save(clip);

        Debug.Log("=== Everheim: " + label + " を記録した（" + time.ToString("0.0") + "秒） ===\n" +
                  "  骨 " + n + " 本ぶんの姿勢を書き込みました。\n" +
                  (hips != null
                      ? "  腰の位置も書き込みました（骨 " + hips.name + " の高さ " + hips.position.y.ToString("0.00") + "m）。\n"
                      : "  🔴 腰の骨が見つからないので、腰の位置は書いていません（" + AvatarPath + " の Hips）。\n") +
                  Status(clip));
        string miss = hips != null ? MissingHipKeys(clip, Rel(puppet.transform, hips)) : "";
        if (miss.Length > 0)
            Debug.LogWarning("[Everheim] 🔴 腰の位置が入っていない時刻があります: " + miss + "\n" +
                             "  腰の位置を書く前の版で記録した姿勢です。その時刻の姿勢を記録し直してください。\n" +
                             "  記録し直さないと、その時刻の腰も、いま記録した高さで再生されます。");
    }

    private const string AvatarPath = "Assets/EverheimRigs/ElderPuppetAvatar.asset";

    /// <summary>腰の骨。名前で決め打ちせず、人形の Avatar の人型の対応表（Hips）から引く。</summary>
    public static Transform Hips(GameObject puppet)
    {
        Avatar av = AssetDatabase.LoadAssetAtPath<Avatar>(AvatarPath);
        if (av == null || puppet == null) return null;
        foreach (HumanBone hb in av.humanDescription.human)
        {
            if (hb.humanName != "Hips") continue;
            foreach (Transform t in puppet.GetComponentsInChildren<Transform>(true))
                if (t.name == hb.boneName) return t;
        }
        return null;
    }

    /// <summary>腰の骨に、回転のキーはあるのに位置のキーが無い時刻（秒）を並べる。無ければ空。</summary>
    private static string MissingHipKeys(AnimationClip clip, string hipsPath)
    {
        AnimationCurve rot = AnimationUtility.GetEditorCurve(
            clip, EditorCurveBinding.FloatCurve(hipsPath, typeof(Transform), "m_LocalRotation.x"));
        AnimationCurve pos = AnimationUtility.GetEditorCurve(
            clip, EditorCurveBinding.FloatCurve(hipsPath, typeof(Transform), "m_LocalPosition.y"));
        if (rot == null) return "";
        var miss = new List<string>();
        for (int i = 0; i < rot.length; i++)
        {
            bool ok = false;
            for (int k = 0; pos != null && k < pos.length; k++)
                if (Mathf.Abs(pos[k].time - rot[i].time) < 1e-4f) { ok = true; break; }
            if (!ok) miss.Add(rot[i].time.ToString("0.0#") + "秒");
        }
        return string.Join(" / ", miss.ToArray());
    }

    /// <summary>人形と、いま録る対象のクリップを取り出す。</summary>
    private static bool Ctx(out GameObject puppet, out AnimationClip clip)
    {
        clip = null;
        puppet = GameObject.Find(ElderPuppet.RootName);
        if (puppet == null)
        {
            EditorUtility.DisplayDialog("Everheim",
                "シーンに長老の人形が居ません。\n「Everheim ▸ 1. 長老の人形を出す」を押してください。", "はい");
            return false;
        }
        clip = Current(puppet);
        if (clip == null)
        {
            EditorUtility.DisplayDialog("Everheim",
                "まだ技のクリップがつながっていません。\n" +
                "「Everheim ▸ 2. 新しい技のクリップを作る」を押してください。\n" +
                "（作ったことがあるなら「録画をつなぎ直す」でも戻せます）", "はい");
            return false;
        }
        return true;
    }

    /// <summary>人形にいまつながっているクリップ。</summary>
    public static AnimationClip Current(GameObject puppet)
    {
        var anim = puppet.GetComponent<Animator>();
        if (anim == null) return null;
        var ctrl = anim.runtimeAnimatorController as AnimatorController;
        if (ctrl == null || ctrl.layers.Length == 0) return null;
        AnimatorState st = ctrl.layers[0].stateMachine.defaultState;
        return st != null ? st.motion as AnimationClip : null;
    }

    private static void Key(AnimationClip clip, string path, string prop, float time, float value)
    {
        var b = EditorCurveBinding.FloatCurve(path, typeof(Transform), prop);
        AnimationCurve cu = AnimationUtility.GetEditorCurve(clip, b) ?? new AnimationCurve();
        Put(cu, time, value);
        AnimationUtility.SetEditorCurve(clip, b, cu);
    }

    private static void Put(AnimationCurve cu, float time, float value)
    {
        for (int i = 0; i < cu.length; i++)
            if (Mathf.Abs(cu[i].time - time) < 1e-4f) { cu.RemoveKey(i); break; }
        cu.AddKey(new Keyframe(time, value));
    }

    /// <summary>
    /// 🔴 **隣り合うキーのクォータニオンの符号を揃える。**
    /// これをしないと、同じ姿勢を表す2通りの表現（q と −q）が隣り合ったときに
    /// **遠回り（最大で逆回り）** してしまう。観点C が 3〜4m のずれとして計算した件の正体。
    /// </summary>
    private static void Align(AnimationClip clip)
    {
        var byPath = new Dictionary<string, AnimationCurve[]>();
        foreach (EditorCurveBinding b in AnimationUtility.GetCurveBindings(clip))
        {
            if (b.type != typeof(Transform)) continue;
            int idx = Index(b.propertyName);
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
                float dot = c[0][i].value * c[0][i - 1].value
                          + c[1][i].value * c[1][i - 1].value
                          + c[2][i].value * c[2][i - 1].value
                          + c[3][i].value * c[3][i - 1].value;
                if (dot >= 0f) continue;
                for (int k = 0; k < 4; k++)
                {
                    Keyframe kf = c[k][i];
                    kf.value = -kf.value;
                    c[k].MoveKey(i, kf);
                }
                changed = true;
            }
            if (!changed) continue;
            for (int k = 0; k < 4; k++)
                AnimationUtility.SetEditorCurve(
                    clip, EditorCurveBinding.FloatCurve(kv.Key, typeof(Transform), Prop(k)), c[k]);
        }
    }

    private static int Index(string prop)
    {
        if (prop == "m_LocalRotation.x") return 0;
        if (prop == "m_LocalRotation.y") return 1;
        if (prop == "m_LocalRotation.z") return 2;
        if (prop == "m_LocalRotation.w") return 3;
        return -1;
    }
    private static string Prop(int k)
    {
        return k == 0 ? "m_LocalRotation.x"
             : k == 1 ? "m_LocalRotation.y"
             : k == 2 ? "m_LocalRotation.z" : "m_LocalRotation.w";
    }

    private static void Save(AnimationClip clip)
    {
        EditorUtility.SetDirty(clip);
        AssetDatabase.SaveAssets();     // 🔴 押すたびにディスクへ。Unity を閉じても消えない
    }

    /// <summary>いま何枚入っているか。読み手が進捗を目で見られるように。</summary>
    public static string Status(AnimationClip clip)
    {
        var have = new List<string>();
        var times = new[] { TReady, TWind, THit, TBack };
        var names = new[] { "①構え", "②溜め", "③当たる", "④戻り" };
        EditorCurveBinding[] bs = AnimationUtility.GetCurveBindings(clip);
        for (int i = 0; i < times.Length; i++)
        {
            bool ok = false;
            foreach (EditorCurveBinding b in bs)
            {
                AnimationCurve cu = AnimationUtility.GetEditorCurve(clip, b);
                if (cu == null) continue;
                for (int k = 0; k < cu.length; k++)
                    if (Mathf.Abs(cu[k].time - times[i]) < 1e-4f) { ok = true; break; }
                if (ok) break;
            }
            have.Add((ok ? "✅ " : "・ ") + names[i]);
        }
        return "  いま入っている姿勢: " + string.Join(" / ", have.ToArray()) + "\n" +
               "  （4つ全部 ✅ になったら「Everheim ▸ 4. いまのクリップを技にする」）";
    }

    private static string Rel(Transform root, Transform t)
    {
        var p = new List<string>();
        while (t != null && t != root) { p.Insert(0, t.name); t = t.parent; }
        return string.Join("/", p.ToArray());
    }
}
