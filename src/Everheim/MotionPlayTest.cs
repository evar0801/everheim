using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// **Animator に実際に再生させて、骨が動くかを測る**（ターン2・[V-082] / 対照実験を追加・[V-084]）。
    ///
    /// `52_MotionForge` の T5（SampleAnimation）は Animator を通さない。
    /// Humanoid リグで generic/humanoid のクリップがどう扱われるかは、**Animator に再生させないと分からない**。
    ///
    /// 🔴 挙動は変えない。既定は無効（PlayTrigger も ProbeTriggers も空）。
    /// </summary>
    internal static class MotionPlayTestConfig
    {
        public static ConfigEntry<string> PlayTrigger;
        public static ConfigEntry<int> Frames;
        public static ConfigEntry<int> WarmupFrames;
        public static ConfigEntry<bool> Wake;
        public static ConfigEntry<string> PlayBaseline;
        public static ConfigEntry<string> ProbeCreature;
        public static ConfigEntry<string> ProbeTriggers;

        public static void Bind(ConfigFile config)
        {
            PlayTrigger = config.Bind(
                MotionForgeConfig.Section, "PlayTrigger", "",
                "🔴 検証専用。差し替え後の prefab で、このトリガーを引いて骨が動くかを測る（空なら何もしない）。\n" +
                "例: scream（replace モードで Yelling Out を差し替えたとき）／ everheim_test（controller モード）");

            PlayBaseline = config.Bind(
                MotionForgeConfig.Section, "PlayBaseline", "stomp0",
                "比較対照として引くバニラのトリガー（空で無し）。差し替え側が 0 度でもこちらが動けば環境の問題ではない。");

            ProbeCreature = config.Bind(
                MotionForgeConfig.Section, "ProbeCreature", "gd_king",
                "🔴 下の ProbeTriggers で生物名を省いた区画の相手。");

            ProbeTriggers = config.Bind(
                MotionForgeConfig.Section, "ProbeTriggers", "",
                "🔴 「空きトリガー」が本物かを確かめる（空なら何もしない）。\n" +
                "書式: GoblinKing:punch,throw; SeekerQueen:attack_slash4\n" +
                "Animator のパラメータに居ても、それを消費する遷移が無ければ何も起きない。\n" +
                "tools/motion_slots.py はパラメータと攻撃の差分を取るだけなので、ここで実際に引いて測る。");

            Frames = config.Bind(
                MotionForgeConfig.Section, "PlayFrames", 40,
                new ConfigDescription("何フレーム進めるか（1フレーム = 1/30 秒）。", new AcceptableValueRange<int>(5, 300)));

            WarmupFrames = config.Bind(
                MotionForgeConfig.Section, "PlayWarmupFrames", 0,
                new ConfigDescription(
                    "測る前に、何も引かずに進めるフレーム数（1フレーム = 1/30 秒）。\n" +
                    "🔴 ボーンマスは最初のステートが「眠り確認」（起き上がりの最初の姿勢＝地面に伏せた形）なので、" +
                    "0 のままだと伏せた姿勢からの遷移が測定に混ざる。30 で立ち姿に落ち着く。",
                    new AcceptableValueRange<int>(0, 300)));

            Wake = config.Bind(
                MotionForgeConfig.Section, "PlayWake", false,
                "🔴 検証専用。ProbeTriggers の相手が sleeping（Bool）を持つとき、眠らせてから起こして、" +
                "ステートが 眠り → 起き上がり → 歩き と進むかを測る（MonsterAI と同じく sleeping を立てて外すだけ）。");
        }
    }

    internal static class MotionPlayTest
    {
        /// <summary>1回ぶんの測定結果。</summary>
        private struct Take
        {
            public float Max;      // 全骨を通した回転差の最大値（度）
            public string Bone;    // それが出た骨
            public int Frame;      // 何フレーム目か
            public string Clip;    // そのとき再生していたクリップ

            // --- 腰の高さ（人型のときだけ。高さは Animator の根から測った値・m）---
            public bool HasHips;      // 腰の骨が取れたか
            public string HipsBone;   // 腰の骨の名前
            public float HipsFirst;   // 引く前の高さ
            public float HipsMin;     // いちばん低い値
            public int HipsMinFrame;  // そのコマ（1 始まり。1コマ = 1/30 秒）
            public float HeadFirst, HeadMin;       // 頭（いちばん低い値）
            public int HeadMinFrame;
            public float FootRFirst, FootRMax;     // 右足（いちばん高い値）
            public int FootRMaxFrame;
            public float FootLFirst, FootLMax;     // 左足（いちばん高い値）
            public int FootLMaxFrame;
            public float RootAtMin;     // Animator の根そのものが最初から上下した量
            public float RootMotionY;   // Animator が「根の動き」として渡した上下の合計（同じコマまで）
            public string Series;       // 各コマの腰の高さ

            // --- 腰がいちばん低いコマでの上体（[V-244追記4]。人形との頭の差の原因を絞るための出力）---
            public string DeepHeights;  // そのコマの腰と頭の高さ
            public string DeepPose;     // 腰・背骨3本・頭の localRotation
            public string DeepLayers;   // 層ごとに再生中のクリップ
            public string DeepMuscles;  // Avatar 越しに読み戻した筋肉の値
            public string HipsDirFirst; // 引く前の、腰の骨とその親の向き（[V-244追記5]）
            public string HipsDirDeep;  // 腰がいちばん低いコマでの同じ値
        }

        /// <summary>
        /// prefab を一時的に実体化して、trigger を引いたときに骨が動くかを測る。
        ///
        /// 🔴 **対照（トリガーを引かない場合）と必ず比べる。**
        ///    2026-09-13 の実測で、ヤグルスの 4 トリガー全部が同じ 10.52度・同じクリップ「Awaken」を
        ///    返した。引かなくても起床モーションが勝手に流れていただけで、**全部が偽陽性**だった。
        ///
        /// 🔴 骨は決め打ちしない。isHuman=False の生き物（女王・エイクスュル・フェーダー）では
        ///    GetBoneTransform が "Avatar is not of type humanoid" で落ちる。全骨を走査する。
        /// </summary>
        public static void Run(GameObject prefab, string trigger)
        {
            if (prefab == null || string.IsNullOrEmpty(trigger)) return;

            GameObject shelf = null, inst = null;
            bool prev = ZNetView.m_forceDisableInit;
            try
            {
                shelf = new GameObject("EverheimPlayTestShelf");
                shelf.SetActive(false);
                ZNetView.m_forceDisableInit = true;
                inst = UnityEngine.Object.Instantiate(prefab, shelf.transform);
                shelf.SetActive(true);

                Animator anim = inst.GetComponentInChildren<Animator>(true);
                if (anim == null) { Plugin.Log.LogWarning("[Everheim/play] Animator が無い。"); return; }

                // 🔴 headless では描画されないので、culling が CullUpdateTransforms だと transform を書かない。
                anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                anim.Rebind();
                anim.Update(0f);
                Warmup(anim);

                RuntimeAnimatorController rac = anim.runtimeAnimatorController;
                bool hasTrigger = false;
                for (int i = 0; i < anim.parameters.Length; i++)
                    if (anim.parameters[i].name == trigger
                        && anim.parameters[i].type == AnimatorControllerParameterType.Trigger)
                    { hasTrigger = true; break; }

                Plugin.Log.LogInfo(
                    $"[Everheim/play] {prefab.name} ／ 「{trigger}」: " +
                    $"controller=「{(rac != null ? rac.name : "(null)")}」 isHuman={anim.isHuman} " +
                    $"トリガーは Animator に{(hasTrigger ? "ある" : "🔴 無い")}");

                Transform[] bones = CollectBones(anim);
                if (bones.Length == 0) { Plugin.Log.LogWarning("[Everheim/play] 測る骨が無い。"); return; }

                int frames = MotionPlayTestConfig.Frames.Value;

                // ① 対照: 何も引かずに同じだけ回す
                Take idle = Measure(anim, bones, frames, null);
                // ② 本番: 巻き戻してからトリガーを引く
                anim.Rebind();
                anim.Update(0f);
                Warmup(anim);
                Take fired = Measure(anim, bones, frames, trigger);

                float diff = fired.Max - idle.Max;
                Plugin.Log.LogInfo(
                    $"[Everheim/play]   引かない: {idle.Max:0.00}度（骨 {idle.Bone} / クリップ「{idle.Clip}」）  " +
                    $"引いた: {fired.Max:0.00}度（骨 {fired.Bone} / クリップ「{fired.Clip}」）  差 {diff:+0.00;-0.00}度");

                // 🔴 本物の印は、クリップが切り替わったときだけ出す（[V-244追記3] 作者の答え）。
                //    骨の動きが増えただけ（別の層の揺れ・待機の続き）では、その技が再生されたとは言えない。
                bool clipChanged = fired.Clip != idle.Clip && fired.Clip.Length > 0;
                if (clipChanged)
                    Plugin.Log.LogInfo(
                        $"[Everheim/play] ✅ 「{trigger}」は本物。クリップが「{idle.Clip}」→「{fired.Clip}」へ変わった。");
                else if (diff > 1f)
                    Plugin.Log.LogInfo(
                        $"[Everheim/play] ❌ 「{trigger}」は**空振り**。骨の動きは増えたが、クリップが切り替わっていない" +
                        $"（引いても「{fired.Clip}」のまま）。");
                else
                    Plugin.Log.LogInfo(
                        $"[Everheim/play] ❌ 「{trigger}」は**空振り**。引いても引かなくても同じ。" +
                        "パラメータは居るが、それを消費する遷移が無い（トリガーは立ちっぱなしで残る）。");

                // ③ 腰の高さ（[V-243]）。上の判定は骨の回転しか見ないので、
                //    「しゃがむ技で腰が下がったか」「足が浮いていないか」はここで出す。判定（✅／❌）には使わない。
                if (idle.HasHips && fired.HasHips)
                {
                    Plugin.Log.LogInfo(
                        $"[Everheim/play]   腰の高さ（Animator の根から・m。骨 {fired.HipsBone}）: " +
                        $"引かない 最初 {idle.HipsFirst:0.00} → いちばん低い {idle.HipsMin:0.00}（コマ {idle.HipsMinFrame}＝{idle.HipsMinFrame / 30f:0.00}秒）  " +
                        $"引いた 最初 {fired.HipsFirst:0.00} → いちばん低い {fired.HipsMin:0.00}（コマ {fired.HipsMinFrame}＝{fired.HipsMinFrame / 30f:0.00}秒）");
                    Plugin.Log.LogInfo(
                        "[Everheim/play]   頭のいちばん低い値／右足・左足のいちばん高い値（最初→その値。括弧はコマ）: " +
                        $"引かない {idle.HeadFirst:0.00}→{idle.HeadMin:0.00}（{idle.HeadMinFrame}）／{idle.FootRFirst:0.00}→{idle.FootRMax:0.00}（{idle.FootRMaxFrame}）／{idle.FootLFirst:0.00}→{idle.FootLMax:0.00}（{idle.FootLMaxFrame}）  " +
                        $"引いた {fired.HeadFirst:0.00}→{fired.HeadMin:0.00}（{fired.HeadMinFrame}）／{fired.FootRFirst:0.00}→{fired.FootRMax:0.00}（{fired.FootRMaxFrame}）／{fired.FootLFirst:0.00}→{fired.FootLMax:0.00}（{fired.FootLMaxFrame}）");
                    Plugin.Log.LogInfo(
                        "[Everheim/play]   引いたとき、Animator の根そのものの上下 " +
                        $"{fired.RootAtMin:+0.00;-0.00}m ／ 「根の動き」として渡された上下の合計 {fired.RootMotionY:+0.00;-0.00}m" +
                        $"（applyRootMotion={anim.applyRootMotion} hasRootMotion={anim.hasRootMotion} 縮尺 {anim.transform.lossyScale.y:0.00} 測ったコマ数 {frames}）");
                    Plugin.Log.LogInfo($"[Everheim/play]   引いたときの腰の高さ（1コマ＝1/30秒）: {fired.Series}");

                    // ④ 腰がいちばん低いコマの上体（[V-244追記4]）。人形との頭の差の原因を絞るための出力。判定には使わない。
                    Plugin.Log.LogInfo(
                        $"[Everheim/play]   いちばん深いコマ（{fired.HipsMinFrame}）の上体: 体格の倍率 {anim.humanScale:0.0000} ／" +
                        $"そのコマの高さ {fired.DeepHeights} ／層ごとの再生 {fired.DeepLayers}");
                    Plugin.Log.LogInfo($"[Everheim/play]   そのコマの骨の回転（親から見た四元数 x,y,z,w）: {fired.DeepPose}");
                    Plugin.Log.LogInfo($"[Everheim/play]   そのコマの筋肉の値（Avatar 越しに読み戻した値）: {fired.DeepMuscles}");
                    Plugin.Log.LogInfo($"[Everheim/play]   視線の補正: {LookLine(inst)}");
                    Plugin.Log.LogInfo($"[Everheim/play]   Avatar の定義: {AvatarLine(anim)}");
                    // ⑤ 腰の骨の向き（[V-244追記5]）。回転の数字が人形と約180度 違うのが、向きの違いか親の持ち方の違いかを見分ける。
                    Plugin.Log.LogInfo(
                        "[Everheim/play]   腰の骨の向き（Animator の根から見た向き。前＝骨の Z 軸・上＝骨の Y 軸）: " +
                        $"引く前 {fired.HipsDirFirst} ／腰が最も低いコマ {fired.HipsDirDeep}");
                }
                else
                    Plugin.Log.LogInfo($"[Everheim/play]   腰の高さは測っていない（人型でない・腰の骨が取れない。isHuman={anim.isHuman}）。");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim/play] 落ちた: {e}");
            }
            finally
            {
                ZNetView.m_forceDisableInit = prev;
                if (inst != null) UnityEngine.Object.DestroyImmediate(inst);
                if (shelf != null) UnityEngine.Object.DestroyImmediate(shelf);
            }
        }

        /// <summary>
        /// 攻撃ごとの「攻撃中の移動・旋回の係数」（Attack.m_speedFactor／m_speedFactorRotation）を出す。
        /// クリップの `Stop` イベント（CharacterAnimEvent.Stop → Humanoid.OnStopMoving）は、この2つを
        /// その攻撃の残りのあいだ 0 にする。係数が 0 でない攻撃は、Stop が無いと最後まで動き・向きを変える。
        /// </summary>
        public static void AttackFactors(GameObject prefab)
        {
            Humanoid hum = prefab != null ? prefab.GetComponent<Humanoid>() : null;
            if (hum == null || hum.m_defaultItems == null) return;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < hum.m_defaultItems.Length; i++)
            {
                ItemDrop drop = hum.m_defaultItems[i] != null ? hum.m_defaultItems[i].GetComponent<ItemDrop>() : null;
                if (drop == null || drop.m_itemData == null || drop.m_itemData.m_shared == null) continue;
                Attack at = drop.m_itemData.m_shared.m_attack;
                if (at == null) continue;
                if (sb.Length > 0) sb.Append(" ｜");
                sb.Append(drop.name).Append("（").Append(at.m_attackAnimation).Append("）移動 ")
                  .Append(at.m_speedFactor.ToString("0.00")).Append("・旋回 ").Append(at.m_speedFactorRotation.ToString("0.00"));
            }
            Plugin.Log.LogInfo($"[Everheim/play] {prefab.name} の攻撃中の移動・旋回の係数（Stop で 0 になる）: {sb}");
        }

        /// <summary>
        /// 眠りから起き上がる流れを測る（[V-285]）。MonsterAI は Awake で sleeping を ZDO の値に立て、
        /// Wakeup() で外すだけなので、同じことをする: 立てて Rebind → 60コマ → 外して 240コマ。
        /// ステートが変わったコマと、そのときのクリップ・腰の高さを1行に並べる。
        /// </summary>
        public static void RunWake(GameObject prefab)
        {
            if (prefab == null) return;
            GameObject shelf = null, inst = null;
            bool prev = ZNetView.m_forceDisableInit;
            try
            {
                shelf = new GameObject("EverheimPlayTestShelf");
                shelf.SetActive(false);
                ZNetView.m_forceDisableInit = true;
                inst = UnityEngine.Object.Instantiate(prefab, shelf.transform);
                shelf.SetActive(true);

                Animator anim = inst.GetComponentInChildren<Animator>(true);
                if (anim == null) return;
                bool hasSleep = false;
                for (int i = 0; i < anim.parameters.Length; i++)
                    if (anim.parameters[i].name == "sleeping" && anim.parameters[i].type == AnimatorControllerParameterType.Bool)
                    { hasSleep = true; break; }
                if (!hasSleep)
                {
                    Plugin.Log.LogInfo($"[Everheim/play] 眠りの測定: {prefab.name} の Animator に sleeping（Bool）が無い。");
                    return;
                }

                anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                anim.Rebind();
                anim.SetBool("sleeping", true);
                anim.Update(0f);
                Transform hips = HumanBone(anim, HumanBodyBones.Hips);
                var log = new System.Text.StringBuilder();
                string last = null;
                float dt = 1f / 30f;
                for (int f = 0; f <= 300; f++)
                {
                    if (f == 60) { anim.SetBool("sleeping", false); log.Append(" ｜ここで起こす｜"); last = null; }
                    if (f > 0) anim.Update(dt);
                    string st = StateName(anim);
                    if (st != last || f == 59 || f == 300)
                    {
                        log.Append($" {f}:{st}「{CurrentClip(anim)}」腰 {Height(anim, hips):0.00}");
                        last = st;
                    }
                }
                RuntimeAnimatorController rac = anim.runtimeAnimatorController;
                Plugin.Log.LogInfo(
                    $"[Everheim/play] 眠りの測定: {prefab.name} controller=「{(rac != null ? rac.name : "(null)")}」 " +
                    $"（コマ:ステート「クリップ」腰の高さ m。1コマ＝1/30秒）{log}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim/play] 眠りの測定が落ちた: {e}");
            }
            finally
            {
                ZNetView.m_forceDisableInit = prev;
                if (inst != null) UnityEngine.Object.DestroyImmediate(inst);
                if (shelf != null) UnityEngine.Object.DestroyImmediate(shelf);
            }
        }

        /// <summary>層0のいまのステート名（バニラのボーンマスと拡張コントローラにある名前から引く。無ければハッシュ）。</summary>
        private static string StateName(Animator anim)
        {
            AnimatorStateInfo s = anim.GetCurrentAnimatorStateInfo(0);
            string[] names = { "Check sleeping", "sleeping", "wakeup", "Movement" };
            for (int i = 0; i < names.Length; i++)
                if (s.IsName(names[i])) return names[i] + (anim.IsInTransition(0) ? "(切り替わり中)" : "");
            return "#" + s.shortNameHash + (anim.IsInTransition(0) ? "(切り替わり中)" : "");
        }

        /// <summary>
        /// 骨を集める。🔴 末端ダミー（`_end` 等）は動かないので混ざっていても害はないが、
        /// 名前で切ると取りこぼすので**全部入れて最大値を取る**。
        /// </summary>
        private static Transform[] CollectBones(Animator anim)
        {
            var list = new List<Transform>();
            Transform[] all = anim.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
                if (all[i] != anim.transform) list.Add(all[i]);
            return list.ToArray();
        }

        /// <summary>測る前に、何も引かずに進める（最初のステートが落ち着くまで。既定 0＝何もしない）。</summary>
        private static void Warmup(Animator anim)
        {
            int n = MotionPlayTestConfig.WarmupFrames != null ? MotionPlayTestConfig.WarmupFrames.Value : 0;
            for (int i = 0; i < n; i++) anim.Update(1f / 30f);
        }

        private static Take Measure(Animator anim, Transform[] bones, int frames, string trigger)
        {
            var start = new Quaternion[bones.Length];
            for (int i = 0; i < bones.Length; i++) start[i] = bones[i].localRotation;

            // 腰・頭・両足（人型のときだけ。人型でない生き物では GetBoneTransform を呼ばない）
            Transform hips = HumanBone(anim, HumanBodyBones.Hips);
            Transform head = HumanBone(anim, HumanBodyBones.Head);
            Transform footR = HumanBone(anim, HumanBodyBones.RightFoot);
            Transform footL = HumanBone(anim, HumanBodyBones.LeftFoot);
            float rootStart = anim.transform.position.y;
            float rootMotion = 0f;
            var series = new System.Text.StringBuilder();

            // 上体（腰・背骨3本・頭）と、Avatar 越しに筋肉の値を読み戻す道具（[V-244追記4]）
            Transform[] upper =
            {
                hips, HumanBone(anim, HumanBodyBones.Spine), HumanBone(anim, HumanBodyBones.Chest),
                HumanBone(anim, HumanBodyBones.UpperChest), head,
            };
            HumanPoseHandler poser = null;
            var pose = new HumanPose();
            if (hips != null)
            {
                try { poser = new HumanPoseHandler(anim.avatar, anim.transform); }
                catch (Exception) { poser = null; }
            }

            if (!string.IsNullOrEmpty(trigger)) anim.SetTrigger(trigger);

            var t = new Take();
            t.Bone = "";
            t.Clip = "";
            t.Series = "";
            t.HasHips = hips != null;
            if (t.HasHips)
            {
                t.HipsBone = hips.name;
                t.HipsFirst = t.HipsMin = Height(anim, hips);
                t.HeadFirst = t.HeadMin = Height(anim, head);
                t.FootRFirst = t.FootRMax = Height(anim, footR);
                t.FootLFirst = t.FootLMax = Height(anim, footL);
                t.HipsDirFirst = t.HipsDirDeep = DirLine(anim, hips);
            }
            string first = CurrentClip(anim);
            var seen = new List<string>();
            float dt = 1f / 30f;
            for (int f = 0; f < frames; f++)
            {
                anim.Update(dt);
                for (int i = 0; i < bones.Length; i++)
                {
                    float a = Quaternion.Angle(start[i], bones[i].localRotation);
                    if (a > t.Max) { t.Max = a; t.Bone = bones[i].name; t.Frame = f; }
                }
                if (t.HasHips)
                {
                    rootMotion += anim.deltaPosition.y;
                    float h = Height(anim, hips);
                    series.Append(h.ToString("0.00")).Append(' ');
                    float hd = Height(anim, head), fr = Height(anim, footR), fl = Height(anim, footL);
                    if (hd < t.HeadMin) { t.HeadMin = hd; t.HeadMinFrame = f + 1; }
                    if (fr > t.FootRMax) { t.FootRMax = fr; t.FootRMaxFrame = f + 1; }
                    if (fl > t.FootLMax) { t.FootLMax = fl; t.FootLMaxFrame = f + 1; }
                    if (h < t.HipsMin)
                    {
                        t.HipsMin = h;
                        t.HipsMinFrame = f + 1;
                        t.RootAtMin = anim.transform.position.y - rootStart;
                        t.RootMotionY = rootMotion;
                        t.DeepHeights = $"腰 {h:0.00}・頭 {hd:0.00}";
                        t.DeepPose = PoseLine(upper);
                        t.DeepLayers = LayerLine(anim);
                        t.DeepMuscles = MuscleLine(poser, ref pose);
                        t.HipsDirDeep = DirLine(anim, hips);
                    }
                }
                // 🔴 開始時のクリップを拾わない。遷移した**先**が知りたい。
                //    （最初のフレームで取ると、待機や起き上がりの名前が出て何も分からない）
                string cur = CurrentClip(anim);
                if (cur.Length > 0 && cur != first && !seen.Contains(cur)) seen.Add(cur);
            }
            t.Clip = seen.Count > 0
                ? string.Join(" → ", seen.ToArray())
                : first + "（変化なし）";
            t.Series = series.ToString().TrimEnd();
            if (poser != null) poser.Dispose();
            return t;
        }

        private static string Q(Quaternion q)
        {
            return $"({q.x:0.0000},{q.y:0.0000},{q.z:0.0000},{q.w:0.0000})";
        }

        private static string V(Vector3 v)
        {
            return $"({v.x:0.000},{v.y:0.000},{v.z:0.000})";
        }

        /// <summary>骨とその親の向きを、Animator の根から見た前方向（Z 軸）と上方向（Y 軸）で出す。</summary>
        private static string DirLine(Animator anim, Transform bone)
        {
            if (bone == null) return "取れない";
            Transform r = anim.transform, p = bone.parent;
            string s = $"{bone.name} 前{V(r.InverseTransformDirection(bone.forward))} 上{V(r.InverseTransformDirection(bone.up))}";
            if (p != null && p != r)
                s += $"・親「{p.name}」前{V(r.InverseTransformDirection(p.forward))} 上{V(r.InverseTransformDirection(p.up))}";
            return s;
        }

        /// <summary>骨ごとの、親から見た回転。骨が無いものは飛ばす。</summary>
        private static string PoseLine(Transform[] bones)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < bones.Length; i++)
            {
                if (bones[i] == null) continue;
                if (sb.Length > 0) sb.Append(" ｜");
                sb.Append(bones[i].name).Append('=').Append(Q(bones[i].localRotation));
            }
            return sb.ToString();
        }

        /// <summary>層ごとの、再生中のクリップ・重み・ステートの中の時刻。</summary>
        private static string LayerLine(Animator anim)
        {
            var sb = new System.Text.StringBuilder();
            for (int l = 0; l < anim.layerCount; l++)
            {
                AnimatorStateInfo st = anim.GetCurrentAnimatorStateInfo(l);
                var infos = anim.GetCurrentAnimatorClipInfo(l);
                if (l > 0) sb.Append(" ｜");
                sb.Append("層").Append(l).Append("「").Append(anim.GetLayerName(l)).Append("」重み ")
                  .Append(anim.GetLayerWeight(l).ToString("0.00")).Append(" クリップ ").Append(infos.Length).Append("本");
                for (int i = 0; i < infos.Length; i++)
                    sb.Append(i == 0 ? "（" : "・").Append(infos[i].clip != null ? infos[i].clip.name : "?")
                      .Append(' ').Append(infos[i].weight.ToString("0.00"));
                if (infos.Length > 0) sb.Append("）");
                sb.Append(" 時刻 ").Append((st.normalizedTime * st.length).ToString("0.000")).Append("秒")
                  .Append(" 切り替わりの途中=").Append(anim.IsInTransition(l));
                if (anim.IsInTransition(l)) sb.Append("（次のクリップ ").Append(anim.GetNextAnimatorClipInfoCount(l)).Append("本）");
            }
            return sb.ToString();
        }

        /// <summary>いまの骨の姿勢を Avatar 越しに筋肉の値へ読み戻す（体の中心の高さと、背骨〜頭の 15本）。</summary>
        private static string MuscleLine(HumanPoseHandler poser, ref HumanPose pose)
        {
            if (poser == null) return "取れない";
            try
            {
                poser.GetHumanPose(ref pose);
                var sb = new System.Text.StringBuilder();
                sb.Append("体の中心の高さ（体格で割った値） ").Append(pose.bodyPosition.y.ToString("0.0000"));
                for (int i = 0; i < 15 && i < pose.muscles.Length; i++)
                    sb.Append(" ｜").Append(HumanTrait.MuscleName[i]).Append('=').Append(pose.muscles[i].ToString("0.0000"));
                return sb.ToString();
            }
            catch (Exception e) { return $"取れない（{e.GetType().Name}: {e.Message}）"; }
        }

        /// <summary>長老の CharacterAnimEvent が持つ視線の重みと、この測り方でそれが掛かるか。</summary>
        private static string LookLine(GameObject inst)
        {
            CharacterAnimEvent cae = inst.GetComponentInChildren<CharacterAnimEvent>(true);
            if (cae == null) return "CharacterAnimEvent が無い";
            ZNetView nv = inst.GetComponent<ZNetView>();
            return $"全体の重み {cae.m_lookWeight:0.00}／体 {cae.m_bodyLookWeight:0.00}／頭 {cae.m_headLookWeight:0.00}／" +
                   $"目 {cae.m_eyeLookWeight:0.00}／上限 {cae.m_lookClamp:0.00}／m_headRotation={cae.m_headRotation}／" +
                   $"この測り方で掛かるか（ZNetView が有効か）={(nv != null && nv.IsValid())}";
        }

        /// <summary>Avatar の定義から、腰〜頭の骨の可動域と基準の姿勢を引く。取れなければその旨を返す。</summary>
        private static string AvatarLine(Animator anim)
        {
            try
            {
                HumanDescription hd = anim.avatar.humanDescription;
                var sb = new System.Text.StringBuilder();
                sb.Append("対応 ").Append(hd.human != null ? hd.human.Length : 0)
                  .Append("本・骨組み ").Append(hd.skeleton != null ? hd.skeleton.Length : 0).Append("本")
                  .Append($" armStretch={hd.armStretch:0.000} legStretch={hd.legStretch:0.000} feetSpacing={hd.feetSpacing:0.000}")
                  .Append($" upperArmTwist={hd.upperArmTwist:0.000} lowerArmTwist={hd.lowerArmTwist:0.000}")
                  .Append($" upperLegTwist={hd.upperLegTwist:0.000} lowerLegTwist={hd.lowerLegTwist:0.000} hasTranslationDoF={hd.hasTranslationDoF}");
                string[] names = { "Hips", "Spine", "Chest", "UpperChest", "Head" };
                if (hd.human == null) return sb.ToString();
                foreach (var hb in hd.human)
                {
                    if (Array.IndexOf(names, hb.humanName) < 0) continue;
                    sb.Append(" ｜").Append(hb.humanName).Append("→").Append(hb.boneName)
                      .Append(" 既定の可動域=").Append(hb.limit.useDefaultValues);
                    if (!hb.limit.useDefaultValues)
                        sb.Append(" min=").Append(V(hb.limit.min)).Append(" max=").Append(V(hb.limit.max))
                          .Append(" center=").Append(V(hb.limit.center));
                    if (hd.skeleton == null) continue;
                    foreach (var sk in hd.skeleton)
                        if (sk.name == hb.boneName)
                        {
                            sb.Append(" 基準の回転=").Append(Q(sk.rotation)).Append(" 基準の位置=").Append(V(sk.position));
                            break;
                        }
                }
                return sb.ToString();
            }
            catch (Exception e) { return $"取れない（{e.GetType().Name}: {e.Message}）"; }
        }

        /// <summary>人型の骨を引く。🔴 人型でない Animator では呼ぶだけで落ちるので、先に isHuman を見る。</summary>
        private static Transform HumanBone(Animator anim, HumanBodyBones bone)
        {
            if (!anim.isHuman || anim.avatar == null) return null;
            try { return anim.GetBoneTransform(bone); }
            catch (Exception) { return null; }
        }

        /// <summary>Animator の根から測った骨の高さ（m。根の縮尺で割った値）。骨が無ければ 0。</summary>
        private static float Height(Animator anim, Transform bone)
        {
            return bone != null ? anim.transform.InverseTransformPoint(bone.position).y : 0f;
        }

        /// <summary>いま層0で再生しているクリップ名（無ければ空）。</summary>
        private static string CurrentClip(Animator anim)
        {
            var infos = anim.GetCurrentAnimatorClipInfo(0);
            if (infos != null && infos.Length > 0 && infos[0].clip != null)
                return infos[0].clip.name;
            return "";
        }
    }

    /// <summary>
    /// 🔴 **「空きトリガー」が本物かを、1回の起動で全部判定する。**
    ///
    /// Animator のパラメータにトリガーが居ることと、それで何かが再生されることは別。
    /// 遷移が無いトリガーは引いても何も起きず、しかも消費されないので立ちっぱなしになる
    /// （＝後で暴発しうる）。`.motion` を書く前に必ずここを通す。
    /// </summary>
    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_TriggerProbe
    {
        private static void Postfix(ZNetScene __instance)
        {
            if (MotionPlayTestConfig.ProbeTriggers == null) return;
            string list = MotionPlayTestConfig.ProbeTriggers.Value;
            if (string.IsNullOrEmpty(list)) return;
            if (__instance == null || __instance.m_prefabs == null) return;

            string defWho = MotionPlayTestConfig.ProbeCreature.Value;

            // 書式: "GoblinKing:punch,throw; SeekerQueen:attack_slash4"
            string[] groups = list.Split(';');
            for (int g = 0; g < groups.Length; g++)
            {
                string grp = groups[g].Trim();
                if (grp.Length == 0) continue;

                string who = defWho, trigs = grp;
                int colon = grp.IndexOf(':');
                if (colon > 0)
                {
                    who = grp.Substring(0, colon).Trim();
                    trigs = grp.Substring(colon + 1);
                }

                GameObject target = null;
                for (int i = 0; i < __instance.m_prefabs.Count; i++)
                {
                    GameObject go = __instance.m_prefabs[i];
                    if (go != null && go.name == who) { target = go; break; }
                }
                if (target == null)
                {
                    Plugin.Log.LogWarning($"[Everheim/probe] クリーチャー「{who}」が見つからない。");
                    continue;
                }

                string[] ts = trigs.Split(',');
                Plugin.Log.LogInfo($"[Everheim/probe] ===== {who} のトリガーを {ts.Length} 件ためす =====");
                for (int i = 0; i < ts.Length; i++)
                    if (ts[i].Trim().Length > 0)
                        MotionPlayTest.Run(target, ts[i].Trim());
                MotionPlayTest.AttackFactors(target);
                if (MotionPlayTestConfig.Wake != null && MotionPlayTestConfig.Wake.Value)
                    MotionPlayTest.RunWake(target);
            }
        }
    }
}
