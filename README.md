# Everheim

Valheim 1.0 を友人と専用サーバーで遊ぶために作った、自作の mod です。
既存の mod はそのまま使い、その上で「バランスの調整」「ボスとプレイヤーの技と動き」「サーバーの運用」を足しています。

- 言語: C#（BepInEx 5 + HarmonyX のプラグイン・netstandard2.1）、Python（試験の道具）
- Unity: プレイヤーとボスのモーション（人型の AnimationClip）を Unity 6 の Editor で作り、AssetBundle にしてゲームへ読み込む
- 期間: 2026-09-08 〜 2026-12-11（コードの最後の変更）
- 遊んだ人: 作者と Discord の友人たち（専用サーバー 1台）

[![長老が両腕を振りかぶり、地面へ叩きつける](https://raw.githubusercontent.com/evar0801/evar0801.github.io/main/img/everheim-readme.gif)](https://evar0801.github.io/#game)

技の動き18本とゲームの中の録画（83秒）は [ポートフォリオ](https://evar0801.github.io/#game) にあります。体の見た目は Valheim（Iron Gate AB）のものです。

## 作り方（だれが何をしたか）

**コードは AI（Claude Code）が書きました。** 作者は次のことを決め、確かめました。

- 何を作るか（遊んでいて気づいたこと・友人からの報告から、足す物と直す物を選ぶ）
- どう確かめるか（起動しない試験・使い捨てのサーバーでの試験・ゲームの中での確認の、どれで何を見るか）
- 結果を見てどう直すか（ログ・録画・数値を見て、合否と次の直し方を決める）
- 技の動き（紹介の18本のうち17本は、作者が動きを言葉で決め、AI に Unity を操作させて組み、良し悪しを作者が判断した。姿勢から作者が作ったのはロングソードの構え（`unity/poses/kamae.json`）1本）

コメントにある「作者の言葉」は、その時に作者が出した依頼をそのまま残したものです（友人の名前は 友人A〜H に置き換えています）。

## 規模

この写しのファイルを数えた値です。

| 部分 | 中身 | コードのファイル | 行 |
|---|---|---|---|
| `src/Everheim/` | mod 本体（C#） | 386 | 143,233 |
| `src/Everheim.Loader/` | 本体を署名つきで更新するローダー（C#） | 14 | 3,671 |
| `src/Everheim.Preloader/` | 読み込みの前に当てる小さな手当て（C#） | 3 | 942 |
| `src/RkBridge/` | サーバーの自動復旧の道具へ、必要な行だけを渡すサーバー用 mod（C#） | 2 | 849 |
| `src/Shared/` | 地域の計算（`THIRD_PARTY_NOTICES.md` を参照）（C#） | 1 | 468 |
| `unity/` | モーションを作る Unity の Editor の道具と姿勢の表（C#） | 23 | 6,105 |
| `tools/` | 試験の道具（C# 82・Python 17） | 99 | 11,482 |
| `data/` | EpicLoot（別の mod）の調整パッチ 20 本と、装備の表 2 枚 | 22 | — |

- C# の合計は 511 ファイル・163,292 行。`[HarmonyPatch(` の数は `src/` で 1,166。
- 非公開の元のリポジトリでは、`src/Everheim/` にあたるフォルダのコミットが 910 回あります（この公開用の写しは履歴を持ちません）。

## 何をする mod か

| 分野 | 主な中身（ファイルの例） |
|---|---|
| ボス | ボスごとの新しい技と連携（`BossModerMoves.cs`・`BossQueenMoves.cs`・`BossFaderMoves.cs`）、群れで襲う（`ModerRaid.cs`） |
| プレイヤーの技 | 回避（`Backstep.cs`・`DodgeChoice.cs`）、兜割（`KabutoWari.cs`）、挑発（`Taunt.cs`）、魔法の溜め（`MagicCharge.cs`） |
| 自作の動き | Unity で作った動きを dll から読み、攻撃の動きを差し替える（`PlayerMotion.cs`・`MotionPack.cs`） |
| ダンジョン | 層を重ねて深くする（`DungeonGrow.cs`）、詰まった人を助け出す（`DungeonUnstuck.cs`） |
| バイオーム・装備 | 極北の寒さ（`DeepNorthWarmth.cs`）、装備の強さの上限を自動で揃える（`AutoCaps.cs`） |
| サーバーと同期 | サーバーの設定を全員に配って同じ決まりで動かす（`ServerConfig.cs`）、配るデータを dll に入れて起動時に書き出す（`DataInstaller.cs`） |
| 不具合の調べ | 持ち物が巻き戻ったときに控えから戻す（`CharGuard.cs`）、重い場所の様子をサーバーのログへ送る（`FpsReport.cs`） |
| 試験と診断 | 戦闘の記録（`CombatProbe.cs`）、技の録画（`SkillRecorder.cs`） |

## サーバーまわり

- **設定の同期**: サーバーの cfg の値を接続した全員へ送り、全員の端末が同じ値で動く（`src/Everheim/ServerConfig.cs`）。
- **本体の更新**: ローダーがサーバーから新しい版を受け取り、RSA（SHA-256）の署名を確かめて置き、ゲームの再起動で新しい版を読む。設定だけが変わった版は、その場で設定ファイルを書き換える（`src/Everheim.Loader/LoaderPlugin.cs`・`Release.cs`）。メインメニューに戻ったときに差し替える仕組み（`Swap.cs`）も作ったが、古い版の「済み」の印だけが引き継がれて設定が空のまま動く不具合が出たので、2026-11-21 から再起動で効かせる形にしている。
- **自動復旧との連携**: バニラの専用サーバーのログには人数しか出ないので、自動復旧の道具が読みたい行だけを決まった形で出す（`src/RkBridge/RkBridge.cs`）。

## Unity でのモーション制作の流れ

```
姿勢の表（JSON）            unity/specs/*_spec.json ・ unity/poses/kamae.json
   │  時刻ごとの右手の位置・刃の向き・腰の回り・沈み
   ▼
Unity 6 の Editor（バッチモード）   unity/Editor/KeyPlayerMotions.cs
   │  人型の人形の腕と脚を IK で合わせ、人型の筋肉の曲線（HumanPose）として .anim に焼く
   ▼
AssetBundle（.bundle）＋ 動きの設定（.pmotion）   src/Everheim/PlayerMotions/*.pmotion
   │  当たる時刻・次の段へつなぐ時刻・剣の軌跡の出る時刻
   ▼
dll に埋め込み、ゲームの中で読む   src/Everheim/PlayerMotion.cs
      AnimatorOverrideController で攻撃の動きを自作のクリップへ差し替える
```

- 紹介の18本のうち17本は、作者が動きを言葉で決め、AI に Unity を操作させて組み、良し悪しを作者が判断しました。姿勢から作者が作ったのはロングソードの構え（`unity/poses/kamae.json`）1本で、足先から頭までつまんで姿勢を作る Editor の窓（`unity/Editor/PlayerPoseTool.cs`）を使いました。
- 挑発・跳び退き・素手の詠唱・魔法の溜め（`unity/specs/`）と兜割（`unity/poses/kabutowari_build.cs`）は、作者が決めた動きを、AI が時刻ごとの姿勢として打ちました。
- 長老（ボス）の叩きつけは、作者が言葉で伝えた動きを AI が組み、作者が動きの GIF を見て直しを決めました（ボスの骨の名前を持つクリップなので、この公開版には入れていません）。
- 見本の動画から姿勢を読み取る道（`tools/mocap/`・MediaPipe）と、読み取った動きをゲームの体に当てる道（`unity/Editor/MocapRetarget.cs`）も作りました。

## 試験

ゲームを起動して目で確かめるのは遅いので、合否を機械で出す道具を作りました。

| 道具 | 何をするか |
|---|---|
| `tools/offline_check/` | ゲームを起動せず、ゲーム同梱の Mono の上で Harmony の差し込みを全部当て、設定を読み、値の試験を流す（`PatchAll/Checks/` に 72 本） |
| `tools/verify_boot.ps1` | 使い捨ての専用サーバーを起動し、mod が読み込まれたかをログで判定する |
| `tools/everheim_check.py` | 起動ログを表で決めた項目ごとに PASS / FAIL / SKIP で判定する |
| `tools/combat_probe.py` | 使い捨てのサーバーでボスと的を戦わせ、技が出たか・当たったか・どこまで飛んだかをログから判定する |

`tools/offline_check/` が読む「読み終えた印の台帳」（`conflicts_reviewed.tsv`・`netcheck_reviewed.tsv`）は、他の mod の名前と作者の判断を含むので入れていません。無いときは、全部の印が新しい印として出ます（試験は動きます）。

## ビルド

ゲームと BepInEx の dll はこのリポジトリに入っていません。自分の手元から写してください。

1. .NET SDK（作者は 10.0 で組んだ）
2. `lib/valheim/` に、Valheim の `valheim_Data/Managed/` から `assembly_valheim.dll`・`assembly_utils.dll`・`assembly_guiutils.dll`・`Splatform.dll`・`SoftReferenceableAssets.dll`・`Unity.TextMeshPro.dll`・`UnityEngine*.dll` を写す
3. `lib/bepinex/` に、BepInEx 5.4.23 の `BepInEx/core/` から `BepInEx.dll`・`0Harmony.dll`・`MonoMod.Utils.dll`・`Mono.Cecil.dll` を写す
4. `dotnet build src/Everheim/Everheim.csproj -c Release`

置き場を変えるときは `-p:ValheimRefsDir=<パス>` と `-p:BepInExCoreDir=<パス>` で上書きできます。
TargetFramework を netstandard2.1 にした理由は `src/BUILD_NOTES.md` にあります。

Unity の道具（`unity/Editor/`）を動かすには、Unity 6000.0 のプロジェクトの `Assets/Editor/` に写し、人型の人形のモデル（KayKit Character Animations の `Rig_Medium_CombatMelee.fbx`。CC0。このリポジトリには入っていない）を `Assets/EverheimMotions/Player/` に置きます。

`tools/` の道具の中には、作者の手元の置き場を前提にした所があり、その場所は `<REPO_ROOT>` などの印に置き換えてあります。

## 公開版で外したもの

| 外した物 | 理由 |
|---|---|
| ゲームの dll・逆コンパイルしたコード・ゲームから取り出したモデルやリグ | Iron Gate の著作物のため。ゲームの体に合わせるための骨の名前・アニメーターの状態の名前は、コードの中に書いてある（`THIRD_PARTY_NOTICES.md`） |
| 動きの AssetBundle（`.bundle`）・`.anim` のクリップ・取り込んだモーションの素材（`.fbx`・Mixamo の動き） | ゲームの骨組みや他者の素材を含みうるため。`.pmotion`（設定）と姿勢の表は入れている |
| 他の mod の説明文（英文）を鍵に持つ訳（`EpicLootJa.cs`・`EpicLootJaTips.cs`・`CompendiumJa.cs`・`KeenCombatJa.cs`） | 他の mod の文章のため。文になっている英文の項目を外した。設定の名前や技の名前のような短い語と、その訳の組は残している |
| 他の mod の日本語訳のデータ・他の mod のフォーク | 他の mod の著作物で、ライセンスを確かめていないため |
| 友人の名前・キャラ名・サーバーの接続先と設定、ログ、本番のワールドの値を使う試験（`DvergrMarketCheck`） | 友人の情報のため |
| 設計と判断の記録（非公開の文書）・作者の環境に結びついた道具 | 友人とのやり取りを含むため（下の「コメントが指す非公開の記録」） |

## コメントが指す非公開の記録

コードのコメントには、作者の非公開の設計の記録を指す書き方が残っています。**指している先は、このリポジトリには入っていません。** 開いて読める物ではなく、いつ・なぜそう決めたかの目印として残しています。

| コメントの書き方 | 指している物 |
|---|---|
| `[V-123]`・`[V-123追記]` | 判断の記録の番号 |
| `DECISIONS.md:8697`・`DECISIONS を「〜」で Grep` | 判断の記録の行・探し方 |
| `HANDOFF`・`PENDING` | 作業の引き継ぎと、反映待ちの控え |
| `docs/design/…`・`docs/research/…`・`docs/knowledge/…`・`docs/帯/…` | 設計の文書・調べた記録 |
| `dev/Everheim/…`・`refs/…` | 元のリポジトリでの置き場（この写しの `src/Everheim/` にあたる）と、ゲームの dll の置き場 |
| `作者の決まり`・`CLAUDE.md` | 作者が AI に渡している作業の決まり |
| `tools/…` のうち、この写しの `tools/` に無い物（`tools/release.py`・`tools/skill_rec.py` など） | 作者の手元の道具（作者の環境に結びつくので入れていない） |

## 他の mod の作り直しについて

Valheim 1.0 で動かなくなった・配布が止まった他の作者の mod のうち、遊ぶのに要る物は、Everheim の中で作り直しました（`src/Everheim/Replace*.cs`）。
元の dll は挙動を調べるために読みましたが、この公開版に元の mod のコードやデータは入っていません。どの mod を作り直したかは `THIRD_PARTY_NOTICES.md` にあります。
元の mod が入っているときは、作り直した側は動きません。

## ライセンス

MIT（`LICENSE`）。他の作者の物は `THIRD_PARTY_NOTICES.md` にあります。
Valheim は Iron Gate AB の商標です。この mod は Iron Gate と関係ありません。
