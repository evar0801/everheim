using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **ボスのリモコン**（[V-093]）。コンソールから技を名指しで撃たせる。
    ///
    /// 作者の問い:「デバッグで自分がボスを操作できるようになるツール作るべき？」
    /// ⇒ **「憑依」ではなく「リモコン」**にした。
    ///
    /// | | 実装 | 確認の速さ |
    /// |---|---|---|
    /// | **リモコン**（これ） | 軽い | **10秒**。技を選んで撃って見るだけ |
    /// | 憑依（ボスを直接操作） | 重い（カメラ・入力・ZDO所有権） | リモコンとほぼ同じ |
    ///
    /// 🔴 **連携攻撃を作るなら事実上必須。** 「体力30%以下で咆哮→踏みつけ→掴み」が正しい順で出るかを、
    /// HP を削って待ちながら確認するのは現実的ではない。
    ///
    /// ## コマンド
    ///
    /// <code>
    ///   everheim_list  [生物名]              近くの生き物の技を一覧する（既定 gd_king）
    ///   everheim_cast  &lt;技名&gt; [生物名]        その技を1回撃たせる
    ///   everheim_combo [セット番号] [生物名]   連携を強制発動（1/2/3。省略でランダム）
    ///   everheim_hp    &lt;割合&gt; [生物名]        体力を割合で設定する（0.3 で 30%）
    /// </code>
    ///
    /// 🔴 **チートコマンド扱い**（`IsCheat = true`）。`devcommands` が有効なときだけ使える。
    /// 🔴 **一番近い個体**に効く。複数居るときは狙った個体の近くで撃つ。
    /// </summary>
    internal static class RemoteConfig
    {
        public const string Section = "59_Remote";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> Radius;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "🔴 ボスのリモコン（コンソールコマンド）。技を名指しで撃たせて見た目を確かめる。\n" +
                "devcommands が有効なときだけ使える。本番で害は無いが、切りたければ false。");

            Radius = config.Bind(
                Section, "Radius", 60f,
                new ConfigDescription(
                    "コマンドが対象を探す半径（m）。この中で一番近い個体に効く。",
                    new AcceptableValueRange<float>(5f, 500f)));
        }
    }

    internal static class Remote
    {
        private const string DefaultWho = "gd_king";

        private static bool On =>
            RemoteConfig.Enabled != null && RemoteConfig.Enabled.Value;

        /// <summary>一番近い対象を探す。</summary>
        private static Humanoid Find(string who, out string found)
        {
            found = null;
            Player p = Player.m_localPlayer;
            if (p == null) return null;

            float r = RemoteConfig.Radius.Value;
            Humanoid best = null;
            float bestD = float.MaxValue;

            foreach (Character c in Character.GetAllCharacters())
            {
                if (c == null || c.IsDead()) continue;
                var h = c as Humanoid;
                if (h == null) continue;

                string n = h.name.Replace("(Clone)", "");
                if (!string.Equals(n, who, StringComparison.OrdinalIgnoreCase)) continue;

                float d = Vector3.Distance(p.transform.position, h.transform.position);
                if (d > r || d >= bestD) continue;
                best = h; bestD = d; found = n;
            }
            return best;
        }

        /// <summary>🔴 `ConsoleEvent` は `void (ConsoleEventArgs)`。Terminal は Context から取る。</summary>
        private static Terminal T(Terminal.ConsoleEventArgs args)
        {
            return args.Context != null ? args.Context : Console.instance;
        }

        private static string Arg(Terminal.ConsoleEventArgs args, int i, string dflt)
        {
            return (args.Length > i && args[i].Length > 0) ? args[i] : dflt;
        }

        public static void List(Terminal.ConsoleEventArgs args)
        {
            string who = Arg(args, 1, DefaultWho);
            string found;
            Humanoid h = Find(who, out found);
            if (h == null) { T(args).AddString($"[Everheim] 「{who}」が近くに居ない（半径 {RemoteConfig.Radius.Value}m）。"); return; }

            var sb = new StringBuilder();
            sb.AppendLine($"[Everheim] {found} の技:");
            foreach (GameObject item in EachItem(h))
            {
                Attack a = BossFights.AttackOf(item);
                ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(item);
                if (a == null || sh == null) continue;
                sb.AppendLine(
                    $"  {item.name}   anim={a.m_attackAnimation} 間隔={ServerConfig.Num(sh.m_aiAttackInterval)}s" +
                    (sh.m_aiMaxHealthPercentage < 1f ? $" 体力{ServerConfig.Num(sh.m_aiMaxHealthPercentage * 100f)}%以下" : ""));
            }
            sb.AppendLine($"  体力 {ServerConfig.Num(h.GetHealth())} / {ServerConfig.Num(h.GetMaxHealth())}" +
                          $"（{ServerConfig.Num(h.GetHealth() / Mathf.Max(1f, h.GetMaxHealth()) * 100f)}%）");
            T(args).AddString(sb.ToString());
        }

        public static void Cast(Terminal.ConsoleEventArgs args)
        {
            if (args.Length < 2) { T(args).AddString("使い方: everheim_cast <技名> [生物名]"); return; }
            string attack = args[1];
            string who = Arg(args, 2, DefaultWho);

            string found;
            Humanoid h = Find(who, out found);
            if (h == null) { T(args).AddString($"[Everheim] 「{who}」が近くに居ない。"); return; }

            GameObject item = BossFights.FindItem(h, attack);
            if (item == null)
            {
                T(args).AddString($"[Everheim] 「{attack}」が {found} に無い。everheim_list で一覧を見る。");
                return;
            }

            ItemDrop drop = item.GetComponent<ItemDrop>();
            if (drop == null || drop.m_itemData == null) { T(args).AddString("[Everheim] 中身が取れない。"); return; }

            h.EquipItem(drop.m_itemData, false);
            // 🔴 `StartAttack(null, false)` で今持っている武器の攻撃を始める。
            //    ターゲットが無くても振る（見た目の確認が目的なので、当たらなくてよい）。
            bool ok = h.StartAttack(null, false);
            T(args).AddString(ok
                ? $"[Everheim] {found} に「{attack}」を撃たせた（anim={BossFights.AttackOf(item)?.m_attackAnimation}）。"
                : $"[Everheim] 🔴 「{attack}」を始められなかった（攻撃中／スタミナ／地面判定のどれか）。");
        }

        public static void ComboCmd(Terminal.ConsoleEventArgs args)
        {
            string set = Arg(args, 1, "");
            string who = Arg(args, 2, DefaultWho);

            string found;
            Humanoid h = Find(who, out found);
            if (h == null) { T(args).AddString($"[Everheim] 「{who}」が近くに居ない。"); return; }

            int n = 0;
            if (set.Length > 0 && !int.TryParse(set, out n)) n = 0;

            string msg = Combo.ForceStart(h, n);
            T(args).AddString($"[Everheim] {found}: {msg}");
        }

        public static void Hp(Terminal.ConsoleEventArgs args)
        {
            if (args.Length < 2) { T(args).AddString("使い方: everheim_hp <割合 0〜1> [生物名]"); return; }
            float ratio;
            if (!float.TryParse(args[1], System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out ratio))
            { T(args).AddString("[Everheim] 割合が読めない（例: 0.3）。"); return; }

            string who = Arg(args, 2, DefaultWho);
            string found;
            Humanoid h = Find(who, out found);
            if (h == null) { T(args).AddString($"[Everheim] 「{who}」が近くに居ない。"); return; }

            float target = h.GetMaxHealth() * Mathf.Clamp01(ratio);
            h.SetHealth(target);
            T(args).AddString($"[Everheim] {found} の体力を {ServerConfig.Num(target)}" +
                        $"（{ServerConfig.Num(Mathf.Clamp01(ratio) * 100f)}%）にした。");
        }

        /// <summary>🔴 誰がいちばん厄介と見なされているかを出す（`61_Threat` の帳簿）。</summary>
        public static void ThreatCmd(Terminal.ConsoleEventArgs args)
        {
            string who = Arg(args, 1, DefaultWho);
            string found;
            Humanoid h = Find(who, out found);
            if (h == null) { T(args).AddString($"[Everheim] 「{who}」が近くに居ない。"); return; }
            T(args).AddString($"[Everheim] {found} の" + Threat.Describe(h));
        }

        // ------------------------------------------------------------------
        // 🔴 眠っているモーションを「目で見る」ためのコマンド（[V-153]）
        //
        // 作者:「眠っているモーションを確認するのがめんどすぎて、遊べるモーションなのか観測できていない」
        // `MotionPlayTest` は「トリガーが本物か」を**ログの数値**で判定する道具で、
        // 「遊べるか（見た目）」を見る道具ではなかった。ここはその空白を埋める。
        //
        //   everheim_clips [生物名]            全クリップを一覧。攻撃で使われていないものに ★ を付ける
        //   everheim_play  <クリップ> [生物名]  そのクリップを再生する（必ず見える2段構え）
        //   everheim_reel  [生物名] [秒]        全クリップを順に再生する（既定 3秒ずつ）
        //   everheim_reset [生物名]             差し替えを元に戻す
        // ------------------------------------------------------------------

        /// <summary>差し替える前の controller。reset で戻すために覚えておく。</summary>
        private static readonly Dictionary<Animator, RuntimeAnimatorController> _original =
            new Dictionary<Animator, RuntimeAnimatorController>();

        /// <summary>
        /// 差し替えに使う「枠」＝元の controller で流れていたクリップ名。**最初の1回で固定する。**
        /// 🔴 毎回「今流れているクリップ」を取ると、2本目以降は差し替え後の名前が返り、
        ///    AOC のキー（元のクリップ名）とずれて壊れる。
        /// </summary>
        private static readonly Dictionary<Animator, string> _host =
            new Dictionary<Animator, string>();

        private static Coroutine _reel;

        private static Animator AnimOf(Humanoid h)
        {
            return h != null ? h.GetComponentInChildren<Animator>(true) : null;
        }

        /// <summary>重複を除いた全クリップ（元の controller から取る。差し替え後の名前に惑わされないため）。</summary>
        private static List<AnimationClip> ClipsOf(Animator anim)
        {
            var list = new List<AnimationClip>();
            RuntimeAnimatorController rac;
            if (!_original.TryGetValue(anim, out rac)) rac = anim.runtimeAnimatorController;
            if (rac == null || rac.animationClips == null) return list;
            var seen = new HashSet<string>();
            foreach (AnimationClip c in rac.animationClips)
                if (c != null && seen.Add(c.name)) list.Add(c);
            list.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            return list;
        }

        /// <summary>攻撃で実際に呼ばれている anim 名（★ の判定に使う）。</summary>
        private static HashSet<string> UsedByAttacks(Humanoid h)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (GameObject item in EachItem(h))
            {
                Attack a = BossFights.AttackOf(item);
                if (a != null && !string.IsNullOrEmpty(a.m_attackAnimation)) used.Add(a.m_attackAnimation);
            }
            return used;
        }

        private static string CurrentClip(Animator anim)
        {
            var infos = anim.GetCurrentAnimatorClipInfo(0);
            return (infos != null && infos.Length > 0 && infos[0].clip != null) ? infos[0].clip.name : "";
        }

        public static void ClipsCmd(Terminal.ConsoleEventArgs args)
        {
            string who = Arg(args, 1, DefaultWho);
            string found;
            Humanoid h = Find(who, out found);
            if (h == null) { T(args).AddString($"[Everheim] 「{who}」が近くに居ない（半径 {RemoteConfig.Radius.Value}m）。"); return; }
            Animator anim = AnimOf(h);
            if (anim == null) { T(args).AddString($"[Everheim] {found} に Animator が無い。"); return; }

            List<AnimationClip> clips = ClipsOf(anim);
            HashSet<string> used = UsedByAttacks(h);
            var sb = new StringBuilder();
            sb.AppendLine($"[Everheim] {found} のクリップ {clips.Count} 本（isHuman={anim.isHuman}）:");
            int sleeping = 0;
            foreach (AnimationClip c in clips)
            {
                // 🔴 ★ は「攻撃の anim 名と一致しない」だけの印。移動・待機も ★ になるので、
                //    ★＝未使用の攻撃 とは限らない。見て判断する。
                bool star = !used.Contains(c.name);
                if (star) sleeping++;
                sb.AppendLine($"  {(star ? "★" : "  ")} {c.name}   {ServerConfig.Num(c.length)}s" +
                              (c.isLooping ? " ループ" : ""));
            }
            sb.AppendLine($"  ★ {sleeping} 本（攻撃の anim 名と一致しないもの。待機・移動も含む）");
            sb.AppendLine("  見る: everheim_play <名前> " + found + "   全部: everheim_reel " + found);
            T(args).AddString(sb.ToString());
        }

        /// <summary>
        /// 🔴 **必ず見える2段構え**。
        /// ① `Animator.Play(名前)` — state 名がクリップ名と同じなら、これで流れる
        /// ② ①で変わらなければ、**いま流れているクリップを目的のクリップに差し替える**
        ///    （AnimatorOverrideController。待機が置き換わるので、ずっと流れて見やすい）
        /// </summary>
        private static IEnumerator PlayOne(Animator anim, AnimationClip clip, Terminal t, string who)
        {
            string before = CurrentClip(anim);
            anim.Play(clip.name, 0, 0f);
            yield return new WaitForSeconds(0.25f);

            if (CurrentClip(anim) == clip.name)
            {
                t.AddString($"[Everheim] ▶ {who}「{clip.name}」（{ServerConfig.Num(clip.length)}s）— そのまま再生できた");
                yield break;
            }

            // ② 差し替え。元の controller と枠は**初回だけ**覚える
            if (!_original.ContainsKey(anim)) _original[anim] = anim.runtimeAnimatorController;
            string host;
            if (!_host.TryGetValue(anim, out host))
            {
                host = before.Length > 0 ? before : CurrentClip(anim);
                if (host.Length == 0)
                {
                    t.AddString($"[Everheim] 🔴 「{clip.name}」: 今流れているクリップが取れず、差し替えられなかった。");
                    yield break;
                }
                _host[anim] = host;
            }

            // 🔴 `MotionPack.AocFor` は使わない。あれは長老の自作モーション用に差し替え済みの AOC を
            //    使い回すので、書き込むと MotionPack 側を汚す。**元の controller から毎回作り直す。**
            var aoc = new AnimatorOverrideController(_original[anim]);
            aoc[host] = clip;
            anim.runtimeAnimatorController = aoc;
            anim.Play(0, 0, 0f);
            t.AddString($"[Everheim] ▶ {who}「{clip.name}」（{ServerConfig.Num(clip.length)}s）" +
                        $"— 🔵 state 名では呼べなかったので「{host}」の枠に差し替えて再生。戻す: everheim_reset {who}");
        }

        public static void PlayCmd(Terminal.ConsoleEventArgs args)
        {
            if (args.Length < 2) { T(args).AddString("使い方: everheim_play <クリップ名> [生物名]（名前は everheim_clips で見る）"); return; }
            string name = args[1];
            string who = Arg(args, 2, DefaultWho);
            string found;
            Humanoid h = Find(who, out found);
            if (h == null) { T(args).AddString($"[Everheim] 「{who}」が近くに居ない。"); return; }
            Animator anim = AnimOf(h);
            if (anim == null) { T(args).AddString($"[Everheim] {found} に Animator が無い。"); return; }

            AnimationClip clip = ClipsOf(anim).Find(c => string.Equals(c.name, name, StringComparison.OrdinalIgnoreCase));
            if (clip == null) { T(args).AddString($"[Everheim] 「{name}」が {found} に無い。everheim_clips {found} で一覧を見る。"); return; }

            Terminal t = T(args);
            t.StartCoroutine(PlayOne(anim, clip, t, found));
        }

        private static IEnumerator Reel(Animator anim, List<AnimationClip> clips, float sec, Terminal t, string who)
        {
            t.AddString($"[Everheim] 🎬 {who} の全 {clips.Count} 本を {ServerConfig.Num(sec)}秒ずつ流す。止める: everheim_reset {who}");
            for (int i = 0; i < clips.Count; i++)
            {
                if (anim == null) yield break;
                t.AddString($"[Everheim] ({i + 1}/{clips.Count})");
                yield return PlayOne(anim, clips[i], t, who);
                // 🔴 クリップより短く切ると「最後まで見ていないのに判断する」ことになる。長い方に合わせる
                yield return new WaitForSeconds(Mathf.Max(sec, clips[i].length));
            }
            Restore(anim);
            t.AddString($"[Everheim] 🎬 {who} 終わり。元に戻した。");
            _reel = null;
        }

        public static void ReelCmd(Terminal.ConsoleEventArgs args)
        {
            string who = Arg(args, 1, DefaultWho);
            float sec = 3f;
            if (args.Length > 2)
                float.TryParse(args[2], System.Globalization.NumberStyles.Float,
                               System.Globalization.CultureInfo.InvariantCulture, out sec);
            sec = Mathf.Clamp(sec, 0.5f, 30f);

            string found;
            Humanoid h = Find(who, out found);
            if (h == null) { T(args).AddString($"[Everheim] 「{who}」が近くに居ない。"); return; }
            Animator anim = AnimOf(h);
            if (anim == null) { T(args).AddString($"[Everheim] {found} に Animator が無い。"); return; }

            Terminal t = T(args);
            if (_reel != null) { t.StopCoroutine(_reel); _reel = null; }
            _reel = t.StartCoroutine(Reel(anim, ClipsOf(anim), sec, t, found));
        }

        private static void Restore(Animator anim)
        {
            RuntimeAnimatorController rac;
            if (anim != null && _original.TryGetValue(anim, out rac))
            {
                anim.runtimeAnimatorController = rac;
                _original.Remove(anim);
            }
            if (anim != null) _host.Remove(anim);
        }

        public static void ResetCmd(Terminal.ConsoleEventArgs args)
        {
            string who = Arg(args, 1, DefaultWho);
            string found;
            Humanoid h = Find(who, out found);
            Terminal t = T(args);
            if (_reel != null) { t.StopCoroutine(_reel); _reel = null; }
            if (h == null) { t.AddString($"[Everheim] 「{who}」が近くに居ない（止めるだけ止めた）。"); return; }
            Restore(AnimOf(h));
            t.AddString($"[Everheim] {found} を元に戻した。");
        }

        private static IEnumerable<GameObject> EachItem(Humanoid h)
        {
            if (h.m_defaultItems != null)
                foreach (GameObject g in h.m_defaultItems) if (g != null) yield return g;
            if (h.m_randomWeapon != null)
                foreach (GameObject g in h.m_randomWeapon) if (g != null) yield return g;
            if (h.m_randomSets != null)
                foreach (Humanoid.ItemSet s in h.m_randomSets)
                    if (s != null && s.m_items != null)
                        foreach (GameObject g in s.m_items) if (g != null) yield return g;
        }

        public static void Install()
        {
            if (!On) return;
            new Terminal.ConsoleCommand("everheim_list",
                "[生物名] 近くの生き物の技を一覧する（既定 gd_king）",
                List);

            new Terminal.ConsoleCommand("everheim_cast",
                "<技名> [生物名] その技を1回撃たせる",
                Cast, isCheat: true);

            new Terminal.ConsoleCommand("everheim_combo",
                "[セット番号1-3] [生物名] 連携攻撃を強制発動する",
                ComboCmd, isCheat: true);

            new Terminal.ConsoleCommand("everheim_hp",
                "<割合0-1> [生物名] 体力を割合で設定する（連携の解禁を試すのに使う）",
                Hp, isCheat: true);

            new Terminal.ConsoleCommand("everheim_threat",
                "[生物名] 誰がいちばん厄介と見なされているかを出す",
                ThreatCmd);

            // 🔴 眠っているモーションを目で見る（[V-153]）
            new Terminal.ConsoleCommand("everheim_clips",
                "[生物名] 全クリップを一覧する（攻撃で使われていないものに ★）",
                ClipsCmd);

            new Terminal.ConsoleCommand("everheim_play",
                "<クリップ名> [生物名] そのクリップを再生する",
                PlayCmd, isCheat: true);

            new Terminal.ConsoleCommand("everheim_reel",
                "[生物名] [秒] 全クリップを順に再生する（既定3秒ずつ）",
                ReelCmd, isCheat: true);

            new Terminal.ConsoleCommand("everheim_reset",
                "[生物名] 再生の差し替えを元に戻す／reel を止める",
                ResetCmd, isCheat: true);

            Plugin.Log.LogInfo(
                "[Everheim/remote] コンソールコマンドを9つ足した: " +
                "everheim_list / everheim_cast / everheim_combo / everheim_hp / everheim_threat / " +
                "everheim_clips / everheim_play / everheim_reel / everheim_reset");
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    public static class Terminal_InitTerminal_Remote
    {
        [NoCarry] private static bool _done;   // コマンドの登録の印（差し替えたら登録し直す）

        private static void Postfix()
        {
            if (_done) return;
            _done = true;
            try { Remote.Install(); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/remote] コマンドの登録に失敗した: {e.Message}"); }
        }
    }
}
