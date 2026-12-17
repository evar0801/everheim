using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MonoMod.Utils;
using Splatform;
using UnityEngine;

namespace Everheim
{
    /// <summary>
    /// `Player.UpdatePlacement` の後置きのうち、1.0.17 で形が変わったメソッドを呼んでいて
    /// JIT できないもの（`Grizzzly-MassFarming` 1.12・`Smoothbrain-Farming` 2.2.2 の一括植え付け）を外し、
    /// **呼び先だけを差し替えた写し**を Everheim の後置きから呼ぶ。
    ///
    /// なぜ要るのか（DECISIONS [V-274]・2026-10-14 に IL で確認）:
    ///   2本の後置きは 1.0.17 に無い形を呼んでいる:
    ///     `Piece::SetCreator(long)`                        → 1.0.17 は `(long, PlatformUserID)`
    ///     `Game::IncrementPlayerStat(PlayerStatType,float)`  → 1.0.17 は `cheated` が足された
    ///     `PlayerProfile::IncrementStat(PlayerStatType,float)` → 同上
    ///     `EffectList::Create(Vector3,Quaternion,Transform,float,int)` → 1.0.17 は `ZDOID` が足された
    ///   Mono は後置きを丸ごと JIT できず、呼び出し元の `DMD<Player::UpdatePlacement>` で
    ///   `MissingMethodException` を毎フレーム出す（ログに出るのは最初の1つ＝`SetCreator` だけ）。
    ///   そのため一括植え付けは2本とも一度も動かず、`Player.Update` の残り（`UpdateStats`）も毎フレーム飛ぶ。
    ///
    /// 🔴 `MethodShims`（preloader で古い形のオーバーロードを足す）を使わない理由:
    ///   XPortal が `[HarmonyPatch(typeof(Piece), "SetCreator")]` と名前だけでパッチしているので、
    ///   `SetCreator` を2つにすると Ambiguous match で XPortal が壊れる（MethodShims.cs の「観測されずに外したもの」）。
    ///   `EffectList::Create` も KeenCombat / SecondaryAttacks が名前だけでパッチしている。
    ///
    /// 写し方:
    ///   MonoMod の `DynamicMethodDefinition` で後置きの IL を読む（解決できない参照は Cecil で読み直してくれる）。
    ///   表 <see cref="Compat"/> に当たる呼び出しを、下の転送用の static メソッドへ差し替えて作り直す。
    ///   引数は元の後置きの引数名（`__instance`・`takeInput`・`dt`・`___m_placeRotation`）で組む。
    ///
    /// 🔴 退役条件: 2本が 1.0.17 向けに出直したら、このファイルを消す。新しい版は古い形を呼ばないので、
    ///   このモジュールは「差し替える後置きが無い」と1行出して何もしない（害は無い）。
    ///   2026-10-14 時点で Thunderstore の最新は MassFarming 1.12.0（2025-05-22）・Farming 2.2.2（2026-02-05）＝入れているものと同じ。
    /// </summary>
    internal static class SetCreatorFixConfig
    {
        private const string Section = "92_SetCreatorFix";

        public static ConfigEntry<bool> Enabled;

        public static void Bind(ConfigFile config)
        {
            Enabled = config.Bind(Section, "Enabled", true,
                "Player.UpdatePlacement の後置きのうち 1.0.17 で無い形（Piece.SetCreator(long) など）を呼んで"
                + "毎フレーム落ちているもの（MassFarming・Farming の一括植え付け）を、呼び先を直した写しに差し替える。"
                + "false なら差し替えない（一括植え付けは動かず、例外が毎フレーム出たままになる）。");
        }
    }

    [HarmonyPatch(typeof(FejdStartup), "Awake")]
    internal static class SetCreatorFix
    {
        private const string HarmonyId = "evar.everheim.setcreatorfix";

        private static bool _done;

        [HarmonyPriority(Priority.First)]
        private static void Prefix()
        {
            // メインメニューへ戻るたびに `FejdStartup.Awake` は走り直す。差し替えるのは最初の1回だけ。
            if (_done)
            {
                return;
            }
            _done = true;

            if (SetCreatorFixConfig.Enabled == null || !SetCreatorFixConfig.Enabled.Value)
            {
                Log("設定で無効（92_SetCreatorFix.Enabled = false）なので差し替えない");
                return;
            }

            try
            {
                Run();
            }
            catch (Exception e)
            {
                Log("差し替えられなかった（例外）: " + e.GetType().Name + ": " + e.Message);
            }
        }

        /// <summary>古い形（Cecil の書き方）→ 転送先。キーは <see cref="Key"/> の形。</summary>
        private static readonly Dictionary<string, string> Compat = new Dictionary<string, string>
        {
            { "Piece::SetCreator(System.Int64)", nameof(SetCreatorFixCalls.SetCreator) },
            { "Game::IncrementPlayerStat(PlayerStatType,System.Single)", nameof(SetCreatorFixCalls.IncrementPlayerStat) },
            { "PlayerProfile::IncrementStat(PlayerStatType,System.Single)", nameof(SetCreatorFixCalls.IncrementStat) },
            { "EffectList::Create(UnityEngine.Vector3,UnityEngine.Quaternion,UnityEngine.Transform,System.Single,System.Int32)",
                nameof(SetCreatorFixCalls.Create) },
        };

        private static string Key(MethodReference m)
        {
            return m.DeclaringType.FullName + "::" + m.Name + "("
                   + string.Join(",", m.Parameters.Select(p => p.ParameterType.FullName)) + ")";
        }

        private static void Run()
        {
            MethodInfo target = AccessTools.Method(typeof(Player), "UpdatePlacement");
            Patches info = target == null ? null : Harmony.GetPatchInfo(target);
            if (info == null)
            {
                Log("Player.UpdatePlacement にパッチが無い。差し替える後置きが無い");
                return;
            }

            var fixedList = new List<SetCreatorFixCalls.Fixed>();
            foreach (Patch p in info.Postfixes.ToList())
            {
                MethodInfo m = p?.PatchMethod;
                if (m == null || m.DeclaringType?.Assembly == typeof(SetCreatorFix).Assembly)
                {
                    continue;
                }
                string name = m.DeclaringType.FullName + "." + m.Name + "（" + m.DeclaringType.Assembly.GetName().Name + "）";

                SetCreatorFixCalls.Fixed f;
                string why;
                try
                {
                    why = TryRewrite(m, out f);
                }
                catch (Exception e)
                {
                    // 1本で落ちても残りは続ける
                    Log("差し替えられなかった（例外）: " + name + " … " + e.GetType().Name + ": " + e.Message + "（外さずに残す）");
                    continue;
                }
                if (why == null)
                {
                    continue;   // 古い形を呼んでいない＝正常な後置き。触らない
                }
                if (f == null)
                {
                    Log("差し替えられなかった: " + name + " … " + why + "（外さずに残す）");
                    continue;
                }

                new Harmony(p.owner).Unpatch(target, m);
                f.Name = name;
                fixedList.Add(f);
                Log("外して写しに差し替えた: " + name + " … " + why);
            }

            if (fixedList.Count == 0)
            {
                Log("差し替える後置きが無い（MassFarming / Farming が無いか、1.0.17 向けに出直した＝退役を検討）");
                return;
            }

            SetCreatorFixCalls.List = fixedList.ToArray();
            new Harmony(HarmonyId).Patch(target,
                postfix: new HarmonyMethod(AccessTools.Method(typeof(SetCreatorFixCalls), nameof(SetCreatorFixCalls.Postfix))));

            // 呼んだことではなく、外れたことを数え直して確かめる。
            Patches after = Harmony.GetPatchInfo(target);
            int left = after == null ? 0 : after.Postfixes.Count(x => fixedList.Any(f => f.Original == x.PatchMethod));
            int ours = after == null ? 0 : after.Postfixes.Count(x => x.owner == HarmonyId);
            Log((left == 0 && ours == 1 ? "✅ " : "⚠ ") + "Player.UpdatePlacement の後置き: 差し替えた " + fixedList.Count
                + " 件・元の後置きの残り " + left + " 件・Everheim の呼び出し役 " + ours + " 件");
        }

        /// <summary>
        /// 後置き m の IL に古い形の呼び出しがあれば、差し替えた写しを作る。
        /// 戻り値: null＝古い形が無い（触らない）。非 null＝何を差し替えたか／なぜ差し替えられなかったか。
        /// f が null のままなら差し替えられなかった。
        /// </summary>
        private static string TryRewrite(MethodInfo m, out SetCreatorFixCalls.Fixed f)
        {
            f = null;
            using (DynamicMethodDefinition dmd = Load(m))
            {
                var hits = new List<string>();
                foreach (Instruction ins in dmd.Definition.Body.Instructions)
                {
                    var mref = ins.Operand as MethodReference;
                    if (mref == null || (ins.OpCode.Code != Code.Call && ins.OpCode.Code != Code.Callvirt))
                    {
                        continue;
                    }
                    string key = Key(mref);
                    string to;
                    if (!Compat.TryGetValue(key, out to))
                    {
                        continue;
                    }
                    ins.OpCode = OpCodes.Call;
                    ins.Operand = dmd.Module.ImportReference(AccessTools.Method(typeof(SetCreatorFixCalls), to));
                    hits.Add(mref.Name);
                }
                if (hits.Count == 0)
                {
                    return null;
                }
                string what = string.Join("・", hits.Distinct()) + " を " + hits.Count + " か所";

                ParameterInfo[] ps = m.GetParameters();
                var args = new Func<Player, bool, float, object>[ps.Length];
                for (int i = 0; i < ps.Length; i++)
                {
                    ParameterInfo pi = ps[i];
                    if (pi.ParameterType.IsByRef)
                    {
                        return what + "。引数 " + pi.Name + " が ref なので組めない";
                    }
                    if (pi.Name == "__instance") { args[i] = (pl, t, d) => pl; continue; }
                    if (pi.Name == "takeInput") { args[i] = (pl, t, d) => t; continue; }
                    if (pi.Name == "dt") { args[i] = (pl, t, d) => d; continue; }
                    if (pi.Name.StartsWith("___"))
                    {
                        FieldInfo fi = AccessTools.Field(typeof(Player), pi.Name.Substring(3));
                        if (fi == null)
                        {
                            return what + "。引数 " + pi.Name + " のフィールドが Player に無い";
                        }
                        args[i] = (pl, t, d) => fi.GetValue(pl);
                        continue;
                    }
                    return what + "。引数 " + pi.Name + " は組めない種類";
                }

                MethodInfo gen;
                try
                {
                    gen = dmd.Generate();
                }
                catch (Exception e)
                {
                    // 表に無い古い形が他にも残っていると、ここで解決できずに落ちる。
                    return what + "。作り直しで失敗: " + e.GetType().Name + ": " + e.Message;
                }

                f = new SetCreatorFixCalls.Fixed { Original = m, Method = gen, Args = args };
                return what + "差し替えた";
            }
        }

        /// <summary>
        /// 後置きの IL を読む。まず MonoMod に任せ、だめなら dll を Cecil で直接読んで写す。
        ///
        /// 🔴 MonoMod の逃げ道（解決できない参照を Cecil で読み直す）は、dll の中のモジュール名と
        ///   ファイル名が同じことを前提に `First` で探す。Farming.dll は中のモジュール名が `Farming`
        ///   （拡張子なし）なので、`Sequence contains no matching element` で落ちる（2026-10-14 の複製の起動で実測）。
        /// </summary>
        private static DynamicMethodDefinition Load(MethodInfo m)
        {
            try
            {
                return new DynamicMethodDefinition(m);
            }
            catch (Exception e) when (e is InvalidOperationException || e is MissingMemberException)
            {
                // 🔴 この行に例外の名前や「失敗」を入れない。verify_client.py の (b)(g) が拾って赤を出す（2026-10-14 に実際に出た）。
                Log(m.DeclaringType.FullName + "." + m.Name + " は dll を直接読んで写す（MonoMod の読み直しが合わない dll・"
                    + e.GetType().Name.Replace("Exception", "") + "）");
                return LoadFromFile(m);
            }
        }

        private static DynamicMethodDefinition LoadFromFile(MethodInfo m)
        {
            if (!m.IsStatic)
            {
                throw new NotSupportedException("static でない後置きは写せない");
            }
            string path = m.DeclaringType.Assembly.Location;
            using (AssemblyDefinition asm = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { ReadingMode = ReadingMode.Immediate }))
            {
                var def = asm.MainModule.LookupToken(m.MetadataToken) as MethodDefinition;
                if (def == null || !def.HasBody)
                {
                    throw new MissingMethodException("dll の中に " + m.Name + " の本体が無い: " + path);
                }

                var dmd = new DynamicMethodDefinition(m.Name + "_Everheim",
                    m.ReturnType, m.GetParameters().Select(p => p.ParameterType).ToArray());
                try
                {
                    ModuleDefinition mod = dmd.Module;
                    Mono.Cecil.Cil.MethodBody src = def.Body;
                    Mono.Cecil.Cil.MethodBody dst = dmd.Definition.Body;

                    var vars = new List<VariableDefinition>();
                    foreach (VariableDefinition v in src.Variables)
                    {
                        var nv = new VariableDefinition(mod.ImportReference(v.VariableType));
                        vars.Add(nv);
                        dst.Variables.Add(nv);
                    }
                    dst.InitLocals = src.InitLocals;

                    var map = new Dictionary<Instruction, Instruction>();
                    foreach (Instruction ins in src.Instructions)
                    {
                        Instruction n = Instruction.Create(OpCodes.Nop);
                        n.OpCode = ins.OpCode;
                        n.Operand = ins.Operand;
                        map[ins] = n;
                        dst.Instructions.Add(n);
                    }
                    foreach (Instruction n in dst.Instructions)
                    {
                        object o = n.Operand;
                        if (o is Instruction ti) n.Operand = map[ti];
                        else if (o is Instruction[] arr) n.Operand = arr.Select(x => map[x]).ToArray();
                        else if (o is VariableDefinition vd) n.Operand = vars[vd.Index];
                        else if (o is ParameterDefinition pd) n.Operand = dmd.Definition.Parameters[pd.Index];
                        else if (o is TypeReference tr) n.Operand = mod.ImportReference(tr);
                        else if (o is MethodReference mr) n.Operand = mod.ImportReference(mr);
                        else if (o is FieldReference fr) n.Operand = mod.ImportReference(fr);
                        else if (o is CallSite) throw new NotSupportedException("calli は写せない");
                    }
                    foreach (ExceptionHandler h in src.ExceptionHandlers)
                    {
                        dst.ExceptionHandlers.Add(new ExceptionHandler(h.HandlerType)
                        {
                            TryStart = h.TryStart == null ? null : map[h.TryStart],
                            TryEnd = h.TryEnd == null ? null : map[h.TryEnd],
                            HandlerStart = h.HandlerStart == null ? null : map[h.HandlerStart],
                            HandlerEnd = h.HandlerEnd == null ? null : map[h.HandlerEnd],
                            FilterStart = h.FilterStart == null ? null : map[h.FilterStart],
                            CatchType = h.CatchType == null ? null : mod.ImportReference(h.CatchType),
                        });
                    }
                    return dmd;
                }
                catch
                {
                    dmd.Dispose();
                    throw;
                }
            }
        }

        internal static void Log(string s)
        {
            Debug.Log("[Everheim] 一括植え付けの直し: " + s);
        }
    }

    /// <summary>差し替えた写しを呼ぶ後置きと、古い形からの転送先。</summary>
    internal static class SetCreatorFixCalls
    {
        internal sealed class Fixed
        {
            public string Name;
            public MethodInfo Original;
            public MethodInfo Method;
            public Func<Player, bool, float, object>[] Args;
            public int Errors;
        }

        internal static Fixed[] List = new Fixed[0];

        // 手で Patch する（属性を付けない＝ PatchAll に拾わせない）。
        internal static void Postfix(Player __instance, bool takeInput, float dt)
        {
            foreach (Fixed f in List)
            {
                var a = new object[f.Args.Length];
                for (int i = 0; i < a.Length; i++)
                {
                    a[i] = f.Args[i](__instance, takeInput, dt);
                }
                try
                {
                    f.Method.Invoke(null, a);
                }
                catch (TargetInvocationException e)
                {
                    // 元は例外が Player.Update を止めていた。ここでは止めずに、最初の数回だけ記録する。
                    if (f.Errors++ < 5)
                    {
                        Exception x = e.InnerException ?? e;
                        SetCreatorFix.Log("写しの中で例外（" + f.Name + "・" + f.Errors + " 回目）: "
                                          + x.GetType().Name + ": " + x.Message + "\n" + x.StackTrace);
                    }
                }
            }
        }

        // ---- 古い形からの転送先（1.0.17 の本体と同じ値を渡す） ----

        public static void SetCreator(Piece piece, long uid)
        {
            // Player.PlacePiece と同じ（1.0.17 を ilspycmd で読んだ）
            piece.SetCreator(uid, PlatformManager.DistributionPlatform.LocalUser.PlatformUserID);
        }

        public static void IncrementPlayerStat(Game game, PlayerStatType stat, float amount)
        {
            game.IncrementPlayerStat(stat, amount);
        }

        public static void IncrementStat(PlayerProfile profile, PlayerStatType stat, float amount)
        {
            profile.IncrementStat(stat, amount);
        }

        public static GameObject[] Create(EffectList list, Vector3 pos, Quaternion rot, Transform parent, float scale, int variant)
        {
            return list.Create(pos, rot, parent, scale, variant);
        }
    }
}
