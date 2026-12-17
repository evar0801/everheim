# -*- coding: utf-8 -*-
"""2つの動画の体の動きを、骨の向きの角度の差で比べる（見本 A と、Valheim で再現した B）。

使い方:
  python tools/mocap/mocap_compare.py A.json B.json [--a-start 秒 --a-end 秒] [--b-start 秒 --b-end 秒]
         [--a-track largest|X,Y] [--b-track ...] [--b-mirror] [--max-shift 1.0] [--sheet out.png] [--mode 3d|2d]

  A・B は pose_extract.py の出力。3d＝MediaPipe の world を体の向きでそろえて比べる（カメラが違っても比べられる）。
  2d＝画面の上の骨の角度で比べる（同じカメラで録った2本の往復の試験用。MediaPipe の奥行きの誤差が入らない）。
  時間のずれは、±max-shift 秒の範囲で一番合う所を探して合わせる。
出力: 骨ごとの平均の角度の差（度）と全体の平均・中央値。--sheet で、合わせた後の2本の棒人間を並べた絵。
"""
import argparse, json, math, os, sys
import numpy as np

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from mocap_clean import select, fill, L_R_PAIRS  # noqa: E402
from scipy.signal import savgol_filter  # noqa: E402

BONES = [("胴", "hip", "sh"), ("右上腕", 12, 14), ("右前腕", 14, 16), ("左上腕", 11, 13), ("左前腕", 13, 15),
         ("右腿", 24, 26), ("右脛", 26, 28), ("左腿", 23, 25), ("左脛", 25, 27), ("肩の線", 11, 12), ("腰の線", 23, 24),
         ("右手", 16, 20)]


def load(path, start, end, track, mirror, mode):
    d = json.load(open(path, encoding="utf-8"))
    frames = [f for f in d["frames"] if start <= f["t"] <= end]
    sel = select(frames, track)
    T = len(frames)
    key = "world" if mode == "3d" else "img"
    W = np.full((T, 33, 3), np.nan)
    for i, p in enumerate(sel):
        if p is None:
            continue
        for k in range(33):
            if p["img"][k][3] >= 0.3 or k in (23, 24):
                W[i, k] = p[key][k][:3]
    W = fill(W)
    if mode == "3d":
        W[:, :, 1] *= -1
    else:
        W[:, :, 1] = -W[:, :, 1] * d["h"] / d["w"]   # 画面の縦を上向き・横と同じ尺度に
        W[:, :, 2] = 0
    if mirror:
        W[:, :, 0] *= -1
        for l, r in L_R_PAIRS:
            W[:, [l, r]] = W[:, [r, l]]
    if T > 7:
        W = savgol_filter(W, 7, 2, axis=0)
    if mode == "3d":
        right = (W[:, 24] - W[:, 23]) + (W[:, 12] - W[:, 11])
        up = (W[:, 11] + W[:, 12]) / 2 - (W[:, 23] + W[:, 24]) / 2
        fwd = np.cross(right, up)[:max(1, T // 5)].mean(axis=0)
        yaw = math.atan2(fwd[0], fwd[2])
        c, s = math.cos(-yaw), math.sin(-yaw)
        x, z = W[:, :, 0].copy(), W[:, :, 2].copy()
        W[:, :, 0] = x * c + z * s
        W[:, :, 2] = -x * s + z * c
    return W, d["fps"]


def dirs(W):
    out = []
    for name, a, b in BONES:
        pa = (W[:, 23] + W[:, 24]) / 2 if a == "hip" else W[:, a]
        pb = (W[:, 11] + W[:, 12]) / 2 if b == "sh" else W[:, b]
        v = pb - pa
        out.append(v / (np.linalg.norm(v, axis=1, keepdims=True) + 1e-9))
    return np.stack(out, axis=1)   # (T, B, 3)


def resample(D, fps_from, fps_to):
    if abs(fps_from - fps_to) < 1e-3:
        return D
    T = D.shape[0]
    n = int(round((T - 1) * fps_to / fps_from)) + 1
    src = np.linspace(0, T - 1, n)
    i0 = np.floor(src).astype(int); i1 = np.minimum(i0 + 1, T - 1); u = (src - i0)[:, None, None]
    R = D[i0] * (1 - u) + D[i1] * u
    return R / (np.linalg.norm(R, axis=2, keepdims=True) + 1e-9)


def ang(A, B):
    return np.degrees(np.arccos(np.clip((A * B).sum(axis=-1), -1, 1)))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("a"); ap.add_argument("b")
    ap.add_argument("--a-start", type=float, default=0); ap.add_argument("--a-end", type=float, default=1e9)
    ap.add_argument("--b-start", type=float, default=0); ap.add_argument("--b-end", type=float, default=1e9)
    ap.add_argument("--a-track", default="largest"); ap.add_argument("--b-track", default="largest")
    ap.add_argument("--b-mirror", action="store_true")
    ap.add_argument("--max-shift", type=float, default=1.0)
    ap.add_argument("--mode", default="3d")
    ap.add_argument("--sheet", default="")
    ap.add_argument("--json", default="")
    a = ap.parse_args()
    WA, fa = load(a.a, a.a_start, a.a_end, a.a_track, False, a.mode)
    WB, fb = load(a.b, a.b_start, a.b_end, a.b_track, a.b_mirror, a.mode)
    DA = dirs(WA); DB = resample(dirs(WB), fb, fa)
    best = None
    ms = int(a.max_shift * fa)
    for sh in range(-ms, ms + 1):
        ia0, ib0 = max(0, sh), max(0, -sh)
        n = min(len(DA) - ia0, len(DB) - ib0)
        if n < max(5, min(len(DA), len(DB)) // 2):
            continue
        e = ang(DA[ia0:ia0 + n], DB[ib0:ib0 + n])
        m = float(e.mean())
        if best is None or m < best[0]:
            best = (m, sh, ia0, ib0, n, e)
    if best is None:
        raise SystemExit("NG 重なる区間が短すぎる")
    m, sh, ia0, ib0, n, e = best
    print(f"ずれ {sh / fa:+.2f}秒・重なり {n / fa:.2f}秒（{a.mode}）")
    per = e.mean(axis=0); med = np.median(e, axis=0)
    print("  骨        平均   中央値")
    for (name, _, _), v, md in zip(BONES, per, med):
        print(f"  {name:6} {v:6.1f}° {md:6.1f}°")
    print(f"全体 平均 {m:.1f}°・中央値 {float(np.median(e)):.1f}°・90%点 {float(np.percentile(e, 90)):.1f}°")
    if a.json:
        json.dump({"shift": sh / fa, "overlap": n / fa, "mode": a.mode, "mean": m, "median": float(np.median(e)),
                   "p90": float(np.percentile(e, 90)), "bones": {b[0]: float(v) for b, v in zip(BONES, per)}},
                  open(a.json, "w", encoding="utf-8"), ensure_ascii=False)
    if a.sheet:
        import cv2
        PA = WA[ia0:ia0 + n]
        PB = WB[ib0:ib0 + n] if abs(fa - fb) < 1e-3 else WB[np.clip(np.round(np.arange(n) * fb / fa).astype(int) + ib0, 0, len(WB) - 1)]
        EDGES = [(11, 12), (11, 13), (13, 15), (12, 14), (14, 16), (11, 23), (12, 24), (23, 24), (23, 25), (25, 27), (24, 26), (26, 28), (16, 20), (15, 19)]
        cols = 10; step = max(1, n // 30)
        idx = list(range(0, n, step))[:30]
        rows = (len(idx) + cols - 1) // cols
        cell = 160
        views = [("正面", 0, 1), ("横", 2, 1)] if a.mode == "3d" else [("画面", 0, 1)]
        img = np.full((rows * cell * len(views), cols * cell, 3), 255, np.uint8)
        for vi, (_, ax, ay) in enumerate(views):
            for c, k in enumerate(idx):
                ox, oy = (c % cols) * cell, (c // cols) * cell + vi * rows * cell
                for P, col in ((PA[k], (40, 40, 200)), (PB[k], (30, 150, 30))):
                    hip = (P[23] + P[24]) / 2
                    sc = cell * 0.4 / max(0.3, np.linalg.norm(P[11] - P[27]))
                    def q(j):
                        return (int(ox + cell / 2 + (P[j][ax] - hip[ax]) * sc * (1 if ax != 2 else 1)), int(oy + cell * 0.55 - (P[j][ay] - hip[ay]) * sc))
                    for e0, e1 in EDGES:
                        cv2.line(img, q(e0), q(e1), col, 2)
                cv2.putText(img, f"{(ia0 + k) / fa + a.a_start:.2f}", (ox + 4, oy + 14), cv2.FONT_HERSHEY_SIMPLEX, 0.4, (0, 0, 0), 1)
        cv2.imwrite(a.sheet, img)
        print(f"絵: {a.sheet}（赤＝A・緑＝B）")


if __name__ == "__main__":
    main()
