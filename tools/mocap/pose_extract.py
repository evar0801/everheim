# -*- coding: utf-8 -*-
"""動画から人の体（33点）をコマごとに読み取る（MediaPipe Pose Landmarker・heavy）。

作者 2026-11-15「作りたい・創造するモーションをほぼ完ぺきに再現できる環境を整える」「ゴールは、DADの実践映像のモーションを完璧レベルでvalheim内に落とし込むこと」。

使い方（専用の Python 環境で動かす。普段の python には MediaPipe を入れていない）:
  <WORKSPACE>/Tools/mocap/.venv/Scripts/python.exe tools/mocap/pose_extract.py <動画> <出力.json> [--start 秒] [--end 秒] [--poses 3] [--overlay 出力.mp4]
      [--enhance] [--scale 2] [--crop x0,y0,x1,y1] [--follow X,Y --win 0.55 --maxy 0.74]
  小さく映って画面の中を動く人（一人称の配信に映る敵）は --follow で人を追う窓を拡大して読む（--scale 3 と --enhance を一緒に）

出力（json）: {"src", "fps", "w", "h", "frames": [{"i", "t", "people": [{"img": [[x,y,z,vis]...33], "world": [[x,y,z]...33]}]}]}
  img   = 画面の中の位置（0〜1・左上原点。z は腰を0とした奥行きの目安）
  world = 腰の真ん中を原点にした m 単位の3D（MediaPipe の座標: x 右・y 下・z カメラから奥）
"""
import argparse, json, os, sys
import cv2
import numpy as np
import mediapipe as mp
from mediapipe.tasks import python as mpt
from mediapipe.tasks.python import vision

MODEL = r"<WORKSPACE>/Tools/mocap/models/pose_landmarker_heavy.task"

EDGES = [(11, 12), (11, 13), (13, 15), (12, 14), (14, 16), (11, 23), (12, 24), (23, 24),
         (23, 25), (25, 27), (24, 26), (26, 28), (27, 31), (28, 32), (27, 29), (28, 30),
         (15, 19), (16, 20), (15, 17), (16, 18), (0, 11), (0, 12)]
COLORS = [(0, 255, 255), (255, 0, 255), (0, 255, 0)]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("video")
    ap.add_argument("out")
    ap.add_argument("--start", type=float, default=0.0)
    ap.add_argument("--end", type=float, default=1e9)
    ap.add_argument("--poses", type=int, default=3)
    ap.add_argument("--overlay", default="")
    ap.add_argument("--scale", type=float, default=1.0, help="読む前に拡大する倍率（小さく映った人に効く）")
    ap.add_argument("--enhance", action="store_true", help="暗い映像向け: 明るさを局所でならし（CLAHE）、暗部を持ち上げてから読む")
    ap.add_argument("--crop", default="", help="読む範囲 x0,y0,x1,y1（0〜1）。配信の顔の枠・HUD を外す")
    ap.add_argument("--follow", default="", help="X,Y（0〜1）: その位置の人を追い、人のまわりの窓だけを拡大して読む（小さく映って画面の中を動く人向け）")
    ap.add_argument("--path", default="", help="t:X,Y;t:X,Y…（秒:0〜1）: 窓の中心を時刻ごとに決めて動かす（--follow が誤検出に引っ張られるとき。間は線で補う）")
    ap.add_argument("--gamma", type=float, default=0.6, help="--enhance の暗部の持ち上げ（小さいほど明るい）")
    ap.add_argument("--win", type=float, default=0.55, help="--follow の窓の高さ（画面の高さに対する割合。幅は高さの0.9倍）")
    ap.add_argument("--maxy", type=float, default=1.0, help="--follow の窓を画面のこの高さ（0〜1）より下へ出さない（配信の顔の枠・HUD）")
    a = ap.parse_args()

    cap = cv2.VideoCapture(a.video)
    fps = cap.get(cv2.CAP_PROP_FPS) or 30.0
    w = int(cap.get(cv2.CAP_PROP_FRAME_WIDTH)); h = int(cap.get(cv2.CAP_PROP_FRAME_HEIGHT))
    opts = vision.PoseLandmarkerOptions(
        base_options=mpt.BaseOptions(model_asset_path=MODEL),
        running_mode=vision.RunningMode.VIDEO, num_poses=a.poses,
        min_pose_detection_confidence=0.3, min_pose_presence_confidence=0.3, min_tracking_confidence=0.3)
    lm = vision.PoseLandmarker.create_from_options(opts)
    clahe = cv2.createCLAHE(clipLimit=3.0, tileGridSize=(8, 8))
    gamma_lut = np.array([((i / 255.0) ** a.gamma) * 255 for i in range(256)], np.uint8)
    vw = None
    if a.overlay:
        vw = cv2.VideoWriter(a.overlay, cv2.VideoWriter_fourcc(*"mp4v"), fps, (w // 2, h // 2))
    frames = []
    fc = [float(v) for v in a.follow.split(",")] if a.follow else None   # 追う窓の中心（0〜1）
    path = []
    if a.path:
        for k in a.path.split(";"):
            tt, xy = k.split(":"); x, y = xy.split(","); path.append((float(tt), float(x), float(y)))
        path.sort(); fc = [path[0][1], path[0][2]]
    wh = a.win * h; ww = wh * 0.9
    i = -1
    while True:
        ok, img = cap.read()
        if not ok:
            break
        i += 1
        t = i / fps
        if t < a.start:
            continue
        if t > a.end:
            break
        src = img
        cx0, cy0, cx1, cy1 = 0.0, 0.0, 1.0, 1.0
        if path:
            ts = [p_[0] for p_ in path]
            fc = [float(np.interp(t, ts, [p_[1] for p_ in path])), float(np.interp(t, ts, [p_[2] for p_ in path]))]
        if fc is not None:
            px = min(max(fc[0] * w, ww / 2), w - ww / 2); py = min(max(fc[1] * h, wh / 2), a.maxy * h - wh / 2)
            cx0, cx1 = (px - ww / 2) / w, (px + ww / 2) / w
            cy0, cy1 = max(0.0, (py - wh / 2) / h), (py + wh / 2) / h
            src = src[int(cy0 * h):int(cy1 * h), int(cx0 * w):int(cx1 * w)]
        elif a.crop:
            cx0, cy0, cx1, cy1 = [float(v) for v in a.crop.split(",")]
            src = src[int(cy0 * h):int(cy1 * h), int(cx0 * w):int(cx1 * w)]
        if a.enhance:
            lab = cv2.cvtColor(src, cv2.COLOR_BGR2LAB)
            lab[:, :, 0] = clahe.apply(lab[:, :, 0])
            src = cv2.cvtColor(lab, cv2.COLOR_LAB2BGR)
            src = cv2.LUT(src, gamma_lut)
        if a.scale != 1.0:
            src = cv2.resize(src, None, fx=a.scale, fy=a.scale, interpolation=cv2.INTER_CUBIC)
        rgb = np.ascontiguousarray(cv2.cvtColor(src, cv2.COLOR_BGR2RGB))
        res = lm.detect_for_video(mp.Image(image_format=mp.ImageFormat.SRGB, data=rgb), int(t * 1000))
        people = []
        for k, pl in enumerate(res.pose_landmarks):
            wl = res.pose_world_landmarks[k] if k < len(res.pose_world_landmarks) else []
            people.append({   # img は元の画面全体の 0〜1 に戻す
                "img": [[round(cx0 + p.x * (cx1 - cx0), 5), round(cy0 + p.y * (cy1 - cy0), 5), round(p.z, 5), round(p.visibility or 0, 3)] for p in pl],
                "world": [[round(p.x, 4), round(p.y, 4), round(p.z, 4)] for p in wl],
            })
        if fc is not None and people:
            # 窓の真ん中に一番近い人を残し、窓をその人の体の真ん中へ寄せる（急に跳ばないよう半分だけ）
            def mid(p):
                xs = [q[0] for q in p["img"] if q[3] > 0.3] or [q[0] for q in p["img"]]
                ys = [q[1] for q in p["img"] if q[3] > 0.3] or [q[1] for q in p["img"]]
                return ((min(xs) + max(xs)) / 2, (min(ys) + max(ys)) / 2)
            best = min(people, key=lambda p: (mid(p)[0] - fc[0]) ** 2 + (mid(p)[1] - fc[1]) ** 2)
            people = [best] + [p for p in people if p is not best]
            m = mid(best)
            if not path and abs(m[0] - fc[0]) < 0.25 and abs(m[1] - fc[1]) < 0.35:
                fc = [fc[0] * 0.5 + m[0] * 0.5, fc[1] * 0.5 + m[1] * 0.5]
        frames.append({"i": i, "t": round(t, 4), "people": people, **({"win": [round(cx0, 4), round(cy0, 4), round(cx1, 4), round(cy1, 4)]} if fc is not None else {})})
        if vw is not None:
            o = cv2.resize(img, (w // 2, h // 2))
            for k, p in enumerate(people):
                pts = [(int(q[0] * w / 2), int(q[1] * h / 2)) for q in p["img"]]
                for e0, e1 in EDGES:
                    cv2.line(o, pts[e0], pts[e1], COLORS[k % 3], 2)
            if fc is not None:
                cv2.rectangle(o, (int(cx0 * w / 2), int(cy0 * h / 2)), (int(cx1 * w / 2), int(cy1 * h / 2)), (255, 255, 255), 1)
            cv2.putText(o, f"{t:6.2f}", (8, 24), cv2.FONT_HERSHEY_SIMPLEX, 0.7, (0, 255, 255), 2)
            vw.write(o)
        if i % 150 == 0:
            print(f"  {t:6.1f}s people={len(people)}", flush=True)
    if vw is not None:
        vw.release()
    json.dump({"src": a.video, "fps": fps, "w": w, "h": h, "frames": frames}, open(a.out, "w", encoding="utf-8"))
    n = sum(1 for f in frames if f["people"])
    print(f"done frames={len(frames)} with_person={n} -> {a.out}")


if __name__ == "__main__":
    main()
