using System;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 自分の墓石を足元へ呼ぶ命令（2026-11-27）。チャットで「/everheim_tomb」、または F5 のコンソールで「everheim_tomb」。
    ///
    /// 友人C（2026-11-27 19:26）:「俺の死体どうなんのこれ 友人Eは埋まった状態で拾えたらしいけど俺のは拾えなかったらしい」
    ///   ダンジョンで死んだときの墓石が入口の壁の中に置かれた（V-753 で置き場所の選び方は直した）。もう壁に入っている墓石は、
    ///   照準が壁越しに当たらないと開けられない。
    ///
    /// 動かすのは、持ち主の ID が自分の墓石だけ（ZDO の s_owner）。自分から Range m 以内。
    /// 持ち主の端末でなくても ClaimOwnership で持ち主になってから位置を書く（墓石の持ち物は ZDO に入っていて、位置を変えても変わらない）。
    /// バニラの TombStone.PositionCheck は2秒ごとに「生まれた位置（s_spawnPoint）から水平 4m 以上」なら元へ戻すので、s_spawnPoint も書く（DungeonTombLift と同じ）。
    /// チートではない（チャットは IsCheat の命令を通さない＝Chat.isAllowedCommand を逆コンパイルで読んだ）。
    ///
    /// 出す前の反証（2026-11-27）で詰めたこと:
    ///   - 置き先は体の前 1.5m だが、胸の高さから前へ Raycast して壁に当たれば手前に詰める（壁を向いて打つと、また壁に入る筋を塞ぐ）。積むのは 0.4m ずつ・上は 1.4m まで。
    ///   - 誰かが箱を開いている墓石は動かさない（持ち主を奪うと、開いている人の取り出しが保存されず品が増える恐れ）。
    ///   - 届くのは墓石から Range（30m）以内に立っているときだけ。埋まった墓石はそばに立てば届き、遠くの海の底・溶岩・ボスの部屋から行かずに呼ぶ使い方は塞ぐ。
    ///     （高さで「ダンジョンの中だけ」に絞る案は捨てた: DungeonTombLift がダンジョンの墓石を地上の入口のそばへ移すので、埋まるのは地上の墓石）
    ///   - 2026-11-27 21:06 友人C「俺の死体も回収しといて 霊廟のカギがないから霊廟は入れん」: ダンジョンの中に残った墓石は、
    ///     入口の前（地上）から呼べるようにした（水平 DungeonRange 以内・高さは見ない）。墓の中はゾーンの真上なので、外に立っていても物は読み込まれている。
    ///   - 自分の ID が 0 なら何もしない（持ち主の無い墓石と一致してしまう）。
    ///   - 地図の死んだ印は、近くの墓石を全部動かせ、遠くに残りが無いときだけ足元へ移す。
    /// </summary>
    internal static class TombRecall
    {
        internal const string Tag = "[TombRecall]";
        internal const float Range = 30f;
        internal const float DungeonY = 1000f;        // ダンジョンの中はゾーンの真上 5000m 付近に作られる
        internal const float DungeonRange = 80f;      // 入口の外から、真上のダンジョンの中の墓石へ届く水平の距離（ダンジョンは1つのゾーン 64m の中に収まる）

        /// <summary>墓石へ届くか。ふつうは 30m 以内。自分が地上（DungeonY より下）で墓石がダンジョンの中なら、水平 80m 以内（高さは見ない）。</summary>
        internal static bool Reach(Vector3 tomb, Vector3 feet)
        {
            if ((tomb - feet).sqrMagnitude <= Range * Range) return true;
            if (tomb.y < DungeonY || feet.y >= DungeonY) return false;
            float dx = tomb.x - feet.x, dz = tomb.z - feet.z;
            return dx * dx + dz * dz <= DungeonRange * DungeonRange;
        }

        internal static int Run(Player p, out string note)
        {
            note = "";
            if (p == null) { note = "プレイヤーがいない"; return 0; }
            long me = Game.instance != null ? Game.instance.GetPlayerProfile().GetPlayerID() : 0L;
            Vector3 feet = p.transform.position;
            Vector3 fwd = p.transform.forward; fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            fwd.Normalize();
            if (me == 0L) { note = "プレイヤーの ID が読めない"; return 0; }
            int mask = LayerMask.GetMask("Default", "static_solid", "Default_small", "piece", "terrain");
            float ahead = 1.5f;
            if (Physics.Raycast(feet + Vector3.up * 1.0f, fwd, out RaycastHit hit, 1.5f, mask, QueryTriggerInteraction.Ignore))
                ahead = Mathf.Max(0f, hit.distance - 0.5f);
            int moved = 0, far = 0, busy = 0;
            foreach (TombStone t in UnityEngine.Object.FindObjectsOfType<TombStone>())
            {
                if (t == null) continue;
                ZNetView nv = t.GetComponent<ZNetView>();
                if (nv == null || !nv.IsValid()) continue;
                ZDO zdo = nv.GetZDO();
                if (zdo.GetLong(ZDOVars.s_owner, 0L) != me) continue;
                if (!Reach(t.transform.position, feet)) { far++; continue; }
                Container c = t.GetComponent<Container>();
                if ((c != null && c.IsInUse()) || zdo.GetInt(ZDOVars.s_inUse, 0) == 1) { busy++; continue; }
                if (!nv.IsOwner()) nv.ClaimOwnership();
                Vector3 at = feet + fwd * ahead + Vector3.up * Mathf.Min(0.6f + moved * 0.4f, 1.4f);
                Vector3 from = t.transform.position;
                t.transform.position = at;
                Rigidbody rb = t.GetComponent<Rigidbody>();
                if (rb != null) { rb.position = at; if (!rb.isKinematic) rb.linearVelocity = Vector3.zero; }
                zdo.SetPosition(at);
                zdo.Set(ZDOVars.s_spawnPoint, at);
                moved++;
                Plugin.Log.LogInfo($"{Tag} 自分の墓石を足元へ呼んだ: ({from.x:F0},{from.y:F0},{from.z:F0}) → ({at.x:F0},{at.y:F0},{at.z:F0})");
            }
            if (moved > 0 && far == 0 && busy == 0) Game.instance.GetPlayerProfile().SetDeathPoint(feet);
            if (moved > 0) note = $"墓石 {moved}";
            else if (busy > 0) note = "墓石は誰かが開いている";
            else if (far > 0) note = $"墓石は {Range:0}m より遠い（ダンジョンの中の墓石は入口の前で呼べる）";
            else note = "近くに墓石が無い";
            return moved;
        }

        internal static void Install()
        {
            new Terminal.ConsoleCommand("everheim_tomb", "自分の墓石を足元へ呼ぶ（30m 以内）", args =>
            {
                int n = Run(Player.m_localPlayer, out string note);
                Player.m_localPlayer?.Message(MessageHud.MessageType.Center, note);
                args.Context?.AddString($"{Tag} {note}");
            });
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    public static class Terminal_InitTerminal_TombRecall
    {
        private static void Postfix()
        {
            try { TombRecall.Install(); }
            catch (Exception e) { Plugin.Log.LogWarning($"{TombRecall.Tag} コマンドの登録で落ちた: {e.Message}"); }
        }
    }
}
