# -*- coding: utf-8 -*-
"""元の映像（A）とゲームの録画（B）を同じ時刻で並べた絵を作る（mocap.py check から呼ぶ）。

  pair_sheet.py <A の動画> <B の動画> <出力.png> <A の始め秒> <A の終わり秒> <B の時刻 = A の時刻 + これ> [段の数 6]
左が元・右がゲーム。各段の左上に A の時刻を書く。
"""
import sys
import cv2
import numpy as np


def grab(path, t, size):
    c = cv2.VideoCapture(path)
    c.set(cv2.CAP_PROP_POS_MSEC, max(0.0, t) * 1000)
    ok, f = c.read()
    c.release()
    f = cv2.resize(f, size) if ok else np.zeros((size[1], size[0], 3), np.uint8)
    return f


def main():
    a, b, out = sys.argv[1], sys.argv[2], sys.argv[3]
    t0, t1, off = float(sys.argv[4]), float(sys.argv[5]), float(sys.argv[6])
    n = int(sys.argv[7]) if len(sys.argv) > 7 else 6
    ca = cv2.VideoCapture(a)
    dur = ca.get(cv2.CAP_PROP_FRAME_COUNT) / (ca.get(cv2.CAP_PROP_FPS) or 30.0)
    ca.release()
    t1 = min(t1, dur)
    size = (480, 270)
    rows = []
    for k in range(n):
        t = t0 + (t1 - t0) * (k + 0.5) / n
        fa, fb = grab(a, t, size), grab(b, t + off, size)
        cv2.putText(fa, f"{t:.2f}", (8, 24), 0, 0.7, (0, 255, 255), 2)
        rows.append(np.hstack([fa, fb]))
    cv2.imwrite(out, np.vstack(rows))
    print(out)


if __name__ == "__main__":
    main()
