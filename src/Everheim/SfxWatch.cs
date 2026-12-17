using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 生き物のそばで鳴った効果音の名前をログへ出す診断（2026-11-16・原因が分かったら切る）。
    ///
    /// 作者の言葉:「モブから変な音が鳴ってる。草を踏むみたいな。草原のモブが大体鳴ってる。」「猪・鹿・首みんな」
    ///
    /// 効果音の prefab（ZSFX）が生まれたとき、4m 以内でいちばん近いプレイヤー以外の生き物を探し、
    /// 「どの音が・どの生き物のそばで・その音の親は何か」を、音と生き物の組ごとに3回までログへ出す。
    /// 点けるのは作者の端末だけのファイル BepInEx/EverheimDev/sfxwatch.on があるときだけ（友人には効かない）。
    /// </summary>
    [HarmonyPatch(typeof(ZSFX), nameof(ZSFX.Awake))]
    public static class SfxWatch_ZSFX_Awake
    {
        private static int _on = -1;
        private static readonly Dictionary<string, int> Seen = new Dictionary<string, int>();

        private static bool On()
        {
            if (_on < 0)
            {
                try { _on = DevMarker.Fresh("sfxwatch.on") ? 1 : 0; }   // 書いてから 48 時間だけ効く（DevMarker.cs・2026-11-27）
                catch { _on = 0; }
                if (_on == 1) Plugin.Log.LogInfo("[SfxWatch] 測り始めた（生き物のそば 4m で鳴った効果音を出す）");
            }
            return _on == 1;
        }

        private static void Postfix(ZSFX __instance)
        {
            try
            {
                if (!On() || __instance == null) return;
                Vector3 p = __instance.transform.position;
                Character best = null;
                float bd = 16f;
                foreach (Character c in Character.GetAllCharacters())
                {
                    if (c == null || c.IsPlayer()) continue;
                    float d = (c.transform.position - p).sqrMagnitude;
                    if (d < bd) { bd = d; best = c; }
                }
                if (best == null) return;
                string sfx = __instance.gameObject.name.Replace("(Clone)", "");
                string who = best.gameObject.name.Replace("(Clone)", "");
                string key = sfx + "|" + who;
                Seen.TryGetValue(key, out int n);
                if (n >= 3) return;
                Seen[key] = n + 1;
                Transform par = __instance.transform.parent;
                string clip = "";
                try { var a = __instance.m_audioClips; if (a != null && a.Length > 0 && a[0] != null) clip = a[0].name; } catch { }
                Plugin.Log.LogInfo($"[SfxWatch] 音 {sfx}（{clip}）・そばの生き物 {who} {Mathf.Sqrt(bd):0.0}m・親 {(par != null ? par.name : "なし")}");
            }
            catch (Exception e) { FirstN.Log("sfxwatch", 3, $"[SfxWatch] 落ちた: {e.Message}"); }
        }
    }
}
