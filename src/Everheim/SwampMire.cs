using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 131_SwampMire — 沼7「泥に沈む重装」（[V-159] で作者が選んだ沼の趣向・docs/design/swamp_revenant_and_mire.md）。
    ///   沼の浅瀬と泥の地面では、着ている防具が重いほど足が沈んで遅くなる。重い鎧で固めるか、軽い鎧で動きを取るかを選ばせる。
    ///   木道（建物）・鍬で舗装した道・岩・船の上では沈まない＝沼に道を敷く理由になる。泳いでいる間は掛けない。
    ///
    /// 実物で確かめた足場（ゲーム本体 2026-10-29 版の Character.UpdateWalking を ilspycmd で逆コンパイル）:
    ///   - 歩き・走りの速さは「液体の抵抗（ApplyLiquidResistance・水は深さに応じて最大 約−35%）→ 状態異常の速さ
    ///     （SEMan.ApplyStatusEffectSpeedMods）→ 灰の地の溶岩・極北の深雪」の順に削られる。ここは状態異常で入れる
    ///     （HUD に出て、なぜ遅いかが見える）。曲がる速さにも同じ補正が掛かる（バニラの凍え・タールと同じ）。
    ///   - 足元が地形かは Character.GetLastGroundCollider に Heightmap が付いているかで分かる。
    ///     舗装は Heightmap.GetPaintMask の青（b &gt; 0.5）。
    ///   - 🔴 101_SpeedClamp の状態異常の出口は「速くなった分」だけを消すので、遅くするこの状態異常はそのまま通る。
    /// 2026-10-30 作者「一定以上の速度ペナルティがかかった装備に限定すればいいのでは？」で、判定を防具の重さから移動のペナルティの合計へ替えた。
    /// 比べる相手（実測表 gear_stats_1.0.md の一式の合計）: −8% が中装、−10% が鉄相当、−14〜−18% が重騎士の鎧。
    /// </summary>
    internal static class SwampMireConfig
    {
        public const string Section = "131_SwampMire";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> LightPenalty;
        public static ConfigEntry<float> HeavyPenalty;
        public static ConfigEntry<float> WaterSlow;
        public static ConfigEntry<float> MudSlow;
        public static ConfigEntry<float> WaterDepth;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、沼の浅瀬と泥の地面で、防具が重いほど足が遅くなる（沼7・[V-159]）。");
            LightPenalty = config.Bind(Section, "LightPenalty", 4f,
                "着ている防具（兜・胴・脚・マント）の移動のペナルティの合計（%）がこれ未満なら沈まない。");
            HeavyPenalty = config.Bind(Section, "HeavyPenalty", 10f,
                "移動のペナルティの合計（%）がこれ以上で一番深く沈む（鉄相当の一式は −10%）。");
            WaterSlow = config.Bind(Section, "WaterSlow", 0.25f,
                "浅瀬（水が WaterDepth より深い）で一番重いときに削る速さの割合（0.25＝−25%）。バニラの水の抵抗の後に掛かる。");
            MudSlow = config.Bind(Section, "MudSlow", 0.10f,
                "泥の地面（沼の地形の上・舗装していない）で一番重いときに削る速さの割合。");
            WaterDepth = config.Bind(Section, "WaterDepth", 0.3f,
                "足元の水がこの深さ（m）以上なら浅瀬として数える。浅い水たまりは泥の扱い。");

            ServerConfig.Register("smOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("smLight", () => ServerConfig.Num(LightPenalty.Value));
            ServerConfig.Register("smHeavy", () => ServerConfig.Num(HeavyPenalty.Value));
            ServerConfig.Register("smWater", () => ServerConfig.Num(WaterSlow.Value));
            ServerConfig.Register("smMud", () => ServerConfig.Num(MudSlow.Value));
            ServerConfig.Register("smDepth", () => ServerConfig.Num(WaterDepth.Value));
        }

        public static bool On => Enabled != null && ServerConfig.GetInt("smOn", Enabled.Value ? 1 : 0) == 1;
        public static float Light => LightPenalty == null ? 4f : ServerConfig.GetFloat("smLight", LightPenalty.Value);
        public static float Heavy => HeavyPenalty == null ? 10f : ServerConfig.GetFloat("smHeavy", HeavyPenalty.Value);
        public static float Water => Mathf.Clamp01(WaterSlow == null ? 0.25f : ServerConfig.GetFloat("smWater", WaterSlow.Value));
        public static float Mud => Mathf.Clamp01(MudSlow == null ? 0.10f : ServerConfig.GetFloat("smMud", MudSlow.Value));
        public static float Depth => WaterDepth == null ? 0.3f : ServerConfig.GetFloat("smDepth", WaterDepth.Value);
    }

    internal enum MireGround { None, Mud, Water }

    internal static class SwampMire
    {
        internal const string Tag = "[SwampMire] ";
        internal const string SeName = "EH_SwampMire";
        private static SE_SwampMire _template;
        private static int _seHash;
        internal static int SeHash => _seHash != 0 ? _seHash : (_seHash = SeName.GetStableHashCode());
        internal static SE_SwampMire Template => _template;

        /// <summary>防具の重さと足元から、削る速さの割合を出す（0〜1）。重さは軽い線で 0、重い線で最大へ直線で伸びる。</summary>
        internal static float SlowFor(float weight, MireGround g, float light, float heavy, float water, float mud)
        {
            if (g == MireGround.None) return 0f;
            float span = heavy - light;
            float frac = span <= 0.001f ? (weight > light ? 1f : 0f) : Mathf.Clamp01((weight - light) / span);
            // 🔴 0.9 で止める: 遅さが 1 に届くとジャンプの可否（速さ ≤ 0 で跳べない）まで止まる（敵対レビュー A）
            return frac * Mathf.Clamp(g == MireGround.Water ? water : mud, 0f, 0.9f);
        }

        internal static float SlowFor(float weight, MireGround g) =>
            SlowFor(weight, g, SwampMireConfig.Light, SwampMireConfig.Heavy, SwampMireConfig.Water, SwampMireConfig.Mud);

        /// <summary>着ている防具（兜・胴・脚・マント）の移動のペナルティの合計（%・正の数）。プラスの品があれば差し引く。</summary>
        internal static float ArmorPenalty(Humanoid h)
        {
            if (h == null || h.GetInventory() == null) return 0f;
            float m = 0f;
            foreach (ItemDrop.ItemData item in h.GetInventory().GetEquippedItems())
            {
                if (item == null || item.m_shared == null) continue;
                ItemDrop.ItemData.ItemType t = item.m_shared.m_itemType;
                if (t == ItemDrop.ItemData.ItemType.Helmet || t == ItemDrop.ItemData.ItemType.Chest
                    || t == ItemDrop.ItemData.ItemType.Legs || t == ItemDrop.ItemData.ItemType.Shoulder)
                    m += item.m_shared.m_movementModifier;
            }
            return Mathf.Max(0f, -m * 100f);
        }

        private static MireGround _lastGround;
        private static float _lastGroundAt;

        /// <summary>
        /// 足元の判定。沼の中で、屋外・泳いでいない・船や乗り物でないときだけ。
        /// 浅瀬（水が Depth 以上）＞ 泥（地形の上で舗装していない）＞ なし（建物・岩・舗装・木の根の上）。
        /// 跳んでいる間（地面にも水にも触れていない）は、0.6 秒まで直前の足元を引き継ぐ（跳ぶたびに外れて点滅しないように）。
        /// </summary>
        internal static MireGround Ground(Player p)
        {
            if (p == null || p.IsDead() || p.GetCurrentBiome() != Heightmap.Biome.Swamp) return MireGround.None;
            if (p.InInterior() || p.IsSwimming() || p.IsAttached() || p.IsRiding() || p.GetStandingOnShip() != null) return MireGround.None;
            if (p.InLiquid() && p.GetLiquidLevel() - p.transform.position.y >= SwampMireConfig.Depth) return Remember(MireGround.Water);
            if (!p.IsOnGround())
                return Time.time - _lastGroundAt < 0.6f ? _lastGround : MireGround.None;
            Collider col = p.GetLastGroundCollider();
            Heightmap hm = col != null ? col.GetComponent<Heightmap>() : null;
            if (hm == null) return Remember(MireGround.None);                       // 建物・岩・木の根の上は固い
            if (hm.GetPaintMask(p.transform.position).b > 0.5f) return Remember(MireGround.None);   // 鍬で舗装した道
            return Remember(MireGround.Mud);
        }

        private static MireGround Remember(MireGround g)
        {
            _lastGround = g;
            _lastGroundAt = Time.time;
            return g;
        }

        private static float _next;
        private static float _loggedSlow = -1f;

        /// <summary>本人の端末で 0.2 秒おきに足元と重さを見て、状態異常を付け外しする。</summary>
        internal static void Tick(Player p)
        {
            if (Time.time < _next) return;
            _next = Time.time + 0.2f;
            SEMan sm = p.GetSEMan();
            if (sm == null) return;
            SE_SwampMire se = sm.GetStatusEffect(SeHash) as SE_SwampMire;
            if (!SwampMireConfig.On || _template == null)
            {
                if (se != null) se.m_finished = true;
                return;
            }
            MireGround g = Ground(p);
            float w = ArmorPenalty(p);
            float slow = SlowFor(w, g);
            if (slow <= 0.0005f)
            {
                if (se != null) se.m_finished = true;   // 次の SEMan.Update で外れる
                return;
            }
            if (se == null)
            {
                se = sm.AddStatusEffect(_template, true) as SE_SwampMire;
                if (se == null) return;
            }
            se.m_finished = false;   // 外れる前に足元が戻ったら、そのまま使い続ける
            se.m_slow = slow;
            se.m_weight = w;
            se.m_where = g == MireGround.Water ? "浅瀬" : "泥";
            if (Mathf.Abs(slow - _loggedSlow) > 0.01f)
            {
                _loggedSlow = slow;
                FirstN.Log("swampmire_slow", 5, Tag + $"沈んだ: {se.m_where} 防具の移動 −{w:0.#}% → 速さ −{slow * 100f:0}%");
            }
        }

        /// <summary>状態異常のひな形を ObjectDB に足す（名前で引けるように）。</summary>
        internal static void Register(ObjectDB db)
        {
            if (db == null || db.m_StatusEffects == null) return;
            if (_template == null)
            {
                _template = ScriptableObject.CreateInstance<SE_SwampMire>();
                _template.name = SeName;
                _template.m_name = "泥に沈む";
                _template.m_tooltip = "沼の浅瀬と泥で、移動が遅くなる防具ほど足が沈む。";
                _template.m_ttl = 0f;
            }
            if (_template.m_icon == null)
            {
                GameObject guck = db.GetItemPrefab("Guck");
                ItemDrop d = guck != null ? guck.GetComponent<ItemDrop>() : null;
                Sprite[] icons = d != null ? d.m_itemData.m_shared.m_icons : null;
                if (icons != null && icons.Length > 0) _template.m_icon = icons[0];
                else
                {
                    StatusEffect wet = db.GetStatusEffect("Wet".GetStableHashCode());
                    if (wet != null) _template.m_icon = wet.m_icon;
                }
            }
            if (!db.m_StatusEffects.Contains(_template)) db.m_StatusEffects.Add(_template);
        }
    }

    /// <summary>泥に沈む（沼7）。速さを m_slow の割合だけ削る。泳いでいる間は削らない。</summary>
    public class SE_SwampMire : StatusEffect
    {
        public float m_slow;
        public float m_weight;
        public string m_where = "泥";
        public bool m_finished;

        public override bool IsDone() => m_finished || base.IsDone();

        public override void ModifySpeed(float baseSpeed, ref float speed, Character character, Vector3 dir)
        {
            if (m_finished || m_slow <= 0f) return;
            if (character != null && character.IsSwimming()) return;
            speed -= baseSpeed * m_slow;
            if (speed < 0f) speed = 0f;
        }

        public override string GetIconText() => m_slow > 0f ? "-" + Mathf.RoundToInt(m_slow * 100f) + "%" : "";

        public override string GetTooltipString()
        {
            return $"沼の{m_where}で、移動が遅くなる防具ほど足が沈む。いま 速さ −{Mathf.RoundToInt(m_slow * 100f)}%（防具の移動 −{m_weight:0.#}%）。\n" +
                   $"木道（建物）・鍬で舗装した道・岩・船の上では沈まない。防具の重さが {SwampMireConfig.Light:0} 以下なら沈まず、" +
                   $"{SwampMireConfig.Heavy:0}% 以上で一番深く沈む（浅瀬 −{SwampMireConfig.Water * 100f:0}%・泥 −{SwampMireConfig.Mud * 100f:0}%）。";
        }
    }

    [HarmonyPatch(typeof(ObjectDB), "Awake")]
    public static class ObjectDB_Awake_SwampMire
    {
        private static void Postfix(ObjectDB __instance)
        {
            try { SwampMire.Register(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(SwampMire.Tag + "状態異常を登録できなかった: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Player), "Update")]
    public static class Player_Update_SwampMire
    {
        private static void Postfix(Player __instance)
        {
            if (__instance == null || __instance != Player.m_localPlayer) return;
            try { SwampMire.Tick(__instance); }
            catch (Exception e)
            {
                FirstN.Log("swampmire_tick", 3, SwampMire.Tag + "足元の判定に失敗（遅さを外す）: " + e.Message);
                // 例外のたびに最後の遅さが残り続けないよう、付いている状態異常を外す
                try { __instance.GetSEMan().RemoveStatusEffect(SwampMire.SeHash, true); } catch { }
            }
        }
    }

    /// <summary>ワールドに入った時点で、効いている値を1行出す（検査がログで拾えるように）。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_SwampMire
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix()
        {
            try
            {
                if (SwampMireConfig.Enabled == null) return;
                Plugin.Log.LogInfo(SwampMire.Tag + $"ready on={(SwampMireConfig.On ? 1 : 0)} se={(SwampMire.Template != null ? 1 : 0)}" +
                                   $" light={SwampMireConfig.Light:0.#} heavy={SwampMireConfig.Heavy:0.#}" +
                                   $" water={SwampMireConfig.Water:0.##} mud={SwampMireConfig.Mud:0.##} depth={SwampMireConfig.Depth:0.##}");
            }
            catch (Exception e) { FirstN.Log("swampmire_ready", 1, SwampMire.Tag + "ready の行を出せなかった: " + e.Message); }
        }
    }
}
