// 兜割（プレイヤー・戦斧の空中の叩きつけ）: 空中で膝を抱えて跳び上がり → 両手で戦斧を頭の後ろまで振りかぶる → 頂点で溜める →
// 体ごと前へ叩き下ろす → 着地で腰を落として踏ん張る → 構えへ戻す（2026-11-14 作者「バッシュと違って押し出すだけじゃないからね」）。
// v4（同日 作者「振りが速すぎ。もっと重いものを振っている感じを出して。」）: 頂点で斧に引かれて沈む・振り出しはゆっくりで終わり際だけ速い・当てた後に深く沈んで小さく跳ね返る・戻りをゆっくり。当たり 0.40 → 0.52 秒、全体 1.50 → 1.93 秒（中身 1.35 ÷ 0.7）。
// v3（同日・GIF を全コマ数で見て直した）: 踏ん張りで刃が 0.22m 潜っていた → 握りを 0.25m 上げた。入りと戻りで左手が柄から 0.23〜0.34m 離れていた → 握りを体の中心へ寄せた。
// v2（同日 作者「なんか躍動感が足りなくない？まず肩に斧を背負い、体をもう少しそらして両手を伸ばして叩きつける！」）: 右肩に担ぐ段を足し、反りを -17° → -32°、当てる所で腕を伸ばしきる。
// 手本は作者が選んだ Quaternius「Universal Animation Library 2」の Sword_GroundPound の見る画面だけ。有料版のクリップは使わず、骨の動きはこの表で一から組んだ。
//
// 時間の決め方: ゲームの重力 -20・跳躍の初速 8（Player プレハブ）で、跳んでから着地まで約 0.8 秒。空中で押してから着地まで 0.4〜0.7 秒しかないので、
//   当たり（OnAttackTrigger）は 0.40 秒、着地の踏ん張りは 0.52 秒に置く。
// 🔴 差し込み先のステート（Shovel 1）は長さ × 0.7 で Movement へ抜け始める（固定 0.25 秒）。見せたい中身は 1.05 秒までで、
//   その後ろを 1.50 秒まで最後の姿勢で伸ばす（1.05 ÷ 0.7 = 1.50）。
//
// 列: 時刻, 腰の高さ, 腰の前後, 前傾(度・+で前), ひねり(度・+で右肩が後ろ), 頭(度・+で下を向く),
//     握り x, y, z（右手の位置・足元が原点・+Z が前・+X が右）, 柄の仰角(度・0=前・90=真上・180=真後ろ),
//     左足首 y, z, 右足首 y, z, 足の幅（片側の x）
// 刃は「柄を仰角の方向へ回したときに先に進む側」を向く（振りの向きに刃が立つ）。左手は柄の握りの 0.22m 後ろ（石突きの側）。
// 足首の高さは立っているときで 0.16（足の骨の位置）。
float hitAt = 0.52f;
float contentEnd = 1.35f, total = 1.93f;
string srcPath = PlayerPuppet.ClipFolder + "/kabutowari.anim";
string bakedPath = PlayerPuppet.OutFolder + "/everheim_kabutowari.anim";
//                 t     腰y    腰z   前傾  ひねり 頭    握x   握y   握z    仰角  左y   左z    右y   右z    幅
float[][] K = {
    new float[] { 0.00f, 0.97f, 0.00f,   5f,   0f,  0f, 0.06f, 1.15f, 0.30f,  70f, 0.26f, 0.06f, 0.24f,-0.02f, 0.12f },  // 入り（跳んでいる最中・戦斧は胸の前）
    new float[] { 0.16f, 1.00f, 0.00f,  -8f, -12f,  2f, 0.20f, 1.45f, 0.18f, 215f, 0.50f,-0.08f, 0.55f,-0.16f, 0.12f },  // 膝を抱えて跳び上がりながら、斧を右肩に担ぐ
    new float[] { 0.30f, 1.02f,-0.04f, -28f,   0f, 12f, 0.06f, 1.92f,-0.04f, 225f, 0.60f,-0.18f, 0.64f,-0.24f, 0.12f },  // 体を大きく反らして頭の上へ振りかぶる
    new float[] { 0.40f, 1.01f,-0.05f, -33f,   0f, 14f, 0.06f, 1.86f,-0.13f, 238f, 0.62f,-0.20f, 0.66f,-0.26f, 0.12f },  // 頂点の溜め（斧の重さに引かれて手が少し沈む）
    new float[] { 0.44f, 1.01f,-0.04f, -26f,   0f, 12f, 0.06f, 1.92f,-0.06f, 215f, 0.60f,-0.18f, 0.64f,-0.24f, 0.12f },  // 振り出し（重いので最初はゆっくり）
    new float[] { 0.47f, 1.01f,-0.02f, -10f,   0f,  6f, 0.06f, 2.04f, 0.10f, 150f, 0.54f,-0.12f, 0.58f,-0.18f, 0.12f },  // 頭の上を回し始める（加速）
    new float[] { 0.495f,0.98f, 0.00f,  14f,   0f, -6f, 0.06f, 1.95f, 0.50f,  60f, 0.42f,-0.05f, 0.45f,-0.11f, 0.13f },  // さらに加速
    new float[] { 0.52f, 0.92f,-0.04f,  48f,   0f,-24f, 0.05f, 1.08f, 1.00f, -40f, 0.22f, 0.10f, 0.24f,-0.05f, 0.15f },  // 当てる（一気に振り下ろし、体ごと前へ）
    new float[] { 0.555f,0.72f,-0.08f,  50f,   0f,-23f, 0.05f, 1.10f, 0.97f, -37f, 0.18f, 0.15f, 0.18f,-0.12f, 0.18f },  // 刃が地面に食い込んだまま体が落ちてくる
    new float[] { 0.60f, 0.58f,-0.12f,  52f,   0f,-22f, 0.05f, 1.13f, 0.94f, -34f, 0.16f, 0.20f, 0.16f,-0.20f, 0.21f },  // 斧に持っていかれて深く沈む（刃が地面）
    new float[] { 0.68f, 0.63f,-0.11f,  46f,   0f,-20f, 0.05f, 1.06f, 0.90f, -27f, 0.16f, 0.20f, 0.16f,-0.20f, 0.21f },  // 小さく跳ね返る（刃が地面から少し浮く）
    new float[] { 0.95f, 0.64f,-0.10f,  44f,   0f,-19f, 0.05f, 1.05f, 0.90f, -28f, 0.16f, 0.20f, 0.16f,-0.20f, 0.21f },  // 踏ん張ったまま止まる（重さ）
    new float[] { 1.15f, 0.80f,-0.05f,  22f,   0f,-10f, 0.06f, 1.02f, 0.62f,  10f, 0.16f, 0.12f, 0.16f,-0.12f, 0.16f },  // 腰を上げながら斧を引き起こす（左手を柄の上側へ持ち替える）
    new float[] { 1.35f, 0.94f, 0.00f,   8f,   0f, -4f, 0.06f, 1.08f, 0.30f,  55f, 0.16f, 0.08f, 0.16f,-0.08f, 0.13f },  // 構えへ戻す
};

PlayerPuppet.Build();
var puppet = UnityEngine.GameObject.Find(PlayerPuppet.RootName);
if (puppet == null) return "no puppet";
UnityEditor.AssetDatabase.DeleteAsset(bakedPath);
var clip = DefPuppet.NewClip(puppet, srcPath, PlayerPuppet.CtrlPath);
if (clip == null) return "no clip";
var av = UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.Avatar>(PlayerPuppet.AvatarPath);
var h2b = new System.Collections.Generic.Dictionary<string, string>();
foreach (var hb in av.humanDescription.human) h2b[hb.humanName] = hb.boneName;
var map = new System.Collections.Generic.Dictionary<string, UnityEngine.Transform>();
var bones = new System.Collections.Generic.List<UnityEngine.Transform>();
foreach (var t in puppet.GetComponentsInChildren<UnityEngine.Transform>())
    if (!t.name.StartsWith("_bone") && t != puppet.transform) { if (!map.ContainsKey(t.name)) map[t.name] = t; bones.Add(t); }
var restP = new UnityEngine.Vector3[bones.Count]; var restR = new UnityEngine.Quaternion[bones.Count];
for (int i = 0; i < bones.Count; i++) { restP[i] = bones[i].localPosition; restR[i] = bones[i].localRotation; }
var hips = DefPuppet.Hips(puppet, av);
System.Func<string, UnityEngine.Transform> B = n => map[h2b[n]];
var rUp = B("RightUpperArm"); var rLo = B("RightLowerArm"); var rHand = B("RightHand");
var lUp = B("LeftUpperArm"); var lLo = B("LeftLowerArm"); var lHand = B("LeftHand");
var sp1 = B("Spine"); var sp2 = B("Chest"); var sp3 = B("UpperChest"); var head = B("Head");
var X = UnityEngine.Vector3.right; var Y = UnityEngine.Vector3.up; var Wd = UnityEngine.Space.World;
var restHips = hips.position;
var footRest = new System.Collections.Generic.Dictionary<string, UnityEngine.Quaternion>();
foreach (var s in new[] { "Left", "Right" }) footRest[s] = B(s + "Foot").rotation;
var qAttachInv = UnityEngine.Quaternion.Inverse(PlayerPuppet.AttachLocalRot);

System.Action<UnityEngine.Transform, UnityEngine.Transform, UnityEngine.Vector3> Aim = (bone, child, want) =>
    bone.rotation = UnityEngine.Quaternion.FromToRotation(child.position - bone.position, want) * bone.rotation;
// 2本の骨（上・下）の先を目標へ。pole は曲がる側の向き。届かなければ伸ばして目標の方へ向ける。戻り値は届かなかった長さ
System.Func<UnityEngine.Transform, UnityEngine.Transform, UnityEngine.Transform, UnityEngine.Vector3, UnityEngine.Vector3, float> Two = (up, lo, tip, tgt, poleDir) =>
{
    float a = (lo.position - up.position).magnitude, b = (tip.position - lo.position).magnitude;
    var sp = up.position; float full = (tgt - sp).magnitude;
    float d = UnityEngine.Mathf.Clamp(full, 0.01f, a + b - 0.001f);
    var dir = (tgt - sp).normalized;
    float along = (a * a - b * b + d * d) / (2f * d);
    float h = UnityEngine.Mathf.Sqrt(UnityEngine.Mathf.Max(a * a - along * along, 0f));
    var pole = poleDir - UnityEngine.Vector3.Dot(poleDir, dir) * dir;
    var mid = sp + dir * along + pole.normalized * h;
    Aim(up, lo, mid - sp);
    Aim(lo, tip, (sp + dir * d) - lo.position);
    return UnityEngine.Mathf.Max(0f, full - (a + b));
};

var sb = new System.Text.StringBuilder();
float worstReach = 0f; float minHead = 99f;
System.Action<float[], float> Pose = (k, tm) =>
{
    for (int i = 0; i < bones.Count; i++) { bones[i].localPosition = restP[i]; bones[i].localRotation = restR[i]; }
    // ① 腰の高さ・前後
    hips.position = new UnityEngine.Vector3(restHips.x, k[1], restHips.z + k[2]);
    // ①' 腰ごと傾ける（人型の筋肉は背骨の曲がりに上限があり、背骨だけでは反り・前傾が削られる。体の根元の向きは削られない）
    hips.Rotate(X, k[3] * 0.45f, Wd);
    // ② 背骨のひねりと前傾・頭
    sp1.Rotate(Y, k[4] * 0.40f, Wd); sp2.Rotate(Y, k[4] * 0.30f, Wd); sp3.Rotate(Y, k[4] * 0.30f, Wd);
    sp1.Rotate(X, k[3] * 0.40f, Wd); sp2.Rotate(X, k[3] * 0.35f, Wd); sp3.Rotate(X, k[3] * 0.25f, Wd);
    head.Rotate(X, k[5], Wd);
    // ③ 戦斧の向き（柄 D・刃 E）と両手
    float th = k[9] * UnityEngine.Mathf.Deg2Rad;
    var D = new UnityEngine.Vector3(0f, UnityEngine.Mathf.Sin(th), UnityEngine.Mathf.Cos(th));
    var E = new UnityEngine.Vector3(0f, -UnityEngine.Mathf.Cos(th), UnityEngine.Mathf.Sin(th));
    var grip = new UnityEngine.Vector3(k[6], k[7], k[8]);
    // 左手: 柄が前上を向く構え（仰角 0〜100°）では柄の上側（刃の側）を 0.30m 先で、振りかぶり・叩きつけでは石突きの側を 0.22m 後ろで握る。
    //   構えで石突きの側を握らせると腕が届かず、左手が柄から 0.5m 離れた（v3 の GIF を全コマ数えて見つけた）。持ち替えの間は柄の上を滑る
    float loff = (k[9] > 0f && k[9] < 100f) ? 0.30f : -0.22f;
    var lgrip = grip + D * loff;
    float u = UnityEngine.Mathf.Clamp01((k[7] - 1.2f) / 0.6f);   // 手が高いほど肘は前・外へ、低いほど外・下へ
    float r1 = Two(rUp, rLo, rHand, grip, new UnityEngine.Vector3(1f, -0.5f + 0.5f * u, 0.6f * u));
    float r2 = Two(lUp, lLo, lHand, lgrip, new UnityEngine.Vector3(-1f, -0.5f + 0.5f * u, 0.6f * u));
    var qAxe = UnityEngine.Quaternion.LookRotation(D, UnityEngine.Vector3.Cross(D, E));
    rHand.rotation = qAxe * qAttachInv;
    lHand.rotation = qAxe * qAttachInv;
    // ④ 脚（足首を目標へ・膝は前）。浮いている足はつま先を下げる
    foreach (var s in new[] { "Left", "Right" })
    {
        bool left = s == "Left";
        var tgt = new UnityEngine.Vector3(left ? -k[14] : k[14], left ? k[10] : k[12], left ? k[11] : k[13]);
        float r3 = Two(B(s + "UpperLeg"), B(s + "LowerLeg"), B(s + "Foot"), tgt, UnityEngine.Vector3.forward);
        float lift = UnityEngine.Mathf.Clamp01((tgt.y - 0.18f) / 0.30f);
        B(s + "Foot").rotation = UnityEngine.Quaternion.AngleAxis(40f * lift, X) * footRest[s];
        worstReach = UnityEngine.Mathf.Max(worstReach, r3);
    }
    worstReach = UnityEngine.Mathf.Max(worstReach, UnityEngine.Mathf.Max(r1, r2));
    var bladeTip = grip + D * PlayerPuppet.GripToHead + E * PlayerPuppet.BladeOut;
    minHead = UnityEngine.Mathf.Min(minHead, grip.y + D.y * PlayerPuppet.GripToHead);
    sb.Append("t=").Append(tm.ToString("0.00")).Append(" grip=").Append(rHand.position.ToString("F2"))
      .Append(" axeHead=").Append((grip + D * PlayerPuppet.GripToHead).ToString("F2")).Append(" edge=").Append(bladeTip.ToString("F2"))
      .Append(" reach-miss=").Append(UnityEngine.Mathf.Max(r1, r2).ToString("0.00")).Append("\n");
};
foreach (var k in K) { Pose(k, k[0]); DefPuppet.Record(puppet, clip, k[0], hips); }
Pose(K[K.Length - 1], total); DefPuppet.Record(puppet, clip, total, hips);   // 抜け始め（1.05 秒）から後ろは構えのまま
for (int i = 0; i < bones.Count; i++) { bones[i].localPosition = restP[i]; bones[i].localRotation = restR[i]; }
UnityEditor.AssetDatabase.SaveAssets();

string baked = BossBake.Bake(puppet, av, clip, hitAt, PlayerPuppet.OutFolder);
if (baked == null) return sb.Append("bake failed").ToString();
var bc = UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.AnimationClip>(baked);
// 1コマだけ飛ぶ値を消す（前後3コマの真ん中の値）。手首のねじれが可動域の端に来ると、焼き直しの解が1コマおきに裏返り、
// 刃が -0.10m と 0.62m を行き来してチラついた（v4 の GIF を数えて見つけた）。指は下で定数に置き直すので触らない
int smoothed = 0;
foreach (var bd in UnityEditor.AnimationUtility.GetCurveBindings(bc))
{
    var cu = UnityEditor.AnimationUtility.GetEditorCurve(bc, bd);
    if (cu == null || cu.length < 3) continue;
    var ks = cu.keys; var vs = new float[ks.Length];
    for (int i = 0; i < ks.Length; i++) vs[i] = ks[i].value;
    bool ch = false;
    for (int i = 1; i < ks.Length - 1; i++)
    {
        float a0 = vs[i - 1], a1 = vs[i], a2 = vs[i + 1];
        float med = UnityEngine.Mathf.Max(UnityEngine.Mathf.Min(a0, a1), UnityEngine.Mathf.Min(UnityEngine.Mathf.Max(a0, a1), a2));
        if (UnityEngine.Mathf.Abs(med - a1) > 1e-5f) { ks[i].value = med; ch = true; }
    }
    if (!ch) continue;
    cu.keys = ks;
    for (int i = 0; i < cu.length; i++) cu.SmoothTangents(i, 0f);
    UnityEditor.AnimationUtility.SetEditorCurve(bc, bd, cu);
    smoothed++;
}
sb.Append("smoothed curves=").Append(smoothed).Append(" | ");
// 指を握る（焼いた姿勢は T ポーズの開いた手のまま。柄を握る形にする）。値は筋肉の値（-1 で曲げきり）
foreach (var side in new[] { "LeftHand", "RightHand" })
{
    foreach (var f in new[] { "Index", "Middle", "Ring", "Little" })
        for (int j = 1; j <= 3; j++)
            UnityEditor.AnimationUtility.SetEditorCurve(bc, UnityEditor.EditorCurveBinding.FloatCurve("", typeof(UnityEngine.Animator), side + "." + f + "." + j + " Stretched"),
                UnityEngine.AnimationCurve.Constant(0f, total, j == 1 ? -0.55f : -0.75f));
    UnityEditor.AnimationUtility.SetEditorCurve(bc, UnityEditor.EditorCurveBinding.FloatCurve("", typeof(UnityEngine.Animator), side + ".Thumb.1 Stretched"), UnityEngine.AnimationCurve.Constant(0f, total, 0.2f));
    UnityEditor.AnimationUtility.SetEditorCurve(bc, UnityEditor.EditorCurveBinding.FloatCurve("", typeof(UnityEngine.Animator), side + ".Thumb.2 Stretched"), UnityEngine.AnimationCurve.Constant(0f, total, -0.4f));
    UnityEditor.AnimationUtility.SetEditorCurve(bc, UnityEditor.EditorCurveBinding.FloatCurve("", typeof(UnityEngine.Animator), side + ".Thumb.3 Stretched"), UnityEngine.AnimationCurve.Constant(0f, total, -0.4f));
}
// 合図（ゲームでは .pmotion の events が上書きする。ここは Unity の中で見るとき用に同じ値）
UnityEditor.AnimationUtility.SetAnimationEvents(bc, new[] {
    new UnityEngine.AnimationEvent { functionName = "TrailOn", time = 0.42f },
    new UnityEngine.AnimationEvent { functionName = "OnAttackTrigger", time = hitAt },
    new UnityEngine.AnimationEvent { functionName = "TrailOff", time = 0.62f },
});
UnityEditor.EditorUtility.SetDirty(bc);
UnityEditor.AssetDatabase.SaveAssets();
sb.Append("reach-miss(max)=").Append(worstReach.ToString("0.00")).Append(" axeHead-min-y=").Append(minHead.ToString("0.00")).Append("\n");
sb.Append("baked len=").Append(bc.length.ToString("0.00")).Append(" human=").Append(bc.humanMotion).Append(" path=").Append(baked);
foreach (var e in UnityEditor.AnimationUtility.GetAnimationEvents(bc)) sb.Append(" ").Append(e.functionName).Append("@").Append(e.time.ToString("0.00"));
return sb.ToString();
