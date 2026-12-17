using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ボスを「進行ゲート」としてメカニクスで成立させる仕組み。
    ///
    /// 狙い（作者の案 2026-09-09）:
    ///   「ボスは決めた日にしか殴らない」というルールは、破ろうと思えば破れる。
    ///   ルールで縛るのではなく、**ボス自体を人数が要る難易度にして自然にゲートにする**。
    ///
    /// 効かせ方は2つ。
    ///   1. ボスの最大HPを倍率で引き上げる
    ///   2. 🔴 **プレイヤーが死ぬたびにボスが回復する** — これが本命。
    ///
    ///      回復量は人数で割らない（作者の判断 2026-09-09・DECISIONS [V-012追記]）。
    ///      つまり人数が増えるほど延べ死亡回数も増え、**大人数ほど厳しくなる**。
    ///      これは欠陥ではなく意図した仕様で、この機構の意味は次のとおり:
    ///
    ///        ボスは「人数を集めれば勝てる」相手ではない。
    ///        **全員が死なずに立ち回れて初めて勝てる。**
    ///
    ///      人数ではなく練度と準備をゲートにする。半端な装備で突っ込むと、
    ///      人がいるほど死亡が積み上がって詰む。「まだ早い」を戦闘そのものが教える。
    ///
    /// 参照したメソッドはすべて assembly_valheim.dll (refs\pre1.0_build21981559) を
    /// AsmDump で実際に読んで実在を確認している（記憶で書いていない）:
    ///   Player::OnDeath Void ()                                   ← Family(protected)
    ///   Character::IsBoss Boolean ()                              ← Public
    ///   Character::Heal Void (Single, Boolean)                    ← Public
    ///   Character::GetMaxHealth Single ()                         ← Public
    ///   Character::SetMaxHealth Void (Single)                     ← Public
    ///   Character::GetCharactersInRange Void (Vector3, Single, List&lt;Character&gt;)  ← Public Static
    /// </summary>
    internal static class BossGateConfig
    {
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<float> HealPercentOnPlayerDeath;
        public static ConfigEntry<float> HealRadius;
        public static ConfigEntry<float> BossMaxHealthMultiplier;

        // 68_MiniBoss — 沼のサブボスを「最初から居る」「再召喚の品を軽く」する（DECISIONS [V-165追記] #22）。
        public const string MiniBossSection = "68_MiniBoss";
        public static ConfigEntry<bool> MiniBossEnabled;
        public static ConfigEntry<string> PrespawnBosses;
        public static ConfigEntry<float> PrespawnRange;
        public static ConfigEntry<string> OfferingItem;
        public static ConfigEntry<int> OfferingCount;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(
                "BossGate", "Enabled", true,
                "ボスを進行ゲートとして強化する仕組み全体のON/OFF。");

            HealPercentOnPlayerDeath = config.Bind(
                "BossGate", "HealPercentOnPlayerDeath", 10f,
                new ConfigDescription(
                    "プレイヤーが1人死ぬたびに、周囲のボスが最大HPの何%回復するか。0 で無効。",
                    new AcceptableValueRange<float>(0f, 100f)));

            HealRadius = config.Bind(
                "BossGate", "HealRadius", 100f,
                new ConfigDescription(
                    "死んだプレイヤーから何メートル以内のボスを回復対象にするか。" +
                    "離れた場所のボスまで回復させないための制限。",
                    new AcceptableValueRange<float>(10f, 500f)));

            BossMaxHealthMultiplier = config.Bind(
                "BossGate", "BossMaxHealthMultiplier", 1.0f,
                new ConfigDescription(
                    "ボスの最大HPの倍率。1.0 で変更なし。" +
                    "🔴 既に生成済みのボスには効かない（次に湧いた個体から）。",
                    new AcceptableValueRange<float>(0.5f, 10f)));

            // 回復は死んだ本人のクライアントで走るので、サーバーの値を配って全員に同じ値を効かせる（[V-158]）。
            ServerConfig.Register("bgOn", () => Enabled.Value ? "1" : "0");
            ServerConfig.Register("bgPct", () => ServerConfig.Num(HealPercentOnPlayerDeath.Value));
            ServerConfig.Register("bgRad", () => ServerConfig.Num(HealRadius.Value));

            MiniBossEnabled = config.Bind(
                MiniBossSection, "Enabled", true,
                "沼のサブボスを「最初から居る」「再召喚の品を軽く」する仕組みのON/OFF（[V-165追記] #22）。");
            PrespawnBosses = config.Bind(
                MiniBossSection, "PrespawnBosses", "BossVrykolathas_TW",
                "対象にするボスの prefab 名（カンマ区切り）。祭壇の m_bossPrefab がこの名前のものだけ触る。" +
                "バニラの祭壇には触れない。");
            PrespawnRange = config.Bind(
                MiniBossSection, "PrespawnRange", 60f,
                new ConfigDescription(
                    "祭壇から何メートル以内にプレイヤーが来たら、最初から居る個体を出すか。" +
                    "同じボスが既に居るかを見る半径にも使う。",
                    new AcceptableValueRange<float>(10f, 200f)));
            OfferingItem = config.Bind(
                MiniBossSection, "OfferingItem", "TrophyWraith",
                "再召喚に捧げる品の prefab 名（死霊のトロフィー）。");
            OfferingCount = config.Bind(
                MiniBossSection, "OfferingCount", 3,
                new ConfigDescription("再召喚に捧げる品の個数（2026-10-30 作者「再召喚を重くし」で 3。前は [V-165追記] #22 の 1）。",
                    new AcceptableValueRange<int>(1, 20)));

            // 出すのも捧げ物の照合もクライアントで走るので、サーバーの値を配る（[V-158]）。
            ServerConfig.Register("mbOn", () => MiniBossEnabled.Value ? "1" : "0");
            ServerConfig.Register("mbPre", () => PrespawnBosses.Value);
            ServerConfig.Register("mbRng", () => ServerConfig.Num(PrespawnRange.Value));
            ServerConfig.Register("mbItem", () => OfferingItem.Value);
            ServerConfig.Register("mbCnt", () => ServerConfig.Num(OfferingCount.Value));

            Plugin.Log.LogInfo(
                $"[Everheim/BossGate] {MiniBossSection}: 有効={(MiniBossEnabled.Value ? "ON" : "OFF")} " +
                $"最初から居る 対象={PrespawnBosses.Value} 範囲={ServerConfig.Num(PrespawnRange.Value)}m／" +
                $"再召喚の品={OfferingItem.Value}×{OfferingCount.Value}");
        }

        public static bool MiniBossOn()
        {
            return ServerConfig.GetInt("mbOn", MiniBossEnabled.Value ? 1 : 0) == 1;
        }

        /// <summary>このボス prefab 名が対象リストにあるか。</summary>
        public static bool IsTargetBoss(string prefabName)
        {
            if (string.IsNullOrEmpty(prefabName))
                return false;
            string list = ServerConfig.GetString("mbPre", PrespawnBosses.Value) ?? "";
            foreach (string raw in list.Split(','))
            {
                if (raw.Trim() == prefabName)
                    return true;
            }
            return false;
        }
    }

    /// <summary>プレイヤーが死んだら、近くのボスを回復させる。</summary>
    [HarmonyPatch(typeof(Player), "OnDeath")]
    public static class Player_OnDeath_BossHeal
    {
        // 毎回 new すると死ぬたびにゴミが出るので使い回す。
        private static readonly List<Character> Nearby = new List<Character>();

        private static void Postfix(Player __instance)
        {
            if (ServerConfig.GetInt("bgOn", BossGateConfig.Enabled.Value ? 1 : 0) != 1)
                return;

            float percent = ServerConfig.GetFloat("bgPct", BossGateConfig.HealPercentOnPlayerDeath.Value);
            if (percent <= 0f || __instance == null)
                return;

            // 🔴 **死んだ本人のクライアントで回復させる**（2026-09-18 修正・敵対レビュー B-4・[V-158]）。
            //    旧版は「サーバーでだけ」にしていたが、Player.OnDeath はプレイヤーの持ち主（本人の PC）でしか
            //    呼ばれない（Character.CustomFixedUpdate の IsOwner の中の CheckDeath から。Player.OnDeath も
            //    持ち主でなければ即 return）。専用サーバーでは条件を満たす場所が無く、**一度も発火していなかった**。
            //    本人の PC で1回だけ走るので、人数ぶんの多重回復にはならない。
            //    ボスの持ち主が別の PC でも、Character.Heal は持ち主へ RPC_Heal を送るので届く（逆コンパイルで確認）。
            if (__instance != Player.m_localPlayer)
                return;

            Nearby.Clear();
            Character.GetCharactersInRange(
                __instance.transform.position,
                ServerConfig.GetFloat("bgRad", BossGateConfig.HealRadius.Value),
                Nearby);

            foreach (Character character in Nearby)
            {
                if (character == null || !character.IsBoss() || character.IsDead())
                    continue;

                // 最初から居る個体は BossGate の回復対象から外す（企画 swamp_miniboss_access.md §2-0 B1）。
                if (MiniBoss.IsPrespawned(character))
                    continue;

                float amount = character.GetMaxHealth() * (percent / 100f);
                character.Heal(amount, false);

                Plugin.Log.LogInfo(
                    $"[Everheim/BossGate] '{__instance.GetPlayerName()}' が倒れたため " +
                    $"ボスが {amount:F0} 回復 " +
                    $"({character.GetHealth():F0}/{character.GetMaxHealth():F0})");
            }

            Nearby.Clear();
        }
    }

    /// <summary>ボスの最大HPを倍率で引き上げる。</summary>
    [HarmonyPatch(typeof(Character), "Awake")]
    public static class Character_Awake_BossHealth
    {
        private static void Postfix(Character __instance)
        {
            if (!BossGateConfig.Enabled.Value)
                return;

            float multiplier = BossGateConfig.BossMaxHealthMultiplier.Value;
            if (Mathf.Approximately(multiplier, 1f) || __instance == null || !__instance.IsBoss())
                return;

            // 🔴 サーバー側だけ。クライアントでも掛けると倍率が二乗になる。
            if (ZNet.instance != null && !ZNet.instance.IsServer())
                return;

            float before = __instance.GetMaxHealth();
            __instance.SetMaxHealth(before * multiplier);

            Plugin.Log.LogInfo(
                $"[Everheim/BossGate] ボスのHPを {before:F0} → {before * multiplier:F0} " +
                $"({multiplier}倍) に強化");
        }
    }

    /// <summary>
    /// 68_MiniBoss — 沼のサブボス（ヴリコラカス）を「最初から居る」ようにし、再召喚の品を軽くする。
    ///
    /// 決裁: DECISIONS [V-165追記] #22「ミニボスは最初から居る（②段目から入る）／再召喚は死霊のトロフィー1個」。
    /// 仕様: docs/design/swamp_miniboss_access.md §2-0（安全版）・§2-2（B の仕様）・§3。
    ///   ・近づいたら1回だけ出す。印は祭壇の LocationProxy の ZDO（OfferingBowl.m_nview）に立てる。出した後に立てる
    ///   ・攻撃されるまで待機（MonsterAI の眠り。起こすのは被弾だけ）
    ///   ・トロフィーしか落とさない／BossGate の回復対象外／同じボスが近くに居れば出さない・捧げ物も受けない
    ///   ・出現の知らせ（BaseAI.m_spawnMessage）を出さない
    /// 当たり先は 1.0 の assembly_valheim.dll を逆コンパイルして確認した:
    ///   OfferingBowl.Start/UseItem/GetSpawnPosition(private)/m_nview(private)/m_bossPrefab/m_bossItem/m_bossItems
    ///   BaseAI.Awake が「その ZDO で初めて起きたとき」に m_spawnMessage を全員へ出す
    ///   MonsterAI.UpdateSleep は m_wakeupRange=0・m_noiseWakeup=false なら近づいても起きない。OnDamaged で Wakeup
    ///   CharacterDrop.OnDeath → GenerateDropList → DropItems
    /// </summary>
    internal static class MiniBoss
    {
        /// <summary>祭壇（LocationProxy）の ZDO に立てる印。</summary>
        public const string AltarKey = "everheim_prespawned";
        /// <summary>最初から居る個体（ボス本体）の ZDO に立てる印。</summary>
        public const string BossKey = "everheim_prespawned_boss";

        private static readonly List<Character> Nearby = new List<Character>();

        public static bool IsPrespawned(Character c)
        {
            if (c == null)
                return false;
            ZNetView nview = c.GetComponent<ZNetView>();
            if (nview == null || !nview.IsValid())
                return false;
            return nview.GetZDO().GetBool(BossKey, false);
        }

        /// <summary>pos の半径内に、prefab 名が同じ生きたキャラが居るか。</summary>
        public static bool SameBossNearby(Vector3 pos, string prefabName, float radius)
        {
            Nearby.Clear();
            Character.GetCharactersInRange(pos, radius, Nearby);
            bool found = false;
            foreach (Character c in Nearby)
            {
                if (c != null && !c.IsDead() && Utils.GetPrefabName(c.gameObject) == prefabName)
                {
                    found = true;
                    break;
                }
            }
            Nearby.Clear();
            return found;
        }

        /// <summary>最初から居る個体を「攻撃されるまで待機」にする（全端末で Awake のたびに掛け直す）。</summary>
        public static void ApplyDormant(Character c, bool setZdo)
        {
            MonsterAI ai = c != null ? c.GetComponent<MonsterAI>() : null;
            if (ai == null)
            {
                FirstN.Log("68_MiniBoss.noai", 3,
                    $"[Everheim/BossGate] 最初から居る: {(c != null ? c.name : "null")} に MonsterAI が無いので待機にできない");
                return;
            }
            ai.m_wakeupRange = 0f;
            ai.m_noiseWakeup = false;
            if (setZdo)
            {
                ai.m_sleeping = true;
                ZNetView nview = c.GetComponent<ZNetView>();
                if (nview != null && nview.IsValid())
                    nview.GetZDO().Set(ZDOVars.s_sleeping, true);
            }
        }
    }

    /// <summary>祭壇が作られたら、対象の祭壇にだけ見張りを付ける。</summary>
    [HarmonyPatch(typeof(OfferingBowl), "Start")]
    public static class OfferingBowl_Start_MiniBoss
    {
        private static void Postfix(OfferingBowl __instance)
        {
            if (__instance == null || __instance.m_bossPrefab == null)
                return;
            if (!BossGateConfig.MiniBossOn())
                return;
            if (!BossGateConfig.IsTargetBoss(__instance.m_bossPrefab.name))
                return;
            if (__instance.GetComponent<MiniBossPrespawner>() == null)
                __instance.gameObject.AddComponent<MiniBossPrespawner>();
        }
    }

    /// <summary>祭壇の所有者の端末で、数秒ごとに「近づいたか」を見て1回だけボスを出す。</summary>
    public class MiniBossPrespawner : MonoBehaviour
    {
        private const float Interval = 3f;
        private static readonly AccessTools.FieldRef<OfferingBowl, ZNetView> NviewRef =
            AccessTools.FieldRefAccess<OfferingBowl, ZNetView>("m_nview");
        private static readonly System.Reflection.MethodInfo GetSpawnPositionMethod =
            AccessTools.Method(typeof(OfferingBowl), "GetSpawnPosition");

        private OfferingBowl _bowl;

        private void Start()
        {
            _bowl = GetComponent<OfferingBowl>();
            InvokeRepeating(nameof(Check), Interval, Interval);
        }

        private void Check()
        {
            try
            {
                if (_bowl == null || _bowl.m_bossPrefab == null || !BossGateConfig.MiniBossOn())
                    return;
                string bossName = _bowl.m_bossPrefab.name;
                if (!BossGateConfig.IsTargetBoss(bossName))
                    return;

                ZNetView nview = NviewRef(_bowl);
                if (nview == null || !nview.IsValid() || !nview.IsOwner())
                    return;
                ZDO zdo = nview.GetZDO();
                if (zdo.GetBool(MiniBoss.AltarKey, false))
                    return;

                float range = ServerConfig.GetFloat("mbRng", BossGateConfig.PrespawnRange.Value);
                Vector3 altarPos = _bowl.transform.position;
                if (!Player.IsPlayerInRange(altarPos, range))
                    return;

                // 同じボスが既に居るなら出さない。印だけ立てて以後も出さない（B5・B11）。
                if (MiniBoss.SameBossNearby(altarPos, bossName, range))
                {
                    zdo.Set(MiniBoss.AltarKey, true);
                    Plugin.Log.LogInfo($"[Everheim/BossGate] 最初から居る: {bossName} が既に近くに居るので出さず、印だけ立てた");
                    return;
                }

                Vector3 pos = (Vector3)GetSpawnPositionMethod.Invoke(_bowl, null);
                Quaternion rot = (_bowl.m_spawnPoints != null && _bowl.m_spawnPoints.Count > 0 && _bowl.m_spawnPoints[0] != null)
                    ? _bowl.m_spawnPoints[0].transform.rotation
                    : Quaternion.identity;

                // 出現の知らせを出さない（B8）: BaseAI.Awake は複製の値を読むので、複製の間だけ prefab の文言を空にする。
                BaseAI prefabAi = _bowl.m_bossPrefab.GetComponent<BaseAI>();
                string savedMessage = prefabAi != null ? prefabAi.m_spawnMessage : null;
                GameObject boss;
                try
                {
                    if (prefabAi != null) prefabAi.m_spawnMessage = "";
                    boss = Instantiate(_bowl.m_bossPrefab, pos, rot);
                }
                finally
                {
                    if (prefabAi != null) prefabAi.m_spawnMessage = savedMessage;
                }

                Character character = boss.GetComponent<Character>();
                ZNetView bossView = boss.GetComponent<ZNetView>();
                if (bossView != null && bossView.IsValid())
                    bossView.GetZDO().Set(MiniBoss.BossKey, true);
                BaseAI ai = boss.GetComponent<BaseAI>();
                if (ai != null)
                    ai.SetPatrolPoint();
                MiniBoss.ApplyDormant(character, true);

                // 🔴 印は出した後に立てる（先に立てると、出す前にゾーンが外れたとき「印だけ立って出ない」）。
                zdo.Set(MiniBoss.AltarKey, true);

                Plugin.Log.LogInfo(
                    $"[Everheim/BossGate] 最初から居る: {bossName} を祭壇の近くに出した（{range:F0}m 以内に人・攻撃されるまで待機・トロフィーのみ）");
            }
            catch (System.Exception e)
            {
                FirstN.Log("68_MiniBoss.ex", 3, $"[Everheim/BossGate] 最初から居る の判定で例外: {e.GetType().Name}: {e.Message}");
            }
        }
    }

    /// <summary>最初から居る個体は、どの端末で読み込まれても「近づいても起きない」を掛け直す。</summary>
    [HarmonyPatch(typeof(MonsterAI), "Awake")]
    public static class MonsterAI_Awake_MiniBossDormant
    {
        private static void Postfix(MonsterAI __instance)
        {
            if (__instance == null || !BossGateConfig.MiniBossOn())
                return;
            Character c = __instance.GetComponent<Character>();
            if (c == null || !c.IsBoss() || !MiniBoss.IsPrespawned(c))
                return;
            MiniBoss.ApplyDormant(c, false);
        }
    }

    /// <summary>最初から居る個体はトロフィーしか落とさない（B13・B2）。</summary>
    [HarmonyPatch(typeof(CharacterDrop), nameof(CharacterDrop.GenerateDropList))]
    public static class CharacterDrop_GenerateDropList_MiniBoss
    {
        private static void Postfix(CharacterDrop __instance, List<KeyValuePair<GameObject, int>> __result)
        {
            if (__instance == null || __result == null || !BossGateConfig.MiniBossOn())
                return;
            Character c = __instance.GetComponent<Character>();
            if (c == null || !c.IsBoss() || !MiniBoss.IsPrespawned(c))
                return;
            int before = __result.Count;
            __result.RemoveAll(kv => kv.Key == null || !kv.Key.name.StartsWith("Trophy"));
            Plugin.Log.LogInfo($"[Everheim/BossGate] 最初から居る個体のドロップをトロフィーだけにした（{before} → {__result.Count} 種）");
        }
    }

    /// <summary>
    /// 再召喚の品を、使う瞬間にその祭壇へ入れる（企画 §3・レビュー S2。prefab は書き換えない）。
    /// 同じボスが近くに居るときは捧げ物を受けない（B5・B11）。
    /// </summary>
    [HarmonyPatch(typeof(OfferingBowl), nameof(OfferingBowl.UseItem))]
    public static class OfferingBowl_UseItem_MiniBoss
    {
        private static bool Prefix(OfferingBowl __instance, Humanoid user, ItemDrop.ItemData item, ref bool __result)
        {
            try
            {
                if (__instance == null || __instance.m_bossPrefab == null || !BossGateConfig.MiniBossOn())
                    return true;
                string bossName = __instance.m_bossPrefab.name;
                if (!BossGateConfig.IsTargetBoss(bossName))
                    return true;

                string itemName = ServerConfig.GetString("mbItem", BossGateConfig.OfferingItem.Value);
                int count = ServerConfig.GetInt("mbCnt", BossGateConfig.OfferingCount.Value);
                GameObject prefab = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab(itemName) : null;
                ItemDrop drop = prefab != null ? prefab.GetComponent<ItemDrop>() : null;
                if (drop == null)
                {
                    FirstN.Log("68_MiniBoss.noitem", 3, $"[Everheim/BossGate] 再召喚の品 {itemName} が ObjectDB に無いので祭壇の品を変えない");
                    return true;
                }
                __instance.m_bossItem = drop;
                __instance.m_bossItems = Mathf.Max(1, count);
                FirstN.Log("68_MiniBoss.item", 3, $"[Everheim/BossGate] 再召喚の品を {itemName}×{__instance.m_bossItems} にした（{bossName}）");

                float range = ServerConfig.GetFloat("mbRng", BossGateConfig.PrespawnRange.Value);
                if (item != null && item.m_shared.m_name == drop.m_itemData.m_shared.m_name &&
                    MiniBoss.SameBossNearby(__instance.transform.position, bossName, range))
                {
                    if (user != null)
                        user.Message(MessageHud.MessageType.Center, Localization.instance.Localize(__instance.m_cantOfferText));
                    Plugin.Log.LogInfo($"[Everheim/BossGate] {bossName} が既に近くに居るので捧げ物を受けなかった");
                    __result = true;
                    return false;
                }
            }
            catch (System.Exception e)
            {
                FirstN.Log("68_MiniBoss.useex", 3, $"[Everheim/BossGate] OfferingBowl.UseItem で例外: {e.GetType().Name}: {e.Message}");
            }
            return true;
        }
    }
}
