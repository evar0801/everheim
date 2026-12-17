# verify_boot.ps1 — 使い捨てサーバーを起動して、必要な行が出たら即止めて、自動検査までやる。
#
# 🔴 なぜ作ったか（作者の逐語）:
#   「確認テストめっちゃだるい。ロード長いし。確認する項目覚えきれないし。」
#
# 🔴 「ロードが長い」の実態（2026-09-13 実測）:
#   ログのタイムスタンプを追うと、最初の Unity ログから ZNetScene.Awake まで **約40秒**。
#   それまで固定で 245 秒待っていた。**待ち時間の大半は空待ちだった。**
#   ⇒ このスクリプトは**目印の行が出た瞬間に止める**ので、待ちが実測の長さまで縮む。
#
# 使い方:
#   powershell -File tools\verify_boot.ps1
#   powershell -File tools\verify_boot.ps1 -Probe gd_king,SeekerQueen   # モーション在庫も採る
#   powershell -File tools\verify_boot.ps1 -Forge gd_king               # モーション自作の可否テスト
#   powershell -File tools\verify_boot.ps1 -KeepAlive                   # 止めずに残す（ゲームから繋ぐとき）
#   powershell -File tools\verify_boot.ps1 -Slot 2                      # 2つ目の複製（_verify2・port 2480）で並べて起動する
#
# 🔴 サーバーは -public 0 / port 2470 / -savedir _verify\savedir。
#    -Slot N（2以上）のときは _verify<N>\server・_verify<N>\savedir・port 2470+(N-1)*10。
#    複製は1つしか無いと、別のセッションが使っている間ずっと待つことになる（2026-10-21）。
#    2つ目は _verify を丸ごと写して作る（ワールドは VerifyWorld だけ）。
#    既存ワールド（worlds_local）には一切触らない。

# 🔴 待ちの決まり（2026-11-10 に総時間の上限から替えた・DECISIONS を `ログが止まった時間` で Grep）:
#   起動にかかる時間は日によって 150〜440 秒と大きく揺れる（複製を並べて回すと遅くなる）。総時間の上限 300 秒は短すぎて
#   途中で切れ、呼ぶ側は毎回 -TimeoutSec 420/480/600 を書いていた。逆に失敗したときは、その上限まで空待ちしていた。
#   今の抜け方は次の5つ。どれも「待ち切る」より先に効く。
#     ① 目印が出た（成功）
#     ② サーバーのプロセスが自分で終わった
#     ③ 失敗の印が出た（-FailMarker と環境変数 VERIFY_BOOT_FAIL。日本語は引数で渡すと 5.1 で化けるので環境変数で渡す）
#     ④ 起動の途中で、ログが -StallSec 秒伸びなかった（固まった）
#     ⑤ 起動し終わってから -AfterBootSec 秒たっても目印が出ない（起動の後に出る目印＝検査の終わりの印などのとき）
#   -TimeoutSec は最後の安全柵（0＝自動＝900＋AfterBootSec）。値を渡せば今までどおり総時間でも切る。
#   終了コード（-NoCheck のとき）: 0 目印に到達 / 2 失敗の印 / 3 固まった・時間切れ・プロセスが先に終わった

[CmdletBinding()]
param(
    [string]   $Marker    = 'Loading: Done. Total seconds',   # 🔴 'Loading: Done' だけだと起動直後の「Loading: Done, Total time」に先に当たる   # 🔴 'Zonesystem Start' だと Everheim の ZoneSystem.Start Postfix（GlobalKeys 配布）より先に止めてしまい、配布の行が出ない（2026-09-13 実測）
    [int]      $TimeoutSec = 0,     # 0＝自動（900＋AfterBootSec）。最後の安全柵で、ふつうは ①〜⑤ が先に効く
    [int]      $StallSec   = 0,     # 0＝既定（下の $defaultStall）。起動の途中でログがこの秒数伸びなければ固まったとみなす
    [int]      $AfterBootSec = 120, # 起動し終わってから目印を待つ秒数。自己検査の合計・Scatter の印は起動の完了から 10〜32 秒（2026-11-10 に過去のログ15本で測った）。長く戦わせる検査は自分で渡す
    [string[]] $FailMarker = @(),   # 出たらすぐ止める行（正規表現・英字）。日本語は環境変数 VERIFY_BOOT_FAIL（1行1つ）で
    [string[]] $Probe     = @(),
    [string]   $Forge     = '',
    [string]   $Triggers  = '',   # 🔴 空きトリガーが本物か測る。例 'GoblinKing:punch,throw; SeekerQueen:attack_slash4'
    [int]      $Warmup    = 0,    # 測る前に何も引かずに進めるフレーム数（ボーンマスは 30。最初のステートが伏せた姿勢のため）。毎回書くので前回の値は残らない
    [int]      $Frames    = 40,   # 測るフレーム数（PlayFrames・5〜300）。技の全体を測るなら技の長さ＋遷移ぶん（ボーンマスの遅いひっかきは 120）。毎回書く
    [switch]   $Wake,             # 眠り → 起き上がり → 歩き の流れも測る（PlayWake。sleeping を持つ相手だけ）。毎回書く
    [switch]   $KeepAlive,
    [switch]   $NoCheck,
    [ValidateRange(1, 9)]
    [int]      $Slot      = 1
)

$ErrorActionPreference = 'Stop'
$root   = Split-Path -Parent $PSScriptRoot
$slotDir = if ($Slot -eq 1) { 'docs\research\_verify' } else { "docs\research\_verify$Slot" }
$port   = 2470 + ($Slot - 1) * 10
$name   = if ($Slot -eq 1) { 'EverheimVerify' } else { "EverheimVerify$Slot" }
$server = Join-Path $root "$slotDir\server"
$exe    = Join-Path $server 'valheim_server.exe'
$log    = Join-Path $server 'BepInEx\LogOutput.log'
$cfg    = Join-Path $server 'BepInEx\config\evar.everheim.cfg'

if (-not (Test-Path $exe)) { Write-Error "検証サーバーが無い: $exe"; exit 1 }

# --- 🔴 すでに動いていないか機械的に確認する（人の「止めた」を鵜呑みにしない）---
# 🔴 スレッド0の抜け殻（止まったサーバーの子）は数えない（[V-274追記]・2026-10-14 実測 PID 54880）
#    見るのはこの複製の valheim_server だけ（別の番号の複製・専用サーバーは同時に動いていてよい）。
$running = Get-Process valheim_server -ErrorAction SilentlyContinue | Where-Object { $_.Threads.Count -gt 0 -and $_.Path -and $_.Path.StartsWith($server, [StringComparison]::OrdinalIgnoreCase) }
if ($running) {
    Write-Host "🔴 valheim_server がすでに動いている (PID $($running.Id -join ', '))。止めてから実行してください。" -ForegroundColor Red
    # 🔴 空くまで待って起動し直す往復を減らすため、今すぐ使える台を出す（台ごとに置いてある dll・技のファイルが違うことがあるので、勝手には移らない）
    $free = foreach ($n in 1..9) {
        $d = if ($n -eq 1) { 'docs\research\_verify' } else { "docs\research\_verify$n" }
        $s = Join-Path $root "$d\server"
        if (-not (Test-Path (Join-Path $s 'valheim_server.exe'))) { continue }
        $busy = Get-Process valheim_server -ErrorAction SilentlyContinue | Where-Object { $_.Threads.Count -gt 0 -and $_.Path -and $_.Path.StartsWith($s + '\', [StringComparison]::OrdinalIgnoreCase) }
        if (-not $busy) { $n }
    }
    if ($free) { Write-Host ("   今すぐ使える台: -Slot {0}（中身が同じかは自分で確かめる）" -f ($free -join ' / -Slot ')) -ForegroundColor Yellow }
    exit 1
}

# --- config を今回の目的に合わせる ---
function Set-Cfg([string]$key, [string]$value, [string]$section = '') {
    if (-not (Test-Path $cfg)) { return }
    $t = Get-Content $cfg -Raw -Encoding UTF8
    if ($t -match "(?m)^$key = .*$") {
        $t = $t -replace "(?m)^$key = .*$", "$key = $value"
    } elseif ($section -and $t -match "(?m)^\[$section\]") {
        # 🔴 まだ一度も書き出されていない新しいキーは、行が無いので置換では入らない。
        #    セクション見出しの直後へ差し込む。
        $t = $t -replace "(?m)^(\[$section\])", "`$1`r`n`r`n$key = $value"
    } else { return }
    Set-Content $cfg $t -Encoding UTF8 -NoNewline
}
Set-Cfg 'ProbeCreatures' ($Probe -join ',')
Set-Cfg 'ProbeTriggers' $Triggers '52_MotionForge'
Set-Cfg 'PlayWarmupFrames' $Warmup '52_MotionForge'
Set-Cfg 'PlayFrames' $Frames '52_MotionForge'
Set-Cfg 'PlayWake' ($(if ($Wake) { 'true' } else { 'false' })) '52_MotionForge'
if ($Forge) { Set-Cfg 'SelfTest' 'true';  Set-Cfg 'Target' $Forge }
else        { Set-Cfg 'SelfTest' 'false' }

# --- 前回のログを退避して消す（前回の行を今回の結果と誤認しないため）---
#   🔴 退避先は複製の中（gitignore 済み）。以前は git 管理の tools\checks\fixtures\boot_prev.log へ
#      書いていて、流すたびに作業ツリーが汚れていた（[V-215] で手で戻した）。
#      fixtures\boot_prev.log は 09-22 の検体として固定し、ここからは書かない。
if (Test-Path $log) {
    $keep = Join-Path $server 'BepInEx\LogOutput.prev.log'
    Copy-Item $log $keep -Force -ErrorAction SilentlyContinue
    Remove-Item $log -Force
}

# 使い捨ての試験サーバーのパスワード。環境変数が無ければその場の乱数（公開版で決め打ちをやめた）
$verifyPass = if ($env:EVERHEIM_VERIFY_PASSWORD) { $env:EVERHEIM_VERIFY_PASSWORD } else { -join ((48..57) + (97..122) | Get-Random -Count 12 | ForEach-Object { [char]$_ }) }

$args = @(
    '-nographics','-batchmode','-name',$name,'-port',"$port",
    '-world','VerifyWorld','-password',$verifyPass,
    '-savedir', (Join-Path $root "$slotDir\savedir"),
    '-public','0'
)

# --- 待ちの上限（根拠は冒頭の「待ちの決まり」と DECISIONS）---
$defaultStall = 120   # 2026-11-10 の実測で、起動の途中でログが伸びなかった最長は 20 秒（1秒ごとに大きさを記録・DECISIONS を `ログが止まった時間` で Grep）。遅い日（並べて回すと 2.4 倍）を見込んでも約 50 秒なので、余裕を持たせて 120
if ($StallSec -le 0) { $StallSec = $defaultStall }
if ($TimeoutSec -le 0) { $TimeoutSec = 900 + $AfterBootSec }
$fails = @($FailMarker | Where-Object { $_ })
if ($env:VERIFY_BOOT_FAIL) { $fails += @($env:VERIFY_BOOT_FAIL -split "`r?`n" | Where-Object { $_.Trim() }) }

Write-Host ("起動中… 目印「{0}」が出たら止めます（ログが {1}s 伸びなければ固まったとみなす・起動の後は {2}s まで・安全柵 {3}s・失敗の印 {4} 件）" -f $Marker, $StallSec, $AfterBootSec, $TimeoutSec, $fails.Count) -ForegroundColor Cyan
$sw = [Diagnostics.Stopwatch]::StartNew()
$proc = Start-Process $exe -ArgumentList $args -PassThru -WindowStyle Hidden -WorkingDirectory $server

# --- 🔴 固定秒で待たない。目印が出たら即止める ---
#   🔴 既定の目印（新規生成の完了）は、-KeepAlive の間に保存されたワールドでは出ない。
#      目印を指定していないときは、保存済みのワールド（save number 1 以上）を読んだあとの
#      'Opened Steam server' でも止める（everheim_check.py の起動の完走と同じ見方・[V-187] のレビュー指摘の直し）。
$savedWorldDone = '(?s)ZNet\.LoadWorld: [^\r\n]*, save number [1-9][0-9]*.*Opened Steam server'
$bootDoneRe = 'Loading: Done\. Total seconds|' + $savedWorldDone
$useSavedWorldDone = -not $PSBoundParameters.ContainsKey('Marker')
$hit = $false
$why = 'timeout'
$lastLen = -1; $lastGrow = 0.0; $bootAt = $null
while ($sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
    Start-Sleep -Milliseconds 1500
    $now = $sw.Elapsed.TotalSeconds
    if ($proc.HasExited) { Write-Host "サーバーが自分で終了した。" -ForegroundColor Yellow; $why = 'exited'; break }
    if ($null -ne $bootAt -and ($now - $bootAt) -ge $AfterBootSec) { $why = 'afterboot'; break }
    $len = if (Test-Path $log) { (Get-Item $log).Length } else { 0 }
    if ($len -eq $lastLen) {
        # ログが伸びていない＝新しい行は無いので読み直さない。起動の途中なら固まりを数える
        if ($null -eq $bootAt -and ($now - $lastGrow) -ge $StallSec) {
            Write-Host ("🔴 起動の途中でログが {0:0} 秒伸びていない（固まった）。打ち切ります。" -f ($now - $lastGrow)) -ForegroundColor Red
            $why = 'stall'; break
        }
        continue
    }
    $lastLen = $len; $lastGrow = $now
    if ($len -eq 0) { continue }
    try { $t = Get-Content $log -Raw -Encoding UTF8 -ErrorAction Stop } catch { $lastLen = -1; continue }
    if ($t -match [regex]::Escape($Marker)) { $hit = $true; break }
    if ($useSavedWorldDone -and $t -match $savedWorldDone) {
        Write-Host "保存済みのワールドを読んだので、'Opened Steam server' を起動の完走とみなします。" -ForegroundColor Cyan
        $hit = $true; break
    }
    $failHit = $null
    foreach ($f in $fails) { $m = [regex]::Match($t, "(?m)^.*(?:$f).*$"); if ($m.Success) { $failHit = $m.Value.Trim(); break } }
    if ($failHit) { Write-Host "🔴 失敗の印が出た: $failHit" -ForegroundColor Red; $why = 'fail'; break }
    if ($null -eq $bootAt -and $t -match $bootDoneRe) {
        $bootAt = $now
        Write-Host ("  起動し終わった（{0:0.0} 秒）。目印をあと {1}s まで待ちます。" -f $now, $AfterBootSec) -ForegroundColor Cyan
    }
}
$sw.Stop()

if ($hit) { Write-Host ("✅ 目印に到達: {0:0.0} 秒" -f $sw.Elapsed.TotalSeconds) -ForegroundColor Green }
else {
    $msg = @{ timeout = '安全柵の時間切れ'; exited = 'サーバーが先に終わった'; stall = 'ログが止まった'; fail = '失敗の印'; afterboot = "起動の後 ${AfterBootSec}s たっても目印が出ない" }[$why]
    Write-Host ("⚠ 目印が出ないまま {0:0.0} 秒で打ち切り（{1}）" -f $sw.Elapsed.TotalSeconds, $msg) -ForegroundColor Yellow
}

if ($KeepAlive) {
    Write-Host "🔴 -KeepAlive なのでサーバーは動かしたままにします (PID $($proc.Id))。" -ForegroundColor Cyan
    Write-Host "   止めるとき: Stop-Process -Id $($proc.Id) -Force"
} else {
    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
    Write-Host "サーバーを止めました。"
}

if ($NoCheck) { if ($hit) { exit 0 } elseif ($why -eq 'fail') { exit 2 } else { exit 3 } }
if (-not (Test-Path $log)) { Write-Host "ログが無いので検査できません。" -ForegroundColor Red; exit 1 }

# --- 自動検査（🔴 ここが「項目を覚えきれない」への答え）---
Write-Host ""
& python (Join-Path $root 'tools\everheim_check.py') $log
exit $LASTEXITCODE
