using System;
using System.IO;

namespace Everheim
{
    /// <summary>
    /// 作者の端末だけの診断の印（BepInEx/EverheimDev/lagwatch.on・lagwatch.boss・sfxwatch.on）を読む。
    ///
    /// 2026-11-27 作者「E2Eの画面死ぬほどラグいから何かしら問題が起きているかもね。」で見つけた:
    /// 11/16〜19 の調べもので置いた印が 8〜11 日残り、本番プロファイルの丸写しで E2E のゲームにも写って、
    /// 関数 1648 個に時計（前置き・後置き）が付いたまま動いていた（ふだんの作者のゲームも同じ。DECISIONS を `点けっぱなし` で Grep）。
    /// 印は書いてから MaxAgeHours までだけ効く。古い印では点けず、1回だけログへ出す（測り直すなら印を作り直す＝書き直す）。
    /// </summary>
    internal static class DevMarker
    {
        internal const double MaxAgeHours = 48.0;

        internal static string PathOf(string name) => Path.Combine(BepInEx.Paths.BepInExRootPath, "EverheimDev", name);

        /// <summary>印があって、書いてから MaxAgeHours 以内なら true。古い印は false にして1回だけログに出す。</summary>
        internal static bool Fresh(string name)
        {
            try
            {
                string path = PathOf(name);
                if (!File.Exists(path)) return false;
                double age = (DateTime.Now - File.GetLastWriteTime(path)).TotalHours;
                if (IsFresh(age)) return true;
                FirstN.Log("devmarker_" + name, 1, $"[EverheimDev] 印 {name} は {age / 24.0:0.#} 日前のもの。{MaxAgeHours:0} 時間より古い印では点けない（測るなら印を作り直す）");
                return false;
            }
            catch (Exception) { return false; }
        }

        /// <summary>印の古さ（時間）から点けるかを決める（offline_check の ValueCheck が呼ぶ）。時計のずれで少し先の時刻になった印も点ける。</summary>
        internal static bool IsFresh(double ageHours) => ageHours >= -1.0 && ageHours <= MaxAgeHours;
    }
}
