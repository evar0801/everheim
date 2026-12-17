// 値の試験 ShaderFixCheck（足し方は tools/offline_check/README.md の「値の試験の足し方」）
using System; using System.Collections.Generic; using System.Linq; using System.Reflection;
static partial class ValueCheck {
  // ShaderFixRules（351_ShaderFix・2026-11-30）: Mac で描けないシェーダーの見分けと、差し替え先。
  // パスの並びは、Unity 6000.0.75f1 を GL で動かして mod の束と同梱のシェーダーを読ませた出力から写した（表の期待値は手で書いた）。
  static void ShaderFixCheck(Assembly everheim){
    var rules = everheim.GetType("Everheim.ShaderFixRules");
    var judge = rules.GetMethod("Judge"); var plan = rules.GetMethod("PlanFor"); var role = rules.GetMethod("Role"); var skip = rules.GetMethod("Skip");
    string J(string name, bool sup, bool metal, params string[] modes) => judge.Invoke(null, new object[]{ name, sup, modes, metal }).ToString();
    string[] error = { "", "DepthNormalsOnly", "DepthOnly" }, vertex = { "Vertex", "VertexLM", "SHADOWCASTER" };
    string[] diffuse = { "FORWARDBASE", "FORWARDADD", "DEFERRED" }, diffuseMeta = { "FORWARDBASE", "FORWARDADD", "DEFERRED", "META" };
    string[] std = { "FORWARDBASE", "FORWARDADD", "SHADOWCASTER", "DEFERRED" }, particle = { "GRABPASS", "SHADOWCASTER", "" }, one = { "" };
    string[] surf = { "FORWARDBASE", "FORWARDADD", "DEFERRED", "SHADOWCASTER" }, lux = { "Vertex", "SHADOWCASTER" }, vtrans = { "Vertex", "VertexLM" };
    int bad = 0;
    void Eq(string what, string got, string want){ if (got != want){ bad++; System.Console.WriteLine($"  ShaderFix 食い違い: {what} = {got}（期待 {want}）"); } }
    // 描けない物（Mac で測った3つの落ち方と、動かない物）
    Eq("Standard が VertexLit に落ちた", J("Standard", true, true, vertex), "Vertex");
    Eq("粒子が VertexLit に落ちた", J("Particles/Standard Unlit", true, true, vertex), "Vertex");
    Eq("両面が VertexLit に落ちた（古い Unity の4パス）", J("Standard Double Sided", true, true, "Vertex", "VertexLM", "VertexLMRGBM", "SHADOWCASTER"), "Vertex");
    Eq("Legacy の透けがエラーに落ちた", J("Legacy Shaders/Transparent/Bumped Diffuse", true, true, error), "Error");
    Eq("SpeedTree8 がエラーに落ちた", J("Nature/SpeedTree8", true, true, error), "Error");
    Eq("ASE が Diffuse に落ちた", J("ASE/ASE_Standart", true, true, diffuseMeta), "Diffuse");
    Eq("ASE が Diffuse に落ちた（META なし）", J("ASE/ASE_Standart", true, true, diffuse), "Diffuse");
    Eq("溶岩が Diffuse に落ちた", J("NatureManufacture Shaders/Lava/Standard Metalic Lava", true, true, diffuse), "Diffuse");
    Eq("Bumped Diffuse（Mac）", J("Legacy Shaders/Bumped Diffuse", true, true, diffuse), "Diffuse");
    Eq("予備の無い物", J("Custom/Creature", false, true, error), "Dead");
    // 描ける物は触らない（負の対照）
    Eq("本物の Standard", J("Standard", true, true, std), "Ok");
    Eq("本物の粒子", J("Particles/Standard Unlit", true, true, particle), "Ok");
    Eq("本物の Legacy の粒子", J("Legacy Shaders/Particles/Additive", true, true, one), "Ok");
    Eq("VertexLit そのもの", J("Legacy Shaders/VertexLit", true, true, vertex), "Ok");
    Eq("Transparent/VertexLit そのもの", J("Legacy Shaders/Transparent/VertexLit", true, true, vtrans), "Ok");
    Eq("Lux の粒子（本来 Vertex）", J("Lux Lit Particles/ Bumped", true, true, lux), "Ok");
    Eq("Diffuse そのもの", J("Legacy Shaders/Diffuse", true, true, diffuse), "Ok");
    foreach (string g in new[]{ "Custom/Bonemass", "Custom/WaterMask", "Custom/Blob", "Custom/Yggdrasil", "Custom/Rug", "Custom/InteriorSide", "Valheim/Snow Mesh", "Custom/Player" })
      Eq("ゲームの物（Diffuse と同じ並び）" + g, J(g, true, true, diffuse), "Ok");
    Eq("本物の ASE（Windows の Vulkan）", J("ASE/ASE_Standart", true, false, surf), "Ok");
    Eq("本物の Bumped Diffuse（Windows の Vulkan）", J("Legacy Shaders/Bumped Diffuse", true, false, diffuse), "Ok");
    Eq("内部用は触らない", J("Hidden/TerrainEngine/HeightBlitCopy", false, true, error), "Ok");
    Eq("パスが読めない", J("Standard", true, true), "Ok");
    Expect("ShaderFix 見分けの食い違い（29 通り）", bad, 0);

    // 差し替え先: 先頭の候補と種類
    bad = 0;
    (string kind, string[] chain, bool ab, bool fe) Pl(string name, params string[] kw){
      object p = plan.Invoke(null, new object[]{ name, kw }); var t = p.GetType();
      return (t.GetField("Kind").GetValue(p).ToString(), (string[])t.GetField("Chain").GetValue(p) ?? new string[0], (bool)t.GetField("ToAlphaBlend").GetValue(p), (bool)t.GetField("ForceEmission").GetValue(p)); }
    string First(string name, params string[] kw) => Pl(name, kw).chain.FirstOrDefault() ?? "";
    Eq("Standard", First("Standard"), "Standard");
    Eq("両面 不透明", First("Standard Double Sided", "_NORMALMAP"), "Standard TwoSided");
    Eq("両面 切り抜き", First("Standard Double Sided", "_ALPHATEST_ON"), "Standard TwoSided");
    Eq("両面 透け（TwoSided に透けの変種が無い）", First("Standard Double Sided", "_ALPHABLEND_ON"), "Standard");
    Eq("鏡面 不透明", First("Standard (Specular setup)", "_NORMALMAP"), "Standard (Specular setup)");
    Eq("鏡面 切り抜き（変種が無い）", First("Standard (Specular setup)", "_ALPHATEST_ON"), "Standard");
    Eq("鏡面 透け（変種が無い）", First("Standard (Specular setup)", "_ALPHAPREMULTIPLY_ON"), "Standard");
    Eq("Autodesk", First("Autodesk Interactive"), "Standard");
    Eq("粒子 ふつう", First("Particles/Standard Unlit", "_ALPHABLEND_ON"), "Particles/Standard Unlit");
    Eq("粒子 光り（Unlit に光りの変種が無い）", First("Particles/Standard Unlit", "_ALPHABLEND_ON", "_EMISSION"), "Particles/Standard Unlit2");
    Eq("粒子 切り抜き", First("Particles/Standard Unlit", "_ALPHATEST_ON"), "Particles/Standard Unlit2");
    Eq("粒子 切り抜きは光りとセット", Pl("Particles/Standard Unlit", "_ALPHATEST_ON").fe ? "y" : "n", "y");
    Eq("粒子 乗算済みはアルファへ", Pl("Particles/Standard Unlit", "_ALPHAPREMULTIPLY_ON").ab ? "y" : "n", "y");
    Eq("粒子 ふつうは寄せない", Pl("Particles/Standard Unlit", "_ALPHABLEND_ON").ab ? "y" : "n", "n");
    Eq("粒子 Surface", First("Particles/Standard Surface", "_ALPHABLEND_ON"), "Particles/Standard Surface2");
    Eq("Legacy 透け", Pl("Legacy Shaders/Transparent/Bumped Diffuse").kind, "Transparent");
    Eq("Legacy 切り抜き", Pl("Legacy Shaders/Transparent/Cutout/Bumped Specular").kind, "Cutout");
    Eq("Legacy 法線つき", Pl("Legacy Shaders/Bumped Diffuse").kind, "Opaque");
    Eq("Legacy 粒子 加算", First("Mobile/Particles/Additive"), "Mobile/Particles/Additive");
    Eq("Legacy 粒子 加算 2つ目", Pl("Mobile/Particles/Additive").chain[1], "Legacy Shaders/Particles/Additive");
    Eq("重ねる方（Alpha Blended Intensify）", Pl("Particles/Alpha Blended Intensify").kind, "Alpha");
    Eq("鎧の絵の入れ物は同じ欄を持つ本物へ", string.Join("|", Pl("Custom/BODYMAT").chain), "Custom/Player");
    Eq("Wizardry の Standard（予備も束の中の写し＝ピンク）", J("Standard", true, true, error), "Error");
    Eq("Wizardry の両面（同じ）", J("Standard Double Sided", true, true, error), "Error");
    Eq("鎧の入れ物がエラーに落ちた", J("Custom/BODYMAT", true, true, error), "Error");
    Eq("鎧の絵の入れ物は触らない（HTD）", Pl("Custom/ArmorMatShader").kind, "Keep");
    Eq("鎧の体の ASE（粒子ではない）", Pl("ASE/ASE_StandartInnerGlow").kind, "Opaque");
    Eq("ゲームの物は同じ名前が先", First("Custom/InteriorSide"), "Custom/InteriorSide");
    Eq("ゆがみは消す", Pl("GAPH Custom Shader/Distortion Effect").chain[1], "Unlit/Invis");
    Eq("EpicLoot の Metal のゆがみがあれば使う", First("Hovl/Particles/Distortion"), "Hovl/Particles/Distortion");
    Eq("文字は Standard にしない", Pl("TextMeshPro/Distance Field").chain.Contains("Standard") ? "y" : "n", "n");
    Eq("SpeedTree は切り抜き", Pl("Nature/SpeedTree8").kind, "Cutout");
    Eq("煙は重ねる", Pl("NatureManufacture Shaders/Lava/Vulcano Smoke").kind, "Alpha");
    Expect("ShaderFix 差し替え先の食い違い（33 通り）", bad, 0);

    // 欄の役
    bad = 0;
    foreach (var kv in new Dictionary<string, string>{
      {"_MainTex","main"},{"_Albedo","main"},{"_TopAlbedo_Sm","main"},{"_ColdLavaAlbedo_SM","main"},{"_ParticleTexture","main"},{"_MainTexture","main"},{"_BottomTex","main"},
      {"_BumpMap","bump"},{"_NormalMap","bump"},{"_Normal","bump"},{"_NormalTex","bump"},{"_Bump","bump"},{"_ColdLavaNormal","bump"},
      {"_EmissionMap","emis"},{"_EmissiveTex","emis"},{"_SructureGlowTexture","emis"},
      {"_MetallicGlossMap",""},{"_SmoothnessMap",""},{"_OcclusionMap",""},{"_Noise",""},{"_Mask",""},{"_DetailNormalMap",""},{"_DetailAlbedoMap",""},{"_InnerGlowMask",""},
      {"_BottomMetalicRAmbientOcclusionGEmissionA",""},{"_ColdLavaMT_AO_H_EM",""},{"_LavaNoiseR",""},{"_DispTex",""},{"_ParallaxMap",""} })
      Eq("欄 " + kv.Key, (string)role.Invoke(null, new object[]{ kv.Key }), kv.Value);
    Expect("ShaderFix 欄の役の食い違い（29 通り）", bad, 0);

    // 光りの強さ（Wizardry の材質の値: Deathcap は切り替え入り 0.4・DevilsTongue は切・WizardButter は 0.79）
    bad = 0;
    var glow = rules.GetMethod("Glow");
    void Gl(string what, bool has, float max, float sw, float mul, float want){ float got = (float)glow.Invoke(null, new object[]{ has, max, sw, mul }); if (Math.Abs(got - want) > 0.0001f){ bad++; System.Console.WriteLine($"  ShaderFix 光り: {what} = {got}（期待 {want}）"); } }
    Gl("Deathcap", true, 1f, 1f, 0.4f, 0.4f); Gl("DevilsTongue（切）", true, 0f, 0f, 0f, 0f); Gl("切で色だけある", true, 1f, 0f, 1f, 0f);
    Gl("WizardButter", true, 1f, 1f, 0.79f, 0.79f); Gl("切り替えも強さも無い", true, 1f, -1f, -1f, 1f); Gl("色が黒", true, 0f, -1f, -1f, 0f); Gl("色の欄が無い", false, 1f, -1f, -1f, 1f);
    Expect("ShaderFix 光りの強さの食い違い（7 通り）", bad, 0);

    // Direct3D・サーバー（画面なし）では何もしない。Mac では見る
    var apply = everheim.GetType("Everheim.ShaderFixApply"); var sd = apply.GetMethod("SkipDevice");
    var dt = sd.GetParameters()[0].ParameterType;
    bool S(string d) => (bool)sd.Invoke(null, new[]{ Enum.Parse(dt, d) });
    Expect("ShaderFix Direct3D11・12・画面なしでは見ない", (S("Direct3D11") && S("Direct3D12") && S("Null")) ? 1 : 0, 1);
    Expect("ShaderFix Metal では見る", S("Metal") ? 1 : 0, 0);
    Expect("ShaderFix 内部用・仮の物を飛ばす", ((bool)skip.Invoke(null, new object[]{ "Hidden/X" }) && (bool)skip.Invoke(null, new object[]{ "JVLmock_Standard" }) && !(bool)skip.Invoke(null, new object[]{ "Standard" })) ? 1 : 0, 1);
  }
}
