# -*- coding: utf-8 -*-
"""端末とサーバーの約束の点検（起動しない・数秒・2026-11-27）。

Everheim の RPC（ZRoutedRpc・ZNetView・ZRpc）の名前と引数の型、ZDO の鍵の名前と入れ物を、
呼ぶ側（送る・書く）と受ける側（登録・読む）で突き合わせる。バニラ（assembly_valheim）と本番プロファイルの他人の mod も読み、
Everheim が呼ぶ相手の登録・書く所として数える。名前が合わない RPC は、ゲームの中ではログに「Failed to find rpc method」が出るだけで止まらず、
ZDO の入れ物が違う読み方は黙って既定値を返すので、遊んでも気づきにくい（V-743 の罠の箱はバニラ自身の食い違い "discovered" だった）。

  python tools/offline_check/netcheck.py               今の dll（ソースより古ければ作り直す）
  python tools/offline_check/netcheck.py --selftest    負の対照: わざと食い違いを入れた dll（NetCheck/Fixture）を足し、拾うべきものだけを拾うか見る
  python tools/offline_check/netcheck.py --no-plugins  他人の mod を読まない（速い。他の mod の RPC を呼ぶ所が「呼ぶ先なし」に落ちうる）
  NETCHECK_ALL=1 で他の mod だけの食い違いも、NETCHECK_UNRESOLVED=1 で名前を文字で引けない呼び出しも出す。
  NETCHECK_EXTRA_TARGET=<dll> で負の対照の dll（NetCheck/Fixture）を Everheim の側に足す（関所 gate.py に知らせが出るかの確かめ）。

印: NET＝Everheim が関わる新しい食い違い（終了コードに数える）／NET-OK＝台帳で読み終え／NET-VANILLA＝バニラだけ（知らせ）／INFO＝呼ばれない・書く所が無い。
台帳: netcheck_reviewed.tsv（列は 種類・名前空間・名前・判定・理由。最初の3列が合えば読み終え）。新しい食い違いは out/offline_check/netcheck_new.tsv。
終了コード: Everheim が関わる新しい食い違いとバニラの前提の崩れの数（最大 100）。101＝ビルドが落ちた・102＝dll が無い・103＝dll がソースより古い・104＝Everheim の読み取りが欠けた（測り切れていない）。一覧の全部は out/offline_check/netcheck.json。
関所（gate.py）では知らせるだけ（止めない）。止める側へ移すのは、親が敵対性評価をして指摘を片づけた後（2026-11-27・[V-766追記]）。
"""
import argparse, os, subprocess, sys

HERE = os.path.dirname(os.path.abspath(__file__))
PROJ = os.path.abspath(os.path.join(HERE, "..", ".."))
sys.path.insert(0, HERE)
from run import GAME_MANAGED, PROFILE, default_dll, ensure_fresh  # noqa: E402

EXE = os.path.join(HERE, r"NetCheck\bin\Release\net48\NetCheck.exe")
FIXTURE_DIR = os.path.join(HERE, r"NetCheck\Fixture")
FIXTURE_DLL = os.path.join(FIXTURE_DIR, r"bin\Release\NetFixture.dll")
REFS = os.path.join(PROJ, r"refs\post1.0_build26870846")
REVIEWED = os.path.join(HERE, "netcheck_reviewed.tsv")

# 負の対照の期待（NetCheck/Fixture/NetFixture.cs と組）: 出るべき印と、出てはいけない名前
EXPECT_HIT = [
    ("型が合わない", "routed", "evhfx_types"),
    ("呼ぶ先なし", "routed", "evhfx_typo"),
    ("呼ぶ先なし", "view", "evhfx_view_typo"),
    ("入れ物が違う", "zdo", "evhfx_key"),
    ("入れ物が違う", "zdo", "evhfx_hash"),
    ("呼ばれない", "routed", "evhfx_unused"),
    ("型が合わない", "routed", "evhfx_wrap_type"),      # 中継の関数をたどる
    ("呼ぶ先なし", "routed", "evhfx_wrap_typo"),        # 中継の中継をたどる
    ("入れ物が違う", "zdo", "evhfx_cat…"),              # $"前{n}" の鍵
    ("入れ物が違う", "zdo", "evhfx_tern"),              # 値が条件式（?:）
    ("トリガーの層を決めていない", "layer", "NetFixture::TriggerBad"),   # V-743 のタールの型
]
EXPECT_QUIET = ["evhfx_good", "evhfx_bool", "evhfx_ref", "evhfx_wrap_ok", "evhfx_tern_ok", "NetFixture::TriggerOk"]


def _build(proj_dir, out, extra=()):
    src = [os.path.join(proj_dir, f) for f in os.listdir(proj_dir) if f.endswith((".cs", ".csproj"))]
    if not os.path.exists(out) or max(os.path.getmtime(f) for f in src) > os.path.getmtime(out):
        r = subprocess.run(["dotnet", "build", proj_dir, "-c", "Release", "-clp:ErrorsOnly", "-nologo", *extra])
        return r.returncode
    return 0


def run(dll=None, plugins=True, extra_targets=(), json_out=None, capture=False, reviewed=REVIEWED):
    """NetCheck.exe を回して (終了コード, 出力) を返す。0〜100＝Everheim の新しい食い違いとバニラの前提の崩れの数。101＝ビルドが落ちた・102＝dll が無い・103＝dll が古い・104＝Everheim の読み取りが欠けた"""
    rc = _build(os.path.join(HERE, "NetCheck"), EXE)
    if rc:
        return 101, "NetCheck のビルドが落ちた"
    dll = dll or default_dll()
    stale = ensure_fresh(dll) if dll else None
    if stale:
        return 103, "🔴 " + stale
    if not dll or not os.path.exists(dll):
        return 102, "Everheim.dll が見つからない（--dll で渡す）"
    cmd = [EXE, "--target", dll]
    # 関所の負の対照: NETCHECK_EXTRA_TARGET=<dll>（; 区切り）で、わざと食い違いを入れた dll を Everheim と同じ側に足す（gate.py に知らせが出るかを見る）
    extra_targets = list(extra_targets) + [x for x in os.environ.get("NETCHECK_EXTRA_TARGET", "").split(";") if x]
    for x in extra_targets:
        cmd += ["--target", x]
    cmd += ["--scan", os.path.join(GAME_MANAGED, "assembly_valheim.dll")]
    for d in (GAME_MANAGED, REFS, os.path.join(PROFILE, "core"), os.path.join(PROFILE, "plugins")):
        cmd += ["--search", d]
    if plugins:
        cmd += ["--plugins", os.path.join(PROFILE, "plugins")]
    cmd += ["--reviewed", reviewed]
    cmd += ["--json", json_out or os.path.join(PROJ, r"out\offline_check\netcheck.json")]
    cmd += ["--new-out", os.path.join(PROJ, r"out\offline_check\netcheck_new.tsv")]
    if capture:
        r = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
        return r.returncode, (r.stdout or "") + (r.stderr or "")
    return subprocess.run(cmd).returncode, ""


def selftest(dll=None):
    """負の対照: わざと食い違いを入れた dll を足して、拾うべき6件だけを拾い、正しい形の3件を拾わないかを見る。
    台帳は空のものを使う（読み終えで隠れないように）。0＝通った"""
    rc = _build(FIXTURE_DIR, FIXTURE_DLL)
    if rc:
        print("負の対照の dll のビルドが落ちた"); return 1
    empty = os.path.join(PROJ, r"out\offline_check\netcheck_empty_reviewed.tsv")
    os.makedirs(os.path.dirname(empty), exist_ok=True)
    open(empty, "w", encoding="utf-8").write("種類\t名前空間\t名前\t判定\t理由\n")
    env_all = os.environ.get("NETCHECK_ALL")
    rc, out = run(dll, plugins=False, extra_targets=[FIXTURE_DLL], capture=True, reviewed=empty,
                  json_out=os.path.join(PROJ, r"out\offline_check\netcheck_selftest.json"))
    if rc > 100 or "netcheck:" not in out:
        print(out); return 1
    bad = 0
    lines = out.splitlines()
    for l in lines:
        if l.startswith("CONTRACT FAIL"):
            print("FAIL " + l); bad += 1
    # バニラの前提の負の対照: 期待を逆にすると全部落ちる
    os.environ["NETCHECK_INVERT"] = "1"
    try:
        _, inv = run(dll, plugins=False, capture=True, reviewed=empty, json_out=os.path.join(PROJ, r"out\offline_check\netcheck_selftest_inv.json"))
    finally:
        os.environ.pop("NETCHECK_INVERT", None)
    cp = sum(1 for l in lines if l.startswith("CONTRACT PASS"))
    cf_inv = sum(1 for l in inv.splitlines() if l.startswith("CONTRACT FAIL"))
    ok = cp > 0 and cf_inv == cp
    print(("PASS " if ok else "FAIL ") + f"バニラの前提の試験 {cp} 件が、期待を逆にすると {cf_inv} 件落ちる")
    bad += 0 if ok else 1
    for kind, ns, name in EXPECT_HIT:
        hit = [l for l in lines if l.startswith(("NET ", "INFO ")) and f'{kind} {ns} "{name}"' in l]
        print(("PASS " if hit else "FAIL ") + f"NetCheck の負の対照 {kind} {ns} {name}" + ("" if hit else "（出なかった）"))
        bad += 0 if hit else 1
    for name in EXPECT_QUIET:
        hit = [l for l in lines if l.startswith(("NET ", "INFO ")) and f'"{name}"' in l]
        print(("PASS " if not hit else "FAIL ") + f"NetCheck の正しい形 {name} を拾わない" + ("" if not hit else "（誤検出: " + hit[0][:120] + "）"))
        bad += 1 if hit else 0
    return bad


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dll", default=None)
    ap.add_argument("--no-plugins", action="store_true")
    ap.add_argument("--json", default=None)
    ap.add_argument("--selftest", action="store_true")
    a = ap.parse_args()
    if a.selftest:
        return selftest(a.dll)
    rc, msg = run(a.dll, not a.no_plugins, json_out=a.json)
    if msg:
        print(msg)
    return rc


if __name__ == "__main__":
    sys.exit(main())
