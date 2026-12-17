"""起動しない試験を1コマンドで回す（Valheim もサーバーも起動しない・数秒）。

  python tools/offline_check/run.py            差し込みを全部当てて OK/NG を数え、cfg を読み、値の試験も流す
  python tools/offline_check/run.py --no-value 差し込みと cfg だけ
  python tools/offline_check/run.py --dll <Everheim.dll> --cfg <evar.everheim.cfg> --first <別版の Managed>

終了コード: 0＝NG も FAIL も無い。cfg は一時フォルダへ写してから読む（本物は書き換えない）。
"""
import argparse, os, shutil, subprocess, sys, tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
PROJ = os.path.abspath(os.path.join(HERE, "..", ".."))
GAME_MANAGED = r"C:\Program Files (x86)\Steam\steamapps\common\Valheim\valheim_Data\Managed"
PROFILE = os.path.join(os.environ.get("APPDATA", ""), r"r2modmanPlus-local\Valheim\profiles\Everheim_1.0\BepInEx")
EXE = os.path.join(HERE, r"PatchAll\bin\Release\net48\PatchAll.exe")


SERVER_LOG = r"C:\Program Files (x86)\Steam\steamapps\common\Valheim dedicated server\BepInEx\LogOutput.log"


def load_order():
    """ゲームのログ（専用サーバー → 本番クライアントの順に探す）の「Loading [..] (GUID)」から読み込み順を取り、一時ファイルに書く。
    同じ優先度の差し込みは先に当てた方が先に走るので、offline でも実物と同じ順で当てるため（2026-11-23）。"""
    import re
    if os.environ.get("OFFLINE_NO_ORDER"):
        print("[run] OFFLINE_NO_ORDER: 読み込み順を使わず名前の順で当てる（比べる用）")
        return None
    for log in (SERVER_LOG, os.path.join(PROFILE, "LogOutput.log")):
        try:
            with open(log, encoding="utf-8", errors="replace") as fh:
                guids = re.findall(r"Loading \[[^\]]*\] \(([^)]+)\)", fh.read())
        except OSError:
            continue
        if "evar.everheim.loader" in guids:
            path = os.path.join(tempfile.gettempdir(), "everheim_offline_order.txt")
            with open(path, "w", encoding="utf-8") as fh:
                fh.write(chr(10).join(guids))
            print(f"[run] 読み込み順: {log}（{len(guids)} 本・Everheim のローダーは {guids.index('evar.everheim.loader') + 1} 番目）")
            return path
    print("[run] 読み込み順が取れない（ログにローダーの行が無い）。名前の順で当てる")
    return None


def default_dll():
    # このチェックアウトにソースがあれば、その出力を使う（無ければ ensure_fresh が作る・2026-11-27）。
    # 前は「worktree にビルドが無ければ本体のチェックアウトの物」を使い、worktree のソースと合わない dll を測ることがあった
    if os.path.exists(os.path.join(PROJ, r"dev\Everheim\Everheim.csproj")):
        return os.path.join(PROJ, r"dev\Everheim\bin\Release\Everheim.dll")
    for root in (PROJ, os.path.join(PROJ, "..", "..", "..")):
        p = os.path.join(root, r"dev\Everheim\bin\Release\Everheim.dll")
        if os.path.exists(p):
            return os.path.abspath(p)
    return None


def _src_dir_of(dll):
    """dll が <root>\\dev\\Everheim\\bin\\Release\\Everheim.dll（ビルドの出力）なら <root>\\dev\\Everheim を返す。違えば None"""
    parts = os.path.abspath(dll).split(os.sep)
    if [x.lower() for x in parts[-5:]] == ["dev", "everheim", "bin", "release", "everheim.dll"]:
        return os.sep.join(parts[:-3])
    return None


def newest_input(src):
    """dll の入力（.cs・csproj・csproj が Include で取り込む外のファイルと埋め込みの資材）のうち、いちばん新しい (時刻, パス)"""
    import glob, re
    best = (0.0, None)

    def see(p):
        nonlocal best
        try:
            m = os.path.getmtime(p)
        except OSError:
            return
        if m > best[0]:
            best = (m, p)
    for dp, dns, fns in os.walk(src):
        dns[:] = [d for d in dns if d.lower() not in ("bin", "obj")]
        for f in fns:
            if f.endswith(".cs"):
                see(os.path.join(dp, f))
    proj = os.path.join(src, "Everheim.csproj")
    see(proj)
    try:
        text = open(proj, encoding="utf-8").read()
    except OSError:
        text = ""
    for pat in re.findall(r'<(?:Compile|EmbeddedResource)\s+Include="([^"]+)"', text):
        for one in pat.split(";"):
            for p in glob.glob(os.path.join(src, one.replace("\\", os.sep)), recursive=True):
                if os.path.isfile(p):
                    see(p)
    return best


def ensure_fresh(dll, allow_stale=False):
    """dll がソースより古くないかを見て、古ければこのチェックアウトの物だけ作り直す（2026-11-27・心得7「緑の検査が別の物を測る」）。
    返り値: None＝進んでよい / 文字列＝止める理由。
    ビルドの出力でない dll（プロファイルや版の写しを --dll で渡したとき）は比べない。"""
    src = _src_dir_of(dll)
    if src is None:
        print(f"[run] ソースと比べない（dev\\Everheim のビルドの出力ではない）: {dll}", flush=True)
        return None
    newest, path = newest_input(src)
    have = os.path.getmtime(dll) if os.path.exists(dll) else 0.0
    if have >= newest:
        return None
    mine = os.path.normcase(os.path.abspath(src)) == os.path.normcase(os.path.join(PROJ, r"dev\Everheim"))
    import datetime
    fmt = lambda t: datetime.datetime.fromtimestamp(t).strftime("%m-%d %H:%M:%S") if t else "無い"
    why = f"dll（{fmt(have)}）よりソース {os.path.relpath(path, src) if path else '?'}（{fmt(newest)}）が新しい"
    if allow_stale:
        print(f"[run] 🔴 dll が古いまま測る（--allow-stale）: {why}", flush=True)
        return None
    if not mine:
        return f"dll が古い: {why}。このチェックアウトのソースではないので作り直さない（{dll}）"
    print(f"[run] {why}。作り直す", flush=True)
    r = subprocess.run(["dotnet", "build", src, "-c", "Release", "-clp:ErrorsOnly", "-nologo"])
    if r.returncode:
        return f"dll が古い: {why}。作り直しが落ちた（終了コード {r.returncode}）"
    have = os.path.getmtime(dll) if os.path.exists(dll) else 0.0
    if have < newest:
        return f"dll が古い: 作り直した後も {why}"
    return None


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--dll", default=default_dll())
    ap.add_argument("--cfg", default=os.path.join(PROFILE, r"config\evar.everheim.cfg"))
    ap.add_argument("--core", default=os.path.join(PROFILE, "core"))
    ap.add_argument("--first", action="append", default=[], help="ゲームの Managed より先に探す dir（別版の assembly_valheim を当てる）")
    ap.add_argument("--no-value", action="store_true")
    ap.add_argument("--others", action="store_true", help="本番プロファイルの他人の mod の差し込みも当て、ぶつかり地図を出す（印は知らせるだけ）")
    ap.add_argument("--plugins", default=os.path.join(PROFILE, "plugins"))
    ap.add_argument("--map", default=os.path.join(PROJ, r"out\offline_check\conflicts.md"))
    ap.add_argument("--server-keys", help="サーバーが配る cfg の値の一覧（JSON）をここへ書く（check_cfg_drift.py が使う）")
    ap.add_argument("--as-priority", action="append", default=[], help="<Everheim のクラス名>=<値>。優先度を読み替えて判定する（負の対照用）")
    ap.add_argument("--allow-stale", action="store_true", help="dll がソースより古くても作り直さずに測る（古い版をわざと測るときだけ）")
    a = ap.parse_args()
    # 試験用: 環境変数 OFFLINE_FIRST（; 区切り）も --first に足す。関所が落ちることを確かめるとき 1.0 前の本体を指す（NG 22 が出る）
    a.first += [d for d in os.environ.get("OFFLINE_FIRST", "").split(os.pathsep) if d]
    if not a.dll:
        print("Everheim.dll が見つからない（--dll で渡す）"); return 2
    stale = ensure_fresh(a.dll, a.allow_stale)
    if stale:
        print("🔴 " + stale + "。直す: dotnet build dev\\Everheim -c Release（古いまま測るなら --allow-stale）", flush=True)
        return 3
    if not os.path.exists(a.dll):
        print("Everheim.dll が見つからない（--dll で渡す）"); return 2
    # 値の試験は PatchAll/Checks/ の下へ機能ごとに分けてあるので、下のフォルダまで見る（bin・obj は除く・2026-11-27）
    src = []
    for dp, dns, fns in os.walk(os.path.join(HERE, "PatchAll")):
        dns[:] = [d for d in dns if d.lower() not in ("bin", "obj")]
        src += [os.path.join(dp, f) for f in fns if f.endswith((".cs", ".csproj"))]
    if not os.path.exists(EXE) or max(os.path.getmtime(f) for f in src) > os.path.getmtime(EXE):
        r = subprocess.run(["dotnet", "build", os.path.join(HERE, "PatchAll"), "-c", "Release", "-clp:ErrorsOnly", "-nologo"])
        if r.returncode:
            return r.returncode
    tmp = tempfile.mkdtemp(prefix="offline_check_")
    try:
        cfg = os.path.join(tmp, "evar.everheim.cfg")
        shutil.copyfile(a.cfg, cfg)
        cmd = [sys.executable, os.path.join(HERE, "monohost.py")]
        for f in a.first:
            cmd += ["-f", f]
        cmd += ["-p", a.core, EXE, "--cfg", cfg]
        if not a.no_value:
            cmd.append("--value")
        if a.server_keys:
            cmd += ["--server-keys", a.server_keys]
        if a.others:
            cmd += ["--others", a.plugins, "--map", a.map, "--reviewed", os.path.join(HERE, "conflicts_reviewed.tsv")]
            order = load_order()
            if order:
                cmd += ["--order", order]
            for x in a.as_priority:
                cmd += ["--as-priority", x]
        cmd += [a.dll] + a.first + [a.core, GAME_MANAGED]
        print("dll:", a.dll, flush=True)
        return subprocess.run(cmd).returncode
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())
