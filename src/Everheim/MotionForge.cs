using System;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// **モーションを自作できるかどうかの実験台**（2026-09-13・作者の「なら私たちで作ろう」）。
    ///
    /// 🔴 **これは挙動を1つも変えない。** 既定は無効で、有効にしても**ログを出すだけ**。
    ///
    /// 背景 — 一次ソースで分かっている制約:
    ///   Unity 公式 (AnimationClip.SetCurve):
    ///     「SetCurve は legacy クリップでしかランタイムで動かない。非 legacy ではエディタ専用」
    ///   Unity 公式 (AnimationClip.AddEvent):
    ///     「AddEvent で足したイベントはプレイモード終了／アプリ終了まで残る」 ← セッション中は使える
    ///   Valheim-Modding 公式 Wiki:
    ///     「ランタイムに Animator へ AnimationClip を追加するのは不可能」
    ///     「OverrideController は元のコントローラと同数のクリップを持つ必要がある」
    ///
    /// ⇒ **新しいトリガー／ステートは足せない。既存クリップの差し替えしかできない。**
    ///   そして差し替えるクリップを**どうやって作るか**が、この実験の主題。
    ///
    /// 確かめること（全部 headless で出る。クライアントは要らない）:
    ///   T1 クリップを new できるか
    ///   T2 🔴 legacy=true にすれば SetCurve が通るか（Unity 公式の但し書きの確認）
    ///   T3 🔴 legacy=false に戻してもカーブが残るか（これが通れば自作の道が開く）
    ///   T4 AddEvent が効くか（＝当たり判定を自分で刺せるか）
    ///   T5 🔴 SampleAnimation で既存モーションを読めるか
    ///      （読めればボスの既存の動きを素材に合成できる＝手付け無しで量産できる）
    ///   T6 AnimatorOverrideController で差し替えたものが読み戻せるか
    ///   T7 骨組み（isHuman / avatar / ボーン数とパス）
    ///
    /// 🔴 T3 と T5 が両方通れば「コードだけでモーションを作れる」。
    ///   片方でも落ちれば Unity Editor が要る＝作者の手作業になる。**そこが分岐点。**
    /// </summary>
    internal static class MotionForgeConfig
    {
        public const string Section = "52_MotionForge";

        public static ConfigEntry<bool> SelfTest;
        public static ConfigEntry<string> Target;
        public static ConfigEntry<int> BoneLimit;

        public static void Bind(ConfigFile config)
        {
            SelfTest = config.Bind(
                Section, "SelfTest", false,
                "🔴 **検証専用。挙動は1つも変えない。**\n" +
                "モーションを自作できるかどうかの実験をして、結果をログに出す。\n" +
                "true にすると起動が数秒伸びる。実運用では false のまま。");

            Target = config.Bind(
                Section, "Target", "gd_king",
                "実験台にするクリーチャーの prefab 名（完全一致）。");

            BoneLimit = config.Bind(
                Section, "BoneLimit", 40,
                new ConfigDescription(
                    "ボーンのパスを何本までログに出すか。0 で出さない。",
                    new AcceptableValueRange<int>(0, 400)));
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_MotionForge
    {
        private static void Postfix(ZNetScene __instance)
        {
            if (MotionForgeConfig.SelfTest == null || !MotionForgeConfig.SelfTest.Value)
                return;
            if (__instance == null || __instance.m_prefabs == null)
                return;

            string want = MotionForgeConfig.Target.Value;
            GameObject target = null;
            for (int i = 0; i < __instance.m_prefabs.Count; i++)
            {
                GameObject go = __instance.m_prefabs[i];
                if (go != null && go.name == want) { target = go; break; }
            }

            if (target == null)
            {
                Plugin.Log.LogWarning($"[Everheim/forge] 実験台 {want} が見つからない。");
                return;
            }

            Plugin.Log.LogInfo("[Everheim/forge] ======== モーション自作の可否テスト ========");
            Plugin.Log.LogInfo($"[Everheim/forge] 実験台: {target.name}");

            GameObject shelf = null;
            GameObject inst = null;
            bool prev = ZNetView.m_forceDisableInit;

            try
            {
                // ---- 一時的に実体化する（ZDO を作らせない）----
                shelf = new GameObject("EverheimForgeShelf");
                shelf.SetActive(false);
                ZNetView.m_forceDisableInit = true;
                inst = UnityEngine.Object.Instantiate(target, shelf.transform);

                Animator anim = inst.GetComponentInChildren<Animator>(true);
                if (anim == null)
                {
                    Plugin.Log.LogWarning("[Everheim/forge] Animator が無い。中止。");
                    return;
                }

                // 🔴 敵対レビュー（[V-080追記] 指摘5）: 非アクティブのままだと Animator が未初期化
                //    （layers=0）で、T2〜T6 は「例外が出ない」ことしか測れていなかった。
                //    ⇒ アクティブにして Rebind し、初期化されたことを確かめてから測る。
                shelf.SetActive(true);
                anim.Rebind();
                anim.Update(0f);
                Plugin.Log.LogInfo(
                    $"[Everheim/forge] Animator 初期化: isInitialized={anim.isInitialized} layers={anim.layerCount}");

                // ---- T7 骨組み ----
                Report7(anim);

                // ---- T1 クリップを作る ----
                AnimationClip clip = new AnimationClip();
                clip.name = "Everheim_TestClip";
                clip.frameRate = 30f;
                Ok("T1", "AnimationClip を new できた", clip != null);

                // ---- 骨を1本選ぶ（カーブの当て先）----
                // 🔴 敵対レビュー（指摘2）: 前回は `r_thumb3_end`（末端ダミー）を測っていた。
                //    Humanoid なら avatar にマップされた骨を使う。
                Transform bone = null;
                if (anim.isHuman)
                {
                    bone = anim.GetBoneTransform(HumanBodyBones.RightUpperArm);
                    if (bone == null) bone = anim.GetBoneTransform(HumanBodyBones.Spine);
                    Plugin.Log.LogInfo(
                        $"[Everheim/forge]   Humanoid のマップ済み骨を使う: {(bone != null ? bone.name : "(取れない)")}");
                }
                if (bone == null) bone = PickBone(anim.transform);
                string bonePath = bone != null ? PathOf(anim.transform, bone) : null;
                if (bonePath == null)
                {
                    Plugin.Log.LogWarning("[Everheim/forge] カーブを当てる骨が取れない。中止。");
                    return;
                }
                Plugin.Log.LogInfo($"[Everheim/forge]   カーブの当て先: 「{bonePath}」");

                // ---- T2 legacy=true で SetCurve ----
                bool t2 = false;
                try
                {
                    clip.legacy = true;
                    clip.SetCurve(bonePath, typeof(Transform), "localRotation.x",
                        AnimationCurve.Linear(0f, 0f, 1f, 0.5f));
                    clip.SetCurve(bonePath, typeof(Transform), "localRotation.w",
                        AnimationCurve.Linear(0f, 1f, 1f, 0.87f));
                    t2 = clip.length > 0.01f;
                    Plugin.Log.LogInfo($"[Everheim/forge]   legacy=true でのクリップ長 = {clip.length:0.000}s");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"[Everheim/forge]   T2 で例外: {e.GetType().Name}: {e.Message}");
                }
                Ok("T2", "🔴 legacy=true なら SetCurve が通る（Unity 公式の但し書き）", t2);

                // ---- T3 legacy=false に戻してカーブが残るか ----
                bool t3 = false;
                try
                {
                    clip.legacy = false;
                    clip.EnsureQuaternionContinuity();
                    t3 = clip.length > 0.01f;
                    Plugin.Log.LogInfo($"[Everheim/forge]   legacy=false に戻した後のクリップ長 = {clip.length:0.000}s");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"[Everheim/forge]   T3 で例外: {e.GetType().Name}: {e.Message}");
                }
                Ok("T3", "🔴🔴 legacy=false に戻してもカーブが残る（自作できるかの分岐点）", t3);

                // ---- T4 AddEvent ----
                bool t4 = false;
                try
                {
                    AnimationEvent ev = new AnimationEvent();
                    ev.functionName = "OnAttackTrigger";
                    ev.time = 0.5f;
                    clip.AddEvent(ev);
                    AnimationEvent[] back = clip.events;
                    t4 = back != null && back.Length == 1 && back[0].functionName == "OnAttackTrigger";
                    Plugin.Log.LogInfo($"[Everheim/forge]   読み戻したイベント数 = {(back == null ? -1 : back.Length)}");
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"[Everheim/forge]   T4 で例外: {e.GetType().Name}: {e.Message}");
                }
                Ok("T4", "AddEvent で当たり判定を自分で刺せる", t4);

                // ---- T5 既存モーションを SampleAnimation で読めるか ----
                bool t5 = false;
                try
                {
                    RuntimeAnimatorController rac = anim.runtimeAnimatorController;
                    AnimationClip src = null;
                    if (rac != null && rac.animationClips != null)
                    {
                        AnimationClip[] cs = rac.animationClips;
                        for (int i = 0; i < cs.Length; i++)
                            if (cs[i] != null && cs[i].events != null && cs[i].events.Length > 0)
                            { src = cs[i]; break; }
                    }

                    if (src == null)
                    {
                        Plugin.Log.LogInfo("[Everheim/forge]   T5: 元にするクリップが取れない");
                    }
                    else
                    {
                        // 🔴 前回 0.00 度だった原因の候補を3つとも潰す:
                        //   ① Animator が子オブジェクトにあるのに inst（親）へ渡していた＝パスが解決しない
                        //   ② GameObject が非アクティブだと Unity がサンプルしない
                        //   ③ Humanoid は avatar 経由のリターゲットなので素の骨を読んでも動かないことがある
                        GameObject animGo = anim.gameObject;
                        t5 = TrySample(src, animGo, bone, "初期化済み / マップ済み骨");
                        if (!t5 && animGo != inst)
                            t5 = TrySample(src, inst, bone, "初期化済み / 親オブジェクトへ");
                    }
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"[Everheim/forge]   T5 で例外: {e.GetType().Name}: {e.Message}");
                }
                Ok("T5", "🔴🔴 SampleAnimation で既存の動きを読める（素材にして合成できる）", t5);

                // ---- T6 AnimatorOverrideController ----
                bool t6 = false;
                try
                {
                    RuntimeAnimatorController rac = anim.runtimeAnimatorController;
                    if (rac == null)
                    {
                        Plugin.Log.LogInfo("[Everheim/forge]   T6: コントローラが null");
                    }
                    else
                    {
                        AnimatorOverrideController aoc = new AnimatorOverrideController(rac);
                        var list = new List<KeyValuePair<AnimationClip, AnimationClip>>();
                        aoc.GetOverrides(list);
                        Plugin.Log.LogInfo($"[Everheim/forge]   T6: 差し替え可能なスロット {list.Count} 個");

                        // イベントを持たない＝攻撃に使われていないクリップを狙う
                        int slot = -1;
                        for (int i = 0; i < list.Count; i++)
                        {
                            AnimationClip k = list[i].Key;
                            if (k != null && (k.events == null || k.events.Length == 0)) { slot = i; break; }
                        }

                        if (slot < 0)
                        {
                            Plugin.Log.LogInfo("[Everheim/forge]   T6: 差し替えて安全なスロットが無い");
                        }
                        else
                        {
                            string slotName = list[slot].Key.name;
                            list[slot] = new KeyValuePair<AnimationClip, AnimationClip>(list[slot].Key, clip);
                            aoc.ApplyOverrides(list);

                            // 🔴 敵対レビュー（指摘12）: 作っただけでは証明にならない。**実際に代入して**読み戻す。
                            anim.runtimeAnimatorController = aoc;
                            AnimationClip[] after = anim.runtimeAnimatorController.animationClips;
                            for (int i = 0; i < after.Length; i++)
                                if (after[i] != null && after[i].name == clip.name) { t6 = true; break; }
                            Plugin.Log.LogInfo(
                                $"[Everheim/forge]   T6: 代入後の isInitialized={anim.isInitialized} layers={anim.layerCount}");

                            Plugin.Log.LogInfo(
                                $"[Everheim/forge]   T6: 「{slotName}」を「{clip.name}」へ差し替え → " +
                                $"読み戻し {(t6 ? "成功" : "失敗")}");
                        }
                    }
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"[Everheim/forge]   T6 で例外: {e.GetType().Name}: {e.Message}");
                }
                Ok("T6", "AnimatorOverrideController で差し替えられる", t6);

                // ---- 総括 ----
                Plugin.Log.LogInfo("[Everheim/forge] ---- 結論 ----");
                if (t3 && t5)
                    Plugin.Log.LogInfo("[Everheim/forge] 🔴 コードだけでモーションを作れる。Unity Editor は要らない。");
                else if (t5)
                    Plugin.Log.LogInfo("[Everheim/forge] 🔴 既存の動きは読めるが、新しいカーブを書けない。Editor が要る。");
                else if (t3)
                    Plugin.Log.LogInfo("[Everheim/forge] 🔴 カーブは書けるが、既存の動きを読めない。全部ゼロから手付けになる。");
                else
                    Plugin.Log.LogInfo("[Everheim/forge] 🔴 どちらも通らない。Unity Editor + AssetBundle の道しか無い。");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim/forge] 実験が落ちた: {e}");
            }
            finally
            {
                ZNetView.m_forceDisableInit = prev;
                if (inst != null) UnityEngine.Object.DestroyImmediate(inst);
                if (shelf != null) UnityEngine.Object.DestroyImmediate(shelf);
            }
        }

        /// <summary>クリップを2つの時刻で採取して、骨が動いたかどうかを見る。</summary>
        private static bool TrySample(AnimationClip src, GameObject go, Transform bone, string how)
        {
            try
            {
                src.SampleAnimation(go, src.length * 0.5f);
                Quaternion mid = bone.localRotation;
                src.SampleAnimation(go, 0f);
                Quaternion start = bone.localRotation;
                float d = Quaternion.Angle(mid, start);
                Plugin.Log.LogInfo(
                    $"[Everheim/forge]   T5［{how}］「{src.name}」({src.length:0.00}s) → 骨の角度差 {d:0.00}度");
                return d > 0.5f;
            }
            catch (Exception e)
            {
                Plugin.Log.LogInfo($"[Everheim/forge]   T5［{how}］例外: {e.GetType().Name}: {e.Message}");
                return false;
            }
        }

        private static void Ok(string id, string what, bool ok)
        {
            Plugin.Log.LogInfo($"[Everheim/forge] {(ok ? "OK  " : "NG  ")}{id}: {what}");
        }

        /// <summary>骨組みの素性を出す。</summary>
        private static void Report7(Animator anim)
        {
            string av = anim.avatar != null ? anim.avatar.name : "(null)";
            Plugin.Log.LogInfo(
                $"[Everheim/forge] T7: isHuman={anim.isHuman} avatar=「{av}」 " +
                $"applyRootMotion={anim.applyRootMotion} layers={anim.layerCount}");

            if (anim.isHuman)
                Plugin.Log.LogInfo(
                    "[Everheim/forge]   🔴 Humanoid なので、カーブは筋肉値で書く必要がある（骨の回転では当たらない）。");

            int limit = MotionForgeConfig.BoneLimit.Value;
            if (limit <= 0) return;

            var all = new List<string>();
            Collect(anim.transform, anim.transform, all, limit);
            Plugin.Log.LogInfo($"[Everheim/forge]   ボーン {all.Count} 本（上限 {limit}）:");

            var sb = new StringBuilder();
            for (int i = 0; i < all.Count; i++)
            {
                if (sb.Length > 0) sb.Append(" | ");
                sb.Append(all[i]);
                if (sb.Length > 280) { Plugin.Log.LogInfo($"[Everheim/forge]     {sb}"); sb.Length = 0; }
            }
            if (sb.Length > 0) Plugin.Log.LogInfo($"[Everheim/forge]     {sb}");
        }

        private static void Collect(Transform root, Transform t, List<string> into, int limit)
        {
            if (into.Count >= limit) return;
            for (int i = 0; i < t.childCount; i++)
            {
                Transform c = t.GetChild(i);
                if (into.Count >= limit) return;
                into.Add(PathOf(root, c));
                Collect(root, c, into, limit);
            }
        }

        /// <summary>いちばん深いところにある骨を1本選ぶ（先端ほどカーブの効きが見やすい）。</summary>
        private static Transform PickBone(Transform root)
        {
            Transform best = null;
            int bestDepth = -1;
            var stack = new Stack<KeyValuePair<Transform, int>>();
            for (int i = 0; i < root.childCount; i++)
                stack.Push(new KeyValuePair<Transform, int>(root.GetChild(i), 1));

            int guard = 0;
            while (stack.Count > 0 && guard++ < 4000)
            {
                var kv = stack.Pop();
                if (kv.Value > bestDepth) { bestDepth = kv.Value; best = kv.Key; }
                for (int i = 0; i < kv.Key.childCount; i++)
                    stack.Push(new KeyValuePair<Transform, int>(kv.Key.GetChild(i), kv.Value + 1));
            }
            return best;
        }

        private static string PathOf(Transform root, Transform t)
        {
            var parts = new List<string>();
            Transform cur = t;
            while (cur != null && cur != root)
            {
                parts.Add(cur.name);
                cur = cur.parent;
            }
            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }
    }
}
