using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// 台本から「キーを押している・マウスを動かした」ことにする（`tools/ui_shot.py` の通し試験・2026-11-23 作者「画面の操作も全部行う道具」）。
    /// 本物のキーボードとマウスはそのまま効く（足し算）。台本が動いていなければ何もしない。
    /// 使う側は Input.GetKey などの代わりにこれを呼ぶ（今は Q のホイール）。
    /// </summary>
    public static class TestInput
    {
        private static readonly HashSet<KeyCode> Held = new HashSet<KeyCode>();
        private static readonly Dictionary<KeyCode, int> DownAt = new Dictionary<KeyCode, int>();
        private static readonly Dictionary<KeyCode, int> UpAt = new Dictionary<KeyCode, int>();
        private static Vector2 _delta;

        internal static void Press(KeyCode k) { if (Held.Add(k)) DownAt[k] = Time.frameCount; }
        internal static void Release(KeyCode k) { if (Held.Remove(k)) UpAt[k] = Time.frameCount; }
        internal static void ReleaseAll() { foreach (KeyCode k in Held.ToList()) Release(k); _delta = Vector2.zero; }
        internal static void AddMouseDelta(Vector2 d) { _delta += d; }

        // 台本はこまの最後（コルーチン）で押すので、押したこまと次のこまの両方で「押した瞬間」とする
        private static bool Recent(Dictionary<KeyCode, int> at, KeyCode k) => at.TryGetValue(k, out int f) && Time.frameCount - f <= 1;

        public static bool GetKey(KeyCode k) => Held.Contains(k) || Input.GetKey(k);
        public static bool GetKeyDown(KeyCode k) => Recent(DownAt, k) || Input.GetKeyDown(k);
        public static bool GetKeyUp(KeyCode k) => Recent(UpAt, k) || Input.GetKeyUp(k);

        /// <summary>たまったマウスの動き（px）を取り出す（取った分は消える）。</summary>
        public static Vector2 TakeMouseDelta() { Vector2 d = _delta; _delta = Vector2.zero; return d; }
    }

    /// <summary>台本が動いている間の BepInEx のログを溜める（expect log / probe で使う）。</summary>
    internal sealed class ScriptLogTap : ILogListener
    {
        internal readonly List<string> Lines = new List<string>();
        public void LogEvent(object sender, LogEventArgs e)
        {
            try { lock (Lines) { if (Lines.Count < 200000) Lines.Add(e.Source?.SourceName + " " + e.Data); } }
            catch (Exception) { }
        }
        public void Dispose() { }
        internal bool Has(string s, int from = 0)
        {
            lock (Lines) { for (int i = from; i < Lines.Count; i++) if (Lines[i] != null && Lines[i].IndexOf("uiscript>", StringComparison.Ordinal) < 0 && Lines[i].IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) return true; }
            return false;
        }
        /// <summary>
        /// Has と同じ探し方を、前の呼び出しで見終えた行の続きからだけ行う（2026-11-27）。
        /// waitlog が 0.25 秒ごとに台本の頭から全部の行（ダンジョンの場面では数万行）を、大文字と小文字を見ない比べ方で探し直していた。
        /// </summary>
        internal bool HasSince(string s, ref int scanned)
        {
            lock (Lines)
            {
                if (scanned > Lines.Count) scanned = 0;   // 台本の頭で Lines を空にしたあと
                for (int i = scanned; i < Lines.Count; i++)
                    if (Lines[i] != null && Lines[i].IndexOf("uiscript>", StringComparison.Ordinal) < 0 && Lines[i].IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) { scanned = i + 1; return true; }
                scanned = Lines.Count;
            }
            return false;
        }
        internal List<string> Find(string s, int from = 0)
        {
            var r = new List<string>();
            lock (Lines) { for (int i = from; i < Lines.Count; i++) if (Lines[i] != null && Lines[i].IndexOf("uiscript>", StringComparison.Ordinal) < 0 && Lines[i].IndexOf("SKILLREC_EXPECT", StringComparison.Ordinal) < 0 && Lines[i].IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) r.Add(Lines[i]); }
            return r;
        }
        internal int Count { get { lock (Lines) return Lines.Count; } }
    }

    /// <summary>
    /// 台本の命令の続き（操作と確かめ）。一覧は ui_shot.py の冒頭と valheim-e2e スキルにもある。
    ///   cheat on|off                 devcommands と同じ（台本の命令・コンソールのチートを使えるように）
    ///   console &lt;コマンド&gt;          コンソールに打ったのと同じ（例: console everheim_magic learn StaffFireball）
    ///   inv open|close               持ち物の画面
    ///   use &lt;prefab&gt;                持ち物の品を右クリックしたのと同じ（持ち物の画面が開いていれば本物の右クリックの道・閉じていれば UseItem）
    ///   equip &lt;prefab&gt;              持ち物の品を装備する（無ければ1つ足す）
    ///   unequip                      全部外す
    ///   clearinv                     持ち物を空にする（テスト用キャラ。前の試験で足した品で埋まると give が失敗する）
    ///   clearenemies [半径]          周りの敵（プレイヤーと飼いならした物以外）を消す（既定 80m）。無敵を切る試験の前に
    ///   ready [秒]                   プレイヤーが動ける（移動中・読み込み中でない）まで待つ（ground も最後に待つ）
    ///   press|release &lt;キー&gt;        押したまま／離す（KeyCode の名前: Q・LeftShift・Mouse0 …）
    ///   tap &lt;キー&gt; [秒]              押して、秒（既定 0.1）たったら離す
    ///   mouse &lt;dx&gt; &lt;dy&gt;            マウスを動かした（px・上が +y）
    ///   drag &lt;元&gt; &lt;先&gt;              元（つかめる部品の道すじの一部）を先（落とせる部品）へドラッグして落とす
    ///   dragout &lt;元&gt;                元をつかんで何も無い所で離す
    ///   rclick &lt;道すじの一部&gt;        右クリック（IPointerClickHandler）
    ///   attack [秒]                  主攻撃を1回（エイトル・スタミナを満たし、溜める武器は溜め切った扱い）。終わるまで待つ（既定 6秒まで）
    ///   waitlog &lt;文字&gt; [秒]          ログにその文字が出るまで待つ（既定 30秒・出なければ失敗）
    ///   probe magic [秒]             魔法の自前の試験 MagicProbe を走らせ、結果の PASS/FAIL を数に足す（既定 240秒）
    ///   inspect &lt;道すじの一部&gt;       当たる部品（5つまで）の 表示・色・素材の shader・親から受け継いだ透け具合・Canvas の描く順・CanvasGroup をログへ（見た目の食い違いを調べる）
    ///   color &lt;道すじの末尾&gt; r g b a   その部品の色をその場で変える（見た目の原因を探す試し・作り直すと戻る）
    ///   material &lt;道すじの末尾&gt; &lt;元の道すじの末尾&gt;   その部品の素材を、元の部品の素材に替える（同上）
    ///   die                          自分を倒す（死んでも台本が続くかの試し）
    ///   expect …                     確かめる（下）。結果は「SKILLREC_EXPECT PASS|FAIL 名前: 詳しく」
    ///     visible|hidden &lt;道すじの一部&gt;          表示中の物があるか／無いか
    ///     text &lt;道すじの一部&gt; &lt;文字&gt;            その下の文字にその文字が入っているか
    ///     gui inventory|store|container open|closed   （container＝袋・箱の中身の欄）
    ///     top &lt;道すじの末尾&gt; [x y]                その部品の中の点（割合・既定は真ん中）を押すと、いちばん上で受けるのがその部品か（他の画面が重なっていないか）
    ///     weapon &lt;prefab&gt;                       手の武器
    ///     key &lt;ボタン名&gt; &lt;キーの道すじの一部&gt;      キーの割り当て（例: key AutoRun capsLock）
    ///     log|nolog &lt;文字&gt;                      台本の間のログにある／無い
    ///     magic active &lt;id|none&gt;               いま撃つ魔法
    ///     magic current &lt;id|none&gt;              いま手の武器で撃つと出る魔法
    ///     magic slot &lt;番号&gt; &lt;id|empty&gt;          ホイールの枠
    ///     magic learned|unlearned &lt;id&gt;
    ///     magic points &lt;id&gt; &lt;数&gt;               習得点（±0.01）
    ///     magic lastcast &lt;id&gt;                   最後に撃った魔法（30秒以内）
    ///
    /// 深層ダンジョンの通し試験（tools/e2e/dungeon.txt・2026-11-23。PoC 6本をまとめた枝 claude/poc-dungeon-e2e-* だけ）:
    ///   kitrooms [重み]               新しい部屋（298_KitRooms）を有効にし、重みを付けて登録し直す（登録は起動時なので、台本の cfg では遅い）
    ///   dungeon &lt;場所名,…&gt; [any]      まだ生成していない一番近いその場所（any なら生成済みも）へ飛び、ダンジョンができたら入口の部屋へ入る
    ///   walkrooms &lt;数&gt;               入口の部屋から、つながりをたどって数部屋を歩く（部屋ごとに 1.6 秒・剛体ごと動かす）
    ///   goroom &lt;部屋名の一部&gt;        今のダンジョンのその部屋の床へ移る（例 kit_Rest・kit_Flooded）
    ///   gomarker down|up|edge [番号]  今の層の目印（下り口・地上へ戻る口・端の転移の口）の上へ移る（サーバーの見回りが移す）
    ///   nextday                       深層の「今日」を1日進める（DeepDungeon.DayOffset・見回りが作り直す）
    ///   openchest [半径]              近くのダンジョンの宝箱（TreasureChest*）の前へ移り、開ける（本物の Interact の道・罠の判定が通る）
    ///   mobstar &lt;prefab&gt; &lt;星&gt; [距離]   ダンジョンの床の上（自分の正面）に敵を星つきで置く
    ///   dungeoninfo                   今のダンジョン・層・部屋の数・目印・マッピングの済んだ部屋をログへ
    ///   expect layer &lt;数&gt;                今いる層（0＝深層の外）
    ///   expect rooms &lt;最小&gt;              今のダンジョンの部屋の数
    ///   expect mapped &lt;最小&gt; [最大]       マッピングで描いた（入った）部屋の数
    ///   expect status|nostatus &lt;名前&gt;    自分の状態（Wet・Poison・Tared など。prefab 名か表示名の一部）
    ///   expect enemies &lt;最大&gt; [半径]      周り（既定 20m）の敵の数
    ///   expect floor [最大m]              足の下に床がある（既定 1.5m 以内）
    ///   expect circle [最小]              層を円形に並べる選び方で出口を選んだ回数（起動からの累計）
    ///   skillreset                    テスト用キャラのスキルを空に戻す（死中に活だけ残す。魔法の枝の More() にも同じ名前があり、入ればそちらが先）
    ///   logmark                       ここからのログを lognew / nolognew で見る印
    ///   zdomark                       ZDO の数を覚える（expect zdo で増えを見る）
    ///   starinfo [半径]               周りの敵の星の内訳と、今の層の星の表をログへ
    ///   openchest last                前に開けた箱をもう一度開ける
    ///   goroom &lt;部屋名&gt; [横 奥]       部屋の中心から部屋の向きでずらした床へ
    ///   gomarker edge-open|edge-locked   今の持ち物で開いている／閉じている端の口だけから選ぶ
    ///   expect cfg &lt;節&gt;.&lt;キー&gt; [値]   その設定の項目が読めている（節の番号の重なりの確かめ）
    ///   expect center &lt;文字|$鍵&gt;         画面の真ん中の知らせ（$ で始まればゲームの言語に訳した決まり文句で比べる）
    ///   expect lognew|nolognew &lt;文字&gt;    logmark からのログにある／無い
    ///   expect nearentrance [m]           前に入ったダンジョンの地上の入口まで水平にその距離以内
    ///   expect markers down|up|edge [最小] [最大]   今の層の目印の数
    ///   expect downfar [割合]             下り口が入口の部屋から、いちばん遠い部屋の割合以上に遠い
    ///   expect edgeradius [m]             端の口がどれも入口から水平にその距離より外
    ///   expect zdo &lt;最大の増え&gt;           zdomark からの ZDO の増え
    ///   expect onground                   地に足が着いている
    ///   expect trapratio &lt;下&gt; &lt;上&gt;        今の層の罠のある箱の割合
    ///   expect chestonly &lt;語,…&gt;           開いている箱の中身がどれもその語を名前に含む
    /// </summary>
    internal sealed partial class SkillRecorderHost
    {
        private ScriptLogTap _tap;
        private int _pass, _fail;

        private static readonly MethodInfo MRightClick = AccessTools.Method(typeof(InventoryGui), "OnRightClickItem");
        private static readonly FieldInfo FPlayerGrid = AccessTools.Field(typeof(InventoryGui), "m_playerGrid");
        private static readonly FieldInfo FDraw = AccessTools.Field(typeof(Humanoid), "m_attackDrawTime");
        private static readonly FieldInfo FRight = AccessTools.Field(typeof(Humanoid), "m_rightItem");

        private void ScriptBegin()
        {
            _pass = 0; _fail = 0;
            if (_tap == null) _tap = new ScriptLogTap();
            lock (_tap.Lines) _tap.Lines.Clear();
            if (!BepInEx.Logging.Logger.Listeners.Contains(_tap)) BepInEx.Logging.Logger.Listeners.Add(_tap);
            // 「最初の N 回だけ出すログ」を場面ごとに数え直す（まとめての E2E は1回の起動で場面を続けるので、前の場面が印の回数を使い切っていた）
            Plugin.Log.LogInfo(T + $"uiscript: 最初の数回だけ出すログを数え直した（{FirstN.ResetAll()} 種）");
            ReleaseForcedAttack();
            E2EFps.Begin();
        }

        /// <summary>
        /// 台本の頭で、ダンジョンの高さ（298_DeepFreeze の MinY より上）にいたら、地上のはじまりの神殿の横へ移す（2026-11-27）。
        /// まとめての E2E は前の場面（深層の試験）が終わった所から次の場面を始めていて、層の敵が数十体動く中で魔法の試験を回していた（dual_spell 平均 3fps）。
        /// 台本に `dungeon` の行があれば、その台本が自分で入り直すので移さない。
        /// </summary>
        private IEnumerator LeaveDeep(string[] lines)
        {
            Player p = Player.m_localPlayer;
            if (p == null || ZoneSystem.instance == null) yield break;
            float minY = DeepFreezeConfig.MinY != null ? DeepFreezeConfig.MinY.Value : 4000f;
            Vector3 from = p.transform.position;
            if (from.y <= minY) yield break;
            foreach (string raw in lines)
            {
                string ln = raw.Trim();
                if (ln.StartsWith("dungeon ", StringComparison.OrdinalIgnoreCase)) yield break;
            }
            Vector3 to = Vector3.zero;
            bool found = false;
            foreach (ZoneSystem.LocationInstance l in ZoneSystem.instance.m_locationInstances.Values)
                if (l.m_location != null && l.m_location.m_prefabName == "StartTemple") { to = l.m_position; found = true; break; }
            Vector3 dest = to + new Vector3(12f, 2f, 12f);   // 神殿の石を避けて少し横（降りる高さはテレポートが地面に合わせる）
            Plugin.Log.LogInfo(T + $"uiscript: 台本の頭でダンジョンの高さ（{from.y:0}m）にいたので、地上の{(found ? "はじまりの神殿" : "世界の中心")}の横 {dest} へ移す");
            p.TeleportTo(dest, p.transform.rotation, true);
            yield return Ready(p, 60f);
        }

        /// <summary>attackhold で押したままのゲーム本体の攻撃の入力を離す（台本の始まりと終わり・打ち切りで、次の場面へ押しっぱなしを持ち越さない）。</summary>
        private static void ReleaseForcedAttack()
        {
            SkillRecorderMagicChargeState.ForceAttackHold = false;
            SkillRecorderMagicChargeState.ForceAttackDown = false;
        }

        private void ScriptEnd()
        {
            TestInput.ReleaseAll();
            ReleaseForcedAttack();
            E2EFps.End();   // 残りの区間の1行を、ログの耳（_tap）を外す前に出す
            try { if (_tap != null) BepInEx.Logging.Logger.Listeners.Remove(_tap); } catch (Exception) { }
        }

        private void Expect(string name, bool ok, string detail)
        {
            if (ok) _pass++; else _fail++;
            Plugin.Log.LogInfo(T + $"SKILLREC_EXPECT {(ok ? "PASS" : "FAIL")} {name}: {detail}");
        }

        /// <summary>続きの命令。知っていれば true（step に待ちを返すことがある）。</summary>
        private bool More(string cmd, string arg, out IEnumerator step)
        {
            step = null;
            Player p = Player.m_localPlayer;
            string[] a = arg.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            switch (cmd)
            {
                case "cheat":
                    Terminal.m_cheat = !arg.Equals("off", StringComparison.OrdinalIgnoreCase);
                    Plugin.Log.LogInfo(T + "uiscript: cheat " + Terminal.m_cheat);
                    return true;
                case "console":
                    if (Console.instance == null) { Expect("console", false, "コンソールが無い"); return true; }
                    Console.instance.TryRunCommand(arg, false, true);
                    Plugin.Log.LogInfo(T + "uiscript: console に打った「" + arg + "」");
                    return true;
                case "inv":
                    if (InventoryGui.instance == null) return true;
                    if (arg.Equals("close", StringComparison.OrdinalIgnoreCase)) { InventoryGui.instance.Hide(); step = WaitReal(0.3f); }
                    else step = InvOpen();
                    return true;
                case "use": Use(p, arg); step = WaitReal(0.3f); return true;
                case "equip": Equip(p, arg); step = WaitReal(0.3f); return true;
                case "unequip": p?.UnequipAllItems(); return true;
                case "clearinv":
                    if (p != null)
                    {
                        p.UnequipAllItems();
                        int n = p.GetInventory().GetAllItems().Count;
                        p.GetInventory().RemoveAll();
                        Plugin.Log.LogInfo(T + $"uiscript: 持ち物を空にした（{n} 品・捨てワールドのテスト用キャラ）");
                    }
                    return true;
                case "clearenemies":
                    {
                        float r = a.Length > 0 ? ParseF(a[0], 80f) : 80f;
                        int n = 0;
                        foreach (Character c in Character.GetAllCharacters().ToList())
                        {
                            if (c == null || c.IsPlayer() || c.IsTamed() || p == null || Vector3.Distance(c.transform.position, p.transform.position) > r) continue;
                            ZNetView nv = c.GetComponent<ZNetView>();
                            if (nv != null && nv.IsValid()) { nv.ClaimOwnership(); ZNetScene.instance.Destroy(c.gameObject); n++; }
                        }
                        Plugin.Log.LogInfo(T + $"uiscript: 周り {r:0}m の敵を消した（{n} 体）");
                        return true;
                    }
                case "ready": step = Ready(p, a.Length > 0 ? ParseF(a[0], 30f) : 30f); return true;
                case "seatdodge": step = SeatDodge(arg == "stand"); return true;   // 座ったまま「動く＋回避」を送り、ステップで動かないかを見る（2026-11-23）
                case "press": TestInput.Press(Key(arg)); step = WaitFrames(2); return true;
                case "release": TestInput.Release(Key(arg)); step = WaitFrames(2); return true;
                case "tap": step = Tap(Key(a.Length > 0 ? a[0] : ""), a.Length > 1 ? ParseF(a[1], 0.1f) : 0.1f); return true;
                case "mouse":
                    TestInput.AddMouseDelta(new Vector2(a.Length > 0 ? ParseF(a[0], 0f) : 0f, a.Length > 1 ? ParseF(a[1], 0f) : 0f));
                    step = WaitFrames(2);
                    return true;
                case "drag": Drag(a.Length > 0 ? a[0] : "", a.Length > 1 ? a[1] : null); step = WaitFrames(3); return true;
                case "dragout": Drag(arg, null); step = WaitFrames(3); return true;
                case "rclick": PointerClick(arg, PointerEventData.InputButton.Right); step = WaitFrames(3); return true;
                case "attack": step = Attack(p, a.Length > 0 ? ParseF(a[0], 6f) : 6f); return true;
                case "waitlog": step = WaitLog(a.Length > 0 ? a[0] : "", a.Length > 1 ? ParseF(a[1], 30f) : 30f); return true;
                case "probe": step = RunProbe(a.Length > 0 ? a[0] : "", a.Length > 1 ? ParseF(a[1], 240f) : 240f); return true;
                case "expect": ExpectCmd(p, a); return true;
                case "inspect": Inspect(arg); return true;
                case "color": Recolor(a); return true;
                case "material": Rematerial(a); return true;
                case "skills":   // 能力値の窓（バニラのスキルの窓に Everheim が足した物）を開く。持ち物の画面が開いていなければ開く
                    step = OpenSkills();
                    return true;
                case "type": TypeInto(a.Length > 0 ? a[0] : "", a.Length > 1 ? string.Join(" ", a.Skip(1).ToArray()) : ""); step = WaitFrames(3); return true;
                case "scroll": ScrollTo(a.Length > 0 ? a[0] : "", a.Length > 1 ? ParseF(a[1], 0f) : 0f); step = WaitFrames(3); return true;
                case "fonts": ListFonts(); return true;
                case "lang":   // ゲームの言語をその場で替え、Everheim の窓を消して次に開いたときにその言語で作り直させる（起動し直さずに英語と日本語を続けて試す・2026-11-23 作者「全テスト日本語と英語を短く済ませるようにはできないの？」）
                    {
                        string lang = a.Length > 0 ? a[0] : "English";
                        try { MagicUI.SpellBookWindow.Close(); SkillLoadout.Close(); SkillUnlock.Close(); } catch (Exception) { }
                        try { if (InventoryGui.instance != null && InventoryGui.IsVisible()) InventoryGui.instance.Hide(); } catch (Exception) { }
                        Localization.instance.SetLanguage(lang);
                        int gone = 0;
                        foreach (string root in new[] { "everheim_loadout", "everheim_unlock", "everheim_magicbook", "everheim_ss_panel" })
                            foreach (Transform t in Resources.FindObjectsOfTypeAll<Transform>().Where(x => x != null && x.name == root && x.gameObject.scene.IsValid()).ToList())
                            { UnityEngine.Object.Destroy(t.gameObject); gone++; }
                        Plugin.Log.LogInfo(T + "uiscript: 言語を " + Localization.instance.GetSelectedLanguage() + " にした（Everheim の窓 " + gone + " 個を作り直す）");
                        step = WaitFrames(10);
                        return true;
                    }
                case "skillreset":   // テスト用キャラの能力値・技・パッシブ・枠を全部戻す（品は払わない）。パッシブの切り替えを試せるよう死中に活だけ残す
                    {
                        SkillState st = SkillSystem.Of(p);
                        if (p != null && st != null)
                        {
                            SkillSystem.ResetAll(st);
                            st.LastStandHave = true;
                            SkillSystem.Save(p, st);
                            SkillMule.Sync(p, st);
                            Plugin.Log.LogInfo(T + "uiscript: スキルを戻した（SP " + st.Available + "）");
                        }
                        step = WaitFrames(3);
                        return true;
                    }
                case "rested":   // 休息中（技・パッシブ・枠の付け外しの条件）を付ける／外す
                    if (p != null)
                    {
                        if (a.Length > 0 && a[0].Equals("off", StringComparison.OrdinalIgnoreCase)) p.GetSEMan().RemoveStatusEffect(SEMan.s_statusEffectRested, true);
                        else p.GetSEMan().AddStatusEffect(SEMan.s_statusEffectRested, true, 0, 0f);
                        Plugin.Log.LogInfo(T + "uiscript: 休息中 " + p.GetSEMan().HaveStatusEffect(SEMan.s_statusEffectRested));
                    }
                    step = WaitFrames(3);
                    return true;
                case "font": SwapFont(a.Length > 0 ? a[0] : "", a.Length > 1 ? a[1] : ""); step = WaitFrames(3); return true;
                case "die":
                    if (p != null)
                    {
                        // 体力が 20% 以上だと Everheim の「死中に活」が1で耐えさせるので、先に 1 にしてから倒す
                        p.SetGodMode(false); p.SetGhostMode(false);
                        p.SetHealth(1f);
                        p.Damage(new HitData { m_damage = { m_damage = 99999f } });
                    }
                    Plugin.Log.LogInfo(T + "uiscript: 自分を倒した（死んでも続ける作りの試し）");
                    step = DieAndRevive();
                    return true;
            }
            return DungeonCmd(cmd, arg, a, ref step);
        }

        /// <summary>移動中（入った直後・ground の後）は持ち物の画面などがゲームに閉じられるので、終わるまで待つ。</summary>
        private IEnumerator Ready(Player p, float limit)
        {
            float t0 = Time.realtimeSinceStartup;
            yield return null;
            while (Time.realtimeSinceStartup - t0 < limit)
            {
                p = Player.m_localPlayer;
                bool loading = Hud.instance != null && Hud.instance.m_loadingScreen != null && Hud.instance.m_loadingScreen.gameObject.activeInHierarchy && Hud.instance.m_loadingScreen.alpha > 0.01f;
                if (p != null && !p.IsTeleporting() && !p.InCutscene() && !p.IsDead() && !loading) break;   // 生き返った直後は読み込み画面が消えるまで持ち物の画面が閉じられる
                yield return new WaitForSecondsRealtime(0.25f);
            }
            float waited = Time.realtimeSinceStartup - t0;
            yield return new WaitForSecondsRealtime(1f);
            Plugin.Log.LogInfo(T + $"uiscript: 動ける（{waited:0.0}秒待った）");
        }

        private static string AbortPath => Path.Combine(SkillRecorder.Dir, "uishot_abort.txt");

        /// <summary>止める依頼（ui_shot.py が時間切れのときに置く）。見たら消す。</summary>
        private static bool Aborted()
        {
            try { if (!File.Exists(AbortPath)) return false; File.Delete(AbortPath); return true; }
            catch (Exception) { return false; }
        }

        /// <summary>命令の中で例外が出ても台本を止めない（止まると _busy が残り、ゲームを閉じるまで次の台本を受けない）。</summary>
        private IEnumerator Safe(IEnumerator e)
        {
            while (true)
            {
                object cur;
                try
                {
                    if (!e.MoveNext()) yield break;
                    cur = e.Current;
                }
                catch (Exception ex)
                {
                    Expect("命令の途中", false, "例外 " + ex.GetType().Name + ": " + ex.Message);
                    yield break;
                }
                yield return cur is IEnumerator inner ? Safe(inner) : cur;
            }
        }

        /// <summary>死んだプレイヤーを生き返らせ、地面に下ろして無敵にする（生き返る場所は死んだ周り）。</summary>
        private IEnumerator Revive(float limit)
        {
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < limit)
            {
                Player p = Player.m_localPlayer;
                if (p != null && !p.IsDead() && !p.IsTeleporting()) break;
                if (RespawnChoice.Active && RespawnChoice.Pick == RespawnPick.None) RespawnChoice.Choose(RespawnPick.Grave);
                yield return new WaitForSecondsRealtime(0.5f);
            }
            Player np = Player.m_localPlayer;
            if (np == null || np.IsDead()) { Expect("生き返り", false, $"{limit:0}秒たっても生き返らない"); yield break; }
            Ground();
            yield return Ready(np, 30f);
            Plugin.Log.LogInfo(T + $"uiscript: 生き返らせた（{Time.realtimeSinceStartup - t0:0.0}秒）");
        }

        /// <summary>止める依頼を見ながら待つ（wait の途中でも時間切れの依頼で抜ける）。</summary>
        internal static IEnumerator WaitAbortable(float s)
        {
            float t0 = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - t0 < s)
            {
                if (File.Exists(AbortPath)) yield break;
                yield return new WaitForSecondsRealtime(Mathf.Min(0.25f, s));
            }
        }

        /// <summary>持ち物の画面を開き、ゲームに閉じられていたら開き直す（3回まで・開き直したらログに残す）。</summary>
        private static IEnumerator InvOpen()
        {
            for (int i = 0; i < 3; i++)
            {
                InventoryGui.instance.Show(null, 1);
                yield return new WaitForSecondsRealtime(0.4f);
                if (InventoryGui.IsVisible()) { if (i > 0) Plugin.Log.LogInfo(T + $"uiscript: 持ち物の画面がゲームに閉じられたので開き直した（{i + 1}回目で開いた）"); yield break; }
            }
            Plugin.Log.LogWarning(T + "uiscript: 持ち物の画面が3回とも閉じられた");
        }

        /// <summary>座る（sit のエモート）→ 前へ動く＋回避の押しを SetControls へ送る → 1秒後に動いた距離を見る。ステップなら数 m 動く。</summary>
        private IEnumerator SeatDodge(bool stand)
        {
            Player p = Player.m_localPlayer;
            if (p == null) { Expect("seatdodge", false, "プレイヤーが無い"); yield break; }
            p.AddStamina(9999f);
            if (!stand) p.StartEmote("sit", false);   // 第2引数 oneshot=false で座り続ける（既定の true だと1回だけの動きで終わる）
            yield return new WaitForSecondsRealtime(1.5f);
            bool seated = p.InEmote();
            Vector3 before = p.transform.position;
            // 座っているときは「回避」だけを送る。前へ動く入力も送ると、バニラどおり立ち上がって歩いた距離（約2m/秒）を拾ってしまう（2026-11-24 の2回目で 2.00m）
            Vector3 dir = stand ? Vector3.forward : Vector3.zero;
            bool dodged = false;
            for (int i = 0; i < 3; i++)
            {
                p.SetControls(dir, false, false, false, false, false, false, false, false, false, false, true);
                yield return null;
            }
            float until = Time.realtimeSinceStartup + 1f;
            while (Time.realtimeSinceStartup < until) { if (p.InDodge()) dodged = true; yield return null; }
            float moved = Vector3.Distance(before, p.transform.position);
            bool stillSeated = p.InEmote();
            if (stand) Expect("seatdodge stand（立って回避するとステップが出る＝試験が効く）", !seated && moved >= 0.5f, $"動いた={moved:0.00}m");
            else Expect("seatdodge（座ったまま回避してもステップが出ない）", seated && !dodged && moved < 0.5f && stillSeated, $"座っていた={seated}・回避に入った={dodged}・動いた={moved:0.00}m・座ったまま={stillSeated}");
        }

        private IEnumerator DieAndRevive()
        {
            yield return new WaitForSecondsRealtime(1f);
            Player p = Player.m_localPlayer;
            bool dead = p == null || p.IsDead();
            yield return Revive(90f);
            Player np = Player.m_localPlayer;
            Expect("die（死んでも続く）", dead && np != null && !np.IsDead(), $"倒れた={dead}・生き返った={(np != null && !np.IsDead())}");
        }

        private static IEnumerator WaitFrames(int n) { for (int i = 0; i < n; i++) yield return null; }

        private static KeyCode Key(string s)
        {
            if (Enum.TryParse(s, true, out KeyCode k)) return k;
            if (s.Length == 1 && Enum.TryParse(s.ToUpperInvariant(), true, out k)) return k;
            Plugin.Log.LogWarning(T + "uiscript: 知らないキー " + s);
            return KeyCode.None;
        }

        private static IEnumerator Tap(KeyCode k, float s)
        {
            TestInput.Press(k);
            yield return new WaitForSecondsRealtime(Mathf.Max(0.02f, s));
            TestInput.Release(k);
            yield return null; yield return null;
        }

        private static ItemDrop.ItemData FindItem(Player p, string prefab)
            => p?.GetInventory().GetAllItems().FirstOrDefault(i => i?.m_dropPrefab != null && i.m_dropPrefab.name.Equals(prefab, StringComparison.OrdinalIgnoreCase));

        private void Use(Player p, string prefab)
        {
            ItemDrop.ItemData item = FindItem(p, prefab);
            if (item == null) { Expect("use " + prefab, false, "持ち物に無い"); return; }
            InventoryGui g = InventoryGui.instance;
            if (g != null && InventoryGui.IsVisible() && MRightClick != null && FPlayerGrid != null)
            {
                MRightClick.Invoke(g, new object[] { FPlayerGrid.GetValue(g), item, item.m_gridPos });
                Plugin.Log.LogInfo(T + $"uiscript: 持ち物の画面で右クリックした {prefab}（InventoryGui.OnRightClickItem）");
            }
            else
            {
                p.UseItem(p.GetInventory(), item, true);
                Plugin.Log.LogInfo(T + $"uiscript: 使った {prefab}（Humanoid.UseItem）");
            }
        }

        private void Equip(Player p, string prefab)
        {
            if (p == null) return;
            ItemDrop.ItemData item = FindItem(p, prefab);
            if (item == null)
            {
                if (ObjectDB.instance.GetItemPrefab(prefab) == null) { Expect("equip " + prefab, false, "品が無い"); return; }
                item = p.GetInventory().AddItem(prefab, 1, 1, 0, 0L, "", false, true);
            }
            bool ok = p.EquipItem(item, false);
            if (p.GetCurrentWeapon() != item && item.IsWeapon())
            {
                FRight.SetValue(p, item);   // 他の mod の装備の制限（魔法の鎧が要る など）で持てないとき
                item.m_equipped = true;
                Plugin.Log.LogInfo(T + $"uiscript: 装備の関数では持てなかったので直接持たせた {prefab}（EquipItem={ok}）");
            }
            else Plugin.Log.LogInfo(T + $"uiscript: 装備した {prefab}（{ok}）");
        }

        // ---- 部品を探す -------------------------------------------------------------------

        private static IEnumerable<T2> Live<T2>() where T2 : class
        {
            foreach (MonoBehaviour m in UnityEngine.Object.FindObjectsOfType<MonoBehaviour>())
                if (m != null && m.isActiveAndEnabled && m is T2 t) yield return t;
        }

        private static GameObject FindPart<T2>(string needle) where T2 : class
        {
            if (string.IsNullOrEmpty(needle)) return null;
            GameObject best = null;
            foreach (T2 h in Live<T2>())
            {
                GameObject go = ((Component)(object)h).gameObject;
                string path = PathOf(go.transform);
                if (path.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0) continue;
                // 道すじの末尾が needle で終わる物を優先（slot_1 が slot_10 に負けないように）
                if (path.EndsWith(needle, StringComparison.OrdinalIgnoreCase)) return go;
                if (best == null) best = go;
            }
            return best;
        }

        private static PointerEventData Ptr(GameObject go, PointerEventData.InputButton b)
        {
            Vector2 pos = Vector2.zero;
            if (go != null && go.transform is RectTransform rt)
            {
                Canvas c = go.GetComponentInParent<Canvas>();
                Camera cam = c != null && c.renderMode != RenderMode.ScreenSpaceOverlay ? c.worldCamera : null;
                pos = RectTransformUtility.WorldToScreenPoint(cam, rt.TransformPoint(rt.rect.center));
            }
            return new PointerEventData(EventSystem.current) { button = b, position = pos, pressPosition = pos, pointerPress = go, pointerDrag = go };
        }

        private void Drag(string from, string to)
        {
            GameObject src = FindPart<IBeginDragHandler>(from);
            if (src == null) { Expect("drag " + from, false, "つかめる部品が見つからない"); return; }
            GameObject dst = to != null ? FindPart<IDropHandler>(to) : null;
            if (to != null && dst == null) { Expect("drag → " + to, false, "落とせる部品が見つからない"); return; }
            PointerEventData ev = Ptr(src, PointerEventData.InputButton.Left);
            ExecuteEvents.Execute(src, ev, ExecuteEvents.beginDragHandler);
            if (dst != null)
            {
                PointerEventData over = Ptr(dst, PointerEventData.InputButton.Left);
                ev.position = over.position;
                ExecuteEvents.Execute(src, ev, ExecuteEvents.dragHandler);
                ExecuteEvents.Execute(dst, ev, ExecuteEvents.pointerEnterHandler);
                ExecuteEvents.Execute(dst, ev, ExecuteEvents.dropHandler);
                ExecuteEvents.Execute(dst, ev, ExecuteEvents.pointerExitHandler);
            }
            else
            {
                ev.position = new Vector2(8f, 8f);
                ExecuteEvents.Execute(src, ev, ExecuteEvents.dragHandler);
            }
            ExecuteEvents.Execute(src, ev, ExecuteEvents.endDragHandler);
            Plugin.Log.LogInfo(T + $"uiscript: ドラッグした {PathOf(src.transform)} → {(dst != null ? PathOf(dst.transform) : "（何も無い所）")}");
        }

        private void PointerClick(string needle, PointerEventData.InputButton b)
        {
            GameObject go = FindPart<IPointerClickHandler>(needle);
            if (go == null) { Expect("rclick " + needle, false, "押せる部品が見つからない"); return; }
            ExecuteEvents.Execute(go, Ptr(go, b), ExecuteEvents.pointerClickHandler);
            Plugin.Log.LogInfo(T + $"uiscript: {b} クリックした {PathOf(go.transform)}");
        }

        // ---- 撃つ・待つ ---------------------------------------------------------------------

        private IEnumerator Attack(Player p, float limit)
        {
            if (p == null) yield break;
            float t = 0f;
            while (p.InAttack() && t < 6f) { t += Time.deltaTime; yield return null; }
            p.AddEitr(9999f);
            p.AddStamina(9999f);
            FDraw?.SetValue(p, 10f);   // 溜める武器は溜め切った扱い
            bool started = p.StartAttack(null, false);
            FDraw?.SetValue(p, 0f);   // 残すと、次のこまに本体が「離した」と見てもう1回始める（振りの途中で次の行へ進んでいた・2026-11-30）
            t = 0f;
            while (started && !p.InAttack() && t < 0.6f) { t += Time.deltaTime; yield return null; }
            t = 0f;
            while (p.InAttack() && t < limit) { t += Time.deltaTime; yield return null; }
            Plugin.Log.LogInfo(T + $"uiscript: 撃った（StartAttack={started}・手の品 {p.GetCurrentWeapon()?.m_dropPrefab?.name}・{t:0.0}秒）");
            yield return new WaitForSeconds(0.5f);
        }

        private IEnumerator WaitLog(string s, float limit)
        {
            float t0 = Time.realtimeSinceStartup;
            int scanned = 0;   // 見終えた行（2回目からは増えた行だけ探す・2026-11-27）
            while (Time.realtimeSinceStartup - t0 < limit)
            {
                if (_tap != null && _tap.HasSince(s, ref scanned)) { Expect("waitlog " + s, true, $"{Time.realtimeSinceStartup - t0:0.0}秒で出た"); yield break; }
                yield return new WaitForSecondsRealtime(0.25f);
            }
            Expect("waitlog " + s, false, $"{limit:0}秒待っても出ない");
        }

        private IEnumerator RunProbe(string what, float limit)
        {
            if (!what.Equals("magic", StringComparison.OrdinalIgnoreCase)) { Expect("probe " + what, false, "知らない probe（今は magic だけ）"); yield break; }
            int from = _tap.Count;
            try { File.WriteAllText(Path.Combine(SkillRecorder.Dir, "magic_probe.txt"), "run\n"); }
            catch (Exception e) { Expect("probe magic", false, "依頼を置けない: " + e.Message); yield break; }
            float t0 = Time.realtimeSinceStartup;
            Player who = Player.m_localPlayer;
            bool died = false;
            while (Time.realtimeSinceStartup - t0 < limit && !_tap.Has("MAGIC_PROBE_DONE", from))
            {
                if (Player.m_localPlayer != who || who == null || who.IsDead()) { died = true; break; }   // 試験はプレイヤーの上で動くので、死ぬと止まる
                if (File.Exists(AbortPath)) break;
                yield return new WaitForSecondsRealtime(0.5f);
            }
            if (died)
            {
                MagicProbe.ResetAfterDeath();
                Expect("probe magic（死んだ）", false, "試験の途中でプレイヤーが死んだ。生き返らせて台本を続ける");
            }
            List<string> rows = _tap.Find(" probe PASS ", from).Concat(_tap.Find(" probe FAIL ", from)).ToList();
            foreach (string r in rows)   // 中の1件ずつも報告に載せる（report.md で何が通ったか読めるように）
            {
                bool ok = r.IndexOf(" probe PASS ", StringComparison.Ordinal) >= 0;
                Plugin.Log.LogInfo(T + "SKILLREC_EXPECT " + (ok ? "PASS" : "FAIL") + " magic-probe: " + r.Substring(r.IndexOf(ok ? "probe PASS" : "probe FAIL", StringComparison.Ordinal) + 11));
            }
            int pass = _tap.Find(" probe PASS ", from).Count, fail = _tap.Find(" probe FAIL ", from).Count;
            bool done = _tap.Has("MAGIC_PROBE_DONE", from);
            _pass += pass; _fail += fail;
            Expect("probe magic（全体）", done && fail == 0, $"PASS {pass}／FAIL {fail}{(done ? "" : died ? "・死んで途中で止まった" : $"・{limit:0}秒で終わらなかった")}");
        }

        private static Graphic GraphicAt(string tail)
        {
            foreach (Graphic g in UnityEngine.Object.FindObjectsOfType<Graphic>())
                if (g != null && g.gameObject.activeInHierarchy && PathOf(g.transform).EndsWith(tail, StringComparison.OrdinalIgnoreCase)) return g;
            return null;
        }

        private void Recolor(string[] a)
        {
            Graphic g = a.Length >= 5 ? GraphicAt(a[0]) : null;
            if (g == null) { Expect("color " + string.Join(" ", a), false, "部品が無い（color <末尾> r g b a）"); return; }
            Color was = g.color;
            g.color = new Color(ParseF(a[1], 0f), ParseF(a[2], 0f), ParseF(a[3], 0f), ParseF(a[4], 1f));
            Plugin.Log.LogInfo(T + $"uiscript: 色を変えた {PathOf(g.transform)} {was} → {g.color}");
        }

        private void Rematerial(string[] a)
        {
            Graphic g = a.Length >= 2 ? GraphicAt(a[0]) : null, src = a.Length >= 2 ? GraphicAt(a[1]) : null;
            if (g == null || src == null) { Expect("material " + string.Join(" ", a), false, "部品が無い（material <末尾> <元の末尾>）"); return; }
            string was = g.material != null ? g.material.name : "なし";
            g.material = src.material;
            Plugin.Log.LogInfo(T + $"uiscript: 素材を替えた {PathOf(g.transform)} {was} → {g.material?.name}/{g.material?.shader?.name}");
        }

        private static void Inspect(string needle)
        {
            int n = 0;
            foreach (RectTransform rt in UnityEngine.Object.FindObjectsOfType<RectTransform>())
            {
                if (rt == null || PathOf(rt).IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var sb = new System.Text.StringBuilder();
                sb.Append($"表示={rt.gameObject.activeInHierarchy} 大きさ={rt.rect.width:0}x{rt.rect.height:0}");
                Graphic g = rt.GetComponent<Graphic>();
                if (g != null)
                {
                    CanvasRenderer cr = g.canvasRenderer;
                    sb.Append($" 色={g.color} 素材={(g.materialForRendering != null ? g.materialForRendering.name + "/" + g.materialForRendering.shader.name : "なし")}");
                    if (cr != null) sb.Append($" 受け継いだ透け={cr.GetInheritedAlpha():0.###} 自分の透け={cr.GetAlpha():0.###}");
                    if (g is Image im) sb.Append($" 絵={(im.sprite != null ? im.sprite.name : "なし")}");
                }
                Canvas c = rt.GetComponentInParent<Canvas>();
                if (c != null) sb.Append($" Canvas={c.name}(順 {c.sortingOrder}・上書き {c.overrideSorting}・{c.renderMode})");
                foreach (CanvasGroup cg in rt.GetComponentsInParent<CanvasGroup>(true)) sb.Append($" CanvasGroup {cg.name}={cg.alpha:0.###}");
                Plugin.Log.LogInfo(T + "SKILLREC_INSPECT " + PathOf(rt) + "	" + sb);
                if (++n >= 5) break;
            }
            if (n == 0) Plugin.Log.LogInfo(T + "SKILLREC_INSPECT 当たる部品が無い「" + needle + "」");
        }

        // ---- 確かめる -----------------------------------------------------------------------

        private IEnumerator OpenSkills()
        {
            if (!InventoryGui.IsVisible()) yield return InvOpen();
            try { InventoryGui.instance.OnOpenSkills(); } catch (Exception e) { Plugin.Log.LogWarning(T + "uiscript: スキルの窓を開けなかった " + e.Message); }
            for (int i = 0; i < 10; i++) yield return null;
        }

        private static void TypeInto(string needle, string text)
        {
            if (text.Contains("|"))   // 「英語|日本語」なら、今の言語の方を打つ
            {
                string[] alt = text.Split('|');
                bool ja = Localization.instance != null && Localization.instance.GetSelectedLanguage() == "Japanese";
                text = (ja && alt.Length > 1 ? alt[1] : alt[0]).Trim();
            }
            if (text == "-") text = "";
            foreach (TMP_InputField f in Live<TMP_InputField>())
            {
                if (PathOf(f.transform).IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0) continue;
                f.ActivateInputField();
                f.text = text;   // onValueChanged が呼ばれる（人が打ったのと同じ道）
                Plugin.Log.LogInfo(T + "uiscript: 入力欄 " + PathOf(f.transform) + " に「" + text + "」");
                return;
            }
            Plugin.Log.LogWarning(T + "uiscript: 入力欄が見つからない " + needle);
        }

        private static void ScrollTo(string needle, float v)
        {
            foreach (ScrollRect r in Live<ScrollRect>())
            {
                if (PathOf(r.transform).IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0) continue;
                r.verticalNormalizedPosition = Mathf.Clamp01(v);   // 1＝いちばん上・0＝いちばん下
                Plugin.Log.LogInfo(T + "uiscript: 送り " + PathOf(r.transform) + " を " + v.ToString("0.00", CultureInfo.InvariantCulture) + " へ");
                return;
            }
            Plugin.Log.LogWarning(T + "uiscript: 送りの部品が見つからない " + needle);
        }

        private static IEnumerable<TMP_FontAsset> AllFonts() =>
            Resources.FindObjectsOfTypeAll<TMP_FontAsset>().Where(f => f != null).GroupBy(f => f.name).Select(g => g.First());

        /// <summary>字体（その予備）か、TextMeshPro 全体の予備（TMP_Settings）にその字があるか。動的な字体は、ここで字を足せれば有りとみなす。</summary>
        private static bool HasGlyph(TMP_FontAsset f, char c)
        {
            try
            {
                if (f.HasCharacter(c, true, true)) return true;
                List<TMP_FontAsset> g = TMP_Settings.fallbackFontAssets;
                if (g != null) foreach (TMP_FontAsset x in g) if (x != null && x.HasCharacter(c, true, true)) return true;
            }
            catch (Exception) { }
            return false;
        }

        /// <summary>want を「|」で区切ったどれかが text に含まれるか（「One-handed sword|片手剣」と書けば英語でも日本語でも通る）。</summary>
        private static bool AnyOf(string text, string want) =>
            want.Split('|').Select(x => x.Trim()).Where(x => x.Length > 0).Any(x => text.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0);

        private static bool HasJa(TMP_FontAsset f)
        {
            try { return f.HasCharacter('あ', true, false) || f.HasCharacter('魔', true, false); } catch { return false; }
        }

        private static void ListFonts()
        {
            foreach (TMP_FontAsset f in AllFonts().OrderBy(f => f.name))
            {
                int uses = 0;
                foreach (TMP_Text t in Live<TMP_Text>()) if (t.font == f) uses++;
                string fb = string.Join(",", (f.fallbackFontAssetTable ?? new List<TMP_FontAsset>()).Where(x => x != null).Select(x => x.name).ToArray());
                Plugin.Log.LogInfo(T + "SKILLREC_INSPECT 字体 " + f.name + "\t日本語=" + (HasJa(f) ? "あり" : "なし") + "\t今使っている字=" + uses + "\t予備=" + fb);
            }
        }

        private static void SwapFont(string rootNeedle, string fontNeedle)
        {
            TMP_FontAsset f = AllFonts().FirstOrDefault(x => x.name.Equals(fontNeedle, StringComparison.OrdinalIgnoreCase))
                              ?? AllFonts().FirstOrDefault(x => x.name.IndexOf(fontNeedle, StringComparison.OrdinalIgnoreCase) >= 0);
            if (f == null) { Plugin.Log.LogWarning(T + "uiscript: 字体が見つからない " + fontNeedle); return; }
            int n = 0;
            foreach (TMP_Text t in Live<TMP_Text>())
                if (PathOf(t.transform).IndexOf(rootNeedle, StringComparison.OrdinalIgnoreCase) >= 0) { t.font = f; t.fontSharedMaterial = f.material; n++; }
            Plugin.Log.LogInfo(T + "uiscript: 字体を " + f.name + " に替えた（" + n + " 個）");
        }

        private static List<string> FontsUnder(string rootNeedle, string fontNeedle)
        {
            var bad = new List<string>();
            foreach (TMP_Text t in Live<TMP_Text>())
            {
                string path = PathOf(t.transform);
                if (path.IndexOf(rootNeedle, StringComparison.OrdinalIgnoreCase) < 0 || string.IsNullOrEmpty(t.text)) continue;
                string fn = t.font != null ? t.font.name : "?";
                if (fn.IndexOf(fontNeedle, StringComparison.OrdinalIgnoreCase) < 0) { bad.Add(Tail(path) + "=" + fn); continue; }
                // 素材の絵が字体の絵と違うと、字が崩れた模様になる（2026-11-23 縁取りの素材を写して作ったとき）
                Material m = t.fontSharedMaterial;
                if (t.font != null && m != null && m.HasProperty(ShaderUtilities.ID_MainTex) && m.GetTexture(ShaderUtilities.ID_MainTex) != t.font.atlasTexture)
                    bad.Add(Tail(path) + " 字の絵が字体と合っていない（素材 " + m.name + "）");
            }
            return bad;
        }

        /// <summary>字が枠に収まっていない物（… で切れた・はみ出した・自動で縮めて最小になった）。</summary>
        private static List<string> Unfit(string rootNeedle)
        {
            var bad = new List<string>();
            foreach (TMP_Text t in Live<TMP_Text>())
            {
                string path = PathOf(t.transform);
                if (path.IndexOf(rootNeedle, StringComparison.OrdinalIgnoreCase) < 0 || string.IsNullOrEmpty(t.text)) continue;
                t.ForceMeshUpdate();
                Rect r = t.rectTransform.rect;
                string why = null;
                if (t.isTextTruncated) why = "…で切れた";
                else if (t.isTextOverflowing) why = "はみ出し";
                else if (t.enableAutoSizing)
                {
                    // 自動で縮む字は、縮めた後の大きさで見る（縮む前の幅で比べると、収まっている物まで拾う）
                    if (t.fontSize <= t.fontSizeMin + 0.01f && t.fontSizeMin < t.fontSizeMax) why = "最小まで縮んだ（" + t.fontSize.ToString("0") + "）";
                    else if (t.fontSize < t.fontSizeMax * 0.7f) why = "元の7割より小さく縮んだ（" + t.fontSize.ToString("0") + "／" + t.fontSizeMax.ToString("0") + "）";
                }
                else if (!t.enableWordWrapping && t.preferredWidth > r.width + 2f) why = "横にはみ出し（要る幅 " + (int)t.preferredWidth + "・枠 " + (int)r.width + "）";
                else if (t.preferredHeight > r.height + 4f) why = "縦にはみ出し（要る高さ " + (int)t.preferredHeight + "・枠 " + (int)r.height + "）";
                if (why == null)
                {
                    // 送りの区画（RectMask2D）の左右の外へはみ出した字は見えない（2026-11-23 名前の枠を広げたら左へずれて消えた）
                    RectMask2D mask = t.GetComponentInParent<RectMask2D>();
                    if (mask != null && mask.transform != t.transform)
                    {
                        Vector3[] mc = new Vector3[4];
                        ((RectTransform)mask.transform).GetWorldCorners(mc);
                        Bounds tb = t.textBounds;   // 字そのものが描かれる範囲（枠の中の左寄せ・右寄せを考える）
                        Vector3 lo = t.rectTransform.TransformPoint(tb.min), hi = t.rectTransform.TransformPoint(tb.max);
                        if (tb.size.x > 0f && (lo.x < mc[0].x - 2f || hi.x > mc[2].x + 2f)) why = "送りの区画の左右の外にはみ出して見えない";
                    }
                }
                if (why != null)
                {
                    string tx = t.text.Replace("\n", " ");
                    bad.Add(Tail(path) + "「" + (tx.Length > 24 ? tx.Substring(0, 24) + "…" : tx) + "」" + why);
                }
            }
            return bad;
        }

        private static string Tail(string path)
        {
            string[] s = path.Split('/');
            return s.Length <= 3 ? path : string.Join("/", s.Skip(s.Length - 3).ToArray());
        }

        private static bool AnyVisible(string needle)
        {
            foreach (RectTransform rt in UnityEngine.Object.FindObjectsOfType<RectTransform>())
                if (rt != null && rt.gameObject.activeInHierarchy && PathOf(rt).IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static string TextUnder(string needle)
        {
            var parts = new List<string>();
            foreach (TMP_Text t in UnityEngine.Object.FindObjectsOfType<TMP_Text>())
                if (t != null && t.gameObject.activeInHierarchy && PathOf(t.transform).IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) parts.Add(t.text);
            foreach (Text t in UnityEngine.Object.FindObjectsOfType<Text>())
                if (t != null && t.gameObject.activeInHierarchy && PathOf(t.transform).IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) parts.Add(t.text);
            return string.Join(" | ", parts.ToArray());
        }

        private static string Norm(string id) => id == null || id.Equals("none", StringComparison.OrdinalIgnoreCase) || id.Equals("empty", StringComparison.OrdinalIgnoreCase) ? "" : id;

        private void ExpectCmd(Player p, string[] a)
        {
            string name = "expect " + string.Join(" ", a);
            try
            {
                string k = a.Length > 0 ? a[0].ToLowerInvariant() : "";
                switch (k)
                {
                    case "visible": Expect(name, AnyVisible(a[1]), AnyVisible(a[1]) ? "出ている" : "出ていない"); return;
                    case "hidden": Expect(name, !AnyVisible(a[1]), AnyVisible(a[1]) ? "出ている" : "出ていない"); return;
                    case "text":
                        string txt = TextUnder(a[1]);
                        string want = string.Join(" ", a.Skip(2).ToArray());
                        Expect(name, AnyOf(txt, want), "文字「" + (txt.Length > 160 ? txt.Substring(0, 160) + "…" : txt) + "」");
                        return;
                    case "gui":
                        string which = a[1].ToLowerInvariant();
                        bool open = which == "store" ? StoreGui.IsVisible()
                            : which == "container" ? InventoryGui.instance != null && InventoryGui.instance.IsContainerOpen()
                            : InventoryGui.IsVisible();
                        bool wantOpen = !a[2].Equals("closed", StringComparison.OrdinalIgnoreCase);
                        Expect(name, open == wantOpen, open ? "開いている" : "閉じている");
                        return;
                    case "weapon":
                        string w = p?.GetCurrentWeapon()?.m_dropPrefab?.name ?? "";
                        Expect(name, w.Equals(a[1], StringComparison.OrdinalIgnoreCase), "手の品 " + w);
                        return;
                    case "key":
                        ZInput.ButtonDef def = ZInput.instance?.GetButtonDef(a[1]);
                        string path = def?.GetActionPath(true) ?? "";
                        Expect(name, path.IndexOf(a[2], StringComparison.OrdinalIgnoreCase) >= 0, "割り当て " + path);
                        return;
                    case "log":
                    case "nolog":
                        string s = string.Join(" ", a.Skip(1).ToArray());
                        List<string> hit = _tap.Find(s);
                        bool ok = k == "log" ? hit.Count > 0 : hit.Count == 0;
                        Expect(name, ok, hit.Count + " 行" + (hit.Count > 0 ? "（最初: " + Short(hit[0]) + "）" : ""));
                        return;
                    case "magic": ExpectMagic(p, name, a); return;
                    case "glyphs":   // その下の字が1文字ずつ字体（予備と TMP の全体の予備を含む）にあるか。無い字は豆腐（□）か空白になる
                        {
                            var miss = new SortedDictionary<char, string>();
                            int n = 0;
                            foreach (TMP_Text t in Live<TMP_Text>())
                            {
                                string gpath = PathOf(t.transform);
                                if (gpath.IndexOf(a.Length > 1 ? a[1] : "", StringComparison.OrdinalIgnoreCase) < 0 || t.font == null) continue;
                                foreach (char c in t.GetParsedText() ?? "")
                                {
                                    if (char.IsWhiteSpace(c) || char.IsControl(c)) continue;
                                    n++;
                                    if (HasGlyph(t.font, c)) continue;
                                    if (!miss.ContainsKey(c)) miss[c] = Tail(gpath) + "（" + t.font.name + "）";
                                }
                            }
                            Expect(name, miss.Count == 0, miss.Count == 0 ? n + " 字は全部字体にある"
                                : miss.Count + " 種の字が無い: " + string.Join(" ／ ", miss.Take(10).Select(kv => "「" + kv.Key + "」" + kv.Value).ToArray()));
                            return;
                        }
                    case "center":   // 画面の真ん中の知らせ（「休息中のみ」など）
                        string msg = MessageHud.instance != null && MessageHud.instance.m_messageCenterText != null ? MessageHud.instance.m_messageCenterText.text ?? "" : "";
                        string want2 = string.Join(" ", a.Skip(1).ToArray());
                        // $ で始まる語はゲームの言語に訳した決まり文句の部分で比べる（例 $msg_door_needkey →「〜が必要です」の「が必要です」）。
                        // 深層の下の center は同じことをしていたが、こちらが先に当たるので一度も効いていなかった（2026-11-27 の E2E）
                        if (Localization.instance != null)
                            want2 = string.Join("|", want2.Split('|').Select(x => x.Trim())
                                .Select(x => x.StartsWith("$", StringComparison.Ordinal) ? Localization.instance.Localize(x, "").Trim() : x).ToArray());
                        Expect(name, AnyOf(msg, want2), "真ん中の知らせ「" + msg + "」・探した「" + want2 + "」");
                        return;
                    case "fit":
                        List<string> bad = Unfit(a.Length > 1 ? a[1] : "");
                        Expect(name, bad.Count == 0, bad.Count == 0 ? "字は全部枠に収まっている" : bad.Count + " 件はみ出し・切れ: " + string.Join(" ／ ", bad.Take(8).ToArray()));
                        return;
                    case "font":
                        List<string> other = FontsUnder(a.Length > 1 ? a[1] : "", a.Length > 2 ? a[2] : "");
                        Expect(name, other.Count == 0, other.Count == 0 ? "全部その字体" : other.Count + " 件は別の字体: " + string.Join(" ／ ", other.Take(6).ToArray()));
                        return;
                    case "top":
                        {
                            // 部品の中の点（割合・左下が 0 0）を押したら、いちばん上で受けるのはどれか（他の画面が上に重なっていないか）
                            RectTransform rt = null;
                            foreach (RectTransform r in UnityEngine.Object.FindObjectsOfType<RectTransform>())
                                if (r != null && r.gameObject.activeInHierarchy && PathOf(r).EndsWith(a[1], StringComparison.OrdinalIgnoreCase)) { rt = r; break; }
                            if (rt == null) { Expect(name, false, "部品が無い"); return; }
                            float fx = a.Length > 2 ? ParseF(a[2], 0.5f) : 0.5f, fy = a.Length > 3 ? ParseF(a[3], 0.5f) : 0.5f;
                            Rect rr = rt.rect;
                            Canvas c = rt.GetComponentInParent<Canvas>();
                            Camera cam = c != null && c.renderMode != RenderMode.ScreenSpaceOverlay ? c.worldCamera : null;
                            Vector2 pos = RectTransformUtility.WorldToScreenPoint(cam, rt.TransformPoint(new Vector3(rr.xMin + rr.width * fx, rr.yMin + rr.height * fy, 0f)));
                            var hits = new List<RaycastResult>();
                            if (EventSystem.current != null) EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = pos }, hits);
                            string top = hits.Count > 0 ? PathOf(hits[0].gameObject.transform) : "（何も無い）";
                            Expect(name, top.IndexOf(a[1], StringComparison.OrdinalIgnoreCase) >= 0, $"画面の ({pos.x:0},{pos.y:0}) でいちばん上は {top}");
                            return;
                        }
                }
                if (ExpectDungeon(p, name, k, a)) return;
                if (ExpectConfirm(p, name, k, a)) return;   // 2026-11-27 起動からのログ・落とし物・レシピ・重ねる数・湧き・窓の大きさ（SkillRecorderUiScriptConfirm.cs）
                Expect(name, false, "知らない expect");
            }
            catch (Exception e) { Expect(name, false, "確かめる途中で落ちた: " + e.GetType().Name + " " + e.Message); }
        }

        private static string Short(string s) => s.Length > 200 ? s.Substring(0, 200) + "…" : s;

        private void ExpectMagic(Player p, string name, string[] a)
        {
            string k = a[1].ToLowerInvariant();
            switch (k)
            {
                case "active":
                    {
                        string now = MagicApi.GetActive(p) ?? "";
                        Expect(name, now == Norm(a[2]), "いま撃つ魔法「" + now + "」");
                        return;
                    }
                case "current":
                    {
                        string now = MagicApi.Current(p)?.Id ?? "";
                        Expect(name, now == Norm(a[2]), "手の武器で出る魔法「" + now + "」");
                        return;
                    }
                case "slot":
                    {
                        string[] slots = MagicUI.MagicWheelStore.Get(p);
                        int i = int.Parse(a[2], CultureInfo.InvariantCulture);
                        string now = i >= 0 && i < slots.Length ? slots[i] ?? "" : "（枠が無い）";
                        Expect(name, now == Norm(a.Length > 3 ? a[3] : ""), "枠 " + i + " は「" + now + "」（枠 " + string.Join(",", slots.Select(x => x ?? "-").ToArray()) + "）");
                        return;
                    }
                case "learned":
                case "unlearned":
                    {
                        bool l = MagicApi.IsLearned(p, a[2]);
                        Expect(name, k == "learned" ? l : !l, "習得点 " + MagicApi.Points(p, a[2]).ToString("0.##", CultureInfo.InvariantCulture));
                        return;
                    }
                case "points":
                    {
                        float now = MagicApi.Points(p, a[2]);
                        float want = ParseF(a[3], -1f);
                        Expect(name, Mathf.Abs(now - want) < 0.01f, "習得点 " + now.ToString("0.##", CultureInfo.InvariantCulture));
                        return;
                    }
                case "lastcast":
                    {
                        bool any = MagicCast.LastCast(out MagicSpellInfo s, out float mult);
                        string id = any ? s.Id : "";
                        Expect(name, id == Norm(a[2]), "最後に撃った魔法「" + id + "」（伸びの倍率 " + mult.ToString("0.##", CultureInfo.InvariantCulture) + "）");
                        return;
                    }
            }
            Expect(name, false, "知らない expect magic");
        }

        // ───────────────────────── 深層ダンジョンの通し試験（2026-11-23・tools/e2e/dungeon.txt）

        private DungeonGenerator _dg;
        private Container _lastChest;
        private int _mark, _zdoMark;

        private bool DungeonCmd(string cmd, string arg, string[] a, ref IEnumerator step)
        {
            switch (cmd)
            {
                case "kitrooms":
                    KitRoomsConfig.Enabled.Value = true;
                    if (a.Length > 0) KitRoomsConfig.Weight.Value = ParseF(a[0], 1f);
                    KitRooms.Register();
                    Plugin.Log.LogInfo(T + $"uiscript: 新しい部屋を登録し直した（重み {KitRoomsConfig.Weight.Value}・型紙 {KitRooms.Plans.Count}）");
                    return true;
                case "dungeon":
                    step = EnterDungeon(a.Length > 0 ? a[0] : "SunkenCrypt", a.Length > 1 && a[1].Equals("any", StringComparison.OrdinalIgnoreCase));
                    return true;
                case "walkrooms": step = WalkRooms(a.Length > 0 ? Mathf.Max(1, (int)ParseF(a[0], 5f)) : 5); return true;
                case "goroom": step = GoRoom(arg); return true;
                case "gomarker": step = GoMarker(a.Length > 0 ? a[0] : "down", a.Length > 1 ? (int)ParseF(a[1], 0f) : 0); return true;
                case "nextday":
                    DeepDungeon.DayOffset++;
                    Plugin.Log.LogInfo(T + $"uiscript: 深層の今日を1日進めた（日 {DeepDungeon.Today()}・ずらし {DeepDungeon.DayOffset}）");
                    step = WaitReal(0.3f);
                    return true;
                case "openchest":
                    if (a.Length > 0 && a[0].Equals("last", StringComparison.OrdinalIgnoreCase)) OpenLast();
                    else OpenChest(a.Length > 0 ? ParseF(a[0], 60f) : 60f);
                    step = WaitReal(0.3f);
                    return true;
                case "skillreset": SkillReset(); step = WaitFrames(3); return true;   // 魔法の枝の More() にも同じ名前がある。入ればそちらが先に効く
                case "logmark": _mark = _tap != null ? _tap.Count : 0; Plugin.Log.LogInfo(T + "uiscript: ログの印 " + _mark); return true;
                case "zdomark": _zdoMark = ZDOMan.instance != null ? ZDOMan.instance.NrOfObjects() : 0; Plugin.Log.LogInfo(T + "uiscript: ZDO の数の印 " + _zdoMark); return true;
                case "starinfo": StarInfo(a.Length > 0 ? ParseF(a[0], 60f) : 60f); return true;
                case "mobstar": MobStar(a); step = WaitReal(0.5f); return true;
                case "dungeoninfo": DungeonInfo(); return true;
                case "sacrifice": Sacrifice(a); return true;   // mod のトロフィーの供物（tools/e2e/trophy_fix.txt）
            }
            return DungeonFixCmd(cmd, arg, a, ref step);   // 2026-11-23 task1・2・6 の確かめ（SkillRecorderUiScriptDungeonFix.cs）
        }

        /// <summary>台本の `sacrifice <prefab> <素材>[,<素材>…]`（確かめ。点検の道具 lint が expect の種類を ExpectCmd の中しか見ないので命令にした）。</summary>
        private void Sacrifice(string[] a)
        {
            string name = "sacrifice " + string.Join(" ", a);
            // sacrifice <prefab> <素材>[,<素材>…]（2026-11-23・mod のトロフィーの供物）。
            // 魔法の台の供物の画面と同じ EpicLoot.Crafting.EnchantCostsHelper.GetSacrificeProducts(ItemData) を呼び、出る素材の名前を見る。
            // 持ち物の中にその品があればそれを、無ければ ObjectDB の原本の写しを使う。素材を「-」にすると「捧げられない」を確かめる。
            string pf = a.Length > 0 ? a[0] : "";
            ItemDrop.ItemData item = Player.m_localPlayer?.GetInventory()?.GetAllItems().FirstOrDefault(i => i.m_dropPrefab != null && i.m_dropPrefab.name == pf);
            if (item == null)
            {
                GameObject go = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(pf) : null;
                ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                if (d == null) { Expect(name, false, "品が無い: " + pf); return; }
                item = d.m_itemData.Clone();
                item.m_dropPrefab = go;
            }
            Type helper = null;
            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                if (asm.GetName().Name == "EpicLoot") { helper = asm.GetType("EpicLoot.Crafting.EnchantCostsHelper", false); break; }
            MethodInfo get = helper?.GetMethod("GetSacrificeProducts", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(ItemDrop.ItemData) }, null);
            if (get == null) { Expect(name, false, "EpicLoot の GetSacrificeProducts が無い"); return; }
            var got = new List<string>();
            if (get.Invoke(null, new object[] { item }) is System.Collections.IEnumerable list)
                foreach (object o in list)
                {
                    Type t = o.GetType();
                    got.Add(t.GetField("Item")?.GetValue(o) + "x" + t.GetField("Amount")?.GetValue(o));
                }
            string want = a.Length > 1 ? a[1] : "";
            bool ok = want == "-" ? got.Count == 0
                : got.Count > 0 && want.Split(',').All(w => got.Any(g => g.StartsWith(w + "x", StringComparison.OrdinalIgnoreCase)));
            Expect(name, ok, $"{pf}（{item.m_shared.m_name}）を捧げると [{string.Join(",", got.ToArray())}]");
        }

        /// <summary>今いるダンジョン（同じ高さ ±120m・水平 200m 以内で部屋のある生成器の、いちばん近いもの）。</summary>
        private static DungeonGenerator DgAt(Vector3 pos)
        {
            DungeonGenerator best = null;
            float bd = 200f * 200f;
            // 層の範囲（部屋から作った箱）に入っている墓を先に選ぶ。入口が一番近いだけだと、並んだ墓所の奥では隣の墓を選んでしまう（2026-11-24 の E2E の ddconvert）
            foreach (DungeonGenerator d in UnityEngine.Object.FindObjectsOfType<DungeonGenerator>())
            {
                if (d == null || d.GetComponentsInChildren<Room>().Length == 0) continue;
                if (DeepDungeon.BoundsOf(d).Contains(pos))
                {
                    float h = new Vector2(d.transform.position.x - pos.x, d.transform.position.z - pos.z).sqrMagnitude;
                    if (best == null || h < bd) { bd = h; best = d; }
                }
            }
            if (best != null) return best;
            bd = 200f * 200f;
            foreach (DungeonGenerator d in UnityEngine.Object.FindObjectsOfType<DungeonGenerator>())
            {
                if (d == null) continue;
                Vector3 dp = d.transform.position;
                if (Mathf.Abs(dp.y - pos.y) > 120f) continue;
                float h = new Vector2(dp.x - pos.x, dp.z - pos.z).sqrMagnitude;
                if (h < bd && d.GetComponentsInChildren<Room>().Length > 0) { bd = h; best = d; }
            }
            return best;
        }

        private DungeonGenerator CurDg()
        {
            Player p = Player.m_localPlayer;
            DungeonGenerator d = p != null ? DgAt(p.transform.position) : null;
            if (d != null) _dg = d;
            return d ?? _dg;
        }

        /// <summary>剛体ごと移す（transform だけだと剛体が元の位置へ戻す・マッピングの検証で踏んだ）。秒の間、毎こま合わせる。</summary>
        private static IEnumerator HoldAt(Vector3 pos, float seconds)
        {
            Player p = Player.m_localPlayer;
            if (p == null) yield break;
            Rigidbody rb = p.GetComponent<Rigidbody>();
            float until = Time.time + seconds;
            while (Time.time < until && p != null)
            {
                p.transform.position = pos;
                if (rb != null) { rb.position = pos; rb.linearVelocity = Vector3.zero; }
                yield return null;
            }
        }

        private IEnumerator EnterDungeon(string names, bool any)
        {
            Player p = Player.m_localPlayer;
            if (p == null || ZoneSystem.instance == null) { Expect("dungeon", false, "プレイヤーか ZoneSystem が無い"); yield break; }
            string[] ws = names.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            ZoneSystem.LocationInstance li = default;
            bool found = false;
            float bd = float.MaxValue;
            foreach (ZoneSystem.LocationInstance l in ZoneSystem.instance.m_locationInstances.Values)
            {
                string n = l.m_location != null ? l.m_location.m_prefabName ?? "" : "";
                if (!ws.Any(w => n.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                if (!any && l.m_placed) continue;   // 生成済みのダンジョンは作り直しの印（層・日）を持たないので、まだ生成していないものを選ぶ
                float d = (l.m_position - p.transform.position).sqrMagnitude;
                if (d < bd) { bd = d; li = l; found = true; }
            }
            if (!found) { Expect("dungeon " + names, false, (any ? "" : "まだ生成していない") + "その場所が無い"); yield break; }
            Plugin.Log.LogInfo(T + $"uiscript: {li.m_location.m_prefabName} {li.m_position}（{Mathf.Sqrt(bd):0}m 先・生成済み {li.m_placed}）へ飛ぶ");
            p.TeleportTo(li.m_position + Vector3.up * 2f, p.transform.rotation, true);
            DungeonGenerator g = null;
            float t0 = Time.realtimeSinceStartup;
            while (g == null)
            {
                if (Time.realtimeSinceStartup - t0 > 150f || Aborted()) { Expect("dungeon " + names, false, "150秒たってもダンジョンができない"); yield break; }
                yield return new WaitForSecondsRealtime(1f);
                p = Player.m_localPlayer;
                if (p == null || p.IsTeleporting()) continue;
                foreach (DungeonGenerator d in UnityEngine.Object.FindObjectsOfType<DungeonGenerator>())
                {
                    Vector3 dp = d.transform.position;
                    if (new Vector2(dp.x - li.m_position.x, dp.z - li.m_position.z).magnitude < 80f && d.GetComponentsInChildren<Room>().Length > 0) { g = d; break; }
                }
            }
            yield return new WaitForSecondsRealtime(3f);   // 深層の印（AfterGenerate）と敵の湧き場所が並ぶのを待つ
            _dg = g;
            Vector3 to = DeepDungeon.SafeSpot(DeepDungeon.StartPos(g), 0);
            p.TeleportTo(to, p.transform.rotation, true);
            yield return Ready(p, 60f);
            yield return HoldAt(to, 0.5f);
            Plugin.Log.LogInfo(T + $"uiscript: ダンジョンに入った {Utils.GetPrefabName(g.gameObject)} 部屋 {g.GetComponentsInChildren<Room>().Length}・層 {DeepDungeon.LayerOf(g)}・入口の部屋 {to}");
        }

        private IEnumerator WalkRooms(int want)
        {
            DungeonGenerator g = CurDg();
            if (g == null) { Expect("walkrooms", false, "ダンジョンの中にいない"); yield break; }
            DungeonMapping.Map m = DungeonMapping.Build(g);
            if (m == null || m.Rooms.Count == 0) { Expect("walkrooms", false, "部屋の地図が作れない"); yield break; }
            Player p = Player.m_localPlayer;
            int start = DungeonMapping.RoomAt(m, p.transform.position);
            if (start < 0) start = 0;
            var path = new List<int> { start };
            var used = new HashSet<int> { start };
            int guard = 0;
            while (path.Count < want && guard++ < 200)
            {
                int cur = path[path.Count - 1];
                int nx = m.Rooms[cur].Next.Where(j => !used.Contains(j)).OrderBy(j => -(m.Rooms[j].C - m.Rooms[start].C).sqrMagnitude).FirstOrDefault(-1);
                if (nx < 0) nx = path.SelectMany(i => m.Rooms[i].Next).FirstOrDefault(j => !used.Contains(j), -1);
                if (nx < 0) break;
                path.Add(nx); used.Add(nx);
            }
            foreach (int i in path)
            {
                if (Aborted()) yield break;
                yield return HoldAt(DeepDungeon.SafeSpot(m.Rooms[i].C, 0), 1.6f);
            }
            var vis = DungeonMapping.VisitedOf(m.Key);
            Plugin.Log.LogInfo(T + $"uiscript: {path.Count} 部屋を歩いた（全 {m.Rooms.Count}）。描いた部屋 {vis.Count}・歩いた中で描いた {path.Count(i => vis.Contains(m.Rooms[i].Key))}・通った道のマス {DungeonMapping.TrailOf(m.Key).Cells.Count}");
        }

        private IEnumerator GoRoom(string arg)
        {
            string[] ga = arg.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string part = ga.Length > 0 ? ga[0] : "";
            Vector3 off = new Vector3(ga.Length > 1 ? ParseF(ga[1], 0f) : 0f, 0f, ga.Length > 2 ? ParseF(ga[2], 0f) : 0f);
            DungeonGenerator g = CurDg();
            Room r = g == null ? null : g.GetComponentsInChildren<Room>().FirstOrDefault(x => x.name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0);
            if (r == null)
            {
                string names = g == null ? "（ダンジョンの外）" : string.Join(",", g.GetComponentsInChildren<Room>().Select(x => x.name.Replace("(Clone)", "")).Distinct().Take(30).ToArray());
                Expect("goroom " + part, false, "その部屋が無い。ある部屋: " + names);
                yield break;
            }
            Vector3 to = DeepDungeon.SafeSpot(r.transform.position + r.transform.rotation * off + Vector3.up * 0.5f, 0);   // off は部屋の向きでの横・奥（m）
            Plugin.Log.LogInfo(T + $"uiscript: 部屋 {r.name} の床へ移る {to}");
            yield return HoldAt(to, 1.0f);
            yield return Ready(Player.m_localPlayer, 10f);
        }

        private IEnumerator GoMarker(string kind, int nth)
        {
            DungeonGenerator g = CurDg();
            ZDO z = g != null ? DeepDungeon.Zdo(g) : null;
            if (z == null) { Expect("gomarker " + kind, false, "深層の層の中にいない"); yield break; }
            string kl = kind.ToLowerInvariant();
            int want = kl == "up" ? 1 : kl == "upone" ? 3 : kl.StartsWith("edge", StringComparison.Ordinal) ? 2 : 0;
            Inventory inv = Player.m_localPlayer != null ? Player.m_localPlayer.GetInventory() : null;
            int n = z.GetInt("evh_dd_nm", 0), seen = 0;
            for (int i = 0; i < n; i++)
            {
                if (z.GetInt($"evh_dd_k{i}", 0) != want) continue;
                if (kl == "edge-open" || kl == "edge-locked")
                {
                    bool open = DeepEdge.Unlocked(z.GetInt($"evh_dd_r{i}", 0), inv);
                    if (open != (kl == "edge-open")) continue;
                }
                if (seen++ < nth) continue;
                Vector3 m = z.GetVec3($"evh_dd_m{i}", Vector3.zero);
                Vector3 before = Player.m_localPlayer.transform.position;
                Plugin.Log.LogInfo(T + $"uiscript: 目印（{kind} {nth}）{m} の上へ移る・今の層 {DeepDungeon.LayerAt(before)}");
                // 見回り（1秒ごと）が近くに来たと気づいて移すまで、目印の上に居続ける。移されたら抜ける
                float t0 = Time.realtimeSinceStartup;
                Player p = Player.m_localPlayer;
                // 先に目印の上へ移す（2026-11-24: 入口から 54m 離れた目印だと、下の「5m 以内の間」の繰り返しが1回も回らずに抜けていた）
                yield return HoldAt(m + Vector3.up * 0.3f, 0.3f);
                while (Time.realtimeSinceStartup - t0 < 8f && p != null && !p.IsTeleporting() && (p.transform.position - m).sqrMagnitude < 25f)
                    yield return HoldAt(m + Vector3.up * 0.3f, 0.2f);
                yield return Ready(Player.m_localPlayer, 60f);
                Vector3 now = Player.m_localPlayer != null ? Player.m_localPlayer.transform.position : Vector3.zero;
                Plugin.Log.LogInfo(T + $"uiscript: 目印のあと {now}・層 {DeepDungeon.LayerAt(now)}");
                yield break;
            }
            Expect("gomarker " + kind, false, $"その目印が無い（目印 {n}）");
        }

        private void OpenChest(float radius)
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            Container best = null;
            float bd = radius * radius;
            foreach (Container c in UnityEngine.Object.FindObjectsOfType<Container>())
            {
                if (c == null || c.GetComponentInParent<Player>() != null || !Utils.GetPrefabName(c.gameObject).StartsWith("TreasureChest", StringComparison.Ordinal)) continue;
                ZNetView nv = c.GetComponent<ZNetView>();
                if (nv == null || !nv.IsValid() || nv.GetZDO().GetBool("everheim_trap_done")) continue;   // 罠の判定を済ませた箱は飛ばす（ChestTrap.DoneKey）
                float d = (c.transform.position - p.transform.position).sqrMagnitude;
                if (d < bd && Mathf.Abs(c.transform.position.y - p.transform.position.y) < 30f) { bd = d; best = c; }
            }
            if (best == null) { Expect("openchest", false, $"{radius:0}m 以内に開けていない宝箱が無い"); return; }
            Vector3 f = best.transform.forward; f.y = 0f;
            Vector3 at = DeepDungeon.SafeSpot(best.transform.position + (f.sqrMagnitude > 0.01f ? f.normalized : Vector3.forward) * 1.5f, 0);
            p.transform.position = at;
            Rigidbody rb = p.GetComponent<Rigidbody>();
            if (rb != null) { rb.position = at; rb.linearVelocity = Vector3.zero; }
            Vector3 look = best.transform.position - at; look.y = 0f;
            if (look.sqrMagnitude > 0.01f) { p.transform.rotation = Quaternion.LookRotation(look.normalized); p.SetLookDir(look.normalized); }
            Plugin.Log.LogInfo(T + $"uiscript: 宝箱 {Utils.GetPrefabName(best.gameObject)} {best.transform.position} を開ける（{Mathf.Sqrt(bd):0.0}m 先だった）");
            _lastChest = best;
            best.Interact(p, false, false);   // 罠の判定（ChestTrap.BeforeInteract）が前に入る
        }

        private void MobStar(string[] a)
        {
            Player p = Player.m_localPlayer;
            if (p == null || a.Length == 0 || ZNetScene.instance == null) return;
            GameObject pf = ZNetScene.instance.GetPrefab(a[0]);
            if (pf == null) { Expect("mobstar " + a[0], false, "prefab が無い"); return; }
            int stars = a.Length > 1 ? (int)ParseF(a[1], 0f) : 0;
            float dist = a.Length > 2 ? ParseF(a[2], 6f) : 6f;
            Vector3 fwd = p.transform.forward; fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            Vector3 pos = PlaceInSight(p, fwd.normalized, dist, out bool seen);
            Vector3 look = p.transform.position - pos; look.y = 0f;
            GameObject go = UnityEngine.Object.Instantiate(pf, pos, Quaternion.LookRotation(look.sqrMagnitude > 0.01f ? look.normalized : -fwd.normalized));
            Character ch = go.GetComponent<Character>();
            if (ch != null) { ch.SetLevel(stars + 1); _mobs.Add(ch); }
            Plugin.Log.LogInfo(T + $"uiscript: 敵を置いた {a[0]} 星 {stars} {pos}（自分から {Vector3.Distance(p.transform.position, pos):0.0}m・見通し {seen}・ダンジョンの中 {(ch != null && ch.InInterior())}）");
        }

        /// <summary>
        /// 見える所の床に置く: 向いている方から左右へ 30 度ずつ振り、距離も縮めながら、①床の高さが足元と 1.5m 以内 ②目の高さから見通せる（壁・床に遮られない）所を探す。
        /// 前は「向いている方へ dist 先の床」だけで、前が壁だと壁の向こうの低い部屋（床 2.6m 下）に置き、骸骨が気づかないまま 75 秒待った（2026-11-27 の E2E 2回目の J1・J2）。
        /// </summary>
        private static Vector3 PlaceInSight(Player p, Vector3 fwd, float dist, out bool seen)
        {
            Vector3 feet = p.transform.position, eye = feet + Vector3.up * 1.5f;
            int mask = LayerMask.GetMask("Default", "static_solid", "Default_small", "piece", "terrain", "viewblock");
            foreach (float d in new[] { dist, dist * 0.7f, dist * 0.45f })
            {
                for (int i = 0; i < 12; i++)
                {
                    float ang = (i % 2 == 0 ? 1f : -1f) * ((i + 1) / 2) * 30f;   // 0, -30, 30, -60, 60 … -180
                    Vector3 c = DeepDungeon.SafeSpot(feet + Quaternion.Euler(0f, ang, 0f) * fwd * d, 0);
                    if (Mathf.Abs(c.y - feet.y) > 1.5f) continue;
                    if (Physics.Linecast(eye, c + Vector3.up * 1.2f, mask, QueryTriggerInteraction.Ignore)) continue;
                    seen = true;
                    return c;
                }
            }
            seen = false;
            return DeepDungeon.SafeSpot(feet + fwd * dist, 0);
        }

        private void DungeonInfo()
        {
            Player p = Player.m_localPlayer;
            DungeonGenerator g = CurDg();
            if (p == null || g == null) { Plugin.Log.LogInfo(T + "uiscript: dungeoninfo ダンジョンの中にいない"); return; }
            ZDO z = DeepDungeon.Zdo(g);
            int n = z != null ? z.GetInt("evh_dd_nm", 0) : 0;
            var marks = Enumerable.Range(0, n).Select(i =>
            {
                int kk = z.GetInt($"evh_dd_k{i}", 0);
                return (kk == 0 ? "下" : kk == 1 ? "上" : kk == 3 ? "上り" : "端") + "@" + (z.GetVec3($"evh_dd_m{i}", Vector3.zero) - p.transform.position).magnitude.ToString("0", CultureInfo.InvariantCulture) + "m";
            }).ToArray();
            DungeonMapping.Map m = DungeonMapping.Build(g);
            int vis = m != null ? DungeonMapping.VisitedOf(m.Key).Count : -1;
            string[] kit = g.GetComponentsInChildren<Room>().Where(r => r.name.IndexOf("_kit_", StringComparison.OrdinalIgnoreCase) >= 0).Select(r => r.name.Replace("(Clone)", "")).ToArray();
            Plugin.Log.LogInfo(T + $"uiscript: dungeoninfo {Utils.GetPrefabName(g.gameObject)} 層 {DeepDungeon.LayerOf(g)}（位置で {DeepDungeon.LayerAt(p.transform.position)}）部屋 {g.GetComponentsInChildren<Room>().Length}・目印 [{string.Join(",", marks)}]・描いた部屋 {vis}/{(m != null ? m.Rooms.Count : -1)}・新しい部屋 [{string.Join(",", kit)}]・円形で選んだ出口 {DeepCircle_GetOpenConnection.Picked}・今日 {DeepDungeon.Today()}");
        }

        private void OpenLast()
        {
            Player p = Player.m_localPlayer;
            if (p == null || _lastChest == null) { Expect("openchest last", false, "前に開けた箱が無い"); return; }
            Plugin.Log.LogInfo(T + $"uiscript: 前の宝箱 {Utils.GetPrefabName(_lastChest.gameObject)} をもう一度開ける");
            _lastChest.Interact(p, false, false);
        }

        /// <summary>テスト用キャラのスキル（能力値・技・パッシブ・枠）を空に戻す（死中に活だけ残す）。品は払わない。</summary>
        private static void SkillReset()
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            var st = new SkillState { LastStandHave = true };
            p.m_customData[SkillState.Key] = st.Serialize();
            AccessTools.Field(typeof(SkillSystem), "_owner")?.SetValue(null, null);   // 覚えている状態を捨て、次の Of で読み直させる
            Plugin.Log.LogInfo(T + "uiscript: スキルを戻した（死中に活だけ残す）");
        }

        /// <summary>周りの敵の星の内訳（層の星の表と比べる材料・A7）。</summary>
        private static void StarInfo(float radius)
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            var by = Character.GetAllCharacters().Where(c => c != null && !c.IsPlayer() && !c.IsTamed() && Vector3.Distance(c.transform.position, p.transform.position) <= radius)
                .GroupBy(c => c.GetLevel() - 1).OrderBy(g => g.Key).Select(g => $"星{g.Key}={g.Count()}").ToArray();
            int layer = DeepDungeon.LayerAt(p.transform.position);
            Plugin.Log.LogInfo(T + $"uiscript: starinfo 層 {layer} の表 [{string.Join(",", DeepDungeon.Row(Mathf.Max(1, layer)).Select(v => v.ToString("0.#", CultureInfo.InvariantCulture)).ToArray())}]%・{radius:0}m 以内の敵 [{string.Join(",", by)}]");
        }

        private bool ExpectDungeon(Player p, string name, string k, string[] a)
        {
            Vector3 pos = p != null ? p.transform.position : Vector3.zero;
            switch (k)
            {
                case "layer":
                    {
                        int now = DeepDungeon.LayerAt(pos);
                        Expect(name, now == (int)ParseF(a[1], -1f), "今の層 " + now);
                        return true;
                    }
                case "rooms":
                    {
                        DungeonGenerator g = CurDg();
                        int n = g != null ? g.GetComponentsInChildren<Room>().Length : 0;
                        Expect(name, n >= (int)ParseF(a[1], 1f), "部屋 " + n);
                        return true;
                    }
                case "bodyrooms":   // expect bodyrooms <下限>: 行き止まりの蓋を除いた部屋の数（要件 R1 の数え方・2026-11-26）
                    {
                        DungeonGenerator g = CurDg();
                        int n = g != null ? g.GetComponentsInChildren<Room>().Count(r => r != null && !r.m_endCap) : 0;
                        Expect(name, n >= (int)ParseF(a.Length > 1 ? a[1] : "1", 1f), "蓋を除く部屋 " + n);
                        return true;
                    }
                case "mapped":
                    {
                        DungeonGenerator g = CurDg();
                        DungeonMapping.Map m = g != null ? DungeonMapping.Build(g) : null;
                        int n = m != null ? DungeonMapping.VisitedOf(m.Key).Count : 0;
                        int lo = (int)ParseF(a[1], 1f), hi = a.Length > 2 ? (int)ParseF(a[2], 9999f) : 9999;
                        Expect(name, n >= lo && n <= hi, $"描いた部屋 {n}/{(m != null ? m.Rooms.Count : 0)}");
                        return true;
                    }
                case "trail":   // expect trail <下限> [上限]: 今のダンジョンの通った道のマスの数（DungeonMapping.TrailOf・2026-11-25）
                    {
                        DungeonGenerator g = CurDg();
                        DungeonMapping.Map m = g != null ? DungeonMapping.Build(g) : null;
                        int n = m != null ? DungeonMapping.TrailOf(m.Key).Cells.Count : 0;
                        int lo = (int)ParseF(a[1], 1f), hi = a.Length > 2 ? (int)ParseF(a[2], 999999f) : 999999;
                        Expect(name, n >= lo && n <= hi, $"通った道のマス {n}");
                        return true;
                    }
                case "status":
                case "nostatus":
                    {
                        string want = a.Length > 1 ? a[1] : "";
                        List<StatusEffect> ses = p != null && p.GetSEMan() != null ? p.GetSEMan().GetStatusEffects() : new List<StatusEffect>();
                        bool has = ses.Any(s => s != null && (s.name.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0 || (s.m_name ?? "").IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0));
                        Expect(name, k == "status" ? has : !has, "状態 [" + string.Join(",", ses.Where(s => s != null).Select(s => s.name).ToArray()) + "]");
                        return true;
                    }
                case "enemies":
                    {
                        float r = a.Length > 2 ? ParseF(a[2], 20f) : 20f;
                        int n = Character.GetAllCharacters().Count(c => c != null && !c.IsPlayer() && !c.IsTamed() && !c.IsDead() && Vector3.Distance(c.transform.position, pos) <= r);
                        Expect(name, n <= (int)ParseF(a[1], 0f), $"{r:0}m 以内の敵 {n}");
                        return true;
                    }
                case "circle":
                    {
                        int n = DeepCircle_GetOpenConnection.Picked;
                        Expect(name, n >= (a.Length > 1 ? (int)ParseF(a[1], 1f) : 1), "円形の選び方で出口を選んだ回数 " + n + "（バニラの無作為 " + DeepCircle_GetOpenConnection.Fallback + "）");
                        return true;
                    }
                case "cfg":
                    {
                        // 節.キー [値]。節の番号が重なっている（297_SkillCheck と 297_DeepDungeon など）ので、名前まで一致する項目が読めているかを見る
                        string sk = a.Length > 1 ? a[1] : "";
                        int dot = sk.IndexOf('.');
                        string sec = dot > 0 ? sk.Substring(0, dot) : sk, key = dot > 0 ? sk.Substring(dot + 1) : "";
                        string got = null;
                        foreach (var info in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
                            if (info.Instance is Plugin pl)
                                foreach (var kv in pl.Config)
                                    if (kv.Key.Section == sec && kv.Key.Key == key) got = kv.Value.GetSerializedValue();
                        bool ok = got != null && (a.Length < 3 || string.Equals(got, a[2], StringComparison.OrdinalIgnoreCase));
                        Expect(name, ok, got == null ? "その項目が無い" : "値 " + got);
                        return true;
                    }
                case "center":   // 魔法の枝の ExpectCmd にも同じ名前がある（入ればそちらが先）
                    {
                        string msg = MessageHud.instance != null && MessageHud.instance.m_messageCenterText != null ? MessageHud.instance.m_messageCenterText.text ?? "" : "";
                        string want = string.Join(" ", a.Skip(1).ToArray());
                        // $ で始まる語はゲームの言語に訳した決まり文句の部分で比べる（例 $msg_door_needkey →「〜が必要です」の「が必要です」）
                        if (want.StartsWith("$", StringComparison.Ordinal) && Localization.instance != null) want = Localization.instance.Localize(want, "").Trim();
                        Expect(name, want.Length > 0 && msg.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0, "真ん中の知らせ「" + msg + "」・探した「" + want + "」");
                        return true;
                    }
                case "lognew":
                case "nolognew":
                    {
                        string s2 = string.Join(" ", a.Skip(1).ToArray());
                        List<string> hit = _tap.Find(s2, _mark);
                        Expect(name, k == "lognew" ? hit.Count > 0 : hit.Count == 0, $"印（{_mark} 行目）から {hit.Count} 行" + (hit.Count > 0 ? "（最初: " + Short(hit[0]) + "）" : ""));
                        return true;
                    }
                case "nearentrance":
                    {
                        if (_dg == null) { Expect(name, false, "前に入ったダンジョンが無い"); return true; }
                        Vector3 e = DeepDungeon.SurfaceEntrance(_dg);
                        float d = new Vector2(e.x - pos.x, e.z - pos.z).magnitude;
                        Expect(name, d <= (a.Length > 1 ? ParseF(a[1], 25f) : 25f), $"地上の入口 {e} まで水平 {d:0.0}m（高さ {pos.y:0}）");
                        return true;
                    }
                case "markers":
                    {
                        DungeonGenerator g = CurDg();
                        ZDO z = g != null ? DeepDungeon.Zdo(g) : null;
                        string kind = a.Length > 1 ? a[1] : "down";
                        int want = kind == "up" ? 1 : kind == "upone" ? 3 : kind == "edge" ? 2 : 0;
                        int n = 0, all = z != null ? z.GetInt("evh_dd_nm", 0) : 0;
                        for (int i = 0; i < all; i++) if (z.GetInt($"evh_dd_k{i}", 0) == want) n++;
                        int lo = a.Length > 2 ? (int)ParseF(a[2], 1f) : 1, hi = a.Length > 3 ? (int)ParseF(a[3], 999f) : 999;
                        Expect(name, n >= lo && n <= hi, $"目印 {kind} {n}（全 {all}）");
                        return true;
                    }
                case "markernear":   // expect markernear <種類> <距離m>: その種類の目印が1つ以上あり、全部が入口の部屋から 距離 m 以内（要件 R2「上り階段は入口の部屋・地上への口は入口の近く」・2026-11-26）
                    {
                        DungeonGenerator g = CurDg();
                        ZDO z = g != null ? DeepDungeon.Zdo(g) : null;
                        if (z == null) { Expect(name, false, "深層の層の中にいない"); return true; }
                        string kind = a.Length > 1 ? a[1] : "upone";
                        int want = kind == "up" ? 1 : kind == "upone" ? 3 : kind == "edge" ? 2 : 0;
                        float max = a.Length > 2 ? ParseF(a[2], 35f) : 35f;
                        Vector3 st = DeepDungeon.StartPos(g);
                        var ds = new List<float>();
                        for (int i = 0; i < z.GetInt("evh_dd_nm", 0); i++)
                            if (z.GetInt($"evh_dd_k{i}", 0) == want) ds.Add((z.GetVec3($"evh_dd_m{i}", Vector3.zero) - st).magnitude);
                        Expect(name, ds.Count > 0 && ds.All(d => d <= max),
                            $"目印 {kind} の入口からの距離 [{string.Join(",", ds.Select(d => d.ToString("0", CultureInfo.InvariantCulture)).ToArray())}]m（{max.ToString("0", CultureInfo.InvariantCulture)}m 以内）");
                        return true;
                    }
                case "downfar":
                    {
                        // 下り口が入口の部屋から遠い部屋にある: 入口の部屋からの距離が、いちばん遠い部屋の 割合 以上
                        DungeonGenerator g = CurDg();
                        ZDO z = g != null ? DeepDungeon.Zdo(g) : null;
                        if (z == null) { Expect(name, false, "深層の層の中にいない"); return true; }
                        Vector3 st = DeepDungeon.StartPos(g);
                        float far = DeepDungeon.Rooms(g).Where(r => !r.m_endCap).Select(r => (r.transform.position - st).magnitude).DefaultIfEmpty(0f).Max();
                        float ratio = a.Length > 1 ? ParseF(a[1], 0.6f) : 0.6f;
                        var ds = new List<float>();
                        for (int i = 0; i < z.GetInt("evh_dd_nm", 0); i++)
                            if (z.GetInt($"evh_dd_k{i}", 0) == 0) ds.Add((z.GetVec3($"evh_dd_m{i}", Vector3.zero) - st).magnitude);
                        Expect(name, ds.Count > 0 && ds.All(d => d >= far * ratio), $"下り口の距離 [{string.Join(",", ds.Select(d => d.ToString("0", CultureInfo.InvariantCulture)).ToArray())}]m・いちばん遠い部屋 {far:0}m");
                        return true;
                    }
                case "edgeradius":
                    {
                        DungeonGenerator g = CurDg();
                        ZDO z = g != null ? DeepDungeon.Zdo(g) : null;
                        if (z == null) { Expect(name, false, "深層の層の中にいない"); return true; }
                        Vector3 st = DeepDungeon.StartPos(g);
                        float min = a.Length > 1 ? ParseF(a[1], 40f) : DeepDungeonConfig.EdgeRadius.Value;
                        var ds = new List<float>();
                        for (int i = 0; i < z.GetInt("evh_dd_nm", 0); i++)
                            if (z.GetInt($"evh_dd_k{i}", 0) == 2) { Vector3 m = z.GetVec3($"evh_dd_m{i}", Vector3.zero); ds.Add(new Vector2(m.x - st.x, m.z - st.z).magnitude); }
                        Expect(name, ds.All(d => d >= min), $"端の口 {ds.Count} の入口からの水平距離 [{string.Join(",", ds.Select(d => d.ToString("0", CultureInfo.InvariantCulture)).ToArray())}]m（内側の口 {ds.Count(d => d < min)}）");
                        return true;
                    }
                case "zdo":
                    {
                        int now = ZDOMan.instance != null ? ZDOMan.instance.NrOfObjects() : 0;
                        int max = a.Length > 1 ? (int)ParseF(a[1], 0f) : 0;
                        Expect(name, now - _zdoMark <= max, $"ZDO {_zdoMark} → {now}（増え {now - _zdoMark}・上限 {max}）");
                        return true;
                    }
                case "onground":
                    Expect(name, p != null && p.IsOnGround(), "地に足 " + (p != null && p.IsOnGround()));
                    return true;
                case "trapratio":
                    {
                        DungeonGenerator g = CurDg();
                        if (g == null) { Expect(name, false, "ダンジョンの中にいない"); return true; }
                        Bounds b = DeepDungeon.BoundsOf(g);
                        int n = 0, trap = 0;
                        foreach (Container c in UnityEngine.Object.FindObjectsOfType<Container>())
                        {
                            if (c == null || !b.Contains(c.transform.position) || !ChestTrap.Eligible(c)) continue;
                            ZNetView nv = c.GetComponent<ZNetView>();
                            if (nv == null || !nv.IsValid()) continue;
                            n++;
                            if (ChestTrap.KindFor(nv.GetZDO().m_uid) != ChestTrapKind.None) trap++;
                        }
                        float r = n > 0 ? (float)trap / n : -1f;
                        Expect(name, n > 0 && r >= ParseF(a[1], 0f) && r <= ParseF(a[2], 1f), $"罠のある箱 {trap}/{n}（{r * 100f:0}%）");
                        return true;
                    }
                case "chestonly":
                    {
                        Container c = InventoryGui.instance != null ? Traverse.Create(InventoryGui.instance).Field("m_currentContainer").GetValue<Container>() : null;
                        if (c == null) { Expect(name, false, "箱の欄が開いていない"); return true; }
                        string[] okw = (a.Length > 1 ? a[1] : "").Split(',');
                        var items = c.GetInventory().GetAllItems().Select(i => i.m_dropPrefab != null ? i.m_dropPrefab.name : i.m_shared.m_name).ToList();
                        var bad = items.Where(n => !okw.Any(w => w.Length > 0 && n.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
                        Expect(name, items.Count > 0 && bad.Count == 0, $"中身 [{string.Join(",", items.ToArray())}]・許していない物 [{string.Join(",", bad.ToArray())}]");
                        return true;
                    }
                case "floor":
                    {
                        float d = DeepDungeon.FloorBelow(pos);
                        float max = a.Length > 1 ? ParseF(a[1], 1.5f) : 1.5f;
                        Expect(name, d >= -0.5f && d <= max, "床まで " + d.ToString("0.00", CultureInfo.InvariantCulture) + "m");
                        return true;
                    }
            }
            return false;
        }
    }
}
