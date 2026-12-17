using System;
using System.Linq;

namespace Everheim.MagicUI
{
    /// <summary>
    /// ホイールの枠（2026-11-23・設計 10・24）。どの枠にどの魔法を置いたかは画面の持ち物なので、Everheim.Magic ではなくここが持つ。
    /// キャラクターの保存（Player.m_customData）に「id|id|…」で残す。端末ごとではなくキャラクターごと。
    /// 2026-11-27: 左クリックの魔法のホイール（今までの枠・鍵はそのまま）と右クリックの魔法のホイール（新しい鍵）の2つにした（MagicSides）。
    /// 同じ魔法を左右の両方に置ける。同じホイールの中には1つだけ。
    /// </summary>
    public static class MagicWheelStore
    {
        public const int Left = MagicSides.Left, Right = MagicSides.Right;
        private const string KeyL = "Everheim.MagicWheel1";    // 左（前からの鍵のまま。保存してある枠を引き継ぐ）
        private const string KeyR = "Everheim.MagicWheelR1";   // 右（2026-11-27）
        public static int Count => Math.Max(4, Math.Min(12, MagicUiConfig.Slots?.Value ?? 8));

        /// <summary>試しの描画のとき（Player が無い）の枠。</summary>
        private static readonly string[][] _preview = new string[2][];

        public static string[] Get(Player p) => Get(p, Left);
        public static void Set(Player p, string[] slots) => Set(p, Left, slots);

        public static string[] Get(Player p, int side)
        {
            var r = new string[Count];
            int s = side == Right ? Right : Left;
            string raw = null;
            if (p == null) { if (_preview[s] != null) Array.Copy(_preview[s], r, Math.Min(r.Length, _preview[s].Length)); return r; }
            try { if (p.m_customData != null) p.m_customData.TryGetValue(s == Right ? KeyR : KeyL, out raw); } catch { }
            if (string.IsNullOrEmpty(raw)) return r;
            string[] parts = raw.Split('|');
            for (int i = 0; i < r.Length && i < parts.Length; i++) r[i] = parts[i].Length == 0 ? null : parts[i];
            return r;
        }

        public static void Set(Player p, int side, string[] slots)
        {
            int s = side == Right ? Right : Left;
            string raw = string.Join("|", slots.Select(x => x ?? ""));
            if (p == null) { _preview[s] = (string[])slots.Clone(); return; }
            try { if (p.m_customData != null) p.m_customData[s == Right ? KeyR : KeyL] = raw; } catch { }
        }

        /// <summary>左のホイールの枠 slot に id を置く（前からの呼び方）。</summary>
        public static void Put(Player p, int slot, string id, int from) => Put(p, Left, slot, id, from >= 0 ? Left : -1, from);

        /// <summary>
        /// side のホイールの枠 slot に id を置く（null は外す）。from が枠（fromSide のホイールの from 番）なら、置き先にあった物を from へ移す（入れ替え）。
        /// 一覧から置くときは fromSide = from = -1。
        /// </summary>
        public static void Put(Player p, int side, int slot, string id, int fromSide, int from)
        {
            var w = new[] { Get(p, Left), Get(p, Right) };
            if (!PutPure(w, side, slot, id, fromSide, from)) return;
            Set(p, Left, w[Left]);
            Set(p, Right, w[Right]);
            string fromText = from >= 0 && fromSide >= 0 ? $"（{MagicSides.SideTag(fromSide)} の枠 {from + 1} から）" : "";
            Plugin.Log?.LogInfo($"{MagicLink.Tag} {MagicSides.SideTag(side)} の枠 {slot + 1} ← {id ?? "（空）"}{fromText}");
            Changed?.Invoke();
        }

        /// <summary>
        /// 置き方の判断（ゲームの外で試験する・w[0]＝左・w[1]＝右をその場で書き換える）。置けなければ false で何も変えない。
        ///   ・置き先の枠に id。同じホイールの別の枠に同じ id があれば外す（入れ替えの元の枠は除く）。
        ///   ・from が枠で置き先と違えば、置き先にあった物を from へ（入れ替え）。それが from のホイールの別の枠にもあれば、そちらを外す。
        ///   ・左右をまたぐ入れ替えも同じ。一覧から置いたとき（from = -1）は、もう片方のホイールは変えない（同じ魔法を左右に置ける）。
        /// </summary>
        internal static bool PutPure(string[][] w, int side, int slot, string id, int fromSide, int from)
        {
            if (w == null || w.Length < 2 || side < 0 || side > 1 || w[side] == null || slot < 0 || slot >= w[side].Length) return false;
            string[] t = w[side];
            bool fromSlot = fromSide >= 0 && fromSide <= 1 && w[fromSide] != null && from >= 0 && from < w[fromSide].Length && !(fromSide == side && from == slot);
            string before = t[slot];
            if (id != null)
                for (int i = 0; i < t.Length; i++)
                    if (i != slot && t[i] == id && !(fromSlot && fromSide == side && i == from)) t[i] = null;
            t[slot] = id;
            if (fromSlot)
            {
                string[] s = w[fromSide];
                s[from] = before;
                if (before != null)
                    for (int i = 0; i < s.Length; i++)
                        if (i != from && s[i] == before && !(fromSide == side && i == slot)) s[i] = null;
            }
            return true;
        }

        public static event Action Changed;
    }
}
