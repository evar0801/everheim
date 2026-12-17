using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Everheim.Preloader
{
    /// <summary>
    /// Valheim 1.0 で「引数が増えた」メソッドに、**古い形の転送用オーバーロード**を足し直す。
    ///
    /// なぜ要るのか:
    ///   1.0 で多くの API に省略可能引数が1〜2個足された。C# のソース上は
    ///   `Message(type, msg, amount, icon)` と書けるままだが、**コンパイル済みの dll は
    ///   呼んだ時点の引数の数をそのまま焼き込む**ので、pre1.0 向けにビルドされた mod は
    ///   4引数版を探しに行って解決できず、実行時に落ちる:
    ///     MissingMethodException: Method not found:
    ///       void .Character.Message(MessageHud/MessageType,string,int,UnityEngine.Sprite)
    ///
    ///   2026-09-14 の実測: 実プロファイル(Everheim_1.0)で起動10.7分のあいだに
    ///   **40,506 件**発生していた（Mining::Update が毎フレーム呼んでいる）。
    ///   例外のスローとログ書き込み(5.4MB)が起動と描画を重くしていた。
    ///
    /// 直し方:
    ///   古い引数の並びを持つメソッドを新規に足し、**足りない引数は本体が持つ既定値
    ///   (ParameterDefinition.Constant) をそのまま積んで**新しい方へ丸投げする。
    ///   既定値を手で書き写さないので、写し間違いが構造的に起きない。
    ///   ＝ C# コンパイラが省略可能引数に対してやることと同じ意味になる。
    ///
    /// 🔴 メソッドを足すことの既知のリスク（[V-038追記] の実害）:
    ///   かつて .cctor を新規作成したところ MethodDef テーブルの行が増え、
    ///   HarmonyX が CookingStation::RPC_RemoveDoneItem を IL に落とせなくなった
    ///   （InvalidProgramException: IL_0040: call 0x00000009）。
    ///   本 shim も行を増やすので、同じ壊れ方をしないことを
    ///   **tools/ShimProbe でオフラインに検証してから**実機へ出す。
    ///   壊れたときは Targets を空にすれば全体が無効化される（安全弁）。
    ///
    /// 🔴 これは Everheim の使命②「空白期間の応急処置」。
    ///   本家 mod が 1.0 向けに再ビルドされたら、その行を Targets から外す。
    /// </summary>
    public static class MethodShims
    {
        private static readonly ManualLogSource Log =
            Logger.CreateLogSource("Everheim.Shims");

        /// <summary>
        /// 足す対象。**古い側の形だけ**を書く。新しい側は「同じ名前・先頭の引数が全部一致・
        /// 引数がもっと多い」ものとして自動で探す。だから 1.0.13 で更に引数が増えても
        /// このテーブルは書き換えなくてよい。
        ///
        /// Params は Mono.Cecil の <see cref="TypeReference.FullName"/> で書く。
        ///
        /// 🔴 ここに置いてよいのは「実際に MissingMethodException を観測したもの」と
        ///   「同じ走査で mod が参照していると確認できたもの」だけ。**予防で増やさない。**
        ///   出典: 2026-09-14、73個の plugin dll の MemberRef を Mono.Cecil で全走査し、
        ///   assembly_valheim に存在しないものを突き合わせた結果（21件中の直せる18件）。
        /// </summary>
        private static readonly Shim[] Targets =
        {
            // ---- 毎フレーム出ていた本命。配備前のログで 113,829件 観測 ----
            new Shim("Character", "Message",
                "MessageHud/MessageType", "System.String", "System.Int32", "UnityEngine.Sprite"),

        };

        // 🔴🔴🔴 **ここに2件目以降を足すときは、下の「壊した実例」を読んでからにすること。**
        //
        // 2026-09-14 に2回壊した。実測（退避したログ4本を gunzip して grep -c で数えた）:
        //
        //   | shim | 中身                                | Steamworks例外 | IL Compile Error | Ambiguous | MissingMethod |
        //   |---|---|---|---|---|---|
        //   | 0件  | —                                   | 0       | 0  | 0  | **113,829** |
        //   | 1件  | Character::Message                  | **0**   | 0  | 0  | **3** |
        //   | 3件  | ＋ItemDrop/ItemData ＋Container     | **53,192** | **2** | 0 | 1 |
        //   | 18件 | ＋16種                              | 57,505  | 72 | 56 | 1 |
        //
        // 🔴 **「件数が増えると壊れる」ではない。当てた型が悪かった。**（2026-09-14 に訂正）
        //   3件版で足した ItemDrop/ItemData::GetTooltip は、**Blacksmithing が transpiler を
        //   当てている相手**だった。そこへ旧形のオーバーロードを足すと Harmony が焼く IL が壊れる:
        //
        //     [Warning: HarmonyX] AccessTools.DeclaredMethod: Could not find method for type
        //         ItemDrop+ItemData and name GetTooltip and parameters (ItemDrop+ItemData,int,bool,float,int)
        //     Rethrow as HarmonyException: IL Compile Error (unknown location)
        //       Blacksmithing.Blacksmithing.ApplyTranspilerToAll (...)
        //       Blacksmithing.Blacksmithing+IncreaseMaximumUpgradeLevel.Postfix ()
        //       (wrapper dynamic-method) FejdStartup.DMD<FejdStartup::Awake>(FejdStartup)
        //
        //   ⇒ **FejdStartup::Awake の途中で例外が出て、起動がそこから先へ進まなくなる。**
        //     Steamworks の 53,192件はその後始末で出た**二次被害**であって、主犯ではない。
        //     実害: マッチメイキングが死ぬ＝**サーバーリストが取れず、友達のサーバーに参加できない。**
        //
        // 🔴 **直そうとした相手自身が、shim を当ててはいけない相手だった。**
        //   Harmony の4件（Blacksmithing / Cooking / DualWielder / Exploration）を直す試みが、
        //   その4件のうち1件を凶器に変えていた。**あの4件は残すのが正解**。
        //
        // 🔴 **「IL が壊れた」の顔は1つではない。**
        //   当時 InvalidProgramException だけを「IL が壊れた印」だと思って見張っていたが、
        //   3件版では **IL Compile Error が2件出ていた**（InvalidProgramException は0件のまま）。
        //   見張る項目を1つの例外名に代表させると、別の顔で通り抜ける。
        //   顔は少なくとも4つ: InvalidProgramException / IL Compile Error / HarmonyException /
        //   **起動が完走しない**（3件版は 300秒経っても "Loading: Done. Total seconds" に届かない）。
        //
        // ✅ **もう手で確かめなくてよい**（2026-09-14）:
        //
        //     powershell -NoProfile -ExecutionPolicy Bypass -File tools\verify_everheim.ps1
        //
        //   これ1本で、検証サーバーへ写す→起動→53件の自動検査まで走る。
        //   S_Shim セクションの9項目が上の表の壊れ方を全部見張っている。
        //   🔴 ただし **SteamworksMatchmaking だけは検証サーバーでは再現しない**
        //   （壊れた3件版でもサーバーでは0件だった）ので、検査は PASS ではなく SKIP を出す。
        //   サーバー側で同じ壊れを捕まえるのは **IL Compile Error** と **起動の完走**。
        //
        // ⇒ **足すなら1件ずつ。足すたびに上のコマンドを回す。** 経緯は DECISIONS.md [V-102追記6][V-102追記7]。
        //
        // 足そうとして戻したもの（実機で壊れると確認済み。**再挑戦するなら上の表を先に読むこと**）:
        //   ItemDrop/ItemData::GetTooltip(ItemData,int,bool,float,int)
        //     → Blacksmithing / Cooking / DualWielder の `Undefined target method` は消えるが、
        //       代わりに Blacksmithing の `ApplyTranspilerToAll` が `IL Compile Error` を出し、
        //       起動が完走しなくなる。
        //   Container::RPC_OpenRespons(long,bool) → RPC_OpenResponse
        //     → Exploration の宝箱倍率。同上。

        // 🔴 `Terminal/ConsoleCommand::.ctor` は**この仕組みでは直せない**（2026-09-14 に判明）。
        //
        //   pre1.0 : String, String, ConsoleEvent, bool×5, ConsoleOptionsFetcher, bool×3   [12]
        //   1.0    : String, String, ConsoleEvent, bool×6, ConsoleOptionsFetcher, bool×3   [13]
        //
        //   ⇒ **1.0 はここだけ、末尾ではなく「途中」に引数を挿入している**
        //      （9番目に hideBehindDevCommands）。
        //
        //   本 shim の転送先探索は「同名・**先頭の引数が全部一致**・引数がもっと多い」なので、
        //   途中挿入には原理的に対応できない。実際、初版は「現行13引数の先頭12個」＝
        //   **誰も呼んでいない形**を足してしまい、18件版でもこの例外だけ消えなかった（実測1件）。
        //
        //   正しく直すには「途中の任意の位置へ既定値を差し込む」機能が要る。
        //   実害は起動時の1件だけ（コンソールコマンドが1つ登録されない）なので、
        //   **仕組みを複雑にする方が割に合わない**と判断して外した。
        //   必要になったら Shim に「新側のどの位置に対応するか」の対応表を持たせる。

        // 🔴🔴🔴 ここから下は「足してはいけないと実機で分かったもの」。消さずに残す。
        //
        // 2026-09-14、初版は IL 走査で見つけた「壊れた参照」18件を**全部**足した。
        // 結果、本命の例外 113,829件は 0 になったが、**新しい壊れ方を2つ生んだ**:
        //
        //   HarmonyException: Ambiguous match for HarmonyMethod[(class=EffectList,
        //       methodname=Create, args=undefined)]          ← 配備前 0件 → 配備後 56件
        //   HarmonyException: IL Compile Error (unknown location)  ← 配備前 0件 → 配備後 72件
        //
        // 機序: mod が Harmony でパッチを当てるとき **引数の型を指定せず、型名＋メソッド名だけで
        //   探している**ことがある（`[HarmonyPatch(typeof(EffectList), "Create")]`）。
        //   配備前は候補が1つだったので一意に決まっていたが、**オーバーロードを足したせいで
        //   候補が2つになり「どちらか分からない」で失敗する**。
        //   Transpiler の場合は shim の8命令に対して本来の IL パターンを探しにいき、
        //   `IL Compile Error` になる。
        //
        // 🔴 **これはオフライン検証（メタデータの整合性）では原理的に見つからない。**
        //   アセンブリは完全に正しく、壊れるのは「実行時に名前で検索する側」だから。
        //
        // 🔴 なぜ18件も足してしまったか＝**Patcher.cs に書いてある禁を破ったから**。
        //   あそこには「ここは『実際にエラーが出たものだけ』を置く。**予防で増やさない**」と
        //   [V-038追記] の経験が明記してあった。IL に参照があることと、実際に呼ばれることは別。
        //   実測では、18件のうち**実際に例外を出していたのは上の2件だけ**で、
        //   残り16件は一度も呼ばれていなかった。
        //
        // 🔴 **次に足したくなったときの手順**（順番を守る）:
        //   ① 実機のログで `MissingMethodException` を**実際に観測**する。IL 走査だけで足さない
        //   ② その型・メソッドを **名前だけで Harmony パッチしている mod が無いか**確かめる
        //      （`[HarmonyPatch(typeof(X),"Name")]` に Type[] が無いもの／
        //        `AccessTools.Method(typeof(X),"Name")` で Type[] を渡していないもの）
        //      ⚠ **この走査には漏れがある**（実機で失敗した VisEquipment::AttachArmor を
        //        検出できなかった）。**「検出されなかった＝安全」とは言えない。**
        //   ③ 足したら実機で `Ambiguous match` と `IL Compile Error` を**必ず数える**。
        //      配備前の件数と比べる（`backup/LogOutput_before_shim_20260914.log.gz` が基準）
        //
        // 観測されずに外したもの（実機で例外ゼロだったため。必要になったら①から）:
        //   MessageHud::ShowMessage ×2   — 🔴 ServerDevcommands が名前だけでパッチしている
        //   EffectList::Create           — 🔴 KeenCombat / SecondaryAttacks が名前だけでパッチしている
        //   VisEquipment::AttachArmor    — 🔴 実機で Ambiguous match 3件。呼ぶのは Jewelcrafting だけで、
        //                                   それは EpicLoot と非互換でロードすらされていない＝足す意味が無かった
        //   Piece::SetCreator            — 🔴 XPortal が名前だけでパッチしている
        //   SEMan::AddStatusEffect ×2 / Inventory::AddItem ×2 / Inventory::Changed /
        //   Game::IncrementPlayerStat / PlayerProfile::IncrementStat / ItemDrop::OnCreateNew /
        //   CharacterDrop::DropItems / YesNoPopup::.ctor / WorldGenerator::GetBiomeHeight

        // 🔴 ここには入れられなかったもの（直すには別の手当てが要る）:
        //   ZDOMan::FindObjects(Vector2i, List<ZDO>)
        //     → 1.0 で第1引数の型が Vector2i から Vector2s へ変わった。
        //       引数を足すだけでは届かないので、値の変換が要る。Jewelcrafting 1本のみ。
        //   PlayerProfile::m_itemCraftStats / m_knownCommands
        //     → フィールドごと消えた（m_playerStats / m_statTypeDates に作り替えられた）。
        //       Blacksmithing / Jewelcrafting 各1本のみ。
        //   いずれも毎フレームではないので、当面は放置して観測を続ける。

        /// <summary>Patcher から呼ばれる入口。</summary>
        public static void Apply(AssemblyDefinition assembly)
        {
            if (assembly == null)
            {
                Log.LogWarning("assembly が null だった。何もしない");
                return;
            }

            ModuleDefinition module = assembly.MainModule;
            int added = 0;
            int already = 0;
            int failed = 0;

            foreach (Shim shim in Targets)
            {
                switch (AddShim(module, shim))
                {
                    case Result.Added: added++; break;
                    case Result.AlreadyExists: already++; break;
                    default: failed++; break;
                }
            }

            Log.LogInfo(string.Format(
                "古い形のオーバーロードを足した: {0} 件 / もともと在った: {1} 件 / 足せなかった: {2} 件",
                added, already, failed));

            if (failed > 0)
            {
                Log.LogWarning("足せなかった対象がある。該当 mod は MissingMethodException を出し続ける");
            }
        }

        private enum Result { Added, AlreadyExists, NotFound, Unsupported }

        private static Result AddShim(ModuleDefinition module, Shim shim)
        {
            string label = shim.TypeName + "::" + shim.MethodName
                           + "(" + string.Join(",", shim.ParamTypes) + ")";

            TypeDefinition type = module.GetTypes()
                .FirstOrDefault(t => t.FullName == shim.TypeName);
            if (type == null)
            {
                Log.LogWarning("型が見つからない: " + shim.TypeName + "（1.0 で名前が変わった可能性）");
                return Result.NotFound;
            }

            // すでに古い形が在るなら何もしない（本家が戻した／既に足した後の再適用）
            if (type.Methods.Any(m => m.Name == shim.MethodName && Matches(m, shim.ParamTypes, true)))
            {
                Log.LogInfo(label + " は既に在る。足す必要がない");
                return Result.AlreadyExists;
            }

            // 転送先＝先頭の引数が全部一致するもの。複数あれば「一番引数が少ないもの」を選ぶ。
            // 🔴 名前が同じとき（＝オーバーロードを足すとき）は **引数がもっと多いもの**に限る。
            //    そうしないと「これから足そうとしている形」そのものを転送先に選びかねない。
            //    名前が違うとき（1.0 で改名された場合）は引数の数が同じでもよい。
            int minParams = shim.SameName ? shim.ParamTypes.Length + 1 : shim.ParamTypes.Length;
            MethodDefinition target = type.Methods
                .Where(m => m.Name == shim.TargetName
                            && m.Parameters.Count >= minParams
                            && Matches(m, shim.ParamTypes, false))
                .OrderBy(m => m.Parameters.Count)
                .FirstOrDefault();

            if (target == null)
            {
                Log.LogWarning(label + " の転送先（" + shim.TargetName
                               + "）が見つからない（引数の型そのものが変わった可能性）");
                return Result.NotFound;
            }

            // 🔴 virtual を立てない。vtable の行が増えると影響範囲が読めなくなる。
            //    転送先が virtual でも、こちらは非 virtual のまま callvirt で呼べばよい。
            MethodAttributes attrs = target.Attributes
                                     & ~MethodAttributes.Virtual
                                     & ~MethodAttributes.NewSlot
                                     & ~MethodAttributes.Abstract
                                     & ~MethodAttributes.CheckAccessOnOverride;
            attrs |= MethodAttributes.Public;

            var method = new MethodDefinition(shim.MethodName, attrs, target.ReturnType);
            method.HasThis = target.HasThis;
            method.ImplAttributes = MethodImplAttributes.IL | MethodImplAttributes.Managed;

            for (int i = 0; i < shim.ParamTypes.Length; i++)
            {
                var src = target.Parameters[i];
                method.Parameters.Add(new ParameterDefinition(src.Name, ParameterAttributes.None, src.ParameterType));
            }

            var body = new MethodBody(method);
            method.Body = body;
            ILProcessor il = body.GetILProcessor();

            if (target.HasThis)
            {
                il.Append(il.Create(OpCodes.Ldarg_0));
            }
            for (int i = 0; i < shim.ParamTypes.Length; i++)
            {
                il.Append(il.Create(OpCodes.Ldarg, method.Parameters[i]));
            }

            // 足りない分を、本体が持っている既定値で埋める
            for (int i = shim.ParamTypes.Length; i < target.Parameters.Count; i++)
            {
                ParameterDefinition p = target.Parameters[i];
                if (!EmitDefault(il, body, p))
                {
                    Log.LogWarning(label + " の第" + (i + 1) + "引数（" + p.ParameterType.FullName
                                   + "）の既定値を積めない。この1件は足さない");
                    return Result.Unsupported;
                }
                if (!p.IsOptional)
                {
                    Log.LogWarning(label + " の第" + (i + 1) + "引数 " + p.Name
                                   + " は省略可能ではない。型の既定値で埋めた（意味が少し変わる）");
                }
            }

            il.Append(il.Create(target.IsVirtual ? OpCodes.Callvirt : OpCodes.Call, target));
            il.Append(il.Create(OpCodes.Ret));

            type.Methods.Add(method);
            Log.LogInfo(label + " を足した → " + target.Parameters.Count + " 引数版へ転送");
            return Result.Added;
        }

        /// <summary>
        /// メソッドの引数が期待と一致するか。exact=true なら「引数の数まで同じ」、
        /// false なら「先頭が一致していればよい（残りは既定値で埋める前提）」。
        /// </summary>
        private static bool Matches(MethodDefinition m, string[] want, bool exact)
        {
            if (exact && m.Parameters.Count != want.Length) return false;
            if (m.Parameters.Count < want.Length) return false;
            for (int i = 0; i < want.Length; i++)
            {
                if (m.Parameters[i].ParameterType.FullName != want[i]) return false;
            }
            return true;
        }

        /// <summary>
        /// 引数 p の既定値をスタックへ積む。
        /// 省略可能で定数を持つならその値、持たない（＝構造体など）なら型の既定値。
        /// </summary>
        private static bool EmitDefault(ILProcessor il, MethodBody body, ParameterDefinition p)
        {
            TypeReference t = p.ParameterType;

            if (p.HasConstant && p.Constant != null)
            {
                Instruction load = MakeConstant(t, p.Constant);
                if (load != null) { il.Append(load); return true; }
                return false;
            }

            // 定数を持たない：参照型なら null、値型なら「その型の 0」
            if (!t.IsValueType)
            {
                il.Append(il.Create(OpCodes.Ldnull));
                return true;
            }

            switch (t.FullName)
            {
                case "System.Boolean":
                case "System.Int16":
                case "System.Int32":
                case "System.SByte":
                case "System.Byte":
                case "System.UInt16":
                case "System.UInt32":
                case "System.Char":
                    il.Append(il.Create(OpCodes.Ldc_I4_0));
                    return true;
                case "System.Int64":
                case "System.UInt64":
                    il.Append(il.Create(OpCodes.Ldc_I4_0));
                    il.Append(il.Create(OpCodes.Conv_I8));
                    return true;
                case "System.Single":
                    il.Append(il.Create(OpCodes.Ldc_R4, 0f));
                    return true;
                case "System.Double":
                    il.Append(il.Create(OpCodes.Ldc_R8, 0d));
                    return true;
            }

            // enum は基になる整数で 0 を積めばよい
            TypeDefinition td = t.Resolve();
            if (td != null && td.IsEnum)
            {
                il.Append(il.Create(OpCodes.Ldc_I4_0));
                return true;
            }

            // それ以外の構造体（ZDOID / PlatformUserID など）はローカルを 0 初期化して積む
            var v = new VariableDefinition(t);
            body.Variables.Add(v);
            body.InitLocals = true;
            il.Append(il.Create(OpCodes.Ldloca, v));
            il.Append(il.Create(OpCodes.Initobj, t));
            il.Append(il.Create(OpCodes.Ldloc, v));
            return true;
        }

        private static Instruction MakeConstant(TypeReference t, object value)
        {
            try
            {
                switch (t.FullName)
                {
                    case "System.Boolean":
                        return Instruction.Create(Convert.ToBoolean(value) ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
                    case "System.String":
                        return Instruction.Create(OpCodes.Ldstr, Convert.ToString(value));
                    case "System.Single":
                        return Instruction.Create(OpCodes.Ldc_R4, Convert.ToSingle(value));
                    case "System.Double":
                        return Instruction.Create(OpCodes.Ldc_R8, Convert.ToDouble(value));
                    case "System.Int64":
                    case "System.UInt64":
                        return Instruction.Create(OpCodes.Ldc_I8, Convert.ToInt64(value));
                    default:
                        // enum・整数はすべて Int32 として積む（IL 上は同じ）
                        return Instruction.Create(OpCodes.Ldc_I4, Convert.ToInt32(value));
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>足したい「古い形」1件ぶんの記述。</summary>
        private sealed class Shim
        {
            public readonly string TypeName;
            public readonly string MethodName;
            public readonly string[] ParamTypes;

            /// <summary>
            /// 🔴 **転送先のメソッド名が違うとき**だけ指定する（1.0 で名前が変わった場合）。
            /// 例: `Container::RPC_OpenRespons` → `RPC_OpenResponse`（綴りミスの修正）。
            /// 空なら `MethodName` と同じ名前の中から転送先を探す。
            ///
            /// 🔴 `readonly` にしないのは、オブジェクト初期化子で書けるようにするため。
            /// コンストラクタの引数に足すと `params string[]` と区別できず、
            /// 既存の `new Shim("Character","Message","MessageHud/MessageType",…)` が
            /// 「MessageHud/MessageType へ転送」と誤解釈されて壊れる。
            /// </summary>
            public string ForwardTo;

            public Shim(string typeName, string methodName, params string[] paramTypes)
            {
                TypeName = typeName;
                MethodName = methodName;
                ParamTypes = paramTypes ?? new string[0];
            }

            /// <summary>転送先として探すメソッド名。</summary>
            public string TargetName
            {
                get { return string.IsNullOrEmpty(ForwardTo) ? MethodName : ForwardTo; }
            }

            /// <summary>足す名前と転送先の名前が同じか（＝オーバーロードを足すのか）。</summary>
            public bool SameName
            {
                get { return string.IsNullOrEmpty(ForwardTo) || ForwardTo == MethodName; }
            }
        }
    }
}
