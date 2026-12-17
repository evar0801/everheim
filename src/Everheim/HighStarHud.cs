using System;
using System.Collections;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 星3〜5（レベル4〜6）の敵にも、頭上のバーに星を出す（2026-11-25）。
    ///
    /// 作者の言葉:「task1.星がついてないのに、死ぬほど固くて攻撃力がある敵が種類関係なしで出ています。原因を特定し解決して。」
    ///
    /// 原因（段B・assembly_valheim の EnemyHud.UpdateHuds を逆コンパイル）: バニラは level_2（星1）を `level == 2`、
    ///   level_3（星2）を `level == 3` のときだけ点ける。Everheim は星5まで振り（40_CreatureLevels の StarChanceTable）、
    ///   体力は 2^星（HealthPowerBase）なので、星3以上は星が1つも見えないまま体力 ×8〜×32・ダメージ +150〜250% になっていた。
    ///
    /// 直し: UpdateHuds の後で、レベル4以上のバーは level_3 を点け、その中の最後の星を複製して、星の数だけ横に並べる。
    ///   複製は「evh_star_<n>」の名前で level_3 の子に残し、次から使い回す（バーは敵ごとに作られ、敵が消えると一緒に消える）。
    /// </summary>
    [HarmonyPatch(typeof(EnemyHud), "UpdateHuds")]
    public static class HighStarHud
    {
        private const string Prefix = "evh_star_";
        private const string HiName = "evh_level_hi";
        private static FieldInfo _huds, _char, _l3, _gui;
        private static bool _warned;

        private static void Postfix(EnemyHud __instance)
        {
            try
            {
                if (_huds == null) _huds = AccessTools.Field(typeof(EnemyHud), "m_huds");
                var dict = _huds?.GetValue(__instance) as IDictionary;
                if (dict == null) return;
                foreach (DictionaryEntry e in dict)
                {
                    object hud = e.Value;
                    if (hud == null) continue;
                    if (_char == null)
                    {
                        Type t = hud.GetType();
                        _char = AccessTools.Field(t, "m_character");
                        _l3 = AccessTools.Field(t, "m_level3");
                        _gui = AccessTools.Field(t, "m_gui");
                    }
                    var c = _char.GetValue(hud) as Character;
                    var l3 = _l3.GetValue(hud) as RectTransform;
                    var gui = _gui.GetValue(hud) as GameObject;
                    if (c == null || l3 == null || gui == null || !gui.activeSelf) continue;
                    int level = c.GetLevel();
                    int extra = Mathf.Clamp(level - 3, 0, 8);
                    // 🔴 バニラは毎フレーム level_3 を SetActive(level == 3) で消すので、それを付け直すと UI が毎フレーム消えて付き、
                    //   バーの画面全体の描き直しが毎フレーム走った（2026-11-26・星5の敵がいると全員が重い件の原因）。
                    //   星3以上は level_3 の写し（evh_level_hi）を別に持ち、状態が変わったときだけ付け消しする。
                    Transform hi = l3.parent != null ? l3.parent.Find(HiName) : null;
                    if (extra <= 0)
                    {
                        if (hi != null && hi.gameObject.activeSelf) hi.gameObject.SetActive(false);
                        continue;
                    }
                    if (hi == null)
                    {
                        var go = UnityEngine.Object.Instantiate(l3.gameObject, l3.parent, false);
                        go.name = HiName;
                        hi = go.transform;
                        var rt = (RectTransform)hi;
                        rt.anchoredPosition = l3.anchoredPosition;
                        rt.localScale = l3.localScale;
                    }
                    if (!hi.gameObject.activeSelf) hi.gameObject.SetActive(true);
                    Show((RectTransform)hi, extra);
                }
            }
            catch (Exception ex)
            {
                if (!_warned) { _warned = true; Plugin.Log.LogWarning("[HighStarHud] 星3以上の表示で落ちた: " + ex.Message); }
            }
        }

        /// <summary>level_3 の中の星（複製でないもの）の最後を元に、extra 個の複製を点け、それ以外の複製は消す。</summary>
        private static void Show(RectTransform l3, int extra)
        {
            RectTransform last = null, prev = null;
            int have = 0;
            for (int i = 0; i < l3.childCount; i++)
            {
                var ch = l3.GetChild(i) as RectTransform;
                if (ch == null) continue;
                if (ch.name.StartsWith(Prefix, StringComparison.Ordinal))
                {
                    int n;
                    if (int.TryParse(ch.name.Substring(Prefix.Length), out n)) { have = Mathf.Max(have, n); ch.gameObject.SetActive(n <= extra); }
                    continue;
                }
                prev = last; last = ch;
            }
            if (extra <= have || last == null) return;
            Vector2 step = prev != null ? last.anchoredPosition - prev.anchoredPosition : new Vector2(last.rect.width, 0f);
            if (step.sqrMagnitude < 1f) step = new Vector2(Mathf.Max(8f, last.rect.width), 0f);
            for (int n = have + 1; n <= extra; n++)
            {
                var go = UnityEngine.Object.Instantiate(last.gameObject, l3, false);
                go.name = Prefix + n;
                var rt = (RectTransform)go.transform;
                rt.anchoredPosition = last.anchoredPosition + step * n;
                go.SetActive(true);
            }
        }
    }
}
