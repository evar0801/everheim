using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 298_ChestTrap — ダンジョンの宝箱の罠（要件 D-22・D-23・2026-11-23 に PoC として作り、2026-11-24 から本番で稼働中（V-633・V-712・V-724））。
    ///
    /// 作者の言葉:「そして、チェストを空ける際に何か罠を仕掛けよう。EverheimでスキルチェックAPIを追加したいと考えている。」
    ///   「1.確率はどの階層でも変わらない。2.見た目では一切わからない。3.そのまま開けるか開けないかしかない。
    ///    4.罠付きチェストはスキルチェックを通過したら発動せず中がそのまま空く。5.いらない。
    ///    6.矢が飛んでくるやつ。バニラのmobグロウスが吐くタールのダメージが2ダメージぐらいしかない版を近くのプレイヤーの数分全員に向けて
    ///      5秒ぐらい放射しつつ、かかったプレイヤーにその階層の敵を引き寄せるやつ。スライムが出す毒の煙の効果時間と毒付与回数が多くて
    ///      回避でよけれない上、周辺の人間が全員食らうぐらいの範囲がデカいバージョンのやつ。一旦これを実装したい。」
    ///   「チェストのイメージはウィザードリィというゲームの宝箱の立場をイメージしている。」
    ///
    /// 決まり:
    ///   ・罠があるかと種類は、箱ごとに決まる（ZDO の番号から引く。どの階層でも同じ確率 TrapChance）。見た目は普通の箱のまま。
    ///   ・開ける（E）と、罠のある箱だけスキルチェック（297_SkillCheck）が出る。通れば罠は出ず、そのまま開く。
    ///     失敗すると罠が出て、そのあと箱は開く（OpenOnFail・ウィザードリィの宝箱と同じく、罠を食らっても中身は手に入る）。
    ///   ・一度判定した箱は、誰が開けても二度と罠を出さない（バニラの RPC「discovered」で ZDO に印を付ける）。
    ///   ・罠3種:
    ///     ①矢     … 箱から、近くのプレイヤー全員へ矢を ArrowCount 本ずつ放つ（盾・回避は効く）。
    ///                全部当たると 最大体力×ArrowHealthPct（鎧を通さない・盾で受けた矢は入らない）＋刺突 ArrowPierceTotal（2026-11-26）。
    ///     ②タール … グロウスのタールの弾（blobtar_projectile_tarball）を、1発 TarDamage（既定 2）に弱めて、
    ///                近くのプレイヤー全員へ TarSeconds 秒放ち続ける。当たった人へ、同じ階層（高さの差 LureHeight 以内・LureRadius 以内）の敵を引き寄せる。
    ///     ③毒の煙 … スライムの毒の煙（blob_attack_aoe の雲）を大きく出し、半径 PoisonRadius の全員に毒を付ける。
    ///                毒は ApplyDamage で直接付けるので回避の無敵では避けられない。効き目の長さはスライムの PoisonTtlMult 倍、
    ///                毒が入る間隔は PoisonIntervalMult 倍（＝回数が増える）。CloudSeconds の間、後から入った人にも付く。
    ///   ・🔴 既定は**有効**（鍵 Enabled2 = true・2026-11-23 に有効にした＝P-214）。友人にも出ている。古い鍵 Enabled は友人の cfg に false で書かれているので使わない。
    /// </summary>
    internal static class ChestTrapConfig
    {
        public const string Section = "298_ChestTrap";
        public static ConfigEntry<bool> Enabled, InteriorOnly, OpenOnFail;
        public static ConfigEntry<float> TrapChance, MinY, TargetRadius;
        public static ConfigEntry<string> GradeMap;
        public static ConfigEntry<float> ReverseChance, ShrinkPerLap;
        public static ConfigEntry<int> ReverseFromGrade, ShrinkFromGrade;
        public static ConfigEntry<string> ChestPrefix, Skip, Types;
        public static ConfigEntry<int> Seed, ArrowCount;
        public static ConfigEntry<float> ArrowInterval, ArrowDamage, ArrowSpeed, ArrowPierceTotal, ArrowHealthPct;
        public static ConfigEntry<float> TarSeconds, TarInterval, TarDamage, TarSpeed, LureRadius, LureHeight, LureHoldSeconds, LureResendSeconds;
        public static ConfigEntry<float> PoisonRadius, PoisonDamage, PoisonTtlMult, PoisonIntervalMult, CloudSeconds;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled2", true, "宝箱の罠。true で、ダンジョンの宝箱を開けるとき、罠のある箱だけスキルチェックが出る。");
            TrapChance = c.Bind(Section, "TrapChance", 0.3f, new ConfigDescription(
                "罠のある箱の割合（どの階層でも同じ）。🔴 値は未決（仮の値）。", new AcceptableValueRange<float>(0f, 1f)));
            Types = c.Bind(Section, "Types", "Arrows,Tar,Poison", "出る罠の種類（同じ重み・カンマ区切り）。Arrows＝矢、Tar＝タール、Poison＝毒の煙。");
            Seed = c.Bind(Section, "Seed", 0, "罠の抽選の種（変えると、どの箱に罠があるかが入れ替わる）。");
            InteriorOnly = c.Bind(Section, "InteriorOnly", true, "true で、ダンジョンの中（高さ MinY より上）の箱だけに罠を置く。");
            MinY = c.Bind(Section, "MinY", 3000f, "ダンジョンの中とみなす高さ（バニラのダンジョンは約 5000m の上空にある）。");
            ChestPrefix = c.Bind(Section, "ChestPrefix", "TreasureChest", "罠を置く箱の prefab 名の頭（カンマ区切り）。");
            Skip = c.Bind(Section, "Skip", "hildir,TreasureMap", "名前にこれを含む箱は罠を置かない（クエストの箱）。");
            OpenOnFail = c.Bind(Section, "OpenOnFail", true, "true で、失敗して罠が出たあとも箱を開く（ウィザードリィの宝箱の立場）。");
            TargetRadius = c.Bind(Section, "TargetRadius", 15f, "矢とタールが狙う「近くのプレイヤー」の半径（m）。");
            GradeMap = c.Bind(Section, "GradeMap", "meadows:1,forestcrypt:2,blackforest:2,swamp:3,sunken:3,mountain:3,cave:3,plains:4,heath:4,goblin:4,mistlands:5,dvergr:5,ashland:5,charred:5",
                "箱の等級（1〜5）を prefab 名の一部から決める（左から先に当たったもの・当たらなければ 1）。ZDO に everheim_chest_grade があればそちらが勝つ（深層ダンジョンが段で決める用）。🔴 仮の表（等級の決め方は未決）。");
            ReverseChance = c.Bind(Section, "ReverseChance", 0.5f, new ConfigDescription("等級 ReverseFromGrade 以上の箱で、周の変わり目に逆回りになる確率。", new AcceptableValueRange<float>(0f, 1f)));
            ReverseFromGrade = c.Bind(Section, "ReverseFromGrade", 3, "逆回りが出る一番低い等級。");
            ShrinkPerLap = c.Bind(Section, "ShrinkPerLap", 0.8f, new ConfigDescription("等級 ShrinkFromGrade 以上の箱で、周ごとに範囲の幅に掛ける倍率。", new AcceptableValueRange<float>(0.2f, 1f)));
            ShrinkFromGrade = c.Bind(Section, "ShrinkFromGrade", 2, "範囲が小さくなる一番低い等級。");

            ArrowCount = c.Bind(Section, "ArrowCount", 3, "①矢: 1人あたりの本数。");
            ArrowInterval = c.Bind(Section, "ArrowInterval", 0.2f, "①矢: 1本ごとの間（秒）。");
            ArrowDamage = c.Bind(Section, "ArrowDamage", 12f, "①矢: 使っていない（2026-11-26 に ArrowPierceTotal と ArrowHealthPct へ替えた）。");
            ArrowPierceTotal = c.Bind(Section, "ArrowPierceTotal", 30f, "①矢: 全部の矢が当たったときの刺突ダメージの合計（1本は これ÷本数。鎧・盾が効く）。");
            ArrowHealthPct = c.Bind(Section, "ArrowHealthPct", 0.6f, new ConfigDescription(
                "①矢: 全部の矢が当たったときに削る、最大体力の割合の合計（1本は これ÷本数。鎧を通さない・回避で避けられる・盾で防げば入らない）。" +
                "2026-11-26 作者「最大HPの6割+30刺しダメージを削ってくるのはどう？」", new AcceptableValueRange<float>(0f, 1f)));
            ArrowSpeed = c.Bind(Section, "ArrowSpeed", 45f, "①矢: 速さ（m/秒）。");

            TarSeconds = c.Bind(Section, "TarSeconds", 5f, "②タール: 放ち続ける秒数（作者「5秒ぐらい」）。");
            TarInterval = c.Bind(Section, "TarInterval", 0.25f, "②タール: 1人へ1発を放つ間（秒）。");
            TarDamage = c.Bind(Section, "TarDamage", 2f, "②タール: 1発の打撃ダメージ（作者「2ダメージぐらい」・バニラのグロウスは打撃45＋毒50）。");
            TarSpeed = c.Bind(Section, "TarSpeed", 14f, "②タール: 弾の速さ（m/秒・バニラのグロウスは 12）。");
            LureRadius = c.Bind(Section, "LureRadius", 60f, "②タール: 当たった人へ引き寄せる敵を探す半径（m）。");
            LureHeight = c.Bind(Section, "LureHeight", 12f, "②タール: 同じ階層とみなす高さの差（m）。");
            LureHoldSeconds = c.Bind(Section, "LureHoldSeconds", 20f,
                "②タール: 罠が出てから、引き寄せた敵へ狙いを送り直し続ける秒数（2026-12-05 友人「タール罠が全然敵が集まってこない」。壁越しで見えない敵は、送り直さないと途中で諦める）。0 で送り直さない。");
            LureResendSeconds = c.Bind(Section, "LureResendSeconds", 2f, "②タール: 送り直す間（秒）。");

            PoisonRadius = c.Bind(Section, "PoisonRadius", 15f, "③毒の煙: 毒が届く半径（m・バニラのスライムの雲は 4m ほど）。");
            PoisonDamage = c.Bind(Section, "PoisonDamage", 90f, "③毒の煙: 毒の合計ダメージ（スライムと同じ 90）。");
            PoisonTtlMult = c.Bind(Section, "PoisonTtlMult", 2f, "③毒の煙: 効き目の長さ（スライムの何倍か）。");
            PoisonIntervalMult = c.Bind(Section, "PoisonIntervalMult", 0.5f, "③毒の煙: 毒が入る間隔（スライムの何倍か。0.5 で回数は 長さ×2 倍）。");
            CloudSeconds = c.Bind(Section, "CloudSeconds", 6f, "③毒の煙: 煙が残る秒数（その間に入った人にも毒が付く）。");
        }
    }

    public enum ChestTrapKind { None = 0, Arrows = 1, Tar = 2, Poison = 3 }

    /// <summary>1回の罠の記録（ログと試験のため）。</summary>
    public sealed class ChestTrapCast
    {
        public ChestTrapKind Kind;
        public int Id;
        public float StartTime;
        public int Shots, Hits, Lured, Poisoned;
        public readonly HashSet<Character> Targets = new HashSet<Character>();
        public readonly HashSet<Character> HitChars = new HashSet<Character>();
        public readonly Dictionary<Character, int> PoisonTicks = new Dictionary<Character, int>();
        public readonly Dictionary<Character, float> Damage = new Dictionary<Character, float>();
        /// <summary>引き寄せた敵と、向かわせる人（送り直しに使う）。</summary>
        public readonly Dictionary<Character, Character> LuredPairs = new Dictionary<Character, Character>();
        public bool Done;
    }

    /// <summary>
    /// タールの引き寄せの判断だけ（Unity に触らない・offline_check の ChestTrapLureCheck で表と突き合わせる）。2026-12-05 キュー fb1205 J-13。
    /// 友人「タール罠が全然敵が集まってこない上になんかただその部屋に沸くようになってる」の原因（段B・1.0 の MonsterAI を逆コンパイル）:
    ///   ①眠っている敵（ダンジョンの骸骨・ドラウグル）は MonsterAI.UpdateAI が UpdateSleep の後に何もせず戻る。前の引き寄せは狙いを向けるだけで起こさなかったので、動かない。
    ///     近くの敵だけが音（m_noiseWakeup）と距離（m_wakeupRange）で起きて、その部屋で起き上がる＝「その部屋に湧く」ように見えた。
    ///   ②壁越しで見えない・聞こえない敵は、m_maxChaseDistance を越えると1秒で、そうでなくても 30 秒で狙いを捨てる（UpdateTarget）。1回送るだけでは途中で諦める。
    /// </summary>
    internal static class ChestTrapLure
    {
        [Flags] public enum Step { None = 0, Wake = 1, Target = 2 }

        /// <summary>引き寄せの知らせを受けた敵の端末ですること。持ち主でなければ何もしない。眠っていれば起こしてから狙わせる。</summary>
        public static Step OnLure(bool owner, bool sleeping, bool targetFound)
        {
            if (!owner || !targetFound) return Step.None;
            return sleeping ? (Step.Wake | Step.Target) : Step.Target;
        }

        /// <summary>引き寄せる相手か（同じ階層の、飼いならしていない生きた敵）。</summary>
        public static bool Eligible(bool isPlayer, bool tamed, bool dead, float dy, float maxDy, bool monsterAI, bool enemy) =>
            !isPlayer && !tamed && !dead && Math.Abs(dy) <= maxDy && monsterAI && enemy;

        /// <summary>送り直すか。罠が出てから hold 秒の間、前に送ってから interval 秒たったら送る。</summary>
        public static bool ShouldResend(float now, float start, float hold, float lastSent, float interval) =>
            hold > 0f && now - start <= hold && now - lastSent >= Math.Max(0.1f, interval);
    }

    /// <summary>弾に付ける印（どの罠の弾か）。</summary>
    internal sealed class ChestTrapTag : MonoBehaviour
    {
        public ChestTrapCast Cast;
    }

    public static class ChestTrap
    {
        internal const string Tag = "[Everheim/罠] ";
        private const string DoneKey = "everheim_trap_done";
        private static readonly HashSet<ZDOID> _resolved = new HashSet<ZDOID>();
        private static readonly List<ChestTrapCast> _casts = new List<ChestTrapCast>();
        private static int _nextId = 1;
        private static ChestTrapRunner _runner;

        public static IReadOnlyList<ChestTrapCast> Casts => _casts;
        private static string N(float v) => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

        // ───── 箱 ─────

        internal static bool Eligible(Container c)
        {
            if (ChestTrapConfig.Enabled == null || !ChestTrapConfig.Enabled.Value || c == null) return false;
            string name = Utils.GetPrefabName(c.gameObject);
            bool head = false;
            foreach (string p in ChestTrapConfig.ChestPrefix.Value.Split(','))
                if (p.Trim().Length > 0 && name.StartsWith(p.Trim(), StringComparison.Ordinal)) head = true;
            if (!head) return false;
            foreach (string s in ChestTrapConfig.Skip.Value.Split(','))
                if (s.Trim().Length > 0 && name.IndexOf(s.Trim(), StringComparison.OrdinalIgnoreCase) >= 0) return false;
            if (ChestTrapConfig.InteriorOnly.Value && c.transform.position.y < ChestTrapConfig.MinY.Value) return false;
            return true;
        }

        /// <summary>この箱の罠（無いなら None）。ZDO の番号から決まるので、誰が見ても同じ。</summary>
        public static ChestTrapKind KindFor(ZDOID id)
        {
            int h = unchecked((int)(id.UserID * 31L + id.ID) * 397 ^ (ChestTrapConfig.Seed?.Value ?? 0) * 7919);
            var rnd = new System.Random(h);
            if (rnd.NextDouble() >= (ChestTrapConfig.TrapChance?.Value ?? 0f)) return ChestTrapKind.None;
            var kinds = new List<ChestTrapKind>();
            foreach (string s in (ChestTrapConfig.Types?.Value ?? "").Split(','))
                if (Enum.TryParse(s.Trim(), true, out ChestTrapKind k) && k != ChestTrapKind.None) kinds.Add(k);
            return kinds.Count == 0 ? ChestTrapKind.None : kinds[rnd.Next(kinds.Count)];
        }

        /// <summary>Container.Interact の前。罠のある箱なら判定を始め、開くのは判定の後。</summary>
        internal static bool BeforeInteract(Container c, Humanoid who, bool hold, ref bool result)
        {
            if (hold || who == null || who != Player.m_localPlayer || !Eligible(c)) return true;
            ZNetView nv = c.GetComponent<ZNetView>();
            ZDO zdo = nv != null ? nv.GetZDO() : null;
            if (zdo == null) return true;
            ZDOID id = zdo.m_uid;
            if (_resolved.Contains(id) || zdo.GetBool(DoneKey)) return true;
            ChestTrapKind kind = KindFor(id);
            if (kind == ChestTrapKind.None) return true;
            result = true;
            if (SkillCheck.Active) return false;
            Vector3 pos = c.transform.position;
            int grade = GradeOf(c, zdo);
            SkillCheckSpec spec = SpecFor(grade);
            Plugin.Log.LogInfo(Tag + $"箱 {Utils.GetPrefabName(c.gameObject)} 等級={grade} 周={spec.Laps} 逆回り={spec.ReverseChance:0.00} 縮み={spec.ShrinkPerLap:0.00}");
            bool started = SkillCheck.Begin(r =>
            {
                _resolved.Add(id);
                // 持ち主の ZDO に「判定済み」の印。🔴 宝箱が登録している名前は「RPC_Discovered」（Container.Awake）。
                // ゲーム本体は Interact で「discovered」を呼んでいて届かない（逆コンパイルして読んだ・ログの「Failed to find rpc method 327122920」＝"discovered" の番号）。
                // それを写していたため、印は一度も付かず、ほかの人・入り直した後は同じ箱で罠がまた出ていた（2026-11-27 の E2E で分かった）
                if (nv != null && nv.IsValid()) nv.InvokeRPC("RPC_Discovered", DoneKey.GetStableHashCode());
                Plugin.Log.LogInfo(Tag + $"箱 {Utils.GetPrefabName(c.gameObject)} の罠={kind} 判定={r}");
                if (r == SkillCheckResult.Fail)
                {
                    // 弾は箱のふたより上から出す（0.8m だとタールの弾（当たりの球 1.5m）が箱そのものに当たって消えた・2026-11-23 ゲームの中で）
                    Fire(kind, pos + Vector3.up * 1.6f, NearPlayers(pos, ChestTrapConfig.TargetRadius.Value), "箱");
                    if (!ChestTrapConfig.OpenOnFail.Value) return;
                }
                if (c != null && Player.m_localPlayer != null) c.Interact(Player.m_localPlayer, false, false);
            }, spec);
            return !started;   // 判定を始められなければ（画面が無い等）、普通に開く
        }

        /// <summary>箱の等級（1〜5）。ZDO の everheim_chest_grade → 名前の表 GradeMap → 1。</summary>
        public static int GradeOf(Container c, ZDO zdo)
        {
            int g = zdo != null ? zdo.GetInt("everheim_chest_grade") : 0;
            if (g > 0) return Mathf.Clamp(g, 1, 5);
            string name = Utils.GetPrefabName(c.gameObject).ToLowerInvariant();
            foreach (string kv in (ChestTrapConfig.GradeMap?.Value ?? "").Split(','))
            {
                int i = kv.IndexOf(':');
                if (i <= 0) continue;
                if (name.Contains(kv.Substring(0, i).Trim().ToLowerInvariant()) && int.TryParse(kv.Substring(i + 1).Trim(), out int v))
                    return Mathf.Clamp(v, 1, 5);
            }
            return 1;
        }

        /// <summary>
        /// 等級からスキルチェックの形を決める（作者「等級の高いチェストはスキルチェックも一回じゃない。2-5週目に入ったり、
        /// 1周した段階で逆時計回りになったり、1周するごとに判定がだんだん小さくなったりさせたい」）。
        /// 周の数＝等級（等級1は1周・等級5は5周）。逆回りと縮みは等級が一定以上のとき。
        /// </summary>
        public static SkillCheckSpec SpecFor(int grade)
        {
            return new SkillCheckSpec
            {
                Laps = Mathf.Clamp(grade, 1, 5),
                ReverseChance = grade >= ChestTrapConfig.ReverseFromGrade.Value ? ChestTrapConfig.ReverseChance.Value : 0f,
                ShrinkPerLap = grade >= ChestTrapConfig.ShrinkFromGrade.Value ? ChestTrapConfig.ShrinkPerLap.Value : 1f,
            };
        }

        internal static List<Character> NearPlayers(Vector3 pos, float radius)
        {
            var ps = new List<Player>();
            Player.GetPlayersInRange(pos, radius, ps);
            var list = new List<Character>();
            foreach (Player p in ps) if (p != null && !p.IsDead()) list.Add(p);
            return list;
        }

        // ───── 罠 ─────

        /// <summary>罠を出す。targets は狙う人（ふつうは近くのプレイヤー。試験では的）。</summary>
        public static ChestTrapCast Fire(ChestTrapKind kind, Vector3 origin, IList<Character> targets, string why)
        {
            var cast = new ChestTrapCast { Kind = kind, Id = _nextId++, StartTime = Time.time };
            foreach (Character t in targets) if (t != null) cast.Targets.Add(t);
            _casts.Add(cast);
            if (_runner == null)
            {
                var go = new GameObject("EverheimChestTrapRunner");
                UnityEngine.Object.DontDestroyOnLoad(go);
                _runner = go.AddComponent<ChestTrapRunner>();
            }
            Plugin.Log.LogInfo(Tag + $"発動 #{cast.Id} 種類={kind} 狙う人={cast.Targets.Count} 位置=({N(origin.x)},{N(origin.y)},{N(origin.z)}) 出どころ={why}");
            IEnumerator co = kind == ChestTrapKind.Arrows ? Arrows(cast, origin)
                           : kind == ChestTrapKind.Tar ? Tar(cast, origin)
                           : kind == ChestTrapKind.Poison ? Poison(cast, origin) : null;
            if (co != null) _runner.StartCoroutine(Wrap(cast, co));
            if (co != null && kind == ChestTrapKind.Tar && ChestTrapConfig.LureHoldSeconds.Value > 0f) _runner.StartCoroutine(Resend(cast));
            else cast.Done = true;
            return cast;
        }

        private static IEnumerator Wrap(ChestTrapCast cast, IEnumerator body)
        {
            while (true)
            {
                object cur;
                try
                {
                    if (!body.MoveNext()) break;
                    cur = body.Current;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError(Tag + $"#{cast.Id} 例外: " + e);
                    break;
                }
                yield return cur;
            }
            yield return new WaitForSeconds(0.6f);   // 最後の弾が届く分
            cast.Done = true;
            Plugin.Log.LogInfo(Tag + $"終わり #{cast.Id} 種類={cast.Kind} 弾={cast.Shots} 当たり={cast.Hits} 当たった人={cast.HitChars.Count} 引き寄せた敵={cast.Lured} 毒を付けた人={cast.Poisoned}");
        }

        private static GameObject ArrowPrefab()
        {
            GameObject item = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab("ArrowWood") : null;
            return item != null ? item.GetComponent<ItemDrop>()?.m_itemData?.m_shared?.m_attack?.m_attackProjectile : null;
        }

        private static IEnumerator Arrows(ChestTrapCast cast, Vector3 origin)
        {
            GameObject prefab = ArrowPrefab();
            if (prefab == null) { Plugin.Log.LogWarning(Tag + "矢の弾が見つからない（ArrowWood）"); yield break; }
            int n = Mathf.Max(1, ChestTrapConfig.ArrowCount.Value);
            for (int i = 0; i < n; i++)
            {
                foreach (Character t in cast.Targets)
                {
                    if (t == null || t.IsDead()) continue;
                    var hit = new HitData();
                    hit.m_damage.m_pierce = ChestTrapConfig.ArrowPierceTotal.Value / n;
                    hit.m_statusEffectHash = ArrowPctHash;   // 受けた人の端末で、最大体力の割合を足す印（ObjectDB に無い名前なので状態は付かない）
                    hit.m_dodgeable = true;
                    hit.m_blockable = true;
                    hit.m_pushForce = 5f;
                    Shoot(cast, prefab, origin, t, ChestTrapConfig.ArrowSpeed.Value, hit);
                }
                yield return new WaitForSeconds(ChestTrapConfig.ArrowInterval.Value);
            }
        }

        private static IEnumerator Tar(ChestTrapCast cast, Vector3 origin)
        {
            GameObject prefab = ZNetScene.instance != null ? ZNetScene.instance.GetPrefab("blobtar_projectile_tarball") : null;
            if (prefab == null) { Plugin.Log.LogWarning(Tag + "タールの弾が見つからない（blobtar_projectile_tarball）"); yield break; }
            float end = Time.time + ChestTrapConfig.TarSeconds.Value;
            while (Time.time < end)
            {
                foreach (Character t in cast.Targets)
                {
                    if (t == null || t.IsDead()) continue;
                    var hit = new HitData();
                    hit.m_damage.m_blunt = ChestTrapConfig.TarDamage.Value;
                    hit.m_dodgeable = true;
                    hit.m_blockable = true;
                    hit.m_statusEffectHash = "Tared".GetStableHashCode();   // バニラのタールのまとわりつき（遅くなる）
                    Shoot(cast, prefab, origin, t, ChestTrapConfig.TarSpeed.Value, hit);
                }
                yield return new WaitForSeconds(Mathf.Max(0.05f, ChestTrapConfig.TarInterval.Value));
            }
        }

        private static void Shoot(ChestTrapCast cast, GameObject prefab, Vector3 origin, Character t, float speed, HitData hit)
        {
            Vector3 aim = t.GetCenterPoint() + UnityEngine.Random.insideUnitSphere * 0.15f;
            Projectile pp = prefab.GetComponent<Projectile>();
            float g = pp != null ? pp.m_gravity : 0f;
            float dist = Vector3.Distance(origin, aim);
            float tt = dist / Mathf.Max(1f, speed);
            aim += Vector3.up * (0.5f * g * tt * tt);   // 重さで落ちる分だけ上を狙う
            Vector3 dir = (aim - origin).normalized;
            GameObject go = UnityEngine.Object.Instantiate(prefab, origin + dir * 1.0f, Quaternion.LookRotation(dir));
            Projectile p = go.GetComponent<Projectile>();
            if (p == null) { UnityEngine.Object.Destroy(go); return; }
            p.m_noDamageFriendly = false;   // 持ち主の無い弾（罠）なので、敵味方の見分けを使わない
            go.AddComponent<ChestTrapTag>().Cast = cast;
            p.Setup(null, dir * speed, -1f, hit, null, null);
            if (cast.Shots == 0) Plugin.Log.LogInfo(Tag + $"弾 {prefab.name}: aoe={p.m_aoe:0.0} 重さ={p.m_gravity:0.0} 寿命={p.m_ttl:0.0} 速さ={speed:0.0} 距離={dist:0.0} 出る所=({go.transform.position.x:0.0},{go.transform.position.y:0.0},{go.transform.position.z:0.0}) 狙い=({aim.x:0.0},{aim.y:0.0},{aim.z:0.0})");
            cast.Shots++;
        }

        /// <summary>Projectile.OnHit の前。罠の弾が人に当たったら数え、タールなら敵を引き寄せる。</summary>
        private static int _diag;

        internal static void OnProjectileHit(Projectile p, Collider col, Vector3 hitPoint)
        {
            ChestTrapTag tag = p != null ? p.GetComponent<ChestTrapTag>() : null;
            if (tag == null || tag.Cast == null) return;
            if (tag.Cast.Kind == ChestTrapKind.Tar && tag.Cast.Shots <= 400 && _diag++ < 6)
                Plugin.Log.LogInfo(Tag + $"弾の当たり #{tag.Cast.Id} 当たった物={(col != null ? col.name + "/" + LayerMask.LayerToName(col.gameObject.layer) : "なし")} 点=({hitPoint.x:0.0},{hitPoint.y:0.0},{hitPoint.z:0.0}) aoe={p.m_aoe:0.0}");
            var hit = new List<Character>();
            if (p.m_aoe > 0f)
            {
                // タールの弾は範囲当て（Projectile.DoAOE＝当たった点のまわり m_aoe の全員）。当たった物が地面でも、範囲の中の人を数える（2026-11-23 ゲームの中で 0 と出た）
                Character.GetCharactersInRange(hitPoint, p.m_aoe, hit);
            }
            else if (col != null)
            {
                Character c = col.GetComponentInParent<Character>();
                if (c != null) hit.Add(c);
            }
            ChestTrapCast cast = tag.Cast;
            foreach (Character ch in hit)
            {
                if (ch == null || ch.IsDead()) continue;
                if (!ch.IsPlayer() && !cast.Targets.Contains(ch)) continue;      // 敵は数えない（試験の的は数える）
                if (p.m_dodgeable && ch.IsDodgeInvincible()) continue;          // 回避で避けた
                cast.Hits++;
                bool first = cast.HitChars.Add(ch);
                if (cast.Kind == ChestTrapKind.Tar && first) cast.Lured += Lure(ch, cast);
            }
        }

        /// <summary>ch のいる階層の敵を ch へ向かわせる。数を返す。</summary>
        internal static int Lure(Character ch, ChestTrapCast cast)
        {
            var list = new List<Character>();
            Character.GetCharactersInRange(ch.transform.position, ChestTrapConfig.LureRadius.Value, list);
            int n = 0;
            ZDOID target = ch.GetZDOID();
            foreach (Character c in list)
            {
                if (c == null || c == ch) continue;
                if (!ChestTrapLure.Eligible(c.IsPlayer(), c.IsTamed(), c.IsDead(), c.transform.position.y - ch.transform.position.y,
                        ChestTrapConfig.LureHeight.Value, c.GetBaseAI() is MonsterAI, BaseAI.IsEnemy(c, ch))) continue;
                ZNetView nv = c.GetComponent<ZNetView>();
                if (nv == null || !nv.IsValid()) continue;
                nv.InvokeRPC(ZNetView.Everybody, LureRpc, target);   // 持ち主だけが受けて、起こして向きを変える
                if (!cast.LuredPairs.ContainsKey(c)) cast.LuredPairs[c] = ch;
                n++;
            }
            Plugin.Log.LogInfo(Tag + $"#{cast.Id} タールが {ch.m_name} に当たった → 敵 {n} 体を引き寄せる（半径 {N(ChestTrapConfig.LureRadius.Value)}m・高さの差 {N(ChestTrapConfig.LureHeight.Value)}m 以内）");
            return n;
        }

        internal const string LureRpc = "Everheim_TrapLure";
        internal const string PoisonRpc = "Everheim_TrapPoison";

        /// <summary>罠の矢の印。HitData.m_statusEffectHash に入れて弾から受けた人まで運ぶ（Projectile.Setup がそのまま写す）。</summary>
        internal static readonly int ArrowPctHash = "Everheim_TrapArrowPct".GetStableHashCode();

        /// <summary>今の RPC_Damage で盾が受けたか（Humanoid.BlockAttack の結果）。</summary>
        [ThreadStatic] internal static bool BlockedNow;

        /// <summary>
        /// 受けた人の端末の ApplyDamage の前（鎧と盾の後）。罠の矢なら、最大体力 × ArrowHealthPct ÷ 本数 を鎧を通さないダメージとして足す。
        /// 盾で受けたときは足さない（矢の刺突は盾の分だけ減るのはバニラどおり）。回避で避けた矢は RPC_Damage の頭で捨てられるのでここへ来ない。
        /// </summary>
        internal static void AddArrowPct(Character ch, HitData hit)
        {
            if (ch == null || hit == null || hit.m_statusEffectHash != ArrowPctHash) return;
            hit.m_statusEffectHash = 0;   // 2回足さない
            if (!ch.IsPlayer() || BlockedNow) return;
            int n = Mathf.Max(1, ChestTrapConfig.ArrowCount.Value);
            float add = ch.GetMaxHealth() * ChestTrapConfig.ArrowHealthPct.Value / n;
            if (add <= 0f) return;
            hit.m_damage.m_damage += add;
            if (_pctLog++ < 6) Plugin.Log.LogInfo(Tag + $"矢の割合ダメージ {ch.m_name}: 最大体力 {N(ch.GetMaxHealth())} × {N(ChestTrapConfig.ArrowHealthPct.Value)} ÷ {n} = +{N(add)}");
        }
        private static int _pctLog;

        internal static void OnLureRpc(MonsterAI ai, ZDOID targetId)
        {
            ZNetView nv = ai != null ? ai.GetComponent<ZNetView>() : null;
            if (nv == null || ZNetScene.instance == null) return;
            GameObject tg = ZNetScene.instance.FindInstance(targetId);
            Character t = tg != null ? tg.GetComponent<Character>() : null;
            bool sleeping = ai.IsSleeping();
            ChestTrapLure.Step step = ChestTrapLure.OnLure(nv.IsOwner(), sleeping, t != null);
            if (step == ChestTrapLure.Step.None) return;
            Traverse tr = Traverse.Create(ai);
            if ((step & ChestTrapLure.Step.Wake) != 0)
            {
                tr.Method("Wakeup").GetValue();   // 眠っている敵は起こさないと動かない（MonsterAI.UpdateAI が眠りの間は戻る）
                if (_wakeLog++ < 8) Plugin.Log.LogInfo(Tag + $"TRAPLURE_WAKE {ai.name} を起こした");
            }
            tr.Field("m_targetCreature").SetValue(null);
            tr.Method("SetTarget", new[] { typeof(Character) }).GetValue(t);
            tr.Method("SetAlerted", new[] { typeof(bool) }).GetValue(true);
        }

        private static int _wakeLog;

        /// <summary>タールの後も、引き寄せた敵へ狙いを送り直す（LureHoldSeconds の間・LureResendSeconds おき）。</summary>
        private static IEnumerator Resend(ChestTrapCast cast)
        {
            float last = Time.time;
            int sent = 0;
            while (true)
            {
                float now = Time.time;
                if (now - cast.StartTime > ChestTrapConfig.LureHoldSeconds.Value) break;
                if (cast.LuredPairs.Count > 0 && ChestTrapLure.ShouldResend(now, cast.StartTime, ChestTrapConfig.LureHoldSeconds.Value, last, ChestTrapConfig.LureResendSeconds.Value))
                {
                    last = now;
                    foreach (var kv in cast.LuredPairs)
                    {
                        Character c = kv.Key, t = kv.Value;
                        if (c == null || t == null || c.IsDead() || t.IsDead()) continue;
                        ZNetView nv = c.GetComponent<ZNetView>();
                        if (nv == null || !nv.IsValid()) continue;
                        nv.InvokeRPC(ZNetView.Everybody, LureRpc, t.GetZDOID());
                        sent++;
                    }
                }
                yield return new WaitForSeconds(0.25f);
            }
            if (cast.LuredPairs.Count > 0) Plugin.Log.LogInfo(Tag + $"TRAPLURE_RESEND #{cast.Id} 敵 {cast.LuredPairs.Count} 体へ 送り直し {sent} 回");
        }

        private static IEnumerator Poison(ChestTrapCast cast, Vector3 origin)
        {
            SpawnCloud(origin);
            float end = Time.time + ChestTrapConfig.CloudSeconds.Value;
            var got = new HashSet<Character>();
            while (true)
            {
                float r = ChestTrapConfig.PoisonRadius.Value;
                var inRange = new List<Character>();
                foreach (Character t in cast.Targets)      // 試験の的
                    if (t != null && !t.IsDead() && Vector3.Distance(t.transform.position, origin) <= r) inRange.Add(t);
                foreach (Character p in NearPlayers(origin, r)) if (!inRange.Contains(p)) inRange.Add(p);
                foreach (Character t in inRange)
                {
                    if (!got.Add(t)) continue;
                    if (Mathf.Abs(t.transform.position.y - origin.y) > ChestTrapConfig.LureHeight.Value) continue;
                    cast.Targets.Add(t);
                    cast.HitChars.Add(t);
                    cast.Poisoned++;
                    ZNetView nv = t.GetComponent<ZNetView>();
                    if (nv != null && nv.IsValid())
                        nv.InvokeRPC(ZNetView.Everybody, PoisonRpc, ChestTrapConfig.PoisonDamage.Value, ChestTrapConfig.PoisonTtlMult.Value, ChestTrapConfig.PoisonIntervalMult.Value);
                }
                if (Time.time >= end) break;
                yield return new WaitForSeconds(0.5f);
            }
        }

        private static void SpawnCloud(Vector3 origin)
        {
            // スライムの毒の煙の見た目を探す: 攻撃の spawnOnTrigger → 攻撃と品の効果（m_triggerEffect）の vfx（＝vfx_blob_attack）。
            GameObject item = ObjectDB.instance != null ? ObjectDB.instance.GetItemPrefab("blob_attack_aoe") : null;
            Attack atk = item != null ? item.GetComponent<ItemDrop>()?.m_itemData?.m_shared?.m_attack : null;
            if (atk == null) { Plugin.Log.LogWarning(Tag + "スライムの攻撃が見つからない（blob_attack_aoe）"); return; }
            GameObject cloud = atk.m_spawnOnTrigger;
            var seen = new List<string>();
            var shared = item.GetComponent<ItemDrop>()?.m_itemData?.m_shared;
            foreach (object owner in new object[] { atk, shared })
            {
                if (owner == null) continue;
                foreach (var f in owner.GetType().GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                {
                    if (f.FieldType != typeof(EffectList)) continue;
                    var el = f.GetValue(owner) as EffectList;
                    if (el?.m_effectPrefabs == null) continue;
                    foreach (EffectList.EffectData ed in el.m_effectPrefabs)
                    {
                        if (ed?.m_prefab == null) continue;
                        seen.Add(f.Name + ":" + ed.m_prefab.name);
                        // スライムの煙は攻撃の効果（m_triggerEffect）の vfx_blob_attack（2026-11-23 複製で一覧を取った）。当たりの火花（m_hitEffect）は選ばない
                        if (cloud == null && f.Name == "m_triggerEffect" && ed.m_prefab.name.StartsWith("vfx", StringComparison.OrdinalIgnoreCase))
                            cloud = ed.m_prefab;
                    }
                }
            }
            if (cloud == null && ZNetScene.instance != null)
            {
                var names = new List<string>();
                foreach (GameObject pf in ZNetScene.instance.m_prefabs)
                {
                    if (pf == null || pf.name.IndexOf("blob", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    bool ps = pf.GetComponentInChildren<ParticleSystem>(true) != null;
                    names.Add(pf.name + (ps ? "(粒)" : ""));
                    if (cloud == null && ps && pf.GetComponentInChildren<Aoe>(true) != null) cloud = pf;
                }
                Plugin.Log.LogInfo(Tag + "blob を含む prefab: " + string.Join(",", names));
            }
            if (cloud == null) { Plugin.Log.LogWarning(Tag + "スライムの毒の煙の見た目が見つからない（見た物: " + string.Join(",", seen) + "）"); return; }
            GameObject go = UnityEngine.Object.Instantiate(cloud, origin, Quaternion.identity);
            float orig = 4f;
            foreach (Aoe a in go.GetComponentsInChildren<Aoe>())
            {
                orig = Mathf.Max(0.5f, a.m_radius);
                a.m_damage = default(HitData.DamageTypes);   // ダメージは毒の RPC で付ける（回避で避けられないように）
                a.m_statusEffect = "";
                a.m_radius = 0.01f;
            }
            float s = ChestTrapConfig.PoisonRadius.Value / orig;
            go.transform.localScale = Vector3.one * s;
            foreach (ParticleSystem ps in go.GetComponentsInChildren<ParticleSystem>())
            {
                var main = ps.main;
                main.scalingMode = ParticleSystemScalingMode.Hierarchy;   // 大きさを親に合わせて広げる
            }
            Plugin.Log.LogInfo(Tag + $"毒の煙 {cloud.name} を {N(s)} 倍で出した（元の半径 {N(orig)}m → {N(ChestTrapConfig.PoisonRadius.Value)}m・候補 {string.Join(",", seen)}）");
        }

        /// <summary>持ち主の側で毒を付ける。スライムの毒（damage）の長さと間隔を倍率で変える。</summary>
        internal static void OnPoisonRpc(Character ch, float damage, float ttlMult, float intervalMult)
        {
            ZNetView nv = ch != null ? ch.GetComponent<ZNetView>() : null;
            if (nv == null || !nv.IsOwner() || ch.IsDead()) return;
            StatusEffect se = ch.GetSEMan().AddStatusEffect("Poison".GetStableHashCode(), true);
            if (!(se is SE_Poison p)) { Plugin.Log.LogWarning(Tag + "毒の状態が付かなかった"); return; }
            float per = ch.IsPlayer() ? p.m_TTLPerDamagePlayer : p.m_TTLPerDamage;
            float baseTtl = p.m_baseTTL + Mathf.Pow(damage * per, p.m_TTLPower);   // スライム（バニラ）の長さ
            int baseHits = Mathf.Max(1, (int)(baseTtl / p.m_damageInterval));
            float ttl = baseTtl * ttlMult;
            float interval = Mathf.Max(0.1f, p.m_damageInterval * intervalMult);
            int hits = Mathf.Max(1, (int)(ttl / interval));
            p.m_ttl = ttl;
            p.m_damageInterval = interval;
            Traverse tr = Traverse.Create(p);
            tr.Field("m_damageLeft").SetValue(damage);
            tr.Field("m_damagePerHit").SetValue(damage / hits);
            tr.Field("m_timer").SetValue(interval);
            Plugin.Log.LogInfo(Tag + $"毒 {ch.m_name}: スライムなら 長さ {N(baseTtl)}s・{baseHits} 回 → 罠は 長さ {N(ttl)}s・{hits} 回・1回 {damage / hits:0.00}（合計 {N(damage)}）");
        }

        /// <summary>罠を受けた人の毒の回数とダメージを数える（ログと試験のため）。</summary>
        internal static void OnApplyDamage(Character ch, HitData hit, float before)
        {
            if (ch == null || hit == null) return;
            float lost = Mathf.Max(0f, before - ch.GetHealth());
            for (int i = _casts.Count - 1; i >= 0; i--)
            {
                ChestTrapCast c = _casts[i];
                if (!c.Targets.Contains(ch) || Time.time - c.StartTime > 60f) continue;
                if (hit.m_hitType == HitData.HitType.Poisoned)
                {
                    if (c.Kind != ChestTrapKind.Poison) continue;
                    c.PoisonTicks.TryGetValue(ch, out int k);
                    c.PoisonTicks[ch] = k + 1;
                }
                c.Damage.TryGetValue(ch, out float d);
                c.Damage[ch] = d + lost;
                return;
            }
        }
    }

    internal sealed class ChestTrapRunner : MonoBehaviour { }

    [HarmonyPatch(typeof(Container), nameof(Container.Interact))]
    public static class Container_Interact_ChestTrap
    {
        private static bool Prefix(Container __instance, Humanoid character, bool hold, ref bool __result)
        {
            try { return ChestTrap.BeforeInteract(__instance, character, hold, ref __result); }
            catch (Exception e) { Plugin.Log.LogError(ChestTrap.Tag + "箱で例外: " + e); return true; }
        }
    }

    [HarmonyPatch(typeof(Projectile), nameof(Projectile.OnHit))]
    public static class Projectile_OnHit_ChestTrap
    {
        private static void Prefix(Projectile __instance, Collider collider, Vector3 hitPoint)
        {
            try { ChestTrap.OnProjectileHit(__instance, collider, hitPoint); }
            catch (Exception e) { Plugin.Log.LogError(ChestTrap.Tag + "弾で例外: " + e); }
        }
    }

    [HarmonyPatch(typeof(MonsterAI), "Awake")]
    public static class MonsterAI_Awake_ChestTrap
    {
        private static void Postfix(MonsterAI __instance)
        {
            ZNetView nv = __instance.GetComponent<ZNetView>();
            if (nv == null || nv.GetZDO() == null) return;
            nv.Register<ZDOID>(ChestTrap.LureRpc, (sender, id) => ChestTrap.OnLureRpc(__instance, id));
        }
    }

    [HarmonyPatch(typeof(Character), "Awake")]
    public static class Character_Awake_ChestTrap
    {
        private static void Postfix(Character __instance)
        {
            ZNetView nv = __instance.GetComponent<ZNetView>();
            if (nv == null || nv.GetZDO() == null) return;
            nv.Register<float, float, float>(ChestTrap.PoisonRpc, (sender, d, t, i) => ChestTrap.OnPoisonRpc(__instance, d, t, i));
        }
    }

    [HarmonyPatch(typeof(Character), "RPC_Damage")]
    public static class Character_RPC_Damage_ChestTrapBlock
    {
        private static void Prefix() => ChestTrap.BlockedNow = false;
    }

    [HarmonyPatch(typeof(Humanoid), "BlockAttack")]
    public static class Humanoid_BlockAttack_ChestTrap
    {
        private static void Postfix(bool __result) { if (__result) ChestTrap.BlockedNow = true; }
    }

    [HarmonyPatch(typeof(Character), nameof(Character.ApplyDamage))]
    public static class Character_ApplyDamage_ChestTrap
    {
        private static void Prefix(Character __instance, HitData hit, out float __state)
        {
            __state = __instance.GetHealth();
            try { ChestTrap.AddArrowPct(__instance, hit); }
            catch (Exception e) { FirstN.Log("trap.pct", 3, ChestTrap.Tag + "矢の割合ダメージで落ちた: " + e.Message); }
        }

        private static void Postfix(Character __instance, HitData hit, float __state)
        {
            if (ChestTrap.Casts.Count == 0) return;
            try { ChestTrap.OnApplyDamage(__instance, hit, __state); }
            catch (Exception e) { Plugin.Log.LogError(ChestTrap.Tag + "数えるところで例外: " + e); }
        }
    }
}
