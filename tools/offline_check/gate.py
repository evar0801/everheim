# -*- coding: utf-8 -*-
"""起動の前の関所: 重い起動（4〜20分）の前に offline_check（約20秒）を回し、落ちたら起動へ進ませない（2026-11-23）。

  python tools/offline_check/gate.py [--dll <Everheim.dll>] [--cfg <evar.everheim.cfg>]   終了コード 0＝通った
  from offline_check.gate import gate; gate(dll, cfg)                                          （python の道具から）

止めるもの: 差し込みのクラスの NG・値の試験の FAIL・ビルドや Mono が落ちた（offline_check の終了コードが 0 でない）・
  Everheim の参照が今のゲームの dll で解決しない（refcheck.py・数秒）・
  dll がソースより古く、作り直せない（このチェックアウトの物なら作り直してから測る＝run.py の ensure_fresh。run.py 3・refcheck 13）。
知らせるだけのもの: 他人の mod とのぶつかりの印（SAME・AFTER・SKIP?・TRANS）・他人の mod の解決しない参照。数を1行で出す。
  2026-11-27 に足した2つも、敵対性評価で指摘を片づけるまでは知らせるだけ（[V-766追記]）:
  Everheim の RPC の名前と型、ZDO の鍵の入れ物の食い違い（netcheck.py）・バニラの振る舞いの前提（VanillaContract・run.py の中）。
  地図は out/offline_check/conflicts.md、参照の一覧は out/offline_check/refcheck.json。
飛ばすとき: 各道具の --skip-offline（ps1 は -SkipOffline）か、環境変数 EVERHEIM_SKIP_OFFLINE=1。
"""
import argparse, os, subprocess, sys, time

HERE = os.path.dirname(os.path.abspath(__file__))
KEEP = ("dll:", "classes OK=", "trans:", "NG ", "config bind", "value PASS", "vanilla contract", "FAIL ", "BIND NG", "others:", "map:", "[monohost]", "LOG Error")


def gate(dll=None, cfg=None, skip=False):
    """通れば True。落ちたら理由を出して False"""
    if skip or os.environ.get("EVERHEIM_SKIP_OFFLINE") == "1":
        print("[関所] offline_check を飛ばした（--skip-offline）")
        return True
    cmd = [sys.executable, os.path.join(HERE, "run.py"), "--others"]
    if dll:
        cmd += ["--dll", dll]
    if cfg:
        cmd += ["--cfg", cfg]
    t0 = time.time()
    env = dict(os.environ, OFFLINE_MARKS_QUIET="1", PYTHONIOENCODING="utf-8")
    r = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace", env=env)
    out = (r.stdout or "") + (r.stderr or "")
    for line in out.splitlines():
        if line.startswith(KEEP) and not line.startswith("others NG"):
            print("[関所] " + line)
    # 参照の解決の点検（V-500 の型: 1.0 で消えたフィールドを読んでいて、遊んでから落ちる）
    sys.path.insert(0, HERE)
    import refcheck
    rrc, rout = refcheck.run(dll, capture=True)
    for line in rout.splitlines():
        if line.startswith(("refcheck:", "UNRESOLVED Everheim")) or (rrc == 2 and line.startswith("  [") ):
            print("[関所] " + line)
    if rrc == 1:
        print("[関所] 他人の mod に解決しない参照がある（知らせるだけ。その処理を通ると MissingMethod/FieldException で落ちる）: python tools\\offline_check\\refcheck.py")
    if rrc not in (0, 1):
        print(f"[関所] 🔴 Everheim の参照が今のゲームで解決しない（または refcheck が回らない・終了コード {rrc}）。起動に進まない。"
              f" 理由を追う: python tools\\offline_check\\refcheck.py。承知で起動するなら --skip-offline")
        return False
    # 端末とサーバーの約束の点検（2026-11-27・RPC の名前と型・ZDO の鍵の入れ物。ゲームの中では黙って壊れる種類）。
    # 知らせるだけ（止めない）: 親が敵対性評価をして指摘を片づけてから止める側へ移す（2026-11-27・[V-766追記]）
    import netcheck
    nrc, nout = netcheck.run(dll, capture=True)
    for line in nout.splitlines():
        if line.startswith(("netcheck:", "NET ", "CONTRACT FAIL", "🔴")):
            print("[関所] " + line)
    if nrc != 0:
        why = f"Everheim の RPC・ZDO の約束の新しい食い違いとバニラの前提の崩れが {nrc} 件" if nrc <= 100 else f"netcheck が回らない（終了コード {nrc}）"
        print(f"[関所] ⚠️ {why}（知らせるだけ・止めない）。理由を追う: python tools\\offline_check\\netcheck.py"
              f"（読んで害が無ければ netcheck_reviewed.tsv へ写す）")
    if r.returncode != 0:
        # 2026-11-23: 落ちた理由が KEEP の行に無いことがある（Mono の受け止めない例外は標準エラーにだけ出る）。最後の行を見せ、全文を残す
        last = os.path.join(os.path.dirname(os.path.dirname(HERE)), "out", "offline_check", "gate_last_fail.txt")
        try:
            os.makedirs(os.path.dirname(last), exist_ok=True)
            with open(last, "w", encoding="utf-8") as fh:
                fh.write(out)
        except OSError:
            last = "(書けなかった)"
        tail = [l for l in out.splitlines() if l.strip()][-12:]
        for line in tail:
            print("[関所]   | " + line[:240])
        print(f"[関所] 出力の全文: {last}")
        print(f"[関所] 🔴 offline_check が通らない（終了コード {r.returncode}・{time.time() - t0:.0f}秒）。起動に進まない。"
              f" 理由を追う: python tools\\offline_check\\run.py。承知で起動するなら --skip-offline")
        return False
    print(f"[関所] offline_check 通過（{time.time() - t0:.0f}秒）。ぶつかりの印は知らせるだけ（out/offline_check/conflicts.md）")
    return True


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dll")
    ap.add_argument("--cfg")
    ap.add_argument("--skip", action="store_true")
    a = ap.parse_args()
    return 0 if gate(a.dll, a.cfg, a.skip) else 1


if __name__ == "__main__":
    sys.exit(main())
