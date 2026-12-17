using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// Everheim の設定をゲームの中で変える画面（2026-11-14・案 A）。
    ///
    /// 作者の言葉:「これを利用もしくは参考にして、ここにmodの設定盛り込めるようにするのはどう？サーバーはともかく、クライアントでソロで遊びたい場合便利じゃない？」
    /// 作者の選択: 「A Everheimだけ」「並べる項目は Claude が選ぶ」。
    ///
    /// 入口: EpicLoot の「Mod設定」ボタン。これは共通の入口（GameObject `ModQuickConfigLauncher` の部品 `QuickConfigBroker`・
    ///   `Register(string, Action)`・契約の版 2）で、ここへ「Everheim」を1行登録する（EpicLoot の Common/ConfigUILauncher を逆コンパイルで確認）。
    /// 見た目: EpicLoot の木の板（prefab `QuickConfigPanel`）と行の雛形（`Page_Balance` の見出し・チェック・スライダーの行）を借りて組む。
    ///   最後に EpicLoot 自身の `QuickConfigStyle.Apply` を当てるので、EpicLoot の画面と同じ見た目になる。
    /// ソロと自分がホストのワールド（ZNet が無い・ZNet.IsServer）では変えられる。他人のサーバーに客として入っている間は、
    ///   サーバーが配った値（ServerConfig・GlobalKeys `everheim_cfg`）を見せるだけで、触れない。
    /// 並べる項目は推奨で選んだ（作者未決裁）。足す・消すは下の Items の1行。
    /// </summary>
    public static class ModSettingsConfig
    {
        public const string Section = "251_ModSettings";
        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "EpicLoot の「Mod設定」の一覧に Everheim を足し、主な設定をゲームの中で変えられるようにする。クライアントだけで効く。");
        }

        internal static bool On => Enabled == null || Enabled.Value;
    }

    internal static class ModSettings
    {
        internal const string LauncherObject = "ModQuickConfigLauncher";
        internal const string EntryName = "Everheim";

        internal enum Kind { Header, Bool, Float, Int }

        internal sealed class Item
        {
            internal Kind Kind;
            internal string Label;
            internal Func<ConfigEntryBase> Entry;
            internal string ServerKey;
            internal float Min, Max, Step;
            internal bool Right;
        }

        private static Item H(string label, bool right = false) => new Item { Kind = Kind.Header, Label = label, Right = right };
        private static Item B(string label, Func<ConfigEntryBase> e, string key, bool right = false) => new Item { Kind = Kind.Bool, Label = label, Entry = e, ServerKey = key, Right = right };
        private static Item F(string label, Func<ConfigEntryBase> e, string key, float min, float max, float step, bool right = false) => new Item { Kind = Kind.Float, Label = label, Entry = e, ServerKey = key, Min = min, Max = max, Step = step, Right = right };
        private static Item I(string label, Func<ConfigEntryBase> e, string key, int min, int max, bool right = false) => new Item { Kind = Kind.Int, Label = label, Entry = e, ServerKey = key, Min = min, Max = max, Step = 1, Right = right };

        // 並べる項目（推奨で選んだ・作者未決裁）。ソロで遊ぶときに変えたくなりそうなもの
        internal static readonly Item[] Items =
        {
            H("死んだとき"),
            B("スキルの減りを固定のレベルにする", () => DeathPenaltyConfig.Enabled, "dpOn"),
            F("死んだときに減るスキルのレベル", () => DeathPenaltyConfig.LevelsLost, "dpLevels", 0f, 5f, 0.5f),
            B("死んだときに持ち物を一部残す", () => DeathDropsConfig.Enabled, "ddOn"),
            B("装備中の物を残す", () => DeathDropsConfig.KeepEquipped, "ddEq"),
            B("ホットバーの物を残す", () => DeathDropsConfig.KeepHotbar, "ddHb"),

            H("生き物の星"),
            I("星の上限", () => CreatureLevelsConfig.MaxStars, "lvlMax", 0, 10),
            F("星1つで増える体力 %", () => CreatureLevelsConfig.HealthPerStarPercent, "hpStar", 0f, 500f, 10f),
            F("星1つで増える攻撃 %", () => CreatureLevelsConfig.DamagePerStarPercent, "dmgStar", 0f, 500f, 10f),

            H("ボス"),
            B("ボスの体力を上げる", () => BossHealthConfig.Enabled, "bhEnabled"),
            B("ボスの新しい技", () => BossFightsConfig.Enabled, "bossEnabled"),
            B("ボスの連携攻撃", () => ComboConfig.Enabled, "comboOn"),
            B("ボスの技の順番を読めなくする", () => UnpredictableConfig.Enabled, "unpEnabled"),

            H("ドロップ", true),
            F("敵のドロップの倍率", () => LootControlConfig.CreatureLootMultiplier, "lootMult", 0f, 10f, 0.5f, true),
            F("ボスのドロップの倍率", () => LootControlConfig.BossLootMultiplier, "lootMultBoss", 0f, 10f, 0.5f, true),

            H("土地", true),
            B("極北の体温", () => DeepNorthConfig.Enabled, "dnwOn", true),
            B("山の吹雪", () => MountainWhiteoutConfig.Enabled, "mwOn", true),
            F("吹雪の起きやすさ", () => MountainWhiteoutConfig.Chance, "mwChance", 0f, 1f, 0.05f, true),
            B("沼の泥で重い防具ほど遅くなる", () => SwampMireConfig.Enabled, "smOn", true),
            B("ベリーを植えられる", () => BerryFarmingConfig.Enabled, "berryOn", true),
        };

        /// <summary>客としてサーバーに入っている（ソロでもホストでもない）。この間は読むだけ。</summary>
        internal static bool ReadOnly => ZNet.instance != null && !ZNet.instance.IsServer();

        // ── 入口への登録
        private static Component _broker;

        internal static void TryRegister()
        {
            if (!ModSettingsConfig.On) return;
            try
            {
                if (_broker == null)
                {
                    GameObject go = GameObject.Find(LauncherObject);
                    if (go == null) return;   // EpicLoot が居ないか、まだ作っていない
                    foreach (Component c in go.GetComponents<Component>())
                    {
                        if (c != null && c.GetType().Name == "QuickConfigBroker") { _broker = c; break; }
                    }
                    if (_broker == null) return;
                }
                Type t = _broker.GetType();
                MethodInfo isReg = t.GetMethod("IsRegistered", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string) }, null);
                if (isReg != null && (bool)isReg.Invoke(_broker, new object[] { EntryName })) return;
                MethodInfo reg = t.GetMethod("Register", BindingFlags.Instance | BindingFlags.Public, null, new[] { typeof(string), typeof(Action) }, null);
                if (reg == null)
                {
                    FirstN.Log("ModSettings.noreg", 1, "[Everheim] Mod設定の入口に Register が無い。Everheim の設定画面は出さない");
                    return;
                }
                reg.Invoke(_broker, new object[] { EntryName, (Action)ModSettingsPanel.Open });
                Plugin.Log.LogInfo("[Everheim] Mod設定の一覧に Everheim を登録した");
            }
            catch (Exception ex)
            {
                FirstN.Log("ModSettings.regfail", 3, "[Everheim] Mod設定への登録に失敗: " + ex.Message);
            }
        }

        // ── 値の読み書き
        internal static object LocalValue(Item it) => it.Entry()?.BoxedValue;

        internal static object ShownValue(Item it)
        {
            object local = LocalValue(it);
            if (!ReadOnly || it.ServerKey == null || !ServerConfig.HasServerValues) return local;
            switch (it.Kind)
            {
                case Kind.Bool:
                    return ServerConfig.GetString(it.ServerKey, (local is bool b && b) ? "1" : "0") == "1";
                case Kind.Float:
                    return ServerConfig.GetFloat(it.ServerKey, local is float f ? f : 0f);
                case Kind.Int:
                    return ServerConfig.GetInt(it.ServerKey, local is int i ? i : 0);
            }
            return local;
        }

        internal static string Format(Item it, float v)
        {
            if (it.Kind == Kind.Int) return Mathf.RoundToInt(v).ToString(CultureInfo.InvariantCulture);
            return it.Step >= 1f ? v.ToString("0", CultureInfo.InvariantCulture)
                 : it.Step >= 0.1f ? v.ToString("0.0#", CultureInfo.InvariantCulture)
                 : v.ToString("0.00", CultureInfo.InvariantCulture);
        }

        internal static float Snap(Item it, float v)
        {
            v = Mathf.Clamp(v, it.Min, it.Max);
            if (it.Step > 0f) v = Mathf.Round((v - it.Min) / it.Step) * it.Step + it.Min;
            return Mathf.Clamp(v, it.Min, it.Max);
        }
    }

    /// <summary>画面そのもの。EpicLoot の部品を借りて組む。</summary>
    internal static class ModSettingsPanel
    {
        private const string RootName = "EverheimModSettings";
        private static GameObject _root;
        private static TMP_Text _status;
        private static readonly Dictionary<ModSettings.Item, object> Staged = new Dictionary<ModSettings.Item, object>();
        private static readonly List<Action> Syncs = new List<Action>();

        internal static bool IsOpen => _root != null && _root.activeSelf;

        private static GameObject LoadEpicLootAsset(string name)
        {
            Type el = AccessTools.TypeByName("EpicLoot.EpicLoot");
            MethodInfo m = el != null ? AccessTools.Method(el, "LoadAsset") : null;
            if (m == null) return null;
            return m.MakeGenericMethod(typeof(GameObject)).Invoke(null, new object[] { name }) as GameObject;
        }

        private static Transform Parent()
        {
            GameObject front = GameObject.Find("CustomGUIFront");
            if (front != null) return front.transform;
            var go = new GameObject("EverheimModSettingsCanvas", typeof(RectTransform));
            UnityEngine.Object.DontDestroyOnLoad(go);
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 30000;
            var scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
            go.AddComponent<GraphicRaycaster>();
            return go.transform;
        }

        internal static void Open()
        {
            try
            {
                if (_root == null && !Build()) return;
                Staged.Clear();
                foreach (var it in ModSettings.Items)
                    if (it.Kind != ModSettings.Kind.Header) Staged[it] = ModSettings.ShownValue(it);
                _root.SetActive(true);
                _root.transform.SetAsLastSibling();
                SyncAll();
                SetStatus(ModSettings.ReadOnly ? "サーバーの設定" : "");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("[Everheim] 設定画面を開けなかった: " + ex);
            }
        }

        internal static void Close()
        {
            if (_root != null) _root.SetActive(false);
        }

        private static void SyncAll()
        {
            bool ro = ModSettings.ReadOnly;
            foreach (var s in Syncs) s();
            foreach (var cg in _root.GetComponentsInChildren<CanvasGroup>(true))
                if (cg.name.StartsWith("ev_", StringComparison.Ordinal)) { cg.interactable = !ro; cg.alpha = ro ? 0.6f : 1f; }
            SetButton("Save", !ro);
            SetButton("Finish", !ro);
        }

        private static void SetButton(string name, bool on)
        {
            Transform t = Find(_root.transform, name);
            if (t != null) t.gameObject.SetActive(on);
        }

        private static void SetStatus(string s)
        {
            if (_status != null) _status.text = s ?? "";
        }

        private static void Save(bool close)
        {
            if (ModSettings.ReadOnly) { SetStatus("サーバーの設定"); return; }
            int changed = 0;
            foreach (var kv in Staged)
            {
                ConfigEntryBase e = kv.Key.Entry();
                if (e == null || Equals(e.BoxedValue, kv.Value)) continue;
                e.BoxedValue = kv.Value;
                changed++;
            }
            if (changed > 0) Plugin.Log.LogInfo($"[Everheim] 設定画面で {changed} 項目を変えた");
            SetStatus(Localization.instance != null ? Localization.instance.Localize("$mod_epicloot_cfg_saved") : "");
            if (close) Close();
        }

        private static Transform Find(Transform root, string name)
        {
            if (root.name == name) return root;
            foreach (Transform c in root)
            {
                Transform r = Find(c, name);
                if (r != null) return r;
            }
            return null;
        }

        private static void Caption(Transform button, string token)
        {
            if (button == null) return;
            TMP_Text t = button.GetComponentInChildren<TMP_Text>(true);
            if (t != null) t.text = Localization.instance != null ? Localization.instance.Localize(token) : token;
        }

        private static void Wire(Transform button, Action a)
        {
            Button b = button != null ? button.GetComponent<Button>() : null;
            if (b == null) return;
            b.onClick.RemoveAllListeners();
            b.onClick.AddListener(() => a());
        }

        private static bool Build()
        {
            GameObject panelPrefab = LoadEpicLootAsset("QuickConfigPanel");
            GameObject pagePrefab = LoadEpicLootAsset("Page_Balance");
            if (panelPrefab == null || pagePrefab == null)
            {
                Plugin.Log.LogWarning("[Everheim] EpicLoot の画面の部品が見つからない。設定画面は出さない");
                return false;
            }
            _root = UnityEngine.Object.Instantiate(panelPrefab, Parent(), false);
            _root.name = RootName;
            Stretch(_root);
            _root.AddComponent<ModSettingsEscape>();

            Transform panel = Find(_root.transform, "Panel") ?? _root.transform;
            TMP_Text title = Find(panel, "Title")?.GetComponent<TMP_Text>();
            if (title != null) title.text = "Everheim";
            _status = Find(panel, "Status")?.GetComponent<TMP_Text>();
            Wire(Find(panel, "Close"), Close);
            SetButton("Back", false);
            SetButton("Next", false);
            SetButton("Reset", false);
            Transform save = Find(panel, "Save");
            Transform finish = Find(panel, "Finish");
            Caption(save, "$mod_epicloot_cfg_save");
            Caption(finish, "$mod_epicloot_cfg_finish");
            Wire(save, () => Save(false));
            Wire(finish, () => Save(true));

            Transform pages = Find(panel, "Pages") ?? panel;
            GameObject page = UnityEngine.Object.Instantiate(pagePrefab, pages, false);
            page.name = "Page_Everheim";
            Stretch(page);
            Transform left = Find(page.transform, "Left");
            Transform right = Find(page.transform, "Right");
            Transform header = Find(left, "Row_Header");
            Transform toggleRow = Find(left, "HealthCriticalEffectsEnabled");
            Transform sliderRow = Find(left, "GlobalDropRateModifier");
            if (left == null || right == null || header == null || toggleRow == null || sliderRow == null)
            {
                Plugin.Log.LogWarning("[Everheim] EpicLoot のページの形が想定と違う。設定画面は出さない");
                UnityEngine.Object.Destroy(_root);
                _root = null;
                return false;
            }

            // 雛形を取り分けてから、元の行を全部消す
            Transform hold = new GameObject("ev_templates", typeof(RectTransform)).transform;
            hold.SetParent(page.transform, false);
            hold.gameObject.SetActive(false);
            header.SetParent(hold, false);
            toggleRow.SetParent(hold, false);
            sliderRow.SetParent(hold, false);
            ClearChildren(left);
            ClearChildren(right);

            Syncs.Clear();
            foreach (var it in ModSettings.Items)
            {
                Transform col = it.Right ? right : left;
                switch (it.Kind)
                {
                    case ModSettings.Kind.Header: AddHeader(header, col, it); break;
                    case ModSettings.Kind.Bool: AddToggle(toggleRow, col, it); break;
                    default: AddSlider(sliderRow, col, it); break;
                }
            }

            // EpicLoot の画面と同じ見た目に（フォント・材質）
            try
            {
                Type style = AccessTools.TypeByName("EpicLoot.QuickConfig.QuickConfigStyle");
                AccessTools.Method(style, "Apply")?.Invoke(null, new object[] { _root });
            }
            catch (Exception ex)
            {
                FirstN.Log("ModSettings.style", 1, "[Everheim] 設定画面の見た目を EpicLoot に揃えられなかった: " + ex.Message);
            }
            _root.SetActive(false);
            return true;
        }

        private static void ClearChildren(Transform t)
        {
            var list = new List<GameObject>();
            foreach (Transform c in t) list.Add(c.gameObject);
            foreach (var g in list) UnityEngine.Object.DestroyImmediate(g);
        }

        private static void Stretch(GameObject go)
        {
            if (go.transform is RectTransform rt)
            {
                rt.anchorMin = Vector2.zero;
                rt.anchorMax = Vector2.one;
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                rt.localScale = Vector3.one;
            }
        }

        private static GameObject Clone(Transform template, Transform col, string name, string label)
        {
            GameObject go = UnityEngine.Object.Instantiate(template.gameObject, col, false);
            go.name = name;
            go.SetActive(true);
            TMP_Text l = Find(go.transform, "Label")?.GetComponent<TMP_Text>();
            if (l != null) l.text = label;
            return go;
        }

        private static void AddHeader(Transform template, Transform col, ModSettings.Item it)
        {
            Clone(template, col, "Row_Header", it.Label);
        }

        private static void AddToggle(Transform template, Transform col, ModSettings.Item it)
        {
            GameObject go = Clone(template, col, "ev_" + it.Label, it.Label);
            go.AddComponent<CanvasGroup>();
            Toggle tg = Find(go.transform, "Toggle")?.GetComponent<Toggle>();
            if (tg == null) return;
            tg.onValueChanged.RemoveAllListeners();
            tg.onValueChanged.AddListener(v => Staged[it] = v);
            Syncs.Add(() => tg.SetIsOnWithoutNotify(Staged.TryGetValue(it, out var o) && o is bool b && b));
        }

        private static void AddSlider(Transform template, Transform col, ModSettings.Item it)
        {
            GameObject go = Clone(template, col, "ev_" + it.Label, it.Label);
            go.AddComponent<CanvasGroup>();
            Slider sl = Find(go.transform, "Slider")?.GetComponent<Slider>();
            TMP_InputField field = Find(go.transform, "Value")?.GetComponent<TMP_InputField>();
            bool whole = it.Kind == ModSettings.Kind.Int;

            Func<float> cur = () =>
            {
                if (!Staged.TryGetValue(it, out var o)) return it.Min;
                if (o is int i) return i;
                if (o is float f) return f;
                return it.Min;
            };
            Action<float> set = v =>
            {
                v = ModSettings.Snap(it, v);
                Staged[it] = whole ? (object)Mathf.RoundToInt(v) : v;
                if (sl != null) sl.SetValueWithoutNotify(v);
                if (field != null && !field.isFocused) field.SetTextWithoutNotify(ModSettings.Format(it, v));
            };

            if (sl != null)
            {
                sl.minValue = it.Min;
                sl.maxValue = it.Max;
                sl.wholeNumbers = whole;
                sl.onValueChanged.RemoveAllListeners();
                sl.onValueChanged.AddListener(v => set(v));
            }
            if (field != null)
            {
                field.contentType = whole ? TMP_InputField.ContentType.IntegerNumber : TMP_InputField.ContentType.DecimalNumber;
                field.onEndEdit.RemoveAllListeners();
                field.onEndEdit.AddListener(s =>
                {
                    if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v)) set(v);
                    else set(cur());
                });
            }
            Syncs.Add(() =>
            {
                float v = cur();
                if (sl != null) sl.SetValueWithoutNotify(v);
                if (field != null) field.SetTextWithoutNotify(ModSettings.Format(it, v));
            });
        }
    }

    /// <summary>Escape で閉じる。</summary>
    internal sealed class ModSettingsEscape : MonoBehaviour
    {
        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.Escape)) ModSettingsPanel.Close();
        }
    }

    // 画面が開いている間は、Escape をポーズメニューに渡さない（EpicLoot の設定画面と同じ扱い）
    [HarmonyPatch(typeof(Menu), "Update")]
    internal static class ModSettings_MenuEscape_Patch
    {
        private static bool Prefix() => !ModSettingsPanel.IsOpen;
    }

    // 入口への登録。EpicLoot が入口を作るのは自分の起動の中なので、タイトル画面とポーズメニューが出るたびに試す（重ねて登録はしない）
    [HarmonyPatch(typeof(FejdStartup), "Start")]
    internal static class ModSettings_FejdStartup_Patch
    {
        private static void Postfix() => ModSettings.TryRegister();
    }

    [HarmonyPatch(typeof(Menu), "Start")]
    internal static class ModSettings_MenuStart_Patch
    {
        private static void Postfix() => ModSettings.TryRegister();
    }
}
