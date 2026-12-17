using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **骨組みの写し取り**（[V-096]）。生き物の骨の並びと初期姿勢を JSON に書き出す。
    ///
    /// 作者の問い:「valheim のデータから長老のモデルを引っ張ってきて、
    /// 私が作りたい攻撃モーションを組むのはいける？」
    ///
    /// ## 🔴 メッシュを取り出す必要は無い
    ///
    /// アニメーションの実体は「**骨の名前をキーにした回転のカーブ**」でしかない。
    /// 見た目（メッシュ・テクスチャ・マテリアル）は再生側が持っている。
    /// ⇒ **作るのに要るのは骨の並びと長さだけ。** それはここで読める。
    ///
    /// | 要るもの | どこから |
    /// |---|---|
    /// | 骨の名前と親子関係 | ✅ ここ（`Transform` の階層） |
    /// | 骨の初期位置・向き・長さ | ✅ ここ（`localPosition` / `localRotation`） |
    /// | どの骨が人型のどこに当たるか | ✅ ここ（`Avatar` が humanoid なら `GetBoneTransform`） |
    /// | メッシュ・テクスチャ | ❌ **要らない**（作るのに使わないし、配布物にも入れられない） |
    ///
    /// 🔴 **だから AssetRipper のような抽出ツールは要らない。**
    /// 出てくるのは Iron Gate の著作物の一部（骨の構造）なので、**手元の作業にだけ使い、配布物には入れない**。
    /// 配布する `.bundle` に入るのは**こちらが描いたカーブだけ**で、骨は名前で結び付くだけ。
    ///
    /// ## 何を書き出すか
    ///
    /// <code>
    /// {
    ///   "name": "gd_king", "isHuman": true/false, "avatar": "...", "rootMotion": true,
    ///   "height": 5.12, "bones": 87,
    ///   "humanoid": { "Hips": "Armature/Hips", ... },     // humanoid のときだけ
    ///   "hierarchy": [ { "path":"Armature/Hips", "parent":"Armature",
    ///                    "pos":[x,y,z], "rot":[x,y,z,w], "scale":[x,y,z] }, ... ]
    /// }
    /// </code>
    ///
    /// 🔴 **`isHuman` が道を分ける。**
    /// - `true` … Avatar が筋肉空間へ変換して再生する。**骨に直接書いたカーブは上書きされる**
    ///   （[V-080追記] の指摘3）。⇒ 作るのは**人型クリップ**（筋肉カーブ）。
    ///   体格は再生側が合わせるので、**痩せた人型リグで作っても長老の体格で動く**。
    /// - `false` … Avatar の変換が挟まらない。**骨の名前で直接結び付く**。
    ///   ⇒ **この骨組みと同じ名前・同じ長さのリグで作る必要がある。**
    /// </summary>
    internal static class RigDumpConfig
    {
        public const string Section = "62_RigDump";

        public static ConfigEntry<string> Creatures;
        public static ConfigEntry<bool> IncludeNonBones;

        public static void Bind(ConfigFile config)
        {
            Creatures = config.Bind(
                Section, "Creatures", "",
                "🔴 骨組みを書き出す生き物（カンマ区切り。空なら何もしない）。例: gd_king\n" +
                "出力先は BepInEx/config/Everheim/rigs/<名前>.json。\n" +
                "メッシュもテクスチャも取り出さない。骨の名前・親子関係・初期姿勢だけ。");

            IncludeNonBones = config.Bind(
                Section, "IncludeNonBones", false,
                "骨以外の Transform（エフェクトの取り付け位置など）も含めるか。\n" +
                "既定は false（SkinnedMeshRenderer が骨として使っているものだけ）。");
        }
    }

    internal static class RigDump
    {
        public static void Run(ZNetScene scene)
        {
            string raw = RigDumpConfig.Creatures != null ? RigDumpConfig.Creatures.Value : "";
            if (string.IsNullOrEmpty(raw) || scene == null || scene.m_prefabs == null) return;

            string dir = Path.Combine(BepInEx.Paths.ConfigPath, Path.Combine("Everheim", "rigs"));
            Directory.CreateDirectory(dir);

            foreach (string one in raw.Split(','))
            {
                string want = one.Trim();
                if (want.Length == 0) continue;

                GameObject go = Find(scene, want);
                if (go == null)
                {
                    Plugin.Log.LogWarning("[Everheim/rig] 「" + want + "」が見つからない。");
                    continue;
                }

                try { Dump(go, Path.Combine(dir, want + ".json")); }
                catch (Exception e) { Plugin.Log.LogWarning("[Everheim/rig] " + want + " の書き出しに失敗: " + e); }
            }
        }

        private static GameObject Find(ZNetScene scene, string name)
        {
            for (int i = 0; i < scene.m_prefabs.Count; i++)
            {
                GameObject g = scene.m_prefabs[i];
                if (g != null && string.Equals(g.name, name, StringComparison.OrdinalIgnoreCase)
                    && g.GetComponent<Character>() != null) return g;
            }
            return null;
        }

        private static void Dump(GameObject go, string path)
        {
            Animator anim = go.GetComponentInChildren<Animator>(true);
            var skins = go.GetComponentsInChildren<SkinnedMeshRenderer>(true);

            // 🔴 「骨」は SkinnedMeshRenderer が実際に使っているものだけを既定にする。
            //    そうしないとエフェクトの取り付け位置まで拾って、リグが読めなくなる。
            var bones = new HashSet<Transform>();
            foreach (SkinnedMeshRenderer s in skins)
            {
                if (s == null || s.bones == null) continue;
                foreach (Transform b in s.bones) if (b != null) bones.Add(b);
                if (s.rootBone != null) bones.Add(s.rootBone);
            }
            bool all = RigDumpConfig.IncludeNonBones.Value || bones.Count == 0;

            var sb = new StringBuilder(1 << 16);
            sb.Append("{\n");
            J(sb, "name", go.name); sb.Append(",\n");
            sb.Append("  \"isHuman\": ").Append(anim != null && anim.isHuman ? "true" : "false").Append(",\n");
            J(sb, "avatar", anim != null && anim.avatar != null ? anim.avatar.name : ""); sb.Append(",\n");
            sb.Append("  \"rootMotion\": ").Append(anim != null && anim.applyRootMotion ? "true" : "false").Append(",\n");
            J(sb, "controller", anim != null && anim.runtimeAnimatorController != null
                                ? anim.runtimeAnimatorController.name : ""); sb.Append(",\n");

            // 高さ（レンダラの合成バウンズ）— 体格を人型リグと比べるのに使う
            Bounds bb = new Bounds(go.transform.position, Vector3.zero);
            bool first = true;
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                if (first) { bb = r.bounds; first = false; } else bb.Encapsulate(r.bounds);
            }
            sb.Append("  \"size\": [").Append(F(bb.size.x)).Append(", ")
              .Append(F(bb.size.y)).Append(", ").Append(F(bb.size.z)).Append("],\n");

            // humanoid の対応表（あれば）
            if (anim != null && anim.isHuman)
            {
                sb.Append("  \"humanoid\": {\n");
                bool any = false;
                foreach (HumanBodyBones hb in Enum.GetValues(typeof(HumanBodyBones)))
                {
                    if (hb == HumanBodyBones.LastBone) continue;
                    Transform t = null;
                    try { t = anim.GetBoneTransform(hb); } catch { }
                    if (t == null) continue;
                    if (any) sb.Append(",\n");
                    sb.Append("    ");
                    J(sb, hb.ToString(), Rel(go.transform, t), 0);
                    any = true;
                }
                sb.Append("\n  },\n");
            }

            // 🔴 **骨の祖先**（[V-096追記]）。
            //    骨だけを書き出すと `Visual` / `Armature` のような**途中の入れ物が落ちる**。
            //    あそこに Blender 由来の回転（Z-up → Y-up）と大きさが入っているので、
            //    落とすと読み込み側で**寝たまま・縮んだまま**になる。実際になった。
            var nodes = new List<Transform>();
            {
                var seen = new HashSet<Transform>();
                foreach (Transform b in bones)
                {
                    Transform t = b != null ? b.parent : null;
                    while (t != null && t != go.transform)
                    {
                        if (!bones.Contains(t) && seen.Add(t)) nodes.Add(t);
                        t = t.parent;
                    }
                }
                nodes.Sort(delegate(Transform x, Transform y)
                { return Depth(go.transform, x).CompareTo(Depth(go.transform, y)); });
            }
            sb.Append("  \"nodes\": [\n");
            for (int i = 0; i < nodes.Count; i++)
            {
                if (i > 0) sb.Append(",\n");
                Entry(sb, go.transform, nodes[i]);
            }
            sb.Append("\n  ],\n");

            // 階層
            var list = new List<Transform>(go.GetComponentsInChildren<Transform>(true));
            sb.Append("  \"hierarchy\": [\n");
            int n = 0;
            for (int i = 0; i < list.Count; i++)
            {
                Transform t = list[i];
                if (t == null || t == go.transform) continue;
                if (!all && !bones.Contains(t)) continue;
                if (n > 0) sb.Append(",\n");
                Entry(sb, go.transform, t);
                n++;
            }
            sb.Append("\n  ],\n");
            sb.Append("  \"bones\": ").Append(n).Append("\n}\n");

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));

            Plugin.Log.LogInfo(
                "[Everheim/rig] " + go.name + " の骨組みを書き出した: 骨 " + n + " 本 / 入れ物 " + nodes.Count + " 個 / " +
                "isHuman=" + (anim != null && anim.isHuman) + " / " +
                "rootMotion=" + (anim != null && anim.applyRootMotion) + " / " +
                "高さ " + ServerConfig.Num(bb.size.y) + "m → " + path);

            // 人型なら Avatar の定義も隣へ書く（[V-244追記5]）。
            // 人形の Avatar をゲームのものに合わせて作り直すための入力。骨組みと同じく、Creatures に名前があるときだけ。
            if (anim != null && anim.isHuman && anim.avatar != null)
            {
                string ap = path.Substring(0, path.Length - ".json".Length) + ".avatar.json";
                try { DumpAvatar(go, anim, ap); }
                catch (Exception e) { Plugin.Log.LogWarning("[Everheim/rig] " + go.name + " の Avatar の定義の書き出しに失敗: " + e); }
            }
        }

        /// <summary>
        /// Avatar の定義をそのまま書き出す: 骨組みの基準の姿勢（名前・位置・回転・縮尺）、人型の対応と可動域、腕・脚の伸びなどの欄。
        /// 数字は丸めない（Unity の JsonUtility で読める平らな欄にしてある）。
        /// </summary>
        private static void DumpAvatar(GameObject go, Animator anim, string path)
        {
            HumanDescription hd = anim.avatar.humanDescription;
            SkeletonBone[] sk = hd.skeleton ?? new SkeletonBone[0];
            HumanBone[] hu = hd.human ?? new HumanBone[0];

            var sb = new StringBuilder(1 << 15);
            sb.Append("{\n");
            J(sb, "name", go.name); sb.Append(",\n");
            J(sb, "avatar", anim.avatar.name); sb.Append(",\n");
            J(sb, "animatorPath", Rel(go.transform, anim.transform)); sb.Append(",\n");
            N(sb, "humanScale", anim.humanScale);
            N(sb, "armStretch", hd.armStretch); N(sb, "legStretch", hd.legStretch); N(sb, "feetSpacing", hd.feetSpacing);
            N(sb, "upperArmTwist", hd.upperArmTwist); N(sb, "lowerArmTwist", hd.lowerArmTwist);
            N(sb, "upperLegTwist", hd.upperLegTwist); N(sb, "lowerLegTwist", hd.lowerLegTwist);
            sb.Append("  \"hasTranslationDoF\": ").Append(hd.hasTranslationDoF ? "true" : "false").Append(",\n");

            sb.Append("  \"skeleton\": [\n");
            for (int i = 0; i < sk.Length; i++)
            {
                if (i > 0) sb.Append(",\n");
                sb.Append("    {\"name\": \"").Append(Esc(sk[i].name)).Append("\"");
                P(sb, "px", sk[i].position.x); P(sb, "py", sk[i].position.y); P(sb, "pz", sk[i].position.z);
                P(sb, "rx", sk[i].rotation.x); P(sb, "ry", sk[i].rotation.y); P(sb, "rz", sk[i].rotation.z); P(sb, "rw", sk[i].rotation.w);
                P(sb, "sx", sk[i].scale.x); P(sb, "sy", sk[i].scale.y); P(sb, "sz", sk[i].scale.z);
                sb.Append('}');
            }
            sb.Append("\n  ],\n");

            sb.Append("  \"human\": [\n");
            for (int i = 0; i < hu.Length; i++)
            {
                if (i > 0) sb.Append(",\n");
                HumanLimit lim = hu[i].limit;
                sb.Append("    {\"humanName\": \"").Append(Esc(hu[i].humanName)).Append("\", \"boneName\": \"").Append(Esc(hu[i].boneName))
                  .Append("\", \"useDefaultValues\": ").Append(lim.useDefaultValues ? "true" : "false");
                P(sb, "minx", lim.min.x); P(sb, "miny", lim.min.y); P(sb, "minz", lim.min.z);
                P(sb, "maxx", lim.max.x); P(sb, "maxy", lim.max.y); P(sb, "maxz", lim.max.z);
                P(sb, "cx", lim.center.x); P(sb, "cy", lim.center.y); P(sb, "cz", lim.center.z);
                P(sb, "axisLength", lim.axisLength);
                sb.Append('}');
            }
            sb.Append("\n  ]\n}\n");

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            Plugin.Log.LogInfo(
                "[Everheim/rig] " + go.name + " の Avatar の定義を書き出した: 骨組み " + sk.Length + " 本 / 人型の対応 " + hu.Length +
                " 件 / humanScale " + R(anim.humanScale) + " → " + path);
        }

        private static string R(float f) { return f.ToString("R", CultureInfo.InvariantCulture); }
        private static void N(StringBuilder sb, string k, float v)
        {
            sb.Append("  \"").Append(k).Append("\": ").Append(R(v)).Append(",\n");
        }
        private static void P(StringBuilder sb, string k, float v)
        {
            sb.Append(", \"").Append(k).Append("\": ").Append(R(v));
        }

        private static void Entry(StringBuilder sb, Transform root, Transform t)
        {
            sb.Append("    {")
              .Append("\"path\": \"").Append(Esc(Rel(root, t))).Append("\", ")
              .Append("\"parent\": \"").Append(Esc(t.parent == root ? "" : Rel(root, t.parent))).Append("\", ")
              .Append("\"pos\": [").Append(V(t.localPosition)).Append("], ")
              .Append("\"rot\": [").Append(Q(t.localRotation)).Append("], ")
              .Append("\"scale\": [").Append(V(t.localScale)).Append("]}");
        }

        private static int Depth(Transform root, Transform t)
        {
            int n = 0;
            while (t != null && t != root) { n++; t = t.parent; }
            return n;
        }

        private static string Rel(Transform root, Transform t)
        {
            var parts = new List<string>();
            while (t != null && t != root) { parts.Insert(0, t.name); t = t.parent; }
            return string.Join("/", parts.ToArray());
        }

        private static void J(StringBuilder sb, string k, string v, int indent = 2)
        {
            sb.Append(new string(' ', indent)).Append('"').Append(Esc(k)).Append("\": \"").Append(Esc(v)).Append('"');
        }
        private static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }
        private static string F(float f) { return f.ToString("0.#####", CultureInfo.InvariantCulture); }
        private static string V(Vector3 v) { return F(v.x) + ", " + F(v.y) + ", " + F(v.z); }
        private static string Q(Quaternion q) { return F(q.x) + ", " + F(q.y) + ", " + F(q.z) + ", " + F(q.w); }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_RigDump
    {
        private static ZNetScene _done;

        private static void Postfix(ZNetScene __instance)
        {
            if (__instance == null || _done == __instance) return;
            if (RigDumpConfig.Creatures == null) return;
            try { RigDump.Run(__instance); _done = __instance; }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim/rig] 落ちた: " + e.Message); }
        }
    }
}
