"""player_motion.py — プレイヤーの自作の動き1本ぶんの手順を1コマンドにまとめたもの（2026-11-14・兜割から）。

ボスの道具 tools/motion.py の「組む → 数字を採る → 連続静止画と GIF」をプレイヤーの人形（PlayerPuppet）で回し、
できたクリップを1本だけ AssetBundle に書き出して、dll に入れる置き場（dev/Everheim/PlayerMotions/）へ写す。
ゲームの側（読み込み・合図の横取り・友人の画面での再生）は dev/Everheim/PlayerMotion.cs が持つ。

1本足す流れ（<dir> は motion.json のあるフォルダ。例 docs/research/motion_kabutowari）:
  python tools/player_motion.py sync              Unity の部品（<dir>/unity_editor/ の .cs と Player.avatar.json）を複製の Unity へ写す
  python tools/player_motion.py open              複製のエディタを開く（ゲームの邪魔をしないよう優先度を下げる）
  python tools/player_motion.py make <dir>        姿勢の表を組んで焼く → 数字 → 連続静止画と GIF（作者に見せる）
  python tools/player_motion.py export <dir>      焼いたクリップを1本だけ bundle に書き出し、dev/Everheim/PlayerMotions/ と
                                                  unity/EverheimMotionProject/MotionOut/ へ写す。.pmotion の bundle・clip と食い違えば止まる
  python tools/player_motion.py close             エディタを閉じる
  その後 dotnet build（bundle と .pmotion が dll に入る）。技の側は動きの欄に `bundle:<name>` と書く。

motion.json の欄: name（動きの名前＝bundle:<name>）・build（姿勢の表の .cs）・src・baked（焼いたクリップ）・state（motion.py の都合で要る。name と同じでよい）・
  hit（当たる秒）・bundle（書き出す bundle の名前）・cam（見る点 x,y,z と引き）・boss は "Player" 固定。

🔴 触るのは複製の Unity（unity\\EverheimMotionProject_pipeline_copy）だけ。本番プロファイル・専用サーバーには書かない。
🔴 差し込み先（Shovel 1）は長さ × 0.7 で抜け始める。姿勢の表は見せたい中身を 0.7 までに収め、後ろを最後の姿勢で伸ばす（PlayerMotion.cs の説明）。
"""
import argparse
import json
import os
import re
import shutil
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import motion  # noqa: E402  ボスの道具の下回り（エディタの開け閉め・eval・数字・撮影）をそのまま使う

WT = os.path.dirname(HERE)                     # このファイルのあるチェックアウト（worktree なら worktree）
PM_DIR = os.path.join(WT, "dev", "Everheim", "PlayerMotions")
TRACKED_OUT = os.path.join(WT, "unity", "EverheimMotionProject", "MotionOut")
OUT_SUB = os.path.join("MotionOut", "Player")   # 複製の中の書き出し先（ボスの MotionOut と混ぜない）

motion.BOSSES["Player"] = {
    "name": "プレイヤー",
    "puppet": "PlayerPuppet",
    "avatar": "Assets/EverheimRigs/PlayerPuppetAvatar.asset",
    "ctrl_cs": None, "ctrl_asset": None, "ctrl_bundle": None, "menu_ctrl": None,   # 拡張コントローラは作らない（差し込み先はバニラのステート）
    "warmup": 0,
    "frames": 60,
    "cam": [0.0, 1.0, 0.4, 3.4],
}

EXPORT_CS = r'''
string clipPath = "@CLIP@";
var clip = UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.AnimationClip>(clipPath);
if (clip == null) return "no clip " + clipPath;
string outDir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), "@OUT@");
System.IO.Directory.CreateDirectory(outDir);
var b = new UnityEditor.AssetBundleBuild { assetBundleName = "@BUNDLE@", assetNames = new[] { clipPath } };
var m = UnityEditor.BuildPipeline.BuildAssetBundles(outDir, new[] { b }, UnityEditor.BuildAssetBundleOptions.ChunkBasedCompression, UnityEditor.BuildTarget.StandaloneWindows64);
if (m == null) return "build failed";
var p = System.IO.Path.Combine(outDir, "@BUNDLE@");
return "bundle=" + p + " bytes=" + new System.IO.FileInfo(p).Length + " clip=" + clip.name + " len=" + clip.length.ToString("0.00") + " human=" + clip.humanMotion;
'''


def lower_unity_priority():
    """ゲーム（作者のプレイ中のことがある）の邪魔をしないよう、エディタの優先度を下げる。"""
    subprocess.run(["powershell", "-NoProfile", "-Command",
                    "Get-Process Unity -ErrorAction SilentlyContinue | ForEach-Object { $_.PriorityClass = 'BelowNormal' }"],
                   capture_output=True)


def cmd_sync(a):
    d = os.path.abspath(a.dir or os.path.join(WT, "docs", "research", "motion_kabutowari"))
    src = os.path.join(d, "unity_editor")
    if not os.path.isdir(src):
        raise motion.Fail(f"Unity の部品が無い: {src}")
    n = 0
    for f in sorted(os.listdir(src)):
        if f.endswith(".cs"):
            dst = os.path.join(motion.PROJ, "Assets", "Editor", f)
        elif f.endswith(".avatar.json"):
            dst = os.path.join(motion.PROJ, "Assets", "EverheimRigs", f)
        else:
            continue
        shutil.copy2(os.path.join(src, f), dst)
        n += 1
        print("sync:", f, "→", os.path.relpath(dst, motion.ROOT))
    print(f"sync: {n} 件")


def spec_of(d):
    s = motion.load_spec(d)
    if s["boss"] != "Player":
        raise motion.Fail("motion.json の boss は Player にする")
    for k in ("bundle",):
        if k not in s:
            raise motion.Fail(f"motion.json に {k} が無い")
    return s


def read_pmotion(name):
    p = os.path.join(PM_DIR, name + ".pmotion")
    if not os.path.exists(p):
        raise motion.Fail(f".pmotion が無い: {p}（name・bundle・clip・events・fallback を書く）")
    kv = {}
    with open(p, encoding="utf-8") as f:
        for line in f:
            line = line.split("#", 1)[0].strip()
            if "=" in line:
                k, v = line.split("=", 1)
                kv[k.strip()] = v.strip()
    return p, kv


def cmd_export(s, a):
    motion.need_editor()
    p, kv = read_pmotion(s["name"])
    clip_name = os.path.splitext(os.path.basename(s["baked"]))[0]
    bad = []
    if kv.get("bundle") != s["bundle"]:
        bad.append(f"bundle: .pmotion={kv.get('bundle')} motion.json={s['bundle']}")
    if kv.get("clip") != clip_name:
        bad.append(f"clip: .pmotion={kv.get('clip')} 焼いたクリップ={clip_name}")
    if kv.get("name", s["name"]) != s["name"]:
        bad.append(f"name: .pmotion={kv.get('name')} motion.json={s['name']}")
    if bad:
        raise motion.Fail(".pmotion と食い違う: " + " / ".join(bad))
    out = motion.ev(EXPORT_CS.replace("@CLIP@", s["baked"]).replace("@OUT@", OUT_SUB.replace("\\", "/"))
                    .replace("@BUNDLE@", s["bundle"]), "pm_export")
    print("export:", out)
    m = re.search(r"bundle=(.+?) bytes=", out)
    if not m:
        raise motion.Fail("bundle ができていない")
    built = m.group(1)
    for dst_dir in (PM_DIR, TRACKED_OUT):
        os.makedirs(dst_dir, exist_ok=True)
        dst = os.path.join(dst_dir, s["bundle"])
        shutil.copy2(built, dst)
        print("   →", os.path.relpath(dst, WT), motion.md5(dst))
    print("次: dev/Everheim で dotnet build -c Release -clp:ErrorsOnly（bundle と .pmotion が dll に入る）")


def main():
    sys.stdout.reconfigure(encoding="utf-8", line_buffering=True)
    ap = argparse.ArgumentParser(description="プレイヤーの自作の動き1本ぶんの手順")
    ap.add_argument("cmd", choices=["sync", "open", "close", "make", "build", "sample", "look", "export"])
    ap.add_argument("dir", nargs="?")
    ap.add_argument("--tag", default="cur")
    ap.add_argument("--skip-build", action="store_true")
    a = ap.parse_args()
    try:
        if a.cmd == "sync":
            cmd_sync(a)
        elif a.cmd == "open":
            motion.cmd_open(a)
            lower_unity_priority()
        elif a.cmd == "close":
            motion.cmd_close(a)
        else:
            if not a.dir:
                raise motion.Fail("motion.json のあるフォルダを渡す")
            lower_unity_priority()
            s = spec_of(a.dir)
            {"make": motion.cmd_make, "build": motion.cmd_build, "sample": motion.cmd_sample,
             "look": motion.cmd_look, "export": cmd_export}[a.cmd](s, a)
    except motion.Fail as e:
        print("NG:", e)
        sys.exit(1)
    print("OK", a.cmd)


if __name__ == "__main__":
    main()
