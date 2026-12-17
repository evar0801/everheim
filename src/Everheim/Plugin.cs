using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;

namespace Everheim
{
    // Valheim 1.0 (2026-09-09) 直前の応急処置mod。
    // Jotunn には依存しない（1年以上更新停止のため）。BepInEx + HarmonyX のみ。
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "evar.everheim";
        public const string PluginName = "Everheim";
        public const string PluginVersion = "0.1.0";

        private Harmony _harmony;
        /// <summary>全 mod の Awake の後に当てるパッチ（SpeedClamp）が使う。</summary>
        internal static Harmony HarmonyInstance;

        // 他の箇所から使えるように static で保持する（Harmonyパッチは static クラスのため）。
        internal static BepInEx.Logging.ManualLogSource Log;
        /// <summary>この mod の設定ファイル。サーバーで保存されたら読み直して配り直す（ServerConfig.cs の ServerConfigWatch）。</summary>
        internal static ConfigFile Cfg;

        // バランス調整項目を後で足すための土台（最初の1個）。
        public static ConfigEntry<bool> LogPlayerSpawn;

        /// <summary>CLLC の GUID（実機 config のファイル名 org.bepinex.plugins.creaturelevelcontrol.cfg から）。</summary>
        public const string CllcGuid = "org.bepinex.plugins.creaturelevelcontrol";

        // 🔴 EpicBossFights も長老に召喚攻撃を足す（Greydwarf + Shaman・最大5体）。
        //    両方入れると召喚が二重に走る。Everheim 側は黙る。
        public const string EpicBossFightsGuid = "coemt.EpicBossFights";

        /// <summary>
        /// CLLC が同じプロファイルに入っているか。
        /// 入っている間は Everheim の星/ドロップ調整を黙らせる（倍率の二重掛けを避ける安全弁）。
        /// </summary>
        public static bool CllcPresent;
        public static bool EpicBossFightsPresent;

        private void Awake()
        {
            Log = Logger;
            Cfg = Config;
            Config.SaveOnConfigSet = false;   // 🔴 BepInEx 5 は Bind のたびに cfg 全体を書き直す。約620項目で起動が約12〜20秒延びていた（2026-11-15 実測・最小の試験場）。下の Save で1回だけ書く

            LogPlayerSpawn = Config.Bind(
                "General",
                "LogPlayerSpawn",
                true,
                "true にすると、プレイヤーがスポーンする度にログへ1行出す（動作確認用）。");

            // ボスを進行ゲートとして成立させる仕組み（BossGate.cs）。
            BossGateConfig.Bind(Config);

            // 装備セットの保存・呼び出し（EquipmentSets.cs）。
            EquipmentSetsConfig.Bind(Config);
            DodgeConfig.Bind(Config);   // 回避のキーをバニラの AltDodge へまとめ、回避かステップかを枠で選ぶ（DodgeChoice.cs・122_Dodge・2026-11-18 作者）

            // 同梱データ（EpicLoot パッチ・Therzie 日本語訳）の配置（DataInstaller.cs）。
            DataInstallerConfig.Bind(Config);

            // 死亡時のスキル保護（SkillProtection.cs）。
            // 序盤3プランの共通土台。公式が草原に何を足しても衝突しない（[V-024]）。
            SkillProtectionConfig.Bind(Config);

            // 🔴 SkillProtection の直後に置く。あちらと方針が正反対なので、
            //    Bind の中で「両方有効」を検出して警告を出している（DeathPenalty.cs）。
            DeathPenaltyConfig.Bind(Config);

            // CLLC から取り込んだ「星」と「ドロップ」（CreatureLevels.cs / LootControl.cs）。
            // 🔴 CLLC が同居していると二重に掛かるので、その場合は自動で黙る（CllcPresent）。
            CreatureLevelsConfig.Bind(Config);
            LootControlConfig.Bind(Config);

            // ダンジョンの規模と、目玉資源の下限（DungeonScale.cs / TreasureFloor.cs）。
            // 🔴 狙いは「反復」ではなく「分散を潰す」こと（[V-056][V-057]）。
            DungeonScaleConfig.Bind(Config);
            TreasureFloorConfig.Bind(Config);
            RightDragSplit.Bind(Config);   // 右クリックのドラッグで山を半分に分ける（RightDragSplit.cs）
            SmelterFillAll.Bind(Config);   // 炉・窯へ Shift＋E で燃料と素材を空きの分だけ一度に入れる（SmelterFillAll.cs・268_SmelterFill・2026-11-25 作者）
            ChestFinder.Bind(Config);   // 近くの箱から品を探して光らせる（ChestFinder.cs・285_ChestFinder・2026-11-21）
            PickupFeedConfig.Bind(Config);   // 拾った品を画面の右側に「名前 ×数」で並べる（PickupFeed.cs・296_PickupFeed・2026-11-23 PoC）
            SkillCheckConfig.Bind(Config);   // スキルチェックの土台＝DBD の発電機の判定を真似た円と針（SkillCheck.cs・297_SkillCheck・2026-11-23 PoC）
            ChestTrapConfig.Bind(Config);    // ダンジョンの宝箱の罠＝矢・タール・毒の煙。開けるとスキルチェック（ChestTrap.cs・298_ChestTrap・既定は無効・2026-11-23 PoC）
            ChestTierConfig.Bind(Config);    // ダンジョンの箱の5段階（見た目・蓋の動き・中身）（ChestTier.cs・300_ChestTier・既定は無効・2026-11-23 PoC）

            // ダンジョン内の敵に最低の星数を保証する（DungeonEnemies.cs）。
            // 🔴 バニラの `Location.m_enemyMinLevelOverride` に乗る（Harmony で星を書き換えない）。
            DungeonEnemiesConfig.Bind(Config);

            // 🔴 ダンジョンごとの上書き表（[V-063] の土台）。上の一律設定より優先される。
            DungeonOverridesConfig.Bind(Config);

            // 🔴 「どこで何がいくつ出るか」のピンポイント上書き（[V-063] の仕組み2）。
            ItemAmountsConfig.Bind(Config);

            // 🔴 敵のドロップに「バニラの表に無いもの」を足す（[V-063] の仕組み6）。
            CreatureDropsConfig.Bind(Config);
            DropStackingConfig.Bind(Config);   // 重ねられる落とし物を1つの山にまとめて出す（DropStacking.cs・69_DropStacking・2026-11-23 作者）

            // 🔴 数字を決めるための実測ログ（挙動は変えない）。
            // ダンジョンの規模も宝箱の中身も prefab のインスペクタ値で、ダンプには出てこない。
            DungeonDiagnosticsConfig.Bind(Config);
            KitRoomsConfig.Bind(Config);   // 試作: キットで組む新しい部屋（KitRooms.cs・298_KitRooms・2026-11-23 PoC・本流へ入れない）

            // 🔴 検証用。プレイヤー無しでゾーンを強制生成して実測を取る（既定は無効）。
            DungeonBenchConfig.Bind(Config);
            DeepDungeonConfig.Bind(Config);   // 試作（poc/deep-dungeon）: 生きている深層ダンジョン
            DeepUnload.Bind(Config);          // 上下に離れたダンジョンの物を端末では読み込まない（DeepUnload.cs・298_DeepFreeze・2026-11-29 友人「山くそ重い」）
            DeepFreezeConfig.Bind(Config);    // ダンジョンの高さで上下に離れた生き物の物理と AI を止める（DeepFreeze.cs・298_DeepFreeze・2026-11-27 E2E のラグ）

            // 🔴 湧き場（巣・山・穴）を壊しにくくする。prefab に当てるので既存ワールドにも効く。
            SpawnerArmorConfig.Bind(Config);

            // 🔴 ボスの戦い方。新しいアニメーションは作らず、そのボスが元から持っていて
            //    使われていないモーション（長老の `punch`）を起こす。
            BossFightsConfig.Bind(Config);

            // 🔴 トロルを「洞窟の主」にする。素手と丸太の両セットを1体に持たせ、
            //    投石を精度・遠投・連投で作り直し、畳みかけを星で解禁する。
            TrollCombatConfig.Bind(Config);
            BlackForestConfig.Bind(Config);   // 黒い森の発明6件（とんがり帽子の飛行・オーディンの一式・里織り・兜3種）（BlackForest.cs・120_BlackForest・[V-174] §3）
            BlackForestGearConfig.Bind(Config);   // 黒い森の防具の素材の筋＝同じ部位の前段を1つ食う（BlackForestGear.cs・124_BlackForestGear・2026-11-19 作者決裁）
            BlackForestScatterConfig.Bind(Config);   // 散り散りの黒い森＝エイクシュルの後、祭壇の渡りの石で本土と陸続きでない黒い森の島へ渡る（BlackForestScatter.cs・121_BlackForestScatter・[V-100]・決10 の既定）

            // 🔴 技の順番を読めなくする。真因は `m_aiPrioritized` ではなく
            //    **攻撃間隔の比**だった（トロル: 引っかき4s / 叩きつけ20s）。[V-092]
            UnpredictableConfig.Bind(Config);

            // 🔴 連携攻撃。体力30%以下で「咆哮→技→技」を順番に撃たせる。[V-093]
            ComboConfig.Bind(Config);
            FrenzyConfig.Bind(Config);   // 全ボス共通の連携（Frenzy.cs・57_Combo の Frenzy*・2026-11-11）

            // 🔴 踏みつけで浮かせる。バニラの押し出しは y を潰すので SE 経由。[V-093]
            LaunchConfig.Bind(Config);

            // 🔴 ボスのリモコン。コンソールから技を名指しで撃たせて見た目を確かめる。[V-093]
            RemoteConfig.Bind(Config);

            // 🔴 高所への回答（E案）。バニラの根の召喚は経路判定を通るので屋根の上に出ない。
            //    `SpawnAbility.TargetType` を経路判定なしの枝へ移す。[V-095]
            HighGroundConfig.Bind(Config);

            // 🔴 脅威度ターゲティング。第三セットの間だけ「いちばん厄介な相手」を名指しで狙う。[V-095]
            ThreatConfig.Bind(Config);
            AttackStateConfig.Bind(Config);   // 攻撃のステートに居る間「攻撃中」と答える（AttackState.cs・67_AttackState・差し替えたコントローラーに攻撃の印が無いため）
            GrabAimConfig.Bind(Config);   //掴みの右腕を相手の位置へ向け直す（GrabAim.cs・66_GrabAim・既定は有効）

            // 🔴 検証用。生き物の骨組み（名前・親子関係・初期姿勢）を JSON に書き出す。
            //    モーションを自作するときに、体格の合ったリグを起こすのに使う。[V-096]
            RigDumpConfig.Bind(Config);

            // 🔴 検証用。クリーチャーが持つモーションの在庫を吐く（既定は無効）。
            // 攻撃モーションは `Attack::m_attackAnimation`（String）で指定され、
            // Animator に無いステート名を書いても再生されず当たり判定も出ない。
            // ⇒ 設計の前に「実際に何を持っているか」を知る必要がある。
            BossProbeConfig.Bind(Config);

            // 🔴 検証用。**モーションを自作できるか**の実験（既定は無効・挙動は変えない）。
            // Unity 公式が「SetCurve は legacy クリップでしかランタイムで動かない」と書いており、
            // Valheim-Modding 公式 Wiki は「ランタイムに Animator へクリップを追加するのは不可能」と書いている。
            // ⇒ 回避策が通るかどうかを実測するための実験台（MotionForge.cs）。
            MotionForgeConfig.Bind(Config);
            MotionPlayTestConfig.Bind(Config);   // 🔴 検証用。差し替え後に Animator に再生させて骨の動きを測る

            // 🔴 **作者が自分で作ったモーションを読み込む**（MotionPack.cs）。
            // Unity で作った AssetBundle ＋ `.motion` 1枚を置くだけで、
            // 読み込み・当たり判定イベント・Animator への差し込み・Attack の生成まで自動でやる。
            MotionPackConfig.Bind(Config);

            // 🔴 長老の咆哮に当たり判定（内側=強デバフ / 外側=弱デバフ）。新モーション無し（BossRoar.cs）。
            BossRoarConfig.Bind(Config);

            // 🔴 ヤグルスの咆哮（挑発に当たりと弱体）と第2段階（HP 5割）。連携は Combo.cs のボスごとの設定で回る。[V-291]
            YagluthConfig.Bind(Config);

            // 🔴 ブルーベリー／ラズベリーをバニラ式の地面栽培に（BerryFarming.cs）。SeedBed の代わり。
            BerryFarmingConfig.Bind(Config);
            FpsReportConfig.Bind(Config);
            MotionTraceConfig.Bind(Config);   // 友人の体の動きの様子（多いログ・立ち止まり中のアニメの切り替わり・構えの差し替え）をサーバーへ（MotionTrace.cs・367_MotionTrace・2026-11-27 作者「足して」）
            SwimHandsConfig.Bind(Config);   // 泳いでいても武器をしまわない（SwimHands.cs・288_SwimHands・2026-11-21 作者）   // 友人の端末が重いとき、位置と周りの物の数をサーバーへ（FpsReport.cs・287_FpsReport・2026-11-21）
            DreamSkipConfig.Bind(Config);   // ボスの夢のムービーを2回目から流さない（DreamSkip.cs・360_DreamSkip・2026-11-26 作者）
            StealthEscapeConfig.Bind(Config);   // 隠れて逃げる・煙幕弾で狙いを外す（StealthEscape.cs・361_StealthEscape・2026-11-26 作者）
            MobRetreatConfig.Bind(Config);   // 倒した後・復活の後に敵が離れて回復する（MobRetreat.cs・362_MobRetreat・2026-11-26 作者）
            PlayerDamageFullConfig.Bind(Config);   // ワールドの難易度で下がる与えるダメージを 100% に戻す（PlayerDamageFull.cs・363_PlayerDamageFull・2026-11-27 作者）
            PlayerHpScaleConfig.Bind(Config);   // 人数で受けるダメージを減らす代わりに敵の最大体力を人数で増やす（PlayerHpScale.cs・364_PlayerHpScale・2026-11-27 作者）
            MagicDefenseConfig.Bind(Config);   // 防御を物理と魔法防御に分ける（MagicDefense.cs・366_MagicDefense・2026-11-27 作者「刺し斬り叩き3つの物理防御力と、それ以外の属性系魔法の魔法防御力の二つに分けるようにしたい」）
            RepulseDamageConfig.Bind(Config);   // MM94 の杖の解放に、弾と爆発のダメージを乗せる（RepulseDamage.cs・365_RepulseDamage・2026-11-27 友人の知らせ）
            StationCapConfig.Bind(Config);   // 最大強化に要る台の段を、その品の段の素材で届く段までに（StationCap.cs・289_StationCap・2026-11-21 作者）

            // 🔴 検証用。装備の実数値（防御力・ダメージ・セット効果）と全レシピを TSV へ吐く（既定は無効）。
            // 防具の防御力も武器のダメージも cfg には無くプレハブ側にあるため、
            // 実行中の ObjectDB から読むしか一次ソースが無い（GearDump.cs）。
            GearDumpConfig.Bind(Config);

            // 🔴 Therzie 以外の mod の装備名を日本語で差し込む（LocalizationInject.cs・[V-157]）。
            LocalizationInjectConfig.Bind(Config);

            // 🔴 死亡時、装備とホットバーは手元に残し、それ以外だけ墓標へ落とす（DeathDrops.cs・[V-158]）。
            DeathDropsConfig.Bind(Config);
            SwampRevenantConfig.Bind(Config);   // 沼1 死者が起き上がる＝沼で死ぬと成れの果てが墓標を守る（SwampRevenant.cs・130_SwampRevenant・[V-159]）
            SwampMireConfig.Bind(Config);       // 沼7 泥に沈む重装＝沼の浅瀬と泥で重い防具ほど遅い（SwampMire.cs・131_SwampMire・[V-159]）
            VrykolathasConfig.Bind(Config);     // 沼のミニボス ヴリコラカスの技の型＝急降下の刈り・冥府の手招き・氷の三連・第2段階の連携3本（SwampVrykolathas.cs・132_Vrykolathas）

            // 🔴 数値・レシピ・セット効果・ドロップ・ボスの強さの調整（GearTweaks.cs・[V-164]）。
            GearTweaksConfig.Bind(Config);

            // 🔴 最大品質縛り（MaxQualityLock.cs・[V-174] §2① →[V-176追記4] で読み替え）。
            //    装備を素材に使うレシピでは、最大品質（Q4 など）のものだけを数え、消す。
            //    🔴 GearTweaks の後に置く（あちらの Inventory.RemoveItem の消費順に乗る）。
            MaxQualityLockConfig.Bind(Config);

            // 🔴 ドヴェルグとの信用と手配度（DvergrStanding.cs ほか Dvergr*.cs・docs/design/dvergr_standing.md）。
            //    霧の地のドヴェルグだけ、バニラの「怒ったら全員に敵対」を止め、手配度（★）と目撃者で決め直す。
            DvergrConfig.Bind(Config);
            GjallTweaksConfig.Bind(Config);
            GrappleConfig.Bind(Config); // 🔴 グラップリングフックの待ち時間と落下ダメージ（GrappleNerf.cs・82_Grapple）
            DeepNorthConfig.Bind(Config);   // 極北の「寒さは時計」＝体温が下がり続ける（DeepNorthWarmth.cs・180_DeepNorth）
            DeepNorthCompatConfig.Bind(Config);   // 極北まわりの他 mod の噛み合わせ（DeepNorthCompat.cs・181_DeepNorthCompat）
            TickHostConfig.Bind(Config);   // 🔴 ティックの寄生・宿主とタンク狙い（TickHost.cs・84_TickHost）
            MistSkirmishConfig.Bind(Config);   // 霧の中の小競り合い（MistlandsSkirmish.cs・160_MistSkirmish・72_Dvergr に乗る）
            GrabProbeConfig.Bind(Config);   // 🔴 検証用。掴みの腕の向け直しを複製サーバーの中で測る（GrabProbe.cs・53_GrabProbe・既定は無効）
            TickProbeConfig.Bind(Config);   // 🔴 検証用。寄生の仕組みを複製サーバーの中で自動で確かめる（TickProbe.cs・53_TickProbe・既定は無効）
            SkillRecorderConfig.Bind(Config); // 🔴 検証用。ボスの技を1つずつ出させて技ごとの動画にする（SkillRecorder.cs・94_SkillRecorder・クライアントだけ・既定は無効・tools/skill_rec.py）
            MinLabConfig.Bind(Config); // 🔴 検証用。最小の試験場のまっ平・敵なし・devcommands 入りのワールド（MinLab.cs・95_MinLab・既定は無効・tools/minlab.py）
            CombatProbeConfig.Bind(Config); // 🔴 検証用。ボスと的を複製サーバーの中で戦わせて技を確かめる（CombatProbe.cs・94_CombatProbe・既定は無効）
            ChestTrapProbeConfig.Bind(Config); // 🔴 検証用。宝箱の罠3種を複製サーバーの中で的へ発動させて数える（ChestTrapProbe.cs・299_ChestTrapProbe・既定は無効）
            BootProbeConfig.Bind(Config); // 🔴 検証用。専用サーバーの起動のついでに台本を走らせて合否を出す（BootProbe.cs・96_BootProbe・既定は空＝何もしない）
            ModerProbeConfig.Bind(Config);  // 🔴 検証用。94_CombatProbe のボスがモデルのとき、空中のブレスの間隔・パリィの遅れ・回復を測る（ModerProbe.cs・94_ModerProbe・既定は無効）
            WispLightConfig.Bind(Config);   // ウィスプの光の強化（WispLight.cs・83_WispLight）
            EpicLootJaConfig.Bind(Config);   // EpicLoot の設定画面の英語を日本語に（EpicLootJa.cs・250_EpicLootJa・クライアントだけ）
            PatchNotesConfig.Bind(Config);   // Esc のメニューの「パッチノート」（PatchNotes.cs・PatchNotesPage.cs・368_PatchNotes・2026-11-30 作者「ゲーム内でサーバーに入っていたらいつでも確認できる日付と時刻のパッチノートページが良いと思う。」）
            StagedNoticeConfig.Bind(Config);   // 置いた版がたまっている間、チャットに知らせる（StagedNotice.cs・377_StagedNotice・専用サーバーが決める）
            ModSettingsConfig.Bind(Config);   // Mod設定の一覧に Everheim を足し、主な設定をゲームの中で変える（ModSettings.cs・251_ModSettings・クライアントだけ）
            ModeSwitchConfig.Bind(Config);   // 境界銀2本のモード切替（ModeSwitch.cs・86_ModeSwitch）
            DragonBladeSkillConfig.Bind(Config);   // ドラゴンブレイドの装備中ブロック+10（DragonBladeSkill.cs・87_DragonBladeSkill）
            TrophyAliasConfig.Bind(Config);   // オブシディアンゴーレムのトロフィー2種の別名（TrophyAlias.cs・88_TrophyAlias）
            GuaranteedEnchantConfig.Bind(Config);   // 霧の地の3本の確定エンチャント（GuaranteedEnchant.cs・89_GuaranteedEnchant）
            WeaponLinesConfig.Bind(Config);   // 霧の地④ 武器の導線の数値とレシピ（WeaponLines.cs・85_WeaponLines）
            CapeShieldConfig.Bind(Config);   // マントの盾（CapeShield.cs・73_CapeShield）
            CapeFlightConfig.Bind(Config);   // マントの飛行（CapeFlight.cs・74_CapeFlight）
            CapeReviveConfig.Bind(Config);   // マントの復活（CapeRevive.cs・75_CapeRevive）
            ShadowSetConfig.Bind(Config);      // 影の一式のセット効果の作り替え（ShadowSet.cs・76_ShadowSet）
            ValkyrieCapeConfig.Bind(Config);   // 戦乙女の羽衣の効果の入れ替え（ValkyrieCape.cs・77_ValkyrieCape）
            AshlandsHeatConfig.Bind(Config);   // 灰の地の武器の熱とオーバーヒート（AshlandsHeat.cs・170_AshlandsHeat）
            AshlandsForgeConfig.Bind(Config);  // 灰の地の熱の炉と製作の縛り（AshlandsForge.cs・171_AshlandsForge）
            ShawCommandFixConfig.Bind(Config);   // Shawesome の Terminal.Awake 後置き（1.0 で落ちる）を外す（ShawCommandFix.cs・91_ShawCommandFix）
            BackpackUtilityConfig.Bind(Config);   // Jude's のバックパックを便利枠（常時枠）の種類に（BackpackUtility.cs・261_BackpackUtility・ExtraSlots があるときだけ）
            ModSlotsConfig.Bind(Config);   // AzuEPI 頼みの mod（Backpacks・Vikings Magic・MagicPlugin）の専用の枠を ExtraSlots に作る（ModSlots.cs・266_ModSlots・2026-11-23）
            ExtraSlotsDragConfig.Bind(Config);   // ExtraSlots の装備の枠をドラッグで外す・置いて装備（ExtraSlotsDrag.cs・267_ExtraSlotsDrag・2026-11-25 作者）
            IncineratorCoalConfig.Bind(Config);   // 抹消機の木炭を1個につき5個に（IncineratorCoal.cs・260_Incinerator）
            SkillSystemConfig.Bind(Config);   // 自前のスキルの仕組み（SkillSystem.cs・SkillSystemUi.cs・105_SkillSystem・docs/design/skill_system_requirements.md）
            LastStandConfig.Bind(Config);   // 死中に活を得る＝体力20%以上から死ぬ一撃で体力1・状態異常を消して10秒無効・待ち5分（LastStand.cs・108_LastStand・2026-11-18 作者）
            TauntConfig.Bind(Config);   // 挑発＝盾で受けながら10m の敵の狙いを自分へ（Taunt.cs・107_Taunt・2026-11-18 作者）
            DungeonMappingConfig.Bind(Config);   // ダンジョンの中のオートマッピング＝段のあるパッシブ「マッピング」（DungeonMapping.cs・310_DungeonMapping・2026-11-23 PoC）
            MiningLuck.Bind(Config);   // 段のあるパッシブ「掘り当て」（MiningLuck.cs・109_MiningLuck・2026-11-23 作者）
            SkillRanksConfig.Bind(Config);   // 段のあるスキル＝縮地・軽量化-資材と鉱石（SkillRanks.cs・108_SkillRanks・2026-11-19 作者）
            SkillLoadoutConfig.Bind(Config);   // 技の獲得と付け替えの画面（SkillLoadout.cs・106_SkillLoadout・docs/design/skill_loadout.md）
            ActiveBarConfig.Bind(Config);      // 武器の技（特技・秘技・奥義）を Z・X・C で（ActiveBar.cs・106_ActiveBar）
            GuardInputConfig.Bind(Config);     // 押していないのにガードし続けるのを防ぐ（GuardInput.cs・123_GuardInput・2026-11-18）
            Techniques.Init();   // 武器の技の表 BepInEx/config/Everheim/techniques.tsv（無ければ見出しだけで作る）
            VanillaGrowthConfig.Bind(Config);   // 走る・跳ぶ・泳ぐ・乗るを SkillsReworked の属性から外し、バニラどおり使って上がるようにする（SkillsReworkedBridge.cs・104_VanillaGrowth）
            SmoothbrainFixConfig.Bind(Config);   // Smoothbrain の Exploration・Cooking・Blacksmithing の 1.0 で外れたパッチを付け直す（SmoothbrainFix.cs・92_SmoothbrainFix）
            SetCreatorFixConfig.Bind(Config);   // MassFarming / Farming の UpdatePlacement 後置き（1.0.17 で落ちる）を写しに差し替える（SetCreatorFix.cs・92_SetCreatorFix）
            ShieldsConfig.Bind(Config);   // 大盾の固定軽減とパリィの受付時間（Shields.cs・93_Shields）
            KabutoWariConfig.Bind(Config);   // 戦斧の空中の振り下ろし「兜割」（KabutoWari.cs・105_KabutoWari）
            PlayerMotionConfig.Bind(Config);   // プレイヤーの体で自作の動き（bundle）を鳴らす仕組み（PlayerMotion.cs・106_PlayerMotions）
            ResistancesConfig.Bind(Config);   // 毒耐性（Resistances.cs・79_Resistances・SkillsReworked 2.0 の下で食らって上がる）
            ProjectileResistConfig.Bind(Config); AccessoryRingConfig.Bind(Config);   // 発射物耐性と矢除けの指輪（ProjectileResist.cs・AccessoryRing.cs・118/119・2026-11-18 作者）
            GuidanceConfig.Bind(Config);   // 聖花の導き＝装備すると商人の居場所を地図に教える（Guidance.cs・80_Guidance）
            MeadowsWishConfig.Bind(Config);   // 草原の願望＝耐え／狩り／運び から1つ選び、最初に自分の手でボスを倒すまで効く（MeadowsWish.cs・110_MeadowsWish・[V-028]）
            MeadowsAxeConfig.Bind(Config);   // 施策2＝斧の伐採値を1つ上の段階のバニラの斧の値へ（MeadowsAxe.cs・112_MeadowsAxe・2026-10-30 作者決裁）
            BlackForestLinesConfig.Bind(Config);   // 黒い森の防具の系統・荘厳な兜・魔導士の一式（BlackForestLines.cs・125_BlackForestLines・2026-11-22 作者）
            MeadowsGearConfig.Bind(Config);   // 草原のトップの防具＝鹿人を上げ狂猪を下げる（MeadowsGear.cs・111_MeadowsGear・2026-10-30 作者決裁）
            RespawnChoiceConfig.Bind(Config);   // 死んだあと 墓石の近く／ベッド／犠牲の石 から生き返る場所を選ぶ（RespawnChoice.cs・113_RespawnChoice・2026-11-14 作者）
            SeaRespawnConfig.Bind(Config);   // 海の上で死んだら船（無ければ筏）の上で生き返る（SeaRespawn.cs・113_RespawnChoice・2026-11-21 作者）
            TechniqueGatesConfig.Bind(Config);   // 武器レベルで MM94(20)・SecondaryAttacks(40・別キー)・KeenCombat(60) の技を開く（TechniqueGates.cs・114_TechniqueGates・2026-11-14 作者）
            DevInboxConfig.Bind(Config);   // 指示のファイル＝遊んでいる最中に Claude が書いた1行を実行する（DevInbox.cs・115_DevInbox・検証用の台のサーバーだけ true・2026-11-14 作者）
            KeyBindConfig.Bind(Config);   // mod のキーを 設定 → キーボードとマウス で変えられるようにする（KeyBindSettings.cs・117_KeyBind・2026-11-14 作者）
            DualWieldConfig.Bind(Config);   // 二刀流は片手剣×片手剣・ナイフ×ナイフだけ／攻撃をスコルとハティの動きに／当たった後の後隙を攻撃と回避で取り消す（DualWield.cs・150_DualWield・2026-11-14 作者）
            GameModesConfig.Bind(Config);   // ゲームモード（サバイバル／クリエイティブ／スペクテイター）と /ev の道具。権限は adminlist.txt（GameModes.cs・116_GameModes・2026-11-14 作者）
            PlainsConfig.Bind(Config);   // 平地の敵の HP ×2・攻撃 ×1.5・ドレイクの涙・職人テーブルの涙（Plains.cs・78_Plains・[V-171]）
            PlainsHuntConfig.Bind(Config);   // 平地の狙いと動き: デスキートは防御最低を狙う・雑魚は次の攻撃まで回る・間にゆらぎ（PlainsHunt.cs・150_PlainsHunt・[V-168]）
            BossHealthConfig.Bind(Config);   // 全ボス（エイクシュル以外）の HP を 30 分から逆算した倍率で上げる（BossHealth.cs・95_BossHealth）
            ShieldCapsConfig.Bind(Config);   // 段階ごとの盾の上限を超えている9枚を上限まで下げる（ShieldCaps.cs・96_ShieldCaps）
            SpeedClampConfig.Bind(Config);
            DamageNetConfig.Bind(Config);
            ModKnobsConfig.Bind(Config);   // ラベル C1: mod が上げた走り・歩きの速さを本体の値まで戻す（SpeedClamp.cs・101_SpeedClamp）
            AutoCapsConfig.Bind(Config);   // 全 mod に適応: 名前の表に無い防具・盾・武器も段階の上限で頭打ち＋一覧＋手口のラベル（AutoCaps.cs・AutoLabels.cs・100_AutoCaps）
            ModerRaidConfig.Bind(Config);   // モデルの出現を独自の襲撃イベントにする（ModerRaid.cs・97_ModerRaid・[V-283]）
            ModerMovesConfig.Bind(Config);   // 地上のモデルの単発の技: 霜砕き・凍て薙ぎ・天墜（BossModerMoves.cs・200_ModerMoves・ボスの技の第2波）
            ModerAirConfig.Bind(Config);     // 空中のモデルの技: 氷の雨・急降下（ModerAirMoves.cs・201_ModerAirMoves・2026-11-11）
            ModerGroundConfig.Bind(Config);   // 地上のモデル（段2・召喚）を強くする: 技の間隔・速さ・飛びかかり・着地の衝撃（ModerGround.cs・97_ModerGround）
            QueenMovesConfig.Bind(Config);   // 女王の単発の技（乱れ斬り・返し斬り＝眠っていた Combo のステート）と技の間の速さ（BossQueenMoves.cs・220_QueenMoves・ボスの技の第2波）
            FaderMovesConfig.Bind(Config);   // フェーダーの単発の技（大旋回・追い地割れ・炎の檻）と技の間の速さ（BossFaderMoves.cs・230_FaderMoves・ボスの技の第2波）
            ModerMusic.Bind(Config);   // モデル戦の BGM を手元の音声ファイルへ差し替える（ModerMusic.cs・99_ModerMusic・既定はバニラ）
            OfftableEffectsConfig.Bind(Config);   // 表に載っていない装備13品の固有効果（OfftableEffects.cs・98_OfftableEffects）
            BonemassConfig.Bind(Config);   // 大骨の攻撃 ×2.0・咆哮・投擲・毒まきの第2段階（Bonemass.cs・99_Bonemass・[V-269]）
            YagluthMovesConfig.Bind(Config);   // ヤグルスの単発の技（BossYagluthMoves.cs・210_YagluthMoves・第2波）
            SkeletonMovesConfig.Bind(Config);   // 骸骨の技（溜め叩き・踏み込み斬り・骨嵐＝眠っていた attack_mace/attack_fire）（SkeletonMoves.cs・320_SkeletonMoves・PoC 2026-11-23）
            FrozenKingMovesConfig.Bind(Config);   // 氷の王に単発の技（鎖の大薙ぎ・霜の衝撃）を足す（BossFrozenKingMoves.cs・240_FrozenKingMoves・第2波）
            ModerBreathConfig.Bind(Config);   // モデルの息吹の見た目を置いた画像で差し替える（ModerBreath.cs・99_ModerBreath）
            OceanFlotsamConfig.Bind(Config);   // 航海中に漂流物（積み荷の箱）が流れてくる・ときどき海蛇の罠（OceanFlotsam.cs・190_OceanFlotsam）
            OceanSpeedConfig.Bind(Config);   // 航海の技能の船の速さ・泳ぎの技能と全力の泳ぐ速さを消す（C1 を海へ・OceanSpeed.cs・191_OceanSpeed）
            SwimIceConfig.Bind(Config);   // 極北の氷に触れたまま潜れる・潜水のスタミナを活力で緩やかに（SwimIce.cs・192_SwimIce・2026-11-18）
            CreativeCraftFixConfig.Bind(Config);   // クリエイティブの製作の一覧を今の作業台の物だけに（CreativeCraftFix.cs・116_GameModes・2026-11-14 作者「修理するだけでめっちゃラグく」）
            StepCancelConfig.Bind(Config);   // ステップを位置取りの歩法にする（StepCancel.cs・121_StepCancel・2026-11-18）
            EquippedHighlightConfig.Bind(Config);   // 持ち物の中で装備中のマスを目立たせる（EquippedHighlight.cs・120_EquippedHighlight・2026-11-18）
            SfxVolumeConfig.Bind(Config);   // 効果音の音量を名前で下げる・消す（SfxVolume.cs・119_SfxVolume・2026-11-18）
            StackAllConfig.Bind(Config);   // 重ねられる品を全部 9999 にし、ほかの mod の重ねる数の書き込みを Everheim が上書きする（StackAll.cs・352_StackAll・2026-11-27 作者「スタック数を一律で変えるのをEverheimに担わせたい」）
            ShaderFixConfig.Bind(Config);   // Mac（Metal）で動かない mod のシェーダー＝ピンク一色の体を、動く物へ差し替える（ShaderFix.cs・351_ShaderFix・2026-11-27 作者「キツネと魔法modの羊のテクスチャがおかしい」）
            ErrorGuardConfig.Bind(Config);   // 例外が毎フレーム出て重くなるのを止める＝Everheim の差し込みの切り離しと同じ例外の間引き（ErrorGuard.cs・350_ErrorGuard・2026-11-24 作者「2つとも作って」）
            LagWatchConfig.Bind(Config);   // 重いフレームの出どころをログへ（LagWatch.cs・199_LagWatch・既定は切・2026-11-14 作者「めっちゃラグい」）
            NetSyncConfig.Bind(Config);    // 人が増えると同期が遅れる手当て（NetSync.cs・262_NetSync・2026-11-18 作者「他のプレイヤーが参加しているとき、何かおかしいぐらいに重い」）
            EarlySafetyConfig.Bind(Config);   // エイクシュルを倒すまでは、その人の周りに敵対 mob を湧かせない（EarlySafety.cs・340_EarlySafety・2026-11-24 作者「敵対mobはエイクシュル倒してからにしよう」）
            SpawnBoostConfig.Bind(Config);   // 灰色熊の湧きを上げる（確率 ×2・抽選 15→5 分・山の裾から。SpawnBoost.cs・341_SpawnBoost・2026-11-27 作者「灰色熊がわくようにしたい」）
            BlackBearConfig.Bind(Config);    // 黒い森の黒熊（Monstrum が 1.6.0 で外した BlackBear_TW）を戻して湧かせる（BlackBear.cs・342_BlackBear・2026-11-27 作者「黒い森のmod熊のことです。」）
            QuietCreaturesConfig.Bind(Config);   // mod の生き物の音を抑える（QuietCreatures.cs・263_QuietCreatures・2026-11-18 作者「木クモと蠅取りがうるさい」）
            PieceHealthSyncConfig.Bind(Config);   // 建物の耐久の割合を ZDO から出し直す（PieceHealthSync.cs・264_PieceHealthSync・2026-11-18 作者「人によって壁の耐久値表記が違う」）
            ChestLootConfig.Bind(Config);   // バニラの宝箱の中身を大事な品・宝・お金に絞る（ChestLoot.cs・265_ChestLoot・2026-11-18 作者「中身を大体epiclootの品とお金でいっぱいに」）
            RecipeRevealConfig.Bind(Config);   // その地域の素材を1つ手に入れたら、その地域のレシピを作業台に出す（RecipeReveal.cs・271_RecipeReveal・2026-11-18 作者「鹿の皮を入手したら…鹿人装備の他の素材を見れるように」）
            DungeonUnstuckConfig.Bind(Config);   // ダンジョンの中で挟まった敵を近くの歩ける床へ戻す（DungeonUnstuck.cs・299_DungeonUnstuck・2026-11-23 PoC・枝だけ）
            DungeonStuckProbeConfig.Bind(Config);   // 🔴 検証用。ダンジョンの敵の挟まりを複製で数える（DungeonStuckProbe.cs・98_DungeonStuckProbe・既定は無効）
            StuckBreakerConfig.Bind(Config);   // 大きい敵が挟まって動けないとき、迂回し、だめなら周りの木を倒す（StuckBreaker.cs・272_StuckBreaker・2026-11-19 作者「デカいmobが機などに挟まって動けないの良くない」）
            FireShamanConfig.Bind(Config);   // 火のシャーマンの技（ランダム・炎のブレス・火の玉の狙い・全周の技の後の連携。FireShaman.cs・273_FireShaman・2026-11-19 作者「あいつの攻撃パターンをランダムにしてほしいのと、技を一つ追加したい」）
            BountyLookConfig.Bind(Config);   // ハルドールのクエストの対象を探索済みの場所だけに湧かせ、頭の上の長いバーと固有の名前で出す（BountyLook.cs・279_Bounty・2026-11-21 作者）
            FollowerWarpConfig.Bind(Config);   // ついてくる仲間をワープで一緒に連れていく（FollowerWarp.cs・290_FollowerWarp・2026-11-21 作者）
            TamedNoDespawnConfig.Bind(Config);   // なついた生き物を「離れて消える」で消さない（TamedNoDespawn.cs・290_FollowerWarp・2026-11-21 作者）
            StepChainConfig.Bind(Config);   // ステップを3回まで続けて・スタミナ 3→5→10・後ろ以外の飛距離 ×3（StepChain.cs・291_StepChain・2026-11-21 作者）
            ShipRemoveConfig.Bind(Config);   // 船をどこでも・乗っていても取り壊せ、素材は持ち物へ（ShipRemove.cs・292_ShipRemove・2026-11-21 作者）
            PortalItemsConfig.Bind(Config);   // ポータルで鉱石・金属も運べる（TeleportAll をサーバーが立てる。PortalItems.cs・274_PortalItems・2026-11-19 作者「鉱石などの重要なやつをテレポート通せるように…Everheimの初期設定に」）
            PortalListConfig.Bind(Config);   // 壊したポータルを XPortal の接続先からすぐ消す（PortalListFix.cs・275_PortalList・2026-11-19 作者）
            StagbreakerNameConfig.Bind(Config);   // エイクシュルの鹿砕き（SledgeStagbreaker_TW）を別の名前に（StagbreakerName.cs・276_StagbreakerName・2026-11-19 作者）
            AntiCheeseConfig.Bind(Config);   // 大きなモブのはめ対策（AntiCheese.cs・277_AntiCheese・2026-11-19 作者）
            BossTempoConfig.Bind(Config);   // ボスの技の後の隙と連撃（BossTempo.cs・281_BossTempo・2026-11-21 作者「トロルの調整で使えそうなのをこれからのボスに反映させよう」）
            ElderTuneConfig.Bind(Config);   // 長老の根・ツタ・速さ・戦闘中の回復（ElderTune.cs・293_ElderTune・2026-11-21 作者「とりあえずこれだけで勝てない要素が多すぎるので、修正して」）
            SkillGiftConfig.Bind(Config);   // 決まったキャラの全スキルを一度だけ上げる（SkillGift.cs・294_SkillGift・2026-11-21 作者「友人Bにすべてのスキルレベルを10増やしてほしい。」）
            MiningFunConfig.Bind(Config);   // 銅と銀の採掘に光る弱点と小当たりのくじ（MiningFun.cs・278_MiningFun・2026-11-20 作者「それ以外は全部採用しよう」）
            BackstepConfig.Bind(Config);   // 蠅取りの跳び退きを部品にした（Backstep.cs・280_Backstep・2026-11-21 作者「APIみたいに作れる？」）
            MagicUI.MagicUiConfig.Bind(Config);   // 魔法の画面＝呪文帳の一覧とホイールにセットする頁・Q のホイール（MagicUI/・297_MagicUI・2026-11-23 作者）
            DualSpellConfig.Bind(Config);   // 右クリックに2つ目の魔法（DualSpell.cs・306_DualSpell・2026-11-26 作者「DADみたいに左クリックにセットする魔法と右クリックにセットする魔法で二つ用意するのはどう？」）
            MagicChargeConfig.Bind(Config);   // 🧪 PoC: 魔法を溜めて撃つ（MagicCharge.cs・295_MagicCharge・2026-11-23 作者「すべての魔法をこの貯めて撃つという仕組みにしたいです。」）
            MagicNamesConfig.Bind(Config);   // 杖の魔法の名前（MagicNames.cs・303_MagicNames・2026-11-25 作者「杖に付属している魔法に名前を付けよう。」）
            MagicGuideConfig.Bind(Config);   // 魔法の素材の入手先（MagicGuide.cs・304_MagicGuide・2026-11-25 作者「水入り瓶の作成方法とか知らないとわからないでしょ。」）
            BareCastConfig.Bind(Config);   // 素手で巻物の魔法を撃つときの溜めと動き（BareCastMotion.cs・305_ScrollCast の BareCharge/BareMotion・2026-11-27 作者「構えるモーションと発動する際の手を突き出すモーションかな？」）
            ScrollCastConfig.Bind(Config);   // MagicRevamp の魔法をスクロール単体で撃つ・MagicRevamp の杖で撃つと火力が上がる・装備の縛りを外す（Magic/ScrollCast.cs・305_ScrollCast・2026-11-26 作者「スクロール単体で打てるようにしてほしい。」）
            MagicConfig.Bind(Config);   // 魔法の仕組み:習得・属性スキル6つ・反動・火力の天井・召喚の封印・入手の変更（Magic/・296_Magic・2026-11-23 作者「ここまで詰めたらあとは実装。」）
            MagicPowerConfig.Bind(Config);   // 魔法の火力の帯・弾の側のダメージ・詠唱の長さを火力で・魔法 mod の上書きを止める（Magic/MagicPower.cs・MagicModGuard.cs・307_MagicPower・2026-11-27 作者「全魔法が取得される段に合う火力になっているかも設定してね。」）
            ServerConfig.Register("clCoin", () => ServerConfig.Num(ChestLootConfig.CoinMult.Value));
            MountainWhiteoutConfig.Bind(Config);   // 山で遭難＝白い闇の吹雪（MountainWhiteout.cs・140_MountainWhiteout・[V-130]）

            CllcPresent = BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(CllcGuid);
            EpicBossFightsPresent =
                BepInEx.Bootstrap.Chainloader.PluginInfos.ContainsKey(EpicBossFightsGuid);
            if (EpicBossFightsPresent)
            {
                Logger.LogWarning(
                    $"[Everheim] EpicBossFights（{EpicBossFightsGuid}）が入っている。"
                    + "あちらも長老に召喚攻撃を足すので、**召喚が二重に走る**。"
                    + "どちらか片方にする（Everheim 側なら 50_Bosses.ElderRage = false）。");
            }
            if (CllcPresent)
            {
                Logger.LogWarning(
                    $"[Everheim] CLLC（{CllcGuid}）が入っているので、Everheim の星とドロップの調整は止めておく。" +
                    "両方効かせると倍率が二重に掛かる。CLLC を外すと Everheim 側が受け持つ。");
            }

            // Harmony より先に置く。EpicLoot がパッチを読むのは自分の Awake の中なので、
            // 読み込み順によっては間に合わないことがある。
            // 🔴 その場合は Everheim を EpicLoot より先に読ませる必要がある（実機で要確認）。
            Config.Save(); Config.SaveOnConfigSet = true;   // 上の項目をまとめて1回だけ書く（以後の Bind・値の変更はこれまでどおりその都度書く）
            DataInstaller.InstallAll(BepInEx.Paths.ConfigPath);

            _harmony = new Harmony(PluginGuid);
            HarmonyInstance = _harmony;
            try { gameObject.AddComponent<StackAllRunner>(); } catch (System.Exception e) { Logger.LogWarning("[Everheim/重ねる数] 見直しの役を付けられなかった: " + e.Message); }
            try { gameObject.AddComponent<ShaderFixRunner>(); } catch (System.Exception e) { Logger.LogWarning("[Everheim/塗り直し] 見直しの役を付けられなかった: " + e.Message); }
            try { ErrorGuard.Install(_harmony, gameObject); } catch (System.Exception e) { Logger.LogWarning("[Everheim/例外の守り] 当てられなかった: " + e.Message); }
            _harmony.PatchAll();
            try { ScrollStack.PatchStatsSetup(_harmony); } catch (System.Exception e) { Logger.LogWarning("[Everheim/スクロール] MagicRevamp の StatsSetup に当てられなかった: " + e.Message); }
            try { SfxMixerRoute_AudioSourcePlay.Apply(_harmony); } catch (System.Exception e) { Logger.LogWarning("[SfxVolume] 鳴る前の付け替えを当てられなかった: " + e.Message); }

            // 言語が既に読み込まれていた場合の分（未初期化なら SetupLanguage の後処理で拾う）。
            LocalizationInject.ApplyIfReady("起動時");

            // 🔴 自分が当てたパッチの一覧を吐く（敵対レビュー [V-080追記] の指摘）。
            //    検査の対象が「ログの文言」ではなく「パッチが当たった事実」になる。
            //    ログを出さないモジュール（TreasureFloor / LootControl / DungeonEnemies）も
            //    ここで「当たったかどうか」だけは必ず見える。
            try
            {
                var names = new System.Collections.Generic.List<string>();
                foreach (var m in _harmony.GetPatchedMethods())
                    names.Add((m.DeclaringType != null ? m.DeclaringType.Name : "?") + "." + m.Name);
                names.Sort(System.StringComparer.Ordinal);
                Logger.LogInfo($"[Everheim] Harmony パッチ {names.Count} 件: {string.Join(", ", names.ToArray())}");
            }
            catch (System.Exception e)
            {
                Logger.LogWarning($"[Everheim] パッチ一覧を取れなかった: {e.Message}");
            }

            Logger.LogInfo($"{PluginName} {PluginVersion} loaded.");
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
        }
    }

    // 動作確認用パッチ。
    // 対象: Player.OnSpawned(bool) — assembly_valheim.dll (refs\pre1.0_build21981559) を
    // System.Reflection.Metadata で実際に読み、public void OnSpawned(bool) が
    // 実在することを確認済み（記憶で書いていない。確認方法は BUILD_NOTES.md 参照）。
    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class Player_OnSpawned_Patch
    {
        private static void Postfix(Player __instance)
        {
            if (!Plugin.LogPlayerSpawn.Value)
                return;

            string playerName = __instance != null ? __instance.GetPlayerName() : "(null)";
            Plugin.Log.LogInfo($"[Everheim] Player.OnSpawned fired for '{playerName}'.");
        }
    }
}
