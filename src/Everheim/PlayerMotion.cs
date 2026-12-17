using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace Everheim
{
    /// <summary>
    /// **プレイヤーの体で自作の動き（AssetBundle の人型クリップ）を鳴らす仕組み**（2026-11-14 作者「どうせプレイヤーのモーションを足すことなんて今後たくさん出てくるだろうから、めっちゃしっかり作ろう。」）。
    ///
    /// 1本足す手順: Unity でクリップを作る → bundle に書き出す → `.pmotion` を1枚書く（名前・クリップ・当たる時刻）。
    ///   技の側は Attack の m_attackAnimation に `PlayerMotion.ResolveAnim("bundle:<名前>")` の戻り値を入れるだけ
    ///   （技の表の「動き」の列に `bundle:<名前>` と書ける形・docs/design/skill_system_requirements.md §8）。
    ///
    /// 仕組み（ボスの MotionPack とはここが違う）:
    ///   ボスは AnimatorController ごと差し替えて新しいステートを足したが、プレイヤーの Animator（Player_animator・ステート 149・2層・クリップ 755）は
    ///   作り直せない。そこで、バニラの Animator に残っている「どこからも入られない攻撃のステート」を差し込み先にする。
    ///   ① 差し込み先 = Base Layer の `Shovel 1`（タグ attack・専用のクリップ `Attack Shovel 1`・入る遷移も合図も無い。
    ///      バニラのシャベルの合図 shovel0〜2 は upperbody 層の別のステートへ行く）。ゲームの bundle c4210710 を UnityPy で読んで確かめた（2026-11-14）。
    ///   ② 動き1本ごとに AnimatorOverrideController を1つ作り、`Attack Shovel 1` だけを自作のクリップへ差し替える。他の 754 本はバニラのまま。
    ///      差し込み先にはどの合図も来ないので、この差し替えを入れたままにしてもバニラの動きは1つも変わらない（戻さなくてよい）。
    ///   ③ 合図は `evpm:<名前>|<代わりの合図>`。Attack.Start → ZSyncAnimation.SetTrigger → RPC で全員の画面へ届くのを
    ///      `ZSyncAnimation.RPC_SetTrigger` の前置きで横取りし、各自の画面で ②を当てて差し込み先へクロスフェードする（同じクリップ・同じ時刻・同じ速さ）。
    ///      Speed / OnAttackTrigger などの合図はクリップの AnimationEvent なので、どの画面でも同じ時刻に出る（ダメージは持ち主の画面だけが出す＝バニラと同じ）。
    ///   ④ その動きを持っていない人（古い dll）の画面では、`|` の後ろのバニラの合図（例 battleaxe_attack0）を代わりに鳴らす＝バニラに戻る道。
    ///
    /// 🔴 差し込み先のステートは normalized 0.7 で Movement へ抜け始める（固定 0.25 秒のクロスフェード・遷移の設定を読んだ値）。
    ///    クリップの見せたい中身は「長さ × 0.7」までに収める（tools の焼き込みが後ろを最後の姿勢で伸ばす）。
    /// 🔴 Controller を差し替えると Animator は状態と変数を初期値に戻す。差し替えの前に各層のステート・時刻・変数・速さを控えて、差し替えた直後に戻す（SwapPreserving）。
    /// 🔴 Therzie Warfare（KG の AnimationReplaceManager）も同じ RPC_SetTrigger を横取りして Controller を取り替える。
    ///    こちらは Priority.First で先に走り、自分の合図（evpm:）だけを扱う。Warfare は「今の Controller の名前が Warfare なら戻す」だけなので、
    ///    こちらの Controller（名前 Everheim_pm_*）には触らない。Warfare の技が来たら Warfare が自分の Controller へ取り替え、こちらの差し替えは外れる（次に鳴らすとき付け直す）。
    /// </summary>
    internal static class PlayerMotionConfig
    {
        public const string Section = "106_PlayerMotions";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Folder;
        public static ConfigEntry<bool> Verbose;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "プレイヤーの自作の動き（`.pmotion` ＋ AssetBundle）を読み込んで鳴らす。false なら、自作の動きを指した技はバニラの代わりの動きで出る。");
            Folder = config.Bind(Section, "Folder", "Everheim/player_motions",
                "dll に入っていない動きを足す置き場（BepInEx の config フォルダからの相対）。同じ名前の動きは、こちらが dll の中のものより勝つ（試すとき用）。\n" +
                "🔴 友人の画面でも同じ動きにするには、dll に入れて配る（dev/Everheim/PlayerMotions/）。置き場だけに置くと、持っていない人の画面ではバニラの代わりの動きになる。");
            Verbose = config.Bind(Section, "Verbose", true, "読み込みと初回の再生をログに出す（tools/checks/everheim_checks.py がログで検査する）。");
        }
    }

    /// <summary>`.pmotion` 1枚ぶん。</summary>
    internal sealed class PlayerMotionDef
    {
        public string Name = "";
        public string Source = "";
        public AnimationClip Clip;
        public float Fade = 0.1f;
        public string Fallback = "";
        public bool PlayedOnce;
        /// <summary>構え（ガード）の定義なら、効かせる攻撃の名前（`for = ls` → 主の攻撃が evpm:ls の武器を持っている間）。空なら攻撃の動き。</summary>
        public string GuardFor = "";
        /// <summary>差し替えるバニラのクリップの名前（カンマ区切り）。空なら名前に block を含むクリップを全部。</summary>
        public string[] Replace = new string[0];
        /// <summary>バニラのクリップを借りるなら、その名前（`vanilla = Greatsword Secondary Attack`）。体の Animator の元のクリップから複製して使う（配る物にゲームの著作物を入れない）。</summary>
        public string Vanilla = "";
        /// <summary>借りたクリップに付ける合図（複製したときに付ける）。null ならバニラの合図のまま。</summary>
        public AnimationEvent[] VanillaEvents;
    }

    internal static class PlayerMotion
    {
        public const string Tag = "[Everheim/動き]";
        /// <summary>技の表・cfg に書く形。`bundle:kabutowari`。</summary>
        public const string BundlePrefix = "bundle:";
        /// <summary>Animator へ送る合図の頭。`evpm:kabutowari|battleaxe_attack0`。</summary>
        public const string TriggerPrefix = "evpm:";

        /// <summary>差し込み先（Base Layer のどこからも入られない攻撃のステート）。全員の画面で同じでないと崩れるので cfg にしない。</summary>
        public const string SlotState = "Shovel 1";
        public const string SlotClip = "Attack Shovel 1";
        /// <summary>差し込み先が Movement へ抜け始める normalized 時刻（Player_animator の遷移の設定）。</summary>
        public const float SlotExit = 0.7f;
        public const float SlotExitBlend = 0.25f;
        private static readonly int SlotHash = Animator.StringToHash("Base Layer." + SlotState);

        private const string ResourcePrefix = "Everheim.pmotion.";

        private static readonly Dictionary<string, PlayerMotionDef> _defs = new Dictionary<string, PlayerMotionDef>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, AssetBundle> _bundles = new Dictionary<string, AssetBundle>(StringComparer.OrdinalIgnoreCase);
        /// <summary>(元の Controller, 動きの名前) → 差し替え済みの Controller。</summary>
        private static readonly Dictionary<string, AnimatorOverrideController> _aocs = new Dictionary<string, AnimatorOverrideController>();
        /// <summary>こちらが作った Controller → その元。</summary>
        private static readonly Dictionary<RuntimeAnimatorController, RuntimeAnimatorController> _baseOf =
            new Dictionary<RuntimeAnimatorController, RuntimeAnimatorController>();
        private static bool _loaded;

        public static bool Headless => SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null;
        public static IEnumerable<string> Names => _defs.Keys;

        /// <summary>動きのクリップの長さ（秒・無ければ0）。録画の道具が、名前で直に鳴らした動きの終わりを待つのに使う。</summary>
        internal static float ClipLength(string name)
        {
            EnsureLoaded();
            _nextPoll = 0f;   // 置き場に足したばかりの動きも見えるように、すぐ読み直しを確かめる（ホットリロード）
            PollReload();
            PlayerMotionDef d;
            return _defs.TryGetValue(name, out d) && d.Clip != null ? d.Clip.length : 0f;
        }

        public static bool Has(string name)
        {
            EnsureLoaded();
            return name != null && _defs.ContainsKey(name);
        }

        /// <summary>
        /// 技の「動き」の欄を Animator の合図へ。`bundle:<名前>` ならこちらの合図（`evpm:<名前>|<代わり>`）、それ以外はそのまま（バニラの合図）。
        /// 🔴 `bundle:` の動きがこの画面で読めていなければ空を返す（呼ぶ側が自分の代わりの動きにする）。
        /// </summary>
        public static string ResolveAnim(string spec)
        {
            if (string.IsNullOrEmpty(spec)) return "";
            spec = spec.Trim();
            if (!spec.StartsWith(BundlePrefix, StringComparison.OrdinalIgnoreCase)) return spec;
            string name = spec.Substring(BundlePrefix.Length).Trim();
            EnsureLoaded();
            PlayerMotionDef d;
            if (!PlayerMotionConfig.Enabled.Value || !_defs.TryGetValue(name, out d))
            {
                FirstN.Log("pm_noresolve_" + name, 2, $"{Tag} 「{name}」が読めていないので、技はその技の代わりの動きで出る");
                return "";
            }
            return TriggerPrefix + d.Name + (d.Fallback.Length > 0 ? "|" + d.Fallback : "");
        }

        // ---------------- 読み込み ----------------

        // ── ホットリロード（2026-11-14 作者「ホットリロードもvalheimなどに合うようにスキル化しておいてね」）──
        // 置き場（config/Everheim/player_motions）の *.pmotion / *.bundle の一番新しい更新時刻が変わったら、
        // 次に振ったとき（合図を受けたとき）に全部読み直す。dll（C#）の変更は読み直せない＝起動し直しが要る。
        private static DateTime _stamp = DateTime.MinValue;
        private static float _nextPoll;

        private static DateTime FolderStamp()
        {
            DateTime t = DateTime.MinValue;
            try
            {
                string dir = Path.Combine(BepInEx.Paths.ConfigPath, PlayerMotionConfig.Folder.Value);
                if (!Directory.Exists(dir)) return t;
                foreach (string f in Directory.GetFiles(dir))
                {
                    string ext = Path.GetExtension(f).ToLowerInvariant();
                    if (ext != ".pmotion" && ext != ".bundle") continue;
                    DateTime w = File.GetLastWriteTimeUtc(f);
                    if (w > t) t = w;
                }
            }
            catch (Exception) { }
            return t;
        }

        private static void PollReload()
        {
            if (!_loaded || Headless || PlayerMotionConfig.Enabled == null || !PlayerMotionConfig.Enabled.Value) return;
            if (Time.realtimeSinceStartup < _nextPoll) return;
            _nextPoll = Time.realtimeSinceStartup + 0.5f;
            DateTime now = FolderStamp();
            if (now != _stamp) Reload();
        }

        /// <summary>動きを全部捨てて読み直す。今こちらの Controller を使っている体は大元へ戻してから捨てる。</summary>
        public static void Reload()
        {
            try
            {
                foreach (Player pl in Player.GetAllPlayers())
                {
                    Animator an = pl != null ? pl.GetComponentInChildren<Animator>() : null;
                    if (an == null) continue;
                    RuntimeAnimatorController b;
                    if (an.runtimeAnimatorController != null && _baseOf.TryGetValue(an.runtimeAnimatorController, out b) && b != null)
                        SwapPreserving(an, b);
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag} 読み直しの前に体を戻せなかった: {e.Message}"); }
            foreach (AssetBundle b in _bundles.Values) if (b != null) b.Unload(true);
            _bundles.Clear();
            _defs.Clear();
            _aocs.Clear();
            _baseOf.Clear();
            _aocAttack.Clear();
            _aocGuard.Clear();
            _loaded = false;
            Plugin.Log.LogInfo($"{Tag} 読み直す（置き場が変わった）");
            EnsureLoaded();
        }

        public static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            _stamp = FolderStamp();
            if (PlayerMotionConfig.Enabled == null || !PlayerMotionConfig.Enabled.Value)
            {
                Plugin.Log.LogInfo($"{Tag} 無効（106_PlayerMotions Enabled=false）。自作の動きを指した技はバニラの代わりの動きで出る。");
                return;
            }
            if (Headless)
            {
                // 専用サーバーは動きを再生しない（ダメージは持ち主の画面が出す）。bundle を開かない。
                Plugin.Log.LogInfo($"{Tag} 画面の無いサーバーなので読まない（合図は横取りして捨てる）。");
                return;
            }
            int ok = 0, ng = 0;
            // ① 置き場（試すとき用。同じ名前は dll の中のものより勝つ）
            string dir = Path.Combine(BepInEx.Paths.ConfigPath, PlayerMotionConfig.Folder.Value);
            if (Directory.Exists(dir))
                foreach (string f in Directory.GetFiles(dir, "*.pmotion"))
                {
                    try
                    {
                        MotionSpec s = MotionSpec.Parse(f);
                        if (Add(s, "置き場", bn => LoadBundleFile(Path.Combine(dir, bn)))) ok++; else ng++;
                    }
                    catch (Exception e) { ng++; Plugin.Log.LogWarning($"{Tag} {Path.GetFileName(f)} で落ちた: {e.GetType().Name}: {e.Message}"); }
                }
            // ② dll の中（友人へ配る正本）
            Assembly asm = Assembly.GetExecutingAssembly();
            foreach (string res in asm.GetManifestResourceNames())
            {
                if (!res.StartsWith(ResourcePrefix, StringComparison.Ordinal) || !res.EndsWith(".pmotion", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    MotionSpec s = ParseText(res.Substring(ResourcePrefix.Length), ReadResourceText(asm, res));
                    string nm = s.S("name", Path.GetFileNameWithoutExtension(s.File));
                    if (_defs.ContainsKey(nm))
                    {
                        Plugin.Log.LogInfo($"{Tag} 「{nm}」は置き場のものを使う（dll の中のものは読まない）。");
                        continue;
                    }
                    if (Add(s, "dll", bn => LoadBundleResource(asm, ResourcePrefix + bn))) ok++; else ng++;
                }
                catch (Exception e) { ng++; Plugin.Log.LogWarning($"{Tag} {res} で落ちた: {e.GetType().Name}: {e.Message}"); }
            }
            Plugin.Log.LogInfo($"{Tag} プレイヤーの動きを {ok} 本読んだ（読めなかった {ng} 本）: {string.Join(", ", new List<string>(_defs.Keys).ToArray())}");
        }

        private static bool Add(MotionSpec s, string from, Func<string, AssetBundle> open)
        {
            string name = s.S("name", Path.GetFileNameWithoutExtension(s.File));
            string bn = s.S("bundle");
            string cn = s.S("clip");
            string van = s.S("vanilla").Trim();
            if (van.Length > 0)
            {
                // バニラのクリップを借りる: 体の Animator が分かるまで（初めて鳴らすとき）複製を待つ（AocFor）。
                if (name.IndexOf('|') >= 0 || name.IndexOf(':') >= 0) { Plugin.Log.LogWarning($"{Tag} {s.File}: 名前「{name}」に | と : は使えない。"); return false; }
                _defs[name] = new PlayerMotionDef
                {
                    Name = name,
                    Source = from + ":" + s.File,
                    Vanilla = van,
                    VanillaEvents = s.Has("events") ? ParseEvents(s.S("events"), s.File) : null,
                    Fade = Mathf.Clamp(s.F("fade", 0.1f), 0f, 1f),
                    Fallback = s.S("fallback").Replace("|", "").Trim(),
                };
                if (PlayerMotionConfig.Verbose.Value)
                    Plugin.Log.LogInfo($"{Tag} 読んだ「{name}」（{from}・バニラのクリップ「{van}」を借りる・合図 {(s.Has("events") ? s.S("events") : "バニラのまま")}・代わり「{s.S("fallback")}」）");
                return true;
            }
            if (bn.Length == 0 || cn.Length == 0)
            {
                Plugin.Log.LogWarning($"{Tag} {s.File}: `bundle` と `clip` の両方が要る。");
                return false;
            }
            if (name.IndexOf('|') >= 0 || name.IndexOf(':') >= 0)
            {
                Plugin.Log.LogWarning($"{Tag} {s.File}: 名前「{name}」に | と : は使えない。");
                return false;
            }
            AssetBundle b = open(bn);
            if (b == null) return false;
            AnimationClip clip = b.LoadAsset<AnimationClip>(cn);
            if (clip == null)
            {
                Plugin.Log.LogWarning($"{Tag} {s.File}: bundle「{bn}」にクリップ「{cn}」が無い。");
                return false;
            }
            if (!clip.humanMotion)
                Plugin.Log.LogWarning($"{Tag} {s.File}: クリップ「{cn}」が人型（humanMotion）ではない。プレイヤーの体格に合わせて流し込めないので、骨の名前が違うと動かない。");

            if (s.Has("events"))
            {
                AnimationEvent[] evs = ParseEvents(s.S("events"), s.File);
                clip.events = evs;   // 🔴 足さずに置き換える（起動のたびに足すと二重に刺さる・MotionPack.SetEvents と同じ）
            }
            var d = new PlayerMotionDef
            {
                Name = name,
                Source = from + ":" + s.File,
                Clip = clip,
                Fade = Mathf.Clamp(s.F("fade", 0.1f), 0f, 1f),
                Fallback = s.S("fallback").Replace("|", "").Trim(),
                GuardFor = s.S("for").Trim(),
                Replace = s.S("replace").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToArray(),
            };
            if (d.GuardFor.Length > 0)
            {
                clip.wrapMode = WrapMode.Loop;
            }
            _defs[name] = d;
            if (PlayerMotionConfig.Verbose.Value)
            {
                var ev = new List<string>();
                foreach (AnimationEvent e in clip.events)
                    ev.Add(e.functionName + (e.floatParameter != 0f ? "(" + ServerConfig.Num(e.floatParameter) + ")" : "") + "@" + e.time.ToString("0.00", CultureInfo.InvariantCulture));
                Plugin.Log.LogInfo(
                    $"{Tag} 読んだ「{name}」（{from}・{bn}/{cn}）: 長さ {clip.length:0.00}秒・人型={clip.humanMotion}・" +
                    $"抜け始め {clip.length * SlotExit:0.00}秒・合図 {string.Join(" ", ev.ToArray())}・代わり「{(d.Fallback.Length > 0 ? d.Fallback : "なし")}」");
                if (!HasHitEvent(clip))
                    Plugin.Log.LogWarning($"{Tag} 「{name}」に当たりの合図（OnAttackTrigger / Hit）が無い。攻撃に使うとダメージが出ない。");
            }
            return true;
        }

        private static bool HasHitEvent(AnimationClip c)
        {
            foreach (AnimationEvent e in c.events)
                if (e.functionName == "OnAttackTrigger" || e.functionName == "Hit") return true;
            return false;
        }

        private static AssetBundle LoadBundleFile(string path)
        {
            string key = Path.GetFileName(path);
            AssetBundle b;
            if (_bundles.TryGetValue(key, out b)) return b;
            if (!File.Exists(path)) { Plugin.Log.LogWarning($"{Tag} bundle が無い: {path}"); return null; }
            b = AssetBundle.LoadFromFile(path);
            if (b == null) { Plugin.Log.LogWarning($"{Tag} bundle を開けなかった: {key}（Unity の版が違う・同じ bundle を2回開いた、のどちらか。ゲームは Unity 6000.0.75f1）"); return null; }
            _bundles[key] = b;
            return b;
        }

        private static AssetBundle LoadBundleResource(Assembly asm, string res)
        {
            AssetBundle b;
            if (_bundles.TryGetValue(res, out b)) return b;
            using (Stream st = asm.GetManifestResourceStream(res))
            {
                if (st == null) { Plugin.Log.LogWarning($"{Tag} dll の中に bundle が無い: {res}"); return null; }
                var ms = new MemoryStream();
                st.CopyTo(ms);
                b = AssetBundle.LoadFromMemory(ms.ToArray());
            }
            if (b == null) { Plugin.Log.LogWarning($"{Tag} dll の中の bundle を開けなかった: {res}"); return null; }
            _bundles[res] = b;
            return b;
        }

        private static string ReadResourceText(Assembly asm, string res)
        {
            using (Stream st = asm.GetManifestResourceStream(res))
            using (var r = new StreamReader(st))
                return r.ReadToEnd();
        }

        private static MotionSpec ParseText(string file, string text)
        {
            // MotionSpec.Parse と同じ書式（`key = value`・`#` から行末はコメント）。dll の中の文字列なのでファイルを経ずに読む
            var s = new MotionSpec { File = file };
            foreach (string raw in text.Split('\n'))
            {
                string line = raw;
                int hash = line.IndexOf('#');
                if (hash >= 0) line = line.Substring(0, hash);
                line = line.Trim();
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim();
                if (k.Length > 0) s.Kv[k] = line.Substring(eq + 1).Trim();
            }
            return s;
        }

        /// <summary>`TrailOn@0.30, Speed(1.5)@0.40, OnAttackTrigger@0.62`。括弧の中は float の引数（Speed の倍率など）。</summary>
        public static AnimationEvent[] ParseEvents(string s, string file)
        {
            var list = new List<AnimationEvent>();
            foreach (string part in s.Split(','))
            {
                string t = part.Trim();
                if (t.Length == 0) continue;
                int at = t.LastIndexOf('@');
                float time;
                if (at <= 0 || !float.TryParse(t.Substring(at + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out time))
                {
                    Plugin.Log.LogWarning($"{Tag} {file}: events の「{t}」が読めない。`関数名@秒` か `関数名(数)@秒` で書く。");
                    continue;
                }
                string fn = t.Substring(0, at).Trim();
                float arg = 0f;
                int lp = fn.IndexOf('(');
                if (lp > 0 && fn.EndsWith(")"))
                {
                    float.TryParse(fn.Substring(lp + 1, fn.Length - lp - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out arg);
                    fn = fn.Substring(0, lp).Trim();
                }
                list.Add(new AnimationEvent { functionName = fn, time = time, floatParameter = arg });
            }
            list.Sort((a, b) => a.time.CompareTo(b.time));
            return list.ToArray();
        }

        // ---------------- 再生 ----------------

        /// <summary>RPC_SetTrigger の横取り。こちらの合図なら鳴らして true（バニラの SetTrigger は飛ばす）。</summary>
        internal static bool OnSetTrigger(ZSyncAnimation z, Animator anim, string trigger)
        {
            if (trigger == null || !trigger.StartsWith(TriggerPrefix, StringComparison.Ordinal)) return false;
            if (anim == null || Headless) return true;   // 画面の無いサーバーは捨てる（知らない名前の合図を Animator に引かせない）

            string body = trigger.Substring(TriggerPrefix.Length);
            string fallback = "";
            int bar = body.IndexOf('|');
            if (bar >= 0) { fallback = body.Substring(bar + 1); body = body.Substring(0, bar); }

            EnsureLoaded();
            PollReload();
            PlayerMotionDef d;
            bool played = false;
            // 連撃の段: バニラは「動きの名前＋段の数字」で合図を出す（Attack.Start が m_attackAnimation + 段）。
            //   武器の動きを `evpm:ls|greatsword` にすると `evpm:ls|greatsword0`・`1`・`2` と届くので、`ls0`・`ls1`・`ls2` があればそれを鳴らす（無ければ `ls`）。
            string chain = TrailingDigits(fallback);
            if (chain.Length > 0 && _defs.ContainsKey(body + chain)) body += chain;
            if (PlayerMotionConfig.Enabled.Value && _defs.TryGetValue(body, out d) && z.GetComponent<Player>() != null)
            {
                try { played = Play(anim, d); }
                catch (Exception e) { FirstN.Log("pm_play_err", 3, $"{Tag} 「{body}」を鳴らす所で落ちた: {e.GetType().Name}: {e.Message}"); }
            }
            if (!played)
            {
                FirstN.Log("pm_fallback_" + body, 3, $"{Tag} 「{body}」をこの画面では鳴らせないので、代わりの合図「{(fallback.Length > 0 ? fallback : "なし")}」を引く");
                if (fallback.Length > 0) anim.SetTrigger(fallback);
            }
            return true;
        }

        private static string TrailingDigits(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            int i = s.Length;
            while (i > 0 && char.IsDigit(s[i - 1])) i--;
            return s.Substring(i);
        }

        private static bool Play(Animator anim, PlayerMotionDef d)
        {
            AnimatorOverrideController aoc = AocFor(anim.runtimeAnimatorController, d);
            if (aoc == null) return false;
            if (anim.runtimeAnimatorController != aoc) SwapPreserving(anim, aoc);
            if (!anim.HasState(0, SlotHash))
            {
                FirstN.Log("pm_noslot", 3, $"{Tag} 差し込み先のステート「{SlotState}」が Animator に無い（ゲームの更新で消えた？）。");
                return false;
            }
            AnimatorStateInfo cur = anim.GetCurrentAnimatorStateInfo(0);
            if (cur.fullPathHash == SlotHash || d.Fade <= 0f) anim.Play(SlotHash, 0, 0f);
            else anim.CrossFadeInFixedTime(SlotHash, d.Fade, 0, 0f);
            if (!d.PlayedOnce)
            {
                d.PlayedOnce = true;
                if (PlayerMotionConfig.Verbose.Value)
                    Plugin.Log.LogInfo($"{Tag} 鳴らした「{d.Name}」（{d.Clip.length:0.00}秒・入り {d.Fade:0.00}秒・Controller {aoc.name}）");
            }
            return true;
        }

        /// <summary>今の Controller の大元（AnimatorOverrideController を剥がしたもの・こちらの物なら記録した元）。</summary>
        private static RuntimeAnimatorController BaseOf(RuntimeAnimatorController r)
        {
            RuntimeAnimatorController b;
            if (r != null && _baseOf.TryGetValue(r, out b)) return b;
            for (int i = 0; i < 8 && r is AnimatorOverrideController; i++)
            {
                RuntimeAnimatorController inner = ((AnimatorOverrideController)r).runtimeAnimatorController;
                if (inner == null) break;
                r = inner;
            }
            return r;
        }

        private static readonly Dictionary<AnimatorOverrideController, PlayerMotionDef> _aocAttack = new Dictionary<AnimatorOverrideController, PlayerMotionDef>();
        private static readonly Dictionary<AnimatorOverrideController, PlayerMotionDef> _aocGuard = new Dictionary<AnimatorOverrideController, PlayerMotionDef>();
        private static readonly HashSet<int> _blockListed = new HashSet<int>();

        /// <summary>この体が今持っている武器の主の攻撃に合う構えの定義（無ければ null）。</summary>
        internal static PlayerMotionDef GuardOf(Humanoid h)
        {
            if (h == null || !PlayerMotionConfig.Enabled.Value) return null;
            ItemDrop.ItemData it = h.GetCurrentWeapon();
            // 魔法の溜めの構え（MagicChargePose・上半身の溜めのステートのクリップを差し替える）
            string mc = MagicChargePose.MotionFor(it);
            if (mc != null)
            {
                PlayerMotionDef m;
                return _defs.TryGetValue(mc, out m) && m.GuardFor.Length > 0 ? m : null;
            }
            string a = it?.m_shared?.m_attack?.m_attackAnimation;
            if (string.IsNullOrEmpty(a) || !a.StartsWith(TriggerPrefix, StringComparison.Ordinal)) return null;
            string body = a.Substring(TriggerPrefix.Length);
            int bar = body.IndexOf('|');
            if (bar >= 0) body = body.Substring(0, bar);
            foreach (PlayerMotionDef g in _defs.Values)
                if (g.GuardFor.Length > 0 && string.Equals(g.GuardFor, body, StringComparison.OrdinalIgnoreCase)) return g;
            return null;
        }

        internal const int FightCount = 6;        // FightWindow 秒の間にこの回数を差し替えたら取り合い（0.3秒ごとの取り合いなら5秒で約16回。武器を何度も持ち替えても 6 回はまず届かない）
        internal const float FightWindow = 5f;
        internal const float FightPause = 60f;
        private static readonly Dictionary<int, List<float>> _swapTimes = new Dictionary<int, List<float>>();
        private static readonly Dictionary<int, float> _fightPause = new Dictionary<int, float>();
        private static readonly Dictionary<int, string> _yieldTo = new Dictionary<int, string>();

        /// <summary>取り合った相手の Controller（yielded）が今付いているなら、こちらは差し替えない（譲る）。</summary>
        internal static bool Yield(string current, string yielded)
            => !string.IsNullOrEmpty(yielded) && string.Equals(current, yielded, StringComparison.Ordinal);

        /// <summary>差し替えの時刻の並び（古い順）から、window 秒の内に count 回以上あるか。古いものは並びから捨てる。</summary>
        internal static bool Fight(List<float> times, float now, int count, float window)
        {
            times.RemoveAll(t => now - t > window);
            return times.Count >= count;
        }

        /// <summary>持っている武器が変わったら、構えの差し替えを付ける・外す（Player.Update から 0.3秒に1回）。</summary>
        internal static void SyncGuard(Player p)
        {
            if (Headless || !_loaded) return;
            Animator anim = p.GetComponentInChildren<Animator>();
            if (anim == null || anim.runtimeAnimatorController == null) return;
            PlayerMotionDef want = GuardOf(p);
            var cur = anim.runtimeAnimatorController as AnimatorOverrideController;
            PlayerMotionDef have = null, atk = null;
            if (cur != null) { _aocGuard.TryGetValue(cur, out have); _aocAttack.TryGetValue(cur, out atk); }
            if (have == want) return;
            int id = anim.GetInstanceID();
            float now = Time.time;
            if (_fightPause.TryGetValue(id, out float until) && now < until) return;   // 取り合いの間は差し替えない
            // 2026-11-28 友人B「俺の体ぴくぴく治ってない」: 60秒止めても、明けるとまた取り合う（相手は BalrondDualMastery_SharedController）。
            //   一度取り合った相手の Controller が付いている間は、ずっと譲る。相手が外れたら（別の Controller になったら）また付ける。
            if (_yieldTo.TryGetValue(id, out string yielded) && Yield(anim.runtimeAnimatorController.name, yielded)) return;
            RuntimeAnimatorController next = (want == null && atk == null) ? BaseOf(anim.runtimeAnimatorController) : AocFor(anim.runtimeAnimatorController, atk, want);
            if (next != null && next != anim.runtimeAnimatorController)
            {
                if (!_swapTimes.TryGetValue(id, out List<float> ts)) _swapTimes[id] = ts = new List<float>();
                ts.Add(now);
                if (Fight(ts, now, FightCount, FightWindow))
                {
                    // 2026-11-27 友人Bの「体がずっとぴくぴく」（動画で止まって立っている間も姿勢が1コマずつ飛ぶ）:
                    //   ほかの処理が Controller を戻し、ここが 0.3秒ごとに差し替え直す取り合いだと、差し替えのたびに姿勢が一瞬飛ぶ。
                    //   取り合いを見つけたら、その体の差し替えを FightPause 秒止め、相手の Controller の名前をサーバーへ送る。
                    _fightPause[id] = now + FightPause;
                    if (!(anim.runtimeAnimatorController is AnimatorOverrideController oc && (_aocGuard.ContainsKey(oc) || _aocAttack.ContainsKey(oc))))
                        _yieldTo[id] = anim.runtimeAnimatorController.name;   // 相手の Controller（自分のものでないとき）に、この先ずっと譲る
                    ts.Clear();
                    string line = $"{Tag} 構えの取り合いを見つけたので止め、「{anim.runtimeAnimatorController.name}」が付いている間は譲る（{p.GetPlayerName()}・今の Controller「{anim.runtimeAnimatorController.name}」・こちらが付けたい「{next.name}」・欲しい構え {(want != null ? want.Name : "無し")}）";
                    FirstN.Log("pm_fight", 5, line);
                    if (p == Player.m_localPlayer) ClientErrors.Note(line);
                    return;
                }
                SwapPreserving(anim, next);
                if (PlayerMotionConfig.Verbose.Value)
                    Plugin.Log.LogInfo($"{Tag} 構えを{(want != null ? "「" + want.Name + "」にした" : "バニラへ戻した")}（{p.GetPlayerName()}）");
            }
        }

        private static AnimatorOverrideController AocFor(RuntimeAnimatorController current, PlayerMotionDef d)
        {
            PlayerMotionDef g = null;
            var cur = current as AnimatorOverrideController;
            if (cur != null) _aocGuard.TryGetValue(cur, out g);
            return AocFor(current, d, g);
        }

        private static AnimatorOverrideController AocFor(RuntimeAnimatorController current, PlayerMotionDef d, PlayerMotionDef guard)
        {
            RuntimeAnimatorController baseRac = BaseOf(current);
            if (baseRac == null) return null;
            string key = baseRac.GetInstanceID() + "|" + (d != null ? d.Name : "") + "|" + (guard != null ? guard.Name : "");
            AnimatorOverrideController aoc;
            if (_aocs.TryGetValue(key, out aoc) && aoc != null) return aoc;

            aoc = new AnimatorOverrideController(baseRac);
            aoc.name = "Everheim_pm_" + (d != null ? d.Name : "") + "_" + (guard != null ? guard.Name : "");
            var list = new List<KeyValuePair<AnimationClip, AnimationClip>>();
            aoc.GetOverrides(list);
            if (_blockListed.Add(baseRac.GetInstanceID()))   // 構えのクリップの名前を1回だけ出す（replace を決めるため）
                Plugin.Log.LogInfo($"{Tag} 「{baseRac.name}」の block を含むクリップ: " +
                    string.Join(", ", list.Where(x => x.Key != null && x.Key.name.IndexOf("block", StringComparison.OrdinalIgnoreCase) >= 0).Select(x => x.Key.name).Distinct().ToArray()));
            if (d != null)
            {
                int slot = -1;
                for (int i = 0; i < list.Count; i++)
                    if (list[i].Key != null && list[i].Key.name == SlotClip) { slot = i; break; }
                if (slot < 0)
                {
                    FirstN.Log("pm_noslotclip", 3, $"{Tag} 差し込み先のクリップ「{SlotClip}」が「{baseRac.name}」に無い（プレイヤーの Animator ではない？）。");
                    return null;
                }
                if (d.Clip == null && d.Vanilla.Length > 0)
                {
                    AnimationClip src = list.Select(x => x.Key).FirstOrDefault(k => k != null && k.name == d.Vanilla);
                    if (src == null)
                    {
                        FirstN.Log("pm_novanilla_" + d.Name, 3, $"{Tag} 「{d.Name}」が借りるバニラのクリップ「{d.Vanilla}」が「{baseRac.name}」に無い。");
                        return null;
                    }
                    AnimationClip c = UnityEngine.Object.Instantiate(src);   // 元のクリップの合図を変えない（バニラの振りはそのまま）
                    c.name = "everheim_van_" + d.Name;
                    if (d.VanillaEvents != null) c.events = d.VanillaEvents;
                    d.Clip = c;
                    Plugin.Log.LogInfo($"{Tag} 「{d.Name}」にバニラの「{d.Vanilla}」を複製した: 長さ {c.length:0.00}秒・人型={c.humanMotion}・抜け始め {c.length * SlotExit:0.00}秒・合図 " +
                        string.Join(" ", c.events.Select(e => e.functionName + "@" + e.time.ToString("0.00", CultureInfo.InvariantCulture)).ToArray()));
                }
                if (d.Clip == null) return null;
                list[slot] = new KeyValuePair<AnimationClip, AnimationClip>(list[slot].Key, d.Clip);
            }
            if (guard != null)
            {
                int n = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    AnimationClip k = list[i].Key;
                    if (k == null) continue;
                    bool hit = guard.Replace.Length > 0
                        ? guard.Replace.Any(x => string.Equals(x, k.name, StringComparison.OrdinalIgnoreCase))
                        : k.name.IndexOf("block", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (hit) { list[i] = new KeyValuePair<AnimationClip, AnimationClip>(k, guard.Clip); n++; }
                }
                FirstN.Log("pm_guard_" + guard.Name, 1, $"{Tag} 構え「{guard.Name}」で {n} 本のクリップを差し替えた");
            }
            aoc.ApplyOverrides(list);
            _aocs[key] = aoc;
            _baseOf[aoc] = baseRac;
            if (d != null) _aocAttack[aoc] = d;
            if (guard != null) _aocGuard[aoc] = guard;
            return aoc;
        }

        /// <summary>
        /// Controller を取り替えても、今のステート・時刻・変数・速さを保つ。
        /// 🔴 取り替えると Animator は最初のステート（wakeup）と変数の初期値へ戻る。戻さないと、空中で一瞬立ち姿へ飛んでからクロスフェードする。
        /// </summary>
        private static void SwapPreserving(Animator anim, RuntimeAnimatorController rac)
        {
            int layers = anim.layerCount;
            var hash = new int[layers];
            var time = new float[layers];
            var weight = new float[layers];
            for (int l = 0; l < layers; l++)
            {
                AnimatorStateInfo st = anim.IsInTransition(l) ? anim.GetNextAnimatorStateInfo(l) : anim.GetCurrentAnimatorStateInfo(l);
                hash[l] = st.fullPathHash;
                time[l] = st.normalizedTime;
                weight[l] = anim.GetLayerWeight(l);
            }
            AnimatorControllerParameter[] ps = anim.parameters;
            var vals = new object[ps.Length];
            for (int i = 0; i < ps.Length; i++)
            {
                switch (ps[i].type)
                {
                    case AnimatorControllerParameterType.Bool: vals[i] = anim.GetBool(ps[i].nameHash); break;
                    case AnimatorControllerParameterType.Float: vals[i] = anim.GetFloat(ps[i].nameHash); break;
                    case AnimatorControllerParameterType.Int: vals[i] = anim.GetInteger(ps[i].nameHash); break;
                }
            }
            float speed = anim.speed;

            anim.runtimeAnimatorController = rac;

            for (int i = 0; i < ps.Length; i++)
            {
                if (vals[i] == null) continue;
                switch (ps[i].type)
                {
                    case AnimatorControllerParameterType.Bool: anim.SetBool(ps[i].nameHash, (bool)vals[i]); break;
                    case AnimatorControllerParameterType.Float: anim.SetFloat(ps[i].nameHash, (float)vals[i]); break;
                    case AnimatorControllerParameterType.Int: anim.SetInteger(ps[i].nameHash, (int)vals[i]); break;
                }
            }
            anim.speed = speed;
            for (int l = 0; l < layers && l < anim.layerCount; l++)
            {
                if (hash[l] != 0 && anim.HasState(l, hash[l])) anim.Play(hash[l], l, time[l]);
                anim.SetLayerWeight(l, weight[l]);
            }
            anim.Update(0f);
        }
    }

    /// <summary>構えの差し替えを持っている武器に合わせる（0.3秒に1回・全員の体）。</summary>
    [HarmonyPatch(typeof(Player), "Update")]
    public static class PlayerMotion_Player_Update
    {
        private static readonly Dictionary<int, float> _next = new Dictionary<int, float>();
        private static void Postfix(Player __instance)
        {
            try
            {
                int id = __instance.GetInstanceID();
                float now = Time.time;
                if (_next.TryGetValue(id, out float t) && now < t) return;
                _next[id] = now + 0.3f;
                PlayerMotion.SyncGuard(__instance);
            }
            catch (Exception e) { FirstN.Log("pm_guard_err", 3, $"{PlayerMotion.Tag} 構えの同期で落ちた: {e.Message}"); }
        }
    }

    /// <summary>🔴 Priority.First: Therzie Warfare の同じ横取り（KG の AnimationReplaceManager）より先に走らせる（理由はクラスの説明）。</summary>
    [HarmonyPatch(typeof(ZSyncAnimation), "RPC_SetTrigger")]
    public static class PlayerMotion_ZSyncAnimation_RPC_SetTrigger
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(ZSyncAnimation __instance, Animator ___m_animator, string name)
        {
            try { return !PlayerMotion.OnSetTrigger(__instance, ___m_animator, name); }
            catch (Exception e)
            {
                FirstN.Log("pm_rpc_err", 3, $"{PlayerMotion.Tag} 合図の横取りで落ちた: {e.Message}");
                return name == null || !name.StartsWith(PlayerMotion.TriggerPrefix, StringComparison.Ordinal);
            }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class PlayerMotion_ZNetScene_Awake
    {
        private static void Postfix()
        {
            try { PlayerMotion.EnsureLoaded(); }
            catch (Exception e) { Plugin.Log.LogError($"{PlayerMotion.Tag} 読み込みで落ちた: {e}"); }
        }
    }
}
