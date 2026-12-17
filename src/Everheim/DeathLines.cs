using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Everheim
{
    /// <summary>
    /// 死んだときの選択画面（RespawnChoice.cs）の本文に出す文言（2026-11-19）。
    ///
    /// 作者の言葉:「ボタンの上になんも文字がないの殺風景だから、色んなゲームで死んだときの文言を集めてきて、ランダムで出力するようにしよう。
    ///   特定のmdファイルの中から取り出すみたいな感じにするか、1文言1ファイルにして、少しクリックで会話できるようにするかで悩む。」
    /// → 1つの md（`Resources/death_lines.md`・dll に埋め込み）にして、`---` で区切った1かたまりを1つの会話にした。
    ///   本文をクリックすると次の行、最後の行の次は別の会話。BepInEx\config\Everheim\death_lines.md があればそちらを読む。
    /// </summary>
    internal static class DeathLines
    {
        private const string Resource = "Everheim.data.deathlines.md";
        private static List<string[]> _blocks;
        private static int _block = -1;
        private static int _line;

        private static readonly FieldInfo FInstance = AccessTools.Field(typeof(UnifiedPopup), "instance");
        private static readonly FieldInfo FBody = AccessTools.Field(typeof(UnifiedPopup), "bodyText");
        private static DeathLineClick _click;
        private static bool _hadRaycast;

        internal static string OverridePath => Path.Combine(BepInEx.Paths.ConfigPath, Path.Combine("Everheim", "death_lines.md"));

        private static void Load()
        {
            if (_blocks != null) return;
            _blocks = new List<string[]>();
            string text = null;
            try
            {
                if (File.Exists(OverridePath)) text = File.ReadAllText(OverridePath);
                else
                    using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(Resource))
                        if (s != null) using (var r = new StreamReader(s)) text = r.ReadToEnd();
            }
            catch (Exception e) { Plugin.Log.LogWarning("[DeathLines] 文言を読めなかった: " + e.Message); }
            if (text == null) return;
            var cur = new List<string>();
            bool inComment = false;
            foreach (string raw in text.Replace("\r", "").Split('\n'))
            {
                string l = raw.Trim();
                if (inComment) { if (l.Contains("-->")) inComment = false; continue; }
                if (l.StartsWith("<!--")) { inComment = !l.Contains("-->"); continue; }
                if (l == "---") { if (cur.Count > 0) _blocks.Add(cur.ToArray()); cur.Clear(); continue; }
                if (l.Length == 0 || l.StartsWith("#")) continue;
                cur.Add(l);
            }
            if (cur.Count > 0) _blocks.Add(cur.ToArray());
            Plugin.Log.LogInfo($"[DeathLines] 会話 {_blocks.Count} 件（{(File.Exists(OverridePath) ? OverridePath : "埋め込み")}）");
        }

        /// <summary>新しい会話をランダムで選び、最初の行を返す（直前と同じ会話は避ける）。</summary>
        internal static string Start()
        {
            Load();
            if (_blocks == null || _blocks.Count == 0) return "";
            int b = UnityEngine.Random.Range(0, _blocks.Count);
            if (_blocks.Count > 1 && b == _block) b = (b + 1 + UnityEngine.Random.Range(0, _blocks.Count - 1)) % _blocks.Count;
            _block = b;
            _line = 0;
            return _blocks[_block][0];
        }

        /// <summary>今の会話の次の行。最後の行の次は別の会話。</summary>
        internal static string Next()
        {
            if (_blocks == null || _block < 0 || _block >= _blocks.Count) return Start();
            _line++;
            return _line < _blocks[_block].Length ? _blocks[_block][_line] : Start();
        }

        /// <summary>今出ている選択画面の本文に、クリックで次の行へ進む仕掛けを付ける。</summary>
        internal static void Attach()
        {
            try
            {
                object ui = FInstance?.GetValue(null);
                TMP_Text body = ui != null ? FBody?.GetValue(ui) as TMP_Text : null;
                if (body == null) return;
                if (_click != null && _click.gameObject == body.gameObject) return;
                Detach();
                _hadRaycast = body.raycastTarget;
                body.raycastTarget = true;
                _click = body.gameObject.AddComponent<DeathLineClick>();
                _click.Body = body;
            }
            catch (Exception e) { FirstN.Log("deathlines.attach", 3, "[DeathLines] 本文に付けられなかった: " + e.Message); }
        }

        /// <summary>選択画面を閉じたら外す（同じ本文の欄はほかの画面でも使い回される）。</summary>
        internal static void Detach()
        {
            if (_click == null) return;
            try
            {
                if (_click.Body != null) _click.Body.raycastTarget = _hadRaycast;
                UnityEngine.Object.Destroy(_click);
            }
            catch (Exception) { }
            _click = null;
        }
    }

    internal sealed class DeathLineClick : MonoBehaviour, IPointerClickHandler
    {
        internal TMP_Text Body;

        public void OnPointerClick(PointerEventData eventData)
        {
            try { if (Body != null) Body.text = DeathLines.Next(); }
            catch (Exception) { }
        }
    }
}
