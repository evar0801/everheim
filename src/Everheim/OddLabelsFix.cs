using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// 友人の画面に出ていた変な表記を直す（2026-11-24）。
    ///
    /// 作者の言葉:「tawk1.変な表記がある」（画像2枚つき）
    ///
    /// ① 持ち物の説明の「作成：: 名前」— バニラの不具合。説明文は "\n$item_crafter: 名前" と後ろに半角の「: 」を足すのに、
    ///    バニラの日本語の訳（resources.assets の訳の表）だけが "作成：" と全角のコロンまで持っている（英語は "Crafted by"）。
    ///    日本語のときだけ item_crafter を「作成者」に差し替える。バニラの日本語で末尾がコロンの訳はほかに5つあるが、どれも英語の側にも
    ///    コロンがあり、組み立ての側で足していないので正常（2026-11-24 に表を全部引いて確かめた）。
    /// ④ ポーズメニューの「Button」— 出ていた場所は、バニラの並び（設定 → ログアウト → 終了）の「ログアウト」の所で、ログアウトは出ていなかった。
    ///    灰色で枠つきの「Button」は Unity の既定のボタン（文字を入れていない物）の見た目。誰が作ったかは、起動せずには決められなかった
    ///    （Menu のボタンを名前で触る mod は見つからない・DefaultControls を使うのは Jotunn だけで、Jotunn は必ず文字と橙の字を入れる）。
    ///    そこで、メニューが出るたびに、字が「Button」だけのボタンを探し、①ログアウトのボタンなら「ログアウト」に直す
    ///    ②EpicLoot の「Mod設定」のボタン（ModQuickConfigButton）なら EpicLoot の訳に直す ③どちらでもなければ触らず、出どころ（親の並び・部品）をログに1回出す。
    /// ②③ 説明の上の灰色の丸・持ち物の上の縦の茶色い棒 — 起動せずには出どころを決められなかった。
    ///    `everheim_oddlabels overlay` で、持ち物の画面より上に描かれている部品を全部ログに出す（親の E2E で引く）。
    ///
    /// 試験の命令（tools/e2e/odd_labels_fix.txt）:
    ///   everheim_oddlabels test    = ①説明に「：:」が無い（ODDLABELS_CRAFTER_OK）・④メニューに「Button」が無い（ODDLABELS_MENU_OK）
    ///   everheim_oddlabels overlay = 持ち物の画面より上の部品の一覧（ODDLABELS_OVERLAY ...・最後に ODDLABELS_OVERLAY_DONE）
    /// </summary>
    internal static class OddLabelsFix
    {
        internal const string Tag = "[OddLabels] ";
        private static readonly MethodInfo AddWordMethod = AccessTools.Method(typeof(Localization), "AddWord");
        private static readonly HashSet<string> Logged = new HashSet<string>();

        // ── ① 作成：:
        internal static void AddWords(Localization loc, string language)
        {
            if (loc == null || AddWordMethod == null) return;
            if (language != "Japanese") return;
            AddWordMethod.Invoke(loc, new object[] { "item_crafter", "作成者" });
        }

        // ── ④ Button
        private const string Placeholder = "Button";

        internal static string Label(Component c, out Component holder)
        {
            holder = null;
            foreach (TMP_Text t in c.GetComponentsInChildren<TMP_Text>(true)) { holder = t; return t.text ?? ""; }
            foreach (Text t in c.GetComponentsInChildren<Text>(true)) { holder = t; return t.text ?? ""; }
            return null;
        }

        private static void SetLabel(Component holder, string s)
        {
            if (holder is TMP_Text tmp) tmp.text = s;
            else if (holder is Text txt) txt.text = s;
        }

        internal static string Path(Transform t)
        {
            var sb = new StringBuilder();
            for (Transform x = t; x != null; x = x.parent) sb.Insert(0, "/" + x.name + "[" + x.GetSiblingIndex() + "]");
            return sb.ToString();
        }

        private static string Describe(Button b)
        {
            var sb = new StringBuilder();
            sb.Append(Path(b.transform)).Append(" 部品=");
            foreach (Component c in b.GetComponents<Component>()) if (c != null) sb.Append(c.GetType().FullName).Append(',');
            int n = b.onClick.GetPersistentEventCount();
            sb.Append(" 押したとき=");
            for (int i = 0; i < n; i++) sb.Append(b.onClick.GetPersistentTarget(i)?.GetType().Name).Append('.').Append(b.onClick.GetPersistentMethodName(i)).Append(' ');
            Image img = b.GetComponent<Image>();
            if (img != null) sb.Append(" 絵=").Append(img.sprite != null ? img.sprite.name : "なし");
            return sb.ToString();
        }

        private static string Loc(string token, string fallback)
        {
            try
            {
                string s = Localization.instance != null ? Localization.instance.Localize(token) : null;
                if (string.IsNullOrEmpty(s) || s == token || s == "[" + token.TrimStart('$') + "]") return fallback;
                return s;
            }
            catch { return fallback; }
        }

        /// <summary>メニューの中の「Button」だけのボタンを直す。直せなかった数を返す。</summary>
        internal static int FixMenu(Menu menu, List<string> left)
        {
            if (menu == null || menu.m_root == null) return 0;
            int bad = 0;
            foreach (Button b in menu.m_root.GetComponentsInChildren<Button>(false))
            {
                if (b == null || !b.gameObject.activeInHierarchy) continue;
                string label = Label(b, out Component holder);
                if (label == null || label.Trim() != Placeholder) continue;
                string where = Describe(b);
                if (b == menu.m_logoutButton)
                {
                    SetLabel(holder, Loc("$menu_logout", "Log Out"));
                    LogOnce("logout|" + where, "「Button」をログアウトに直した: " + where);
                }
                else if (b.name.IndexOf("ModQuickConfig", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    bool ja = Localization.instance != null && Localization.instance.GetSelectedLanguage() == "Japanese";
                    SetLabel(holder, Loc("$modquickconfig_button", ja ? "Mod設定" : "Mod Config"));
                    LogOnce("quick|" + where, "「Button」を EpicLoot の Mod設定 に直した: " + where);
                }
                else
                {
                    bad++;
                    left?.Add(where);
                    LogOnce("left|" + where, "出どころの分からない「Button」（触らない）: " + where
                        + (menu.m_logoutButton != null ? " ／ログアウト=" + Path(menu.m_logoutButton.transform) + " 出ている=" + menu.m_logoutButton.gameObject.activeInHierarchy : ""));
                }
            }
            return bad;
        }

        private static void LogOnce(string key, string msg)
        {
            if (Logged.Add(key)) Plugin.Log.LogInfo(Tag + msg);
        }

        // ── 試験の命令
        internal static void InstallCommand()
        {
            new Terminal.ConsoleCommand("everheim_oddlabels",
                "test = 説明に「：:」が無い（ODDLABELS_CRAFTER_OK）・メニューに「Button」が無い（ODDLABELS_MENU_OK） / tooltip = 持ち物を開いた状態で、説明の枠が割れずに組めるか（ODDLABELS_ISREADY_OK・ODDLABELS_TOOLTIP_OK） / overlay = 持ち物の画面より上に描かれている部品の一覧（ODDLABELS_OVERLAY_DONE）",
                a =>
                {
                    try
                    {
                        string sub = a.Length > 1 ? a[1].ToLowerInvariant() : "test";
                        if (sub == "overlay") Overlay();
                        else if (sub == "tooltip") TestTooltip();
                        else { TestCrafter(); TestMenu(); }
                    }
                    catch (Exception e) { Plugin.Log.LogWarning(Tag + "命令で落ちた: " + e); }
                });
        }

        private static void TestCrafter()
        {
            GameObject prefab = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab("AxeStone") : null;
            ItemDrop drop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
            if (drop == null) { Plugin.Log.LogInfo(Tag + "ODDLABELS_CRAFTER_NG 石の斧の prefab が無い"); return; }
            ItemDrop.ItemData it = drop.m_itemData.Clone();
            it.m_dropPrefab = prefab;
            it.m_quality = 1;
            it.m_durability = it.GetMaxDurability();
            it.m_crafterID = 12345L;
            it.m_crafterName = "Tester";
            float wl = 0f;
            try { wl = Game.m_worldLevel; } catch { }
            string tip = Localization.instance.Localize(ItemDrop.ItemData.GetTooltip(it, 1, false, wl));
            string line = "";
            foreach (string l in tip.Split('\n')) if (l.Contains("Tester")) { line = l; break; }
            bool ok = line.Length > 0 && !line.Contains("：:") && !line.Contains("::");
            Plugin.Log.LogInfo(Tag + (ok ? "ODDLABELS_CRAFTER_OK" : "ODDLABELS_CRAFTER_NG") + " 言葉=" + Localization.instance.GetSelectedLanguage() + " 行「" + line + "」");
        }

        private static void TestMenu()
        {
            Menu m = Menu.instance;
            if (m == null) { Plugin.Log.LogInfo(Tag + "ODDLABELS_MENU_NG メニューが無い"); return; }
            bool was = Menu.IsVisible();
            if (!was) m.Show();
            var left = new List<string>();
            FixMenu(m, left);
            // 直した後に、まだ「Button」だけのボタンが残っているか
            int remain = 0;
            var names = new StringBuilder();
            foreach (Button b in m.m_root.GetComponentsInChildren<Button>(false))
            {
                string label = Label(b, out _);
                if (label == null) continue;
                names.Append(label.Trim()).Append('|');
                if (label.Trim() == Placeholder) remain++;
            }
            Plugin.Log.LogInfo(Tag + (remain == 0 ? "ODDLABELS_MENU_OK" : "ODDLABELS_MENU_NG") + " 並び=" + names + (left.Count > 0 ? " 残り=" + string.Join(" ; ", left.ToArray()) : ""));
            if (!was) m.Hide();
        }

        /// <summary>
        /// 説明の枠が半分に割れる件（2026-11-24 作者「・esc押したときの画面中央の謎のbuttonや武器のツールチップが半分に割れていて見にくかった。」）。
        /// EpicLoot の TooltipBoxPatches.AddScrollbar は、説明の枠の下に Jotunn の CreateScrollView で「Canvas」と黒い「Scroll View」を作って親に付けてから、
        /// 絵（GetSprite → AssetManager.IsReady）を取りに行く。KitRooms が Runtime.s_assetLoader を包んでいると IsReady の型変換で落ち、
        /// 作りかけの「Canvas」（TooltipBox が無い）が元の説明に重なって残る＝割れて見える（直しは KitRooms_JotunnIsReady・P-223 の KitRooms の項）。
        /// ここでは ①IsReady が落ちずに答えるか ②実際に持ち物の1マスの説明を出させ、EpicLoot の枠が最後まで組めたか（TooltipBox がある・作りかけの Canvas が無い・
        /// 題と本文がスクロールの中に移った）を、説明を出したその場で見る（マウスが上に無いと次のフレームで消えるため）。
        /// IsReady は小さい関数で、呼ぶ側に埋め込まれると前置きが効かないことがあるので、①だけでなく②の実際の道すじで確かめる。
        /// </summary>
        private static void TestTooltip()
        {
            // ① Jotunn の IsReady
            object loader = AccessTools.Field(typeof(SoftReferenceableAssets.Runtime), "s_assetLoader")?.GetValue(null);
            string loaderName = loader != null ? loader.GetType().Name : "無し";
            bool readyOk = true;
            string ready = "Jotunn 無し";
            Type am = AccessTools.TypeByName("Jotunn.Managers.AssetManager");
            if (am != null)
            {
                try
                {
                    object inst = AccessTools.Property(am, "Instance")?.GetValue(null, null);
                    ready = "値=" + AccessTools.Method(am, "IsReady", Type.EmptyTypes).Invoke(inst, null);
                }
                catch (TargetInvocationException e) { readyOk = false; ready = "落ちた " + (e.InnerException != null ? e.InnerException.GetType().Name + ": " + e.InnerException.Message : e.Message); }
            }
            Plugin.Log.LogInfo(Tag + (readyOk ? "ODDLABELS_ISREADY_OK" : "ODDLABELS_ISREADY_NG") + $" 読み込み器={loaderName} 包まれている={loaderName == "KitAssetLoader"} {ready}");

            // ② 持ち物の1マスの説明を出させて、枠の組み上がりを見る
            InventoryGui g = InventoryGui.instance;
            if (g == null || !InventoryGui.IsVisible()) { Plugin.Log.LogInfo(Tag + "ODDLABELS_TOOLTIP_NG 持ち物が開いていない"); return; }
            // バニラはマウスが乗っているマスにだけ説明の文を入れる（InventoryGrid.UpdateGui → CreateItemTooltip）。マウスの無い試験では
            // どのマスの文も空で OnHoverStart が何もしない（2026-11-24 04:02 の E2E で「説明が出なかった」）ので、先に文を入れる。
            Inventory inv = g.m_playerGrid.GetInventory();
            ItemDrop.ItemData item = null;
            if (inv != null) foreach (ItemDrop.ItemData it in inv.GetAllItems()) if (it != null) { item = it; break; }
            if (item == null) { Plugin.Log.LogInfo(Tag + "ODDLABELS_TOOLTIP_NG 持ち物に物が無い"); return; }
            InventoryElement el = AccessTools.Method(typeof(InventoryGrid), "GetElement")?.Invoke(g.m_playerGrid, new object[] { item.m_gridPos.x, item.m_gridPos.y, inv.GetWidth() }) as InventoryElement;
            if (el == null || el.m_tooltip == null) { Plugin.Log.LogInfo(Tag + $"ODDLABELS_TOOLTIP_NG マスが見つからない 位置={item.m_gridPos}"); return; }

            bool epic = AccessTools.TypeByName("EpicLoot.TooltipBoxPatches") != null;
            FieldInfo tf = AccessTools.Field(typeof(UITooltip), "m_tooltip");
            UITooltip.HideTooltip();
            string err = "";
            try
            {
                AccessTools.Method(typeof(InventoryGrid), "CreateItemTooltip").Invoke(g.m_playerGrid, new object[] { item, el.m_tooltip });
                el.m_tooltip.OnHoverStart(el.m_tooltip.gameObject);
            }
            catch (TargetInvocationException e) { err = "説明の文で " + (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message; }
            catch (Exception e) { err = e.GetType().Name + ": " + e.Message; }
            GameObject tip = tf?.GetValue(null) as GameObject;
            if (tip == null) { Plugin.Log.LogInfo(Tag + $"ODDLABELS_TOOLTIP_NG 説明が出なかった 題「{el.m_tooltip.m_topic}」 文の長さ={el.m_tooltip.m_text.Length} {err}"); return; }

            int boxes = 0, half = 0;
            foreach (Transform c in tip.transform)
            {
                if (c.name != "Canvas") continue;
                bool hasBox = false;
                foreach (Component k in c.GetComponents<Component>()) if (k != null && k.GetType().Name == "TooltipBox") hasBox = true;
                if (hasBox) boxes++; else half++;
            }
            Transform topic = Utils.FindChild(tip.transform, "Topic");
            Transform text = Utils.FindChild(tip.transform, "Text");
            string topicParent = topic != null && topic.parent != null ? topic.parent.name : "無し";
            string textParent = text != null && text.parent != null ? text.parent.name : "無し";
            bool ok = err.Length == 0 && half == 0 && (!epic || (boxes == 1 && topicParent == "Content" && textParent == "Content"));
            Plugin.Log.LogInfo(Tag + (ok ? "ODDLABELS_TOOLTIP_OK" : "ODDLABELS_TOOLTIP_NG")
                + $" 物={el.m_tooltip.m_topic} EpicLoot={epic} 組めた枠={boxes} 作りかけの枠={half} 題の親={topicParent} 本文の親={textParent}"
                + (err.Length > 0 ? " 落ちた=" + err : "") + " 並び=" + Path(tip.transform));
            UITooltip.HideTooltip();
        }

        /// <summary>持ち物の画面より手前に描かれる部品（灰色の丸・縦の棒の候補）を全部ログに出す。</summary>
        private static void Overlay()
        {
            int baseOrder = int.MinValue;
            Canvas invCanvas = InventoryGui.instance != null ? InventoryGui.instance.GetComponentInParent<Canvas>() : null;
            if (invCanvas != null) baseOrder = invCanvas.rootCanvas.sortingOrder;
            int n = 0;
            foreach (Graphic g in UnityEngine.Object.FindObjectsByType<Graphic>(FindObjectsSortMode.None))
            {
                if (g == null || !g.isActiveAndEnabled || g.color.a < 0.05f) continue;
                Canvas c = g.canvas;
                if (c == null || !c.isActiveAndEnabled) continue;
                Canvas root = c.rootCanvas;
                if (root.renderMode != RenderMode.ScreenSpaceOverlay) continue;
                if (root.sortingOrder < baseOrder) continue;
                if (invCanvas != null && root == invCanvas.rootCanvas && g.transform.IsChildOf(InventoryGui.instance.transform)) continue;
                CanvasGroup cg = g.GetComponentInParent<CanvasGroup>();
                if (cg != null && cg.alpha < 0.05f) continue;
                var rt = g.rectTransform;
                var corners = new Vector3[4];
                rt.GetWorldCorners(corners);
                string art = g is Image im ? (im.sprite != null ? im.sprite.name : "なし") : g is RawImage ri ? (ri.texture != null ? ri.texture.name : "なし") : g is TMP_Text tt ? "字「" + tt.text + "」" : g is Text tx ? "字「" + tx.text + "」" : "";
                Plugin.Log.LogInfo(Tag + $"ODDLABELS_OVERLAY 順={root.sortingOrder} {g.GetType().Name} {Path(g.transform)} 絵={art} 色={g.color} 画面=({corners[0].x:0},{corners[0].y:0})-({corners[2].x:0},{corners[2].y:0})");
                n++;
            }
            Plugin.Log.LogInfo(Tag + $"ODDLABELS_OVERLAY_DONE 件数={n} 持ち物の順={baseOrder}");
        }
    }

    [HarmonyPatch(typeof(Localization), nameof(Localization.SetupLanguage))]
    public static class OddLabelsFix_Localization
    {
        private static void Postfix(Localization __instance, string language)
        {
            try { OddLabelsFix.AddWords(__instance, language); }
            catch (Exception e) { Plugin.Log.LogWarning(OddLabelsFix.Tag + "訳の差し替えで落ちた: " + e.Message); }
        }
    }

    // 他の mod がボタンを作るのは Menu.Start / Show の後ろのこともあるので、メニューが出ている間、出てから最初の数フレームだけ見る
    [HarmonyPatch(typeof(Menu), "Update")]
    public static class OddLabelsFix_MenuUpdate
    {
        private static int _frames;

        private static void Postfix(Menu __instance)
        {
            try
            {
                if (!Menu.IsVisible()) { _frames = 0; return; }
                if (_frames > 10) return;
                _frames++;
                OddLabelsFix.FixMenu(__instance, null);
            }
            catch (Exception e) { FirstN.Log("OddLabels.menu", 3, OddLabelsFix.Tag + "メニューの点検で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    public static class OddLabelsFix_Terminal
    {
        private static void Postfix()
        {
            try { OddLabelsFix.InstallCommand(); }
            catch (Exception e) { Plugin.Log.LogWarning(OddLabelsFix.Tag + "命令の追加で落ちた: " + e.Message); }
        }
    }
}
