# -*- coding: utf-8 -*-
"""参照の解決の点検（起動しない・数秒・2026-11-23）。

Everheim.dll と本番プロファイルの他人の mod の dll の、すべてのメソッド・フィールド・型の参照と
[HarmonyPatch(typeof(X), "名前")] の当たり先が、今のゲームの dll で解決するかを Mono.Cecil で見る。
V-500（Smoothbrain-Blacksmithing が 1.0 で消えた PlayerProfile.m_itemCraftStats を読み、遊んでから製作が止まらなくなった）の型を、
遊ぶ前とゲームの更新の直後に拾う。

  python tools/offline_check/refcheck.py                        今の状態
  python tools/offline_check/refcheck.py --first refs/pre1.0_build21981559   1.0 前の本体を先に読ませる（負の対照）
  python tools/offline_check/refcheck.py --extra <dll>          プロファイルに無い dll も足して見る（負の対照: 外した Blacksmithing.dll）

探す順: --first → ゲームの valheim_Data\\Managed → refs/post1.0_build25185596 → BepInEx の core → plugins。
終了コード: 2＝Everheim に解決しない参照 / 1＝他人の mod だけ / 0＝無し。一覧は out/offline_check/refcheck.json。
"""
import argparse, os, subprocess, sys

HERE = os.path.dirname(os.path.abspath(__file__))
PROJ = os.path.abspath(os.path.join(HERE, "..", ".."))
sys.path.insert(0, HERE)
from run import GAME_MANAGED, PROFILE, default_dll, ensure_fresh  # noqa: E402

EXE = os.path.join(HERE, r"RefCheck\bin\Release\net48\RefCheck.exe")
REFS = os.path.join(PROJ, r"refs\post1.0_build25185596")


def build():
    src = [os.path.join(HERE, "RefCheck", f) for f in os.listdir(os.path.join(HERE, "RefCheck")) if f.endswith((".cs", ".csproj"))]
    if not os.path.exists(EXE) or max(os.path.getmtime(f) for f in src) > os.path.getmtime(EXE):
        r = subprocess.run(["dotnet", "build", os.path.join(HERE, "RefCheck"), "-c", "Release", "-clp:ErrorsOnly", "-nologo"])
        return r.returncode
    return 0


def run(dll=None, first=(), extra=(), plugins=None, json_out=None, capture=False):
    """RefCheck.exe を回して (終了コード, 出力) を返す"""
    rc = build()
    if rc:
        return rc + 10, "RefCheck のビルドが落ちた"
    dll = dll or default_dll()
    stale = ensure_fresh(dll) if dll else None   # ソースより古い dll を測らない（2026-11-27）
    if stale:
        return 13, "🔴 " + stale
    if not dll or not os.path.exists(dll):
        return 12, "Everheim.dll が見つからない（--dll で渡す）"
    first = list(first) + [d for d in os.environ.get("OFFLINE_FIRST", "").split(os.pathsep) if d and d not in first]
    cmd = [EXE, "--target", dll]
    for x in extra:
        cmd += ["--target", x]
    for d in list(first) + [GAME_MANAGED, REFS, os.path.join(PROFILE, "core")]:
        cmd += ["--search", d]
    cmd += ["--plugins", plugins or os.path.join(PROFILE, "plugins")]
    cmd += ["--json", json_out or os.path.join(PROJ, r"out\offline_check\refcheck.json")]
    if capture:
        r = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
        return r.returncode, (r.stdout or "") + (r.stderr or "")
    return subprocess.run(cmd).returncode, ""


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dll", default=None)
    ap.add_argument("--first", action="append", default=[], help="ゲームの Managed より先に探す dir（別版の assembly_valheim を当てる）")
    ap.add_argument("--extra", action="append", default=[], help="プロファイルに無い dll も見る（他人の mod として数える）")
    ap.add_argument("--plugins", default=None)
    ap.add_argument("--json", default=None)
    a = ap.parse_args()
    rc, msg = run(a.dll, a.first, a.extra, a.plugins, a.json)
    if msg:
        print(msg)
    return rc


if __name__ == "__main__":
    sys.exit(main())
