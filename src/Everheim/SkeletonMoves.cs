using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 320_SkeletonMoves — ダンジョンの中の骸骨（剣の骸骨 `Skeleton`）に、読み合いの要る技を3本足す（PoC・2026-11-23）。
    ///
    /// 作者の言葉:「敵のモーション的強さもちょっと気になる。中の骸骨のモーションを増やしたい。」
    ///
    /// 🔴 骸骨のアニメーター（Skeleton_animator）には、剣の骸骨が使わない攻撃のステートが入口（AnyState のトリガー）つきで眠っている
    ///    （`docs/research/prefabs/creatures_20261119/Skeleton.anim.txt`）:
    ///      attack_mace（Skeleton_mace 1.33秒・Hit 0.86s）… バニラでは毒の骸骨のメイス用
    ///      attack_fire（Skeleton Fire Attack 2.83秒・Hit 1.50s）… 剣の骸骨は使わない
    ///    だから新しいクリップを焼かず、剣（skeleton_sword）を写した攻撃のアイテムの m_attackAnimation をこれらへ向けるだけで鳴る。
    ///
    /// | 技 | 流用する動き | 読み合い（何を読ませるか） |
    /// |---|---|---|
    /// | 溜め叩き `Everheim_Skeleton_Smash` | attack_mace | **時間**: 振りかぶった所で止まり（溜め）、一気に振り下ろす。早く避けると溜めの後に当たる |
    /// | 踏み込み斬り `Everheim_Skeleton_Lunge` | attack_axe（ふだんの横斬り） | **距離**: 剣の届かない 3.5〜7m から、振りの間に相手の手前まで滑り込んで斬る。下がるだけでは逃げられない |
    /// | 骨嵐 `Everheim_Skeleton_Whirl` | attack_fire | **位置**: 長い溜めの後、自分の周り（全周）を薙ぐ。背中に回り込んでも当たる。溜めの間に離れれば空振り＝後隙を叩ける |
    ///
    /// 解禁の条件（暴発させない）: 星の数が MinStars 以上の骸骨だけ（BaseAI.CanUseAttack の後置き）。DungeonOnly なら、さらにダンジョンの中だけ
    /// （SharedData.m_aiInDungeonOnly＝バニラの判定）。今の Everheim はダンジョンの敵を星1以上にしている（56_DungeonEnemies の MinStars）ので、
    /// 既定ではダンジョンの剣の骸骨は全員が溜め叩きと踏み込み斬りを、星2以上は骨嵐も使う。地上の星0の骸骨はバニラのまま。
    ///
    /// 検証用（既定は無効）: OnlyMove（その技だけ使わせる）・ForceMelee（弓の骸骨にも剣を持たせる＝戦わせる検査で弓を引かないように）。
    /// </summary>
    internal static class SkeletonMovesConfig
    {
        public const string Section = "320_SkeletonMoves";

        public static ConfigEntry<bool> Enabled, DungeonOnly, Smash, Lunge, Whirl, ForceMelee;
        public static ConfigEntry<string> Creatures, OnlyMove;
        public static ConfigEntry<int> SmashStars, LungeStars, WhirlStars;
        public static ConfigEntry<float> SmashInterval, SmashHold, SmashHoldAt, SmashSwing, SmashRecover, SmashDamage, SmashPush;
        public static ConfigEntry<float> LungeInterval, LungeMin, LungeMax, LungeSpeedMax, LungeFrom, LungeTo, LungeStop, LungeDamage;
        public static ConfigEntry<float> WhirlInterval, WhirlRadius, WhirlWindup, WhirlRecover, WhirlDamage, WhirlPush;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true, "true で骸骨に技を3本（溜め叩き・踏み込み斬り・骨嵐）足す。false で何も足さない。起動し直しで効く。PoC（2026-11-23・本流に入れていない）。");
            Creatures = config.Bind(Section, "Creatures", "Skeleton", "技を足す骸骨（ゲーム内部の名前・カンマ区切り）。剣（skeleton_sword）を持った個体だけが使う。");
            DungeonOnly = config.Bind(Section, "DungeonOnly", true, "true ならダンジョンの中（バニラの InInterior）でだけ使う。");

            Smash = config.Bind(Section, "Smash", true, "① 溜め叩き（振りかぶって止まり、一気に振り下ろす）を足す。");
            SmashStars = config.Bind(Section, "SmashStars", 1, new ConfigDescription("溜め叩きを使う最小の星の数（0＝星なしでも使う）。", new AcceptableValueRange<int>(0, 10)));
            SmashInterval = config.Bind(Section, "SmashInterval", 8f, new ConfigDescription("溜め叩きを使う間隔（秒）。", new AcceptableValueRange<float>(1f, 120f)));
            SmashHoldAt = config.Bind(Section, "SmashHoldAt", 0.42f, new ConfigDescription("溜めに入るクリップの時刻（秒・Skeleton_mace は 1.33秒で、振り下ろしの始まり TrailOn が 0.62・当たり Hit が 0.86）。", new AcceptableValueRange<float>(0f, 0.8f)));
            SmashHold = config.Bind(Section, "SmashHold", 0.22f, new ConfigDescription("溜めの間のアニメの速さ（小さいほど長く止まる。0.22 で約0.9秒）。", new AcceptableValueRange<float>(0.05f, 2f)));
            SmashSwing = config.Bind(Section, "SmashSwing", 1.5f, new ConfigDescription("振り下ろし（TrailOn→当たり）のアニメの速さ。", new AcceptableValueRange<float>(0.1f, 3f)));
            SmashRecover = config.Bind(Section, "SmashRecover", 0.7f, new ConfigDescription("当たりの後のアニメの速さ（小さいほど後隙が長い）。", new AcceptableValueRange<float>(0.1f, 2f)));
            SmashDamage = config.Bind(Section, "SmashDamage", 1f, new ConfigDescription("剣の攻撃に対するダメージの倍率（2026-11-23 作者「ステータスの強さが変わってない？元に戻していいよ」で 1.6→1＝剣と同じ）。", new AcceptableValueRange<float>(0.1f, 5f)));
            SmashPush = config.Bind(Section, "SmashPush", 1f, new ConfigDescription("剣の押し出しに対する倍率（2026-11-23 2→1）。", new AcceptableValueRange<float>(0f, 10f)));

            Lunge = config.Bind(Section, "Lunge", true, "② 踏み込み斬り（離れた所から滑り込んで斬る）を足す。");
            LungeStars = config.Bind(Section, "LungeStars", 1, new ConfigDescription("踏み込み斬りを使う最小の星の数。", new AcceptableValueRange<int>(0, 10)));
            LungeInterval = config.Bind(Section, "LungeInterval", 9f, new ConfigDescription("踏み込み斬りを使う間隔（秒）。", new AcceptableValueRange<float>(1f, 120f)));
            LungeMin = config.Bind(Section, "LungeMin", 3.5f, new ConfigDescription("踏み込み斬りを始める最も近い距離（m・相手の体の半径を引いた距離）。", new AcceptableValueRange<float>(0f, 20f)));
            LungeMax = config.Bind(Section, "LungeMax", 7f, new ConfigDescription("踏み込み斬りを始める最も遠い距離（m）。", new AcceptableValueRange<float>(1f, 20f)));
            LungeFrom = config.Bind(Section, "LungeFrom", 0.25f, new ConfigDescription("技を始めてから滑り始めるまで（秒・実時間）。attack_axe の当たりは約0.79秒。", new AcceptableValueRange<float>(0f, 2f)));
            LungeTo = config.Bind(Section, "LungeTo", 0.75f, new ConfigDescription("滑り終える時刻（秒・実時間）。", new AcceptableValueRange<float>(0.05f, 3f)));
            LungeStop = config.Bind(Section, "LungeStop", 1.3f, new ConfigDescription("相手の手前どこで止まるか（m・相手の中心から）。", new AcceptableValueRange<float>(0.3f, 5f)));
            LungeSpeedMax = config.Bind(Section, "LungeSpeedMax", 18f, new ConfigDescription("滑る速さの上限（m/秒）。", new AcceptableValueRange<float>(1f, 40f)));
            LungeDamage = config.Bind(Section, "LungeDamage", 1f, new ConfigDescription("剣の攻撃に対するダメージの倍率（2026-11-23 1.2→1）。", new AcceptableValueRange<float>(0.1f, 5f)));

            Whirl = config.Bind(Section, "Whirl", true, "③ 骨嵐（長い溜めの後、自分の周りを全周で薙ぐ）を足す。");
            WhirlStars = config.Bind(Section, "WhirlStars", 2, new ConfigDescription("骨嵐を使う最小の星の数（既定 2＝深い層の骸骨だけ）。", new AcceptableValueRange<int>(0, 10)));
            WhirlInterval = config.Bind(Section, "WhirlInterval", 12f, new ConfigDescription("骨嵐を使う間隔（秒）。", new AcceptableValueRange<float>(1f, 120f)));
            WhirlRadius = config.Bind(Section, "WhirlRadius", 3.2f, new ConfigDescription("骨嵐の当たりの半径（m・自分が中心）。", new AcceptableValueRange<float>(1f, 10f)));
            WhirlWindup = config.Bind(Section, "WhirlWindup", 0.85f, new ConfigDescription("骨嵐の溜め（当たりまで）のアニメの速さ（0.85 で溜め 約1.8秒）。", new AcceptableValueRange<float>(0.1f, 2f)));
            WhirlRecover = config.Bind(Section, "WhirlRecover", 0.75f, new ConfigDescription("骨嵐の当たりの後のアニメの速さ。", new AcceptableValueRange<float>(0.1f, 2f)));
            WhirlDamage = config.Bind(Section, "WhirlDamage", 1f, new ConfigDescription("剣の攻撃に対するダメージの倍率（2026-11-23 1.3→1）。", new AcceptableValueRange<float>(0.1f, 5f)));
            WhirlPush = config.Bind(Section, "WhirlPush", 1f, new ConfigDescription("剣の押し出しに対する倍率（2026-11-23 3→1）。", new AcceptableValueRange<float>(0f, 10f)));

            // 2026-11-23 作者「骸骨なんか強くね？モーションの強さじゃなくてステータスの強さが変わってない？元に戻していいよ。もーしょんは増やしていこう。」
            //   技の品の数値（ダメージ・押し出しの倍率）を剣と同じに戻す。cfg に前の既定が残っていれば直す（手で変えた値には触らない）
            if (Mathf.Approximately(SmashDamage.Value, 1.6f)) SmashDamage.Value = 1f;
            if (Mathf.Approximately(SmashPush.Value, 2f)) SmashPush.Value = 1f;
            if (Mathf.Approximately(LungeDamage.Value, 1.2f)) LungeDamage.Value = 1f;
            if (Mathf.Approximately(WhirlDamage.Value, 1.3f)) WhirlDamage.Value = 1f;
            if (Mathf.Approximately(WhirlPush.Value, 3f)) WhirlPush.Value = 1f;

            OnlyMove = config.Bind(Section, "OnlyMove", "", "🔴 検証用。攻撃のアイテム名（例 Everheim_Skeleton_Lunge）を書くと、骸骨はその技とふだんの剣しか使わない。空ならふだんどおり。");
            ForceMelee = config.Bind(Section, "ForceMelee", false, "🔴 検証用。true で弓の骸骨にも剣を持たせる（戦わせる検査で弓の個体を引いたとき用）。");
        }
    }

    internal static class SkeletonMoves
    {
        public const string Tag = "[Everheim/骸骨の技] ";
        public const string Sword = "skeleton_sword";
        public const string Bow = "skeleton_bow";
        public const string SmashName = "Everheim_Skeleton_Smash";
        public const string LungeName = "Everheim_Skeleton_Lunge";
        public const string WhirlName = "Everheim_Skeleton_Whirl";
        public const string JaSmash = "溜め叩き";
        public const string JaLunge = "踏み込み斬り";
        public const string JaWhirl = "骨嵐";

        private static readonly List<GameObject> _made = new List<GameObject>();
        private static readonly HashSet<string> _creatures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static bool _built;

        // ---------------------------------------------------------------- 組み立て

        public static void Build(ZNetScene scene)
        {
            if (scene == null || !SkeletonMovesConfig.Enabled.Value) return;
            _creatures.Clear();
            foreach (string s in SkeletonMovesConfig.Creatures.Value.Split(','))
                if (s.Trim().Length > 0) _creatures.Add(s.Trim());

            if (!_built)
            {
                GameObject sword = scene.GetPrefab(Sword);
                if (sword == null) { Plugin.Log.LogWarning(Tag + Sword + " が見つからないので技を作れない。"); return; }
                _built = true;
                var log = new List<string>();
                if (SkeletonMovesConfig.Smash.Value) log.Add(MakeSmash(sword));
                if (SkeletonMovesConfig.Lunge.Value) log.Add(MakeLunge(sword));
                if (SkeletonMovesConfig.Whirl.Value) log.Add(MakeWhirl(sword));
                Plugin.Log.LogInfo(Tag + "技を作った: " + (log.Count > 0 ? string.Join(" / ", log.ToArray()) : "なし") +
                                   $"（対象 {SkeletonMovesConfig.Creatures.Value}・ダンジョンだけ={SkeletonMovesConfig.DungeonOnly.Value}" +
                                   $"・OnlyMove={(SkeletonMovesConfig.OnlyMove.Value.Length > 0 ? SkeletonMovesConfig.OnlyMove.Value : "-")}）");
            }
            foreach (GameObject g in _made) Register(scene, g);
            // 骸骨の prefab の既定の持ち物にも載せる（録画の道具・Combo.Equip は m_defaultItems から技を名前で探す）。弓の個体からは Give で外す
            foreach (string c in _creatures)
            {
                Humanoid hum = scene.GetPrefab(c) != null ? scene.GetPrefab(c).GetComponent<Humanoid>() : null;
                if (hum == null) { Plugin.Log.LogWarning(Tag + c + " が見つからない（Humanoid が無い）。"); continue; }
                foreach (GameObject g in _made) BossFights.Append(hum, g);
            }
        }

        private static GameObject CloneSword(GameObject sword, string name, string ja, string anim, out ItemDrop.ItemData.SharedData sh)
        {
            GameObject clone = BossFights.Clone(sword, name);
            ItemDrop d = clone.GetComponent<ItemDrop>();
            sh = (ItemDrop.ItemData.SharedData)AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(d.m_itemData.m_shared, null);
            sh.m_attack = sh.m_attack.Clone();
            sh.m_secondaryAttack = sh.m_secondaryAttack != null ? sh.m_secondaryAttack.Clone() : null;
            d.m_itemData.m_shared = sh;
            sh.m_name = ja;                         // `$` の無い名前は Localize がそのまま返す（録画の札にも出る）
            sh.m_attack.m_attackAnimation = anim;
            sh.m_aiPrioritized = false;
            sh.m_aiInDungeonOnly = SkeletonMovesConfig.DungeonOnly.Value;
            sh.m_aiTargetType = ItemDrop.ItemData.AiTarget.Enemy;
            _made.Add(clone);
            return clone;
        }

        /// <summary>① 溜め叩き: メイスの振り下ろし（attack_mace）を剣で。溜めで止まる速さの形は ApplySpeed。</summary>
        private static string MakeSmash(GameObject sword)
        {
            CloneSword(sword, SmashName, JaSmash, "attack_mace", out var sh);
            Attack a = sh.m_attack;
            sh.m_damages.Modify(SkeletonMovesConfig.SmashDamage.Value);
            sh.m_attackForce *= SkeletonMovesConfig.SmashPush.Value;
            a.m_attackAngle = Mathf.Min(a.m_attackAngle, 60f);   // 正面へ振り下ろす（横には薄い）
            a.m_speedFactor = 0f;                                 // 溜めの間に歩かない
            a.m_speedFactorRotation = 0.35f;                      // 溜めの間は少しだけ相手へ向き直る（真横へ抜ければ外れる）
            sh.m_aiAttackInterval = SkeletonMovesConfig.SmashInterval.Value;
            sh.m_aiAttackRange = Mathf.Max(1.5f, sh.m_aiAttackRange);
            sh.m_aiAttackRangeMin = 0f;
            sh.m_aiAttackMaxAngle = 20f;
            return $"{JaSmash}（attack_mace・{Dmg(sh)}・押し {N(sh.m_attackForce)}・射程 {N(sh.m_aiAttackRange)}m・間隔 {N(sh.m_aiAttackInterval)}s・星{SkeletonMovesConfig.SmashStars.Value}以上）";
        }

        /// <summary>② 踏み込み斬り: ふだんの横斬り（attack_axe）を 3.5〜7m から始め、振りの間に相手の手前まで滑らせる（Dash）。</summary>
        private static string MakeLunge(GameObject sword)
        {
            CloneSword(sword, LungeName, JaLunge, "attack_axe", out var sh);
            Attack a = sh.m_attack;
            sh.m_damages.Modify(SkeletonMovesConfig.LungeDamage.Value);
            a.m_speedFactor = 0f;              // 歩きは止め、滑りは Dash が速さを直に入れる
            a.m_speedFactorRotation = 0.6f;    // 滑り込みながら相手へ向く
            a.m_attackRange = Mathf.Max(a.m_attackRange, 2.2f);
            sh.m_aiAttackInterval = SkeletonMovesConfig.LungeInterval.Value;
            sh.m_aiAttackRange = SkeletonMovesConfig.LungeMax.Value;
            sh.m_aiAttackRangeMin = SkeletonMovesConfig.LungeMin.Value;
            sh.m_aiAttackMaxAngle = 15f;
            return $"{JaLunge}（attack_axe・{Dmg(sh)}・{N(sh.m_aiAttackRangeMin)}〜{N(sh.m_aiAttackRange)}m から滑る・間隔 {N(sh.m_aiAttackInterval)}s・星{SkeletonMovesConfig.LungeStars.Value}以上）";
        }

        /// <summary>③ 骨嵐: 眠っている attack_fire の動きで、自分を中心に全周を薙ぐ（AttackType.Area・球の中心を自分に置く）。</summary>
        private static string MakeWhirl(GameObject sword)
        {
            CloneSword(sword, WhirlName, JaWhirl, "attack_fire", out var sh);
            Attack a = sh.m_attack;
            sh.m_damages.Modify(SkeletonMovesConfig.WhirlDamage.Value);
            sh.m_attackForce *= SkeletonMovesConfig.WhirlPush.Value;
            // 球の中心 = 攻撃の原点 + 上×高さ + 前×m_attackRange + 右×m_attackOffset（Attack.DoAreaAttack・ヤグルスの焔の環と同じ）
            a.m_attackType = Attack.AttackType.Area;
            a.m_attackRange = 0f;
            a.m_attackOffset = 0f;
            a.m_attackHeight = 0.8f;
            a.m_attackRayWidth = SkeletonMovesConfig.WhirlRadius.Value;
            a.m_speedFactor = 0f;
            a.m_speedFactorRotation = 0f;
            sh.m_aiAttackInterval = SkeletonMovesConfig.WhirlInterval.Value;
            // 🔴 始める距離は半径より内側に（ヤグルスの焔の環で、半径の外から始めて空振りが続いた・[V-345]）
            sh.m_aiAttackRange = Mathf.Max(1f, SkeletonMovesConfig.WhirlRadius.Value - 1.2f);
            sh.m_aiAttackRangeMin = 0f;
            sh.m_aiAttackMaxAngle = 180f;     // 背中・横の相手にも出す
            return $"{JaWhirl}（attack_fire・全周 半径 {N(a.m_attackRayWidth)}m・{Dmg(sh)}・押し {N(sh.m_attackForce)}・射程 {N(sh.m_aiAttackRange)}m・間隔 {N(sh.m_aiAttackInterval)}s・星{SkeletonMovesConfig.WhirlStars.Value}以上）";
        }

        /// <summary>ObjectDB（名前とハッシュの両方）と ZNetScene へ入れる。ハッシュ表に無いと、持ち替えたとき VisEquipment が剣を描けない。</summary>
        private static void Register(ZNetScene scene, GameObject go)
        {
            BossFights.RegisterInObjectDB(go);
            ObjectDB db = ObjectDB.instance;
            if (db != null)
            {
                var byHash = AccessTools.FieldRefAccess<ObjectDB, Dictionary<int, GameObject>>("m_itemByHash")(db);
                if (byHash != null) byHash[go.name.GetStableHashCode()] = go;
            }
            if (go.GetComponent<ZNetView>() == null) return;
            if (scene.m_prefabs != null && !scene.m_prefabs.Contains(go)) scene.m_prefabs.Add(go);
            var named = AccessTools.FieldRefAccess<ZNetScene, Dictionary<int, GameObject>>("m_namedPrefabs")(scene);
            if (named != null) named[go.name.GetStableHashCode()] = go;
        }

        // ---------------------------------------------------------------- 持たせる（Humanoid.GiveDefaultItems の後）

        internal static bool IsTarget(Character c) => c != null && _creatures.Contains(Utils.GetPrefabName(c.gameObject));

        internal static void Give(Humanoid h)
        {
            if (!SkeletonMovesConfig.Enabled.Value || _made.Count == 0 || !IsTarget(h)) return;
            Inventory inv = h.GetInventory();
            if (inv == null) return;
            ItemDrop.ItemData bow = Find(inv, Bow);
            if (bow != null && SkeletonMovesConfig.ForceMelee.Value)
            {
                inv.RemoveItem(bow);
                GameObject sword = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(Sword) : null;
                if (sword != null) h.PickupPrefab(sword, 0, false);
            }
            if (Find(inv, Sword) == null)
            {
                // 弓の骸骨: 既定の持ち物で入った技を外す（弓を引きながら剣の技は出さない）
                foreach (GameObject g in _made) { ItemDrop.ItemData it = Find(inv, g.name); if (it != null) inv.RemoveItem(it); }
                return;
            }
            int n = 0;
            foreach (GameObject g in _made)
                if (Find(inv, g.name) != null || h.PickupPrefab(g, 0, false) != null) n++;
            FirstN.Log("skel.give", 5, Tag + $"{h.name} に技を {n} 本持たせた（星 {h.GetLevel() - 1}）");
        }

        /// <summary>持ち物から prefab の品を探す。🔴 m_dropPrefab では見分けない（複製の検査で空か EpicLoot の身代わりで、全部外れた・2026-11-23）。
        /// 共有データの名前（剣・弓は `$item_…`、技は和名）で比べる。</summary>
        private static ItemDrop.ItemData Find(Inventory inv, string prefab)
        {
            string shared = SharedName(prefab);
            if (shared == null) return null;
            foreach (ItemDrop.ItemData it in inv.GetAllItems())
                if (it.m_shared != null && it.m_shared.m_name == shared) return it;
            return null;
        }

        private static readonly Dictionary<string, string> _sharedNames = new Dictionary<string, string>();

        private static string SharedName(string prefab)
        {
            if (_sharedNames.TryGetValue(prefab, out string n)) return n;
            GameObject go = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(prefab) : null;
            ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
            n = d != null && d.m_itemData != null && d.m_itemData.m_shared != null ? d.m_itemData.m_shared.m_name : null;
            if (n != null) _sharedNames[prefab] = n;
            return n;
        }

        /// <summary>技の品なら prefab 名（Everheim_Skeleton_…）、それ以外は空。</summary>
        private static string NameOf(ItemDrop.ItemData it)
        {
            string n = it != null && it.m_shared != null ? it.m_shared.m_name : null;
            if (n == JaSmash) return SmashName;
            if (n == JaLunge) return LungeName;
            if (n == JaWhirl) return WhirlName;
            return "";
        }

        // ---------------------------------------------------------------- 使ってよいか（BaseAI.CanUseAttack の後）

        internal static bool Allowed(Character ch, ItemDrop.ItemData item)
        {
            if (!IsTarget(ch)) return true;
            string n = NameOf(item);
            int need;
            if (n == SmashName) need = SkeletonMovesConfig.SmashStars.Value;
            else if (n == LungeName) need = SkeletonMovesConfig.LungeStars.Value;
            else if (n == WhirlName) need = SkeletonMovesConfig.WhirlStars.Value;
            else return true;   // ふだんの剣・弓
            if (ch.GetLevel() - 1 < need) return false;
            string only = SkeletonMovesConfig.OnlyMove.Value;
            return string.IsNullOrEmpty(only) || string.Equals(n, only, StringComparison.OrdinalIgnoreCase);
        }

        // ---------------------------------------------------------------- 技の間の速さ（持ち主・CharacterAnimEvent.CustomFixedUpdate の後）

        private static readonly AccessTools.FieldRef<CharacterAnimEvent, Character> _evChar = AccessTools.FieldRefAccess<CharacterAnimEvent, Character>("m_character");
        private static readonly AccessTools.FieldRef<CharacterAnimEvent, Animator> _evAnim = AccessTools.FieldRefAccess<CharacterAnimEvent, Animator>("m_animator");
        private static readonly AccessTools.FieldRef<CharacterAnimEvent, ZNetView> _evView = AccessTools.FieldRefAccess<CharacterAnimEvent, ZNetView>("m_nview");
        private static readonly AccessTools.FieldRef<Humanoid, Attack> _curAttack = AccessTools.FieldRefAccess<Humanoid, Attack>("m_currentAttack");
        private static readonly AccessTools.FieldRef<Attack, ItemDrop.ItemData> _atkWeapon = AccessTools.FieldRefAccess<Attack, ItemDrop.ItemData>("m_weapon");

        private static string CurrentMove(Humanoid h)
        {
            // 🔴 InAttack() は見ない。技を始めた直後（StartAttack の後置き）にはまだ偽を返し、踏み込みが1回も記録されなかった（2026-11-23 の検査3回目）
            if (h == null) return "";
            Attack a = _curAttack(h);
            return a != null && !a.IsDone() ? NameOf(_atkWeapon(a)) : "";
        }

        internal static void ApplySpeed(CharacterAnimEvent ev)
        {
            Humanoid h = _evChar(ev) as Humanoid;
            if (!IsTarget(h)) return;
            string move = CurrentMove(h);
            if (move != SmashName && move != WhirlName) return;
            ZNetView nv = _evView(ev);
            if (nv == null || !nv.IsValid() || !nv.IsOwner()) return;
            Animator an = _evAnim(ev);
            if (an == null || an.speed < 0.01f) return;   // 当たりの一瞬止め（FreezeFrame）の間は触らない
            AnimatorClipInfo[] ci = an.GetCurrentAnimatorClipInfo(0);
            if (ci.Length == 0 || ci[0].clip == null) return;
            AnimationClip clip = ci[0].clip;
            float t = (an.GetCurrentAnimatorStateInfo(0).normalizedTime % 1f) * clip.length;
            float speed;
            if (move == SmashName)
            {
                if (clip.name != "Skeleton_mace") return;
                // 振りかぶり（ふつう）→ 溜め（止まる）→ 振り下ろし（速い）→ 後隙（遅い）。時刻は Skeleton.anim.txt の合図から
                if (t < SkeletonMovesConfig.SmashHoldAt.Value) speed = 1f;
                else if (t < 0.6157f) speed = SkeletonMovesConfig.SmashHold.Value;
                else if (t < 0.8589f) speed = SkeletonMovesConfig.SmashSwing.Value;
                else speed = SkeletonMovesConfig.SmashRecover.Value;
            }
            else
            {
                if (clip.name != "Skeleton Fire Attack") return;
                speed = t < 1.501f ? SkeletonMovesConfig.WhirlWindup.Value : SkeletonMovesConfig.WhirlRecover.Value;
            }
            if (!Mathf.Approximately(an.speed, speed)) an.speed = speed;
        }

        // ---------------------------------------------------------------- 踏み込み（持ち主・Humanoid.StartAttack の後で記録、CustomFixedUpdate の後で速さを入れる）

        private sealed class Dash
        {
            public float T0;
            public Character Target;
            public Vector3 Goal;
            public float Speed;
            public bool Logged;
        }

        private static readonly Dictionary<Humanoid, Dash> _dashes = new Dictionary<Humanoid, Dash>();

        internal static void OnStartAttack(Humanoid h, Character target)
        {
            if (!IsTarget(h)) return;
            string move = CurrentMove(h);
            if (move.Length > 0 && move.StartsWith("Everheim_Skeleton_", StringComparison.Ordinal))
                FirstN.Log("skel.start." + move, 20, Tag + $"{h.name}（星 {h.GetLevel() - 1}）が {move} を始めた（相手まで {N(target != null ? Flat(target.transform.position - h.transform.position) : -1f)}m）");
            if (move != LungeName) { _dashes.Remove(h); return; }
            if (target == null) return;
            float dist = Flat(target.transform.position - h.transform.position);
            float run = Mathf.Max(0f, dist - SkeletonMovesConfig.LungeStop.Value);
            float dur = Mathf.Max(0.05f, SkeletonMovesConfig.LungeTo.Value - SkeletonMovesConfig.LungeFrom.Value);
            _dashes[h] = new Dash { T0 = Time.time, Target = target, Speed = Mathf.Min(run / dur, SkeletonMovesConfig.LungeSpeedMax.Value) };
        }

        internal static void ApplyDash(Humanoid h)
        {
            if (_dashes.Count == 0 || !_dashes.TryGetValue(h, out Dash d)) return;
            ZNetView nv = h.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid() || !nv.IsOwner() || CurrentMove(h) != LungeName || h.IsStaggering())
            {
                _dashes.Remove(h);
                return;
            }
            float e = Time.time - d.T0;
            if (e < SkeletonMovesConfig.LungeFrom.Value) return;
            if (e > SkeletonMovesConfig.LungeTo.Value || d.Target == null)
            {
                if (!d.Logged && d.Target != null)
                    FirstN.Log("skel.dash", 20, Tag + $"{h.name} の踏み込みが終わった（相手まで {N(Flat(d.Target.transform.position - h.transform.position))}m・速さ {N(d.Speed)}m/秒）");
                d.Logged = true;
                _dashes.Remove(h);
                return;
            }
            Vector3 to = d.Target.transform.position - h.transform.position;
            to.y = 0f;
            float left = to.magnitude - SkeletonMovesConfig.LungeStop.Value;
            if (left <= 0f) return;   // もう手前まで来た
            Rigidbody rb = h.GetComponent<Rigidbody>();
            if (rb == null) return;
            // 🔴 始めに決めた速さを入れ続けるだけでは、7m から約3m しか進まなかった（2026-11-23 の検査4回目・地面との摩擦と本体の歩きの計算で削られる）。
            //    毎コマ「残りの距離 ÷ 残りの時間」で入れ直し、滑り終わる時刻に相手の手前へ着くようにする
            float remain = Mathf.Max(0.06f, SkeletonMovesConfig.LungeTo.Value - e);
            d.Speed = Mathf.Min(left / remain, SkeletonMovesConfig.LungeSpeedMax.Value);
            // 🔴 速さ（rb.velocity）を入れる形では、18m/秒を入れ続けても進みが半分ほどで、相手の 1.8〜3.4m 手前で止まり当たり 0 だった（検査5回目）。
            //    位置を直に動かす（MovePosition・1コマ分を残りの距離で頭打ち）。⚠ この形は複製で試していない（2026-11-23・PoC の残り）
            float step = Mathf.Min(left, d.Speed * Time.fixedDeltaTime);
            rb.MovePosition(rb.position + to.normalized * step);
            rb.velocity = new Vector3(0f, rb.velocity.y, 0f);
        }

        private static float Flat(Vector3 v) { v.y = 0f; return v.magnitude; }

        // ---------------------------------------------------------------- 能力値を数えて出す（E2E・コンソール everheim_creature <prefab> [半径]）

        private static bool _cmd;
        internal static Character HitWatch;
        internal static int HitCount;
        [ThreadStatic] private static float _hp0;

        internal static void BeforeHit(Character c) { if (c != null && c == HitWatch) _hp0 = c.GetHealth(); }

        internal static void AfterHit(Character c, HitData hit)
        {
            if (c == null || c != HitWatch || hit == null || HitCount >= 12) return;
            Character a = hit.GetAttacker();
            if (a == null || !IsTarget(a)) return;
            HitCount++;
            Plugin.Log.LogInfo(Tag + $"能力値: 星{a.GetLevel() - 1}の {Utils.GetPrefabName(a.gameObject)} の当たり {HitCount}: {c.m_name} が受けた {N(Mathf.Max(0f, _hp0 - c.GetHealth()))}（当たりの値 斬{N(hit.m_damage.m_slash)}・打{N(hit.m_damage.m_blunt)}・刺{N(hit.m_damage.m_pierce)}・合計 {N(hit.GetTotalDamage())}）");
        }

        internal static void InstallCommand()
        {
            if (_cmd) return;
            _cmd = true;
            new Terminal.ConsoleCommand("everheim_creature", "<prefab> [半径] 近くのその生き物の体力・星・持ち物のダメージ・速さを、prefab の元の値と並べてログへ（骸骨の能力値の確かめ）", args =>
            {
                if (args.Length > 1 && args[1] == "hits")
                {
                    // everheim_creature hits <的の prefab> : 近くの的を飼いならしにして、骸骨から受けたダメージを1回ずつログへ（実際の当たりの強さ）
                    string tn = args.Length > 2 ? args[2] : "Troll";
                    if (tn == "off") { if (HitWatch != null) HitWatch.SetTamed(false); HitWatch = null; Plugin.Log.LogInfo(Tag + "能力値: 当たりを数えるのをやめた"); return; }
                    HitWatch = null;
                    foreach (Character c in Character.GetAllCharacters())
                        if (c != null && !c.IsDead() && Utils.GetPrefabName(c.gameObject) == tn) { HitWatch = c; break; }
                    if (HitWatch != null) { HitWatch.SetTamed(true); HitCount = 0; }
                    Plugin.Log.LogInfo(Tag + $"能力値: 当たりを数える的 {tn}（{(HitWatch != null ? "見つけた" : "見つからない")}）");
                    return;
                }
                string want = args.Length > 1 ? args[1] : "Skeleton";
                float r = args.Length > 2 && float.TryParse(args[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float rr) ? rr : 40f;
                // バニラの値（prefab_read.py で読んだ: Skeleton の m_health 40・skeleton_sword の斬り 25）。引数で変えられる
                float vHp = args.Length > 3 && float.TryParse(args[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float a3) ? a3 : 40f;
                float vSlash = args.Length > 4 && float.TryParse(args[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float a4) ? a4 : 25f;
                Player p = Player.m_localPlayer;
                if (p == null) return;
                GameObject pf = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(want) : null;
                Humanoid ph = pf != null ? pf.GetComponent<Humanoid>() : null;
                int n = 0;
                foreach (Character c in Character.GetAllCharacters())
                {
                    if (c == null || c.IsPlayer() || Utils.GetPrefabName(c.gameObject) != want) continue;
                    if (Vector3.Distance(c.transform.position, p.transform.position) > r) continue;
                    n++;
                    int lv = c.GetLevel();
                    var items = new List<string>();
                    Humanoid h = c as Humanoid;
                    GameObject swp = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(Sword) : null;
                    ItemDrop.ItemData.SharedData swS = swp != null && swp.GetComponent<ItemDrop>() != null ? swp.GetComponent<ItemDrop>().m_itemData.m_shared : null;
                    bool sameAll = true;
                    if (h != null && h.GetInventory() != null)
                        foreach (ItemDrop.ItemData it in h.GetInventory().GetAllItems())
                        {
                            ItemDrop.ItemData.SharedData s = it.m_shared;
                            if (s == null) continue;
                            bool melee = s.m_name == JaSmash || s.m_name == JaLunge || s.m_name == JaWhirl || (swS != null && s.m_name == swS.m_name);
                            bool same = !melee || swS == null || (Mathf.Abs(s.m_damages.GetTotalDamage() - swS.m_damages.GetTotalDamage()) < 0.01f && Mathf.Abs(s.m_attackForce - swS.m_attackForce) < 0.01f);
                            if (!same) sameAll = false;
                            items.Add($"{s.m_name}({Dmg(s)}・押し{N(s.m_attackForce)}{(melee ? (same ? "・剣と同じ" : "・剣と違う") : "")})");
                        }
                    // 体力は Everheim の星の式（2026-11-21 作者「HPも2乗で増やしてほしい」＝基礎 × 2^星・40_CreatureLevels.HealthPowerBase）で比べる。
                    // バニラの式（基礎 × 段）は並べて出すだけ（2026-11-24 の E2E で、星3の 320 を「≠バニラの式（160）」と誤って落とした）
                    float vanillaHp = c.GetMaxHealthBase() * lv;
                    float factor = CreatureLevels.HealthFactor(c);
                    float evhHp = c.GetMaxHealthBase() * factor;
                    bool hpOk = Mathf.Abs(c.GetMaxHealth() - evhHp) < 0.5f;
                    string line = Tag + $"能力値 {want}: 星{lv - 1}・体力 {N(c.GetHealth())}/{N(c.GetMaxHealth())}（基礎 {N(c.GetMaxHealthBase())} × 星の倍率 {N(factor)} = {N(evhHp)}・バニラの段の式なら {N(vanillaHp)}）" +
                                  $"・走る {N(c.m_runSpeed)}（prefab {N(ph != null ? ph.m_runSpeed : 0f)}）・歩く {N(c.m_walkSpeed)}（prefab {N(ph != null ? ph.m_walkSpeed : 0f)}）" +
                                  $"・持ち物 {string.Join(" ", items.ToArray())}" +
                                  $"・判定 体力{(hpOk ? "=Everheim の星の式" : "≠Everheim の星の式（" + N(evhHp) + "）")}・剣の技{(sameAll ? "=剣と同じ数値" : "≠剣")}" +
                                  $"・元の体力 {N(c.m_health)}{(Mathf.Abs(c.m_health - vHp) < 0.01f ? "=バニラ" : "≠バニラ")}({N(vHp)})" +
                                  $"・剣の斬り {N(swS != null ? swS.m_damages.m_slash : -1f)}{(swS != null && Mathf.Abs(swS.m_damages.m_slash - vSlash) < 0.01f ? "=バニラ" : "≠バニラ")}({N(vSlash)})";
                    args.Context.AddString(line);
                    Plugin.Log.LogInfo(line);
                }
                GameObject sw = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(Sword) : null;
                ItemDrop sd = sw != null ? sw.GetComponent<ItemDrop>() : null;
                string tail = Tag + $"能力値 {want}: {n} 体・剣の prefab（{Sword}）{(sd != null ? Dmg(sd.m_itemData.m_shared) + "・押し" + N(sd.m_itemData.m_shared.m_attackForce) : "無し")}・技の倍率 溜め叩き x{N(SkeletonMovesConfig.SmashDamage.Value)}/押しx{N(SkeletonMovesConfig.SmashPush.Value)}・踏み込み x{N(SkeletonMovesConfig.LungeDamage.Value)}・骨嵐 x{N(SkeletonMovesConfig.WhirlDamage.Value)}/押しx{N(SkeletonMovesConfig.WhirlPush.Value)}";
                args.Context.AddString(tail);
                Plugin.Log.LogInfo(tail);
            });
        }

        private static string Dmg(ItemDrop.ItemData.SharedData sh) =>
            $"斬{N(sh.m_damages.m_slash)}・打{N(sh.m_damages.m_blunt)}・刺{N(sh.m_damages.m_pierce)}";

        internal static string N(float f) => f.ToString("0.##", CultureInfo.InvariantCulture);
    }

    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_SkeletonMoves
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ZNetScene __instance)
        {
            try { SkeletonMoves.Build(__instance); SkeletonMoves.InstallCommand(); }
            catch (Exception e) { Plugin.Log.LogWarning(SkeletonMoves.Tag + "組み立てで例外: " + e); }
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.GiveDefaultItems))]
    public static class Humanoid_GiveDefaultItems_SkeletonMoves
    {
        private static void Postfix(Humanoid __instance)
        {
            try { SkeletonMoves.Give(__instance); }
            catch (Exception e) { FirstN.Log("skel.give.err", 3, SkeletonMoves.Tag + "持たせるところで例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(BaseAI), nameof(BaseAI.CanUseAttack))]
    public static class BaseAI_CanUseAttack_SkeletonMoves
    {
        private static void Postfix(Character ___m_character, ItemDrop.ItemData item, ref bool __result)
        {
            if (!__result) return;
            try { if (!SkeletonMoves.Allowed(___m_character, item)) __result = false; }
            catch (Exception e) { FirstN.Log("skel.allow.err", 3, SkeletonMoves.Tag + "使える判定で例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(CharacterAnimEvent), nameof(CharacterAnimEvent.CustomFixedUpdate))]
    public static class CharacterAnimEvent_CustomFixedUpdate_SkeletonMoves
    {
        private static void Postfix(CharacterAnimEvent __instance)
        {
            try { SkeletonMoves.ApplySpeed(__instance); }
            catch (Exception e) { FirstN.Log("skel.speed.err", 3, SkeletonMoves.Tag + "速さで例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.StartAttack))]
    public static class Humanoid_StartAttack_SkeletonMoves
    {
        private static void Postfix(Humanoid __instance, Character target, bool __result)
        {
            if (!__result) return;
            try { SkeletonMoves.OnStartAttack(__instance, target); }
            catch (Exception e) { FirstN.Log("skel.start.err", 3, SkeletonMoves.Tag + "技の始まりで例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.CustomFixedUpdate))]
    public static class Humanoid_CustomFixedUpdate_SkeletonMoves
    {
        private static void Postfix(Humanoid __instance)
        {
            try { SkeletonMoves.ApplyDash(__instance); }
            catch (Exception e) { FirstN.Log("skel.dash.err", 3, SkeletonMoves.Tag + "踏み込みで例外: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.ApplyDamage))]
    public static class Character_ApplyDamage_SkeletonHits
    {
        private static void Prefix(Character __instance) { if (SkeletonMoves.HitWatch != null) SkeletonMoves.BeforeHit(__instance); }
        private static void Postfix(Character __instance, HitData hit)
        {
            if (SkeletonMoves.HitWatch == null) return;
            try { SkeletonMoves.AfterHit(__instance, hit); } catch (Exception e) { FirstN.Log("skel.hits.err", 3, SkeletonMoves.Tag + "当たりを数える所で例外: " + e.Message); }
        }
    }
}
