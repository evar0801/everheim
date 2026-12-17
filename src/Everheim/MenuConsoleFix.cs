using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// メインメニューで開発者コンソールが開いたままになっているとき、1回だけ閉じる。
    ///
    /// なぜ要るのか（2026-09-14 実測）:
    ///   メインメニューに `asdasdasdasd` と `Some text.`（11行）が出て、
    ///   一番上の「ゲーム開始」が押せなくなっていた。`MenuDump` で正体が分かった:
    ///
    ///     _Console(Clone)/Image/ConsoleInput/search  "asdasdasdasd"   ← 本人が打った検索文字列
    ///     _Console(Clone)/Image/Text                 "Some text."×11  ← バニラのプレースホルダ
    ///     _Console(Clone)/Image  [raycastTarget=true size=1920x740]   ← クリックを吸っていた犯人
    ///
    ///   🔴 **mod ではなくバニラのコンソール**だった。
    ///
    /// なぜ F5 で閉じられないのか（逆コンパイルで確認）:
    ///     Console.Update:
    ///       if (IsConsoleEnabled()) {                      ← ここが false だと
    ///           if (ZInput.GetButtonDown("Console") || ...) {
    ///               m_chatWindow.gameObject.SetActive(!activeSelf);   ← 到達しない
    ///           }
    ///       }
    ///   `Console.Awake` は `PlayerPrefs.GetInt("EnableConsole")` で有効かを決めるので、
    ///   **「無効なのに表示だけ残る」状態になると永久に閉じられない。**
    ///   しかも設定画面が別の例外（`Valheim.SettingsGui.GameplaySettings.Initialize`）で
    ///   開けないため、設定から直すこともできなかった。
    ///
    /// 🔴 **初版は失敗した**（2026-09-14 17:22）。待ち時間を10フレーム（約0.16秒）にしていたが、
    ///   `Console` の実体が生成されるのはもっと後で、`Console.instance` が null のまま
    ///   **黙って抜けていた**。しかも理由をログに出していなかったので、
    ///   ログを見ても「なぜ閉じなかったか」が分からなかった。
    ///   ⇒ **2秒待つ**（`MenuDump` が実際に見つけられているタイミングに合わせた）＋
    ///     **どの段階で何をしたか／できなかったかを必ず1行出す。**
    ///
    /// 🔴 **メインメニューのときだけ。** ゲーム中のコンソールには触らないので、
    ///   `devcommands` や `everheim_cast` はこれまで通り使える。
    ///
    /// 🔴 **メインメニューが出るたびに毎回走らせる**（2026-09-24）。
    ///   以前は起動して最初のメニューで1回だけ走る作りだった。サーバーへの接続に失敗して
    ///   メニューへ戻ると `_Console(Clone)` が作り直されて再び画面を覆い、
    ///   「接続に失敗しました」の OK まで押せなくなった（その2回目のメニューでは1行もログが出ていなかった）。
    ///   すでに閉じていれば「後始末は不要」と出して何もしないので、毎回走らせても害は無い。
    /// </summary>
    [HarmonyPatch(typeof(FejdStartup), "Start")]
    public static class MenuConsoleFix
    {
        private static void Postfix(FejdStartup __instance)
        {
            if (__instance == null)
            {
                return;
            }
            __instance.StartCoroutine(CloseLater());
        }

        private static IEnumerator CloseLater()
        {
            // 🔴 `Console` の実体が出来るまで待つ。初版は0.16秒で諦めて失敗した。
            //    MenuDump が 2 秒で確実に見つけているので、そこに合わせる。
            yield return new WaitForSeconds(2f);

            // ---- 零段目: コンソールを「有効」にする ----
            //   これは起動オプション `-console` がやっているのと**同じ関数**
            //   （`FejdStartup::ParseArguments` が `ldstr "-console"` → これを呼ぶ）。
            //   🔴 有効にしないと `Console.Update` が開閉判定に入らず、**F5 でも閉じられない**。
            //   ここで有効にしておけば、この後の自動クローズが効かなかった場合でも
            //   **作者が手で F5 を押して閉じられる**ようになる（詰みを構造的に解く）。
            try
            {
                Console.SetConsoleEnabledForThisSession();
                Log("この起動のあいだコンソールを有効にした（起動オプション -console と同じ扱い）");
            }
            catch (Exception e)
            {
                Log("有効化に失敗: " + e.Message);
            }

            // ---- 一段目: バニラの開閉とまったく同じ操作 ----
            //    窓（m_chatWindow）が取れて、閉じている（またはここで閉じた）なら、二段目は走らせない。
            RectTransform window = null;
            Console c = null;
            try { c = Console.instance; }
            catch (Exception e) { Log("Console.instance で例外: " + e.Message); }

            if (c != null)
            {
                RectTransform w = null;
                try { w = c.m_chatWindow; }
                catch (Exception e) { Log("m_chatWindow で例外: " + e.Message); }

                if (w == null)
                {
                    Log("m_chatWindow が null だった");
                }
                else
                {
                    window = w;
                    bool wasOpen = w.gameObject.activeSelf;
                    Log("m_chatWindow = " + PathOf(w.transform) + "  activeSelf=" + wasOpen
                        + "  コンソールの有効/無効=" + Enabled(c));
                    if (wasOpen)
                    {
                        w.gameObject.SetActive(false);
                        Log("✅ 一段目で閉じた（バニラの開閉と同じ操作）");
                    }
                }
            }
            else
            {
                Log("Console.instance が null だった（2秒待っても出来ていない）");
            }

            // ---- 二段目: それでも画面に残っているなら、ルートごと止める ----
            //    `m_chatWindow` が実際に画面を覆っている板と別だった場合の保険。
            //    🔴 メインメニューのシーンにある実体だけを対象にする。
            //    🔴 一段目で窓が取れて閉じているなら走らせない（2026-10-14）。
            //      `ShawCommandFix` で `Console.Awake` が最後まで走るようになり、ルート `_Console(Clone)` は
            //      画面を覆う板ではなく `Console` 本体になった。ルートは有効なのが正常で、止めると F5 も効かなくなる。
            yield return null;

            if (window != null && !window.gameObject.activeSelf)
            {
                Log("後始末は不要（一段目で m_chatWindow が閉じているのを確かめた。ルートの _Console(Clone) は Console 本体なので止めない）");
            }
            else
            {
                GameObject stray = FindStrayConsole();
                if (stray == null)
                {
                    Log("後始末は不要（メインメニューにコンソールは残っていない）");
                }
                else
                {
                    stray.SetActive(false);
                    Log("✅ 二段目で閉じた: " + PathOf(stray.transform)
                        + "（一段目の m_chatWindow では画面を覆う板が消えなかった）");
                }
            }

            // ---- 再確認: 閉じたあとにもう一度調べて、結果を必ず1行出す（2026-10-08） ----
            //    上の3つの行は「閉じる処理を呼んだ」印で、「メニューが操作できる」印ではない。
            //    1秒おいてから数え直す（何かが作り直して再び画面を覆った場合を、ここで拾う）。
            //    🔴 道具（tools/verify_client.py）は上の印から5秒後にクライアントを閉じる。待ちを5秒に近づけない。
            yield return new WaitForSeconds(1f);

            string example;
            int left = CountVisibleConsoleParts(out example);
            if (left == 0)
            {
                Log("再確認 OK: 閉じてから1秒後、コンソールの部品は画面に出ていない（0 個）");
            }
            else if (left < 0)
            {
                Log("再確認 NG: 数え直せなかった（FindObjectsOfType で例外）");
            }
            else
            {
                Log("再確認 NG: 閉じてから1秒後も、コンソールの部品が画面に出ている（" + left + " 個・例: " + example + "）");
            }
        }

        /// <summary>
        /// いま画面に出ているコンソールの部品を数える。数えられなかったら -1。
        ///   - `Console.instance` の窓（m_chatWindow）が取れるなら、その `Console` のルートは窓が開いているかだけで見る
        ///     （ルート `_Console(Clone)` は `Console` 本体なので、有効なのが正常・2026-10-14）。
        ///   - それ以外の、名前に `_Console` を含むルートは、下で画面に出ている部品（ルート自身を含む）を全部数える
        ///     （作り直された別の実体が画面を覆った場合をここで拾う）。
        /// `FindObjectsOfType` は非アクティブなものを返さないので、閉じていれば 0 になる。
        /// </summary>
        private static int CountVisibleConsoleParts(out string example)
        {
            example = "";
            int n = 0;
            Transform ownRoot = null;
            try
            {
                Console c = Console.instance;
                RectTransform w = c != null ? c.m_chatWindow : null;
                if (w != null)
                {
                    ownRoot = w.root;
                    if (w.gameObject.activeInHierarchy)
                    {
                        example = PathOf(w);
                        n++;
                    }
                }
            }
            catch (Exception) { ownRoot = null; }

            Transform[] all;
            try { all = UnityEngine.Object.FindObjectsOfType<Transform>(); }
            catch (Exception) { return -1; }

            foreach (Transform t in all)
            {
                if (t == null || !t.gameObject.activeInHierarchy)
                {
                    continue;
                }
                Transform root = t.root;
                if (root == null || root == ownRoot
                    || root.name.IndexOf("_Console", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                if (n == 0)
                {
                    example = PathOf(t);
                }
                n++;
            }
            return n;
        }

        /// <summary>メインメニューに残っている開発者コンソールの実体を探す。</summary>
        private static GameObject FindStrayConsole()
        {
            Transform[] all;
            try { all = UnityEngine.Object.FindObjectsOfType<Transform>(); }
            catch (Exception) { return null; }

            foreach (Transform t in all)
            {
                if (t == null || t.parent != null)
                {
                    continue;   // ルートだけ見る
                }
                if (!t.gameObject.activeInHierarchy)
                {
                    continue;
                }
                // `_Console(Clone)` という名前で出てくる（2026-09-14 実測）
                if (t.name.IndexOf("_Console", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return t.gameObject;
                }
            }
            return null;
        }

        private static string Enabled(Console c)
        {
            try { return c.IsConsoleEnabled().ToString(); }
            catch (Exception) { return "?"; }
        }

        private static string PathOf(Transform t)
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

        private static void Log(string s)
        {
            Debug.Log("[Everheim] メニューのコンソール: " + s);
        }
    }
}
