using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **調査専用**。メインメニューに出ている UI を1回だけログへ吐く。
    ///
    /// なぜ要るのか（2026-09-14）:
    ///   作者のメインメニューに `asdasdasdasd` と `Some text.`（11行）が表示され、
    ///   一番上の「ゲーム開始」が押せなくなっていた。
    ///   この文字列は **静的解析では見つからなかった**:
    ///     mod の dll 73本（ASCII / UTF-16）・BepInEx 配下ぜんぶ・ゲーム本体ぜんぶ・
    ///     dll の埋め込みリソース364個（うち AssetBundle 157個）を走査して **全部 0件**。
    ///   AssetBundle は LZ4 圧縮されていて中身に grep が届かないため、
    ///   **実際に画面へ出ている GameObject を見る以外に特定手段が無い**（[V-102]）。
    ///
    /// 何をするか:
    ///   FejdStartup（メインメニュー）の Start から2秒後に、画面上の
    ///   ①テキストを持つ要素 ②クリックを遮りうる要素 を階層パスつきで1回だけ吐く。
    ///
    /// 🔴 **読むだけ。何も書き換えない。** IL も触らないので、
    ///   [V-102追記] の「Harmony の曖昧一致」のような副作用は原理的に起きない。
    /// 🔴 **UnityEngine.UI も TextMeshPro も参照しない**（csproj を変えないため）。
    ///   テキストの取得は型名とリフレクションで行う。Valheim の UI は `Text` と
    ///   `TextMeshProUGUI` が混在しているので、**片方だけ見ると「見つからない」と誤診する。**
    ///
    /// 🔴 **これは使命②「空白期間の応急処置」。犯人が分かったら、このファイルごと退役させる。**
    /// </summary>
    [HarmonyPatch(typeof(FejdStartup), "Start")]
    public static class MenuDump
    {
        /// <summary>探している文字列。ここに引っかかったものは先頭に立てて目立たせる。</summary>
        private static readonly string[] Wanted = { "asdasd", "Some text", "sample text", "New Text" };

        /// <summary>1回の起動で1度だけ吐く。</summary>
        private static bool _done;

        private static void Postfix(FejdStartup __instance)
        {
            if (_done || __instance == null)
            {
                return;
            }
            _done = true;
            __instance.StartCoroutine(DumpLater());
        }

        private static IEnumerator DumpLater()
        {
            // 🔴 他の mod が UI を足し終えるのを待つ。すぐ吐くと「まだ無い」ものを見落とす。
            yield return new WaitForSeconds(2f);

            var suspects = new List<string>();
            var texts = new List<string>();
            var blockers = new List<string>();
            int scanned = 0;

            Transform[] all;
            try
            {
                all = UnityEngine.Object.FindObjectsOfType<Transform>();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Everheim] MenuDump: 走査に失敗した: " + e.Message);
                yield break;
            }

            foreach (Transform t in all)
            {
                if (t == null)
                {
                    continue;
                }
                scanned++;

                Component[] comps;
                try { comps = t.GetComponents<Component>(); }
                catch (Exception) { continue; }

                foreach (Component c in comps)
                {
                    if (c == null)
                    {
                        continue;   // スクリプトが壊れている枠。ここで落ちないようにする
                    }

                    Type ct = c.GetType();
                    string cn = ct.Name;

                    // ---- ① テキストを持つもの ----
                    if (cn == "Text" || cn == "TextMeshProUGUI" || cn == "TextMeshPro" || cn == "TMP_Text")
                    {
                        string s = ReadString(c, ct, "text");
                        if (!string.IsNullOrEmpty(s))
                        {
                            string line = Path(t) + "  [" + cn + "]  \"" + Clip(s, 60) + "\"";
                            if (IsWanted(s))
                            {
                                suspects.Add("🔴 " + line + "  " + Where(t));
                            }
                            else
                            {
                                texts.Add(line);
                            }
                        }
                    }

                    // ---- ② クリックを遮りうるもの ----
                    if (cn == "CanvasGroup")
                    {
                        object b = ReadValue(c, ct, "blocksRaycasts");
                        object i = ReadValue(c, ct, "interactable");
                        if (b is bool && (bool)b)
                        {
                            blockers.Add(Path(t) + "  [CanvasGroup blocksRaycasts=true interactable=" + i + "]  " + Where(t));
                        }
                    }
                    else if (cn == "Image" || cn == "RawImage")
                    {
                        object r = ReadValue(c, ct, "raycastTarget");
                        if (r is bool && (bool)r)
                        {
                            Vector2 size = SizeOf(t);
                            // 画面の3分の1より大きい透明板だけを疑う（普通のボタンの絵は除く）
                            if (size.x > Screen.width / 3f || size.y > Screen.height / 3f)
                            {
                                blockers.Add(Path(t) + "  [" + cn + " raycastTarget=true size=("
                                             + size.x.ToString("0") + "," + size.y.ToString("0") + ")]  " + Where(t));
                            }
                        }
                    }
                }
            }

            var sb = new StringBuilder();
            sb.Append("[Everheim] メインメニューの UI を調べた（Transform ").Append(scanned).Append(" 個）\n");

            sb.Append("  ── 探していた文字列（").Append(suspects.Count).Append(" 件）──\n");
            if (suspects.Count == 0)
            {
                sb.Append("    見つからなかった（asdasd / Some text / sample text / New Text）\n");
            }
            foreach (string s in suspects)
            {
                sb.Append("    ").Append(s).Append('\n');
            }

            sb.Append("  ── クリックを遮りうるもの（").Append(blockers.Count).Append(" 件）──\n");
            foreach (string s in blockers)
            {
                sb.Append("    ").Append(s).Append('\n');
            }

            sb.Append("  ── 画面に出ている文字（").Append(texts.Count).Append(" 件）──\n");
            foreach (string s in texts)
            {
                sb.Append("    ").Append(s).Append('\n');
            }

            Debug.Log(sb.ToString());
        }

        /// <summary>その GameObject がどの束に属するか（＝どの mod が作ったかの手がかり）。</summary>
        private static string Where(Transform t)
        {
            Transform root = t;
            while (root.parent != null)
            {
                root = root.parent;
            }
            string scene = "?";
            try { scene = root.gameObject.scene.name; }
            catch (Exception) { }
            return "(root=" + root.name + " scene=" + scene + " active=" + t.gameObject.activeInHierarchy + ")";
        }

        private static string Path(Transform t)
        {
            var parts = new List<string>();
            Transform cur = t;
            int guard = 0;
            while (cur != null && guard++ < 64)
            {
                parts.Insert(0, cur.name);
                cur = cur.parent;
            }
            return string.Join("/", parts.ToArray());
        }

        private static Vector2 SizeOf(Transform t)
        {
            // RectTransform を参照せずに大きさを取る（UI モジュールを参照しないため）
            object rect = ReadValue(t, t.GetType(), "rect");
            if (rect is Rect)
            {
                Rect r = (Rect)rect;
                return new Vector2(r.width, r.height);
            }
            return Vector2.zero;
        }

        private static bool IsWanted(string s)
        {
            foreach (string w in Wanted)
            {
                if (s.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static string ReadString(object o, Type t, string name)
        {
            return ReadValue(o, t, name) as string;
        }

        private static object ReadValue(object o, Type t, string name)
        {
            try
            {
                PropertyInfo p = t.GetProperty(name,
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (p != null && p.CanRead)
                {
                    return p.GetValue(o, null);
                }
                FieldInfo f = t.GetField(name,
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (f != null)
                {
                    return f.GetValue(o);
                }
            }
            catch (Exception)
            {
                // 壊れたコンポーネントや、取得時に例外を投げるプロパティがある。
                // ここで落とすと調査そのものが止まるので握りつぶす。
            }
            return null;
        }

        private static string Clip(string s, int n)
        {
            s = s.Replace("\n", "⏎").Replace("\r", "");
            return s.Length <= n ? s : s.Substring(0, n) + "…";
        }
    }
}
