using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **技の順番を読めなくする**（[V-092]）。
    ///
    /// 作者の逐語:「両手が空いたトロルは3回ひっかいたら、絶対に次がたたきつけになるみたいな
    /// 決まっているせいで弱いので、そういうのをなくして完全にランダムにしたい。」
    ///
    /// ## 真因（IL と実測で確定）
    ///
    /// `Humanoid::EquipBestWeapon` は候補を3つのリストに仕分けてから `Random.Range` で選ぶ。
    /// **選択そのものは既にランダム**。読めてしまう原因は別にあった。
    ///
    /// | | トロルの実測値 |
    /// |---|---|
    /// | `troll_punch`（引っかき） | 間隔 **4秒** |
    /// | `troll_throw`（投石） | 間隔 10秒 |
    /// | `troll_groundslam`（叩きつけ） | 間隔 **20秒** |
    ///
    /// ⇒ **間隔の比が大きすぎる。** 叩きつけは引っかき5回ぶんの時間に1回しか候補に入らないので、
    ///    「引っかきが続いて、そろそろ叩きつけ」が読めてしまう。
    ///    しかも間隔は**固定値**なので、明けるタイミングが毎回まったく同じ。
    ///
    /// 🔴 `m_aiPrioritized`（候補を見る前に即決するフラグ）は**トロルには付いていなかった**
    ///    （実測。IL を読んだ時点では最有力候補だったが、外れ）。
    ///
    /// ## やること
    ///
    /// 1. **間隔に毎回ゆらぎを入れる**（`Jitter`）。`Attack::Start` が `m_lastAttackTime` を書いた**後**に
    ///    その値をずらすと、次に候補へ戻る時刻がばらつく。⇒ **「そろそろ来る」が読めなくなる。**
    /// 2. **間隔そのものを縮める**（`IntervalScale`）。⇒ 手数が増える（作者の「物量で攻める」）。
    /// 3. **`m_aiPrioritized` を落とす**（`DropPriority`）。付いている生き物では即決経路が消え、
    ///    ランダム抽選に混ざる。
    ///
    /// 🔴 1 は個体ごと（`ItemData.m_lastAttackTime`）なので他の生き物に漏れない。
    ///    2 と 3 は prefab 共有（`SharedData`）なので**起動時に1回だけ**当てる。
    /// </summary>
    internal static class UnpredictableConfig
    {
        public const string Section = "56_Unpredictable";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Targets;
        public static ConfigEntry<float> Jitter;
        public static ConfigEntry<float> IntervalScale;
        public static ConfigEntry<bool> DropPriority;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "🔴 技の順番を読めなくする。間隔にゆらぎを入れ、優先フラグを落とす。");

            Targets = config.Bind(
                Section, "Targets", "Troll,gd_king,Bonemass,Dragon,GoblinKing,SeekerQueen,Fader,Eikthyr",
                "対象の生き物（カンマ区切り）。\n" +
                "🔴 空にすると**全ての生き物**が対象になる。雑魚まで読めなくなるので、まずはボスとトロルだけで試す。");

            Jitter = config.Bind(
                Section, "Jitter", 0.35f,
                new ConfigDescription(
                    "攻撃間隔のゆらぎ幅（0〜0.8）。0.35 なら次に使えるようになる時刻が ±35% ばらつく。\n" +
                    "🔴 これが「3回ひっかいたら次は叩きつけ」を壊す本体。0 で無効。",
                    new AcceptableValueRange<float>(0f, 0.8f)));

            IntervalScale = config.Bind(
                Section, "IntervalScale", 0.8f,
                new ConfigDescription(
                    "攻撃間隔の倍率（0.3〜1.5）。0.7 なら全ての技が 3割早く戻る＝**手数が増える**。\n" +
                    "🔴 既定 0.8 ＝ 全技が2割早く戻る（作者の「物量で攻める」）。1 なら変えない。\n" +
                    "🔴 Everheim 自身が後から足す攻撃（長老の rage など）には効かない\n" +
                    "（ZNetScene.Awake の Postfix の順序が不定で、先に走ることがあるため）。",
                    new AcceptableValueRange<float>(0.3f, 1.5f)));

            DropPriority = config.Bind(
                Section, "DropPriority", true,
                "🔴 `m_aiPrioritized` を落とす。これが立っている技は**候補を見る前に即決**されるので、\n" +
                "順番が完全に読める。落とすとランダム抽選に混ざる。\n" +
                "（実測ではトロルには付いていなかったが、他の生き物には付いている）");

            ServerConfig.Register("unpEnabled", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("unpJitter", () => Jitter.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ServerConfig.Register("unpScale", () => IntervalScale.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ServerConfig.Register("unpTargets", () => Targets.Value);
            ServerConfig.Register("unpDropPrio", () => DropPriority.Value ? "1" : "0");
        }
    }

    internal static class Unpredictable
    {
        /// <summary>対象の生き物の名前。空なら全部が対象。</summary>
        private static HashSet<string> _targets;
        /// <summary>🔴 キャッシュを作ったときの設定値。変わったら作り直す（敵対レビューの指摘）。</summary>
        private static string _targetsRaw;

        /// <summary>
        /// 🔴 **攻撃間隔の「元の値」**。倍率は掛け算ではなく、ここからの絶対値で設定する。
        /// 掛け算だとワールドへ入り直すたびに累積し、config を戻しても元に戻らない。
        /// </summary>
        private static readonly Dictionary<ItemDrop.ItemData.SharedData, float> _base =
            new Dictionary<ItemDrop.ItemData.SharedData, float>();

        private static bool On =>
            UnpredictableConfig.Enabled != null &&
            ServerConfig.GetInt("unpEnabled", UnpredictableConfig.Enabled.Value ? 1 : 0) == 1;

        public static bool IsTarget(string who)
        {
            string raw = ServerConfig.GetString("unpTargets", UnpredictableConfig.Targets.Value);
            if (_targets == null || raw != _targetsRaw)
            {
                _targets = new HashSet<string>();
                foreach (string t in raw.Split(','))
                    if (t.Trim().Length > 0) _targets.Add(t.Trim());
                _targetsRaw = raw;
            }
            // 空＝全部が対象
            return _targets.Count == 0 || _targets.Contains(who);
        }

        /// <summary>起動時に prefab へ当てる（間隔の倍率と優先フラグ）。</summary>
        public static void ApplyToScene(ZNetScene scene)
        {
            if (!On || scene == null || scene.m_prefabs == null) return;

            float scale = ServerConfig.GetFloat("unpScale", UnpredictableConfig.IntervalScale.Value);
            bool drop = ServerConfig.GetInt("unpDropPrio", UnpredictableConfig.DropPriority.Value ? 1 : 0) == 1;
            // 🔴 scale=1 でも**戻す**必要があるので早期 return しない
            //    （前回 0.8 を当てた状態から 1 に戻したいことがある）。
            if (!drop && Mathf.Approximately(scale, 1f) && _base.Count == 0) return;

            int creatures = 0, scaled = 0, dropped = 0;
            // 🔴 SharedData は prefab 間で共有されうる。二度掛けを避けるため、当てたものを覚えておく。
            var seen = new HashSet<ItemDrop.ItemData.SharedData>();

            for (int i = 0; i < scene.m_prefabs.Count; i++)
            {
                GameObject go = scene.m_prefabs[i];
                if (go == null) continue;
                Humanoid hum = go.GetComponent<Humanoid>();
                if (hum == null) continue;
                if (!IsTarget(go.name)) continue;

                creatures++;
                foreach (GameObject item in EachWeapon(hum))
                {
                    ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(item);
                    if (sh == null || !seen.Add(sh)) continue;

                    if (drop && sh.m_aiPrioritized)
                    {
                        sh.m_aiPrioritized = false;
                        dropped++;
                    }
                    // 🔴 **掛け算にすると累積する**（敵対レビューの指摘）。
                    //    ワールドに入り直すたびに `ZNetScene.Awake` が走るので、3回で 0.8^3 = 0.512。
                    //    しかも config を 1 に戻しても**元に戻らない**（元の値がどこにも残らない）。
                    //    ⇒ **最初に見た値を覚えて、そこからの絶対値で設定する。**
                    if (sh.m_aiAttackInterval > 0f || _base.ContainsKey(sh))
                    {
                        float baseline;
                        if (!_base.TryGetValue(sh, out baseline))
                        {
                            baseline = sh.m_aiAttackInterval;
                            _base[sh] = baseline;
                        }
                        float want = baseline * scale;
                        if (!Mathf.Approximately(sh.m_aiAttackInterval, want))
                        {
                            sh.m_aiAttackInterval = want;
                            scaled++;
                        }
                    }
                }
            }

            Plugin.Log.LogInfo(
                $"[Everheim/unp] 技の読みにくさを調整: 対象 {creatures} 種 / " +
                $"間隔を x{ServerConfig.Num(scale)} にしたもの {scaled} 件 / 優先フラグを落としたもの {dropped} 件。");
        }

        /// <summary>`m_defaultItems` と `m_randomWeapon` / `m_randomSets` の全部を舐める。</summary>
        private static IEnumerable<GameObject> EachWeapon(Humanoid hum)
        {
            if (hum.m_defaultItems != null)
                foreach (GameObject g in hum.m_defaultItems)
                    if (g != null) yield return g;

            if (hum.m_randomWeapon != null)
                foreach (GameObject g in hum.m_randomWeapon)
                    if (g != null) yield return g;

            // 🔴 トロルはここ（素手セット / 丸太セット）。`m_defaultItems` は空だった（実測）。
            if (hum.m_randomSets != null)
                foreach (Humanoid.ItemSet set in hum.m_randomSets)
                    if (set != null && set.m_items != null)
                        foreach (GameObject g in set.m_items)
                            if (g != null) yield return g;
        }

        /// <summary>
        /// 🔴 **本体。** 攻撃が始まって `m_lastAttackTime` が書かれた**後**に、その値をずらす。
        /// 次に候補へ戻る時刻がばらつくので、「そろそろ大技が来る」が読めなくなる。
        /// </summary>
        public static void Jitter(ItemDrop.ItemData weapon, Humanoid who)
        {
            if (!On || weapon == null || weapon.m_shared == null) return;
            if (who != null && !IsTarget(who.name.Replace("(Clone)", ""))) return;

            float j = ServerConfig.GetFloat("unpJitter", UnpredictableConfig.Jitter.Value);
            if (j <= 0f) return;

            float iv = weapon.m_shared.m_aiAttackInterval;
            if (iv <= 0f) return;

            // 🔴 未来へずらすと間隔が伸び、過去へずらすと縮む。
            //    `m_lastAttackTime` は個体ごと（ItemData）なので、他の個体に漏れない。
            weapon.m_lastAttackTime += UnityEngine.Random.Range(-j, j) * iv;

            FirstN.Log("unp_jitter", 5,
                $"[Everheim/unp] 「{weapon.m_shared.m_name}」の次の出番を ±{ServerConfig.Num(j * 100f)}% ずらした" +
                $"（基準 {ServerConfig.Num(iv)}s）。");
        }
    }

    [HarmonyPatch(typeof(Attack), "Start")]
    public static class Attack_Start_Unpredictable
    {
        // 🔴 Postfix。`Start` の中で `m_lastAttackTime = Time.time` が書かれた**後**にずらす。
        //    Prefix だと上書きされて効かない。
        private static void Postfix(Attack __instance, Humanoid character, ItemDrop.ItemData weapon, bool __result)
        {
            if (!__result) return;   // 攻撃が始まらなかったときは触らない
            try { Unpredictable.Jitter(weapon, character); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/unp] 落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_Unpredictable
    {
        private static void Postfix(ZNetScene __instance)
        {
            try { Unpredictable.ApplyToScene(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"[Everheim/unp] 適用に失敗した: {e}"); }
        }
    }
}
