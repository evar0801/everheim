using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Everheim.Loader
{
    /// <summary>配る中身の1ファイル。</summary>
    internal sealed class ReleaseFile
    {
        public string Kind;    // everheim / vnei / loader / config / install / updater（導入の道具 install.ps1）
        public string Sha256;  // 小文字16進
        public long Size;
        public string Path;    // files/ からの相対（'/' 区切り）。例 plugins/Everheim.dll・config/evar.everheim.cfg
    }

    /// <summary>
    /// 版の目録（manifest.txt）。tools/release.py が書き、秘密の鍵で署名する（manifest.sig）。
    /// 形式は1行1項目のタブ区切り（JSON の読み手を持ち込まないため）:
    ///   everheim-release	1
    ///   version	&lt;版&gt;
    ///   made	&lt;作った時刻&gt;
    ///   file	&lt;種類&gt;	&lt;sha256&gt;	&lt;バイト数&gt;	&lt;パス&gt;
    ///   mod	&lt;Thunderstore の 作者-名前&gt;	&lt;版&gt;
    ///   extmod	&lt;作者-名前&gt;	&lt;版&gt;   Thunderstore に無い mod（2026-11-23。古いローダーは読み飛ばす）
    /// </summary>
    internal sealed class Manifest
    {
        public string Version;
        public string Made;
        public readonly List<ReleaseFile> Files = new List<ReleaseFile>();
        public readonly List<KeyValuePair<string, string>> Mods = new List<KeyValuePair<string, string>>();
        public byte[] Raw;
        public byte[] Sig;

        public ReleaseFile Find(string kind)
        {
            foreach (ReleaseFile f in Files)
                if (f.Kind == kind)
                    return f;
            return null;
        }

        /// <summary>署名を確かめてから読む。合わなければ null と理由。</summary>
        public static Manifest Parse(byte[] raw, byte[] sig, out string why)
        {
            why = null;
            if (raw == null || sig == null) { why = "目録か署名が無い"; return null; }
            if (!Signature.Verify(raw, sig)) { why = "署名が合わない"; return null; }
            var m = new Manifest { Raw = raw, Sig = sig };
            string text = Encoding.UTF8.GetString(raw);
            bool head = false;
            foreach (string line0 in text.Split('\n'))
            {
                string line = line0.TrimEnd('\r');
                if (line.Length == 0) continue;
                string[] c = line.Split('\t');
                switch (c[0])
                {
                    case "everheim-release": head = c.Length > 1 && c[1] == "1"; break;
                    case "version": m.Version = c.Length > 1 ? c[1] : null; break;
                    case "made": m.Made = c.Length > 1 ? c[1] : null; break;
                    case "file":
                        if (c.Length < 5) { why = "file の行が短い"; return null; }
                        if (!SafePath(c[4])) { why = "危ないパス: " + c[4]; return null; }
                        m.Files.Add(new ReleaseFile { Kind = c[1], Sha256 = c[2].ToLowerInvariant(), Size = long.Parse(c[3]), Path = c[4] });
                        break;
                    case "mod":
                    case "extmod":   // 2026-11-23: Thunderstore に無い mod（作者の配布元から導入の道具が落とす）。比べ方は mod と同じ
                        if (c.Length >= 3) m.Mods.Add(new KeyValuePair<string, string>(c[1], c[2]));
                        break;
                }
            }
            if (!head) { why = "目録の見出しが違う"; return null; }
            if (string.IsNullOrEmpty(m.Version) || !SafeName(m.Version)) { why = "版の名前が無いか危ない"; return null; }
            return m;
        }

        /// <summary>相対パスだけを許す（.. ・絶対パス・ドライブを拒む）。</summary>
        public static bool SafePath(string p)
        {
            if (string.IsNullOrEmpty(p) || p.StartsWith("/") || p.Contains("\\") || p.Contains(":")) return false;
            foreach (string part in p.Split('/'))
                if (part.Length == 0 || part == "." || part == "..") return false;
            return true;
        }

        public static bool SafeName(string s)
        {
            foreach (char ch in s)
                if (!(char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == '.')) return false;
            return s.Length > 0 && s.Length < 80 && s != "." && s != "..";
        }
    }

    internal static class Signature
    {
        /// <summary>RSA（PKCS#1 v1.5・SHA-256）。公開の鍵は PublicKey.cs（tools/release.py keygen が書く）。</summary>
        public static bool Verify(byte[] data, byte[] sig)
        {
            try
            {
                using (var rsa = new RSACryptoServiceProvider())
                using (var sha = SHA256.Create())
                {
                    rsa.FromXmlString(PublicKey.Xml);
                    byte[] hash = sha.ComputeHash(data);
                    var de = new RSAPKCS1SignatureDeformatter(rsa);
                    de.SetHashAlgorithm("SHA256");
                    return de.VerifySignature(hash, sig);
                }
            }
            catch (Exception e)
            {
                LoaderPlugin.Log?.LogWarning("[EverheimLoader] 署名を確かめられなかった: " + e.Message);
                return false;
            }
        }

        public static string Sha256Hex(byte[] data)
        {
            using (var sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(data);
                var sb = new StringBuilder(h.Length * 2);
                foreach (byte b in h) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }

    /// <summary>
    /// 版の置き場（フォルダ1つ＝版1つ）: &lt;dir&gt;/manifest.txt・manifest.sig・files/&lt;パス&gt;。
    /// クライアントは BepInEx/cache/Everheim/releases、サーバーは BepInEx/EverheimRelease/releases、
    /// 友人の一式に入る最初の版は BepInEx/plugins/Everheim.Loader/base（版のフォルダそのもの）。
    /// </summary>
    internal static class Store
    {
        /// <summary>フォルダの版を読み、署名と全ファイルの sha256 を確かめる。合わなければ null と理由。</summary>
        public static Manifest Open(string dir, out string why)
        {
            why = null;
            try
            {
                string mp = Path.Combine(dir, "manifest.txt"), sp = Path.Combine(dir, "manifest.sig");
                if (!File.Exists(mp) || !File.Exists(sp)) { why = "目録が無い: " + dir; return null; }
                Manifest m = Manifest.Parse(File.ReadAllBytes(mp), File.ReadAllBytes(sp), out why);
                if (m == null) return null;
                foreach (ReleaseFile f in m.Files)
                {
                    string p = FilePath(dir, f);
                    if (!File.Exists(p)) { why = "ファイルが無い: " + f.Path; return null; }
                    if (Signature.Sha256Hex(File.ReadAllBytes(p)) != f.Sha256) { why = "中身が目録と違う: " + f.Path; return null; }
                }
                return m;
            }
            catch (Exception e)
            {
                why = "読めない: " + e.Message;
                return null;
            }
        }

        /// <summary>
        /// 版の中のファイルは sha256 の名前で平らに置く（files/&lt;sha256&gt;）。元のパスのまま置くと、
        /// 友人の置き場の深さによっては Windows のパスの上限（260 文字）を超えて読めない（2026-11-14 の試験で base を読めなかった）。
        /// </summary>
        public static string FilePath(string dir, ReleaseFile f)
        {
            return Path.Combine(Path.Combine(dir, "files"), f.Sha256);
        }

        public static string ReadText(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path).Trim() : null; }
            catch { return null; }
        }

        /// <summary>書きかけで壊れないよう、一時ファイルに書いてから置き換える。</summary>
        public static void WriteText(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
    }
}
