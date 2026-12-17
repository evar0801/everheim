using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 🔴 **長老（`gd_king`）に、眠っていた攻撃モーションを起こして足す**（作者の要望・2026-09-12）。
    ///
    /// きっかけ:
    ///   「長老に蹴り上げるモーション、手で捕まえてくるモーション、
    ///     体力半分で mob をめっちゃ呼んでくるだったり」
    ///
    /// ## 実測で分かったこと（`docs/research/_verify` のプローブ・[V-066]）
    ///
    /// <code>
    ///   gd_king の攻撃は 4 種:
    ///     gd_king_rootspawn  anim='spawn'   Projectile  proj=spawn_roots
    ///     gd_king_scream     anim='scream'  None        dmg=0
    ///     gd_king_shoot      anim='shoot'   Projectile  刺35  bursts=25
    ///     gd_king_stomp      anim='stomp'   Area        打60  randAnims=2
    ///
    ///   gd_king_animator のトリガー:
    ///     jump, punch, scream, shoot, stomp0, stomp1, spawn
    ///              ^^^^^ 🔴 どの攻撃も使っていない
    ///
    ///   アニメーション在庫（16本）に含まれるもの:
    ///     Mutant Swiping 2  ← 🔴 どの攻撃も使っていない「薙ぎ払い」
    /// </code>
    ///
    /// ⇒ **`punch` は最初から用意されているのに、バニラが一度も使っていない。**
    ///    新しいアニメーションを作らずに「見た目の新しい攻撃」を1つ増やせる。
    ///
    /// ## なぜ Harmony でフェーズを組まないのか
    ///
    /// 🔴 **バニラに HP 閾値のゲートが既にあった**（`BaseAI::CanUseAttack` の IL）:
    /// <code>
    ///   if (m_shared.m_aiMaxHealthPercentage &lt; 1f &amp;&amp;
    ///       m_character.GetHealthPercentage() &gt; m_shared.m_aiMaxHealthPercentage) return false;
    ///   if (m_shared.m_aiMinHealthPercentage &gt; 0f &amp;&amp;
    ///       m_character.GetHealthPercentage() &lt; m_shared.m_aiMinHealthPercentage) return false;
    /// </code>
    ///   ⇒ 攻撃アイテムに `m_aiMaxHealthPercentage = 0.5` と書くだけで
    ///      「**体力半分を切ってからしか使わない攻撃**」になる。体力の監視を自分で書く必要はない。
    ///      値は **0〜1**（％ではない）。**「制限なし」は 0 ではなく 1**。
    ///
    /// ## 作り方
    ///
    /// バニラの攻撃アイテムを**複製して中身だけ差し替える**。
    /// 🔴 **複製は「無効な親の下」へ入れる。** そうすると Unity が `Awake` を走らせないので、
    ///    測るためだけの幽霊がワールドに残らない。
    /// </summary>
    internal static class BossFightsConfig
    {
        public const string Section = "50_Bosses";

        public static ConfigEntry<bool> Enabled;

        public static ConfigEntry<bool> ElderPunch;
        public static ConfigEntry<float> ElderPunchDamage;
        public static ConfigEntry<float> ElderPunchRange;
        public static ConfigEntry<float> ElderPunchInterval;
        public static ConfigEntry<float> ElderPunchBelowHealth;
        public static ConfigEntry<float> ElderPunchForce;

        public static ConfigEntry<bool> ElderRage;
        public static ConfigEntry<float> ElderRageBelowHealth;
        public static ConfigEntry<string> ElderRageSpawns;
        public static ConfigEntry<int> ElderRageMin;
        public static ConfigEntry<int> ElderRageMax;
        public static ConfigEntry<int> ElderRageCap;
        public static ConfigEntry<float> ElderRageInterval;
        public static ConfigEntry<string> ElderRageAnim;

        public static ConfigEntry<bool> QueenSlashFix;
        public static ConfigEntry<bool> QueenIncludeSlash4;

        public static ConfigEntry<bool> FaderPounce;
        public static ConfigEntry<float> FaderPounceDamage;
        public static ConfigEntry<float> FaderPounceRange;
        public static ConfigEntry<float> FaderPounceInterval;
        public static ConfigEntry<float> FaderPounceForce;

        public static ConfigEntry<float> ElderShootRange;
        public static ConfigEntry<float> ElderShootInterval;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                Section, "Enabled", true,
                "ボスの戦い方に手を入れる。🔴 **新しいアニメーションは作らない**" +
                "（3Dアセットが要るため）。**そのボスが元から持っているモーションだけ**を使う。");

            // ---- 長老の「薙ぎ払い」（眠っていた punch を起こす）----

            ElderPunch = config.Bind(
                Section, "ElderPunch", true,
                "長老に**薙ぎ払い**を足す。\n" +
                "🔴 バニラの長老は `punch` というトリガーと `Mutant Swiping 2` というアニメーションを" +
                "**持っているのに一度も使っていない**（実測）。それを起こすだけなので、新規アセットは要らない。\n" +
                "\n" +
                "🔴 **未検証**: そのアニメーションに当たり判定のイベントが入っているかは、" +
                "**実際に長老に殴らせてみるまで分からない**。入っていなければ「振るが当たらない」になる。");

            ElderPunchDamage = config.Bind(
                Section, "ElderPunchDamage", 90f,
                new ConfigDescription(
                    "薙ぎ払いの打撃ダメージ。参考: 踏みつけ（stomp）が打60、根の射撃（shoot）が刺35。",
                    new AcceptableValueRange<float>(0f, 400f)));

            ElderPunchRange = config.Bind(
                Section, "ElderPunchRange", 5f,
                new ConfigDescription(
                    "薙ぎ払いの届く距離。踏みつけが3、根の射撃が8.24。\n" +
                    "🔴 踏みつけより長くしておくと「**近すぎず遠すぎない間合い**」が生まれ、" +
                    "ただ離れていれば安全という状態が消える。",
                    new AcceptableValueRange<float>(1f, 20f)));

            ElderPunchInterval = config.Bind(
                Section, "ElderPunchInterval", 6f,
                new ConfigDescription(
                    "薙ぎ払いを使う間隔（秒）。短いほど頻繁に出る。",
                    new AcceptableValueRange<float>(1f, 60f)));

            ElderPunchBelowHealth = config.Bind(
                Section, "ElderPunchBelowHealth", 1f,
                new ConfigDescription(
                    "体力がこの割合**以下**のときだけ薙ぎ払いを使う（0〜1）。\n" +
                    "1 = いつでも使う。0.75 = 体力が4分の3を切ってから。\n" +
                    "🔴 これは Harmony ではなく**バニラの `m_aiMaxHealthPercentage`** をそのまま使っている。",
                    new AcceptableValueRange<float>(0.05f, 1f)));

            ElderPunchForce = config.Bind(
                Section, "ElderPunchForce", 2.5f,
                new ConfigDescription(
                    "薙ぎ払いのノックバックの倍率。\n" +
                    "🔴 **作者の言う「蹴り上げる」に一番近いのがここ。** " +
                    "アニメーションは変えられないが、**吹き飛ばす力**は変えられる。",
                    new AcceptableValueRange<float>(0.5f, 10f)));

            // ---- 体力半分からの大量召喚 ----

            ElderRage = config.Bind(
                Section, "ElderRage", true,
                "長老が**体力半分を切ってから mob を大量に呼ぶ**ようにする。\n" +
                "🔴 バニラの `gd_king_rootspawn`（根を生やす攻撃）を複製し、" +
                "呼ぶ相手と数だけ差し替えている。モーションは `spawn` のまま。\n" +
                "\n" +
                "🔴 **EpicBossFights と併用する前提の数字にしてある**（作者の決定・2026-09-12）。\n" +
                "あちらは常時ちょい足しで削り、**半分を切った瞬間にこちらが一気に増える**。\n" +
                "＝「数の戦い」を意識させるのが狙い。併用をやめるなら数を下げてよい。");

            ElderRageBelowHealth = config.Bind(
                Section, "ElderRageBelowHealth", 0.5f,
                new ConfigDescription(
                    "体力がこの割合以下になったら大量召喚を解禁する（0〜1）。既定 0.5 = 半分。",
                    new AcceptableValueRange<float>(0.05f, 1f)));

            ElderRageSpawns = config.Bind(
                Section, "ElderRageSpawns", "Greydwarf,Greydwarf,Greydwarf_Elite,Greydwarf_Shaman",
                "呼ぶ相手の prefab 名（カンマ区切り）。**同じ名前を複数回書くとその分だけ出やすくなる**。\n" +
                "既定はグレイドワーフ2・エリート1・シャーマン1の比率。");

            ElderRageMin = config.Bind(
                Section, "ElderRageMin", 2,
                new ConfigDescription(
                    "1回の召喚で呼ぶ最小数。",
                    new AcceptableValueRange<int>(1, 30)));

            ElderRageMax = config.Bind(
                Section, "ElderRageMax", 4,
                new ConfigDescription(
                    "1回の召喚で呼ぶ最大数。",
                    new AcceptableValueRange<int>(1, 30)));

            ElderRageCap = config.Bind(
                Section, "ElderRageCap", 6,
                new ConfigDescription(
                    "同時に存在してよい召喚数の上限。\n" +
                    "🔴 **ここを外すと画面が埋まって処理が落ちる。** 上限は必ず要る。",
                    new AcceptableValueRange<int>(1, 60)));

            ElderRageInterval = config.Bind(
                Section, "ElderRageInterval", 20f,
                new ConfigDescription(
                    "大量召喚を使う間隔（秒）。",
                    new AcceptableValueRange<float>(2f, 120f)));

            // 2026-11-10 作者「大量召喚するなら、もっとゆっくりとした動きにして。スピードはバニラ参照で。」
            ElderRageAnim = config.Bind(
                Section, "ElderRageAnim", "everheim_spawn_slow",
                "大量召喚で鳴らす動きのトリガー。既定 everheim_spawn_slow は、根の召喚と同じバニラの動き（spawn）を 0.6倍の速さで鳴らす" +
                "（長老の拡張コントローラ gd_king_ext が持つ。動き 2.73 → 約4.5秒・当たり 0.73 → 1.22秒）。" +
                "spawn にするとバニラと同じ速さ（2026-11-10 より前の動き）に戻る。");
            ServerConfig.Register("elderRageAnim", () => ElderRageAnim.Value);

            // ---- 女王（SeekerQueen）の薙ぎ払いの添字ズレを直す ----

            QueenSlashFix = config.Bind(
                Section, "QueenSlashFix", true,
                "🔴 **女王の主力近接（斬130）がバニラで4回に1回スカるのを直す**（[V-074]）。\n" +
                "\n" +
                "バニラの `SeekerQueen_Slap` は `m_attackAnimation = attack_slash` ＋ `randAnims = 4`。\n" +
                "`Attack::Start` の実物は `Random.Range(0, 4)` ＝ **0〜3** を後ろに付けるので、\n" +
                "`attack_slash0` 〜 `attack_slash3` を鳴らそうとする。\n" +
                "ところが Animator が持っているのは **`attack_slash1` 〜 `attack_slash4`**（1始まり）。\n" +
                "⇒ **`attack_slash0` は存在せず、25% の確率で何も再生されず当たり判定も出ない。**\n" +
                "⇒ **`attack_slash4` は一生呼ばれない。**\n" +
                "\n" +
                "直し方: 元の1本を外し、`attack_slash1`〜`4` を名指しで鳴らす攻撃を個別に作る" +
                "（`randAnims = 0` なら添字が付かない）。\n" +
                "🔴 **20体を機械検査して、この添字ズレは女王にしか無かった。**");

            QueenIncludeSlash4 = config.Bind(
                Section, "QueenIncludeSlash4", true,
                "🔴 **バニラでは一度も呼ばれていない4段目（`attack_slash4`）も使えるようにする。**\n" +
                "false にすると1〜3だけになり、「スカりを直すだけ」になる。\n" +
                "\n" +
                "✅ **検証済み**（2026-09-13）: `Attack Slash 4` は `Hit@1.03` を元から持っている。" +
                "当たり判定は出るので true のままでよい（[V-079]）。");


            FaderPounce = config.Bind(
                Section, "FaderPounce", true,
                "🔴 **フェーダーの横っ飛びを攻撃にする**（[V-085追記]）。\n" +
                "Fader_animator は jump_left / jump_right を持っているのに、バニラの攻撃12種のどれも引いていない。\n" +
                "🔴 しかも Jump Left は Hit@1.08、Jump Right は Hit@1.06 を**元から持っている**\n" +
                "  ＝ Iron Gate が当たり判定まで仕込んだうえで使っていない。\n" +
                "🔴 jump_forward は**イベントが無い**（＝当たらない）ので使わない。\n" +
                "本体 Fader と Aspect_Fader の両方に当てる。");

            FaderPounceDamage = config.Bind(
                Section, "FaderPounceDamage", 150f,
                new ConfigDescription(
                    "横っ飛びの刺突ダメージ。爪(200)より低く、回転(140)より少し上に置いてある。",
                    new AcceptableValueRange<float>(0f, 500f)));

            FaderPounceRange = config.Bind(
                Section, "FaderPounceRange", 12f,
                new ConfigDescription(
                    "射程。飛びかかりなので爪(10)より長い。",
                    new AcceptableValueRange<float>(1f, 30f)));

            FaderPounceInterval = config.Bind(
                Section, "FaderPounceInterval", 12f,
                new ConfigDescription(
                    "使う間隔（秒）。2本足すので、短くすると横っ飛びだらけになる。",
                    new AcceptableValueRange<float>(1f, 120f)));

            FaderPounceForce = config.Bind(
                Section, "FaderPounceForce", 3f,
                new ConfigDescription(
                    "吹き飛ばしの倍率。",
                    new AcceptableValueRange<float>(0f, 10f)));

            ServerConfig.Register("faderPounce", () => FaderPounce.Value ? "1" : "0");
            ServerConfig.Register("faderPounceDmg", () => FaderPounceDamage.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ServerConfig.Register("faderPounceRng", () => FaderPounceRange.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ServerConfig.Register("faderPounceInt", () => FaderPounceInterval.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ServerConfig.Register("faderPounceFrc", () => FaderPounceForce.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));

            // ---- 根の射撃の射程（A案・[V-093]）----
            ElderShootRange = config.Bind(
                Section, "ElderShootRange", 20f,
                new ConfigDescription(
                    "🔴 根の射撃（gd_king_shoot）の射程。バニラは **8.24** で、近接の間合いとほぼ同じ。\n" +
                    "遠距離が空白という穴（docs/design/elder_deck.md）を埋める。\n" +
                    "0 にするとバニラのまま。",
                    new AcceptableValueRange<float>(0f, 60f)));

            ElderShootInterval = config.Bind(
                Section, "ElderShootInterval", 0f,
                new ConfigDescription(
                    "根の射撃の間隔（秒）。0 でバニラのまま（6s）。\n" +
                    "🔴 射程を伸ばすと手数も増えるので、伸ばしすぎたらここで戻す。",
                    new AcceptableValueRange<float>(0f, 60f)));

            ServerConfig.Register("elderShootRng", () => ElderShootRange.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ServerConfig.Register("elderShootInt", () => ElderShootInterval.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));

            ServerConfig.Register("queenFix", () => QueenSlashFix.Value ? "1" : "0");
            ServerConfig.Register("queenS4", () => QueenIncludeSlash4.Value ? "1" : "0");

            ServerConfig.Register("bossEnabled", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("elderPunch", () => ElderPunch.Value ? "1" : "0");
            ServerConfig.Register("elderPunchDmg", () => ServerConfig.Num(ElderPunchDamage.Value));
            ServerConfig.Register("elderPunchRng", () => ServerConfig.Num(ElderPunchRange.Value));
            ServerConfig.Register("elderPunchInt", () => ServerConfig.Num(ElderPunchInterval.Value));
            ServerConfig.Register("elderPunchHp", () => ServerConfig.Num(ElderPunchBelowHealth.Value));
            ServerConfig.Register("elderPunchFrc", () => ServerConfig.Num(ElderPunchForce.Value));
            ServerConfig.Register("elderRage", () => ElderRage.Value ? "1" : "0");
            ServerConfig.Register("elderRageHp", () => ServerConfig.Num(ElderRageBelowHealth.Value));
            ServerConfig.Register("elderRageSpawns", () => ElderRageSpawns.Value);
            ServerConfig.Register("elderRageMin", () => ServerConfig.Num(ElderRageMin.Value));
            ServerConfig.Register("elderRageMax", () => ServerConfig.Num(ElderRageMax.Value));
            ServerConfig.Register("elderRageCap", () => ServerConfig.Num(ElderRageCap.Value));
            ServerConfig.Register("elderRageInt", () => ServerConfig.Num(ElderRageInterval.Value));
        }
    }

    internal static class BossFights
    {
        /// <summary>
        /// 🔴 **複製した prefab の置き場。無効にしてあるので、中の `Awake` は走らない。**
        /// これをやらないと、複製した瞬間にシーン上で動き出して幽霊になる。
        /// </summary>
        private static GameObject _shelf;

        public static Transform Shelf()
        {
            if (_shelf == null)
            {
                _shelf = new GameObject("EverheimPrefabShelf");
                _shelf.SetActive(false);               // 🔴 先に無効化してから
                UnityEngine.Object.DontDestroyOnLoad(_shelf);
            }
            return _shelf.transform;
        }

        /// <summary>バニラの prefab を、`Awake` を走らせずに複製する。</summary>
        public static GameObject Clone(GameObject src, string newName)
        {
            GameObject clone = UnityEngine.Object.Instantiate(src, Shelf());
            clone.name = newName;
            return clone;
        }

        /// <summary>`Humanoid.m_defaultItems` の中から名前で1件引く。</summary>
        public static GameObject FindItem(Humanoid hum, string name)
        {
            if (hum == null || hum.m_defaultItems == null)
                return null;
            for (int i = 0; i < hum.m_defaultItems.Length; i++)
            {
                GameObject g = hum.m_defaultItems[i];
                if (g != null && string.Equals(g.name, name, StringComparison.OrdinalIgnoreCase))
                    return g;
            }
            return null;
        }

        /// <summary>
        /// 持ち物の実体 `it` が、prefab `prefab` から作られたものか。
        /// 🔴 `m_dropPrefab` だけでは見分けられない。`ItemDrop.Awake` は `ObjectDB.GetItemPrefab(名前)` で
        ///    `m_dropPrefab` を入れるが、これはハッシュ表（`m_itemByHash`）を引く。`RegisterInObjectDB` は
        ///    `m_items` に足すだけなので、その後に誰かが `ObjectDB.UpdateRegisters` を呼ばない限り、
        ///    Everheim で足した攻撃の実体は `m_dropPrefab` が空になる（[V-252] の不具合 1）。
        /// 🔴 空でなくても当てにならない。大骨の持ち物の実体は、落とす元が身代わりの `EL_DummyPrefab` になっている。
        ///    落とす元の名前だけで比べていた頃は、大骨の `.motion` の技と投擲が全部外れ、
        ///    連携の手が「装備できない」で全部飛んでいた（[V-301追記] 2026-10-22 の戦わせる検査。そのときは `Combo.Matches` で手当てした・クエスト Q-20）。
        ///    仕組み（EpicLoot 0.14.13 の逆コンパイル・2026-10-29）: `Humanoid.SetupVisEquipment` の Prefix が、装備中の品の落とす元が空なら
        ///    `HealDropPrefab` で直そうとし（`m_itemByData` → `m_items` から同じ表示名の鍵の品）、直せなければ `EL_DummyPrefab` を入れる
        ///    （`Humanoid_Patch.cs:10-27,44-49`・`ItemDataExtensions.cs:334-372`）。表示名の鍵で直すので、同じ鍵の別の品へ直されることもある。
        ///    落とす元が空、または名前が違うときは、品の名前（`m_shared.m_name`）と動きの名前（`m_attackAnimation`）で見分ける。
        /// </summary>
        public static bool SameItem(GameObject prefab, ItemDrop.ItemData it)
        {
            if (prefab == null || it == null) return false;
            if (it.m_dropPrefab != null && (it.m_dropPrefab == prefab || it.m_dropPrefab.name == prefab.name))
                return true;

            ItemDrop.ItemData.SharedData a = SharedOf(prefab), b = it.m_shared;
            if (a == null || b == null || a.m_attack == null || b.m_attack == null) return false;
            return a.m_name == b.m_name && a.m_attack.m_attackAnimation == b.m_attack.m_attackAnimation;
        }

        /// <summary>EpicLoot が落とす元の空いた装備中の品に入れる身代わりの prefab 名（`SameItem` の説明）。</summary>
        public const string DummyDropPrefab = "EL_DummyPrefab";

        /// <summary>持ち物の実体が `m_defaultItems` のどの prefab から作られたかを、prefab 名で返す（分からなければ ""）。
        /// 🔴 落とす元が身代わりなら、その名前は返さずに攻撃一式から探す。前は "EL_DummyPrefab" を返していて、
        ///    身代わりが入った技では長老の掴みの当たりの追従（`GrabAim.BeforeMelee` の技名の照合）が黙って外れる作りだった（2026-10-29 の敵対性評価）。</summary>
        public static string ItemNameOf(Humanoid hum, ItemDrop.ItemData it)
        {
            if (it == null) return "";
            if (it.m_dropPrefab != null && it.m_dropPrefab.name != DummyDropPrefab) return it.m_dropPrefab.name;
            if (hum == null || hum.m_defaultItems == null) return "";
            for (int i = 0; i < hum.m_defaultItems.Length; i++)
                if (SameItem(hum.m_defaultItems[i], it)) return hum.m_defaultItems[i].name;
            return "";
        }

        /// <summary>
        /// `m_defaultItems` へ足す。同じ名前の物があれば置き換える（何回当てても1つ）。
        /// 2026-11-14 の差し替えの試験で、トロルの技が入り直しのたびに1つ増えた（ZNetScene.Awake はワールドに入るたびに走り、
        /// プレハブの m_defaultItems は前の回の物を持ったまま）。
        /// </summary>
        public static void Append(Humanoid hum, GameObject item)
        {
            var list = new List<GameObject>(hum.m_defaultItems ?? new GameObject[0]);
            int at = item == null ? -1 : list.FindIndex(g => g != null && g.name == item.name);
            if (at >= 0) list[at] = item; else list.Add(item);
            hum.m_defaultItems = list.ToArray();
        }

        /// <summary>`m_defaultItems` から名前で1件外す。外せたら true。</summary>
        public static bool Remove(Humanoid hum, string name)
        {
            if (hum == null || hum.m_defaultItems == null)
                return false;

            var list = new List<GameObject>();
            bool removed = false;
            for (int i = 0; i < hum.m_defaultItems.Length; i++)
            {
                GameObject g = hum.m_defaultItems[i];
                if (g != null && string.Equals(g.name, name, StringComparison.OrdinalIgnoreCase))
                {
                    removed = true;
                    continue;
                }
                list.Add(g);
            }
            if (removed)
                hum.m_defaultItems = list.ToArray();
            return removed;
        }

        /// <summary>攻撃アイテムの `Attack` を取り出す。無ければ null。</summary>
        public static Attack AttackOf(GameObject item)
        {
            if (item == null)
                return null;
            ItemDrop drop = item.GetComponent<ItemDrop>();
            if (drop == null || drop.m_itemData == null || drop.m_itemData.m_shared == null)
                return null;
            return drop.m_itemData.m_shared.m_attack;
        }

        /// <summary>攻撃アイテムの `SharedData` を取り出す。無ければ null。</summary>
        public static ItemDrop.ItemData.SharedData SharedOf(GameObject item)
        {
            if (item == null)
                return null;
            ItemDrop drop = item.GetComponent<ItemDrop>();
            return drop != null && drop.m_itemData != null ? drop.m_itemData.m_shared : null;
        }

        /// <summary>複製したアイテムを ObjectDB にも登録する（在れば。無くても攻撃自体は動く）。</summary>
        public static void RegisterInObjectDB(GameObject item)
        {
            ObjectDB db = ObjectDB.instance;
            if (db == null || db.m_items == null || item == null)
                return;
            // 🔴 同じ名前が既にあれば足さない。UpdateRegisters は m_itemByHash.Add（同名で例外）なので、
            //    同名が2つ並ぶと次に誰かが呼んだときに ObjectDB の登録が途中で止まる（2026-10-30）
            for (int i = 0; i < db.m_items.Count; i++)
            {
                GameObject g = db.m_items[i];
                if (g == item || (g != null && g.name == item.name))
                    return;
            }
            db.m_items.Add(item);
        }
    }

    /// <summary>
    /// 起動時に、長老の攻撃を組み立てて `m_defaultItems` へ足す。
    /// 🔴 `ZNetScene.Awake` は prefab が全部揃った後なので、ここで作るのが確実。
    /// </summary>
    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_BossFights
    {
        private static bool _done;

        private static void Postfix(ZNetScene __instance)
        {
            if (BossFightsConfig.Enabled == null || !BossFightsConfig.Enabled.Value)
                return;
            if (__instance == null || _done)
                return;

            try
            {
                GameObject elder = __instance.GetPrefab("gd_king");
                if (elder == null)
                {
                    Plugin.Log.LogWarning("[Everheim] 50_Bosses: gd_king が見つからない。");
                    return;
                }

                Humanoid hum = elder.GetComponent<Humanoid>();
                if (hum == null)
                {
                    Plugin.Log.LogWarning("[Everheim] 50_Bosses: gd_king に Humanoid が無い。");
                    return;
                }

                // 既に足してあるなら二度やらない（`Awake` が複数回走る場面がある）。
                if (BossFights.FindItem(hum, "Everheim_gd_king_punch") != null ||
                    BossFights.FindItem(hum, "Everheim_gd_king_rage") != null)
                {
                    _done = true;
                    return;
                }

                if (ServerConfig.GetInt("elderPunch", BossFightsConfig.ElderPunch.Value ? 1 : 0) == 1)
                    BuildPunch(hum);

                if (ServerConfig.GetInt("elderRage", BossFightsConfig.ElderRage.Value ? 1 : 0) == 1)
                    BuildRage(__instance, hum);

                if (ServerConfig.GetInt("queenFix", BossFightsConfig.QueenSlashFix.Value ? 1 : 0) == 1)
                    FixQueenSlash(__instance);

                if (ServerConfig.GetInt("faderPounce", BossFightsConfig.FaderPounce.Value ? 1 : 0) == 1)
                    BuildFaderPounce(__instance);

                TuneElderShoot(hum);

                _done = true;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"[Everheim] 50_Bosses の適用に失敗した: {e}");
            }
        }

        /// <summary>眠っている `punch` を起こして、薙ぎ払いを1つ作る。</summary>
        private static void BuildPunch(Humanoid hum)
        {
            // 踏みつけ（Area・打撃）を土台にする。近接で、飛翔体を持たないため。
            GameObject src = BossFights.FindItem(hum, "gd_king_stomp");
            if (src == null)
            {
                Plugin.Log.LogWarning("[Everheim] 50_Bosses: gd_king_stomp が見つからないので薙ぎ払いを作れない。");
                return;
            }

            GameObject punch = BossFights.Clone(src, "Everheim_gd_king_punch");
            ItemDrop drop = punch.GetComponent<ItemDrop>();
            if (drop == null || drop.m_itemData == null || drop.m_itemData.m_shared == null)
            {
                Plugin.Log.LogWarning("[Everheim] 50_Bosses: 複製に ItemDrop が無い。");
                return;
            }

            ItemDrop.ItemData.SharedData sh = drop.m_itemData.m_shared;
            Attack atk = sh.m_attack;
            if (atk == null)
            {
                Plugin.Log.LogWarning("[Everheim] 50_Bosses: 複製に Attack が無い。");
                return;
            }

            float dmg = ServerConfig.GetFloat("elderPunchDmg", BossFightsConfig.ElderPunchDamage.Value);
            float range = ServerConfig.GetFloat("elderPunchRng", BossFightsConfig.ElderPunchRange.Value);
            float interval = ServerConfig.GetFloat("elderPunchInt", BossFightsConfig.ElderPunchInterval.Value);
            float hpGate = ServerConfig.GetFloat("elderPunchHp", BossFightsConfig.ElderPunchBelowHealth.Value);
            float force = ServerConfig.GetFloat("elderPunchFrc", BossFightsConfig.ElderPunchForce.Value);

            sh.m_name = "$everheim_gd_king_punch";

            // 🔴 ここが本体。眠っていたトリガーを指す。
            atk.m_attackAnimation = "punch";
            // 🔴 踏みつけは randAnims=2 で `stomp0`/`stomp1` に展開される。
            //    `punch` はそのままの名前で呼ぶので 0 に戻す。
            atk.m_attackRandomAnimations = 0;
            atk.m_attackChainLevels = 0;

            // 薙ぎ払いなので横薙ぎ。踏みつけの Area（足元だけ）とは当たり方を変える。
            atk.m_attackType = Attack.AttackType.Horizontal;
            atk.m_attackRange = range;
            atk.m_attackAngle = 100f;     // 横に広い
            atk.m_attackHeight = 1.6f;    // 足元ではなく胴の高さ
            atk.m_attackRayWidth = 1.5f;
            atk.m_forceMultiplier = force;
            atk.m_hitTerrain = false;
            atk.m_attackProjectile = null;

            // ダメージは打撃1本にする（踏みつけの内訳を引き継ぐと二重になる）。
            var d = new HitData.DamageTypes();
            d.m_blunt = dmg;
            sh.m_damages = d;

            // AI 側の使い方。
            sh.m_aiAttackInterval = interval;
            sh.m_aiAttackRange = range;
            sh.m_aiAttackRangeMin = 0f;
            sh.m_aiAttackMaxAngle = 40f;
            sh.m_aiPrioritized = false;
            // 🔴 「制限なし」は 0 ではなく 1（`CanUseAttack` の IL より）。
            sh.m_aiMaxHealthPercentage = Mathf.Clamp(hpGate, 0.05f, 1f);
            sh.m_aiMinHealthPercentage = 0f;

            BossFights.RegisterInObjectDB(punch);
            BossFights.Append(hum, punch);

            Plugin.Log.LogInfo(
                $"[Everheim] 長老に薙ぎ払い（anim='punch'）を足した: 打{ServerConfig.Num(dmg)} " +
                $"射程{ServerConfig.Num(range)} 間隔{ServerConfig.Num(interval)}s " +
                $"吹き飛ばしx{ServerConfig.Num(force)} " +
                $"体力{ServerConfig.Num(hpGate * 100f)}%以下で解禁。");
        }


        /// <summary>
        /// 🔴 **根の射撃の射程を伸ばす**（A案・[V-093]）。
        ///
        /// バニラは `m_attackRange = 8.24` で、近接の間合い（5〜7）とほとんど変わらない。
        /// ⇒ **距離を取れば一方的に回復・射撃ができる**（`docs/design/elder_deck.md` の穴A）。
        ///
        /// 作者の判断:「遠距離ががら空きなのは想定内。チーム戦では遠距離のやつらが火力を出す想定。
        /// 正味、根の射撃の仕方に工夫を加えることで、多少はカバーできると考える。」
        /// ⇒ 遠距離**専用の技**は足さず、**既にある射撃の射程だけ**を伸ばす。
        ///
        /// 🔴 `m_attackRange`（当たり判定・AI が撃ち始める距離）と
        ///    `m_aiAttackRange`（AI が「届く」と判断する距離）の**両方**を揃える。
        ///    片方だけだと「撃つが当たらない」か「近寄らないと撃たない」になる。
        /// </summary>
        private static void TuneElderShoot(Humanoid hum)
        {
            float range = ServerConfig.GetFloat("elderShootRng", BossFightsConfig.ElderShootRange.Value);
            float interval = ServerConfig.GetFloat("elderShootInt", BossFightsConfig.ElderShootInterval.Value);
            if (range <= 0f && interval <= 0f) return;

            GameObject shoot = BossFights.FindItem(hum, "gd_king_shoot");
            Attack atk = shoot != null ? BossFights.AttackOf(shoot) : null;
            ItemDrop.ItemData.SharedData sh = shoot != null ? BossFights.SharedOf(shoot) : null;
            if (atk == null || sh == null)
            {
                Plugin.Log.LogWarning("[Everheim] 50_Bosses: gd_king_shoot が無いので射程を触れない。");
                return;
            }

            float before = atk.m_attackRange;
            if (range > 0f)
            {
                atk.m_attackRange = range;
                sh.m_aiAttackRange = range;
            }
            if (interval > 0f) sh.m_aiAttackInterval = interval;

            Plugin.Log.LogInfo(
                $"[Everheim] 長老の根の射撃を調整: 射程 {ServerConfig.Num(before)} → " +
                $"{ServerConfig.Num(atk.m_attackRange)}" +
                (interval > 0f ? $" / 間隔 {ServerConfig.Num(sh.m_aiAttackInterval)}s" : "") + "。");
        }

        /// <summary>
        /// 🔴 **フェーダーの横っ飛びを攻撃にする**（[V-085追記]）。
        ///
        /// `Fader_animator` は `jump_left` `jump_right` `jump_forward` を持っているのに、
        /// バニラの攻撃12種のどれ一つとして引いていない。
        ///
        /// 🔴 しかも当たり判定が**元から入っている**（2026-09-13 実測）:
        /// <code>
        ///   ev Jump Left : Hit@1.08
        ///   ev Jump Right: Hit@1.06
        ///   ev無し(当たらない): Jump Forward, Treading Water, Swimming, Walk, ...
        /// </code>
        /// ⇒ Iron Gate が**当たり判定まで仕込んだうえで使っていない**。攻撃として登録するだけで動く。
        /// ⇒ `jump_forward` はイベントが無いので**使わない**（振っても当たらない）。
        ///
        /// 🔴 クリップを1本も作っていない。ここで足すのは `Attack` の数値だけで、
        ///    発火の時刻を決めているのはバニラのクリップ側のイベント。
        /// </summary>
        private static void BuildFaderPounce(ZNetScene scene)
        {
            float dmg = ServerConfig.GetFloat("faderPounceDmg", BossFightsConfig.FaderPounceDamage.Value);
            float range = ServerConfig.GetFloat("faderPounceRng", BossFightsConfig.FaderPounceRange.Value);
            float interval = ServerConfig.GetFloat("faderPounceInt", BossFightsConfig.FaderPounceInterval.Value);
            float force = ServerConfig.GetFloat("faderPounceFrc", BossFightsConfig.FaderPounceForce.Value);

            // 🔴 本体と Aspect_ 版の両方に同じトリガーがある（実測）。女王と同じ扱いにする。
            string[] targets = { "Fader", "Aspect_Fader" };
            string[] anims = { "jump_left", "jump_right" };

            for (int t = 0; t < targets.Length; t++)
            {
                GameObject boss = scene.GetPrefab(targets[t]);
                if (boss == null)
                    continue;

                Humanoid hum = boss.GetComponent<Humanoid>();
                if (hum == null)
                    continue;

                // 既に足してあるなら二度やらない。
                if (BossFights.FindItem(hum, "Everheim_" + targets[t] + "_Pounce_jump_left") != null)
                    continue;

                // 土台は爪（Horizontal・近接・飛翔体なし）。名前ではなく**アニメーション名**で探す
                // （Aspect_ 版はアイテム名が違うため）。
                GameObject src = null;
                for (int i = 0; i < hum.m_defaultItems.Length; i++)
                {
                    Attack a = BossFights.AttackOf(hum.m_defaultItems[i]);
                    if (a != null && a.m_attackAnimation == "attack_ClawL")
                    {
                        src = hum.m_defaultItems[i];
                        break;
                    }
                }

                if (src == null)
                {
                    Plugin.Log.LogWarning(
                        "[Everheim] 50_Bosses: " + targets[t] + " に anim='attack_ClawL' の攻撃が無いので横っ飛びを作れない。");
                    continue;
                }

                for (int n = 0; n < anims.Length; n++)
                {
                    GameObject clone = BossFights.Clone(src, "Everheim_" + targets[t] + "_Pounce_" + anims[n]);
                    Attack atk = BossFights.AttackOf(clone);
                    ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(clone);
                    if (atk == null || sh == null)
                        continue;

                    // 🔴 ここが本体。眠っていたトリガーを名指しで鳴らす。
                    atk.m_attackAnimation = anims[n];
                    // 🔴 どちらも 0 にしないと `jump_left0` という添字付きを鳴らしにいく。
                    atk.m_attackRandomAnimations = 0;
                    atk.m_attackChainLevels = 0;

                    atk.m_attackType = Attack.AttackType.Horizontal;
                    atk.m_attackRange = range;
                    atk.m_attackAngle = 60f;      // 飛びかかりなので爪(65)より少し狭い
                    atk.m_attackHeight = 2f;
                    atk.m_attackRayWidth = 1.5f;
                    atk.m_forceMultiplier = force;
                    atk.m_hitTerrain = false;
                    atk.m_attackProjectile = null;

                    // ダメージは刺突1本にする（爪の内訳を引き継ぐと二重になる）。
                    var d = new HitData.DamageTypes();
                    d.m_pierce = dmg;
                    sh.m_damages = d;

                    sh.m_name = "$everheim_fader_pounce";

                    sh.m_aiAttackInterval = interval;
                    sh.m_aiAttackRange = range;
                    sh.m_aiAttackRangeMin = 0f;
                    sh.m_aiAttackMaxAngle = 40f;
                    sh.m_aiPrioritized = false;
                    // 🔴 「制限なし」は 0 ではなく 1（`CanUseAttack` の IL より）。
                    sh.m_aiMaxHealthPercentage = 1f;
                    sh.m_aiMinHealthPercentage = 0f;

                    BossFights.RegisterInObjectDB(clone);
                    BossFights.Append(hum, clone);
                }

                Plugin.Log.LogInfo(
                    "[Everheim] " + targets[t] + " に横っ飛び（jump_left / jump_right）を足した: " +
                    "刺" + ServerConfig.Num(dmg) + " 射程" + ServerConfig.Num(range) +
                    " 間隔" + ServerConfig.Num(interval) + "s 吹き飛ばしx" + ServerConfig.Num(force) +
                    "。当たり判定はバニラのクリップが元から持っている（Hit@1.08 / Hit@1.06）。");
            }
        }

        /// <summary>
        /// 🔴 **女王の薙ぎ払いの添字ズレを直す**（[V-074]）。
        ///
        /// バニラ:
        /// <code>
        ///   SeekerQueen_Slap  m_attackAnimation="attack_slash"  m_attackRandomAnimations=4  斬130
        ///   Animator のトリガー: attack_slash1, attack_slash2, attack_slash3, attack_slash4
        /// </code>
        ///
        /// `Attack::Start` の実物:
        /// <code>
        ///   else if (m_attackRandomAnimations &gt;= 2) {
        ///       int r = Random.Range(0, m_attackRandomAnimations);   // ← 0 始まり
        ///       m_zanim.SetTrigger(m_attackAnimation + r.ToString());
        ///   }
        /// </code>
        ///
        /// ⇒ `attack_slash0` 〜 `attack_slash3` を鳴らす。**`attack_slash0` は存在しない。**
        ///    25% の確率でアニメーションが再生されず、**当たり判定も出ない**
        ///    （ダメージは `CharacterAnimEvent` 発火のため）。そして `attack_slash4` は一生呼ばれない。
        ///
        /// 直し方: 元の1本を外し、`attack_slash1`〜`4` を**名指しで**鳴らす攻撃を個別に作る。
        /// `m_attackRandomAnimations = 0` なら添字が付かず、そのまま鳴る（上の IL の `else` 枝）。
        /// AI は `m_defaultItems` の中から選ぶので、**4種が均等に出て、スカりも消える**。
        ///
        /// 🔴 `Aspect_SeekerQueen` にも同じズレがあるので、両方に当てる。
        /// </summary>
        private static void FixQueenSlash(ZNetScene scene)
        {
            bool useSlash4 =
                ServerConfig.GetInt("queenS4", BossFightsConfig.QueenIncludeSlash4.Value ? 1 : 0) == 1;
            int last = useSlash4 ? 4 : 3;

            // 🔴 本体と Aspect_ 版の両方に同じズレがある（実測）。
            string[] targets = { "SeekerQueen", "Aspect_SeekerQueen" };

            for (int t = 0; t < targets.Length; t++)
            {
                GameObject queen = scene.GetPrefab(targets[t]);
                if (queen == null)
                    continue;

                Humanoid hum = queen.GetComponent<Humanoid>();
                if (hum == null)
                    continue;

                // 既に直してあるなら二度やらない。
                if (BossFights.FindItem(hum, "Everheim_" + targets[t] + "_Slash1") != null)
                    continue;

                // 元の薙ぎ払いを探す。名前ではなく**アニメーション名**で探す
                // （Aspect_ 版はアイテム名が `aspect_SeekerQueen_Slap` と違うため）。
                GameObject src = null;
                for (int i = 0; i < hum.m_defaultItems.Length; i++)
                {
                    Attack a = BossFights.AttackOf(hum.m_defaultItems[i]);
                    if (a != null && a.m_attackAnimation == "attack_slash")
                    {
                        src = hum.m_defaultItems[i];
                        break;
                    }
                }

                if (src == null)
                {
                    Plugin.Log.LogWarning(
                        $"[Everheim] 50_Bosses: {targets[t]} に anim='attack_slash' の攻撃が見つからない。" +
                        "バニラ側が直した可能性があるので、直さずそのままにする。");
                    continue;
                }

                string srcName = src.name;

                for (int n = 1; n <= last; n++)
                {
                    GameObject clone = BossFights.Clone(src, $"Everheim_{targets[t]}_Slash{n}");
                    Attack atk = BossFights.AttackOf(clone);
                    ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(clone);
                    if (atk == null || sh == null)
                        continue;

                    // 🔴 ここが全部。名指しで鳴らし、添字を付けさせない。
                    atk.m_attackAnimation = "attack_slash" + n;
                    atk.m_attackRandomAnimations = 0;
                    atk.m_attackChainLevels = 0;

                    sh.m_name = $"$everheim_queen_slash{n}";

                    BossFights.RegisterInObjectDB(clone);
                    BossFights.Append(hum, clone);
                }

                // 元の壊れた1本を外す。**外さないと 25% のスカりが残る。**
                bool removed = BossFights.Remove(hum, srcName);

                Plugin.Log.LogInfo(
                    $"[Everheim] {targets[t]} の薙ぎ払いを直した: " +
                    $"{srcName}（randAnims=4 で attack_slash0 を鳴らしていた）を外し、" +
                    $"attack_slash1〜{last} を個別に {last} 本作った" +
                    (removed ? "" : " 🔴 元の1本を外せなかった") + "。");
            }
        }

        /// <summary>`gd_king_rootspawn` を複製して、体力半分からの大量召喚を作る。</summary>
        private static void BuildRage(ZNetScene scene, Humanoid hum)
        {
            GameObject src = BossFights.FindItem(hum, "gd_king_rootspawn");
            if (src == null)
            {
                Plugin.Log.LogWarning("[Everheim] 50_Bosses: gd_king_rootspawn が見つからないので召喚を作れない。");
                return;
            }

            GameObject rage = BossFights.Clone(src, "Everheim_gd_king_rage");
            ItemDrop drop = rage.GetComponent<ItemDrop>();
            if (drop == null || drop.m_itemData == null || drop.m_itemData.m_shared == null)
                return;

            ItemDrop.ItemData.SharedData sh = drop.m_itemData.m_shared;
            Attack atk = sh.m_attack;
            if (atk == null || atk.m_attackProjectile == null)
            {
                Plugin.Log.LogWarning("[Everheim] 50_Bosses: 根の召喚に飛翔体が無い。");
                return;
            }

            // 飛翔体（spawn_roots）も複製しないと、**バニラの根の攻撃まで巻き添えで変わる**。
            GameObject proj = BossFights.Clone(atk.m_attackProjectile, "Everheim_gd_king_rage_proj");
            SpawnAbility ability = proj.GetComponent<SpawnAbility>();
            if (ability == null)
            {
                Plugin.Log.LogWarning("[Everheim] 50_Bosses: 飛翔体に SpawnAbility が無い。");
                return;
            }

            string spawnsRaw = ServerConfig.GetString("elderRageSpawns", BossFightsConfig.ElderRageSpawns.Value);
            var spawns = new List<GameObject>();
            string[] names = spawnsRaw.Split(',');
            for (int i = 0; i < names.Length; i++)
            {
                string n = names[i].Trim();
                if (n.Length == 0)
                    continue;
                GameObject p = scene.GetPrefab(n);
                if (p == null)
                {
                    Plugin.Log.LogWarning($"[Everheim] 50_Bosses: 召喚する '{n}' が見つからない。");
                    continue;
                }
                spawns.Add(p);
            }

            if (spawns.Count == 0)
            {
                Plugin.Log.LogWarning("[Everheim] 50_Bosses: 召喚する相手が1件も見つからないので中止する。");
                return;
            }

            int min = ServerConfig.GetInt("elderRageMin", BossFightsConfig.ElderRageMin.Value);
            int max = ServerConfig.GetInt("elderRageMax", BossFightsConfig.ElderRageMax.Value);
            int cap = ServerConfig.GetInt("elderRageCap", BossFightsConfig.ElderRageCap.Value);
            float hpGate = ServerConfig.GetFloat("elderRageHp", BossFightsConfig.ElderRageBelowHealth.Value);
            float interval = ServerConfig.GetFloat("elderRageInt", BossFightsConfig.ElderRageInterval.Value);

            ability.m_spawnPrefab = spawns.ToArray();
            ability.m_minToSpawn = Mathf.Max(1, min);
            ability.m_maxToSpawn = Mathf.Max(ability.m_minToSpawn, max);
            ability.m_maxSpawned = Mathf.Max(ability.m_maxToSpawn, cap);
            ability.m_alertSpawnedCreature = true;

            atk.m_attackProjectile = proj;
            // 🔴 根の召喚（spawn）と同じ動きを、遅く鳴らすステートへ向ける（2026-11-10）。根の召喚（03）は spawn のまま変えない
            string rageAnim = ServerConfig.GetString("elderRageAnim", BossFightsConfig.ElderRageAnim.Value);
            atk.m_attackAnimation = string.IsNullOrEmpty(rageAnim) ? "spawn" : rageAnim.Trim();
            sh.m_name = "$everheim_gd_king_rage";

            sh.m_aiAttackInterval = interval;
            // 🔴 ここで「体力半分から」が効く。Harmony は要らない。
            sh.m_aiMaxHealthPercentage = Mathf.Clamp(hpGate, 0.05f, 1f);
            sh.m_aiMinHealthPercentage = 0f;
            sh.m_aiPrioritized = true;   // 解禁されたら優先して使う

            BossFights.RegisterInObjectDB(rage);
            BossFights.Append(hum, rage);

            Plugin.Log.LogInfo(
                $"[Everheim] 長老に大量召喚を足した（動き '{atk.m_attackAnimation}'）: {spawns.Count}種を {min}〜{max}体 " +
                $"（同時上限{cap}）間隔{ServerConfig.Num(interval)}s " +
                $"体力{ServerConfig.Num(hpGate * 100f)}%以下で解禁。");
        }
    }
}
