using System;
using System.Collections.Generic;

namespace Everheim.Loader
{
    /// <summary>
    /// 元の値の控え（2段目・2026-11-14）。差し替えで消えない場所（AppDomain）に置き、ローダーが起動時に作る。
    ///
    /// Everheim はプレハブ・アイテムを書き換える前の値を、ここへ1回だけ控え、以後は控えから計算して代入する（Minecraft の /reload と同じ形）。
    /// こうすると、差し替えた新しい Everheim が static の「済み」の印を持たずに始まっても、同じ調整がもう一度掛からない。
    ///
    /// 🔴 Everheim はローダーを参照しない（素の Everheim.dll でも動くように）。入れ物は名前 Slot で AppDomain から引き、
    ///    無ければ Everheim が自分で作る（Everheim の Orig.cs）。中身の型は mscorlib と assembly_valheim のものだけにする
    ///    （Everheim の型を入れると、差し替えた後の新しい型へ写せない）。
    /// </summary>
    internal static class Originals
    {
        public const string Slot = "Everheim.Originals";

        /// <summary>入れ物を用意する（起動時に1回）。</summary>
        public static Dictionary<string, object> Ensure()
        {
            if (AppDomain.CurrentDomain.GetData(Slot) is Dictionary<string, object> d) return d;
            d = new Dictionary<string, object>(StringComparer.Ordinal);
            AppDomain.CurrentDomain.SetData(Slot, d);
            return d;
        }

        /// <summary>控えた件数（差し替えの記録に出す）。</summary>
        public static int Count
        {
            get
            {
                var d = AppDomain.CurrentDomain.GetData(Slot) as Dictionary<string, object>;
                if (d == null) return 0;
                lock (d) return d.Count;
            }
        }
    }
}
