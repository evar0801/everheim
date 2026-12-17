// MakeTrollController.cs — Unity Editor 用。トロルの拡張コントローラを作る。
//
// 仕組みは MakeBonemassController.cs と同じ（バニラと同じ名前の空クリップを置き、実機で Everheim の `.motion`（inherit = true）が
// 中身を本物に差し替える）。ステートマシンはバニラの troll_animator の形をそのまま写す（2026-10-31 にバンドル c4210710 を UnityPy で読んだ。
// 写しは docs/research/boss_avatars/troll_animator.txt。ブレンドの子の速さ＝1 ÷ バニラのノードの長さ）。
// 3体（Troll・Troll_sleeping・Troll_Summoned）は同じ troll_animator を使うので、同じコントローラを3枚の `.motion` で配る。
//
// 使い方: メニュー  Everheim ▸ 開発用 ▸ 拡張コントローラを作る（トロル）

using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

public static class MakeTrollController
{
    private const string PhFolder = "Assets/EverheimPlaceholders/Troll";
    private const string OutFolder = "Assets/EverheimMotions";
    private const string ClipFolder = "Assets/EverheimMotions/Troll";
    private const string CtrlName = "troll_ext";

    // 当たる何秒前に Stop を置くか（向きを変えなくなる時刻）。バニラの殴りは 0.32秒前
    private const float StopLead = 0.30f;

    private static readonly string[] VanillaClips =
    {
        "Walk Angry", "Walk", "Idle_Breathing", "Idle_Smelling_Something", "Idle_oooh a piece of Candy", "SlaveSquat",
        "Turn L", "Turn R", "Treading Water", "Swimming", "Zombie Attack", "Mutant Jumping", "Zombie Attack2", "Throw",
        "Mace-Attack-R2", "Sword-Attack-R2", "stagger2", "Spawn Roar", "Sleeping", "Wakeup",
    };
    private static readonly string[] LoopClips =
    {
        "Walk Angry", "Walk", "Idle_Breathing", "Idle_Smelling_Something", "Idle_oooh a piece of Candy", "SlaveSquat",
        "Turn L", "Turn R", "Treading Water", "Swimming", "stagger2", "Sleeping",
    };

    // バニラのパラメータ（並びも同じ）
    private static readonly (string name, AnimatorControllerParameterType type)[] Params =
    {
        ("sideway_speed", AnimatorControllerParameterType.Float),
        ("forward_speed", AnimatorControllerParameterType.Float),
        ("turn_speed", AnimatorControllerParameterType.Float),
        ("idle", AnimatorControllerParameterType.Float),
        ("jump", AnimatorControllerParameterType.Trigger),
        ("inWater", AnimatorControllerParameterType.Bool),
        ("dead", AnimatorControllerParameterType.Bool),
        ("footstep", AnimatorControllerParameterType.Float),
        ("random", AnimatorControllerParameterType.Float),
        ("attack", AnimatorControllerParameterType.Trigger),
        ("punch", AnimatorControllerParameterType.Trigger),
        ("throw", AnimatorControllerParameterType.Trigger),
        ("swing_logv", AnimatorControllerParameterType.Trigger),
        ("swing_logh", AnimatorControllerParameterType.Trigger),
        ("stagger", AnimatorControllerParameterType.Trigger),
        ("wakeup", AnimatorControllerParameterType.Bool),
        ("sleeping", AnimatorControllerParameterType.Bool),
    };

    // バニラの攻撃: (ステート名, クリップ, トリガー, 速さ, 入る遷移, 戻りの exitTime, 戻る遷移)
    private static readonly (string state, string clip, string trigger, float speed, float inDur, float exit, float outDur)[] Attacks =
    {
        ("attack", "Zombie Attack", "attack", 0.7f, 0.35373497f, 0.8f, 0.8f),
        ("punch", "Zombie Attack2", "punch", 1f, 0.25f, 0.8828125f, 0.25f),
        ("throw", "Throw", "throw", 1f, 0.25f, 0.8828125f, 0.25f),
        ("swing log V", "Mace-Attack-R2", "swing_logv", 0.25f, 0.4f, 1f, 0.3f),
        ("swing log H", "Sword-Attack-R2", "swing_logh", 0.25f, 0.4f, 1f, 0.3f),
    };

    [MenuItem("Everheim/開発用/拡張コントローラを作る（トロル）")]
    public static void BuildTroll()
    {
        // 🔴 新技はここに足す。(トリガー名＝ステート名, 焼いた技の名前, 当たる時刻[秒])。tools/motion.py の embed がこの行を直す
        var extra = new List<(string trigger, string clipAsset, float hitTime)>
        {
            ("everheim_troll_kick", "everheim_troll_kick", 0.62f),  // 突き出し蹴り（KayKit Melee_Unarmed_Kick）
        };

        // --- ① 空クリップ ---
        if (!AssetDatabase.IsValidFolder("Assets/EverheimPlaceholders"))
            AssetDatabase.CreateFolder("Assets", "EverheimPlaceholders");
        if (!AssetDatabase.IsValidFolder(PhFolder))
            AssetDatabase.CreateFolder("Assets/EverheimPlaceholders", "Troll");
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

        var first = sm.AddState("Wakeup?");
        first.tag = "freeze";
        sm.defaultState = first;

        // 待機: idle の1次元ブレンド（閾値はバニラのまま）
        var idle = new BlendTree { name = "Idle", blendType = BlendTreeType.Simple1D, blendParameter = "idle", useAutomaticThresholds = false };
        AssetDatabase.AddObjectToAsset(idle, ctrl);
        idle.AddChild(ph["Idle_Breathing"], 0f);
        idle.AddChild(ph["Idle_Smelling_Something"], 2f);
        idle.AddChild(ph["Idle_Smelling_Something"], 3f);
        idle.AddChild(ph["Idle_oooh a piece of Candy"], 4f);
        idle.AddChild(ph["SlaveSquat"], 5f);
        SetScales(idle, 1.5f, 1.5f, 1f, 1.5f, 1f);

        // 歩き: x=turn_speed・y=forward_speed の2次元ブレンド（FreeformCartesian2D）
        var move = sm.AddState("Movement");
        move.tag = "idle";
        var tree = new BlendTree
        {
            name = "Movement",
            blendType = BlendTreeType.FreeformCartesian2D,
            blendParameter = "turn_speed",
            blendParameterY = "forward_speed",
            useAutomaticThresholds = false,
        };
        AssetDatabase.AddObjectToAsset(tree, ctrl);
        tree.AddChild(ph["Walk Angry"], new Vector2(0f, 6f));
        tree.AddChild(ph["Walk"], new Vector2(0f, 3f));
        tree.AddChild(idle, new Vector2(0f, 0f));
        tree.AddChild(ph["Turn L"], new Vector2(-0.5f, 0f));
        tree.AddChild(ph["Turn R"], new Vector2(0.5f, 0f));
        SetScales(tree, 0.6f, 1f, 1f, 2f, 2f);
        move.motion = tree;

        // 水中: バニラでは入る遷移の無いステート（形のまま残す）
        var water = sm.AddState("In Water");
        var swim = new BlendTree
        {
            name = "In Water",
            blendType = BlendTreeType.FreeformDirectional2D,
            blendParameter = "forward_speed",
            blendParameterY = "sideway_speed",
            useAutomaticThresholds = false,
        };
        AssetDatabase.AddObjectToAsset(swim, ctrl);
        swim.AddChild(ph["Treading Water"], new Vector2(0f, 0f));
        swim.AddChild(ph["Swimming"], new Vector2(0f, 1f));
        SetScales(swim, 1f, 1.5f);
        water.motion = swim;

        var jump = sm.AddState("jump");   // バニラでも入る遷移が無い
        jump.tag = "attack";
        jump.motion = ph["Mutant Jumping"];

        var stagger = sm.AddState("Stagger");
        stagger.tag = "stagger";
        stagger.motion = ph["stagger2"];
        stagger.speed = 0.6f;

        var summon = sm.AddState("Summon");
        summon.tag = "freeze";
        summon.motion = ph["Spawn Roar"];

        var sleeping = sm.AddState("Sleeping");
        sleeping.tag = "freeze";
        sleeping.motion = ph["Sleeping"];

        var wake = sm.AddState("Wakeup");
        wake.tag = "freeze";
        wake.motion = ph["Wakeup"];

        // 遷移（数字はバニラのまま）
        var t1 = Trans(first, move, "wakeup", AnimatorConditionMode.IfNot, 0.25f);
        t1.AddCondition(AnimatorConditionMode.IfNot, 0f, "sleeping");
        Trans(first, summon, "wakeup", AnimatorConditionMode.If, 0.25f);
        Trans(first, sleeping, "sleeping", AnimatorConditionMode.If, 0f);
        Trans(water, move, "inWater", AnimatorConditionMode.IfNot, 0.25f);
        Trans(sleeping, wake, "sleeping", AnimatorConditionMode.IfNot, 0.1f);
        Back(jump, move, 0.90625f, 0.25f);
        Back(stagger, move, 1.5f, 1f);
        Back(summon, move, 0.9f, 0.4f);
        Back(wake, move, 0.88f, 0.4f);

        var anyStagger = sm.AddAnyStateTransition(stagger);
        anyStagger.AddCondition(AnimatorConditionMode.If, 0f, "stagger");
        anyStagger.duration = 0.1f;
        anyStagger.canTransitionToSelf = true;

        int made = 0;
        foreach (var a in Attacks)
        {
            var st = sm.AddState(a.state);
            st.tag = "attack";
            st.motion = ph[a.clip];
            st.speed = a.speed;
            var into = sm.AddAnyStateTransition(st);
            into.AddCondition(AnimatorConditionMode.If, 0f, a.trigger);
            into.duration = a.inDur;
            into.canTransitionToSelf = true;   // バニラのまま
            Back(st, move, a.exit, a.outDur);
            made++;
        }

        // --- ③ 新技（クリップをそのまま使う） ---
        var missing = new List<string>();
        foreach (var e in extra)
        {
            string path = $"{ClipFolder}/{e.clipAsset}.anim";
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            if (clip == null) { missing.Add(path); continue; }
            EnsureEvent(clip, "Hit", e.hitTime);
            EnsureEvent(clip, "Stop", e.hitTime - StopLead);
            ctrl.AddParameter(e.trigger, AnimatorControllerParameterType.Trigger);
            var st = sm.AddState(e.trigger);
            st.tag = "attack";
            st.motion = clip;
            var into = sm.AddAnyStateTransition(st);
            into.AddCondition(AnimatorConditionMode.If, 0f, e.trigger);
            into.duration = 0.12f;   // 発生の速さのため短く（バニラの殴りは 0.25）
            // 🔴 自分自身への遷移を許すと、再生中に同じトリガーで頭出しし直して当たり判定が飛ぶ（長老と同じ）
            into.canTransitionToSelf = false;
            Back(st, move, 0.90f, 0.25f);
            made++;
        }

        EditorUtility.SetDirty(ctrl);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log(
            $"=== Everheim: 拡張コントローラ「{CtrlName}」を作った ===\n" +
            $"  プレースホルダ {ph.Count} 本・攻撃のステート {made} 個（バニラ {Attacks.Length} + 新技 {extra.Count - missing.Count}）\n" +
            (missing.Count > 0 ? $"  🔴 見つからなかった技 {missing.Count} 件: {string.Join(", ", missing.ToArray())}\n" : "") +
            $"  出力: {ctrlPath}");
    }

    private static void SetScales(BlendTree tree, params float[] scales)
    {
        var kids = tree.children;
        for (int i = 0; i < kids.Length && i < scales.Length; i++) kids[i].timeScale = scales[i];
        tree.children = kids;
    }

    /// <summary>name のイベントを time の1つにそろえる（ほかのイベントは残す）。</summary>
    private static void EnsureEvent(AnimationClip clip, string name, float time)
    {
        float t = Mathf.Clamp(time, 0f, Mathf.Max(0.01f, clip.length - 0.01f));
        var evs = new List<AnimationEvent>();
        foreach (var e in AnimationUtility.GetAnimationEvents(clip))
            if (e.functionName != name) evs.Add(e);
        evs.Add(new AnimationEvent { functionName = name, time = t });
        evs.Sort((a, b) => a.time.CompareTo(b.time));
        AnimationUtility.SetAnimationEvents(clip, evs.ToArray());
        EditorUtility.SetDirty(clip);
    }

    private static AnimatorStateTransition Trans(AnimatorState from, AnimatorState to, string param, AnimatorConditionMode mode, float dur)
    {
        var t = from.AddTransition(to);
        t.AddCondition(mode, 0f, param);
        t.hasExitTime = false;
        t.duration = dur;
        return t;
    }

    private static void Back(AnimatorState from, AnimatorState to, float exitTime, float dur)
    {
        var t = from.AddTransition(to);
        t.hasExitTime = true;
        t.exitTime = exitTime;
        t.duration = dur;
    }
}
