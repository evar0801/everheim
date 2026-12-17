using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// ゲームモード（節 `116_GameModes`）。Minecraft の /gamemode のように、遊ぶときと確かめるときを素早く切り替える。
    ///
    /// 作者の言葉（2026-11-14）:「出来る限りそういうのも実装してほしい。私自身による検証が最も精度が高いでしょ？
    ///   そういうのって、私の操作で出来るようにならない？遊ぶときと検証するときをminecraftみたいに素早く変えて検証できるようになりたい。
    ///   全部必要だね。minecraftは権限で管理していたけど、valheimでも同じようにできるようにならない？」
    ///
    /// 権限: バニラの adminlist.txt（サーバーの savedir の下・1行に `Steam_&lt;17桁&gt;`）に載っている人とホストだけ（ZNet.LocalPlayerIsAdminOrHost）。
    ///   Minecraft の op に当たる。名簿はバニラがサーバーから全員へ配り、書き換えると再起動なしで効く。
    ///   サーバーの `116_GameModes.Enabled`（既定 true）を false にすると管理者も使えない（合図 gmOn）。
    ///
    /// モード（切り替えは F10 で順に・Shift+F10 でサバイバルへ（F1〜F9 は装備セット）・チャットの /gm s|c|sp）:
    ///   サバイバル       ふだんの遊び
    ///   クリエイティブ   無敵・スタミナとエイトルが減らない・耐久が減らない・建築と製作の費用なし。ジャンプを素早く2回で飛ぶ／降りる
    ///   スペクテイター   無敵・敵に気づかれない（霊体）・飛ぶ・壁をすり抜ける・自分の体が誰にも見えない
    ///   クリエイティブとスペクテイターでは、大きい地図を Alt＋左クリックでその場所へ移動する。
    ///   飛んだままサバイバルへ戻したときは、着地するまで無敵を残す（落下で死なない）。地面の下にいたら地上へ出す。
    ///   モードはそのサーバーにいる間だけ続く（死んでも続く）。入り直すとサバイバルから始まる。
    ///
    /// チャット（/ を付ける）と F5 の窓で使える道具（管理者だけ）:
    ///   /ev give|skill|spawn|heal|find|pos ...   中身は 115_DevInbox と同じ（DevInbox.Run）
    ///   /ev tp &lt;x&gt; &lt;z&gt; | tp &lt;x&gt; &lt;y&gt; &lt;z&gt; | tp &lt;人の名前&gt;
    ///   /ev fly | god | ghost | nocost | cam     1つずつ入れる／切る（cam＝自由カメラ。F10 で抜ける）
    /// 🔴 外の mod（devcommands 系）に頼らない。バニラのチート用コマンドの英語の表示も出さない（フィールドを直接書く）。
    /// </summary>
    internal static class GameModesConfig
    {
        public const string Section = "116_GameModes";

        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<string> ModeKey;
        public static ConfigEntry<bool> DoubleJumpFly;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "サーバーがゲームモード（サバイバル／クリエイティブ／スペクテイター）と /ev の道具を許すか。サーバーの値が全員に配られる。\n" +
                "使えるのはサーバーの adminlist.txt に載っている人（1行に Steam_<17桁>）とホストだけ。");
            ModeKey = config.Bind(Section, "ModeKey", "F10",
                "モードを順に切り替えるキー（Unity の KeyCode の名前）。サバイバル→クリエイティブ→スペクテイター→サバイバル。Shift と一緒に押すとサバイバルへ戻る。各自の端末の設定。");
            DoubleJumpFly = config.Bind(Section, "DoubleJumpFly", true,
                "クリエイティブでジャンプを素早く2回押すと飛ぶ／降りる。各自の端末の設定。");
            ServerConfig.Register("gmOn", () => Enabled.Value ? "1" : "0");
        }

        /// <summary>この端末の人が管理者（またはホスト）で、サーバーが許しているか。合図を配らない古い Everheim のサーバーでは adminlist だけで決める。</summary>
        public static bool Allowed() =>
            ServerConfig.GetString("gmOn", "1") == "1"
            && AdminStatus.LocalIsAdmin();
    }

    internal enum GameMode { Survival = 0, Creative = 1, Spectator = 2 }

    internal static class GameModes
    {
        internal const string Tag = "[GameModes]";
        private const string NoPermission = "権限がない";

        internal static GameMode Mode = GameMode.Survival;
        private static object _session;          // ZNet.instance。変わったら（入り直したら）サバイバルへ戻す
        private static bool _creativeFly;
        private static bool _landGrace;          // 飛んだままサバイバルへ戻したとき、着地までは無敵を残す
        private static float _lastJump = -10f;
        private static float _nextCheck;
        private static string _keyRaw;
        private static KeyCode _key = KeyCode.None;

        private static readonly AccessTools.FieldRef<Player, bool> FDebugFly = AccessTools.FieldRefAccess<Player, bool>("m_debugFly");
        private static readonly AccessTools.FieldRef<Player, bool> FNoCost = AccessTools.FieldRefAccess<Player, bool>("m_noPlacementCost");
        private static readonly AccessTools.FieldRef<Character, CapsuleCollider> FCollider = AccessTools.FieldRefAccess<Character, CapsuleCollider>("m_collider");
        private static readonly AccessTools.FieldRef<Character, Rigidbody> FBody = AccessTools.FieldRefAccess<Character, Rigidbody>("m_body");
        private static readonly AccessTools.FieldRef<Character, GameObject> FVisual = AccessTools.FieldRefAccess<Character, GameObject>("m_visual");
        private static readonly AccessTools.FieldRef<Character, ZNetView> FNview = AccessTools.FieldRefAccess<Character, ZNetView>("m_nview");
        private static readonly MethodInfo UpdatePieces = AccessTools.Method(typeof(Player), "UpdateAvailablePiecesList");
        private static readonly MethodInfo ScreenToWorld = AccessTools.Method(typeof(Minimap), "ScreenToWorldPoint");

        internal static readonly int HGhost = "evGmGhost".GetStableHashCode();
        internal static readonly int HHide = "evGmHide".GetStableHashCode();

        private static readonly Dictionary<Player, List<Renderer>> _hidden = new Dictionary<Player, List<Renderer>>();

        internal static bool Active(Character c) => c != null && c == Player.m_localPlayer && Mode != GameMode.Survival;

        internal static string Label(GameMode m) =>
            m == GameMode.Creative ? "クリエイティブ" : m == GameMode.Spectator ? "スペクテイター" : "サバイバル";

        private static string OnOff(bool v) => v ? "入" : "切";

        private static ZDO Zdo(Character c)
        {
            ZNetView nv = c != null ? FNview(c) : null;
            return nv != null && nv.IsValid() ? nv.GetZDO() : null;
        }

        // ---------------------------------------------------------------- モード

        internal static string Set(Player p, GameMode m)
        {
            if (m != GameMode.Survival && !GameModesConfig.Allowed()) return NoPermission;
            GameMode before = Mode;
            if (m == GameMode.Creative && before != GameMode.Creative) _creativeFly = before == GameMode.Spectator;   // 観戦から来たら空中のまま
            Mode = m;
            Apply(p);
            p.Message(MessageHud.MessageType.TopLeft, Label(m));
            if (before != m) Plugin.Log.LogInfo($"{Tag} {Label(before)} → {Label(m)}");
            return Label(m);
        }

        private static void Apply(Player p)
        {
            bool on = Mode != GameMode.Survival;
            bool spec = Mode == GameMode.Spectator;
            if (!on && p.IsDebugFlying() && !p.IsOnGround()) _landGrace = true;
            if (on) _landGrace = false;
            p.SetGodMode(on || _landGrace);
            p.SetGhostMode(spec);
            SetFly(p, spec || (Mode == GameMode.Creative && _creativeFly));
            SetNoCost(p, Mode == GameMode.Creative);
            SetNoclip(p, spec);
            ZDO z = Zdo(p);
            if (z != null) { z.Set(HGhost, spec); z.Set(HHide, spec); }
            if (!spec && GameCamera.InFreeFly()) GameCamera.instance.ToggleFreeFly();
        }

        internal static void SetFly(Player p, bool v)
        {
            if (FDebugFly(p) == v) return;
            FDebugFly(p) = v;                       // ToggleDebugFly は英語の表示を出すので、同じことを直接書く
            Zdo(p)?.Set(ZDOVars.s_debugFly, v);
        }

        internal static void SetNoCost(Player p, bool v)
        {
            if (FNoCost(p) == v) return;
            FNoCost(p) = v;                         // ToggleNoPlacementCost も英語の表示を出す
            UpdatePieces?.Invoke(p, null);
        }

        private static void SetNoclip(Player p, bool v)
        {
            CapsuleCollider c = FCollider(p);
            if (c == null || c.enabled == !v) return;
            c.enabled = !v;
            if (!v) LiftOutOfGround(p);
        }

        private static void LiftOutOfGround(Player p)
        {
            if (ZoneSystem.instance == null) return;
            Vector3 pos = p.transform.position;
            float ground = ZoneSystem.instance.GetGroundHeight(pos);
            if (pos.y >= ground - 0.3f) return;
            pos.y = ground + 0.5f;
            p.transform.position = pos;
            Rigidbody b = FBody(p);
            if (b != null) { b.position = pos; b.velocity = Vector3.zero; }
        }

        internal static void OnSpawned(Player p)
        {
            if (p != Player.m_localPlayer) return;
            if (!ReferenceEquals(_session, ZNet.instance))
            {
                _session = ZNet.instance;
                Mode = GameMode.Survival;
                _creativeFly = false;
                _landGrace = false;
                return;
            }
            if (Mode != GameMode.Survival) Apply(p);   // 死んで生き返った体にも同じモードを当てる
        }

        // ---------------------------------------------------------------- 毎フレーム

        private static bool Typing() =>
            Console.IsVisible() || TextInput.IsVisible() || Menu.IsVisible() || (Chat.instance != null && Chat.instance.HasFocus());

        private static KeyCode Key()
        {
            string s = GameModesConfig.ModeKey.Value ?? "";
            if (s == _keyRaw) return _key;
            _keyRaw = s;
            _key = Enum.TryParse(s.Trim(), true, out KeyCode k) ? k : KeyCode.None;
            if (_key == KeyCode.None && s.Trim().Length > 0) Plugin.Log.LogWarning($"{Tag} ModeKey「{s}」は KeyCode の名前ではない");
            return _key;
        }

        internal static void Tick(Player p)
        {
            if (p != Player.m_localPlayer) return;
            float now = Time.unscaledTime;
            if (now >= _nextCheck)
            {
                _nextCheck = now + 0.5f;
                UpdateHidden();
                if (Mode != GameMode.Survival && !GameModesConfig.Allowed()) Set(p, GameMode.Survival);   // 名簿から外された
                if (_landGrace && (p.IsOnGround() || p.InWater()))
                {
                    _landGrace = false;
                    if (Mode == GameMode.Survival) p.SetGodMode(false);
                }
            }
            if (Typing()) return;

            KeyCode k = Key();
            if (k != KeyCode.None && Input.GetKeyDown(k))
            {
                if (GameCamera.InFreeFly()) { GameCamera.instance.ToggleFreeFly(); return; }
                bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
                GameMode next = shift ? GameMode.Survival : (GameMode)(((int)Mode + 1) % 3);
                if (Set(p, next) == NoPermission) p.Message(MessageHud.MessageType.TopLeft, NoPermission);
            }

            if (Mode == GameMode.Creative && GameModesConfig.DoubleJumpFly.Value && !GameCamera.InFreeFly() && ZInput.GetButtonDown("Jump"))
            {
                if (now - _lastJump < 0.35f)
                {
                    _creativeFly = !p.IsDebugFlying();
                    SetFly(p, _creativeFly);
                    _lastJump = -10f;
                }
                else _lastJump = now;
            }

            if (Mode != GameMode.Survival) MapTeleport(p);
        }

        private static void MapTeleport(Player p)
        {
            Minimap mm = Minimap.instance;
            if (mm == null || !Minimap.IsOpen() || mm.m_mode != Minimap.MapMode.Large || ScreenToWorld == null) return;
            if (!Input.GetMouseButtonDown(0) || !(Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt))) return;
            Vector3 w = (Vector3)ScreenToWorld.Invoke(mm, new object[] { Input.mousePosition });
            mm.SetMapMode(Minimap.MapMode.Small);
            Plugin.Log.LogInfo($"{Tag} 地図から移動 {Teleport(p, w.x, w.z, null)}");
        }

        /// <summary>スペクテイターの人の体を、その人の端末も含めて全員の画面から消す（ZDO の印を見て描画だけ止める）。</summary>
        private static void UpdateHidden()
        {
            foreach (Player q in Player.GetAllPlayers())
            {
                if (q == null) continue;
                ZDO z = Zdo(q);
                bool hide = z != null && z.GetBool(HHide);
                _hidden.TryGetValue(q, out List<Renderer> list);
                if (hide)
                {
                    GameObject vis = FVisual(q);
                    if (vis == null) continue;
                    if (list == null) _hidden[q] = list = new List<Renderer>();
                    foreach (Renderer r in vis.GetComponentsInChildren<Renderer>())   // 着替えで増えた物も拾う
                        if (r.enabled) { r.enabled = false; list.Add(r); }
                }
                else if (list != null)
                {
                    foreach (Renderer r in list) if (r != null) r.enabled = true;
                    _hidden.Remove(q);
                }
            }
            foreach (Player gone in _hidden.Keys.Where(x => x == null).ToList()) _hidden.Remove(gone);
        }

        internal static bool RemoteGhost(Player q)
        {
            ZDO z = Zdo(q);
            return z != null && z.GetBool(HGhost);
        }

        // ---------------------------------------------------------------- コマンド

        internal static void InstallCommands()
        {
            new Terminal.ConsoleCommand("gm", "[s|c|sp] サバイバル／クリエイティブ／スペクテイター", GmCommand);
            new Terminal.ConsoleCommand("ev", "[give|skill|spawn|heal|find|pos|tp|fly|god|ghost|nocost|cam|boss|locate|summon|killboss|onehit]", EvCommand);
        }

        private static GameMode? Parse(string s)
        {
            switch (s.ToLowerInvariant())
            {
                case "0": case "s": case "survival": case "サバイバル": return GameMode.Survival;
                case "1": case "c": case "creative": case "クリエイティブ": return GameMode.Creative;
                case "3": case "2": case "sp": case "spectator": case "スペクテイター": return GameMode.Spectator;
                default: return null;
            }
        }

        private static void GmCommand(Terminal.ConsoleEventArgs args)
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            if (args.Length < 2) { args.Context.AddString(Label(Mode)); return; }
            GameMode? m = Parse(args[1]);
            args.Context.AddString(m == null ? "s / c / sp" : Set(p, m.Value));
        }

        private static void EvCommand(Terminal.ConsoleEventArgs args)
        {
            Player p = Player.m_localPlayer;
            if (p == null) return;
            if (!GameModesConfig.Allowed()) { args.Context.AddString(NoPermission); return; }
            string[] a = args.Args.Skip(1).Where(x => x.Length > 0).ToArray();
            if (a.Length == 0) { args.Context.AddString("give skill spawn heal find pos tp fly god ghost nocost cam boss locate summon killboss onehit"); return; }
            string r;
            try { r = Ev(p, a); }
            catch (Exception e) { r = "失敗: " + e.GetType().Name + ": " + e.Message; }
            args.Context.AddString(r);
            Plugin.Log.LogInfo($"{Tag} ev {string.Join(" ", a)} → {r}");
        }

        private static string Ev(Player p, string[] a)
        {
            switch (a[0].ToLowerInvariant())
            {
                case "tp": return Tp(p, a);
                case "fly":
                {
                    bool f = !p.IsDebugFlying();
                    if (Mode == GameMode.Creative) _creativeFly = f;
                    SetFly(p, f);
                    return "飛行 " + OnOff(f);
                }
                case "god":
                    p.SetGodMode(!p.InGodMode());
                    return "無敵 " + OnOff(p.InGodMode());
                case "ghost":
                {
                    bool g = !p.InGhostMode();
                    p.SetGhostMode(g);
                    Zdo(p)?.Set(HGhost, g);
                    return "霊体 " + OnOff(g);
                }
                case "nocost":
                    SetNoCost(p, !FNoCost(p));
                    return "費用なし " + OnOff(FNoCost(p));
                case "cam":
                    GameCamera.instance.ToggleFreeFly();
                    return "自由カメラ " + OnOff(GameCamera.InFreeFly());
                default:
                    return EvBossCommands.Run(p, a) ?? LocationMove.RunEv(p, a) ?? DevInbox.Run(p, string.Join(" ", a));
            }
        }

        private static float F(string s, out bool ok)
        {
            ok = float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v);
            return v;
        }

        private static string Tp(Player p, string[] a)
        {
            if (a.Length >= 3)
            {
                float x = F(a[1], out bool ok1);
                if (a.Length >= 4)
                {
                    float y = F(a[2], out bool okY), z = F(a[3], out bool okZ);
                    if (ok1 && okY && okZ) return Teleport(p, x, z, y);
                }
                float z2 = F(a[2], out bool ok2);
                if (ok1 && ok2) return Teleport(p, x, z2, null);
            }
            string near1 = EvBossCommands.Tp(p, a, (x, z) => Teleport(p, x, z, null));   // tp <番号>（boss・locate の結果）・tp spawn・tp bed
            if (near1 != null) return near1;
            if (a.Length < 2) return "書き方: tp <x> <z> / tp <x> <y> <z> / tp <名前> / tp <番号> / tp spawn / tp bed";
            string name = string.Join(" ", a.Skip(1));
            Player near = Player.GetAllPlayers().FirstOrDefault(q => q != p && q.GetPlayerName().StartsWith(name, StringComparison.OrdinalIgnoreCase));
            if (near != null)
            {
                Vector3 v = near.transform.position - near.transform.forward * 2f;
                return Teleport(p, v.x, v.z, near.transform.position.y) + "（" + near.GetPlayerName() + "）";
            }
            var info = ZNet.instance.GetPlayerList().FirstOrDefault(i => i.m_name != null && i.m_name.StartsWith(name, StringComparison.OrdinalIgnoreCase));
            if (info.m_name == null) return "その人がいない";
            if (!info.m_publicPosition) return info.m_name + " は地図に位置を出していない";
            return Teleport(p, info.m_position.x, info.m_position.z, null) + "（" + info.m_name + "）";
        }

        /// <summary>y を渡さないときは、バニラの遠くへの移動（着いた先の地面の高さに直す）に任せる。</summary>
        private static string Teleport(Player p, float x, float z, float? y)
        {
            bool far = y == null;
            Vector3 pos = new Vector3(x, y ?? Mathf.Clamp(p.transform.position.y, 30f, 400f), z);
            p.TeleportTo(pos, p.transform.rotation, far);
            return $"({x:0},{pos.y:0},{z:0}) へ移動";
        }
    }

    // ---------------------------------------------------------------- 当て先

    [HarmonyPatch(typeof(Player), "Update")]
    public static class GameModes_Player_Update
    {
        private static void Postfix(Player __instance)
        {
            try { GameModes.Tick(__instance); }
            catch (Exception e) { FirstN.Log("gm_tick", 3, $"{GameModes.Tag} 落ちた: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class GameModes_Player_OnSpawned
    {
        private static void Postfix(Player __instance)
        {
            try { GameModes.OnSpawned(__instance); }
            catch (Exception e) { FirstN.Log("gm_spawn", 3, $"{GameModes.Tag} 生き返りで落ちた: {e.Message}"); }
        }
    }

    /// <summary>クリエイティブ・スペクテイターではスタミナとエイトルが減らない（バニラの無敵は体力だけ）。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.UseStamina))]
    public static class GameModes_Player_UseStamina
    {
        private static bool Prefix(Player __instance) => !GameModes.Active(__instance);
    }

    [HarmonyPatch(typeof(Player), nameof(Player.UseEitr))]
    public static class GameModes_Player_UseEitr
    {
        private static bool Prefix(Player __instance) => !GameModes.Active(__instance);
    }

    [HarmonyPatch(typeof(Humanoid), "DrainEquipedItemDurability")]
    public static class GameModes_Humanoid_DrainDurability
    {
        private static bool Prefix(Humanoid __instance) => !GameModes.Active(__instance);
    }

    /// <summary>霊体の印を、ほかの人の端末の敵の AI からも見えるようにする（バニラの m_ghostMode は本人の端末にしか無い）。</summary>
    [HarmonyPatch(typeof(Player), nameof(Player.InGhostMode))]
    public static class GameModes_Player_InGhostMode
    {
        private static void Postfix(Player __instance, ref bool __result)
        {
            if (!__result && __instance != Player.m_localPlayer) __result = GameModes.RemoteGhost(__instance);
        }
    }

    [HarmonyPatch(typeof(Terminal), "InitTerminal")]
    public static class Terminal_InitTerminal_GameModes
    {
        private static void Postfix()
        {
            try { GameModes.InstallCommands(); }
            catch (Exception e) { Plugin.Log.LogWarning($"{GameModes.Tag} コマンドの追加で落ちた: {e.Message}"); }
        }
    }
}
