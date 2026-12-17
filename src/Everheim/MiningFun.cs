using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 銅と銀の採掘を退屈にしない（278_MiningFun・2026-11-20 作者「それ以外は全部採用しよう」＝案 A＋B）。
    /// 案は `docs/knowledge/仕組み/銅と銀の採掘が退屈になる理由と、手を入れる案.md`。
    ///
    /// A 弱点が光る: 鉱脈（MineRock5）を叩いていると、塊の1つに光が灯る。灯っている塊に当てると傷 ×WeakMultiplier、
    ///   続けて当てるほど次の光が早く灯る（外すと連続が切れる）。
    ///   🔵 光と倍率は叩いた人の端末だけで扱う（ZDO で配らない）。どの塊に当てたかは叩いた人の端末の `MineRock5.Damage` で分かり、
    ///   持ち主へ送る前に傷を増やせるので、他の人の光は要らない（2人で同じ鉱脈を掘っても、それぞれ自分の光を追う）。
    ///   手腕の物へのダメージ（SkillSystem_ObjectDamage）も同じ `Damage` で倍率を掛けるが、掛け算なので順は関係ない。
    ///   採掘のスキルの置き換え（ReplaceSkills_MineRock5）は持ち主の `RPC_Damage` で動くので重ならない。
    ///
    /// B 小当たりのくじ: 塊が割れるたびに LootChance で、その鉱脈の表から1つ一緒に出す（持ち主の端末の `DamageArea` で1回だけ引く）。
    ///   表（2026-11-20 作者の答え）: 銅＝琥珀・琥珀の真珠・ルビー（スルトリングの核は入れない）／銀＝水晶・黒曜石・ルビー・琥珀の真珠／塊ごと 2%。
    /// </summary>
    /// <summary>
    /// ゲームの中の物の、元の prefab の名前（2026-11-22 総点検）。MineRock5 は起きるときに GameObject の名前を
    /// 「___MineRock5 m_meshFilter」へ変えるので、gameObject.name では prefab が分からない。ZDO の prefab から引き、無ければ名前から「(Clone)」を外す。
    /// </summary>
    internal static class LivePrefabName
    {
        internal static string Of(Component c)
        {
            if (c == null) return "";
            try
            {
                ZNetView nv = c.GetComponent<ZNetView>();
                ZDO z = nv != null ? nv.GetZDO() : null;
                if (z != null && ZNetScene.instance != null)
                {
                    GameObject pf = ZNetScene.instance.GetPrefab(z.GetPrefab());
                    if (pf != null) return pf.name;
                }
            }
            catch { }
            return Utils.GetPrefabName(c.gameObject);
        }
    }

    internal static class MiningFunConfig
    {
        public const string Section = "278_MiningFun";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> CopperPrefixes;
        public static ConfigEntry<string> SilverPrefixes;
        public static ConfigEntry<bool> WeakSpotEnabled;
        public static ConfigEntry<float> WeakMultiplier;
        public static ConfigEntry<float> GlowSeconds;
        public static ConfigEntry<float> BaseDelay;
        public static ConfigEntry<float> StreakDelayFactor;
        public static ConfigEntry<float> MinDelay;
        public static ConfigEntry<bool> LootEnabled;
        public static ConfigEntry<float> LootChance;
        public static ConfigEntry<string> CopperLoot;
        public static ConfigEntry<string> SilverLoot;

        public static bool On() => Enabled != null && Enabled.Value;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "銅と銀の採掘に「光る弱点」と「小当たりのくじ」を足す。false で全部バニラに戻る。");
            CopperPrefixes = config.Bind(Section, "CopperPrefixes", "rock4_copper",
                "銅の鉱床とみなす prefab 名の頭（`,` 区切り）。");
            SilverPrefixes = config.Bind(Section, "SilverPrefixes", "silvervein",
                "銀の鉱脈とみなす prefab 名の頭（`,` 区切り）。");

            WeakSpotEnabled = config.Bind(Section, "WeakSpotEnabled", true,
                "A 光る弱点。叩いている鉱脈の塊の1つが光り、そこへ当てると傷が増える。");
            WeakMultiplier = config.Bind(Section, "WeakMultiplier", 3f,
                "光っている塊に当てたときの傷の倍率。");
            GlowSeconds = config.Bind(Section, "GlowSeconds", 3f,
                "光が灯っている秒数。過ぎると消えて連続が切れる。");
            BaseDelay = config.Bind(Section, "BaseDelay", 1.2f,
                "光が消えてから次の光が灯るまでの秒数（連続0のとき）。");
            StreakDelayFactor = config.Bind(Section, "StreakDelayFactor", 0.7f,
                "続けて当てるたびに、次の光までの秒数へ掛ける数（0.7 なら 1.2→0.84→0.59…）。");
            MinDelay = config.Bind(Section, "MinDelay", 0.3f,
                "次の光までの秒数の下限。");

            LootEnabled = config.Bind(Section, "LootEnabled", true,
                "B 小当たりのくじ。塊が割れるたびに低い確率で、表の品を1つ一緒に出す。");
            LootChance = config.Bind(Section, "LootChance", 0.02f,
                "塊1つが割れたときに当たる確率（0.02＝2%。2026-11-20 作者）。");
            CopperLoot = config.Bind(Section, "CopperLoot", "Amber:1,AmberPearl:1,Ruby:1",
                "銅のくじの表。`prefab名:重み` を `,` で区切る（2026-11-20 作者: 琥珀系＋ルビーだけ）。");
            SilverLoot = config.Bind(Section, "SilverLoot", "Crystal:1,Obsidian:1,Ruby:1,AmberPearl:1",
                "銀のくじの表。`prefab名:重み` を `,` で区切る（2026-11-20 作者: 水晶＋黒曜石＋宝石）。");
        }
    }

    internal static class MiningFun
    {
        internal enum Kind { None, Copper, Silver }

        internal static readonly MethodInfo GetAreaIndex = AccessTools.Method(typeof(MineRock5), "GetAreaIndex");
        internal static readonly MethodInfo GetHitArea = AccessTools.Method(typeof(MineRock5), "GetHitArea");
        internal static readonly AccessTools.FieldRef<MineRock5, ZNetView> NView =
            AccessTools.FieldRefAccess<MineRock5, ZNetView>("m_nview");
        internal static readonly FieldInfo HitAreas = AccessTools.Field(typeof(MineRock5), "m_hitAreas");

        internal static Kind KindOf(MineRock5 rock)
        {
            if (rock == null) return Kind.None;
            // 2026-11-22 総点検: バニラの MineRock5 は起きるときに自分の GameObject の名前を「___MineRock5 m_meshFilter」に変える。
            // gameObject.name で見ていたので、ゲームの中の鉱脈はどれも None になり、光もくじも一度も働いていなかった。元の prefab の名前で見る
            string n = LivePrefabName.Of(rock);
            if (Match(n, MiningFunConfig.CopperPrefixes.Value)) return Kind.Copper;
            if (Match(n, MiningFunConfig.SilverPrefixes.Value)) return Kind.Silver;
            return Kind.None;
        }

        private static bool Match(string name, string prefixes)
        {
            if (string.IsNullOrEmpty(prefixes)) return false;
            foreach (string p in prefixes.Split(','))
            {
                string t = p.Trim();
                if (t.Length > 0 && name.StartsWith(t, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        // ---------- 表 ----------
        private static readonly Dictionary<string, List<KeyValuePair<string, float>>> _tables = new Dictionary<string, List<KeyValuePair<string, float>>>();

        internal static List<KeyValuePair<string, float>> Table(string spec)
        {
            spec = spec ?? "";
            if (_tables.TryGetValue(spec, out var cached)) return cached;
            var list = new List<KeyValuePair<string, float>>();
            foreach (string part in spec.Split(','))
            {
                string s = part.Trim();
                if (s.Length == 0) continue;
                int c = s.IndexOf(':');
                string name = c < 0 ? s : s.Substring(0, c).Trim();
                float w = 1f;
                if (c >= 0) float.TryParse(s.Substring(c + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out w);
                if (name.Length > 0 && w > 0f) list.Add(new KeyValuePair<string, float>(name, w));
            }
            _tables[spec] = list;
            return list;
        }

        internal static string Pick(List<KeyValuePair<string, float>> table)
        {
            float sum = 0f;
            foreach (var kv in table) sum += kv.Value;
            if (sum <= 0f) return null;
            float r = UnityEngine.Random.value * sum;
            foreach (var kv in table)
            {
                r -= kv.Value;
                if (r <= 0f) return kv.Key;
            }
            return table[table.Count - 1].Key;
        }

        // ---------- A 光る弱点（叩いた人の端末だけ） ----------
        internal static MineRock5 Rock;
        internal static int GlowIdx = -1;
        internal static float GlowUntil, NextGlowAt, LastHitAt;
        internal static int Streak;
        private static GameObject _glow;
        private static MiningFunGlow _runner;

        internal static float Delay(int streak)
        {
            float d = MiningFunConfig.BaseDelay.Value * Mathf.Pow(Mathf.Clamp(MiningFunConfig.StreakDelayFactor.Value, 0.05f, 1f), streak);
            return Mathf.Max(MiningFunConfig.MinDelay.Value, d);
        }

        internal static void EnsureRunner()
        {
            if (_runner != null) return;
            var go = new GameObject("EvMiningFun");
            UnityEngine.Object.DontDestroyOnLoad(go);
            _runner = go.AddComponent<MiningFunGlow>();
        }

        internal static void Clear()
        {
            Rock = null;
            GlowIdx = -1;
            Streak = 0;
            HideGlow();
        }

        internal static void HideGlow()
        {
            if (_glow != null) _glow.SetActive(false);
        }

        internal static Collider AreaCollider(MineRock5 rock, int idx, out float health)
        {
            health = 0f;
            object a = GetHitArea?.Invoke(rock, new object[] { idx });
            if (a == null) return null;
            var t = Traverse.Create(a);
            health = t.Field("m_health").GetValue<float>();
            return t.Field("m_collider").GetValue<Collider>();
        }

        /// <summary>まだ残っている塊から、今の光と別の1つを選んで灯す。</summary>
        internal static void LightNext(Player p)
        {
            if (Rock == null || HitAreas == null) return;
            var areas = HitAreas.GetValue(Rock) as System.Collections.IList;
            if (areas == null || areas.Count == 0) return;
            var alive = new List<int>();
            for (int i = 0; i < areas.Count; i++)
            {
                Collider col = AreaCollider(Rock, i, out float hp);
                if (hp > 0f && col != null && i != GlowIdx) alive.Add(i);
            }
            if (alive.Count == 0) { Clear(); return; }
            int pick = alive[UnityEngine.Random.Range(0, alive.Count)];
            Collider c = AreaCollider(Rock, pick, out _);
            if (c == null) return;

            Vector3 eye = p.GetEyePoint();
            Vector3 surf = c.bounds.ClosestPoint(eye);
            Vector3 toEye = eye - surf;
            Vector3 pos = surf + (toEye.sqrMagnitude > 0.0001f ? toEye.normalized * 0.35f : Vector3.up * 0.35f);

            if (_glow == null)
            {
                _glow = new GameObject("EvMiningGlow");
                UnityEngine.Object.DontDestroyOnLoad(_glow);
                Light l = _glow.AddComponent<Light>();
                l.type = LightType.Point;
                l.color = new Color(1f, 0.82f, 0.35f);
                l.range = 2.2f;
                l.intensity = 3f;
                l.shadows = LightShadows.None;
            }
            _glow.transform.position = pos;
            _glow.SetActive(true);
            GlowIdx = pick;
            GlowUntil = Time.time + Mathf.Max(0.2f, MiningFunConfig.GlowSeconds.Value);
        }

        internal static void Pulse()
        {
            if (_glow == null || !_glow.activeSelf) return;
            Light l = _glow.GetComponent<Light>();
            if (l != null) l.intensity = 2.2f + Mathf.Sin(Time.time * 9f) * 1.0f;
        }
    }

    /// <summary>光が灯る・消える時刻を見る（叩いた人の端末だけ）。</summary>
    internal sealed class MiningFunGlow : MonoBehaviour
    {
        private void Update()
        {
            try
            {
                if (MiningFun.Rock == null) return;
                Player p = Player.m_localPlayer;
                float now = Time.time;
                if (!MiningFunConfig.On() || !MiningFunConfig.WeakSpotEnabled.Value || p == null || p.IsDead()
                    || MiningFun.Rock == null || !MiningFun.Rock
                    || Vector3.Distance(p.transform.position, MiningFun.Rock.transform.position) > 12f
                    || now - MiningFun.LastHitAt > 20f)
                {
                    MiningFun.Clear();
                    return;
                }

                if (MiningFun.GlowIdx >= 0)
                {
                    MiningFun.AreaCollider(MiningFun.Rock, MiningFun.GlowIdx, out float hp);
                    if (now > MiningFun.GlowUntil || hp <= 0f)
                    {
                        // 光を逃した（または他の人が割った）＝連続が切れる
                        if (now > MiningFun.GlowUntil) MiningFun.Streak = 0;
                        MiningFun.GlowIdx = -1;
                        MiningFun.HideGlow();
                        MiningFun.NextGlowAt = now + MiningFun.Delay(MiningFun.Streak);
                    }
                    else MiningFun.Pulse();
                }
                else if (now >= MiningFun.NextGlowAt)
                {
                    MiningFun.LightNext(p);
                }
            }
            catch (Exception e)
            {
                FirstN.Log("mf_glow", 3, "[Everheim/採掘] 光で落ちた: " + e.Message);
                MiningFun.Clear();
            }
        }
    }

    /// <summary>叩いた人の端末: どの塊に当てたかを見て、光っていれば傷を増やす。</summary>
    [HarmonyPatch(typeof(MineRock5), nameof(MineRock5.Damage))]
    internal static class MiningFun_Damage
    {
        private static void Prefix(MineRock5 __instance, HitData hit)
        {
            try
            {
                if (!MiningFunConfig.On() || !MiningFunConfig.WeakSpotEnabled.Value || hit == null) return;
                Player p = Player.m_localPlayer;
                if (p == null || hit.m_attacker != p.GetZDOID() || hit.m_damage.m_pickaxe <= 0f) return;
                if (MiningFun.KindOf(__instance) == MiningFun.Kind.None || hit.m_hitCollider == null || MiningFun.GetAreaIndex == null) return;

                int idx = (int)MiningFun.GetAreaIndex.Invoke(__instance, new object[] { hit.m_hitCollider });
                if (idx < 0) return;

                float now = Time.time;
                MiningFun.EnsureRunner();
                if (MiningFun.Rock != __instance)
                {
                    MiningFun.Clear();
                    MiningFun.Rock = __instance;
                    MiningFun.NextGlowAt = now + MiningFun.Delay(0);
                }
                MiningFun.LastHitAt = now;

                if (MiningFun.GlowIdx < 0 || now > MiningFun.GlowUntil) return;
                if (idx == MiningFun.GlowIdx)
                {
                    hit.ApplyModifier(Mathf.Max(1f, MiningFunConfig.WeakMultiplier.Value));
                    MiningFun.Streak++;
                    MiningFun.GlowIdx = -1;
                    MiningFun.HideGlow();
                    MiningFun.NextGlowAt = now + MiningFun.Delay(MiningFun.Streak);
                }
                else
                {
                    MiningFun.Streak = 0;   // 外した: 光はそのまま残し、連続だけ切る
                }
            }
            catch (Exception e) { FirstN.Log("mf_dmg", 3, "[Everheim/採掘] 弱点で落ちた: " + e.Message); }
        }
    }

    /// <summary>持ち主の端末: 塊が割れた瞬間に1回だけくじを引く。</summary>
    [HarmonyPatch(typeof(MineRock5), "DamageArea")]
    internal static class MiningFun_DamageArea
    {
        private static void Prefix(MineRock5 __instance, int __0, out float __state)
        {
            __state = 0f;
            try
            {
                if (!MiningFunConfig.On() || !MiningFunConfig.LootEnabled.Value) return;
                if (MiningFun.KindOf(__instance) == MiningFun.Kind.None) return;
                MiningFun.AreaCollider(__instance, __0, out __state);
            }
            catch { __state = 0f; }
        }

        private static void Postfix(MineRock5 __instance, int __0, float __state)
        {
            if (__state <= 0f) return;
            try
            {
                ZNetView nv = MiningFun.NView(__instance);
                if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
                Collider col = MiningFun.AreaCollider(__instance, __0, out float hp);
                if (hp > 0f) return;   // まだ割れていない
                if (UnityEngine.Random.value >= MiningFunConfig.LootChance.Value) return;

                MiningFun.Kind k = MiningFun.KindOf(__instance);
                string spec = k == MiningFun.Kind.Copper ? MiningFunConfig.CopperLoot.Value : MiningFunConfig.SilverLoot.Value;
                string name = MiningFun.Pick(MiningFun.Table(spec));
                if (name == null || ObjectDB.instance == null) return;
                GameObject prefab = ObjectDB.instance.GetItemPrefab(name);
                if (prefab == null) { FirstN.Log("mf_loot_" + name, 1, "[Everheim/採掘] くじの品が見つからない: " + name); return; }

                Vector3 pos = (col != null ? col.bounds.center : __instance.transform.position) + Vector3.up * 0.3f;
                UnityEngine.Object.Instantiate(prefab, pos, Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f));
            }
            catch (Exception e) { FirstN.Log("mf_loot", 3, "[Everheim/採掘] くじで落ちた: " + e.Message); }
        }
    }
}
