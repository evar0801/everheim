// ExplainBone.cs — 🔴 **いま選んでいる骨が何なのかを、その場で説明する**（2026-09-15）。
//
// なぜ要るか（作者の逐語・2026-09-15）:
//   「自分で作り方を知ってからあなたにサポートしてもらうのが最適解なのに、
//     知ることすらままならないので困っている」
//   「ボーンの動かし方が分からない」
//
// 🔴 **手順書は「この骨をこの数字にしろ」しか言わない。** それは1本目しか助けない。
//   2本目を自分で作るには「この骨を回すと何が動くのか」を**自分で確かめられる**必要がある。
//   ⇒ 読む教材ではなく、**押すと返ってくるもの**を置く。
//     選ぶ → 押す → 「この骨はここ。回すとこれがついてくる。前後は赤い輪」が出る。
//
// 🔴 ここで説明するのは**この人形の実物**であって、一般論ではない。
//   骨の名前も親子関係も実際に読んで出しているので、**手順書と食い違いようがない**
//   （説明が間違っている、という問題の構造的な対策）。
//
// 使い方: Hierarchy で骨を1つ選んで → `Everheim ▸ 6. いま選んでいる骨を説明する`

using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class ExplainBone
{
    [MenuItem("Everheim/6. いま選んでいる骨を説明する", false, 50)]
    public static void Explain()
    {
        var go = Selection.activeGameObject;
        if (go == null)
        {
            EditorUtility.DisplayDialog("Everheim",
                "骨が選ばれていません。\n\n" +
                "Hierarchy（左）の検索窓に骨の名前を入れて、1つクリックしてから押してください。\n" +
                "例: r_leg1 / spine1 / head", "はい");
            return;
        }

        var puppet = GameObject.Find(ElderPuppet.RootName);
        var sb = new StringBuilder();
        sb.AppendLine("=== Everheim: 「" + go.name + "」の説明 ===");

        // --- これは骨か、見た目の棒か -----------------------------------------
        if (go.name.StartsWith("_bone"))
        {
            sb.AppendLine("  🔴 これは**見た目の棒**です。動かしても意味がありません。");
            sb.AppendLine("     骨は Hierarchy の検索窓から名前で選んでください（r_leg1 など）。");
            Debug.Log(sb.ToString());
            return;
        }

        // --- 場所 -------------------------------------------------------------
        if (puppet != null)
        {
            Vector3 p = go.transform.position - puppet.transform.position;
            sb.AppendLine("  場所     : 高さ " + p.y.ToString("0.00") + "m / 前へ " + p.z.ToString("0.00") +
                          "m / 右へ " + p.x.ToString("0.00") + "m（人形の足元から見て）");
        }

        // --- 親 ---------------------------------------------------------------
        Transform par = go.transform.parent;
        sb.AppendLine("  親       : " + (par == null ? "（無し）" : par.name) +
                      (par != null ? "  ← 🔴 **親を回すと、この骨も一緒に動きます**" : ""));

        // --- 子（この骨を回すと付いてくるもの）----------------------------------
        var kids = new List<string>();
        Collect(go.transform, kids, 0);
        if (kids.Count == 0)
        {
            sb.AppendLine("  ついてくる: （無し）＝ この骨は端です");
        }
        else
        {
            sb.AppendLine("  ついてくる: " + kids.Count + " 本 — " + string.Join(", ", kids.ToArray()));
            sb.AppendLine("             🔴 **この骨を回すと、上の骨が全部いっしょに動きます。**");
            sb.AppendLine("             だから**根元（体に近い方）から先に決める**と早いです。");
        }

        // --- いまの角度 --------------------------------------------------------
        Vector3 e = go.transform.localEulerAngles;
        sb.AppendLine("  いまの角度: X " + e.x.ToString("0.0") + " / Y " + e.y.ToString("0.0") +
                      " / Z " + e.z.ToString("0.0") + "（Inspector の Rotation と同じ値）");

        // --- どの輪が何か ------------------------------------------------------
        sb.AppendLine();
        sb.AppendLine("  ── Scene ビューで回すとき ──");
        sb.AppendLine("   🔴 まず上部の `Local ▾` を **`Global`** にする。");
        sb.AppendLine("      （`Local` だと骨の素の向きが斜めなので、赤い輪が前後にならない）");
        sb.AppendLine("   🔴 **赤（X）= 前後に振る** ← 蹴り・振り下ろしはこれだけ使う");
        sb.AppendLine("      緑（Y）= ひねる   青（Z）= 左右に開く");
        sb.AppendLine("   Inspector の Rotation に直接打ってもよい（そちらは Local の値）。");

        // --- この骨の役どころ --------------------------------------------------
        string role = Role(go.name);
        if (role != null)
        {
            sb.AppendLine();
            sb.AppendLine("  ── この骨の役どころ ──");
            sb.AppendLine("   " + role);
        }

        Debug.Log(sb.ToString());
    }

    private static void Collect(Transform t, List<string> into, int depth)
    {
        if (depth > 6) return;
        for (int i = 0; i < t.childCount; i++)
        {
            Transform c = t.GetChild(i);
            if (c.name.StartsWith("_bone")) continue;
            into.Add(c.name);
            Collect(c, into, depth + 1);
        }
    }

    /// <summary>
    /// 実測（背丈 9.46m・正面 +Z・右手側 +X。[V-096追記]）を前提にした、骨の役どころ。
    /// 🔴 ここだけは人が書いた説明なので、**実物と食い違ったら実物が正しい**。
    /// </summary>
    private static string Role(string name)
    {
        switch (name)
        {
            case "root":     return "腰。ここを回すと**全身が傾く**。大きく前のめりにしたいときだけ触る。";
            case "spine1":   return "腰のすぐ上。前傾・のけぞりの主役。**蹴りでは反動としてここを使う**。";
            case "spine2":
            case "spine3":   return "背中の上の方。spine1 で足りないときに足す。単独では効きが薄い。";
            case "head":     return "頭。当たり判定には関係しないが、**向いている方向で迫力が変わる**。";
            case "r_leg1":   return "右の腿。**蹴りの主役**。ここで足全体の振り上げを作る。";
            case "r_leg2":   return "右のすね。腿のあとに曲げ伸ばしを足すと「溜めて伸ばす」が出る。";
            case "r_foot":   return "右足首。最後の微調整。ここだけで動きは作れない。";
            case "l_leg1":
            case "l_leg2":
            case "l_foot":   return "左足＝**軸足**。🔴 通して動かさないのが基本（動かすと浮いて見える）。";
            case "r_arm1":   return "右の上腕。**叩き・薙ぎ払いの主役**。";
            case "r_arm2":   return "右の前腕。溜めで畳んで、当たる瞬間に伸ばすと重く見える。";
            case "r_hand":   return "右手。最後の微調整。";
            case "l_arm1":
            case "l_arm2":
            case "l_hand":   return "左腕。片手技では**反対に振る**と体が回って見える。";
            case "r_shoulder":
            case "l_shoulder": return "肩。腕の付け根。ここを動かすと腕全体が付いてくる。";
            default:         return null;
        }
    }
}
