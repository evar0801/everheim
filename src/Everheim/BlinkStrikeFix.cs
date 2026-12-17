using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 375_BlinkStrikeFix — KeenCombat の剣の技 Blink Strike（Everheim の名前は「瞬閃」・友人の呼び名「霹靂一閃」）と、KeenCombat の技のキーの直し（2026-12-05）。
    ///
    /// 作者の言葉（友人の要望・逐語）:
    ///   「シーカーダンジョン内で剣のCスキル(霹靂一閃)を使うとダンジョンの外に飛ばされる(ほかのダンジョンでもダメだった)」
    ///   「剣のCスキル（霹靂一閃）を動いている状態でも打てるようにしてほしい（現在は完全に止まってないと打てない）」
    ///   「海で剣のCスキル（霹靂一閃）を使うと水平にいかずに海底まで一瞬で潜ってしまう」
    ///   「たまに剣のCスキルが使えなくなる」
    ///
    /// 原因（KeenCombat 1.1.x・BepInEx 5.4.23・バニラを逆コンパイルして読んだ・段B）:
    ///   ① Blink Strike は瞬間移動。着地の高さを `ZoneSystem.GetGroundHeight(rawEndPos)` で決める（SwordSkill.BlinkRoutine）。
    ///      GetGroundHeight は y=6000 から下へ「terrain」の層だけに光線を当てる。ダンジョンの中は y&gt;3000 の空中
    ///      （Character.InInterior）なので、真下の地上の地面へ着地する＝ダンジョンの外へ出る。海では海底の地形へ着地する。
    ///   ② 技のキーは BepInEx の `KeyboardShortcut.IsDown()` で読む。その中の ModifierKeyTest は、マウスのボタン以外の
    ///      キーが1つでも押されていると偽を返す。W（移動）・Shift（走る）・Space を押している間は C が効かない
    ///      ＝「止まっていないと打てない」「たまに使えなくなる」。
    ///
    /// やること（KeenCombat 本体は書き換えない）:
    ///   ① BlinkRoutine の GetGroundHeight の呼び出しを <see cref="GroundHeight"/> に差し替える（Transpiler）。
    ///      ダンジョンの中: 壁の手前で止め、その場所の床（足元の上下 4m）へ。床が無ければ動かない。
    ///      海の上（着地点の地形が水面より下）: 高さを打った位置のまま（水平に進む）。陸ならこれまでどおり地形。
    ///      XZ を詰めたときは ApplyBlinkHit の前置きで体の位置を置き直す。
    ///   ② AttackInputPatch.Postfix の IsDown / IsPressed / IsUp を <see cref="Down"/> などに差し替える（Transpiler）。
    ///      主キーと、その組み合わせのキー（Ctrl など）だけを見る。Alt だけは今までどおり止める（Alt＋キーは ExtraSlots のクイックスロット・ActiveBar）。
    ///      KeenCombat の技は全部この入口を通るので、剣以外の技も歩きながら打てるようになる。
    /// 判断は <see cref="BlinkStrikeRules"/>（ゲームの外で呼べる純粋な関数）。試験は tools/offline_check/PatchAll/Checks/BlinkStrikeChecks.cs。
    /// ログの印: BLINKFIX_INSTALLED・BLINKFIX_INTERIOR・BLINKFIX_SEA・BLINKFIX_ABORT。
    /// </summary>
    public static class BlinkStrikeFixConfig
    {
        public const string Section = "375_BlinkStrikeFix";
        public static ConfigEntry<bool> Enabled;
        public static ConfigEntry<bool> KeyFix;

        internal static void BindIfNeeded()
        {
            if (Enabled != null || Plugin.Cfg == null) return;
            Enabled = Plugin.Cfg.Bind(Section, "Enabled", true,
                "KeenCombat の剣の技 Blink Strike（瞬閃）の着地を直す（ダンジョンの外へ出ない・海底へ潜らない）。各自の端末の設定。");
            KeyFix = Plugin.Cfg.Bind(Section, "KeyWhileMoving", true,
                "KeenCombat の技のキーを、歩く・走るキーを押したままでも効くようにする（Alt＋キーは今までどおり効かない）。各自の端末の設定。");
        }
    }

    /// <summary>判断だけ（Unity の物を触らない）。offline_check で表と負の対照を当てる。</summary>
    public static class BlinkStrikeRules
    {
        /// <summary>バニラの Character.InInterior(Vector3) と同じ線。</summary>
        public const float InteriorY = 3000f;

        public static bool InInterior(float y) => y > InteriorY;

        /// <summary>技のキーを受け付けるか。主キーの出来事（押した・押している）があり、組み合わせのキーが全部押されていて、Alt が組み合わせに無いのに押されていなければ。</summary>
        public static bool AcceptKey(bool mainEvent, bool allModifiersHeld, bool altHeld, bool altInShortcut)
            => mainEvent && allModifiersHeld && (!altHeld || altInShortcut);

        public enum Kind { Ground, Interior, InteriorAbort, Sea, KeepHeight }

        /// <summary>
        /// 着地の高さを決める。
        /// startY＝打った位置の高さ。ダンジョンの中なら floorOk/floorY（打った高さの上下で見つけた床）、外なら groundOk/groundY（地形）を使う。
        /// abort＝動かない（ダンジョンの中で床が見つからない。空中へ出て 3000m 下の地上へ落ちるのを防ぐ）。
        /// </summary>
        public static Kind LandingY(float startY, bool groundOk, float groundY, bool floorOk, float floorY, float waterLevel, out float y)
        {
            if (InInterior(startY))
            {
                if (floorOk) { y = floorY; return Kind.Interior; }
                y = startY; return Kind.InteriorAbort;
            }
            if (!groundOk) { y = startY; return Kind.KeepHeight; }
            if (groundY < waterLevel) { y = Mathf.Max(groundY, startY); return Kind.Sea; }
            y = groundY; return Kind.Ground;
        }

        /// <summary>ダンジョンの中で壁に当たったときに進む距離（壁の 0.5m 手前・最低 0）。KeenCombat の外の壁と同じ詰め方。</summary>
        public static float StopBeforeWall(float wanted, bool wallHit, float wallDistance)
            => wallHit ? Mathf.Clamp(wallDistance - 0.5f, 0f, wanted) : wanted;
    }

    internal static class BlinkStrikeFix
    {
        internal const string Tag = "[BlinkStrikeFix]";
        private const string HarmonyId = "evar.everheim.blinkstrikefix";
        [NoCarry] private static bool _done;

        // ① で決めた行き先（XZ を詰めたとき・動かないとき）。ApplyBlinkHit の前置きで使って消す。
        private static bool _override;
        private static Vector3 _overridePos;

        private static readonly AccessTools.FieldRef<Character, Rigidbody> Body = AccessTools.FieldRefAccess<Character, Rigidbody>("m_body");
        private static readonly AccessTools.FieldRef<Character, float> MaxAir = AccessTools.FieldRefAccess<Character, float>("m_maxAirAltitude");

        private static readonly string[] SolidLayers = { "Default", "static_solid", "terrain", "piece", "Default_small" };

        internal static void Install()
        {
            if (_done) return;
            _done = true;
            BlinkStrikeFixConfig.BindIfNeeded();
            var h = new Harmony(HarmonyId);
            int n = 0;
            Type sword = AccessTools.TypeByName("KeenCombat.Skills.SwordSkill");
            Type input = AccessTools.TypeByName("KeenCombat.Patches.AttackInputPatch");
            if (sword == null || input == null) { Plugin.Log.LogInfo($"{Tag} KeenCombat が入っていない（当てない）"); return; }

            MethodInfo routine = AccessTools.Method(sword, "BlinkRoutine");
            MethodInfo moveNext = routine != null ? AccessTools.EnumeratorMoveNext(routine) : null;
            if (moveNext != null) { h.Patch(moveNext, transpiler: new HarmonyMethod(typeof(BlinkStrikeFix), nameof(RoutineTranspiler))); n++; }
            else Plugin.Log.LogWarning($"{Tag} SwordSkill.BlinkRoutine が見つからない（版が変わった）。着地は直らない");

            MethodInfo hit = AccessTools.Method(sword, "ApplyBlinkHit");
            if (hit != null) { h.Patch(hit, prefix: new HarmonyMethod(typeof(BlinkStrikeFix), nameof(HitPrefix))); n++; }
            else Plugin.Log.LogWarning($"{Tag} SwordSkill.ApplyBlinkHit が見つからない（版が変わった）。壁の手前で止める直しは効かない");

            MethodInfo post = AccessTools.Method(input, "Postfix");
            if (post != null) { h.Patch(post, transpiler: new HarmonyMethod(typeof(BlinkStrikeFix), nameof(InputTranspiler))); n++; }
            else Plugin.Log.LogWarning($"{Tag} AttackInputPatch.Postfix が見つからない（版が変わった）。歩きながらは打てない");

            Plugin.Log.LogInfo($"BLINKFIX_INSTALLED {n}/3 {Tag} 着地 {_routineSwaps} か所・キー {_keySwaps} か所を差し替えた（3/3・1・3 が揃えば全部）");
        }

        // ------------------------------------------------------------ ① 着地

        private static int _routineSwaps, _keySwaps;

        private static IEnumerable<CodeInstruction> RoutineTranspiler(IEnumerable<CodeInstruction> code)
        {
            MethodInfo target = AccessTools.Method(typeof(ZoneSystem), nameof(ZoneSystem.GetGroundHeight), new[] { typeof(Vector3), typeof(float).MakeByRefType() });
            MethodInfo mine = AccessTools.Method(typeof(BlinkStrikeFix), nameof(GroundHeight));
            foreach (CodeInstruction ci in code)
            {
                if ((ci.opcode == OpCodes.Callvirt || ci.opcode == OpCodes.Call) && ci.operand is MethodInfo m && m == target)
                {
                    _routineSwaps++;
                    ci.opcode = OpCodes.Call; ci.operand = mine;   // ラベル・例外の囲みはそのまま残る
                    yield return ci;
                    continue;
                }
                yield return ci;
            }
        }

        /// <summary>KeenCombat の `ZoneSystem.instance.GetGroundHeight(rawEndPos, out h)` の代わり。いつも true（KeenCombat の予備の光線へ落とさない）。</summary>
        public static bool GroundHeight(ZoneSystem zs, Vector3 rawEnd, out float height)
        {
            _override = false;
            Player p = Player.m_localPlayer;
            if (p == null || BlinkStrikeFixConfig.Enabled == null || !BlinkStrikeFixConfig.Enabled.Value)
                return zs.GetGroundHeight(rawEnd, out height);
            try
            {
                Vector3 start = p.transform.position;
                float water = zs.m_waterLevel;
                Vector3 end = rawEnd;
                bool floorOk = false, groundOk = false;
                float floorY = 0f, groundY = 0f;
                int mask = LayerMask.GetMask(SolidLayers);
                if (BlinkStrikeRules.InInterior(start.y))
                {
                    Vector3 flat = new Vector3(rawEnd.x - start.x, 0f, rawEnd.z - start.z);
                    float wanted = flat.magnitude;
                    Vector3 dir = wanted > 0.001f ? flat / wanted : p.transform.forward;
                    bool wall = Physics.Raycast(start + Vector3.up, dir, out RaycastHit wh, wanted, mask);
                    float go = BlinkStrikeRules.StopBeforeWall(wanted, wall, wall ? wh.distance : 0f);
                    end = start + dir * go;
                    if (Physics.Raycast(new Vector3(end.x, start.y + 2f, end.z), Vector3.down, out RaycastHit fh, 6f, mask)) { floorOk = true; floorY = fh.point.y; }
                }
                else groundOk = zs.GetGroundHeight(rawEnd, out groundY);

                BlinkStrikeRules.Kind k = BlinkStrikeRules.LandingY(start.y, groundOk, groundY, floorOk, floorY, water, out height);
                switch (k)
                {
                    case BlinkStrikeRules.Kind.Interior:
                        _override = true; _overridePos = new Vector3(end.x, height, end.z);
                        FirstN.Log("blinkfix_in", 5, $"BLINKFIX_INTERIOR {Tag} ダンジョンの中: {Vector3.Distance(start, _overridePos):F1}m 先の床へ（地上へは出さない）");
                        break;
                    case BlinkStrikeRules.Kind.InteriorAbort:
                        _override = true; _overridePos = start;
                        FirstN.Log("blinkfix_abort", 5, $"BLINKFIX_ABORT {Tag} ダンジョンの中で行き先に床が無い。動かさない");
                        break;
                    case BlinkStrikeRules.Kind.Sea:
                        FirstN.Log("blinkfix_sea", 5, $"BLINKFIX_SEA {Tag} 海の上: 高さ {start.y:F1} のまま（海底 {groundY:F1} へ潜らない）");
                        break;
                }
                return true;
            }
            catch (Exception e)
            {
                FirstN.Log("blinkfix_err", 3, $"{Tag} 着地の判断で落ちた（KeenCombat のままにする）: {e.Message}");
                _override = false;
                return zs.GetGroundHeight(rawEnd, out height);
            }
        }

        /// <summary>KeenCombat が体を置いた直後・当たりの前。ダンジョンの中で XZ を詰めた／動かないときは、体を置き直し、当たりの終点も合わせる。</summary>
        private static void HitPrefix(Player player, ref Vector3 endPos)
        {
            if (!_override) return;
            _override = false;
            try
            {
                if (player == null || player != Player.m_localPlayer) return;
                Vector3 to = _overridePos;
                Rigidbody body = Body(player);
                if (body != null) { body.linearVelocity = Vector3.zero; body.position = to; }
                player.transform.position = to;
                MaxAir(player) = to.y;
                endPos = to;
            }
            catch (Exception e) { FirstN.Log("blinkfix_hit", 3, $"{Tag} 置き直しで落ちた: {e.Message}"); }
        }

        // ------------------------------------------------------------ ② キー

        private static IEnumerable<CodeInstruction> InputTranspiler(IEnumerable<CodeInstruction> code)
        {
            var map = new Dictionary<MethodInfo, MethodInfo>
            {
                { AccessTools.Method(typeof(KeyboardShortcut), nameof(KeyboardShortcut.IsDown)), AccessTools.Method(typeof(BlinkStrikeFix), nameof(Down)) },
                { AccessTools.Method(typeof(KeyboardShortcut), nameof(KeyboardShortcut.IsPressed)), AccessTools.Method(typeof(BlinkStrikeFix), nameof(Pressed)) },
                { AccessTools.Method(typeof(KeyboardShortcut), nameof(KeyboardShortcut.IsUp)), AccessTools.Method(typeof(BlinkStrikeFix), nameof(Up)) },
            };
            foreach (CodeInstruction ci in code)
            {
                if ((ci.opcode == OpCodes.Call || ci.opcode == OpCodes.Callvirt) && ci.operand is MethodInfo m && map.TryGetValue(m, out MethodInfo mine))
                {
                    _keySwaps++;
                    ci.opcode = OpCodes.Call; ci.operand = mine;
                    yield return ci;
                    continue;
                }
                yield return ci;
            }
        }

        private static bool Lenient => BlinkStrikeFixConfig.KeyFix != null && BlinkStrikeFixConfig.KeyFix.Value;

        // キーは TestInput で読む（台本の press/tap が届く。押していなければ UnityEngine.Input と同じ値＝KeenCombat の他の所と同じ口）。
        // 元の呼び出しは `ldloca s; call instance KeyboardShortcut::IsDown()`。積まれた番地を ref で受ける。
        public static bool Down(ref KeyboardShortcut s) => Lenient ? Check(s, TestInput.GetKeyDown(s.MainKey)) : s.IsDown();
        public static bool Pressed(ref KeyboardShortcut s) => Lenient ? Check(s, TestInput.GetKey(s.MainKey)) : s.IsPressed();
        /// <summary>離したは主キーだけを見る（組み合わせのキーを先に離しても、離したを取りこぼさない）。</summary>
        public static bool Up(ref KeyboardShortcut s) => Lenient ? (s.MainKey != KeyCode.None && TestInput.GetKeyUp(s.MainKey)) : s.IsUp();

        private static bool Check(KeyboardShortcut s, bool mainEvent)
        {
            if (s.MainKey == KeyCode.None) return false;
            KeyCode[] mods = s.Modifiers.ToArray();
            bool all = mods.All(TestInput.GetKey);
            bool alt = TestInput.GetKey(KeyCode.LeftAlt) || TestInput.GetKey(KeyCode.RightAlt) || TestInput.GetKey(KeyCode.AltGr);
            bool altIn = mods.Any(k => k == KeyCode.LeftAlt || k == KeyCode.RightAlt || k == KeyCode.AltGr);
            return BlinkStrikeRules.AcceptKey(mainEvent, all, alt, altIn);
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class BlinkStrikeFix_Player_OnSpawned
    {
        private static void Postfix()
        {
            try { BlinkStrikeFix.Install(); }
            catch (Exception e) { Plugin.Log.LogWarning($"{BlinkStrikeFix.Tag} 当てるときに落ちた: {e}"); }
        }
    }
}
