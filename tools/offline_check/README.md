# offline_check — Valheim を起動しない試験（PoC・2026-11-23）

ゲーム同梱の Mono（`MonoBleedingEdge\EmbedRuntime\mono-2.0-bdwgc.dll`）を Python の ctypes で立ち上げ、
その上で Everheim.dll の `[HarmonyPatch]` クラスを全部当て、cfg を読み、値の試験を流す。約5秒。
Valheim・専用サーバー・複製は起動しない。ゲームとプロファイルのファイルは読むだけ（cfg は一時フォルダへ写してから読む）。

```powershell
python tools\offline_check\run.py
```

| 出る行 | 意味 |
|---|---|
| `classes OK=… NG=…` | 差し込みのクラスが当たった数。NG は1行ずつ `NG <クラス>: <理由>` と、最後に理由ごとの件数 |
| `config bind OK=… NG=…` | Plugin.Awake が呼ぶ `Bind(ConfigFile)` を同じ順に呼んだ結果 |
| `LOG Warning/Error …` | Everheim が出した警告とエラー（Transpiler の「〜が 0 か所」など）。`OFFLINE_LOG_ALL=1` で Info も |
| `PASS/FAIL …` | 値の試験（`PatchAll/Checks/*.cs`・並びは `PatchAll/ValueCheck.cs` の `Run`）と、バニラの前提の試験（`PASS VanillaContract …`） |

- 終了コードは NG と FAIL の数の和（0 なら通った）。
- `--first <dir>` で別の版の `assembly_valheim.dll` を先に読ませられる（版が変わったときの当たり先の確認）。
- 理由を追うときは `OFFLINE_TRACE=1`（例外とエラーのスタックを出す）。

## 足した3つ（2026-11-23・DECISIONS を `ぶつかり地図` で Grep）

```powershell
python tools\offline_check\run.py --others          # 他人の mod の差し込みも当て、ぶつかり地図を out\offline_check\conflicts.md へ（約20秒）
python tools\checks\check_cfg_drift.py              # サーバー・本番プロファイル・配った版の cfg を突き合わせる（初回約7秒・2回目から0.2秒）
python tools\offline_check\gate.py --dll <dll>      # 起動の前の関所（verify_build・boot_probe・combat_probe・skill_rec が自分で呼ぶ）
```

- **ぶつかり地図**（`PatchAll/Others.cs`）: 本番プロファイルの plugins の dll を読み、`[HarmonyPatch]` のクラスと、静的コンストラクタの中で `Harmony.Patch` を呼ぶ型（ItemManager など）を当てる。
  Awake などそれ以外で手で当てる分は当てず、地図の末尾に「手で当てる（未対応）」として並べる。印は知らせるだけ（終了コードに入れない）:
  - **読み込み順**（2026-11-23）: 専用サーバーのログ（無ければ本番クライアントのログ）の `Loading [..] (GUID)` から順を取り、Everheim のローダーより先に読まれる mod（MagicPlugin・Backpacks・MagicRevamp・WeaponAdditions・Belts など）は Everheim より先に当てる。組を分けるときは dll を読み込まずに Mono.Cecil で GUID を見る（読み込むと、実物ではまだ無い型が `TypeByName` に見える）。比べるときは `OFFLINE_NO_ORDER=1`。
  - **読み終えた印の台帳** `conflicts_reviewed.tsv`: 列は メソッド・種類・持ち主・差し込み・印・判定・理由。最初の5列が合う印は「読み終え」として MARK に出さず、`map: 新しい印=N` に数えない。新しい印は `out\offline_check\conflicts_new.tsv` に書かれるので、読んだら判定と理由を埋めて台帳へ写す。
  - **Transpiler の重なり**: Everheim と他人の Transpiler が同じメソッドにあるとき、実物の順に1つずつ当てて命令列の変化を数える（地図の末尾の表）。他人のものが何も変えていなければ `TRANS-NOOP` と出し、元の命令列に単独で当てると変わるか（＝前に当たったものに当て先を壊された）も見る。
    知らせが鳴るかの試験: `OFFLINE_FAKE_TRANS=1` を付けると、`Humanoid.EquipItem` に偽物の Transpiler を2本当てる（何も書き換えない Noop・Everheim の後で当て先を失う Lost）。`TRANS-NOOP` が2行出て、集計が「何も変えなかった他人の=2（Everheim の後で外れた=1）」になれば鳴っている（2026-11-23 に確かめた）。
  - `SAME` 同じ種類・同じ優先度で、同じ ref 引数（`__result` など）を書き換えうる別の持ち主（前後は読み込み順で決まる＝P-171 の型）
  - `AFTER` 同じ ref 引数を書き換えうる別の持ち主が、低い優先度＝必ず後に走る
  - `SKIP?` Everheim が Transpiler を当てたメソッドに、別の持ち主の bool を返す前置き（HarmonyX は false でも他の前置き・後置きは止めないので、それらには付けない）
  - `TRANS` Transpiler の重なり
  - 印は「上書きしうる」まで。本当に上書きするか（足し算どうしで害が無いか）は差し込みの中身を読んで決める。
  - `--as-priority <Everheim のクラス名>=<値>` で優先度を読み替えて判定する（負の対照: `StationCap_GetRequiredStationLevel=400` で SAME が 15 件付き、外すと 0 件）。
- **配る値の一覧**（`PatchAll/ServerKeys.cs`・`run.py --server-keys <json>`）: cfg の値を1つずつ揺らし、`ServerConfig.Register` の登録のどれが変わるかで「サーバーが配る値」を決める。
  別の値の分岐の中でだけ読まれる値は「配らない」に落ちうる。
- **関所**（`gate.py`）: offline_check（`--others` つき）が 0 でなければ起動に進まない。飛ばすのは各道具の `--skip-offline`（ps1 は `-SkipOffline`）か `EVERHEIM_SKIP_OFFLINE=1`。
  落ちることを試すときは `OFFLINE_FIRST=<refs\pre1.0_build21981559>` で 1.0 前の本体を先に読ませる（NG 20）。

## 足した4つ（2026-11-23・DECISIONS を `参照の解決の点検` で Grep）

```powershell
python tools\offline_check\refcheck.py                 # A. 参照の解決（Everheim と他人の mod の dll・約6秒）。2＝Everheim に解決しない参照・1＝他人の mod だけ
python tools\checks\check_epicloot_patches.py           # B. EpicLoot のパッチの空振り（EpicLoot.dll に埋め込まれた最初の表に当てる・数秒）。終了コード＝ZERO の数
python tools\checks\check_ja_tokens.py                  # C. Everheim 自身の語（$everheim_*）の訳の欠け（1秒）
python tools\checks\check_cfg_orphans.py                # E. cfg にあるのにコードが読まないキー（約6秒・知らせるだけ。--strict で終了コード）
```

- **A**（`RefCheck/`・Mono.Cecil を Windows の .NET Framework で走らせる。ゲームの Mono は使わない）: 命令の参照・署名・フィールドの型・`[HarmonyPatch(typeof(X), "名前")]` の当たり先を、`--first` → ゲームの Managed → `refs/post1.0_build25185596` → core → plugins の順で解決する。
  負の対照: `--extra backup\replaced_mods_20261118\profile\Smoothbrain-Blacksmithing\Blacksmithing.dll` で V-500 の `PlayerProfile::m_itemCraftStats` が出る。`--first refs\pre1.0_build21981559` で Everheim に 55 件。関所 `gate.py` が Everheim の分で止め、他人の mod の分は知らせるだけ。
- **B**: 🔴 ディスクの `baseconfig/*.json` は EpicLoot が当てた後に書き戻した形なので使わない。EpicLoot 0.15 以降の古い書き方の読み替え（`$.LootTables[…].Drops` → `…LeveledLoot[?(@.Level == 1)].Drops`）を版を見てまねる。
  `--bepinex <複製の BepInEx>` で複製の EpicLoot の版と表で見られる（`_verify`〜`_verify6` は 0.14.13・本番は 0.15.6）。
- **E**: Plugin.Awake から直に呼ばれない Bind（`106_Replace` など）も OrphanedEntries に入るので、キーの名前が dll の文字列に無いもの（NOWHERE）だけを本物として数える。

## 足した5つ（2026-11-27・E2E の前のロジック試験と API 試験・DECISIONS を `ロジック試験と API 試験` で Grep）

順番の決まり: **判断を関数に切り出す → 表と負の対照を書く → 起動しない点検 → E2E**（V-743 では E2E で落ちた原因16件のうち約10件が、起動の前に捕まえられた）。

```powershell
python tools\offline_check\netcheck.py               # ③ RPC の名前と型・ZDO の鍵の入れ物（数秒）。終了コード＝Everheim が関わる新しい食い違いの数
python tools\offline_check\netcheck.py --selftest    # 負の対照（わざと食い違いを入れた dll を足し、拾うべき11件を拾い、正しい形の6件を拾わない）
python tools\checks\check_e2e_input_lint.py           # ⑤ 台本の入力の知らせの負の対照と、今の台本の全部
```

- **古い dll で測らない**（`run.py`・`refcheck.py`・`netcheck.py`）: 測る dll がこのチェックアウトの `dev\Everheim` のビルドの出力なら、`.cs`・csproj・csproj が取り込むファイルのどれかが dll より新しいとき `dotnet build` で作り直す。
  作り直せない（別のチェックアウトの dll など）ときは「dll が古い」で止める（`run.py` は終了コード 3・`refcheck.py` は 13・`netcheck.py` は 103）。古いまま測るなら `run.py --allow-stale`。ビルドの出力でない dll（`--dll` で渡した写し）は比べない。
  2026-11-27 まではここが穴で、別のチェックアウトや前日の dll を黙って測りえた。
- **③ RPC と ZDO の約束**（`NetCheck/`・`netcheck.py`）: Everheim と、バニラ（`assembly_valheim`）・本番プロファイルの他人の mod を読み、呼ぶ側（`InvokeRoutedRPC`・`ZNetView.InvokeRPC`・`ZRpc.Invoke`・`ZDO.Set`）と受ける側（`Register<T…>`・`ZDO.Get*`）を突き合わせる。
  - 印: `NET 呼ぶ先なし`（登録が無い名前を呼ぶ）／`NET 型が合わない`（送る箱の型と `Register<T…>` の型）／`NET 入れ物が違う`（ZDO の鍵を書く入れ物と読む入れ物。bool は int の入れ物、ZDOID は long 2つ＝ilspycmd で確かめた）／`INFO 呼ばれない`・`INFO 書く所が無い`／`NET-OK` 台帳で読み終え／`NET-VANILLA` バニラだけ。
  - 名前は文字の定数・`$"前{n}"`（「前…」と出す）・`GetStableHashCode` の static readonly・単一の代入のローカル・名前をそのまま渡す中継の関数（3段まで）から引く。引けない呼び出し（今は Everheim に16件。名前を文字でない物から組み立てる所）は数えず、`NETCHECK_UNRESOLVED=1` で一覧が出る。ここは拾えない。
  - Everheim の dll が読めない・読み取りが途中で落ちたときは、食い違いの数に関わらず終了コード 104（測り切れていないのに 0 で通らないように・2026-11-27）。
  - 台帳 `netcheck_reviewed.tsv`（列は 種類・名前空間・名前・判定・理由。最初の3列が合えば読み終え）。新しい食い違いは `out\offline_check\netcheck_new.tsv` に出るので、読んだら判定と理由を埋めて台帳へ写す。他の mod だけの食い違いは `NETCHECK_ALL=1` で出す。
  - バニラの前提（`CONTRACT PASS/FAIL`）: 弾（Projectile）の当たる層に Default が入る・弾はトリガーにも当たる・当たりの表に Ignore Raycast が名前で入らない、を IL から確かめる。`NETCHECK_INVERT=1` で期待を逆にすると全部落ちる（selftest が見る）。
  - Everheim の規則 `トリガーの層を決めていない`: `isTrigger = true` にする前に `gameObject.layer` を決めていないコライダー（V-743 のタールの型＝Default の層のトリガーに弾が当たる）。
  - 関所（`gate.py`）では知らせるだけ（止めない）。今の master で誤検出 0 を確かめたが、止める側へ移すのは親の敵対性評価で指摘を片づけた後（2026-11-27・[V-766追記]）。`NETCHECK_EXTRA_TARGET=<NetCheck\Fixture の dll>` で関所に知らせが出ることを確かめられる。
- **④ バニラの振る舞いの前提**（`PatchAll/VanillaContract.cs`・`run.py` の中で流れる）: `Inventory.AddItem(item, n, x, y)`（private）は写しを置いて元を減らす・`AddItem(item, Vector2i)` は同じ物を置く／HarmonyX の前置き・後始末（Finalizer）・後置きは、どれも当てた順ではなく優先度の高い順（後始末は逆順にならない）／`ZRpc.Serialize` は int を4バイトで書き、列挙（`ZNet.ConnectionStatus`）は書かない（int の口へ送ると0バイトで壊れる）。
  負の対照: `OFFLINE_CONTRACT_INVERT=1` で期待を逆にすると7件とも FAIL になる。集計は `vanilla contract PASS=… FAIL=…` の行で、知らせるだけ（値の PASS・FAIL と run.py の終了コードには入れない・敵対性評価の後で決める・[V-766追記]）。他人の mod が当てたメソッドは `SKIP VanillaContract`（`--others` の回）。Everheim 自身の差し込みは当たった後で呼ぶので（AddItem には MagicAccess・ReplaceBlacksmithing・ReplaceCooking が当てる）、純粋なバニラではない。出る行の末尾に当たっている本数を書く。
- **⑤ 台本の入力の知らせ**（`tools\ui_shot.py` の `lint_input`・止めない）: 台本の `press`・`tap` は TestInput にしか入らず、ゲーム本体（ZInput）には届かない。Everheim が TestInput から読むキー（ホイールのキー・呪文書のキーの設定・ホイールを開いている間だけの Mouse0／Mouse1）を C# から引き、それ以外のキーと、ホイールを開かずに押した Mouse0／Mouse1 を知らせる。
  `ui_shot.py --lint`（全部の場面）・`--scene <名> --lint`・起動の前に出る。`check_e2e_input_lint.py` の負の対照は V-743 の直す前の `bare_cast_motion`（git の 8acd270b）。読み終えた知らせはそのファイルの `KNOWN`。

### 値の試験の足し方

スキル `valheim-logic-api-test`（書く順・抜けの一覧・偽物の作り方と罠・型ごとの見本・わざと壊す道具）。2026-11-30 にここの5行から移した。

## 中身

| ファイル | 役目 |
|---|---|
| `monohost.py` | Mono を立ち上げて exe を走らせるホスト（`mono_set_assemblies_path` でゲームの Managed を指す） |
| `run.py` | dll がソースより古ければ作り直す → PatchAll のビルド（ソースが新しければ）→ cfg を一時フォルダへ写す → ホストを呼ぶ |
| `PatchAll/Program.cs` | 差し込みを1クラスずつ当てて数える |
| `PatchAll/UnityStubs.cs` | Unity の内部呼び出し（icall）約9800件を「何もせず 0 を返す」代役で登録する |
| `PatchAll/Logs.cs` | BepInEx のロガーを Awake を通さずに用意する |
| `PatchAll/ValueCheck.cs` | 値の試験の土台（cfg の読み込み・偽の GameObject・`Game.instance` の代役・`Expect`）と、試験を流す順（`Run`） |
| `PatchAll/Checks/*.cs` | 値の試験を機能ごとに1ファイル（`static partial class ValueCheck`） |
| `PatchAll/VanillaContract.cs` | バニラと HarmonyX の振る舞いの前提を Mono の上で確かめる試験 |
| `NetCheck/`・`netcheck.py`・`netcheck_reviewed.tsv` | RPC と ZDO の約束の点検（Mono.Cecil を .NET Framework で）・負の対照の dll（`NetCheck/Fixture`）・読み終えの台帳 |

## 拾えるもの・拾えないもの

- 拾える: 差し込み先が無い・署名が変わった（1.0 前の本体に当てると 22 クラスが理由つきで落ちる）・Transpiler が当たり先を見つけられない（警告）・cfg の読み込みで落ちる・自分のコードの計算が違う。
- 拾えない: 他の処理や他人の mod が後から値を戻す・Unity が動かないと起きないこと（物理・アニメ・Transform・時間・ネットワーク）。icall の代役は 0 を返すだけなので、Unity の値に頼る計算は値の試験に使えない。
- 段で言えば C（当たった）を数秒で出す道具。`boot_probe`・`combat_probe`・`skill_rec` の代わりにはならず、その前に回す段。
