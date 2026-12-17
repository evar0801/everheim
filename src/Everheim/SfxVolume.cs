using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 効果音の音量を、音の名前（と親の効果の名前）で下げる・消す（2026-11-18）。
    ///
    /// 作者の言葉:「モブから変な音が鳴ってる。草を踏むみたいな。草原のモブが大体鳴ってる。」（2026-11-16）
    /// 友人（友人C）の言葉（作者が Discord から貼った）:「特定の敵と接敵してる時の効果音がでかすぎる」（2026-11-18）
    ///
    /// SfxWatch の記録（2026-11-18 の本番クライアント）で、イノシシとシカの足音の効果 fx_boar_footstep_walk の中で、
    /// 本来の草の足音 sfx_boar_footstep（Foot_Grass_Walk01）と一緒に、アザラシの這う音 sfx_seal_crawl（Enemy_Seal_Crawl_01）が鳴っていた。
    /// 本物のアザラシの這う音は残し、足音の効果の中で鳴るものだけを消す。
    /// 表は「音の名前@親の名前に含まれる文字=倍率」を ; で区切る。親を問わないときは @ を書かない。倍率 0 で消す。
    /// </summary>
    internal static class SfxVolumeConfig
    {
        public const string Section = "119_SfxVolume";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Rules;
        public static ConfigEntry<bool> RouteModMixers;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true, "効果音の音量を下の表で下げる・消す。各自の端末で効く。");
            RouteModMixers = config.Bind(Section, "RouteModMixers", true,
                "mod が自前で持ち込んだミキサーに繋がった効果音（MonsterLabZ の木クモ・蠅取り、EpicBossFights のエイクシュルの技など）を、" +
                "ゲームの効果音のミキサーへ付け替える。付け替えないと、設定の「全体の音量」「効果音の音量」が効かず常に最大で鳴る。各自の端末で効く。");
            Rules = config.Bind(Section, "Rules", "sfx_seal_crawl@fx_boar_footstep=0",
                "「音の名前@親の効果の名前に含まれる文字=倍率」を ; で区切る。@ から先を書かなければ親を問わない。倍率 0 で消す。" +
                "既定: イノシシ・シカの足音の効果の中で鳴るアザラシの這う音を消す（本物のアザラシの音は残る）。");
        }
    }

    [HarmonyPatch(typeof(ZSFX), nameof(ZSFX.Awake))]
    public static class SfxVolume_ZSFX_Awake
    {
        private sealed class Rule { public string Sfx, Parent; public float Mul; }

        private static string _parsedFrom;
        private static List<Rule> _rules = new List<Rule>();
        private static readonly AccessTools.FieldRef<ZSFX, float> Vol = AccessTools.FieldRefAccess<ZSFX, float>("m_vol");
        private static readonly HashSet<string> Logged = new HashSet<string>();

        private static List<Rule> Rules()
        {
            string s = SfxVolumeConfig.Rules?.Value ?? "";
            if (s == _parsedFrom) return _rules;
            _parsedFrom = s;
            var list = new List<Rule>();
            foreach (string part in s.Split(';'))
            {
                string p = part.Trim();
                int eq = p.LastIndexOf('=');
                if (eq <= 0) continue;
                if (!float.TryParse(p.Substring(eq + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float mul)) continue;
                string left = p.Substring(0, eq).Trim();
                int at = left.IndexOf('@');
                list.Add(new Rule
                {
                    Sfx = (at < 0 ? left : left.Substring(0, at)).Trim(),
                    Parent = at < 0 ? null : left.Substring(at + 1).Trim(),
                    Mul = Mathf.Max(0f, mul),
                });
            }
            _rules = list;
            return list;
        }

        private static void Postfix(ZSFX __instance)
        {
            try
            {
                if (__instance == null || SfxVolumeConfig.Enabled == null || !SfxVolumeConfig.Enabled.Value) return;
                List<Rule> rules = Rules();
                if (rules.Count == 0) return;
                string name = __instance.gameObject.name;
                Transform par = __instance.transform.parent;
                string parent = par != null ? par.name : "";
                foreach (Rule r in rules)
                {
                    if (!name.StartsWith(r.Sfx, StringComparison.OrdinalIgnoreCase)) continue;
                    if (r.Parent != null && parent.IndexOf(r.Parent, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    __instance.m_minVol *= r.Mul;
                    __instance.m_maxVol *= r.Mul;
                    Vol(__instance) *= r.Mul;
                    AudioSource src = __instance.GetComponent<AudioSource>();
                    if (src != null)
                    {
                        if (r.Mul <= 0f) src.mute = true;
                        else src.volume *= r.Mul;
                    }
                    string key = r.Sfx + "@" + r.Parent;
                    if (Logged.Add(key))
                        Plugin.Log.LogInfo($"[SfxVolume] {name.Replace("(Clone)", "")}（親 {parent.Replace("(Clone)", "")}）の音量を ×{r.Mul:0.##} にした（同じ組は2回目から出さない）");
                    return;
                }
            }
            catch (Exception e) { FirstN.Log("sfxvolume", 3, $"[SfxVolume] 落ちた: {e.Message}"); }
        }
    }

    /// <summary>
    /// mod の効果音を、ゲームの効果音のミキサーへ付け替える（2026-11-19）。
    ///
    /// 作者の言葉:「木クモや蠅取り、エイクシュルの外部のmodが追加した技などがうるさすぎるらしい。何とかして原因を特定して対策して。」
    ///
    /// 原因: バニラは設定の「全体の音量 × 効果音の音量」を、ゲームのミキサー（AudioMan.m_masterMixer）の SfxVol に入れて効かせる
    /// （AudioMan.SetSFXVolume。AudioListener.volume は常に 1）。MonsterLabZ（木クモ・蠅取りの sfx_spider_* など）は bundle に入れた
    /// 自前の写しのミキサー「Valheim」の Character・Skills・Big SFX・FootSteps へ、EpicBossFights（エイクシュルの fx_eikthyr_stomp1〜3）は
    /// 自前の「MasterMixer」の SFX_LARGE へ繋いでいて、ゲームのミキサーを通らない。だから音量の設定が効かず、いつも最大で鳴る
    /// （作者の端末は全体の音量 11.5%＝バニラの音は約 -9.4dB。mod の音だけ 0dB）。MonsterLabZ にも付け替えはあるが、
    /// 登録した一部の効果だけで、生き物の声は漏れている。Monstrum は自前で直している。
    /// 直し: ZSFX が生まれたとき（音を鳴らすのは Start なので、その前）、AudioSource の出力がゲームのミキサー以外（または無し）なら、
    /// ゲームの Sfx へ繋ぎ直す（名前に ambient を含むものは環境音、gui は GUI。music は触らない）。
    /// </summary>
    [HarmonyPatch(typeof(ZSFX), nameof(ZSFX.Awake))]
    public static class SfxMixerRoute_ZSFX_Awake
    {
        private static UnityEngine.Audio.AudioMixer _master;
        private static UnityEngine.Audio.AudioMixerGroup _sfx, _gui, _ambient;
        private static readonly HashSet<string> Logged = new HashSet<string>();
        private static int _count;

        internal static UnityEngine.Audio.AudioMixerGroup Sfx => Groups() ? _sfx : null;

        private static bool Groups()
        {
            AudioMan am = AudioMan.instance;
            if (am == null || am.m_masterMixer == null) return false;
            if (_master != am.m_masterMixer)
            {
                _master = am.m_masterMixer;
                _sfx = _gui = null;
                foreach (var g in _master.FindMatchingGroups(string.Empty))
                {
                    if (g == null) continue;
                    if (_sfx == null && string.Equals(g.name, "Sfx", StringComparison.OrdinalIgnoreCase)) _sfx = g;
                    else if (_gui == null && string.Equals(g.name, "GUI", StringComparison.OrdinalIgnoreCase)) _gui = g;
                }
                _ambient = am.m_ambientMixer;
                if (_sfx == null) FirstN.Log("sfxroute-nogroup", 1, "[SfxVolume] ゲームのミキサーに Sfx が見つからない。mod の効果音の付け替えはしない");
            }
            return _sfx != null;
        }

        private static void Postfix(ZSFX __instance)
        {
            try
            {
                if (__instance == null || SfxVolumeConfig.RouteModMixers == null || !SfxVolumeConfig.RouteModMixers.Value) return;
                AudioSource src = __instance.GetComponent<AudioSource>();
                if (src == null) return;
                var from = src.outputAudioMixerGroup;
                if (from != null && _master != null && from.audioMixer == _master) return;
                if (!Groups()) return;
                if (from != null && from.audioMixer == _master) return;
                string gn = from != null ? from.name : "";
                if (gn.IndexOf("music", StringComparison.OrdinalIgnoreCase) >= 0) return;
                var to = gn.IndexOf("ambient", StringComparison.OrdinalIgnoreCase) >= 0 ? (_ambient ?? _sfx)
                       : gn.IndexOf("gui", StringComparison.OrdinalIgnoreCase) >= 0 ? (_gui ?? _sfx)
                       : _sfx;
                src.outputAudioMixerGroup = to;
                _count++;
                string name = __instance.gameObject.name.Replace("(Clone)", "");
                if (Logged.Count < 80 && Logged.Add(name))
                {
                    Transform par = __instance.transform.parent;
                    string mixer = from != null ? $"{(from.audioMixer != null ? from.audioMixer.name : "?")}/{from.name}" : "なし";
                    Plugin.Log.LogInfo($"[SfxVolume] 付け替えた {name}{(par != null ? "（親 " + par.name.Replace("(Clone)", "") + "）" : "")}: mod のミキサー {mixer} → ゲームの {to.name}（累計 {_count}）");
                }
            }
            catch (Exception e) { FirstN.Log("sfxroute", 3, $"[SfxVolume] 付け替えで落ちた: {e.Message}"); }
        }
    }

    /// <summary>
    /// ミキサーに繋がっていない AudioSource を、鳴る瞬間にゲームの効果音のミキサーへ繋ぐ（2026-11-21）。
    ///
    /// 作者の言葉:「武器で敵に攻撃していると時々死ぬほど大きい音が鳴る。これやばすぎる。どの武器でもなるらしい。」
    ///
    /// 上の付け替えは ZSFX を持つ音だけを見ていた。ZSFX を通らずに鳴らす mod の音は、出力のミキサーが無い（null）まま鳴り、
    /// 設定の「全体の音量 × 効果音の音量」が効かず常に最大になる（作者の端末は全体 11.5% なので、ほかの音より約 9dB 大きい）。
    /// 逆コンパイルで見つけたもの:
    ///   EpicLoot の付呪 OffSetAttack（3段目の攻撃の当たりから 0.5 秒以内に殴られると被ダメを減らす）が、そのたびに
    ///     AudioSource.PlayClipAtPoint(sfx_offset) で鳴らす＝攻撃中に時々・どの武器でも（付呪が付いていれば）。
    ///   KeenCombat の自前の OGG（技の音・両手メイスの振り）が、new GameObject に AudioSource を足して PlayOneShot。
    /// 直し: AudioSource の Play・PlayOneShot（中身のある方の重ね）の前で、出力が null ならゲームの Sfx へ繋ぐ。
    /// PlayClipAtPoint は中で Play を呼ぶのでこれで拾える。繋いだ音は名前ごとに1回ログへ出す（どの音だったかを後で引ける）。
    /// </summary>
    // 🔴 属性では当てない（Unity 本体の関数で当て損ねると PatchAll ごと止まる）。Plugin が PatchAll の後に Apply を呼ぶ。
    public static class SfxMixerRoute_AudioSourcePlay
    {
        private static readonly HashSet<string> Logged = new HashSet<string>();

        internal static void Apply(Harmony h)
        {
            var pre = new HarmonyMethod(AccessTools.Method(typeof(SfxMixerRoute_AudioSourcePlay), nameof(Prefix)));
            var ok = new List<string>();
            foreach (var m in TargetMethods())
            {
                try { h.Patch(m, prefix: pre); ok.Add(m.Name + "(" + m.GetParameters().Length + ")"); }
                catch (Exception e) { Plugin.Log.LogWarning($"[SfxVolume] AudioSource.{m.Name} に当てられなかった: {e.Message}"); }
            }
            Plugin.Log.LogInfo($"[SfxVolume] ミキサーの無い音の付け替えを AudioSource に当てた: {string.Join(", ", ok.ToArray())}");
        }

        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            foreach (var m in typeof(AudioSource).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                if (m.Name != "Play" && m.Name != "PlayOneShot" && m.Name != "PlayDelayed" && m.Name != "PlayScheduled") continue;
                if ((m.GetMethodImplementationFlags() & System.Reflection.MethodImplAttributes.InternalCall) != 0) continue;
                System.Reflection.MethodBody body = null;
                try { body = m.GetMethodBody(); } catch { }
                if (body == null) continue;
                yield return m;
            }
        }

        private static void Prefix(AudioSource __instance)
        {
            try
            {
                if (__instance == null || __instance.outputAudioMixerGroup != null) return;
                if (SfxVolumeConfig.RouteModMixers == null || !SfxVolumeConfig.RouteModMixers.Value) return;
                var to = SfxMixerRoute_ZSFX_Awake.Sfx;
                if (to == null) return;
                __instance.outputAudioMixerGroup = to;
                string name = __instance.gameObject.name.Replace("(Clone)", "");
                string clip = __instance.clip != null ? __instance.clip.name : "";
                if (Logged.Count < 80 && Logged.Add(name + "|" + clip))
                    Plugin.Log.LogInfo($"[SfxVolume] ミキサーの無い音をゲームの {to.name} へ繋いだ: {name}{(clip.Length > 0 ? "（" + clip + "）" : "")}");
            }
            catch (Exception e) { FirstN.Log("sfxroute-play", 3, $"[SfxVolume] 鳴る前の付け替えで落ちた: {e.Message}"); }
        }
    }
}
