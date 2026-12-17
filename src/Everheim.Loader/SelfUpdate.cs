using System;
using System.IO;

namespace Everheim.Loader
{
    /// <summary>
    /// Bifrost（このローダー）自身を、版に入れて配る（2026-11-18）。
    ///
    /// 作者の言葉:「ローダー自身の更新が出来たら、古いローダーはたまっていかないようにしたいね。」
    ///
    ///   ・版の目録に kind=loader の行（plugins/Everheim.Loader.dll）があり、sha256 が今動いている dll と違えば入れ替えを用意する。
    ///   ・動いている dll は上書きできないので、①自分の名前を .old に変えて、新しい dll を元の名前で置く（次の起動で新しい方が読まれる）。
    ///     ②名前を変えられなければ .pending に置き、次の起動の前処理（Everheim.Preloader）が入れ替える。
    ///   ・たまらないように: 起動のたびに .old を消す（もう誰も使っていない）。.pending は前処理が使ったら消える。今の自分と同じ中身の .pending も消す。
    ///   ・効くのは次のゲームの起動から（サーバーなら次の再起動から）。
    /// </summary>
    internal static class SelfUpdate
    {
        private static string Own => LoaderPlugin.Instance.Info.Location;
        private static string _ownSha;

        internal static string OwnSha()
        {
            if (_ownSha != null) return _ownSha;
            try { _ownSha = Signature.Sha256Hex(File.ReadAllBytes(Own)); } catch { _ownSha = ""; }
            return _ownSha;
        }

        /// <summary>起動時の片付け: 前の入れ替えで残った .old と、もう入っている .pending を消す。</summary>
        internal static void Cleanup()
        {
            try
            {
                string old = Own + ".old";
                if (File.Exists(old)) { File.Delete(old); LoaderPlugin.Log.LogInfo("[EverheimLoader] 前のローダー（.old）を消した"); }
                string pen = Own + ".pending";
                if (File.Exists(pen) && Signature.Sha256Hex(File.ReadAllBytes(pen)) == OwnSha()) File.Delete(pen);
            }
            catch (Exception e) { LoaderPlugin.Log.LogWarning("[EverheimLoader] 前のローダーを片付けられない（次の起動でまた試す）: " + e.Message); }
        }

        /// <summary>版にローダーが入っていて、今の自分と違えば入れ替えを用意する。用意したら true。</summary>
        internal static bool Check(Manifest m, string dir)
        {
            try
            {
                ReleaseFile f = m?.Find("loader");
                if (f == null || string.IsNullOrEmpty(OwnSha()) || f.Sha256 == OwnSha()) return false;
                string src = Store.FilePath(dir, f);
                if (!File.Exists(src)) return false;
                string own = Own, old = own + ".old", pen = own + ".pending";
                if (File.Exists(pen) && Signature.Sha256Hex(File.ReadAllBytes(pen)) == f.Sha256) return false;   // もう用意してある
                if (File.Exists(own) && Signature.Sha256Hex(File.ReadAllBytes(own)) == f.Sha256) return false;   // もう置いてある（.old に退けた後）
                try
                {
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(own, old);
                    try { File.Copy(src, own, false); }
                    catch { File.Move(old, own); throw; }   // 置けなければ元に戻す
                    LoaderPlugin.Log.LogInfo($"[EverheimLoader] 新しいローダーを置いた（版 {m.Version}・sha256 {ContentHost.Short(f.Sha256)}・次の起動から）");
                }
                catch (Exception e)
                {
                    File.Copy(src, pen, true);
                    LoaderPlugin.Log.LogInfo($"[EverheimLoader] 新しいローダーを .pending に置いた（名前を変えられない: {e.Message}・次の起動の前処理で入れ替わる）");
                }
                return true;
            }
            catch (Exception e)
            {
                LoaderPlugin.Log.LogWarning("[EverheimLoader] ローダーの入れ替えを用意できない（今のローダーのまま）: " + e.Message);
                return false;
            }
        }
    }
}
