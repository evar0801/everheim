using System;
using System.IO;
using System.Reflection;
using BepInEx.Configuration;

namespace Everheim
{
    /// <summary>
    /// Everheim が抱えているデータファイルを、起動時にディスクへ書き出す。
    ///
    /// なぜ要るか（[V-010追記] / 作者の task1）:
    ///   ・EpicLoot の `patches/` の JSON は **サーバーからクライアントへ同期されない**
    ///     （FilePatching.cs にネットワーク関連のコードが1行も無いことを確認済み）。
    ///     放っておくと、バランス調整を直すたびに友人全員へ手配りになる。
    ///   ・Therzie 系の翻訳も `config/TherzieTranslations/` に置くローカルファイル方式。
    ///
    ///   → **どちらも dll の中に埋め込んでおいて、起動時に自分で置けばいい。**
    ///     こうすると配布物が「Everheim.dll 1枚」で済み、r2modman の更新にも乗る。
    ///     作者の「すべてを一つにまとめた下地」はこの形で満たす。
    ///
    /// 既定では **埋め込みと中身が違うときだけ上書きし、上書き前の中身を退避する**（[V-164] A2）。
    ///   以前は「既にあるファイルは触らない」だったが、それだと辞書を直して再ビルドしても
    ///   本番にも友人の PC にも新しい翻訳が届かなかった（[V-163追記] の別件）。
    ///   手で調整した内容は消えずに config/Everheim/installer_backup/ に残る。
    /// 🔴 旧キー Overwrite（本番は false）は残す。OverwritePolicy に Never / Always を明示したらそちらが勝つ。
    ///   旧キー true は、OverwritePolicy が既定（IfDifferent）のときだけ Always に格上げする。
    ///   旧キー false は「上書きしない」の意味では読まない（既に false が書かれている全員の cfg が
    ///   そのまま「上書きしない」で効いてしまい、翻訳が届かない元の問題が残るため）。
    ///   🔴 退避に失敗したファイルは上書きしない（手で直した内容を消さない約束を守る）。
    /// </summary>
    internal enum OverwritePolicy
    {
        IfDifferent,
        Never,
        Always,
    }

    internal static class DataInstallerConfig
    {
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> Overwrite;
        public static ConfigEntry<OverwritePolicy> Policy;
        public static ConfigEntry<bool> InstallEpicLootPatches;
        public static ConfigEntry<bool> InstallTherzieJapanese;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                "DataInstaller", "Enabled", true,
                "起動時に Everheim 同梱のデータファイル（EpicLoot パッチ・日本語翻訳）を配置する。");

            Overwrite = config.Bind(
                "DataInstaller", "Overwrite", false,
                "（旧設定）true で、OverwritePolicy が IfDifferent のときに限り常に上書きする。" +
                "OverwritePolicy に Never / Always を書いたらそちらが優先。false は何もしない。");

            Policy = config.Bind(
                "DataInstaller", "OverwritePolicy", OverwritePolicy.IfDifferent,
                "既にあるファイルの扱い。IfDifferent＝埋め込みと中身が違えば上書き（上書き前は " +
                "config/Everheim/installer_backup/ へ退避）／Never＝触らない／Always＝旧設定の互換用で IfDifferent と同じ動き" +
                "（同じ中身を書き直す意味は無い・退避に失敗したファイルは上書きしない）。");

            InstallEpicLootPatches = config.Bind(
                "DataInstaller", "InstallEpicLootPatches", true,
                "EpicLoot のバランス調整パッチを config/EpicLoot/patches/Everheim/ へ置く。" +
                "🔴 EpicLoot 側で『Always Refresh Core Configs = true』にしないとパッチは適用されない。");

            InstallTherzieJapanese = config.Bind(
                "DataInstaller", "InstallTherzieJapanese", true,
                "Therzie 系 mod の日本語訳を config/TherzieTranslations/ へ置く。");
        }
    }

    internal static class DataInstaller
    {
        // 埋め込みリソース名の接頭辞。csproj の LogicalName と揃える。
        private const string EpicLootPrefix = "Everheim.data.epicloot.";
        private const string TherziePrefix = "Everheim.data.therzie.";

        private static string _backupRoot;

        public static void InstallAll(string configRoot)
        {
            if (!DataInstallerConfig.Enabled.Value)
            {
                return;
            }

            // 🔴 退避先の拡張子は .yml / .json にしない（Monstrum などは BepInEx 以下を再帰で
            //    `<Mod>.*.yml` を探し、先に見つかった方を使う＝退避したものが勝ってしまう）。
            if (string.IsNullOrEmpty(configRoot) || !Directory.Exists(configRoot))
            {
                Plugin.Log.LogWarning(
                    $"[Everheim/データ配置] config フォルダが見つからない: {configRoot}");
                return;
            }
            _backupRoot = Path.Combine(configRoot, Path.Combine("Everheim", "installer_backup"));

            if (DataInstallerConfig.InstallEpicLootPatches.Value)
            {
                // EpicLoot 本体が入っていない環境では patches フォルダごと作らない。
                string epicLootDir = Path.Combine(configRoot, "EpicLoot");
                if (Directory.Exists(epicLootDir))
                {
                    string target = Path.Combine(epicLootDir, Path.Combine("patches", "Everheim"));
                    ExtractByPrefix(EpicLootPrefix, target, flatten: true);
                }
                else
                {
                    Plugin.Log.LogInfo(
                        "[Everheim/データ配置] EpicLoot が見つからないのでパッチは置かない。");
                }
            }

            if (DataInstallerConfig.InstallTherzieJapanese.Value)
            {
                // Therzie 系は config/TherzieTranslations/<Mod>/<Mod>.Japanese.yml。
                // リソース名に mod 名が入っているので、そこからサブフォルダを復元する。
                string target = Path.Combine(configRoot, "TherzieTranslations");
                ExtractByPrefix(TherziePrefix, target, flatten: false);
            }
        }

        /// <summary>
        /// 接頭辞に一致する埋め込みリソースを取り出して書き出す。
        /// flatten=false のときは、リソース名の「Mod名.ファイル名」からサブフォルダを作る。
        /// </summary>
        private static void ExtractByPrefix(string prefix, string targetDir, bool flatten)
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            int written = 0;
            int skipped = 0;
            int unchanged = 0;
            int backupFailed = 0;
            OverwritePolicy policy = DataInstallerConfig.Policy.Value;
            if (policy == OverwritePolicy.IfDifferent && DataInstallerConfig.Overwrite.Value)
            {
                policy = OverwritePolicy.Always;
            }

            foreach (string resourceName in assembly.GetManifestResourceNames())
            {
                if (!resourceName.StartsWith(prefix, StringComparison.Ordinal))
                {
                    continue;
                }

                string remainder = resourceName.Substring(prefix.Length);
                string outputPath = flatten
                    ? Path.Combine(targetDir, remainder)
                    : Path.Combine(targetDir, SplitModFolder(remainder));

                try
                {
                    byte[] embedded = ReadResource(assembly, resourceName);
                    if (embedded == null)
                    {
                        continue;
                    }

                    if (File.Exists(outputPath))
                    {
                        if (policy == OverwritePolicy.Never)
                        {
                            skipped++;
                            continue;
                        }
                        byte[] onDisk = File.ReadAllBytes(outputPath);
                        if (SameBytes(onDisk, embedded))
                        {
                            unchanged++;
                            continue;
                        }
                        if (!Backup(outputPath, targetDir, onDisk))
                        {
                            backupFailed++;
                            continue;   // 退避できないなら上書きしない
                        }
                    }

                    string directory = Path.GetDirectoryName(outputPath);
                    if (!string.IsNullOrEmpty(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }
                    File.WriteAllBytes(outputPath, embedded);

                    written++;
                }
                catch (Exception exception)
                {
                    // 1つ失敗しても残りは置きたいので、握って次へ進む。
                    Plugin.Log.LogWarning(
                        $"[Everheim/データ配置] 書き出しに失敗: {outputPath} — {exception.Message}");
                }
            }

            if (written > 0 || skipped > 0 || unchanged > 0 || backupFailed > 0)
            {
                Plugin.Log.LogInfo(
                    $"[Everheim/データ配置] {targetDir}: {written} 件を配置・{unchanged} 件は同じ内容" +
                    (skipped > 0 ? $"・{skipped} 件は既存のため触らず（OverwritePolicy={policy}）" : string.Empty) +
                    (backupFailed > 0 ? $"・{backupFailed} 件は退避に失敗したので上書きせず" : string.Empty));
            }
        }

        private static byte[] ReadResource(Assembly assembly, string resourceName)
        {
            using (Stream source = assembly.GetManifestResourceStream(resourceName))
            {
                if (source == null)
                {
                    return null;
                }
                using (var buffer = new MemoryStream())
                {
                    source.CopyTo(buffer);
                    return buffer.ToArray();
                }
            }
        }

        private static bool SameBytes(byte[] a, byte[] b)
        {
            if (a.Length != b.Length)
            {
                return false;
            }
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// 上書き前の中身を config/Everheim/installer_backup/&lt;時刻&gt;/&lt;相対パス&gt;.prev に残す。
        /// 拡張子を .prev にするのは、翻訳を再帰で探す mod に拾わせないため。
        /// </summary>
        private static bool Backup(string outputPath, string targetDir, byte[] onDisk)
        {
            try
            {
                string relative = outputPath.Substring(targetDir.Length).TrimStart('\\', '/');
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string backupPath = Path.Combine(
                    Path.Combine(_backupRoot, Path.Combine(stamp, Path.GetFileName(targetDir))),
                    relative + ".prev");
                Directory.CreateDirectory(Path.GetDirectoryName(backupPath));
                File.WriteAllBytes(backupPath, onDisk);
                return true;
            }
            catch (Exception exception)
            {
                Plugin.Log.LogWarning(
                    $"[Everheim/データ配置] 退避に失敗したので上書きしない: {outputPath} — {exception.Message}");
                return false;
            }
        }

        /// <summary>
        /// "Armory.Japanese.yml" → "Armory\Armory.Japanese.yml"。
        /// Therzie は mod 名のフォルダの下に、mod 名で始まるファイルを置く構造なので、
        /// ファイル名の先頭（最初のドットまで）がそのままフォルダ名になる。
        /// </summary>
        private static string SplitModFolder(string fileName)
        {
            int dot = fileName.IndexOf('.');
            if (dot <= 0)
            {
                return fileName;
            }
            return Path.Combine(fileName.Substring(0, dot), fileName);
        }
    }
}
