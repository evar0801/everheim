// MakeExtendedController.cs — Unity Editor 用。
// 🔴 **ボスの技を増やすための AnimatorController を作る。**
//
// 仕組み:
//   ランタイムに Animator へトリガーを足すことはできない。増やすには controller を丸ごと差し替えるしかない。
//   ところが差し替えるとバニラの動き（移動・待機・既存攻撃）が全部消える——というのが従来の理解だった。
//
//   🔴 だが `runtimeAnimatorController.animationClips` は**実行中のメモリ上にある本物**。
//      名前で拾って `AnimatorOverrideController` で流し込める。
//      ⇒ ここでは **バニラと同じ名前の「空クリップ」** を置いたステートマシンを作るだけでよい。
//         実機で Everheim（`.motion` の `inherit = true`）が中身を本物に差し替える。
//
//   ⇒ **ゲームアセットの抽出が要らない。配布物にも Iron Gate の著作物が入らない。**
//
// 使い方:
//   メニュー  Everheim ▸ 拡張コントローラを作る（長老）
//   または -executeMethod MakeExtendedController.BuildElder
//
// 出来るもの:
//   Assets/EverheimPlaceholders/*.anim   バニラと同じ名前の空クリップ（バンドルには controller の依存として入る）
//   Assets/EverheimMotions/gd_king_ext.controller

using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

public static class MakeExtendedController
{
    private const string PhFolder = "Assets/EverheimPlaceholders";
    private const string OutFolder = "Assets/EverheimMotions";

    // 🔴 長老（gd_king）のバニラのクリップ名。`49_BossProbe` の在庫そのまま。
    //    同名が複数あるもの（Swagger Walk / Standing Up）は1つにまとめてよい（中身は同じ枠）。
    private static readonly string[] ElderClips =
    {
        "Swagger Walk", "Unarmed Idle", "Treading Water", "Swimming",
        "Mutant Swiping 2", "Yelling Out", "StompRight", "StompLeft",
        "Standing 1H Magic Attack 01", "Standing 1H Magic Attack 03", "Standing Up",
    };

    // バニラのトリガー → そのとき鳴るクリップ（2026-09-13 実測・knowledge §12）
    private static readonly (string trigger, string clip)[] ElderAttacks =
    {
        ("stomp0", "StompRight"),
        ("stomp1", "StompLeft"),
        ("punch",  "Mutant Swiping 2"),
        ("scream", "Yelling Out"),
        ("shoot",  "Standing 1H Magic Attack 01"),
        ("spawn",  "Standing 1H Magic Attack 03"),
        ("jump",   "Standing Up"),
    };

    // 🔴 バニラのクリップを、速さを変えて別のトリガーで鳴らす（2026-11-10 作者「大量召喚するなら、もっとゆっくりとした動きにして」）。
    //    (トリガー, バニラのクリップ, 速さ)。大量召喚（Everheim_gd_king_rage）は根の召喚（spawn）と同じ動きを使っていたので、
    //    根の召喚（spawn）は変えずに、大量召喚だけをこの遅いステートへ向ける（BossFights.cs の ElderRageAnim）。
    private static readonly (string trigger, string clip, float speed)[] ElderSlowed =
    {
        ("everheim_spawn_slow", "Standing 1H Magic Attack 03", 0.60f),
    };

    // 🔴 区間ごとの再生の速さ（2026-11-10 作者の動画の指摘。「デカいんだから、所作は遅めを意識」）。
    //    トリガー → (クリップの長さ[秒]（0 ならクリップから読む）, 区間の始まり[秒] と その区間の速さ の並び)。
    //    1つの技を「同じクリップを続きから鳴らすステート」の鎖に分ける（遷移の offset で続きから入り、長さ 0 でつなぐ）。
    //    区間の境目は当たる時刻（Hit）から 0.05秒以上離す（境目でイベントが二度鳴る・飛ぶのを避ける）。
    private static readonly Dictionary<string, (float len, float[] at, float[] speed)> ElderPace =
        new Dictionary<string, (float len, float[] at, float[] speed)>
    {
        // 01 薙ぎ払い（バニラ Mutant Swiping 2・2.57秒・当たり 1.71秒）: 振り抜いた後（2.00秒〜）を 0.40倍にして、ゆっくり直立へ戻す
        { "punch", (2.57f, new[] { 0f, 2.00f }, new[] { 1f, 0.40f }) },
        // 07 叩きつけ（combo_smash・2.20秒・当たり 1.80秒）: 反り（0〜0.30秒）を 0.30倍で徐々に溜め、叩きつけた直後（1.86〜1.98秒）を 0.20倍で止め、
        //    戻り（1.98秒〜）を 0.40倍にして余韻を持たせる
        { "everheim_smash", (0f, new[] { 0f, 0.30f, 1.86f, 1.98f }, new[] { 0.30f, 1f, 0.20f, 0.40f }) },
        // 06 叩き（KayKit Melee_2H_Slam・2.83秒・当たり 1.20秒）: 起き上がり（2.00秒〜）を 0.50倍
        { "everheim_slam", (0f, new[] { 0f, 2.00f }, new[] { 1f, 0.50f }) },
    };

    // 🔴 上下の動きを姿勢の側へ入れる（grab_build.cs の末尾と同じ設定）。ゲームの長老は applyRootMotion=False なので、
    //    「根の動き」の側に入った上下は捨てられ、腰が下がらず足が浮く（2026-11-10 作者「叩きつけがなんか浮いてる。ちゃんと地面に足付けて」）
    private static readonly HashSet<string> BakeY = new HashSet<string> { "everheim_slam" };

    // 戻りのつなぎ（技の終わり → 待機）。前は exitTime 0.9・0.1秒で、技の終わりに「すっと直立に戻る」と言われた（2026-11-10）
    private const float BackExit = 0.92f;
    private const float BackDur = 0.40f;

    // Valheim が毎フレーム触る値。**無いと例外が出るので必ず持たせる。**
    private static readonly string[] Floats =
        { "forward_speed", "sideway_speed", "turn_speed", "footstep", "random" };
    private static readonly string[] Bools = { "inWater", "dead", "sleeping" };
    private static readonly string[] Ints = { "idle" };

    [MenuItem("Everheim/開発用/拡張コントローラを作る（長老）")]
    public static void BuildElder()
    {
        // 🔴 増やしたい新技はここに足す。トリガー名は `.motion` の `attack.anim` に書くもの。
        // (トリガー名, KayKit のクリップ名, 当たる時刻[秒])
        // 🔴 **発生の速さはクリップの長さではなく、この時刻で決まる。**
        //    緩急型（作者の決裁・2026-09-13）: 速い差し込み2つ ＋ 中量級1つ ＋ 大技1つ。
        var extra = new List<(string trigger, string clipAsset, float hitTime)>
        {
            ("everheim_kick", "everheim_kick_up", 0.35f),  // 速い蹴り上げ（1.00s のうち 0.25s で当たる）。[V-246] 言葉から組んだ蹴り上げ（kick_up を焼いたもの）へ置き換えた
            ("everheim_stab", "everheim_elder_stab", 0.70f),  // 速い突き
            ("everheim_slam",  "Melee_2H_Slam",       1.20f),  // 中量級の叩き
            ("everheim_smash", "everheim_combo_smash", 1.80f), // 大技（溜めがある）。[V-231] 言葉から組んだ叩きつけ（combo_smash を焼いたもの）へ置き換えた
            ("everheim_grab", "everheim_combo_grab", 0.85f),  // 🔴 掴み技（B案・密着）。連携セット1の締め
            ("everheim_airgrab", "everheim_air_grab",  0.60f),  // 空中用の掴み（握った後は横投げ。3.92s のうち 0.60s で当たる）。[V-253] air_grab を焼いたもの
        };
        Build("gd_king_ext", ElderClips, ElderAttacks, extra, ElderSlowed, ElderPace);
    }

    private static void Build(
        string name,
        string[] vanillaClips,
        (string trigger, string clip)[] attacks,
        List<(string trigger, string clipAsset, float hitTime)> extra,
        (string trigger, string clip, float speed)[] slowed,
        Dictionary<string, (float len, float[] at, float[] speed)> pace)
    {
        if (!AssetDatabase.IsValidFolder(PhFolder))
            AssetDatabase.CreateFolder("Assets", "EverheimPlaceholders");

        // --- ① バニラと同じ名前の空クリップを用意する ---
        var ph = new Dictionary<string, AnimationClip>();
        foreach (string c in vanillaClips)
        {
            string path = $"{PhFolder}/{c}.anim";
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            if (clip == null)
            {
                clip = new AnimationClip();
                // 🔴 ループしないと1回で止まる。移動・待機はループが要る。
                var st = AnimationUtility.GetAnimationClipSettings(clip);
                st.loopTime = true;
                AnimationUtility.SetAnimationClipSettings(clip, st);
                AssetDatabase.CreateAsset(clip, path);
            }
            ph[c] = clip;
            // 🔴 アセット名 = 実機で名前照合に使うキー。ファイル名と一致していること。
            if (clip.name != c)
                Debug.LogWarning($"[Everheim] 名前がずれている: 期待「{c}」実際「{clip.name}」");
        }

        // --- ② 拡張用の実クリップ（KayKit など）を名前で探す ---
        var real = new Dictionary<string, AnimationClip>();
        foreach (string guid in AssetDatabase.FindAssets("t:AnimationClip", new[] { OutFolder }))
        {
            string p = AssetDatabase.GUIDToAssetPath(guid);
            foreach (Object o in AssetDatabase.LoadAllAssetsAtPath(p))
            {
                var c = o as AnimationClip;
                if (c == null || c.name.StartsWith("__preview__")) continue;
                if (!real.ContainsKey(c.name)) real[c.name] = c;
            }
        }

        // --- ③ コントローラを組む ---
        string ctrlPath = $"{OutFolder}/{name}.controller";
        AssetDatabase.DeleteAsset(ctrlPath);
        var ctrl = AnimatorController.CreateAnimatorControllerAtPath(ctrlPath);

        foreach (string f in Floats) ctrl.AddParameter(f, AnimatorControllerParameterType.Float);
        foreach (string b in Bools) ctrl.AddParameter(b, AnimatorControllerParameterType.Bool);
        foreach (string i in Ints) ctrl.AddParameter(i, AnimatorControllerParameterType.Int);

        var sm = ctrl.layers[0].stateMachine;

        // 待機と移動（Valheim は forward_speed を毎フレーム書く）
        var idle = sm.AddState("Idle");
        idle.motion = ph["Unarmed Idle"];
        sm.defaultState = idle;

        var move = sm.AddState("Move");
        move.motion = ph["Swagger Walk"];

        var toMove = idle.AddTransition(move);
        toMove.AddCondition(AnimatorConditionMode.Greater, 0.1f, "forward_speed");
        toMove.duration = 0.2f;
        var toIdle = move.AddTransition(idle);
        toIdle.AddCondition(AnimatorConditionMode.Less, 0.1f, "forward_speed");
        toIdle.duration = 0.2f;

        // 水中
        var swim = sm.AddState("Swim");
        swim.motion = ph["Swimming"];
        var toSwim = sm.AddAnyStateTransition(swim);
        toSwim.AddCondition(AnimatorConditionMode.If, 0f, "inWater");
        toSwim.duration = 0.2f;
        var outSwim = swim.AddTransition(idle);
        outSwim.AddCondition(AnimatorConditionMode.IfNot, 0f, "inWater");
        outSwim.duration = 0.2f;

        int made = 0;

        // バニラの攻撃（クリップはプレースホルダ。実機で本物に差し替わる）
        foreach (var a in attacks)
        {
            if (!ph.ContainsKey(a.clip)) continue;
            made += AddAttackChain(ctrl, sm, idle, a.trigger, ph[a.clip], pace);
        }
        foreach (var sl in slowed)
        {
            if (!ph.ContainsKey(sl.clip)) continue;
            var one = new Dictionary<string, (float len, float[] at, float[] speed)>
                { { sl.trigger, (0f, new[] { 0f }, new[] { sl.speed }) } };
            made += AddAttackChain(ctrl, sm, idle, sl.trigger, ph[sl.clip], one);
        }

        // 🔴 新技（ここが「枠を増やす」の本体）
        var missing = new List<string>();
        foreach (var e in extra)
        {
            AnimationClip src;
            if (!real.TryGetValue(e.clipAsset, out src)) { missing.Add(e.clipAsset); continue; }
            // 🔴 FBX の中のクリップは読み取り専用なので、複製してからイベントを刺す。
            AnimationClip c = WithHitEvent(src, e.trigger, e.hitTime);
            made += AddAttackChain(ctrl, sm, idle, e.trigger, c, pace);
        }

        EditorUtility.SetDirty(ctrl);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log(
            $"=== Everheim: 拡張コントローラ「{name}」を作った ===\n" +
            $"  プレースホルダ {ph.Count} 本（実機でバニラのクリップに差し替わる）\n" +
            $"  ステート {made} 個（バニラ {attacks.Length} + 新技 {extra.Count - missing.Count}）\n" +
            $"  新トリガー: {string.Join(", ", extra.ConvertAll(x => x.trigger).ToArray())}\n" +
            (missing.Count > 0
                ? $"  🔴 見つからなかったクリップ {missing.Count} 件: {string.Join(", ", missing.ToArray())}\n"
                : "") +
            $"  出力: {ctrlPath}");
    }


    /// <summary>
    /// 🔴 **当たり判定のイベントを焼き込んだクリップを作る。**
    ///
    /// FBX の中のクリップ（KayKit など）はインポート結果なので**直接は編集できない**。
    /// 複製して `Assets/EverheimMotions/_events/` に保存し、そちらにイベントを刺す。
    ///
    /// 関数名は `Hit`。`CharacterAnimEvent` の public 無引数メソッドで、
    /// バニラでは `Hit` と `OnAttackTrigger` が混在するが**効果は同じ**（knowledge §12）。
    /// </summary>
    private static AnimationClip WithHitEvent(AnimationClip src, string name, float hitTime)
    {
        const string Folder = "Assets/EverheimMotions/_events";
        if (!AssetDatabase.IsValidFolder(Folder))
            AssetDatabase.CreateFolder(OutFolder, "_events");

        string path = $"{Folder}/{name}.anim";
        var clip = Object.Instantiate(src);
        clip.name = name;

        // 🔴 events は「足す」ではなく「まるごと置き換える」。AddEvent は二重に刺さる。
        float t = Mathf.Clamp(hitTime, 0f, Mathf.Max(0.01f, src.length - 0.01f));
        AnimationUtility.SetAnimationEvents(clip, new[]
        {
            new AnimationEvent { functionName = "Hit", time = t },
        });
        if (BakeY.Contains(name))
        {
            var cs = AnimationUtility.GetAnimationClipSettings(clip);
            cs.loopBlendPositionY = true; cs.keepOriginalPositionY = true; cs.heightFromFeet = false;
            AnimationUtility.SetAnimationClipSettings(clip, cs);
            Debug.Log($"[Everheim] {name}: 上下の動きを姿勢の側へ入れた（足が浮かないように）");
        }

        AssetDatabase.DeleteAsset(path);
        AssetDatabase.CreateAsset(clip, path);
        Debug.Log($"[Everheim] イベントを焼いた: {name} ← {src.name}（{src.length:0.00}s の {t:0.00}s で Hit）");
        return clip;
    }

    /// <summary>
    /// 攻撃のステートを作る。区間ごとの速さ（pace）があれば、同じクリップを続きから鳴らすステートの鎖にする。
    /// 1つ目のステートの名前はトリガーと同じ（合図・判定・掴みの向け直しはこの名前で見る）。2つ目以降は「トリガー__2」…。
    /// 全部に attack の印を付ける（無いと Humanoid.InAttack() が false のままで、技の途中で次の技が始まる・後隙が消える）。
    /// </summary>
    private static int AddAttackChain(
        AnimatorController ctrl, AnimatorStateMachine sm, AnimatorState idle,
        string trigger, AnimationClip clip, Dictionary<string, (float len, float[] at, float[] speed)> pace)
    {
        (float len, float[] at, float[] speed) p;
        if (pace == null || !pace.TryGetValue(trigger, out p))
        {
            AddAttackState(ctrl, sm, idle, trigger, clip, trigger);
            return 1;
        }
        float len = p.len > 0f ? p.len : clip.length;
        ctrl.AddParameter(trigger, AnimatorControllerParameterType.Trigger);
        AnimatorState prev = null;
        for (int i = 0; i < p.at.Length; i++)
        {
            var st = sm.AddState(i == 0 ? trigger : trigger + "__" + (i + 1));
            st.motion = clip;
            st.speed = p.speed[i];
            st.tag = "attack";
            if (i == 0)
            {
                var into = sm.AddAnyStateTransition(st);
                into.AddCondition(AnimatorConditionMode.If, 0f, trigger);
                into.duration = 0.1f;
                into.canTransitionToSelf = false;
            }
            else
            {
                float n = Mathf.Clamp01(p.at[i] / Mathf.Max(0.01f, len));
                var next = prev.AddTransition(st);
                next.hasExitTime = true;
                next.exitTime = n;
                next.hasFixedDuration = true;
                next.duration = 0f;
                next.offset = n;
            }
            prev = st;
        }
        var back = prev.AddTransition(idle);
        back.hasExitTime = true;
        back.exitTime = BackExit;
        back.duration = BackDur;
        Debug.Log($"[Everheim] {trigger}: 区間 {p.at.Length} 本（長さ {len:0.00}s・速さ {string.Join("/", System.Array.ConvertAll(p.speed, x => x.ToString("0.00")))}）");
        return p.at.Length;
    }

    /// <summary>Any State からトリガーで入り、終わったら Idle へ戻る攻撃ステートを作る。</summary>
    private static void AddAttackState(
        AnimatorController ctrl, AnimatorStateMachine sm, AnimatorState idle,
        string stateName, AnimationClip clip, string trigger)
    {
        ctrl.AddParameter(trigger, AnimatorControllerParameterType.Trigger);

        var st = sm.AddState(stateName);
        st.motion = clip;
        st.tag = "attack";   // 🔴 攻撃の印（大骨の MakeBonemassController.cs と同じ・2026-11-10 に長老へも付けた）

        var into = sm.AddAnyStateTransition(st);
        into.AddCondition(AnimatorConditionMode.If, 0f, trigger);
        into.duration = 0.1f;
        // 🔴 自分自身への遷移を許すと、再生中に同じトリガーで頭出しし直して当たり判定が飛ぶ。
        into.canTransitionToSelf = false;

        var back = st.AddTransition(idle);
        back.hasExitTime = true;
        back.exitTime = BackExit;
        back.duration = BackDur;
    }
}
