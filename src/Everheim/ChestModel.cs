using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 箱の段の見た目を、ネットの CC0 の 3D 素材（glTF）で差し替える（PoC・枝 poc/chest-trap・2026-11-23）。
    ///
    /// 作者の言葉:「バニラの流用などはちょっと雰囲気がバニラに寄りすぎちゃう。そして、黄金の宝箱みたいなザ・ダンジョン的なの宝箱がない。」
    ///   「左上と左下は採用してもいい。」「Aの方が居ろと抱えたとき黄金の宝箱っぽくない？」「ほぼ全部金でいいよ。」
    ///   「使うもの全部取ろう！あーでも赤も捨てがたいので、どちらも作るってことで。」
    ///
    /// 作り:
    ///   ・Unity は glTF をそのまま読めないので、mod の中で glTF（.gltf＋.bin＋jpg）を読んで Mesh と Texture2D を作る。
    ///     glTF は右手系・Unity は左手系なので、x を反転して三角形の向きを返す。uv の v は上下を返す。
    ///   ・材質はバニラの箱の材質（Valheim のシェーダー）を写して、_MainTex だけ差し替える。
    ///   ・塗り方（Paint）: iron＝元のまま／gold＝ほぼ全部金／red＝金具が金で木が暗い赤。金具は「色の薄い暗い所」で見分ける（試し絵と同じ）。
    ///   ・箱の部品は glTF のノード名で見る: *_lid が蓋（ノードの原点が奥の縁＝蝶番）。蓋の開いた形は、蓋の写しを LidOpenAngle 回した物。
    ///   ・バニラの箱の見た目と当たり判定は隠し、素材の大きさに合わせた箱の当たり判定を足す（Container・ZNetView などの部品はバニラのまま）。
    /// </summary>
    internal static class ChestModel
    {
        private const string Tag = "[Everheim/箱の素材]";

        internal sealed class Model
        {
            public string Name;
            public readonly List<KeyValuePair<string, Mesh>> Parts = new List<KeyValuePair<string, Mesh>>();
            public readonly Dictionary<string, Vector3> Pos = new Dictionary<string, Vector3>();
            public readonly Dictionary<string, Quaternion> Rot = new Dictionary<string, Quaternion>();
            public Texture2D Diffuse;
            public Bounds Bounds;
        }

        private static readonly Dictionary<string, Model> _models = new Dictionary<string, Model>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Material> _mats = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>"3:A_iron@1.0" の形を読む。A＝素材の名前（ModelRoot の下のフォルダ）・iron＝塗り方・1.0＝大きさの倍率。</summary>
        public static bool SpecFor(int grade, out string model, out string paint, out float scale)
        {
            model = paint = null; scale = 1f;
            foreach (string kv in (ChestTierConfig.Models.Value ?? "").Split(','))
            {
                int i = kv.IndexOf(':');
                if (i <= 0 || kv.Substring(0, i).Trim() != grade.ToString(CultureInfo.InvariantCulture)) continue;
                string v = kv.Substring(i + 1).Trim();
                int at = v.IndexOf('@');
                if (at > 0) { float.TryParse(v.Substring(at + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out scale); v = v.Substring(0, at); }
                int us = v.LastIndexOf('_');
                model = us > 0 ? v.Substring(0, us) : v;
                paint = us > 0 ? v.Substring(us + 1) : "iron";
                return true;
            }
            return false;
        }

        /// <summary>段の箱の見た目を素材へ差し替える。差し替えたら true。</summary>
        public static bool Apply(Container c, int grade)
        {
            if (c == null || c.transform.Find("everheim_model") != null) return true;
            if (!SpecFor(grade, out string name, out string paint, out float scale)) return false;
            Model m = Load(name);
            if (m == null) return false;
            Material mat = MaterialFor(c, m, paint);
            if (mat == null) return false;

            // バニラの見た目と当たり判定を隠す（Container・ZNetView・WearNTear は残す）
            int layer = c.gameObject.layer;
            foreach (Renderer r in c.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
            foreach (Collider col in c.GetComponentsInChildren<Collider>(true)) { layer = col.gameObject.layer; col.enabled = false; }

            var root = new GameObject("everheim_model");
            root.transform.SetParent(c.transform, false);
            root.transform.localScale = Vector3.one * scale;
            GameObject lidClosed = null;
            foreach (var kv in m.Parts)
            {
                var go = new GameObject(kv.Key);
                go.transform.SetParent(root.transform, false);
                go.transform.localPosition = m.Pos[kv.Key];
                go.transform.localRotation = m.Rot[kv.Key];
                go.AddComponent<MeshFilter>().sharedMesh = kv.Value;
                go.AddComponent<MeshRenderer>().sharedMaterial = mat;
                if (kv.Key.EndsWith("_lid", StringComparison.OrdinalIgnoreCase)) lidClosed = go;
            }
            if (lidClosed != null)
            {
                GameObject lidOpen = UnityEngine.Object.Instantiate(lidClosed, root.transform);
                lidOpen.name = lidClosed.name + "_open";
                lidOpen.transform.localPosition = lidClosed.transform.localPosition;
                lidOpen.transform.localRotation = Quaternion.Euler(-ChestTierConfig.LidAngle.Value, 0f, 0f) * lidClosed.transform.localRotation;
                lidOpen.SetActive(false);
                c.m_closed = lidClosed;
                c.m_open = lidOpen;
            }
            var box = new GameObject("everheim_model_collider") { layer = layer };
            box.transform.SetParent(root.transform, false);
            BoxCollider bc = box.AddComponent<BoxCollider>();
            bc.center = m.Bounds.center; bc.size = m.Bounds.size;
            return true;
        }

        private static Material MaterialFor(Container c, Model m, string paint)
        {
            string key = m.Name + "_" + paint;
            if (_mats.TryGetValue(key, out Material mat)) return mat;
            Renderer src = null;
            foreach (Renderer r in c.GetComponentsInChildren<Renderer>(true)) if (r.sharedMaterial != null) { src = r; break; }
            if (src == null) return null;
            mat = new Material(src.sharedMaterial) { name = "everheim_chest_" + key };
            mat.mainTexture = Paint(m.Diffuse, paint);
            if (mat.HasProperty("_BumpMap")) mat.SetTexture("_BumpMap", null);
            if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.white);
            _mats[key] = mat;
            Plugin.Log.LogInfo(Tag + $" 材質 {key}（シェーダー {mat.shader.name}・元 {src.sharedMaterial.name}）");
            return mat;
        }

        /// <summary>絵を塗り替える（試し絵と同じ式）。金具＝色の薄い暗い所。</summary>
        private static Texture2D Paint(Texture2D src, string paint)
        {
            if (paint == "iron") return src;
            Color32[] px = src.GetPixels32();
            for (int i = 0; i < px.Length; i++)
            {
                float r = px[i].r / 255f, g = px[i].g / 255f, b = px[i].b / 255f;
                float mx = Mathf.Max(r, Mathf.Max(g, b)), mn = Mathf.Min(r, Mathf.Min(g, b));
                float L = r * 0.3f + g * 0.59f + b * 0.11f, S = mx - mn;
                bool metal = S < 0.09f && L < 0.55f;
                float R, G, B;
                if (paint == "gold")
                {
                    float t = metal ? Mathf.Min(1f, L * 1.3f + 0.05f) : Mathf.Min(1f, L * 1.7f + 0.1f);
                    if (metal) { R = t * 0.85f; G = t * 0.6f; B = t * 0.2f; } else { R = t * 0.98f; G = t * 0.74f; B = t * 0.28f; }
                }
                else   // red
                {
                    if (metal) { float t = Mathf.Min(1f, L * 2.1f + 0.12f); R = t; G = t * 0.78f; B = t * 0.3f; }
                    else { R = Mathf.Min(1f, L * 0.95f + 0.05f) * 0.62f; G = L * 0.22f; B = L * 0.16f; }
                }
                px[i] = new Color32((byte)(Mathf.Clamp01(R) * 255f), (byte)(Mathf.Clamp01(G) * 255f), (byte)(Mathf.Clamp01(B) * 255f), 255);
            }
            var t2 = new Texture2D(src.width, src.height, TextureFormat.RGBA32, true) { name = src.name + "_" + paint, wrapMode = src.wrapMode };
            t2.SetPixels32(px);
            t2.Apply(true, true);
            return t2;
        }

        // ---------------- 素材の置き場 ----------------

        private const string ResPrefix = "Everheim.chestmodel.";
        private static string _root;

        /// <summary>
        /// 素材の置き場。ModelRoot が書いてあればそこ。空なら dll に入れた素材を BepInEx/config/Everheim/chest_models へ書き出して使う
        /// （2026-11-26 作者「task4.チェストの見た目が反映されていない。」— ModelRoot が本番も友人も空で、素材を配っていなかった）。
        /// 同じ大きさのファイルがあれば書き直さない。
        /// </summary>
        internal static string Root()
        {
            string cfg = ChestTierConfig.ModelRoot.Value ?? "";
            if (cfg.Trim().Length > 0) return cfg;
            if (_root != null) return _root;
            string dir = Path.Combine(BepInEx.Paths.ConfigPath, "Everheim", "chest_models");
            int wrote = 0, same = 0;
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                foreach (string res in asm.GetManifestResourceNames())
                {
                    if (!res.StartsWith(ResPrefix, StringComparison.Ordinal)) continue;
                    string rel = ResRelative(res.Substring(ResPrefix.Length));
                    string path = Path.Combine(dir, rel);
                    using (Stream s = asm.GetManifestResourceStream(res))
                    {
                        if (s == null) continue;
                        if (File.Exists(path) && new FileInfo(path).Length == s.Length) { same++; continue; }
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        using (FileStream f = File.Create(path)) s.CopyTo(f);
                        wrote++;
                    }
                }
                Plugin.Log.LogInfo(Tag + $" 素材を dll から置いた: {dir}（書いた {wrote}・同じ {same}）");
            }
            catch (Exception e) { Plugin.Log.LogWarning(Tag + " 素材を書き出せない: " + e.Message); }
            _root = dir;
            return _root;
        }

        /// <summary>埋め込みの名前の後ろ（MSBuild の RecursiveDir が入った "A\textures\x.jpg"）を、置き場の中の相対パスにする。</summary>
        internal static string ResRelative(string tail)
        {
            tail = tail.Replace((char)92, '/');
            if (tail.IndexOf('/') >= 0) return tail.Replace('/', Path.DirectorySeparatorChar);
            return tail;
        }

        // ---------------- glTF を読む ----------------

        internal static Model Load(string name)
        {
            if (_models.TryGetValue(name, out Model got)) return got;
            if (_failed.Contains(name)) return null;
            try
            {
                string dir = Path.Combine(Root(), name);
                string[] gl = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.gltf") : new string[0];
                if (gl.Length == 0) throw new FileNotFoundException("glTF が無い " + dir);
                var j = (Dictionary<string, object>)MiniJson.Parse(File.ReadAllText(gl[0]));
                var buffers = new List<byte[]>();
                foreach (Dictionary<string, object> b in L(j, "buffers")) buffers.Add(File.ReadAllBytes(Path.Combine(dir, (string)b["uri"])));
                var views = L(j, "bufferViews");
                var accs = L(j, "accessors");
                var meshes = L(j, "meshes");
                var m = new Model { Name = name };
                var nodes = L(j, "nodes");
                // 親から子へ行列を掛けて頂点に焼き込む（Sketchfab の素材は親の行列で Z 上→Y 上を直している）
                var raw = new List<Part>();
                var scene = (Dictionary<string, object>)L(j, "scenes")[0];
                var stack = new List<KeyValuePair<int, Matrix4x4>>();
                foreach (object r in L(scene, "nodes")) stack.Add(new KeyValuePair<int, Matrix4x4>(I(r), Matrix4x4.identity));
                while (stack.Count > 0)
                {
                    var top = stack[stack.Count - 1]; stack.RemoveAt(stack.Count - 1);
                    var node = (Dictionary<string, object>)nodes[top.Key];
                    Matrix4x4 W = top.Value * Local(node);
                    foreach (object ch in L(node, "children")) stack.Add(new KeyValuePair<int, Matrix4x4>(I(ch), W));
                    if (!node.ContainsKey("mesh")) continue;
                    string nn = node.ContainsKey("name") ? (string)node["name"] : "part" + top.Key;
                    foreach (Dictionary<string, object> prim in L((Dictionary<string, object>)meshes[I(node["mesh"])], "primitives"))
                    {
                        var attr = (Dictionary<string, object>)prim["attributes"];
                        var p = new Part { Name = nn };
                        p.Pos = Vec3(Read(accs, views, buffers, I(attr["POSITION"])), false);
                        p.Nor = attr.ContainsKey("NORMAL") ? Vec3(Read(accs, views, buffers, I(attr["NORMAL"])), false) : null;
                        p.Uv = attr.ContainsKey("TEXCOORD_0") ? Vec2(Read(accs, views, buffers, I(attr["TEXCOORD_0"]))) : null;
                        p.Idx = Indices(accs, views, buffers, I(prim["indices"]));
                        for (int k = 0; k < p.Pos.Length; k++) p.Pos[k] = W.MultiplyPoint3x4(p.Pos[k]);
                        if (p.Nor != null) for (int k = 0; k < p.Nor.Length; k++) p.Nor[k] = W.MultiplyVector(p.Nor[k]).normalized;
                        p.Pivot = nn.EndsWith("_lid", StringComparison.OrdinalIgnoreCase) ? (Vector3)W.GetColumn(3) : Vector3.zero;
                        raw.Add(p);
                    }
                }
                // 幅を 1m にそろえ、底を 0・幅と奥行きの真ん中を原点にする
                Bounds gb = new Bounds(raw[0].Pos[0], Vector3.zero);
                foreach (var r in raw) foreach (Vector3 v in r.Pos) gb.Encapsulate(v);
                float fit = gb.size.x > 0.001f ? 1f / gb.size.x : 1f;
                Vector3 shift = new Vector3(-gb.center.x, -gb.min.y, -gb.center.z);
                // 蓋が別の部品になっていない素材は、高さで切って蓋を作る（LidSplit）。蝶番は奥の縁（glTF の -z 側）
                float split = LidSplitFor(name);
                if (split > 0f && !raw.Exists(r => r.Name.EndsWith("_lid", StringComparison.OrdinalIgnoreCase)))
                {
                    Part body = raw[0];
                    float cut = gb.min.y + gb.size.y * split;
                    var lidIdx = new List<int>(); var bodyIdx = new List<int>();
                    float back = float.MaxValue;
                    for (int k = 0; k + 2 < body.Idx.Length; k += 3)
                    {
                        Vector3 a = body.Pos[body.Idx[k]], b = body.Pos[body.Idx[k + 1]], c3 = body.Pos[body.Idx[k + 2]];
                        bool up = (a.y + b.y + c3.y) / 3f >= cut;
                        (up ? lidIdx : bodyIdx).AddRange(new[] { body.Idx[k], body.Idx[k + 1], body.Idx[k + 2] });
                        if (up) back = Mathf.Min(back, Mathf.Min(a.z, Mathf.Min(b.z, c3.z)));
                    }
                    raw[0] = new Part { Name = name + "_bottom", Pos = body.Pos, Nor = body.Nor, Uv = body.Uv, Idx = bodyIdx.ToArray(), Pivot = Vector3.zero };
                    raw.Add(new Part { Name = name + "_lid", Pos = body.Pos, Nor = body.Nor, Uv = body.Uv, Idx = lidIdx.ToArray(), Pivot = new Vector3(gb.center.x, cut, back) });
                }
                bool first = true;
                foreach (Part r in raw)
                {
                    Vector3 pv = (r.Pivot + shift) * fit;   // glTF の空間での蝶番
                    var vs = new Vector3[r.Pos.Length];
                    for (int k = 0; k < vs.Length; k++) { Vector3 v = (r.Pos[k] + shift) * fit - pv; vs[k] = new Vector3(-v.x, v.y, v.z); }
                    Vector3[] ns = null;
                    if (r.Nor != null) { ns = new Vector3[r.Nor.Length]; for (int k = 0; k < ns.Length; k++) ns[k] = new Vector3(-r.Nor[k].x, r.Nor[k].y, r.Nor[k].z); }
                    int[] idx = (int[])r.Idx.Clone();
                    for (int k = 0; k + 2 < idx.Length; k += 3) { int tmp = idx[k + 1]; idx[k + 1] = idx[k + 2]; idx[k + 2] = tmp; }   // 左右を返したので三角形の向きも返す
                    var mesh = new Mesh { name = name + "_" + r.Name, indexFormat = vs.Length > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
                    mesh.vertices = vs;
                    if (ns != null) mesh.normals = ns;
                    if (r.Uv != null) mesh.uv = r.Uv;
                    mesh.triangles = idx;
                    if (ns == null) mesh.RecalculateNormals();
                    mesh.RecalculateBounds();
                    string key = r.Name; int dup = 1;
                    while (m.Pos.ContainsKey(key)) key = r.Name + "_" + (++dup);
                    if (r.Name.EndsWith("_lid", StringComparison.OrdinalIgnoreCase) && !key.EndsWith("_lid", StringComparison.OrdinalIgnoreCase)) key += "_lid";
                    Vector3 t = new Vector3(-pv.x, pv.y, pv.z);
                    m.Parts.Add(new KeyValuePair<string, Mesh>(key, mesh));
                    m.Pos[key] = t; m.Rot[key] = Quaternion.identity;
                    Bounds wb = new Bounds(t + mesh.bounds.center, mesh.bounds.size);
                    if (first) { m.Bounds = wb; first = false; } else m.Bounds.Encapsulate(wb);
                }
                // 色の絵（baseColorTexture）
                var mats = L(j, "materials");
                var pbr = (Dictionary<string, object>)((Dictionary<string, object>)mats[0])["pbrMetallicRoughness"];
                int texIdx = I(((Dictionary<string, object>)pbr["baseColorTexture"])["index"]);
                int imgIdx = I(((Dictionary<string, object>)L(j, "textures")[texIdx])["source"]);
                string imgUri = (string)((Dictionary<string, object>)L(j, "images")[imgIdx])["uri"];
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = name + "_diffuse" };
                if (!LoadImage(tex, File.ReadAllBytes(Path.Combine(dir, imgUri)))) throw new Exception("絵が読めない " + imgUri);
                m.Diffuse = tex;
                _models[name] = m;
                int verts = 0; foreach (var p in m.Parts) verts += p.Value.vertexCount;
                Plugin.Log.LogInfo(Tag + $" 読んだ {name}: 部品 {m.Parts.Count}（{string.Join(",", m.Parts.ConvertAll(p => p.Key).ToArray())}）・頂点 {verts}・絵 {tex.width}x{tex.height}・大きさ {m.Bounds.size}");
                return m;
            }
            catch (Exception e)
            {
                _failed.Add(name);
                Plugin.Log.LogWarning(Tag + " 読めない " + name + ": " + e.Message);
                return null;
            }
        }

        private sealed class Part
        {
            public string Name;
            public Vector3[] Pos, Nor;
            public Vector2[] Uv;
            public int[] Idx;
            public Vector3 Pivot;
        }

        private static float LidSplitFor(string name)
        {
            foreach (string kv in (ChestTierConfig.LidSplit.Value ?? "").Split(','))
            {
                int i = kv.IndexOf(':');
                if (i > 0 && kv.Substring(0, i).Trim().Equals(name, StringComparison.OrdinalIgnoreCase)
                    && float.TryParse(kv.Substring(i + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out float f)) return f;
            }
            return 0f;
        }

        /// <summary>ノードの行列（glTF の空間のまま。matrix は列優先、なければ T・R・S）。</summary>
        private static Matrix4x4 Local(Dictionary<string, object> n)
        {
            if (n.ContainsKey("matrix"))
            {
                var l = (List<object>)n["matrix"];
                var mm = new Matrix4x4();
                for (int c = 0; c < 4; c++) for (int r = 0; r < 4; r++) mm[r, c] = F(l[c * 4 + r]);
                return mm;
            }
            Vector3 t = n.ContainsKey("translation") ? V3(n["translation"]) : Vector3.zero;
            Quaternion q = Quaternion.identity;
            if (n.ContainsKey("rotation")) { var r = (List<object>)n["rotation"]; q = new Quaternion(F(r[0]), F(r[1]), F(r[2]), F(r[3])); }
            Vector3 sc = n.ContainsKey("scale") ? V3(n["scale"]) : Vector3.one;
            return Matrix4x4.TRS(t, q, sc);
        }

        private static List<object> L(Dictionary<string, object> d, string k) => d.ContainsKey(k) ? (List<object>)d[k] : new List<object>();
        private static int I(object o) => Convert.ToInt32(o, CultureInfo.InvariantCulture);
        private static float F(object o) => Convert.ToSingle(o, CultureInfo.InvariantCulture);
        private static Vector3 V3(object o) { var l = (List<object>)o; return new Vector3(F(l[0]), F(l[1]), F(l[2])); }

        private static float[] Read(List<object> accs, List<object> views, List<byte[]> bufs, int ai)
        {
            var a = (Dictionary<string, object>)accs[ai];
            var v = (Dictionary<string, object>)views[I(a["bufferView"])];
            byte[] buf = bufs[I(v["buffer"])];
            int n = I(a["count"]);
            int comps = (string)a["type"] == "VEC3" ? 3 : (string)a["type"] == "VEC2" ? 2 : (string)a["type"] == "VEC4" ? 4 : 1;
            int off = (v.ContainsKey("byteOffset") ? I(v["byteOffset"]) : 0) + (a.ContainsKey("byteOffset") ? I(a["byteOffset"]) : 0);
            int stride = v.ContainsKey("byteStride") ? I(v["byteStride"]) : comps * 4;
            var o = new float[n * comps];
            for (int i = 0; i < n; i++)
                for (int k = 0; k < comps; k++) o[i * comps + k] = BitConverter.ToSingle(buf, off + i * stride + k * 4);
            return o;
        }

        private static int[] Indices(List<object> accs, List<object> views, List<byte[]> bufs, int ai)
        {
            var a = (Dictionary<string, object>)accs[ai];
            var v = (Dictionary<string, object>)views[I(a["bufferView"])];
            byte[] buf = bufs[I(v["buffer"])];
            int n = I(a["count"]), ct = I(a["componentType"]);
            int off = (v.ContainsKey("byteOffset") ? I(v["byteOffset"]) : 0) + (a.ContainsKey("byteOffset") ? I(a["byteOffset"]) : 0);
            var o = new int[n];
            for (int i = 0; i < n; i++)
                o[i] = ct == 5125 ? (int)BitConverter.ToUInt32(buf, off + i * 4) : ct == 5123 ? BitConverter.ToUInt16(buf, off + i * 2) : buf[off + i];
            return o;
        }

        private static Vector3[] Vec3(float[] f, bool flipX)
        {
            var o = new Vector3[f.Length / 3];
            for (int i = 0; i < o.Length; i++) o[i] = new Vector3(flipX ? -f[i * 3] : f[i * 3], f[i * 3 + 1], f[i * 3 + 2]);
            return o;
        }

        private static Vector2[] Vec2(float[] f)
        {
            var o = new Vector2[f.Length / 2];
            for (int i = 0; i < o.Length; i++) o[i] = new Vector2(f[i * 2], 1f - f[i * 2 + 1]);
            return o;
        }

        private static MethodInfo _loadImage;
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
    }

    /// <summary>glTF を読むためだけの小さな JSON の読み手（オブジェクト→Dictionary・配列→List・数→double）。</summary>
    internal static class MiniJson
    {
        public static object Parse(string s) { int i = 0; return Val(s, ref i); }

        private static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        private static object Val(string s, ref int i)
        {
            Ws(s, ref i);
            char c = s[i];
            if (c == '{')
            {
                var d = new Dictionary<string, object>(); i++;
                Ws(s, ref i);
                if (s[i] == '}') { i++; return d; }
                while (true)
                {
                    Ws(s, ref i); string k = Str(s, ref i); Ws(s, ref i); i++;   // ':'
                    d[k] = Val(s, ref i); Ws(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    i++; return d;
                }
            }
            if (c == '[')
            {
                var l = new List<object>(); i++;
                Ws(s, ref i);
                if (s[i] == ']') { i++; return l; }
                while (true)
                {
                    l.Add(Val(s, ref i)); Ws(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    i++; return l;
                }
            }
            if (c == '"') return Str(s, ref i);
            if (s.Substring(i).StartsWith("true")) { i += 4; return true; }
            if (s.Substring(i).StartsWith("false")) { i += 5; return false; }
            if (s.Substring(i).StartsWith("null")) { i += 4; return null; }
            int st = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            return double.Parse(s.Substring(st, i - st), CultureInfo.InvariantCulture);
        }

        private static string Str(string s, ref int i)
        {
            var sb = new StringBuilder(); i++;
            while (s[i] != '"')
            {
                if (s[i] == '\\')
                {
                    i++;
                    char e = s[i];
                    if (e == 'u') { sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16)); i += 4; }
                    else sb.Append(e == 'n' ? '\n' : e == 't' ? '\t' : e == 'r' ? '\r' : e == 'b' ? '\b' : e == 'f' ? '\f' : e);
                }
                else sb.Append(s[i]);
                i++;
            }
            i++;
            return sb.ToString();
        }
    }
}
