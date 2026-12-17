using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 130_SwampRevenant — 沼1「死者が起き上がる」（[V-159] で作者が選んだ沼の趣向・docs/design/swamp_revenant_and_mire.md）。
    ///   沼で死ぬと、倒れた場所に「〇〇の成れの果て」（既定はドラウグル・エリート）が立ち、墓標を守る。
    ///   成れの果てが立っている間、墓標は誰にも開けない。倒すと開き、死んだ人には**その死で失ったスキルが戻る**
    ///   （[V-123] の −1 との二重罰を「取り返せる罰」に変える・Claude の推奨）。
    ///   放っておくと GuardMinutes で崩れて墓標は開くが、失ったスキルは戻らない（ソロで詰まない抜け道）。
    ///
    /// 実物で確かめた足場（ゲーム本体 2026-10-29 版の assembly_valheim を ilspycmd で逆コンパイル）:
    ///   - Player.OnDeath は CreateTombStone → Skills.OnDeath の順。墓標の持ち主は TombStone.Setup(名前, PlayerID) で決まる。
    ///   - 墓標を開く口は TombStone.Interact の1本（持ち主で入り切るなら Container.TakeAll、他は Container.Interact）。
    ///     どちらも Container.CheckAccess を通る。QuickStackStore の「周りの箱から補充」も同じ判定を使う。
    ///   - Character.GetHoverName は ZDO の s_overrideHoverName を読む＝名前は ZDO に書くだけで全員の画面に出る。
    ///   - BaseAI.SetPatrolPoint で巡回点を、MonsterAI.m_maxChaseDistance で「湧いた場所から離れすぎたら戻る」を決める。
    ///   - 🔴 Everheim の星の抽選（CreatureLevels）は SetLevel の前置きで振り直すので、レベルを決めるときは SuppressRoll を立てる。
    /// 1人につき同時に1体。まだ立っている間に沼で死んでも、新しい成れの果ては立たない（その死の −1 は戻らない）。
    /// ボスの近くで死んだときは立たない（BossGate の「死ぬとボスが回復」と三重の罰にしない）。
    /// 🔴 死んだ人が居ない間（ログアウト中・復活待ちで体が無い間）に倒されても、戻すスキルは**サーバーが預かり**、
    ///   本人が次に出てきたとき（Player.OnSpawned）に尋ねて受け取る（「俺の成れの果てを倒しておいて」が成り立つように）。
    ///   預かりはサーバーの config/Everheim/swamp_revenant_held_&lt;ワールドUID&gt;.tsv に残り、受け取ると消える（30日で捨てる）。
    /// </summary>
    internal static class SwampRevenantConfig
    {
        public const string Section = "130_SwampRevenant";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> Prefab;
        public static ConfigEntry<int> Level;
        public static ConfigEntry<int> LevelAfterBonemass;
        public static ConfigEntry<float> GuardMinutes;
        public static ConfigEntry<bool> RestoreSkills;
        public static ConfigEntry<float> SkipNearBoss;
        public static ConfigEntry<float> ChaseMeters;
        public static ConfigEntry<bool> Announce;
        public static ConfigEntry<bool> SelfTest;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "true で、沼で死ぬと倒れた場所に「〇〇の成れの果て」が立ち、倒すまで墓標が開かない（沼1・[V-159]）。");
            Prefab = config.Bind(Section, "Prefab", "Draugr_Elite",
                "成れの果てにする生き物の prefab 名（沼のドラウグル・エリートが既定）。");
            Level = config.Bind(Section, "Level", 1,
                "成れの果てのレベル（1=星なし・2=★1）。ボーンマスを倒す前の世界で使う。");
            LevelAfterBonemass = config.Bind(Section, "LevelAfterBonemass", 2,
                "ボーンマスを倒した後の世界（グローバルキー defeated_bonemass）での成れの果てのレベル。");
            GuardMinutes = config.Bind(Section, "GuardMinutes", 30f,
                "成れの果てが立っていられる時間（分・ゲームの時計）。過ぎると崩れて墓標が開く（失ったスキルは戻らない）。");
            RestoreSkills = config.Bind(Section, "RestoreSkills", true,
                "true なら、成れの果てが倒されたとき（誰が倒しても）、その死で下がったスキルを死んだ人に戻す。" +
                "SkillsReworked が持つスキル（63_DeathPenalty が触らないもの）は戻さない。");
            SkipNearBoss = config.Bind(Section, "SkipNearBossMeters", 80f,
                "倒れた場所からこの距離（m）の中にボスが居たら、成れの果ては立たない。0 で常に立つ。");
            ChaseMeters = config.Bind(Section, "ChaseMeters", 40f,
                "成れの果てが倒れた場所からこれ以上離れて相手を見失うと、墓標へ戻る（MonsterAI.m_maxChaseDistance）。");
            Announce = config.Bind(Section, "Announce", true,
                "true なら、成れの果てが立った・倒れた・崩れたことを全員に知らせ、ほかの人の地図にも印を付ける（保存しない印）。");
            // 🔴 名前を SelfTest にしない: verify_boot.ps1 が行頭の `SelfTest = ` を false に書き換える
            SelfTest = config.Bind(Section, "SwampSelfTest", false,
                "検証専用。専用サーバー（複製）でだけ走る。墓標と成れの果てを空に出して、封印・倒したときの解除・時間切れ・" +
                "泥の遅さの計算と速さの出口（101_SpeedClamp）を確かめ、`[SwampCheck] PASS|FAIL …` をログに出す。実運用では false のまま。");

            ServerConfig.Register("srOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("srPrefab", () => Prefab.Value);
            ServerConfig.Register("srLv", () => ServerConfig.Num(Level.Value));
            ServerConfig.Register("srLvB", () => ServerConfig.Num(LevelAfterBonemass.Value));
            ServerConfig.Register("srMin", () => ServerConfig.Num(GuardMinutes.Value));
            ServerConfig.Register("srRestore", () => RestoreSkills.Value ? "1" : "0");
            ServerConfig.Register("srBoss", () => ServerConfig.Num(SkipNearBoss.Value));
            ServerConfig.Register("srChase", () => ServerConfig.Num(ChaseMeters.Value));
            ServerConfig.Register("srAnn", () => Announce.Value ? "1" : "0");
        }

        public static bool On => Enabled != null && ServerConfig.GetInt("srOn", Enabled.Value ? 1 : 0) == 1;
        public static string PrefabName => Prefab == null ? "Draugr_Elite" : ServerConfig.GetString("srPrefab", Prefab.Value);
        public static int LevelNow
        {
            get
            {
                bool after = ZoneSystem.instance != null && ZoneSystem.instance.GetGlobalKey("defeated_bonemass");
                int lv = after ? ServerConfig.GetInt("srLvB", LevelAfterBonemass?.Value ?? 2) : ServerConfig.GetInt("srLv", Level?.Value ?? 1);
                return Mathf.Clamp(lv, 1, 10);
            }
        }
        public static float Minutes => Mathf.Max(1f, GuardMinutes == null ? 30f : ServerConfig.GetFloat("srMin", GuardMinutes.Value));
        public static bool Restore => RestoreSkills != null && ServerConfig.GetInt("srRestore", RestoreSkills.Value ? 1 : 0) == 1;
        public static float BossRange => SkipNearBoss == null ? 80f : ServerConfig.GetFloat("srBoss", SkipNearBoss.Value);
        public static float Chase => ChaseMeters == null ? 40f : ServerConfig.GetFloat("srChase", ChaseMeters.Value);
        public static bool Tell => Announce != null && ServerConfig.GetInt("srAnn", Announce.Value ? 1 : 0) == 1;
    }

    internal static class SwampRevenant
    {
        internal const string Tag = "[SwampRevenant] ";

        // ---- 成れの果ての ZDO ----
        internal const string KOwner = "everheim_rv_owner";   // long   死んだ人の PlayerID（これがあれば成れの果て）
        internal const string KName = "everheim_rv_name";     // string 死んだ人の名前（墓標にも書く）
        internal const string KUntil = "everheim_rv_until";   // long   崩れる時刻（ZNet の時計の Ticks・墓標にも書く）
        internal const string KLost = "everheim_rv_skills";   // string その死で下がったスキル「型番号=差」をカンマ区切り
        internal const string KTomb = "everheim_rv_tomb";     // ZDOID  守っている墓標（その起動の間だけの近道。再起動で番号は変わる）
        internal const string KKey = "everheim_rv_key";       // string 成れの果ての鍵（墓標・本人の記録・預かりと結ぶ。再起動しても変わらない）
        // ---- 墓標の ZDO ----
        // 🔴 ZDOID で結ばない: 1.0 は読み込みのときに ZDO の番号を付け直す（つながりはハッシュで持ち直す・ZDO.cs の
        //    ZDOExtraData のつながり表）。番号で結ぶと、サーバーを再起動した後に墓標と成れの果てが切れる（敵対レビュー A）。
        internal const string KGuard = "everheim_rv_guard";   // string 守っている成れの果ての鍵（空なら守られていない）
        // ---- Player.m_customData（死んだ人の端末だけ・キャラクターに保存される） ----
        internal const string CustomLive = "everheim_rv";     // 立っている成れの果ての「鍵|崩れる時刻」（ワールドごと＝末尾に _<ワールドUID>）
        internal const string CustomDone = "everheim_rv_done"; // 最後にスキルを戻した成れの果ての鍵（二重に戻さない）

        internal const string RpcRise = "Everheim_SwampRvRise";
        internal const string RpcGone = "Everheim_SwampRvGone";
        internal const string RpcAsk = "Everheim_SwampRvAsk";    // 本人 → サーバー: この鍵の成れの果ては、留守の間に倒された？
        internal const string RpcPaid = "Everheim_SwampRvPaid";  // サーバー → 本人: 預かっていた戻すスキル（空なら預かり無し）
        internal const string RpcAck = "Everheim_SwampRvAck";    // 本人 → サーバー: 受け取った（預かりを消す）

        /// <summary>この端末の記録の名前（ワールドごと。別のワールドの成れの果てで「1人1体」が詰まらないように）。</summary>
        internal static string LiveKey()
        {
            ZNet zn = ZNet.instance;
            return zn != null && zn.GetWorld() != null ? CustomLive + "_" + zn.GetWorldUID().ToString(CultureInfo.InvariantCulture) : CustomLive;
        }

        private static int _hOwner;
        internal static int HOwner => _hOwner != 0 ? _hOwner : (_hOwner = KOwner.GetStableHashCode());

        // ---- 死亡処理の途中で控えるもの（死んだ本人の端末だけ） ----
        private static Dictionary<Skills.SkillType, float> _before;
        private static string _lost = "";
        private static TombStone _pendingTomb;
        /// <summary>地図の印（成れの果ての鍵 → 印）。保存しない。</summary>
        private static readonly Dictionary<string, Minimap.PinData> _pins = new Dictionary<string, Minimap.PinData>(StringComparer.Ordinal);
        /// <summary>自己検査が受け取った知らせ（鍵 → 倒された/崩れた）。</summary>
        internal static readonly Dictionary<string, bool> SeenGone = new Dictionary<string, bool>(StringComparer.Ordinal);
        /// <summary>自己検査が受け取った預かりの返事（鍵 → 戻すスキル。空なら預かり無し）。</summary>
        internal static readonly Dictionary<string, string> SeenPaid = new Dictionary<string, string>(StringComparer.Ordinal);

        internal static long Now => ZNet.instance != null ? ZNet.instance.GetTime().Ticks : DateTime.UtcNow.Ticks;

        internal static string Key(ZDOID id) => id.UserID.ToString(CultureInfo.InvariantCulture) + ":" + id.ID.ToString(CultureInfo.InvariantCulture);

        /// <summary>成れの果ての鍵（ZDO に書いた文字列。古い体には無いので番号で代える）。</summary>
        internal static string RvKey(ZDO zdo)
        {
            string k = zdo.GetString(KKey, "");
            return string.IsNullOrEmpty(k) ? Key(zdo.m_uid) : k;
        }

        internal static string Label(string ownerName) => (string.IsNullOrEmpty(ownerName) ? "名もなき者" : ownerName) + "の成れの果て";

        // ------------------------------------------------------------------
        // ① 死亡処理の途中: スキルの控え・墓標の控え（本人の端末だけ）
        // ------------------------------------------------------------------

        internal static void SnapshotSkills(Skills skills)
        {
            _before = null;
            Player me = Player.m_localPlayer;
            if (me == null || skills == null || !me.IsDead() || skills != me.GetSkills()) return;
            _before = new Dictionary<Skills.SkillType, float>();
            foreach (Skills.Skill s in skills.GetSkillList())
                if (s != null && s.m_info != null) _before[s.m_info.m_skill] = s.m_level;
        }

        internal static void DiffSkills(Skills skills)
        {
            if (_before == null || skills == null) return;
            var sb = new StringBuilder();
            foreach (Skills.Skill s in skills.GetSkillList())
            {
                if (s == null || s.m_info == null) continue;
                if (!_before.TryGetValue(s.m_info.m_skill, out float b)) continue;
                float lost = b - s.m_level;
                if (lost <= 0.0001f) continue;
                // 63_DeathPenalty が触らないスキル（SkillsReworked の持ち分）は戻さない。あちらの「死ぬと経験の 25%」は対象外。
                if (!DeathPenaltyConfig.ShouldLower(s.m_info.m_skill)) continue;
                if (sb.Length > 0) sb.Append(',');
                sb.Append(((int)s.m_info.m_skill).ToString(CultureInfo.InvariantCulture)).Append('=').Append(ServerConfig.Num(lost));
            }
            _lost = sb.ToString();
            _before = null;
        }

        internal static void NoteTomb(TombStone tomb, long ownerUID)
        {
            Player me = Player.m_localPlayer;
            if (me == null || tomb == null || !me.IsDead()) return;
            if (Game.instance == null || Game.instance.GetPlayerProfile() == null || Game.instance.GetPlayerProfile().GetPlayerID() != ownerUID) return;
            _pendingTomb = tomb;
        }

        // ------------------------------------------------------------------
        // ② 死亡処理の最後: 沼なら成れの果てを立てる（本人の端末だけ）
        // ------------------------------------------------------------------

        internal static void OnLocalDeath(Player me)
        {
            TombStone tomb = _pendingTomb;
            string lost = _lost;
            _pendingTomb = null;
            _lost = "";
            _before = null;
            if (me == null || !SwampRevenantConfig.On) return;
            // 客として入ったサーバーに Everheim の設定が無いなら何もしない（65_DeathDrops と同じ・よそのサーバーの死を変えない）
            if (ZNet.instance != null && !ZNet.instance.IsServer() && !ServerConfig.HasServerValues) return;

            Vector3 pos = me.transform.position;
            if (!IsSwamp(pos)) return;
            if (me.GetStandingOnShip() != null || me.IsAttachedToShip())
            {
                Plugin.Log.LogInfo(Tag + "船の上で死んだので立てない");
                return;
            }
            string boss = BossNear(pos, SwampRevenantConfig.BossRange);
            if (boss != null)
            {
                Plugin.Log.LogInfo(Tag + $"ボス（{boss}）の近くで死んだので立てない");
                return;
            }
            if (HasLiving(me, out string liveKey))
            {
                Plugin.Log.LogInfo(Tag + $"前の成れの果て（{liveKey}）がまだ立っているので、新しい成れの果ては立てない（この死の −1 は戻らない）");
                me.Message(MessageHud.MessageType.TopLeft, "前の成れの果てがまだ沼に立っている。今度の死は、誰も拾ってくれない");
                return;
            }

            // 倒れた場所の後ろ（来た道）へ少しずらして立てる。墓標の剛体と重ならないように。屋内（沈んだ墓）はその場。
            Vector3 at = pos;
            if (!me.InInterior())
            {
                at = pos - me.transform.forward * 1.5f;
                float gh = ZoneSystem.instance != null ? ZoneSystem.instance.GetGroundHeight(at) : at.y;
                if (at.y < gh) at.y = gh;
            }
            Quaternion rot = Quaternion.LookRotation(me.transform.forward);
            long until = Now + (long)(SwampRevenantConfig.Minutes * TimeSpan.TicksPerMinute);
            string name = me.GetPlayerName();
            Character rv = Spawn(at, rot, SwampRevenantConfig.LevelNow, out string why);
            if (rv == null)
            {
                Plugin.Log.LogWarning(Tag + "立てられなかった: " + why);
                return;
            }
            ZDO tz = tomb != null && tomb.GetComponent<ZNetView>() != null ? tomb.GetComponent<ZNetView>().GetZDO() : null;
            string key = Bind(rv, me.GetPlayerID(), name, tz, until, lost);
            me.m_customData[LiveKey()] = key + "|" + until.ToString(CultureInfo.InvariantCulture);

            int nLost = string.IsNullOrEmpty(lost) ? 0 : lost.Split(',').Length;
            string where = tz != null ? "墓標の横に" : "倒れた場所に";
            me.Message(MessageHud.MessageType.TopLeft,
                $"沼が死者を起こした。{where}成れの果てが立った（" + (nLost > 0 ? "倒すと、いま失った力が戻る" : "倒すと墓標が開く") +
                $"・{Mathf.RoundToInt(SwampRevenantConfig.Minutes)}分で崩れる）");
            Plugin.Log.LogInfo(Tag + $"立てた: {Label(name)} 鍵={key} prefab={SwampRevenantConfig.PrefabName} レベル={rv.GetLevel()}" +
                               $" 墓標={(tz != null ? Key(tz.m_uid) : "なし")} 崩れるまで {SwampRevenantConfig.Minutes:0.#}分 下がったスキル {nLost} 本（{(string.IsNullOrEmpty(lost) ? "-" : lost)}）");
            if (SwampRevenantConfig.Tell) Broadcast(RpcRise, key, me.GetPlayerID(), "", name, at, false);
        }

        internal static bool IsSwamp(Vector3 pos)
        {
            if (WorldGenerator.instance != null) return WorldGenerator.instance.GetBiome(pos) == Heightmap.Biome.Swamp;
            return Heightmap.FindBiome(pos) == Heightmap.Biome.Swamp;
        }

        internal static string BossNear(Vector3 pos, float range)
        {
            if (range <= 0f) return null;
            foreach (Character c in Character.GetAllCharacters())
            {
                if (c == null || c.IsDead() || !c.IsBoss()) continue;
                // 最初から居るミニボス（68_MiniBoss）は BossGate の回復の対象外＝三重の罰にならないので数えない
                ZNetView bnv = c.GetComponent<ZNetView>();
                if (bnv != null && bnv.IsValid() && bnv.GetZDO().GetBool(MiniBoss.BossKey, false)) continue;
                if (Vector3.Distance(c.transform.position, pos) <= range) return c.GetHoverName();
            }
            return null;
        }

        /// <summary>
        /// この人の前の成れの果てがまだ立っているか。倒された・崩れた知らせを受けると記録は消える。
        /// 🔴 ZDO が手元に見えないことでは判断しない（成れの果ては別の区画に居ることがある）。崩れる時刻だけで見る。
        /// </summary>
        internal static bool HasLiving(Player me, out string key)
        {
            key = null;
            if (me == null || !me.m_customData.TryGetValue(LiveKey(), out string rec) || string.IsNullOrEmpty(rec)) return false;
            string[] p = rec.Split('|');
            if (p.Length != 2 || !long.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long until) || Now >= until)
            {
                me.m_customData.Remove(LiveKey());
                return false;
            }
            key = p[0];
            return true;
        }

        /// <summary>成れの果ての体を出す（ZDO への書き込みは Bind）。自己検査からも呼ぶ。</summary>
        internal static Character Spawn(Vector3 at, Quaternion rot, int level, out string why)
        {
            why = null;
            GameObject prefab = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab(SwampRevenantConfig.PrefabName) : null;
            if (prefab == null || prefab.GetComponent<Character>() == null || prefab.GetComponent<Character>() is Player)
            {
                why = "prefab が無い・生き物でない: " + SwampRevenantConfig.PrefabName;
                return null;
            }
            GameObject go = UnityEngine.Object.Instantiate(prefab, at, rot);
            Character c = go.GetComponent<Character>();
            ZNetView nv = go.GetComponent<ZNetView>();
            if (c == null || nv == null || nv.GetZDO() == null)
            {
                why = "出した体に ZNetView が無い";
                if (nv != null && nv.GetZDO() != null) ZNetScene.instance.Destroy(go); else UnityEngine.Object.Destroy(go);
                return null;
            }
            // 🔴 星の抽選（CreatureLevels）が SetLevel の前置きで振り直すので止める（繁殖と同じ手）。レベル1でも明示して固める
            CreatureLevels.SuppressRoll = true;
            try { c.SetLevel(level); }
            finally { CreatureLevels.SuppressRoll = false; }
            BaseAI ai = go.GetComponent<BaseAI>();
            if (ai != null) ai.SetPatrolPoint();
            return c;
        }

        /// <summary>成れの果てと墓標の ZDO に印を書き、目印の部品を付ける。返り値は成れの果ての鍵。</summary>
        internal static string Bind(Character rv, long ownerId, string ownerName, ZDO tomb, long until, string lost)
        {
            ZNetView nv = rv.GetComponent<ZNetView>();
            ZDO zdo = nv.GetZDO();
            zdo.Set(ZDOVars.s_overrideHoverName, Label(ownerName));
            zdo.Set(KOwner, ownerId);
            zdo.Set(KName, ownerName ?? "");
            zdo.Set(KUntil, until);
            zdo.Set(KLost, lost ?? "");
            string key = "rv" + Guid.NewGuid().ToString("N").Substring(0, 16);
            zdo.Set(KKey, key);
            zdo.Set(KTomb, tomb != null ? tomb.m_uid : ZDOID.None);
            if (tomb != null)
            {
                tomb.Set(KGuard, key);
                tomb.Set(KUntil, until);
                tomb.Set(KName, ownerName ?? "");
            }
            Mark(rv.gameObject);
            return key;
        }

        internal static void Mark(GameObject go)
        {
            if (go == null) return;
            if (go.GetComponent<SwampRevenantMark>() == null) go.AddComponent<SwampRevenantMark>();
            MonsterAI ai = go.GetComponent<MonsterAI>();
            float chase = SwampRevenantConfig.Chase;
            if (ai != null && chase > 0f) ai.m_maxChaseDistance = chase;
        }

        // ------------------------------------------------------------------
        // ③ 墓標の封印（どの端末でも同じ判定）
        // ------------------------------------------------------------------

        /// <summary>墓標が成れの果てに守られているか。守り手の名前と、崩れるまでの残り秒も返す。</summary>
        internal static bool IsGuarded(ZDO tomb, out string ownerName, out float secondsLeft)
        {
            ownerName = null;
            secondsLeft = 0f;
            if (tomb == null) return false;
            string guard = tomb.GetString(KGuard, "");
            if (string.IsNullOrEmpty(guard)) return false;
            long until = tomb.GetLong(KUntil, 0L);
            long now = Now;
            if (until <= 0L || now >= until) return false;
            // 🔴 成れの果ての ZDO が手元に無いことでは開けない（別の区画に居ることがある）。
            //    倒された印は、知らせを受けた端末の SeenGone と、倒した端末が墓標の ZDO に書く KGuard=None で見る。
            if (SeenGone.ContainsKey(guard)) return false;
            ownerName = tomb.GetString(KName, "");
            secondsLeft = (float)((until - now) / (double)TimeSpan.TicksPerSecond);
            return true;
        }

        internal static bool IsGuarded(Component tombOrContainer, out string ownerName, out float secondsLeft)
        {
            ownerName = null;
            secondsLeft = 0f;
            if (tombOrContainer == null || !SwampRevenantConfig.On) return false;
            if (tombOrContainer.GetComponent<TombStone>() == null) return false;
            ZNetView nv = tombOrContainer.GetComponent<ZNetView>();
            if (nv == null || !nv.IsValid()) return false;
            return IsGuarded(nv.GetZDO(), out ownerName, out secondsLeft);
        }

        internal static string GuardLine(string ownerName, float secondsLeft)
        {
            int min = Mathf.Max(1, Mathf.CeilToInt(secondsLeft / 60f));
            return $"{Label(ownerName)}が墓標を守っている（倒せば開く・あと{min}分で崩れる）";
        }

        // ------------------------------------------------------------------
        // ④ 倒された・崩れた
        // ------------------------------------------------------------------

        /// <summary>成れの果てが倒された（持ち主の端末の Character.OnDeath の冒頭）。</summary>
        internal static void OnSlain(Character c, ZDO zdo)
        {
            string key = RvKey(zdo);
            long owner = zdo.GetLong(KOwner, 0L);
            string name = zdo.GetString(KName, "");
            string lost = zdo.GetString(KLost, "");
            // 崩れる時刻を過ぎてから倒した（誰も近くに居なくて崩れ損ねていた）ときは「崩れた」扱い＝スキルは戻らない
            bool inTime = Now < zdo.GetLong(KUntil, long.MaxValue);
            Plugin.Log.LogInfo(Tag + $"倒された: {Label(name)} 鍵={key} " + (inTime ? $"戻すスキル {(string.IsNullOrEmpty(lost) ? "なし" : lost)}" : "崩れる時刻を過ぎていたので戻さない"));
            // 墓標の封印をその場で解く（後から入った人・知らせを取りこぼした端末にも効く）。倒した人は墓標の近くに居る
            ZDO tomb = FindTomb(zdo, key);
            if (tomb != null)
            {
                if (!tomb.IsOwner()) tomb.SetOwner(ZDOMan.GetSessionID());
                tomb.Set(KGuard, "");
            }
            Broadcast(RpcGone, key, owner, inTime ? lost : "", name, c.transform.position, inTime);
        }

        /// <summary>この成れの果てが守る墓標の ZDO（番号の近道 → 読み込まれている墓標を鍵で探す）。</summary>
        private static ZDO FindTomb(ZDO rv, string key)
        {
            ZDOID tid = rv.GetZDOID(KTomb);
            ZDO t = !tid.IsNone() && ZDOMan.instance != null ? ZDOMan.instance.GetZDO(tid) : null;
            if (t != null && t.GetString(KGuard, "") == key) return t;
            foreach (TombStone ts in UnityEngine.Object.FindObjectsOfType<TombStone>())
            {
                ZNetView nv = ts != null ? ts.GetComponent<ZNetView>() : null;
                if (nv != null && nv.IsValid() && nv.GetZDO().GetString(KGuard, "") == key) return nv.GetZDO();
            }
            return null;
        }

        /// <summary>時間切れで崩す（持ち主の端末だけ）。倒されたのではないので、スキルは戻らない。</summary>
        internal static void Crumble(GameObject go, ZNetView nv)
        {
            ZDO zdo = nv.GetZDO();
            string key = RvKey(zdo);
            string name = zdo.GetString(KName, "");
            Vector3 pos = go.transform.position;
            Character c = go.GetComponent<Character>();
            // 死の演出から、ラグドール（落とし物を出す体）以外だけを出す
            if (c != null && c.m_deathEffects != null && c.m_deathEffects.m_effectPrefabs != null)
            {
                foreach (EffectList.EffectData e in c.m_deathEffects.m_effectPrefabs)
                {
                    if (e == null || !e.m_enabled || e.m_prefab == null || e.m_prefab.GetComponent<Ragdoll>() != null) continue;
                    try { UnityEngine.Object.Instantiate(e.m_prefab, pos, go.transform.rotation); } catch { }
                }
            }
            Plugin.Log.LogInfo(Tag + $"時間切れで崩れた: {Label(name)} 鍵={key}");
            Broadcast(RpcGone, key, zdo.GetLong(KOwner, 0L), "", name, pos, false);
            ZNetScene.instance.Destroy(go);
        }

        // ------------------------------------------------------------------
        // ⑤ 全員への知らせ（ZRoutedRpc・中身は ZPackage 1つ）
        // ------------------------------------------------------------------

        internal static void RegisterRpcs()
        {
            if (ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.Register<ZPackage>(RpcRise, RPC_Rise);
            ZRoutedRpc.instance.Register<ZPackage>(RpcGone, RPC_Gone);
            ZRoutedRpc.instance.Register<ZPackage>(RpcAsk, RPC_Ask);
            ZRoutedRpc.instance.Register<ZPackage>(RpcPaid, RPC_Paid);
            ZRoutedRpc.instance.Register<ZPackage>(RpcAck, RPC_Ack);
        }

        private static void Broadcast(string rpc, string key, long owner, string lost, string name, Vector3 pos, bool slain)
        {
            if (ZRoutedRpc.instance == null) return;
            var pkg = new ZPackage();
            pkg.Write(key ?? "");
            pkg.Write(owner);
            pkg.Write(lost ?? "");
            pkg.Write(name ?? "");
            pkg.Write(pos);
            pkg.Write(slain);
            ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, rpc, pkg);
        }

        private static void Read(ZPackage pkg, out string key, out long owner, out string lost, out string name, out Vector3 pos, out bool slain)
        {
            key = pkg.ReadString();
            owner = pkg.ReadLong();
            lost = pkg.ReadString();
            name = pkg.ReadString();
            pos = pkg.ReadVector3();
            slain = pkg.ReadBool();
        }

        private static long LocalId()
        {
            // 🔴 体（Player）が無い間（死んで復活を待つ間）も本人と分かるよう、プロファイルの ID を先に見る。
            //    墓標の持ち主（TombStone.Setup）も成れの果ての KOwner も、この ID で書かれている。
            if (ZNet.instance != null && ZNet.instance.IsDedicated()) return 0L;
            PlayerProfile pp = Game.instance != null ? Game.instance.GetPlayerProfile() : null;
            if (pp != null) return pp.GetPlayerID();
            Player me = Player.m_localPlayer;
            return me != null ? me.GetPlayerID() : 0L;
        }

        private static void RPC_Rise(long sender, ZPackage pkg)
        {
            try
            {
                Read(pkg, out string key, out long owner, out _, out string name, out Vector3 pos, out _);
                Player me = Player.m_localPlayer;
                if (me == null) return;
                if (owner != LocalId())
                    me.Message(MessageHud.MessageType.TopLeft, $"{name}が沼で倒れ、成れの果てが起き上がった。倒せば墓標が開き、{name}の力が戻る");
                if (Minimap.instance != null && !_pins.ContainsKey(key))
                    _pins[key] = Minimap.instance.AddPin(pos, Minimap.PinType.Icon3, Label(name), false, false, 0L);
            }
            catch (Exception e) { FirstN.Log("swamprv_rise", 3, Tag + "立った知らせの処理に失敗: " + e.Message); }
        }

        private static void RPC_Gone(long sender, ZPackage pkg)
        {
            try
            {
                Read(pkg, out string key, out long owner, out string lost, out string name, out _, out bool slain);
                SeenGone[key] = slain;
                if (_pins.TryGetValue(key, out Minimap.PinData pin))
                {
                    if (Minimap.instance != null && pin != null) Minimap.instance.RemovePin(pin);
                    _pins.Remove(key);
                }
                // 🔴 倒された知らせ（Everybody）は送り手 → サーバー → 各端末の順に回る＝サーバーは必ず受け取る。
                //    本人が居なくても渡せるよう、戻すスキルをサーバーが預かる（本人が受け取ったら Ack で消える）。
                //    🔴 送り手で「本人が居る」とは決めない: 成れの果ての ZDO は死んだ本人の端末で作られるので、復活待ちの間に
                //    仲間が倒しても送り手は本人になる。Ack が預かりより先に着いた鍵は _acked で覚えて預からない。
                if (slain && SwampRevenantConfig.Restore && !string.IsNullOrEmpty(lost) && ZNet.instance != null && ZNet.instance.IsServer())
                    ServerHold(key, owner, lost, name);
                Player me = Player.m_localPlayer;
                bool mine = owner != 0L && owner == LocalId();
                if (me == null)
                {
                    Plugin.Log.LogInfo(Tag + $"知らせを受け取った（{(slain ? "倒された" : "崩れた")}・鍵={key}・この端末に体は無い" +
                                       (mine && slain ? "・本人なので、次に出てきたときにサーバーへ尋ねる）" : "）"));
                    return;
                }
                if (!mine)
                {
                    if (slain && SwampRevenantConfig.Tell)
                        me.Message(MessageHud.MessageType.TopLeft, $"{Label(name)}が倒れた。墓標が開いた");
                    return;
                }
                // ここから下は死んだ本人の端末
                ForgetLive(me, key);
                if (!slain)
                {
                    me.Message(MessageHud.MessageType.TopLeft, "成れの果ては崩れて沼に還った。失った力は戻らない");
                    return;
                }
                if (!SwampRevenantConfig.Restore || string.IsNullOrEmpty(lost))
                {
                    me.Message(MessageHud.MessageType.Center, "成れの果てが倒れた。墓標が開いた");
                    return;
                }
                Receive(me, key, lost, "成れの果てが倒れた。沼で失った力が戻った");
            }
            catch (Exception e) { FirstN.Log("swamprv_gone", 3, Tag + "倒れた知らせの処理に失敗: " + e.Message); }
        }

        /// <summary>この鍵の記録を消す（倒された・崩れた・預かりを受け取った）。</summary>
        private static void ForgetLive(Player me, string key)
        {
            string lk = LiveKey();
            if (me.m_customData.TryGetValue(lk, out string rec) && rec != null && rec.StartsWith(key + "|", StringComparison.Ordinal))
                me.m_customData.Remove(lk);
        }

        /// <summary>戻すスキルを受け取る（同じ成れの果てで二重に戻さない）。受け取ったらサーバーへ Ack を返して預かりを消してもらう。</summary>
        private static void Receive(Player me, string key, string lost, string message)
        {
            long id = LocalId();
            if (me.m_customData.TryGetValue(CustomDone, out string done) && done == key)
            {
                Plugin.Log.LogInfo(Tag + $"同じ成れの果て（{key}）のスキルは戻し済み。二重に戻さない");
                SendToServer(RpcAck, key, id, "");
                return;
            }
            int n = Restore(me, lost);
            me.m_customData[CustomDone] = key;
            SendToServer(RpcAck, key, id, "");
            me.Message(MessageHud.MessageType.Center, $"{message}（{n}本のスキル）");
            Plugin.Log.LogInfo(Tag + $"スキルを戻した: {n} 本（{lost}）鍵={key}");
        }

        // ------------------------------------------------------------------
        // ⑥ 留守の間に倒されたとき（サーバーが預かり、本人が出てきたら尋ねて受け取る）
        // ------------------------------------------------------------------

        private sealed class Held
        {
            public long Owner;
            public string Lost;
            public string Name;
            public long At;   // 預かった時刻（UTC の Ticks）
        }

        private const int HeldDays = 30;
        private static Dictionary<string, Held> _held;
        private static readonly HashSet<string> _acked = new HashSet<string>(StringComparer.Ordinal);
        private static string _heldPath;

        /// <summary>預かりのファイル（サーバーだけ・ワールドごと）。ワールドがまだ無ければ null。</summary>
        internal static string HeldPath()
        {
            ZNet zn = ZNet.instance;
            if (zn == null || zn.GetWorld() == null) return null;
            return Path.Combine(BepInEx.Paths.ConfigPath, Path.Combine("Everheim",
                "swamp_revenant_held_" + zn.GetWorldUID().ToString(CultureInfo.InvariantCulture) + ".tsv"));
        }

        private static Dictionary<string, Held> HeldMap()
        {
            string path = HeldPath();
            if (_held != null && path == _heldPath) return _held;
            _held = new Dictionary<string, Held>(StringComparer.Ordinal);
            _heldPath = path;
            if (path == null || !File.Exists(path)) return _held;
            long cutoff = DateTime.UtcNow.Ticks - HeldDays * TimeSpan.TicksPerDay;
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (line.Length == 0 || line[0] == '#') continue;
                string[] c = line.Split('\t');
                if (c.Length < 5) continue;
                if (!long.TryParse(c[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long owner)) continue;
                if (!long.TryParse(c[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out long at) || at < cutoff) continue;
                _held[c[0]] = new Held { Owner = owner, Lost = c[2], Name = c[3], At = at };
            }
            return _held;
        }

        /// <summary>次に使うときファイルから読み直す（自己検査が「サーバーを再起動しても残るか」を見る）。</summary>
        internal static void ReloadHeld()
        {
            _held = null;
            _heldPath = null;
        }

        private static void SaveHeld()
        {
            if (_held == null || _heldPath == null) return;
            var sb = new StringBuilder();
            sb.Append("# 130_SwampRevenant: 留守の間に倒された成れの果ての「戻すスキル」。本人が受け取ると消える（")
              .Append(HeldDays).Append("日で捨てる）\n");
            sb.Append("# 鍵\t持ち主の PlayerID\t型番号=差\t名前\t預かった時刻（UTC の Ticks）\n");
            foreach (KeyValuePair<string, Held> kv in _held)
                sb.Append(kv.Key).Append('\t').Append(kv.Value.Owner.ToString(CultureInfo.InvariantCulture)).Append('\t')
                  .Append(kv.Value.Lost).Append('\t').Append(kv.Value.Name).Append('\t')
                  .Append(kv.Value.At.ToString(CultureInfo.InvariantCulture)).Append('\n');
            Directory.CreateDirectory(Path.GetDirectoryName(_heldPath));
            string tmp = _heldPath + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(_heldPath)) File.Delete(_heldPath);
            File.Move(tmp, _heldPath);
        }

        private static string Clean(string s) => string.IsNullOrEmpty(s) ? "" : s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

        /// <summary>サーバー: 倒された成れの果ての戻すスキルを預かる。</summary>
        internal static void ServerHold(string key, long owner, string lost, string name)
        {
            if (string.IsNullOrEmpty(key) || owner == 0L || string.IsNullOrEmpty(lost)) return;
            if (_acked.Contains(key)) { Plugin.Log.LogInfo(Tag + $"受け取り済みなので預からない: 鍵={key}"); return; }
            Dictionary<string, Held> map = HeldMap();
            if (_heldPath == null) return;
            map[key] = new Held { Owner = owner, Lost = Clean(lost), Name = Clean(name), At = DateTime.UtcNow.Ticks };
            SaveHeld();
            Plugin.Log.LogInfo(Tag + $"預かった: {Label(name)} 鍵={key} 戻すスキル {lost}（本人が受け取るまで）");
        }

        /// <summary>サーバー: この鍵を預かっているか（持ち主が合うときだけ）。</summary>
        internal static bool ServerLookup(string key, long owner, out string lost)
        {
            lost = "";
            if (string.IsNullOrEmpty(key) || !HeldMap().TryGetValue(key, out Held h) || h.Owner != owner) return false;
            lost = h.Lost;
            return true;
        }

        /// <summary>サーバー: 預かりを消す（持ち主が合うときだけ）。</summary>
        internal static bool ServerRelease(string key, long owner)
        {
            Dictionary<string, Held> map = HeldMap();
            if (!string.IsNullOrEmpty(key)) _acked.Add(key);   // 預かりより先に Ack が着いたとき用（この起動の間だけ覚える）
            if (string.IsNullOrEmpty(key) || !map.TryGetValue(key, out Held h) || h.Owner != owner) return false;
            map.Remove(key);
            SaveHeld();
            Plugin.Log.LogInfo(Tag + $"預かりを渡し終えた: 鍵={key}");
            return true;
        }

        /// <summary>鍵・持ち主・戻すスキルの3つを送る（宛先 0 以外はその端末、SendToServer はサーバー）。</summary>
        private static void SendTo(long target, string rpc, string key, long owner, string lost)
        {
            if (ZRoutedRpc.instance == null) return;
            var pkg = new ZPackage();
            pkg.Write(key ?? "");
            pkg.Write(owner);
            pkg.Write(lost ?? "");
            ZRoutedRpc.instance.InvokeRoutedRPC(target, rpc, pkg);
        }

        internal static void SendToServer(string rpc, string key, long owner, string lost)
        {
            if (ZRoutedRpc.instance == null || owner == 0L) return;
            var pkg = new ZPackage();
            pkg.Write(key ?? "");
            pkg.Write(owner);
            pkg.Write(lost ?? "");
            ZRoutedRpc.instance.InvokeRoutedRPC(rpc, pkg);   // 宛先を省くとサーバーへ（サーバー自身なら手元で処理）
        }

        /// <summary>本人: 出てきたとき、記録に残っている成れの果てが留守の間に倒されていないか、サーバーへ尋ねる。</summary>
        internal static void AskHeld(Player me)
        {
            if (me == null || me != Player.m_localPlayer || ZRoutedRpc.instance == null || ZNet.instance == null) return;
            // 🔴 ServerConfig が届く前でも尋ねる（OnSpawned は1回きり）。Everheim の無いサーバーは知らない RPC を黙って捨てる（ZRoutedRpc.HandleRoutedRPC）
            if (!me.m_customData.TryGetValue(LiveKey(), out string rec) || string.IsNullOrEmpty(rec)) return;
            string key = rec.Split('|')[0];
            long id = LocalId();
            if (string.IsNullOrEmpty(key) || id == 0L) return;
            SendToServer(RpcAsk, key, id, "");
            Plugin.Log.LogInfo(Tag + $"出てきたので、成れの果て（{key}）が留守の間に倒されていないかサーバーへ尋ねた");
        }

        private static void RPC_Ask(long sender, ZPackage pkg)
        {
            try
            {
                if (ZNet.instance == null || !ZNet.instance.IsServer()) return;
                string key = pkg.ReadString();
                long owner = pkg.ReadLong();
                ServerLookup(key, owner, out string lost);
                SendTo(sender, RpcPaid, key, owner, lost);   // 預かりが無ければ空で返す（本人は時間切れの記録を片づける）
            }
            catch (Exception e) { FirstN.Log("swamprv_ask", 3, Tag + "預かりを尋ねられたときの処理に失敗: " + e.Message); }
        }

        private static void RPC_Paid(long sender, ZPackage pkg)
        {
            try
            {
                string key = pkg.ReadString();
                long owner = pkg.ReadLong();
                string lost = pkg.ReadString();
                SeenPaid[key] = lost;
                Player me = Player.m_localPlayer;
                if (me == null || owner == 0L || owner != LocalId()) return;
                if (string.IsNullOrEmpty(lost))
                {
                    HasLiving(me, out _);   // 預かり無し: 崩れる時刻を過ぎた記録はここで片づく。まだなら立っている
                    return;
                }
                ForgetLive(me, key);
                Receive(me, key, lost, "留守の間に、成れの果てが倒されていた。沼で失った力が戻った");
            }
            catch (Exception e) { FirstN.Log("swamprv_paid", 3, Tag + "預かりの受け取りに失敗: " + e.Message); }
        }

        private static void RPC_Ack(long sender, ZPackage pkg)
        {
            try
            {
                if (ZNet.instance == null || !ZNet.instance.IsServer()) return;
                string key = pkg.ReadString();
                long owner = pkg.ReadLong();
                ServerRelease(key, owner);
            }
            catch (Exception e) { FirstN.Log("swamprv_ack", 3, Tag + "受け取りの返事の処理に失敗: " + e.Message); }
        }

        /// <summary>「型番号=差」を足し戻す。100 を超えない。戻した本数を返す。</summary>
        internal static int Restore(Player me, string lost)
        {
            if (me == null || string.IsNullOrEmpty(lost)) return 0;
            var map = ParseLost(lost);
            int n = 0;
            foreach (Skills.Skill s in me.GetSkills().GetSkillList())
            {
                if (s == null || s.m_info == null) continue;
                if (!map.TryGetValue((int)s.m_info.m_skill, out float d)) continue;
                s.m_level = Mathf.Min(100f, s.m_level + d);
                n++;
            }
            return n;
        }

        internal static Dictionary<int, float> ParseLost(string lost)
        {
            var map = new Dictionary<int, float>();
            if (string.IsNullOrEmpty(lost)) return map;
            foreach (string part in lost.Split(','))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) continue;
                if (int.TryParse(part.Substring(0, eq), NumberStyles.Integer, CultureInfo.InvariantCulture, out int t)
                    && float.TryParse(part.Substring(eq + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out float d) && d > 0f)
                    map[t] = d;
            }
            return map;
        }
    }

    /// <summary>成れの果ての目印。持ち主の端末で、崩れる時刻を過ぎたら崩す。</summary>
    public class SwampRevenantMark : MonoBehaviour
    {
        private ZNetView _nv;
        private float _next;

        private void Awake()
        {
            _nv = GetComponent<ZNetView>();
            // 🔴 最初の Update ですぐ確かめる。誰も近くにいない区画では体が外れて崩れる処理が走らず、
            //    崩れる時刻を過ぎた ZDO が残る。次に誰かが近づいて読み込まれた瞬間に崩す（2秒待つと、その間は殴ってくる）。
            _next = Time.time;
        }

        private void Update()
        {
            if (Time.time < _next) return;
            _next = Time.time + 2f;
            try
            {
                if (_nv == null || !_nv.IsValid() || !_nv.IsOwner()) return;
                long until = _nv.GetZDO().GetLong(SwampRevenant.KUntil, 0L);
                if (until > 0L && SwampRevenant.Now >= until) SwampRevenant.Crumble(gameObject, _nv);
            }
            catch (Exception e) { FirstN.Log("swamprv_mark", 3, SwampRevenant.Tag + "崩す処理に失敗: " + e.Message); }
        }
    }

    // ----------------------------------------------------------------------
    // Harmony の当て先
    // ----------------------------------------------------------------------

    /// <summary>① 死ぬ前のスキルを控える（63_DeathPenalty の前置きより先）。</summary>
    [HarmonyPatch(typeof(Skills), nameof(Skills.OnDeath))]
    public static class Skills_OnDeath_SwampRevenant
    {
        [HarmonyPriority(Priority.First)]
        private static void Prefix(Skills __instance)
        {
            try { SwampRevenant.SnapshotSkills(__instance); }
            catch (Exception e) { FirstN.Log("swamprv_snap", 3, SwampRevenant.Tag + "スキルを控えられなかった: " + e.Message); }
        }

        /// <summary>
        /// 🔴 後置きではなく最後の Finalizer で数える。Smoothbrain の mod（Farming など12本）は前置きで自分のスキルを
        /// 一覧から外し、Finalizer で戻す（Farming.dll を ilspycmd で確認）。後置きの時点ではそのスキルが一覧に無く、
        /// 減った分が控えに入らず、成れの果てを倒しても戻らなかった。
        /// </summary>
        [HarmonyPriority(Priority.Last)]
        private static void Finalizer(Skills __instance)
        {
            try { SwampRevenant.DiffSkills(__instance); }
            catch (Exception e) { FirstN.Log("swamprv_diff", 3, SwampRevenant.Tag + "下がったスキルを数えられなかった: " + e.Message); }
        }
    }

    /// <summary>① 自分の死で作られた墓標を控える（バニラも 65_DeathDrops も最後に Setup を呼ぶ）。</summary>
    [HarmonyPatch(typeof(TombStone), nameof(TombStone.Setup))]
    public static class TombStone_Setup_SwampRevenant
    {
        private static void Postfix(TombStone __instance, long ownerUID)
        {
            try { SwampRevenant.NoteTomb(__instance, ownerUID); }
            catch (Exception e) { FirstN.Log("swamprv_tomb", 3, SwampRevenant.Tag + "墓標を控えられなかった: " + e.Message); }
        }
    }

    /// <summary>② 死亡処理の最後に、沼なら成れの果てを立てる。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.OnDeath))]
    public static class Player_OnDeath_SwampRevenant
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Player __instance)
        {
            if (__instance == null || __instance != Player.m_localPlayer) return;
            try { SwampRevenant.OnLocalDeath(__instance); }
            catch (Exception e) { Plugin.Log.LogError(SwampRevenant.Tag + "成れの果てを立てる途中で失敗: " + e); }
        }
    }

    /// <summary>③ 守られている墓標は開かない（理由を画面の真ん中に出す）。</summary>
    [HarmonyPatch(typeof(TombStone), nameof(TombStone.Interact))]
    public static class TombStone_Interact_SwampRevenant
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(TombStone __instance, Humanoid character, bool hold, ref bool __result)
        {
            try
            {
                if (hold) return true;
                if (!SwampRevenant.IsGuarded(__instance, out string owner, out float left)) return true;
                if (character != null) character.Message(MessageHud.MessageType.Center, SwampRevenant.GuardLine(owner, left));
                __result = false;
                return false;
            }
            catch (Exception e) { FirstN.Log("swamprv_interact", 3, SwampRevenant.Tag + "封印の判定に失敗（開ける）: " + e.Message); return true; }
        }
    }

    /// <summary>③ 墓標の説明に守り手を足す。</summary>
    [HarmonyPatch(typeof(TombStone), nameof(TombStone.GetHoverText))]
    public static class TombStone_GetHoverText_SwampRevenant
    {
        private static void Postfix(TombStone __instance, ref string __result)
        {
            try
            {
                if (string.IsNullOrEmpty(__result)) return;
                if (!SwampRevenant.IsGuarded(__instance, out string owner, out float left)) return;
                __result += "\n<color=#FF6060>" + SwampRevenant.GuardLine(owner, left) + "</color>";
            }
            catch (Exception e) { FirstN.Log("swamprv_hover", 3, SwampRevenant.Tag + "墓標の説明に失敗: " + e.Message); }
        }
    }

    /// <summary>
    /// ③ 墓標の箱の権限。Container.Interact・TakeAll と QuickStackStore の周りの補充が同じ判定を通るので、
    /// TombStone.Interact を経ない取り出しも塞ぐ。
    /// </summary>
    [HarmonyPatch(typeof(Container), "CheckAccess", new Type[] { typeof(long) })]
    public static class Container_CheckAccess_SwampRevenant
    {
        // 🔴 最後に走らせる: Server Devcommands の後置き（AccessPrivateChests）が false を true に戻しても、守られた墓標は閉じたまま。
        // 🔴 素通し型（bool を返す）にする。HarmonyX は void の後置きを全部走らせてから素通し型を走らせるので
        //    （HarmonyManipulator の後置きの2つのループ）、void のままだと優先度 Last でも devcommands の素通し型に上書きされる
        //    （複製の1回目で「守られている墓標の箱は開かない」が「開けた」になった・2026-10-30）。
        [HarmonyPriority(Priority.Last)]
        private static bool Postfix(bool result, Container __instance)
        {
            if (!result) return false;
            try { if (SwampRevenant.IsGuarded(__instance, out _, out _)) return false; }
            catch (Exception e) { FirstN.Log("swamprv_access", 3, SwampRevenant.Tag + "箱の権限の判定に失敗（開ける）: " + e.Message); }
            return true;
        }
    }

    /// <summary>④ 読み込まれた成れの果てに目印を付ける（ほかの端末・入り直したとき）。</summary>
    [HarmonyPatch(typeof(Character), "Awake")]
    public static class Character_Awake_SwampRevenant
    {
        private static void Postfix(Character __instance, ZNetView ___m_nview)
        {
            try
            {
                if (__instance == null || __instance is Player || ___m_nview == null) return;
                ZDO zdo = ___m_nview.GetZDO();
                if (zdo == null || zdo.GetLong(SwampRevenant.HOwner, 0L) == 0L) return;
                SwampRevenant.Mark(__instance.gameObject);
            }
            catch (Exception e) { FirstN.Log("swamprv_awake", 3, SwampRevenant.Tag + "目印を付けられなかった: " + e.Message); }
        }
    }

    /// <summary>④ 倒された成れの果てを全員に知らせる（持ち主の端末だけ）。</summary>
    [HarmonyPatch(typeof(Character), nameof(Character.OnDeath))]
    public static class Character_OnDeath_SwampRevenant
    {
        private static void Prefix(Character __instance, ZNetView ___m_nview)
        {
            try
            {
                if (__instance == null || __instance is Player) return;
                if (___m_nview == null || !___m_nview.IsValid() || !___m_nview.IsOwner()) return;
                ZDO zdo = ___m_nview.GetZDO();
                if (zdo == null || zdo.GetLong(SwampRevenant.HOwner, 0L) == 0L) return;
                SwampRevenant.OnSlain(__instance, zdo);
            }
            catch (Exception e) { FirstN.Log("swamprv_death", 3, SwampRevenant.Tag + "倒された処理に失敗: " + e.Message); }
        }
    }

    /// <summary>⑥ 本人が出てきたとき（ログイン・復活）、留守の間に成れの果てが倒されていないかサーバーへ尋ねる。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class Player_OnSpawned_SwampRevenant
    {
        private static void Postfix(Player __instance)
        {
            try { SwampRevenant.AskHeld(__instance); }
            catch (Exception e) { FirstN.Log("swamprv_spawn", 3, SwampRevenant.Tag + "出てきたときの問い合わせに失敗: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Game), "Start")]
    public static class Game_Start_SwampRevenant
    {
        private static void Postfix()
        {
            try { SwampRevenant.RegisterRpcs(); }
            catch (Exception e) { Plugin.Log.LogWarning(SwampRevenant.Tag + "知らせの登録に失敗: " + e.Message); }
        }
    }

    /// <summary>ワールドに入った時点で、効いている値を1行出す（検査がログで拾えるように）。</summary>
    [HarmonyPatch(typeof(ZNetScene), "Awake")]
    public static class ZNetScene_Awake_SwampRevenant
    {
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(ZNetScene __instance)
        {
            try
            {
                if (SwampRevenantConfig.Enabled == null) return;
                string prefab = SwampRevenantConfig.PrefabName;
                bool ok = __instance != null && __instance.GetPrefab(prefab) != null;
                Plugin.Log.LogInfo(SwampRevenant.Tag + $"ready on={(SwampRevenantConfig.On ? 1 : 0)} prefab={prefab}{(ok ? "" : "(missing)")}" +
                                   $" lv={SwampRevenantConfig.LevelNow} min={SwampRevenantConfig.Minutes:0.#} restore={(SwampRevenantConfig.Restore ? 1 : 0)}" +
                                   $" boss={SwampRevenantConfig.BossRange:0} chase={SwampRevenantConfig.Chase:0} announce={(SwampRevenantConfig.Tell ? 1 : 0)}");
            }
            catch (Exception e) { FirstN.Log("swamprv_ready", 1, SwampRevenant.Tag + "ready の行を出せなかった: " + e.Message); }
        }
    }
}
