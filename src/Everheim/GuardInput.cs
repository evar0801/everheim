using System;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// 123_GuardInput — 押していないのにガードし続けるのを防ぎ、起きたら何が押しているかを残す（2026-11-18）。
    ///
    /// 作者の言葉:「常にガードしてしまうバグがある。どういう状態でなるのかわからない。たまになる。武器で変化はなかった。比較はアーリーアックスと粗雑な弓と素手」
    ///
    /// 調べたこと: バニラの PlayerController は「Block（キーボードとマウス）か JoyBlock（ゲームパッド）」が押されていればガードする。
    ///   Everheim・ZenCombat・MM94・KeenCombat・DualMastery・SecondaryAttacks・Shawesome は、どれもガードを入れっぱなしにしない（逆コンパイルで確認）。
    ///   武器を問わず「たまに」起きるので、つながったゲームパッドのトリガーの誤った読み（ドリフト）か、押したまま画面を離れて離した合図を取りこぼした、を疑う。
    /// 直し（自分の端末だけ）:
    ///   ①キーボードとマウスで遊んでいる間（ZInput.IsGamepadActive が false）は、JoyBlock だけで構えない。
    ///   ②ガードが5秒続いたら、Block・JoyBlock・右ボタンの生の状態・ゲームパッドの使用中か・画面の前面かを1行残す（原因を次に特定するため）。
    ///   ③ゲームの画面が前面でない間はガードしない（離した合図を取りこぼしても、戻ったときに続かない）。
    ///   ④（2026-11-18 追記）作者「Eキー使用した後のガードで不具合が起こっている感じがある」「見た目だけの可能性がある。なぜなら弓が弾けるし、パリィもできる」。
    ///     バニラの Humanoid.UpdateBlock は、構えの出入りの瞬間にだけ ZSyncAnimation.SetBool("blocking") を呼び、SetBool は Animator の今の値と同じなら何もしない。
    ///     外す瞬間に Animator の値が読めない（差し替えの途中など）と外す合図が捨てられ、中身は外れているのに見た目と周りへの同期（ZDO）だけが構えたまま残る。
    ///     → 構えていないのに Animator か ZDO の「blocking」が立っていたら、その場で下ろす（自分の端末の自分だけ）。
    /// </summary>
    internal static class GuardInputConfig
    {
        public const string Section = "123_GuardInput";
        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile c)
        {
            Enabled = c.Bind(Section, "Enabled", true,
                "キーボードとマウスで遊んでいる間はゲームパッドのガードだけで構えない・画面が前面でない間は構えない・5秒続いたガードの出どころをログに残す。各自の端末の設定。");
        }
    }

    [HarmonyPatch(typeof(Humanoid), "UpdateBlock")]
    internal static class GuardVisualPatch
    {
        private static readonly int Hash = ZSyncAnimation.GetHash("blocking");
        private static readonly AccessTools.FieldRef<Character, Animator> Anim = AccessTools.FieldRefAccess<Character, Animator>("m_animator");
        private static readonly AccessTools.FieldRef<Character, ZSyncAnimation> ZAnim = AccessTools.FieldRefAccess<Character, ZSyncAnimation>("m_zanim");
        private static readonly AccessTools.FieldRef<Character, ZNetView> NView = AccessTools.FieldRefAccess<Character, ZNetView>("m_nview");
        private static int _fixed;

        private static void Postfix(Humanoid __instance)
        {
            try
            {
                if (__instance != Player.m_localPlayer || GuardInputConfig.Enabled == null || !GuardInputConfig.Enabled.Value) return;
                if (__instance.IsBlocking()) return;
                Animator a = Anim(__instance);
                ZNetView nv = NView(__instance);
                ZDO z = nv != null && nv.IsValid() ? nv.GetZDO() : null;
                bool animOn = a != null && a.isActiveAndEnabled && a.GetBool(Hash);
                bool zdoBlock = z != null && z.GetBool(ZDOVars.s_isBlockingHash);
                bool zdoAnim = z != null && z.GetInt(438569 + Hash) == 1;
                if (!animOn && !zdoBlock && !zdoAnim) return;
                if (animOn) { ZSyncAnimation za = ZAnim(__instance); if (za != null) za.SetBool(Hash, false); else a.SetBool(Hash, false); }
                if (z != null && nv.IsOwner())
                {
                    if (zdoBlock) z.Set(ZDOVars.s_isBlockingHash, false);
                    if (zdoAnim) z.Set(438569 + Hash, 0);
                }
                _fixed++;
                if (_fixed <= 3 || _fixed % 50 == 0)
                    Plugin.Log.LogInfo($"[Everheim/ガード] 構えていないのに見た目が構えたままだったので下ろした（{_fixed} 回目・見た目={animOn} 周りの表示={zdoBlock}/{zdoAnim}）");
            }
            catch (Exception e) { FirstN.Log("guard_visual", 3, "[Everheim/ガード] 見た目の直しで落ちた: " + e.Message); }
        }
    }

    [HarmonyPatch(typeof(Player), nameof(Player.SetControls))]
    internal static class GuardInputPatch
    {
        private static float _since = -1f;
        private static bool _logged;
        private static float _nextDrop;

        [HarmonyPriority(Priority.First)]
        private static void Prefix(Player __instance, ref bool block, ref bool blockHold)
        {
            try
            {
                if (__instance != Player.m_localPlayer || GuardInputConfig.Enabled == null || !GuardInputConfig.Enabled.Value) return;
                if (!blockHold) { _since = -1f; _logged = false; return; }
                bool kb = ZInput.GetButton("Block"), joy = ZInput.GetButton("JoyBlock"), pad = ZInput.IsGamepadActive();
                if ((!kb && joy && !pad) || !Application.isFocused)
                {
                    if (Time.unscaledTime >= _nextDrop)
                    {
                        _nextDrop = Time.unscaledTime + 60f;
                        Plugin.Log.LogInfo($"[Everheim/ガード] 押していないガードを外した（{(!Application.isFocused ? "画面が前面でない" : "ゲームパッドのガードだけが押されている")}）");
                    }
                    block = false;
                    blockHold = false;
                    _since = -1f;
                    return;
                }
                if (_since < 0f) _since = Time.unscaledTime;
                if (!_logged && Time.unscaledTime - _since >= 5f)
                {
                    _logged = true;
                    Plugin.Log.LogInfo($"[Everheim/ガード] 5秒続いている: Block={kb} JoyBlock={joy} 右ボタン(生)={Input.GetMouseButton(1)} ゲームパッド使用中={pad} 前面={Application.isFocused}");
                }
            }
            catch (Exception e) { FirstN.Log("guard_input", 3, "[Everheim/ガード] 判定で落ちた: " + e.Message); }
        }
    }
}
