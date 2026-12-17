using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 死んだあと、どこで生き返るかを選ぶ（節 `113_RespawnChoice`）。墓石の近く／ベッド／犠牲の石。
    ///
    /// 🔵 試作で入れた（枝 poc/deep-dungeon・2026-11-23）: DungeonEntrance と FindLand(…, 入口用の狭い輪)。本流へはまだ入れていない。
    /// 元の注意（2026-11-23 作者「入口でふっかつするするように」・要件 D-13・docs/design/dungeon_spec.md）:
    ///   ダンジョンの中（地上の約5000m上・深層ダンジョンの各階層）で死んだとき、「最後に死んだ周辺」を選んだら
    ///   死んだ場所の周りの陸を探すのではなく、**そのダンジョンの地上の入口**で生き返らせること。
    ///   深層ダンジョンを作るときに、この選択肢を必ず直す（今のままだと空中か中途半端な場所に立つ恐れがある）。
    ///
    /// 作者の言葉（2026-11-14）:
    ///   「ついでに死んだあと、7dtdみたいにリスポーン地点を選べるシステムをEverheimに追加しよう。
    ///     死んだ周辺かベッドの上か犠牲の石という初期リスのどれかを選べるって感じでどう？」
    ///
    /// ── バニラ（assembly_valheim 1.0.21 を ilspycmd で読んだ）──
    ///   Player.OnDeath → Game.RequestRespawn(10f, afterDeath: true) → 10秒後 _RequestRespawn がプレイヤーを消し m_requestRespawn = true
    ///   Game.FixedUpdate → UpdateRespawn → FindSpawnPoint(out point, out usedLogoutPoint, dt) が true を返すまで毎回呼ぶ
    ///   FindSpawnPoint の順: ①ログアウト地点（死んだ後は飛ばす） ②ベッド（HaveCustomSpawnPoint） ③犠牲の石（m_StartLocation のアイコン）
    ///   usedLogoutPoint が false だと m_playerProfile.SetHomePoint(point) する。
    ///   バニラのワールド修飾子にも、生き返る場所を選ぶ機能は無い。
    ///
    /// ── ここでやること ──
    ///   ① 死んだ瞬間（Player.OnDeath の前置き・本人の端末だけ）に死んだ場所を控え、選択画面を出す（10秒の待ちの間に選べる）。
    ///   ② FindSpawnPoint の前置き: 選ぶまでは false を返して待たせる（黒い画面のまま）。
    ///      ベッド → バニラの本体をそのまま走らせる。犠牲の石 → ②を飛ばして③だけ。墓石 → 死んだ場所の周りの陸を探して立たせる。
    ///   ③ 生き返ったら（UpdateRespawn の後置きで m_requestRespawn が false になったら）状態を消す。
    ///
    /// 2026-11-19 作者「死んだ瞬間復活の画面出てるけど、余韻持たせたいから10秒後に画面表示するようにしよう。
    ///   そして、犠牲の石っていう表記だと、あまり詳しくないプレイヤーは死んだときの墓を想像しがちなので、名前を最後に死んだ周辺・ベッドの上・初期リスポーンにしよう。」
    ///   → 選択画面は死んでから ShowDelay 秒（既定 10）たってから出す（バニラの生き返りの待ちも10秒なので、FindSpawnPoint の前置きが出す）。
    ///   → 本文に死んだときの文言をランダムで出し、クリックで会話を進める（DeathLines.cs）。
    ///
    /// 🔴 クライアントだけで閉じる（生き返る位置は本人の端末が決める）。サーバーは Enabled を ServerConfig で配るだけ（rspOn）。
    /// 🔴 画面に説明の文を置かない（上位 CLAUDE.md §作る画面に説明の文を入れない）。ボタンは場所の名前だけ。
    /// </summary>
    internal static class RespawnChoiceConfig
    {
        public const string Section = "113_RespawnChoice";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> NearMin;
        public static ConfigEntry<float> NearMax;
        public static ConfigEntry<float> SearchMax;
        public static ConfigEntry<float> ShowDelay;
        public static ConfigEntry<float> EnemyClear;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "死んだあと、生き返る場所を 墓石の近く／ベッド／犠牲の石 から選ぶ。false ならバニラのまま（ベッド、無ければ犠牲の石）。\n" +
                "サーバーの値が全員に配られる。");
            NearMin = config.Bind(Section, "NearMin", 20f,
                "「墓石」を選んだとき、死んだ場所から最低何 m 離れた所に立たせるか（敵のど真ん中・溶岩・水の中に出ないように）。");
            NearMax = config.Bind(Section, "NearMax", 40f,
                "「墓石」を選んだとき、最初に探す輪の外側（m）。ここで陸が見つからなければ SearchMax まで広げる。");
            SearchMax = config.Bind(Section, "SearchMax", 300f,
                "陸を探す最大の距離（m）。海の真ん中で死んだときなど、ここまでに陸が無ければベッド（無ければ犠牲の石）へ戻す。");

            ShowDelay = config.Bind(Section, "ShowDelay", 10f,
                "死んでから選択画面を出すまでの秒数（余韻）。バニラの生き返りの待ちも10秒。各自の端末の設定。");

            ServerConfig.Register("rspOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("rspMin", () => NearMin.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ServerConfig.Register("rspMax", () => NearMax.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            ServerConfig.Register("rspSearch", () => SearchMax.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));

            // 2026-11-27 友人「近くで復活で敵の真下にリスポーンするの修正してほしい」（長老で12回死んだ日）。
            EnemyClear = config.Bind(Section, "EnemyClear", 30f, new ConfigDescription(
                "「最後に死んだ周辺」で立たせる所の周り何 m に、襲ってくる敵がいたら避けるか（ボスはこの2倍）。0 で見ない。",
                new AcceptableValueRange<float>(0f, 120f)));
            ServerConfig.Register("rspClear", () => EnemyClear.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        public static bool IsOn() => ServerConfig.GetString("rspOn", Enabled.Value ? "1" : "0") == "1";
        public static float Min => ServerConfig.GetFloat("rspMin", NearMin.Value);
        public static float Max => ServerConfig.GetFloat("rspMax", NearMax.Value);
        public static float Search => ServerConfig.GetFloat("rspSearch", SearchMax.Value);
        public static float Clear => ServerConfig.GetFloat("rspClear", EnemyClear != null ? EnemyClear.Value : 30f);
    }

    internal enum RespawnPick { None = 0, Grave = 1, Bed = 2, Start = 3 }

    internal static class RespawnChoice
    {
        internal const string Tag = "[RespawnChoice]";
        private const string LabelGrave = "最後に死んだ周辺";
        private const string LabelBed = "ベッドの上";
        private const string LabelStart = "初期リスポーン";
        private const string Header = "リスポーン";

        /// <summary>死んで、まだ生き返っていない間 true。</summary>
        internal static bool Active;
        internal static RespawnPick Pick;
        internal static Vector3 DeathPos;
        private static bool _popupOpen;
        private static bool _hadBed;
        private static bool _haveSpot;
        private static Vector3 _spot;
        /// <summary>生き返りの待ち（Game.m_requestRespawn）に一度でも入ったか。死んでから10秒の間はまだ false なので、それで片付けない。</summary>
        private static bool _sawWaiting;
        private static float _deathTime;
        /// <summary>散開テレポートの後で、選ばせずに「最後に死んだ周辺」にした。</summary>
        private static bool _forcedGrave;
        private static int _retries;
        private static bool _inDungeon;
        private static Vector3 _entrance;

        /// <summary>ダンジョンの中（高さ 1000m より上。深層の空の上の層も）で死んだなら、そのダンジョンの地上の入口（中のある場所の位置）を返す。</summary>
        internal static string LastEntranceNote = "";
        /// <summary>最後の DungeonEntrance が、扉の行き先ではなく場所の中心を返した（2026-11-27 反証役 1-e）。</summary>
        internal static bool LastEntranceIsCenter;

        internal static bool DungeonEntrance(Vector3 death, out Vector3 entrance)
        {
            entrance = Vector3.zero;
            LastEntranceNote = "";
            if (death.y < 1000f) { LastEntranceNote = "高さ1000m より下"; return false; }
            // ① 死んだ場所を部屋に含む生成器（高さが近く、部屋までの x,z がいちばん近いもの）。深層の層は1層目の真上なので x,z は1層目と同じ。
            DungeonGenerator own = null;
            float ownD = 80f;
            foreach (DungeonGenerator g in UnityEngine.Object.FindObjectsOfType<DungeonGenerator>())
            {
                if (g == null || Mathf.Abs(g.transform.position.y - death.y) > 200f) continue;
                foreach (Transform ch in g.transform)
                {
                    if (ch.GetComponent<Room>() == null) continue;
                    float d = Flat(ch.position, death);
                    if (d < ownD) { ownD = d; own = g; }
                }
            }
            Vector3 anchor = own != null ? own.transform.position : death;
            // ② その生成器に近い、中から外へ出る扉（高さ1000m より上で行き先が地上）の行き先 = バニラで入口の外に立つ位置
            float best = 250f;
            int inner = 0, outward = 0;
            foreach (Teleport t in UnityEngine.Object.FindObjectsOfType<Teleport>())
            {
                if (t == null || t.transform.position.y < 1000f || t.m_targetPoint == null) continue;
                inner++;
                Vector3 target = t.m_targetPoint.transform.position;
                if (target.y > 1000f) continue;
                outward++;
                float d = Flat(t.transform.position, anchor);
                if (d < best) { best = d; entrance = target; }
            }
            LastEntranceIsCenter = false;
            if (best < 250f) { LastEntranceNote = $"生成器{(own != null ? "あり" : "なし")}・外へ出る扉{outward}・扉の行き先"; return true; }
            // ③ 扉が見つからない（まだ読み込まれていない）: 生成器と同じゾーンの場所（場所の一覧はサーバーと一人遊びが持つ）
            if (ZoneSystem.instance != null && ZoneSystem.instance.m_locationInstances != null &&
                ZoneSystem.instance.m_locationInstances.TryGetValue(ZoneSystem.GetZone(anchor), out var li))
            {
                entrance = li.m_position;
                LastEntranceIsCenter = true;   // 扉の行き先ではなく場所の中心（建物の中のことがある）。EntranceLand は広い輪で探す
                LastEntranceNote = $"生成器{(own != null ? "あり" : "なし")}・外へ出る扉{outward}・生成器のゾーンの場所 {li.m_location?.m_prefabName}";
                return true;
            }
            LastEntranceNote = $"生成器{(own != null ? "あり" : "なし")}・中の扉{inner}・外へ出る扉{outward}・見つからない";
            return false;
        }

        /// <summary>
        /// ダンジョンで死んだときに立たせる所・墓石を置く所。入口の出口（扉の行き先＝バニラが外へ出すときの立ち位置）のすぐそば。
        /// 2026-11-27 直し（友人「したいと友人Eが壁に埋まってる」）: 前は入口から 6〜20m の輪を、地形の高さ（WorldGenerator.GetHeight）だけで選んでいた。
        ///   沈んだ墓の外壁・階段のような建物を見ないので、生き返った人も、移した墓石も壁の中に入った。
        /// いまは出口から 2.5m・4m の輪で、①真上から撃って床があり（高さが出口と ±1.5m）②体の大きさの筒が何にも重ならず
        ///   ③出口から壁を抜けずに見通せて ④敵がいない所だけ選ぶ。どれも無ければ出口そのもの（必ず通れる所）。いつも true。
        /// 当たり判定は入口の周りが読み込まれているときだけ効く。読み込まれていなければ床が見つからず、出口そのものになる。
        /// </summary>
        internal static bool EntranceLand(Vector3 entrance, out Vector3 spot)
        {
            spot = entrance;
            bool center = LastEntranceIsCenter;
            int mask = LayerMask.GetMask("Default", "static_solid", "Default_small", "piece", "terrain");
            float water = ZoneSystem.instance != null ? ZoneSystem.instance.m_waterLevel : 30f;
            float start = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            // 場所の中心しか分からないとき（扉が読み込まれていない）は、建物の外まで届く広い輪で、高さも広く許して探す（反証役 1-e）
            float[] rings = center ? new[] { 8f, 12f, 16f, 20f } : new[] { 2.5f, 4f };
            float dyMax = center ? 12f : 1.5f;
            foreach (float r in rings)
            {
                const int n = 8;
                for (int i = 0; i < n; i++)
                {
                    float a = start + i * (Mathf.PI * 2f / n);
                    Vector3 c = new Vector3(entrance.x + Mathf.Sin(a) * r, entrance.y, entrance.z + Mathf.Cos(a) * r);
                    // 仕掛けの当たり判定（トリガー）の上面を床と取らない（反証役 1-f）
                    if (!Physics.Raycast(c + Vector3.up * (dyMax + 1.5f), Vector3.down, out RaycastHit hit, dyMax * 2f + 3f, mask, QueryTriggerInteraction.Ignore)) continue;
                    if (Mathf.Abs(hit.point.y - entrance.y) > dyMax) continue;
                    // 水の中（沼の墓の入口の浅い水）に立たせない・墓石を沈めない（反証役 1-d）
                    if (hit.point.y < water + 0.3f) continue;
                    Vector3 feet = hit.point + Vector3.up * 0.05f;
                    if (Physics.CheckCapsule(feet + Vector3.up * 0.6f, feet + Vector3.up * 1.6f, 0.45f, mask, QueryTriggerInteraction.Ignore)) continue;
                    if (!center && Physics.Linecast(entrance + Vector3.up * 1f, feet + Vector3.up * 1f, mask, QueryTriggerInteraction.Ignore)) continue;
                    if (EnemyNear(feet, out _)) continue;
                    spot = feet;
                    return true;
                }
            }
            // 場所の中心しか分からず、広い輪でも見つからない: 中心に立たせず、前の作り（地形の高さの 6〜20m の輪）へ戻す
            if (center && FindLand(entrance, out Vector3 land, 6f, 20f)) spot = land;
            return true;
        }

        internal static void OnLocalDeath(Player p)
        {
            Reset();
            if (!RespawnChoiceConfig.IsOn()) return;
            if (BlackForestScatter.IsleRespawnWanted(p, out _))
            {
                Plugin.Log.LogInfo($"{Tag} 上陸の猶予の中なので、選ばせずに上陸地点で起こす（121_BlackForestScatter）");
                return;
            }
            Active = true;
            DeathPos = p.transform.position;
            _inDungeon = DungeonEntrance(DeathPos, out _entrance);
            if (_inDungeon) Plugin.Log.LogInfo($"{Tag} ダンジョンの中で死んだ。「{LabelGrave}」はダンジョンの地上の入口 {Fmt(_entrance)} の近くにする");
            SeaRespawn.OnDeath(p);   // 2026-11-21: 海の上なら船（無ければ筏）の上で起こす
            PlayerProfile prof = Game.instance != null ? Game.instance.GetPlayerProfile() : null;
            _hadBed = prof != null && prof.HaveCustomSpawnPoint();
            _deathTime = Time.time;
            if (BlackForestScatter.GraveForced(p))
            {
                // 渡ってから自分の「最初の大陸」のポータルへまだ来ていない: 選択画面を出さずに「最後に死んだ周辺」を選ぶ（2026-11-19 作者）
                Pick = RespawnPick.Grave;
                _forcedGrave = true;
                Plugin.Log.LogInfo($"{Tag} 死んだ場所 {Fmt(DeathPos)}。「最初の大陸」へまだ来ていないので「{LabelGrave}」を自動で選んだ");
                return;
            }
            Plugin.Log.LogInfo($"{Tag} 死んだ場所 {Fmt(DeathPos)}・ベッド={_hadBed}。{Delay:0} 秒後に選択画面を出す");
        }

        private static float Delay => RespawnChoiceConfig.ShowDelay != null ? Mathf.Max(0f, RespawnChoiceConfig.ShowDelay.Value) : 10f;

        internal static void Reset()
        {
            DeathLines.Detach();
            if (_popupOpen)
            {
                _popupOpen = false;
                try { if (UnifiedPopup.IsVisible()) UnifiedPopup.Pop(); } catch (Exception) { }
            }
            Active = false;
            Pick = RespawnPick.None;
            SeaRespawn.Reset();
            _haveSpot = false;
            _sawWaiting = false;
            _forcedGrave = false;
            _retries = 0;
        }

        private static void Show()
        {
            if (UnifiedPopup.IsAvailable() == false)
            {
                // 画面が出せないなら、選ばせずにバニラへ（黒い画面で詰まらないように）。
                Pick = RespawnPick.Bed;
                Plugin.Log.LogWarning($"{Tag} 選択画面が出せなかった。バニラどおり（ベッド、無ければ犠牲の石）にする");
                return;
            }
            bool mirrored = MeadowsWish.Mirrored();
            RespawnPick left = mirrored ? RespawnPick.Start : RespawnPick.Grave;
            RespawnPick right = mirrored ? RespawnPick.Grave : RespawnPick.Start;
            UnifiedPopup.Push(new MeadowsWishPopup(Header, DeathLines.Start(),
                () => Choose(left),
                _hadBed ? (PopupButtonCallback)(() => Choose(RespawnPick.Bed)) : null,
                () => Choose(right),
                Label(left), LabelBed, Label(right)));
            _popupOpen = true;
            DeathLines.Attach();
        }

        private static string Label(RespawnPick k) =>
            k == RespawnPick.Grave ? LabelGrave : k == RespawnPick.Bed ? LabelBed : LabelStart;

        internal static void Choose(RespawnPick k)
        {
            if (!Active || Pick != RespawnPick.None) return;
            Pick = k;
            DeathLines.Detach();
            if (_popupOpen)
            {
                _popupOpen = false;
                if (UnifiedPopup.IsVisible()) UnifiedPopup.Pop();
            }
            Plugin.Log.LogInfo($"{Tag} 選んだ: {Label(k)}");
        }

        /// <summary>FindSpawnPoint の前置きの本体。true を返すとバニラの本体を走らせる。</summary>
        internal static bool BeforeFind(Game g, ref bool result, ref Vector3 point, ref bool usedLogoutPoint,
            float dt, bool afterDeath, ref float wait, float loadDuration)
        {
            if (!Active) return true;
            if (!afterDeath) { Reset(); return true; }   // 死んだ後の生き返りではない（ログインなど）
            point = Vector3.zero;
            usedLogoutPoint = false;
            result = false;
            switch (Pick)
            {
                case RespawnPick.None:
                    // 選ぶまで待つ。周りを読み込んでおく（墓石を選んだとき早く立てるように）。
                    // 死んでから Delay 秒（余韻）たってから出す。ほかの画面に閉じられたら出し直す
                    if (!UnifiedPopup.IsVisible() && Time.time - _deathTime >= Delay) { _popupOpen = false; Show(); }
                    wait = 0f;
                    ZNet.instance.SetReferencePosition(_inDungeon ? _entrance : Surface(DeathPos));
                    return false;
                case RespawnPick.Bed:
                    return true;
                case RespawnPick.Start:
                    if (ZoneSystem.instance.GetLocationIcon(g.m_StartLocation, out Vector3 pos))
                    {
                        point = pos + Vector3.up * 2f;
                        ZNet.instance.SetReferencePosition(point);
                        result = ZNetScene.instance.IsAreaReady(point);
                        return false;
                    }
                    return true;   // 犠牲の石が見つからない世界ならバニラへ
                case RespawnPick.Grave:
                    if (SeaRespawn.AtSea && !_inDungeon)
                    {
                        if (SeaRespawn.Find(dt, loadDuration, out Vector3 deck, out bool give))
                        {
                            point = deck;
                            usedLogoutPoint = true;   // 家（SetHomePoint）を海の上へ書き換えない
                            result = true;
                            if (_forcedGrave) BlackForestScatter.MarkGraveRespawned();
                            return false;
                        }
                        if (!give) { wait = 0f; return false; }
                        SeaRespawn.AtSea = false;   // 立てなかったので、今までどおり陸を探す
                    }
                    if (!_haveSpot)
                    {
                        if (_inDungeon ? !EntranceLand(_entrance, out _spot) : !FindLand(DeathPos, out _spot))
                        {
                            Plugin.Log.LogInfo($"{Tag} 墓石の周り {RespawnChoiceConfig.Search:0}m に陸が無い。ベッド（無ければ犠牲の石）にする");
                            Pick = RespawnPick.Bed;
                            return true;
                        }
                        _haveSpot = true;
                        wait = 0f;
                    }
                    wait += dt;
                    ZNet.instance.SetReferencePosition(_spot);
                    if (wait > loadDuration && ZNetScene.instance.IsAreaReady(_spot))
                    {
                        // 読み込みの間に敵が寄ってきた／読み込んで初めて見えた敵がいる: 探し直す（3回まで。それ以上は今の所で立たせる）
                        if (_retries < 3 && EnemyNear(_spot, out string who))
                        {
                            _retries++;
                            _haveSpot = false;
                            Plugin.Log.LogInfo($"{Tag} 立たせる所 {Fmt(_spot)} の近くに {who} がいる。探し直す（{_retries}回目）");
                            return false;
                        }
                        Vector3 p = _spot;
                        // ダンジョンの入口は建物（階段・外壁）の上の高さを EntranceLand が床で測ってあるので、地形の高さへ下げない（下げると壁や床の中に入る）
                        if (!_inDungeon && ZoneSystem.instance.GetGroundHeight(p, out float h)) p.y = h;
                        p.y += 0.25f;
                        point = p;
                        usedLogoutPoint = true;   // 家（SetHomePoint）を墓石の近くへ書き換えない
                        result = true;
                        if (_forcedGrave) BlackForestScatter.MarkGraveRespawned();
                        Plugin.Log.LogInfo($"{Tag} 墓石の近くで生き返る: {Fmt(p)}（死んだ場所から {Flat(p, DeathPos):0}m）");
                    }
                    return false;
            }
            return true;
        }

        internal static void AfterUpdateRespawn(bool stillWaiting)
        {
            // 2026-11-18 直し: 死んでから _RequestRespawn まで（バニラは10秒）は m_requestRespawn が false。
            // 前はここで「生き返った」と見なして、死んだ直後に選択画面を閉じていた（作者「task7のやつ反映されてなかったよ？」）。
            // 待ちに一度入ってから、待ちが終わったときだけ片付ける。
            if (!Active) return;
            if (stillWaiting) { _sawWaiting = true; return; }
            if (_sawWaiting) Reset();
        }

        /// <summary>死んだ場所の周りで、水でも溶岩でもない陸を探す。ダンジョンの中（高さ 5000 付近）で死んでも、地上の同じ x,z の周りを探す。</summary>
        private static bool FindLand(Vector3 center, out Vector3 spot) => FindLand(center, out spot, RespawnChoiceConfig.Min, RespawnChoiceConfig.Max);

        private static bool FindLand(Vector3 center, out Vector3 spot, float nearMin, float nearMax)
        {
            spot = Vector3.zero;
            WorldGenerator wg = WorldGenerator.instance;
            if (wg == null) return false;
            float water = ZoneSystem.instance != null ? ZoneSystem.instance.m_waterLevel : 30f;
            float min = Mathf.Max(0f, nearMin);
            float max = Mathf.Max(min + 1f, nearMax);
            float limit = Mathf.Max(max, RespawnChoiceConfig.Search);
            float start = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
            for (float r = min; r <= limit; r += (r < max ? 5f : 20f))
            {
                const int n = 16;
                for (int i = 0; i < n; i++)
                {
                    float a = start + i * (Mathf.PI * 2f / n);
                    float x = center.x + Mathf.Sin(a) * r;
                    float z = center.z + Mathf.Cos(a) * r;
                    float y = wg.GetHeight(x, z);
                    if (y < water + 1f) continue;
                    Vector3 c = new Vector3(x, y, z);
                    if (ZoneSystem.IsLavaPreHeightmap(c)) continue;
                    if (EnemyNear(c, out _)) continue;
                    spot = c;
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// p の周り（RespawnChoiceConfig.Clear m・ボスは2倍）に、襲ってくる敵がいるか。
        /// 見るのは読み込まれている生き物だけ（死んだ場所の周りは参照位置で読み込まれたまま）。
        /// 襲ってこない勢力（プレイヤー・草食の動物・ドヴェルガー・プレイヤーが出した物・的）と、飼いならした物・死んだ物は数えない。
        /// </summary>
        internal static bool EnemyNear(Vector3 p, out string who)
        {
            who = null;
            float clear = RespawnChoiceConfig.Clear;
            if (clear <= 0f) return false;
            foreach (Character c in Character.GetAllCharacters())
            {
                if (!Hostile(c)) continue;
                // ダンジョンの中（入口の真上・高さ約5000）は x,z が同じでも別の場所。高さの差が大きい敵は数えない（反証役 1-a・1-g）
                if (Mathf.Abs(c.transform.position.y - p.y) > 20f) continue;
                float r = c.IsBoss() ? clear * 2f : clear;
                if (Flat(c.transform.position, p) > r) continue;
                who = c.m_name;
                return true;
            }
            return false;
        }

        internal static bool Hostile(Character c)
        {
            if (c == null || c.IsPlayer() || c.IsDead() || c.IsTamed()) return false;
            switch (c.GetFaction())
            {
                case Character.Faction.Players:
                case Character.Faction.AnimalsVeg:
                case Character.Faction.Dverger:
                case Character.Faction.PlayerSpawned:
                case Character.Faction.TrainingDummy:
                    return false;
            }
            return true;
        }

        private static Vector3 Surface(Vector3 p)
        {
            WorldGenerator wg = WorldGenerator.instance;
            return wg == null ? p : new Vector3(p.x, wg.GetHeight(p.x, p.z), p.z);
        }

        private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;
        private static string Fmt(Vector3 v) => $"({v.x:0},{v.y:0},{v.z:0})";
    }

    // ---------------------------------------------------------------------
    // Harmony
    // ---------------------------------------------------------------------

    [HarmonyPatch(typeof(Player), "OnDeath")]
    public static class RespawnChoice_Player_OnDeath
    {
        private static void Prefix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;
            try { RespawnChoice.OnLocalDeath(__instance); }
            catch (Exception e) { Plugin.Log.LogWarning($"{RespawnChoice.Tag} 死んだときに落ちた: {e.Message}"); RespawnChoice.Reset(); }
        }
    }

    [HarmonyPatch(typeof(Game), "FindSpawnPoint",
        new[] { typeof(Vector3), typeof(bool), typeof(float) },
        new[] { ArgumentType.Out, ArgumentType.Out, ArgumentType.Normal })]
    public static class RespawnChoice_Game_FindSpawnPoint
    {
        private static bool Prefix(Game __instance, ref bool __result, ref Vector3 point, ref bool usedLogoutPoint, float dt,
            bool ___m_respawnAfterDeath, ref float ___m_respawnWait)
        {
            try
            {
                return RespawnChoice.BeforeFind(__instance, ref __result, ref point, ref usedLogoutPoint, dt,
                    ___m_respawnAfterDeath, ref ___m_respawnWait, __instance.m_respawnLoadDuration);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{RespawnChoice.Tag} 生き返る場所を決めるときに落ちた（バニラへ戻す）: {e.Message}");
                RespawnChoice.Reset();
                return true;
            }
        }
    }

    [HarmonyPatch(typeof(Game), "UpdateRespawn")]
    public static class RespawnChoice_Game_UpdateRespawn
    {
        private static void Postfix(Game __instance)
        {
            if (!RespawnChoice.Active) return;
            try { RespawnChoice.AfterUpdateRespawn(__instance.WaitingForRespawn()); }
            catch (Exception) { }
        }
    }
}
