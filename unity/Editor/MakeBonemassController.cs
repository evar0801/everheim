// MakeBonemassController.cs — Unity Editor 用。ボーンマス（Bonemass）の拡張コントローラを作る。
//
// 仕組みは長老の MakeExtendedController.cs と同じ（バニラと同じ名前の空クリップを置き、実機で Everheim の
// `.motion`（inherit = true）が中身を本物に差し替える）。違うのは次の2つ。
//
//   ① ステートマシンはバニラの bonemass_animator の形をそのまま写す（2026-10-15 にゲームのバンドル c4210710 を
//      UnityPy で読んだ。眠り → 起き上がり、歩きは turn_speed × forward_speed の2次元ブレンド、攻撃4つ）。
//      長老の版は待機・移動・水中だけに縮めてあるが、ボーンマスは眠りから起きる流れがあるので縮めない。
//   ② 新技のステートは、焼いた技（Assets/EverheimMotions/Bonemass/<名前>.anim）をそのまま使う。
//      焼いた技はもう Hit を持っている（BossBake.Bake）。長老のように _events/<ステート名>.anim へ写すと、
//      焼いた技とステートが同じ名前（everheim_slow_claw_a など）なので、書き出しのバンドル名が衝突する。
//
// 使い方: メニュー  Everheim ▸ 開発用 ▸ 拡張コントローラを作る（ボーンマス）
// 出来るもの:
//   Assets/EverheimPlaceholders/Bonemass/*.anim   バニラと同じ名前の空クリップ（コントローラのバンドルに依存として入る）
//   Assets/EverheimMotions/bonemass_ext.controller

using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

public static class MakeBonemassController
{
    private const string PhFolder = "Assets/EverheimPlaceholders/Bonemass";
    private const string OutFolder = "Assets/EverheimMotions";
    private const string ClipFolder = "Assets/EverheimMotions/Bonemass";
    private const string CtrlName = "bonemass_ext";

    // 当たる何秒前に Stop を置くか。バニラのひっかきは右手 0.805→Hit 1.137（0.33秒前）・左手 0.868→1.126（0.26秒前）。
    // Stop（CharacterAnimEvent.Stop → Humanoid.OnStopMoving）はその攻撃の残りの移動・旋回の係数を 0 にする＝当たる直前から向きを変えない（[V-285]）
    private const float StopLead = 0.30f;

    // バニラのクリップ名（bonemass_animator の m_AnimationClips。Walk と Wake Up は同じクリップを複数のステートが使う）
    private static readonly string[] VanillaClips =
        { "Walk", "Idle", "Attack Left Hand", "Puke", "Throw_blob", "Attack Right Hand", "Wake Up" };
    private static readonly string[] LoopClips = { "Walk", "Idle" };

    // バニラのパラメータ（並びも同じ）
    private static readonly (string name, AnimatorControllerParameterType type)[] Params =
    {
        ("sideway_speed", AnimatorControllerParameterType.Float),
        ("forward_speed", AnimatorControllerParameterType.Float),
        ("turn_speed", AnimatorControllerParameterType.Float),
        ("footstep", AnimatorControllerParameterType.Float),
        ("random", AnimatorControllerParameterType.Float),
        ("idle", AnimatorControllerParameterType.Int),
        ("inWater", AnimatorControllerParameterType.Bool),
        ("dead", AnimatorControllerParameterType.Bool),
        ("jump", AnimatorControllerParameterType.Trigger),
        ("aoe", AnimatorControllerParameterType.Trigger),
        ("spawn", AnimatorControllerParameterType.Trigger),
        ("punch0", AnimatorControllerParameterType.Trigger),
        ("punch1", AnimatorControllerParameterType.Trigger),
        ("sleeping", AnimatorControllerParameterType.Bool),
    };

    // バニラの攻撃: (ステート名, クリップ, トリガー, 入る遷移の長さ, 戻る遷移の長さ)。戻りは exitTime 0.9
    private static readonly (string state, string clip, string trigger, float inDur, float outDur)[] Attacks =
    {
        ("punch_left", "Attack Left Hand", "punch0", 0.50f, 0.20f),
        ("aoe", "Puke", "aoe", 0.50f, 0.50f),
        ("spawn", "Throw_blob", "spawn", 0.50f, 0.50f),
        ("punch_right", "Attack Right Hand", "punch1", 0.25f, 0.20f),
    };

    [MenuItem("Everheim/開発用/拡張コントローラを作る（ボーンマス）")]
    public static void BuildBonemass()
    {
        // 🔴 新技はここに足す。(トリガー名＝ステート名, 焼いた技の名前, 当たる時刻[秒])。tools/motion.py の embed がこの行を直す
        var extra = new List<(string trigger, string clipAsset, float hitTime)>
        {
            ("everheim_slow_claw_a", "everheim_slow_claw_a", 1.45f),  // 遅いひっかき a（当たる 1.45秒・[V-276]）
            ("everheim_slow_claw_c", "everheim_slow_claw_c", 2.05f),  // 遅いひっかき c（一度止めてから振る・2.05秒・[V-276]）
            ("everheim_bonemass_roar", "everheim_bonemass_roar", 1.50f),  // 咆哮（当たる 1.05秒・第2段階の合図・[V-269] の5）
            ("everheim_bonemass_slam_a", "everheim_bonemass_slam_a", 1.25f),  // 両腕の叩きつけ（当たる 1.25秒・[V-269] の4）
            ("everheim_bonemass_slam_b", "everheim_bonemass_slam_b", 2.15f),  // 両腕の叩きつけの遅い版（頭の上で溜めて当たる 2.15秒・[V-269] の4）
        };

        // --- ① 空クリップ ---
        if (!AssetDatabase.IsValidFolder("Assets/EverheimPlaceholders"))
            AssetDatabase.CreateFolder("Assets", "EverheimPlaceholders");
        if (!AssetDatabase.IsValidFolder(PhFolder))
            AssetDatabase.CreateFolder("Assets/EverheimPlaceholders", "Bonemass");
        var ph = new Dictionary<string, AnimationClip>();
        foreach (string c in VanillaClips)
        {
            string path = $"{PhFolder}/{c}.anim";
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            if (clip == null)
            {
                clip = new AnimationClip();
                var st = AnimationUtility.GetAnimationClipSettings(clip);
                st.loopTime = System.Array.IndexOf(LoopClips, c) >= 0;
                AnimationUtility.SetAnimationClipSettings(clip, st);
                AssetDatabase.CreateAsset(clip, path);
            }
            ph[c] = clip;
            if (clip.name != c)
                Debug.LogWarning($"[Everheim] 名前がずれている: 期待「{c}」実際「{clip.name}」");
        }

        // --- ② コントローラ（バニラの形） ---
        string ctrlPath = $"{OutFolder}/{CtrlName}.controller";
        AssetDatabase.DeleteAsset(ctrlPath);
        var ctrl = AnimatorController.CreateAnimatorControllerAtPath(ctrlPath);
        foreach (var p in Params) ctrl.AddParameter(p.name, p.type);
        var sm = ctrl.layers[0].stateMachine;

        var check = sm.AddState("Check sleeping");
        check.motion = ph["Wake Up"];
        check.speed = 0.01f;
        sm.defaultState = check;

        var sleeping = sm.AddState("sleeping");
        sleeping.motion = ph["Wake Up"];
        sleeping.speed = 0.01f;

        var wakeup = sm.AddState("wakeup");
        wakeup.motion = ph["Wake Up"];

        // 歩き: x=turn_speed・y=forward_speed の2次元ブレンド（FreeformCartesian2D）。
        // y=6 の Walk は同じクリップを速く回す（バニラのノードの長さ 2.5 → 1.0 の比で 2.5倍とした）
        var move = sm.AddState("Movement");
        var tree = new BlendTree
        {
            name = "Movement",
            blendType = BlendTreeType.FreeformCartesian2D,
            blendParameter = "turn_speed",
            blendParameterY = "forward_speed",
            useAutomaticThresholds = false,
        };
        AssetDatabase.AddObjectToAsset(tree, ctrl);
        tree.AddChild(ph["Walk"], new Vector2(0f, 3f));
        tree.AddChild(ph["Idle"], new Vector2(0f, 0f));
        tree.AddChild(ph["Walk"], new Vector2(0f, 6f));
        var kids = tree.children;
        kids[2].timeScale = 2.5f;
        tree.children = kids;
        move.motion = tree;

        Trans(check, sleeping, "sleeping", AnimatorConditionMode.If, 0.25f);
        Trans(check, move, "sleeping", AnimatorConditionMode.IfNot, 0.25f);
        Trans(sleeping, wakeup, "sleeping", AnimatorConditionMode.IfNot, 0.25f);
        Back(wakeup, move, 0.95f, 0.50f);

        int made = 0;
        foreach (var a in Attacks)
        {
            var st = sm.AddState(a.state);
            st.tag = "attack";  // 🔴 攻撃の印。無いと Humanoid.InAttack() がいつも false になり、技の途中で持ち替えが通る・段階の合図がくり返される（2026-10-21）
            st.motion = ph[a.clip];
            var into = sm.AddAnyStateTransition(st);
            into.AddCondition(AnimatorConditionMode.If, 0f, a.trigger);
            into.duration = a.inDur;
            into.canTransitionToSelf = true;   // バニラのまま
            Back(st, move, 0.90f, a.outDur);
            made++;
        }

        // --- ③ 新技（焼いた技をそのまま使う） ---
        var missing = new List<string>();
        foreach (var e in extra)
        {
            string path = $"{ClipFolder}/{e.clipAsset}.anim";
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            if (clip == null) { missing.Add(path); continue; }
            EnsureHit(clip, e.hitTime);
            EnsureStop(clip, e.hitTime - StopLead);
            ctrl.AddParameter(e.trigger, AnimatorControllerParameterType.Trigger);
            var st = sm.AddState(e.trigger);
            st.tag = "attack";
            st.motion = clip;
            var into = sm.AddAnyStateTransition(st);
            into.AddCondition(AnimatorConditionMode.If, 0f, e.trigger);
            into.duration = 0.25f;
            // 🔴 自分自身への遷移を許すと、再生中に同じトリガーで頭出しし直して当たり判定が飛ぶ（長老と同じ）
            into.canTransitionToSelf = false;
            // 🔴 つなぎを 0.50秒 にしても、咆哮の戻りで左足が浮くのは 0.21 → 0.19m にしか減らなかった（[V-301追記]・2026-10-21）。0.20秒のまま
            Back(st, move, 0.90f, 0.20f);
            made++;
        }

        // --- ④ バニラのクリップを速さを変えて鳴らすステート（焼いた技は無い。中身は実機で Everheim の inherit が本物に差し替える） ---
        // (トリガー＝ステート名, バニラのクリップ, 速さ)。当たり（Hit）はバニラのクリップのイベントがそのまま鳴る（速さ 0.5 なら2倍の時刻）
        var slowed = new List<(string trigger, string clip, float speed)>
        {
            ("everheim_bonemass_puke_slow", "Puke", 1f / 2f),   // 🔴 速さは「1f / 2f」と書く（tools/motion.py の embed は「("everheim_…", "…", 数f),」の最後の行の後に新技を足すので、この表に入らないように）。 毒まき・第2段階（動き2倍の長さ・Hit 3.30 → 6.60秒・[V-269] の2）
        };
        foreach (var s in slowed)
        {
            ctrl.AddParameter(s.trigger, AnimatorControllerParameterType.Trigger);
            var st = sm.AddState(s.trigger);
            st.tag = "attack";
            st.motion = ph[s.clip];
            st.speed = s.speed;
            var into = sm.AddAnyStateTransition(st);
            into.AddCondition(AnimatorConditionMode.If, 0f, s.trigger);
            into.duration = 0.50f;
            into.canTransitionToSelf = false;
            Back(st, move, 0.90f, 0.50f);
            made++;
        }

        EditorUtility.SetDirty(ctrl);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log(
            $"=== Everheim: 拡張コントローラ「{CtrlName}」を作った ===\n" +
            $"  プレースホルダ {ph.Count} 本・攻撃のステート {made} 個（バニラ {Attacks.Length} + 新技 {extra.Count - missing.Count}）\n" +
            (missing.Count > 0 ? $"  🔴 見つからなかった焼いた技 {missing.Count} 件: {string.Join(", ", missing.ToArray())}\n" : "") +
            $"  出力: {ctrlPath}");
    }

    /// <summary>焼いた技の Hit が当たる時刻と違えば、Hit だけ置き換える（ほかのイベントは残す）。</summary>
    private static void EnsureHit(AnimationClip clip, float hitTime)
    {
        float t = Mathf.Clamp(hitTime, 0f, Mathf.Max(0.01f, clip.length - 0.01f));
        var evs = new List<AnimationEvent>();
        bool ok = false;
        foreach (var e in AnimationUtility.GetAnimationEvents(clip))
        {
            if (e.functionName != "Hit") { evs.Add(e); continue; }
            if (Mathf.Abs(e.time - t) < 1e-4f && !ok) { evs.Add(e); ok = true; }
        }
        if (ok && evs.Count == AnimationUtility.GetAnimationEvents(clip).Length) return;
        if (!ok) evs.Add(new AnimationEvent { functionName = "Hit", time = t });
        AnimationUtility.SetAnimationEvents(clip, evs.ToArray());
        EditorUtility.SetDirty(clip);
        Debug.Log($"[Everheim] {clip.name} の Hit を {t:0.00}秒 にそろえた");
    }

    /// <summary>焼いた技の Stop が stopTime と違えば、Stop だけ置き換える（ほかのイベントは残す）。</summary>
    private static void EnsureStop(AnimationClip clip, float stopTime)
    {
        float t = Mathf.Clamp(stopTime, 0f, Mathf.Max(0.01f, clip.length - 0.01f));
        var evs = new List<AnimationEvent>();
        bool ok = false;
        foreach (var e in AnimationUtility.GetAnimationEvents(clip))
        {
            if (e.functionName != "Stop") { evs.Add(e); continue; }
            if (Mathf.Abs(e.time - t) < 1e-4f && !ok) { evs.Add(e); ok = true; }
        }
        if (ok && evs.Count == AnimationUtility.GetAnimationEvents(clip).Length) return;
        if (!ok) evs.Add(new AnimationEvent { functionName = "Stop", time = t });
        AnimationUtility.SetAnimationEvents(clip, evs.ToArray());
        EditorUtility.SetDirty(clip);
        Debug.Log($"[Everheim] {clip.name} の Stop を {t:0.00}秒 にそろえた");
    }

    private static void Trans(AnimatorState from, AnimatorState to, string param, AnimatorConditionMode mode, float dur)
    {
        var t = from.AddTransition(to);
        t.AddCondition(mode, 0f, param);
        t.hasExitTime = false;
        t.duration = dur;
    }

    private static void Back(AnimatorState from, AnimatorState to, float exitTime, float dur)
    {
        var t = from.AddTransition(to);
        t.hasExitTime = true;
        t.exitTime = exitTime;
        t.duration = dur;
    }
}
