# -*- coding: utf-8 -*-
"""pose_extract.py の出力から「全身がはっきり取れた区間」を拾う。

使い方: python tools/mocap/pose_segments.py <pose.json> [--min 0.6] [--minlen 0.5]
各コマで一番大きく映った人を選び、主要12点（肩・肘・手首・腰・膝・足首）の確かさの平均と、体の高さ（画面比）を出す。
"""
import argparse, json

KEY = [11, 12, 13, 14, 15, 16, 23, 24, 25, 26, 27, 28]


def best(people):
    bestp, bs = None, -1
    for p in people:
        ys = [q[1] for q in p["img"]]
        size = max(ys) - min(ys)
        if size > bs:
            bestp, bs = p, size
    return bestp, bs


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("pose")
    ap.add_argument("--min", type=float, default=0.6)
    ap.add_argument("--minlen", type=float, default=0.5)
    a = ap.parse_args()
    d = json.load(open(a.pose, encoding="utf-8"))
    rows = []
    for f in d["frames"]:
        p, size = best(f["people"]) if f["people"] else (None, 0)
        vis = sum(p["img"][k][3] for k in KEY) / len(KEY) if p else 0.0
        rows.append((f["t"], vis, size))
    segs, cur = [], None
    for t, vis, size in rows:
        good = vis >= a.min and size >= 0.25
        if good and cur is None:
            cur = [t, t, [], []]
        if good:
            cur[1] = t; cur[2].append(vis); cur[3].append(size)
        elif cur is not None:
            segs.append(cur); cur = None
    if cur:
        segs.append(cur)
    print(f"{'start':>7} {'end':>7} {'len':>5} {'vis':>5} {'size':>5}")
    for s in segs:
        ln = s[1] - s[0]
        if ln >= a.minlen:
            print(f"{s[0]:7.2f} {s[1]:7.2f} {ln:5.2f} {sum(s[2])/len(s[2]):5.2f} {sum(s[3])/len(s[3]):5.2f}")


if __name__ == "__main__":
    main()
