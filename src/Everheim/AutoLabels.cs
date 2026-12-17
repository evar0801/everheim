using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;

namespace Everheim
{
    /// <summary>
    /// 自動の上限が届かない手口にラベルを付ける（[V-313] 全 mod に適応・docs/design/mod_coverage_requirements.md §3-2）。
    /// 作者「効かない奴らを一つにまとめるラベリングをして、それに対して働きかければいいね。」
    ///   C1 独自の速さ   … 移動の速さを返す・変えるメソッドに当てている mod（Harmony の当たり先から）
    ///   C2 独自のダメージ … ダメージ・攻撃・防御の計算に当てている mod
    ///   C3 独自の状態異常 … ゲーム本体の外のクラスで作った状態異常（SE_Stats を継ぐかどうかも書く）
    ///   C4 作り直す     … AutoCaps が当てた値を後から作り直した品（AutoCaps が当て直す＝働きかけ済み）
    ///   C5 同じところを触る … Everheim と同じメソッドに当てている mod
    /// 一覧は `BepInEx/config/Everheim/auto/labels.tsv`。C4 以外の働きかけ方は決裁待ち（一覧に出すまで）。
    /// </summary>
    internal static class AutoLabels
    {
        /// <summary>
        /// ラベル C2 の mod ごとの「数字のつまみ」（[V-313追記4]・作者決裁「蛇口を Everheim が持つ」）。中身と今の値は docs/research/c2_damage_knobs.md。
        /// 載っていない mod ＝つまみ不明。どの mod でも、極端な1撃は 102_DamageNet が切る。
        /// </summary>
        private static readonly Dictionary<string, string> Knobs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "Bhimas.KeenCombat", "つまみ: Bhimas.KeenCombat.cfg の技ごとの DamageMultiplier・DamageReduction（暗殺 ×1.5 を 103_ModKnobs が書く）" },
            { "sighsorry.SecondaryAttacks", "つまみ: SecondaryAttacks/*.yml の damageFactor（武器種ごと）" },
            { "org.bepinex.plugins.dualwield", "つまみ: org.bepinex.plugins.dualwield.cfg の攻撃ごとの Damage（%）" },
            { "RustyMods.DualWielder", "つまみ: RustyMods.DualWielder.cfg の Total Damage Modifier・Combine Weapon Damages" },
            { "org.bepinex.plugins.tenacity", "つまみ: org.bepinex.plugins.tenacity.cfg の Skill effect factor（受けるダメージの軽減）" },
            { "randyknapp.mods.epicloot", "つまみ: EpicLoot の JSON（patches/Everheim で調整中）" },
            { "org.bepinex.plugins.lumberjacking", "つまみ: org.bepinex.plugins.lumberjacking.cfg（木へのダメージだけ・戦闘に効かない）" },
            { "org.bepinex.plugins.mining", "つまみ: org.bepinex.plugins.mining.cfg（岩・鉱石へのダメージだけ・戦闘に効かない）" },
            { "Therzie.Warfare", "つまみ無し（コードの中・docs/research/warfare_status_effects.md）。極端な1撃は 102_DamageNet" },
            { "server_devcommands", "管理者のコマンド（対象外）" },
        };

        /// <summary>
        /// C5 の台帳（[V-313追記6]・作者決裁「確かめて台帳にする」「数字に効くものだけ深く」）。`当て先\t持ち主の ID\t判定\t理由`。
        /// 持ち主の ID が `harmony-auto-<乱数>`（ID を持たない mod・今は CraftFromContainers）は `harmony-auto`、どの持ち主でもよい当て先は `*`。
        /// 中身の根拠は docs/research/c5_overlap_ledger.md。ここに無い「要確認／危ない」は起動ログで知らせる。
        /// </summary>
        private const string Ledger =
            "Attack.DoMeleeAttack\trandyknapp.mods.epicloot\t確認済み\tEpicLoot の前置きは状態を控えるだけで元を飛ばさない。Everheim は別の値\n" +
            "Attack.OnAttackTrigger\tsighsorry.SecondaryAttacks\t確認済み\t自前の副攻撃のときだけ元を飛ばす。Everheim の連携の後置きはそれでも走る\n" +
            "Attack.Start\tBhimas.KeenCombat\t確認済み\t能動技。Everheim はグラップリングの待ち時間の間だけ止める\n" +
            "Attack.Start\tZenDragon.ZenCombat\t確認済み\t弓の引き。値を取り合わない\n" +
            "Attack.Start\tserver_devcommands\t確認済み\t管理者の神モード\n" +
            "Attack.Start\tsighsorry.SecondaryAttacks\t確認済み\t副攻撃のクールダウン。値を取り合わない\n" +
            "BaseAI.FindEnemy\tIDshawesome4u\t確認済み\t神の装備の挑発が狙いを上書き（挑発中だけ Everheim の狙いの重みに勝つ）\n" +
            "Character.ApplyDamage\tBhimas.KeenCombat\t確認済み\t槌の守り −20%。掛け算で重なる（C2 で「そのまま」）\n" +
            "Character.ApplyDamage\tIDshawesome4u\t確認済み\t神の装備。102_DamageNet より後（C2 に記載）\n" +
            "Character.ApplyDamage\trandyknapp.mods.epicloot\t確認済み\tエンチャント（Kindling など）。JSON で調整\n" +
            "Character.ApplyDamage\tserver_devcommands\t確認済み\t管理者の神モード\n" +
            "Character.RPC_Damage\tM2Valheim.SkillsReworked\t確認済み\t経験値。値を取り合わない\n" +
            "Character.RPC_Damage\tblacks7ar.Hunting\t確認済み\t狩りのスキル。値を取り合わない\n" +
            "Character.RPC_Damage\torg.bepinex.plugins.tenacity\t確認済み\t受けるダメージの軽減。毒耐性との掛け算は [V-296追記] で抑えた（スキル単体 30%・EpicLoot と合わせて 35%。tenacity はこの上限の外で掛け算）\n" +
            "Character.RPC_Damage\trandyknapp.mods.epicloot\t確認済み\t回避のエンチャントで元を飛ばす。HarmonyX は前置きを全部呼ぶので Everheim の前置きは止まらない\n" +
            "Character.RPC_Damage\tsighsorry.SecondaryAttacks\t確認済み\t不意打ちの経験値\n" +
            "Character.UpdateMotion\tblacks7ar.VikingsDoSwim\t確認済み\t泳ぎ。マントの飛行中は水に入らない\n" +
            "Character.UpdateSwimming\tblacks7ar.VikingsDoSwim\t確認済み\t相手は本体を丸ごと置き換える。191_OceanSpeed が先に m_swimSpeed と全力キーを置き換え、Finalizer で戻す\n" +
            "CharacterDrop.GenerateDropList\tblacks7ar.Hunting\t確認済み\t獲物の落とし物だけを最後（優先度0）に倍にする。Everheim が獲物に足した分も倍になる\n" +
            "CharacterDrop.GenerateDropList\trandyknapp.mods.epicloot\t確認済み\t魔法の品を別に足す\n" +
            "CharacterDrop.GenerateDropList\tserver_devcommands\t確認済み\t管理者の NoDrops のときだけ\n" +
            "Container.CheckAccess\tZenDragon.Zen.ModLib\t確認済み\t管理者のチートのときだけ通す前置き。Server Devcommands が入っていると何もしない（ServerAdmin.cs を ilspycmd で確認）。Everheim は最後の後置きで成れの果てが守る墓標だけ閉じる\n" +
            "Destructible.RPC_Damage\torg.bepinex.plugins.mining\t確認済み\t採掘のダメージ。元を飛ばす return false は無い\n" +
            "Humanoid.BlockAttack\tZenDragon.ZenCombat\t確認済み\t両方トランスパイラだが場所が別（よろめき・表示）。Shields は置き換えが1か所でなければ当てない\n" +
            "Humanoid.EquipItem\trandyknapp.mods.epicloot\t確認済み\t欠片の重複装備だけ止める\n" +
            "Humanoid.StartAttack\tTherzie.Monstrum\t確認済み\t騎乗中だけ止める\n" +
            "Humanoid.StartAttack\tbalrond.astafaraios.BalrondDualMastery\t確認済み\t二刀の消費が足りないときだけ止める\n" +
            "Humanoid.StartAttack\trandyknapp.mods.epicloot\t確認済み\t投擲のエンチャントのときだけ\n" +
            "Humanoid.StartAttack\tsighsorry.SecondaryAttacks\t確認済み\t自前の副攻撃のときだけ。Everheim は灰の地の熱（170）で使えない間とオーバーヒートだけ止め、解放は結果 true の後置きで写しの倍率を掛ける（どちらが止めても後置きで片付く）\n" +
            "Inventory.CountItems\tIDshawesome4u\t確認済み\t神の装備の条件の品の名前だけ。トロフィーの別名と重ならない\n" +
            "Inventory.RemoveItem\trandyknapp.mods.epicloot\t確認済み\t魔法の効果の写し\n" +
            "Inventory.RemoveItem\tserver_devcommands\t確認済み\t管理者の神モード（消費しない）\n" +
            "ItemData.GetBaseBlockPower\trandyknapp.mods.epicloot\t確認済み\tわざと Everheim が先（持ち替えの差分を EpicLoot の％より先に足す）\n" +
            "ItemData.GetDamage\trandyknapp.mods.epicloot\t確認済み\tわざと Everheim が先（同上）\n" +
            "ItemData.GetTooltip\tgoldenrevolver.quick_stack_store\t確認済み\t説明文だけ\n" +
            "ItemData.GetTooltip\trandyknapp.mods.epicloot\t確認済み\t説明文だけ\n" +
            "ItemData.GetTooltip\tshudnal.TradersExtended\t確認済み\t説明文だけ\n" +
            "ItemData.GetTooltip\tsighsorry.SecondaryAttacks\t確認済み\t説明文だけ\n" +
            "Localization.Localize\tZenDragon.Zen.ModLib\t確認済み\t文字だけ。Everheim が後で勝つ\n" +
            "MineRock.RPC_Hit\torg.bepinex.plugins.mining\t確認済み\t採掘のダメージと収穫\n" +
            "Player.ConsumeResources\tharmony-auto\t確認済み\tCraftFromContainers。トロフィーの別名が Priority.First で減らした写しを後ろへ渡す設計（TrophyAlias.cs）\n" +
            "Player.ConsumeResources\trandyknapp.mods.epicloot\t確認済み\t素材の返却の確率（LuckyCraft）\n" +
            "Player.GetJogSpeedFactor\tZenDragon.ZenCombat\t確認済み\t101_SpeedClamp が最後に縛る\n" +
            "Player.GetJogSpeedFactor\torg.bepinex.plugins.exploration\t確認済み\t101_SpeedClamp が最後に縛る\n" +
            "Player.GetJogSpeedFactor\torg.bepinex.plugins.lumberjacking\t確認済み\t101_SpeedClamp が最後に縛る\n" +
            "Player.GetJogSpeedFactor\tsighsorry.SecondaryAttacks\t確認済み\t101_SpeedClamp が最後に縛る\n" +
            "Player.GetRunSpeedFactor\torg.bepinex.plugins.exploration\t確認済み\t101_SpeedClamp が最後に縛る（影の一式の後置きが先にあるので前後が混ざる）\n" +
            "Player.GetRunSpeedFactor\torg.bepinex.plugins.lumberjacking\t確認済み\t同上\n" +
            "Player.HaveRequirementItems\tTherzie.Armory\t確認済み\tEverheim が後で勝つ\n" +
            "Player.HaveRequirementItems\tharmony-auto\t確認済み\tEverheim が後で勝つ（CraftFromContainers）\n" +
            "Player.SetControls\tIDshawesome4u\t確認済み\t入力だけ\n" +
            "Player.SetControls\tZenDragon.ZenCombat\t確認済み\t入力だけ\n" +
            "Player.SetControls\tserver_devcommands\t確認済み\t入力だけ\n" +
            "Player.SetControls\tshudnal.TradersExtended\t確認済み\t入力だけ\n" +
            "Player.UpdateEnvStatusEffects\trandyknapp.mods.epicloot\t確認済み\t温もりは前置きと後置きで印を立て、SEMan.AddStatusEffect の前置きで環境の凍え・寒さを止める。極北の前置き（元を飛ばして自分で付け直す）は [HarmonyAfter] で EpicLoot の後に走らせ、印が立った中で付けるので温もりが効く。山の Transpiler は元の中だけで、極北で元が飛ぶ間は走らないが、白い闇は山の中だけなので重ならない\n" +
            "Projectile.OnHit\tsighsorry.SecondaryAttacks\t確認済み\t自前の弾だけ。Everheim はボーンマスの弾だけ\n" +
            "RandEventSystem.StartRandomEvent\tserver_devcommands\t確認済み\t相手は DisableEvents の設定のときだけ元を飛ばす前置き（ilspycmd で確認）。山の前置きも吹雪とモデルの襲撃の最中に元を止めるだけで、どちらも副作用が無いので順は問わない\n" +
            "Ship.GetSailForce\torg.bepinex.plugins.sailing\t確認済み\t191_OceanSpeed が航海の技能の倍率だけ割り戻す（掛け算なので順は問わない）\n" +
            "Ship.GetSailForce\trandyknapp.mods.epicloot\t確認済み\t石の航行速度。191_OceanSpeed は触らない（Sailing の分だけ割り戻す）\n" +
            "Skills.CheatRaiseSkill\t*\t確認済み\t各 mod が自分のスキル名だけ処理する型（Everheim は毒耐性だけ）\n" +
            "Skills.CheatResetSkill\t*\t確認済み\t各 mod が自分のスキル名だけ処理する型（Everheim は毒耐性だけ）\n" +
            "Skills.IsSkillValid\t*\t確認済み\t各 mod が自分のスキルの ID だけ true にする型（Everheim は毒耐性だけ）\n" +
            "Skills.OnDeath\tM2Valheim.SkillsReworked\t確認済み\t[V-296追記] で SkillsReworked の持つスキルには当てない形にした\n" +
            "Skills.OnDeath\torg.bepinex.helpers.skillmanager\t要調査\tmod のスキルを％で下げてから一時的に外す。Everheim の −1 と前置きの順で二重か無効になる（[V-313追記6]）\n" +
            "Skills.OnDeath\torg.bepinex.plugins.farming\t要調査\t同上（Farming も同じ部品）\n" +
            "Smelter.OnHoverAddFuel\tharmony-auto\t確認済み\tCraftFromContainers。どちらも説明文に足すだけ（灰の地の炉・171）\n" +
            "Smelter.OnHoverAddOre\tharmony-auto\t確認済み\tCraftFromContainers。どちらも説明文に足すだけ（灰の地の外の炉・171）\n" +
            "StoreGui.BuySelectedItem\tshudnal.TradersExtended\t要調査\t両方が買う処理をする。ドヴェルガーの店で二重に買う疑い（[V-313追記6]）\n" +
            "StoreGui.SellItem\tshudnal.TradersExtended\t確認済み\tドヴェルガーの店は Everheim が売る品を空にする（GetSellableItem）\n";

        private static Dictionary<string, string[]> _ledger;
        internal static int Unreviewed;
        internal static readonly List<string> UnreviewedList = new List<string>();

        /// <summary>台帳にあればその判定、無ければ「未確認」（並ぶだけはそのまま）。</summary>
        private static string Reviewed(string target, string owner, string auto)
        {
            if (_ledger == null)
            {
                _ledger = new Dictionary<string, string[]>(StringComparer.Ordinal);
                foreach (string line in Ledger.Split('\n'))
                {
                    string[] c = line.Split('\t');
                    if (c.Length == 4) _ledger[c[0] + "|" + c[1]] = c;
                }
            }
            string key = target + "|" + (owner.StartsWith("harmony-auto-") ? "harmony-auto" : owner);
            if (_ledger.TryGetValue(key, out string[] e) || _ledger.TryGetValue(target + "|*", out e)) return $"{e[2]}: {e[3]}（仕分け: {auto}）";
            if (auto.StartsWith("並ぶだけ")) return auto;
            Unreviewed++;
            if (UnreviewedList.Count < 10) UnreviewedList.Add(key);
            return "未確認（台帳に無い）: " + auto;
        }

        /// <summary>
        /// C5 の危なさ（Harmony の当て方だけで機械で仕分ける・[V-313追記6]）。強い順に1つ:
        ///   書き換え同士＝両方がトランスパイラ／止める前置き＝どちらかの前置きが bool を返す（元の処理を飛ばしうる）／
        ///   結果の取り合い＝両方の後置きが ref __result を持つ（後に走る方が勝つ）／引数の取り合い＝両方の前置きが ref の引数を持つ／
        ///   並ぶだけ＝それ以外（読むだけ・別の値を触る）。順番は Harmony と同じ（優先度の高い順・同じなら当てた順）。
        /// </summary>
        private static string Overlap(Patches info, string other)
        {
            List<Patch> Mine(IEnumerable<Patch> ps) { var l = new List<Patch>(); foreach (Patch p in ps) if (p.owner == Plugin.PluginGuid) l.Add(p); return l; }
            List<Patch> Theirs(IEnumerable<Patch> ps) { var l = new List<Patch>(); foreach (Patch p in ps) if (p.owner == other) l.Add(p); return l; }
            bool RefResult(Patch p) { foreach (ParameterInfo a in p.PatchMethod.GetParameters()) if (a.Name == "__result" && a.ParameterType.IsByRef) return true; return false; }
            bool RefArg(Patch p) { foreach (ParameterInfo a in p.PatchMethod.GetParameters()) if (a.ParameterType.IsByRef && !a.Name.StartsWith("__")) return true; return false; }
            bool Skips(Patch p) => p.PatchMethod.ReturnType == typeof(bool);
            // 後に走るか（前置き・後置きとも、優先度の高い順・同じなら index の小さい順に走る）
            bool After(Patch a, Patch b) => a.priority < b.priority || (a.priority == b.priority && a.index > b.index);
            string Order(List<Patch> mine, List<Patch> theirs)
            {
                bool allAfter = true, allBefore = true;
                foreach (Patch m in mine) foreach (Patch t in theirs) { if (After(m, t)) allBefore = false; else allAfter = false; }
                return allAfter ? "Everheim が後＝Everheim が勝つ" : allBefore ? "Everheim が先＝相手が勝つ" : "前後が混ざる";
            }

            List<Patch> mt = Mine(info.Transpilers), tt = Theirs(info.Transpilers);
            if (mt.Count > 0 && tt.Count > 0) return "危ない: 書き換え同士（両方がトランスパイラ）";
            List<Patch> mp = Mine(info.Prefixes), tp = Theirs(info.Prefixes), mo = Mine(info.Postfixes), to = Theirs(info.Postfixes);
            List<Patch> ms = mp.FindAll(Skips), ts = tp.FindAll(Skips);
            if ((ms.Count > 0 && (tp.Count + to.Count + tt.Count) > 0) || (ts.Count > 0 && (mp.Count + mo.Count + mt.Count) > 0))
                return "要確認: 止める前置き（" + (ms.Count > 0 && ts.Count > 0 ? "両方" : ms.Count > 0 ? "Everheim" : "相手") + "が元の処理を飛ばしうる・前置きは "
                       + (mp.Count > 0 && tp.Count > 0 ? Order(mp, tp).Replace("＝Everheim が勝つ", "").Replace("＝相手が勝つ", "") : "片方だけ") + "）";
            List<Patch> mr = mo.FindAll(RefResult), tr = to.FindAll(RefResult);
            if (mr.Count > 0 && tr.Count > 0) return "要確認: 結果の取り合い（" + Order(mr, tr) + "）";
            List<Patch> ma = mp.FindAll(RefArg), ta = tp.FindAll(RefArg);
            if (ma.Count > 0 && ta.Count > 0) return "要確認: 引数の取り合い（" + Order(ma, ta) + "）";
            return "並ぶだけ（同じ値を書き換え合っていない）";
        }

        private static string DamageKnob(string owner) =>
            Knobs.TryGetValue(owner, out string k) ? k : "つまみ不明＝一覧のみ。極端な1撃は 102_DamageNet が切る";

        private const string Log = "[AutoLabels]";
        private static int _lastMethods = -1;
        private static int _lastRewrites = -1;

        private static readonly HashSet<string> SpeedTypes = new HashSet<string>
        { "Player", "Character", "Humanoid", "SEMan", "StatusEffect", "SE_Stats", "ItemData", "SharedData" };
        private static readonly Regex SpeedName = new Regex("Speed|Movement|Velocity|Jump", RegexOptions.IgnoreCase);
        private static readonly Regex NotSpeed = new Regex("Attack|Anim|Turn|Rotation", RegexOptions.IgnoreCase);
        private static readonly HashSet<string> DamageTypes = new HashSet<string>
        { "Player", "Character", "Humanoid", "HitData", "DamageTypes", "Attack", "Projectile", "Aoe", "SEMan", "SE_Stats", "ItemData", "SharedData" };
        private static readonly Regex DamageName = new Regex(
            "Damage|ModifyAttack|OnHit|ApplyArmor|ApplyResistance|BlockAttack|GetArmor|BodyArmor|DoMeleeAttack|FireProjectile|GetBlockPower",
            RegexOptions.IgnoreCase);

        internal static void Run(ObjectDB db)
        {
            var methods = new List<MethodBase>(Harmony.GetAllPatchedMethods());
            int rewrites = 0;
            foreach (int n in AutoCaps.Rewrites.Values) rewrites += n;
            if (methods.Count == _lastMethods && rewrites == _lastRewrites) return;
            _lastMethods = methods.Count;
            _lastRewrites = rewrites;

            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, BepInEx.PluginInfo> kv in BepInEx.Bootstrap.Chainloader.PluginInfos)
                names[kv.Key] = kv.Value?.Metadata?.Name ?? kv.Key;
            string Owner(string id) => names.TryGetValue(id, out string n) ? $"{n}（{id}）" : id;

            var rows = new List<string[]>();
            Unreviewed = 0; UnreviewedList.Clear();
            foreach (MethodBase m in methods)
            {
                Patches info = Harmony.GetPatchInfo(m);
                if (info == null || m.DeclaringType == null) continue;
                string type = m.DeclaringType.Name;
                string target = type + "." + m.Name;
                var owners = new List<string>(info.Owners);
                bool mine = owners.Contains(Plugin.PluginGuid);
                bool speed = SpeedTypes.Contains(type) && SpeedName.IsMatch(m.Name) && !NotSpeed.IsMatch(m.Name);
                bool damage = DamageTypes.Contains(type) && DamageName.IsMatch(m.Name);
                foreach (string o in owners)
                {
                    if (o == Plugin.PluginGuid) continue;
                    if (speed)
                    {
                        bool clamped = SpeedClampConfig.IsOn() && type == "Player" && (m.Name == "GetRunSpeedFactor" || m.Name == "GetJogSpeedFactor");
                        rows.Add(new[] { "C1", "独自の速さ", Owner(o), target,
                            clamped ? "出口で消している（101_SpeedClamp・上げた分だけ）" : "一覧のみ（この道は出口で縛っていない）" });
                    }
                    if (damage) rows.Add(new[] { "C2", "独自のダメージ", Owner(o), target, DamageKnob(o) });
                    if (mine) rows.Add(new[] { "C5", "同じところを触る", Owner(o), target, Reviewed(target, o, Overlap(info, o)) });
                }
            }

            // C3: ゲーム本体の外のクラスの状態異常（ObjectDB の一覧と、品が直接持つ装備中・セットの効果）
            Assembly game = typeof(StatusEffect).Assembly;
            var ses = new Dictionary<string, StatusEffect>(StringComparer.Ordinal);
            if (db.m_StatusEffects != null)
                foreach (StatusEffect se in db.m_StatusEffects) if (se != null) ses[se.name] = se;
            foreach (UnityEngine.GameObject go in db.m_items)
            {
                ItemDrop.ItemData.SharedData s = go != null ? go.GetComponent<ItemDrop>()?.m_itemData?.m_shared : null;
                if (s == null) continue;
                if (s.m_equipStatusEffect != null) ses[s.m_equipStatusEffect.name] = s.m_equipStatusEffect;
                if (s.m_setStatusEffect != null) ses[s.m_setStatusEffect.name] = s.m_setStatusEffect;
            }
            foreach (StatusEffect se in ses.Values)
            {
                Type t = se.GetType();
                if (t.Assembly == game) continue;
                string asm = t.Assembly.GetName().Name;
                if (asm == typeof(Plugin).Assembly.GetName().Name) continue;
                rows.Add(new[] { "C3", "独自の状態異常", asm, se.name + "（" + t.Name + "）",
                    se is SE_Stats ? "速さは出口で消している（101_SpeedClamp）。速さ以外は一覧のみ" : "速さは出口で消している（101_SpeedClamp・ModifySpeed を上書きしていれば）。速さ以外は一覧のみ" });
            }

            foreach (KeyValuePair<string, int> kv in AutoCaps.Rewrites)
                rows.Add(new[] { "C4", "作り直す", "?", kv.Key, $"{kv.Value} 回作り直された → AutoCaps が当て直した" });

            rows.Sort((a, b) => string.CompareOrdinal(a[0] + a[2] + a[3], b[0] + b[2] + b[3]));
            var sb = new StringBuilder("label\tname\towner\ttarget\taction\n");
            foreach (string[] r in rows) sb.Append(string.Join("\t", r)).Append('\n');
            Directory.CreateDirectory(AutoCaps.Dir);
            File.WriteAllText(Path.Combine(AutoCaps.Dir, "labels.tsv"), sb.ToString(), new UTF8Encoding(false));

            var count = new SortedDictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (string[] r in rows)
            {
                if (!count.TryGetValue(r[0], out HashSet<string> set)) count[r[0]] = set = new HashSet<string>();
                set.Add(r[0] == "C4" ? r[3] : r[2]);
            }
            var parts = new List<string>();
            foreach (KeyValuePair<string, HashSet<string>> kv in count) parts.Add($"{kv.Key}={kv.Value.Count}");
            Plugin.Log.LogInfo($"{Log} rows={rows.Count} patched={methods.Count} {string.Join(" ", parts.ToArray())}（C1〜C3・C5 は mod の数、C4 は品の数）");
            int watch = 0;
            foreach (string[] r in rows) if (r[0] == "C5" && r[4].StartsWith("要調査")) watch++;
            if (Unreviewed > 0)
                Plugin.Log.LogWarning($"{Log} C5 の台帳に無い要確認 {Unreviewed} 件（新しい mod か版の変化）: {string.Join(" ", UnreviewedList.ToArray())}。labels.tsv の「未確認」の行を見て台帳（AutoLabels.Ledger）に足す");
            Plugin.Log.LogInfo($"{Log} C5 台帳: 未確認 {Unreviewed} 件・要調査 {watch} 行");
        }
    }
}
