using System;
using System.IO;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 106_Replace の EpicLoot_Balanced — JewelHeim-EpicLoot_Balanced 1.1.2（Thunderstore で非推奨）を外し、EpicLoot の調整を Everheim だけにする（2026-11-18）。
    ///
    /// 作者の言葉（逐語）:「…しかも重複無くなるし、epiclootに変な調整を施していないのかが気になりすぎる。
    ///   上四本はへいれつせっしょんにまわし、実装が出来たら元mod排除しよう。」
    ///   中身を見せたあと:「完璧なコードを目指したいな。正直調整modはEverheimだけで十分。…確実なのは、古いのはいらない。
    ///   良い要素があったらそれだけコードとして抽出しよう。」
    ///
    /// 元の mod の中身: dll は無い。`config/EpicLoot/patches/MajesticBalances_2.0/` に JSON パッチ16本（400件）。
    ///   EpicLoot 0.11.4 向けに書かれていて、今の 0.15.6 ではボスのシャードストーン・ルーン・古代の等級などを上書きで壊していた。
    ///   全件の表は patches/EpicLoot_Balancedの中身_20261118.md。
    /// こちら: 土台は EpicLoot 0.15.6 の素の値。抜き出した良い要素と作者の調整は patches/Everheim/ の
    ///   Everheim_MagicEffects_Balance.json・Everheim_AdventureData_Balance.json・Everheim_LootTables_Balance.json・
    ///   Everheim_EnchantingUpgrades_MeadowsOpen.json（ルーン・保管も最初から開ける）。
    ///
    /// 🔴 EpicLoot の patches は友人の PC にも置かれ、サーバーから同期されない（DataInstaller.cs）。
    ///   Majestic のフォルダが残った PC だけ別のバランスになるので、切り替えが true なら起動時に
    ///   config/Everheim/installer_backup/ へ移す（消さない・戻せる）。r2modman から mod を外した後は、もともと無い。
    ///   PatchAll の中の Prepare で動かすので、EpicLoot がパッチを読む前に間に合う（Everheim は EpicLoot より先に読まれる＝GuaranteedEnchant.cs の注記）。
    /// </summary>
    internal static class ReplaceEpicLootBalanced
    {
        internal const string OriginalFolder = "MajesticBalances_2.0";
        internal const string OldCopyPrefix = "Everheim_Majestic_";   // 2026-11-18 の途中の版で置いていた写し（もう使わない）

        internal static string PatchesDir => Path.Combine(BepInEx.Paths.ConfigPath, Path.Combine("EpicLoot", "patches"));

        internal static bool Active
        {
            get
            {
                Replace.Ensure();
                return Replace.EpicLootBalanced != null && Replace.EpicLootBalanced.Value;
            }
        }

        /// <summary>Majestic のフォルダを退避する。移した先を返す（無ければ null）。</summary>
        internal static string SetAsideOriginal()
        {
            string src = Path.Combine(PatchesDir, OriginalFolder);
            if (!Directory.Exists(src)) return null;
            string root = Path.Combine(BepInEx.Paths.ConfigPath, Path.Combine("Everheim", "installer_backup"));
            Directory.CreateDirectory(root);
            string dst = Path.Combine(root, OriginalFolder + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            Directory.Move(src, dst);
            return dst;
        }

        /// <summary>途中の版で置いた写しを消す（中身は Majestic と同じ。dll にはもう入っていない）。</summary>
        internal static int SweepOldCopies()
        {
            string dir = Path.Combine(PatchesDir, "Everheim");
            if (!Directory.Exists(dir)) return 0;
            int n = 0;
            foreach (string f in Directory.GetFiles(dir, OldCopyPrefix + "*.json"))
            {
                try { File.Delete(f); n++; }
                catch (Exception e) { Plugin.Log.LogWarning("[Everheim/置き換え] 古い写しを消せない: " + Path.GetFileName(f) + " " + e.Message); }
            }
            return n;
        }

        /// <summary>PatchAll の中で1回だけ呼ばれる（Prepare が false なのでパッチそのものは当てない）。</summary>
        [HarmonyPatch(typeof(FejdStartup), "Awake")]
        public static class ReplaceEpicLootBalanced_Guard
        {
            private static bool Prepare()
            {
                try
                {
                    if (!Directory.Exists(PatchesDir)) return false;   // EpicLoot が無い
                    int old = SweepOldCopies();
                    if (!Active)
                    {
                        Plugin.Log.LogInfo("[Everheim/置き換え] EpicLoot_Balanced: 切り替えが false なので、" + OriginalFolder + " には触らない。");
                        return false;
                    }
                    string moved = SetAsideOriginal();
                    Plugin.Log.LogInfo("[Everheim/置き換え] EpicLoot_Balanced: "
                        + (moved != null ? OriginalFolder + " を " + moved + " へ移した" : OriginalFolder + " は無い")
                        + "（EpicLoot の調整は Everheim のパッチだけ" + (old > 0 ? "・古い写し " + old + " 本を消した" : "") + "）。");
                }
                catch (Exception e) { Plugin.Log.LogWarning("[Everheim/置き換え] EpicLoot_Balanced の退避で落ちた: " + e.Message); }
                return false;
            }
        }
    }
}
