using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization.Formatters.Binary;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 125_Containers — 箱まわり3本（rendl0449-CraftFromContainers・Roses-SmarterContainers・
    /// Goldenrevolver-Quick_Stack_Store_Sort_Trash_Restock）の作り直しと、新しく足す働き（2026-11-18）。
    ///
    /// 作者の言葉（逐語・要件の正本は docs/design/箱まわりの作り直し_要件_20261118.md）:
    ///   「Roses-SmarterContainers rendl0449-CraftFromContainers この二つは便利すぎるから、似た機能でより便利な形でEverheimに実装したい。…」
    ///   「Quick Stack簡単そうじゃない？できれば、ここら辺全部自分たちの手で再現したい。」
    ///   「基本的に、近くの箱を全て一括でソートする機能が新しく欲しいのと、種類ごとに分けられる機能と中身から自動で決めるようにしたい。」
    ///
    /// ファイルの分け方:
    ///   ContainersCore.cs   設定・サーバーとの同期・箱の一覧・持ち主の受け渡し・仲間の判定・お気に入りの記録
    ///   ContainersCraft.cs  R1 近くの箱から使う（作る・建てる・炉・焚き火・料理台・バリスタ）
    ///   ContainersFeed.cs   R2 炉・窯・焚き火へ箱から自動で補給 ／ R3 炉から出た物をまとめる
    ///   ContainersStack.cs  R4 送る・並べる・補充・全部入れる・捨てる・お気に入り ／ R5 近くの箱を全部まとめて仕分ける
    ///   ContainersUi.cs     箱の画面のボタン・お気に入りの枠
    ///
    /// 🔴 106_Replace の型: 元の mod が入っている間は、その mod の働きの分だけ黙る（Replace.On）。
    ///   R1＝CraftFromContainers、R4 の仲間へ送る＝SmarterContainers、R4 のほか＝Quick Stack。R2・R3・R5 は新しい働きなので、元の mod が居ても動く。
    /// 🔴 マルチ: 箱の中身を変えるのは、その箱の ZDO の持ち主になってから（バニラの「スタックを置く」と同じ受け渡し＝BoxLease）。
    ///   開いている人がいる箱には受け渡しを断られるので触らない（元の SmarterContainers の ExcludeContainersOpenedByOthers と同じ）。
    /// </summary>
    internal static class Boxes
    {
        internal const string Section = "125_Containers";
        internal const string CfcGuid = "aedenthorn.CraftFromContainers";
        internal const string ScGuid = "flueno.SmartContainers";
        internal const string QsGuid = "goldenrevolver.quick_stack_store";

        // 置き換えの切り替え（106_Replace の節に並べる。ReplaceCommon.cs は触らずにここで結ぶ）
        public static ConfigEntry<bool> SwCraft, SwGroups, SwStack;

        // R1 範囲（サーバーと同期）
        public static ConfigEntry<float> BaseRange, StationMult, OutdoorMult;
        // R2・R3（サーバーと同期）
        public static ConfigEntry<bool> AutoFeed, StackOutput;
        public static ConfigEntry<float> FeedInterval;
        public static ConfigEntry<string> FuelDisallow, OreDisallow;
        public static ConfigEntry<string> FeedSkip;
        // 修飾キー（元の CraftFromContainers の既定）
        public static ConfigEntry<KeyCode> PreventKey, PullKey, FillAllKey, FavoriteKey;
        // R4・R5 のキー（元の Quick Stack の既定。仕分けは新しい）
        public static ConfigEntry<KeyboardShortcut> QuickStackKey, SortKey, RestockKey, BulkSortKey, TrashKey;
        public static ConfigEntry<bool> StackToGroup, RestockOnlyAmmoFood, ShowButtons;
        // 仲間
        public static ConfigEntry<string> Groups, Prefixes, Postfixes;

        // 2026-11-21: ローダーの差し替え（Carry）で古い版の「済み」が引き継がれ、設定の値（引き継がない）が空のまま動いた。印は引き継がない。
        [NoCarry] private static bool _bound;

        [NoCarry] private static int _tries;

        /// <summary>
        /// 2026-11-21: 友人の端末でここが途中で落ち、先に _bound を立てていたので残りの設定が null のままになった
        /// （箱の働きが全部切れ、右クリック・並べるボタン・作成の一覧が壊れた）。設定ファイルへの書き込みで落ちるのを疑い、
        /// 落ちたらファイルに書かずに結び直す。済みの印は結び終えてから立てる。それでも落ちたら3回で諦め、使う側は既定値で動く。
        /// </summary>
        internal static void Ensure()
        {
            if (_bound && SwCraft == null) { _bound = false; _tries = 0; }
            if (_bound || Plugin.Cfg == null || _tries >= 3) return;
            _tries++;
            ConfigFile c = Plugin.Cfg;
            try { BindAll(c); _bound = true; return; }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("[Everheim/箱] 設定を結ぶところで落ちた（ファイルに書かずに結び直す）: " + e);
                ClientErrors.Report("[Everheim/箱] 設定を結ぶところで落ちた", e);
            }
            bool save = c.SaveOnConfigSet;
            try { c.SaveOnConfigSet = false; BindAll(c); _bound = true; }
            catch (Exception e2) { ClientErrors.Report("[Everheim/箱] 書かずに結び直しても落ちた", e2); }
            finally { c.SaveOnConfigSet = save; }
        }

        [NoCarry] private static bool _registered;

        private static void BindAll(ConfigFile c)
        {
            SwCraft = c.Bind(Replace.Section, "CraftFromContainers", true,
                "true で、rendl0449-CraftFromContainers が入っていないとき、近くの箱の中身で作る・建てる・炉や焚き火へ入れる（125_Containers）を Everheim が受け持つ。");
            SwGroups = c.Bind(Replace.Section, "SmarterContainers", true,
                "true で、Roses-SmarterContainers が入っていないとき、同じ物の箱が無い品を同じ仲間の箱へ送る（125_Containers）を Everheim が受け持つ。");
            SwStack = c.Bind(Replace.Section, "QuickStack", true,
                "true で、Goldenrevolver-Quick_Stack_Store_Sort_Trash_Restock が入っていないとき、送る・並べる・補充・全部入れる・捨てる・お気に入り（125_Containers）を Everheim が受け持つ。");

            BaseRange = c.Bind(Section, "BaseRange", 20f,
                "台の届く範囲が分からないときの基準（m）。作業台の建てられる範囲と同じ 20。炉・窯・焚き火の範囲はこれに OutdoorMult を掛ける。サーバーの値が全員に効く。");
            StationMult = c.Bind(Section, "StationRangeMult", 1.5f,
                "作業台などの台で作る・建てるとき、台の届く範囲の何倍までの箱を使うか（2026-11-18 作者「作業台などの範囲の1.5倍くらい」）。サーバーの値が全員に効く。");
            OutdoorMult = c.Bind(Section, "OutdoorRangeMult", 2f,
                "炉・窯・焚き火・料理台・バリスタ（外に置く物）で、BaseRange の何倍までの箱を使うか（作者「少し遠めの2倍まで」）。自動補給も同じ範囲。サーバーの値が全員に効く。");
            AutoFeed = c.Bind(Section, "AutoFeed", true,
                "true で、炉・窯・焚き火・料理台へ近くの箱から燃料と鉱石を自動で入れる。箱ごとの入切は箱の画面の「補給」。各箱に各品を最後の1つ残す。サーバーの値が全員に効く。");
            FeedInterval = c.Bind(Section, "AutoFeedInterval", 3f, "自動補給を見る間隔（秒）。");
            StackOutput = c.Bind(Section, "StackSmelterOutput", false,
                "true で、炉・窯などから出て地面に落ちた物を、近くの同じ物とひとまとまりにする（地面の物の数を減らす）。既定 false（作者「いっぱいアイテムがあると幸せになれる」）。サーバーの値が全員に効く。");
            FuelDisallow = c.Bind(Section, "FuelDisallow", "RoundLog,FineWood", "燃料として箱から取らない物（プレハブ名・カンマ区切り。元の CraftFromContainers の既定）。");
            OreDisallow = c.Bind(Section, "OreDisallow", "RoundLog,FineWood", "炉・窯・料理台へ箱から入れない物（プレハブ名・カンマ区切り。元の既定。窯に上質な木と古木を入れない）。");
            FeedSkip = c.Bind(Section, "AutoFeedSkip", "charcoal_kiln",
                "自動補給をしない台（プレハブ名・カンマ区切り）。既定は炭焼き窯（2026-11-19 作者「止める方法ないからマジで拠点の木を吸い尽くす」）。手で入れるときの箱からの取り出しは今までどおり。サーバーの値が全員に効く。");

            PreventKey = c.Bind(Section, "PreventKey", KeyCode.LeftAlt, "押している間は箱の中身を使わない（元の CraftFromContainers の既定 left alt）。");
            PullKey = c.Bind(Section, "PullKey", KeyCode.LeftControl, "押しながら「作る」を押すと、作らずに材料を箱から手持ちへ取り出す（元の既定 left ctrl）。");
            FillAllKey = c.Bind(Section, "FillAllKey", KeyCode.LeftShift, "押しながら炉・焚き火・料理台・バリスタを使うと、入るだけ入れる（元の既定 left shift）。");
            FavoriteKey = c.Bind(Section, "FavoriteKey", KeyCode.LeftAlt, "押しながら持ち物の品をクリックするとお気に入り（送らない・並べ替えない・捨てない）。空のマスならマスをお気に入り。ドラッグ中に押しながら「捨てる」で、捨てる印の入切（元の Quick Stack の既定）。");

            QuickStackKey = c.Bind(Section, "QuickStackKey", new KeyboardShortcut(KeyCode.P), "手持ちを、同じ物が入っている近くの箱へ送る（箱を開いているときはその箱だけ。元の Quick Stack の既定 P）。");
            SortKey = c.Bind(Section, "SortKey", new KeyboardShortcut(KeyCode.O), "並べ替え（箱を開いているときは箱、閉じているときは手持ち。元の既定 O）。");
            RestockKey = c.Bind(Section, "RestockKey", new KeyboardShortcut(KeyCode.L), "手持ちの減った矢・食べ物を箱から補充（元の既定 L）。");
            BulkSortKey = c.Bind(Section, "BulkSortKey", new KeyboardShortcut(KeyCode.O, KeyCode.LeftShift), "近くの箱を全部まとめて仲間ごとに仕分ける（新しい働き）。");
            TrashKey = c.Bind(Section, "TrashKey", new KeyboardShortcut(KeyCode.Delete), "ドラッグ中の品を捨てる（確かめの窓が出る。捨てる印の品は窓なし。元の既定 Delete）。");
            StackToGroup = c.Bind(Section, "StackToGroup", true, "true で、同じ物の箱が無い品を、同じ仲間の箱（中身でいちばん多い仲間）へ送る（SmarterContainers の代わり）。");
            RestockOnlyAmmoFood = c.Bind(Section, "RestockOnlyAmmoAndConsumables", true, "true で、補充するのは矢と食べ物・薬だけ（元の既定）。");
            ShowButtons = c.Bind(Section, "ShowButtons", true, "true で、箱の画面と持ち物の画面にボタンを出す。");

            string[] sc = ReadSmartContainersDefaults();
            Groups = c.Bind(Section, "Groups", sc[0],
                "仲間の一覧（名前:品,品,…; で区切る。品は $item_ を除いた小文字の名前）。初めて結んだとき flueno.SmartContainers.cfg の [ItemGroup] を引き継いだ。");
            Prefixes = c.Bind(Section, "GroupPrefixes", sc[1], "名前の頭が同じ品を1つの仲間にする（元の [PrefixedItemGroups]）。");
            Postfixes = c.Bind(Section, "GroupPostfixes", sc[2], "名前の終わりが同じ品を1つの仲間にする（元の [PostfixedItemGroups]）。");

            if (!_registered)
            {
                _registered = true;
                ServerConfig.Register("ctBase", () => ServerConfig.Num(BaseRange.Value));
                ServerConfig.Register("ctSt", () => ServerConfig.Num(StationMult.Value));
                ServerConfig.Register("ctOut", () => ServerConfig.Num(OutdoorMult.Value));
                ServerConfig.Register("ctFeed", () => AutoFeed.Value ? "1" : "0");
                ServerConfig.Register("ctFeedSkip", () => FeedSkip.Value);
                ServerConfig.Register("ctStk", () => StackOutput.Value ? "1" : "0");
            }
        }

        // ---- 同期した値（サーバーの値が届いていればそれ、無ければ手元） ----
        internal static float Base { get { Ensure(); return Mathf.Max(1f, ServerConfig.GetFloat("ctBase", BaseRange != null ? BaseRange.Value : 20f)); } }
        internal static float StationM { get { Ensure(); return Mathf.Max(0f, ServerConfig.GetFloat("ctSt", StationMult != null ? StationMult.Value : 1.5f)); } }
        internal static float OutdoorM { get { Ensure(); return Mathf.Max(0f, ServerConfig.GetFloat("ctOut", OutdoorMult != null ? OutdoorMult.Value : 2f)); } }
        internal static HashSet<string> FeedSkips { get { Ensure(); return Split(ServerConfig.GetString("ctFeedSkip", FeedSkip != null ? FeedSkip.Value : "")); } }
        internal static bool FeedOn { get { Ensure(); return ServerConfig.GetInt("ctFeed", AutoFeed != null && AutoFeed.Value ? 1 : 0) != 0; } }
        internal static bool StackOutputOn { get { Ensure(); return ServerConfig.GetInt("ctStk", StackOutput != null && StackOutput.Value ? 1 : 0) != 0; } }
        internal static float OutdoorRange => Base * OutdoorM;

        // ---- 置き換えの判定（毎フレーム呼ばれるので2秒ごとに作り直す） ----
        private static float _onAt = -10f;
        private static bool _craft, _stack, _groups;

        private static void RefreshOn()
        {
            if (Time.realtimeSinceStartup - _onAt < 2f) return;
            _onAt = Time.realtimeSinceStartup;
            Ensure();
            _craft = Replace.On(SwCraft, CfcGuid);
            _stack = Replace.On(SwStack, QsGuid);
            _groups = Replace.On(SwGroups, ScGuid);
        }

        /// <summary>友人の端末で箱の機能が働いているかの1行（入るたびにサーバーへ送る＝2026-11-21 友人の箱から作る・並べるが消えた件）。</summary>
        internal static string Status()
        {
            _onAt = -10f;
            RefreshOn();
            var orig = new List<string>();
            foreach (string g in new[] { CfcGuid, QsGuid, ScGuid }) if (Replace.Has(g)) orig.Add(g);
            return "[Everheim/箱] 働くもの: 箱から使う=" + _craft + "・並べる=" + _stack + "・仲間へ送る=" + _groups
                + "・設定=" + (_bound ? "結べた" : "結べていない（" + _tries + " 回）")
                + "・スイッチ=" + (SwCraft == null ? "空" : SwCraft.Value.ToString()) + "/" + (SwStack == null ? "空" : SwStack.Value.ToString())
                + "・元の mod=" + (orig.Count == 0 ? "なし" : string.Join(",", orig));
        }

        internal static bool CraftOn { get { RefreshOn(); return _craft; } }
        internal static bool StackOn { get { RefreshOn(); return _stack; } }
        internal static bool GroupsOn { get { RefreshOn(); return _groups; } }

        internal static bool Held(KeyCode k) => k != KeyCode.None && Input.GetKey(k);

        /// <summary>文字を打っている・メニューが出ているなど、キーを拾ってはいけないとき。</summary>
        internal static bool TypingOrMenu()
        {
            return Console.IsVisible() || TextInput.IsVisible() || Menu.IsVisible() || StoreGui.IsVisible()
                || (Chat.instance != null && Chat.instance.HasFocus()) || Minimap.IsOpen() || UnifiedPopup.IsVisible();
        }

        // ---- 箱の一覧 ----
        internal static readonly List<Container> All = new List<Container>();

        private static readonly AccessTools.FieldRef<Container, ZNetView> CNview = AccessTools.FieldRefAccess<Container, ZNetView>("m_nview");
        private static readonly MethodInfo CCheckAccess = AccessTools.Method(typeof(Container), "CheckAccess");
        private static readonly MethodInfo CLoad = AccessTools.Method(typeof(Container), "Load");
        private static readonly MethodInfo InvChanged = AccessTools.Method(typeof(Inventory), "Changed", new[] { typeof(bool), typeof(bool) });
        private static readonly Dictionary<int, bool> _built = new Dictionary<int, bool>();

        internal static ZNetView Nv(Container c) => c == null ? null : CNview(c);

        private static readonly AccessTools.FieldRef<InventoryGui, Container> GuiOpen = AccessTools.FieldRefAccess<InventoryGui, Container>("m_currentContainer");
        private static readonly MethodInfo GuiSetupDrag = AccessTools.Method(typeof(InventoryGui), "SetupDragItem");

        /// <summary>今開いている箱（無ければ null）。</summary>
        internal static Container OpenBox => InventoryGui.instance != null ? GuiOpen(InventoryGui.instance) : null;

        /// <summary>ドラッグをやめる（送る・並べるの前に、持ち上げた品を戻す）。</summary>
        internal static void ClearDrag()
        {
            if (InventoryGui.instance != null) GuiSetupDrag.Invoke(InventoryGui.instance, new object[] { null, null, 0 });
        }

        internal static void Changed(Inventory inv)
        {
            if (inv != null) InvChanged.Invoke(inv, new object[] { false, false });
        }

        /// <summary>プレイヤーが建てた箱か（作業台の脇の箱・荷車・船。ダンジョンの宝箱や墓は入れない）。</summary>
        private static bool Built(Container c)
        {
            int id = c.GetInstanceID();
            if (_built.TryGetValue(id, out bool b)) return b;
            b = c.GetComponentInParent<Player>() == null && c.GetComponentInParent<Piece>() != null && !c.name.StartsWith("Player_tombstone", StringComparison.Ordinal);
            _built[id] = b;
            return b;
        }

        /// <summary>使ってよい箱か（持ち主かどうかは見ない）。</summary>
        internal static bool Eligible(Container c, long pid)
        {
            if (c == null) return false;
            ZNetView nv = Nv(c);
            if (nv == null || !nv.IsValid() || c.GetInventory() == null || !Built(c)) return false;
            try { if (!(bool)CCheckAccess.Invoke(c, new object[] { pid })) return false; } catch { return false; }
            if (c.m_checkGuardStone && !PrivateArea.CheckAccess(c.transform.position, 0f, false, false)) return false;
            return true;
        }

        /// <summary>だれかが開いている（自分が今開いている箱は除く）。</summary>
        internal static bool InUse(Container c)
        {
            ZNetView nv = Nv(c);
            if (nv == null || !nv.IsValid()) return true;
            if (c.m_wagon != null && c.m_wagon.InUse()) return true;
            if (nv.IsOwner())
            {
                Container open = Boxes.OpenBox;
                return c.IsInUse() && open != c;
            }
            return nv.GetZDO().GetInt(ZDOVars.s_inUse) == 1;
        }

        /// <summary>ZDO が先に進んでいれば箱の中身を読み直す（持ち主になった直後に古い中身で上書きしないため）。</summary>
        internal static void Fresh(Container c)
        {
            try { CLoad.Invoke(c, Array.Empty<object>()); } catch { }
        }

        internal static bool FeedEnabled(Container c)
        {
            ZNetView nv = Nv(c);
            return nv != null && nv.IsValid() && !nv.GetZDO().GetBool(BoxLease.NoFeedKey);
        }

        /// <summary>
        /// center から radius の中で、いま中身を変えてよい箱（自分が持ち主・だれも開いていない）。
        /// ask が true なら、持ち主でない箱に受け渡しを頼む（次の呼び出しから使える）。
        /// </summary>
        /// 🔴 claimOnly（自動補給）は、持ち主のいない箱を取るだけで、ほかの人の箱には頼まない（2026-11-26）。
        ///   自動補給が3秒ごとに近くの箱を全部頼むと、作業台にいる友人の箱が取られ、作業台の箱の数が出たり消えたりした。
        internal static List<Container> Usable(Vector3 center, float radius, bool ask, Func<Container, bool> filter = null, bool claimOnly = false)
        {
            var list = new List<Container>();
            Player p = Player.m_localPlayer;
            if (p == null) return list;
            long pid = p.GetPlayerID();
            float r2 = radius * radius;
            for (int i = All.Count - 1; i >= 0; i--)
            {
                Container c = All[i];
                if (c == null) { All.RemoveAt(i); continue; }
                if ((c.transform.position - center).sqrMagnitude > r2) continue;
                if (!Eligible(c, pid) || InUse(c)) continue;
                if (filter != null && !filter(c)) continue;
                ZNetView nv = Nv(c);
                if (!nv.IsOwner())
                {
                    if (ask && claimOnly) { if (!nv.HasOwner()) nv.ClaimOwnership(); }
                    else if (ask) BoxLease.Ask(c, pid);
                    continue;
                }
                Fresh(c);
                list.Add(c);
            }
            list.Sort((a, b) => (a.transform.position - center).sqrMagnitude.CompareTo((b.transform.position - center).sqrMagnitude));
            return list;
        }

        /// <summary>
        /// center から radius の中で、中身を数えてよい箱（だれも開いていない・持ち主かどうかを問わない・受け渡しを頼まない）。
        /// 🔴 2026-12-05: 作業台・建てる画面の数の表示はこれで数える。持ち主でない端末にも箱の中身は ZDO から1秒ごとに届く
        ///   （バニラの Container.Awake が CheckForChanges を1秒ごとに回して Load する）。表示のために持ち主を取らない。
        /// </summary>
        internal static List<Container> Readable(Vector3 center, float radius)
        {
            var list = new List<Container>();
            Player p = Player.m_localPlayer;
            if (p == null) return list;
            long pid = p.GetPlayerID();
            float r2 = radius * radius;
            for (int i = All.Count - 1; i >= 0; i--)
            {
                Container c = All[i];
                if (c == null) { All.RemoveAt(i); continue; }
                if ((c.transform.position - center).sqrMagnitude > r2) continue;
                ZNetView nv = Nv(c);
                bool elig = Eligible(c, pid);
                if (!BoxRules.Counts(elig, elig && InUse(c), elig && nv.IsOwner(), commit: false)) continue;
                list.Add(c);
            }
            list.Sort((a, b) => (a.transform.position - center).sqrMagnitude.CompareTo((b.transform.position - center).sqrMagnitude));
            return list;
        }

        /// <summary>範囲の中の、使ってよい箱の数（持ち主かどうかを問わない）。受け渡しの待ちに使う。</summary>
        internal static int EligibleCount(Vector3 center, float radius)
        {
            Player p = Player.m_localPlayer;
            if (p == null) return 0;
            long pid = p.GetPlayerID();
            float r2 = radius * radius;
            int n = 0;
            foreach (Container c in All)
                if (c != null && (c.transform.position - center).sqrMagnitude <= r2 && Eligible(c, pid) && !InUse(c)) n++;
            return n;
        }

        internal static HashSet<string> Split(string s)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(s)) return set;
            foreach (string t in s.Split(','))
            {
                string v = t.Trim();
                if (v.Length > 0) set.Add(v);
            }
            return set;
        }

        // ---- 仲間 ----
        private static string _gRaw, _pRaw, _sRaw;
        private static readonly Dictionary<string, string> _explicit = new Dictionary<string, string>();
        private static readonly List<string> _pre = new List<string>(), _post = new List<string>();

        /// <summary>品の短い名前（元の SmarterContainers と同じ: $item_ を除いて小文字・下線なし）。</summary>
        internal static string Key(ItemDrop.ItemData i)
        {
            return i.m_shared.m_name.ToLowerInvariant().Replace("$item_", "").Replace("_", "");
        }

        private static void ParseGroups()
        {
            Ensure();
            if (Groups.Value == _gRaw && Prefixes.Value == _pRaw && Postfixes.Value == _sRaw) return;
            _gRaw = Groups.Value; _pRaw = Prefixes.Value; _sRaw = Postfixes.Value;
            _explicit.Clear(); _pre.Clear(); _post.Clear();
            foreach (string part in (_gRaw ?? "").Split(';'))
            {
                int k = part.IndexOf(':');
                if (k <= 0) continue;
                string name = part.Substring(0, k).Trim();
                foreach (string it in part.Substring(k + 1).Split(','))
                {
                    string v = it.Trim().ToLowerInvariant().Replace("$item_", "").Replace("_", "").Replace(" ", "");
                    if (v.Length > 0 && !_explicit.ContainsKey(v)) _explicit[v] = name;
                }
            }
            foreach (string v in Split(_pRaw)) _pre.Add(v.ToLowerInvariant());
            foreach (string v in Split(_sRaw)) _post.Add(v.ToLowerInvariant());
        }

        /// <summary>
        /// 品の仲間。①仲間の一覧 ②装備の種類（武器・防具・矢・道具・身につける物・戦利品）③名前の頭と終わり ④種類（材料・食べ物・薬・その他）。
        /// 装備を②で先に取るのは、作者の「種類（鉱石・インゴット・木材・食べ物・武器・防具など）で分ける」に合わせるため（兜・鎧・外套を1つの防具にまとめる）。
        /// </summary>
        internal static string GroupOf(ItemDrop.ItemData i)
        {
            ParseGroups();
            string k = Key(i);
            if (_explicit.TryGetValue(k, out string g)) return g;
            switch (i.m_shared.m_itemType)
            {
                case ItemDrop.ItemData.ItemType.OneHandedWeapon:
                case ItemDrop.ItemData.ItemType.TwoHandedWeapon:
                case ItemDrop.ItemData.ItemType.TwoHandedWeaponLeft:
                case ItemDrop.ItemData.ItemType.Bow:
                case ItemDrop.ItemData.ItemType.Shield:
                case ItemDrop.ItemData.ItemType.Torch:
                    return "#weapon";
                case ItemDrop.ItemData.ItemType.Helmet:
                case ItemDrop.ItemData.ItemType.Chest:
                case ItemDrop.ItemData.ItemType.Legs:
                case ItemDrop.ItemData.ItemType.Shoulder:
                case ItemDrop.ItemData.ItemType.Hands:
                    return "#armor";
                case ItemDrop.ItemData.ItemType.Ammo:
                case ItemDrop.ItemData.ItemType.AmmoNonEquipable:
                    // 2026-11-21 作者「矢とボルトは別の仲間に分けて」（矢がボルトの箱へ送られていた）→ 弾の種類ごとに分ける
                    return string.IsNullOrEmpty(i.m_shared.m_ammoType) ? "#ammo" : "#ammo:" + i.m_shared.m_ammoType;
                case ItemDrop.ItemData.ItemType.Tool:
                    return "#tool";
                case ItemDrop.ItemData.ItemType.Utility:
                case ItemDrop.ItemData.ItemType.Trinket:
                    return "#utility";
                case ItemDrop.ItemData.ItemType.Trophy:
                    return "#trophy";
            }
            foreach (string p in _pre) if (k.StartsWith(p, StringComparison.Ordinal)) return "pre:" + p;
            foreach (string p in _post) if (k.EndsWith(p, StringComparison.Ordinal)) return "post:" + p;
            switch (i.m_shared.m_itemType)
            {
                case ItemDrop.ItemData.ItemType.Consumable:
                    return i.m_shared.m_food > 0f ? "#food" : "#potion";
                case ItemDrop.ItemData.ItemType.Fish:
                    return "#fish";
                case ItemDrop.ItemData.ItemType.Material:
                    return "#material";
                default:
                    return "#misc";
            }
        }

        /// <summary>箱の仲間＝中身でいちばん多い仲間（数は個数の合計）。空なら null。</summary>
        internal static string GroupOf(Inventory inv)
        {
            if (inv == null) return null;
            var sum = new Dictionary<string, int>();
            foreach (ItemDrop.ItemData i in inv.GetAllItems())
            {
                string g = GroupOf(i);
                sum.TryGetValue(g, out int n);
                sum[g] = n + Mathf.Max(1, i.m_stack);
            }
            string best = null;
            int bestN = 0;
            foreach (var kv in sum)
                if (kv.Value > bestN || (kv.Value == bestN && string.CompareOrdinal(kv.Key, best) < 0)) { best = kv.Key; bestN = kv.Value; }
            return best;
        }

        /// <summary>
        /// 仲間の既定値。flueno.SmartContainers.cfg があればその [ItemGroup] [PrefixedItemGroups] [PostfixedItemGroups] を引き継ぐ。
        /// 無ければ本番（2026-11-18）の値。BepInEx の既定値は「Everheim の設定にまだその鍵が無いとき」だけ使われる。
        /// </summary>
        private static string[] ReadSmartContainersDefaults()
        {
            string groups = "valuables:ruby,coins,amber,amberpearl;ore:copperore,flametalore,ironore,silverore,tinore,ironscrap,blackmetalscrap;"
                + "rock:stone,flint,obsidian;ingots:copper,bronze,flametal,iron,silver,tin,blackmetal,bronzenails,ironnails;"
                + "wood:wood,finewood,corewood,elderbark,roundlog;mushrooms:mushroom,mushroomblue,mushroomyellow,mushroomcommon;"
                + "berries:blueberries,raspberries,cloudberries,honey;vegetables:carrot,turnip;"
                + "cookedMeat:cookedloxmeat,necktailgrilled,meatcooked,fishcooked,serpentmeatcooked;"
                + "food:carrotsoup,sausages,queensjam,serpentstew,turnipstew,bloodpudding;"
                + "swamp:chain,guck,bloodbag,entrails,ooze,witheredbone;meat:deermeat,boarmeat,necktail;"
                + "seeds:beechseeds,dandelion,carrotseeds,pinecone,oakseeds,birchseeds,fircone,hardantler,ancientseed";
            string pre = "trophy,mead,arrow,armor,cape,helmet,atgeir,bow,battleaxe,knife,mace,shield,sledge,spear,sword,tankard,club,mushroom";
            string post = "cone,seeds,pelt,hide,berries";
            try
            {
                string path = Path.Combine(Paths.ConfigPath, "flueno.SmartContainers.cfg");
                if (!File.Exists(path)) return new[] { groups, pre, post };
                string sec = "";
                var gl = new List<string>();
                string p2 = null, s2 = null;
                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                    if (line.StartsWith("[", StringComparison.Ordinal)) { sec = line.Trim('[', ']'); continue; }
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                    if (sec == "ItemGroup" && v.Length > 0) gl.Add(k + ":" + v.Replace(";", ","));
                    else if (sec == "PrefixedItemGroups" && k == "prefixes") p2 = v;
                    else if (sec == "PostfixedItemGroups" && k == "posfixes") s2 = v;
                }
                if (gl.Count > 0) groups = string.Join(";", gl);
                if (p2 != null) pre = p2;
                if (s2 != null) post = s2;
                Plugin.Log.LogInfo("[Everheim/箱] SmarterContainers の仲間を引き継いだ（仲間 " + gl.Count + "）");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim/箱] SmarterContainers の設定を読めなかった: " + e.Message); }
            return new[] { groups, pre, post };
        }
    }

    /// <summary>
    /// 箱の判断（Unity に触らない・ロジックテストで表と突き合わせる＝tools/offline_check/PatchAll/Checks/BoxShareCheck.cs）。2026-12-05。
    /// 友人「他の人がインベントリ,チェスト,クラフト,建築画面を開いているともう一人の人が何も出来なくなる」
    /// 友人「インベントリからチェストへの一括収納で、チェストに入ってないものは対象外にしてほしい」
    /// </summary>
    internal static class BoxRules
    {
        /// <summary>
        /// その箱の中身を数に入れるか。表示（commit=false）は持ち主かどうかを問わない。
        /// 作る・置くの直前の判定と抜くとき（commit=true）は、自分が持ち主の箱だけ（数えた箱と抜く箱を同じにする）。
        /// </summary>
        internal static bool Counts(bool eligible, bool openedByOther, bool isOwner, bool commit)
            => eligible && !openedByOther && (!commit || isOwner);

        /// <summary>持ち主の端末で、受け渡しの頼みに応じるか。断るのは、自分が開いている・ほかの人が開いている・荷車が使われている・作る置くの最中（held）・鍵が合わない、のときだけ。</summary>
        internal static bool Grant(bool openedHere, bool inUseByOther, bool wagonInUse, bool held, bool access)
            => access && !openedHere && !inUseByOther && !wagonInUse && !held;

        /// <summary>受け渡しを頼むか。頼むのは、作る・置くなど本当に使うとき（intent）で、要る品が入っている、持ち主でない、だれも開いていない箱だけ。表示のためには頼まない。</summary>
        internal static bool ShouldAsk(bool intent, bool isOwner, bool openedByOther, bool hasNeeded)
            => intent && !isOwner && !openedByOther && hasNeeded;

        /// <summary>
        /// 送る（一括収納）で、その品をその箱へ入れてよいか。sameOnly（開いている1つの箱へ送るとき）は、箱に同じ品が既にある物だけ。
        /// そうでなければ（近くの箱へ送るとき）同じ品の箱か、仲間が同じ箱（groupOn のとき）。
        /// </summary>
        internal static bool StackInto(bool boxHasSame, bool sameGroup, bool groupOn, bool sameOnly)
            => boxHasSame || (!sameOnly && groupOn && sameGroup);
    }

    /// <summary>
    /// 箱の持ち主の受け渡し。バニラの RPC_RequestStack と同じ手順を、Everheim の名前の RPC で行う。
    ///   頼む側: 持ち主へ EvBox_Req(自分のプレイヤー ID)。
    ///   持ち主: 開いている人がいる・鍵が合わないなら断る。よければ最新の ZDO を頼んだ人へ送ってから持ち主を渡す。
    /// 🔴 受け取った箱は、使う前に Boxes.Fresh で ZDO から読み直す（古い中身で保存して増やさない）。
    /// </summary>
    internal static class BoxLease
    {
        internal const string Req = "EvBox_Req";
        internal const string Ok = "EvBox_Ok";
        internal const string NoFeedKey = "ev_nofeed";
        private static readonly Dictionary<int, float> _asked = new Dictionary<int, float>();
        private static readonly MethodInfo CCheckAccess = AccessTools.Method(typeof(Container), "CheckAccess");

        internal static void Register(Container c, ZNetView nv)
        {
            nv.Register<long>(Req, (sender, pid) => OnReq(c, nv, sender, pid));
            nv.Register<bool>(Ok, (sender, granted) => { if (granted) BoxCraft.OnGranted(c); });
        }

        internal static void Ask(Container c, long pid)
        {
            ZNetView nv = Boxes.Nv(c);
            if (nv == null || !nv.IsValid() || nv.IsOwner()) return;
            int id = c.GetInstanceID();
            if (_asked.TryGetValue(id, out float t) && Time.time - t < 3f) return;
            _asked[id] = Time.time;
            if (!nv.HasOwner()) { nv.ClaimOwnership(); return; }
            nv.InvokeRPC(Req, pid);
        }

        private static void OnReq(Container c, ZNetView nv, long sender, long pid)
        {
            try
            {
                if (c == null || nv == null || !nv.IsValid() || !nv.IsOwner()) return;
                // 🔴 2026-12-05: 前は「持ち主が作業台・持ち物の画面でこの箱を数えている間」（画面を開いている間ずっと）断っていた。
                //   それで1人が画面を開いている間、もう1人は近くの箱を1つも受け取れず、作る・建てる・送るが何もできなかった。
                //   今は、持ち主が作る・置くを押してから使い終わるまでの短い間（BoxCraft.Holding）だけ断る。
                bool inUseByOther = c.IsInUse() && sender != ZNet.GetUID();
                bool wagon = c.m_wagon != null && c.m_wagon.InUse() && sender != ZNet.GetUID();
                bool ok = BoxRules.Grant(Boxes.OpenBox == c, inUseByOther, wagon, BoxCraft.Holding(c), (bool)CCheckAccess.Invoke(c, new object[] { pid }));
                if (ok)
                {
                    ZDOMan.instance.ForceSendZDO(sender, nv.GetZDO().m_uid);
                    nv.GetZDO().SetOwner(sender);
                }
                nv.InvokeRPC(sender, Ok, ok);
            }
            catch (Exception e) { FirstN.Log("box.lease", 3, "[Everheim/箱] 受け渡しで落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Container), "Awake")]
    public static class Boxes_Container_Awake
    {
        private static void Postfix(Container __instance)
        {
            try
            {
                ZNetView nv = Boxes.Nv(__instance);
                if (nv == null || nv.GetZDO() == null) return;
                Boxes.All.Add(__instance);
                BoxLease.Register(__instance, nv);
            }
            catch (Exception e) { FirstN.Log("box.awake", 3, "[Everheim/箱] 箱の登録で落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(FejdStartup), "Awake")]
    public static class Boxes_FejdStartup_Awake
    {
        private static bool _logged;

        private static void Prefix()
        {
            try
            {
                Boxes.Ensure();
                if (_logged) return;
                _logged = true;
                Plugin.Log.LogInfo("[Everheim/箱] 働くもの: 箱から使う=" + Boxes.CraftOn + "・送る/並べる/補充/捨てる=" + Boxes.StackOn
                    + "・仲間へ送る=" + Boxes.GroupsOn + "・自動補給=" + Boxes.AutoFeed.Value + "・炉の出物をまとめる=" + Boxes.StackOutput.Value
                    + "（元の mod が入っているものは false＝元の mod に任せている）");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim/箱] 設定で落ちた: " + e.Message); }
        }
    }

    /// <summary>
    /// お気に入り（送らない・並べ替えない・捨てない）と、捨てる印。プレイヤーごとに BepInEx/config/evar.everheim.favorites_&lt;ID&gt;.txt。
    /// 初めて読むとき、元の Quick Stack の QuickStackStore_player_&lt;ID&gt;.dat があれば引き継ぐ（元のファイルは読むだけ）。
    /// </summary>
    internal static class FavStore
    {
        private static long _pid = long.MinValue;
        private static readonly HashSet<Vector2i> _slots = new HashSet<Vector2i>();
        private static readonly HashSet<string> _items = new HashSet<string>();
        private static readonly HashSet<string> _trash = new HashSet<string>();

        private static string PathFor(long pid) => Path.Combine(Paths.ConfigPath, "evar.everheim.favorites_" + pid.ToString(CultureInfo.InvariantCulture) + ".txt");

        private static void EnsureLoaded()
        {
            Player p = Player.m_localPlayer;
            long pid = p != null ? p.GetPlayerID() : 0;
            if (pid == _pid) return;
            _pid = pid;
            _slots.Clear(); _items.Clear(); _trash.Clear();
            try
            {
                string path = PathFor(pid);
                if (File.Exists(path))
                {
                    foreach (string raw in File.ReadAllLines(path))
                    {
                        string[] f = raw.Split('\t');
                        if (f.Length == 3 && f[0] == "slot" && int.TryParse(f[1], out int x) && int.TryParse(f[2], out int y)) _slots.Add(new Vector2i(x, y));
                        else if (f.Length == 2 && f[0] == "item") _items.Add(f[1]);
                        else if (f.Length == 2 && f[0] == "trash") _trash.Add(f[1]);
                    }
                    return;
                }
                ImportQuickStack(pid);
                if (_slots.Count + _items.Count + _trash.Count > 0) Save();
            }
            catch (Exception e) { FirstN.Log("fav.load", 3, "[Everheim/箱] お気に入りを読めなかった: " + e.Message); }
        }

        private static void ImportQuickStack(long pid)
        {
            string old = Path.Combine(Paths.ConfigPath, "QuickStackStore_player_" + pid.ToString(CultureInfo.InvariantCulture) + ".dat");
            if (!File.Exists(old) || new FileInfo(old).Length == 0) return;
            try
            {
#pragma warning disable SYSLIB0011
                var bf = new BinaryFormatter();
                using (FileStream s = File.OpenRead(old))
                {
                    if (bf.Deserialize(s) is List<Tuple<int, int>> slots) foreach (var t in slots) _slots.Add(new Vector2i(t.Item1, t.Item2));
                    if (s.Position < s.Length && bf.Deserialize(s) is List<string> items) foreach (string v in items) _items.Add(v);
                    if (s.Position < s.Length && bf.Deserialize(s) is List<string> trash) foreach (string v in trash) _trash.Add(v);
                }
#pragma warning restore SYSLIB0011
                Plugin.Log.LogInfo("[Everheim/箱] Quick Stack のお気に入りを引き継いだ（マス " + _slots.Count + "・品 " + _items.Count + "・捨てる印 " + _trash.Count + "）");
            }
            catch (Exception e) { Plugin.Log.LogWarning("[Everheim/箱] Quick Stack のお気に入りを読めなかった: " + e.Message); }
        }

        private static void Save()
        {
            try
            {
                var lines = new List<string>();
                foreach (Vector2i v in _slots) lines.Add("slot\t" + v.x + "\t" + v.y);
                foreach (string v in _items) lines.Add("item\t" + v);
                foreach (string v in _trash) lines.Add("trash\t" + v);
                File.WriteAllLines(PathFor(_pid), lines);
            }
            catch (Exception e) { FirstN.Log("fav.save", 3, "[Everheim/箱] お気に入りを保存できなかった: " + e.Message); }
        }

        internal static bool SlotFav(Vector2i v) { EnsureLoaded(); return _slots.Contains(v); }
        internal static bool ItemFav(ItemDrop.ItemData i) { EnsureLoaded(); return i != null && _items.Contains(i.m_shared.m_name); }
        internal static bool Trash(ItemDrop.ItemData i) { EnsureLoaded(); return i != null && _trash.Contains(i.m_shared.m_name); }
        internal static bool Protected(ItemDrop.ItemData i) => ItemFav(i) || SlotFav(i.m_gridPos);

        internal static void ToggleSlot(Vector2i v)
        {
            EnsureLoaded();
            if (!_slots.Remove(v)) _slots.Add(v);
            Save();
        }

        /// <summary>品のお気に入り。捨てる印の品は付けられない（元と同じ）。</summary>
        internal static bool ToggleItem(ItemDrop.ItemData i)
        {
            EnsureLoaded();
            string n = i.m_shared.m_name;
            if (_trash.Contains(n)) return false;
            if (!_items.Remove(n)) _items.Add(n);
            Save();
            return true;
        }

        /// <summary>捨てる印。お気に入りの品は付けられない（元と同じ）。</summary>
        internal static bool ToggleTrash(ItemDrop.ItemData i)
        {
            EnsureLoaded();
            string n = i.m_shared.m_name;
            if (_items.Contains(n)) return false;
            if (!_trash.Remove(n)) _trash.Add(n);
            Save();
            return true;
        }
    }
}
