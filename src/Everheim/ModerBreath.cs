using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// **モデル（Dragon）の息吹の見た目を、外から置いた画像で差し替える**（2026-10-21・task3）。
    ///
    /// ゲームのデータを UnityPy で読んで確かめた土台（`docs/research/moder_breath_assets.md` §1）:
    ///   ・地上のブレス `dragon_coldbreath` は、攻撃の `m_trailStartEffect` で `vfx_dragon_coldbreath` を出す。
    ///     見た目の本体は子 `clouds` の素材 `dragon_coldbreath`（シェーダ `Particles/Standard Unlit2`・
    ///     テクスチャ `water_mist` 128x128 の1枚絵。コマ送り＝UV のモジュールは切ってある）。
    ///   ・空中の散弾 `dragon_spit_shotgun` は弾 `dragon_ice_projectile` を 16発撃つ。弾の光る粒は
    ///     子 `flames`・`sparcs_world` の素材 `cold_sparcs`（テクスチャ無し）。撃ち出しの `vfx_ColdBall_launch`
    ///     と着弾の `vfx_dragon_ice_hit` も同じ `cold_sparcs` を使う。
    ///
    /// 差し替え方:
    ///   ・素材を複製し、シェーダはゲームのまま、`mainTexture` だけを置いた画像に替える。
    ///     🔴 AssetBundle に焼かないのは、こちらの Unity で作った素材はゲームのシェーダ（`Particles/Standard Unlit2`）を
    ///        持てないため。テクスチャだけなら Editor を通さずに `ImageConversion.LoadImage` で読める。
    ///   ・画像がコマ送り（例 8x8）なら、粒の `textureSheetAnimation` を点けて一生のうちに1巡させる。
    ///   ・見た目はどの端末も手元で作る（`EffectList.Create` も弾の `Awake` も各端末で走る）ので、
    ///     どの見た目にするかはネットワークの時刻で選び、全員が同じものを見る（Mode = rotate）。
    ///
    /// 画像の置き場: `BepInEx/config/Everheim/breath/`（Folder）。`<名前>.png` と、任意で同じ名前の `.txt`:
    ///   tiles = 8x8        コマ送りの列x行（既定 1x1）
    ///   use   = breath     breath（地上のブレス）／ice（空中の散弾）／both（既定）
    ///   tint  = 0.8,0.9,1.2,1  素材の色に掛ける（HDR 可）。省略ならゲームの色のまま
    /// </summary>
    internal static class ModerBreathConfig
    {
        public const string Section = "99_ModerBreath";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Folder;
        public static ConfigEntry<string> Mode;
        public static ConfigEntry<string> Fixed;
        public static ConfigEntry<float> RotateSeconds;
        public static ConfigEntry<bool> IncludeVanilla;
        public static ConfigEntry<bool> SelfTest;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "モデルの息吹の見た目を、Folder に置いた画像で差し替える。画像が1枚も無ければ何もしない。");
            Folder = config.Bind(Section, "Folder", "Everheim/breath",
                "画像（.png と任意の .txt）を置く場所。BepInEx の config フォルダからの相対（絶対パスも可）。");
            Mode = config.Bind(Section, "Mode", "rotate",
                "rotate＝RotateSeconds ごとに順に替える（ネットワークの時刻で選ぶので全員同じ）／fixed＝Fixed の1つだけ／vanilla＝差し替えない。");
            Fixed = config.Bind(Section, "Fixed", "",
                "Mode = fixed のときの画像の名前（拡張子なし）。");
            RotateSeconds = config.Bind(Section, "RotateSeconds", 30f,
                "Mode = rotate で見た目を替える間隔（秒）。");
            IncludeVanilla = config.Bind(Section, "IncludeVanilla", true,
                "Mode = rotate の順番にゲームのままの見た目も入れる。");
            SelfTest = config.Bind(Section, "BreathSelfTest", false,
                "🔴 検証用（🔴 名前を SelfTest にしない: verify_boot.ps1 が `SelfTest = ` の行を全部 false に書き換える）。起動時に息吹と弾を1つずつ出して差し替わるかをログに出す（MODER_BREATH_SELFTEST_END）。");
        }
    }

    internal static class ModerBreath
    {
        public const string Tag = "[Everheim/モデルの息吹] ";

        /// <summary>差し替える素材の名前（地上のブレス）。</summary>
        private static readonly HashSet<string> BreathMats = new HashSet<string> { "dragon_coldbreath" };
        /// <summary>差し替える素材の名前（空中の散弾・撃ち出し・着弾）。</summary>
        private static readonly HashSet<string> IceMats = new HashSet<string> { "cold_sparcs" };

        private const string BreathVfx = "vfx_dragon_coldbreath";
        private static readonly string[] IceVfx = { "vfx_ColdBall_launch", "vfx_dragon_ice_hit" };
        public const string IceProjectile = "dragon_ice_projectile";

        private sealed class Skin
        {
            public string Name;
            public Texture2D Tex;
            public int TilesX = 1, TilesY = 1;
            public bool Breath = true, Ice = true;
            public Color? Tint;
        }

        private static List<Skin> _skins;
        private static readonly Dictionary<string, Material> _mats = new Dictionary<string, Material>();

        private static MethodInfo _loadImage;

        /// <summary>`ImageConversion.LoadImage` を実行時に探す（csproj に ImageConversionModule の参照が無いため）。</summary>
        private static bool LoadImage(Texture2D tex, byte[] data)
        {
            if (_loadImage == null)
            {
                Type t = Type.GetType("UnityEngine.ImageConversion, UnityEngine.ImageConversionModule");
                if (t != null) _loadImage = t.GetMethod("LoadImage", new[] { typeof(Texture2D), typeof(byte[]) });
                if (_loadImage == null) throw new MissingMethodException("UnityEngine.ImageConversion.LoadImage が見つからない");
            }
            return (bool)_loadImage.Invoke(null, new object[] { tex, data });
        }

        public static string Root()
        {
            return Path.Combine(BepInEx.Paths.ConfigPath, ModerBreathConfig.Folder.Value);
        }

        private static List<Skin> Skins()
        {
            if (_skins != null) return _skins;
            _skins = new List<Skin>();
            string dir = Root();
            if (!Directory.Exists(dir))
            {
                Plugin.Log.LogInfo(Tag + $"画像の置き場が無い（{dir}）。ゲームのままの見た目で出す");
                return _skins;
            }
            var files = Directory.GetFiles(dir, "*.png");
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string png in files)
            {
                var s = new Skin { Name = Path.GetFileNameWithoutExtension(png) };
                try
                {
                    ReadSidecar(Path.ChangeExtension(png, ".txt"), s);
                    var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                    if (!LoadImage(tex, File.ReadAllBytes(png)))
                    {
                        Plugin.Log.LogWarning(Tag + $"画像を読めなかった: {png}");
                        continue;
                    }
                    // 2026-11-26: 灰色の画像は配布を縮めるため灰色＋透明の PNG（色の型 4）で置く。Unity 6 の説明は「PNG は ARGB32 に読む」だけで
                    //   灰色の扱いを書いていないので、4色の形式で読めたかをログに出し、違えば警告する（見た目が崩れたらここで分かる）
                    if (tex.format != TextureFormat.RGBA32 && tex.format != TextureFormat.ARGB32 && tex.format != TextureFormat.BGRA32)
                        Plugin.Log.LogWarning(Tag + $"画像「{s.Name}」が4色の形式で読めなかった（{tex.format}）。灰色＋透明の PNG の読み方が想定と違う");
                    tex.name = "everheim_breath_" + s.Name;
                    tex.wrapMode = TextureWrapMode.Clamp;
                    s.Tex = tex;
                    _skins.Add(s);
                    Plugin.Log.LogInfo(Tag + $"画像「{s.Name}」を読んだ {tex.width}x{tex.height} {tex.format} コマ={s.TilesX}x{s.TilesY} " +
                        $"使う所={(s.Breath && s.Ice ? "両方" : s.Breath ? "地上のブレス" : "空中の散弾")}" +
                        (s.Tint.HasValue ? $" 色={s.Tint.Value}" : ""));
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning(Tag + $"画像「{s.Name}」で失敗: {e.GetType().Name}: {e.Message}");
                }
            }
            Plugin.Log.LogInfo(Tag + $"差し替えの画像 {_skins.Count} 枚（{dir}）。Mode={ModerBreathConfig.Mode.Value}");
            return _skins;
        }

        private static void ReadSidecar(string path, Skin s)
        {
            if (!File.Exists(path)) return;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                string v = line.Substring(eq + 1).Trim();
                if (k == "tiles")
                {
                    string[] p = v.ToLowerInvariant().Split('x');
                    if (p.Length == 2)
                    {
                        s.TilesX = Math.Max(1, int.Parse(p[0], CultureInfo.InvariantCulture));
                        s.TilesY = Math.Max(1, int.Parse(p[1], CultureInfo.InvariantCulture));
                    }
                }
                else if (k == "use")
                {
                    string u = v.ToLowerInvariant();
                    s.Breath = u == "breath" || u == "both";
                    s.Ice = u == "ice" || u == "both";
                }
                else if (k == "tint")
                {
                    string[] p = v.Split(',');
                    if (p.Length >= 3)
                    {
                        float f(int i) => float.Parse(p[i].Trim(), CultureInfo.InvariantCulture);
                        s.Tint = new Color(f(0), f(1), f(2), p.Length >= 4 ? f(3) : 1f);
                    }
                }
            }
        }

        /// <summary>今の時刻で使う見た目（null＝ゲームのまま）。</summary>
        private static Skin Choose(bool ice)
        {
            string mode = (ModerBreathConfig.Mode.Value ?? "").Trim().ToLowerInvariant();
            if (mode == "vanilla") return null;
            var list = new List<Skin>();
            foreach (Skin s in Skins()) if (ice ? s.Ice : s.Breath) list.Add(s);
            if (list.Count == 0) return null;

            if (mode == "fixed")
            {
                string want = ModerBreathConfig.Fixed.Value.Trim();
                foreach (Skin s in list)
                    if (string.Equals(s.Name, want, StringComparison.OrdinalIgnoreCase)) return s;
                return null;
            }

            if (ModerBreathConfig.IncludeVanilla.Value) list.Insert(0, null);
            double t = ZNet.instance != null ? ZNet.instance.GetTimeSeconds() : Time.time;
            double span = Math.Max(1.0, ModerBreathConfig.RotateSeconds.Value);
            long i = (long)Math.Floor(t / span);
            return list[(int)(((i % list.Count) + list.Count) % list.Count)];
        }

        private static string BaseName(Material m)
        {
            string n = m.name;
            int i = n.IndexOf(" (Instance)", StringComparison.Ordinal);
            return i >= 0 ? n.Substring(0, i) : n;
        }

        private static Material MatFor(Material orig, Skin s)
        {
            string key = orig.GetInstanceID() + "|" + s.Name;
            Material m;
            if (_mats.TryGetValue(key, out m) && m != null) return m;
            m = new Material(orig) { name = BaseName(orig) + "_everheim_" + s.Name };
            m.mainTexture = s.Tex;
            if (s.Tint.HasValue && m.HasProperty("_Color")) m.color = s.Tint.Value;
            _mats[key] = m;
            return m;
        }

        /// <summary>出た物の粒の素材を、選んだ見た目に替える。替えた粒の数を返す。</summary>
        public static int Apply(GameObject go, bool ice, string why)
        {
            if (go == null || ModerBreathConfig.Enabled == null || !ModerBreathConfig.Enabled.Value) return 0;
            Skin s = Choose(ice);
            if (s == null) return 0;
            HashSet<string> targets = ice ? IceMats : BreathMats;
            int n = 0;
            var notes = new List<string>();
            foreach (var r in go.GetComponentsInChildren<ParticleSystemRenderer>(true))
            {
                Material orig = r.sharedMaterial;
                if (orig == null || !targets.Contains(BaseName(orig))) continue;
                string before = orig.mainTexture != null ? orig.mainTexture.name : "なし";
                r.sharedMaterial = MatFor(orig, s);
                var ps = r.GetComponent<ParticleSystem>();
                if (ps != null && (s.TilesX > 1 || s.TilesY > 1))
                {
                    var tsa = ps.textureSheetAnimation;
                    tsa.enabled = true;
                    tsa.mode = ParticleSystemAnimationMode.Grid;
                    tsa.numTilesX = s.TilesX;
                    tsa.numTilesY = s.TilesY;
                    tsa.animation = ParticleSystemAnimationType.WholeSheet;
                    tsa.frameOverTime = new ParticleSystem.MinMaxCurve(1f, AnimationCurve.Linear(0f, 0f, 1f, 1f));
                    tsa.cycleCount = 1;
                }
                n++;
                notes.Add($"{r.gameObject.name}: {before} → {s.Tex.name}");
            }
            if (n > 0)
                FirstN.Log("moderbreath_" + (ice ? "ice" : "breath") + "_" + s.Name, 3,
                    Tag + $"{why} {Name(go)} に「{s.Name}」を当てた（{n}個の粒: {string.Join(" / ", notes)}・コマ {s.TilesX}x{s.TilesY}）");
            return n;
        }

        private static string Name(GameObject go)
        {
            string n = go.name;
            int i = n.IndexOf("(Clone)", StringComparison.Ordinal);
            return i >= 0 ? n.Substring(0, i) : n;
        }

        public static void OnEffects(GameObject[] made)
        {
            if (made == null) return;
            foreach (GameObject go in made)
            {
                if (go == null) continue;
                string n = Name(go);
                if (n == BreathVfx) Apply(go, false, "地上のブレス");
                else if (Array.IndexOf(IceVfx, n) >= 0) Apply(go, true, "空中の散弾");
            }
        }

        /// <summary>検証用。息吹と弾を1つずつ出して、差し替わるかをログに出す。</summary>
        public static void RunSelfTest()
        {
            if (ZNetScene.instance == null) return;
            Plugin.Log.LogInfo(Tag + "自己検査を始める");
            int breath = 0, ice = 0;
            var pos = new Vector3(0f, 5000f, 0f);
            try
            {
                GameObject vfx = ZNetScene.instance.GetPrefab(BreathVfx);
                if (vfx == null) Plugin.Log.LogWarning(Tag + $"{BreathVfx} が ZNetScene に無い");
                else
                {
                    var el = new EffectList { m_effectPrefabs = new[] { new EffectList.EffectData { m_prefab = vfx, m_enabled = true } } };
                    GameObject[] made = el.Create(pos, Quaternion.identity, null, 1f, -1, ZDOID.None);
                    foreach (GameObject go in made)
                    {
                        foreach (var r in go.GetComponentsInChildren<ParticleSystemRenderer>(true))
                            if (r.sharedMaterial != null && r.sharedMaterial.name.Contains("_everheim_")) breath++;
                        UnityEngine.Object.Destroy(go);
                    }
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning(Tag + $"自己検査（地上のブレス）で失敗: {e}"); }

            try
            {
                GameObject proj = ZNetScene.instance.GetPrefab(IceProjectile);
                if (proj == null) Plugin.Log.LogWarning(Tag + $"{IceProjectile} が ZNetScene に無い");
                else
                {
                    ZNetView.m_forceDisableInit = true;
                    GameObject go;
                    try { go = UnityEngine.Object.Instantiate(proj, pos, Quaternion.identity); }
                    finally { ZNetView.m_forceDisableInit = false; }
                    foreach (var r in go.GetComponentsInChildren<ParticleSystemRenderer>(true))
                        if (r.sharedMaterial != null && r.sharedMaterial.name.Contains("_everheim_")) ice++;
                    UnityEngine.Object.Destroy(go);
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning(Tag + $"自己検査（空中の散弾）で失敗: {e}"); }

            Plugin.Log.LogInfo(Tag + $"自己検査 画像={Skins().Count}枚 地上のブレスで替わった粒={breath} 弾で替わった粒={ice} " +
                $"（Mode={ModerBreathConfig.Mode.Value}・この時刻の選択 ブレス={ChooseName(false)} 散弾={ChooseName(true)}）");
            Plugin.Log.LogInfo("MODER_BREATH_SELFTEST_END");
        }

        private static string ChooseName(bool ice)
        {
            Skin s = Choose(ice);
            return s == null ? "ゲームのまま" : s.Name;
        }
    }

    [HarmonyPatch(typeof(EffectList), nameof(EffectList.Create))]
    internal static class EffectList_Create_ModerBreath
    {
        private static void Postfix(GameObject[] __result)
        {
            try { ModerBreath.OnEffects(__result); }
            catch (Exception e) { FirstN.Log("moderbreath_err_fx", 3, ModerBreath.Tag + $"差し替えで失敗: {e.GetType().Name}: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Projectile), "Awake")]
    internal static class Projectile_Awake_ModerBreath
    {
        private static void Postfix(Projectile __instance)
        {
            try
            {
                if (__instance != null && __instance.gameObject.name.StartsWith(ModerBreath.IceProjectile, StringComparison.Ordinal))
                    ModerBreath.Apply(__instance.gameObject, true, "空中の散弾の弾");
            }
            catch (Exception e) { FirstN.Log("moderbreath_err_proj", 3, ModerBreath.Tag + $"弾の差し替えで失敗: {e.GetType().Name}: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    internal static class ZNetScene_Awake_ModerBreath
    {
        private static void Postfix()
        {
            if (ModerBreathConfig.Enabled == null || !ModerBreathConfig.Enabled.Value) return;
            if (ModerBreathConfig.SelfTest.Value) ModerBreath.RunSelfTest();
        }
    }
}
