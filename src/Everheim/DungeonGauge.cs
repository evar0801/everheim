using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 深層ダンジョンの計器と反映（要件 D-39〜D-41・2026-12-06）。仕様の正本は docs/design/dungeon_spec.md。
    ///
    /// 作者の言葉:「アプデを反映させたはいいけど、既存のダンジョンに反映されていないのでプレイヤーが確認しにくい問題もある。」
    ///   選択式の答え（2026-12-06）:「計器と反映 (推奨)」
    ///
    /// なぜ要るか: 友人の端末は Generate を走らせず、保存された部屋の一覧を Spawn で並べ直すだけ。
    ///   新しい並べ方はサーバーがその層を作り直すまで誰の画面にも出ない。作り直しは「日が変わり・中に誰もいない」ときだけ（D-04b）。
    ///   なのに、今いる層がいつ・どの版で作られたかを見る手段が無かった。
    ///
    /// やること:
    ///   D-39 サーバーが層を作るたびに、出ている版（BepInEx/EverheimRelease/released.txt）と部屋の数を層の ZDO に刻む（Stamp）。
    ///   D-40 誰でも打てる `everheim_dungeon` で、今いる層が最新か・古いか・印より前か、古ければまだ作り直されない理由を出す（Info）。
    ///   D-41 管理者だけの `everheim_dungeon rebuild` で、今いる層をその場で作り直す。頼んだ人のほかに中に人がいれば断る（RPC_Rebuild）。
    ///
    /// 判断は DungeonGaugeCore に切り出してある（Unity に触らない・offline_check の DungeonGauge が呼ぶ）。
    /// </summary>
    internal static class DungeonGauge
    {
        internal const string Tag = "[Everheim/計器]";
        internal const string KBuild = "evh_dd_build";   // 層を作ったときの版（released.txt の1行目・読めなければ "?"）
        internal const string KRooms = "evh_dd_rooms";   // 層を作ったときの部屋の数
        internal const string BuildKey = "ddBuild";      // ServerConfig で友人へ配る、サーバーの今の版
        internal const string RpcRebuild = "EvhGauge_Rebuild";      // 端末 → サーバー（引数なし・頼んだ人の位置はサーバーが知っている）
        internal const string RpcRebuildRes = "EvhGauge_RebuildRes"; // サーバー → 頼んだ人（結果の1行）

        /// <summary>層の範囲を探すときに、水平にこれより遠い生成器は見ない（層の箱は最大で約300m・DeepLayout）。</summary>
        private const float SearchRadius = 400f;

        // ───────────────────────── D-39 刻む（サーバー）

        /// <summary>サーバーの今の版（released.txt の1行目）。読めなければ "?"。ServerConfig の値の出どころ。</summary>
        internal static string ServerBuild()
        {
            try { return DungeonGaugeCore.CleanVersion(StagedNotice.ReadText(Path.Combine(StagedNotice.Root, "released.txt"))) ?? DungeonGaugeCore.UnknownBuild; }
            catch { return DungeonGaugeCore.UnknownBuild; }
        }

        /// <summary>生成の後置き（DeepDungeon.AfterGenerate）から呼ぶ。この層をどの版で何部屋で作ったかを刻む。</summary>
        internal static void Stamp(ZDO zdo, int rooms)
        {
            if (zdo == null) return;
            zdo.Set(KBuild, ServerBuild());
            zdo.Set(KRooms, rooms);
        }

        // ───────────────────────── 今いる層を探す（端末とサーバーの両方）

        /// <summary>
        /// pos を含む、読み込まれている生成器。無ければ null。層の範囲は DeepDungeon.BoundsOf（部屋の箱から作る）で見る。
        /// 🔴 DeepDungeon.Live は使わない: 印より前の墓（層の印が無い）は Live に入らないので、いちばん知りたい「古い墓」を見落とす。
        /// </summary>
        internal static DungeonGenerator Here(Vector3 pos)
        {
            DungeonGenerator best = null;
            float bestVol = float.MaxValue;
            foreach (DungeonGenerator dg in UnityEngine.Object.FindObjectsByType<DungeonGenerator>(FindObjectsSortMode.None))
            {
                if (dg == null) continue;
                Vector3 g = dg.transform.position;
                if (new Vector2(pos.x - g.x, pos.z - g.z).sqrMagnitude > SearchRadius * SearchRadius) continue;
                Bounds b = DeepDungeon.BoundsOf(dg);
                if (!b.Contains(pos)) continue;
                float vol = b.size.x * b.size.y * b.size.z;   // 重なっていたら小さい方（内側の層）
                if (vol < bestVol) { bestVol = vol; best = dg; }
            }
            return best;
        }

        // ───────────────────────── D-40 見る（誰でも・端末だけで決まる）

        internal static string Info(Player me)
        {
            if (me == null) return "プレイヤーがいない";
            DungeonGenerator dg = Here(me.transform.position);
            if (dg == null) return "ダンジョンの中ではない";
            string name = Utils.GetPrefabName(dg.gameObject);
            if (!DeepDungeon.On || !DeepDungeon.Target(dg)) return $"{name}: 深層の対象ではない（作り直しも計器も無い）";

            ZDO z = DeepDungeon.Zdo(dg);
            string stamp = z != null ? z.GetString(KBuild, "") : "";
            int rooms = z != null ? z.GetInt(KRooms, -1) : -1;
            if (rooms < 0) rooms = DeepDungeon.Rooms(dg).Count;
            int layer = DeepDungeon.LayerOf(dg), day = DeepDungeon.DayOf(dg), today = DeepDungeon.Today();
            string current = ServerConfig.GetString(BuildKey, ServerBuild());
            DungeonGaugeCore.BuildState st = DungeonGaugeCore.Judge(stamp, current);

            Bounds b = DeepDungeon.BoundsOf(dg);
            int others = Player.GetAllPlayers().Count(o => o != null && o != me && b.Contains(o.transform.position));

            string line = DungeonGaugeCore.Line(name, layer, day, rooms, stamp, current, st);
            if (st == DungeonGaugeCore.BuildState.Current) return line;
            return line + "\n" + DungeonGaugeCore.WaitReason(others, today, day);
        }

        // ───────────────────────── D-41 作り直す（管理者だけ・サーバーで決める）

        internal static void RegisterRpc()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.Register(RpcRebuild, new Action<long>(RPC_Rebuild));
            ZRoutedRpc.instance.Register(RpcRebuildRes, new Action<long, string>((sender, msg) =>
            {
                if (Console.instance != null) Console.instance.Print(msg);
            }));
        }

        internal static void AskRebuild()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.InvokeRoutedRPC(RpcRebuild);   // 宛先なしはサーバー宛て（GetServerPeerID は private）
        }

        // サーバーで走る
        private static void RPC_Rebuild(long sender)
        {
            ZNet z = ZNet.instance;
            if (z == null || !z.IsServer()) return;
            string msg;
            try { msg = Rebuild(sender, z); }
            catch (Exception e) { msg = "作り直しで落ちた: " + e.Message; Plugin.Log.LogWarning($"{Tag} {msg}"); }
            ZRoutedRpc.instance.InvokeRoutedRPC(sender, RpcRebuildRes, msg);
        }

        private static string Rebuild(long sender, ZNet z)
        {
            bool host = sender == ZDOMan.GetSessionID() && !z.IsDedicated();   // 主の自分は自分の世界の管理者
            ZNetPeer peer = z.GetPeer(sender);
            bool admin = host || (peer != null && peer.m_socket != null && z.IsAdmin(peer.m_socket.GetHostName()));

            List<DeepDungeon.Visitor> visitors = DeepDungeon.Visitors();
            DeepDungeon.Visitor me = visitors.FirstOrDefault(v => v.m_uid == sender);
            DungeonGenerator dg = me != null ? Here(me.m_refPos) : null;
            bool inLayer = dg != null && DeepDungeon.On && DeepDungeon.Target(dg);
            Bounds b = inLayer ? DeepDungeon.BoundsOf(dg) : default;
            int others = inLayer ? DungeonGaugeCore.OthersInside(sender, visitors, DeepDungeon.BenchDummies, b) : 0;

            DungeonGaugeCore.RebuildVerdict verdict = DungeonGaugeCore.Decide(admin, inLayer, DeepDungeon.Busy, others);
            string who = me != null ? me.m_playerName : sender.ToString();
            if (verdict != DungeonGaugeCore.RebuildVerdict.Ok)
            {
                Plugin.Log.LogInfo($"{Tag} {who} の作り直しを断った: {verdict}（中のほかの人 {others}）");
                return DungeonGaugeCore.VerdictWord(verdict, others);
            }

            ZDO zdo = DeepDungeon.Zdo(dg);
            if (zdo == null) return "層の記録が読めない";
            int layer = Mathf.Max(1, DeepDungeon.LayerOf(dg));
            zdo.Set(DeepDungeon.KConv, 0);
            DeepDungeon.Rebuild(dg, zdo, b, layer);
            Vector3 to = DeepDungeon.SafeSpot(DeepDungeon.StartPos(dg), 0);
            ZRoutedRpc.instance.InvokeRoutedRPC(sender, DeepDungeon.RpcGo, to, Quaternion.identity);
            Plugin.Log.LogInfo($"{Tag} {who} の頼みで層{layer} を作り直した（版 {ServerBuild()}）・入口の部屋へ移した");
            return DungeonGaugeCore.VerdictWord(verdict, 0) + $"（層{layer}・版 {ServerBuild()}）";
        }
    }

    /// <summary>計器の判断（Unity に触らない）。offline_check の DungeonGauge が表と突き合わせる。</summary>
    internal static class DungeonGaugeCore
    {
        internal enum BuildState { Current, Old, Unstamped, Unknown }
        internal enum RebuildVerdict { Ok, NotAdmin, NotInLayer, Busy, OthersInside }

        internal const string UnknownBuild = "?";

        /// <summary>released.txt の中身から版の名前だけを取り出す（1行目・前後の空白を落とす）。中身が無ければ null。</summary>
        internal static string CleanVersion(string raw)
        {
            if (raw == null) return null;
            int nl = raw.IndexOfAny(new[] { '\r', '\n' });
            string v = (nl >= 0 ? raw.Substring(0, nl) : raw).Trim();
            return v.Length > 0 ? v : null;
        }

        /// <summary>
        /// 層に刻んだ版と、サーバーの今の版を比べる。
        /// 刻んでいない＝印より前に作った層。どちらかが「?」なら分からない。同じなら今の版、違えば古い版。
        /// </summary>
        internal static BuildState Judge(string stamped, string current)
        {
            string s = CleanVersion(stamped), c = CleanVersion(current);
            if (s == null) return BuildState.Unstamped;
            if (s == UnknownBuild || c == null || c == UnknownBuild) return BuildState.Unknown;
            return string.Equals(s, c, StringComparison.Ordinal) ? BuildState.Current : BuildState.Old;
        }

        /// <summary>
        /// 管理者の作り直しの頼みを通すか。見る順は 管理者か → 層の中か → 作り直しの最中でないか → ほかの人がいないか。
        /// 🔴 ほかの人が中にいれば断る（D-04b「中に人がいる層は、全員が出るまで待つ」を、管理者の命令でも破らない）。
        /// </summary>
        internal static RebuildVerdict Decide(bool isAdmin, bool inLayer, bool busy, int othersInside)
        {
            if (!isAdmin) return RebuildVerdict.NotAdmin;
            if (!inLayer) return RebuildVerdict.NotInLayer;
            if (busy) return RebuildVerdict.Busy;
            if (othersInside > 0) return RebuildVerdict.OthersInside;
            return RebuildVerdict.Ok;
        }

        /// <summary>
        /// 層の箱 b の中にいる、頼んだ人（requester）のほかの人数。検証の人形も人として数える（毎日の作り直し Refresh と同じ数え方）。
        /// 箱の境目に立つ人は中として数える（Inside は境目を含む＝作り直さない側に倒れる）。
        /// 🔴 頼んだ人を除き忘れると管理者が一人でも断られ、ほかの人を数え落とすと人のいる層を作り直して勝手なワープを起こす。
        /// </summary>
        internal static int OthersInside(long requester, IEnumerable<DeepDungeon.Visitor> visitors, IEnumerable<Vector3> dummies, Bounds b)
        {
            int n = 0;
            if (visitors != null)
                foreach (DeepDungeon.Visitor v in visitors)
                    if (v != null && v.m_uid != requester && Inside(b, v.m_refPos)) n++;
            if (dummies != null)
                foreach (Vector3 d in dummies)
                    if (Inside(b, d)) n++;
            return n;
        }

        /// <summary>
        /// 箱の中か（境目を含む）。Unity の Bounds.Contains と同じ定義を、Unity の中の関数を呼ばずに書いたもの。
        /// ゲームの外（offline_check）では Bounds.Contains が「いつも外」を返す代役になり、数え方を試せないため。
        /// </summary>
        internal static bool Inside(Bounds b, Vector3 p)
        {
            Vector3 c = b.center, e = b.extents;
            return Math.Abs(p.x - c.x) <= e.x && Math.Abs(p.y - c.y) <= e.y && Math.Abs(p.z - c.z) <= e.z;
        }

        internal static string StateWord(BuildState s)
        {
            switch (s)
            {
                case BuildState.Current: return "今の版";
                case BuildState.Old: return "古い版";
                case BuildState.Unstamped: return "印より前に作った層";
                default: return "版が分からない";
            }
        }

        internal static string VerdictWord(RebuildVerdict v, int othersInside)
        {
            switch (v)
            {
                case RebuildVerdict.Ok: return "作り直した";
                case RebuildVerdict.NotAdmin: return "管理者だけが使える";
                case RebuildVerdict.NotInLayer: return "深層の層の中で打つ";
                case RebuildVerdict.Busy: return "いま別の層を作り直している。少し待って";
                default: return $"中にほかの人が {othersInside} 人いるので作り直さない";
            }
        }

        /// <summary>1行目: 名前・層・作った日・部屋の数・版（と今の版か）。</summary>
        internal static string Line(string name, int layer, int day, int rooms, string stamped, string current, BuildState st)
        {
            string s = CleanVersion(stamped);
            string ver = s ?? "なし";
            string tail = st == BuildState.Old ? $"・今は {CleanVersion(current)}" : "";
            string layerText = layer > 0 ? $"層{layer}" : "層の印なし";
            string dayText = day >= 0 ? $"日{day}に作った" : "作った日なし";
            return $"{name} {layerText} ・ {dayText} ・ 部屋{rooms} ・ 版 {ver}（{StateWord(st)}{tail}）";
        }

        /// <summary>
        /// 古い層が、まだ作り直されない理由。作り直しは「作った日 &lt; 今日」かつ中に誰もいないとき（DeepDungeon.Tick）。
        /// </summary>
        internal static string WaitReason(int othersInside, int today, int builtDay)
        {
            if (othersInside > 0) return $"中にほかの人が {othersInside} 人いる。全員が出たら作り直す";
            if (builtDay >= 0 && builtDay >= today) return $"日が変わったら作り直す（今は日{today}）";
            return "次の見回りで作り直す（中に誰もいなければ）";
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    public static class Terminal_InitTerminal_DungeonGauge
    {
        private static void Postfix()
        {
            try
            {
                new Terminal.ConsoleCommand("everheim_dungeon", "[rebuild] 今いる深層の層の版と作った日を見る／rebuild = 今いる層を作り直す（管理者だけ・ほかの人がいれば断る）", args =>
                {
                    string sub = args.Args != null && args.Args.Length > 1 ? args.Args[1].ToLowerInvariant() : "";
                    if (sub == "rebuild") { DungeonGauge.AskRebuild(); args.Context.AddString("サーバーへ頼んだ"); return; }
                    foreach (string l in DungeonGauge.Info(Player.m_localPlayer).Split('\n')) args.Context.AddString(l);
                });
            }
            catch (Exception e) { FirstN.Log("gauge_cmd", 3, $"{DungeonGauge.Tag} コマンドの登録で落ちた: {e.Message}"); }
        }
    }
}
