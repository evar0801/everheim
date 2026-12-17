using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 303_MagicNames — 杖に付いている魔法に名前を付ける（2026-11-25）。
    ///
    /// 作者の言葉:「どの杖がどの魔法を使えるのかをはっきりさせるべきなので、全魔法に名前を付けよう。杖に付属している魔法に名前を付けよう。」
    ///
    /// それまで: 杖の魔法は杖の名前のまま呪文帳とホイールに出ていた（MagicCore が品の名前を魔法の名前にしていた）。
    /// ここで: 杖の prefab 名 → 魔法の名前（主攻撃・杖固有の副次攻撃）の表を持ち、
    ///   ・呪文帳・ホイール・導線の頁（MagicUI/MagicLink.Entry が引く）に魔法の名前を出す
    ///   ・杖の説明欄に「魔法」「副次攻撃」の行を足す（GetTooltip の後置き）
    /// 名前の流儀: 呪文はカタカナで中身が伝わる形（[V-591] 系の決裁「呪文の名前＝カタカナで中身」）。
    ///   召喚は巻物の「サモン：〇〇」とぶつからないよう「コール：〇〇」。
    /// 表の正本はこのファイルの Table。一覧と出どころは docs/design/magic_names.md。
    /// SecondaryAttacks の共通の副次攻撃（センチネル・スパイラル・バラージ・バースト）は、あの mod が説明欄に自分で名前を出すので、ここでは足さない。
    /// </summary>
    internal static class MagicNamesConfig
    {
        public const string Section = "303_MagicNames";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> Tooltip;
        public static ConfigEntry<string> Overrides;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true, "杖の魔法に名前を付ける（呪文帳・ホイール・導線の頁）。false で杖の名前に戻る。各自の端末で効く。");
            Tooltip = c.Bind(Section, "Tooltip", true, "杖の説明欄に「魔法」「副次攻撃」の行を足す。");
            Overrides = c.Bind(Section, "Overrides", "",
                "名前の上書き（prefab=日本語名|英語名|副次の日本語名|副次の英語名 を ; で区切る。空の欄は表のまま）。例: StaffFireball=ファイアボール|Fireball");
        }
    }

    internal sealed class MagicName
    {
        public string Ja, En, SecJa, SecEn;
        public string Main(bool ja) => ja ? Ja : (En ?? Ja);
        public string Secondary(bool ja) => ja ? SecJa : (SecEn ?? SecJa);
    }

    internal static class MagicNames
    {
        public const string Tag = "[MagicNames]";

        // prefab \t 日本語 \t 英語 \t 副次（日本語） \t 副次（英語）。副次は杖固有の副次攻撃があるものだけ（Vikings Magic のノヴァ・Wizardry・MagicPlugin の王笏）。
        internal static readonly string[] Table =
        {
            // --- バニラ
            "StaffFireball\tファイアボール\tFireball",
            "StaffIceShards\tアイスシャード\tIce Shards",
            "StaffShield\tプロテクション\tProtection",
            "StaffSkeleton\tレイズデッド\tRaise Dead",
            "StaffLightning\tライトニングランス\tLightning Lance",
            "StaffClusterbomb\tフラクチャー\tFracture",
            "StaffGreenRoots\tエンタングル\tEntangle",
            "StaffRedTroll\tコール：トロル\tCall: Troll",
            "StaffThunderBlood\tブラッドサンダー\tBlood Thunder",
            "StaffFrostOrbs\tフロストオーブ\tFrost Orbs",
            "StaffOrbofAhri\tフロストファイア\tFrostfire",
            "StaffSpiritCaller\tスピリットコール\tSpirit Call",
            // --- Therzie Wizardry
            "StaffBlackforest_TW\tソーンショット\tThorn Shot\tルートバインド\tRoot Bind",
            "StaffSwamp_TW\tヘルブライト\tHel's Blight\tプレイグクラウド\tPlague Cloud",
            "StaffMountain_TW\tクリスタルニードル\tCrystal Needles\tクリスタルヒール\tCrystal Heal",
            "StaffPlains_TW\tカオスフレイム\tChaos Flame\tフレイムレイン\tFlame Rain",
            "StaffMistlands_TW\tストームボルト\tStorm Bolt\tチェインライトニング\tChain Lightning",
            "StaffSurtling_TW\tコール：スルトリング\tCall: Surtling",
            "StaffGolem_TW\tコール：タールゴーレム\tCall: Tar Golem",
            // --- Vikings Magic（副次は projectile_nova_aoe_*／projectile_meteor_plains＝StaffSecondaryDamage.cs）
            "RDM_staff_begin\tファーストスパーク\tFirst Spark",
            "RDM_staff_meadows\tスパークボルト\tSpark Bolt\tサンダーノヴァ\tThunder Nova",
            "RDM_staff_bforest\tエンバーショット\tEmber Shot\tフレイムノヴァ\tFlame Nova",
            "RDM_staff_swamp\tトキシックボルト\tToxic Bolt\tベノムノヴァ\tVenom Nova",
            "RDM_staff_mountain\tフロストボルト\tFrost Bolt\tフロストノヴァ\tFrost Nova",
            "RDM_staff_plains\tヘヴンフレイム\tHeaven's Flame\tメテオフォール\tMeteor Fall",
            "RDM_staff_mistlands\tアークボルト\tArc Bolt\tストームノヴァ\tStorm Nova",
            "RDM_staff_ashlands\tソウルフレイム\tSoulflame\tソウルノヴァ\tSoul Nova",
            "RDM_wand_bforest\tライトニングアーク\tLightning Arc",
            "RDM_wand_swamp\tブライトバースト\tBlight Burst",
            "RDM_wand_mountain\tフロストサージ\tFrost Surge",
            "RDM_wand_plains\tエンバースパーク\tEmber Spark",
            "RDM_book_heal_01\tヒーリングサークル I\tHealing Circle I",
            "RDM_book_heal_02\tヒーリングサークル II\tHealing Circle II",
            "RDM_book_heal_03\tヒーリングサークル III\tHealing Circle III",
            // --- MagicPlugin
            "BMP_BeginnerStaff\tファイアダート\tFire Dart",
            "BMP_EikthyrsStaff\tアントラーボルト\tAntler Bolt",
            "BMP_LightningStaff\tショックボルト\tShock Bolt",
            "BMP_FlameWand\tフレイムウェーブ\tFlame Wave",
            "BMP_PoisonWand\tベノムヘイズ\tVenom Haze",
            "BMP_IceWand\tフロストウィップ\tFrost Whip",
            "BMP_LightningWand\tライトニングサージ\tLightning Surge",
            "BMP_SurtlingStaff\tインフェルノ\tInferno",
            "BMP_PoisonStaff\tディケイ\tDecay",
            "BMP_HealStaff\tリストア\tRestore",
            "BMP_ArcticStaff\tブリザード\tBlizzard",
            "BMP_FlameStaff\tフレイムストリーム\tFlame Stream",
            "BMP_ThunderStaff\tサンダーストリーム\tThunder Stream",
            "BMP_FlameScepter\tサンフレア\tSunflare\tフレイムスラッシュ\tFlame Slash",
            "BMP_IceScepter\tグレイシャルシャード\tGlacial Shards\tフロストガード\tFrost Guard",
            "BMP_LightningScepter\tサンダーストライク\tThunder Strike\tライトニングスラッシュ\tLightning Slash",
            "BMP_BlazeArm\tブレイズショット\tBlaze Shot",
            "BMP_FrostArm\tフリーズショット\tFreeze Shot",
            "BMP_VenomArm\tベノムショット\tVenom Shot",
            "BMP_NeckTotem\tコール：ネック\tCall: Neck",
            "BMP_WolfTotem\tコール：邪教徒\tCall: Cultist",
            "BMP_CrystalTotem\tコール：スライム\tCall: Slime",
            "BMP_SkullTotem\tコール：骸骨\tCall: Skeleton",
            "BMP_DrakeTotem\tコール：ドレイク\tCall: Drake",
            "BMP_SeekerBruteTotem\tコール：シーカーの兵士\tCall: Seeker Soldier",
            "BMP_ValkyrieTotem\tコール：堕ちたヴァルキリー\tCall: Fallen Valkyrie",
            "BMP_AskvinTotem\tコール：アスクスヴィン\tCall: Asksvin",
            "BMP_CharredTotem\tコール：黒焦げの戦士\tCall: Charred Warrior",
            "BMP_BjornTotem\tコール：熊\tCall: Bear",
            "BMP_VileTotem\tコール：ヴァイル\tCall: Vile",
            "BMP_ModersInheritence\tフロストウォード\tFrost Ward",
            "BMP_YagluthsInheritence\tフレイムウォード\tFlame Ward",
            // --- ほかの mod の杖（敵の持つ杖・Arcanium）
            "FW_StaffFireball\tファイアボール\tFireball",
            "SP_StaffFireball\tファイアボール\tFireball",
            "FW_StaffLightning\tライトニングランス\tLightning Lance",
            "SP_StaffLightning\tライトニングランス\tLightning Lance",
            "charred_magestaff_fire\tチャードフレイム\tCharred Flame",
            "charred_magestaff_summon\tコール：黒焦げの戦士\tCall: Charred Warrior",
            "Godogtoy4\tアルカントイ\tArcane Toy",
            "NTSTAFF\tアルカナサンダー\tArcana Thunder",
            "ntrifle\tアルカナショット\tArcana Shot",
        };

        private static Dictionary<string, MagicName> _map;
        private static string _overridesSig;

        // ---- 副次攻撃を1つの呪文にする（2026-11-27 作者「福次攻撃も一つの呪文として命名し、学習余地を持たせるのはどう？」）
        /// <summary>副次攻撃の呪文の ID ＝ 杖の prefab 名＋この印（セーブに残る。変えない）。</summary>
        internal const string SecSuffix = "#2";
        /// <summary>表に名前の無い副次攻撃（SecondaryAttacks の共通の型）の名前。魔法の登録（MagicSpells.Rebuild）が入れる。</summary>
        internal static readonly Dictionary<string, MagicName> Generic = new Dictionary<string, MagicName>(StringComparer.Ordinal);

        /// <summary>
        /// SecondaryAttacks の共通の副次攻撃の型（docs/design/magic_names.md の SecondaryAttacks の表＝sighsorry.SecondaryAttacks.cfg の当て方を写した。段C＝推定）。
        /// 戻り値は 日本語|英語。どれにも当たらなければ null。
        /// </summary>
        internal static string SecondaryKind(bool twoHanded, string primaryAnim, bool blood, bool summon, bool damage)
        {
            if (blood && summon) return "サモンエンパワー|Summon Empower";
            if (blood && !damage) return "シールドコンバート|Shield Convert";
            string a = (primaryAnim ?? "").ToLowerInvariant();
            if (a.Contains("lightningshot")) return "バースト|Burst";
            if (twoHanded && a.Contains("rapidfire")) return "スパイラル|Spiral";
            if (twoHanded && a.Contains("fireball")) return "センチネル|Sentinel";
            if (!twoHanded) return "バラージ|Barrage";
            return null;
        }

        /// <summary>副次攻撃の呪文の名前。表の名前 ＞「型：主の魔法」（召喚の「コール：〇〇」と同じ並び）＞「セカンド：主の魔法」。</summary>
        internal static MagicName SecondaryNameOf(MagicName main, string kind)
        {
            if (main != null && !string.IsNullOrEmpty(main.SecJa)) return new MagicName { Ja = main.SecJa, En = main.SecEn };
            string mj = main?.Ja ?? "?", me = main?.En ?? mj;
            string[] k = (kind ?? "セカンド|Second").Split('|');
            return new MagicName { Ja = k[0] + "：" + mj, En = (k.Length > 1 ? k[1] : k[0]) + ": " + me };
        }

        internal static bool On => MagicNamesConfig.Enabled == null || MagicNamesConfig.Enabled.Value;

        /// <summary>表（＋上書き）を組む。ゲームの外でも呼べる（値の試験が使う）。</summary>
        internal static Dictionary<string, MagicName> Build(string overrides)
        {
            var map = new Dictionary<string, MagicName>(StringComparer.Ordinal);
            foreach (string row in Table)
            {
                string[] f = row.Split('\t');
                if (f.Length < 2 || f[0].Length == 0) continue;
                map[f[0]] = new MagicName
                {
                    Ja = f[1],
                    En = f.Length > 2 && f[2].Length > 0 ? f[2] : null,
                    SecJa = f.Length > 3 && f[3].Length > 0 ? f[3] : null,
                    SecEn = f.Length > 4 && f[4].Length > 0 ? f[4] : null,
                };
            }
            foreach (string part in (overrides ?? "").Split(';'))
            {
                int i = part.IndexOf('=');
                if (i <= 0) continue;
                string k = part.Substring(0, i).Trim();
                string[] f = part.Substring(i + 1).Split('|');
                if (!map.TryGetValue(k, out MagicName n)) map[k] = n = new MagicName();
                if (f.Length > 0 && f[0].Trim().Length > 0) n.Ja = f[0].Trim();
                if (f.Length > 1 && f[1].Trim().Length > 0) n.En = f[1].Trim();
                if (f.Length > 2 && f[2].Trim().Length > 0) n.SecJa = f[2].Trim();
                if (f.Length > 3 && f[3].Trim().Length > 0) n.SecEn = f[3].Trim();
                if (n.Ja == null) map.Remove(k);
            }
            return map;
        }

        internal static MagicName Get(string prefab)
        {
            if (!On || string.IsNullOrEmpty(prefab)) return null;
            if (prefab.EndsWith(SecSuffix, StringComparison.Ordinal))
            {
                MagicName main = Get(prefab.Substring(0, prefab.Length - SecSuffix.Length));
                if (main != null && !string.IsNullOrEmpty(main.SecJa)) return SecondaryNameOf(main, null);
                return Generic.TryGetValue(prefab, out MagicName g) ? g : null;
            }
            string ov = MagicNamesConfig.Overrides?.Value ?? "";
            if (_map == null || ov != _overridesSig)
            {
                _map = Build(ov);
                _overridesSig = ov;
            }
            return _map.TryGetValue(prefab, out MagicName n) ? n : null;
        }

        internal static string PrefabOf(ItemDrop.ItemData item)
        {
            if (item == null) return null;
            if (item.m_dropPrefab != null) return item.m_dropPrefab.name;
            if (item.m_shared == null || string.IsNullOrEmpty(item.m_shared.m_name) || ObjectDB.instance == null) return null;
            // 説明欄は m_dropPrefab の無い品（作る前の見本）でも呼ばれる。名前の札から引き直す（品の数が変わるまで覚えておく）
            if (_byToken == null || _byTokenCount != ObjectDB.instance.m_items.Count)
            {
                _byToken = new Dictionary<string, string>(StringComparer.Ordinal);
                _byTokenCount = ObjectDB.instance.m_items.Count;
                foreach (UnityEngine.GameObject go in ObjectDB.instance.m_items)
                {
                    ItemDrop d = go != null ? go.GetComponent<ItemDrop>() : null;
                    string tok = d?.m_itemData?.m_shared?.m_name;
                    if (!string.IsNullOrEmpty(tok) && !_byToken.ContainsKey(tok)) _byToken[tok] = go.name;
                }
            }
            return _byToken.TryGetValue(item.m_shared.m_name, out string p) ? p : null;
        }

        private static Dictionary<string, string> _byToken;
        private static int _byTokenCount = -1;
    }

    [HarmonyPatch(typeof(ItemDrop.ItemData), nameof(ItemDrop.ItemData.GetTooltip),
        new[] { typeof(ItemDrop.ItemData), typeof(int), typeof(bool), typeof(float), typeof(int), typeof(bool) })]
    public static class MagicNames_ItemData_GetTooltip
    {
        private static void Postfix(ItemDrop.ItemData item, ref string __result)
        {
            try
            {
                if (item?.m_shared == null || string.IsNullOrEmpty(__result)) return;
                if (Player.m_localPlayer != null)
                {
                    string cost = MagicSummon.CostRow(MagicSpells.OfItem(item), SkillSystemUi.Ja());   // 杖・トーテム・巻物の召喚の必要コスト（2026-11-30）
                    if (cost != null) __result += "\n" + (SkillSystemUi.Ja() ? "召喚コスト" : "Summon cost") + ": <color=orange>" + cost + "</color>";
                }
                if (MagicNamesConfig.Tooltip == null || !MagicNamesConfig.Tooltip.Value) return;
                if (item.m_shared.m_skillType != Skills.SkillType.ElementalMagic && item.m_shared.m_skillType != Skills.SkillType.BloodMagic) return;
                bool ja = SkillSystemUi.Ja();
                MagicName n = MagicNames.Get(MagicNames.PrefabOf(item));
                if (n == null) return;
                __result += "\n\n" + (ja ? "魔法" : "Spell") + ": <color=orange>" + n.Main(ja) + "</color>";
                string sec = n.Secondary(ja);
                if (!string.IsNullOrEmpty(sec)) __result += "\n" + (ja ? "副次攻撃" : "Secondary") + ": <color=orange>" + sec + "</color>";
            }
            catch (Exception e) { FirstN.Log("magicnames-tip", 3, MagicNames.Tag + " 説明欄で失敗: " + e.GetType().Name + ": " + e.Message); }
        }
    }
}
