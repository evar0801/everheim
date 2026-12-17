# -*- coding: utf-8 -*-
"""ボスの技を、複製の専用サーバーの中で的と戦わせて確かめる（人が画面を見なくてよい）。

使い方（元のリポジトリ の本体で）:
  python tools/combat_probe.py --watch Everheim_elder_airgrab --motion docs/research/motion_air_grab/elder_airgrab.motion

何をするか（1コマンドで、最後は必ず元へ戻す）:
  1. 複製（docs/research/_verify/server）が空いているかを機械で確かめる（valheim_server・Unity のロック）。
  2. 複製の dll・cfg・motions の一覧を backup/combat_probe_<日時>/ へ控える。
  3. --dll があれば複製へ置く。--motion のファイルを複製の motions へ足す。cfg の [94_CombatProbe] を書く。
  4. tools/verify_boot.ps1 で起動し、`[Everheim/戦闘の検査] … Unity の例外=` の最終行が出たら止める。
  5. dll・cfg を控えから写し戻し、足した motions を控えのフォルダへ移す（元と同じ md5 か確かめる）。
  6. ログの `[Everheim/戦闘の検査]` の行から 3つの判定を出し、docs/research/combat_probe/ に残す。
     ① 平時（ボスの体力が満タン＝連携が始まらない間）に --watch の技を始めたか（始めなければ合格）
     ② 連携の段で --watch の技を始めたか・当たったか・当たった時の的の高さ（浮いた相手に当たったか）
     ③ 押し出しで的が飛んだ水平距離（技ごと。的がプレイヤーの人形なら、鎧なしのプレイヤーと同じ式）

仕組みは dev/Everheim/CombatProbe.cs（検証専用・既定は無効）。手順の正本はスキル valheim-combat-probe。
"""
import argparse
import datetime
import hashlib
import os
import re
import shutil
import subprocess
import sys
import time

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TAG = "[Everheim/戦闘の検査] "
FINAL_MARK = "COMBAT_PROBE_END"   # 🔴 英字だけ。日本語の目印は PowerShell へ渡る途中で化け、起動完了の直後に止まった（2026-10-15）


def find_root():
    """複製は git の追跡外なので worktree には無い。無ければ本体（git の共通ディレクトリの親）を使う。"""
    if os.path.isdir(os.path.join(HERE, "docs", "research", "_verify", "server")):
        return HERE
    out = subprocess.run(["git", "-C", HERE, "rev-parse", "--git-common-dir"], capture_output=True, text=True).stdout.strip()
    main = os.path.dirname(os.path.abspath(os.path.join(HERE, out)))
    if os.path.isdir(os.path.join(main, "docs", "research", "_verify", "server")):
        return main
    sys.exit("複製（docs/research/_verify/server）が見つからない")


ROOT = find_root()
# 複製の台（verify_boot.ps1 の -Slot と同じ決まり。1＝_verify、N＝_verify<N>）。環境変数 EVERHEIM_VERIFY_SLOT で選ぶ（既定 1）
SLOT = int(os.environ.get("EVERHEIM_VERIFY_SLOT", "1") or "1")
SERVER = os.path.join(ROOT, "docs", "research", "_verify" if SLOT == 1 else f"_verify{SLOT}", "server")
DLL = os.path.join(SERVER, "BepInEx", "plugins", "Everheim", "Everheim.dll")
CFG = os.path.join(SERVER, "BepInEx", "config", "evar.everheim.cfg")
MOTIONS = os.path.join(SERVER, "BepInEx", "config", "Everheim", "motions")
LOG = os.path.join(SERVER, "BepInEx", "LogOutput.log")


def md5(p):
    with open(p, "rb") as f:
        return hashlib.md5(f.read()).hexdigest()


def busy(quiet):
    """複製が使われているなら理由を返す。

    🔴 Unity が開いているだけでは使用中にしない（ボーンマスの作業では何時間も開いたままになる）。
    ぶつかるのは複製のサーバーとそのファイルなので、サーバーが動いていないことと、
    複製のログ・dll・cfg・motions が quiet 秒以上変わっていないことを見る。"""
    # 🔴 この台の置き場所の valheim_server だけを見る（ほかの台の複製はぶつからない・2026-10-21）
    ps = "Get-Process valheim_server -ErrorAction Ignore | Where-Object { $_.Threads.Count -gt 0 } | ForEach-Object { $_.Path }"
    out = subprocess.run(["powershell", "-NoProfile", "-Command", ps], capture_output=True, text=True).stdout
    mine = os.path.normcase(SERVER + os.sep)
    if any(os.path.normcase(p.strip()).startswith(mine) for p in out.splitlines() if p.strip()):
        return "この台の valheim_server.exe が動いている"
    paths = [LOG, DLL, CFG, MOTIONS] + [os.path.join(MOTIONS, n) for n in os.listdir(MOTIONS)]
    newest = max(os.path.getmtime(p) for p in paths if os.path.exists(p))
    if time.time() - newest < quiet:
        return f"複製のファイルが {time.time() - newest:.0f}秒前に変わった（{quiet}秒 静かになるまで待つ）"
    return None


def set_cfg(text, section, values):
    """[section] の key = value を置き換える。節が無ければ末尾に足す。"""
    head = "[" + section + "]"
    if head not in text:
        text = text.rstrip("\r\n") + "\r\n\r\n" + head + "\r\n"
    start = text.index(head) + len(head)
    nxt = re.search(r"(?m)^\[", text[start:])
    end = start + nxt.start() if nxt else len(text)
    body = text[start:end]
    for k, v in values.items():
        line = f"{k} = {v}"
        if re.search(rf"(?m)^{re.escape(k)} = .*$", body):
            body = re.sub(rf"(?m)^{re.escape(k)} = .*$", line.replace("\\", "\\\\"), body)
        else:
            body = "\r\n" + line + body     # 見出しの直後へ差し込む
    return text[:start] + body + text[end:]


def kv(line):
    return dict(re.findall(r"(\S+?)=(\S+)", line))


def same(a, b):
    """技の名前を比べる。表示名の鍵（$everheim_…）とゲーム内部の名前（Everheim_…）の両方で当てる。"""
    return (a or "").lstrip("$").lower() == (b or "").lstrip("$").lower()


def judge(lines, watch, stomp):
    starts = [(l, kv(l)) for l in lines if TAG + "技 " in l]
    hits = [(l, kv(l)) for l in lines if TAG + "当たり t=" in l]
    flights = [(l, kv(l)) for l in lines if TAG + "飛んだ " in l]
    out = []

    calm = [d for _, d in starts if d.get("段") == "平時"]
    calm_w = [d for d in calm if same(d.get("技名"), watch)]
    if not calm:
        out.append(f"① 測れなかった: 平時にボスが技を1つも始めていない（ボスが的を狙っていない）")
    elif calm_w:
        out.append(f"① 不合格: 平時（体力満タン）に {watch} を {len(calm_w)} 回始めた（平時の技 {len(calm)} 回のうち）")
    else:
        names = sorted({d.get('技名') for d in calm})
        out.append(f"① 合格: 平時の技 {len(calm)} 回のうち {watch} は 0 回（出た技: {', '.join(names)}）")

    combo_w = [d for _, d in starts if d.get("段") == "連携" and same(d.get("技名"), watch)]
    hit_w = [d for _, d in hits if same(d.get("技名"), watch)]
    if not combo_w:
        out.append(f"② 不合格: 連携の段で {watch} を始めていない")
    else:
        for d in combo_w:
            out.append(f"   始めた t={d.get('t')} 踏みつけの当たりから={d.get('踏みつけの当たりから')}s 的の高さ={d.get('相手の高さ')}m 水平={d.get('水平')}m")
        for d in hit_w:
            out.append(f"   当たった t={d.get('t')} 的の高さ={d.get('相手の高さ')}m 押し出し={d.get('押し出し')} ダメージ={d.get('ダメージ')}")
        lifted = [d for d in hit_w if float(d.get("相手の高さ", "0")) >= 0.3]
        if lifted:
            out.append(f"② 合格: 連携で {len(combo_w)} 回始め、{len(hit_w)} 回当たった。うち浮いた的（高さ 0.3m 以上）に {len(lifted)} 回")
        elif hit_w:
            out.append(f"② 一部: {len(hit_w)} 回当たったが、どれも的が地面の近く（0.3m 未満）のとき")
        else:
            out.append(f"② 不合格: 連携で {len(combo_w)} 回始めたが、1回も当たっていない")
        stomp_hits = [d for _, d in hits if same(d.get("技名"), stomp)]
        out.append(f"   参考: 踏みつけの当たり {len(stomp_hits)} 回（当たった時の的の高さ {', '.join(d.get('相手の高さ', '?') for d in stomp_hits) or '-'}）")

    by = {}
    for _, d in flights:
        by.setdefault((d.get("技名"), d.get("押し出し")), []).append(float(d.get("最大の水平距離", "0")))
    if not by:
        out.append("③ 測れなかった: 押し出しのある当たりが無い")
    for (name, push), ds in sorted(by.items(), key=lambda x: -float(x[0][1] or 0)):
        mark = "③" if same(name, watch) else "  "
        out.append(f"{mark} {name}（押し出し {push}）: 飛んだ水平距離 平均 {sum(ds) / len(ds):.2f}m（{len(ds)} 回・最小 {min(ds):.2f}・最大 {max(ds):.2f}）")
    return out


def main():
    ap = argparse.ArgumentParser(description="ボスの技を複製で的と戦わせて確かめる")
    ap.add_argument("--watch", required=True, help="判定する技（攻撃のアイテム名。例 Everheim_elder_airgrab）")
    ap.add_argument("--creature", default="gd_king")
    ap.add_argument("--target", default="Skeleton", help="飼いならして的にする生き物（体の重さはプレイヤーに揃える）")
    ap.add_argument("--stomp", default="gd_king_stomp", help="連携で相手を浮かせる技（②の参考に数える）")
    ap.add_argument("--calm", type=float, default=60)
    ap.add_argument("--combo", type=float, default=120)
    ap.add_argument("--health", type=float, default=0.25)
    ap.add_argument("--motion", action="append", default=[], help="複製の motions に一時的に足すファイル（何度でも）")
    ap.add_argument("--replace", action="store_true", help="--motion と同じ名前が複製にあれば、控えへ移して差し替え、終わったら戻す")
    ap.add_argument("--dll", help="一時的に複製へ置く Everheim.dll（省略時は複製の今の dll のまま）")
    ap.add_argument("--timeout", type=int, default=0, help="安全柵の総時間（秒）。省略時は verify_boot.ps1 の自動（起動はログの止まりで、起動の後は 平時＋連携＋180 まで）")
    ap.add_argument("--out", default=os.path.join(HERE, "docs", "research", "combat_probe"))
    ap.add_argument("--cfg", action="append", default=[],
                    help="複製の cfg を一時的に書き換える `節.キー=値`（何度でも）。例 57_Combo.Set2= で第二セットを空にする")
    ap.add_argument("--wait", type=int, default=0,
                    help="複製が使用中なら、空いた状態が --quiet 秒続くまで最大この秒数待つ（0 なら待たずに列へ積んで抜ける・rec_slot.py）")
    ap.add_argument("--quiet", type=int, default=90)
    ap.add_argument("--skip-offline", action="store_true", help="起動の前の offline_check（関所・約20秒）を飛ばす")
    a = ap.parse_args()

    # 関所: 起動しない試験が通らなければ起動に進まない（tools/offline_check/gate.py）
    sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "offline_check"))
    from gate import gate
    if not gate(a.dll or DLL, CFG, a.skip_offline):
        return 3

    # 札を取る。別のセッションが同じ台を使っている・台が動いているなら、待たずに列へ積んで抜ける（rec_slot.py・2026-11-23）
    try:
        sys.path.insert(0, os.path.join(HERE, "tools"))
        import rec_slot   # 作者の環境で台を譲り合う道具。公開版には無いので、無ければ札を取らずに進む
    except ImportError:
        rec_slot = None
    deadline = time.time() + a.wait
    while True:
        why = busy(a.quiet)
        if not why or time.time() >= deadline:
            break
        time.sleep(5)
    if rec_slot is not None and rec_slot.enter(os.path.abspath(__file__), slot=f"replica{SLOT}", busy=lambda: busy(a.quiet),
                      env_keys=("EVERHEIM_VERIFY_SLOT",)) is not None:
        return rec_slot.QUEUED

    ts = datetime.datetime.now().strftime("%Y%m%d_%H%M%S")
    bk = os.path.join(ROOT, "backup", f"combat_probe_{ts}")
    os.makedirs(bk)
    shutil.copy2(DLL, os.path.join(bk, "Everheim.dll"))
    shutil.copy2(CFG, os.path.join(bk, "evar.everheim.cfg"))
    before = sorted(os.listdir(MOTIONS))
    with open(os.path.join(bk, "motions_list.txt"), "w", encoding="utf-8") as f:
        f.write("\n".join(before))
    sums = {"dll": md5(DLL), "cfg": md5(CFG)}
    print(f"控え: {os.path.relpath(bk, ROOT)}（dll md5 {sums['dll'][:8]}・cfg md5 {sums['cfg'][:8]}）")

    added = []
    replaced = []
    rc = None
    t0 = time.time()
    try:
        if a.dll:
            shutil.copy2(a.dll, DLL)
            print(f"dll を置いた: {a.dll}（md5 {md5(DLL)[:8]}）")
        for m in a.motion:
            dst = os.path.join(MOTIONS, os.path.basename(m))
            if os.path.exists(dst):
                if not a.replace:
                    sys.exit(f"🔴 複製の motions に同じ名前がもうある: {dst}（差し替えて試すなら --replace）")
                # --replace: 複製の今のファイルを控えへ移し、終わったら戻す（Q-17）
                os.makedirs(os.path.join(bk, "replaced_motions"), exist_ok=True)
                shutil.move(dst, os.path.join(bk, "replaced_motions", os.path.basename(m)))
                replaced.append(dst)
            shutil.copy2(m, dst)
            added.append(dst)
        with open(CFG, encoding="utf-8-sig") as f:
            text = f.read()
        text = set_cfg(text, "94_CombatProbe", {
            "Run": "true", "Creature": a.creature, "Target": a.target,
            "CalmSeconds": a.calm, "ComboSeconds": a.combo, "ComboHealth": a.health})
        for c in a.cfg:
            key, _, val = c.partition("=")
            sec, _, k = key.partition(".")
            text = set_cfg(text, sec, {k: val})
            print(f"cfg を一時的に書き換えた: [{sec}] {k} = {val}")
        with open(CFG, "w", encoding="utf-8", newline="") as f:
            f.write(text)
        # 🔴 2026-11-10: 以前は総時間の上限「平時＋連携＋300」で、起動が 300 秒を超える日（最大 440 秒）は測る前に切れていた。
        #    起動の長さは verify_boot.ps1 がログの止まりで見て、起動の後だけ「平時＋連携＋180」まで待つ
        #    （180 はゾーンの読み込みと的・ボスを出す分の余裕）。ボスの側が「中止:」を出したらすぐ抜ける。
        after = int(a.calm + a.combo + 180)
        boot = ["-Marker", FINAL_MARK, "-AfterBootSec", str(after), "-NoCheck", "-Slot", str(SLOT)]
        if a.timeout:
            boot += ["-TimeoutSec", str(a.timeout)]
        env = dict(os.environ, VERIFY_BOOT_FAIL="\n".join([
            re.escape(TAG + "中止:"), re.escape(TAG + "専用サーバーではないので走らない")]))
        print(f"起動する（起動の後 {after}秒まで・平時 {a.calm:g}s → 連携 {a.combo:g}s"
              + (f"・安全柵 {a.timeout}秒" if a.timeout else "") + "）")
        with open(os.path.join(bk, "verify_boot.txt"), "w", encoding="utf-8", errors="replace") as vb:
            rc = subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                                 os.path.join(ROOT, "tools", "verify_boot.ps1")] + boot,
                                stdout=vb, stderr=subprocess.STDOUT, env=env).returncode
    finally:
        # 🔴 何が起きても元へ戻す。止めた直後のサーバーは dll を掴んだままのことがある（WinError 1224）ので、やり直す
        for i in range(30):
            try:
                shutil.copy2(os.path.join(bk, "Everheim.dll"), DLL)
                break
            except OSError:
                if i == 29:
                    raise
                time.sleep(2)
        shutil.copy2(os.path.join(bk, "evar.everheim.cfg"), CFG)
        moved = os.path.join(bk, "added_motions")
        for p in added:
            os.makedirs(moved, exist_ok=True)
            shutil.move(p, os.path.join(moved, os.path.basename(p)))
        for p in replaced:
            shutil.move(os.path.join(bk, "replaced_motions", os.path.basename(p)), p)
        ok = md5(DLL) == sums["dll"] and md5(CFG) == sums["cfg"] and sorted(os.listdir(MOTIONS)) == before
        print(f"写し戻し: {'元と同じ（dll・cfg の md5・motions の一覧）' if ok else '🔴 元と違う。控えを確かめる'}")

    started = datetime.datetime.fromtimestamp(t0)
    if datetime.datetime.fromtimestamp(os.path.getmtime(LOG)) < started:
        sys.exit("🔴 複製のログが今回の起動で書き換わっていない")
    with open(LOG, encoding="utf-8", errors="replace") as f:
        lines = [l.rstrip("\n") for l in f if TAG in l or "[Everheim/combo]" in l]
    probe = [l for l in lines if TAG in l]
    final = [l for l in probe if FINAL_MARK in l]
    res = [f"combat_probe {ts}・{time.time() - t0:.0f}秒・verify_boot の終了コード {rc}",
           f"ボス {a.creature}・的 {a.target}・技 {a.watch}・平時 {a.calm:g}s・連携 {a.combo:g}s（体力 {a.health:g}）",
           "最終行: " + (final[-1].split(TAG, 1)[1] if final else "🔴 出ていない（途中で止まった）"), ""]
    res += judge(probe, a.watch, a.stomp)
    combo = [l for l in lines if "[Everheim/combo]" in l]
    res += ["", f"連携の行 {len(combo)} 件:"] + ["  " + l.split("] ", 1)[-1] for l in combo]
    res += ["", "戦闘の検査の行:"] + ["  " + l.split(TAG, 1)[1] for l in probe]
    os.makedirs(a.out, exist_ok=True)
    path = os.path.join(a.out, f"{a.watch}_{ts}.txt")
    with open(path, "w", encoding="utf-8") as f:
        f.write("\n".join(res) + "\n")
    print("\n".join(res[:3] + [l for l in res[3:] if l[:1] in "①②③" or l.startswith("   ")]))
    print(f"記録: {os.path.relpath(path, ROOT)}")
    return 0 if final and "終了" in final[-1].split(TAG, 1)[1][:4] else 1


if __name__ == "__main__":
    sys.exit(main())
