using System;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// `Shawesome-Shawesomes_Divine_Armaments` 5.0.4 が `Terminal.Awake` に当てている後置き
    /// （`RegisterShawCommands.Postfix`）を、最初の `Console` が作られる前に Harmony から外す。
    ///
    /// なぜ要るのか（DECISIONS「`ConsoleCommand` の例外の出どころは Shawesome」の節・2026-10-14 に IL で確認）:
    ///   その後置きは 1.0 より前の形（12引数）の `ConsoleCommand..ctor` を呼ぶので、
    ///   1.0 では `MissingMethodException` で落ちる。例外は `Terminal.Awake` から呼び出し元へ抜け、
    ///   `Console.Awake` と `Chat.Awake` の残り（`Console.m_instance`・`Chat.m_instance`・チャットの RPC 登録・
    ///   他 mod の後置き）が丸ごと飛ぶ。登録していたコマンドは `list_status`（デバッグ用）1つだけで、
    ///   それは今も効いていないので、外して失うものは無い。
    ///
    /// いつ外すか:
    ///   専用サーバーのログで、最初の `Console` は `FejdStartup.Awake` の中の `Instantiate` で作られている
    ///   （`server\logs\everheim_20261014_194004.log` 273行のスタック）。その時点で全 mod の Awake は済んでいる
    ///   （例外が Shawesome の後置きから出ている＝もう当たっている）。だから `FejdStartup.Awake` の前置きで外す。
    ///
    /// 🔴 退役条件: Shawesome が 1.0 対応版（13引数の `ConsoleCommand` を呼ぶ版）を出したら、このファイルを消す。
    ///   2026-10-14 時点で Thunderstore の最新は 5.0.4（入れているものと同じ）で、パッケージは非推奨。来ない見込み。
    ///   新しい版が入ったら、このモジュールは「後置きが見つからない」と1行出して何もしない（害は無い）。
    /// </summary>
    internal static class ShawCommandFixConfig
    {
        private const string Section = "91_ShawCommandFix";

        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "Shawesome の神器 mod が Terminal.Awake に当てている後置き（1.0 で落ちる）を起動時に外す。"
                + "false なら外さない（コンソールとチャットの初期化が途中で止まったままになる）。");
        }
    }

    [HarmonyPatch(typeof(FejdStartup), "Awake")]
    internal static class ShawCommandFix
    {
        /// <summary>`Type.FullName` での名前（入れ子は `+`）。</summary>
        public const string PatchTypeName = "Shawesomes_Divine_Armaments.Shawesomes_Divine_Armaments+RegisterShawCommands";
        private const string AssemblyName = "Shawesomes_Divine_Armaments";

        private static bool _done;

        // 🔴 Priority を最高にして、ほかの前置きより先に走らせる（`Console` を作るのは本体のほうだが、念のため）。
        [HarmonyPriority(Priority.First)]
        private static void Prefix()
        {
            // メインメニューへ戻るたびに `FejdStartup.Awake` は走り直す。外すのは最初の1回だけ。
            if (_done)
            {
                return;
            }
            _done = true;

            if (ShawCommandFixConfig.Enabled == null || !ShawCommandFixConfig.Enabled.Value)
            {
                Log("設定で無効（91_ShawCommandFix.Enabled = false）なので外さない");
                return;
            }

            try
            {
                Run();
            }
            catch (Exception e)
            {
                Log("外せなかった（例外）: " + e.GetType().Name + ": " + e.Message);
            }
        }

        private static void Run()
        {
            Type patchType = FindPatchType();
            if (patchType == null)
            {
                Log("Shawesome の神器 mod（" + AssemblyName + "）が読み込まれていないので何もしない");
                return;
            }

            MethodInfo target = AccessTools.Method(typeof(Terminal), "Awake");
            if (target == null)
            {
                Log("外せなかった: Terminal.Awake が見つからない");
                return;
            }

            Patches info = Harmony.GetPatchInfo(target);
            if (info == null)
            {
                Log("外せなかった: Terminal.Awake にパッチが1つも当たっていない（Shawesome の後置きも無い）");
                return;
            }

            int removed = 0;
            foreach (Patch p in info.Postfixes)
            {
                if (p == null || p.PatchMethod == null || p.PatchMethod.DeclaringType != patchType)
                {
                    continue;
                }
                // 持ち主の Harmony でなくても、パッチのメソッドを名指しすれば外せる。
                new Harmony(p.owner).Unpatch(target, p.PatchMethod);
                removed++;
            }

            if (removed == 0)
            {
                Log("外せなかった: Terminal.Awake の後置きに " + PatchTypeName + " が無い（版が変わった？ 退役を検討）");
                return;
            }

            // 外した後に数え直す。呼んだことではなく、消えたことを確かめる。
            int left = 0;
            Patches after = Harmony.GetPatchInfo(target);
            if (after != null)
            {
                foreach (Patch p in after.Postfixes)
                {
                    if (p != null && p.PatchMethod != null && p.PatchMethod.DeclaringType == patchType)
                    {
                        left++;
                    }
                }
            }

            if (left == 0)
            {
                Log("✅ 外した: Terminal.Awake の後置き " + PatchTypeName + ".Postfix（" + removed + " 件・残り0件）。"
                    + "1.0 で無い形の ConsoleCommand を呼んで Console.Awake / Chat.Awake を途中で止めていたもの");
            }
            else
            {
                Log("外せなかった: Unpatch を呼んだのに " + left + " 件残っている");
            }
        }

        private static Type FindPatchType()
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a == null || a.GetName().Name != AssemblyName)
                {
                    continue;
                }
                Type t = a.GetType(PatchTypeName, false);
                if (t != null)
                {
                    return t;
                }
            }
            return null;
        }

        private static void Log(string s)
        {
            Debug.Log("[Everheim] Shawesome のコマンド: " + s);
        }
    }
}
