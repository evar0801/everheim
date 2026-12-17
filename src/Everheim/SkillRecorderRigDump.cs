using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// バニラのプレイヤーの骨組みを書き出す（2026-11-15 作者「KayKitのアセット使わない方が良いんじゃない？普通にバニラのやつ使おうぜ。」）。
    /// 録画の武器の回（wpn_）の最初に1回だけ、<録画の出力>/vanilla_rig.json へ。Unity 側（KeyPlayerMotions.cs）がこれで骨組みと Avatar を組み直し、
    /// バニラの体の比率のまま手付けする。外の抜き出し道具は使わない（中身はゲームの Avatar.humanDescription と Transform の値だけ）。
    /// 🔴 検証専用。録画が有効なときだけ呼ばれる。
    /// </summary>
    internal static class SkillRecorderRigDump
    {
        [Serializable] public class Bone { public string name; public string parent; public Vector3 pos; public Quaternion rot; public Vector3 scale; }
        [Serializable] public class Human { public string human; public string bone; }
        [Serializable] public class Rig
        {
            public string root;
            public List<Bone> skeleton = new List<Bone>();   // Avatar の基準姿勢（humanDescription.skeleton）
            public List<Bone> tree = new List<Bone>();       // 実際の Transform の親子（名前で親を引く）
            public List<Human> human = new List<Human>();
            public float armStretch, legStretch, upperArmTwist, lowerArmTwist, upperLegTwist, lowerLegTwist, feetSpacing;
            public bool hasTranslationDoF;
            public string weaponParent;                       // 武器の見た目が付いている Transform の名前
            public Vector3 weaponPos; public Quaternion weaponRot;   // 武器の見た目の、手の骨に対する位置と回り
            public Vector3 weaponAxis;                        // 武器の見た目の中で刃が伸びる向き（局所）
        }

        private static bool _done;

        // JsonUtility（JSONSerializeModule）を参照していないので手で組む。Unity 側は JsonUtility で読める形（Vector3/Quaternion は x,y,z(,w)）
        private static string F(float f) => f.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        private static string J(Vector3 v) => "{\"x\":" + F(v.x) + ",\"y\":" + F(v.y) + ",\"z\":" + F(v.z) + "}";
        private static string J(Quaternion q) => "{\"x\":" + F(q.x) + ",\"y\":" + F(q.y) + ",\"z\":" + F(q.z) + ",\"w\":" + F(q.w) + "}";
        private static string S(string x) => "\"" + (x ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        private static string J(Bone b) => "{\"name\":" + S(b.name) + ",\"parent\":" + S(b.parent) + ",\"pos\":" + J(b.pos) + ",\"rot\":" + J(b.rot) + ",\"scale\":" + J(b.scale) + "}";
        private static string ToJson(Rig r)
        {
            var sb = new System.Text.StringBuilder("{\n");
            sb.Append("\"root\":").Append(S(r.root)).Append(",\n");
            sb.Append("\"skeleton\":[").Append(string.Join(",\n", r.skeleton.ConvertAll(J).ToArray())).Append("],\n");
            sb.Append("\"tree\":[").Append(string.Join(",\n", r.tree.ConvertAll(J).ToArray())).Append("],\n");
            sb.Append("\"human\":[").Append(string.Join(",", r.human.ConvertAll(h => "{\"human\":" + S(h.human) + ",\"bone\":" + S(h.bone) + "}").ToArray())).Append("],\n");
            sb.Append("\"armStretch\":").Append(F(r.armStretch)).Append(",\"legStretch\":").Append(F(r.legStretch))
              .Append(",\"upperArmTwist\":").Append(F(r.upperArmTwist)).Append(",\"lowerArmTwist\":").Append(F(r.lowerArmTwist))
              .Append(",\"upperLegTwist\":").Append(F(r.upperLegTwist)).Append(",\"lowerLegTwist\":").Append(F(r.lowerLegTwist))
              .Append(",\"feetSpacing\":").Append(F(r.feetSpacing)).Append(",\"hasTranslationDoF\":").Append(r.hasTranslationDoF ? "true" : "false").Append(",\n");
            sb.Append("\"weaponParent\":").Append(S(r.weaponParent)).Append(",\"weaponPos\":").Append(J(r.weaponPos))
              .Append(",\"weaponRot\":").Append(J(r.weaponRot)).Append(",\"weaponAxis\":").Append(J(r.weaponAxis)).Append("\n}\n");
            return sb.ToString();
        }

        internal static void Dump(Player p, GameObject weapon, Vector3 weaponAxis, string outDir)
        {
            if (_done) return;
            _done = true;
            try
            {
                Animator an = p.GetComponentInChildren<Animator>();
                if (an == null || an.avatar == null) return;
                HumanDescription hd = an.avatar.humanDescription;
                var rig = new Rig { root = an.transform.name };
                foreach (SkeletonBone sb in hd.skeleton)
                    rig.skeleton.Add(new Bone { name = sb.name, pos = sb.position, rot = sb.rotation, scale = sb.scale });
                foreach (HumanBone hb in hd.human)
                    rig.human.Add(new Human { human = hb.humanName, bone = hb.boneName });
                rig.armStretch = hd.armStretch; rig.legStretch = hd.legStretch;
                rig.upperArmTwist = hd.upperArmTwist; rig.lowerArmTwist = hd.lowerArmTwist;
                rig.upperLegTwist = hd.upperLegTwist; rig.lowerLegTwist = hd.lowerLegTwist;
                rig.feetSpacing = hd.feetSpacing; rig.hasTranslationDoF = hd.hasTranslationDoF;
                foreach (Transform t in an.GetComponentsInChildren<Transform>(true))
                    rig.tree.Add(new Bone { name = t.name, parent = t == an.transform ? "" : t.parent.name, pos = t.localPosition, rot = t.localRotation, scale = t.localScale });
                Transform hand = an.GetBoneTransform(HumanBodyBones.RightHand);
                if (weapon != null && hand != null)
                {
                    rig.weaponParent = weapon.transform.parent != null ? weapon.transform.parent.name : "";
                    rig.weaponPos = hand.InverseTransformPoint(weapon.transform.position);
                    rig.weaponRot = Quaternion.Inverse(hand.rotation) * weapon.transform.rotation;
                    rig.weaponAxis = weaponAxis;
                }
                string path = Path.Combine(outDir, "vanilla_rig.json");
                File.WriteAllText(path, ToJson(rig));
                Plugin.Log.LogInfo($"[Everheim/録画] RIGDUMP wrote {path} skeleton={rig.skeleton.Count} human={rig.human.Count} tree={rig.tree.Count} weaponParent={rig.weaponParent}");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/録画] RIGDUMP failed: {e.Message}"); }
        }
    }
}
