using System;
using System.Collections.Generic;
using System.Globalization;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 自分のステータスを細かく見る窓（2026-11-27）。スキルの画面の3段目「ステータス」から開く。
    ///
    /// 作者の言葉:「新しい部品として、スキル画面を開いてどこかに、自身のステータスを詳細に見れるUI画面を追加してほしい。」
    ///
    /// 載せる物（推奨・作者未決裁）: 体力・スタミナ・エイトル（今／最大・再生）／防御・魔法防御／属性ごとの受けるダメージの割合（耐性と弱点）／
    ///   移動・攻撃・詠唱の速さ／魔法のスキル（属性ごと。素のレベル＋装備などの上乗せ）／攻撃（手の武器の1回のダメージ・上乗せ%・スキル%・攻撃のスタミナ%・2026-12-06）／能力値。
    /// 値の出どころ（ilspycmd で本体を読んだ）:
    ///   体力の再生 = 食べ物の m_foodRegen の合計 × SEMan.ModifyHealthRegen（10秒ごとに回る・Player.UpdateFood）。
    ///   スタミナの再生 = SEMan.ModifyStaminaRegen の倍率。エイトルの再生 = SEMan.ModifyEitrRegen ＋ GetEquipmentEitrRegenModifier。
    ///   受けるダメージ = Character.GetDamageModifiers() の種類ごとの段（HitData.ApplyModifier: 少し耐性 75%・耐性 50%・強い耐性 25%・少し弱い 125%・弱い 150%・とても弱い 200%・無効 0%）。
    ///   移動の速さ = 1 ＋ GetEquipmentMovementModifier（GetJogSpeedFactor と同じ）に SEMan.ApplyStatusEffectSpeedMods を当てたもの。
    ///   攻撃の速さ = WeaponArts.AttackSpeed。詠唱の速さ = MagicTuning.CastSpeed。魔法のスキル = MagicApi.ElementLevel ＋ MagicTuning.ElementBonus。
    /// 画面には読み方の説明の文を入れない（項目の名前・数・色だけ）。
    /// </summary>
    internal static class StatusScreen
    {
        public const string Tag = "[StatusScreen]";
        private const string Root = "everheim_status";
        private static GameObject _win;
        private static RectTransform _body;
        internal static string LastBuild = "";
        internal static int LastRows;

        public static readonly string UiLabTitle = "ステータス（スキルの画面から開く）";
        public static readonly string UiLabHost = "skills";

        private static readonly Color Yellow = new Color(1f, 0.85f, 0f);
        private static readonly Color Good = new Color(0.55f, 0.9f, 0.45f);
        private static readonly Color Bad = new Color(1f, 0.45f, 0.35f);

        private static bool Ja() => SkillSystemUi.Ja();
        internal static bool IsOpen() => _win != null && _win.activeSelf;

        private static float W => SsLayout.Get("stW", 1160f);
        private static float H => SsLayout.Get("stH", 640f);
        private const float Pad = 18f;

        // ── 判断（ゲームの外で呼べる。ValueCheck が本物の HitData.ApplyResistance と突き合わせる）──

        /// <summary>耐性の段ごとの、受けるダメージの割合（%）。</summary>
        public static float ReceivedPct(HitData.DamageModifier m)
        {
            switch (m)
            {
                case HitData.DamageModifier.SlightlyResistant: return 75f;
                case HitData.DamageModifier.Resistant: return 50f;
                case HitData.DamageModifier.VeryResistant: return 25f;
                case HitData.DamageModifier.SlightlyWeak: return 125f;
                case HitData.DamageModifier.Weak: return 150f;
                case HitData.DamageModifier.VeryWeak: return 200f;
                case HitData.DamageModifier.Immune:
                case HitData.DamageModifier.Ignore: return 0f;
                default: return 100f;
            }
        }

        internal static string N(float v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        internal static string Pct(float factor) => Mathf.RoundToInt(factor * 100f).ToString(CultureInfo.InvariantCulture) + "%";

        // ── 行 ──

        internal struct Line
        {
            public string Head;      // 区画の見出し（null なら行）
            public string Name, Value;
            public Color? Color;
        }

        private static Line Head(string s) => new Line { Head = s };
        private static Line L(string name, string value, Color? c = null) => new Line { Name = name, Value = value, Color = c };

        private static string Safe(Func<string> f)
        {
            try { return f(); } catch (Exception) { return "-"; }
        }

        internal static List<Line> Left(Player p)
        {
            bool ja = Ja();
            var r = new List<Line>();
            SEMan se = p.GetSEMan();
            r.Add(Head(ja ? "体力・スタミナ・エイトル" : "Health / Stamina / Eitr"));
            r.Add(L(ja ? "体力" : "Health", Safe(() => N(p.GetHealth()) + " / " + N(p.GetMaxHealth()))));
            r.Add(L(ja ? "体力の再生" : "Health regen", Safe(() =>
            {
                float sum = 0f;
                foreach (Player.Food f in p.GetFoods()) sum += f.m_item.m_shared.m_foodRegen;
                float m = 1f; se.ModifyHealthRegen(ref m);
                return "+" + N(sum * m) + (ja ? " / 10秒" : " / 10s");
            })));
            r.Add(L(ja ? "スタミナ" : "Stamina", Safe(() => N(p.GetStamina()) + " / " + N(p.GetMaxStamina()))));
            r.Add(L(ja ? "スタミナの再生" : "Stamina regen", Safe(() => { float m = 1f; se.ModifyStaminaRegen(ref m); return Pct(m); })));
            r.Add(L(ja ? "エイトル" : "Eitr", Safe(() => N(p.GetEitr()) + " / " + N(p.GetMaxEitr())), MagicDefenseUi.EitrColor()));
            r.Add(L(ja ? "エイトルの再生" : "Eitr regen", Safe(() => { float m = 1f; se.ModifyEitrRegen(ref m); m += p.GetEquipmentEitrRegenModifier(); return Pct(m); }), MagicDefenseUi.EitrColor()));

            r.Add(Head(ja ? "防御" : "Armor"));
            r.Add(L(ja ? "防御" : "Armor", Safe(() => N(p.GetBodyArmor())), Yellow));
            if (MagicDefenseConfig.On()) r.Add(L(MagicDefenseUi.Label(), Safe(() => N(MagicDefense.Of(p))), MagicDefenseUi.EitrColor()));   // 切ってあるときは、効いていない値を見せない
            // 2026-12-06 防御の式を割合型にした（MagicDefense.Ratio）。防御で受けるダメージの割合を3つ出す（耐性の段はこの前に掛かる＝右の列）
            if (MagicDefenseConfig.On() && MagicDefenseConfig.GetK() > 0f)
            {
                float k = MagicDefenseConfig.GetK();
                r.Add(L(ja ? "物理" : "Physical", Safe(() => Pct(MagicDefense.Ratio(MagicDefenseConfig.RatioArmor(p.GetBodyArmor(), true), k))), Yellow));
                r.Add(L(ja ? "氷・雷" : "Frost / Lightning", Safe(() => Pct(MagicDefense.MagicRatio(MagicDefense.Of(p), k))), MagicDefenseUi.EitrColor()));
                r.Add(L(ja ? "炎・毒・霊" : "Fire / Poison / Spirit", Safe(() => Pct(MagicDefense.DotRatio(MagicDefense.Of(p), k, MagicDefenseConfig.GetDotShare()))), MagicDefenseUi.EitrColor()));
            }
            // 2026-12-06 守りの層（GuardLayer）: 今 / 最大
            if (MagicDefenseConfig.On() && MagicDefenseConfig.GetGuardShare() > 0f)
                r.Add(L(ja ? "守り" : "Guard", Safe(() => N(GuardLayer.Guard) + " / " + N(GuardLayer.GuardMax)), Yellow));

            r.Add(Head(ja ? "速さ" : "Speed"));
            r.Add(L(ja ? "移動の速さ" : "Move speed", Safe(() =>
            {
                float s = 1f + p.GetEquipmentMovementModifier();
                se.ApplyStatusEffectSpeedMods(ref s, p.transform.forward);
                return Pct(s);
            })));
            r.Add(L(ja ? "攻撃の速さ" : "Attack speed", Safe(() => Pct(WeaponArts.AttackSpeed(p)))));
            r.Add(L(CastSpeed.Label(ja), Safe(() => CastSpeed.Signed(MagicTuning.CastSpeed(p)))));
            return r;
        }

        private static readonly HitData.DamageType[] ResistOrder =
        {
            HitData.DamageType.Blunt, HitData.DamageType.Slash, HitData.DamageType.Pierce,
            HitData.DamageType.Fire, HitData.DamageType.Frost, HitData.DamageType.Lightning, HitData.DamageType.Poison, HitData.DamageType.Spirit,
        };

        /// <summary>防御で受ける割合（物理＝守りに回した分を引いた防御、氷・雷＝魔法防御、炎・毒・霊＝魔法防御 × DotShare）。割合型の式でないときは 1。</summary>
        internal static float ArmorRatio(Player p, HitData.DamageType t)
        {
            float k = MagicDefenseConfig.GetK();
            if (!MagicDefenseConfig.On() || k <= 0f) return 1f;
            switch (t)
            {
                case HitData.DamageType.Blunt: case HitData.DamageType.Slash: case HitData.DamageType.Pierce:
                    return MagicDefense.Ratio(MagicDefenseConfig.RatioArmor(p.GetBodyArmor(), true), k);
                case HitData.DamageType.Frost: case HitData.DamageType.Lightning:
                    return MagicDefense.MagicRatio(MagicDefense.Of(p), k);
                default:
                    return MagicDefense.DotRatio(MagicDefense.Of(p), k, MagicDefenseConfig.GetDotShare());
            }
        }

        internal static string DamageName(HitData.DamageType t, bool ja)
        {
            switch (t)
            {
                case HitData.DamageType.Blunt: return ja ? "叩き" : "Blunt";
                case HitData.DamageType.Slash: return ja ? "斬り" : "Slash";
                case HitData.DamageType.Pierce: return ja ? "刺し" : "Pierce";
                case HitData.DamageType.Fire: return ja ? "炎" : "Fire";
                case HitData.DamageType.Frost: return ja ? "氷" : "Frost";
                case HitData.DamageType.Lightning: return ja ? "雷" : "Lightning";
                case HitData.DamageType.Poison: return ja ? "毒" : "Poison";
                default: return ja ? "霊" : "Spirit";
            }
        }

        private static readonly MagicElement[] Elements =
            { MagicElement.Fire, MagicElement.Frost, MagicElement.Lightning, MagicElement.Poison, MagicElement.Spirit, MagicElement.Heal };

        internal static List<Line> Right(Player p)
        {
            bool ja = Ja();
            var r = new List<Line>();
            r.Add(Head(ja ? "受けるダメージ" : "Damage taken"));
            HitData.DamageModifiers mods = default;
            bool have = false;
            try { mods = p.GetDamageModifiers(); have = true; } catch (Exception) { }
            // 2026-12-06 耐性を % の足し算にした（ResistSum）: 防御まで掛けた後の受ける割合（括弧に耐性・弱点の合計）。切ってあるときはバニラの段のまま
            Dictionary<HitData.DamageType, List<HitData.DamageModifier>> src = null;
            if (have && ResistSum.On()) { try { src = ResistSum.Sources(p, out _); } catch (Exception) { src = null; } }
            foreach (HitData.DamageType t in ResistOrder)
            {
                if (!have) { r.Add(L(DamageName(t, ja), "-")); continue; }
                if (src != null)
                {
                    HitData.DamageType one = t;
                    float total = 0f; bool imm = false;
                    try { total = ResistSum.TotalOf(p, one, src, out imm); } catch (Exception) { }
                    float recv = imm ? 0f : (1f - total) * ArmorRatio(p, one);
                    string sub = Mathf.Abs(total) < 0.0005f ? "" : " <color=#9A9384>(" + (total > 0f ? "+" : "−") + N(Mathf.Abs(total) * 100f) + "%)</color>";
                    r.Add(L(DamageName(t, ja), Pct(recv) + sub, total > 0.0005f || imm ? Good : total < -0.0005f ? Bad : (Color?)null));
                    continue;
                }
                float pct = ReceivedPct(mods.GetModifier(t));
                r.Add(L(DamageName(t, ja), N(pct) + "%", pct < 100f ? Good : pct > 100f ? Bad : (Color?)null));
            }

            r.Add(Head(ja ? "魔法のスキル" : "Magic skills"));
            float bonus = 0f;
            try { bonus = MagicTuning.ElementBonus(p); } catch (Exception) { }
            foreach (MagicElement e in Elements)
            {
                MagicElement one = e;
                r.Add(L(Safe(() => MagicApi.ElementLabel(one)) is string n && n.Length > 0 ? n : one.ToString(), Safe(() =>
                {
                    float lv = MagicApi.ElementLevel(p, one);
                    return bonus > 0.05f ? N(lv + bonus) + " <color=#9A9384>(" + N(lv) + "+" + N(bonus) + ")</color>" : N(lv);
                })));
            }

            return r;
        }

        // ── 攻撃（2026-12-06 作者「私たちが作っている完全にステータスが見れる表みたいなのは、最終的にどれくらい強くなっているか、%でも知れたらすごい便利だよね。」）──
        // 手に持っている武器で、Attack と同じ順に当てる: 武器（と矢）の GetDamage → スキルの平均（GetRandomSkillRange の中央・100 超えの魔法は MagicTuning の上乗せ）→ SEMan.ModifyAttack。
        // 上乗せ ＝ 1回のダメージ ÷（武器の素のダメージ × スキル）− 1。素 ＝ m_damages ＋ m_damagesPerLevel ×（品質 − 1）（バニラの GetDamage の形・差し込みの前）。
        // 攻撃のスタミナ ＝（1 ＋ 装備の攻撃スタミナ）× SEMan.ModifyAttackStaminaUsage の倍率 ×（1 − 0.33 × スキル）（Attack.GetAttackStamina の形）。

        /// <summary>スキルの平均の倍率（GetRandomSkillRange の min と max の中央に、100 を超えた分を足す）。</summary>
        public static float SkillAvg(float min, float max, float over) => (min + max) * 0.5f + over;

        /// <summary>上乗せ（素のダメージにスキルを掛けた値から、何 % 増えたか）。素かスキルが 0 なら 0。</summary>
        public static float AttackBonus(float hit, float baseTotal, float skill)
            => baseTotal > 0f && skill > 0f ? hit / (baseTotal * skill) - 1f : 0f;

        /// <summary>攻撃のスタミナの割合（素の消費を 1 として）。</summary>
        public static float StaminaFactor(float equipMod, float seFactor, float skillFactor)
            => Mathf.Max(0f, (1f + equipMod) * seFactor * (1f - 0.33f * skillFactor));

        internal static string Signed(float f)
        {
            int v = Mathf.RoundToInt(f * 100f);
            return (v > 0 ? "+" : v < 0 ? "−" : "±") + Mathf.Abs(v).ToString(CultureInfo.InvariantCulture) + "%";
        }

        private static HitData.DamageTypes BaseDamage(ItemDrop.ItemData it)
        {
            HitData.DamageTypes d = it.m_shared.m_damages.Clone();
            d.Add(it.m_shared.m_damagesPerLevel, Mathf.Max(0, it.m_quality - 1));
            return d;
        }

        internal static List<Line> Attack(Player p)
        {
            bool ja = Ja();
            var r = new List<Line>();
            r.Add(Head(ja ? "攻撃" : "Attack"));
            ItemDrop.ItemData w = null;
            try { w = p.GetCurrentWeapon(); } catch (Exception) { }
            if (w?.m_shared == null) { r.Add(L(ja ? "武器" : "Weapon", "-")); return r; }
            Skills.SkillType sk = w.m_shared.m_skillType;
            bool bare = p.m_unarmedWeapon != null && ReferenceEquals(w, p.m_unarmedWeapon.m_itemData);
            r.Add(L(ja ? "武器" : "Weapon", bare ? (ja ? "素手" : "Unarmed") : Safe(() => Localization.instance.Localize(w.m_shared.m_name))));
            float skill = 1f, skillF = 0f;
            try
            {
                Skills s = p.GetSkills();
                s.GetRandomSkillRange(out float mn, out float mx, sk);
                float lv = s.GetSkillLevel(sk);
                skill = SkillAvg(mn, mx, MagicTuning.IsMagic(sk) && lv > 100f ? (lv - 100f) * MagicTuning.OverPerLevel : 0f);
                skillF = s.GetSkillFactor(sk);
            }
            catch (Exception) { }
            float hit = -1f, baseTotal = 0f;
            try
            {
                var h = new HitData { m_skill = sk };
                h.m_damage = w.GetDamage();
                baseTotal = BaseDamage(w).GetTotalDamage();
                ItemDrop.ItemData ammo = string.IsNullOrEmpty(w.m_shared.m_ammoType) ? null : p.GetAmmoItem();
                if (ammo?.m_shared != null) { h.m_damage.Add(ammo.GetDamage()); baseTotal += BaseDamage(ammo).GetTotalDamage(); }
                h.m_damage.Modify(skill);
                p.GetSEMan().ModifyAttack(sk, ref h);
                hit = h.m_damage.GetTotalDamage();
            }
            catch (Exception) { hit = -1f; }
            r.Add(L(ja ? "1回のダメージ" : "Damage per hit", hit < 0f ? "-" : N(hit)));
            if (hit >= 0f)
            {
                float b = AttackBonus(hit, baseTotal, skill);
                r.Add(L(ja ? "上乗せ" : "Bonus", Signed(b), b > 0.005f ? Good : b < -0.005f ? Bad : (Color?)null));
            }
            r.Add(L(ja ? "スキル" : "Skill", Pct(skill)));
            if (w.m_shared.m_attack != null && w.m_shared.m_attack.m_attackStamina > 0f)
                r.Add(L(ja ? "攻撃のスタミナ" : "Attack stamina", Safe(() =>
                {
                    float u = 1f; p.GetSEMan().ModifyAttackStaminaUsage(1f, ref u);
                    return Pct(StaminaFactor(p.GetEquipmentAttackStaminaModifier(), u, skillF));
                })));
            return r;
        }

        internal static List<Line> Third(Player p)
        {
            bool ja = Ja();
            var r = Attack(p);
            r.Add(Head(ja ? "能力値" : "Attributes"));
            SkillState st = null;
            try { st = SkillSystem.Of(p); } catch (Exception) { }
            for (int i = 0; i < 7; i++)
            {
                int k = i;
                r.Add(L(SkillSystemUi.AttrName((Attr)k), st != null ? st.Attrs[k].ToString(CultureInfo.InvariantCulture) : "-"));
            }
            return r;
        }

        // ── 窓 ──

        internal static void Open()
        {
            Player p = Player.m_localPlayer;
            InventoryGui g = InventoryGui.instance;
            if (p == null || g == null || g.m_skillsDialog == null) return;
            if (!InventoryGui.IsVisible()) g.Show(null);
            if (g.IsSkillsPanelOpen) g.m_skillsDialog.OnClose();
            SkillLoadout.Close();
            SkillUnlock.Close();
            TechniquePage.Close();
            try { MagicUI.SpellBookWindow.Close(); } catch (Exception) { }
            try { Build(g.m_skillsDialog); }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag} 画面を組めなかった: {e}"); return; }
            _win.SetActive(true);
            _win.transform.SetAsLastSibling();
            try { Refresh(); }
            catch (Exception e) { Plugin.Log.LogWarning($"{Tag} 画面を埋められなかった: {e}"); Close(); }
        }

        internal static void Close() { if (_win != null) _win.SetActive(false); }

        private static void Build(SkillsDialog dlg)
        {
            if (_win != null) return;
            _win = SkillUiKit.Window(dlg, Root, W, H);
            SkillUiKit.Text(_win.transform, "title", Ja() ? "ステータス" : "Status", W / 2f - 200f, -Pad, 400f, 34f, 26f, TextAlignmentOptions.Center);
            SkillUiKit.Btn(_win.transform, "close", "X", W - Pad - 36f, -Pad, 36f, 36f, Close);
            _body = SkillUiKit.Area(_win.transform, "body", Pad, -(Pad + 46f), W - Pad * 2f, H - Pad * 2f - 46f);
            LastBuild = "window ok";
        }

        private static float _nextRefresh;
        private static string _lastSig;
        private static object _sigBody;

        private static string Sig(List<Line> lines)
        {
            var sb = new System.Text.StringBuilder(256);
            foreach (Line x in lines) sb.Append(x.Head).Append('\u001f').Append(x.Name).Append('\u001f').Append(x.Value).Append('\u001f').Append(x.Color.HasValue ? x.Color.Value.ToString() : "").Append('\u001e');
            return sb.ToString();
        }

        internal static void Refresh()
        {
            if (!IsOpen()) return;
            Player p = Player.m_localPlayer;
            if (p == null || _body == null) { Close(); return; }
            _nextRefresh = Time.time + 0.5f;
            List<Line> ll = Left(p), lr = Right(p), lt = Third(p);
            // 値が前と同じなら作り直さない（開いている間、0.5秒ごとに約110個の部品を壊して作っていた・2026-11-27 検証役の指摘）
            string sig = Sig(ll) + "|" + Sig(lr) + "|" + Sig(lt);
            if (sig == _lastSig && ReferenceEquals(_sigBody, _body)) return;
            _lastSig = sig; _sigBody = _body;
            SkillUiKit.Clear(_body);
            float colW = (_body.rect.width - 32f) / 3f;
            int rows = Column(_body, "l", ll, 0f, colW) + Column(_body, "r", lr, colW + 16f, colW) + Column(_body, "t", lt, (colW + 16f) * 2f, colW);
            LastRows = rows;
            LastBuild = $"rows={rows}";
        }

        private static int Column(Transform host, string id, List<Line> lines, float x, float w)
        {
            float y = 0f, rowH = 28f, headH = 32f;
            int n = 0;
            foreach (Line l in lines)
            {
                if (l.Head != null)
                {
                    if (n > 0) y -= 8f;
                    SkillUiKit.Text(host, $"{id}h{n}", l.Head, x, y, w, headH, 22f, TextAlignmentOptions.Left)?.SetColor(SkillUiKit.Orange);
                    y -= headH;
                }
                else
                {
                    SkillUiKit.Block(host, $"{id}b{n}", x, y, w, rowH - 2f, new Color(0f, 0f, 0f, 0.16f));
                    SkillUiKit.Text(host, $"{id}n{n}", l.Name, x + 8f, y - 1f, w * 0.55f, rowH - 4f, 19f, TextAlignmentOptions.Left);
                    TMP_Text v = SkillUiKit.Text(host, $"{id}v{n}", l.Value, x + w * 0.45f, y - 1f, w * 0.55f - 8f, rowH - 4f, 19f, TextAlignmentOptions.Right);
                    if (v != null) { v.richText = true; if (l.Color.HasValue) v.SetColor(l.Color.Value); }
                    y -= rowH;
                }
                n++;
            }
            return n;
        }

        internal static void Tick()
        {
            if (!IsOpen()) return;
            InventoryGui g = InventoryGui.instance;
            if (!InventoryGui.IsVisible() || (g != null && g.IsSkillsPanelOpen) || SkillLoadout.IsOpen() || SkillUnlock.IsOpen() || TechniquePage.IsOpen()) { Close(); return; }
            if (Time.time >= _nextRefresh) Refresh();
        }

        /// <summary>ui_lab（起動せずに画面を見る道具）の入口。</summary>
        public static GameObject UiLabPreview(SkillsDialog dlg)
        {
            Open();
            return _win;
        }
    }

    [HarmonyPatch(typeof(Hud), "Update")]
    internal static class StatusScreen_Tick
    {
        private static void Postfix() { try { StatusScreen.Tick(); } catch (Exception e) { FirstN.Log("st_tick", 3, $"{StatusScreen.Tag} 画面で落ちた: {e.Message}"); } }
    }
}
