// WhereAmI.cs — 🔴 **いつでも押せる「いまどうなっているか」**（2026-09-14）。
//
// なぜ要るか（作者の逐語）:
//   「随時分からないところをあなたがすぐ教えてくれる環境を整えてから挑みたいです。」
//
// 🔴 **Claude に聞きに来なくても済むようにするのが答え。**
//   Unity を触っている間、作者は Claude の画面を見ていない。
//   「聞けば答える」では、聞くために手を止めて画面を移る必要がある＝それ自体が詰まり。
//   ⇒ **詰まったその場で、Unity の中で答えが出る**ようにする。
//
// 既存の `PoseKeys.Status()` は**記録した瞬間にしかログに出ない**ので、
//   ・久しぶりに開いたとき
//   ・どこまでやったか忘れたとき
//   ・押したのに何も起きないとき
// には使えなかった。ここはいつ押してもよい。
//
// 🔴 出すのは「状態」だけでなく **「次に押すもの」** まで。
//   状態だけ出しても、そこから何をすべきかを毎回考えるのは本人の負担になる。

using System.Text;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

public static class WhereAmI
{
    [MenuItem("Everheim/0. いまどうなっているか", false, 0)]
    public static void Show()
    {
        Debug.Log(Report());
    }

    public static string Report()
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== Everheim: いまどうなっているか ===");

        // --- 人形 -----------------------------------------------------------
        var puppet = GameObject.Find(ElderPuppet.RootName);
        if (puppet == null)
        {
            sb.AppendLine("  人形     : ・ まだシーンに居ません");
            sb.AppendLine();
            sb.AppendLine("  🔴 次に押すのは → Everheim ▸ 1. 長老の人形を出す");
            return sb.ToString();
        }
        int bones = puppet.GetComponentsInChildren<Transform>(true).Length;
        sb.AppendLine("  人形     : ✅ 居ます（骨とノード " + bones + " 個）");

        // --- 録れる状態か ---------------------------------------------------
        var anim = puppet.GetComponent<Animator>();
        if (anim == null || anim.runtimeAnimatorController == null)
        {
            sb.AppendLine("  つながり : ・ 切れています（この状態だと 3-1〜3-4 を押しても何も起きません）");
            sb.AppendLine();
            var ctrl = AssetDatabase.LoadAssetAtPath<AnimatorController>(NewClip.CtrlPath);
            if (ctrl != null)
            {
                sb.AppendLine("  🔴 技のクリップは前に作ってあります。中身は消えていません。");
                sb.AppendLine("  🔴 次に押すのは → Everheim ▸ 録画をつなぎ直す");
            }
            else
            {
                sb.AppendLine("  🔴 次に押すのは → Everheim ▸ 2. 新しい技のクリップを作る");
            }
            return sb.ToString();
        }

        var clip = PoseKeys.Current(puppet);
        if (clip == null)
        {
            sb.AppendLine("  つながり : ・ コントローラはあるがクリップが引けません");
            sb.AppendLine();
            sb.AppendLine("  🔴 次に押すのは → Everheim ▸ 2. 新しい技のクリップを作る");
            return sb.ToString();
        }
        sb.AppendLine("  作業中の技: ✅ " + clip.name);

        // --- 4姿勢のどこまで入ったか ----------------------------------------
        bool[] have = Have(clip);
        string[] names = { "①構え(0.0s)", "②溜め(0.3s)", "③当たる(0.6s)", "④戻り(1.0s)" };
        var line = new StringBuilder("  置いた姿勢: ");
        for (int i = 0; i < 4; i++) line.Append(have[i] ? "✅ " : "・ ").Append(names[i]).Append("  ");
        sb.AppendLine(line.ToString());

        int next = -1;
        for (int i = 0; i < 4; i++) if (!have[i]) { next = i; break; }
        sb.AppendLine();
        if (next < 0)
        {
            sb.AppendLine("  🔴 4つ揃いました。次に押すのは → Everheim ▸ 4. いまのクリップを技にする");
        }
        else
        {
            sb.AppendLine("  🔴 次にやるのは → 骨を回してから  Everheim ▸ 3-" + (next + 1) + "  を押す");
            sb.AppendLine("     ・骨は Hierarchy（左）の検索窓から選ぶ。Scene の箱（_bone…）は見た目だけ");
            sb.AppendLine("     ・回す前に Scene ビュー上の `Local` を `Global` にする（赤い輪＝前後）");
            sb.AppendLine("     ・位置ではなく回転を触る。指の骨は無視してよい");
        }

        // --- よくある「押したのに何も起きない」への先回り --------------------
        sb.AppendLine();
        sb.AppendLine("  ── 押したのに何も起きないときの見どころ ──");
        sb.AppendLine("   ・Animation ウィンドウの [No Clip] は **触らなくていい**（灰色で正常）");
        sb.AppendLine("   ・Everheim ▸ 開発用 ▸ … は昔の実験用。押さなくてよい");
        sb.AppendLine("   ・人形を作り直しても、置いた姿勢は消えない（つなぎ直せば戻る）");
        sb.AppendLine("   ・それでも分からなければ、このログをそのまま Claude に貼る");

        return sb.ToString();
    }

    private static bool[] Have(AnimationClip clip)
    {
        float[] times = { 0.0f, 0.3f, 0.6f, 1.0f };
        var got = new bool[4];
        EditorCurveBinding[] bs = AnimationUtility.GetCurveBindings(clip);
        foreach (EditorCurveBinding b in bs)
        {
            AnimationCurve cu = AnimationUtility.GetEditorCurve(clip, b);
            if (cu == null) continue;
            for (int k = 0; k < cu.length; k++)
                for (int i = 0; i < 4; i++)
                    if (Mathf.Abs(cu[k].time - times[i]) < 0.02f) got[i] = true;
        }
        return got;
    }
}
