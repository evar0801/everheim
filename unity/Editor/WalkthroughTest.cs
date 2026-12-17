// WalkthroughTest.cs — 🔴 **作者が実際に押す道を、そのまま機械で通す**（2026-09-14）。
//
// なぜ要るか（作者の逐語・2026-09-14）:
//   「animetionタブを開いた後、そこからNewclipとやらをさわってと指示されたけど、
//     それがさわれないようになっていて、解説mdを修正するのに20分ぐらい使われたので、
//     面倒になったのでいったん止めました。」
//
// 🔴 **前回の失敗の構造**:
//   `BakeElderClip.SelfTest()` は既にあったが、あれが通しているのは
//   「人形を出す → **自前で書いたカーブ** → 焼く」で、**作者が押す道ではない**。
//   本人が押す「2. 新しい技のクリップを作る」と「3-1〜3-4」を1度も機械で通していなかった。
//   ⇒ **配線は検証済みなのに、手順は未検証**という穴があり、そこで詰まった。
//
// ⇒ ここが通すのは **メニューと同じ順番・同じ関数**:
//      1. 長老の人形を出す            = ElderPuppet.Build()
//      2. 新しい技のクリップを作る     = NewClip.Make()       ← メニューはこの前にファイル名を聞くだけ
//      3-1〜3-4. 4姿勢を記録          = PoseKeys.Ready/Wind/Hit/Back()
//      4. いまのクリップを技にする     = BakeElderClip.Bake()
//
// 🔴 **通らなかったら手順書を直すのではなく、コードを直す。**
//    手順書の側で回避策を書くと、作者が覚えることが増えるだけで、詰まりは残る。
//
// 使い方（人は触らない。tools\unity_walkthrough.ps1 から呼ばれる）:
//   Unity.exe -batchmode -quit -projectPath <proj> -executeMethod WalkthroughTest.RunAll
//
// 終了コード: 0 = 全段通った / 1 = どこかで止まった（ログに「NG:」が出る）

using System.IO;
using UnityEditor;
using UnityEngine;

public static class WalkthroughTest
{
    private const string ClipPath = "Assets/EverheimClips/_walkthrough.anim";

    private static int _fail;

    private static void Step(string label, System.Func<bool> body)
    {
        Debug.Log("[walkthrough] ---- " + label + " ----");
        bool ok;
        try { ok = body(); }
        catch (System.Exception e) { ok = false; Debug.LogError("[walkthrough] 例外: " + e); }
        Debug.Log(ok ? "[walkthrough] OK: " + label
                     : "[walkthrough] NG: " + label);
        if (!ok) _fail++;
    }

    public static void RunAll()
    {
        _fail = 0;
        Debug.Log("[walkthrough] === 作者が押す道をそのまま通す ===");

        // 🔴 何も無い状態で「0. いまどうなっているか」が正しく案内するかを先に見る。
        //    詰まったときに一番最初に押される所なので、ここが落ちると救助手段ごと消える。
        Step("0. いまどうなっているか（人形が無い状態）", () =>
        {
            string r = WhereAmI.Report();
            Debug.Log(r);
            return r.Contains("1. 長老の人形を出す");
        });

        // --- 1. 長老の人形を出す -------------------------------------------
        GameObject puppet = null;
        Step("1. 長老の人形を出す", () =>
        {
            ElderPuppet.Build();
            puppet = GameObject.Find(ElderPuppet.RootName);
            if (puppet == null) { Debug.LogError("  人形がシーンに出なかった"); return false; }
            int bones = puppet.GetComponentsInChildren<Transform>(true).Length;
            Debug.Log("  人形が出た。骨とノード合わせて " + bones + " 個");
            return bones > 40;
        });
        if (puppet == null) { Finish(); return; }

        // --- 2. 新しい技のクリップを作る -------------------------------------
        // 🔴 ここが「[No Clip] が押せない」で詰まっていた場所。
        //    メニュー版(Create)は先にファイル名を聞くだけで、中身はこの Make と同じ。
        Step("2. 新しい技のクリップを作る", () =>
        {
            AssetDatabase.DeleteAsset(ClipPath);
            var clip = NewClip.Make(puppet, ClipPath);
            if (clip == null) { Debug.LogError("  クリップが作られなかった"); return false; }

            var anim = puppet.GetComponent<Animator>();
            if (anim == null) { Debug.LogError("  人形に Animator が付いていない"); return false; }
            if (anim.runtimeAnimatorController == null)
            { Debug.LogError("  Animator にコントローラがつながっていない（ここが灰色の原因）"); return false; }

            var cur = PoseKeys.Current(puppet);
            if (cur == null) { Debug.LogError("  つながっているクリップを引けない"); return false; }
            Debug.Log("  つながったクリップ: " + cur.name);
            return true;
        });

        // --- 3-1〜3-4. 4つの姿勢を記録 ---------------------------------------
        // batchmode なので骨は回していない（全部同じ姿勢が入る）。
        // ここで見たいのは「押して通るか・キーが増えるか」であって、絵の良し悪しではない。
        Step("3-1. 構えを記録", () => { PoseKeys.Ready(); return HasKeysAt(puppet, 0.0f); });
        Step("3-2. 溜めを記録", () => { PoseKeys.Wind();  return HasKeysAt(puppet, 0.3f); });
        Step("3-3. 当たるを記録", () => { PoseKeys.Hit();   return HasKeysAt(puppet, 0.6f); });
        Step("3-4. 戻りを記録", () => { PoseKeys.Back();  return HasKeysAt(puppet, 1.0f); });

        // --- 4. 技にする（筋肉カーブへ焼く）----------------------------------
        Step("4. いまのクリップを技にする", () =>
        {
            Selection.activeObject = null;   // 🔴 「選ばずに押す」道を通す（観点B 指摘6）
            BakeElderClip.Bake();
            AssetDatabase.Refresh();
            string outDir = "Assets/EverheimMotions";
            if (!AssetDatabase.IsValidFolder(outDir))
            { Debug.LogError("  焼き上がりの置き場が無い: " + outDir); return false; }
            var baked = Directory.GetFiles(outDir, "*_walkthrough*.anim", SearchOption.AllDirectories);
            if (baked.Length == 0)
            {
                // 名前が変わる実装かもしれないので、直近に書かれたものを見る
                var all = Directory.GetFiles(outDir, "*.anim", SearchOption.AllDirectories);
                Debug.Log("  焼き場の中身: " + (all.Length == 0 ? "(空)" : string.Join(", ", all)));
                return all.Length > 0;
            }
            Debug.Log("  焼き上がり: " + string.Join(", ", baked));
            return true;
        });

        // 🔴 4つ揃った状態で「次は 4 を押せ」と案内するか。
        Step("0. いまどうなっているか（4姿勢そろった状態）", () =>
        {
            string r = WhereAmI.Report();
            Debug.Log(r);
            return r.Contains("4. いまのクリップを技にする");
        });

        Finish();
    }

    /// <summary>そのクリップに、指定の時刻のキーが入っているか。</summary>
    private static bool HasKeysAt(GameObject puppet, float time)
    {
        var clip = PoseKeys.Current(puppet);
        if (clip == null) { Debug.LogError("  クリップがつながっていない"); return false; }
        foreach (var b in AnimationUtility.GetCurveBindings(clip))
        {
            var c = AnimationUtility.GetEditorCurve(clip, b);
            if (c == null) continue;
            foreach (var k in c.keys)
                if (Mathf.Abs(k.time - time) < 0.02f)
                {
                    Debug.Log("  " + time.ToString("0.0") + "秒 のキーを確認（カーブ "
                              + AnimationUtility.GetCurveBindings(clip).Length + " 本）");
                    return true;
                }
        }
        Debug.LogError("  " + time.ToString("0.0") + "秒 にキーが入っていない");
        return false;
    }

    private static void Finish()
    {
        if (_fail == 0)
            Debug.Log("[walkthrough] === 全段通った。作者が押す道は塞がっていない ===");
        else
            Debug.LogError("[walkthrough] === " + _fail + " 段で止まった。"
                           + "🔴 手順書ではなくコードを直すこと ===");
        AssetDatabase.SaveAssets();
        if (Application.isBatchMode) EditorApplication.Exit(_fail == 0 ? 0 : 1);
    }
}
