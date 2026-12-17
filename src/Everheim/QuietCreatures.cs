using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 263_QuietCreatures — mod の生き物の音を抑える（2026-11-18）。
    ///
    /// 作者の言葉:「バニラモブじゃなくて、modモブの木クモと蠅取りがうるさいらしい。至急修正して。」
    ///   木クモ＝$enemy_treespider（MonsterLabZ の TreeSpider）、蠅取り＝$enemy_jumpingspider（MonsterLabZ・草原）。
    ///
    /// やること（各自の端末で効く。音はクライアントが鳴らす）:
    ///   ①鳴き声: BaseAI の m_idleSoundInterval を IdleIntervalMult 倍、m_idleSoundChance を IdleChanceMult 倍（その生き物の値だけ）。
    ///   ②音量: その生き物が使う音の部品（鳴き声・見つけたとき・被弾・死・足音）の ZSFX / AudioSource の音量を Volume 倍。
    ///      🔴 ほかの生き物（バニラを含む）も使っている音の部品は、元を下げずに「音量を下げた写し」を作り、対象の prefab と本体の参照だけを写しへ替える
    ///      （2026-11-22 総点検: 前は共有の物を下げない作りで、木クモと蠅取りの音は 9 個とも共有だったため一度も下がっていなかった）。
    ///      武器（Humanoid の持ち物）の攻撃の音は、他の生き物と同じ品を使うことがあるので替えない。
    /// </summary>
    internal static class QuietCreaturesConfig
    {
        public const string Section = "263_QuietCreatures";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Names;
        public static ConfigEntry<float> Volume, IdleIntervalMult, IdleChanceMult;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "mod の生き物の音を抑える。");
            Names = c.Bind(Section, "Names", "$enemy_treespider,$enemy_jumpingspider",
                "抑える生き物（Character の m_name か prefab の名前をカンマ区切り）。既定は MonsterLabZ の木クモと蠅取り（2026-11-18 作者「うるさいらしい」）。");
            Volume = c.Bind(Section, "Volume", 0.35f, new ConfigDescription("その生き物だけが使う音の部品の音量の倍率。", new AcceptableValueRange<float>(0f, 1f)));
            IdleIntervalMult = c.Bind(Section, "IdleIntervalMult", 3f, new ConfigDescription("鳴き声の間隔の倍率（大きいほど鳴かない）。", new AcceptableValueRange<float>(1f, 20f)));
            IdleChanceMult = c.Bind(Section, "IdleChanceMult", 0.5f, new ConfigDescription("鳴き声を出す確率の倍率。", new AcceptableValueRange<float>(0f, 1f)));
        }
    }

    internal static class QuietCreatures
    {
        private const string Tag = "[Everheim/静かに]";
        private static HashSet<string> _names;
        private static string _namesSrc;
        private static bool _volumeDone;
        private static readonly HashSet<int> _idleDone = new HashSet<int>();

        private static bool Match(Character c)
        {
            string src = QuietCreaturesConfig.Names.Value ?? "";
            if (src != _namesSrc)
            {
                _namesSrc = src;
                _names = new HashSet<string>(src.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0), StringComparer.OrdinalIgnoreCase);
            }
            return _names.Contains(c.m_name ?? "") || _names.Contains(Utils.GetPrefabName(c.gameObject));
        }

        internal static void OnAwake(Character c)
        {
            if (!QuietCreaturesConfig.Enabled.Value || c == null || c.IsPlayer() || !Match(c)) return;
            BaseAI ai = c.GetComponent<BaseAI>();
            if (ai != null && _idleDone.Add(ai.GetInstanceID()))
            {
                ai.m_idleSoundInterval *= QuietCreaturesConfig.IdleIntervalMult.Value;
                ai.m_idleSoundChance *= QuietCreaturesConfig.IdleChanceMult.Value;
            }
            if (!_volumeDone) { _volumeDone = true; QuietVolumes(); }
            else if (_regScene != ZNetScene.instance && ZNetScene.instance != null)
            {
                // ワールドを入り直すと ZNetScene は作り直され、名前の表から写しが消える（prefab の差し替えは残る）
                _regScene = ZNetScene.instance;
                foreach (GameObject q in _quiet.Values) if (q != null && q.name.EndsWith(QuietSuffix)) RegisterNet(q);
            }
            Requiet(c.gameObject);   // 起きた本体も（prefab を差し替える前に作られた本体は元の音を指している）
        }

        // 2026-11-22 総点検: 木クモと蠅取りの音の部品は 9 個とも他の生き物と共有で、「共有は下げない」作りでは 0 個にしか当たらず、音量は一度も下がっていなかった。
        // 共有の元の音は触らず、対象が指す先だけを「音量を下げた写し」へ差し替える（写しは非表示の入れ物の下に置き、起きないようにする）。
        private static GameObject _holder;
        private static readonly Dictionary<GameObject, GameObject> _quiet = new Dictionary<GameObject, GameObject>();
        internal static GameObject OriginalOf(GameObject copy) => _quiet.FirstOrDefault(kv => kv.Value == copy).Key;
        internal static int CopyCount => _quiet.Count;

        /// <summary>対象の生き物の prefab が使う音の部品の「音量を下げた写し」を作り、対象の prefab の参照を差し替える。</summary>
        private static ZNetScene _regScene;

        private static void QuietVolumes()
        {
            if (ZNetScene.instance == null) return;
            _regScene = ZNetScene.instance;
            var mine = new HashSet<GameObject>();
            var others = new HashSet<GameObject>();
            var targets = new List<GameObject>();
            foreach (GameObject pf in ZNetScene.instance.m_prefabs)
            {
                if (pf == null) continue;
                Character ch = pf.GetComponent<Character>();
                if (ch == null) continue;
                bool me = !ch.IsPlayer() && Match(ch);
                if (me) targets.Add(pf);
                Collect(pf, me ? mine : others);
            }
            float v = QuietCreaturesConfig.Volume.Value;
            var skipped = new List<string>();
            int net = 0;
            foreach (GameObject sfx in mine)
            {
                // 会心・背後の一撃の音は、叩いた側への手応えなので触らない
                if (sfx.name.IndexOf("crit", StringComparison.OrdinalIgnoreCase) >= 0 || sfx.name.IndexOf("backstab", StringComparison.OrdinalIgnoreCase) >= 0) { skipped.Add(sfx.name); continue; }
                if (_holder == null)
                {
                    _holder = new GameObject("EvQuietSfx");
                    _holder.SetActive(false);
                    UnityEngine.Object.DontDestroyOnLoad(_holder);
                }
                bool isNet = sfx.GetComponentInChildren<ZNetView>(true) != null;
                GameObject q = UnityEngine.Object.Instantiate(sfx, _holder.transform, false);
                // ネットに載る音（木クモの鳴き声・見つけたとき・被弾・死は 4 つとも ZNetView を持つ）は、名前を変えた写しを ZNetScene に足す。
                // 鳴らした端末が写しの名前で ZDO を作り、ほかの端末も同じ名前の写し（各端末で同じく作って足してある）を出すので、誰の耳でも静かになる
                q.name = isNet ? sfx.name + QuietSuffix : sfx.name;
                foreach (ZSFX z in q.GetComponentsInChildren<ZSFX>(true)) { z.m_minVol *= v; z.m_maxVol *= v; }
                foreach (AudioSource a in q.GetComponentsInChildren<AudioSource>(true)) a.volume *= v;
                if (isNet && !RegisterNet(q)) { UnityEngine.Object.Destroy(q); skipped.Add(sfx.name + "(登録できない)"); continue; }
                if (isNet) net++;
                _quiet[sfx] = q;
            }
            int swapped = 0;
            foreach (GameObject pf in targets) swapped += Requiet(pf);
            Plugin.Log.LogInfo($"{Tag} 対象 {string.Join(",", targets.Select(t => t.name))}・音の部品の写し {_quiet.Count} 個（うちネットに載る {net} 個は名前を変えて登録）×{v:0.##}（共有の元は触らない）・prefab の参照を {swapped} か所差し替えた"
                + (skipped.Count > 0 ? $"・写さなかった {string.Join(",", skipped)}" : ""));
        }

        internal const string QuietSuffix = "_evquiet";

        /// <summary>ネットに載る音の写しを ZNetScene の名前の表へ足す（m_prefabs の一覧には入れない。ほかの mod が一覧を回して拾わないように）。</summary>
        private static bool RegisterNet(GameObject q)
        {
            try
            {
                var named = AccessTools.Field(typeof(ZNetScene), "m_namedPrefabs")?.GetValue(ZNetScene.instance) as Dictionary<int, GameObject>;
                if (named == null) return false;
                named[q.name.GetStableHashCode()] = q;
                return ZNetScene.instance.GetPrefab(q.name) == q;
            }
            catch (Exception e) { FirstN.Log("quiet-reg", 3, $"{Tag} 写しを登録できない: {e.Message}"); return false; }
        }

        /// <summary>その物（prefab か本体）の生き物の音の参照を、音量を下げた写しへ差し替える。差し替えた数を返す。</summary>
        private static int Requiet(GameObject root)
        {
            if (root == null || _quiet.Count == 0) return 0;
            int n = 0;
            foreach (Component comp in root.GetComponents<Component>())
            {
                if (comp == null) continue;
                if (comp is FootStep fs && fs.m_effects != null)
                    foreach (var se in fs.m_effects)
                        if (se?.m_effectPrefabs != null)
                            for (int i = 0; i < se.m_effectPrefabs.Length; i++)
                                if (se.m_effectPrefabs[i] != null && _quiet.TryGetValue(se.m_effectPrefabs[i], out GameObject q1)) { se.m_effectPrefabs[i] = q1; n++; }
                foreach (FieldInfo f in comp.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (f.FieldType != typeof(EffectList)) continue;
                    EffectList l = f.GetValue(comp) as EffectList;
                    if (l?.m_effectPrefabs == null) continue;
                    foreach (var e in l.m_effectPrefabs)
                        if (e?.m_prefab != null && _quiet.TryGetValue(e.m_prefab, out GameObject q2)) { e.m_prefab = q2; n++; }
                }
            }
            return n;
        }

        private static void Collect(GameObject pf, HashSet<GameObject> into)
        {
            foreach (Component comp in pf.GetComponents<Component>())
            {
                if (comp == null) continue;
                if (comp is FootStep fs && fs.m_effects != null)
                    foreach (var se in fs.m_effects) if (se?.m_effectPrefabs != null) foreach (var g in se.m_effectPrefabs) Add(g, into);
                foreach (FieldInfo f in comp.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                    if (f.FieldType == typeof(EffectList)) AddList(f.GetValue(comp) as EffectList, into);
                if (comp is Humanoid h)
                {
                    foreach (GameObject it in (h.m_defaultItems ?? new GameObject[0]).Concat(h.m_randomWeapon ?? new GameObject[0]))
                    {
                        var shared = it != null ? it.GetComponent<ItemDrop>()?.m_itemData?.m_shared : null;
                        if (shared == null) continue;
                        foreach (Attack at in new[] { shared.m_attack, shared.m_secondaryAttack })
                        {
                            if (at == null) continue;
                            AddList(at.m_startEffect, into); AddList(at.m_hitEffect, into);
                            AddList(at.m_triggerEffect, into); AddList(at.m_trailStartEffect, into);
                        }
                    }
                }
            }
        }

        private static void AddList(EffectList l, HashSet<GameObject> into)
        {
            if (l?.m_effectPrefabs == null) return;
            foreach (var e in l.m_effectPrefabs) Add(e?.m_prefab, into);
        }

        private static void Add(GameObject g, HashSet<GameObject> into)
        {
            if (g != null && (g.GetComponentInChildren<ZSFX>(true) != null || g.GetComponentInChildren<AudioSource>(true) != null)) into.Add(g);
        }
    }

    [HarmonyPatch(typeof(Character), "Awake")]
    internal static class QuietCreaturesAwakePatch
    {
        private static void Postfix(Character __instance)
        {
            try { QuietCreatures.OnAwake(__instance); }
            catch (Exception e) { FirstN.Log("quiet", 3, "[Everheim/静かに] 落ちた: " + e.Message); }
        }
    }
}
