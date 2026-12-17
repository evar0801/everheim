using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// **作者が自分で作ったモーションを読み込む仕組み**（2026-09-13）。
    ///
    /// 役割分担:
    ///   作者  … Unity でクリップを作り、AssetBundle に書き出す ＋ `.motion` を1枚書く
    ///   Everheim … 🔴 **それ以外を全部やる**
    ///              （読み込み・当たり判定イベントの付与・Animator への差し込み・
    ///                Attack の生成と登録・AI への接続・起動ログでの検証）
    ///
    /// 🔴 なぜ AssetBundle なのか（一次ソース）:
    ///   Unity 公式 (AnimationClip.SetCurve): 「SetCurve は legacy クリップでしかランタイムで動かない」
    ///   ⇒ ランタイムで作るクリップは **generic にしかならない**（`set_humanMotion` が存在しない）。
    ///     ボスは Humanoid（`gd_king` は `isHuman=True`）なので、骨の回転カーブは
    ///     avatar のリターゲットに上書きされる。
    ///   ⇒ **Humanoid のクリップは Unity Editor で作って束ねるしかない。**
    ///
    ///   Valheim-Modding 公式 Wiki: 「ランタイムに Animator へ AnimationClip を追加するのは不可能」
    ///                              「OverrideController は元と同数のクリップを持つ必要がある」
    ///   ⇒ **差し替え（mode=replace）では新しいトリガーは増やせない。**
    ///     増やしたいなら **AnimatorController ごと差し替える**（mode=controller）。
    ///     こちらは Unity フォーラムの一次情報で「インスタンス化しなければ代入できる」と確認済み。
    ///
    /// 🔴 **まだ実機で通していない**（2026-09-13 時点）。書き出した bundle が1つも無いため。
    ///   最初の1本が通るまでは「用意した」であって「動いた」ではない。
    /// </summary>
    internal static class MotionPackConfig
    {
        public const string Section = "53_MotionPacks";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Folder;
        public static ConfigEntry<bool> Verbose;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "自作モーション（`.motion` ＋ AssetBundle）を読み込む。\n" +
                "🔴 置いていなければ何もしない。既定で true にしてあるのは、\n" +
                "   置いたのに読まれない、という事故を防ぐため。");

            Folder = config.Bind(
                Section, "Folder", "Everheim/motions",
                "`.motion` と AssetBundle を置く場所。BepInEx の config フォルダからの相対。\n" +
                "既定なら `BepInEx/config/Everheim/motions/`。");

            Verbose = config.Bind(
                Section, "Verbose", true,
                "読み込みの詳細をログに出す。🔴 **切らないほうがいい**。\n" +
                "ログに出ていないものは `tools/everheim_check.py` が検査できない。");
        }
    }

    /// <summary>`.motion` 1枚ぶんの中身。</summary>
    internal sealed class MotionSpec
    {
        public string File = "";
        public readonly Dictionary<string, string> Kv =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public string S(string key, string dflt = "")
        {
            string v;
            return Kv.TryGetValue(key, out v) && v.Length > 0 ? v : dflt;
        }

        public float F(string key, float dflt)
        {
            string v;
            float f;
            if (Kv.TryGetValue(key, out v) &&
                float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out f))
                return f;
            return dflt;
        }

        public bool Has(string key)
        {
            string v;
            return Kv.TryGetValue(key, out v) && v.Length > 0;
        }

        /// <summary>`key = value` 形式。`#` から行末まではコメント。</summary>
        public static MotionSpec Parse(string path)
        {
            var spec = new MotionSpec { File = Path.GetFileName(path) };
            // 🔴 `File` はこのクラスのフィールド名と衝突するので完全修飾する。
            foreach (string raw in System.IO.File.ReadAllLines(path))
            {
                string line = raw;
                int hash = line.IndexOf('#');
                if (hash >= 0) line = line.Substring(0, hash);
                line = line.Trim();
                if (line.Length == 0) continue;

                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim();
                string v = line.Substring(eq + 1).Trim();
                if (k.Length > 0) spec.Kv[k] = v;
            }
            return spec;
        }
    }

    internal static class MotionPack
    {
        /// <summary>同じ bundle を2回開かない（2回目は Unity が例外を投げる）。</summary>
        private static readonly Dictionary<string, AssetBundle> _bundles =
            new Dictionary<string, AssetBundle>(StringComparer.OrdinalIgnoreCase);

        /// <summary>クリーチャーごとに差し替え表を1つ持ち、まとめて当てる。</summary>
        private static readonly Dictionary<Animator, AnimatorOverrideController> _aocs =
            new Dictionary<Animator, AnimatorOverrideController>();

        public static string Root()
        {
            return Path.Combine(BepInEx.Paths.ConfigPath, MotionPackConfig.Folder.Value);
        }

        public static AssetBundle OpenBundle(string dir, string name)
        {
            AssetBundle b;
            if (_bundles.TryGetValue(name, out b)) return b;

            string p = Path.Combine(dir, name);
            if (!File.Exists(p))
            {
                Plugin.Log.LogWarning($"[Everheim/motion] AssetBundle が無い: {p}");
                return null;
            }

            b = AssetBundle.LoadFromFile(p);
            if (b == null)
            {
                Plugin.Log.LogWarning(
                    $"[Everheim/motion] AssetBundle を開けなかった: {name}。" +
                    "🔴 Unity の版が違うと開けない（ゲームは Unity 6000.0.75f1）。");
                return null;
            }
            _bundles[name] = b;
            return b;
        }

        /// <summary>`OnAttackTrigger@0.55, Hit@1.2` を読む。</summary>
        public static AnimationEvent[] ParseEvents(string s)
        {
            if (string.IsNullOrEmpty(s)) return new AnimationEvent[0];

            var list = new List<AnimationEvent>();
            foreach (string part in s.Split(','))
            {
                string t = part.Trim();
                if (t.Length == 0) continue;

                int at = t.LastIndexOf('@');
                if (at <= 0)
                {
                    Plugin.Log.LogWarning(
                        $"[Everheim/motion] events の書き方が違う: 「{t}」。" +
                        "`関数名@秒` の形で書く（例 `OnAttackTrigger@0.55`）。");
                    continue;
                }

                string fn = t.Substring(0, at).Trim();
                float time;
                if (!float.TryParse(t.Substring(at + 1).Trim(),
                        NumberStyles.Float, CultureInfo.InvariantCulture, out time))
                {
                    Plugin.Log.LogWarning($"[Everheim/motion] events の秒が読めない: 「{t}」");
                    continue;
                }

                var ev = new AnimationEvent();
                ev.functionName = fn;
                ev.time = time;
                list.Add(ev);
            }
            return list.ToArray();
        }

        /// <summary>
        /// 🔴 **足すのではなく、まるごと置き換える。**
        /// `AddEvent` は「アプリ終了まで残る」ので、起動のたびに足すと**二重に刺さる**
        /// （Everheim は過去に二重適用のバグを実際に出している）。
        /// </summary>
        public static void SetEvents(AnimationClip clip, AnimationEvent[] evs)
        {
            clip.events = evs;
        }

        /// <summary>この回でもう元へ戻した Animator。</summary>
        private static readonly HashSet<Animator> _freshThisPass = new HashSet<Animator>();

        /// <summary>
        /// ZNetScene.Awake（ワールドに入るたび）の頭で呼ぶ。2026-11-14: 2回目からは前の回に差し替えた controller を「バニラ」として読み、
        /// 自作の枠まで「引き継いだ」と数えていた（7/12 → 12/12）。元の controller を控えて、毎回そこから組み立てる。
        /// </summary>
        public static void BeginPass()
        {
            _freshThisPass.Clear();
            _aocs.Clear();
        }

        /// <summary>この回で初めて触る Animator なら、控えた元の controller へ戻す（控えが無ければ今のを控える）。</summary>
        public static void Fresh(Animator anim)
        {
            if (anim == null || !_freshThisPass.Add(anim)) return;
            RuntimeAnimatorController orig = global::Everheim.Orig.Get(global::Everheim.Orig.Key(anim, "runtimeAnimatorController"), anim.runtimeAnimatorController);
            if (orig != null && anim.runtimeAnimatorController != orig) anim.runtimeAnimatorController = orig;
        }

        public static AnimatorOverrideController AocFor(Animator anim)
        {
            AnimatorOverrideController aoc;
            if (_aocs.TryGetValue(anim, out aoc)) return aoc;

            RuntimeAnimatorController rac = anim.runtimeAnimatorController;
            if (rac == null) return null;

            // 🔴 すでに差し替え済みのものを二重に包まない。
            aoc = rac as AnimatorOverrideController;
            if (aoc == null)
                aoc = new AnimatorOverrideController(rac);

            _aocs[anim] = aoc;
            return aoc;
        }

        public static Attack.AttackType ParseType(string s, Attack.AttackType dflt)
        {
            if (string.IsNullOrEmpty(s)) return dflt;
            try { return (Attack.AttackType)Enum.Parse(typeof(Attack.AttackType), s.Trim(), true); }
            catch
            {
                Plugin.Log.LogWarning(
                    $"[Everheim/motion] attack.type 「{s}」が読めない。" +
                    "使えるのは Horizontal / Vertical / Area / Projectile / None など。");
                return dflt;
            }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_MotionPack
    {
        private static void Postfix(ZNetScene __instance)
        {
            if (MotionPackConfig.Enabled == null || !MotionPackConfig.Enabled.Value) return;
            if (__instance == null || __instance.m_prefabs == null) return;

            string dir = MotionPack.Root();
            if (!Directory.Exists(dir))
            {
                if (MotionPackConfig.Verbose.Value)
                    Plugin.Log.LogInfo($"[Everheim/motion] 置き場が無いので何もしない: {dir}");
                return;
            }

            string[] files = Directory.GetFiles(dir, "*.motion");
            if (files.Length == 0)
            {
                if (MotionPackConfig.Verbose.Value)
                    Plugin.Log.LogInfo($"[Everheim/motion] .motion が1枚も無い: {dir}");
                return;
            }

            int ok = 0, ng = 0;
            MotionPack.BeginPass();
            for (int i = 0; i < files.Length; i++)
            {
                try
                {
                    if (Apply(__instance, dir, MotionSpec.Parse(files[i]))) ok++;
                    else ng++;
                }
                catch (Exception e)
                {
                    ng++;
                    Plugin.Log.LogWarning(
                        $"[Everheim/motion] {Path.GetFileName(files[i])} で落ちた: {e.GetType().Name}: {e.Message}");
                }
            }

            Plugin.Log.LogInfo($"[Everheim/motion] 自作モーションを {ok} 件入れた（失敗 {ng} 件 / 全 {files.Length} 枚）。");
        }

        private static bool Apply(ZNetScene scene, string dir, MotionSpec s)
        {
            string who = s.S("creature");
            if (who.Length == 0)
            {
                Plugin.Log.LogWarning($"[Everheim/motion] {s.File}: `creature` が空。");
                return false;
            }

            GameObject target = null;
            for (int i = 0; i < scene.m_prefabs.Count; i++)
            {
                GameObject go = scene.m_prefabs[i];
                if (go != null && go.name == who) { target = go; break; }
            }
            if (target == null)
            {
                Plugin.Log.LogWarning($"[Everheim/motion] {s.File}: クリーチャー「{who}」が見つからない。");
                return false;
            }

            Humanoid hum = target.GetComponent<Humanoid>();
            Animator anim = target.GetComponentInChildren<Animator>(true);
            if (anim == null)
            {
                Plugin.Log.LogWarning($"[Everheim/motion] {s.File}: {who} に Animator が無い。");
                return false;
            }
            MotionPack.Fresh(anim);   // この回で初めてなら、控えた元の controller へ戻してから組み立てる

            // 🔴 コントローラはクリップを別 bundle に置くと依存になる。先に開いておかないと motion が null になる。
            string deps = s.S("deps");
            if (deps.Length > 0)
                foreach (string d in deps.Split(','))
                    if (d.Trim().Length > 0 && MotionPack.OpenBundle(dir, d.Trim()) == null)
                        Plugin.Log.LogWarning($"[Everheim/motion] {s.File}: 依存 bundle「{d.Trim()}」を開けない。");

            // 🔴 `bundle` を書かない `.motion` もある。
            //    ＝**バニラに既にあるクリップを、誰も引いていない「空きトリガー」経由で攻撃にするだけ**の場合。
            //    この道なら自作クリップが1本も要らない（枠の一覧は `tools/motion_slots.py`）。
            AssetBundle bundle = null;
            if (s.Has("bundle"))
            {
                bundle = MotionPack.OpenBundle(dir, s.S("bundle"));
                if (bundle == null) return false;
            }

            // ---- ① Animator 側 ----
            string ctrlName = s.S("controller");
            string clipName = s.S("clip");
            AnimationClip clip = null;

            if (ctrlName.Length > 0)
            {
                // 🔴 コントローラごと差し替え＝**新しいトリガーを足せる唯一の道**。
                var rac = bundle.LoadAsset<RuntimeAnimatorController>(ctrlName);
                if (rac == null)
                {
                    Plugin.Log.LogWarning(
                        $"[Everheim/motion] {s.File}: bundle に AnimatorController「{ctrlName}」が無い。");
                    return false;
                }
                // 🔴 **バニラのクリップをランタイムに引き継ぐ**（`inherit = true`）。
                //    controller を丸ごと差し替えると、普通はバニラの動き（移動・待機・既存攻撃）が全部消える。
                //    ところが **バニラのクリップはメモリ上にある**ので、名前で拾って流し込める。
                //    ⇒ Unity 側には**同じ名前の空クリップ**を置いておくだけでよく、**アセット抽出が要らない**。
                if (s.S("inherit").ToLowerInvariant() == "true")
                    InheritVanillaClips(anim, rac, who, s);
                else
                {
                    anim.runtimeAnimatorController = rac;
                    Plugin.Log.LogInfo(
                        $"[Everheim/motion] {who}: AnimatorController を「{ctrlName}」へ差し替えた（新トリガー可）。" +
                        "🔴 バニラのステートは消える（引き継ぐなら inherit = true）。");
                }
            }
            else if (clipName.Length > 0)
            {
                clip = bundle.LoadAsset<AnimationClip>(clipName);
                if (clip == null)
                {
                    Plugin.Log.LogWarning(
                        $"[Everheim/motion] {s.File}: bundle にクリップ「{clipName}」が無い。");
                    return false;
                }

                string replaces = s.S("replaces");
                if (replaces.Length == 0)
                {
                    Plugin.Log.LogWarning(
                        $"[Everheim/motion] {s.File}: `replaces`（差し替えるバニラのクリップ名）が空。\n" +
                        "  🔴 ランタイムにクリップを**追加**することはできない。既存の1本と入れ替える形になる。");
                    return false;
                }

                AnimatorOverrideController aoc = MotionPack.AocFor(anim);
                if (aoc == null)
                {
                    Plugin.Log.LogWarning($"[Everheim/motion] {s.File}: {who} のコントローラが取れない。");
                    return false;
                }

                var list = new List<KeyValuePair<AnimationClip, AnimationClip>>();
                aoc.GetOverrides(list);

                int slot = -1;
                for (int i = 0; i < list.Count; i++)
                    if (list[i].Key != null && list[i].Key.name == replaces) { slot = i; break; }

                if (slot < 0)
                {
                    Plugin.Log.LogWarning(
                        $"[Everheim/motion] {s.File}: {who} に「{replaces}」というクリップが無い。" +
                        "🔴 `49_BossProbe` で在庫を出して、実在する名前を書く。");
                    return false;
                }

                list[slot] = new KeyValuePair<AnimationClip, AnimationClip>(list[slot].Key, clip);
                aoc.ApplyOverrides(list);
                anim.runtimeAnimatorController = aoc;

                Plugin.Log.LogInfo(
                    $"[Everheim/motion] {who}: 「{replaces}」を「{clipName}」({clip.length:0.00}s humanMotion={clip.humanMotion}) へ差し替えた。");
            }
            else if (bundle != null)
            {
                Plugin.Log.LogWarning(
                    $"[Everheim/motion] {s.File}: bundle を指定したのに `clip` も `controller` も空。");
                return false;
            }
            else if (!s.Has("attack.anim"))
            {
                Plugin.Log.LogWarning(
                    $"[Everheim/motion] {s.File}: `bundle` も `attack.anim` も無い。何もすることがない。");
                return false;
            }
            else
            {
                Plugin.Log.LogInfo(
                    $"[Everheim/motion] {who}: 自作クリップ無しの定義。" +
                    $"空きトリガー「{s.S("attack.anim")}」をそのまま攻撃にする。");
            }

            // ---- ② 当たり判定のイベント ----
            if (clip != null && s.Has("events"))
            {
                AnimationEvent[] evs = MotionPack.ParseEvents(s.S("events"));
                MotionPack.SetEvents(clip, evs);
                Plugin.Log.LogInfo(
                    $"[Everheim/motion] {who}: 「{clipName}」へイベントを {evs.Length} 件刺した" +
                    $"（{s.S("events")}）。");
            }

            // ---- ③ バニラ側から添字の枠を奪う ----
            // 🔴 **controller を丸ごと差し替えずに「新しい攻撃」を増やす唯一の道。**
            //    randAnims >= 2 の攻撃は `名前0` `名前1` … と添字付きのトリガーを引く。
            //    末尾の1本をこちらが独占すれば、クリップの差し替えだけで専用の新攻撃になる。
            //    減らさないと、バニラの攻撃が確率でこちらのモーションを鳴らしてしまう。
            if (s.Has("steal") && hum != null) StealSlot(hum, who, s);

            // ---- ④ 攻撃として登録する ----
            if (s.Has("attack.anim") && hum != null)
                MakeAttack(hum, who, s);

            // ---- ⑤ 検証: 差し替え後の prefab で Animator に再生させて骨の動きを測る（既定は無効）----
            if (MotionPlayTestConfig.PlayTrigger != null && MotionPlayTestConfig.PlayTrigger.Value.Length > 0
                && MotionForgeConfig.Target != null && who == MotionForgeConfig.Target.Value)
            {
                MotionPlayTest.Run(target, MotionPlayTestConfig.PlayTrigger.Value);
                // 🔴 比較対照: バニラのトリガーでも骨が動くか（環境の問題と切り分けるため）
                if (MotionPlayTestConfig.PlayBaseline.Value.Length > 0)
                    MotionPlayTest.Run(target, MotionPlayTestConfig.PlayBaseline.Value);
            }

            return true;
        }

        /// <summary>
        /// バニラの攻撃が使う添字付きトリガーの本数を**絶対値で**決め直す。
        ///
        /// 例: 長老の `gd_king_stomp` は `randAnims=2` で `stomp0` `stomp1` を引く。
        ///     `steal.keep = 1` にすると `stomp0` しか引かなくなり、`stomp1` が空く。
        ///     空いた `stomp1` を `attack.anim = stomp1` の新攻撃が独占する。
        ///
        /// 🔴 **絶対値で書く**（「1本減らす」ではない）。prefab は使い回されるので、
        ///    相対で減らすと再読込のたびに減り続けて 0 になる。
        /// </summary>
        private static void StealSlot(Humanoid hum, string who, MotionSpec s)
        {
            string name = s.S("steal");
            GameObject src = BossFights.FindItem(hum, name);
            Attack a = src != null ? BossFights.AttackOf(src) : null;
            if (a == null)
            {
                Plugin.Log.LogWarning(
                    $"[Everheim/motion] {s.File}: 枠を奪う相手「{name}」が {who} に無い。" +
                    "🔴 `49_BossProbe` の一覧から実在する名前を書く。");
                return;
            }

            int keep = Mathf.Max(0, Mathf.RoundToInt(s.F("steal.keep", 1f)));
            int before = a.m_attackRandomAnimations;
            if (before <= keep)
            {
                Plugin.Log.LogInfo(
                    $"[Everheim/motion] {who}: 「{name}」の枠は既に {before} 本（keep={keep}）。何もしない。");
                return;
            }
            a.m_attackRandomAnimations = keep;
            Plugin.Log.LogInfo(
                $"[Everheim/motion] {who}: 「{name}」の添字を {before} → {keep} 本にした。" +
                $"空いたトリガーは「{a.m_attackAnimation}{keep}」以降。");
        }


        /// <summary>
        /// 🔴 **自作 controller に、バニラのクリップを名前で流し込む。**
        ///
        /// controller を丸ごと差し替えると普通はバニラの動きが全部消える（[V-082追記2] の代償）。
        /// だが `runtimeAnimatorController.animationClips` は**実行中のメモリ上にある本物**なので、
        /// `AnimatorOverrideController` で自作側のプレースホルダと差し替えられる。
        ///
        /// ⇒ Unity 側に置くのは**バニラと同じ名前の空クリップ**だけでよい。
        ///    ゲームアセットの抽出も、配布物への同梱も要らない（著作物を持ち出さない）。
        ///
        /// 名前が一致しなかったプレースホルダは空のまま残る（＝そのステートは動かない）。
        /// </summary>
        private static void InheritVanillaClips(
            Animator anim, RuntimeAnimatorController rac, string who, MotionSpec s)
        {
            var vanilla = new Dictionary<string, AnimationClip>();
            RuntimeAnimatorController cur = anim.runtimeAnimatorController;
            if (cur != null && cur.animationClips != null)
                foreach (AnimationClip c in cur.animationClips)
                    if (c != null && !vanilla.ContainsKey(c.name)) vanilla[c.name] = c;

            var aoc = new AnimatorOverrideController(rac);
            var pairs = new List<KeyValuePair<AnimationClip, AnimationClip>>();
            aoc.GetOverrides(pairs);

            int hit = 0;
            var own = new List<string>();
            for (int i = 0; i < pairs.Count; i++)
            {
                AnimationClip key = pairs[i].Key;
                if (key == null) continue;

                // 既にこの .motion が自作クリップを割り当てている枠は触らない。
                if (pairs[i].Value != null && pairs[i].Value != key) continue;

                AnimationClip v;
                if (vanilla.TryGetValue(key.name, out v))
                {
                    pairs[i] = new KeyValuePair<AnimationClip, AnimationClip>(key, v);
                    hit++;
                }
                // 🔴 バニラに同名が無い＝**自作クリップの枠**（新技）。
                //    AOC は Value が未設定なら元の controller のクリップをそのまま使うので、
                //    ここで何もしなくて正しく鳴る。警告にしない（実測で誤報だった）。
                else own.Add(key.name);
            }
            aoc.ApplyOverrides(pairs);
            anim.runtimeAnimatorController = aoc;

            Plugin.Log.LogInfo(
                $"[Everheim/motion] {who}: controller を「{rac.name}」へ差し替え、" +
                $"バニラのクリップを {hit}/{pairs.Count} 本 引き継いだ（在庫 {vanilla.Count} 本）。");
            if (own.Count > 0)
                Plugin.Log.LogInfo(
                    $"[Everheim/motion] {who}: 自作クリップの枠 {own.Count} 件（バニラに同名が無いのは正常）: " +
                    string.Join(", ", own.ToArray()));
        }

        /// <summary>
        /// 🔴 **当たり判定を作るのは `Attack` の数値であって、クリップではない**
        /// （`m_attackRange` / `m_attackAngle` / `m_attackHeight` から `DoMeleeAttack` が判定を作る）。
        /// クリップが決めるのは**発火の時刻だけ**。だから両方書く必要がある。
        /// </summary>
        private static void MakeAttack(Humanoid hum, string who, MotionSpec s)
        {
            string from = s.S("attack.from");
            GameObject src = from.Length > 0 ? BossFights.FindItem(hum, from) : null;
            // 🔴 `attack.fromAnim` は動きの名前で探す。トロルの攻撃は `m_randomSets` の中にあり（`51_Troll` のまとめ直しはこの後に走る）、
            //    `Troll_Summoned` は攻撃名も違う
            string fromAnim = s.S("attack.fromAnim");
            if (src == null && fromAnim.Length > 0) { from = fromAnim; src = TrollCombat.FindByAnim(hum, fromAnim); }
            if (src == null)
            {
                Plugin.Log.LogWarning(
                    $"[Everheim/motion] {s.File}: 元にする攻撃「{from}」が {who} に無い。" +
                    "🔴 `49_BossProbe` の一覧から実在する名前を書く。");
                return;
            }

            string newName = "Everheim_" + s.S("name", Path.GetFileNameWithoutExtension(s.File));
            GameObject item = BossFights.Clone(src, newName);
            Attack atk = BossFights.AttackOf(item);
            ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(item);
            if (atk == null || sh == null)
            {
                Plugin.Log.LogWarning($"[Everheim/motion] {s.File}: 複製した攻撃の中身が取れない。");
                return;
            }

            sh.m_name = s.S("attack.label", "$everheim_" + s.S("name", "motion"));

            atk.m_attackAnimation = s.S("attack.anim");
            // 🔴 どちらも 0 にしないと `名前0` `名前1` という添字付きのトリガーを鳴らしにいく
            //    （バニラの女王が実際にこれでスカっていた）。
            atk.m_attackRandomAnimations = 0;
            atk.m_attackChainLevels = 0;

            atk.m_attackType = MotionPack.ParseType(s.S("attack.type"), Attack.AttackType.Horizontal);
            atk.m_attackRange = s.F("attack.range", 4f);
            atk.m_attackAngle = s.F("attack.angle", 90f);
            atk.m_attackHeight = s.F("attack.height", 1.5f);
            atk.m_attackRayWidth = s.F("attack.rayWidth", 1.5f);
            atk.m_forceMultiplier = s.F("attack.force", 1f);
            atk.m_hitTerrain = false;

            var d = new HitData.DamageTypes();
            d.m_blunt = s.F("attack.blunt", 0f);
            d.m_slash = s.F("attack.slash", 0f);
            d.m_pierce = s.F("attack.pierce", 0f);
            d.m_fire = s.F("attack.fire", 0f);
            d.m_frost = s.F("attack.frost", 0f);
            d.m_lightning = s.F("attack.lightning", 0f);
            d.m_poison = s.F("attack.poison", 0f);
            d.m_spirit = s.F("attack.spirit", 0f);
            sh.m_damages = d;

            sh.m_aiAttackInterval = s.F("attack.interval", 8f);
            // AI が「届く」と見て技を選ぶ距離。書かなければ当たりの距離（attack.range）と同じ＝今までどおり。
            // 🔴 Area の attack.range は球の中心の前への距離で、先端は range＋rayWidth になる。大骨の叩きつけ（中心 4m・半径 4.5m）は
            //    AI の射程が 4 のままだと、射程 8.5 の遅いひっかきの距離で止まる大骨に一度も選ばれなかった（Q-17）。
            //    "from" は写し元（attack.from）の値をそのまま使う（遅い毒まきはバニラの毒まきの射程のまま）。
            string aiRange = s.S("attack.aiRange").Trim().ToLowerInvariant();
            if (aiRange == "from") { /* 写し元の m_aiAttackRange のまま */ }
            else if (aiRange.Length > 0) sh.m_aiAttackRange = s.F("attack.aiRange", atk.m_attackRange);
            else sh.m_aiAttackRange = atk.m_attackRange;
            sh.m_aiAttackRangeMin = 0f;
            sh.m_aiAttackMaxAngle = s.F("attack.maxAngle", 40f);
            sh.m_aiPrioritized = false;
            // 🔴 「制限なし」は 0 ではなく 1（`BaseAI::CanUseAttack` の IL より）。
            sh.m_aiMaxHealthPercentage = Mathf.Clamp(s.F("attack.belowHealth", 1f), 0.05f, 1f);
            sh.m_aiMinHealthPercentage = Mathf.Clamp(s.F("attack.aboveHealth", 0f), 0f, 1f);

            // 連携（`57_Combo`）の中でだけ使う技。門は `BaseAI_CanUseAttack_ComboOnly`。
            bool comboOnly = s.S("attack.comboOnly").Trim().ToLowerInvariant() == "true";
            if (comboOnly) ComboOnlyGate.Names.Add(sh.m_name);

            BossFights.RegisterInObjectDB(item);
            BossFights.Append(hum, item);

            Plugin.Log.LogInfo(
                $"[Everheim/motion] {who}: 攻撃「{newName}」を足した: " +
                $"anim={atk.m_attackAnimation} type={atk.m_attackType} " +
                $"射程{ServerConfig.Num(atk.m_attackRange)}（AI {ServerConfig.Num(sh.m_aiAttackRange)}） 角度{ServerConfig.Num(atk.m_attackAngle)} " +
                $"間隔{ServerConfig.Num(sh.m_aiAttackInterval)}s " +
                $"体力{ServerConfig.Num(sh.m_aiMaxHealthPercentage * 100f)}%以下で解禁" +
                (comboOnly ? "・連携の中だけ。" : "。"));
        }
    }

    /// <summary>
    /// `attack.comboOnly = true` の技を、連携の外では候補から外す門。
    /// 🔴 `BossFights.Append` は `m_defaultItems` に入れるので、門が無いとバニラの
    /// `EquipBestWeapon` の抽選に素通りで入る（`HighGround` の門と同じ理由）。
    /// 連携の中は `Combo.Pick` が持たせ、`MonsterAI.UpdateAI` も `CanUseAttack` を通るので、
    /// 連携が動いている個体には開ける（[V-284] 空中用の掴み）。
    /// </summary>
    internal static class ComboOnlyGate
    {
        public static readonly HashSet<string> Names = new HashSet<string>();
    }

    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.CanUseAttack))]
    public static class BaseAI_CanUseAttack_ComboOnly
    {
        private static void Postfix(Character ___m_character, ItemDrop.ItemData item, ref bool __result)
        {
            try
            {
                if (!__result) return;                 // バニラが既に断っているなら触らない
                if (item == null || item.m_shared == null) return;
                if (!ComboOnlyGate.Names.Contains(item.m_shared.m_name)) return;
                if (!Combo.IsRunning(___m_character)) __result = false;
            }
            catch (Exception e)
            {
                FirstN.Log("combo_only_err", 3, "[Everheim/motion] 連携だけの門で落ちた: " + e.Message);
            }
        }
    }
}
