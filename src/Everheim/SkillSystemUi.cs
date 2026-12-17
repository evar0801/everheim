using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Everheim
{
    /// <summary>
    /// 105_SkillSystem の画面。バニラのスキル画面（`SkillsDialog`）を広げる。部品は全部バニラの物を実行中に複製する（Jotunn なし・画像の同梱なし）。
    ///   ・スキルの各行の右に「＋」（そのスキルのレベルを仮で1つ買う）と、技の印（そのスキルに技が表にあるときだけ）。
    ///     買った分と仮の分は、バニラの緑の「+N」（bonustext）に出る＝読み方の説明文は置かない（作者の決まり: 作る画面に説明の文を入れない）。
    ///   ・右に能力値の欄: 1行目 SP（数値＝残り・下のバー＝次の SP までの進み）、7行の能力値（数値・仮の分は緑の「+N」・「＋」）、
    ///     下に「決定」「取り消し」「振り直し」（振り直しは払う品のアイコンと数）。
    /// </summary>
    internal static class SkillSystemUi
    {
        private const string Root = "everheim_ss_panel";
        private const string Plus = "everheim_ss_plus";
        private const string Pips = "everheim_ss_pips";

        private static readonly int[] PendAttr = new int[7];
        private static readonly Dictionary<Skills.SkillType, int> PendLv = new Dictionary<Skills.SkillType, int>();
        private static GameObject _panel;
        private static readonly List<GameObject> _attrRows = new List<GameObject>();
        private static GameObject _spRow;
        // ステップ・ラバ・挑発の行は 2026-11-19 にスキル開放のページ（SkillUnlock.cs）へ移した
        //（作者「ここにアクティブスキルとDAD参考にしたやつ以外のラバみたいなやつらを個々の新設ページにまとめよう」）。ここは SP と DaD の7能力値だけ。
        private static Button _ok, _cancel, _respec;
        internal static string LastBuild = "";

        private static readonly Skills.SkillType[] AttrIcon =
        {
            Skills.SkillType.Clubs, Skills.SkillType.Blocking, Skills.SkillType.Run, Skills.SkillType.Bows,
            Skills.SkillType.ElementalMagic, Skills.SkillType.BloodMagic, Skills.SkillType.Pickaxes,
        };

        internal static string AttrName(Attr a)
        {
            bool ja = Localization.instance != null && Localization.instance.GetSelectedLanguage() == "Japanese";
            switch (a)
            {
                case Attr.Strength: return ja ? "力" : "Strength";
                case Attr.Vigor: return ja ? "活力" : "Vigor";
                case Attr.Agility: return ja ? "敏捷" : "Agility";
                case Attr.Dexterity: return ja ? "器用さ" : "Dexterity";
                case Attr.Will: return ja ? "意志" : "Will";
                case Attr.Knowledge: return ja ? "知識" : "Knowledge";
                default: return ja ? "手腕" : "Resourcefulness";
            }
        }

        internal static bool Ja() => Localization.instance != null && Localization.instance.GetSelectedLanguage() == "Japanese";

        /// <summary>能力値の行のツールチップ（効きの数値だけ）。</summary>
        private static string AttrTip(Player p, Attr a, int[] at)
        {
            bool ja = Ja();
            // 効きは能力値の曲線（AttrCurves・DaD の形）で、仮に振った分も入れて出す
            Func<string, ConfigEntryF, float> v = (k, e) => AttrCurves.Effect(at, a, k, e.E);
            switch (a)
            {
                case Attr.Strength: return $"{(ja ? "近接の物理ダメージ" : "Melee physical damage")} +{v("StrM", SkillSystemConfig.StrMeleePct):0.#}%\n{(ja ? "運べる重さ" : "Carry weight")} +{v("StrC", SkillSystemConfig.StrCarry):0.#}"
                    + (SkillSystemConfig.Dad() ? $"\n{(ja ? "最大体力（活力と合わせて）" : "Max health (with Vigor)")} +{v("VigH", SkillSystemConfig.VigHp):0.#}" : "");
                case Attr.Vigor: return $"{(ja ? "最大体力" : "Max health")} +{v("VigH", SkillSystemConfig.VigHp):0.#}\n{(ja ? "体力の回復" : "Health regen")} +{v("VigR", SkillSystemConfig.VigRegenPct):0.#}%";
                case Attr.Agility: return $"{(ja ? "最大スタミナ" : "Max stamina")} +{v("AgiS", SkillSystemConfig.AgiStamina):0.#}\n{(ja ? "回避のスタミナ" : "Dodge stamina")} -{v("AgiD", SkillSystemConfig.AgiDodgePct):0.#}%\n{(ja ? "移動速度" : "Movement speed")} +{v("AgiV", SkillSystemConfig.AgiSpeedPct):0.##}%";
                case Attr.Dexterity: return $"{(ja ? "弓・クロスボウのダメージ" : "Bow / crossbow damage")} +{v("DexR", SkillSystemConfig.DexRangedPct):0.#}%\n{(ja ? "引き・装填の速さ" : "Draw / reload speed")} +{v("DexD", SkillSystemConfig.DexDrawPct):0.#}%\n{(ja ? "攻撃のスタミナ" : "Attack stamina")} -{v("DexS", SkillSystemConfig.DexStaminaPct):0.#}%";
                case Attr.Will: return $"{(ja ? "魔法のスキル" : "Magic skill")} +{v("WilM", SkillSystemConfig.WillMagicPct):0.#}";
                case Attr.Knowledge: return $"{CastSpeed.Label(ja)} +{v("KnoE", SkillSystemConfig.KnoEitrPct):0.#}%";
                default: return $"{(ja ? "採集でもう1つ" : "Extra harvest chance")} +{v("ResP", SkillSystemConfig.ResPickPct):0.#}%\n{(ja ? "装備の付け外しの速さ" : "Equip speed")} +{v("ResA", SkillSystemConfig.ResActPct):0.#}%\n{(ja ? "物へのダメージ" : "Damage to objects")} +{v("ResO", SkillSystemConfig.ResObjPct):0.#}%";
            }
        }

        private struct ConfigEntryF
        {
            public BepInEx.Configuration.ConfigEntry<float> E;
            public static implicit operator ConfigEntryF(BepInEx.Configuration.ConfigEntry<float> e) => new ConfigEntryF { E = e };
        }

        /// <summary>配置のファイルが書き換わったら組み直す（ゲームを落とさずに詰めるため・2026-11-14 作者「毎回ゲームを落としていたら終わらないよ！」）。</summary>
        internal static void Rebuild()
        {
            if (_panel != null) UnityEngine.Object.Destroy(_panel);
            _panel = null;
            _attrRows.Clear();
            InventoryGui g = InventoryGui.instance;
            if (g != null && g.m_skillsDialog != null)
                foreach (Transform t in g.m_skillsDialog.m_listRoot.GetComponentsInChildren<Transform>(true).Where(t => t.name == Plus || t.name == Pips).ToList())
                {
                    // Destroy はフレームの終わりまで残るので、名前を変えて隠してから消す（同じフレームの作り直しが古い「＋」を拾って使い回し、そのあと消されていた）
                    t.name = "_dead";
                    t.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(t.gameObject);
                }
            Refresh();
        }

        internal static void ClearPending()
        {
            for (int i = 0; i < 7; i++) PendAttr[i] = 0;
            PendLv.Clear();
        }

        private static int PendCost(Player p, SkillState st) => SkillSystem.PendingCost(p, st, PendAttr, PendLv);

        // ---------------- 部品の複製 ----------------

        internal static Button CloneButton(Transform parent, string name, string label, float w, float h)
        {
            InventoryGui g = InventoryGui.instance;
            if (g == null || g.m_craftButton == null) return null;
            GameObject go = UnityEngine.Object.Instantiate(g.m_craftButton.gameObject, parent);
            go.name = name;
            go.SetActive(true);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.sizeDelta = new Vector2(w, h);
            foreach (UIGamePad gp in go.GetComponentsInChildren<UIGamePad>(true)) UnityEngine.Object.Destroy(gp);
            foreach (UITooltip tt in go.GetComponentsInChildren<UITooltip>(true)) UnityEngine.Object.Destroy(tt);
            Button b = go.GetComponent<Button>();
            b.onClick = new Button.ButtonClickedEvent();
            b.interactable = true;
            TMP_Text t = go.GetComponentInChildren<TMP_Text>(true);
            if (t != null) StyleText(t, label, label == "+" ? "plusFont" : "btnFont", label == "+" ? 22f : 18f);
            return b;
        }

        /// <summary>文字を枠に収める設定（はみ出しを切らない・折り返さない・余白なし）。大きさは配置のファイルから。</summary>
        internal static void StyleText(TMP_Text t, string label, string fontKey, float fontDefault)
        {
            t.text = label;
            t.enableAutoSizing = false;
            t.fontSize = SsLayout.Get(fontKey, fontDefault);
            t.overflowMode = TextOverflowModes.Overflow;
            t.enableWordWrapping = false;
            t.margin = Vector4.zero;
            t.alignment = TextAlignmentOptions.Center;
            var rt = t.rectTransform;
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
        }

        internal static void SetRect(GameObject go, float x, float y, float w, float h)
        {
            var rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, y);
            if (w > 0f) rt.sizeDelta = new Vector2(w, h);
        }

        // ---------------- 組み立て ----------------

        private static void Build(SkillsDialog dlg)
        {
            if (_panel != null) return;
            RectTransform dlgRt = (RectTransform)dlg.transform;
            // 背景: スキル画面の中で一番大きい Image（木の板）を写す
            // 画面全体のぼかし（blur）を除き、木の板の画像（sprite 名に wood / panel）を優先する
            Image bg = FindBackground(dlg);
            _panel = new GameObject(Root, typeof(RectTransform));
            _panel.transform.SetParent(bg != null ? bg.transform.parent : dlg.transform, false);
            float rowH = SsLayout.Get("rowH", 0f) > 0f ? SsLayout.Get("rowH", 0f) : Mathf.Max(28f, dlg.m_spacing);
            BuildRest(dlg, dlgRt, bg, rowH);
        }

        /// <summary>スキル画面の木の板（画面全体のぼかしを除き、sprite 名に wood / panel のものを優先）。</summary>
        internal static Image FindBackground(SkillsDialog dlg)
        {
            List<Image> imgs = dlg.GetComponentsInChildren<Image>(true)
                .Where(i => i.transform != dlg.m_listRoot && !i.transform.IsChildOf(dlg.m_listRoot)
                            && i.name.IndexOf("blur", StringComparison.OrdinalIgnoreCase) < 0
                            && i.name.IndexOf("darken", StringComparison.OrdinalIgnoreCase) < 0)
                .OrderByDescending(i => ((RectTransform)i.transform).rect.width * ((RectTransform)i.transform).rect.height)
                .ToList();
            Plugin.Log.LogInfo($"{SkillSystem.Tag} 背景の候補: " + string.Join(", ", imgs.Take(8).Select(i => i.name + "(" + (i.sprite != null ? i.sprite.name : "-") + ")")));
            return imgs.FirstOrDefault(i => i.sprite != null && (i.sprite.name.IndexOf("wood", StringComparison.OrdinalIgnoreCase) >= 0
                                                                   || i.sprite.name.IndexOf("panel", StringComparison.OrdinalIgnoreCase) >= 0))
                       ?? imgs.FirstOrDefault();
        }

        private static void BuildRest(SkillsDialog dlg, RectTransform dlgRt, Image bg, float rowH)
        {
            float width = SsLayout.Get("width", 360f), height = rowH * 8f + SsLayout.Get("extraH", 120f) + SsLayout.Get("btnH", 34f) + 6f;   // 3段目（技の一覧）の分を足した（2026-11-24）
            var prt = (RectTransform)_panel.transform;
            RectTransform anchorRt = bg != null ? (RectTransform)bg.transform : dlgRt;
            prt.anchorMin = prt.anchorMax = new Vector2(0.5f, 0.5f);
            prt.pivot = new Vector2(0f, 1f);
            Vector3 right = anchorRt.localPosition + new Vector3(anchorRt.rect.xMax + SsLayout.Get("gap", 12f), anchorRt.rect.yMax + SsLayout.Get("offsetY", 0f), 0f);
            prt.localPosition = right;
            prt.sizeDelta = new Vector2(width, height);
            if (bg != null)
            {
                GameObject b = UnityEngine.Object.Instantiate(bg.gameObject, _panel.transform);
                foreach (Transform ch in b.transform.Cast<Transform>().ToList()) UnityEngine.Object.Destroy(ch.gameObject);
                var brt = (RectTransform)b.transform;
                brt.anchorMin = Vector2.zero; brt.anchorMax = Vector2.one; brt.offsetMin = Vector2.zero; brt.offsetMax = Vector2.zero;
                b.name = "bg";
            }
            float pad = SsLayout.Get("pad", 14f);
            float x = pad, y = -pad, rowW = width - pad * 2f - SsLayout.Get("plusW", 30f) - 10f;
            _spRow = Row(dlg, _panel.transform, x, y, rowW, rowH, null, -1);
            y -= rowH + 6f;
            _attrRows.Clear();
            for (int i = 0; i < 7; i++)
            {
                _attrRows.Add(Row(dlg, _panel.transform, x, y, rowW, rowH, AttrIcon[i], i));
                y -= rowH;
            }
            y -= 10f;
            float bw = (width - pad * 2f - 16f) / 3f;
            float bh = SsLayout.Get("btnH", 34f);
            _ok = CloneButton(_panel.transform, "ok", Ja() ? "決定" : "Apply", bw, bh);
            _cancel = CloneButton(_panel.transform, "cancel", Ja() ? "取り消し" : "Cancel", bw, bh);
            _respec = CloneButton(_panel.transform, "respec", Ja() ? "振り直し" : "Reset", bw, bh);
            if (_ok != null) { SetRect(_ok.gameObject, x, y, 0, 0); _ok.onClick.AddListener(OnOk); }
            Button tech = CloneButton(_panel.transform, "everheim_ss_tech", Ja() ? "技" : "Techniques", bw, bh);
            if (tech != null) { SetRect(tech.gameObject, x, y - bh - 6f, 0, 0); tech.onClick.AddListener(SkillLoadout.Open); }
            // 技の右・取り消しの下（2026-11-19 作者「技の右、取り消しの下に空きスペースがあるから、そこをスキル開放ページにしよう」）
            Button unlock = CloneButton(_panel.transform, "everheim_ss_unlock", Ja() ? "スキル開放" : "Skills", bw, bh);
            if (unlock != null) { SetRect(unlock.gameObject, x + bw + 8f, y - bh - 6f, 0, 0); unlock.onClick.AddListener(SkillUnlock.Open); }
            if (_cancel != null) { SetRect(_cancel.gameObject, x + bw + 8f, y, 0, 0); _cancel.onClick.AddListener(() => { ClearPending(); Refresh(); }); }
            if (_respec != null)
            {
                SetRect(_respec.gameObject, x + (bw + 8f) * 2f, y, 0, 0);
                _respec.onClick.AddListener(OnRespec);
            }
            // 振り直しの下は呪文帳の窓（2026-11-23 作者「振り直しに必要なスルトリングの核の数はここに置く必要はない…いま数が描かれている場所に魔法ページボタンを置こう」。
            // 払う品の数は、振り直しを押したときの確認の窓に出す）
            Button magic = CloneButton(_panel.transform, "everheim_ss_magic", Ja() ? "魔法" : "Magic", bw, bh);
            if (magic != null)
            {
                SetRect(magic.gameObject, x + (bw + 8f) * 2f, y - bh - 6f, 0, 0);
                magic.onClick.AddListener(() => MagicUI.SpellBookWindow.Open(MagicUI.SpellBookWindow.PageList));
            }
            // 3段目: 技の一覧（2026-11-24 作者「全構成で使えるモーションとスキルに関する情報をまとめたページ」「技のページ、並列セッションで作って」・TechniquePage.cs）
            // 3段目の右半分はステータスの窓（2026-11-27 作者「スキル画面を開いてどこかに、自身のステータスを詳細に見れるUI画面を追加してほしい」・StatusScreen.cs）
            float half = (width - pad * 2f - 8f) / 2f;
            Button moves = CloneButton(_panel.transform, "everheim_ss_moves", Ja() ? "技の一覧" : "Move List", half, bh);
            if (moves != null) { SetRect(moves.gameObject, x, y - (bh + 6f) * 2f, 0, 0); moves.onClick.AddListener(TechniquePage.Open); }
            Button status = CloneButton(_panel.transform, "everheim_ss_status", Ja() ? "ステータス" : "Status", half, bh);
            if (status != null) { SetRect(status.gameObject, x + half + 8f, y - (bh + 6f) * 2f, 0, 0); status.onClick.AddListener(StatusScreen.Open); }
            LastBuild = $"panel ok rows={_attrRows.Count} buttons={(_ok != null ? 1 : 0) + (_cancel != null ? 1 : 0) + (_respec != null ? 1 : 0)} bg={(bg != null ? bg.name : "-")}";
            Plugin.Log.LogInfo($"{SkillSystem.Tag} 画面を組んだ: {LastBuild}");
        }

        /// <summary>スキルの行（m_elementPrefab）を写して、能力値または SP の行にする。attr = -1 は SP の行。</summary>
        private static GameObject Row(SkillsDialog dlg, Transform parent, float x, float y, float w, float h, Skills.SkillType? icon, int attr)
        {
            GameObject go = UnityEngine.Object.Instantiate(dlg.m_elementPrefab, parent);
            go.name = attr < 0 ? "sp" : "attr" + attr;
            go.SetActive(true);
            foreach (UIGamePad gp in go.GetComponentsInChildren<UIGamePad>(true)) UnityEngine.Object.Destroy(gp);
            foreach (Button b in go.GetComponentsInChildren<Button>(true)) b.onClick = new Button.ButtonClickedEvent();
            SetRect(go, x, y, w, h);
            Image img = Utils.FindChild(go.transform, "icon")?.GetComponent<Image>();
            if (img != null)
            {
                Player p = Player.m_localPlayer;
                Skills.SkillDef def = icon.HasValue && p != null ? p.GetSkills().m_skills.FirstOrDefault(s => s.m_skill == icon.Value) : null;
                if (def != null) img.sprite = def.m_icon;
                else if (attr < 0) img.enabled = false;
            }
            if (attr >= 0)
            {
                Button plus = CloneButton(go.transform, Plus, "+", SsLayout.Get("plusW", 30f), h - 4f);
                if (plus != null)
                {
                    var rt = (RectTransform)plus.transform;
                    rt.anchorMin = rt.anchorMax = new Vector2(1f, 0.5f);
                    rt.pivot = new Vector2(0f, 0.5f);
                    rt.anchoredPosition = new Vector2(6f, 0f);
                    int a = attr;
                    plus.onClick.AddListener(() => { PendAttr[a]++; if (!Affordable()) PendAttr[a]--; Refresh(); });
                }
            }
            return go;
        }

        // ラバの各ランクの名前とセリフ（7 Days to Die の Pack Mule のオマージュ・文言は Everheim のもの）
        private static readonly string[] MuleTitleJa = { "荷運び見習い", "荷運び", "運び屋", "剛力の運び屋", "歩くラバ" };
        private static readonly string[] MuleLineJa =
        {
            "荷の重さに、背中が慣れてきた。",
            "ラバのように、文句も言わずに運ぶ。",
            "積み方ひとつで、荷は軽くなる。",
            "背負える分だけ、遠くへ行ける。",
            "もはや荷は体の一部だ。",
        };
        private static readonly string[] MuleTitleEn = { "Pack Hand", "Porter", "Hauler", "Strong Hauler", "Walking Mule" };
        private static readonly string[] MuleLineEn =
        {
            "Your back is getting used to the load.",
            "Like a mule, you carry without complaint.",
            "Pack it right, and the load grows lighter.",
            "The more you can carry, the farther you can go.",
            "The load is part of you now.",
        };

        /// <summary>ラバの各ランク（スキル開放のページの説明の窓・SkillUnlock.cs）。</summary>
        internal static string MuleTip(SkillState st0)
        {
            bool ja = Ja();
            int rank = st0 == null ? 0 : st0.Mule, pending = 0;
            int strNow = st0 == null ? 0 : st0.Attrs[(int)Attr.Strength] + PendAttr[(int)Attr.Strength];
            var sb = new System.Text.StringBuilder();
            for (int r = 1; r <= SkillSystemConfig.MuleMax; r++)
            {
                string mark = r <= rank ? "●" : r <= rank + pending ? "◐" : "○";
                sb.Append(mark).Append(' ').Append(ja ? MuleTitleJa[r - 1] : MuleTitleEn[r - 1]).Append('\n');
                sb.Append("  ").Append(ja ? MuleLineJa[r - 1] : MuleLineEn[r - 1]).Append('\n');
                int need = SkillSystemConfig.MuleStr(r);
                string str = r > rank && need > strNow ? $"<color=#FF6060>{(ja ? "力" : "STR")} {need}</color>" : $"{(ja ? "力" : "STR")} {need}";
                sb.Append("  ").Append(ja ? $"持ち物 +1段（重さ 50%）・{str}・SP {SkillSystemConfig.MuleSp(r)}"
                                          : $"+1 row (50% weight) / {str} / SP {SkillSystemConfig.MuleSp(r)}");
                if (r < SkillSystemConfig.MuleMax) sb.Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>ステップの説明（数値は Quickstep の設定から読む・2026-11-18 作者「ステップの説明がない」）。</summary>
        internal static string StepTip()
        {
            bool ja = Ja();
            float invSec = StepCancelConfig.Inv();
            string inv = invSec < 0f
                ? (ja ? "盾あり " : "with shield ") + QuickstepNum("Quickstep", "Invincibility time with shield", "0.15") + (ja ? "秒" : "s")
                : invSec == 0f ? (ja ? "なし" : "none") : ServerConfig.Num(invSec) + (ja ? "秒" : "s");
            string cancel = (StepCancelConfig.A2S() ? (ja ? "攻撃中 → ステップ" : "Attack → step") : "")
                          + (StepCancelConfig.A2S() && StepCancelConfig.S2A() ? (ja ? "／" : " / ") : "")
                          + (StepCancelConfig.S2A() ? (ja ? "ステップ中 → 攻撃" : "Step → attack") : "");
            // 続けて出す・スタミナ・飛距離（StepChain.cs・2026-11-21）
            int max = StepChainConfig.Max();
            var costs = new System.Collections.Generic.List<string>();
            for (int i = 0; i < max; i++) costs.Add(ServerConfig.Num(StepChainConfig.Cost(i)));
            string win = ServerConfig.Num(StepChainConfig.Win()), fwd = ServerConfig.Num(StepChainConfig.Fwd());
            string chain = StepChainConfig.On()
                ? (ja ? $"{win}秒以内に続けて {max}回まで\nスタミナ {string.Join(" → ", costs)}\n飛距離 前・横 ×{fwd}・後ろ ×1"
                      : $"Up to {max} in a row within {win}s\nStamina {string.Join(" → ", costs)}\nDistance front/side ×{fwd}, back ×1")
                : (ja ? "スタミナ ×" + QuickstepNum("Quickstep", "Stamina usage multiplier", "0.6") : "Stamina ×" + QuickstepNum("Quickstep", "Stamina usage multiplier", "0.6"));
            return ja
                ? $"{chain}\n無敵 {inv}\n{cancel}\nSP {SkillSystemConfig.StepSp()}"
                : $"{chain}\nI-frames {inv}\n{cancel}\nSP {SkillSystemConfig.StepSp()}";
        }

        /// <summary>挑発の説明（数値とキーだけ）。</summary>
        internal static string TauntTip()
        {
            bool ja = Ja();
            string sec = ja ? "秒" : "s";
            string dur = ServerConfig.Num(TauntConfig.Dur), slow = ServerConfig.Num(Mathf.Round((1f - TauntConfig.Speed) * 100f));
            string rad = ServerConfig.Num(TauntConfig.Rad), chc = ServerConfig.Num(Mathf.Round(TauntConfig.Chc * 100f)), hold = ServerConfig.Num(TauntConfig.Hold);
            // キーは載せた枠（Z・X・C）。載っていなければ出せない（2026-11-19 作者「枠に載せたときだけ出す」）
            int slot = ActiveBar.SlotOf(SkillSystem.Of(Player.m_localPlayer), SkillCatalog.Taunt);
            string key = slot >= 0 ? ActiveBar.KeyLabel(slot) : "-";
            return ja
                ? $"キー {key}\n{dur}秒・移動速度 -{slow}%・盾で受ける\n範囲 {rad}m・{chc}%・{hold}秒\nSP {TauntConfig.Sp}"
                : $"Key {key}\n{dur}{sec} / move speed -{slow}% / shield block\nRadius {rad}m / {chc}% / {hold}{sec}\nSP {TauntConfig.Sp}";
        }

        private static string QuickstepNum(string section, string key, string fallback)
        {
            try
            {
                if (BepInEx.Bootstrap.Chainloader.PluginInfos.TryGetValue("shudnal.Quickstep", out var info) && info?.Instance?.Config != null)
                    foreach (var kv in info.Instance.Config)
                        if (kv.Key.Section == section && kv.Key.Key == key && kv.Value?.BoxedValue != null)
                            return Convert.ToString(kv.Value.BoxedValue, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch { }
            return fallback;
        }

        private static bool Affordable()
        {
            Player p = Player.m_localPlayer;
            SkillState st = SkillSystem.Of(p);
            return st != null && PendCost(p, st) <= st.Available;
        }

        // ---------------- 更新 ----------------

        internal static void Refresh()
        {
            InventoryGui g = InventoryGui.instance;
            if (g == null || g.m_skillsDialog == null || !g.m_skillsDialog.gameObject.activeInHierarchy) return;
            Player p = Player.m_localPlayer;
            if (p != null) g.m_skillsDialog.Setup(p);
        }

        private static GameObject _itemTip;
        internal static GameObject ItemTooltipPrefab()
        {
            if (_itemTip != null) return _itemTip;
            try
            {
                InventoryGrid grid = InventoryGui.instance != null ? InventoryGui.instance.m_playerGrid : null;
                InventoryElement el = grid != null && grid.m_elementPrefab != null ? grid.m_elementPrefab.GetComponent<InventoryElement>() : null;
                if (el != null && el.m_tooltip != null) _itemTip = el.m_tooltip.m_tooltipPrefab;
            }
            catch { }
            return _itemTip;
        }

        internal static void Fill(GameObject row, string name, int value, int pending, float bar, float sub, string tip)
        {
            if (row == null) return;
            var n = Utils.FindChild(row.transform, "name")?.GetComponent<TMP_Text>();
            if (n != null) n.text = name;
            var lv = Utils.FindChild(row.transform, "leveltext")?.GetComponent<TMP_Text>();
            if (lv != null) lv.text = value.ToString();
            var bt = Utils.FindChild(row.transform, "bonustext")?.GetComponent<TMP_Text>();
            if (bt != null) { bt.gameObject.SetActive(pending > 0); if (pending > 0) bt.text = "+" + pending; }
            Utils.FindChild(row.transform, "levelbar_total")?.GetComponent<GuiBar>()?.SetValue(Mathf.Clamp01(bar));
            Utils.FindChild(row.transform, "levelbar")?.GetComponent<GuiBar>()?.SetValue(Mathf.Clamp01(bar));
            Utils.FindChild(row.transform, "currentlevel")?.GetComponent<GuiBar>()?.SetValue(Mathf.Clamp01(sub));
            UITooltip t = row.GetComponentInChildren<UITooltip>(true);
            if (t != null)
            {
                // 2026-11-18 作者「スキル説明が見にくすぎる」: 行の写し元（スキル画面）の型は背景が薄く、アンカーが無いので行の真上に重なっていた。
                // 持ち物の品の説明と同じ暗い背景の型にし、パネルの右上の外へ出す。
                GameObject prefab = ItemTooltipPrefab();
                if (prefab != null) t.m_tooltipPrefab = prefab;
                Vector2 at = Vector2.zero;
                if (_panel != null)
                {
                    var corners = new Vector3[4];
                    ((RectTransform)_panel.transform).GetWorldCorners(corners);
                    at = new Vector2(corners[2].x + SsLayout.Get("tipGap", 16f), corners[2].y);
                }
                t.Set(name, tip ?? "", null, at);
            }
        }

        /// <summary>バニラの Setup の後: パネルを組み、数値を入れ、スキルの行に「＋」と技の印を付ける。</summary>
        internal static void AfterSetup(SkillsDialog dlg, Player p)
        {
            SkillState st = SkillSystem.Of(p);
            if (st == null) { if (_panel != null) _panel.SetActive(false); return; }
            SkillSystem.UpdateMax(p);
            Build(dlg);
            _panel.SetActive(true);
            MagicUI.SpellBookWindow.Close();   // 能力値の窓を開いたら呪文帳は閉じる（上に残って押せなかった）
            int cost = PendCost(p, st);
            int lps = SkillSystemConfig.Lps();
            int gauge = st.Gauge;
            Fill(_spRow, "SP", st.Available - cost, 0, 0f, gauge > 0 ? gauge / (float)lps : 0f, null);
            // 死んで借金がある間は、次の SP までのゲージのマイナスを赤で出す（2026-11-23 作者「SP獲得までのゲージを-1みたいな感じで借金させてほしい」）
            var debtT = _spRow != null ? Utils.FindChild(_spRow.transform, "bonustext")?.GetComponent<TMP_Text>() : null;
            if (debtT != null && gauge < 0) { debtT.gameObject.SetActive(true); debtT.text = $"<color=#FF6060>{gauge}</color>"; }
            for (int i = 0; i < 7; i++)
                Fill(_attrRows[i], AttrName((Attr)i), st.Attrs[i], PendAttr[i], (st.Attrs[i] + PendAttr[i]) / 100f, 0f, AttrTip(p, (Attr)i, st.Attrs.Select((x, k) => x + PendAttr[k]).ToArray()));
            bool hasPending = cost > 0;
            if (_ok != null) _ok.interactable = hasPending;
            if (_cancel != null) _cancel.interactable = hasPending;
            if (_respec != null) _respec.interactable = !hasPending && st.Spent > 0;

            // スキルの行
            List<Skills.Skill> list = p.GetSkills().GetSkillList();
            var elems = Traverse.Create(dlg).Field("m_elements").GetValue<List<GameObject>>();
            for (int j = 0; j < list.Count && elems != null && j < elems.Count; j++)
            {
                GameObject row = elems[j];
                Skills.SkillType t = list[j].m_info.m_skill;
                Transform plusT = row.transform.Find(Plus);
                Button plus = plusT != null ? plusT.GetComponent<Button>() : null;
                if (plus == null)
                {
                    plus = CloneButton(row.transform, Plus, "+", 30f, Mathf.Max(20f, dlg.m_spacing - 4f));
                    if (plus != null)
                    {
                        var rt = (RectTransform)plus.transform;
                        rt.anchorMin = rt.anchorMax = new Vector2(1f, 0.5f);
                        rt.pivot = new Vector2(1f, 0.5f);
                        rt.anchoredPosition = new Vector2(-4f, 0f);
                    }
                }
                if (plus != null)
                {
                    plus.onClick = new Button.ButtonClickedEvent();
                    Skills.SkillType tt = t;
                    plus.onClick.AddListener(() =>
                    {
                        PendLv[tt] = (PendLv.TryGetValue(tt, out int n) ? n : 0) + 1;
                        if (!Affordable()) PendLv[tt]--;
                        Refresh();
                    });
                }
                // 仮で買う分も緑の「+N」に含める
                int pend = PendLv.TryGetValue(t, out int pn) ? pn : 0;
                if (pend > 0)
                {
                    float shown = p.GetSkills().GetSkillLevel(t) + pend;
                    var bt = Utils.FindChild(row.transform, "bonustext")?.GetComponent<TMP_Text>();
                    if (bt != null) { bt.gameObject.SetActive(true); bt.text = (shown - list[j].m_level).ToString("+0"); }
                    Utils.FindChild(row.transform, "levelbar_total")?.GetComponent<GuiBar>()?.SetValue(Mathf.Clamp01(shown / 100f));
                }
                // 技の印は技の画面（SkillLoadout）へ移した（2026-11-14 作者「●○を消し、他は残す」）。前の版の印が残っていれば隠す
                Transform pipsT = row.transform.Find(Pips);
                if (pipsT != null) pipsT.gameObject.SetActive(false);
            }
        }

        /// <summary>
        /// 開発用の命令（BepInEx/everheim_dev.txt があるときだけ・1行1命令・読んだら消す）。友人の一式には置かないので効かない。
        /// god / give 名前 [数] / skill 種類か番号 レベル / max 合計 / attr 0-6 / lv 種類か番号 / ok / cancel / respec（確認つき）/ respecnow / open / state
        /// </summary>
        /// <summary>開発用の無敵（god で on）。専用サーバーにつないだクライアントでは SetGodMode が効かないので、自分へのダメージを飛ばす。</summary>
        internal static bool DevGod;

        internal static void Dev(string line)
        {
            Player p = Player.m_localPlayer;
            string[] a = line.Trim().Split(new[] { ' ', '	' }, StringSplitOptions.RemoveEmptyEntries);
            if (p == null || a.Length == 0 || a[0].StartsWith("#")) return;
            string r;
            try
            {
                switch (a[0].ToLowerInvariant())
                {
                    case "god": DevGod = !(a.Length > 1 && a[1] == "off"); r = "無敵（開発用・ダメージを飛ばす） " + DevGod; break;
                    case "give":
                        {
                            GameObject go = ObjectDB.instance?.GetItemPrefab(a[1]);
                            int n = a.Length > 2 ? int.Parse(a[2]) : 1;
                            r = go == null ? "無い: " + a[1] : "渡した: " + (p.PickupPrefab(go, n, false)?.m_shared.m_name ?? "（入らなかった）") + " ×" + n;
                            break;
                        }
                    case "skill":
                        {
                            Skills.SkillType t = ParseSkill(a[1]);
                            Skills.Skill sk = p.GetSkills().GetSkillList().FirstOrDefault(k => k.m_info.m_skill == t);
                            if (sk == null) { p.GetSkills().RaiseSkill(t, 0.0001f); sk = p.GetSkills().GetSkillList().FirstOrDefault(k => k.m_info.m_skill == t); }
                            if (sk == null) { r = "スキルが無い: " + a[1]; break; }
                            sk.m_level = Mathf.Clamp(float.Parse(a[2], System.Globalization.CultureInfo.InvariantCulture), 0f, 100f);
                            sk.m_accumulator = 0f;
                            SkillSystem.UpdateMax(p);
                            r = "スキル " + t + " = " + sk.m_level;
                            break;
                        }
                    case "max":
                        {
                            SkillState st = SkillSystem.Of(p);
                            st.MaxTotal = int.Parse(a[1]);
                            SkillSystem.Save(p, st);
                            r = "最高の合計 = " + st.MaxTotal;
                            break;
                        }
                    case "attr": { int i = int.Parse(a[1]); PendAttr[i]++; if (!Affordable()) PendAttr[i]--; r = "仮の能力値 " + string.Join(",", PendAttr); break; }
                    case "lv": { Skills.SkillType t = ParseSkill(a[1]); PendLv[t] = (PendLv.TryGetValue(t, out int n) ? n : 0) + 1; if (!Affordable()) PendLv[t]--; r = "仮のレベル " + t + " +" + PendLv[t]; break; }
                    case "ok": OnOk(); r = "決定"; break;
                    case "cancel": ClearPending(); r = "取り消し"; break;
                    case "respec": OnRespec(); r = "振り直しの確認を出した"; break;
                    case "spall":   // 残りの SP を全部手腕へ振り、ゲージを 0 にそろえる（死の借金の試し・最高は今の合計より下げない）
                        {
                            SkillState st = SkillSystem.Of(p);
                            int L = SkillSystemConfig.Lps(), k = Math.Max(0, st.Bank) / L, rr = Math.Max(0, st.Bank) % L;
                            if (rr > 0) { k++; st.MaxTotal += L - rr; if (st.MaxVanilla >= 0) st.MaxVanilla += L - rr; }
                            st.Attrs[(int)Attr.Resourcefulness] += k;
                            SkillSystem.Save(p, st);
                            r = $"手腕 +{k}・SP {st.Available}・ゲージ {st.Gauge}";
                            break;
                        }
                    case "stepon": { SkillState st = SkillSystem.Of(p); st.Step = true; st.Zxc[ActiveBar.DodgeSlot] = PassiveIds.Step; SkillSystem.Save(p, st); r = "ステップを覚えて回避の枠へ載せた（試験用）"; break; }
                    case "skilldeath": p.GetSkills().OnDeath(); r = "死のスキルの減りだけを当てた"; break;   // 死なずに Skills.OnDeath だけ（死の SP の確かめ）
                    case "respecnow": r = SkillSystem.Respec(p, out string why) ? "振り直した" : "振り直せない: " + why; ClearPending(); break;
                    case "open": InventoryGui.instance?.Show(null); InventoryGui.instance?.m_skillsDialog.Setup(p); r = "開いた"; break;
                    case "tech": SkillLoadout.Open(); r = "技の画面を開いた"; break;
                    case "taunt": r = SkillCatalog.Learn(p, new SkillEntry { Id = SkillCatalog.Taunt, Kind = SkillKind.Active }, out string tw0) ? "挑発を覚えた" : "覚えられない: " + tw0; break;
                    case "unlock": SkillUnlock.Open(); r = "スキル開放の画面を開いた"; break;
                    case "passive": { var e = SkillCatalog.All().FirstOrDefault(x => x.Kind == SkillKind.Passive && x.Id == a[1]); if (e == null) r = "パッシブが無い"; else { SkillCatalog.Toggle(p, e); r = "パッシブ " + a[1] + " → " + SkillCatalog.On(p, SkillSystem.Of(p), e); } break; }
                    case "tauntnow": r = Taunt.TryStart(p, out string tw) ? "挑発を始めた" : "挑発できない: " + tw; break;
                    case "learnnow": { var t = Techniques.Of(ParseSkill(a[1])).FirstOrDefault(x => string.Equals(x.Id, a[2], StringComparison.OrdinalIgnoreCase)); r = t == null ? "技が無い" : SkillLoadout.Learn(p, t, out string w2) ? "覚えた " + t.Key : "覚えられない: " + w2; break; }
                    case "learn":   // learn <id> [段]: 台帳（SkillCatalog）のどのスキルでも、本物の Learn（SP を払う）で覚えさせる。段つきは指定の段まで上げる（2026-11-25 作者「汎用の覚えさせる命令も足して」）
                        {
                            if (a.Length < 2) { r = "使い方: learn <id> [段]"; break; }
                            SkillEntry e = SkillCatalog.All().FirstOrDefault(x => x.Tech == null && string.Equals(x.Id, a[1], StringComparison.OrdinalIgnoreCase));
                            if (e == null) { r = "スキルが無い: " + a[1] + "（ある物: " + string.Join(",", SkillCatalog.All().Where(x => x.Tech == null).Select(x => x.Id)) + "）"; break; }
                            int want = a.Length > 2 ? Math.Max(1, int.Parse(a[2])) : 1;
                            SkillState st = SkillSystem.Of(p);
                            string lwhy = "";
                            int n = 0;
                            for (int i = 0; i < 10; i++)
                            {
                                bool done = SkillRanks.IsRanked(e.Id) ? st.RankOf(e.Id) >= want : SkillCatalog.Have(st, e);
                                if (done) break;
                                if (!SkillCatalog.Learn(p, e, out lwhy)) break;
                                n++;
                                st = SkillSystem.Of(p);
                            }
                            bool have = SkillCatalog.Have(st, e);
                            r = (have ? "覚えた " : "覚えられない ") + e.Id + (SkillRanks.IsRanked(e.Id) ? " Lv" + st.RankOf(e.Id) : "") + $"（今回 {n} 回・SP 残り {st.Available}）" + (string.IsNullOrEmpty(lwhy) ? "" : " " + lwhy);
                            break;
                        }
                    case "bind":   // bind <枠 0-3> <id|none>: 技の枠に載せる（休息の縛りは見ない・SkillBar.Put）。3＝回避のキーの枠
                        {
                            if (a.Length < 3) { r = "使い方: bind <0-3> <id|none>"; break; }
                            int slot = int.Parse(a[1]);
                            string id = string.Equals(a[2], "none", StringComparison.OrdinalIgnoreCase) ? null : a[2];
                            r = SkillBar.Put(p, slot, id) ? "枠 " + slot + " = " + (id ?? "（外した）") : "載せられない（枠は 0〜" + (ActiveBar.Count - 1) + "）";
                            break;
                        }
                    default: r = "知らない命令"; break;
                }
                Refresh();
            }
            catch (Exception e) { r = "落ちた: " + e.GetType().Name + ": " + e.Message; }
            SkillState s2 = SkillSystem.Of(p);
            Plugin.Log.LogInfo($"{SkillSystem.Tag} 開発: {line.Trim()} → {r}" + (s2 == null ? "" : $"｜SP 残り {s2.Available}・得た {s2.Earned}・最高 {s2.MaxTotal}・能力値 {string.Join(",", s2.Attrs)}・買った {string.Join(";", s2.Bought.Select(kv => kv.Key + ":" + kv.Value))}"));
        }

        private static Skills.SkillType ParseSkill(string s)
        {
            if (int.TryParse(s, out int id)) return (Skills.SkillType)id;
            return (Skills.SkillType)Enum.Parse(typeof(Skills.SkillType), s, true);
        }

        private static void OnOk()
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            if (SkillSystem.Commit(p, PendAttr, PendLv, out string why)) ClearPending();
            else FirstN.Log("ss_ok", 3, $"{SkillSystem.Tag} 決定できなかった: {why}");
            Refresh();
        }

        private static void OnRespec()
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            string head = Ja() ? "振り直し" : "Reset";
            GameObject prefab = ObjectDB.instance?.GetItemPrefab(SkillSystemConfig.RItem());
            string itemName = prefab?.GetComponent<ItemDrop>()?.m_itemData.m_shared.m_name ?? SkillSystemConfig.RItem();
            int need = SkillSystemConfig.RAmount(), have = p.GetInventory().CountItems(itemName);
            // 費用と持っている数（2026-11-23 作者「振り直しボタンをクリックしたときに再確認と同時に費用を出す」）。足りなければ「はい」の無い窓
            string haveText = have < need ? $"<color=#FF6060>{have}</color>" : have.ToString();
            string body = Localization.instance.Localize(itemName) + " ×" + need + "\n" + (Ja() ? "所持 " : "Owned ") + haveText;
            Plugin.Log.LogInfo($"{SkillSystem.Tag} 振り直しの確認: {SkillSystemConfig.RItem()} ×{need}・所持 {have}");
            if (have < need)
            {
                UnifiedPopup.Push(new WarningPopup(head, body, () => UnifiedPopup.Pop(), false));
                return;
            }
            UnifiedPopup.Push(new YesNoPopup(head, body, () =>
            {
                UnifiedPopup.Pop();
                if (!SkillSystem.Respec(p, out string why))
                    p.Message(MessageHud.MessageType.Center, why == "mule" ? (Ja() ? "ラバの段を空ける" : "Empty the Pack Mule rows") : Ja() ? "足りない" : "Not enough");
                ClearPending();
                Refresh();
            }, () => UnifiedPopup.Pop(), false));
        }
    }

    /// <summary>
    /// 画面の配置の数値（BepInEx/config/Everheim/ss_layout.txt・key=value）。ゲームを動かしたまま書き換えると1秒以内に組み直す。
    /// 合図のファイル（BepInEx の下）: everheim_ss_open.flag＝スキル画面を開く／everheim_ss_shot.flag＝撮る（everheim_ss_shot.png）。済んだら消す。
    /// </summary>
    internal static class SsLayout
    {
        private static Dictionary<string, float> _v = new Dictionary<string, float>();
        private static DateTime _mtime;
        private static float _next;
        internal static string PathOf() => Path.Combine(Path.Combine(Paths.ConfigPath, "Everheim"), "ss_layout.txt");

        internal static float Get(string k, float d) { float v; return _v.TryGetValue(k, out v) ? v : d; }

        private static bool Load()
        {
            string p = PathOf();
            try
            {
                if (!File.Exists(p))
                {
                    File.WriteAllLines(p, new[] { "# 105_SkillSystem の画面の配置（数値だけ）。書き換えると、ゲームの中で1秒以内に組み直す。",
                        "width=360", "rowH=0", "btnFont=18", "plusFont=22", "countFont=18", "extraH=120", "gap=12", "offsetY=0", "pad=14", "plusW=30", "btnH=34", "pipsX=-40" });
                }
                DateTime m = File.GetLastWriteTimeUtc(p);
                if (m == _mtime) return false;
                _mtime = m;
                var d = new Dictionary<string, float>();
                foreach (string line in File.ReadAllLines(p))
                {
                    if (line.StartsWith("#")) continue;
                    int i = line.IndexOf('=');
                    float f;
                    if (i > 0 && float.TryParse(line.Substring(i + 1).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out f))
                        d[line.Substring(0, i).Trim()] = f;
                }
                _v = d;
                return true;
            }
            catch (Exception e) { FirstN.Log("ss_layout", 3, $"{SkillSystem.Tag} 配置のファイルを読めなかった: {e.Message}"); return false; }
        }

        internal static void Tick()
        {
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 1f;
            bool first = _mtime == default(DateTime);
            if (Load() && !first) { Plugin.Log.LogInfo($"{SkillSystem.Tag} 配置が変わったので組み直す"); SkillSystemUi.Rebuild(); }
            string root = Paths.BepInExRootPath;
            string open = Path.Combine(root, "everheim_ss_open.flag"), shot = Path.Combine(root, "everheim_ss_shot.flag");
            try
            {
                if (File.Exists(open))
                {
                    File.Delete(open);
                    Player p = Player.m_localPlayer;
                    InventoryGui g = InventoryGui.instance;
                    while (UnifiedPopup.IsVisible()) UnifiedPopup.Pop();
                    if (p != null && g != null) { g.Show(null); g.m_skillsDialog.Setup(p); Plugin.Log.LogInfo($"{SkillSystem.Tag} 合図でスキル画面を開いた"); }
                }
                string dev = Path.Combine(root, "everheim_dev.txt");
                if (File.Exists(dev))
                {
                    string[] lines = File.ReadAllLines(dev);
                    File.Delete(dev);
                    foreach (string l in lines) SkillSystemUi.Dev(l);
                }
                string bottom = Path.Combine(root, "everheim_ss_bottom.flag"), names = Path.Combine(root, "everheim_ss_names.flag");
                if (File.Exists(bottom))
                {
                    File.Delete(bottom);
                    ScrollRect sr = InventoryGui.instance?.m_skillsDialog?.GetComponentInChildren<ScrollRect>(true);
                    if (sr != null) sr.verticalNormalizedPosition = 0f;
                }
                if (File.Exists(names))
                {
                    File.Delete(names);
                    Player p2 = Player.m_localPlayer;
                    if (p2 != null)
                        Plugin.Log.LogInfo($"{SkillSystem.Tag} スキルの名前: " + string.Join(", ", p2.GetSkills().GetSkillList().Select(k =>
                            ((int)k.m_info.m_skill) + "=" + Localization.instance.Localize("$skill_" + k.m_info.m_skill.ToString().ToLower()))));
                }
                if (File.Exists(shot))
                {
                    File.Delete(shot);
                    string png = Path.Combine(root, "everheim_ss_shot.png");
                    ScreenCapture.CaptureScreenshot(png);
                    Plugin.Log.LogInfo($"{SkillSystem.Tag} 合図で撮った: {png}");
                }
            }
            catch (Exception e) { FirstN.Log("ss_flag", 3, $"{SkillSystem.Tag} 合図の処理で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.Damage))]
    internal static class SkillSystemUi_DevGod
    {
        private static bool Prefix(Character __instance) => !(SkillSystemUi.DevGod && __instance != null && __instance == Player.m_localPlayer);
    }

    [HarmonyPatch(typeof(Hud), "Update")]
    internal static class SsLayout_Tick
    {
        private static void Postfix() { try { SsLayout.Tick(); } catch { } }
    }

    [HarmonyPatch(typeof(SkillsDialog), nameof(SkillsDialog.Setup))]
    internal static class SkillSystemUi_Setup
    {
        private static void Postfix(SkillsDialog __instance, Player player)
        {
            try { SkillSystemUi.AfterSetup(__instance, player); }
            catch (Exception e) { FirstN.Log("ss_ui", 3, $"{SkillSystem.Tag} 画面で落ちた: {e}"); }
        }
    }

    /// <summary>コンソールの everheim_ss（devcommands のときだけ）: 開発用の命令（SkillSystemUi.Dev）を通し試験の台本から呼ぶ。</summary>
    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    internal static class SkillSystemUi_Console
    {
        private static void Postfix()
        {
            try
            {
                new Terminal.ConsoleCommand("everheim_ss", "[spall|skilldeath|state…] スキルの仕組みの開発用の命令", args =>
                {
                    if (!Terminal.m_cheat) { args.Context.AddString("devcommands のときだけ使える"); return; }
                    SkillSystemUi.Dev(string.Join(" ", args.Args.Skip(1).ToArray()));
                });
            }
            catch (Exception e) { FirstN.Log("ss_cmd", 3, $"{SkillSystem.Tag} コマンドの登録で落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(SkillsDialog), nameof(SkillsDialog.OnClose))]
    internal static class SkillSystemUi_Close
    {
        private static void Postfix() => SkillSystemUi.ClearPending();
    }

    /// <summary>
    /// 自己検査（検証専用）: BepInEx/everheim_ss_selftest.flag があるときだけ（終わったら消す）。出現の8秒後に、計算を写しで確かめ、
    /// スキル画面を開いて BepInEx/everheim_ss_selftest.png を撮る（見たら文章にして消す）。
    /// </summary>
    internal static class SkillSystemSelfTest
    {
        internal static void Schedule(Player p)
        {
            string flag = Path.Combine(Paths.BepInExRootPath, "everheim_ss_selftest.flag");
            if (p == null || !File.Exists(flag)) return;   // ゲームは Steam 経由で起動するので環境変数は届かない。合図はファイル
            p.StartCoroutine(Run(p));
        }

        private static IEnumerator Run(Player p)
        {
            yield return new WaitForSeconds(8f);
            string tag = SkillSystem.Tag + " 自己検査";
            int okN = 0, ng = 0;
            Action<bool, string> check = (c, m) => { if (c) okN++; else ng++; Plugin.Log.LogInfo($"{tag} {(c ? "OK" : "NG")}: {m}"); };
            try
            {
                SkillState st = SkillSystem.Of(p);
                check(st != null, "持ち物が読める");
                int total = Mathf.FloorToInt(p.GetSkills().GetTotalSkill());
                check(st.MaxTotal >= total, $"最高 {st.MaxTotal} ≥ 今の合計 {total}");
                check(st.Earned == st.CountedMax / SkillSystemConfig.Lps(), $"SP {st.Earned} = 数える最高 {st.CountedMax}÷{SkillSystemConfig.Lps()}");
                // 写しで計算を確かめる（セーブには書かない）
                SkillState copy = SkillState.Parse(st.Serialize());
                check(copy.Serialize() == st.Serialize(), "書き出しと読み込みが一致");
                // 死の SP（写しで）: 使った SP×L＋3 の所から 5 下がると、使える SP 0・ゲージ −2（借金）。登り直して 2 戻ると 0
                {
                    int L = SkillSystemConfig.Lps();
                    copy.MaxTotal = copy.MaxVanilla = copy.Spent * L + L + 3;
                    check(copy.Available == 1 && copy.Gauge == 3, $"死の前 SP {copy.Available}・ゲージ {copy.Gauge}");
                    copy.ApplyDeathLoss(L + 5, L + 5);
                    check(copy.Available == 0 && copy.Gauge == -2, $"死の後 SP {copy.Available}・ゲージ {copy.Gauge}（借金 −2）");
                    copy.MaxTotal += 2; copy.MaxVanilla += 2;
                    check(copy.Available == 0 && copy.Gauge == 0, $"返した後 SP {copy.Available}・ゲージ {copy.Gauge}");
                }
                check(SkillState.LevelCost(0) == 1 && SkillState.LevelCost(19) == 1 && SkillState.LevelCost(20) == 2 && SkillState.LevelCost(99) == 5, "レベルの値段 0→1・19→1・20→2・99→5");
                float swordsBefore = p.GetSkills().GetSkillLevel(Skills.SkillType.Swords);
                st.Bought[Skills.SkillType.Swords] = st.BoughtOf(Skills.SkillType.Swords) + 3;
                float swordsAfter = p.GetSkills().GetSkillLevel(Skills.SkillType.Swords);
                check(Mathf.Approximately(swordsAfter - swordsBefore, 3f), $"買ったレベルが GetSkillLevel に足される（剣 {swordsBefore}→{swordsAfter}）");
                check(Mathf.FloorToInt(p.GetSkills().GetTotalSkill()) == total, "買ったレベルは合計に入らない");
                st.Bought[Skills.SkillType.Swords] -= 3;
                if (st.Bought[Skills.SkillType.Swords] <= 0) st.Bought.Remove(Skills.SkillType.Swords);
                int[] add = new int[7]; add[0] = 1;
                check(SkillSystem.PendingCost(p, st, add, new Dictionary<Skills.SkillType, int>()) == 1, "能力値1点＝SP 1");
                check(SkillSystem.SpeedMultiplier(p) >= 1f, "敏捷の速さの倍率 ≥ 1");
                check(Techniques.All() != null, $"技の表を読める（{Techniques.All().Count} 件）");
            }
            catch (Exception e) { ng++; Plugin.Log.LogWarning($"{tag} 落ちた: {e}"); }

            // 画面を開いて撮る
            InventoryGui g = InventoryGui.instance;
            if (g != null)
            {
                // 新しいキャラには草原の願望の窓（UnifiedPopup）が出て画面を隠す。選ばずに閉じる（何度か出直すので数回）
                for (int k = 0; k < 5 && UnifiedPopup.IsVisible(); k++) { UnifiedPopup.Pop(); yield return new WaitForSeconds(0.3f); }
                g.Show(null);
                yield return new WaitForSeconds(1f);
                for (int k = 0; k < 5 && UnifiedPopup.IsVisible(); k++) { UnifiedPopup.Pop(); yield return new WaitForSeconds(0.3f); }
                g.m_skillsDialog.Setup(p);
                yield return new WaitForSeconds(1.5f);
                check(g.IsSkillsPanelOpen, "スキル画面が開いている");
                bool built = g.m_skillsDialog.transform.GetComponentsInChildren<Transform>(true).Any(t => t.name == "everheim_ss_panel");
                check(built, $"能力値の欄がある（{SkillSystemUi.LastBuild}）");
                int plus = g.m_skillsDialog.m_listRoot.GetComponentsInChildren<Transform>(true).Count(t => t.name == "everheim_ss_plus");
                check(plus > 0, $"スキルの行の「＋」 {plus} 個");
                string png = Path.Combine(Paths.BepInExRootPath, "everheim_ss_selftest.png");
                ScreenCapture.CaptureScreenshot(png);
                yield return new WaitForSeconds(1f);
                Plugin.Log.LogInfo($"{tag} 画面を撮った: {png}");
            }
            Plugin.Log.LogInfo($"{tag} 合計 OK {okN} / NG {ng}");
            try { File.Delete(Path.Combine(Paths.BepInExRootPath, "everheim_ss_selftest.flag")); } catch { }
        }
    }
}
