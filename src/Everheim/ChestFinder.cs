using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 285_ChestFinder — 近くの箱から品を探して、入っている箱を光らせる（2026-11-21）。
    ///
    /// 作者の言葉（逐語）:「チェストの中でどこにあるのか忘れがちなので、ある近くのアイテムを検索して目立たせる機能を追加したい。」
    ///
    /// 使い方（画面には説明を出さない。読み方は DECISIONS の記録に書く）:
    ///   ・持ち物か箱の画面で品にカーソルを合わせて FindKey（既定 F）→ その品が入っている近くの箱が光る（入力なし）
    ///   ・それ以外で FindKey → 入力の窓「探す」に名前の一部を打つ（日本語の名前・内部名のどちらでも当たる）。空で決定すると光を消す
    ///   ・光は箱の上に立つ柱と明かり。壁ごしにも見える（Hidden/Internal-Colored の ZTest Always）。Duration 秒で消える
    ///   ・左上に「名前 ×合計」（見つからなければ ×0）
    /// 対象の箱は 125_Containers と同じ Boxes.Eligible（プレイヤーが建てた箱・荷車・船で、開けてよいもの。ダンジョンの宝箱と墓は入れない）。
    /// 中身は読むだけ（持ち主の受け渡しをしない）なので、だれかが開いている箱も光る。
    /// </summary>
    internal static class ChestFinder
    {
        private const string Section = "285_ChestFinder";
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<KeyboardShortcut> FindKey;
        internal static ConfigEntry<float> Range, Duration;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "true で、近くの箱から品を探して、入っている箱を光らせる（持ち物・箱の画面で品に合わせてキー／それ以外はキーで名前を打つ）。");
            FindKey = c.Bind(Section, "FindKey", new KeyboardShortcut(KeyCode.F), "探すキー。持ち物・箱の画面で品にカーソルを合わせて押すとその品、それ以外では名前を打つ窓が出る。");
            Range = c.Bind(Section, "Range", 40f, "探す範囲（m・自分の周り）。");
            Duration = c.Bind(Section, "Duration", 30f, "光らせておく秒数。");
        }

        private static readonly AccessTools.FieldRef<InventoryGui, InventoryGrid> ContainerGrid = AccessTools.FieldRefAccess<InventoryGui, InventoryGrid>("m_containerGrid");
        private static readonly AccessTools.FieldRef<InventoryGui, ItemDrop.ItemData> DragItem = AccessTools.FieldRefAccess<InventoryGui, ItemDrop.ItemData>("m_dragItem");
        private static readonly MethodInfo Hovered = AccessTools.Method(typeof(InventoryGrid), "GetHoveredElement");
        private static readonly MethodInfo ElementPos = AccessTools.Method(typeof(InventoryGrid), "GetElementPos");

        [NoCarry] private static readonly List<GameObject> _marks = new List<GameObject>();
        [NoCarry] private static Material _mat;
        [NoCarry] private static string _last = "";
        [NoCarry] private static float _until;

        private static readonly Color Gold = new Color(1f, 0.82f, 0.25f, 1f);

        // ---- 毎フレーム（Hud.Update の後ろ） ----
        internal static void Tick()
        {
            if (Enabled == null || !Enabled.Value || Player.m_localPlayer == null) return;
            if (_marks.Count > 0) Pulse();
            if (Boxes.TypingOrMenu() || FindKey == null || !FindKey.Value.IsDown()) return;

            ItemDrop.ItemData hovered = HoveredItem();
            if (hovered != null) { Search(hovered.m_shared.m_name, true); return; }
            if (TextInput.instance == null) return;
            TextInput.instance.RequestText(new Receiver(), "探す", 40);
        }

        private sealed class Receiver : TextReceiver
        {
            public string GetText() => _last;
            public void SetText(string text)
            {
                string q = (text ?? "").Trim();
                if (q.Length == 0) { Clear(); _last = ""; return; }
                _last = q;
                Search(q, false);
            }
        }

        /// <summary>持ち物か箱の画面で、カーソルの下にある品（掴んでいるときは掴んでいる品）。</summary>
        private static ItemDrop.ItemData HoveredItem()
        {
            InventoryGui gui = InventoryGui.instance;
            if (gui == null || !InventoryGui.IsVisible()) return null;
            try
            {
                ItemDrop.ItemData drag = DragItem(gui);
                if (drag != null) return drag;
                foreach (InventoryGrid g in new[] { gui.m_playerGrid, ContainerGrid(gui) })
                {
                    if (g == null || g.GetInventory() == null) continue;
                    object el = Hovered.Invoke(g, null);
                    if (el == null) continue;
                    var pos = (Vector2i)ElementPos.Invoke(g, new[] { el });
                    if (pos.x < 0) continue;
                    ItemDrop.ItemData it = g.GetInventory().GetItemAt(pos.x, pos.y);
                    if (it != null) return it;
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim/探す] カーソルの下の品を読めなかった: " + e.Message); }
            return null;
        }

        private static string Loc(string s) => Localization.instance != null ? Localization.instance.Localize(s) : s;

        private static bool Matches(ItemDrop.ItemData it, string q, bool exact)
        {
            if (it?.m_shared == null) return false;
            if (exact) return it.m_shared.m_name == q;
            if (Loc(it.m_shared.m_name).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (it.m_shared.m_name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            GameObject p = it.m_dropPrefab;
            return p != null && p.name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>exact が true なら q は m_shared.m_name（$item_… ）でそのまま比べる。false なら名前の一部。</summary>
        internal static void Search(string q, bool exact)
        {
            Clear();
            Player p = Player.m_localPlayer;
            if (p == null) return;
            long pid = p.GetPlayerID();
            Vector3 me = p.transform.position;
            float r = Range != null ? Mathf.Max(1f, Range.Value) : 40f;
            float r2 = r * r;
            int total = 0, boxes = 0;
            string shown = exact ? Loc(q) : q;
            var names = new HashSet<string>();

            for (int i = Boxes.All.Count - 1; i >= 0; i--)
            {
                Container c = Boxes.All[i];
                if (c == null) continue;
                if ((c.transform.position - me).sqrMagnitude > r2) continue;
                if (!Boxes.Eligible(c, pid)) continue;
                Inventory inv = c.GetInventory();
                if (inv == null) continue;
                int n = 0;
                foreach (ItemDrop.ItemData it in inv.GetAllItems())
                {
                    if (!Matches(it, q, exact)) continue;
                    n += it.m_stack;
                    names.Add(it.m_shared.m_name);
                }
                if (n <= 0) continue;
                total += n;
                boxes++;
                Mark(c);
            }

            // 名前の一部で探して当たった品が1種類だけなら、その品の名前を出す
            if (!exact && names.Count == 1) foreach (string nm in names) shown = Loc(nm);
            _until = Time.time + (Duration != null ? Mathf.Max(1f, Duration.Value) : 30f);
            if (MessageHud.instance != null)
                MessageHud.instance.ShowMessage(MessageHud.MessageType.TopLeft, shown + " ×" + total);
            Plugin.Log.LogInfo("[Everheim/探す] 「" + q + "」 箱 " + boxes + "・合計 " + total + "・範囲 " + r + "m");
        }

        // ---- 光 ----
        private static Material Mat()
        {
            if (_mat != null) return _mat;
            Shader s = Shader.Find("Hidden/Internal-Colored");
            if (s != null)
            {
                _mat = new Material(s) { hideFlags = HideFlags.HideAndDontSave };
                _mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                _mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.One);
                _mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                _mat.SetInt("_ZWrite", 0);
                _mat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
                _mat.renderQueue = 4000;
                return _mat;
            }
            s = Shader.Find("Sprites/Default");
            if (s != null) _mat = new Material(s) { hideFlags = HideFlags.HideAndDontSave };
            return _mat;
        }

        private static float TopOf(Container c)
        {
            float top = c.transform.position.y + 1f;
            try
            {
                foreach (Renderer rd in c.GetComponentsInChildren<Renderer>())
                    if (rd != null && rd.enabled && !(rd is ParticleSystemRenderer)) top = Mathf.Max(top, rd.bounds.max.y);
                top = Mathf.Min(top, c.transform.position.y + 3f);
            }
            catch { }
            return top;
        }

        private static void Mark(Container c)
        {
            try
            {
                var go = new GameObject("Everheim_ChestFinder");
                go.transform.SetParent(c.transform, false);
                float top = TopOf(c);
                go.transform.position = new Vector3(c.transform.position.x, top, c.transform.position.z);

                var lr = go.AddComponent<LineRenderer>();
                lr.useWorldSpace = false;
                lr.positionCount = 2;
                lr.SetPosition(0, new Vector3(0f, 0.15f, 0f));
                lr.SetPosition(1, new Vector3(0f, 3.5f, 0f));
                lr.startWidth = 0.28f;
                lr.endWidth = 0.03f;
                lr.numCapVertices = 2;
                lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                lr.receiveShadows = false;
                Material m = Mat();
                if (m != null) lr.sharedMaterial = m;
                lr.startColor = Gold;
                lr.endColor = new Color(Gold.r, Gold.g, Gold.b, 0f);

                var light = go.AddComponent<Light>();
                light.type = LightType.Point;
                light.color = Gold;
                light.range = 4f;
                light.intensity = 1.5f;
                light.shadows = LightShadows.None;

                float life = Duration != null ? Mathf.Max(1f, Duration.Value) : 30f;
                UnityEngine.Object.Destroy(go, life + 0.5f);   // こちらの一覧が切れても（差し替えなど）必ず消える
                _marks.Add(go);
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim/探す] 光を立てられなかった: " + e.Message); }
        }

        private static void Pulse()
        {
            if (Time.time > _until) { Clear(); return; }
            float a = 0.55f + 0.45f * Mathf.Sin(Time.time * 4f);
            for (int i = _marks.Count - 1; i >= 0; i--)
            {
                GameObject go = _marks[i];
                if (go == null) { _marks.RemoveAt(i); continue; }
                var lr = go.GetComponent<LineRenderer>();
                if (lr != null) lr.startColor = new Color(Gold.r, Gold.g, Gold.b, a);
                var light = go.GetComponent<Light>();
                if (light != null) light.intensity = 0.8f + 1.2f * a;
            }
        }

        internal static void Clear()
        {
            foreach (GameObject go in _marks) if (go != null) UnityEngine.Object.Destroy(go);
            _marks.Clear();
        }
    }

    [HarmonyPatch(typeof(Hud), "Update")]
    internal static class ChestFinderTick
    {
        private static void Postfix()
        {
            try { ChestFinder.Tick(); }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim/探す] " + e.Message); }
        }
    }
}
