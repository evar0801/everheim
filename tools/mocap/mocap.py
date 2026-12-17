# -*- coding: utf-8 -*-
"""動画の体の動きを Valheim のプレイヤーの動き（bundle）にする一式の入口（2026-11-15）。

作者「作りたい・創造するモーションをほぼ完ぺきに再現できる環境を整える」「最後にその手段をスキル化していつでもそのレベルでこなせるようにしたい」。
手順の正本は作者の手元の手順書。

  python tools/mocap/mocap.py extract <動画> <出力フォルダ> [--start 秒] [--end 秒] [--scale 1.5]
      → <出力>/pose.json（33点・コマごと）と overlay.mp4（骨を重ねた確認用）
  python tools/mocap/mocap.py bake <spec.json>
      → 各動きの clip を整え、Unity（MocapRetarget.Run）で焼き、bundle を dev/Everheim/PlayerMotions へ写す
  python tools/mocap/mocap.py compare <A pose.json> <B pose.json> [mocap_compare.py の引数]
  python tools/mocap/mocap.py check <spec.json> [--view f|s|b] [--only 名前,名前]
      → 焼いた動きをゲームの中で録り（skill_rec の pm 録画・ゲームは --keep で残す）、体の点を読み取って元の映像と比べ、
        骨ごとの差（平均・中央値）と、元とゲームを同じ時刻で並べた絵（<out>/check_<名前>.png）を出す。
        比べる意味があるのは、元の映像のカメラとゲームのカメラの向きが合っているときだけ（face camera ＋ 正面 f が基本）。
        物差しの底: 同じバニラの攻撃を2回録って比べても 中央値 9° 前後・平均 30° 前後ずれる（読み取りの外れ値）

spec.json の形:
  {"bundle": "everheim_pm_lsm.bundle", "out": "<clip を置くフォルダ>",
   "items": [{"name": "lsm0", "pose": "<pose.json>", "start": 8.3, "end": 9.4, "track": "largest", "grip": "r_top",
              "speed": 1.0, "loop": false, "mirror": false, "face": "auto", "face_at": -1, "smooth": 7, "gripGap": 0.11}]}
すべて専用の Python（<WORKSPACE>/Tools/mocap/.venv）で動く。この入口はどの Python から呼んでもよい。
"""
import json, os, shutil, subprocess, sys

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.normpath(os.path.join(HERE, "..", ".."))
VPY = r"<WORKSPACE>/Tools/mocap/.venv/Scripts/python.exe"
UNITY = r"C:/Program Files/Unity/Hub/Editor/6000.0.59f2/Editor/Unity.exe"
UPROJ = r"<REPO_ROOT>/unity/EverheimMotionProject_pipeline_copy"
UDIR = os.path.join(UPROJ, "Assets", "EverheimMotions", "Player")
MOTIONS = os.path.join(REPO, "dev", "Everheim", "PlayerMotions")


def run(cmd, **kw):
    print("  $ " + " ".join(str(c) for c in cmd), flush=True)
    if "startupinfo" not in kw and os.name == "nt":
        # -batchmode の Unity などが作るコンソール窓に前面を奪わせない。タスクバーに最小化で出す（2026-11-23 実測）
        si = subprocess.STARTUPINFO()
        si.dwFlags |= subprocess.STARTF_USESHOWWINDOW
        si.wShowWindow = 7  # SW_SHOWMINNOACTIVE
        kw["startupinfo"] = si
    return subprocess.run([str(c) for c in cmd], **kw)


def extract(args):
    video, out = args[0], args[1]
    os.makedirs(out, exist_ok=True)
    rest = args[2:]
    r = run([VPY, os.path.join(HERE, "pose_extract.py"), video, os.path.join(out, "pose.json"),
             "--overlay", os.path.join(out, "overlay.mp4")] + rest)
    return r.returncode


def bake(args):
    spec = json.load(open(args[0], encoding="utf-8"))
    out = spec.get("out") or os.path.join(os.path.dirname(os.path.abspath(args[0])), "clips")
    os.makedirs(out, exist_ok=True)
    uitems = []
    for it in spec["items"]:
        clip = os.path.join(out, it["name"] + ".json")
        cmd = [VPY, os.path.join(HERE, "mocap_clean.py"), it["pose"], clip,
               "--start", it.get("start", 0), "--end", it.get("end", 1e9), "--track", it.get("track", "largest"),
               "--grip", it.get("grip", "none"), "--smooth", it.get("smooth", 7), "--face", it.get("face", "auto"),
               "--face-at", it.get("face_at", -1), "--minvis", it.get("minvis", 0.3), "--lift", it.get("lift", "img")]
        if it.get("mirror"):
            cmd.append("--mirror")
        if run(cmd).returncode != 0:
            return 1
        uitems.append({"name": it["name"], "file": clip.replace("\\", "/"), "loop": bool(it.get("loop", False)),
                       "grip": it.get("grip", "none"), "gripGap": float(it.get("gripGap", -1)), "speed": float(it.get("speed", 1.0))})
    json.dump({"bundle": spec["bundle"], "items": uitems}, open(os.path.join(UDIR, "mocap_spec.json"), "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    log = os.path.join(out, "unity_bake.log")
    # Unity の道具の正本（docs/research/motion_greatsword/unity_editor）を写してから焼く（写し忘れで古い道具が走るのを防ぐ）
    ed = os.path.join(REPO, "docs", "research", "motion_greatsword", "unity_editor")
    for f in ("MocapRetarget.cs", "KeyPlayerMotions.cs"):
        shutil.copy2(os.path.join(ed, f), os.path.join(UPROJ, "Assets", "Editor", f))
    run([UNITY, "-quit", "-batchmode", "-nographics", "-projectPath", UPROJ, "-executeMethod", "MocapRetarget.Run", "-logFile", log])
    txt = open(log, encoding="utf-8", errors="replace").read()
    lines = [l for l in txt.splitlines() if l.startswith(("OK ", "NG ", "EXC", "bundle=", "rig:", "flex:", "BONES")) or "error CS" in l]
    print("\n".join(lines))
    src = os.path.join(UPROJ, "MotionOut", "Player", spec["bundle"])
    if not any(l.startswith("bundle=") for l in lines) or not os.path.exists(src):
        print("NG bundle ができていない（ログ: " + log + "）")
        return 1
    dest = spec.get("dest") or MOTIONS   # 🔴 dev/Everheim/PlayerMotions は友人への配布に入る。試験の動きは別のフォルダ（dest）へ
    os.makedirs(dest, exist_ok=True)
    shutil.copy2(src, os.path.join(dest, spec["bundle"]))
    print(f"置いた: {os.path.join(dest, spec['bundle'])}")
    for it in spec["items"]:   # pmotion を書く（events・fallback は spec の値・無ければ空）
        if it.get("pmotion") is False:
            continue
        pm = os.path.join(dest, it["name"] + ".pmotion")
        lines = [f"# {it.get('note', '動画から移した動き（tools/mocap・MocapRetarget）')}",
                 f"name     = {it['name']}", f"bundle   = {spec['bundle']}", f"clip     = everheim_pm_{it['name']}",
                 f"fade     = {it.get('fade', 0.1)}"]
        if it.get("events"):
            lines.append(f"events   = {it['events']}")
        if it.get("fallback"):
            lines.append(f"fallback = {it['fallback']}")
        for k in ("for", "replace"):
            if it.get(k):
                lines.append(f"{k:8} = {it[k]}")
        open(pm, "w", encoding="utf-8").write("\n".join(lines) + "\n")
        print(f"書いた: {pm}")
    return 0


def check(args):
    import argparse, glob, time
    ap = argparse.ArgumentParser(prog="mocap.py check")
    ap.add_argument("spec"); ap.add_argument("--view", default="f", choices=["f", "s", "b", "h"]); ap.add_argument("--only", default="")
    a = ap.parse_args(args)
    spec = json.load(open(a.spec, encoding="utf-8"))
    out = spec.get("out") or os.path.join(os.path.dirname(os.path.abspath(a.spec)), "clips")
    dest = spec.get("dest") or MOTIONS
    dirs = [MOTIONS] + ([dest] if os.path.normcase(os.path.abspath(dest)) != os.path.normcase(os.path.abspath(MOTIONS)) else [])
    names = set(a.only.split(",")) if a.only else None
    sys.path.insert(0, os.path.join(REPO, "tools"))
    import skill_rec   # 録画の置き場（worktree の中からでも本体の out/skill_rec）
    recroot = skill_rec.OUTBASE
    rc = 0
    for it in spec["items"]:
        if names and it["name"] not in names:
            continue
        prefab = it.get("prefab", "none")
        before = set(glob.glob(os.path.join(recroot, "2*")))
        env = dict(os.environ, MSYS_NO_PATHCONV="1")
        r = run([sys.executable, os.path.join(REPO, "tools", "skill_rec.py"), "--keep", "--only", f"Player:pm{a.view}_{prefab}~{it['name']}",
                 "--motions", ",".join(d.replace("\\", "/") for d in dirs)], env=env, capture_output=True, text=True, encoding="utf-8", errors="replace")
        if r.returncode == skill_rec.rec_slot.QUEUED:   # ゲームが使用中で列に積まれた（rec_slot.py）。待たずに次へ
            print(f"録画待ち {it['name']}: " + " ".join(l for l in (r.stdout or "").splitlines() if "積んだ" in l)); rc = rc or skill_rec.rec_slot.QUEUED; continue
        new = sorted(set(glob.glob(os.path.join(recroot, "2*"))) - before)
        vids = glob.glob(os.path.join(new[-1], "01_*.mp4")) if new else []
        if r.returncode != 0 or not vids:
            print(f"NG {it['name']}: 録画できない\n" + (r.stdout or "")[-1500:]); rc = 1; continue
        vdir = os.path.join(out, f"check_{it['name']}")
        if extract([vids[0], vdir]) != 0:
            rc = 1; continue
        cj = os.path.join(out, f"check_{it['name']}.json"); sheet = os.path.join(out, f"check_{it['name']}.png")
        compare([it["pose"], os.path.join(vdir, "pose.json"), "--a-start", str(it.get("start", 0)), "--a-end", str(it.get("end", 1e9)),
                 "--a-track", it.get("track", "largest"), "--mode", "2d", "--max-shift", "1.5", "--json", cj])
        try:
            res = json.load(open(cj, encoding="utf-8"))
            run([VPY, os.path.join(HERE, "pair_sheet.py"), json.load(open(it["pose"], encoding="utf-8"))["src"], vids[0], sheet,
                 str(it.get("start", 0)), str(it.get("end", 1e9)), str(-float(it.get("start", 0)) - res["shift"])])   # B の時刻 = A の時刻 − 始め − ずれ（mocap_compare の決まり）
            print(f"{it['name']}: 中央値 {res['median']:.1f}°・平均 {res['mean']:.1f}°（底 9°/30° 前後）・並べた絵 {sheet}・録画 {vids[0]}")
        except Exception as e:  # noqa: BLE001
            print(f"NG {it['name']}: 比べられない（{e}）"); rc = 1
    return rc


def compare(args):
    return run([VPY, os.path.join(HERE, "mocap_compare.py")] + args).returncode


def main():
    if len(sys.argv) < 3:
        print(__doc__); return 2
    cmd, args = sys.argv[1], sys.argv[2:]
    return {"extract": extract, "bake": bake, "compare": compare, "check": check}[cmd](args)


if __name__ == "__main__":
    sys.exit(main())
