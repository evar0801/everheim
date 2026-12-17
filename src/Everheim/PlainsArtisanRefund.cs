using System;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 78_Plains の直し（2026-10-30 の敵対性評価）: 職人テーブルの涙を 2→10 にしたあと、**変える前に建てた職人テーブルを壊すと涙が10個戻る**。
    ///
    /// 真因（1.0.17 を逆コンパイルして確認）: `Piece.DropResources` は個体が持つ `m_resources` の数をそのまま返す。
    /// 個体はワールドに読み込まれた時点の prefab の数を写すので、2個で建てた古い台も、読み込み直すと「10個の台」になる。
    /// ⇒ 古い台1台につき涙が8個増える（1回きり）。数を下げたときは逆に、払った分より少なく戻る。
    ///
    /// 直し方: 建てたときに払った数を ZDO（`ev_plArtTears`）に書く。壊すときはその数だけ返す。
    /// 書いていない台（この直しより前に建てた台）は、控えた元の数（バニラ 2）だけ返す。
    /// 🔴 78_Plains が元の数をまだ控えていない（平地の適用が一度も走っていない）ときは触らない。
    /// </summary>
    internal static class PlainsArtisanRefund
    {
        public const string ZPaid = "ev_plArtTears";

        private static Piece.Requirement TearReq(Piece piece)
        {
            if (piece == null || piece.m_resources == null) return null;
            foreach (Piece.Requirement r in piece.m_resources)
                if (r != null && r.m_resItem != null && r.m_resItem.name == PlainsConfig.TearPrefab) return r;
            return null;
        }

        private static bool IsArtisan(Piece piece)
        {
            return piece != null && CreatureDrops.Clean(piece.gameObject.name) == PlainsConfig.ArtisanPrefab;
        }

        /// <summary>初めて持ち主が付いた（＝プレイヤーが建てた）ときに、払った数を書く。</summary>
        public static void OnPlaced(Piece piece)
        {
            if (!IsArtisan(piece)) return;
            ZNetView v = piece.GetComponent<ZNetView>();
            ZDO z = v != null && v.IsValid() && v.IsOwner() ? v.GetZDO() : null;
            Piece.Requirement req = TearReq(piece);
            if (z == null || req == null || z.GetInt(ZPaid, -1) >= 0) return;
            z.Set(ZPaid, req.m_amount);
            FirstN.Log("plains_art_paid", 3, $"[Everheim/平地] 職人テーブルを建てた: 涙 {req.m_amount} 個を払った数として書いた");
        }

        /// <summary>壊す直前に、返す涙の数を払った数へ合わせる（個体の写しだけを書き換える。prefab は触らない）。</summary>
        public static void BeforeDrop(Piece piece)
        {
            if (!IsArtisan(piece)) return;
            Piece.Requirement req = TearReq(piece);
            if (req == null) return;
            ZNetView v = piece.GetComponent<ZNetView>();
            ZDO z = v != null && v.IsValid() ? v.GetZDO() : null;
            int paid = z != null ? z.GetInt(ZPaid, -1) : -1;
            if (paid < 0) paid = PlainsApply.OriginalArtisan;   // 書いていない台＝この直しより前に建てた台
            if (paid < 0 || paid == req.m_amount) return;
            FirstN.Log("plains_art_drop", 5, $"[Everheim/平地] 職人テーブルを壊した: 戻す涙を {req.m_amount} → {paid} 個（払った数）にした");
            req.m_amount = paid;
        }
    }

    [HarmonyPatch(typeof(Piece), nameof(Piece.SetCreator))]
    public static class Piece_SetCreator_PlainsArtisan
    {
        private static void Prefix(Piece __instance, out bool __state)
        {
            __state = __instance != null && __instance.GetCreator() == 0L;
        }

        private static void Postfix(Piece __instance, bool __state)
        {
            if (!__state || __instance == null || __instance.GetCreator() == 0L) return;   // 初めて持ち主が付いたときだけ
            try { PlainsArtisanRefund.OnPlaced(__instance); }
            catch (Exception e) { FirstN.Log("plains_art_paid_err", 3, $"[Everheim/平地] 職人テーブルの払った数の記録に失敗した: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Piece), nameof(Piece.DropResources))]
    public static class Piece_DropResources_PlainsArtisan
    {
        private static void Prefix(Piece __instance)
        {
            try { PlainsArtisanRefund.BeforeDrop(__instance); }
            catch (Exception e) { FirstN.Log("plains_art_drop_err", 3, $"[Everheim/平地] 職人テーブルの返す数の調整に失敗した: {e.Message}"); }
        }
    }
}
