# Everheim ビルドノート

作成日: 2026-09-08（Valheim 1.0 リリース前日）
対象: `<REPO_ROOT>\dev\Everheim\`

🔴 結論を先頭に置く: **`dotnet build -c Release` は成功（exit code 0）。
`Everheim.dll`（5,632 bytes）が
`<REPO_ROOT>\dev\Everheim\bin\Release\Everheim.dll` に実在する。**

---

## 1. 環境

- `dotnet --version` の実出力: **`10.0.400`**（`dotnet --list-sdks` では `8.0.423` と `10.0.400` の2つが確認できるが、
  このプロジェクトに `global.json` は置いていないため `dotnet build` はデフォルトで `10.0.400` を使う）。
- BepInEx: `5.4.23.3`（`<R2MODMAN_PROFILE>\BepInEx\core\BepInEx.dll` の
  `AssemblyName.FullName` を PowerShell の `[System.Reflection.Assembly]::ReflectionOnlyLoadFrom()` で直接読んで確認。
  `ImageRuntimeVersion` は `v2.0.50727`、`TargetFrameworkAttribute` は無し＝古い形式のクラスライブラリ）。
- Valheim 本体: `C:\Program Files (x86)\Steam\steamapps\common\Valheim`（buildid 21981559、pre-1.0）。

---

## 2. TargetFramework の決定（実測ベース、記憶で決めていない）

### 2.1 公式ルールの確認

BepInEx公式ドキュメント (`docs.bepinex.dev/articles/dev_guide/plugin_tutorial/2_plugin_start.html`) を
WebFetch で直接取得して確認した判定ルール:

1. ゲームの `<Game>_Data/Managed` フォルダに `netstandard.dll` があれば → `netstandard2.0`
2. 無ければ `mscorlib.dll` のファイルバージョンが `4.0.0.0` 以上なら → `net46`
3. それ以外 → `net35`

（注: WebSearchの要約スニペットには「Unity 2021.2以降ならnetstandard2.1」という記述も出てきたが、
実際に公式ページ本文を WebFetch で確認したところ **そのような記述は存在しない**。Unity バージョンでは
判定しない、という一次ソースを優先した。）

### 2.2 実機確認

```powershell
$MANAGED = "C:\Program Files (x86)\Steam\steamapps\common\Valheim\valheim_Data\Managed"
Test-Path (Join-Path $MANAGED "netstandard.dll")   # → True
(Get-Item (Join-Path $MANAGED "mscorlib.dll")).VersionInfo.FileVersion  # → 4.6.57.0
```

`netstandard.dll` が実在する → ルール上は `netstandard2.0`。ここまでは机上の結論。

### 2.3 机上の結論どおりに `netstandard2.0` にしたらビルドが落ちた（★詰まった点1）

`TargetFramework=netstandard2.0` で `dotnet build` すると、以下のエラーで失敗した:

```
CSC : error CS1705: アセンブリ 'UnityEngine.CoreModule'
(ID 'UnityEngine.CoreModule, Version=0.0.0.0, ...') は、
参照されているアセンブリ 'netstandard' (ID 'netstandard, Version=2.0.0.0, ...')
より新しいバージョンを含む 'netstandard, Version=2.1.0.0, ...' を使用します
```

原因: `dotnet 10 SDK` が `netstandard2.0` ターゲット時に暗黙で使う `NETStandard.Library` NuGetパッケージの
`netstandard.dll`（コンパイル用のref assembly）は `Version=2.0.0.0`。一方、Valheim側の
`UnityEngine.CoreModule.dll` は `netstandard, Version=2.1.0.0` を要求する（Valheimの実行環境が
Unity 6000.0.46 であり、ゲーム自身の `netstandard.dll` も実際に `Version=2.1.0.0` を実装しているため、
実機確認と矛盾はない — PowerShellで `[System.Reflection.Assembly]::ReflectionOnlyLoadFrom()` した
`netstandard.dll` の `FullName` は `netstandard, Version=2.1.0.0, ...`）。

**まず試して失敗した回避策**: `refs`ではなくゲーム本体の `Managed\netstandard.dll`（Version=2.1.0.0の実体）を
`<Reference Include="netstandard"><HintPath>...</HintPath></Reference>` で明示参照 → 今度は
`CS0731: アセンブリ 'mscorlib' にある 'System.Object' の型フォワーダーで循環が発生します` という
**もっと悪い**エラーになった。理由: SDKが暗黙で使うmscorlibのfacadeと、ゲーム実体のnetstandard.dllの
型フォワード関係がペアになっておらず、循環参照を起こす。この経路は破棄した。

**実際に効いた対策**: `TargetFramework` を `netstandard2.1` に上げる。dotnet SDKに同梱されている
`NETStandard.Library.Ref\2.1.0` パックの `netstandard.dll` が `Version=2.1.0.0` を提供するため、
`UnityEngine.CoreModule.dll` の要求と一致し、CS1705もCS0731も解消した。

**結論（最終採用）**: `TargetFramework=netstandard2.1`。
公式の判定表は「2.0か2.1か」までは踏み込んでいないが、**ゲーム側のnetstandard.dllが実際に2.1相当を
実装している以上、コンパイル時の参照も2.1に揃えるのが正しい**（実行時に存在しないAPIを
コンパイルだけ通してしまう心配もない。ゲームのnetstandard.dllは facade ではなく実体だから）。

---

## 3. publicize の要否

**不要と判定した。** 今回 Harmony パッチ対象にした `Player.OnSpawned(bool)` は `public` メソッドなので、
`Krafs.Publicizer` 無しでもそのままアクセス・パッチ可能。まず publicize 無しで `dotnet build` を実行し、
`0エラー` で通ることを確認済み（§5のビルドログ参照）。よって `Krafs.Publicizer` は csproj に加えていない。

（将来 private/internal メンバーに触る必要が出たら、`refs\` の dll 自体は絶対に書き換えず、
`<PackageReference Include="Krafs.Publicizer" Version="2.2.1" />` ＋
`<Publicize Include="assembly_valheim" />` を追加する方針で対応する。）

---

## 4. Harmony パッチ対象の確認方法と結果

🔴 記憶で「このメソッドがあるはず」と書かず、`assembly_valheim.dll`（`refs\pre1.0_build21981559\`）を
**実際に読んで**確認した。

### 4.1 最初に試した方法（PowerShellの`ReflectionOnlyLoadFrom` + `GetType`）

`Player` 型を直接 `GetType("Player")` で取ろうとすると
`TypeLoadException: Non-abstract, non-.cctor method in an interface.` で失敗した（★詰まった点2）。
Mono/Unity側が生成した特殊なインターフェース実装が .NET Framework 側の型ローダーと相性が悪いため。
`Game` 型は問題なく取れたので、型によって成否が分かれることを確認した。

### 4.2 最終的に使った方法（System.Reflection.Metadata による低レベル読み取り）

型ロードをせず、ECMA-335 のメタデータテーブル（TypeDef/MethodDef）だけを直接読む小さな .NET 8 コンソールツールを
`<USER_HOME>\AppData\Local\Temp\valheim_inspect\`（プロジェクト外の使い捨て検証ツール。`dev\`配下ではない）
に作成し、`System.Reflection.PortableExecutable.PEReader` + `System.Reflection.Metadata.MetadataReader` で
型名・メソッド名・シグネチャを列挙した。これなら型ロードの成否に依存しない。

実行結果（抜粋、実出力そのまま）:

```
=== TYPE: Player (base of decl) ===
  Public, HideBySig  Void OnSpawned(Boolean)

=== TYPE: Player (base of decl) ===
  Public, HideBySig  String GetPlayerName()
```

→ **`Player.OnSpawned(bool)` は public インスタンスメソッドとして実在する**（オーバーロード無し、一意）。
→ **`Player.GetPlayerName()` も public インスタンスメソッドとして実在する**（ログ表示用に使用）。

これらは `refs\pre1.0_build21981559\assembly_valheim.dll`（1.0直前スナップショット）に対する確認であり、
1.0本体に対する確認ではない点に注意（§6参照）。

### 4.3 採用したパッチ

```csharp
[HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
public static class Player_OnSpawned_Patch
{
    private static void Postfix(Player __instance)
    {
        if (!Plugin.LogPlayerSpawn.Value) return;
        string playerName = __instance != null ? __instance.GetPlayerName() : "(null)";
        Plugin.Log.LogInfo($"[Everheim] Player.OnSpawned fired for '{playerName}'.");
    }
}
```

`Player.OnSpawned` はプレイヤーがワールドにスポーンする度に呼ばれる公開メソッドで、Postfixから
`__instance` 経由でプレイヤー名をログに出す＝実機で「動いたかどうか」が一目で分かる確認パッチとして選んだ。

設定項目は `Config.Bind("General", "LogPlayerSpawn", true, ...)` の1個（`bool`）。
後でバランス調整項目を足す土台として、同じ `General` セクションに追加していく想定。

---

## 5. ビルドコマンドと実出力

### 5.1 最終ビルド（クリーンビルド、`bin`/`obj` 削除後）

```
$ cd <REPO_ROOT>\dev\Everheim
$ dotnet build -c Release
```

実出力（末尾。全文は警告(MSB3277, System.Net.Http のバージョン競合— 参照アセンブリ間の
解決不能な間接依存の警告で、`<Private>false</Private>` により出力にコピーされないため実行に影響しない)
を含めて長いため要点のみ抜粋）:

```
  Everheim -> <REPO_ROOT>\dev\Everheim\bin\Release\Everheim.dll

ビルドに成功しました。
    1 個の警告
    0 エラー

経過時間 00:00:00.78
```

### 5.2 exit code の確認

```
$ dotnet build -c Release > /dev/null 2>&1; echo $?
0
```

### 5.3 成果物

```
$ ls -la <REPO_ROOT>\dev\Everheim\bin\Release\Everheim.dll
-rwxr-xr-x 1 <user> 197609 5632 Sep  8 12:29 Everheim.dll
```

- パス: `<REPO_ROOT>\dev\Everheim\bin\Release\Everheim.dll`
- サイズ: **5,632 bytes**
- `bin\Release\` には `Everheim.dll` と `Everheim.pdb` の2つのみ（参照dllは `<Private>false</Private>` の
  ため出力にコピーされていないことを確認済み＝実行時にゲーム本体・BepInEx本体と衝突しない）。

---

## 6. ゲームの更新で参照の dll を差し替えるとき（今の csproj）

> この節は公開版で今の作りに合わせて書き直した。2026-09-08 の時点では、参照の dll を版ごとのスナップショットのフォルダに置き、
> csproj の `<ValheimRefsDir>` をそのフォルダ名に書き換えていた。今の csproj は既定で `lib\valheim`・`lib\bepinex` を見る。

1. ゲームが更新されたら、`valheim_Data\Managed\` から README の「ビルド」に挙げた dll を `lib\valheim\` へ写し直す。
   古い版と比べたいときは別のフォルダに残し、`-p:ValheimRefsDir=<そのフォルダ>` で古い方を指してビルドできる。
2. BepInEx を更新したら、`BepInEx\core\` の dll を `lib\bepinex\` へ写し直す（別の場所を使うなら `-p:BepInExCoreDir=<パス>`）。
3. `dotnet build src/Everheim/Everheim.csproj -c Release` を回す。
   - コンパイルが通っても、差し込み先のメソッドの引数が変わっていると実行時に当たらない。`tools/offline_check/`（ゲームを起動せずに全部の差し込みを当てる）で確かめる。
4. `TargetFramework` は netstandard2.1 のまま。Unity の版が上がったら §2 の手順（netstandard.dll の有無 → 試しのビルド → CS1705 が出るか）を通し直す。

## 7. 詰まった点まとめ（絞らず全部）

| # | 詰まった内容 | 原因 | 対処 |
|---|---|---|---|
| 1 | `TargetFramework=netstandard2.0` で `CS1705`（netstandardバージョン不一致） | dotnet 10 SDKの`NETStandard.Library`(netstandard 2.0.0.0のref)と、Unity 6上のゲームが要求する`netstandard 2.1.0.0`の食い違い | `TargetFramework`を`netstandard2.1`に変更。SDK同梱の`NETStandard.Library.Ref 2.1.0`で解消 |
| 2 | ゲームの`netstandard.dll`実体を直接参照する回避策を試したら`CS0731`（型フォワーダー循環） | SDKの暗黙mscorlib facadeとゲーム実体のnetstandard.dllの型フォワード関係が非対応 | この経路は放棄し、#1の対策（TFM変更）に一本化 |
| 3 | PowerShellの`Register-ObjectEvent`で`ReflectionOnlyAssemblyResolve`を登録しようとして失敗 | 「戻り値が必要なイベントは登録できない」というPowerShell側の制約 | イベントに頼らず、依存アセンブリ（refs全部＋Managed中のnetstandard/mscorlib/System/System.Core）を先に全部`ReflectionOnlyLoadFrom`しておく方式に切り替え |
| 4 | `Player`型を`GetType("Player")`で直接ロードすると`TypeLoadException: Non-abstract, non-.cctor method in an interface.` | Mono/Unity側生成の特殊なインターフェース実装と.NET Framework型ローダーの相性問題 | 型ロードを経由しない`System.Reflection.Metadata`の低レベルAPI（`PEReader`+`MetadataReader`）でメソッド一覧を直接読む使い捨てツールを作成 |
| 5 | `ildasm.exe`をVisual StudioやWindows SDK配下から探したが見つからなかった | 未確認（インストールされていないか別の場所） | 上記#4のSystem.Reflection.Metadata方式で代替。動作に問題なし |
| 6 | `ls -la`等の相対/絶対パスでWindowsパスをそのまま渡すとGit Bashが誤解釈 | Git BashはPOSIXパス期待、`C:\...`はバックスラッシュがエスケープと誤認される | `/c/...`形式のPOSIXパスに書き換えて実行 |

---

## 8. 完了判定（本タスクの契約どおり）

- ビルド成否: **成功**（`dotnet build -c Release` exit code 0）
- dll のフルパス: `<REPO_ROOT>\dev\Everheim\bin\Release\Everheim.dll`（5,632 bytes）
- TargetFramework: `netstandard2.1`（根拠は §2）
- publicize の要否: **不要**（§3、`Player.OnSpawned`が public のため）
- 選んだ Harmony ターゲット: `Player.OnSpawned(bool)` の Postfix（§4、実在確認済み）
