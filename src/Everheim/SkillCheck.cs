using System;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// 297_SkillCheck — スキルチェックの土台（PoC・2026-11-23・枝 poc/chest-trap）。
    ///
    /// 作者の言葉:「さっきから出るスキルチェックですが、DBDというゲームの発電機を回している最中に来るあれです。調べて模倣してほしいな。
    ///   ここはしっかり作りこみたいから、参考になるやつを持ってきてもいい。」
    ///
    /// 形（Dead by Daylight の発電機の判定を真似た。値の出どころは docs/knowledge/調査/ の「DBD のスキルチェック…」）:
    ///   ・前触れの音（鐘）が鳴り、WarningSeconds 後に円が出る。円の上を針が 12 時から右回りに1周する（RotationSeconds）。
    ///   ・円の上に成功の範囲が1つある。先頭の細い帯が大成功（GreatFraction）、続く枠が成功（GoodFraction）。
    ///     範囲の始まりは 4 時〜11 時のどこか（ただし1周の中に収まる所）。
    ///   ・針が範囲の中にあるうちにボタンを押せば成功。範囲の外で押す・1周しても押さない、は失敗。
    ///   ・判定の間はプレイヤーの操作を止める（キーが Space＝ジャンプと同じなので、跳ばないように）。
    ///   ・範囲は、周の始まりから MinReactSeconds（0.3 秒）進んだ所より後のどこかにランダムで置く（作者「人間の反射的に0.3秒ぐらいから配置」）。
    ///   ・周を重ねられる（SkillCheckSpec.Laps）。周ごとに範囲が1つあり、通ると消えて、次の周に新しい範囲が出る。
    ///     周の変わり目で逆回りになる（ReverseChance）・周ごとに範囲が小さくなる（ShrinkPerLap）。等級の高い箱で使う（298_ChestTrap）。
    ///   ・2026-11-23 作者決裁: キーは Space に固定・円と同時に画面の下へ「Space」の文字だけ・開けようとした瞬間に出す（前触れ 0）・速さは DAD の鍵付きの宝箱くらい。
    ///
    /// 呼び方（他の箇所からも使う）:
    ///   SkillCheck.Begin(result => { ... });              // 既定の値で
    ///   SkillCheck.Begin(result => { ... }, spec);         // 値を変えて（SkillCheckSpec）
    ///   result は Great / Good / Fail。Begin は判定中なら false を返して何もしない。
    /// </summary>
    internal static class SkillCheckConfig
    {
        public const string Section = "297_SkillCheck";
        public static ConfigEntry<float> RotationSeconds, GreatFraction, GoodFraction, WarningSeconds, MinReactSeconds, Size, Volume, PressGraceSeconds;

        public static void Bind(ConfigFile c)
        {
            RotationSeconds = c.Bind(Section, "RotationSeconds", 0.8f, new ConfigDescription(
                "針が1周する秒数。作者「DADの鍵付きの宝箱開けるときぐらいの速さ」「1周するのに0.8秒ぐらい」（2026-11-23）。DBD の発電機は 1.1 s。", new AcceptableValueRange<float>(0.3f, 5f)));
            GreatFraction = c.Bind(Section, "GreatFraction", 0.03f, new ConfigDescription(
                "大成功の範囲の幅（円の割合）。DBD の発電機の Great Success Zone 3 %。", new AcceptableValueRange<float>(0f, 0.5f)));
            GoodFraction = c.Bind(Section, "GoodFraction", 0.13f, new ConfigDescription(
                "成功の範囲の幅（円の割合・大成功の後ろに続く）。DBD の発電機の Good Success Zone 13 %。", new AcceptableValueRange<float>(0f, 0.6f)));
            WarningSeconds = c.Bind(Section, "WarningSeconds", 0f, new ConfigDescription(
                "音から円が出るまでの秒数。作者「チェストを空けようとした瞬間」なので 0（開けようとした瞬間に音と円が同時に出る）。", new AcceptableValueRange<float>(0f, 3f)));
            MinReactSeconds = c.Bind(Section, "MinReactSeconds", 0.3f, new ConfigDescription(
                "範囲を置く一番早い所（周の始まりから針がこの秒数進んだ所）。そこから周の終わりまでのどこかにランダムで置く。作者「人間の反射的に0.3秒ぐらいから配置するようにしてね」。", new AcceptableValueRange<float>(0f, 2f)));
            Size = c.Bind(Section, "Size", 190f, new ConfigDescription(
                "円の直径（1920×1080 の画面での px）。", new AcceptableValueRange<float>(60f, 600f)));
            Volume = c.Bind(Section, "Volume", 0.6f, new ConfigDescription("音の大きさ。", new AcceptableValueRange<float>(0f, 1f)));
            PressGraceSeconds = c.Bind(Section, "PressGraceSeconds", 0.03f, new ConfigDescription(
                "押したこまの判定を、画面に出ていた針よりこの秒数だけ前まで広げる（画面の表示の遅れのぶん）。2026-12-05 友人「ぴったり止められなくて（ラグがある）絶対食らう」。", new AcceptableValueRange<float>(0f, 0.2f)));
        }
    }

    public enum SkillCheckResult { Fail, Good, Great }

    /// <summary>1回の判定の値。null の項目は設定（297_SkillCheck）の値を使う。</summary>
    public sealed class SkillCheckSpec
    {
        public float? RotationSeconds, GreatFraction, GoodFraction, WarningSeconds, MinReactSeconds, PressGraceSeconds;
        /// <summary>周の数（1＝1周だけ）。周ごとに範囲が1つあり、全部通れば成功。</summary>
        public int Laps = 1;
        /// <summary>周の変わり目で逆回りになる確率（2周目から）。</summary>
        public float ReverseChance;
        /// <summary>周ごとに範囲の幅に掛ける倍率（1＝小さくならない）。</summary>
        public float ShrinkPerLap = 1f;
        /// <summary>乱数の種（試験で固定するとき）。null なら毎回ランダム。</summary>
        public int? Seed;
    }

    /// <summary>
    /// 1周ぶんの範囲。角度は「その周で針が進んだ角度」（0〜360・逆回りでも進んだ分で数える）。
    /// 画面の角度（12 時から右回り）は Reversed なら 360 − 進んだ角度。
    /// </summary>
    public struct SkillCheckLayout
    {
        public float StartDeg, GreatDeg, GoodDeg;
        public bool Reversed, Hidden;
        public float GreatEnd => StartDeg + GreatDeg;
        public float GoodEnd => StartDeg + GreatDeg + GoodDeg;

        public SkillCheckResult Judge(float progressDeg)
        {
            if (progressDeg >= StartDeg && progressDeg < GreatEnd) return SkillCheckResult.Great;
            if (progressDeg >= GreatEnd && progressDeg < GoodEnd) return SkillCheckResult.Good;
            return SkillCheckResult.Fail;
        }

        /// <summary>
        /// 🔴 押したこまの判定（2026-12-05）。押した瞬間はこまの中のどこか分からないので、
        /// 画面に出ていた針（fromDeg＝前のこまの角度、表示の遅れのぶん少し前まで）から、このこまで進んだ角度（toDeg）までの間に
        /// 範囲が掛かっていれば通す。大成功に掛かれば大成功。
        /// 直す前は toDeg（まだ画面に出ていない針）1点で判定していて、こまが重いほど判定が遅れて外れた。
        /// </summary>
        public SkillCheckResult JudgeSpan(float fromDeg, float toDeg)
        {
            if (toDeg < fromDeg) { float t = fromDeg; fromDeg = toDeg; toDeg = t; }
            if (toDeg >= StartDeg && fromDeg < GreatEnd && GreatDeg > 0f) return SkillCheckResult.Great;
            if (toDeg >= GreatEnd && fromDeg < GoodEnd) return SkillCheckResult.Good;
            return SkillCheckResult.Fail;
        }

        public float ToScreen(float progressDeg) => Reversed ? 360f - progressDeg : progressDeg;
    }

    /// <summary>
    /// 判定の進み（画面を持たない。画面 SkillCheckHud と、試験の絵の両方がこれを回す）。
    /// Step(dt, 押した) を毎フレーム呼ぶ。Done になったら Result を見る。
    /// </summary>
    public sealed class SkillCheckRun
    {
        public readonly float Rotation, Warning, MinReact, Grace;
        public readonly int Laps;
        public int Lap { get; private set; }            // 0 始まり
        public float Progress { get; private set; }     // その周で進んだ角度
        public float Elapsed { get; private set; }
        public SkillCheckLayout Layout { get; private set; }
        public bool Done { get; private set; }
        public SkillCheckResult Result { get; private set; } = SkillCheckResult.Fail;
        public float FailedAt { get; private set; } = -1f;
        public SkillCheckResult LastHit { get; private set; }
        public int HitCount { get; private set; }
        /// <summary>範囲（画面の絵）が変わった回数。画面はこれが変わったら描き直す。</summary>
        public int Version { get; private set; }
        public bool Shown => Elapsed >= Warning;
        public float ScreenDeg => Layout.ToScreen(Mathf.Min(Progress, 360f));

        private readonly float _great, _good, _reverse, _shrink;
        private readonly System.Random _rnd;
        private bool _hit, _allGreat = true, _reversed;
        private float _scale = 1f;

        public SkillCheckRun(SkillCheckSpec s)
        {
            s = s ?? new SkillCheckSpec();
            Rotation = Mathf.Max(0.1f, s.RotationSeconds ?? Cfg(SkillCheckConfig.RotationSeconds, 0.8f));
            Warning = s.WarningSeconds ?? Cfg(SkillCheckConfig.WarningSeconds, 0f);
            MinReact = s.MinReactSeconds ?? Cfg(SkillCheckConfig.MinReactSeconds, 0.3f);
            Grace = Mathf.Max(0f, s.PressGraceSeconds ?? Cfg(SkillCheckConfig.PressGraceSeconds, 0.03f));
            _great = 360f * (s.GreatFraction ?? Cfg(SkillCheckConfig.GreatFraction, 0.03f));
            _good = 360f * (s.GoodFraction ?? Cfg(SkillCheckConfig.GoodFraction, 0.13f));
            Laps = Mathf.Clamp(s.Laps, 1, 9);
            _reverse = Mathf.Clamp01(s.ReverseChance);
            _shrink = Mathf.Clamp(s.ShrinkPerLap, 0.2f, 1f);
            _rnd = s.Seed.HasValue ? new System.Random(s.Seed.Value) : new System.Random(UnityEngine.Random.Range(int.MinValue, int.MaxValue));
            NewLap();
        }

        private static float Cfg(ConfigEntry<float> e, float d) => e != null ? e.Value : d;

        private void NewLap()
        {
            float gr = _great * _scale, gd = _good * _scale;
            float frameDeg = 360f * (1f / 60f) / Rotation;            // 60fps の1こまで針が進む角度。大成功の帯はこれより細くしない（細いと押せる瞬間が無くなる）
            if (_great > 0f && gr < frameDeg) gr = frameDeg;
            if (gd < frameDeg) gd = frameDeg;
            float min = 360f * MinReact / Rotation;                   // 周の始まりから 0.3 秒ぶん先より前には置かない
            float max = 360f - gr - gd - 2f;                           // 周の終わり（12 時）を越えない
            if (max < min) max = min;
            Layout = new SkillCheckLayout { StartDeg = min + (float)_rnd.NextDouble() * (max - min), GreatDeg = gr, GoodDeg = gd, Reversed = _reversed };
            _hit = false;
            Version++;
        }

        /// <summary>
        /// 1こまで進める時間の上限（秒）。重いこま（箱を開けた直後など）で針が範囲ごと飛び越え、見る前に失敗になるのを防ぐ
        ///（2026-11-27 の E2E: 開けた直後の1こまが約 0.54 秒で、針が 242 度まで飛んで失敗した）。10fps より速いこまは今までと同じ。
        /// 1こまで最大 45 度（1周 0.8 秒のとき）なので、範囲の前の 0.3 秒（MinReact＝135 度）は飛び越えない。
        /// </summary>
        public const float MaxStep = 0.1f;

        /// <summary>
        /// 1こま進める。pressed はこのこまで Space を押したか。
        /// pressAt（0 以上）は、このこまの中で押した角度（台本の skillpress が使う。こまの粗さに依らずにその角度で判定する）。
        /// </summary>
        public void Step(float dt, bool pressed, float pressAt = -1f) => Step(dt, pressed, pressAt, -1f);

        /// <summary>
        /// 押した瞬間がこのこまの終わりから何秒前か（ago）から、その瞬間の針の角度を出す（2026-12-05 J-13・作者「入力の反応をしっかりさせよう」）。
        /// こまの初め（before）から終わり（progress）の間に収める。ago が使えない（負・こまより古い）なら -1。
        /// </summary>
        public static float AgoDeg(float before, float progress, float ago, float rotation, float dt)
        {
            if (ago < 0f || rotation <= 0f || ago > Mathf.Min(dt, MaxStep) + 0.05f) return -1f;
            float d = progress - 360f * ago / rotation;
            return Mathf.Clamp(d, Mathf.Min(before, progress), progress);
        }

        /// <summary>
        /// pressedAgo（0 以上）: 人が押した瞬間が、このこまの終わりから何秒前か（キーボードのイベントの時刻から）。
        /// あるときは、こまの粗さに依らず押した瞬間の針で判定する（画面の遅れの猶予 Grace の分だけ手前も含める）。
        /// </summary>
        public void Step(float dt, bool pressed, float pressAt, float pressedAgo)
        {
            if (Done) return;
            dt = Mathf.Min(dt, MaxStep);
            Elapsed += dt;
            if (!Shown) return;                       // 前触れの間は押しても数えない
            float before = Progress;
            Progress += 360f * dt / Rotation;
            if (pressed && !_hit)
            {
                SkillCheckResult r;
                if (pressAt >= before && pressAt <= Progress) r = Layout.Judge(Mathf.Min(pressAt, 360f));   // 台本が押した角度を渡したとき
                else if (AgoDeg(before, Progress, pressedAgo, Rotation, dt) is float at && at >= 0f)
                {
                    // 🔴 押した瞬間の時刻がわかるとき: その瞬間の針（at）と、画面の遅れの猶予の分だけ手前までで判定する
                    float grace = 360f * Grace / Rotation;
                    r = Layout.JudgeSpan(Mathf.Max(0f, at - grace), Mathf.Min(at, 360f));
                    LastPressDeg = at;
                }
                else
                {
                    // 🔴 人が押したとき: 画面に出ていた針（before）から、このこまで進んだ所までの間で判定する（JudgeSpan）
                    float grace = 360f * Grace / Rotation;
                    r = Layout.JudgeSpan(Mathf.Max(0f, before - grace), Mathf.Min(Progress, 360f));
                }
                if (r == SkillCheckResult.Fail) { Finish(SkillCheckResult.Fail); return; }
                if (r != SkillCheckResult.Great) _allGreat = false;
                _hit = true;
                var l = Layout; l.Hidden = true; Layout = l;   // 通った範囲は消す
                Version++;
                LastHit = r;
                HitCount++;
            }
            if (Progress >= 360f)
            {
                if (!_hit) { Finish(SkillCheckResult.Fail); return; }   // 1周しても押さなかった
                Lap++;
                if (Lap >= Laps) { Finish(_allGreat ? SkillCheckResult.Great : SkillCheckResult.Good); return; }
                Progress -= 360f;
                if (_rnd.NextDouble() < _reverse) _reversed = !_reversed;   // 周の変わり目で逆回り
                _scale *= _shrink;                                          // 周ごとに範囲が小さくなる
                NewLap();
            }
        }

        private void Finish(SkillCheckResult r)
        {
            Done = true;
            Result = r;
            if (r == SkillCheckResult.Fail) FailedAt = Progress;
        }

        public void Abort() { if (!Done) Finish(SkillCheckResult.Fail); }

        /// <summary>押した瞬間の時刻から出した針の角度（最後の1回・ログと試験用）。</summary>
        public float LastPressDeg = -1f;
    }

    public static class SkillCheck
    {
        internal const string Tag = "[Everheim/スキルチェック] ";
        private static SkillCheckHud _hud;

        /// <summary>判定の最中か（操作を止めている間も含む）。</summary>
        public static bool Active => _hud != null && _hud.Busy;

        /// <summary>判定を始める。結果は done に返る。判定中・画面が無いときは false。</summary>
        public static bool Begin(Action<SkillCheckResult> done, SkillCheckSpec spec = null)
        {
            if (done == null) return false;
            if (_hud == null)
            {
                if (Hud.instance == null) return false;
                _hud = Hud.instance.gameObject.GetComponent<SkillCheckHud>() ?? Hud.instance.gameObject.AddComponent<SkillCheckHud>();
            }
            if (_hud.Busy) return false;
            _hud.Run(new SkillCheckRun(spec), done);
            return true;
        }

        internal static void Forget(SkillCheckHud h) { if (_hud == h) _hud = null; }

        /// <summary>試験用（台本の skillpress）: great／good／miss で自動で押す。none・null は人が押す。</summary>
        internal static string AutoPress;
    }

    /// <summary>判定の間はプレイヤーの操作を止める（キーの Space がジャンプと同じ）。</summary>
    [HarmonyPatch(typeof(PlayerController), "TakeInput")]
    public static class PlayerController_TakeInput_SkillCheck
    {
        private static void Postfix(ref bool __result)
        {
            if (__result && SkillCheck.Active) __result = false;
        }
    }

    /// <summary>Hud に付いて、円を描き、針を回し、Space を読む。</summary>
    internal sealed class SkillCheckHud : MonoBehaviour
    {
        private const int Tex = 256;
        private GameObject _root;
        private RawImage _dial, _needle;
        private TextMeshProUGUI _key;
        private CanvasGroup _group;
        private AudioSource _audio;
        private AudioClip _gong, _tick, _miss;

        private SkillCheckRun _run;
        private int _drawn = -1;
        private Action<SkillCheckResult> _done;
        private float _releaseAt;   // 結果の後、操作を返す時刻
        private float _fadeAt;
        private int _hits;

        public bool Busy => (_run != null && !_run.Done) || Time.unscaledTime < _releaseAt;

        private void OnDestroy() { SkillCheck.Forget(this); if (_root != null) Destroy(_root); }

        private void Build()
        {
            if (_root != null) return;
            _root = new GameObject("EverheimSkillCheck", typeof(RectTransform));
            DontDestroyOnLoad(_root);
            var cv = _root.AddComponent<Canvas>();
            cv.renderMode = RenderMode.ScreenSpaceOverlay;
            cv.sortingOrder = 30000;
            var sc = _root.AddComponent<CanvasScaler>();
            sc.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            sc.referenceResolution = new Vector2(1920f, 1080f);
            sc.matchWidthOrHeight = 1f;
            _group = _root.AddComponent<CanvasGroup>();
            _group.blocksRaycasts = false;
            _group.interactable = false;

            _dial = MakeImage("dial", SkillCheckArt.NeedleTexture(Tex));   // 中身は判定ごとに描き直す
            _needle = MakeImage("needle", SkillCheckArt.NeedleTexture(Tex));
            _key = MakeKeyLabel();   // 画面の下の方にキーの名前だけ（作者「下の方にspaceキーという文字を…同時に出す」）
            _audio = _root.AddComponent<AudioSource>();
            _audio.playOnAwake = false;
            _audio.spatialBlend = 0f;
            _gong = SkillCheckSound.Gong();
            _tick = SkillCheckSound.Tick();
            _miss = SkillCheckSound.Miss();
            _root.SetActive(false);
        }

        private TextMeshProUGUI MakeKeyLabel()
        {
            var go = new GameObject("key", typeof(RectTransform));
            go.transform.SetParent(_root.transform, false);
            var t = go.AddComponent<TextMeshProUGUI>();
            TMP_Text src = MessageHud.instance != null ? MessageHud.instance.m_messageText : null;
            if (src != null) { t.font = src.font; t.fontSharedMaterial = src.fontSharedMaterial; }
            t.text = "Space";
            t.fontSize = 34;
            t.color = SkillCheckArt.Line;
            t.alignment = TextAlignmentOptions.Center;
            t.raycastTarget = false;
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0f);
            rt.pivot = new Vector2(0.5f, 0f);
            rt.anchoredPosition = new Vector2(0f, 170f);
            rt.sizeDelta = new Vector2(400f, 60f);
            return t;
        }

        private RawImage MakeImage(string name, Texture2D tex)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(_root.transform, false);
            var img = go.AddComponent<RawImage>();
            img.texture = tex;
            img.raycastTarget = false;
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            return img;
        }

        public void Run(SkillCheckRun run, Action<SkillCheckResult> done)
        {
            Build();
            _run = run;
            _done = done;
            _drawn = -1;
            _hits = 0;
            _fadeAt = 0f;
            float size = SkillCheckConfig.Size?.Value ?? 190f;
            ((RectTransform)_dial.transform).sizeDelta = new Vector2(size, size);
            ((RectTransform)_needle.transform).sizeDelta = new Vector2(size, size);
            _needle.transform.localRotation = Quaternion.identity;
            _group.alpha = 1f;
            _root.SetActive(false);
            Play(_gong);
            Plugin.Log.LogInfo(SkillCheck.Tag + $"開始 周={run.Laps} 1周={run.Rotation:0.00}s 前触れ={run.Warning:0.00}s 範囲={run.Layout.StartDeg:0.0}〜{run.Layout.GoodEnd:0.0}度");
        }

        private void Play(AudioClip c)
        {
            if (c == null || _audio == null) return;
            _audio.PlayOneShot(c, SkillCheckConfig.Volume?.Value ?? 0.6f);
        }

        /// <summary>キーは Space に固定（作者「スキルチェックのキーは固定でいいよ」）。</summary>
        private static bool Pressed()
        {
            try { return ZInput.GetKeyDown(KeyCode.Space); } catch { return false; }
        }

        // ── 押した瞬間の時刻（Input System のキーボードの最後のイベントの時刻）。Everheim は Unity.InputSystem を参照しないので反射で引く ──
        private static bool _agoTried;
        private static System.Reflection.PropertyInfo _kbCurrent, _kbLast;

        /// <summary>今押した Space が、何秒前に押されたか（キーボードの最後のイベントの時刻から）。取れなければ -1。</summary>
        private static float PressedAgo()
        {
            try
            {
                if (!_agoTried)
                {
                    _agoTried = true;
                    Type kb = AccessTools.TypeByName("UnityEngine.InputSystem.Keyboard");
                    Type dev = AccessTools.TypeByName("UnityEngine.InputSystem.InputDevice");
                    _kbCurrent = kb?.GetProperty("current", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                    _kbLast = dev?.GetProperty("lastUpdateTime");
                }
                object k = _kbCurrent?.GetValue(null);
                if (k == null || _kbLast == null) return -1f;
                double last = (double)_kbLast.GetValue(k);
                double ago = Time.realtimeSinceStartupAsDouble - last;
                return ago >= 0d && ago < 0.25d ? (float)ago : -1f;
            }
            catch { return -1f; }
        }

        private void Update()
        {
            if (_run == null || _run.Done)
            {
                if (_root != null && _root.activeSelf && _fadeAt > 0f)
                {
                    float a = 1f - (Time.unscaledTime - _fadeAt) / 0.35f;
                    _group.alpha = Mathf.Clamp01(a);
                    if (a <= 0f) _root.SetActive(false);
                }
                return;
            }
            float dt = Time.unscaledDeltaTime;
            float autoAt = AutoAt(dt);
            bool human = Pressed();
            float ago = human && autoAt < 0f ? PressedAgo() : -1f;
            _run.Step(dt, human || autoAt >= 0f, autoAt, ago);
            if (human && _agoLog++ < 6) Plugin.Log.LogInfo(SkillCheck.Tag + $"SKC_PRESS 押した瞬間 {(ago >= 0f ? (ago * 1000f).ToString("0") + "ms 前" : "時刻なし")} 針={_run.LastPressDeg:0.0}度 結果={(_run.Done ? _run.Result.ToString() : _run.LastHit.ToString())}");
            if (_run.Shown && !_root.activeSelf) _root.SetActive(true);
            if (_run.HitCount != _hits) { _hits = _run.HitCount; if (!_run.Done) Play(_tick); }
            if (_drawn != _run.Version)
            {
                _drawn = _run.Version;
                var old = _dial.texture as Texture2D;
                _dial.texture = SkillCheckArt.DialTexture(Tex, _run.Layout);
                if (old != null) Destroy(old);
            }
            _needle.transform.localRotation = Quaternion.Euler(0f, 0f, -_run.ScreenDeg);
            if (_run.Done) Finish();
        }

        /// <summary>
        /// 台本の skillpress。この1こまで針が狙いの角度をまたぐなら、その角度を返す（またがなければ -1）。
        /// 判定は Step がその角度で行う（前は「またぐなら押す」だけで、判定は進んだ後の角度だったので、重いこまでは範囲の外になった）。
        /// </summary>
        private static int _agoLog;

        private float AutoAt(float dt)
        {
            string m = SkillCheck.AutoPress;
            if (string.IsNullOrEmpty(m) || m == "none" || !_run.Shown) return -1f;
            SkillCheckLayout l = _run.Layout;
            if (l.Hidden) return -1f;
            float next = _run.Progress + 360f * Mathf.Min(dt, SkillCheckRun.MaxStep) / _run.Rotation;
            float target = m == "great" ? l.StartDeg + 0.01f : m == "good" ? l.GreatEnd + l.GoodDeg * 0.5f : l.StartDeg * 0.5f;
            return _run.Progress < target && next >= target ? target : -1f;
        }

        private void Finish()
        {
            SkillCheckResult r = _run.Result;
            _releaseAt = Time.unscaledTime + 0.2f;    // 押した同じ一瞬でジャンプが出ないように少し待ってから操作を返す
            _fadeAt = Time.unscaledTime + (r == SkillCheckResult.Fail ? 0.05f : 0.15f);
            Play(r == SkillCheckResult.Fail ? _miss : _tick);
            Plugin.Log.LogInfo(SkillCheck.Tag + $"結果 {r}（通った周={_run.HitCount}/{_run.Laps}" + (r == SkillCheckResult.Fail ? $"・外した角度={_run.FailedAt:0.0}" : "") + "）");
            var d = _done;
            _done = null;
            try { d?.Invoke(r); }
            catch (Exception e) { Plugin.Log.LogError(SkillCheck.Tag + "結果を受ける側で例外: " + e); }
        }
    }

    /// <summary>
    /// 円と針の絵。外から何も持ち込まず、その場で描く（他人の資産を使わない）。
    /// 色は Valheim の画面の色に寄せる（薄い羊皮紙色の線・明るい金の帯・橙の針）。
    /// </summary>
    public static class SkillCheckArt
    {
        public static readonly Color Line = new Color(0.93f, 0.86f, 0.70f, 0.95f);
        public static readonly Color Great = new Color(1.00f, 0.95f, 0.78f, 1f);
        public static readonly Color Needle = new Color(0.96f, 0.42f, 0.10f, 1f);
        public static readonly Color Back = new Color(0.05f, 0.04f, 0.03f, 0.38f);

        // 半径は絵の大きさに対する割合
        private const float R = 0.40f, RingW = 0.0055f, ZoneW = 0.040f, ZoneLine = 0.008f;

        /// <summary>12 時から右回りの角度（度）。</summary>
        private static float AngleOf(float x, float y)
        {
            float a = Mathf.Atan2(x, y) * Mathf.Rad2Deg;
            return a < 0f ? a + 360f : a;
        }

        private static float Cover(float d, float half, float aa) => Mathf.Clamp01((half - Mathf.Abs(d)) / aa + 0.5f);

        private static Color Over(Color dst, Color src, float a)
        {
            a *= src.a;
            float oa = a + dst.a * (1f - a);
            if (oa <= 0f) return new Color(0, 0, 0, 0);
            Color c = (src * a + dst * dst.a * (1f - a)) / oa;
            c.a = oa;
            return c;
        }

        /// <summary>円の輪と成功の範囲（針は別）。</summary>
        public static Texture2D DialTexture(int n, SkillCheckLayout l)
        {
            var px = DialPixels(n, l);
            return ToTexture(n, px);
        }

        public static Color[] DialPixels(int n, SkillCheckLayout l)
        {
            var px = new Color[n * n];
            float aa = 1.2f / n;
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u = (x + 0.5f) / n - 0.5f, v = (y + 0.5f) / n - 0.5f;
                float r = Mathf.Sqrt(u * u + v * v);
                float ang = AngleOf(u, v);
                if (l.Reversed) ang = 360f - ang;   // 逆回りの周は、進んだ角度で描く（画面では左右が逆になる）
                float arcPx = Mathf.Deg2Rad * R;   // 1度あたりの長さ（割合）
                float dStart = (ang - l.StartDeg) * arcPx, dEnd = (l.GoodEnd - ang) * arcPx;
                float arcIn = l.Hidden ? 0f : Mathf.Clamp01(Mathf.Min(dStart, dEnd) / aa + 0.5f);          // 範囲の角度の中か
                float radial = l.Hidden ? 0f : Cover(r - R, ZoneW * 0.5f + ZoneLine * 0.5f, aa);          // 範囲の太さの中か
                Color c = new Color(0, 0, 0, 0);
                c = Over(c, Back, Cover(r - R * 0.5f, R * 0.5f + ZoneW, aa));             // 薄い下地
                c = Over(c, Line, Cover(r - R, RingW, aa) * (1f - arcIn));                // 細い輪（範囲の所は枠で描く）
                // 成功の範囲＝枠（外と内の線・両端の線）
                float edge = Mathf.Max(Cover(r - (R + ZoneW * 0.5f), ZoneLine * 0.5f, aa), Cover(r - (R - ZoneW * 0.5f), ZoneLine * 0.5f, aa)) * arcIn;
                float ends = Mathf.Max(Cover(dStart, ZoneLine * 0.5f, aa), Cover(dEnd, ZoneLine * 0.5f, aa)) * radial;
                c = Over(c, Line, Mathf.Max(edge, ends));
                // 大成功＝先頭の塗りつぶしの帯
                float gIn = Mathf.Clamp01(Mathf.Min(dStart, (l.GreatEnd - ang) * arcPx) / aa + 0.5f);
                c = Over(c, Great, gIn * radial);
                px[y * n + x] = c;
            }
            return px;
        }

        /// <summary>針（12 時を向いた細い線。回すのは RectTransform）。</summary>
        public static Texture2D NeedleTexture(int n) => ToTexture(n, NeedlePixels(n, 0f));

        public static Color[] NeedlePixels(int n, float deg)
        {
            var px = new Color[n * n];
            float aa = 1.2f / n;
            float s = Mathf.Sin(deg * Mathf.Deg2Rad), co = Mathf.Cos(deg * Mathf.Deg2Rad);
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u = (x + 0.5f) / n - 0.5f, v = (y + 0.5f) / n - 0.5f;
                // 針の向き (s, co) に沿った長さと、横の距離
                float along = u * s + v * co, side = u * co - v * s;
                float len = Mathf.Clamp01((along - R * 0.10f) / aa + 0.5f) * Mathf.Clamp01((R + ZoneW * 0.9f - along) / aa + 0.5f);
                float w = 0.0085f * (1f - 0.35f * Mathf.Clamp01(along / R));
                float a = len * Cover(side, w, aa);
                px[y * n + x] = new Color(Needle.r, Needle.g, Needle.b, a);
            }
            return px;
        }

        private static Texture2D ToTexture(int n, Color[] px)
        {
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            t.SetPixels(px);
            t.Apply(false, false);
            return t;
        }

        /// <summary>試験用: 1こま（下地の色の上に円と針を重ねた絵）の画素（PNG にするのは呼ぶ側）。</summary>
        public static Color[] FramePixels(int n, SkillCheckLayout l, float needleDeg, Color bg)
        {
            var d = DialPixels(n, l);
            var nd = NeedlePixels(n, needleDeg);
            var px = new Color[n * n];
            for (int i = 0; i < px.Length; i++)
            {
                Color c = bg;
                c = Over(c, d[i], 1f);
                c = Over(c, nd[i], 1f);
                c.a = 1f;
                px[i] = c;
            }
            return px;
        }
    }

    /// <summary>音もその場で作る（鐘・成功の小さな音・失敗の濁った音）。</summary>
    internal static class SkillCheckSound
    {
        private const int Rate = 44100;

        private static AudioClip Make(string name, float sec, Func<float, float> f)
        {
            int n = (int)(Rate * sec);
            var d = new float[n];
            for (int i = 0; i < n; i++) d[i] = Mathf.Clamp(f(i / (float)Rate), -1f, 1f);
            var c = AudioClip.Create(name, n, 1, Rate, false);
            c.SetData(d, 0);
            return c;
        }

        /// <summary>前触れ: 低めの鐘（倍音の違う正弦波を重ね、ゆっくり消す）。</summary>
        public static AudioClip Gong() => Make("everheim_sc_gong", 1.4f, t =>
        {
            float atk = Mathf.Clamp01(t / 0.004f);
            float v = 0.55f * Mathf.Sin(2f * Mathf.PI * 196f * t) * Mathf.Exp(-t * 2.6f)
                    + 0.30f * Mathf.Sin(2f * Mathf.PI * 523f * t) * Mathf.Exp(-t * 4.0f)
                    + 0.18f * Mathf.Sin(2f * Mathf.PI * 811f * t) * Mathf.Exp(-t * 6.5f)
                    + 0.10f * Mathf.Sin(2f * Mathf.PI * 1247f * t) * Mathf.Exp(-t * 9f);
            return atk * v * 0.8f;
        });

        public static AudioClip Tick() => Make("everheim_sc_tick", 0.12f, t =>
            0.6f * Mathf.Sin(2f * Mathf.PI * 1320f * t) * Mathf.Exp(-t * 45f));

        public static AudioClip Miss() => Make("everheim_sc_miss", 0.35f, t =>
        {
            float saw = 2f * (t * 92f - Mathf.Floor(t * 92f + 0.5f));
            return 0.45f * saw * Mathf.Exp(-t * 9f);
        });
    }
}
