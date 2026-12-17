using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 火のシャーマン（Therzie Wizardry の GreydwarfMage_TW）の技を足して、出し方を変える（2026-11-19）。
    ///
    /// 作者の言葉:「火のドワーフシャーマンみたいなmodモブいたじゃん？あいつの攻撃パターンをランダムにしてほしいのと、技を一つ追加したい。」
    ///   「バニラのドワーフシャーマンが使う毒のブレスを色を炎に変えて、継続時間5秒くらいかつ、射程の長さを2倍くらいにして、炎のブレスにしよう。
    ///    他の技と違い、技の間隔は20秒に一回のクールタイムを別である。」
    ///   「炎のまっすぐ飛ぶファイアーボール…mobからすいへいじゃなくてプレイヤーの高さと移動速度から予測して弾を売って欲しい。欲を言うと、地形とかも考慮出来たらめっちゃいい。
    ///    …基本は前の水平じゃないプレイヤーの位置に向けて打つだけの起動だけど、30%ぐらいの確率でさっき言った予測する弾をうって欲しい。」
    ///   「…近づくと必ず発生がめちゃ速い全方位技を撃つじゃん。その全方位技のあと、確実に2種類のどちらかを後隙キャンセルでうってほしい。
    ///    先ほど言った炎のブレスかファイアーボールのどちらか。もちろん、ファイアーボールは30%で予測する軌道になる。」
    ///
    /// ① ランダム: 優先の印（m_aiPrioritized・候補を見る前に即決する）を全周の技以外から落とし、使った後の間隔にゆらぎを入れる。
    ///    全周の技は「近づくと必ず出る」を作者が前提にしているので、優先の印を残す（KeepNovaPriority）。
    /// ② 炎のブレス: バニラのシャーマンの毒の吐き（攻撃の札と弾）を写し、色を炎へ、毒を火へ、弾の飛ぶ距離を BreathRange 倍、
    ///    吐き始めからアニメを遅く流して攻撃の状態を BreathSeconds 秒保ち、その間に弾を出し続ける。間隔は BreathInterval 秒（技ごとの間隔なので他の技と別に数える）。
    /// ③ 火の玉: 体の向きの水平ではなく、相手の胴の高さ（3次元）へ撃つ。PredictChance の割合で、相手の速さ・高さ・足元の地面から
    ///    弾が届く時の位置を予測して撃つ（地面を歩いている相手は、その先の地面の高さに合わせる。跳んでいる相手は落ちる分も数える）。
    /// ④ 全周の技の後: 当たりの合図から FollowDelay 秒後にアニメを RecoverSpeed 倍で流して攻撃の状態を抜け、抜けたコマで
    ///    ブレス（間隔が明けていれば）か火の玉のどちらかを必ず始める。火の玉は③と同じく PredictChance で予測する。
    ///
    /// 走るのは敵の持ち主の機械（攻撃も AI も持ち主でだけ回る）。割合などの値はサーバーの cfg に揃える（ServerConfig）。
    /// 弾の形（色・距離・連射の数）は起動時（ZNetScene.Awake）に作るので、その端末の cfg の値で作られる（既定のままなら全員同じ）。
    /// </summary>
    internal static class FireShamanConfig
    {
        public const string Section = "273_FireShaman";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Creature;
        public static ConfigEntry<string> Source;
        public static ConfigEntry<bool> Randomize;
        public static ConfigEntry<bool> KeepNovaPriority;
        public static ConfigEntry<float> Jitter;
        public static ConfigEntry<bool> Breath;
        public static ConfigEntry<float> BreathSeconds;
        public static ConfigEntry<float> BreathRange;
        public static ConfigEntry<float> BreathInterval;
        public static ConfigEntry<float> BreathDamage, BreathAiRange, BreathFxScale, BreathPulse, BreathFire;
        public static ConfigEntry<bool> AimFireball;
        public static ConfigEntry<float> PredictChance;
        public static ConfigEntry<float> PredictMaxSeconds;
        public static ConfigEntry<bool> FollowUp;
        public static ConfigEntry<float> FollowDelay;
        public static ConfigEntry<float> RecoverSpeed;
        public static ConfigEntry<float> FollowBreathChance;
        public static ConfigEntry<float> KeepDistance, FireballInterval, NovaInterval, NovaRange, NovaStartRange;
        public static ConfigEntry<int> FollowFireballs;
        public static ConfigEntry<bool> StandWhenReady;
        public static ConfigEntry<bool> BreathPlayersOnly;
        public static ConfigEntry<float> RunSpeed, MinAttackInterval, SpeedScale;
        public static ConfigEntry<string> Escort;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "火のシャーマンの技を足して、出し方を変える。");
            Creature = c.Bind(Section, "Creature", "GreydwarfMage_TW", "対象の生き物（prefab 名）。");
            Source = c.Bind(Section, "Source", "Greydwarf_Shaman", "毒の吐きを写す元の生き物（バニラのシャーマン）。");
            Randomize = c.Bind(Section, "Randomize", true, "技の優先の印を落とし、間隔にゆらぎを入れて、技の順番を読めなくする。");
            KeepNovaPriority = c.Bind(Section, "KeepNovaPriority", true, "全周の技（FireNova）だけは優先の印を残す（近づくと必ず出る）。");
            Jitter = c.Bind(Section, "Jitter", 0.35f, new ConfigDescription("使った後の間隔のゆらぎ（0.35 なら ±35%）。", new AcceptableValueRange<float>(0f, 0.8f)));
            Breath = c.Bind(Section, "Breath", true, "炎のブレスを足す。");
            BreathSeconds = c.Bind(Section, "BreathSeconds", 5f, new ConfigDescription("炎のブレスを吐き続ける秒数。", new AcceptableValueRange<float>(1f, 10f)));
            BreathRange = c.Bind(Section, "BreathRange", 10f, new ConfigDescription("毒の吐き（届く 7m）と比べた、ブレスが届く距離の倍率。10 で 70m（2026-11-21 作者「火のブレス自体の射程を今の5倍」・前は 2）。", new AcceptableValueRange<float>(0.5f, 20f)));
            if (Mathf.Approximately(BreathRange.Value, 2f)) BreathRange.Value = 10f;   // cfg に残った前の既定を直す（手で変えた値には触らない）
            BreathAiRange = c.Bind(Section, "BreathAiRange", 12f, new ConfigDescription("毒の吐き（使い始め 5m）と比べた、ブレスを使い始める距離の倍率。12 で 60m（2026-11-21 作者「検知する発動射程今の6倍」・前は BreathRange と同じ 2）。", new AcceptableValueRange<float>(0.5f, 30f)));
            BreathFxScale = c.Bind(Section, "BreathFxScale", 5f, new ConfigDescription("ブレスの見た目の大きさの倍率（届く距離とは別。大きすぎると重い）。", new AcceptableValueRange<float>(1f, 10f)));
            BreathPulse = c.Bind(Section, "BreathPulse", 0.1f, new ConfigDescription("ブレスが当たる間隔（秒）。2026-11-21 作者「0.1秒に3炎属性ダメージ」（前は 0.5）。", new AcceptableValueRange<float>(0.05f, 1f)));
            BreathFire = c.Bind(Section, "BreathFire", 3f, new ConfigDescription("ブレスの1回の火のダメージ（BreathPulse 秒ごと）。2026-11-21 作者「0.1秒に3炎属性ダメージ」。BreathDamage より優先。", new AcceptableValueRange<float>(0f, 100f)));
            ServerConfig.Register("fsBrPul", () => ServerConfig.Num(BreathPulse.Value));
            BreathInterval = c.Bind(Section, "BreathInterval", 12f, new ConfigDescription("炎のブレスを使ってから次に使えるまでの秒数（ほかの技とは別に数える）。2026-11-21 作者「攻撃テンポを上げて」で 20 → 12。", new AcceptableValueRange<float>(3f, 120f)));
            if (Mathf.Approximately(BreathInterval.Value, 20f)) BreathInterval.Value = 12f;
            BreathDamage = c.Bind(Section, "BreathDamage", 0.4f, new ConfigDescription("毒の吐きの毒の量（30）を火に置き換えるときの倍率。炎のブレスは 0.5 秒ごとに当たるので、0.4 で 1回 12・5秒浴び続けて約120（＋燃える）。", new AcceptableValueRange<float>(0.1f, 5f)));
            AimFireball = c.Bind(Section, "AimFireball", true, "火の玉を、体の向きの水平ではなく相手の胴の高さへ撃つ。");
            PredictChance = c.Bind(Section, "PredictChance", 0.3f, new ConfigDescription("火の玉を、相手の動きと地面から予測した位置へ撃つ割合。", new AcceptableValueRange<float>(0f, 1f)));
            PredictMaxSeconds = c.Bind(Section, "PredictMaxSeconds", 2.5f, new ConfigDescription("予測する先の上限（秒）。遠い相手を先読みしすぎない。", new AcceptableValueRange<float>(0.2f, 6f)));
            FollowUp = c.Bind(Section, "FollowUp", true, "全周の技の後、後隙を切ってブレスか火の玉を必ず撃つ。");
            FollowDelay = c.Bind(Section, "FollowDelay", 0.1f, new ConfigDescription("全周の技の当たりから、後隙を速く流し始めるまでの秒数。", new AcceptableValueRange<float>(0f, 1.5f)));
            RecoverSpeed = c.Bind(Section, "RecoverSpeed", 5f, new ConfigDescription("全周の技の後隙を流すアニメの速さ（大きいほど早く次の技に移る）。", new AcceptableValueRange<float>(1f, 12f)));
            FollowBreathChance = c.Bind(Section, "FollowBreathChance", 0f, new ConfigDescription("全周の技の後に、ブレス（間隔が明けているとき）を選ぶ割合。残りは火の玉。2026-11-19 から 0（全周の技の後は火の玉の連携）。", new AcceptableValueRange<float>(0f, 1f)));
            KeepDistance = c.Bind(Section, "KeepDistance", 0f, new ConfigDescription("相手がこれより近いと、攻撃していない間は逃げて間合いを取る（m）。0 で逃げない（2026-11-21 作者「逃げる動きはやめよう」で 14 → 0）。", new AcceptableValueRange<float>(0f, 30f)));
            if (Mathf.Approximately(KeepDistance.Value, 14f)) KeepDistance.Value = 0f;
            FireballInterval = c.Bind(Section, "FireballInterval", 1.5f, new ConfigDescription("火の玉を使ってから次に使えるまでの秒数（元 14・2026-11-21 作者「クールタイムを3秒」で 3、同日「もっとポンポン打つ」で 1.5）。", new AcceptableValueRange<float>(0.5f, 60f)));
            if (Mathf.Approximately(FireballInterval.Value, 10f) || Mathf.Approximately(FireballInterval.Value, 3f)) FireballInterval.Value = 1.5f;
            NovaInterval = c.Bind(Section, "NovaInterval", 6f, new ConfigDescription("全周の技を使ってから次に使えるまでの秒数（元 12・2026-11-21「攻撃テンポを上げて」で 10 → 6）。", new AcceptableValueRange<float>(1f, 60f)));
            if (Mathf.Approximately(NovaInterval.Value, 10f)) NovaInterval.Value = 6f;
            NovaRange = c.Bind(Section, "NovaRange", 6f, new ConfigDescription("全周の技と平手打ちは、相手がこの距離（m）より近いときだけ選ぶ（寄っていかない）。全周の技はこの距離に入れば撃つ（元の使い始め 3m では、殴られて跳び退く間に一度も出なかった・2026-11-21）。", new AcceptableValueRange<float>(1f, 12f)));
            if (Mathf.Approximately(NovaRange.Value, 4f)) NovaRange.Value = 6f;
            NovaStartRange = c.Bind(Section, "NovaStartRange", 10f, new ConfigDescription("全周の技（煙幕）だけの使い始めの距離（m）。相手がこれより近ければ撃つ。平手打ちは NovaRange のまま（2026-11-25 作者「煙幕の攻撃の使用範囲を今の5倍にしたい。具体的には10m範囲に入ったら使用させたい。」）。", new AcceptableValueRange<float>(1f, 20f)));
            MinAttackInterval = c.Bind(Section, "MinAttackInterval", 0.5f, new ConfigDescription("どの技でも、前の技から次の技までの最短の秒数（元 2・2026-11-21 作者「攻撃テンポを上げて」）。", new AcceptableValueRange<float>(0f, 5f)));
            SpeedScale = c.Bind(Section, "SpeedScale", 2f, new ConfigDescription("歩く速さの倍率（2026-11-21 作者「足の速さを今の2倍」）。走る速さは RunSpeed。", new AcceptableValueRange<float>(0.5f, 4f)));
            FollowFireballs = c.Bind(Section, "FollowFireballs", 2, new ConfigDescription("全周の技の後、間隔を無視して続けて撃つ火の玉の数。", new AcceptableValueRange<int>(1, 5)));

            // 2026-11-21 作者（友人C「追いかけたらずっと逃げるだけのMOBと化してる」）:「逃げてもいいけど、クールダウンがあるならそれを消化するようにすればいいのでは？」
            StandWhenReady = c.Bind(Section, "StandWhenReady", true, "撃てる技（使えて、届く距離）が1つでもある間は逃げない。逃げるのは全部の技が待ちの間だけ。false で前の形（近ければ攻撃中以外はいつも逃げる）。");
            RunSpeed = c.Bind(Section, "RunSpeed", 12f, new ConfigDescription("走る速さ（元 4・プレイヤーの走りは 7）。2026-11-21 作者「足の速さを今の2倍」で 6 → 12。0 で変えない。", new AcceptableValueRange<float>(0f, 24f)));
            if (Mathf.Approximately(RunSpeed.Value, 6f)) RunSpeed.Value = 12f;
            Escort = c.Bind(Section, "Escort", "Greydwarf_Elite:1", "湧いたときに一緒に付ける生き物（prefab:数 をカンマ区切り）。星はシャーマンと揃える。空で付けない。");
            ServerConfig.Register("fsStand", () => StandWhenReady.Value ? "1" : "0");
            BreathPlayersOnly = c.Bind(Section, "BreathPlayersOnly", true, "炎のブレスはプレイヤーにだけ使う（2026-11-21 作者「火のブレスは、プレイヤー以外に使わない設定にしたい。横からプレイヤーが殴ってすぐやられる」）。相手がプレイヤー以外なら火の玉・全周の技だけ。");
            ServerConfig.Register("fsBrP", () => BreathPlayersOnly.Value ? "1" : "0");
            ServerConfig.Register("fsEsc", () => Escort.Value ?? "");
            ServerConfig.Register("fsOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("fsJit", () => ServerConfig.Num(Jitter.Value));
            ServerConfig.Register("fsAim", () => AimFireball.Value ? "1" : "0");
            ServerConfig.Register("fsPred", () => ServerConfig.Num(PredictChance.Value));
            ServerConfig.Register("fsPredT", () => ServerConfig.Num(PredictMaxSeconds.Value));
            ServerConfig.Register("fsFol", () => FollowUp.Value ? "1" : "0");
            ServerConfig.Register("fsFolD", () => ServerConfig.Num(FollowDelay.Value));
            ServerConfig.Register("fsFolS", () => ServerConfig.Num(RecoverSpeed.Value));
            ServerConfig.Register("fsFolB", () => ServerConfig.Num(FollowBreathChance.Value));
            ServerConfig.Register("fsBrS", () => ServerConfig.Num(BreathSeconds.Value));
            ServerConfig.Register("fsKeep", () => ServerConfig.Num(KeepDistance.Value));
            ServerConfig.Register("fsNovaR", () => ServerConfig.Num(NovaRange.Value));
            ServerConfig.Register("fsNovaU", () => ServerConfig.Num(NovaStartRange.Value));
            ServerConfig.Register("fsFolN", () => ServerConfig.Num(FollowFireballs.Value));
            SpawnScale = c.Bind(Section, "SpawnScale", 0.2f, new ConfigDescription("湧く確率の倍率（Therzie Wizardry の湧き＝黒い森の昼 16%・夜 22% に掛ける）。0.2 で 1/5（2026-12-05 作者「火のドワーフシャーマンの遭遇率をめっちゃ下げよう。」→「今の1/5」）。1 で変えない。", new AcceptableValueRange<float>(0f, 1f)));
            ServerConfig.Register("fsSpawn", () => ServerConfig.Num(SpawnScale.Value));
            FireShamanTacticsConfig.Bind(c);
        }

        public static ConfigEntry<float> SpawnScale;

        public static bool On() => Enabled != null && ServerConfig.GetInt("fsOn", Enabled.Value ? 1 : 0) == 1;
        public static float F(string key, ConfigEntry<float> e) => ServerConfig.GetFloat(key, e.Value);
        public static bool B(string key, ConfigEntry<bool> e) => ServerConfig.GetInt(key, e.Value ? 1 : 0) == 1;
    }

    internal static class FireShaman
    {
        internal const string Tag = "[Everheim/火のシャーマン] ";
        internal const string BreathItem = "Everheim_GreydwarfMage_FireBreath";
        internal const string NameBreath = "炎のブレス";
        private const string FireballItem = "TMMonsterItemGreydwarfMage_CastFire";
        private const string NovaItem = "TMMonsterItemGreydwarfMage_FireNova";
        private const string SlapItem = "TMMonsterItemGreydwarfMage_SlapAttack";

        private static readonly AccessTools.FieldRef<Attack, ItemDrop.ItemData> _atkWeapon = AccessTools.FieldRefAccess<Attack, ItemDrop.ItemData>("m_weapon");
        private static readonly AccessTools.FieldRef<Attack, Humanoid> _atkChar = AccessTools.FieldRefAccess<Attack, Humanoid>("m_character");
        private static readonly AccessTools.FieldRef<Humanoid, Attack> _curAttack = AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");
        private static readonly AccessTools.FieldRef<Character, Animator> _anim = AccessTools.FieldRefAccess<Character, Animator>("m_animator");
        private static readonly AccessTools.FieldRef<Humanoid, float> _sinceAttack = AccessTools.FieldRefAccess<Humanoid, float>("m_timeSinceLastAttack");
        private static readonly AccessTools.FieldRef<Character, ZNetView> _nview = AccessTools.FieldRefAccess<Character, ZNetView>("m_nview");

        internal static bool IsMage(Character c) =>
            c != null && !c.IsPlayer() && Utils.GetPrefabName(c.gameObject) == FireShamanConfig.Creature.Value;

        internal static string NameOf(Humanoid h, ItemDrop.ItemData w) => BossFights.ItemNameOf(h, w) ?? "";
        internal const string FireballName = FireballItem;
        internal const string NovaName = NovaItem;
        internal static bool Casting(Humanoid h) => h != null && (h.InAttack() || _hold.ContainsKey(h));

        // ---------------------------------------------------------------- ① ランダム（起動時）

        private static float _speed0 = -1f, _walk0 = -1f;

        internal static void Build(ZNetScene scene)
        {
            if (scene == null || FireShamanConfig.Enabled == null || !FireShamanConfig.Enabled.Value) return;
            GameObject go = scene.GetPrefab(FireShamanConfig.Creature.Value);
            Humanoid hum = go != null ? go.GetComponent<Humanoid>() : null;
            if (hum == null) { Plugin.Log.LogInfo(Tag + FireShamanConfig.Creature.Value + " が居ない（Wizardry が入っていない）ので何もしない。"); return; }

            var notes = new List<string>();
            DumpMage(hum);
            if (FireShamanConfig.Randomize.Value)
            {
                int dropped = 0;
                foreach (GameObject g in hum.m_defaultItems ?? new GameObject[0])
                {
                    ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(g);
                    if (sh == null) continue;
                    if (g.name == NovaItem && FireShamanConfig.KeepNovaPriority.Value) continue;
                    if (sh.m_aiPrioritized || sh.m_aiPrioritizedIfAngleCheckValid) { sh.m_aiPrioritized = false; sh.m_aiPrioritizedIfAngleCheckValid = false; dropped++; }
                }
                notes.Add($"優先の印を落とした {dropped} 本");
            }
            foreach (GameObject g in hum.m_defaultItems ?? new GameObject[0])
            {
                ItemDrop.ItemData.SharedData sh = BossFights.SharedOf(g);
                if (sh == null) continue;
                if (g.name == FireballItem) sh.m_aiAttackInterval = FireShamanConfig.FireballInterval.Value;
                if (g.name == FireballItem) { Attack fa = BossFights.AttackOf(g); GameObject pj = fa != null ? fa.m_attackProjectile : null; var cs = new List<string>(); if (pj != null) foreach (Component k in pj.GetComponents<Component>()) cs.Add(k.GetType().Name); notes.Add($"火の玉の弾 {(pj != null ? pj.name : "-")}（{string.Join(",", cs.ToArray())}）"); }
                if (g.name == NovaItem)
                {
                    sh.m_aiAttackInterval = FireShamanConfig.NovaInterval.Value;
                    sh.m_aiAttackRange = Mathf.Max(sh.m_aiAttackRange, FireShamanConfig.NovaStartRange.Value);   // 近づいたら必ず出す（届く距離に入れば即決）
                    sh.m_aiPrioritized = true;
                    notes.Add($"全周の技: 使い始め {sh.m_aiAttackRange:0.#}m・即決");
                }
            }
            notes.Add($"間隔: 火の玉 {FireShamanConfig.FireballInterval.Value:0.#}s・全周 {FireShamanConfig.NovaInterval.Value:0.#}s");
            // 2026-11-21: 走る速さを上げ、「殴られて届かないと逃げる」（30 秒攻撃していないと逃げ続ける輪になる）を切る
            if (FireShamanConfig.RunSpeed.Value > 0f) { notes.Add($"走る速さ {hum.m_runSpeed:0.#}→{FireShamanConfig.RunSpeed.Value:0.#}"); hum.m_runSpeed = FireShamanConfig.RunSpeed.Value; }
            float sk = FireShamanConfig.SpeedScale.Value;
            if (_speed0 < 0f) { _speed0 = hum.m_speed; _walk0 = hum.m_walkSpeed; }   // 世界に入り直すたびに掛け算しない
            notes.Add($"歩く速さ {_speed0:0.#}→{_speed0 * sk:0.#}");
            hum.m_speed = _speed0 * sk; hum.m_walkSpeed = _walk0 * sk;
            MonsterAI mai = go.GetComponent<MonsterAI>();
            if (mai != null) { notes.Add($"技と技の最短の間 {mai.m_minAttackInterval:0.#}→{FireShamanConfig.MinAttackInterval.Value:0.#}s"); mai.m_minAttackInterval = FireShamanConfig.MinAttackInterval.Value; }
            if (mai != null && mai.m_fleeIfHurtWhenTargetCantBeReached) { mai.m_fleeIfHurtWhenTargetCantBeReached = false; notes.Add("殴られて届かないと逃げる を切った"); }
            if (FireShamanConfig.Breath.Value)
            {
                string r = MakeBreath(scene, hum);
                if (r != null) notes.Add(r);
            }
            string fl = FireShamanTactics.MakeFloor(scene);
            if (fl != null) notes.Add(fl);
            FireShamanTactics.BuildMore(scene, go, hum, notes);
            Plugin.Log.LogInfo(Tag + string.Join(" / ", notes.ToArray()));
        }

        /// <summary>攻撃が始まって間隔の時刻が書かれた後に、その時刻をずらす（個体ごと）。</summary>
        internal static void OnAttackStart(Humanoid h, ItemDrop.ItemData w)
        {
            if (!FireShamanConfig.On() || !IsMage(h) || w == null || w.m_shared == null) return;
            float j = FireShamanConfig.F("fsJit", FireShamanConfig.Jitter);
            float iv = w.m_shared.m_aiAttackInterval;
            if (j <= 0f || iv <= 0f) return;
            w.m_lastAttackTime += UnityEngine.Random.Range(-j, j) * iv;
        }

        // ---------------------------------------------------------------- ② 炎のブレス（起動時に作る）

        /// <summary>
        /// バニラの毒の吐き（Greydwarf_shaman_attack）は弾ではなく、前方への横なぎ（anim 'spray'・届く 7m・35°）と、
        /// 当たりの合図で口元に置く煙（shaman_attack_aoe・Aoe・当たりは自分の当たり判定の形・1.5 秒・0.5 秒ごと・体に付いていく）の組（2026-11-19 BossProbe で確認）。
        /// 火のシャーマンのアニメには 'spray' の合図が無いが、詠唱（'spellcast'＝GDMagi_CastSpell_TW）が吐きと同じ動き（当たりの合図 1.26 秒）なので、それで吐かせる。
        /// </summary>
        private static string MakeBreath(ZNetScene scene, Humanoid mage)
        {
            if (BossFights.FindItem(mage, BreathItem) != null) return null;
            GameObject srcCreature = scene.GetPrefab(FireShamanConfig.Source.Value);
            Humanoid srcHum = srcCreature != null ? srcCreature.GetComponent<Humanoid>() : null;
            GameObject src = null;
            foreach (GameObject g in srcHum != null ? (srcHum.m_defaultItems ?? new GameObject[0]) : new GameObject[0])
            {
                Attack a = BossFights.AttackOf(g);
                if (a != null && a.m_attackAnimation == "spray") { src = g; break; }
            }
            if (src == null) { Plugin.Log.LogWarning(Tag + FireShamanConfig.Source.Value + " に毒の吐き（spray）が無いので炎のブレスを作れない。"); return null; }

            float k = FireShamanConfig.BreathRange.Value;
            float dur = FireShamanConfig.BreathSeconds.Value;
            var notes = new List<string>();
            DumpSource(src);

            GameObject clone = BossFights.Clone(src, BreathItem);
            ItemDrop d = clone.GetComponent<ItemDrop>();
            ItemDrop.ItemData.SharedData sh = (ItemDrop.ItemData.SharedData)AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(d.m_itemData.m_shared, null);
            sh.m_attack = sh.m_attack.Clone();
            d.m_itemData.m_shared = sh;
            Attack atk = sh.m_attack;
            sh.m_name = NameBreath;
            atk.m_attackAnimation = "spellcast";
            atk.m_attackRange *= k;
            float fxK = FireShamanConfig.BreathFxScale.Value;
            atk.m_speedFactor = 0f;
            atk.m_speedFactorRotation = 0.3f;   // 吐いている間、ゆっくり相手へ向き直る
            HitData.DamageTypes dmg = sh.m_damages;
            float fire = FireShamanConfig.BreathFire.Value > 0f ? FireShamanConfig.BreathFire.Value : (dmg.m_poison + dmg.m_fire) * FireShamanConfig.BreathDamage.Value;
            dmg.m_poison = 0f;
            dmg.m_fire = fire;
            sh.m_damages = dmg;
            sh.m_aiAttackInterval = FireShamanConfig.BreathInterval.Value;
            sh.m_aiAttackRange *= FireShamanConfig.BreathAiRange.Value;
            sh.m_aiAttackRangeMin = 0f;
            sh.m_aiPrioritized = false;
            sh.m_aiPrioritizedIfAngleCheckValid = false;
            sh.m_aiMinHealthPercentage = 0f;
            sh.m_aiMaxHealthPercentage = 1f;
            // 吐きの見た目は攻撃の始めに口元へ付く演出（vfx_greydwarf_shaman_pray）。当たりの合図（1.26 秒）から dur 秒吐くので、その分まで出し続ける。
            // 当たりの合図ごとの演出（無ければそのまま）は、0.5 秒ごとのなぎ払いのたびに出るので長さは変えない。
            sh.m_startEffect = FireFx(scene, sh.m_startEffect, fxK, dur + 1.5f, notes);
            atk.m_startEffect = FireFx(scene, atk.m_startEffect, fxK, dur + 1.5f, notes);
            sh.m_triggerEffect = FireFx(scene, sh.m_triggerEffect, fxK, 0f, notes);
            atk.m_triggerEffect = FireFx(scene, atk.m_triggerEffect, fxK, 0f, notes);

            FireShamanThird.BreathReach = atk.m_attackRange;
            BossFights.RegisterInObjectDB(clone);
            BossFights.Append(mage, clone);
            return $"{NameBreath}を足した（元 {src.name}・動き spellcast・届く {atk.m_attackRange:0.#}m・使い始め {sh.m_aiAttackRange:0.#}m・火 {fire:0.#}/{FireShamanConfig.BreathPulse.Value:0.##}秒・{dur:0.#}秒・間隔 {sh.m_aiAttackInterval:0.#}s・{string.Join("・", notes.ToArray())}）";
        }

        /// <summary>演出の一覧を写して、色を炎にし、大きさを k 倍・dur 秒続くようにする（dur 0 は長さを変えない）。</summary>
        private static EffectList FireFx(ZNetScene scene, EffectList src, float k, float dur, List<string> notes)
        {
            if (src == null || src.m_effectPrefabs == null || src.m_effectPrefabs.Length == 0) return src;
            var outList = new EffectList { m_effectPrefabs = new EffectList.EffectData[src.m_effectPrefabs.Length] };
            for (int i = 0; i < src.m_effectPrefabs.Length; i++)
            {
                EffectList.EffectData e = src.m_effectPrefabs[i];
                var c = (EffectList.EffectData)AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(e, null);
                // 🔴 光だけの演出も写す（粒を持たない光は色を変えずに緑のまま残っていた・2026-11-21）
                if (e != null && e.m_prefab != null && (e.m_prefab.GetComponentInChildren<ParticleSystem>(true) != null || e.m_prefab.GetComponentInChildren<Light>(true) != null))
                {
                    string nn = "Everheim_FireBreath_" + e.m_prefab.name;
                    GameObject fx = scene.GetPrefab(nn) ?? BossFights.Clone(e.m_prefab, nn);
                    if (k != 1f) fx.transform.localScale = fx.transform.localScale * k;
                    FirePaint(fx, dur, notes, FireShamanThirdConfig.BreathFireMaterial.Value);
                    RegisterPrefab(scene, fx);
                    c.m_prefab = fx;
                }
                outList.m_effectPrefabs[i] = c;
            }
            return outList;
        }

        private static readonly Gradient FireGrad = MakeGrad();

        private static Gradient MakeGrad()
        {
            var g = new Gradient();
            g.SetKeys(
                new[] { new GradientColorKey(new Color(1f, 0.95f, 0.6f), 0f), new GradientColorKey(new Color(1f, 0.55f, 0.1f), 0.35f), new GradientColorKey(new Color(0.75f, 0.15f, 0.03f), 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0.85f, 0.6f), new GradientAlphaKey(0f, 1f) });
            return g;
        }

        /// <summary>粒・材質・光の色を炎にする。dur が 0 より大きければ、その秒数だけ出し続ける。</summary>
        private static void FirePaint(GameObject go, float dur, List<string> notes, bool swapMat = false)
        {
            int ps = 0, mats = 0, lights = 0, swapped = 0;
            List<Material> pool = swapMat ? FireShamanThird.FireMats() : null;
            foreach (ParticleSystem p in go.GetComponentsInChildren<ParticleSystem>(true))
            {
                ParticleSystem.MainModule m = p.main;
                Color a = new Color(1f, 0.85f, 0.35f, m.startColor.color.a > 0f ? m.startColor.color.a : 1f);
                Color b = new Color(1f, 0.4f, 0.05f, a.a);
                m.startColor = new ParticleSystem.MinMaxGradient(a, b);
                m.scalingMode = ParticleSystemScalingMode.Hierarchy;
                // 世界の座標で飛ぶ粒は、親の大きさを変えても飛ぶ距離が伸びないので、速さを倍にする
                float k = go.transform.localScale.x;
                if (m.simulationSpace == ParticleSystemSimulationSpace.World && k > 1.01f) m.startSpeedMultiplier *= k;
                if (dur > 0f)
                {
                    m.loop = false;
                    m.duration = Mathf.Max(m.duration, dur);
                }
                ParticleSystem.ColorOverLifetimeModule col = p.colorOverLifetime;
                if (col.enabled) col.color = new ParticleSystem.MinMaxGradient(FireGrad);
                ps++;
                ParticleSystemRenderer r = p.GetComponent<ParticleSystemRenderer>();
                if (r != null && r.sharedMaterial != null && pool != null && pool.Count > 0 && r.renderMode != ParticleSystemRenderMode.Mesh)
                {
                    // 絵そのものが緑の素材は、色を掛けても緑が残るので、炎の素材に差し替える
                    r.sharedMaterial = pool[swapped % pool.Count];
                    swapped++;
                    mats++;
                }
                else if (r != null && r.sharedMaterial != null)
                {
                    var mat = FireShamanThird.Recolor(r.sharedMaterial);
                    foreach (string prop in new[] { "_Color", "_TintColor", "_EmissionColor", "_BaseColor" })
                        if (mat.HasProperty(prop)) mat.SetColor(prop, prop == "_EmissionColor" ? new Color(1.6f, 0.6f, 0.1f) : new Color(1f, 0.6f, 0.15f, mat.GetColor(prop).a));
                    r.sharedMaterial = mat;
                    mats++;
                }
            }
            foreach (Light l in go.GetComponentsInChildren<Light>(true)) { l.color = new Color(1f, 0.55f, 0.15f); lights++; }
            if (dur > 0f)
                foreach (TimedDestruction t in go.GetComponentsInChildren<TimedDestruction>(true))
                    t.m_timeout = Mathf.Max(t.m_timeout, dur + 1.5f);
            notes.Add($"{go.name} 粒{ps}/材質{mats}（差し替え {swapped}）/光{lights}");
        }

        internal static void PaintFire(GameObject go, float dur) => FirePaint(go, dur, new List<string>());
        internal static void Register(ZNetScene scene, GameObject go) => RegisterPrefab(scene, go);

        private static void RegisterPrefab(ZNetScene scene, GameObject go)
        {
            if (go.GetComponent<ZNetView>() == null) return;
            if (scene.m_prefabs != null && !scene.m_prefabs.Contains(go)) scene.m_prefabs.Add(go);
            try
            {
                Dictionary<int, GameObject> named = AccessTools.FieldRefAccess<ZNetScene, Dictionary<int, GameObject>>("m_namedPrefabs")(scene);
                if (named != null) named[go.name.GetStableHashCode()] = go;
            }
            catch (Exception e) { Plugin.Log.LogWarning(Tag + $"「{go.name}」を名前表へ入れられなかった: {e.Message}"); }
        }

        /// <summary>写す元と、火のシャーマンの技の中身を1回だけ書き出す（色・形・狙いを合わせるための控え）。</summary>
        private static void DumpSource(GameObject src)
        {
            var sb = new System.Text.StringBuilder(Tag + "写す元と技の中身:\n");
            Attack a = BossFights.AttackOf(src);
            ItemDrop.ItemData.SharedData s = BossFights.SharedOf(src);
            sb.Append($"  {src.name} range={a.m_attackRange} height={a.m_attackHeight} angle={a.m_attackAngle} origin='{a.m_attackOriginJoint}' rotF={a.m_speedFactorRotation} ai[range={s.m_aiAttackRange} int={s.m_aiAttackInterval}] spawnTrig={(a.m_spawnOnTrigger != null ? a.m_spawnOnTrigger.name : "-")} trig={FxNames(s.m_triggerEffect)}+{FxNames(a.m_triggerEffect)} start={FxNames(s.m_startEffect)}+{FxNames(a.m_startEffect)}\n");
            foreach (GameObject g in new[] { a.m_spawnOnTrigger })
                if (g != null) DumpGo(sb, g);
            foreach (EffectList el in new[] { s.m_triggerEffect, a.m_triggerEffect })
                if (el != null && el.m_effectPrefabs != null)
                    foreach (EffectList.EffectData e in el.m_effectPrefabs)
                        if (e != null && e.m_prefab != null) DumpGo(sb, e.m_prefab);
            Plugin.Log.LogInfo(sb.ToString());
        }

        internal static void DumpMage(Humanoid mage)
        {
            var sb = new System.Text.StringBuilder(Tag + "火のシャーマンの技:\n");
            foreach (GameObject g in mage.m_defaultItems ?? new GameObject[0])
            {
                Attack a = BossFights.AttackOf(g);
                ItemDrop.ItemData.SharedData s = BossFights.SharedOf(g);
                if (a == null || s == null) continue;
                sb.Append($"  {g.name} anim={a.m_attackAnimation} type={a.m_attackType} vel={a.m_projectileVel}/{a.m_projectileVelMin} acc={a.m_projectileAccuracy} facing={a.m_useCharacterFacing}/{a.m_useCharacterFacingYAim} launch={a.m_launchAngle} height={a.m_attackHeight} range={a.m_attackRange} ray={a.m_attackRayWidth} origin='{a.m_attackOriginJoint}' rotF={a.m_speedFactorRotation} ai[range={s.m_aiAttackRange} min={s.m_aiAttackRangeMin} int={s.m_aiAttackInterval} maxAng={s.m_aiAttackMaxAngle} prio={s.m_aiPrioritized}/{s.m_aiPrioritizedIfAngleCheckValid}] start={FxNames(s.m_startEffect)}+{FxNames(a.m_startEffect)} trig={FxNames(s.m_triggerEffect)}+{FxNames(a.m_triggerEffect)} hit={FxNames(s.m_hitEffect)}\n");
                if (g.name == NovaItem)
                    foreach (EffectList el in new[] { s.m_startEffect, a.m_startEffect, s.m_triggerEffect, a.m_triggerEffect })
                        if (el != null && el.m_effectPrefabs != null)
                            foreach (EffectList.EffectData e in el.m_effectPrefabs)
                                if (e != null && e.m_prefab != null) DumpGo(sb, e.m_prefab);
            }
            MonsterAI ai = mage.GetComponent<MonsterAI>();
            if (ai != null) sb.Append($"  minAttackInterval={ai.m_minAttackInterval}\n");
            Plugin.Log.LogInfo(sb.ToString());
        }

        private static string FxNames(EffectList el)
        {
            if (el == null || el.m_effectPrefabs == null || el.m_effectPrefabs.Length == 0) return "-";
            var n = new List<string>();
            foreach (EffectList.EffectData e in el.m_effectPrefabs) if (e != null && e.m_prefab != null) n.Add(e.m_prefab.name + (e.m_attach ? "(付く)" : ""));
            return string.Join("+", n.ToArray());
        }

        private static void DumpGo(System.Text.StringBuilder sb, GameObject g)
        {
            sb.Append($"    prefab {g.name} scale={g.transform.localScale} nview={(g.GetComponent<ZNetView>() != null)}\n");
            foreach (Transform t in g.GetComponentsInChildren<Transform>(true))
            {
                var parts = new List<string>();
                foreach (Collider c in t.GetComponents<Collider>())
                {
                    if (c is SphereCollider sc) parts.Add($"球 r={sc.radius} 中心={sc.center} trig={sc.isTrigger}");
                    else if (c is CapsuleCollider cc) parts.Add($"筒 r={cc.radius} h={cc.height} 向き={cc.direction} 中心={cc.center} trig={cc.isTrigger}");
                    else if (c is BoxCollider bc) parts.Add($"箱 {bc.size} 中心={bc.center} trig={bc.isTrigger}");
                    else if (c is MeshCollider mc) parts.Add($"形 {(mc.sharedMesh != null ? mc.sharedMesh.bounds.size.ToString() : "-")} trig={mc.isTrigger}");
                }
                foreach (ParticleSystem p in t.GetComponents<ParticleSystem>())
                {
                    ParticleSystem.MainModule m = p.main;
                    ParticleSystemRenderer r = p.GetComponent<ParticleSystemRenderer>();
                    string mat = r != null && r.sharedMaterial != null ? r.sharedMaterial.name + "/" + (r.sharedMaterial.shader != null ? r.sharedMaterial.shader.name : "-") + "/tex=" + (r.sharedMaterial.mainTexture != null ? r.sharedMaterial.mainTexture.name : "-") : "-";
                    parts.Add($"粒 dur={m.duration} loop={m.loop} life={m.startLifetime.constant} speed={m.startSpeed.constant} size={m.startSize.constant} color={m.startColor.color} col={p.colorOverLifetime.enabled} shape={p.shape.shapeType}/{p.shape.angle}/{p.shape.radius} rate={p.emission.rateOverTime.constant} 材質={mat}");
                }
                foreach (Light l in t.GetComponents<Light>()) parts.Add($"光 {l.color} r={l.range}");
                foreach (TimedDestruction td in t.GetComponents<TimedDestruction>()) parts.Add($"消える {td.m_timeout}s");
                if (parts.Count > 0) sb.Append($"      {t.name} pos={t.localPosition} rot={t.localEulerAngles}: {string.Join(" | ", parts.ToArray())}\n");
            }
        }

        // ---------------------------------------------------------------- ③ 火の玉の狙い

        private static readonly Dictionary<Attack, bool> _predict = new Dictionary<Attack, bool>();

        internal static void Aim(Attack a, Vector3 spawnPoint, ref Vector3 aimDir)
        {
            if (!FireShamanConfig.On() || !FireShamanConfig.B("fsAim", FireShamanConfig.AimFireball)) return;
            Humanoid h = _atkChar(a);
            if (!IsMage(h)) return;
            ItemDrop.ItemData w = _atkWeapon(a);
            if (w == null || NameOf(h, w) != FireballItem) return;
            BaseAI ai = h.GetBaseAI();
            Character t = ai != null ? ai.GetTargetCreature() : null;
            if (t == null) return;

            bool predict;
            if (!_predict.TryGetValue(a, out predict))
            {
                predict = UnityEngine.Random.value < FireShamanConfig.F("fsPred", FireShamanConfig.PredictChance);
                if (_predict.Count > 64) _predict.Clear();
                _predict[a] = predict;
            }

            float speed = Mathf.Max(1f, a.m_projectileVel);
            float grav = 0f;
            Projectile pr = a.m_attackProjectile != null ? a.m_attackProjectile.GetComponent<Projectile>() : null;
            if (pr != null) grav = pr.m_gravity;

            Vector3 at = t.GetCenterPoint();
            float tt = Vector3.Distance(spawnPoint, at) / speed;
            if (predict)
            {
                float cap = FireShamanConfig.F("fsPredT", FireShamanConfig.PredictMaxSeconds);
                for (int i = 0; i < 4; i++)
                {
                    at = PredictPos(t, Mathf.Min(tt, cap));
                    tt = Vector3.Distance(spawnPoint, at) / speed;
                }
            }
            // 弾が落ちる分だけ上を狙う（落ちない弾なら何もしない）
            Vector3 dir = at - spawnPoint + Vector3.up * (0.5f * grav * tt * tt);
            if (dir.sqrMagnitude < 0.01f) return;
            aimDir = Vector3.RotateTowards(h.transform.forward, dir.normalized, Mathf.PI / 2f, 1f);
            FirstN.Log("fs_aim_" + (predict ? "p" : "d"), 20, Tag + $"火の玉 {(predict ? "予測" : "直接")}: 距離 {Vector3.Distance(spawnPoint, at):0.0}m・届くまで {tt:0.00}s・高さの差 {at.y - spawnPoint.y:0.0}m");
        }

        /// <summary>t 秒後の相手の胴の位置。歩いている相手はその先の地面の高さに合わせ、跳んでいる相手は落ちる分を数えて地面で止める。</summary>
        private static Vector3 PredictPos(Character t, float sec)
        {
            Vector3 c = t.GetCenterPoint();
            Vector3 feet = t.transform.position;
            float body = c.y - feet.y;
            Vector3 v = t.GetVelocity();
            Vector3 p = feet + new Vector3(v.x, 0f, v.z) * sec;
            float ground = feet.y;
            bool haveGround = ZoneSystem.instance != null && ZoneSystem.instance.GetSolidHeight(new Vector3(p.x, feet.y + 2f, p.z), out ground, 8);
            if (!haveGround) ground = feet.y;
            if (t.IsOnGround())
            {
                // 今の足元から大きく外れる面（屋根・崖の上下）は使わない
                p.y = Mathf.Abs(ground - feet.y) < 6f ? ground : feet.y;
            }
            else
            {
                float y = feet.y + v.y * sec - 0.5f * 20f * sec * sec;
                p.y = haveGround ? Mathf.Max(y, ground) : y;
            }
            p.y += body;
            return p;
        }

        // ---------------------------------------------------------------- ④ 全周の技の後

        private sealed class Follow
        {
            public float HitAt;
            public bool Fast;
            public float OldSpeed = 1f;
            public int Left = -1;      // 続けて撃つ火の玉の残り（-1 は全周の技の直後でまだ決めていない）
            public bool Chain;         // 火の玉の連携の2発目以降（構えを速めない）
        }

        private static readonly Dictionary<Humanoid, Follow> _follow = new Dictionary<Humanoid, Follow>();

        internal static void OnTrigger(Humanoid h, ItemDrop.ItemData w)
        {
            if (!FireShamanConfig.On() || !IsMage(h) || w == null) return;
            ZNetView nv = _nview(h);
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            string n = NameOf(h, w);
            float novaAt;
            if ((n == BreathItem || n == FireballItem) && _followedFrom.TryGetValue(h, out novaAt))
            {
                _followedFrom.Remove(h);
                FirstN.Log("fs_follow_hit", 30, Tag + $"連携の{(n == BreathItem ? NameBreath : "火の玉")}の当たり: 全周の技の当たりから {Time.time - novaAt:0.00}s");
            }
            if (n == BreathItem) { StartBreathHold(h); return; }
            if (n == NovaItem) FireShamanTactics.OnNova(h);
            if (n != NovaItem || !FireShamanConfig.B("fsFol", FireShamanConfig.FollowUp)) return;
            if (_follow.Count > 64) _follow.Clear();
            _follow[h] = new Follow { HitAt = Time.time };
        }

        /// <summary>連携で始めた次の技（持ち主ごと）。当たりの合図で、全周の技の当たりから何秒後かをログに出す。</summary>
        private static readonly Dictionary<Humanoid, float> _followedFrom = new Dictionary<Humanoid, float>();

        internal static void Update(MonsterAI ai)
        {
            Humanoid h = ai != null ? ai.GetComponent<Humanoid>() : null;
            if (h == null) return;
            if (!IsMage(h)) { FireShamanTactics.Guard(ai, h); return; }
            UpdateBreathHold(h);
            FireShamanTactics.ProbeTick(h);
            FireShamanTactics.TrackShots();
            if (FireShamanThird.Tick(ai, h)) return;
            if (FireShamanTactics.Tick(ai, h)) return;
            if (FireShamanTactics.AfterJump(ai, h)) return;
            Follow f;
            if (!_follow.TryGetValue(h, out f)) { Escorts(h); KeepAway(ai, h); return; }
            Animator an = _anim(h);
            float since = Time.time - f.HitAt;
            if (since > 4f || h.IsDead() || an == null) { EndFollow(h, f, an, "打ち切り"); return; }
            if (h.InAttack())
            {
                if (!f.Chain && since >= FireShamanConfig.F("fsFolD", FireShamanConfig.FollowDelay) && !f.Fast)
                {
                    f.Fast = true;
                    f.OldSpeed = an.speed > 0.01f ? an.speed : 1f;
                    an.speed = FireShamanConfig.F("fsFolS", FireShamanConfig.RecoverSpeed);
                }
                return;
            }
            // 攻撃の状態を抜けた → 同じコマで次の技を始める
            if (f.Fast) an.speed = f.OldSpeed;
            Character tgt = ai.GetTargetCreature();
            if (tgt == null) { EndFollow(h, f, an, "相手が居ない"); return; }
            string pick = PickFollow(h);
            ItemDrop.ItemData item = EquipByName(h, pick);
            if (item == null && pick == BreathItem) { pick = FireballItem; item = EquipByName(h, pick); }
            if (item == null) { EndFollow(h, f, an, "技を持てない"); return; }
            _since(h);
            Vector3 d = tgt.transform.position - h.transform.position;
            d.y = 0f;
            if (d.sqrMagnitude > 0.01f) h.transform.rotation = Quaternion.LookRotation(d.normalized);
            bool ok = h.StartAttack(tgt, false);
            _follow.Remove(h);
            int left = f.Left >= 0 ? f.Left : ServerConfig.GetInt("fsFolN", FireShamanConfig.FollowFireballs.Value);
            if (ok && pick == FireballItem && left > 1)
                _follow[h] = new Follow { HitAt = Time.time, Left = left - 1, Chain = true };   // 撃ち終わったら次の火の玉
            if (ok) { if (_followedFrom.Count > 64) _followedFrom.Clear(); _followedFrom[h] = f.HitAt; }
            FirstN.Log("fs_follow", 30, Tag + $"全周の技の後 {since:0.00}s で {(pick == BreathItem ? NameBreath : "火の玉")} を{(ok ? "撃った" : "撃てなかった")}");
        }

        private static void _since(Humanoid h) => _sinceAttack(h) = 100f;

        private static readonly System.Reflection.MethodInfo FleeM = AccessTools.Method(typeof(BaseAI), "Flee", new[] { typeof(float), typeof(Vector3) });

        /// <summary>相手が KeepDistance より近く、攻撃もブレスもしていない間は、相手から逃げて間合いを取る（持ち主だけ）。</summary>
        private static void KeepAway(MonsterAI ai, Humanoid h)
        {
            if (!IsMage(h) || h.IsDead() || h.InAttack() || _hold.ContainsKey(h) || FleeM == null || Backstep.Active(h)) return;
            float keep = FireShamanConfig.F("fsKeep", FireShamanConfig.KeepDistance);
            if (keep <= 0f) return;
            ZNetView nv = _nview(h);
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            Character tgt = ai.GetTargetCreature();
            if (tgt == null) return;
            float dist = Vector3.Distance(tgt.transform.position, h.transform.position);
            if (dist >= keep) return;
            if (FireShamanConfig.B("fsStand", FireShamanConfig.StandWhenReady) && ReadyAt(h, dist, out string ready))
            {
                FirstN.Log("fs_stand", 6, Tag + $"撃てる技があるので逃げない（{ready}・{dist:0.0}m）");
                return;
            }
            FleeM.Invoke(ai, new object[] { Time.deltaTime, tgt.transform.position });
            FirstN.Log("fs_keep", 6, Tag + $"技が全部待ちなので逃げる（{dist:0.0}m < {keep:0.#}m）");
        }

        /// <summary>今の距離で撃てる技（間隔が明けていて、届く距離）があるか。</summary>
        private static bool ReadyAt(Humanoid h, float dist, out string which)
        {
            which = null;
            float nova = FireShamanConfig.F("fsNovaU", FireShamanConfig.NovaStartRange);
            foreach (string n in new[] { NovaItem, FireballItem, BreathItem })
            {
                ItemDrop.ItemData it = FindInv(h, n);
                if (it == null || Time.time - it.m_lastAttackTime < it.m_shared.m_aiAttackInterval) continue;
                if (n == BreathItem && !BreathTargetOk(h.GetComponent<MonsterAI>())) continue;
                float max = n == NovaItem ? nova : it.m_shared.m_aiAttackRange;
                float min = n == NovaItem ? 0f : Mathf.Max(0f, it.m_shared.m_aiAttackRangeMin);
                if (dist <= max && dist >= min) { which = n == NovaItem ? "全周の技" : n == FireballItem ? "火の玉" : NameBreath; return true; }
            }
            return false;
        }

        private const string EscortKey = "ev_fs_escort";

        /// <summary>湧いて初めて持ち主が動かすとき、一緒に付ける生き物を出す（1体につき1回だけ・ZDO に印）。</summary>
        private static void Escorts(Humanoid h)
        {
            if (!IsMage(h) || h.IsDead() || h.IsTamed()) return;
            ZNetView nv = _nview(h);
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            ZDO z = nv.GetZDO();
            if (z.GetBool(EscortKey)) return;
            z.Set(EscortKey, true);
            string spec = ServerConfig.GetString("fsEsc", FireShamanConfig.Escort.Value ?? "");
            if (string.IsNullOrEmpty(spec) || ZNetScene.instance == null) return;
            int n = 0;
            foreach (string part in spec.Split(','))
            {
                string[] kv = part.Trim().Split(':');
                if (kv[0].Length == 0) continue;
                int count = 1;
                if (kv.Length > 1) int.TryParse(kv[1], out count);
                GameObject pre = ZNetScene.instance.GetPrefab(kv[0]);
                if (pre == null) continue;
                for (int i = 0; i < count; i++)
                {
                    Vector2 r = UnityEngine.Random.insideUnitCircle.normalized * UnityEngine.Random.Range(2f, 4f);
                    Vector3 pos = h.transform.position + new Vector3(r.x, 0.5f, r.y);
                    GameObject g = UnityEngine.Object.Instantiate(pre, pos, Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f));
                    Character c = g.GetComponent<Character>();
                    if (c != null && h.GetLevel() > 1) c.SetLevel(h.GetLevel());
                    FireShamanTactics.MarkGuard(g, h);
                    n++;
                }
            }
            FirstN.Log("fs_escort", 6, Tag + $"一緒に付けた {n} 体（{spec}）");
        }

        /// <summary>全周の技と平手打ちは、相手が NovaRange より近いときだけ選ばせる（それ以外では寄っていかない）。</summary>
        internal static bool CloseOnlyBlocked(BaseAI ai, ItemDrop.ItemData item)
        {
            Humanoid h = ai != null ? ai.GetComponent<Humanoid>() : null;
            if (!IsMage(h) || item == null) return false;
            string n = NameOf(h, item);
            if (n == BreathItem) return !BreathTargetOk(ai as MonsterAI);
            if (n != NovaItem && n != SlapItem) return false;
            Character tgt = (ai as MonsterAI)?.GetTargetCreature();
            if (tgt == null) return true;
            float lim = n == NovaItem ? FireShamanConfig.F("fsNovaU", FireShamanConfig.NovaStartRange) : FireShamanConfig.F("fsNovaR", FireShamanConfig.NovaRange);
            return Vector3.Distance(tgt.transform.position, h.transform.position) > lim;
        }

        private static void EndFollow(Humanoid h, Follow f, Animator an, string why)
        {
            if (f.Fast && an != null) an.speed = f.OldSpeed;
            _follow.Remove(h);
            FirstN.Log("fs_follow_end", 10, Tag + "全周の技の後の連携をやめた: " + why);
        }

        /// <summary>ブレスを使ってよい相手か（設定が入っていればプレイヤーだけ）。</summary>
        internal static bool BreathTargetOk(MonsterAI ai)
        {
            if (!FireShamanConfig.B("fsBrP", FireShamanConfig.BreathPlayersOnly)) return true;
            Character tgt = ai != null ? ai.GetTargetCreature() : null;
            return tgt != null && tgt.IsPlayer();
        }

        private static string PickFollow(Humanoid h)
        {
            ItemDrop.ItemData breath = FindInv(h, BreathItem);
            bool breathReady = breath != null && Time.time - breath.m_lastAttackTime >= breath.m_shared.m_aiAttackInterval
                               && BreathTargetOk(h.GetComponent<MonsterAI>());
            if (breathReady && UnityEngine.Random.value < FireShamanConfig.F("fsFolB", FireShamanConfig.FollowBreathChance)) return BreathItem;
            return FireballItem;
        }

        private static ItemDrop.ItemData FindInv(Humanoid h, string prefabName)
        {
            GameObject go = BossFights.FindItem(h, prefabName);
            if (go == null || h.GetInventory() == null) return null;
            foreach (ItemDrop.ItemData it in h.GetInventory().GetAllItems())
                if (it != null && BossFights.SameItem(go, it)) return it;
            return null;
        }

        /// <summary>持ち物の実体を持たせる。火の玉は間隔を無視して出す（連携の手なので）。</summary>
        internal static ItemDrop.ItemData EquipByName(Humanoid h, string prefabName)
        {
            ItemDrop.ItemData it = FindInv(h, prefabName);
            if (it == null) return null;
            if (h.GetCurrentWeapon() != it && !h.EquipItem(it, false)) return null;
            if (prefabName == FireballItem)
            {
                float t = Time.time - it.m_shared.m_aiAttackInterval - 0.01f;
                if (it.m_lastAttackTime > t) it.m_lastAttackTime = t;
            }
            return it;
        }

        // ---------------------------------------------------------------- ② 炎のブレスを吐き続ける（持ち主）

        private sealed class Hold
        {
            public float Start;
            public float NextPulse;
            public int Pulses;
            public float OldSpeed = 1f;
        }

        private const float PulseEvery = 0.5f;

        private static readonly Dictionary<Humanoid, Hold> _hold = new Dictionary<Humanoid, Hold>();

        private static void StartBreathHold(Humanoid h)
        {
            if (_hold.ContainsKey(h)) return;
            Animator an = _anim(h);
            if (an == null) return;
            _hold[h] = new Hold { Start = Time.time, NextPulse = Time.time + Mathf.Max(0.05f, FireShamanConfig.F("fsBrPul", FireShamanConfig.BreathPulse)), OldSpeed = an.speed > 0.01f ? an.speed : 1f };
            FireShamanThird.BreathBegin(h);
        }

        private static void UpdateBreathHold(Humanoid h)
        {
            Hold s;
            if (!_hold.TryGetValue(h, out s)) return;
            Animator an = _anim(h);
            float dur = FireShamanConfig.F("fsBrS", FireShamanConfig.BreathSeconds);
            Attack a = _curAttack(h);
            ItemDrop.ItemData w = a != null ? _atkWeapon(a) : null;
            if (an == null || h.IsDead() || !h.InAttack() || w == null || NameOf(h, w) != BreathItem || Time.time - s.Start >= dur)
            {
                if (an != null) an.speed = s.OldSpeed;
                _hold.Remove(h);
                FireShamanThird.BreathEnd(h);
                FirstN.Log("fs_breath_end", 20, Tag + $"{NameBreath} {Time.time - s.Start:0.0}秒・なぎ払い {s.Pulses + 1} 回で終わり");
                return;
            }
            // 吐いている間はアニメをほぼ止めて攻撃の状態に居続け、0.5 秒ごとに前方をなぎ払う（バニラの吐きの当たりは合図の1回だけ）
            an.speed = 0.05f;
            FireShamanThird.BreathTick(h);
            if (Time.time >= s.NextPulse)
            {
                s.NextPulse += Mathf.Max(0.05f, FireShamanConfig.F("fsBrPul", FireShamanConfig.BreathPulse));
                s.Pulses++;
                FireShamanThird.BreathHit(h);   // 狙いの向きへ伸ばした筒で当てる（前の横なぎは体の水平の向きにしか当たらなかった）
            }
        }
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_FireShaman
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ZNetScene __instance)
        {
            try { FireShaman.Build(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning(FireShaman.Tag + "組み立てで例外: " + e); }
        }
    }

    [HarmonyPatch(typeof(Attack), "GetProjectileSpawnPoint")]
    public static class Attack_GetProjectileSpawnPoint_FireShaman
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Attack __instance, Vector3 spawnPoint, ref Vector3 aimDir)
        {
            try { FireShaman.Aim(__instance, spawnPoint, ref aimDir); }
            catch (Exception e) { FirstN.Log("fs_aim_err", 3, FireShaman.Tag + "狙いで例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Attack), "OnAttackTrigger")]
    public static class Attack_OnAttackTrigger_FireShaman
    {
        private static readonly AccessTools.FieldRef<Attack, ItemDrop.ItemData> _w = AccessTools.FieldRefAccess<Attack, ItemDrop.ItemData>("m_weapon");
        private static readonly AccessTools.FieldRef<Attack, Humanoid> _c = AccessTools.FieldRefAccess<Attack, Humanoid>("m_character");

        private static void Postfix(Attack __instance)
        {
            try { FireShaman.OnTrigger(_c(__instance), _w(__instance)); }
            catch (Exception e) { FirstN.Log("fs_trig_err", 3, FireShaman.Tag + "当たりの合図で例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Attack), nameof(Attack.Start))]
    public static class Attack_Start_FireShaman
    {
        private static void Postfix(Attack __instance, bool __result, Humanoid character, ItemDrop.ItemData weapon)
        {
            if (!__result) return;
            try { FireShaman.OnAttackStart(character, weapon); }
            catch (Exception e) { FirstN.Log("fs_start_err", 3, FireShaman.Tag + "攻撃の始めで例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.CanUseAttack))]
    public static class BaseAI_CanUseAttack_FireShamanClose
    {
        private static void Postfix(BaseAI __instance, ItemDrop.ItemData item, ref bool __result)
        {
            try { if (__result && FireShamanConfig.On() && FireShaman.CloseOnlyBlocked(__instance, item)) __result = false; }
            catch (Exception e) { FirstN.Log("fs_close_err", 3, FireShaman.Tag + "近くだけの技の門で例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(MonsterAI), "UpdateAI")]
    public static class MonsterAI_UpdateAI_FireShaman
    {
        private static void Postfix(MonsterAI __instance)
        {
            try { if (FireShamanConfig.On()) FireShaman.Update(__instance); }
            catch (Exception e) { FirstN.Log("fs_upd_err", 3, FireShaman.Tag + "毎コマの処理で例外: " + e.Message); }
        }
    }

    /// <summary>
    /// 火のシャーマンの湧く確率を下げる（2026-12-05 作者「火のドワーフシャーマンの遭遇率をめっちゃ下げよう。」→ 選択式「今の1/5」）。
    /// 湧きの決まりは Therzie Wizardry の dll の中（WizardryPlugin: 黒い森・昼 800 秒ごと 16%・夜 600 秒ごと 22%・最大1）で、
    /// cfg の [Greydwarf Mage] Spawn = Default では値を変えられない。Wizardry は SpawnSystem.Awake のたびに自分の湧きの値を書き戻すので、
    /// 灰色熊の湧き（SpawnBoost）と同じく、一覧を回す間だけ確率を掛けて、回し終えたら戻す（値を持ち越さない）。
    /// 湧きの抽選はゾーンの持ち主の機械で回るので、倍率はサーバーの値（fsSpawn）を使う。
    /// </summary>
    internal static class FireShamanSpawn
    {
        internal struct Saved { public SpawnSystem.SpawnData sd; public float chance; }

        /// <summary>creature の湧きの確率に scale を掛ける（同じ湧きは1回だけ）。掛けた本数を返す。</summary>
        internal static int Scale(List<SpawnSystem.SpawnData> spawners, string creature, float scale, List<Saved> saved)
        {
            if (spawners == null || saved == null || string.IsNullOrEmpty(creature)) return 0;
            scale = Mathf.Clamp01(scale);
            if (Mathf.Approximately(scale, 1f)) return 0;
            int n = 0;
            foreach (SpawnSystem.SpawnData sd in spawners)
            {
                if (sd == null || sd.m_prefab == null || sd.m_prefab.name != creature) continue;
                bool already = false;
                foreach (Saved s in saved) if (ReferenceEquals(s.sd, sd)) { already = true; break; }
                if (already) continue;
                saved.Add(new Saved { sd = sd, chance = sd.m_spawnChance });
                sd.m_spawnChance *= scale;
                n++;
            }
            return n;
        }

        internal static void Restore(List<Saved> saved)
        {
            if (saved == null) return;
            for (int k = saved.Count - 1; k >= 0; k--) if (saved[k].sd != null) saved[k].sd.m_spawnChance = saved[k].chance;
            saved.Clear();
        }
    }

    [HarmonyPatch(typeof(SpawnSystem), "UpdateSpawnList")]
    public static class FireShamanSpawn_UpdateSpawnList
    {
        [ThreadStatic] private static List<FireShamanSpawn.Saved> _saved;

        private static void Prefix(List<SpawnSystem.SpawnData> spawners, bool eventSpawners)
        {
            if (_saved == null) _saved = new List<FireShamanSpawn.Saved>();
            FireShamanSpawn.Restore(_saved);
            if (eventSpawners || spawners == null || FireShamanConfig.SpawnScale == null) return;
            try
            {
                float scale = FireShamanConfig.F("fsSpawn", FireShamanConfig.SpawnScale);
                if (FireShamanSpawn.Scale(spawners, FireShamanConfig.Creature.Value, scale, _saved) > 0)
                    FirstN.Log("fs_spawn", 1, FireShaman.Tag + $"FIRESHAMAN_SPAWN_SCALED 湧く確率を x{ServerConfig.Num(scale)}（{_saved.Count} 本）");
            }
            catch (Exception e) { FireShamanSpawn.Restore(_saved); FirstN.Log("fs_spawn_err", 3, FireShaman.Tag + "湧きを下げる途中で落ちた（元のまま）: " + e.Message); }
        }

        private static Exception Finalizer(Exception __exception)
        {
            FireShamanSpawn.Restore(_saved);
            return __exception;
        }
    }
}
