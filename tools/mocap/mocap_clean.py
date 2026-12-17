# -*- coding: utf-8 -*-
"""pose_extract.py の出力（33点・コマごと）を、MocapRetarget.cs が読む clip の json に整える。

使い方:
  python tools/mocap/mocap_clean.py <pose.json> <clip.json> --start 秒 --end 秒 [--track largest|X,Y] [--grip r_top|l_top|none]
         [--smooth 7] [--face auto|<度>] [--face-at 秒] [--mirror] [--minvis 0.3]

やること:
  1. 追う人を決める（最初のコマで一番大きい人か、画面の X,Y（0〜1）に一番近い人。以後は腰の位置が近い人を追う）
  2. 確かさ（visibility）が minvis 未満の点と、人が取れなかったコマを抜いて、前後から線で埋める
  3. Savitzky-Golay でならす（窓 smooth コマ・2次）
  4. MediaPipe の world（x 右・y 下・z 奥）を Unity（x 右・y 上・z 前）へ直し、体の向きを +Z にそろえる
     （face auto＝区間の最初の2割の平均の向き。--face-at で基準の時刻を、数字で追加の回りを指定できる。
       face camera＝カメラへ向かう向きを前にする。こちらへ打ってくる敵を撮った映像と、正面から撮った往復の試験はこれ）
  3'. --lift img（既定）: 画面上の2次元の点に合わせて立体を組み直す。MediaPipe の world は奥行きも縦横も粗いので、
     骨の長さは区間の中で一番長く映ったとき（90%点・左右は長い方）とし、縦横は画面の点から、縮んで見えたぶんを奥行きに回す。
     手前か奥かだけを world から借りる。カメラと人の距離がほぼ変わらない区間を前提にする。--lift world で前の作り方
  5. 両手持ちなら刃の向きを作る: (上の手首−下の手首) と 両手の (人差し指−小指) を足して、ならす
"""
import argparse, json, math
import numpy as np
from scipy.signal import savgol_filter

L_R_PAIRS = [(1, 4), (2, 5), (3, 6), (7, 8), (9, 10), (11, 12), (13, 14), (15, 16), (17, 18), (19, 20), (21, 22),
             (23, 24), (25, 26), (27, 28), (29, 30), (31, 32)]


def center(p):
    im = p["img"]
    return np.array([(im[23][0] + im[24][0]) / 2, (im[23][1] + im[24][1]) / 2])


def size(p):
    ys = [q[1] for q in p["img"]]
    return max(ys) - min(ys)


def select(frames, track):
    sel, prev = [], None
    for f in frames:
        ps = [p for p in f["people"] if len(p.get("world", [])) == 33]
        if not ps:
            sel.append(None); continue
        if prev is None:
            if track == "largest":
                p = max(ps, key=size)
            else:
                x, y = [float(v) for v in track.split(",")]
                p = min(ps, key=lambda q: np.linalg.norm(center(q) - np.array([x, y])))
        else:
            p = min(ps, key=lambda q: np.linalg.norm(center(q) - prev))
            if np.linalg.norm(center(p) - prev) > 0.25:
                sel.append(None); continue
        prev = center(p)
        sel.append(p)
    return sel


# 持ち上げの骨の木（33＝腰の中点・34＝肩の中点。並びは根から先へ）
PARENT = {23: 33, 24: 33, 34: 33, 11: 34, 12: 34, 0: 34, 1: 0, 2: 0, 3: 0, 4: 0, 5: 0, 6: 0, 7: 0, 8: 0, 9: 0, 10: 0,
          13: 11, 15: 13, 17: 15, 19: 15, 21: 15, 14: 12, 16: 14, 18: 16, 20: 16, 22: 16,
          25: 23, 27: 25, 29: 27, 31: 27, 26: 24, 28: 26, 30: 28, 32: 28}
ORDER = [23, 24, 34, 11, 12, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22,
         25, 26, 27, 28, 29, 30, 31, 32]
SCALE_BONES = [(33, 34), (11, 13), (13, 15), (12, 14), (14, 16), (23, 25), (25, 27), (24, 26), (26, 28), (11, 12), (23, 24)]


SYM = {11: 12, 12: 11, 13: 14, 14: 13, 15: 16, 16: 15, 17: 18, 18: 17, 19: 20, 20: 19, 21: 22, 22: 21,
       23: 24, 24: 23, 25: 26, 26: 25, 27: 28, 28: 27, 29: 30, 30: 29, 31: 32, 32: 31, 1: 4, 4: 1, 2: 5, 5: 2, 3: 6, 6: 3, 7: 8, 8: 7, 9: 10, 10: 9}


def lift_img(W, I):
    """W: (T,33,3) MediaPipe world（埋め済み）, I: (T,33,2) 画面の点（px・埋め済み）→ 画面に合わせた world（MediaPipe の向き・m）。

    骨の長さは「区間の中で一番長く映ったとき」（90%点。左右は長い方にそろえる）を本当の長さとみなす。
    縮んで映ったぶんを奥行きに回し、手前か奥かだけを world から借りる（world の骨の長さは左右で 2割ずれることがある）。
    """
    T = W.shape[0]
    P = np.concatenate([W, ((W[:, 23] + W[:, 24]) / 2)[:, None], ((W[:, 11] + W[:, 12]) / 2)[:, None]], axis=1)
    Q2 = np.concatenate([I, ((I[:, 23] + I[:, 24]) / 2)[:, None], ((I[:, 11] + I[:, 12]) / 2)[:, None]], axis=1)
    Lpx = {c: float(np.percentile(np.linalg.norm(Q2[:, c] - Q2[:, p], axis=1), 90)) for c, p in PARENT.items()}
    Lpx = {c: max(v, Lpx[SYM[c]]) if c in SYM else v for c, v in Lpx.items()}
    # px → m の換算（骨の長さの和の比。向きにしか効かないので粗くてよい）
    l3 = sum(float(np.median(np.linalg.norm(P[:, c] - P[:, p], axis=1))) for p, c in SCALE_BONES)
    def px(p, c):   # 肩幅・腰幅は木の骨ではないので、その場で測る
        return Lpx[c] if PARENT.get(c) == p else float(np.percentile(np.linalg.norm(Q2[:, c] - Q2[:, p], axis=1), 90))
    l2 = sum(px(p, c) for p, c in SCALE_BONES)
    sc = l2 / max(l3, 1e-4)
    out = np.zeros_like(P)
    for t in range(T):
        for c in ORDER:
            p = PARENT[c]
            dxy = Q2[t, c] - Q2[t, p]
            n = float(np.linalg.norm(dxy)); l = Lpx[c]
            if n > l:
                dxy = dxy * (l / n); dz = 0.0
            else:
                dz = math.sqrt(l * l - n * n) * (1.0 if P[t, c, 2] - P[t, p, 2] >= 0 else -1.0)
            out[t, c] = out[t, p] + np.array([dxy[0], dxy[1], dz]) / sc
    return out[:, :33], sc


def fill(a):
    """a: (T, ...) に NaN がある → 時間の向きに線で埋める（端は一番近い値）。"""
    T = a.shape[0]
    flat = a.reshape(T, -1)
    t = np.arange(T)
    for k in range(flat.shape[1]):
        col = flat[:, k]
        ok = ~np.isnan(col)
        if ok.sum() == 0:
            col[:] = 0.0
        elif ok.sum() < T:
            col[~ok] = np.interp(t[~ok], t[ok], col[ok])
    return flat.reshape(a.shape)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("pose"); ap.add_argument("out")
    ap.add_argument("--start", type=float, default=0.0); ap.add_argument("--end", type=float, default=1e9)
    ap.add_argument("--track", default="largest")
    ap.add_argument("--grip", default="none")
    ap.add_argument("--smooth", type=int, default=7)
    ap.add_argument("--face", default="auto"); ap.add_argument("--face-at", type=float, default=-1.0)
    ap.add_argument("--mirror", action="store_true")
    ap.add_argument("--minvis", type=float, default=0.3)
    ap.add_argument("--lift", default="img", choices=["img", "world"])
    a = ap.parse_args()

    d = json.load(open(a.pose, encoding="utf-8"))
    fps = d["fps"]
    frames = [f for f in d["frames"] if a.start <= f["t"] <= a.end]
    sel = select(frames, a.track)
    T = len(frames)
    W = np.full((T, 33, 3), np.nan)
    I = np.full((T, 33, 2), np.nan)
    got = 0
    for i, p in enumerate(sel):
        if p is None:
            continue
        got += 1
        for k in range(33):
            if p["img"][k][3] >= a.minvis or k in (23, 24):
                W[i, k] = p["world"][k]
                I[i, k] = (p["img"][k][0] * d["w"], p["img"][k][1] * d["h"])
    if got < 2:
        raise SystemExit(f"NG 人が取れたコマが {got} しかない")
    W = fill(W)
    lift = ""
    if a.lift == "img":
        W, sc = lift_img(W, fill(I))
        lift = f" lift=img(縮尺 {sc:.0f}px/m)"
    # MediaPipe → Unity
    W[:, :, 1] *= -1.0
    if a.mirror:
        W[:, :, 0] *= -1.0
        for l, r in L_R_PAIRS:
            W[:, [l, r]] = W[:, [r, l]]
    win = a.smooth if a.smooth % 2 == 1 else a.smooth + 1
    if win >= 5 and T > win:
        W = savgol_filter(W, win, 2, axis=0)
    # 体の向き
    right = (W[:, 24] - W[:, 23]) + (W[:, 12] - W[:, 11])
    up = (W[:, 11] + W[:, 12]) / 2 - (W[:, 23] + W[:, 24]) / 2
    fwd = np.cross(right, up)
    if a.face == "camera":
        ref = np.array([0.0, 0.0, -1.0])   # カメラの方を向いている＝カメラへ向かう向きを前にする（DaD の敵の視点・こちらへ打ってくる動き）
    elif a.face_at >= 0:
        i0 = int(np.argmin([abs(f["t"] - a.face_at) for f in frames]))
        ref = fwd[max(0, i0 - 2):i0 + 3].mean(axis=0)
    else:
        ref = fwd[:max(1, T // 5)].mean(axis=0)
    yaw = math.atan2(ref[0], ref[2])
    if a.face not in ("auto", "", "camera"):
        yaw += math.radians(float(a.face))
    c, s = math.cos(-yaw), math.sin(-yaw)
    x, z = W[:, :, 0].copy(), W[:, :, 2].copy()
    W[:, :, 0] = x * c + z * s
    W[:, :, 2] = -x * s + z * c
    out = {"fps": fps, "src": d.get("src", ""), "start": frames[0]["t"], "end": frames[-1]["t"], "tracked": got, "frames": []}
    blade = None
    if a.grip in ("r_top", "l_top"):
        top, low = (16, 15) if a.grip == "r_top" else (15, 16)
        b = (W[:, top] - W[:, low])
        b = b / (np.linalg.norm(b, axis=1, keepdims=True) + 1e-6)
        h1 = W[:, 20] - W[:, 18]; h1 /= (np.linalg.norm(h1, axis=1, keepdims=True) + 1e-6)
        h2 = W[:, 19] - W[:, 17]; h2 /= (np.linalg.norm(h2, axis=1, keepdims=True) + 1e-6)
        blade = b + 0.5 * h1 + 0.5 * h2
        bw = max(win * 2 + 1, 9)
        if T > bw:
            blade = savgol_filter(blade, bw, 2, axis=0)
        blade = blade / (np.linalg.norm(blade, axis=1, keepdims=True) + 1e-6)
    for i in range(T):
        fr = {"j": [round(float(v), 4) for v in W[i].reshape(-1)]}
        fr["blade"] = [round(float(v), 4) for v in blade[i]] if blade is not None else []
        out["frames"].append(fr)
    json.dump(out, open(a.out, "w", encoding="utf-8"))
    print(f"ok frames={T} tracked={got} ({got * 100 // T}%) fps={fps:.1f} yaw={math.degrees(yaw):.1f}deg{lift} -> {a.out}")


if __name__ == "__main__":
    main()
