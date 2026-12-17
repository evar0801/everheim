using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Everheim.Preloader
{
    /// <summary>
    /// BepInEx の preloader patcher。プラグインが読み込まれる前に assembly_valheim を直す。
    ///
    /// 直すもの: Valheim 1.0 で const（Literal）化された static フィールド。
    ///
    /// なぜ壊れるのか:
    ///   Literal なフィールドは「定数値を持ち、格納場所を持たない」。
    ///   pre1.0 向けにビルドされた mod は `ldsfld` で格納場所を読みに行くので、解決できず落ちる。
    ///   実際のエラー文は次の形で出る:
    ///     MissingFieldException: Field not found: .ZRoutedRpc.Everybody
    ///     Due to: Using static instructions with literal field
    ///
    /// 直し方:
    ///   Literal と HasDefault を外して通常の static フィールドへ戻し、
    ///   元の定数値を .cctor の先頭で代入し直す。
    ///   バニラ自身のコードは const をコンパイル時に埋め込み済みなので、挙動は変わらない。
    ///
    /// 検証: tools/ConstUnseal で同じ変換をオフラインで行い、AsmDump（別リーダー）で
    ///   `FIELD ZRoutedRpc::Everybody Int64 : Public, Static` ＝ pre1.0 と同形になることを確認済み。
    ///   差分はフィールド1行と .cctor 1件のみで、他には一切波及しない。
    ///
    /// 🔴 これは Everheim の使命②「空白期間の応急処置」。
    ///   本家 mod が 1.0 向けに再ビルドされたら、この patcher は退役させる。
    /// </summary>
    public static class Patcher
    {
        private static readonly ManualLogSource Log =
            Logger.CreateLogSource("Everheim.Preloader");

        /// <summary>
        /// 戻す対象。「型名::フィールド名」で書く。
        ///
        /// ZRoutedRpc::Everybody — ServerSync が読む。これ1つで18 mod に影響する（[V-036]）。
        ///
        /// 🔴 ここは「実際にエラーが出たものだけ」を置く。**予防で増やさない。**
        ///   初版では SpawnSystem::m_levelupChance も入れていたが、
        ///   あれは実害を観測していない予防的な追加で、外した（[V-038追記]）。
        ///   const 化しているフィールドは他にもあるが、
        ///   **誰も ldsfld していないなら戻す必要がない。**
        /// </summary>
        private static readonly string[] Targets =
        {
            "ZRoutedRpc::Everybody",
        };

        /// <summary>BepInEx が見る。patch したいアセンブリ名を返す。</summary>
        public static IEnumerable<string> TargetDLLs => new[] { "assembly_valheim.dll" };

        /// <summary>
        /// BepInEx がプラグインを読む前に1回呼ぶ。ローダー（Everheim.Loader）が受け取った新しい VNEI を、
        /// ゲームの動いている間は VNEI.dll が使用中で上書きできないので VNEI.dll.pending に置いておく。ここで入れ替える。
        /// なぜ（2026-11-14）: ローダーが VNEI を名前を付け替えて読むと、VNEI の画面の部品（AssetBundle）が型を引けず、
        /// 空の画面がメニューに残った。VNEI は素の dll として BepInEx に読ませる。
        /// </summary>
        public static void Initialize()
        {
            // 2026-11-18: ローダー（Bifrost）が名前を変えられずに .pending に置いた新しいローダーも、ここで入れ替える（SelfUpdate.cs）
            try
            {
                string ldir = System.IO.Path.Combine(BepInEx.Paths.PluginPath, "Everheim.Loader");
                string lpen = System.IO.Path.Combine(ldir, "Everheim.Loader.dll.pending");
                if (System.IO.File.Exists(lpen))
                {
                    string ldll = System.IO.Path.Combine(ldir, "Everheim.Loader.dll");
                    if (System.IO.File.Exists(ldll)) System.IO.File.Delete(ldll);
                    System.IO.File.Move(lpen, ldll);
                    Log.LogInfo("ローダーが受け取った新しいローダーを入れた（Everheim.Loader.dll.pending → Everheim.Loader.dll）");
                }
            }
            catch (Exception e)
            {
                Log.LogWarning("受け取ったローダーを入れられなかった（前のローダーのまま）: " + e.Message);
            }
            try
            {
                string dir = System.IO.Path.Combine(BepInEx.Paths.PluginPath, "VNEI.Everheim");
                string pending = System.IO.Path.Combine(dir, "VNEI.dll.pending");
                if (!System.IO.File.Exists(pending)) return;
                string dll = System.IO.Path.Combine(dir, "VNEI.dll");
                if (System.IO.File.Exists(dll)) System.IO.File.Delete(dll);
                System.IO.File.Move(pending, dll);
                Log.LogInfo("ローダーが受け取った VNEI を入れた（VNEI.dll.pending → VNEI.dll）");
            }
            catch (Exception e)
            {
                Log.LogWarning("受け取った VNEI を入れられなかった（前の VNEI のまま）: " + e.Message);
            }
        }

        /// <summary>BepInEx が TargetDLLs それぞれに対して呼ぶ。</summary>
        public static void Patch(AssemblyDefinition assembly)
        {
            if (assembly == null)
            {
                Log.LogWarning("assembly が null だった。何もしない");
                return;
            }

            int ok = 0;
            int skipped = 0;
            int failed = 0;

            foreach (string target in Targets)
            {
                string[] parts = target.Split(new[] { "::" }, StringSplitOptions.None);
                if (parts.Length != 2)
                {
                    Log.LogError("対象の書式が違う（Type::Field）: " + target);
                    failed++;
                    continue;
                }

                switch (Unseal(assembly.MainModule, parts[0], parts[1]))
                {
                    case Result.Unsealed: ok++; break;
                    case Result.AlreadyFine: skipped++; break;
                    default: failed++; break;
                }
            }

            Log.LogInfo(string.Format(
                "const を戻した: {0} 件 / もともと不要: {1} 件 / 失敗: {2} 件", ok, skipped, failed));

            if (failed > 0)
            {
                Log.LogWarning("失敗した対象がある。ServerSync を同梱した mod が落ちる可能性が残る");
            }

            // 🔴 1.0 で引数が増えたメソッドに、古い形の転送用オーバーロードを足す。
            //    対象一覧と根拠は MethodShims.cs を見る。
            MethodShims.Apply(assembly);

            // 🔴 どの mod の読み込みに何秒かかったかを測る（計測だけ・何も書き換えない）。
            //    ここは Chainloader より先に走るので、以後すべての mod のログを拾える。
            //    結果は Chainloader 完了時に1回だけ出る。詳細は LoadTiming.cs。
            LoadTiming.Install();
        }

        private enum Result { Unsealed, AlreadyFine, NotFound, Unsupported }

        private static Result Unseal(ModuleDefinition module, string typeName, string fieldName)
        {
            TypeDefinition type = module.GetTypes()
                .FirstOrDefault(t => t.FullName == typeName || t.Name == typeName);
            if (type == null)
            {
                Log.LogWarning("型が見つからない: " + typeName + "（1.0 で名前が変わった可能性）");
                return Result.NotFound;
            }

            FieldDefinition field = type.Fields.FirstOrDefault(f => f.Name == fieldName);
            if (field == null)
            {
                Log.LogWarning("フィールドが見つからない: " + typeName + "::" + fieldName);
                return Result.NotFound;
            }

            if (!field.IsLiteral)
            {
                Log.LogInfo(typeName + "::" + fieldName + " は Literal ではない。戻す必要がない");
                return Result.AlreadyFine;
            }

            object constant = field.Constant;

            // 🔴 メソッドを1本も足さない。ここが今回いちばん重要な制約（[V-038追記]）。
            //
            //   初版は .cctor を新規作成して値を代入していた。その結果
            //   MethodDef テーブルに行が増え、それ以降のメソッドのトークンがずれて、
            //   HarmonyX が CookingStation::RPC_RemoveDoneItem を IL に落とせなくなった
            //   （InvalidProgramException: IL_0040: call 0x00000009）。
            //
            //   値が型の既定値（0 / 0.0 / null）なら、static フィールドは黙って
            //   その値になるので **代入そのものが要らない**。フラグを落とすだけで済む。
            //   既定値でない場合は、既に .cctor がある型なら本体へ差し込める（行は増えない）。
            //   どちらでもないときは触らない。
            bool needsAssignment = !IsDefaultValue(field.FieldType, constant);
            MethodDefinition existingCctor = type.Methods.FirstOrDefault(m => m.Name == ".cctor");

            if (needsAssignment && existingCctor == null)
            {
                Log.LogWarning(string.Format(
                    "{0}::{1} は既定値でない値（{2}）を持つのに .cctor が無い。" +
                    "メソッドを足すとトークンがずれるので、ここは触らない",
                    typeName, fieldName, constant ?? "(null)"));
                return Result.Unsupported;
            }

            Instruction load = null;
            if (needsAssignment)
            {
                load = MakeLoad(field.FieldType, constant);
                if (load == null)
                {
                    Log.LogError("この型の定数を積めない: " + field.FieldType.FullName
                                 + "（" + typeName + "::" + fieldName + "）");
                    return Result.Unsupported;
                }
            }

            field.IsLiteral = false;
            field.HasDefault = false;
            // 🔴 Cecil の癖: Constant のセッターは hasConstant を true にする。
            //    null を入れただけだと「null という定数」が残り、HasDefault が無いのに
            //    Constant 行が残った不整合になる。HasConstant を最後に落とす。
            field.Constant = null;
            field.HasConstant = false;
            if (!field.IsStatic)
            {
                field.IsStatic = true;
            }

            if (needsAssignment)
            {
                ILProcessor il = existingCctor.Body.GetILProcessor();
                Instruction first = existingCctor.Body.Instructions[0];
                il.InsertBefore(first, load);
                il.InsertBefore(first, il.Create(OpCodes.Stsfld, field));
                Log.LogInfo(string.Format(
                    "{0}::{1} を const から戻した（値 {2} を既存の .cctor で代入）",
                    typeName, fieldName, constant ?? "(null)"));
            }
            else
            {
                Log.LogInfo(string.Format(
                    "{0}::{1} を const から戻した（値 {2} は型の既定値なので代入不要・メソッドは足していない）",
                    typeName, fieldName, constant ?? "(null)"));
            }

            return Result.Unsealed;
        }

        private static Instruction MakeLoad(TypeReference t, object value)
        {
            switch (t.FullName)
            {
                case "System.Int64":
                    return Instruction.Create(OpCodes.Ldc_I8, Convert.ToInt64(value));
                case "System.Int32":
                    return Instruction.Create(OpCodes.Ldc_I4, Convert.ToInt32(value));
                case "System.Single":
                    return Instruction.Create(OpCodes.Ldc_R4, Convert.ToSingle(value));
                case "System.Double":
                    return Instruction.Create(OpCodes.Ldc_R8, Convert.ToDouble(value));
                case "System.String":
                    return Instruction.Create(OpCodes.Ldstr, Convert.ToString(value));
                default:
                    return null;
            }
        }

        /// <summary>
        /// その値が、型の既定値（＝代入しなくても勝手にそうなる値）かどうか。
        /// 既定値なら代入命令が要らないので、メソッドを一切足さずに済む。
        /// </summary>
        private static bool IsDefaultValue(TypeReference t, object value)
        {
            if (value == null)
            {
                return true;
            }

            try
            {
                switch (t.FullName)
                {
                    case "System.Int64":  return Convert.ToInt64(value) == 0L;
                    case "System.Int32":  return Convert.ToInt32(value) == 0;
                    case "System.Single": return Convert.ToSingle(value) == 0f;
                    case "System.Double": return Convert.ToDouble(value) == 0d;
                    case "System.String": return false; // 既定は null。空文字とは違うので代入が要る
                    default: return false;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
